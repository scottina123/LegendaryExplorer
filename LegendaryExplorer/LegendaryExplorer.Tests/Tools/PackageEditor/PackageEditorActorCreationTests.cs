using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.BinaryConverters;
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
            Assert.IsFalse(window.CreatePointOfInterestCommand.CanExecute(null));

            using IMEPackage le2 = MEPackageHandler.CreateMemoryEmptyPackage("CreateMenuLE2.pcc", MEGame.LE2);
            SetWindowPackage(window, le2);
            Assert.IsTrue(window.CreateStaticMeshActorCommand.CanExecute(null));
            Assert.IsTrue(window.CreateInterpActorCommand.CanExecute(null));
            Assert.IsTrue(window.CreateEmitterCommand.CanExecute(null));
            Assert.IsFalse(window.CreatePointOfInterestCommand.CanExecute(null));

            using IMEPackage le3 = MEPackageHandler.CreateMemoryEmptyPackage("CreateMenuLE3.pcc", MEGame.LE3);
            SetWindowPackage(window, le3);
            Assert.IsTrue(window.CreateStaticMeshActorCommand.CanExecute(null));
            Assert.IsTrue(window.CreateInterpActorCommand.CanExecute(null));
            Assert.IsTrue(window.CreateEmitterCommand.CanExecute(null));
            Assert.IsTrue(window.CreatePointOfInterestCommand.CanExecute(null));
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
            window.CreatePointOfInterestCommand.Execute(null);

            ExportEntry sma = package.Exports.Single(e => e.ClassName == "StaticMeshActor");
            ExportEntry interp = package.Exports.Single(e => e.ClassName == "InterpActor");
            ExportEntry emitter = package.Exports.Single(e => e.ClassName == "Emitter");
            ExportEntry poi = package.Exports.Single(e => e.ClassName == "SFXPointOfInterest");

            Assert.AreEqual(level.UIndex, sma.idxLink);
            Assert.AreEqual(level.UIndex, interp.idxLink);
            Assert.AreEqual(level.UIndex, emitter.idxLink);
            Assert.AreEqual(level.UIndex, poi.idxLink);

            Assert.AreEqual(1, package.Exports.Count(e => e.idxLink == sma.UIndex && e.ClassName == "StaticMeshComponent"));
            Assert.AreEqual(1, package.Exports.Count(e => e.idxLink == interp.UIndex && e.ClassName == "StaticMeshComponent"));
            Assert.AreEqual(1, package.Exports.Count(e => e.idxLink == emitter.UIndex && e.ClassName == "ParticleSystemComponent"));
            Assert.AreEqual(1, package.Exports.Count(e => e.idxLink == poi.UIndex && e.ClassName == "SFXSimpleUseModule"));

            Level levelBin = ObjectBinary.From<Level>(level);
            CollectionAssert.Contains(levelBin.Actors, sma.UIndex);
            CollectionAssert.Contains(levelBin.Actors, interp.UIndex);
            CollectionAssert.Contains(levelBin.Actors, emitter.UIndex);
            CollectionAssert.Contains(levelBin.Actors, poi.UIndex);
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
