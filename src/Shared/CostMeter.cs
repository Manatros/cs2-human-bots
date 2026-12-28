// SPDX-License-Identifier: MIT
// Shared by HumanBots and HumanNades: what the plugin costs per server tick, in fights and outside, and which handler it is.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

namespace BotCost;

public sealed class CostMeter
{
    private const int FightTicks = 64;       // a shot or a hit within the last second
    private const double LongGapMs = 33;     // at 64 ticks the next one comes after 15.6 ms

    private sealed class Handler { public long Sum, Max, Bytes; public int Calls; }

    private sealed class Phase
    {
        public readonly int[] Buckets = new int[201]; // 0.1 ms each, the last one is "20 ms and more"
        public long Sum, Max;
        public int Ticks, Gaps;
        public double GapMax;

        public double P99Ms()
        {
            int left = Ticks / 100;
            for (int i = Buckets.Length - 1; i > 0; i--) if ((left -= Buckets[i]) < 0) return (i + 1) * 0.1;
            return 0.1;
        }
    }

    private readonly Dictionary<string, Handler> _handlers = new();
    private readonly Dictionary<string, long> _inTick = new();
    private Phase _quiet = new(), _fight = new();
    private string _worst = "-";
    private long _worstTicks, _tickSum, _tickBegan;
    private int _tick = -1, _fightUntil = -1, _depth;
    private int[] _collections = Collections();
    private readonly List<string> _late = new();   // what was going on in the longest breaks between two ticks
    private long _bytes, _mark = -1;
    private string _mark0 = "";
    private double _pauseBase = PauseMs(), _pauseSeen = PauseMs(), _pauseMax;

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
    private static double PauseMs() => GC.GetTotalPauseDuration().TotalMilliseconds;
    private static int[] Collections() => [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];

    public void Fight(int tick) => _fightUntil = tick + FightTicks;

    // Something the game itself is busy with, e.g. a new round. Late ticks say how long ago it was.
    public void Mark(string what) => (_mark0, _mark) = (what, Stopwatch.GetTimestamp());

    public long Begin(int tick)
    {
        long now = Stopwatch.GetTimestamp();
        if (_depth == 0)
        {
            if (tick != _tick) NextTick(tick, now);
            _bytes = GC.GetAllocatedBytesForCurrentThread();
        }
        _depth++;
        return now;
    }

    // Handlers inside other handlers count for the outer one only.
    public void End(string name, long began)
    {
        if (--_depth > 0) return;
        _depth = 0;
        long took = Stopwatch.GetTimestamp() - began;
        _tickSum += took;
        _inTick[name] = _inTick.GetValueOrDefault(name) + took;
        if (!_handlers.TryGetValue(name, out var h)) _handlers[name] = h = new();
        h.Sum += took;
        h.Bytes += GC.GetAllocatedBytesForCurrentThread() - _bytes;
        h.Max = Math.Max(h.Max, took);
        h.Calls++;
    }

    private void NextTick(int tick, long now)
    {
        if (_tick >= 0)
        {
            var phase = _tick <= _fightUntil ? _fight : _quiet;
            phase.Ticks++;
            phase.Sum += _tickSum;
            phase.Max = Math.Max(phase.Max, _tickSum);
            phase.Buckets[Math.Min((int)(Ms(_tickSum) * 10), phase.Buckets.Length - 1)]++;
            // Only neighbours: after a map change or a pause the distance says nothing.
            if (tick == _tick + 1)
            {
                double gap = Ms(now - _tickBegan);
                if (gap > LongGapMs)
                {
                    phase.Gaps++;
                    if (_late.Count < 8)
                        _late.Add(Text($"{gap:0}ms(own={Ms(_tickSum):0.0} gc={PauseMs() - _pauseSeen:0.0} {(_mark < 0 ? "-" : _mark0)}+{(_mark < 0 ? 0 : Ms(now - _mark) / 1000):0.0}s)"));
                }
                phase.GapMax = Math.Max(phase.GapMax, gap);
            }
            if (_tickSum > _worstTicks)
            {
                _worstTicks = _tickSum;
                _worst = string.Join(' ', _inTick.OrderByDescending(x => x.Value).Take(3).Select(x => Text($"{x.Key}:{Ms(x.Value):0.0}")));
            }
        }
        double pause = PauseMs();
        _pauseMax = Math.Max(_pauseMax, pause - _pauseSeen);
        _pauseSeen = pause;
        (_tick, _tickBegan, _tickSum) = (tick, now, 0);
        _inTick.Clear();
    }

    private static string Text(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    private static string Line(string name, Phase p) =>
        Text($"{name}: ticks={p.Ticks} avg={(p.Ticks > 0 ? Ms(p.Sum) * 1000 / p.Ticks : 0):0}us p99={p.P99Ms():0.0}ms max={Ms(p.Max):0.0}ms late_ticks={p.Gaps} longest_gap={p.GapMax:0}ms");

    // One report per period, then everything starts again.
    public IEnumerable<string> Report()
    {
        if (_quiet.Ticks + _fight.Ticks == 0) yield break;
        int ticks = _quiet.Ticks + _fight.Ticks;
        yield return Line("cost quiet", _quiet);
        yield return Line("cost fight", _fight);
        yield return "cost worst tick: " + _worst;
        yield return "cost handlers: " + string.Join(", ", _handlers.OrderByDescending(x => x.Value.Sum).Take(6)
            .Select(x => Text($"{x.Key} {Ms(x.Value.Sum):0}ms n={x.Value.Calls} max={Ms(x.Value.Max):0.0}ms")));
        var now = Collections();
        yield return "cost memory: " + string.Join(", ", _handlers.OrderByDescending(x => x.Value.Bytes).Take(6)
            .Select(x => Text($"{x.Key} {x.Value.Bytes / 1024.0 / Math.Max(1, ticks):0.00}KB/tick")));
        if (_late.Count > 0) yield return "cost late ticks: " + string.Join(' ', _late);
        _late.Clear();
        yield return Text($"cost gc (all plugins): paused={PauseMs() - _pauseBase:0}ms longest={_pauseMax:0.0}ms gen0={now[0] - _collections[0]} gen1={now[1] - _collections[1]} gen2={now[2] - _collections[2]}");
        _quiet = new();
        _fight = new();
        _handlers.Clear();
        (_worst, _worstTicks, _pauseMax, _pauseBase, _collections) = ("-", 0, 0, PauseMs(), now);
    }
}
