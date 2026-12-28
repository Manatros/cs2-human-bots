namespace HumanBots.Tests;

// Anger by rank: budgets of its own, no line and no act without a cause, nothing at pro.
internal static partial class EngineTests
{
    private static readonly InfoLevel[] AllLevels = Enum.GetValues<InfoLevel>();

    private static TemperBot Angry(int id, InfoLevel level, Mood mood = Mood.Tilted, Persona tags = Persona.Ego | Persona.Hero, TemperCause cause = TemperCause.NoTrade, bool isCt = false) =>
        new(id, isCt, level, mood, tags, cause);

    private static void TemperByRank()
    {
        foreach (var (low, high) in AllLevels.Zip(AllLevels.Skip(1)))
        {
            var (a, b) = (TemperRules.ProfileOf(low), TemperRules.ProfileOf(high));
            Check(a.Gain > b.Gain && a.Decay < b.Decay, $"{low} gets angry faster and stays angry longer than {high}");
            Check(a.Voice > b.Voice && a.Act > b.Act, $"{low} says it and acts on it more often than {high}");
            Check(a.Topics >= b.Topics && a.Lines >= b.Lines && a.TeamActs >= b.TeamActs && a.Rest <= b.Rest, $"limits of {low} and {high}");
            Check(TemperRules.Reply(low) >= TemperRules.Reply(high), $"answers of {low} and {high}");
            foreach (var act in Enum.GetValues<TemperAct>())
                foreach (var tags in new[] { Persona.Ego | Persona.Hero, Persona.Ego | Persona.Forcer, Persona.Team | Persona.Support })
                    Check(TemperRules.ActChance(low, Mood.Tilted, act, tags) >= TemperRules.ActChance(high, Mood.Tilted, act, tags), $"{act} at {low} and {high}");
        }
        foreach (var level in AllLevels)
        {
            for (int streak = -5; streak < 5; streak++)
                Check(TemperRules.VoiceChance(level, Mood.Annoyed, streak) >= TemperRules.VoiceChance(level, Mood.Annoyed, streak + 1), "winning calms down");
            Check(TemperRules.ActChance(level, Mood.Calm, TemperAct.SoloPush, Persona.Ego) == 0 && TemperRules.ActChance(level, Mood.Hyped, TemperAct.SoloPush, Persona.Ego) == 0, "calm players play normally");
            Check(TemperRules.ActChance(level, Mood.Tilted, TemperAct.SoloPush, Persona.Ego | Persona.Igl) == 0, "the caller keeps the team together");
        }
        Check(TemperRules.ProfileOf(InfoLevel.Silent).TeamActs <= 2, "never more than two per team and round");
        Same("solo_push", TemperRules.NameOf(TemperAct.SoloPush), "log name");
        Same("died_alone", TemperRules.NameOf(TemperCause.DiedAlone), "log name");

        // The same bad evening makes a beginner tilt, a good player hardly and a pro not at all.
        float last = float.MaxValue;
        foreach (var level in AllLevels)
        {
            var s = new SocialState();
            for (int round = 0; round < 3; round++)
            {
                s.Configure(1, level == InfoLevel.Pro ? DialogueTier.Pro : DialogueTier.Mid, Persona.Team, false, TemperRules.ProfileOf(level));
                s.Decay();
                s.Death(1, embarrassing: false);
                s.LetDown(1, 2);
                s.RoundEnded(1, won: false, roundKills: 0);
            }
            Check(s.AngerOf(1) < last, $"{level} is less angry than the rank below ({s.AngerOf(1):0} and {last:0})");
            last = s.AngerOf(1);
            if (level == InfoLevel.Silent) Check(s.MoodOf(1) is Mood.Tilted or Mood.Annoyed, "beginner");
            if (level == InfoLevel.Pro) Same(0f, s.AngerOf(1), "pro");
        }
    }

    private static readonly string[] Blames = ["strat.no_trade", "strat.bait", "strat.solo_push", "strat.ignored_plan", "strat.eco_broken", "strat.save_flame", "strat.lurk_late",
        "strat.told_you", "strat.clutch_blame", "strat.no_plant", "drama.team_damage", "drama.team_flash", "drama.team_kill", "tilt.died_alone", "tilt.loss_streak", "tilt.whiff",
        "tilt.bad_stats", "tilt.give_up", "tilt.fed_up", "tilt.own_way", "tilt.own_buy", "tilt.no_drop"];

    private static void TemperCauses()
    {
        var schema = Setup.Schema();
        Same(string.Join(" ", Blames.Append("strat.defend_self").Order()), string.Join(" ", schema.Situations.Values.Where(s => s.Temper).Select(s => s.Name).Order()), "all angry situations are covered");
        foreach (string name in Blames)
        {
            var spec = schema.Situations[name];
            Check(!spec.Allows(DialogueTier.Pro) && spec.Chance[3] == 0 || name == "drama.team_kill", $"{name} is nothing for a pro");
            bool aboutMate = !name.StartsWith("tilt.") && name != "strat.no_plant";
            foreach (bool happened in new[] { false, true })
            {
                int said = 0;
                for (int seed = 0; seed < 40; seed++)
                {
                    var rig = new Rig(Line(name, "angry"), seed: seed, live: false, tier: DialogueTier.Low, rank: InfoLevel.Silent);
                    rig.Host.View = rig.Host.View with { StreakT = -3 };
                    // Somebody else did something, and the speaker suffered from it. Only the right pair counts.
                    rig.Engine.Social.Causes.Note(happened ? TemperRules.CausesOf(name) : TemperRules.Any, happened ? 0 : 3, happened ? 1 : 2);
                    if (!spec.Allows(RoundPhase.Freeze)) rig.Engine.EndRound();
                    rig.Raise(name, speaker: 0, about: aboutMate || name == "tilt.no_drop" ? 1 : -1);
                    rig.Wait(5);
                    said += rig.Count;
                }
                if (happened) Check(said > 5, $"{name} is said after it happened ({said} of 40)");
                else Same(0, said, $"{name} without a cause");
            }
        }

        var log = new TemperLog();
        log.Note(TemperCause.NoTrade, 1, 2);
        log.NextRound();
        Check(log.Did(2, TemperCause.NoTrade) && log.Suffered(1, TemperCause.NoTrade), "the last round is still a topic");
        Check(!log.Did(1, TemperCause.NoTrade) && !log.Did(2, TemperCause.TeamHit), "right person, right cause");
        log.NextRound();
        Check(!log.Did(2, TemperCause.NoTrade), "old stories are over");
        Same(TemperCause.NoTrade, log.Latest(1), "but it still hurts");
        log.Note(TemperCause.LossStreak, 1);
        Same(TemperCause.NoTrade, log.Latest(1), "a teammate hurts more than the score");
        log.NextRound();
        Same(TemperCause.LossStreak, log.Latest(1), "until it is forgotten");
        log.Forget(1);
        Same(TemperCause.None, log.Latest(1), "gone with the player");
        log.Note(TemperCause.TeamHit, 4, 4);
        Same(TemperCause.None, log.Latest(4), "nobody is angry at himself");
    }

    private static void TemperBudget()
    {
        string lines = string.Join(",", Many("strat.no_trade", 40), Many("tilt.fed_up", 40), Many("tilt.whiff", 40), Many("info.death", 60), Many("praise.multi", 40));
        foreach (var level in new[] { InfoLevel.Silent, InfoLevel.Sparse, InfoLevel.Basic })
        {
            (int Info, int Joke, int Temper) Play(bool angry, int seed)
            {
                var rig = new Rig(lines, seed: seed, rank: level);
                rig.Host.View = rig.Host.View with { StreakT = -3 };
                int most = 0;
                for (int round = 0; round < 40; round++)
                {
                    int before = rig.Host.Said.Count(s => Simulator.IsTemper(s.Line));
                    for (int i = 0; i < 10; i++)
                    {
                        if (angry)
                        {
                            rig.Engine.Social.Causes.Note(TemperCause.NoTrade | TemperCause.Whiff, i % 5, (i + 1) % 5);
                            rig.Raise("strat.no_trade", speaker: i % 5, about: (i + 1) % 5);
                            rig.Raise("tilt.whiff", speaker: i % 5);
                        }
                        rig.Wait(4);
                        rig.Engine.Raise(new DialogueRequest("info.death", false) { SpeakerId = i % 5, ContactId = 5 + i / 2 });
                        rig.Raise("praise.multi", about: i % 5);
                        rig.Wait(4);
                    }
                    most = Math.Max(most, rig.Host.Said.Count(s => Simulator.IsTemper(s.Line)) - before);
                    rig.NewRound();
                }
                Check(most <= TemperRules.ProfileOf(level).Lines, $"{level}: {most} angry lines in one round");
                return (rig.Host.Said.Count(s => s.Line.Class == DialogueClass.Info), rig.Host.Said.Count(s => s.Line.Situation == "praise.multi"), rig.Host.Said.Count(s => Simulator.IsTemper(s.Line)));
            }
            var quiet = Enumerable.Range(1, 40).Select(seed => Play(false, seed)).ToList();
            var loud = Enumerable.Range(1, 40).Select(seed => Play(true, seed)).ToList();
            double info = quiet.Average(x => x.Info), withAnger = loud.Average(x => x.Info), jokes = quiet.Average(x => x.Joke), withJokes = loud.Average(x => x.Joke);
            Check(loud.All(x => x.Temper > 5), $"{level} is angry ({loud.Average(x => x.Temper):0})");
            Check(quiet.All(x => x.Temper == 0), $"{level} without a reason is not");
            Check(Math.Abs(info - withAnger) <= Math.Max(2, info * 0.12), $"{level}: calls stay the same ({info:0.0} and {withAnger:0.0})");
            Check(withJokes >= jokes * 0.75, $"{level}: jokes stay as well ({jokes:0.0} and {withJokes:0.0})");
        }

        var off = new Rig(lines, rank: InfoLevel.Silent);
        off.Engine.TemperScale = 0;
        for (int i = 0; i < 50; i++)
        {
            off.Engine.Social.Causes.Note(TemperCause.NoTrade, 0, 1);
            Check(!off.Raise("strat.no_trade", speaker: 0, about: 1), "humanbots_temper 0");
            off.NewRound();
        }
    }

    private static void TemperActs()
    {
        var acts = Enum.GetValues<TemperAct>();
        foreach (var level in AllLevels)
        {
            var p = TemperRules.ProfileOf(level);
            var director = new TemperDirector(new Random(7));
            var last = new Dictionary<int, int>();
            int total = 0;
            for (int round = 1; round <= 4000; round++)
            {
                director.BeginRound();
                int team = 0;
                for (int id = 0; id < 5; id++)
                {
                    if (director.Pick(Angry(id, level), acts) is not { } act) continue;
                    team++;
                    Check(director.Is(id, act), "remembered");
                    if (last.TryGetValue(id, out int before)) Check(round - before > p.Rest, $"{level}: bot {id} rests {p.Rest} rounds, not {round - before}");
                    last[id] = round;
                }
                Check(team <= p.TeamActs, $"{level}: {team} in one round");
                total += team;
            }
            if (level == InfoLevel.Pro) Same(0, total, "a pro never does that");
            else Check(total > 0, $"{level} acts now and then");
        }

        var d = new TemperDirector(new Random(1)) { Scale = 2 };
        int Tries(Func<TemperBot> bot, int rounds = 300)
        {
            int n = 0;
            for (int i = 0; i < rounds; i++) { d.BeginRound(); if (d.Try(bot(), TemperAct.SoloPush)) n++; }
            return n;
        }
        Same(0, Tries(() => Angry(0, InfoLevel.Silent, cause: TemperCause.None)), "no act without a cause");
        Same(0, Tries(() => Angry(0, InfoLevel.Silent, Mood.Calm)) + Tries(() => Angry(0, InfoLevel.Silent, Mood.Hyped)), "no act in a good mood");
        Check(Tries(() => Angry(0, InfoLevel.Silent)) > 30, "but with both");
        d.Scale = 0;
        Same(0, Tries(() => Angry(0, InfoLevel.Silent)), "switched off");

        // The game asks several times per round: still one roll.
        d.Scale = 1;
        int yes = 0;
        for (int i = 0; i < 2000; i++)
        {
            d.Reset();
            d.BeginRound();
            for (int k = 0; k < 20; k++) if (d.Try(Angry(0, InfoLevel.Basic, tags: Persona.Team), TemperAct.KnifeOut)) yes++;
        }
        double want = TemperRules.ActChance(InfoLevel.Basic, Mood.Tilted, TemperAct.KnifeOut, Persona.Team);
        Check(Math.Abs(yes / 2000.0 - want) < 0.03, $"one roll per round ({yes / 2000.0:0.00}, wanted {want:0.00})");
        d.Stop(0);
        Check(d.ActOf(0) == null, "a human order or a better mood ends it");
    }

    // Real SocialState recording paths, full-comms cause enforcement, disconnect/reset hygiene, and EarlySave bounds.
    private static void TemperInvariants()
    {
        // 1. humanbots_comms full (RankComms=false, RankTemper=true) still enforces causes and respects humanbots_temper 0.
        var fullRig = new Rig(string.Join(",", Line("strat.no_trade", "{b} trade"), Line("tilt.fed_up", "done"), Line("strat.clutch_blame", "{b} throw")), seed: 3, live: false, tier: DialogueTier.Low, rank: InfoLevel.Silent);
        fullRig.Engine.RankComms = false;
        fullRig.Engine.RankTemper = true;
        fullRig.Host.View = fullRig.Host.View with { StreakT = -3 };
        Same(false, fullRig.Raise("strat.no_trade", speaker: 0, about: 1), "full comms still blocks anger without cause");
        Same(false, fullRig.Raise("tilt.fed_up", speaker: 0), "full comms still blocks fed_up without cause");
        fullRig.Engine.Social.LetDown(0, 1);
        fullRig.Engine.TemperScale = 0;
        Same(false, fullRig.Raise("strat.no_trade", speaker: 0, about: 1), "full comms respects humanbots_temper 0");
        fullRig.Engine.TemperScale = 1.0;
        int fullSaid = 0;
        for (int seed = 0; seed < 30; seed++)
        {
            var r = new Rig(Line("strat.no_trade", "{b} trade"), seed: seed, live: false, tier: DialogueTier.Low, rank: InfoLevel.Silent);
            r.Engine.RankComms = false;
            r.Engine.RankTemper = true;
            r.Host.View = r.Host.View with { StreakT = -3 };
            r.Engine.Social.LetDown(0, 1);
            r.Raise("strat.no_trade", speaker: 0, about: 1);
            r.Wait(4);
            fullSaid += r.Count;
        }
        Check(fullSaid > 5, $"full comms allows anger when a real cause was recorded ({fullSaid}/30)");

        // 2. Every real SocialState recorder unlocks its matching situation(s).
        (string Sit, int Speaker, int About, Action<SocialState> Record)[] recorders =
        [
            ("strat.no_trade", 0, 1, s => s.LetDown(0, 1)),
            ("strat.bait", 0, 1, s => s.TeamLetDown(TemperCause.Baited, 1, [0, 2], 3f)),
            ("strat.solo_push", 0, 1, s => s.TeamLetDown(TemperCause.PushedAlone, 1, [0, 2], 0f)),
            ("strat.ignored_plan", 0, 1, s => s.CallIgnored(0, 1)),
            ("strat.eco_broken", 0, 1, s => s.TeamLetDown(TemperCause.EcoBroken, 1, [0, 2], 0f)),
            ("strat.save_flame", 0, 1, s => s.TeamLetDown(TemperCause.MateSaved, 1, [0, 2], 2f)),
            ("strat.lurk_late", 0, 1, s => s.TeamLetDown(TemperCause.LateLurk, 1, [0, 2], 2f)),
            ("strat.told_you", 0, 1, s => s.TeamLetDown(TemperCause.BadCall, 1, [0], 3f)),
            ("strat.clutch_blame", 0, 1, s => s.TeamLetDown(TemperCause.LostClutch, 1, [0, 2], 3f)),
            ("strat.no_plant", 0, -1, s => s.TeamLetDown(TemperCause.NoPlant, -1, [0, 2], 3f)),
            ("drama.team_damage", 0, 1, s => s.TeamDamaged(0, 1)),
            ("drama.team_flash", 0, 1, s => s.TeamFlashed(0, 1)),
            ("drama.team_kill", 0, 1, s => s.TeamKilled(0, 1)),
            ("tilt.died_alone", 0, -1, s => s.DiedAlone(0)),
            ("tilt.whiff", 0, -1, s => s.Whiff(0)),
            ("tilt.loss_streak", 0, -1, s => { s.RoundEnded(0, false, 0); s.RoundEnded(0, false, 0); }),
            ("tilt.bad_stats", 0, -1, s => { s.Death(0, false); s.Death(0, false); s.Death(0, false); })
        ];
        foreach (var (sit, sp, ab, record) in recorders)
        {
            var spec = Setup.Schema().Situations[sit];
            int hits = 0;
            for (int seed = 0; seed < 30; seed++)
            {
                var r = new Rig(Line(sit, "real cause"), seed: seed, live: false, tier: DialogueTier.Low, rank: InfoLevel.Silent);
                r.Host.View = r.Host.View with { StreakT = -3 };
                r.Engine.Social.Configure(0, DialogueTier.Low, Persona.Team, false, TemperRules.ProfileOf(InfoLevel.Silent));
                record(r.Engine.Social);
                if (!spec.Allows(RoundPhase.Freeze)) r.Engine.EndRound();
                r.Raise(sit, speaker: sp, about: ab);
                r.Wait(5);
                hits += r.Count;
            }
            Check(hits > 0, $"real recorder unlocks {sit} ({hits}/30)");
        }

        // 3. Disconnect (Forget) and match reset clear anger, causes, and director state completely.
        var dir = new TemperDirector(new Random(2));
        dir.BeginRound();
        var social = new SocialState();
        social.Configure(0, DialogueTier.Low, Persona.Ego, false, TemperRules.ProfileOf(InfoLevel.Silent));
        social.TeamKilled(0, 1);
        Check(social.AngerOf(0) > 0 && social.Causes.Latest(0) == TemperCause.TeamKill, "cause recorded before disconnect");
        bool started = false;
        for (int i = 0; i < 40 && !started; i++) { dir.BeginRound(); started = dir.Try(Angry(0, InfoLevel.Silent), TemperAct.EarlySave); }
        Check(started && dir.Is(0, TemperAct.EarlySave), "EarlySave starts when tilted with cause");
        social.Forget(0);
        dir.Forget(0);
        Same(0f, social.AngerOf(0), "disconnect clears anger");
        Same(TemperCause.None, social.Causes.Latest(0), "disconnect clears causes");
        Check(dir.ActOf(0) == null && dir.Allowed(Angry(0, InfoLevel.Silent)), "disconnect clears active act and rest cooldown");
        dir.Reset();
        Check(dir.Acting.Count == 0, "reset clears all acts");

        // 4. Pro never gets EarlySave even with Scale=2.
        dir.Scale = 2.0;
        for (int i = 0; i < 100; i++)
        {
            dir.BeginRound();
            Check(!dir.Try(Angry(0, InfoLevel.Pro), TemperAct.EarlySave), "pro never early-saves");
        }
    }

    // Whole matches: how much anger is said and done, split by won and lost rounds.
    private static void TemperDensity(string packs)
    {
        const int matches = 24;
        int before = _failed;
        Console.WriteLine($"anger per team and round, {matches} simulated matches per rank:");
        Console.WriteLine("  rank      lost round  won round  3+ losses  2+ wins   acts lost  acts won  3+ losses  2+ wins");
        double lastLines = double.MaxValue, lastActs = double.MaxValue;
        foreach (var level in AllLevels)
        {
            var r = Simulator.Measure(packs, level.ToString(), matches);
            int lost = 0, won = 0, streak = 0, linesLost = 0, linesWon = 0, linesStreak = 0, actsLost = 0, actsWon = 0, actsStreak = 0, wins = 0, linesWins = 0, actsWins = 0;
            foreach (var m in r.Matches)
            {
                var losses = m.Lost.ToHashSet();
                var lines = m.Host.Said.Where(s => Simulator.IsTemper(s.Line)).ToLookup(s => (s.Round, s.Line.Speaker.IsCt));
                var acts = m.Acts.ToLookup(a => (a.Round, a.IsCt));
                foreach (int round in m.Lost.Select(x => x.Round).Distinct())
                    foreach (bool ct in new[] { false, true })
                    {
                        int n = lines[(round, ct)].Count(), a = acts[(round, ct)].Count();
                        if (!losses.Contains((round, ct))) 
                        {
                            won++; linesWon += n; actsWon += a;
                            if (round > 2 && !losses.Contains((round - 1, ct)) && !losses.Contains((round - 2, ct))) { wins++; linesWins += n; actsWins += a; }
                            continue;
                        }
                        lost++; linesLost += n; actsLost += a;
                        if (losses.Contains((round - 1, ct)) && losses.Contains((round - 2, ct))) { streak++; linesStreak += n; actsStreak += a; }
                    }
                foreach (var a in m.Acts)
                {
                    Check(a.Cause != TemperCause.None && a.Mood is Mood.Annoyed or Mood.Tilted, $"{level}: {a.Act} without a reason");
                    Check(level != InfoLevel.Pro, "pro acts");
                }
                foreach (var g in m.Acts.GroupBy(a => (a.Round, a.IsCt))) Check(g.Count() <= TemperRules.ProfileOf(level).TeamActs, $"{level}: {g.Count()} acts in one round");
            }
            double inLost = linesLost / (double)lost, inWon = linesWon / (double)won, inStreak = linesStreak / (double)Math.Max(1, streak);
            double didLost = actsLost / (double)lost, didWon = actsWon / (double)won, did = (actsLost + actsWon) / (double)(lost + won), inWins = linesWins / (double)Math.Max(1, wins);
            Console.WriteLine(FormattableString.Invariant($"  {level,-8}       {inLost,5:0.00}      {inWon,5:0.00}      {inStreak,5:0.00}    {inWins,5:0.00}       {didLost,5:0.00}     {didWon,5:0.00}      {actsStreak / (double)Math.Max(1, streak),5:0.00}    {actsWins / (double)Math.Max(1, wins),5:0.00}"));
            if (level <= InfoLevel.Sparse)
            {
                Check(inLost is >= 0.4 and <= 0.9, $"{level}: {inLost:0.00} angry lines in a lost round, goal 0.4 to 0.9");
                Check(inWon < inLost * 0.75 && inWins < inLost * 0.5, $"{level}: clearly less when winning ({inWon:0.00} and {inWins:0.00}, lost {inLost:0.00})");
            }
            if (level == InfoLevel.Pro) Same(0, linesLost + linesWon + actsLost + actsWon, "a pro shows nothing");
            Check(r.Temper <= lastLines && did <= lastActs, $"{level} is not angrier than the rank below");
            (lastLines, lastActs) = (r.Temper, did);
        }
        var off = Simulator.Measure(packs, "silent", 6, temper: 0);
        Check(off.Temper == 0 && off.Matches.All(m => m.Acts.Count == 0), $"humanbots_temper 0 ({off.Temper:0.00})");
        Console.WriteLine($"{(_failed == before ? "ok  " : "FAIL")} anger per rank");
    }
}
