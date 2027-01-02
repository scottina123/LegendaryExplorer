using System;
using System.IO;
using System.Linq;
using LegendaryExplorer.Audio;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NAudio.Wave;

namespace LegendaryExplorer.Tests.Audio;

[TestClass]
public class WaveAudioConcatenatorTests
{
    [TestMethod]
    public void UnifiedMode_ConcatenatesClipsSequentiallyExactPcm()
    {
        string tempDir = CreateTempDir();
        try
        {
            byte[] clip1 = CreateToneWav(24000, 1, 2000, 0.25f);
            byte[] clip2 = CreateToneWav(24000, 1, 1500, 0.50f);
            byte[] clip3 = CreateToneWav(24000, 1, 3000, 0.75f);

            string outputPath;
            using (var concatenator = new WaveAudioConcatenator(tempDir, "Garrus_M", AudioExtractionOutputMode.UnifiedFile))
            {
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(clip1)));
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(clip2)));
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(clip3)));
                concatenator.Complete();

                Assert.AreEqual(3, concatenator.ClipsAppended);
                Assert.AreEqual(1, concatenator.OutputFiles.Count);
                outputPath = concatenator.OutputFiles[0];
            }

            Assert.AreEqual(Path.Combine(tempDir, "Garrus_M.wav"), outputPath);
            Assert.IsTrue(File.Exists(outputPath));

            byte[] expectedPcm = ReadPcmBytes(clip1)
                .Concat(ReadPcmBytes(clip2))
                .Concat(ReadPcmBytes(clip3))
                .ToArray();
            byte[] actualPcm = ReadPcmBytes(File.ReadAllBytes(outputPath));

            CollectionAssert.AreEqual(expectedPcm, actualPcm);
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [TestMethod]
    public void SplitUnder10MB_SplitsAtClipBoundariesUnderLimit()
    {
        string tempDir = CreateTempDir();
        try
        {
            // Each clip: 2000 samples * 2 bytes = 4000 bytes of PCM data.
            // With limit 10,000 bytes, 2 clips (8000 + 46 header = 8046 bytes) fit in part 1,
            // and the 3rd clip (would be 12046 >= 10000) rolls over into part 2.
            byte[] clip1 = CreateToneWav(24000, 1, 2000, 0.2f);
            byte[] clip2 = CreateToneWav(24000, 1, 2000, 0.4f);
            byte[] clip3 = CreateToneWav(24000, 1, 2000, 0.6f);
            byte[] clip4 = CreateToneWav(24000, 1, 2000, 0.8f);

            const long limit = 10_000;
            string[] outputFiles;
            using (var concatenator = new WaveAudioConcatenator(tempDir, "Liara", AudioExtractionOutputMode.SplitUnder10MB, limit))
            {
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(clip1)));
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(clip2)));
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(clip3)));
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(clip4)));
                concatenator.Complete();

                Assert.AreEqual(4, concatenator.ClipsAppended);
                outputFiles = concatenator.OutputFiles.ToArray();
            }

            Assert.AreEqual(2, outputFiles.Length);
            Assert.AreEqual("Liara_part001.wav", Path.GetFileName(outputFiles[0]));
            Assert.AreEqual("Liara_part002.wav", Path.GetFileName(outputFiles[1]));

            foreach (string file in outputFiles)
            {
                Assert.IsLessThan(limit, new FileInfo(file).Length, $"Expected {file} to be strictly under {limit} bytes.");
            }

            // Verify clip boundaries were respected (2 clips in part 1, 2 clips in part 2)
            CollectionAssert.AreEqual(
                ReadPcmBytes(clip1).Concat(ReadPcmBytes(clip2)).ToArray(),
                ReadPcmBytes(File.ReadAllBytes(outputFiles[0])));
            CollectionAssert.AreEqual(
                ReadPcmBytes(clip3).Concat(ReadPcmBytes(clip4)).ToArray(),
                ReadPcmBytes(File.ReadAllBytes(outputFiles[1])));
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [TestMethod]
    public void SplitUnder10MB_DefaultLimitKeepsEveryPartStrictlyUnder10MB()
    {
        string tempDir = CreateTempDir();
        try
        {
            Assert.IsLessThanOrEqualTo(10_000_000L, WaveAudioConcatenator.DefaultMaxSplitFileSizeBytes);
            Assert.IsLessThan(10L * 1024 * 1024, WaveAudioConcatenator.DefaultMaxSplitFileSizeBytes);

            // 3 clips of 2,000,000 samples (4,000,000 bytes each -> 12 MB total)
            byte[] bigClip = CreateToneWav(48000, 1, 2_000_000, 0.3f);

            string[] outputFiles;
            using (var concatenator = new WaveAudioConcatenator(tempDir, "Shepard_M", AudioExtractionOutputMode.SplitUnder10MB))
            {
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(bigClip)));
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(bigClip)));
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(bigClip)));
                concatenator.Complete();

                Assert.AreEqual(3, concatenator.ClipsAppended);
                outputFiles = concatenator.OutputFiles.ToArray();
            }

            Assert.AreEqual(2, outputFiles.Length);
            foreach (string file in outputFiles)
            {
                long size = new FileInfo(file).Length;
                Assert.IsLessThan(10_000_000L, size, $"Split part {file} was {size} bytes, expected < 10 MB.");
            }
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [TestMethod]
    public void SplitUnder10MB_OversizedSingleClipSplitsOnFrameBoundaries()
    {
        string tempDir = CreateTempDir();
        try
        {
            // Single stereo clip of 3000 frames * 4 bytes = 12,000 bytes, limit 5,000 bytes -> 3 parts
            byte[] clip = CreateToneWav(24000, 2, 3000, 0.4f);
            const long limit = 5_000;

            string[] outputFiles;
            using (var concatenator = new WaveAudioConcatenator(tempDir, "LongMonologue", AudioExtractionOutputMode.SplitUnder10MB, limit))
            {
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(clip)));
                concatenator.Complete();
                outputFiles = concatenator.OutputFiles.ToArray();
            }

            Assert.AreEqual(3, outputFiles.Length);
            byte[] reassembled = outputFiles.SelectMany(f => ReadPcmBytes(File.ReadAllBytes(f))).ToArray();
            foreach (string file in outputFiles)
            {
                Assert.IsLessThan(limit, new FileInfo(file).Length);
                using var reader = new WaveFileReader(file);
                Assert.AreEqual(0, reader.Length % reader.BlockAlign);
            }

            CollectionAssert.AreEqual(ReadPcmBytes(clip), reassembled);
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [TestMethod]
    public void UnifiedMode_NormalizesDifferentSampleRatesChannelsAndExtensibleFormat()
    {
        string tempDir = CreateTempDir();
        try
        {
            // Clip 1: 24 kHz 16-bit mono (sets target format)
            byte[] mono24k = CreateToneWav(24000, 1, 2400, 0.4f);
            // Clip 2: 48 kHz 16-bit stereo (must downmix + resample to 24 kHz mono)
            byte[] stereo48k = CreateToneWav(48000, 2, 4800, 0.4f);
            // Clip 3: 24 kHz WaveFormatExtensible 16-bit mono
            byte[] extensible24k = CreateExtensibleWav(24000, 1, 2400, 0.4f);

            string outputPath;
            using (var concatenator = new WaveAudioConcatenator(tempDir, "MixedFormats", AudioExtractionOutputMode.UnifiedFile))
            {
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(mono24k)));
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(stereo48k)));
                Assert.IsTrue(concatenator.AppendWaveStream(new MemoryStream(extensible24k)));
                concatenator.Complete();
                outputPath = concatenator.OutputFiles.Single();
            }

            using var reader = new WaveFileReader(outputPath);
            Assert.AreEqual(24000, reader.WaveFormat.SampleRate);
            Assert.AreEqual(1, reader.WaveFormat.Channels);
            Assert.AreEqual(16, reader.WaveFormat.BitsPerSample);
            // Three 0.1s clips -> ~0.3s total
            Assert.IsGreaterThan(0.28, reader.TotalTime.TotalSeconds);
            Assert.IsLessThan(0.32, reader.TotalTime.TotalSeconds);
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [TestMethod]
    public void NoClipsAppended_CreatesNoOutputFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_concat_empty_{Guid.NewGuid():N}");
        try
        {
            using (var concatenator = new WaveAudioConcatenator(tempDir, "Empty", AudioExtractionOutputMode.UnifiedFile))
            {
                Assert.IsFalse(concatenator.AppendWaveStream(null));
                concatenator.Complete();
                Assert.AreEqual(0, concatenator.ClipsAppended);
                Assert.AreEqual(0, concatenator.OutputFiles.Count);
            }

            Assert.IsFalse(Directory.Exists(tempDir));
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [TestMethod]
    public void BuildCombinedBaseFileName_SanitizesAndAppliesGenderSuffix()
    {
        Assert.AreEqual("Shepard_M", WaveAudioConcatenator.BuildCombinedBaseFileName("Shepard", extractMale: true, extractFemale: false));
        Assert.AreEqual("Shepard_F", WaveAudioConcatenator.BuildCombinedBaseFileName("Shepard", extractMale: false, extractFemale: true));
        Assert.AreEqual("Garrus", WaveAudioConcatenator.BuildCombinedBaseFileName("Garrus", extractMale: true, extractFemale: true));
        Assert.AreEqual("Owner__Kaidan_", WaveAudioConcatenator.BuildCombinedBaseFileName("Owner:<Kaidan>", extractMale: true, extractFemale: true));
        Assert.AreEqual("extracted_audio_M", WaveAudioConcatenator.BuildCombinedBaseFileName("   ", extractMale: true, extractFemale: false));
    }

    private static byte[] CreateToneWav(int sampleRate, int channels, int frameCount, float amplitude)
    {
        using var ms = new MemoryStream();
        using (var writer = new WaveFileWriter(ms, new WaveFormat(sampleRate, 16, channels)))
        {
            for (int frame = 0; frame < frameCount; frame++)
            {
                float sample = amplitude * MathF.Sin(frame * 0.05f);
                for (int ch = 0; ch < channels; ch++)
                {
                    writer.WriteSample(sample);
                }
            }
        }

        return ms.ToArray();
    }

    private static byte[] CreateExtensibleWav(int sampleRate, int channels, int frameCount, float amplitude)
    {
        using var ms = new MemoryStream();
        using (var writer = new WaveFileWriter(ms, new WaveFormatExtensible(sampleRate, 16, channels)))
        {
            for (int frame = 0; frame < frameCount; frame++)
            {
                float sample = amplitude * MathF.Sin(frame * 0.05f);
                for (int ch = 0; ch < channels; ch++)
                {
                    writer.WriteSample(sample);
                }
            }
        }

        return ms.ToArray();
    }

    private static byte[] ReadPcmBytes(byte[] wavBytes)
    {
        using var reader = new WaveFileReader(new MemoryStream(wavBytes));
        using var ms = new MemoryStream();
        reader.CopyTo(ms);
        return ms.ToArray();
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"lex_concat_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, true);
        }
    }
}
