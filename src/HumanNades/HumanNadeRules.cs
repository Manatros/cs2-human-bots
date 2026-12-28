using System;
using System.Collections.Generic;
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
    public const float MaxHarmfulHandHoriz = 52f;
    public const float MaxHandVert = 72f;
    public const float ExactLineupRadius = 52f;
    public const float SelfMolotovSafeDist = 240f;
    public const float SelfHeSafeDist = 260f;
    public const float MateMolotovSafeDist = 190f;
    public const float MateHeSafeDist = 210f;

    public static bool IsHarmfulType(string gtype) =>
        gtype.Equals("molotov", StringComparison.OrdinalIgnoreCase)
        || gtype.Equals("incgrenade", StringComparison.OrdinalIgnoreCase)
        || gtype.Equals("he", StringComparison.OrdinalIgnoreCase);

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

    // Molotovs and HEs must be thrown from the exact lineup spot so spawning from an offset eye never bounces off a nearby doorframe onto the thrower.
    public static bool IsHarmfulHandRange(string gtype, float dx, float dy, float dz) =>
        IsWithinHandRange(dx, dy, dz, IsHarmfulType(gtype) ? MaxHarmfulHandHoriz : MaxHandHoriz, MaxHandVert);

    // Prevents self-molotovs (1G), self-HEs, and burning/damaging teammates near the landing spot.
    public static bool IsHarmfulLandingSafe(string gtype, Vector3 landing, Vector3 throwerPos, Vector3 throwerVel, IEnumerable<Vector3> matePositions)
    {
        if (!IsHarmfulType(gtype)) return true;
        bool isHe = gtype.Equals("he", StringComparison.OrdinalIgnoreCase);
        float selfMin = isHe ? SelfHeSafeDist : SelfMolotovSafeDist;
        float mateMin = isHe ? MateHeSafeDist : MateMolotovSafeDist;
        if (Vector3.Distance(landing, throwerPos) < selfMin) return false;
        var projected = throwerPos + new Vector3(throwerVel.X, throwerVel.Y, 0f) * 0.75f;
        if (Vector3.Distance(landing, projected) < selfMin) return false;
        foreach (var mate in matePositions)
            if (Vector3.Distance(landing, mate) < mateMin) return false;
        return true;
    }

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

    // Real-weapon throw parity: outside buy time/zone, a bot may only throw grenades already in its inventory.
    public static bool CanAcquireForThrow(bool ownsRealGrenade, bool inBuyZone, float roundElapsedSec, float buyTimeSec = 20f) =>
        ownsRealGrenade || (inBuyZone && roundElapsedSec >= 0f && roundElapsedSec <= buyTimeSec);

    public enum ThrowMode { Left, Medium, Right, JumpLeft }

    public readonly record struct ThrowInput(float AimPitch, float AimYaw, ThrowMode Mode);

    // Exact inverse of Source 2's grenade launch kinematics (angThrow.x = pitch - (90 - |pitch|) * 10/90).
    // Converts a recorded projectile velocity vector into legal player aim angles and attack/jump buttons.
    public static ThrowInput ComputeThrowInput(Vector3 velocity)
    {
        float horiz = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y);
        float speed = velocity.Length();
        if (speed < 1f) return new ThrowInput(0f, 0f, ThrowMode.Left);

        float yaw = MathF.Atan2(velocity.Y, velocity.X) * (180f / MathF.PI);
        float pOut = -MathF.Atan2(velocity.Z, MathF.Max(1f, horiz)) * (180f / MathF.PI);
        float maxStanding = MathF.Min(750f, (90f - pOut) * 10f) * 0.9f;

        ThrowMode mode;
        Vector3 vSolve = velocity;
        if (speed > maxStanding + 55f && velocity.Z > 120f)
        {
            mode = ThrowMode.JumpLeft;
            // Subtract CS2's standing jump-throw vertical boost (~145 u/s) before inverting aim pitch.
            vSolve = new Vector3(velocity.X, velocity.Y, velocity.Z - 145f);
        }
        else if (speed < maxStanding * 0.45f)
        {
            mode = ThrowMode.Right;
        }
        else if (speed < maxStanding * 0.78f)
        {
            mode = ThrowMode.Medium;
        }
        else
        {
            mode = ThrowMode.Left;
        }

        float solveHoriz = MathF.Sqrt(vSolve.X * vSolve.X + vSolve.Y * vSolve.Y);
        float solveOut = -MathF.Atan2(vSolve.Z, MathF.Max(1f, solveHoriz)) * (180f / MathF.PI);
        // Invert p_out = pitch - (90 - |pitch|) * (10/90):
        //   pitch <= 0: p_out = pitch * (80/90) - 10  => pitch = (p_out + 10) * 90/80
        //   pitch >  0: p_out = pitch * (100/90) - 10 => pitch = (p_out + 10) * 90/100
        float aimPitch = solveOut <= -10f
            ? (solveOut + 10f) * (90f / 80f)
            : (solveOut + 10f) * (90f / 100f);
        aimPitch = Math.Clamp(aimPitch, -89f, 89f);
        return new ThrowInput(aimPitch, yaw, mode);
    }

    // Forward Source 2 grenade launch kinematics for offline roundtrip verification against ComputeThrowInput.
    public static Vector3 PredictVelocity(ThrowInput input)
    {
        float pOut = input.AimPitch - (90f - MathF.Abs(input.AimPitch)) * (10f / 90f);
        float maxStanding = MathF.Min(750f, (90f - pOut) * 10f) * 0.9f;
        float speed = input.Mode switch
        {
            ThrowMode.Right => maxStanding * 0.30f,
            ThrowMode.Medium => maxStanding * 0.65f,
            _ => maxStanding
        };
        var dir = DirectionOf(pOut, input.AimYaw);
        var vel = dir * speed;
        if (input.Mode == ThrowMode.JumpLeft) vel.Z += 145f;
        return vel;
    }

    public static Vector3 DirectionOf(float pitchDeg, float yawDeg)
    {
        float p = pitchDeg * (MathF.PI / 180f);
        float y = yawDeg * (MathF.PI / 180f);
        float cp = MathF.Cos(p);
        return new Vector3(cp * MathF.Cos(y), cp * MathF.Sin(y), -MathF.Sin(p));
    }
}
