namespace HumanBots;

internal static class InspectRules
{
    internal static float Cooldown(int tier) => tier switch { 0 => 55f, 1 => 65f, 2 => 85f, _ => 110f };

    internal static bool CanInspect(bool quiet, bool urgent, bool stableWeapon, bool loadedOrKnife, float range) =>
        quiet && !urgent && stableWeapon && loadedOrKnife && range >= 850f;

    internal static double Chance(string style, bool ego) => 0.0015 * (ego || style == "aggressive" ? 1.5 : style == "defensive" ? .5 : 1);
}
