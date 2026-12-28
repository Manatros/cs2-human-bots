namespace HumanBots;

internal static class DefuseRules
{
    internal static float Duration(bool kit) => kit ? 5f : 10f;

    internal static bool HasTime(float remaining, float approach, bool kit) =>
        remaining > approach + Duration(kit) + 0.7f;

    internal static int? Select(IEnumerable<(int Slot, float Approach, bool Kit)> candidates, float remaining) =>
        candidates.Where(c => HasTime(remaining, c.Approach, c.Kit))
            .OrderBy(c => c.Approach + Duration(c.Kit))
            .ThenByDescending(c => c.Kit)
            .ThenBy(c => c.Slot)
            .Select(c => (int?)c.Slot)
            .FirstOrDefault();

    internal static bool MayRetry(float elapsed, float remaining, bool kit, bool retried, bool quiet, bool lineClear) =>
        !retried && quiet && lineClear && elapsed >= 1f && HasTime(remaining, 0f, kit);

    internal const float DefuseHeardRange = 1350f;

    internal static double FakeChance(bool threat, float remaining, bool kit, int skillTier) =>
        threat && remaining >= Duration(kit) + 7f ? skillTier switch { 1 => .14, 2 => .30, 3 => .42, _ => 0 } : 0;

    // Delay (seconds) before a T who heard the defuse tap swings to check the bomb.
    // Low ranks bite immediately; high ranks mix crisp checks with anti-fake patience on the first tap,
    // and swing fast when C4 time is tight or a second tap happens.
    internal static float PeekDelay(int elo, float c4Left, int tapCount, float roll)
    {
        float r = Math.Clamp(roll, 0f, 1f);
        if (c4Left <= 11.5f || tapCount >= 2)
        {
            if (elo >= 18000) return 0.20f + r * 0.40f;
            if (elo >= 10000) return 0.30f + r * 0.50f;
            return 0.45f + r * 0.65f;
        }
        if (elo < 10000) return 0.35f + r * 0.65f;
        if (elo < 18000) return r < 0.72f ? 0.35f + (r / 0.72f) * 0.65f : 1.35f + ((r - 0.72f) / 0.28f) * 0.95f;
        if (elo < 29000) return r < 0.58f ? 0.30f + (r / 0.58f) * 0.65f : 1.40f + ((r - 0.58f) / 0.42f) * 1.15f;
        return r < 0.50f ? 0.25f + (r / 0.50f) * 0.55f : 1.45f + ((r - 0.50f) / 0.50f) * 1.15f;
    }

    // After peeking and confirming the bomb is empty (CT faked), disciplined players fall back to cover instead of standing exposed.
    internal static bool ShouldRetreatAfterEmptyCheck(int elo, float c4Left, bool hasCoverPost) =>
        elo >= 12000 && c4Left > 8.0f && hasCoverPost;
}
