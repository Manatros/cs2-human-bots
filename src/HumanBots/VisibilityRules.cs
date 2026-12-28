using System.Numerics;

namespace HumanBots;

internal enum LineStatus { Unknown, Blocked, Clear }

internal static class VisibilityRules
{
    internal const float FireHoldSeconds = 0.05f;

    internal static LineStatus Classify(float fraction, bool hit, bool startsInSolid, bool hitTarget)
    {
        if (!(fraction >= 0 && fraction <= 1)) return LineStatus.Unknown;
        if (startsInSolid) return LineStatus.Blocked;
        if (hit) return hitTarget ? LineStatus.Clear : LineStatus.Blocked;
        return fraction == 1 ? LineStatus.Clear : LineStatus.Blocked;
    }

    internal static LineStatus Combine(LineStatus head, LineStatus chest) =>
        head == LineStatus.Clear || chest == LineStatus.Clear ? LineStatus.Clear :
        head == LineStatus.Blocked && chest == LineStatus.Blocked ? LineStatus.Blocked : LineStatus.Unknown;

    // Let native combat handle unavailable samples. Only measured obstruction renews the short hold.
    internal static bool HoldFire(LineStatus contact, LineStatus aim) =>
        contact == LineStatus.Blocked || aim == LineStatus.Blocked;

    // Sample actual aim near this contact, only as far as the contact's depth.
    // This catches low cover when the head is exposed but the crosshair is below it.
    internal static float AimDepth(Vector3 toContact, Vector3 direction)
    {
        const float contactRadius = 24f;
        float depth = Vector3.Dot(toContact, direction);
        return depth > 0f && (toContact - direction * depth).LengthSquared() <= contactRadius * contactRadius
            ? depth : 0f;
    }
}
