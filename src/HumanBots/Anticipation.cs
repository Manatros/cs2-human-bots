using System.Numerics;

namespace HumanBots;

// Where a bot expects somebody, and what happens when it is right or wrong. No game API in this file.
// Expected: the crosshair is there already and the shot comes sooner. Unexpected: a short moment of "wait, what?".

// Weight 0..1 = how sure he is. Fresh = he has a reason right now (seen, heard, called), not only habit.
// Urgent = seen with his own eyes or shot at from there a moment ago.
// Blind = there is a wall in between. He counts on it, but there is nothing to look at.
public readonly record struct Expectation(Vector3 Pos, float Weight, bool Fresh, int Id, bool Urgent = false, bool Blind = false);

public enum ContactKind { Expected, Known, Surprise }

// Reaction and Focus are factors on the bot's own values, ExtraDelay is in seconds.
public readonly record struct ContactResult(ContactKind Kind, float Certainty, float Reaction, float Focus, float ExtraDelay);

public static class Anticipation
{
    // Round roster order is stable, unlike sparse server slot numbers. For 5v5 a phase
    // has at most two routine jobs. Larger servers use a longer cycle to avoid starvation.
    public static bool Due(int tick, int index, int count) =>
        (tick - index) % Math.Max(6, (count + 1) / 2) == 0;

    // ---- how much fits into his head ----

    // Angles he keeps in mind at once: 1 for a beginner, up to 5 for a pro.
    public static int AnglesInMind(float gameSense) => 1 + (int)MathF.Round(Math.Clamp(gameSense, 0f, 1f) * 4f);

    // Does he know this common angle of the map at all? Always the same answer for the same bot and corner.
    public static bool KnowsAngle(int spotId, int botSeed, float share, float gameSense)
    {
        float dice = ((uint)unchecked((spotId ^ botSeed) * (int)2654435761u) >> 8) / 16777216f;
        // The most common angles are learned first.
        return dice < Math.Clamp(gameSense * 0.85f + share * 1.2f - 0.05f, 0.02f, 1f);
    }

    // Belief about an enemy who was seen, heard or called. Confidence drops with time, slower with more game sense.
    public static float BeliefWeight(float age, bool firstHand, float gameSense)
    {
        float memory = SkillRules.Mix(2.0f, 6.0f, gameSense);
        return (firstHand ? 1f : 0.8f) * MathF.Max(0f, 1f - age / memory);
    }

    // The known angle through which a hidden enemy will most likely come: close to where he was, given how far he can run.
    public static KnownAngle? ExitFor(Vector3 enemy, float age, IReadOnlyList<KnownAngle> angles, Func<KnownAngle, bool>? clear = null)
    {
        float reach = 220f + 230f * MathF.Min(age, 4f);
        KnownAngle? best = null;
        float score = 0f;
        foreach (var a in angles)
        {
            float d = Vector3.Distance(a.Pos, enemy);
            if (d > reach) continue;
            float s = (1f - d / reach) * (0.25f + a.Share);
            if (s > score && (clear == null || clear(a))) (score, best) = (s, a);
        }
        return best;
    }

    // A learned angle right next to an enemy behind a wall makes him look there. From his own place it must be in sight for that.
    public static bool HiddenWith(IEnumerable<Expectation> mind, KnownAngle a, Func<KnownAngle, bool> clear) =>
        mind.Any(e => e.Blind && Vector3.Distance(e.Pos, a.Pos) < AngleMemory.SameSpot) && !clear(a);

    // Everything he has in mind right now, strongest first, no more than fits.
    public static List<Expectation> Pick(IEnumerable<Expectation> all, float gameSense)
    {
        var list = new List<Expectation>();
        foreach (var e in all.Where(e => e.Weight > 0.04f).OrderByDescending(e => e.Weight))
        {
            int same = list.FindIndex(k => Vector3.Distance(k.Pos, e.Pos) < AngleMemory.SameSpot);
            if (same >= 0)
            {
                var k = list[same];
                // News brings its own place, which was checked for walls. A habit next to it was not.
                if (k.Blind && !e.Blind || !k.Fresh && e.Fresh && !e.Blind) k = k with { Pos = e.Pos, Id = e.Id, Blind = false };
                list[same] = k with { Weight = 1f - (1f - k.Weight) * (1f - e.Weight * 0.6f), Fresh = k.Fresh || e.Fresh, Urgent = k.Urgent || e.Urgent };
            }
            else list.Add(e);
        }
        return list.OrderByDescending(e => e.Weight).Take(AnglesInMind(gameSense)).ToList();
    }

    // ---- the view ----

    private const float ThinkStep = 0.1f; // seconds between two calls of Gaze

    // Which of them he looks at. Good players hold the best angle steadily and only check adjacent threats in between;
    // fresh enemy info locks focus until it fades or a stronger threat appears. Anti-whip avoids 180-deg ping-ponging.
    public static int Gaze(IReadOnlyList<Expectation> mind, int current, float held, Random rng, float gameSense, Vector3? eye = null)
    {
        if (mind.Count == 0) return -1;
        if (current < 0 || current >= mind.Count) return 0;
        // Fresh information wins at once.
        if (mind[0].Fresh && !mind[current].Fresh) return 0;
        // Stay locked on fresh intel unless another fresh threat is clearly stronger.
        if (mind[current].Fresh)
        {
            if (mind[0].Fresh && held > 0.45f && mind[0].Weight > mind[current].Weight + 0.22f) return 0;
            return current;
        }
        // Realistic steady holds: 3.2..7.5s on primary angles instead of twitchy 1s whipping.
        float dwell = SkillRules.Mix(3.2f, 6.8f, mind[current].Weight) * SkillRules.Mix(1.25f, 0.85f, gameSense);
        if (held < MathF.Max(2.2f, dwell) || mind.Count == 1) return current;
        // He asks himself about once per dwell time. With a roll at every thought (ten a second) even a small chance came true within a second.
        if (rng.NextSingle() > ThinkStep / dwell) return current;
        var weights = new float[mind.Count];
        float sum = 0f;
        for (int i = 0; i < mind.Count; i++)
        {
            if (i == current) continue;
            float w = mind[i].Weight;
            // Holding means holding: he leaves his angle only for one that is clearly better, and looks behind himself rarely.
            if (eye is { } e && !mind[i].Fresh && AngleBetween(e, mind[current].Pos, mind[i].Pos) is > 60f and var apart)
                w *= mind[i].Weight > mind[current].Weight * 1.3f ? 0.6f : apart > 110f ? 0.05f : 0.15f;
            weights[i] = w;
            sum += w;
        }
        // Strong bias to keep holding the primary angle when checking secondary habits.
        float keep = mind[current].Weight * 1.6f;
        float r = rng.NextSingle() * (sum + keep);
        for (int i = 0; i < mind.Count; i++)
        {
            if (i == current) continue;
            r -= weights[i];
            if (r <= 0f) return i;
        }
        return current;
    }

    // Crosshair error in units at the target: sideways and up or down. Beginners look slightly lower.
    public static Vector3 CrosshairError(float crosshair, float distance, Random rng)
    {
        float deg = SkillRules.Mix(6.5f, 0.7f, crosshair);
        float unit = MathF.Tan(deg * MathF.PI / 180f) * Math.Clamp(distance, 150f, 2500f);
        float low = SkillRules.Mix(14f, 0f, crosshair); // below head height, calibrated to human +0.2..+0.8 deg
        return new Vector3(SkillRules.Gauss(rng) * 0.5f * unit, SkillRules.Gauss(rng) * 0.5f * unit,
            Math.Clamp(SkillRules.Gauss(rng) * 0.25f * unit, -40f, 40f) - low * rng.NextSingle());
    }

    // ---- the moment of contact ----

    // Certainty that somebody comes from this direction: 0 = never thought of it, 1 = waiting for him.
    public static float Certainty(Vector3 eye, Vector3 enemy, IReadOnlyList<Expectation> mind)
    {
        float miss = 1f;
        foreach (var e in mind)
        {
            float off = AngleBetween(eye, enemy, e.Pos);
            float hit = MathF.Exp(-(off * off) / (2f * 11f * 11f)) * (0.35f + 0.65f * MathF.Min(1f, e.Weight));
            miss *= 1f - Math.Clamp(hit, 0f, 0.98f);
        }
        return 1f - miss;
    }

    // offGaze = degrees between crosshair and enemy when he appears.
    // The turn itself takes time in the game already, so it only counts for the kind of contact.
    public static ContactResult Contact(float certainty, float offGaze, SkillSet skills)
    {
        certainty = Math.Clamp(certainty, 0f, 1f);
        float composure = skills[Skill.Composure];
        bool waiting = certainty >= 0.45f && offGaze < 14f;
        // Somebody who walks right into the crosshair is not much of a surprise, even if nobody expected him there.
        certainty = MathF.Max(certainty, 0.45f * Math.Clamp(1f - (offGaze - 4f) / 22f, 0f, 1f));
        var kind = waiting ? ContactKind.Expected : certainty >= 0.30f ? ContactKind.Known : ContactKind.Surprise;

        float bonus = waiting ? certainty * SkillRules.Mix(0.12f, 0.35f, skills[Skill.Crosshair]) : 0f;
        float doubt = 1f - Math.Clamp(certainty / 0.30f, 0f, 1f); // 1 = complete surprise, 0 from "known" on
        // About 0.13 s for a beginner and 0.05 s for a pro, on top of his attack delay. Estimate.
        float extra = doubt * SkillRules.Mix(0.14f, 0.05f, composure);
        float focus = 1f - bonus * 0.6f + doubt * SkillRules.Mix(0.35f, 0.12f, composure);
        return new ContactResult(kind, certainty, 1f - bonus, focus, extra);
    }

    // ---- mind games ----

    // Chance to leave a place after a fight or after being seen. burnt = how much they expect him there, 0..1.
    public static float LeaveChance(float positioning, float burnt, bool killed) =>
        Math.Clamp((killed ? 0.75f : 0.45f) * positioning * (0.4f + 0.8f * burnt), 0f, 0.9f);

    // Value of a new place. usual = everybody stands there, burnt = these opponents met him there.
    // Good players like the unusual one, because a surprised enemy shoots later.
    public static float PlaceScore(float usual, float burnt, float distance, float positioning)
    {
        float safe = 1f - 0.9f * burnt;
        float odd = SkillRules.Mix(0.25f + 0.75f * usual, 1f - 0.55f * usual, positioning); // beginners go where everybody goes
        return MathF.Max(0f, safe) * odd * (1f - 0.35f * Math.Clamp(distance / 900f, 0f, 1f));
    }

    public static float AngleBetween(Vector3 eye, Vector3 a, Vector3 b)
    {
        var u = a - eye;
        var v = b - eye;
        float len = u.Length() * v.Length();
        return len < 1e-3f ? 0f : MathF.Acos(Math.Clamp(Vector3.Dot(u, v) / len, -1f, 1f)) * 180f / MathF.PI;
    }
}
