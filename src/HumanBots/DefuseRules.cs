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

    internal static double FakeChance(bool threat, float remaining, bool kit, int skillTier) =>
        threat && remaining >= Duration(kit) + 7f ? skillTier switch { 2 => .10, 3 => .15, _ => 0 } : 0;
}
