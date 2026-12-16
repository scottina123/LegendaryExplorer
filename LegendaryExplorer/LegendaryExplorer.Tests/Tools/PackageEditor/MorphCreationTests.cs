using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.PackageEditor;

[TestClass]
public class MorphCreationTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    [DataRow(MEGame.LE1, "HMF_Blank_World_LOD0")]
    [DataRow(MEGame.LE2, "HMF_Blank_World_LOD0")]
    [DataRow(MEGame.LE3, "HMF_HED_PROBase_MDL")]
    public void CatalogUsesNeutralHeadsAndClassifiesMeshesByObjectName(MEGame game, string female)
    {
        var db = new AssetDB { Game = game };
        void Add(string name, string package, bool skeletal = true)
        {
            var mesh = new MeshRecord(name, skeletal, false, 42) { InstancedFullPath = $"{package}.{name}" };
            mesh.Usages.Add(new MeshUsage(1, 10, false));
            db.Meshes.Add(mesh);
        }
        string[] heads = ["HMM_HED_PROAverage_MDL", female, "ASA_HED_PROBASE_MDL", "SAL_HED_PROBASE_MDL",
            "TUR_HED_PROBase_MDL", "KRO_HED_PROBase_MDL", "BAT_HED_PROBase_MDL"];
        foreach (string name in heads) Add(name, $"BIOG_{name[..3]}_HED_PROMorph_R");
        if (game != MEGame.LE1) Add("ALN_HED_PROBase_MDL", "BIOG_ALN_HED_PROMorph_R");
        Add("ASA_HED_PROBASE_MDL", "BIOG_ASA_HED_PROLiara_R");
        Add("HMM_HAT_Cap_MDL", "BIOG_HMM_HIR_PRO_R.Hat_Cap");
        Add("HMM_HAT_Cap_MDL", "Hat_Cap");
        db.Meshes.Last().Usages = [new MeshUsage(2, 3, false)];
        Add("HMF_HAIR_Custom", "Mod");
        Add("HMF_HIR_Static", "Prop", false);
        var catalog = new MorphCatalog(db, new Dictionary<int, string> { [1] = "Source.pcc", [2] = "BIOG_HMM_HIR_PRO_R.pcc" });

        Assert.HasCount(game == MEGame.LE1 ? 7 : 8, catalog.Heads);
        Assert.HasCount(11, catalog.Species.ToArray());
        Assert.IsTrue(catalog.Species.Contains(BioMorphSpecies.Prothean));
        Assert.AreEqual(BioMorphSpecies.Prothean, "PRN_HED_PRO_MDL".GetBioMorphSpecies());
        Assert.IsTrue(catalog.Species.Contains(BioMorphSpecies.Vorcha));
        Assert.AreEqual(BioMorphSpecies.Vorcha, "aln_hed_LEX_Import_MDL".GetBioMorphSpecies());
        Assert.IsTrue(catalog.Species.Contains(BioMorphSpecies.Drell));
        Assert.AreEqual(BioMorphSpecies.Drell, "DRL_HED_LEX_Base_MDL".GetBioMorphSpecies());
        CollectionAssert.AreEqual(new[] { BioMorphSpecies.Turian, BioMorphSpecies.TurianFemale },
            catalog.Species.SkipWhile(s => s != BioMorphSpecies.Turian).Take(2).ToArray());
        Assert.AreEqual(BioMorphSpecies.TurianFemale, "TUF_HED_PROBase_MDL".GetBioMorphSpecies());
        foreach (var (species, head) in catalog.Heads)
        {
            Assert.IsTrue(head.Matches(species));
            StringAssert.Contains(head.Path, "_HED_PROMorph");
        }
        Assert.AreEqual(female, catalog.Heads[BioMorphSpecies.HumanFemale].Name);
        Assert.AreEqual("HMF_HAIR_Custom", catalog.Meshes.Single(m => m.IsHair).Name);
        Assert.AreEqual("HMM_HAT_Cap_MDL", catalog.Meshes.Single(m => m.IsGear).Name);
    }

    [TestMethod]
    [DataRow(MEGame.LE1)]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void DraftIsIsolatedAndImportsOnlyTheChosenDependencies(MEGame game)
    {
        string path = Path.Combine(Path.GetTempPath(), $"MorphSource_{Guid.NewGuid():N}.pcc");
        try
        {
            using var target = MEPackageHandler.CreateMemoryEmptyPackage("Destination.pcc", game);
            var parent = target.CreatePackageExport("Faces");
            var original = target.CreateExport("Existing", "BioMorphFace", indexed: false);
            var originalBytes = original.Data.ToArray();
            using var source = MEPackageHandler.CreateMemoryEmptyPackage(path, game);
            var outer = source.CreatePackageExport("BIOG_HMM_HED_PROMorph");
            var material = source.CreateExport("FaceMaterial", "MaterialInstanceConstant", outer, indexed: false);
            material.WriteBinary(MaterialInstance.Create());
            var mesh = SkeletalMesh.Create();
            mesh.Materials = [material.UIndex];
            mesh.RefSkeleton =
            [
                new MeshBone { Name = "Head" }, new MeshBone { Name = "headBase", Position = Vector3.UnitX },
                new MeshBone { Name = "brow_Left", ParentIndex = 1, Position = Vector3.UnitY },
                new MeshBone { Name = "spine" }
            ];
            mesh.LODModels = [Lod(Vector3.UnitX), Lod(Vector3.UnitY), Lod(Vector3.UnitZ)];
            var head = source.CreateExport("HMM_HED_PROAverage_MDL", "SkeletalMesh", outer, indexed: false);
            head.WriteBinary(mesh);
            using (var stream = source.SaveToStream(false)) File.WriteAllBytes(path, stream.ToArray());

            var entry = new MorphMesh(head.ObjectName.Name, head.InstancedFullPath, [new(path, head.UIndex, false)]);
            using var draft = new MorphDraft(game, entry, default);
            var props = draft.Face.GetProperties();
            Assert.AreEqual(0, props.GetProp<ObjectProperty>("m_oHairMesh").Value);
            Assert.IsEmpty(props.GetProp<ArrayProperty<ObjectProperty>>("m_oOtherMeshes"));
            Assert.IsEmpty(props.GetProp<ArrayProperty<StructProperty>>("m_aMorphFeatures"));
            Assert.AreEqual(game == MEGame.LE3 ? 20 : (int?)null, props.GetProp<IntProperty>("m_nInternalMorphFaceContentVersion")?.Value);
            var bones = props.GetProp<ArrayProperty<StructProperty>>("m_aFinalSkeleton");
            CollectionAssert.AreEqual(new[] { "headBase", "brow_Left" }, bones.Select(b => b.GetProp<NameProperty>("nName").Value.Name).ToArray());

            ExportEntry Attachment(string name)
            {
                var export = draft.Package.CreateExport(name, "SkeletalMesh", indexed: false);
                export.WriteBinary(SkeletalMesh.Create());
                return export;
            }

            Attachment("Discarded");
            props.AddOrReplaceProp(new ObjectProperty(Attachment("Hair"), "m_oHairMesh"));
            props.AddOrReplaceProp(new ArrayProperty<ObjectProperty>(
                new[] { new ObjectProperty(Attachment("Hat")), new ObjectProperty(Attachment("Visor")) }, "m_oOtherMeshes"));
            draft.Face.WriteProperties(props);
            Assert.ThrowsExactly<InvalidDataException>(() => draft.Import(target, null, "Existing"));
            Assert.ThrowsExactly<InvalidDataException>(() => draft.Import(target, parent, "Bad.Name"));
            Assert.AreEqual(2, target.ExportCount);
            var imported = draft.Import(target, parent, "Existing");
            Assert.AreEqual("Faces.Existing", imported.InstancedFullPath);
            CollectionAssert.AreEqual(originalBytes, original.Data);
            Assert.IsNull(target.FindExport("Discarded"));
            Assert.IsNotNull(MorphDraft.ValidateName(target, parent, "existing"));

            using var bytes = target.SaveToStream(false);
            bytes.Position = 0;
            using var reopened = MEPackageHandler.OpenMEPackageFromStream(bytes, "Roundtrip.pcc");
            var face = reopened.GetUExport(imported.UIndex);
            var saved = face.GetProperties();
            var savedHead = (ExportEntry)saved.GetProp<ObjectProperty>("m_oBaseHead").ResolveToEntry(reopened);
            var savedMaterial = reopened.GetEntry(ObjectBinary.From<SkeletalMesh>(savedHead).Materials.Single());
            Assert.AreEqual("FaceMaterial", savedMaterial.ObjectName.Name);
            Assert.AreSame(face, saved.GetProp<ObjectProperty>("m_oMaterialOverrides").ResolveToEntry(reopened).Parent);
            Assert.AreEqual("Hair", saved.GetProp<ObjectProperty>("m_oHairMesh").ResolveToEntry(reopened).ObjectName.Name);
            CollectionAssert.AreEqual(new[] { "Hat", "Visor" }, saved.GetProp<ArrayProperty<ObjectProperty>>("m_oOtherMeshes")
                .Select(item => item.ResolveToEntry(reopened).ObjectName.Name).ToArray());
            CollectionAssert.AreEqual(new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ },
                ObjectBinary.From<BioMorphFace>(face).LODs.Select(lod => lod.Single()).ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [STATestMethod]
    public void CreatorHostsEditablePreviewAndLeavesDestinationUntouchedOnCancel()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(MorphCreatorDialog).Assembly);
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("Preview.pcc", MEGame.LE3);
        var dialog = new MorphCreatorDialog(null, package, null);
        Assert.IsTrue(dialog.Editor.IsMorphDraft);
        Assert.IsTrue(dialog.Editor.ShowMorphEditorPanel);
        Assert.IsFalse(dialog.Editor.ShowMorphRegionLabels);
        Assert.IsFalse(dialog.Editor.ShowMorphSaveButtons);
        Assert.IsFalse(dialog.ImportButton.IsEnabled);
        dialog.Close();
        Assert.AreEqual(0, package.ExportCount);
        Assert.AreEqual(0, package.ImportCount);
    }

    private static StaticLODModel Lod(Vector3 position) => new()
    {
        Sections = [], IndexBuffer = [], ShadowIndices = [], ActiveBoneIndices = [], ShadowTriangleDoubleSided = [],
        Chunks = [], NumVertices = 1, Edges = [], RequiredBones = [], RawPointIndices = [],
        VertexBufferGPUSkin = new SkeletalMeshVertexBuffer { VertexData = [new GPUSkinVertex { Position = position }] }
    };
}
