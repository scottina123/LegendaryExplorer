using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Texture2D = LegendaryExplorerCore.Unreal.Classes.Texture2D;

namespace LegendaryExplorer.Tests.Tools.PackageEditor;

[TestClass]
public class VorchaMorphTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    [DataRow(MEGame.LE1, "EYE_Tint", "TUR_HED_Tatt_01", 6)]
    [DataRow(MEGame.LE2, "EYE_Tint_Iris", "Tattoo_Chooser", 8)]
    [DataRow(MEGame.LE3, "EYE_Tint", "Tattoo_Chooser", 7)]
    public async Task ProfilesUseTheMatchingShaderAndAllTargets(MEGame game, string eye, string stripe, int count)
    {
        var catalog = await BioMorphRandomizationCatalog.GetCatalogAsync(game, BioMorphSpecies.Vorcha);
        Assert.IsNull(catalog.Error);
        var materials = catalog.Faces.Where(f => f.ColorOverrides.Count > 0).ToArray();
        Assert.IsTrue(materials.Length >= 2);
        foreach (var face in materials)
        {
            Assert.HasCount(count, face.ColorOverrides);
            Assert.IsTrue(face.ColorOverrides.ContainsKey("SkinTone") && face.ColorOverrides.ContainsKey(eye));
            Assert.AreEqual(game == MEGame.LE2, face.ColorOverrides.ContainsKey("EYE_Glow"));
            var mask = face.ColorOverrides[stripe];
            Assert.IsTrue(new[] { mask.R, mask.G, mask.B }.Count(x => x != 0) <= 1);
        }

        using var library = MEPackageHandler.OpenMEPackage(VorchaMorph.LibraryPath, forceLoadFromDisk: true);
        var set = library.Exports.Single(e => e.ClassName == "MorphTargetSet");
        var head = library.GetUExport(set.GetProperty<ObjectProperty>("BaseSkelMesh").Value);
        Assert.IsTrue(VorchaMorph.IsHead(head));
        var sizes = ObjectBinary.From<SkeletalMesh>(head).LODModels.Select(l => l.VertexBufferGPUSkin.VertexData.Length).ToArray();
        CollectionAssert.AreEqual(new[] { 3142, 3142, 718 }, sizes);
        var targets = set.GetProperty<ArrayProperty<ObjectProperty>>("Targets").Select(t => library.GetUExport(t.Value)).ToArray();
        Assert.HasCount(17, targets);
        var sculpts = catalog.Faces.Where(f => f.Features.Count > 0).ToArray();
        Assert.HasCount(6, sculpts);
        foreach (var target in targets)
        {
            Assert.IsTrue(sculpts.All(f => f.Features.ContainsKey(target.ObjectName.Name)));
            var lods = ObjectBinary.From<MorphTarget>(target).MorphLODModels;
            Assert.HasCount(sizes.Length, lods);
            for (int i = 0; i < sizes.Length; i++)
            {
                Assert.AreEqual(sizes[i], lods[i].NumBaseMeshVerts);
                Assert.IsTrue(lods[i].Vertices.Length > 0 && lods[i].Vertices.All(v =>
                    v.SourceIdx < sizes[i] && v.PositionDelta.Length() is > 0 and < 2.5f));
            }
        }
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(4)]
    public void LegacyOmegaFacesKeepTheSculptAndMatchTheMeshLods(int buffers)
    {
        using var draft = new MorphDraft(MEGame.LE1, null, default, BioMorphSpecies.Vorcha);
        var head = draft.Package.GetUExport(draft.Face.GetProperty<ObjectProperty>("m_oBaseHead").Value);
        var neutral = ObjectBinary.From<BioMorphFace>(draft.Face).LODs;
        var legacy = Enumerable.Repeat(neutral[1], buffers).ToArray();
        legacy[0] = neutral[0].Select(p => p + Vector3.UnitY).ToArray();
        var matched = VorchaMorph.MatchLods(head, legacy);
        Assert.HasCount(3, matched);
        CollectionAssert.AreEqual(legacy[0], matched[0]);
        for (int i = 1; i < neutral.Length; i++)
        {
            Assert.HasCount(neutral[i].Length, matched[i]);
            Assert.IsTrue(matched[i].Zip(neutral[i]).All(p => Vector3.Distance(p.First, p.Second + Vector3.UnitY) < .0001f));
        }
        Assert.AreSame(matched, VorchaMorph.MatchLods(head, matched));
    }

    [TestMethod]
    public void LE1ImportsGetDistinctHeadsAndReuseExistingDlcCache()
    {
        var root = Directory.CreateTempSubdirectory("VorchaMorph");
        try
        {
            string cooked = Directory.CreateDirectory(Path.Combine(root.FullName, "DLC_MOD_Vorcha", "CookedPCConsole")).FullName;
            string path = Path.Combine(cooked, "Test.pcc");
            string cache = Path.Combine(cooked, "Textures_Existing.tfc");
            byte[] prefix = Guid.NewGuid().ToByteArray().Concat(new byte[] { 10, 20, 30 }).ToArray();
            File.WriteAllBytes(cache, prefix);
            using var package = MEPackageHandler.CreateMemoryEmptyPackage(path, MEGame.LE1);
            using var draft = new MorphDraft(MEGame.LE1, null, default, BioMorphSpecies.Vorcha);
            draft.Import(package, null, "First");
            long size = new FileInfo(cache).Length;
            Assert.IsTrue(size > prefix.Length);
            draft.Import(package, null, "Second");
            Assert.AreEqual(size, new FileInfo(cache).Length);
            Assert.HasCount(1, Directory.GetFiles(cooked, "*.tfc"));
            CollectionAssert.AreEqual(prefix, File.ReadAllBytes(cache)[..prefix.Length]);

            using var saved = package.SaveToStream(true);
            saved.Position = 0;
            using var reopened = MEPackageHandler.OpenMEPackageFromStream(saved, path);
            ExportEntry Head(string name) => reopened.GetUExport(reopened.FindExport(name).GetProperty<ObjectProperty>("m_oBaseHead").Value);
            var first = Head("First");
            Assert.AreNotEqual(first.ObjectName, Head("Second").ObjectName);
            Assert.IsTrue(VorchaMorph.IsHead(first));
            Assert.IsFalse(reopened.Exports.Any(e => e.ClassName is "MorphTarget" or "MorphTargetSet"));
            var materials = ObjectBinary.From<SkeletalMesh>(first).Materials;
            Assert.HasCount(2, materials);
            foreach (var material in materials.Select(i => reopened.GetUExport(i)))
            {
                foreach (var param in material.GetProperty<ArrayProperty<StructProperty>>("TextureParameterValues"))
                {
                    var texture = reopened.GetUExport(param.GetProp<ObjectProperty>("ParameterValue").Value);
                    var original = draft.Package.FindExport(texture.InstancedFullPath);
                    Assert.IsTrue(new Texture2D(original).Mips.All(m => m.IsPackageStored && m.uncompressedSize > 0));
                    Assert.AreEqual(Texture2D.GetTextureCRC(original), Texture2D.GetTextureCRC(texture, [cache]));
                }
            }
        }
        finally
        {
            root.Delete(true);
        }
    }
}
