using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class InterpreterIrrelevantLightsTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void IrrelevantLightsShowsAssociatedLightExportAndNavigatesToIt()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterIrrelevantLightsDisplay.pcc", MEGame.LE3);

        ExportEntry level = package.CreateExport("PersistentLevel", "Level", indexed: false);
        ExportEntry pointLight = package.CreateExport("PointLight_1", "PointLight", level, indexed: false);
        Guid guidA = new("d1fa79bc-b384-48a5-95f5-56fdb2dfaf4c");
        ExportEntry lightCompA = package.CreateExport("PointLightComponent_1", "PointLightComponent", pointLight, indexed: false);
        lightCompA.WriteProperty(CommonStructs.GuidProp(guidA, "LightGuid"));

        ExportEntry slca = package.CreateExport("StaticLightCollectionActor_0", "StaticLightCollectionActor", level, indexed: false);
        Guid guidB = new("98970bca-7a0d-4892-b215-6cbd1dba17d2");
        ExportEntry lightCompB = package.CreateExport("SpotLightComponent_2", "SpotLightComponent", slca, indexed: false);
        lightCompB.WriteProperty(CommonStructs.GuidProp(guidB, "LightGuid"));

        // Non-light export with the same LightGuid (e.g. ShadowMap2D) must not be matched as a light.
        ExportEntry shadowMap = package.CreateExport("ShadowMap2D_0", "ShadowMap2D", level, indexed: false);
        shadowMap.WriteProperty(CommonStructs.GuidProp(guidA, "LightGuid"));

        // Archetype light must be ignored.
        Guid archetypeGuid = new("11111111-2222-3333-4444-555555555555");
        ExportEntry archetypeLight = package.CreateExport("ArchetypeLight", "PointLightComponent", level, indexed: false);
        archetypeLight.ObjectFlags |= UnrealFlags.EObjectFlags.ArchetypeObject;
        archetypeLight.WriteProperty(CommonStructs.GuidProp(archetypeGuid, "LightGuid"));

        Guid missingGuid = new("aa844563-09e2-4e2b-81a4-02520a7c3e63");

        ExportEntry smc = package.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", level, indexed: false);
        smc.WriteProperty(new ArrayProperty<StructProperty>(
        [
            CommonStructs.GuidProp(guidA),
            CommonStructs.GuidProp(guidB),
            CommonStructs.GuidProp(missingGuid),
            CommonStructs.GuidProp(Guid.Empty)
        ], "IrrelevantLights") { Reference = "Guid" });

        byte[] originalData = smc.Data.ToArray();
        var navigated = new List<IEntry>();
        var interpreter = new InterpreterExportLoader
        {
            ReloadPropertyDataAfterWrite = false,
            NavigateToEntryCommand = new RelayCommand(entry => navigated.Add((IEntry)entry), entry => entry is IEntry)
        };

        using var host = new HostedInterpreter(interpreter);
        interpreter.LoadExport(smc);
        UPropertyTreeViewEntry arrayNode = interpreter.PropertyNodes[0].ChildrenProperties
            .Single(node => node.Property?.Name.Name == "IrrelevantLights");
        interpreter.PropertyNodes[0].IsExpanded = true;
        arrayNode.IsExpanded = true;
        host.FlushLayout();

        Assert.IsTrue(arrayNode.IsLightGuidArrayProperty);
        Assert.AreEqual(4, arrayNode.ChildrenProperties.Count);

        UPropertyTreeViewEntry item0 = arrayNode.ChildrenProperties[0];
        UPropertyTreeViewEntry item1 = arrayNode.ChildrenProperties[1];
        UPropertyTreeViewEntry item2 = arrayNode.ChildrenProperties[2];
        UPropertyTreeViewEntry item3 = arrayNode.ChildrenProperties[3];

        Assert.IsTrue(item0.IsLightGuidReference);
        Assert.IsFalse(item0.ShowGuidRandomizeButton);
        Assert.AreSame(lightCompA, item0.ResolvedLightExport);
        Assert.AreEqual($"{lightCompA.UIndex} {lightCompA.InstancedFullPath}", item0.EditableValue);
        Assert.AreEqual($"({guidA})", item0.ParsedValue);

        Assert.AreSame(lightCompB, item1.ResolvedLightExport);
        Assert.AreEqual($"{lightCompB.UIndex} {lightCompB.InstancedFullPath}", item1.EditableValue);
        Assert.AreEqual($"({guidB})", item1.ParsedValue);

        Assert.IsNull(item2.ResolvedLightExport);
        Assert.AreEqual("", item2.EditableValue);
        StringAssert.Contains(item2.ParsedValue, missingGuid.ToString());
        StringAssert.Contains(item2.ParsedValue, "Not in this package");

        Assert.IsNull(item3.ResolvedLightExport);
        StringAssert.Contains(item3.ParsedValue, "Empty GUID");

        Button goTo0 = FindGoToLightButton(interpreter, item0);
        Button goTo1 = FindGoToLightButton(interpreter, item1);
        Button goTo2 = FindGoToLightButton(interpreter, item2);
        Button goTo3 = FindGoToLightButton(interpreter, item3);
        Assert.IsTrue(goTo0.IsVisible);
        Assert.IsTrue(goTo0.IsEnabled);
        Assert.IsTrue(goTo1.IsVisible);
        Assert.IsTrue(goTo1.IsEnabled);
        Assert.IsTrue(goTo2.IsVisible);
        Assert.IsFalse(goTo2.IsEnabled);
        Assert.IsTrue(goTo3.IsVisible);
        Assert.IsFalse(goTo3.IsEnabled);

        InvokeButton(goTo0);
        InvokeButton(goTo1);

        CollectionAssert.AreEqual(new IEntry[] { lightCompA, lightCompB }, navigated);
        CollectionAssert.AreEqual(originalData, smc.Data);

        // Add lights... button is shown on IrrelevantLights array header.
        Button addLightsButton = FindButton(interpreter, arrayNode, "Add lights...");
        Assert.AreEqual(Visibility.Visible, addLightsButton.Visibility);
    }

    [STATestMethod]
    public void AddLightGuidsToArrayAppendsSelectedLightsAndSkipsDuplicates()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterIrrelevantLightsAdd.pcc", MEGame.LE3);

        ExportEntry level = package.CreateExport("PersistentLevel", "Level", indexed: false);
        Guid guidA = new("10000000-0000-0000-0000-000000000001");
        Guid guidB = new("20000000-0000-0000-0000-000000000002");
        Guid guidC = new("30000000-0000-0000-0000-000000000003");
        ExportEntry lightA = package.CreateExport("PointLightComponent_A", "PointLightComponent", level, indexed: false);
        ExportEntry lightB = package.CreateExport("PointLightComponent_B", "PointLightComponent", level, indexed: false);
        ExportEntry lightC = package.CreateExport("SpotLightComponent_C", "SpotLightComponent", level, indexed: false);
        lightA.WriteProperty(CommonStructs.GuidProp(guidA, "LightGuid"));
        lightB.WriteProperty(CommonStructs.GuidProp(guidB, "LightGuid"));
        lightC.WriteProperty(CommonStructs.GuidProp(guidC, "LightGuid"));

        ExportEntry smc = package.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", level, indexed: false);
        smc.WriteProperty(new ArrayProperty<StructProperty>([CommonStructs.GuidProp(guidA)], "IrrelevantLights") { Reference = "Guid" });

        var interpreter = new InterpreterExportLoader { ReloadPropertyDataAfterWrite = false };
        using var host = new HostedInterpreter(interpreter);
        interpreter.LoadExport(smc);
        UPropertyTreeViewEntry arrayNode = interpreter.PropertyNodes[0].ChildrenProperties
            .Single(node => node.Property?.Name.Name == "IrrelevantLights");

        PackageLightGuidIndex index = PackageLightGuidIndex.Build(package);
        IReadOnlyList<LightGuidEntry> selectable = index.GetSelectableLights(preferLightmapGuid: false);
        Assert.AreEqual(3, selectable.Count);

        // Pass A (duplicate), B, and C; only B and C should be added.
        bool added = interpreter.AddLightGuidsToArray(arrayNode, selectable);
        Assert.IsTrue(added);

        List<Guid> stored = smc.GetProperty<ArrayProperty<StructProperty>>("IrrelevantLights")
            .Select(CommonStructs.GetGuid)
            .ToList();
        CollectionAssert.AreEqual(new[] { guidA, guidB, guidC }, stored);

        UPropertyTreeViewEntry reloadedArray = interpreter.PropertyNodes[0].ChildrenProperties
            .Single(node => node.Property?.Name.Name == "IrrelevantLights");
        Assert.AreEqual(3, reloadedArray.ChildrenProperties.Count);
        Assert.AreSame(lightA, reloadedArray.ChildrenProperties[0].ResolvedLightExport);
        Assert.AreSame(lightB, reloadedArray.ChildrenProperties[1].ResolvedLightExport);
        Assert.AreSame(lightC, reloadedArray.ChildrenProperties[2].ResolvedLightExport);
    }

    [STATestMethod]
    public void ApplyLightGuidToNodeReplacesGuidAndUpdatesDisplay()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterIrrelevantLightsReplace.pcc", MEGame.LE3);

        ExportEntry level = package.CreateExport("PersistentLevel", "Level", indexed: false);
        Guid guidA = new("aaaaaaaa-0000-0000-0000-000000000001");
        Guid guidB = new("bbbbbbbb-0000-0000-0000-000000000002");
        ExportEntry lightA = package.CreateExport("PointLightComponent_A", "PointLightComponent", level, indexed: false);
        ExportEntry lightB = package.CreateExport("PointLightComponent_B", "PointLightComponent", level, indexed: false);
        lightA.WriteProperty(CommonStructs.GuidProp(guidA, "LightGuid"));
        lightB.WriteProperty(CommonStructs.GuidProp(guidB, "LightGuid"));

        ExportEntry smc = package.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", level, indexed: false);
        smc.WriteProperty(new ArrayProperty<StructProperty>([CommonStructs.GuidProp(guidA)], "IrrelevantLights") { Reference = "Guid" });

        var interpreter = new InterpreterExportLoader { ReloadPropertyDataAfterWrite = false };
        using var host = new HostedInterpreter(interpreter);
        interpreter.LoadExport(smc);
        UPropertyTreeViewEntry arrayNode = interpreter.PropertyNodes[0].ChildrenProperties
            .Single(node => node.Property?.Name.Name == "IrrelevantLights");
        UPropertyTreeViewEntry item0 = arrayNode.ChildrenProperties[0];
        Assert.AreSame(lightA, item0.ResolvedLightExport);

        LightGuidEntry entryB = PackageLightGuidIndex.Build(package).GetSelectableLights(false)
            .Single(entry => ReferenceEquals(entry.Export, lightB));

        Assert.IsTrue(interpreter.ApplyLightGuidToNode(item0, entryB));
        Assert.AreSame(lightB, item0.ResolvedLightExport);
        Assert.AreEqual($"{lightB.UIndex} {lightB.InstancedFullPath}", item0.EditableValue);
        Assert.AreEqual($"({guidB})", item0.ParsedValue);

        Guid savedGuid = CommonStructs.GetGuid(smc.GetProperty<ArrayProperty<StructProperty>>("IrrelevantLights")[0]);
        Assert.AreEqual(guidB, savedGuid);
    }

    [STATestMethod]
    public void StaticallyIrrelevantLightsPrefersLightmapGuidWithFallbackToLightGuid()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterStaticallyIrrelevantLights.pcc", MEGame.LE3);

        ExportEntry level = package.CreateExport("PersistentLevel", "Level", indexed: false);
        Guid lightGuid = new("11111111-1111-1111-1111-111111111111");
        Guid lightmapGuid = new("22222222-2222-2222-2222-222222222222");
        ExportEntry dirLight = package.CreateExport("DirectionalLightComponent_0", "DirectionalLightComponent", level, indexed: false);
        dirLight.WriteProperties(new PropertyCollection
        {
            CommonStructs.GuidProp(lightGuid, "LightGuid"),
            CommonStructs.GuidProp(lightmapGuid, "LightmapGuid")
        });

        ExportEntry foliage = package.CreateExport("FoliageComponent_0", "FoliageComponent", level, indexed: false);
        foliage.WriteProperty(new ArrayProperty<StructProperty>([CommonStructs.GuidProp(lightmapGuid)], "StaticallyIrrelevantLights") { Reference = "Guid" });

        var interpreter = new InterpreterExportLoader { ReloadPropertyDataAfterWrite = false };
        using var host = new HostedInterpreter(interpreter);
        interpreter.LoadExport(foliage);
        UPropertyTreeViewEntry arrayNode = interpreter.PropertyNodes[0].ChildrenProperties
            .Single(node => node.Property?.Name.Name == "StaticallyIrrelevantLights");
        UPropertyTreeViewEntry item0 = arrayNode.ChildrenProperties[0];

        Assert.IsTrue(arrayNode.IsLightGuidArrayProperty);
        Assert.AreSame(dirLight, item0.ResolvedLightExport);
        Assert.AreEqual($"{dirLight.UIndex} {dirLight.InstancedFullPath}", item0.EditableValue);
    }

    [STATestMethod]
    public void LightGuidPickerDialogFormatsExportStringsFiltersAndRespectsExistingEntries()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("LightGuidPickerDialogTest.pcc", MEGame.LE3);

        ExportEntry level = package.CreateExport("PersistentLevel", "Level", indexed: false);
        Guid guidA = new("aaaaaaaa-1111-1111-1111-111111111111");
        Guid guidB = new("bbbbbbbb-2222-2222-2222-222222222222");
        ExportEntry lightA = package.CreateExport("PointLightComponent_Alpha", "PointLightComponent", level, indexed: false);
        ExportEntry lightB = package.CreateExport("SpotLightComponent_Beta", "SpotLightComponent", level, indexed: false);
        lightA.WriteProperty(CommonStructs.GuidProp(guidA, "LightGuid"));
        lightB.WriteProperty(CommonStructs.GuidProp(guidB, "LightGuid"));

        IReadOnlyList<LightGuidEntry> lights = PackageLightGuidIndex.Build(package).GetSelectableLights(preferLightmapGuid: false);
        var dialog = new LightGuidPickerDialog(
            lights,
            "IrrelevantLights",
            preferLightmapGuid: false,
            allowMultipleSelection: true,
            owner: null,
            existingGuids: new HashSet<Guid> { guidA });

        List<LightGuidPickerDialog.LightChoiceItem> all = dialog.LightsView.Cast<LightGuidPickerDialog.LightChoiceItem>().ToList();
        Assert.AreEqual(2, all.Count);
        Assert.AreEqual($"{lightA.UIndex} {lightA.InstancedFullPath}", all[0].ExportDisplayString);
        Assert.AreEqual($"{lightB.UIndex} {lightB.InstancedFullPath}", all[1].ExportDisplayString);
        Assert.IsTrue(all[0].IsAlreadyPresent);
        Assert.IsFalse(all[0].CanSelect);
        Assert.IsFalse(all[1].IsAlreadyPresent);
        Assert.IsTrue(all[1].CanSelect);

        // Filtering by export number or name narrows the visible choices.
        dialog.FilterText = $"{lightB.UIndex} Beta";
        List<LightGuidPickerDialog.LightChoiceItem> filtered = dialog.LightsView.Cast<LightGuidPickerDialog.LightChoiceItem>().ToList();
        Assert.AreEqual(1, filtered.Count);
        Assert.AreSame(lightB, filtered[0].Entry.Export);

        // Selecting an item enables confirmation and updates button text.
        Assert.IsFalse(dialog.CanConfirm);
        filtered[0].IsSelected = true;
        Assert.IsTrue(dialog.CanConfirm);
        Assert.AreEqual("Add Selected (1)", dialog.ConfirmButtonText);
    }

    [STATestMethod]
    public void PropertyFilterMatchesIrrelevantLightByExportNameAndNumber()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterIrrelevantLightsFilter.pcc", MEGame.LE3);

        ExportEntry level = package.CreateExport("PersistentLevel", "Level", indexed: false);
        ExportEntry actor = package.CreateExport("PointLight_HallwayKey", "PointLight", level, indexed: false);
        Guid guid = new("cccccccc-3333-3333-3333-333333333333");
        ExportEntry lightComp = package.CreateExport("PointLightComponent_HallwayKey", "PointLightComponent", actor, indexed: false);
        lightComp.WriteProperty(CommonStructs.GuidProp(guid, "LightGuid"));

        ExportEntry smc = package.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", level, indexed: false);
        smc.WriteProperty(new ArrayProperty<StructProperty>([CommonStructs.GuidProp(guid)], "IrrelevantLights") { Reference = "Guid" });

        var interpreter = new InterpreterExportLoader { ReloadPropertyDataAfterWrite = false };
        using var host = new HostedInterpreter(interpreter);
        interpreter.LoadExport(smc);
        UPropertyTreeViewEntry item0 = interpreter.PropertyNodes[0].ChildrenProperties
            .Single(node => node.Property?.Name.Name == "IrrelevantLights")
            .ChildrenProperties[0];

        Assert.IsTrue(InterpreterExportLoader.NodeOrLinkedMatchesTokens(item0, ["HallwayKey", lightComp.UIndex.ToString()]));
    }

    [TestMethod]
    public void ReverseLookupSupportsAllLightActorTypesLightComponentsAndCollections()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("ReverseLightExclusionLookup.pcc", MEGame.LE3);
        ExportEntry level = package.CreateExport("PersistentLevel", "Level", indexed: false);

        // Standalone PointLight actor + component
        Guid pointGuid = new("11111111-aaaa-aaaa-aaaa-111111111111");
        ExportEntry pointActor = package.CreateExport("PointLight_0", "PointLight", level, indexed: false);
        ExportEntry pointComp = package.CreateExport("PointLightComponent_0", "PointLightComponent", pointActor, indexed: false);
        pointComp.WriteProperty(CommonStructs.GuidProp(pointGuid, "LightGuid"));
        pointActor.WriteProperty(new ObjectProperty(pointComp.UIndex, "LightComponent"));

        // Standalone DirectionalLight actor + component with separate LightmapGuid
        Guid dirLightGuid = new("22222222-bbbb-bbbb-bbbb-222222222222");
        Guid dirLightmapGuid = new("22222222-cccc-cccc-cccc-222222222222");
        ExportEntry dirActor = package.CreateExport("DominantDirectionalLight_0", "DominantDirectionalLight", level, indexed: false);
        ExportEntry dirComp = package.CreateExport("DominantDirectionalLightComponent_0", "DominantDirectionalLightComponent", dirActor, indexed: false);
        dirComp.WriteProperties(new PropertyCollection
        {
            CommonStructs.GuidProp(dirLightGuid, "LightGuid"),
            CommonStructs.GuidProp(dirLightmapGuid, "LightmapGuid")
        });
        dirActor.WriteProperty(new ObjectProperty(dirComp.UIndex, "LightComponent"));

        // SpotLightToggleable + SkyLight actors (verify all light subclasses qualify)
        ExportEntry spotToggleActor = package.CreateExport("SpotLightToggleable_0", "SpotLightToggleable", level, indexed: false);
        ExportEntry skyLightActor = package.CreateExport("SkyLight_0", "SkyLight", level, indexed: false);
        Assert.IsTrue(InterpreterLightGuidHelper.IsLightExclusionLookupTarget(spotToggleActor));
        Assert.IsTrue(InterpreterLightGuidHelper.IsLightExclusionLookupTarget(skyLightActor));

        // Light in a StaticLightCollectionActor
        Guid colLightGuid = new("33333333-dddd-dddd-dddd-333333333333");
        ExportEntry slca = package.CreateExport("StaticLightCollectionActor_0", "StaticLightCollectionActor", level, indexed: false);
        ExportEntry colLightComp = package.CreateExport("SpotLightComponent_Col", "SpotLightComponent", slca, indexed: false);
        colLightComp.WriteProperty(CommonStructs.GuidProp(colLightGuid, "LightGuid"));
        slca.WriteProperties([]);
        slca.WriteBinary(new StaticLightCollectionActor
        {
            Components = [colLightComp.UIndex],
            LocalToWorldTransforms = [System.Numerics.Matrix4x4.Identity]
        });

        // Non-light exports, archetypes, and defaults must not qualify
        ExportEntry meshAsset = package.CreateExport("WallMesh_01", "StaticMesh", level, indexed: false);
        ExportEntry smc = package.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", level, indexed: false);
        smc.WriteProperties(new PropertyCollection
        {
            new ObjectProperty(meshAsset.UIndex, "StaticMesh"),
            new ArrayProperty<StructProperty>([CommonStructs.GuidProp(pointGuid), CommonStructs.GuidProp(colLightGuid)], "IrrelevantLights") { Reference = "Guid" }
        });

        ExportEntry terrain = package.CreateExport("TerrainComponent_0", "TerrainComponent", level, indexed: false);
        terrain.WriteProperty(new ArrayProperty<StructProperty>([CommonStructs.GuidProp(pointGuid)], "IrrelevantLights") { Reference = "Guid" });

        ExportEntry foliage = package.CreateExport("FoliageComponent_0", "FoliageComponent", level, indexed: false);
        foliage.WriteProperty(new ArrayProperty<StructProperty>([CommonStructs.GuidProp(dirLightmapGuid)], "StaticallyIrrelevantLights") { Reference = "Guid" });

        ExportEntry bsp = package.CreateExport("ModelComponent_0", "ModelComponent", level, indexed: false);
        bsp.WriteProperties([]);
        bsp.WriteBinary(new ModelComponent
        {
            Model = 0,
            ZoneIndex = 0,
            ComponentIndex = 0,
            Nodes = [],
            Elements =
            [
                new ModelElement { LightMap = new LightMap(), Nodes = [], ShadowMaps = [], IrrelevantLights = [pointGuid] },
                new ModelElement { LightMap = new LightMap(), Nodes = [], ShadowMaps = [], IrrelevantLights = [] },
                new ModelElement { LightMap = new LightMap(), Nodes = [], ShadowMaps = [], IrrelevantLights = [pointGuid, colLightGuid] }
            ]
        });

        // Non-excluding mesh and archetype mesh must be ignored
        ExportEntry unaffectedSmc = package.CreateExport("StaticMeshComponent_Unaffected", "StaticMeshComponent", level, indexed: false);
        ExportEntry archetypeSmc = package.CreateExport("StaticMeshComponent_Archetype", "StaticMeshComponent", level, indexed: false);
        archetypeSmc.ObjectFlags |= UnrealFlags.EObjectFlags.ArchetypeObject;
        archetypeSmc.WriteProperty(new ArrayProperty<StructProperty>([CommonStructs.GuidProp(pointGuid)], "IrrelevantLights") { Reference = "Guid" });

        Assert.IsFalse(InterpreterLightGuidHelper.IsLightExclusionLookupTarget(smc));
        Assert.IsFalse(InterpreterLightGuidHelper.IsLightExclusionLookupTarget(meshAsset));
        Assert.IsTrue(InterpreterLightGuidHelper.IsLightExclusionLookupTarget(pointActor));
        Assert.IsTrue(InterpreterLightGuidHelper.IsLightExclusionLookupTarget(pointComp));
        Assert.IsTrue(InterpreterLightGuidHelper.IsLightExclusionLookupTarget(dirActor));
        Assert.IsTrue(InterpreterLightGuidHelper.IsLightExclusionLookupTarget(colLightComp));
        Assert.IsTrue(InterpreterLightGuidHelper.IsLightExclusionLookupTarget(slca));

        // Lookup from PointLight actor finds SMC, Terrain, and BSP elements [0, 2]
        IReadOnlyList<LightGuidEntry> pointTargets = InterpreterLightGuidHelper.ResolveLightGuidTargets(pointActor);
        Assert.AreEqual(1, pointTargets.Count);
        Assert.AreSame(pointComp, pointTargets[0].Export);

        List<LightExclusionMatch> pointMatches = InterpreterLightGuidHelper.FindMeshesExcludingLights(package, pointTargets);
        Assert.AreEqual(3, pointMatches.Count);
        Assert.IsTrue(pointMatches.Any(m => ReferenceEquals(m.MeshExport, smc) && m.ExclusionSource == "IrrelevantLights" && m.AssetHint == "WallMesh_01"));
        Assert.IsTrue(pointMatches.Any(m => ReferenceEquals(m.MeshExport, terrain) && m.ExclusionSource == "IrrelevantLights"));
        Assert.IsTrue(pointMatches.Any(m => ReferenceEquals(m.MeshExport, bsp) && m.ExclusionSource == "ModelComponent Elements[0, 2].IrrelevantLights"));
        Assert.IsFalse(pointMatches.Any(m => ReferenceEquals(m.MeshExport, unaffectedSmc) || ReferenceEquals(m.MeshExport, archetypeSmc)));

        // Lookup from DominantDirectionalLight finds Foliage via LightmapGuid
        List<LightExclusionMatch> dirMatches = InterpreterLightGuidHelper.FindMeshesExcludingLights(
            package, InterpreterLightGuidHelper.ResolveLightGuidTargets(dirActor));
        Assert.AreEqual(1, dirMatches.Count);
        Assert.AreSame(foliage, dirMatches[0].MeshExport);
        Assert.AreEqual("StaticallyIrrelevantLights", dirMatches[0].ExclusionSource);

        // Lookup from collection member LightComponent AND from StaticLightCollectionActor itself
        List<LightExclusionMatch> colMemberMatches = InterpreterLightGuidHelper.FindMeshesExcludingLights(
            package, InterpreterLightGuidHelper.ResolveLightGuidTargets(colLightComp));
        Assert.AreEqual(2, colMemberMatches.Count);
        Assert.IsTrue(colMemberMatches.Any(m => ReferenceEquals(m.MeshExport, smc)));
        Assert.IsTrue(colMemberMatches.Any(m => ReferenceEquals(m.MeshExport, bsp) && m.ExclusionSource == "ModelComponent Element[2].IrrelevantLights"));

        List<LightExclusionMatch> slcaMatches = InterpreterLightGuidHelper.FindMeshesExcludingLights(
            package, InterpreterLightGuidHelper.ResolveLightGuidTargets(slca));
        Assert.AreEqual(2, slcaMatches.Count);
        StringAssert.Contains(slcaMatches[0].FormatDisplayString(includeLightName: true), $"#{colLightComp.UIndex} {colLightComp.ObjectName.Instanced}");
    }

    private sealed class HostedInterpreter : IDisposable
    {
        private readonly InterpreterExportLoader _interpreter;
        private readonly Window _window;

        public HostedInterpreter(InterpreterExportLoader interpreter)
        {
            _interpreter = interpreter;
            _window = new Window
            {
                Content = interpreter,
                Width = 1000,
                Height = 700,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Left = -10000,
                Top = -10000
            };
            _window.Show();
        }

        public void FlushLayout()
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            _window.UpdateLayout();
        }

        public void Dispose()
        {
            _window.Close();
            _interpreter.Dispose();
        }
    }

    private static void InitializeApplicationResources()
    {
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
    }

    private static Button FindGoToLightButton(InterpreterExportLoader interpreter, UPropertyTreeViewEntry node) =>
        FindVisualDescendants<Button>(interpreter)
            .Single(button => Equals(button.Content, "Go to")
                              && ReferenceEquals(button.Tag, node)
                              && ReferenceEquals(button.Command, interpreter.GoToLightGuidCommand));

    private static Button FindButton(DependencyObject root, UPropertyTreeViewEntry node, string content) =>
        FindVisualDescendants<Button>(root)
            .Single(button => Equals(button.Content, content) && ReferenceEquals(button.Tag, node));

    private static void InvokeButton(Button button)
    {
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T descendant in FindVisualDescendants<T>(child))
            {
                yield return descendant;
            }
        }
    }
}
