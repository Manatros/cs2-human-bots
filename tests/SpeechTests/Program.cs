using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Concentus;
using HumanBots;

if (args.Length > 0 && args[0] == "render") { Render(args[1], args[2]); return 0; }
if (args.Length > 2 && args[0] == "pack") return PackBank(args[1], args[2]);

int failed = 0, checks = 0;
void Check(bool ok, string what) { checks++; if (!ok) { failed++; Console.WriteLine($"FAILED {what}"); } }

Check(VoiceOrderRules.IsCommand("rush b") && VoiceOrderRules.IsCommand("eco") && VoiceOrderRules.IsCommand("?"), "local voice command whitelist");
Check(VoiceOrderRules.Accept(1000, 0, null) && VoiceOrderRules.Accept(2000, 0, null) && !VoiceOrderRules.Accept(2001, 0, null) && !VoiceOrderRules.Accept(0, 1, null), "voice order max age 2 s, no future stamps");
Check(!VoiceOrderRules.Accept(1500, 1400, 100) && VoiceOrderRules.Accept(1500, 1400, -100) && !VoiceOrderRules.Accept(2400, 2300, 1000), "voice order repeat lock 1.5 s");
Check(!VoiceOrderRules.IsCommand("rush b; quit") && !VoiceOrderRules.IsCommand("exec autoexec") && !VoiceOrderRules.IsCommand("a b"), "voice does not dispatch arbitrary input");

const int Raw = 24000;
var plain = new VoiceCast("x", 1.0, 1.0, 0.35);

// ---- audio chain
foreach (double speed in new[] { 0.85, 1.05, 1.13, 1.3 })
{
    var y = VoiceFx.Stretch(Tone(200, 2.0), Raw, speed);
    Check(Math.Abs(y.Length / (2.0 * Raw / speed) - 1) < 0.03, $"stretch {speed}: length {y.Length}");
    Check(Math.Abs(Hz(y[2400..^2400], Raw) - 200) < 3, $"stretch {speed}: height {Hz(y[2400..^2400], Raw):0.0}");
    Check(Clicks(y) < 0.08, $"stretch {speed}: jump {Clicks(y):0.000}");
}
foreach (var tone in Enum.GetValues<VoiceTone>())
{
    var d = VoiceStyle.Of(tone);
    var y = VoiceFx.Shape(Speechlike(2.0), Raw, plain, d);
    Check(y.Length > VoiceFx.Rate, $"{tone}: too short, {y.Length}");
    Check(y.All(float.IsFinite) && y.Max(Math.Abs) <= 0.9f, $"{tone}: peak {y.Max(Math.Abs)}");
    Check(y.SequenceEqual(VoiceFx.Shape(Speechlike(2.0), Raw, plain with { Pitch = 1.16 }, d with { Pitch = 0.87, Melody = 12 })), $"{tone}: pitch controls cannot warp natural speech");
    double hz = Hz(VoiceFx.Shape(Tone(200, 2.0), Raw, plain, d)[4800..^4800], VoiceFx.Rate);
    Check(Math.Abs(hz / 200 - 1) < 0.02, $"{tone}: height {hz:0.0}");
}
{
    float[] Wave(double semitones) { double ph = 0; return Enumerable.Range(0, Raw * 2).Select(i => { ph += 2 * Math.PI * 150 * Math.Pow(2, semitones / 12 * Math.Sin(2 * Math.PI * 1.5 * i / Raw)) / Raw; return (float)(0.2 * Math.Sin(ph) + 0.1 * Math.Sin(2 * ph)); }).ToArray(); }
    double Up(double semitones, double wanted) => VoiceFx.Melody(Wave(semitones), Raw, wanted).Select(v => (double)v).DefaultIfEmpty(0).Max();
    Check(Up(1.5, 7) is > 0.8 and < 2.0, $"a flat voice gets more melody: {Up(1.5, 7):0.00}");
    Check(Up(4, 6) == 0, "a lively voice stays as it is");
    Check(Up(0, 9) < 0.1, "one steady tone stays steady");
    Check(VoiceFx.Melody(new float[Raw], Raw, 9).Length == 0, "no voice, no melody");
}
double Loud(VoiceTone t) => Rms(VoiceFx.Shape(Speechlike(2.0), Raw, plain, VoiceStyle.Of(t)));
Check(Loud(VoiceTone.Urgent) > Loud(VoiceTone.Calm) * 1.1, "urgent is louder than calm");
Check(Loud(VoiceTone.Quiet) < Loud(VoiceTone.Calm) * 0.9, "quiet is softer than calm");
Check(VoiceFx.Shape(new float[Raw], Raw, plain).Length == 0, "silence gives nothing");
Check(VoiceFx.Shape([], Raw, plain).Length == 0, "empty input gives nothing");

// ---- recorded lines
{
    string dir = Path.Combine(Path.GetTempPath(), "hb_bank_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    byte[] Line(double hz) => SpeechService.Pack(VoiceFx.Encode(VoiceFx.Finish(Enumerable.Range(0, VoiceFx.Rate).Select(i => (float)(0.1 * Math.Sin(2 * Math.PI * hz * i / VoiceFx.Rate))).ToArray())));
    byte[] a = Line(200), b = Line(300), c = Line(400);
    VoiceBank.Write(Path.Combine(dir, "orus.hvb"), [("go {site}|A", a), ("go {site}|B", b), ("place:one|a long", a), ("place:one|a long", c)]);
    File.WriteAllBytes(Path.Combine(dir, "broken.hvb"), File.ReadAllBytes(Path.Combine(dir, "orus.hvb"))[..^50]);
    File.WriteAllText(Path.Combine(dir, "text.hvb"), "no");
    var warned = new List<string>();
    var bank = VoiceBank.Load(dir, warned.Add);
    var dice = new Random(1);
    Check(warned.Count == 2 && bank.Voices.Count == 1 && bank.Has("Orus"), $"broken files are skipped: {string.Join("; ", warned)}");
    Dictionary<string, string> T(params (string, string)[] t) => t.ToDictionary(x => x.Item1, x => x.Item2);
    Check(VoiceBank.KeyOf("go {site}", "plan.t.fast_exec", T(("site", "B"))) == "go {site}|B", "key with a site");
    Check(VoiceBank.KeyOf("fake {alt} then {site}", "plan.t.fake_hit", T(("site", "B"), ("alt", "A"))) == "fake {alt} then {site}|B|A", "key with both sites");
    Check(VoiceBank.KeyOf("{b} nice one", "praise.trade", T(("b", "Bot"))) == "{b} nice one", "names are not part of the key");
    Check(VoiceBank.KeyOf("{n} {place}", "info.count", T(("n", "2"), ("place", "A long"))) == "place:two|a long", "two at a place");
    Check(VoiceBank.KeyOf("{place}!", "info.first_contact", T(("place", "A long"))) == "place:one|a long", "one at a place");
    Check(VoiceBank.KeyOf("{b} {place} alone", "strat.solo_push", T(("place", "A long"))) == "", "no call for this situation");
    Check(VoiceBank.Read(bank.Find("orus", "go {site}|B", dice)!).AsSpan().SequenceEqual(b), "the right recording");
    Check(bank.HasKey("go {site}|B") && !bank.HasKey("unknown") && !bank.HasKey(""), "bank knows which keys exist");
    Check(bank.Find("orus", "unknown", dice) == null && bank.Find("nobody", "go {site}|A", dice) == null, "unknown line or voice");
    VoiceClip? before = null;
    for (int i = 0; i < 20; i++) { var clip = bank.Find("orus", "place:one|a long", dice); Check(clip != before, "not the same take twice"); before = clip; }
    using var service = new SpeechService(0, Path.Combine(dir, "cache"), _ => { });
    service.Say(new SpeechJob(3, true, "Go B.", plain, 0, SpeechService.NowMs + 5000, false, VoiceTone.Calm, bank.Find("orus", "go {site}|B", dice)));
    Utterance? got = null;
    var wait = Stopwatch.StartNew();
    while (!service.TryTake(out got) && wait.ElapsedMilliseconds < 3000) Thread.Sleep(5);
    Check(got is { LengthMs: 1000, Cached: true } && got.Messages.Length == 34 && service.FromBank == 1 && !service.Online && !service.TakeBusy(), $"played without a server: {got?.LengthMs} ms after {wait.ElapsedMilliseconds} ms");
    Directory.Delete(dir, true);
}
Check(VoiceFx.Shape(Tone(200, 0.12), Raw, plain, VoiceStyle.Of(VoiceTone.Urgent)).Length > 0, "a very short sound survives");
float[] paused = [.. Tone(200, 0.5), .. new float[Raw], .. Tone(200, 0.5)];
Check(VoiceFx.Shape(paused, Raw, plain).Length < 1.5 * VoiceFx.Rate, "long pauses are cut");

// ---- packets
var packets = VoiceFx.Encode(VoiceFx.Shape(Speechlike(1.0), Raw, plain));
var messages = VoiceFx.Bundle(packets);
Check(messages.Sum(m => m.Data.Length) == packets.Sum(p => p.Length), "bundle keeps every byte");
Check(messages.Sum(m => m.Offsets.Length) == packets.Length && messages.All(m => m.Offsets[^1] == m.Data.Length), "bundle offsets");
Check(SpeechService.Unpack(SpeechService.Pack(packets)).Zip(packets).All(p => p.First.SequenceEqual(p.Second)), "cache file round trip");
Check(Rms(Decode(packets)) > 0.05, "decoded sound is not silent");
Check(VoiceFx.Bundle([]).Length == 0, "nothing to bundle");

// ---- tone rules
using (var schema = JsonDocument.Parse(typeof(Program).Assembly.GetManifestResourceStream("HumanBots.schema.json")!))
{
    var seen = new Dictionary<VoiceTone, int>();
    foreach (var s in schema.RootElement.GetProperty("situations").EnumerateObject())
    {
        var cls = Enum.Parse<DialogueClass>(s.Value.TryGetProperty("cls", out var c) ? c.GetString()! : "social", true);
        var t = VoiceStyle.ToneOf(s.Name, cls, Mood.Calm, false, false);
        seen[t] = seen.GetValueOrDefault(t) + 1;
        Check(VoiceStyle.ToneOf(s.Name, cls, Mood.Calm, false, true) == VoiceTone.Quiet, $"{s.Name}: alone in a clutch means quiet");
    }
    Check(seen.Count == Enum.GetValues<VoiceTone>().Length, "every tone is used by some situation");
    Console.WriteLine("tones per situation: " + string.Join(", ", seen.OrderBy(p => p.Key).Select(p => $"{p.Key} {p.Value}")));
}
Check(VoiceStyle.ToneOf("info.first_contact", DialogueClass.Info, Mood.Calm, false, false) == VoiceTone.Urgent, "first contact is urgent");
Check(VoiceStyle.ToneOf("info.death", DialogueClass.Info, Mood.Calm, true, false) == VoiceTone.Firm, "dead players do not shout");
Check(VoiceStyle.ToneOf("social.support", DialogueClass.Social, Mood.Tilted, false, false) == VoiceTone.Annoyed, "tilt is audible");
Check(VoiceStyle.Punctuate("Two A long.", VoiceTone.Urgent) == "Two A long!", "urgent lines get an exclamation mark");
Check(VoiceStyle.Punctuate("Where are they?", VoiceTone.Urgent) == "Where are they?", "a question stays a question");
Check(VoiceStyle.Punctuate("Well...", VoiceTone.Hyped) == "Well...", "dots stay");
Check(VoiceStyle.IsSpoken("info.first_contact") && VoiceStyle.IsSpoken("plan.t.fast_exec") && VoiceStyle.IsSpoken("social.sorry"), "human callouts are spoken");
Check(!VoiceStyle.IsSpoken("social.running_joke") && !VoiceStyle.IsSpoken("tilt.bad_stats") && !VoiceStyle.IsSpoken("strat.bait"), "chat-only banter stays in chat");

// ---- service against a fake speech server
using (var fake = new FakeServer())
{
    string dir = Path.Combine(Path.GetTempPath(), "hb_speech_" + Guid.NewGuid().ToString("N"));
    using (var service = new SpeechService(fake.Port, dir, _ => { }))
    {
        Utterance? Ask(string text, int patience = 8000)
        {
            service.Say(new SpeechJob(1, false, text, plain, 1, SpeechService.NowMs + patience, false, VoiceTone.Urgent));
            var w = Stopwatch.StartNew();
            while (w.ElapsedMilliseconds < 4000) { if (service.TryTake(out var u)) return u; Thread.Sleep(5); }
            return null;
        }
        var first = Ask("Two A long.");
        Check(first is { Cached: false, LengthMs: > 200 }, "first call is made");
        Check(service.Online, "service is online");
        Check(fake.LastBody.Contains("Two+A+long%21"), $"text reaches the server with its tone: {fake.LastBody}");
        for (int i = 0; i < 40; i++) Ask("Two A long.");
        Check(fake.Calls == 3, $"three takes per line, made {fake.Calls}");
        Check(service.FromCache >= 38, $"the rest comes from the cache: {service.FromCache}");
        service.Say(new SpeechJob(1, false, "Too late.", plain, 1, SpeechService.NowMs - 1, false));
        Thread.Sleep(200);
        Check(!service.TryTake(out _) && service.Dropped >= 1, "late lines are dropped");
        fake.Delay = 400;
        service.Say(new SpeechJob(1, false, "Old round.", plain, 1, SpeechService.NowMs + 5000, false));
        Thread.Sleep(150);
        Check(service.TakeBusy(), "busy while speech is made");
        service.Clear();
        Thread.Sleep(700);
        Check(!service.TryTake(out _), "nothing from the last round");
        Check(!service.TakeBusy(), "not busy afterwards");
        fake.Delay = 0;
        fake.Broken = true;
        Ask("Broken one."); Ask("Broken two."); Ask("Broken three.");
        Check(!service.Online, "offline after three errors");
        Check(Ask("Two A long.") is { Cached: true }, "known lines still work offline");
    }
    Directory.Delete(dir, true);
}

// ---- cost
{
    var raw = Speechlike(3.0);
    VoiceFx.Encode(VoiceFx.Shape(raw, Raw, plain));
    var w = Stopwatch.StartNew();
    for (int i = 0; i < 5; i++) VoiceFx.Shape(raw, Raw, plain, VoiceStyle.Of(VoiceTone.Urgent));
    double shape = w.Elapsed.TotalMilliseconds / 5;
    var y = VoiceFx.Shape(raw, Raw, plain, VoiceStyle.Of(VoiceTone.Urgent));
    w.Restart();
    for (int i = 0; i < 5; i++) VoiceFx.Encode(y);
    Console.WriteLine($"3 s of speech: shape {shape:0} ms, encode {w.Elapsed.TotalMilliseconds / 5:0} ms, {VoiceFx.Encode(y).Sum(p => p.Length) * 8 / 1000.0 / (y.Length / (double)VoiceFx.Rate):0} kbit/s");
}

Console.WriteLine($"{checks} checks, {failed} failed");
return failed;

static float[] Tone(double hz, double seconds) => Enumerable.Range(0, (int)(seconds * Raw)).Select(i => (float)(0.3 * Math.Sin(2 * Math.PI * hz * i / Raw))).ToArray();
// Harmonics with syllables, close enough to a voice for level and stretch checks.
static float[] Speechlike(double seconds) => Enumerable.Range(0, (int)(seconds * Raw)).Select(i =>
{
    double t = i / (double)Raw, f = 130 + 25 * Math.Sin(2 * Math.PI * 1.3 * t), s = 0;
    for (int h = 1; h < 20; h++) s += Math.Sin(2 * Math.PI * f * h * t) / h;
    return (float)(s * 0.15 * (0.55 + 0.45 * Math.Sin(2 * Math.PI * 4.5 * t)));
}).ToArray();
static double Rms(float[] x) => Math.Sqrt(x.Sum(v => (double)v * v) / Math.Max(1, x.Length));
static double Hz(float[] x, int rate) { int n = 0; for (int i = 1; i < x.Length; i++) if (x[i - 1] < 0 && x[i] >= 0) n++; return n * (double)rate / x.Length; }
static double Clicks(float[] x) { double m = 0; for (int i = 2; i < x.Length; i++) m = Math.Max(m, Math.Abs(x[i] - 2 * x[i - 1] + x[i - 2])); return m; }
static float[] Decode(byte[][] packets)
{
    using var dec = OpusCodecFactory.CreateDecoder(VoiceFx.Rate, 1);
    var all = new List<float>();
    var frame = new float[VoiceFx.Frame];
    foreach (var p in packets) { int n = dec.Decode(p, frame, frame.Length); all.AddRange(frame.AsSpan(0, n)); }
    return all.ToArray();
}

// pack <work>/clips <voicebank>: single lines (48 kHz wav, named by line id) to one file per voice. Keys come from <work>/lines.json.
static int PackBank(string from, string to)
{
    using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(from, "..", "lines.json")));
    var lines = doc.RootElement.EnumerateArray().ToDictionary(e => e.GetProperty("id").GetInt32(), e => (Key: e.GetProperty("key").GetString()!, Mood: e.GetProperty("mood").GetString()!));
    Directory.CreateDirectory(to);
    foreach (string folder in Directory.GetDirectories(from))
    {
        var files = Directory.GetFiles(folder, "*.wav").OrderBy(f => f, StringComparer.Ordinal).ToArray();
        var data = new byte[files.Length][];
        Parallel.For(0, files.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var pcm = VoiceFx.ReadWav(File.ReadAllBytes(files[i]), out int rate);
            if (rate != VoiceFx.Rate) throw new FormatException($"{files[i]}: {rate} Hz, expected {VoiceFx.Rate}");
            string mood = lines[int.Parse(Path.GetFileNameWithoutExtension(files[i]))].Mood;
            data[i] = SpeechService.Pack(VoiceFx.Encode(VoiceFx.Finish(pcm, mood switch { "urgent" or "hyped" => 1.15, "quiet" => 0.75, _ => 1.0 })));
        });
        string file = Path.Combine(to, Path.GetFileName(folder) + ".hvb");
        VoiceBank.Write(file, files.Select((f, i) => (lines[int.Parse(Path.GetFileNameWithoutExtension(f))].Key, data[i])));
        Console.WriteLine($"{Path.GetFileName(folder)}: {files.Length} lines, {new FileInfo(file).Length / 1e6:0.0} MB");
    }
    return 0;
}

// render <folder with wav> <out>: name_NN.wav through every tone and the Opus codec, as the player hears it
static void Render(string from, string to)
{
    Directory.CreateDirectory(to);
    foreach (var f in Directory.GetFiles(from, "*.wav"))
    {
        string[] tone = Path.GetFileNameWithoutExtension(f).Split('@');
        var how = VoiceStyle.Of(tone.Length > 1 ? Enum.Parse<VoiceTone>(tone[1].Split('_')[0], true) : VoiceTone.Calm);
        var pcm = VoiceFx.ReadWav(File.ReadAllBytes(f), out int rate);
        var y = Decode(VoiceFx.Encode(VoiceFx.Shape(pcm, rate, new VoiceCast("x", 1.0), how)));
        using var w = new BinaryWriter(File.Create(Path.Combine(to, Path.GetFileName(f))));
        w.Write("RIFF"u8); w.Write(36 + y.Length * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(VoiceFx.Rate); w.Write(VoiceFx.Rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(y.Length * 2);
        foreach (float v in y) w.Write((short)Math.Clamp(v * 32767, -32768, 32767));
    }
}

sealed class FakeServer : IDisposable
{
    private readonly HttpListener _http = new();
    public int Port { get; } = Random.Shared.Next(20000, 40000);
    public int Calls, Delay;
    public bool Broken;
    public string LastBody = "";

    public FakeServer()
    {
        _http.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _http.Start();
        new Thread(() =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = _http.GetContext(); } catch { return; }
                try
                {
                    if (c.Request.Url!.AbsolutePath == "/tts")
                    {
                        using var r = new StreamReader(c.Request.InputStream);
                        LastBody = r.ReadToEnd();
                        Calls++;
                        Thread.Sleep(Delay);
                        if (Broken) c.Response.StatusCode = 500;
                        else c.Response.OutputStream.Write(Wav());
                    }
                    c.Response.Close();
                }
                catch (Exception) { }
            }
        }) { IsBackground = true }.Start();
    }

    private static byte[] Wav()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.ASCII);
        w.Write("RIFF"u8); w.Write(0); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(24000); w.Write(48000); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(-1);
        for (int i = 0; i < 12000; i++) w.Write((short)(8000 * Math.Sin(i * 0.05)));
        return ms.ToArray();
    }

    public void Dispose() => _http.Close();
}
