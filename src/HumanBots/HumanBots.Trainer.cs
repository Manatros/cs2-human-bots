using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

// Offline competitive CS2 player trainer: tracks human fundamentals (economy, IGL leadership, spacing/trades, utility)
// and prints concise, non-spammy coaching feedback. Zero output in pure bot-only matches.
public sealed partial class HumanBotsPlugin
{
    private const float IsolatedDeathDist = 1100f;

    private CoachMode _coachMode = CoachMode.Brief;
    private readonly DrillSession _drill = new();
    private int _drillStartTick;
    private int _drillKills, _drillHeadshots;
    private readonly Dictionary<int, PlayerTrainerStats> _trainerStats = new();
    private readonly Dictionary<int, RoundDraft> _trainerRound = new();
    private readonly bool[] _teamEcoRound = new bool[2];

    private sealed class RoundDraft
    {
        public bool IsCt;
        public bool Led;
        public bool HadPrimaryAtStart;
        public bool BrokeEco;
        public bool DiedIsolated;
        public float NearestMateDist;
        public string? DoubleStackFrom;
        public string? DoubleStackTo;
        public float MaxTeamFlashSec;
    }

    private void RegisterTrainer()
    {
        On<EventPlayerDeath>(OnTrainerDeath);
        On<EventPlayerBlind>(OnTrainerBlind);
        On<EventRoundEnd>(OnTrainerRoundEnd);
        On<EventRoundFreezeEnd>(OnTrainerFreezeEnd);
    }

    private void ResetTrainerMatch()
    {
        _trainerStats.Clear();
        _trainerRound.Clear();
        _teamEcoRound[0] = _teamEcoRound[1] = false;
    }

    private PlayerTrainerStats StatsOf(int userId) =>
        _trainerStats.TryGetValue(userId, out var s) ? s : _trainerStats[userId] = new PlayerTrainerStats();

    private RoundDraft DraftOf(int userId, bool isCt) =>
        _trainerRound.TryGetValue(userId, out var d) ? d : _trainerRound[userId] = new RoundDraft { IsCt = isCt };

    private void TrainerBeginRound(TeamBuy? tBuy, TeamBuy? ctBuy)
    {
        _trainerRound.Clear();
        _teamEcoRound[0] = tBuy?.ShouldEco == true;
        _teamEcoRound[1] = ctBuy?.ShouldEco == true;
        foreach (var p in Utilities.GetPlayers())
        {
            if (!IsLivingHuman(p) || p.UserId is not { } uid) continue;
            var d = DraftOf(uid, p.Team == CsTeam.CounterTerrorist);
            d.HadPrimaryAtStart = ReadLoadout(p).Primary != null;
        }
    }

    private void TrainerNoteHumanCall(CCSPlayerController human, bool isPositionClaim)
    {
        if (human.IsBot || human.UserId is not { } uid) return;
        bool isCt = human.Team == CsTeam.CounterTerrorist;
        DraftOf(uid, isCt).Led = true;
        if (isPositionClaim) StatsOf(uid).PositionClaims++;
    }

    private void TrainerNoteDoubleStack(int humanUserId, string fromZone, string toZone)
    {
        var d = DraftOf(humanUserId, isCt: true);
        if (d.DoubleStackFrom == null) (d.DoubleStackFrom, d.DoubleStackTo) = (fromZone, toZone);
    }

    private HookResult OnTrainerFreezeEnd(EventRoundFreezeEnd e, GameEventInfo info)
    {
        if (!IsEnabled) return HookResult.Continue;
        foreach (var p in Utilities.GetPlayers())
        {
            if (!IsLivingHuman(p) || p.UserId is not { } uid) continue;
            bool isCt = p.Team == CsTeam.CounterTerrorist;
            var d = DraftOf(uid, isCt);
            // Detect solo eco-break: team was on eco and human BOUGHT (didn't already carry from last round) a rifle or SMG.
            if (!d.HadPrimaryAtStart && _teamEcoRound[SideIndex(isCt)] && ReadLoadout(p).Primary is { } gun && (Rifles.Contains(gun) || OtherPrimaries.Contains(gun)))
                d.BrokeEco = true;
        }
        ApplyDrillAtFreezeEnd();
        return HookResult.Continue;
    }

    private HookResult OnTrainerDeath(EventPlayerDeath e, GameEventInfo info)
    {
        if (!IsEnabled || _roundLiveAt <= 0f) return HookResult.Continue;
        var attacker = e.Attacker;
        var victim = e.Userid;
        if (attacker is { IsValid: true, IsBot: false, UserId: { } aUid } && victim is { IsValid: true } && attacker.Team != victim.Team)
        {
            var s = StatsOf(aUid);
            s.Kills++;
            if (e.Headshot) s.Headshots++;
            if (_drill.Kind != DrillKind.Off) { _drillKills++; if (e.Headshot) _drillHeadshots++; }
        }
        if (victim is { IsValid: true, IsBot: false, UserId: { } vUid } && victim.Team is CsTeam.Terrorist or CsTeam.CounterTerrorist)
        {
            var s = StatsOf(vUid);
            s.Deaths++;
            if (PositionOf(victim) is { } pos)
            {
                bool isCt = victim.Team == CsTeam.CounterTerrorist;
                var mates = Utilities.GetPlayers()
                    .Where(m => m is { IsValid: true, PawnIsAlive: true } && m.Slot != victim.Slot && m.Team == victim.Team)
                    .Select(PositionOf).OfType<Vector3>().ToList();
                if (mates.Count > 0)
                {
                    float nearest = mates.Min(m => Vector3.Distance(m, pos));
                    if (nearest > IsolatedDeathDist)
                    {
                        s.IsolatedDeaths++;
                        var d = DraftOf(vUid, isCt);
                        d.DiedIsolated = true;
                        d.NearestMateDist = nearest;
                    }
                }
            }
        }
        return HookResult.Continue;
    }

    private HookResult OnTrainerBlind(EventPlayerBlind e, GameEventInfo info)
    {
        if (!IsEnabled || _roundLiveAt <= 0f || e.BlindDuration < 1.2f) return HookResult.Continue;
        var attacker = e.Attacker;
        var victim = e.Userid;
        if (attacker is not { IsValid: true, IsBot: false, UserId: { } uid } || victim is not { IsValid: true } || attacker.Slot == victim.Slot)
            return HookResult.Continue;
        var s = StatsOf(uid);
        if (attacker.Team == victim.Team)
        {
            s.TeamFlashes++;
            var d = DraftOf(uid, attacker.Team == CsTeam.CounterTerrorist);
            d.MaxTeamFlashSec = MathF.Max(d.MaxTeamFlashSec, e.BlindDuration);
        }
        else
        {
            s.EnemyFlashes++;
        }
        return HookResult.Continue;
    }

    private HookResult OnTrainerRoundEnd(EventRoundEnd e, GameEventInfo info)
    {
        if (!IsEnabled || _roundLiveAt <= 0f || e.Winner is not (2 or 3)) return HookResult.Continue;
        bool ctWon = e.Winner == 3;
        foreach (var p in Utilities.GetPlayers())
        {
            if (p is not { IsValid: true, IsBot: false, IsHLTV: false, UserId: { } uid }) continue;
            if (p.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist)) continue;
            bool isCt = p.Team == CsTeam.CounterTerrorist;
            bool won = isCt == ctWon;
            var d = _trainerRound.TryGetValue(uid, out var draft) ? draft : new RoundDraft { IsCt = isCt };
            var s = StatsOf(uid);
            s.Rounds++;
            if (won) s.Wins++;
            if (d.Led) { s.LedRounds++; if (won) s.LedWins++; }
            if (d.BrokeEco) s.EcoBreaks++;
            if (d.DoubleStackFrom != null) s.DoubleStacks++;

            if (_coachMode == CoachMode.Off) continue;
            var review = new RoundReview(won, d.Led, d.BrokeEco, d.DiedIsolated, d.NearestMateDist, d.DoubleStackFrom, d.DoubleStackTo, d.MaxTeamFlashSec);
            int elo = TeamElo(isCt);
            if (TrainerCoach.PickRoundTip(in review, s, elo, _coachMode == CoachMode.On) is { } tip)
                Tell(p, tip);

            if (_drill.Kind != DrillKind.Off)
            {
                int endTick = Server.TickCount;
                var attempt = new DrillAttempt(_drill.Kind, _drill.SeedMode, _drill.CurrentSeed, _drillStartTick, endTick,
                    won, _drillKills, _drillHeadshots, d.DiedIsolated, d.BrokeEco, s.EnemyFlashes > 0 ? 1.5f : 0f, d.MaxTeamFlashSec);
                string summary = _drill.RecordAttempt(attempt);
                Tell(p, summary);
                Log($"drill_marker tick={endTick} start={_drillStartTick} drill={_drill.Kind} seed_mode={_drill.SeedMode} seed={_drill.CurrentSeed} attempt={_drill.AttemptNumber} outcome={(won ? "win" : "loss")}");
                if (_drill.AutoRestart)
                    AddTimer(2.0f, () => { if (_drill.Kind != DrillKind.Off) Server.ExecuteCommand("mp_restartgame 1"); }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
            }
        }
        return HookResult.Continue;
    }

    private void ApplyDrillAtFreezeEnd()
    {
        if (_drill.Kind == DrillKind.Off) return;
        _drillStartTick = Server.TickCount;
        _drillKills = _drillHeadshots = 0;
        int seed = _drill.BeginAttempt(_rng);
        var drillRng = new Random(seed);
        Log($"drill_start tick={_drillStartTick} drill={_drill.Kind} seed_mode={_drill.SeedMode} seed={seed} attempt={_drill.AttemptNumber}");
        // Restore saved start state strictly matching map AND player's team side.
        if (_drill.CurrentStart(Server.MapName) is { } saved)
        {
            foreach (var p in Utilities.GetPlayers())
            {
                if (!IsLivingHuman(p) || (p.Team == CsTeam.CounterTerrorist) != saved.IsCt || p.PlayerPawn.Value is not { IsValid: true } pawn) continue;
                pawn.Teleport(new Vector(saved.Origin.X, saved.Origin.Y, saved.Origin.Z), new QAngle(saved.Pitch, saved.Yaw, 0f), new Vector(0f, 0f, 0f));
                if (!string.IsNullOrEmpty(saved.Primary)) p.GiveNamedItem("weapon_" + saved.Primary);
                break;
            }
        }
        // Deterministically assign opponent drill hold spots from drillRng (repeatable under fixed seed, varied under random seed),
        // without touching normal match knowledge or angle memory.
        if (HasNav && _book != null && _book.Spots.Count > 0)
        {
            var human = Utilities.GetPlayers().FirstOrDefault(IsLivingHuman);
            bool enemyCt = human != null && human.Team == CsTeam.Terrorist;
            var spots = _book.Spots.Values.OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
            var bots = AliveBots(enemyCt).OrderBy(b => b.Slot).ToList();
            if (spots.Count > 0 && bots.Count > 0)
            {
                var picked = spots.OrderBy(_ => drillRng.Next()).Take(bots.Count).ToList();
                for (int i = 0; i < bots.Count && i < picked.Count; i++)
                    SetPost(bots[i].Slot, picked[i], []);
            }
        }
    }

    private void HandleDrillCommand(CCSPlayerController? player, string? arg, string? arg2)
    {
        string sub = (arg ?? "status").Trim().ToLowerInvariant();
        if (sub == "status")
        {
            Tell(player, _drill.FormatTrend(_drill.Kind));
            return;
        }
        if (sub == "off")
        {
            _drill.Start(DrillKind.Off);
            Tell(player, "drill mode off (back to standard offline match)");
            return;
        }
        if (sub == "auto")
        {
            _drill.AutoRestart = arg2?.Trim().ToLowerInvariant() is not ("off" or "0");
            Tell(player, $"drill auto-restart={(_drill.AutoRestart ? "on" : "off")}");
            return;
        }
        if (sub == "seed")
        {
            string mode = (arg2 ?? "random").Trim().ToLowerInvariant();
            if (mode == "fixed") { _drill.SetSeedMode(DrillSeedMode.Fixed); Tell(player, $"drill seed=fixed ({_drill.FixedSeed}) for repeatable benchmark"); }
            else { _drill.SetSeedMode(DrillSeedMode.Random); Tell(player, "drill seed=random (varying opponent angles/positions)"); }
            return;
        }
        if (sub == "save")
        {
            if (player is not { IsValid: true, IsBot: false, PawnIsAlive: true } || player.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } o } pawn)
            {
                Tell(player, "must be alive to save a drill start");
                return;
            }
            string name = string.IsNullOrWhiteSpace(arg2) ? "default" : arg2.Trim();
            var load = ReadLoadout(player);
            _drill.SaveStart(new DrillStartState(name, Server.MapName, player.Team == CsTeam.CounterTerrorist,
                new Vector3(o.X, o.Y, o.Z), pawn.EyeAngles.X, pawn.EyeAngles.Y, load.Primary ?? "", "", "player"));
            Tell(player, $"drill start saved: '{name}' on {Server.MapName}");
            return;
        }
        if (sub == "load")
        {
            string name = string.IsNullOrWhiteSpace(arg2) ? "default" : arg2.Trim();
            if (_drill.LoadStart(name, Server.MapName) is null)
                Tell(player, $"no saved start '{name}' for {Server.MapName}");
            else
                Tell(player, $"drill start loaded: '{name}' (applied on next round/restart)");
            return;
        }
        if (Enum.TryParse<DrillKind>(sub, ignoreCase: true, out var kind) && kind != DrillKind.Off)
        {
            _drill.Start(kind);
            Tell(player, $"drill started: {kind} (seed={_drill.SeedMode}, auto={(_drill.AutoRestart ? "on" : "off")}) — use !drill seed fixed|random, !drill save <name>, !drill off");
            return;
        }
        Tell(player, "usage: !drill peek|trade|retake|clutch|util|eco|hold|save <name>|load <name>|seed fixed|random|auto on|off|status|off");
    }

    [ConsoleCommand("humanbots_drill", "Repeatable CS2 trainer drills: humanbots_drill peek|trade|retake|clutch|util|eco|hold|seed|auto|status|off")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdDrill(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        HandleDrillCommand(caller, cmd.ArgCount >= 2 ? cmd.GetArg(1) : null, cmd.ArgCount >= 3 ? cmd.GetArg(2) : null);
    }

    private void SetCoachMode(CCSPlayerController? player, string? arg)
    {
        if (arg != null)
        {
            CoachMode? mode = arg.Trim().ToLowerInvariant() switch
            {
                "on" or "1" or "full" => CoachMode.On,
                "brief" or "short" => CoachMode.Brief,
                "off" or "0" => CoachMode.Off,
                _ => null
            };
            if (mode is not { } m) { Tell(player, "usage: !coach on|brief|off"); return; }
            _coachMode = m;
        }
        Tell(player, $"coach={_coachMode.ToString().ToLowerInvariant()} (type !review for match feedback)");
    }

    private void PrintCoachReview(CCSPlayerController? player)
    {
        if (player is not { IsValid: true, IsBot: false, UserId: { } uid })
        {
            Tell(player, "trainer review is available for human players");
            return;
        }
        bool isCt = player.Team == CsTeam.CounterTerrorist;
        int elo = TeamElo(isCt);
        string label = _defaultRank?.Label ?? $"{elo / 1000}k";
        foreach (string line in TrainerCoach.BuildReview(StatsOf(uid), elo, label))
            Tell(player, line);
    }

    [ConsoleCommand("humanbots_coach", "Offline competitive coaching tips for human players: humanbots_coach on|brief|off")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdCoach(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        SetCoachMode(caller, cmd.ArgCount >= 2 ? cmd.GetArg(1) : null);
    }
}
