using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.TLK;
using LegendaryExplorerCore.TLK.ME1;
using LegendaryExplorerCore.TLK.ME2ME3;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorerCore.Tests
{
    [TestClass]
    public class TLKTests
    {
        [TestMethod]
        public void TestTLKs()
        {
            GlobalTest.Init();
            // Loads compressed packages and attempts to enumerate every object's properties.
            var tlkDataPath = GlobalTest.GetTestTLKDirectory();

            //ME1
            var packages = Directory.GetFiles(tlkDataPath, "*.*", SearchOption.AllDirectories)
                .Where(x => x.RepresentsPackageFilePath());
            foreach (var p in packages)
            {
                Console.WriteLine($"Opening package {p}");
                // Do not use package caching in tests
                using var package = MEPackageHandler.OpenMEPackage(p, forceLoadFromDisk: true);
                foreach (var export in package.Exports.Where(x => x.ClassName == "BioTlkFile"))
                {
                    var tf = new ME1TalkFile(export);
                    TestTalkFile(tf, export, null);
                }
            }

            // ME2/ME3
            var tlks = Directory.GetFiles(tlkDataPath, "*.tlk", SearchOption.AllDirectories);
            foreach (var tlkFilePath in tlks)
            {
                Debug.WriteLine($"Opening TLK file {tlkFilePath}");
                var tf = new ME2ME3TalkFile(tlkFilePath);
                TestTalkFile(tf, null, tlkFilePath);
            }
        }

        private void TestTalkFile(ITalkFile tf, ExportEntry game1Export, string game23FilePath)
        {
            foreach (var stringId in tf.StringRefs)
            {
                var expected = stringId.Data;
                var found = tf.FindDataById(stringId.StringID);
                var testcache = found;
                // Strip single pair of quotes off. Trim() does multiple so if string ends with " it ruins it
                if (found.StartsWith('\"')) found = found.Substring(1);
                if (found.EndsWith('\"')) found = found.Substring(0, found.Length - 1);

                if (game23FilePath != null && expected == "Female") continue; //It seems we don't have a way to query female strings (Game2 and 3)
                Assert.AreEqual(string.IsNullOrEmpty(expected) ? "" : expected, found);

                // Ensure stripping quotes works correctly
                var foundQuoteless = tf.FindDataById(stringId.StringID, noQuotes: true);
                Assert.AreEqual(string.IsNullOrEmpty(found) ? "" : found, foundQuoteless);
            }

            // TEST LOCALIZATION
            var expectedLoc = game1Export != null ? GetExpectedLocGame1(game1Export.ObjectName.Name, game1Export.FileRef) : GetExpectedLocGame23(game23FilePath);
            Assert.AreEqual(expectedLoc, tf.Localization, "TLK did not parse correct localization");

            // TEST ADDING

            // TEST REPLACING

            // TEST SAVING
            // Todo: ITalkFile should have a way to save XML to stream so we have consistent way to test without saving to disk
        }

        [TestMethod]
        public void TestME2ME3HuffmanRoundTripEdgeCasesAndFemaleLookup()
        {
            GlobalTest.Init();

            // Round-trip normal, unicode, multiline, male+female duplicate IDs, and negative placeholder entries
            var input = new List<TLKStringRef>
            {
                new(-100, null, -1),
                new(-50, "-1", -1),
                new(100, "Hello Commander Shepard!\nLine two — café 日本語", 0),
                new(200, "Male Shepard line", 0),
                new(200, "Female Shepard line", 0),
                new(300, "", 0),
            };

            using var stream = LegendaryExplorerCore.TLK.ME2ME3.HuffmanCompression.SaveToTlkStream(input);
            stream.Position = 0;
            var roundTripped = new ME2ME3TalkFile(stream, "RoundTrip_INT.tlk");

            Assert.AreEqual("\"Hello Commander Shepard!\nLine two — café 日本語\"", roundTripped.FindDataById(100));
            Assert.AreEqual("\"Male Shepard line\"", roundTripped.FindDataById(200, male: true));
            Assert.AreEqual("\"Female Shepard line\"", roundTripped.FindDataById(200, male: false));
            Assert.AreEqual("Male Shepard line", roundTripped.FindDataById(200, noQuotes: true, male: true));
            Assert.AreEqual("Female Shepard line", roundTripped.FindDataById(200, noQuotes: true, male: false));
            Assert.AreEqual("\"\"", roundTripped.FindDataById(300));
            Assert.IsTrue(roundTripped.StringRefs.Any(x => x.StringID == -100 && x.Data == null));
            Assert.IsTrue(roundTripped.StringRefs.Any(x => x.StringID == -50 && x.Data == null));

            // Empty TLK must not crash on compression or decompression
            using var emptyStream = LegendaryExplorerCore.TLK.ME2ME3.HuffmanCompression.SaveToTlkStream([]);
            Assert.IsGreaterThan(0, emptyStream.Length);
            emptyStream.Position = 0;
            var emptyTalkFile = new ME2ME3TalkFile(emptyStream, "Empty_INT.tlk");
            Assert.IsEmpty(emptyTalkFile.StringRefs);

            // ObservableCollectionExtended.InsertRange
            var collection = new LegendaryExplorerCore.Misc.ObservableCollectionExtended<int> { 1, 5 };
            int notifications = 0;
            collection.CollectionChanged += (_, _) => notifications++;
            collection.InsertRange(1, [2, 3, 4]);
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, collection.ToArray());
            Assert.AreEqual(1, notifications);
        }

        [TestMethod]
        public void TestAllEmptyStringsHuffmanTreeIncludesRootNode()
        {
            GlobalTest.Init();

            // Single empty string in ME2/ME3
            using (var singleEmptyStream = LegendaryExplorerCore.TLK.ME2ME3.HuffmanCompression.SaveToTlkStream([new TLKStringRef(100, "", 0)]))
            {
                byte[] bytes = singleEmptyStream.ToArray();
                int treeNodeCount = BitConverter.ToInt32(bytes, 20);
                int dataLen = BitConverter.ToInt32(bytes, 24);
                Assert.AreEqual(1, treeNodeCount, "Single-symbol Huffman tree must still emit a root internal node.");
                Assert.AreEqual(1, dataLen, "Single empty string must write at least 1 bit of payload.");

                singleEmptyStream.Position = 0;
                var talkFile = new ME2ME3TalkFile(singleEmptyStream, "SingleEmpty_INT.tlk");
                Assert.AreEqual("\"\"", talkFile.FindDataById(100));
                Assert.AreEqual("", talkFile.FindDataById(100, noQuotes: true));

                using var lazyStream = new MemoryStream(bytes, writable: false);
                var lazyTalkFile = new ME2ME3LazyTLK();
                lazyTalkFile.LoadTlkDataFromStream(lazyStream);
                Assert.AreEqual("\"\"", lazyTalkFile.FindDataById(100));
                Assert.AreEqual("", lazyTalkFile.FindDataById(100, noQuotes: true));
                CollectionAssert.AreEqual(new[] { 100 }, lazyTalkFile.FindIdsByData("").ToArray());
            }

            // Multiple empty strings crossing a byte boundary, including male+female and negative placeholder IDs
            var multiEmpty = new List<TLKStringRef>
            {
                new(-50, null, -1),
                new(200, "", 0),
                new(200, "", 0),
            };
            for (int id = 300; id < 310; id++)
            {
                multiEmpty.Add(new TLKStringRef(id, "", 0));
            }

            using (var multiEmptyStream = LegendaryExplorerCore.TLK.ME2ME3.HuffmanCompression.SaveToTlkStream(multiEmpty))
            {
                byte[] bytes = multiEmptyStream.ToArray();
                int treeNodeCount = BitConverter.ToInt32(bytes, 20);
                int dataLen = BitConverter.ToInt32(bytes, 24);
                Assert.AreEqual(1, treeNodeCount);
                Assert.AreEqual(2, dataLen);

                multiEmptyStream.Position = 0;
                var talkFile = new ME2ME3TalkFile(multiEmptyStream, "MultiEmpty_INT.tlk");
                Assert.AreEqual("", talkFile.FindDataById(200, noQuotes: true, male: true));
                Assert.AreEqual("", talkFile.FindDataById(200, noQuotes: true, male: false));
                for (int id = 300; id < 310; id++)
                {
                    Assert.AreEqual("", talkFile.FindDataById(id, noQuotes: true));
                }
                Assert.IsTrue(talkFile.StringRefs.Any(x => x.StringID == -50 && x.Data == null));

                using var lazyStream = new MemoryStream(bytes, writable: false);
                var lazyTalkFile = new ME2ME3LazyTLK();
                lazyTalkFile.LoadTlkDataFromStream(lazyStream);
                for (int id = 300; id < 310; id++)
                {
                    Assert.AreEqual("", lazyTalkFile.FindDataById(id, noQuotes: true));
                }
            }

            // ME1/LE1 all-empty strings round-trip
            using IMEPackage le1Package = MEPackageHandler.CreateMemoryEmptyPackage("AllEmptyTlk.pcc", MEGame.LE1);
            var tlkExport = ExportCreator.CreateExport(le1Package, "GlobalTlk_tlk", "BioTlkFile", indexed: false);
            var me1Compressor = new LegendaryExplorerCore.TLK.ME1.HuffmanCompression();
            me1Compressor.LoadInputData([
                new TLKStringRef(100, "", 1),
                new TLKStringRef(101, "", 1)
            ]);
            me1Compressor.SerializeTalkfileToExport(tlkExport);

            var me1TalkFile = new ME1TalkFile(tlkExport);
            Assert.AreEqual("", me1TalkFile.FindDataById(100, noQuotes: true));
            Assert.AreEqual("", me1TalkFile.FindDataById(101, noQuotes: true));
        }

        [TestMethod]
        public void TestME2ME3LazyTlkFailedDecodeDoesNotReturnEmptyString()
        {
            GlobalTest.Init();

            // Malformed TLK: 1 male entry at BitOffset 0, but 0 tree nodes and 0 data bytes
            using var malformedStream = new MemoryStream();
            malformedStream.WriteInt32(0x006B6C54); // magic
            malformedStream.WriteInt32(3);          // ver
            malformedStream.WriteInt32(2);          // min_ver
            malformedStream.WriteInt32(1);          // MaleEntryCount
            malformedStream.WriteInt32(0);          // FemaleEntryCount
            malformedStream.WriteInt32(0);          // treeNodeCount
            malformedStream.WriteInt32(0);          // dataLen
            malformedStream.WriteInt32(100);        // StringID
            malformedStream.WriteInt32(0);          // BitOffset
            malformedStream.Position = 0;

            var lazyTalkFile = new ME2ME3LazyTLK { FileName = "Malformed_INT" };
            lazyTalkFile.LoadTlkDataFromStream(malformedStream);

            Assert.AreEqual("No Data", lazyTalkFile.FindDataById(100));
            Assert.AreEqual("No Data", lazyTalkFile.FindDataById(100, withFileName: true));
            Assert.AreEqual("No Data", lazyTalkFile.FindDataById(100, noQuotes: true));
            Assert.AreEqual("No Data", lazyTalkFile.FindDataById(100, withFileName: true, noQuotes: true));
            Assert.IsNull(lazyTalkFile.FindDataById(100, returnNullIfNotFound: true));
            Assert.IsNull(lazyTalkFile.FindDataById(100, withFileName: true, returnNullIfNotFound: true));
            Assert.IsNull(lazyTalkFile.FindDataById(100, returnNullIfNotFound: true, noQuotes: true));
            Assert.IsNull(lazyTalkFile.FindDataById(100, withFileName: true, returnNullIfNotFound: true, noQuotes: true));
            Assert.IsEmpty(lazyTalkFile.FindIdsByData(""));

            // Truncated / non-terminated bit stream: tree has root node pointing only to 'A', never '\0'
            using var unterminatedStream = new MemoryStream();
            unterminatedStream.WriteInt32(0x006B6C54);
            unterminatedStream.WriteInt32(3);
            unterminatedStream.WriteInt32(2);
            unterminatedStream.WriteInt32(1);
            unterminatedStream.WriteInt32(0);
            unterminatedStream.WriteInt32(1);         // treeNodeCount = 1
            unterminatedStream.WriteInt32(1);         // dataLen = 1
            unterminatedStream.WriteInt32(200);       // StringID
            unterminatedStream.WriteInt32(0);         // BitOffset
            unterminatedStream.WriteInt32(-1 - 'A');  // Left -> 'A'
            unterminatedStream.WriteInt32(-1 - 'A');  // Right -> 'A'
            unterminatedStream.WriteByte(0);          // 8 bits of 'A', never terminated
            unterminatedStream.Position = 0;

            var lazyUnterminated = new ME2ME3LazyTLK { FileName = "Unterminated_INT" };
            lazyUnterminated.LoadTlkDataFromStream(unterminatedStream);

            Assert.AreEqual("No Data", lazyUnterminated.FindDataById(200));
            Assert.IsNull(lazyUnterminated.FindDataById(200, returnNullIfNotFound: true));
            Assert.IsEmpty(lazyUnterminated.FindIdsByData("A"));
        }

        // We use our own basic implementation so we don't use the same code to test if the result is accurate.
        // This is tailored specifically for TLK names
        private MELocalization GetExpectedLocGame1(string str, IMEPackage package)
        {
            if (package.FileNameNoExtension == "GlobalTlk") return MELocalization.INT;
            if (str is "GlobalTlk_tlk" or "GlobalTlk_tlk_M") return package.Localization != MELocalization.None ? package.Localization : MELocalization.INT;
            if (str == "tlk") return MELocalization.INT;
            if (str == "tlk_M") return MELocalization.INT;

            var parsed = str.Replace("tlk_M_", "");
            parsed = parsed.Replace("tlk_", ""); // for non-m

            // Convert for casting to enum.
            if (parsed == "DE") parsed = "DEU";
            if (parsed == "RA") parsed = "RUS";
            if (parsed == "IT") parsed = "ITA";
            if (parsed == "FR") parsed = "FRA";
            if (parsed == "JA") parsed = "JPN";
            if (parsed == "ES") parsed = "ESN";
            if (parsed is "RA" or "RU") parsed = "RUS";
            if (parsed is "PL" or "PLPC") parsed = "POL";

            if (Enum.TryParse<MELocalization>(parsed, out var expectedLoc))
            {
                return expectedLoc;
            }
            else
            {
                // Game 1 has some TLKs that we don't support, ignore these
                if (str.EndsWith("_CS")) return MELocalization.None; //Czech
                if (str.EndsWith("_HU")) return MELocalization.None; //Hungarian
                Assert.Fail($"TLK doesn't have proper localization name: {str}");
            }

            throw new Exception($"TLK has incorrect localization name: {str}");
        }

        // We use our own basic implementation so we don't use the same code to test if the result is accurate.
        // This is tailored specifically for TLK names
        private MELocalization GetExpectedLocGame23(string str)
        {
            var fName = Path.GetFileNameWithoutExtension(str);
            var locText = fName.Substring(fName.Length - 3);
            if (Enum.TryParse<MELocalization>(locText, out var expectedLoc))
            {
                return expectedLoc;
            }
            else
            {
                Assert.Fail($"TLK doesn't have proper localization name: {fName}");
            }

            throw new Exception($"TLK has incorrect localization name: {fName}");
        }
    }
}