using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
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

    // ═══════════════════════════════════════════════════════════
    //  Human-Rule Grenade Throw Cycle
    //  Strict CS2 player parity:
    //  - Real per-bot inventory limits including carried grenades (1 smoke, 1 HE, 1 molly, <=2 flashes, <=4 total)
    //  - If bot already owns the grenade in inventory, consumes that real item without double-charging
    //  - Strict buy-time cash deduction when buying from reserve (no free grenades past spend cap)
    //  - Cannot throw while planting, defusing, on a ladder, blinded, firing, or facing away
    //  - Real 0.65s draw + pin-pull vulnerability (movement held, attack suppressed, grenade equipped)
    //  - Clean temp-grenade cleanup on round end / abort / death (including dropped world items) + refund on live abort
    //  - Real 0.85s post-throw rifle re-equip vulnerability (attack suppressed)
    //  - No teammate/self flash immunity, no decoy-flash loop
    // ═══════════════════════════════════════════════════════════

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
        if (!HumanNadeRules.IsWithinHandRange(dx, dy, dz)) return false;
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

    // Real human throw cycle:
    // 1) Equip grenade + suppress fire + stop briefly (0.65s draw & pin pull).
    // 2) Re-verify alive, uninterrupted, facing throw direction & within 52u hand range.
    //    On abort/round-end: clean up temp grenade (and dropped world item if dead), refund if alive abort.
    // 3) Release projectile from bot's eye/hand, consume the grenade weapon (real or temp), switch back to rifle (0.85s deploy).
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

        long moveHoldId = 0;
        bool gaveTempGrenade = false;
        var pawn = bot.PlayerPawn?.Value;
        if (pawn != null && pawn.IsValid)
        {
            try
            {
                if (!ownsRealGrenade && bot.GiveNamedItem(wepName) != nint.Zero)
                    gaveTempGrenade = true;
                _api?.SuppressUsercmd(slot, InAttackButton, RealMs(HumanNadeRules.TotalCycleSeconds));
                _api?.SwitchBotWeapon(slot, wepDef);
                if (_api != null) moveHoldId = _api.StartUsercmdMovement(slot, 0f, 0f);
            }
            catch (Exception ex) { Server.PrintToConsole($"[HumanNades] draw prep warning: {ex.Message}"); }
        }

        AddTimer(HumanNadeRules.DrawSeconds, () =>
        {
            if (moveHoldId > 0)
            {
                try { _api?.CancelUsercmdMovement(slot, moveHoldId); } catch { }
            }

            var b = Utilities.GetPlayerFromSlot(slot);
            var p = b?.PlayerPawn?.Value;
            bool validBot = b != null && b.IsValid && b.UserId == userId;

            _throwReason = reason;
            // The second look with the grenade in the hand: did a mate step into it meanwhile?
            if (gen != _throwGen || _roundOver || !validBot || p == null || !CanBotThrowState(b!, p, g)
                || gtype == "flash" && !FlashIsSafe(b!, g, Utilities.GetPlayers(), FlashFlight))
            {
                // Always clean up temp grenade BEFORE returning so it never leaks into the next round or onto the ground.
                if (gaveTempGrenade)
                {
                    if (validBot && p != null && p.IsValid && b!.PawnIsAlive)
                        try { RemoveGrenadeWeapon(p, wepDef); } catch { }
                    else
                        RemoveDroppedTempGrenade(wepName, startPos);
                }
                // Refund cash and counts if aborted before release while alive in the same round.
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
                return;
            }

            _throwReason = reason;
            LogThrow(b!, g);
            SpawnProjectile(b!, g);

            // Always consume the grenade item (both real owned grenades and temporary draw grenades) so it can never be thrown twice.
            if (ownsRealGrenade || gaveTempGrenade)
                try { RemoveGrenadeWeapon(p, wepDef); } catch { }

            int gunDef = BestGunDef(p);
            if (gunDef > 0)
                try { _api?.SwitchBotWeapon(slot, gunDef); } catch { }

            AddTimer(HumanNadeRules.ReequipSeconds, () =>
            {
                if (gen == _throwGen) _replayBots.Remove(botIdx);
            }, TimerFlags.STOP_ON_MAPCHANGE);
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    // Creates the grenade projectile at the bot's hand/eye (within tight 52u hand radius).
    private void SpawnProjectile(CCSPlayerController bot, GrenadeData g)
    {
        static ushort GetItemIndex(string t) => t switch
        {
            "smoke"   => 45,
            "flash"   => 43,
            "he"      => 44,
            _         => 45,
        };

        var gtype = g.GrenadeType.ToLowerInvariant();
        if (gtype == "decoy") return;

        var velocity = new Vector(g.ProjectileVelocity.X, g.ProjectileVelocity.Y, g.ProjectileVelocity.Z);
        float yaw = MathF.Atan2(velocity.Y, velocity.X) * (180f / MathF.PI);
        float hDist = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y);
        float pitch = -MathF.Atan2(velocity.Z, hDist) * (180f / MathF.PI);
        var angles = new QAngle(pitch, yaw, 0f);
        var teamNum = bot.TeamNum;
        var itemDef = (int)GetItemIndex(gtype);

        Server.NextFrame(() =>
        {
            try
            {
                var botPawn = bot.PlayerPawn?.Value;
                if (botPawn == null || !botPawn.IsValid || !bot.PawnIsAlive || botPawn.AbsOrigin == null)
                    return;

                var eye = new NumVec3(botPawn.AbsOrigin.X, botPawn.AbsOrigin.Y, botPawn.AbsOrigin.Z + EyeZOf(botPawn));
                var rec = new NumVec3(g.ProjectilePosition.X, g.ProjectilePosition.Y, g.ProjectilePosition.Z);
                var rel = HumanNadeRules.ReleaseOrigin(eye, rec);
                var origin = new Vector(rel.X, rel.Y, rel.Z);

                if (gtype == "flash")
                {
                    var flash = Utilities.CreateEntityByName<CFlashbangProjectile>("flashbang_projectile");
                    if (flash == null) return;
                    flash.TeamNum             = teamNum;
                    flash.Thrower.Raw         = botPawn.EntityHandle.Raw;
                    flash.OriginalThrower.Raw = botPawn.EntityHandle.Raw;
                    flash.OwnerEntity.Raw     = botPawn.EntityHandle.Raw;
                    flash.InitialPosition.X   = origin.X;
                    flash.InitialPosition.Y   = origin.Y;
                    flash.InitialPosition.Z   = origin.Z;
                    flash.InitialVelocity.X   = velocity.X;
                    flash.InitialVelocity.Y   = velocity.Y;
                    flash.InitialVelocity.Z   = velocity.Z;
                    flash.Elasticity          = 0.33f;
                    flash.Teleport(origin, angles, velocity);
                    flash.DispatchSpawn();
                    flash.Teleport(origin, angles, velocity);
                    AnnounceGrenadeThrow(bot, gtype);
                    return;
                }

                if (gtype == "smoke")
                {
                    var smoke = _smokeCreate.Invoke(
                        origin.Handle, origin.Handle,
                        velocity.Handle, velocity.Handle,
                        botPawn.Handle, itemDef, teamNum);
                    if (smoke == null || !smoke.IsValid) return;
                    smoke.TeamNum             = teamNum;
                    smoke.Thrower.Raw         = botPawn.EntityHandle.Raw;
                    smoke.OriginalThrower.Raw = botPawn.EntityHandle.Raw;
                    smoke.OwnerEntity.Raw     = botPawn.EntityHandle.Raw;
                    AnnounceGrenadeThrow(bot, gtype);
                    return;
                }

                if (gtype == "he")
                {
                    var he = _heCreate.Invoke(
                        origin.Handle, origin.Handle,
                        velocity.Handle, velocity.Handle,
                        botPawn.Handle, itemDef);
                    if (he == null || !he.IsValid) return;
                    he.TeamNum             = teamNum;
                    he.Thrower.Raw         = botPawn.EntityHandle.Raw;
                    he.OriginalThrower.Raw = botPawn.EntityHandle.Raw;
                    he.OwnerEntity.Raw     = botPawn.EntityHandle.Raw;
                    AnnounceGrenadeThrow(bot, gtype);
                    return;
                }

                if (gtype is "molotov" or "incgrenade")
                {
                    int molotovItemDef = (teamNum == (int)CsTeam.CounterTerrorist) ? 48 : 46;
                    var molotov = _molotovCreate.Invoke(
                        origin.Handle, origin.Handle,
                        velocity.Handle, velocity.Handle,
                        botPawn.Handle, molotovItemDef);
                    if (molotov == null || !molotov.IsValid) return;
                    molotov.TeamNum             = teamNum;
                    molotov.Thrower.Raw         = botPawn.EntityHandle.Raw;
                    molotov.OriginalThrower.Raw = botPawn.EntityHandle.Raw;
                    molotov.OwnerEntity.Raw     = botPawn.EntityHandle.Raw;
                    AnnounceGrenadeThrow(bot, gtype);
                    return;
                }
            }
            catch (Exception ex)
            {
                Server.PrintToConsole($"[NadeSystem] SpawnProjectile error: {ex.Message}");
            }
        });
    }
}
