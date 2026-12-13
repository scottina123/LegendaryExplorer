using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class InterpreterTextureParameterTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void SidePaneResolvesTexturesForMicsMaterialsExpressionsAndOverrides()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("MaterialTextureSidePane.pcc", MEGame.LE3);
        var mic = package.CreateExport("MaterialInstance", "MaterialInstanceConstant", indexed: false);
        var material = package.CreateExport("Material", "Material", indexed: false);
        var expression = package.CreateExport("TextureSample", "MaterialExpressionTextureSampleParameter2D", indexed: false);
        var materialOverride = package.CreateExport("MatOverride", "BioMaterialOverride", indexed: false);
        var unrelated = package.CreateExport("Unrelated", "Object", indexed: false);
        var texture2D = package.CreateExport("Diffuse", "Texture2D", indexed: false);
        var textureCube = package.CreateExport("EnvCube", "TextureCube", indexed: false);

        // MIC ParameterValue and parent TextureParameterValue struct
        var micValueNode = CreateParameterNode(mic, texture2D.UIndex);
        Assert.AreSame(texture2D, InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(micValueNode));
        Assert.AreSame(texture2D, InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(micValueNode.UPParent));

        // MIC TextureCube parameter
        var micCubeNode = CreateParameterNode(mic, textureCube.UIndex);
        Assert.AreSame(textureCube, InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(micCubeNode));

        // Material ReferencedTextures element
        var referencedTextures = new ArrayProperty<ObjectProperty>(new[] { new ObjectProperty(texture2D.UIndex) }, "ReferencedTextures");
        var referencedTexturesNode = new UPropertyTreeViewEntry(referencedTextures) { AttachedExport = material };
        var referencedTextureElement = new UPropertyTreeViewEntry(referencedTextures[0]) { AttachedExport = material, UPParent = referencedTexturesNode };
        Assert.AreSame(texture2D, InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(referencedTextureElement));

        // MaterialExpression Texture property
        var exprTextureNode = new UPropertyTreeViewEntry(new ObjectProperty(texture2D.UIndex, "Texture")) { AttachedExport = expression };
        Assert.AreSame(texture2D, InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(exprTextureNode));

        // BioMaterialOverride m_pTexture and parent TextureOverride struct
        var overrideTextureProp = new ObjectProperty(texture2D.UIndex, "m_pTexture");
        var overrideStruct = new StructProperty("TextureOverride", new PropertyCollection { overrideTextureProp });
        var overrideStructNode = new UPropertyTreeViewEntry(overrideStruct) { AttachedExport = materialOverride };
        var overridePropNode = new UPropertyTreeViewEntry(overrideTextureProp) { AttachedExport = materialOverride, UPParent = overrideStructNode };
        Assert.AreSame(texture2D, InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(overridePropNode));
        Assert.AreSame(texture2D, InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(overrideStructNode));

        // Non-material export referencing a texture should not open the material texture side pane
        var unrelatedTextureNode = new UPropertyTreeViewEntry(new ObjectProperty(texture2D.UIndex, "Texture")) { AttachedExport = unrelated };
        Assert.IsNull(InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(unrelatedTextureNode));
    }

    [TestMethod]
    public void SidePaneResolvesImportedTexturesAndIgnoresInvalidOrNonTextureReferences()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("MaterialTextureSidePaneInvalid.pcc", MEGame.LE3);
        var mic = package.CreateExport("MaterialInstance", "MaterialInstanceConstant", indexed: false);
        var parentMaterial = package.CreateExport("ParentMat", "Material", indexed: false);
        var other = package.CreateExport("OtherObject", "Object", indexed: false);
        var defaultTexture = package.CreateExport("DefaultTexture", "Texture2D", indexed: false);
        defaultTexture.ObjectFlags |= UnrealFlags.EObjectFlags.ClassDefaultObject;

        foreach (int index in new[] { 0, int.MaxValue, int.MinValue, other.UIndex, parentMaterial.UIndex, defaultTexture.UIndex })
        {
            var node = CreateParameterNode(mic, index);
            Assert.IsNull(InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(node),
                $"Non-texture or invalid index {index} should not open the texture side pane.");
            Assert.IsNull(InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(node.UPParent));
        }

        // Selecting MIC Parent (which points to a Material, not a Texture) should not open the side pane
        var parentPropNode = new UPropertyTreeViewEntry(new ObjectProperty(parentMaterial.UIndex, "Parent")) { AttachedExport = mic };
        Assert.IsNull(InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(parentPropNode));

        // Selecting a NameProperty inside TextureParameterValue should not open the side pane
        var namePropNode = new UPropertyTreeViewEntry(new NameProperty("Diffuse", "ParameterName")) { AttachedExport = mic };
        Assert.IsNull(InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(namePropNode));

        // Imported texture entries resolve so the side pane can show them in read-only mode
        var importedTexture = new ImportEntry(package)
        {
            ObjectName = "ImportedDiffuse", ClassName = "Texture2D", PackageFile = "Engine"
        };
        package.AddImport(importedTexture);
        var importedNode = CreateParameterNode(mic, importedTexture.UIndex);
        Assert.AreSame(importedTexture, InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(importedNode));
    }

    [TestMethod]
    public void DefaultMaterialExportsDoNotSupportTextureSidePane()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("DefaultMaterialTextureSidePane.pcc", MEGame.LE3);
        var defaultMic = package.CreateExport("Default__MaterialInstanceConstant", "MaterialInstanceConstant", indexed: false);
        defaultMic.ObjectFlags |= UnrealFlags.EObjectFlags.ClassDefaultObject;
        var texture = package.CreateExport("Diffuse", "Texture2D", indexed: false);

        Assert.IsFalse(InterpreterExportLoader.SupportsTextureSidePane(defaultMic));
        Assert.IsNull(InterpreterExportLoader.ResolveSelectedTextureSidePaneEntry(CreateParameterNode(defaultMic, texture.UIndex)));
    }

    [STATestMethod]
    public void TextureViewerReadOnlyDisablesMutatingCommandsWhileCompactLayoutLoads()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("TextureViewerReadOnly.pcc", MEGame.LE3);
        var texture = package.CreateExport("Diffuse", "Texture2D", indexed: false);

        var viewer = new TextureViewerExportLoader { CompactLayout = true };
        try
        {
            viewer.LoadExport(texture);
            Assert.IsTrue(viewer.ReplaceFromPNGCommand.CanExecute(null));
            Assert.IsTrue(viewer.MoveToTfcCommand.CanExecute(null));

            viewer.IsReadOnly = true;
            Assert.IsFalse(viewer.ReplaceFromPNGCommand.CanExecute(null));
            Assert.IsFalse(viewer.MoveToTfcCommand.CanExecute(null));
            Assert.IsFalse(viewer.DropMipCommand.CanExecute(null));
        }
        finally
        {
            viewer.Dispose();
        }
    }

    [STATestMethod]
    public void SelectingMicTextureOpensAndClosesSideTexturePane()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("MicSidePaneLifecycle.pcc", MEGame.LE3);
        var texture = package.CreateExport("Diffuse", "Texture2D", indexed: false);
        var mic = package.CreateExport("MaterialInstance", "MaterialInstanceConstant", indexed: false);
        var paramStruct = new StructProperty("TextureParameterValue", new PropertyCollection
        {
            new NameProperty("Diffuse", "ParameterName"),
            new ObjectProperty(texture.UIndex, "ParameterValue")
        });
        mic.WriteProperties(new PropertyCollection
        {
            new ArrayProperty<StructProperty>(new[] { paramStruct }, "TextureParameterValues")
        });

        var interpreter = new InterpreterExportLoader();
        try
        {
            interpreter.LoadExport(mic);
            Assert.AreEqual(Visibility.Collapsed, interpreter.TextureSidePaneBorder.Visibility);

            var allNodes = interpreter.PropertyNodes.SelectMany(n => n.FlattenTree()).ToList();
            var textureParamValueNode = allNodes.First(n => n.Property is ObjectProperty { Name.Name: "ParameterValue" });
            var paramNameNode = allNodes.First(n => n.Property is NameProperty { Name.Name: "ParameterName" });

            interpreter.TreeSelectedItem = textureParamValueNode;
            textureParamValueNode.IsSelected = true;
            interpreter.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);

            // Trigger selection directly since the control is not in a visual tree window during headless STA test
            typeof(InterpreterExportLoader)
                .GetMethod("ApplySelectedTreeItem", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(interpreter, new object[] { textureParamValueNode });

            Assert.AreEqual(Visibility.Visible, interpreter.TextureSidePaneBorder.Visibility);
            var hostedViewer = interpreter.TextureSidePaneHost.Content as TextureViewerExportLoader;
            Assert.IsNotNull(hostedViewer);
            Assert.IsTrue(hostedViewer.CompactLayout);
            Assert.IsFalse(hostedViewer.IsReadOnly);
            Assert.AreSame(texture, hostedViewer.CurrentLoadedExport);

            // Selecting a non-texture property collapses the side pane and unloads the viewer
            typeof(InterpreterExportLoader)
                .GetMethod("ApplySelectedTreeItem", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(interpreter, new object[] { paramNameNode });

            Assert.AreEqual(Visibility.Collapsed, interpreter.TextureSidePaneBorder.Visibility);
            Assert.IsNull(hostedViewer.CurrentLoadedExport);
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    private static UPropertyTreeViewEntry CreateParameterNode(ExportEntry owner, int index,
        string arrayName = "TextureParameterValues", string structType = "TextureParameterValue",
        string propertyName = "ParameterValue")
    {
        var value = new ObjectProperty(index, propertyName);
        var parameter = new StructProperty(structType, new PropertyCollection { value });
        var array = new ArrayProperty<StructProperty>(new[] { parameter }, arrayName);
        var arrayNode = new UPropertyTreeViewEntry(array) { AttachedExport = owner };
        var parameterNode = new UPropertyTreeViewEntry(parameter) { AttachedExport = owner, UPParent = arrayNode };
        var valueNode = new UPropertyTreeViewEntry(value) { AttachedExport = owner, UPParent = parameterNode };
        arrayNode.ChildrenProperties.Add(parameterNode);
        parameterNode.ChildrenProperties.Add(valueNode);
        return valueNode;
    }
}
