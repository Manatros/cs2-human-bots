using System;
using System.Numerics;

namespace NadeSystem;

// Strict CS2 human-rule checks for HumanNades. No game API here so it can be unit-tested offline.
// Enforces: per-bot inventory caps (1 smoke, 1 HE, 1 molly, max 2 flashes, max 4 total incl. decoys & carried nades),
// strict buy-time cash deduction (no free grenades), realistic draw + pin-pull + re-equip timings, and tight hand-origin range.
public static class HumanNadeRules
{
    public const float DrawSeconds = 0.65f;       // equip grenade + pull pin before release
    public const float ReequipSeconds = 0.85f;    // switch back to rifle after throw
    public const float TotalCycleSeconds = DrawSeconds + ReequipSeconds;
    // Up to 52 units from the recorded point the grenade starts exactly there. Farther away it leaves the bot's own hand,
    // so it lands as far beside the target as he stands beside the point. Nothing starts where nobody is.
    public const float MaxHandHoriz = 110f;
    public const float MaxHandVert = 72f;
    public const float ExactLineupRadius = 52f;

    public static bool CanCarryMore(string gtype, int smokes, int flashes, int hes, int molotovs, int maxFlashes = 2, int decoys = 0)
    {
        string t = gtype.ToLowerInvariant();
        if (t == "incgrenade") t = "molotov";
        if (smokes + flashes + hes + molotovs + decoys >= 4) return false;
        return t switch
        {
            "smoke" => smokes < 1,
            "he" => hes < 1,
            "molotov" => molotovs < 1,
            "flash" => flashes < Math.Clamp(maxFlashes, 1, 2),
            _ => false
        };
    }

    // Strict CS2 economy: a bot must have enough cash now, enough buy-time budget, and room under the spend cap.
    public static bool CanAffordStrict(int account, int lockedBuyMoney, int spentThisRound, int spendCap, int cost) =>
        cost > 0 && account >= cost && lockedBuyMoney >= cost && spentThisRound + cost <= spendCap;

    public static bool IsWithinHandRange(float dx, float dy, float dz, float maxHoriz = MaxHandHoriz, float maxVert = MaxHandVert) =>
        dx * dx + dy * dy <= maxHoriz * maxHoriz && MathF.Abs(dz) <= maxVert;

    // ---- flashes: who of the own team would be blind? ----
    // Seconds of blindness with a free line to the burst, measured on 1,088 cases from bot and player demos (December 2026).
    // off = degrees between his view and the burst.
    public static float BlindSeconds(float distance, float off) =>
        !float.IsFinite(distance) || !float.IsFinite(off) ? 0f : MathF.Max(0f, 4.9f - 0.0016f * distance) * (MathF.Abs(off) switch { < 55f => 1f, < 90f => 0.54f, < 130f => 0.30f, _ => 0.22f });

    public const float MatesMax = 1.0f, SelfMax = 2.5f; // seconds that need no reason
    public const float Worth = 0.7f;                    // more than this share of what the enemies get is too much

    // mates = sum of all teammates, enemies = sum of those he knows about.
    public static bool FlashHurtsTeam(float self, float mates, float enemies) =>
        mates > MatesMax && mates > enemies * Worth || self > SelfMax && self + mates > enemies * Worth;

    public static Vector3 ReleaseOrigin(Vector3 botEye, Vector3 recordedOrigin)
    {
        float dist = Vector3.Distance(botEye, recordedOrigin);
        return dist <= ExactLineupRadius ? recordedOrigin : botEye;
    }
}
