namespace HumanBots;

// Anger by rank: how fast it grows, who says it and who acts on it. No game API in this file, so the rules can be tested offline.
// The numbers are estimates, like those in CommsRules.cs. See docs/INFORMATION.md.

// Something that really happened. Flags, because one line can fit several causes.
[Flags]
public enum TemperCause
{
    None = 0,
    DiedAlone = 1,       // died with no teammate anywhere near
    NoTrade = 2,         // a teammate next to him did not trade him
    Baited = 4,          // a teammate let others die and did no damage
    TeamHit = 8,
    TeamFlash = 16,
    TeamKill = 32,
    LossStreak = 64,
    LostClutch = 128,
    NoPlant = 256,       // the T side lost without ever planting
    MateSaved = 512,
    IgnoredCall = 1024,  // a teammate ignored the called plan
    EcoBroken = 2048,    // a teammate bought against the team eco
    PushedAlone = 4096,
    LateLurk = 8192,
    BadCall = 16384,     // the plan he argued against failed
    Whiff = 32768,       // much damage, no kill
    BadGame = 65536,     // many more deaths than kills
    Flamed = 131072
}

public enum TemperAct { SoloPush, Bait, NoRotate, KnifeOut, ForceBuy, NoDrop, EarlySave }

// Gain     = factor on everything that makes angry
// Decay    = factor on how fast it fades from round to round
// Voice    = chance to say it, before mood and streak
// Act      = chance per round that a tilted bot acts on it
// Topics   = anger topics per team and round, Lines = all anger lines per team and round. Both apart from calls and jokes.
// TeamActs = acts per team and round, Rest = rounds until the same bot may do something again
public readonly record struct TemperProfile(float Gain, float Decay, double Voice, double Act, int Topics, int Lines, int TeamActs, int Rest);

public static class TemperRules
{
    public const double MaxScale = 2.0;
    public const float WinRelief = 2f;   // a won round fixes a lot
    public const int ActWindow = 2;      // rounds an old cause still counts as a reason to act

    public static TemperProfile ProfileOf(InfoLevel level) => level switch
    {
        InfoLevel.Silent => new(1.35f, 0.80f, 0.36, 0.55, 2, 4, 2, 3),
        InfoLevel.Sparse => new(1.25f, 0.90f, 0.33, 0.45, 2, 4, 2, 3),
        InfoLevel.Basic => new(1.10f, 1.00f, 0.22, 0.26, 2, 4, 1, 4),
        InfoLevel.Good => new(0.90f, 1.25f, 0.10, 0.08, 1, 2, 1, 6),
        InfoLevel.Strong => new(0.70f, 1.60f, 0.04, 0.02, 1, 2, 1, 8),
        _ => new(0f, 2.00f, 0, 0, 0, 0, 0, 99)
    };

    // Calm players complain less, and a winning team has little to complain about. Streak: wins positive, losses negative.
    public static double VoiceChance(InfoLevel level, Mood mood, int streak) => ProfileOf(level).Voice
        * mood switch { Mood.Tilted => 1.35, Mood.Annoyed => 1.1, Mood.Hyped => 0.35, _ => 0.6 }
        * Pressure(streak);

    // A team that wins has little reason to fight itself.
    public static double Pressure(int streak) => streak switch { <= -2 => 1.1, -1 => 1.0, 0 => 0.7, 1 => 0.4, _ => 0.2 };

    // How likely somebody answers an angry line. The higher the rank, the more it is simply ignored.
    public static double Reply(InfoLevel level) => level switch
    {
        InfoLevel.Silent or InfoLevel.Sparse => 1.0,
        InfoLevel.Basic => 0.9,
        InfoLevel.Good => 0.6,
        InfoLevel.Strong => 0.4,
        _ => 0
    };

    // Which causes a situation needs. Lines about somebody need a cause he is responsible for, all others one the speaker suffered.
    public static TemperCause CausesOf(string situation) => situation switch
    {
        "strat.no_trade" => TemperCause.NoTrade,
        "strat.bait" => TemperCause.Baited | TemperCause.NoTrade,
        "strat.solo_push" => TemperCause.PushedAlone,
        "strat.ignored_plan" => TemperCause.IgnoredCall,
        "strat.eco_broken" => TemperCause.EcoBroken,
        "strat.save_flame" => TemperCause.MateSaved,
        "strat.lurk_late" => TemperCause.LateLurk,
        "strat.told_you" => TemperCause.BadCall,
        "strat.clutch_blame" => TemperCause.LostClutch,
        "strat.no_plant" => TemperCause.NoPlant,
        "drama.team_damage" => TemperCause.TeamHit,
        "drama.team_flash" => TemperCause.TeamFlash,
        "drama.team_kill" => TemperCause.TeamKill,
        "tilt.died_alone" => TemperCause.DiedAlone,
        "tilt.loss_streak" => TemperCause.LossStreak,
        "tilt.whiff" => TemperCause.Whiff,
        "tilt.bad_stats" => TemperCause.BadGame,
        "tilt.give_up" => TemperCause.LossStreak,
        "tilt.fed_up" or "tilt.own_way" or "tilt.own_buy" or "tilt.no_drop" => Any,
        _ => TemperCause.None // answers only: they need an angry line before them
    };

    public const TemperCause Any = (TemperCause)0x3FFFF;

    // A tilted bot does what fits his character. 0 = never.
    public static double Taste(TemperAct act, Persona tags)
    {
        if ((tags & Persona.Igl) != 0) return 0; // the caller keeps the team together
        bool ego = (tags & Persona.Ego) != 0;
        double w = act switch
        {
            TemperAct.SoloPush => (tags & (Persona.Hero | Persona.Entry | Persona.Aggressive)) != 0 ? 1.5 : 0.8,
            TemperAct.Bait => (tags & Persona.Baiter) != 0 ? 2.0 : (tags & (Persona.Entry | Persona.Hero)) != 0 ? 0.2 : 0.6,
            TemperAct.NoRotate => (tags & Persona.Defensive) != 0 ? 1.4 : 0.8,
            TemperAct.KnifeOut => 0.6,
            TemperAct.ForceBuy => (tags & Persona.Forcer) != 0 ? 1.8 : (tags & Persona.Awper) != 0 ? 1.2 : 0.8,
            TemperAct.NoDrop => ego ? 1.4 : 0.8,
            _ => (tags & Persona.Baiter) != 0 ? 1.6 : (tags & Persona.Hero) != 0 ? 0.4 : 0.8
        };
        return w * (ego ? 1.3 : (tags & Persona.Support) != 0 ? 0.5 : 1.0);
    }

    public static double ActChance(InfoLevel level, Mood mood, TemperAct act, Persona tags, int streak = -1) =>
        Math.Min(0.9, ProfileOf(level).Act * Math.Min(1.0, Pressure(streak)) * mood switch { Mood.Tilted => 1.0, Mood.Annoyed => 0.4, _ => 0 } * Taste(act, tags));

    // "SoloPush" -> "solo_push", for the log.
    public static string NameOf<T>(T value) where T : struct, Enum =>
        string.Concat(value.ToString().Select((c, i) => char.IsUpper(c) ? (i > 0 ? "_" : "") + char.ToLowerInvariant(c) : c.ToString()));
}

// What happened to whom in the last rounds, and who was responsible (-1 = nobody in particular).
public sealed class TemperLog
{
    private const int Keep = 4;
    private readonly List<(int Round, TemperCause Cause, int Victim, int By)> _facts = new();
    private int _round;

    public void Reset() { _facts.Clear(); _round = 0; }
    public void NextRound() { _round++; _facts.RemoveAll(f => _round - f.Round > Keep); }
    public void Forget(int id) => _facts.RemoveAll(f => f.Victim == id || f.By == id);

    public void Note(TemperCause cause, int victim, int by = -1)
    {
        if (cause == TemperCause.None || (victim >= 0 && victim == by)) return;
        if (!_facts.Contains((_round, cause, victim, by))) _facts.Add((_round, cause, victim, by));
    }

    // This round or the one before: talk in the freeze time is about the last round.
    public bool Did(int by, TemperCause causes) => by >= 0 && _facts.Exists(f => f.By == by && (f.Cause & causes) != 0 && _round - f.Round <= 1);
    public bool Suffered(int victim, TemperCause causes) => victim >= 0 && _facts.Exists(f => f.Victim == victim && (f.Cause & causes) != 0 && _round - f.Round <= 1);

    // The latest thing that made this player angry. What a teammate did hurts more than the score. None = he has no reason.
    public TemperCause Latest(int victim)
    {
        var general = TemperCause.None;
        for (int i = _facts.Count - 1; i >= 0; i--)
        {
            var f = _facts[i];
            if (f.Victim != victim || _round - f.Round > TemperRules.ActWindow) continue;
            if (f.Cause is not (TemperCause.LossStreak or TemperCause.BadGame)) return f.Cause;
            if (general == TemperCause.None) general = f.Cause;
        }
        return general;
    }
}

public readonly record struct TemperBot(int Id, bool IsCt, InfoLevel Level, Mood Mood, Persona Tags, TemperCause Cause, int Streak = -1);

// Decides who does something selfish this round. It never knows what an act means in the game, only whether it is allowed.
public sealed class TemperDirector(Random rng)
{
    private readonly Dictionary<int, (TemperAct Act, TemperCause Cause)> _active = new();
    private readonly Dictionary<int, int> _lastRound = new();
    private readonly HashSet<(int Id, TemperAct Act)> _rolled = new();
    private readonly int[] _teamActs = new int[2];
    private int _round;

    public double Scale { get; set; } = 1.0; // humanbots_temper, 0 = off

    public void Reset() { _active.Clear(); _lastRound.Clear(); _rolled.Clear(); Array.Clear(_teamActs); _round = 0; }

    public void BeginRound()
    {
        _round++;
        _active.Clear();
        _rolled.Clear();
        Array.Clear(_teamActs);
    }

    public void Forget(int id) { _active.Remove(id); _lastRound.Remove(id); }

    public TemperAct? ActOf(int id) => _active.TryGetValue(id, out var a) ? a.Act : null;
    public bool Is(int id, TemperAct act) => _active.TryGetValue(id, out var a) && a.Act == act;
    public void Stop(int id) => _active.Remove(id);
    public IReadOnlyList<int> Acting => _active.Keys.ToList();

    // Angry, with a reason, rested, and the team has not had enough of it this round.
    public bool Allowed(in TemperBot bot)
    {
        var p = TemperRules.ProfileOf(bot.Level);
        return Scale > 0 && p.Act > 0 && bot.Mood is Mood.Annoyed or Mood.Tilted && bot.Cause != TemperCause.None
            && !_active.ContainsKey(bot.Id) && _teamActs[bot.IsCt ? 1 : 0] < p.TeamActs
            && (!_lastRound.TryGetValue(bot.Id, out int last) || _round - last > p.Rest);
    }

    // One roll per bot, act and round, however often the game asks.
    public bool Try(in TemperBot bot, TemperAct act)
    {
        if (!Allowed(bot) || !_rolled.Add((bot.Id, act))) return false;
        if (rng.NextDouble() >= Math.Min(0.9, TemperRules.ActChance(bot.Level, bot.Mood, act, bot.Tags, bot.Streak) * Scale)) return false;
        _active[bot.Id] = (act, bot.Cause);
        _lastRound[bot.Id] = _round;
        _teamActs[bot.IsCt ? 1 : 0]++;
        return true;
    }

    // Several acts fit: the character picks one, then the usual roll decides.
    public TemperAct? Pick(in TemperBot bot, params ReadOnlySpan<TemperAct> possible)
    {
        if (!Allowed(bot)) return null;
        double total = 0;
        TemperAct? pick = null;
        foreach (var act in possible)
        {
            double w = TemperRules.Taste(act, bot.Tags);
            total += w;
            if (w > 0 && rng.NextDouble() * total < w) pick = act;
        }
        return pick is { } chosen && Try(bot, chosen) ? chosen : null;
    }
}
