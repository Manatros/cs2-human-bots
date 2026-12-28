using System.Text.RegularExpressions;

namespace HumanBots.Tests;

internal static partial class EngineTests
{
    private static int _checks, _failed;
    private static string _test = "";

    private static void Check(bool ok, string what)
    {
        _checks++;
        if (ok) return;
        _failed++;
        Console.WriteLine($"  FAIL {_test}: {what}");
    }

    private static void Same<T>(T expected, T actual, string what) =>
        Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{what}: expected '{expected}', got '{actual}'");

    // One engine with ten bots (0-4 T, 5-9 CT) and exactly the lines a test needs.
    private sealed class Rig
    {
        public readonly FakeHost Host = new();
        public readonly DialogueEngine Engine;
        public readonly DialogueLibrary Library;
        public readonly List<string> Warnings = new();

        public Rig(string lines, string exchanges = "", int seed = 1, bool live = true, DialogueTier tier = DialogueTier.Mid, InfoLevel? rank = null)
        {
            for (int i = 0; i < 10; i++) Host.Players.Add(new FakePlayer { Id = i, UserId = 100 + i, Name = $"Bot{i}", IsCt = i >= 5, Tier = tier, Level = rank ?? InfoLevel.Basic });
            var schema = Setup.Schema();
            foreach (var spec in schema.Situations.Values) { Array.Fill(spec.Chance, 1.0); spec.Share = 1.0; } // tests are about rules, not about luck
            Library = new DialogueLibrary(schema);
            Library.LoadPack("test", $"{{\"lines\":[{lines}],\"exchanges\":[{exchanges}]}}", Warnings.Add);
            Engine = new DialogueEngine(schema, Library, Host, new Random(seed)) { RankComms = rank != null, RankTemper = rank != null }; // most rules do not depend on the rank
            Engine.BeginRound();
            if (live) Engine.GoLive();
            Host.Now += 60f; // calm
        }

        public List<string> Texts => Host.Said.Select(s => s.Line.Text).ToList();
        public SaidLine Last => Host.Said[^1].Line;
        public int Count => Host.Said.Count;

        public void Wait(float seconds)
        {
            for (float t = 0; t < seconds; t += 0.25f) { Host.Now += 0.25f; Engine.Tick(); }
        }

        public bool Raise(string situation, bool isCt = false, int speaker = -1, int about = -1, int enemy = -1, Who who = Who.Any, Action<DialogueRequest>? set = null, Func<DialogueRequest, bool>? still = null)
        {
            var req = new DialogueRequest(situation, isCt) { SpeakerId = speaker, AboutId = about, EnemyId = enemy, Who = who, StillTrue = still };
            set?.Invoke(req);
            return Engine.Raise(req);
        }

        public void NewRound(bool live = true)
        {
            Host.View = Host.View with { Round = Host.View.Round + 1 };
            Engine.BeginRound();
            if (live) Engine.GoLive();
            Host.Now += 60f;
        }
    }

    private static string Line(string situation, string texts, string extra = "") =>
        $"{{\"id\":\"{situation}{_checks}\",\"situation\":\"{situation}\"{(extra.Length > 0 ? "," + extra : "")},\"text\":[{string.Join(",", texts.Split('|').Select(t => $"\"{t}\""))}]}}";

    public static int Run(string? packs)
    {
        (string, Action)[] tests =
        [
            ("schema and enums agree", SchemaNames), ("every situation is wired", Wiring), ("place names", Places), ("pistol rounds", Pistol),
            ("weapon names", Weapons), ("tokens and length", Tokens), ("template and tokens in the result", Template), ("match memory", Memory),
            ("opening words", Openings), ("filters", Filters), ("conditions", Conditions), ("clutch advice fits side and bomb", Guards),
            ("exchanges", Exchanges), ("exchange re-validation", Revalidation), ("personas in exchanges", ExchangePersonas), ("follow-ups", FollowUps),
            ("priority", Priority), ("budgets", Budgets), ("clutch silence", Silence), ("banter needs calm", Calm), ("all chat pacing", AllChat),
            ("stale lines", Stale), ("unseen enemies", Unseen), ("round end facts", RoundFacts), ("queue limit", QueueLimit), ("enemies answer in all chat", EnemyAnswers), ("chat levels", Levels), ("moods", Moods), ("relations", Relations), ("raw text", Raw), ("side swap", SideSwap),
            ("broken packs", Broken), ("idle tick allocates nothing", IdleTick), ("fuzz", Fuzz), ("calls name the site", MustSite), ("callouts per map", MapPlaces),
            ("one decision per contact", OneRollPerContact), ("nobody repeats a call", NoRepeats), ("info cap per bot", InfoCaps), ("team caps follow the living team", LivingTeam),
            ("no call, no plan", UncalledPlan), ("beginners stay vague", VagueCalls), ("mixed stack", MixedStack), ("answers to humans", Answers), ("comms scale", Scale), ("comms rules", Rules),
            ("anger by rank", TemperByRank), ("anger needs a cause", TemperCauses), ("anger has its own budget", TemperBudget), ("selfish acts", TemperActs), ("anger invariants", TemperInvariants)
        ];
        foreach (var (name, test) in tests)
        {
            _test = name;
            int before = _failed;
            try { test(); }
            catch (Exception ex) { _failed++; Console.WriteLine($"  FAIL {name}: {ex}"); }
            Console.WriteLine($"{(_failed == before ? "ok  " : "FAIL")} {name}");
        }
        if (packs != null)
        {
            _test = "real packs"; RealPacks(packs);
            _test = "density per rank"; Density(packs);
            _test = "anger per rank"; TemperDensity(packs);
        }
        Console.WriteLine($"{tests.Length + (packs != null ? 3 : 0)} tests, {_checks} checks, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    // ---- data ----

    private static void SchemaNames()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(Setup.Resource("HumanBots.schema.json"));
        void Equal(string key, IEnumerable<string> code, bool names = false)
        {
            var node = doc.RootElement.GetProperty(key);
            var json = names ? node.EnumerateObject().Select(x => x.Name) : node.EnumerateArray().Select(x => x.GetString()!);
            Same(string.Join(" ", json.Order()), string.Join(" ", code.Order()), key);
        }
        Equal("conditions", DialogueNames.Conditions.Keys);
        Equal("personas", DialogueNames.PersonaTags.Keys);
        Equal("moods", DialogueNames.Moods.Keys);
        Equal("tiers", DialogueNames.Tiers.Keys);
        Equal("tokens", DialogueNames.Tokens.Keys, names: true);
        foreach (var (name, token) in DialogueNames.Tokens) Same(name, DialogueNames.NameOf(token), "token name");
        foreach (var s in Setup.Schema().Situations.Values)
        {
            Same(4, s.Chance.Length, $"{s.Name} chances");
            foreach (var (follow, _) in s.Follow) Check(Setup.Schema().Situations.ContainsKey(follow), $"{s.Name} follows with unknown {follow}");
            Check(s.Voice.Length == 0 || Setup.Schema().Voices.Contains(s.Voice), $"{s.Name} voice {s.Voice}");
        }
    }

    // Each situation of the schema is raised somewhere, and the plugin raises nothing the schema does not know.
    private static void Wiring()
    {
        var schema = Setup.Schema();
        string code = Setup.Wiring() + Setup.Resource("wiring.md");
        var used = Regex.Matches(code, "\"((?:plan|eco|mid|info|micro|bomb|clutch|praise|social|round|tilt|strat|drama|all)\\.[a-z_.]*[a-z_])\"").Select(m => m.Groups[1].Value).ToHashSet();
        foreach (var s in schema.Situations.Values) foreach (var (follow, _) in s.Follow) used.Add(follow);
        foreach (string name in schema.Situations.Keys) Check(used.Contains(name), $"{name} is never raised");
        foreach (string name in used) Check(schema.Situations.ContainsKey(name), $"{name} is raised but unknown");
    }

    private static void Places()
    {
        (string Raw, string Want)[] cases =
        [
            ("ARamp", "A ramp"), ("BackofB", "back of B"), ("LongDoors", "long doors"), ("OutsideLong", "outside long"), ("UnderA", "under A"),
            ("ExtendedA", "extended A"), ("Hole", "hole"), ("BombsiteA", "A site"), ("BombsiteB", "B site"), ("LongA", "A long"), ("ShortA", "A short"),
            ("CTSpawn", "CT spawn"), ("TSpawn", "T spawn"), ("TopofMid", "top mid"), ("Middle", "mid"), ("MidDoors", "mid doors"), ("BDoors", "B doors"),
            ("Catwalk", "catwalk"), ("UpperTunnel", "upper tunnel"), ("SideAlley", "side alley"), ("Service_Hall", "service hall"), ("TRamp", "T ramp"),
            ("BackAlley", "back alley"), ("Vent2", "vent 2"), ("MainHall", "main hall"), ("A long", "A long"), ("", ""), ("None", ""), ("Unknown", "")
        ];
        foreach (var (raw, want) in cases) Same(want, PlaceNames.Format(raw), raw);
        Same("", PlaceNames.Format(null), "null");
        Same("A", PlaceNames.SiteOf("BombsiteA"), "site A");
        Same("", PlaceNames.SiteOf("Middle"), "no site");
    }

    private static void Pistol()
    {
        foreach (int max in new[] { 24, 30, 16 })
            for (int played = 0; played < max + 12; played++)
                Same(played == 0 || played == max / 2, RoundRules.IsPistolRound(played, max), $"mr{max} after {played} rounds");
        Check(!RoundRules.IsPistolRound(12, 24, halftime: false), "no halftime, no second pistol round");
    }

    private static void Weapons()
    {
        Same("m4", WeaponNames.Short("weapon_m4a1_silencer"), "m4a1-s");
        Same("ak", WeaponNames.Short("ak47"), "ak");
        Same("knife", WeaponNames.Short("weapon_knife_karambit"), "knife");
        Same("knife", WeaponNames.Short("bayonet"), "bayonet");
        Same("", WeaponNames.Short(null), "nothing");
    }

    // ---- selection ----

    private static void Tokens()
    {
        var rig = new Rig(Line("info.death", "{place} lit {dmg}|plain"));
        rig.Raise("info.death", speaker: 0);
        Same("plain", rig.Texts[0], "text without its tokens is never used");
        rig.Wait(5);
        rig.Raise("info.death", speaker: 1, set: r => r.With(Token.Place, "A long").With(Token.Dmg, 87));
        Same("A long lit 87", rig.Texts[1], "tokens are filled");

        string longText = new('x', 60);
        rig = new Rig(Line("info.death", longText + " {place}|short {place}"));
        rig.Raise("info.death", speaker: 0, set: r => r.With(Token.Place, "A long"));
        Same("short A long", rig.Texts[0], "more than 64 characters after expansion");

        rig = new Rig(Line("tilt.bad_stats", "im {kills} and {deaths} at {score}"), live: false);
        rig.Host[2].Kills = 1; rig.Host[2].Deaths = 9;
        rig.Host.View = rig.Host.View with { ScoreT = 2, ScoreCt = 7 };
        rig.Raise("tilt.bad_stats", speaker: 2);
        rig.Wait(4);
        Same("im 1 and 9 at 2-7", rig.Texts[0], "scoreboard tokens, own score first");
    }

    private static void Template()
    {
        var rig = new Rig(Line("info.death", "{place}, lit {dmg}"));
        rig.Raise("info.death", speaker: 0, set: r => r.With(Token.Place, "A long").With(Token.Dmg, 87));
        Same("{place}, lit {dmg}", rig.Last.Template, "untouched template");
        Same("A long", rig.Last.Tokens["place"], "place value");
        Same("87", rig.Last.Tokens["dmg"], "damage value");
        Same(2, rig.Last.Tokens.Count, "only the tokens of the text");
        Same(rig.Last.Text, DialogueEngine.Expand(rig.Last.Template, rig.Last.Tokens), "same expansion");
        Same("87 an A long", DialogueEngine.Expand("{dmg} an {place}", rig.Last.Tokens), "a translation may change the order");
        Same("{nope} 87 {", DialogueEngine.Expand("{nope} {dmg} {", rig.Last.Tokens), "broken translation");
    }

    private static void Memory()
    {
        var rig = new Rig(Line("info.death", "one|two|three|four|five|six"));
        for (int i = 0; i < 12; i++)
        {
            Check(rig.Raise("info.death", speaker: i % 5), "raised");
            rig.Wait(4);
            if (i % 2 == 1) rig.NewRound();
        }
        Same(12, rig.Count, "all said");
        Same(6, rig.Texts.Take(6).Distinct().Count(), "nothing repeats before everything was used");
        Same(string.Join(" ", rig.Texts.Take(6)), string.Join(" ", rig.Texts.Skip(6)), "then the longest unused one comes back first");
        rig.Engine.ResetMatch();
        rig.NewRound();
        rig.Raise("info.death", speaker: 0);
        Same(13, rig.Count, "a new match starts fresh");
    }

    private static void Openings()
    {
        for (int seed = 0; seed < 20; seed++)
        {
            var rig = new Rig(Line("info.death", "nice a|nice b|nice c|well d|well e|well f"), seed: seed);
            for (int i = 0; i < 6; i++) { rig.Raise("info.death", speaker: i % 5); rig.Wait(4); if (i % 2 == 1) rig.NewRound(); }
            for (int i = 1; i < 4; i++) Check(rig.Texts[i][..4] != rig.Texts[i - 1][..4], $"seed {seed}: '{rig.Texts[i - 1]}' then '{rig.Texts[i]}'");
        }
    }

    private static void Filters()
    {
        var rig = new Rig(Line("info.death", "low", "\"tiers\":[\"low\"]") + "," + Line("info.death", "mid", "\"tiers\":[\"mid\"]"));
        rig.Raise("info.death", speaker: 0);
        Same("mid", rig.Texts[0], "tier");

        rig = new Rig(Line("info.death", "angry", "\"moods\":[\"tilted\"]") + "," + Line("info.death", "ego", "\"personas\":[\"ego\"]"));
        rig.Raise("info.death", speaker: 0);
        Same(0, rig.Count, "no fitting mood or persona");
        rig.Host[0].Tags = Persona.Ego;
        rig.Raise("info.death", speaker: 0);
        Same("ego", rig.Last.Text, "persona");
        for (int i = 0; i < 4; i++) rig.Engine.Social.TeamKilled(1, 2);
        rig.Wait(4);
        rig.Raise("info.death", speaker: 1);
        Same("angry", rig.Last.Text, "mood");

        rig = new Rig(Line("bomb.plant_t", "planted"), tier: DialogueTier.Pro);
        rig.Host.Players[3].IsBot = false;
        for (int i = 0; i < 5; i++) if (i != 3) rig.Host[i].Alive = false;
        rig.Raise("bomb.plant_t", who: Who.Alive);
        rig.Wait(3);
        Same(0, rig.Count, "humans never speak");
    }

    private static void Conditions()
    {
        void Fits(string cond, bool expected, Action<Rig> prepare, string situation = "info.death", int about = -1, Action<DialogueRequest>? set = null)
        {
            foreach (bool negate in new[] { false, true })
            {
                var rig = new Rig(Line(situation, "yes", $"\"when\":[\"{(negate ? "!" : "")}{cond}\"]"));
                prepare(rig);
                rig.Raise(situation, speaker: 0, about: about, set: set);
                rig.Wait(4);
                Same(expected != negate, rig.Count == 1, $"{(negate ? "!" : "")}{cond}");
            }
        }
        void Foes(Rig r, int alive) { for (int i = 5 + alive; i < 10; i++) r.Host[i].Alive = false; }

        Fits("last_enemy", true, r => Foes(r, 1));
        Fits("last_enemy", false, r => Foes(r, 2));
        Fits("low_hp", true, _ => { }, set: r => r.With(Token.Hp, 25));
        Fits("low_hp", false, _ => { }, set: r => r.With(Token.Hp, 26));
        Fits("low_hp", false, _ => { });
        Fits("have_kit", true, r => r.Host[0].Kit = true);
        Fits("have_kit", false, r => r.Host[1].Kit = true);
        Fits("have_util", true, r => r.Host[0].Util = true);
        Fits("have_util", false, _ => { });
        Fits("side_t", true, _ => { });
        Fits("unseen", false, _ => { });
        Fits("side_ct", false, _ => { });
        Fits("score_blowout_loss", true, r => r.Host.View = r.Host.View with { ScoreT = 1, ScoreCt = 7 });
        Fits("score_blowout_loss", false, r => r.Host.View = r.Host.View with { ScoreT = 2, ScoreCt = 7 });
        Fits("match_point_us", true, r => r.Host.View = r.Host.View with { ScoreT = 12, ScoreCt = 7, Round = 20 });
        Fits("match_point_them", true, r => r.Host.View = r.Host.View with { ScoreT = 7, ScoreCt = 12, Round = 20 });
        Fits("match_point_us", false, r => r.Host.View = r.Host.View with { ScoreT = 13, ScoreCt = 12, Round = 26 });
        Fits("last_round_half", true, r => r.Host.View = r.Host.View with { Round = 12 });
        Fits("second_half", true, r => r.Host.View = r.Host.View with { Round = 13 });
        Fits("loss_streak", true, r => r.Host.View = r.Host.View with { StreakT = -3 });
        Fits("b_is_human", true, r => r.Host[1].IsBot = false, "praise.multi", about: 1);
        Fits("b_top_frag", true, r => r.Host[1].Kills = 9, "praise.multi", about: 1);
        Fits("b_top_frag", false, r => { r.Host[1].Kills = 9; r.Host[2].Kills = 9; }, "praise.multi", about: 1);
        Fits("grudge", true, r => r.Engine.Social.TeamKilled(0, 1), "praise.multi", about: 1);
        Fits("b_repeat", false, _ => { }, "praise.multi", about: 1);
        Fits("b_repeat", true, r => { r.Raise("praise.multi", speaker: 0, about: 1, still: _ => false); r.Wait(4); }, "praise.multi", about: 1);
        Fits("a_alive", false, r => r.Host[0].Alive = false);
    }

    private static void Guards()
    {
        foreach (var (text, side, planted, ok) in new[]
        {
            ("play the clock", false, true, true), ("play the clock", false, false, false), ("play the clock", true, true, false),
            ("just defuse", true, true, true), ("just defuse", true, false, false), ("just defuse", false, true, false),
            ("get the bomb down", false, false, true), ("get the bomb down", false, true, false), ("isolate him", true, false, true)
        })
        {
            var rig = new Rig(Line("clutch.enter", text));
            rig.Host.View = rig.Host.View with { BombPlanted = planted };
            int solo = side ? 5 : 0, dead = solo + 1;
            for (int i = dead; i < solo + 5; i++) rig.Host[i].Alive = false;
            rig.Raise("clutch.enter", isCt: side, speaker: dead, about: solo, who: Who.Dead);
            Same(ok, rig.Count == 1, $"'{text}' side={(side ? "CT" : "T")} planted={planted}");
        }
    }

    // ---- exchanges ----

    private const string Talk = """
        {"id":"talk","situation":"strat.no_trade","turns":[
          {"speaker":"a","text":["{b} trade me"]},
          {"speaker":"b","delay":[1.2,2.4],"text":["i was blind"]},
          {"speaker":"c","delay":[1.2,2.4],"text":["stop it"]}]}
        """;

    private static Rig TalkRig(int seed = 1)
    {
        var rig = new Rig("", Talk, seed);
        rig.Host[0].Alive = false;
        rig.Raise("strat.no_trade", speaker: 0, about: 1, who: Who.Dead);
        return rig;
    }

    private static void Exchanges()
    {
        for (int seed = 0; seed < 10; seed++)
        {
            var rig = TalkRig(seed);
            rig.Wait(12);
            Same("Bot1 trade me|i was blind|stop it", string.Join("|", rig.Texts), "all turns in order");
            Same(0, rig.Host.Said[0].Line.Speaker.Id, "a speaks");
            Same(1, rig.Host.Said[1].Line.Speaker.Id, "b answers");
            int c = rig.Host.Said[2].Line.Speaker.Id;
            Check(c is 2 or 3 or 4, "c is a third teammate");
            for (int i = 1; i < 3; i++) Check(rig.Host.Said[i].At - rig.Host.Said[i - 1].At is >= 1.1f and <= 2.9f, "readable rhythm");
            Same(1, rig.Engine.ExchangesStarted, "started");
            Same(1, rig.Engine.ExchangesCompleted, "completed");
        }
    }

    private static void Revalidation()
    {
        (string What, Action<Rig> Change)[] cases =
        [
            ("b died", r => r.Host[1].Alive = false),
            ("b left", r => r.Host[1].Present = false),
            ("slot taken over by somebody else", r => r.Host[1].UserId = 999)
        ];
        foreach (var (what, change) in cases)
        {
            var rig = TalkRig();
            while (rig.Count == 0) rig.Wait(0.25f);
            change(rig);
            rig.Wait(12);
            Same(1, rig.Count, what);
            Same(0, rig.Engine.ExchangesCompleted, what + ", not completed");
        }

        var fact = new Rig("", Talk);
        bool still = true;
        fact.Raise("strat.no_trade", speaker: 0, about: 1, still: _ => still);
        while (fact.Count == 0) fact.Wait(0.25f);
        still = false;
        fact.Wait(12);
        Same(1, fact.Count, "the fact is gone");

        var human = new Rig(Line("strat.no_trade", "{b} pls"), Talk);
        human.Host[1].IsBot = false;
        human.Raise("strat.no_trade", speaker: 0, about: 1);
        human.Wait(12);
        Same("Bot1 pls", string.Join("|", human.Texts), "no conversation with a human as b");

        var round = TalkRig();
        while (round.Count == 0) round.Wait(0.25f);
        round.NewRound();
        round.Wait(12);
        Same(1, round.Count, "a new round ends the talk");
    }

    private static void ExchangePersonas()
    {
        var rig = new Rig("", """
            {"id":"order","situation":"plan.eco","turns":[
              {"speaker":"a","text":["eco"]},{"speaker":"c","personas":["ego"],"text":["no"]}]}
            """, live: false);
        for (int i = 0; i < 5; i++) if (i != 2) rig.Host[i].Tags = Persona.Team;
        rig.Host[2].Tags = Persona.Ego;
        rig.Raise("plan.eco");
        rig.Wait(8);
        Same("eco|no", string.Join("|", rig.Texts), "ego bots may answer");
        Check(rig.Host.Said[0].Line.Speaker.Id != 2, "but never start a call they do not make");
        Same(2, rig.Host.Said[1].Line.Speaker.Id, "ego answers");
    }

    private static void FollowUps()
    {
        int answers = 0, wrong = 0;
        for (int seed = 0; seed < 200; seed++)
        {
            var rig = new Rig(Line("strat.no_trade", "{b} trade") + "," + Line("strat.defend_self", "no {b}"), seed: seed);
            rig.Raise("strat.no_trade", speaker: 0, about: 1);
            rig.Wait(8);
            if (rig.Count < 2) continue;
            answers++;
            if (rig.Host.Said[1].Line.Speaker.Id != 1 || rig.Texts[1] != "no Bot0") wrong++;
        }
        Check(answers is > 50 and < 130, $"about 45 % defend themselves ({answers}/200)");
        Same(0, wrong, "the accused answers the accuser");
        var talk = new Rig(Line("strat.defend_self", "extra"), Talk);
        talk.Raise("strat.no_trade", speaker: 0, about: 1);
        talk.Wait(15);
        Check(!talk.Texts.Contains("extra"), "no second defence after an exchange");
    }

    // ---- pacing ----

    private static void Priority()
    {
        var rig = new Rig(Line("info.death", "info") + "," + Line("praise.multi", "ns") + "," + Line("mid.rotate", "rotating"));
        rig.Raise("praise.multi", about: 1);
        rig.Wait(4);
        Same("ns", rig.Last.Text, "banter in a calm moment");
        rig.Raise("info.death", speaker: 0);
        Same("info", rig.Last.Text, "banter never delays info");
        rig.Raise("mid.rotate", speaker: 2);
        rig.Raise("info.death", speaker: 1);
        Same(2, rig.Count, "same moment: nothing overlaps");
        rig.Wait(5);
        Same("rotating", rig.Last.Text, "the plan waits its turn");
    }

    // Known site: only lines that say it. Unknown site: the vague line is allowed.
    private static void MustSite()
    {
        const string call = "plan.t.fast_exec";
        for (int seed = 0; seed < 20; seed++)
        {
            var rig = new Rig(Line(call, "go fast now|fast {site}"), seed: seed, live: false);
            rig.Engine.Raise(new DialogueRequest(call, false).With(Token.Site, "B"));
            rig.Wait(3);
            Check(rig.Host.Said.Count == 1 && rig.Host.Said[0].Line.Text.Contains('B'), "the call names the site");
        }
        var blind = new Rig(Line(call, "go fast now|fast {site}"), live: false);
        blind.Engine.Raise(new DialogueRequest(call, false));
        blind.Wait(3);
        Same("go fast now", blind.Host.Said.Count > 0 ? blind.Host.Said[0].Line.Text : "", "without a site no open placeholder");
    }

    private static void MapPlaces()
    {
        PlaceNames.Load("{ \"de_x\": { \"Catwalk\": \"short\" } }");
        PlaceNames.UseMap("de_x_night");
        Same("short", PlaceNames.Format("Catwalk"), "callout of the map");
        PlaceNames.UseMap("de_other");
        Same("catwalk", PlaceNames.Format("Catwalk"), "other map");
    }

    private static void Budgets()
    {
        string all = string.Join(",", new[] { "info.death", "praise.multi", "mid.rotate", "micro.blinded", "strat.bait", "tilt.whiff" }
            .Select(s => Line(s, string.Join("|", Enumerable.Range(0, 40).Select(i => $"{(char)('a' + i % 26)}{i} {s}")))));
        foreach (int level in new[] { 1, 2 })
        {
            var rig = new Rig(all);
            rig.Engine.ChatLevel = level;
            for (int i = 0; i < 60; i++)
            {
                rig.Raise("info.death", speaker: i % 5);
                rig.Raise("praise.multi", about: i % 5);
                rig.Raise("mid.rotate", speaker: (i + 1) % 5);
                rig.Raise("micro.blinded", speaker: (i + 2) % 5);
                rig.Raise("strat.bait", about: (i + 3) % 5);
                rig.Raise("tilt.whiff", speaker: (i + 4) % 5);
                rig.Wait(2);
            }
            int info = rig.Host.Said.Count(s => s.Line.Class == DialogueClass.Info), social = rig.Host.Said.Count(s => s.Line.Class == DialogueClass.Social);
            if (level == 1)
            {
                Check(info <= 5, $"info lines {info}");
                Check(rig.Count - social <= 8, $"tactical lines {rig.Count - social}");
                Same(1, social, "one topic in the live phase, even under fire of events");
            }
            else Check(rig.Count is > 6 and <= 24, $"verbose is livelier but bounded ({rig.Count})");
        }
    }

    private static void Silence()
    {
        string lines = string.Join(",", new[] { "info.death", "praise.multi", "mid.rotate", "micro.stick_defuse", "clutch.enter", "clutch.solo_plan" }.Select(s => Line(s, s)));
        var rig = new Rig(lines);
        for (int i = 6; i < 10; i++) rig.Host[i].Alive = false;
        rig.Engine.EnterClutch(isCt: true, clutcherId: 5);
        rig.Raise("praise.multi", isCt: true, about: 5);
        rig.Raise("info.death", isCt: true, speaker: 6);
        rig.Raise("mid.rotate", isCt: true, speaker: 5);
        rig.Raise("micro.stick_defuse", isCt: true, speaker: 6);
        rig.Wait(15);
        Same(0, rig.Count, "radio silence");
        rig.Raise("clutch.enter", isCt: true, about: 5, who: Who.Dead);
        rig.Wait(3);
        Same("clutch.enter", rig.Last.Text, "last info of the dead");
        rig.Raise("micro.stick_defuse", isCt: true, speaker: 5);
        rig.Wait(5);
        Same("micro.stick_defuse", rig.Last.Text, "the clutcher may call");
        rig.Raise("info.death", isCt: false, speaker: 0);
        rig.Wait(2);
        Same("info.death", rig.Last.Text, "the other team is not affected");
        rig.Engine.EndRound();
        rig.Raise("praise.multi", isCt: true, about: 5);
        rig.Wait(5);
        Same("praise.multi", rig.Last.Text, "silence ends with the round");
    }

    private static void Calm()
    {
        var rig = new Rig(Line("praise.multi", "ns") + "," + Line("tilt.whiff", "so close"));
        rig.Engine.Contact();
        rig.Raise("praise.multi", about: 1, who: Who.Alive);
        rig.Wait(6);
        Same(0, rig.Count, "nobody alive chats during a fight");
        rig.Wait(8);
        Same(1, rig.Count, "but later, when it is calm");
        rig = new Rig(Line("tilt.whiff", "so close"));
        rig.Host[0].Alive = false;
        rig.Engine.Contact();
        rig.Raise("tilt.whiff", speaker: 0, who: Who.Dead);
        rig.Wait(5);
        Same(1, rig.Count, "the dead only wait a moment");
    }

    private static void AllChat()
    {
        var rig = new Rig(Line("all.ns", string.Join("|", Enumerable.Range(0, 30).Select(i => $"{(char)('a' + i % 26)}{i}"))) + "," + Line("all.pistol_vs_rifle", "wow|omg|really") + "," + Line("all.gg_win", "gg"));
        for (int r = 0; r < 12; r++)
        {
            for (int i = 0; i < 5; i++) { rig.Raise("all.ns", speaker: i, enemy: 5); rig.Raise("all.pistol_vs_rifle", speaker: i, enemy: 6); rig.Wait(4); }
            rig.NewRound();
        }
        var rounds = rig.Host.Said.Select(s => s.Round).ToList();
        for (int i = 1; i < rounds.Count; i++) Check(rounds[i] - rounds[i - 1] >= 2, "at most one topic in two rounds");
        Check(rig.Host.Said.All(s => s.Line.AllChat), "all chat only");
        int before = rig.Count;
        rig.Engine.AllChatEnabled = false;
        rig.Raise("all.gg_win");
        rig.Wait(5);
        Same(before, rig.Count, "switched off");
        rig.Engine.AllChatEnabled = true;
        rig.Raise("all.gg_win");
        rig.Wait(5);
        Same("gg", rig.Last.Text, "gg ignores the round limit");
    }

    private static void Stale()
    {
        var rig = new Rig(Line("info.death", "one|two|three|four") + "," + Line("praise.multi", "ns"));
        rig.Engine.Contact();
        rig.Raise("praise.multi", about: 1, who: Who.Alive);
        for (int i = 0; i < 40; i++) { rig.Engine.Contact(); rig.Wait(0.5f); }
        rig.Wait(15);
        Same(0, rig.Count, "praise that came too late is dropped");
        bool still = true;
        rig.Raise("info.death", speaker: 0);
        rig.Raise("info.death", speaker: 1, still: _ => still);
        still = false;
        rig.Wait(4);
        Same(1, rig.Count, "info that is no longer true is dropped");
    }

    // Without sight there is no place, and only lines that fit may be used.
    private static void Unseen()
    {
        foreach (bool unseen in new[] { false, true })
        {
            var rig = new Rig(Line("info.death", "{place} one") + "," + Line("info.death", "never saw him", "\"when\":[\"unseen\"]"));
            rig.Engine.Raise(new DialogueRequest("info.death", false) { SpeakerId = 0, Unseen = unseen }.With(Token.Place, unseen ? null : "A long"));
            Same(unseen ? "never saw him" : "A long one", string.Join("|", rig.Texts), $"unseen={unseen}");
        }
        // The wiring never puts the own position in place of the enemy's.
        string code = Setup.Resource("wiring.cs");
        Check(!Regex.IsMatch(code, @"PlaceNameOf\([^;]*\? *\w+ *: *\w+\)"), "no fallback to another player's place");
    }

    private static void RoundFacts()
    {
        Check(RoundRules.LooksLikeEco(3, 3), "three pistol kills");
        Check(!RoundRules.LooksLikeEco(2, 2), "two are too few");
        Check(!RoundRules.LooksLikeEco(5, 4), "one smg, shotgun or awp kill is no eco");
        Check(RoundRules.Baited(damaged: false, untraded: 1, clutcher: false), "no damage, a mate died next to him");
        Check(!RoundRules.Baited(damaged: false, untraded: 0, clutcher: false), "far away or out of time");
        Check(!RoundRules.Baited(damaged: false, untraded: 2, clutcher: true), "the clutcher is not blamed");
        Check(!RoundRules.Baited(damaged: true, untraded: 2, clutcher: false), "he did fight");
    }

    private static void QueueLimit()
    {
        var rig = new Rig(string.Join(",", new[] { "info.death", "mid.rotate", "tilt.whiff", "social.sorry" }.Select(s => Line(s, s))));
        void Add(string situation, int n, bool ct = false)
        {
            for (int i = 0; i < n; i++) rig.Engine.Raise(new DialogueRequest(situation, ct) { SpeakerId = ct ? 5 : 0, AboutId = ct ? 6 : 1, Delay = 50f });
        }
        Add("social.sorry", 100);
        Same(32, rig.Engine.Waiting, "banter is capped");
        Add("tilt.whiff", 3, ct: true);
        Same(35, rig.Engine.Waiting, "per side");
        Add("info.death", 32);
        Same(35, rig.Engine.Waiting, "info pushes banter out");
        Add("mid.rotate", 5);
        Add("social.sorry", 5);
        Same(35, rig.Engine.Waiting, "nothing pushes info out");
        Add("info.death", 2);
        Same(37, rig.Engine.Waiting, "info itself is never dropped");
        rig.NewRound();
        Same(0, rig.Engine.Waiting, "empty after the round");
    }

    private static void EnemyAnswers()
    {
        var rig = new Rig("", """
            {"id":"greet","situation":"all.greet","turns":[{"speaker":"a","text":["glhf"]},{"speaker":"e","text":["u2 {e}"]}]}
            """, live: false);
        rig.Raise("all.greet");
        rig.Wait(8);
        Same(2, rig.Count, "somebody from the other team answers");
        Check(rig.Count == 2 && rig.Host.Said[1].Line.Speaker.IsCt, "it is an enemy");
    }

    private static void Levels()
    {
        var rig = new Rig(Line("info.death", "info") + "," + Line("praise.multi", "ns"));
        rig.Engine.ChatLevel = 0;
        rig.Raise("praise.multi", about: 1);
        rig.Raise("info.death", speaker: 0);
        rig.Wait(4);
        Same("info", string.Join("|", rig.Texts), "level 0 keeps calls for the voice cue and drops banter");
        Same("Contact", rig.Last.Voice, "voice cue from the schema");
    }

    // ---- social state ----

    private static void Moods()
    {
        var s = new SocialState();
        s.Configure(1, DialogueTier.Low, Persona.Ego, composed: false);
        s.Configure(2, DialogueTier.Pro, Persona.Team, composed: false);
        s.Configure(3, DialogueTier.Low, Persona.Igl, composed: false);
        for (int i = 0; i < 12; i++) foreach (int id in new[] { 1, 2, 3 }) { s.Death(id, embarrassing: true); s.RoundEnded(id, won: false, roundKills: 0); s.Decay(); }
        Same(Mood.Tilted, s.MoodOf(1), "a losing ego player tilts");
        Same(Mood.Calm, s.MoodOf(2), "a pro stays calm");
        Same(Mood.Annoyed, s.MoodOf(3), "an igl gets annoyed but never tilts");
        Same(new MoodModifiers(8, -8, -8), s.ModifiersOf(1), "bounded modifiers");
        Same(default, s.ModifiersOf(2), "no modifiers for pro");
        foreach (int id in new[] { 1, 2, 3 })
        {
            var m = s.ModifiersOf(id);
            Check(Math.Abs(m.Aggression) <= 8 && Math.Abs(m.Teamwork) <= 8 && Math.Abs(m.EcoDiscipline) <= 8, "never more than 8");
        }
        bool recovered = s.MultiKill(1, 2) | s.MultiKill(1, 3) | s.MultiKill(1, 4);
        Check(recovered && s.MoodOf(1) is Mood.Calm or Mood.Hyped, "a big round fixes the mood");
        s.ClutchWon(1);
        Same(Mood.Hyped, s.MoodOf(1), "clutch hype");
        for (int i = 0; i < 6; i++) s.Decay();
        Same(Mood.Calm, s.MoodOf(1), "moods fade");
        s.Forget(1);
        Same(Mood.Calm, s.MoodOf(1), "replaced player starts calm");
        Same(default, s.ModifiersOf(1), "and without modifiers");
    }

    private static void Relations()
    {
        var s = new SocialState();
        for (int i = 0; i < 3; i++) s.Configure(i, DialogueTier.Mid, Persona.Team, false);
        s.TeamKilled(0, 1);
        Check(s.HasGrudge(0, 1) && !s.HasGrudge(1, 0), "a grudge has a direction");
        Check(!s.CanMakeUp(0, 1), "too early to make up");
        for (int i = 0; i < 6; i++) s.Decay();
        Check(!s.HasGrudge(0, 1) && s.CanMakeUp(0, 1), "it cools down");
        s.Spoken("makeup", 0, 1);
        Check(!s.CanMakeUp(0, 1), "only once");
        s.Gifted(0, 2); s.Traded(0, 2);
        Check(s.AreBuddies(0, 2) && s.AreBuddies(2, 0), "drops and trades make friends");
        s.Kill(0, 7); s.Kill(0, 7);
        Check(!s.AreRivals(0, 7), "two kills are no rivalry");
        s.Kill(0, 7);
        Check(s.AreRivals(0, 7) && s.AreRivals(7, 0), "three are");
        Same(3, s.KillsOn(0, 7), "kill count");
        s.Forget(7);
        Check(!s.AreRivals(0, 7), "gone with the player");
    }

    // ---- integration surface ----

    private static void Raw()
    {
        var rig = new Rig(Line("info.death", "info"));
        Check(rig.Engine.SayRaw(0, "ok, {site}", new Dictionary<string, string> { ["site"] = "A" }, DialogueClass.Info, false, false, "Go"), "raw text");
        Same("ok, A", rig.Last.Text, "expanded");
        Same("ok, {site}", rig.Last.Template, "with template");
        Check(!rig.Engine.SayRaw(1, "again", null, DialogueClass.Info, false, false, ""), "same gap as other lines");
        rig.Wait(3);
        rig.Engine.EnterClutch(false, 3);
        Check(!rig.Engine.SayRaw(1, "silence", null, DialogueClass.Info, false, false, ""), "same silence");
        Check(!rig.Engine.SayRaw(1, "silence", null, DialogueClass.Info, false, true, ""), "only for the clutcher");
        Check(rig.Engine.SayRaw(3, "me", null, DialogueClass.Info, false, true, ""), "clutcher");
        rig.Host[2].IsBot = false;
        Check(!rig.Engine.SayRaw(2, "human", null, DialogueClass.Info, false, true, "", force: true), "never for a human");
    }

    private static void SideSwap()
    {
        var rig = new Rig(Line("mid.man_advantage", "one|two|three|four"));
        rig.Raise("mid.man_advantage");
        rig.Wait(3);
        rig.Engine.SwapSides();
        foreach (var p in rig.Host.Players) p.IsCt = !p.IsCt;
        rig.NewRound();
        rig.Raise("mid.man_advantage", isCt: true);
        rig.Wait(3);
        Same(1, rig.Count, "the cooldown moved with the team");
        rig.Raise("mid.man_advantage", isCt: false);
        rig.Wait(3);
        Same(2, rig.Count, "the other team is free");
    }

    private static void Broken()
    {
        var warnings = new List<string>();
        var library = new DialogueLibrary(Setup.Schema());
        library.LoadFolder(Setup.Fixture("broken"), warnings.Add);
        Same(1, library.EntryCount, "the good entry survives");
        Same("still works", library.For("round.won")[0].Turns[0].Texts[0].Raw, "and is usable");
        Same(13, warnings.Count, "one warning per broken file or entry:\n    " + string.Join("\n    ", warnings) + "\n   ");
        warnings.Clear();
        library.LoadFolder(Setup.Fixture("does_not_exist"), warnings.Add);
        Same(1, warnings.Count, "missing folder");

        library = new DialogueLibrary(Setup.Schema());
        library.LoadFolder(Setup.Fixture("packs"), warnings.Add);
        Same(1, warnings.Count, "fixture pack has no warnings");
        Check(library.TextCount > 700, "fixture pack loaded");
    }

    private static void IdleTick()
    {
        var rig = new Rig(Line("praise.multi", "ns"));
        rig.Engine.Tick();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) rig.Engine.Tick();
        Same(0L, GC.GetAllocatedBytesForCurrentThread() - before, "empty queue");
        for (int i = 0; i < 3; i++) rig.Engine.Contact();
        rig.Raise("praise.multi", about: 1, who: Who.Alive);
        rig.Engine.Tick();
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) rig.Engine.Tick();
        long waiting = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(waiting < 1000, $"a waiting line costs nothing ({waiting} bytes in 1000 ticks)");
    }

    // Random events, deaths, disconnects and round changes: no exception, no rule broken.
    private static void Fuzz()
    {
        var names = Setup.Schema().Situations.Keys.ToArray();
        for (int seed = 0; seed < 40; seed++)
        {
            var rng = new Random(seed);
            var rig = new Rig("");
            rig.Library.LoadFolder(Setup.Fixture("packs"), rig.Warnings.Add);
            rig.Engine.ChatLevel = seed % 3;
            rig.Host[4].IsBot = false;
            for (int step = 0; step < 1500; step++)
            {
                var p = rig.Host.Players[rng.Next(10)];
                switch (rng.Next(60))
                {
                    case 0: rig.NewRound(rng.Next(3) > 0); foreach (var x in rig.Host.Players) x.Alive = true; break;
                    case 1: rig.Engine.EndRound(); break;
                    case 2: rig.Engine.EnterClutch(p.IsCt, p.Id); break;
                    case 3: p.UserId++; rig.Engine.Forget(p.Id); break;
                    case 4: p.Present = !p.Present; break;
                    case 5: rig.Engine.SwapSides(); break;
                    case < 16: p.Alive = false; break;
                    default:
                        rig.Raise(names[rng.Next(names.Length)], p.IsCt, rng.Next(2) == 0 ? p.Id : -1, rng.Next(-1, 10), rng.Next(-1, 10), (Who)rng.Next(3));
                        break;
                }
                rig.Wait(0.5f);
            }
            foreach (var (_, _, line) in rig.Host.Said)
            {
                Check(line.Speaker.IsBot && line.Speaker.Id != 4, "a human spoke");
                Check(line.Text.Length <= 64 && !line.Text.Contains('{'), $"text '{line.Text}'");
            }
            Check(rig.Count > 20, $"seed {seed} said {rig.Count} lines");
        }
    }

    private static void RealPacks(string folder)
    {
        var warnings = new List<string>();
        var library = new DialogueLibrary(Setup.Schema());
        library.LoadFolder(folder, warnings.Add);
        Same(0, warnings.Count, "warnings: " + string.Join("; ", warnings.Take(5)));
        foreach (var spec in Setup.Schema().Situations.Values) Check(library.For(spec.Name).Count > 0, $"no lines for {spec.Name}");
        Console.WriteLine($"{(warnings.Count == 0 ? "ok  " : "FAIL")} real packs: {library.TextCount} texts in {library.EntryCount} entries");
    }
}
