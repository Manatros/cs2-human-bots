using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Concentus;
using Concentus.Enums;

namespace HumanBots;

// AI voices: text -> local Pocket TTS server -> voice character -> Opus packets. Pure C#, no game access.

public sealed record VoiceCast(string Voice, double Pitch, double Gain = 1.0, double Mic = 0.35);

public sealed record SpeechJob(int Slot, bool IsCt, string Text, VoiceCast Cast, int Priority, long Deadline, bool Dead);

public sealed record Utterance(SpeechJob Job, byte[][] Packets, long MadeInMs, bool Cached);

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

// Turns the raw voice into somebody on a headset.
public static class VoiceFx
{
    public const int Rate = 48000, Frame = 480;

    public static float[] ReadWav(byte[] wav, out int rate)
    {
        rate = 24000;
        int data = wav.AsSpan().IndexOf("data"u8);
        int fmt = wav.AsSpan().IndexOf("fmt "u8);
        if (data < 0 || fmt < 0 || fmt + 24 > wav.Length) throw new FormatException("no wav data");
        rate = BitConverter.ToInt32(wav, fmt + 12);
        if (BitConverter.ToInt16(wav, fmt + 22) != 16) throw new FormatException("wav is not 16 bit");
        int from = data + 8, n = Math.Max(0, (wav.Length - from) / 2); // a streamed header does not know the length
        var pcm = new float[n];
        for (int i = 0; i < n; i++) pcm[i] = BitConverter.ToInt16(wav, from + i * 2) / 32768f;
        return pcm;
    }

    public static float[] Shape(float[] pcm, int rate, VoiceCast cast)
    {
        // Cut silence: a call has to start at once.
        int a = 0, b = pcm.Length;
        while (a < b && Math.Abs(pcm[a]) < 0.012f) a++;
        while (b > a && Math.Abs(pcm[b - 1]) < 0.008f) b--;
        a = Math.Max(0, a - rate / 50);
        b = Math.Min(pcm.Length, b + rate / 12);
        if (b - a < rate / 20) return [];

        // Resampling moves pitch and tempo together, like a slightly different throat.
        double step = rate / (double)Rate * Math.Clamp(cast.Pitch, 0.85, 1.18);
        int n = (int)((b - a - 1) / step);
        var y = new float[n];
        for (int i = 0; i < n; i++)
        {
            double x = a + i * step;
            int k = (int)x;
            float f = (float)(x - k);
            y[i] = pcm[k] * (1 - f) + pcm[Math.Min(k + 1, pcm.Length - 1)] * f;
        }

        // Headset microphone: no deep bass, soft top end, a little compression.
        float mic = (float)Math.Clamp(cast.Mic, 0, 1);
        float hp = MathF.Exp(-2 * MathF.PI * (90 + 160 * mic) / Rate), lp = 1 - MathF.Exp(-2 * MathF.PI * (9500 - 4200 * mic) / Rate);
        float lastX = 0, high = 0, low1 = 0, low2 = 0;
        double sum = 0;
        int loud = 0;
        for (int i = 0; i < n; i++)
        {
            high = hp * (high + y[i] - lastX);
            lastX = y[i];
            low1 += lp * (high - low1);
            low2 += lp * (low1 - low2);
            y[i] = low2;
            if (Math.Abs(low2) > 0.01f) { sum += low2 * low2; loud++; }
        }
        float rms = loud > 0 ? (float)Math.Sqrt(sum / loud) : 1f;
        float gain = (float)(0.16 * cast.Gain) / Math.Max(rms, 0.004f), drive = 1f + mic;
        for (int i = 0; i < n; i++) y[i] = MathF.Tanh(y[i] * gain * drive) / drive * 1.15f;
        return y;
    }

    public static byte[][] Encode(float[] pcm)
    {
        using var enc = OpusCodecFactory.CreateEncoder(Rate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
        enc.Bitrate = 32000;
        enc.Complexity = 5;
        enc.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;
        var packets = new byte[(pcm.Length + Frame - 1) / Frame][];
        var frame = new float[Frame];
        var buffer = new byte[1275];
        for (int i = 0; i < packets.Length; i++)
        {
            Array.Clear(frame);
            Array.Copy(pcm, i * Frame, frame, 0, Math.Min(Frame, pcm.Length - i * Frame));
            for (int k = 0; k < Frame; k++) frame[k] = Math.Clamp(frame[k], -1f, 1f);
            packets[i] = buffer.AsSpan(0, enc.Encode(frame, Frame, buffer, buffer.Length)).ToArray();
        }
        return packets;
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
    private readonly Task _worker;
    private volatile bool _online;
    private int _failures;
    private int _epoch; // guarded by _jobs

    public bool Online => _online;
    public int Made { get; private set; }
    public int FromCache { get; private set; }
    public int Dropped { get; private set; }
    public double TotalMs { get; private set; }
    public static long NowMs => Environment.TickCount64;

    // Only ever talks to this computer.
    public SpeechService(int port, string cacheDir, Action<string> log)
    {
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(20) };
        _cacheDir = cacheDir;
        _log = log;
        _worker = Task.Run(Work);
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

    private async Task Work()
    {
        var token = _stop.Token;
        long nextCheck = 0;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _wake.WaitAsync(TimeSpan.FromSeconds(5), token);
                if (!_online && NowMs >= nextCheck)
                {
                    nextCheck = NowMs + 5000;
                    await CheckAsync(token);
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
                if (job == null || (!_online && !File.Exists(CacheFile(job)))) continue;
                var made = await MakeAsync(job, token);
                lock (_jobs)
                    if (made.Packets.Length > 0 && epoch == _epoch) _ready.Enqueue(made);
                _failures = 0;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (++_failures >= 3 || ex is HttpRequestException) { if (_online) _log($"WARNING voice server lost: {ex.Message}"); _online = false; }
            }
        }
    }

    private async Task CheckAsync(CancellationToken token)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(1500);
        try
        {
            using var r = await _http.GetAsync("/health", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!_online) _log("AI voices: speech server connected");
            _online = true;
        }
        catch (Exception) when (!token.IsCancellationRequested) { _online = false; }
    }

    private string CacheFile(SpeechJob job)
    {
        string key = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"2|{job.Cast.Voice}|{job.Cast.Pitch:0.000}|{job.Cast.Gain:0.00}|{job.Cast.Mic:0.00}|{job.Text}");
        return Path.Combine(_cacheDir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 0, 12) + ".opus");
    }

    public async Task<Utterance> MakeAsync(SpeechJob job, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        string file = CacheFile(job);
        if (File.Exists(file))
        {
            try
            {
                var known = Unpack(await File.ReadAllBytesAsync(file, token));
                FromCache++;
                return new Utterance(job, known, watch.ElapsedMilliseconds, true);
            }
            catch (Exception ex) when (ex is IOException or FormatException) { }
        }
        using var form = new MultipartFormDataContent { { new StringContent(job.Text), "text" }, { new StringContent(job.Cast.Voice), "voice_url" } };
        using var response = await _http.PostAsync("/tts", form, token);
        response.EnsureSuccessStatusCode();
        var pcm = VoiceFx.ReadWav(await response.Content.ReadAsByteArrayAsync(token), out int rate);
        var packets = VoiceFx.Encode(VoiceFx.Shape(pcm, rate, job.Cast));
        Made++;
        TotalMs += watch.ElapsedMilliseconds;
        try
        {
            Directory.CreateDirectory(_cacheDir);
            await File.WriteAllBytesAsync(file, Pack(packets), token);
            if (Made % 200 == 0) Prune();
        }
        catch (IOException) { }
        return new Utterance(job, packets, watch.ElapsedMilliseconds, false);
    }

    // At most about 40 MB of old lines.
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
        try { _worker.Wait(2000); } catch (AggregateException) { }
        _http.Dispose();
    }
}
