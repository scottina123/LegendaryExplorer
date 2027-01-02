using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorerCore.Tests
{
    [TestClass]
    public class ConversationOwnerTagResolverTests
    {
        [ClassInitialize]
        public static void ClassInit(TestContext _)
        {
            LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);
        }

        [TestMethod]
        public void SpeakerExtended_DisplayName_IgnoresNoDataCaseInsensitively()
        {
            var upperNoData = new SpeakerExtended(-1, "owner") { FriendlyName = "No Data" };
            var lowerNoData = new SpeakerExtended(-1, "owner") { FriendlyName = "No data" };
            var resolved = new SpeakerExtended(-1, "owner") { FriendlyName = "hench_liara" };
            var regularSpeaker = new SpeakerExtended(0, "hench_garrus") { FriendlyName = "\"Garrus\"" };
            var identicalSpeaker = new SpeakerExtended(1, "EDI") { FriendlyName = "\"EDI\"" };

            Assert.AreEqual("owner", upperNoData.DisplayName);
            Assert.AreEqual("owner", lowerNoData.DisplayName);
            Assert.AreEqual("owner (hench_liara)", resolved.DisplayName);
            Assert.AreEqual("hench_garrus (Garrus)", regularSpeaker.DisplayName);
            Assert.AreEqual("EDI", identicalSpeaker.DisplayName);
        }

        [TestMethod]
        public void IsRelatedSiblingFileName_RejectsGenericBioDPrefixAndUnrelatedLevels()
        {
            string baseNoExt = "BioD_CitHub_002";
            string[] baseSegments = baseNoExt.Split('_');
            var convTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "anderson" };

            Assert.IsFalse(ConversationOwnerTagResolver.IsRelatedSiblingFileName(
                baseNoExt, baseSegments, "BioD_End001_010", convTokens, out _),
                "Unrelated BioD_* files must never match solely on BioD_ prefix");

            Assert.IsFalse(ConversationOwnerTagResolver.IsRelatedSiblingFileName(
                baseNoExt, baseSegments, "BioD_CitHub_005", convTokens, out _),
                "Unrelated sub-level without conversation token match must not be scanned");

            Assert.IsFalse(ConversationOwnerTagResolver.IsRelatedSiblingFileName(
                baseNoExt, baseSegments, "BioD_CitHub_002_LOC_INT", convTokens, out _),
                "Localized files should not be scanned as base level siblings");

            Assert.IsTrue(ConversationOwnerTagResolver.IsRelatedSiblingFileName(
                baseNoExt, baseSegments, "BioD_CitHub_002_Dlg", convTokens, out int dlgScore),
                "Same sub-level dialogue sibling should match");
            Assert.IsTrue(dlgScore > 0);

            Assert.IsTrue(ConversationOwnerTagResolver.IsRelatedSiblingFileName(
                baseNoExt, baseSegments, "BioD_CitHub_Anderson", convTokens, out int tokenScore),
                "Same area file matching conversation token should match");
            Assert.IsTrue(tokenScore > 0);
        }

        [TestMethod]
        public void TryGetOwnerTagForConversation_ResolvesInPackageWithoutSiblingOrAssetDB()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"lec_owner_inpkg_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            try
            {
                string pkgPath = Path.Combine(tempDir, "BioD_Nor_203b.pcc");
                using IMEPackage pcc = MEPackageHandler.CreateAndOpenPackage(pkgPath, MEGame.LE3);

                ImportEntry enginePkg = AddImport(pcc, null, "Engine", "Core", "Package");
                ImportEntry sfxGamePkg = AddImport(pcc, null, "SFXGame", "Core", "Package");
                ImportEntry bioConvClass = AddImport(pcc, sfxGamePkg, "BioConversation", "Core", "Class");
                ImportEntry startConvClass = AddImport(pcc, sfxGamePkg, "SFXSeqAct_StartConversation", "Core", "Class");
                ImportEntry findByTagClass = AddImport(pcc, sfxGamePkg, "BioSeqVar_ObjectFindByTag", "Core", "Class");
                ImportEntry seqVarObjClass = AddImport(pcc, enginePkg, "SeqVar_Object", "Core", "Class");
                ImportEntry stuntActorClass = AddImport(pcc, sfxGamePkg, "SFXStuntActor", "Core", "Class");
                ImportEntry seqClass = AddImport(pcc, enginePkg, "Sequence", "Core", "Class");

                var mainSeq = new ExportEntry(pcc, null, "Main_Sequence") { Class = seqClass };
                pcc.AddExport(mainSeq);
                mainSeq.WriteProperties(new PropertyCollection());

                var convFindByTag = new ExportEntry(pcc, null, "nor_liara_dlg") { Class = bioConvClass };
                pcc.AddExport(convFindByTag);
                convFindByTag.WriteProperties(new PropertyCollection());

                var ownerFindVar = new ExportEntry(pcc, mainSeq, "BioSeqVar_ObjectFindByTag_0") { Class = findByTagClass };
                pcc.AddExport(ownerFindVar);
                ownerFindVar.WriteProperties(new PropertyCollection
                {
                    new NameProperty("hench_liara", "m_sObjectTagToFind")
                });

                var startConv1 = new ExportEntry(pcc, mainSeq, "SFXSeqAct_StartConversation_0") { Class = startConvClass };
                pcc.AddExport(startConv1);
                startConv1.WriteProperties(BuildStartConversationProps(convFindByTag.UIndex, ownerFindVar.UIndex));

                // Second conversation using SeqVar_Object -> Actor Tag
                var convObjVar = new ExportEntry(pcc, null, "nor_garrus_dlg") { Class = bioConvClass };
                pcc.AddExport(convObjVar);
                convObjVar.WriteProperties(new PropertyCollection());

                var actor = new ExportEntry(pcc, null, "SFXStuntActor_0") { Class = stuntActorClass };
                pcc.AddExport(actor);
                actor.WriteProperties(new PropertyCollection
                {
                    new NameProperty("hench_garrus", "Tag")
                });

                var ownerObjVar = new ExportEntry(pcc, mainSeq, "SeqVar_Object_0") { Class = seqVarObjClass };
                pcc.AddExport(ownerObjVar);
                ownerObjVar.WriteProperties(new PropertyCollection
                {
                    new ObjectProperty(actor.UIndex, "ObjValue")
                });

                var startConv2 = new ExportEntry(pcc, mainSeq, "SFXSeqAct_StartConversation_1") { Class = startConvClass };
                pcc.AddExport(startConv2);
                startConv2.WriteProperties(BuildStartConversationProps(convObjVar.UIndex, ownerObjVar.UIndex));

                // Fast non-blocking lookup resolves immediately without sibling I/O or AssetDB
                Assert.IsTrue(ConversationOwnerTagResolver.TryGetOwnerTagForConversation(
                    pcc, "nor_liara_dlg", allowSiblingFileScan: false, out string liaraOwner));
                Assert.AreEqual("hench_liara", liaraOwner);

                Assert.IsTrue(ConversationOwnerTagResolver.TryGetOwnerTagForConversation(
                    pcc, "nor_garrus_dlg", allowSiblingFileScan: false, out string garrusOwner));
                Assert.AreEqual("hench_garrus", garrusOwner);

                // Verify invalidation picks up edited owner tag immediately
                ownerFindVar.WriteProperty(new NameProperty("hench_tali", "m_sObjectTagToFind"));
                ConversationOwnerTagResolver.InvalidatePackage(pcc);
                Assert.IsTrue(ConversationOwnerTagResolver.TryGetOwnerTagForConversation(
                    pcc, "nor_liara_dlg", allowSiblingFileScan: false, out string updatedOwner));
                Assert.AreEqual("hench_tali", updatedOwner);
            }
            finally
            {
                ConversationOwnerTagResolver.ClearExternalFileCache();
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [TestMethod]
        public void TryGetOwnerTagForConversation_ResolvesLocalizedFileFromBaseSiblingViaLazyScan()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"lec_owner_loc_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            try
            {
                string basePath = Path.Combine(tempDir, "BioD_Nor_203b.pcc");
                string locPath = Path.Combine(tempDir, "BioD_Nor_203b_LOC_INT.pcc");

                // Base package contains StartConversation + Owner var
                using (IMEPackage basePcc = MEPackageHandler.CreateAndOpenPackage(basePath, MEGame.LE3))
                {
                    ImportEntry sfxGamePkg = AddImport(basePcc, null, "SFXGame", "Core", "Package");
                    ImportEntry bioConvClass = AddImport(basePcc, sfxGamePkg, "BioConversation", "Core", "Class");
                    ImportEntry startConvClass = AddImport(basePcc, sfxGamePkg, "SFXSeqAct_StartConversation", "Core", "Class");
                    ImportEntry findByTagClass = AddImport(basePcc, sfxGamePkg, "BioSeqVar_ObjectFindByTag", "Core", "Class");

                    var convImport = new ExportEntry(basePcc, null, "nor_edi_dlg") { Class = bioConvClass };
                    basePcc.AddExport(convImport);
                    convImport.WriteProperties(new PropertyCollection());

                    var ownerVar = new ExportEntry(basePcc, null, "BioSeqVar_ObjectFindByTag_0") { Class = findByTagClass };
                    basePcc.AddExport(ownerVar);
                    ownerVar.WriteProperties(new PropertyCollection
                    {
                        new NameProperty("hench_edi", "m_sObjectTagToFind")
                    });

                    var startConv = new ExportEntry(basePcc, null, "SFXSeqAct_StartConversation_0") { Class = startConvClass };
                    basePcc.AddExport(startConv);
                    startConv.WriteProperties(BuildStartConversationProps(convImport.UIndex, ownerVar.UIndex));

                    basePcc.Save();
                }

                // Localized package only contains the BioConversation export (no StartConversation)
                using (IMEPackage locPcc = MEPackageHandler.CreateAndOpenPackage(locPath, MEGame.LE3))
                {
                    ImportEntry sfxGamePkg = AddImport(locPcc, null, "SFXGame", "Core", "Package");
                    ImportEntry bioConvClass = AddImport(locPcc, sfxGamePkg, "BioConversation", "Core", "Class");

                    var convExport = new ExportEntry(locPcc, null, "nor_edi_dlg") { Class = bioConvClass };
                    locPcc.AddExport(convExport);
                    convExport.WriteProperties(new PropertyCollection());
                    locPcc.Save();

                    // Non-blocking UI path must NOT touch disk yet
                    Assert.IsFalse(ConversationOwnerTagResolver.TryGetOwnerTagForConversation(
                        locPcc, "nor_edi_dlg", allowSiblingFileScan: false, out string beforeScan));
                    Assert.IsNull(beforeScan);

                    // Background sibling scan resolves from BioD_Nor_203b.pcc via lazy scan (no AssetDB)
                    Assert.IsTrue(ConversationOwnerTagResolver.TryGetOwnerTagForConversation(
                        locPcc, "nor_edi_dlg", allowSiblingFileScan: true, out string afterScan));
                    Assert.AreEqual("hench_edi", afterScan);

                    // Subsequent non-blocking UI lookup hits cache immediately
                    Assert.IsTrue(ConversationOwnerTagResolver.TryGetOwnerTagForConversation(
                        locPcc, "nor_edi_dlg", allowSiblingFileScan: false, out string cached));
                    Assert.AreEqual("hench_edi", cached);
                }
            }
            finally
            {
                ConversationOwnerTagResolver.ClearExternalFileCache();
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        private static PropertyCollection BuildStartConversationProps(int convUIndex, int ownerVarUIndex)
        {
            var linkProps = new PropertyCollection
            {
                new StrProperty("Owner", "LinkDesc"),
                new ArrayProperty<ObjectProperty>([new ObjectProperty(ownerVarUIndex)], "LinkedVariables")
            };
            var varLinks = new ArrayProperty<StructProperty>(
                [new StructProperty("SeqVarLink", linkProps)],
                "VariableLinks");

            return new PropertyCollection
            {
                new ObjectProperty(convUIndex, "Conv"),
                varLinks
            };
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
}
