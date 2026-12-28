using System.Diagnostics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;

namespace HumanBots;

public enum PerfPart { Voice, Dialogue, Combat, Movement }

// Measures what the plugin costs on the game thread and counts server hitches. No game access, a few nanoseconds per call.
public sealed class PerfMonitor
{
    public const double HitchMs = 35;       // a tick is 15.6 ms: more than one tick was missed
    private const double PauseMs = 2000;    // map change, loading, debugger
    private static readonly int Parts = Enum.GetValues<PerfPart>().Length;

    private readonly long[] _ticks = new long[Parts], _worst = new long[Parts], _calls = new long[Parts];
    private long _lastTick;
    private TimeSpan _gcStart = GC.GetTotalPauseDuration();

    public int Ticks { get; private set; }
    public int Hitches { get; private set; }
    public int VoiceHitches { get; private set; } // while speech was being made
    public double WorstGap { get; private set; }

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    public void Tick(long now, bool makingSpeech)
    {
        double gap = _lastTick == 0 ? 0 : Ms(now - _lastTick);
        _lastTick = now;
        if (gap > PauseMs) return;
        Ticks++;
        WorstGap = Math.Max(WorstGap, gap);
        if (gap <= HitchMs) return;
        Hitches++;
        if (makingSpeech) VoiceHitches++;
    }

    public void Add(PerfPart part, long started)
    {
        long spent = Stopwatch.GetTimestamp() - started;
        int i = (int)part;
        _ticks[i] += spent;
        _calls[i]++;
        _worst[i] = Math.Max(_worst[i], spent);
    }

    public double AverageMs(PerfPart part) => _calls[(int)part] == 0 ? 0 : Ms(_ticks[(int)part]) / _calls[(int)part];
    public double WorstMs(PerfPart part) => Ms(_worst[(int)part]);

    public string Report()
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        double all = Ticks == 0 ? 0 : Ms(_ticks.Sum()) / Ticks;
        var parts = Enum.GetValues<PerfPart>().Select(p => string.Create(c, $"{p.ToString().ToLowerInvariant()}={AverageMs(p):0.000}/{WorstMs(p):0.0}"));
        return string.Create(c, $"ticks={Ticks} hitches={Hitches} voice_hitches={VoiceHitches} worst_gap_ms={WorstGap:0} plugin_ms_per_tick={all:0.000} avg/max_ms: {string.Join(' ', parts)} gc_pause_ms={(GC.GetTotalPauseDuration() - _gcStart).TotalMilliseconds:0}");
    }

    public void Reset()
    {
        Array.Clear(_ticks); Array.Clear(_worst); Array.Clear(_calls);
        Ticks = Hitches = VoiceHitches = 0;
        WorstGap = 0;
        _gcStart = GC.GetTotalPauseDuration();
    }
}

public sealed partial class HumanBotsPlugin
{
    // Nested timings are diagnostic only. Adding them to the top-level meter would double count.
    private struct DetailTime
    {
        private long _total, _max, _count;
        public void Add(long start)
        {
            long ticks = Stopwatch.GetTimestamp() - start;
            _total += ticks;
            _max = Math.Max(_max, ticks);
            _count++;
        }
        public string ReadAndReset()
        {
            double ms = 1000d / Stopwatch.Frequency;
            string result = FormattableString.Invariant($"{_count}/{_total * ms:0.000}/{_max * ms:0.000}");
            this = default;
            return result;
        }
    }
    private DetailTime _mindTime, _cornerTime, _sightTime;
    private readonly PerfMonitor _perf = new();
    private bool _perfLog = true;
    private int _madeBefore;

    [ConsoleCommand("humanbots_perf", "What the plugin costs: humanbots_perf 0|1|status|reset (1 = one log line per round)")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdPerf(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        string arg = cmd.ArgCount >= 2 ? cmd.GetArg(1).Trim().ToLowerInvariant() : "status";
        if (arg is "0" or "1") _perfLog = arg == "1";
        else if (arg == "reset") _perf.Reset();
        else if (arg != "status") { Answer(cmd, "Usage: humanbots_perf 0|1|status|reset"); return; }
        Answer(cmd, $"[HumanBots] perf log={(_perfLog ? 1 : 0)} {_perf.Report()}");
    }

    // One hook for both reports: "perf" (voices and late ticks per round) and "cost" (every handler, HumanBots.Cost.cs).
    private void Timed(PerfPart part, string name, Action work)
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        try { Measured(name, work); }
        finally { _perf.Add(part, began); }
    }

    private void Timed(PerfPart part, string name, int gen, Action work)
    {
        if (gen == _roundGen) Timed(part, name, work);
    }

    private void PerfRoundEnd()
    {
        if (_perfLog && _perf.Ticks > 0) Log($"perf R{_roundNo} {_perf.Report()} voices_made={(_speech?.Made ?? 0) - _madeBefore}");
        if (_perfLog) Log($"decision costs count/total_ms/max_ms mind={_mindTime.ReadAndReset()} corner={_cornerTime.ReadAndReset()} sight={_sightTime.ReadAndReset()}");
        else _mindTime = _cornerTime = _sightTime = default;
        _perf.Reset();
        _madeBefore = _speech?.Made ?? 0;
    }
}
