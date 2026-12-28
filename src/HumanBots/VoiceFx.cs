using Concentus;
using Concentus.Enums;

namespace HumanBots;

// One network message: a few Opus packets, ready to send. Built by the worker, so the game thread only passes it on.
public readonly record struct VoiceMessage(byte[] Data, uint[] Offsets);

// Turns the raw voice into somebody on a headset: height, tempo, tone, loudness. Pure C#, no game access.
public static class VoiceFx
{
    public const int Rate = 48000, Frame = 480;
    public const int PacketsPerMessage = 3; // 30 ms per network message
    private const float Loudness = 0.15f, Ceiling = 0.89f;

    public static float[] ReadWav(byte[] wav, out int rate)
    {
        rate = 24000;
        int data = wav.AsSpan().IndexOf("data"u8);
        int fmt = wav.AsSpan().IndexOf("fmt "u8);
        if (data < 0 || fmt < 0 || fmt + 24 > wav.Length) throw new FormatException("no wav data");
        rate = BitConverter.ToInt32(wav, fmt + 12);
        if (BitConverter.ToInt16(wav, fmt + 22) != 16) throw new FormatException("wav is not 16 bit");
        if (rate is < 8000 or > 48000) throw new FormatException("unexpected sample rate");
        int from = data + 8, n = Math.Max(0, (wav.Length - from) / 2); // a streamed header does not know the length
        var pcm = new float[n];
        for (int i = 0; i < n; i++) pcm[i] = BitConverter.ToInt16(wav, from + i * 2) / 32768f;
        return pcm;
    }

    public static float[] Shape(float[] pcm, int rate, VoiceCast cast) => Shape(pcm, rate, cast, VoiceStyle.Of(VoiceTone.Calm));

    public static float[] Shape(float[] pcm, int rate, VoiceCast cast, Delivery how)
    {
        var x = Trim(pcm, rate, how.Tempo > 1.05 ? 0.10 : 0.20);
        if (x.Length < rate / 20) return [];
        double pitch = Math.Clamp(cast.Pitch * how.Pitch, 0.85, 1.18);
        // Resampling moves height and tempo together. Half of the tempo change stays, like a slightly different throat; the stretch does the rest.
        double tempo = Math.Clamp(how.Tempo * (1 + (cast.Pitch - 1) * 0.5), 0.85, 1.3);
        x = Stretch(x, rate, tempo / pitch);
        x = Resample(x, rate / (double)Rate * pitch, Melody(x, rate, how.Melody), rate / 100);
        Equalize(x, (float)Math.Clamp(cast.Mic, 0, 1));
        Compress(x, (float)Math.Clamp(how.Push, 0, 1));
        Level(x, (float)(Loudness * cast.Gain * how.Gain));
        int fade = Math.Min(Rate / 250, x.Length / 2);
        for (int i = 0; i < fade; i++) { x[i] *= i / (float)fade; x[^(i + 1)] *= i / (float)fade; }
        return x;
    }

    // For finished recordings: only even loudness and clean edges. The voice itself stays untouched.
    public static float[] Finish(float[] x48, double gain = 1.0)
    {
        var x = (float[])x48.Clone();
        Level(x, (float)(Loudness * gain));
        int fade = Math.Min(Rate / 200, x.Length / 2);
        for (int i = 0; i < fade; i++) { x[i] *= i / (float)fade; x[^(i + 1)] *= i / (float)fade; }
        return x;
    }

    // A call has to start at once, and nobody makes long pauses while calling.
    private static float[] Trim(float[] pcm, int rate, double longestPause)
    {
        int hop = rate / 200, blocks = pcm.Length / hop;
        if (blocks == 0) return [];
        var level = new float[blocks];
        float top = 0;
        for (int b = 0; b < blocks; b++)
        {
            float sum = 0;
            for (int i = b * hop; i < (b + 1) * hop; i++) sum += pcm[i] * pcm[i];
            level[b] = MathF.Sqrt(sum / hop);
            top = Math.Max(top, level[b]);
        }
        float gate = Math.Clamp(top * 0.03f, 0.0015f, 0.012f);
        int first = Array.FindIndex(level, l => l > gate), last = Array.FindLastIndex(level, l => l > gate);
        if (first < 0) return [];
        first = Math.Max(0, first - 4);          // 20 ms before: soft consonants
        last = Math.Min(blocks - 1, last + 16);  // 80 ms after: the voice fades out
        int keep = Math.Max(4, (int)(longestPause * rate / hop));
        var result = new List<float>((last - first + 1) * hop);
        for (int b = first; b <= last;)
        {
            int e = b;
            while (e <= last && level[e] <= gate) e++;
            if (e - b <= keep)
            {
                e = Math.Max(e, b + 1);
                result.AddRange(pcm.AsSpan(b * hop, (e - b) * hop));
            }
            else
            {
                // Cut out of the middle of the pause with a short cross fade.
                int half = keep / 2;
                var left = pcm.AsSpan(b * hop, half * hop);
                var right = pcm.AsSpan((e - half) * hop, half * hop);
                int at = result.Count;
                result.AddRange(left);
                for (int i = 0; i < hop; i++)
                {
                    float f = i / (float)hop;
                    result[at + left.Length - hop + i] = left[left.Length - hop + i] * (1 - f) + right[i] * f;
                }
                result.AddRange(right[hop..]);
            }
            b = e;
        }
        return result.ToArray();
    }

    // Changes the tempo and keeps the height (WSOLA): overlapping pieces, each taken where it fits the last one best.
    public static float[] Stretch(float[] x, int rate, double speed)
    {
        if (Math.Abs(speed - 1) < 0.01) return x;
        int hop = rate / 80, seek = rate / 125; // 12.5 ms steps, 8 ms search
        if (x.Length < hop * 6) return x;
        var y = new float[(int)(x.Length / speed) + 2 * hop];
        var window = new float[2 * hop];
        for (int i = 0; i < window.Length; i++) window[i] = 0.5f - 0.5f * MathF.Cos(MathF.PI * (i + 0.5f) / hop);
        for (int i = 0; i < hop; i++) y[i] = x[i];
        for (int i = 0; i < hop; i++) y[hop + i] = x[hop + i] * window[hop + i];
        int taken = 0, written = hop;
        for (int k = 1; ; k++, written += hop)
        {
            int want = (int)(k * hop * speed), natural = taken + hop;
            if (want + seek + 2 * hop >= x.Length || natural + hop >= x.Length || written + 2 * hop > y.Length) break;
            int best = want;
            float bestScore = float.MinValue;
            for (int c = Math.Max(0, want - seek); c <= want + seek; c += 2)
            {
                float dot = 0, energy = 1e-6f;
                for (int i = 0; i < hop; i += 2) { dot += x[natural + i] * x[c + i]; energy += x[c + i] * x[c + i]; }
                float score = dot / MathF.Sqrt(energy);
                if (score > bestScore) { bestScore = score; best = c; }
            }
            for (int i = 0; i < 2 * hop; i++) y[written + i] += x[best + i] * window[i];
            taken = best;
        }
        // The rest follows without a jump: the last piece was taken at "taken", its second half is still fading out.
        int from = taken + hop, rest = Math.Min(x.Length - from, y.Length - written);
        for (int i = 0; i < rest; i++) y[written + i] = i < hop ? y[written + i] + x[from + i] * window[i] : x[from + i];
        return y[..(written + Math.Max(0, rest))];
    }

    // Windowed sinc. Straight lines between the samples would add a metallic hiss.
    private const int Half = 16, Phases = 256;
    private static readonly float[] Sinc = MakeSinc();

    private static float[] MakeSinc()
    {
        var t = new float[(Phases + 1) * Half * 2];
        for (int p = 0; p <= Phases; p++)
        {
            double sum = 0;
            for (int i = 0; i < Half * 2; i++)
            {
                double d = i - (Half - 1) - p / (double)Phases;
                double s = d == 0 ? 1 : Math.Sin(Math.PI * d * 0.94) / (Math.PI * d * 0.94);
                double w = Math.Abs(d) >= Half ? 0 : 0.42 + 0.5 * Math.Cos(Math.PI * d / Half) + 0.08 * Math.Cos(2 * Math.PI * d / Half);
                sum += s * w;
                t[p * Half * 2 + i] = (float)(s * w);
            }
            for (int i = 0; i < Half * 2; i++) t[p * Half * 2 + i] /= (float)sum;
        }
        return t;
    }

    // step = how far the input moves per output sample. Always below 1.3 here, the voices have half the output rate.
    // bend = extra height in semitones, one value per hop of the input.
    private static float[] Resample(float[] x, double step, float[] bend, int hop)
    {
        var y = new float[(int)(x.Length / step * 1.2) + 1];
        int n = 0;
        for (double at = 0; at < x.Length - 1 && n < y.Length; n++)
        {
            int k = (int)at, from = k - Half + 1;
            var taps = Sinc.AsSpan((int)((at - k) * Phases + 0.5) * Half * 2, Half * 2);
            float sum = 0;
            for (int j = Math.Max(0, -from), end = Math.Min(taps.Length, x.Length - from); j < end; j++) sum += x[from + j] * taps[j];
            y[n] = sum;
            double b = 0;
            if (bend.Length > 0)
            {
                double h = Math.Min(at / hop, bend.Length - 1);
                int i0 = (int)h, i1 = Math.Min(i0 + 1, bend.Length - 1);
                b = bend[i0] + (bend[i1] - bend[i0]) * (h - i0);
            }
            at += b == 0 ? step : step * Math.Pow(2, b / 12);
        }
        return y[..n];
    }

    // Finds the speech melody (autocorrelation, 100 values per second) and returns how much each moment has to go up or down
    // so that the range comes close to the wanted one. Changes slowly and by 2.5 semitones at most, so a wrong value is not heard.
    public static float[] Melody(float[] x, int rate, double wanted)
    {
        int hop = rate / 100, frames = x.Length / hop;
        const int thin = 3;                              // 8 kHz is enough to find the height
        int low = rate / thin / 380, high = rate / thin / 70, window = high * 2;
        var small = new float[x.Length / thin];
        for (int i = 0; i < small.Length; i++) small[i] = (x[i * thin] + x[i * thin + 1] + x[i * thin + 2]) / thin;
        var note = new float[frames];                    // semitones, 0 = no voice
        Span<float> score = stackalloc float[high + 1];
        for (int f = 0; f < frames; f++)
        {
            int at = f * hop / thin - window / 2;
            if (at < 0 || at + window + high >= small.Length) continue;
            float energy = 0;
            for (int i = 0; i < window; i++) energy += small[at + i] * small[at + i];
            if (energy < 1e-4f * window) continue;
            float best = 0;
            for (int lag = low; lag <= high; lag++)
            {
                float dot = 0, other = 1e-9f;
                for (int i = 0; i < window; i++) { dot += small[at + i] * small[at + lag + i]; other += small[at + lag + i] * small[at + lag + i]; }
                score[lag] = dot / MathF.Sqrt(energy * other);
                best = Math.Max(best, score[lag]);
            }
            if (best < 0.6f) continue;
            // The first strong peak: later ones are an octave too low.
            for (int lag = low + 1; lag < high; lag++)
                if (score[lag] > best * 0.92f && score[lag] >= score[lag - 1] && score[lag] >= score[lag + 1])
                {
                    note[f] = 12 * MathF.Log2(rate / (float)thin / lag / 20);
                    break;
                }
        }
        var voiced = note.Where(v => v > 0).Order().ToArray();
        if (voiced.Length < 15) return [];
        float middle = voiced[voiced.Length / 2], range = voiced[voiced.Length * 95 / 100] - voiced[voiced.Length * 5 / 100];
        float more = (float)Math.Clamp(wanted / Math.Max(range, 1.5f), 1.0, 1.9) - 1f;
        if (more < 0.05f) return [];
        var bend = new float[frames];
        float value = 0;
        for (int f = 0; f < frames; f++)
        {
            float off = note[f] > 0 && Math.Abs(note[f] - middle) < 7 ? (note[f] - middle) * more : value * 0.9f;
            bend[f] = value = Math.Clamp(off, -2.5f, 2.5f);
        }
        var smooth = new float[frames];
        const int reach = 5;
        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            int count = 0;
            for (int k = Math.Max(0, f - reach); k <= Math.Min(frames - 1, f + reach); k++, count++) sum += bend[k];
            smooth[f] = sum / count;
        }
        return smooth;
    }

    // mic 0 = studio, 1 = cheap headset: thinner, a little nasal, less air. Even the worst one stays easy to understand.
    private static void Equalize(float[] x, float mic)
    {
        Filter(x, HighPass(80 + 110 * mic));
        Filter(x, Peak(260, 0.9, -1 - 2.5 * mic));  // boxy room sound
        Filter(x, Peak(3000, 0.8, 1 + 2.5 * mic));  // clear consonants through gunfire
        Filter(x, LowPass(12500 - 5000 * mic));
    }

    private readonly record struct Biquad(float B0, float B1, float B2, float A1, float A2);

    private static Biquad HighPass(double f)
    {
        double w = 2 * Math.PI * f / Rate, c = Math.Cos(w), a = Math.Sin(w) / Math.Sqrt(2), n = 1 + a;
        return new((float)((1 + c) / 2 / n), (float)(-(1 + c) / n), (float)((1 + c) / 2 / n), (float)(-2 * c / n), (float)((1 - a) / n));
    }

    private static Biquad LowPass(double f)
    {
        double w = 2 * Math.PI * f / Rate, c = Math.Cos(w), a = Math.Sin(w) / Math.Sqrt(2), n = 1 + a;
        return new((float)((1 - c) / 2 / n), (float)((1 - c) / n), (float)((1 - c) / 2 / n), (float)(-2 * c / n), (float)((1 - a) / n));
    }

    private static Biquad Peak(double f, double q, double db)
    {
        double w = 2 * Math.PI * f / Rate, c = Math.Cos(w), g = Math.Pow(10, db / 40), a = Math.Sin(w) / (2 * q), n = 1 + a / g;
        return new((float)((1 + a * g) / n), (float)(-2 * c / n), (float)((1 - a * g) / n), (float)(-2 * c / n), (float)((1 - a / g) / n));
    }

    private static void Filter(float[] x, Biquad f)
    {
        float s1 = 0, s2 = 0;
        for (int i = 0; i < x.Length; i++)
        {
            float v = x[i], y = f.B0 * v + s1;
            s1 = f.B1 * v - f.A1 * y + s2;
            s2 = f.B2 * v - f.A2 * y;
            x[i] = y;
        }
    }

    // Loud syllables go down, so the whole call can be louder and is heard over shots. Breath and hiss between the words go down too, like the noise gate of a headset.
    private static void Compress(float[] x, float push)
    {
        float level = ActiveLevel(x);
        if (level <= 0) return;
        float threshold = level * (1.3f - 0.6f * push), power = 1f / (1.4f + 1.6f * push) - 1f, floor = level * 0.07f;
        float attack = 1 - MathF.Exp(-1f / (0.004f * Rate)), release = 1 - MathF.Exp(-1f / (0.09f * Rate)), env = 0;
        for (int i = 0; i < x.Length; i++)
        {
            float v = Math.Abs(x[i]);
            env += (v > env ? attack : release) * (v - env);
            if (env > threshold) x[i] *= MathF.Pow(env / threshold, power);
            else if (env < floor) x[i] *= Math.Max(0.1f, env / floor);
        }
    }

    // Sets the loudness and holds single peaks below the ceiling without cutting them off.
    private static void Level(float[] x, float target)
    {
        float level = ActiveLevel(x);
        if (level <= 0) return;
        float gain = Math.Min(target / level, 12f);
        const int ahead = Rate / 400; // 2.5 ms
        float release = MathF.Exp(-1f / (0.06f * Rate)), hold = 1f;
        var limit = new float[x.Length];
        for (int i = x.Length - 1; i >= 0; i--)
        {
            // Backwards: the gain is already down when the peak arrives.
            float need = Math.Min(1f, Ceiling / Math.Max(1e-6f, Math.Abs(x[i]) * gain));
            hold = Math.Min(need, hold + (1f - hold) / ahead);
            limit[i] = hold;
        }
        hold = 1f;
        for (int i = 0; i < x.Length; i++)
        {
            hold = Math.Min(limit[i], 1f - (1f - hold) * release);
            x[i] *= gain * hold;
        }
    }

    // Loudness of the spoken parts only.
    private static float ActiveLevel(float[] x)
    {
        float top = 0;
        foreach (float v in x) top = Math.Max(top, Math.Abs(v));
        const int block = Rate / 50;
        double sum = 0;
        int n = 0;
        for (int b = 0; b < x.Length; b += block)
        {
            double e = 0;
            int end = Math.Min(x.Length, b + block);
            for (int i = b; i < end; i++) e += x[i] * x[i];
            if (Math.Sqrt(e / (end - b)) < top * 0.05) continue;
            sum += e;
            n += end - b;
        }
        return n > 0 ? (float)Math.Sqrt(sum / n) : 0;
    }

    public static byte[][] Encode(float[] pcm)
    {
        using var enc = OpusCodecFactory.CreateEncoder(Rate, 1, OpusApplication.OPUS_APPLICATION_AUDIO);
        enc.Bitrate = 56000;
        enc.Complexity = 6;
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

    public static VoiceMessage[] Bundle(byte[][] packets)
    {
        var list = new VoiceMessage[(packets.Length + PacketsPerMessage - 1) / PacketsPerMessage];
        for (int m = 0; m < list.Length; m++)
        {
            int from = m * PacketsPerMessage, n = Math.Min(PacketsPerMessage, packets.Length - from), bytes = 0;
            var offsets = new uint[n];
            for (int i = 0; i < n; i++) offsets[i] = (uint)(bytes += packets[from + i].Length);
            var data = new byte[bytes];
            for (int i = 0, at = 0; i < n; at += packets[from + i].Length, i++) packets[from + i].CopyTo(data, at);
            list[m] = new VoiceMessage(data, offsets);
        }
        return list;
    }
}
