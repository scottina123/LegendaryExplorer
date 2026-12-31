using System;
using System.Linq;
using System.Numerics;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorerCore.Tests;

[TestClass]
public class ActorCreatorTests
{
    [TestMethod]
    [DataRow(MEGame.ME1)]
    [DataRow(MEGame.ME2)]
    [DataRow(MEGame.ME3)]
    [DataRow(MEGame.LE1)]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void CreateStaticMeshActorAndInterpActorAcrossGames(MEGame game)
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage($"MeshActors_{game}.pcc", game);
        ExportEntry levelExport = CreateEmptyLevel(package);
        string expectedLocationProp = game.IsGame3() ? "location" : "Location";

        Vector3 smaPos = new(10f, 20f, 30f);
        ExportEntry sma = ActorCreator.CreateStaticMeshActor(package, levelExport, location: smaPos);
        ExportEntry sma2 = ActorCreator.CreateStaticMeshActor(package, levelExport);

        Assert.AreEqual("StaticMeshActor", sma.ClassName);
        Assert.AreEqual(levelExport.UIndex, sma.idxLink);
        Assert.IsTrue(sma.HasStack);
        Assert.AreEqual(-1, sma.NetIndex);
        Assert.AreEqual(sma.Class.UIndex, StateFrame.FromExport(sma).StateNode);
        Assert.AreNotEqual(sma.ObjectName, sma2.ObjectName);

        ExportEntry smc = sma.GetProperty<ObjectProperty>("StaticMeshComponent").ResolveToEntry(package) as ExportEntry;
        Assert.IsNotNull(smc);
        Assert.AreEqual(sma.UIndex, smc.idxLink);
        Assert.AreEqual("StaticMeshComponent", smc.ClassName);
        Assert.AreEqual(-1, smc.NetIndex);
        Assert.AreEqual("Engine.Default__StaticMeshActor.StaticMeshComponent0", smc.Archetype?.InstancedFullPath);
        Assert.AreEqual(smc.UIndex, sma.GetProperty<ObjectProperty>("CollisionComponent")?.Value);
        Assert.AreEqual("StaticMeshActor", sma.GetProperty<NameProperty>("Tag")?.Value.Name);
        Assert.AreEqual(smaPos, CommonStructs.GetVector3(sma.GetProperty<StructProperty>(expectedLocationProp)));
        Assert.IsNotNull(smc.GetProperty<ObjectProperty>("StaticMesh"));
        Assert.IsNotNull(ObjectBinary.From<StaticMeshComponent>(smc));

        Vector3 interpPos = new(40f, 50f, 60f);
        ExportEntry interp = ActorCreator.CreateInterpActor(package, levelExport, location: interpPos);

        Assert.AreEqual("InterpActor", interp.ClassName);
        Assert.AreEqual(levelExport.UIndex, interp.idxLink);
        Assert.IsTrue(interp.HasStack);
        Assert.AreEqual(-1, interp.NetIndex);
        Assert.AreEqual(interp.Class.UIndex, StateFrame.FromExport(interp).StateNode);

        ExportEntry interpSmc = interp.GetProperty<ObjectProperty>("StaticMeshComponent").ResolveToEntry(package) as ExportEntry;
        Assert.IsNotNull(interpSmc);
        Assert.AreEqual(interp.UIndex, interpSmc.idxLink);
        Assert.AreEqual("StaticMeshComponent", interpSmc.ClassName);
        Assert.AreEqual(-1, interpSmc.NetIndex);
        Assert.AreEqual("Engine.Default__InterpActor.StaticMeshComponent0", interpSmc.Archetype?.InstancedFullPath);
        Assert.AreEqual(interpSmc.UIndex, interp.GetProperty<ObjectProperty>("CollisionComponent")?.Value);
        Assert.AreEqual("InterpActor", interp.GetProperty<NameProperty>("Tag")?.Value.Name);
        Assert.AreEqual(interpPos, CommonStructs.GetVector3(interp.GetProperty<StructProperty>(expectedLocationProp)));
        Assert.IsNotNull(ObjectBinary.From<StaticMeshComponent>(interpSmc));

        Level levelBin = ObjectBinary.From<Level>(levelExport);
        CollectionAssert.Contains(levelBin.Actors, sma.UIndex);
        CollectionAssert.Contains(levelBin.Actors, sma2.UIndex);
        CollectionAssert.Contains(levelBin.Actors, interp.UIndex);
        Assert.IsNull(package.FindExport("Engine"), "Engine should be imported as a Package import, not created as an export.");
    }

    [TestMethod]
    [DataRow(MEGame.ME1)]
    [DataRow(MEGame.ME2)]
    [DataRow(MEGame.ME3)]
    [DataRow(MEGame.LE1)]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void CreateEmitterAcrossGames(MEGame game)
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage($"Emitters_{game}.pcc", game);
        ExportEntry levelExport = CreateEmptyLevel(package);
        string expectedLocationProp = game.IsGame3() ? "location" : "Location";

        Vector3 pos = new(1f, 2f, 3f);
        ExportEntry emitter = ActorCreator.CreateEmitter(package, levelExport, location: pos);

        Assert.AreEqual("Emitter", emitter.ClassName);
        Assert.AreEqual(levelExport.UIndex, emitter.idxLink);
        Assert.IsTrue(emitter.HasStack);
        Assert.AreEqual(-1, emitter.NetIndex);
        Assert.AreEqual(emitter.Class.UIndex, StateFrame.FromExport(emitter).StateNode);
        Assert.AreEqual("Emitter", emitter.GetProperty<NameProperty>("Tag")?.Value.Name);
        Assert.AreEqual(pos, CommonStructs.GetVector3(emitter.GetProperty<StructProperty>(expectedLocationProp)));

        ExportEntry psc = emitter.GetProperty<ObjectProperty>("ParticleSystemComponent").ResolveToEntry(package) as ExportEntry;
        Assert.IsNotNull(psc);
        Assert.AreEqual(emitter.UIndex, psc.idxLink);
        Assert.AreEqual("ParticleSystemComponent", psc.ClassName);
        Assert.AreEqual(-1, psc.NetIndex);
        Assert.AreEqual("Engine.Default__Emitter.ParticleSystemComponent0", psc.Archetype?.InstancedFullPath);
        Assert.IsNotNull(psc.GetProperty<ObjectProperty>("Template"));

        Level levelBin = ObjectBinary.From<Level>(levelExport);
        CollectionAssert.Contains(levelBin.Actors, emitter.UIndex);
        Assert.IsNull(package.FindExport("Engine"));
    }

    [TestMethod]
    [DataRow(MEGame.ME3)]
    [DataRow(MEGame.LE3)]
    public void CreatePointOfInterestInGame3(MEGame game)
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage($"POI_{game}.pcc", game);
        ExportEntry levelExport = CreateEmptyLevel(package);

        Vector3 pos = new(100f, -50f, 25f);
        ExportEntry poi = ActorCreator.CreatePointOfInterest(package, levelExport, location: pos);

        Assert.AreEqual("SFXPointOfInterest", poi.ClassName);
        Assert.AreEqual(levelExport.UIndex, poi.idxLink);
        Assert.IsTrue(poi.HasStack);
        Assert.AreEqual(-1, poi.NetIndex);
        Assert.AreEqual(poi.Class.UIndex, StateFrame.FromExport(poi).StateNode);
        Assert.AreEqual("SFXPointOfInterest", poi.GetProperty<NameProperty>("Tag")?.Value.Name);
        Assert.AreEqual(pos, CommonStructs.GetVector3(poi.GetProperty<StructProperty>("location")));

        ArrayProperty<ObjectProperty> modules = poi.GetProperty<ArrayProperty<ObjectProperty>>("Modules");
        Assert.IsNotNull(modules);
        Assert.HasCount(1, modules);

        ExportEntry selectionModule = modules[0].ResolveToEntry(package) as ExportEntry;
        Assert.IsNotNull(selectionModule);
        Assert.AreEqual(poi.UIndex, selectionModule.idxLink);
        Assert.AreEqual("tempSelectionModule", selectionModule.ObjectName.Instanced);
        Assert.AreEqual("SFXSimpleUseModule", selectionModule.ClassName);
        Assert.AreEqual(-1, selectionModule.NetIndex);
        Assert.AreEqual("SFXGame.Default__SFXPointOfInterest.tempSelectionModule", selectionModule.Archetype?.InstancedFullPath);
        Assert.IsNotNull(selectionModule.GetProperty<StringRefProperty>("m_srGameName"));
        Assert.IsFalse(selectionModule.GetProperty<BoolProperty>("m_bTargetable")?.Value ?? true);
        EnumProperty tipText = selectionModule.GetProperty<EnumProperty>("m_TargetTipText");
        Assert.IsNotNull(tipText);
        Assert.AreEqual("ETargetTipText", tipText.EnumType.Name);
        Assert.AreEqual("TargetTipText_None", tipText.Value.Name);

        Level levelBin = ObjectBinary.From<Level>(levelExport);
        CollectionAssert.Contains(levelBin.Actors, poi.UIndex);
        Assert.IsNull(package.FindExport("SFXGame"), "SFXGame should be imported as a Package import, not created as an export.");
    }

    [TestMethod]
    [DataRow(MEGame.ME1)]
    [DataRow(MEGame.ME2)]
    [DataRow(MEGame.LE1)]
    [DataRow(MEGame.LE2)]
    public void CreatePointOfInterestThrowsForNonGame3(MEGame game)
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage($"POI_Unsupported_{game}.pcc", game);
        ExportEntry levelExport = CreateEmptyLevel(package);

        Assert.ThrowsExactly<InvalidOperationException>(() => ActorCreator.CreatePointOfInterest(package, levelExport));
    }

    [TestMethod]
    public void CreateActorsUnderNonLevelParentWorksWithoutLevelBinary()
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("NonLevelActors.pcc", MEGame.LE3);
        ExportEntry group = package.CreatePackageExport("Actors");

        ExportEntry sma = ActorCreator.CreateStaticMeshActor(package, group);
        ExportEntry interp = ActorCreator.CreateInterpActor(package, group);
        ExportEntry emitter = ActorCreator.CreateEmitter(package, group);
        ExportEntry poi = ActorCreator.CreatePointOfInterest(package, group);

        Assert.AreEqual(group.UIndex, sma.idxLink);
        Assert.AreEqual(group.UIndex, interp.idxLink);
        Assert.AreEqual(group.UIndex, emitter.idxLink);
        Assert.AreEqual(group.UIndex, poi.idxLink);

        ExportEntry pointLight = ActorCreator.CreateLightActor(package, "PointLight", group);
        Assert.AreEqual(group.UIndex, pointLight.idxLink);
    }

    [TestMethod]
    [DataRow(MEGame.ME1)]
    [DataRow(MEGame.ME2)]
    [DataRow(MEGame.ME3)]
    [DataRow(MEGame.LE1)]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void CreateAllStandaloneLightActorsAcrossGames(MEGame game)
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage($"Lights_{game}.pcc", game);
        ExportEntry levelExport = CreateEmptyLevel(package);
        string expectedLocationProp = game.IsGame3() ? "location" : "Location";

        (string ActorClass, string ComponentClass, string DefaultSubobject)[] expectedLights =
        [
            ("PointLight", "PointLightComponent", "PointLightComponent0"),
            ("PointLightMovable", "PointLightComponent", "PointLightComponent0"),
            ("PointLightToggleable", "PointLightComponent", "PointLightComponent0"),
            ("SpotLight", "SpotLightComponent", "SpotLightComponent0"),
            ("SpotLightMovable", "SpotLightComponent", "SpotLightComponent0"),
            ("SpotLightToggleable", "SpotLightComponent", "SpotLightComponent0"),
            ("DirectionalLight", "DirectionalLightComponent", "DirectionalLightComponent0"),
            ("DirectionalLightToggleable", "DirectionalLightComponent", "DirectionalLightComponent0"),
            ("SkyLight", "SkyLightComponent", "SkyLightComponent0")
        ];

        for (int i = 0; i < expectedLights.Length; i++)
        {
            var (actorClass, componentClass, defaultSubobject) = expectedLights[i];
            Vector3 pos = new(i * 100f, 10f, 20f);
            ExportEntry light = ActorCreator.CreateLightActor(package, actorClass, levelExport, location: pos);

            Assert.AreEqual(actorClass, light.ClassName);
            Assert.AreEqual(levelExport.UIndex, light.idxLink);
            Assert.IsTrue(light.HasStack);
            Assert.AreEqual(-1, light.NetIndex);
            Assert.AreEqual(light.Class.UIndex, StateFrame.FromExport(light).StateNode);
            Assert.AreEqual(actorClass, light.GetProperty<NameProperty>("Tag")?.Value.Name);
            Assert.AreEqual(pos, CommonStructs.GetVector3(light.GetProperty<StructProperty>(expectedLocationProp)));

            ExportEntry component = light.GetProperty<ObjectProperty>("LightComponent").ResolveToEntry(package) as ExportEntry;
            Assert.IsNotNull(component);
            Assert.AreEqual(light.UIndex, component.idxLink);
            Assert.AreEqual(componentClass, component.ClassName);
            Assert.AreEqual(-1, component.NetIndex);
            Assert.AreEqual($"Engine.Default__{actorClass}.{defaultSubobject}", component.Archetype?.InstancedFullPath);
            Assert.IsNotNull(component.GetProperty<StructProperty>("LightGuid"));
            Assert.IsNotNull(component.GetProperty<StructProperty>("LightmapGuid"));
            Assert.IsNotNull(ObjectBinary.From<LightComponent>(component));

            Level levelBin = ObjectBinary.From<Level>(levelExport);
            CollectionAssert.Contains(levelBin.Actors, light.UIndex);
        }

        Assert.IsNull(package.FindExport("Engine"), "Engine should be imported as a Package import, not created as an export.");
    }

    [TestMethod]
    public void CreateLightActorRejectsUnsupportedClass()
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InvalidLight.pcc", MEGame.LE3);
        Assert.ThrowsExactly<ArgumentException>(() => ActorCreator.CreateLightActor(package, "NotALight"));
    }

    [TestMethod]
    [DataRow(MEGame.ME1)]
    [DataRow(MEGame.ME2)]
    [DataRow(MEGame.ME3)]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void CreateLensFlareSourceAcrossSupportedGames(MEGame game)
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage($"LensFlare_{game}.pcc", game);
        ExportEntry levelExport = CreateEmptyLevel(package);
        string expectedLocationProp = game.IsGame3() ? "location" : "Location";

        Vector3 pos = new(12f, 34f, 56f);
        ExportEntry flare = ActorCreator.CreateLensFlareSource(package, levelExport, location: pos);

        Assert.AreEqual("LensFlareSource", flare.ClassName);
        Assert.AreEqual(levelExport.UIndex, flare.idxLink);
        Assert.IsTrue(flare.HasStack);
        Assert.AreEqual(-1, flare.NetIndex);
        Assert.AreEqual(flare.Class.UIndex, StateFrame.FromExport(flare).StateNode);
        Assert.AreEqual("LensFlareSource", flare.GetProperty<NameProperty>("Tag")?.Value.Name);
        Assert.AreEqual(pos, CommonStructs.GetVector3(flare.GetProperty<StructProperty>(expectedLocationProp)));

        ExportEntry component = flare.GetProperty<ObjectProperty>("LensFlareComp").ResolveToEntry(package) as ExportEntry;
        Assert.IsNotNull(component);
        Assert.AreEqual(flare.UIndex, component.idxLink);
        Assert.AreEqual("LensFlareComponent", component.ClassName);
        Assert.AreEqual(-1, component.NetIndex);
        Assert.AreEqual("Engine.Default__LensFlareSource.LensFlareComponent0", component.Archetype?.InstancedFullPath);
        Assert.IsNotNull(component.GetProperty<ObjectProperty>("Template"));

        Level levelBin = ObjectBinary.From<Level>(levelExport);
        CollectionAssert.Contains(levelBin.Actors, flare.UIndex);
        Assert.IsNull(package.FindExport("Engine"), "Engine should be imported as a Package import, not created as an export.");
    }

    [TestMethod]
    public void CreateLensFlareSourceThrowsInLE1()
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("LensFlare_LE1.pcc", MEGame.LE1);
        ExportEntry levelExport = CreateEmptyLevel(package);

        Assert.IsFalse(ActorCreator.IsSupportedLensFlareSource(MEGame.LE1));
        Assert.ThrowsExactly<InvalidOperationException>(() => ActorCreator.CreateLensFlareSource(package, levelExport));
    }

    [TestMethod]
    [DataRow(MEGame.ME1)]
    [DataRow(MEGame.ME2)]
    [DataRow(MEGame.ME3)]
    [DataRow(MEGame.LE1)]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void CreateDecalActorAcrossGames(MEGame game)
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage($"Decals_{game}.pcc", game);
        ExportEntry levelExport = CreateEmptyLevel(package);
        string expectedLocationProp = game.IsGame3() ? "location" : "Location";

        Vector3 pos = new(7f, 8f, 9f);
        ExportEntry decal = ActorCreator.CreateDecalActor(package, levelExport, location: pos);

        Assert.AreEqual("DecalActor", decal.ClassName);
        Assert.AreEqual(levelExport.UIndex, decal.idxLink);
        Assert.IsTrue(decal.HasStack);
        Assert.AreEqual(-1, decal.NetIndex);
        Assert.AreEqual(decal.Class.UIndex, StateFrame.FromExport(decal).StateNode);
        Assert.AreEqual("DecalActor", decal.GetProperty<NameProperty>("Tag")?.Value.Name);
        Assert.AreEqual(pos, CommonStructs.GetVector3(decal.GetProperty<StructProperty>(expectedLocationProp)));

        ExportEntry component = decal.GetProperty<ObjectProperty>("Decal").ResolveToEntry(package) as ExportEntry;
        Assert.IsNotNull(component);
        Assert.AreEqual(decal.UIndex, component.idxLink);
        Assert.AreEqual("DecalComponent", component.ClassName);
        Assert.AreEqual(-1, component.NetIndex);
        Assert.AreEqual("Engine.Default__DecalActor.NewDecalComponent", component.Archetype?.InstancedFullPath);
        Assert.IsNotNull(component.GetProperty<ObjectProperty>("DecalMaterial"));
        Assert.AreEqual(pos, CommonStructs.GetVector3(component.GetProperty<StructProperty>(expectedLocationProp)));
        Assert.IsNotNull(component.GetProperty<ArrayProperty<StructProperty>>("DecalReceivers"));
        DecalComponent decalBin = ObjectBinary.From<DecalComponent>(component);
        Assert.IsNotNull(decalBin);
        Assert.IsEmpty(decalBin.StaticReceivers);

        Level levelBin = ObjectBinary.From<Level>(levelExport);
        CollectionAssert.Contains(levelBin.Actors, decal.UIndex);
        Assert.IsNull(package.FindExport("Engine"), "Engine should be imported as a Package import, not created as an export.");
    }

    private static ExportEntry CreateEmptyLevel(IMEPackage package)
    {
        ExportEntry world = package.CreateExport("TheWorld", "World", indexed: false);
        ExportEntry levelExport = package.CreateExport("PersistentLevel", "Level", world, indexed: false);
        levelExport.WriteBinary(Level.Create(package.Game));
        return levelExport;
    }
}
