using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

internal enum EnemyBuy { Unknown, Pistol, Eco, Force, Full }

// Money rules every player knows. Read from the server's cash cvars, so custom rule sets stay correct.
internal readonly record struct EconRules(int LossBase, int LossStep, int WinElimination, int WinBomb, int PlantBonus, int StartLosses);

// What a team can work out about the other side's economy: round results, loss bonus, plants, the killfeed and
// guns it was shot with or heard. It has no access to real accounts or inventories by design.
internal sealed class EnemyEconomyIntel
{
    // The game stops counting here (mp_consecutive_loss_max), so one win after a long streak already lowers the bonus.
    private const int MaxLossCount = 4;

    private sealed class Side
    {
        public bool Known;
        public int LossCount = 1;
        public double Money = 800;
        public double Carry;          // share of players that kept their gear from the last round
        public int CarriedRifles;     // observed rifles whose owner survived the last round
        public int Kills;
        public double KillReward;
        public bool Planted;
        public EnemyBuy Expected = EnemyBuy.Unknown;
        public readonly Dictionary<int, string> Guns = new();
        public readonly HashSet<int> Dead = new();
    }

    private readonly Side _t = new();
    private readonly Side _ct = new();
    private bool _hasResult;
    private bool _tWon;
    private bool _bombWin;
    private bool _timeWin;

    private Side Of(bool ct) => ct ? _ct : _t;

    public void Reset()
    {
        ResetSide(ct: false, 800, 1, known: false);
        ResetSide(ct: true, 800, 1, known: false);
        _hasResult = false;
    }

    // Pistol round or overtime start: both are visible to everybody, and the money is fixed by the rules.
    public void ResetSide(bool ct, int money, int startLosses, bool known = true)
    {
        var s = Of(ct);
        s.Known = known;
        s.LossCount = Math.Clamp(startLosses, 0, MaxLossCount);
        s.Money = money;
        s.Carry = 0;
        s.CarriedRifles = s.Kills = 0;
        s.KillReward = 0;
        s.Planted = false;
        s.Guns.Clear();
        s.Dead.Clear();
        s.Expected = !known ? EnemyBuy.Unknown : money <= 1000 ? EnemyBuy.Pistol : EnemyBuy.Full;
    }

    public void NoteGun(bool ct, int slot, string weapon) => Of(ct).Guns[slot] = weapon;
    public void NotePlant() => _t.Planted = true;

    public void NoteDeath(bool ct, int slot)
    {
        Of(ct).Dead.Add(slot);
        Of(ct).Guns.Remove(slot);
    }

    public void NoteKill(bool killerCt, int reward)
    {
        Of(killerCt).Kills++;
        Of(killerCt).KillReward += reward;
    }

    public void NoteRoundEnd(bool tWon, bool bombWin, bool timeWin)
    {
        _hasResult = true;
        _tWon = tWon;
        _bombWin = bombWin;
        _timeWin = timeWin;
    }

    // Called at the next round start, when deaths after the round end are counted as well.
    public void Settle(int tPlayers, int ctPlayers, Func<string, bool> isRifle, in EconRules rules)
    {
        if (_hasResult)
        {
            SettleSide(_t, ct: false, _tWon, tPlayers, isRifle, in rules);
            SettleSide(_ct, ct: true, !_tWon, ctPlayers, isRifle, in rules);
        }
        _hasResult = false;
        foreach (var s in new[] { _t, _ct })
        {
            s.Guns.Clear();
            s.Dead.Clear();
            s.Kills = 0;
            s.KillReward = 0;
            s.Planted = false;
        }
    }

    private void SettleSide(Side s, bool ct, bool won, int players, Func<string, bool> isRifle, in EconRules rules)
    {
        int n = Math.Max(1, players);
        double survivors = Math.Clamp(n - s.Dead.Count, 0, n) / (double)n;

        double wanted = s.Expected switch
        {
            EnemyBuy.Full => ct ? 4700 : 4300,
            EnemyBuy.Force => s.Money * 0.85,
            EnemyBuy.Eco => 300,
            _ => s.Money * 0.9
        };
        s.Money -= Math.Min(s.Money, wanted * (1.0 - s.Carry));

        double income;
        if (won)
        {
            income = _bombWin ? rules.WinBomb : rules.WinElimination;
            s.LossCount = Math.Max(0, s.LossCount - 1);
        }
        else
        {
            income = rules.LossBase + rules.LossStep * s.LossCount;
            s.LossCount = Math.Min(MaxLossCount, s.LossCount + 1);
            if (!ct && s.Planted) income += rules.PlantBonus;
            // Terrorists who stay alive when the clock runs out get no loss bonus.
            if (!ct && _timeWin) income *= 1.0 - survivors;
        }
        s.Money = Math.Clamp(s.Money + income + s.KillReward / n, 0, 16000);
        s.Carry = s.Expected is EnemyBuy.Full or EnemyBuy.Force or EnemyBuy.Unknown ? survivors : 0;
        s.CarriedRifles = s.Guns.Values.Count(isRifle);

        double worth = s.Money + s.Carry * 3000;
        s.Known = true;
        s.Expected = worth >= (ct ? 4200 : 3700) ? EnemyBuy.Full : worth >= (ct ? 2200 : 2000) ? EnemyBuy.Force : EnemyBuy.Eco;
    }

    public EnemyBuy Expected(bool enemyCt) => Of(enemyCt).Expected;
    public int EstimatedMoney(bool enemyCt) => (int)(Math.Round(Of(enemyCt).Money / 50.0) * 50);
    public int LossCount(bool enemyCt) => Of(enemyCt).LossCount;

    // null = nothing known yet
    public bool? ExpectsRifles(bool enemyCt)
    {
        var s = Of(enemyCt);
        if (!s.Known) return null;
        return s.Expected == EnemyBuy.Full || s.CarriedRifles >= 2 || (s.Expected == EnemyBuy.Force && s.CarriedRifles >= 1);
    }

    public string Describe(bool enemyCt)
    {
        var s = Of(enemyCt);
        return s.Known
            ? $"{(enemyCt ? "CT" : "T")}~${EstimatedMoney(enemyCt)}/{s.Expected.ToString().ToLowerInvariant()} loss={s.LossCount} rifles_kept={s.CarriedRifles}"
            : $"{(enemyCt ? "CT" : "T")}=unknown";
    }
}

internal readonly record struct ShotCycle(int BurstMin, int BurstMax, float PauseMs, bool Smg);

// OnlySlot = the bot that knows about it: it heard the sound, was hit from there or noticed where a teammate fell.
internal readonly record struct Threat(Vector3 Pos, float At, float Radius, float Weight, bool ByCt, int SourceSlot, int OnlySlot);

internal sealed class DuelHotspot
{
    public Vector3 Aim { get; set; }
    public int Hits { get; set; }
}

public sealed partial class HumanBotsPlugin
{
    // ==================================================================
    // Rank-scaled engine aim spring and vision
    // ==================================================================

    private const string CvarYawSpeed = "nav_smooth_spring_yaw_rotation_speed";
    private const string CvarVision = "bot_max_vision_distance_override";
    private const string CvarDot = "nav_potentially_visible_dot_tolerance";

    private static readonly (int Elo, double Yaw, double Vision, double Dot)[] AimFeelCurve =
    [
        (3000, 210, 1800, 0.72),
        (5000, 260, 2100, 0.68),
        (10000, 330, 2450, 0.62),
        (15000, 420, 2800, 0.56),
        (20000, 540, 3200, 0.50),
        (25000, 660, 3600, 0.44),
        (32000, 820, 4500, 0.35),
    ];

    private sealed class SavedCvar
    {
        public double Original { get; set; }
        public double Applied { get; set; } // as read back, because the engine may clamp
    }

    private readonly Dictionary<string, SavedCvar> _savedCvars = new();
    private readonly HashSet<string> _cvarsLogged = new();
    private double _aimFeel = 1.0;
    private RankSpec? _aimCvarRank;

    private static (double Yaw, double Vision, double Dot) AimFeelFor(int elo)
    {
        var c = AimFeelCurve;
        if (elo <= c[0].Elo) return (c[0].Yaw, c[0].Vision, c[0].Dot);
        for (int i = 1; i < c.Length; i++)
        {
            if (elo > c[i].Elo) continue;
            double f = (elo - c[i - 1].Elo) / (double)(c[i].Elo - c[i - 1].Elo);
            double Mix(double a, double b) => a + (b - a) * f;
            return (Mix(c[i - 1].Yaw, c[i].Yaw), Mix(c[i - 1].Vision, c[i].Vision), Mix(c[i - 1].Dot, c[i].Dot));
        }
        return (c[^1].Yaw, c[^1].Vision, c[^1].Dot);
    }

    // These cvars are global, so mixed lobbies use the match average rank.
    private void ApplyAimCvars(RankSpec rank)
    {
        _aimCvarRank = rank;
        var (yaw, vision, dot) = AimFeelFor(rank.Elo);
        var applied = new List<string>();
        var skipped = new List<string>();
        SetEngineCvar(CvarYawSpeed, Math.Round(yaw * _aimFeel), applied, skipped);
        SetEngineCvar(CvarVision, Math.Round(vision * _aimFeel), applied, skipped);
        // Higher dot = narrower view cone, so a softer feel moves it up.
        SetEngineCvar(CvarDot, Math.Round(Math.Clamp(dot + (1.0 - _aimFeel) * 0.2, -1.0, 0.9), 3), applied, skipped);
        if (applied.Count + skipped.Count == 0) return;
        Log($"aim cvars for {rank.Id} (feel {_aimFeel.ToString("0.00", CultureInfo.InvariantCulture)}): applied {(applied.Count > 0 ? string.Join(", ", applied) : "none")}"
            + (skipped.Count > 0 ? $" | skipped {string.Join(", ", skipped)}" : ""));
    }

    // applied/skipped only receive cvars that were not logged yet.
    private void SetEngineCvar(string name, double value, List<string> applied, List<string> skipped)
    {
        string? problem = null;
        double before = 0;
        try
        {
            var cvar = FindCvar(name);
            if (cvar == null) problem = "not in this CS2 build";
            else if (ReadCvar(cvar) is not { } current) problem = $"unsupported type {cvar.Type}";
            else
            {
                before = current;
                // A changed value means a config was executed since; that is the state to restore later.
                if (!_savedCvars.TryGetValue(name, out var saved)) _savedCvars[name] = saved = new SavedCvar { Original = current, Applied = current };
                else if (!SameValue(current, saved.Applied)) saved.Original = current;
                WriteCvar(cvar, value);
                saved.Applied = ReadCvar(cvar) ?? value;
            }
        }
        catch (Exception ex) { problem = ex.Message; }

        if (!_cvarsLogged.Add(name)) return;
        if (problem != null) skipped.Add($"{name} ({problem})");
        else applied.Add(FormattableString.Invariant($"{name}={value} (was {before})"));
    }

    private void RestoreAimCvars()
    {
        foreach (var (name, saved) in _savedCvars)
        {
            try
            {
                var cvar = FindCvar(name);
                // Somebody else changed it after us: leave their value alone.
                if (cvar == null || ReadCvar(cvar) is not { } current || !SameValue(current, saved.Applied)) continue;
                WriteCvar(cvar, saved.Original);
            }
            catch (Exception ex) { Log($"WARNING could not restore {name}: {ex.Message}"); }
        }
        _savedCvars.Clear();
        _aimCvarRank = null;
    }

    private static bool SameValue(double a, double b) => Math.Abs(a - b) <= 0.001 * Math.Max(1.0, Math.Abs(a));

    // The type argument does not matter for the lookup; the real type is read from the cvar itself.
    private static ConVarBase? FindCvar(string name) => ConVar<float>.Find(name);

    private static double? ReadCvar(ConVarBase c) => c.Type switch
    {
        ConVarType.Float32 => c.As<float>().Value,
        ConVarType.Float64 => c.As<double>().Value,
        ConVarType.Int16 => c.As<short>().Value,
        ConVarType.UInt16 => c.As<ushort>().Value,
        ConVarType.Int32 => c.As<int>().Value,
        ConVarType.UInt32 => c.As<uint>().Value,
        ConVarType.Int64 => c.As<long>().Value,
        _ => null
    };

    private static void WriteCvar(ConVarBase c, double value)
    {
        switch (c.Type)
        {
            case ConVarType.Float32: c.As<float>().Value = (float)value; break;
            case ConVarType.Float64: c.As<double>().Value = value; break;
            case ConVarType.Int16: c.As<short>().Value = (short)value; break;
            case ConVarType.UInt16: c.As<ushort>().Value = (ushort)value; break;
            case ConVarType.Int32: c.As<int>().Value = (int)value; break;
            case ConVarType.UInt32: c.As<uint>().Value = (uint)value; break;
            case ConVarType.Int64: c.As<long>().Value = (long)value; break;
        }
    }

    [ConsoleCommand("humanbots_aim_feel", "Bot turn speed and vision feel: humanbots_aim_feel <0.5..1.5> (1.0 = calibrated)")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdAimFeel(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (IsAuthorized(caller, cmd)) SetAimFeel(cmd.ArgCount >= 2 ? cmd.GetArg(1) : null, Answerer(cmd));
    }

    private void SetAimFeel(string? arg, Action<string> reply)
    {
        if (arg != null)
        {
            if (!double.TryParse(arg.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double feel)
                || feel is not (>= 0.5 and <= 1.5))
            {
                reply("[HumanBots] aim feel must be between 0.5 (softer) and 1.5 (sharper), default 1.0");
                return;
            }
            _aimFeel = feel;
            // Before the first round there is no rank to scale yet; the round start applies it.
            if (IsEnabled && _aimCvarRank is { } rank) ApplyAimCvars(rank);
        }
        reply($"[HumanBots] aim_feel={_aimFeel.ToString("0.00", CultureInfo.InvariantCulture)}");
    }

    // ==================================================================
    // Weapon-specific burst pacing
    // ==================================================================

    private static ShotCycle CycleOf(string weapon) => weapon.ToLowerInvariant() switch
    {
        "ak47" => new(4, 6, 95f, false),
        "m4a1" => new(5, 7, 80f, false),
        "m4a1_silencer" => new(4, 5, 75f, false),
        "galilar" or "famas" => new(5, 7, 85f, false),
        "aug" or "sg556" => new(4, 6, 85f, false),
        "mp9" or "mac10" => new(9, 14, 60f, true),
        "p90" or "bizon" => new(11, 17, 60f, true),
        "mp7" or "mp5sd" or "ump45" => new(8, 12, 70f, true),
        _ => new(4, 6, 90f, false)
    };

    // The weapon_fire name of an M4A1-S can be the base class name; the item index is exact.
    private static string BurstWeaponOf(CCSPlayerController shooter, string weapon)
    {
        if (!weapon.Equals("m4a1", StringComparison.OrdinalIgnoreCase)) return weapon;
        var active = shooter.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
        return active != null && active.IsValid && active.AttributeManager.Item.ItemDefinitionIndex == 60 ? "m4a1_silencer" : weapon;
    }

    private int RollBurstCap(BotRoundState st, float enemyDist)
    {
        var cycle = CycleOf(st.BurstWeapon);
        // Tappers (high Tapping relative to Spray) fire crisp 1-3 bullet taps/short bursts;
        // Spray specialists (high Spray relative to Tapping) hold longer controlled sprays.
        float tapSkill = st.Skills[Skill.Tapping];
        float spraySkill = st.Skills[Skill.Spray];
        double scale = st.Skills.EloOf(Skill.Spray) switch
        {
            < 7500 => 1.85,   // p5k, c_s2, c_se: wilder longer sprays
            < 12500 => 1.40,  // p10k, c_gn2
            < 17500 => 1.12,  // p15k, c_mg1
            < 22000 => 1.00,  // p20k, c_dmg
            _ => 0.92         // p25k, c_lem, c_ge, pro
        };
        // Differentiate individual players within the same rank: tapper -> shorter bursts, sprayer -> controlled longer bursts.
        double styleDelta = Math.Clamp(1.0 + (spraySkill - tapSkill) * 1.4, 0.55, 1.55);
        if (cycle.Smg)
        {
            scale = 1.0 + (scale - 1.0) * 0.5;
            styleDelta = 1.0 + (styleDelta - 1.0) * 0.4;
        }
        int cap = (int)Math.Round(_rng.Next(cycle.BurstMin, cycle.BurstMax + 1) * scale * styleDelta * st.Pers.BurstScale);
        // Dedicated tappers on rifles occasionally fire crisp 1-2 bullet taps.
        int minShots = !cycle.Smg && tapSkill - spraySkill > 0.10f ? 1 : 2;
        cap = Math.Max(minShots, cap);
        // Now and then somebody holds the trigger far too long.
        return _rng.NextDouble() < MistakeRules.OversprayChance(st.Skills.EloOf(Skill.Spray), enemyDist, cycle.Smg) ? Math.Max(cap, _rng.Next(10, 17)) : cap;
    }

    // Seconds without fire after a burst. Better players wait for the full recoil reset and use it for a side step.
    private float RollBurstPause(BotRoundState st)
    {
        // Tappers wait longer for the recoil reset than sprayers of the same rank.
        float style = Math.Clamp(1f + (st.Skills[Skill.Tapping] - st.Skills[Skill.Spray]) * 0.55f, 0.80f, 1.30f);
        return style * MistakeRules.BurstPauseSeconds(
            st.Skills.EloOf(Skill.Spray),
            CycleOf(st.BurstWeapon).PauseMs,
            (float)st.Pers.BurstScale,
            (float)_rng.NextDouble());
    }

    // ==================================================================
    // Observable enemy economy
    // ==================================================================

    private readonly EnemyEconomyIntel _econ = new();
    private static readonly HashSet<string> SilencedWeapons = new(StringComparer.OrdinalIgnoreCase) { "m4a1_silencer", "usp_silencer", "mp5sd" };

    private void RegisterCombatIntel()
    {
        On<EventWeaponFire>(OnIntelWeaponFire);
        On<EventPlayerHurt>(OnIntelHurt);
        On<EventPlayerDeath>(OnIntelDeath);
        On<EventPlayerFootstep>((e, _) => { HearStep(e.Userid, float.MaxValue, step: true); return HookResult.Continue; });
        On<EventPlayerSound>((e, _) => { HearStep(e.Userid, Math.Clamp(e.Radius, 200, 1500), e.Step); return HookResult.Continue; });
        On<EventGrenadeThrown>(OnGrenadeThrown);
        On<EventBombBeginplant>((e, _) => { NoteObjective(e.Userid); return HookResult.Continue; });
        On<EventBombBegindefuse>((e, _) => { NoteObjective(e.Userid); return HookResult.Continue; });
        RegisterListener<Listeners.OnTick>(() => Measured(nameof(JudgeNativeNoises), JudgeNativeNoises));
    }

    private void NoteObjective(CCSPlayerController? p)
    {
        if (_round.Count == 0 || p is not { IsValid: true }) return;
        float now = Server.CurrentTime;
        NoiseOf(p.Slot).ObjectiveAt = now;
        // Audible plant/defuse sound gives nearby opposing bots a directional bearing (never concealed exact wall coordinates)
        // so they look toward the sound instead of running back-first away from it.
        if (PositionOf(p) is not { } pos || p.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist)) return;
        bool actorCt = p.Team == CsTeam.CounterTerrorist;
        float range = actorCt ? DefuseRules.DefuseHeardRange : HearsPlant;
        foreach (var u in _cachedUnits)
        {
            if (u.IsCt == actorCt || !_round.TryGetValue(u.Slot, out var st)) continue;
            if (Vector3.Distance(u.Pos, pos) > range) continue;
            NoteDirection(st, u.Pos, pos, now, shot: true, silenced: false, hit: false);
            _clearMem.InvalidateNear(u.IsCt, pos, 420f, now);
        }
    }

    private static int CvarInt(string name, int fallback)
    {
        try { return FindCvar(name) is { } c && ReadCvar(c) is { } v ? (int)v : fallback; }
        catch { return fallback; }
    }

    private static EconRules ReadEconRules() => new(
        CvarInt("cash_team_loser_bonus", 1400),
        CvarInt("cash_team_loser_bonus_consecutive_rounds", 500),
        CvarInt("cash_team_elimination_bomb_map", 3250),
        CvarInt("cash_team_terrorist_win_bomb", 3500),
        CvarInt("cash_team_planted_bomb_but_defused", 600),
        CvarInt("mp_starting_losses", 1));

    private void EconRoundStart(List<CCSPlayerController> tBots, List<CCSPlayerController> ctBots)
    {
        int t = 0, ct = 0;
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || p.IsHLTV) continue;
            if (p.Team == CsTeam.Terrorist) t++;
            else if (p.Team == CsTeam.CounterTerrorist) ct++;
        }
        var rules = ReadEconRules();
        _econ.Settle(t, ct, w => Rifles.Contains(w), in rules);
        // Each side recognises a pistol or overtime start from its own money, never from the enemy's.
        ResetEnemyIfFreshHalf(tBots, enemyCt: true, rules.StartLosses);
        ResetEnemyIfFreshHalf(ctBots, enemyCt: false, rules.StartLosses);
    }

    private void ResetEnemyIfFreshHalf(List<CCSPlayerController> own, bool enemyCt, int startLosses)
    {
        if (own.Count == 0 || own.Any(b => ReadLoadout(b).Primary != null)) return;
        double avg = own.Average(Money);
        if (avg <= 900) _econ.ResetSide(enemyCt, 800, startLosses);
        else if (avg >= 9500 && own.All(b => Money(b) == Money(own[0]))) _econ.ResetSide(enemyCt, Money(own[0]), startLosses);
    }

    private void EconRoundEnd(EventRoundEnd e)
    {
        if (e.Winner is not (2 or 3)) return;
        var reason = (RoundEndReason)e.Reason;
        _econ.NoteRoundEnd(e.Winner == 2, reason is RoundEndReason.TargetBombed or RoundEndReason.BombDefused, reason == RoundEndReason.TargetSaved);
    }

    // CT armor choice: a helmet does not stop an AK headshot, but it does stop pistols and SMGs.
    private bool WantsHelmet(RankSpec rk, int budget, bool isCt)
    {
        if (!isCt || rk.Skill < 60f || budget >= 4600) return true;
        return !(_econ.ExpectsRifles(enemyCt: false) ?? _roundNo >= 4);
    }

    private static int KillReward(string weapon) => weapon switch
    {
        "awp" => 100,
        "mp9" or "mac10" or "mp7" or "mp5sd" or "ump45" or "bizon" => 600,
        "nova" or "xm1014" or "mag7" or "sawedoff" => 900,
        _ => weapon.Contains("knife", StringComparison.OrdinalIgnoreCase) || weapon == "bayonet" ? 1500 : 300
    };

    private HookResult OnIntelWeaponFire(EventWeaponFire e, GameEventInfo info)
    {
        if (_round.Count == 0) return HookResult.Continue;
        var p = e.Userid;
        if (p == null || !p.IsValid || p.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist)) return HookResult.Continue;
        float now = Server.CurrentTime;
        string weapon = ShortName(e.Weapon);
        if (!IsKnownWeapon(weapon)) return HookResult.Continue;
        weapon = BurstWeaponOf(p, weapon);
        bool silenced = e.Silenced || SilencedWeapons.Contains(weapon);
        var noise = NoiseOf(p.Slot);
        (noise.GunAt, noise.Silenced) = (now, silenced);
        if (now - _lastShotIntel.GetValueOrDefault(p.Slot, -10f) < 0.35f || PositionOf(p) is not { } pos) return HookResult.Continue;
        _lastShotIntel[p.Slot] = now;

        bool ct = p.Team == CsTeam.CounterTerrorist;
        if (HearSource(p, pos, gunfire: true, silenced, float.MaxValue, now))
            _econ.NoteGun(ct, p.Slot, weapon);
        return HookResult.Continue;
    }

    private HookResult OnIntelHurt(EventPlayerHurt e, GameEventInfo info)
    {
        if (_round.Count == 0) return HookResult.Continue;
        var victim = e.Userid;
        var attacker = e.Attacker;
        if (victim == null || !victim.IsValid || attacker == null || !attacker.IsValid || attacker.Team == victim.Team) return HookResult.Continue;
        bool attackerCt = attacker.Team == CsTeam.CounterTerrorist;
        string weapon = ShortName(e.Weapon);
        if (!IsKnownWeapon(weapon)) return HookResult.Continue;
        _econ.NoteGun(attackerCt, attacker.Slot, BurstWeaponOf(attacker, weapon));
        // A human's hit tells the bots nothing, unless the radar shows the attacker.
        float now = Server.CurrentTime;
        if (CommSees(victim, attacker) && ConfirmedSight(victim, attacker) && PositionOf(attacker) is { } pos)
            Learn(new Threat(pos, now, 4000f, 1.2f, attackerCt, attacker.Slot, victim.Slot), seen: true);
        else if (victim.IsBot && _round.TryGetValue(victim.Slot, out var listener) &&
            PositionOf(victim) is { } here && PositionOf(attacker) is { } there)
            NoteDirection(listener, here, there, now, true, false, true);
        return HookResult.Continue;
    }

    // Also runs after the round has ended: whoever dies then does not carry the gun over.
    private HookResult OnIntelDeath(EventPlayerDeath e, GameEventInfo info)
    {
        if (!IsEnabled) return HookResult.Continue;
        var victim = e.Userid;
        if (victim == null || !victim.IsValid) return HookResult.Continue;
        bool victimCt = victim.Team == CsTeam.CounterTerrorist;
        _threats.RemoveAll(t => t.SourceSlot == victim.Slot); // the kill feed ends every search for him
        _know.Forget(victim.Slot);
        var attacker = e.Attacker;
        if (attacker != null && attacker.IsValid && attacker.Team != victim.Team)
        {
            bool attackerCt = attacker.Team == CsTeam.CounterTerrorist;
            string weapon = ShortName(e.Weapon);
            NoteDeathAngle(victim, attacker);
            _econ.NoteKill(attackerCt, KillReward(weapon));
            if (IsKnownWeapon(weapon)) _econ.NoteGun(attackerCt, attacker.Slot, BurstWeaponOf(attacker, weapon));
            if (_round.Count > 0 && PositionOf(victim) is { } deathPos)
            {
                _clearMem.InvalidateNear(victimCt, deathPos, 480f, Server.CurrentTime);
                // Teammates see where somebody fell, not where the killer stands.
                NoticeDeath(victim, victimCt, attacker, deathPos, Server.CurrentTime);
                if (IsKnownWeapon(weapon) && KillerPosition(victim, attacker, victimCt) is { } killerPos) LearnHotspot(deathPos, killerPos, victimCt);
            }
        }
        _econ.NoteDeath(victimCt, victim.Slot);
        return HookResult.Continue;
    }

    // ==================================================================
    // Sound memory and duel hotspots
    // ==================================================================

    private const float ThreatMemory = 4f;
    private const float ToldRadius = 1200f;
    private const float HotspotCell = 224f;
    private const int MaxHotspots = 256;
    private const float EyeHeight = 58f;

    private readonly List<Threat> _threats = new();
    private readonly Dictionary<int, float> _lastShotIntel = new();
    private readonly Dictionary<int, float> _lastStepIntel = new();
    // Kept in memory while the plugin is loaded, separately for every map.
    private readonly Dictionary<string, Dictionary<(int X, int Y, int Z, bool Ct), DuelHotspot>> _hotspots = new(StringComparer.OrdinalIgnoreCase);
    private int _preAims;
    private int _soundAlerts;
    private int _flashTurns;

    private void ClearCombatIntel()
    {
        _threats.Clear();
        _lastShotIntel.Clear();
        _lastStepIntel.Clear();
        _lastNoise.Clear();
        _judgedNoise.Clear();
    }

    private void AddThreat(Threat threat)
    {
        float now = Server.CurrentTime;
        _threats.RemoveAll(t => now - t.At > ThreatMemory
            || (t.SourceSlot == threat.SourceSlot && t.OnlySlot == threat.OnlySlot && t.ByCt == threat.ByCt));
        _threats.Add(threat);
    }

    private const float DeathNextTo = 500f;
    private const float DeathWeight = 0.8f;

    // Next to him nobody misses it. Further away it is a cross on the radar, and that takes a look at the radar.
    private void NoticeDeath(CCSPlayerController victim, bool victimCt, CCSPlayerController killer, Vector3 pos, float now)
    {
        // The dead player can still say what he saw last.
        if (CommSees(victim, killer) && ConfirmedSight(victim, killer) && PositionOf(killer) is { } seen) _know.Witness(victim.Slot, killer.Slot, !victimCt, seen, now, seen: true);
        foreach (var u in _cachedUnits)
        {
            if (u.IsCt != victimCt || u.Slot == victim.Slot || !_round.TryGetValue(u.Slot, out var st)) continue;
            float dist = Vector3.Distance(u.Pos, pos);
            var comms = CommsRules.ProfileOf(CommsRules.LevelOf(st.Rank.Elo));
            if (dist > DeathNextTo && _rng.NextDouble() >= comms.Radar) continue;
            float from = dist > DeathNextTo ? now + comms.Delay : now;
            _know.Tell(u.Slot, killer.Slot, !victimCt, pos, now, from);
            if (dist > 1800f || _threats.Any(t => t.SourceSlot == killer.Slot && t.OnlySlot == u.Slot && now - t.At < 1.5f)) continue;
            AddThreat(new Threat(pos, from, 1800f, DeathWeight, !victimCt, killer.Slot, u.Slot));
        }
    }

    // Known if the victim or a teammate saw the killer.
    private Vector3? KillerPosition(CCSPlayerController victim, CCSPlayerController killer, bool victimCt) =>
        _cachedUnits.Any(u => u.IsCt == victimCt && u.Ctrl.IsValid && CommSees(u.Ctrl, killer) && ConfirmedSight(u.Ctrl, killer)) ? PositionOf(killer) : PlaceKnown(victim, killer, CommSees(victim, killer) && ConfirmedSight(victim, killer), Server.CurrentTime);

    private void HearStep(CCSPlayerController? p, float loudness, bool step)
    {
        if (_round.Count == 0 || p == null || !p.IsValid) return;
        float now = Server.CurrentTime;
        if (!step) return; // weapon fire has its own bearing-only event
        bool silent = IsSilentStep(p);
        NoteStep(p.Slot, silent, loudness, now);
        if (silent || now - _lastStepIntel.GetValueOrDefault(p.Slot, -10f) < 0.5f) return;
        if (p.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist) || PositionOf(p) is not { } pos) return;
        _lastStepIntel[p.Slot] = now;
        HearSource(p, pos, gunfire: false, silenced: false, loudness, now);
    }

    private static (int X, int Y, int Z, bool Ct) HotspotKey(Vector3 pos, bool ct) =>
        ((int)MathF.Floor(pos.X / HotspotCell), (int)MathF.Floor(pos.Y / HotspotCell), (int)MathF.Floor(pos.Z / 128f), ct);

    private void LearnHotspot(Vector3 victimPos, Vector3 killerPos, bool victimCt)
    {
        if (!_hotspots.TryGetValue(Server.MapName, out var spots)) _hotspots[Server.MapName] = spots = new();
        var key = HotspotKey(victimPos, victimCt);
        if (!spots.TryGetValue(key, out var spot))
        {
            if (spots.Count >= MaxHotspots) spots.Remove(spots.MinBy(kv => kv.Value.Hits).Key);
            spots[key] = new DuelHotspot { Aim = killerPos, Hits = 1 };
            return;
        }
        if (Vector3.Distance(spot.Aim, killerPos) < 420f)
        {
            spot.Aim = Vector3.Lerp(spot.Aim, killerPos, 1f / Math.Min(spot.Hits + 1, 6));
            spot.Hits = Math.Min(spot.Hits + 1, 20);
        }
        else if (--spot.Hits <= 0) { spot.Aim = killerPos; spot.Hits = 1; }
    }

    private Threat? StrongestThreat(BotRoundState st, Vector3 pos, float now, bool forView = false)
    {
        Threat? best = null;
        float bestScore = 0.15f;
        foreach (var t in _threats)
        {
            float age = now - t.At;
            if (t.OnlySlot != st.Slot || t.ByCt == st.IsCt || age is < 0f or >= ThreatMemory) continue;
            float dist = Vector3.Distance(t.Pos, pos);
            if (dist < 120f || dist > t.Radius) continue;
            float score = t.Weight * (1f - age / ThreatMemory) * (1f - 0.4f * dist / t.Radius);
            if (score > bestScore) { bestScore = score; best = t; }
        }
        // Called or seen on the radar: worth less than the own ears, but better than looking at a wall.
        foreach (var k in _know.KnownTo(st.Slot, st.IsCt, now))
        {
            float age = now - k.Belief.SeenAt, dist = Vector3.Distance(k.Belief.SeenPos, pos);
            if (k.FirstHand || age >= ThreatMemory || dist is < 120f or > ToldRadius) continue;
            if (forView) continue; // where a mate puts him is usually behind a wall: he gets careful, but does not aim there
            float score = 0.45f * (1f - age / ThreatMemory) * (1f - 0.4f * dist / ToldRadius);
            if (score <= bestScore) continue;
            bestScore = score;
            best = new Threat(k.Belief.SeenPos, k.Belief.SeenAt, ToldRadius, 0.45f, !st.IsCt, k.Enemy, st.Slot);
        }
        return best;
    }

    // Looks towards a fresh sound or a learned duel angle. On BotController 0.9.2 the bot only gets more attentive.
    private void ConsiderAwareness(BotRoundState st, Unit u, float now)
    {
        if (this.IsObjectiveBusy(st.Slot) || _lookOffset != -2 && BrainOn(st)) return; // the brain does the same with everything he has in mind
        if (now < st.NextAwarenessAt || st.ViewToken != 0 || now - st.LastShotAt < 1.5f || now - st.LastHurtAt < 0.8f) return;

        Vector3? aim = null;
        bool heard = false;
        if (StrongestThreat(st, u.Pos, now, forView: true) is { } threat) { aim = threat.Pos; heard = true; }
        else if (StrongestThreat(st, u.Pos, now) != null) heard = true; // only told: alert
        else if (now - st.NoiseAt < ThreatMemory) heard = true; // shots somewhere: alert, but no idea where
        else if (st.Tier != RankTier.Low
            && _hotspots.TryGetValue(Server.MapName, out var spots)
            && spots.TryGetValue(HotspotKey(u.Pos, st.IsCt), out var spot) && spot.Hits >= 2) aim = spot.Aim;
        else return;

        double chance = st.Tier switch { RankTier.Low => 0.12, RankTier.Mid => 0.34, RankTier.High => 0.58, _ => 0.74 };
        if (!heard) chance *= 0.5;
        st.NextAwarenessAt = now + (heard ? Between(2.4, 4.0) : Between(5.0, 8.0));
        if (_rng.NextDouble() >= chance) return;

        if (aim is { } at && Optional.CanLookAt && !st.KnifeLocked && CanStep(u.Ctrl) && ActiveWeapon(u.Ctrl) is { } gun && IsKnownWeapon(gun))
        {
            // Nobody turns to an exact point. Sounds already carry the hearing error of the rank.
            float error = st.Tier switch { RankTier.Low => 150f, RankTier.Mid => 95f, RankTier.High => 55f, _ => 32f };
            var target = new Vector3(at.X + Between(-error, error), at.Y + Between(-error, error), at.Z + EyeHeight + Between(-12, 12));
            if (CheckObjectiveLine(st.Slot, target) == LineStatus.Clear && StartLook(st, target, Between(0.35, 0.80), ArbPriority.Tactics)) { _preAims++; return; }
        }
        if (!heard) return;
        st.AlertUntil = now + 2.5f;
        _soundAlerts++;
        RefreshProfile(st, "sound awareness");
    }

    // ---- flashes ----

    private static float? EyeYawOf(CCSPlayerController p)
    {
        var pawn = p.PlayerPawn.Value;
        return pawn != null && pawn.IsValid ? pawn.EyeAngles.Y : null;
    }

    private static float YawTo(Vector3 from, Vector3 to) => MathF.Atan2(to.Y - from.Y, to.X - from.X) * 180f / MathF.PI;

    // Blinded: step away from the side the last known threat is on. +1 = left, -1 = right.
    private float TuckDirection(BotRoundState st, CCSPlayerController bot, float now)
    {
        if (PositionOf(bot) is { } pos && EyeYawOf(bot) is { } yaw && StrongestThreat(st, pos, now) is { } threat)
        {
            float diff = NormalizeYaw(YawTo(pos, threat.Pos) - yaw);
            if (MathF.Abs(diff) is > 8f and < 172f) return diff > 0f ? -1f : 1f;
        }
        return _rng.Next(2) == 0 ? 1f : -1f;
    }

    // Turning away before the pop needs view control, so on BotController 0.9.2 only the tuck after the flash remains.
    private HookResult OnGrenadeThrown(EventGrenadeThrown e, GameEventInfo info)
    {
        if (_round.Count == 0 || !Optional.CanControlView || ShortName(e.Weapon) != "flashbang") return HookResult.Continue;
        int gen = _roundGen;
        AddTimer(1.05f, () =>
        {
            if (gen == _roundGen && IsEnabled && _api != null) TurnAwayFromFlashes();
        }, TimerFlags.STOP_ON_MAPCHANGE);
        return HookResult.Continue;
    }

    private void TurnAwayFromFlashes()
    {
        var flashes = new List<Vector3>();
        foreach (var f in Utilities.FindAllEntitiesByDesignerName<CFlashbangProjectile>("flashbang_projectile"))
            if (f is { IsValid: true } && f.AbsOrigin is { } o) flashes.Add(new Vector3(o.X, o.Y, o.Z));
        if (flashes.Count == 0) return;

        float now = Server.CurrentTime;
        foreach (var u in Snapshot())
        {
            if (!u.Ctrl.IsBot || this.IsObjectiveBusy(u.Slot) || !_round.TryGetValue(u.Slot, out var st) || now < st.NextFlashTurnAt || now - st.LastShotAt < 0.5f) continue;
            if (u.Ctrl.HasBeenControlledByPlayerThisRound || EyeYawOf(u.Ctrl) is not { } yaw) continue;
            var near = flashes.OrderBy(f => Vector3.DistanceSquared(f, u.Pos)).First();
            // Only a flash inside the field of view can be noticed at all.
            if (Vector3.Distance(near, u.Pos) > 1000f || MathF.Abs(NormalizeYaw(YawTo(u.Pos, near) - yaw)) > 55f) continue;
            if (CheckObjectiveLine(u.Slot, near) != LineStatus.Clear) continue;
            st.NextFlashTurnAt = now + 2f;
            double chance = st.TierIn(Skill.Utility) switch { RankTier.Low => 0.05, RankTier.Mid => 0.24, RankTier.High => 0.48, _ => 0.66 };
            if (_rng.NextDouble() >= chance) continue;

            float turn = st.Tier switch { RankTier.Low => 0.30f, RankTier.Mid => 0.24f, RankTier.High => 0.18f, _ => 0.14f };
            float away = YawTo(near, u.Pos) + Between(-25, 25);
            if (StartTurn(st, yaw, away, turn, 0.62f, ArbPriority.EmergencyReflex)) _flashTurns++;
        }
    }
}
