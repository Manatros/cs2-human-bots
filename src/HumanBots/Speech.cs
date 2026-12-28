using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HumanBots;

// AI voices: text -> local Pocket TTS server -> voice character -> Opus packets. Pure C#, no game access.

public sealed record VoiceCast(string Voice, double Pitch, double Gain = 1.0, double Mic = 0.35);

public sealed record SpeechJob(int Slot, bool IsCt, string Text, VoiceCast Cast, int Priority, long Deadline, bool Dead, VoiceTone Tone = VoiceTone.Calm, VoiceClip? Clip = null);

// LengthMs = spoken time. Messages are ready to send, the game thread does no audio work.
public sealed record Utterance(SpeechJob Job, VoiceMessage[] Messages, int LengthMs, long MadeInMs, bool Cached);

// voices.json: which voices a personality may have, best first.
public sealed class VoiceBook
{
    public int Port { get; private set; } = 8123;
    private readonly Dictionary<string, VoiceCast[]> _byPersonality = new(StringComparer.OrdinalIgnoreCase);
    private VoiceCast[] _pool = [];
    public int Count => _byPersonality.Count;

    public static VoiceBook Load(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var book = new VoiceBook();
        if (doc.RootElement.TryGetProperty("port", out var port)) book.Port = Math.Clamp(port.GetInt32(), 1024, 65535);
        foreach (var p in doc.RootElement.GetProperty("personalities").EnumerateObject()) book._byPersonality[p.Name] = Read(p.Value);
        book._pool = Read(doc.RootElement.GetProperty("pool"));
        return book;
    }

    private static VoiceCast[] Read(JsonElement list) => list.EnumerateArray().Select(e => new VoiceCast(
        e.GetProperty("voice").GetString()!, Number(e, "pitch", 1.0), Number(e, "gain", 1.0), Number(e, "mic", 0.35))).ToArray();

    private static double Number(JsonElement e, string key, double fallback) => e.TryGetProperty(key, out var v) ? v.GetDouble() : fallback;

    public IEnumerable<string> AllVoices() => _byPersonality.Values.SelectMany(v => v).Concat(_pool).Select(v => v.Voice).Distinct();

    // Nobody in a team sounds like a teammate. The name adds a small personal shift, so the same character differs between matches.
    public VoiceCast Cast(string personality, string name, ISet<string> taken)
    {
        var options = _byPersonality.GetValueOrDefault(personality) ?? [];
        var pick = options.Concat(_pool).FirstOrDefault(v => !taken.Contains(v.Voice)) ?? options.Concat(_pool).First();
        taken.Add(pick.Voice);
        int hash = 17;
        foreach (char c in name) hash = unchecked(hash * 31 + c);
        return pick with { Pitch = pick.Pitch * (1.0 + (Math.Abs(hash % 61) - 30) / 1000.0) };
    }
}

// Chat spelling to spoken words.
public static class Spoken
{
    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pls"] = "please", ["plz"] = "please", ["omw"] = "on my way", ["dont"] = "don't", ["cant"] = "can't", ["im"] = "I'm", ["i"] = "I",
        ["ill"] = "I'll", ["i'll"] = "I'll", ["hes"] = "he's", ["shes"] = "she's", ["theyre"] = "they're", ["thats"] = "that's", ["its"] = "it's",
        ["lets"] = "let's", ["whats"] = "what's", ["wheres"] = "where's", ["youre"] = "you're", ["isnt"] = "isn't", ["didnt"] = "didn't",
        ["doesnt"] = "doesn't", ["wont"] = "won't", ["wasnt"] = "wasn't", ["havent"] = "haven't", ["ive"] = "I've", ["couldnt"] = "couldn't",
        ["shouldnt"] = "shouldn't", ["wouldnt"] = "wouldn't", ["arent"] = "aren't", ["weve"] = "we've", ["gonna"] = "gonna", ["ct"] = "C T", ["cts"] = "C Ts",
        ["t"] = "T", ["ts"] = "Ts", ["hp"] = "H P", ["ak"] = "A K", ["m4"] = "M four", ["usp"] = "U S P", ["p2k"] = "P two thousand", ["mp9"] = "M P nine",
        ["mp5"] = "M P five", ["mp7"] = "M P seven", ["p90"] = "P ninety", ["mac10"] = "mac ten", ["p250"] = "P two fifty", ["tec9"] = "tec nine",
        ["five7"] = "five seven", ["cz"] = "C Z", ["r8"] = "R eight", ["ump"] = "ump", ["xm"] = "X M", ["mag7"] = "mag seven", ["ssg"] = "scout",
        ["awp"] = "awp", ["awper"] = "awper", ["util"] = "utility", ["molly"] = "molly", ["mollys"] = "mollies", ["nade"] = "nade", ["deag"] = "deagle", ["cat"] = "catwalk",
        ["apps"] = "apartments", ["tuns"] = "tunnels", ["mid"] = "mid", ["exec"] = "execute", ["execs"] = "executes", ["secs"] = "seconds", ["sec"] = "seconds",
        ["ggs"] = "good games", ["gg"] = "good game", ["wp"] = "well played", ["ns"] = "nice shot", ["nt"] = "nice try", ["ty"] = "thank you", ["thx"] = "thanks",
        ["np"] = "no problem", ["mb"] = "my bad", ["gj"] = "good job", ["glhf"] = "good luck, have fun", ["idk"] = "I don't know", ["wtf"] = "what the hell",
        ["omg"] = "oh my god", ["bro"] = "bro", ["u"] = "you", ["ur"] = "your", ["r"] = "are", ["rn"] = "right now", ["btw"] = "by the way", ["tbh"] = "to be honest",
        ["ngl"] = "not gonna lie", ["dmg"] = "damage", ["igl"] = "I G L", ["kd"] = "K D", ["eco"] = "eco", ["b2b"] = "back to back", ["rip"] = "rip", ["ez"] = "easy", ["w"] = "win",
        ["lol"] = "", ["lmao"] = "", ["xd"] = "", ["haha"] = "haha", ["hehe"] = "hehe", ["kk"] = "okay", ["ok"] = "okay", ["k"] = "okay", ["yep"] = "yep", ["def"] = "defuse"
    };
    private static readonly string[] Small = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
        "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
    private static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    public static string Number(int n) => n switch
    {
        < 0 => "minus " + Number(-n),
        < 20 => Small[n],
        < 100 => Tens[n / 10] + (n % 10 > 0 ? "-" + Small[n % 10] : ""),
        100 => "a hundred",
        < 200 => "a hundred " + Number(n - 100),
        _ => n.ToString()
    };

    public static string From(string text)
    {
        var sb = new StringBuilder();
        foreach (Match m in Regex.Matches(text, @"[A-Za-z][A-Za-z0-9']*|\d+|[^\sA-Za-z0-9]+|\s+"))
        {
            string w = m.Value;
            if (char.IsDigit(w[0])) { sb.Append(int.TryParse(w, out int n) ? Number(n) : w); continue; }
            if (!char.IsLetter(w[0]))
            {
                // Spoken text needs plain punctuation only.
                string p = new(w.Select(c => c switch { ';' or ':' or '/' or '+' => ',', _ => c }).Where(c => char.IsWhiteSpace(c) || ".,!?-'".Contains(c)).ToArray());
                sb.Append(p == "-" ? " minus " : p);
                continue;
            }
            // "A" and "B" are sites, "a" is the article.
            if (w is "A" or "B") { sb.Append(w); continue; }
            if (Words.TryGetValue(w, out var said)) { sb.Append(said); continue; }
            // Shouting reads badly when it is spelled out letter by letter.
            sb.Append(w.Length > 2 && w.All(char.IsUpper) ? w.ToLowerInvariant() : w);
        }
        // "One A long" sounds like "one along".
        string s = Regex.Replace(sb.ToString(), @"\b([AB]) (long|short|main)\b", "$2 $1");
        s = Regex.Replace(s, @"\s+", " ").Trim(' ', ',', '-');
        s = Regex.Replace(s, @"\s+([,.!?])", "$1");
        if (s.Length == 0) return "";
        s = char.ToUpperInvariant(s[0]) + s[1..];
        return ".!?".Contains(s[^1]) ? s : s + ".";
    }
}

public sealed class SpeechService : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _cacheDir;
    private readonly Action<string> _log;
    private readonly List<SpeechJob> _jobs = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<Utterance> _ready = new();
    private readonly Thread _worker;
    private readonly Random _dice = new();
    private readonly Dictionary<string, int> _lastTake = new();
    private readonly bool _useServer;
    private volatile bool _online, _busy;
    private int _failures;
    private int _epoch; // guarded by _jobs

    private const int Takes = 3; // recordings per line, so a repeated call does not sound like a copy

    public bool Online => _online;
    private int _wasBusy;
    // Speech is being made, or was since the last question.
    public bool TakeBusy() => Interlocked.Exchange(ref _wasBusy, 0) != 0 || _busy;
    public int Made { get; private set; }
    public int FromCache { get; private set; }
    public int FromBank { get; private set; }
    public int Dropped { get; private set; }
    public double TotalMs { get; private set; }
    public static long NowMs => Environment.TickCount64;

    // Only ever talks to this computer. Port 0 = recordings only, no speech server.
    public SpeechService(int port, string cacheDir, Action<string> log)
    {
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = new Uri($"http://127.0.0.1:{(port > 0 ? port : 1)}"), Timeout = TimeSpan.FromSeconds(20) };
        _cacheDir = cacheDir;
        _useServer = port > 0;
        _log = log;
        // An own thread below the game. On the thread pool it would compete with the game at normal priority.
        _worker = new Thread(Work) { IsBackground = true, Name = "HumanBots voices", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
    }

    public void Say(SpeechJob job)
    {
        lock (_jobs)
        {
            _jobs.Add(job);
            // Under pressure the least important, oldest line goes.
            while (_jobs.Count > 8) { _jobs.Remove(_jobs.OrderByDescending(j => j.Priority).ThenBy(j => j.Deadline).First()); Dropped++; }
        }
        _wake.Release();
    }

    // Also drops what is being made right now, so nothing from the last round is spoken in the next one.
    public void Clear()
    {
        lock (_jobs) { _jobs.Clear(); _epoch++; _ready.Clear(); }
    }

    public bool TryTake(out Utterance utterance) => _ready.TryDequeue(out utterance!);

    private void Work()
    {
        var token = _stop.Token;
        long nextCheck = 0;
        while (!token.IsCancellationRequested)
        {
            try
            {
                _wake.Wait(TimeSpan.FromSeconds(5), token);
                if (_useServer && !_online && NowMs >= nextCheck)
                {
                    nextCheck = NowMs + 5000;
                    Check(token);
                }
                SpeechJob? job;
                int epoch;
                lock (_jobs)
                {
                    epoch = _epoch;
                    Dropped += _jobs.RemoveAll(j => NowMs > j.Deadline);
                    job = _jobs.OrderBy(j => j.Priority).ThenBy(j => j.Deadline).FirstOrDefault();
                    if (job != null) _jobs.Remove(job);
                }
                if (job == null) continue;
                var made = Make(job, token);
                if (made == null) continue;
                lock (_jobs)
                    if (made.Messages.Length > 0 && epoch == _epoch) _ready.Enqueue(made);
                _failures = 0;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return; // the plugin is being unloaded
                if (++_failures >= 3 || ex is HttpRequestException) { if (_online) _log($"WARNING voice server lost: {ex.Message}"); _online = false; }
            }
        }
    }

    private void Check(CancellationToken token)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(1500);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
            using var r = _http.Send(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!r.IsSuccessStatusCode) { _online = false; return; }
            if (!_online) _log("AI voices: speech server connected");
            _online = true;
        }
        catch (Exception) when (!token.IsCancellationRequested) { _online = false; }
    }

    private string CacheFile(SpeechJob job, int take)
    {
        string key = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"3|{job.Cast.Voice}|{job.Cast.Pitch:0.000}|{job.Cast.Gain:0.00}|{job.Cast.Mic:0.00}|{job.Tone}|{take}|{job.Text}");
        return Path.Combine(_cacheDir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 0, 12) + ".opus");
    }

    // A known line costs no computing time. Now and then a new take is recorded until there are three.
    private (string File, bool Known) PickTake(SpeechJob job)
    {
        var known = Enumerable.Range(0, Takes).Where(t => File.Exists(CacheFile(job, t))).ToList();
        string line = $"{job.Cast.Voice}|{job.Tone}|{job.Text}";
        int last = _lastTake.GetValueOrDefault(line, -1), take;
        bool record = _online && known.Count < Takes && (known.Count == 0 || (known.Count == 1 && known[0] == last) || _dice.NextDouble() < 0.25);
        if (record) take = Enumerable.Range(0, Takes).First(t => !known.Contains(t));
        else if (known.Count == 0) return ("", false); // no server, nothing recorded
        else
        {
            var fresh = known.Where(t => t != last).DefaultIfEmpty(known[0]).ToList();
            take = fresh[_dice.Next(fresh.Count)];
        }
        if (_lastTake.Count > 2000) _lastTake.Clear();
        _lastTake[line] = take;
        return (CacheFile(job, take), !record);
    }

    private Utterance? Make(SpeechJob job, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        if (job.Clip != null)
        {
            var recorded = Unpack(VoiceBank.Read(job.Clip));
            FromBank++;
            return new Utterance(job, VoiceFx.Bundle(recorded), recorded.Length * 10, watch.ElapsedMilliseconds, true);
        }
        if (!_useServer) return null;
        var (file, known) = PickTake(job);
        if (file.Length == 0) return null;
        if (known)
        {
            try
            {
                var saved = Unpack(File.ReadAllBytes(file));
                FromCache++;
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1)) File.SetLastWriteTimeUtc(file, DateTime.UtcNow); // lines in use are kept longest
                return new Utterance(job, VoiceFx.Bundle(saved), saved.Length * 10, watch.ElapsedMilliseconds, true);
            }
            catch (Exception ex) when (ex is IOException or FormatException) { if (!_online) return null; }
        }
        _busy = true;
        Volatile.Write(ref _wasBusy, 1);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/tts")
            {
                Content = new FormUrlEncodedContent([new("text", VoiceStyle.Punctuate(job.Text, job.Tone)), new("voice_url", job.Cast.Voice)])
            };
            using var response = _http.Send(request, HttpCompletionOption.ResponseContentRead, token);
            response.EnsureSuccessStatusCode();
            using var body = new MemoryStream();
            response.Content.ReadAsStream(token).CopyTo(body);
            var pcm = VoiceFx.ReadWav(body.ToArray(), out int rate);
            var packets = VoiceFx.Encode(VoiceFx.Shape(pcm, rate, job.Cast, VoiceStyle.Of(job.Tone)));
            Made++;
            TotalMs += watch.ElapsedMilliseconds;
            if (packets.Length > 0)
            {
                try
                {
                    Directory.CreateDirectory(_cacheDir);
                    File.WriteAllBytes(file, Pack(packets));
                    if (Made % 200 == 0) Prune();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return new Utterance(job, VoiceFx.Bundle(packets), packets.Length * 10, watch.ElapsedMilliseconds, false);
        }
        finally { _busy = false; }
    }

    // At most about 80 MB of old lines.
    private void Prune()
    {
        foreach (var f in new DirectoryInfo(_cacheDir).GetFiles("*.opus").OrderByDescending(f => f.LastWriteTimeUtc).Skip(4000))
            try { f.Delete(); } catch (IOException) { }
    }

    public static byte[] Pack(byte[][] packets)
    {
        using var ms = new MemoryStream();
        foreach (var p in packets) { ms.Write(BitConverter.GetBytes((ushort)p.Length)); ms.Write(p); }
        return ms.ToArray();
    }

    public static byte[][] Unpack(byte[] data)
    {
        var list = new List<byte[]>();
        for (int i = 0; i < data.Length;)
        {
            if (i + 2 > data.Length) throw new FormatException("broken voice cache");
            int n = BitConverter.ToUInt16(data, i);
            if (n == 0 || i + 2 + n > data.Length) throw new FormatException("broken voice cache");
            list.Add(data.AsSpan(i + 2, n).ToArray());
            i += 2 + n;
        }
        return list.ToArray();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _worker.Join(2000);
        _http.Dispose();
    }
}
