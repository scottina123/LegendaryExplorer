using System.Linq;
using System.Numerics;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorerCore.Tests;

[TestClass]
public class StaticCollectionActorTests
{
    [TestMethod]
    public void EmptyCollectionActorsHaveEmptyComponentLists()
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("EmptyCollectionActors.pcc", MEGame.LE3);
        ExportEntry meshCollection = package.CreateExport("EmptyMeshCollection", "StaticMeshCollectionActor", indexed: false);
        ExportEntry lightCollection = package.CreateExport("EmptyLightCollection", "StaticLightCollectionActor", indexed: false);
        lightCollection.WriteProperty(new ArrayProperty<ObjectProperty>("LightComponents"));

        StaticMeshCollectionActor meshBinary = meshCollection.GetBinaryData<StaticMeshCollectionActor>();
        StaticLightCollectionActor lightBinary = lightCollection.GetBinaryData<StaticLightCollectionActor>();

        Assert.IsNotNull(meshBinary.Components);
        Assert.HasCount(0, meshBinary.Components);
        Assert.IsNotNull(meshBinary.LocalToWorldTransforms);
        Assert.HasCount(0, meshBinary.LocalToWorldTransforms);
        Assert.IsNotNull(lightBinary.Components);
        Assert.HasCount(0, lightBinary.Components);
        Assert.IsNotNull(lightBinary.LocalToWorldTransforms);
        Assert.HasCount(0, lightBinary.LocalToWorldTransforms);
    }

    [TestMethod]
    public void CreateBlankCollectionActorsRegistersInLevelAndHasValidHeader()
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("BlankCollections.pcc", MEGame.LE3);
        ExportEntry levelExport = CreateEmptyLevel(package);

        ExportEntry meshCollection = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticMeshCollectionActor), levelExport);
        ExportEntry lightCollection = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticLightCollectionActor), levelExport);

        Assert.AreEqual(levelExport.UIndex, meshCollection.idxLink);
        Assert.AreEqual(levelExport.UIndex, lightCollection.idxLink);
        Assert.IsFalse(meshCollection.HasStack);
        Assert.IsFalse(lightCollection.HasStack);
        Assert.AreEqual(-1, meshCollection.NetIndex);
        Assert.AreEqual(-1, lightCollection.NetIndex);

        Level levelBinary = ObjectBinary.From<Level>(levelExport);
        CollectionAssert.Contains(levelBinary.Actors, meshCollection.UIndex);
        CollectionAssert.Contains(levelBinary.Actors, lightCollection.UIndex);

        var smcaBin = ObjectBinary.From<StaticMeshCollectionActor>(meshCollection);
        var slcaBin = ObjectBinary.From<StaticLightCollectionActor>(lightCollection);
        Assert.HasCount(0, smcaBin.Components);
        Assert.HasCount(0, smcaBin.LocalToWorldTransforms);
        Assert.HasCount(0, slcaBin.Components);
        Assert.HasCount(0, slcaBin.LocalToWorldTransforms);
    }

    [TestMethod]
    public void CreateComponentsInCollectionsPopulatesListsTransformsAndBinaries()
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("GeneratedCollectionComponents.pcc", MEGame.LE3);
        ExportEntry levelExport = CreateEmptyLevel(package);
        ExportEntry meshCollection = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticMeshCollectionActor), levelExport);
        ExportEntry lightCollection = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticLightCollectionActor), levelExport);

        Matrix4x4 meshTransform = Matrix4x4.CreateTranslation(new Vector3(10f, 20f, 30f));
        ExportEntry smc = StaticCollectionActor.CreateStaticMeshComponentInCollection(meshCollection, transform: meshTransform);
        Assert.AreEqual(meshCollection.UIndex, smc.idxLink);
        Assert.AreEqual(-1, smc.NetIndex);
        Assert.IsNotNull(smc.GetProperty<ObjectProperty>("StaticMesh"));
        var smcBinary = ObjectBinary.From<StaticMeshComponent>(smc);
        Assert.IsNotNull(smcBinary);

        var smcaBin = ObjectBinary.From<StaticMeshCollectionActor>(meshCollection);
        CollectionAssert.AreEqual(new[] { smc.UIndex }, smcaBin.Components);
        Assert.HasCount(1, smcaBin.LocalToWorldTransforms);
        Assert.AreEqual(meshTransform, smcaBin.LocalToWorldTransforms[0]);

        string[] lightClasses =
        [
            "PointLightComponent",
            "SpotLightComponent",
            "DirectionalLightComponent",
            "SkyLightComponent",
            "DominantPointLightComponent",
            "DominantSpotLightComponent",
            "DominantDirectionalLightComponent"
        ];

        for (int i = 0; i < lightClasses.Length; i++)
        {
            Matrix4x4 lightTransform = Matrix4x4.CreateTranslation(new Vector3(i * 100f, 0f, 50f));
            ExportEntry lightComp = StaticCollectionActor.CreateLightComponentInCollection(lightCollection, lightClasses[i], transform: lightTransform);
            Assert.AreEqual(lightCollection.UIndex, lightComp.idxLink);
            Assert.AreEqual(lightClasses[i], lightComp.ClassName);
            Assert.AreEqual(-1, lightComp.NetIndex);
            Assert.IsNotNull(lightComp.GetProperty<FloatProperty>("Brightness"));
            Assert.IsNotNull(lightComp.GetProperty<StructProperty>("LightGuid"));
            Assert.IsNotNull(lightComp.GetProperty<StructProperty>("LightmapGuid"));
            Assert.IsNotNull(ObjectBinary.From<LightComponent>(lightComp));
        }

        var slcaBin = ObjectBinary.From<StaticLightCollectionActor>(lightCollection);
        Assert.HasCount(lightClasses.Length, slcaBin.Components);
        Assert.HasCount(lightClasses.Length, slcaBin.LocalToWorldTransforms);
        Assert.AreEqual(new Vector3(200f, 0f, 50f), slcaBin.LocalToWorldTransforms[2].Translation);
    }

    [TestMethod]
    public void SynchronizeCollectionMembershipMovesRemovesAndPreservesTransforms()
    {
        GlobalTest.Init();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SyncCollections.pcc", MEGame.LE3);
        ExportEntry levelExport = CreateEmptyLevel(package);
        ExportEntry smca1 = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticMeshCollectionActor), levelExport);
        ExportEntry smca2 = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticMeshCollectionActor), levelExport);
        ExportEntry slca1 = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticLightCollectionActor), levelExport);
        ExportEntry slca2 = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticLightCollectionActor), levelExport);

        Matrix4x4 t1 = Matrix4x4.CreateTranslation(new Vector3(11f, 22f, 33f));
        Matrix4x4 t2 = Matrix4x4.CreateTranslation(new Vector3(44f, 55f, 66f));
        ExportEntry smc1 = StaticCollectionActor.CreateStaticMeshComponentInCollection(smca1, transform: t1);
        ExportEntry smc2 = StaticCollectionActor.CreateStaticMeshComponentInCollection(smca1, transform: t2);

        // Move smc1 from smca1 -> smca2: removed from smca1 (leaving smc2 with t2), added to smca2 with t1 preserved.
        smc1.idxLink = smca2.UIndex;
        Assert.IsTrue(StaticCollectionActor.SynchronizeCollectionMembership(smc1, smca1, smca2));

        var smca1Bin = ObjectBinary.From<StaticMeshCollectionActor>(smca1);
        var smca2Bin = ObjectBinary.From<StaticMeshCollectionActor>(smca2);
        CollectionAssert.AreEqual(new[] { smc2.UIndex }, smca1Bin.Components);
        Assert.AreEqual(t2, smca1Bin.LocalToWorldTransforms.Single());
        CollectionAssert.AreEqual(new[] { smc1.UIndex }, smca2Bin.Components);
        Assert.AreEqual(t1, smca2Bin.LocalToWorldTransforms.Single());

        // Move smc1 OUT of smca2 to PersistentLevel: removed from smca2 completely.
        smc1.idxLink = levelExport.UIndex;
        Assert.IsTrue(StaticCollectionActor.SynchronizeCollectionMembership(smc1, smca2, levelExport));
        smca2Bin = ObjectBinary.From<StaticMeshCollectionActor>(smca2);
        Assert.HasCount(0, smca2Bin.Components);
        Assert.HasCount(0, smca2Bin.LocalToWorldTransforms);

        // Move light component between StaticLightCollectionActors and verify incompatible drops don't pollute wrong collection.
        Matrix4x4 lightT = Matrix4x4.CreateTranslation(new Vector3(7f, 8f, 9f));
        ExportEntry light = StaticCollectionActor.CreateLightComponentInCollection(slca1, "SpotLightComponent", transform: lightT);
        light.idxLink = slca2.UIndex;
        Assert.IsTrue(StaticCollectionActor.SynchronizeCollectionMembership(light, slca1, slca2));

        var slca1Bin = ObjectBinary.From<StaticLightCollectionActor>(slca1);
        var slca2Bin = ObjectBinary.From<StaticLightCollectionActor>(slca2);
        Assert.HasCount(0, slca1Bin.Components);
        CollectionAssert.AreEqual(new[] { light.UIndex }, slca2Bin.Components);
        Assert.AreEqual(lightT, slca2Bin.LocalToWorldTransforms.Single());

        // Moving a LightComponent into a StaticMeshCollectionActor removes it from slca2 without adding to smca2.
        light.idxLink = smca2.UIndex;
        Assert.IsTrue(StaticCollectionActor.SynchronizeCollectionMembership(light, slca2, smca2));
        Assert.HasCount(0, ObjectBinary.From<StaticLightCollectionActor>(slca2).Components);
        Assert.HasCount(0, ObjectBinary.From<StaticMeshCollectionActor>(smca2).Components);
    }

    private static ExportEntry CreateEmptyLevel(IMEPackage package)
    {
        ExportEntry world = package.CreateExport("TheWorld", "World", indexed: false);
        ExportEntry levelExport = package.CreateExport("PersistentLevel", "Level", world, indexed: false);
        levelExport.WriteBinary(Level.Create(package.Game));
        return levelExport;
    }
}
