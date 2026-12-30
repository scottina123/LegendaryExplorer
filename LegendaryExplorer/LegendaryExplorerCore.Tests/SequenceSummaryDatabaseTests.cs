using System;
using System.IO;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorerCore.Tests
{
    [TestClass]
    public class SequenceSummaryDatabaseTests
    {
        private string _tempDir;

        [TestInitialize]
        public void Setup()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), $"LEX_SeqSummaryTests_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_tempDir);
            SequenceSummaryDatabase.ResetForTests();
        }

        [TestCleanup]
        public void Cleanup()
        {
            SequenceSummaryDatabase.ResetForTests();
            if (Directory.Exists(_tempDir))
            {
                try { Directory.Delete(_tempDir, recursive: true); } catch { }
            }
        }

        [TestMethod]
        public void EmbeddedVanillaSequenceSummaries_LoadAcrossAllTrilogyGames()
        {
            // LE3 / ME3 level-specific sequence & shared utility sequence
            string g3Shuttle = SequenceSummaryDatabase.GetDefaultSummary(
                MEGame.LE3, "BioA_Cat002_050Shuttle", "TheWorld.PersistentLevel.Main_Sequence.Shuttle_Ride_Conversation");
            string g3Shared = SequenceSummaryDatabase.GetDefaultSummary(
                MEGame.ME3, "SomeOtherFile", "Main_Sequence.mat_control_list", "mat_control_list");
            Assert.IsFalse(string.IsNullOrWhiteSpace(g3Shuttle), "Expected vanilla LE3 sequence summary for Thessia shuttle ride");
            Assert.IsFalse(string.IsNullOrWhiteSpace(g3Shared), "Expected vanilla ME3/LE3 shared utility summary for mat_control_list");

            // LE2 / ME2
            string g2Bridge = SequenceSummaryDatabase.GetDefaultSummary(
                MEGame.LE2, "BioA_N7Mmnt8_101", "Main_Sequence.Bridge_Collapse");
            Assert.IsFalse(string.IsNullOrWhiteSpace(g2Bridge), "Expected vanilla LE2 official DLC sequence summary");
            Assert.AreEqual(g2Bridge, SequenceSummaryDatabase.GetDefaultSummary(MEGame.ME2, "BioA_N7Mmnt8_101", "Main_Sequence.Bridge_Collapse"));

            // LE1 / ME1
            string g1Main = SequenceSummaryDatabase.GetDefaultSummary(
                MEGame.LE1, "BIOA_CRD00_00_DSG", "Main_Sequence.Plot_CH4StarCitadel_SarenEncounter");
            string g1Door = SequenceSummaryDatabase.GetDefaultSummary(
                MEGame.ME1, "AnyFile", "Main_Sequence.CloseDoor", "CloseDoor");
            Assert.IsFalse(string.IsNullOrWhiteSpace(g1Main), "Expected vanilla LE1 sequence summary");
            Assert.IsFalse(string.IsNullOrWhiteSpace(g1Door), "Expected vanilla ME1 shared utility summary for CloseDoor");

            // Custom DLC mod Main_Sequence and custom subsequence must NOT get a fake vanilla summary
            Assert.IsNull(SequenceSummaryDatabase.GetDefaultSummary(MEGame.LE3, "BioD_ModCustom_100", "Main_Sequence", "Main_Sequence"));
            Assert.IsNull(SequenceSummaryDatabase.GetDefaultSummary(MEGame.LE3, "BioD_ModCustom_100", "Main_Sequence.MyModCustomSubseq", "MyModCustomSubseq"));
        }

        [TestMethod]
        public void UserCustomSequenceLabels_OverrideVanillaAndPersist()
        {
            GlobalTest.Init();
            SequenceSummaryDatabase.LoadUserLabels(_tempDir);

            string pkgPath = Path.Combine(_tempDir, "BioA_Cat002_050Shuttle.pcc");
            using IMEPackage pcc = MEPackageHandler.CreateAndOpenPackage(pkgPath, MEGame.LE3);
            var mainSeq = ExportCreator.CreateExport(pcc, "Main_Sequence", "Sequence", null, indexed: false);
            var shuttleSeq = ExportCreator.CreateExport(pcc, "Shuttle_Ride_Conversation", "Sequence", mainSeq, indexed: false);
            var modSeq = ExportCreator.CreateExport(pcc, "Custom_Mod_Subsequence", "Sequence", mainSeq, indexed: false);

            string defaultShuttle = SequenceSummaryDatabase.GetDefaultSummary(shuttleSeq);
            Assert.IsFalse(string.IsNullOrWhiteSpace(defaultShuttle));
            Assert.AreEqual(defaultShuttle, SequenceSummaryDatabase.GetDisplayLabel(shuttleSeq));
            Assert.IsNull(SequenceSummaryDatabase.GetDisplayLabel(modSeq));

            int eventCount = 0;
            void Handler(MEGame g, string key) => eventCount++;
            SequenceSummaryDatabase.LabelsChanged += Handler;
            try
            {
                SequenceLabelInfo overridden = SequenceSummaryDatabase.SetUserLabel(shuttleSeq, "My custom shuttle label", _tempDir);
                Assert.IsTrue(overridden.HasUserLabel);
                Assert.AreEqual("My custom shuttle label", overridden.DisplayLabel);
                Assert.AreEqual(defaultShuttle, overridden.DefaultSummary);
                Assert.AreEqual(1, eventCount);

                SequenceLabelInfo modLabeled = SequenceSummaryDatabase.SetUserLabel(modSeq, "My mod boss encounter", _tempDir);
                Assert.AreEqual("My mod boss encounter", modLabeled.DisplayLabel);
                Assert.AreEqual(2, eventCount);

                // Verify persistence across reload
                SequenceSummaryDatabase.ResetForTests();
                SequenceSummaryDatabase.LoadUserLabels(_tempDir);
                Assert.AreEqual("My custom shuttle label", SequenceSummaryDatabase.GetDisplayLabel(shuttleSeq));
                Assert.AreEqual("My mod boss encounter", SequenceSummaryDatabase.GetDisplayLabel(modSeq));

                // Clear vanilla override -> falls back to default LEX summary
                SequenceSummaryDatabase.SetUserLabel(shuttleSeq, "  ", _tempDir);
                Assert.AreEqual(defaultShuttle, SequenceSummaryDatabase.GetDisplayLabel(shuttleSeq));

                // Clear mod custom label -> returns null
                SequenceSummaryDatabase.SetUserLabel(modSeq, "", _tempDir);
                Assert.IsNull(SequenceSummaryDatabase.GetDisplayLabel(modSeq));
            }
            finally
            {
                SequenceSummaryDatabase.LabelsChanged -= Handler;
            }
        }
    }
}
