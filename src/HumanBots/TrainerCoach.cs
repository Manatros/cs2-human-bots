using System.Globalization;

namespace HumanBots;

public enum CoachMode { Off, Brief, On }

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
