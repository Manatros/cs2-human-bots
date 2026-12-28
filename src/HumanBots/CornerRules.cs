using System.Numerics;

namespace HumanBots;

// How people come around a corner: from further away, with the crosshair already on its edge. No game API in this file.
// Measured on 48 human matches (Dust2, Mirage, Inferno, Nuke) against bots at the same corners: when an enemy comes into view for the first
// time, people stand 14 to 59 units further away from the corner, and their view is 5 to 6 degrees off him instead of 19 to 32.
// The game's own way runs along the inside of every turn. This finds the edge ahead and says how far beside it he should pass.

// At = the edge of the wall. Side = +1: the wall is on his left, -1: on his right. What he cannot see is behind it on the same side.
// Ahead and Beside = units along his way and across it.
public readonly record struct CornerEdge(Vector2 At, float Side, float Ahead, float Beside)
{
    public (int, int) Key => ((int)MathF.Round(At.X / 48f), (int)MathF.Round(At.Y / 48f));
}

public static class CornerRules
{
    public const float Reach = 700f;       // the ray test sees no further
    public const float FanStep = 7.5f;
    public const int FanSide = 8;          // rays to each side: 60 degrees
    public const float Nearest = 70f;      // from here on he goes around the corner
    public const float MaxBeside = 190f;   // further away it is somebody else's corner
    public const float MinGap = 80f;       // so much deeper behind the edge, or there is nothing to hide in
    public const float MaxTurn = 30f;      // degrees between his way and the wide one
    public const float WallRoom = 26f;     // half a player and a hand's breadth to the other wall

    // The nearest edge ahead that hides something. free = distance to the first wall in a direction (degrees), up to Reach.
    // A doorway has two of them: he goes through the middle, so there is nothing to widen (Both).
    public static CornerEdge? Find(Vector2 own, Vector2 way, Func<float, float> free, out bool both)
    {
        both = false;
        float yaw = MathF.Atan2(way.Y, way.X) * 180f / MathF.PI, middle = free(yaw);
        CornerEdge? left = OnSide(own, way, yaw, middle, 1f, free), right = OnSide(own, way, yaw, middle, -1f, free);
        if (left is { } l && right is { } r)
        {
            both = MathF.Abs(l.Ahead - r.Ahead) < 90f && l.Beside + r.Beside < 180f;
            return l.Ahead <= r.Ahead ? l : r;
        }
        return left ?? right;
    }

    private static CornerEdge? OnSide(Vector2 own, Vector2 way, float yaw, float middle, float side, Func<float, float> free)
    {
        float inner = middle, best = float.MaxValue;
        CornerEdge? found = null;
        for (int i = 1; i <= FanSide; i++)
        {
            float outer = free(yaw + side * i * FanStep);
            if (inner - outer > MinGap && outer < Reach - 5f)
            {
                // A wall along his way gets closer quickly too. Between two rays a quarter of a degree apart only a real edge still jumps.
                float a = (i - 1) * FanStep, b = i * FanStep, far = inner, near = outer;
                for (int n = 0; n < 5; n++)
                {
                    float m = (a + b) / 2f, at = free(yaw + side * m);
                    if (far - at > at - near) (b, near) = (m, at); else (a, far) = (m, at);
                }
                float rad = b * MathF.PI / 180f, ahead = near * MathF.Cos(rad), beside = near * MathF.Sin(rad);
                if (far - near > MinGap && ahead > Nearest && beside < MaxBeside && ahead < best)
                {
                    var left = new Vector2(-way.Y, way.X) * side;
                    best = ahead;
                    found = new CornerEdge(own + way * ahead + left * beside, side, ahead, beside);
                }
            }
            inner = outer;
        }
        return found;
    }

    // How far beside the edge he wants to pass. room = free way on the other side of him. alert 0..1 = how much he expects somebody there.
    // Beginners run the short way, as the game does.
    public static float Width(float beside, float room, float skill, float alert)
    {
        float want = SkillRules.Mix(30f, 125f, Math.Clamp(skill, 0f, 1f)) * SkillRules.Mix(0.55f, 1f, Math.Clamp(alert, 0f, 1f));
        return MathF.Max(beside, MathF.Min(want, beside + MathF.Max(0f, room - WallRoom)));
    }

    // Nobody knows anything, but the round is on: good players do not trust any corner.
    public static float Habit(float skill, float roundTime) => SkillRules.Mix(0.05f, 0.5f, skill) * Math.Clamp((roundTime - 6f) / 14f, 0f, 1f);

    // Does he think of it at this corner? Asked once for every corner he comes to.
    public static float Chance(float skill, float alert) => alert <= 0f ? 0f : Math.Clamp(SkillRules.Mix(0.10f, 0.95f, skill) * SkillRules.Mix(0.45f, 1.1f, alert), 0f, 0.97f);

    // The direction that passes the edge at this width. null = he is wide enough, or it is behind him.
    public static Vector2? Around(Vector2 own, Vector2 way, CornerEdge edge, float width)
    {
        var to = edge.At - own;
        float far = to.Length();
        if (far < Nearest || Vector2.Dot(to, way) < Nearest * 0.7f) return null;
        float need = MathF.Asin(Math.Clamp(width / far, 0f, 0.95f)) * 180f / MathF.PI;
        float toEdge = MathF.Atan2(to.Y, to.X) * 180f / MathF.PI, going = MathF.Atan2(way.Y, way.X) * 180f / MathF.PI;
        float has = GazeGate.Wrap(toEdge - going) * edge.Side; // degrees the edge lies beside his way
        if (has >= need - 1f) return null;
        float turn = MathF.Min(need - has, MaxTurn);
        return Turn(way, -edge.Side * turn);
    }

    public static Vector2 Turn(Vector2 v, float degrees)
    {
        var (s, c) = MathF.SinCos(degrees * MathF.PI / 180f);
        return new Vector2(v.X * c - v.Y * s, v.X * s + v.Y * c);
    }

    // Where the crosshair waits: just beside the edge, on the open side. Beginners look too far into the open or at the wall.
    public static float LookYaw(Vector2 own, CornerEdge edge, float skill, float dice)
    {
        var to = edge.At - own;
        float yaw = MathF.Atan2(to.Y, to.X) * 180f / MathF.PI;
        float beside = MathF.Atan2(18f, MathF.Max(60f, to.Length())) * 180f / MathF.PI;
        float error = (dice * 2f - 1f) * SkillRules.Mix(14f, 2.5f, Math.Clamp(skill, 0f, 1f));
        return GazeGate.Wrap(yaw - edge.Side * MathF.Max(0.5f, beside + error));
    }

    // Is this place behind the edge, on the side he cannot see?
    public static bool Behind(Vector2 own, CornerEdge edge, Vector2 place)
    {
        var to = Vector2.Normalize(edge.At - own);
        var on = place - edge.At;
        return Vector2.Dot(on, to) > -60f && (to.X * on.Y - to.Y * on.X) * edge.Side > -20f && on.Length() < 1500f;
    }

    // True when an older watched corner is now behind/beside the bot or occluded by a closer wall,
    // so the bot releases it immediately and switches to the next visible corner instead of tracking around corners.
    public static bool IsStaleOrPassed(Vector2 own, Vector2 way, CornerEdge edge, float freeToEdge)
    {
        var to = edge.At - own;
        float dist = to.Length();
        if (dist < Nearest * 0.65f || dist > Reach) return true;
        if (way.LengthSquared() > 0.01f && Vector2.Dot(to, Vector2.Normalize(way)) < 36f) return true;
        return freeToEdge < dist - 36f;
    }
}
