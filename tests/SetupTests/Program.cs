using System.Numerics;
using System.Reflection;
using HumanBots;

int checks = 0, failed = 0;
void Check(bool ok, string what) { checks++; if (!ok) { failed++; Console.WriteLine($"  FAIL {what}"); } }
void Near(double expected, double actual, double tolerance, string what) => Check(Math.Abs(expected - actual) <= tolerance, $"{what}: expected about {expected}, got {actual:0.###}");

Check(DefuseRules.Select([(1, 2f, false), (2, 4f, true)], 14f) == 2, "defuse prefers the quicker kit finish");
Check(DefuseRules.Select([(1, 2f, false), (2, 20f, true)], 12.5f) is null, "defuse excludes unreachable or late candidates");
Check(DefuseRules.Select([(1, 2f, false), (2, 2f, false)], 15f) == 1, "one deterministic defuser");
Check(DefuseRules.FakeChance(true, 16.9f, false, 3) == 0 && DefuseRules.FakeChance(false, 40f, true, 3) == 0 && DefuseRules.FakeChance(true, 12f, true, 3) > 0, "fake requires time and a credible threat");
Check(DefuseRules.PeekDelay(20000, 9f, 1, 0.9f) < 0.7f && DefuseRules.PeekDelay(20000, 25f, 2, 0.9f) < 0.7f, "tight C4 or second tap forces crisp peek");
Check(DefuseRules.PeekDelay(20000, 25f, 1, 0.2f) < 1.0f && DefuseRules.PeekDelay(20000, 25f, 1, 0.85f) > 1.4f, "high rank mixes quick check and anti-fake patience on first tap");
Check(DefuseRules.PeekDelay(5000, 25f, 1, 0.95f) <= 1.05f, "low rank bites quickly on first tap");
Check(DefuseRules.ShouldRetreatAfterEmptyCheck(20000, 20f, true) && !DefuseRules.ShouldRetreatAfterEmptyCheck(5000, 20f, true) && !DefuseRules.ShouldRetreatAfterEmptyCheck(20000, 6f, true) && !DefuseRules.ShouldRetreatAfterEmptyCheck(20000, 20f, false), "disciplined Ts fall back to cover after confirming a fake defuse");

Check(!SetupRules.AllowGamble(4500, false, 30000, 0), "full buy never rolls a gamble stack");
Check(!SetupRules.AllowGamble(800, true, 30000, 0), "pistol does not roll a gamble stack");
Check(DefuseRules.MayRetry(1f, 6f, true, false, true, true)
    && !DefuseRules.MayRetry(.9f, 20f, true, false, true, true)
    && !DefuseRules.MayRetry(2f, 20f, true, true, true, true)
    && !DefuseRules.MayRetry(2f, 20f, true, false, false, true)
    && !DefuseRules.MayRetry(2f, 20f, true, false, true, false), "defuse retry waits for native approach, verified line, and no contact");
Check(SetupRules.AllowGamble(2000, false, 30000, .11) && !SetupRules.AllowGamble(2000, false, 5000, .11), "low-economy gamble odds scale by rank");

Check(SetupRules.OpeningWait("entry", 15000, false) + 1 <= SetupRules.OpeningWait("support", 15000, false), "entry starts ahead of support at the same rank");
Check(SetupRules.OpeningWait("lurker", 15000, false) > SetupRules.OpeningWait("support", 15000, false), "lurker leaves later");
Check(SetupRules.OpeningWait("entry", 15000, true) > 0 && SetupRules.PostBonus("anchor", 15000) > SetupRules.PostBonus("support", 15000), "carrier waits and anchor holds longer");
Check(InspectRules.CanInspect(true, false, true, true, 900), "inspect permits quiet loaded weapon or knife");
Check(!InspectRules.CanInspect(false, false, true, true, 900) && !InspectRules.CanInspect(true, true, true, true, 900)
    && !InspectRules.CanInspect(true, false, false, true, 900) && !InspectRules.CanInspect(true, false, true, false, 900)
    && !InspectRules.CanInspect(true, false, true, true, 849), "inspect rejects contact, objectives, switching and empty guns");
Check(InspectRules.Cooldown(3) > InspectRules.Cooldown(0) && InspectRules.Chance("aggressive", false) > InspectRules.Chance("defensive", false), "inspect frequency follows rank and personality");

BuyObservation rifle = new(true, true, true, 3700), smg = new(true, false, true, 1700), saving = new(false, false, false, 0);
Check(BuyRules.Classify([rifle, rifle, rifle, rifle, saving]) == ActualBuy.Full, "four rifles of five are a full buy");
Check(BuyRules.Classify([smg, smg, smg, saving, saving]) == ActualBuy.Force, "bought smgs are never called an eco");
Check(BuyRules.Classify([saving, saving, saving, saving, saving]) == ActualBuy.Save, "nothing bought is a save");

const string Json = """
{ "map": "de_test", "zones": {},
  "spots": {
    "a1": {"zone":"A","pos":[1000,0,0],"look":[[0,0,0]],"kind":"anchor","min":0},
    "a2": {"zone":"A","pos":[1000,400,0],"look":[[0,0,0]],"kind":"awp","min":0},
    "a3": {"zone":"A","pos":[1000,800,0],"look":[[0,0,0]],"kind":"passive","min":20000},
    "m1": {"zone":"M","pos":[0,0,0],"look":[[500,0,0]],"kind":"rotator","min":0},
    "b1": {"zone":"B","pos":[-1000,0,0],"look":[[0,0,0]],"kind":"anchor","min":0},
    "b2": {"zone":"B","pos":[-1000,400,0],"look":[[0,0,0]],"kind":"aggressive","min":0},
    "bad": {"zone":"X","pos":[0,0,0],"look":[],"kind":"anchor","min":0}
  },
  "ct": [
    {"id":"221","kind":"default","w":[50,60,70,60],"slots":[["a1","a3"],["b1"],["m1"],["a2","a3"],["b2"]]},
    {"id":"stackb","kind":"stack_b","w":[50,20,10,0],"slots":[["b1"],["a1"],["b2"],["m1"],["a2"]]},
    {"id":"broken","kind":"default","w":[1,1,1,1],"slots":[["nowhere"]]}
  ],
  "ct_nades": [{"id":"mid","type":"smoke","target":[0,600,0],"radius":200,"zone":"M","when":"open","at":[4,10],"w":[0.1,0.5,0.8,1]}],
  "t": [
    {"id":"rush_b","site":"B","kind":"rush","w":[60,20,10,5],"stage":[],"go":[0,0],"nades":[],"hold":[[-1000,0,0]]},
    {"id":"exec_a","site":"A","kind":"exec","w":[5,20,40,60],"stage":[[[0,-900,0],[50,-900,0]],[[300,-900,0]]],"go":[35,60],
     "nades":[{"type":"smoke","target":[900,300,0],"radius":200,"need":true},{"type":"flash","target":[1000,0,0],"radius":200},{"type":"rocket","target":[0,0,0]}],"hold":[]}
  ] }
""";
var problems = new List<string>();
var book = SetupBook.Parse(Json, problems);
Check(problems.Count == 3, $"bad entries are named: {string.Join("; ", problems)}");
Check(book.Spots.Count == 6 && book.Ct.Count == 2 && book.T.Count == 2 && book.T[1].Nades.Length == 2, "the good entries stay");
Check(SetupBook.KeyFor("airport_alpine_v10", ["airport", "airport_alpine", "de_mirage"]) == "airport_alpine", "longest name wins");
Check(SetupBook.KeyFor("de_train", ["de_mirage"]) == null, "no file, no book");

// Weights by rank
Near(0.1, SetupRules.At(book.CtNades[0].W, 3000), 1e-4, "low");
Near(0.3, SetupRules.At(book.CtNades[0].W, 9000), 1e-4, "between low and mid");
Near(1, SetupRules.At(book.CtNades[0].W, 40000), 1e-4, "pro");
for (int e = 2000; e < 35000; e += 100)
    Check(SetupRules.Discipline(e + 100) >= SetupRules.Discipline(e) && SetupRules.UtilityUse(e + 100) >= SetupRules.UtilityUse(e), $"better ranks are not less disciplined at {e}");

// The shares of the attacks come out as they are written down
var rng = new Random(1);
int rush = Enumerable.Range(0, 20000).Count(_ => SetupRules.PickStrat(book, 13000, _ => true, rng)!.Id == "rush_b");
Near(0.5, rush / 20000.0, 0.02, "share of the rush at mid ranks");
Check(SetupRules.PickStrat(book, 13000, s => s.Site == "", rng) == null, "nothing fits");
Check(SetupRules.PickSetup(book, 32000, s => s.Kind == "stack_b", rng) == null, "weight 0 is never picked");

// Default setup: 2-1-2, both sites held from 10k on
Holder Bot(int slot, int elo, string role = "rifler", string home = "", float aggression = 0, bool ego = false) => new(slot, elo, role, home, aggression, ego, new Vector3(0, 3000, 0));
foreach (int elo in new[] { 3000, 5000, 10000, 15000, 20000, 32000 })
{
    int empty = 0, away = 0;
    for (int i = 0; i < 4000; i++)
    {
        var team = Enumerable.Range(0, 5).Select(s => Bot(s, elo, ego: s == 4)).ToList();
        var posts = SetupRules.Assign(book, book.Ct[0], team, rng);
        if (i < 200)
        {
            Check(posts.Count == 5 && posts.Select(p => p.Slot).Distinct().Count() == 5, "everybody has one place");
            Check(posts.Count(p => p.Spot.Zone == "A") == 2 && posts.Count(p => p.Spot.Zone == "B") == 2, "2-1-2");
            Check(posts.All(p => p.Spot.Min <= elo), $"places for better ranks stay free at {elo}");
            Check(posts.SelectMany(p => posts.Where(o => o.Slot != p.Slot).Select(o => Vector3.Distance(o.Spot.Pos, p.Spot.Pos))).All(d => d > 110), "nobody stands in somebody else");
        }
        var gone = SetupRules.Wanderers(posts, team, rng);
        away += gone.Count;
        if (new[] { "A", "B" }.Any(z => posts.All(p => p.Spot.Zone != z || gone.Contains(p.Slot)))) empty++;
    }
    Console.WriteLine($"  {elo}: {away / 20000.0:P1} of the CTs away, a site empty in {empty / 4000.0:P1} of the rounds");
    Check(elo < SetupRules.KeepsSites || empty == 0, $"no empty site at {elo}");
}
for (int n = 1; n <= 4; n++)
{
    var posts = SetupRules.Assign(book, book.Ct[0], Enumerable.Range(0, n).Select(s => Bot(s, 15000)).ToList(), rng);
    Check(posts.Count == n && (n < 2 || posts.Any(p => p.Spot.Zone == "A") && posts.Any(p => p.Spot.Zone == "B")), $"{n} players still hold both sites");
}
{
    var team = new List<Holder> { Bot(0, 20000, "awper", "A"), Bot(1, 20000, home: "B"), Bot(2, 20000, home: "B", aggression: 25), Bot(3, 20000, home: "A"), Bot(4, 20000, home: "M") };
    int awp = 0, home = 0;
    for (int i = 0; i < 500; i++)
    {
        var posts = SetupRules.Assign(book, book.Ct[0], team, rng);
        if (posts.Any(p => p.Slot == 0 && p.Spot.Id is "a2" or "a3")) awp++;
        home += posts.Count(p => team[p.Slot].Home == p.Spot.Zone);
    }
    Check(awp > 450, $"the AWP takes the long line: {awp} of 500");
    Check(home > 2400, $"players keep their site: {home} of 2500");
}

// Gaps
Vector3? Centre(string s) => s == "A" ? new Vector3(1000, 0, 0) : new Vector3(-1000, 0, 0);
Check(SetupRules.Gap([(1, "A", default), (2, "A", new(900, 0, 0)), (3, "M", default)], Centre) == (3, "B"), "mid fills the empty site");
Check(SetupRules.Gap([(1, "A", new(1000, 0, 0)), (2, "A", new(500, 0, 0))], Centre) == (2, "B"), "the closer one of two goes");
Check(SetupRules.Gap([(1, "A", default)], Centre) == null, "the last one stays");
Check(SetupRules.Gap([(1, "A", default), (2, "B", default)], Centre) == null, "no gap");

// Next place
Check(Enumerable.Range(0, 300).All(_ => SetupRules.Next(book.In("A", 30000), new(1000, 0, 0), [new(1000, 400, 0)], null, rng)!.Id == "a3"), "not onto a taken place");
Check(SetupRules.Next(book.In("A", 10000), new(1000, 0, 0), [new(1000, 400, 0)], null, rng) == null, "stays if there is no other place for his rank");

// Attack: groups
var stage = SetupRules.Stage(book.T[1], [(1, false), (2, true), (3, false), (4, false)], rng);
Check(stage.Count == 4 && stage[2].Y == -900 && stage[2].X < 100, "the bomb goes with the first group");

// Grenades
var lineups = new List<Lineup>
{
    new("s_far", "smoke", new(0, -2500, 0), Vector3.UnitX, new(900, 320, 0)), new("s_near", "smoke", new(100, -900, 0), Vector3.UnitX, new(950, 250, 0)),
    new("s_miss", "smoke", new(0, -900, 0), Vector3.UnitX, new(100, 100, 0)), new("f", "flash", new(200, -900, 0), Vector3.UnitX, new(1000, 50, 0)), new("f_far", "flash", new(5000, 0, 0), Vector3.UnitX, new(1000, 50, 0))
};
var throwers = new List<Thrower> { new(1, new(0, -1000, 0), new(1000, 0, 0), 2, ""), new(2, new(0, -3000, 0), new(1000, 0, 0), 2, "") };
var jobs = SetupRules.PlanThrows(lineups, book.T[1].Nades, throwers, 10, 1500, new Vector3(1000, 0, 0), 500, new HashSet<string> { "s_far" });
Check(jobs.Count == 2 && jobs[0].Lineup.Id == "s_near" && jobs[1].Lineup.Id == "f", $"right lineups: {string.Join(",", jobs.Select(j => j.Lineup.Id))}");
Check(SetupRules.PlanThrows(lineups, book.T[1].Nades, throwers, 10, 1500, null, 0, new HashSet<string> { "s_near" })[0] is { Lineup.Id: "s_far", Slot: 2 }, "a broken lineup is not used again");
Check(SetupRules.PlanThrows(lineups, book.T[1].Nades, throwers, 10, 1500, null, 0, new HashSet<string>(), new HashSet<(int, string)> { (1, "smoke"), (2, "smoke") }).All(j => j.Target.Type == "flash"), "only one smoke per player");
Check(SetupRules.PlanThrows(lineups, book.T[1].Nades, throwers.Select(t => t with { Free = 0 }).ToList(), 10, 1500, null, 0, new HashSet<string>()).Count == 0, "no money, no grenade");
Check(SetupRules.PlanThrows(lineups, book.T[1].Nades, throwers, 0.1f, 1500, null, 0, new HashSet<string>()).Count == 0, "too late for the way");
var read = SetupBook.ParseLineups("""[{"id":"x","mapName":"de_test","grenadeType":"Smoke","projectilePosition":{"x":1,"y":2,"z":70},"projectileVelocity":{"x":1,"y":0,"z":3},"landingPosition":{"x":9,"y":9,"z":9},"description":""},{"id":"y","mapName":"de_other","grenadeType":"he","projectilePosition":{"x":1,"y":2,"z":70},"projectileVelocity":{"x":1,"y":0,"z":3},"landingPosition":{"x":9,"y":9,"z":9}}]""", "de_test");
Check(read is [{ Id: "x", Type: "smoke", Stand.Z: 6 }], "lineup file");
string Molotov(int up) => $$$"""[{"id":"m","mapName":"de_test","grenadeType":"molotov","projectilePosition":{"x":0,"y":0,"z":64},"projectileVelocity":{"x":300,"y":0,"z":{{{up}}}},"landingPosition":{"x":500,"y":0,"z":0}}]""";
Check(SetupBook.ParseLineups(Molotov(200), "de_test").Count == 1 && SetupBook.ParseLineups(Molotov(690), "de_test").Count == 0, "a molotov that bursts in the air is no lineup");

foreach (int elo in new[] { 5000, 13000, 22000, 32000 })
{
    var many = Enumerable.Range(0, 14).Select(i => new NadeTarget($"n{i}", "smoke", default, 1, "A", "open", 0, 9, i == 0 ? [1, 1, 1, 1] : [0.1f, 0.2f, 0.3f, 0.3f], false)).ToList();
    var p = SetupRules.OpeningChances(many, elo);
    Near(SetupRules.OpeningNades(elo), p.Sum(), 0.15, $"opening grenades at {elo}");
    Check(p.All(x => x is >= 0 and <= 0.96f) && p[0] >= p[1], "common ones stay common");
}
Check(SetupRules.OpeningChances([], 9000).Length == 0, "no opening grenades");

// Every real file
var assembly = Assembly.GetExecutingAssembly();
foreach (string name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("setups/")).Order())
{
    using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
    var bad = new List<string>();
    var map = SetupBook.Parse(reader.ReadToEnd(), bad);
    Check(bad.Count == 0, $"{name}: {string.Join("; ", bad.Take(5))}");
    Check(map.Map == name["setups/".Length..], $"{name}: map is {map.Map}");
    Check(map.Ct.Any(s => s.Kind == "default"), $"{name}: has a default setup");
    foreach (var s in map.Spots.Values) Check(s.Look.Length > 0 && s.Look.All(l => Vector3.Distance(l, s.Pos) > 100), $"{name}: {s.Id} watches something");
    foreach (var s in map.Ct)
    {
        var zones = s.Slots.Select(x => map.Spots[x[0]].Zone).ToList();
        Check(s.Slots.Length == 5, $"{name}: {s.Id} has five places");
        Check(zones.Contains("A") && zones.Contains("B") || s.Kind is "stack_a" or "stack_b" or "anti_eco", $"{name}: {s.Id} holds both sites");
        if (s.Kind == "default") Check(zones.Take(2).Distinct().Count() == 2 && !zones.Take(2).Contains("M"), $"{name}: {s.Id} fills both sites first");
        foreach (var slot in s.Slots) Check(slot.Select(x => map.Spots[x].Zone).Distinct().Count() == 1, $"{name}: {s.Id} one slot, one zone");
        foreach (int elo in new[] { 5000, 13000, 22000, 32000 })
        {
            var posts = SetupRules.Assign(map, s, Enumerable.Range(0, 5).Select(i => Bot(i, elo)).ToList(), rng);
            Check(posts.SelectMany(p => posts.Where(o => o.Slot != p.Slot).Select(o => Vector3.Distance(o.Spot.Pos, p.Spot.Pos))).All(d => d > 60), $"{name}: {s.Id} at {elo}: two players at one place");
        }
    }
    foreach (string kind in new[] { "rush", "exec", "default" }) Check(map.T.Any(t => t.Kind == kind), $"{name}: has {kind}");
    foreach (var t in map.T)
    {
        Check(SetupRules.TacticOf(t.Kind).Length > 0, $"{name}: {t.Id} kind {t.Kind}");
        Check(t.Site.Length > 0 || t.Kind is "default", $"{name}: {t.Id} has a site");
        Check(t.GoFrom <= t.GoTo && t.GoTo < 100, $"{name}: {t.Id} goes in time");
        Check(t.Kind == "rush" || t.Stage.Length > 0, $"{name}: {t.Id} has a meeting point");
        Check(t.Site.Length == 0 || t.Hold.Length >= 3, $"{name}: {t.Id} has places after the plant");
    }
    for (int i = 0; i < 4; i++) Check(map.T.Sum(t => t.W[i]) > 0 && map.Ct.Sum(t => t.W[i]) > 0, $"{name}: weights of rank group {i}");
    Console.WriteLine($"  {name}: {map.Spots.Count} places, {map.Ct.Count} setups, {map.CtNades.Count} CT grenades, {map.T.Count} attacks");
}

// Findings of the review from 25 December 2026
{
    var twice = SetupBook.Parse("""{"map":"x","spots":{"a":{"zone":"A","pos":[0,0,0],"look":[[1,0,0]],"kind":"anchor"},"b":{"zone":"B","pos":[9000,0,0],"look":[[1,0,0]],"kind":"anchor"}},"ct":[{"id":"d","kind":"default","w":[1,1,1,1],"slots":[["a","a"],["b","b","a"]]}]} """, new List<string>());
    Check(twice.Ct.Count == 1 && twice.Ct[0].Slots[0].Length == 1 && twice.Ct[0].Slots[1].Length == 2, "a place named twice in a slot counts once");

    // A human (slot -1) stands closer to the empty site, but only a bot can be sent.
    Check(SetupRules.Gap([(-1, "A", new(0, 0, 0)), (3, "A", new(900, 0, 0))], Centre) is (3, "B"), "a bot fills the gap, not the human");
    Check(SetupRules.Gap([(1, "A", new(900, 0, 0)), (2, "-", new(0, 0, 0)), (3, "-", new(0, 0, 0))], Centre) == null, "players without a zone are not spare");
    Check(SetupRules.Gap([(-1, "B", new(0, 0, 0)), (3, "A", new(900, 0, 0)), (4, "A", new(900, 0, 0))], Centre) == null, "a site held by a human is not empty");

    const string flat = """[{"id":"1","mapName":"m","grenadeType":"smoke","projectilePosition":{"x":0,"y":0,"z":64},"projectileVelocity":{"x":0,"y":0,"z":0},"landingPosition":{"x":9,"y":0,"z":0}}, {"id":"2","mapName":"m","grenadeType":"smoke","projectilePosition":{"x":0,"y":0,"z":64},"projectileVelocity":{"x":300,"y":0,"z":200},"landingPosition":{"x":900,"y":0,"z":0}}] """;
    Check(SetupBook.ParseLineups(flat, "m") is [{ Id: "2" }], "a lineup without a direction is left out");
}

// Findings of the test matches from 25 December 2026
{
    Check(SetupRules.CloseEnough(NavMode.Throw, 100) && !SetupRules.CloseEnough(NavMode.Throw, 130) && SetupRules.CloseEnough(NavMode.Post, 150) && !SetupRules.CloseEnough(NavMode.Post, 221), "who circles around his place stops there");
    // Dust2, under A: three CTs ran against the ledge for up to 70 seconds.
    var loop = new LoopWatch();
    int found = -1;
    for (int i = 0; i < 100 && found < 0; i++) if (loop.Add(new(680 + 28 * MathF.Sin(i * 0.5f), 2293, -30))) found = i;
    Check(found is >= 49 and <= 55, $"running on the spot is noticed after 5 seconds ({found})");
    loop.Clear();
    Check(!Enumerable.Range(0, 200).Any(i => loop.Add(new(i * 24, 0, 0))), "a run is no loop");
    loop.Clear();
    Check(!Enumerable.Range(0, 200).Any(i => loop.Add(new(MathF.Sin(i) * 3, 0, 0))), "standing with small steps is no loop");
    loop.Clear();
    Check(!Enumerable.Range(0, 200).Any(i => loop.Add(new(i % 40 < 6 ? 20 * (i % 40) : 120 * 1f, 0, 0))), "one step to the side now and then is no loop");

    const float at = SetupRules.ThrowRadius;
    Check(SetupRules.Arrived(NavMode.Throw, 45, at, false, 0f), "close enough for the exact lineup");
    Check(!SetupRules.Arrived(NavMode.Throw, 75, at, false, 0.2f), "still walking: he gets closer");
    Check(SetupRules.Arrived(NavMode.Throw, 75, at, false, 1.5f), "cannot get closer, so he throws from where he is");
    Check(SetupRules.Arrived(NavMode.Throw, 75, at, true, 0f), "drifted while waiting");
    Check(!SetupRules.Arrived(NavMode.Throw, 90, at, true, 9f), "never outside of what the grenade plugin accepts");
    Check(SetupRules.Arrived(NavMode.Post, 120, 70, true, 0f) && !SetupRules.Arrived(NavMode.Post, 120, 70, false, 9f), "a post allows some drift only for who was there");

    foreach (var res in typeof(Program).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("setups/")))
    {
        using var file = new StreamReader(typeof(Program).Assembly.GetManifestResourceStream(res)!);
        var maps = SetupBook.Parse(file.ReadToEnd(), new List<string>());
        foreach (string site in new[] { "A", "B" })
        {
            var kinds = Enumerable.Range(0, 4000).Select(_ => SetupRules.PickAfterDefault(maps, 15000, site, rng)!).ToList();
            Check(kinds.All(k => k.Site == site), $"{res}: the attack after a default goes to {site}");
            float contact = kinds.Count(k => k.Kind == "contact") / 4000f;
            Check(contact is > 0.1f and < 0.65f, $"{res} {site}: {contact:P0} of the attacks after a default without smokes");
        }
    }
}

Console.WriteLine($"SetupTests: {checks} checks, {failed} failed");
return failed == 0 ? 0 : 1;
