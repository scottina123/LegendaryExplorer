using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using GongSolutions.Wpf.DragDrop;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class InterpreterPropertyDragDropTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void CrossPackageRootPropertyDragCopiesSupportedPropertiesAndRejectsUnsupported()
    {
        using IMEPackage pkgA = MEPackageHandler.CreateMemoryEmptyPackage("TexSourceA.pcc", MEGame.LE3);
        using IMEPackage pkgB = MEPackageHandler.CreateMemoryEmptyPackage("TexTargetB.pcc", MEGame.LE3);

        ExportEntry texA = pkgA.CreateExport("TexA", "Texture2D", indexed: false);
        texA.WriteProperty(new IntProperty(2048, "SizeX"));
        texA.WriteProperty(new NameProperty("CharTextures5", "TextureFileCacheName"));
        texA.WriteProperty(new EnumProperty("TEXTUREGROUP_Character_1024", "TextureGroup", MEGame.LE3, "LODGroup"));
        texA.WriteProperty(CreateGuidStruct("TFCFileGuid", 11, 22, 33, 44));

        ExportEntry texB = pkgB.CreateExport("TexB", "Texture2D", indexed: false);
        texB.WriteProperty(new IntProperty(512, "SizeX"));

        ExportEntry actorB = pkgB.CreateExport("ActorB", "Actor", indexed: false);
        actorB.WriteProperty(new FloatProperty(2.5f, "DrawScale"));

        var loaderA = new InterpreterExportLoader();
        var loaderB = new InterpreterExportLoader();
        try
        {
            loaderA.LoadExport(texA);
            loaderB.LoadExport(texB);

            // Drag SizeX (overwrite), TextureFileCacheName (new + new name in pkgB), LODGroup (enum), TFCFileGuid (immutable struct)
            foreach (string propName in new[] { "SizeX", "TextureFileCacheName", "LODGroup", "TFCFileGuid" })
            {
                UPropertyTreeViewEntry sourceNode = FindChild(loaderA.PropertyNodes[0], propName);
                var payload = new PropertyDragPayload(sourceNode.Property, texA, sourceNode: sourceNode, sourceLoader: loaderA);

                var dropInfo = new TestDropInfo
                {
                    Data = payload,
                    TargetItem = loaderB.PropertyNodes[0] // root export node
                };

                ((IDropTarget)loaderB).DragOver(dropInfo);
                Assert.AreEqual(DragDropEffects.Copy, dropInfo.Effects, $"Expected Copy for supported property {propName}");

                ((IDropTarget)loaderB).Drop(dropInfo);
            }

            Assert.AreEqual(2048, texB.GetProperty<IntProperty>("SizeX")?.Value);
            Assert.AreEqual("CharTextures5", texB.GetProperty<NameProperty>("TextureFileCacheName")?.Value.Name);
            Assert.AreEqual("TEXTUREGROUP_Character_1024", texB.GetProperty<EnumProperty>("LODGroup")?.Value.Name);
            StructProperty copiedGuid = texB.GetProperty<StructProperty>("TFCFileGuid");
            Assert.IsNotNull(copiedGuid);
            Assert.IsTrue(copiedGuid.IsImmutable);
            Assert.AreEqual(11, copiedGuid.GetProp<IntProperty>("A")?.Value);
            Assert.AreEqual(44, copiedGuid.GetProp<IntProperty>("D")?.Value);

            // Now load ActorB and verify Texture2D's LODGroup is REJECTED
            loaderB.LoadExport(actorB);
            UPropertyTreeViewEntry lodNode = FindChild(loaderA.PropertyNodes[0], "LODGroup");
            var lodPayload = new PropertyDragPayload(lodNode.Property, texA, sourceNode: lodNode, sourceLoader: loaderA);
            var invalidDrop = new TestDropInfo
            {
                Data = lodPayload,
                TargetItem = loaderB.PropertyNodes[0]
            };

            ((IDropTarget)loaderB).DragOver(invalidDrop);
            Assert.AreEqual(DragDropEffects.None, invalidDrop.Effects);
            ((IDropTarget)loaderB).Drop(invalidDrop);
            Assert.IsNull(actorB.GetProperty<EnumProperty>("LODGroup"));
        }
        finally
        {
            loaderA.Dispose();
            loaderB.Dispose();
        }
    }

    [STATestMethod]
    public void DroppingRootPropertyOnUnrelatedSiblingStillTargetsExportRootWithoutOverwritingWrongProperty()
    {
        using IMEPackage pkgA = MEPackageHandler.CreateMemoryEmptyPackage("SiblingA.pcc", MEGame.LE3);
        using IMEPackage pkgB = MEPackageHandler.CreateMemoryEmptyPackage("SiblingB.pcc", MEGame.LE3);

        ExportEntry texA = pkgA.CreateExport("TexA", "Texture2D", indexed: false);
        texA.WriteProperty(new IntProperty(1024, "SizeX"));

        ExportEntry texB = pkgB.CreateExport("TexB", "Texture2D", indexed: false);
        texB.WriteProperty(new IntProperty(256, "SizeX"));
        texB.WriteProperty(new IntProperty(512, "SizeY"));

        var loaderA = new InterpreterExportLoader();
        var loaderB = new InterpreterExportLoader();
        try
        {
            loaderA.LoadExport(texA);
            loaderB.LoadExport(texB);

            UPropertyTreeViewEntry sizeXA = FindChild(loaderA.PropertyNodes[0], "SizeX");
            UPropertyTreeViewEntry sizeYB = FindChild(loaderB.PropertyNodes[0], "SizeY");
            var payload = new PropertyDragPayload(sizeXA.Property, texA, sourceNode: sizeXA, sourceLoader: loaderA);

            var dropInfo = new TestDropInfo
            {
                Data = payload,
                TargetItem = sizeYB
            };

            ((IDropTarget)loaderB).DragOver(dropInfo);
            Assert.AreEqual(DragDropEffects.Copy, dropInfo.Effects);

            ((IDropTarget)loaderB).Drop(dropInfo);

            // SizeX on TexB should be updated to 1024, and SizeY must NOT be overwritten!
            Assert.AreEqual(1024, texB.GetProperty<IntProperty>("SizeX")?.Value);
            Assert.AreEqual(512, texB.GetProperty<IntProperty>("SizeY")?.Value);
        }
        finally
        {
            loaderA.Dispose();
            loaderB.Dispose();
        }
    }

    [STATestMethod]
    public void SameExportSameStructTypeDropCopiesStructValueSafely()
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("GuidCopyTest.pcc", MEGame.LE3);
        ExportEntry tex = pkg.CreateExport("Tex", "Texture2D", indexed: false);
        tex.WriteProperty(CreateGuidStruct("TFCFileGuid", 101, 202, 303, 404));
        tex.WriteProperty(CreateGuidStruct("TFCFileGuidHiRes", 1, 2, 3, 4));

        var loader = new InterpreterExportLoader();
        try
        {
            loader.LoadExport(tex);
            UPropertyTreeViewEntry guidNode = FindChild(loader.PropertyNodes[0], "TFCFileGuid");
            UPropertyTreeViewEntry hiResGuidNode = FindChild(loader.PropertyNodes[0], "TFCFileGuidHiRes");

            var payload = new PropertyDragPayload(guidNode.Property, tex, sourceNode: guidNode, sourceLoader: loader);

            // Dropping onto itself is rejected
            var selfDrop = new TestDropInfo { Data = payload, TargetItem = guidNode };
            ((IDropTarget)loader).DragOver(selfDrop);
            Assert.AreEqual(DragDropEffects.None, selfDrop.Effects);

            // Dropping onto TFCFileGuidHiRes (same StructType: Guid) copies values while keeping name & immutability
            var targetDrop = new TestDropInfo { Data = payload, TargetItem = hiResGuidNode };
            ((IDropTarget)loader).DragOver(targetDrop);
            Assert.AreEqual(DragDropEffects.Copy, targetDrop.Effects);

            ((IDropTarget)loader).Drop(targetDrop);

            StructProperty hiRes = tex.GetProperty<StructProperty>("TFCFileGuidHiRes");
            Assert.IsNotNull(hiRes);
            Assert.AreEqual("TFCFileGuidHiRes", hiRes.Name.Name);
            Assert.IsTrue(hiRes.IsImmutable);
            Assert.AreEqual(101, hiRes.GetProp<IntProperty>("A")?.Value);
            Assert.AreEqual(202, hiRes.GetProp<IntProperty>("B")?.Value);
            Assert.AreEqual(303, hiRes.GetProp<IntProperty>("C")?.Value);
            Assert.AreEqual(404, hiRes.GetProp<IntProperty>("D")?.Value);
        }
        finally
        {
            loader.Dispose();
        }
    }

    [STATestMethod]
    public void StructMemberDragAcceptsMatchingStructAndRejectsMismatchedStruct()
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("StructMemberDrag.pcc", MEGame.LE3);
        ExportEntry actor = pkg.CreateExport("Actor1", "Actor", indexed: false);
        actor.WriteProperty(CreateVectorStruct("Location", 12.5f, 25.0f, 37.5f));
        actor.WriteProperty(CreateVectorStruct("DrawScale3D", 1.0f, 1.0f, 1.0f));
        actor.WriteProperty(CreateRotatorStruct("Rotation", 100, 200, 300));

        var loader = new InterpreterExportLoader();
        try
        {
            loader.LoadExport(actor);
            UPropertyTreeViewEntry locNode = FindChild(loader.PropertyNodes[0], "Location");
            UPropertyTreeViewEntry locX = FindChild(locNode, "X");
            UPropertyTreeViewEntry scale3DNode = FindChild(loader.PropertyNodes[0], "DrawScale3D");
            UPropertyTreeViewEntry rotNode = FindChild(loader.PropertyNodes[0], "Rotation");

            var payload = new PropertyDragPayload(locX.Property, actor, sourceParentProperty: locNode.Property, sourceNode: locX, sourceLoader: loader);

            // Dragging X into Rotation (Rotator) is rejected
            var rotDrop = new TestDropInfo { Data = payload, TargetItem = rotNode };
            ((IDropTarget)loader).DragOver(rotDrop);
            Assert.AreEqual(DragDropEffects.None, rotDrop.Effects);

            // Dragging X into DrawScale3D (Vector) succeeds
            var vecDrop = new TestDropInfo { Data = payload, TargetItem = scale3DNode };
            ((IDropTarget)loader).DragOver(vecDrop);
            Assert.AreEqual(DragDropEffects.Copy, vecDrop.Effects);

            ((IDropTarget)loader).Drop(vecDrop);

            StructProperty updatedScale = actor.GetProperty<StructProperty>("DrawScale3D");
            Assert.AreEqual(12.5f, updatedScale.GetProp<FloatProperty>("X").Value, 0.001f);
            Assert.AreEqual(1.0f, updatedScale.GetProp<FloatProperty>("Y").Value, 0.001f);
        }
        finally
        {
            loader.Dispose();
        }
    }

    [STATestMethod]
    public void ArrayElementDragAppendsInsertsAndRejectsIncompatibleArrayTypes()
    {
        using IMEPackage pkgA = MEPackageHandler.CreateMemoryEmptyPackage("MicSourceA.pcc", MEGame.LE3);
        using IMEPackage pkgB = MEPackageHandler.CreateMemoryEmptyPackage("MicTargetB.pcc", MEGame.LE3);

        ExportEntry texA = CreateValidTexture2D(pkgA, "DiffuseTex");
        ExportEntry micA = pkgA.CreateExport("MicA", "MaterialInstanceConstant", indexed: false);
        micA.WriteProperty(new ArrayProperty<StructProperty>(
        [
            CreateTextureParam("DIFF", texA.UIndex)
        ], "TextureParameterValues")
        { Reference = "TextureParameterValue" });

        ExportEntry existingTexB = CreateValidTexture2D(pkgB, "ExistingTex");
        ExportEntry micB = pkgB.CreateExport("MicB", "MaterialInstanceConstant", indexed: false);
        micB.WriteProperty(new ArrayProperty<StructProperty>(
        [
            CreateTextureParam("NORM", existingTexB.UIndex)
        ], "TextureParameterValues")
        { Reference = "TextureParameterValue" });
        micB.WriteProperty(new ArrayProperty<StructProperty>([], "ScalarParameterValues")
        { Reference = "ScalarParameterValue" });

        var loaderA = new InterpreterExportLoader();
        var loaderB = new InterpreterExportLoader();
        try
        {
            loaderA.LoadExport(micA);
            loaderB.LoadExport(micB);

            UPropertyTreeViewEntry texParamsA = FindChild(loaderA.PropertyNodes[0], "TextureParameterValues");
            UPropertyTreeViewEntry elemA = texParamsA.ChildrenProperties[0];
            var payload = new PropertyDragPayload(elemA.Property, micA, sourceParentProperty: texParamsA.Property, sourceArrayIndex: 0, sourceNode: elemA, sourceLoader: loaderA);

            // Incompatible array (ScalarParameterValues expects ScalarParameterValue, not TextureParameterValue) -> rejected
            UPropertyTreeViewEntry scalarParamsB = FindChild(loaderB.PropertyNodes[0], "ScalarParameterValues");
            var wrongArrayDrop = new TestDropInfo { Data = payload, TargetItem = scalarParamsB };
            ((IDropTarget)loaderB).DragOver(wrongArrayDrop);
            Assert.AreEqual(DragDropEffects.None, wrongArrayDrop.Effects);

            // Compatible array (TextureParameterValues) -> accepted, ports DiffuseTex into pkgB, and appends element
            UPropertyTreeViewEntry texParamsB = FindChild(loaderB.PropertyNodes[0], "TextureParameterValues");
            var goodArrayDrop = new TestDropInfo { Data = payload, TargetItem = texParamsB };
            ((IDropTarget)loaderB).DragOver(goodArrayDrop);
            Assert.AreEqual(DragDropEffects.Copy, goodArrayDrop.Effects);

            ((IDropTarget)loaderB).Drop(goodArrayDrop);

            var updatedParams = micB.GetProperty<ArrayProperty<StructProperty>>("TextureParameterValues");
            Assert.AreEqual(2, updatedParams.Count);
            Assert.AreEqual("NORM", updatedParams[0].GetProp<NameProperty>("ParameterName").Value.Name);
            Assert.AreEqual("DIFF", updatedParams[1].GetProp<NameProperty>("ParameterName").Value.Name);

            int relinkedTexUIndex = updatedParams[1].GetProp<ObjectProperty>("ParameterValue").Value;
            Assert.IsTrue(relinkedTexUIndex > 0, "Referenced texture should have been ported/relinked into target package.");
            ExportEntry portedTex = pkgB.GetUExport(relinkedTexUIndex);
            Assert.AreEqual("DiffuseTex", portedTex.ObjectName.Name);
            Assert.AreEqual("Texture2D", portedTex.ClassName);

            // Also test inserting BEFORE element 0 using RelativeInsertPosition.BeforeTargetItem
            UPropertyTreeViewEntry reloadedTexParamsB = FindChild(loaderB.PropertyNodes[0], "TextureParameterValues");
            UPropertyTreeViewEntry firstElemB = reloadedTexParamsB.ChildrenProperties[0];
            var insertBeforeDrop = new TestDropInfo
            {
                Data = payload,
                TargetItem = firstElemB,
                InsertPosition = RelativeInsertPosition.BeforeTargetItem
            };
            ((IDropTarget)loaderB).DragOver(insertBeforeDrop);
            Assert.AreEqual(DragDropEffects.Copy, insertBeforeDrop.Effects);
            Assert.AreEqual(DropTargetAdorners.Insert, insertBeforeDrop.DropTargetAdorner);

            int exportCountBeforeSecondDrop = pkgB.ExportCount;
            ((IDropTarget)loaderB).Drop(insertBeforeDrop);

            var updatedParamsAfterInsert = micB.GetProperty<ArrayProperty<StructProperty>>("TextureParameterValues");
            Assert.AreEqual(3, updatedParamsAfterInsert.Count);
            Assert.AreEqual("DIFF", updatedParamsAfterInsert[0].GetProp<NameProperty>("ParameterName").Value.Name);
            Assert.AreEqual("NORM", updatedParamsAfterInsert[1].GetProp<NameProperty>("ParameterName").Value.Name);
            Assert.AreEqual("DIFF", updatedParamsAfterInsert[2].GetProp<NameProperty>("ParameterName").Value.Name);
            Assert.AreEqual(exportCountBeforeSecondDrop, pkgB.ExportCount, "Re-dropping an already-ported texture should reuse the existing export.");
        }
        finally
        {
            loaderA.Dispose();
            loaderB.Dispose();
        }
    }

    [STATestMethod]
    public void EntryDragOntoObjectPropertyAndObjectArrayValidatesClassAndRelinksCrossPackage()
    {
        using IMEPackage pkgA = MEPackageHandler.CreateMemoryEmptyPackage("AssetSourceA.pcc", MEGame.LE3);
        using IMEPackage pkgB = MEPackageHandler.CreateMemoryEmptyPackage("AssetTargetB.pcc", MEGame.LE3);

        ExportEntry texA = CreateValidTexture2D(pkgA, "CrossPkgTex");
        ExportEntry meshA = pkgA.CreateExport("WrongMesh", "StaticMesh", indexed: false);
        ExportEntry matA = pkgA.CreateExport("CrossPkgMat", "MaterialInstanceConstant", indexed: false);

        ExportEntry micB = pkgB.CreateExport("TargetMIC", "MaterialInstanceConstant", indexed: false);
        micB.WriteProperty(new ArrayProperty<StructProperty>(
        [
            CreateTextureParam("DIFF", 0)
        ], "TextureParameterValues")
        { Reference = "TextureParameterValue" });

        ExportEntry skelCompB = pkgB.CreateExport("TargetSkelComp", "SkeletalMeshComponent", indexed: false);
        skelCompB.WriteProperty(new ArrayProperty<ObjectProperty>([], "Materials") { Reference = "MaterialInterface" });

        var rootTreeA = new TreeViewEntry(null, pkgA.FileNameNoExtension) { PackageRef = pkgA };
        var texTreeEntry = new TreeViewEntry(texA) { Parent = rootTreeA };
        var meshTreeEntry = new TreeViewEntry(meshA) { Parent = rootTreeA };
        var matTreeEntry = new TreeViewEntry(matA) { Parent = rootTreeA };

        var loaderB = new InterpreterExportLoader();
        try
        {
            loaderB.LoadExport(micB);
            UPropertyTreeViewEntry paramStructNode = FindChild(loaderB.PropertyNodes[0], "TextureParameterValues").ChildrenProperties[0];
            UPropertyTreeViewEntry paramValueNode = FindChild(paramStructNode, "ParameterValue");
            UPropertyTreeViewEntry paramNameNode = FindChild(paramStructNode, "ParameterName");

            // StaticMesh onto Texture ObjectProperty -> rejected
            var wrongClassDrop = new TestDropInfo { Data = meshTreeEntry, TargetItem = paramValueNode };
            ((IDropTarget)loaderB).DragOver(wrongClassDrop);
            Assert.AreEqual(DragDropEffects.None, wrongClassDrop.Effects);

            // Texture2D onto NameProperty -> rejected
            var wrongPropTypeDrop = new TestDropInfo { Data = texTreeEntry, TargetItem = paramNameNode };
            ((IDropTarget)loaderB).DragOver(wrongPropTypeDrop);
            Assert.AreEqual(DragDropEffects.None, wrongPropTypeDrop.Effects);

            // Texture2D onto Texture ObjectProperty -> accepted and ported
            var validTexDrop = new TestDropInfo { Data = texTreeEntry, TargetItem = paramValueNode };
            ((IDropTarget)loaderB).DragOver(validTexDrop);
            Assert.AreEqual(DragDropEffects.Copy, validTexDrop.Effects);
            ((IDropTarget)loaderB).Drop(validTexDrop);

            int newTexUIndex = micB.GetProperty<ArrayProperty<StructProperty>>("TextureParameterValues")[0]
                .GetProp<ObjectProperty>("ParameterValue").Value;
            Assert.IsTrue(newTexUIndex > 0);
            Assert.AreEqual("CrossPkgTex", pkgB.GetUExport(newTexUIndex).ObjectName.Name);

            // MaterialInstanceConstant onto SkeletalMeshComponent.Materials (ArrayProperty<ObjectProperty> of MaterialInterface)
            loaderB.LoadExport(skelCompB);
            UPropertyTreeViewEntry materialsNode = FindChild(loaderB.PropertyNodes[0], "Materials");

            // Texture2D onto MaterialInterface array -> rejected
            var wrongArrayElemDrop = new TestDropInfo { Data = texTreeEntry, TargetItem = materialsNode };
            ((IDropTarget)loaderB).DragOver(wrongArrayElemDrop);
            Assert.AreEqual(DragDropEffects.None, wrongArrayElemDrop.Effects);

            // MaterialInstanceConstant onto MaterialInterface array -> accepted & appended
            var validMatDrop = new TestDropInfo { Data = matTreeEntry, TargetItem = materialsNode };
            ((IDropTarget)loaderB).DragOver(validMatDrop);
            Assert.AreEqual(DragDropEffects.Copy, validMatDrop.Effects);
            ((IDropTarget)loaderB).Drop(validMatDrop);

            var updatedMats = skelCompB.GetProperty<ArrayProperty<ObjectProperty>>("Materials");
            Assert.AreEqual(1, updatedMats.Count);
            Assert.AreEqual("CrossPkgMat", pkgB.GetUExport(updatedMats[0].Value).ObjectName.Name);
        }
        finally
        {
            loaderB.Dispose();
        }
    }

    [TestMethod]
    public void DropPropertyDirectlyOntoExportChecksClassSupportAndDisallowsClassExports()
    {
        using IMEPackage pkgA = MEPackageHandler.CreateMemoryEmptyPackage("ExportDropA.pcc", MEGame.LE3);
        using IMEPackage pkgB = MEPackageHandler.CreateMemoryEmptyPackage("ExportDropB.pcc", MEGame.LE3);

        ExportEntry actorA = pkgA.CreateExport("ActorA", "Actor", indexed: false);
        FloatProperty drawScale = new(3.25f, "DrawScale");
        actorA.WriteProperty(drawScale);

        ExportEntry actorB = pkgB.CreateExport("ActorB", "Actor", indexed: false);
        ExportEntry texB = pkgB.CreateExport("TexB", "Texture2D", indexed: false);
        ExportEntry classB = pkgB.CreateExport("MyClass", "Class", indexed: false);

        var payload = new PropertyDragPayload(drawScale, actorA);

        Assert.IsTrue(InterpreterPropertyDragDropHelper.CanDropPropertyOnExport(payload, actorB));
        Assert.IsFalse(InterpreterPropertyDragDropHelper.CanDropPropertyOnExport(payload, texB));
        Assert.IsFalse(InterpreterPropertyDragDropHelper.CanDropPropertyOnExport(payload, classB));
        Assert.IsFalse(InterpreterPropertyDragDropHelper.CanDropPropertyOnExport(payload, actorA));

        PropertyDropResult result = InterpreterPropertyDragDropHelper.ApplyPropertyDropToExport(payload, actorB, isDebugBuild: false);
        Assert.IsTrue(result.Success);
        Assert.AreEqual(3.25f, actorB.GetProperty<FloatProperty>("DrawScale")?.Value ?? 0f, 0.001f);
    }

    [TestMethod]
    public void CrossGameReleaseBuildBlocksOtToLeObjectReferenceButAllowsPureValueProperty()
    {
        using IMEPackage me3Pkg = MEPackageHandler.CreateMemoryEmptyPackage("OTSource.pcc", MEGame.ME3);
        using IMEPackage le3Pkg = MEPackageHandler.CreateMemoryEmptyPackage("LETarget.pcc", MEGame.LE3);

        ExportEntry otTex = me3Pkg.CreateExport("OTTex", "Texture2D", indexed: false);
        IntProperty sizeX = new(1024, "SizeX");
        otTex.WriteProperty(sizeX);

        ExportEntry otMic = me3Pkg.CreateExport("OTMic", "MaterialInstanceConstant", indexed: false);
        ObjectProperty parentProp = new(otMic.UIndex, "Parent");
        otMic.WriteProperty(parentProp);

        ExportEntry leTex = le3Pkg.CreateExport("LETex", "Texture2D", indexed: false);
        ExportEntry leMic = le3Pkg.CreateExport("LEMic", "MaterialInstanceConstant", indexed: false);

        var valuePayload = new PropertyDragPayload(sizeX, otTex);
        Assert.IsTrue(InterpreterPropertyDragDropHelper.CanDropPropertyOnExport(valuePayload, leTex, isDebugBuild: false));

        var objPayload = new PropertyDragPayload(parentProp, otMic);
        Assert.IsFalse(InterpreterPropertyDragDropHelper.CanDropPropertyOnExport(objPayload, leMic, isDebugBuild: false));
        Assert.IsTrue(InterpreterPropertyDragDropHelper.CanDropPropertyOnExport(objPayload, leMic, isDebugBuild: true));
    }

    [STATestMethod]
    public void DragSourceRejectsRootNodeAndNonePropertyAndAcceptsRealProperty()
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("DragSourceTest.pcc", MEGame.LE3);
        ExportEntry actor = pkg.CreateExport("Actor1", "Actor", indexed: false);
        actor.WriteProperty(new FloatProperty(2.0f, "DrawScale"));

        var loader = new InterpreterExportLoader();
        try
        {
            loader.LoadExport(actor);
            UPropertyTreeViewEntry rootNode = loader.PropertyNodes[0];
            UPropertyTreeViewEntry drawScaleNode = FindChild(rootNode, "DrawScale");
            UPropertyTreeViewEntry noneNode = rootNode.ChildrenProperties.Last(n => n.Property is NoneProperty);

            var dragSource = (IDragSource)loader;
            Assert.IsFalse(dragSource.CanStartDrag(new TestDragInfo { SourceItem = rootNode }));
            Assert.IsFalse(dragSource.CanStartDrag(new TestDragInfo { SourceItem = noneNode }));
            Assert.IsTrue(dragSource.CanStartDrag(new TestDragInfo { SourceItem = drawScaleNode }));

            var startInfo = new TestDragInfo { SourceItem = drawScaleNode };
            dragSource.StartDrag(startInfo);
            Assert.IsInstanceOfType<PropertyDragPayload>(startInfo.Data);
            Assert.AreEqual(DragDropEffects.Copy, startInfo.Effects);
            var payload = (PropertyDragPayload)startInfo.Data;
            Assert.AreEqual("DrawScale", payload.DragDisplayName);
        }
        finally
        {
            loader.Dispose();
        }
    }

    private static ExportEntry CreateValidTexture2D(IMEPackage pkg, string name)
    {
        ExportEntry tex = pkg.CreateExport(name, "Texture2D", indexed: false);
        tex.WriteBinary(new UTexture2D { Mips = [] });
        return tex;
    }

    private static StructProperty CreateGuidStruct(string name, int a, int b, int c, int d)
    {
        var props = new PropertyCollection
        {
            new IntProperty(a, "A"),
            new IntProperty(b, "B"),
            new IntProperty(c, "C"),
            new IntProperty(d, "D")
        };
        return new StructProperty("Guid", props, name, isImmutable: true);
    }

    private static StructProperty CreateVectorStruct(string name, float x, float y, float z)
    {
        var props = new PropertyCollection
        {
            new FloatProperty(x, "X"),
            new FloatProperty(y, "Y"),
            new FloatProperty(z, "Z")
        };
        return new StructProperty("Vector", props, name, isImmutable: true);
    }

    private static StructProperty CreateRotatorStruct(string name, int pitch, int yaw, int roll)
    {
        var props = new PropertyCollection
        {
            new IntProperty(pitch, "Pitch"),
            new IntProperty(yaw, "Yaw"),
            new IntProperty(roll, "Roll")
        };
        return new StructProperty("Rotator", props, name, isImmutable: true);
    }

    private static StructProperty CreateTextureParam(string paramName, int texUIndex)
    {
        var props = new PropertyCollection
        {
            new NameProperty(paramName, "ParameterName"),
            new ObjectProperty(texUIndex, "ParameterValue"),
            new NoneProperty()
        };
        return new StructProperty("TextureParameterValue", props);
    }

    private static UPropertyTreeViewEntry FindChild(UPropertyTreeViewEntry parent, string propertyName) =>
        parent.ChildrenProperties.Single(node => node.Property?.Name.Name == propertyName);

    private sealed class TestDragInfo : IDragInfo
    {
        public DataFormat DataFormat { get; set; }
        public object Data { get; set; }
        public Point DragStartPosition { get; set; }
        public Point PositionInDraggedItem { get; set; }
        public DragDropEffects Effects { get; set; }
        public MouseButton MouseButton { get; set; }
        public System.Collections.IEnumerable SourceCollection { get; set; }
        public int SourceIndex { get; set; }
        public object SourceItem { get; set; }
        public System.Collections.IEnumerable SourceItems { get; set; }
        public CollectionViewGroup SourceGroup { get; set; }
        public UIElement VisualSource { get; set; }
        public UIElement VisualSourceItem { get; set; }
        public FlowDirection VisualSourceFlowDirection { get; set; }
        public object DataObject { get; set; }
        public Func<DependencyObject, object, DragDropEffects, DragDropEffects> DragDropHandler { get; set; }
        public DragDropKeyStates DragDropCopyKeyState { get; set; }
        public void RefreshSourceItems(object sender) { }
    }

    private sealed class TestDropInfo : IDropInfo
    {
        public object Data { get; set; }
        public IDragInfo DragInfo { get; set; }
        public Point DropPosition { get; set; }
        public Type DropTargetAdorner { get; set; }
        public Type DropTargetHintAdorner { get; set; }
        public DropHintState DropTargetHintState { get; set; }
        public string DropHintText { get; set; }
        public DragDropEffects Effects { get; set; }
        public int InsertIndex { get; set; }
        public int UnfilteredInsertIndex { get; set; }
        public System.Collections.IEnumerable TargetCollection { get; set; }
        public object TargetItem { get; set; }
        public CollectionViewGroup TargetGroup { get; set; }
        public UIElement VisualTarget { get; set; }
        public UIElement VisualTargetItem { get; set; }
        public Orientation VisualTargetOrientation { get; set; }
        public FlowDirection VisualTargetFlowDirection { get; set; }
        public string DestinationText { get; set; }
        public string EffectText { get; set; }
        public RelativeInsertPosition InsertPosition { get; set; }
        public DragDropKeyStates KeyStates { get; set; }
        public bool NotHandled { get; set; }
        public bool IsSameDragDropContextAsSource { get; set; }
        public EventType EventType { get; set; }
        public bool AcceptChildItem { get; set; }
        public ScrollViewer TargetScrollViewer { get; set; }
        public ScrollingMode TargetScrollingMode { get; set; }
    }
}
