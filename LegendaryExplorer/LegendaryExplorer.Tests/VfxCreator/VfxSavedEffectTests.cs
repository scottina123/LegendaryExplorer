using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.VfxCreator.Meshes;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Presets;
using LegendaryExplorer.Tools.VfxCreator.Randomization;
using LegendaryExplorer.Tools.VfxCreator.Serialization;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.VfxCreator;

/// <summary>Effects that are loaded back from a package, and the textures and meshes they're randomized with.</summary>
[TestClass]
public class VfxSavedEffectTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    private static VfxProjectDocument Preset(string name)
    {
        VfxProjectDocument doc = VfxPresetCatalog.FindByName(name).CreateDocument(MEGame.LE3);
        foreach (ProceduralTextureDocument texture in doc.Textures) texture.Resolution = 64;
        return doc;
    }

    private static async Task<(IMEPackage Package, VfxProjectDocument Loaded)> SaveAndLoad(VfxProjectDocument doc)
    {
        IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("VfxSavedEffect.pcc", MEGame.LE3);
        VfxPackageGenerationResult result = await VfxPackageGenerator.CommitToPackageAsync(pcc, doc, compileShaders: false);
        return (pcc, VfxPackageReader.ReadFromExport(result.ParticleSystemExport));
    }

    private static VfxRandomizerOptions Only(string category, int seed = 5)
    {
        var options = new VfxRandomizerOptions { Seed = seed, Strength = 1f };
        foreach (string name in new[] { "Emission", "SpawnArea", "Lifetime", "Movement", "Size", "Rotation", "Color", "GlowAndOpacity", "Textures", "Mesh" })
        {
            typeof(VfxRandomizerOptions).GetProperty(name)!.SetValue(options, name == category);
        }
        return options;
    }

    [TestMethod]
    public async Task Loading_KeepsTheTextureAndBlendMode()
    {
        var (pcc, loaded) = await SaveAndLoad(Preset("Flower petals"));
        using IMEPackage _ = pcc;
        VfxMaterialAssignment material = loaded.Emitters[0].Material;
        ProceduralTextureDocument texture = loaded.FindTexture(material.DiffuseTextureId);
        Assert.IsNotNull(texture, "The material's texture has to be loaded.");
        Assert.AreEqual(VfxBlendMode.Translucent, material.BlendMode);
        Assert.AreEqual(VfxOpacitySource.TextureAlpha, material.OpacitySource);

        // A petal: clear corners and a solid middle
        var (pixels, width, height) = ProceduralTextureEngine.RenderToBgra(texture, pcc);
        Assert.AreEqual(64, width);
        Assert.IsTrue(pixels[3] < 10);
        Assert.IsTrue(pixels[(((height / 2 * width) + (width / 2)) * 4) + 3] > 200);
    }

    [TestMethod]
    public async Task LoadingAndSavingAgain_KeepsColorRanges()
    {
        VfxProjectDocument original = Preset("Flower petals");
        original.Emitters[0].InitialColor.MinA = 0.4f;
        original.Emitters[0].InitialColor.MaxA = 1f;
        original.Emitters[0].EmissiveIntensity = 1f;
        original.Emitters[0].ColorVariation = 0f;
        VfxColorProperty expected = original.Emitters[0].InitialColor;
        float opacity = original.Emitters[0].Opacity;

        var (pcc, loaded) = await SaveAndLoad(original);
        using IMEPackage _ = pcc;
        Check(loaded);
        VfxPackageGenerationResult again = await VfxPackageGenerator.CommitToPackageAsync(pcc, loaded, compileShaders: false);
        Check(VfxPackageReader.ReadFromExport(again.ParticleSystemExport));

        void Check(VfxProjectDocument doc)
        {
            VfxColorProperty color = doc.Emitters[0].InitialColor;
            Assert.AreEqual(VfxDistributionMode.UniformRange, color.Mode);
            Assert.AreEqual(expected.MinG, color.MinG, 0.01f);
            Assert.AreEqual(expected.MaxG, color.MaxG, 0.01f);
            Assert.AreEqual(expected.MinB, color.MinB, 0.01f);
            Assert.AreEqual(opacity, doc.Emitters[0].Opacity, 0.01f);
            Assert.AreEqual(0.4f, color.MinA, 0.01f);
            Assert.AreEqual(1f, color.MaxA, 0.01f);
        }
    }

    [TestMethod]
    public async Task RandomizedPackageTexture_IsSavedAsACopy_ThatIsReused()
    {
        var (pcc, loaded) = await SaveAndLoad(Preset("Flower petals"));
        using IMEPackage _ = pcc;
        ProceduralTextureDocument source = loaded.FindTexture(loaded.Emitters[0].Material.DiffuseTextureId);
        ExportEntry originalTexture = pcc.FindExport(source.ExistingPackageTexturePath);
        ExportEntry originalMaterial = pcc.FindExport(loaded.Emitters[0].Material.ExistingMaterialPath);
        byte[] textureBefore = originalTexture.Data, materialBefore = originalMaterial.Data;

        VfxProjectDocument varied = VfxRandomizer.Randomize(loaded, Only("Textures"));
        byte[] before = ProceduralTextureEngine.RenderToBgra(source, pcc).BgraPixels;
        byte[] after = ProceduralTextureEngine.RenderToBgra(varied.FindTexture(source.Id), pcc).BgraPixels;
        Assert.IsTrue(ChangedAlpha(before, after) > 0.05f, $"The petal's outline barely changed ({ChangedAlpha(before, after):P1}).");

        await VfxPackageGenerator.CommitToPackageAsync(pcc, varied, compileShaders: false);
        int textures = pcc.Exports.Count(e => e.ClassName == "Texture2D");
        VfxPackageGenerationResult result = await VfxPackageGenerator.CommitToPackageAsync(pcc, varied, compileShaders: false);
        Assert.AreEqual(textures, pcc.Exports.Count(e => e.ClassName == "Texture2D"), "Saving twice has to reuse the copy.");
        CollectionAssert.AreEqual(textureBefore, originalTexture.Data);
        CollectionAssert.AreEqual(materialBefore, originalMaterial.Data);

        VfxProjectDocument reloaded = VfxPackageReader.ReadFromExport(result.ParticleSystemExport);
        ProceduralTextureDocument saved = reloaded.FindTexture(reloaded.Emitters[0].Material.DiffuseTextureId);
        Assert.AreNotEqual(source.ExistingPackageTexturePath, saved.ExistingPackageTexturePath);
        ExportEntry instance = pcc.FindExport(reloaded.Emitters[0].Material.ExistingMaterialPath);
        Assert.AreEqual("MaterialInstanceConstant", instance.ClassName);
        Assert.IsTrue(ChangedAlpha(after, ProceduralTextureEngine.RenderToBgra(saved, pcc).BgraPixels) < 0.05f, "The saved texture isn't the one shown.");

        // A variation of the variation doesn't pile up instances of instances, or touch what it came from
        VfxProjectDocument next = VfxRandomizer.Randomize(reloaded, Only("Textures", seed: 9));
        VfxPackageGenerationResult nextResult = await VfxPackageGenerator.CommitToPackageAsync(pcc, next, compileShaders: false);
        ExportEntry nextInstance = pcc.FindExport(VfxPackageReader.ReadFromExport(nextResult.ParticleSystemExport).Emitters[0].Material.ExistingMaterialPath);
        Assert.AreNotEqual(instance, nextInstance);
        Assert.AreEqual(originalMaterial.UIndex, nextInstance.GetProperty<ObjectProperty>("Parent").Value);
    }

    [TestMethod]
    public async Task TextureBuiltIntoAMaterial_GetsANewMaterial()
    {
        VfxProjectDocument doc = Preset("Flower petals");
        doc.Emitters[0].SubImagesHorizontal = doc.Emitters[0].SubImagesVertical = 2;
        var (pcc, loaded) = await SaveAndLoad(doc);
        using IMEPackage _ = pcc;
        Assert.AreEqual(2, loaded.Textures[0].Variation.Columns);

        string original = loaded.Emitters[0].Material.ExistingMaterialPath;
        VfxProjectDocument varied = VfxRandomizer.Randomize(loaded, Only("Textures"));
        VfxPackageGenerationResult result = await VfxPackageGenerator.CommitToPackageAsync(pcc, varied, compileShaders: false);
        VfxProjectDocument reloaded = VfxPackageReader.ReadFromExport(result.ParticleSystemExport);
        Assert.AreNotEqual(original, reloaded.Emitters[0].Material.ExistingMaterialPath);
        Assert.AreEqual("Material", pcc.FindExport(reloaded.Emitters[0].Material.ExistingMaterialPath).ClassName);
        Assert.AreNotEqual(loaded.Textures[0].ExistingPackageTexturePath, reloaded.Textures[0].ExistingPackageTexturePath);
    }

    [TestMethod]
    public void RandomizingOneEmitter_GivesItItsOwnCopyOfASharedTexture()
    {
        VfxProjectDocument source = Preset("Flower petals");
        source.Emitters.Add(source.Emitters[0].Clone(newId: true));
        VfxRandomizerOptions options = Only("Textures");
        options.SelectedEmitterOnly = true;
        VfxProjectDocument first = VfxRandomizer.Randomize(source, options, source.Emitters[0].Id);

        Assert.AreEqual(source.Textures[0].Id, first.Emitters[1].Material.DiffuseTextureId);
        Assert.IsTrue(first.FindTexture(first.Emitters[1].Material.DiffuseTextureId).Variation.IsNone);
        Assert.AreNotEqual(first.Emitters[0].Material.DiffuseTextureId, first.Emitters[1].Material.DiffuseTextureId);
        Assert.AreNotEqual(first.Emitters[0].Material.MaterialName, first.Emitters[1].Material.MaterialName);
        Assert.IsFalse(first.FindTexture(first.Emitters[0].Material.DiffuseTextureId).Variation.IsNone);
        Assert.AreEqual(first.ToJson(), VfxRandomizer.Randomize(source, options, source.Emitters[0].Id).ToJson());
    }

    [TestMethod]
    public void TextureVariation_KeepsBordersAndGrays_AndSubImagesApart()
    {
        // Two white sub-images: the left is clear, the right solid
        const int size = 32;
        var pixels = new byte[size * size * 4];
        for (int i = 0; i < size * size; i++)
        {
            pixels[i * 4] = pixels[(i * 4) + 1] = pixels[(i * 4) + 2] = 200;
            pixels[(i * 4) + 3] = (byte)(i % size < size / 2 ? 0 : 255);
        }
        var variation = new TextureVariation { Warp = 1f, Bend = 1f, Stretch = 0.5f, Hue = 90f, Saturation = 2f, Columns = 2 };
        byte[] changed = variation.Apply(pixels, size, size, 2, 1);
        CollectionAssert.AreEqual(pixels, changed);
        Assert.AreSame(pixels, new TextureVariation().Apply(pixels, size, size, 1, 1));

        // Red to green is a third of the way around
        byte[] red = [0, 0, 255, 255];
        byte[] green = new TextureVariation { Hue = 120f }.Apply(red, 1, 1, 1, 1);
        Assert.IsTrue(green[1] > 250 && green[0] < 5 && green[2] < 5, $"B{green[0]} G{green[1]} R{green[2]}");
    }

    [TestMethod]
    public void GeneratedMeshes_AreSoundForEverySeed()
    {
        foreach (VfxMeshShape shape in Enum.GetValues<VfxMeshShape>())
        {
            for (int seed = 1; seed <= 8; seed++)
            {
                var settings = new VfxMeshShapeSettings { Shape = shape, Seed = seed };
                if (seed > 4) (settings.Bend, settings.Twist, settings.Irregularity, settings.StretchY) = (0.8f, -0.6f, 1f, 1.7f);
                StaticMesh mesh = VfxMeshBuilder.Generate(settings, backFaces: seed % 2 == 0);
                StaticMeshRenderData lod = mesh.LODModels[0];
                Vector3[] positions = lod.PositionVertexBuffer.VertexData;
                string what = $"{shape} seed {seed}";

                Assert.IsTrue(positions.All(p => float.IsFinite(p.LengthSquared())), what);
                float longest = 2f * Math.Max(mesh.Bounds.BoxExtent.X, Math.Max(mesh.Bounds.BoxExtent.Y, mesh.Bounds.BoxExtent.Z));
                Assert.IsTrue(longest is > 0.4f and < 2.5f, $"{what} is {longest} long");
                Assert.IsTrue(lod.IndexBuffer.Length > 0 && lod.IndexBuffer.All(i => i < positions.Length), what);

                // Every face's winding agrees with its normals. The strongest reshaping can fold a few over.
                int insideOut = 0;
                float volume = 0f;
                for (int i = 0; i < lod.IndexBuffer.Length; i += 3)
                {
                    Vector3 a = positions[lod.IndexBuffer[i]], b = positions[lod.IndexBuffer[i + 1]], c = positions[lod.IndexBuffer[i + 2]];
                    Vector3 face = Vector3.Cross(c - a, b - a);
                    volume += Vector3.Dot(face, a) / 6f;
                    if (face.LengthSquared() < 1e-10f) continue;
                    Vector3 normal = (Vector3)lod.VertexBuffer.VertexData[lod.IndexBuffer[i]].TangentZ;
                    if (Vector3.Dot(Vector3.Normalize(face), normal) <= 0f) insideOut++;
                }
                Assert.IsTrue(insideOut <= (settings.IsUndeformed ? 0 : lod.IndexBuffer.Length / 3 / 20), $"{what}: {insideOut} of {lod.IndexBuffer.Length / 3} faces are inside out");
                if (shape is not (VfxMeshShape.Petal or VfxMeshShape.Leaf)) Assert.IsTrue(volume > 0.002f, $"{what} encloses {volume}");
            }
        }
    }

    [TestMethod]
    public async Task MeshEmitter_SavesItsMesh_AndReshapesItAsANewOne()
    {
        var (pcc, loaded) = await SaveAndLoad(Preset("3D flower petals"));
        using IMEPackage _ = pcc;
        VfxEmitterDocument emitter = loaded.Emitters[0];
        Assert.AreEqual(VfxCreatorRenderMode.Mesh, emitter.RenderMode);
        ExportEntry original = pcc.FindExport(emitter.MeshAssetPath);
        Assert.AreEqual("StaticMesh", original.ClassName);
        Assert.AreEqual(VfxDistributionMode.UniformRange, emitter.MeshRotation.Mode);
        Assert.AreEqual(0.35f, emitter.MeshRotationRate.MaxX, 0.001f);
        StaticMesh before = ObjectBinary.From<StaticMesh>(original);
        Assert.IsTrue(before.LODModels[0].Elements[0].Material > 0);

        byte[] data = original.Data;
        VfxProjectDocument varied = VfxRandomizer.Randomize(loaded, Only("Mesh"));
        Assert.IsFalse(varied.Emitters[0].MeshShape.IsUndeformed);
        VfxPackageGenerationResult result = await VfxPackageGenerator.CommitToPackageAsync(pcc, varied, compileShaders: false);
        int meshes = pcc.Exports.Count(e => e.ClassName == "StaticMesh");
        await VfxPackageGenerator.CommitToPackageAsync(pcc, varied, compileShaders: false);
        Assert.AreEqual(meshes, pcc.Exports.Count(e => e.ClassName == "StaticMesh"));
        CollectionAssert.AreEqual(data, original.Data);

        string newPath = VfxPackageReader.ReadFromExport(result.ParticleSystemExport).Emitters[0].MeshAssetPath;
        Assert.AreNotEqual(emitter.MeshAssetPath, newPath);
        StaticMesh after = ObjectBinary.From<StaticMesh>(pcc.FindExport(newPath));
        float moved = before.LODModels[0].PositionVertexBuffer.VertexData.Zip(after.LODModels[0].PositionVertexBuffer.VertexData, Vector3.Distance).Max();
        Assert.IsTrue(moved > 0.05f, $"The mesh barely changed ({moved}).");

        // The whole document, new settings included, survives being saved as a project
        Assert.AreEqual(varied.ToJson(), VfxProjectDocument.FromJson(varied.ToJson()).ToJson());
        Assert.AreEqual(varied.ToJson(), varied.Clone().ToJson());
    }

    private static Dictionary<ExportEntry, byte[]> Snapshot(IMEPackage pcc) => pcc.Exports.ToDictionary(e => e, e => e.Data);

    private static void AssertUnchanged(Dictionary<ExportEntry, byte[]> before, params ExportEntry[] except)
    {
        foreach ((ExportEntry export, byte[] data) in before)
        {
            if (!except.Contains(export)) CollectionAssert.AreEqual(data, export.Data, $"{export.InstancedFullPath} was changed.");
        }
    }

    [TestMethod]
    public async Task SavingFromAnEmitter_ClonesTheParticleSystem()
    {
        var (pcc, _) = await SaveAndLoad(Preset("Flower petals"));
        using IMEPackage package = pcc;
        ExportEntry original = pcc.Exports.Single(e => e.ClassName == "ParticleSystem");
        ExportEntry lod = pcc.Exports.First(e => e.ClassName == "ParticleLODLevel");
        ExportEntry unsupported = pcc.CreateExport("ParticleModuleKillBox", "ParticleModuleKillBox", lod, indexed: true);
        var modules = lod.GetProperty<ArrayProperty<ObjectProperty>>("Modules");
        modules.Add(new ObjectProperty(unsupported.UIndex));
        lod.WriteProperty(modules);
        ExportEntry edited = ActorCreator.CreateEmitter(pcc, particleSystem: original, addToLevelActors: false);
        ExportEntry other = ActorCreator.CreateEmitter(pcc, particleSystem: original, addToLevelActors: false);
        ExportEntry Component(ExportEntry actor) => (ExportEntry)actor.GetProperty<ObjectProperty>("ParticleSystemComponent").ResolveToEntry(pcc);
        Dictionary<ExportEntry, byte[]> before = Snapshot(pcc);

        var session = new VfxEmitterSession(edited);
        VfxProjectDocument loaded = session.Load(original);
        VfxProjectDocument undone = loaded.Clone();
        loaded.Emitters[0].SpawnRate = new VfxFloatProperty(77f);
        ExportEntry clone = await Save(loaded);

        Assert.AreNotEqual(original.UIndex, clone.UIndex);
        Assert.AreNotEqual(original.InstancedFullPath, clone.InstancedFullPath);
        Assert.AreEqual(original.Parent, clone.Parent);
        Assert.AreEqual(clone.UIndex, Component(edited).GetProperty<ObjectProperty>("Template").Value);
        Assert.AreEqual(original.UIndex, Component(other).GetProperty<ObjectProperty>("Template").Value);
        VfxProjectDocument saved = VfxPackageReader.ReadFromExport(clone);
        Assert.AreEqual(77f, saved.Emitters[0].SpawnRate.Constant);
        ExportEntry keptModule = pcc.GetUExport(saved.Emitters[0].PreservedModuleUIndexes.Single());
        Assert.AreNotEqual(unsupported.UIndex, keptModule.UIndex);
        Assert.AreEqual(clone, keptModule.Parent);

        // Later saves update the clone, also after undoing back to how the original was loaded
        Assert.AreEqual(clone, await Save(loaded));
        Assert.AreEqual(clone, await Save(undone));
        // and a preset that generates assets with the same names as the original's leaves those alone
        Assert.AreEqual(clone, await Save(Preset("Flower petals")));
        AssertUnchanged(before, Component(edited));

        // Another session starts from a clone of its own
        Assert.AreEqual(2, pcc.Exports.Count(e => e.ClassName == "ParticleSystem"));
        session = new VfxEmitterSession(other);
        Assert.AreNotEqual(clone, await Save(session.Load(original)));
        AssertUnchanged(before, Component(edited), Component(other));

        async Task<ExportEntry> Save(VfxProjectDocument doc)
        {
            session.PrepareSave(doc);
            ExportEntry result = (await VfxPackageGenerator.CommitToPackageAsync(pcc, doc, compileShaders: false)).ParticleSystemExport;
            session.AssignToEmitter(result);
            return result;
        }
    }

    [TestMethod]
    public async Task SavingFromAParticleEmitter_ClonesWithoutChangingAnything()
    {
        var (pcc, _) = await SaveAndLoad(Preset("Flower petals"));
        using IMEPackage package = pcc;
        ExportEntry original = pcc.Exports.Single(e => e.ClassName == "ParticleSystem");
        Dictionary<ExportEntry, byte[]> before = Snapshot(pcc);
        var session = new VfxEmitterSession(pcc.Exports.First(e => e.IsA("ParticleEmitter")));
        VfxProjectDocument loaded = session.Load(original);
        // Turning the loaded texture into a generated one of the same name mustn't replace the original's
        ProceduralTextureDocument texture = loaded.FindTexture(loaded.Emitters[0].Material.DiffuseTextureId);
        texture.SourceMode = TextureSourceMode.Procedural;
        texture.Resolution = 32;
        session.PrepareSave(loaded);
        VfxPackageGenerationResult result = await VfxPackageGenerator.CommitToPackageAsync(pcc, loaded, compileShaders: false);
        Assert.IsFalse(session.AssignToEmitter(result.ParticleSystemExport));
        Assert.AreNotEqual(original, result.ParticleSystemExport);
        AssertUnchanged(before);

        VfxMaterialAssignment material = VfxPackageReader.ReadFromExport(result.ParticleSystemExport).Emitters[0].Material;
        Assert.IsFalse(before.ContainsKey(pcc.FindExport(material.ExistingMaterialPath)), "The clone needs its own material to show the new texture.");
    }

    [TestMethod]
    public async Task SavingFromAnEmitter_BringsInAParticleSystemFromAnotherPackage()
    {
        var (source, _) = await SaveAndLoad(Preset("3D flower petals"));
        using IMEPackage sourcePackage = source;
        ExportEntry original = source.Exports.Single(e => e.ClassName == "ParticleSystem");
        Dictionary<ExportEntry, byte[]> before = Snapshot(source);
        using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("VfxEmitterLevel.pcc", MEGame.LE3);
        ExportEntry actor = ActorCreator.CreateEmitter(pcc, addToLevelActors: false);

        var session = new VfxEmitterSession(actor);
        VfxProjectDocument loaded = session.Load(original);
        session.PrepareSave(loaded);
        VfxPackageGenerationResult result = await VfxPackageGenerator.CommitToPackageAsync(pcc, loaded, compileShaders: false);
        Assert.IsTrue(session.AssignToEmitter(result.ParticleSystemExport));
        Assert.AreEqual(pcc, result.ParticleSystemExport.FileRef);
        VfxEmitterDocument saved = VfxPackageReader.ReadFromExport(result.ParticleSystemExport).Emitters[0];
        Assert.IsNotNull(pcc.FindEntry(saved.Material.ExistingMaterialPath));
        Assert.IsNotNull(pcc.FindEntry(saved.MeshAssetPath));
        AssertUnchanged(before);
    }

    private static float ChangedAlpha(IReadOnlyList<byte> a, IReadOnlyList<byte> b)
    {
        int changed = 0;
        for (int i = 3; i < a.Count; i += 4)
        {
            if (Math.Abs(a[i] - b[i]) > 64) changed++;
        }
        return changed / (a.Count / 4f);
    }
}
