using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

// Isolated builds have no objective coordinator. An instance method always wins over an extension.
internal static class ObjectiveBusyFallback
{
    internal static bool IsObjectiveBusy(this HumanBotsPlugin plugin, int slot) =>
        Utilities.GetPlayerFromSlot(slot)?.PlayerPawn.Value?.IsDefusing == true;
}

public sealed partial class HumanBotsPlugin
{
    // Geometry for objectives, routes and learned angles. Includes static and moving map
    // solids and deliberately omits player-only clips, triggers and player hitboxes.
    private const Contents SightMask = Contents.Solid | Contents.Window | Contents.PassBullets |
        Contents.CsgoMoveable | Contents.PhysicsProp | Contents.BlockLos;

    // Combat also checks the first body on the line. Treat glass and penetrable
    // cover conservatively because a physics trace does not measure penetration.
    private const Contents ContactMask = SightMask | Masks.Shot | Contents.CsgoOpaque |
        Contents.WorldGeometry | Contents.StaticLevel;

    private LineStatus CheckObjectiveLine(int slot, Vector3 point)
    {
        if (Utilities.GetPlayerFromSlot(slot) is not { IsValid: true, PawnIsAlive: true } viewer ||
            viewer.PlayerPawn.Value is not { IsValid: true } pawn || PositionOf(viewer) is not { } pos)
            return LineStatus.Unknown;
        return CheckLine(pawn, pos with { Z = pos.Z + pawn.ViewOffset.Z }, point);
    }

    private LineStatus CheckLine(CCSPlayerPawn pawn, Vector3 eye, Vector3 point, CCSPlayerPawn? target = null)
    {
        float distanceSquared = Vector3.DistanceSquared(eye, point);
        if (NoTrace || !float.IsFinite(distanceSquared) || distanceSquared <= 0f) return LineStatus.Unknown;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var result = Trace.TraceEndShape(new Vector(eye.X, eye.Y, eye.Z),
                new Vector(point.X, point.Y, point.Z), pawn,
                new TraceOptions { InteractsWith = target == null ? SightMask : ContactMask });
            bool hit = result.DidHit();
            bool startsInSolid = result.IsAllSolid;
            bool hitTarget = hit && !startsInSolid && target != null &&
                result.HitEntity().EntityHandle.Raw == target.EntityHandle.Raw;
            var status = VisibilityRules.Classify(result.Fraction, hit, startsInSolid, hitTarget);
            _traceErrors = 0;
            return status;
        }
        catch (Exception ex) { TraceFailed(ex); return LineStatus.Unknown; }
        finally { _sightTime.Add(start); }
    }

    private readonly Dictionary<(uint Viewer, uint Target), LineStatus> _sightFrame = new();
    private int _sightTick = -1;

    private bool ConfirmedSight(CCSPlayerController viewer, CCSPlayerController target) =>
        ContactLine(viewer, target) == LineStatus.Clear;

    private LineStatus ContactLine(CCSPlayerController viewer, CCSPlayerController target)
    {
        if (!viewer.IsValid || !viewer.PawnIsAlive || !target.IsValid || !target.PawnIsAlive ||
            viewer.Team == target.Team ||
            viewer.PlayerPawn.Value is not { IsValid: true } pawn ||
            target.PlayerPawn.Value is not { IsValid: true } other)
            return LineStatus.Unknown;

        // A per-viewer radar bit is not personal bot perception. Require the engine's
        // matching visual contact before its position can become a fresh observation.
        if (viewer.IsBot && (pawn.BlindUntilTime > Server.CurrentTime ||
            pawn.Bot is not { IsEnemyVisible: true } brain ||
            brain.Enemy.Value is not { IsValid: true } nativeTarget ||
            nativeTarget.EntityHandle.Raw != other.EntityHandle.Raw))
            return LineStatus.Unknown;

        int tick = Server.TickCount;
        if (_sightTick != tick) { _sightFrame.Clear(); _sightTick = tick; }
        var pair = (pawn.EntityHandle.Raw, other.EntityHandle.Raw);
        if (_sightFrame.TryGetValue(pair, out var cached)) return cached;
        if (PositionOf(viewer) is not { } pos || PositionOf(target) is not { } at) return LineStatus.Unknown;
        var eye = pos with { Z = pos.Z + pawn.ViewOffset.Z };
        var head = at with { Z = at.Z + other.ViewOffset.Z };
        var top = CheckLine(pawn, eye, head, other);
        return _sightFrame[pair] = top == LineStatus.Clear ? top :
            VisibilityRules.Combine(top, CheckLine(pawn, eye, head with { Z = head.Z - 16 }, other));
    }

    private LineStatus ContactAimLine(CCSPlayerPawn pawn, Vector3 eye, Vector3 head, CCSPlayerPawn target)
    {
        var direction = AimDirection(pawn);
        float depth = VisibilityRules.AimDepth(head - eye - Vector3.UnitZ * 8f, direction);
        return depth > 0f ? CheckLine(pawn, eye, eye + direction * depth, target) : LineStatus.Unknown;
    }
}
