using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.Meshplorer;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Gammtek;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.Meshplorer;

[TestClass]
public class MeshplorerSocketEditorTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void SocketWorldAndRelativeTransformMathRoundTripsAcrossRotatedBoneHierarchy()
    {
        var rootOrientation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f); // +90 deg Z
        var childOrientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4f); // +45 deg Y
        MeshBone[] bones =
        [
            new MeshBone { Name = "Root", Position = new Vector3(10, 20, 30), Orientation = rootOrientation, ParentIndex = 0 },
            new MeshBone { Name = "Hand", Position = new Vector3(5, -3, 8), Orientation = childOrientation, ParentIndex = 0 }
        ];

        Matrix4x4[] bindPose = SkeletalMeshSocketMath.ComputeBindPoseBoneTransforms(bones);
        Matrix4x4 handBoneToMesh = bindPose[1];

        var expectedRelLoc = new Vector3(12.5f, -4.25f, 7.75f);
        var expectedRelRot = new Rotator(
            15f.DegreesToUnrealRotationUnits(),
            (-60f).DegreesToUnrealRotationUnits(),
            30f.DegreesToUnrealRotationUnits());

        Matrix4x4 socketWorld = SkeletalMeshSocketMath.ComputeSocketUnscaledWorldMatrix(expectedRelLoc, expectedRelRot, handBoneToMesh);
        Vector3 roundTrippedLoc = SkeletalMeshSocketMath.WorldLocationToRelative(socketWorld.Translation, handBoneToMesh);
        Assert.AreEqual(expectedRelLoc.X, roundTrippedLoc.X, 0.001f);
        Assert.AreEqual(expectedRelLoc.Y, roundTrippedLoc.Y, 0.001f);
        Assert.AreEqual(expectedRelLoc.Z, roundTrippedLoc.Z, 0.001f);

        Rotator worldRot = SkeletalMeshSocketMath.RelativeRotationToWorld(expectedRelRot, handBoneToMesh);
        Rotator roundTrippedRot = SkeletalMeshSocketMath.WorldRotationToRelative(worldRot, handBoneToMesh);

        // Compare resulting rotation matrices to avoid Euler representation ambiguity.
        Matrix4x4 expectedMat = expectedRelRot.ToRotationMatrix();
        Matrix4x4 actualMat = roundTrippedRot.ToRotationMatrix();
        AssertMatrixClose(expectedMat, actualMat, 0.002f);
    }

    [STATestMethod]
    public void SocketEditorLoadsOnlyMeshBonesEditsAndPersistsSocketProperties()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SocketEditorPersistence.pcc", MEGame.LE3);
        package.FindNameOrAdd("UnrelatedPackageName");

        (ExportEntry meshExport, SkeletalMesh skm) = CreateSkeletalMesh(package, "RifleMesh", "Root", "Grip", "Muzzle");
        ExportEntry socketExport = package.CreateExport("SkeletalMeshSocket", "SkeletalMeshSocket", parent: meshExport);
        socketExport.WriteProperties(new PropertyCollection
        {
            new NameProperty("MuzzleFlash", "SocketName"),
            new NameProperty("Grip", "BoneName"),
            new NameProperty("PreservedSupermodel", "SupermodelName"),
            CommonStructs.Vector3Prop(new Vector3(1, 2, 3), "RelativeLocation"),
            CommonStructs.RotatorProp(new Rotator(0, 0, 0), "RelativeRotation")
        });
        meshExport.WriteProperty(new ArrayProperty<ObjectProperty>([new ObjectProperty(socketExport)], "Sockets"));

        using var renderer = new MeshRenderer { AllowSocketEditing = true };
        AttachMeshForSocketEditor(renderer, meshExport, skm);
        renderer.IsSocketEditorMode = true;

        Assert.IsTrue(renderer.ShowSocketEditorToggle);
        Assert.IsTrue(renderer.ShowSocketEditorPanel);
        CollectionAssert.AreEqual(
            new[] { new NameReference("Root"), new NameReference("Grip"), new NameReference("Muzzle") },
            renderer.SocketMeshBoneNames.ToArray());
        Assert.IsFalse(renderer.SocketMeshBoneNames.Any(name => name.Name == "UnrelatedPackageName"));

        Assert.HasCount(1, renderer.Sockets);
        SkeletalMeshSocketItem item = renderer.SelectedSocket;
        Assert.IsNotNull(item);
        Assert.AreEqual(new NameReference("MuzzleFlash"), item.SocketName);
        Assert.AreEqual(new NameReference("Grip"), item.BoneName);

        // Edit socket name, bone name, relative location, rotation, and scale.
        item.SocketNameText = "BarrelTip";
        Assert.IsTrue(item.ApplySocketNameText());
        item.SelectedBoneName = new NameReference("Muzzle");
        item.RelativeLocationX = 10.5f;
        item.RelativeLocationY = -2.25f;
        item.RelativeLocationZ = 4.0f;
        item.RelativeRotationYawDeg = 90f;
        item.RelativeScaleX = 1.5f;

        PropertyCollection saved = socketExport.GetProperties();
        Assert.AreEqual(new NameReference("BarrelTip"), saved.GetProp<NameProperty>("SocketName").Value);
        Assert.AreEqual(new NameReference("Muzzle"), saved.GetProp<NameProperty>("BoneName").Value);
        Assert.AreEqual(new NameReference("PreservedSupermodel"), saved.GetProp<NameProperty>("SupermodelName").Value,
            "Unrelated socket properties such as SupermodelName must be preserved.");

        Vector3 savedLoc = CommonStructs.GetVector3(saved.GetProp<StructProperty>("RelativeLocation"));
        Assert.AreEqual(10.5f, savedLoc.X, 0.001f);
        Assert.AreEqual(-2.25f, savedLoc.Y, 0.001f);
        Assert.AreEqual(4.0f, savedLoc.Z, 0.001f);

        Rotator savedRot = CommonStructs.GetRotator(saved.GetProp<StructProperty>("RelativeRotation"));
        Assert.AreEqual(90f.DegreesToUnrealRotationUnits(), savedRot.Yaw);

        Vector3 savedScale = CommonStructs.GetVector3(saved.GetProp<StructProperty>("RelativeScale"));
        Assert.AreEqual(1.5f, savedScale.X, 0.001f);
        Assert.AreEqual(1f, savedScale.Y, 0.001f);
        Assert.AreEqual(1f, savedScale.Z, 0.001f);
    }

    [STATestMethod]
    public void WidgetTargetDragUpdatesRelativeTransformAndRestoresOnCancel()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SocketWidgetDrag.pcc", MEGame.LE3);
        (ExportEntry meshExport, SkeletalMesh skm) = CreateSkeletalMesh(package, "ArmorMesh", "Root", "Shoulder");
        ExportEntry socketExport = package.CreateExport("SkeletalMeshSocket", "SkeletalMeshSocket", parent: meshExport);
        socketExport.WriteProperties(new PropertyCollection
        {
            new NameProperty("PadSocket", "SocketName"),
            new NameProperty("Shoulder", "BoneName"),
            CommonStructs.Vector3Prop(new Vector3(0, 0, 5), "RelativeLocation"),
            CommonStructs.RotatorProp(default, "RelativeRotation")
        });
        meshExport.WriteProperty(new ArrayProperty<ObjectProperty>([new ObjectProperty(socketExport)], "Sockets"));

        using var renderer = new MeshRenderer { AllowSocketEditing = true };
        AttachMeshForSocketEditor(renderer, meshExport, skm);
        renderer.IsSocketEditorMode = true;

        SkeletalMeshSocketItem item = renderer.SelectedSocket;
        ITransformWidgetTarget target = item;
        TransformSnapshot before = target.SnapshotTransform();
        Vector3 initialRelLoc = item.RelativeLocation;

        // Simulate a gizmo translation in world space and cancel it.
        target.Location = before.Location + new Vector3(0, 15, 0);
        Assert.AreNotEqual(initialRelLoc, item.RelativeLocation);

        target.RestoreTransform(before);
        Assert.AreEqual(initialRelLoc.X, item.RelativeLocation.X, 0.001f);
        Assert.AreEqual(initialRelLoc.Y, item.RelativeLocation.Y, 0.001f);
        Assert.AreEqual(initialRelLoc.Z, item.RelativeLocation.Z, 0.001f);
    }

    [STATestMethod]
    public void AddAndDeleteSocketUpdatesMeshSocketsArray()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SocketAddDelete.pcc", MEGame.LE3);
        (ExportEntry meshExport, SkeletalMesh skm) = CreateSkeletalMesh(package, "PropMesh", "Root", "Handle");

        using var renderer = new MeshRenderer { AllowSocketEditing = true };
        AttachMeshForSocketEditor(renderer, meshExport, skm);
        renderer.IsSocketEditorMode = true;

        Assert.IsEmpty(renderer.Sockets);

        SkeletalMeshSocketItem first = renderer.AddNewSocket("GripSocket", new NameReference("Handle"));
        Assert.IsNotNull(first);
        Assert.HasCount(1, renderer.Sockets);
        Assert.AreSame(first, renderer.SelectedSocket);
        Assert.AreEqual(new NameReference("GripSocket"), first.SocketName);
        Assert.AreEqual(new NameReference("Handle"), first.BoneName);

        ArrayProperty<ObjectProperty> socketsProp = meshExport.GetProperty<ArrayProperty<ObjectProperty>>("Sockets");
        Assert.IsNotNull(socketsProp);
        Assert.HasCount(1, socketsProp);
        Assert.AreEqual(first.SocketExport.UIndex, socketsProp[0].Value);

        // Adding another with the same base name generates a unique name.
        SkeletalMeshSocketItem second = renderer.AddNewSocket("GripSocket");
        Assert.IsNotNull(second);
        Assert.AreNotEqual(first.SocketName, second.SocketName);
        Assert.HasCount(2, renderer.Sockets);

        Assert.IsTrue(renderer.DeleteSocket(first));
        Assert.HasCount(1, renderer.Sockets);
        Assert.AreSame(second, renderer.SelectedSocket);

        ArrayProperty<ObjectProperty> updatedSocketsProp = meshExport.GetProperty<ArrayProperty<ObjectProperty>>("Sockets");
        Assert.IsNotNull(updatedSocketsProp);
        Assert.HasCount(1, updatedSocketsProp);
        Assert.AreEqual(second.SocketExport.UIndex, updatedSocketsProp[0].Value);
    }

    [STATestMethod]
    public void PanelGizmosAdjustLocationRotationAndScaleBySelectedAxes()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SocketPanelGizmos.pcc", MEGame.LE3);
        (ExportEntry meshExport, SkeletalMesh skm) = CreateSkeletalMesh(package, "PropMesh", "Root");
        ExportEntry socketExport = package.CreateExport("SkeletalMeshSocket", "SkeletalMeshSocket", parent: meshExport);
        socketExport.WriteProperties(new PropertyCollection
        {
            new NameProperty("GizmoSocket", "SocketName"),
            new NameProperty("Root", "BoneName"),
            CommonStructs.Vector3Prop(Vector3.Zero, "RelativeLocation"),
            CommonStructs.RotatorProp(default, "RelativeRotation")
        });
        meshExport.WriteProperty(new ArrayProperty<ObjectProperty>([new ObjectProperty(socketExport)], "Sockets"));

        using var renderer = new MeshRenderer { AllowSocketEditing = true };
        Assert.IsNotNull(renderer.FindName("SocketLocationScrubThumb"));
        Assert.IsNotNull(renderer.FindName("SocketRotationDial"));
        Assert.IsNotNull(renderer.FindName("SocketRotationDialIndicator"));
        Assert.IsNotNull(renderer.FindName("SocketScaleScrubThumb"));

        AttachMeshForSocketEditor(renderer, meshExport, skm);
        renderer.IsSocketEditorMode = true;
        SkeletalMeshSocketItem socket = renderer.SelectedSocket;

        renderer.ApplySocketLocationScrubDelta("XY", 2.5f);
        Assert.AreEqual(2.5f, socket.RelativeLocation.X, 0.001f);
        Assert.AreEqual(2.5f, socket.RelativeLocation.Y, 0.001f);
        Assert.AreEqual(0f, socket.RelativeLocation.Z, 0.001f);

        renderer.ApplySocketRotationDialDelta("Yaw", 45f);
        Assert.AreEqual(0, socket.RelativeRotation.Pitch);
        Assert.AreEqual(45f.DegreesToUnrealRotationUnits(), socket.RelativeRotation.Yaw);
        Assert.AreEqual(0, socket.RelativeRotation.Roll);

        renderer.ApplySocketScaleScrubDelta("All", 0.25f);
        Assert.AreEqual(1.25f, socket.RelativeScale.X, 0.001f);
        Assert.AreEqual(1.25f, socket.RelativeScale.Y, 0.001f);
        Assert.AreEqual(1.25f, socket.RelativeScale.Z, 0.001f);

        renderer.ApplySocketScaleScrubDelta("Z", -0.5f);
        Assert.AreEqual(1.25f, socket.RelativeScale.X, 0.001f);
        Assert.AreEqual(1.25f, socket.RelativeScale.Y, 0.001f);
        Assert.AreEqual(0.75f, socket.RelativeScale.Z, 0.001f);
    }

    [STATestMethod]
    public async Task StaticAndWeaponSkeletalAttachmentPreviewsSupportNormalAndHolsteredPoses()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SocketAttachments.pcc", MEGame.LE3);
        (ExportEntry charExport, SkeletalMesh charSkm) = CreateSkeletalMesh(package, "HMF_ARM_Miranda_MDL", "Root", "RightHand", "BackHolster");
        ExportEntry handSocket = package.CreateExport("SkeletalMeshSocket", "SkeletalMeshSocket", parent: charExport);
        handSocket.WriteProperties(new PropertyCollection
        {
            new NameProperty("WeaponHand", "SocketName"),
            new NameProperty("RightHand", "BoneName"),
            CommonStructs.Vector3Prop(Vector3.Zero, "RelativeLocation"),
            CommonStructs.RotatorProp(default, "RelativeRotation")
        });
        ExportEntry backSocket = package.CreateExport("SkeletalMeshSocket", "SkeletalMeshSocket", parent: charExport);
        backSocket.WriteProperties(new PropertyCollection
        {
            new NameProperty("WeaponBack", "SocketName"),
            new NameProperty("BackHolster", "BoneName"),
            CommonStructs.Vector3Prop(Vector3.Zero, "RelativeLocation"),
            CommonStructs.RotatorProp(default, "RelativeRotation")
        });
        charExport.WriteProperty(new ArrayProperty<ObjectProperty>(
            [new ObjectProperty(handSocket), new ObjectProperty(backSocket)], "Sockets"));

        // Create a StaticMesh prop in the same package
        ExportEntry staticProp = package.CreateExport("SM_CoffeeMug", "StaticMesh", indexed: false);
        staticProp.WriteBinary(StaticMesh.Create());

        // Create a collapsible weapon SkeletalMesh with BasePose and WPN_Collapsed animations
        (ExportEntry weaponExport, _) = CreateSkeletalMesh(package, "WPN_PSTb_MDL", "Root", "Barrel");
        ExportEntry animSet = package.CreateExport("WPN_PSTb_Main", "AnimSet", indexed: false);
        ExportEntry animSetData = package.CreateExport("WPN_PSTb_Main_BioAnimSetData", "BioAnimSetData", indexed: false);
        animSetData.WriteProperties(new PropertyCollection
        {
            new BoolProperty(false, "bAnimRotationOnly"),
            new ArrayProperty<NameProperty>([new NameProperty("Root"), new NameProperty("Barrel")], "TrackBoneNames")
        });
        ExportEntry basePoseSeq = CreateWeaponAnimSequence(package, animSetData, "BasePose", "Barrel", new Vector3(10, 0, 5));
        ExportEntry collapsedSeq = CreateWeaponAnimSequence(package, animSetData, "WPN_Collapsed", "Barrel", new Vector3(2, 0, 1));
        animSet.WriteProperty(new ArrayProperty<ObjectProperty>(
            [new ObjectProperty(basePoseSeq), new ObjectProperty(collapsedSeq)], "Sequences"));
        ExportEntry weaponSmc = package.CreateExport("WeaponMesh", "SkeletalMeshComponent", indexed: false);
        weaponSmc.WriteProperties(new PropertyCollection
        {
            new ObjectProperty(weaponExport, "SkeletalMesh"),
            new ArrayProperty<ObjectProperty>([new ObjectProperty(animSet)], "AnimSets")
        });

        byte[] charDataBefore = charExport.Data.ToArray();
        byte[] handSocketDataBefore = handSocket.Data.ToArray();

        using var renderer = new MeshRenderer { AllowSocketEditing = true };
        Assert.IsNotNull(renderer.FindName("AttachWeaponPreviewButton"));
        Assert.IsNotNull(renderer.FindName("AttachSkeletalPreviewButton"));
        Assert.IsNotNull(renderer.FindName("AttachStaticPreviewButton"));
        Assert.IsNotNull(renderer.FindName("ClearSocketAttachmentButton"));
        Assert.IsNotNull(renderer.FindName("SocketAttachmentNormalRadio"));
        Assert.IsNotNull(renderer.FindName("SocketAttachmentHolsteredRadio"));

        AttachMeshForSocketEditor(renderer, charExport, charSkm);
        renderer.IsSocketEditorMode = true;

        SkeletalMeshSocketItem handItem = renderer.Sockets[0];
        SkeletalMeshSocketItem backItem = renderer.Sockets[1];

        // 1. Attach StaticMesh to hand socket
        Assert.IsTrue(await renderer.AttachPreviewMeshToSocketAsync(handItem, null, staticProp.UIndex));
        Assert.IsTrue(handItem.HasPreviewAttachment);
        Assert.IsFalse(handItem.CanToggleWeaponHolstered);
        Assert.IsFalse(handItem.ShowNoHolsteredPoseHint);
        StringAssert.Contains(handItem.PreviewAttachmentSummary, "SM_CoffeeMug");

        // 2. Attach collapsible weapon to back socket and toggle Normal <-> Holstered
        Assert.IsTrue(await renderer.AttachPreviewMeshToSocketAsync(backItem, null, weaponExport.UIndex));
        Assert.IsTrue(backItem.HasPreviewAttachment);
        Assert.IsTrue(backItem.CanToggleWeaponHolstered);
        Assert.IsTrue(backItem.IsPreviewAttachmentNormal);
        Assert.IsFalse(backItem.IsPreviewAttachmentHolstered);
        StringAssert.Contains(backItem.PreviewAttachmentBadge, "[Normal]");

        Vector3 normalBarrelPos = backItem.PreviewAttachment.ActivePosePlayer.BoneComponentSpaceTransforms[1].Translation;

        backItem.IsPreviewAttachmentHolstered = true;
        Assert.IsTrue(backItem.IsPreviewAttachmentHolstered);
        Assert.IsFalse(backItem.IsPreviewAttachmentNormal);
        StringAssert.Contains(backItem.PreviewAttachmentBadge, "[Holstered]");

        Vector3 holsteredBarrelPos = backItem.PreviewAttachment.ActivePosePlayer.BoneComponentSpaceTransforms[1].Translation;
        Assert.IsGreaterThan(1f, Vector3.Distance(normalBarrelPos, holsteredBarrelPos),
            "Holstered weapon pose must fold the weapon bones relative to the Normal pose.");

        // Temporary preview attachments must never mutate the character mesh or socket exports.
        CollectionAssert.AreEqual(charDataBefore, charExport.Data.ToArray());
        CollectionAssert.AreEqual(handSocketDataBefore, handSocket.Data.ToArray());

        handItem.ClearPreviewAttachment();
        Assert.IsFalse(handItem.HasPreviewAttachment);
    }

    [TestMethod]
    public void WeaponPoseResolverFallsBackToExternalWeaponPackageWhenMeshPackageHasNoAnims()
    {
        string altWeaponPath = Path.Combine(Path.GetTempPath(), $"SFXWeapon_TestPistol_{Guid.NewGuid():N}.pcc");
        try
        {
            using (IMEPackage weaponPkg = MEPackageHandler.CreateMemoryEmptyPackage(altWeaponPath, MEGame.LE3))
            {
                (ExportEntry altWeaponMesh, _) = CreateSkeletalMesh(weaponPkg, "WPN_PSTz_MDL", "Root", "Slide");
                ExportEntry animSet = weaponPkg.CreateExport("WPN_PSTz_Main", "AnimSet", indexed: false);
                ExportEntry animSetData = weaponPkg.CreateExport("WPN_PSTz_Main_BioAnimSetData", "BioAnimSetData", indexed: false);
                animSetData.WriteProperties(new PropertyCollection
                {
                    new BoolProperty(false, "bAnimRotationOnly"),
                    new ArrayProperty<NameProperty>([new NameProperty("Root"), new NameProperty("Slide")], "TrackBoneNames")
                });
                ExportEntry collapsedSeq = CreateWeaponAnimSequence(weaponPkg, animSetData, "WPN_Collapsed", "Slide", new Vector3(1, 0, 0));
                animSet.WriteProperty(new ArrayProperty<ObjectProperty>([new ObjectProperty(collapsedSeq)], "Sequences"));
                ExportEntry smc = weaponPkg.CreateExport("WeaponMesh", "SkeletalMeshComponent", indexed: false);
                smc.WriteProperties(new PropertyCollection
                {
                    new ObjectProperty(altWeaponMesh, "SkeletalMesh"),
                    new ArrayProperty<ObjectProperty>([new ObjectProperty(animSet)], "AnimSets")
                });
                weaponPkg.Save(altWeaponPath);
            }

            using IMEPackage levelPkg = MEPackageHandler.CreateMemoryEmptyPackage("CutsceneNoWeaponAnims.pcc", MEGame.LE3);
            (ExportEntry levelWeaponMesh, SkeletalMesh levelWeaponSkm) = CreateSkeletalMesh(levelPkg, "WPN_PSTz_MDL", "Root", "Slide");

            ResolvedWeaponPoses resolved = SocketWeaponPoseResolver.ResolveWeaponPoses(
                levelWeaponMesh,
                levelWeaponSkm,
                [altWeaponPath]);

            Assert.IsTrue(resolved.IsWeaponMesh);
            Assert.IsTrue(resolved.HasHolsteredPose);
            Assert.AreEqual("WPN_Collapsed", resolved.HolsteredSequenceName);
        }
        finally
        {
            if (File.Exists(altWeaponPath)) File.Delete(altWeaponPath);
        }
    }

    private static ExportEntry CreateWeaponAnimSequence(IMEPackage package, ExportEntry animSetData, string sequenceName, string childBoneName, Vector3 childPos)
    {
        ExportEntry export = package.CreateExport($"WPN_Anim_{sequenceName}", "AnimSequence", indexed: false);
        var sequence = new AnimSequence
        {
            Export = export,
            Name = sequenceName,
            SequenceLength = 0.1f,
            NumFrames = 2,
            RateScale = 1f,
            Bones = ["Root", childBoneName],
            RawAnimationData =
            [
                new AnimTrack { Positions = [Vector3.Zero], Rotations = [Quaternion.Identity] },
                new AnimTrack { Positions = [childPos], Rotations = [Quaternion.Identity] }
            ],
            CompressedAnimationData = []
        };
        var props = new PropertyCollection
        {
            new ObjectProperty(animSetData, "m_pBioAnimSetData")
        };
        sequence.UpdateProps(props, MEGame.LE3);
        export.WritePropertiesAndBinary(props, sequence);
        return export;
    }

    [STATestMethod]
    public void MeshplorerWindowEnablesSocketEditingOnRenderer()
    {
        var window = new MeshplorerWindow(enableRecents: false)
        {
            ShowActivated = false,
            ShowInTaskbar = false
        };
        var renderer = (MeshRenderer)window.FindName("Mesh3DViewer");
        try
        {
            Assert.IsTrue(renderer.AllowSocketEditing);
        }
        finally
        {
            renderer.Dispose();
            GC.KeepAlive(window);
        }
    }

    private static void AttachMeshForSocketEditor(MeshRenderer renderer, ExportEntry meshExport, SkeletalMesh skm)
    {
        typeof(ExportLoaderControl)
            .GetProperty(nameof(ExportLoaderControl.CurrentLoadedExport))!
            .SetValue(renderer, meshExport);
        renderer.IsSkeletalMesh = true;
        renderer.LoadSocketsForSkeletalMesh(skm);
    }

    private static (ExportEntry Export, SkeletalMesh Binary) CreateSkeletalMesh(
        IMEPackage package,
        string name,
        params string[] boneNames)
    {
        ExportEntry export = package.CreateExport(name, "SkeletalMesh", indexed: false);
        var skm = SkeletalMesh.Create();
        skm.RefSkeleton = boneNames.Select((bone, i) => new MeshBone
        {
            Name = new NameReference(bone),
            Orientation = i == 0 ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
            Position = new Vector3(i * 10f, 0, i * 5f),
            ParentIndex = i == 0 ? 0 : i - 1
        }).ToArray();
        skm.NameIndexMap = [];
        for (int i = 0; i < skm.RefSkeleton.Length; i++)
        {
            skm.NameIndexMap[skm.RefSkeleton[i].Name] = i;
        }
        export.WriteBinary(skm);
        return (export, skm);
    }

    private static void AssertMatrixClose(Matrix4x4 expected, Matrix4x4 actual, float tolerance)
    {
        Assert.AreEqual(expected.M11, actual.M11, tolerance);
        Assert.AreEqual(expected.M12, actual.M12, tolerance);
        Assert.AreEqual(expected.M13, actual.M13, tolerance);
        Assert.AreEqual(expected.M21, actual.M21, tolerance);
        Assert.AreEqual(expected.M22, actual.M22, tolerance);
        Assert.AreEqual(expected.M23, actual.M23, tolerance);
        Assert.AreEqual(expected.M31, actual.M31, tolerance);
        Assert.AreEqual(expected.M32, actual.M32, tolerance);
        Assert.AreEqual(expected.M33, actual.M33, tolerance);
    }
}
