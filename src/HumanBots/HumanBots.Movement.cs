using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using CssTimer = CounterStrikeSharp.API.Modules.Timers.Timer;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

// What one side really intends to do this round. The same data drives the calls and the walking goals,
// so a bot never announces a site the team does not go to.
internal sealed class SidePlan
{
        public bool Announced;
    public string Tactic = "";
    public string Site = "";      // where the hit or the stack goes, "" = not decided yet
    public string Fake = "";      // site that only gets noise
    public float GoAt;            // game time of the hit, 0 = no staging
    public bool Gone;             // the hit was called or the team simply goes
    public bool Switched;         // the site was changed once after bad news
    public bool RotateCalled;     // CT: one coordinated rotation per round
    public readonly HashSet<int> AtSite = new();
    public readonly HashSet<int> AtFake = new();
}

internal enum NavMode { None, Stage, Go, Tether }

// Walking goal of one bot. Native combat always wins: the goal pauses while the bot sees somebody or gets shot.
internal sealed class BotNavState
{
    public NavMode Mode;
    public Vector3 Goal;
    public string Site = "";
    public float StopAt;          // straight distance to the goal at which the bot stages or is handed back
    public int Route = 1;         // BotNav route type: 0 default, 1 fastest, 2 safest, 3 retreat
    public bool Issued;
    public bool Holding;
    public float ResumeAt;
    public float ProgressAt;
    public float BestDistance = float.MaxValue;
    public float DelayUntil;
}

internal readonly record struct Belief(Vector3 Pos, float At, bool Seen);

public sealed partial class HumanBotsPlugin
{
    private const float NavTickInterval = 0.1f;
    private const float SiteZone = 950f;
    private const float BeliefMemory = 6f;

    private readonly SidePlan[] _plans = [new(), new()];
    private readonly Dictionary<int, BotNavState> _nav = new();
    // What a team knows about living enemies. [T, CT], key = enemy slot.
    private readonly Dictionary<int, Belief>[] _beliefs = [new(), new()];
    private readonly HashSet<(int Side, string Place)> _countCalled = new();
    private readonly int[,] _siteStreak = new int[2, 2]; // rounds in a row on [side, site]
    private CssTimer? _navTimer;
    private bool? _hasNav;
    private int _navGoals, _navStuck;

    // BotNav (separate AGPL plugin) offers CCSBot::MoveTo as server commands. Without it the bots keep their native goals
    // and the calls fall back to lines that do not name a site.
    private bool HasNav => _hasNav ??= File.Exists(Path.Combine(ModuleDirectory, "..", "BotNav", "BotNav.dll"));

    private SidePlan PlanOf(bool isCt) => _plans[SideIndex(isCt)];
    private string? PlanSite(bool isCt) => PlanOf(isCt).Site is { Length: > 0 } s ? s : null;
    private string? PlanFake(bool isCt) => PlanOf(isCt).Fake is { Length: > 0 } s ? s : null;

    // ==================================================================
    // Choosing a site
    // ==================================================================

    private void ResetPlans()
    {
        _navTimer?.Kill();
        _navTimer = null;
        if (_nav.Values.Any(n => n.Issued)) Server.ExecuteCommand("bot_nav_release all");
        _nav.Clear();
        _beliefs[0].Clear();
        _beliefs[1].Clear();
        _countCalled.Clear();
        _plans[0] = new SidePlan();
        _plans[1] = new SidePlan();
    }

    // Random, but nobody hits the same site five times in a row.
    private string PickSite(int side)
    {
        double a = 0.5 - 0.15 * _siteStreak[side, 0] + 0.15 * _siteStreak[side, 1];
        int i = _rng.NextDouble() < Math.Clamp(a, 0.12, 0.88) ? 0 : 1;
        _siteStreak[side, i]++;
        _siteStreak[side, 1 - i] = 0;
        return i == 0 ? "A" : "B";
    }

    // Called at round start and whenever a human order changes the tactic. wanted = site from an order.
    private void MakePlan(bool isCt, string tactic, string? fun, string? wanted = null)
    {
        int side = SideIndex(isCt);
        var plan = _plans[side] = new SidePlan { Tactic = fun ?? tactic };
        if (!HasNav || SiteCenter("A") == null || SiteCenter("B") == null) return;
        if (wanted is not ("A" or "B")) wanted = null;
        if (isCt)
        {
            if (fun == null && tactic == "Gamble_Stack") plan.Site = wanted ?? PickSite(side);
            else if (wanted != null) plan.Site = wanted;
            return;
        }
        if (fun == "Fun_P90_Rush") { plan.Site = wanted ?? PickSite(side); plan.Gone = true; return; }
        if (fun != null || (tactic == "Default" && wanted == null)) return; // decided by the mid-round call
        plan.Site = wanted ?? PickSite(side);
        if (tactic == "Fake_Hit") plan.Fake = OtherSite(plan.Site);
        if (_roundLiveAt > 0f) ScheduleHit(plan, Server.CurrentTime);
    }

    private void ScheduleHit(SidePlan plan, float from)
    {
        plan.GoAt = plan.Tactic switch
        {
            "Default" => from + Between(28, 42),
            "Fast_Exec" => from + Between(11, 15),
            "Slow_Contact" => from + Between(26, 36),
            "Split_Mid" => from + Between(15, 21),
            "Fake_Hit" => from + Between(17, 25),
            "Lurk_Split" => from + Between(20, 28),
            "Late_Exec" => from + Between(40, 46),
            _ => 0f
        };
        plan.Gone = plan.GoAt <= 0f;
        if (plan.Tactic == "Fake_Hit") _fakeHitPivotAt = plan.GoAt;
    }

    // ==================================================================
    // Handing out goals
    // ==================================================================

    private void StartMovement()
    {
        if (!HasNav) return;
        float now = Server.CurrentTime;
        ScheduleHit(_plans[0], now);
        AssignGoals(isCt: false);
        AssignGoals(isCt: true);
        int gen = _roundGen;
        _navTimer?.Kill();
        _navTimer = AddTimer(NavTickInterval, () => { if (gen == _roundGen) OnNavTick(); }, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
    }

    private static bool CarriesBomb(CCSPlayerController p) => CommHasWeapon(p, "c4");

    private void AssignGoals(bool isCt)
    {
        if (!HasNav || _roundLiveAt <= 0f || _bombPlanted) return;
        var plan = PlanOf(isCt);
        // Ego players join about every second call, like in a real lobby.
        var team = AliveBots(isCt).Where(b => _round.TryGetValue(b.Slot, out var s)
            && (!s.Pers.IgnoresTeamCalls || CarriesBomb(b) || _rng.NextDouble() < 0.5)).ToList();
        if (team.Count == 0) return;

        if (isCt)
        {
            if (plan.Site.Length == 0 || SiteCenter(plan.Site) is not { } c) return;
            int stack = Math.Min(4, Math.Max(1, AliveBots(true).Count - 1));
            foreach (var b in team.OrderBy(b => PositionOf(b) is { } p ? Vector3.Distance(p, c) : 9999f).Take(stack))
                SetGoal(b.Slot, plan.Site, NavMode.Tether, Between(260, 620), 1);
            return;
        }

        if (plan.Site.Length == 0)
        {
            if (plan.Tactic != "Default") return; // fun strats keep their native chaos
            // A real default: two lean towards A, two towards B, the fifth plays on his own. The call comes later.
            for (int i = 0; i < Math.Min(4, team.Count); i++) SetGoal(team[i].Slot, i % 2 == 0 ? "A" : "B", NavMode.Stage, Between(1500, 2300), i < 2 ? 1 : 2);
            return;
        }

        int n = 0;
        foreach (var b in team)
        {
            var st = _round[b.Slot];
            bool carrier = CarriesBomb(b);
            if (st.IsDecoy && !carrier && plan.Fake.Length > 0) SetGoal(b.Slot, plan.Fake, NavMode.Stage, Between(650, 1050), 1);
            else if (st.IsLurkSplit && !carrier) SetGoal(b.Slot, OtherSite(plan.Site), NavMode.Stage, Between(1000, 1500), 2);
            else
            {
                int route = plan.Tactic == "Split_Mid" ? (n % 2 == 0 ? 1 : 2) : 1;
                SetGoal(b.Slot, plan.Site, plan.Gone ? NavMode.Go : NavMode.Stage, plan.Gone ? Between(180, 420) : Between(1350, 2050), route);
                if (plan.Gone && carrier) _nav[b.Slot].DelayUntil = Server.CurrentTime + Between(0.8, 1.6); // never the first one in
                n++;
            }
        }
    }

    private void SetGoal(int slot, string site, NavMode mode, float stopAt, int route)
    {
        if (!HasNav || SiteCenter(site) is not { } goal) return;
        // Staging never happens closer to the own spawn than 60% of the way, also on small maps.
        if (mode == NavMode.Stage && Utilities.GetPlayerFromSlot(slot) is { } p && _cr.Spawn[p.Team == CsTeam.CounterTerrorist ? 1 : 0] is { } spawn)
            stopAt = Math.Min(stopAt, 0.6f * Vector3.Distance(spawn, goal));
        if (_nav.TryGetValue(slot, out var old) && old.Issued) Release(slot, old);
        _nav[slot] = new BotNavState { Mode = mode, Goal = goal, Site = site, StopAt = stopAt, Route = route, ProgressAt = Server.CurrentTime };
        _navGoals++;
    }

    private static void Release(int slot, BotNavState nav)
    {
        if (!nav.Issued) return;
        nav.Issued = nav.Holding = false;
        Server.ExecuteCommand($"bot_nav_release {slot}");
    }

    private void DropGoal(int slot)
    {
        if (!_nav.Remove(slot, out var nav)) return;
        Release(slot, nav);
    }

    private void DropGoals(bool isCt)
    {
        foreach (int slot in _nav.Keys.Where(s => _round.TryGetValue(s, out var st) && st.IsCt == isCt).ToList()) DropGoal(slot);
    }

    private void OnNavTick()
    {
        foreach (int slot in _round.Keys)
            if (Utilities.GetPlayerFromSlot(slot) is { IsValid: true, IsBot: true, PawnIsAlive: true } seer && seer.PlayerPawn.Value?.Bot is { } brain) NoteSight(seer, brain);
        if (_nav.Count == 0 || _round.Count == 0) return;
        float now = Server.CurrentTime;
        foreach (int slot in _nav.Keys.ToList())
        {
            var nav = _nav[slot];
            var bot = Utilities.GetPlayerFromSlot(slot);
            if (bot is not { IsValid: true, IsBot: true, PawnIsAlive: true } || bot.HasBeenControlledByPlayerThisRound
                || !_round.TryGetValue(slot, out var st) || PositionOf(bot) is not { } pos) { DropGoal(slot); continue; }

            // A fight, a hold or an objective always wins over the walking goal.
            bool fighting = bot.PlayerPawn.Value?.Bot?.IsEnemyVisible == true || now - st.LastHurtAt < 1.5f || now - st.LastShotAt < 1.0f;
            if (fighting || st.Hold != HoldKind.None)
            {
                Release(slot, nav);
                nav.ResumeAt = now + Between(1.8, 3.2);
                nav.ProgressAt = nav.ResumeAt;
                continue;
            }
            if (now < nav.ResumeAt || now < nav.DelayUntil) { nav.ProgressAt = now; continue; }

            float dist = Vector3.Distance(pos, nav.Goal);
            if (nav.Mode == NavMode.Go && !st.IsCt && bot.PlayerPawn.Value?.InBombZone == true && CarriesBomb(bot)) { DropGoal(slot); continue; }
            if (nav.Mode == NavMode.Tether)
            {
                // Arrived: the native AI picks the angle. Only pulled back when it wanders off to the other site.
                if (nav.Issued && dist <= nav.StopAt) Release(slot, nav);
                else if (!nav.Issued && dist > Math.Max(1300f, nav.StopAt * 2f)) Issue(slot, nav);
                nav.ProgressAt = now;
                continue;
            }
            if (dist <= nav.StopAt)
            {
                if (nav.Mode == NavMode.Go) { DropGoal(slot); continue; }
                if (!nav.Holding)
                {
                    nav.Issued = nav.Holding = true;
                    Server.ExecuteCommand($"bot_nav_hold {slot}");
                }
                continue;
            }
            if (nav.Holding && dist > nav.StopAt + 250f) nav.Holding = nav.Issued = false;
            if (nav.Holding) continue;
            if (dist < nav.BestDistance - 60f) { nav.BestDistance = dist; nav.ProgressAt = now; }
            else if (now - nav.ProgressAt > 14f)
            {
                _navStuck++;
                DropGoal(slot);
                continue;
            }
            if (!nav.Issued) Issue(slot, nav);
        }
    }

    // Whole numbers only: BotNav parses with the system culture, where "12.5" may mean 125.
    private static void Issue(int slot, BotNavState nav)
    {
        nav.Issued = true;
        Server.ExecuteCommand(string.Create(CultureInfo.InvariantCulture,
            $"bot_nav_setgoal {slot} {(int)nav.Goal.X} {(int)nav.Goal.Y} {(int)nav.Goal.Z} {nav.Route}"));
    }

    // ==================================================================
    // Running the plan
    // ==================================================================

    // From the 0.4 s monitor.
    private void UpdatePlans(List<Unit> units, float now)
    {
        UpdateBeliefs(units, now);
        foreach (var u in units)
        {
            var plan = PlanOf(u.IsCt);
            if (plan.Site.Length > 0 && SiteCenter(plan.Site) is { } c && Vector3.Distance(u.Pos, c) < SiteZone) plan.AtSite.Add(u.Slot);
            if (plan.Fake.Length > 0 && SiteCenter(plan.Fake) is { } f && Vector3.Distance(u.Pos, f) < SiteZone + 250f) plan.AtFake.Add(u.Slot);
        }
        if (!HasNav || _bombPlanted || _roundLiveAt <= 0f) return;
        // A rush starts at once, so a missed opening call is made up for on the way.
        if (_plans[0] is { Gone: true, Announced: false, Site.Length: > 0 } rush && now - _roundLiveAt is > 0.6f and < 8f)
        {
            rush.Announced = true;
            CommsPlanCall(isCt: false, "mid.exec_now", rush);
        }
        RunAttack(units, now);
        ConsiderCtRotation(units, now);
        FetchDroppedBomb(units);
    }

    private void RunAttack(List<Unit> units, float now)
    {
        var plan = _plans[0];
        if (plan.Gone || plan.GoAt <= 0f) return;
        bool enoughSet = plan.Tactic is "Fast_Exec" or "Split_Mid"
            && _nav.Count(n => n.Value.Holding && _round.TryGetValue(n.Key, out var s) && !s.IsCt) >= Math.Max(2, units.Count(u => !u.IsCt) - 1);
        if (now < plan.GoAt && !enoughSet && RoundTimeLeft(now) > 32f) return;

        if (plan.Site.Length == 0)
        {
            // The mid-round call goes where fewer enemies are known; without information it is a coin flip.
            int a = KnownAt(false, "A", now), b = KnownAt(false, "B", now);
            plan.Site = a == b ? PickSite(0) : a < b ? "A" : "B";
            CommsPlanCall(isCt: false, "mid.site_call", plan);
        }
        else if (!plan.Switched && plan.Fake.Length == 0 && _tTier >= RankTier.Mid && RoundTimeLeft(now) > 45f && KnownAt(false, plan.Site, now) >= 3)
        {
            SwitchSite(plan, now, Between(6, 9));
            return;
        }
        else if (plan.Tactic == "Fake_Hit") CommsPlanCall(isCt: false, "mid.fake_pivot", plan);
        else if (plan.Tactic != "Aggro_Rush") CommsPlanCall(isCt: false, "mid.exec_now", plan);

        plan.Gone = true;
        foreach (var u in units)
        {
            if (u.IsCt || !_round.TryGetValue(u.Slot, out var st) || !u.Ctrl.IsBot) continue;
            if (st.IsLurkSplit) continue; // he stays behind the rotation
            bool follows = !st.Pers.IgnoresTeamCalls || CarriesBomb(u.Ctrl) || _rng.NextDouble() < 0.5;
            if (!follows) { DropGoal(u.Slot); continue; }
            int route = plan.Tactic == "Split_Mid" && _nav.TryGetValue(u.Slot, out var old) ? old.Route : 1;
            SetGoal(u.Slot, plan.Site, NavMode.Go, Between(180, 420), route);
            if (st.IsDecoy) _nav[u.Slot].DelayUntil = now + Between(3, 6); // keeps the noise up a little longer
            else if (CarriesBomb(u.Ctrl)) _nav[u.Slot].DelayUntil = now + Between(0.8, 1.6);
        }
        PlanNades(plan);
    }

    // Bad news on one site: regroup and hit the other one.
    private void SwitchSite(SidePlan plan, float now, float delay)
    {
        plan.Switched = true;
        plan.Fake = "";
        plan.Site = OtherSite(plan.Site);
        plan.GoAt = now + delay;
        plan.Gone = false;
        CommsPlanCall(isCt: false, "mid.switch_site", plan);
        AssignGoals(isCt: false);
        PlanNades(plan);
    }

    // CTs rotate on what they know. Low ranks run after two people, so a fake works better against them.
    private void ConsiderCtRotation(List<Unit> units, float now)
    {
        var plan = _plans[1];
        if (plan.RotateCalled || now - _roundLiveAt < 8f) return;
        var cts = units.Where(u => u.IsCt && u.Ctrl.IsBot && _round.ContainsKey(u.Slot)).ToList();
        if (cts.Count < 2) return;
        int needed = Math.Min(TierOf(DescribeTeam(cts.Select(u => u.Ctrl).ToList()).Avg.Elo) == RankTier.Low ? 2 : 3, Math.Max(2, units.Count - units.Count(u => u.IsCt)));
        foreach (string site in new[] { "A", "B" })
        {
            int known = KnownAt(true, site, now);
            bool bomb = SiteCenter(site) is { } c && _beliefs[1].Any(b => b.Value.Seen && now - b.Value.At < 3f && Vector3.Distance(b.Value.Pos, c) < 1700f
                && Utilities.GetPlayerFromSlot(b.Key) is { IsValid: true, PawnIsAlive: true } e && CarriesBomb(e));
            if (known < needed && !(bomb && known >= 2)) continue;
            plan.RotateCalled = true;
            plan.Site = site;
            var center = SiteCenter(site)!.Value;
            var far = cts.Where(u => Vector3.Distance(u.Pos, center) > 1500f && !_round[u.Slot].Stubborn).OrderBy(u => Vector3.Distance(u.Pos, center)).ToList();
            int go = Math.Min(far.Count, Math.Max(1, cts.Count - 1)); // one stays home
            foreach (var u in far.Take(go)) SetGoal(u.Slot, site, NavMode.Go, Between(450, 900), 1);
            if (go > 0) CommsPlanCall(isCt: true, "mid.rotate_call", plan, known);
            return;
        }
    }

    private int _fetcher = -1;

    private void FetchDroppedBomb(List<Unit> units)
    {
        if (_droppedC4 is not { } c4) { _fetcher = -1; return; }
        if (_fetcher >= 0 && units.Any(u => u.Slot == _fetcher)) return;
        var pick = units.Where(u => !u.IsCt && u.Ctrl.IsBot && _round.ContainsKey(u.Slot)).OrderBy(u => Vector3.Distance(u.Pos, c4)).Take(1).ToList();
        if (pick.Count == 0) return;
        _fetcher = pick[0].Slot;
        if (_nav.TryGetValue(_fetcher, out var old)) Release(_fetcher, old);
        _nav[_fetcher] = new BotNavState { Mode = NavMode.Go, Goal = c4, StopAt = 12f, Route = 1, ProgressAt = Server.CurrentTime };
    }

    // The new carrier takes the bomb to where the team goes.
    private void BombPickedUp(CCSPlayerController? p)
    {
        _fetcher = -1;
        if (!HasNav || p is not { IsValid: true, IsBot: true } || _bombPlanted || !_round.ContainsKey(p.Slot)) return;
        var plan = _plans[0];
        if (plan.Site.Length == 0 || _roundLiveAt <= 0f) { DropGoal(p.Slot); return; }
        SetGoal(p.Slot, plan.Site, plan.Gone ? NavMode.Go : NavMode.Stage, plan.Gone ? Between(150, 350) : Between(1350, 1900), 1);
    }

    private void RotateTo(CCSPlayerController bot, Vector3 contact)
    {
        if (!HasNav) return;
        string site = SiteNear(contact, 2600f);
        if (site.Length > 0) SetGoal(bot.Slot, site, NavMode.Go, Between(500, 950), 1);
    }

    // Human orders use the same goals as the bots' own plans.
    private void MoveForOrder(bool isCt, TeamOrder order, List<Unit> mine)
    {
        if (!HasNav || _roundLiveAt <= 0f) return;
        switch (order.Kind)
        {
            case OrderKind.Follow:
                if (order.UserId is not { } id || Utilities.GetPlayerFromUserid(id) is not { IsValid: true, PawnIsAlive: true } leader || PositionOf(leader) is not { } at) return;
                foreach (var u in mine.OrderBy(u => Vector3.Distance(u.Pos, at)).Take(3))
                {
                    DropGoal(u.Slot);
                    Server.ExecuteCommand($"bot_nav_follow {u.Slot} {leader.Slot}");
                }
                int gen = _roundGen;
                AddTimer(FollowOrderTime, () => { if (gen == _roundGen) Server.ExecuteCommand(isCt ? "bot_nav_release ct" : "bot_nav_release t"); }, TimerFlags.STOP_ON_MAPCHANGE);
                return;
            case OrderKind.Hold:
                DropGoals(isCt);
                return;
            case OrderKind.Site or OrderKind.Fake or OrderKind.Split when order.Site is "A" or "B":
                string target = order.Kind == OrderKind.Fake ? OtherSite(order.Site) : order.Site;
                var plan = PlanOf(isCt);
                if (plan.Site != target || plan.Gone == false)
                {
                    plan.Site = target;
                    plan.Fake = order.Kind == OrderKind.Fake ? order.Site : "";
                    if (order.Kind == OrderKind.Site) { plan.Gone = true; plan.GoAt = 0f; }
                    else if (plan.GoAt <= 0f || plan.Gone) ScheduleHit(plan, Server.CurrentTime);
                    AssignGoals(isCt);
                    if (!isCt) PlanNades(plan);
                }
                return;
        }
    }

    // ==================================================================
    // What the team knows
    // ==================================================================

    private void UpdateBeliefs(List<Unit> units, float now)
    {
        foreach (var e in units)
        {
            int side = e.IsCt ? SideT : SideCt; // the side that may know about e
            if (SeenByTeam(e, units)) _beliefs[side][e.Slot] = new Belief(e.Pos, now, true);
        }
        foreach (var t in _threats)
        {
            if (t.SourceSlot < 0) continue;
            int side = t.ByCt ? SideT : SideCt;
            if (now - t.At > 0.6f || _beliefs[side].TryGetValue(t.SourceSlot, out var b) && b.At >= t.At) continue;
            if (units.Any(u => u.IsCt != t.ByCt && Vector3.Distance(u.Pos, t.Pos) <= t.Radius)) _beliefs[side][t.SourceSlot] = new Belief(t.Pos, t.At, false);
        }
        for (int side = 0; side < 2; side++)
            foreach (int slot in _beliefs[side].Where(b => now - b.Value.At > BeliefMemory || units.All(u => u.Slot != b.Key)).Select(b => b.Key).ToList())
                _beliefs[side].Remove(slot);
        CallNumbers(units, now);
    }

    private static bool SeenByTeam(Unit e, List<Unit> units)
    {
        try
        {
            if (e.Ctrl.PlayerPawn.Value is not { IsValid: true } pawn) return false;
            var mask = pawn.EntitySpottedState.SpottedByMask;
            foreach (var u in units)
            {
                if (u.IsCt == e.IsCt) continue;
                int word = u.Slot / 32;
                if (word < mask.Length && (mask[word] & (1u << (u.Slot % 32))) != 0) return true;
            }
        }
        catch { }
        return false;
    }

    private int KnownAt(bool isCt, string site, float now) => SiteCenter(site) is not { } c ? 0
        : _beliefs[SideIndex(isCt)].Values.Count(b => now - b.At <= BeliefMemory && Vector3.Distance(b.Pos, c) < 1700f);

    // Distance to the nearest enemy this bot's team saw or heard within the last seconds. Never the real position of a sneaking player.
    private float NearestKnownEnemy(Unit u, float now)
    {
        float best = float.MaxValue;
        foreach (var b in _beliefs[SideIndex(u.IsCt)].Values)
            if (now - b.At <= 3f) best = Math.Min(best, Vector3.Distance(b.Pos, u.Pos));
        return best;
    }

    // "Three B, three B": once per place, as soon as two or more are seen together.
    private void CallNumbers(List<Unit> units, float now)
    {
        if (!CommActive || _bombPlanted) return;
        for (int side = 0; side < 2; side++)
        {
            var groups = units.Where(u => _beliefs[side].TryGetValue(u.Slot, out var b) && b.Seen && now - b.At < 2.5f)
                .GroupBy(u => PlaceNameOf(u.Ctrl)).Where(g => g.Key.Length > 0 && g.Count() >= 2);
            foreach (var g in groups)
            {
                if (!_countCalled.Add((side, g.Key))) continue;
                bool isCt = side == SideCt;
                int spotter = units.Where(u => u.IsCt == isCt && u.Ctrl.IsBot).Where(u => g.Any(e => CommSees(u.Ctrl, e.Ctrl))).Select(u => u.Slot).DefaultIfEmpty(-1).First();
                if (spotter < 0) continue;
                _cr.Contact[side] = true;
                Comm(new DialogueRequest("info.count", isCt) { SpeakerId = spotter, Who = Who.Alive }.With(Token.Place, g.Key).With(Token.N, g.Count()));
            }
        }
    }

    // ==================================================================
    // Calls, grenades and the round summary
    // ==================================================================

    private void CommsPlanCall(bool isCt, string situation, SidePlan plan, int count = 0)
    {
        if (!CommActive || CommAlive(isCt) < 2) return;
        string site = plan.Site;
        Comm(new DialogueRequest(situation, isCt) { Who = Who.Alive, StillTrue = r => (isCt || CommRoundSecs(r)) && PlanOf(isCt).Site == site }
            .With(Token.Site, site).With(Token.Alt, plan.Fake.Length > 0 ? plan.Fake : OtherSite(site))
            .With(Token.N, count >= 2 ? count.ToString(CultureInfo.InvariantCulture) : null));
    }

    // HumanNades throws preparation grenades around these points. The stock NadeSystem does not know the command.
    private void PlanNades(SidePlan plan)
    {
        if (!File.Exists(Path.Combine(ModuleDirectory, "..", "NadeSystem", "HUMANNADES"))) return;
        Send(plan.Site, plan.Gone ? 0.9 : 0.3);
        Send(plan.Fake, 0.9);
        void Send(string site, double weight)
        {
            if (site.Length > 0 && SiteCenter(site) is { } c)
                Server.ExecuteCommand(string.Create(CultureInfo.InvariantCulture, $"bot_nades_plan t {(int)c.X} {(int)c.Y} {(int)c.Z} 1500 25 {(int)(weight * 100)}"));
        }
    }

    private void LogPlans(int winner)
    {
        if (_roundLiveAt <= 0f) return;
        foreach (bool isCt in new[] { false, true })
        {
            var p = PlanOf(isCt);
            if (p.Tactic.Length == 0) continue;
            Log($"plan R{_roundNo} side={(isCt ? "CT" : "T")} tactic={p.Tactic} site={(p.Site.Length > 0 ? p.Site : "-")} fake={(p.Fake.Length > 0 ? p.Fake : "-")} at_site={p.AtSite.Count} at_fake={p.AtFake.Count} gone={(p.Gone ? 1 : 0)} switched={(p.Switched ? 1 : 0)} rotated={(p.RotateCalled ? 1 : 0)} planted={(_plantedSite.Length > 0 ? _plantedSite : "-")} winner={(winner == 2 ? "T" : "CT")}");
        }
        if (_roundNo % 5 == 0) Log($"nav stats: goals={_navGoals} stuck={_navStuck} botnav={(HasNav ? 1 : 0)}");
        if (_roundNo % 5 == 0) Log($"sight stats: deaths={_deaths} from_behind={_deathsFromBehind} notices={_notices} behind={_noticesFromBehind} senses={(_fairSenses ? "fair" : "upstream")}");
    }
}
