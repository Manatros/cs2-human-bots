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
        }
        return HookResult.Continue;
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
