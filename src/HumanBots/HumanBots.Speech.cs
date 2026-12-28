using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;

namespace HumanBots;

// Plays AI voices through the normal team voice channel. One speaker per team at a time, the caller first.
public sealed partial class HumanBotsPlugin
{
    private const int LeadMs = 90;           // small client buffer against jitter

    private sealed class Playing
    {
        public required Utterance Line { get; init; }
        public int Next;
        public int SentBytes;
        public long StartedAt;
        public int Section;
    }

    private SpeechService? _speech;
    private VoiceBook? _voiceBook;
    private VoiceBank _bank = new();      // recorded lines; without them the speech server is used
    private int _eggPercent = 10;         // how often a line that a joke voice also knows is taken from it
    private int _bankMisses;
    private static readonly string[] EggVoices = ["egg_anime", "egg_drama"];
    private int _ttsMode = 1; // 0 = off, 1 = for human teammates, 2 = test run that also works without humans
    private readonly Dictionary<int, VoiceCast> _casts = new();
    private readonly Playing?[] _playing = new Playing?[2];
    private readonly List<Utterance>[] _spokenQueue = [new(), new()];
    private readonly int[] _igl = [-1, -1];
    private int _voiceSection;
    private int _voiceLines, _voiceFrames, _voiceErrors, _voiceLate;
    private int? _voiceLastError;

    private void SpeechLoad()
    {
        try
        {
            _bank = VoiceBank.Load(Path.Combine(ModuleDirectory, "voicebank"), m => Log($"WARNING {m}"));
            bool recorded = _bank.Lines > 0;
            _voiceBook = VoiceBook.Load(File.ReadAllText(Path.Combine(ModuleDirectory, recorded ? "voicebank.json" : "voices.json")));
            if (recorded) Log($"voices: {_bank.Lines} recorded lines, {_bank.Voices.Count} voices");
            _speech = new SpeechService(recorded ? 0 : _voiceBook.Port, Path.Combine(ModuleDirectory, "voicecache"), m => Server.NextWorldUpdate(() => Log(m)));
        }
        catch (Exception ex) { Log($"WARNING AI voices off: {ex.Message}"); }
        RegisterListener<Listeners.OnTick>(() =>
        {
            _perf.Tick(System.Diagnostics.Stopwatch.GetTimestamp(), _speech?.TakeBusy() == true); // measures the server, also without voices
            Timed(PerfPart.Voice, nameof(SpeechTick), SpeechTick);
        });
    }

    [ConsoleCommand("humanbots_tts", "Voices of the bots: humanbots_tts 0|1|test|status|egg <percent>|say <slot> <text>")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdTts(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        string arg = cmd.ArgCount >= 2 ? cmd.GetArg(1).Trim().ToLowerInvariant() : "status";
        if (arg is "0" or "1" or "2" or "test") _ttsMode = arg == "0" ? 0 : arg == "1" ? 1 : 2;
        else if (arg == "say" && cmd.ArgCount >= 4 && int.TryParse(cmd.GetArg(2), out int slot) && CommPlayer(slot) is { IsBot: true } bot)
        {
            string text = string.Join(' ', Enumerable.Range(3, cmd.ArgCount - 3).Select(cmd.GetArg));
            if (_bank.Lines == 0) Speak(bot, text, 0, 15000);
            else if (_casts.TryGetValue(slot, out var cast) && (_bank.Find(cast.Voice, text, _rng) ?? _bank.Any(cast.Voice, _rng)) is { } clip) Speak(bot, text, 0, 15000, clip: clip);
        }
        else if (arg == "egg" && int.TryParse(cmd.GetArg(2), out int percent)) _eggPercent = Math.Clamp(percent, 0, 100);
        else if (arg != "status") { Answer(cmd, "Usage: humanbots_tts 0|1|test|status|egg <percent>|say <slot> <text>"); return; }
        Answer(cmd, $"[HumanBots] {SpeechStatus()}");
    }

    private string SpeechStatus() => $"tts={_ttsMode} egg={_eggPercent} server={(_speech?.Online == true ? "online" : "offline")} recorded={_bank.Lines} played={_speech?.FromBank ?? 0} not_recorded={_bankMisses} made={_speech?.Made ?? 0} cache={_speech?.FromCache ?? 0} " +
        $"avg_ms={(_speech is { Made: > 0 } s ? (int)(s.TotalMs / s.Made) : 0)} dropped={_speech?.Dropped ?? 0} late={_voiceLate} lines={_voiceLines} frames={_voiceFrames} errors={_voiceErrors}" +
        (_voiceLastError is { } e ? $" last_error={e}" : "") + $" sender={VoiceSenderStatus()}";

    private string VoiceSenderStatus()
    {
        try { return _api?.GetVoiceStatus().ToString() ?? "no api"; }
        catch (Exception ex) { return ex.GetType().Name; }
    }

    private bool TtsReady => _voiceEnabled && _ttsMode > 0 && _speech != null && (_bank.Lines > 0 || _speech.Online);

    // The caller of each side: the captain, otherwise the player who fits best. Fixed for a round.
    private void PickCallers(List<CCSPlayerController> bots)
    {
        foreach (bool isCt in new[] { false, true })
        {
            _igl[SideIndex(isCt)] = bots
                .Where(b => b.Team == CsTeam.CounterTerrorist == isCt && _identities.TryGetValue(b.Slot, out var id) && !id.Personality.IsEgo)
                .OrderByDescending(b => _identities[b.Slot].Personality is var p && p.Id == "igl_captain" ? 1000.0 : p.CommChattiness * 10 + p.TeamworkDelta * 0.2)
                .Select(b => b.Slot).DefaultIfEmpty(-1).First();
        }
        CastVoices(bots);
    }

    private void CastVoices(List<CCSPlayerController> bots)
    {
        if (_voiceBook == null) return;
        foreach (int gone in _casts.Keys.Where(s => bots.All(b => b.Slot != s)).ToList()) _casts.Remove(gone);
        foreach (bool isCt in new[] { false, true })
        {
            var team = bots.Where(b => b.Team == CsTeam.CounterTerrorist == isCt).OrderBy(b => b.Slot == _igl[SideIndex(isCt)] ? 0 : 1).ToList();
            var taken = team.Where(b => _casts.ContainsKey(b.Slot)).Select(b => _casts[b.Slot].Voice).ToHashSet();
            foreach (var b in team)
                if (!_casts.ContainsKey(b.Slot) && _identities.TryGetValue(b.Slot, out var id))
                    _casts[b.Slot] = _voiceBook.Cast(id.Personality.Id, b.PlayerName, taken);
        }
    }

    // Returns true when the line will be spoken, so no radio phrase is needed on top.
    private bool SpeakLine(CCSPlayerController bot, in SaidLine line)
    {
        if (!TtsReady || line.AllChat || !VoiceStyle.IsSpoken(line.Situation)) return false;
        bool igl = bot.Slot == _igl[line.Speaker.IsCt ? SideCt : SideT];
        // Everything that matters is spoken. Small talk is mostly typed, like in a real lobby.
        if (line.Class == DialogueClass.Social && _rng.NextDouble() >= Math.Clamp(0.45 * line.Speaker.Chattiness, 0.2, 0.7)) return false;
        int priority = line.Class switch { DialogueClass.Info => 1, DialogueClass.Plan => igl ? 0 : 2, DialogueClass.Micro => 3, _ => 4 };
        int patience = line.Class switch { DialogueClass.Info => 2600, DialogueClass.Plan => 6000, DialogueClass.Micro => 2200, _ => 6000 };
        if (_bank.Lines == 0) return Speak(bot, line.Text, priority, patience, ToneFor(bot, line));
        if (!_casts.TryGetValue(bot.Slot, out var cast)) return false;
        string key = VoiceBank.KeyOf(line.Template, line.Situation, line.Tokens);
        var clip = _bank.Find(cast.Voice, key, _rng);
        // Easter egg: now and then a line comes out as an anime hero or a stage actor. Never for information that somebody needs.
        if (line.Class is DialogueClass.Social or DialogueClass.Plan && _rng.Next(100) < _eggPercent)
        {
            var egg = EggVoices.Where(_bank.Has).ToArray();
            if (egg.Length > 0) clip = _bank.Find(egg[_rng.Next(egg.Length)], key, _rng) ?? clip;
        }
        if (clip == null) { if (_bank.HasKey(key)) _bankMisses++; return false; }
        return Speak(bot, line.Text, priority, patience, ToneFor(bot, line), clip);
    }

    private VoiceTone ToneFor(CCSPlayerController bot, in SaidLine line)
    {
        if (!bot.PawnIsAlive) return VoiceStyle.ToneOf(line.Situation, line.Class, _dialogue?.Social.MoodOf(bot.Slot) ?? Mood.Calm, false, false);
        bool fighting = bot.PlayerPawn.Value?.Bot?.IsEnemyVisible == true;
        if (_round.TryGetValue(bot.Slot, out var st)) fighting |= Server.CurrentTime - Math.Max(st.LastHurtAt, st.LastShotAt) < 2f;
        bool alone = bot.Slot == (line.Speaker.IsCt ? _ctClutchSlot : _tClutchSlot);
        return VoiceStyle.ToneOf(line.Situation, line.Class, _dialogue?.Social.MoodOf(bot.Slot) ?? Mood.Calm, fighting, alone);
    }

    private bool Speak(CCSPlayerController bot, string text, int priority, int patienceMs, VoiceTone tone = VoiceTone.Calm, VoiceClip? clip = null)
    {
        if (_speech == null || !_casts.TryGetValue(bot.Slot, out var cast)) return false;
        bool isCt = bot.Team == CsTeam.CounterTerrorist;
        if (_ttsMode < 2 && HumansOf(isCt).Count == 0) return false;
        string spoken = Spoken.From(text);
        if (spoken.Length < 2) return false;
        if (bot.Slot == _igl[isCt ? SideCt : SideT]) cast = cast with { Gain = cast.Gain * 1.15 };
        _speech.Say(new SpeechJob(bot.Slot, isCt, spoken, cast, priority, SpeechService.NowMs + patienceMs, !bot.PawnIsAlive, tone, clip));
        return true;
    }

    // Asking the game for all players is the most expensive part of sending, so the answer is kept for a moment.
    private static readonly long[] HumansAt = [long.MinValue, long.MinValue];
    private static readonly List<int>[] Humans = [new(), new()];

    private static List<int> HumansOf(bool isCt)
    {
        int side = isCt ? 1 : 0;
        long now = SpeechService.NowMs;
        if (now - 250 < HumansAt[side]) return Humans[side];
        HumansAt[side] = now;
        Humans[side].Clear();
        foreach (var p in Utilities.GetPlayers())
            if (p is { IsValid: true, IsBot: false, IsHLTV: false } && p.Team == (isCt ? CsTeam.CounterTerrorist : CsTeam.Terrorist)) Humans[side].Add(p.Slot);
        return Humans[side];
    }

    private void SpeechReset()
    {
        _speech?.Clear();
        _spokenQueue[0].Clear();
        _spokenQueue[1].Clear();
        // A sentence that is already running is finished, like at the start of a real round.
    }

    // Runs every tick on wall clock time, so a different host_timescale does not change the voice.
    private void SpeechTick()
    {
        if (_speech == null) return;
        while (_speech.TryTake(out var made)) _spokenQueue[made.Job.IsCt ? 1 : 0].Add(made);
        long now = SpeechService.NowMs;
        for (int side = 0; side < 2; side++)
        {
            if (_playing[side] == null && _spokenQueue[side].Count > 0) StartNext(side, now);
            if (_playing[side] is { } p && !Send(p, side == 1, now)) _playing[side] = null;
        }
    }

    private void StartNext(int side, long now)
    {
        _voiceLate += _spokenQueue[side].RemoveAll(u => now > u.Job.Deadline);
        if (_spokenQueue[side].Count == 0) return;
        var next = _spokenQueue[side].OrderBy(u => u.Job.Priority).ThenBy(u => u.Job.Deadline).First();
        _spokenQueue[side].Remove(next);
        _playing[side] = new Playing { Line = next, StartedAt = now, Section = ++_voiceSection };
        _voiceLines++;
        if (_ttsMode == 2) Log($"voice [{(side == 1 ? "CT" : "T")}] slot={next.Job.Slot} {next.Job.Cast.Voice} {next.LengthMs} ms, made in {next.MadeInMs} ms{(next.Job.Clip != null ? " (recorded)" : next.Cached ? " (cache)" : "")} [{next.Job.Tone}]: {next.Job.Text}");
    }

    private bool Send(Playing p, bool isCt, long now)
    {
        var job = p.Line.Job;
        var bot = Utilities.GetPlayerFromSlot(job.Slot);
        // Shot in the middle of a sentence: the sentence ends there.
        if (bot is not { IsValid: true } || (!job.Dead && !bot.PawnIsAlive)) return false;
        var messages = p.Line.Messages;
        const int messageMs = VoiceFx.PacketsPerMessage * 10, mostPerTick = 5;
        // After a hitch the sentence goes on where it was. Sending everything at once would cause the next hitch.
        long behind = now - p.StartedAt + LeadMs - p.Next * messageMs;
        if (p.Next < messages.Length && behind > mostPerTick * messageMs) p.StartedAt += behind - mostPerTick * messageMs;
        while (p.Next < messages.Length && p.Next * messageMs <= now - p.StartedAt + LeadMs)
        {
            var (data, offsets) = messages[p.Next];
            foreach (int human in HumansOf(isCt))
            {
                int? r = null;
                try
                {
                    r = _api?.SendVoiceFrame(human, job.Slot, 0, data, data.Length, VoiceFx.Rate, 1f, p.SentBytes, p.Section, -1, (uint)offsets.Length, offsets, offsets.Length, -1, -1);
                }
                catch (Exception ex) { WarnApi("SendVoiceFrame", human, ex); }
                if (r == 0) _voiceFrames++;
                else { _voiceErrors++; _voiceLastError = r; }
            }
            p.Next++;
            p.SentBytes += data.Length; // The client plays nothing if this stays 0: it orders the stream by byte position.
        }
        return p.Next < messages.Length || now - p.StartedAt < p.Line.LengthMs + 180; // short breath before the next speaker
    }
}
