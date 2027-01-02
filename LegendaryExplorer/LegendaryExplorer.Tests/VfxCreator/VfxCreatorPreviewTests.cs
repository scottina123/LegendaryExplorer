using System;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Presets;
using LegendaryExplorer.Tools.VfxCreator.Preview;
using LegendaryExplorer.Tools.VfxCreator.Serialization;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.VfxCreator;

/// <summary>The VFX Creator draws an effect with the same renderer, and the same result, as the other VFX previews.</summary>
[TestClass]
public class VfxCreatorPreviewTests
{
    private const string Compiling = "Compiling";

    /// <summary>The preview of Package Editor and the Asset Database, without fitting the effect to its grid</summary>
    private sealed class StandardPreview : VfxPreviewRenderContext
    {
        protected override bool FitsEffectToGrid => false;
    }

    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    [DataRow("Flower petals")]
    [DataRow("3D flower petals")]
    public void SavedEffect_LooksTheSameAsInTheStandardPreview(string preset) => WpfTestDispatcher.Run(() =>
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxPreviewTest.pcc", MEGame.LE3);
        ExportEntry system = Save(package, preset);
        string before = Contents(package);

        using var creator = new View(new VfxCreatorRenderContext());
        using var standard = new View(new StandardPreview());
        VfxProjectDocument document = VfxPackageReader.ReadFromExport(system);
        creator.Creator.LoadDocument(document, document.Emitters[0], package, resetSimulation: true);
        standard.Context.Load(new ParticleSystemSourceAdapter().CreateDefinition(system));
        standard.Context.Simulation.Definition.SystemTransform = Matrix4x4.Identity;

        Assert.IsNull(standard.Context.RuntimeWarning, "The saved material should be drawn with the game's shaders");
        Assert.AreEqual(0, creator.Creator.SimulationWarnings.Count, string.Join("; ", creator.Creator.SimulationWarnings));
        byte[] expected = standard.Capture(), actual = creator.Capture();
        AssertDrawsSomething(expected);
        // (curves are read without the keys that make no visible difference)
        int different = expected.Zip(actual, (a, b) => Math.Abs(a - b)).Count(difference => difference > 3);
        Assert.IsTrue(different < expected.Length / 1000, $"{different} of {expected.Length} values differ by more than 3 of 255");
        Assert.AreEqual(before, Contents(package), "The preview only reads the package");
    });

    [TestMethod]
    public void NewEffect_IsDrawnWithTheGamesShaders_WithoutChangingThePackage() => WpfTestDispatcher.Run(() =>
    {
        // Two packages, because one is only previewed
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxPreviewTest.pcc", MEGame.LE3);
        using IMEPackage savedTo = MEPackageHandler.CreateMemoryEmptyPackage("VfxPreviewSaved.pcc", MEGame.LE3);
        ExportEntry system = Save(savedTo, "Flower petals");
        using var creator = new View(new VfxCreatorRenderContext());
        using var standard = new View(new StandardPreview());

        VfxProjectDocument document = VfxPresetCatalog.FindByName("Flower petals").CreateDocument(MEGame.LE3);
        creator.Creator.LoadDocument(document, document.Emitters[0], package, resetSimulation: true);
        AssertDrawsSomething(creator.Capture());
        WaitForShaders(creator.Creator);
        Assert.AreEqual(0, creator.Creator.SimulationWarnings.Count, string.Join("; ", creator.Creator.SimulationWarnings));

        // What's shown is what saving makes
        standard.Context.Load(new ParticleSystemSourceAdapter().CreateDefinition(system));
        standard.Context.Simulation.Definition.SystemTransform = Matrix4x4.Identity;
        byte[] first = creator.Capture();
        CollectionAssert.AreEqual(standard.Capture(), first);

        // Edits show, and the simulation goes on from where it was
        creator.Creator.SeekTo(2f);
        document.Emitters[0].Material.EmissiveIntensity *= 0.25f;
        creator.Creator.LoadDocument(document, document.Emitters[0], package);
        Assert.AreEqual(2f, creator.Creator.Simulation.Time, 0.05f);
        Assert.IsFalse(creator.Creator.SimulationWarnings.Any(w => w.StartsWith(Compiling)), "A parameter's value isn't in the shaders");
        byte[] dimmed = creator.Capture();
        CollectionAssert.AreNotEqual(first, dimmed);
        document.Textures[0].Layers[0].EdgeSoftness = 1f;
        creator.Creator.RefreshProceduralTexture(document.Textures[0]);
        CollectionAssert.AreNotEqual(dimmed, creator.Capture());

        Assert.AreEqual(0, package.ExportCount + package.ImportCount);
    });

    [TestMethod]
    public void ExistingMaterial_WithAnEditedTexture_ShowsTheEdit() => WpfTestDispatcher.Run(() =>
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxPreviewTest.pcc", MEGame.LE3);
        ExportEntry system = Save(package, "Flower petals");
        string before = Contents(package);
        using var creator = new View(new VfxCreatorRenderContext());
        VfxProjectDocument document = VfxPackageReader.ReadFromExport(system);
        creator.Creator.LoadDocument(document, document.Emitters[0], package, resetSimulation: true);
        byte[] original = creator.Capture();

        TextureVariation variation = document.FindTexture(document.Emitters[0].Material.DiffuseTextureId).Variation;
        variation.Hue = 120f;
        creator.Creator.LoadDocument(document, document.Emitters[0], package);
        WaitForShaders(creator.Creator);
        Assert.AreEqual(0, creator.Creator.SimulationWarnings.Count, string.Join("; ", creator.Creator.SimulationWarnings));
        byte[] edited = creator.Capture();
        AssertDrawsSomething(edited);
        CollectionAssert.AreNotEqual(original, edited);

        variation.Hue = 0f;
        creator.Creator.LoadDocument(document, document.Emitters[0], package);
        CollectionAssert.AreEqual(original, creator.Capture());
        Assert.AreEqual(before, Contents(package), "The preview only reads the package");
    });

    [TestMethod]
    public void ModulesThatCantBeEdited_ArePreviewed() => WpfTestDispatcher.Run(() =>
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxPreviewTest.pcc", MEGame.LE3);
        VfxProjectDocument document = VfxPresetCatalog.FindByName("Flower petals").CreateDocument(MEGame.LE3);
        ExportEntry system = VfxPackageGenerator.CommitToPackageAsync(package, document, compileShaders: false).GetAwaiter().GetResult().ParticleSystemExport;
        ExportEntry lod = package.Exports.First(e => e.ClassName == "ParticleLODLevel");
        ExportEntry attractor = package.CreateExport("ParticleModuleAttractorPoint", "ParticleModuleAttractorPoint", lod);
        attractor.WriteProperties([new BoolProperty(true, "bEnabled"), new ByteProperty(1, "LODValidity")]);
        var modules = lod.GetProperty<ArrayProperty<ObjectProperty>>("Modules");
        modules.Add(new ObjectProperty(attractor.UIndex));
        lod.WriteProperty(modules);
        string before = Contents(package);
        Assert.AreEqual(1, new ParticleSystemSourceAdapter().CreateDefinition(system).Emitters[0].PointAttractors.Count);

        // (not shown, so it has no device)
        var context = new VfxCreatorRenderContext();
        document = VfxPackageReader.ReadFromExport(system);
        Assert.IsTrue(document.Emitters[0].HasPreservedModules);
        for (int i = 0; i < 2; i++)
        {
            context.LoadDocument(document, document.Emitters[0], package);
            Assert.AreEqual(1, context.Simulation.Definition.Emitters[0].PointAttractors.Count, string.Join("; ", context.SimulationWarnings));
        }
        Assert.AreEqual(before, Contents(package), "The preview only reads the package");
    });

    /// <summary>Saves the effect with only the shaders a preview draws with: all of them take minutes to compile</summary>
    private static ExportEntry Save(IMEPackage package, string preset)
    {
        VfxProjectDocument document = VfxPresetCatalog.FindByName(preset).CreateDocument(package.Game);
        ExportEntry system = VfxPackageGenerator.CommitToPackageAsync(package, document, compileShaders: false).GetAwaiter().GetResult().ParticleSystemExport;
        VfxPreviewDefinition definition = new ParticleSystemSourceAdapter().CreateDefinition(system);
        for (int i = 0; i < document.Emitters.Count; i++)
        {
            VfxEmitterDefinition emitter = definition.Emitters[i];
            string factory = emitter.RenderMode == VfxEmitterRenderMode.Mesh ? MaterialRenderProxy.VERTEX_FACTORY_TYPE_NAME : VfxGameShaderRenderer.SelectSpriteVertexFactory(emitter);
            var texture = (IEntry)package.Exports.First(e => e.ClassName == "Texture2D" && e.ObjectName.Instanced == document.FindTexture(document.Emitters[i].Material.DiffuseTextureId).Name);
            IEntry[] textures = [texture, null, null];
            VfxPreviewShaderCompiler.CompiledShaders shaders = VfxPreviewShaderCompiler.CompileAsync(package.Game, document.Emitters[i], textures, factory).GetAwaiter().GetResult();
            if (shaders.Error is not null) Assert.Inconclusive(shaders.Error);
            shaders.Install((ExportEntry)emitter.Material, textures);
        }
        return system;
    }

    private static string Contents(IMEPackage package) => string.Join("\n", package.Exports.Select(e => $"{e.InstancedFullPath} {Convert.ToHexString(SHA256.HashData(e.Data))}")
        .Concat(package.Imports.Select(i => i.InstancedFullPath)));

    private static void WaitForShaders(VfxCreatorRenderContext context)
    {
        for (int i = 0; i < 600 && context.SimulationWarnings.Any(w => w.StartsWith(Compiling)); i++) Wait(50);
    }

    private static void AssertDrawsSomething(byte[] pixels)
        => Assert.IsTrue(pixels.Where((_, i) => i % 4 == 1).Count(green => green > 90) > 100, "The particles should be brighter than the background");

    private static void Wait(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>A viewport of its own, off screen, without grid and other aids</summary>
    private sealed class View : IDisposable
    {
        private readonly SceneRenderControl control;
        private readonly Window window;

        public View(VfxPreviewRenderContext context)
        {
            Context = context;
            context.ShowGrid = context.ShowGroundPlane = context.ShowOrigin = context.ShowAxis = false;
            context.BackgroundColor = System.Windows.Media.Color.FromRgb(40, 40, 40);
            if (context is VfxCreatorRenderContext creator) creator.ShowBounds = creator.ShowSpawnShape = creator.ShowWindVector = false;
            control = new SceneRenderControl { Context = context };
            window = new Window
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Width = 640, Height = 480, Content = control,
                ShowInTaskbar = false, ShowActivated = false
            };
            window.Show();
            control.SetShouldRender(true);
            Wait(200);
        }

        public VfxPreviewRenderContext Context { get; }
        public VfxCreatorRenderContext Creator => (VfxCreatorRenderContext)Context;

        /// <summary>The effect's picture after 1.5 seconds</summary>
        public byte[] Capture()
        {
            Context.Camera.FirstPerson = Context.Camera.IsOrthographic = false;
            Context.Camera.Yaw = MathF.PI * 0.78f;
            Context.Camera.Pitch = -0.05f;
            Context.Camera.Roll = 0;
            Context.Camera.FocusDepth = 200f;
            Context.Camera.Position = new Vector3(0, 0, 170f);
            Context.Simulation.Restart();
            Context.Simulation.Play();
            for (int i = 0; i < 45; i++) Context.Simulation.Tick(1f / 30f);
            Context.Simulation.Pause();
            control.MarkRenderDirty();
            Wait(400);
            if (control.CaptureBitmap() is not { } frame)
            {
                Assert.Inconclusive("The viewport has no graphics device here.");
                return null;
            }
            // (the frame rate is written at the top)
            const int top = 50;
            var pixels = new byte[frame.PixelWidth * (frame.PixelHeight - top) * 4];
            frame.CopyPixels(new Int32Rect(0, top, frame.PixelWidth, frame.PixelHeight - top), pixels, frame.PixelWidth * 4, 0);
            return pixels;
        }

        public void Dispose()
        {
            control.Dispose();
            window.Close();
        }
    }
}
