using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace HumanBots;

// Where a finished recording lies.
public sealed record VoiceClip(string File, long Offset, int Length);

// Recorded lines, one file per voice. Nothing is computed during the game, a line is only read from the disk.
// File: "HVB1", length of the index, index as JSON [["key", offset, length], ...], then the Opus packets (SpeechService.Pack).
public sealed class VoiceBank
{
    private static readonly byte[] Magic = "HVB1"u8.ToArray();
    private readonly Dictionary<string, Dictionary<string, List<VoiceClip>>> _voices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, VoiceClip> _last = new();

    public int Lines => _voices.Values.Sum(v => v.Count);
    public ICollection<string> Voices => _voices.Keys;
    public bool Has(string voice) => _voices.ContainsKey(voice);
    public bool HasKey(string key) => key.Length > 0 && _voices.Values.Any(v => v.ContainsKey(key));

    public static VoiceBank Load(string folder, Action<string>? warn = null)
    {
        var bank = new VoiceBank();
        if (!Directory.Exists(folder)) return bank;
        foreach (string file in Directory.GetFiles(folder, "*.hvb"))
            try { bank._voices[Path.GetFileNameWithoutExtension(file)] = ReadIndex(file); }
            catch (Exception ex) when (ex is IOException or FormatException or JsonException or InvalidOperationException or IndexOutOfRangeException) { warn?.Invoke($"voice file {Path.GetFileName(file)} skipped: {ex.Message}"); }
        return bank;
    }

    private static Dictionary<string, List<VoiceClip>> ReadIndex(string file)
    {
        using var f = File.OpenRead(file);
        var head = new byte[8];
        f.ReadExactly(head);
        int size = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4));
        if (!head.AsSpan(0, 4).SequenceEqual(Magic) || size <= 0 || size > f.Length - 8) throw new FormatException("not a voice file");
        var json = new byte[size];
        f.ReadExactly(json);
        long start = 8 + size;
        var index = new Dictionary<string, List<VoiceClip>>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var clip = new VoiceClip(file, start + e[1].GetInt64(), e[2].GetInt32());
            if (clip.Length <= 0 || clip.Offset < start || clip.Offset + clip.Length > f.Length) throw new FormatException("the file is not complete");
            string key = e[0].GetString()!;
            if (!index.TryGetValue(key, out var takes)) index[key] = takes = new();
            takes.Add(clip);
        }
        return index;
    }

    public static void Write(string file, IEnumerable<(string Key, byte[] Data)> lines)
    {
        var all = lines.ToList();
        using var index = new MemoryStream();
        using (var w = new Utf8JsonWriter(index))
        {
            long at = 0;
            w.WriteStartArray();
            foreach (var (key, data) in all)
            {
                w.WriteStartArray(); w.WriteStringValue(key); w.WriteNumberValue(at); w.WriteNumberValue(data.Length); w.WriteEndArray();
                at += data.Length;
            }
            w.WriteEndArray();
        }
        string part = file + ".part";
        using (var f = File.Create(part))
        {
            f.Write(Magic);
            var size = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(size, (int)index.Length);
            f.Write(size);
            index.WriteTo(f);
            foreach (var (_, data) in all) f.Write(data);
        }
        File.Move(part, file, true);
    }

    public static byte[] Read(VoiceClip clip)
    {
        using var f = File.OpenRead(clip.File);
        f.Position = clip.Offset;
        var data = new byte[clip.Length];
        f.ReadExactly(data);
        return data;
    }

    // Never the same recording twice in a row, if there is another one.
    public VoiceClip? Find(string voice, string key, Random dice)
    {
        if (!_voices.TryGetValue(voice, out var index) || !index.TryGetValue(key, out var takes)) return null;
        string id = voice + "|" + key;
        var fresh = takes.Count > 1 && _last.TryGetValue(id, out var last) ? takes.Where(t => t != last).ToList() : takes;
        var pick = fresh[dice.Next(fresh.Count)];
        if (takes.Count > 1) _last[id] = pick;
        return pick;
    }

    public VoiceClip? Any(string voice, Random dice) =>
        _voices.TryGetValue(voice, out var index) && index.Count > 0 ? index.Values.ElementAt(dice.Next(index.Count))[0] : null;

    // The recording for a line. Names and numbers are not recorded, so the key is the template plus the bomb sites.
    // Lines with a place use a short set of calls per place ("one palace", "he's one shot, palace").
    public static string KeyOf(string template, string situation, IReadOnlyDictionary<string, string> tokens)
    {
        if (template.Contains("{place}", StringComparison.Ordinal))
            return tokens.TryGetValue("place", out var place) && PlaceCall(situation, tokens) is { } call ? $"place:{call}|{place.ToLowerInvariant()}" : "";
        var key = new StringBuilder(template.Trim());
        if (template.Contains("{site}", StringComparison.Ordinal)) key.Append('|').Append(tokens.GetValueOrDefault("site", "?"));
        if (template.Contains("{alt}", StringComparison.Ordinal)) key.Append('|').Append(tokens.GetValueOrDefault("alt", "?"));
        return key.ToString();
    }

    private static string? PlaceCall(string situation, IReadOnlyDictionary<string, string> tokens) => situation switch
    {
        "info.first_contact" or "info.count" => tokens.TryGetValue("n", out var n) && int.TryParse(n, out int count) ? count switch { <= 1 => "one", 2 => "two", _ => "many" } : "one",
        "info.lit" => "lit",
        "info.death" => "dead",
        "info.death_awp" => "awp",
        "info.kill_confirm" => "killed",
        "clutch.enter" or "mid.rotate" or "bomb.retake_ct" => "seen",
        _ => null
    };
}
