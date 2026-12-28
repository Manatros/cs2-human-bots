namespace HumanBots;

// Pure per-rank mechanical mistake and habit formulas, calibrated against human CS2 demos and Leetify stats.
// Zero game API dependencies so BrainTests can verify all curves offline.
public static class MistakeRules
{
    public static float ClampElo(int elo) => Math.Clamp(elo, 3000f, 32000f);

    // Human demo baseline: low/mid ranks make about 3 aim moves, pros about 1-2.
    public static int MicroAdjustmentMoves(int aimElo)
    {
        float f = (ClampElo(aimElo) - 3000f) / 29000f;
        return f < 0.35f ? 3 : f < 0.75f ? 2 : 1;
    }

    // Human low/mid mistakes remain visible, while the very top should mostly land with one correction.
    public static float OveraimDegrees(int aimElo)
    {
        int elo = (int)ClampElo(aimElo);
        if (elo < 7500) return 0.88f;
        if (elo < 12500) return 1.07f;
        if (elo < 22500) return 1.18f;
        return 1.27f;
    }

    // Lower ranks hold slightly below head height; pro crosshair placement stays near the head.
    public static float PreaimLowOffsetUnits(int crosshairElo)
    {
        float f = (ClampElo(crosshairElo) - 3000f) / 29000f;
        return SkillRules.Mix(10f, 0f, f);
    }

    // Running is increasingly punished before a precision shot as rank rises.
    public static double RunningShotChance(int movementElo) =>
        1d - CounterStrafeChance(movementElo);

    // A rejected roll covers the same half-second as the recent-fire check.
    public static bool TryCrouchRoll(float now, float next, bool accepted, out float retryAt)
    {
        retryAt = now < next || accepted ? next : now + 0.5f;
        return now >= next && accepted;
    }

    // Keep an active peek or brake intact. Flash reflexes remain separate.
    public static bool CanAddDuelCrouch(float vx, float vy, bool movingAction, bool emergency) =>
        !movingAction && (emergency || vx * vx + vy * vy <= 75f * 75f);

    // Chance to crouch in a duel.
    public static double CrouchChance(int movementElo)
    {
        float f = (ClampElo(movementElo) - 3000f) / 29000f;
        return SkillRules.Mix(0.10f, 0.30f, f);
    }

    // A delayed crouch may start from bullet 3; even high burst caps do not make it look automatic.
    public static (int Min, int MaxExclusive) CrouchBulletRange(int movementElo, int burstCap)
    {
        int max = Math.Clamp(burstCap, 3, 6);
        int min = 3;
        return (min, max + 1);
    }

    // Max movement speed (u/s) for weapons that require stopping / counter-strafing to shoot accurately.
    // Returns 0 for SMGs, shotguns and light pistols that are normally fired on the move.
    public static float PrecisionWeaponMaxSpeed(string weapon) => weapon.ToLowerInvariant() switch
    {
        "ak47" => 215f,
        "m4a1" or "m4a1_silencer" => 225f,
        "galilar" => 215f,
        "famas" or "aug" => 220f,
        "sg556" => 210f,
        "awp" => 200f,
        "ssg08" or "deagle" or "revolver" => 230f,
        "scar20" or "g3sg1" => 215f,
        _ => 0f
    };

    // Probability a player counter-strafes cleanly before shot 1 (Leetify: 63% at 1k -> 80%+ at 25k+).
    public static double CounterStrafeChance(int movementElo)
    {
        float f = (ClampElo(movementElo) - 3000f) / 29000f;
        return Math.Clamp(0.58 + 0.37 * MathF.Pow(f, 0.72f), 0.55, 0.96);
    }

    // Projects world velocity onto player's yaw and returns negated normalized (ForwardMove, LeftMove) in [-1, 1].
    public static (float ForwardMove, float LeftMove) BrakeInput(float vx, float vy, float yawDeg)
    {
        float speed = MathF.Sqrt(vx * vx + vy * vy);
        if (speed < 1f) return (0f, 0f);
        float rad = yawDeg * MathF.PI / 180f;
        float cos = MathF.Cos(rad), sin = MathF.Sin(rad);
        // Forward = (cos, sin), Left = (-sin, cos)
        float fwd = vx * cos + vy * sin;
        float left = -vx * sin + vy * cos;
        float maxComp = MathF.Max(MathF.Abs(fwd), MathF.Abs(left));
        if (maxComp < 1f) return (0f, 0f);
        return (-fwd / maxComp, -left / maxComp);
    }

    // Time (seconds) to suppress InAttack while braking (human stop_to_shot_ms median: 62-78 ms).
    public static float StopToShotDelay(int movementElo, float speedRatio)
    {
        float f = (ClampElo(movementElo) - 3000f) / 29000f;
        float baseMs = SkillRules.Mix(85f, 58f, f);
        float scale = Math.Clamp((speedRatio - 0.34f) / 0.66f, 0.25f, 1.0f);
        return baseMs * scale / 1000f;
    }

    // Probability of panic-firing while still turning (human shot_while_turning: ~17-20%, higher close range).
    public static double PanicTurnFireChance(int aimElo, float dist)
    {
        float f = (ClampElo(aimElo) - 3000f) / 29000f;
        double baseChance = SkillRules.Mix(0.28f, 0.14f, f);
        if (dist < 380f) baseChance = Math.Min(0.65, baseChance * 1.8);
        return baseChance;
    }

    // Extra settle delay (seconds) when crosshair is far off target on an unexpected/known contact.
    public static float TurnGateDelay(float offGazeDeg, int aimElo, ContactKind kind, bool panicFire)
    {
        if (panicFire || kind == ContactKind.Expected || offGazeDeg <= 6f) return 0f;
        float f = (ClampElo(aimElo) - 3000f) / 29000f;
        float turnRate = SkillRules.Mix(110f, 220f, f); // deg/s
        return Math.Clamp((offGazeDeg - 4f) / turnRate, 0.02f, 0.20f);
    }

    // Probability of panic-overspraying 10-16 bullets with a rifle (human long_spray_rifle_mid ~14-16%, far ~5%).
    public static double OversprayChance(int sprayElo, float dist, bool isSmg)
    {
        if (isSmg) return 0.0;
        float f = (ClampElo(sprayElo) - 3000f) / 29000f;
        if (dist >= 1000f) return SkillRules.Mix(0.06f, 0.03f, f);
        return SkillRules.Mix(0.25f, 0.09f, f);
    }

    // Probability of compulsive reloading when magazine is between 50% and 90% full (human reload_over_half_full: 24-40%).
    public static double CompulsiveReloadChance(int composureElo, float ammoRatio)
    {
        if (ammoRatio is <= 0.50f or >= 0.90f) return 0.0;
        float f = (ClampElo(composureElo) - 3000f) / 29000f;
        return SkillRules.Mix(0.32f, 0.14f, f);
    }

    // Human demo burst pauses are about 390-490 ms; rank and a sprayer personality adjust the pace.
    public static float BurstPauseSeconds(int sprayElo, float cyclePauseMs, float burstScale, float random01)
    {
        float elo = ClampElo(sprayElo);
        float rank = elo < 12500f ? 1.45f : elo < 22000f ? 1.85f : 2.25f;
        float pers = Math.Clamp(1f / MathF.Sqrt(MathF.Max(0.1f, burstScale)), 0.8f, 1.25f);
        float jitter = 0.85f + Math.Clamp(random01, 0f, 1f) * 0.30f;
        return cyclePauseMs / 1000f * rank * pers * jitter;
    }
}
