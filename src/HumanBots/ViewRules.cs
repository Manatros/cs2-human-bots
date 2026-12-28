using System.Numerics;

namespace HumanBots;

// Where the crosshair belongs: head height at the place he watches, never the floor at his feet and never a wall right in front of him.
// No game API in this file.
public static class ViewRules
{
    public const float HeadHeight = 64f;
    public const float Nearest = 160f;      // closer points turn the view up or down with every step
    public const float OtherLevel = 40f;    // from this difference on, he looks at another floor or down a ramp
    public const float Steepest = 40f;
    public const float OpenWithin = 45f;    // he moves his view this far to look along an open line instead of at a wall

    public const float WallNear = 150f;     // people stand like this 20 % of the calm time, bots did 29 %
    public const float OpenFar = 350f;

    // The smallest turn from yaw after which the view is open again. free = distance to the first wall in a direction. null = no wall there, or no way out.
    public static float? AwayFromWall(float yaw, Func<float, float> free)
    {
        if (free(yaw) >= WallNear) return null;
        for (float off = 15f; off <= OpenWithin; off += 15f)
        {
            float left = free(yaw + off), right = free(yaw - off);
            if (MathF.Max(left, right) >= OpenFar) return GazeGate.Wrap(left >= right ? yaw + off : yaw - off);
        }
        return null;
    }

    // Somebody told him or he heard something, and he wants to watch a line learned a few steps away. From his own place a wall can be in front of it.
    // A corner close to that place is fine, people wait at corners. So is a line that is free a hand's breadth beside it. free = distance to the first wall.
    public const float CornerShare = 0.6f, CornerDegrees = 4f;
    public static bool ClearEnough(float distance, float yaw, Func<float, float> free)
    {
        float need = distance * CornerShare;
        return free(yaw) >= need || free(yaw - CornerDegrees) >= need || free(yaw + CornerDegrees) >= need;
    }

    // Degrees below head height that he may be wrong. Good players keep the crosshair up.
    public static float MaxDown(int crosshairElo) => SkillRules.Mix(9f, 2f, (MistakeRules.ClampElo(crosshairElo) - 3000f) / 29000f);

    public static float Pitch(Vector3 eye, Vector3 at) =>
        MathF.Atan2(eye.Z - at.Z, MathF.Max(1f, new Vector2(at.X - eye.X, at.Y - eye.Y).Length())) * 180f / MathF.PI;

    // The look point for a place. ground = the floor of that place, wanted = the point he aims at with all his errors.
    public static Vector3 Level(Vector3 eye, Vector3 ground, Vector3 wanted, int crosshairElo)
    {
        var flat = new Vector2(wanted.X - eye.X, wanted.Y - eye.Y);
        float far = flat.Length();
        if (far < 1f) return wanted with { Z = eye.Z };
        var head = ground with { Z = ground.Z + HeadHeight };
        float away = new Vector2(ground.X - eye.X, ground.Y - eye.Y).Length();
        // Only a real difference in height is a reason to look down or up.
        float level = away >= Nearest && MathF.Abs(eye.Z - head.Z) > OtherLevel ? Math.Clamp(Pitch(eye, head), -Steepest, Steepest) : 0f;
        float pitch = Math.Clamp(far < Nearest ? level : Pitch(eye, wanted), level - 8f, level + MaxDown(crosshairElo));
        far = MathF.Max(far, Nearest);
        flat = Vector2.Normalize(flat) * far;
        return new Vector3(eye.X + flat.X, eye.Y + flat.Y, eye.Z - MathF.Tan(pitch * MathF.PI / 180f) * far);
    }

    // He walked up to the point he looks at, or somebody else gave him a point at his feet.
    public static bool AtHisFeet(Vector3 eye, Vector3 at) =>
        new Vector2(at.X - eye.X, at.Y - eye.Y).Length() < Nearest * 0.6f || Pitch(eye, at) > Steepest;

    // What he may look at when he knows about an enemy he cannot see. null = he knows it and keeps the angle he has.
    // seen = where he lost him from his own eyes. at = where the radar, a call or his ears put him, usually behind a wall.
    // open = lines from here on which bots really met somebody, so there is no wall in between.
    // clear = is this angle in sight from his very place? They were learned some steps around him.
    public static Vector3? Sightline(Vector3 own, Vector3 at, float age, Vector3? seen, float seenAge, bool heard, IReadOnlyList<KnownAngle> open, Func<KnownAngle, bool>? clear = null)
    {
        if (seen is { } lost && seenAge < 0.8f) return lost;
        // He runs on while nobody sees him, so a call covers more ground than a sighting.
        if (Anticipation.ExitFor(at, age + 1f, open, clear) is { } exit) return exit.Pos;
        if (seen is { } corner && seenAge < 4f) return corner;
        // A place nobody knows yet, or the openings next to it are hidden from here: he turns to steps close to him like everybody would.
        bool unknown = open.Count == 0 || clear != null && Anticipation.ExitFor(at, age + 1f, open) != null;
        return heard && unknown && Vector3.Distance(own, at) < 900f ? at : null;
    }

    // The direction he keeps when he has nothing better: the nearest open line, otherwise the view he has.
    public static float OpenYaw(Vector3 own, float yaw, IReadOnlyList<KnownAngle> open)
    {
        float best = yaw, least = OpenWithin;
        foreach (var a in open)
        {
            if (Vector3.Distance(own, a.Pos) < 250f) continue;
            float to = GazeGate.Yaw(own, a.Pos), off = MathF.Abs(GazeGate.Wrap(to - yaw));
            if (off < least) (least, best) = (off, to);
        }
        return best;
    }

    // When a visible enemy ducks behind cover, derive the nearest visible re-peek edge beside that cover
    // at head height so the bot holds the actual corner the enemy can re-peek from instead of flicking away
    // or staring into the solid wall. free = ray distance in degrees up to far.
    public static Vector3? DerivePeekCorner(Vector3 eye, Vector3 lastPeek, Func<float, float> free)
    {
        float far = new Vector2(lastPeek.X - eye.X, lastPeek.Y - eye.Y).Length();
        if (far < 60f) return null;
        float baseYaw = GazeGate.Yaw(eye, lastPeek);
        float need = MathF.Min(far * 0.72f, far - 28f);
        if (free(baseYaw) >= need) return lastPeek;
        foreach (float off in new[] { 4f, 8f, 13f, 19f, 26f })
        {
            float left = free(baseYaw + off);
            float right = free(baseYaw - off);
            float best = MathF.Max(left, right);
            if (best < need) continue;
            float yaw = GazeGate.Wrap(left >= right ? baseYaw + off : baseYaw - off);
            float rad = yaw * MathF.PI / 180f;
            float dist = MathF.Min(far, best - 12f);
            return new Vector3(eye.X + MathF.Cos(rad) * dist, eye.Y + MathF.Sin(rad) * dist, lastPeek.Z);
        }
        return null;
    }

    // A good hold spot has BOTH clear sight to the watched angle AND reachable cover within a short retreat step.
    // Never tuck behind a wall where the watched angle is blocked, and avoid standing exposed in open space.
    public const float MinCoverDist = 18f, IdealCoverMax = 155f;

    public static bool IsValidHoldSpot(bool sightClear, float nearestCoverDist) =>
        sightClear && nearestCoverDist >= MinCoverDist && nearestCoverDist <= IdealCoverMax;

    public static float HoldCoverBonus(bool sightClear, float nearestCoverDist)
    {
        if (!sightClear) return 0f;
        if (nearestCoverDist >= MinCoverDist && nearestCoverDist <= IdealCoverMax) return 1.35f;
        if (nearestCoverDist <= 260f) return 1.0f;
        return 0.72f; // exposed with no fast retreat
    }
}
