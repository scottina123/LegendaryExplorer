using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Presets;
using LegendaryExplorer.Tools.VfxCreator.Preview;
using LegendaryExplorer.Tools.VfxCreator.Serialization;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.VfxCreator;

/// <summary>An effect that's opened in the VFX Creator does what it did before.</summary>
[TestClass]
public class VfxPackageReaderTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void EveryPreset_IsTheSameAfterSavingAndOpening()
    {
        var differences = new List<string>();
        foreach (string preset in VfxPresetCatalog.BuiltInPresets.Select(p => p.Name))
        {
            using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxReaderTest.pcc", MEGame.LE3);
            VfxPreviewDefinition saved = new ParticleSystemSourceAdapter().CreateDefinition(Save(package, preset));
            VfxPreviewDefinition opened = Open(package);
            Assert.AreEqual(saved.Emitters.Count, opened.Emitters.Count, preset);
            for (int i = 0; i < saved.Emitters.Count; i++)
            {
                VfxEmitterDefinition a = saved.Emitters[i], b = opened.Emitters[i];
                Compare("rate", a.SpawnRate, b.SpawnRate);
                Compare("lifetime", a.Lifetime, b.Lifetime);
                Compare("rotation", a.InitialRotation, b.InitialRotation);
                Compare("rotation rate", a.RotationRate, b.RotationRate);
                Compare("sub-image", a.SubImageIndex, b.SubImageIndex);
                CompareVectors("location", a.InitialLocation, b.InitialLocation);
                CompareVectors("velocity", a.InitialVelocity, b.InitialVelocity);
                CompareVectors("velocity over life", a.VelocityOverLife, b.VelocityOverLife);
                CompareVectors("size", a.InitialSize, b.InitialSize);
                CompareVectors("size over life", a.SizeOverLife, b.SizeOverLife);
                CompareColors("color", a.InitialColor, b.InitialColor);
                CompareColors("color over life", a.ColorScaleOverLife, b.ColorScaleOverLife);
                string Kinds(VfxEmitterDefinition e) => string.Join(",", e.SpawnInitializers.Select(s => s.GetType().Name));
                if (Kinds(a) != Kinds(b)) differences.Add($"{preset}.{a.Name}: {Kinds(a)} became {Kinds(b)}");
                if (a.Collision is null != b.Collision is null || (a.Collision is { } ca && b.Collision is { } cb
                    && (ca.Completion != cb.Completion || (ca.Damping.Evaluate(0, 0) - cb.Damping.Evaluate(0, 0)).Length() > 0.001f))) differences.Add($"{preset}.{a.Name} collision");
                if (a.RenderMode != b.RenderMode || a.AxisLock != b.AxisLock || a.SubUVInterpolation != b.SubUVInterpolation || a.Bursts.Count != b.Bursts.Count) differences.Add($"{preset}.{a.Name} rendering");

                void Compare(string what, IVfxDistribution<float> x, IVfxDistribution<float> y) => Check(what, (t, r) => new(x.Evaluate(t, r)), (t, r) => new(y.Evaluate(t, r)));
                void CompareVectors(string what, IVfxDistribution<Vector3> x, IVfxDistribution<Vector3> y) => Check(what, (t, r) => new(x.Evaluate(t, r), 0), (t, r) => new(y.Evaluate(t, r), 0));
                void CompareColors(string what, IVfxDistribution<Vector4> x, IVfxDistribution<Vector4> y) => Check(what, x.Evaluate, y.Evaluate);
                void Check(string what, Func<float, float, Vector4> x, Func<float, float, Vector4> y)
                {
                    foreach (float time in new[] { 0f, 0.13f, 0.5f, 0.77f, 1f })
                    {
                        foreach (float random in new[] { 0f, 0.5f, 1f })
                        {
                            Vector4 before = x(time, random), after = y(time, random);
                            if ((before - after).Length() <= 0.005f * Math.Max(1f, before.Length())) continue;
                            differences.Add($"{preset}.{a.Name} {what} at {time}: {before} became {after}");
                            return;
                        }
                    }
                }
            }
        }
        Assert.AreEqual(0, differences.Count, string.Join("\n", differences));
    }

    [TestMethod]
    public void MissingModules_DoNothing()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxReaderTest.pcc", MEGame.LE3);
        Save(package, "Flower petals");
        Lod(package).WriteProperty(new ArrayProperty<ObjectProperty>("Modules"));

        VfxEmitterDefinition emitter = Open(package).Emitters[0];
        foreach (float random in new[] { 0f, 1f })
        {
            Assert.AreEqual(Vector3.Zero, emitter.InitialVelocity.Evaluate(0, random));
            Assert.AreEqual(0f, emitter.RotationRate.Evaluate(0, random));
            Assert.AreEqual(0f, emitter.InitialRotation.Evaluate(0, random));
            Assert.AreEqual(1f, emitter.Lifetime.Evaluate(0, random));
            Assert.AreEqual(Vector3.One, emitter.SizeOverLife.Evaluate(random, random));
            Assert.AreEqual(Vector4.One, emitter.ColorScaleOverLife.Evaluate(random, random));
        }
    }

    [TestMethod]
    public void WhatTheSettingsCantDescribe_IsKept()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxReaderTest.pcc", MEGame.LE3);
        ExportEntry system = Save(package, "Flower petals");
        ExportEntry size = package.Exports.First(e => e.ClassName == "ParticleModuleSizeMultiplyLife");
        size.WriteProperty(new BoolProperty(false, "MultiplyX"));
        ExportEntry rotation = package.Exports.First(e => e.ClassName == "ParticleModuleRotationRate");
        rotation.WriteProperty(new BoolProperty(false, "bEnabled"));

        VfxEmitterDocument emitter = VfxPackageReader.ReadFromExport(system).Emitters[0];
        CollectionAssert.AreEquivalent(new[] { size.UIndex, rotation.UIndex }, emitter.PreservedModuleUIndexes);
        VfxEmitterDefinition opened = Open(package).Emitters[0];
        Assert.AreEqual(1f, opened.SizeOverLife.Evaluate(1f, 0f).X);
        Assert.AreNotEqual(1f, opened.SizeOverLife.Evaluate(1f, 0f).Y);
        Assert.AreEqual(0f, opened.RotationRate.Evaluate(0f, 1f), "It's turned off");
    }

    [TestMethod]
    public void BeamSettingsTheEditorDoesntHave_AreKept()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxReaderTest.pcc", MEGame.LE3);
        ExportEntry system = Save(package, "Energy beams");
        ExportEntry FirstModule(string className)
        {
            var emitter = (ExportEntry)system.GetProperty<ArrayProperty<ObjectProperty>>("Emitters")[0].ResolveToEntry(package);
            var lod = (ExportEntry)emitter.GetProperty<ArrayProperty<ObjectProperty>>("LODLevels")[0].ResolveToEntry(package);
            return lod.GetProperty<ArrayProperty<ObjectProperty>>("Modules").Append(lod.GetProperty<ObjectProperty>("TypeDataModule"))
                .Select(module => (ExportEntry)module.ResolveToEntry(package)).Single(module => module.ClassName == className);
        }
        VfxProjectDocument Reopen() => VfxPackageReader.ReadFromExport(system);
        void SaveAgain(VfxProjectDocument document) => VfxPackageGenerator.CommitToPackageAsync(package, document, compileShaders: false).GetAwaiter().GetResult();

        Assert.AreEqual(0f, FirstModule("ParticleModuleTypeDataBeam2").GetProperty<FloatProperty>("Speed").Value, "It has to reach its target at once");
        Assert.IsFalse(Reopen().Emitters[0].HasPreservedModules, "The editor describes all of its own beams");

        FirstModule("ParticleModuleTypeDataBeam2").WriteProperty(new IntProperty(3, "Sheets"));
        FirstModule("ParticleModuleBeamTarget").WriteProperty(new FloatProperty(7f, "LockRadius"));
        VfxProjectDocument opened = Reopen();
        SaveAgain(opened);
        Assert.AreEqual(3, FirstModule("ParticleModuleTypeDataBeam2").GetProperty<IntProperty>("Sheets").Value);
        Assert.AreEqual(7f, FirstModule("ParticleModuleBeamTarget").GetProperty<FloatProperty>("LockRadius").Value);

        opened = Reopen();
        opened.Emitters[0].BeamInterpolationPoints = 20;
        opened.Emitters[0].BeamTargetX = 90f;
        SaveAgain(opened);
        Assert.AreEqual(3, FirstModule("ParticleModuleTypeDataBeam2").GetProperty<IntProperty>("Sheets").Value);
        Assert.AreEqual(20, FirstModule("ParticleModuleTypeDataBeam2").GetProperty<IntProperty>("InterpolationPoints").Value);
        Assert.AreEqual(90f, Reopen().Emitters[0].BeamTargetX, "An edit replaces what was kept");
    }

    [TestMethod]
    [DataRow("Lightning", false)]
    [DataRow("Energy beams", true)]
    public void BeamWithOnlyBursts_IsGoneBetweenThem(string preset, bool alwaysOn)
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxReaderTest.pcc", MEGame.LE3);
        ExportEntry system = Save(package, preset);
        foreach (ExportEntry beam in package.Exports.Where(e => e.ClassName == "ParticleModuleTypeDataBeam2"))
        {
            Assert.AreEqual(alwaysOn, beam.GetProperty<BoolProperty>("bAlwaysOn").Value);
        }
        Assert.IsFalse(VfxPackageReader.ReadFromExport(system).Emitters[0].HasPreservedModules);
    }

    [TestMethod]
    public void MeshWithItsOwnMaterials_KeepsThemUntilAnotherIsChosen()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxReaderTest.pcc", MEGame.LE3);
        ExportEntry system = Save(package, "Tumbling rocks");
        ExportEntry TypeData() => package.GetUExport(package.Exports.Last(e => e.ClassName == "ParticleLODLevel" && e.GetProperty<ObjectProperty>("TypeDataModule") is not null)
            .GetProperty<ObjectProperty>("TypeDataModule").Value);
        TypeData().WriteProperty(new BoolProperty(false, "bOverrideMaterial"));
        VfxProjectDocument opened = VfxPackageReader.ReadFromExport(system);
        VfxPackageGenerator.CommitToPackageAsync(package, opened, compileShaders: false).GetAwaiter().GetResult();
        Assert.IsFalse(TypeData().GetProperty<BoolProperty>("bOverrideMaterial").Value);

        opened = VfxPackageReader.ReadFromExport(system);
        opened.Emitters.Last(e => e.RenderMode == VfxCreatorRenderMode.Mesh).Material.SourceKind = VfxMaterialSourceKind.GeneratedPreset;
        VfxPackageGenerator.CommitToPackageAsync(package, opened, compileShaders: false).GetAwaiter().GetResult();
        Assert.IsTrue(TypeData().GetProperty<BoolProperty>("bOverrideMaterial").Value);
    }

    [TestMethod]
    public void OddSettingsOfTheGamesEffects_DontStopSaving()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxReaderTest.pcc", MEGame.LE3);
        ExportEntry system = Save(package, "Flower petals");
        VfxProjectDocument opened = VfxPackageReader.ReadFromExport(system);
        opened.UseFixedBounds = true;
        (opened.BoundsMinZ, opened.BoundsMaxZ) = (100f, -100f);
        opened.Emitters[0].Lifetime = new(0f);
        Assert.IsFalse(VfxAssetValidator.Validate(opened).IsValid, "Nothing gives the particles a lifetime");
        opened.Emitters[0].PreservedModuleSummaries.Add("ParticleModuleLifetime");
        Assert.IsTrue(VfxAssetValidator.Validate(opened).IsValid);
    }

    private static ExportEntry Lod(IMEPackage package) => package.Exports.First(e => e.ClassName == "ParticleLODLevel");

    private static ExportEntry Save(IMEPackage package, string preset)
    {
        VfxProjectDocument document = VfxPresetCatalog.FindByName(preset).CreateDocument(package.Game);
        foreach (var texture in document.Textures) texture.Resolution = 32;
        return VfxPackageGenerator.CommitToPackageAsync(package, document, compileShaders: false).GetAwaiter().GetResult().ParticleSystemExport;
    }

    private static VfxPreviewDefinition Open(IMEPackage package)
    {
        // (not shown, so it has no device)
        var context = new VfxCreatorRenderContext();
        VfxProjectDocument document = VfxPackageReader.ReadFromExport(package.Exports.First(e => e.ClassName == "ParticleSystem"));
        context.LoadDocument(document, document.Emitters[0], package);
        return context.Simulation.Definition;
    }
}
