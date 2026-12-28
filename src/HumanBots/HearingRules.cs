using System.Numerics;

namespace HumanBots;

// What a bot learns from a sound depends on its rank. No game API in this file, so the rules can be tested offline.
public enum HearingTier { Low, Mid, High, Pro }

public enum HeardAs { Nothing, Alert, Located }
public enum SoundCall { None, Shots, Steps }

// What made the noise that the game's own bot AI has in mind.
public enum NoiseKind { Step, SilentStep, Gunfire, Objective }

// Keep = the bot may know exactly, Clear = it must not react, Blur = it gets the position its rank can hear.
public enum NoiseVerdict { Keep, Clear, Blur }

// Ranges and error in game units. Error = largest horizontal distance between the real and the believed position.
public readonly record struct HearingProfile(float StepRange, float GunRange, float Error, bool Locates)
{
    public float ReachOf(bool gunfire, bool silenced) => gunfire ? GunRange * (silenced ? HearingRules.SilencedFactor : 1f) : StepRange;
}

// No location or target identity, and only a coarse "close by" instead of a range. Bearings never enter shared enemy memory.
// Ready = when he can act on it, Until = how long he still turns to it if something kept him from it. Hit = it hurt him, and the screen shows from where.
public readonly record struct Bearing(float Yaw, float Cone, float Ready, float Until, bool Shot, bool Hit = false, bool Near = false);

// What he found where the sound came from: a place he can see from where he stood. Not where somebody is.
public readonly record struct HeardPlace(Vector3 Point, float At, float Memory, float Weight, bool Hit)
{
    // How much it still counts. 0 = forgotten.
    public float WeightAt(float now) => now < At ? 0f : Weight * MathF.Max(0f, 1f - (now - At) / Memory);
}

public static class HearingRules
{
    public static Bearing? Direction(HearingTier tier, Vector3 listener, Vector3 source, float now,
        bool shot, bool silenced, bool hit, float roll)
    {
        if (tier == HearingTier.Low || tier == HearingTier.Mid && (!shot || silenced && !hit)) return null;
        float cone = tier switch { HearingTier.Mid => hit ? 35 : 55, HearingTier.High => hit ? 20 : 35, _ => hit ? 14 : 22 };
        float yaw = MathF.Atan2(source.Y - listener.Y, source.X - listener.X) * 180 / MathF.PI;
        float wait = tier switch { HearingTier.Mid => 0.25f, HearingTier.High => 0.20f, _ => 0.15f };
        // Long enough for the end of the turn or of the burst that kept him from it.
        float life = tier switch { HearingTier.Mid => 1.2f, HearingTier.High => 1.8f, _ => 2.4f };
        bool near = Vector3.Distance(listener, source) < (shot ? NearShot : NearStep);
        return new Bearing(yaw + (2 * roll - 1) * cone, cone, now + wait, now + life, shot, hit, near);
    }

    public const float NearShot = 1000f, NearStep = 650f; // "that was close": estimates

    // A sound replaces the one he has in mind only if it matters as much. A hit counts more than a shot, a shot more than a step.
    public static bool Replaces(Bearing? known, float knownAt, bool shot, bool hit, float now)
    {
        if (known is not { } old || now > old.Until) return now - knownAt >= 0.35f || hit;
        int rank = hit ? 2 : shot ? 1 : 0, had = old.Hit ? 2 : old.Shot ? 1 : 0;
        return rank > had || rank == had && now - knownAt >= 0.35f;
    }

    // He could not turn to it yet: blocked view, a turn that is still running, a teammate in the way. He tries again until he turned or it is over.
    public static bool Keep(Bearing sound, bool looked, float now) => !looked && now <= sound.Until;

    // From where he was shot at stays in his mind longer than a step. Low ranks have no bearing, so they remember nothing.
    public static HeardPlace Remember(HearingTier tier, Bearing sound, Vector3 point, float now) => new(point, now,
        (tier switch { HearingTier.Low => 0.1f, HearingTier.Mid => 2f, HearingTier.High => 4f, _ => 6f }) * (sound.Hit ? 1.5f : 1f),
        sound.Hit ? 0.9f : sound.Near ? 0.75f : 0.5f, sound.Hit);

    public static bool InCone(Bearing bearing, float yaw) =>
        MathF.Abs(MathF.IEEERemainder(yaw - bearing.Yaw, 360)) <= bearing.Cone;

    // Defaults of the humanbots_hear_* cvars. The error of the low tier is only used after a hit: it never locates sounds.
    public const int LowStep = 0, LowGun = 900, LowError = 600;
    public const int MidStep = 0, MidGun = 1400, MidError = 400;
    public const int HighStep = 600, HighGun = 2200, HighError = 250;
    public const int ProStep = 1000, ProGun = 2200, ProError = 120;

    public const float SilencedFactor = 900f / 2200f;
    public const float OtherFloor = 160f; // above this height difference a sound carries half as far
    public const float QuietSpeed = 135f; // slower steps make no sound, with every weapon

    // Not RankTier: hearing splits the ranks differently. c_gn2 and p10k share one Elo, so the id decides there.
    public static HearingTier TierOf(string rankId, int elo) => rankId.Equals("c_gn2", StringComparison.OrdinalIgnoreCase) ? HearingTier.Low : elo switch
    {
        < 9000 => HearingTier.Low,
        < 15000 => HearingTier.Mid,
        < 22000 => HearingTier.High,
        _ => HearingTier.Pro
    };

    public static HeardAs Judge(in HearingProfile ear, Vector3 listener, Vector3 source, bool gunfire, bool silenced = false, float loudness = float.MaxValue)
    {
        float reach = MathF.Min(ear.ReachOf(gunfire, silenced), loudness);
        if (MathF.Abs(source.Z - listener.Z) > OtherFloor) reach *= 0.5f;
        if (reach <= 0f || Vector3.Distance(listener, source) > reach) return HeardAs.Nothing;
        return ear.Locates ? HeardAs.Located : HeardAs.Alert;
    }

    // The game's bot AI hears everything within normal range, at every rank. This decides what is left of one noise.
    // Whoever sees the source needs no guess. A hit gives every rank a rough direction.
    // Objective = planting and defusing: loud, and everybody knows where the bomb belongs.
    public static NoiseVerdict JudgeNative(in HearingProfile ear, NoiseKind kind, bool seen, bool hitBy, Vector3 listener, Vector3 source, bool silenced, float loudness, out HeardAs heard)
    {
        heard = HeardAs.Located;
        if (seen || kind == NoiseKind.Objective) return NoiseVerdict.Keep;
        if (hitBy && ear.Locates) return NoiseVerdict.Blur;
        heard = kind == NoiseKind.SilentStep ? HeardAs.Nothing : Judge(ear, listener, source, kind == NoiseKind.Gunfire, silenced, loudness);
        return heard == HeardAs.Located ? NoiseVerdict.Blur : NoiseVerdict.Clear;
    }

    // Which sound of an enemy a bot can call out: only one it locates by rank and that is still fresh. Shots before steps.
    public static SoundCall HeardSound(in HearingProfile ear, Vector3 listener, Vector3 source,
        float gunAge, bool silenced, float stepAge, bool silentStep, float loudness)
    {
        const float Fresh = 0.8f;
        if (gunAge is >= 0f and <= Fresh && Judge(ear, listener, source, true, silenced) == HeardAs.Located) return SoundCall.Shots;
        if (!silentStep && stepAge is >= 0f and <= Fresh && Judge(ear, listener, source, false, false, loudness) == HeardAs.Located) return SoundCall.Steps;
        return SoundCall.None;
    }

    // Shift-walking and crouching are silent, even if the game still fires the event.
    public static bool IsSilentStep(bool walking, float speed, bool onLadder) => walking || (!onLadder && speed < QuietSpeed);

    // Hit by somebody he neither saw nor heard: the damage on the screen shows the direction, not how far away the shooter is.
    public static Vector3 FromHit(Vector3 victim, Vector3 shooter, Random rng)
    {
        float a = MathF.Atan2(shooter.Y - victim.Y, shooter.X - victim.X) + (rng.NextSingle() * 2f - 1f) * HitError * MathF.PI / 180f;
        float far = 500f + rng.NextSingle() * 900f;
        return new Vector3(victim.X + MathF.Cos(a) * far, victim.Y + MathF.Sin(a) * far, victim.Z);
    }

    public const float HitError = 15f; // degrees to each side. Estimate.

    public static Vector3 Blur(Vector3 real, float error, Random rng)
    {
        float angle = rng.NextSingle() * MathF.Tau, off = MathF.Sqrt(rng.NextSingle()) * error;
        return new Vector3(real.X + MathF.Cos(angle) * off, real.Y + MathF.Sin(angle) * off, real.Z);
    }
}
