using System.Diagnostics;
using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

// Plays the setups and attacks of setups/<map>.json: who holds which place, who throws which grenade, who goes in when.
// The rules are in SetupRules.cs. Without a file for the map everything stays as before.
public sealed partial class HumanBotsPlugin
{
    private const float PostRadius = 70f;
    private int _defuseTapCount;
    private float _lastDefuseTapAt = -99f;
    // Tightened to 48u so every bot stands within HumanNades' strict hand-throw radius (52u) before throwing.

    private BrainMode _setupsMode = BrainMode.On;
    private SetupBook? _book;
    private string _bookMap = "";
    private List<Lineup> _lineups = new();
    private readonly HashSet<string> _brokenLineups = new();
    private readonly HashSet<(int, string)> _spent = new();  // who had which grenade this round
    private readonly HashSet<string> _contactNades = new(); // contact grenades already decided this round
    private readonly Dictionary<string, float> _nadeRetryAt = new(); // nobody could throw it a moment ago
    private CtSetup? _nextSetup;
    private Strat? _nextStrat;
    private float _nextGapCheck, _gapSince;
    private int _ordered, _thrown, _aborted, _abortedFight, _abortedAim, _posted, _arrived, _moved, _gaps;
    private long _navTicks, _navTicksMax;
    private int _navTickCount;

    // ==================================================================
    // Files
    // ==================================================================

    private SetupBook? Book
    {
        get
        {
            if (_bookMap == Server.MapName) return _book;
            _bookMap = Server.MapName;
            _book = null;
            _lineups = new();
            _brokenLineups.Clear();
            _unreachable.Clear();
            try
            {
                string dir = Path.Combine(ModuleDirectory, "setups");
                var keys = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!) : [];
                if (SetupBook.KeyFor(_bookMap, keys) is not { } key) { Log($"setups: none for {_bookMap}"); return null; }
                var problems = new List<string>();
                _book = SetupBook.Parse(File.ReadAllText(Path.Combine(dir, key + ".json")), problems);
                foreach (string p in problems) Log($"WARNING setups {key}: {p}");
                string nades = Path.Combine(ModuleDirectory, "..", "NadeSystem", "grenades");
                if (HasHumanNades(ModuleDirectory) && Directory.Exists(nades))
                    foreach (string f in Directory.GetFiles(nades, _bookMap + "_*.json")) _lineups.AddRange(SetupBook.ParseLineups(File.ReadAllText(f), _bookMap));
                Log($"setups: {key} spots={_book.Spots.Count} ct={_book.Ct.Count} t={_book.T.Count} ct_nades={_book.CtNades.Count} lineups={_lineups.Count}");
            }
            catch (Exception ex) { Log($"WARNING setups of {_bookMap} not read: {ex.Message}"); }
            return _book;
        }
    }

    // For comparisons one team plays with setups and the other one without. The team keeps it after halftime.
    private bool SetupsOn(bool isCt)
    {
        if (!HasNav || Book == null) return false;
        if (_setupsMode is BrainMode.On or BrainMode.Off) return _setupsMode == BrainMode.On;
        var side = GetBots().Where(b => b.Team == (isCt ? CsTeam.CounterTerrorist : CsTeam.Terrorist) && _identities.ContainsKey(b.Slot)).Select(b => _identities[b.Slot].OriginCt == true).ToList();
        return side.Count > 0 && side.Count(ct => ct) * 2 > side.Count == (_setupsMode == BrainMode.StartCt);
    }

    // ==================================================================
    // Choosing
    // ==================================================================

    // Replaces the bandit where the map has data: people do not try all tactics equally often.
    private string? TacticFromBook(bool isCt, int elo, bool allowGamble = false)
    {
        if (isCt) _nextSetup = null; else _nextStrat = null;
        if (!SetupsOn(isCt)) return null;
        if (isCt)
        {
            bool eco = _econ.Expected(enemyCt: false) == EnemyBuy.Eco;
            _nextSetup = SetupRules.PickSetup(_book!, elo, s => (allowGamble || !SetupRules.IsGamble(s.Kind)) && (s.Kind == "anti_eco") == eco, _rng) ?? SetupRules.PickSetup(_book!, elo, s => s.Kind != "anti_eco" && (allowGamble || !SetupRules.IsGamble(s.Kind)), _rng);
            return _nextSetup is { } s ? SetupRules.TacticOf(s.Kind) : null;
        }
        _nextStrat = SetupRules.PickStrat(_book!, elo, _ => true, _rng);
        return _nextStrat is { } t ? SetupRules.TacticOf(t.Kind) : null;
    }

    private int TeamElo(bool isCt)
    {
        var elos = _round.Values.Where(s => s.IsCt == isCt).Select(s => s.Rank.Elo).ToList();
        if (elos.Count == 0) elos = GetBots().Where(b => b.Team == (isCt ? CsTeam.CounterTerrorist : CsTeam.Terrorist) && _identities.ContainsKey(b.Slot)).Select(b => RankOf(_identities[b.Slot]).Elo).ToList();
        return elos.Count == 0 ? 15000 : (int)elos.Average();
    }

    // Gives the plan its setup or attack. An order or a changed tactic gets something that fits. True = the plan is complete.
    private bool FillFromBook(SidePlan plan, bool isCt, string tactic, string? wanted)
    {
        if (!SetupsOn(isCt)) return false;
        int elo = TeamElo(isCt);
        if (isCt)
        {
            var ready = _nextSetup;
            _nextSetup = null;
            if (ready != null && wanted == null && SetupRules.TacticOf(ready.Kind) == tactic) plan.Setup = ready;
            else
            {
                string site = wanted ?? (tactic == "Gamble_Stack" ? PickSite(SideCt) : "");
                var kinds = SetupRules.CtKindsOf(site.Length > 0 ? "Gamble_Stack" : tactic, site);
                plan.Setup = SetupRules.PickSetup(_book!, elo, s => kinds.Contains(s.Kind), _rng) ?? SetupRules.PickSetup(_book!, elo, s => s.Kind == "default", _rng);
            }
            plan.Site = plan.Setup?.Site is { Length: > 0 } stack ? stack : wanted ?? "";
            return plan.Setup != null;
        }
        var next = _nextStrat;
        _nextStrat = null;
        if (next != null && wanted == null && SetupRules.TacticOf(next.Kind) == tactic) plan.Strat = next;
        else plan.Strat = SetupRules.PickStrat(_book!, elo, s => SetupRules.TacticOf(s.Kind) == tactic && (wanted == null || s.Site == wanted), _rng)
            ?? SetupRules.PickStrat(_book!, elo, s => s.Site.Length > 0 && (wanted == null || s.Site == wanted), _rng);
        if (plan.Strat is not { } strat) return false;
        plan.Site = wanted ?? strat.Site;
        if (strat.Kind == "fake") plan.Fake = OtherSite(plan.Site);
        plan.Gone = strat.Kind == "rush" && plan.Site.Length > 0;
        return true;
    }

    // Everybody knows a rush or a default. An execute, a split or a fake only exists if somebody calls it.
    private bool CalledByPlan(bool isCt, bool rolled) => rolled || !isCt && PlanOf(false).Strat is { } s && SetupRules.NeedsCall(s.Kind);

    // ==================================================================
    // CT: places
    // ==================================================================

    private void TakePosts(SidePlan plan)
    {
        if (plan.Setup is not { } setup) return;
        // Account for human CT position claims/habits first so bots fill the remaining slots instead of double-stacking.
        var effectiveSetup = PositionRules.ReserveHumanSlots(_book!, setup, HumanCtZones());
        var bots = AliveBots(true).Where(b => _round.ContainsKey(b.Slot) && _identities.ContainsKey(b.Slot) && PositionOf(b) != null).ToList();
        var team = bots.Select(b =>
        {
            var (st, id) = (_round[b.Slot], _identities[b.Slot]);
            return new Holder(b.Slot, st.Rank.Elo, id.Role, id.HomeZone, st.Pers.AggressionDelta, st.Pers.IgnoresTeamCalls, PositionOf(b)!.Value);
        }).ToList();
        var posts = SetupRules.Assign(_book!, effectiveSetup, team, _rng);
        var away = SetupRules.Wanderers(posts, team, _rng);
        foreach (var p in posts)
        {
            if (away.Contains(p.Slot) || HasTemperAct(p.Slot, TemperAct.SoloPush)) { DropGoal(p.Slot); continue; }
            SetPost(p.Slot, p.Spot, p.Others);
            var id = _identities[p.Slot];
            if (setup.Kind == "default" && id.HomeZone.Length == 0) id.HomeZone = p.Spot.Zone;
        }
        plan.Posted = posts.Count - away.Count;
        _nextGapCheck = Server.CurrentTime + 14f;
        _gapSince = 0f;
        AnnounceCtPositions(posts, away);
        if (_roundLiveAt > 0f && Server.CurrentTime - _roundLiveAt < 3f) OrderOpeningNades();
    }

    private BotNavState SetPost(int slot, HoldSpot spot, HoldSpot[] others)
    {
        if (_unreachable.Contains(spot.Id) && others.FirstOrDefault(o => !_unreachable.Contains(o.Id)) is { } other) (spot, others) = (other, others.Where(o => o != other).ToArray());
        if (_nav.TryGetValue(slot, out var old) && old.Issued) Release(slot, old);
        float now = Server.CurrentTime;
        var state = _round[slot];
        var (from, to) = SetupRules.StayTime(state.Rank.Elo);
        string role = state.Pers.Id == "support_defensive" ? "anchor" : state.Pers.Role;
        _posted++;
        return _nav[slot] = new BotNavState { Mode = NavMode.Post, Goal = spot.Pos, StopAt = PostRadius, Route = 1, ProgressAt = now, Spot = spot, Others = others, MoveAt = now + 12f + Between(from, to) + SetupRules.PostBonus(role, state.Rank.Elo) };
    }

    private List<Vector3> TakenSpots(int except) => _nav.Where(n => n.Key != except && _round.TryGetValue(n.Key, out var s) && s.IsCt)
        .Select(n => PostOf(n.Value)?.Goal).OfType<Vector3>().ToList();

    private static BotNavState? PostOf(BotNavState? nav)
    {
        for (; nav != null; nav = nav.After) if (nav.Mode == NavMode.Post) return nav;
        return null;
    }

    // Goes to a free place of a site, for rotations and gaps. False = there is none, then the old way counts.
    private bool PostAt(int slot, string site, float delay)
    {
        if (_book == null || !_round.TryGetValue(slot, out var st) || !SetupsOn(st.IsCt)) return false;
        var taken = TakenSpots(slot);
        var pos = PositionOf(Utilities.GetPlayerFromSlot(slot)) ?? default;
        // Whoever comes later takes a place that is not in the way of the first ones, and rather a close one.
        var spot = SetupRules.Pick(_book.In(site, st.Rank.Elo).Where(s => s.Kind != "aggressive" && !_unreachable.Contains(s.Id) && taken.All(t => Vector3.Distance(t, s.Pos) > 110f)),
            s => 1f / (400f + Vector3.Distance(pos, s.Pos)), _rng);
        if (spot == null) return false;
        SetPost(slot, spot, _book.In(site, st.Rank.Elo).Where(s => s != spot && Vector3.Distance(s.Pos, spot.Pos) < 900f).ToArray()).DelayUntil = Server.CurrentTime + delay;
        return true;
    }

    // One of us died and nobody is left on his site: the next one goes there. Everybody sees the deaths of teammates.
    private void FillGap(List<Unit> units, float now)
    {
        if (now < _nextGapCheck || _plans[1].Setup is not { } setup || setup.Site.Length > 0) return;
        _nextGapCheck = now + 0.8f;
        var holders = new List<(int, string, Vector3)>();
        foreach (var u in units)
        {
            if (!u.IsCt) continue;
            // A human or somebody without a place counts where he stands.
            string zone = _nav.TryGetValue(u.Slot, out var nav) && PostOf(nav)?.Spot is { } s ? s.Zone : nav is { Mode: NavMode.Go } ? nav.Site : SiteNear(u.Pos, 1100f);
            bool canMove = u.Ctrl.IsBot && nav is { Mode: NavMode.Post } && _round.TryGetValue(u.Slot, out var st) && !st.Stubborn && !_plans[1].Rotated.Contains(u.Slot);
            holders.Add((canMove ? u.Slot : -1, zone.Length > 0 ? zone : "-", u.Pos));
        }
        var movable = holders.Where(h => h.Item1 >= 0).ToList();
        var gap = SetupRules.Gap(holders.Select(h => (h.Item1, h.Item2, h.Item3)).ToList(), SiteCenter);
        if (gap is not { } g) { _gapSince = 0f; return; }
        int slot = g.Slot >= 0 ? g.Slot : movable.Where(h => h.Item2 == "M" || movable.Count(o => o.Item2 == h.Item2) >= 2).Select(h => h.Item1).FirstOrDefault(-1);
        if (slot < 0) return;
        var comms = CommsRules.ProfileOf(CommsRules.LevelOf(_round[slot].Rank.Elo));
        if (_gapSince == 0f) { _gapSince = now; return; }
        // He has to notice it first. Low ranks often do not.
        if (now - _gapSince < 1.5f + comms.Delay) return;
        _gapSince = 0f;
        _nextGapCheck = now + 6f;
        if (_rng.NextDouble() >= Math.Max(comms.Heed, 0.3)) return;
        if (PostAt(slot, g.Site, 0f)) _gaps++;
    }

    // Leaves a site only if somebody stays, or if he knows where the bomb is.
    private bool MayLeave(BotRoundState st, string to, float now)
    {
        if (!SetupsOn(true) || CommsRules.LevelOf(st.Rank.Elo) < InfoLevel.Sparse) return true;
        string home = OtherSite(to);
        if (!_nav.TryGetValue(st.Slot, out var nav) || PostOf(nav)?.Spot is not { } spot || spot.Zone != home) return true;
        bool others = _nav.Any(n => n.Key != st.Slot && _round.TryGetValue(n.Key, out var o) && o.IsCt && !_plans[1].Rotated.Contains(n.Key) && PostOf(n.Value)?.Spot?.Zone == home);
        return others || SiteCenter(to) is { } c && KnowsBombAt(st.Slot, c, now);
    }

    // Now and then another place of the same area. After a fight the old one is known.
    private void ConsiderNextPlace(int slot, BotNavState nav, BotRoundState st, Vector3 pos, float now)
    {
        if (now < nav.MoveAt || !nav.Holding) return;
        var (from, to) = SetupRules.StayTime(st.Rank.Elo);
        nav.MoveAt = now + Between(from, to);
        Vector3? enemy = _know.KnownTo(slot, st.IsCt, now).Select(k => (Vector3?)k.Belief.Pos).OrderBy(p => Vector3.Distance(p!.Value, pos)).FirstOrDefault();
        if (nav.Others.Length == 0 || SetupRules.Next(nav.Others, pos, TakenSpots(slot), enemy, _rng) is not { } next) return;
        var others = nav.Others.Append(nav.Spot!).Where(o => o != next).ToArray();
        SetPost(slot, next, others);
        _moved++;
    }

    // ==================================================================
    // Grenades
    // ==================================================================

    private bool CanThrow => _lineups.Count > 0;

    // Budget of a bot: what he can pay after buying, scaled by his individual Utility skill (smoke/nade specialists carry more).
    private int NadesFor(int slot, BotRoundState st)
    {
        int money = Utilities.GetPlayerFromSlot(slot) is { IsValid: true } p ? Money(p) : 0;
        int baseCap = SetupRules.NadesPerPlayer(st.Skills.EloOf(Skill.Utility));
        if (st.Skills[Skill.Utility] >= 0.72f) baseCap = Math.Min(4, baseCap + 1);
        else if (st.Skills[Skill.Utility] <= 0.22f) baseCap = Math.Max(1, baseCap - 1);
        int carried = Utilities.GetPlayerFromSlot(slot) is { IsValid: true } b ? ReadLoadout(b).Nades.Count : 0;
        return Math.Max(carried, Math.Min(baseCap, money / 300));
    }

    // Nobody plans a grenade that the player neither has nor can still buy.
    private HashSet<(int, string)> Missing(IEnumerable<Thrower> team)
    {
        var missing = new HashSet<(int, string)>();
        if (!HasHumanNades(ModuleDirectory)) return missing;
        bool canBuy = Server.CurrentTime - _roundLiveAt < 20f;
        foreach (var t in team)
        {
            if (Utilities.GetPlayerFromSlot(t.Slot) is not { IsValid: true, IsBot: true } bot) continue;
            var has = ReadLoadout(bot).Nades;
            foreach (string type in BuyRules.Types)
                if (!has.Contains(type) && (!canBuy || has.Count >= 4 || Money(bot) < BuyRules.Cost(type, bot.Team == CsTeam.CounterTerrorist))) missing.Add((t.Slot, type));
        }
        return missing;
    }

    private List<ThrowJob> PlanThrows(IEnumerable<NadeTarget> targets, IReadOnlyList<Thrower> team, float seconds, float reach, Vector3? avoid = null, float avoidRadius = 0f) =>
        SetupRules.PlanThrows(_lineups, targets, team, seconds, reach, avoid, avoidRadius, _brokenLineups, _spent, Missing(team));

    private void OrderThrow(ThrowJob job, float at, string reason, BotNavState? after)
    {
        float now = Server.CurrentTime;
        var nav = new BotNavState
        {
            Mode = NavMode.Throw, Goal = job.Lineup.Stand, StopAt = SetupRules.ThrowRadius, Route = 1, ProgressAt = now, Lineup = job.Lineup, ThrowAt = at, Reason = reason,
            // Ways are longer than the straight line, and a fight on the way costs some seconds.
            Until = MathF.Max(at, now + 1.5f * SetupRules.WalkTime(PositionOf(Utilities.GetPlayerFromSlot(job.Slot)) ?? job.Lineup.Stand, job.Lineup.Stand)) + (reason == "contact" ? 5f : 9f)
        };
        _ordered++;
        _spent.Add((job.Slot, job.Lineup.Type));
        // Second grenade of the same player: after the first one.
        if (_nav.TryGetValue(job.Slot, out var current) && current.Mode == NavMode.Throw)
        {
            var last = current;
            while (last.After is { Mode: NavMode.Throw } more) last = more;
            nav.After = after ?? last.After;
            nav.Until += 4f;
            last.After = nav;
            return;
        }
        if (current is { Issued: true }) Release(job.Slot, current);
        nav.After = after ?? current;
        _nav[job.Slot] = nav;
    }

    // Teams with planned grenades throw fewer random ones, otherwise the total is far above what people throw.
    private void TellNadeShare()
    {
        if (!HasHumanNades(ModuleDirectory)) return;
        foreach (bool isCt in new[] { false, true })
            Server.ExecuteCommand($"bot_nades_prep {(isCt ? "ct" : "t")} {(SetupsOn(isCt) && CanThrow && (isCt ? _book!.Ct.Count : _book!.T.Count) > 0 ? 80 : 100)}");
    }

    private void OrderOpeningNades()
    {
        if (!CanThrow) return;
        float now = Server.CurrentTime;
        int elo = TeamElo(true);
        var open = _book!.CtNades.Where(n => n.When == "open").ToList();
        var chance = SetupRules.OpeningChances(open, elo);
        var wanted = open.Where((_, i) => _rng.NextDouble() < chance[i]).ToList();
        if (wanted.Count == 0) return;
        var team = new List<Thrower>();
        foreach (var (slot, nav) in _nav)
            if (nav is { Mode: NavMode.Post, Spot: { } spot } && _round.TryGetValue(slot, out var st) && st.IsCt && PositionOf(Utilities.GetPlayerFromSlot(slot)) is { } pos)
                team.Add(new Thrower(slot, pos, spot.Pos, NadesFor(slot, st), spot.Zone, st.Skills[Skill.Utility], st.Pers.Role, st.Rank.Elo));
        // One call per latest time, otherwise a slow walk would be allowed for an early smoke.
        foreach (var n in wanted.OrderBy(n => n.To))
        {
            foreach (var job in PlanThrows([n], team, MathF.Max(n.To, 6f) + 4f, 900f))
            {
                // Nobody leaves his site to the enemy for a grenade.
                if (_nav.GetValueOrDefault(job.Slot) is { } at0 && PostOf(at0)?.Spot is { } mine && mine.Zone != "M" && Vector3.Distance(job.Lineup.Stand, mine.Pos) > 700f
                    && !_nav.Any(o => o.Key != job.Slot && PostOf(o.Value)?.Spot?.Zone == mine.Zone && !(o.Value.Mode == NavMode.Throw && Vector3.Distance(o.Value.Goal, PostOf(o.Value)!.Goal) > 700f))) continue;
                OrderThrow(job, now + Between(n.From, n.To), "setup", null);
                int i = team.FindIndex(t => t.Slot == job.Slot);
                team[i] = team[i] with { Free = team[i].Free - 1, Pos = job.Lineup.Stand };
            }
        }
    }

    // A known enemy at an entrance: the one who holds it throws what he knows for this place.
    private void ContactNades(float now, string when)
    {
        if (!CanThrow || _book == null || !SetupsOn(true)) return;
        // Everybody sees on the scoreboard that no enemy is left.
        if (when == "retake" && !Utilities.GetPlayers().Any(p => p is { IsValid: true, PawnIsAlive: true, Team: CsTeam.Terrorist })) return;
        foreach (var n in _book.CtNades)
        {
            if (n.When != when || _contactNades.Contains(n.Id) || now < _nadeRetryAt.GetValueOrDefault(n.Id)) continue;
            foreach (var (slot, st) in _round)
            {
                if (!st.IsCt || Utilities.GetPlayerFromSlot(slot) is not { IsValid: true, PawnIsAlive: true, IsBot: true } bot || PositionOf(bot) is not { } pos) continue;
                if (_nav.TryGetValue(slot, out var nav) && nav.Mode == NavMode.Throw) continue;
                // Somebody who defuses, saves or is played by a human has other things to do.
                if (bot.HasBeenControlledByPlayerThisRound || st.Hold != HoldKind.None || bot.PlayerPawn.Value?.IsDefusing == true) continue;
                if (when == "contact" && !_know.KnownTo(slot, true, now).Any(k => now - k.Belief.At < 4f && Vector3.Distance(k.Belief.Pos, n.Target) < 700f)) continue;
                // Strict info fairness: check what this CT could actually know BEFORE checking _bombPos.
                if (when == "retake")
                {
                    if (_bombPos is not { } bomb) continue;
                    bool knowsSite = Vector3.Distance(pos, bomb) <= HearsPlant
                        || _know.KnownTo(slot, true, now).Any(k => Vector3.Distance(k.Belief.Pos, bomb) < 1100f);
                    if (!knowsSite || Vector3.Distance(bomb, n.Target) > 1500f || SiteNear(bomb, 2500f) != n.Zone) continue;
                }
                var job = PlanThrows([n], [new Thrower(slot, pos, pos, NadesFor(slot, st), "", st.Skills[Skill.Utility])], 4f, when == "contact" ? 700f : 1000f);
                if (job.Count == 0) { _nadeRetryAt[n.Id] = now + 1.5f; continue; } // nobody has to search all lineups again in the next tick
                _contactNades.Add(n.Id); // decided once
                if (_rng.NextDouble() < SetupRules.At(n.W, st.Skills.EloOf(Skill.Utility))) OrderThrow(job[0], now, when, null);
                break;
            }
        }
    }

    // The grenades of an attack. Whoever throws waits at his spot, everybody else at the meeting point.
    private void OrderAttackNades(SidePlan plan, Strat strat, float hitAt)
    {
        plan.HitNades = plan.HitSmokes = 0;
        if (!CanThrow) return;
        int elo = TeamElo(false);
        float use = SetupRules.UtilityUse(elo), now = Server.CurrentTime;
        var wanted = strat.Nades.Where(n => _rng.NextDouble() < (n.Need ? MathF.Min(1f, use * 1.15f) : use)).ToList();
        if (strat.Kind == "default" && plan.Site.Length == 0)
        {
            // Map control: everybody throws what lies near his meeting point and goes back there.
            foreach (var job in PlanThrows(wanted, Throwers(_ => true, null), 14f, 1200f))
                OrderThrow(job, now + Between(6, 14), "default", null);
            return;
        }
        if (SiteCenter(plan.Site) is not { } site) return;
        if (plan.Fake.Length > 0 && SiteCenter(plan.Fake) is { } fake)
        {
            // The noise at the other site comes before the hit, from the players who are there for it.
            var noise = wanted.Where(n => Vector3.Distance(n.Target, fake) < Vector3.Distance(n.Target, site)).ToList();
            wanted = wanted.Except(noise).ToList();
            foreach (var job in PlanThrows(noise, Throwers(s => s.IsDecoy, fake), MathF.Max(6f, hitAt - now - 4f), 2600f))
                OrderThrow(job, MathF.Max(now, hitAt - Between(5, 9)), "fake", null);
        }
        bool rush = strat.Kind == "rush";
        var jobs = PlanThrows(wanted, Throwers(s => !s.IsLurkSplit && !s.IsDecoy && !HasTemperAct(s.Slot, TemperAct.SoloPush), site), rush ? 9f : MathF.Max(6f, hitAt - now + 3f), rush ? 500f : 2600f, site, 500f);
        foreach (var job in jobs)
        {
            float offset = job.Target.Type switch { "smoke" => Between(0, 0.8), "molotov" => Between(1.0, 2.0), "he" => Between(1.5, 2.5), _ => Between(2.2, 3.2) };
            float lead = _round[job.Slot].Pers.Role == "support" ? .75f : 0f;
            OrderThrow(job, rush ? now : MathF.Max(now, hitAt + offset - lead), "exec", new BotNavState
            {
                Mode = NavMode.Go, Goal = site, Site = plan.Site, StopAt = Between(180, 420), Route = 1, ProgressAt = now,
                DelayUntil = rush ? 0f : hitAt + Between(2.2, 3.2) // nobody walks in front of his own smoke
            });
        }
        plan.HitNades = jobs.Count;
        plan.HitSmokes = jobs.Count(j => j.Target.Type == "smoke");
    }

    private List<Thrower> Throwers(Func<BotRoundState, bool> who, Vector3? next)
    {
        var team = new List<Thrower>();
        foreach (var bot in AliveBots(false))
            if (_round.TryGetValue(bot.Slot, out var st) && who(st) && PositionOf(bot) is { } pos)
                team.Add(new Thrower(bot.Slot, pos, _nav.TryGetValue(bot.Slot, out var nav) ? nav.Goal : next ?? pos, NadesFor(bot.Slot, st), "", st.Skills[Skill.Utility], st.Pers.Role, st.Rank.Elo));
        return team;
    }

    private IEnumerable<BotNavState> AttackThrows() =>
        _nav.Where(n => n.Value is { Mode: NavMode.Throw, Reason: "exec" } && _round.TryGetValue(n.Key, out var s) && !s.IsCt).Select(n => n.Value);

    // The smokes are in the air, and everybody else who throws stands ready.
    private bool ThrowersReady(float hitAt, float now) => !AttackThrows().Any(n => n.ThrownAt == 0f && (n.Lineup?.Type == "smoke" || !n.Holding && now < hitAt + 2f));

    // No time left: the attack starts now, and so do its grenades.
    private void HurryAttack(SidePlan plan, float now)
    {
        float early = plan.GoAt - now;
        if (early <= 0f) return;
        plan.GoAt = now;
        foreach (var first in AttackThrows())
            for (var n = first; n != null; n = n.After)
                if (n.Mode == NavMode.Throw) n.ThrowAt -= early;
                else if (n.Mode == NavMode.Go && n.DelayUntil > 0f) n.DelayUntil -= early;
    }

    // Every alive T within hearing range hears the defuse sound and reacts: swings to check the bomb
    // (with rank-based fake-defuse timing), aims toward the bomb, and can tuck back into cover if the CT faked.
    private void WakeAfterplant(CCSPlayerController defuser)
    {
        if (_bombPos is not { } bomb || PositionOf(defuser) is null) return;
        float now = Server.CurrentTime;
        if (now - _lastDefuseTapAt >= 0.6f)
        {
            _defuseTapCount++;
            _lastDefuseTapAt = now;
        }
        float c4Left = C4TimeLeft(now);
        float heardRange = c4Left <= 12f ? DefuseRules.DefuseHeardRange + 300f : DefuseRules.DefuseHeardRange;
        foreach (var bot in AliveBots(isCt: false))
        {
            int slot = bot.Slot;
            if (!_round.TryGetValue(slot, out var st) || PositionOf(bot) is not { } pos) continue;
            if (Vector3.Distance(pos, bomb) > heardRange) continue;
            var pawn = bot.PlayerPawn.Value;
            if (pawn?.Bot?.IsEnemyVisible == true) continue;

            // Cancel any passive hold or quiet walk so RunGoals does not pause the defuse check.
            if (st.Hold != HoldKind.None) ReleaseHold(st);
            StopQuietWalk(st);
            if (st.PlantAgg < 10f)
            {
                st.PlantAgg = 12f;
                RefreshProfile(st, "defuse heard");
            }

            // Fair-info sound cue at the bomb so Brain turns crosshair toward the defuse angle.
            NoteDirection(st, pos, bomb, now, shot: true, silenced: false, hit: false);
            AddThreat(new Threat(bomb, now, 300f, 0.95f, ByCt: true, SourceSlot: defuser.Slot, OnlySlot: slot));

            if (!HasNav) continue;
            BotNavState? cover = null;
            if (_nav.TryGetValue(slot, out var nav))
            {
                if (nav.Mode == NavMode.Post && nav.Spot?.Id == "afterplant") cover = nav;
                else if (nav.After is { Mode: NavMode.Post, Spot.Id: "afterplant" }) cover = nav.After;
                Release(slot, nav);
            }
            if (cover == null && Vector3.Distance(pos, bomb) > 220f)
            {
                cover = new BotNavState
                {
                    Mode = NavMode.Post, Goal = pos, StopAt = PostRadius, Route = 1, ProgressAt = now, MoveAt = float.MaxValue,
                    Spot = new HoldSpot("afterplant", SiteNear(bomb, 2500f), pos, [bomb], "passive", 0)
                };
            }
            float delay = DefuseRules.PeekDelay(st.Rank.Elo, c4Left, _defuseTapCount, _rng.NextSingle());
            _nav[slot] = new BotNavState
            {
                Mode = NavMode.Go,
                Goal = bomb,
                StopAt = 85f,
                Route = 1,
                Reason = "defuse_check",
                ProgressAt = now,
                DelayUntil = now + delay,
                Until = now + delay + 6.5f,
                After = cover
            };
        }
    }

    private void TickThrow(int slot, BotNavState nav, CCSPlayerController bot, Vector3 pos, float now)
    {
        var l = nav.Lineup!;
        if (nav.ThrownAt > 0f)
        {
            // Match HumanNades full real throw cycle (0.85s deploy + 0.64s pin/release + 0.55s rifle re-equip).
            if (now - nav.ThrownAt > 2.05f)
            {
                ReleaseThrowLease(slot);
                LeaveSpot(slot, nav, now);
            }
            return;
        }
        // Turns early, like somebody who lines up his crosshair, and again if something distracted him.
        if (now < nav.ThrowAt - 2.5f) return;
        if (!AcquireThrowLease(slot, 2.2f, now)) return;
        if (_round.TryGetValue(slot, out var hands)) ReleaseKnife(hands, rearm: true);
        if (bot.PlayerPawn.Value is not { Bot: { } brain } pawn) return;
        var eye = pos with { Z = pos.Z + EyeHeight };
        var flat = Vector3.Normalize(l.Direction);
        if (now >= nav.NextLookAt)
        {
            nav.NextLookAt = now + 0.6f;
            NativeLook(brain, eye + flat * 600f, 1.5f, LookHigh, now);
        }
        float yaw = MathF.Abs(NormalizeYaw(pawn.EyeAngles.Y - MathF.Atan2(l.Direction.Y, l.Direction.X) * 180f / MathF.PI));
        if (now < nav.ThrowAt || yaw > 25f && nav.Until - now > 0.3f) return;
        Server.ExecuteCommand($"bot_nades_throw {slot} {l.Id} {nav.Reason}");
        nav.ThrownAt = now;
        _thrown++;
    }

    private void AbortThrow(int slot, BotNavState nav, bool stuck, float now)
    {
        ReleaseThrowLease(slot);
        _aborted++;
        if (!stuck) _abortedFight++;
        else if (nav.Holding) _abortedAim++;
        if (stuck && !nav.Holding && nav.Lineup is { } far) Log($"setup throw not reached: slot={slot} {nav.Reason} {far.Type} at {SetupRules.Describe(far.Stand)} dist={(PositionOf(Utilities.GetPlayerFromSlot(slot)) is { } p ? (int)FlatDistance(p, far.Stand) : -1)} waited={now - nav.ProgressAt:0.0}");
        if (stuck && nav.Lineup is { } l && nav.ThrownAt == 0f && !nav.Holding) _brokenLineups.Add(l.Id);
        // A second grenade from the same place would fail as well.
        while (nav.After is { Mode: NavMode.Throw } next) { nav.After = next.After; _aborted++; }
        // Without his grenade he waits with the others instead of walking into the site alone.
        if (nav.After is { Mode: NavMode.Go } go && _round.TryGetValue(slot, out var st) && !st.IsCt && !_plans[0].Gone) (go.Mode, go.StopAt) = (NavMode.Stage, Between(1350, 2050));
        LeaveSpot(slot, nav, now);
    }

    // ==================================================================
    // T: meeting points and after the plant
    // ==================================================================

    private void StageAttack(SidePlan plan, Strat strat)
    {
        var bots = AliveBots(false).Where(b => _round.ContainsKey(b.Slot)).ToList();
        var stage = SetupRules.Stage(strat, bots.Where(b => !_round[b.Slot].IsDecoy && !_round[b.Slot].IsLurkSplit).Select(b => (b.Slot, CarriesBomb(b))).ToList(), _rng);
        foreach (var b in bots)
        {
            var st = _round[b.Slot];
            bool carrier = CarriesBomb(b);
            if (GoSoloIfTilted(plan, b)) continue;
            if (st.Pers.IgnoresTeamCalls && !carrier && _rng.NextDouble() < 0.4) continue; // plays his own round
            if (st.IsDecoy && !carrier && plan.Fake.Length > 0) SetGoal(b.Slot, plan.Fake, NavMode.Stage, Between(650, 1050), 1);
            else if (st.IsLurkSplit && !carrier && plan.Site.Length > 0) SetGoal(b.Slot, OtherSite(plan.Site), NavMode.Stage, Between(1000, 1500), 2);
            else if (plan.Gone && plan.Site.Length > 0)
            {
                SetGoal(b.Slot, plan.Site, NavMode.Go, Between(180, 420), 1);

            }
            else if (stage.TryGetValue(b.Slot, out var at))
            {
                if (_nav.TryGetValue(b.Slot, out var old) && old.Issued) Release(b.Slot, old);
                _nav[b.Slot] = new BotNavState { Mode = NavMode.Stage, Goal = at, Site = plan.Site, StopAt = Between(60, 130), Route = 1, ProgressAt = Server.CurrentTime };
                _navGoals++;
            }
            else if (plan.Site.Length > 0) SetGoal(b.Slot, plan.Site, NavMode.Stage, Between(1350, 2050), 1);
        }
        foreach (var b in bots)
            if (HasTemperAct(b.Slot, TemperAct.Bait) && !CarriesBomb(b) && _nav.TryGetValue(b.Slot, out var late))
                late.DelayUntil = MathF.Max(late.DelayUntil, Server.CurrentTime + Between(5, 9)); // lets the others go first
        OrderAttackNades(plan, strat, plan.GoAt);
        OrderTOpeningUtility(plan, strat);
        if (_orders[SideT] != null || _bombPlanted)
        {
            foreach (var bot in bots)
                if (plan.Gone && CarriesBomb(bot) && _nav.TryGetValue(bot.Slot, out var goal) && goal.Mode == NavMode.Go)
                    goal.DelayUntil = Server.CurrentTime + Between(.8, 1.6);
            return;
        }
        float now = Server.CurrentTime;
        foreach (var bot in bots)
        {
            if (IsObjectiveBusy(bot.Slot) || !_nav.TryGetValue(bot.Slot, out var next)
                || next.Mode is not (NavMode.Stage or NavMode.Go) || next.DelayUntil > now
                || PositionOf(bot) is not { } pos) continue;
            var state = _round[bot.Slot];
            float wait = SetupRules.OpeningWait(state.Pers.Role, state.Rank.Elo, CarriesBomb(bot));
            if (wait <= 0f) continue;
            Release(bot.Slot, next);
            _nav[bot.Slot] = new BotNavState
            {
                Mode = NavMode.Spot, Goal = pos, StopAt = 90f, ProgressAt = now, Until = now + wait, After = next
            };
        }
    }

    // Early-round T anti-push / opening utility: throws 1-2 smokes, mollies, or flashes in the first 3-11s
    // to block CT pushes and contest Mid/chokes just like real CS2 players, scaled by Utility skill.
    private void OrderTOpeningUtility(SidePlan plan, Strat strat)
    {
        if (!CanThrow || _book == null || strat.Kind == "rush") return;
        float now = Server.CurrentTime;
        int elo = TeamElo(false);
        float use = SetupRules.UtilityUse(elo);
        var candidates = _book.T.SelectMany(t => t.Nades)
            .Where(n => n.Type is "smoke" or "molotov" or "flash")
            .GroupBy(n => n.Id)
            .Select(g => g.First())
            .Where(_ => _rng.NextDouble() < MathF.Min(0.85f, use * 0.75f))
            .Take(2)
            .ToList();
        if (candidates.Count == 0) return;
        var team = Throwers(s => !_nav.TryGetValue(s.Slot, out var n) || n.Mode != NavMode.Throw, null);
        if (team.Count == 0) return;
        foreach (var job in PlanThrows(candidates, team, 12f, 1100f))
        {
            OrderThrow(job, now + Between(3.0, 9.5), "t_open", null);
            int i = team.FindIndex(t => t.Slot == job.Slot);
            if (i >= 0) team[i] = team[i] with { Free = team[i].Free - 1, Pos = job.Lineup.Stand };
        }
    }

    // The mid-round call after a default: now the team needs an attack for this site.
    private void AttackAfterDefault(SidePlan plan, float now)
    {
        if (plan.Strat is not { Kind: "default" } || plan.Site.Length == 0) return;
        int elo = TeamElo(false);
        var hit = SetupRules.PickAfterDefault(_book!, elo, plan.Site, _rng);
        if (hit == null) return;
        plan.Hit = hit;
        OrderAttackNades(plan, hit, now + 4f);
        if (plan.HitNades > 0) plan.GoAt = now + 4f;
    }

    // Afterplant: everybody has a place around the bomb instead of standing on it.
    private void TakeAfterplant()
    {
        if (!HasNav || _bombPos is not { } bomb || !SetupsOn(false)) return;
        string site = SiteNear(bomb, 2500f);
        var used = new List<Vector3>();
        var plan = _plans[0];
        var places = (plan.Hit ?? plan.Strat) is { } own && own.Site == site ? own.Hold : [];
        var all = places.Concat(_book!.T.Where(t => t.Site == site).SelectMany(t => t.Hold)).Distinct().ToList();
        if (all.Count == 0) return;
        float now = Server.CurrentTime;
        foreach (var b in AliveBots(false).OrderBy(b => PositionOf(b) is { } p ? Vector3.Distance(p, bomb) : 9999f))
        {
            if (!_round.TryGetValue(b.Slot, out var st) || PositionOf(b) is not { } pos || _rng.NextDouble() >= SetupRules.Discipline(st.Rank.Elo)) continue;
            var free = all.Where(p => used.All(u => Vector3.Distance(u, p) > 150f)).OrderBy(p => Vector3.Distance(p, pos)).Take(3).ToList();
            if (free.Count == 0) break;
            var at = free[_rng.Next(free.Count)];
            used.Add(at);
            _nav[b.Slot] = new BotNavState
            {
                Mode = NavMode.Post, Goal = at, StopAt = PostRadius, Route = 1, ProgressAt = now, DelayUntil = now + Between(0.4, 1.8), MoveAt = float.MaxValue,
                Spot = new HoldSpot("afterplant", site, at, [bomb], "passive", 0)
            };
        }
    }

    // ==================================================================
    // View, numbers, commands
    // ==================================================================

    // What a player watches from his place, for the brain. The first one counts most.
    private void AddPostAngles(int slot, Vector3 pos, List<Expectation> all)
    {
        if (!_nav.TryGetValue(slot, out var nav) || nav is not { Mode: NavMode.Post, Spot: { } spot } || Vector3.Distance(pos, spot.Pos) > 260f) return;
        for (int i = 0; i < spot.Look.Length; i++) all.Add(new Expectation(spot.Look[i], i == 0 ? 0.62f : 0.40f, Fresh: false, 3_000_000 + slot * 16 + i));
    }

    private void WatchFromPost(BotNavState nav, CCSPlayerController bot, BotRoundState st, float now)
    {
        if (BrainOn(st) || nav.Spot is not { Look.Length: > 0 } spot || now < nav.NextLookAt || bot.PlayerPawn.Value?.Bot is not { } brain) return;
        nav.NextLookAt = now + 2.5f;
        var at = spot.Look[_rng.NextDouble() < 0.65 ? 0 : _rng.Next(spot.Look.Length)];
        NativeLook(brain, at with { Z = at.Z + EyeHeight }, 3f, LookMedium, now);
    }

    private void ResetSetups()
    {
        _contactNades.Clear();
        _nadeRetryAt.Clear();
        _spent.Clear();
        _gapSince = 0f;
        _ordered = _thrown = _aborted = _abortedFight = _abortedAim = _posted = _arrived = _moved = _gaps = 0;
    }

    private void LogSetups(int winner)
    {
        if (_roundNo % 5 == 0) foreach (string line in _cost.Report()) Log(line);
        if (_book == null) return;
        var (t, ct) = (_plans[0], _plans[1]);
        Log($"setup R{_roundNo} ct={(ct.Setup?.Id ?? "-")} posted={ct.Posted} posts={_posted} arrived={_arrived} moved={_moved} gaps={_gaps} t={(t.Strat?.Id ?? "-")} kind={(t.Strat?.Kind ?? "-")} hit={(t.Hit?.Id ?? "-")} "
            + $"hit_nades={t.HitNades} hit_smokes={t.HitSmokes} ordered={_ordered} sent={_thrown} aborted={_aborted} (fight={_abortedFight} aim={_abortedAim}) with={(SetupsOn(false) ? "T" : "")}{(SetupsOn(true) ? "CT" : "")} win={(winner == (int)CsTeam.CounterTerrorist ? "CT" : "T")}");
        if (_roundNo % 5 == 0 && _navTickCount > 0)
        {
            double us = 1e6 / Stopwatch.Frequency;
            Log(string.Create(CultureInfo.InvariantCulture, $"setup cost: nav_tick avg={_navTicks * us / _navTickCount:0} us max={_navTicksMax * us:0} us n={_navTickCount} broken_lineups={_brokenLineups.Count}"));
            (_navTicks, _navTicksMax, _navTickCount) = (0, 0, 0);
        }
    }

    [ConsoleCommand("humanbots_setups", "Default setups, attacks and planned grenades from setups/<map>.json: humanbots_setups on|off|start_t|start_ct (one team only, for comparisons)")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdSetups(CCSPlayerController? caller, CommandInfo cmd)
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
            if (mode is not { } m) { Answer(cmd, "Usage: humanbots_setups on|off|start_t|start_ct"); return; }
            _setupsMode = m;
        }
        var book = Book;
        Answer(cmd, $"[HumanBots] setups={_setupsMode.ToString().ToLowerInvariant()} map={(book == null ? "none" : book.Map)} (from the next round)");
    }
}
