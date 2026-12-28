using System.Numerics;
using System.Text.RegularExpressions;
using HumanBots;

int checks = 0, failed = 0;
void Same<T>(T expected, T actual, string what)
{
    checks++;
    if (EqualityComparer<T>.Default.Equals(expected, actual)) return;
    failed++;
    Console.WriteLine($"  FAIL {what}: expected {expected}, got {actual}");
}

HearingProfile low = new(HearingRules.LowStep, HearingRules.LowGun, HearingRules.LowError, false);
HearingProfile mid = new(HearingRules.MidStep, HearingRules.MidGun, HearingRules.MidError, true);
HearingProfile high = new(HearingRules.HighStep, HearingRules.HighGun, HearingRules.HighError, true);
HearingProfile pro = new(HearingRules.ProStep, HearingRules.ProGun, HearingRules.ProError, true);

// Every rank of the real rank table, with its real Elo.
using var reader = new StreamReader(System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("plugin.cs")!);
var ranks = Regex.Matches(reader.ReadToEnd(), """\["(\w+)"\]\s*= new\("\w+",\s*"[^"]+",\s*(\d+),""").ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value));
var expected = new Dictionary<string, HearingTier>
{
    ["p5k"] = HearingTier.Low, ["c_s2"] = HearingTier.Low, ["c_se"] = HearingTier.Low, ["c_gn2"] = HearingTier.Low,
    ["p10k"] = HearingTier.Mid, ["c_mg1"] = HearingTier.Mid,
    ["p15k"] = HearingTier.High, ["p20k"] = HearingTier.High, ["c_dmg"] = HearingTier.High,
    ["p25k"] = HearingTier.Pro, ["c_lem"] = HearingTier.Pro, ["c_ge"] = HearingTier.Pro, ["pro"] = HearingTier.Pro
};
Same(expected.Count, ranks.Count, "number of ranks");
foreach (var (id, tier) in expected) Same(tier, HearingRules.TierOf(id, ranks.GetValueOrDefault(id, -1)), $"tier of {id}");

HeardAs Step(HearingProfile ear, float dist, float up = 0) => HearingRules.Judge(ear, Vector3.Zero, new(dist, 0, up), gunfire: false);
HeardAs Gun(HearingProfile ear, float dist, float up = 0, bool silenced = false) => HearingRules.Judge(ear, Vector3.Zero, new(dist, 0, up), gunfire: true, silenced);

Same(HeardAs.Nothing, Step(low, 1), "low never hears steps");
Same(HeardAs.Alert, Gun(low, 890), "low: close shots only alert");
Same(HeardAs.Nothing, Gun(low, 910), "low: far shots");
for (float d = 0; d < 5000; d += 50) Same(false, Gun(low, d) == HeardAs.Located || Step(low, d) == HeardAs.Located, $"low never locates at {d}");
Same(HeardAs.Nothing, Step(mid, 1), "mid never hears steps");
Same(HeardAs.Located, Gun(mid, 1390), "mid: close shots");
Same(HeardAs.Nothing, Gun(mid, 1410), "mid: far shots");
Same(HeardAs.Located, Step(high, 590), "high: close steps");
Same(HeardAs.Nothing, Step(high, 610), "high: far steps");
Same(HeardAs.Located, Gun(high, 2190), "high: shots");
Same(HeardAs.Located, Step(pro, 990), "pro: steps");
Same(HeardAs.Nothing, Step(pro, 1010), "pro: far steps");
Same(HeardAs.Nothing, Gun(pro, 2210), "pro: far shots");

Same(HeardAs.Located, Step(pro, 700, 160), "160 units up is the same floor");
Same(HeardAs.Nothing, Step(pro, 700, 161), "another floor halves the range");
Same(HeardAs.Nothing, Step(pro, 700, -161), "another floor below as well");
Same(HeardAs.Located, Step(pro, 400, 200), "another floor, close");
Same(HeardAs.Located, Gun(high, 890, silenced: true), "silenced shot, close");
Same(HeardAs.Nothing, Gun(high, 910, silenced: true), "silenced shot, far");
Same(HeardAs.Nothing, HearingRules.Judge(pro, Vector3.Zero, new(400, 0, 0), false, loudness: 300), "a quiet sound does not reach the full range");

Same(true, HearingRules.IsSilentStep(true, 220, false), "shift key");
Same(true, HearingRules.IsSilentStep(false, 112, false), "walking speed");
Same(false, HearingRules.IsSilentStep(false, 200, false), "running with an AWP");
Same(false, HearingRules.IsSilentStep(false, 80, true), "climbing");

var rng = new Random(1);
foreach (var (name, ear) in new[] { ("low", low), ("mid", mid), ("high", high), ("pro", pro) })
{
    var real = new Vector3(100, -200, 64);
    var off = Enumerable.Range(0, 20000).Select(_ => HearingRules.Blur(real, ear.Error, rng)).ToList();
    var dist = off.Select(p => Vector3.Distance(p, real)).ToList();
    Same(true, dist.Max() <= ear.Error + 0.1f, $"{name}: error never above the limit");
    Same(true, Math.Abs(dist.Average() - ear.Error * 2 / 3) < ear.Error * 0.02, $"{name}: mean error is two thirds of the limit");
    Same(true, Math.Abs(off.Average(p => p.X) - real.X) < ear.Error * 0.03, $"{name}: no direction preferred");
}

// ---- what is left of a noise in the game's own bot AI ----

NoiseVerdict Native(HearingProfile ear, NoiseKind kind, float dist, bool seen = false, bool hit = false, float loudness = float.MaxValue) =>
    HearingRules.JudgeNative(ear, kind, seen, hit, Vector3.Zero, new(dist, 0, 0), false, loudness, out _);

foreach (float d in new[] { 50f, 400f, 890f, 1500f })
{
    Same(NoiseVerdict.Clear, Native(low, NoiseKind.Gunfire, d), $"native: low never keeps a shot at {d}");
    Same(NoiseVerdict.Clear, Native(low, NoiseKind.Step, d), $"native: low never keeps a step at {d}");
}
HearingRules.JudgeNative(low, NoiseKind.Gunfire, false, false, Vector3.Zero, new(500, 0, 0), false, float.MaxValue, out var lowHeard);
Same(HeardAs.Alert, lowHeard, "native: low is still alerted by a close shot");
Same(NoiseVerdict.Clear, Native(low, NoiseKind.Gunfire, 2500, hit: true), "low hit gives no location");
{
    Bearing? Direction(HearingTier tier, bool shot, bool silenced, bool hit, float range) =>
        HearingRules.Direction(tier, default, new(range,0,100), 0, shot, silenced, hit, 1);
    Same(null, Direction(HearingTier.Low,true,false,true,100), "low hit alert only");
    Same(null, Direction(HearingTier.Mid,true,true,false,100), "mid no silenced direction");
    Same(35f, Direction(HearingTier.Mid,true,true,true,100)!.Value.Cone, "mid damage bearing: the screen shows it better than the ears");
    Same(55f, Direction(HearingTier.Mid,true,false,false,100)!.Value.Cone, "mid shot bearing");
    Same(null, Direction(HearingTier.Mid,false,false,false,100), "mid no step bearing");
    var h = Direction(HearingTier.High,false,false,false,100)!.Value;
    Same(35f, h.Yaw, "high step uncertainty");
    Same(0.20f, h.Ready, "step reaction");
    var p = Direction(HearingTier.Pro,true,true,false,100)!.Value;
    Same(22f, p.Cone, "pro silenced bearing");
    Same(p, Direction(HearingTier.Pro,true,true,false,880)!.Value, "shot never encodes range");
    Same(true, HearingRules.InCone(p,360), "sector wraps");
    Same(false, HearingRules.InCone(p,90), "reject unrelated opening");
    Same(true, Direction(HearingTier.Pro,true,true,true,100)!.Value is { Hit: true, Cone: < 22f }, "a hit shows the direction better than the sound");

    // ---- a hint he could not follow at once is not lost ----
    // Steps behind him at 0 s. Something keeps him from turning until 0.7 s: the old rule threw the hint away at the first try.
    foreach (var (tier, blocked, turns) in new[] { (HearingTier.High, 0.7f, true), (HearingTier.High, 1.7f, true), (HearingTier.High, 2.1f, false), (HearingTier.Pro, 2.2f, true) })
    {
        Bearing? hint = Direction(tier, false, false, false, 300);
        bool looked = false;
        int tries = 0;
        for (float t = 0f; t < 4f && hint is { } s && !looked; t += 0.1f)
        {
            if (t < s.Ready) continue;
            tries++;
            looked = t <= s.Until && t >= blocked;
            if (!HearingRules.Keep(s, looked, t)) hint = null;
        }
        Same(turns, looked, $"{tier}: turns to steps although the way was blocked for {blocked} s");
        Same(true, tries > 1 && hint == null, $"{tier}: tried again, and the hint does not live on");
    }
    var step = Direction(HearingTier.High,false,false,false,300)!.Value;
    var shot = Direction(HearingTier.High,true,false,false,300)!.Value;
    Same(false, HearingRules.Replaces(shot, 0f, shot: false, hit: false, 1f), "a step does not push a shot out of his mind");
    Same(true, HearingRules.Replaces(shot, 0f, shot: true, hit: true, 0.05f), "a hit counts at once");
    Same(true, HearingRules.Replaces(step, 0f, shot: true, hit: false, 0.05f), "so does a shot after a step");
    Same(false, HearingRules.Replaces(shot, 0f, shot: true, hit: false, 0.1f), "the same burst is one sound");
    Same(true, HearingRules.Replaces(shot, 0f, shot: false, hit: false, 5f), "an old shot blocks nothing");

    // ---- he remembers from where he was shot at ----
    var where = new Vector3(400, 0, 0);
    HeardPlace After(HearingTier tier, bool hit, bool silenced = false) => HearingRules.Remember(tier, Direction(tier, true, silenced, hit, 500)!.Value, where, 0f);
    Same(true, After(HearingTier.High, true).WeightAt(3f) > 0.3f && After(HearingTier.Pro, true, true).WeightAt(3f) > 0.5f, "three seconds later he still knows, silenced too");
    Same(true, After(HearingTier.Pro, true).WeightAt(3f) > After(HearingTier.High, true).WeightAt(3f) && After(HearingTier.High, true).WeightAt(3f) > After(HearingTier.Mid, true).WeightAt(3f), "better players longer");
    Same(true, After(HearingTier.High, true).WeightAt(1f) > After(HearingTier.High, false).WeightAt(1f), "a hit longer than a shot");
    Same(0f, After(HearingTier.Pro, true).WeightAt(20f), "and then he forgets it");
    Same(true, Direction(HearingTier.High, false, false, false, 640)!.Value.Near && !Direction(HearingTier.Pro, false, false, false, 900)!.Value.Near, "close steps");
}
Same(NoiseVerdict.Keep, Native(low, NoiseKind.Step, 300, seen: true), "native: a visible enemy is no guess");
Same(NoiseVerdict.Keep, Native(low, NoiseKind.Objective, 800), "native: planting and defusing stay audible at every rank");
Same(NoiseVerdict.Blur, Native(pro, NoiseKind.Step, 900), "native: pro hears steps, but blurred");
Same(NoiseVerdict.Clear, Native(pro, NoiseKind.SilentStep, 100), "native: a silent step is silent for a pro as well");
Same(NoiseVerdict.Clear, Native(pro, NoiseKind.Step, 900, loudness: 500), "native: a quiet sound");

// ---- who knows what in a team ----

CommsProfile always = new(1, 9, 1, 1, 1, 1f), never = new(1, 9, 1, 0, 0, 1f);
TeamPlayer Ct(int slot, CommsProfile p) => new(slot, true, p);
var spot = new Vector3(500, 0, 0);
const int Enemy = 9;

{
    var k = new TeamKnowledge(new Random(12));
    k.Witness(0, Enemy, false, spot, 10f, seen: false);
    k.Witness(1, Enemy, false, spot * 2, 11f, seen: true);
    k.Look(11f, [Ct(0, always)]);
    Same(false, k.KnownTo(0, true, 12f).Single().FirstHand, "radar is not a personal sighting");
    k.Called(0, true, Enemy, 13f, [Ct(2, always), new(3, false, always)]);
    var heard = k.KnownTo(2, true, 13f).Single().Belief;
    Same(spot, heard.Pos, "only personal sound relayed");
    Same(false, heard.Seen, "no radar sighting piggybacks on sound");
    Same(0, k.KnownTo(2, true, 16.1f).Count(), "delivery does not renew evidence");
    Same(0, k.KnownTo(3, false, 13f).Count(), "no opposing listener");
    k.Witness(0, 8, false, spot, 13f, true);
    var selection = new Dictionary<int, Belief> { [8] = k.Own(0, 8)!.Value };
    var message = k.Called(0, true, -1, 14f, [Ct(4, always)], selected: selection).Single();
    Same(8, message.Enemy, "count excludes other contacts");
    Same(spot, k.Delivered(message)!.Value.Pos, "nade receives the exact call");
    k.Witness(0, 8, false, spot * 2, 15f, true);
    Same(0, k.Called(0, true, -1, 15f, [Ct(4, always)], selected: selection).Count, "no live replacement");
    k.ForgetSlot(0);
    Same(0, k.KnownTo(0, true, 13f).Count(), "new occupant gets no history");
}

{
    var k = new TeamKnowledge(new Random(2));
    TeamPlayer[] team = [Ct(0, never), Ct(1, always), Ct(2, never)];
    k.Witness(0, Enemy, enemyCt: false, spot, 10f, seen: true);
    Same(1, k.KnownTo(0, true, 10f).Count(), "a bot uses its own eyes at once");
    Same(true, k.KnownTo(0, true, 10f).Single().FirstHand, "and that is first hand");
    Same(0, k.KnownTo(1, true, 10f).Count(), "nobody else knows without radar or call");
    Same(1, k.Look(10f, team).Count, "only the one with a look at the radar notices");
    Same(0, k.KnownTo(1, true, 10.9f).Count(), "not before his delay");
    Same(1, k.KnownTo(1, true, 11f).Count(), "after his delay");
    Same(0, k.KnownTo(2, true, 15f).Count(), "the others never");
    k.Witness(0, Enemy, false, new(900, 0, 0), 12f, true);
    Same(900f, k.KnownTo(1, true, 12f).Single().Belief.Pos.X, "the radar shows the current place");
    Same(0, k.Look(12f, team).Count, "no second roll during the same contact");
    Same(0, k.KnownTo(5, false, 12f).Count(), "the enemy's side knows nothing about its own player");
    Same(0, k.KnownTo(1, true, 18.1f).Count(), "forgotten after the memory time");
    k.Forget(Enemy);
    Same(0, k.KnownTo(0, true, 12f).Count(), "the kill feed ends it");
}
{
    var k = new TeamKnowledge(new Random(3));
    TeamPlayer[] team = [Ct(0, always), Ct(1, always with { Radar = 0 }), Ct(2, never), new(3, false, always)];
    k.Witness(0, Enemy, false, spot, 20f, seen: false);
    Same(0, k.Look(20f, team).Count, "a sound is not on the radar");
    k.Witness(2, 8, false, spot, 20f, seen: true);
    var told = k.Called(0, true, -1, 20.2f, team);
    Same(1, told.Count, "one listener heeds the call, and only what the speaker knows himself");
    Same(new Shared(1, Enemy, 21f), told[0], "it can be used a delay after the contact");
    Same(0, k.KnownTo(1, true, 20.5f).Count(), "not yet");
    Same(1, k.KnownTo(1, true, 21f).Count(), "now");
    Same(false, k.KnownTo(1, true, 21f).Single().Belief.Seen, "a heard enemy stays a heard one");
    Same(0, k.KnownTo(3, false, 21f).Count(), "calls stay in the team");
    Same(24f, k.Called(0, true, Enemy, 24f, team)[0].From, "a late call counts from the call on");
    Same(0, k.Called(1, true, -1, 24f, team).Count, "hearsay is not passed on");
    Same(1, k.Called(1, true, -1, 24f, team, passOn: true).Count, "unless he calls his rotation");
    Same(0, k.Called(0, true, 7, 24f, team).Count, "nobody calls what he does not know");
}
{
    var k = new TeamKnowledge(new Random(4));
    k.Witness(0, Enemy, false, spot, 5f, seen: true);
    k.Witness(0, Enemy, false, new(0, 0, 0), 5.5f, seen: false);
    Same(500f, k.KnownTo(0, true, 5.5f).Single().Belief.Pos.X, "a rough sound does not replace a fresh sighting");
    k.Witness(0, Enemy, false, new(0, 0, 0), 6.5f, seen: false);
    var b = k.KnownTo(0, true, 6.5f).Single().Belief;
    Same((0f, 500f, false), (b.Pos.X, b.SeenPos.X, b.Seen), "later it does, and the sighting is kept beside it");
    k.KeepOnly(new HashSet<int> { 1, 2 });
    Same(0, k.KnownTo(0, true, 6.5f).Count(), "gone with the player");
}
{
    // Dice: one roll per contact and bot, a new one after a gap. Low ranks learn little, high ranks nearly everything.
    foreach (var level in Enum.GetValues<InfoLevel>())
    {
        var p = CommsRules.ProfileOf(level);
        var k = new TeamKnowledge(new Random(5));
        TeamPlayer[] team = [Ct(0, p), Ct(1, p)];
        int radar = 0, heard = 0;
        const int Rounds = 4000;
        for (int i = 0; i < Rounds; i++)
        {
            k.Clear();
            for (float t = 0; t < 2f; t += 0.4f)
            {
                k.Witness(0, Enemy, false, spot, 100f * i + t, true);
                radar += k.Look(100f * i + t, team).Count(s => s.User == 1);
            }
            k.Clear();
            k.Witness(0, Enemy, false, spot, 100f * i, false);
            for (int c = 0; c < 3; c++) if (k.Called(0, true, -1, 100f * i + c, team).Count > 0 && c == 0) heard++;
        }
        Same(true, Math.Abs(radar / (double)Rounds - p.Radar) < 0.03, $"{level}: radar chance once per contact ({radar / (double)Rounds:0.00})");
        Same(true, Math.Abs(heard / (double)Rounds - p.Heed) < 0.03, $"{level}: heed chance once per contact ({heard / (double)Rounds:0.00})");
    }
    {
        var half = always with { Heed = 0.5 };
        int partly = 0, all = 0;
        for (int i = 0; i < 2000; i++)
        {
            var k = new TeamKnowledge(new Random(i));
            for (int e = 6; e < 9; e++) k.Witness(0, e, false, spot, 1f, seen: true);
            int got = k.Called(0, true, -1, 1f, [Ct(1, half)]).Count;
            if (got == 3) all++; else if (got > 0) partly++;
        }
        Same(0, partly, "a call about three enemies is heard as a whole or not at all");
        Same(true, Math.Abs(all / 2000.0 - 0.5) < 0.04, "with the chance of one call");
    }
    var again = new TeamKnowledge(new Random(6));
    again.Witness(0, Enemy, false, spot, 1f, true);
    again.Look(1f, [Ct(1, never)]);
    again.Witness(0, Enemy, false, spot, 3.9f, true);
    again.Look(3.9f, [Ct(1, never)]);
    Same((1, 1), (again.Contacts, again.RadarRolls), "short breaks belong to one contact");
    again.Witness(0, Enemy, false, spot, 8f, true);
    again.Look(8f, [Ct(1, never)]);
    Same((2, 2), (again.Contacts, again.RadarRolls), "a new contact after a gap gets new dice");
}

{
    var dice2 = new Random(5);
    for (int i = 0; i < 300; i++)
    {
        var near = HearingRules.FromHit(Vector3.Zero, new(300, 0, 50), dice2);
        var far2 = HearingRules.FromHit(Vector3.Zero, new(3000, 0, 50), dice2);
        Same(true, MathF.Abs(MathF.Atan2(near.Y, near.X)) * 57.3f <= 15.1f && near.Length() is >= 499f and <= 1401f && far2.Length() is >= 499f and <= 1401f, "a hit tells the direction, not the distance");
    }
}

Console.WriteLine($"{checks} checks, {failed} failed");
return failed == 0 ? 0 : 1;
