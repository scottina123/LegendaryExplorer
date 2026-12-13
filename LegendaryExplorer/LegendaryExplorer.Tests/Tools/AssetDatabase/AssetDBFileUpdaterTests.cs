using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using BinaryPack;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.AssetDatabase;

[TestClass]
public class AssetDBFileUpdaterTests
{
    [ClassInitialize]
    public static void ClassInit(TestContext _)
    {
        LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);
    }

    [TestMethod]
    public async Task UpdateFilesAsync_IndexesNewPackageAndUpdatesEdits_WithoutDisturbingOtherFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_assetdb_file_{Guid.NewGuid():N}");
        string modCooked = Path.Combine(tempDir, "Game", "BIOGame", "DLC", "DLC_MOD_FileUpdateTest", "CookedPCConsole");
        Directory.CreateDirectory(modCooked);

        try
        {
            string pkgPath = Path.Combine(modCooked, "BioD_ModTest.pcc");
            WriteSamplePackage(
                pkgPath,
                MEGame.LE3,
                meshName: "SM_TestCrate_V1",
                textureName: "T_TestCrate_Diff",
                remoteEventName: "EV_ModTest_V1",
                actorTag: "tag_mod_actor_v1",
                plotBoolId: 12345);

            var initialDb = new AssetDB
            {
                Game = MEGame.LE3,
                GenerationDate = DateTime.Now.AddDays(-1).ToString(),
                DatabaseVersion = AssetDatabaseWindow.dbCurrentBuild,
                Localization = MELocalization.INT,
                ContentDir = ["Unknown", "BioGame"],
                FileList =
                [
                    new FileNameDirKeyPair("BioD_Untouched.pcc", 1)
                ],
                Meshes =
                [
                    new MeshRecord("SM_Untouched", false, false, 0)
                    {
                        InstancedFullPath = "UntouchedPkg.SM_Untouched",
                        Usages = [new MeshUsage(0, 10, false)]
                    }
                ],
                Textures =
                [
                    new TextureRecord("T_Untouched", "UntouchedPkg", false, false, "DXT1", "World", 256, 256, "n/a")
                    {
                        InstancedFullPath = "UntouchedPkg.T_Untouched",
                        ClassName = "Texture2D",
                        Usages = [new TextureUsage(0, 11, false, false)]
                    }
                ],
                SequenceEvents =
                [
                    new SequenceEventRecord("EV_Untouched", SequenceEventType.RemoteEvent, false, false)
                    {
                        Usages = [new SequenceEventUsage(0, 12, false, false)]
                    }
                ],
                Tags =
                [
                    new TagRecord("tag_untouched")
                    {
                        Usages = [new TagUsage(0, 13, false, false, "Actor_0", "SFXStuntActor", TagUsageContext.TaggedObject, "tag_untouched")]
                    }
                ],
                Actors =
                [
                    new ActorRecord("SFXStuntActor_Untouched", "tag_untouched", 0, ActorType.StuntActor, false)
                    {
                        Usages = [new ActorUsage(0, 13, false)]
                    }
                ]
            };

            string dbPath = Path.Combine(tempDir, "AssetDBLE3.zip");
            WriteAssetDbZip(dbPath, MEGame.LE3, initialDb);

            // 1. First update: brand-new mod package is added to FileList & ContentDir and all asset types are indexed
            AssetDBFileUpdateResult firstResult = await AssetDBFileUpdater.UpdateFilesAsync(MEGame.LE3, dbPath, [pkgPath]);
            Assert.IsTrue(firstResult.Success, firstResult.ErrorMessage);
            Assert.AreEqual(1, firstResult.AddedFileEntries);
            CollectionAssert.AreEqual(new[] { "BioD_ModTest.pcc" }, firstResult.ScannedFiles.ToArray());

            AssetDB dbAfterFirst = ReadAssetDbZip(dbPath, MEGame.LE3);
            Assert.HasCount(2, dbAfterFirst.FileList);
            Assert.AreEqual("BioD_Untouched.pcc", dbAfterFirst.FileList[0].FileName);
            Assert.AreEqual("BioD_ModTest.pcc", dbAfterFirst.FileList[1].FileName);
            Assert.AreEqual("DLC_MOD_FileUpdateTest", dbAfterFirst.ContentDir[dbAfterFirst.FileList[1].DirectoryKey]);

            // Untouched file preserved
            Assert.IsTrue(dbAfterFirst.Meshes.Any(m => m.MeshName == "SM_Untouched"));
            Assert.IsTrue(dbAfterFirst.Textures.Any(t => t.TextureName == "T_Untouched"));
            Assert.IsTrue(dbAfterFirst.SequenceEvents.Any(e => e.SequenceEventValue == "EV_Untouched"));
            Assert.IsTrue(dbAfterFirst.Tags.Any(t => t.Tag == "tag_untouched"));
            Assert.IsTrue(dbAfterFirst.Actors.Any(a => a.ActorName == "SFXStuntActor_Untouched"));

            // New file assets indexed
            MeshRecord addedMesh = dbAfterFirst.Meshes.SingleOrDefault(m => m.MeshName == "SM_TestCrate_V1");
            Assert.IsNotNull(addedMesh);
            Assert.HasCount(1, addedMesh.Usages);
            Assert.AreEqual(1, addedMesh.Usages[0].FileKey);

            TextureRecord addedTex = dbAfterFirst.Textures.SingleOrDefault(t => t.TextureName == "T_TestCrate_Diff");
            Assert.IsNotNull(addedTex);
            Assert.HasCount(1, addedTex.Usages);
            Assert.AreEqual(1, addedTex.Usages[0].FileKey);

            SequenceEventRecord addedEvent = dbAfterFirst.SequenceEvents.SingleOrDefault(e => e.SequenceEventValue == "EV_ModTest_V1");
            Assert.IsNotNull(addedEvent);
            Assert.HasCount(1, addedEvent.Usages);
            Assert.AreEqual(1, addedEvent.Usages[0].FileKey);

            ActorRecord addedActor = dbAfterFirst.Actors.SingleOrDefault(a => a.Tag == "tag_mod_actor_v1");
            Assert.IsNotNull(addedActor);
            Assert.AreEqual(1, addedActor.Usages[0].FileKey);

            TagRecord addedTag = dbAfterFirst.Tags.SingleOrDefault(t => t.Tag == "tag_mod_actor_v1");
            Assert.IsNotNull(addedTag);

            PlotRecord addedPlotBool = dbAfterFirst.PlotUsages.Bools.SingleOrDefault(p => p.ElementID == 12345);
            Assert.IsNotNull(addedPlotBool);
            Assert.IsTrue(addedPlotBool.Usages.Any(u => u.FileKey == 1));

            Assert.IsTrue(dbAfterFirst.ClassRecords.Any(c => c.Class == "StaticMesh" && c.Usages.Any(u => u.FileKey == 1)));

            // 2. Second update: edit the package (replace mesh, event, tag, plot bool) and rescan same file
            WriteSamplePackage(
                pkgPath,
                MEGame.LE3,
                meshName: "SM_TestCrate_V2",
                textureName: "T_TestCrate_Diff",
                remoteEventName: "EV_ModTest_V2",
                actorTag: "tag_mod_actor_v2",
                plotBoolId: 67890);

            AssetDBFileUpdateResult secondResult = await AssetDBFileUpdater.UpdateFilesAsync(MEGame.LE3, dbPath, [pkgPath]);
            Assert.IsTrue(secondResult.Success, secondResult.ErrorMessage);
            Assert.AreEqual(0, secondResult.AddedFileEntries);

            AssetDB dbAfterSecond = ReadAssetDbZip(dbPath, MEGame.LE3);
            Assert.HasCount(2, dbAfterSecond.FileList); // Reused existing FileKey 1

            // Old items from FileKey 1 removed
            Assert.IsFalse(dbAfterSecond.Meshes.Any(m => m.MeshName == "SM_TestCrate_V1"));
            Assert.IsFalse(dbAfterSecond.SequenceEvents.Any(e => e.SequenceEventValue == "EV_ModTest_V1"));
            Assert.IsFalse(dbAfterSecond.Tags.Any(t => t.Tag == "tag_mod_actor_v1"));
            Assert.IsFalse(dbAfterSecond.Actors.Any(a => a.Tag == "tag_mod_actor_v1"));
            Assert.IsFalse(dbAfterSecond.PlotUsages.Bools.Any(p => p.ElementID == 12345));

            // New items from FileKey 1 added without duplicating Texture usage
            Assert.IsTrue(dbAfterSecond.Meshes.Any(m => m.MeshName == "SM_TestCrate_V2"));
            Assert.IsTrue(dbAfterSecond.SequenceEvents.Any(e => e.SequenceEventValue == "EV_ModTest_V2"));
            Assert.IsTrue(dbAfterSecond.Tags.Any(t => t.Tag == "tag_mod_actor_v2"));
            Assert.IsTrue(dbAfterSecond.Actors.Any(a => a.Tag == "tag_mod_actor_v2"));
            Assert.IsTrue(dbAfterSecond.PlotUsages.Bools.Any(p => p.ElementID == 67890));
            TextureRecord refreshedTex = dbAfterSecond.Textures.Single(t => t.TextureName == "T_TestCrate_Diff");
            Assert.HasCount(1, refreshedTex.Usages);

            // Untouched FileKey 0 still completely intact
            Assert.IsTrue(dbAfterSecond.Meshes.Any(m => m.MeshName == "SM_Untouched"));
            Assert.IsTrue(dbAfterSecond.Textures.Any(t => t.TextureName == "T_Untouched"));
            Assert.IsTrue(dbAfterSecond.SequenceEvents.Any(e => e.SequenceEventValue == "EV_Untouched"));
            Assert.IsTrue(dbAfterSecond.Tags.Any(t => t.Tag == "tag_untouched"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void MergeScannedFilesIntoDatabase_ResolvesCrossFileMaterialUsedOnAndSplitConversations()
    {
        var db = new AssetDB
        {
            Game = MEGame.LE3,
            DatabaseVersion = AssetDatabaseWindow.dbCurrentBuild,
            ContentDir = ["Unknown", "BioGame", "DLC_MOD_Test"],
            FileList =
            [
                new FileNameDirKeyPair("BaseMat.pcc", 1),
                new FileNameDirKeyPair("ModLevel.pcc", 2),
                new FileNameDirKeyPair("ModLevel_LOC_INT.pcc", 2)
            ],
            Materials =
            [
                new MaterialRecord("M_Base", "BasePkg", false, [], ["SkeletalMesh"], null)
                {
                    InstancedFullPath = "BasePkg.M_Base",
                    ClassName = "Material",
                    Usages = [new MatUsage(0, 5, false)]
                }
            ],
            Conversations =
            [
                new Conversation(
                    "Conv_Split",
                    IsAmbient: false,
                    ConvFile: new FileKeyExportPair(2, 20),
                    packageName: @"C:\Game\BIOGame\DLC\DLC_MOD_Test\CookedPCConsole\ModLevel.pcc",
                    conversationExportIndex: 50,
                    ownerObjectRef: 51,
                    ownerFriendlyName: "OldOwner")
            ],
            Lines =
            [
                new ConvoLine(1001, "OldOwner", "Conv_Split"),
                new ConvoLine(2002, "OtherNpc", "Conv_Untouched")
            ]
        };

        var freshDb = new AssetDB
        {
            Materials =
            [
                new MaterialRecord("MI_Child", "ModPkg", false, [], [], "basepkg.m_base")
                {
                    InstancedFullPath = "ModPkg.MI_Child",
                    ClassName = "MaterialInstanceConstant",
                    ParentPath = "BasePkg.M_Base",
                    Usages = [new MatUsage(1, 30, false)]
                }
            ],
            Conversations =
            [
                new Conversation(
                    "Conv_Split",
                    IsAmbient: false,
                    ConvFile: new FileKeyExportPair(-1, 0),
                    packageName: @"C:\Game\BIOGame\DLC\DLC_MOD_Test\CookedPCConsole\ModLevel.pcc",
                    conversationExportIndex: 60,
                    ownerObjectRef: 61,
                    ownerFriendlyName: "NewOwner")
            ]
        };

        AssetDBFileUpdater.MergeScannedFilesIntoDatabase(
            db,
            freshDb,
            rescannedFileKeys: [1],
            rescannedFilePaths: [@"C:\Game\BIOGame\DLC\DLC_MOD_Test\CookedPCConsole\ModLevel.pcc"],
            rescannedFilePairs: [("ModLevel.pcc", "DLC_MOD_Test")],
            MEGame.LE3);

        // Child MIC inherited parent's UsedOn from untouched BaseMat.pcc
        MaterialRecord childMat = db.Materials.Single(m => m.MaterialName == "MI_Child");
        CollectionAssert.AreEqual(new[] { "SkeletalMesh" }, childMat.UsedOn);

        // Split conversation preserved ConvFile from untouched LOC_INT while updating owner metadata from ModLevel.pcc
        Conversation splitConvo = db.Conversations.Single(c => c.ConvName == "Conv_Split");
        Assert.AreEqual(2, splitConvo.ConvFile.FileKey);
        Assert.AreEqual(20, splitConvo.ConvFile.UIndex);
        Assert.AreEqual("NewOwner", splitConvo.OwnerFriendlyName);
        Assert.AreEqual(60, splitConvo.ConversationExportIndex);

        // Lines from untouched LOC_INT conversation were NOT deleted when only base ModLevel.pcc was rescanned
        Assert.IsTrue(db.Lines.Any(l => l.StrRef == 1001));
        Assert.IsTrue(db.Lines.Any(l => l.StrRef == 2002));
    }

    [TestMethod]
    public async Task UpdateFilesAsync_ReturnsHelpfulErrorsForInvalidInputs()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_assetdb_err_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string dbPath = Path.Combine(tempDir, "AssetDBLE3.zip");
            WriteAssetDbZip(dbPath, MEGame.LE3, new AssetDB
            {
                Game = MEGame.LE3,
                DatabaseVersion = AssetDatabaseWindow.dbCurrentBuild,
                Localization = MELocalization.INT,
                ContentDir = ["Unknown"]
            });

            // Unsupported game
            AssetDBFileUpdateResult udkResult = await AssetDBFileUpdater.UpdateFilesAsync(MEGame.UDK, dbPath, [Path.Combine(tempDir, "test.upk")]);
            Assert.IsFalse(udkResult.Success);

            // File outside any Cooked* directory
            string looseFile = Path.Combine(tempDir, "LooseFile.pcc");
            await File.WriteAllBytesAsync(looseFile, [1, 2, 3]);
            AssetDBFileUpdateResult looseResult = await AssetDBFileUpdater.UpdateFilesAsync(MEGame.LE3, dbPath, [looseFile]);
            Assert.IsFalse(looseResult.Success);
            StringAssert.Contains(looseResult.ErrorMessage, "Cooked");

            // Localization mismatch
            string cookedDir = Path.Combine(tempDir, "BIOGame", "CookedPCConsole");
            Directory.CreateDirectory(cookedDir);
            string fraFile = Path.Combine(cookedDir, "BioD_Test_LOC_FRA.pcc");
            await File.WriteAllBytesAsync(fraFile, [1, 2, 3]);
            AssetDBFileUpdateResult locResult = await AssetDBFileUpdater.UpdateFilesAsync(MEGame.LE3, dbPath, [fraFile]);
            Assert.IsFalse(locResult.Success);
            StringAssert.Contains(locResult.ErrorMessage, "localization");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void WriteSamplePackage(
        string path,
        MEGame game,
        string meshName,
        string textureName,
        string remoteEventName,
        string actorTag,
        int plotBoolId)
    {
        using IMEPackage pcc = MEPackageHandler.CreateAndOpenPackage(path, game);

        ImportEntry enginePkg = AddImport(pcc, null, "Engine", "Core", "Package");
        ImportEntry sfxGamePkg = AddImport(pcc, null, "SFXGame", "Core", "Package");
        ImportEntry staticMeshClass = AddImport(pcc, enginePkg, "StaticMesh", "Core", "Class");
        ImportEntry textureClass = AddImport(pcc, enginePkg, "Texture2D", "Core", "Class");
        ImportEntry remoteEventClass = AddImport(pcc, enginePkg, "SeqEvent_RemoteEvent", "Core", "Class");
        ImportEntry stuntActorClass = AddImport(pcc, sfxGamePkg, "SFXStuntActor", "Core", "Class");
        ImportEntry checkStateClass = AddImport(pcc, sfxGamePkg, "BioSeqAct_PMCheckState", "Core", "Class");

        var meshExp = new ExportEntry(pcc, null, meshName) { Class = staticMeshClass };
        pcc.AddExport(meshExp);
        meshExp.WriteProperties(new PropertyCollection());

        var texExp = new ExportEntry(pcc, null, textureName) { Class = textureClass };
        pcc.AddExport(texExp);
        texExp.WriteProperties(new PropertyCollection
        {
            new IntProperty(512, "SizeX"),
            new IntProperty(512, "SizeY")
        });

        var remoteEvExp = new ExportEntry(pcc, null, "SeqEvent_RemoteEvent_0") { Class = remoteEventClass };
        pcc.AddExport(remoteEvExp);
        remoteEvExp.WriteProperties(new PropertyCollection
        {
            new NameProperty(remoteEventName, "EventName")
        });

        var actorExp = new ExportEntry(pcc, null, "SFXStuntActor_0") { Class = stuntActorClass };
        pcc.AddExport(actorExp);
        actorExp.WriteProperties(new PropertyCollection
        {
            new NameProperty(actorTag, "Tag")
        });

        var plotExp = new ExportEntry(pcc, null, "BioSeqAct_PMCheckState_0") { Class = checkStateClass };
        pcc.AddExport(plotExp);
        plotExp.WriteProperties(new PropertyCollection
        {
            new IntProperty(plotBoolId, "m_nIndex")
        });

        pcc.Save();
    }

    private static ImportEntry AddImport(IMEPackage pcc, IEntry parent, string objectName, string packageFile, string className)
    {
        var imp = new ImportEntry(pcc, parent, objectName)
        {
            PackageFile = packageFile,
            ClassName = className
        };
        pcc.AddImport(imp);
        return imp;
    }

    private static void WriteAssetDbZip(string zipPath, MEGame game, AssetDB db)
    {
        string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
        using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: true);
        ZipArchiveEntry entry = archive.CreateEntry($"MasterDB.{game}_{build}.bin", CompressionLevel.Fastest);
        using Stream stream = entry.Open();
        BinaryConverter.Serialize(db, stream);
        stream.Flush();
    }

    private static AssetDB ReadAssetDbZip(string zipPath, MEGame game)
    {
        string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
        using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read);
        ZipArchiveEntry entry = archive.Entries.FirstOrDefault(e => e.Name == $"MasterDB.{game}_{build}.bin");
        Assert.IsNotNull(entry);
        using var ms = new MemoryStream((int)entry.Length);
        using (Stream s = entry.Open())
        {
            s.CopyTo(ms);
        }
        return BinaryConverter.Deserialize<AssetDB>(ms.GetBuffer().AsSpan(0, (int)ms.Length));
    }
}
