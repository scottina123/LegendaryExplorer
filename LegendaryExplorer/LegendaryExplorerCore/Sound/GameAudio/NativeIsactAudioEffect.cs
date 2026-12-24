using System;
using System.Collections.Generic;
using System.Linq;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.ISACT;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorerCore.Sound.GameAudio;

/// <summary>
/// Resolved ISACT bank effect parameters for an LE1 sample (from its ICB event track and ISB metadata).
/// </summary>
public sealed record IsactBankEffects(
    float Gain,
    float Pitch,
    float DirectHf,
    float ReverbSend,
    bool UsedNativeGameModule,
    IReadOnlyList<string> Descriptions)
{
    public bool HasEffects =>
        MathF.Abs(Gain - 1f) > 0.005f ||
        MathF.Abs(Pitch - 1f) > 0.005f ||
        DirectHf < 0.995f ||
        ReverbSend > 0.005f;

    public string Summary => Descriptions.Count > 0 ? string.Join(", ", Descriptions) : "None";

    public static IsactBankEffects Identity(bool nativeLoaded) =>
        new(1f, 1f, 1f, 0f, nativeLoaded, Array.Empty<string>());
}

/// <summary>
/// Resolves and applies LE1 ISACT bank effects (gain boost, event track gain, pitch, direct HF rolloff,
/// and aux reverb send) while ensuring <c>MassEffect1.exe</c> is converted and hosted via
/// <see cref="GameAudioDllHost"/>.
/// </summary>
public static class IsactBankEffectResolver
{
    /// <summary>
    /// Resolves ISACT bank effect parameters for a sample within a <c>SoundNodeWave</c> or standalone ISB.
    /// </summary>
    public static IsactBankEffects Resolve(ExportEntry soundNodeWaveExport, ISACTListBankChunk sampleEntry)
    {
        bool nativeLoaded = false;
        if (soundNodeWaveExport?.Game == MEGame.LE1)
            nativeLoaded = GameAudioDllHost.TryGetModule(MEGame.LE1, out _, out _);

        float gainBoost = 1f;
        if (sampleEntry?.GetChunk("gbst") is FloatBankChunk gbst && gbst.Value > 0f)
            gainBoost = gbst.Value;

        int? sampleIndex = (sampleEntry?.GetChunk("indx") as IntBankChunk)?.Value;
        int? bufferIndex = (sampleEntry?.GetChunk("s3di") as IntBankChunk)?.Value;

        ISACTBank icb = TryFindContentBank(soundNodeWaveExport);
        ISACTSoundTrack track = FindMatchingTrack(icb, sampleIndex, bufferIndex);

        float gain = gainBoost;
        float pitch = 1f;
        float directHf = 1f;
        float reverbSend = 0f;

        if (track != null)
        {
            float trackGain = MidpointPositive(track.MinGain, track.MaxGain, 1f);
            float direct = MidpointPositive(track.MinDirect, track.MaxDirect, 1f);
            gain *= trackGain * direct;
            pitch = MidpointPositive(track.MinPitch, track.MaxPitch, 1f);
            directHf = Math.Clamp(MidpointPositive(track.MinDirectHF, track.MaxDirectHF, 1f), 0.05f, 1f);

            if (track.SendEnable != null && track.MinSend != null && track.MaxSend != null)
            {
                int n = Math.Min(track.SendEnable.Length, Math.Min(track.MinSend.Length, track.MaxSend.Length));
                for (int i = 0; i < n; i++)
                {
                    if (track.SendEnable[i] != 0)
                    {
                        float s = MidpointPositive(track.MinSend[i], track.MaxSend[i], 0f);
                        reverbSend = Math.Max(reverbSend, Math.Clamp(s, 0f, 1f));
                    }
                }
            }
        }

        var desc = new List<string>();
        if (MathF.Abs(gain - 1f) > 0.005f)
            desc.Add($"Gain {20f * MathF.Log10(Math.Max(gain, 1e-4f)):+0.0;-0.0;0.0} dB");
        if (MathF.Abs(pitch - 1f) > 0.005f)
            desc.Add($"Pitch {pitch:0.##}x");
        if (directHf < 0.995f)
            desc.Add($"HF LPF {directHf:P0}");
        if (reverbSend > 0.005f)
            desc.Add($"Reverb Send {reverbSend:P0}");

        return new IsactBankEffects(gain, pitch, directHf, reverbSend, nativeLoaded, desc);
    }

    private static ISACTBank TryFindContentBank(ExportEntry soundNodeWaveExport)
    {
        if (soundNodeWaveExport?.FileRef == null)
            return null;

        try
        {
            if (soundNodeWaveExport.GetProperty<ObjectProperty>("BioStreamingData")?.ResolveToEntry(soundNodeWaveExport.FileRef) is ExportEntry linkedStreaming)
            {
                var linkedData = linkedStreaming.GetBinaryData<BioSoundNodeWaveStreamingData>();
                if (linkedData.BankPair?.ICBBank != null)
                    return linkedData.BankPair.ICBBank;
            }

            var wave = soundNodeWaveExport.GetBinaryData<SoundNodeWave>();
            if (wave.RawData is { Length: > 12 })
            {
                // Embedded SoundNodeWave contains an ISB; check sibling BioSoundNodeWaveStreamingData for matching ICB.
                string targetName = soundNodeWaveExport.ObjectName.Name;
                foreach (var exp in soundNodeWaveExport.FileRef.Exports)
                {
                    if (exp.ClassName != "BioSoundNodeWaveStreamingData")
                        continue;
                    if (!exp.ObjectName.Name.Contains(targetName, StringComparison.OrdinalIgnoreCase) &&
                        !targetName.Contains(exp.ObjectName.Name, StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        var streamData = exp.GetBinaryData<BioSoundNodeWaveStreamingData>();
                        if (streamData.BankPair?.ICBBank != null)
                            return streamData.BankPair.ICBBank;
                    }
                    catch { /* skip unreadable streaming data */ }
                }
            }

            // Streaming SoundNodeWave: inspect BioSoundNodeWaveStreamingData referenced by property or same package.
            foreach (var exp in soundNodeWaveExport.FileRef.Exports)
            {
                if (exp.ClassName != "BioSoundNodeWaveStreamingData")
                    continue;
                try
                {
                    var streamData = exp.GetBinaryData<BioSoundNodeWaveStreamingData>();
                    if (streamData.BankPair?.ICBBank != null)
                        return streamData.BankPair.ICBBank;
                }
                catch { /* skip */ }
            }
        }
        catch { /* ignore parse failure */ }

        return null;
    }

    private static ISACTSoundTrack FindMatchingTrack(ISACTBank icb, int? sampleIndex, int? bufferIndex)
    {
        if (icb == null)
            return null;

        var tracks = new List<ISACTSoundTrack>();
        foreach (var chunk in icb.GetAllBankChunks())
        {
            if (chunk is SoundEventSoundTracksFour sdtf && sdtf.SoundTracks != null)
                tracks.AddRange(sdtf.SoundTracks);
            else if (chunk is SoundEventSoundTracks sndt && sndt.SoundTracks != null)
                tracks.AddRange(sndt.SoundTracks);
        }

        if (tracks.Count == 0)
            return null;

        if (bufferIndex is >= 0)
        {
            var match = tracks.FirstOrDefault(t => t.BufferIndex == (uint)bufferIndex.Value || (t.BufferIndex & 0xFFFFu) == (uint)bufferIndex.Value);
            if (match != null) return match;
        }
        if (sampleIndex is >= 0)
        {
            var match = tracks.FirstOrDefault(t => t.BufferIndex == (uint)sampleIndex.Value || (t.BufferIndex & 0xFFFFu) == (uint)sampleIndex.Value);
            if (match != null) return match;
        }
        return null;
    }

    private static float MidpointPositive(float min, float max, float fallback)
    {
        if (!float.IsFinite(min) || !float.IsFinite(max))
            return fallback;
        if (min <= 0f && max <= 0f)
            return fallback;
        if (min <= 0f) return max;
        if (max <= 0f) return min;
        return 0.5f * (min + max);
    }
}

/// <summary>
/// Applies resolved <see cref="IsactBankEffects"/> (gain, pitch, direct HF low-pass, and aux reverb send)
/// to interleaved float PCM audio.
/// </summary>
public sealed class IsactAudioEffectProcessor
{
    private readonly IsactBankEffects effects;
    private readonly int sampleRate;
    private readonly int channels;
    private readonly float[] lpState;
    private readonly float lpAlpha;
    private readonly float[][] combBuffers;
    private readonly int[] combPos;
    private readonly float combFeedback;

    public int TailFrames => effects.ReverbSend > 0.005f ? (int)(sampleRate * 0.6f) : 0;

    public IsactAudioEffectProcessor(IsactBankEffects effects, int sampleRate, int channels)
    {
        ArgumentNullException.ThrowIfNull(effects);
        this.effects = effects;
        this.sampleRate = sampleRate;
        this.channels = channels;
        lpState = new float[channels];

        // Map DirectHF (0..1) to a gentle 1-pole low-pass cutoff (500 Hz .. Nyquist)
        float cutoff = 500f + effects.DirectHf * effects.DirectHf * Math.Min(18000f, sampleRate * 0.45f);
        float rc = 1f / (2f * MathF.PI * cutoff);
        float dt = 1f / sampleRate;
        lpAlpha = effects.DirectHf < 0.995f ? dt / (rc + dt) : 1f;

        if (effects.ReverbSend > 0.005f)
        {
            // Light Schroeder comb bank matching OpenAL/EAX room reverb send
            int[] baseDelaysMs = [29, 37, 43, 53];
            combBuffers = new float[baseDelaysMs.Length][];
            combPos = new int[baseDelaysMs.Length];
            for (int i = 0; i < baseDelaysMs.Length; i++)
                combBuffers[i] = new float[Math.Max(1, sampleRate * baseDelaysMs[i] / 1000)];
            combFeedback = 0.68f;
        }
    }

    public void Process(Span<float> interleaved)
    {
        int frames = interleaved.Length / channels;
        float gain = effects.Gain;
        bool doLp = lpAlpha < 0.999f;
        bool doRev = combBuffers != null;
        float send = effects.ReverbSend;

        for (int f = 0; f < frames; f++)
        {
            int idx = f * channels;
            float monoSum = 0f;
            for (int c = 0; c < channels; c++)
            {
                float s = interleaved[idx + c] * gain;
                if (doLp)
                {
                    lpState[c] += lpAlpha * (s - lpState[c]);
                    s = lpState[c];
                }
                interleaved[idx + c] = s;
                monoSum += s;
            }

            if (doRev)
            {
                float dryMono = monoSum / channels;
                float wet = 0f;
                for (int b = 0; b < combBuffers.Length; b++)
                {
                    var buf = combBuffers[b];
                    int p = combPos[b];
                    float delayed = buf[p];
                    buf[p] = dryMono + delayed * combFeedback;
                    combPos[b] = (p + 1) % buf.Length;
                    wet += delayed;
                }
                wet = wet * (0.25f * send);
                for (int c = 0; c < channels; c++)
                    interleaved[idx + c] += wet;
            }
        }
    }

    /// <summary>Resamples interleaved float PCM by <paramref name="pitch"/> (linear interpolation).</summary>
    public static float[] ApplyPitch(ReadOnlySpan<float> interleaved, int channels, float pitch)
    {
        if (MathF.Abs(pitch - 1f) <= 0.005f || interleaved.IsEmpty)
            return interleaved.ToArray();

        int srcFrames = interleaved.Length / channels;
        int dstFrames = Math.Max(1, (int)MathF.Floor(srcFrames / pitch));
        var output = new float[dstFrames * channels];
        for (int f = 0; f < dstFrames; f++)
        {
            float srcPos = f * pitch;
            int i0 = (int)srcPos;
            int i1 = Math.Min(i0 + 1, srcFrames - 1);
            float frac = srcPos - i0;
            for (int c = 0; c < channels; c++)
            {
                float v0 = interleaved[i0 * channels + c];
                float v1 = interleaved[i1 * channels + c];
                output[f * channels + c] = v0 + (v1 - v0) * frac;
            }
        }
        return output;
    }
}
