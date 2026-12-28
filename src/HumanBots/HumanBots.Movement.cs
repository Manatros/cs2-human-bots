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
    public bool Called = true;    // false = nobody told the team, so there is no common plan. Rolled by the comms side before goals are assigned.
    public bool RotateCalled;     // CT: somebody calls the rotation, once per round
    public CtSetup? Setup;        // CT: who stands where, from setups/<map>.json
    public Strat? Strat;          // T: the attack, also from there
    public Strat? Hit;            // T: what a default turned into
    public int Posted, HitNades, HitSmokes;
    public bool Shared => Called || Strat != null; // a rush or a default is a habit and works without a call
    public string CarrierSite = ""; // T without a called plan: where the bomb carrier goes on his own
    public readonly HashSet<int> Rotated = new(); // CTs that left their place on what they knew
    public bool RotateHeard;      // the call for it went out
    public readonly HashSet<int> AtSite = new();
    public readonly HashSet<int> AtFake = new();
}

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
    public Vector3 WalkedFrom;           // Throw: where he was when he last got on
    public float DelayUntil;
    public HoldSpot? Spot;               // Post: place with the angles to watch
    public HoldSpot[] Others = [];       // Post: other places of the same area
    public float MoveAt = float.MaxValue, NextLookAt;
    public Lineup? Lineup;               // Throw
    public float ThrowAt, ThrownAt;
    public string Reason = "";
    public float Until = float.MaxValue; // Spot: how long he stays there
    public BotNavState? After;           // Spot: the goal he had before
}

public sealed partial class HumanBotsPlugin
{
    private const float NavTickInterval = 0.1f;
    private const float SiteZone = 950f;

    private readonly SidePlan[] _plans = [new(), new()];
    private readonly Dictionary<int, BotNavState> _nav = new();
    // What every single player knows about living enemies.
    private readonly TeamKnowledge _know = new(new Random());
    private readonly HashSet<int> _contactReacted = new();
    private readonly HashSet<(int Side, string Place)> _countCalled = new();
    private readonly int[,] _siteStreak = new int[2, 2]; // rounds in a row on [side, site]
    private CssTimer? _navTimer;
    private bool? _hasNav;
    private int _navGoals, _navStuck;

    // BotNav (separate AGPL plugin) offers CCSBot::MoveTo as server commands. Without it the bots keep their native goals
    // and the calls fall back to lines that do not name a site.
    private bool HasNav => _hasNav ??= File.Exists(Path.Combine(ModuleDirectory, "..", "BotNav", "BotNav.dll"));

    private SidePlan PlanOf(bool isCt) => _plans[SideIndex(isCt)];
    private string? PlanSite(bool isCt) => PlanOf(isCt) is { Called: true, Site: { Length: > 0 } s } ? s : null;
    private string? PlanFake(bool isCt) => PlanOf(isCt) is { Called: true, Fake: { Length: > 0 } s } ? s : null;

    // ==================================================================
    // Choosing a site
    // ==================================================================

    private void ResetPlans()
    {
        _navTimer?.Kill();
        _navTimer = null;
        if (_nav.Values.Any(n => n.Issued)) Server.ExecuteCommand("bot_nav_release all");
        _nav.Clear();
        ResetSetups();
        ResetPositionsForRound();
        _know.Clear();
        _contactReacted.Clear();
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
        if (fun == null && FillFromBook(plan, isCt, tactic, wanted))
        {
            if (!isCt && _roundLiveAt > 0f) ScheduleHit(plan, Server.CurrentTime);
            return;
        }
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
        if (plan.Strat is { } strat)
        {
            plan.GoAt = plan.Gone ? 0f : from + Between(strat.GoFrom, strat.GoTo);
            if (strat.Kind == "fake") _fakeHitPivotAt = plan.GoAt;
            return;
        }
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
        float now = Server.CurrentTime;
        // Baiters without BotNav (or on CT) hold back briefly so teammates take first contact.
        foreach (var st in _round.Values)
            if (HasTemperAct(st.Slot, TemperAct.Bait) && (!HasNav || st.IsCt) && CommPlayer(st.Slot) is { } b && !CarriesBomb(b))
                StartHold(st, HoldKind.Bait, Between(3.5, 6.0), cancelEnemyDist: 450f, walk: true);
        if (_plans[0].Shared) ScheduleHit(_plans[0], now);
        TellNadeShare();
        if (!HasNav) return;
        AssignGoals(isCt: false);
        AssignGoals(isCt: true);
        int gen = _roundGen;
        _navTimer?.Kill();
        _navTimer = AddTimer(NavTickInterval, () => Timed(PerfPart.Movement, nameof(OnNavTick), gen, OnNavTick), TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
    }

    private static bool CarriesBomb(CCSPlayerController p) => CommHasWeapon(p, "c4");

    private void AssignGoals(bool isCt)
    {
        if (!HasNav || _roundLiveAt <= 0f || _bombPlanted) return;
        var plan = PlanOf(isCt);
        if (isCt && plan.Setup != null) { TakePosts(plan); return; }
        if (!plan.Shared)
        {
            if (!isCt) GoWithoutPlan(plan);
            return;
        }
        if (!isCt && plan.Strat is { } attack) { StageAttack(plan, attack); return; }
        // Ego players join about every second call, like in a real lobby. Tilted solo-pushers and no-rotate CTs skip the plan.
        var alive = AliveBots(isCt);
        if (!isCt) foreach (var b in alive) GoSoloIfTilted(plan, b);

        var team = alive.Where(b => _round.TryGetValue(b.Slot, out var s)
            && !HasTemperAct(b.Slot, TemperAct.SoloPush)
            && !(isCt && HasTemperAct(b.Slot, TemperAct.NoRotate))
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
            else if (HasTemperAct(b.Slot, TemperAct.Bait) && !carrier)
            {
                SetGoal(b.Slot, plan.Site, NavMode.Stage, Between(1600, 2200), 2);
                _nav[b.Slot].DelayUntil = Server.CurrentTime + Between(5, 9);
            }
            else
            {
                int route = plan.Tactic == "Split_Mid" ? (n % 2 == 0 ? 1 : 2) : 1;
                SetGoal(b.Slot, plan.Site, plan.Gone ? NavMode.Go : NavMode.Stage, plan.Gone ? Between(180, 420) : Between(1350, 2050), route);
                if (plan.Gone && carrier) _nav[b.Slot].DelayUntil = Server.CurrentTime + Between(0.8, 1.6); // never the first one in
                n++;
            }
        }
    }

    // Nobody called anything: everybody plays his own round. The bomb still has to go somewhere, and now and then
    // one or two friends walk with it. All others keep their native goals.
    private void GoWithoutPlan(SidePlan plan)
    {
        string site = plan.CarrierSite = plan.CarrierSite.Length > 0 ? plan.CarrierSite : plan.Site.Length > 0 ? plan.Site : PickSite(SideT);
        plan.Site = plan.Fake = "";
        plan.GoAt = 0f;
        plan.Gone = false;
        var team = AliveBots(isCt: false).Where(b => _round.ContainsKey(b.Slot)).ToList();
        if (team.Find(CarriesBomb) is not { } carrier || PositionOf(carrier) is not { } from) return;
        SetGoal(carrier.Slot, site, NavMode.Go, Between(150, 350), 1);
        if (!_nav.TryGetValue(carrier.Slot, out var nav)) return;
        float leave = nav.DelayUntil = Server.CurrentTime + Between(2, 12);
        double roll = _rng.NextDouble();
        int friends = roll < 0.40 ? 0 : roll < 0.80 ? 1 : 2;
        foreach (var b in team.Where(b => b.Slot != carrier.Slot && !_round[b.Slot].Pers.IgnoresTeamCalls)
            .OrderBy(b => PositionOf(b) is { } p ? Vector3.Distance(p, from) : 9999f).Take(friends))
        {
            SetGoal(b.Slot, site, NavMode.Go, Between(300, 800), 1);
            _nav[b.Slot].DelayUntil = leave + Between(-0.5, 2.5);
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

    // Back to the goal he had before he changed his place, if there was one.
    private void LeaveSpot(int slot, BotNavState nav, float now)
    {
        DropGoal(slot);
        if (nav.After is not { } after) return;
        after.Issued = after.Holding = false;
        after.ProgressAt = now;
        after.BestDistance = float.MaxValue;
        _nav[slot] = after;
    }

    private void DropGoals(bool isCt)
    {
        foreach (int slot in _nav.Keys.Where(s => _round.TryGetValue(s, out var st) && st.IsCt == isCt).ToList()) DropGoal(slot);
    }

    private void OnNavTick()
    {
        float at = Server.CurrentTime;
        if (_round.Count > 0) FindCovers(at);
        foreach (int slot in _round.Keys)
            if (!this.IsObjectiveBusy(slot) && Utilities.GetPlayerFromSlot(slot) is { IsValid: true, IsBot: true, PawnIsAlive: true } seer && seer.PlayerPawn.Value?.Bot is { } brain)
            {
                NoteSight(seer, brain);
                try { BreakCover(slot, _round[slot], seer, brain, at); }
                catch (Exception ex) { _coverWatch.Remove(slot); Log($"WARNING vent cover: {ex.GetType().Name} {ex.Message}"); }
                WatchForLoop(slot, seer, brain);
            }
        if (_nav.Count == 0 || _round.Count == 0) return;
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        RunGoals();
        long took = System.Diagnostics.Stopwatch.GetTimestamp() - began;
        _navTicks += took;
        _navTicksMax = Math.Max(_navTicksMax, took);
        _navTickCount++;
    }

    private readonly Dictionary<int, LoopWatch> _loops = new();
    private readonly HashSet<string> _unreachable = new(); // places nobody gets to on this map

    // The way of the game sometimes leads over a jump a bot does not manage. Then he runs against it until somebody shoots him.
    private void WatchForLoop(int slot, CCSPlayerController bot, CCSBot brain)
    {
        if (!_loops.TryGetValue(slot, out var watch)) _loops[slot] = watch = new();
        float now = Server.CurrentTime;
        var st = _round[slot];
        if (_roundLiveAt <= 0f || brain.IsEnemyVisible || now - st.LastHurtAt < 2f || now - st.LastShotAt < 2f || PositionOf(bot) is not { } pos) { watch.Clear(); return; }
        bool redirect = _jumps.TryGetValue(slot, out var jumps) && jumps.TakeRedirect(now);
        if (redirect) watch.Clear();
        else if (!watch.Add(pos)) return;
        _nav.TryGetValue(slot, out var nav);
        Log($"loop: slot={slot} mode={nav?.Mode ?? NavMode.None} goal={nav?.Spot?.Id ?? nav?.Site ?? "-"} at={SetupRules.Describe(pos)}");
        if (nav != null && now < MathF.Max(nav.ResumeAt, nav.DelayUntil)) return; // not on his way yet
        if (nav is { Mode: NavMode.Stage or NavMode.Tether, Holding: true }) return;
        if (nav != null && SetupRules.CloseEnough(nav.Mode, FlatDistance(pos, nav.Goal)))
        {
            // The exact point is next to a wall, or a teammate stands there. This is close enough.
            nav.Goal = pos;
            nav.ProgressAt = now;
            return;
        }
        if (nav is { Mode: NavMode.Throw }) { AbortThrow(slot, nav, stuck: true, now); return; }
        if (nav is { Mode: NavMode.Post, Spot: { } spot })
        {
            if (!redirect && nav.Issued && !nav.Holding) _unreachable.Add(spot.Id);
            if (nav.Others.FirstOrDefault(o => !_unreachable.Contains(o.Id)) is { } other) { SetPost(slot, other, nav.Others.Where(o => o != other).ToArray()); return; }
        }
        // Nobody sent him, so the game did: another place of the area, or he stops here for a while and starts again.
        else if (nav == null && st.IsCt && !_bombPlanted && PostAt(slot, SiteNear(pos, 1400f) is { Length: > 0 } site ? site : "M", 0f)) return;
        if (nav != null) Release(slot, nav);
        _nav[slot] = new BotNavState { Mode = NavMode.Spot, Goal = pos, StopAt = 90f, ProgressAt = now, Until = now + Between(3, 6), After = nav is { Mode: NavMode.Stage or NavMode.Go or NavMode.Tether } ? nav : null };
        if (nav is { Mode: NavMode.Stage or NavMode.Go }) nav.Route = nav.Route == 1 ? 2 : 1;
    }

    private void RunGoals()
    {
        float now = Server.CurrentTime;
        foreach (int slot in _nav.Keys.ToList())
        {
            var nav = _nav[slot];
            if (this.IsObjectiveBusy(slot)) { Release(slot, nav); continue; }
            var bot = Utilities.GetPlayerFromSlot(slot);
            if (bot is not { IsValid: true, IsBot: true, PawnIsAlive: true } || bot.HasBeenControlledByPlayerThisRound
                || !_round.TryGetValue(slot, out var st) || PositionOf(bot) is not { } pos) { DropGoal(slot); continue; }

            // A fight, a hold or an objective always wins over the walking goal.
            bool fighting = bot.PlayerPawn.Value?.Bot?.IsEnemyVisible == true || now - st.LastHurtAt < 1.5f || now - st.LastShotAt < 1.0f;
            if (fighting || st.Hold != HoldKind.None || bot.PlayerPawn.Value?.IsDefusing == true)
            {
                Release(slot, nav);
                // A grenade that is too late after the fight is dropped. All others follow when it is quiet again.
                if (nav.Mode == NavMode.Throw && (nav.ThrownAt > 0f || now >= nav.Until || nav.Reason == "contact")) { AbortThrow(slot, nav, stuck: false, now); if (!_nav.TryGetValue(slot, out nav)) continue; }
                // After a fight the place is known, so the next one is due soon.
                if (nav.Mode == NavMode.Post && nav.MoveAt < float.MaxValue && st.TierIn(Skill.Positioning) >= RankTier.Mid) nav.MoveAt = MathF.Min(nav.MoveAt, now + Between(4, 9));
                nav.ResumeAt = now + Between(1.8, 3.2);
                nav.ProgressAt = nav.ResumeAt;
                continue;
            }
            if (nav.Mode == NavMode.Throw && now >= nav.Until) { AbortThrow(slot, nav, stuck: nav.Holding || now - nav.ProgressAt > 3f, now); continue; }
            if (now >= nav.Until || nav.Mode == NavMode.Spot && _bombPlanted && st.IsCt) { LeaveSpot(slot, nav, now); continue; }
            if (now < nav.ResumeAt || now < nav.DelayUntil) { nav.ProgressAt = now; continue; }

            float dist = Vector3.Distance(pos, nav.Goal);
            if (nav.Mode == NavMode.Go && !st.IsCt && bot.PlayerPawn.Value?.InBombZone == true && CarriesBomb(bot)) { DropGoal(slot); continue; }
            if (nav.Mode is NavMode.Post or NavMode.Throw) dist = FlatDistance(pos, nav.Goal);
            if (nav.Mode == NavMode.Tether)
            {
                // Arrived: the native AI picks the angle. Only pulled back when it wanders off to the other site.
                if (nav.Issued && dist <= nav.StopAt) Release(slot, nav);
                else if (!nav.Issued && dist > Math.Max(1300f, nav.StopAt * 2f)) Issue(slot, nav);
                nav.ProgressAt = now;
                continue;
            }
            if (SetupRules.Arrived(nav.Mode, dist, nav.StopAt, nav.Holding, now - nav.ProgressAt))
            {
                nav.ProgressAt = now; // standing where he should is not being stuck
                if (nav.Mode == NavMode.Go) { DropGoal(slot); continue; }
                if (!nav.Holding)
                {
                    nav.Issued = nav.Holding = true;
                    Server.ExecuteCommand($"bot_nav_hold {slot}");
                    if (nav.Mode == NavMode.Post) _arrived++;
                }
                if (nav.Mode == NavMode.Throw) TickThrow(slot, nav, bot, pos, now);
                else if (nav.Mode == NavMode.Post) { WatchFromPost(nav, bot, st, now); ConsiderNextPlace(slot, nav, st, pos, now); }
                continue;
            }
            if (nav.Holding && (nav.Mode is NavMode.Post or NavMode.Throw || dist > nav.StopAt + 250f)) { nav.Holding = nav.Issued = false; nav.BestDistance = float.MaxValue; }
            if (nav.Holding) continue;
            if (dist < nav.BestDistance - 60f) { nav.BestDistance = dist; nav.ProgressAt = now; }
            // The way to a throw often leads around a corner, away from the goal. Its time is limited anyway.
            else if (nav.Mode == NavMode.Throw && dist > 300f && Vector3.Distance(pos, nav.WalkedFrom) > 100f) { nav.WalkedFrom = pos; nav.ProgressAt = now; }
            else if (now - nav.ProgressAt > (nav.Mode == NavMode.Throw ? 7f : 14f))
            {
                _navStuck++;
                if (nav.Mode == NavMode.Throw) AbortThrow(slot, nav, stuck: true, now);
                else if (nav.Mode == NavMode.Post && nav.Others.Length > 0) SetPost(slot, nav.Others[0], nav.Others[1..]);
                else LeaveSpot(slot, nav, now);
                continue;
            }
            if (!nav.Issued) Issue(slot, nav);
        }
    }

    // Places on another floor are far away, a few units of height on the same floor are not.
    private static float FlatDistance(Vector3 a, Vector3 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) + MathF.Max(0f, MathF.Abs(a.Z - b.Z) - 72f) * 3f;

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
        UpdateKnowledge(units, now);
        foreach (var u in units)
        {
            var plan = PlanOf(u.IsCt);
            if (plan.Site.Length > 0 && SiteCenter(plan.Site) is { } c && Vector3.Distance(u.Pos, c) < SiteZone) plan.AtSite.Add(u.Slot);
            if (plan.Fake.Length > 0 && SiteCenter(plan.Fake) is { } f && Vector3.Distance(u.Pos, f) < SiteZone + 250f) plan.AtFake.Add(u.Slot);
        }
        if (_bombPlanted && _roundLiveAt > 0f && now - _bombPlantedAt > 3f) ContactNades(now, "retake");
        if (!HasNav || _bombPlanted || _roundLiveAt <= 0f) return;
        ContactNades(now, "contact");
        FillGap(units, now);
        CheckMobaYield(units, now);
        // A rush starts at once, so a missed opening call is made up for on the way.
        if (_plans[0] is { Called: true, Gone: true, Announced: false, Site.Length: > 0 } rush && now - _roundLiveAt is > 0.6f and < 8f)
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
        if (!plan.Shared || plan.Gone || plan.GoAt <= 0f) return;
        bool enoughSet = plan.Strat == null && plan.Tactic is "Fast_Exec" or "Split_Mid"
            && _nav.Count(n => n.Value is { Mode: NavMode.Stage, Holding: true } && _round.TryGetValue(n.Key, out var s) && !s.IsCt) >= Math.Max(2, units.Count(u => !u.IsCt) - 1);
        if (now < plan.GoAt && !enoughSet && RoundTimeLeft(now) > 32f) return;
        HurryAttack(plan, now);

        // The smokes come first. A late thrower holds up the execute for a few seconds, not for ever.
        if (plan.HitSmokes > 0 && now < plan.GoAt + 5f && RoundTimeLeft(now) > 25f && !ThrowersReady(plan.GoAt, now)) return;

        // The caller decides on what he saw himself or was told.
        int caller = DeciderOf(isCt: false, units);
        if (plan.Site.Length == 0)
        {
            // The mid-round call goes where fewer enemies are known; without information it is a coin flip.
            int a = KnownAt(caller, false, "A", now), b = KnownAt(caller, false, "B", now);
            plan.Site = a == b ? PickSite(0) : a < b ? "A" : "B";
            if (plan.Called) CommsPlanCall(isCt: false, "mid.site_call", plan);
            AttackAfterDefault(plan, now);
            if (plan.HitNades > 0) return; // the grenades first, then the team
        }
        else if (!plan.Switched && plan.Fake.Length == 0 && _tTier >= RankTier.Mid && RoundTimeLeft(now) > 45f && KnownAt(caller, false, plan.Site, now) >= 3)
        {
            SwitchSite(plan, now, Between(6, 9));
            return;
        }
        else if (!plan.Called) { }
        else if (plan.Tactic == "Fake_Hit") CommsPlanCall(isCt: false, "mid.fake_pivot", plan);
        else if (plan.Tactic != "Aggro_Rush") CommsPlanCall(isCt: false, "mid.exec_now", plan);

        plan.Gone = true;
        foreach (var u in units)
        {
            if (u.IsCt || !_round.TryGetValue(u.Slot, out var st) || !u.Ctrl.IsBot) continue;
            if (st.IsLurkSplit) continue; // he stays behind the rotation
            if (HasTemperAct(u.Slot, TemperAct.SoloPush) && !CarriesBomb(u.Ctrl)) continue;
            bool follows = !st.Pers.IgnoresTeamCalls || CarriesBomb(u.Ctrl) || _rng.NextDouble() < 0.5;
            if (_nav.TryGetValue(u.Slot, out var busy) && busy is { Mode: NavMode.Throw, Reason: "exec" }) continue; // goes in after his grenade
            if (!follows) { DropGoal(u.Slot); continue; }
            int route = plan.Tactic == "Split_Mid" && _nav.TryGetValue(u.Slot, out var old) ? old.Route : 1;
            SetGoal(u.Slot, plan.Site, NavMode.Go, Between(180, 420), route);
            float smokes = plan.HitSmokes > 0 ? 2.2f : 0f; // the smokes have to bloom
            if (HasTemperAct(u.Slot, TemperAct.Bait) && !CarriesBomb(u.Ctrl)) _nav[u.Slot].DelayUntil = now + Between(6, 10);
            else if (st.IsDecoy) _nav[u.Slot].DelayUntil = now + Between(3, 6); // keeps the noise up a little longer
            else if (CarriesBomb(u.Ctrl)) _nav[u.Slot].DelayUntil = now + Between(0.8, 1.6) + smokes;
            else if (plan.HitSmokes > 0) _nav[u.Slot].DelayUntil = now + Between(1.6, 2.6);
        }
        PlanNades(plan);
    }

    // Bad news on one site: regroup and hit the other one.
    private void SwitchSite(SidePlan plan, float now, float delay)
    {
        if (!plan.Shared) return;
        plan.Switched = true;
        plan.Fake = "";
        plan.Site = OtherSite(plan.Site);
        plan.GoAt = now + delay;
        plan.Gone = false;
        if (plan.Strat != null) plan.Strat = SetupRules.PickStrat(_book!, TeamElo(false), s => s.Site == plan.Site && s.Kind is "exec" or "contact", _rng) ?? plan.Strat;
        if (plan.Called) CommsPlanCall(isCt: false, "mid.switch_site", plan);
        DropGoals(isCt: false); // no grenade for the old site
        AssignGoals(isCt: false);
        PlanNades(plan);
    }

    // The caller of the side if he lives, otherwise the bomb carrier, otherwise anybody.
    private int DeciderOf(bool isCt, List<Unit> units) => units.Where(u => u.IsCt == isCt && u.Ctrl.IsBot && _round.ContainsKey(u.Slot))
        .OrderBy(u => u.Slot == _igl[SideIndex(isCt)] ? 0 : !isCt && CarriesBomb(u.Ctrl) ? 1 : 2).Select(u => u.Slot).DefaultIfEmpty(-1).First();

    // Every CT rotates on what he saw, heard or was told himself, once per round. With good radar habits and calls the team
    // moves together, without them somebody runs late, alone or nobody does. Low ranks run after two people already,
    // so a fake works better against them.
    private void ConsiderCtRotation(List<Unit> units, float now)
    {
        if (now - _roundLiveAt < 8f) return;
        var plan = _plans[1];
        var cts = units.Where(u => u.IsCt && u.Ctrl.IsBot && _round.ContainsKey(u.Slot)).ToList();
        if (cts.Count < 2) return;
        int enemies = Math.Max(2, units.Count(u => !u.IsCt));
        foreach (var u in cts)
        {
            var st = _round[u.Slot];
            if (st.Stubborn || plan.Rotated.Contains(u.Slot)) continue;
            int needed = Math.Min(CommsRules.LevelOf(st.Rank.Elo) <= InfoLevel.Basic ? 2 : 3, enemies);
            foreach (string site in new[] { "A", "B" })
            {
                if (SiteCenter(site) is not { } center) continue;
                int known = KnownAt(u.Slot, true, site, now);
                if (known < 2 || known < needed && !KnowsBombAt(u.Slot, center, now)) continue;
                if (!Rotate(st, u.Pos, site, cts.Count, 0f)) continue;
                if (!plan.RotateCalled)
                {
                    // Not everybody says that he leaves. Then the next one who rotates may call it.
                    string before = plan.Site;
                    plan.Site = site;
                    plan.RotateCalled = CommsPlanCall(isCt: true, "mid.rotate_call", plan, known, u.Slot);
                    if (!plan.RotateCalled) plan.Site = before;
                }
                break;
            }
        }
    }

    // False = he is there already, has rotated before or stays home. One always stays, if the team talks to each other at all.
    private bool Rotate(BotRoundState st, Vector3 pos, string site, int cts, float delay)
    {
        var plan = _plans[1];
        if (st.Stubborn || SiteCenter(site) is not { } center || Vector3.Distance(pos, center) <= 1500f) return false;
        if (CommsRules.LevelOf(st.Rank.Elo) >= InfoLevel.Basic && plan.Rotated.Count >= Math.Max(1, cts - 1)) return false;
        if (!MayLeave(st, site, Server.CurrentTime)) return false;
        if (!plan.Rotated.Add(st.Slot)) return false;
        if (PostAt(st.Slot, site, delay)) return true;
        SetGoal(st.Slot, site, NavMode.Go, Between(450, 900), 1);
        if (delay > 0f && _nav.TryGetValue(st.Slot, out var nav)) nav.DelayUntil = Server.CurrentTime + delay;
        return true;
    }

    private bool KnowsBombAt(int slot, Vector3 center, float now) => _know.KnownTo(slot, true, now).Any(k => now - k.Belief.SeenAt < 3f
        && Vector3.Distance(k.Belief.SeenPos, center) < 1700f
        && Utilities.GetPlayerFromSlot(k.Enemy) is { IsValid: true, PawnIsAlive: true } e && CarriesBomb(e));

    // First shots somewhere: far away CTs hold on stubbornly or run there too early, but only those who got to know about it.
    // With slow information that happens late. Nobody rotates on the very first bullet.
    private void ReactToFirstContact(List<Unit> units, float now)
    {
        if (_contactHandled || _contactCount == 0 || (_contactCount < 2 && now - _contactFirstAt < 1.2f)) return;
        if (_bombPlanted || now - _contactFirstAt > 10f) { _contactHandled = true; return; }

        foreach (var u in units)
        {
            if (!u.IsCt || !_round.TryGetValue(u.Slot, out var st) || _contactReacted.Contains(u.Slot)) continue;
            if (Vector3.Distance(u.Pos, _contactPos) <= FarFromContactDist) continue;
            if (_know.KnownTo(u.Slot, true, now).Where(k => Vector3.Distance(k.Belief.Pos, _contactPos) < 2200f)
                .Select(k => (Vector3?)k.Belief.Pos).FirstOrDefault() is not { } contact) continue;
            _contactReacted.Add(u.Slot);

            if (_rng.NextDouble() < st.Pers.StubbornAnchorChance)
            {
                st.Stubborn = true;
                RefreshProfile(st, "stubborn anchor");
                continue;
            }
            double tierMul = st.Tier switch { RankTier.Low => 1.6, RankTier.Mid => 1.2, RankTier.High => 0.5, _ => 0.25 };
            double tacticMul = _funCt == null && _curCtTactic is "Gamble_Stack" or "Heavy_Anchor" ? 0.35 : 1.0;
            if (_rng.NextDouble() >= Math.Clamp(st.Pers.OverRotateChance * tierMul * tacticMul, 0.0, 0.9)) continue;
            st.RotateUntil = now + (st.Tier is RankTier.Low or RankTier.Mid ? Between(12, 18) : Between(7, 11));
            RefreshProfile(st, "over-rotation");
            RotateTo(u.Ctrl, contact);
            CommsRotate(u.Ctrl, PlaceNameNear(contact, units));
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
        if (!plan.Shared && _roundLiveAt > 0f)
        {
            // Without a plan the new carrier takes the bomb to the site he is closer to.
            string near = PositionOf(p) is { } at ? SiteNear(at, float.MaxValue) : plan.CarrierSite;
            plan.CarrierSite = near;
            SetGoal(p.Slot, near, NavMode.Go, Between(150, 350), 1);
            return;
        }
        if (plan.Site.Length == 0 || _roundLiveAt <= 0f) { DropGoal(p.Slot); return; }
        SetGoal(p.Slot, plan.Site, plan.Gone ? NavMode.Go : NavMode.Stage, plan.Gone ? Between(150, 350) : Between(1350, 1900), 1);
    }

    private void RotateTo(CCSPlayerController bot, Vector3 contact)
    {
        if (!HasNav) return;
        string site = SiteNear(contact, 2600f);
        if (site.Length == 0 || _round.TryGetValue(bot.Slot, out var st) && !MayLeave(st, site, Server.CurrentTime)) return;
        if (!PostAt(bot.Slot, site, 0f)) SetGoal(bot.Slot, site, NavMode.Go, Between(500, 950), 1);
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
                    if (this.IsObjectiveBusy(u.Slot)) continue;
                    DropGoal(u.Slot);
                    Server.ExecuteCommand($"bot_nav_follow {u.Slot} {leader.Slot}");
                }
                int gen = _roundGen;
                AddTimer(FollowOrderTime, () => { if (gen == _roundGen) Server.ExecuteCommand(isCt ? "bot_nav_release ct" : "bot_nav_release t"); }, TimerFlags.STOP_ON_MAPCHANGE);
                return;
            case OrderKind.Hold:
                if (isCt && PlanOf(true).Setup != null) return; // they hold already
                DropGoals(isCt);
                return;
            case OrderKind.Site or OrderKind.Fake or OrderKind.Split when order.Site is "A" or "B":
                string target = order.Kind == OrderKind.Fake ? OtherSite(order.Site) : order.Site;
                var plan = PlanOf(isCt);
                if (plan.Site != target || plan.Gone == false)
                {
                    plan.Called = true; // somebody just did
                    plan.Site = target;
                    plan.Fake = order.Kind == OrderKind.Fake ? order.Site : "";
                    if (isCt && plan.Setup != null && plan.Setup.Site != target) plan.Setup = SetupRules.PickSetup(_book!, TeamElo(true), s => s.Site == target, _rng);
                    if (!isCt && plan.Strat != null && plan.Strat.Site != target) plan.Strat = SetupRules.PickStrat(_book!, TeamElo(false), s => s.Site == target, _rng);
                    if (order.Kind == OrderKind.Site) { plan.Gone = true; plan.GoAt = 0f; }
                    else if (plan.GoAt <= 0f || plan.Gone) ScheduleHit(plan, Server.CurrentTime);
                    AssignGoals(isCt);
                    if (!isCt) PlanNades(plan);
                }
                return;
        }
    }

    // ==================================================================
    // Who knows what
    // ==================================================================

    private void UpdateKnowledge(List<Unit> units, float now)
    {
        foreach (var e in units)
            foreach (var u in units)
                if (u.IsCt != e.IsCt && CommSees(u.Ctrl, e.Ctrl) && ConfirmedSight(u.Ctrl, e.Ctrl)) _know.Witness(u.Slot, e.Slot, e.IsCt, e.Pos, now, seen: true);
        _know.KeepOnly(units.Select(u => u.Slot).ToHashSet());
        foreach (var s in _know.Look(now, ListenersIn(units))) TellNades(s, -1, now);
        CallNumbers(units, now);
    }

    // The living bots with the habits of their rank. Whoever ignores team calls heeds only half of them.
    private List<TeamPlayer> ListenersIn(List<Unit> units)
    {
        var list = new List<TeamPlayer>();
        foreach (var u in units)
        {
            if (!u.Ctrl.IsValid || !u.Ctrl.IsBot || !_round.TryGetValue(u.Slot, out var st)) continue;
            var comms = CommsRules.ProfileOf(CommsRules.LevelOf(st.Rank.Elo));
            if (st.Pers.IgnoresTeamCalls || HasTemperAct(u.Slot, TemperAct.SoloPush) || HasTemperAct(u.Slot, TemperAct.NoRotate))
                comms = comms with { Heed = comms.Heed * 0.5 };
            list.Add(new TeamPlayer(u.Slot, u.IsCt, comms));
        }
        return list;
    }

    // The comms side reports a line that really went out. enemySlot -1 = the speaker shares everything he knows at first hand.
    // A CT who calls his rotation also passes on what he only knows from others. Dead players may still talk about what they saw.
    private void NoteCalled(int speakerSlot, int enemySlot, float now)
    {
        if (_round.Count == 0 || Utilities.GetPlayerFromSlot(speakerSlot) is not { IsValid: true } speaker
            || speaker.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist)) return;
        bool isCt = speaker.Team == CsTeam.CounterTerrorist;
        if (speaker.PawnIsAlive)
            foreach (var e in _cachedUnits) // what he sees this very moment
                if (e.IsCt != isCt && e.Ctrl is { IsValid: true, PawnIsAlive: true } && CommSees(speaker, e.Ctrl) && ConfirmedSight(speaker, e.Ctrl) && PositionOf(e.Ctrl) is { } at)
                    _know.Witness(speakerSlot, e.Slot, e.IsCt, at, now, seen: true);
        bool passOn = enemySlot < 0 && isCt && _plans[1].Rotated.Contains(speakerSlot);
        var heeding = _know.Called(speakerSlot, isCt, enemySlot, now, ListenersIn(_cachedUnits), passOn);
        foreach (var s in heeding) TellNades(s, speakerSlot, now);

        // "Rotate B" moves the ones who listen, not only those who could have worked it out themselves.
        var plan = _plans[1];
        if (!passOn || plan.RotateHeard || !plan.RotateCalled || !HasNav || _bombPlanted) return;
        plan.RotateHeard = true;
        int cts = _cachedUnits.Count(u => u.IsCt && u.Ctrl.IsBot);
        foreach (var u in _cachedUnits)
            if (heeding.Any(h => h.User == u.Slot) && _round.TryGetValue(u.Slot, out var st) && u.Ctrl is { IsValid: true, PawnIsAlive: true })
                Rotate(st, u.Pos, plan.Site, cts, CommsRules.ProfileOf(CommsRules.LevelOf(st.Rank.Elo)).Delay);
    }

    // HumanNades has its own eyes and ears per bot. This only tells it who may use what somebody else saw.
    private void TellNades(in Shared s, int speaker, float now)
    {
        if (HasHumanNades(ModuleDirectory))
            Server.ExecuteCommand(string.Create(CultureInfo.InvariantCulture, $"bot_nades_tell {s.User} {speaker} {s.Enemy} {(int)(MathF.Max(0f, s.From - now) * 1000f)}"));
    }

    // Enemies near a site as far as this one bot knows.
    private int KnownAt(int slot, bool isCt, string site, float now) => SiteCenter(site) is not { } c ? 0
        : _know.KnownTo(slot, isCt, now).Count(k => Vector3.Distance(k.Belief.Pos, c) < 1700f);

    private float NearestKnownEnemy(Unit u, float now) => NearestKnownEnemy(u.Slot, u.IsCt, u.Pos, now);

    // Distance to the nearest enemy this bot saw, heard or was told about within the last seconds. Never the real position of a sneaking player.
    private float NearestKnownEnemy(int slot, bool isCt, Vector3 pos, float now)
    {
        float best = float.MaxValue;
        foreach (var k in _know.KnownTo(slot, isCt, now))
            if (now - k.Belief.SeenAt <= 3f) best = Math.Min(best, Vector3.Distance(k.Belief.SeenPos, pos));
        foreach (var t in _threats)
        {
            if (t.SourceSlot < 0 || t.OnlySlot != slot || t.ByCt == isCt || now - t.At is < 0f or > 3f) continue;
            float dist = Vector3.Distance(t.Pos, pos);
            if (dist <= t.Radius) best = Math.Min(best, dist);
        }
        return best;
    }

    // While shooting: the enemy in the bot's own view counts at once, the memory is up to 0.4 s old.
    private float EngagedEnemy(BotRoundState st, CCSPlayerController bot, Vector3 pos, float now)
    {
        try
        {
            if (bot.PlayerPawn.Value?.Bot is { IsEnemyVisible: true } brain && brain.Enemy.Value is { IsValid: true, AbsOrigin: { } o } target &&
                target.Controller.Value?.As<CCSPlayerController>() is { IsValid: true } enemy && ConfirmedSight(bot, enemy))
                return Vector3.Distance(new Vector3(o.X, o.Y, o.Z), pos);
        }
        catch { }
        return NearestKnownEnemy(st.Slot, st.IsCt, pos, now);
    }

    // "Three B, three B": once per place, as soon as one bot knows of two or more there and sees at least one of them himself.
    private void CallNumbers(List<Unit> units, float now)
    {
        if (!CommActive || _bombPlanted) return;
        foreach (var u in units)
        {
            if (!u.Ctrl.IsBot || !_round.ContainsKey(u.Slot)) continue;
            var groups = _know.KnownTo(u.Slot, u.IsCt, now).Where(k => k.Belief.Seen && now - k.Belief.SeenAt < 2.5f)
                .GroupBy(k => PlaceNameOf(Utilities.GetPlayerFromSlot(k.Enemy))).Where(g => g.Key.Length > 0 && g.Count() >= 2 && g.Any(k => k.FirstHand));
            foreach (var g in groups.ToList())
            {
                int side = SideIndex(u.IsCt);
                if (!_countCalled.Add((side, g.Key))) continue;
                _cr.Contact[side] = true;
                Comm(new DialogueRequest("info.count", u.IsCt) { SpeakerId = u.Slot, Who = Who.Alive }.With(Token.Place, g.Key).With(Token.N, g.Count()));
            }
        }
    }

    // ==================================================================
    // Calls, grenades and the round summary
    // ==================================================================

    // True = the line is waiting or was said.
    private bool CommsPlanCall(bool isCt, string situation, SidePlan plan, int count = 0, int speaker = -1)
    {
        if (!CommActive || CommAlive(isCt) < 2) return false;
        string site = plan.Site;
        return Comm(new DialogueRequest(situation, isCt) { SpeakerId = speaker, Who = Who.Alive, StillTrue = r => (isCt || CommRoundSecs(r)) && PlanOf(isCt).Site == site }
            .With(Token.Site, site).With(Token.Alt, plan.Fake.Length > 0 ? plan.Fake : OtherSite(site))
            .With(Token.N, count >= 2 ? count.ToString(CultureInfo.InvariantCulture) : null));
    }

    // HumanNades throws preparation grenades around these points. The stock NadeSystem does not know the command.
    private void PlanNades(SidePlan plan)
    {
        if (!plan.Shared || !HasHumanNades(ModuleDirectory)) return; // nobody smokes for a plan he never heard of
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
            Log($"plan R{_roundNo} side={(isCt ? "CT" : "T")} tactic={p.Tactic} site={(p.Site.Length > 0 ? p.Site : "-")} fake={(p.Fake.Length > 0 ? p.Fake : "-")} at_site={p.AtSite.Count} at_fake={p.AtFake.Count} gone={(p.Gone ? 1 : 0)} switched={(p.Switched ? 1 : 0)} rotated={(p.Rotated.Count > 0 ? 1 : 0)} planted={(_plantedSite.Length > 0 ? _plantedSite : "-")} winner={(winner == 2 ? "T" : "CT")}");
        }
        LogSetups(winner);
        var (tp, cp) = (_plans[0], _plans[1]);
        Log($"info R{_roundNo} t_called={(tp.Called ? 1 : 0)} ct_called={(cp.Called ? 1 : 0)} carrier_site={(tp.CarrierSite.Length > 0 ? tp.CarrierSite : "-")} ct_rotated={cp.Rotated.Count} rotate_call={(cp.RotateHeard ? 2 : cp.RotateCalled ? 1 : 0)} contacts={_know.Contacts} radar={_know.RadarNoticed}/{_know.RadarRolls} heeded={_know.CallsHeeded}/{_know.CallRolls}");
        if (_roundNo % 5 == 0) Log($"nav stats: goals={_navGoals} stuck={_navStuck} botnav={(HasNav ? 1 : 0)}");
        if (_roundNo % 5 == 0) Log($"sight stats: deaths={_deaths} from_behind={_deathsFromBehind} notices={_notices} behind={_noticesFromBehind} senses={(_fairSenses ? "fair" : "upstream")}");
        if (_roundNo % 5 == 0) LogNoiseStats();
    }
}
