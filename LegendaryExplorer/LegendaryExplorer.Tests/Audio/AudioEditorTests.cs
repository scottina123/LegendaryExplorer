using System;
using System.IO;
using System.Linq;
using System.Windows;
using LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel;
using LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel.AudioEditor;
using LegendaryExplorerCore.Packages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Audio;

[TestClass]
public class AudioEditorTests
{
    private static AudioEditorBuffer CreateSineBuffer(double seconds, int sampleRate = 24000, int channels = 1, float amplitude = 0.5f, double freqHz = 440.0)
    {
        int frames = (int)Math.Round(seconds * sampleRate);
        var samples = new float[frames * channels];
        for (int f = 0; f < frames; f++)
        {
            float v = (float)(amplitude * Math.Sin(2.0 * Math.PI * freqHz * f / sampleRate));
            for (int c = 0; c < channels; c++)
            {
                samples[f * channels + c] = v;
            }
        }
        return new AudioEditorBuffer(samples, sampleRate, channels);
    }

    private static AudioEditorBuffer CreateRampBuffer(int frames, int sampleRate = 10000, int channels = 1)
    {
        var samples = new float[frames * channels];
        for (int f = 0; f < frames; f++)
        {
            float v = (float)f / Math.Max(1, frames - 1);
            for (int c = 0; c < channels; c++)
            {
                samples[f * channels + c] = v;
            }
        }
        return new AudioEditorBuffer(samples, sampleRate, channels);
    }

    [TestMethod]
    public void DeleteKeepSilenceAndCutCopyPasteWorkCorrectly()
    {
        var buf = CreateRampBuffer(100, sampleRate: 100, channels: 1);
        var session = new AudioEditorSession();
        session.Load(buf);

        // Cut frames [20, 40) -> 80 frames remain, clipboard holds 20 frames
        session.SetSelectionFrames(20, 40);
        Assert.IsTrue(session.CutSelection());
        Assert.AreEqual(80, session.CurrentBuffer.FrameCount);
        Assert.IsTrue(session.HasClipboard);
        Assert.AreEqual(20, session.ClipboardBuffer.FrameCount);
        Assert.AreEqual(buf.Samples[40], session.CurrentBuffer.Samples[20], 1e-6f);

        // Paste clipboard back at playhead (frame 20) -> restores 100 frames
        Assert.IsTrue(session.Paste());
        Assert.AreEqual(100, session.CurrentBuffer.FrameCount);
        Assert.AreEqual(buf.Samples[20], session.CurrentBuffer.Samples[20], 1e-6f);

        // Silence selection [10, 20) -> length unchanged, samples zeroed
        session.SetSelectionFrames(10, 20);
        Assert.IsTrue(session.SilenceSelection());
        Assert.AreEqual(100, session.CurrentBuffer.FrameCount);
        Assert.IsTrue(session.CurrentBuffer.Samples.Skip(10).Take(10).All(s => s == 0f));
        Assert.IsTrue(session.CurrentBuffer.Samples[25] > 0f);

        // Keep selection [25, 75) -> 50 frames remain
        session.SetSelectionFrames(25, 75);
        Assert.IsTrue(session.KeepSelection());
        Assert.AreEqual(50, session.CurrentBuffer.FrameCount);
        Assert.AreEqual(buf.Samples[25], session.CurrentBuffer.Samples[0], 1e-6f);
    }

    [TestMethod]
    public void TrimSilenceRemovesLeadingAndTrailingSilence()
    {
        int sr = 10000;
        var silence = new float[sr]; // 1.0s silence
        var tone = CreateSineBuffer(0.5, sr, 1, amplitude: 0.6f).Samples; // 0.5s tone
        var combined = silence.Concat(tone).Concat(silence).ToArray();
        var buf = new AudioEditorBuffer(combined, sr, 1);

        var session = new AudioEditorSession();
        session.Load(buf);
        Assert.AreEqual(2.5, session.CurrentBuffer.DurationSeconds, 1e-4);

        Assert.IsTrue(session.TrimSilence(thresholdDb: -40.0, padSeconds: 0.02));
        // Should be ~0.5s + 0.04s padding (much shorter than 2.5s)
        Assert.IsTrue(session.CurrentBuffer.DurationSeconds is > 0.50 and < 0.60,
            $"Expected trimmed duration ~0.54s, got {session.CurrentBuffer.DurationSeconds:0.000}s");
    }

    [TestMethod]
    public void InsertSilenceAdjustsLengthAndShiftsSplitMarkers()
    {
        var buf = CreateSineBuffer(1.0, sampleRate: 10000, channels: 2, amplitude: 0.4f);
        var session = new AudioEditorSession();
        session.Load(buf);

        Assert.IsTrue(session.AddSplit(5000));
        session.SetPlayheadFrame(2000);
        Assert.IsTrue(session.InsertSilence(0.5, InsertSilencePosition.AtPlayhead));

        Assert.AreEqual(15000, session.CurrentBuffer.FrameCount);
        // Split marker at 5000 shifted by +5000 frames to 10000
        CollectionAssert.AreEqual(new[] { 10000 }, session.SplitFrames.ToArray());

        // Inserted frames [2000, 7000) are silent
        for (int f = 2000; f < 7000; f++)
        {
            Assert.AreEqual(0f, session.CurrentBuffer.Samples[f * 2]);
            Assert.AreEqual(0f, session.CurrentBuffer.Samples[f * 2 + 1]);
        }

        // Insert at start and end
        Assert.IsTrue(session.InsertSilence(0.25, InsertSilencePosition.AtStart));
        Assert.AreEqual(17500, session.CurrentBuffer.FrameCount);
        Assert.IsTrue(session.InsertSilence(0.25, InsertSilencePosition.AtEnd));
        Assert.AreEqual(20000, session.CurrentBuffer.FrameCount);
    }

    [TestMethod]
    public void VolumeNormalizeAndFadesAdjustAmplitudesAccurately()
    {
        var buf = CreateSineBuffer(1.0, sampleRate: 24000, channels: 1, amplitude: 0.25f);
        var session = new AudioEditorSession();
        session.Load(buf);

        // +6.02 dB doubles peak from 0.25 to ~0.5
        Assert.IsTrue(session.AdjustVolume(6.0206));
        Assert.AreEqual(0.5f, session.CurrentBuffer.ComputePeakAmplitude(), 0.01f);

        // Normalize to -1.0 dB (~0.89125)
        Assert.IsTrue(session.Normalize(-1.0));
        float expectedTarget = (float)Math.Pow(10.0, -1.0 / 20.0);
        Assert.AreEqual(expectedTarget, session.CurrentBuffer.ComputePeakAmplitude(), 0.005f);

        // Fade in across full track: first sample 0, last sample preserved
        var constant = new AudioEditorBuffer(Enumerable.Repeat(0.8f, 1000).ToArray(), 10000, 1);
        session.Load(constant);
        session.SelectAll();
        Assert.IsTrue(session.FadeIn());
        Assert.AreEqual(0f, session.CurrentBuffer.Samples[0], 1e-5f);
        Assert.AreEqual(0.4f, session.CurrentBuffer.Samples[500], 0.01f);
        Assert.AreEqual(0.8f, session.CurrentBuffer.Samples[999], 1e-5f);

        // Fade out across full track: first sample preserved, last sample 0
        session.Load(constant);
        session.SelectAll();
        Assert.IsTrue(session.FadeOut());
        Assert.AreEqual(0.8f, session.CurrentBuffer.Samples[0], 1e-5f);
        Assert.AreEqual(0.4f, session.CurrentBuffer.Samples[500], 0.01f);
        Assert.AreEqual(0f, session.CurrentBuffer.Samples[999], 1e-5f);
    }

    [TestMethod]
    public void SplitClipsAndUndoRedoHistoryWorkEndToEnd()
    {
        var buf = CreateSineBuffer(2.0, sampleRate: 10000, channels: 1, amplitude: 0.5f);
        var session = new AudioEditorSession();
        session.Load(buf);

        session.SetPlayheadFrame(5000);
        Assert.IsTrue(session.SplitAtPlayheadOrSelection());
        session.SetPlayheadFrame(12000);
        Assert.IsTrue(session.SplitAtPlayheadOrSelection());

        var clips = session.GetClips();
        Assert.AreEqual(3, clips.Count);
        Assert.AreEqual((0, 5000), (clips[0].StartFrame, clips[0].EndFrame));
        Assert.AreEqual((5000, 12000), (clips[1].StartFrame, clips[1].EndFrame));
        Assert.AreEqual((12000, 20000), (clips[2].StartFrame, clips[2].EndFrame));

        // Keep clip 2 (at playhead 8000)
        session.SetPlayheadFrame(8000);
        Assert.IsTrue(session.KeepClipAtPlayhead());
        Assert.AreEqual(7000, session.CurrentBuffer.FrameCount);
        Assert.IsFalse(session.HasSplits);
        Assert.IsTrue(session.IsModified);

        // Undo restores 20000 frames and both splits
        Assert.IsTrue(session.Undo());
        Assert.AreEqual(20000, session.CurrentBuffer.FrameCount);
        Assert.AreEqual(2, session.SplitFrames.Count);

        // Redo re-applies Keep Clip 2
        Assert.IsTrue(session.Redo());
        Assert.AreEqual(7000, session.CurrentBuffer.FrameCount);

        // Revert to original (and verify Revert itself is undoable)
        Assert.IsTrue(session.RevertToOriginal());
        Assert.AreEqual(20000, session.CurrentBuffer.FrameCount);
        Assert.IsFalse(session.DiffersFromOriginal);
        Assert.IsTrue(session.Undo());
        Assert.AreEqual(7000, session.CurrentBuffer.FrameCount);
    }

    [TestMethod]
    public void WavRoundTripAndPeakBucketingPreserveAudio()
    {
        var original = CreateSineBuffer(0.25, sampleRate: 24000, channels: 2, amplitude: 0.75f);
        using var ms = new MemoryStream();
        original.WriteWav(ms);
        ms.Position = 0;

        var reloaded = AudioEditorBuffer.FromStream(ms);
        Assert.AreEqual(original.SampleRate, reloaded.SampleRate);
        Assert.AreEqual(original.Channels, reloaded.Channels);
        Assert.AreEqual(original.FrameCount, reloaded.FrameCount);
        Assert.AreEqual(original.ComputePeakAmplitude(), reloaded.ComputePeakAmplitude(), 0.002f);

        var peaks = reloaded.ComputePeaks(50, 0, reloaded.FrameCount);
        Assert.AreEqual(50, peaks.Length);
        Assert.IsTrue(peaks.All(p => p.Max > 0.5f && p.Min < -0.5f && p.Rms > 0.2f));
    }

    [TestMethod]
    public void UniqueAfcNameAvoidsLocalReferencedAndKnownAfcsAndValidatesCustomNames()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"LEX_AfcNameTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string pkgPath = Path.Combine(tempDir, "BioD_Test_100.pcc");
            using IMEPackage pkg = MEPackageHandler.CreateAndOpenPackage(pkgPath, MEGame.LE3);

            // Simulate existing AFC files on disk and in game
            File.WriteAllBytes(Path.Combine(tempDir, "BioD_Test_100_Edited.afc"), []);
            File.WriteAllBytes(Path.Combine(tempDir, "BioD_Test_100_Edited_1.afc"), []);
            string[] knownGameAfcs = ["Audio", "BioD_Test_100_Edited_2.afc"];

            string generated = AudioEditorAfcHelper.GenerateUniqueAfcName(
                pkg,
                additionalKnownAfcs: knownGameAfcs,
                includeGameFiles: false);

            Assert.AreEqual("BioD_Test_100_Edited_3", generated);

            // Validate brand-new custom name
            var validNew = AudioEditorAfcHelper.ValidateCustomAfcName(
                "MyCustomDialogue.afc",
                pkg,
                additionalKnownAfcs: knownGameAfcs,
                includeGameFiles: false);
            Assert.IsTrue(validNew.IsValid);
            Assert.AreEqual("MyCustomDialogue", validNew.CleanName);
            Assert.AreEqual(AfcNameStatus.NewAfc, validNew.Status);
            Assert.IsFalse(validNew.IsCollision);

            // Validate existing local AFC collision
            var localCollision = AudioEditorAfcHelper.ValidateCustomAfcName(
                "BioD_Test_100_Edited",
                pkg,
                additionalKnownAfcs: knownGameAfcs,
                includeGameFiles: false);
            Assert.IsTrue(localCollision.IsValid);
            Assert.AreEqual(AfcNameStatus.ExistingLocalAfc, localCollision.Status);
            Assert.IsTrue(localCollision.IsCollision);

            // Validate existing game AFC collision
            var gameCollision = AudioEditorAfcHelper.ValidateCustomAfcName(
                "Audio",
                pkg,
                additionalKnownAfcs: knownGameAfcs,
                includeGameFiles: false);
            Assert.IsTrue(gameCollision.IsValid);
            Assert.AreEqual(AfcNameStatus.ExistingGameAfc, gameCollision.Status);
            Assert.IsTrue(gameCollision.IsCollision);

            // Validate invalid names
            var invalidChars = AudioEditorAfcHelper.ValidateCustomAfcName("bad/name!", pkg, includeGameFiles: false);
            Assert.IsFalse(invalidChars.IsValid);
            Assert.AreEqual(AfcNameStatus.Invalid, invalidChars.Status);

            var empty = AudioEditorAfcHelper.ValidateCustomAfcName("   ", pkg, includeGameFiles: false);
            Assert.IsFalse(empty.IsValid);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void ChangeSpeedSupportsSpeedUpSlowDownSelectionPitchPreservationAndUndo()
    {
        // 2.0s stereo tone at 24 kHz -> 48000 frames
        var buf = CreateSineBuffer(2.0, sampleRate: 24000, channels: 2, amplitude: 0.5f, freqHz: 300.0);
        var session = new AudioEditorSession();
        session.Load(buf);
        Assert.IsTrue(session.AddSplit(12000)); // 0.5s
        Assert.IsTrue(session.AddSplit(36000)); // 1.5s

        // Speed up selection [12000, 36000) (1.0s) by 2.0x -> becomes 0.5s (12000 frames), total becomes 1.5s (36000 frames)
        session.SetSelectionFrames(12000, 36000);
        Assert.IsTrue(session.ChangeSpeed(2.0, preservePitch: true));
        Assert.AreEqual(36000, session.CurrentBuffer.FrameCount);
        Assert.AreEqual(12000, session.SelectionStartFrame);
        Assert.AreEqual(24000, session.SelectionEndFrame);
        CollectionAssert.AreEqual(new[] { 12000, 24000 }, session.SplitFrames.ToArray());
        // Output should remain energetic (not silence or blown out)
        float peak = session.CurrentBuffer.ComputePeakAmplitude(12000, 24000);
        Assert.IsTrue(peak is > 0.3f and <= 1.0f, $"Unexpected WSOLA speed-up peak: {peak}");

        // Slow down that same selection by 0.5x (classic resample mode) -> restores 1.0s (24000 frames), total 48000 frames
        Assert.IsTrue(session.ChangeSpeed(0.5, preservePitch: false));
        Assert.AreEqual(48000, session.CurrentBuffer.FrameCount);
        Assert.AreEqual(12000, session.SelectionStartFrame);
        Assert.AreEqual(36000, session.SelectionEndFrame);
        CollectionAssert.AreEqual(new[] { 12000, 36000 }, session.SplitFrames.ToArray());

        // Custom multiplier on entire track (no selection): 1.25x on 2.0s -> 1.6s (38400 frames)
        session.ClearSelection();
        Assert.IsTrue(session.ChangeSpeed(1.25, preservePitch: true));
        Assert.AreEqual(38400, session.CurrentBuffer.FrameCount);
        Assert.IsTrue(session.UndoDescription.Contains("1.25x"));

        // Undo restores 48000 frames
        Assert.IsTrue(session.Undo());
        Assert.AreEqual(48000, session.CurrentBuffer.FrameCount);
    }

    [TestMethod]
    public void ShiftPitchPreservesDurationAndShiftsFrequencyAndSupportsVarispeedUndo()
    {
        // 1.0s 440 Hz mono tone at 24 kHz
        var buf = CreateSineBuffer(1.0, sampleRate: 24000, channels: 1, amplitude: 0.5f, freqHz: 440.0);
        var session = new AudioEditorSession();
        session.Load(buf);

        // Shift selection [6000, 18000) (0.5s) up +12 semitones (1 octave -> ~880 Hz) while preserving duration
        session.SetSelectionFrames(6000, 18000);
        Assert.IsTrue(session.ShiftPitch(12.0, preserveDuration: true));
        Assert.AreEqual(24000, session.CurrentBuffer.FrameCount);
        Assert.AreEqual(6000, session.SelectionStartFrame);
        Assert.AreEqual(18000, session.SelectionEndFrame);
        Assert.IsTrue(session.UndoDescription.Contains("+12 st"));

        // Verify approximate zero-crossing frequency in shifted region doubled (~880 Hz vs original ~440 Hz)
        static double EstimateHz(float[] samples, int start, int end, int sampleRate)
        {
            int crossings = 0;
            for (int i = start + 1; i < end; i++)
            {
                if (samples[i - 1] <= 0f && samples[i] > 0f) crossings++;
            }
            return crossings / ((double)(end - start) / sampleRate);
        }

        double beforeHz = EstimateHz(session.CurrentBuffer.Samples, 500, 5500, 24000);
        double shiftedHz = EstimateHz(session.CurrentBuffer.Samples, 7000, 17000, 24000);
        Assert.AreEqual(440.0, beforeHz, 15.0);
        Assert.AreEqual(880.0, shiftedHz, 40.0);

        // Shift down -12 semitones with varispeed (preserveDuration: false) -> doubles region length from 12000 to 24000 frames
        Assert.IsTrue(session.ShiftPitch(-12.0, preserveDuration: false));
        Assert.AreEqual(36000, session.CurrentBuffer.FrameCount);
        Assert.AreEqual(6000, session.SelectionStartFrame);
        Assert.AreEqual(30000, session.SelectionEndFrame);

        // Undo restores 24000 frames
        Assert.IsTrue(session.Undo());
        Assert.AreEqual(24000, session.CurrentBuffer.FrameCount);
    }

    [TestMethod]
    public void AllEightSpeciesVoiceFiltersRenderCleanlyPreserveLengthAndSupportUndo()
    {
        Assert.AreEqual(8, SpeciesVoiceFilters.Presets.Count);

        // Multi-harmonic voice-like test signal (fundamental + overtones, stereo, 24 kHz, 0.5s)
        int sr = 24000;
        int frames = 12000;
        var samples = new float[frames * 2];
        for (int f = 0; f < frames; f++)
        {
            double t = (double)f / sr;
            float v = (float)(0.30 * Math.Sin(2 * Math.PI * 180 * t)
                            + 0.18 * Math.Sin(2 * Math.PI * 540 * t)
                            + 0.10 * Math.Sin(2 * Math.PI * 1450 * t));
            samples[f * 2] = v;
            samples[f * 2 + 1] = v;
        }
        var buf = new AudioEditorBuffer(samples, sr, 2);

        var renderedByPreset = new System.Collections.Generic.Dictionary<SpeciesVoicePresetId, AudioEditorBuffer>();
        foreach (var preset in SpeciesVoiceFilters.Presets)
        {
            var filtered = SpeciesVoiceFilters.Apply(buf, 0, buf.FrameCount, preset.CreateDefaultSettings());
            Assert.AreEqual(buf.FrameCount, filtered.FrameCount, $"Frame count changed for {preset.DisplayName}");
            Assert.AreEqual(buf.SampleRate, filtered.SampleRate);
            Assert.AreEqual(buf.Channels, filtered.Channels);
            Assert.IsTrue(filtered.Samples.All(s => float.IsFinite(s) && MathF.Abs(s) <= 1.0f),
                $"Invalid/clipping sample in {preset.DisplayName}");

            float peak = filtered.ComputePeakAmplitude();
            Assert.IsTrue(peak > 0.1f, $"Unexpectedly quiet output for {preset.DisplayName}: {peak}");

            // Confirm filter actually transformed the signal
            double diff = 0;
            for (int i = 0; i < buf.Samples.Length; i++)
                diff += Math.Abs(buf.Samples[i] - filtered.Samples[i]);
            Assert.IsTrue(diff / buf.Samples.Length > 0.01, $"Filter {preset.DisplayName} barely altered signal");

            renderedByPreset[preset.Id] = filtered;
        }

        // Confirm Male/Female variants produce acoustically distinct results
        static double MeanAbsDiff(AudioEditorBuffer a, AudioEditorBuffer b)
        {
            double sum = 0;
            for (int i = 0; i < a.Samples.Length; i++) sum += Math.Abs(a.Samples[i] - b.Samples[i]);
            return sum / a.Samples.Length;
        }
        Assert.IsTrue(MeanAbsDiff(renderedByPreset[SpeciesVoicePresetId.QuarianMale], renderedByPreset[SpeciesVoicePresetId.QuarianFemale]) > 0.01);
        Assert.IsTrue(MeanAbsDiff(renderedByPreset[SpeciesVoicePresetId.TurianMale], renderedByPreset[SpeciesVoicePresetId.TurianFemale]) > 0.01);
        Assert.IsTrue(MeanAbsDiff(renderedByPreset[SpeciesVoicePresetId.DrellMale], renderedByPreset[SpeciesVoicePresetId.DrellFemale]) > 0.01);

        // Selection-only application via session preserves outside region and supports Undo
        var session = new AudioEditorSession();
        session.Load(buf);
        session.SetSelectionFrames(3000, 9000);
        Assert.IsTrue(session.ApplySpeciesFilter(SpeciesVoiceFilters.GetPreset(SpeciesVoicePresetId.QuarianFemale).CreateDefaultSettings(), selectionOnly: true));
        Assert.AreEqual(buf.Samples[500], session.CurrentBuffer.Samples[500], 1e-6f);
        Assert.AreEqual(buf.Samples[22000], session.CurrentBuffer.Samples[22000], 1e-6f);
        Assert.IsTrue(session.UndoDescription.Contains("Quarian (Female)"));
        Assert.IsTrue(session.Undo());
        Assert.AreEqual(buf.Samples[12000], session.CurrentBuffer.Samples[12000], 1e-6f);
    }

    [TestMethod]
    public void SoundpanelAndAudioEditorControlLoadInWpfWithoutErrors()
    {
        WpfTestDispatcher.Run(() =>
        {
            using var panel = new Soundpanel();
            Assert.IsTrue(panel.ShowAudioEditorTab);
            Assert.IsNotNull(panel.AudioEditorView);
            Assert.AreEqual(Visibility.Visible, panel.BottomPlayerBarGrid.Visibility);

            panel.OpenAudioEditorTab();
            Assert.AreEqual(panel.SoundPanel_AudioEditorTab, panel.SoundPanel_TabsControl.SelectedItem);
            Assert.AreEqual(Visibility.Collapsed, panel.BottomPlayerBarGrid.Visibility);

            // Load a test buffer into the Audio Editor control directly
            var buf = CreateSineBuffer(0.5, sampleRate: 24000, channels: 1, amplitude: 0.4f);
            var target = new AudioEditorTargetInfo(
                AudioEditorTargetKind.EmbeddedWwiseStream,
                "TestStream",
                "TestStream",
                null,
                MEGame.LE3,
                true,
                "Apply to Export",
                string.Empty,
                "Stored in package (embedded)",
                true);
            panel.AudioEditorView.LoadAudio(buf, target);
            Assert.IsTrue(panel.AudioEditorView.HasAudio);
            Assert.IsTrue(panel.AudioEditorView.CanApply);

            // FX toggle stays two-way synchronized between Soundpanel, AudioEditorView, and inner SpeciesFilterView
            var speciesView = panel.AudioEditorView.SpeciesFilterView;
            Assert.IsNotNull(speciesView);
            Assert.AreEqual(8, speciesView.Presets.Count);
            Assert.IsFalse(panel.ApplyBankEffects);
            Assert.IsFalse(panel.AudioEditorView.ApplyBankEffects);
            Assert.IsFalse(speciesView.ApplyBankEffects);
            panel.ApplyBankEffects = true;
            Assert.IsTrue(panel.AudioEditorView.ApplyBankEffects);
            Assert.IsTrue(speciesView.ApplyBankEffects);
            speciesView.ApplyBankEffects = false;
            Assert.IsFalse(panel.ApplyBankEffects);
            Assert.IsFalse(panel.AudioEditorView.ApplyBankEffects);

            panel.AudioEditorView.OpenSpeciesFiltersSubTab();
            Assert.AreEqual(panel.AudioEditorView.SpeciesFiltersSubTab, panel.AudioEditorView.EditorModeTabControl.SelectedItem);
            Assert.IsTrue(speciesView.HasAudio);
            panel.AudioEditorView.OpenWaveformSubTab();
            Assert.AreEqual(panel.AudioEditorView.WaveformEditorSubTab, panel.AudioEditorView.EditorModeTabControl.SelectedItem);

            // Switching to playback-only hides the Audio Editor tab and returns to Player tab
            panel.PlayBackOnlyMode = true;
            Assert.IsFalse(panel.ShowAudioEditorTab);
            Assert.AreEqual(panel.SoundPanel_PlayerTab, panel.SoundPanel_TabsControl.SelectedItem);
            Assert.AreEqual(Visibility.Visible, panel.BottomPlayerBarGrid.Visibility);
        });
    }
}
