namespace HumanBots.Tests;

// Plays a rough 5v5 match and raises the same situations as HumanBots.Comms.cs, with the same tokens and checks.
// It is no combat simulation: it only has to produce believable rounds, so the chat can be read and counted.
internal sealed partial class Simulator
{
    public const string Usage = "simulate --packs <dir> [--rounds 24] [--rank silent|sparse|basic|good|strong|pro|mixed] [--full] [--scale 1.0] [--seed 1] [--level 1] [--quiet] [--human]";

    private static readonly string[] Names = ["Rusty", "Moss", "Kettle", "Byte", "Nox", "Flint", "Pixel", "Otter", "Juno", "Crumb"];
    private static readonly string[] RawPlaces = ["LongA", "ARamp", "BombsiteA", "BombsiteB", "BackofB", "LongDoors", "OutsideLong", "UnderA", "Middle", "TopofMid", "Catwalk", "CTSpawn"];
    private static readonly string[] TPlans = ["default", "fast_exec", "slow_contact", "split_mid", "aggro_rush", "fake_hit", "lurk_split", "late_exec"];
    private static readonly string[] CtPlans = ["standard_hold", "passive_retake", "aggro_info", "heavy_anchor", "gamble_stack", "anti_eco_long", "double_aggro"];
    private static readonly (Persona Tags, double Chat)[] Cast =
    [
        (Persona.Team | Persona.Igl | Persona.Rifler, 1.5), (Persona.Team | Persona.Entry | Persona.Aggressive, 1.1), (Persona.Team | Persona.Awper, 0.8),
        (Persona.Team | Persona.Support | Persona.Defensive, 1.0), (Persona.Ego | Persona.Hero | Persona.Lurker, 1.0),
        (Persona.Team | Persona.Rifler, 0.9), (Persona.Ego | Persona.Baiter | Persona.Rifler, 0.9), (Persona.Team | Persona.Support, 1.2),
        (Persona.Team | Persona.Awper | Persona.Defensive, 0.7), (Persona.Team | Persona.Entry | Persona.Forcer, 1.2)
    ];

    private readonly FakeHost _host = new();
    private readonly Random _rng;
    private readonly DialogueEngine _engine;
    private readonly bool _quiet;
    private readonly string _rank;
    private static readonly int[] Elos = [3000, 8000, 13500, 19000, 26000, 33000]; // one rank per InfoLevel
    private readonly int _rounds;
    private int _round, _printed;
    private readonly int[] _score = new int[2], _streak = new int[2], _worst = new int[2];
    private readonly double[] _money = [800, 800];

    private Simulator(string packs, int rounds, string rank, int seed, int level, bool quiet, bool human, bool full, double scale, double temper = 1.0)
    {
        _rng = new Random(seed);
        _rounds = rounds;
        _quiet = quiet;
        _rank = rank;
        var cast = Cast.OrderBy(_ => _rng.Next()).ToArray();
        for (int i = 0; i < 10; i++)
        {
            int elo = Elos[rank == "mixed" ? _rng.Next(Elos.Length) : (int)Enum.Parse<InfoLevel>(rank, ignoreCase: true)];
            _host.Players.Add(new FakePlayer
            {
                Id = i, UserId = 100 + i, Name = Names[i], IsCt = i >= 5, Tags = cast[i].Tags, Chattiness = cast[i].Chat,
                Level = CommsRules.LevelOf(elo), Elo = elo,
                Tier = elo switch { < 9000 => DialogueTier.Low, < 18000 => DialogueTier.Mid, < 29000 => DialogueTier.High, _ => DialogueTier.Pro }
            });
        }
        if (human) _host.Players[2].IsBot = false;
        var schema = Setup.Schema();
        var library = new DialogueLibrary(schema);
        library.LoadFolder(packs, m => Console.WriteLine($"WARNING {m}"));
        _engine = new DialogueEngine(schema, library, _host, new Random(seed * 7919 + 1)) { ChatLevel = level, RankComms = !full, RankTemper = true, CommsScale = scale, TemperScale = temper };
        _temper = new TemperDirector(new Random(seed * 104729 + 3)) { Scale = temper };
        _host.Now = 10f;
    }

    public static int Run(string[] args)
    {
        string? packs = Setup.Option(args, "--packs");
        if (packs == null) { Console.WriteLine("Usage: " + Usage); return 1; }
        int Number(string name, int fallback) => int.TryParse(Setup.Option(args, name), out int n) ? n : fallback;
        double scale = double.TryParse(Setup.Option(args, "--scale"), System.Globalization.CultureInfo.InvariantCulture, out double x) ? x : 1.0;
        var sim = new Simulator(packs, Number("--rounds", 24), Setup.Option(args, "--rank") ?? "basic", Number("--seed", 1), Number("--level", 1),
            args.Contains("--quiet"), args.Contains("--human"), args.Contains("--full"), scale);
        sim.Play();
        return sim.Statistics();
    }

    // Lines per team and round over several matches: calls (info and plans), everything in team chat, all chat.
    public readonly record struct Rate(double Info, double Plan, double Micro, double Banter, double Temper, double AllChat, double Silent, IReadOnlyList<FakeHost> Hosts, IReadOnlyList<Simulator> Matches)
    {
        public double Calls => Info + Plan;
        public double Team => Info + Plan + Micro + Banter + Temper;
    }

    public static Rate Measure(string packs, string rank, int matches, bool full = false, double scale = 1.0, double temper = 1.0)
    {
        var hosts = new List<FakeHost>();
        var matches_ = new List<Simulator>();
        int sides = 0, silent = 0;
        for (int seed = 1; seed <= matches; seed++)
        {
            var sim = new Simulator(packs, 24, rank, seed, 1, quiet: true, human: false, full, scale, temper);
            sim.Play();
            hosts.Add(sim._host);
            matches_.Add(sim);
            sides += 2 * (sim._round - 1);
            silent += 2 * (sim._round - 1) - sim._host.Said.Where(s => !s.Line.AllChat).Select(s => (s.Round, s.Line.Speaker.IsCt)).Distinct().Count();
        }
        double Of(DialogueClass cls) => hosts.Sum(h => h.Said.Count(s => !s.Line.AllChat && s.Line.Class == cls && !IsTemper(s.Line))) / (double)sides;
        return new Rate(Of(DialogueClass.Info), Of(DialogueClass.Plan), Of(DialogueClass.Micro), Of(DialogueClass.Social),
            hosts.Sum(h => h.Said.Count(s => IsTemper(s.Line))) / (double)sides,
            hosts.Sum(h => h.Said.Count(s => s.Line.AllChat)) / (double)sides, silent / (double)sides, hosts, matches_);
    }

    // ---- match ----

    private bool Chance(double p) => _rng.NextDouble() < p;
    private float Between(double lo, double hi) => (float)(lo + _rng.NextDouble() * (hi - lo));
    private IEnumerable<FakePlayer> Side(bool ct) => _host.Players.Where(p => p.IsCt == ct);
    private List<FakePlayer> Alive(bool ct) => Side(ct).Where(p => p.Alive).ToList();
    private FakePlayer Any(List<FakePlayer> list) => list[_rng.Next(list.Count)];
    private string Place() => PlaceNames.Format(RawPlaces[_rng.Next(RawPlaces.Length)]);
    private void Comm(DialogueRequest r) => _engine.Raise(r);

    private void Print(string text)
    {
        if (!_quiet) Console.WriteLine(text);
    }

    private void Flush()
    {
        for (; _printed < _host.Said.Count; _printed++)
        {
            var (at, _, l) = _host.Said[_printed];
            string who = $"{(l.AllChat ? "ALL " : "")}[{(l.Speaker.IsCt ? "CT" : "T")}] {l.Speaker.Name}";
            Print($"  {at - _roundStart,5:0.0}s {who,-16} {l.Text,-58} #{l.Situation}{(l.Turns > 1 ? $" {l.Turn + 1}/{l.Turns}" : "")}");
        }
    }

    private void Fact(string text) { Flush(); Print($"  {_host.Now - _roundStart,5:0.0}s   . {text}"); }

    private void Wait(float seconds)
    {
        for (float end = _host.Now + seconds; _host.Now < end;) { _host.Now += 0.25f; Monitor(); _engine.Tick(); }
    }

    private void UpdateView() => _host.View = new MatchView(_score[0], _score[1], _round, _rounds, _streak[0], _streak[1], _planted, _pistol,
        Side(false).Any(p => p.Alive && p.Gun == "awp"), Side(true).Any(p => p.Alive && p.Gun == "awp"));

    private static void Swap<T>(T[] pair) => (pair[0], pair[1]) = (pair[1], pair[0]);

    private void Play()
    {
        _engine.ResetMatch();
        for (_round = 1; _round <= _rounds && _score.Max() <= _rounds / 2; _round++)
        {
            if (_round == _rounds / 2 + 1)
            {
                foreach (var p in _host.Players) { p.IsCt = !p.IsCt; p.Gun = ""; }
                Swap(_score); Swap(_streak); Swap(_worst);
                _money[0] = _money[1] = 800;
                _killPlaces = [new(), new()];
                _engine.SwapSides();
            }
            PlayRound();
        }
        if (_score[0] == _score[1]) return;
        bool ct = _score[1] > _score[0];
        Comm(new DialogueRequest("all.gg_win", ct));
        Comm(new DialogueRequest("all.gg_loss", !ct) { Delay = 1f });
        Wait(10);
        Flush();
    }

    // ---- round state, the same facts as CommRound ----

    private float _roundStart, _liveAt, _plantedAt;
    private bool _planted, _pistol, _lowTime, _postplant, _noKit, _noTime, _quietDone, _siteCalled;
    private string _site = "";
    private readonly bool[] _eco = new bool[2], _contact = new bool[2], _advantage = new bool[2], _disadvantage = new bool[2];
    private readonly int[] _clutch = [-1, -1], _clutchFoes = new int[2], _best = new int[2], _planCaller = [-1, -1], _dissenter = [-1, -1],
        _killedBy = new int[2], _rifleKills = new int[2], _pistolKills = new int[2], _deaths = new int[2];
    private readonly Dictionary<int, int> _kills = new(), _damageBy = new(), _damageOn = new(), _untraded = new();
    private readonly Dictionary<(int, int), int> _hits = new();
    private readonly List<(FakePlayer Victim, FakePlayer Killer, FakePlayer? Mate, float At, string Place)> _trades = new();
    private HashSet<string>[] _killPlaces = [new(), new()], _lastPlaces = [new(), new()];
    private int _saidBefore;

    private void PlayRound()
    {
        foreach (var p in _host.Players) p.Alive = true;
        ResetRound();
        _roundStart = _host.Now;
        UpdateView();
        foreach (var p in _host.Players) if (p.IsBot) _engine.Social.Configure(p.Id, p.Tier, p.Tags, false, TemperRules.ProfileOf(p.Level));
        _engine.BeginRound();
        _temper.BeginRound();
        Print($"\n--- round {_round}   T {_score[0]} : {_score[1]} CT{(_pistol ? "   pistol" : "")}   {Moods()}");

        FreezeTime();
        _engine.GoLive();
        _liveAt = _host.Now;
        Fact("round live");
        int winner = LiveRound();
        RoundEnd(winner);
        Wait(6);
        Flush();
    }

    private string Moods() => string.Join(" ", _host.Players.Where(p => _engine.Social.MoodOf(p.Id) != Mood.Calm)
        .Select(p => $"{p.Name}:{_engine.Social.MoodOf(p.Id).ToString().ToLowerInvariant()}"));

    private void ResetRound()
    {
        _pistol = RoundRules.IsPistolRound(_round - 1, _rounds);
        _planted = _lowTime = _postplant = _noKit = _noTime = _quietDone = _siteCalled = false;
        _site = "";
        foreach (var list in new[] { _eco, _contact, _advantage, _disadvantage }) Array.Clear(list);
        foreach (var list in new[] { _clutchFoes, _best, _killedBy, _rifleKills, _pistolKills, _deaths }) Array.Clear(list);
        foreach (var list in new[] { _clutch, _planCaller, _dissenter }) Array.Fill(list, -1);
        foreach (var map in new[] { _kills, _damageBy, _damageOn, _untraded }) map.Clear();
        _hits.Clear();
        _trades.Clear();
        _lastPlaces = _killPlaces;
        _killPlaces = [new(), new()];
        _saidBefore = _host.Said.Count;
    }

    private void FreezeTime()
    {
        if (_round == 1) Comm(new DialogueRequest("all.greet", Chance(0.5)) { Delay = 0.5f });
        for (int side = 0; side < 2; side++) PlanSide(side);
        if (_score.Max() == _rounds / 2 && _score[0] != _score[1]) Comm(new DialogueRequest("all.match_point", Chance(0.5)) { Delay = 3f });
        for (int side = 0; side < 2; side++)
            if (_score[1 - side] - _score[side] >= 5) Comm(new DialogueRequest("all.losing_cope", side == 1) { Delay = Between(3, 7) });

        Wait(3.5f);
        for (int side = 0; side < 2 && !_pistol; side++)
        {
            bool ct = side == 1;
            var team = Side(ct).Where(p => p.IsBot).ToList();
            if (team.FirstOrDefault(p => p.Gun == "awp") is { } awper) Comm(new DialogueRequest("eco.awp_buy", ct) { SpeakerId = awper.Id, Who = Who.Alive }.With(Token.Weapon, "awp"));
            if (team.All(p => p.Gun is "ak" or "m4" or "awp") && !_eco[side]) Comm(new DialogueRequest("plan.full_buy", ct) { Delay = 0.5f });
            var poor = Any(team);
            if (!_eco[side] && Chance(0.12)) { poor.Gun = ""; Comm(new DialogueRequest("eco.drop_beg", ct) { SpeakerId = poor.Id, Who = Who.Alive }); }
            else if (_eco[side] && _money[side] < 1800 && poor.Gun == "") Comm(new DialogueRequest("eco.broke", ct) { SpeakerId = poor.Id, Who = Who.Alive, Delay = 1.5f });
        }
        UpdateView();
        foreach (bool ct in new[] { false, true }) TemperPlan(ct);
        Wait(11.5f);
    }

    private void PlanSide(int side)
    {
        bool ct = side == 1;
        var team = Side(ct).ToList();
        _eco[side] = !_pistol && _money[side] < 3000;
        // The same decision as in the plugin: the caller and the team decide whether there is a common plan at all.
        var bots = team.Where(p => p.IsBot).ToList();
        var caller = bots.FirstOrDefault(p => (p.Tags & Persona.Igl) != 0) ?? bots.MaxBy(p => p.Level)!;
        bool called = !_engine.RankComms || Chance(CommsRules.PlanChance(caller.Level, bots.Select(p => p.Level).ToList()) * _engine.CommsScale);
        _engine.SetPlanCalled(ct, called);
        string tactic = ct ? CtPlans[_rng.Next(CtPlans.Length)] : TPlans[_rng.Next(TPlans.Length)];
        // The plugin only plans long range anti eco fights against a side it expects to be broke.
        if (tactic == "anti_eco_long" && (_pistol || _money[0] >= 3000)) tactic = "standard_hold";
        foreach (var p in team)
        {
            bool survived = p.Gun is "ak" or "m4" or "awp" && Chance(0.3);
            if (!survived) p.Gun = _pistol || _eco[side] ? "" : (p.Tags & Persona.Awper) != 0 && _money[side] > 4500 ? "awp" : ct ? "m4" : "ak";
            p.Kit = ct && !_pistol && Chance(0.5);
            p.Util = !_eco[side] && Chance(0.8);
        }
        Fact($"{(ct ? "CT" : "T")} {(_pistol ? "pistol" : _eco[side] ? "eco" : "buy")} {tactic}{(called ? "" : ", nobody calls it")}");

        if (_eco[side])
        {
            var breaker = team.FirstOrDefault(p => p.IsBot && p.Gun == "" && (p.Tags & (Persona.Ego | Persona.Forcer)) != 0 && Chance(0.35));
            Comm(new DialogueRequest("plan.eco", ct) { Delay = 0.7f, NotId = breaker?.Id ?? -1 });
            breaker = TemperBuy(team) ?? breaker;
            if (breaker != null)
            {
                _engine.Social.TeamLetDown(TemperCause.EcoBroken, breaker.Id, team.Select(p => p.Id), 0f);
                breaker.Gun = "deag";
                Comm(new DialogueRequest("strat.eco_broken", ct) { AboutId = breaker.Id, Delay = 3.2f, StillTrue = _ => EcoCalled(ct) }.With(Token.Weapon, "deag"));
            }
        }
        else if (!_pistol && _round % 9 == 5) Comm(new DialogueRequest("plan.fun", ct) { Delay = 0.7f });
        else if (_pistol && Chance(0.5)) Comm(new DialogueRequest("plan.pistol", ct) { Delay = 0.7f });
        else
        {
            Comm(new DialogueRequest($"plan.{(ct ? "ct" : "t")}.{tactic}", ct) { Delay = 0.7f });
            if (tactic is "lurk_split" or "fake_hit" && team.FirstOrDefault(p => p.IsBot && (p.Tags & Persona.Ego) == 0) is { } role)
                Comm(new DialogueRequest(tactic == "lurk_split" ? "mid.lurk_role" : "mid.decoy_role", ct) { SpeakerId = role.Id, Delay = 2.6f });
        }

        if (!_pistol && !_eco[side] && Chance(0.3))
        {
            var pair = team.Where(p => p.IsBot).OrderBy(_ => _rng.Next()).Take(2).ToList();
            if (TemperKeeps(pair[0], pair[1])) { Banter(ct, side); return; }
            _engine.Social.Gifted(pair[0].Id, pair[1].Id);
            Comm(new DialogueRequest("eco.drop_give", ct) { SpeakerId = pair[0].Id, AboutId = pair[1].Id, Delay = 1.6f }.With(Token.Weapon, ct ? "m4" : "ak"));
        }
        Banter(ct, side);
    }

    private bool EcoCalled(bool ct) => _host.Said.Skip(_saidBefore).Any(s => s.Line.Situation == "plan.eco" && s.Line.Speaker.IsCt == ct);

    private void Banter(bool ct, int side)
    {
        var social = _engine.Social;
        float Later() => Between(2.5, 7.5);
        if (_round == 1) Comm(new DialogueRequest("social.greet", ct) { Delay = 1.5f });
        if (_round == _rounds / 2 + 1) Comm(new DialogueRequest("social.halftime", ct) { Delay = 2.5f });
        var team = Side(ct).Where(p => p.IsBot).ToList();
        var worst = team.Where(s => s.Deaths >= 5 && s.Deaths - s.Kills >= 4).MaxBy(s => s.Deaths - s.Kills);
        var brag = team.LastOrDefault(s => s.Kills >= 5 && s.Kills - s.Deaths >= 3 && (s.Tags & Persona.Ego) != 0);
        var down = team.Where(s => social.MoodOf(s.Id) is Mood.Annoyed or Mood.Tilted).MaxBy(s => social.AngerOf(s.Id));
        if (worst != null) Comm(new DialogueRequest("tilt.bad_stats", ct) { SpeakerId = worst.Id, Delay = Later() });
        if (brag != null) Comm(new DialogueRequest("tilt.ego_brag", ct) { SpeakerId = brag.Id, Delay = Later() });
        if (_streak[side] <= -3)
        {
            Comm(new DialogueRequest("tilt.loss_streak", ct) { Delay = Later() });
            if (_score[1 - side] - _score[side] >= 6 && down != null) Comm(new DialogueRequest("tilt.give_up", ct) { SpeakerId = down.Id, Delay = Later() });
        }
        if (down != null) Comm(new DialogueRequest("tilt.fed_up", ct) { SpeakerId = down.Id, Delay = Later() });
        if (down != null) Comm(new DialogueRequest("social.support", ct) { AboutId = down.Id, Delay = Later() });
        var pair = team.SelectMany(a => Side(ct).Where(b => b != a && social.CanMakeUp(a.Id, b.Id)).Select(b => (a, b))).FirstOrDefault();
        if (pair.a != null) Comm(new DialogueRequest("social.makeup", ct) { SpeakerId = pair.a.Id, AboutId = pair.b.Id, Delay = Later() });
        if (_round <= 1) return;
        Comm(new DialogueRequest("social.timeout_joke", ct) { Delay = Later() });
        Comm(new DialogueRequest("social.running_joke", ct) { Delay = Later() });
    }

    // ---- live ----

    private float TimeLeft => 115f - (_host.Now - _liveAt);
    private float BombLeft => 40f - (_host.Now - _plantedAt);
    private bool RoundSecs(DialogueRequest r) { r.With(Token.Secs, (int)TimeLeft); return !_planted; }
    private bool BombSecs(DialogueRequest r) { r.With(Token.Secs, (int)BombLeft); return _planted && BombLeft > 0; }

    private void Monitor()
    {
        if (_engine.Phase != RoundPhase.Live) return;
        float now = _host.Now;
        int t = Alive(false).Count, ct = Alive(true).Count;
        ManCount(false, t, ct);
        ManCount(true, ct, t);
        if (!_quietDone && !_contact[0] && !_contact[1] && now - _liveAt >= 30f)
        {
            _quietDone = true;
            foreach (bool isCt in new[] { false, true })
                Comm(new DialogueRequest("mid.quiet_round", isCt) { Who = Who.Alive, StillTrue = _ => !_contact[0] && !_contact[1] }.With(Token.Secs, 30));
        }
        if (!_planted)
        {
            if (!_lowTime && t >= 2 && TimeLeft is > 8f and <= 32f) { _lowTime = true; Comm(new DialogueRequest("mid.low_time", false) { Who = Who.Alive, StillTrue = RoundSecs }); }
        }
        else if (t > 0 && ct > 0) BombClock(now);
        CheckTrades(now);
    }

    private void ManCount(bool isCt, int own, int foes)
    {
        int side = isCt ? 1 : 0;
        if (own > 0 && foes > 0) _best[side] = Math.Max(_best[side], own - foes);
        if (_planted || own < 2 || foes < 1) return;
        if (own - foes >= 2 && !_advantage[side])
        {
            _advantage[side] = true;
            Comm(new DialogueRequest("mid.man_advantage", isCt) { Who = Who.Alive, Delay = 1f, StillTrue = _ => Alive(isCt).Count - Alive(!isCt).Count >= 2 });
        }
        if (foes - own >= 2 && !_disadvantage[side])
        {
            _disadvantage[side] = true;
            Comm(new DialogueRequest("mid.man_disadvantage", isCt) { Who = Who.Alive, Delay = 1f, StillTrue = _ => Alive(!isCt).Count - Alive(isCt).Count >= 2 });
        }
    }

    private void BombClock(float now)
    {
        float since = now - _plantedAt;
        if (!_postplant && since >= 10f && BombLeft > 8f && _engine.SinceContact >= 3f)
        {
            _postplant = true;
            Comm(new DialogueRequest("bomb.postplant", false) { SpeakerId = _clutch[0], Who = Who.Alive, StillTrue = BombSecs }.With(Token.Site, _site));
        }
        var cts = Alive(true);
        bool kit = cts.Any(p => p.Kit);
        if (cts.FirstOrDefault(p => p.IsBot) is not { } nearest) return;
        if (!_noTime && !_defusing && BombLeft < (kit ? 5.5f : 10.5f))
        {
            _noTime = _noKit = true;
            Comm(new DialogueRequest("bomb.no_time", true) { SpeakerId = nearest.Id, Who = Who.Alive, StillTrue = BombSecs });
        }
        else if (!_noKit && !kit && since >= 3f && BombLeft > 12f)
        {
            _noKit = true;
            Comm(new DialogueRequest("bomb.no_kit", true) { SpeakerId = nearest.Id, Who = Who.Alive, StillTrue = BombSecs });
        }
    }

    private void CheckTrades(float now)
    {
        for (int i = _trades.Count - 1; i >= 0; i--)
        {
            var w = _trades[i];
            if (now - w.At < 4.5f) continue;
            _trades.RemoveAt(i);
            if (w.Mate is not { Alive: true } mate || !w.Killer.Alive || _hits.ContainsKey((mate.Id, w.Killer.Id))) continue;
            _untraded[mate.Id] = _untraded.GetValueOrDefault(mate.Id) + 1;
            _engine.Social.LetDown(w.Victim.Id, mate.Id);
            bool bait = _untraded[mate.Id] >= 2 && !_damageBy.ContainsKey(mate.Id);
            Fact($"{mate.Name} did not trade {w.Victim.Name}");
            if (w.Victim.IsBot) Comm(new DialogueRequest(bait ? "strat.bait" : "strat.no_trade", w.Victim.IsCt) { SpeakerId = w.Victim.Id, AboutId = mate.Id, Who = Who.Dead }.With(Token.Place, w.Place));
        }
    }

    // About as often as the plugin really starts these plays.
    private void Micro()
    {
        foreach (bool ct in new[] { false, true })
        {
            var bots = Alive(ct).Where(p => p.IsBot).ToList();
            if (bots.Count == 0) continue;
            void Self(string situation, double chance)
            {
                if (Chance(chance)) Comm(new DialogueRequest(situation, ct) { SpeakerId = Any(bots).Id, Who = Who.Alive }.With(Token.Place, situation == "micro.blinded" ? Place() : null));
            }
            Self("micro.wait_smoke", 0.10);
            Self("micro.blinded", 0.09);
            if (bots[0].Tier != DialogueTier.Low)
            {
                Self("micro.jiggle", 0.10); Self("micro.wide_swing", 0.06); Self("micro.trigger_discipline", 0.04);
                Self("micro.smoke_fade", 0.03); Self("micro.fake_reload", 0.03);
            }
            if (!Chance(0.012) || bots.Count < 2) continue;
            var pair = bots.OrderBy(_ => _rng.Next()).Take(2).ToList();
            bool flash = Chance(0.6);
            if (flash) _engine.Social.TeamFlashed(pair[0].Id, pair[1].Id); else _engine.Social.TeamDamaged(pair[0].Id, pair[1].Id);
            Fact($"{pair[1].Name} {(flash ? "flashes" : "hits")} teammate {pair[0].Name}");
            Comm(new DialogueRequest(flash ? "drama.team_flash" : "drama.team_damage", ct) { SpeakerId = pair[0].Id, AboutId = pair[1].Id }
                .With(Token.Place, flash ? Place() : null).With(Token.Dmg, flash ? null : "14"));
        }
    }

    private bool _defusing;

    // Returns the winning side.
    private int LiveRound()
    {
        float plantAt = Between(35, 95);
        bool plants = Chance(0.6), macro = false;
        double balance = 0.5 + (_eco[0] ? -0.22 : 0) + (_eco[1] ? 0.22 : 0) + Between(-0.12, 0.12); // chance that T wins a duel
        float next = Between(12, 38);
        while (true)
        {
            Wait(2.5f);
            next -= 2.5f;
            var t = Alive(false);
            var ct = Alive(true);
            if (ct.Count == 0) return 0;
            if (t.Count == 0 && !_planted) return 1;
            if (_planted && BombLeft <= 0) { Fact("bomb explodes"); return 0; }
            if (!_planted && TimeLeft <= 0) { Fact("time is over"); return 1; }
            if (_planted && (t.Count == 0 || (BombLeft < 20 && Chance(0.12))))
            {
                if (Defuse(ct, t.Count)) return 1;
                continue;
            }
            if (!macro && !_planted && _host.Now - _liveAt > 45 && t.Count >= 2 && Chance(0.05))
            {
                macro = true;
                Comm(new DialogueRequest(Chance(0.5) ? "mid.exec_now" : "mid.fake_pivot", false) { Who = Who.Alive, StillTrue = RoundSecs });
            }
            Micro();
            Sense();
            if (!_siteCalled && !_planted && t.Count >= 2 && _host.Now - _liveAt > 28)
            {
                _siteCalled = true;
                if (Chance(0.6)) Comm(new DialogueRequest("mid.site_call", false) { Who = Who.Alive, StillTrue = RoundSecs }.With(Token.Site, Chance(0.5) ? "A" : "B"));
                if (_contact[1] && ct.Count >= 3 && Chance(0.3)) Comm(new DialogueRequest("mid.rotate_call", true) { Who = Who.Alive }.With(Token.Site, Chance(0.5) ? "A" : "B"));
            }
            if (plants && !_planted && _host.Now - _liveAt >= plantAt) { Plant(t, ct); next = Between(4, 14); continue; }
            if (next > 0) continue;
            bool tWins = Chance(_planted ? balance + 0.05 : balance);
            Fight(Any(tWins ? t : ct), Any(tWins ? ct : t));
            next = Chance(0.45) ? Between(1, 4) : Between(6, 20);
        }
    }

    private void Plant(List<FakePlayer> t, List<FakePlayer> ct)
    {
        _planted = true;
        _plantedAt = _host.Now;
        _site = Chance(0.5) ? "A" : "B";
        UpdateView();
        Fact($"bomb planted {_site}");
        if (t.Count >= 2) Comm(new DialogueRequest("bomb.plant_t", false) { Who = Who.Alive }.With(Token.Site, _site));
        if (ct.Count >= 2) Comm(new DialogueRequest("bomb.retake_ct", true) { Who = Who.Alive }.With(Token.Site, _site).With(Token.Place, $"{_site} site"));
        if (ct.Count > t.Count - 2 || ct.FirstOrDefault(p => p.IsBot && p.Gun.Length > 0) is not { } saver || !Chance(0.5)) return;
        Fact($"{saver.Name} saves");
        Comm(new DialogueRequest("eco.saving", true) { SpeakerId = saver.Id, Who = Who.Alive }.With(Token.Weapon, saver.Gun));
        _engine.Social.TeamLetDown(TemperCause.MateSaved, saver.Id, Side(true).Where(p => !p.Alive).Select(p => p.Id), 2f);
        if (Chance(0.4)) Comm(new DialogueRequest("strat.save_flame", true) { AboutId = saver.Id, Who = Who.Dead, Delay = 1.5f, StillTrue = _ => saver.Alive }.With(Token.Weapon, saver.Gun));
    }

    private bool Defuse(List<FakePlayer> ct, int foes)
    {
        var bot = ct.FirstOrDefault(p => p.IsBot) ?? ct[0];
        float need = bot.Kit ? 5f : 10f;
        if (BombLeft < need) return false;
        Fact($"{bot.Name} defuses{(bot.Kit ? " with kit" : "")}");
        if (foes > 0)
        {
            if (BombLeft >= need + 4.5f && _engine.SinceContact >= 7f) Comm(new DialogueRequest("micro.ninja_defuse", true) { SpeakerId = bot.Id, Who = Who.Alive });
            else Comm(new DialogueRequest("micro.stick_defuse", true) { SpeakerId = bot.Id, Who = Who.Alive, StillTrue = BombSecs });
        }
        _defusing = true;
        Wait(need);
        _defusing = false;
        if (foes > 0 && Chance(0.4)) { Fight(Any(Alive(false)), bot); return false; }
        Fact("defused");
        return true;
    }

    private void Hit(FakePlayer from, FakePlayer to, int dmg, bool lethal)
    {
        _engine.Contact();
        _damageBy[from.Id] = _damageBy.GetValueOrDefault(from.Id) + dmg;
        _damageOn[to.Id] = _damageOn.GetValueOrDefault(to.Id) + dmg;
        _hits[(from.Id, to.Id)] = _hits.GetValueOrDefault((from.Id, to.Id)) + dmg;
        if (lethal) return;
        foreach (var (bot, enemy) in new[] { (from, to), (to, from) }) Spot(bot, enemy, unseen: Chance(0.15));
    }

    // A bot sees an enemy, or gets hit by one it does not see.
    private void Spot(FakePlayer bot, FakePlayer enemy, bool unseen)
    {
        if (!bot.IsBot || !bot.Alive || !enemy.Alive) return;
        int side = bot.IsCt ? 1 : 0;
        string place = Place();
        bool first = !_contact[side];
        _contact[side] = true;
        if (first) Fact($"first contact {bot.Name}, enemy {(unseen ? "not seen" : place)}");
        Comm(new DialogueRequest(first ? "info.first_contact" : "info.contact", bot.IsCt)
        {
            SpeakerId = bot.Id, ContactId = enemy.Id, Who = Who.Alive, Unseen = unseen, SamePlaceAgain = !unseen && _lastPlaces[side].Contains(place)
        }.With(Token.Place, unseen ? null : place).With(Token.Weapon, !unseen && enemy.Gun == "awp" ? "awp" : null));
        if (first)
        {
            if (bot.IsCt && Chance(0.5) && Alive(true).Where(p => p.IsBot && p != bot).ToList() is { Count: > 0 } others)
                Comm(new DialogueRequest("mid.rotate", true) { SpeakerId = Any(others).Id, Who = Who.Alive, Delay = 1.2f }
                    .With(Token.Place, place).With(Token.Site, PlaceNames.SiteOf(place)));
        }
    }

    // Sights and sounds that do not end in a duel. Rates are guesses, about one or two enemies per bot and round.
    private void Sense()
    {
        foreach (var bot in _host.Players)
        {
            if (!bot.Alive || !bot.IsBot || Alive(!bot.IsCt) is not { Count: > 0 } foes) continue;
            var enemy = Any(foes);
            if (Chance(0.02)) Spot(bot, enemy, unseen: false);
            var ears = HearingRules.TierOf("", bot.Elo);
            if (ears >= HearingTier.High && Chance(0.03)) Hear("info.heard_steps", bot, enemy);
            if (ears >= HearingTier.Mid && Chance(0.03)) Hear("info.heard_shots", bot, enemy);
            if (foes.Count >= 2 && Chance(0.004)) Comm(new DialogueRequest("info.count", bot.IsCt) { SpeakerId = bot.Id, ContactId = enemy.Id, Who = Who.Alive }.With(Token.Place, Place()).With(Token.N, 2));
        }
    }

    private void Hear(string situation, FakePlayer bot, FakePlayer enemy) =>
        Comm(new DialogueRequest(situation, bot.IsCt) { SpeakerId = bot.Id, ContactId = enemy.Id, Who = Who.Alive }.With(Token.Place, Place()));

    private void Fight(FakePlayer killer, FakePlayer victim)
    {
        if (_damageOn.GetValueOrDefault(killer.Id) < 60 && Chance(0.5)) Hit(victim, killer, _rng.Next(12, 39) + (Chance(0.4) ? _rng.Next(20, 45) : 0), lethal: false);
        if (_damageOn.GetValueOrDefault(victim.Id) == 0 && Chance(0.4)) { Hit(killer, victim, _rng.Next(20, 80), lethal: false); }
        if (Alive(victim.IsCt).FirstOrDefault(p => p != victim) is { } mate && Chance(0.3)) Spot(mate, killer, unseen: false);
        Wait(0.5f);
        if (!killer.Alive || !victim.Alive || _damageOn.GetValueOrDefault(killer.Id) >= 100) return;
        Hit(killer, victim, 100 - _damageOn.GetValueOrDefault(victim.Id), lethal: true);
        Death(killer, victim);
    }

    private void DamageTokens(DialogueRequest r, FakePlayer victim, FakePlayer enemy)
    {
        int own = _hits.GetValueOrDefault((victim.Id, enemy.Id)), hp = 100 - _damageOn.GetValueOrDefault(enemy.Id);
        if (own >= 10) r.With(Token.Dmg, own);
        if (hp is > 0 and <= 80) r.With(Token.Hp, hp);
    }

    private void Death(FakePlayer killer, FakePlayer victim)
    {
        victim.Alive = false;
        victim.Deaths++;
        killer.Kills++;
        bool vCt = victim.IsCt, kCt = killer.IsCt;
        int side = vCt ? 1 : 0;
        var social = _engine.Social;
        string gun = killer.Gun.Length > 0 ? killer.Gun : kCt ? "usp" : "glock", place = Place(), own = Place();
        bool rifle = gun is "ak" or "m4", headshot = gun != "awp" && Chance(0.5), knife = Chance(0.01), first = _kills.Count == 0, unseen = Chance(0.1);
        bool pistolOnRifle = !knife && gun is "usp" or "glock" or "deag" && victim.Gun is "ak" or "m4";
        if (knife) (gun, rifle, unseen) = ("knife", false, false);
        string? seen = unseen ? null : place;
        int kills = _kills[killer.Id] = _kills.GetValueOrDefault(killer.Id) + 1;
        _deaths[side]++;
        _killedBy[side]++;
        if (rifle) _rifleKills[side]++;
        else if (gun != "awp") _pistolKills[side]++;
        UpdateView();
        int known = 100 - _damageOn.GetValueOrDefault(killer.Id), dealtTo = _hits.GetValueOrDefault((victim.Id, killer.Id));
        Fact($"{killer.Name} ({gun}{(headshot ? " hs" : "")}{(unseen ? ", through smoke" : "")}, {known} hp, at {place}) kills {victim.Name} at {own}   {Alive(false).Count}v{Alive(true).Count}");

        social.Kill(killer.Id, victim.Id);
        social.Death(victim.Id, knife || pistolOnRifle);
        if (kills >= 2 && social.MultiKill(killer.Id, kills) && killer.IsBot) Comm(new DialogueRequest("tilt.recovered", kCt) { SpeakerId = killer.Id }.With(Token.N, kills));
        if (killer.IsBot)
        {
            Comm(new DialogueRequest("info.kill_confirm", kCt) { SpeakerId = killer.Id, ContactId = victim.Id, Who = Who.Alive, Delay = 0.3f, Unseen = unseen }.With(Token.Place, unseen ? null : own).With(Token.Weapon, victim.Gun == "awp" ? "awp" : null));
            if (Chance(0.4)) Comm(new DialogueRequest("micro.reposition", kCt) { SpeakerId = killer.Id, Who = Who.Alive });
        }
        Praise(killer, victim, kills, first, headshot, gun, unseen ? null : own);
        KillAllChat(killer, victim, kills, knife, pistolOnRifle, headshot || rifle, gun, seen);
        int dealt = _damageBy.GetValueOrDefault(victim.Id);
        if (victim.IsBot && dealt >= 70 && !_kills.ContainsKey(victim.Id))
        {
            social.Whiff(victim.Id);
            Comm(new DialogueRequest("tilt.whiff", vCt) { SpeakerId = victim.Id, Who = Who.Dead }.With(Token.Dmg, dealt));
        }

        int mates = Alive(vCt).Count, foes = Alive(!vCt).Count;
        if (mates > 0) _trades.Add((victim, killer, Chance(0.35) ? Any(Alive(vCt)) : null, _host.Now, own));
        if (mates >= 2 && victim.IsBot && _trades[^1].Mate == null) DiedAlone(victim, own);
        if (mates >= 2 && _host.Now - _liveAt < 40 && Chance(0.12))
        {
            bool ignored = (victim.Tags & Persona.Ego) != 0 && PlanCaller(vCt) >= 0;
            if (ignored) social.CallIgnored(PlanCaller(vCt), victim.Id);
            else social.TeamLetDown(TemperCause.PushedAlone, victim.Id, Side(vCt).Select(p => p.Id), 0f);
            Comm(new DialogueRequest(ignored ? "strat.ignored_plan" : "strat.solo_push", vCt) { AboutId = victim.Id }.With(Token.Place, own));
        }

        bool again = seen != null && _lastPlaces[side].Contains(seen);
        if (seen != null) _killPlaces[side].Add(seen);
        if (mates >= 2 && victim.IsBot)
        {
            bool lit = known is > 0 and <= 40 && dealtTo >= 40;
            var info = new DialogueRequest(gun == "awp" ? "info.death_awp" : lit ? "info.lit" : "info.death", vCt)
                { SpeakerId = victim.Id, ContactId = killer.Id, SamePlaceAgain = again, Unseen = unseen, StillTrue = _ => killer.Alive };
            DamageTokens(info.With(Token.Place, seen).With(Token.Weapon, gun == "awp" ? null : gun), victim, killer);
            Comm(info);
        }
        else if (mates == 1 && foes >= 1 && _clutch[side] < 0) Clutch(victim, killer, Alive(vCt)[0], foes, seen);
    }

    private int PlanCaller(bool ct) => _host.Said.Skip(_saidBefore)
        .FirstOrDefault(s => s.Line.Turn == 0 && s.Line.Speaker.IsCt == ct && (s.Line.Situation.StartsWith("plan.t.") || s.Line.Situation.StartsWith("plan.ct."))).Line.Speaker?.Id ?? -1;

    private void Praise(FakePlayer killer, FakePlayer victim, int kills, bool first, bool headshot, string gun, string? place)
    {
        bool ct = killer.IsCt;
        int traded = -1;
        for (int i = _trades.Count - 1; i >= 0; i--)
        {
            if (_trades[i].Killer != victim) continue;
            if (_host.Now - _trades[i].At <= 4.5f && _trades[i].Victim != killer) { traded = _trades[i].Victim.Id; _engine.Social.Traded(traded, killer.Id); }
            _trades.RemoveAt(i);
        }
        if (kills >= 5) Comm(new DialogueRequest("praise.ace", ct) { AboutId = killer.Id });
        else if (kills is 3 or 4) Comm(new DialogueRequest("praise.multi", ct) { AboutId = killer.Id }.With(Token.N, kills));
        else if (traded >= 0 && _host[traded].IsBot) Comm(new DialogueRequest("praise.trade", ct) { SpeakerId = traded, AboutId = killer.Id, Who = Who.Dead });
        else if (killer.IsBot && Chance(0.06) && Alive(ct).FirstOrDefault(p => p != killer) is { } flasher) Comm(new DialogueRequest("praise.utility", ct) { SpeakerId = killer.Id, AboutId = flasher.Id });
        else if (first) Comm(new DialogueRequest("praise.entry", ct) { AboutId = killer.Id }.With(Token.Place, place));
        else if (headshot) Comm(new DialogueRequest("praise.headshot", ct) { AboutId = killer.Id }.With(Token.Weapon, gun));
    }

    private void KillAllChat(FakePlayer killer, FakePlayer victim, int kills, bool knife, bool pistolOnRifle, bool clean, string gun, string? place)
    {
        if (knife)
        {
            if (killer.IsBot && Chance(0.5)) Comm(new DialogueRequest("all.knife_kill", killer.IsCt) { SpeakerId = killer.Id, EnemyId = victim.Id });
            else if (victim.IsBot) Comm(new DialogueRequest("all.knifed", victim.IsCt) { SpeakerId = victim.Id, EnemyId = killer.Id });
            return;
        }
        if (killer.IsBot && kills >= 5) Comm(new DialogueRequest("all.ace_brag", killer.IsCt) { SpeakerId = killer.Id });
        if (!victim.IsBot) return;
        var social = _engine.Social;
        int lost = social.KillsOn(killer.Id, victim.Id), won = social.KillsOn(victim.Id, killer.Id);
        bool salty = social.MoodOf(victim.Id) is Mood.Annoyed or Mood.Tilted || (victim.Tags & Persona.Ego) != 0;
        string? name = pistolOnRifle ? "all.pistol_vs_rifle" : lost + won >= 4 && lost >= 2 ? "all.rivalry" : !clean ? null : salty ? "all.salty_death" : "all.ns";
        if (name == null) return;
        Comm(new DialogueRequest(name, victim.IsCt) { SpeakerId = victim.Id, EnemyId = killer.Id, Who = Who.Dead }
            .With(Token.Weapon, gun).With(Token.Place, place).With(Token.N, name == "all.rivalry" ? $"{lost + won}" : null));
    }

    private void Clutch(FakePlayer victim, FakePlayer killer, FakePlayer solo, int foes, string? place)
    {
        bool ct = victim.IsCt;
        int side = ct ? 1 : 0;
        _clutch[side] = solo.Id;
        _clutchFoes[side] = foes;
        _engine.EnterClutch(ct, solo.Id);
        Fact($"{solo.Name} in a 1v{foes}");
        bool Same(DialogueRequest _) => solo.Alive && Alive(!ct).Count == foes;
        var enter = new DialogueRequest("clutch.enter", ct)
            { SpeakerId = victim.IsBot ? victim.Id : -1, ContactId = victim.IsBot ? killer.Id : -1, Who = Who.Dead, AboutId = solo.Id, StillTrue = Same, Unseen = place == null }.With(Token.N, foes);
        if (victim.IsBot) { enter.With(Token.Place, place); DamageTokens(enter, victim, killer); }
        Comm(enter);
        if (solo.IsBot) Comm(new DialogueRequest("clutch.solo_plan", ct) { SpeakerId = solo.Id, Who = Who.Alive, Delay = 2.4f, StillTrue = Same }.With(Token.N, foes));
        Comm(new DialogueRequest("clutch.backseat", ct) { Who = Who.Dead, AboutId = solo.Id, Delay = Between(5, 9), StillTrue = _ => solo.Alive }.With(Token.N, foes));
    }

    // ---- round end ----

    private void RoundEnd(int won)
    {
        int lost = 1 - won;
        bool wCt = won == 1, lCt = !wCt;
        foreach (bool ct in new[] { false, true }) _planCaller[ct ? 1 : 0] = PlanCaller(ct);
        foreach (var (_, _, l) in _host.Said.Skip(_saidBefore)) if (l.Situation == "plan.disagree") _dissenter[l.Speaker.IsCt ? 1 : 0] = l.Speaker.Id;
        _engine.EndRound();
        Fact($"{(wCt ? "CT" : "T")} win");
        int deficit = _score[lost] - _score[won];
        _score[won]++;
        _streak[won] = Math.Max(1, _streak[won] + 1);
        _streak[lost] = Math.Min(-1, _streak[lost] - 1);
        _worst[won] = Math.Max(_worst[won], deficit);
        _worst[lost] = Math.Max(_worst[lost], _score[won] - _score[lost]);
        _money[won] = Math.Min(9000, _money[won] + 3600);
        _money[lost] = Math.Max(1400, _money[lost] + 1400 + 500 * Math.Min(4, -_streak[lost]) - (_eco[lost] ? 0 : 3200));
        UpdateView();
        foreach (var p in _host.Players) if (p.IsBot) _engine.Social.RoundEnded(p.Id, p.IsCt == wCt, _kills.GetValueOrDefault(p.Id));
        if (_clutch[won] >= 0) _engine.Social.ClutchWon(_clutch[won]);

        if (_round == _rounds / 2)
        {
            Comm(new DialogueRequest("all.halftime", Chance(0.5)));
            Comm(new DialogueRequest("social.halftime", true) { Delay = 1f });
            Comm(new DialogueRequest("social.halftime", false) { Delay = 1f });
        }
        Winners(won, wCt, deficit - 1);
        Losers(lost, won, lCt);
    }

    private void Winners(int won, bool ct, int deficit)
    {
        int hero = _clutch[won], foes = _clutchFoes[won];
        if (hero >= 0)
        {
            Comm(new DialogueRequest("clutch.won", ct) { AboutId = hero }.With(Token.N, foes));
            if (_host[hero].IsBot && foes >= 2) Comm(new DialogueRequest("all.clutch_brag", ct) { SpeakerId = hero }.With(Token.N, foes));
        }
        else if (_deaths[won] == 0) Comm(new DialogueRequest("round.won_flawless", ct));
        else if (_eco[won] && _rifleKills[won] >= 1) Comm(new DialogueRequest("round.won_eco", ct));
        else if (deficit >= 3 && _streak[won] >= 2) Comm(new DialogueRequest("round.comeback_hope", ct));
        else Comm(new DialogueRequest("round.won", ct));
        if (_worst[won] >= 4 && deficit <= 0) Comm(new DialogueRequest("all.comeback", ct) { Delay = 1f });
        else if (_streak[won] >= 4) Comm(new DialogueRequest("all.streak_brag", ct) { Delay = 1f });
    }

    private void Losers(int lost, int won, bool ct)
    {
        var foes = Alive(!ct);
        if (_clutch[lost] >= 0)
        {
            int hp = foes.Count == 1 ? 100 - _damageOn.GetValueOrDefault(foes[0].Id) : 100;
            var r = new DialogueRequest(hp is > 0 and <= 30 ? "clutch.lost_close" : "clutch.lost", ct) { AboutId = _clutch[lost] }.With(Token.N, _clutchFoes[lost]);
            Comm(hp is > 0 and <= 30 ? r.With(Token.Hp, hp) : r);
        }
        else if (_best[lost] >= 2) Comm(new DialogueRequest("round.throwing", ct).With(Token.N, _best[lost]));
        else if (_eco[won] && !_eco[lost] && !_pistol && RoundRules.LooksLikeEco(_killedBy[lost], _pistolKills[lost])) Comm(new DialogueRequest("round.lost_eco_to", ct));
        else if (foes.Count == 1) Comm(new DialogueRequest("round.lost_close", ct));
        else Comm(new DialogueRequest("round.lost", ct));
        TemperLosers(lost, ct);
        if (_dissenter[lost] >= 0 && _planCaller[lost] >= 0) Comm(new DialogueRequest("strat.told_you", ct) { SpeakerId = _dissenter[lost], AboutId = _planCaller[lost], Delay = 1.2f });
        foreach (var p in Side(ct))
            if (p.Alive && _deaths[lost] >= 4 && RoundRules.Baited(_damageBy.ContainsKey(p.Id), _untraded.GetValueOrDefault(p.Id), p.Id == _clutch[lost])) Comm(new DialogueRequest("strat.bait", ct) { AboutId = p.Id, Delay = 1.4f });
    }

    // ---- statistics ----

    private int Statistics()
    {
        int rounds = _round - 1;
        var said = _host.Said.Select(s => s.Line).ToList();
        int team = said.Count(l => !l.AllChat);
        double n = Math.Max(1, said.Count);
        var perRound = _host.Said.Where(s => !s.Line.AllChat).GroupBy(s => (s.Round, s.Line.Speaker.IsCt)).ToDictionary(g => g.Key, g => g.Count());
        var counts = Enumerable.Range(1, rounds).SelectMany(r => new[] { perRound.GetValueOrDefault((r, false)), perRound.GetValueOrDefault((r, true)) }).Order().ToList();
        float silence = 0;
        foreach (bool first in new[] { false, true }) // by original team, players keep their id over halftime
        {
            float last = 10f;
            foreach (var (at, _, _) in _host.Said.Where(s => !s.Line.AllChat && s.Line.Speaker.Id < 5 == first)) { silence = Math.Max(silence, at - last); last = at; }
        }
        string Share(DialogueClass cls) => $"{100.0 * said.Count(l => l.Class == cls) / n:0} %";
        int Distinct(IEnumerable<SaidLine> list) => list.Select(l => DialogueLibrary.Normalize(l.Template)).Distinct().Count();
        var talk = said.Where(l => l.Class != DialogueClass.Info).ToList();

        Console.WriteLine($"\n=== {rounds} rounds, {said.Count} lines, rank {_rank}");
        Console.WriteLine($"team lines per team and round: {team / (2.0 * rounds):0.00} (median {counts[counts.Count / 2]}, max {counts[^1]}, silent {counts.Count(c => c == 0)} of {counts.Count})");
        Console.WriteLine($"all chat: {said.Count - team} lines in {_host.Said.Where(s => s.Line.AllChat).Select(s => s.Round).Distinct().Count()} rounds");
        Console.WriteLine($"unique texts: {100.0 * Distinct(said) / n:0.0} %, without info {100.0 * Distinct(talk) / Math.Max(1, talk.Count):0.0} %, repeats {said.Count - Distinct(said)}");
        Console.WriteLine($"info {Share(DialogueClass.Info)}, plan {Share(DialogueClass.Plan)}, micro {Share(DialogueClass.Micro)}, social {Share(DialogueClass.Social)}");
        Console.WriteLine($"exchanges: {_engine.ExchangesStarted} started, {_engine.ExchangesCompleted} completed, longest team silence {silence:0} s");
        Console.WriteLine("top situations: " + string.Join(", ", said.GroupBy(l => l.Situation).OrderByDescending(g => g.Count()).Take(10).Select(g => $"{g.Key} {100.0 * g.Count() / n:0.0} %")));
        return said.All(l => l.Text.Length <= 64) ? 0 : 1;
    }
}
