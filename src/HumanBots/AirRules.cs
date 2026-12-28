using System.Numerics;

namespace HumanBots;

// What a player can do with his speed while he is in the air. No game API in this file.
// The plugin BotState pushes every jumping bot along his view axis to 215 units per second, forward or backward, also out of a standing jump.
// A player cannot do that: the game accelerates him in the air only up to 30 units per second in the direction of his keys.
// Best speed on the ground in the running part and in the part before it. At = tick the running part began.
public readonly record struct RunUp(float Now, float Before, int At)
{
    public float Speed => MathF.Max(Now, Before);
}

// Why a jump from (nearly) standing makes sense.
public enum JumpReason { None, Vault, Gap, Climb }
public enum StuckMove { Wait, Step, OtherWay }

// May he jump now? People jump out of a standing position 4 times in 10 minutes of life, bots did it 58 to 100 times: whenever the game's own way
// did not get on, it jumped on the spot, on open ground too. Measured with cache/v14/review/combat/jumps.py on 12 human and 13 bot matches.
public sealed class JumpGate
{
    public const float Slow = 120f;      // below this speed he needs something to jump on or over
    public const float Given = 5f;       // seconds a place is left alone after two failed jumps
    public const float Around = 160f;    // how large such a place is

    private Vector3 _from;
    private float _started = -99f, _block = -99f;
    private bool _flying, _redirect;

    public int Fails { get; private set; }
    public bool Blocked(Vector3 here, float now) => now < _block && MathF.Abs(here.Z - _from.Z) < 40f && Vector3.DistanceSquared(here, _from) < Around * Around;

    public void TakeOff(Vector3 here, float now)
    {
        if (!AirRules.SamePlace(_from, here) || now - _started > 8f) Fails = 0;
        (_from, _started, _flying) = (here, now, true);
    }

    public void Land(Vector3 here, float now)
    {
        if (!_flying) return;
        _flying = false;
        Fails = AirRules.SamePlace(_from, here) ? Fails + 1 : 0;
        if (Fails < 2) return;
        (_block, _redirect) = (now + Given, true);
    }

    public bool Allows(Vector3 here, float speed, JumpReason reason, float now, int elo)
    {
        if (Blocked(here, now) || speed < Slow && reason == JumpReason.None) return false;
        // From one crate to the next there is no pause, after a jump that led nowhere there is.
        return now - _started >= (Fails > 0 ? AirRules.Cooldown(elo) : 0.35f);
    }

    // Stuck for so long that this place needs another way.
    public void GiveUp(Vector3 here, float now) => (_from, _block, _redirect) = (here, now + Given, true);

    // Once per failure: his way needs a change.
    public bool TakeRedirect(float now)
    {
        bool due = _redirect && now < _block;
        _redirect = false;
        return due;
    }
}

public static class AirRules
{
    public static bool JumpStart(bool wasGround, bool ground, float vertical, bool ladder, float impulse) =>
        wasGround && !ground && !ladder && vertical is >= 180 and <= 330 && impulse < KnockSpeed;

    public static float Cooldown(int elo) => elo switch { < 9000 => 2.5f, < 15000 => 2f, < 22000 => 1.5f, _ => 1.2f };

    // Landed where he took off. The view does not matter: a stuck bot that turned a little between two tries jumped on and on.
    public static bool SamePlace(Vector3 from, Vector3 to) =>
        MathF.Abs(from.Z - to.Z) < 18 && Vector3.DistanceSquared(from, to) < 80 * 80;

    // Heights of the rays in front of him: above the step he walks up anyway, the middle, and what a jump with drawn-in legs reaches.
    public const float StepRay = 22f, MiddleRay = 42f, ReachRay = 66f, DuckedBody = 46f;
    public const float Before = 44f, Beyond = 60f; // so close is the thing, and so far must it be free above it

    // Something in front of him that he can get on top of. free = distance to the first solid thing at this height above his feet.
    // Nothing in the way or a whole wall is no reason to jump.
    public static bool Vault(Func<float, float> free)
    {
        if (free(StepRay) >= Before) return false;
        float top = free(MiddleRay) >= Beyond ? MiddleRay : ReachRay;
        return (top == MiddleRay || free(ReachRay) >= Beyond) && free(top + DuckedBody) >= Beyond;
    }

    // What a stuck bot does instead of jumping: a step to the side, another one, then another way.
    public static StuckMove Unstick(float stuck, int steps) =>
        stuck >= 3f ? StuckMove.OtherWay : stuck >= 0.7f && steps == 0 || stuck >= 1.7f && steps == 1 ? StuckMove.Step : StuckMove.Wait;

    public const float Accelerate = 12f, WishCap = 30f, MaxSpeed = 250f, Tick = 1f / 64f;
    public const float TakeOff = 25f;       // one tick of ground acceleration (5.5 * 250 / 64 = 21.5) still counts at the start of a jump
    public const float ForwardCone = 60f;   // the push that carries him over a gap or onto a crate, in the direction he looks
    public const float KnockSpeed = 60f;    // more than this in a single tick is a push, not a way

    // The speed after this tick if only the keys had changed it. Losing speed is always possible: walls, landing, braking.
    public static Vector2 Limit(Vector2 before, Vector2 after, bool wasOnGround)
    {
        if (!float.IsFinite(before.X) || !float.IsFinite(before.Y) || !float.IsFinite(after.X) || !float.IsFinite(after.Y)) return before;
        if (after.LengthSquared() <= before.LengthSquared() + 1f) return after;
        var change = after - before;
        float size = change.Length();
        if (size <= 1e-4f) return after;
        var keys = change / size;
        float room = MathF.Max(0f, MathF.Min(WishCap - Vector2.Dot(before, keys), Accelerate * MaxSpeed * Tick));
        if (wasOnGround) room = MathF.Max(room, TakeOff);
        return size <= room ? after : before + keys * room;
    }

    // Degrees between the way he flies and the way he looks: 0 = forward, 180 = backward.
    public static float OffView(Vector2 velocity, float viewYaw) =>
        MathF.Abs(GazeGate.Wrap(MathF.Atan2(velocity.Y, velocity.X) * 180f / MathF.PI - viewYaw));

    // push = speed the push forward may bring him to. 0 = nothing beyond the keys, infinite = all of it.
    // In between it is the speed of his run-up: he ran into the edge and jumped a moment later. A player jumps before he touches it and keeps that speed.
    public static Vector2 Allowed(Vector2 before, Vector2 after, float viewYaw, bool wasOnGround, float push)
    {
        var keys = Limit(before, after, wasOnGround);
        if (push <= keys.Length() || OffView(after, viewYaw) > ForwardCone || (after - before).Length() >= KnockSpeed) return keys;
        float speed = after.Length();
        return speed <= push ? after : after * (push / speed);
    }

    public const int RunUpTicks = 23; // two parts of 0.36 s, so the best of the last 0.4 to 0.7 s

    // The best speed on the ground a moment ago.
    public static RunUp Ran(RunUp known, float speed, bool ground, int tick)
    {
        int gone = tick - known.At;
        if (gone >= 2 * RunUpTicks) known = new RunUp(0f, 0f, tick);
        else if (gone >= RunUpTicks) known = new RunUp(0f, known.Now, known.At + RunUpTicks);
        return ground ? known with { Now = MathF.Max(known.Now, speed) } : known;
    }
}
