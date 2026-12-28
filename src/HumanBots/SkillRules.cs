namespace HumanBots;

// What a single player is good and bad at. No game API in this file, so the rules can be tested offline.
// Every rank has a budget. Two bots of the same rank are equally strong overall, but not in the same things.
public enum Skill
{
    Aim,         // precision and mouse control in a fight
    Tapping,     // first-bullet precision and crisp 1-3 round taps/bursts at mid-long range
    Reaction,    // time from seeing to acting
    Spray,       // recoil control and sustained spray stability
    Movement,    // counter-strafes, jiggles, duel crouches
    Crosshair,   // how well the crosshair waits where somebody will appear
    GameSense,   // how many angles he has in mind, and whether they are the right ones
    Positioning, // leaves burnt spots, picks unusual ones
    Utility,     // smokes, flashes and opening/execute utility mastery + flash turns
    Teamplay,    // trades, staying together and reacting to calls
    Composure,   // surprised, blinded, last alive: how much of the rest is left
    Learning     // how fast he adapts to these opponents during the match
}

public sealed class SkillSet
{
    public const int Count = 12;
    private readonly float[] _level = new float[Count];

    public required int Elo { get; init; }
    public bool IsFlat { get; init; } // exactly the average of his rank

    public float this[Skill s]
    {
        get => _level[(int)s];
        internal set => _level[(int)s] = value;
    }

    // The rank whose average player is this good at it. Lets the calibrated rank values be used per skill.
    public int EloOf(Skill s) => IsFlat ? Elo : SkillRules.EloAt(this[s]);

    // Rises with every skill, weighted by how much it decides rounds.
    public float Total => SkillRules.WeightedTotal(this);

    public Skill Best => Enum.GetValues<Skill>().MaxBy(s => this[s]);
    public Skill Worst => Enum.GetValues<Skill>().MinBy(s => this[s]);

    public string Describe() => string.Join(" ", Enum.GetValues<Skill>().Select(s =>
        FormattableString.Invariant($"{s.ToString().ToLowerInvariant()}={(int)MathF.Round(this[s] * 100)}")));
}

public static class SkillRules
{
    // Average level of a rank. Rises fast at the bottom and saturates at the top: nobody at 25k lacks a basic skill.
    private static readonly (int Elo, float Mean, float Spread, float Peak)[] Curve =
    [
        // Spread = random part per skill, Peak = extra for the one or two things somebody is known for.
        (3000,  0.15f, 0.060f, 0.13f),
        (5000,  0.23f, 0.075f, 0.16f),
        (10000, 0.41f, 0.085f, 0.18f),
        (15000, 0.57f, 0.080f, 0.17f),
        (20000, 0.72f, 0.060f, 0.13f),
        (25000, 0.85f, 0.035f, 0.08f),
        (32000, 0.95f, 0.012f, 0.03f),
    ];

    // Share of each skill in winning rounds. Estimates, not measured. Order = enum Skill, sum = 1.
    private static readonly float[] Weights = [0.13f, 0.08f, 0.11f, 0.08f, 0.10f, 0.13f, 0.12f, 0.08f, 0.05f, 0.05f, 0.04f, 0.03f];

    public const float Lowest = 0.03f, Highest = 1f;

    public static float WeightOf(Skill s) => Weights[(int)s];

    public static float MeanOf(int elo) => At(elo).Mean;

    private static (float Mean, float Spread, float Peak) At(int elo)
    {
        var c = Curve;
        if (elo <= c[0].Elo) return (c[0].Mean, c[0].Spread, c[0].Peak);
        for (int i = 1; i < c.Length; i++)
        {
            if (elo > c[i].Elo) continue;
            float f = (elo - c[i - 1].Elo) / (float)(c[i].Elo - c[i - 1].Elo);
            return (Mix(c[i - 1].Mean, c[i].Mean, f), Mix(c[i - 1].Spread, c[i].Spread, f), Mix(c[i - 1].Peak, c[i].Peak, f));
        }
        return (c[^1].Mean, c[^1].Spread, c[^1].Peak);
    }

    // Inverse of the average curve. It goes on beyond both ends: the weakest side of a silver is worse than the average silver.
    public static int EloAt(float level)
    {
        var c = Curve;
        for (int i = 1; i < c.Length; i++)
            if (level <= c[i].Mean || i == c.Length - 1) return (int)MathF.Round(Mix(c[i - 1].Elo, c[i].Elo, (level - c[i - 1].Mean) / (c[i].Mean - c[i - 1].Mean)));
        return c[^1].Elo; // not reached
    }

    public static float Mix(float a, float b, float f) => a + (b - a) * f;

    // What a role trains, in units of the rank's peak. The rest is up to the player.
    public static float RoleBias(string role, Skill s) => (role.ToLowerInvariant(), s) switch
    {
        ("entry", Skill.Aim or Skill.Movement) => 0.45f,
        ("entry", Skill.Tapping or Skill.Reaction) => 0.35f,
        ("entry", Skill.Positioning or Skill.GameSense) => -0.4f,
        ("awper", Skill.Crosshair) => 0.6f,
        ("awper", Skill.Reaction or Skill.Positioning) => 0.4f,
        ("awper", Skill.Tapping) => 0.3f,
        ("awper", Skill.Spray) => -0.8f,
        ("rifler", Skill.Spray) => 0.45f,
        ("rifler", Skill.Aim or Skill.Tapping) => 0.3f,
        ("lurker", Skill.GameSense or Skill.Positioning) => 0.5f,
        ("lurker", Skill.Tapping) => 0.25f,
        ("lurker", Skill.Teamplay) => -0.8f,
        ("support", Skill.Utility or Skill.Teamplay) => 0.75f,
        ("support", Skill.Spray) => 0.2f,
        ("support", Skill.Aim or Skill.Tapping) => -0.35f,
        _ => 0f
    };

    // bias = extra from the personality file, in the same unit as RoleBias. form = -0.07 .. +0.07, today's shape.
    public static SkillSet Roll(int elo, string role, Random rng, IReadOnlyDictionary<Skill, float>? bias = null, float form = 0f)
    {
        var (mean, spread, peak) = At(elo);
        var set = new SkillSet { Elo = elo };
        var shift = new float[SkillSet.Count];
        foreach (var s in Enum.GetValues<Skill>())
            shift[(int)s] = Gauss(rng) * spread + peak * Math.Clamp(RoleBias(role, s) + (bias?.GetValueOrDefault(s) ?? 0f), -1.2f, 1.2f);

        // One or two things he is known for, and as many he never learned.
        var order = Enum.GetValues<Skill>().OrderBy(_ => rng.Next()).ToArray();
        int known = 1 + rng.Next(2);
        for (int i = 0; i < known; i++)
        {
            shift[(int)order[i]] += peak;
            shift[(int)order[^(i + 1)]] -= peak;
        }

        // No side is further away from the rank than 1.6 peaks: a 15k player may react like a 25k one, but not like a pro.
        float lowest = MathF.Max(Lowest, mean - 1.6f * peak), highest = MathF.Min(Highest, mean + 1.6f * peak);
        foreach (var s in Enum.GetValues<Skill>()) set[s] = Math.Clamp(mean + shift[(int)s], lowest, highest);

        // The budget: every strong side is paid for with a weak one. Form moves the whole budget a little.
        float target = Math.Clamp(mean * (1f + form * 0.5f), Lowest, Highest);
        for (int pass = 0; pass < 12; pass++)
        {
            float gap = target - WeightedTotal(set);
            if (MathF.Abs(gap) < 0.0005f) break;
            // Only skills that can still move take part.
            float room = Enum.GetValues<Skill>().Where(s => gap > 0f ? set[s] < highest : set[s] > lowest).Sum(WeightOf);
            if (room <= 0f) break;
            foreach (var s in Enum.GetValues<Skill>())
                if (gap > 0f ? set[s] < highest : set[s] > lowest) set[s] = Math.Clamp(set[s] + gap / room, lowest, highest);
        }
        return set;
    }

    // Everybody at the average of his rank: used when skill profiles are switched off.
    public static SkillSet Flat(int elo)
    {
        var set = new SkillSet { Elo = elo, IsFlat = true };
        foreach (var s in Enum.GetValues<Skill>()) set[s] = MeanOf(elo);
        return set;
    }

    public static float WeightedTotal(SkillSet set)
    {
        float sum = 0f;
        foreach (var s in Enum.GetValues<Skill>()) sum += set[s] * WeightOf(s);
        return sum;
    }

    internal static float Gauss(Random rng)
    {
        double u = 1.0 - rng.NextDouble(), v = rng.NextDouble();
        return Math.Clamp((float)(Math.Sqrt(-2.0 * Math.Log(u)) * Math.Cos(2.0 * Math.PI * v)), -2f, 2f);
    }
}
