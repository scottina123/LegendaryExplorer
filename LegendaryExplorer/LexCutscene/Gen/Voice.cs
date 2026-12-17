using System.Text.RegularExpressions;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LexCutscene.Dialogue;
using LexCutscene.Util;

namespace LexCutscene.Gen;

sealed class WordTime
{
    public string Word;
    public float Start, End;
}

sealed class VoiceAnalysis
{
    public string Source, Alignment;
    public float Start, End, Step = 0.01f;
    public List<WordTime> Words = [];
    public List<float> Peaks = [], EnergyDb = [], PitchHz = [];
    public List<float[]> Pauses = [], PossibleBreaths = [];

    public float Anchor(string word, bool after)
    {
        var parts = word.Split('#');
        var hits = Words.Where(w => w.Word.Equals(parts[0], StringComparison.OrdinalIgnoreCase)).ToList();
        int index = after ? hits.Count : 1;
        if (parts.Length > 1 && (parts.Length != 2 || !int.TryParse(parts[1], out index)))
            throw new UsageException($"Expected word or word#occurrence, got '{word}'");
        if (index <= 0 || index > hits.Count) throw new UsageException($"No match for '{word}' in {Source}");
        return after ? hits[index - 1].End : hits[index - 1].Start;
    }
}

static class Voice
{
    public static VoiceAnalysis Read(string pcc, NodeInfo node, VoiceCue cue)
    {
        if (cue.Wave != null)
            return Analyze(File.ReadAllBytes(cue.Wave), node.Text, node.VoStart, cue.Wave, cue.Words);
        using var pkg = Env.Open(pcc);
        var hits = pkg.Exports.Where(e => e.ClassName == "WwiseStream" && (cue.Stream > 0
            ? e.UIndex == cue.Stream
            : node.StrRef > 0 && Regex.IsMatch(e.ObjectName.Instanced, $@"(?<!\d){node.StrRef}(?!\d)"))).ToList();
        if (hits.Count > 1 && cue.Gender != null)
        {
            string suffix = cue.Gender.StartsWith("f", StringComparison.OrdinalIgnoreCase) ? "f" : "m";
            hits = hits.Where(e => Regex.IsMatch(e.ObjectName.Instanced, $"_{suffix}(_|$)", RegexOptions.IgnoreCase)).ToList();
        }
        if (hits.Count != 1) throw new UsageException($"{node.Id}: select one WwiseStream with stream or use wave. Matches: " +
            string.Join(", ", hits.Select(e => $"{e.UIndex} {e.ObjectName.Instanced}")));
        var stream = ObjectBinary.From<WwiseStream>(hits[0]);
        using var wav = WwiseAudio.DecodeWave(stream.ReadRaw());
        return Analyze(wav.ToArray(), node.Text, node.VoStart, hits[0].InstancedFullPath, cue.Words);
    }

    static (float[] Data, int Rate) Pcm(byte[] wave)
    {
        if (wave.Length < 44 || !wave.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !wave.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Expected PCM WAV");
        int format = 0, rate = 0, channels = 0, bits = 0;
        for (int i = 12; i <= wave.Length - 8;)
        {
            int n = BitConverter.ToInt32(wave, i + 4);
            if (n < 0 || n > wave.Length - i - 8) throw new InvalidDataException("Truncated WAV");
            if (wave.AsSpan(i, 4).SequenceEqual("fmt "u8) && n >= 16)
            {
                format = BitConverter.ToUInt16(wave, i + 8);
                channels = BitConverter.ToUInt16(wave, i + 10);
                rate = BitConverter.ToInt32(wave, i + 12);
                bits = BitConverter.ToUInt16(wave, i + 22);
                if (format == 65534 && n >= 40) format = BitConverter.ToUInt16(wave, i + 32);
            }
            if (wave.AsSpan(i, 4).SequenceEqual("data"u8))
            {
                if (rate is < 8000 or > 192000 || channels is < 1 or > 16 ||
                    !((format == 1 && bits is 16 or 24 or 32) || (format == 3 && bits == 32)))
                    throw new UsageException("Use 16/24/32-bit PCM or float32 WAV");
                int bytes = bits / 8;
                var samples = new float[n / (channels * bytes)];
                int at = i + 8;
                for (int j = 0; j < samples.Length; j++)
                    for (int c = 0; c < channels; c++, at += bytes)
                    {
                        float x = bits switch
                        {
                            16 => BitConverter.ToInt16(wave, at) / 32768f,
                            24 => ((sbyte)wave[at + 2] << 16 | wave[at + 1] << 8 | wave[at]) / 8388608f,
                            _ => format == 3 ? BitConverter.ToSingle(wave, at) : BitConverter.ToInt32(wave, at) / 2147483648f
                        };
                        if (!float.IsFinite(x)) throw new InvalidDataException("Non-finite WAV sample");
                        samples[j] += x / channels;
                    }
                return (samples, rate);
            }
            i += 8 + n + (n & 1);
        }
        throw new InvalidDataException("Missing WAV data");
    }

    // Short-time RMS and normalized autocorrelation. Pitch is omitted for noisy/unvoiced frames.
    public static VoiceAnalysis Analyze(byte[] wave, string text, float vo, string source, string words)
    {
        var (samples, rate) = Pcm(wave);
        var v = new VoiceAnalysis { Source = source, Alignment = words == null ? "estimated" : "provided" };
        int hop = rate / 100, skip = Math.Max(1, rate / 8000);
        float Time(int i) => MathF.Round(vo + (float)i * hop / rate, 4);
        v.Step = (float)hop / rate;
        for (int i = 0; i + hop <= samples.Length; i += hop)
        {
            double e = 0;
            for (int j = i; j < i + hop; j++) e += samples[j] * samples[j];
            float db = (float)(10 * Math.Log10(e / hop + 1e-10));
            v.EnergyDb.Add(MathF.Round(db, 1));
            double best = 0.5;
            int period = 0;
            if (db > -56)
                for (int lag = rate / 370; lag < rate / 72; lag += skip)
                {
                    double xy = 0, xx = 0, yy = 0;
                    int end = Math.Min(i + hop * 2, samples.Length - lag);
                    if (end - i < hop) break;
                    for (int k = i; k < end; k += skip)
                    {
                        float a = samples[k], b = samples[k + lag];
                        xx += a * a; yy += b * b; xy += a * b;
                    }
                    double correlation = xy / Math.Sqrt(xx * yy + 1e-15);
                    if (correlation > best + 0.01) { best = correlation; period = lag; }
                }
            v.PitchHz.Add(period == 0 ? 0 : MathF.Round((float)rate / period, 1));
        }
        var energy = v.EnergyDb;
        int count = energy.Count;
        if (count < 4 || energy.Max() < -70) throw new UsageException($"No usable voice in {source}");
        float gate = Math.Max(-64, energy.Order().ElementAt((int)(count * .94)) - 26);
        int first = energy.FindIndex(x => x >= gate), last = energy.FindLastIndex(x => x >= gate);
        if (first < 0) throw new UsageException($"No usable speech above the noise threshold in {source}");
        v.Start = Time(first); v.End = Time(last + 1);
        for (int i = first; i <= last;)
        {
            if (energy[i] < gate)
            {
                int begin = i++;
                while (i <= last && energy[i] < gate) i++;
                if (i - begin >= 12) v.Pauses.Add([Time(begin), Time(i)]);
                continue;
            }
            int j = i;
            while (i <= last && v.PitchHz[i] == 0 && energy[i] < gate + 12 && energy[i] >= gate - 5) i++;
            if (i - j >= 12) v.PossibleBreaths.Add([Time(j), Time(i)]);
            if (i > j) continue;
            if (energy[i] > gate + 14 && energy[i] == energy.Skip(Math.Max(i - 12, 0)).Take(25).Max()
                && (v.Peaks.Count == 0 || Time(i) - v.Peaks[^1] >= .15f)) v.Peaks.Add(Time(i));
            i++;
        }
        if (words != null)
        {
            float prev = 0;
            foreach (var w in Json.ReadFile<List<WordTime>>(words))
            {
                if (string.IsNullOrWhiteSpace(w.Word) || w.Start < prev || !(w.End > w.Start && w.End <= (float)samples.Length / rate + .02f))
                    throw new UsageException("Word times must be ordered and within the voice recording");
                prev = w.End;
                v.Words.Add(new() { Word = w.Word, Start = vo + w.Start, End = vo + w.End });
            }
            return v;
        }
        // Estimate boundaries in active speech, snapping to local energy minima. Do not claim recognition.
        var tokens = Regex.Matches(text ?? "", @"[\p{L}\p{N}]+(?:['’][\p{L}]+)*").Select(m => m.Value).ToArray();
        var active = Enumerable.Range(first, last - first + 1).Where(i => energy[i] >= gate).ToArray();
        if (tokens.Length > active.Length) return v;
        int total = tokens.Sum(t => t.Length + 2), sum = 0, from = 0;
        for (int k = 0; k < tokens.Length; k++)
        {
            sum += tokens[k].Length + 2;
            int ideal = (int)Math.Round((double)active.Length * sum / total);
            int end = active.Length;
            if (k != tokens.Length - 1)
            {
                int min = from + 1, max = active.Length - (tokens.Length - k - 1);
                int lo = Math.Clamp(ideal - 7, min, max), hi = Math.Clamp(ideal + 7, min, max);
                end = Enumerable.Range(lo, hi - lo + 1).MinBy(j => energy[active[j]] +
                    1.15f * Math.Abs(j - ideal) - Math.Min(22, active[j] - active[j - 1]));
            }
            v.Words.Add(new() { Word = tokens[k], Start = Time(active[from]), End = Time(active[end - 1] + 1) });
            from = end;
        }
        return v;
    }
}
