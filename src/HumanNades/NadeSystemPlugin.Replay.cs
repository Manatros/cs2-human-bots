using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using NumVec3 = System.Numerics.Vector3;

namespace NadeSystem;

public partial class NadeSystemPlugin : BasePlugin
{
    private const ulong InAttackButton = (ulong)PlayerButtons.Attack;
    private const ulong InAttack2Button = (ulong)PlayerButtons.Attack2;
    private const ulong InJumpButton = (ulong)PlayerButtons.Jump;
    private int _nadeLookOffset = -1;
    private int _realThrowsOk, _realThrowsAborted;
    private readonly HashSet<uint> _nativeThrown = new();

    // ═══════════════════════════════════════════════════════════
    //  Real Human-Rule Grenade Throw Cycle (Zero Artificial Projectile Spawns)
    //  Strict CS2 player parity:
    //  - Outside buy time/zone, bots may ONLY throw grenades actually carried in inventory
    //  - Equip real grenade weapon via SwitchBotWeapon + verify BotActiveWeaponDef
    //  - Aim bot smoothly to inverse-kinematics (aimPitch, aimYaw) via native CCSBot look-at
    //  - Pull pin & release via real InjectUsercmd (IN_ATTACK / IN_ATTACK2 / IN_JUMP)
    //  - CS2 natively spawns the projectile with full weapon info & consumes inventory item
    //  - Abort cleanly if killed, interrupted, unequipped, or team-unsafe; re-equip rifle after release
    // ═══════════════════════════════════════════════════════════

    private unsafe bool AimBotForThrow(CCSBot brain, NumVec3 target, float seconds)
    {
        if (_nadeLookOffset == -1)
        {
            int spot = Schema.GetSchemaOffset("CCSBot", "m_lookAtSpot");
            int dur = Schema.GetSchemaOffset("CCSBot", "m_lookAtSpotDuration");
            int inh = Schema.GetSchemaOffset("CCSBot", "m_inhibitLookAroundTimestamp");
            _nadeLookOffset = spot > 0 && dur - spot == 16 && spot - inh == 8 ? spot : -2;
        }
        if (_nadeLookOffset < 0 || brain.Handle == 0) return false;
        int* state = (int*)(brain.Handle + _nadeLookOffset - 4);
        int* prio = (int*)(brain.Handle + _nadeLookOffset + 12);
        if (*state is < 0 or > 2 || *prio is < 0 or > 3) { _nadeLookOffset = -2; return false; }
        float now = Server.CurrentTime;
        brain.LookAtSpot.X = target.X;
        brain.LookAtSpot.Y = target.Y;
        brain.LookAtSpot.Z = target.Z;
        brain.LookAtSpotDuration = seconds;
        brain.LookAtSpotTimestamp = now;
        brain.LookAtSpotAngleTolerance = 2.5f;
        brain.LookAtSpotClearIfClose = false;
        brain.LookAtSpotAttack = false;
        brain.InhibitLookAroundTimestamp = now + MathF.Max(seconds, 1.5f);
        *prio = 2; // LookHigh
        *state = 1;
        return true;
    }

    private static float Timescale()
    {
        try
        {
            float v = ConVar.Find("host_timescale")?.GetPrimitiveValue<float>() ?? 1f;
            return v > 0.05f ? v : 1f;
        }
        catch { return 1f; }
    }

    private static int RealMs(float gameSeconds) => Math.Max(40, (int)MathF.Round(gameSeconds * 1000f / Timescale()));

    private static float EyeZOf(CCSPlayerPawn pawn)
    {
        float z = pawn.ViewOffset?.Z ?? 64f;
        return z is > 20f and < 80f ? z : 64f;
    }

    private bool CanBotThrowState(CCSPlayerController bot, CCSPlayerPawn pawn, GrenadeData g)
    {
        if (_roundOver || !bot.IsValid || !bot.IsBot || !bot.PawnIsAlive || bot.HasBeenControlledByPlayerThisRound) return false;
        if (!pawn.IsValid || pawn.IsDefusing || _plantingBots.Contains((uint)bot.Index)) return false;
        if (pawn.ActualMoveType == MoveType_t.MOVETYPE_LADDER) return false;
        if (pawn.BlindUntilTime > Server.CurrentTime) return false;
        if (FiredRecently(bot, 0.45f)) return false;
        var pos = pawn.AbsOrigin;
        if (pos == null) return false;
        float dx = pos.X - g.ProjectilePosition.X;
        float dy = pos.Y - g.ProjectilePosition.Y;
        float dz = (pos.Z + EyeZOf(pawn)) - g.ProjectilePosition.Z;
        if (!HumanNadeRules.IsHarmfulHandRange(g.GrenadeType, dx, dy, dz)) return false;
        return FacesThrowDirection(pawn, g);
    }

    private static (int Smokes, int Flashes, int HEs, int Molotovs, int Decoys) CountCarriedGrenades(CCSPlayerPawn pawn)
    {
        int smokes = 0, flashes = 0, hes = 0, mols = 0, decoys = 0;
        var weapons = pawn.WeaponServices?.MyWeapons;
        if (weapons == null) return (0, 0, 0, 0, 0);
        foreach (var h in weapons)
        {
            var w = h.Value;
            if (w == null || !w.IsValid) continue;
            switch (w.AttributeManager.Item.ItemDefinitionIndex)
            {
                case 45: smokes++; break;
                case 43: flashes++; break;
                case 44: hes++; break;
                case 46:
                case 48: mols++; break;
                case 47: decoys++; break;
            }
        }
        return (smokes, flashes, hes, mols, decoys);
    }

    private void TryReplay(CCSPlayerController bot, GrenadeData g, List<CCSPlayerController> allControllers)
    {
        if (_botNadesMode == "off" || _roundOver) return;
        var pawn = bot.PlayerPawn?.Value;
        if (pawn == null || !CanBotThrowState(bot, pawn, g)) return;

        var gtype = g.GrenadeType.ToLowerInvariant();
        if (gtype == "decoy") return;

        bool isCT = bot.TeamNum == (int)CsTeam.CounterTerrorist;
        var (wepName, wepDef) = GrenadeWeaponInfo(gtype, isCT);
        bool ownsRealGrenade = HasWeaponDef(pawn, wepDef);
        float buyTime = ConVar.Find("mp_buytime")?.GetPrimitiveValue<float>() ?? 20f;
        float elapsed = _freezeEndTime > 0f ? MathF.Max(0f, Server.CurrentTime - _freezeEndTime) : 0f;
        // Strict human parity: outside buy zone/time, bots can ONLY throw grenades they actually carry in inventory.
        if (!HumanNadeRules.CanAcquireForThrow(ownsRealGrenade, pawn.InBuyZone, elapsed, buyTime))
            return;
        if (_api == null) return;

        // Strict per-bot CS2 inventory cap across ALL modes (counting both already-thrown AND currently-carried grenades).
        uint botIdx = (uint)bot.Index;
        if (!_roundCountByBot.TryGetValue(botIdx, out var botCount))
            botCount = new RoundCounter();
        int maxFlash = ConVar.Find("ammo_grenade_limit_flashbang")?.GetPrimitiveValue<int>() ?? 2;
        if (!ownsRealGrenade)
        {
            var carried = CountCarriedGrenades(pawn);
            if (!HumanNadeRules.CanCarryMore(
                gtype,
                botCount.Smoke + carried.Smokes,
                botCount.Flash + carried.Flashes,
                botCount.HE + carried.HEs,
                botCount.Molotov + carried.Molotovs,
                maxFlash,
                carried.Decoys))
                return;
        }

        // Team limits in normal mode remain in addition to the per-bot cap.
        if (_botNadesMode == "normal")
        {
            int teamNum = bot.TeamNum;
            int teamSize = Math.Max(1, allControllers.Count(p => p.IsValid && p.IsBot && (int)p.TeamNum == teamNum));
            if (!_roundCountByTeam.TryGetValue(teamNum, out var teamCount)) teamCount = new RoundCounter();
            if (gtype is "flash" or "he" or "molotov" && teamCount.Flash + teamCount.HE + teamCount.Molotov >= 3 * teamSize) return;
            if (gtype == "flash" && teamCount.Flash >= maxFlash * teamSize) return;
            int used = gtype switch { "smoke" => teamCount.Smoke, "he" => teamCount.HE, "molotov" => teamCount.Molotov, _ => 99 };
            if (gtype != "flash" && used >= teamSize) return;
        }

        // Before anything is paid or counted. The next try with this lineup comes a moment later, when the mates have moved on.
        if (gtype == "flash" && !FlashIsSafe(bot, g, allControllers, HumanNadeRules.DrawSeconds + FlashFlight))
        {
            RegisterProbFailCooldown(g.Id);
            return;
        }

        // Strict buy-time economy: if the bot already owns the real grenade in inventory, don't double-charge;
        // otherwise require and deduct real cash from buy-time allowance (never free past spend cap).
        int chargedCost = 0;
        if (!ownsRealGrenade)
        {
            var money = bot.InGameMoneyServices;
            if (money == null) return;
            var costTable = isCT ? CostCT : CostT;
            if (!costTable.TryGetValue(gtype, out int cost)) return;
            int locked = _roundNadeMoneyPerBot.GetValueOrDefault(botIdx, 0);
            bool isPoor = _poorBots.Contains(botIdx);
            int spendCap = GetRoundSpendCap(isCT, isPoor);
            int alreadySpent = _roundSpendPerBot.GetValueOrDefault(botIdx, 0);
            if (!HumanNadeRules.CanAffordStrict(money.Account, locked, alreadySpent, spendCap, cost)) return;

            money.Account -= cost;
            Utilities.SetStateChanged(bot, "CCSPlayerController", "m_pInGameMoneyServices");
            _roundSpendPerBot[botIdx] = alreadySpent + cost;
            SpendLockedNadeMoney(botIdx, cost);
            chargedCost = cost;
        }

        _replayBots.Add(botIdx);
        RegisterCooldown(g.Id, gtype);
        IncrementCount(gtype, bot.TeamNum);
        IncrementBotCount(gtype, botIdx);
        if ((_botNadesMode == "normal" || _botNadesMode == "less") && gtype == "smoke"
            && _freezeEndTime > 0f && Server.CurrentTime - _freezeEndTime < 5f)
        {
            _earlySmokeCountByTeam.TryGetValue(bot.TeamNum, out int cnt);
            _earlySmokeCountByTeam[bot.TeamNum] = cnt + 1;
        }

        BeginHumanThrow(bot, g, gtype, _throwReason, ownsRealGrenade, chargedCost, wepName, wepDef);
    }

    private void DecrementCount(string gtype, int teamNum)
    {
        if (!_roundCountByTeam.TryGetValue(teamNum, out var c)) return;
        switch (gtype.ToLowerInvariant())
        {
            case "flash": if (c.Flash > 0) c.Flash--; break;
            case "smoke": if (c.Smoke > 0) c.Smoke--; break;
            case "he": if (c.HE > 0) c.HE--; break;
            case "molotov": case "incgrenade": if (c.Molotov > 0) c.Molotov--; break;
        }
    }

    private void DecrementBotCount(string gtype, uint botIdx)
    {
        if (!_roundCountByBot.TryGetValue(botIdx, out var c)) return;
        switch (gtype.ToLowerInvariant())
        {
            case "flash": if (c.Flash > 0) c.Flash--; break;
            case "smoke": if (c.Smoke > 0) c.Smoke--; break;
            case "he": if (c.HE > 0) c.HE--; break;
            case "molotov": case "incgrenade": if (c.Molotov > 0) c.Molotov--; break;
        }
    }

    private static (string WeaponName, ushort DefIndex) GrenadeWeaponInfo(string gtype, bool isCt) => gtype switch
    {
        "smoke" => ("weapon_smokegrenade", (ushort)45),
        "flash" => ("weapon_flashbang", (ushort)43),
        "he" => ("weapon_hegrenade", (ushort)44),
        "molotov" or "incgrenade" => isCt ? ("weapon_incgrenade", (ushort)48) : ("weapon_molotov", (ushort)46),
        _ => ("weapon_smokegrenade", (ushort)45)
    };

    private static int BestGunDef(CCSPlayerPawn pawn)
    {
        int fallback = 0;
        var weapons = pawn.WeaponServices?.MyWeapons;
        if (weapons == null) return 0;
        foreach (var h in weapons)
        {
            var w = h.Value;
            if (w == null || !w.IsValid) continue;
            string name = w.DesignerName ?? "";
            if (!IsGun(name)) continue;
            int def = w.AttributeManager.Item.ItemDefinitionIndex;
            bool pistol = name.Contains("glock") || name.Contains("usp") || name.Contains("hkp2000")
                || name.Contains("p250") || name.Contains("deagle") || name.Contains("fiveseven")
                || name.Contains("tec9") || name.Contains("cz75") || name.Contains("elite") || name.Contains("revolver");
            if (!pistol) return def;
            if (fallback == 0) fallback = def;
        }
        return fallback;
    }

    private static bool HasWeaponDef(CCSPlayerPawn pawn, ushort defIndex)
    {
        var weapons = pawn.WeaponServices?.MyWeapons;
        if (weapons == null) return false;
        foreach (var h in weapons)
            if (h.Value is { IsValid: true } w && w.AttributeManager.Item.ItemDefinitionIndex == defIndex) return true;
        return false;
    }

    private static void RemoveGrenadeWeapon(CCSPlayerPawn pawn, ushort defIndex)
    {
        var weapons = pawn.WeaponServices?.MyWeapons;
        if (weapons == null) return;
        foreach (var h in weapons)
        {
            var w = h.Value;
            if (w == null || !w.IsValid || w.AttributeManager.Item.ItemDefinitionIndex != defIndex) continue;
            w.AcceptInput("Kill");
            return;
        }
    }

    // Cleans up a temporary grenade dropped onto the ground if the bot died during the 0.65s draw window.
    private static void RemoveDroppedTempGrenade(string wepName, NumVec3 nearPos)
    {
        try
        {
            foreach (var ent in Utilities.FindAllEntitiesByDesignerName<CBasePlayerWeapon>(wepName))
            {
                if (ent == null || !ent.IsValid || ent.OwnerEntity.Raw != uint.MaxValue) continue;
                var o = ent.AbsOrigin;
                if (o == null) continue;
                if (Dist3D(o.X, o.Y, o.Z, nearPos.X, nearPos.Y, nearPos.Z) < 120f)
                {
                    ent.AcceptInput("Kill");
                    return;
                }
            }
        }
        catch { }
    }

    // Real human throw cycle (100% engine-native throw, zero artificial projectile spawning):
    // 1) Equip real grenade weapon + hold still + aim smoothly to inverse-kinematics (aimPitch, aimYaw).
    // 2) After draw window, verify alive, uninterrupted, team-safe, AND grenade is actually active in hand.
    // 3) Pull pin and release via real InjectUsercmd (IN_ATTACK / IN_ATTACK2 / IN_JUMP) so CS2 spawns the
    //    real projectile with full weapon info and consumes the inventory item natively.
    // 4) Confirm weapon consumed, switch back to primary weapon, and release after re-equip window.
    private void BeginHumanThrow(CCSPlayerController bot, GrenadeData g, string gtype, string reason,
        bool ownsRealGrenade, int chargedCost, string wepName, ushort wepDef)
    {
        int slot = bot.Slot;
        uint botIdx = (uint)bot.Index;
        int? userId = bot.UserId;
        int teamNum = bot.TeamNum;
        int gen = _throwGen;
        var startOrigin = bot.PlayerPawn?.Value?.AbsOrigin;
        var startPos = startOrigin != null ? new NumVec3(startOrigin.X, startOrigin.Y, startOrigin.Z) : default;
        var throwInput = HumanNadeRules.ComputeThrowInput(new NumVec3(g.ProjectileVelocity.X, g.ProjectileVelocity.Y, g.ProjectileVelocity.Z));
        var throwDir = HumanNadeRules.DirectionOf(throwInput.AimPitch, throwInput.AimYaw);

        long moveHoldId = 0;
        bool gaveBoughtGrenade = false;
        int carriedBefore = 0;
        var pawn = bot.PlayerPawn?.Value;
        if (pawn == null || !pawn.IsValid)
        {
            AbortThrowCleanup(slot, botIdx, userId, teamNum, gen, gtype, wepName, wepDef, false, chargedCost, startPos);
            return;
        }
        try
        {
            if (!ownsRealGrenade && bot.GiveNamedItem(wepName) != nint.Zero)
                gaveBoughtGrenade = true;
            carriedBefore = CountWeaponDef(pawn, wepDef);
            if (carriedBefore <= 0 || _api == null)
            {
                AbortThrowCleanup(slot, botIdx, userId, teamNum, gen, gtype, wepName, wepDef, gaveBoughtGrenade, chargedCost, startPos);
                return;
            }
            _api.SuppressUsercmd(slot, InAttackButton | InAttack2Button, RealMs(0.52f));
            _api.Lock(slot, BotControllerApi.LockTarget.Slot4);
            _api.SwitchBotWeapon(slot, wepDef);
            moveHoldId = _api.StartUsercmdMovement(slot, 0f, 0f);
            if (pawn.Bot is { } brain && pawn.AbsOrigin is { } o)
            {
                var eye = new NumVec3(o.X, o.Y, o.Z + EyeZOf(pawn));
                AimBotForThrow(brain, eye + throwDir * 600f, 1.6f);
            }
        }
        catch (Exception ex)
        {
            Server.PrintToConsole($"[HumanNades] draw prep warning: {ex.Message}");
            AbortThrowCleanup(slot, botIdx, userId, teamNum, gen, gtype, wepName, wepDef, gaveBoughtGrenade, chargedCost, startPos);
            return;
        }

        // Pin-pull & release stage after grenade equip + aim lineup (0.60s).
        AddTimer(0.60f, () =>
        {
            var b = Utilities.GetPlayerFromSlot(slot);
            var p = b?.PlayerPawn?.Value;
            bool validBot = b != null && b.IsValid && b.UserId == userId;

            _throwReason = reason;
            var activeWep = p?.WeaponServices?.ActiveWeapon.Value;
            bool activeOk = activeWep != null && activeWep.IsValid && activeWep.AttributeManager.Item.ItemDefinitionIndex == wepDef;
            if (gen != _throwGen || _roundOver || !validBot || p == null || !activeOk || !CanBotThrowState(b!, p, g)
                || gtype == "flash" && !FlashIsSafe(b!, g, Utilities.GetPlayers(), FlashFlight)
                || HumanNadeRules.IsHarmfulType(gtype) && !HarmfulThrowIsSafe(b!, p, g, Utilities.GetPlayers()))
            {
                if (moveHoldId > 0) try { _api?.CancelUsercmdMovement(slot, moveHoldId); } catch { }
                AbortThrowCleanup(slot, botIdx, userId, teamNum, gen, gtype, wepName, wepDef, gaveBoughtGrenade, chargedCost, startPos);
                return;
            }

            // Refresh exact lineup aim through pin-pull and release.
            if (p.Bot is { } brain && p.AbsOrigin is { } o)
            {
                var eye = new NumVec3(o.X, o.Y, o.Z + EyeZOf(p));
                AimBotForThrow(brain, eye + throwDir * 600f, 0.55f);
            }

            try
            {
                // Arm CS2's native CBaseCSGrenade state machine directly on the equipped weapon entity so CS2's own
                // ThrowGrenade() launches the real projectile from the bot's eye/aim with full weapon metadata and inventory consumption.
                _nativeThrown.Remove(botIdx);
                var nade = activeWep!.As<CBaseCSGrenade>();
                float now = Server.CurrentTime;
                nade.Redraw = false;
                nade.PinPulled = true;
                nade.PinPullTime = now;
                nade.ThrowStrength = throwInput.Mode switch
                {
                    HumanNadeRules.ThrowMode.Right => 0.0f,
                    HumanNadeRules.ThrowMode.Medium => 0.5f,
                    _ => 1.0f
                };
                nade.ThrowTime = now + 0.14f;
                if (throwInput.Mode == HumanNadeRules.ThrowMode.JumpLeft)
                {
                    nade.JumpThrow = true;
                    _api?.InjectUsercmd(slot, InJumpButton, RealMs(0.10f));
                }
            }
            catch (Exception ex)
            {
                Server.PrintToConsole($"[HumanNades] real throw arm warning: {ex.Message}");
                if (moveHoldId > 0) try { _api?.CancelUsercmdMovement(slot, moveHoldId); } catch { }
                AbortThrowCleanup(slot, botIdx, userId, teamNum, gen, gtype, wepName, wepDef, gaveBoughtGrenade, chargedCost, startPos);
                return;
            }

            _throwReason = reason;
            LogThrow(b!, g);

            // Release movement hold & verify native grenade consumption after CS2 ThrowGrenade() executes (0.14s + 0.34s margin).
            AddTimer(0.48f, () =>
            {
                if (moveHoldId > 0) try { _api?.CancelUsercmdMovement(slot, moveHoldId); } catch { }
                try { _api?.Unlock(slot, BotControllerApi.LockKind.Weapon); } catch { }
                var b2 = Utilities.GetPlayerFromSlot(slot);
                var p2 = b2?.PlayerPawn?.Value;
                bool aliveSame = gen == _throwGen && !_roundOver && b2 != null && b2.IsValid && b2.UserId == userId && p2 != null && p2.IsValid && b2.PawnIsAlive;
                if (!aliveSame)
                {
                    AbortThrowCleanup(slot, botIdx, userId, teamNum, gen, gtype, wepName, wepDef, gaveBoughtGrenade, chargedCost, startPos);
                    return;
                }
                bool thrown = _nativeThrown.Remove(botIdx) || CountWeaponDef(p2!, wepDef) < carriedBefore;
                if (thrown)
                {
                    _realThrowsOk++;
                    if (_realThrowsOk % 5 == 1)
                        Server.PrintToConsole($"[HumanNades] real_throw confirmed ok={_realThrowsOk} aborted={_realThrowsAborted} type={gtype}");
                    int gunDef = BestGunDef(p2!);
                    if (gunDef > 0) try { _api?.SwitchBotWeapon(slot, gunDef); } catch { }
                    AddTimer(0.55f, () =>
                    {
                        if (gen == _throwGen) _replayBots.Remove(botIdx);
                    }, TimerFlags.STOP_ON_MAPCHANGE);
                }
                else
                {
                    // Native release did not consume the grenade (interrupted/blocked): clean up & refund consistently.
                    AbortThrowCleanup(slot, botIdx, userId, teamNum, gen, gtype, wepName, wepDef, gaveBoughtGrenade, chargedCost, startPos);
                }
            }, TimerFlags.STOP_ON_MAPCHANGE);
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    private static int CountWeaponDef(CCSPlayerPawn pawn, ushort defIndex)
    {
        int count = 0;
        var weapons = pawn.WeaponServices?.MyWeapons;
        if (weapons == null) return 0;
        foreach (var h in weapons)
            if (h.Value is { IsValid: true } w && w.AttributeManager.Item.ItemDefinitionIndex == defIndex) count++;
        return count;
    }

    private void AbortThrowCleanup(int slot, uint botIdx, int? userId, int teamNum, int gen, string gtype,
        string wepName, ushort wepDef, bool gaveBoughtGrenade, int chargedCost, NumVec3 startPos)
    {
        _realThrowsAborted++;
        try { _api?.Unlock(slot, BotControllerApi.LockKind.Weapon); } catch { }
        var b = Utilities.GetPlayerFromSlot(slot);
        var p = b?.PlayerPawn?.Value;
        bool validBot = b != null && b.IsValid && b.UserId == userId;

        if (gaveBoughtGrenade)
        {
            if (validBot && p != null && p.IsValid && b!.PawnIsAlive)
                try { RemoveGrenadeWeapon(p, wepDef); } catch { }
            else
                RemoveDroppedTempGrenade(wepName, startPos);
        }
        if (gen == _throwGen && !_roundOver && validBot && b!.PawnIsAlive)
        {
            if (chargedCost > 0 && b.InGameMoneyServices is { } m)
            {
                m.Account += chargedCost;
                Utilities.SetStateChanged(b, "CCSPlayerController", "m_pInGameMoneyServices");
                _roundSpendPerBot[botIdx] = Math.Max(0, _roundSpendPerBot.GetValueOrDefault(botIdx) - chargedCost);
                _roundNadeMoneyPerBot[botIdx] = _roundNadeMoneyPerBot.GetValueOrDefault(botIdx) + chargedCost;
            }
            DecrementCount(gtype, teamNum);
            DecrementBotCount(gtype, botIdx);
        }
        if (validBot && p != null && p.IsValid && b!.PawnIsAlive)
        {
            int backDef = BestGunDef(p);
            if (backDef > 0) try { _api?.SwitchBotWeapon(slot, backDef); } catch { }
        }
        _replayBots.Remove(botIdx);
    }
}
