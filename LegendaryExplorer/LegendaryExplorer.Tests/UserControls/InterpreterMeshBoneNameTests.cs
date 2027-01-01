using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class InterpreterMeshBoneNameTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void SkeletalMeshSocketBoneNameShowsOnlyMeshBones()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SocketBonePicker.pcc", MEGame.LE3);
        package.FindNameOrAdd("UnrelatedPackageName");
        package.FindNameOrAdd("AnotherRandomName");

        ExportEntry meshExport = CreateSkeletalMeshExport(package, "HeroMesh", "Root", "Spine", "RightHand");
        ExportEntry socketExport = CreateSocketExport(package, meshExport, "WeaponSocket", "RightHand");

        var root = new UPropertyTreeViewEntry { AttachedExport = socketExport };
        var socketNameNode = InterpreterExportLoader.GenerateUPropertyTreeViewEntry(
            new NameProperty("WeaponSocket", "SocketName"), root, socketExport);
        var boneNameNode = InterpreterExportLoader.GenerateUPropertyTreeViewEntry(
            new NameProperty("RightHand", "BoneName"), root, socketExport);
        root.ChildrenProperties.Add(socketNameNode);
        root.ChildrenProperties.Add(boneNameNode);

        InterpreterExportLoader.ApplyMeshBoneNameChoices(root, socketExport);

        Assert.IsTrue(boneNameNode.ShowMeshBoneNamePicker);
        Assert.IsFalse(boneNameNode.ShowStandardNamePicker);
        CollectionAssert.AreEqual(
            new[] { new NameReference("Root"), new NameReference("Spine"), new NameReference("RightHand") },
            boneNameNode.InlineMeshBoneNameChoices.ToArray());
        Assert.IsFalse(boneNameNode.InlineMeshBoneNameChoices.Any(name => name.Name == "UnrelatedPackageName"));
        Assert.AreEqual(new NameReference("RightHand"), boneNameNode.SelectedMeshBoneName);
        Assert.IsFalse(boneNameNode.ShowMeshBonePlaceholder);

        // SocketName must remain a standard name picker, not restricted to mesh bones.
        Assert.IsFalse(socketNameNode.ShowMeshBoneNamePicker);
        Assert.IsTrue(socketNameNode.ShowStandardNamePicker);
    }

    [TestMethod]
    public void SocketReferencedViaMeshSocketsArrayResolvesOwnerEvenWithoutParentLink()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("NonChildSocket.pcc", MEGame.LE3);
        ExportEntry meshExport = CreateSkeletalMeshExport(package, "HeroMesh", "Pelvis", "Head");
        ExportEntry socketExport = CreateSocketExport(package, parent: null, "HatSocket", "Head");
        meshExport.WriteProperty(new ArrayProperty<ObjectProperty>([new ObjectProperty(socketExport)], "Sockets"));

        Assert.AreSame(meshExport, SkeletalMeshBoneHelper.TryFindOwningSkeletalMesh(socketExport));

        var root = new UPropertyTreeViewEntry { AttachedExport = socketExport };
        var boneNode = InterpreterExportLoader.GenerateUPropertyTreeViewEntry(
            new NameProperty("Head", "BoneName"), root, socketExport);
        root.ChildrenProperties.Add(boneNode);

        InterpreterExportLoader.ApplyMeshBoneNameChoices(root, socketExport);

        Assert.IsTrue(boneNode.ShowMeshBoneNamePicker);
        CollectionAssert.AreEqual(
            new[] { new NameReference("Pelvis"), new NameReference("Head") },
            boneNode.InlineMeshBoneNameChoices.ToArray());
    }

    [TestMethod]
    public void MissingBoneNameIsPreservedAndArbitraryNamesAreRejected()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InvalidBonePreserved.pcc", MEGame.LE3);
        package.FindNameOrAdd("UnrelatedName");
        ExportEntry meshExport = CreateSkeletalMeshExport(package, "HeroMesh", "Root", "LeftHand");
        ExportEntry socketExport = CreateSocketExport(package, meshExport, "ShieldSocket", "MissingBone");

        var root = new UPropertyTreeViewEntry { AttachedExport = socketExport };
        var boneNode = InterpreterExportLoader.GenerateUPropertyTreeViewEntry(
            new NameProperty("MissingBone", "BoneName"), root, socketExport);
        root.ChildrenProperties.Add(boneNode);

        InterpreterExportLoader.ApplyMeshBoneNameChoices(root, socketExport);

        Assert.IsTrue(boneNode.ShowMeshBoneNamePicker);
        Assert.IsNull(boneNode.SelectedMeshBoneName);
        Assert.IsTrue(boneNode.ShowMeshBonePlaceholder);
        Assert.AreEqual(new NameReference("MissingBone"), ((NameProperty)boneNode.Property).Value);

        // Selecting a name that is not on the mesh fails and leaves the property unchanged.
        Assert.IsFalse(boneNode.SelectMeshBoneName(new NameReference("UnrelatedName")));
        Assert.AreEqual(new NameReference("MissingBone"), ((NameProperty)boneNode.Property).Value);

        // Selecting a valid mesh bone and committing updates the property.
        Assert.IsTrue(boneNode.SelectMeshBoneName(new NameReference("LeftHand")));
        Assert.IsTrue(boneNode.CommitInlineNameEdit());
        Assert.AreEqual(new NameReference("LeftHand"), ((NameProperty)boneNode.Property).Value);
        Assert.AreEqual(new NameReference("LeftHand"), boneNode.SelectedMeshBoneName);
        Assert.IsFalse(boneNode.ShowMeshBonePlaceholder);
    }

    [TestMethod]
    public void PhysicsAssetBodySetupAndMeshBoneArraysUseMeshBonePicker()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("PhysicsAndMeshBones.pcc", MEGame.LE3);
        ExportEntry meshExport = CreateSkeletalMeshExport(package, "HeroMesh", "Root", "Chest", "Neck");

        // SkeletalMesh.PerPolyCollisionBones array element
        var meshRoot = new UPropertyTreeViewEntry { AttachedExport = meshExport };
        var perPolyArray = new ArrayProperty<NameProperty>([new NameProperty("Chest")], "PerPolyCollisionBones");
        var perPolyNode = InterpreterExportLoader.GenerateUPropertyTreeViewEntry(perPolyArray, meshRoot, meshExport);
        var arrayItemNode = InterpreterExportLoader.GenerateUPropertyTreeViewEntry(perPolyArray[0], perPolyNode, meshExport);
        perPolyNode.ChildrenProperties.Add(arrayItemNode);
        meshRoot.ChildrenProperties.Add(perPolyNode);
        InterpreterExportLoader.ApplyMeshBoneNameChoices(meshRoot, meshExport);

        Assert.IsTrue(arrayItemNode.ShowMeshBoneNamePicker);
        Assert.IsFalse(arrayItemNode.ShowStandardNamePicker);
        CollectionAssert.AreEqual(
            new[] { new NameReference("Root"), new NameReference("Chest"), new NameReference("Neck") },
            arrayItemNode.InlineMeshBoneNameChoices.ToArray());

        // RB_BodySetup inside a PhysicsAsset pointing to DefaultSkelMesh
        ExportEntry physicsAsset = package.CreateExport("HeroPhys", "PhysicsAsset", indexed: false);
        physicsAsset.WriteProperty(new ObjectProperty(meshExport, "DefaultSkelMesh"));
        ExportEntry bodySetup = package.CreateExport("RB_BodySetup", "RB_BodySetup", parent: physicsAsset);

        var bodyRoot = new UPropertyTreeViewEntry { AttachedExport = bodySetup };
        var bodyBoneNode = InterpreterExportLoader.GenerateUPropertyTreeViewEntry(
            new NameProperty("Neck", "BoneName"), bodyRoot, bodySetup);
        bodyRoot.ChildrenProperties.Add(bodyBoneNode);
        InterpreterExportLoader.ApplyMeshBoneNameChoices(bodyRoot, bodySetup);

        Assert.IsTrue(bodyBoneNode.ShowMeshBoneNamePicker);
        CollectionAssert.AreEqual(
            new[] { new NameReference("Root"), new NameReference("Chest"), new NameReference("Neck") },
            bodyBoneNode.InlineMeshBoneNameChoices.ToArray());
    }

    private static ExportEntry CreateSkeletalMeshExport(IMEPackage package, string name, params string[] boneNames)
    {
        ExportEntry export = package.CreateExport(name, "SkeletalMesh", indexed: false);
        var skm = SkeletalMesh.Create();
        skm.RefSkeleton = boneNames.Select((bone, i) => new MeshBone
        {
            Name = new NameReference(bone),
            Orientation = Quaternion.Identity,
            Position = new Vector3(i * 10f, 0, 0),
            ParentIndex = i == 0 ? 0 : i - 1
        }).ToArray();
        skm.NameIndexMap = [];
        for (int i = 0; i < skm.RefSkeleton.Length; i++)
        {
            skm.NameIndexMap[skm.RefSkeleton[i].Name] = i;
        }
        export.WriteBinary(skm);
        return export;
    }

    private static ExportEntry CreateSocketExport(IMEPackage package, IEntry parent, string socketName, string boneName)
    {
        ExportEntry socket = package.CreateExport("SkeletalMeshSocket", "SkeletalMeshSocket", parent: parent);
        socket.WriteProperties(new PropertyCollection
        {
            new NameProperty(socketName, "SocketName"),
            new NameProperty(boneName, "BoneName")
        });
        return socket;
    }
}
