using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

// Wide angles around corners. The rules are in CornerRules.cs.
// He uses the walls he sees himself, enemies he knows about in a fair way, and angles bots met somebody at before. Never where somebody really is.
internal sealed class CornerState
{
    public CornerEdge? Edge;
    public (int, int) Key;
    public bool Cares;               // decided once per corner
    public float Since, LastAt = -99f, Alert, Dice;
    public float Roll, AskAt;        // one roll per corner. News about it can change his mind, a second roll cannot
    public bool Door;
    public Vector2? Way;             // the direction he takes instead of the short one
    public float WayUntil;
    public float QuietUntil;         // it did not work here: leave him alone for a moment
    public Vector2 From;
}

public sealed partial class HumanBotsPlugin
{
    private const float CornerForget = 1.2f, CornerLongest = 3.0f;

    private BrainMode _cornerMode = BrainMode.On;
    private readonly Dictionary<int, CornerState> _corners = new();
    private readonly int[] _cornerWhy = new int[6]; // looks for a corner: all, not running, none there, does not care, door or pause, wide enough
    private int _cornersSeen, _cornersWide, _cornerLooks, _cornerTicks, _cornerBlocked;

    private bool CornersOn(BotIdentity id) => _cornerMode switch
    {
        BrainMode.On => true,
        BrainMode.StartT => id.OriginCt == false,
        BrainMode.StartCt => id.OriginCt == true,
        _ => false
    };

    // Ten times a second while he runs and nothing else is going on.
    private void ThinkCorner(BotRoundState st, BotIdentity id, BrainState b, CCSPlayerPawn pawn, Vector3 pos, Vector3 eye, float now)
    {
        if (!CornersOn(id)) return;
        if (!_corners.TryGetValue(st.Slot, out var c)) _corners[st.Slot] = c = new CornerState();
        c.Way = null;
        _cornerWhy[0]++;
        var v = new Vector2(pawn.AbsVelocity.X, pawn.AbsVelocity.Y);
        if (!b.Running || v.Length() < 90f || NoTrace || !MayWalkWide(st, pawn))
        {
            c.Edge = null;
            _cornerWhy[1]++;
            return;
        }
        var own = new Vector2(pos.X, pos.Y);
        var way = Vector2.Normalize(v);
        // Release an older corner immediately once passed or occluded by a closer wall so the bot switches to the next visible corner.
        if (c.Edge is { } prevEdge)
        {
            float prevYaw = MathF.Atan2(prevEdge.At.Y - own.Y, prevEdge.At.X - own.X) * 180f / MathF.PI;
            float prevFree = FreeTo(eye, prevYaw, CornerRules.Reach, eye.Z);
            if (CornerRules.IsStaleOrPassed(own, way, prevEdge, prevFree))
            {
                c.Edge = null;
                c.Cares = false;
                c.LastAt = -99f;
            }
        }
        long fails = _traceFails;
        long startedCorner = System.Diagnostics.Stopwatch.GetTimestamp();
        var edge = CornerRules.Find(own, way, yaw => FreeTo(eye, yaw, CornerRules.Reach, eye.Z), out bool both);
        _cornerTime.Add(startedCorner);
        if (_traceFails > fails) return;
        c.Edge = edge;
        c.Door = both;
        if (edge is not { } e) { _cornerWhy[2]++; return; }

        float skill = (st.Skills[Skill.GameSense] + st.Skills[Skill.Positioning]) / 2f;
        bool same = now - c.LastAt < CornerForget && Math.Abs(e.Key.Item1 - c.Key.Item1) <= 1 && Math.Abs(e.Key.Item2 - c.Key.Item2) <= 1;
        c.LastAt = now;
        c.Key = e.Key;
        if (!same)
        {
            _cornersSeen++;
            c.Since = now;
            c.From = default;
            c.Cares = false;
            c.Roll = _rng.NextSingle();
            c.Dice = _rng.NextSingle();
            c.AskAt = 0f;
        }
        if (!c.Cares && now >= c.AskAt)
        {
            c.AskAt = now + 0.3f;
            c.Alert = MathF.Max(CornerAlert(st, id, own, pos, e, now), CornerRules.Habit(skill, now - _roundLiveAt));
            c.Cares = c.Roll < CornerRules.Chance(skill, c.Alert);
            if (c.Cares) _cornerLooks++;
        }
        if (!c.Cares) { _cornerWhy[3]++; return; }
        if (both || now < c.QuietUntil) { _cornerWhy[4]++; return; }
        if (InAHurry(st, pos, c.Alert)) { _cornerWhy[4]++; return; }
        if (now - c.Since > CornerLongest) { c.QuietUntil = now + 2f; return; }

        // Free way on the side away from the wall, for his whole body.
        float yawNow = MathF.Atan2(way.Y, way.X) * 180f / MathF.PI;
        float room = FreeBody(pos, yawNow - e.Side * 90f, 160f, pawn);
        if (CornerRules.Around(own, way, e, CornerRules.Width(e.Beside, room, skill, c.Alert)) is not { } wide) { _cornerWhy[5]++; return; }
        float wideYaw = MathF.Atan2(wide.Y, wide.X) * 180f / MathF.PI;
        // His feet turn from the old direction to the new one within a few ticks, so everything in between has to be safe as well.
        var half = CornerRules.Turn(way, GazeGate.Wrap(wideYaw - yawNow) / 2f);
        float halfYaw = MathF.Atan2(half.Y, half.X) * 180f / MathF.PI;
        if (FreeBody(pos, wideYaw, 90f, pawn) < 88f || FreeBody(pos, halfYaw, 60f, pawn) < 58f || !Ground(pos, way, wide) || !Ground(pos, half, wide) || !Ground(pos, wide, wide)) { _cornerBlocked++; return; }
        bool Ground(Vector3 at, Vector2 to, Vector2 aim)
        {
            var side = new Vector2(-aim.Y, aim.X) * (-e.Side * 14f); // the foot on the outside
            for (float far = 18f; far <= 54f; far += 18f)
                if (!FloorAhead(at + new Vector3(side.X, side.Y, 0f), to, far, pawn)) return false;
            return true;
        }
        if (c.From == default) { c.From = own; _cornersWide++; }
        c.Way = wide;
        c.WayUntil = now + 0.16f;
    }

    // Nobody else moves him at the moment. Asked again before every tick that changes his way: a brake or a side step can have started in between.
    private bool MayWalkWide(BotRoundState st, CCSPlayerPawn pawn) =>
        st.Hold == HoldKind.None && st.BrakeHandle == 0 && st.StrafeHandle == 0 && !pawn.IsDefusing && pawn.GroundEntity is { IsValid: true }
        && pawn.ActualMoveType != MoveType_t.MOVETYPE_LADDER && !(_nav.TryGetValue(st.Slot, out var nav) && nav.Mode == NavMode.Throw);

    // Time counts more than the angle: a CT on his way to the bomb, a rush, the last steps to the place he wants to reach. He still looks at the edge.
    private bool InAHurry(BotRoundState st, Vector3 pos, float alert)
    {
        if (_bombPlanted && st.IsCt) return true;
        if (!_nav.TryGetValue(st.Slot, out var nav) || !nav.Issued) return false;
        return nav.Mode == NavMode.Go && alert < 0.6f || new Vector2(nav.Goal.X - pos.X, nav.Goal.Y - pos.Y).Length() < 200f;
    }

    // How much he expects somebody behind this edge, 0..1.
    private float CornerAlert(BotRoundState st, BotIdentity id, Vector2 own, Vector3 pos, CornerEdge e, float now)
    {
        float alert = 0f;
        foreach (var k in _know.KnownTo(st.Slot, st.IsCt, now))
        {
            if (MathF.Abs(k.Belief.Pos.Z - pos.Z) > 200f || !CornerRules.Behind(own, e, new Vector2(k.Belief.Pos.X, k.Belief.Pos.Y))) continue;
            alert = MathF.Max(alert, MathF.Max(0.45f, 1f - (now - k.Belief.At) / 20f));
        }
        if (alert >= 0.9f) return alert;
        float sense = st.Skills[Skill.GameSense];
        // From the corner itself one sees where bots met enemies there before.
        foreach (var a in Angles.From(new Vector3(e.At.X, e.At.Y, pos.Z), st.IsCt))
            if (Anticipation.KnowsAngle(a.Id, id.Seed, a.Share, sense) && CornerRules.Behind(own, e, new Vector2(a.Pos.X, a.Pos.Y)))
                alert = MathF.Max(alert, Math.Clamp(0.35f + a.Share * 1.5f + 0.4f * id.Reads.Expects(a.Pos), 0f, 0.85f));
        return alert;
    }

    // A box as wide as a player at the height of his hips: crates, railings and player clips count.
    private float FreeBody(Vector3 pos, float yaw, float far, CCSPlayerPawn pawn)
    {
        float a = yaw * MathF.PI / 180f;
        try
        {
            var hit = Trace.TraceHullShape(new Vector(pos.X, pos.Y, pos.Z + 40f), new Vector(pos.X + MathF.Cos(a) * far, pos.Y + MathF.Sin(a) * far, pos.Z + 40f),
                new Vector(-14f, -14f, -20f), new Vector(14f, 14f, 20f), pawn, new TraceOptions { InteractsWith = Masks.PlayerSolid });
            _traceErrors = 0;
            return hit.Fraction * far;
        }
        catch (Exception ex) { TraceFailed(ex); return 0f; }
    }

    // No edge to fall from, and no step up.
    private bool FloorAhead(Vector3 pos, Vector2 way, float far, CCSPlayerPawn pawn)
    {
        try
        {
            float x = pos.X + way.X * far, y = pos.Y + way.Y * far;
            var hit = Trace.TraceEndShape(new Vector(x, y, pos.Z + 30f), new Vector(x, y, pos.Z - 40f), pawn, new TraceOptions { InteractsWith = Masks.PlayerSolid });
            _traceErrors = 0;
            return hit.Fraction is > 0.12f and < 0.80f;
        }
        catch (Exception ex) { TraceFailed(ex); return false; }
    }

    // Every tick. He keeps his speed and presses another key: the game walks him along the short way again and again.
    private void WalkCorner(BotRoundState st, CCSPlayerPawn pawn, CCSBot brain, float now)
    {
        if (!_corners.TryGetValue(st.Slot, out var c) || c.Way is not { } way) return;
        if (now > c.WayUntil || brain.IsEnemyVisible || !MayWalkWide(st, pawn)) { c.Way = null; return; }
        var v = new Vector2(pawn.AbsVelocity.X, pawn.AbsVelocity.Y);
        float speed = v.Length();
        if (speed < 60f || !float.IsFinite(speed)) return;
        float off = GazeGate.Wrap((MathF.Atan2(way.Y, way.X) - MathF.Atan2(v.Y, v.X)) * 180f / MathF.PI);
        // The game wants to go somewhere else by now: his way has turned.
        if (MathF.Abs(off) > 60f) { c.Way = null; return; }
        var next = CornerRules.Turn(v, Math.Clamp(off, -6f, 6f)); // not more in one tick than a player changes on the ground
        pawn.AbsVelocity.X = next.X;
        pawn.AbsVelocity.Y = next.Y;
        _cornerTicks++;
    }

    // Degrees he looks at while he comes to a corner he cares about. null = he looks along his way.
    private float? CornerLook(BotRoundState st, Vector3 pos, Vector3 eye, Vector2 way, float now)
    {
        if (!_corners.TryGetValue(st.Slot, out var c) || !c.Cares || c.Edge is not { } e || now - c.LastAt > 0.15f || c.Door && c.Alert < 0.5f) return null; // in a door he looks at one side only if he has a reason
        var own = new Vector2(pos.X, pos.Y);
        float edgeYaw = MathF.Atan2(e.At.Y - own.Y, e.At.X - own.X) * 180f / MathF.PI;
        if (CornerRules.IsStaleOrPassed(own, way, e, FreeTo(eye, edgeYaw, CornerRules.Reach, eye.Z)))
        {
            c.Edge = null;
            c.Cares = false;
            return null;
        }
        return CornerRules.LookYaw(own, e, st.Skills[Skill.Crosshair], c.Dice);
    }

    [ConsoleCommand("humanbots_corners", "Wide angles around corners: humanbots_corners on|off|start_t|start_ct (one team only, for comparisons)")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdCorners(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        if (cmd.ArgCount >= 2)
        {
            BrainMode? mode = cmd.GetArg(1).Trim().ToLowerInvariant() switch
            {
                "on" or "1" => BrainMode.On,
                "off" or "0" => BrainMode.Off,
                "start_t" => BrainMode.StartT,
                "start_ct" => BrainMode.StartCt,
                _ => null
            };
            if (mode is not { } m) { Answer(cmd, "Usage: humanbots_corners on|off|start_t|start_ct"); return; }
            _cornerMode = m;
            _corners.Clear();
        }
        Answer(cmd, $"[HumanBots] corners={_cornerMode.ToString().ToLowerInvariant()} seen={_cornersSeen} cares={_cornerLooks} wide={_cornersWide} blocked={_cornerBlocked}");
    }
}
