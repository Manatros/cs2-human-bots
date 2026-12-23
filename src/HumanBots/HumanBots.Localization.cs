using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Commands;

namespace HumanBots;

// Translates finished English lines. The key is the English text; variable parts are named placeholders, for example
// "1 {place}, lit {dmg}". A line without a translation stays English, so new lines never break anything.
internal sealed class LineTranslator
{
    private sealed record Template(Regex Pattern, string Translation, int Literals);

    private sealed class Language
    {
        public required Dictionary<string, string> Lines { get; init; }
        public readonly Dictionary<string, string> Exact = new(StringComparer.Ordinal);
        public readonly List<Template> Templates = [];
        public readonly List<(string Key, string Translation)> Prefixes = [];
    }

    private const string Joiner = " — ";
    private static readonly Regex Placeholder = new(@"\{([a-z0-9]+)\}", RegexOptions.CultureInvariant);
    private readonly Dictionary<string, Language> _languages = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> Codes => _languages.Keys.Prepend("en").OrderBy(c => c, StringComparer.Ordinal);

    public void Load(string directory, Action<string> warn)
    {
        _languages.Clear();
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.GetFiles(directory, "*.json"))
        {
            try
            {
                var lines = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file, Encoding.UTF8));
                if (lines != null) _languages[Path.GetFileNameWithoutExtension(file)] = Build(lines);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                warn($"WARNING translation {Path.GetFileName(file)} skipped: {ex.Message}");
            }
        }
    }

    private static Language Build(Dictionary<string, string> lines)
    {
        var language = new Language { Lines = lines };
        foreach (var (key, translation) in lines)
        {
            if (string.IsNullOrWhiteSpace(translation)) continue;
            if (key.EndsWith(',')) language.Prefixes.Add((key + " ", translation[^1] is '\uFF0C' or '\u3001' ? translation : translation + " ")); // no space after a CJK comma
            else if (!Placeholder.IsMatch(key)) language.Exact[key] = translation;
            else language.Templates.Add(new Template(ToPattern(key), translation, Placeholder.Replace(key, "").Length));
        }
        // The most specific template wins: "1 {place}, lit {dmg}" before "contact {place}".
        language.Templates.Sort((a, b) => b.Literals.CompareTo(a.Literals));
        return language;
    }

    private static Regex ToPattern(string key)
    {
        var pattern = new StringBuilder("^");
        int at = 0;
        foreach (Match m in Placeholder.Matches(key))
        {
            pattern.Append(Regex.Escape(key[at..m.Index]));
            string name = m.Groups[1].Value;
            string value = name switch
            {
                "n" or "hp" or "dmg" => "[0-9]+",
                "site" or "site2" => "A|B|Mid",
                "team" => "T|CT",
                _ => ".+?"
            };
            pattern.Append($"(?<{name}>{value})");
            at = m.Index + m.Length;
        }
        pattern.Append(Regex.Escape(key[at..])).Append('$');
        return new Regex(pattern.ToString(), RegexOptions.CultureInvariant | RegexOptions.Singleline);
    }

    // "auto" is not a code here. Returns null for unknown languages.
    public string? Match(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        code = code.Trim().Replace('_', '-');
        if (code.Equals("en", StringComparison.OrdinalIgnoreCase) || code.StartsWith("en-", StringComparison.OrdinalIgnoreCase)) return "en";
        var exact = _languages.Keys.FirstOrDefault(k => k.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        string neutral = code.Split('-')[0];
        return _languages.Keys.FirstOrDefault(k => k.Split('-')[0].Equals(neutral, StringComparison.OrdinalIgnoreCase));
    }

    public string Translate(string code, string text)
    {
        if (!_languages.TryGetValue(code, out var language)) return text;
        if (Single(language, text) is { } whole) return whole;

        // "pistol round — <plan>" and "<death info> — <clutch call>" are two lines in one.
        int split = text.LastIndexOf(Joiner, StringComparison.Ordinal);
        if (split > 0)
            return Translate(code, text[..split]) + Joiner + Translate(code, text[(split + Joiner.Length)..]);
        foreach (var (key, translation) in language.Prefixes)
            if (text.StartsWith(key, StringComparison.Ordinal)) return translation + Translate(code, text[key.Length..]);
        return text;
    }

    // For callers that still have the template and its values: no guessing which part of the line is a name.
    public string Render(string code, string template, IReadOnlyDictionary<string, string> tokens)
    {
        string text = _languages.TryGetValue(code, out var language) && language.Lines.TryGetValue(template, out var translation)
            && !string.IsNullOrWhiteSpace(translation) ? translation : template;
        return Placeholder.Replace(text, m => tokens.TryGetValue(m.Groups[1].Value, out var value) ? value : m.Value);
    }

    private static string? Single(Language language, string text)
    {
        if (language.Exact.TryGetValue(text, out var exact)) return exact;
        foreach (var template in language.Templates)
        {
            var match = template.Pattern.Match(text);
            if (!match.Success || match.Groups.Values.Any(g => g.Name != "0" && g.Value.Contains(Joiner, StringComparison.Ordinal))) continue;
            return Placeholder.Replace(template.Translation, m =>
            {
                var group = match.Groups[m.Groups[1].Value];
                if (!group.Success) return m.Value;
                // Values such as "an AK" or "paced" have their own entry. Player names, places and numbers are kept.
                return group.Name is "gun" or "state" or "info" ? language.Exact.GetValueOrDefault(group.Value, group.Value) : group.Value;
            });
        }
        return null;
    }
}

public sealed partial class HumanBotsPlugin
{
    private const string ReplyTag = "[HumanBots] ";
    private readonly LineTranslator _translator = new();
    private string _language = "auto";

    private void LoadTranslations()
    {
        _translator.Load(Path.Combine(ModuleDirectory, "translations"), Log);
        Log($"languages: {string.Join(", ", _translator.Codes)}");
    }

    // A fixed language applies to everybody. "auto" follows each player's CounterStrikeSharp language (!lang).
    private string LanguageFor(CCSPlayerController? player)
    {
        if (_language != "auto") return _language;
        if (player == null || !player.IsValid) return "en";
        try { return _translator.Match(player.GetLanguage().Name) ?? "en"; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return "en"; }
    }

    private string Localize(CCSPlayerController? player, string text, IReadOnlyDictionary<string, string>? tokens = null)
    {
        string code = LanguageFor(player);
        if (tokens != null) return _translator.Render(code, text, tokens);
        if (code == "en") return text;
        return text.StartsWith(ReplyTag, StringComparison.Ordinal)
            ? ReplyTag + _translator.Translate(code, text[ReplyTag.Length..])
            : _translator.Translate(code, text);
    }

    // Server logs stay English; tools/metrics_ext.py and bug reports rely on that.
    private string English(string text, IReadOnlyDictionary<string, string>? tokens) =>
        tokens == null ? text : _translator.Render("en", text, tokens);

    private void Answer(CommandInfo cmd, string text) => cmd.ReplyToCommand(Localize(cmd.CallingPlayer, text));

    private Action<string> Answerer(CommandInfo cmd) => text => Answer(cmd, text);

    [ConsoleCommand("humanbots_lang", "Language of bot chat and command replies: humanbots_lang auto|en|de|es|fr|...")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdLanguage(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (IsAuthorized(caller, cmd)) SetLanguage(cmd.ArgCount >= 2 ? cmd.GetArg(1) : null, Answerer(cmd));
    }

    private void SetLanguage(string? value, Action<string> reply)
    {
        string available = "auto, " + string.Join(", ", _translator.Codes);
        if (value != null)
        {
            bool auto = value.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase);
            if ((auto ? "auto" : _translator.Match(value)) is not { } code)
            {
                reply($"{ReplyTag}unknown language '{value.Trim()}', available: {available}");
                return;
            }
            _language = code;
        }
        reply($"{ReplyTag}language={_language} | available: {available}");
    }
}
