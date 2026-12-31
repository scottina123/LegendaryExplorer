using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.LevelEditor;

[TestClass]
public class IrrelevantLightsTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void SetPropertyIrrelevantLight_AddsDeduplicatesAndRemovesCleanly()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("IrrelevantLightsEdit.pcc", MEGame.LE3);
        ExportEntry smc = package.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", null, indexed: false);
        Guid lightA = Guid.NewGuid();
        Guid lightB = Guid.NewGuid();

        Assert.IsTrue(IrrelevantLightsEditor.SetPropertyIrrelevantLight(smc, lightA, true));
        Assert.IsFalse(IrrelevantLightsEditor.SetPropertyIrrelevantLight(smc, lightA, true), "Adding an existing GUID should be a no-op.");
        Assert.IsTrue(IrrelevantLightsEditor.SetPropertyIrrelevantLight(smc, lightB, true));

        HashSet<Guid> read = IrrelevantLightsEditor.ReadPropertyIrrelevantLights(smc);
        CollectionAssert.AreEquivalent(new[] { lightA, lightB }, read.ToArray());

        // Removing one light keeps the other
        Assert.IsTrue(IrrelevantLightsEditor.SetPropertyIrrelevantLight(smc, lightA, false));
        Assert.IsFalse(IrrelevantLightsEditor.SetPropertyIrrelevantLight(smc, lightA, false), "Removing an absent GUID should be a no-op.");
        CollectionAssert.AreEquivalent(new[] { lightB }, IrrelevantLightsEditor.ReadPropertyIrrelevantLights(smc).ToArray());

        // Removing the last light removes the IrrelevantLights property completely
        Assert.IsTrue(IrrelevantLightsEditor.SetPropertyIrrelevantLight(smc, lightB, false));
        Assert.IsNull(smc.GetProperty<ArrayProperty<StructProperty>>("IrrelevantLights"));
    }

    [TestMethod]
    public void SetPropertyIrrelevantLight_RemovesDuplicateGuidEntries()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("IrrelevantLightsDup.pcc", MEGame.LE3);
        ExportEntry tc = package.CreateExport("TerrainComponent_0", "TerrainComponent", null, indexed: false);
        Guid light = Guid.NewGuid();
        tc.WriteProperties([new ArrayProperty<StructProperty>([CommonStructs.GuidProp(light), CommonStructs.GuidProp(light)], "IrrelevantLights") { Reference = "Guid" }]);

        Assert.IsTrue(IrrelevantLightsEditor.SetPropertyIrrelevantLight(tc, light, false));
        Assert.IsNull(tc.GetProperty<ArrayProperty<StructProperty>>("IrrelevantLights"));
    }

    [TestMethod]
    public void SetModelComponentIrrelevantLight_UpdatesOnlyRequestedElements()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("IrrelevantLightsBsp.pcc", MEGame.LE3);
        ExportEntry mcExport = package.CreateExport("ModelComponent_0", "ModelComponent", null, indexed: false);
        Guid lightA = Guid.NewGuid();
        Guid lightB = Guid.NewGuid();

        var binary = new ModelComponent
        {
            Model = 0,
            ZoneIndex = 0,
            ComponentIndex = 0,
            Nodes = [],
            Elements =
            [
                new ModelElement { LightMap = new LightMap(), Nodes = [], ShadowMaps = [], IrrelevantLights = [lightA] },
                new ModelElement { LightMap = new LightMap(), Nodes = [], ShadowMaps = [], IrrelevantLights = [] }
            ]
        };
        mcExport.WriteProperties([]);
        mcExport.WriteBinary(binary);

        Assert.IsTrue(IrrelevantLightsEditor.SetModelComponentIrrelevantLight(mcExport, [1], lightB, true));
        ModelComponent afterAdd = mcExport.GetBinaryData<ModelComponent>();
        CollectionAssert.AreEquivalent(new[] { lightA }, afterAdd.Elements[0].IrrelevantLights);
        CollectionAssert.AreEquivalent(new[] { lightB }, afterAdd.Elements[1].IrrelevantLights);

        Assert.IsTrue(IrrelevantLightsEditor.SetModelComponentIrrelevantLight(mcExport, null, lightA, false));
        ModelComponent afterRemove = mcExport.GetBinaryData<ModelComponent>();
        Assert.AreEqual(0, afterRemove.Elements[0].IrrelevantLights.Length);
        CollectionAssert.AreEquivalent(new[] { lightB }, afterRemove.Elements[1].IrrelevantLights);
    }

    [TestMethod]
    public void SupportsIrrelevantLightsProperty_MatchesStaticMeshAndTerrainComponents()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("IrrelevantLightsTypes.pcc", MEGame.LE3);
        ExportEntry smc = package.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", null, indexed: false);
        ExportEntry splineSmc = package.CreateExport("SplineMeshComponent_0", "SplineMeshComponent", null, indexed: false);
        ExportEntry terrain = package.CreateExport("TerrainComponent_0", "TerrainComponent", null, indexed: false);
        ExportEntry skel = package.CreateExport("SkeletalMeshComponent_0", "SkeletalMeshComponent", null, indexed: false);
        ExportEntry light = package.CreateExport("PointLightComponent_0", "PointLightComponent", null, indexed: false);

        Assert.IsTrue(IrrelevantLightsEditor.SupportsIrrelevantLightsProperty(smc));
        Assert.IsTrue(IrrelevantLightsEditor.SupportsIrrelevantLightsProperty(splineSmc));
        Assert.IsTrue(IrrelevantLightsEditor.SupportsIrrelevantLightsProperty(terrain));
        Assert.IsFalse(IrrelevantLightsEditor.SupportsIrrelevantLightsProperty(skel));
        Assert.IsFalse(IrrelevantLightsEditor.SupportsIrrelevantLightsProperty(light));
    }

    [TestMethod]
    public void EditSession_TogglesTrackPendingAddsRemovesAndRoundTrips()
    {
        var session = new IrrelevantLightEditSession(ActorId.New(), Guid.NewGuid(), "DirectionalLight_LC_1");
        ActorId actorNone = ActorId.New();
        ActorId actorAll = ActorId.New();
        ActorId actorPartial = ActorId.New();

        Assert.IsFalse(session.HasPendingChanges);
        Assert.IsFalse(session.IsMarkedIrrelevant(actorNone, IrrelevantLightState.None));
        Assert.IsTrue(session.IsMarkedIrrelevant(actorAll, IrrelevantLightState.All));

        // Toggle None -> excluded -> back to None (clears pending change)
        Assert.IsTrue(session.Toggle(actorNone, IrrelevantLightState.None));
        Assert.IsTrue(session.HasPendingChanges);
        Assert.AreEqual(1, session.PendingAddCount);
        Assert.AreEqual(0, session.PendingRemoveCount);
        Assert.IsTrue(session.IsMarkedIrrelevant(actorNone, IrrelevantLightState.None));

        Assert.IsFalse(session.Toggle(actorNone, IrrelevantLightState.None));
        Assert.IsFalse(session.HasPendingChanges);
        Assert.AreEqual(0, session.PendingAddCount);

        // Toggle All -> included -> back to All (clears pending change)
        Assert.IsFalse(session.Toggle(actorAll, IrrelevantLightState.All));
        Assert.IsTrue(session.HasPendingChanges);
        Assert.AreEqual(0, session.PendingAddCount);
        Assert.AreEqual(1, session.PendingRemoveCount);
        Assert.IsFalse(session.IsMarkedIrrelevant(actorAll, IrrelevantLightState.All));

        Assert.IsTrue(session.Toggle(actorAll, IrrelevantLightState.All));
        Assert.IsFalse(session.HasPendingChanges);

        // Toggle Partial -> excluded (true), then again -> included (false); both differ from Partial
        Assert.IsTrue(session.Toggle(actorPartial, IrrelevantLightState.Partial));
        Assert.AreEqual(1, session.PendingAddCount);
        Assert.IsFalse(session.Toggle(actorPartial, IrrelevantLightState.Partial));
        Assert.AreEqual(0, session.PendingAddCount);
        Assert.AreEqual(1, session.PendingRemoveCount);

        // Re-add actorNone so both add and remove counts are non-zero in the prompt
        session.Toggle(actorNone, IrrelevantLightState.None);
        string prompt = session.FormatPrompt();
        StringAssert.Contains(prompt, "DirectionalLight_LC_1");
        StringAssert.Contains(prompt, "1 to exclude, 1 to include");
    }
}
