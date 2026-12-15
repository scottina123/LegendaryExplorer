using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BioMorphFace = LegendaryExplorerCore.Unreal.BinaryConverters.BioMorphFace;

namespace LegendaryExplorer.Tests.Tools.PackageEditor;

[TestClass]
public class DrellMorphTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void LibraryMatchesThaneAndCarriesCompleteTexturesAndFittedTargets()
    {
        using var library = MEPackageHandler.OpenMEPackage(DrellMorph.LibraryPath, forceLoadFromDisk: true);
        var set = library.Exports.Single(e => e.ClassName == "MorphTargetSet");
        var head = library.GetUExport(set.GetProperty<ObjectProperty>("BaseSkelMesh").Value);
        var mesh = ObjectBinary.From<SkeletalMesh>(head);
        Assert.IsTrue(DrellMorph.IsHead(head));
        Assert.AreEqual(DrellMorph.LibraryHead, head.ObjectName.Name);
        Assert.HasCount(4, mesh.LODModels);
        Assert.IsTrue(mesh.LODModels.All(l => l.VertexBufferGPUSkin.VertexData.Length == 3481));
        var targets = set.GetProperty<ArrayProperty<ObjectProperty>>("Targets");
        Assert.HasCount(32, targets);
        foreach (var reference in targets)
        {
            var target = ObjectBinary.From<MorphTarget>(library.GetUExport(reference.Value));
            Assert.HasCount(4, target.MorphLODModels);
            Assert.IsTrue(target.MorphLODModels.All(l => l.NumBaseMeshVerts == 3481 && l.Vertices.Length > 0
                && l.Vertices.All(v => v.SourceIdx < 3481 && v.PositionDelta.Length() < 2)));
            Assert.IsTrue(target.BoneOffsets.All(b => mesh.RefSkeleton.Any(bone => bone.Name == b.Bone)));
        }

        Assert.AreEqual(3190220869u, Texture2D.GetTextureCRC(library.FindExport("LEX_Drell.DRL_Eye_Diff")));
        Assert.AreEqual(5, DrellMorph.Tones.Select(t => Texture2D.GetTextureCRC(library.FindExport(DrellMorph.SkinPath(t)))).Distinct().Count());
        foreach (var asset in library.Exports.Where(e => e.ClassName == "Texture2D"))
        {
            Assert.IsNull(asset.GetProperty<NameProperty>("TextureFileCacheName"));
            var texture = new Texture2D(asset);
            Assert.IsTrue(texture.Mips.All(m => m.IsPackageStored && m.uncompressedSize > 0));
            Assert.IsTrue(texture.TryGetEncodedMips(out _, out _));
        }
    }

    [TestMethod]
    [DataRow(MEGame.LE1)]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void DrellImportsUseNativeMaterialsDistinctHeadsAndOneSharedCache(MEGame game)
    {
        var root = Directory.CreateTempSubdirectory("DrellMorph");
        try
        {
            string cooked = Path.Combine(root.FullName, "DLC_MOD_Drell", "CookedPCConsole");
            Directory.CreateDirectory(cooked);
            string path = Path.Combine(cooked, "Test.pcc");
            using var package = MEPackageHandler.CreateMemoryEmptyPackage(path, game);
            using var draft = new MorphDraft(game, null, default, BioMorphSpecies.Drell);
            string cache = Path.Combine(cooked, "Textures_DLC_MOD_Drell.tfc");
            Assert.IsFalse(File.Exists(cache));
            var first = draft.Import(package, null, "First");
            long size = new FileInfo(cache).Length;
            var second = draft.Import(package, null, "Second");
            Assert.AreEqual(size, new FileInfo(cache).Length);
            Assert.HasCount(1, Directory.GetFiles(cooked, "*.tfc"));
            using var saved = package.SaveToStream(true);
            saved.Position = 0;
            using var reopened = MEPackageHandler.OpenMEPackageFromStream(saved, path);
            ExportEntry Head(ExportEntry face) => reopened.GetUExport(reopened.GetUExport(face.UIndex)
                .GetProperty<ObjectProperty>("m_oBaseHead").Value);
            var head = Head(first);
            Assert.IsTrue(DrellMorph.IsHead(head));
            Assert.AreNotEqual(head.ObjectName, Head(second).ObjectName);
            StringAssert.StartsWith(head.ObjectName.Name, "DRL_HED_LEX_First_");
            Assert.AreEqual(BioMorphSpecies.Drell, head.ObjectName.Name.GetBioMorphSpecies());
            var mesh = ObjectBinary.From<SkeletalMesh>(head);
            Assert.HasCount(2, mesh.Materials);
            Assert.HasCount(4, ObjectBinary.From<BioMorphFace>(reopened.GetUExport(first.UIndex)).LODs);
            var face = reopened.GetUExport(mesh.Materials[0]);
            var textures = face.GetProperty<ArrayProperty<StructProperty>>("TextureParameterValues")
                .ToDictionary(p => p.GetProp<NameProperty>("ParameterName").Value.Name,
                    p => reopened.GetUExport(p.GetProp<ObjectProperty>("ParameterValue").Value));
            Assert.AreEqual(DrellMorph.SkinPath("Green"), textures[DrellMorph.DiffuseParameter(game)].InstancedFullPath);
            Assert.AreEqual(game == MEGame.LE3 ? "PF_DXT1" : "PF_BC5",
                new Texture2D(textures[game == MEGame.LE1 ? "Wrex_Norm" : "Normal"]).TextureFormat);
            foreach (string tone in DrellMorph.Tones)
            {
                var texture = reopened.FindExport(DrellMorph.SkinPath(tone));
                Assert.IsTrue(textures.ContainsValue(texture));
                Assert.AreEqual("Textures_DLC_MOD_Drell", texture.GetProperty<NameProperty>("TextureFileCacheName").Value.Name);
                Assert.AreEqual(6, new Texture2D(texture).Mips.Count(m => m.IsPackageStored));
                Assert.AreEqual(Texture2D.GetTextureCRC(draft.Package.FindExport(texture.InstancedFullPath)),
                    Texture2D.GetTextureCRC(texture, [cache]));
            }
        }
        finally
        {
            root.Delete(true);
        }
    }
}