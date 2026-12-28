using System.Reflection;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using CssTimer = CounterStrikeSharp.API.Modules.Timers.Timer;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

// Game wiring of the dialogue engine: detects what really happened, hands it over as a situation and prints
// the result. A detector only uses what the speaker or the team could know: own damage, killfeed, scoreboard,
// team money and places of enemies that were seen. Chance, cooldowns and budgets live in schema.json.
public sealed partial class HumanBotsPlugin
{
    private const int SideT = 0, SideCt = 1;
    private const float CommTickInterval = 0.25f;
    private const float TradeRange = 700f;
    private const float TradeTime = 4.5f;
    private const float FakeWindow = 4f;
    private const float SoloPushRange = 1500f;
    private const float SoloPushTime = 40f;
    private const float QuietAfter = 30f;

    // Facts about the current round. Lives until the next round start, so round-end talk can still use it.
    private sealed class CommRound
    {
        public bool Active;         // false in warmup
        public int Number = 1;      // 1 = first round of the match
        public bool Pistol;
        public bool Planted;
        public float LiveAt;
        public float BuyCheckAt;
        public string Site = ""; // where the bomb is planted
        public int Contacts;
        public int Kills;
        public bool LowTime, Postplant, NoKit, NoTime, Quiet;
        public bool BombDown;
        public int BombDropSlot = -1;
        public readonly bool[] Contact = new bool[2];
        public readonly bool[] ContactUnseen = new bool[2];
        public readonly bool[] Eco = new bool[2];
        public readonly Dictionary<int, (int? UserId, int Money, int Armor)> BuyStart = new();
        public readonly TeamBuy?[] BuyIntent = new TeamBuy?[2];
        public readonly int[] PlanCaller = [-1, -1];
        public readonly int[] Dissenter = [-1, -1];
        public readonly int[] Start = new int[2];
        public readonly int[] Deaths = new int[2];
        public readonly int[] Rifles = new int[2];
        public readonly int[] BestAdvantage = new int[2];
        public readonly bool[] AdvantageDone = new bool[2];
        public readonly bool[] DisadvantageDone = new bool[2];
        public readonly int[] ClutchSlot = [-1, -1];
        public readonly int[] ClutchFoes = new int[2];
        public readonly int[] EnemyKillsSeen = new int[2];      // killfeed: how often the enemy killed us
        public readonly int[] EnemyRifleKillsSeen = new int[2]; // ... and how often with a rifle
        public readonly Vector3?[] Spawn = new Vector3?[2];
        public readonly int[] EnemyPistolKillsSeen = new int[2]; // ... with a pistol or knife
        public readonly HashSet<int> UnseenKills = new();       // victims shot through a wall or smoke
        public readonly HashSet<string>[] KillPlaces = [new(), new()]; // places we were killed from
        public readonly HashSet<int> Dead = new();
        public readonly HashSet<int> StartAwp = new();
        public readonly HashSet<int> StartRifle = new();
        public readonly HashSet<int> LateAlive = new();         // still alive when the third teammate died
        public readonly Dictionary<int, int> KillsBy = new();
        public readonly Dictionary<int, int> DamageBy = new();  // damage dealt to enemies
        public readonly Dictionary<int, int> DamageOn = new();  // damage taken from enemies
        public readonly Dictionary<(int From, int To), int> Hits = new();
        public readonly Dictionary<int, float> FakeAt = new();
        public readonly HashSet<int> BombFakes = new();         // last fake was a plant or defuse, not a reload
        public readonly Dictionary<int, int> Untraded = new();  // deaths next to this player that he did not trade
        public readonly List<TradeWatch> Trades = new();
    }

    private readonly record struct TradeWatch(int Victim, int Killer, int Mate, float At);

    private sealed class CommHost(HumanBotsPlugin plugin) : IDialogueHost
    {
        public float Now => Server.CurrentTime;
        public IReadOnlyList<Speaker> Roster() => plugin.CommRoster();
        public SpeakerState StateOf(Speaker speaker) => plugin.CommStateOf(speaker);
        public (bool Kit, bool Utility) GearOf(Speaker speaker) => plugin.CommGearOf(speaker);
        public MatchView Match() => plugin.CommMatchView();
        public void Say(in SaidLine line) => plugin.CommSay(line);
    }

    private DialogueEngine? _dialogue;
    private CssTimer? _commTimer;
    private CommRound _cr = new();
    private bool _commResetPending = true;
    private int _scoreT, _scoreCt;
    private int _maxRounds = 24;
    private readonly int[] _streaks = new int[2];     // positive = wins, negative = losses
    private readonly int[] _worstDeficit = new int[2];
    private HashSet<string>[] _lastKillPlaces = [new(), new()];
    private readonly Dictionary<int, bool> _commSides = new(); // slot -> was CT last round

    // ==================================================================
    // Lifecycle
    // ==================================================================

    private void CommsLoad()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("HumanBots.schema.json")
                ?? throw new FileNotFoundException("embedded schema.json is missing");
            using var reader = new StreamReader(stream);
            var schema = DialogueSchema.Parse(reader.ReadToEnd());
            var library = new DialogueLibrary(schema);
            library.LoadFolder(Path.Combine(ModuleDirectory, "dialogue"), m => Log($"WARNING {m}"));
            _dialogue = new DialogueEngine(schema, library, new CommHost(this), _rng);
            LoadPlaces();
            Log($"Dialogue: {library.TextCount} texts in {library.EntryCount} entries");
        }
        catch (Exception ex) { Log($"ERROR dialogue engine not available, bots stay quiet: {ex.Message}"); return; }

        On<EventBombDropped>(OnCommBombDropped);
        On<EventBombPickup>(OnCommBombPickup);
        RegisterListener<Listeners.OnMapStart>(map => { _commTimer = null; PlaceNames.UseMap(map); _placeCells.Clear(); }); // STOP_ON_MAPCHANGE already removed it
    }

    private void LoadPlaces()
    {
        try { PlaceNames.Load(File.ReadAllText(Path.Combine(ModuleDirectory, "places.json"))); }
        catch (Exception ex) { Log($"WARNING places.json skipped: {ex.Message}"); }
        // No map yet when the plugin loads with the server: OnMapStart follows.
        if (Server.MapName is { Length: > 0 } map) PlaceNames.UseMap(map);
    }

    // The reset waits for the next round start, so "gg" can still be said after the match ended.
    private void CommsResetMatch() => _commResetPending = true;

    private void CommsForget(int slot)
    {
        _dialogue?.Forget(slot);
        TemperForget(slot);
        _commSides.Remove(slot);
    }

    private void OnCommTick()
    {
        if (_dialogue == null) return;
        if (!IsEnabled) return;
        try
        {
            float now = Server.CurrentTime;
            if (_cr.Active)
            {
                if (_cr.BuyCheckAt > 0f && now >= _cr.BuyCheckAt) { _cr.BuyCheckAt = 0f; CommBuyCheck(); }
                if (_cr.Trades.Count > 0) CommCheckTrades(now);
                if (_cr.BombDropSlot >= 0) CommCheckBombDrop();
            }
            _dialogue.Tick();
        }
        catch (Exception ex) { WarnApi("dialogue tick", -1, ex); }
    }

    // Must run before identities are used for buying: sets the round facts that the plugin and the engine share.
    private void CommsBeginRound(List<CCSPlayerController> bots)
    {
        if (_dialogue == null) return;
        _commTimer ??= AddTimer(CommTickInterval, () => Timed(PerfPart.Dialogue, nameof(OnCommTick), OnCommTick), TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);

        var rules = CommGameRules();
        int played = rules?.TotalRoundsPlayed ?? 0;
        bool restarted = played == 0 && _cr.Number > 1; // mp_restartgame or the end of the warmup
        if (_commResetPending || restarted)
        {
            _commResetPending = false;
            _dialogue.ResetMatch();
            TemperResetMatch();
            Array.Clear(_streaks);
            Array.Clear(_worstDeficit);
            _lastKillPlaces = [new(), new()];
            _commSides.Clear();
        }
        else _lastKillPlaces = _cr.KillPlaces;

        _maxRounds = ReadMaxRounds();
        ReadScores();
        CommDetectSideSwap();
        _cr = new CommRound
        {
            Active = rules?.WarmupPeriod != true,
            Number = played + 1,
            Pistol = CommIsPistolRound(played)
        };

        _dialogue.ChatLevel = _chatLevel;
        _dialogue.AllChatEnabled = _allChatEnabled;
        CallsBeginRound();
        TemperBeginRound();
        foreach (var player in Utilities.GetPlayers())
            if (CommPlaying(player) && player.PawnIsAlive)
                _cr.BuyStart[player.Slot] = (player.UserId, Money(player), ReadLoadout(player).Armor);
        foreach (var bot in bots)
        {
            if (!_identities.TryGetValue(bot.Slot, out var id)) continue;
            _dialogue.Social.Configure(bot.Slot, CommTierOf(id), CommTagsOf(id.Personality), id.Personality.Id == "support_defensive",
                TemperRules.ProfileOf(LevelOf(id)));
            if (ReadLoadout(bot).Primary == "awp") _cr.StartAwp.Add(bot.Slot);
        }
        _dialogue.BeginRound();
    }

    private bool CommIsPistolRound(int roundsPlayed)
    {
        bool halftime = true;
        try { halftime = ConVar<bool>.Find("mp_halftime")?.Value ?? true; } catch { }
        return RoundRules.IsPistolRound(roundsPlayed, ReadMaxRounds(), halftime);
    }

    // First round of a half, not "everybody is broke". A custom start money is a buy round.
    private bool IsPistolRound(double avgMoney) =>
        CommIsPistolRound(CommGameRules()?.TotalRoundsPlayed ?? _roundNo - 1) && avgMoney <= 1000;

    private void CommsFreezeTime(List<CCSPlayerController> tBots, List<CCSPlayerController> ctBots, TeamBuy? tBuy, TeamBuy? ctBuy)
    {
        if (!CommActive) return;
        _cr.BuyIntent[SideT] = tBuy;
        _cr.BuyIntent[SideCt] = ctBuy;
        _cr.BuyCheckAt = Server.CurrentTime + 3.5f; // everybody has bought by then
        if (_cr.Number == 1)
        {
            var greeters = tBots.Count > 0 && (ctBots.Count == 0 || _rng.Next(2) == 0) ? tBots : ctBots;
            if (greeters.Count > 0) Comm(new DialogueRequest("all.greet", greeters == ctBots) { Delay = 0.5f });
        }
        CommPlan(tBots, SideT, _curTTactic, _funT, tBuy);
        CommPlan(ctBots, SideCt, _curCtTactic, _funCt, ctBuy);
        CommFreezeBanter(SideT);
        CommFreezeBanter(SideCt);
        CommFreezeAllChat();
    }

    private void CommsFreezeEnd()
    {
        if (_dialogue == null) return;
        _dialogue.GoLive();
        if (!_cr.Active) return;
        _cr.LiveAt = Server.CurrentTime;
        CommActualBuy();
        Span<Vector3> sum = stackalloc Vector3[2];
        foreach (var u in Snapshot())
        {
            int side = u.IsCt ? SideCt : SideT;
            _cr.Start[side]++;
            sum[side] += u.Pos;
            if (ReadLoadout(u.Ctrl).Primary is not { } gun || !Rifles.Contains(gun)) continue;
            _cr.Rifles[side]++;
            _cr.StartRifle.Add(u.Slot);
        }
        for (int side = 0; side < 2; side++) if (_cr.Start[side] > 0) _cr.Spawn[side] = sum[side] / _cr.Start[side];
    }

    // ==================================================================
    // Freeze time: plans, economy, banter
    // ==================================================================

    // Most strat calls come from the caller. Sometimes a teammate has an idea, and a dead caller cannot be the only voice.
    private int CallerFor(bool isCt)
    {
        int slot = _igl[isCt ? SideCt : SideT];
        return slot >= 0 && CommPlayer(slot) is { IsBot: true } p && p.Team == (isCt ? CsTeam.CounterTerrorist : CsTeam.Terrorist) && _rng.NextDouble() < 0.88 ? slot : -1;
    }

    private static string? PlanSituation(string tactic) => tactic switch
    {
        "Default" => "plan.t.default",
        "Fast_Exec" => "plan.t.fast_exec",
        "Slow_Contact" => "plan.t.slow_contact",
        "Split_Mid" => "plan.t.split_mid",
        "Aggro_Rush" => "plan.t.aggro_rush",
        "Fake_Hit" => "plan.t.fake_hit",
        "Lurk_Split" => "plan.t.lurk_split",
        "Late_Exec" => "plan.t.late_exec",
        "Standard_Hold" => "plan.ct.standard_hold",
        "Passive_Retake" => "plan.ct.passive_retake",
        "Aggro_Info" => "plan.ct.aggro_info",
        "Heavy_Anchor" => "plan.ct.heavy_anchor",
        "Gamble_Stack" => "plan.ct.gamble_stack",
        "Anti_Eco_Long" => "plan.ct.anti_eco_long",
        "Double_Aggro" => "plan.ct.double_aggro",
        _ => null
    };

    // One coherent call per round: either the fun strat, the economy or the tactic, never two that contradict.
    private void CommPlan(List<CCSPlayerController> team, int side, string tactic, string? fun, TeamBuy? buy)
    {
        if (team.Count == 0) return;
        bool isCt = side == SideCt;
        if (fun != null)
        {
            Comm(new DialogueRequest("plan.fun", isCt) { Delay = 0.7f });
            if (PlanSite(isCt) != null) CallSite("plan.t.aggro_rush", 3.2f, _ => true);
            return;
        }
        // A human or IGL order may change the tactic before the line is said.
        bool StillPlan(DialogueRequest _) => (isCt ? _curCtTactic : _curTTactic) == tactic;
        void CallSite(string call, float delay, Func<DialogueRequest, bool> still) => Comm(new DialogueRequest(call, isCt) { SpeakerId = CallerFor(isCt), Delay = delay, StillTrue = still }
            .With(Token.Site, PlanSite(isCt)).With(Token.Alt, PlanFake(isCt) ?? (PlanSite(isCt) is { } s ? OtherSite(s) : null)));

        if (buy is { ShouldEco: true })
        {
            // Poor rounds still need a destination.
            if (!isCt && PlanSituation(tactic) is { } poor) CallSite(poor, 3.0f, StillPlan);
            return;
        }
        if (isCt && _cr.Pistol && _rng.NextDouble() < 0.5) 
        {
            Comm(new DialogueRequest("plan.pistol", isCt) { Delay = 0.7f });
            return;
        }
        if (PlanSituation(tactic) is { } plan) CallSite(plan, 0.7f, StillPlan);

        // The two role calls answer the plan, so they come a moment later.
        if (tactic is not ("Lurk_Split" or "Fake_Hit")) return;
        foreach (var bot in team)
        {
            if (!_round.TryGetValue(bot.Slot, out var st) || st.Pers.IgnoresTeamCalls) continue;
            if (!(tactic == "Lurk_Split" ? st.IsLurkSplit : st.IsDecoy)) continue;
            Comm(new DialogueRequest(tactic == "Lurk_Split" ? "mid.lurk_role" : "mid.decoy_role", isCt) { SpeakerId = bot.Slot, Delay = 2.6f, StillTrue = StillPlan }
                // {site} = where this player goes himself
                .With(Token.Site, tactic == "Lurk_Split" ? PlanSite(isCt) is { } hit ? OtherSite(hit) : null : PlanFake(isCt)).With(Token.Alt, PlanSite(isCt)));
            return;
        }
    }

    private void CommActualBuy()
    {
        if (_cr.Pistol || !CommActive) return;
        List<BuyObservation>[] observed = [new(), new()];
        foreach (var unit in Snapshot())
        {
            if (!_cr.BuyStart.TryGetValue(unit.Slot, out var start) || start.UserId != unit.Ctrl.UserId) continue;
            var have = ReadLoadout(unit.Ctrl);
            observed[unit.IsCt ? SideCt : SideT].Add(new(have.Primary != null,
                have.Primary is { } gun && Rifles.Contains(gun), have.Armor > start.Armor,
                Math.Max(0, start.Money - Money(unit.Ctrl))));
        }

        for (int side = 0; side < 2; side++)
        {
            bool isCt = side == SideCt;
            ActualBuy buy = BuyRules.Classify(observed[side]);
            _cr.Eco[side] = buy == ActualBuy.Save;
            string? situation = buy switch
            {
                ActualBuy.Save => "plan.eco",
                ActualBuy.Force => "plan.force",
                ActualBuy.Full => "plan.full_buy",
                _ => null
            };
            if (situation != null)
                Comm(new DialogueRequest(situation, isCt) { SpeakerId = CallerFor(isCt) });

            if (_cr.BuyIntent[side] is not { ShouldEco: true } intent) continue;
            if (intent.HeroSlot is { } hero && CommLoadout(hero).Primary == "ak47")
                Comm(new DialogueRequest("eco.hero_buy", isCt) { SpeakerId = hero, Who = Who.Alive }
                    .With(Token.Weapon, "ak"));
            if (intent.Override is not (BuyOverride.Eco or BuyOverride.Save) || buy != ActualBuy.Unknown) continue;
            int[] breakers = intent.EcoBreakers.Where(slot => CommLoadout(slot).Primary != null).ToArray();
            if (breakers.Length != 1) continue;
            int breaker = breakers[0];
            var team = GetBots().Where(b => (b.Team == CsTeam.CounterTerrorist) == isCt).Select(b => b.Slot).ToList();
            _dialogue!.Social.TeamLetDown(TemperCause.EcoBroken, breaker, team, 0f);
            Comm(new DialogueRequest("strat.eco_broken", isCt) { AboutId = breaker }
                .With(Token.Weapon, WeaponNames.Short(CommLoadout(breaker).Primary ?? "")));
        }
    }

    private void CommsDrop(CCSPlayerController donor, CCSPlayerController receiver, string gun)
    {
        if (!CommActive) return;
        _dialogue!.Social.Gifted(donor.Slot, receiver.Slot);
        Comm(new DialogueRequest("eco.drop_give", donor.Team == CsTeam.CounterTerrorist)
            { SpeakerId = donor.Slot, AboutId = receiver.Slot, Delay = 1.6f }.With(Token.Weapon, WeaponNames.Short(gun)));
    }

    // Runs once after everybody has bought: what is in the hands counts, not what was planned.
    private void CommBuyCheck()
    {
        if (_dialogue!.Phase != RoundPhase.Freeze) return;
        Span<int> richest = stackalloc int[2];
        CCSPlayerController?[] poorest = new CCSPlayerController?[2];
        foreach (var p in Utilities.GetPlayers())
        {
            if (!CommPlaying(p) || !p.PawnIsAlive) continue;
            int side = p.Team == CsTeam.CounterTerrorist ? SideCt : SideT;
            var have = ReadLoadout(p);
            richest[side] = Math.Max(richest[side], Money(p));
            if (!p.IsBot) continue;
            if (have.Primary == "awp" && !_cr.StartAwp.Contains(p.Slot))
                Comm(new DialogueRequest("eco.awp_buy", side == SideCt) { SpeakerId = p.Slot, Who = Who.Alive }.With(Token.Weapon, "awp"));
            if (have.Primary == null && Money(p) < 2400 && (poorest[side] is not { } old || Money(p) < Money(old))) poorest[side] = p;
        }
        if (_cr.Pistol) return;
        for (int side = 0; side < 2; side++)
        {
            bool isCt = side == SideCt;
            if (poorest[side] is not { } poor) continue;
            int slot = poor.Slot;
            // _cr.Eco is only known at freeze end, this runs before: the buy intent counts here.
            if (_cr.BuyIntent[side] is not { ShouldEco: true } && richest[side] >= 3700) // enough left for a rifle after buying
                Comm(new DialogueRequest("eco.drop_beg", isCt)
                    { SpeakerId = slot, Who = Who.Alive, StillTrue = _ => CommLoadout(slot).Primary == null });
            else if (Money(poor) < 1000)
                Comm(new DialogueRequest("eco.broke", isCt) { SpeakerId = slot, Who = Who.Alive, Delay = 1.5f });
        }
    }

    // Several topics are offered at random times; the engine lets one of them through.
    private void CommFreezeBanter(int side)
    {
        bool isCt = side == SideCt;
        var social = _dialogue!.Social;
        float Later() => Between(2.5, 7.5);

        if (_cr.Number == 1) Comm(new DialogueRequest("social.greet", isCt) { Delay = 1.5f });
        if (_cr.Number == _maxRounds / 2 + 1) Comm(new DialogueRequest("social.halftime", isCt) { Delay = 2.5f });

        Speaker? worst = null, brag = null, down = null;
        var roster = CommRoster();
        foreach (var s in roster)
        {
            if (!s.IsBot || s.IsCt != isCt) continue;
            if (s.Deaths >= 5 && s.Deaths - s.Kills >= 4 && (worst == null || s.Deaths - s.Kills > worst.Deaths - worst.Kills)) worst = s;
            if (s.Kills >= 5 && s.Kills - s.Deaths >= 3 && (s.Tags & Persona.Ego) != 0) brag = s;
            if (social.MoodOf(s.Id) is Mood.Annoyed or Mood.Tilted && (down == null || social.AngerOf(s.Id) > social.AngerOf(down.Id))) down = s;
        }
        if (worst != null) Comm(new DialogueRequest("tilt.bad_stats", isCt) { SpeakerId = worst.Id, Delay = Later() });
        if (brag != null) Comm(new DialogueRequest("tilt.ego_brag", isCt) { SpeakerId = brag.Id, Delay = Later() });
        if (_streaks[side] <= -3)
        {
            Comm(new DialogueRequest("tilt.loss_streak", isCt) { Delay = Later() });
            int own = isCt ? _scoreCt : _scoreT, other = isCt ? _scoreT : _scoreCt;
            if (other - own >= 6 && down != null) Comm(new DialogueRequest("tilt.give_up", isCt) { SpeakerId = down.Id, Delay = Later() });
        }
        if (down != null) Comm(new DialogueRequest("tilt.fed_up", isCt) { SpeakerId = down.Id, Delay = Later() });
        if (down != null) Comm(new DialogueRequest("social.support", isCt) { AboutId = down.Id, Delay = Later() });
        foreach (var a in roster)
        {
            if (!a.IsBot || a.IsCt != isCt) continue;
            foreach (var b in roster)
            {
                if (b.IsCt != isCt || b.Id == a.Id || !social.CanMakeUp(a.Id, b.Id)) continue;
                Comm(new DialogueRequest("social.makeup", isCt) { SpeakerId = a.Id, AboutId = b.Id, Delay = Later() });
                goto jokes; // one pair per round is enough
            }
        }
        jokes:
        if (_cr.Number <= 1) return;
        Comm(new DialogueRequest("social.timeout_joke", isCt) { Delay = Later() });
        Comm(new DialogueRequest("social.running_joke", isCt) { Delay = Later() });
    }

    private void CommFreezeAllChat()
    {
        int half = _maxRounds / 2;
        bool matchPoint = _cr.Number <= _maxRounds && Math.Max(_scoreT, _scoreCt) == half && _scoreT != _scoreCt;
        if (matchPoint) Comm(new DialogueRequest("all.match_point", _rng.Next(2) == 0) { Delay = 3f });
        for (int side = 0; side < 2; side++)
        {
            bool isCt = side == SideCt;
            int own = isCt ? _scoreCt : _scoreT, other = isCt ? _scoreT : _scoreCt;
            if (other - own >= 5) Comm(new DialogueRequest("all.losing_cope", isCt) { Delay = Between(3, 7) });
        }
    }

    // ==================================================================
    // Live round
    // ==================================================================

    // Every 0.4 s from the plugin's monitor. Flags make each call a one-shot.
    private void CommsMonitor(List<Unit> units, float now)
    {
        if (!CommActive || _cr.LiveAt <= 0f || _dialogue!.Phase != RoundPhase.Live) return;
        CommSenses(units, now);
        int t = 0, ct = 0;
        foreach (var u in units)
        {
            if (_cr.Dead.Contains(u.Slot)) continue;
            if (u.IsCt) ct++; else t++;
        }
        CommManCount(SideT, t, ct);
        CommManCount(SideCt, ct, t);

        if (!_cr.Quiet && _cr.Contacts == 0 && !_bombPlanted && now - _cr.LiveAt >= QuietAfter)
        {
            _cr.Quiet = true;
            int seconds = (int)(now - _cr.LiveAt);
            Comm(new DialogueRequest("mid.quiet_round", false) { Who = Who.Alive, StillTrue = _ => _cr.Contacts == 0 }.With(Token.Secs, seconds));
            Comm(new DialogueRequest("mid.quiet_round", true) { Who = Who.Alive, StillTrue = _ => _cr.Contacts == 0 }.With(Token.Secs, seconds));
        }
        if (!_bombPlanted)
        {
            if (!_cr.LowTime && t >= 2 && RoundTimeLeft(now) is > 8f and <= 32f)
            {
                _cr.LowTime = true;
                Comm(new DialogueRequest("mid.low_time", false) { Who = Who.Alive, StillTrue = CommRoundSecs });
            }
            return;
        }
        CommBombClock(units, now, t, ct);
    }

    private bool CommRoundSecs(DialogueRequest r)
    {
        r.With(Token.Secs, (int)RoundTimeLeft(Server.CurrentTime));
        return !_bombPlanted;
    }

    private bool CommBombSecs(DialogueRequest r)
    {
        int left = (int)C4TimeLeft(Server.CurrentTime);
        r.With(Token.Secs, left);
        return _bombPlanted && left > 0;
    }

    private void CommManCount(int side, int own, int foes)
    {
        int diff = own - foes;
        if (own > 0 && foes > 0) _cr.BestAdvantage[side] = Math.Max(_cr.BestAdvantage[side], diff);
        if (_bombPlanted || own < 2 || foes < 1) return;
        bool isCt = side == SideCt;
        if (diff >= 2 && !_cr.AdvantageDone[side] && _cr.Start[side] - _cr.Start[1 - side] < 2)
        {
            _cr.AdvantageDone[side] = true;
            Comm(new DialogueRequest("mid.man_advantage", isCt) { Who = Who.Alive, Delay = 1f, StillTrue = _ => CommAlive(isCt) - CommAlive(!isCt) >= 2 });
        }
        else if (diff <= -2 && !_cr.DisadvantageDone[side] && _cr.Start[1 - side] - _cr.Start[side] < 2)
        {
            _cr.DisadvantageDone[side] = true;
            Comm(new DialogueRequest("mid.man_disadvantage", isCt) { Who = Who.Alive, Delay = 1f, StillTrue = _ => CommAlive(!isCt) - CommAlive(isCt) >= 2 });
        }
    }

    private void CommBombClock(List<Unit> units, float now, int t, int ct)
    {
        float since = now - _bombPlantedAt, left = C4TimeLeft(now);
        if (!_cr.Postplant && t > 0 && ct > 0 && since >= 10f && left > 8f && _dialogue!.SinceContact >= 3f)
        {
            _cr.Postplant = true;
            Comm(new DialogueRequest("bomb.postplant", false)
                { SpeakerId = _cr.ClutchSlot[SideT], Who = Who.Alive, StillTrue = CommBombSecs }.With(Token.Site, _cr.Site));
        }
        if (ct == 0 || (_cr.NoKit && _cr.NoTime)) return;

        // Kits of living teammates are visible on the scoreboard.
        bool kit = false, defusing = false;
        int nearest = -1;
        float best = float.MaxValue;
        foreach (var u in units)
        {
            if (!u.IsCt || _cr.Dead.Contains(u.Slot)) continue;
            kit |= ReadLoadout(u.Ctrl).Defuser;
            defusing |= u.Ctrl.PlayerPawn.Value?.IsDefusing == true;
            float d = _bombPos is { } bomb ? Vector3.Distance(bomb, u.Pos) : 0f;
            if (u.Ctrl.IsBot && d < best) { best = d; nearest = u.Slot; }
        }
        if (nearest < 0) return;
        if (!_cr.NoTime && !defusing && left < (kit ? 5f : 10f) + 0.5f)
        {
            _cr.NoTime = _cr.NoKit = true;
            Comm(new DialogueRequest("bomb.no_time", true) { SpeakerId = nearest, Who = Who.Alive, StillTrue = CommBombSecs });
        }
        else if (!_cr.NoKit && !kit && since >= 3f && left > 12f)
        {
            _cr.NoKit = true;
            Comm(new DialogueRequest("bomb.no_kit", true) { SpeakerId = nearest, Who = Who.Alive, StillTrue = CommBombSecs });
        }
    }

    // A short call by one bot about what it is doing right now.
    private void CommsSelf(CCSPlayerController bot, string situation)
    {
        if (!CommActive || !bot.IsValid) return;
        Comm(new DialogueRequest(situation, bot.Team == CsTeam.CounterTerrorist) { SpeakerId = bot.Slot, Who = Who.Alive });
    }

    // A call for the whole team by a living teammate, usually the IGL.
    private void CommsTeam(bool isCt, string situation, bool withTime)
    {
        if (!CommActive) return;
        Comm(new DialogueRequest(situation, isCt) { Who = Who.Alive, StillTrue = withTime ? CommRoundSecs : null });
    }

    private void CommsAbort(Vector3 deathPos, List<Unit> units)
    {
        if (!CommActive) return;
        Comm(new DialogueRequest("mid.abort_push", false) { Who = Who.Alive, StillTrue = CommRoundSecs }.With(Token.Place, PlaceNameNear(deathPos, units)));
    }

    private void CommsFake(CCSPlayerController bot, string situation)
    {
        if (!CommActive) return;
        _cr.FakeAt[bot.Slot] = Server.CurrentTime;
        Log($"fake R{_roundNo} {situation} by {bot.PlayerName}");
        if (situation == "micro.fake_reload") _cr.BombFakes.Remove(bot.Slot); else _cr.BombFakes.Add(bot.Slot);
        CommsSelf(bot, situation);
    }

    // A real defuse start. "tight" = the clock leaves no room for a fake.
    private void CommsDefuse(CCSPlayerController bot, bool hasKit, bool tight)
    {
        if (!CommActive) return;
        if (!tight && _dialogue!.SinceContact >= 7f && CommAlive(isCt: false) > 0) CommsSelf(bot, "micro.ninja_defuse");
        else Comm(new DialogueRequest("micro.stick_defuse", true) { SpeakerId = bot.Slot, Who = Who.Alive, StillTrue = CommBombSecs });
        if (!hasKit) _cr.NoKit = true; // the defuse itself says it, no second call
    }

    private void CommsRotate(CCSPlayerController bot, string place)
    {
        if (!CommActive || place.Length == 0) return;
        Comm(new DialogueRequest("mid.rotate", bot.Team == CsTeam.CounterTerrorist) { SpeakerId = bot.Slot, Who = Who.Alive }
            .With(Token.Place, place).With(Token.Site, place switch { "A site" => "A", "B site" => "B", _ => _nav.TryGetValue(bot.Slot, out var nav) && nav.Site.Length > 0 ? nav.Site : null }));
    }

    private void CommsSave(CCSPlayerController bot, string gun)
    {
        if (!CommActive) return;
        bool isCt = bot.Team == CsTeam.CounterTerrorist;
        int slot = bot.Slot;
        string weapon = WeaponNames.Short(gun);
        Comm(new DialogueRequest("eco.saving", isCt) { SpeakerId = slot, Who = Who.Alive }.With(Token.Weapon, weapon));
        _dialogue!.Social.TeamLetDown(TemperCause.MateSaved, slot, CommTeamSlots(isCt, deadOnly: true), 2f);
        bool baiter = _identities.TryGetValue(slot, out var id) && (CommTagsOf(id.Personality) & Persona.Baiter) != 0;
        if (baiter || _rng.NextDouble() < 0.4)
            Comm(new DialogueRequest("strat.save_flame", isCt)
                { AboutId = slot, Who = Who.Dead, Delay = 1.5f, StillTrue = _ => !_cr.Dead.Contains(slot) }.With(Token.Weapon, weapon));
    }

    private void CommsBombPlanted(EventBombPlanted @event)
    {
        if (!CommActive) return;
        _cr.Planted = true;
        _cr.BombDown = false;
        string site = _cr.Site = CommSiteOf(@event);
        if (CommAlive(isCt: false) >= 2) Comm(new DialogueRequest("bomb.plant_t", false) { Who = Who.Alive }.With(Token.Site, site));
        // The announcer names no site. Without a CT who can tell, the call is only that the bomb is down.
        int witness = CommPlantWitness(Server.CurrentTime);
        if (CommAlive(isCt: true) >= 2)
            Comm(new DialogueRequest("bomb.retake_ct", true) { SpeakerId = witness, Who = Who.Alive, Unseen = witness < 0 }.With(Token.Site, witness >= 0 ? site : null)
                .With(Token.Place, witness >= 0 && site.Length > 0 ? $"{site} site" : null));
    }

    private static string CommSiteOf(EventBombPlanted @event)
    {
        try
        {
            var target = Utilities.GetEntityFromIndex<CBombTarget>(@event.Site);
            if (target is { IsValid: true } && target.DesignerName == "func_bomb_target") return target.IsBombSiteB ? "B" : "A";
        }
        catch { }
        return PlaceNames.SiteOf(@event.Userid?.PlayerPawn.Value?.LastPlaceName);
    }

    // ---- damage ----

    private void CommsHurt(EventPlayerHurt @event)
    {
        if (!CommActive) return;
        var victim = @event.Userid;
        var attacker = @event.Attacker;
        int dmg = @event.DmgHealth;
        if (!CommPlaying(victim) || !CommPlaying(attacker) || attacker!.Slot == victim!.Slot || dmg <= 0) return;
        bool victimCt = victim.Team == CsTeam.CounterTerrorist;

        if (attacker.Team == victim.Team)
        {
            if (dmg < 5 || @event.Health <= 0) return;
            _dialogue!.Social.TeamDamaged(victim.Slot, attacker.Slot);
            if (victim.IsBot)
                Comm(new DialogueRequest("drama.team_damage", victimCt) { SpeakerId = victim.Slot, AboutId = attacker.Slot }.With(Token.Dmg, dmg));
            else CommSorry(attacker, victim);
            return;
        }

        _dialogue!.Contact();
        _cr.Contacts++;
        CommAdd(_cr.DamageBy, attacker.Slot, dmg);
        CommAdd(_cr.DamageOn, victim.Slot, dmg);
        var pair = (attacker.Slot, victim.Slot);
        _cr.Hits[pair] = _cr.Hits.GetValueOrDefault(pair) + dmg;

        if (@event.Health <= 0) return; // the death call says more
        if (attacker.IsBot && !CommIsGrenade(@event.Weapon)) CommFight(attacker, victim);
        if (victim.IsBot) CommFight(victim, attacker);
    }

    // {place} always means the enemy's position. Whoever does not see him gets no place, only lines without one.
    private void CommFight(CCSPlayerController bot, CCSPlayerController enemy)
    {
        bool isCt = bot.Team == CsTeam.CounterTerrorist;
        int side = isCt ? SideCt : SideT;
        if (CommSees(bot, enemy))
        {
            // The monitor reports every enemy that comes into view. Here only what it did not notice yet.
            var key = (bot.Slot, enemy.Slot);
            bool fresh = Server.CurrentTime - _sightAt.GetValueOrDefault(key, -99f) > SightGap;
            _sightAt[key] = Server.CurrentTime;
            if (fresh) CommSpot(bot, enemy);
            return;
        }
        // An unseen shooter is worth one line, but must not use up the call that names a place.
        if (_cr.ContactUnseen[side]) return;
        _cr.ContactUnseen[side] = true;
        Comm(new DialogueRequest(_cr.Contact[side] ? "info.contact" : "info.first_contact", isCt)
            { SpeakerId = bot.Slot, ContactId = enemy.Slot, Who = Who.Alive, Unseen = true });
    }

    private void CommsBlind(EventPlayerBlind @event)
    {
        if (!CommActive || @event.BlindDuration < 1.25f) return;
        var victim = @event.Userid;
        var thrower = @event.Attacker;
        if (!CommPlaying(victim) || !victim!.PawnIsAlive) return;
        bool isCt = victim.Team == CsTeam.CounterTerrorist;
        if (CommPlaying(thrower) && thrower!.Team == victim.Team && thrower.Slot != victim.Slot)
        {
            _dialogue!.Social.TeamFlashed(victim.Slot, thrower.Slot);
            if (victim.IsBot)
                Comm(new DialogueRequest("drama.team_flash", isCt) { SpeakerId = victim.Slot, AboutId = thrower.Slot }.With(Token.Place, PlaceNameOf(victim)));
            else CommSorry(thrower, victim);
            return;
        }
        if (victim.IsBot)
            Comm(new DialogueRequest("micro.blinded", isCt) { SpeakerId = victim.Slot, Who = Who.Alive }.With(Token.Place, PlaceNameOf(victim)));
    }

    private void CommSorry(CCSPlayerController bot, CCSPlayerController hurt)
    {
        if (bot.IsBot) Comm(new DialogueRequest("social.sorry", bot.Team == CsTeam.CounterTerrorist) { SpeakerId = bot.Slot, AboutId = hurt.Slot });
    }

    // ---- deaths ----

    // Runs before the clutch check, so a death that starts a clutch is already counted.
    private void CommsDeath(EventPlayerDeath @event)
    {
        var victim = @event.Userid;
        if (_dialogue == null || !CommPlaying(victim)) return;
        if (!_cr.Dead.Add(victim!.Slot) || !CommActive) return;
        bool victimCt = victim.Team == CsTeam.CounterTerrorist;
        int side = victimCt ? SideCt : SideT;
        float now = Server.CurrentTime;
        if (_dialogue.Phase != RoundPhase.Live) return;

        _cr.Deaths[side]++;
        if (_cr.Deaths[side] == 3)
            foreach (var u in _cachedUnits) if (u.IsCt == victimCt && !_cr.Dead.Contains(u.Slot)) _cr.LateAlive.Add(u.Slot);

        var killer = @event.Attacker;
        if (!CommPlaying(killer) || killer!.Slot == victim.Slot) return;
        if (killer.Team == victim.Team)
        {
            _dialogue.Social.TeamKilled(victim.Slot, killer.Slot);
            if (victim.IsBot)
                Comm(new DialogueRequest("drama.team_kill", victimCt) { SpeakerId = victim.Slot, AboutId = killer.Slot }
                    .With(Token.Weapon, WeaponNames.Short(@event.Weapon)));
            else CommSorry(killer, victim);
            return;
        }
        CommEnemyKill(@event, killer, victim, victimCt, side, now);
    }

    private void CommEnemyKill(EventPlayerDeath @event, CCSPlayerController killer, CCSPlayerController victim, bool victimCt, int side, float now)
    {
        var social = _dialogue!.Social;
        string weapon = ShortName(@event.Weapon);
        bool knife = WeaponNames.IsKnife(weapon);
        bool pistolOnRifle = Pistols.Contains(weapon) && _cr.StartRifle.Contains(victim.Slot);
        bool firstKill = _cr.Kills++ == 0;
        CommAdd(_cr.KillsBy, killer.Slot, 1);
        int kills = _cr.KillsBy[killer.Slot];
        _cr.EnemyKillsSeen[side]++;
        if (Rifles.Contains(weapon)) _cr.EnemyRifleKillsSeen[side]++;
        if (knife || Pistols.Contains(weapon)) _cr.EnemyPistolKillsSeen[side]++;
        if (CommUnseenKill(@event)) _cr.UnseenKills.Add(victim.Slot);

        social.Kill(killer.Slot, victim.Slot);
        social.Death(victim.Slot, embarrassing: knife || pistolOnRifle);
        bool killerCt = !victimCt;

        // Killer: multi-kill mood, fakes that worked, a short confirm.
        if (kills >= 2 && social.MultiKill(killer.Slot, kills))
        {
            TemperStop(killer.Slot, "mood recovered");
            if (killer.IsBot) Comm(new DialogueRequest("tilt.recovered", killerCt) { SpeakerId = killer.Slot }.With(Token.N, kills));
        }
        if (killer.IsBot)
        {
            if (_cr.FakeAt.TryGetValue(killer.Slot, out float fakeAt) && now - fakeAt <= FakeWindow)
            {
                Comm(new DialogueRequest("micro.fake_worked", killerCt) { SpeakerId = killer.Slot, Delay = 0.6f });
                if (_cr.BombFakes.Contains(killer.Slot))
                    Comm(new DialogueRequest("all.fake_bait", killerCt) { SpeakerId = killer.Slot, EnemyId = victim.Slot });
            }
            bool saw = !CommUnseenKill(@event) && CommSaw(killer, victim);
            Comm(new DialogueRequest("info.kill_confirm", killerCt) { SpeakerId = killer.Slot, ContactId = victim.Slot, Who = Who.Alive, Delay = 0.3f, Unseen = !saw }
                .With(Token.Place, saw ? PlaceNameOf(victim) : null).With(Token.Weapon, saw ? CommVictimWeapon(victim) : null));
        }
        CommPraise(@event, killer, victim, killerCt, kills, firstKill, now);
        CommKillAllChat(@event, killer, victim, killerCt, victimCt, knife, pistolOnRifle, kills, weapon);

        // Victim: own fake went wrong, much damage for nothing, info for the team.
        if (victim.IsBot)
        {
            if (_cr.FakeAt.TryGetValue(victim.Slot, out float fake) && now - fake <= FakeWindow)
                Comm(new DialogueRequest("micro.fake_failed", victimCt) { SpeakerId = victim.Slot, Who = Who.Dead });
            int dealt = _cr.DamageBy.GetValueOrDefault(victim.Slot);
            if (dealt >= 70 && !_cr.KillsBy.ContainsKey(victim.Slot))
            {
                social.Whiff(victim.Slot);
                Comm(new DialogueRequest("tilt.whiff", victimCt) { SpeakerId = victim.Slot, Who = Who.Dead }.With(Token.Dmg, dealt));
            }
        }
        CommPlayedAlone(killer, victim, victimCt, side, now);
    }

    private void CommPraise(EventPlayerDeath @event, CCSPlayerController killer, CCSPlayerController victim, bool isCt, int kills, bool firstKill, float now)
    {
        int slot = killer.Slot;
        int enemies = _cr.Start[isCt ? SideT : SideCt];

        // Trade: the killer of a teammate died within a few seconds.
        int traded = -1;
        for (int i = _cr.Trades.Count - 1; i >= 0; i--)
        {
            var w = _cr.Trades[i];
            if (w.Killer != victim.Slot) continue;
            _cr.Trades.RemoveAt(i);
            if (now - w.At <= TradeTime && w.Victim != slot) { traded = w.Victim; _dialogue!.Social.Traded(w.Victim, slot); }
        }

        if (kills >= 5 && kills >= enemies) Comm(new DialogueRequest("praise.ace", isCt) { AboutId = slot });
        else if (kills is 3 or 4) Comm(new DialogueRequest("praise.multi", isCt) { AboutId = slot }.With(Token.N, kills));
        else if (traded >= 0 && CommPlayer(traded) is { IsBot: true })
            Comm(new DialogueRequest("praise.trade", isCt) { SpeakerId = traded, AboutId = slot, Who = Who.Dead });
        else if (@event.Assistedflash && killer.IsBot && CommPlaying(@event.Assister) && @event.Assister!.Team == killer.Team && @event.Assister.Slot != slot)
        {
            _dialogue!.Social.Helped(slot, @event.Assister.Slot);
            Comm(new DialogueRequest("praise.utility", isCt) { SpeakerId = slot, AboutId = @event.Assister.Slot });
        }
        else if (firstKill) Comm(new DialogueRequest("praise.entry", isCt) { AboutId = slot }.With(Token.Place, PlaceNameOf(killer))); // the teammate, not the enemy
        else if (@event.Headshot) Comm(new DialogueRequest("praise.headshot", isCt) { AboutId = slot }.With(Token.Weapon, WeaponNames.Short(@event.Weapon)));
    }

    private void CommKillAllChat(EventPlayerDeath @event, CCSPlayerController killer, CCSPlayerController victim, bool killerCt, bool victimCt,
        bool knife, bool pistolOnRifle, int kills, string weapon)
    {
        string gun = WeaponNames.Short(weapon);
        if (knife)
        {
            // One of the two starts, the other may answer.
            if (killer.IsBot && (!victim.IsBot || _rng.Next(2) == 0))
                Comm(new DialogueRequest("all.knife_kill", killerCt) { SpeakerId = killer.Slot, EnemyId = victim.Slot });
            else if (victim.IsBot) Comm(new DialogueRequest("all.knifed", victimCt) { SpeakerId = victim.Slot, EnemyId = killer.Slot });
            return;
        }
        if (killer.IsBot && kills >= 5 && kills >= _cr.Start[victimCt ? SideCt : SideT])
            Comm(new DialogueRequest("all.ace_brag", killerCt) { SpeakerId = killer.Slot });
        if (!victim.IsBot) return;

        var social = _dialogue!.Social;
        int lost = social.KillsOn(killer.Slot, victim.Slot), won = social.KillsOn(victim.Slot, killer.Slot);
        if (pistolOnRifle)
            Comm(new DialogueRequest("all.pistol_vs_rifle", victimCt) { SpeakerId = victim.Slot, EnemyId = killer.Slot, Who = Who.Dead }.With(Token.Weapon, gun));
        else if (lost + won >= 4 && lost >= 2)
            Comm(new DialogueRequest("all.rivalry", victimCt) { SpeakerId = victim.Slot, EnemyId = killer.Slot, Who = Who.Dead }.With(Token.N, lost + won));
        else if (@event.Headshot || Rifles.Contains(weapon))
        {
            bool salty = social.MoodOf(victim.Slot) is Mood.Annoyed or Mood.Tilted
                || (_identities.TryGetValue(victim.Slot, out var id) && id.Personality.IsEgo);
            Comm(new DialogueRequest(salty ? "all.salty_death" : "all.ns", victimCt) { SpeakerId = victim.Slot, EnemyId = killer.Slot, Who = Who.Dead }
                .With(Token.Weapon, gun).With(Token.Place, !CommUnseenKill(@event) && CommSaw(victim, killer) ? PlaceNameOf(killer) : null));
        }
    }

    // Blame for deaths far away from everybody, and the start of the "nobody traded me" clock.
    private void CommPlayedAlone(CCSPlayerController killer, CCSPlayerController victim, bool victimCt, int side, float now)
    {
        if (PositionOf(victim) is not { } pos) return;
        int nearest = -1, mates = 0;
        float best = float.MaxValue;
        foreach (var u in _cachedUnits)
        {
            if (u.IsCt != victimCt || _cr.Dead.Contains(u.Slot)) continue;
            mates++;
            float d = Vector3.Distance(u.Pos, pos);
            if (d < best) { best = d; nearest = u.Slot; }
        }
        if (mates == 0) return;
        _cr.Trades.Add(new TradeWatch(victim.Slot, killer.Slot, best <= TradeRange ? nearest : -1, now));
        _round.TryGetValue(victim.Slot, out var st);
        if (mates >= 2) TemperDiedAlone(victim, best, st);
        if (mates < 2 || best < SoloPushRange || now - _cr.LiveAt > SoloPushTime) return;

        if (st is { IsLurkSplit: true }) return; // that was his job
        // A CT anchor far from the others is normal; only somebody caught in the enemy half pushed alone.
        if (victimCt && (_cr.Spawn[SideCt] is not { } home || _cr.Spawn[SideT] is not { } away
            || Vector3.Distance(pos, away) >= Vector3.Distance(pos, home))) return;
        bool ignored = (st is { Pers.IgnoresTeamCalls: true } || HasTemperAct(victim.Slot, TemperAct.SoloPush)) && _cr.PlanCaller[side] >= 0;
        if (ignored) _dialogue!.Social.CallIgnored(_cr.PlanCaller[side], victim.Slot);
        else _dialogue!.Social.TeamLetDown(TemperCause.PushedAlone, victim.Slot, CommTeamSlots(victimCt), 0f);
        Comm(new DialogueRequest(ignored ? "strat.ignored_plan" : "strat.solo_push", victimCt) { AboutId = victim.Slot }
            .With(Token.Place, PlaceNameOf(victim)));
    }

    private void CommCheckTrades(float now)
    {
        for (int i = _cr.Trades.Count - 1; i >= 0; i--)
        {
            var w = _cr.Trades[i];
            if (now - w.At < TradeTime) continue;
            _cr.Trades.RemoveAt(i);
            // Only a teammate who was close, is still alive and did not even hit the killer gets blamed.
            if (w.Mate < 0 || _cr.Dead.Contains(w.Mate) || _cr.Dead.Contains(w.Killer) || _cr.Hits.ContainsKey((w.Mate, w.Killer))) continue;
            if (CommPlayer(w.Victim) is not { } victim || CommPlayer(w.Mate) is not { } mate || mate.Team != victim.Team) continue;
            CommAdd(_cr.Untraded, w.Mate, 1);
            _dialogue!.Social.LetDown(w.Victim, w.Mate);
            if (!victim.IsBot) { CommSorry(mate, victim); continue; }
            bool isCt = victim.Team == CsTeam.CounterTerrorist;
            // Two dead teammates next to him without a single hit from him is baiting.
            bool bait = _cr.Untraded[w.Mate] >= 2 && !_cr.DamageBy.ContainsKey(w.Mate);
            Comm(new DialogueRequest(bait ? "strat.bait" : "strat.no_trade", isCt) { SpeakerId = w.Victim, AboutId = w.Mate, Who = Who.Dead }
                .With(Token.Place, PlaceNameOf(victim)));
        }
    }

    // ---- death info and clutch, called from HandleDeathCommsAndClutch ----

    private void CommsDeathInfo(CCSPlayerController victim, CCSPlayerController? killer, string weapon, bool wallOrSmoke)
    {
        if (!CommActive || !victim.IsBot || !CommPlaying(killer) || killer!.Team == victim.Team) return;
        bool isCt = victim.Team == CsTeam.CounterTerrorist;
        int side = isCt ? SideCt : SideT;
        string gun = ShortName(weapon);
        if (CommIsGrenade(gun)) return; // nobody was seen
        bool seen = !wallOrSmoke && CommSaw(victim, killer);
        string place = seen ? PlaceNameOf(killer) : ""; // a place nobody saw is neither said nor remembered
        bool again = place.Length > 0 && _lastKillPlaces[side].Contains(place);
        if (place.Length > 0) _cr.KillPlaces[side].Add(place);

        int slot = killer.Slot;
        bool awp = gun == "awp";
        var req = new DialogueRequest(awp ? "info.death_awp" : CommKnownHp(victim.Slot, isCt, slot) is > 0 and <= 40 && _cr.Hits.GetValueOrDefault((victim.Slot, slot)) >= 40
            ? "info.lit" : "info.death", isCt)
        {
            SpeakerId = victim.Slot, ContactId = slot, SamePlaceAgain = again, Unseen = !seen,
            StillTrue = _ => !_cr.Dead.Contains(slot)
        };
        CommDamageTokens(req.With(Token.Place, place).With(Token.Weapon, awp ? null : WeaponNames.Short(gun)), victim.Slot, isCt, slot);
        Comm(req);
    }

    // HP is what the speaker knows, never the true health.
    private void CommDamageTokens(DialogueRequest req, int victim, bool victimCt, int enemy)
    {
        int own = _cr.Hits.GetValueOrDefault((victim, enemy)), hp = CommKnownHp(victim, victimCt, enemy);
        if (own >= 10) req.With(Token.Dmg, own);
        if (hp is > 0 and <= 80) req.With(Token.Hp, hp);
    }

    private void CommsClutch(CCSPlayerController victim, CCSPlayerController? killer, CCSPlayerController solo, int foes, bool wallOrSmoke)
    {
        if (!CommActive) return;
        bool isCt = victim.Team == CsTeam.CounterTerrorist;
        int side = isCt ? SideCt : SideT;
        int soloSlot = solo.Slot;
        _cr.ClutchSlot[side] = soloSlot;
        _cr.ClutchFoes[side] = foes;
        _dialogue!.EnterClutch(isCt, soloSlot);

        bool SameFight(DialogueRequest _) => !_cr.Dead.Contains(soloSlot) && CommAlive(!isCt) == foes;
        // Only the one who just died knows where and how hurt the last enemy was.
        bool knows = victim.IsBot && CommPlaying(killer) && killer!.Team != victim.Team && !_cr.Dead.Contains(killer.Slot);
        bool seen = knows && !wallOrSmoke && CommSaw(victim, killer!);
        var enter = new DialogueRequest("clutch.enter", isCt)
        {
            SpeakerId = victim.IsBot ? victim.Slot : -1, ContactId = knows ? killer!.Slot : -1, Who = Who.Dead, AboutId = soloSlot,
            StillTrue = SameFight, Unseen = !seen
        }.With(Token.N, foes);
        if (knows)
        {
            enter.With(Token.Place, seen ? PlaceNameOf(killer) : null);
            CommDamageTokens(enter, victim.Slot, isCt, killer!.Slot);
        }
        Comm(enter);
        if (solo.IsBot) Comm(new DialogueRequest("clutch.solo_plan", isCt) { SpeakerId = soloSlot, Who = Who.Alive, Delay = 2.4f, StillTrue = SameFight }.With(Token.N, foes));
        Comm(new DialogueRequest("clutch.backseat", isCt)
            { Who = Who.Dead, AboutId = soloSlot, Delay = Between(5, 9), StillTrue = _ => !_cr.Dead.Contains(soloSlot) }.With(Token.N, foes));
    }

    // ---- dropped bomb ----

    private HookResult OnCommBombDropped(EventBombDropped @event, GameEventInfo info)
    {
        // Decided on the next tick: the drop can arrive before the death of the carrier.
        if (CommActive && CommPlaying(@event.Userid)) _cr.BombDropSlot = @event.Userid!.Slot;
        return HookResult.Continue;
    }

    private HookResult OnCommBombPickup(EventBombPickup @event, GameEventInfo info)
    {
        _cr.BombDown = false;
        _cr.BombDropSlot = -1;
        return HookResult.Continue;
    }

    private void CommCheckBombDrop()
    {
        int slot = _cr.BombDropSlot;
        _cr.BombDropSlot = -1;
        if (!_cr.Dead.Contains(slot) || _bombPlanted || CommPlayer(slot) is not { } carrier) return; // thrown to a teammate
        _cr.BombDown = true;
        string place = PlaceNameOf(carrier);
        if (CommAlive(isCt: false) >= 2)
            Comm(new DialogueRequest("info.bomb_seen_down", false) { SpeakerId = carrier.IsBot ? slot : -1, StillTrue = _ => _cr.BombDown }.With(Token.Place, place));
        // On the other side only the one who shot the carrier has seen it fall.
        foreach (var w in _cr.Trades)
        {
            if (w.Victim != slot || _cr.UnseenKills.Contains(slot) || CommPlayer(w.Killer) is not { IsBot: true } || CommAlive(isCt: true) < 2) continue;
            Comm(new DialogueRequest("info.bomb_seen_down", true) { SpeakerId = w.Killer, Who = Who.Alive, StillTrue = _ => _cr.BombDown }.With(Token.Place, place));
            return;
        }
    }

    // ==================================================================
    // Round end and match end
    // ==================================================================

    // Must run before EndRoundControl, which clears the round state.
    private void CommsRoundEnd(int winner)
    {
        if (_dialogue == null) return;
        _dialogue.EndRound();
        if (_cr.Active && _cr.LiveAt > 0f) { LogComms(); LogTemper(); }
        if (winner is not (2 or 3) || !_cr.Active) return;
        int won = winner == 3 ? SideCt : SideT, lost = 1 - won;
        if (won == SideCt) _scoreCt++; else _scoreT++;
        _streaks[won] = Math.Max(1, _streaks[won] + 1);
        _streaks[lost] = Math.Min(-1, _streaks[lost] - 1);
        _worstDeficit[won] = Math.Max(_worstDeficit[won], CommDeficit(won) + 1);
        _worstDeficit[lost] = Math.Max(_worstDeficit[lost], CommDeficit(lost));

        var social = _dialogue.Social;
        var roster = CommRoster();
        foreach (var s in roster)
            if (s.IsBot) social.RoundEnded(s.Id, s.IsCt == (won == SideCt), _cr.KillsBy.GetValueOrDefault(s.Id));
        if (_cr.ClutchSlot[won] >= 0) social.ClutchWon(_cr.ClutchSlot[won]);
        if (!CommActive) return;

        if (_cr.Number == _maxRounds / 2)
        {
            Comm(new DialogueRequest("all.halftime", _rng.Next(2) == 0));
            Comm(new DialogueRequest("social.halftime", won == SideCt) { Delay = 1f });
            Comm(new DialogueRequest("social.halftime", lost == SideCt) { Delay = 1f });
        }
        CommWinners(won);
        CommLosers(lost, roster);
    }

    private int CommDeficit(int side) => side == SideCt ? _scoreT - _scoreCt : _scoreCt - _scoreT;

    private void CommWinners(int side)
    {
        bool isCt = side == SideCt;
        int clutcher = _cr.ClutchSlot[side], foes = _cr.ClutchFoes[side];
        if (clutcher >= 0 && CommPlayer(clutcher) is { } hero)
        {
            Comm(new DialogueRequest("clutch.won", isCt) { AboutId = clutcher }.With(Token.N, foes));
            if (hero.IsBot && foes >= 2) Comm(new DialogueRequest("all.clutch_brag", isCt) { SpeakerId = clutcher }.With(Token.N, foes));
        }
        else if (_cr.Start[side] >= 4 && _cr.Deaths[side] == 0) Comm(new DialogueRequest("round.won_flawless", isCt));
        // Own guns are known, the enemy rifles were seen in the killfeed.
        else if (_cr.Eco[side] && _cr.Rifles[side] <= 1 && _cr.EnemyRifleKillsSeen[side] >= 1) Comm(new DialogueRequest("round.won_eco", isCt));
        else if (CommDeficit(side) >= 3 && _streaks[side] >= 2) Comm(new DialogueRequest("round.comeback_hope", isCt));
        else Comm(new DialogueRequest("round.won", isCt));

        if (_worstDeficit[side] >= 4 && CommDeficit(side) <= 0) Comm(new DialogueRequest("all.comeback", isCt) { Delay = 1f });
        else if (_streaks[side] >= 4) Comm(new DialogueRequest("all.streak_brag", isCt) { Delay = 1f });
    }

    private void CommLosers(int side, IReadOnlyList<Speaker> roster)
    {
        bool isCt = side == SideCt;
        int clutcher = _cr.ClutchSlot[side], foesLeft = CommAlive(!isCt);
        if (clutcher >= 0 && CommPlayer(clutcher) != null)
        {
            int hp = foesLeft == 1 ? CommLastEnemyHp(!isCt, clutcher) : 100;
            if (hp is > 0 and <= 30) Comm(new DialogueRequest("clutch.lost_close", isCt) { AboutId = clutcher }.With(Token.N, _cr.ClutchFoes[side]).With(Token.Hp, hp));
            else Comm(new DialogueRequest("clutch.lost", isCt) { AboutId = clutcher }.With(Token.N, _cr.ClutchFoes[side]));
        }
        else if (_cr.BestAdvantage[side] >= 2) Comm(new DialogueRequest("round.throwing", isCt).With(Token.N, _cr.BestAdvantage[side]));
        else if (!_cr.Eco[side] && !_cr.Pistol && _cr.Rifles[side] >= 3 && RoundRules.LooksLikeEco(_cr.EnemyKillsSeen[side], _cr.EnemyPistolKillsSeen[side]))
            Comm(new DialogueRequest("round.lost_eco_to", isCt));
        else if (foesLeft == 1) Comm(new DialogueRequest("round.lost_close", isCt));
        else Comm(new DialogueRequest("round.lost", isCt));

        // Blame comes after the first reaction. The engine lets one of these through at most.
        TemperLosers(side, isCt, roster);
        var teamSlots = roster.Where(s => s.IsCt == isCt).Select(s => s.Id).ToList();
        if (_cr.Dissenter[side] >= 0 && _cr.PlanCaller[side] >= 0)
            Comm(new DialogueRequest("strat.told_you", isCt) { SpeakerId = _cr.Dissenter[side], AboutId = _cr.PlanCaller[side], Delay = 1.2f });
        foreach (var s in roster)
        {
            if (s.IsCt != isCt || _cr.DamageBy.ContainsKey(s.Id) || _cr.Start[side] < 4) continue;
            bool alive = !_cr.Dead.Contains(s.Id);
            _round.TryGetValue(s.Id, out var st);
            if (!isCt && _cr.LateAlive.Contains(s.Id) && (st is { IsLurkSplit: true } || (s.Tags & Persona.Lurker) != 0 && s.IsBot))
            {
                _dialogue!.Social.TeamLetDown(TemperCause.LateLurk, s.Id, teamSlots, 2f);
                Comm(new DialogueRequest("strat.lurk_late", false) { AboutId = s.Id, Delay = 1.4f });
            }
            else if (alive && _cr.Deaths[side] >= _cr.Start[side] - 1 && st is not { Hold: HoldKind.Save }
                && RoundRules.Baited(damaged: false, _cr.Untraded.GetValueOrDefault(s.Id), s.Id == clutcher))
            {
                _dialogue!.Social.TeamLetDown(TemperCause.Baited, s.Id, teamSlots, 3f);
                Comm(new DialogueRequest("strat.bait", isCt) { AboutId = s.Id, Delay = 1.4f });
            }
        }
    }

    private int CommLastEnemyHp(bool enemyCt, int clutcher)
    {
        foreach (var p in Utilities.GetPlayers())
            if (CommPlaying(p) && p.Team == CsTeam.CounterTerrorist == enemyCt && p.PawnIsAlive && !_cr.Dead.Contains(p.Slot)) return CommKnownHp(clutcher, !enemyCt, p.Slot);
        return 100;
    }

    private void CommsMatchEnd()
    {
        if (!CommActive || _scoreT == _scoreCt) return;
        bool ctWon = _scoreCt > _scoreT;
        Comm(new DialogueRequest("all.gg_win", ctWon));
        Comm(new DialogueRequest("all.gg_loss", !ctWon) { Delay = 1f });
    }

    // ==================================================================
    // Output
    // ==================================================================

    private void CommSay(in SaidLine line)
    {
        if (CommPlayer(line.Speaker.Id) is not { } bot) return;
        if (line.AllChat)
        {
            SendAllChat(bot, line);
            Log($"allchat [{bot.Team}] {bot.PlayerName}: {line.Text} #{line.Situation}");
        }
        else
        {
            if (_chatLevel > 0)
            {
                SendTeamChat(bot, line);
                Log($"chat [{bot.Team}] {bot.PlayerName}: {line.Text} #{line.Situation}");
            }
            if (!SpeakLine(bot, line) && line.Voice.Length > 0 && Enum.TryParse(line.Voice, out VoiceCue cue)) PlayTeamVoice(bot, cue, line.MayBreakSilence);
        }

        int side = line.Speaker.IsCt ? SideCt : SideT;
        if (!line.AllChat) { CommPassOn(line); NoteTemperLine(line); }
        if (line.Turn == 0 && !line.Speaker.IsCt && line.Situation.StartsWith("plan.t.", StringComparison.Ordinal)) _plans[0].Announced = true;
        else if (line.Situation == "plan.disagree") _cr.Dissenter[side] = line.Speaker.Id;
        else if (line.Turn == 0 && (line.Situation.StartsWith("plan.t.", StringComparison.Ordinal) || line.Situation.StartsWith("plan.ct.", StringComparison.Ordinal)))
            _cr.PlanCaller[side] = line.Speaker.Id;
        else if (line.Situation == "strat.eco_broken" && line.Turn == 0) _dialogue!.Social.CallIgnored(line.Speaker.Id, line.AboutId);
    }

    // The only two places where chat text leaves the plugin. The template is expanded per recipient as the last step.
    private void SendTeamChat(CCSPlayerController bot, in SaidLine line)
    {
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || p.IsBot || p.IsHLTV || p.Team != bot.Team) continue;
            p.PrintToChat($" {ChatColors.Grey}(team) {ChatColors.Default}{bot.PlayerName}: {ChatTextFor(p, line)}");
        }
    }

    private void SendAllChat(CCSPlayerController bot, in SaidLine line)
    {
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || p.IsBot || p.IsHLTV) continue;
            p.PrintToChat($" {ChatColors.Default}{bot.PlayerName}: {ChatTextFor(p, line)}");
        }
    }

    // Pack lines are looked up by their template. Answers to human orders arrive as finished text and are matched instead.
    private string ChatTextFor(CCSPlayerController recipient, in SaidLine line) =>
        Localize(recipient, line.Template, line.Situation == "raw" && line.Tokens.Count == 0 ? null : line.Tokens);

    // Free text for other plugin parts (answers to human orders). Same silence and budgets as everything else.
    private bool TeamChat(CCSPlayerController bot, string message, ChatPriority priority = ChatPriority.Normal, bool allowInClutch = false, VoiceCue cue = VoiceCue.None) =>
        TeamChat(bot, message, null, priority, allowInClutch, cue);

    private bool TeamChat(CCSPlayerController bot, string template, IReadOnlyDictionary<string, string>? tokens, ChatPriority priority, bool allowInClutch = false, VoiceCue cue = VoiceCue.None)
    {
        if (_dialogue == null || string.IsNullOrWhiteSpace(template) || !bot.IsValid) return false;
        var cls = priority switch { ChatPriority.Low => DialogueClass.Micro, ChatPriority.Normal => DialogueClass.Plan, _ => DialogueClass.Info };
        return _dialogue.SayRaw(bot.Slot, template, tokens, cls, allChat: false, allowInClutch, cue == VoiceCue.None ? "" : cue.ToString(),
            force: priority == ChatPriority.ClutchHandoff, answer: priority == ChatPriority.High); // High = answers and orders, never counted against the rank
    }

    private bool AllChat(CCSPlayerController bot, string template, IReadOnlyDictionary<string, string>? tokens = null, bool force = false) =>
        _dialogue != null && !string.IsNullOrWhiteSpace(template) && bot.IsValid
        && _dialogue.SayRaw(bot.Slot, template, tokens, DialogueClass.Social, allChat: true, mayBreakSilence: false, "", force);

    // A call for the whole team: the IGL speaks if possible, otherwise the most vocal teammate.
    private void TeamCall(IEnumerable<CCSPlayerController> team, string message, ChatPriority priority = ChatPriority.Normal, VoiceCue cue = VoiceCue.None)
    {
        var speakers = team
            .Where(b => b.IsValid && _identities.TryGetValue(b.Slot, out var id) && !id.Personality.IgnoresTeamCalls)
            .OrderBy(b => _identities[b.Slot].Personality.Id == "igl_captain" ? 0 : 1)
            .ThenByDescending(b => _identities[b.Slot].Personality.CommChattiness);
        foreach (var bot in speakers)
            if (TeamChat(bot, message, priority, cue: cue)) return;
    }

    // ==================================================================
    // Helpers
    // ==================================================================

    // Calls carry information, so they are also made when chat and voices are switched off for the players.
    private bool CommActive => _dialogue != null && _cr.Active && IsEnabled;

    // True = the line is waiting or was said.
    private bool Comm(DialogueRequest req)
    {
        if (!CommActive) return false;
        _dialogue!.SetPlanCalled(req.IsCt, PlanOf(req.IsCt).Called); // an order may have started a plan meanwhile
        return _dialogue.Raise(req);
    }

    // A personality that tilts after a losing streak (personalities.json). Pros stay composed.
    private bool IsTilted(BotIdentity id) => LevelOf(id) != InfoLevel.Pro && id.Personality.TiltAfterLosses > 0 && id.LossStreak >= id.Personality.TiltAfterLosses;

    private double EcoPenalty(int slot, BotIdentity id) => Math.Max(IsTilted(id) ? 0.30 : 0.0, -CommMood(slot).EcoDiscipline / 100.0);

    // Bounded influence of the mood on aggression, teamwork and eco discipline (max 8 points, 0 for pro).
    private MoodModifiers CommMood(int slot) => _dialogue?.Social.ModifiersOf(slot) ?? default;

    private static bool CommPlaying(CCSPlayerController? p) =>
        p != null && p.IsValid && !p.IsHLTV && p.Team is CsTeam.Terrorist or CsTeam.CounterTerrorist;

    private static CCSPlayerController? CommPlayer(int slot)
    {
        if (slot < 0) return null;
        var p = Utilities.GetPlayerFromSlot(slot);
        return CommPlaying(p) ? p : null;
    }

    private static Loadout CommLoadout(int slot) => CommPlayer(slot) is { } p ? ReadLoadout(p) : default;

    private static bool CommHasWeapon(CCSPlayerController p, string name)
    {
        var weapons = p.PlayerPawn.Value?.WeaponServices?.MyWeapons;
        if (weapons == null) return false;
        foreach (var handle in weapons)
            if (handle.Value is { IsValid: true } w && ShortName(w.DesignerName) == name) return true;
        return false;
    }

    private (bool Kit, bool Utility) CommGearOf(Speaker s)
    {
        if (!s.IsBot || CommPlayer(s.Id) is not { PawnIsAlive: true } p) return default;
        bool utility = false;
        if (p.PlayerPawn.Value?.WeaponServices?.MyWeapons is { } weapons)
            foreach (var handle in weapons)
                if (handle.Value is { IsValid: true } w && CommIsGrenade(ShortName(w.DesignerName))) { utility = true; break; }
        return (ReadLoadout(p).Defuser, utility);
    }

    // What the dead enemy carried is visible on the ground; only used as flavour for the kill confirm.
    private string? CommVictimWeapon(CCSPlayerController victim) => _cr.StartAwp.Contains(victim.Slot) ? "awp" : null;

    private static void CommAdd(Dictionary<int, int> map, int key, int value) => map[key] = map.GetValueOrDefault(key) + value;

    private static bool CommIsGrenade(string weapon) =>
        weapon.Contains("grenade", StringComparison.Ordinal) || weapon is "inferno" or "molotov" or "flashbang" or "decoy" or "planted_c4";

    // Spotted state = what the radar of this player's team shows.
    private bool CommSees(CCSPlayerController viewer, CCSPlayerController enemy)
    {
        try
        {
            var pawn = enemy.PlayerPawn.Value;
            if (pawn == null || !pawn.IsValid) return false;
            var mask = pawn.EntitySpottedState.SpottedByMask;
            int word = viewer.Slot / 32;
            if (word < mask.Length && (mask[word] & (1u << (viewer.Slot % 32))) != 0 && this.ConfirmedSight(viewer, enemy)) return true;
            // The radar mask lags behind. What the bot itself is looking at counts as well.
            var brain = viewer.IsBot ? viewer.PlayerPawn.Value?.Bot : null;
            return brain is { IsEnemyVisible: true } && brain.Enemy.Value?.Index == pawn.Index && this.ConfirmedSight(viewer, enemy);
        }
        catch { return false; }
    }

    // Through a wall or smoke, or by a grenade: neither of the two saw the other one.
    private static bool CommUnseenKill(EventPlayerDeath @event) => @event.Thrusmoke || @event.Penetrated > 0 || CommIsGrenade(ShortName(@event.Weapon));

    private int CommAlive(bool isCt)
    {
        int n = 0;
        foreach (var p in Utilities.GetPlayers())
            if (CommPlaying(p) && p.Team == CsTeam.CounterTerrorist == isCt && p.PawnIsAlive && !_cr.Dead.Contains(p.Slot)) n++;
        return n;
    }

    private DialogueTier CommTierOf(BotIdentity id) => (DialogueTier)(int)TierOf(RankOf(id).Elo);

    private static Persona CommTagsOf(PersonalitySpec p) => Personas.From(p.Id, p.Role, p.Style, p.Temperament, p.IsEgo);

    private List<Speaker> CommRoster()
    {
        var list = new List<Speaker>(12);
        foreach (var p in Utilities.GetPlayers())
        {
            if (!CommPlaying(p) || p.UserId is not { } userId) continue;
            _identities.TryGetValue(p.Slot, out var id);
            var stats = p.ActionTrackingServices?.MatchStats; // the scoreboard, so "0-5" is always right
            list.Add(new Speaker
            {
                Id = p.Slot,
                UserId = userId,
                Name = CommName(p.PlayerName),
                IsCt = p.Team == CsTeam.CounterTerrorist,
                IsBot = p.IsBot && !p.HasBeenControlledByPlayerThisRound,
                Tier = id != null ? CommTierOf(id) : DialogueTier.Mid,
                Level = id != null ? LevelOf(id) : InfoLevel.Basic,
                Tags = (id != null ? CommTagsOf(id.Personality) : Persona.Team) | (p.Slot == _igl[0] || p.Slot == _igl[1] ? Persona.Igl : 0),
                Chattiness = id?.Personality.CommChattiness ?? 1.0,
                Kills = stats?.Kills ?? 0,
                Deaths = stats?.Deaths ?? 0
            });
        }
        return list;
    }

    // Colour codes and line breaks in a player name must not end up in a chat line.
    private static string CommName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        foreach (char c in name)
            if (char.IsControl(c)) return new string(name.Where(x => !char.IsControl(x)).ToArray()).Trim();
        return name.Trim();
    }

    private SpeakerState CommStateOf(Speaker s)
    {
        var p = CommPlayer(s.Id);
        if (p == null || p.UserId != s.UserId || p.Team == CsTeam.CounterTerrorist != s.IsCt) return SpeakerState.Gone;
        if (s.IsBot && p.HasBeenControlledByPlayerThisRound) return SpeakerState.Gone;
        return p.PawnIsAlive && !_cr.Dead.Contains(s.Id) ? SpeakerState.Alive : SpeakerState.Dead;
    }

    private MatchView CommMatchView()
    {
        bool awpT = false, awpCt = false;
        foreach (var p in Utilities.GetPlayers())
        {
            if (!CommPlaying(p) || !p.PawnIsAlive || !CommHasWeapon(p, "awp")) continue;
            if (p.Team == CsTeam.CounterTerrorist) awpCt = true; else awpT = true;
        }
        return new MatchView(_scoreT, _scoreCt, _cr.Number, _maxRounds, _streaks[SideT], _streaks[SideCt], _cr.Planted, _cr.Pistol, awpT, awpCt);
    }

    // The same players on the other side: streaks, cooldowns and deficits move with them.
    private void CommDetectSideSwap()
    {
        int changed = 0, same = 0;
        foreach (var p in Utilities.GetPlayers())
        {
            if (!CommPlaying(p)) continue;
            bool isCt = p.Team == CsTeam.CounterTerrorist;
            if (_commSides.TryGetValue(p.Slot, out bool before)) { if (before == isCt) same++; else changed++; }
            _commSides[p.Slot] = isCt;
        }
        if (changed <= same) return;
        _dialogue!.SwapSides();
        (_streaks[0], _streaks[1]) = (_streaks[1], _streaks[0]);
        (_worstDeficit[0], _worstDeficit[1]) = (_worstDeficit[1], _worstDeficit[0]);
        _lastKillPlaces = [new(), new()];
    }

    private static CCSGameRules? CommGameRules()
    {
        try
        {
            foreach (var proxy in Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules"))
                if (proxy.IsValid) return proxy.GameRules;
        }
        catch { }
        return null;
    }

    private void ReadScores()
    {
        try
        {
            foreach (var team in Utilities.FindAllEntitiesByDesignerName<CCSTeam>("cs_team_manager"))
            {
                if (team.TeamNum == (byte)CsTeam.Terrorist) _scoreT = team.Score;
                else if (team.TeamNum == (byte)CsTeam.CounterTerrorist) _scoreCt = team.Score;
            }
        }
        catch (Exception ex) { WarnApi("read scores", -1, ex); }
    }

    private static int ReadMaxRounds()
    {
        try
        {
            int n = ConVar<int>.Find("mp_maxrounds")?.Value ?? 24;
            return n > 0 ? n : 24;
        }
        catch { return 24; }
    }
}
