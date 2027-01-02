using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.TLK;
using LegendaryExplorerCore.TLK.ME1;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.SharedUI;

[TestClass]
public class TreeViewEntryTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void FlattenTreeReturnsDepthFirstSublinkOrder()
    {
        var root = new TreeViewEntry(null, "root");
        var first = new TreeViewEntry(null, "first") { Parent = root };
        var second = new TreeViewEntry(null, "second") { Parent = root };
        var firstChild = new TreeViewEntry(null, "first child") { Parent = first };
        var firstGrandchild = new TreeViewEntry(null, "first grandchild") { Parent = firstChild };
        var secondChild = new TreeViewEntry(null, "second child") { Parent = second };

        root.Sublinks.Add(first);
        root.Sublinks.Add(second);
        first.Sublinks.Add(firstChild);
        firstChild.Sublinks.Add(firstGrandchild);
        second.Sublinks.Add(secondChild);

        List<TreeViewEntry> flattened = root.FlattenTree();

        CollectionAssert.AreEqual(
            new[] { root, first, firstChild, firstGrandchild, second, secondChild },
            flattened);
    }

    [TestMethod]
    public void EmitterSubtitleShowsLinkedParticleSystemTemplateName()
    {
        bool previousSetting = Settings.PackageEditor_ShowTreeEntrySubText;
        try
        {
            Settings.PackageEditor_ShowTreeEntrySubText = true;
            using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("EmitterSubtitleTest.pcc", MEGame.LE3);
            ExportEntry particleSystem = package.CreateExport("PS_Afterlife_Smoke", "ParticleSystem", indexed: false);
            ExportEntry component = package.CreateExport("ParticleSystemComponent_0", "ParticleSystemComponent", indexed: false);
            ExportEntry emitter = package.CreateExport("Emitter_0", "Emitter", indexed: false);
            component.WriteProperty(new ObjectProperty(particleSystem, "Template"));
            emitter.WriteProperty(new ObjectProperty(component, "ParticleSystemComponent"));
            emitter.WriteProperty(new NameProperty("Emitter", "Tag"));

            using var treeEntry = new TreeViewEntry(emitter);

            Assert.AreEqual("PS_Afterlife_Smoke", treeEntry.SubText);
        }
        finally
        {
            Settings.PackageEditor_ShowTreeEntrySubText = previousSetting;
        }
    }

    [TestMethod]
    public void StaticMeshActorAndComponentSubtitlesShowReferencedMeshName()
    {
        bool previousSetting = Settings.PackageEditor_ShowTreeEntrySubText;
        try
        {
            Settings.PackageEditor_ShowTreeEntrySubText = true;
            using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("StaticMeshSubtitleTest.pcc", MEGame.LE3);
            ExportEntry staticMesh = package.CreateExport("BIOG_Example_StaticMesh", "StaticMesh", indexed: false);
            ExportEntry component = package.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", indexed: false);
            ExportEntry actor = package.CreateExport("StaticMeshActor_0", "StaticMeshActor", indexed: false);
            component.WriteProperty(new ObjectProperty(staticMesh, "StaticMesh"));
            actor.WriteProperty(new ObjectProperty(component, "StaticMeshComponent"));

            using var componentTreeEntry = new TreeViewEntry(component);
            using var actorTreeEntry = new TreeViewEntry(actor);

            Assert.AreEqual("BIOG_Example_StaticMesh", componentTreeEntry.SubText);
            Assert.AreEqual("BIOG_Example_StaticMesh", actorTreeEntry.SubText);
        }
        finally
        {
            Settings.PackageEditor_ShowTreeEntrySubText = previousSetting;
        }
    }

    [TestMethod]
    [DataRow("SFXStuntActor", null, "ActorTemplate\nInherited: inherited_actor_tag")]
    [DataRow("BioStage", "None", "ActorTemplate\nInherited: inherited_actor_tag")]
    [DataRow("SFXStuntActor", "actor_tag", "actor_tag\nActorTemplate")]
    [DataRow("BioStage", "inherited_actor_tag", "inherited_actor_tag\nActorTemplate")]
    public void PersistentActorOnlyShowsInheritedTagWhenItsOwnTagIsMissing(string className, string ownTag, string expected)
    {
        using var subtitles = new SubtitleTestSettings();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InheritedActorTagTest.pcc", MEGame.LE1);
        ExportEntry level = CreateSubtitleExport(package, "PersistentLevel", "Level");
        ExportEntry archetype = CreateSubtitleExport(package, "ActorTemplate", className);
        ExportEntry actor = CreateSubtitleExport(package, "Actor", className, level);
        archetype.WriteProperty(new NameProperty("inherited_actor_tag", "Tag"));
        actor.Archetype = archetype;
        if (ownTag != null)
        {
            actor.WriteProperty(new NameProperty(ownTag, "Tag"));
        }

        using var treeEntry = new TreeViewEntry(actor);

        Assert.AreEqual(expected, treeEntry.SubText);
    }

    [TestMethod]
    public void TreeViewEntryHidesUseModuleGameNameWhenTagTlkResolvesAndFallsBackWhenUnresolved()
    {
        using var subtitles = new SubtitleTestSettings();
        using var tagDb = new TagDatabaseTestScope(new Dictionary<string, int>
        {
            ["global_hackett"] = 692097,
            ["inherited_actor_tag"] = 692098
        });
        using IMEPackage package = CreateGameNamePackage();
        ExportEntry level = CreateSubtitleExport(package, "PersistentLevel", "Level");
        ExportEntry actorArchetype = CreateSubtitleExport(package, "ActorTemplate", "SFXStuntActor");
        ExportEntry resolvedActor = CreateSubtitleExport(package, "ResolvedActor", "SFXStuntActor", level);
        ExportEntry resolvedModule = CreateSubtitleExport(package, "ResolvedUseModule", "SFXSimpleUseModule", resolvedActor);
        resolvedActor.Archetype = actorArchetype;
        resolvedActor.WriteProperty(new NameProperty("global_hackett", "Tag"));
        resolvedModule.WriteProperty(new StringRefProperty(692099, "m_srGameName"));
        resolvedActor.WriteProperty(new ArrayProperty<ObjectProperty>([new ObjectProperty(resolvedModule)], "Modules"));

        // When the tag's TLK string resolves, hide the use-module game name.
        using var resolvedActorTreeEntry = new TreeViewEntry(resolvedActor);
        Assert.AreEqual("global_hackett (Admiral Hackett)\nActorTemplate", resolvedActorTreeEntry.SubText);

        // When a module has no tag (or an unresolved tag), fall back to m_srGameName.
        using var resolvedModuleTreeEntry = new TreeViewEntry(resolvedModule);
        Assert.AreEqual("\"Unused Module Game Name\"", resolvedModuleTreeEntry.SubText);

        // When an actor has an unresolved tag, show the tag AND fall back to the use-module game name underneath.
        ExportEntry unresolvedActor = CreateSubtitleExport(package, "UnresolvedActor", "SFXStuntActor", level);
        ExportEntry unresolvedModule = CreateSubtitleExport(package, "UnresolvedUseModule", "SFXSimpleUseModule", unresolvedActor);
        unresolvedActor.Archetype = actorArchetype;
        unresolvedActor.WriteProperty(new NameProperty("unknown_custom_tag", "Tag"));
        unresolvedModule.WriteProperty(new StringRefProperty(692099, "m_srGameName"));
        unresolvedActor.WriteProperty(new ArrayProperty<ObjectProperty>([new ObjectProperty(unresolvedModule)], "Modules"));

        using var unresolvedActorTreeEntry = new TreeViewEntry(unresolvedActor);
        Assert.AreEqual("unknown_custom_tag\n\"Unused Module Game Name\"\nActorTemplate", unresolvedActorTreeEntry.SubText);

        // When an actor has an inherited tag whose TLK string resolves, also hide the use-module game name.
        ExportEntry inheritedActor = CreateSubtitleExport(package, "InheritedActor", "SFXStuntActor", level);
        ExportEntry inheritedModule = CreateSubtitleExport(package, "InheritedUseModule", "SFXSimpleUseModule", inheritedActor);
        actorArchetype.WriteProperty(new NameProperty("inherited_actor_tag", "Tag"));
        inheritedActor.Archetype = actorArchetype;
        inheritedModule.WriteProperty(new StringRefProperty(692099, "m_srGameName"));
        inheritedActor.WriteProperty(new ArrayProperty<ObjectProperty>([new ObjectProperty(inheritedModule)], "Modules"));
        using var inheritedTreeEntry = new TreeViewEntry(inheritedActor);

        Assert.AreEqual("ActorTemplate\nInherited: inherited_actor_tag (Inherited Character)", inheritedTreeEntry.SubText);
    }

    [TestMethod]
    public void TreeViewEntryShowsTlkStringNextToFindActorGroupNameAndFindByTag()
    {
        using var subtitles = new SubtitleTestSettings();
        using var tagDb = new TagDatabaseTestScope(new Dictionary<string, int>
        {
            ["global_hackett"] = 692097
        });
        using IMEPackage package = CreateGameNamePackage();
        ExportEntry group = CreateSubtitleExport(package, "InterpGroup_0", "InterpGroup");
        group.WriteProperty(new NameProperty("global_hackett", "m_nmSFXFindActor"));
        group.WriteProperty(new NameProperty("global_hackett", "GroupName"));

        using var groupTreeEntry = new TreeViewEntry(group);

        Assert.AreEqual("global_hackett (Admiral Hackett)\nglobal_hackett (Admiral Hackett)", groupTreeEntry.SubText);
    }

    [TestMethod]
    public void InterpreterShowsTlkStringNextToTagPropertiesAndIgnoresNonTagProperties()
    {
        using var tagDb = new TagDatabaseTestScope(new Dictionary<string, int>
        {
            ["global_hackett"] = 692097,
            ["Up"] = 692098,
            ["None"] = 692099
        });
        using IMEPackage package = CreateGameNamePackage();
        ExportEntry actor = CreateSubtitleExport(package, "Actor", "SFXStuntActor");
        var parent = new UPropertyTreeViewEntry { AttachedExport = actor };

        var tagProp = new NameProperty("global_hackett", "Tag");
        UPropertyTreeViewEntry tagEntry = InterpreterExportLoader.GenerateUPropertyTreeViewEntry(tagProp, parent, actor);
        Assert.AreEqual("global_hackett (Admiral Hackett)", tagEntry.ParsedValue);

        var findTagStrProp = new StrProperty("global_hackett", "m_sObjectTagToFind");
        UPropertyTreeViewEntry findTagStrEntry = InterpreterExportLoader.GenerateUPropertyTreeViewEntry(findTagStrProp, parent, actor);
        Assert.AreEqual("Admiral Hackett", findTagStrEntry.ParsedValue);

        var speakerArray = new ArrayProperty<NameProperty>([new NameProperty("global_hackett")], "m_aSpeakerList");
        var speakerArrayNode = new UPropertyTreeViewEntry { AttachedExport = actor, Property = speakerArray };
        UPropertyTreeViewEntry speakerItemEntry = InterpreterExportLoader.GenerateUPropertyTreeViewEntry(speakerArray[0], speakerArrayNode, actor);
        Assert.AreEqual("global_hackett (Admiral Hackett)", speakerItemEntry.ParsedValue);

        var stageProp = new NameProperty("Up", "StageMark");
        UPropertyTreeViewEntry stageEntry = InterpreterExportLoader.GenerateUPropertyTreeViewEntry(stageProp, parent, actor);
        Assert.AreEqual("Up", stageEntry.ParsedValue);

        var noneTagProp = new NameProperty("None", "Tag");
        UPropertyTreeViewEntry noneEntry = InterpreterExportLoader.GenerateUPropertyTreeViewEntry(noneTagProp, parent, actor);
        Assert.AreEqual("None", noneEntry.ParsedValue);
    }

    [TestMethod]
    public void ActorTagLookupFormatsAndFiltersCorrectly()
    {
        using var tagDb = new TagDatabaseTestScope(new Dictionary<string, int>
        {
            ["global_hackett"] = 692097,
            ["EDI"] = 692100,
            ["None"] = 692099
        });
        using IMEPackage package = CreateGameNamePackage();

        Assert.AreEqual("global_hackett (Admiral Hackett)", ActorTagLookup.FormatTag("global_hackett", package));
        Assert.AreEqual("global_hackett - Admiral Hackett", ActorTagLookup.FormatTagInline("global_hackett", package));
        Assert.AreEqual("owner (global_hackett - Admiral Hackett)", ActorTagLookup.FormatOwnerTag("global_hackett", package));
        Assert.AreEqual("EDI", ActorTagLookup.FormatTag("EDI", package));
        Assert.AreEqual("None", ActorTagLookup.FormatTag("None", package));

        Assert.IsTrue(ActorTagLookup.IsTagPropertyName("Tag"));
        Assert.IsTrue(ActorTagLookup.IsTagPropertyName("m_sObjectTagToFind"));
        Assert.IsTrue(ActorTagLookup.IsTagPropertyName("m_nmSFXFindActor"));
        Assert.IsTrue(ActorTagLookup.IsTagPropertyName("m_aSpeakerList"));
        Assert.IsTrue(ActorTagLookup.IsTagPropertyName("sSpeakerTag"));
        Assert.IsFalse(ActorTagLookup.IsTagPropertyName("BioStage"));
        Assert.IsFalse(ActorTagLookup.IsTagPropertyName("StageMark"));
        Assert.IsFalse(ActorTagLookup.IsTagPropertyName("Percentage"));
    }

    private static ExportEntry CreateSubtitleExport(IMEPackage package, string name, string className, IEntry parent = null)
    {
        // These synthetic imports keep the fixtures independent of installed game packages.
        package.GetEntryOrAddImport($"SubtitleTestClasses.{className}", "Class");
        return package.CreateExport(name, className, parent, indexed: false);
    }

    private static IMEPackage CreateGameNamePackage()
    {
        IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("GameNameSubtitleTest.pcc", MEGame.LE1);
        ExportEntry talkFile = package.CreateExport("tlk", "BioTlkFile", indexed: false);
        var compressor = new HuffmanCompression();
        compressor.LoadInputData([
            new TLKStringRef(692097, "Admiral Hackett"),
            new TLKStringRef(692098, "Inherited Character"),
            new TLKStringRef(692099, "Unused Module Game Name"),
            new TLKStringRef(692100, "EDI")]);
        compressor.SerializeTalkfileToExport(talkFile);
        package.LocalTalkFiles.Clear();
        package.LocalTalkFiles.Add(new ME1TalkFile(talkFile));
        return package;
    }

    private sealed class TagDatabaseTestScope : IDisposable
    {
        public TagDatabaseTestScope(IReadOnlyDictionary<string, int> entries) =>
            ActorTagLookup.SetTagDatabaseForTesting(entries);

        public void Dispose() => ActorTagLookup.ResetTagDatabaseForTesting();
    }

    private sealed class SubtitleTestSettings : IDisposable
    {
        private readonly bool _previousShowSubtitles = Settings.PackageEditor_ShowTreeEntrySubText;
        private readonly bool _previousParseUnknownArraysAsObjects = LegendaryExplorerCoreLibSettings.Instance.ParseUnknownArrayTypesAsObject;

        public SubtitleTestSettings()
        {
            Settings.PackageEditor_ShowTreeEntrySubText = true;
            // The LE1 fixtures use synthetic SFX classes so their module references have no game metadata.
            LegendaryExplorerCoreLibSettings.Instance.ParseUnknownArrayTypesAsObject = true;
        }

        public void Dispose()
        {
            Settings.PackageEditor_ShowTreeEntrySubText = _previousShowSubtitles;
            LegendaryExplorerCoreLibSettings.Instance.ParseUnknownArrayTypesAsObject = _previousParseUnknownArraysAsObjects;
        }
    }

    [TestMethod]
    public void InterpreterObjectReferenceShowsMeshUsedByStaticMeshComponentSubclass()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("StaticMeshInterpreterTest.pcc", MEGame.LE3);
        ExportEntry staticMesh = package.CreateExport("BIOG_Example_StaticMesh", "StaticMesh", indexed: false);
        ExportEntry component = package.CreateExport("FracturedStaticMeshComponent_0", "FracturedStaticMeshComponent", indexed: false);
        ExportEntry actor = package.CreateExport("StaticMeshActor_0", "StaticMeshActor", indexed: false);
        component.WriteProperty(new ObjectProperty(staticMesh, "StaticMesh"));
        var componentProperty = new ObjectProperty(component, "StaticMeshComponent");

        var parent = new UPropertyTreeViewEntry { AttachedExport = actor };
        UPropertyTreeViewEntry propertyEntry = InterpreterExportLoader.GenerateUPropertyTreeViewEntry(
            componentProperty,
            parent,
            actor);

        StringAssert.Contains(propertyEntry.EditableValue, "(BIOG_Example_StaticMesh)");
    }
}
