using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

// Vent covers like on Nuke: the way leads through, but the plate is solid until somebody breaks it. Bots ran and jumped against it for minutes.
// A player shoots or stabs it once. So does the bot, when he wants to go on and stands in front of it.
public sealed partial class HumanBotsPlugin
{
    private const float CoverReach = 80f, CoverWait = 0.5f; // units to the plate, seconds he has been stopped by it
    private const float CoverClose = 50f;                   // he touches it: half a player and half of its width
    private const float KnifeReach = 55f;                   // a slash reaches no further
    private const int CoverTries = 4, CoverLooks = 6;       // shots and looks, then it is something else that stops him

    private sealed class CoverWatch
    {
        public float Since = -1f, NextAt, AimUntil, LastAt = -99f, NoteAt;
        public uint Cover;
        public int Tries, Looks;
    }

    private readonly List<(CDynamicProp Prop, uint Handle, Vector3 At)> _covers = new();
    private readonly Dictionary<int, CoverWatch> _coverWatch = new();
    private float _coversAt = -99f;
    private int _coverHits;

    private void ForgetCovers()
    {
        _covers.Clear();
        _coverWatch.Clear();
        _coversAt = -99f;
    }

    private void FindCovers(float now)
    {
        if (now >= _coversAt && now - _coversAt < 5f) return;
        _coversAt = now;
        int before = _covers.Count;
        _covers.Clear();
        foreach (var p in Utilities.FindAllEntitiesByDesignerName<CDynamicProp>("prop_dynamic"))
        {
            if (p is not { IsValid: true } || p.AbsOrigin is not { } o) continue;
            string model = p.CBodyComponent?.SceneNode?.GetSkeletonInstance()?.ModelState.ModelName ?? "";
            if (model.Contains("vent_slats", StringComparison.OrdinalIgnoreCase)) _covers.Add((p, p.EntityHandle.Raw, new Vector3(o.X, o.Y, o.Z)));
        }
        if (_covers.Count < before) Log($"vent cover: {before - _covers.Count} broken, {_covers.Count} left");
    }

    // Only his own way counts: he touches the plate, does not get on, and nothing more important is going on.
    private void BreakCover(int slot, BotRoundState st, CCSPlayerController bot, CCSBot brain, float now)
    {
        if (_covers.Count == 0 || _api == null || bot.PlayerPawn.Value is not { IsValid: true } pawn || PositionOf(bot) is not { } pos) return;
        if (!_coverWatch.TryGetValue(slot, out var w)) _coverWatch[slot] = w = new();
        if (now < w.NextAt) return;
        w.NextAt = now + 0.1f;
        var near = _covers.FirstOrDefault(c => c.Prop.IsValid && FlatDistance(pos, c.At) < CoverReach && MathF.Abs(pos.Z - c.At.Z) < 60f);
        bool resting = _nav.TryGetValue(slot, out var nav) && (nav.Holding || now < nav.DelayUntil);
        // The game calls him stuck only after some seconds. On his way, standing right at the plate, he knows it at once.
        bool stopped = brain.IsStuck || nav is { Issued: true } && near.Prop != null && FlatDistance(pos, near.At) < CoverClose
            && new Vector3(pawn.AbsVelocity.X, pawn.AbsVelocity.Y, 0f).Length() < 25f;
        if (near.Prop == null || resting || !stopped || brain.IsEnemyVisible || st.Hold != HoldKind.None || HoldingGrenade(bot) || pawn.IsDefusing || now - st.LastHurtAt < 1f || pawn.BlindUntilTime > now)
        {
            w.Since = -1f;
            if (now < w.AimUntil)
            {
                // Something more important: the look at the plate ends at once, and the game may turn him again.
                w.AimUntil = 0f;
                ClearGameLook(brain);
                brain.InhibitLookAroundTimestamp = now;
            }
            return;
        }
        // A new try when he comes back later, or for another plate.
        if (w.Cover != near.Handle || now - w.LastAt > 4f) (w.Cover, w.Tries, w.Looks, w.Since) = (near.Handle, 0, 0, now);
        w.LastAt = now;
        if (w.Since < 0f) w.Since = now;
        if (w.Tries >= CoverTries || NoTrace) return; // without the ray test he cannot know what he would hit
        if (now - w.Since < CoverWait) return;
        var eye = pos with { Z = pos.Z + pawn.ViewOffset.Z };
        // The plate begins at the floor of the vent and is 82 high. He looks straight ahead at it, not down.
        var plate = near.At with { Z = Math.Clamp(eye.Z, near.At.Z + 15f, near.At.Z + 70f) };
        if (!CoverWeapon(bot, pawn, out float reach)) { CoverNote(w, now, slot, pos, $"weapon {ActiveWeapon(bot)}"); return; }
        if (!HitsCover(pawn, eye, near, reach, out string met))
        {
            CoverNote(w, now, slot, pos, $"{met} view_off={GazeError(pawn, eye, plate):0} looks={w.Looks}");
            // One look at a time. Something else in between, a mate for example, and he does not shoot.
            if (now < w.AimUntil || w.Looks >= CoverLooks) return;
            // Not StartLook: BotController 0.9.2 cannot do that.
            if (NativeLook(brain, plate, 0.8f, LookHigh, now)) (w.AimUntil, w.Looks) = (now + 0.7f, w.Looks + 1);
            return;
        }
        w.NextAt = now + 0.7f;
        try { _api.InjectUsercmd(slot, InAttack, RealMs(0.03f)); }
        catch (Exception ex) { WarnApi("InjectUsercmd", slot, ex); return; }
        w.Tries++;
        _coverHits++;
        Log($"vent cover: slot={slot} hit at={SetupRules.Describe(pos)} total={_coverHits}");
    }

    // While he turns to the plate no other thought moves his view.
    private bool AimsAtCover(int slot, float now) => _coverWatch.TryGetValue(slot, out var w) && now < w.AimUntil && w.AimUntil - now < 1f;

    // At most once a second per bot: why he does not hit it yet.
    private void CoverNote(CoverWatch w, float now, int slot, Vector3 pos, string why)
    {
        if (now < w.NoteAt) return;
        w.NoteAt = now + 1f;
        Log($"vent cover: slot={slot} waits at={SetupRules.Describe(pos)} {why}");
    }

    // A knife in reach or a loaded gun. With a grenade or the bomb in the hand he leaves the plate alone.
    private static bool CoverWeapon(CCSPlayerController bot, CCSPlayerPawn pawn, out float reach)
    {
        reach = KnifeReach;
        if (ActiveWeapon(bot) is not { } name || HoldingGrenade(bot)) return false;
        if (WeaponNames.IsKnife(name)) return true;
        reach = CoverReach + 40f;
        return IsKnownWeapon(name) && pawn.WeaponServices?.ActiveWeapon.Value is { IsValid: true, Clip1: > 0 };
    }

    // Would a shot along his view hit the plate first?
    private bool HitsCover(CCSPlayerPawn pawn, Vector3 eye, (CDynamicProp Prop, uint Handle, Vector3 At) cover, float reach, out string met)
    {
        met = "no ray test";
        if (NoTrace) return false;
        float yaw = pawn.EyeAngles.Y * MathF.PI / 180f, pitch = pawn.EyeAngles.X * MathF.PI / 180f;
        var end = eye + new Vector3(MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Cos(pitch) * MathF.Sin(yaw), -MathF.Sin(pitch)) * reach;
        try
        {
            var hit = Trace.TraceEndShape(new Vector(eye.X, eye.Y, eye.Z), new Vector(end.X, end.Y, end.Z), pawn, new TraceOptions { InteractsWith = Masks.Shot });
            _traceErrors = 0;
            var e = hit.Fraction < 1f ? hit.HitEntity() : null;
            met = $"meets={(hit.Fraction >= 1f ? "nothing" : e?.DesignerName ?? "world")} at={hit.Fraction * reach:0}";
            if (e == null) return false;
            if (e.EntityHandle.Raw == cover.Handle) return true;
            if (e.DesignerName != "func_button") return false;
            // The plate can also be opened with +use. Its button is an invisible box around it, bullets and the knife go through: what comes behind it?
            var p = hit.HitPoint;
            var next = Trace.TraceEndShape(new Vector(p.X, p.Y, p.Z), new Vector(end.X, end.Y, end.Z), new CBaseEntity(e.Handle), new TraceOptions { InteractsWith = Masks.Shot });
            var behind = next.Fraction < 1f ? next.HitEntity() : null;
            met += $" behind={(next.Fraction >= 1f ? "nothing" : behind?.DesignerName ?? "world")}";
            return behind != null && behind.EntityHandle.Raw == cover.Handle;
        }
        catch (Exception ex) { TraceFailed(ex); return false; }
    }
}
