using System;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Presets;
using LegendaryExplorer.Tools.VfxCreator.Preview;
using LegendaryExplorer.Tools.VfxCreator.Randomization;
using LegendaryExplorer.Tools.VfxCreator.Serialization;
using LegendaryExplorer.Tools.VfxCreator.UI;
using LegendaryExplorerCore.Packages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.VfxCreator;

[TestClass]
public class VfxRandomizerTests
{
    private static VfxProjectDocument Preset(string name) => VfxPresetCatalog.FindByName(name).CreateDocument(MEGame.LE3);

    private static VfxRandomizerOptions Options(int seed, float strength = 1f) => new() { Seed = seed, Strength = strength };

    private static VfxRandomizerOptions Only(string category, int seed = 7)
    {
        VfxRandomizerOptions options = Options(seed);
        foreach (string name in Categories) typeof(VfxRandomizerOptions).GetProperty(name)!.SetValue(options, name == category);
        return options;
    }

    private static readonly string[] Categories =
    [
        nameof(VfxRandomizerOptions.Emission), nameof(VfxRandomizerOptions.SpawnArea), nameof(VfxRandomizerOptions.Lifetime),
        nameof(VfxRandomizerOptions.Movement), nameof(VfxRandomizerOptions.Size), nameof(VfxRandomizerOptions.Rotation),
        nameof(VfxRandomizerOptions.Color), nameof(VfxRandomizerOptions.GlowAndOpacity), nameof(VfxRandomizerOptions.Textures),
        nameof(VfxRandomizerOptions.Mesh)
    ];

    [TestMethod]
    public void SameSeed_SameResult_AndTheSourceIsUntouched()
    {
        VfxProjectDocument source = Preset("Campfires");
        string before = source.ToJson();

        string a = VfxRandomizer.Randomize(source, Options(1234)).ToJson();
        Assert.AreEqual(a, VfxRandomizer.Randomize(source, Options(1234)).ToJson());
        Assert.AreNotEqual(a, VfxRandomizer.Randomize(source, Options(1235)).ToJson());
        Assert.AreNotEqual(before, a);
        Assert.AreEqual(before, source.ToJson());
        Assert.AreEqual(before, VfxRandomizer.Randomize(source, Options(1234, strength: 0f)).ToJson());
    }

    [TestMethod]
    public void EveryPreset_StaysValidAtFullStrength()
    {
        foreach (VfxPresetDescriptor preset in VfxPresetCatalog.BuiltInPresets)
        {
            VfxProjectDocument source = preset.CreateDocument(MEGame.LE3);
            for (int seed = 0; seed < 12; seed++)
            {
                VfxRandomizerOptions options = Options(seed);
                options.HueRange = 180f;
                options.TintNeutralColors = seed % 2 == 0;
                options.LinkEmitters = seed % 3 != 0;
                VfxProjectDocument doc = VfxRandomizer.Randomize(source, options);
                string context = $"{preset.Name}, seed {seed}";

                // JSON can't hold NaN or infinity, so this also finds those
                VfxProjectDocument.FromJson(doc.ToJson());
                Assert.IsTrue(VfxAssetValidator.Validate(doc).IsValid, context);
                for (int i = 0; i < doc.Emitters.Count; i++)
                {
                    VfxEmitterDocument emitter = doc.Emitters[i];
                    Assert.IsTrue(emitter.MaxParticles >= source.Emitters[i].MaxParticles, context);
                    Assert.IsTrue(emitter.MaxParticles <= Math.Max(source.Emitters[i].MaxParticles, 2000), context);
                    Assert.IsTrue(emitter.ShapeInnerRadius <= emitter.ShapeRadius || source.Emitters[i].ShapeInnerRadius > source.Emitters[i].ShapeRadius, context);
                    Assert.AreEqual(source.Emitters[i].Gravity == 0f, emitter.Gravity == 0f, context);
                    Assert.IsTrue(new[] { emitter.InitialColor.R, emitter.InitialColor.G, emitter.InitialColor.B }.All(c => c >= 0f), context);
                }
                Assert.IsTrue(doc.BoundsMaxX >= source.BoundsMaxX && doc.BoundsMinX <= source.BoundsMinX, context);
            }
        }
    }

    /// <summary>Even at the default strength, no seed may give a variation that looks like the original.</summary>
    [TestMethod]
    public void DefaultSettings_AlwaysChangeTheLookClearly()
    {
        VfxProjectDocument source = Preset("Flower petals");
        for (int seed = 0; seed < 200; seed++)
        {
            VfxEmitterDocument before = source.Emitters[0];
            VfxEmitterDocument after = VfxRandomizer.Randomize(source, new VfxRandomizerOptions { Seed = seed }).Emitters[0];
            float Change(float a, float b) => Math.Max(a / b, b / a);
            Assert.IsTrue(Change(after.InitialSize.Max.X, before.InitialSize.Max.X) > 1.25f, $"Size, seed {seed}");
            Assert.IsTrue(Change(after.SpawnRate.Constant, before.SpawnRate.Constant) > 1.3f, $"Spawn rate, seed {seed}");
            Vector3 Hue(VfxColorProperty c) => Vector3.Normalize(new Vector3(c.MinR, c.MinG, c.MinB));
            Assert.IsTrue(Vector3.Distance(Hue(after.InitialColor), Hue(before.InitialColor)) > 0.15f, $"Color, seed {seed}");
        }
    }

    [TestMethod]
    public void EachCategory_ChangesSomething_AndIsIndependentOfTheOthers()
    {
        VfxProjectDocument source = Preset("3D flower petals");
        string[] results = Categories.Select(c => VfxRandomizer.Randomize(source, Only(c)).ToJson()).ToArray();
        Assert.IsTrue(results.All(r => r != source.ToJson()));
        Assert.AreEqual(Categories.Length, results.Distinct().Count());
        Assert.AreEqual(source.ToJson(), VfxRandomizer.Randomize(source, Only("none")).ToJson());

        Vector3 sizeAlone = VfxRandomizer.Randomize(source, Only(nameof(VfxRandomizerOptions.Size))).Emitters[0].InitialSize.Max;
        VfxProjectDocument all = VfxRandomizer.Randomize(source, Options(7));
        Assert.AreEqual(sizeAlone, all.Emitters[0].InitialSize.Max);
        Assert.AreEqual(source.Emitters[0].SpawnRate.Constant, VfxRandomizer.Randomize(source, Only(nameof(VfxRandomizerOptions.Size))).Emitters[0].SpawnRate.Constant);
    }

    [TestMethod]
    public void Color_LeavesWhiteAlone_UnlessAskedToTintIt()
    {
        VfxProjectDocument source = VfxProjectDocument.CreateEmpty();
        VfxRandomizerOptions options = Only(nameof(VfxRandomizerOptions.Color));
        options.TintNeutralColors = false;
        VfxColorProperty white = VfxRandomizer.Randomize(source, options).Emitters[0].InitialColor;
        Assert.AreEqual(white.R, white.G, 1e-4f);
        Assert.AreEqual(white.R, white.B, 1e-4f);

        options.TintNeutralColors = true;
        VfxColorProperty tinted = VfxRandomizer.Randomize(source, options).Emitters[0].InitialColor;
        Assert.IsTrue(Math.Max(tinted.R, Math.Max(tinted.G, tinted.B)) - Math.Min(tinted.R, Math.Min(tinted.G, tinted.B)) > 0.3f);
    }

    [TestMethod]
    public void LinkedEmitters_ChangeTogether()
    {
        VfxProjectDocument source = Preset("Campfires");
        Assert.IsTrue(source.Emitters.Count > 1);
        float[] Factors(bool link)
        {
            VfxRandomizerOptions options = Only(nameof(VfxRandomizerOptions.Lifetime));
            options.LinkEmitters = link;
            VfxProjectDocument doc = VfxRandomizer.Randomize(source, options);
            return doc.Emitters.Select((e, i) => e.Lifetime.Max / source.Emitters[i].Lifetime.Max).ToArray();
        }
        Assert.IsTrue(Factors(link: true).All(f => Math.Abs(f - Factors(link: true)[0]) < 1e-4f));
        Assert.IsTrue(Math.Abs(Factors(link: false)[0] - Factors(link: false)[1]) > 1e-3f);
    }

    [TestMethod]
    public void SelectedEmitterOnly_LeavesTheOthersAndSharedTexturesAlone()
    {
        VfxProjectDocument source = Preset("Flower petals");
        VfxEmitterDocument other = source.Emitters[0].Clone(newId: true);
        source.Emitters.Add(other);
        VfxRandomizerOptions options = Options(3);
        options.SelectedEmitterOnly = true;

        VfxProjectDocument doc = VfxRandomizer.Randomize(source, options, source.Emitters[0].Id);
        Assert.AreNotEqual(source.Emitters[0].SpawnRate.Constant, doc.Emitters[0].SpawnRate.Constant);
        Assert.AreEqual(other.SpawnRate.Constant, doc.Emitters[1].SpawnRate.Constant);
        Assert.AreEqual(source.Textures[0].Layers[0].Seed, doc.Textures[0].Layers[0].Seed);
    }

    [TestMethod]
    public void Session_VariesTheOriginal_UntilTheEffectIsEdited()
    {
        var session = new VfxRandomizerSession();
        VfxProjectDocument original = Preset("Flower petals");
        VfxProjectDocument first = session.Randomize(original, Options(1), null);
        Assert.IsTrue(session.IsVariation(first));
        Assert.IsFalse(session.IsVariation(original));

        // A second seed starts from the original again, and renaming or muting in between is kept
        first.Emitters[0].Name = "Renamed";
        first.Emitters[0].IsMuted = true;
        VfxProjectDocument second = session.Randomize(first, Options(2), null);
        Assert.AreEqual(VfxRandomizer.Randomize(original, Options(2)).Emitters[0].SpawnRate.Constant, second.Emitters[0].SpawnRate.Constant);
        Assert.AreEqual("Renamed", second.Emitters[0].Name);
        Assert.IsTrue(second.Emitters[0].IsMuted);

        // After an edit the edited effect is the original
        second.Emitters[0].Drag += 1f;
        Assert.IsFalse(session.IsVariation(second));
        VfxProjectDocument third = session.Randomize(second, Options(3), null);
        Assert.AreEqual(VfxRandomizer.Randomize(second, Options(3)).Emitters[0].SpawnRate.Constant, third.Emitters[0].SpawnRate.Constant);

        // Moving on to a single emitter keeps what the last variation did
        VfxRandomizerOptions single = Options(4);
        single.SelectedEmitterOnly = true;
        Guid id = third.Emitters[0].Id;
        Assert.IsFalse(session.WouldReplace(third, single, id));
        VfxProjectDocument fourth = session.Randomize(third, single, id);
        Assert.IsTrue(session.WouldReplace(fourth, single, id));
        Assert.AreEqual(VfxRandomizer.Randomize(third, single, id).Emitters[0].SpawnRate.Constant, fourth.Emitters[0].SpawnRate.Constant);
    }

    [TestMethod]
    public void RandomizeButton_MakesAnUndoableVariation_ThatTheSettingsUpdate()
    {
        WpfTestDispatcher.Run(() =>
        {
            var window = new VfxCreatorWindow();
            try
            {
                VfxProjectDocument Document() => (VfxProjectDocument)typeof(VfxCreatorWindow)
                    .GetField("document", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window);
                float Rate() => Document().Emitters[0].SpawnRate.Constant;
                float original = Rate();
                VfxProjectDocument source = Document().Clone();

                var preview = (VfxCreatorRenderContext)typeof(VfxCreatorWindow)
                    .GetField("renderContext", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window);
                float PreviewRate() => preview.Simulation.Definition.Emitters[0].SpawnRate.Evaluate(0f, 0.5f);

                // Without this style the undo and redo buttons fall back to white ones in the dark themes
                Assert.IsNotNull(((FrameworkElement)window.FindName("UndoButton")).TryFindResource("EditorIconButton"));

                // Choosing what to apply it to changes nothing by itself
                window.RandomizerOptions.SelectedEmitterOnly = true;
                Wait(400);
                Assert.AreEqual(original, Rate());
                window.RandomizerOptions.SelectedEmitterOnly = false;
                Wait(400);
                Assert.AreEqual(original, Rate());

                // The other settings show at once, in the preview too, without using the button first
                window.RandomizerOptions.Seed = 42;
                window.RandomizerOptions.Strength = 1f;
                Wait(400);
                Assert.AreNotEqual(original, Rate());
                Assert.AreEqual(Rate() * Document().Emitters[0].SpawnRateScale, PreviewRate(), 1e-3f);
                window.UndoCommand.Execute(1);
                Assert.AreEqual(original, Rate());

                // The button uses a seed that was set, then picks new ones
                var button = (SplitButton)window.FindName("RandomizeButton");
                window.RandomizerOptions.Seed = 43;
                window.RandomizerOptions.Strength = 0.9f;
                button.RaiseEvent(new RoutedEventArgs(SplitButton.ClickEvent, button));
                Assert.AreEqual(43, window.RandomizerOptions.Seed);
                float at43 = Rate();
                Assert.AreEqual(VfxRandomizer.Randomize(source, window.RandomizerOptions).Emitters[0].SpawnRate.Constant, at43);
                Assert.AreNotEqual(original, at43);
                Assert.AreEqual(at43 * Document().Emitters[0].SpawnRateScale, PreviewRate(), 1e-3f);
                button.RaiseEvent(new RoutedEventArgs(SplitButton.ClickEvent, button));
                Assert.AreNotEqual(43, window.RandomizerOptions.Seed);

                // A setting updates the variation, from the original effect
                window.RandomizerOptions.Seed = 42;
                window.RandomizerOptions.Strength = 0.25f;
                Wait(400);
                Assert.AreEqual(VfxRandomizer.Randomize(source, window.RandomizerOptions).Emitters[0].SpawnRate.Constant, Rate());

                window.UndoCommand.Execute(3);
                Assert.AreEqual(original, Rate());
                window.RedoCommand.Execute(1);
                Assert.AreEqual(at43, Rate());
            }
            finally
            {
                window.Close();
            }
        });
    }

    [TestMethod]
    public void MeshParticles_AreDrawnInTheViewport()
    {
        WpfTestDispatcher.Run(() =>
        {
            var window = new VfxCreatorWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Width = 1200, Height = 800, ShowInTaskbar = false, ShowActivated = false
            };
            try
            {
                window.Show();
                T Field<T>(string name) => (T)typeof(VfxCreatorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window);
                typeof(VfxCreatorWindow).GetMethod("LoadDocument", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
                    .Invoke(window, [Preset("3D flower petals"), true, true]);
                var context = Field<VfxCreatorRenderContext>("renderContext");
                context.Camera.FirstPerson = false;
                context.Camera.FocusDepth = 330f;
                context.Camera.Pitch = -0.05f;
                context.Camera.Position = new Vector3(0f, 0f, 175f);
                context.SeekTo(3f, true);
                Wait(900);

                if (Field<SceneRenderControl>("Viewport3D").CaptureBitmap() is not { } frame)
                {
                    Assert.Inconclusive("The viewport has no graphics device here.");
                    return;
                }
                var pixels = new byte[frame.PixelWidth * frame.PixelHeight * 4];
                frame.CopyPixels(pixels, frame.PixelWidth * 4, 0);
                // Only the petals are this pale: the grid, bounds and axes are dark or strongly colored
                int pale = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    if (Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2])) > 150) pale++;
                }
                Assert.IsTrue(pale > 300, $"{pale} petal pixels");
            }
            finally
            {
                window.Close();
            }
        });
    }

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
}
