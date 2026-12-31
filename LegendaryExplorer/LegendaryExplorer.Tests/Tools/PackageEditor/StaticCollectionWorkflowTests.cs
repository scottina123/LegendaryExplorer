using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Windows.Controls;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.PackageEditor;

[TestClass]
public class StaticCollectionWorkflowTests
{
    [STATestMethod]
    public void PackageEditorChangeEntryLinkSynchronizesStaticMeshAndLightCollections()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("PECollectionLinks.pcc", MEGame.LE3);
        ExportEntry world = package.CreateExport("TheWorld", "World", indexed: false);
        ExportEntry level = package.CreateExport("PersistentLevel", "Level", world, indexed: false);
        ExportEntry smca1 = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticMeshCollectionActor), level, addToLevelActors: false);
        ExportEntry smca2 = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticMeshCollectionActor), level, addToLevelActors: false);
        ExportEntry slca1 = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticLightCollectionActor), level, addToLevelActors: false);
        ExportEntry slca2 = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticLightCollectionActor), level, addToLevelActors: false);

        Matrix4x4 meshTransform = Matrix4x4.CreateTranslation(new Vector3(12f, 34f, 56f));
        Matrix4x4 lightTransform = Matrix4x4.CreateTranslation(new Vector3(78f, 90f, 12f));
        ExportEntry smc = StaticCollectionActor.CreateStaticMeshComponentInCollection(smca1, transform: meshTransform);
        ExportEntry plc = StaticCollectionActor.CreateLightComponentInCollection(slca1, "PointLightComponent", transform: lightTransform);

        var window = new PackageEditorWindow();
        var changeLinkMethod = typeof(PackageEditorWindow).GetMethod("ChangeEntryLink", BindingFlags.Instance | BindingFlags.NonPublic)!;

        // Shift+drag / ChangeEntryLink between collections preserves transforms and updates both lists.
        changeLinkMethod.Invoke(window, [smc, smca2.UIndex]);
        Assert.AreEqual(smca2.UIndex, smc.idxLink);
        Assert.HasCount(0, ObjectBinary.From<StaticMeshCollectionActor>(smca1).Components);
        var smca2Bin = ObjectBinary.From<StaticMeshCollectionActor>(smca2);
        CollectionAssert.AreEqual(new[] { smc.UIndex }, smca2Bin.Components);
        Assert.AreEqual(meshTransform, smca2Bin.LocalToWorldTransforms.Single());

        // Move StaticMeshComponent out of collection to PersistentLevel.
        changeLinkMethod.Invoke(window, [smc, level.UIndex]);
        Assert.AreEqual(level.UIndex, smc.idxLink);
        Assert.HasCount(0, ObjectBinary.From<StaticMeshCollectionActor>(smca2).Components);

        // Move StaticMeshComponent back into smca1.
        changeLinkMethod.Invoke(window, [smc, smca1.UIndex]);
        Assert.AreEqual(smca1.UIndex, smc.idxLink);
        CollectionAssert.AreEqual(new[] { smc.UIndex }, ObjectBinary.From<StaticMeshCollectionActor>(smca1).Components);

        // Same for StaticLightCollectionActor.
        changeLinkMethod.Invoke(window, [plc, slca2.UIndex]);
        Assert.AreEqual(slca2.UIndex, plc.idxLink);
        Assert.HasCount(0, ObjectBinary.From<StaticLightCollectionActor>(slca1).Components);
        var slca2Bin = ObjectBinary.From<StaticLightCollectionActor>(slca2);
        CollectionAssert.AreEqual(new[] { plc.UIndex }, slca2Bin.Components);
        Assert.AreEqual(lightTransform, slca2Bin.LocalToWorldTransforms.Single());

        changeLinkMethod.Invoke(window, [plc, level.UIndex]);
        Assert.HasCount(0, ObjectBinary.From<StaticLightCollectionActor>(slca2).Components);
    }

    [STATestMethod]
    public void MetadataEditorLinkChangeSynchronizesStaticCollectionActors()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("MetadataCollectionLinks.pcc", MEGame.LE3);
        ExportEntry world = package.CreateExport("TheWorld", "World", indexed: false);
        ExportEntry level = package.CreateExport("PersistentLevel", "Level", world, indexed: false);
        ExportEntry smca1 = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticMeshCollectionActor), level, addToLevelActors: false);
        ExportEntry smca2 = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticMeshCollectionActor), level, addToLevelActors: false);
        ExportEntry slca = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticLightCollectionActor), level, addToLevelActors: false);

        Matrix4x4 meshTransform = Matrix4x4.CreateTranslation(new Vector3(5f, 10f, 15f));
        ExportEntry smc = StaticCollectionActor.CreateStaticMeshComponentInCollection(smca1, transform: meshTransform);
        ExportEntry spotLight = StaticCollectionActor.CreateLightComponentInCollection(slca, "SpotLightComponent");

        var loader = new EntryMetadataExportLoader();
        var commitLinkMethod = typeof(EntryMetadataExportLoader).GetMethod("TryCommitPackageLinkText", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            // Move StaticMeshComponent from smca1 -> smca2 via Metadata editor (shared by Package Editor and Level Editor).
            loader.LoadExport(smc);
            var linkTextBox = (TextBox)loader.FindName("InfoTab_PackageLinkUIndex_TextBox");
            linkTextBox.Text = smca2.UIndex.ToString();
            Assert.IsTrue((bool)commitLinkMethod.Invoke(loader, [false, true])!);

            Assert.AreEqual(smca2.UIndex, smc.idxLink);
            Assert.HasCount(0, ObjectBinary.From<StaticMeshCollectionActor>(smca1).Components);
            var smca2Bin = ObjectBinary.From<StaticMeshCollectionActor>(smca2);
            CollectionAssert.AreEqual(new[] { smc.UIndex }, smca2Bin.Components);
            Assert.AreEqual(meshTransform, smca2Bin.LocalToWorldTransforms.Single());

            // Move SpotLightComponent out of StaticLightCollectionActor to PersistentLevel via Metadata editor.
            loader.LoadExport(spotLight);
            linkTextBox.Text = level.UIndex.ToString();
            Assert.IsTrue((bool)commitLinkMethod.Invoke(loader, [false, true])!);
            Assert.AreEqual(level.UIndex, spotLight.idxLink);
            Assert.HasCount(0, ObjectBinary.From<StaticLightCollectionActor>(slca).Components);

            // Move SpotLightComponent back into StaticLightCollectionActor via Metadata editor.
            linkTextBox.Text = slca.UIndex.ToString();
            Assert.IsTrue((bool)commitLinkMethod.Invoke(loader, [false, true])!);
            Assert.AreEqual(slca.UIndex, spotLight.idxLink);
            CollectionAssert.AreEqual(new[] { spotLight.UIndex }, ObjectBinary.From<StaticLightCollectionActor>(slca).Components);
        }
        finally
        {
            loader.Dispose();
        }
    }

    [STATestMethod]
    public void QuickMetadataBarLinkChangeSynchronizesStaticCollectionActors()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("QuickMetadataCollectionLinks.pcc", MEGame.LE3);
        ExportEntry world = package.CreateExport("TheWorld", "World", indexed: false);
        ExportEntry level = package.CreateExport("PersistentLevel", "Level", world, indexed: false);
        ExportEntry smca1 = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticMeshCollectionActor), level, addToLevelActors: false);
        ExportEntry smca2 = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticMeshCollectionActor), level, addToLevelActors: false);
        ExportEntry slca = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticLightCollectionActor), level, addToLevelActors: false);

        Matrix4x4 transform = Matrix4x4.CreateTranslation(new Vector3(1f, 2f, 3f));
        ExportEntry smc = StaticCollectionActor.CreateStaticMeshComponentInCollection(smca1, transform: transform);
        ExportEntry dirLight = StaticCollectionActor.CreateLightComponentInCollection(slca, "DirectionalLightComponent");

        var interpreter = new InterpreterExportLoader();
        var linkTextBox = (TextBox)interpreter.FindName("QuickMetadata_LinkUIndex_TextBox");
        try
        {
            interpreter.LoadExport(smc);
            linkTextBox.Text = smca2.UIndex.ToString();
            Assert.IsTrue(interpreter.TryCommitQuickMetadataLink(false));
            Assert.AreEqual(smca2.UIndex, smc.idxLink);
            Assert.HasCount(0, ObjectBinary.From<StaticMeshCollectionActor>(smca1).Components);
            var smca2Bin = ObjectBinary.From<StaticMeshCollectionActor>(smca2);
            CollectionAssert.AreEqual(new[] { smc.UIndex }, smca2Bin.Components);
            Assert.AreEqual(transform, smca2Bin.LocalToWorldTransforms.Single());

            interpreter.LoadExport(dirLight);
            linkTextBox.Text = level.UIndex.ToString();
            Assert.IsTrue(interpreter.TryCommitQuickMetadataLink(false));
            Assert.AreEqual(level.UIndex, dirLight.idxLink);
            Assert.HasCount(0, ObjectBinary.From<StaticLightCollectionActor>(slca).Components);

            linkTextBox.Text = slca.UIndex.ToString();
            Assert.IsTrue(interpreter.TryCommitQuickMetadataLink(false));
            Assert.AreEqual(slca.UIndex, dirLight.idxLink);
            CollectionAssert.AreEqual(new[] { dirLight.UIndex }, ObjectBinary.From<StaticLightCollectionActor>(slca).Components);
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void TreeViewEntryExposesInlineCollectionAddFlags()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("TreeViewCollectionButtons.pcc", MEGame.LE3);
        ExportEntry world = package.CreateExport("TheWorld", "World", indexed: false);
        ExportEntry level = package.CreateExport("PersistentLevel", "Level", world, indexed: false);
        ExportEntry smca = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticMeshCollectionActor), level, addToLevelActors: false);
        ExportEntry slca = StaticCollectionActor.CreateBlankCollectionActor(package, nameof(StaticLightCollectionActor), level, addToLevelActors: false);
        ExportEntry smc = StaticCollectionActor.CreateStaticMeshComponentInCollection(smca);

        var levelNode = new LegendaryExplorer.SharedUI.TreeViewEntry(level);
        var smcaNode = new LegendaryExplorer.SharedUI.TreeViewEntry(smca);
        var slcaNode = new LegendaryExplorer.SharedUI.TreeViewEntry(slca);
        var smcNode = new LegendaryExplorer.SharedUI.TreeViewEntry(smc);

        Assert.IsTrue(levelNode.CanAddLevelCollection);
        Assert.IsFalse(levelNode.CanAddCollectionComponent);

        Assert.IsTrue(smcaNode.CanAddCollectionComponent);
        Assert.IsFalse(smcaNode.CanAddLevelCollection);
        Assert.AreEqual("Add StaticMeshComponent to collection", smcaNode.AddCollectionComponentToolTip);

        Assert.IsTrue(slcaNode.CanAddCollectionComponent);
        Assert.IsFalse(slcaNode.CanAddLevelCollection);
        Assert.AreEqual("Add LightComponent to collection", slcaNode.AddCollectionComponentToolTip);

        Assert.IsFalse(smcNode.CanAddCollectionComponent);
        Assert.IsFalse(smcNode.CanAddLevelCollection);
    }
}
