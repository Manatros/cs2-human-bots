using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using System.Numerics;

namespace HumanBots;

// The package-one instance methods take precedence over these standalone defaults.
internal static class BotPerceptionFallback
{
    internal static ObjectiveFallback CheckObjectiveLine(this HumanBotsPlugin plugin, int slot, Vector3 point) =>
        ObjectiveFallback.Unknown;
    internal static bool ConfirmedSight(this HumanBotsPlugin plugin, CCSPlayerController viewer, CCSPlayerController target) =>
        false;
}

internal enum ObjectiveFallback { Unknown, Clear }

public sealed partial class HumanBotsPlugin
{
    private int? _defuseSlot;
    private int? _defuseUser;
    private int _defuseAttempt;
    private bool _defuseRetried;
    private float _defuseSince;
    private long _defuseUse;

    private bool _defuseResolved;

    private bool IsObjectiveBusy(int slot) =>
        _defuseSlot == slot || _arbiter.HasOwner(slot, BotResource.View, OwnObjective, Server.CurrentTime);

    private HookResult EndDefuse()
    {
        ClearDefuse();
        _defuseResolved = true;
        return HookResult.Continue;
    }

    private void ClearDefuse()
    {
        if (_defuseSlot is int slot && Utilities.GetPlayerFromSlot(slot)?.UserId == _defuseUser)
        {
            if (_round.TryGetValue(slot, out var st) && st.Hold == HoldKind.FakeDefuse) ReleaseHold(st);
            if (_defuseUse > 0)
            {
                try { _api?.CancelUsercmdInjection(slot, _defuseUse); }
                catch (Exception ex) { WarnApi("CancelUsercmdInjection/Defuse", slot, ex); }
            }
            ReleaseObjective(slot);
        }
        if (_defuseSlot != null) _defuseAttempt++;
        _defuseSlot = _defuseUser = null;
        _defuseUse = 0;
        _defuseRetried = false;
    }

    private void AssignDefuse(CCSPlayerController bot, BotRoundState st, float now)
    {
        if (_defuseSlot == bot.Slot && _defuseUser == bot.UserId) return;
        ClearDefuse();
        _defuseSlot = bot.Slot;
        _defuseUser = bot.UserId;
        _defuseSince = now;
        ReleaseAll(st);
        if (_nav.Remove(st.Slot, out var nav)) Release(st.Slot, nav);
        ReserveObjective(st, C4TimeLeft(now) + 0.3f);
        Log($"defuse assigned slot={st.Slot} left={C4TimeLeft(now):0.0}");
    }

    private void TickDefuse(List<Unit> units, float now)
    {
        if (_defuseResolved || !_bombPlanted || _bombPos is not { } site || C4TimeLeft(now) <= 0f)
        {
            ClearDefuse();
            return;
        }
        if (units.Any(u => u.IsCt && (!u.Ctrl.IsBot || u.Ctrl.HasBeenControlledByPlayerThisRound)
                           && u.Ctrl.PlayerPawn.Value?.IsDefusing == true))
        {
            ClearDefuse();
            return;
        }
        if (_defuseSlot is int slot)
        {
            var current = units.FirstOrDefault(u => u.Slot == slot && u.IsCt && u.Ctrl.IsBot
                && u.Ctrl.UserId == _defuseUser && !u.Ctrl.HasBeenControlledByPlayerThisRound);
            if (current.Ctrl is not null && _round.TryGetValue(slot, out var st))
            {
                if (st.Hold == HoldKind.FakeDefuse)
                {
                    if (now < st.HoldUntil && NearestKnownEnemy(current, now) >= st.HoldEnemyDist) return;
                    ReleaseHold(st);
                }
                ReserveObjective(st, C4TimeLeft(now) + .3f);
                TryDefuseUse(current, now);
                return;
            }
            ClearDefuse();
        }

        // The plant reveals the site. Estimate travel to its vicinity and leave exact navigation to CS2.
        var candidates = units.Where(u => u.IsCt && u.Ctrl.IsBot
            && !u.Ctrl.HasBeenControlledByPlayerThisRound && _round.ContainsKey(u.Slot)).ToArray();
        if (DefuseRules.Select(candidates.Select(u => (u.Slot, Vector3.Distance(u.Pos, site) / 135f,
                ReadLoadout(u.Ctrl).Defuser)),
                C4TimeLeft(now)) is int selected)
            AssignDefuse(candidates.First(u => u.Slot == selected).Ctrl, _round[selected], now);
    }

    private void TryDefuseUse(Unit unit, float now)
    {
        var pawn = unit.Ctrl.PlayerPawn.Value;
        if (pawn is null || pawn.IsDefusing || _bombPos is not { } site
            || Vector3.DistanceSquared(unit.Pos, site) > 240f * 240f) return;
        bool kit = ReadLoadout(unit.Ctrl).Defuser;
        bool quiet = pawn.Bot?.IsEnemyVisible == false && NearestKnownEnemy(unit, now) >= 400f;
        // The cheap gates run before enumerating map entities or tracing.
        if (!DefuseRules.MayRetry(now - _defuseSince, C4TimeLeft(now), kit, _defuseRetried, quiet, lineClear: true)) return;
        var bomb = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4").FirstOrDefault();
        if (bomb?.AbsOrigin is not { } at) return;
        var point = new Vector3(at.X, at.Y, at.Z);
        if (Vector3.DistanceSquared(unit.Pos, point) > 64f * 64f) return;
        bool clear = this.CheckObjectiveLine(unit.Slot, point).ToString() == nameof(ObjectiveFallback.Clear);
        if (!clear) return;
        _defuseRetried = true;
        Log($"defuse retry slot={unit.Slot} left={C4TimeLeft(now):0.0}");
        try { _defuseUse = _api?.InjectUsercmd(unit.Slot, InUse, RealMs(DefuseRules.Duration(kit) + .25f)) ?? 0; }
        catch (Exception ex) { WarnApi("InjectUsercmd/Defuse", unit.Slot, ex); }
    }

    private void ForgetDefuser(CCSPlayerController player)
    {
        if (player.Slot == _defuseSlot && player.UserId == _defuseUser) ClearDefuse();
    }

    private void AbortDefuse(CCSPlayerController? player)
    {
        if (player is not { IsValid: true } || player.Slot != _defuseSlot || player.UserId != _defuseUser) return;
        _defuseAttempt++;
        _defuseSince = Server.CurrentTime;
        Log($"defuse abort slot={player.Slot} left={C4TimeLeft(_defuseSince):0.0}");
        if (_defuseUse <= 0) return;
        try { _api?.CancelUsercmdInjection(player.Slot, _defuseUse); }
        catch (Exception ex) { WarnApi("CancelUsercmdInjection/Defuse", player.Slot, ex); }
        _defuseUse = 0;
    }
}
