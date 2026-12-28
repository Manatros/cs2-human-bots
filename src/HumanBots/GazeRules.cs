using System.Numerics;

namespace HumanBots;

// Why he wants to look somewhere else. No game API in this file.
// Jump = the way led him backwards over an edge. Heard = steps or shots close by.
public enum GazeCause { Path, Habit, Fresh, Urgent, Jump, Heard }

// People turn far (more than 60 degrees) about 4 times a minute while standing and 7 times while running, measured on a real 20k match.
// Bots did it 13 to 28 times, because every new idea turned the head at once. This gate decides who may turn now.
// Small corrections are nearly free, and a visible enemy never comes through here: the game turns to him by itself.
// Where he stops, he turns once to the angle he expects somebody from. Then he holds it.
public sealed class GazeGate
{
    // Only the last observed point, never the hidden player's current location.
    public static bool KeepPeek(float age, bool alive, bool clear, bool interrupted) =>
        age is >= 0f and <= 1.15f && alive && clear && !interrupted;

    public const float FreeTurn = 40f;
    // A stuck bot is not choosing a new direction. Keep the view he has instead of letting path, jump or native look-around
    // replace it with a second, then a third, target while his feet stay in place.
    public static float StuckYaw(float current, float desired) =>
        float.IsFinite(current) ? GazeGate.Wrap(current) : GazeGate.Wrap(desired);

    public const float Window = 60f;               // seconds
    public const int HabitTurns = 2, AllTurns = 4; // far turns within the window, the way and a seen enemy do not count

    // Turning around on the spot is what looked wrong: more than 120 degrees 7 to 8 times a minute while standing, people 1.2 to 1.7 times.
    // Nothing but an enemy or fresh news turns him around twice in a row.
    public const float AboutFace = 110f;
    public const float AboutHabit = 25f, AboutPath = 8f, AboutJump = 12f; // seconds after the last time he turned around
    public const float SureOfWay = 1.2f;                                  // so long he already runs there: then he looks there in any case

    public const float HeardPause = 3f;
    private float _lastAbout = -99f, _lastHeard = -99f;
    private float _lastTurn = -99f, _lastBigTurn = -99f, _lastWayTurn = -99f, _lastStop = -99f, _nextHabit, _nextFresh;
    private readonly Queue<float> _far = new();

    // straight = seconds he has been running in about the same direction, only for the way.
    public bool Allows(float turn, GazeCause cause, float now, float straight = 0f) => cause switch
    {
        // The way itself turns, he follows it, but not there and back.
        GazeCause.Path => MathF.Abs(turn) <= FreeTurn || now - _lastWayTurn >= 0.75f && (MathF.Abs(turn) <= AboutFace || now - _lastAbout >= AboutPath || straight >= SureOfWay),
        GazeCause.Jump => MathF.Abs(turn) <= FreeTurn || now - _lastBigTurn >= 4f && now - _lastAbout >= AboutJump,
        GazeCause.Urgent => MathF.Abs(turn) <= FreeTurn || now - _lastBigTurn >= 0.9f,
        // After any look at news he was deaf to steps for 5 to 9 seconds. Somebody right behind him is worth a turn, but not one at every step.
        GazeCause.Heard => MathF.Abs(turn) <= FreeTurn ? now - _lastTurn >= 0.5f
            : now - _lastBigTurn >= 1.0f && now - _lastHeard >= HeardPause && Recent(now) < AllTurns + 2,
        _ when MathF.Abs(turn) <= FreeTurn => now - _lastTurn >= 1.5f,
        GazeCause.Fresh => now >= _nextFresh && Recent(now) < AllTurns,
        _ => now >= _nextHabit && Recent(now) < HabitTurns && (MathF.Abs(turn) <= AboutFace || now - _lastAbout >= AboutHabit)
    };

    private int Recent(float now)
    {
        while (_far.Count > 0 && now - _far.Peek() > Window) _far.Dequeue();
        return _far.Count;
    }

    // He has just stopped somewhere. One look to the angle that matters here is due, however he came.
    public void Stopped(float now)
    {
        if (now - _lastStop < 12f) return;
        _lastStop = now;
        _nextHabit = MathF.Min(_nextHabit, now + 0.3f);
    }

    // The head is still on its way. Stopping it halfway only meant a second turn a moment later.
    public bool Turning(float now) => now - _lastBigTurn < 1.0f;

    // He holds a direction and his view is somewhere else. If it is still coming, it only needs time. Otherwise something turned him away, and he stays there.
    public bool LostView(float off, float offBefore, float now) => off > FreeTurn && !Turning(now) && off > offBefore - 2f;

    // A head in motion needs a moment to stop. Holding the direction of this very moment would swing it back.
    public static float Settle(float yaw, float lastStep) => Wrap(yaw + Math.Clamp(lastStep, -50f, 50f));

    // At the start of a round not everybody looks around at the same moment.
    public void Begin(float now, Random rng) => _nextHabit = now + 2f + 12f * rng.NextSingle();

    public void Turned(float turn, GazeCause cause, float now, Random rng)
    {
        if (cause is not (GazeCause.Path or GazeCause.Jump)) _lastTurn = now;
        if (MathF.Abs(turn) <= FreeTurn) return;
        _lastBigTurn = now;
        if (MathF.Abs(turn) > AboutFace) _lastAbout = now;
        // A turn along the way must not block the look at something he just heard for long.
        if (cause is GazeCause.Path or GazeCause.Jump)
        {
            _lastWayTurn = now;
            _nextFresh = MathF.Max(_nextFresh, now + 1.0f);
            _nextHabit = MathF.Max(_nextHabit, now + 14.0f + 10.0f * rng.NextSingle());
            return;
        }
        if (cause != GazeCause.Urgent) _far.Enqueue(now);
        if (cause == GazeCause.Heard) _lastHeard = now;
        _nextFresh = now + 5.0f + 4.0f * rng.NextSingle();
        _nextHabit = now + 30.0f + 30.0f * rng.NextSingle();
    }

    // Seen a moment ago with his own eyes, or shot at from there: that is worth a turn at once. All other news can wait a little.
    public static GazeCause CauseOf(Expectation e) => e.Urgent ? GazeCause.Urgent : e.Fresh ? GazeCause.Fresh : GazeCause.Habit;

    // The same for a sound: hit = at once, close = soon, far away = like any other news.
    public static GazeCause CauseOf(Bearing sound) => sound.Hit ? GazeCause.Urgent : sound.Near ? GazeCause.Heard : GazeCause.Fresh;

    // The entry he already looks at. The ids change when he walks or when a belief moves to the exit next to it,
    // the direction does not. Without this every change of an id counted as a new idea.
    public static int Current(IReadOnlyList<Expectation> mind, int id, Vector3 eye, Vector3? lookingAt)
    {
        for (int i = 0; i < mind.Count; i++) if (mind[i].Id == id) return i;
        if (lookingAt is not { } at) return -1;
        int best = -1;
        float least = 18f;
        for (int i = 0; i < mind.Count; i++)
        {
            float off = MathF.Abs(Wrap(Yaw(eye, mind[i].Pos) - Yaw(eye, at)));
            if (off < least) (least, best) = (off, i);
        }
        return best;
    }

    // On the run people look where they go. Something beside the way counts only if it is close to it, or urgent and near.
    public static bool WorthLookingOnTheRun(Expectation e, float side, float distance) =>
        side <= 45f && e.Weight >= 0.14f || e.Fresh && side <= 70f && e.Weight >= 0.3f || e.Urgent && distance < 1300f && side <= 130f;

    public static float Yaw(Vector3 from, Vector3 to) => MathF.Atan2(to.Y - from.Y, to.X - from.X) * 180f / MathF.PI;

    public static float Wrap(float deg)
    {
        deg %= 360f;
        return deg > 180f ? deg - 360f : deg < -180f ? deg + 360f : deg;
    }
}

// Where he really goes. The velocity of a bot jumps around: steps to correct his place, dodges, sidesteps around teammates.
// Looking along every one of them turned the head by 180 degrees and back. Only a real way counts: far enough from where he was a moment ago.
public sealed class Trail
{
    public const int Length = 6;          // samples, ten per second
    public const float Start = 105f, Keep = 55f; // units within the trail

    private readonly Vector2[] _at = new Vector2[Length];
    private int _count, _straight;

    public bool Running { get; private set; }
    public bool Steady => _straight >= 5; // half a second in about the same direction
    public float Straight => _straight * 0.1f;
    public Vector2 Direction { get; private set; }

    public void Add(Vector2 pos)
    {
        // A new round or a teleport starts from the beginning.
        if (_count > 0 && Vector2.Distance(_at[0], pos) > 90f) { _count = _straight = 0; Running = false; }
        for (int i = Length - 1; i > 0; i--) _at[i] = _at[i - 1];
        _at[0] = pos;
        if (_count < Length) _count++;
        if (_count < Length) return;
        var way = pos - _at[Length - 1];
        float far = way.Length();
        Running = far > (Running ? Keep : Start);
        if (!Running) { _straight = 0; return; }
        var dir = way / MathF.Max(1f, far);
        _straight = Vector2.Dot(dir, Direction) > 0.8f ? _straight + 1 : 0;
        Direction = dir;
    }
}
