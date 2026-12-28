using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Modules.Utils;

namespace HumanBots;

public sealed partial class HumanBotsPlugin
{
    private sealed class InspectState(int? userId)
    {
        public readonly int? UserId = userId;
        public uint Active;
        public float StableSince;
        public float ReadyAt;
    }

    private readonly Dictionary<int, InspectState> _inspect = new();

    private void ConsiderInspect(BotRoundState st, Unit unit, float knownEnemy, float now)
    {
        if (_api == null || unit.Ctrl.PlayerPawn.Value is not { IsValid: true } pawn
            || pawn.WeaponServices?.ActiveWeapon.Value is not { IsValid: true } weapon) return;
        if (!_inspect.TryGetValue(st.Slot, out var state) || state.UserId != unit.Ctrl.UserId)
            _inspect[st.Slot] = state = new InspectState(unit.Ctrl.UserId) { ReadyAt = now + Between(25, 50) };
        if (state.Active != weapon.Index)
        {
            state.Active = weapon.Index;
            state.StableSince = now;
            return;
        }
        if (now < state.ReadyAt) return;
        string gun = ShortName(weapon.DesignerName);
        bool knife = gun.StartsWith("knife", StringComparison.Ordinal) || gun == "bayonet";
        bool loaded = (Rifles.Contains(gun) || Pistols.Contains(gun) || OtherPrimaries.Contains(gun)) && weapon.Clip1 > 0;
        bool quiet = pawn.Bot?.IsEnemyVisible == false && pawn.BlindUntilTime <= now
            && now - st.LastShotAt > 6f && now - st.LastHurtAt > 6f;
        bool urgent = IsFreeze || IsObjectiveBusy(st.Slot) || CarriesBomb(unit.Ctrl) && pawn.InBombZone
            || st.Hold != HoldKind.None || st.ReloadCancelLocked || st.ViewToken != 0
            || st.OrderUntil > now || _nav.TryGetValue(st.Slot, out var nav) && nav.Mode == NavMode.Throw;
        if (!InspectRules.CanInspect(quiet, urgent, now - state.StableSince > 1f, knife || loaded, knownEnemy)
            || _rng.NextDouble() >= InspectRules.Chance(st.Pers.Style, st.Pers.IsEgo)) return;
        state.ReadyAt = now + InspectRules.Cooldown((int)st.Tier);
        try { _api.InjectUsercmd(st.Slot, (ulong)PlayerButtons.Inspect, RealMs(.08f)); }
        catch (Exception ex) { WarnApi("InjectUsercmd/Inspect", st.Slot, ex); }
    }
}
