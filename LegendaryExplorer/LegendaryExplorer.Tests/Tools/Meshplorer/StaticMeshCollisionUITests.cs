using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using BinaryPack;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Converters;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.Meshplorer;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.Meshplorer;

[TestClass]
public class StaticMeshCollisionUITests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void TreeViewEntry_ShowsStaticMeshCollisionSubtitle_AndRefreshesWhenCollisionChanges()
    {
        bool previousSetting = Settings.PackageEditor_ShowTreeEntrySubText;
        try
        {
            Settings.PackageEditor_ShowTreeEntrySubText = true;
            using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("TreeCollisionSubtitle.pcc", MEGame.LE3);
            ExportEntry mesh = CreateBoxStaticMesh(pcc, "SM_Crate");

            using var meshNode = new TreeViewEntry(mesh);
            Assert.AreEqual("No collision", meshNode.SubText);

            StaticMeshCollisionGenerationResult result = StaticMeshCollisionHelper.GenerateCollision(
                mesh, StaticMeshCollisionMode.BoundingBox);
            Assert.AreEqual("Has collision", meshNode.SubText);

            using var bodyNode = new TreeViewEntry(result.BodySetupExport) { Parent = meshNode };
            // Clearing AggGeom on the child RB_BodySetup refreshes the parent StaticMesh node's subtitle.
            result.BodySetupExport.WritePropertiesAndBinary([], RB_BodySetup.Create());
            Assert.AreEqual("No collision", meshNode.SubText);
        }
        finally
        {
            Settings.PackageEditor_ShowTreeEntrySubText = previousSetting;
        }
    }

    [TestMethod]
    public void StaticMeshCollisionSubtitleConverter_ReturnsExpectedTextAndVisibility()
    {
        using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("ConverterCollision.pcc", MEGame.LE3);
        ExportEntry staticMesh = CreateBoxStaticMesh(pcc, "SM_Panel");
        ExportEntry skelMesh = pcc.CreateExport("SKM_Test", "SkeletalMesh", indexed: false);

        var converter = new StaticMeshCollisionSubtitleConverter();

        Assert.AreEqual("No collision", converter.Convert(staticMesh, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.AreEqual(Visibility.Visible, converter.Convert(staticMesh, typeof(Visibility), "Visibility", CultureInfo.InvariantCulture));
        Assert.IsNull(converter.Convert(skelMesh, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.AreEqual(Visibility.Collapsed, converter.Convert(skelMesh, typeof(Visibility), "Visibility", CultureInfo.InvariantCulture));

        StaticMeshCollisionHelper.GenerateCollision(staticMesh, StaticMeshCollisionMode.BoundingBox);
        Assert.AreEqual("Has collision", converter.Convert(new object[] { staticMesh, true, true }, typeof(string), null, CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public async Task AssetDatabaseScannerAndUpdater_TrackStaticMeshCollisionStatus_AndExposeToAssetPicker()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_sm_coll_db_{Guid.NewGuid():N}");
        string modCooked = Path.Combine(tempDir, "Game", "BIOGame", "DLC", "DLC_MOD_CollisionTest", "CookedPCConsole");
        Directory.CreateDirectory(modCooked);

        try
        {
            string pkgPath = Path.Combine(modCooked, "BioD_CollisionTest.pcc");
            using (IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage(pkgPath, MEGame.LE3))
            {
                CreateBoxStaticMesh(pcc, "SM_NoCollYet");
                pcc.Save(pkgPath);
            }

            var initialDb = new AssetDB
            {
                Game = MEGame.LE3,
                GenerationDate = DateTime.Now.ToString(),
                DatabaseVersion = AssetDatabaseWindow.dbCurrentBuild,
                Localization = MELocalization.INT,
                ContentDir = ["Unknown", "BioGame"],
                FileList = []
            };
            string dbPath = Path.Combine(tempDir, "AssetDBLE3.zip");
            WriteAssetDbZip(dbPath, MEGame.LE3, initialDb);

            // Initial scan sees NoCollision.
            AssetDBFileUpdateResult firstUpdate = await AssetDBFileUpdater.UpdateFilesAsync(MEGame.LE3, dbPath, [pkgPath]);
            Assert.IsTrue(firstUpdate.Success, firstUpdate.ErrorMessage);
            AssetDB db1 = ReadAssetDbZip(dbPath, MEGame.LE3);
            MeshRecord rec1 = db1.Meshes.Single(m => m.MeshName == "SM_NoCollYet");
            Assert.AreEqual(StaticMeshCollisionStatus.NoCollision, rec1.CollisionStatus);
            Assert.AreEqual("No collision", rec1.CollisionSubtitle);

            // AssetCatalog / AssetPicking propagate the subtitle to AssetPickerWindow choices.
            AssetCatalog catalog1 = AssetCatalog.Build(db1, (dir, file) => new IndexedFile(pkgPath, AssetOrigin.Mod, dir));
            IndexedAsset indexed1 = catalog1.Find(rec1.InstancedFullPath);
            Assert.IsNotNull(indexed1);
            Assert.AreEqual("No collision", indexed1.Details);
            Assert.AreEqual("No collision", AssetChoice.FromIndex(indexed1).Subtitle);

            // Generate collision, save package, and incrementally update the DB.
            using (IMEPackage pcc = MEPackageHandler.OpenMEPackage(pkgPath))
            {
                ExportEntry mesh = pcc.Exports.Single(e => e.ObjectName == "SM_NoCollYet");
                StaticMeshCollisionHelper.GenerateCollision(mesh, StaticMeshCollisionMode.AutoConvex);
                pcc.Save();
            }

            AssetDBFileUpdateResult secondUpdate = await AssetDBFileUpdater.UpdateFilesAsync(MEGame.LE3, dbPath, [pkgPath]);
            Assert.IsTrue(secondUpdate.Success, secondUpdate.ErrorMessage);
            AssetDB db2 = ReadAssetDbZip(dbPath, MEGame.LE3);
            MeshRecord rec2 = db2.Meshes.Single(m => m.MeshName == "SM_NoCollYet");
            Assert.AreEqual(StaticMeshCollisionStatus.HasCollision, rec2.CollisionStatus);
            Assert.AreEqual("Has collision", rec2.CollisionSubtitle);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [STATestMethod]
    public void MeshplorerAndPackageEditor_ExposeGenerateCollisionInContextMenu()
    {
        EnsureWpfResources();

        using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("ContextMenus.pcc", MEGame.LE3);
        ExportEntry staticMesh = CreateBoxStaticMesh(pcc, "SM_MenuTest");
        ExportEntry skelMesh = pcc.CreateExport("SKM_MenuTest", "SkeletalMesh", indexed: false);

        var meshplorer = new MeshplorerWindow(enableRecents: false);
        try
        {
            var list = (ListBox)meshplorer.FindName("MeshExportsList");
            var menu = (ContextMenu)list.Resources["MyMenu"];
            MenuItem generateItem = menu.Items.OfType<MenuItem>()
                .SingleOrDefault(mi => Equals(mi.Tag, "GenerateStaticMeshCollision"));
            Assert.IsNotNull(generateItem, "Meshplorer item context menu should include Generate Collision.");

            var staticItem = new ListBoxItem { DataContext = staticMesh };
            menu.PlacementTarget = staticItem;
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            Assert.AreEqual(Visibility.Visible, generateItem.Visibility);

            var skelItem = new ListBoxItem { DataContext = skelMesh };
            menu.PlacementTarget = skelItem;
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            Assert.AreEqual(Visibility.Collapsed, generateItem.Visibility);
        }
        finally
        {
            meshplorer.Mesh3DViewer.Dispose();
        }

        var packageEditor = new PackageEditorWindow();
        try
        {
            var entryMenu = (ContextMenu)packageEditor.Resources["EntryContextMenu"];
            MenuItem peGenerateItem = entryMenu.Items.OfType<MenuItem>()
                .SingleOrDefault(mi => Equals(mi.Tag, "GenerateStaticMeshCollision"));
            Assert.IsNotNull(peGenerateItem, "Package Editor EntryContextMenu should include Generate Collision.");
        }
        finally
        {
            packageEditor.Close();
        }
    }

    [TestMethod]
    public void InterpreterPropertyNode_ShowsStaticMeshCollisionSubtitle_UpdatesOnIndexChange_AndMatchesFilter()
    {
        using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterCollision.pcc", MEGame.LE3);
        ExportEntry noCollMesh = CreateBoxStaticMesh(pcc, "SM_Barrel_NoColl");
        ExportEntry withCollMesh = CreateBoxStaticMesh(pcc, "SM_Barrel_WithColl");
        StaticMeshCollisionHelper.GenerateCollision(withCollMesh, StaticMeshCollisionMode.BoundingBox);

        ExportEntry component = pcc.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", indexed: false);
        var smProp = new ObjectProperty(noCollMesh, "StaticMesh");
        component.WriteProperty(smProp);

        ExportEntry actor = pcc.CreateExport("StaticMeshActor_0", "StaticMeshActor", indexed: false);
        var compProp = new ObjectProperty(component, "StaticMeshComponent");
        actor.WriteProperty(compProp);

        // Direct StaticMesh ObjectProperty row (like in StaticMeshComponent).
        var meshPropNode = new UPropertyTreeViewEntry
        {
            AttachedExport = component,
            Property = smProp
        };
        Assert.IsTrue(meshPropNode.HasStaticMeshCollisionSubtitle);
        Assert.AreEqual("No collision", meshPropNode.StaticMeshCollisionSubtitle);
        Assert.IsTrue(InterpreterExportLoader.NodeMatchesToken(meshPropNode, "no collision"));

        // Changing the inline object index live switches the subtitle to the new mesh's collision status.
        meshPropNode.InlineObjectIndexValue = withCollMesh.UIndex.ToString();
        Assert.AreEqual("Has collision", meshPropNode.StaticMeshCollisionSubtitle);
        Assert.IsTrue(InterpreterExportLoader.NodeMatchesToken(meshPropNode, "has collision"));

        // ObjectProperty referencing a StaticMeshComponent (like StaticMeshActor.StaticMeshComponent).
        var compPropNode = new UPropertyTreeViewEntry
        {
            AttachedExport = actor,
            Property = compProp
        };
        Assert.IsTrue(compPropNode.HasStaticMeshCollisionSubtitle);
        Assert.AreEqual("SM_Barrel_NoColl — No collision", compPropNode.StaticMeshCollisionSubtitle);

        // Root export header in Interpreter includes collision status for StaticMesh and StaticMeshComponent.
        MethodInfo getHeader = typeof(InterpreterExportLoader).GetMethod(
            "GetExportHeaderDisplayName", BindingFlags.Static | BindingFlags.NonPublic)!;
        string meshHeader = (string)getHeader.Invoke(null, [withCollMesh, false])!;
        StringAssert.Contains(meshHeader, "Has collision");
        string compHeader = (string)getHeader.Invoke(null, [component, false])!;
        StringAssert.Contains(compHeader, "SM_Barrel_NoColl (No collision)");
    }

    private static void EnsureWpfResources()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(MeshplorerWindow).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
    }

    private static ExportEntry CreateBoxStaticMesh(IMEPackage pcc, string name)
    {
        ExportEntry export = pcc.CreateExport(name, "StaticMesh", indexed: false);
        Vector3[] verts =
        [
            new(-40, -40, 0), new(40, -40, 0), new(40, 40, 0), new(-40, 40, 0),
            new(-40, -40, 80), new(40, -40, 80), new(40, 40, 80), new(-40, 40, 80)
        ];
        ushort[] indices =
        [
            0, 2, 1, 0, 3, 2,
            4, 5, 6, 4, 6, 7,
            0, 1, 5, 0, 5, 4,
            2, 3, 7, 2, 7, 6,
            0, 4, 7, 0, 7, 3,
            1, 2, 6, 1, 6, 5
        ];

        var fullVerts = Enumerable.Range(0, verts.Length).Select(_ => new StaticMeshVertexBuffer.StaticMeshFullVertex
        {
            TangentX = new PackedNormal(255, 128, 128, 128),
            TangentZ = new PackedNormal(128, 128, 255, 255),
            HalfPrecisionUVs = [new Vector2DHalf(0, 0)]
        }).ToArray();

        StaticMesh sm = StaticMesh.Create();
        sm.LODModels =
        [
            new StaticMeshRenderData
            {
                RawTriangles = [],
                Elements =
                [
                    new StaticMeshElement
                    {
                        EnableCollision = true,
                        OldEnableCollision = true,
                        bEnableShadowCasting = true,
                        FirstIndex = 0,
                        NumTriangles = (uint)(indices.Length / 3),
                        MinVertexIndex = 0,
                        MaxVertexIndex = (uint)(verts.Length - 1),
                        MaterialIndex = 0,
                        Fragments = [new FragmentRange(0, indices.Length / 3)]
                    }
                ],
                PositionVertexBuffer = new PositionVertexBuffer { Stride = 12, NumVertices = (uint)verts.Length, VertexData = verts },
                VertexBuffer = new StaticMeshVertexBuffer { NumTexCoords = 1, NumVertices = (uint)verts.Length, VertexData = fullVerts },
                ColorVertexBuffer = new ColorVertexBuffer(),
                ShadowExtrusionVertexBuffer = new ExtrusionVertexBuffer { Stride = 4, VertexData = [] },
                NumVertices = (uint)verts.Length,
                IndexBuffer = indices,
                WireframeIndexBuffer = [],
                Edges = [],
                ShadowTriangleDoubleSided = [],
                xmlFile = []
            }
        ];
        export.WriteBinary(sm);
        return export;
    }

    private static void WriteAssetDbZip(string zipPath, MEGame game, AssetDB db)
    {
        if (File.Exists(zipPath)) File.Delete(zipPath);
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
        var entry = zip.CreateEntry($"MasterDB.{game}_{build}.bin", CompressionLevel.Fastest);
        using Stream stream = entry.Open();
        BinaryConverter.Serialize(db, stream);
    }

    private static AssetDB ReadAssetDbZip(string zipPath, MEGame game)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
        var entry = zip.GetEntry($"MasterDB.{game}_{build}.bin");
        Assert.IsNotNull(entry);
        using Stream stream = entry.Open();
        return BinaryConverter.Deserialize<AssetDB>(stream);
    }
}
