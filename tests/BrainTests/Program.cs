using System.Numerics;
using System.Text.RegularExpressions;
using HumanBots;

int checks = 0, failed = 0;
void Check(bool ok, string what)
{
    checks++;
    if (ok) return;
    failed++;
    Console.WriteLine($"  FAIL {what}");
}

Check(VisibilityRules.Classify(float.NaN, false, false, false) == LineStatus.Unknown &&
    VisibilityRules.Classify(1.01f, true, false, true) == LineStatus.Unknown, "invalid trace cannot confirm a contact");
Check(VisibilityRules.Classify(0.999f, true, false, false) == LineStatus.Blocked &&
    VisibilityRules.Classify(0.999f, false, false, false) == LineStatus.Blocked &&
    VisibilityRules.Classify(1, true, false, false) == LineStatus.Blocked &&
    VisibilityRules.Classify(0.2f, true, true, true) == LineStatus.Blocked, "thin blockers and solid starts block even on a target hit");
Check(VisibilityRules.Classify(0.95f, true, false, true) == LineStatus.Clear &&
    VisibilityRules.Classify(1, false, false, false) == LineStatus.Clear, "first hit is the target or the segment is unobstructed");
Check(VisibilityRules.Combine(LineStatus.Unknown, LineStatus.Blocked) == LineStatus.Unknown &&
    VisibilityRules.Combine(LineStatus.Blocked, LineStatus.Blocked) == LineStatus.Blocked &&
    VisibilityRules.Combine(LineStatus.Unknown, LineStatus.Clear) == LineStatus.Clear &&
    VisibilityRules.Combine(LineStatus.Blocked, LineStatus.Clear) == LineStatus.Clear, "head and chest distinguish obstruction, recovery and trace outage");
Check(VisibilityRules.HoldFire(LineStatus.Blocked, LineStatus.Unknown) &&
    VisibilityRules.HoldFire(LineStatus.Clear, LineStatus.Blocked) &&
    !VisibilityRules.HoldFire(LineStatus.Unknown, LineStatus.Unknown) &&
    !VisibilityRules.HoldFire(LineStatus.Clear, LineStatus.Clear), "measured blockers inhibit fire and clear or unavailable traces do not renew the hold");
Check(VisibilityRules.AimDepth(new(120, 0, 18), Vector3.UnitX) == 120 &&
    VisibilityRules.AimDepth(new(120, 25, 0), Vector3.UnitX) == 0 &&
    VisibilityRules.AimDepth(new(-120, 0, 0), Vector3.UnitX) == 0, "aim probes nearby cover without testing behind or sideways at unrelated targets");
{
    float width = LookPhysics.Width(800);
    Check(LookPhysics.Travel(15000, 0.5f, width) == 0 && LookPhysics.Travel(15000, 5, width) > 0, "preaim skips travel");
    Check(LookPhysics.Travel(3000, 90, width) > LookPhysics.Travel(15000, 90, width) &&
        LookPhysics.Travel(15000, 90, width) > LookPhysics.Travel(32000, 90, width), "swing speed by aim skill");
    Check(LookPhysics.Profile(3000).Mass > LookPhysics.Profile(15000).Mass &&
        LookPhysics.Profile(32000).Mass < 1 && LookPhysics.Reaction(0.15f) < 0.15f, "weighted aim and shorter reaction");
    Check(LookPhysics.AwaitCone(12, width, 0.2f, false) && !LookPhysics.AwaitCone(1, width, 0.2f, false)
        && !LookPhysics.AwaitCone(12, width, 0.2f, true), "cone entry and panic");
    // Fire cone widens with rank AimFocusInitial so bots do not freeze waiting for <2 deg while aiming 3.8..6.5 deg off-center.
    Check(LookPhysics.ConeRadius(width, 3.8f) > 3.0f && !LookPhysics.AwaitCone(3.1f, width, 0.05f, false, 3.8f), "20k focus cone does not deadlock trigger");
    Check(LookPhysics.ConeRadius(width, 6.5f) > LookPhysics.ConeRadius(width, 3.8f) && LookPhysics.ConeRadius(width, 0.9f) == 2.5f, "fire cone scales with focus and floors at 2.5 deg");
    Check(LookPhysics.Travel(20000, 3.0f, width, 3.8f) == 0f && LookPhysics.Travel(20000, 18f, width, 3.8f) > 0f, "20k micro-error inside focus cone skips travel delay");
    Check(LookPhysics.LongestAim <= 0.40f, "longest aim fallback stays responsive");
    // ---- first reaction, then the way of the crosshair, then the finger ----
    // The old rule took the longest of the parts, so a turn of 90 degrees hid the click completely.
    foreach (int elo in new[] { 5000, 15000, 32000 })
    {
        const float click = 0.06f, doubt = 0.04f;
        float ready = LookPhysics.FirstShot(0f, LookPhysics.Travel(elo, 0.5f, width), click, 0f);
        Check(ready == click, $"{elo}: with the crosshair on him only the click is left after the reaction");
        foreach (float degrees in new[] { 8f, 30f, 90f, 175f })
        {
            float way = LookPhysics.Travel(elo, degrees, width), all = LookPhysics.FirstShot(0f, way, click, doubt);
            Check(MathF.Abs(all - (way + click + doubt)) < 1e-5f && all > MathF.Max(way, click) + doubt, $"{elo}: {degrees} degrees, the parts add up ({all:0.000} s)");
        }
        Check(LookPhysics.FirstShot(0.5f, 0.1f, click, 0f) == 0.5f && LookPhysics.FirstShot(0.05f, 0.1f, click, 0f) > 0.15f, "coming to a stop runs beside it");
    }
    Check(LookPhysics.FirstShot(0, LookPhysics.Travel(5000, 90, width), 0.06f, 0) > LookPhysics.FirstShot(0, LookPhysics.Travel(15000, 90, width), 0.06f, 0) + 0.05f, "a lower rank needs longer for the same turn");
    // Slower than planned: the crosshair arrives at 0.40 s, the finger follows 0.06 s later.
    Check(LookPhysics.HoldTrigger(0.39f, -1f, 0.06f) && LookPhysics.HoldTrigger(0.45f, 0.40f, 0.06f) && !LookPhysics.HoldTrigger(0.461f, 0.40f, 0.06f), "no shot in the moment of arrival");
    // The spring itself: rank decides how fast 90 degrees are done, and it never swings past him.
    int Ticks(int elo) { var s = LookPhysics.ForElo(elo, elo); for (int n = 1; n < 128; n++) if (LookPhysics.SimulateTurn(90, s.AccelAtk, s.StiffAtk, s.DampAtk, n / 64f).FinalError < 4f) return n; return 128; }
    Check(Ticks(5000) > Ticks(15000) && Ticks(15000) > Ticks(25000), $"90 degrees take {Ticks(5000) / 64f:0.00}/{Ticks(15000) / 64f:0.00}/{Ticks(25000) / 64f:0.00} s at 5k/15k/25k");
    Console.WriteLine($"p15k travel 0/30/90 at 800u: {LookPhysics.Travel(15000,0,width):F3}/{LookPhysics.Travel(15000,30,width):F3}/{LookPhysics.Travel(15000,90,width):F3}");
}
Check(AirRules.JumpStart(true, false, 290, false, 20) &&
    !AirRules.JumpStart(true, false, -20, false, 0) && !AirRules.JumpStart(true, false, 290, true, 0)
    && !AirRules.JumpStart(true, false, 290, false, 100), "jump excludes fall ladder and knockback");
Check(AirRules.SamePlace(default, new(20,0,0)) && !AirRules.SamePlace(default, new(20,0,40)) && !AirRules.SamePlace(default, new(120,0,0)), "landed where he took off");
{
    // ---- jumps: a bot whose way does not get on wants to jump in every tick for two minutes ----
    // push = how far a try moves him, turn = how he turns between two tries. Every jump takes 0.75 s.
    int Jumps(JumpReason reason, float speed, Vector3 push, int elo = 15000, float seconds = 120f, Func<float, JumpReason>? later = null)
    {
        var gate = new JumpGate();
        var at = new Vector3(1000, 1000, 0);
        int n = 0;
        float land = -1f;
        for (int tick = 0; tick < seconds * 64f; tick++)
        {
            float now = tick / 64f;
            if (land >= 0f) { if (now < land) continue; at += push; gate.Land(at, now); land = -1f; }
            if (!gate.Allows(at, speed, later?.Invoke(now) ?? reason, now, elo)) continue;
            gate.TakeOff(at, now);
            n++;
            land = now + 0.75f;
        }
        return n;
    }
    Check(Jumps(JumpReason.None, 0f, default) == 0, "on open ground nobody jumps on the spot");
    Check(Jumps(JumpReason.None, 60f, new(20, 0, 0)) == 0, "nor at walking pace");
    int stuck = Jumps(JumpReason.Vault, 0f, default);
    Check(stuck is >= 2 and <= 36, $"at a crate he does not get on: {stuck} jumps in two minutes instead of 150");
    int wobble = Jumps(JumpReason.Vault, 0f, new(3, 0, 0));
    Check(wobble <= 40, $"moving a little between two tries is no way around it: {wobble}");
    Check(Jumps(JumpReason.Vault, 0f, new(70, 0, 45), seconds: 3.4f) == 5, "from crate to crate without a pause, e.g. over the cabin of the lift");
    Check(Jumps(JumpReason.None, 230f, new(200, 0, 0), seconds: 4f) >= 3, "with a run-up he jumps as before");
    Check(Jumps(JumpReason.Vault, 0f, default, 5000) <= stuck && Jumps(JumpReason.Vault, 0f, default, 32000) >= stuck, "better players try again sooner");
    var twice = new JumpGate();
    for (int i = 0; i < 2; i++) { twice.TakeOff(default, i * 2f); twice.Land(new(5, 0, 0), i * 2f + 0.7f); }
    Check(twice.Blocked(new(100, 0, 0), 3f) && !twice.Blocked(new(300, 0, 0), 3f) && !twice.Blocked(default, 8f), "after two failures this place is closed for five seconds");
    Check(twice.TakeRedirect(3f) && !twice.TakeRedirect(3f), "and he gets another way once");
    twice.TakeOff(new(500, 0, 0), 4f); twice.Land(new(500, 0, 40), 4.7f);
    Check(twice.Fails == 0, "a jump that leads somewhere ends it");

    // ---- is there something to jump on? walls: from, to = height, far = distance ----
    Func<float, float> Room(params (float From, float To, float Far)[] walls) => z => walls.Where(w => z >= w.From && z <= w.To).Select(w => w.Far).DefaultIfEmpty(60f).Min();
    Check(!AirRules.Vault(Room()) && !AirRules.Vault(Room((0, 300, 20))), "open ground and a wall are no reason");
    Check(AirRules.Vault(Room((0, 40, 20))) && AirRules.Vault(Room((0, 64, 20))), "a crate is");
    Check(!AirRules.Vault(Room((0, 16, 20))) && !AirRules.Vault(Room((0, 80, 20))), "a step he walks up is not, and neither is a crate that is too high");
    Check(AirRules.Vault(Room((0, 40, 20), (96, 300, 20))) && !AirRules.Vault(Room((0, 40, 20), (70, 300, 20))), "into a vent he fits, into a slot he does not");
    Check(!AirRules.Vault(Room((0, 40, 55))), "not yet close enough");
    foreach (float rise in new[] { 48f, 38f, 42f }) Check(AirRules.Vault(Room((0, rise, 30))), $"lift cabin and door drive, {rise} units up");
    Check(AirRules.Unstick(0.3f, 0) == StuckMove.Wait && AirRules.Unstick(0.8f, 0) == StuckMove.Step && AirRules.Unstick(0.8f, 1) == StuckMove.Wait
        && AirRules.Unstick(1.8f, 1) == StuckMove.Step && AirRules.Unstick(3.1f, 2) == StuckMove.OtherWay, "stuck: a step, another one, another way");
}
Check(AirRules.Cooldown(3000) == 2.5f && AirRules.Cooldown(32000) == 1.2f, "jump retry by rank");
foreach (int count in new[] { 9, 10, 12, 16, 63 })
{
    int cycle = Math.Max(6, (count + 1) / 2);
    for (int tick = 0; tick < cycle; tick++)
        Check(Enumerable.Range(0,count).Count(i => Anticipation.Due(tick, i, count)) <= 2, "routine budget per tick");
    for (int i = 0; i < count; i++)
        Check(Enumerable.Range(0,cycle).Count(tick => Anticipation.Due(tick, i, count)) == 1, "no routine starvation");
}
{
    var graph = new NavGraph();
    graph.Add(1, [new(-40,-40,0),new(40,40,0)], [new(2,new(40,0,0)),new(3,new(0,40,0)),new(4,new(40,0,180))]);
    graph.Add(2, [new(40,-40,0),new(120,40,0)], [new(5,new(120,0,0))]);
    graph.Add(3, [new(-40,40,0),new(40,120,0)], []);
    graph.Add(4, [new(-40,-40,180),new(40,40,180)], []);
    graph.Add(5, [new(120,-40,0),new(200,40,0)], []);
    Check(graph.Takeoff(default, 0) == (1,2) && graph.Takeoff(default, 90) == (1,3), "takeoff edge from heading");
    var track = new Observation(7,new(-20,0,0),0,default).See(7,default,0.1f);
    Check(track.Velocity.X == 200 && track.See(8,new(10,0,0),0.2f).Velocity == default, "only consecutive personal sightings");
    Check(graph.Predict(track,0.3f,15000) == new Vector3(40,0,0), "fork follows observed motion");
    Check(graph.Predict(track,0.7f,15000) == new Vector3(120,0,0), "directed two-edge reach");
    Check(graph.Predict(track,0.3f,5000) == null && graph.Predict(track,2,15000) == null, "prediction rank and expiry");
    Check(graph.Predict(track with { Velocity = new(-200,0,0), Point = new(160,0,0) },0.7f,32000) == null, "one-way edge cannot reverse");
    Check(graph.Predict(track with { Point = new(0,0,180) },0.3f,32000) == null, "lift floor isolated");
    Check(graph.Predict(track with { Velocity = default },0.3f,32000) == null, "stationary observation does not predict");
    {
        // ---- where can he come out by now? ----
        // A corridor along Y behind a wall at X = 100, with doors at Y = 200, 600 and 1000 into the room where the bot stands.
        // areas 1..12 = corridor pieces of 100 units, 21, 22, 23 = doors, 31 = the room. A lift shaft at the end leads up, but not back down.
        var ways = new NavGraph();
        for (int i = 1; i <= 12; i++)
        {
            var links = new List<NavLink>();
            if (i > 1) links.Add(new(i - 1, new(0, (i - 1) * 100, 0)));
            if (i < 12) links.Add(new(i + 1, new(0, i * 100, 0)));
            if (i is 3 or 7 or 11) links.Add(new(i == 3 ? 21 : i == 7 ? 22 : 23, new(50, i * 100 - 50, 0)));
            if (i == 12) links.Add(new(40, new(0, 1200, 0)));
            ways.Add(i, [new(-50, (i - 1) * 100, 0), new(50, i * 100, 0)], links.ToArray());
        }
        for (int d = 0; d < 3; d++) ways.Add(21 + d, [new(50, 200 + d * 400, 0), new(150, 300 + d * 400, 0)], [new(31, new(150, 250 + d * 400, 0))]);
        ways.Add(31, [new(150, -200, 0), new(900, 1400, 0)], []);
        ways.Add(40, [new(-50, 1200, 0), new(50, 1300, 40)], []);
        Vector3 watcher = new(800, 600, 0), lost = new(0, 250, 0), north = new(0, 230, 0);
        int asked = 0;
        // From the room he sees the doors from their threshold on, never the corridor.
        bool Sight(Vector3 p) { asked++; return p.X > 100f; }
        float DoorAt(Vector3? p) => p is { } q ? MathF.Round((q.Y - 250f) / 400f) : -1f;
        var field = ways.Walk(lost, 1500f)!;
        Check(field.Steps.Count == 17 && MathF.Abs(ways.CostTo(field, new(0, 1150, 0))!.Value - 900f) < 5f, $"ways on foot: {field.Steps.Count} areas");
        Check(DoorAt(ways.Emerge(field, watcher, north, 0.3f, Sight)) == 0f, "just gone: the door right next to him");
        Check(DoorAt(ways.Emerge(field, watcher, north, 1.6f, Sight)) == 1f, "1.6 s at 230 units: the second door");
        Check(DoorAt(ways.Emerge(field, watcher, north, 3.4f, Sight)) == 2f, "3.4 s: the third one");
        Check(DoorAt(ways.Emerge(field, watcher, north * 0.5f, 1.6f, Sight)) == 0f || DoorAt(ways.Emerge(field, watcher, north * 0.5f, 3.4f, Sight)) == 1f, "a slow enemy does not get as far");
        Check(ways.Emerge(field, watcher, north, 1.6f, Sight) is { X: 150f }, "he waits at the opening, not in the middle of the wall");
        var back = ways.Walk(new(0, 650, 0), 1500f)!;
        Check(DoorAt(ways.Emerge(back, watcher, new(0, -230, 0), 1.7f, Sight)) == 0f && DoorAt(ways.Emerge(back, watcher, new(0, 230, 0), 1.7f, Sight)) == 2f, "same place, other direction: other door");
        asked = 0;
        Check(ways.Emerge(field, watcher, north, 1.6f, p => { asked++; return false; }) == null && asked <= 12, $"no opening in sight: no guess, {asked} rays");
        // Known angles: near through the wall, but far on foot.
        Check(ways.Reaches(field, new(0, 450, 0), 0.3f) && !ways.Reaches(field, new(0, 1150, 0), 0.5f) && ways.Reaches(field, new(0, 1150, 0), 3.2f), "an angle counts from the moment he can be there");
        Check(ways.Reaches(field, new(5000, 5000, 0), 0.5f), "no nav there: nobody can rule it out");
        Check(ways.CostTo(ways.Walk(new(0, 1250, 20), 1500f)!, lost) == null, "one-way links stay one-way");
        Check(ways.Walk(new(0, 0, 900), 500f) == null, "no floor, no way");
        Check(ways.Climbs(new(0, 1190, -30)) == false && NavGraph.Horizon(5000) == 0f, "low ranks do not predict at all");
        var ledge = new NavGraph();
        ledge.Add(1, [new(0, 0, 0), new(100, 100, 0)], [new(2, new(100, 50, 0))]);
        ledge.Add(2, [new(100, 0, 48), new(200, 100, 48)], []);
        Check(ledge.Climbs(new(70, 50, 0)) && !ledge.Climbs(new(20, 50, 0)) && !ledge.Climbs(new(150, 50, 48)), "the way goes up right next to him");
    }
    foreach (string file in args)
    {
        var loaded = NavReader.Read(file);
        Check(loaded.Count > 0, "real VPK nav graph");
        // Every way through a real map: how long it takes, and whether the exits are places on the ground.
        var places = loaded.Centers().Where((_, i) => i % 7 == 0).ToList();
        var pick = new Random(5);
        double walk = 0, guess = 0, worstWalk = 0; int exits = 0, asks = 0;
        for (int i = 0; i < 400; i++)
        {
            var from = places[pick.Next(places.Count)];
            var own = places[pick.Next(places.Count)];
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var f = loaded.Walk(from, 1500f);
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            walk += ms; if (i > 20) worstWalk = Math.Max(worstWalk, ms);
            if (f == null) continue;
            t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            for (float age = 0.4f; age < 3f; age += 0.4f)
            {
                asks++;
                if (loaded.Emerge(f, own, default, age, p => ((int)p.X & 3) == 0) is not { } way) continue;
                exits++;
                Check(loaded.Reaches(f, way, age + 1f), "an exit is always in reach");
            }
            guess += System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        }
        Console.WriteLine($"OK NAV ways: {walk / 400:0.000} ms each (max {worstWalk:0.00}), exits {guess / asks:0.0000} ms, found {exits} of {asks}");
        Console.WriteLine($"NAV {Path.GetFileName(file)}: {loaded.Count} static player areas");
    }
}
using var reader = new StreamReader(System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("plugin.cs")!);
var ranks = Regex.Matches(reader.ReadToEnd(), """\["(\w+)"\]\s*= new\("\w+",\s*"[^"]+",\s*(\d+),""").ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value));
Check(ranks.Count == 13, $"13 ranks, got {ranks.Count}");
string[] roles = ["entry", "awper", "rifler", "lurker", "support"];
var skills = Enum.GetValues<Skill>();
Check(skills.Length == SkillSet.Count, "skill count");
Check(MathF.Abs(skills.Sum(SkillRules.WeightOf) - 1f) < 1e-4f, "weights sum to 1");

// ---- skill profiles ----
foreach (var (id, elo) in ranks)
{
    var flat = SkillRules.Flat(elo);
    Check(flat.IsFlat && skills.All(s => flat.EloOf(s) == elo), $"{id}: flat keeps the rank");
    // The inverse curve agrees with the curve to 1 percent (outside the table it is clamped).
    int back = SkillRules.EloAt(SkillRules.MeanOf(elo)), want = elo;
    Check(Math.Abs(back - want) <= want / 100, $"{id}: Elo {want} came back as {back}");
}

var rng = new Random(7);
float lastTotal = 0f, lastSaturated = -1f;
Console.WriteLine("  Elo    total  best  worst  spread  skills>=80");
foreach (int elo in ranks.Values.Distinct().Order())
{
    var sets = Enumerable.Range(0, 2000).Select(i => SkillRules.Roll(elo, roles[i % 5], rng)).ToList();
    float mean = SkillRules.MeanOf(elo);
    Check(sets.All(s => MathF.Abs(s.Total - mean) < 0.006f), $"{elo}: same budget for everybody");
    Check(sets.All(s => skills.All(k => s[k] is >= SkillRules.Lowest and <= SkillRules.Highest)), $"{elo}: levels in range");
    float best = sets.Average(s => s[s.Best]), worst = sets.Average(s => s[s.Worst]);
    float saturated = sets.Average(s => skills.Count(k => s[k] >= 0.80f) / (float)SkillSet.Count);
    Check(mean > lastTotal, $"{elo}: more than the rank below");
    Check(saturated >= lastSaturated - 0.001f, $"{elo}: at least as many skills saturated as the rank below");
    Check(best - worst > (elo >= 32000 ? 0.03f : elo >= 25000 ? 0.12f : 0.2f), $"{elo}: strong and weak sides ({best - worst:0.00})");
    if (elo is >= 5000 and <= 20000)
        Check(sets.Count(s => s[s.Best] > SkillRules.MeanOf(elo + 5000)) > sets.Count * 0.45, $"{elo}: the strong side is often worth a higher rank");
    // Strong and weak sides cancel out: on average every skill plays like the rank.
    double played = sets.Average(s => skills.Sum(k => s.EloOf(k) * (double)SkillRules.WeightOf(k)));
    Check(Math.Abs(played - elo) < elo * 0.06 + 150, $"{elo}: plays like {played:0} on average");
    Console.WriteLine(FormattableString.Invariant($"  {elo,5}  {mean * 100,4:0}  {best * 100,4:0}  {worst * 100,4:0}   {(best - worst) * 100,4:0}    {saturated * 100,4:0} %"));
    (lastTotal, lastSaturated) = (mean, saturated);
}
{
    float Avg(string role, Skill s) => Enumerable.Range(0, 3000).Average(_ => SkillRules.Roll(15000, role, rng)[s]);
    Check(Avg("awper", Skill.Spray) < Avg("rifler", Skill.Spray) - 0.1f, "awpers spray worse than riflers");
    Check(Avg("support", Skill.Utility) > Avg("entry", Skill.Utility) + 0.05f, "supports use utility better");
    var none = SkillRules.Roll(15000, "", new Random(1));
    var pairs = Enumerable.Range(0, 500).Select(i => (Plus: SkillRules.Roll(15000, "", new Random(i), new Dictionary<Skill, float> { [Skill.Aim] = 1f }), None: SkillRules.Roll(15000, "", new Random(i)))).ToList();
    Check(pairs.Average(p => p.Plus[Skill.Aim] - p.None[Skill.Aim]) > 0.08f && pairs.All(p => MathF.Abs(p.Plus.Total - p.None.Total) < 0.01f), "a bias shifts, but costs somewhere else");
    Check(SkillRules.Roll(15000, "", new Random(1), form: 0.07f).Total > none.Total, "a good day");
}

// ---- learned angles ----
var memory = new AngleMemory();
Vector3 here = new(100, 100, 0), left = new(1000, 900, 0), right = new(1000, -900, 0);
for (int i = 0; i < 9; i++) memory.Learn(here, true, left + new Vector3(i * 3, 0, 0));
for (int i = 0; i < 3; i++) memory.Learn(here, true, right);
var angles = memory.From(here, true);
Check(angles.Count == 2, $"two angles, got {angles.Count}");
Check(Vector3.Distance(angles[0].Pos, left) < 40 && angles[0].Share > angles[1].Share, "the common one first");
Check(angles.Sum(a => a.Share) < 1f, "something unknown stays");
Check(memory.From(here, false).Count == 0, "the other side has other angles");
Check(memory.From(here with { Z = 300 }, true).Count == 0, "another floor has other angles");
Check(memory.From(here + new Vector3(3000, 0, 0), true).Count == 0, "unknown place");
var copy = new AngleMemory();
Check(copy.Load(memory.ToJson()) == 1 && !copy.Changed && memory.Changed, "saved and loaded, but only marked as saved by the caller");
Check(new AngleMemory().Load("""[null, {"k":[1,2,3],"cell":null}, {"k":null}, {"k":[1,2,3],"cell":{"spots":null}}, {"k":[1,2,3],"ct":true,"cell":{"x":1,"y":1,"z":1,"used":1,"spots":[null,{"x":5,"y":5,"z":5,"n":1}]}}]""") == 1, "broken rows are skipped");
Check(copy.From(here, true).Select(a => a.Id).SequenceEqual(angles.Select(a => a.Id)), "same angles after loading");
for (int i = 0; i < 500; i++) copy.Learn(here, true, right);
Check(Vector3.Distance(copy.From(here, true)[0].Pos, right) < 40 && copy.From(here, true).All(a => a.Share <= 1f), "habits change");
memory.Learn(here + new Vector3(500, 0, 0), true, left);
Check(memory.Watching(left, true, here, 150, 850).Count() == 1, "another place that watches the same corner");
Check(!memory.Watching(left, true, here, 600, 850).Any() && !memory.Watching(left, false, here, 150, 850).Any(), "too close or the wrong side");

{
    // The id of a corner does not change while its average moves or when he walks into the next place.
    var ids = new AngleMemory();
    Vector3 corner = new(1095, 900, 0);
    ids.Learn(here, true, corner);
    int first = ids.From(here, true)[0].Id;
    var next = here + new Vector3(150, 0, 0);
    for (int i = 0; i < 20; i++) ids.Learn(next, true, corner + new Vector3(60, 0, 0));
    Check(ids.From(next, true)[0].Id == first && ids.From(here, true)[0].Id == first, "stable id of a corner");

    // Common and unusual places stay different after many matches.
    var used = new AngleMemory();
    var odd = here + new Vector3(500, 0, 0);
    for (int i = 0; i < 700; i++) { used.Learn(here, true, left); if (i % 6 == 0) used.Learn(odd, true, left); }
    Check(used.Usual(here, true) > 0.99f && used.Usual(odd, true) < 0.4f, $"unusual places stay unusual ({used.Usual(odd, true):0.00})");

    // A full memory still learns.
    var full = new AngleMemory();
    for (int i = 0; i < 1500; i++) full.Learn(new(i % 50 * 400, i / 50 * 400, 0), true, left);
    for (int i = 0; i < 20; i++) full.Learn(new(-4000 - i * 600, 0, 0), true, right);
    Check(Enumerable.Range(0, 20).All(i => full.From(new(-4000 - i * 600, 0, 0), true).Count > 0) && full.Cells <= 1500, "a full memory still learns");
}

// ---- match memory ----
var reads = new MatchReads();
reads.NextRound(true);
reads.Met(left, 0.8f, diedToIt: true);
reads.Burn(here, 0.5f);
float fresh = reads.Expects(left);
Check(fresh > 0.7f && reads.Expects(right) == 0f && reads.Burnt(here) > 0.4f, "he remembers who shot him and where");
var slow = new MatchReads();
slow.Met(left, 0.2f, diedToIt: true);
Check(slow.Expects(left) < fresh / 2, "slow learners need more time");
reads.NextRound(true);
Check(reads.Expects(left) < fresh && reads.Expects(left) > 0f, "fades");
reads.NextRound(false);
Check(reads.Expects(left) == 0f && reads.Burnt(here) == 0f, "new side, new places");

// ---- expectation ----
SkillSet low = SkillRules.Flat(5000), mid = SkillRules.Flat(15000), pro = SkillRules.Flat(32000);
int common = Enumerable.Range(0, 1000).Count(i => Anticipation.KnowsAngle(i * 7919, 5, 0.6f, 0.23f)), rare = Enumerable.Range(0, 1000).Count(i => Anticipation.KnowsAngle(i * 7919, 5, 0.05f, 0.23f));
int proRare = Enumerable.Range(0, 1000).Count(i => Anticipation.KnowsAngle(i * 7919, 5, 0.05f, 0.95f));
Check(common > rare * 2 && proRare > rare * 2, $"common angles are known first ({common}, {rare}, {proRare})");
Check(Anticipation.AnglesInMind(0.23f) < Anticipation.AnglesInMind(0.57f) && Anticipation.AnglesInMind(0.95f) == 5, "how much fits into his head");
Check(Anticipation.BeliefWeight(0, true, 0.5f) > Anticipation.BeliefWeight(0, false, 0.5f) && Anticipation.BeliefWeight(20, true, 1f) == 0f, "beliefs");

var mind = Anticipation.Pick([new(left, 0.8f, true, 1), new(left + new Vector3(50, 0, 0), 0.5f, false, 2), new(right, 0.3f, false, 3), new(new(0, 2000, 0), 0.01f, false, 4)], 1f);
Check(mind.Count == 2 && mind[0].Fresh && mind[0].Weight > 0.8f, "two hints for one corner make him surer");
float sure = Anticipation.Certainty(here, left, mind), half = Anticipation.Certainty(here, right, mind), never = Anticipation.Certainty(here, new(-900, 100, 0), mind);
Check(sure > 0.8f && half < sure && half > 0.3f && never < 0.01f, $"certainty {sure:0.00} {half:0.00} {never:0.00}");

var sets15 = Enumerable.Range(0, 3000).Select(i => SkillRules.Roll(15000, roles[i % 5], rng)).ToList();
foreach (var (name, who) in new[] { ("5k", low), ("15k", mid), ("pro", pro) })
{
    var e = Anticipation.Contact(sure, 3f, who);
    var k = Anticipation.Contact(sure, 60f, who);
    var s = Anticipation.Contact(never, 90f, who);
    Check(e.Kind == ContactKind.Expected && k.Kind == ContactKind.Known && s.Kind == ContactKind.Surprise, $"{name}: kinds");
    Check(e.Reaction < k.Reaction && k.Reaction <= 1f && e.ExtraDelay == 0f && s.ExtraDelay is > 0.04f and < 0.2f, $"{name}: expected is faster, surprise is slightly late");
    Check(e.Focus < 1f && s.Focus > 1f, $"{name}: aim");
    Console.WriteLine(FormattableString.Invariant($"  {name,4}: expected reaction x{e.Reaction:0.00}, surprise +{s.ExtraDelay * 1000:0} ms, aim error x{s.Focus:0.00}"));
}
Check(Anticipation.Contact(0.32f, 60f, mid) is { Kind: ContactKind.Known, ExtraDelay: 0f, Focus: 1f }, "known means normal");
Check(Anticipation.Contact(0f, 2f, mid) is { Kind: ContactKind.Known, ExtraDelay: 0f, Reaction: 1f }, "right in the crosshair: no surprise, but no bonus");
Check(sets15.All(s => skills.All(k => s[k] < 0.90f)), "nobody at 15k has a skill like a pro");
Check(Anticipation.Contact(0f, 90f, low).ExtraDelay > Anticipation.Contact(0f, 90f, pro).ExtraDelay, "pros recover faster");
Check(Enumerable.Range(0, 400).Average(_ => Anticipation.CrosshairError(0.2f, 1000, rng).Length()) > 3 * Enumerable.Range(0, 400).Average(_ => Anticipation.CrosshairError(0.95f, 1000, rng).Length()), "crosshair placement");

Check(Anticipation.Gaze(mind, -1, 0, rng, 0.5f) == 0 && Anticipation.Gaze([], 0, 0, rng, 0.5f) == -1, "starts with the best angle");
Check(Anticipation.Gaze(mind, 1, 0.1f, rng, 0.5f) == 0, "news win at once");
Check(Anticipation.Gaze([new(left, 1f, true, 1), new(right, 0.3f, true, 2)], 1, 0.5f, rng, 0.5f) == 0, "steps behind him beat an old call");
// Fresh intel stays locked on the expected enemy angle instead of wandering away randomly.
Check(Enumerable.Range(0, 200).All(i => Anticipation.Gaze(mind, 0, i * 0.1f, rng, 0.9f, here) == 0), "fresh intel keeps gaze locked");
// Non-fresh habit angles: mostly holds the primary angle steadily, occasionally checks adjacent secondary angles.
var habits = new List<Expectation> { new(left, 0.7f, false, 1), new(right, 0.4f, false, 2) };
int onBest = 0, at = 0; float held = 0;
for (int i = 0; i < 20000; i++) { int n = Anticipation.Gaze(habits, at, held, rng, 0.9f, here); held = n == at ? held + 0.1f : 0f; at = n; if (at == 0) onBest++; }
Check(onBest is > 10000 and < 20000, $"mostly the best habit angle, sometimes the other ({onBest / 200} %)");

// ---- LookPhysics: 64 Hz spring simulation (prove 0 orbital spin and 0 overshoot across all ranks) ----
{
    // Reproducing the old CS2-Bot-Improver bug (accel=15000, stiff=2900, damp=45): proves the old spin trap!
    var (oldOver, oldTotal, _) = LookPhysics.SimulateTurn(175f, 15000f, 2900f, 45f);
    Check(oldTotal > 400f, $"old underdamped pro spring reproduces orbital spin ({oldTotal:0} deg for 175 deg turn)");
    foreach (int elo in ranks.Values.Distinct().Order())
    {
        var sp = LookPhysics.ForElo(elo, elo);
        var (overN, totN, errN) = LookPhysics.SimulateTurn(175f, sp.AccelNormal, sp.StiffNormal, sp.DampNormal);
        var (overA, totA, errA) = LookPhysics.SimulateTurn(175f, sp.AccelAtk, sp.StiffAtk, sp.DampAtk);
        Check(overN < 3f && totN < 185f && errN < 1f, $"elo {elo} normal 175 deg clean (over={overN:0.0}, tot={totN:0}, err={errN:0.0})");
        Check(overA < 4f && totA < 190f && errA < 1f, $"elo {elo} attack 175 deg clean (over={overA:0.0}, tot={totA:0}, err={errA:0.0})");
    }
    var extreme = LookPhysics.EnforceSafe(1200f, 580f, 10f, 1500f, 780f, 10f);
    var (exOver, exTot, _) = LookPhysics.SimulateTurn(175f, extreme.AccelNormal, extreme.StiffNormal, extreme.DampNormal);
    Check(exOver < 3f && exTot < 185f, $"EnforceSafe clamps stiffness against low accel (over={exOver:0.0}, tot={exTot:0})");
}

// ---- PositionRules: natural claims, slot reservation, MOBA lane yielding ----
{
    Check(PositionRules.ParseNaturalClaim("i go b") is { Zone: "B", Sticky: false }, "natural claim: i go b");
    Check(PositionRules.ParseNaturalClaim("im a") is { Zone: "A", Sticky: false }, "natural claim: im a");
    Check(PositionRules.ParseNaturalClaim("im playing mid every round") is { Zone: "M", Sticky: true }, "natural claim sticky mid");
    Check(PositionRules.ParseNaturalClaim("ich geh a") is { Zone: "A", Sticky: false }, "natural claim German: ich geh a");
    Check(PositionRules.ParseNaturalClaim("2 going b") is null, "rejects enemy callout '2 going b'");
    Check(PositionRules.ParseNaturalClaim("he is mid") is null, "rejects enemy callout 'he is mid'");
    Check(PositionRules.ParseNaturalClaim("im a noob") is null, "rejects false positive 'im a noob'");
    Check(PositionRules.ParseNaturalClaim("i am a bot") is null, "rejects false positive 'i am a bot'");
    Check(PositionRules.ParseNaturalClaim("i got a kill") is null, "rejects false positive 'i got a kill'");
    Check(PositionRules.ParseNaturalClaim("playing a lot") is null, "rejects false positive 'playing a lot'");
    Check(PositionRules.ParseNaturalClaim("i take a break") is null, "rejects false positive 'i take a break'");
    Check(PositionRules.ParseNaturalClaim("got a flash") is null, "rejects false positive 'got a flash'");
    Check(PositionRules.ParseNaturalClaim("going b") is null, "rejects subjectless enemy call 'going b'");
    Check(PositionRules.HumanIglFollowChance(5000, isEgo: false) == 1.0f && PositionRules.HumanIglFollowChance(15000, isEgo: true) > 0.7f, "human IGL boost beats bot-only calls");
    Check(PositionRules.YieldChance(5000) < PositionRules.YieldChance(15000) && PositionRules.YieldChance(15000) < PositionRules.YieldChance(25000), "MOBA yield scales with rank");
    Check(PositionRules.YieldDelaySeconds(5000) > PositionRules.YieldDelaySeconds(20000), "higher ranks notice double-stack faster");

    var probs = new List<string>();
    var book = SetupBook.Parse("""
    {
      "map": "test",
      "spots": {
        "a1": { "zone": "A", "pos": [100,0,0], "look": [[200,0,0]], "kind": "anchor", "min": 0 },
        "a2": { "zone": "A", "pos": [150,0,0], "look": [[250,0,0]], "kind": "rotator", "min": 0 },
        "m1": { "zone": "M", "pos": [0,500,0], "look": [[0,600,0]], "kind": "awp", "min": 0 },
        "b1": { "zone": "B", "pos": [-500,0,0], "look": [[-600,0,0]], "kind": "anchor", "min": 0 },
        "b2": { "zone": "B", "pos": [-550,0,0], "look": [[-650,0,0]], "kind": "rotator", "min": 0 }
      },
      "ct": [ { "id": "default_212", "kind": "default", "w": [1,1,1,1], "slots": [["a1"],["b1"],["m1"],["a2"],["b2"]] } ]
    }
    """, probs);
    var reserved = PositionRules.ReserveHumanSlots(book, book.Ct[0], ["B"]);
    Check(reserved.Slots.Length == 4 && reserved.Slots.Count(s => book.Spots[s[0]].Zone == "B") == 1, "human claiming B leaves 1 B slot for bots");
    var desired = PositionRules.DesiredCounts(book, book.Ct[0], 5);
    var occupants = new List<ZoneOccupant>
    {
        new(1, "B", IsHuman: true, CanMove: false, IsAnchor: false, new(-500, 0, 0)),
        new(2, "B", IsHuman: false, CanMove: true, IsAnchor: true, new(-500, 10, 0)),
        new(3, "B", IsHuman: false, CanMove: true, IsAnchor: false, new(-550, 0, 0)),
        new(4, "A", IsHuman: false, CanMove: true, IsAnchor: true, new(100, 0, 0)),
        new(5, "M", IsHuman: false, CanMove: true, IsAnchor: false, new(0, 500, 0)),
    };
    var yield = PositionRules.FindCrowdedYield(desired, occupants, z => z == "A" ? new(100, 0, 0) : new(-500, 0, 0));
    Check(yield is { BotSlot: 3, FromZone: "B", ToZone: "A" }, "non-anchor bot yields crowded B to under-covered A");
}

// ---- HumanNadeRules: strict CS2 inventory & economy parity ----
{
    Check(NadeSystem.HumanNadeRules.CanCarryMore("smoke", 0, 0, 0, 0), "first smoke allowed");
    Check(!NadeSystem.HumanNadeRules.CanCarryMore("smoke", 1, 0, 0, 0), "second smoke blocked in all modes");
    Check(NadeSystem.HumanNadeRules.CanCarryMore("flash", 1, 1, 1, 0, 2), "second flash allowed when total < 4");
    Check(!NadeSystem.HumanNadeRules.CanCarryMore("flash", 1, 1, 1, 1, 2), "5th grenade blocked (max 4 total)");
    Check(!NadeSystem.HumanNadeRules.CanCarryMore("smoke", 0, 2, 1, 0, 2, decoys: 1), "decoy counts toward 4-grenade total");
    Check(!NadeSystem.HumanNadeRules.CanAffordStrict(5000, 5000, 1200, 1200, 300), "no free grenades past spend cap");
    Check(NadeSystem.HumanNadeRules.CanAffordStrict(500, 500, 0, 1200, 300), "valid buy-time grenade budget allowed");
    var eye = new Vector3(0, 0, 64);
    float close = NadeSystem.HumanNadeRules.BlindSeconds(400, 10), behind = NadeSystem.HumanNadeRules.BlindSeconds(400, 170);
    Check(close is > 4f and < 4.5f && behind is > 0.7f and < 1.2f && NadeSystem.HumanNadeRules.BlindSeconds(5000, 0) == 0f && NadeSystem.HumanNadeRules.BlindSeconds(float.NaN, 0) == 0f, "blindness by distance and view as measured");
    Check(NadeSystem.HumanNadeRules.FlashHurtsTeam(0, close, 0) && NadeSystem.HumanNadeRules.FlashHurtsTeam(0, close, close), "a mate looks into it: no throw, also for one enemy");
    Check(!NadeSystem.HumanNadeRules.FlashHurtsTeam(0, close, 3 * close) && !NadeSystem.HumanNadeRules.FlashHurtsTeam(0, behind, 0), "three enemies are worth a blind mate, and a mate who looks away is no problem");
    Check(NadeSystem.HumanNadeRules.FlashHurtsTeam(4f, 0, 0) && NadeSystem.HumanNadeRules.FlashHurtsTeam(4f, 0, 3f) && !NadeSystem.HumanNadeRules.FlashHurtsTeam(3f, 0, 5f) && !NadeSystem.HumanNadeRules.FlashHurtsTeam(2f, 0, 0), "nor does he blind himself for nothing");
    Check(NadeSystem.HumanNadeRules.ReleaseOrigin(eye, new Vector3(40, 0, 64)) == new Vector3(40, 0, 64), "exact lineup kept within 52u");
    Check(NadeSystem.HumanNadeRules.ReleaseOrigin(eye, new Vector3(80, 0, 64)) == eye, "far release clamped to bot hand");
    Check(NadeSystem.HumanNadeRules.IsHarmfulHandRange("smoke", 90, 0, 0) && !NadeSystem.HumanNadeRules.IsHarmfulHandRange("molotov", 90, 0, 0) && NadeSystem.HumanNadeRules.IsHarmfulHandRange("molotov", 40, 0, 0), "molotov and HE require tighter exact lineup radius");
    var origin = new Vector3(0, 0, 0);
    Check(!NadeSystem.HumanNadeRules.IsHarmfulLandingSafe("molotov", new Vector3(150, 0, 0), origin, Vector3.Zero, []), "rejects self-molotov at feet");
    Check(!NadeSystem.HumanNadeRules.IsHarmfulLandingSafe("molotov", new Vector3(320, 0, 0), origin, new Vector3(240, 0, 0), []), "rejects 1G molotov when running into landing zone");
    Check(!NadeSystem.HumanNadeRules.IsHarmfulLandingSafe("he", new Vector3(600, 0, 0), origin, Vector3.Zero, [new Vector3(520, 0, 0)]), "rejects HE landing on teammate");
    Check(NadeSystem.HumanNadeRules.IsHarmfulLandingSafe("molotov", new Vector3(700, 0, 0), origin, Vector3.Zero, [new Vector3(100, 0, 0)]), "allows safe distant molotov");
    Check(NadeSystem.HumanNadeRules.IsHarmfulLandingSafe("smoke", new Vector3(50, 0, 0), origin, Vector3.Zero, []), "smoke exempt from harmful self-damage check");

    // Verify all extracted human demo angle files parse cleanly via AngleMemory.Load().
    string anglesDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/HumanBots/angles"));
    if (Directory.Exists(anglesDir))
    {
        foreach (string f in Directory.GetFiles(anglesDir, "*.json"))
        {
            var am = new AngleMemory();
            int loaded = am.Load(File.ReadAllText(f));
            Check(loaded > 100, $"human demo angles {Path.GetFileName(f)} loaded ({loaded} cells)");
        }
    }
}

// ---- TrainerCoach: coaching tips & match review ----
{
    var st = new PlayerTrainerStats { Rounds = 10, Wins = 6, LedRounds = 5, LedWins = 4, Kills = 14, Headshots = 7, Deaths = 8, IsolatedDeaths = 2, EcoBreaks = 0 };
    var ecoTip = TrainerCoach.PickRoundTip(new(false, false, BrokeEco: true, false, 0, null, null, 0), st, 10000, false);
    Check(ecoTip != null && ecoTip.Contains("Economy"), "eco break tip fires");
    var stackTip = TrainerCoach.PickRoundTip(new(false, false, false, false, 0, "B", "A", 0), st, 10000, false);
    Check(stackTip != null && stackTip.Contains("!play B"), "double stack tip teaches !play");
    var rev = TrainerCoach.BuildReview(st, 15000, "Premier 15k");
    Check(rev.Count == 5 && rev.Any(l => l.Contains("IGL")), "match review summarizes IGL & climb tip");
}

Check(Anticipation.PlaceScore(0.1f, 0, 300, 0.95f) > Anticipation.PlaceScore(1f, 0, 300, 0.95f), "good players like odd places");
Check(Anticipation.PlaceScore(1f, 0, 300, 0.1f) > Anticipation.PlaceScore(0.1f, 0, 300, 0.1f), "beginners go where everybody goes");
Check(Anticipation.PlaceScore(0.1f, 1, 300, 0.95f) < 0.2f, "nobody goes to a burnt place");
Check(Anticipation.LeaveChance(0.95f, 1, true) > Anticipation.LeaveChance(0.95f, 0, true) && Anticipation.LeaveChance(0.15f, 0, true) < 0.1f, "leaving after a kill");
Check(Anticipation.ExitFor(left + new Vector3(100, 0, 0), 1f, angles) is { } exit && Vector3.Distance(exit.Pos, left) < 60, "he comes back through the next exit");
Check(Anticipation.ExitFor(new(9000, 0, 0), 1f, angles) == null, "no exit nearby");

// ---- rank-specific mechanical mistakes ----
for (int i = 0; i < 12; i++)
{
    int eloA = 3000 + i * 2500;
    int eloB = eloA + 2500;
    Check(MistakeRules.CounterStrafeChance(eloB) >= MistakeRules.CounterStrafeChance(eloA), $"counter-strafe rises at Elo {eloA}");
    Check(MistakeRules.RunningShotChance(eloB) <= MistakeRules.RunningShotChance(eloA), $"running shots fall at Elo {eloA}");
    Check(MistakeRules.CrouchChance(eloB) >= MistakeRules.CrouchChance(eloA), $"crouch chance rises at Elo {eloA}");
    Check(MistakeRules.PreaimLowOffsetUnits(eloB) <= MistakeRules.PreaimLowOffsetUnits(eloA), $"preaim height improves at Elo {eloA}");
}
Check(!MistakeRules.TryCrouchRoll(10f, 0f, false, out float retry) && retry == 10.5f, "declined crouch blocks immediate retries");
Check(!MistakeRules.TryCrouchRoll(10.25f, retry, true, out float blocked) && blocked == retry, "damage cannot reroll or extend cooldown");
Check(MistakeRules.TryCrouchRoll(10.5f, retry, true, out _), "new crouch window at boundary");
Check(MistakeRules.CanAddDuelCrouch(45, 60, false, false), "settled shot at speed limit");
Check(!MistakeRules.CanAddDuelCrouch(-46, 60, false, false), "diagonal run keeps speed");
Check(!MistakeRules.CanAddDuelCrouch(0, 0, true, false), "preserve strafe or brake at reversal");
Check(!MistakeRules.CanAddDuelCrouch(200, 0, true, true), "flash crouch cannot cancel the escape step");
Check(MistakeRules.CanAddDuelCrouch(200, 0, false, true), "flash crouch remains a fallback");
Check(MistakeRules.MicroAdjustmentMoves(5000) == 3, "5k bots make micro-adjustments");
Check(MistakeRules.MicroAdjustmentMoves(15000) == 2, "15k bots make fewer micro-adjustments");
Check(MistakeRules.MicroAdjustmentMoves(32000) == 1, "pro bots make one correction");
Check(MistakeRules.OveraimDegrees(5000) is >= 0.8f and <= 1.0f, "low-rank overaim stays small");
Check(MistakeRules.OveraimDegrees(25000) is >= 1.2f and <= 1.35f, "high-rank overaim remains measurable");
Check(MistakeRules.PreaimLowOffsetUnits(5000) >= 9f, "5k bots hold low");
Check(MistakeRules.PreaimLowOffsetUnits(32000) == 0f, "pro bots hold head-height");
Check(MistakeRules.PanicTurnFireChance(5000, 100f) > MistakeRules.PanicTurnFireChance(32000, 100f), "low ranks panic-fire more");
Check(MistakeRules.OversprayChance(5000, 500f, false) > MistakeRules.OversprayChance(32000, 500f, false), "low ranks overspray more");
Check(MistakeRules.OversprayChance(32000, 1500f, false) < MistakeRules.OversprayChance(32000, 500f, false), "far-range overspray is rarer");
Check(MistakeRules.CompulsiveReloadChance(5000, 0.7f) > MistakeRules.CompulsiveReloadChance(32000, 0.7f), "low ranks reload compusively more");
Check(MistakeRules.CompulsiveReloadChance(32000, 0.4f) == 0d && MistakeRules.CompulsiveReloadChance(32000, 0.95f) == 0d, "reload guard bounds");
Check(MistakeRules.CrouchBulletRange(15000, 2) == (3, 4), "crouch range never starts before bullet 3");
Check(MistakeRules.CrouchBulletRange(32000, 30) == (3, 7), "crouch range stays capped");
float pauseLow = MistakeRules.BurstPauseSeconds(5000, 260f, 1f, 0.5f);
float pauseHigh = MistakeRules.BurstPauseSeconds(32000, 260f, 1f, 0.5f);
Check(pauseLow is >= 0.36f and <= 0.50f, "low-rank burst pauses remain readable");
Check(pauseHigh is >= 0.48f and <= 0.70f, "high-rank burst pauses allow recoil reset");
Check(pauseHigh > pauseLow, "higher ranks pause longer than low ranks");

// ---- ViewRules: a called enemy behind a wall is nothing to aim at ----
Check(ViewRules.ClearEnough(1000f, 0f, _ => 1000f) && !ViewRules.ClearEnough(1000f, 0f, _ => 200f), "a wall right in front of the line: he does not aim there");
Check(!ViewRules.ClearEnough(1000f, 0f, _ => 500f) && ViewRules.ClearEnough(1000f, 0f, _ => 650f), "only a corner near the place itself is fine");
Check(ViewRules.ClearEnough(1000f, 90f, yaw => yaw > 92f ? 1000f : 100f) && !ViewRules.ClearEnough(1000f, 90f, yaw => yaw > 100f ? 1000f : 100f), "he may hold the edge of a corner, not a wall ten degrees beside it");

// ---- GazeRules: who may turn the head ----
{
    var dice = new Random(5);
    var gate = new GazeGate();
    Check(gate.Allows(30, GazeCause.Habit, 0f) && gate.Allows(170, GazeCause.Path, 0f), "small turns and the way are free");
    gate.Turned(30, GazeCause.Habit, 0f, dice);
    Check(!gate.Allows(30, GazeCause.Fresh, 0.5f) && gate.Allows(30, GazeCause.Fresh, 1.6f) && gate.Allows(30, GazeCause.Urgent, 0.5f), "small turns do not follow each other at once");
    gate.Turned(120, GazeCause.Habit, 10f, dice);
    Check(!gate.Allows(90, GazeCause.Habit, 16f) && gate.Allows(90, GazeCause.Habit, 70.1f) && !gate.Allows(90, GazeCause.Habit, 39f), "the next far look around takes 30 to 60 seconds");
    Check(!gate.Allows(90, GazeCause.Fresh, 12.5f) && gate.Allows(90, GazeCause.Fresh, 19.1f), "news wait 5 to 9 seconds");
    Check(!gate.Allows(90, GazeCause.Urgent, 10.5f) && gate.Allows(90, GazeCause.Urgent, 11f), "an enemy he just saw is worth a turn at once");

    Check(gate.Turning(10.5f) && !gate.Turning(11.1f), "a turn takes up to a second");
    Check(!gate.LostView(90, 95, 10.5f) && !gate.LostView(90, 100, 12f) && gate.LostView(90, 90, 12f) && !gate.LostView(30, 30, 12f), "a view that is still coming is not lost");
    Check(MathF.Abs(GazeGate.Settle(170, 40) + 150) < 0.01f && MathF.Abs(GazeGate.Settle(0, -120) + 50) < 0.01f, "a moving head stops a little further");

    // Two calls in opposite directions that change places twice a second: the old rule turned 40 times in 20 seconds.
    int turns = 0; float yaw = 0f; gate = new GazeGate();
    for (float t = 0f; t < 20f; t += 0.5f)
    {
        float want = (int)(t * 2f) % 2 == 0 ? 90f : -90f, turn = GazeGate.Wrap(want - yaw);
        if (!gate.Allows(turn, GazeCause.Fresh, t)) continue;
        gate.Turned(turn, GazeCause.Fresh, t, dice);
        if (MathF.Abs(turn) > 60f) turns++;
        yaw = want;
    }
    Check(turns is >= 2 and <= 4, $"no ping-pong between two calls ({turns} turns in 20 s)");

    var mindNow = new List<Expectation> { new(new(1000, 0, 0), 0.6f, false, 7), new(new(0, 1000, 0), 0.5f, false, 8) };
    Check(GazeGate.Current(mindNow, 8, default, null) == 1, "same id");
    Check(GazeGate.Current(mindNow, 99, default, new Vector3(900, 100, 0)) == 0, "a new id in the same direction is the same angle");
    Check(GazeGate.Current(mindNow, 99, default, new Vector3(-900, 0, 0)) == -1 && GazeGate.Current(mindNow, 99, default, null) == -1, "a new direction is a new angle");

    Check(GazeGate.WorthLookingOnTheRun(new(default, 0.3f, false, 1), 30, 900) && !GazeGate.WorthLookingOnTheRun(new(default, 0.9f, false, 1), 80, 300), "on the run only angles ahead");
    Check(!GazeGate.WorthLookingOnTheRun(new(default, 0.9f, true, 1), 120, 900) && GazeGate.WorthLookingOnTheRun(new(default, 0.9f, true, 1, true), 120, 900), "sideways only for an enemy he just saw");
    var trail = new Trail();
    var spot = new Vector2(0, 0);
    void Walk(Vector2 v, int steps) { for (int i = 0; i < steps; i++) trail.Add(spot += v / 10f); }
    Walk(new(0, 0), 8);
    Check(!trail.Running, "standing");
    Walk(new(240, 0), 3); Walk(new(-240, 0), 3); Walk(new(0, 240), 3); Walk(new(0, -240), 3);
    Check(!trail.Running, "steps back and forth are not a way");
    Walk(new(240, 0), 6);
    Check(trail.Running && trail.Direction.X > 0.95f, "a run is a way after half a second");
    Walk(new(0, 240), 2);
    Check(trail.Direction.X > 0.7f, "a short sidestep hardly turns the view");
    Walk(new(0, 240), 5);
    Check(trail.Direction.Y > 0.95f, "a real corner does");
    Walk(new(0, 0), 5);
    Check(!trail.Running, "stopped");
    trail.Add(new(5000, 5000));
    Check(!trail.Running, "a teleport is no way");
}

// ---- D-043: hold the angle, no floor, no walls, no flying backwards ----
{
    var dice = new Random(11);
    // He stops: one turn to the angle that matters, at once. Then he holds it.
    var gate = new GazeGate();
    gate.Turned(120, GazeCause.Path, 5f, dice);
    Check(!gate.Allows(90, GazeCause.Habit, 12f), "no looking around right after a corner");
    gate.Stopped(12f);
    Check(gate.Allows(90, GazeCause.Habit, 12.4f), "he turns to his angle where he stops");
    gate.Turned(90, GazeCause.Habit, 12.4f, dice);
    gate.Stopped(20f);
    Check(!gate.Allows(90, GazeCause.Habit, 21f), "a second stop shortly after gives no second turn");
    // Shuffling around for two minutes: never more than two far turns a minute without news.
    gate = new GazeGate();
    var times = new List<float>();
    for (float t = 0f; t < 180f; t += 0.1f)
    {
        if ((int)(t * 10) % 130 == 0) gate.Stopped(t);
        if (!gate.Allows(120, GazeCause.Habit, t)) continue;
        gate.Turned(120, GazeCause.Habit, t, dice);
        times.Add(t);
    }
    Check(times.All(t => times.Count(o => o >= t && o < t + GazeGate.Window) <= GazeGate.HabitTurns) && times.Count >= 3, $"at most {GazeGate.HabitTurns} far looks a minute ({times.Count} in 3 min)");
    // News every moment from everywhere
    gate = new GazeGate();
    times.Clear();
    for (float t = 0f; t < 180f; t += 0.1f) if (gate.Allows(120, GazeCause.Fresh, t)) { gate.Turned(120, GazeCause.Fresh, t, dice); times.Add(t); }
    Check(times.All(t => times.Count(o => o >= t && o < t + GazeGate.Window) <= GazeGate.AllTurns), "even with news all the time not more than four");
    gate = new GazeGate();
    gate.Turned(170, GazeCause.Path, 10f, dice);
    Check(!gate.Allows(170, GazeCause.Path, 11f) && gate.Allows(30, GazeCause.Path, 10.1f) && gate.Allows(90, GazeCause.Path, 11.7f), "the way does not swing him there and back");
    Check(!gate.Allows(170, GazeCause.Path, 11.7f) && gate.Allows(170, GazeCause.Path, 11.7f, 1.2f) && gate.Allows(170, GazeCause.Path, 18.1f), "he turns around again only when he really runs there");
    // The measured case: a stuck bot jumps backwards every 1.5 seconds and his way changes its direction each time.
    gate = new GazeGate();
    float view = 0f; int around = 0;
    for (float t = 100f; t < 160f; t += 0.1f)
    {
        bool jump = (int)MathF.Round(t * 10) % 15 == 0;
        if (!jump && (int)MathF.Round(t * 10) % 15 != 7) continue;
        var why = jump ? GazeCause.Jump : GazeCause.Path;
        if (!gate.Allows(170, why, t, 0.5f)) continue;
        gate.Turned(170, why, t, dice);
        (view, around) = (GazeGate.Wrap(view + 170), around + 1);
    }
    Check(around is >= 2 and <= 8, $"a stuck bot turns around {around} times a minute, not on every jump (40)");
    gate = new GazeGate();
    gate.Turned(170, GazeCause.Jump, 10f, dice);
    Check(gate.Allows(170, GazeCause.Urgent, 11f) && gate.Allows(170, GazeCause.Fresh, 11.1f), "an enemy or news still turn him right after a jump");
    Check(MathF.Abs(GazeGate.StuckYaw(170f, -170f) - 170f) < 0.01f &&
        MathF.Abs(GazeGate.StuckYaw(-170f, 170f) + 170f) < 0.01f &&
        GazeGate.StuckYaw(float.NaN, 35f) == GazeGate.Wrap(35f),
        "a stuck bot keeps its current view instead of choosing the path's opposite");
    Check(!gate.Allows(170, GazeCause.Habit, 34f) && !gate.Allows(170, GazeCause.Jump, 21f), "habit and the next jump do not");
    gate.Turned(170, GazeCause.Path, 40f, dice);
    gate.Stopped(60f);
    Check(gate.Allows(90, GazeCause.Habit, 60.4f) && !gate.Allows(150, GazeCause.Habit, 60.4f) && gate.Allows(150, GazeCause.Habit, 65.1f), "where he stops he does not turn all the way back to where he came from");
    // ---- steps close by ----
    // He has just looked at some news at 0 s. The old gate was closed for everything but an enemy on his screen for 5 to 9 seconds.
    gate = new GazeGate();
    gate.Turned(120, GazeCause.Fresh, 0f, dice);
    Check(!gate.Allows(150, GazeCause.Fresh, 2f) && gate.Allows(150, GazeCause.Heard, 2f), "steps right behind him turn him also shortly after another look");
    Check(!gate.Allows(150, GazeCause.Heard, 0.5f), "but not in the middle of a turn");
    gate.Turned(150, GazeCause.Heard, 2f, dice);
    Check(!gate.Allows(150, GazeCause.Heard, 4f) && gate.Allows(150, GazeCause.Heard, 5.1f), "not at every step");
    Check(gate.Allows(150, GazeCause.Urgent, 3f), "a hit always");
    gate = new GazeGate();
    times.Clear();
    for (float t = 0f; t < 180f; t += 0.1f) if (gate.Allows(120, GazeCause.Heard, t)) { gate.Turned(120, GazeCause.Heard, t, dice); times.Add(t); }
    Check(times.All(t => times.Count(o => o >= t && o < t + GazeGate.Window) <= GazeGate.AllTurns + 2), $"steps around him all the time: {times.Count} turns in 3 min");
    var sound = HearingRules.Direction(HearingTier.High, default, new(300, 0, 0), 0f, false, false, false, 0.5f)!.Value;
    Check(GazeGate.CauseOf(sound) == GazeCause.Heard && GazeGate.CauseOf(sound with { Near = false }) == GazeCause.Fresh && GazeGate.CauseOf(sound with { Hit = true }) == GazeCause.Urgent, "why he turns to a sound");
    // Open line next to a wall
    Check(ViewRules.AwayFromWall(0f, y => 400f) == null && ViewRules.AwayFromWall(0f, y => 90f) == null, "no wall, or nothing better: he keeps his view");
    Check(ViewRules.AwayFromWall(170f, y => MathF.Abs(GazeGate.Wrap(y - 170f)) < 20f ? 90f : 400f) is { } side && MathF.Abs(GazeGate.Wrap(side - 170f)) is > 29f and < 31f, "the smallest turn to an open line");
    Check(ViewRules.AwayFromWall(0f, y => y > 10f ? 380f : 90f) == 15f, "to the open side");
    // Two angles of about the same worth, 120 degrees apart, for ten minutes
    var pair = new List<Expectation> { new(new(1000, 0, 0), 0.5f, false, 1), new(new(-500, 860, 0), 0.45f, false, 2) };
    int on = 0, swaps = 0; float since = 0f;
    for (int i = 0; i < 6000; i++) { int n = Anticipation.Gaze(pair, on, since, dice, 0.8f, default(Vector3)); if (n != on) { swaps++; since = 0f; on = n; } else since += 0.1f; }
    Check(swaps is > 0 and < 30, $"two equal angles: he changes his mind {swaps} times in ten minutes");

    // ---- pitch ----
    var eye = new Vector3(0, 0, 64);
    foreach (int elo in new[] { 5000, 10000, 15000, 20000, 25000, 32000 })
    {
        float worst = -90f, best = 90f;
        for (int i = 0; i < 4000; i++)
        {
            float far = 60f + 2000f * dice.NextSingle(), a = dice.NextSingle() * 6.28f;
            var place = new Vector3(MathF.Cos(a) * far, MathF.Sin(a) * far, 0f);
            var want = place + Anticipation.CrosshairError(0.5f, far, dice) + new Vector3(0, 0, 64f - MistakeRules.PreaimLowOffsetUnits(elo));
            float p = ViewRules.Pitch(eye, ViewRules.Level(eye, place, want, elo));
            (worst, best) = (MathF.Max(worst, p), MathF.Min(best, p));
        }
        Check(worst <= ViewRules.MaxDown(elo) + 0.05f && best >= -8.05f, $"{elo}: never lower than {ViewRules.MaxDown(elo):0.0} degrees on flat ground (was {worst:0.0})");
        Check(elo < 20000 || worst < 5.2f, $"{elo}: high ranks stay between head and chest");
    }
    Check(ViewRules.MaxDown(5000) > ViewRules.MaxDown(15000) && ViewRules.MaxDown(15000) > ViewRules.MaxDown(32000), "better ranks hold the crosshair higher");
    var feet = ViewRules.Level(eye, new(20, 0, 0), new(20, 0, 0), 25000);
    Check(ViewRules.Pitch(eye, feet) is > -1f and < 5f && new Vector2(feet.X, feet.Y).Length() >= ViewRules.Nearest - 0.1f, "a point at his feet becomes a look ahead");
    Check(ViewRules.Level(eye, default, new(0, 0, 0), 25000).Z == 64f, "straight down is no direction");
    var below = new Vector3(400, 0, -200);
    Check(MathF.Abs(ViewRules.Pitch(eye, ViewRules.Level(eye, below, below + new Vector3(0, 0, 64), 25000)) - 26.6f) < 0.5f, "from a balcony he does look down to the floor below");
    var above = new Vector3(400, 0, 200);
    Check(ViewRules.Pitch(eye, ViewRules.Level(eye, above, above + new Vector3(0, 0, 64), 25000)) < -25f, "and up to a window");
    Check(ViewRules.AtHisFeet(eye, new(40, 0, 64)) && ViewRules.AtHisFeet(eye, new(120, 0, -60)) && !ViewRules.AtHisFeet(eye, new(400, 0, 40)), "he walked up to the point he looks at");
    var squat = new Vector3(0, 0, 46);
    Check(ViewRules.Pitch(squat, ViewRules.Level(squat, new(420, 0, 0), new(420, 0, 64), 25000)) is > -4f and < 0f, "crouched he still aims at head height");

    // ---- walls ----
    var me = new Vector3(0, 0, 0);
    KnownAngle door = new(new(900, 300, 0), 0.4f, 1), window = new(new(-800, 0, 100), 0.5f, 2);
    var hidden = new Vector3(1000, -100, 0);
    Check(ViewRules.Sightline(me, hidden, 0f, null, 99f, false, [door, window]) == door.Pos, "a mate sees him: watch the door he will come through, not the wall");
    KnownAngle gap = new(new(1000, 60, 0), 0.5f, 3);
    Check(ViewRules.Sightline(me, hidden, 0f, null, 99f, false, [door, gap], a => a.Id != 3) == door.Pos, "the nearest opening is behind a wall from here: the next one");
    Check(ViewRules.Sightline(me, hidden, 0f, null, 99f, false, [gap], _ => false) == null, "no opening in sight: keep the angle, a call is nothing to aim at");
    Check(ViewRules.Sightline(me, hidden, 1f, new Vector3(700, 0, 0), 1f, false, [gap], _ => false) == new Vector3(700, 0, 0), "his own enemy: he stays on the corner where he lost him");
    Check(ViewRules.Sightline(me, new(0, -500, 0), 0f, null, 99f, true, [new(new(100, -560, 0), 0.5f, 4)], _ => false) == new Vector3(0, -500, 0), "steps close to him behind a hidden opening: he still turns to them");
    var both2 = Anticipation.Pick([new(gap.Pos, 0.9f, false, 3), new(hidden, 0.5f, true, 1_000_003)], 1f);
    Check(both2.Count == 1 && both2[0].Pos == hidden && both2[0].Fresh, "news keeps the place that was checked, not the habit next to it");
    List<Expectation> told = [new(hidden, 0.8f, true, 1_000_003, false, true)];
    Check(Anticipation.HiddenWith(told, gap, _ => false) && !Anticipation.HiddenWith(told, gap, _ => true) && !Anticipation.HiddenWith(told, window, _ => false), "a hidden angle next to a called enemy does not become a target again");
    Check(ViewRules.Sightline(me, new(0, -1500, 0), 0f, null, 99f, false, [door, window]) == null, "no opening near him: keep the angle");
    Check(ViewRules.Sightline(me, hidden, 0f, null, 99f, false, []) == null, "unknown place and only a call: keep the angle");
    Check(ViewRules.Sightline(me, hidden, 0.3f, new Vector3(700, 0, 0), 0.3f, false, [door]) == new Vector3(700, 0, 0), "his own enemy went behind the corner: stay on the corner");
    Check(ViewRules.Sightline(me, new(0, -500, 0), 0f, null, 99f, true, []) == new Vector3(0, -500, 0) && ViewRules.Sightline(me, new(0, -1500, 0), 0f, null, 99f, true, []) == null, "steps close to him in an unknown place");
    var merged = Anticipation.Pick([new(hidden, 0.8f, true, 1_000_003, false, true), new(hidden + new Vector3(60, 0, 0), 0.3f, false, 5)], 1f);
    Check(merged.Count == 1 && !merged[0].Blind && merged[0].Pos == hidden + new Vector3(60, 0, 0) && merged[0].Fresh, "an open angle next to him is what he watches");
    var blind = Anticipation.Pick([new(hidden, 0.8f, true, 1_000_003, false, true)], 1f);
    Check(blind[0].Blind && Anticipation.Certainty(me, hidden, blind) > 0.5f, "he still counts on him");
    Check(MathF.Abs(ViewRules.OpenYaw(me, 0f, [door, window]) - 18.4f) < 0.1f && ViewRules.OpenYaw(me, 90f, [door, window]) == 90f, "next to an open line he looks along it");

    var know = new TeamKnowledge(new Random(3));
    know.Witness(1, 7, true, new(100, 0, 0), 10f, seen: false);
    know.Witness(2, 7, true, new(500, 0, 0), 10.2f, seen: true);
    know.Look(10.2f, [new(1, false, new CommsProfile(0, 0, 0, 1, 1, 0f))]);
    var both = know.KnownTo(1, false, 10.3f).Single();
    Check(both is { FirstHand: false, Belief.Seen: true } && know.Own(1, 7) is { SeenAt: < 0f } && know.Own(2, 7) is { SeenAt: > 10f }, "heard by himself and seen by a mate is not seen by himself");

    Check(GazeGate.KeepPeek(1f, true, true, false), "hold through one-second re-peek");
    Check(!GazeGate.KeepPeek(1f, true, false, false), "release after moving behind cover");
    Check(!GazeGate.KeepPeek(0.1f, false, true, false), "release after death");
    Check(!GazeGate.KeepPeek(0.2f, true, true, true), "urgent action interrupts re-peek");
    Check(!GazeGate.KeepPeek(1.5f, true, true, false), "expire stale angle");

    // ---- speed in the air ----
    Vector2 Fly(Vector2 start, float viewYaw, bool strict, float run = 0f, int ticks = 40)
    {
        // The push of BotState as it is in version 1.10.5, then the rule.
        var v = start; bool wasGround = true; float dir = start.X * MathF.Cos(viewYaw * MathF.PI / 180f) + start.Y * MathF.Sin(viewYaw * MathF.PI / 180f) >= 0f ? 1f : -1f;
        var view = new Vector2(MathF.Cos(viewYaw * MathF.PI / 180f), MathF.Sin(viewYaw * MathF.PI / 180f));
        for (int i = 0; i < ticks; i++)
        {
            float along = Vector2.Dot(v, view), goal = dir * 215f;
            var pushed = dir * (goal - along) > 0f ? v + view * ((goal - along) * 12f / 64f) : v;
            v = AirRules.Allowed(v, pushed, viewYaw, wasGround, strict ? run : float.PositiveInfinity);
            wasGround = false;
        }
        return v;
    }
    Check(Fly(new(-1, 0), 0f, false).Length() <= 31f, $"standing jump backwards: {Fly(new(-1, 0), 0f, false).Length():0} instead of 215");
    Check(Fly(new(-1, 0), 0f, true).Length() <= 31f && Fly(new(1, 0), 0f, true).Length() <= 31f, "strict: also forward");
    Check(Fly(new(1, 0), 0f, false).X > 200f, "the push over a gap stays");
    Check(Fly(new(-200, 0), 0f, false).X is <= -199f and > -216f, "a jump backwards out of a run keeps its speed");
    Check(AirRules.Limit(new(200, 0), new(40, 0), false) == new Vector2(40, 0), "a wall stops him");
    Check(AirRules.Allowed(default, new(100, 0), 0f, false, float.PositiveInfinity).Length() <= 30.1f, "a kick is no push over a gap");
    Check(MathF.Abs(Fly(default, 0f, true, 180f).X - 180f) < 6f, $"after a run-up of 180 the push ends there: {Fly(default, 0f, true, 180f).X:0}");
    Check(Fly(new(-1, 0), 0f, true, 180f).Length() <= 31f, "a run-up gives nothing backwards");
    var ran = new RunUp(0f, 0f, 0);
    for (int i = 0; i <= 80; i++)
    {
        ran = AirRules.Ran(ran, i < 10 ? 240f : i < 22 ? 200f : 0f, true, i);
        if (i == 40) Check(ran.Speed == 240f, "the run-up still counts after 0.5 s");
        if (i == 70) Check(ran.Speed == 0f, "a run-up long ago does not count");
    }
    ran = new RunUp(0f, 0f, 0);
    for (int i = 0; i <= 47; i++) ran = AirRules.Ran(ran, i == 0 ? 240f : i <= 30 ? 200f : 0f, true, i);
    Check(ran.Speed == 200f, $"a slower but newer run-up is not lost: {ran.Speed:0}");
    Check(AirRules.Limit(new(250, 0), new(250, 30), false) == new Vector2(250, 30), "air strafing stays");
    Check(MathF.Abs(AirRules.OffView(new(-10, 0), 0f) - 180f) < 0.01f, "backwards");
}

// ---- BuyRules: grenades like people buy them ----
foreach (int elo in new[] { 5000, 15000, 25000 })
{
    var dice = new Random(elo);
    int n = 4000, sum = 0, four = 0;
    var count = new Dictionary<string, int>();
    for (int i = 0; i < n; i++)
    {
        var bag = BuyRules.Shop(BuyRules.Wanted(elo, 0.5f, dice), 2500, isCt: i % 2 == 0, [], dice);
        sum += bag.Count;
        if (bag.Count == 4) four++;
        foreach (string t in bag) count[t] = count.GetValueOrDefault(t) + 1;
    }
    float mean = sum / (float)n;
    Check(mean is > 2.3f and < 3.2f, $"{elo}: {mean:0.00} grenades per armed player (people 2.4 to 3.2)");
    Check(four / (float)n is > 0.35f and < 0.62f, $"{elo}: {100f * four / n:0} % carry four (people 37 to 62)");
    Check(count["smoke"] / (float)n is > 0.6f and < 0.85f && count["flash"] / (float)n is > 0.65f and < 1.15f && count["molotov"] / (float)n is > 0.38f and < 0.7f,
        $"{elo}: smoke {count["smoke"] / (float)n:0.00}, flash {count["flash"] / (float)n:0.00}, he {count["he"] / (float)n:0.00}, molotov {count["molotov"] / (float)n:0.00}");
}
{
    var dice = new Random(1);
    for (int i = 0; i < 2000; i++)
    {
        int budget = dice.Next(0, 1600);
        bool ct = i % 2 == 0;
        string[] kept = i % 3 == 0 ? ["smoke", "flash"] : [];
        var bag = BuyRules.Shop(4, budget, ct, kept, dice);
        var all = kept.Concat(bag).ToList();
        if (bag.Sum(t => BuyRules.Cost(t, ct)) > budget || all.Count > 4 || all.Count(t => t == "flash") > 2 || all.GroupBy(t => t).Any(g => g.Key != "flash" && g.Count() > 1)) { Check(false, "never more than the money and the limits of the game"); break; }
    }
    Check(BuyRules.Shop(4, 199, true, [], dice).Count == 0, "no money, no grenades");
    for (int money = 0; money <= 4000; money += 50)
        foreach (bool ct in new[] { true, false })
        {
            int spare = BuyRules.Spare(money, awper: false), spent = BuyRules.LightBuy(spare, ct, hasArmor: false).Sum(i => i switch { "vest" => 650, "p250" => 300, "mp9" => 1250, _ => 1050 });
            if (spent > spare || spent > 0 && money - spent + 1900 < 4200) Check(false, $"a light buy with {money} keeps the next round");
        }
    Check(BuyRules.LightBuy(BuyRules.Spare(2000, false), true, false).Length == 0 && BuyRules.LightBuy(BuyRules.Spare(4250, false), true, false).Length == 2, "poor players save, others get an SMG and armour");
    Check(BuyRules.TypeOf("incgrenade") == "molotov" && BuyRules.TypeOf("ak47") == null, "types of weapon names");
}

// ---- CornerRules: wide angles around corners ----
{
    // A room of walls: free = distance to the first one, 400 at most.
    static Func<float, float> World(Vector2 own, params (Vector2 A, Vector2 B)[] walls) => yaw =>
    {
        var d = new Vector2(MathF.Cos(yaw * MathF.PI / 180f), MathF.Sin(yaw * MathF.PI / 180f));
        float best = CornerRules.Reach;
        foreach (var (a, b) in walls)
        {
            var w = b - a;
            float det = d.X * -w.Y + w.X * d.Y;
            if (MathF.Abs(det) < 1e-6f) continue;
            var o = a - own;
            float t = (o.X * -w.Y + w.X * o.Y) / det, s = (d.X * o.Y - o.X * d.Y) / det;
            if (t > 0f && s is >= 0f and <= 1f) best = MathF.Min(best, t);
        }
        return best;
    };
    // A corridor along X, 200 wide. It turns left at x = 300: the left wall ends there, the right wall goes on to x = 600.
    (Vector2, Vector2)[] bend = [(new(-500, 40), new(300, 40)), (new(300, 40), new(300, 900)), (new(-500, -160), new(600, -160)), (new(600, -160), new(600, 900))];
    var way = new Vector2(1, 0);
    var e = CornerRules.Find(default, way, World(default, bend), out bool both);
    Check(e is { Side: 1f } f && !both && Vector2.Distance(f.At, new(300, 40)) < 14f, $"the edge of a left turn is found: {e}");
    (Vector2, Vector2)[] mirrored = bend.Select(w => (new Vector2(w.Item1.X, -w.Item1.Y), new Vector2(w.Item2.X, -w.Item2.Y))).ToArray();
    Check(CornerRules.Find(default, way, World(default, mirrored), out _) is { Side: -1f } g && Vector2.Distance(g.At, new(300, -40)) < 14f, "the same to the right");
    Check(CornerRules.Find(default, way, World(default, (new(-500, 40), new(900, 40)), (new(-500, -160), new(900, -160))), out _) == null, "a straight corridor has no corner");
    Check(CornerRules.Find(default, way, World(default, (new(-500, 40), new(350, 40)), (new(350, 40), new(350, -160)), (new(-500, -160), new(350, -160))), out _) == null, "neither has a dead end");
    var door = CornerRules.Find(default, way, World(default, (new(200, 32), new(200, 500)), (new(200, -32), new(200, -500))), out both);
    Check(door != null && both, "a door has two edges: through the middle");

    // Walked with the game pulling him back to the short way every tick.
    foreach (float skill in new[] { 0.15f, 0.57f, 0.95f })
    {
        float Pass(bool on)
        {
            var at = new Vector2(-100, 0);
            var v = new Vector2(220, 0);
            float wide = 0f;
            Vector2? turn = null;
            for (int tick = 0; tick < 64 * 6; tick++)
            {
                var goal = at.X < 318f && at.Y < 30f ? new Vector2(330, 12) : new Vector2(340, 700); // the game runs close around the edge, then up the next corridor
                var wish = Vector2.Normalize(goal - at);
                if (tick % 6 == 0)
                {
                    turn = null;
                    if (on && CornerRules.Find(at, Vector2.Normalize(v), World(at, bend), out _) is { } k)
                        turn = CornerRules.Around(at, Vector2.Normalize(v), k, CornerRules.Width(k.Beside, World(at, bend)(-90f), skill, 1f));
                }
                v = Vector2.Normalize(v + wish * 21f) * 220f;
                if (turn is { } t) v = CornerRules.Turn(v, Math.Clamp(GazeGate.Wrap((MathF.Atan2(t.Y, t.X) - MathF.Atan2(v.Y, v.X)) * 180f / MathF.PI), -6f, 6f));
                at += v / 64f;
                Check(at.Y > -146f, "never into the other wall");
                Check(!(at.X < 300f && at.Y > 40f) && at.X < 590f, "never through the corner or into the end wall");
                if (wide == 0f && at.X > 190f) wide = 40f - at.Y;
                if (at.Y > 400f) return wide;
            }
            return -1f; // he never got around it
        }
        float with = Pass(true), without = Pass(false);
        Check(without > 0f && with >= without && (skill < 0.3f || with > without + 25f), $"skill {skill}: {with:0} beside the corner instead of {without:0}");
    }
    var edge = new CornerEdge(new(300, 40), 1f, 300, 40);
    Check(CornerRules.Width(40f, 20f, 1f, 1f) == 40f && CornerRules.Width(140f, 500f, 1f, 1f) == 140f, "no room, no wide angle, and never closer");
    Check(CornerRules.Around(new(290, -60), way, edge, 120f) == null, "at the corner he goes around it");
    Check(CornerRules.Chance(0.9f, 0f) == 0f && CornerRules.Chance(0.15f, 1f) < 0.3f && CornerRules.Chance(0.9f, 1f) > 0.85f, "only if he expects somebody, and good players more often");
    Check(CornerRules.Behind(default, edge, new(400, 300)) && !CornerRules.Behind(default, edge, new(400, -100)) && !CornerRules.Behind(default, edge, new(-200, 100)), "behind the edge");
    for (float dice = 0f; dice <= 1f; dice += 0.1f)
    {
        float good = CornerRules.LookYaw(default, edge, 1f, dice), wall = MathF.Atan2(40, 300) * 180f / MathF.PI;
        Check(good < wall && good > wall - 8f, $"the crosshair waits on the open side of the edge: {good:0.0} next to {wall:0.0}");
    }
    Check(!CornerRules.IsStaleOrPassed(default, way, edge, 305f), "visible corner ahead is still active");
    Check(CornerRules.IsStaleOrPassed(new(320, 0), way, edge, 300f), "passed corner behind bot is released immediately");
    Check(CornerRules.IsStaleOrPassed(default, way, edge, 150f), "corner occluded by closer wall is released immediately");
}

// ---- §5.4 ResourceArbiter atomic leases, Jump/Crouch/Throw, shadow trace ----
{
    var arb = new ResourceArbiter();
    var traces = new List<string>();
    arb.Trace = traces.Add;
    int lostCount = 0;
    BotResource[] throwSet = [BotResource.Throw, BotResource.View, BotResource.Weapon, BotResource.Fire];
    Check(arb.TryAcquireSet(1, throwSet, ArbPriority.Combat, "nade_throw", 1.5f, 10f, () => lostCount++), "atomic throw set acquires all 4 resources");
    Check(!arb.TryAcquire(1, BotResource.View, ArbPriority.Tactics, "gaze", 1f, 10.2f), "lower priority view denied during throw");
    // Atomic set blocked by Objective must NOT partially preempt any other resource
    Check(arb.TryAcquire(1, BotResource.Fire, ArbPriority.Objective, "objective", 3f, 10.3f), "objective preempts throw fire");
    Check(lostCount == 1, "onLost callback fires once when atomic set is preempted");
    Check(!arb.TryAcquireSet(1, throwSet, ArbPriority.Combat, "nade_throw2", 1.5f, 10.4f), "atomic throw set denied when Fire is held by Objective");
    Check(arb.OwnerOf(1, BotResource.Throw, 10.4f) == "nade_throw", "failed atomic acquire leaves existing leases untouched");
    Check(arb.TryAcquire(1, BotResource.Crouch, ArbPriority.Combat, "crouch", 0.5f, 10.5f), "crouch resource is independent of movement");
    Check(arb.TryAcquire(1, BotResource.Jump, ArbPriority.Tactics, "jump_gate", 0.2f, 10.5f), "jump resource acquired cleanly");
    arb.Expire(15f);
    Check(arb.Snapshot().Count == 0 && traces.Count > 0, "all expired leases cleared and shadow trace recorded events");
}

// ---- §5.5 TeamClearMemory isolation, trust, sector splitting, teammate entry, re-peek edge & cover holds ----
{
    var mem = new TeamClearMemory();
    var roomA = new Vector3(500, 500, 0);
    mem.MarkCleared(isCt: true, slot: 1, roomA, now: 10f);
    Check(mem.IsTrustedClear(isCt: true, viewerSlot: 1, roomA, now: 15f, rankElo: 5000, trustRoll: 0.99f), "bot trusts own recent room clear");
    Check(!mem.IsTrustedClear(isCt: false, viewerSlot: 6, roomA, now: 11f, rankElo: 30000, trustRoll: 0f), "strict team isolation: T never sees CT cleared room");
    Check(mem.IsTrustedClear(isCt: true, viewerSlot: 2, roomA, now: 18f, rankElo: 22000, trustRoll: 0.5f), "high-rank CT trusts teammate clear call");
    Check(!mem.IsTrustedClear(isCt: true, viewerSlot: 2, roomA, now: 18f, rankElo: 5000, trustRoll: 0.5f), "low-rank CT does not blindly trust expired/teammate clear");
    mem.InvalidateNear(isCt: true, roomA + new Vector3(100, 0, 0), 300f, now: 19f);
    Check(!mem.IsTrustedClear(isCt: true, viewerSlot: 1, roomA, now: 19.1f, rankElo: 25000, trustRoll: 0f), "enemy threat invalidates cleared room for that team");

    var holdPos = new Vector3(0, 0, 0);
    var angleA = new Vector3(600, 0, 0);
    var angleB = new Vector3(0, 600, 0);
    mem.ReportSector(isCt: true, slot: 1, holdPos, 0f, angleA, now: 20f, confirmedLastEnemy: false);
    Check(mem.IsAngleCoveredByTeammate(isCt: true, viewerSlot: 2, holdPos + new Vector3(100, 40, 0), angleA, now: 20.5f, rankElo: 18000, confirmedLastEnemy: false), "high-rank splits sectors when teammate watches same angle");
    Check(!mem.IsAngleCoveredByTeammate(isCt: true, viewerSlot: 2, holdPos + new Vector3(100, 40, 0), angleA, now: 20.5f, rankElo: 18000, confirmedLastEnemy: true), "confirmed last enemy allows double-holding the same angle");
    Check(!mem.IsAngleCoveredByTeammate(isCt: true, viewerSlot: 2, holdPos + new Vector3(100, 40, 0), angleB, now: 20.5f, rankElo: 18000, confirmedLastEnemy: false), "orthogonal angle is uncovered");
    Check(!mem.IsAngleCoveredByTeammate(isCt: false, viewerSlot: 6, holdPos + new Vector3(100, 40, 0), angleA, now: 20.5f, rankElo: 25000, confirmedLastEnemy: false), "sector reports never cross teams");

    var entryCalm = TeamClearMemory.EvaluateTeammateEntry(10f, 300f, expectingEnemy: false, composureSkill: 0.5f, roll: 0f);
    Check(entryCalm.DropAngle && !entryCalm.StartleShot, "calm teammate crossing drops angle without shooting");
    var entryTense = TeamClearMemory.EvaluateTeammateEntry(10f, 300f, expectingEnemy: true, composureSkill: 0.1f, roll: 0.01f);
    Check(entryTense.DropAngle && entryTense.StartleShot, "rare startle misfire possible at low composure when tense");
    var entryPro = TeamClearMemory.EvaluateTeammateEntry(10f, 300f, expectingEnemy: true, composureSkill: 0.95f, roll: 0.03f);
    Check(entryPro.DropAngle && !entryPro.StartleShot, "high composure avoids startle shot at 3% roll");

    // Re-peek corner derivation when enemy ducks behind cover
    var eye = new Vector3(0, 0, 64);
    var hiddenHead = new Vector3(500, 0, 64);
    var derived = ViewRules.DerivePeekCorner(eye, hiddenHead, yaw => MathF.Abs(GazeGate.Wrap(yaw)) < 6f ? 220f : 550f);
    Check(derived != null && MathF.Abs(GazeGate.Wrap(GazeGate.Yaw(eye, derived.Value))) is >= 7f and <= 15f, "derives nearest visible re-peek edge beside cover");
    Check(ViewRules.IsValidHoldSpot(true, 90f) && !ViewRules.IsValidHoldSpot(false, 90f) && !ViewRules.IsValidHoldSpot(true, 320f), "hold spot requires clear sight AND reachable cover");
}

// ---- §5.6 Fair CT Dropped C4, Clutch Gamble, T Bomb Escape, Safe Weapon Upgrades ----
{
    var c4Intel = new CtBombIntel();
    var c4Landed = new Vector3(1200, -400, 0);
    Check(c4Intel.KnownTo(1, 10f) == null, "CTs have zero knowledge of global bomb drop before sight");
    c4Intel.WitnessDroppedBomb(ctSlot: 1, c4Landed, now: 20f, ctListeners: [(1, 0f), (2, 1.5f)]);
    Check(c4Intel.KnownTo(1, 20.1f) is { State: CtBombIntelState.ConfirmedOnGround }, "witness CT knows landed C4 immediately");
    Check(c4Intel.KnownTo(2, 20.5f) == null && c4Intel.KnownTo(2, 21.6f) != null, "teammate CT learns dropped C4 only after comms delay");
    c4Intel.WitnessEmptySpot(now: 24f);
    Check(c4Intel.KnownTo(1, 24.1f) == null, "seeing empty spot clears C4 intel without leaking T location");

    var guards = BombIntelRules.SelectBombGuards([(1, new(1100, -400, 0), false), (2, new(400, -400, 0), false), (3, new(-800, 200, 0), false)], c4Landed, 18000);
    Check(guards.Count == 2 && guards[0] == (1, true), "nearest CT guards C4, 1 rotates, 3rd stays anchor");

    Check(BombIntelRules.ClutchGambleChance(20000, 2) > BombIntelRules.ClutchGambleChance(5000, 2), "higher rank clutches gamble sites more deliberately");
    Check(BombIntelRules.ShouldEscapeExplosion(distToBomb: 300f, c4Left: 6.0f, hp: 100, armor: 100, ctAlive: 0, anyCtCanDefuse: false, weaponValue: 2700), "T escapes un-defusable bomb with rifle");
    Check(!BombIntelRules.ShouldEscapeExplosion(distToBomb: 300f, c4Left: 12.0f, hp: 100, armor: 100, ctAlive: 1, anyCtCanDefuse: true, weaponValue: 2700), "T stays to defend while CT can still defuse");
    Check(BombIntelRules.ShouldPickupUpgrade("mac10", "ak47", 250f, 1800f, roundOver: false, teammateNeedsDrop: false), "upgrades mac10 to ak47 safely");
    Check(!BombIntelRules.ShouldPickupUpgrade("mac10", "ak47", 250f, 500f, roundOver: false, teammateNeedsDrop: false), "refuses suicidal weapon upgrade near enemy");
}

// ---- §5.7 Real Human-Rule Grenade Kinematics & Buy-Zone Enforcement ----
{
    Check(NadeSystem.HumanNadeRules.CanAcquireForThrow(ownsRealGrenade: true, inBuyZone: false, roundElapsedSec: 65f), "carried grenade can always be thrown");
    Check(!NadeSystem.HumanNadeRules.CanAcquireForThrow(ownsRealGrenade: false, inBuyZone: false, roundElapsedSec: 65f), "cannot conjure unowned grenade outside buy time");
    Check(NadeSystem.HumanNadeRules.CanAcquireForThrow(ownsRealGrenade: false, inBuyZone: true, roundElapsedSec: 5f), "legal buy inside buyzone during buytime");
    var levelThrow = NadeSystem.HumanNadeRules.ComputeThrowInput(new Vector3(665f, 0f, 117f)); // ~-10 deg out => ~0 deg aim pitch
    Check(levelThrow.Mode == NadeSystem.HumanNadeRules.ThrowMode.Left && MathF.Abs(levelThrow.AimPitch) < 1.5f, $"level left-click kinematics inverted cleanly: {levelThrow}");
    var underhand = NadeSystem.HumanNadeRules.ComputeThrowInput(new Vector3(180f, 0f, 30f));
    Check(underhand.Mode == NadeSystem.HumanNadeRules.ThrowMode.Right, $"underhand throw classified as Right: {underhand}");
    var jumpThrow = NadeSystem.HumanNadeRules.ComputeThrowInput(new Vector3(620f, 0f, 520f));
    Check(jumpThrow.Mode == NadeSystem.HumanNadeRules.ThrowMode.JumpLeft, $"high-velocity upward throw classified as JumpLeft: {jumpThrow}");
    foreach (var mode in new[] { NadeSystem.HumanNadeRules.ThrowMode.Left, NadeSystem.HumanNadeRules.ThrowMode.Medium, NadeSystem.HumanNadeRules.ThrowMode.Right, NadeSystem.HumanNadeRules.ThrowMode.JumpLeft })
    {
        var orig = new NadeSystem.HumanNadeRules.ThrowInput(-25f, 40f, mode);
        var back = NadeSystem.HumanNadeRules.ComputeThrowInput(NadeSystem.HumanNadeRules.PredictVelocity(orig));
        Check(back.Mode == mode && MathF.Abs(back.AimPitch - orig.AimPitch) < 1.0f && MathF.Abs(GazeGate.Wrap(back.AimYaw - orig.AimYaw)) < 1.0f,
            $"kinematics roundtrip {mode}: orig={orig} back={back}");
    }
}

// ---- §5.9 DrillSession isolation, fixed vs random seeds, saved starts, post-attempt hints ----
{
    var drill = new DrillSession();
    drill.Start(DrillKind.Peek, fixedSeed: 4242);
    drill.SetSeedMode(DrillSeedMode.Fixed);
    var drillRng = new Random(1);
    Check(drill.BeginAttempt(drillRng) == 4242 && drill.BeginAttempt(drillRng) == 4242, "fixed seed produces identical repeatable attempts");
    drill.SetSeedMode(DrillSeedMode.Random);
    int r1 = drill.BeginAttempt(drillRng), r2 = drill.BeginAttempt(drillRng);
    Check(r1 != r2, "random seed varies opponent setups");
    drill.SaveStart(new DrillStartState("mid", "de_mirage", true, new(1, 2, 3), 0f, 90f, "m4a1_silencer", "", "anchor"));
    Check(drill.LoadStart("mid", "de_mirage") != null && drill.LoadStart("mid", "de_dust2") == null, "saved starts stay scoped to their map");
    string msg = drill.RecordAttempt(new DrillAttempt(DrillKind.Peek, DrillSeedMode.Fixed, 4242, 100, 600, false, 0, 0, false, false, 0f, 0f));
    Check(msg.Contains("LOSS") && msg.Contains("crosshair"), $"post-attempt coaching hint produced: {msg}");
}

Console.WriteLine(failed == 0 ? $"OK: {checks} checks" : $"{failed} of {checks} checks failed");
return failed == 0 ? 0 : 1;
