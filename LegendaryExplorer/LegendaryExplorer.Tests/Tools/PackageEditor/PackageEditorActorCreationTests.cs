using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.PackageEditor;

[TestClass]
public class PackageEditorActorCreationTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);
    [STATestMethod]
    public void CreateMenuCommandsRespectLoadedPackageAndGame()
    {
        var window = new PackageEditorWindow();
        try
        {
            Assert.IsFalse(window.CreateStaticMeshActorCommand.CanExecute(null));
            Assert.IsFalse(window.CreateInterpActorCommand.CanExecute(null));
            Assert.IsFalse(window.CreateEmitterCommand.CanExecute(null));
            Assert.IsFalse(window.CreateDecalActorCommand.CanExecute(null));
            Assert.IsFalse(window.CreateLensFlareSourceCommand.CanExecute(null));
            Assert.IsFalse(window.CreatePointOfInterestCommand.CanExecute(null));
            Assert.IsFalse(window.CreateLightActorCommand.CanExecute("PointLight"));

            using IMEPackage le1 = MEPackageHandler.CreateMemoryEmptyPackage("CreateMenuLE1.pcc", MEGame.LE1);
            SetWindowPackage(window, le1);
            Assert.IsTrue(window.CreateDecalActorCommand.CanExecute(null));
            Assert.IsFalse(window.CreateLensFlareSourceCommand.CanExecute(null));
            Assert.IsFalse(window.CreatePointOfInterestCommand.CanExecute(null));

            using IMEPackage le2 = MEPackageHandler.CreateMemoryEmptyPackage("CreateMenuLE2.pcc", MEGame.LE2);
            SetWindowPackage(window, le2);
            Assert.IsTrue(window.CreateStaticMeshActorCommand.CanExecute(null));
            Assert.IsTrue(window.CreateInterpActorCommand.CanExecute(null));
            Assert.IsTrue(window.CreateEmitterCommand.CanExecute(null));
            Assert.IsTrue(window.CreateDecalActorCommand.CanExecute(null));
            Assert.IsTrue(window.CreateLensFlareSourceCommand.CanExecute(null));
            Assert.IsFalse(window.CreatePointOfInterestCommand.CanExecute(null));
            foreach (string lightClass in ActorCreator.StandaloneLightActorClasses)
            {
                Assert.IsTrue(window.CreateLightActorCommand.CanExecute(lightClass), $"{lightClass} should be enabled for LE2.");
            }
            Assert.IsFalse(window.CreateLightActorCommand.CanExecute("InvalidLight"));

            using IMEPackage le3 = MEPackageHandler.CreateMemoryEmptyPackage("CreateMenuLE3.pcc", MEGame.LE3);
            SetWindowPackage(window, le3);
            Assert.IsTrue(window.CreateStaticMeshActorCommand.CanExecute(null));
            Assert.IsTrue(window.CreateInterpActorCommand.CanExecute(null));
            Assert.IsTrue(window.CreateEmitterCommand.CanExecute(null));
            Assert.IsTrue(window.CreateDecalActorCommand.CanExecute(null));
            Assert.IsTrue(window.CreateLensFlareSourceCommand.CanExecute(null));
            Assert.IsTrue(window.CreatePointOfInterestCommand.CanExecute(null));
            foreach (string lightClass in ActorCreator.StandaloneLightActorClasses)
            {
                Assert.IsTrue(window.CreateLightActorCommand.CanExecute(lightClass), $"{lightClass} should be enabled for LE3.");
            }
        }
        finally
        {
            SetWindowPackage(window, null);
        }
    }

    [STATestMethod]
    public void CreateMenuCommandsAddActorsAndRegisterInPersistentLevel()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("CreateActorsInLevel.pcc", MEGame.LE3);
        ExportEntry world = package.CreateExport("TheWorld", "World", indexed: false);
        ExportEntry level = package.CreateExport("PersistentLevel", "Level", world, indexed: false);
        level.WriteBinary(Level.Create(package.Game));

        var window = new PackageEditorWindow();
        try
        {
            SetWindowPackage(window, package);

            window.CreateStaticMeshActorCommand.Execute(null);
            window.CreateInterpActorCommand.Execute(null);
            window.CreateEmitterCommand.Execute(null);
            window.CreateDecalActorCommand.Execute(null);
            window.CreateLensFlareSourceCommand.Execute(null);
            window.CreatePointOfInterestCommand.Execute(null);
            foreach (string lightClass in ActorCreator.StandaloneLightActorClasses)
            {
                window.CreateLightActorCommand.Execute(lightClass);
            }

            ExportEntry sma = package.Exports.Single(e => e.ClassName == "StaticMeshActor");
            ExportEntry interp = package.Exports.Single(e => e.ClassName == "InterpActor");
            ExportEntry emitter = package.Exports.Single(e => e.ClassName == "Emitter");
            ExportEntry decal = package.Exports.Single(e => e.ClassName == "DecalActor");
            ExportEntry lensFlare = package.Exports.Single(e => e.ClassName == "LensFlareSource");
            ExportEntry poi = package.Exports.Single(e => e.ClassName == "SFXPointOfInterest");

            Assert.AreEqual(level.UIndex, sma.idxLink);
            Assert.AreEqual(level.UIndex, interp.idxLink);
            Assert.AreEqual(level.UIndex, emitter.idxLink);
            Assert.AreEqual(level.UIndex, decal.idxLink);
            Assert.AreEqual(level.UIndex, lensFlare.idxLink);
            Assert.AreEqual(level.UIndex, poi.idxLink);

            Assert.AreEqual(1, package.Exports.Count(e => e.idxLink == sma.UIndex && e.ClassName == "StaticMeshComponent"));
            Assert.AreEqual(1, package.Exports.Count(e => e.idxLink == interp.UIndex && e.ClassName == "StaticMeshComponent"));
            Assert.AreEqual(1, package.Exports.Count(e => e.idxLink == emitter.UIndex && e.ClassName == "ParticleSystemComponent"));
            Assert.AreEqual(1, package.Exports.Count(e => e.idxLink == decal.UIndex && e.ClassName == "DecalComponent"));
            Assert.AreEqual(1, package.Exports.Count(e => e.idxLink == lensFlare.UIndex && e.ClassName == "LensFlareComponent"));
            Assert.AreEqual(1, package.Exports.Count(e => e.idxLink == poi.UIndex && e.ClassName == "SFXSimpleUseModule"));

            Level levelBin = ObjectBinary.From<Level>(level);
            CollectionAssert.Contains(levelBin.Actors, sma.UIndex);
            CollectionAssert.Contains(levelBin.Actors, interp.UIndex);
            CollectionAssert.Contains(levelBin.Actors, emitter.UIndex);
            CollectionAssert.Contains(levelBin.Actors, decal.UIndex);
            CollectionAssert.Contains(levelBin.Actors, lensFlare.UIndex);
            CollectionAssert.Contains(levelBin.Actors, poi.UIndex);

            foreach (string lightClass in ActorCreator.StandaloneLightActorClasses)
            {
                ExportEntry light = package.Exports.Single(e => e.ClassName == lightClass);
                Assert.AreEqual(level.UIndex, light.idxLink);
                Assert.AreEqual(1, package.Exports.Count(e => e.idxLink == light.UIndex && e.IsA("LightComponent")));
                CollectionAssert.Contains(levelBin.Actors, light.UIndex);
            }
        }
        finally
        {
            SetWindowPackage(window, null);
        }
    }

    private static void SetWindowPackage(PackageEditorWindow window, IMEPackage package)
    {
        var pccProp = typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        pccProp.SetValue(window, package);
    }
}
