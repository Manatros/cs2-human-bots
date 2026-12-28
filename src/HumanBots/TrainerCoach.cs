using System.Globalization;
using System.Numerics;

namespace HumanBots;

public enum CoachMode { Off, Brief, On }

public enum DrillKind { Off, Peek, Trade, Retake, Clutch, Util, Eco, Hold }

public enum DrillSeedMode { Fixed, Random }

public sealed record DrillStartState(
    string Name,
    string Map,
    bool IsCt,
    Vector3 Origin,
    float Pitch,
    float Yaw,
    string Primary,
    string Secondary,
    string Role);

public sealed record DrillAttempt(
    DrillKind Kind,
    DrillSeedMode SeedMode,
    int Seed,
    int StartTick,
    int EndTick,
    bool Won,
    int Kills,
    int Headshots,
    bool DiedIsolated,
    bool BrokeEco,
    float EnemyFlashSec,
    float TeamFlashSec);

// Pure-logic state machine for repeatable CS2 drills (Refrag / Ultimate Training / CS:GO Practice inspired).
// Strictly separated from match TeamKnowledge/AngleMemory so training never leaks into normal match play.
public sealed class DrillSession
{
    public DrillKind Kind { get; private set; } = DrillKind.Off;
    public DrillSeedMode SeedMode { get; private set; } = DrillSeedMode.Random;
    public bool AutoRestart { get; set; } = true;
    public int FixedSeed { get; private set; } = 1337;
    public int AttemptNumber { get; private set; }
    public int CurrentSeed { get; private set; } = 1337;
    public string? ActiveSavedStart { get; private set; }

    private readonly Dictionary<string, DrillStartState> _savedStarts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DrillAttempt> _history = new();

    public IReadOnlyList<DrillAttempt> History => _history;

    public void Start(DrillKind kind, int? fixedSeed = null)
    {
        Kind = kind;
        if (fixedSeed is { } s) FixedSeed = s;
        if (kind == DrillKind.Off) ActiveSavedStart = null;
    }

    public void SetSeedMode(DrillSeedMode mode, int? seed = null)
    {
        SeedMode = mode;
        if (seed is { } s) FixedSeed = s;
    }

    public int BeginAttempt(Random rng)
    {
        AttemptNumber++;
        CurrentSeed = SeedMode == DrillSeedMode.Fixed ? FixedSeed : rng.Next(1, int.MaxValue);
        return CurrentSeed;
    }

    public void SaveStart(DrillStartState state)
    {
        _savedStarts[state.Name] = state;
        ActiveSavedStart = state.Name;
    }

    public DrillStartState? LoadStart(string name, string currentMap)
    {
        if (!_savedStarts.TryGetValue(name, out var st) || !st.Map.Equals(currentMap, StringComparison.OrdinalIgnoreCase))
            return null;
        ActiveSavedStart = st.Name;
        return st;
    }

    public DrillStartState? CurrentStart(string currentMap) =>
        ActiveSavedStart != null && _savedStarts.TryGetValue(ActiveSavedStart, out var st)
        && st.Map.Equals(currentMap, StringComparison.OrdinalIgnoreCase) ? st : null;

    // Post-attempt recording and concise feedback (NEVER reveals hints before the attempt completes).
    public string RecordAttempt(DrillAttempt attempt)
    {
        _history.Add(attempt);
        var sameKind = _history.Where(h => h.Kind == attempt.Kind).ToList();
        int wins = sameKind.Count(h => h.Won);
        int fixedWins = sameKind.Count(h => h.SeedMode == DrillSeedMode.Fixed && h.Won);
        int fixedTotal = sameKind.Count(h => h.SeedMode == DrillSeedMode.Fixed);
        int randWins = sameKind.Count(h => h.SeedMode == DrillSeedMode.Random && h.Won);
        int randTotal = sameKind.Count(h => h.SeedMode == DrillSeedMode.Random);
        string split = fixedTotal > 0 && randTotal > 0
            ? $" | fixed {fixedWins}/{fixedTotal} vs random {randWins}/{randTotal}"
            : "";
        string hint = PostAttemptHint(attempt);
        return $"Drill [{attempt.Kind}] #{AttemptNumber} ({(attempt.Won ? "WIN" : "LOSS")}, {attempt.SeedMode} seed={attempt.Seed}, {wins}/{sameKind.Count}{split}): {hint}";
    }

    public static string PostAttemptHint(DrillAttempt a)
    {
        if (a.TeamFlashSec >= 1.2f) return "Team-flashed during the drill — adjust flash timing or bounce behind entry.";
        if (a.BrokeEco) return "Economy mismatch — match buy tier to the eco drill goal.";
        if (a.DiedIsolated && !a.Won) return "Died without trade support — sync swing timing with your entry/support.";
        return a.Kind switch
        {
            DrillKind.Peek => a.Won && a.Headshots > 0 ? "Clean head-level pre-aim and counter-strafe." : "Tighten crosshair height on the corner edge before swinging.",
            DrillKind.Trade => a.Won ? "Good trade spacing." : "Close the gap to your entry so you swing within 0.5s of contact.",
            DrillKind.Retake => a.Won ? "Coordinated retake clear." : "Layer utility before swinging site and clear one angle at a time.",
            DrillKind.Clutch => a.Won ? "Strong 1vX isolation." : "Isolate 1v1 duels instead of exposing to multiple angles at once.",
            DrillKind.Util => a.EnemyFlashSec >= 1.5f ? "High-impact utility timing." : "Aim flashes to pop right as you or teammates swing the choke.",
            DrillKind.Hold => a.Won ? "Solid off-angle hold with cover." : "Hold from a spot with a short retreat step behind solid cover.",
            _ => a.Won ? "Attempt succeeded." : "Resetting for next repetition."
        };
    }

    public string FormatTrend(DrillKind kind)
    {
        var list = _history.Where(h => kind == DrillKind.Off || h.Kind == kind).ToList();
        if (list.Count == 0) return "Drill trend: no attempts recorded yet.";
        int wins = list.Count(h => h.Won);
        int kills = list.Sum(h => h.Kills);
        int hs = list.Sum(h => h.Headshots);
        int hsPct = kills > 0 ? (int)MathF.Round(100f * hs / kills) : 0;
        return $"Drill trend ({(kind == DrillKind.Off ? "all" : kind.ToString())}): {wins}/{list.Count} wins ({100 * wins / list.Count}%), {kills}K ({hsPct}% HS), seed={SeedMode}, auto={(AutoRestart ? "on" : "off")}";
    }
}

public sealed class PlayerTrainerStats
{
    public int Rounds;
    public int Wins;
    public int LedRounds;
    public int LedWins;
    public int PositionClaims;
    public int Kills;
    public int Headshots;
    public int Deaths;
    public int IsolatedDeaths;
    public int EcoBreaks;
    public int DoubleStacks;
    public int TeamFlashes;
    public int EnemyFlashes;
}

public readonly record struct RoundReview(
    bool Won,
    bool Led,
    bool BrokeEco,
    bool DiedIsolated,
    float NearestMateDist,
    string? DoubleStackFrom,
    string? DoubleStackTo,
    float TeamFlashSec);

// Offline competitive CS2 coaching heuristics inspired by Leetify/Refrag. No game API here, unit-testable offline.
public static class TrainerCoach
{
    public static string? PickRoundTip(in RoundReview r, PlayerTrainerStats stats, int rankElo, bool verbose)
    {
        if (r.BrokeEco)
            return "Coach [Economy]: Your team was on an eco while you bought up. Sync buys with !eco or !force so everyone hits full-buy together.";

        if (r.DoubleStackFrom != null && r.DoubleStackTo != null)
            return $"Coach [Spacing]: You double-stacked {PositionRules.PrettyZone(r.DoubleStackFrom)} while {PositionRules.PrettyZone(r.DoubleStackTo)} was open. Call !play {PositionRules.PrettyZone(r.DoubleStackFrom)} (or team-chat 'i go {PositionRules.PrettyZone(r.DoubleStackFrom)}') so bots rebalance.";

        if (r.TeamFlashSec >= 1.5f)
            return string.Create(CultureInfo.InvariantCulture, $"Coach [Utility]: You full-blinded a teammate ({r.TeamFlashSec:0.0}s). Bounce pop-flashes behind your entry or call !flash for support.");

        if (r.DiedIsolated && !r.Won)
            return $"Coach [Trading]: Died isolated ({(int)r.NearestMateDist}u from nearest teammate, no trade possible). Pair up or call !a / !b / !split so bots swing with you.";

        if (verbose && r.Won && r.Led && stats.LedRounds >= 2 && stats.LedRounds % 2 == 0)
            return $"Coach [IGL]: Good leadership — your team won {stats.LedWins}/{stats.LedRounds} rounds when you made calls.";

        return null;
    }

    public static List<string> BuildReview(PlayerTrainerStats s, int rankElo, string rankLabel)
    {
        var lines = new List<string>();
        if (s.Rounds == 0)
        {
            lines.Add("Coach: no completed rounds recorded yet.");
            return lines;
        }
        int hsPct = s.Kills > 0 ? (int)MathF.Round(100f * s.Headshots / s.Kills) : 0;
        int isoPct = s.Deaths > 0 ? (int)MathF.Round(100f * s.IsolatedDeaths / s.Deaths) : 0;
        lines.Add($"=== Trainer Review ({rankLabel}, {s.Wins}-{s.Rounds - s.Wins}) ===");
        lines.Add($"Combat: {s.Kills}K/{s.Deaths}D | HS {hsPct}% | Isolated deaths {s.IsolatedDeaths}/{s.Deaths} ({isoPct}%)");
        lines.Add($"IGL & Teamwork: called {s.LedRounds}/{s.Rounds} rds ({s.LedWins}W) | pos claims {s.PositionClaims} | double-stacks {s.DoubleStacks} | eco breaks {s.EcoBreaks}");
        lines.Add($"Utility: enemy flashes {s.EnemyFlashes} | team flashes {s.TeamFlashes}");
        lines.Add($"Climb tip ({rankLabel}): {RankClimbAdvice(s, rankElo, hsPct, isoPct)}");
        return lines;
    }

    public static string RankClimbAdvice(PlayerTrainerStats s, int rankElo, int hsPct, int isoPct)
    {
        if (s.EcoBreaks >= 2)
            return "Master team economy first: buy and eco together (!eco / !force) instead of force-buying solo.";
        if (s.DoubleStacks >= 2)
            return "Avoid leaving sites open: claim your CT zone with !play a|b|mid at freeze time.";
        if (isoPct >= 45 && s.Deaths >= 4)
            return "Too many untradeable solo deaths — shadow a teammate or call !a / !b / !split to trade.";
        if (rankElo < 9000)
            return "At low Elo, teammates rarely call or fill gaps. Taking IGL lead (!a, !b, !eco, !play) wins disorganized lobbies.";
        if (rankElo < 18000)
            return hsPct < 38
                ? "Work on head-level crosshair placement and clean counter-strafes; pair with teammates and use !smoke / !flash."
                : "Mid-rank teammates respond well to structured calls: use !default then call !split or !fake off early info.";
        return "High-rank bots punish static repeats and predictable peeks: vary your hold spots, trade tightly, and layer execute utility.";
    }
}
