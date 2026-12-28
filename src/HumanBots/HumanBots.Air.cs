using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using Vector3 = System.Numerics.Vector3;
using Vector2 = System.Numerics.Vector2;

namespace HumanBots;

// Bots shot backwards out of a standing jump at 215 units per second. No player can do that: BotState writes this speed into the pawn on every tick in the air.
// This takes back what no key could have done. The rules are in AirRules.cs.
public sealed partial class HumanBotsPlugin
{
    private enum AirMode { Off, Forward, RunUp, Human }

    private readonly record struct AirState(int Tick, Vector2 Velocity, bool Ground, bool Turned, RunUp Run);

    // Jumps of one bot. Outside of AirState, because a ladder or a missed tick must not make him forget that a jump led nowhere.
    private sealed class JumpWatch
    {
        public readonly JumpGate Gate = new();
        public JumpReason Reason;
        public float AskAt, StuckSince = -1f;
        public int Steps, HeldTick = -99;
        public bool Held;       // a jump is being kept from him right now
        public bool TakeRedirect(float now) => Gate.TakeRedirect(now);
    }
    private readonly Dictionary<int, JumpWatch> _jumps = new();
    private int _jumpsMade, _jumpsStanding, _jumpsNowhere, _unstuckSteps, _unstuckWays;

    private AirMode _airMode = AirMode.Human;
    private readonly Dictionary<int, AirState> _air = new();
    private int _airBack, _airOther, _airKnocks, _airTurns, _airKept;

    // BotState pushes in its own tick. It loads before this plugin (alphabetical order), so the push is gone before the game moves the bot.
    // In the other order one push of a tick remains, and it cannot add up any more.
    private void OnAirTick()
    {
        if (_airMode == AirMode.Off || !IsEnabled || _round.Count == 0) return;
        int tick = Server.TickCount;
        foreach (var (slot, st) in _round)
        {
            if (this.IsObjectiveBusy(slot)) { _air.Remove(slot); continue; }
            var bot = Utilities.GetPlayerFromSlot(slot);
            if (bot is not { IsValid: true, IsBot: true, PawnIsAlive: true } || bot.HasBeenControlledByPlayerThisRound
                || bot.PlayerPawn.Value is not { IsValid: true, Bot: { } brain } pawn || pawn.ActualMoveType == MoveType_t.MOVETYPE_LADDER)
            {
                _air.Remove(slot);
                continue;
            }
            bool ground = pawn.GroundEntity is { IsValid: true };
            var v = new Vector2(pawn.AbsVelocity.X, pawn.AbsVelocity.Y);
            if (!float.IsFinite(v.X) || !float.IsFinite(v.Y))
            {
                _air.Remove(slot);
                continue;
            }
            bool known = _air.TryGetValue(slot, out var last) && tick - last.Tick == 1;
            WatchJump(slot, st, pawn, brain, known, last, ground, v, tick);
            bool turned = known && last.Turned && !ground;
            var run = AirRules.Ran(known ? last.Run : new RunUp(0f, 0f, tick), v.Length(), ground, tick);
            // In the air the run-up of the start counts, also if the flight takes longer.
            if (known && !ground && !last.Ground) run = last.Run;
            if (known && !ground)
            {
                float yaw = pawn.EyeAngles.Y;
                var allowed = AirRules.Allowed(last.Velocity, v, yaw, last.Ground, _airMode switch { AirMode.Forward => float.PositiveInfinity, AirMode.RunUp => run.Speed, _ => 0f });
                if (allowed != v)
                {
                    pawn.AbsVelocity.X = allowed.X;
                    pawn.AbsVelocity.Y = allowed.Y;
                    if ((v - last.Velocity).Length() >= AirRules.KnockSpeed)
                    {
                        // The kick that should free a stuck bot. He takes a step into the same direction with his own keys.
                        _airKnocks++;
                        StartStep(st, pawn, v, 0.55f, Server.CurrentTime);
                    }
                    else if (!turned)
                    {
                        if (AirRules.OffView(v, yaw) > 120f) _airBack++; else _airOther++;
                        turned = true;
                        FaceJump(slot, st, pawn, brain, v);
                    }
                    v = allowed;
                }
            }
            _air[slot] = new AirState(tick, v, ground, turned, run);
        }
    }

    // The game jumps whenever its way does not get on. He may only do it where a player would: with a run-up, onto something, or over a gap.
    private void WatchJump(int slot, BotRoundState st, CCSPlayerPawn pawn, CCSBot brain, bool known, in AirState last, bool ground, Vector2 v, int tick)
    {
        if (pawn.AbsOrigin is not { } o) return;
        var here = new Vector3(o.X, o.Y, o.Z);
        float now = Server.CurrentTime, speed = v.Length();
        if (!_jumps.TryGetValue(slot, out var jump)) _jumps[slot] = jump = new();
        if (known && ground != last.Ground)
        {
            if (AirRules.JumpStart(last.Ground, ground, pawn.AbsVelocity.Z, false, (v - last.Velocity).Length()))
            {
                jump.Gate.TakeOff(here, now);
                _jumpsMade++;
                if (last.Velocity.Length() < JumpGate.Slow) _jumpsStanding++;
                if (_brainLog)
                {
                    var edge = _predictionNav?.Takeoff(here, pawn.EyeAngles.Y);
                    Log($"jump: slot={slot} tick={tick} edge={edge?.From}->{edge?.To} reason={jump.Reason} speed={last.Velocity.Length():0} stuck={brain.IsStuck} fails={jump.Gate.Fails} at={SetupRules.Describe(here)}");
                }
            }
            else if (ground)
            {
                int fails = jump.Gate.Fails;
                jump.Gate.Land(here, now);
                if (jump.Gate.Fails > fails) _jumpsNowhere++;
                jump.AskAt = 0f;
            }
        }
        // A grenade out of a jump belongs to its lineup.
        if (_nav.TryGetValue(slot, out var nav) && nav is { Mode: NavMode.Throw, Holding: true } || IsReplaying(slot)) { jump.Held = false; return; }

        if (ground && speed < JumpGate.Slow && now >= jump.AskAt)
        {
            jump.AskAt = now + 0.15f;
            jump.Reason = jump.Gate.Blocked(here, now) ? JumpReason.None : ReasonToJump(pawn, brain, here, now);
        }
        // In the air the key does nothing, but without this the next jump started in the very tick he landed in.
        jump.Held = !ground || !jump.Gate.Allows(here, speed, jump.Reason, now, st.Rank.Elo);
        if (jump.Held && tick - jump.HeldTick >= 3 && _arbiter.TryAcquire(slot, BotResource.Jump, ArbPriority.Tactics, OwnJump, 0.14f, now))
        {
            jump.HeldTick = tick;
            try { _api?.SuppressUsercmd(slot, (ulong)PlayerButtons.Jump, RealMs(0.1f)); }
            catch (Exception ex) { WarnApi("SuppressUsercmd/Jump", slot, ex); }
        }
        else if (!jump.Held)
        {
            _arbiter.Release(slot, BotResource.Jump, OwnJump);
        }
        if (ground) Unstick(slot, st, pawn, brain, jump, here, speed, now);
    }

    private bool IsReplaying(int slot)
    {
        try { return _api?.IsReplaying(slot) == true; }
        catch (Exception ex) { WarnApi("IsReplaying", slot, ex); return false; }
    }

    // Asked at most seven times a second and only while he is slow. Directions: his keys, his view and the place he wants to reach.
    private JumpReason ReasonToJump(CCSPlayerPawn pawn, CCSBot brain, Vector3 here, float now)
    {
        if (NoTrace) return JumpReason.Vault; // not measured: the failed tries still count
        Span<float> ways = stackalloc float[3];
        int n = 0;
        float view = pawn.EyeAngles.Y;
        if (pawn.MovementServices is { } move && (MathF.Abs(move.ForwardMove) > 0.05f || MathF.Abs(move.LeftMove) > 0.05f))
            ways[n++] = view + MathF.Atan2(move.LeftMove, move.ForwardMove) * 180f / MathF.PI;
        ways[n++] = view;
        var goal = brain.GoalPosition;
        if (MathF.Abs(goal.X - here.X) + MathF.Abs(goal.Y - here.Y) > 40f && (goal.X != 0f || goal.Y != 0f)) ways[n++] = GazeGate.Yaw(here, new Vector3(goal.X, goal.Y, goal.Z));
        for (int i = 0; i < n; i++)
        {
            bool twice = false;
            for (int k = 0; k < i; k++) twice |= MathF.Abs(GazeGate.Wrap(ways[i] - ways[k])) < 20f;
            if (twice) continue;
            float yaw = ways[i];
            if (AirRules.Vault(height => FreeSolid(here, yaw, height, AirRules.Beyond, pawn))) return JumpReason.Vault;
            float a = yaw * MathF.PI / 180f;
            if (FreeSolid(here, yaw, 30f, 40f, pawn) >= 40f && NoFloor(here, new Vector2(MathF.Cos(a), MathF.Sin(a)), 40f, pawn)) return JumpReason.Gap;
        }
        return _predictionNav?.Climbs(here) == true ? JumpReason.Climb : JumpReason.None;
    }

    // Distance to the first thing a player cannot walk through, at one height above his feet.
    private float FreeSolid(Vector3 feet, float yaw, float height, float far, CCSPlayerPawn pawn)
    {
        float a = yaw * MathF.PI / 180f;
        try
        {
            var hit = Trace.TraceEndShape(new Vector(feet.X, feet.Y, feet.Z + height), new Vector(feet.X + MathF.Cos(a) * far, feet.Y + MathF.Sin(a) * far, feet.Z + height),
                pawn, new TraceOptions { InteractsWith = Masks.PlayerSolid });
            _traceErrors = 0;
            return hit.Fraction * far;
        }
        catch (Exception ex) { TraceFailed(ex); return 0f; }
    }

    private bool NoFloor(Vector3 feet, Vector2 way, float far, CCSPlayerPawn pawn)
    {
        float x = feet.X + way.X * far, y = feet.Y + way.Y * far;
        try
        {
            var hit = Trace.TraceEndShape(new Vector(x, y, feet.Z + 30f), new Vector(x, y, feet.Z - 40f), pawn, new TraceOptions { InteractsWith = Masks.PlayerSolid });
            _traceErrors = 0;
            return hit.Fraction >= 1f;
        }
        catch (Exception ex) { TraceFailed(ex); return false; }
    }

    // Without the jumps on the spot he frees himself like a player: a step to the open side, then another way.
    private void Unstick(int slot, BotRoundState st, CCSPlayerPawn pawn, CCSBot brain, JumpWatch jump, Vector3 here, float speed, float now)
    {
        if (!brain.IsStuck || speed > 60f || brain.IsEnemyVisible || pawn.IsDefusing || st.Hold != HoldKind.None || st.StrafeHandle != 0)
        {
            if (speed > 60f || !brain.IsStuck) (jump.StuckSince, jump.Steps) = (-1f, 0);
            return;
        }
        if (jump.StuckSince < 0f) jump.StuckSince = now;
        switch (AirRules.Unstick(now - jump.StuckSince, jump.Steps))
        {
            case StuckMove.Step when st.BrakeHandle == 0:
                jump.Steps++;
                float best = 30f, view = pawn.EyeAngles.Y;
                float? way = null;
                foreach (float off in jump.Steps == 1 ? SideWays : BackWays)
                    if (FreeBody(here, view + off, 80f, pawn) is var room && room > best) (best, way) = (room, view + off);
                if (way is not { } yaw) break;
                float a = yaw * MathF.PI / 180f;
                StartStep(st, pawn, new(MathF.Cos(a), MathF.Sin(a)), 0.4f, now);
                _unstuckSteps++;
                break;
            case StuckMove.OtherWay:
                (jump.StuckSince, jump.Steps) = (-1f, 0);
                jump.Gate.GiveUp(here, now);
                _unstuckWays++;
                break;
        }
    }

    private static readonly float[] SideWays = [90f, -90f, 60f, -60f], BackWays = [180f, 135f, -135f, 90f, -90f];

    // His way led him backwards over an edge. A player looks where he jumps, so the next try goes forward.
    // Once: a bot that is stuck jumps every few seconds, and turning around on every try made half of all his turns while standing.
    private void FaceJump(int slot, BotRoundState st, CCSPlayerPawn pawn, CCSBot brain, Vector2 way)
    {
        if (!BrainOn(st) || !_brains.TryGetValue(slot, out var b) || brain.IsEnemyVisible || brain.IsStuck || st.ViewToken != 0 || pawn.AbsOrigin is not { } o) return;
        if (!float.IsFinite(way.X) || !float.IsFinite(way.Y) || way.LengthSquared() < 1e-4f) return;
        float now = Server.CurrentTime;
        if (now - st.LastHurtAt < 0.9f || now - st.LastShotAt < 0.6f) return; // in a fight the view belongs to the fight
        var pos = new System.Numerics.Vector3(o.X, o.Y, o.Z);
        var dir = Vector2.Normalize(way);
        var ahead = new System.Numerics.Vector3(pos.X + dir.X * 420f, pos.Y + dir.Y * 420f, pos.Z);
        float turn = GazeGate.Wrap(YawTo(pos, ahead) - pawn.EyeAngles.Y);
        if (!b.Gate.Allows(turn, GazeCause.Jump, now)) { _airKept++; return; }
        _airTurns++;
        b.GazeAt = b.GazeTarget = ahead;
        b.Gate.Turned(turn, GazeCause.Jump, now, _rng);
        (b.GazeId, b.HasSteadyGaze, b.LookReason) = (-1, true, "jump");
        if (Look(st, b, brain, EyeOf(pawn, pos), b.GazeAt, LookMedium, now)) b.GazeUntil = now + 1.8f;
    }

    [ConsoleCommand("humanbots_airmove", "Speed in the air: humanbots_airmove runup|forward|human|off (runup = the push in the direction he looks, up to the speed of his run-up, forward = all of this push, human = nothing a player could not do, off = as BotState does it)")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdAirMove(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        if (cmd.ArgCount >= 2)
        {
            if (!Enum.TryParse<AirMode>(cmd.GetArg(1).Trim(), ignoreCase: true, out var mode) || !Enum.IsDefined(mode)) { Answer(cmd, "Usage: humanbots_airmove runup|forward|human|off"); return; }
            _airMode = mode;
            _air.Clear();
        }
        Answer(cmd, $"[HumanBots] airmove={_airMode.ToString().ToLowerInvariant()} back={_airBack} other={_airOther} knocks={_airKnocks} jumps={_jumpsMade} standing={_jumpsStanding} nowhere={_jumpsNowhere} unstuck_steps={_unstuckSteps} unstuck_ways={_unstuckWays}");
    }
}
