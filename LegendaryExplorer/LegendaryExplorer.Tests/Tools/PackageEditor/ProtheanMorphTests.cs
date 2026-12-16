using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Color = System.Windows.Media.Color;
using Texture2D = LegendaryExplorerCore.Unreal.Classes.Texture2D;

namespace LegendaryExplorer.Tests.Tools.PackageEditor;

[TestClass]
public class ProtheanMorphTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void TargetsMatchJaviksHeadAndFacialSkeletonAcrossAllLods()
    {
        using var library = MEPackageHandler.OpenMEPackage(ProtheanMorph.LibraryPath, forceLoadFromDisk: true);
        var set = library.Exports.Single(e => e.ClassName == "MorphTargetSet");
        var head = library.GetUExport(set.GetProperty<ObjectProperty>("BaseSkelMesh").Value);
        Assert.IsTrue(ProtheanMorph.IsHead(head));
        var mesh = ObjectBinary.From<SkeletalMesh>(head);
        var sizes = mesh.LODModels.Select(l => l.VertexBufferGPUSkin.VertexData.Length).ToArray();
        CollectionAssert.AreEqual(new[] { 4336, 2035, 722 }, sizes);
        var targets = set.GetProperty<ArrayProperty<ObjectProperty>>("Targets").Select(t => library.GetUExport(t.Value)).ToArray();
        Assert.HasCount(37, targets);
        Assert.IsTrue(targets.Any(t => t.ObjectName.Name == "eyes_OuterSpacing"));
        Assert.IsTrue(targets.Any(t => t.ObjectName.Name == "crest_Length"));
        foreach (var entry in targets)
        {
            var target = ObjectBinary.From<MorphTarget>(entry);
            Assert.HasCount(3, target.MorphLODModels);
            for (int i = 0; i < sizes.Length; i++)
            {
                var lod = target.MorphLODModels[i];
                Assert.AreEqual(sizes[i], lod.NumBaseMeshVerts);
                Assert.IsTrue(lod.Vertices.Length > 0 && lod.Vertices.All(v =>
                    v.SourceIdx < sizes[i] && v.PositionDelta.Length() is > 0 and < 3), entry.ObjectName.Name);
            }
            Assert.IsTrue(target.BoneOffsets.All(b => mesh.RefSkeleton.Skip(10).Any(bone => bone.Name == b.Bone)));
        }
        foreach (var asset in library.Exports.Where(e => e.ClassName == "Texture2D"))
        {
            Assert.IsNull(asset.GetProperty<NameProperty>("TextureFileCacheName"));
            Assert.IsTrue(new Texture2D(asset).Mips.All(m => m.IsPackageStored && m.uncompressedSize > 0));
        }
    }

    [TestMethod]
    [DataRow(MEGame.LE1)]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void MaterialSlotsResolveAndTintedImportsReuseTheDlcCache(MEGame game)
    {
        using var draft = new MorphDraft(game, null, default, BioMorphSpecies.Prothean);
        var package = draft.Package;
        var skin = new MorphSkin(Color.FromRgb(170, 76, 128), "Bands", Color.FromRgb(10, 20, 30));
        var custom = skin.GetOrCreate(package, null);
        Assert.AreEqual(custom.UIndex, skin.GetOrCreate(package, null).UIndex);
        Assert.AreEqual(skin, MorphSkin.Parse(custom.MemoryFullPath));
        var overrides = package.GetUExport(draft.Face.GetProperty<ObjectProperty>("m_oMaterialOverrides").Value);
        var textures = overrides.GetProperty<ArrayProperty<StructProperty>>("m_aTextureOverrides");
        var diffuse = textures.Single();
        Assert.AreEqual(MorphSkin.DiffuseParameter(game), diffuse.GetProp<NameProperty>("nName").Value.Name);
        diffuse.GetProp<ObjectProperty>("m_pTexture").Value = custom.UIndex;
        overrides.WriteProperty(textures);

        var temp = Directory.CreateTempSubdirectory("ProtheanMorph");
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(temp.FullName, "DLC_MOD_Prothean", "CookedPCConsole"));
            var path = Path.Combine(dir.FullName, "Face.pcc");
            using var destination = MEPackageHandler.CreateMemoryEmptyPackage(path, game);
            var cache = Path.Combine(dir.FullName, "Textures_Existing.tfc");
            byte[] prefix = Guid.NewGuid().ToByteArray().Concat(new byte[] { 8, 4, 2, 1 }).ToArray();
            File.WriteAllBytes(cache, prefix);
            draft.Import(destination, null, "First");
            long length = new FileInfo(cache).Length;
            Assert.IsTrue(length > prefix.Length);
            draft.Import(destination, null, "Second");
            Assert.AreEqual(length, new FileInfo(cache).Length);
            Assert.HasCount(1, dir.GetFiles("*.tfc"));
            using (var reader = new BinaryReader(File.OpenRead(cache)))
                CollectionAssert.AreEqual(prefix, reader.ReadBytes(prefix.Length));
            using var stream = destination.SaveToStream(true);
            stream.Position = 0;
            using var saved = MEPackageHandler.OpenMEPackageFromStream(stream, path);
            ExportEntry Head(string name) => saved.GetUExport(saved.FindExport(name).GetProperty<ObjectProperty>("m_oBaseHead").Value);
            var head = Head("First");
            Assert.AreNotEqual(head.ObjectName, Head("Second").ObjectName);
            Assert.IsTrue(ProtheanMorph.IsHead(head));
            var mesh = ObjectBinary.From<SkeletalMesh>(head);
            Assert.HasCount(2, mesh.Materials);
            foreach (int id in mesh.Materials)
            {
                var material = saved.GetUExport(id);
                foreach (var param in material.GetProperty<ArrayProperty<StructProperty>>("TextureParameterValues"))
                {
                    var texture = saved.GetUExport(param.GetProp<ObjectProperty>("ParameterValue").Value);
                    Assert.AreEqual("LEX_Prothean", texture.ParentInstancedFullPath);
                    Assert.AreEqual("Textures_Existing", texture.GetProperty<NameProperty>("TextureFileCacheName").Value.Name);
                    if (texture.ObjectName.Name.Contains("Norm"))
                        Assert.AreEqual(game == MEGame.LE3 ? "PF_DXT1" : "PF_BC5", new Texture2D(texture).TextureFormat);
                }
            }
            Assert.IsNull(saved.FindExport(ProtheanMorph.Mask));
            Assert.IsFalse(saved.Exports.Any(e => e.ClassName is "MorphTarget" or "MorphTargetSet"));
            var baked = saved.FindExport(skin.Path);
            Assert.AreEqual("Textures_Existing", baked.GetProperty<NameProperty>("TextureFileCacheName").Value.Name);
            Assert.AreEqual(Texture2D.GetTextureCRC(custom), Texture2D.GetTextureCRC(baked, [cache]));
        }
        finally
        {
            temp.Delete(true);
        }
    }
}
