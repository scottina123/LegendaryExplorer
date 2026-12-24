using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using LegendaryExplorer.Tools.WwiseEditor;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.GameAudio;
using LegendaryExplorerCore.Sound.ISACT;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace LegendaryExplorer.Audio;

/// <summary>
/// Resolved bank audio effects for any LEX audio entry (LE2/LE3 Wwise or LE1 ISACT).
/// </summary>
public sealed class ResolvedBankAudioEffects
{
    public MEGame Game { get; }
    public WwiseResolvedFxChain WwiseChain { get; }
    public IsactBankEffects IsactEffects { get; }

    public bool HasEffects => (WwiseChain?.HasEffects ?? false) || (IsactEffects?.HasEffects ?? false);

    public IReadOnlyList<string> Notes => WwiseChain?.Notes ?? Array.Empty<string>();

    public string Summary
    {
        get
        {
            if (WwiseChain is { HasEffects: true })
                return WwiseChain.Summary;
            if (IsactEffects is { HasEffects: true })
                return IsactEffects.Summary;
            return "None";
        }
    }

    public ResolvedBankAudioEffects(MEGame game, WwiseResolvedFxChain wwiseChain = null, IsactBankEffects isactEffects = null)
    {
        Game = game;
        WwiseChain = wwiseChain;
        IsactEffects = isactEffects;
    }

    public static ResolvedBankAudioEffects Empty(MEGame game = MEGame.Unknown) => new(game);
}

/// <summary>
/// Unified entry point for resolving, previewing, and exporting Wwise (LE2/LE3) and ISACT (LE1)
/// audio with their bank effects applied through the converted game executable DLL harness.
/// </summary>
public static class BankAudioEffects
{
    /// <summary>Resolves bank effects for a WwiseStream, WwiseBank embedded WEM, or LE1 SoundNodeWave sample.</summary>
    public static ResolvedBankAudioEffects Resolve(ExportEntry export, object selectedSubItem = null)
    {
        if (export == null)
        {
            if (selectedSubItem is ISACTListBankChunk standaloneIsact)
            {
                var fx = IsactBankEffectResolver.Resolve(null, standaloneIsact);
                return new ResolvedBankAudioEffects(MEGame.LE1, isactEffects: fx);
            }
            return ResolvedBankAudioEffects.Empty();
        }

        return export.ClassName switch
        {
            "WwiseStream" => new ResolvedBankAudioEffects(export.Game, WwiseBankEffectResolver.ResolveForStreamExport(export)),
            "WwiseBank" when selectedSubItem is EmbeddedWEMFile wem =>
                new ResolvedBankAudioEffects(export.Game, WwiseBankEffectResolver.ResolveForBankExport(export, wem.Id)),
            "SoundNodeWave" when selectedSubItem is ISACTListBankChunk sample =>
                new ResolvedBankAudioEffects(export.Game, isactEffects: IsactBankEffectResolver.Resolve(export, sample)),
            _ => ResolvedBankAudioEffects.Empty(export.Game)
        };
    }

    /// <summary>Wraps a playback <see cref="ISampleProvider"/> with resolved Wwise or ISACT bank effects.</summary>
    public static ISampleProvider ApplyToPlayback(
        ISampleProvider source,
        ResolvedBankAudioEffects effects,
        Action<string> onWarning = null)
    {
        if (source == null || effects == null || !effects.HasEffects)
            return source;

        if (effects.WwiseChain is { HasEffects: true })
            return source.WithResolvedWwiseChain(effects.WwiseChain, onWarning);

        if (effects.IsactEffects is { HasEffects: true })
            return new IsactEffectSampleProvider(source, effects.IsactEffects);

        return source;
    }

    /// <summary>Renders a dry WAV stream through resolved Wwise or ISACT bank effects into a 16-bit PCM WAV.</summary>
    public static byte[] RenderWaveWithEffects(Stream dryWave, ResolvedBankAudioEffects effects, Action<string> onWarning = null)
    {
        ArgumentNullException.ThrowIfNull(dryWave);
        if (dryWave.CanSeek)
            dryWave.Position = 0;

        if (effects == null || !effects.HasEffects)
        {
            using var copy = new MemoryStream();
            dryWave.CopyTo(copy);
            return copy.ToArray();
        }

        if (effects.WwiseChain is { HasEffects: true })
            return VoiceEffectSamples.RenderWave(dryWave, effects.WwiseChain, onWarning);

        if (effects.IsactEffects is { HasEffects: true })
            return RenderIsactWave(dryWave, effects.IsactEffects);

        using var fallback = new MemoryStream();
        dryWave.CopyTo(fallback);
        return fallback.ToArray();
    }

    /// <summary>Exports a WwiseStream or WwiseBank media recording to WAV with its bank effects applied.</summary>
    public static ResolvedBankAudioEffects ExportWwiseWaveWithEffects(
        ExportEntry export,
        uint sourceId,
        byte[] rawMedia,
        string outputPath,
        Action<string> onWarning = null)
    {
        var resolved = export?.ClassName == "WwiseBank"
            ? new ResolvedBankAudioEffects(export.Game, WwiseBankEffectResolver.ResolveForBankExport(export, sourceId))
            : Resolve(export);

        if (!resolved.HasEffects)
        {
            WwiseAudio.ExportWave(rawMedia, outputPath);
            return resolved;
        }

        using var dryWave = WwiseAudio.DecodeWave(rawMedia);
        byte[] effected = RenderWaveWithEffects(dryWave, resolved, onWarning);
        File.WriteAllBytes(outputPath, effected);
        return resolved;
    }

    /// <summary>Exports an LE1 ISACT sample to WAV with its ISACT bank effects applied.</summary>
    public static ResolvedBankAudioEffects ExportIsactWaveWithEffects(
        ExportEntry soundNodeWaveExport,
        ISACTListBankChunk sampleEntry,
        string outputPath)
    {
        var resolved = new ResolvedBankAudioEffects(
            soundNodeWaveExport?.Game ?? MEGame.LE1,
            isactEffects: IsactBankEffectResolver.Resolve(soundNodeWaveExport, sampleEntry));

        if (!resolved.HasEffects)
        {
            AudioStreamHelper.ExportISACTWave(sampleEntry, outputPath);
            return resolved;
        }

        using var dryWave = AudioStreamHelper.GetWaveStreamFromISBEntry(sampleEntry, forceReturnWaveData: true)
            ?? throw new InvalidDataException($"Could not decode {sampleEntry.TitleInfo?.Value ?? "ISACT sample"}.");
        byte[] effected = RenderWaveWithEffects(dryWave, resolved);
        File.WriteAllBytes(outputPath, effected);
        return resolved;
    }

    private static byte[] RenderIsactWave(Stream dryWave, IsactBankEffects effects)
    {
        using var reader = new WaveFileReader(dryWave);
        var samples = reader.ToPlaybackSamples();
        int rate = samples.WaveFormat.SampleRate;
        int channels = samples.WaveFormat.Channels;

        var all = new List<float>();
        var chunk = new float[4096 * channels];
        int read;
        while ((read = samples.Read(chunk, 0, chunk.Length)) > 0)
        {
            for (int i = 0; i < read; i++)
                all.Add(chunk[i]);
        }

        float[] pitched = IsactAudioEffectProcessor.ApplyPitch(CollectionsMarshal.AsSpan(all), channels, effects.Pitch);
        var proc = new IsactAudioEffectProcessor(effects, rate, channels);
        int tailSamples = proc.TailFrames * channels;
        var full = new float[pitched.Length + tailSamples];
        pitched.CopyTo(full, 0);
        proc.Process(full);

        using var rendered = new MemoryStream();
        using (var writer = new WaveFileWriter(rendered, new WaveFormat(rate, 16, channels)))
        {
            var pcm = new short[full.Length];
            for (int i = 0; i < full.Length; i++)
                pcm[i] = (short)Math.Clamp(MathF.Round(full[i] * 32768f), short.MinValue, short.MaxValue);
            writer.Write(MemoryMarshal.AsBytes(pcm.AsSpan()));
        }
        return rendered.ToArray();
    }

    private sealed class IsactEffectSampleProvider : ISampleProvider
    {
        private readonly float[] data;
        private int position;

        public WaveFormat WaveFormat { get; }

        public IsactEffectSampleProvider(ISampleProvider source, IsactBankEffects effects)
        {
            WaveFormat = source.WaveFormat;
            int channels = WaveFormat.Channels;
            int rate = WaveFormat.SampleRate;

            var all = new List<float>();
            var chunk = new float[4096 * channels];
            int read;
            while ((read = source.Read(chunk, 0, chunk.Length)) > 0)
            {
                for (int i = 0; i < read; i++)
                    all.Add(chunk[i]);
            }

            float[] pitched = IsactAudioEffectProcessor.ApplyPitch(CollectionsMarshal.AsSpan(all), channels, effects.Pitch);
            var proc = new IsactAudioEffectProcessor(effects, rate, channels);
            int tailSamples = proc.TailFrames * channels;
            data = new float[pitched.Length + tailSamples];
            pitched.CopyTo(data, 0);
            proc.Process(data);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int remaining = data.Length - position;
            if (remaining <= 0)
                return 0;
            int n = Math.Min(count, remaining);
            data.AsSpan(position, n).CopyTo(buffer.AsSpan(offset, n));
            position += n;
            return n;
        }
    }
}
