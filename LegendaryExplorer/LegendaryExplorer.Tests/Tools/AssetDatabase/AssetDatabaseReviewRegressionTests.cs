using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using BinaryPack;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.AssetDatabase.CutsceneCorpus;
using LegendaryExplorer.Tools.AssetDatabase.Filters;
using LegendaryExplorer.Tools.AssetDatabase.Scanners;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using AssetAnimationRecord = LegendaryExplorer.Tools.AssetDatabase.AnimationRecord;
using AssetTextureFilter = LegendaryExplorer.Tools.AssetDatabase.Filters.TextureFilter;

namespace LegendaryExplorer.Tests.Tools.AssetDatabase;

[TestClass]
public class AssetDatabaseReviewRegressionTests
{
    [ClassInitialize]
    public static void ClassInit(TestContext _)
    {
        LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);
    }

    [TestMethod]
    public void ClassUsage_InitUIndexSetter_ClearsOldBits()
    {
        var original = new ClassUsage(fileKey: 7, uIndex: 0x1FFF, isDefault: true, isMod: true);
        var updated = original with { UIndex = 42 };

        Assert.AreEqual(7, updated.FileKey);
        Assert.AreEqual(42, updated.UIndex);
        Assert.IsTrue(updated.IsDefault);
        Assert.IsTrue(updated.IsMod);
    }

    [TestMethod]
    public void AssetDBCache_PreservesFaceFXAssets_AndClonesMutableShells()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_cache_reg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string dbPath = Path.Combine(tempDir, "AssetDBLE3.zip");

            var source = new AssetDB
            {
                Game = MEGame.LE3,
                DatabaseVersion = AssetDatabaseWindow.dbCurrentBuild,
                GenerationDate = DateTime.UtcNow.ToString("O"),
                Localization = MELocalization.INT,
                ContentDir = ["Unknown", "BioGame"],
                FileList = [new FileNameDirKeyPair("BioD_Test.pcc", 1)],
                FaceFXAssets =
                [
                    new FaceFXAssetRecord("BioD_Test.FXA_Test")
                    {
                        Usages = [new FaceFXAssetUsage(0, 12, false)]
                    }
                ],
                GestureTracks =
                [
                    new GestureTrackRecord("BioD_Test.Conv", 12345, "Set_A", "Pose_A", [], false)
                ],
                Lines =
                [
                    new ConvoLine(100, "Player", "BioD_Test.Conv") { Line = "OriginalLine" }
                ]
            };
            source.PlotUsages.Bools.Add(new PlotRecord(PlotRecordType.Bool, 42)
            {
                Usages = [new PlotUsage(0, 30, false, PlotUsageContext.Dialogue, 555) { ContainerLabel = "OrigLabel" }]
            });

            using (var zip = ZipFile.Open(dbPath, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("AssetDBLE3.bin");
                using var stream = entry.Open();
                BinaryConverter.Serialize(source, stream);
            }

            AssetDBCache.Invalidate(dbPath);
            AssetDBCache.StoreSavedDatabase(dbPath, MEGame.LE3, source);

            var target1 = new AssetDB();
            var target2 = new AssetDB();
            Assert.IsTrue(AssetDBCache.TryPopulateFromCache(dbPath, MEGame.LE3, target1));
            Assert.IsTrue(AssetDBCache.TryPopulateFromCache(dbPath, MEGame.LE3, target2));

            Assert.AreEqual(1, target1.FaceFXAssets.Count);
            Assert.AreEqual("BioD_Test.FXA_Test", target1.FaceFXAssets[0].InstancedFullPath);
            Assert.AreEqual(1, target1.GestureTracks.Count);
            Assert.AreSame(target1.GestureTracks[0], target2.GestureTracks[0]);
            Assert.IsNotInstanceOfType<INotifyPropertyChanged>(target1.GestureTracks[0]);

            Assert.AreNotSame(target1.Lines[0], target2.Lines[0]);
            target1.Lines[0].Line = "MutatedLine";
            Assert.AreEqual("OriginalLine", target2.Lines[0].Line);

            PlotRecord plot1 = target1.PlotUsages.Bools.Single(r => r.ElementID == 42);
            PlotRecord plot2 = target2.PlotUsages.Bools.Single(r => r.ElementID == 42);
            Assert.AreNotSame(plot1, plot2);
            plot1.IsFavorite = true;
            Assert.IsFalse(plot2.IsFavorite);
        }
        finally
        {
            AssetDBCache.Clear();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    private sealed class StubGestureTlkResolver(Dictionary<int, string> values) : IGestureNodeTlkResolver
    {
        public string GetGestureNodeTlkString(GestureTrackRecord track) =>
            track is not null && track.NodeStrRef > 0
                ? values.GetValueOrDefault(track.NodeStrRef, $"TLK #{track.NodeStrRef}")
                : string.Empty;
    }

    [TestMethod]
    public void GestureTrackNodeTlkConverter_ResolvesPerWindowTextForSharedRecord()
    {
        var sharedTrack = new GestureTrackRecord("BioD_Test.Conv", 12345, "Set_A", "Pose_A", [], false);
        var windowA = new StubGestureTlkResolver(new Dictionary<int, string> { [12345] = "English Line" });
        var windowB = new StubGestureTlkResolver(new Dictionary<int, string> { [12345] = "Deutsche Zeile" });
        var converter = new GestureTrackNodeTlkConverter();

        Assert.AreEqual("English Line", converter.Convert([sharedTrack, windowA, 1], typeof(string), null, CultureInfo.InvariantCulture));
        Assert.AreEqual("Deutsche Zeile", converter.Convert([sharedTrack, windowB, 1], typeof(string), null, CultureInfo.InvariantCulture));
        Assert.AreEqual(string.Empty, converter.Convert([null, windowA, 1], typeof(string), null, CultureInfo.InvariantCulture));
        Assert.AreEqual(string.Empty, converter.Convert([sharedTrack, null, 1], typeof(string), null, CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void ContentDirectoryMatchesPath_EnforcesSegmentBoundaries()
    {
        string baseFile = @"C:\Games\MELE\Game\ME3\BioGame\CookedPCConsole\BioD_Nor.pcc";
        string dlcFile = @"C:\Games\MELE\Game\ME3\BioGame\DLC\DLC_MOD_Test\CookedPCConsole\BioD_Nor.pcc";
        string similarDlcFile = @"C:\Games\MELE\Game\ME3\BioGame\DLC\DLC_MOD_Test2\CookedPCConsole\BioD_Nor.pcc";

        Assert.IsTrue(PlotReferenceLauncher.ContentDirectoryMatchesPath(baseFile, "BIOGame"));
        Assert.IsFalse(PlotReferenceLauncher.ContentDirectoryMatchesPath(dlcFile, "BIOGame"));
        Assert.IsTrue(PlotReferenceLauncher.ContentDirectoryMatchesPath(dlcFile, "DLC_MOD_Test"));
        Assert.IsFalse(PlotReferenceLauncher.ContentDirectoryMatchesPath(similarDlcFile, "DLC_MOD_Test"));
    }

    [TestMethod]
    public void TextureAndGuiScanners_DoNotDuplicateInitialUsage()
    {
        using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("ScanDedupTest.pcc", MEGame.LE3);
        ExportEntry tex = pcc.CreateExport("T_DedupTest", "Texture2D", indexed: false);
        tex.WriteProperty(new IntProperty(256, "SizeX"));
        tex.WriteProperty(new IntProperty(256, "SizeY"));
        ExportEntry gui = pcc.CreateExport("GUI_DedupTest", "GFxMovieInfo", indexed: false);

        var db = new ConcurrentAssetDB();
        var options = new AssetDBScanOptions(ScanCRC: false);
        var texScanner = new TextureScanner();
        var guiScanner = new GUIScanner();

        using (var texInfo = new ExportScanInfo(tex, "ScanDedupTest.pcc", 0, isMod: false, isDlc: false))
        {
            texScanner.ScanExport(texInfo, db, options);
        }
        using (var guiInfo = new ExportScanInfo(gui, "ScanDedupTest.pcc", 0, isMod: false, isDlc: false))
        {
            guiScanner.ScanExport(guiInfo, db, options);
        }

        Assert.AreEqual(1, db.GeneratedText.Count);
        Assert.AreEqual(1, db.GeneratedText.Values.Single().Usages.Count);
        Assert.AreEqual(1, db.GeneratedGUI.Count);
        Assert.AreEqual(1, db.GeneratedGUI.Values.Single().Usages.Count);
    }

    [TestMethod]
    public void SingleOptionFilter_SetSelected_PreservesGlobalFileListSelection()
    {
        var fileList = new FileListSpecification { IsSelected = true };
        var filter = new SingleOptionFilter<AssetAnimationRecord>(
            [
                fileList,
                new PredicateSpecification<AssetAnimationRecord>("OptA", _ => true),
                new PredicateSpecification<AssetAnimationRecord>("OptB", _ => true)
            ]);

        filter.SetSelected(filter.Filters[1]);

        Assert.IsTrue(fileList.IsSelected, "Selecting a single-option filter must not clear FileListSpecification.IsSelected.");
        Assert.IsTrue(filter.Filters[1].IsSelected);
        Assert.IsFalse(filter.Filters[2].IsSelected);
    }

    [TestMethod]
    public void MaterialTextureAndClassFilters_BehaveCorrectly()
    {
        var fileList = new FileListSpecification();
        var filters = new AssetFilters(fileList);
        MaterialFilter matFilter = filters.MaterialFilter;
        IAssetSpecification<MaterialRecord> texSettingSpec = matFilter.Filters.Single(f => f.FilterName == "Must have texture setting");
        texSettingSpec.IsSelected = true;

        var micWithTexture = new MaterialRecord("MIC_Test", "Pkg", false,
        [
            new MatSetting("MaterialInstanceConstant", "Parent", "M_Base"),
            new MatSetting("TextureParameter", "Diffuse", "T_Diff")
        ]);
        var micWithoutTexture = new MaterialRecord("MIC_NoTex", "Pkg", false,
        [
            new MatSetting("MaterialInstanceConstant", "Parent", "M_Base")
        ]);

        Assert.IsTrue(matFilter.Filter(micWithTexture));
        Assert.IsFalse(matFilter.Filter(micWithoutTexture));

        AssetTextureFilter texFilter = filters.TextureFilter;
        texFilter.Search.SearchText = "size:512x512";
        var tex512 = new TextureRecord("T_Test", "Pkg", false, false, "DXT1", "World", 512, 512, "n/a");
        var tex256 = new TextureRecord("T_Test", "Pkg", false, false, "DXT1", "World", 256, 256, "n/a");
        Assert.IsTrue(texFilter.Filter(tex512));
        Assert.IsFalse(texFilter.Filter(tex256));

        GenericAssetFilter<ClassRecord> classFilter = filters.ClassFilter;
        classFilter.Search.SearchText = "SFXWeapon prop:m_fDamage";
        var partialMatch = new ClassRecord("SFXWeapon", 0, 1, "Weapon", [new PropertyRecord("OtherProp", "IntProperty")], []);
        var fullMatch = new ClassRecord("SFXWeapon", 0, 1, "Weapon", [new PropertyRecord("m_fDamage", "FloatProperty")], []);
        Assert.IsFalse(classFilter.Filter(partialMatch), "ClassSearch must use AND semantics across class and prop: tokens.");
        Assert.IsTrue(classFilter.Filter(fullMatch));
    }

    [TestMethod]
    public void TlkScanner_Game3CoalescedXml_DoesNotConcatenateChildValues()
    {
        const string xml = """
            <CoalesceAsset>
              <Sections>
                <Section name="sfxgame.sfxweapon">
                  <Property name="srName">
                    <Value type="2">123456</Value>
                    <Value type="2">789012</Value>
                  </Property>
                </Section>
              </Sections>
            </CoalesceAsset>
            """;
        var db = new ConcurrentAssetDB();
        TlkScanner.ScanGame3CoalescedContent(xml, "BIOWeapon.ini", fileKey: 0, isInDlc: false, isInMod: false, db);

        Assert.IsTrue(db.GeneratedTlkStrings.ContainsKey(123456));
        Assert.IsTrue(db.GeneratedTlkStrings.ContainsKey(789012));
        Assert.AreEqual(2, db.GeneratedTlkStrings.Count, "Parent <Property> must not concatenate child <Value> numbers.");
        Assert.AreEqual(1, db.GeneratedTlkStrings[123456].Usages.Count);
        Assert.AreEqual(1, db.GeneratedTlkStrings[789012].Usages.Count);
    }

    [TestMethod]
    public void PlotExcelExporter_MakeUniqueSheetName_HandlesEdgeCases()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string historyName = AssetDBPlotExcelExporter.MakeUniqueSheetName("History", used);
        Assert.IsFalse(string.Equals("History", historyName, StringComparison.OrdinalIgnoreCase));

        string truncApostrophe = AssetDBPlotExcelExporter.MakeUniqueSheetName(new string('A', 30) + "'Trailing", used);
        Assert.IsTrue(truncApostrophe.Length <= 31);
        Assert.IsFalse(truncApostrophe.EndsWith('\''));

        string blankAfterQuote = AssetDBPlotExcelExporter.MakeUniqueSheetName(" '  ' ", used);
        Assert.IsFalse(string.IsNullOrWhiteSpace(blankAfterQuote));
        Assert.IsFalse(blankAfterQuote.StartsWith('\'') || blankAfterQuote.EndsWith('\''));

        string controlChars = AssetDBPlotExcelExporter.MakeUniqueSheetName("Plot\0\r\nTab\tName", used);
        Assert.IsFalse(controlChars.Any(char.IsControl));
    }

    [TestMethod]
    public async Task AssetDBPlotUpdater_SupportsOriginalTrilogyWithoutThrowing()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_ot_plot_{Guid.NewGuid():N}");
        string gameRoot = Path.Combine(tempDir, "ME3");
        Directory.CreateDirectory(Path.Combine(gameRoot, "BIOGame", "CookedPCConsole"));
        try
        {
            var initialDb = new AssetDB
            {
                Game = MEGame.ME3,
                DatabaseVersion = AssetDatabaseWindow.dbCurrentBuild,
                GenerationDate = DateTime.UtcNow.ToString("O"),
                Localization = MELocalization.INT,
                ContentDir = ["Unknown", "BioGame"],
                FileList = []
            };
            string dbPath = Path.Combine(tempDir, "AssetDBME3.zip");
            string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
            using (var zip = ZipFile.Open(dbPath, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry($"MasterDB.{MEGame.ME3}_{build}.bin");
                using var stream = entry.Open();
                BinaryConverter.Serialize(initialDb, stream);
            }

            AssetDBPlotUpdateResult result = await AssetDBPlotUpdater.UpdatePlotDefinitionsAsync(
                MEGame.ME3, dbPath, gameRoot);

            Assert.IsTrue(result.Success, result.ErrorMessage);
        }
        finally
        {
            AssetDBCache.Clear();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [TestMethod]
    public void VfxMeshMath_UsesZUpAxes_AndDistinctLockedAxisFacing()
    {
        var worldSpaceEmitter = new VfxEmitterDefinition { ScreenAlignment = VfxScreenAlignment.Square };
        var yawOnlyMesh = new VfxMeshEmitterDefinition
        {
            PreRotation = new Vector3(0f, 90f, 0f) // PreRotation = (Pitch, Yaw, Roll) in degrees -> +90 deg Yaw around Z
        };
        var particle = new VfxParticle { Position = Vector3.Zero, Size = Vector3.One };

        Matrix4x4 transform = VfxMeshMath.CreateParticleTransform(
            particle, worldSpaceEmitter, yawOnlyMesh,
            new Vector3(0, -100, 0), Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY,
            Matrix4x4.Identity);

        Vector3 xAxis = Vector3.TransformNormal(Vector3.UnitX, transform);
        Assert.AreEqual(0f, xAxis.X, 0.001f);
        Assert.AreEqual(1f, MathF.Abs(xAxis.Y), 0.001f);
        Assert.AreEqual(0f, xAxis.Z, 0.001f);

        var emitter = new VfxEmitterDefinition { ScreenAlignment = VfxScreenAlignment.TypeSpecific };

        var zFacingMesh = new VfxMeshEmitterDefinition
        {
            CameraFacing = true,
            AxisLockOption = VfxAxisLock.PositiveZ,
            CameraFacingOption = VfxMeshCameraFacing.LockedAxisZAxisFacing
        };
        var yFacingMesh = new VfxMeshEmitterDefinition
        {
            CameraFacing = true,
            AxisLockOption = VfxAxisLock.PositiveZ,
            CameraFacingOption = VfxMeshCameraFacing.LockedAxisYAxisFacing
        };
        Matrix4x4 zLocked = VfxMeshMath.CreateParticleTransform(
            particle, emitter, zFacingMesh,
            new Vector3(100, 0, 0), Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitX,
            Matrix4x4.Identity);
        Matrix4x4 yLocked = VfxMeshMath.CreateParticleTransform(
            particle, emitter, yFacingMesh,
            new Vector3(100, 0, 0), Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitX,
            Matrix4x4.Identity);

        Vector3 zForward = Vector3.TransformNormal(Vector3.UnitZ, zLocked);
        Vector3 yForward = Vector3.TransformNormal(Vector3.UnitY, yLocked);
        Assert.IsTrue(MathF.Abs(Vector3.Dot(zForward, Vector3.UnitX)) > 0.99f, "ZAxisFacing should aim +Z toward camera.");
        Assert.IsTrue(MathF.Abs(Vector3.Dot(yForward, Vector3.UnitX)) > 0.99f, "YAxisFacing should aim +Y toward camera.");
        Assert.AreNotEqual(zLocked, yLocked);
    }

    [TestMethod]
    public void VfxSimulation_RandomImageNormalizedBurstsAndNaNRateGuard()
    {
        // 1. RandomImageChange persists across ticks instead of being overwritten by EvaluateSubImageIndex
        var randomDef = new VfxPreviewDefinition { Name = "RandomImage" };
        randomDef.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 2f,
            Loops = 1,
            Bursts = [new VfxBurst(0f, 1)],
            Lifetime = new VfxConstantDistribution<float>(2f),
            SubImagesHorizontal = 4,
            SubImagesVertical = 4,
            RandomImageTime = 0.1f,
            RandomImageChanges = 5,
            SubImageIndex = new VfxConstantDistribution<float>(0f)
        });
        var sim = new VfxSimulation { Loop = false };
        sim.Load(randomDef);
        sim.Tick(0.05f); // spawn
        sim.Tick(0.11f); // trigger first random image roll
        float rolledIndex = sim.Emitters[0].Particles[0].SubImageIndex;
        sim.Tick(0.02f); // intermediate tick before next roll
        Assert.AreEqual(rolledIndex, sim.Emitters[0].Particles[0].SubImageIndex, 0.0001f);

        // 2. Normalized burst time (0.5 on Duration 2.0 => fires at t=1.0s, and Time=1.0 fires at t=2.0s)
        var burstDef = new VfxPreviewDefinition { Name = "NormBursts" };
        burstDef.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 2f,
            Loops = 1,
            Bursts = [new VfxBurst(0.5f, 2), new VfxBurst(1.0f, 3)],
            Lifetime = new VfxConstantDistribution<float>(10f)
        });
        sim.Load(burstDef);
        for (int i = 0; i < 12; i++) sim.Tick(0.05f); // t = 0.6s (< 1.0s)
        Assert.AreEqual(0, sim.ParticleCount, "Normalized burst at 0.5 of 2.0s duration should not fire at 0.6s.");
        for (int i = 0; i < 12; i++) sim.Tick(0.05f); // t = 1.2s
        Assert.AreEqual(2, sim.ParticleCount);
        for (int i = 0; i < 20; i++) sim.Tick(0.05f); // t = 2.2s
        Assert.AreEqual(5, sim.ParticleCount, "Burst at normalized time 1.0 should fire at cycle end.");

        // 3. NaN spawn rate must not poison SpawnRemainder
        var nanDef = new VfxPreviewDefinition { Name = "NaNRate" };
        nanDef.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 1f,
            Loops = 0,
            SpawnRate = new VfxConstantDistribution<float>(float.NaN),
            Lifetime = new VfxConstantDistribution<float>(1f)
        });
        sim.Load(nanDef);
        sim.Tick(0.05f);
        Assert.IsTrue(float.IsFinite(sim.Emitters[0].SpawnRemainder));
    }

    [TestMethod]
    public void CorpusShotAnalyzer_LiftsCoLocatedActorAndSlot_ValidatesFov_AndSkipsRelativeMoves()
    {
        var context = new ConversationStageRecord
        {
            Links = new Dictionary<string, string> { ["Node1"] = "Liara" },
            Actors = new Dictionary<string, OriginRecord>
            {
                // Intentionally place Node1 before Liara so in-place lift would previously desync them
                ["Node1"] = new OriginRecord { Position = [100f, 0f, 0f], Rotation = [0f, 0f, 180f] },
                ["Liara"] = new OriginRecord { Position = [100f, 0f, 0f], Rotation = [0f, 0f, 180f] }
            }
        };

        var analyzer = new CorpusShotAnalyzer(context, stage: null);
        var node = new NodeRecord
        {
            Id = "E0",
            Speaker = "Liara",
            Timeline = new TimelineRecord
            {
                Length = 1f,
                Cuts = [new CutRecord { T = 0f, Target = "Cam1" }],
                Tracks =
                [
                    new TrackRecord
                    {
                        Group = "Cam1",
                        Kind = "camera_move",
                        Keys =
                        [
                            new JsonObject { ["t"] = 0f, ["pos"] = new JsonArray(0f, 0f, 163f), ["rot"] = new JsonArray(0f, 0f, 0f) }
                        ]
                    },
                    new TrackRecord
                    {
                        Group = "Cam1",
                        Kind = "fov",
                        Keys = [new JsonObject { ["t"] = 0f, ["OutVal"] = 0f }]
                    }
                ]
            }
        };

        var moves = new List<CameraMoveRecord>();
        List<ShotRecord> shots = analyzer.Analyze(node, moves, "TestConv", null, out _);

        Assert.AreEqual(1, shots.Count);
        Assert.AreEqual(CorpusShotAnalyzer.DefaultFov, shots[0].Fov);
        Assert.AreEqual("Liara", shots[0].Subject);
        Assert.AreEqual(1, shots[0].InFrame.Count, "Co-located slot Node1 and actor Liara must lift together and merge.");

        // Relative camera move must skip actor-relative Measure and CameraMoveRecord generation
        node.Timeline.Tracks[0].Settings = new JsonObject { ["MoveFrame"] = "IMF_RelativeToInitial" };
        moves.Clear();
        List<ShotRecord> relativeShots = analyzer.Analyze(node, moves, "TestConv", null, out _);
        Assert.IsNull(relativeShots[0].Subject);
        Assert.AreEqual(0, moves.Count);
    }

    [TestMethod]
    public void CorpusFileExtractor_ExtractMoveKeys_MergesMismatchedPosAndEulerTimestamps()
    {
        var props = new PropertyCollection
        {
            new StructProperty("InterpCurveVector", new PropertyCollection
            {
                new ArrayProperty<StructProperty>("Points")
                {
                    new StructProperty("InterpCurvePointVector", new PropertyCollection
                    {
                        new FloatProperty(0f, "InVal"),
                        CommonStructs.Vector3Prop(new Vector3(0f, 0f, 0f), "OutVal")
                    }),
                    new StructProperty("InterpCurvePointVector", new PropertyCollection
                    {
                        new FloatProperty(2f, "InVal"),
                        CommonStructs.Vector3Prop(new Vector3(100f, 0f, 0f), "OutVal")
                    })
                }
            }, "PosTrack"),
            new StructProperty("InterpCurveVector", new PropertyCollection
            {
                new ArrayProperty<StructProperty>("Points")
                {
                    new StructProperty("InterpCurvePointVector", new PropertyCollection
                    {
                        new FloatProperty(0f, "InVal"),
                        CommonStructs.Vector3Prop(new Vector3(0f, 0f, 0f), "OutVal")
                    }),
                    new StructProperty("InterpCurvePointVector", new PropertyCollection
                    {
                        new FloatProperty(1f, "InVal"),
                        CommonStructs.Vector3Prop(new Vector3(0f, 0f, 90f), "OutVal")
                    }),
                    new StructProperty("InterpCurvePointVector", new PropertyCollection
                    {
                        new FloatProperty(2f, "InVal"),
                        CommonStructs.Vector3Prop(new Vector3(0f, 0f, 180f), "OutVal")
                    })
                }
            }, "EulerTrack")
        };

        var track = new TrackRecord { Kind = "camera_move" };
        CorpusFileExtractor.ExtractMoveKeys(props, track);

        Assert.AreEqual(3, track.Keys.Count);
        Assert.AreEqual(1f, CorpusShotAnalyzer.GetFloat(track.Keys[1], "t"), 0.001f);
        Vector3 midPos = CorpusShotAnalyzer.GetVector(track.Keys[1], "pos");
        Assert.AreEqual(50f, midPos.X, 0.01f, "Missing PosTrack sample at t=1 must interpolate to (50,0,0), not default to (0,0,0).");
        Vector3 midRot = CorpusShotAnalyzer.GetVector(track.Keys[1], "rot");
        Assert.AreEqual(90f, midRot.Z, 0.01f);
    }
}
