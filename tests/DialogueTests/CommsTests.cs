namespace HumanBots.Tests;

// Rank based comms: who shares what, how often, and how much a whole team says per round.
internal static partial class EngineTests
{
    private static string Many(string situation, int n, string extra = "") =>
        Line(situation, string.Join("|", Enumerable.Range(0, n).Select(i => $"{(char)('a' + i % 26)}{i} {situation} {extra.Length}")), extra);

    private static void Rank(Rig rig, int id, InfoLevel level, Persona tags = Persona.Team) => (rig.Host[id].Level, rig.Host[id].Tags) = (level, tags);

    private static void OneRollPerContact()
    {
        int shared = 0, again = 0;
        const int runs = 600;
        for (int seed = 0; seed < runs; seed++)
        {
            var rig = new Rig(Many("info.death", 40), seed: seed, rank: InfoLevel.Sparse);
            // Forty reports about the same enemy: still only one decision.
            for (int i = 0; i < 40; i++)
            {
                rig.Engine.Raise(new DialogueRequest("info.death", false) { SpeakerId = 1, ContactId = 7 });
                rig.Wait(0.5f);
            }
            if (rig.Count > 0) shared++;
            if (rig.Count > 1) again++;
        }
        double want = CommsRules.ProfileOf(InfoLevel.Sparse).CallInfo;
        Check(Math.Abs(shared / (double)runs - want) < 0.05, $"shared {shared} of {runs} contacts, wanted {want:0.00}");
        Same(0, again, "the cap of a sparse bot is one line");

        // After a long break the same enemy is a new contact.
        int second = 0;
        for (int seed = 0; seed < runs; seed++)
        {
            var rig = new Rig(Many("info.death", 40), seed: seed, rank: InfoLevel.Sparse);
            if (rig.Engine.Raise(new DialogueRequest("info.death", false) { SpeakerId = 1, ContactId = 7 })) continue;
            rig.Host.Now += 30f;
            if (rig.Engine.Raise(new DialogueRequest("info.death", false) { SpeakerId = 1, ContactId = 7 })) second++;
        }
        Check(second > runs * 0.05, $"a new contact is rolled again ({second})");
    }

    private static void NoRepeats()
    {
        var rig = new Rig(Many("info.contact", 40), rank: InfoLevel.Pro);
        rig.Engine.CommsScale = 2; // every contact is shared
        bool Spot(int speaker, int enemy) => rig.Engine.Raise(new DialogueRequest("info.contact", false) { SpeakerId = speaker, ContactId = enemy, Who = Who.Alive });
        Spot(0, 6);
        rig.Wait(2);
        Same(1, rig.Count, "first report");
        Same(6, rig.Last.ContactId, "the result names the enemy");
        Check(!Spot(0, 6), "the same bot does not report him again");
        Check(!Spot(1, 6), "a teammate does not repeat it right away");
        Check(Spot(1, 7), "another enemy is news");
        rig.Wait(9);
        Check(Spot(2, 6), "later the position is news again");
    }

    private static void InfoCaps()
    {
        foreach (var level in Enum.GetValues<InfoLevel>())
        {
            foreach (bool igl in new[] { false, true })
            {
                var rig = new Rig(Many("info.death", 60), rank: level);
                Rank(rig, 0, level, igl ? Persona.Team | Persona.Igl : Persona.Team);
                int most = 0;
                for (int round = 0; round < 60; round++)
                {
                    int before = rig.Count;
                    for (int e = 5; e < 10; e++)
                        for (int k = 0; k < 3; k++) { rig.Engine.Raise(new DialogueRequest("info.death", false) { SpeakerId = 0, ContactId = e }); rig.Wait(4); }
                    most = Math.Max(most, rig.Count - before);
                    rig.NewRound();
                }
                int cap = CommsRules.ProfileOf(level).InfoCap + (igl && level >= InfoLevel.Basic ? 1 : 0);
                Check(most <= cap, $"{level}{(igl ? " caller" : "")} said {most} info lines, cap {cap}");
                if (level >= InfoLevel.Basic) Same(Math.Min(cap, CommsRules.TeamCaps(level).Info), most, $"{level}{(igl ? " caller" : "")} uses the cap");
            }
        }
    }

    private static void LivingTeam()
    {
        int Info(Action<Rig> prepare)
        {
            var rig = new Rig(Many("info.death", 60), rank: InfoLevel.Pro);
            rig.Engine.CommsScale = 1;
            prepare(rig);
            for (int i = 0; i < 40; i++) { rig.Engine.Raise(new DialogueRequest("info.death", false) { SpeakerId = i % 2, ContactId = 5 + i % 5 }); rig.Wait(2); }
            return rig.Count;
        }
        void Silent(Rig rig) { for (int i = 2; i < 5; i++) Rank(rig, i, InfoLevel.Silent); }
        int pros = Info(_ => { }), carried = Info(Silent);
        int alone = Info(rig => { Silent(rig); for (int i = 0; i < 2; i++) rig.Host[i].Alive = false; });
        Check(pros <= CommsRules.TeamCaps(InfoLevel.Pro).Info, $"pro team cap ({pros})");
        Check(carried < pros, $"three beginners shrink the team budget ({carried} of {pros})");
        Check(alone <= CommsRules.TeamCaps(InfoLevel.Silent).Info, $"only beginners alive: nearly silent ({alone})");
    }

    private static void UncalledPlan()
    {
        string lines = string.Join(",", new[] { "plan.t.default", "plan.eco", "mid.site_call", "mid.lurk_role", "info.death" }.Select(s => Line(s, s)));
        var rig = new Rig(lines, live: false, rank: InfoLevel.Pro);
        rig.Engine.SetPlanCalled(false, false);
        Check(!rig.Raise("plan.t.default") && !rig.Raise("plan.eco") && !rig.Raise("mid.lurk_role", speaker: 1), "no plan lines in freeze time");
        rig.Engine.GoLive();
        Check(!rig.Raise("mid.site_call"), "no plan lines later");
        rig.Wait(20);
        Same(0, rig.Count, "nothing said");
        rig.NewRound(live: false);
        rig.Raise("plan.t.default");
        rig.Wait(3);
        Same("plan.t.default", rig.Last.Text, "the next round starts fresh");
        rig.NewRound(live: false);
        rig.Raise("plan.t.default");
        rig.Engine.SetPlanCalled(false, false);
        rig.Wait(5);
        Same(1, rig.Count, "a waiting plan line is dropped as well");
        var silent = new Rig(lines, live: false, rank: InfoLevel.Silent);
        silent.Raise("plan.t.default");
        silent.Wait(3);
        Same(1, silent.Count, "a called plan is always said, even by beginners");
    }

    private static void VagueCalls()
    {
        string lines = string.Join(",", Line("info.lit", "exact {place} {hp}|numbers {dmg}"), Line("info.lit", "he one shot", "\"when\":[\"vague\",\"low_hp\"]"),
            Line("info.lit", "over {place}", "\"when\":[\"vague\"]"));
        SaidLine Say(InfoLevel level, string place, int hp)
        {
            var rig = new Rig(lines, rank: level);
            rig.Engine.CommsScale = 20;
            rig.Raise("info.lit", speaker: 0, set: r => r.With(Token.Place, place).With(Token.Hp, hp).With(Token.Dmg, 100 - hp));
            rig.Wait(4);
            return rig.Last;
        }
        for (int i = 0; i < 20; i++)
        {
            string text = Say(InfoLevel.Silent, "A long", 60).Text;
            Same("over A", text, "a beginner names the side only");
            Check(Say(InfoLevel.Silent, "catwalk", 12).Text == "he one shot", "no callout he does not know");
            Check(Say(InfoLevel.Pro, "A long", 60).Text is "exact A long 60" or "numbers 40", "a pro is exact");
        }
        Same("A", PlaceNames.Coarse("back of A"), "coarse site");
        Same("mid", PlaceNames.Coarse("top mid"), "coarse mid");
        Same("spawn", PlaceNames.Coarse("CT spawn"), "coarse spawn");
        Same(null, PlaceNames.Coarse("catwalk"), "unknown callout");
        Same(null, PlaceNames.Coarse(""), "no place");
    }

    private static void MixedStack()
    {
        var rig = new Rig(Many("info.death", 60), rank: InfoLevel.Pro);
        Rank(rig, 0, InfoLevel.Silent);
        for (int round = 0; round < 150; round++)
        {
            for (int i = 0; i < 10; i++) { rig.Engine.Raise(new DialogueRequest("info.death", false) { SpeakerId = i % 5, ContactId = 5 + i / 2 }); rig.Wait(3); }
            rig.NewRound();
        }
        double Per(int id) => rig.Host.Said.Count(s => s.Line.Speaker.Id == id) / 150.0;
        double beginner = Per(0), mates = Enumerable.Range(1, 4).Average(Per);
        Check(beginner < 0.15, $"the silver stays quiet between pros ({beginner:0.00} per round)");
        Check(mates > 0.7, $"his teammates talk ({mates:0.00} per round)");
    }

    private static void Answers()
    {
        var rig = new Rig("", rank: InfoLevel.Silent);
        rig.Engine.CommsScale = 0;
        for (int i = 0; i < 4; i++)
        {
            Check(!rig.Engine.SayRaw(0, "own idea", null, DialogueClass.Plan, false, false, ""), "nothing on his own");
            Check(rig.Engine.SayRaw(0, "ok", null, DialogueClass.Plan, false, false, "", answer: true), "a human always gets an answer");
            rig.Wait(5);
        }
        Same(4, rig.Count, "answers");
    }

    private static void Scale()
    {
        int Lines(double scale)
        {
            var rig = new Rig(Many("info.death", 60), rank: InfoLevel.Basic);
            rig.Engine.CommsScale = scale;
            for (int round = 0; round < 60; round++)
            {
                for (int i = 0; i < 10; i++) { rig.Engine.Raise(new DialogueRequest("info.death", false) { SpeakerId = i % 5, ContactId = 5 + i / 2 }); rig.Wait(3); }
                rig.NewRound();
            }
            return rig.Count;
        }
        int off = Lines(0), half = Lines(0.5), one = Lines(1), two = Lines(2);
        Same(0, off, "scale 0 is silent");
        Check(half < one && one < two, $"more scale, more calls ({half}, {one}, {two})");
    }

    private static void Rules()
    {
        InfoLevel[] levels = Enum.GetValues<InfoLevel>();
        var keen = new HearingProfile(HearingRules.HighStep, HearingRules.HighGun, HearingRules.HighError, true);
        var deaf = new HearingProfile(HearingRules.LowStep, HearingRules.LowGun, HearingRules.LowError, false);
        System.Numerics.Vector3 me = default, near = new(500, 0, 0);
        SoundCall Hear(HearingProfile ear, float gunAge, float stepAge, bool silent) => HearingRules.HeardSound(ear, me, near, gunAge, false, stepAge, silent, 1500f);
        Same(SoundCall.Steps, Hear(keen, 99f, 0.2f, false), "a high rank calls close steps");
        Same(SoundCall.Shots, Hear(keen, 0.2f, 0.2f, false), "shots come before steps");
        Same(SoundCall.None, Hear(keen, 99f, 0.2f, true), "walking stays unheard");
        Same(SoundCall.None, Hear(keen, 99f, 2f, false), "an old step is no news");
        Same(SoundCall.None, Hear(deaf, 0.2f, 0.2f, false), "a low rank cannot place a sound");
        (int Elo, InfoLevel Level)[] cases = [(0, InfoLevel.Silent), (5499, InfoLevel.Silent), (5500, InfoLevel.Sparse), (11000, InfoLevel.Basic), (16000, InfoLevel.Good), (22000, InfoLevel.Strong), (29000, InfoLevel.Pro)];
        foreach (var (elo, level) in cases) Same(level, CommsRules.LevelOf(elo), $"elo {elo}");
        foreach (var (low, high) in levels.Zip(levels.Skip(1)))
        {
            var (a, b) = (CommsRules.ProfileOf(low), CommsRules.ProfileOf(high));
            Check(a.CallInfo < b.CallInfo && a.InfoCap <= b.InfoCap && a.CallPlan < b.CallPlan && a.Radar < b.Radar && a.Heed < b.Heed && a.Delay > b.Delay, $"{high} knows and shares more than {low}");
            var (x, y) = (CommsRules.TeamCaps(low), CommsRules.TeamCaps(high));
            Check(x.Info <= y.Info && x.Plan <= y.Plan && x.Total < y.Total, $"caps of {high} are not below {low}");
            Check(CommsRules.Talk(low) < CommsRules.Talk(high) && CommsRules.Banter(low) <= CommsRules.Banter(high), $"{high} talks more than {low}");
        }
        double weak = CommsRules.PlanChance(InfoLevel.Silent, [InfoLevel.Pro, InfoLevel.Pro]), strong = CommsRules.PlanChance(InfoLevel.Pro, [InfoLevel.Silent, InfoLevel.Silent]);
        Check(Math.Abs(weak - 0.55) < 0.01 && Math.Abs(strong - 0.55) < 0.01, $"caller and team weigh the same ({weak:0.00}, {strong:0.00})");
        Same(0.0, CommsRules.PlanChance(InfoLevel.Pro, []), "nobody there");
    }

    // Whole simulated matches with the real packs.
    private static void Density(string packs)
    {
        const int matches = 12;
        int before = _failed;
        Console.WriteLine($"lines per team and round, {matches} simulated matches per rank:");
        Console.WriteLine("  rank      info  plan  calls   goal        micro  banter  anger  team   all chat  silent rounds");
        double last = -1;
        foreach (var level in Enum.GetValues<InfoLevel>())
        {
            var r = Simulator.Measure(packs, level.ToString(), matches);
            var (min, max) = CommsRules.TeamLinesPerRound(level);
            Console.WriteLine(FormattableString.Invariant($"  {level,-8} {r.Info,5:0.00} {r.Plan,5:0.00}  {r.Calls,5:0.00}   {min:0.0} - {max:0.0}   {r.Micro,5:0.00}   {r.Banter,5:0.00}  {r.Temper,5:0.00}  {r.Team,5:0.00}   {r.AllChat,5:0.00}     {100 * r.Silent,3:0} %"));
            Check(r.Calls >= min && r.Calls <= max, $"{level}: {r.Calls:0.00} calls per round, goal {min} to {max}");
            Check(r.Calls > last, $"{level} calls more than the rank below ({r.Calls:0.00}, {last:0.00})");
            last = r.Calls;
            if (level == InfoLevel.Silent) Check(r.Team - r.Temper + r.AllChat <= 1.0, $"a silent team says {r.Team - r.Temper:0.00} lines without anger in team chat and {r.AllChat:0.00} in all chat");
            var caps = CommsRules.TeamCaps(level);
            foreach (var round in r.Hosts.SelectMany((h, i) => h.Said.Where(s => !s.Line.AllChat).GroupBy(s => (i, s.Round, s.Line.Speaker.IsCt))))
            {
                Check(round.Count(s => s.Line.Class == DialogueClass.Info) <= caps.Info, $"{level}: too much info in one round");
                foreach (var bot in round.Where(s => s.Line.Class == DialogueClass.Info).GroupBy(s => s.Line.Speaker.Id))
                    Check(bot.Count() <= CommsRules.ProfileOf(level).InfoCap + ((bot.First().Line.Speaker.Tags & Persona.Igl) != 0 && level >= InfoLevel.Basic ? 1 : 0), $"{level}: one bot talks too much");
            }
            // Beginners never give exact numbers, and nobody gives any for what he only heard.
            foreach (var line in r.Hosts.SelectMany(h => h.Said).Select(s => s.Line).Where(l => l.Class == DialogueClass.Info))
            {
                if (level == InfoLevel.Silent && line.Situation != "clutch.enter") Check(!line.Text.Any(char.IsDigit), $"beginner with numbers: '{line.Text}'");
                if (line.Situation.StartsWith("info.heard_")) Check(line.Template.Contains("{place}") && !line.Text.Any(char.IsDigit), $"sound call '{line.Text}'");
            }
        }
        var mixed = Simulator.Measure(packs, "mixed", matches);
        double By(params InfoLevel[] levels)
        {
            var bots = mixed.Hosts.SelectMany(h => h.Players.Select(p => (h, p))).Where(x => levels.Contains(x.p.Level)).ToList();
            return bots.Sum(x => x.h.Said.Count(s => s.Line.Speaker.Id == x.p.Id && s.Line.Class == DialogueClass.Info)) / (double)Math.Max(1, bots.Count);
        }
        double low = By(InfoLevel.Silent, InfoLevel.Sparse), high = By(InfoLevel.Strong, InfoLevel.Pro);
        Console.WriteLine(FormattableString.Invariant($"  mixed    {mixed.Info,5:0.00} {mixed.Plan,5:0.00}  {mixed.Calls,5:0.00}               info lines per bot and match: {low:0.0} (silent, sparse), {high:0.0} (strong, pro)"));
        Check(low * 3 < high, $"in a mixed stack the better players do the talking ({low:0.0} and {high:0.0} info lines per match)");
        var full = Simulator.Measure(packs, "silent", matches, full: true);
        Console.WriteLine(FormattableString.Invariant($"  full      {full.Info,5:0.00} {full.Plan,5:0.00}  {full.Calls,5:0.00}   (humanbots_comms full, lowest rank)"));
        Check(full.Calls > 2, $"full keeps the old density ({full.Calls:0.00})");
        Console.WriteLine($"{(_failed == before ? "ok  " : "FAIL")} density per rank");
    }
}
