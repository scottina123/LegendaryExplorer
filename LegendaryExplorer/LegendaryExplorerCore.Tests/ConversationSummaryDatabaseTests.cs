using System;
using System.IO;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorerCore.Tests
{
    [TestClass]
    public class ConversationSummaryDatabaseTests
    {
        private string _tempDir;

        [TestInitialize]
        public void Setup()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), $"LEX_ConvoSummaryTests_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_tempDir);
            ConversationSummaryDatabase.ResetForTests();
        }

        [TestCleanup]
        public void Cleanup()
        {
            ConversationSummaryDatabase.ResetForTests();
            if (Directory.Exists(_tempDir))
            {
                try { Directory.Delete(_tempDir, recursive: true); } catch { }
            }
        }

        [TestMethod]
        public void EmbeddedVanillaSummaries_LoadForAllTrilogyGames()
        {
            // LE3 / ME3
            string marsVid = ConversationSummaryDatabase.GetDefaultSummary(MEGame.LE3, "promar_anderson_vid_v_dlg");
            string marsWrap = ConversationSummaryDatabase.GetDefaultSummary(MEGame.LE3, "PROMAR_WRAPUP_M_DLG");
            string docking = ConversationSummaryDatabase.GetDefaultSummary(MEGame.ME3, "tempsf_citadel_docking_v_dlg");

            Assert.IsFalse(string.IsNullOrWhiteSpace(marsVid), "Expected vanilla LE3 summary for promar_anderson_vid_v_dlg");
            Assert.IsFalse(string.IsNullOrWhiteSpace(marsWrap), "Expected case-insensitive vanilla LE3 summary for promar_wrapup_m_dlg");
            Assert.IsFalse(string.IsNullOrWhiteSpace(docking), "Expected ME3 to share Game 3 vanilla summary");

            // LE2 / ME2
            string arrivalHackett = ConversationSummaryDatabase.GetDefaultSummary(MEGame.LE2, "arvend_hackett_d_dlg");
            Assert.IsFalse(string.IsNullOrWhiteSpace(arrivalHackett), "Expected vanilla LE2 official DLC summary");
            Assert.AreEqual(arrivalHackett, ConversationSummaryDatabase.GetDefaultSummary(MEGame.ME2, "arvend_hackett_d_dlg"));

            // LE1 / ME1 (including Pinnacle Station DLC_Vegas)
            string liaraCheckin = ConversationSummaryDatabase.GetDefaultSummary(MEGame.LE1, "cha00_asari_liara_dlg");
            string ahern = ConversationSummaryDatabase.GetDefaultSummary(MEGame.ME1, "prc2_ahern_dlg");
            Assert.IsFalse(string.IsNullOrWhiteSpace(liaraCheckin), "Expected vanilla LE1 summary");
            Assert.IsFalse(string.IsNullOrWhiteSpace(ahern), "Expected vanilla ME1 Pinnacle Station summary");

            // Non-vanilla / DLC mod name must have no default LEX summary
            Assert.IsNull(ConversationSummaryDatabase.GetDefaultSummary(MEGame.LE3, "dlc_mod_custom_nonexistent_dlg"));
            Assert.IsNull(ConversationSummaryDatabase.GetDisplayLabel(MEGame.LE3, "dlc_mod_custom_nonexistent_dlg"));
        }

        [TestMethod]
        public void UserCustomLabels_OverrideVanillaAndFallbackWhenCleared()
        {
            ConversationSummaryDatabase.LoadUserLabels(_tempDir);

            string defaultSummary = ConversationSummaryDatabase.GetDefaultSummary(MEGame.LE3, "promar_wrapup_m_dlg");
            Assert.IsFalse(string.IsNullOrWhiteSpace(defaultSummary));
            Assert.AreEqual(defaultSummary, ConversationSummaryDatabase.GetDisplayLabel(MEGame.LE3, "promar_wrapup_m_dlg"));

            int eventCount = 0;
            void Handler(MEGame g, string name) => eventCount++;
            ConversationSummaryDatabase.LabelsChanged += Handler;
            try
            {
                // Override vanilla conversation
                ConversationLabelInfo updated = ConversationSummaryDatabase.SetUserLabel(
                    MEGame.LE3,
                    "promar_wrapup_m_dlg",
                    "My custom Mars debrief label",
                    _tempDir);

                Assert.IsTrue(updated.HasUserLabel);
                Assert.AreEqual("My custom Mars debrief label", updated.DisplayLabel);
                Assert.AreEqual(defaultSummary, updated.DefaultSummary);
                Assert.AreEqual("My custom Mars debrief label", ConversationSummaryDatabase.GetDisplayLabel(MEGame.ME3, "PROMAR_WRAPUP_M_DLG"));
                Assert.AreEqual(1, eventCount);

                // Setting identical value does not fire event again
                ConversationSummaryDatabase.SetUserLabel(MEGame.LE3, "promar_wrapup_m_dlg", "My custom Mars debrief label", _tempDir);
                Assert.AreEqual(1, eventCount);

                // Add custom label for a DLC mod conversation
                ConversationSummaryDatabase.SetUserLabel(MEGame.LE3, "mod_my_custom_dlg", "Custom mod Citadel scene", _tempDir);
                Assert.AreEqual("Custom mod Citadel scene", ConversationSummaryDatabase.GetDisplayLabel(MEGame.LE3, "mod_my_custom_dlg"));
                Assert.IsNull(ConversationSummaryDatabase.GetDefaultSummary(MEGame.LE3, "mod_my_custom_dlg"));
                Assert.AreEqual(2, eventCount);

                // Verify persistence across reload
                ConversationSummaryDatabase.ResetForTests();
                ConversationSummaryDatabase.LoadUserLabels(_tempDir);
                Assert.AreEqual("My custom Mars debrief label", ConversationSummaryDatabase.GetDisplayLabel(MEGame.LE3, "promar_wrapup_m_dlg"));
                Assert.AreEqual("Custom mod Citadel scene", ConversationSummaryDatabase.GetDisplayLabel(MEGame.LE3, "mod_my_custom_dlg"));

                // Clearing vanilla override restores default LEX summary
                ConversationLabelInfo clearedVanilla = ConversationSummaryDatabase.SetUserLabel(MEGame.LE3, "promar_wrapup_m_dlg", "   ", _tempDir);
                Assert.IsFalse(clearedVanilla.HasUserLabel);
                Assert.AreEqual(defaultSummary, clearedVanilla.DisplayLabel);
                Assert.AreEqual(defaultSummary, ConversationSummaryDatabase.GetDisplayLabel(MEGame.LE3, "promar_wrapup_m_dlg"));

                // Clearing mod custom label returns null
                ConversationLabelInfo clearedMod = ConversationSummaryDatabase.SetUserLabel(MEGame.LE3, "mod_my_custom_dlg", "", _tempDir);
                Assert.IsFalse(clearedMod.HasUserLabel);
                Assert.IsNull(clearedMod.DisplayLabel);
                Assert.IsNull(ConversationSummaryDatabase.GetDisplayLabel(MEGame.LE3, "mod_my_custom_dlg"));
            }
            finally
            {
                ConversationSummaryDatabase.LabelsChanged -= Handler;
            }
        }

        [TestMethod]
        public void TryResolveConversationName_ResolvesConversationPackageSequenceFaceFXAndStartAction()
        {
            GlobalTest.Init();
            using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("TestConvoResolve.pcc", MEGame.LE3);

            var pkgExport = ExportCreator.CreatePackageExport(pcc, "promar_wrapup_m_dlg");
            var convExport = ExportCreator.CreateExport(pcc, "promar_wrapup_m_dlg", "BioConversation", pkgExport, indexed: false);
            var seqExport = ExportCreator.CreateExport(pcc, "Node_Data_Sequence", "Sequence", pkgExport, indexed: false);
            var ffxExport = ExportCreator.CreateExport(pcc, "FXA_promar_wrapup_m_dlg_NonSpkr", "FaceFXAnimSet", pkgExport, indexed: false);
            var startConvExport = ExportCreator.CreateExport(pcc, "SFXSeqAct_StartConversation", "SFXSeqAct_StartConversation", seqExport, indexed: true);
            startConvExport.WriteProperty(new ObjectProperty(convExport.UIndex, "Conv"));
            var varExport = ExportCreator.CreateExport(pcc, "SeqVar_Object", "SeqVar_Object", seqExport, indexed: true);
            varExport.WriteProperty(new ObjectProperty(convExport.UIndex, "ObjValue"));

            Assert.IsTrue(ConversationSummaryDatabase.TryResolveConversationName(convExport, out string c1));
            Assert.AreEqual("promar_wrapup_m_dlg", c1);

            Assert.IsTrue(ConversationSummaryDatabase.TryResolveConversationName(pkgExport, out string c2));
            Assert.AreEqual("promar_wrapup_m_dlg", c2);

            Assert.IsTrue(ConversationSummaryDatabase.TryResolveConversationName(seqExport, out string c3));
            Assert.AreEqual("promar_wrapup_m_dlg", c3);

            Assert.IsTrue(ConversationSummaryDatabase.TryResolveConversationName(ffxExport, out string c4));
            Assert.AreEqual("promar_wrapup_m_dlg", c4);

            Assert.IsTrue(ConversationSummaryDatabase.TryResolveConversationName(startConvExport, out string c5));
            Assert.AreEqual("promar_wrapup_m_dlg", c5);

            Assert.IsTrue(ConversationSummaryDatabase.TryResolveConversationName(varExport, out string c6));
            Assert.AreEqual("promar_wrapup_m_dlg", c6);

            Assert.IsFalse(string.IsNullOrWhiteSpace(ConversationSummaryDatabase.GetDisplayLabelForEntry(ffxExport)));
        }
    }
}
