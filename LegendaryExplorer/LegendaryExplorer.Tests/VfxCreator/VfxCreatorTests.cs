using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Presets;
using LegendaryExplorer.Tools.VfxCreator.Preview;
using LegendaryExplorer.Tools.VfxCreator.Serialization;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorer.Tools.VfxCreator.UI;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Shaders;
using LegendaryExplorerCore.Textures;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.VfxCreator;

[TestClass]
public class VfxCreatorTests
{
    [ClassInitialize]
    public static void Init(TestContext _)
    {
        LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);
    }

    [TestMethod]
    public void AllBuiltInPresets_ExistValidateAndSimulateCleanly()
    {
        string[] requiredNames =
        [
            // Vegetation
            "Falling leaves", "Windblown leaves", "Flower petals", "Pollen", "Floating seeds", "3D flower petals",
            // Water
            "Rain", "Heavy rain", "Waterfalls", "Water fountains", "Water splashes", "Falling droplets",
            "Ocean spray", "Mist", "Bubbles", "Water ripples",
            // Sand and Dust
            "Blowing sand", "Sandstorms", "Dust clouds", "Ground dust", "Falling dirt", "Floating dust particles",
            // Fire
            "Small flames", "Campfires", "Large fires", "Wall fires", "Fire jets", "Floating embers",
            "Burning debris", "Torch flames",
            // Magma and Lava
            "Bubbling lava", "Magma splashes", "Volcanic ash", "Lava fountains", "Rising embers", "Heat distortion",
            // Explosions
            "Small explosions", "Large explosions", "Fireballs", "Electrical explosions", "Dust explosions",
            "Shockwaves", "Flying debris", "Lingering explosion smoke",
            // Smoke and Atmosphere
            "Light smoke", "Thick smoke", "Black smoke", "Steam", "Ground fog", "Rising fog",
            "Atmospheric haze", "Clouds",
            // Snow and Ice
            "Light snowfall", "Heavy snowfall", "Blizzards", "Blowing snow", "Ice particles", "Frost effects",
            // Electricity
            "Electrical arcs", "Lightning", "Electrical sparks", "Electrical discharges", "Power surges",
            // Science Fiction
            "Biotic fields", "Energy barriers", "Shield impacts", "Holographic particles", "Energy orbs",
            "Energy beams", "Plasma", "Engine exhaust", "Thruster effects", "Teleportation effects", "Energy shockwaves",
            // Miscellaneous
            "Floating magical particles", "Glowing motes", "Insects", "Confetti", "Falling debris", "Tumbling rocks", "Ash",
            "Ground impact effects"
        ];

        Assert.AreEqual(requiredNames.Length, VfxPresetCatalog.BuiltInPresets.Count, "Unexpected built-in preset count.");

        foreach (string name in requiredNames)
        {
            VfxPresetDescriptor preset = VfxPresetCatalog.FindByName(name);
            Assert.IsNotNull(preset, $"Missing required preset: {name}");

            VfxProjectDocument doc = preset.CreateDocument(MEGame.LE3);
            Assert.IsTrue(doc.Emitters.Count > 0, $"Preset '{name}' has no emitters.");
            Assert.IsTrue(doc.Textures.Count > 0, $"Preset '{name}' has no procedural textures.");

            VfxValidationResult validation = VfxAssetValidator.Validate(doc);
            Assert.IsTrue(validation.IsValid, $"Preset '{name}' failed validation: {string.Join("; ", validation.Errors)}");

            VfxPreviewBuildResult preview = VfxDocumentToPreviewBridge.BuildPreviewDefinition(doc);
            var sim = new VfxSimulation();
            sim.Load(preview.Definition);
            int maxParticles = 0;
            float maxSize = 0f;
            float maxAlpha = 0f;
            for (int step = 0; step < 30; step++)
            {
                sim.Tick(0.05f);
                maxParticles = Math.Max(maxParticles, sim.ParticleCount);
                foreach (var em in sim.Emitters)
                {
                    foreach (var pt in em.Particles)
                    {
                        maxSize = Math.Max(maxSize, Math.Max(pt.Size.X, pt.Size.Y));
                        maxAlpha = Math.Max(maxAlpha, pt.Color.W);
                    }
                }
            }
            Assert.IsTrue(sim.Time > 0.3f, $"Preset '{name}' simulation did not advance.");
            bool isBeam = doc.Emitters.Any(e => e.RenderMode == VfxCreatorRenderMode.Beam);
            if (!isBeam)
            {
                Assert.IsTrue(maxParticles > 0, $"Preset '{name}' spawned zero particles.");
                Assert.IsTrue(maxSize >= 2.5f, $"Preset '{name}' had near-zero particle size ({maxSize}).");
                Assert.IsTrue(maxAlpha >= 0.08f, $"Preset '{name}' had zero/invisible alpha ({maxAlpha}).");
            }
        }
    }

    [TestMethod]
    [DataRow("Electrical arcs")]
    [DataRow("Energy beams")]
    [DataRow("Lightning")]
    public void BeamPresets_ReachTheirTarget(string name)
    {
        VfxProjectDocument doc = VfxPresetCatalog.FindByName(name).CreateDocument(MEGame.LE3);
        foreach (VfxEmitterDocument beam in doc.Emitters.Where(e => e.RenderMode == VfxCreatorRenderMode.Beam))
        {
            // A beam shows its texture once, with the left side at its start and the right side at its target
            var (bgra, width, height) = ProceduralTextureEngine.RenderToBgra(doc.FindTexture(beam.Material.DiffuseTextureId));
            for (int x = 0; x < width; x++)
            {
                int brightest = Enumerable.Range(0, height).Max(y => bgra[(((y * width) + x) * 4) + 3]);
                Assert.IsTrue(brightest > 150, $"{beam.Name} has a gap {x * 100 / width}% of the way ({brightest})");
            }
        }
    }

    [TestMethod]
    public void ProceduralTextureEngine_AllGeneratorsAndFlipbookAtlasSynthesize()
    {
        foreach (ProceduralGeneratorType gen in Enum.GetValues<ProceduralGeneratorType>())
        {
            var doc = ProceduralTextureDocument.CreateDefault($"T_Test_{gen}", gen, resolution: 32);
            doc.Flipbook.IsEnabled = false;
            var (bgra, w, h) = ProceduralTextureEngine.RenderToBgra(doc);
            Assert.AreEqual(32, w, $"Width mismatch for {gen}");
            Assert.AreEqual(32, h, $"Height mismatch for {gen}");
            Assert.AreEqual(32 * 32 * 4, bgra.Length, $"Buffer size mismatch for {gen}");
            Assert.IsTrue(bgra.Any(b => b != 0), $"Generator {gen} produced an all-zero buffer.");
        }

        // Verify multi-layer blending + flipbook atlas generation
        var fbDoc = ProceduralTextureDocument.CreateDefault("T_Flipbook", ProceduralGeneratorType.Smoke, resolution: 64);
        fbDoc.Layers.Add(new ProceduralTextureLayer
        {
            GeneratorType = ProceduralGeneratorType.SoftCircularMask,
            BlendMode = TextureLayerBlendMode.Multiply,
            Opacity = 0.85f
        });
        fbDoc.Flipbook.IsEnabled = true;
        fbDoc.Flipbook.Rows = 2;
        fbDoc.Flipbook.Columns = 4;
        fbDoc.Flipbook.FrameCount = 8;
        fbDoc.Flipbook.FrameResolution = 32;
        fbDoc.Flipbook.SeamlessLoop = true;

        var (atlas, aw, ah) = ProceduralTextureEngine.RenderToBgra(fbDoc);
        Assert.AreEqual(128, aw);
        Assert.AreEqual(64, ah);
        Assert.AreEqual(128 * 64 * 4, atlas.Length);
    }

    [TestMethod]
    public void CurveEditorAndMacroControls_EvaluateAndScaleCorrectly()
    {
        foreach (VfxCurvePresetKind kind in Enum.GetValues<VfxCurvePresetKind>())
        {
            var prop = new VfxFloatProperty();
            prop.ApplyCurvePreset(kind, 0f, 1f);
            Assert.AreEqual(VfxDistributionMode.Curve, prop.Mode);
            Assert.IsTrue(prop.Curve.Count >= 2);
            float mid = prop.Evaluate(0.5f);
            Assert.IsTrue(float.IsFinite(mid));
        }

        VfxProjectDocument doc = VfxPresetCatalog.FindByName("Campfires")!.CreateDocument(MEGame.LE3);
        float origRate = doc.Emitters[0].SpawnRate.Constant;
        float origSize = doc.Emitters[0].InitialSize.MinX;

        var before = new VfxMacroControls();
        var after = new VfxMacroControls { Density = 2f, Size = 1.5f, WindX = 50f };
        doc.ApplyMacroDelta(before, after);

        Assert.AreEqual(origRate * 2f, doc.Emitters[0].SpawnRate.Constant, 0.01f);
        Assert.AreEqual(origSize * 1.5f, doc.Emitters[0].InitialSize.MinX, 0.01f);
        Assert.AreEqual(50f, doc.Emitters[0].WindX, 0.01f);
    }

    [TestMethod]
    public async Task NativePackageGeneration_GeneratesValidParticleSystemAndPreservesUnsupportedModules()
    {
        using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("VfxCreatorTest.pcc", MEGame.LE3);
        VfxProjectDocument doc = VfxPresetCatalog.FindByName("Large explosions")!.CreateDocument(MEGame.LE3);
        // Keep test textures small for fast DXT5 encoding
        foreach (var tex in doc.Textures) tex.Resolution = 32;

        VfxPackageGenerationResult result = await VfxPackageGenerator.CommitToPackageAsync(pcc, doc, compileShaders: false);
        Assert.IsNotNull(result.ParticleSystemExport);
        Assert.AreEqual("ParticleSystem", result.ParticleSystemExport.ClassName);
        Assert.IsTrue(result.GeneratedTextures.Count > 0, "Expected generated Texture2D exports.");
        Assert.AreEqual(doc.Emitters.Count, result.GeneratedMaterials.Count, "Expected one material per emitter.");

        // Verify LEX's existing ParticleSystemSourceAdapter reads our generated asset cleanly and simulates visible particles!
        var adapter = new ParticleSystemSourceAdapter();
        Assert.IsTrue(adapter.CanAdapt(result.ParticleSystemExport));
        VfxPreviewDefinition adapted = adapter.CreateDefinition(result.ParticleSystemExport);
        Assert.AreEqual(doc.Emitters.Count, adapted.Emitters.Count);
        var adaptedSim = new VfxSimulation();
        adaptedSim.Load(adapted);
        float adaptedMaxAlpha = 0f;
        float adaptedMaxSize = 0f;
        for (int s = 0; s < 20; s++)
        {
            adaptedSim.Tick(0.05f);
            foreach (var em in adaptedSim.Emitters)
            {
                foreach (var pt in em.Particles)
                {
                    adaptedMaxAlpha = Math.Max(adaptedMaxAlpha, pt.Color.W);
                    adaptedMaxSize = Math.Max(adaptedMaxSize, Math.Max(pt.Size.X, pt.Size.Y));
                }
            }
        }
        Assert.IsTrue(adaptedMaxAlpha >= 0.1f, $"Adapted PCC simulation had invisible alpha ({adaptedMaxAlpha}).");
        Assert.IsTrue(adaptedMaxSize >= 5f, $"Adapted PCC simulation had tiny/zero size ({adaptedMaxSize}).");

        // Attach an unsupported module (ParticleModuleKillBox) to emitter 0's LODLevel to test non-destructive preservation
        var emitterRefs = result.ParticleSystemExport.GetProperty<ArrayProperty<ObjectProperty>>("Emitters");
        var firstEmitter = (ExportEntry)emitterRefs[0].ResolveToEntry(pcc);
        var firstLod = (ExportEntry)firstEmitter.GetProperty<ArrayProperty<ObjectProperty>>("LODLevels")[0].ResolveToEntry(pcc);
        ExportEntry extraModule = pcc.CreateExport("ParticleModuleKillBox", "ParticleModuleKillBox", firstLod, indexed: true);
        var modArray = firstLod.GetProperty<ArrayProperty<ObjectProperty>>("Modules");
        modArray.Add(new ObjectProperty(extraModule.UIndex));
        firstLod.WriteProperty(modArray);

        // Round-trip read with VfxPackageReader
        VfxProjectDocument readBack = VfxPackageReader.ReadFromExport(result.ParticleSystemExport);
        Assert.AreEqual(doc.Emitters.Count, readBack.Emitters.Count);
        Assert.IsTrue(readBack.Emitters[0].PreservedModuleUIndexes.Contains(extraModule.UIndex),
            "VfxPackageReader must record unsupported modules instead of discarding them.");

        // Re-commit edited document and verify preserved module is STILL referenced
        VfxPackageGenerationResult recommit = await VfxPackageGenerator.CommitToPackageAsync(pcc, readBack, compileShaders: false);
        var newEmitterRefs = recommit.ParticleSystemExport.GetProperty<ArrayProperty<ObjectProperty>>("Emitters");
        var newFirstEmitter = (ExportEntry)newEmitterRefs[0].ResolveToEntry(pcc);
        var newFirstLod = (ExportEntry)newFirstEmitter.GetProperty<ArrayProperty<ObjectProperty>>("LODLevels")[0].ResolveToEntry(pcc);
        var newModArray = newFirstLod.GetProperty<ArrayProperty<ObjectProperty>>("Modules");
        Assert.IsTrue(newModArray.Any(m => m.Value == extraModule.UIndex),
            "Re-committing an edited ParticleSystem must preserve unsupported modules.");
    }

    [TestMethod]
    public async Task NativePackageGeneration_SupportsME1NonRwDistributionsAndJsonUndoRoundTrip()
    {
        using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("VfxCreatorME1.upk", MEGame.ME1);
        VfxProjectDocument doc = VfxPresetCatalog.FindByName("Rain")!.CreateDocument(MEGame.ME1);
        foreach (var tex in doc.Textures) tex.Resolution = 32;

        // JSON round-trip
        string json = doc.ToJson();
        VfxProjectDocument fromJson = VfxProjectDocument.FromJson(json);
        Assert.AreEqual(doc.Name, fromJson.Name);
        Assert.AreEqual(doc.Emitters.Count, fromJson.Emitters.Count);

        // Undo/Redo round-trip
        var history = new UndoHistory();
        VfxProjectDocument current = fromJson;
        VfxProjectDocument before = current.Clone();
        current.Name = "FX_RenamedRain";
        history.Push(new VfxDocumentUndoAction("Rename", null, before, current, snap => current = snap));
        Assert.AreEqual("FX_RenamedRain", current.Name);
        history.Undo();
        Assert.AreEqual("FX_Rain", current.Name);
        history.Redo();
        Assert.AreEqual("FX_RenamedRain", current.Name);

        // Commit to ME1 package (uses RawDistributionVector rather than BioRawDistributionRwVector3)
        VfxPackageGenerationResult result = await VfxPackageGenerator.CommitToPackageAsync(pcc, current, compileShaders: false);
        Assert.IsNotNull(result.ParticleSystemExport);
        Assert.AreEqual("FX_RenamedRain", result.ParticleSystemExport.ObjectName.Instanced);
    }

    [TestMethod]
    public async Task GeneratedTexture2D_HasValidMipTailBaseIdxOriginalSizeGuidAndAlpha()
    {
        using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("VfxPetalTexTest.pcc", MEGame.LE3);
        VfxProjectDocument doc = VfxPresetCatalog.FindByName("Flower petals")!.CreateDocument(MEGame.LE3);

        VfxPackageGenerationResult result = await VfxPackageGenerator.CommitToPackageAsync(pcc, doc, compileShaders: false);
        Assert.IsTrue(result.GeneratedTextures.Count >= 1);

        ExportEntry texExp = result.GeneratedTextures[0];
        PropertyCollection props = texExp.GetProperties();
        var bin = ObjectBinary.From<UTexture2D>(texExp);

        int sizeX = props.GetProp<IntProperty>("SizeX")!.Value;
        int sizeY = props.GetProp<IntProperty>("SizeY")!.Value;
        Assert.AreEqual(128, sizeX);
        Assert.AreEqual(128, sizeY);
        Assert.AreEqual(sizeX, props.GetProp<IntProperty>("OriginalSizeX")?.Value, "OriginalSizeX must match SizeX for UE3.");
        Assert.AreEqual(sizeY, props.GetProp<IntProperty>("OriginalSizeY")?.Value, "OriginalSizeY must match SizeY for UE3.");
        Assert.AreEqual(8, bin.Mips.Count, "128x128 mipped texture should have 8 mip levels.");
        Assert.AreEqual(bin.Mips.Count - 1, props.GetProp<IntProperty>("MipTailBaseIdx")?.Value,
            "MipTailBaseIdx must equal Mips.Count - 1 so UE3 loads all mips instead of only the 1x1 tail mip.");
        Assert.IsTrue(props.GetProp<BoolProperty>("NeverStream")?.Value == true);
        Assert.IsNull(props.GetProp<EnumProperty>("LODGroup"), "LE3 shows only the 1x1 mip of a NeverStream texture outside TEXTUREGROUP_World (the default).");
        Assert.AreNotEqual(Guid.Empty, bin.TextureGuid, "TextureGuid must be non-empty.");
        Assert.IsTrue(texExp.ObjectFlags.HasFlag(UnrealFlags.EObjectFlags.Public));
        Assert.IsTrue(texExp.ObjectFlags.HasFlag(UnrealFlags.EObjectFlags.Standalone));

        // Verify top mip DXT5 pixels preserve transparent background and opaque petal center
        var t2d = new Texture2D(texExp);
        Texture2DMipInfo topMip = t2d.GetTopMip();
        byte[] dxt = Texture2D.GetTextureData(topMip, MEGame.LE3);
        byte[] argb = TexConverter.ConvertTexture(dxt, (uint)topMip.width, (uint)topMip.height, PixelFormat.DXT5, PixelFormat.ARGB);
        byte cornerAlpha = argb[3];
        byte centerAlpha = argb[((topMip.height / 2) * topMip.width + (topMip.width / 2)) * 4 + 3];
        Assert.IsTrue(cornerAlpha < 10, $"Expected transparent corner alpha, got {cornerAlpha}.");
        Assert.IsTrue(centerAlpha > 150, $"Expected opaque petal center alpha, got {centerAlpha}.");

        // Re-updating the same texture preserves its TextureGuid
        Guid originalGuid = bin.TextureGuid;
        ExportEntry updated = ProceduralTextureEngine.CreateOrUpdateTexture2DExport(pcc, doc.Textures[0], texExp.Parent);
        Assert.AreEqual(texExp.UIndex, updated.UIndex);
        Assert.AreEqual(originalGuid, ObjectBinary.From<UTexture2D>(updated).TextureGuid);

        // Verify EVERY EnumProperty on EVERY generated export in the package uses a real enum value for the target game!
        foreach (ExportEntry exp in pcc.Exports)
        {
            AssertAllEnumsValid(exp.GetProperties(), pcc.Game, exp.InstancedFullPath);
        }

        // Textures made by earlier versions, which drew as flat squares in game, are repaired
        foreach (string brokenGroup in new[] { "TEXTUREGROUP_Effects", "TEXTUREGROUP_VFX_1024" })
        {
            texExp.WriteProperty(new EnumProperty(brokenGroup, "TextureGroup", MEGame.LE3, "LODGroup"));
            Assert.IsTrue(ProceduralTextureEngine.RepairInvalidTextureMetadata(texExp));
            Assert.IsNull(texExp.GetProperty<EnumProperty>("LODGroup"));
        }

        // A streamed shipping-style VFX texture is left alone
        texExp.WriteProperty(new EnumProperty("TEXTUREGROUP_VFX_1024", "TextureGroup", MEGame.LE3, "LODGroup"));
        texExp.WriteProperty(new NameProperty("Textures0", "TextureFileCacheName"));
        Assert.IsFalse(ProceduralTextureEngine.RepairInvalidTextureMetadata(texExp));
    }

    [TestMethod]
    public async Task EveryBlendModeAndScreenAlignment_WritesEnumValuesTheGameHas()
    {
        foreach (MEGame game in new[] { MEGame.ME1, MEGame.ME2, MEGame.ME3, MEGame.LE1, MEGame.LE2, MEGame.LE3, MEGame.UDK })
        {
            List<NameReference> valid = GlobalUnrealObjectInfo.GetEnumValues(game, "EBlendMode");
            foreach (VfxBlendMode mode in Enum.GetValues<VfxBlendMode>())
            {
                string value = VfxMaterialGenerator.ToUnrealBlendMode(mode, game);
                Assert.IsTrue(valid.Any(v => v.Instanced == value), $"{game} has no {value} (from {mode}).");
            }
        }

        foreach (VfxScreenAlignment alignment in Enum.GetValues<VfxScreenAlignment>())
        {
            using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("VfxEnumTest.pcc", MEGame.LE3);
            VfxProjectDocument doc = VfxPresetCatalog.FindByName("Flower petals")!.CreateDocument(MEGame.LE3);
            doc.Emitters[0].ScreenAlignment = alignment;
            await VfxPackageGenerator.CommitToPackageAsync(pcc, doc, compileShaders: false);
            foreach (ExportEntry exp in pcc.Exports)
            {
                AssertAllEnumsValid(exp.GetProperties(), pcc.Game, exp.InstancedFullPath);
            }
        }
    }

    private static void AssertAllEnumsValid(PropertyCollection props, MEGame game, string context)
    {
        foreach (Property prop in props)
        {
            switch (prop)
            {
                case EnumProperty ep:
                    List<NameReference> valid = GlobalUnrealObjectInfo.GetEnumValues(game, ep.EnumType);
                    if (valid is { Count: > 0 })
                    {
                        Assert.IsTrue(
                            valid.Any(v => v.Instanced.Equals(ep.Value.Instanced, StringComparison.OrdinalIgnoreCase)),
                            $"Invalid enum value '{ep.Value.Instanced}' for {ep.EnumType} on {context}.{ep.Name} in {game}.");
                    }
                    break;
                case StructProperty sp:
                    AssertAllEnumsValid(sp.Properties, game, $"{context}.{sp.Name}");
                    break;
                case ArrayProperty<StructProperty> arr:
                    for (int i = 0; i < arr.Count; i++)
                        AssertAllEnumsValid(arr[i].Properties, game, $"{context}.{arr.Name}[{i}]");
                    break;
            }
        }
    }

    [TestMethod]
    public void UserPresets_AreKeptInTheForksOwnFolder()
    {
        string root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LegendaryExplorerFork", "VfxCreator", "Presets");
        Assert.AreEqual(System.IO.Path.Combine(root, "Effects"), VfxUserPresetStore.EffectsDirectory);
        Assert.AreEqual(System.IO.Path.Combine(root, "Emitters"), VfxUserPresetStore.EmittersDirectory);
    }

    [TestMethod]
    public void WpfViews_InstantiateWithoutXamlParseErrors()
    {
        WpfTestDispatcher.Run(() =>
        {
            var choice = new CreateEmitterChoiceDialog();
            Assert.IsNotNull(choice);

            var timeline = new LegendaryExplorer.Tools.VfxCreator.Controls.VfxTimelineControl();
            Assert.IsNotNull(timeline);

            var curve = new LegendaryExplorer.Tools.VfxCreator.Controls.VfxCurveEditorControl();
            Assert.IsNotNull(curve);

            var texStudio = new LegendaryExplorer.Tools.VfxCreator.Controls.ProceduralTextureEditorControl();
            Assert.IsNotNull(texStudio);

            var window = new VfxCreatorWindow();
            Assert.IsNotNull(window);
            window.Close();
        });
    }
}
