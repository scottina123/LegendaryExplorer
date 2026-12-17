using System;
using System.IO;
using System.Threading.Tasks;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.AssetDatabase;

[TestClass]
public class ConversationOwnerFriendlyNameResolverTests
{
    [ClassInitialize]
    public static void ClassInit(TestContext _)
    {
        LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);
    }

    [TestMethod]
    public async Task Resolver_RespectsGlobalSettingAndWorksWithoutAssetDatabase()
    {
        bool originalSetting = Settings.Global_UseOwnerFriendlyNames;
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_owner_resolver_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string pkgPath = Path.Combine(tempDir, "BioD_ResolverTest.pcc");
            using IMEPackage pcc = MEPackageHandler.CreateAndOpenPackage(pkgPath, MEGame.LE3);

            ImportEntry sfxGamePkg = AddImport(pcc, null, "SFXGame", "Core", "Package");
            ImportEntry bioConvClass = AddImport(pcc, sfxGamePkg, "BioConversation", "Core", "Class");
            ImportEntry startConvClass = AddImport(pcc, sfxGamePkg, "SFXSeqAct_StartConversation", "Core", "Class");
            ImportEntry findByTagClass = AddImport(pcc, sfxGamePkg, "BioSeqVar_ObjectFindByTag", "Core", "Class");

            var convExport = new ExportEntry(pcc, null, "test_owner_dlg") { Class = bioConvClass };
            pcc.AddExport(convExport);
            convExport.WriteProperties(new PropertyCollection
            {
                new ArrayProperty<NameProperty>([new NameProperty("hench_ashley"), new NameProperty("hench_kaidan")], "m_aSpeakerList")
            });

            var ownerVar = new ExportEntry(pcc, null, "BioSeqVar_ObjectFindByTag_0") { Class = findByTagClass };
            pcc.AddExport(ownerVar);
            ownerVar.WriteProperties(new PropertyCollection
            {
                new NameProperty("hench_liara", "m_sObjectTagToFind")
            });

            var linkProps = new PropertyCollection
            {
                new StrProperty("Owner", "LinkDesc"),
                new ArrayProperty<ObjectProperty>([new ObjectProperty(ownerVar.UIndex)], "LinkedVariables")
            };
            var startConv = new ExportEntry(pcc, null, "SFXSeqAct_StartConversation_0") { Class = startConvClass };
            pcc.AddExport(startConv);
            startConv.WriteProperties(new PropertyCollection
            {
                new ObjectProperty(convExport.UIndex, "Conv"),
                new ArrayProperty<StructProperty>([new StructProperty("SeqVarLink", linkProps)], "VariableLinks")
            });

            // Setting OFF: returns no owner friendly name
            Settings.Global_UseOwnerFriendlyNames = false;
            Assert.IsTrue(ConversationOwnerFriendlyNameResolver.TryGetConversationOwnerFriendlyName(convExport, out string disabledOwner));
            Assert.IsNull(disabledOwner);
            Assert.AreEqual("owner", ConversationOwnerFriendlyNameResolver.GetConversationOwnerDisplayName(convExport));
            Assert.AreEqual(convExport.InstancedFullPath, ConversationOwnerFriendlyNameResolver.GetEntryDisplayText(convExport));
            Assert.IsNull(await ConversationOwnerFriendlyNameResolver.ResolveConversationOwnerFriendlyNameAsync(convExport));

            // Setting ON: resolves directly from package with no AssetDB scan
            Settings.Global_UseOwnerFriendlyNames = true;
            Assert.IsTrue(ConversationOwnerFriendlyNameResolver.TryGetConversationOwnerFriendlyName(convExport, out string enabledOwner));
            Assert.AreEqual("hench_liara", enabledOwner);
            Assert.AreEqual("owner (hench_liara)", ConversationOwnerFriendlyNameResolver.GetConversationOwnerDisplayName(convExport));
            Assert.AreEqual($"{convExport.InstancedFullPath} [owner (hench_liara)]", ConversationOwnerFriendlyNameResolver.GetEntryDisplayText(convExport));

            // Cached speaker extraction avoids O(N^2) re-parsing
            var props = convExport.GetProperties();
            var speakers = ConversationOwnerFriendlyNameResolver.ExtractSpeakerNames(props, MEGame.LE3);
            Assert.AreEqual(2, speakers.Count);
            Assert.AreEqual("hench_ashley", speakers[0]);
            Assert.AreEqual("hench_kaidan", speakers[1]);

            string ownerDisplay = ConversationOwnerFriendlyNameResolver.GetConversationOwnerDisplayName(convExport);
            Assert.AreEqual("None", ConversationOwnerFriendlyNameResolver.GetConversationSpeakerDisplay(convExport, -3, speakers, ownerDisplay));
            Assert.AreEqual("player", ConversationOwnerFriendlyNameResolver.GetConversationSpeakerDisplay(convExport, -2, speakers, ownerDisplay));
            Assert.AreEqual("owner (hench_liara)", ConversationOwnerFriendlyNameResolver.GetConversationSpeakerDisplay(convExport, -1, speakers, ownerDisplay));
            Assert.AreEqual("hench_ashley", ConversationOwnerFriendlyNameResolver.GetConversationSpeakerDisplay(convExport, 0, speakers, ownerDisplay));
            Assert.AreEqual("hench_kaidan", ConversationOwnerFriendlyNameResolver.GetConversationSpeakerDisplay(convExport, 1, speakers, ownerDisplay));
        }
        finally
        {
            Settings.Global_UseOwnerFriendlyNames = originalSetting;
            ConversationOwnerTagResolver.ClearExternalFileCache();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static ImportEntry AddImport(IMEPackage pcc, IEntry parent, string objectName, string packageFile, string className)
    {
        var import = new ImportEntry(pcc, parent, objectName)
        {
            PackageFile = packageFile,
            ClassName = className
        };
        pcc.AddImport(import);
        return import;
    }
}
