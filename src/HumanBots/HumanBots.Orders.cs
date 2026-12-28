using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using CssTimer = CounterStrikeSharp.API.Modules.Timers.Timer;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

internal enum OrderKind { Site, Fake, Split, Hold, Follow, Fallback }

internal enum BuyOverride { Auto, Eco, Force, Full, Save }

internal enum RadioIntent { None, SiteA, SiteB, Hold, Follow, Fallback, Drop, Eco, Force }

// Site is "A", "B", "Mid" or "" (no site). UserId is null for orders of the external IGL.
internal sealed class TeamOrder
{
    public required OrderKind Kind { get; init; }
    public string Site { get; init; } = "";
    public int? UserId { get; init; }
    public string By { get; init; } = "";
    public float At { get; init; }
    public bool Soft { get; init; }      // a ping or radio call instead of an explicit chat order
    public bool Suspended { get; set; }  // a dropped C4 comes first
}

public sealed partial class HumanBotsPlugin
{
    // ==================================================================
    // Presets
    // ==================================================================

    private static readonly Dictionary<string, (string Default, string[]? Stack, string Info)> Presets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["friendgroup"] = ("p15k", ["p5k", "p10k", "p15k", "p20k", "p25k"], "mixed 5k-25k friend stacks"),
        ["silver"] = ("c_s2", null, "low-elo chaos"),
        ["balanced"] = ("p15k", null, "even mid-rank lobby"),
        ["faceit10"] = ("p25k", null, "high-elo sweat"),
        ["pro"] = ("pro", null, "tier-1 scrim"),
        ["soloq"] = ("p15k", ["p10k", "p15k", "p15k", "p20k", "p20k"], "mixed 10k-20k solo queue")
    };

    [ConsoleCommand("humanbots_preset", "Apply a match preset: humanbots_preset friendgroup|silver|balanced|faceit10|pro|soloq")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdPreset(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (IsAuthorized(caller, cmd)) ApplyPreset(cmd.ArgCount >= 2 ? cmd.GetArg(1) : null, Answerer(cmd));
    }

    private void ApplyPreset(string? name, Action<string> reply)
    {
        if (name == null || !Presets.TryGetValue(name.Trim(), out var preset))
        {
            reply($"[HumanBots] {(name == null ? "presets" : $"unknown preset '{name.Trim()}', available")}: {string.Join(", ", Presets.Keys)}");
            return;
        }
        ApplyRankSetup(Ranks[preset.Default], preset.Stack, preset.Stack);
        reply($"[HumanBots] preset {name.Trim().ToLowerInvariant()}: {preset.Info} ({(preset.Stack != null ? string.Join(",", preset.Stack) : preset.Default)}), applies from next round");
    }

    // ==================================================================
    // Team orders: state
    // ==================================================================

    private const float HoldOrderTime = 20f;
    private const float FollowOrderTime = 25f;
    private const float PingSiteRange = 1200f;

    // Index 0 = T, 1 = CT
    private readonly TeamOrder?[] _orders = new TeamOrder?[2];
    private readonly TeamOrder?[] _queuedOrders = new TeamOrder?[2];
    private readonly (BuyOverride Buy, int? UserId)[] _queuedBuys = new (BuyOverride, int?)[2];
    private readonly float[] _lastPingAt = [-99f, -99f];
    private readonly HashSet<int> _dropUsed = new();
    private readonly Dictionary<int, int> _buyPlanSeq = new();
    private Vector3? _siteA;
    private Vector3? _siteB;
    private Vector3? _droppedC4;
    private string _plantedSite = "";

    private static int SideIndex(bool isCt) => isCt ? 1 : 0;
    private bool IsFreeze => _round.Count > 0 && _roundLiveAt <= 0f;

    private static readonly string[] RadioCommands =
    [
        "radio", "radio1", "radio2", "radio3", "playerradio", "playerchatwheel",
        "go_a", "go_b", "holdpos", "followme", "fallback", "regroup", "sticktog", "needdrop"
    ];

    private void RegisterOrders()
    {
        On<EventPlayerPing>(OnPlayerPing);
        On<EventBombDropped>(OnBombDropped);
        On<EventBombPickup>(OnBombPickup);
        AddCommandListener("say", OnSay);
        AddCommandListener("say_team", OnSay);
        foreach (var name in RadioCommands) AddCommandListener(name, OnRadioCommand);
    }

    private void ClearRoundOrders()
    {
        _orders[0] = _orders[1] = null;
        _lastPingAt[0] = _lastPingAt[1] = -99f;
        _dropUsed.Clear();
        _droppedC4 = null;
        _plantedSite = "";
        StopIglPolling();
    }

    private void ClearQueuedOrders()
    {
        _queuedOrders[0] = _queuedOrders[1] = null;
        _queuedBuys[0] = _queuedBuys[1] = default;
    }

    private static bool StillOnSide(int? userId, bool isCt)
    {
        if (userId is not { } id) return false;
        var p = Utilities.GetPlayerFromUserid(id);
        return p != null && p.IsValid && p.Team == (isCt ? CsTeam.CounterTerrorist : CsTeam.Terrorist);
    }

    // Round start, before profiles and buy plans are built. A caller who swapped sides at halftime loses the order.
    private void AdoptQueuedOrder(bool isCt)
    {
        int i = SideIndex(isCt);
        var order = _queuedOrders[i];
        _queuedOrders[i] = null;
        if (order == null || !StillOnSide(order.UserId, isCt)) return;
        _orders[i] = order;
        if (OrderTactic(order, isCt) is not { } tactic) return;
        if (isCt) { _curCtTactic = tactic; _funCt = null; _curCtRankKey = null; }
        else { _curTTactic = tactic; _funT = null; _curTRankKey = null; }
    }

    private BuyOverride TakeQueuedBuy(bool isCt)
    {
        int i = SideIndex(isCt);
        var (buy, userId) = _queuedBuys[i];
        _queuedBuys[i] = default;
        return buy != BuyOverride.Auto && StillOnSide(userId, isCt) ? buy : BuyOverride.Auto;
    }

    private static string? OrderTactic(TeamOrder order, bool isCt) => order.Kind switch
    {
        OrderKind.Site when order.Site == "Mid" => isCt ? "Aggro_Info" : "Split_Mid",
        OrderKind.Site => isCt ? "Gamble_Stack" : "Fast_Exec",
        OrderKind.Fake => isCt ? null : "Fake_Hit",
        OrderKind.Split => isCt ? null : "Split_Mid",
        OrderKind.Hold => isCt ? "Heavy_Anchor" : "Slow_Contact",
        _ => null
    };

    // ==================================================================
    // Team orders: execution
    // ==================================================================

    // Changes the macro tactic of a running round. learn = false keeps the bandit from crediting a human call.
    private void SwitchTactic(bool isCt, string tactic, bool learn)
    {
        if (isCt)
        {
            _curCtTactic = tactic;
            _funCt = null;
            if (!learn) _curCtRankKey = null;
            Server.ExecuteCommand($"bot_defense_rush_chance {DefenseRushChance(tactic, null)}");
        }
        else
        {
            _curTTactic = tactic;
            _funT = null;
            if (!learn) _curTRankKey = null;
            if (tactic == "Fake_Hit")
            {
                _fakeHitPivoted = false;
                if (_roundLiveAt > 0f) _fakeHitPivotAt = Server.CurrentTime + Between(8, 13);
            }
        }

        MakePlan(isCt, tactic, null, _orders[SideIndex(isCt)] is { } o ? o.Kind == OrderKind.Fake ? OtherSite(o.Site) : o.Site : null);
        var team = AliveBots(isCt);
        var roles = PickTacticRoles(team, isCt, tactic, null);
        foreach (var bot in team)
        {
            if (!_round.TryGetValue(bot.Slot, out var st)) continue;
            st.IsDecoy = roles.Decoys.Contains(bot.Slot);
            st.IsLurkSplit = bot.Slot == roles.Lurker;
            st.Stubborn = st.IsLurkSplit;
            st.TimingAgg = st.TimingTw = 0f;
            ApplyTacticToState(st, tactic, null, roles.Aggressors.Contains(bot.Slot));
            RefreshProfile(st, $"tactic {tactic}");
        }
    }

    private static List<CCSPlayerController> AliveBots(bool isCt) =>
        GetBots().Where(b => b.PawnIsAlive && b.Team == (isCt ? CsTeam.CounterTerrorist : CsTeam.Terrorist)
            && !b.HasBeenControlledByPlayerThisRound).ToList();

    private static Vector3? ToVector3(Vector? v) =>
        v == null || (v.X == 0f && v.Y == 0f && v.Z == 0f) ? null : new Vector3(v.X, v.Y, v.Z);

    private Vector3? SiteCenter(string site)
    {
        if (_siteA == null || _siteB == null)
        {
            try
            {
                var res = Utilities.FindAllEntitiesByDesignerName<CCSPlayerResource>("cs_player_manager").FirstOrDefault(r => r.IsValid);
                if (res != null)
                {
                    _siteA = ToVector3(res.BombsiteCenterA);
                    _siteB = ToVector3(res.BombsiteCenterB);
                }
            }
            catch (Exception ex) { WarnApi("BombsiteCenter", -1, ex); }
        }
        return site switch { "A" => _siteA, "B" => _siteB, _ => null };
    }

    private string SiteNear(Vector3 pos, float maxDist)
    {
        float a = SiteCenter("A") is { } ca ? Vector3.Distance(ca, pos) : float.MaxValue;
        float b = SiteCenter("B") is { } cb ? Vector3.Distance(cb, pos) : float.MaxValue;
        return Math.Min(a, b) > maxDist ? "" : a <= b ? "A" : "B";
    }

    private static string OtherSite(string site) => site == "A" ? "B" : "A";

    // Profile side of an order: tactic, aggression, teamwork, rotation and the holds that would keep bots in place.
    // The walking goals come from MoveForOrder and need BotNav.
    private void ActivateOrder(bool isCt)
    {
        if (_orders[SideIndex(isCt)] is not { Suspended: false } order) return;
        if (_bombPlanted && order.Kind is (OrderKind.Site or OrderKind.Fake or OrderKind.Split)) return;
        float now = Server.CurrentTime;
        bool live = _roundLiveAt > 0f;
        var center = SiteCenter(order.Kind == OrderKind.Fake ? OtherSite(order.Site) : order.Site);
        var fakeCenter = order.Kind == OrderKind.Fake ? SiteCenter(order.Site) : null;
        var units = Snapshot();
        var mine = units.Where(u => u.IsCt == isCt && u.Ctrl.IsBot && _round.ContainsKey(u.Slot) && !u.Ctrl.HasBeenControlledByPlayerThisRound)
            .OrderBy(u => center is { } c ? Vector3.Distance(u.Pos, c) : 0f).ToList();
        // Somebody has to get the dropped bomb.
        int fetcher = !isCt && _droppedC4 is { } c4 && mine.Count > 1 ? mine.MinBy(u => Vector3.Distance(u.Pos, c4)).Slot : -1;
        int rotators = order.Soft ? 2 : 4;

        foreach (var u in mine)
        {
            var st = _round[u.Slot];
            if (order.UserId != null) TemperStop(u.Slot, "human order");
            if (u.Slot == fetcher) continue;
            // Rank-scaled IGL leadership reward: non-ego teammates always follow explicit human calls (1.0),
            // and ego bots rally noticeably better than on bot-only calls (0.45 -> 0.58..0.92).
            float followChance = order.UserId != null
                ? PositionRules.HumanIglFollowChance(st.Rank.Elo, st.Pers.IgnoresTeamCalls, order.Soft)
                : (st.Pers.IgnoresTeamCalls ? 0.45f : 1.0f);
            if (followChance < 0.99f && _rng.NextDouble() >= followChance) continue;
            if (st.Hold is HoldKind.Smoke or HoldKind.SmokeFade or HoldKind.Abort or HoldKind.TriggerDisc || (order.UserId != null && st.Hold == HoldKind.Bait)) ReleaseHold(st);
            st.Stubborn = st.IsLurkSplit;
            st.AbortUntil = 0f;
            st.OrderUntil = float.MaxValue;
            float enemy = NearestKnownEnemy(u, now);

            switch (order.Kind)
            {
                case OrderKind.Hold:
                    st.OrderAgg = -14f;
                    st.OrderTw = 8f;
                    st.RotateUntil = 0f;
                    st.OrderUntil = now + HoldOrderTime;
                    break;
                case OrderKind.Follow:
                    st.OrderAgg = -4f;
                    st.OrderTw = 26f;
                    st.Stubborn = false;
                    st.OrderUntil = now + FollowOrderTime;
                    break;
                case OrderKind.Fallback:
                    st.OrderAgg = -20f;
                    st.OrderTw = 14f;
                    st.OrderUntil = now + Between(10, 14);
                    if (live && enemy > SaveEnemyDist) StartHold(st, HoldKind.Abort, 1.2f, SaveEnemyDist, walk: false);
                    break;
                default:
                    bool far = center is { } c && Vector3.Distance(u.Pos, c) > FarFromContactDist;
                    if (isCt)
                    {
                        // Near players anchor the called site, far ones rotate in.
                        st.OrderAgg = order.Site == "Mid" ? 8f : -8f;
                        st.OrderTw = 14f;
                        if (live && far && enemy > SaveEnemyDist && rotators-- > 0) st.RotateUntil = now + Between(10, 16);
                    }
                    else
                    {
                        bool sellsFake = fakeCenter != null && st.IsDecoy;
                        st.OrderAgg = order.Soft ? 8f : sellsFake ? 12f : 14f;
                        st.OrderTw = order.Soft ? 14f : sellsFake ? 4f : 20f;
                    }
                    break;
            }
            RefreshProfile(st, $"order {order.Kind} {order.Site}".TrimEnd());
        }
        MoveForOrder(isCt, order, mine);
    }

    private void ClearOrderEffects(bool isCt, string context)
    {
        foreach (var st in _round.Values)
        {
            if (st.IsCt != isCt || st.OrderUntil <= 0f) continue;
            st.OrderAgg = st.OrderTw = 0f;
            st.OrderUntil = 0f;
            RefreshProfile(st, context);
        }
    }

    private bool HasBots(bool isCt) => GetBots().Any(b => b.Team == (isCt ? CsTeam.CounterTerrorist : CsTeam.Terrorist));

    // Returns the answer for the caller, or null when the order was a repetition.
    private string? GiveOrder(CCSPlayerController caller, OrderKind kind, string site, bool soft)
    {
        bool isCt = caller.Team == CsTeam.CounterTerrorist;
        if (OrderBlocked(isCt) is { } blocked) return blocked;
        if (isCt && kind is (OrderKind.Fake or OrderKind.Split)) return "fake and split calls are for the T side";
        if (_bombPlanted && kind is (OrderKind.Site or OrderKind.Fake or OrderKind.Split))
            return $"bomb is down{(_plantedSite.Length > 0 ? $" on {_plantedSite}" : "")}, that comes first";

        int i = SideIndex(isCt);
        float now = Server.CurrentTime;
        var order = new TeamOrder { Kind = kind, Site = site, UserId = caller.UserId, By = caller.PlayerName, At = now, Soft = soft };
        string label = $"{kind.ToString().ToLowerInvariant()} {site}".TrimEnd();
        if (_round.Count == 0)
        {
            _queuedOrders[i] = order;
            return $"next round: {label}";
        }

        // Radio commands can arrive twice (chat wheel plus radio command).
        if (_orders[i] is { } prev && prev.Kind == kind && prev.Site == site && (soft || !prev.Soft) && now - prev.At < 3f) return null;
        // A quick ping never replaces an explicit order.
        if (soft && kind == OrderKind.Site && _orders[i] is { Soft: false, UserId: not null, Kind: OrderKind.Site or OrderKind.Fake or OrderKind.Split }) return null;

        ClearOrderEffects(isCt, "order replaced");
        _orders[i] = order;
        _humanLedRound[i] = true;
        TrainerNoteHumanCall(caller, isPositionClaim: false);
        if (kind is OrderKind.Site or OrderKind.Fake or OrderKind.Split) PlanOf(isCt).Called = true;
        bool rebuild = IsFreeze ? !soft : kind is OrderKind.Fake or OrderKind.Split;
        if (rebuild && OrderTactic(order, isCt) is { } tactic) SwitchTactic(isCt, tactic, learn: false);
        ActivateOrder(isCt);
        Log($"order [{(isCt ? "CT" : "T")}] {label}{(soft ? " (ping/radio)" : "")}");
        AcknowledgeOrder(isCt, order);
        return $"order: {label}";
    }

    private string? OrderBlocked(bool isCt)
    {
        if (!IsEnabled) return "HumanBots is off (humanbots_rank or !preset turns it on)";
        if (_api == null) return "BotController is not loaded, bots cannot take orders";
        return HasBots(isCt) ? null : "no bots on your team";
    }

    private void AcknowledgeOrder(bool isCt, TeamOrder order)
    {
        if (order.Soft && _rng.NextDouble() >= 0.5) return;
        string site = order.Site;
        var (line, cue) = order.Kind switch
        {
            OrderKind.Fake => (Pick($"ok, fake {site} and we hit {OtherSite(site)}", $"selling {site}, going {OtherSite(site)}"), VoiceCue.Go),
            OrderKind.Split => (Pick($"ok, mid first then split {site}", $"splitting {site}"), VoiceCue.Go),
            OrderKind.Hold => (Pick("holding", "ok, holding here"), VoiceCue.Hold),
            OrderKind.Follow => (Pick("with you", "ok, following"), VoiceCue.OnMyWay),
            OrderKind.Fallback => (Pick("falling back", "ok, backing off"), VoiceCue.Fallback),
            _ when isCt => (Pick($"ok, playing {site}", $"on it, {site}"), VoiceCue.OnMyWay),
            _ => (Pick($"ok, {site}", $"let's go {site}", $"{site}, got it"), VoiceCue.Go)
        };
        TeamCall(AliveBots(isCt), line, ChatPriority.High, cue);
    }

    // The plant beats every earlier site call.
    private void SupersedeOrdersByPlant(CCSPlayerController? planter)
    {
        _droppedC4 = null;
        if (PositionOf(planter) is { } pos) _plantedSite = SiteNear(pos, 2500f);
        if (planter != null && planter.IsValid) ReleaseObjective(planter.Slot);
        foreach (bool isCt in new[] { false, true })
        {
            int i = SideIndex(isCt);
            if (_orders[i] is not { Kind: OrderKind.Site or OrderKind.Fake or OrderKind.Split }) continue;
            _orders[i] = null;
            foreach (var st in _round.Values)
            {
                if (st.IsCt != isCt) continue;
                st.OrderAgg = st.OrderTw = 0f; // the plant handler refreshes the profiles right after this
                st.OrderUntil = 0f;
            }
        }
    }

    private HookResult OnBombDropped(EventBombDropped e, GameEventInfo info)
    {
        if (!IsEnabled || _round.Count == 0 || _bombPlanted || PositionOf(e.Userid) is not { } pos) return HookResult.Continue;
        _droppedC4 = pos;
        if (_roundLiveAt > 0f && _orders[0] is { Suspended: false, Kind: OrderKind.Site or OrderKind.Fake or OrderKind.Split } order)
        {
            order.Suspended = true;
            ClearOrderEffects(isCt: false, "C4 dropped");
        }
        return HookResult.Continue;
    }

    private HookResult OnBombPickup(EventBombPickup e, GameEventInfo info)
    {
        _droppedC4 = null;
        if (_orders[0] is { Suspended: true } order && _round.Count > 0 && !_bombPlanted)
        {
            order.Suspended = false;
            ActivateOrder(isCt: false);
        }
        BombPickedUp(e.Userid);
        return HookResult.Continue;
    }

    // ---- economy orders ----

    private string GiveBuyOrder(CCSPlayerController caller, BuyOverride buy)
    {
        bool isCt = caller.Team == CsTeam.CounterTerrorist;
        if (OrderBlocked(isCt) is { } blocked) return blocked;
        string label = buy.ToString().ToLowerInvariant();
        _humanLedRound[SideIndex(isCt)] = true;
        TrainerNoteHumanCall(caller, isPositionClaim: false);
        Log($"order [{(isCt ? "CT" : "T")}] buy {label}");
        if (IsFreeze)
        {
            ReplanBuys(isCt, buy);
            return $"{label} this round (bots that already bought keep their guns)";
        }
        if (buy == BuyOverride.Save && _round.Count > 0)
        {
            int saving = SaveWeaponsNow(isCt);
            return saving > 0 ? $"{saving} bot(s) saving now" : "no bot has a rifle it can save right now";
        }
        _queuedBuys[SideIndex(isCt)] = (buy, caller.UserId);
        return $"{label} next round";
    }

    private int SaveWeaponsNow(bool isCt)
    {
        int saving = 0;
        float now = Server.CurrentTime;
        var units = Snapshot();
        foreach (var u in units)
        {
            if (u.IsCt != isCt || !_round.TryGetValue(u.Slot, out var st) || !u.Ctrl.IsBot || u.Ctrl.HasBeenControlledByPlayerThisRound) continue;
            if (st.Hold == HoldKind.Save || ReadLoadout(u.Ctrl).Primary is not { } gun || !Rifles.Contains(gun)) continue;
            if (NearestKnownEnemy(u, now) < SaveEnemyDist) continue;
            if (_bombPlanted && _bombPos is { } bomb && Vector3.Distance(u.Pos, bomb) <= SaveMinBombDist) continue;
            if (!StartHold(st, HoldKind.Save, 60f, SaveEnemyDist, walk: false)) continue;
            TemperStop(u.Slot, "human save order");
            st.SaveRolled = true;
            saving++;
        }
        return saving;
    }

    private void ReplanBuys(bool isCt, BuyOverride buyOverride)
    {
        if (_api == null) return;
        var team = AliveBots(isCt).Where(b => _round.ContainsKey(b.Slot) && _identities.ContainsKey(b.Slot)).ToList();
        if (team.Count == 0) return;
        var loadouts = team.ToDictionary(b => b.Slot, ReadLoadout);
        var buy = MakeTeamBuy(team, loadouts, isCt, fun: null, buyOverride);
        foreach (var bot in team)
        {
            if (HasTemperAct(bot.Slot, TemperAct.ForceBuy)) TemperStop(bot.Slot, "human buy order");
            var id = _identities[bot.Slot];
            var plan = BuildBuyPlan(RankOf(id), id.Personality, Money(bot), loadouts[bot.Slot], buy, gotDrop: false, isHeroAk: false,
                EcoPenalty(bot.Slot, id), out _, takesAwp: buy.AwpSlot == bot.Slot);
            if (_round.TryGetValue(bot.Slot, out var st)) plan = WithGrenades(plan, RankOf(id), st, Money(bot), loadouts[bot.Slot], buy, id.Personality);
            ScheduleBuyPlan(_api, bot, plan);
        }
    }

    // ---- weapon drop for a human teammate ----

    private string DropForHuman(CCSPlayerController caller)
    {
        bool isCt = caller.Team == CsTeam.CounterTerrorist;
        if (OrderBlocked(isCt) is { } blocked) return blocked;
        if (_round.Count == 0 || !InBuyTime(caller)) return "drops only work in the buy zone during buy time";
        if (_dropUsed.Contains(caller.Slot)) return "one drop per round";
        if (ReadLoadout(caller).Primary != null) return "you already have a primary weapon";

        // Strict CS2 buy-zone parity: donor must also be inside the buy zone during buy time.
        var team = AliveBots(isCt).Where(b => _identities.ContainsKey(b.Slot) && b.PlayerPawn.Value?.InBuyZone == true).OrderByDescending(Money).ToList();
        var hasGun = team.ToDictionary(b => b.Slot, b => ReadLoadout(b).Primary != null);
        string[] guns = isCt ? ["m4a1_silencer", "famas", "mp9"] : ["ak47", "galilar", "mac10"];
        foreach (var gun in guns)
        {
            int cost = WeaponCost(gun);
            // The donor needs a gun already, or enough left for the same gun plus kevlar.
            var donor = team.FirstOrDefault(b => Money(b) >= (hasGun[b.Slot] ? cost : cost * 2 + 650));
            if (donor?.InGameMoneyServices is not { } account) continue;
            try { if (caller.GiveNamedItem($"weapon_{gun}") == nint.Zero) return "the drop failed"; }
            catch (Exception ex) { WarnApi("GiveNamedItem", caller.Slot, ex); return "the drop failed"; }
            account.Account = Math.Max(0, account.Account - cost);
            NotifyMoneyChanged(donor);
            if (HasTemperAct(donor.Slot, TemperAct.NoDrop)) TemperStop(donor.Slot, "human drop");
            _dropUsed.Add(caller.Slot);
            string pretty = PrettyWeapon(gun);
            TeamChat(donor, Pick($"dropped you a {pretty}", $"{pretty} for you", $"here, {pretty}"), ChatPriority.High);
            Log($"order [{(isCt ? "CT" : "T")}] drop {gun} from slot {donor.Slot}");
            return $"{donor.PlayerName} dropped you a {pretty}";
        }
        return "no bot teammate can afford a drop";
    }

    private bool InBuyTime(CCSPlayerController caller)
    {
        var pawn = caller.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid || !pawn.InBuyZone) return false;
        if (_roundLiveAt <= 0f) return true;
        float buyTime = 20f;
        try { if (FindCvar("mp_buytime") is { } c && ReadCvar(c) is { } v) buyTime = (float)v; }
        catch { /* default above */ }
        return Server.CurrentTime - _roundLiveAt <= buyTime;
    }

    private string CancelOrders(CCSPlayerController caller)
    {
        bool isCt = caller.Team == CsTeam.CounterTerrorist;
        if (OrderBlocked(isCt) is { } blocked) return blocked;
        int i = SideIndex(isCt);
        bool changedTactic = _orders[i] is { } order && OrderTactic(order, isCt) != null;
        _orders[i] = _queuedOrders[i] = null;
        _queuedBuys[i] = default;
        ClearOrderEffects(isCt, "order cancelled");
        if (IsFreeze && changedTactic)
        {
            var info = DescribeTeam(AliveBots(isCt));
            SwitchTactic(isCt, PickTactic(Server.MapName, info.Key ?? info.Avg.Id, isCt ? "CT" : "T", isCt ? CtTactics : TTactics, info.Avg.BanditExploration), learn: false);
        }
        return "bots call their own rounds again";
    }

    // ==================================================================
    // Input: chat, pings, radio
    // ==================================================================

    private void Tell(CCSPlayerController? player, string message)
    {
        if (player == null) { Log(message); return; }
        if (player.IsValid) player.PrintToChat($" {ChatColors.Green}[HumanBots]{ChatColors.Default} {Localize(player, message)}");
    }

    private static bool IsLivingHuman(CCSPlayerController? p) =>
        p != null && p.IsValid && !p.IsBot && !p.IsHLTV && p.PawnIsAlive && p.Team is (CsTeam.Terrorist or CsTeam.CounterTerrorist);

    private HookResult OnSay(CCSPlayerController? player, CommandInfo cmd)
    {
        if (player != null && (!player.IsValid || player.IsBot)) return HookResult.Continue;
        string text = (cmd.ArgCount == 2 ? cmd.GetArg(1) : cmd.ArgString).Trim().Trim('"').Trim();
        if (text.Length is < 2 or > 80) return HookResult.Continue;
        bool isTeamChat = cmd.GetArg(0).Equals("say_team", StringComparison.OrdinalIgnoreCase);
        // Natural first-person team-chat position claims ("i go b", "playing mid", "ich geh a") work without '!'.
        if (text[0] != '!')
        {
            if (isTeamChat && IsLivingHuman(player) && PositionRules.ParseNaturalClaim(text) is { } claim)
            {
                try { Tell(player, ClaimHumanPosition(player!, claim.Zone, claim.Sticky)); }
                catch (Exception ex) { Log($"WARNING natural claim failed: {ex.Message}"); }
            }
            return HookResult.Continue;
        }
        try
        {
            if (!HandleChatCommand(player, text[1..])) return HookResult.Continue;
        }
        catch (Exception ex)
        {
            Log($"WARNING chat command failed: {ex.Message}");
            return HookResult.Continue;
        }
        // Orders typed into all-chat are swallowed, so the enemy team cannot read them.
        return !isTeamChat ? HookResult.Handled : HookResult.Continue;
    }

    // Returns false for text that is not a HumanBots command.
    private bool HandleChatCommand(CCSPlayerController? player, string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        string name = parts[0].ToLowerInvariant();
        string? arg = parts.Length > 1 ? parts[1] : null;
        void Reply(string s) => Tell(player, s.StartsWith("[HumanBots] ", StringComparison.Ordinal) ? s["[HumanBots] ".Length..] : s);

        switch (name)
        {
            case "bots" or "help":
                PrintHelp(player);
                return true;
            case "roster":
                foreach (var line in RosterLines()) Tell(player, line);
                return true;
            case "rank" or "preset" or "aimfeel" or "chat" or "voice" or "allchat" or "comms" or "temper" or "botlang":
                if (!HasConfigRights(player))
                {
                    Reply($"!{name}: @css/root admin or offline LAN host only");
                    return true;
                }
                switch (name)
                {
                    case "rank": SetGlobalRank(arg, Reply); break;
                    case "preset": ApplyPreset(arg, Reply); break;
                    case "aimfeel": SetAimFeel(arg, Reply); break;
                    case "chat": SetChatLevel(arg, Reply); break;
                    case "voice": SetVoice(arg, Reply); break;
                    case "comms": SetComms(arg, Reply); break;
                    case "temper": SetTemper(arg, Reply); break;
                    case "botlang": SetLanguage(arg, Reply); break;
                    default: SetAllChat(arg, Reply); break;
                }
                return true;
            case "a" or "b" or "mid" or "fake" or "split" or "rush" or "default" or "eco" or "force" or "save" or "drop" or "auto"
                or "play" or "hold" or "pos" or "im" or "flash" or "smoke":
                if (!IsLivingHuman(player))
                {
                    Reply("team orders need a living player on T or CT");
                    return true;
                }
                if (HandleOrderCommand(player!, name, arg, parts.Length > 2 ? parts[2] : null) is { } answer) Reply(answer);
                return true;
            case "coach":
                SetCoachMode(player, arg);
                return true;
            case "review":
                PrintCoachReview(player);
                return true;
            case "drill":
                HandleDrillCommand(player, arg, parts.Length > 2 ? parts[2] : null);
                return true;
            default:
                return false;
        }
    }

    private string? HandleOrderCommand(CCSPlayerController player, string name, string? arg, string? arg2 = null)
    {
        string site = arg?.ToUpperInvariant() is "A" or "B" ? arg.ToUpperInvariant() : "";
        return name switch
        {
            "a" or "b" => GiveOrder(player, OrderKind.Site, name.ToUpperInvariant(), soft: false),
            "mid" => GiveOrder(player, OrderKind.Site, "Mid", soft: false),
            "rush" when site.Length == 0 => "usage: !rush a|b",
            "rush" => GiveOrder(player, OrderKind.Site, site, soft: false),
            "default" => GiveOrder(player, OrderKind.Hold, "", soft: false),
            "fake" or "split" when site.Length == 0 => $"usage: !{name} a|b",
            "fake" => GiveOrder(player, OrderKind.Fake, site, soft: false),
            "split" => GiveOrder(player, OrderKind.Split, site, soft: false),
            "play" or "hold" or "pos" or "im" when arg?.Equals("clear", StringComparison.OrdinalIgnoreCase) == true => ClearMyClaim(player),
            "play" or "hold" or "pos" or "im" when arg == null => "usage: !play a|b|mid [match|clear]",
            "play" or "hold" or "pos" or "im" => ClaimHumanPosition(player, arg!, arg2?.Equals("match", StringComparison.OrdinalIgnoreCase) == true),
            "flash" or "smoke" => RequestTeamUtility(player, name),
            "eco" => GiveBuyOrder(player, BuyOverride.Eco),
            "force" => GiveBuyOrder(player, BuyOverride.Force),
            "save" => GiveBuyOrder(player, BuyOverride.Save),
            "drop" => DropForHuman(player),
            _ => CancelOrders(player)
        };
    }

    private string ClearMyClaim(CCSPlayerController player)
    {
        if (player.UserId is { } uid)
        {
            _humanClaims.Remove(uid);
            _humanLastCtZone.Remove(uid);
        }
        return "position claim cleared";
    }

    private void PrintHelp(CCSPlayerController? player)
    {
        Tell(player, "orders: !a !b !mid !rush a|b !default | !fake a|b !split a|b | !flash !smoke | !eco !force !save | !drop | !auto");
        Tell(player, "position & trainer: !play a|b|mid [match|clear] (or team-chat 'i go b') | !coach on|brief|off | !review | !drill peek|trade|retake|clutch|util|eco|hold|off");
        Tell(player, $"match (host/admin): !preset {string.Join("|", Presets.Keys)} | !rank <id|off>");
        Tell(player, "match (host/admin): !aimfeel 0.5..1.5 | !chat 0|1|2 | !voice 0|1 | !allchat 0|1 | !comms rank|full");
        Tell(player, "info: !roster | !bots | !botlang <auto|code>");
    }

    private HookResult OnPlayerPing(EventPlayerPing e, GameEventInfo info)
    {
        var p = e.Userid;
        if (!IsEnabled || _round.Count == 0 || !IsLivingHuman(p)) return HookResult.Continue;
        bool isCt = p!.Team == CsTeam.CounterTerrorist;
        float now = Server.CurrentTime;
        int i = SideIndex(isCt);
        if (now - _lastPingAt[i] < 1.5f) return HookResult.Continue;
        _lastPingAt[i] = now;

        var pos = new Vector3(e.X, e.Y, e.Z);
        // Every ping makes nearby bots look there; an urgent one reaches the whole team.
        AddThreat(new Threat(pos, now, e.Urgent ? 3500f : 1500f, e.Urgent ? 1.1f : 0.8f, !isCt, -1, -1));
        string site = SiteNear(pos, PingSiteRange);
        if (site.Length > 0) GiveOrder(p, OrderKind.Site, site, soft: true);
        return HookResult.Continue;
    }

    private HookResult OnRadioCommand(CCSPlayerController? player, CommandInfo cmd)
    {
        if (!IsEnabled || !IsLivingHuman(player)) return HookResult.Continue;
        try
        {
            switch (ParseRadio(cmd.GetArg(0), cmd.ArgCount >= 2 ? cmd.GetArg(1) : ""))
            {
                case RadioIntent.SiteA: GiveOrder(player!, OrderKind.Site, "A", soft: true); break;
                case RadioIntent.SiteB: GiveOrder(player!, OrderKind.Site, "B", soft: true); break;
                case RadioIntent.Hold: GiveOrder(player!, OrderKind.Hold, "", soft: true); break;
                case RadioIntent.Follow: GiveOrder(player!, OrderKind.Follow, "", soft: true); break;
                case RadioIntent.Fallback: GiveOrder(player!, OrderKind.Fallback, "", soft: true); break;
                case RadioIntent.Drop: Tell(player, DropForHuman(player!)); break;
                case RadioIntent.Eco: Tell(player, GiveBuyOrder(player!, BuyOverride.Eco)); break;
                case RadioIntent.Force: Tell(player, GiveBuyOrder(player!, BuyOverride.Force)); break;
            }
        }
        catch (Exception ex) { Log($"WARNING radio order failed: {ex.Message}"); }
        return HookResult.Continue; // the engine still plays the radio line
    }

    // Radio menus carry their meaning in the command name, chat wheel lines in the first argument
    // (e.g. "Radio.HoldPosition"). Unknown lines have no intent.
    private static RadioIntent ParseRadio(string command, string argument)
    {
        bool wrapper = command.StartsWith("radio", StringComparison.OrdinalIgnoreCase) || command.StartsWith("player", StringComparison.OrdinalIgnoreCase);
        string raw = wrapper ? argument : command;
        string key = new(raw.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        foreach (var prefix in new[] { "chatwheel", "radio", "cw" })
            if (key.StartsWith(prefix, StringComparison.Ordinal)) key = key[prefix.Length..];
        return key switch
        {
            "goa" or "gotoa" or "attacka" or "sitea" or "pingsitea" or "bombsitea" or "gotobombsitea" or "letsgoa" => RadioIntent.SiteA,
            "gob" or "gotob" or "attackb" or "siteb" or "pingsiteb" or "bombsiteb" or "gotobombsiteb" or "letsgob" => RadioIntent.SiteB,
            "holdpos" or "holdposition" or "holdthisposition" or "hold" => RadioIntent.Hold,
            "followme" or "follow" or "regroup" or "sticktog" or "sticktogether" or "sticktogetherteam" => RadioIntent.Follow,
            "fallback" or "teamfallback" => RadioIntent.Fallback,
            "needdrop" or "requestweapon" or "requestdrop" => RadioIntent.Drop,
            "ecoround" or "requestecoround" or "eco" => RadioIntent.Eco,
            "spendround" or "requestspend" or "forcebuy" => RadioIntent.Force,
            _ => RadioIntent.None
        };
    }

    // ==================================================================
    // Optional external IGL (JSON files, off by default)
    // ==================================================================

    private const double IglOrderMaxAge = 15.0;
    private const int IglOrderMaxBytes = 16 * 1024;

    private bool _iglExternal;
    private CssTimer? _iglTimer;
    private string? _iglPendingState;
    private double _iglStateAt;
    private double _iglLastOrderAt;
    private DateTime _iglOrderFileTime;
    private string _iglRoundId = "";
    private bool _iglFirstKillSent;
    private readonly List<string> _roundHistory = new();

    private string IglStatePath => Path.Combine(ModuleDirectory, "igl_state.json");
    private string IglOrderPath => Path.Combine(ModuleDirectory, "igl_order.json");
    private static double UnixNow => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    [ConsoleCommand("humanbots_igl_mode", "Macro caller: humanbots_igl_mode rules (built-in) | external (igl_state.json / igl_order.json)")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdIglMode(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        if (cmd.ArgCount >= 2)
        {
            var arg = cmd.GetArg(1).Trim().ToLowerInvariant();
            if (arg is not ("rules" or "external")) { Answer(cmd, "Usage: humanbots_igl_mode rules|external"); return; }
            _iglExternal = arg == "external";
            if (!_iglExternal) StopIglPolling();
            else if (IsEnabled && _round.Count > 0) PublishIglState(_roundLiveAt > 0f ? "live" : "freeze");
        }
        Answer(cmd, $"[HumanBots] igl_mode={(_iglExternal ? "external" : "rules")}");
    }

    private void StopIglPolling()
    {
        _iglTimer?.Kill();
        _iglTimer = null;
        _iglPendingState = null;
        _iglFirstKillSent = false;
    }

    private void IglFirstKill()
    {
        if (!_iglExternal || _iglFirstKillSent || _roundLiveAt <= 0f) return;
        _iglFirstKillSent = true;
        // Next frame: the victim still counts as alive inside the death event.
        int gen = _roundGen;
        Server.NextFrame(() => { if (gen == _roundGen) PublishIglState("first_kill"); });
    }

    // Contains only what both teams could know. Money is the observable estimate for both sides, because
    // one file serves both and must not hand one side the real accounts of the other.
    private void PublishIglState(string trigger)
    {
        if (!_iglExternal || !IsEnabled) return;
        try
        {
            int tAlive = 0, ctAlive = 0;
            foreach (var p in Utilities.GetPlayers())
            {
                if (p == null || !p.IsValid || p.IsHLTV || !p.PawnIsAlive) continue;
                if (p.Team == CsTeam.Terrorist) tAlive++;
                else if (p.Team == CsTeam.CounterTerrorist) ctAlive++;
            }
            int tScore = 0, ctScore = 0;
            foreach (var team in Utilities.FindAllEntitiesByDesignerName<CCSTeam>("cs_team_manager"))
            {
                if (team.TeamNum == (byte)CsTeam.Terrorist) tScore = team.Score;
                else if (team.TeamNum == (byte)CsTeam.CounterTerrorist) ctScore = team.Score;
            }
            var sides = new List<string>();
            if (HasBots(isCt: false)) sides.Add("T");
            if (HasBots(isCt: true)) sides.Add("CT");
            if (sides.Count == 0) return;

            float now = Server.CurrentTime;
            double stamp = UnixNow;
            _iglRoundId = $"{Server.MapName}-{_roundNo}-{(long)(stamp * 1000)}";
            Dictionary<string, object?> SideInfo(bool ct) => new()
            {
                ["score"] = ct ? ctScore : tScore,
                ["alive"] = ct ? ctAlive : tAlive,
                ["est_avg_money"] = _econ.EstimatedMoney(ct),
                ["est_buy"] = _econ.Expected(ct).ToString().ToLowerInvariant(),
                ["loss_streak_bonus_level"] = _econ.LossCount(ct)
            };
            var state = new Dictionary<string, object?>
            {
                ["version"] = 1,
                ["round"] = _roundNo,
                ["round_id"] = _iglRoundId,
                ["generated_at"] = Math.Round(stamp, 2),
                ["trigger"] = trigger,
                ["phase"] = _bombPlanted ? "post_plant" : _roundLiveAt > 0f ? "live" : "freeze",
                ["map"] = Server.MapName,
                ["sides"] = sides,
                ["time_left"] = (int)(_bombPlanted ? C4TimeLeft(now) : RoundTimeLeft(now)),
                ["bomb"] = new Dictionary<string, object?> { ["planted"] = _bombPlanted, ["site"] = _plantedSite },
                ["teams"] = new Dictionary<string, object?> { ["T"] = SideInfo(ct: false), ["CT"] = SideInfo(ct: true) },
                ["recent_rounds"] = _roundHistory.ToArray()
            };
            _iglStateAt = stamp;
            _iglPendingState = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
            FlushIglState();
        }
        catch (Exception ex) { WarnApi("igl_state.json", -1, ex); }

        if (_iglTimer != null) return;
        int gen = _roundGen;
        _iglTimer = AddTimer(0.5f, () =>
        {
            if (gen != _roundGen || !_iglExternal || !IsEnabled) return;
            FlushIglState();
            Measured(nameof(PollIglOrder), PollIglOrder);
        }, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
    }

    // A reader can block the rename for a moment; the poll timer then tries again.
    private void FlushIglState()
    {
        if (_iglPendingState is not { } json) return;
        string tmp = IglStatePath + ".tmp";
        try
        {
            File.WriteAllText(tmp, json);
            File.Move(tmp, IglStatePath, overwrite: true);
            _iglPendingState = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { WarnApi("igl_state.json write", -1, ex); }
    }

    // A missing, stale or invalid order changes nothing: the built-in tactic is already running.
    private void PollIglOrder()
    {
        try
        {
            var file = new FileInfo(IglOrderPath);
            if (!file.Exists || file.LastWriteTimeUtc == _iglOrderFileTime || file.Length is 0 or > IglOrderMaxBytes) return;
            var stampBefore = file.LastWriteTimeUtc;
            string json;
            using (var stream = new FileStream(IglOrderPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream)) json = reader.ReadToEnd();
            _iglOrderFileTime = stampBefore;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !IsFreshIglOrder(root, UnixNow, out double at)) return;
            _iglLastOrderAt = at;
            if (root.TryGetProperty("teams", out var teams) && teams.ValueKind == JsonValueKind.Object)
            {
                if (teams.TryGetProperty("T", out var t)) ApplyIglOrder(t, isCt: false);
                if (teams.TryGetProperty("CT", out var ct)) ApplyIglOrder(ct, isCt: true);
            }
            else if (JsonText(root, "side") is "T" or "CT") ApplyIglOrder(root, JsonText(root, "side") == "CT");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* being written right now, next poll */ }
        catch (Exception ex) { WarnApi("igl_order.json", -1, ex); }
    }

    private bool IsFreshIglOrder(JsonElement root, double now, out double at)
    {
        at = 0;
        if (!root.TryGetProperty("round", out var r) || r.ValueKind != JsonValueKind.Number || !r.TryGetInt32(out int round) || round != _roundNo) return false;
        if (JsonText(root, "round_id") is { Length: > 0 } id && id != _iglRoundId) return false;
        string stampName = root.TryGetProperty("generated_at", out _) ? "generated_at" : "timestamp";
        if (!root.TryGetProperty(stampName, out var g) || g.ValueKind != JsonValueKind.Number || !g.TryGetDouble(out at)) return false;
        // Orders must answer the latest state file, not an earlier phase of the round or an older match.
        return now - at is > -3.0 and < IglOrderMaxAge && at >= _iglStateAt - 0.1 && at > _iglLastOrderAt;
    }

    private static string? JsonText(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private void ApplyIglOrder(JsonElement e, bool isCt)
    {
        if (e.ValueKind != JsonValueKind.Object || _api == null || _round.Count == 0 || !HasBots(isCt)) return;
        int i = SideIndex(isCt);
        string side = isCt ? "CT" : "T";
        bool humanLeads = _orders[i]?.UserId != null;
        string tactic = JsonText(e, "tactic") ?? "";
        string buy = (JsonText(e, "buy") ?? "auto").ToLowerInvariant();
        string site = JsonText(e, "site")?.ToUpperInvariant() switch { "A" => "A", "B" => "B", "MID" => "Mid", _ => "" };
        bool freeze = IsFreeze;

        if (!humanLeads && !_bombPlanted)
        {
            string current = isCt ? _curCtTactic : _curTTactic;
            if ((isCt ? CtTactics : TTactics).Contains(tactic) && tactic != current) SwitchTactic(isCt, tactic, learn: freeze);
            else tactic = current;
            if (site.Length > 0)
            {
                ClearOrderEffects(isCt, "igl order");
                _orders[i] = new TeamOrder { Kind = OrderKind.Site, Site = site, By = "IGL", At = Server.CurrentTime, Soft = true };
                ActivateOrder(isCt);
            }
        }
        else tactic = "-";

        if (freeze && Enum.TryParse<BuyOverride>(buy, ignoreCase: true, out var buyOverride) && buyOverride != BuyOverride.Auto && Enum.IsDefined(buyOverride))
            ReplanBuys(isCt, buyOverride);

        string callout = CleanCallout(JsonText(e, "callout"));
        if (callout.Length > 0 && !humanLeads) TeamCall(AliveBots(isCt), callout, ChatPriority.High);
        Log($"igl [{side}] tactic={tactic} site={(site.Length > 0 ? site : "-")} buy={(freeze ? buy : "-")}");
    }

    // Printable ASCII only: no chat color codes, quotes or command separators from a language model.
    private static string CleanCallout(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string clean = new(text.Where(c => c is >= ' ' and <= '~' && c is not ('"' or ';' or '\\' or '{' or '}')).Take(64).ToArray());
        return clean.Trim();
    }

    private void RememberRound(bool tWon)
    {
        _roundHistory.Add($"R{_roundNo}: {(tWon ? "T" : "CT")} won{(_bombPlanted ? $", planted {(_plantedSite.Length > 0 ? _plantedSite : "?")}" : "")}");
        if (_roundHistory.Count > 6) _roundHistory.RemoveAt(0);
    }

    // ==================================================================
    // Permissions
    // ==================================================================

    private static bool HasConfigRights(CCSPlayerController? caller)
    {
        if (caller == null) return true; // dedicated server console, RCON, cfg exec
        if (AdminManager.PlayerHasPermissions(caller, "@css/root")) return true;
        // Offline / LAN listen-server host can run commands from the in-game console. Slot 0 alone is not
        // enough: on a dedicated LAN server it belongs to the first remote player, so the address must be local too.
        bool isLan = ConVar<bool>.Find("sv_lan")?.Value == true;
        return isLan && !caller.IsBot && caller.Slot == 0 && IsLoopback(caller.IpAddress);
    }
}
