using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Tools.Meshplorer;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorer.UserControls.ExportLoaderControls.MaterialEditor;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.Meshplorer;

[TestClass]
public class MeshplorerMaterialTextureTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    [DataRow(MEGame.LE3)]
    [DataRow(MEGame.ME2)]
    public void TextureRowsReadAndWriteTheirMaterialSlotsWithoutChangingTheMesh(MEGame game)
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("MeshTextures.pcc", game);
        var oldTexture = package.CreateExport("OldTexture", "Texture2D", indexed: false);
        var replacement = package.CreateExport("Replacement", "Texture2D", indexed: false);
        var parent = package.CreateExport("ParentMaterial", "Material", indexed: false);
        var parentBinary = Material.Create();
        parentBinary.SM3MaterialResource.UniformExpressionTextures = [oldTexture.UIndex];
        parentBinary.SM3MaterialResource.Uniform2DTextureExpressions =
        [
            new MaterialUniformExpressionTexture { ExpressionType = "FMaterialUniformExpressionTexture", TextureIndex = oldTexture.UIndex }
        ];
        parent.WriteBinary(parentBinary);
        var material = package.CreateExport("MeshMaterial", "MaterialInstanceConstant", indexed: false);
        material.WriteProperties(new PropertyCollection
        {
            new ObjectProperty(parent, "Parent"),
            new ArrayProperty<StructProperty>(
            [
                new TextureParameter { ParameterName = "Diffuse", ParameterValue = oldTexture.UIndex }.ToStruct(),
                new TextureParameter { ParameterName = "Normal", ParameterValue = oldTexture.UIndex }.ToStruct()
            ], "TextureParameterValues")
        });
        var mesh = package.CreateExport("Mesh", "SkeletalMesh", indexed: false);
        var meshBinary = SkeletalMesh.Create();
        meshBinary.Materials = [material.UIndex];
        mesh.WriteBinary(meshBinary);
        byte[] originalMesh = mesh.Data.ToArray();

        // Isolate control loading; retain the production scan, inline initialization, and commit code.
        var interpreter = (TestBinaryInterpreter)RuntimeHelpers.GetUninitializedObject(typeof(TestBinaryInterpreter));
        interpreter.LoadExport(mesh);
        object[] scanArgs = [mesh.Data, mesh.propsEnd()];
        var scan = (System.Collections.Generic.List<LegendaryExplorer.SharedUI.Interfaces.ITreeItem>)
            Invoke(interpreter, "StartSkeletalMeshScan", scanArgs);
        var materialNode = ((BinInterpNode)scan.Single(item => item is BinInterpNode node && node.Header.Contains("Materials (")))
            .Items.OfType<BinInterpNode>().Single();
        var textures = materialNode.Items.OfType<BinInterpNode>().ToArray();
        Assert.HasCount(3, textures);
        foreach (var node in textures)
        {
            Assert.IsTrue(node.IsTextureReference);
            Assert.AreEqual(-1, node.Offset, "A material reference must never be treated as an offset in the mesh.");
            Invoke(interpreter, "BeginInlineEdit", node);
            Assert.AreEqual(oldTexture.UIndex.ToString(), node.InlineObjectIndexValue);
            Assert.AreEqual(package.GetEntryString(oldTexture.UIndex), node.InlineObjectDisplayValue);
        }

        int changedEvents = 0;
        interpreter.MaterialTextureChanged += (_, _) => changedEvents++;
        var diffuse = textures.Single(node => node.MaterialTexture.Label == "Diffuse");
        Commit(interpreter, diffuse, replacement.UIndex);
        var values = material.GetProperty<ArrayProperty<StructProperty>>("TextureParameterValues");
        Assert.AreEqual(replacement.UIndex, values[0].GetProp<ObjectProperty>("ParameterValue").Value);
        Assert.AreEqual(oldTexture.UIndex, values[1].GetProp<ObjectProperty>("ParameterValue").Value,
            "Changing one parameter must preserve other parameters using the same texture.");
        Assert.AreEqual(oldTexture.UIndex, ObjectBinary.From<Material>(parent).SM3MaterialResource.UniformExpressionTextures.Single());

        var uniform = textures.Single(node => node.MaterialTexture.Material == parent);
        Commit(interpreter, uniform, replacement.UIndex);
        Assert.AreEqual(replacement.UIndex, ObjectBinary.From<Material>(parent).SM3MaterialResource.UniformExpressionTextures.Single());

        Commit(interpreter, diffuse, 0);
        Invoke(interpreter, "BeginInlineEdit", diffuse);
        Assert.AreEqual("None", diffuse.InlineObjectDisplayValue);
        Assert.AreEqual(0, diffuse.GetObjectRefValue(mesh));
        Assert.AreEqual(3, changedEvents);
        Assert.AreEqual(4, interpreter.LoadCount, "Each edit must refresh the rows and notify the mesh preview.");
        Assert.Throws<ArgumentException>(() => diffuse.MaterialTexture.WriteIndex(material.UIndex));
        CollectionAssert.AreEqual(originalMesh, mesh.Data);
        Assert.IsTrue(package.IsModified);
    }

    [TestMethod]
    public void BinaryInterpreterResolvesMaterialAndMicTexturesAndIgnoresNonTextureNodes()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("MeshBinaryTextureResolve.pcc", MEGame.LE3);
        var texture2D = package.CreateExport("Diffuse", "Texture2D", indexed: false);
        var textureCube = package.CreateExport("EnvCube", "TextureCube", indexed: false);
        var defaultTexture = package.CreateExport("Default__Texture2D", "Texture2D", indexed: false);
        defaultTexture.ObjectFlags |= UnrealFlags.EObjectFlags.ClassDefaultObject;
        var importedTexture = new ImportEntry(package)
        {
            ObjectName = "ImportedNormal",
            ClassName = "Texture2D",
            PackageFile = "Engine"
        };
        package.AddImport(importedTexture);

        var parentMaterial = package.CreateExport("ParentMat", "Material", indexed: false);
        var parentBinary = Material.Create();
        parentBinary.SM3MaterialResource.UniformExpressionTextures = [textureCube.UIndex, importedTexture.UIndex, 0];
        parentMaterial.WriteBinary(parentBinary);

        var mic = package.CreateExport("MeshMic", "MaterialInstanceConstant", indexed: false);
        mic.WriteProperties(new PropertyCollection
        {
            new ObjectProperty(parentMaterial, "Parent"),
            new ArrayProperty<StructProperty>(
            [
                new TextureParameter { ParameterName = "Diffuse", ParameterValue = texture2D.UIndex }.ToStruct(),
                new TextureParameter { ParameterName = "DefaultTex", ParameterValue = defaultTexture.UIndex }.ToStruct(),
                new TextureParameter { ParameterName = "NullTex", ParameterValue = 0 }.ToStruct()
            ], "TextureParameterValues")
        });

        var mesh = package.CreateExport("Mesh", "SkeletalMesh", indexed: false);
        var meshBinary = SkeletalMesh.Create();
        meshBinary.Materials = [mic.UIndex];
        mesh.WriteBinary(meshBinary);

        var interpreter = (TestBinaryInterpreter)RuntimeHelpers.GetUninitializedObject(typeof(TestBinaryInterpreter));
        interpreter.LoadExport(mesh);
        object[] scanArgs = [mesh.Data, mesh.propsEnd()];
        var scan = (System.Collections.Generic.List<LegendaryExplorer.SharedUI.Interfaces.ITreeItem>)
            Invoke(interpreter, "StartSkeletalMeshScan", scanArgs);
        var materialNode = ((BinInterpNode)scan.Single(item => item is BinInterpNode node && node.Header.Contains("Materials (")))
            .Items.OfType<BinInterpNode>().Single();
        var textures = materialNode.Items.OfType<BinInterpNode>().ToArray();

        Assert.IsNull(BinaryInterpreterWPF.ResolveSelectedTextureEntry(materialNode, mesh),
            "Selecting the material row itself must not open the texture viewer.");
        Assert.AreSame(texture2D, BinaryInterpreterWPF.ResolveSelectedTextureEntry(
            textures.Single(n => n.MaterialTexture.Label == "Diffuse"), mesh));
        Assert.IsNull(BinaryInterpreterWPF.ResolveSelectedTextureEntry(
            textures.Single(n => n.MaterialTexture.Label == "DefaultTex"), mesh));
        Assert.IsNull(BinaryInterpreterWPF.ResolveSelectedTextureEntry(
            textures.Single(n => n.MaterialTexture.Label == "NullTex"), mesh));
        Assert.AreSame(textureCube, BinaryInterpreterWPF.ResolveSelectedTextureEntry(
            textures.Single(n => n.MaterialTexture.Label == "Texture[0]"), mesh));
        Assert.AreSame(importedTexture, BinaryInterpreterWPF.ResolveSelectedTextureEntry(
            textures.Single(n => n.MaterialTexture.Label == "Texture[1]"), mesh));
        Assert.IsNull(BinaryInterpreterWPF.ResolveSelectedTextureEntry(
            textures.Single(n => n.MaterialTexture.Label == "Texture[2]"), mesh));
    }

    [STATestMethod]
    public void MeshplorerTextureSidePaneOpensForLocalAndImportedTexturesAndSupportsDismissReopen()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(MeshplorerWindow).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));

        using var package = MEPackageHandler.CreateMemoryEmptyPackage("MeshplorerSidePaneTest.pcc", MEGame.LE3);
        var localTexture = package.CreateExport("Diffuse", "Texture2D", indexed: false);
        var importedTexture = new ImportEntry(package)
        {
            ObjectName = "ImportedDiffuse",
            ClassName = "Texture2D",
            PackageFile = "Engine"
        };
        package.AddImport(importedTexture);

        var window = new MeshplorerWindow(enableRecents: false)
        {
            ShowActivated = false,
            ShowInTaskbar = false
        };
        var sidePaneBorder = (Border)window.FindName("TextureSidePaneBorder");
        var sidePaneHost = (ContentControl)window.FindName("TextureSidePaneHost");
        var sidePaneTitle = (TextBlock)window.FindName("TextureSidePaneTitle");
        var popOutButton = (Button)window.FindName("TextureSidePanePopOutButton");
        try
        {
            Assert.AreEqual(Visibility.Collapsed, sidePaneBorder.Visibility);

            // Local texture opens editable compact viewer with Pop Out enabled
            window.UpdateTextureSidePane(localTexture);
            Assert.AreEqual(Visibility.Visible, sidePaneBorder.Visibility);
            Assert.AreEqual(Visibility.Visible, popOutButton.Visibility);
            StringAssert.Contains(sidePaneTitle.Text, "Diffuse");

            var viewer = sidePaneHost.Content as TextureViewerExportLoader;
            Assert.IsNotNull(viewer);
            Assert.IsTrue(viewer.CompactLayout);
            Assert.IsFalse(viewer.IsReadOnly);
            Assert.AreSame(window, viewer.HostingControl);
            Assert.AreSame(localTexture, viewer.CurrentLoadedExport);
            Assert.IsTrue(viewer.ReplaceFromPNGCommand.CanExecute(null));
            Assert.IsTrue(viewer.MoveToTfcCommand.CanExecute(null));

            // Dismissing keeps the same texture hidden until explicitly reopened
            typeof(MeshplorerWindow)
                .GetMethod("CloseTextureSidePaneButton_Click", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [null, new RoutedEventArgs()]);
            Assert.AreEqual(Visibility.Collapsed, sidePaneBorder.Visibility);
            Assert.IsNull(viewer.CurrentLoadedExport);

            window.UpdateTextureSidePane(localTexture, forceReopen: false);
            Assert.AreEqual(Visibility.Collapsed, sidePaneBorder.Visibility);

            window.UpdateTextureSidePane(localTexture, forceReopen: true);
            Assert.AreEqual(Visibility.Visible, sidePaneBorder.Visibility);
            Assert.AreSame(localTexture, viewer.CurrentLoadedExport);

            // Imported texture opens in read-only mode with Pop Out hidden
            window.UpdateTextureSidePane(importedTexture);
            Assert.AreEqual(Visibility.Visible, sidePaneBorder.Visibility);
            Assert.AreEqual(Visibility.Collapsed, popOutButton.Visibility);
            Assert.IsTrue(viewer.IsReadOnly);
            StringAssert.Contains(sidePaneTitle.Text, "Imported — read-only");
            Assert.IsFalse(viewer.ReplaceFromPNGCommand.CanExecute(null));
            Assert.IsFalse(viewer.MoveToTfcCommand.CanExecute(null));

            // Selecting a non-texture collapses the pane and unloads the viewer
            window.UpdateTextureSidePane(null);
            Assert.AreEqual(Visibility.Collapsed, sidePaneBorder.Visibility);
            Assert.IsNull(viewer.CurrentLoadedExport);
        }
        finally
        {
            typeof(MeshplorerWindow)
                .GetMethod("DisposeTextureSidePane", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            ((MeshRenderer)window.FindName("Mesh3DViewer")).Dispose();
            ((LegendaryExplorer.UserControls.SharedToolControls.RecentsControl)window.FindName("RecentsController")).Dispose();
            GC.KeepAlive(window);
        }
    }

    private static object Invoke(BinaryInterpreterWPF interpreter, string name, params object[] args) =>
        typeof(BinaryInterpreterWPF).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(interpreter, args);

    private static void Commit(BinaryInterpreterWPF interpreter, BinInterpNode node, int value) =>
        Assert.IsTrue((bool)Invoke(interpreter, "TryWriteNodeValue", node, null, value.ToString(), null, null));

    private sealed class TestBinaryInterpreter : BinaryInterpreterWPF
    {
        public int LoadCount { get; private set; }
        public override ExportEntry CurrentLoadedExport { get; protected set; }
        public override void LoadExport(ExportEntry exportEntry)
        {
            CurrentLoadedExport = exportEntry;
            LoadCount++;
        }
    }
}
