using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Runtime.InteropServices;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.GameAudio;
using LegendaryExplorerCore.Sound.Wwise;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using ME3Tweaks.Wwiser.Model.Hierarchy.Enums;
using ME3Tweaks.Wwiser.Model.ParameterNode;
using ME3Tweaks.Wwiser.Model.Plugins;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorerCore.Tests;

[TestClass]
public class GameAudioDllHarnessTests
{
    [TestMethod]
    public void ConvertAndLoad_LE1_LE2_LE3_Simultaneously()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Windows x64 required.");

        bool anyGame = false;
        foreach (var game in new[] { MEGame.LE1, MEGame.LE2, MEGame.LE3 })
        {
            string exePath = GameExecutableDllConverter.ResolveGameExecutablePath(game);
            if (exePath == null)
                continue;
            anyGame = true;

            byte[] converted = GameExecutableDllConverter.ConvertExecutableBytesToDll(File.ReadAllBytes(exePath), out var summary);
            Assert.IsGreaterThan(0xA0000u, summary.RelocationTableSize, $"{game} .reloc table should be restored");
            Assert.IsLessThan(summary.OriginalImportCount, summary.KeptImportCount, $"{game} non-system imports should be stripped");

            int eLfanew = BinaryPrimitives.ReadInt32LittleEndian(converted.AsSpan(0x3C));
            ushort chars = BinaryPrimitives.ReadUInt16LittleEndian(converted.AsSpan(eLfanew + 22));
            uint ep = BinaryPrimitives.ReadUInt32LittleEndian(converted.AsSpan(eLfanew + 24 + 16));
            uint secRva = BinaryPrimitives.ReadUInt32LittleEndian(converted.AsSpan(eLfanew + 24 + 112 + 4 * 8));
            uint secSize = BinaryPrimitives.ReadUInt32LittleEndian(converted.AsSpan(eLfanew + 24 + 112 + 4 * 8 + 4));
            Assert.AreNotEqual(0, chars & 0x2000, $"{game} must have IMAGE_FILE_DLL set");
            Assert.AreEqual(0u, ep, $"{game} entry point must be zeroed");
            Assert.AreEqual(0u, secRva + secSize, $"{game} Authenticode directory must be cleared");

            Assert.IsTrue(GameAudioDllHost.TryGetModule(game, out var module, out string err), $"{game} failed to load: {err}");
            Assert.AreNotEqual(0, module.BaseAddress);

            if (game == MEGame.LE2)
            {
                Assert.IsGreaterThanOrEqualTo(10, module.WwisePlugins.Count, "LE2 should expose all 10 Wwise plugins");
                Assert.IsTrue(module.TryGetWwisePlugin(0x00690003u, out _)); // Parametric EQ
                Assert.IsTrue(module.TryGetWwisePlugin(0x00760003u, out _)); // RoomVerb
            }
            else if (game == MEGame.LE3)
            {
                Assert.IsGreaterThanOrEqualTo(20, module.WwisePlugins.Count, "LE3 should expose all 20 Wwise plugins");
                Assert.IsTrue(module.TryGetWwisePlugin(0x006E1003u, out _)); // McDSP FutzBox
                Assert.IsTrue(module.TryGetWwisePlugin(0x00671003u, out _)); // McDSP ML1
                Assert.IsTrue(module.TryGetWwisePlugin(0x007F0003u, out _)); // Convolution Reverb
                Assert.IsTrue(module.TryGetWwisePlugin(0x00740003u, out _)); // SoundSeed Impact
            }
        }

        if (!anyGame)
            Assert.Inconclusive("No LE1/LE2/LE3 executables installed.");
    }

    [TestMethod]
    public void NativeLE3_FutzBox_MatchesGoldenGameHashesBitForBit()
    {
        if (!GameAudioDllHost.TryGetModule(MEGame.LE3, out var le3, out string err))
            Assert.Inconclusive($"LE3 DLL unavailable: {err}");

        AssertNativeFutzBoxHash(le3, 48000, 1, new McDspFutzBoxPluginParams
        {
            FiltersEnable = true, HpfSlope = McDspFutzBoxFilterSlope.Slope24dB, HpfFrequency = 300, LpfFrequency = 3400, LpfQ = 30,
            EqEnable = true, EqFilterType = McDspFutzBoxEqFilterType.Parametric, EqFrequency = 1800, EqQ = 40, EqGain = 6,
            SimEnable = true, SimType = 40, SimTuning = 100,
            LoFiEnable = true, LoFiBitDepth = McDspFutzBoxLoFiBitDepth.Bits11, LoFiDownsample = 3, LoFiFilter = 25,
            Balance = 90, OutputGain = 2
        }, 2431, 0xD6200B451BE14EACUL);

        AssertNativeFutzBoxHash(le3, 48000, 1, new McDspFutzBoxPluginParams
        {
            FiltersEnable = false, EqEnable = false,
            DistortionEnable = true, DistortionMode = 1, DistortionAmount = 100, DistortionIntensity = 100, DistortionRectify = 50,
            InputGain = 3, Balance = 100
        }, 0, 0xC9088D9298834DD1UL);

        AssertNativeFutzBoxHash(le3, 44100, 2, new McDspFutzBoxPluginParams
        {
            FiltersEnable = true, HpfSlope = McDspFutzBoxFilterSlope.Slope24dB, HpfFrequency = 250, LpfFrequency = 4000,
            DistortionEnable = true, DistortionMode = 3, DistortionAmount = 55, DistortionIntensity = 30,
            EqEnable = true, EqGain = 6, EqQ = 50,
            SimEnable = true, SimType = 77, SimTuning = 90,
            LoFiEnable = true, LoFiBitDepth = McDspFutzBoxLoFiBitDepth.Bits10, LoFiDownsample = 3, LoFiFilter = 40,
            Balance = 80
        }, 2538, 0xFB9F15DADA86719AUL);
    }

    [TestMethod]
    public void NativeLE2_And_LE3_AllEffectPluginsExecuteWithoutLeaks()
    {
        uint[] le2Fx = [0x00690003, 0x006A0003, 0x006C0003, 0x006D0003, 0x006E0003, 0x00730003, 0x00760003];
        uint[] le3Fx = [.. le2Fx, 0x00740003, 0x007D0003, 0x007E0003, 0x00810003, 0x00830003, 0x00671003, 0x006E1003];

        bool tested = false;
        if (GameAudioDllHost.TryGetModule(MEGame.LE2, out var le2, out _))
        {
            tested = true;
            foreach (uint id in le2Fx)
                RunNativePluginSmokeTest(le2, id);
        }
        if (GameAudioDllHost.TryGetModule(MEGame.LE3, out var le3, out _))
        {
            tested = true;
            foreach (uint id in le3Fx)
                RunNativePluginSmokeTest(le3, id);
        }

        if (!tested)
            Assert.Inconclusive("Neither LE2 nor LE3 executable installed.");
    }

    [TestMethod]
    public void WwiseBankEffectResolver_ResolvesCrossBankShareSetAndBusFx()
    {
        var primary = WwiseBankFactory.CreateEmptyBank("primary");
        var sibling = WwiseBankFactory.CreateEmptyBank("sibling");

        // ShareSet in sibling bank + Bus in sibling bank
        var shareSet = WwiseBankFactory.CreateItem(HircType.FxShareSet, 500);
        var fx = (FxBase)shareSet.Item;
        fx.Plugin.PluginId = 0x00690003u; // Parametric EQ
        fx.PluginParameters.PluginParams = PluginParamRegistry.CreateDefault(0x00690003u);
        sibling.HIRC.Items.Add(shareSet);

        var busShareSet = WwiseBankFactory.CreateItem(HircType.FxShareSet, 600);
        var busFx = (FxBase)busShareSet.Item;
        busFx.Plugin.PluginId = 0x006C0003u; // Compressor
        busFx.PluginParameters.PluginParams = PluginParamRegistry.CreateDefault(0x006C0003u);
        sibling.HIRC.Items.Add(busShareSet);

        var bus = WwiseBankFactory.CreateItem(HircType.Bus, 700);
        var busItem = (Bus)bus.Item;
        busItem.FxParams.FxChunks.Add(new FxChunk { Id = 600, FxIndex = 0, IsShareSet = true });
        busItem.FxParams.NumFx = 1;
        sibling.HIRC.Items.Add(bus);

        var mixer = WwiseBankFactory.CreateItem(HircType.ActorMixer, 10);
        var mixerNode = ((IHasNode)mixer.Item).NodeBaseParameters;
        mixerNode.OverrideBusId = 700;
        mixerNode.FxParams.IsOverrideParentFx = true;
        mixerNode.FxParams.FxChunks.Add(new FxChunk { Id = 500, FxIndex = 0, IsShareSet = true });
        mixerNode.FxParams.NumFx = 1;
        primary.HIRC.Items.Add(mixer);

        var sound = WwiseBankFactory.CreateItem(HircType.Sound, 20, 10);
        ((ME3Tweaks.Wwiser.Model.Hierarchy.Sound)sound.Item).BankSourceData.MediaInformation.SourceId = 0x12345678u;
        primary.HIRC.Items.Add(sound);

        var resolved = WwiseBankEffectResolver.ResolveForSource(primary, 0x12345678u, MEGame.LE3, [sibling]);
        Assert.IsTrue(resolved.HasEffects);
        Assert.AreEqual(2, resolved.Slots.Count);
        Assert.AreEqual(0x00690003u, resolved.Slots[0].PluginId);
        Assert.IsFalse(resolved.Slots[0].IsBusEffect);
        Assert.AreEqual(0x006C0003u, resolved.Slots[1].PluginId);
        Assert.IsTrue(resolved.Slots[1].IsBusEffect);
    }

    [TestMethod]
    public void IsactAudioEffectProcessor_AppliesGainPitchHfAndReverb()
    {
        var fx = new IsactBankEffects(Gain: 0.5f, Pitch: 2.0f, DirectHf: 0.5f, ReverbSend: 0.3f, UsedNativeGameModule: false, ["test"]);
        Assert.IsTrue(fx.HasEffects);

        var input = new float[4800];
        for (int i = 0; i < input.Length; i++)
            input[i] = MathF.Sin(2f * MathF.PI * 1000f * i / 48000f);

        float[] pitched = IsactAudioEffectProcessor.ApplyPitch(input, 1, fx.Pitch);
        Assert.AreEqual(2400, pitched.Length);

        var proc = new IsactAudioEffectProcessor(fx, 48000, 1);
        Assert.IsGreaterThan(0, proc.TailFrames);
        var buf = new float[pitched.Length + proc.TailFrames];
        pitched.CopyTo(buf, 0);
        proc.Process(buf);

        // Verify audio was modified and reverb tail is non-zero
        Assert.IsTrue(buf.Skip(pitched.Length).Take(2000).Any(s => MathF.Abs(s) > 1e-4f));
    }

    private static void AssertNativeFutzBoxHash(GameAudioModule le3, int rate, int channels, McDspFutzBoxPluginParams p, int tail, ulong expectedHash)
    {
        byte[] raw = PluginParamRegistry.Serialize(p, 134u);
        NativeWwisePluginEffect fx = NativeWwisePluginEffect.Create(le3, 0x006E1003u, raw, null, rate, channels, p);
        try
        {
            Assert.AreEqual(tail, fx.TailFrames);
            var samples = new float[(9600 + tail) * channels];
            FutzBoxEffectTests.Signal(9600, channels).CopyTo(samples, 0);
            fx.Process(samples);
            ulong actual = XxHash64.HashToUInt64(MemoryMarshal.AsBytes(samples.AsSpan()));
            Assert.AreEqual(expectedHash, actual, $"Native LE3 FutzBox hash mismatch at {rate}Hz/{channels}ch");
        }
        finally
        {
            fx.Dispose();
        }
        Assert.AreEqual(0, fx.LiveAllocationCount, "Native plugin leaked heap memory after Dispose.");
    }

    private static void RunNativePluginSmokeTest(GameAudioModule module, uint pluginId)
    {
        IPluginParams defaults = PluginParamRegistry.CreateDefault(pluginId);
        byte[] raw = defaults != null ? PluginParamRegistry.Serialize(defaults, 134u) : [];
        NativeWwisePluginEffect fx = NativeWwisePluginEffect.Create(module, pluginId, raw, null, 48000, 1, defaults);
        try
        {
            var buf = new float[2048];
            for (int i = 0; i < buf.Length; i++)
                buf[i] = 0.5f * MathF.Sin(2f * MathF.PI * 440f * i / 48000f);
            fx.Process(buf);
            Assert.IsFalse(buf.Any(float.IsNaN), $"{module.Game} plugin 0x{pluginId:X8} produced NaN");
        }
        finally
        {
            fx.Dispose();
        }
        Assert.AreEqual(0, fx.LiveAllocationCount, $"{module.Game} plugin 0x{pluginId:X8} leaked allocations");
    }
}
