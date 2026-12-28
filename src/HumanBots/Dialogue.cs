using System.Text;

namespace HumanBots;

// Dialogue engine: selection, match memory, exchanges and pacing. Pure C#, no game access, so the whole
// thing runs in the offline tests and in the match simulator. Game wiring: HumanBots.Comms.cs.

public enum SpeakerState { Gone, Alive, Dead }
public enum Who { Any, Alive, Dead }

// Snapshot of one player. Humans are part of the roster (they can be talked about) but never speak.
public sealed class Speaker
{
    public required int Id { get; init; }       // slot
    public required int UserId { get; init; }
    public required string Name { get; init; }
    public required bool IsCt { get; init; }
    public required bool IsBot { get; init; }
    public DialogueTier Tier { get; init; } = DialogueTier.Mid;   // how the player sounds
    public InfoLevel Level { get; init; } = InfoLevel.Basic;      // how much the player passes on, see CommsRules.cs
    public Persona Tags { get; init; } = Persona.Team;
    public double Chattiness { get; init; } = 1.0;
    public int Kills { get; init; }
    public int Deaths { get; init; }
}

// Round = number of the current round (1 = first). Streaks: positive = wins, negative = losses.
public readonly record struct MatchView(int ScoreT, int ScoreCt, int Round, int MaxRounds, int StreakT, int StreakCt,
    bool BombPlanted, bool PistolRound, bool AwpT, bool AwpCt);

// Text is the finished English line. Template ("{place}, lit {dmg}") and Tokens are what it was made of, so the
// output can expand a translated template per recipient. The length limit was checked on the English text.
public readonly record struct SaidLine(Speaker Speaker, string Situation, DialogueClass Class, bool AllChat, string Text,
    string Template, IReadOnlyDictionary<string, string> Tokens, string Voice,
    int AboutId, int EnemyId, string EntryId, int Turn, int Turns, bool MayBreakSilence, int ContactId = -1);

public interface IDialogueHost
{
    float Now { get; }
    IReadOnlyList<Speaker> Roster();
    SpeakerState StateOf(Speaker speaker);
    (bool Kit, bool Utility) GearOf(Speaker speaker); // own defuse kit, at least one grenade left
    MatchView Match();
    void Say(in SaidLine line);
}

// Something that happened and could be talked about.
public sealed class DialogueRequest(string situation, bool isCt)
{
    private static readonly int TokenCount = Enum.GetValues<Token>().Length;
    private readonly string?[] _values = new string?[TokenCount];

    public string Situation { get; } = situation;
    public bool IsCt { get; } = isCt;           // side of the speaker
    public int SpeakerId { get; init; } = -1;   // -1: the engine picks a fitting teammate
    public Who Who { get; init; } = Who.Any;    // state the speaker must be in when the line is said
    public int AboutId { get; init; } = -1;     // {b}
    public int EnemyId { get; init; } = -1;     // {e}
    public int ContactId { get; init; } = -1;   // enemy an information line is about. Whether a bot shares him is decided once per contact.
    public int NotId { get; init; } = -1;       // somebody who must not say it
    public bool SamePlaceAgain { get; init; }
    public bool Unseen { get; init; }           // the speaker never saw the enemy (wall, smoke): there is no {place} then
    public float Delay { get; init; }           // extra seconds before the first attempt
    // Runs right before a line is said. Returns false when it is no longer true; may refresh tokens.
    public Func<DialogueRequest, bool>? StillTrue { get; init; }

    public string? this[Token token]
    {
        get => _values[(int)token];
        set => _values[(int)token] = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public DialogueRequest With(Token token, string? value) { this[token] = value; return this; }
    public DialogueRequest With(Token token, int value) { this[token] = value.ToString(); return this; }
}

public sealed class DialogueEngine
{
    private sealed class Channel
    {
        public readonly float[] LastAt = [-99f, -99f, -99f, -99f];
        public readonly int[] Lines = new int[4];
        public readonly int[] Topics = new int[3]; // social topics per phase
        public readonly int[] TemperTopics = new int[3]; // anger has its own budget, see TemperRules.cs
        public int TemperLines, LastTemperExchange;
        public readonly HashSet<string> Groups = new(StringComparer.Ordinal);
        public readonly Dictionary<string, int> LastRound = new(StringComparer.Ordinal);
        public string LastOpening = "";
        public int LastTopicRound;
        public int LastExchangeRound;
        public int ClutchId = -1;
        public double Talkative = 1.0; // some rounds are quiet, some are not
        public bool PlanCalled = true; // false: nobody told the team a plan, so nobody talks about one
        public readonly Dictionary<int, float> CalledAt = new(); // enemy -> last time a teammate gave his position

        public void NewRound()
        {
            Array.Clear(Lines);
            Array.Clear(Topics);
            Array.Clear(TemperTopics);
            TemperLines = 0;
            Groups.Clear();
            CalledAt.Clear();
            ClutchId = -1;
            PlanCalled = true;
        }
    }

    private sealed class Pending
    {
        public required SituationSpec Spec;
        public required DialogueRequest Req;
        public required IReadOnlyList<Speaker> Roster;
        public float NotBefore, Expires;
        public bool Repeat;       // b did this before
        public bool FollowUp;     // belongs to a topic that already started
        public bool Temper;       // booked on the anger budget
        public Speaker? A, B, C, E;
        public SpeakerState StateA, StateB, StateC, StateE;
        public DialogueEntry? Entry; // set for running exchanges
        public string? Place, N, Hp, Dmg; // what the detector reported, before a vague speaker blurs it
        public int Turn;
    }

    private readonly record struct Choice(Speaker Speaker, DialogueEntry Entry, DialogueText Text, Speaker? C, int Quality, int UsedAt);

    // Index = DialogueClass. A class only waits for lines of the same or a higher priority, so banter never holds back info.
    private static readonly float[] Gap1 = [0.8f, 1.4f, 3.0f, 2.2f];
    private static readonly float[] Gap2 = [0.4f, 0.8f, 1.5f, 1.4f];
    private static readonly int[] ClassCap1 = [5, 5, 1, 6];
    private static readonly int[] ClassCap2 = [8, 8, 4, 12];
    private static readonly float[] BotGap1 = [1.5f, 3.5f, 9f, 5f];
    private static readonly float[] Ttl = [3f, 6f, 2.5f, 11f];
    private const int TacticalCap1 = 7;      // info + plans + micro per team and round on level 1
    private const double Crowding = 1.5;
    private const float TurnGap = 0.9f;
    private const int MaxPending = 32;       // waiting lines per side
    private const float DeadCalm = 2.5f, AliveCalm = 8f;
    private const float ContactWindow = 15f; // an enemy nobody saw or heard for this long is a new contact
    private const float CalledWindow = 8f;   // nobody repeats a position a teammate just called

    private readonly DialogueSchema _schema;
    private readonly DialogueLibrary _library;
    private readonly IDialogueHost _host;
    private readonly Random _rng;

    private readonly Channel[] _channels = [new(), new(), new()]; // T, CT, all chat
    private readonly List<Pending> _queue = new();
    private readonly Dictionary<string, int> _used = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedExchanges = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _situationCount = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Situation, int About), int> _occurrences = new();
    private readonly Dictionary<int, (int Lines, int Info, float Last)> _bots = new();
    private readonly Dictionary<(int Speaker, int Enemy), (bool Shares, bool Said, float At)> _contacts = new();
    private readonly HashSet<int> _tried = new();
    private readonly StringBuilder _sb = new(96);
    private int _seq;
    private int _round;
    private int _lastAllRound = -99;
    private float _lastContact = -99f;
    private bool _pumping;

    public DialogueEngine(DialogueSchema schema, DialogueLibrary library, IDialogueHost host, Random? rng = null)
    {
        _schema = schema;
        _library = library;
        _host = host;
        _rng = rng ?? new Random();
    }

    public SocialState Social { get; } = new();
    public int ChatLevel { get; set; } = 1;       // 0 = voice cues only, 1 = paced, 2 = verbose
    public bool AllChatEnabled { get; set; } = true;
    public bool RankComms { get; set; } = true;   // false = every rank talks as much as in v1.6.0
    public bool RankTemper { get; set; } = true;  // true = anger follows TemperRules and requires a real cause
    public double CommsScale { get; set; } = 1.0; // multiplies calls and their caps, not banter
    public double TemperScale { get; set; } = 1.0; // multiplies anger and blame, 0 = none
    public RoundPhase Phase { get; private set; } = RoundPhase.Over;
    public bool HasWork => _queue.Count > 0;
    public int Waiting => _queue.Count;
    public int ExchangesStarted { get; private set; }
    public int ExchangesCompleted { get; private set; }
    public float SinceContact => _host.Now - _lastContact;

    // ==================================================================
    // Match and round flow
    // ==================================================================

    public void ResetMatch()
    {
        _queue.Clear();
        _used.Clear();
        _usedExchanges.Clear();
        _situationCount.Clear();
        _occurrences.Clear();
        _bots.Clear();
        _contacts.Clear();
        for (int i = 0; i < _channels.Length; i++) _channels[i] = new Channel();
        Social.Reset();
        _round = 0;
        _lastAllRound = -99;
        _lastContact = -99f;
        ExchangesStarted = ExchangesCompleted = 0;
        Phase = RoundPhase.Over;
    }

    public void BeginRound()
    {
        _round++;
        _queue.Clear();
        _bots.Clear();
        _contacts.Clear();
        foreach (var c in _channels) { c.NewRound(); c.Talkative = 0.3 + 0.7 * _rng.NextDouble(); }
        Social.Decay();
        Phase = RoundPhase.Freeze;
    }

    public void GoLive()
    {
        Phase = RoundPhase.Live;
        _lastContact = _host.Now; // the first seconds belong to the plan, not to banter
    }

    public void EndRound()
    {
        Phase = RoundPhase.Over;
        _channels[0].ClutchId = _channels[1].ClutchId = -1;
        for (int i = _queue.Count - 1; i >= 0; i--)
            if (_queue[i].Spec.Class != DialogueClass.Social) _queue.RemoveAt(i);
    }

    // Teams switched sides: cooldowns and openings follow the players.
    public void SwapSides() => (_channels[0], _channels[1]) = (_channels[1], _channels[0]);

    public void Contact() => _lastContact = _host.Now;

    // Rolled by the game side when the round is planned. Valid until the next BeginRound.
    public void SetPlanCalled(bool isCt, bool called)
    {
        _channels[isCt ? 1 : 0].PlanCalled = called;
        if (!called) _queue.RemoveAll(p => p.Req.IsCt == isCt && p.Spec.NeedsPlan);
    }

    // From here on the team is silent, except for the clutcher's own calls and situations marked clutch=dead.
    public void EnterClutch(bool isCt, int clutcherId)
    {
        _channels[isCt ? 1 : 0].ClutchId = clutcherId;
        for (int i = _queue.Count - 1; i >= 0; i--)
        {
            var p = _queue[i];
            if (p.Req.IsCt == isCt && p.Spec.Clutch == ClutchVoice.None && p.Spec.Class is DialogueClass.Plan or DialogueClass.Micro) _queue.RemoveAt(i);
        }
    }

    public void Forget(int id)
    {
        Social.Forget(id);
        _bots.Remove(id);
        foreach (var key in _occurrences.Keys.Where(k => k.About == id).ToList()) _occurrences.Remove(key);
        foreach (var key in _contacts.Keys.Where(k => k.Speaker == id || k.Enemy == id).ToList()) _contacts.Remove(key);
    }

    // ==================================================================
    // Requests
    // ==================================================================

    // Reports that something happened. Call it on every detection; chance, cooldowns and budgets are decided here.
    public bool Raise(DialogueRequest req) => Raise(req, followUp: false);

    private bool Raise(DialogueRequest req, bool followUp, bool temper = false)
    {
        if (!_schema.Situations.TryGetValue(req.Situation, out var spec)) return false;

        bool repeat = false;
        if (req.AboutId >= 0 && !followUp)
        {
            var key = (spec.Name, req.AboutId);
            int before = _occurrences.GetValueOrDefault(key);
            repeat = before > 0;
            _occurrences[key] = before + 1;
        }

        if (!spec.Allows(Phase)) return false;
        if (spec.NeedsPlan && !_channels[req.IsCt ? 1 : 0].PlanCalled) return false;
        if (spec.AllChat ? !AllChatEnabled : ChatLevel == 0 && spec.Class == DialogueClass.Social) return false;
        if (!CooldownOk(spec, req.IsCt, followUp) || _library.For(spec.Name).Count == 0) return false;

        var roster = _host.Roster();
        temper |= spec.Temper && RankTemper;
        if (spec.Temper && TemperScale <= 0) return false;
        if (temper && !followUp && !Caused(spec, req, roster)) return false;
        var b = Find(roster, req.AboutId);
        var e = Find(roster, req.EnemyId);
        if ((req.AboutId >= 0 && b == null) || (req.EnemyId >= 0 && e == null)) return false;
        if (spec.AllChat && e == null) e = AnyEnemy(roster, req.IsCt); // somebody over there may answer
        if (!followUp && !RollChance(spec, req, roster, b)) return false;

        if (!MakeRoom(req.IsCt, spec.Class)) return false;
        float now = _host.Now;
        // Lower ranks need a moment before they say what they saw.
        float thinking = RankComms && spec.Class == DialogueClass.Info && Find(roster, req.SpeakerId) is { } teller
            ? CommsRules.ProfileOf(teller.Level).Delay * Between(0.15f, 0.35f) : 0f;
        float delay = req.Delay + thinking + (followUp ? Between(1.2f, 2.6f) : spec.Class switch
        {
            DialogueClass.Social => Between(0.7f, 2.0f), // reading, thinking, typing
            DialogueClass.Plan => Between(0f, 0.5f),
            _ => 0f
        });
        _queue.Add(new Pending
        {
            Spec = spec, Req = req, Roster = roster, B = b, E = e, Repeat = repeat, FollowUp = followUp, Temper = temper,
            NotBefore = now + delay, Expires = now + delay + Ttl[(int)spec.Class]
        });
        if (delay <= 0f) Tick();
        return true;
    }

    // Keeps the queue short under a flood of events: the oldest line of the lowest priority goes first. Info always stays.
    private bool MakeRoom(bool isCt, DialogueClass cls)
    {
        int count = 0, drop = -1;
        for (int i = 0; i < _queue.Count; i++) // in order of arrival
        {
            if (_queue[i].Req.IsCt != isCt) continue;
            count++;
            var c = _queue[i].Spec.Class;
            if (c != DialogueClass.Info && (drop < 0 || c > _queue[drop].Spec.Class)) drop = i;
        }
        if (count < MaxPending) return true;
        if (drop < 0 || _queue[drop].Spec.Class < cls) return cls == DialogueClass.Info; // everything waiting matters more
        _queue.RemoveAt(drop);
        return true;
    }

    // Free text that does not come from a pack (answers to human orders and other plugin messages).
    // Uses the same silence and budgets; an answer to a human is not counted against them. Returns whether it was said.
    public bool SayRaw(int speakerId, string template, IReadOnlyDictionary<string, string>? tokens, DialogueClass cls, bool allChat,
        bool mayBreakSilence, string voice, bool force = false, bool answer = false)
    {
        var s = Find(_host.Roster(), speakerId);
        if (s is not { IsBot: true } || _host.StateOf(s) == SpeakerState.Gone) return false;
        var ch = _channels[allChat ? 2 : s.IsCt ? 1 : 0];
        float now = _host.Now;
        if (allChat)
        {
            if (!AllChatEnabled || (!force && _round - _lastAllRound < 2)) return false;
            _lastAllRound = _round;
        }
        else
        {
            if (Silenced(s.IsCt) && !force && !(mayBreakSilence && ch.ClutchId == s.Id)) return false;
            if (!force && (!GapOk(ch, cls, now) || (!answer && (!BudgetOk(ch, cls, s.IsCt) || !BotOk(s, cls, now))))) return false;
        }
        string text = Expand(template, tokens ?? NoTokens);
        Book(ch, s, cls, DialogueLibrary.OpeningOf(text), now);
        _host.Say(new SaidLine(s, "raw", cls, allChat, text, template, tokens ?? NoTokens, voice, -1, -1, "raw", 0, 1, mayBreakSilence || force));
        return true;
    }

    // Call a few times per second. Costs nothing while no line is waiting.
    public void Tick()
    {
        if (_queue.Count == 0 || _pumping) return;
        _pumping = true;
        try
        {
            float now = _host.Now;
            for (int i = _queue.Count - 1; i >= 0; i--)
                if (now > _queue[i].Expires) _queue.RemoveAt(i);
            for (int guard = 0; guard < 12 && Step(now); guard++) { }
        }
        finally { _pumping = false; }
    }

    // Handles the most important due line that may be said now. False = nothing left to do.
    private bool Step(float now)
    {
        int best = -1;
        for (int i = 0; i < _queue.Count; i++)
        {
            var p = _queue[i];
            if (now < p.NotBefore || !MaySpeakNow(p, now)) continue;
            if (best < 0 || p.Spec.Class < _queue[best].Spec.Class
                || (p.Spec.Class == _queue[best].Spec.Class && p.NotBefore < _queue[best].NotBefore)) best = i;
        }
        if (best < 0) return false;
        var chosen = _queue[best];
        _queue.RemoveAt(best);
        if (chosen.Entry == null) SayFirst(chosen, now);
        else SayTurn(chosen, now);
        return true;
    }

    // ==================================================================
    // Pacing rules
    // ==================================================================

    private Channel ChannelOf(SituationSpec spec, bool isCt) => _channels[spec.AllChat ? 2 : isCt ? 1 : 0];
    private bool Silenced(bool isCt) => Phase == RoundPhase.Live && _channels[isCt ? 1 : 0].ClutchId >= 0;

    private bool CooldownOk(SituationSpec spec, bool isCt, bool followUp)
    {
        var ch = ChannelOf(spec, isCt);
        if (spec.CooldownRounds > 0 && ch.LastRound.TryGetValue(spec.Name, out int last) && _round - last < spec.CooldownRounds) return false;
        if (spec.Group.Length > 0 && ch.Groups.Contains(spec.Group)) return false;
        return !spec.AllChat || spec.Force || followUp || _round - _lastAllRound >= (ChatLevel >= 2 ? 1 : 2);
    }

    private bool RollChance(SituationSpec spec, DialogueRequest req, IReadOnlyList<Speaker> roster, Speaker? b)
    {
        // The tier of a likely speaker decides, so mixed stacks behave like their players.
        var who = PickSpeaker(spec, req, roster, b, strict: false);
        if (who == null) return false;
        if (spec.Spot && req.ContactId >= 0 && KnownToTeam(who, req)) return false;
        double chance = spec.Chance[(int)who.Tier];
        if (RankTemper && spec.Temper) return _rng.NextDouble() < chance * TemperChance(spec, req, who);
        if (RankComms)
        {
            var profile = CommsRules.ProfileOf(who.Level);
            if (spec.Class == DialogueClass.Info) return Shares(who, req, profile) && (spec.Share >= 1.0 || _rng.NextDouble() < spec.Share);
            if (spec.NeedsPlan && spec.Group == "plan") return true; // whether there is a call was rolled for the whole team
            if (spec.Class == DialogueClass.Social) chance *= spec.Effect == "makeup" ? Math.Max(0.6, CommsRules.Banter(who.Level)) : CommsRules.Banter(who.Level);
            else if (!spec.NeedsPlan) chance *= Math.Min(1.0, CommsRules.Talk(who.Level) * CommsScale);
        }
        if (chance >= 1.0) return true;
        if (ChatLevel >= 2) chance *= 1.6;
        if (spec.Class >= DialogueClass.Micro) chance /= 1.0 + 0.12 * _situationCount.GetValueOrDefault(spec.Name);
        // Banter has its own small budget: the longer a team had none, the likelier the next topic gets.
        if (spec.Class == DialogueClass.Social && !spec.AllChat)
            chance *= 1.0 + 0.4 * Math.Clamp(_round - _channels[req.IsCt ? 1 : 0].LastTopicRound - 1, 0, 4);
        // The more is already said or waiting, the less likely is small talk. Info and highlights (high chance) hardly suffer.
        if (ChatLevel < 2 && spec.Class != DialogueClass.Info && !spec.AllChat) chance *= _channels[req.IsCt ? 1 : 0].Talkative / (1.0 + Crowding * (1.0 - chance) * Busy(req.IsCt));
        return _rng.NextDouble() < chance;
    }

    private double TemperChance(SituationSpec spec, DialogueRequest req, Speaker who)
    {
        var m = _host.Match();
        return TemperRules.VoiceChance(who.Level, Social.MoodOf(who.Id), req.IsCt ? m.StreakCt : m.StreakT) * TemperScale
            * (ChatLevel >= 2 ? 1.4 : 1.0) / (1.0 + 0.05 * _situationCount.GetValueOrDefault(spec.Name));
    }

    // Nobody complains about something that did not happen.
    private bool Caused(SituationSpec spec, DialogueRequest req, IReadOnlyList<Speaker> roster)
    {
        var causes = TemperRules.CausesOf(spec.Name);
        if (causes == TemperCause.None) return false;
        // Only an own mood ("no drop, {b}") is about the speaker, although it names somebody.
        if (req.AboutId >= 0 && !spec.Name.StartsWith("tilt.", StringComparison.Ordinal)) return Social.Causes.Did(req.AboutId, causes);
        if (req.SpeakerId >= 0) return Social.Causes.Suffered(req.SpeakerId, causes);
        for (int i = 0; i < roster.Count; i++)
            if (roster[i].IsCt == req.IsCt && Social.Causes.Suffered(roster[i].Id, causes)) return true;
        return false;
    }

    // One decision per speaker and enemy: whoever did not say it at the first sight does not say it a second later either.
    private bool Shares(Speaker who, DialogueRequest req, CommsProfile profile)
    {
        double chance = Math.Min(1.0, profile.CallInfo * CommsScale);
        if (req.ContactId < 0) return _rng.NextDouble() < chance;
        var key = (who.Id, req.ContactId);
        float now = _host.Now;
        bool open = _contacts.TryGetValue(key, out var c) && now - c.At < ContactWindow;
        if (!open) c = (_rng.NextDouble() < chance, false, now);
        _contacts[key] = c with { At = now };
        // Whoever just called him adds something only now and then.
        return c.Shares && (!c.Said || _rng.NextDouble() < 0.35);
    }

    // A first sight or sound is news only once: not from the same bot and not right after a teammate said it.
    private bool KnownToTeam(Speaker who, DialogueRequest req)
    {
        float now = _host.Now;
        if (_channels[who.IsCt ? 1 : 0].CalledAt.TryGetValue(req.ContactId, out float at) && now - at < CalledWindow) return true;
        return _contacts.TryGetValue((who.Id, req.ContactId), out var c) && c.Said && now - c.At < ContactWindow;
    }

    private InfoLevel TeamLevel(bool isCt)
    {
        var roster = _host.Roster();
        int sum = 0, n = 0, all = 0, bots = 0;
        for (int i = 0; i < roster.Count; i++)
        {
            var s = roster[i];
            if (!s.IsBot || s.IsCt != isCt) continue;
            all += (int)s.Level;
            bots++;
            if (_host.StateOf(s) != SpeakerState.Alive) continue;
            sum += (int)s.Level;
            n++;
        }
        if (bots == 0) return InfoLevel.Silent;
        return (InfoLevel)(int)Math.Round(n > 0 ? (double)sum / n : (double)all / bots);
    }

    // Beginners do not know names of places or exact numbers yet.
    private bool IsVague(Speaker s) => RankComms && (s.Level == InfoLevel.Silent || (s.Level == InfoLevel.Sparse && (s.Id + _round) % 2 == 0));

    private int Busy(bool isCt)
    {
        var lines = _channels[isCt ? 1 : 0].Lines;
        int n = lines[0] + lines[1] + lines[2] + lines[3];
        for (int i = 0; i < _queue.Count; i++) if (_queue[i].Req.IsCt == isCt && !_queue[i].Spec.AllChat && !_queue[i].Temper) n++;
        return n;
    }

    private bool MaySpeakNow(Pending p, float now)
    {
        var spec = p.Spec;
        bool isCt = p.Req.IsCt;
        if (!spec.Allows(Phase)) return false;
        if (Silenced(isCt))
        {
            int solo = _channels[isCt ? 1 : 0].ClutchId;
            if (spec.Clutch != ClutchVoice.Dead && !(spec.Clutch == ClutchVoice.Solo && (p.A?.Id ?? p.Req.SpeakerId) == solo)) return false;
        }
        var ch = ChannelOf(spec, isCt);
        if (p.Entry != null) // running exchange: only keep a readable rhythm
        {
            foreach (float t in ch.LastAt) if (now - t < TurnGap) return false;
            return Phase != RoundPhase.Live || SinceContact >= 1.5f;
        }
        return GapOk(ch, spec.Class, now) && (spec.Class != DialogueClass.Social || p.FollowUp || Calm(p));
    }

    private bool Calm(Pending p)
    {
        if (Phase != RoundPhase.Live) return true;
        bool deadSpeaker = p.Req.Who == Who.Dead
            || (Find(p.Roster, p.Req.SpeakerId) is { } s && _host.StateOf(s) == SpeakerState.Dead);
        return SinceContact >= (deadSpeaker ? DeadCalm : AliveCalm);
    }

    private bool GapOk(Channel ch, DialogueClass cls, float now)
    {
        float gap = (ChatLevel >= 2 ? Gap2 : Gap1)[(int)cls];
        for (int i = 0; i <= (int)cls; i++) if (now - ch.LastAt[i] < gap) return false;
        return true;
    }

    private bool BudgetOk(Channel ch, DialogueClass cls, bool isCt)
    {
        if (RankComms)
        {
            var caps = CommsRules.TeamCaps(TeamLevel(isCt));
            double more = ChatLevel >= 2 && cls != DialogueClass.Info ? 1.5 : 1.0;
            if (cls == DialogueClass.Social) return ch.Lines[3] < caps.Social * more;
            more *= CommsScale;
            int cap = cls switch { DialogueClass.Info => caps.Info, DialogueClass.Plan => caps.Plan, _ => caps.Micro };
            return ch.Lines[(int)cls] < Math.Ceiling(cap * more) && ch.Lines[0] + ch.Lines[1] + ch.Lines[2] < Math.Ceiling(caps.Total * more);
        }
        if (ch.Lines[(int)cls] >= (ChatLevel >= 2 ? ClassCap2 : ClassCap1)[(int)cls]) return false;
        // Info is only limited by its own cap, plans and micro calls also by the shared one.
        return ChatLevel >= 2 || cls is DialogueClass.Social or DialogueClass.Info || ch.Lines[0] + ch.Lines[1] + ch.Lines[2] < TacticalCap1;
    }

    // One social topic per phase and two per round on level 1. Separate from the tactical budget on purpose.
    private bool TopicOk(Channel ch, bool isCt)
    {
        int limit = ChatLevel >= 2 ? 2 : 1;
        int round = RankComms && TeamLevel(isCt) == InfoLevel.Silent ? limit : limit * 2;
        return ch.Topics[(int)Phase] < limit && ch.Topics[0] + ch.Topics[1] + ch.Topics[2] < round;
    }

    // Anger never uses up calls or jokes, and it cannot go on for the whole round either.
    private bool TemperOk(Channel ch, bool isCt)
    {
        var p = TemperRules.ProfileOf(TeamLevel(isCt));
        int more = ChatLevel >= 2 ? 1 : 0;
        return ch.TemperTopics[(int)Phase] < 1 + more && ch.TemperTopics[0] + ch.TemperTopics[1] + ch.TemperTopics[2] < p.Topics + more
            && ch.TemperLines < p.Lines + more;
    }

    // Unlike the gaps this limit also holds for the only bot who knows something.
    private bool InfoOk(Speaker s, DialogueClass cls)
    {
        if (!RankComms || cls != DialogueClass.Info || !_bots.TryGetValue(s.Id, out var st)) return true;
        int cap = CommsRules.ProfileOf(s.Level).InfoCap + ((s.Tags & Persona.Igl) != 0 && s.Level >= InfoLevel.Basic ? 1 : 0);
        return st.Info < Math.Ceiling(cap * CommsScale);
    }

    private bool BotOk(Speaker s, DialogueClass cls, float now)
    {
        if (!InfoOk(s, cls)) return false;
        if (!_bots.TryGetValue(s.Id, out var st)) return true;
        if (ChatLevel >= 2) return now - st.Last >= BotGap1[(int)cls] * 0.4f;
        int cap = (cls == DialogueClass.Info ? 4 : 3) + ((s.Tags & Persona.Igl) != 0 ? 3 : 0); // the caller talks more
        return now - st.Last >= BotGap1[(int)cls] / Math.Clamp(s.Chattiness, 0.4, 2.0) && st.Lines < cap;
    }

    private void Book(Channel ch, Speaker s, DialogueClass cls, string opening, float now, bool temper = false)
    {
        ch.LastAt[(int)cls] = now;
        if (temper) ch.TemperLines++; else ch.Lines[(int)cls]++;
        ch.LastOpening = opening;
        var st = _bots.GetValueOrDefault(s.Id);
        _bots[s.Id] = (st.Lines + (temper ? 0 : 1), st.Info + (cls == DialogueClass.Info ? 1 : 0), now);
    }

    // ==================================================================
    // Saying things
    // ==================================================================

    private void SayFirst(Pending p, float now)
    {
        var spec = p.Spec;
        var ch = ChannelOf(spec, p.Req.IsCt);
        if (!CooldownOk(spec, p.Req.IsCt, p.FollowUp)) return;
        if (p.Temper && !p.FollowUp && !TemperOk(ch, p.Req.IsCt)) return;
        if (!spec.AllChat && !p.FollowUp && !p.Temper && (!BudgetOk(ch, spec.Class, p.Req.IsCt) || (spec.Class == DialogueClass.Social && !TopicOk(ch, p.Req.IsCt)))) return;
        if (spec.NeedsPlan && !_channels[p.Req.IsCt ? 1 : 0].PlanCalled) return;
        if (p.Req.StillTrue != null && !p.Req.StillTrue(p.Req)) return;
        (p.Place, p.N, p.Hp, p.Dmg) = (p.Req[Token.Place], p.Req[Token.N], p.Req[Token.Hp], p.Req[Token.Dmg]);
        Refresh(p);
        var match = _host.Match();
        if (Select(p, match, ch) is not { } pick) return;

        p.A = pick.Speaker;
        p.C = pick.C;
        p.StateA = _host.StateOf(p.A);
        p.StateB = p.B != null ? _host.StateOf(p.B) : SpeakerState.Gone;
        p.StateC = p.C != null ? _host.StateOf(p.C) : SpeakerState.Gone;
        p.StateE = p.E != null ? _host.StateOf(p.E) : SpeakerState.Gone;

        ch.LastRound[spec.Name] = _round;
        if (spec.Group.Length > 0) ch.Groups.Add(spec.Group);
        if (spec.AllChat) _lastAllRound = _round;
        else if (p.Temper) { if (!p.FollowUp) ch.TemperTopics[(int)Phase]++; }
        else if (spec.Class == DialogueClass.Social && !p.FollowUp) { ch.Topics[(int)Phase]++; ch.LastTopicRound = _round; }
        _situationCount[spec.Name] = _situationCount.GetValueOrDefault(spec.Name) + 1;
        if (pick.Entry.IsExchange)
        {
            _usedExchanges.Add(pick.Entry.Id);
            if (p.Temper) ch.LastTemperExchange = _round; else ch.LastExchangeRound = _round;
            ExchangesStarted++;
        }

        Fill(p, p.A, p.C, p.A.IsCt, match); // the last tried speaker is not always the chosen one
        Blur(p, p.A);
        Deliver(p, ch, p.A, pick.Entry, 0, pick.Text, now);
        Social.Spoken(spec.Effect, p.A.Id, p.B?.Id ?? p.Req.EnemyId);

        if (pick.Entry.IsExchange) QueueTurn(p, pick.Entry, 1, now);
        else if (!p.FollowUp) FollowUp(p);
    }

    // Stats may have moved while the line waited.
    private void Refresh(Pending p)
    {
        var roster = _host.Roster();
        var b = Find(roster, p.Req.AboutId);
        var e = Find(roster, p.E?.Id ?? -1);
        if ((p.B != null && b?.UserId != p.B.UserId) || (p.E != null && e?.UserId != p.E.UserId)) return;
        (p.Roster, p.B, p.E) = (roster, b, e);
    }

    private void SayTurn(Pending p, float now)
    {
        var entry = p.Entry!;
        var turn = entry.Turns[p.Turn];
        var (s, was) = turn.Role switch
        {
            'a' => (p.A, p.StateA),
            'b' => (p.B, p.StateB),
            'c' => (p.C, p.StateC),
            _ => (p.E, p.StateE)
        };
        // Everything can change within two seconds: the speaker left, died, or the fact is gone.
        if (s is not { IsBot: true } || was == SpeakerState.Gone || _host.StateOf(s) != was) return;
        if ((entry.TierMask & (1 << (int)s.Tier)) == 0 || !Fits(turn, s)) return;
        if (p.Req.StillTrue != null && !p.Req.StillTrue(p.Req)) return;
        var match = _host.Match();
        var conds = Conditions(p, p.A!, match);
        if ((conds & entry.Require) != entry.Require || (conds & entry.Forbid) != 0) return;
        var ch = ChannelOf(p.Spec, s.IsCt);
        if (p.Temper && ch.TemperLines >= TemperRules.ProfileOf(TeamLevel(s.IsCt)).Lines) return;
        if (RankComms && p.Spec.Class == DialogueClass.Info && (!InfoOk(s, DialogueClass.Info) || !BudgetOk(ch, DialogueClass.Info, s.IsCt))) return;
        Fill(p, p.A!, p.C, s.IsCt, match);
        if (PickText(turn.Texts, p.Req, conds, ch.LastOpening) is not { } text) return;

        Deliver(p, ch, s, entry, p.Turn, text, now);
        if (turn.Role == 'b' && p.Spec.Effect == "flame") Social.Spoken("answer", s.Id, p.A!.Id);
        if (p.Turn + 1 < entry.Turns.Length) QueueTurn(p, entry, p.Turn + 1, now);
        else ExchangesCompleted++;
    }

    private void QueueTurn(Pending p, DialogueEntry entry, int index, float now)
    {
        var turn = entry.Turns[index];
        if (!MakeRoom(p.Req.IsCt, p.Spec.Class)) return;
        if (_rng.NextDouble() >= turn.Chance)
        {
            if (index > 1) ExchangesCompleted++; // ended early by design, but it was a real exchange
            return;
        }
        float at = now + Between(turn.DelayMin, turn.DelayMax);
        _queue.Add(new Pending
        {
            Spec = p.Spec, Req = p.Req, Roster = p.Roster, Repeat = p.Repeat, FollowUp = true, Temper = p.Temper,
            A = p.A, B = p.B, C = p.C, E = p.E, StateA = p.StateA, StateB = p.StateB, StateC = p.StateC, StateE = p.StateE,
            Entry = entry, Turn = index, NotBefore = at, Expires = at + 4f
        });
    }

    // After a single line the person spoken to may answer; plans get an answer from another teammate.
    private void FollowUp(Pending p)
    {
        bool all = p.Spec.AllChat;
        var responder = all ? p.E : p.B;
        if (!all && responder is { IsBot: false }) return; // humans answer for themselves
        foreach (var (name, chance) in p.Spec.Follow)
        {
            double odds = chance[(int)(responder ?? p.A!).Tier] * (ChatLevel >= 2 ? 1.4 : 1.0);
            if (p.Temper) odds *= TemperRules.Reply((responder ?? p.A!).Level);
            else if (RankComms) odds *= CommsRules.Banter((responder ?? p.A!).Level);
            if (_rng.NextDouble() >= odds) continue;
            var req = new DialogueRequest(name, all ? !p.Req.IsCt : p.Req.IsCt)
            {
                SpeakerId = responder is { IsBot: true } ? responder.Id : -1,
                AboutId = all ? -1 : p.A!.Id,
                EnemyId = all ? p.A!.Id : -1
            };
            req[Token.Weapon] = p.Req[Token.Weapon];
            if (Raise(req, followUp: true, p.Temper)) return;
        }
    }

    private void Deliver(Pending p, Channel ch, Speaker s, DialogueEntry entry, int turn, DialogueText text, float now)
    {
        _used[text.Key] = ++_seq;
        Book(ch, s, p.Spec.Class, text.Opening, now, p.Temper);
        if (turn == 0 && p.Req.ContactId >= 0)
        {
            _channels[s.IsCt ? 1 : 0].CalledAt[p.Req.ContactId] = now;
            _contacts[(s.Id, p.Req.ContactId)] = (true, true, now);
        }
        string voice = entry.Turns[turn].Voice;
        if (voice.Length == 0 && turn == 0) voice = p.Spec.Voice;
        _host.Say(new SaidLine(s, p.Spec.Name, p.Spec.Class, p.Spec.AllChat, Expand(text, p.Req), text.Raw, TokensOf(text, p.Req), voice,
            s == p.A ? p.B?.Id ?? -1 : p.A!.Id, p.E?.Id ?? -1, entry.Id, turn, entry.Turns.Length, p.Spec.Clutch != ClutchVoice.None,
            turn == 0 ? p.Req.ContactId : -1));
    }

    // ==================================================================
    // Selection
    // ==================================================================

    private static Speaker? Find(IReadOnlyList<Speaker> roster, int id)
    {
        if (id < 0) return null;
        for (int i = 0; i < roster.Count; i++) if (roster[i].Id == id) return roster[i];
        return null;
    }

    private Speaker? AnyEnemy(IReadOnlyList<Speaker> roster, bool isCt)
    {
        Speaker? pick = null;
        double total = 0;
        for (int i = 0; i < roster.Count; i++)
        {
            var s = roster[i];
            if (!s.IsBot || s.IsCt == isCt || _host.StateOf(s) == SpeakerState.Gone) continue;
            double w = Math.Clamp(s.Chattiness, 0.15, 3.0);
            total += w;
            if (_rng.NextDouble() * total < w) pick = s;
        }
        return pick;
    }

    private bool CanSpeak(SituationSpec spec, DialogueRequest req, Speaker s)
    {
        if (!s.IsBot || s.IsCt != req.IsCt || !spec.Allows(s.Tier) || (s.Tags & spec.NotFor) != 0) return false;
        if (s.Id == req.NotId || (req.SpeakerId >= 0 ? s.Id != req.SpeakerId : s.Id == req.AboutId)) return false;
        var state = _host.StateOf(s);
        return state != SpeakerState.Gone && (req.Who == Who.Any || (req.Who == Who.Alive) == (state == SpeakerState.Alive));
    }

    // Personality decides who talks.
    private double SpeakerWeight(SituationSpec spec, Speaker s, Speaker? b)
    {
        double w = Math.Pow(Math.Clamp(s.Chattiness, 0.15, 3.0), 1.4);
        bool ego = (s.Tags & Persona.Ego) != 0;
        w *= spec.Lead switch
        {
            "igl" => (s.Tags & Persona.Igl) != 0 ? 40.0 : 1.0,
            "ego" => ego ? 3.0 : 1.0,
            "kind" => ego ? 0.3 : (s.Tags & (Persona.Support | Persona.Igl)) != 0 ? 1.6 : 1.0,
            _ => 1.0
        };
        if (spec.Effect is "flame" or "vent" or "nag")
        {
            w *= Social.MoodOf(s.Id) switch { Mood.Tilted => 2.5, Mood.Annoyed => 1.7, _ => 0.8 };
            if (b != null) w *= Social.HasGrudge(s.Id, b.Id) ? 1.8 : Social.AreBuddies(s.Id, b.Id) ? 0.6 : 1.0;
        }
        else if (spec.Effect == "praise" && b != null)
            w *= Social.HasGrudge(s.Id, b.Id) ? 0.3 : Social.AreBuddies(s.Id, b.Id) ? 1.6 : 1.0;
        return _bots.TryGetValue(s.Id, out var st) ? w * Math.Pow(0.5, st.Lines) : w;
    }

    private Speaker? PickSpeaker(SituationSpec spec, DialogueRequest req, IReadOnlyList<Speaker> roster, Speaker? b, bool strict)
    {
        // Whoever is the only possible speaker of a tactical call is not held back by the personal limits.
        bool limits = strict && !(req.SpeakerId >= 0 && (spec.Class != DialogueClass.Social || spec.Force));
        double total = 0;
        Speaker? pick = null;
        float now = _host.Now;
        for (int i = 0; i < roster.Count; i++)
        {
            var s = roster[i];
            if ((strict && _tried.Contains(s.Id)) || !CanSpeak(spec, req, s) || (strict && !InfoOk(s, spec.Class)) || (limits && !BotOk(s, spec.Class, now))) continue;
            double w = SpeakerWeight(spec, s, b);
            total += w;
            if (_rng.NextDouble() * total < w) pick = s;
        }
        return pick;
    }

    private Choice? Select(Pending p, in MatchView match, Channel ch)
    {
        _tried.Clear();
        Choice? best = null;
        // Try speakers in random, personality-weighted order until one has something new to say.
        while (PickSpeaker(p.Spec, p.Req, p.Roster, p.B, strict: true) is { } s)
        {
            _tried.Add(s.Id);
            if (SelectFor(p, s, match, ch) is not { } found) continue;
            if (best is not { } b || found.Quality < b.Quality || (found.Quality == 2 && b.Quality == 2 && found.UsedAt < b.UsedAt)) best = found;
            if (found.Quality == 0) break;
        }
        return best;
    }

    // 0 = unused and another opening word than the last line, 1 = unused, 2 = already used in this match.
    private int QualityOf(DialogueText text, string lastOpening, out int usedAt) =>
        _used.TryGetValue(text.Key, out usedAt) ? 2 : text.Opening == lastOpening ? 1 : 0;

    private Choice? SelectFor(Pending p, Speaker a, in MatchView match, Channel ch)
    {
        Unblur(p);
        var conds = Conditions(p, a, match);
        Fill(p, a, null, a.IsCt, match);
        bool vague = Blur(p, a) && _library.HasVague(p.Spec.Name);
        double total = 0;
        int quality = 3, seq = int.MaxValue;
        Choice? pick = null;
        int lastExchange = p.Temper ? ch.LastTemperExchange : ch.LastExchangeRound;
        foreach (var entry in _library.For(p.Spec.Name))
        {
            if ((entry.TierMask & (1 << (int)a.Tier)) == 0) continue;
            if ((conds & entry.Require) != entry.Require || (conds & entry.Forbid) != 0) continue;
            if (vague && (entry.Require & Cond.Vague) == 0) continue;
            var first = entry.Turns[0];
            if (!Fits(first, a)) continue;
            double weight = entry.Weight * entry.Specific;
            Speaker? c = null;
            if (entry.IsExchange)
            {
                if (p.FollowUp || (ChatLevel < 2 && lastExchange == _round)) continue; // one conversation at a time, and per round
                c = PickThird(p, a, entry);
                var next = entry.Turns[1].Role switch { 'a' => a, 'b' => p.B, 'c' => c, _ => p.E };
                if (next is not { IsBot: true } || !Fits(entry.Turns[1], next)) continue;
                weight *= _usedExchanges.Contains(entry.Id) ? 0.1 : 0.3 * Math.Clamp(_round - lastExchange, 1, p.Temper ? 3 : 8);
            }
            p.Req[Token.C] = c?.Name;
            foreach (var text in first.Texts)
            {
                if (!Eligible(text, p.Req, conds)) continue;
                // The site is known: a call that does not name it helps nobody.
                if (p.Spec.Must is { } must && p.Req[must] != null && !text.Parts.Any(x => x.Literal == null && x.Token == must)) continue;
                int q = QualityOf(text, ch.LastOpening, out int usedAt);
                if (q > quality || (q == 2 && quality == 2 && usedAt >= seq)) continue;
                if (q < quality || q == 2) { quality = q; total = 0; seq = usedAt; }
                total += weight;
                if (_rng.NextDouble() * total < weight) pick = new Choice(a, entry, text, c, q, usedAt);
            }
        }
        return pick;
    }

    private static void Unblur(Pending p) =>
        (p.Req[Token.Place], p.Req[Token.N], p.Req[Token.Hp], p.Req[Token.Dmg]) = (p.Place, p.N, p.Hp, p.Dmg);

    // Takes the exact facts out of an information line of a beginner: "B" instead of "B tunnels", no numbers.
    private bool Blur(Pending p, Speaker a)
    {
        if (p.Spec.Class != DialogueClass.Info) return false;
        Unblur(p);
        if (!IsVague(a)) return false;
        p.Req[Token.Place] = PlaceNames.Coarse(p.Place);
        p.Req[Token.N] = p.Req[Token.Hp] = p.Req[Token.Dmg] = null;
        return true;
    }

    private DialogueText? PickText(DialogueText[] texts, DialogueRequest req, Cond conds, string lastOpening)
    {
        DialogueText? pick = null;
        int quality = 3, seq = int.MaxValue, n = 0;
        foreach (var text in texts)
        {
            if (!Eligible(text, req, conds)) continue;
            int q = QualityOf(text, lastOpening, out int usedAt);
            if (q > quality || (q == 2 && quality == 2 && usedAt >= seq)) continue;
            if (q < quality || q == 2) { quality = q; n = 0; seq = usedAt; }
            if (_rng.Next(++n) == 0) pick = text;
        }
        return pick;
    }

    private Speaker? PickThird(Pending p, Speaker a, DialogueEntry entry)
    {
        DialogueTurn? turn = null;
        foreach (var t in entry.Turns) if (t.Role == 'c') { turn = t; break; }
        if (turn == null) return null;
        Speaker? pick = null;
        int n = 0;
        for (int i = 0; i < p.Roster.Count; i++)
        {
            var s = p.Roster[i];
            if (!s.IsBot || s.IsCt != a.IsCt || s.Id == a.Id || s.Id == p.B?.Id || !Fits(turn, s)) continue;
            if ((entry.TierMask & (1 << (int)s.Tier)) == 0 || _host.StateOf(s) == SpeakerState.Gone) continue;
            if (_rng.Next(++n) == 0) pick = s;
        }
        return pick;
    }

    private bool Fits(DialogueTurn turn, Speaker s) =>
        (turn.MoodMask & (1 << (int)Social.MoodOf(s.Id))) != 0 && (turn.Personas == 0 || (turn.Personas & s.Tags) != 0);

    private bool Eligible(DialogueText text, DialogueRequest req, Cond conds)
    {
        if ((conds & text.Require) != text.Require || (conds & text.Forbid) != 0) return false;
        int length = text.LiteralLength;
        foreach (var (literal, token) in text.Parts)
        {
            if (literal != null) continue;
            if (req[token] is not { } value) return false;
            length += value.Length;
        }
        return length <= _schema.MaxLength;
    }

    private string Expand(DialogueText text, DialogueRequest req)
    {
        if (text.Parts.Length == 1 && text.Parts[0].Literal is { } only) return only;
        _sb.Clear();
        foreach (var (literal, token) in text.Parts) _sb.Append(literal ?? req[token]);
        return _sb.ToString();
    }

    // The same expansion for any template, e.g. a translated one. Unknown tokens stay visible instead of throwing.
    public static string Expand(string template, IReadOnlyDictionary<string, string> tokens)
    {
        if (tokens.Count == 0 || !template.Contains('{')) return template;
        var sb = new StringBuilder(template.Length + 24);
        int pos = 0;
        while (pos < template.Length)
        {
            int open = template.IndexOf('{', pos), close = open < 0 ? -1 : template.IndexOf('}', open);
            if (close < 0) break;
            sb.Append(template, pos, open - pos);
            if (tokens.TryGetValue(template[(open + 1)..close], out var value)) sb.Append(value);
            else sb.Append(template, open, close + 1 - open);
            pos = close + 1;
        }
        return sb.Append(template, pos, template.Length - pos).ToString();
    }

    private static readonly IReadOnlyDictionary<string, string> NoTokens = new Dictionary<string, string>();

    private static IReadOnlyDictionary<string, string> TokensOf(DialogueText text, DialogueRequest req)
    {
        Dictionary<string, string>? map = null;
        foreach (var (literal, token) in text.Parts)
            if (literal == null && req[token] is { } value) (map ??= new(StringComparer.Ordinal))[DialogueNames.NameOf(token)] = value;
        return map ?? NoTokens;
    }

    // Tokens every line may use. Everything event specific comes from the detector.
    private void Fill(Pending p, Speaker a, Speaker? c, bool viewCt, in MatchView m)
    {
        var req = p.Req;
        req[Token.A] = a.Name;
        req[Token.B] = p.B?.Name;
        req[Token.C] = c?.Name;
        req[Token.E] = p.E?.Name;
        var subject = p.B ?? a;
        req[Token.Kills] = subject.Kills.ToString();
        req[Token.Deaths] = subject.Deaths.ToString();
        req[Token.Score] = viewCt ? $"{m.ScoreCt}-{m.ScoreT}" : $"{m.ScoreT}-{m.ScoreCt}";
        int streak = Math.Abs(viewCt ? m.StreakCt : m.StreakT);
        req[Token.Streak] = streak >= 2 ? streak.ToString() : null;
        int own = 0, foes = 0;
        for (int i = 0; i < p.Roster.Count; i++)
        {
            var s = p.Roster[i];
            if (_host.StateOf(s) != SpeakerState.Alive) continue;
            if (s.IsCt == viewCt) own++; else foes++;
        }
        req[Token.Alive] = own.ToString();
        req[Token.Foes] = foes.ToString();
    }

    private Cond Conditions(Pending p, Speaker a, in MatchView m)
    {
        Cond c = a.IsCt ? Cond.SideCt : Cond.SideT;
        int own = a.IsCt ? m.ScoreCt : m.ScoreT, other = a.IsCt ? m.ScoreT : m.ScoreCt;
        int diff = own - other, half = m.MaxRounds / 2;
        if (diff > 0) c |= Cond.ScoreAhead;
        if (diff < 0) c |= Cond.ScoreBehind;
        if (Math.Abs(diff) <= 2) c |= Cond.ScoreClose;
        if (diff >= 6) c |= Cond.ScoreBlowoutWin;
        if (diff <= -6) c |= Cond.ScoreBlowoutLoss;
        if (m.Round <= m.MaxRounds) // regulation only
        {
            if (own == half && other < half) c |= Cond.MatchPointUs;
            if (other == half && own < half) c |= Cond.MatchPointThem;
            c |= m.Round <= half ? Cond.FirstHalf : Cond.SecondHalf;
            if (m.Round == half || m.Round == m.MaxRounds) c |= Cond.LastRoundHalf;
        }
        if (m.PistolRound) c |= Cond.PistolRound;
        if (m.Round <= 3) c |= Cond.EarlyMatch;
        int streak = a.IsCt ? m.StreakCt : m.StreakT;
        if (streak >= 3) c |= Cond.WinStreak;
        if (streak <= -3) c |= Cond.LossStreak;
        if (m.BombPlanted) c |= Cond.BombPlanted;
        if (a.IsCt ? m.AwpCt : m.AwpT) c |= Cond.HaveAwp;
        if (_host.StateOf(a) == SpeakerState.Alive) c |= Cond.AAlive;
        int foes = 0;
        for (int i = 0; i < p.Roster.Count; i++)
            if (p.Roster[i].IsCt != a.IsCt && _host.StateOf(p.Roster[i]) == SpeakerState.Alive) foes++;
        if (foes == 1) c |= Cond.LastEnemy;
        if (int.TryParse(p.Req[Token.Hp], out int hp) && hp <= _schema.LowHp) c |= Cond.LowHp;
        var (kit, utility) = _host.GearOf(a);
        if (kit) c |= Cond.HaveKit;
        if (utility) c |= Cond.HaveUtil;
        var (aTop, aBottom) = Ranking(p.Roster, a);
        if (aTop) c |= Cond.ATopFrag;
        if (aBottom) c |= Cond.ABottomFrag;
        if (p.Req.SamePlaceAgain) c |= Cond.SamePlaceAgain;
        if (p.Req.Unseen) c |= Cond.Unseen;
        if (IsVague(a)) c |= Cond.Vague;
        if (p.B is { } b)
        {
            if (!b.IsBot) c |= Cond.BIsHuman;
            if (_host.StateOf(b) == SpeakerState.Alive) c |= Cond.BAlive;
            var (bTop, bBottom) = Ranking(p.Roster, b);
            if (bTop) c |= Cond.BTopFrag;
            if (bBottom) c |= Cond.BBottomFrag;
            if (p.Repeat) c |= Cond.BRepeat;
            if (Social.HasGrudge(a.Id, b.Id)) c |= Cond.Grudge;
            if (Social.AreBuddies(a.Id, b.Id)) c |= Cond.Buddies;
        }
        if (p.E is { } e && Social.AreRivals(a.Id, e.Id)) c |= Cond.Rival;
        return c;
    }

    // Only a clear lead counts: "top frag" with a tie or after two kills would be wrong.
    private static (bool Top, bool Bottom) Ranking(IReadOnlyList<Speaker> roster, Speaker s)
    {
        bool top = s.Kills >= 4, bottom = s.Deaths >= 4;
        int mates = 0;
        for (int i = 0; i < roster.Count; i++)
        {
            var x = roster[i];
            if (x.Id == s.Id || x.IsCt != s.IsCt) continue;
            mates++;
            if (x.Kills >= s.Kills) top = false;
            if (x.Kills <= s.Kills) bottom = false;
        }
        return (top && mates > 0, bottom && mates > 0);
    }

    private float Between(float lo, float hi) => lo + (float)_rng.NextDouble() * (hi - lo);
}
