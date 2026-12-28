namespace HumanBots;

// Critically damped look-spring kinematics for CCSBot. No game API here, so it can be simulated and tested offline.
// CS2-Bot-Improver ships LookAngleMaxAccelNormal = 99999... (clamped to ~15000 deg/s^2) and Stiff=3000 / Damp=45
// (damping ratio 0.41). Large turns overshoot past 180 deg, wrap across the antipode, and spin continuously in place.
// Keeping zeta >= 1.0 (c >= 2 * sqrt(k)) and human angular acceleration eliminates orbital spinning at every rank.
public readonly record struct LookSpring(
    float AccelNormal, float StiffNormal, float DampNormal,
    float AccelAtk, float StiffAtk, float DampAtk);

public static class LookPhysics
{
    private static readonly (int Elo, float AccelN, float StiffN, float AccelA, float StiffA)[] Curve =
    [
        (3000,  1500f,  85f,  2200f,  125f),
        (5000,  2000f, 115f,  3000f,  185f),
        (10000, 3000f, 195f,  4600f,  320f),
        (15000, 4200f, 300f,  6600f,  490f),
        (20000, 5600f, 430f,  8800f,  680f),
        (25000, 7000f, 560f, 11000f,  860f),
        (32000, 8400f, 700f, 13200f, 1040f),
    ];

    // Use effective stiffness k/m in the native spring. The controller exposes acceleration,
    // stiffness and damping but no angular velocity setter. Enforce travel time before shot one.
    // Calibrated against human Mirage 64 Hz reaction_bench (flick median 469 ms vs prior bot 727 ms).
    private static readonly (float Mass, float Speed, float F0, float F1)[] Handling =
    [
        (1.30f, 290, 24, 18), (1.18f, 370, 20, 16), (1.04f, 490, 15, 13),
        (0.92f, 620, 11, 10), (0.82f, 740,  8,  8), (0.74f, 860,  7,  6), (0.66f, 980, 5, 5)
    ];

    internal static (float Mass, float Speed, float F0, float F1) Profile(int elo)
    {
        int i = 1;
        while (i < Curve.Length - 1 && elo > Curve[i].Elo) i++;
        float t = Math.Clamp((elo - Curve[i-1].Elo) / (float)(Curve[i].Elo - Curve[i-1].Elo), 0, 1);
        var a = Handling[i-1];
        var b = Handling[i];
        return (float.Lerp(a.Mass, b.Mass, t), float.Lerp(a.Speed, b.Speed, t),
            float.Lerp(a.F0, b.F0, t), float.Lerp(a.F1, b.F1, t));
    }

    internal static float Reaction(float old) => Math.Clamp(old * 0.78f, 0.01f, 0.255f);
    internal static float Width(float distance) => Math.Clamp(2 * MathF.Atan2(12, MathF.Max(1, distance)) * 180 / MathF.PI, 0.5f, 8);
    // Fire cone accounts for both target angular width and the bot's own rank aim-focus offset so bots do not
    // freeze waiting for <2 deg while CCSBot intentionally aims 3.8..6.5 deg off-center at contact start.
    internal static float ConeRadius(float width, float focusDeg = 0f) =>
        Math.Clamp(MathF.Max(2.5f, width * 0.75f + MathF.Max(0f, focusDeg) * 0.55f), 2.5f, 8.5f);

    internal static float Travel(int elo, float degrees, float width, float focusDeg = 0f)
    {
        float cone = ConeRadius(width, focusDeg);
        float arc = degrees - cone;
        if (arc <= 0f) return 0f;
        var p = Profile(elo);
        return MathF.Max(arc / p.Speed, (p.F0 + p.F1 * MathF.Log2(1f + degrees / MathF.Max(width, 1f))) / 1000f);
    }

    // Seconds from the contact to the first shot. The engine reports an enemy after the reaction time, so that part is over already.
    // From there on one thing follows the other: the crosshair travels, then the finger moves. With the crosshair on him there is no way to travel.
    // Coming to a stop happens at the same time as all of this.
    internal static float FirstShot(float stop, float travel, float click, float doubt) => MathF.Max(stop, travel + click + doubt);

    // The crosshair was slower than planned: the finger still waits until it is there. arrived < 0 = not there yet.
    internal static bool HoldTrigger(float now, float arrived, float click) => arrived < 0f || now - arrived < click;

    internal const float LongestAim = 0.26f; // after that he shoots wherever he looks

    internal static bool AwaitCone(float error, float width, float elapsed, bool panic, float focusDeg = 0f) =>
        !panic && elapsed < LongestAim && error > ConeRadius(width, focusDeg);

    // Linear critical damping (2*sqrt(k)) PLUS braking-saturation damping (k*sqrt(48/accel)) so even a 175 deg turn
    // under bounded acceleration stops with <3 deg overshoot and zero orbital spin at 64 Hz without overdamping 20k+.
    public const float NormalZeta = 1.05f;
    public const float AttackZeta = 1.03f;

    public static float SafeDamping(float stiffness, float accel, float zeta = 1.05f)
    {
        float linear = 2f * zeta * MathF.Sqrt(MathF.Max(1f, stiffness));
        float brake = stiffness * MathF.Sqrt(48f / MathF.Max(500f, accel));
        return MathF.Max(linear, brake);
    }

    public static LookSpring ForElo(int normalElo, int attackElo)
    {
        var (an, sn, _, _) = Sample(normalElo);
        var (_, _, aa, sa) = Sample(attackElo);
        sn /= Profile(normalElo).Mass;
        sa /= Profile(attackElo).Mass;
        return EnforceSafe(an, sn, SafeDamping(sn, an, NormalZeta), aa, sa, SafeDamping(sa, aa, AttackZeta));
    }

    // Guarantees safe damping and human-bounded acceleration even after skill scaling or rank interpolation.
    // Stiffness is bounded against acceleration first so the damping clamp never undercuts SafeDamping.
    public static LookSpring EnforceSafe(float accelN, float stiffN, float dampN, float accelA, float stiffA, float dampA)
    {
        accelN = Math.Clamp(accelN, 1200f, 9200f);
        accelA = Math.Clamp(accelA, 1500f, 14000f);
        float maxStiffN = MathF.Min(1100f, 105f / MathF.Sqrt(48f / accelN));
        float maxStiffA = MathF.Min(1600f, 115f / MathF.Sqrt(48f / accelA));
        stiffN = Math.Clamp(stiffN, 60f, maxStiffN);
        stiffA = Math.Clamp(stiffA, 80f, maxStiffA);
        dampN = Math.Clamp(MathF.Max(dampN, SafeDamping(stiffN, accelN, NormalZeta)), 16f, 105f);
        dampA = Math.Clamp(MathF.Max(dampA, SafeDamping(stiffA, accelA, AttackZeta)), 18f, 115f);
        return new LookSpring(accelN, stiffN, dampN, accelA, stiffA, dampA);
    }

    // Offline 64 Hz Euler simulation of CCSBot's look spring: returns max overshoot (deg) and total path traveled (deg).
    public static (float MaxOvershoot, float TotalTurn, float FinalError) SimulateTurn(
        float deltaDeg, float accel, float stiff, float damp, float seconds = 1.5f, int hz = 64)
    {
        float dt = 1f / hz;
        float yaw = 0f, vel = 0f, target = Wrap180(deltaDeg);
        float sign = target >= 0f ? 1f : -1f;
        float maxOver = 0f, total = 0f;
        int steps = Math.Max(1, (int)(seconds * hz));
        for (int i = 0; i < steps; i++)
        {
            float err = Wrap180(target - yaw);
            float a = Math.Clamp(stiff * err - damp * vel, -accel, accel);
            vel += a * dt;
            float step = vel * dt;
            yaw = Wrap180(yaw + step);
            total += MathF.Abs(step);
            float past = sign * Wrap180(yaw - target);
            if (past > maxOver) maxOver = past;
        }
        return (maxOver, total, MathF.Abs(Wrap180(target - yaw)));
    }

    private static float Wrap180(float deg)
    {
        deg %= 360f;
        return deg > 180f ? deg - 360f : deg < -180f ? deg + 360f : deg;
    }

    private static (float AccelN, float StiffN, float AccelA, float StiffA) Sample(int elo)
    {
        var c = Curve;
        if (elo <= c[0].Elo) return (c[0].AccelN, c[0].StiffN, c[0].AccelA, c[0].StiffA);
        for (int i = 1; i < c.Length; i++)
        {
            if (elo > c[i].Elo) continue;
            float f = (elo - c[i - 1].Elo) / (float)(c[i].Elo - c[i - 1].Elo);
            return (Mix(c[i - 1].AccelN, c[i].AccelN, f), Mix(c[i - 1].StiffN, c[i].StiffN, f),
                    Mix(c[i - 1].AccelA, c[i].AccelA, f), Mix(c[i - 1].StiffA, c[i].StiffA, f));
        }
        return (c[^1].AccelN, c[^1].StiffN, c[^1].AccelA, c[^1].StiffA);
    }

    private static float Mix(float a, float b, float f) => a + (b - a) * f;
}
