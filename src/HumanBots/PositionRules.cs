using System.Numerics;
using System.Text.RegularExpressions;

namespace HumanBots;

// Pure rules for position calling, human position claiming, and rank-dependent MOBA-style lane yielding.
// No game API in this file, so every rule is unit-testable offline.
public readonly record struct PositionClaim(string Zone, bool Sticky, bool IsCt = true);

public readonly record struct ZoneOccupant(
    int Slot, string Zone, bool IsHuman, bool CanMove, bool IsAnchor, Vector3 Pos);

public readonly record struct YieldMove(int BotSlot, string FromZone, string ToZone);

public static class PositionRules
{
    // Requires first-person subject AND anchors the zone to the end of the message (optional trailing "site"/"match"/"pls")
    // so ordinary phrases like "im a noob", "i got a kill", "playing a lot", or enemy callouts ("2 going b", "going b") never match.
    private static readonly Regex NaturalClaimRegex = new(
        @"^(?:i|i'm|im|ill|i'll|me|ich)\s+(?:(?:am|will)\s+)?(?:(?:go|going|play|playing|hold|holding|watch|watching|anchor|anchoring|take|taking|got|stay|staying|geh|gehe|spiele|halte|mach|mache|bin)\s+)?(?:(?:on|at|to|auf|in)\s+)?(a|b|mid|middle|mitte)(?:\s+(?:site|again|this round|for match|match|always|every round|pls|plz|please|ok))*\s*[.!?]*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static float Line(int elo, params (int Elo, float Value)[] pts)
    {
        if (elo <= pts[0].Elo) return pts[0].Value;
        for (int i = 1; i < pts.Length; i++)
            if (elo <= pts[i].Elo) return pts[i - 1].Value + (pts[i].Value - pts[i - 1].Value) * (elo - pts[i - 1].Elo) / (pts[i].Elo - pts[i - 1].Elo);
        return pts[^1].Value;
    }

    public static string? NormalizeZone(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "a" or "sitea" or "bombsitea" => "A",
        "b" or "siteb" or "bombsiteb" => "B",
        "m" or "mid" or "middle" or "mitte" => "M",
        _ => null
    };

    public static string PrettyZone(string zone) => zone switch
    {
        "A" => "A",
        "B" => "B",
        "M" => "mid",
        _ => zone
    };

    // Parses natural first-person team-chat claims like "i go b", "im mid", "playing a", "ich geh b".
    // Deliberately rejects enemy callouts ("2 going b", "he is mid", "all go a") to avoid false triggers.
    public static PositionClaim? ParseNaturalClaim(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 64) return null;
        string trimmed = raw.Trim();
        if (trimmed.StartsWith('!')) return null;
        var m = NaturalClaimRegex.Match(trimmed);
        if (!m.Success) return null;
        string? zone = NormalizeZone(m.Groups[1].Value);
        if (zone == null) return null;
        bool sticky = trimmed.Contains("match", StringComparison.OrdinalIgnoreCase)
                   || trimmed.Contains("always", StringComparison.OrdinalIgnoreCase)
                   || trimmed.Contains("every", StringComparison.OrdinalIgnoreCase);
        return new PositionClaim(zone, sticky);
    }

    // Rank-dependent chance that a bot notices a human crowding its zone without comms and yields (MOBA lane-yielding).
    public static float YieldChance(int elo) => Line(elo,
        (3000, 0.15f), (5000, 0.25f), (10000, 0.52f), (15000, 0.78f), (20000, 0.92f), (25000, 0.97f));

    // Seconds the human must remain in the crowded zone before a bot notices and rotates away.
    public static float YieldDelaySeconds(int elo) => Line(elo,
        (3000, 7.0f), (5000, 5.5f), (10000, 4.0f), (15000, 2.8f), (20000, 1.8f), (25000, 1.2f));

    // Chance a bot calls out its assigned position at round start (scaled by rank comms culture).
    public static float PositionCallChance(int elo) => Line(elo,
        (3000, 0.08f), (5000, 0.16f), (10000, 0.38f), (15000, 0.62f), (20000, 0.84f), (25000, 0.94f));

    // Leadership discipline lift when a human player actively calls a strat/order (rewards taking IGL lead).
    // Non-ego teammates always follow explicit human calls (1.0), and ego bots rally noticeably better than on bot-only calls (0.45 -> 0.58..0.90).
    public static float HumanIglFollowChance(int elo, bool isEgo, bool soft = false)
    {
        if (!isEgo) return soft ? Line(elo, (3000, 0.85f), (10000, 0.94f), (20000, 1.0f)) : 1.0f;
        return Line(elo, (3000, 0.52f), (5000, 0.58f), (10000, 0.68f), (15000, 0.78f), (20000, 0.86f), (25000, 0.92f));
    }

    // Removes one matching setup slot per human claimed/habit zone so bots fill the *remaining* slots
    // instead of double-stacking on top of the human player.
    public static CtSetup ReserveHumanSlots(SetupBook book, CtSetup setup, IReadOnlyList<string> humanZones)
    {
        if (humanZones.Count == 0 || setup.Slots.Length == 0) return setup;
        var remaining = setup.Slots.ToList();
        foreach (string rawZone in humanZones)
        {
            string? z = NormalizeZone(rawZone);
            if (z == null || remaining.Count <= 1) continue;
            // Remove the least-critical (last) slot belonging to the human's zone so key anchor spots stay filled if 2+ slots exist.
            int idx = remaining.FindLastIndex(slot => slot.Length > 0 && book.Spots.TryGetValue(slot[0], out var sp) && sp.Zone == z);
            if (idx >= 0) remaining.RemoveAt(idx);
        }
        return remaining.Count == setup.Slots.Length ? setup : setup with { Slots = remaining.ToArray() };
    }

    // Counts how many players each zone wants in a setup (e.g. default_212 -> A:2, M:1, B:2).
    public static Dictionary<string, int> DesiredCounts(SetupBook book, CtSetup setup, int totalPlayers)
    {
        var counts = new Dictionary<string, int> { ["A"] = 0, ["M"] = 0, ["B"] = 0 };
        int n = Math.Min(totalPlayers, setup.Slots.Length);
        for (int i = 0; i < n; i++)
        {
            var slot = setup.Slots[i];
            if (slot.Length > 0 && book.Spots.TryGetValue(slot[0], out var sp) && counts.ContainsKey(sp.Zone))
                counts[sp.Zone]++;
        }
        return counts;
    }

    // MOBA-style lane yield check: if a human is standing in a zone with more teammates than desired,
    // and another zone has fewer than desired, pick the most flexible bot in the crowded zone to rotate.
    public static YieldMove? FindCrowdedYield(
        IReadOnlyDictionary<string, int> desired,
        IReadOnlyList<ZoneOccupant> players,
        Func<string, Vector3?> zoneCenter)
    {
        var actual = new Dictionary<string, int> { ["A"] = 0, ["M"] = 0, ["B"] = 0 };
        foreach (var p in players)
            if (actual.ContainsKey(p.Zone)) actual[p.Zone]++;

        // Priority for target zone: completely empty bomb site first, then under-covered bomb site, then empty mid.
        string? deficit = new[] { "A", "B", "M" }
            .Where(z => desired.GetValueOrDefault(z) > actual[z])
            .OrderBy(z => z is "A" or "B" && actual[z] == 0 ? 0 : z is "A" or "B" ? 1 : 2)
            .ThenByDescending(z => desired.GetValueOrDefault(z) - actual[z])
            .FirstOrDefault();
        if (deficit == null) return null;

        // Only yield from zones that contain a human AND are over-stacked relative to desired count.
        var crowdedZones = new[] { "A", "B", "M" }
            .Where(z => actual[z] > desired.GetValueOrDefault(z)
                     && players.Any(p => p.IsHuman && p.Zone == z))
            .ToList();
        if (crowdedZones.Count == 0) return null;

        var targetPos = zoneCenter(deficit);
        foreach (string from in crowdedZones)
        {
            var candidate = players
                .Where(p => !p.IsHuman && p.CanMove && p.Zone == from)
                .OrderBy(p => p.IsAnchor ? 1 : 0) // flex / rotator moves before main anchor
                .ThenBy(p => targetPos is { } c ? Vector3.Distance(p.Pos, c) : 0f)
                .FirstOrDefault();
            if (candidate.Slot > 0 || (candidate.CanMove && candidate.Zone == from))
                return new YieldMove(candidate.Slot, from, deficit);
        }
        return null;
    }
}
