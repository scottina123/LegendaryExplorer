using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.PackageEditor;

[TestClass]
public class TurianFemaleMorphTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void LibraryHasCompleteMipChainsAndTargetsForTheCitCasTopology()
    {
        using var library = MEPackageHandler.OpenMEPackage(TurianFemaleMorph.LibraryPath, forceLoadFromDisk: true);
        var head = library.FindExport(TurianFemaleMorph.HeadPath);
        var mesh = ObjectBinary.From<SkeletalMesh>(head);
        int[] counts = [3124, 1861, 1129];
        CollectionAssert.AreEqual(counts, mesh.LODModels.Select(l => l.VertexBufferGPUSkin.VertexData.Length).ToArray());
        var set = library.Exports.Single(e => e.ClassName == "MorphTargetSet");
        Assert.AreEqual(head.UIndex, set.GetProperty<ObjectProperty>("BaseSkelMesh").Value);
        var targets = set.GetProperty<ArrayProperty<ObjectProperty>>("Targets");
        Assert.HasCount(30, targets);
        foreach (var reference in targets)
        {
            var target = ObjectBinary.From<MorphTarget>(library.GetUExport(reference.Value));
            CollectionAssert.AreEqual(counts, target.MorphLODModels.Select(l => l.NumBaseMeshVerts).ToArray());
            Assert.IsTrue(target.BoneOffsets.Length != 0 || target.MorphLODModels[0].Vertices.Length != 0);
            Assert.IsTrue(target.MorphLODModels.All(l => l.Vertices.All(v => v.SourceIdx < l.NumBaseMeshVerts)));
            Assert.IsTrue(target.BoneOffsets.All(o => mesh.RefSkeleton.Any(b => b.Name == o.Bone)));
        }

        foreach (var texture in library.Exports.Where(e => e.ClassName == "Texture2D"))
        {
            Assert.IsNull(texture.GetProperty<NameProperty>("TextureFileCacheName"));
            Assert.IsNull(texture.GetProperty<StructProperty>("TFCFileGuid"));
            if (texture.InstancedFullPath == TurianFemaleMorph.NoTattoo)
                CollectionAssert.AreEqual(new byte[8], ObjectBinary.From<UTexture2D>(texture).Mips.Single().Mip);
            else
                Assert.IsTrue(new Texture2D(texture).TryGetEncodedMips(out _, out _));
        }
        Assert.AreEqual(1842331178u, Texture2D.GetTextureCRC(library.FindExport("LEX_TurianFemale.TUF_HED_PROa_Eye_Diff")));
    }

    [TestMethod]
    public void MaleLightingAndMaskChannelsDoNotRandomizeTheFemaleHead()
    {
        var scalars = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
        {
            ["TUR_HED_Spwr_Skin_Scalar"] = 0, ["TUR_HED_Spwr_Bone_Scalar"] = 0.031f,
            ["TUR_HED_Tatt_01_Scalar"] = 1, ["TUR_HED_Tatt_02_Scalar"] = 0,
            ["TUR_HED_Diffuse02_Scalar"] = 0.532f, ["TUR_HED_Tmis_Multiplier"] = 0.327f
        };
        var colors = new Dictionary<string, LinearColor>(StringComparer.OrdinalIgnoreCase)
        {
            ["TUR_HED_Spec_Colour"] = LinearColor.White, ["TUR_HED_Addn_Mask_Vector"] = LinearColor.White,
            ["TUR_HED_Tatt_01_Vector"] = LinearColor.White, ["TUR_HED_Tatt_02"] = LinearColor.White,
            ["TUR_HED_Tatt_Colour"] = new(0.8f, 0.4f, 0.2f, 1), ["SkinTone"] = new(0.3f), ["EYE_Tint"] = new(0.4f)
        };
        TurianFemaleMorph.AdaptRandomizedMaterials(scalars, colors);
        Assert.HasCount(3, scalars);
        Assert.AreEqual(1f, scalars["TUR_HED_Spwr_Skin_Scalar"]);
        Assert.AreEqual(1f, scalars["TUR_HED_Spwr_Bone_Scalar"]);
        Assert.AreEqual(0.532f, scalars["TUR_HED_Diffuse02_Scalar"]);
        Assert.HasCount(3, colors);
        Assert.AreEqual(new LinearColor(0.3f), colors["SkinTone"]);
        Assert.AreEqual(new LinearColor(0.4f), colors["EYE_Tint"]);
        var paint = colors["TUR_HED_Tatt_Colour"];
        Assert.AreEqual(0.24f, paint.R, 0.0001f);
        Assert.AreEqual(paint.R / 2, paint.G);
        Assert.AreEqual(paint.R / 4, paint.B);
        Assert.AreEqual(1f, paint.A);
    }

    [TestMethod]
    [DataRow(MEGame.LE1, false)]
    [DataRow(MEGame.LE2, true)]
    [DataRow(MEGame.LE3, true)]
    public void ImportsNativeMaterialsAndStreamsOnlyNewTextures(MEGame game, bool existingCache)
    {
        using var folder = new TestDlc();
        using var source = MEPackageHandler.CreateMemoryEmptyPackage(folder.Source, game);
        var head = source.CreateExport("TUR_HED_PROBase_MDL", "SkeletalMesh", indexed: false);
        var mesh = SkeletalMesh.Create();
        string eye = game == MEGame.LE3 ? "EYE_Diff" : "TUR_EYE_Diff";
        mesh.Materials = [Material("Face", "TUR_HED_Diff", "TUR_HED_Norm", "TUR_HED_Tatt", "TUR_HED_Mask"), Material("Eye", eye)];
        head.WriteBinary(mesh);
        using (var bytes = source.SaveToStream(false)) File.WriteAllBytes(folder.Source, bytes.ToArray());

        int Material(string name, params string[] names)
        {
            var material = source.CreateExport(name, "MaterialInstanceConstant", indexed: false);
            material.WriteProperties([
                new ArrayProperty<StructProperty>(names.Select(n => new StructProperty("TextureParameterValue", false,
                    new NameProperty(n, "ParameterName"), new ObjectProperty(0, "ParameterValue"))), "TextureParameterValues"),
                new ArrayProperty<StructProperty>("ScalarParameterValues"),
                new ArrayProperty<StructProperty>("VectorParameterValues")
            ]);
            return material.UIndex;
        }

        using var target = MEPackageHandler.CreateMemoryEmptyPackage(folder.Target, game);
        var donor = new MorphMesh(head.ObjectName.Name, head.InstancedFullPath, [new(folder.Source, head.UIndex, false)]);
        using var draft = new MorphDraft(game, donor, default, BioMorphSpecies.TurianFemale);
        Assert.IsEmpty(Directory.GetFiles(folder.Cooked, "*.tfc"));
        byte[] prefix = [.. Guid.NewGuid().ToByteArray(), 31, 56, 123];
        string cache = Path.Combine(folder.Cooked, existingCache ? "Textures_DLC_MOD_Custom.tfc" : "Textures_DLC_MOD_Test.tfc");
        if (existingCache) File.WriteAllBytes(cache, prefix);
        var face = draft.Import(target, null, "First");
        long length = new FileInfo(cache).Length;
        var second = draft.Import(target, null, "Second");
        var sameName = draft.Import(target, target.CreatePackageExport("MoreFaces"), "First");
        Assert.IsNotNull(draft.Package.FindExport(TurianFemaleMorph.HeadPath));
        Assert.AreEqual(length, new FileInfo(cache).Length);
        Assert.HasCount(1, Directory.GetFiles(folder.Cooked, "*.tfc"));
        byte[] bytesWritten = File.ReadAllBytes(cache);
        if (existingCache) CollectionAssert.AreEqual(prefix, bytesWritten.Take(prefix.Length).ToArray());

        using var saved = target.SaveToStream(false);
        saved.Position = 0;
        using var reopened = MEPackageHandler.OpenMEPackageFromStream(saved, folder.Target);
        var imported = reopened.GetUExport(face.UIndex);
        var baseHead = reopened.GetUExport(imported.GetProperty<ObjectProperty>("m_oBaseHead").Value);
        Assert.IsTrue(TurianFemaleMorph.IsHead(baseHead));
        StringAssert.StartsWith(baseHead.ObjectName.Name, "TUF_HED_LEX_First_");
        var heads = new[] { face, second, sameName }.Select(f =>
            reopened.GetUExport(reopened.GetUExport(f.UIndex).GetProperty<ObjectProperty>("m_oBaseHead").Value)).ToArray();
        Assert.HasCount(3, heads.Select(h => h.ObjectName.Name).Distinct().ToArray());
        Assert.IsTrue(heads.All(TurianFemaleMorph.IsHead));
        Assert.IsNull(reopened.FindExport(TurianFemaleMorph.LegacyDiffuse));
        Assert.IsNull(reopened.FindExport(TurianFemaleMorph.HeadPath));
        Assert.HasCount(33, imported.GetProperty<ArrayProperty<StructProperty>>("m_aFinalSkeleton"));
        var material = reopened.GetUExport(imported.GetProperty<ObjectProperty>("m_oMaterialOverrides").Value);
        var overrides = material.GetProperty<ArrayProperty<StructProperty>>("m_aTextureOverrides")
            .ToDictionary(s => s.GetProp<NameProperty>("nName").Value.Name, s => s.GetProp<ObjectProperty>("m_pTexture").Value);
        Assert.HasCount(4, overrides);
        Assert.AreEqual("TUF_HED_PROa_Eye_Diff", reopened.GetUExport(overrides[eye]).ObjectName.Name);
        Assert.AreEqual(game == MEGame.LE3 ? "PF_DXT1" : "PF_BC5", new Texture2D(reopened.GetUExport(overrides["TUR_HED_Norm"])).TextureFormat);
        overrides["TUR_HED_Mask"] = overrides["TUR_HED_Tatt"];
        Assert.AreEqual(reopened.FindExport(TurianFemaleMorph.CleanDiffuse).UIndex, overrides["TUR_HED_Diff"]);
        var streamed = overrides.Values.Distinct().ToArray();
        overrides["TUR_HED_Tatt"] = reopened.FindExport(TurianFemaleMorph.NoTattoo).UIndex;
        foreach (int i in ObjectBinary.From<SkeletalMesh>(baseHead).Materials)
        {
            foreach (var parameter in reopened.GetUExport(i).GetProperty<ArrayProperty<StructProperty>>("TextureParameterValues"))
                Assert.AreEqual(overrides[parameter.GetProp<NameProperty>("ParameterName").Value.Name], parameter.GetProp<ObjectProperty>("ParameterValue").Value);
        }
        foreach (var index in streamed)
        {
            var texture = reopened.GetUExport(index);
            Assert.AreEqual(Path.GetFileNameWithoutExtension(cache), texture.GetProperty<NameProperty>("TextureFileCacheName").Value.Name);
            Assert.AreEqual(new Guid(bytesWritten.AsSpan(0, 16)), CommonStructs.GetGuid(texture.GetProperty<StructProperty>("TFCFileGuid")));
            var mips = ObjectBinary.From<UTexture2D>(texture).Mips;
            Assert.AreEqual(6, mips.Count(m => m.IsLocallyStored));
            Assert.IsTrue(mips.Where(m => !m.IsLocallyStored).All(m => m.DataOffset >= 16 && (long)m.DataOffset + m.CompressedSize <= length));
            var original = draft.Package.FindExport(texture.InstancedFullPath);
            Assert.IsTrue(new Texture2D(original).Mips.All(m => m.IsPackageStored));
            Assert.AreEqual(Texture2D.GetTextureCRC(original), Texture2D.GetTextureCRC(texture, [cache]));
        }
    }

    [TestMethod]
    public void CacheSelectionStaysInsideTheModAndRejectsAmbiguousCaches()
    {
        using var folder = new TestDlc();
        using var outside = MEPackageHandler.CreateMemoryEmptyPackage(folder.Source, MEGame.LE3);
        using var official = MEPackageHandler.CreateMemoryEmptyPackage(folder.Target.Replace("DLC_MOD_Test", "DLC_EXP_Pack003"), MEGame.LE3);
        Assert.IsNull(MorphTextureCache.ResolvePath(outside));
        Assert.IsNull(MorphTextureCache.ResolvePath(official));
        using var target = MEPackageHandler.CreateMemoryEmptyPackage(folder.Target, MEGame.LE3);
        string standard = MorphTextureCache.ResolvePath(target);
        File.WriteAllBytes(Path.Combine(folder.Cooked, "One.tfc"), Guid.NewGuid().ToByteArray());
        File.WriteAllBytes(Path.Combine(folder.Cooked, "Two.tfc"), Guid.NewGuid().ToByteArray());
        Assert.ThrowsExactly<InvalidDataException>(() => MorphTextureCache.ResolvePath(target));
        File.WriteAllBytes(standard, Guid.NewGuid().ToByteArray());
        Assert.AreEqual(standard, MorphTextureCache.ResolvePath(target));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FailedRelinkRestoresTheDraftAndCache(bool existing)
    {
        using var folder = new TestDlc();
        using var destination = MEPackageHandler.CreateMemoryEmptyPackage(folder.Target, MEGame.LE3);
        using var library = MEPackageHandler.OpenMEPackage(TurianFemaleMorph.LibraryPath, forceLoadFromDisk: true);
        var texture = library.FindExport("LEX_TurianFemale.TUF_HED_PROa_Eye_Diff");
        var original = texture.Data;
        var path = MorphTextureCache.ResolvePath(destination);
        if (existing)
        {
            File.WriteAllBytes(path, [1, 2, 3]);
            Assert.ThrowsExactly<InvalidDataException>(() =>
                MorphTextureCache.Import(destination, [texture], () => throw new InvalidOperationException("Unexpected import")));
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        }
        byte[] prefix = [.. Guid.NewGuid().ToByteArray(), 1, 2, 3];
        if (existing) File.WriteAllBytes(path, prefix);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            MorphTextureCache.Import(destination, [texture], () => throw new InvalidOperationException("Relink failed")));
        CollectionAssert.AreEqual(original, texture.Data);
        if (existing) CollectionAssert.AreEqual(prefix, File.ReadAllBytes(path));
        else Assert.IsFalse(File.Exists(path));
    }

    private sealed class TestDlc : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("MorphCache");
        public string Source => Path.Combine(root.FullName, "Source.pcc");
        public string Cooked => Path.Combine(root.FullName, "DLC_MOD_Test", "CookedPCConsole");
        public string Target => Path.Combine(Cooked, "Subfolder", "Target.pcc");
        public TestDlc() => Directory.CreateDirectory(Path.GetDirectoryName(Target));
        public void Dispose() => root.Delete(true);
    }
}
