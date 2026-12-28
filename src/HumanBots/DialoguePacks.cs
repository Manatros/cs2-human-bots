using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HumanBots;

// Schema and dialogue packs: everything the engine reads from JSON. Pure C#, no game access.

public enum DialogueClass { Info, Plan, Micro, Social } // also the priority order
public enum RoundPhase { Freeze, Live, Over }
public enum ClutchVoice { None, Solo, Dead }

public enum Token { A, B, C, E, Place, Site, Alt, Weapon, Hp, Dmg, N, Kills, Deaths, Score, Streak, Secs, Alive, Foes }

[Flags]
public enum Cond : ulong
{
    None = 0,
    ScoreAhead = 1ul << 0, ScoreBehind = 1ul << 1, ScoreClose = 1ul << 2, ScoreBlowoutWin = 1ul << 3, ScoreBlowoutLoss = 1ul << 4,
    MatchPointUs = 1ul << 5, MatchPointThem = 1ul << 6, PistolRound = 1ul << 7, FirstHalf = 1ul << 8, SecondHalf = 1ul << 9,
    LastRoundHalf = 1ul << 10, EarlyMatch = 1ul << 11, WinStreak = 1ul << 12, LossStreak = 1ul << 13, BombPlanted = 1ul << 14,
    HaveAwp = 1ul << 15, BIsHuman = 1ul << 16, BTopFrag = 1ul << 17, BBottomFrag = 1ul << 18, ATopFrag = 1ul << 19,
    ABottomFrag = 1ul << 20, BRepeat = 1ul << 21, Grudge = 1ul << 22, Buddies = 1ul << 23, Rival = 1ul << 24,
    SamePlaceAgain = 1ul << 25, AAlive = 1ul << 26, BAlive = 1ul << 27, SideT = 1ul << 28, SideCt = 1ul << 29,
    LastEnemy = 1ul << 30, LowHp = 1ul << 31, HaveKit = 1ul << 32, HaveUtil = 1ul << 33, Unseen = 1ul << 34, Vague = 1ul << 35
}

// snake_case names used in JSON, derived from the enums. The tests compare them with schema.json.
public static class DialogueNames
{
    public static readonly Dictionary<string, Cond> Conditions = Map<Cond>();
    public static readonly Dictionary<string, Persona> PersonaTags = Map<Persona>();
    public static readonly Dictionary<string, Token> Tokens = Map<Token>();
    public static readonly Dictionary<string, Mood> Moods = Map<Mood>();
    public static readonly Dictionary<string, DialogueTier> Tiers = Map<DialogueTier>();

    private static readonly string[] TokenNames = Tokens.OrderBy(t => (int)t.Value).Select(t => t.Key).ToArray();
    public static string NameOf(Token token) => TokenNames[(int)token];

    private static Dictionary<string, T> Map<T>() where T : struct, Enum
    {
        var map = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var value in Enum.GetValues<T>())
        {
            string name = value.ToString();
            if (name == "None") continue;
            var sb = new StringBuilder(name.Length + 4);
            for (int i = 0; i < name.Length; i++)
            {
                if (i > 0 && char.IsUpper(name[i])) sb.Append('_');
                sb.Append(char.ToLowerInvariant(name[i]));
            }
            map[sb.ToString()] = value;
        }
        return map;
    }
}

// ======================================================================
// Schema (schema.json): what exists and how each situation is paced
// ======================================================================

public sealed class SituationSpec
{
    public required string Name { get; init; }
    public bool AllChat { get; init; }
    public DialogueClass Class { get; init; } = DialogueClass.Social;
    public int TierMask { get; init; } = 0b1111;
    public double[] Chance { get; init; } = [1, 1, 1, 1];
    public int CooldownRounds { get; init; }
    public string Group { get; init; } = "";
    public string Lead { get; init; } = "";
    public Persona NotFor { get; init; }
    public ClutchVoice Clutch { get; init; }
    public int PhaseMask { get; init; } = 0b111;
    public string Effect { get; init; } = "";
    public string Voice { get; init; } = "";
    public bool Force { get; init; }
    public Token? Must { get; init; } // when this fact is known, only lines that say it are used
    public bool NeedsPlan { get; init; }       // only makes sense when somebody called a plan this round
    public bool Spot { get; init; }            // reports a position for the first time, so once per contact is enough
    public double Share { get; set; } = 1.0;  // part of the shared contacts that get this line (rank based comms)
    public bool Temper { get; init; }          // anger and blame: own budget and a real cause, see TemperRules.cs
    public (string Situation, double[] Chance)[] Follow { get; init; } = [];

    public bool Allows(DialogueTier tier) => (TierMask & (1 << (int)tier)) != 0;
    public bool Allows(RoundPhase phase) => (PhaseMask & (1 << (int)phase)) != 0;
}

public sealed class DialogueSchema
{
    public Dictionary<string, SituationSpec> Situations { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Voices { get; } = new(StringComparer.Ordinal);
    public List<(string Prefix, Regex Pattern, Cond Require, Cond Forbid)> Guards { get; } = new();
    public int MaxLength { get; private set; } = 64;
    public int LowHp { get; private set; } = 25;

    private static readonly Dictionary<string, RoundPhase> PhaseNames = new()
        { ["freeze"] = RoundPhase.Freeze, ["live"] = RoundPhase.Live, ["over"] = RoundPhase.Over };

    public static DialogueSchema Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var limits = root.GetProperty("limits");
        var schema = new DialogueSchema { MaxLength = limits.GetProperty("maxLength").GetInt32(), LowHp = limits.GetProperty("lowHp").GetInt32() };
        foreach (var v in root.GetProperty("voices").EnumerateArray()) schema.Voices.Add(v.GetString()!);
        foreach (var g in root.GetProperty("guards").EnumerateArray())
        {
            var (require, forbid) = DialogueLibrary.ReadConditions(g, "when");
            schema.Guards.Add((g.GetProperty("situations").GetString()!,
                new Regex(g.GetProperty("pattern").GetString()!, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), require, forbid));
        }
        foreach (var p in root.GetProperty("situations").EnumerateObject())
        {
            var s = p.Value;
            var cls = Enum.Parse<DialogueClass>(Str(s, "cls", "social"), ignoreCase: true);
            var follow = new List<(string, double[])>();
            if (s.TryGetProperty("follow", out var f))
                foreach (var x in f.EnumerateObject()) follow.Add((x.Name, Doubles(x.Value)));
            schema.Situations[p.Name] = new SituationSpec
            {
                Name = p.Name,
                AllChat = Str(s, "ch", "team") == "all",
                Class = cls,
                TierMask = Mask(s, "tiers", DialogueNames.Tiers, 0b1111),
                Chance = s.TryGetProperty("chance", out var c) ? Doubles(c) : [1, 1, 1, 1],
                CooldownRounds = s.TryGetProperty("cd", out var cd) ? cd.GetInt32() : cls == DialogueClass.Info ? 0 : 1,
                Group = Str(s, "grp", ""),
                Lead = Str(s, "lead", ""),
                NotFor = DialogueLibrary.ReadPersonas(s, "notFor"),
                Clutch = Enum.Parse<ClutchVoice>(Str(s, "clutch", "none"), ignoreCase: true),
                PhaseMask = Mask(s, "ph", PhaseNames, 0b111),
                Effect = Str(s, "fx", ""),
                Voice = Str(s, "voice", ""),
                Must = s.TryGetProperty("must", out var must) ? DialogueNames.Tokens[must.GetString()!] : null,
                Force = s.TryGetProperty("force", out var force) && force.GetBoolean(),
                NeedsPlan = s.TryGetProperty("needsPlan", out var needs) && needs.GetBoolean(),
                Spot = s.TryGetProperty("spot", out var spot) && spot.GetBoolean(),
                Share = s.TryGetProperty("share", out var share) ? share.GetDouble() : 1.0,
                Temper = s.TryGetProperty("temper", out var temper) && temper.GetBoolean(),
                Follow = follow.ToArray()
            };
        }
        return schema;
    }

    private static string Str(JsonElement e, string key, string fallback) =>
        e.TryGetProperty(key, out var v) ? v.GetString() ?? fallback : fallback;

    private static double[] Doubles(JsonElement e) => e.EnumerateArray().Select(x => x.GetDouble()).ToArray();

    private static int Mask<T>(JsonElement e, string key, Dictionary<string, T> names, int any) where T : struct, Enum
    {
        if (!e.TryGetProperty(key, out var list) || list.GetArrayLength() == 0) return any;
        int mask = 0;
        foreach (var x in list.EnumerateArray()) mask |= 1 << Convert.ToInt32(names[x.GetString()!]);
        return mask;
    }
}

// ======================================================================
// Packs
// ======================================================================

public sealed class DialogueText
{
    public required string Raw { get; init; }
    public required string Key { get; init; }      // identity for the match memory
    public required string Opening { get; init; }  // first word
    public required (string? Literal, Token Token)[] Parts { get; init; }
    public int LiteralLength { get; init; }
    public Cond Require { get; init; }
    public Cond Forbid { get; init; }
}

public sealed class DialogueTurn
{
    public char Role { get; init; } = 'a';
    public float DelayMin { get; init; } = 1.2f;
    public float DelayMax { get; init; } = 2.4f;
    public int MoodMask { get; init; } = 0b1111;
    public Persona Personas { get; init; }
    public double Chance { get; init; } = 1.0;
    public string Voice { get; init; } = "";
    public required DialogueText[] Texts { get; init; }
}

public sealed class DialogueEntry
{
    public required string Id { get; init; }
    public required SituationSpec Situation { get; init; }
    public int TierMask { get; init; } = 0b1111;
    public Cond Require { get; init; }
    public Cond Forbid { get; init; }
    public double Weight { get; init; } = 1.0;
    public double Specific { get; init; } = 1.0; // the more an entry asks for, the more it is worth when it fits
    public required DialogueTurn[] Turns { get; init; }
    public bool IsExchange => Turns.Length > 1;
}

public sealed class DialogueLibrary
{
    private readonly DialogueSchema _schema;
    private readonly Dictionary<string, List<DialogueEntry>> _bySituation = new(StringComparer.Ordinal);
    private readonly HashSet<string> _vague = new(StringComparer.Ordinal); // situations with lines for beginners
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private static readonly List<DialogueEntry> Nothing = new();

    public DialogueLibrary(DialogueSchema schema) => _schema = schema;

    public int EntryCount { get; private set; }
    public int TextCount { get; private set; }
    public bool HasVague(string situation) => _vague.Contains(situation);
    public List<DialogueEntry> For(string situation) => _bySituation.GetValueOrDefault(situation) ?? Nothing;

    // Never throws: a missing folder, a broken file or a broken entry is one warning each.
    public void LoadFolder(string folder, Action<string> warn, string language = "en")
    {
        string[] files;
        try { files = Directory.GetFiles(folder, "*.json"); }
        catch (Exception ex) { warn($"dialogue folder not readable ({ex.GetType().Name}), bots stay quiet"); return; }
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            string name = Path.GetFileName(file);
            try { LoadPack(name, File.ReadAllText(file), warn, language); }
            catch (Exception ex) { warn($"dialogue pack {name} skipped: {ex.Message}"); }
        }
    }

    public void LoadPack(string name, string json, Action<string> warn, string language = "en")
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, JsonOptions); }
        catch (JsonException ex) { warn($"dialogue pack {name} skipped: {ex.Message}"); return; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { warn($"dialogue pack {name} skipped: top level must be an object"); return; }
            if (root.TryGetProperty("lang", out var lang) && lang.ValueKind == JsonValueKind.String && lang.GetString() != language) return;
            ReadList(root, "lines", name, warn);
            ReadList(root, "exchanges", name, warn);
        }
    }

    private void ReadList(JsonElement root, string key, string pack, Action<string> warn)
    {
        if (!root.TryGetProperty(key, out var list)) return;
        if (list.ValueKind != JsonValueKind.Array) { warn($"dialogue pack {pack}: '{key}' must be an array"); return; }
        int index = 0;
        foreach (var e in list.EnumerateArray())
        {
            string id = $"{key}[{index++}]";
            try
            {
                if (e.TryGetProperty("id", out var idProp) && idProp.GetString() is { Length: > 0 } given) id = given;
                var entry = ReadEntry(e, id, exchange: key == "exchanges");
                if (!_bySituation.TryGetValue(entry.Situation.Name, out var bucket))
                    _bySituation[entry.Situation.Name] = bucket = new List<DialogueEntry>();
                bucket.Add(entry);
                if ((entry.Require & Cond.Vague) != 0) _vague.Add(entry.Situation.Name);
                EntryCount++;
                foreach (var t in entry.Turns) TextCount += t.Texts.Length;
            }
            catch (Exception ex) { warn($"dialogue pack {pack} entry '{id}' skipped: {ex.Message}"); }
        }
    }

    private DialogueEntry ReadEntry(JsonElement e, string id, bool exchange)
    {
        string situation = e.GetProperty("situation").GetString() ?? "";
        if (!_schema.Situations.TryGetValue(situation, out var spec)) throw new FormatException($"unknown situation '{situation}'");
        var (require, forbid) = ReadConditions(e, "when");
        double weight = e.TryGetProperty("weight", out var w) ? Math.Clamp(w.GetDouble(), 0.1, 5.0) : 1.0;

        DialogueTurn[] turns;
        if (!exchange) turns = [ReadTurn(e, spec, first: true)];
        else
        {
            turns = e.GetProperty("turns").EnumerateArray().Select((t, i) => ReadTurn(t, spec, first: i == 0)).ToArray();
            if (turns.Length is < 2 or > 5) throw new FormatException("an exchange needs 2 to 5 turns");
            if (turns[0].Role != 'a') throw new FormatException("the first turn must be speaker 'a'");
        }
        int asks = System.Numerics.BitOperations.PopCount((ulong)require) + (forbid != 0 ? 1 : 0)
                 + (turns[0].MoodMask != 0b1111 ? 1 : 0) + (turns[0].Personas != 0 ? 1 : 0);
        return new DialogueEntry
        {
            Id = id,
            Situation = spec,
            TierMask = ReadMask(e, "tiers", DialogueNames.Tiers),
            Require = require,
            Forbid = forbid,
            Weight = weight,
            Specific = 1.0 + 0.4 * asks,
            Turns = turns
        };
    }

    private DialogueTurn ReadTurn(JsonElement e, SituationSpec spec, bool first)
    {
        string role = e.TryGetProperty("speaker", out var sp) ? sp.GetString() ?? "a" : "a";
        if (role is not ("a" or "b" or "c" or "e")) throw new FormatException($"unknown speaker '{role}'");
        if (role == "e" && !spec.AllChat) throw new FormatException("speaker 'e' is only possible in all chat");
        string voice = e.TryGetProperty("voice", out var v) ? v.GetString() ?? "" : "";
        if (voice.Length > 0 && !_schema.Voices.Contains(voice)) throw new FormatException($"unknown voice '{voice}'");
        float lo = 1.2f, hi = 2.4f;
        if (e.TryGetProperty("delay", out var d))
        {
            lo = Math.Clamp(d[0].GetSingle(), 0f, 15f);
            hi = Math.Clamp(d[1].GetSingle(), lo, 15f);
        }
        var text = e.GetProperty("text");
        string[] raws = text.ValueKind == JsonValueKind.String
            ? [text.GetString()!]
            : text.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
        var texts = raws.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => ReadText(r.Trim(), spec)).ToArray();
        if (texts.Length == 0) throw new FormatException("no text");
        return new DialogueTurn
        {
            Role = role[0],
            DelayMin = lo,
            DelayMax = hi,
            MoodMask = ReadMask(e, "moods", DialogueNames.Moods),
            Personas = ReadPersonas(e, "personas"),
            Chance = !first && e.TryGetProperty("chance", out var c) ? Math.Clamp(c.GetDouble(), 0, 1) : 1.0,
            Voice = voice,
            Texts = texts
        };
    }

    private DialogueText ReadText(string raw, SituationSpec spec)
    {
        var parts = new List<(string?, Token)>();
        int literal = 0, pos = 0;
        while (pos < raw.Length)
        {
            int open = raw.IndexOf('{', pos);
            string lit = open < 0 ? raw[pos..] : raw[pos..open];
            if (lit.Length > 0) { parts.Add((lit, default)); literal += lit.Length; }
            if (open < 0) break;
            int close = raw.IndexOf('}', open);
            if (close < 0) throw new FormatException($"open token in '{raw}'");
            string token = raw[(open + 1)..close];
            if (!DialogueNames.Tokens.TryGetValue(token, out var t)) throw new FormatException($"unknown token '{{{token}}}'");
            parts.Add((null, t));
            pos = close + 1;
        }
        Cond require = 0, forbid = 0;
        foreach (var g in _schema.Guards)
        {
            if (!spec.Name.StartsWith(g.Prefix, StringComparison.Ordinal) || !g.Pattern.IsMatch(raw)) continue;
            require |= g.Require;
            forbid |= g.Forbid;
        }
        return new DialogueText
        {
            Raw = raw, Key = Normalize(raw), Opening = OpeningOf(raw), Parts = parts.ToArray(),
            LiteralLength = literal, Require = require, Forbid = forbid
        };
    }

    // "nt!!" and "NT" are the same text for a human reader.
    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        bool gap = false;
        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c) || c is '{' or '}' or '\'')
            {
                if (gap && sb.Length > 0) sb.Append(' ');
                gap = false;
                sb.Append(char.ToLowerInvariant(c));
            }
            else gap = true;
        }
        return sb.Length > 0 ? sb.ToString() : text;
    }

    public static string OpeningOf(string text)
    {
        string key = Normalize(text);
        int space = key.IndexOf(' ');
        return space < 0 ? key : key[..space];
    }

    internal static (Cond Require, Cond Forbid) ReadConditions(JsonElement e, string key)
    {
        Cond require = 0, forbid = 0;
        if (!e.TryGetProperty(key, out var list)) return (require, forbid);
        foreach (var x in list.EnumerateArray())
        {
            string name = x.GetString() ?? "";
            bool negate = name.StartsWith('!');
            if (!DialogueNames.Conditions.TryGetValue(negate ? name[1..] : name, out var c)) throw new FormatException($"unknown condition '{name}'");
            if (negate) forbid |= c; else require |= c;
        }
        return (require, forbid);
    }

    internal static Persona ReadPersonas(JsonElement e, string key)
    {
        Persona tags = 0;
        if (!e.TryGetProperty(key, out var list)) return tags;
        foreach (var x in list.EnumerateArray())
            tags |= DialogueNames.PersonaTags.TryGetValue(x.GetString() ?? "", out var p) ? p : throw new FormatException($"unknown persona '{x}'");
        return tags;
    }

    private static int ReadMask<T>(JsonElement e, string key, Dictionary<string, T> names) where T : struct, Enum
    {
        if (!e.TryGetProperty(key, out var list) || list.GetArrayLength() == 0) return 0b1111;
        int mask = 0;
        foreach (var x in list.EnumerateArray())
            mask |= 1 << Convert.ToInt32(names.TryGetValue(x.GetString() ?? "", out var v) ? v : throw new FormatException($"unknown value '{x}' in '{key}'"));
        return mask;
    }
}

// ======================================================================
// Round rules and names people really type
// ======================================================================

public static class RoundRules
{
    // A pistol round is the first round of a half in regulation. A broke team or an overtime half is not one.
    public static bool IsPistolRound(int roundsPlayed, int maxRounds, bool halftime = true)
    {
        if (roundsPlayed == 0) return true;
        return halftime && maxRounds >= 2 && maxRounds % 2 == 0 && roundsPlayed == maxRounds / 2;
    }

    // "Lost to an eco" is only certain if the killfeed showed nothing but pistols and knives.
    public static bool LooksLikeEco(int kills, int pistolKills) => kills >= 3 && pistolKills == kills;

    // Blame for the last one standing: no damage at all, let a teammate next to him die untraded, and was not left alone in a clutch.
    public static bool Baited(bool damaged, int untraded, bool clutcher) => !damaged && untraded >= 1 && !clutcher;
}

public static class PlaceNames
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BombsiteA"] = "A site", ["BombsiteB"] = "B site", ["CTSpawn"] = "CT spawn", ["TSpawn"] = "T spawn",
        ["TopofMid"] = "top mid", ["TopMid"] = "top mid", ["Middle"] = "mid", ["Catwalk"] = "catwalk", ["Apartments"] = "apartments",
        ["UpperTunnel"] = "upper tunnel", ["LowerTunnel"] = "lower tunnel", ["SnipersNest"] = "sniper nest"
    };

    // places.json: names per map, for areas whose NAV name nobody would say.
    private static Dictionary<string, Dictionary<string, string>> _maps = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, string>? _map;

    public static void Load(string json)
    {
        _maps = new(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        foreach (var map in doc.RootElement.EnumerateObject())
            if (map.Value.ValueKind == JsonValueKind.Object)
                _maps[map.Name] = map.Value.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.OrdinalIgnoreCase);
    }

    // The longest key that starts the map name wins, so "airport_" also covers new versions of a map.
    public static void UseMap(string name)
    {
        string? key = _maps.Keys.Where(k => name.StartsWith(k, StringComparison.OrdinalIgnoreCase)).MaxBy(k => k.Length);
        _map = key != null ? _maps[key] : null;
        Cache.Clear();
    }

    // Words that come after the site letter when people talk: "LongA" -> "A long". Others keep their order: "under A".
    private static readonly HashSet<string> SiteFirst = new(StringComparer.Ordinal)
        { "long", "short", "ramp", "main", "site", "doors", "door", "tunnel", "tunnels", "lobby", "halls", "hall", "heaven", "stairs", "yard", "apartments" };

    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.Ordinal);

    // Turns NAV place tokens ("BackofB", "ARamp", "OutsideLong") into what a player would type. Works for custom maps.
    public static string Format(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return Cache.TryGetValue(raw, out var hit) ? hit : Cache.GetOrAdd(raw, Build(raw.Trim()));
    }

    private static string Build(string s)
    {
        if (s.Equals("None", StringComparison.OrdinalIgnoreCase) || s.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
            || s.Equals("invalid", StringComparison.OrdinalIgnoreCase)) return "";
        string bare = s.Replace(" ", "").Replace("_", "");
        if (_map?.GetValueOrDefault(bare) is { Length: > 0 } local) return local;
        if (Known.TryGetValue(bare, out var known)) return known;

        var words = Split(s);
        for (int i = words.Count - 1; i >= 0; i--)
        {
            // "Backof", "Sideof": the token glues the preposition to the word.
            if (words[i] is not ("backof" or "topof" or "sideof" or "frontof" or "bottomof")) continue;
            words[i] = words[i][..^2];
            words.Insert(i + 1, "of");
        }
        if (words.Count == 2 && words[1] is "A" or "B" && SiteFirst.Contains(words[0])) (words[0], words[1]) = (words[1], words[0]);
        return string.Join(' ', words);
    }

    private static List<string> Split(string s)
    {
        var words = new List<string>();
        int start = 0;
        void Add(int end)
        {
            if (end > start) words.Add(Case(s[start..end]));
        }
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is ' ' or '_' or '-') { Add(i); start = i + 1; continue; }
            if (i == start) continue;
            bool lowerToUpper = char.IsUpper(c) && !char.IsUpper(s[i - 1]);
            bool lastOfCaps = char.IsUpper(c) && char.IsUpper(s[i - 1]) && i + 1 < s.Length && char.IsLower(s[i + 1]);
            bool digit = char.IsDigit(c) != char.IsDigit(s[i - 1]);
            if (lowerToUpper || lastOfCaps || digit) { Add(i); start = i; }
        }
        Add(s.Length);
        return words;
    }

    // Site letters and team names stay upper case, everything else is typed lower case.
    private static string Case(string w)
    {
        string up = w.ToUpperInvariant();
        return up is "A" or "B" or "C" or "T" or "CT" ? up : w.ToLowerInvariant();
    }

    // What somebody says who does not know the callouts yet. Takes the formatted name; null when even that is too much.
    public static string? Coarse(string? place)
    {
        if (string.IsNullOrEmpty(place)) return null;
        var words = place.Split(' ');
        if (words.Contains("spawn")) return "spawn";
        if (words.Contains("A")) return "A";
        if (words.Contains("B")) return "B";
        return words.Contains("mid") ? "mid" : null;
    }

    public static string SiteOf(string? raw) => Format(raw) switch { "A site" => "A", "B site" => "B", _ => "" };
}

public static class WeaponNames
{
    public static string Short(string? weapon)
    {
        if (string.IsNullOrEmpty(weapon)) return "";
        string w = weapon.StartsWith("weapon_", StringComparison.Ordinal) ? weapon["weapon_".Length..] : weapon;
        if (IsKnife(w)) return "knife";
        return w switch
        {
            "ak47" => "ak", "m4a1" or "m4a1_silencer" => "m4", "ssg08" => "scout", "deagle" => "deag", "galilar" => "galil",
            "sg556" => "krieg", "usp_silencer" => "usp", "hkp2000" => "p2k", "fiveseven" => "five7", "elite" => "dualies",
            "cz75a" => "cz", "revolver" => "r8", "scar20" or "g3sg1" => "auto", "ump45" => "ump", "mp5sd" => "mp5",
            "xm1014" => "xm", "taser" => "zeus", "hegrenade" => "nade", "inferno" or "molotov" or "incgrenade" => "molly",
            "flashbang" => "flash", "smokegrenade" => "smoke",
            _ => w.ToLowerInvariant()
        };
    }

    public static bool IsKnife(string weapon) =>
        weapon.Contains("knife", StringComparison.OrdinalIgnoreCase) || weapon.Contains("bayonet", StringComparison.OrdinalIgnoreCase);
}
