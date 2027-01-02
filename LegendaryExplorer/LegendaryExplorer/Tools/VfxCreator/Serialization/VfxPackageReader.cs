using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.Tools.VfxCreator.Serialization;

/// <summary>
/// Reads an existing UE3 <c>ParticleSystem</c> export into an editable <see cref="VfxProjectDocument"/>.
/// Any unrecognized or specialized modules are recorded in <see cref="VfxEmitterDocument.PreservedModuleUIndexes"/>
/// so saving back to the package never silently discards unsupported modules.
/// </summary>
public static class VfxPackageReader
{
    private static readonly HashSet<string> SupportedEditableModuleClasses = new(StringComparer.Ordinal)
    {
        "ParticleModuleRequired",
        "ParticleModuleSpawn",
        "ParticleModuleLifetime",
        "ParticleModuleLocation",
        "ParticleModuleLocationPrimitiveSphere",
        "ParticleModuleLocationPrimitiveCylinder",
        "ParticleModuleVelocity",
        "ParticleModuleVelocityOverLifetime",
        "ParticleModuleAcceleration",
        "ParticleModuleAccelerationOverLifetime",
        "ParticleModuleOrbit",
        "ParticleModuleSize",
        "ParticleModuleSizeMultiplyLife",
        "ParticleModuleColor",
        "ParticleModuleColorOverLife",
        "ParticleModuleColorScaleOverLife",
        "ParticleModuleRotation",
        "ParticleModuleRotationRate",
        "ParticleModuleMeshRotation",
        "ParticleModuleMeshRotationRate",
        "ParticleModuleRotationOverLifetime",
        "ParticleModuleOrientationAxisLock",
        "ParticleModuleSubUV",
        "ParticleModuleSubUVMovie",
        "ParticleModuleCollision",
        "ParticleModuleTypeDataMesh",
        "ParticleModuleTypeDataBeam2",
        "ParticleModuleBeamTarget",
        "ParticleModuleBeamNoise",
        "ParticleModuleTypeDataRibbon",
        "ParticleModuleTypeDataTrail2"
    };

    public static VfxProjectDocument ReadFromExport(ExportEntry psysExport)
    {
        ArgumentNullException.ThrowIfNull(psysExport);
        if (psysExport.ClassName != "ParticleSystem")
        {
            throw new ArgumentException($"Expected a ParticleSystem export, got {psysExport.ClassName}.", nameof(psysExport));
        }

        IMEPackage pcc = psysExport.FileRef;
        PropertyCollection props = psysExport.GetProperties();

        var doc = new VfxProjectDocument
        {
            Name = psysExport.ObjectName.Instanced,
            DestinationGroup = psysExport.Parent?.InstancedFullPath ?? string.Empty,
            TargetGame = pcc.Game,
            EditingParticleSystemUIndex = psysExport.UIndex,
            WarmupTime = props.GetProp<FloatProperty>("WarmupTime")?.Value ?? 0f,
            SystemDelay = props.GetProp<FloatProperty>("Delay")?.Value ?? 0f,
            SystemDelayLow = props.GetProp<FloatProperty>("DelayLow")?.Value ?? 0f,
            UseSystemDelayRange = props.GetProp<BoolProperty>("bUseDelayRange")?.Value ?? false,
            OrientZAxisTowardCamera = props.GetProp<BoolProperty>("bOrientZAxisTowardCamera")?.Value ?? false,
            UseFixedBounds = props.GetProp<BoolProperty>("bUseFixedRelativeBoundingBox")?.Value ?? false,
            UpdateTimeFps = props.GetProp<FloatProperty>("UpdateTime_FPS")?.Value is > 0f and float fps ? fps : 60f
        };

        if (props.GetProp<StructProperty>("FixedRelativeBoundingBox") is { } box)
        {
            Vector3 min = ReadVector(box.GetProp<StructProperty>("Min"), new(-200f, -200f, -50f));
            Vector3 max = ReadVector(box.GetProp<StructProperty>("Max"), new(200f, 200f, 300f));
            doc.BoundsMinX = min.X; doc.BoundsMinY = min.Y; doc.BoundsMinZ = min.Z;
            doc.BoundsMaxX = max.X; doc.BoundsMaxY = max.Y; doc.BoundsMaxZ = max.Z;
        }

        if (props.GetProp<ArrayProperty<FloatProperty>>("LODDistances") is { Count: > 1 } lodDists)
        {
            doc.LodDistance = lodDists[1].Value;
        }

        if (props.GetProp<ArrayProperty<ObjectProperty>>("Emitters") is { } emitters)
        {
            using var cache = new PackageCache();
            int idx = 0;
            foreach (ObjectProperty emitterRef in emitters)
            {
                if (emitterRef.ResolveToEntry(pcc) is ExportEntry emitterExport)
                {
                    VfxEmitterDocument emitter = ReadEmitter(pcc, emitterExport, idx++);
                    if (emitter.Material.SourceKind == VfxMaterialSourceKind.ExistingPackageMaterial)
                    {
                        VfxMaterialReader.Apply(pcc, doc, emitter, cache);
                    }
                    doc.Emitters.Add(emitter);
                }
            }
        }

        if (doc.Emitters.Count == 0)
        {
            doc.Emitters.Add(new VfxEmitterDocument { Name = "Emitter_1" });
        }

        return doc;
    }

    private static VfxEmitterDocument ReadEmitter(IMEPackage pcc, ExportEntry emitterExport, int index)
    {
        PropertyCollection eProps = emitterExport.GetProperties();
        var emitter = new VfxEmitterDocument
        {
            Name = eProps.GetProp<NameProperty>("EmitterName")?.Value.Instanced ?? $"Emitter_{index + 1}",
            OriginalEmitterUIndex = emitterExport.UIndex,
            MaxParticles = eProps.GetProp<IntProperty>("InitialAllocationCount")?.Value is > 0 and int alloc ? alloc : 500
        };

        ExportEntry lodExport = eProps.GetProp<ArrayProperty<ObjectProperty>>("LODLevels")
            ?.Select(r => r.ResolveToEntry(pcc) as ExportEntry)
            .FirstOrDefault(e => e is not null);

        if (lodExport is null)
        {
            return emitter;
        }

        emitter.OriginalLodUIndex = lodExport.UIndex;
        SetNeutral(emitter);
        PropertyCollection lodProps = lodExport.GetProperties();
        emitter.LodLevel = lodProps.GetProp<IntProperty>("Level")?.Value ?? 0;
        emitter.IsEnabled = lodProps.GetProp<BoolProperty>("bEnabled")?.Value ?? true;
        if (lodProps.GetProp<IntProperty>("PeakActiveParticles")?.Value is > 0 and int peak)
        {
            emitter.MaxParticles = Math.Max(emitter.MaxParticles, peak);
        }

        // Read RequiredModule
        if (lodProps.GetProp<ObjectProperty>("RequiredModule")?.ResolveToEntry(pcc) is ExportEntry reqExport)
        {
            ReadRequiredModule(pcc, reqExport, emitter);
        }

        // Read SpawnModule
        if (lodProps.GetProp<ObjectProperty>("SpawnModule")?.ResolveToEntry(pcc) is ExportEntry spawnExport)
        {
            ReadSpawnModule(pcc, spawnExport, emitter);
        }

        // Read TypeDataModule
        if (lodProps.GetProp<ObjectProperty>("TypeDataModule")?.ResolveToEntry(pcc) is ExportEntry typeDataExport)
        {
            ReadTypeDataModule(pcc, typeDataExport, emitter);
        }

        // Read Modules list
        if (lodProps.GetProp<ArrayProperty<ObjectProperty>>("Modules") is { } moduleRefs)
        {
            var kinds = new HashSet<string>();
            var read = new HashSet<string>();
            var kept = new HashSet<string>();
            foreach (ObjectProperty modRef in moduleRefs)
            {
                if (modRef.ResolveToEntry(pcc) is not ExportEntry modExport) continue;
                // The editor has one of each kind, and where particles start is one setting
                string kind = modExport.ClassName switch
                {
                    "ParticleModuleLocationPrimitiveSphere" or "ParticleModuleLocationPrimitiveCylinder" => "ParticleModuleLocation",
                    "ParticleModuleColorScaleOverLife" => "ParticleModuleColorOverLife",
                    "ParticleModuleSubUVMovie" => "ParticleModuleSubUV",
                    string className => className
                };
                if (SupportedEditableModuleClasses.Contains(modExport.ClassName) && kinds.Add(kind) && ReadModule(pcc, modExport, emitter))
                {
                    read.Add(modExport.ClassName);
                }
                else
                {
                    if (modExport.GetProperty<BoolProperty>("bEnabled")?.Value != false) kept.Add(modExport.ClassName);
                    emitter.PreservedModuleUIndexes.Add(modExport.UIndex);
                    emitter.PreservedModuleSummaries.Add(modExport.ClassName);
                }
            }
            // The game adds a kept module's lifetime and size to these
            bool keepsBoth = kept.Any(name => name.StartsWith("ParticleModuleUberLTI", StringComparison.Ordinal));
            if (!read.Contains("ParticleModuleLifetime") && (keepsBoth || kept.Contains("ParticleModuleLifetime"))) emitter.Lifetime = new(0f);
            if (!read.Contains("ParticleModuleSize") && (keepsBoth || kept.Contains("ParticleModuleSize"))) emitter.InitialSize = new(Vector3.Zero);
            if (read.Contains("ParticleModuleColorOverLife"))
            {
                // That sets the color, instead of scaling the one that the particle started with
                emitter.InitialColor = new(1f, 1f, 1f, 1f);
                emitter.Opacity = 1f;
                emitter.ColorOverLifeReplacesColor = kept.Contains("ParticleModuleColorScaleOverLife");
            }
            emitter.SubImagesOverLife = read.Contains("ParticleModuleSubUV");
            emitter.WritesBeamTarget = read.Contains("ParticleModuleBeamTarget");
        }

        return emitter;
    }

    /// <summary>What an emitter without any modules does, instead of a new emitter's settings</summary>
    private static void SetNeutral(VfxEmitterDocument emitter)
    {
        emitter.Lifetime = new(1f);
        emitter.InitialVelocity = new(Vector3.Zero);
        emitter.InitialSize = new(Vector3.One);
        emitter.SizeOverLife = new(Vector3.One);
        emitter.OpacityOverLife = new(1f);
        emitter.InitialRotation = new(0f);
        emitter.RotationSpeed = new(0f);
        emitter.BeamNoiseStrength = 0f;
    }

    private static void ReadRequiredModule(IMEPackage pcc, ExportEntry reqExport, VfxEmitterDocument emitter)
    {
        PropertyCollection p = reqExport.GetProperties();
        emitter.Duration = Math.Max(0.05f, p.GetProp<FloatProperty>("EmitterDuration")?.Value ?? 1f);
        emitter.DurationLow = Math.Max(0.05f, p.GetProp<FloatProperty>("EmitterDurationLow")?.Value ?? emitter.Duration);
        emitter.UseDurationRange = p.GetProp<BoolProperty>("bEmitterDurationUseRange")?.Value ?? false;
        emitter.Loops = Math.Max(0, p.GetProp<IntProperty>("EmitterLoops")?.Value ?? 0);
        emitter.Delay = Math.Max(0f, p.GetProp<FloatProperty>("EmitterDelay")?.Value ?? 0f);
        emitter.DelayLow = Math.Max(0f, p.GetProp<FloatProperty>("EmitterDelayLow")?.Value ?? 0f);
        emitter.UseDelayRange = p.GetProp<BoolProperty>("bEmitterDelayUseRange")?.Value ?? false;
        emitter.DelayFirstLoopOnly = p.GetProp<BoolProperty>("bDelayFirstLoopOnly")?.Value ?? false;
        emitter.UseLocalSpace = p.GetProp<BoolProperty>("bUseLocalSpace")?.Value ?? false;
        emitter.KillOnDeactivate = p.GetProp<BoolProperty>("bKillOnDeactivate")?.Value ?? false;
        emitter.KillOnCompleted = p.GetProp<BoolProperty>("bKillOnCompleted")?.Value ?? false;
        emitter.MaxDrawCount = p.GetProp<IntProperty>("MaxDrawCount")?.Value is > 0 and int mdc ? mdc : 500;
        emitter.UseMaxDrawCount = p.GetProp<BoolProperty>("bUseMaxDrawCount")?.Value ?? true;
        emitter.SubImagesHorizontal = Math.Max(1, p.GetProp<IntProperty>("SubImages_Horizontal")?.Value ?? 1);
        emitter.SubImagesVertical = Math.Max(1, p.GetProp<IntProperty>("SubImages_Vertical")?.Value ?? 1);

        string align = p.GetProp<EnumProperty>("ScreenAlignment")?.Value.Name ?? "PSA_Square";
        emitter.ScreenAlignment = align switch
        {
            "PSA_FacingCameraPosition" => VfxScreenAlignment.CameraFacing,
            "PSA_Rectangle" => VfxScreenAlignment.Rectangle,
            "PSA_Velocity" => VfxScreenAlignment.Velocity,
            "PSA_TypeSpecific" => VfxScreenAlignment.TypeSpecific,
            _ => VfxScreenAlignment.Square
        };
        if (align == "PSA_Velocity")
        {
            emitter.RenderMode = VfxCreatorRenderMode.DirectionAlignedSprite;
        }
        else if (emitter.SubImagesHorizontal > 1 || emitter.SubImagesVertical > 1)
        {
            emitter.RenderMode = VfxCreatorRenderMode.SubUV;
        }

        emitter.SortMode = p.GetProp<EnumProperty>("SortMode")?.Value.Name switch
        {
            "PSORTMODE_ViewProjDepth" => VfxSortMode.ViewProjectionDepth,
            "PSORTMODE_DistanceToView" => VfxSortMode.DistanceToView,
            "PSORTMODE_Age_OldestFirst" => VfxSortMode.AgeOldestFirst,
            "PSORTMODE_Age_NewestFirst" => VfxSortMode.AgeNewestFirst,
            _ => VfxSortMode.None
        };

        string interp = p.GetProp<EnumProperty>("InterpolationMethod")?.Value.Name ?? "PSUVIM_None";
        emitter.SubUVInterpolation = interp switch
        {
            "PSUVIM_Linear" => VfxSubUVInterpolation.Linear,
            "PSUVIM_Linear_Blend" => VfxSubUVInterpolation.LinearBlend,
            "PSUVIM_Random" => VfxSubUVInterpolation.Random,
            "PSUVIM_Random_Blend" => VfxSubUVInterpolation.RandomBlend,
            // (the editor's None blends the images)
            _ => emitter.SubImagesHorizontal * emitter.SubImagesVertical > 1 ? VfxSubUVInterpolation.Linear : VfxSubUVInterpolation.None
        };

        if (p.GetProp<ObjectProperty>("Material")?.ResolveToEntry(pcc) is { } matEntry)
        {
            emitter.Material.SourceKind = VfxMaterialSourceKind.ExistingPackageMaterial;
            emitter.Material.ExistingMaterialPath = matEntry.InstancedFullPath;
            emitter.Material.MaterialName = matEntry.ObjectName.Instanced;
        }
    }

    private static void ReadSpawnModule(IMEPackage pcc, ExportEntry spawnExport, VfxEmitterDocument emitter)
    {
        PropertyCollection p = spawnExport.GetProperties();
        if (p.GetProp<StructProperty>("Rate") is { } rateStruct)
        {
            emitter.SpawnRate = ReadFloatDistribution(pcc, rateStruct, 20f);
        }
        if (p.GetProp<StructProperty>("RateScale") is { } scaleStruct)
        {
            emitter.SpawnRateScale = ReadFloatDistribution(pcc, scaleStruct, 1f).Constant;
        }
        if (p.GetProp<BoolProperty>("bProcessSpawnRate")?.Value == false) emitter.SpawnRate = new(0f);
        emitter.BurstMethod = p.GetProp<EnumProperty>("ParticleBurstMethod")?.Value.Name == "EPBM_Interpolated" ? VfxBurstMethod.Interpolated : VfxBurstMethod.Instant;
        if (p.GetProp<BoolProperty>("bProcessBurstList")?.Value != false && p.GetProp<ArrayProperty<StructProperty>>("BurstList") is { } bursts)
        {
            emitter.Bursts.Clear();
            foreach (StructProperty b in bursts)
            {
                int count = b.GetProp<IntProperty>("Count")?.Value ?? 0;
                int countLow = b.GetProp<IntProperty>("CountLow")?.Value ?? -1;
                float time = b.GetProp<FloatProperty>("Time")?.Value ?? 0f;
                emitter.Bursts.Add(new VfxBurstEvent(time, count, countLow));
            }
        }
    }

    private static void ReadTypeDataModule(IMEPackage pcc, ExportEntry td, VfxEmitterDocument emitter)
    {
        PropertyCollection p = td.GetProperties();
        // (the generator finds it among the kept modules, and changes only what was edited)
        if (!DescribesTypeData(td.ClassName, p, emitter)) emitter.PreservedModuleUIndexes.Add(td.UIndex);
        switch (td.ClassName)
        {
            case "ParticleModuleTypeDataMesh":
                if (p.GetProp<BoolProperty>("bOverrideMaterial")?.Value != true) emitter.UnusedMaterialPath = emitter.Material.ExistingMaterialPath ?? "";
                emitter.RenderMode = VfxCreatorRenderMode.Mesh;
                emitter.MeshAssetPath = p.GetProp<ObjectProperty>("Mesh")?.ResolveToEntry(pcc)?.InstancedFullPath;
                break;
            case "ParticleModuleTypeDataBeam2":
                emitter.RenderMode = VfxCreatorRenderMode.Beam;
                emitter.BeamTargetOffset = new(0f, 0f, Math.Max(1f, p.GetProp<StructProperty>("Distance") is { } distance ? ReadFloatDistribution(pcc, distance, 100f).Constant : 100f));
                emitter.BeamInterpolationPoints = ReadInterpolationPoints(p);
                break;
            case "ParticleModuleTypeDataRibbon":
                emitter.RenderMode = VfxCreatorRenderMode.Ribbon;
                emitter.RibbonTilingDistance = ReadTilingDistance(p);
                break;
            case "ParticleModuleTypeDataTrail2":
                emitter.RenderMode = VfxCreatorRenderMode.Trail;
                emitter.TrailMaxCount = ReadTrailCount(p);
                break;
            default:
                emitter.PreservedModuleSummaries.Add(td.ClassName);
                break;
        }
    }

    internal static int ReadInterpolationPoints(PropertyCollection beam) => Math.Clamp(beam.GetProp<IntProperty>("InterpolationPoints")?.Value ?? 12, 2, 64);
    internal static float ReadTilingDistance(PropertyCollection ribbon) => Math.Max(1f, ribbon.GetProp<FloatProperty>("TilingDistance")?.Value ?? 50f);
    internal static int ReadTrailCount(PropertyCollection trail) => Math.Clamp(trail.GetProp<IntProperty>("MaxParticleInTrailCount")?.Value ?? 64, 4, 512);

    /// <summary>Whether writing the module anew from the editor's settings gives the same module</summary>
    private static bool DescribesTypeData(string className, PropertyCollection p, VfxEmitterDocument emitter) => className switch
    {
        "ParticleModuleTypeDataMesh" => HasOnly(p, "Mesh", "bOverrideMaterial") && p.GetProp<BoolProperty>("bOverrideMaterial")?.Value == true,
        // (one without a speed is from before the VFX Creator wrote it, and barely leaves its start in game)
        "ParticleModuleTypeDataBeam2" => HasOnly(p, "InterpolationPoints", "MaxBeamCount", "bAlwaysOn", "Speed")
            && p.GetProp<IntProperty>("InterpolationPoints") is not null && p.GetProp<IntProperty>("MaxBeamCount")?.Value == 1
            && p.GetProp<BoolProperty>("bAlwaysOn")?.Value == VfxPackageGenerator.IsBeamAlwaysOn(emitter) && (p.GetProp<FloatProperty>("Speed")?.Value ?? 0f) == 0f,
        "ParticleModuleTypeDataRibbon" => HasOnly(p, "TilingDistance", "SheetsPerTrail") && p.GetProp<FloatProperty>("TilingDistance") is not null
            && p.GetProp<IntProperty>("SheetsPerTrail")?.Value == 1,
        "ParticleModuleTypeDataTrail2" => HasOnly(p, "MaxParticleInTrailCount", "RenderGeometry") && p.GetProp<IntProperty>("MaxParticleInTrailCount") is not null
            && p.GetProp<BoolProperty>("RenderGeometry")?.Value == true,
        _ => false
    };

    private static bool HasOnly(PropertyCollection p, params string[] names)
        => p.All(property => property.Name.Name is "bEnabled" or "LODValidity" or "None" || names.Contains(property.Name.Name));

    /// <returns>Whether the editor's settings say all that the module does. If not, nothing was read, and the module is kept as it is</returns>
    private static bool ReadModule(IMEPackage pcc, ExportEntry mod, VfxEmitterDocument emitter)
    {
        PropertyCollection p = mod.GetProperties();
        if (Flag("bEnabled", true) is false || p.OfType<StructProperty>().Any(raw => CantBeACurve(pcc, raw))) return false;
        bool Flag(string name, bool otherwise) => p.GetProp<BoolProperty>(name)?.Value ?? otherwise;
        StructProperty Raw(string name) => p.GetProp<StructProperty>(name + "Rw") ?? p.GetProp<StructProperty>(name);
        VfxFloatProperty Float(string name, float fallback) => p.GetProp<StructProperty>(name) is { } raw ? ReadFloatDistribution(pcc, raw, fallback) : new(fallback);
        VfxVectorProperty Vector(string name, Vector3 fallback) => Raw(name) is { } raw ? ReadVectorDistribution(pcc, raw, fallback) : new(fallback);
        switch (mod.ClassName)
        {
            case "ParticleModuleLifetime":
                if (p.GetProp<StructProperty>("Lifetime") is { } life)
                    emitter.Lifetime = ReadFloatDistribution(pcc, life, 1f);
                break;
            case "ParticleModuleLocation":
            {
                VfxVectorProperty location = Vector("StartLocation", Vector3.Zero);
                if (location.Mode == VfxDistributionMode.Curve) return false;
                if (location.Mode == VfxDistributionMode.UniformRange)
                {
                    emitter.SpawnShape = VfxSpawnShapeType.Box;
                    emitter.ShapeOffset = (location.Min + location.Max) * 0.5f;
                    emitter.ShapeDimensions = Vector3.Abs(location.Max - location.Min);
                }
                else
                {
                    emitter.SpawnShape = VfxSpawnShapeType.Point;
                    emitter.ShapeOffset = location.Constant;
                }
                break;
            }
            case "ParticleModuleLocationPrimitiveSphere":
            case "ParticleModuleLocationPrimitiveCylinder":
            {
                VfxVectorProperty location = Vector("StartLocation", Vector3.Zero);
                VfxFloatProperty radius = Float("StartRadius", 50f), height = Float("StartHeight", 50f), velocityScale = Float("VelocityScale", 1f);
                if (location.Mode != VfxDistributionMode.Constant || new[] { radius, height, velocityScale }.Any(v => v.Mode != VfxDistributionMode.Constant)
                    || new[] { "Positive_X", "Positive_Y", "Positive_Z", "Negative_X", "Negative_Y", "Negative_Z" }.Any(side => !Flag(side, true)))
                {
                    return false;
                }
                bool surface = Flag("SurfaceOnly", false), velocity = Flag("Velocity", false);
                if (mod.ClassName == "ParticleModuleLocationPrimitiveSphere")
                {
                    emitter.SpawnShape = VfxSpawnShapeType.Sphere;
                }
                else
                {
                    bool ring = surface && MathF.Abs(height.Constant - 0.5f) < 0.001f;
                    if (velocity && Flag("RadialVelocity", true) != ring) return false;
                    emitter.SpawnShape = ring ? VfxSpawnShapeType.Ring : VfxSpawnShapeType.Cylinder;
                    emitter.ShapeHeight = height.Constant;
                    emitter.CylinderAxis = p.GetProp<EnumProperty>("HeightAxis")?.Value.Name switch
                    {
                        "PMLPC_HEIGHTAXIS_X" => VfxCylinderHeightAxis.X,
                        "PMLPC_HEIGHTAXIS_Y" => VfxCylinderHeightAxis.Y,
                        _ => VfxCylinderHeightAxis.Z
                    };
                }
                emitter.ShapeOffset = location.Constant;
                emitter.ShapeRadius = radius.Constant;
                emitter.ShapeVelocityScale = velocityScale.Constant;
                emitter.SurfaceOnly = surface;
                emitter.ShapeVelocity = velocity;
                break;
            }
            case "ParticleModuleVelocity":
            {
                VfxFloatProperty radial = Float("StartVelocityRadial", 0f);
                if (radial.Mode == VfxDistributionMode.Curve || Flag("bInWorldSpace", false) || Flag("bApplyOwnerScale", false)) return false;
                emitter.InitialVelocity = Vector("StartVelocity", Vector3.Zero);
                emitter.RadialSpeed = radial.Constant;
                if (radial.Mode == VfxDistributionMode.UniformRange)
                {
                    emitter.RadialSpeed = (radial.Min + radial.Max) * 0.5f;
                    emitter.RadialSpeedVariation = MathF.Abs(radial.Max - radial.Min) * 0.5f;
                }
                break;
            }
            case "ParticleModuleVelocityOverLifetime":
                if (Flag("Absolute", false)) return false;
                if ((p.GetProp<StructProperty>("VelOverLifeRw") ?? p.GetProp<StructProperty>("VelOverLife")) is { } vol)
                    emitter.VelocityOverLife = ReadVectorDistribution(pcc, vol, Vector3.One);
                break;
            case "ParticleModuleAcceleration":
                if ((p.GetProp<StructProperty>("AccelerationRw") ?? p.GetProp<StructProperty>("Acceleration")) is { } acc)
                    emitter.Acceleration = ReadVectorDistribution(pcc, acc, Vector3.Zero);
                break;
            case "ParticleModuleAccelerationOverLifetime":
                if ((p.GetProp<StructProperty>("AccelOverLifeRw") ?? p.GetProp<StructProperty>("AccelOverLife")) is { } aol)
                    emitter.AccelerationOverLife = ReadVectorDistribution(pcc, aol, Vector3.Zero);
                break;
            case "ParticleModuleOrbit":
                return TryReadOrbit(pcc, p, emitter);
            case "ParticleModuleSize":
                if ((p.GetProp<StructProperty>("StartSizeRw") ?? p.GetProp<StructProperty>("StartSize")) is { } sz)
                    emitter.InitialSize = ReadVectorDistribution(pcc, sz, Vector3.One);
                break;
            case "ParticleModuleSizeMultiplyLife":
                if (!Flag("MultiplyX", true) || !Flag("MultiplyY", true) || !Flag("MultiplyZ", true)) return false;
                if ((p.GetProp<StructProperty>("LifeMultiplierRw") ?? p.GetProp<StructProperty>("LifeMultiplier")) is { } szl)
                    emitter.SizeOverLife = ReadVectorDistribution(pcc, szl, Vector3.One);
                break;
            case "ParticleModuleColor":
                VfxFloatProperty startAlpha = Float("StartAlpha", 1f);
                if (startAlpha.Mode == VfxDistributionMode.Curve || Math.Max(startAlpha.Constant, startAlpha.Max) > 1f) return false;
                if ((p.GetProp<StructProperty>("StartColorRw") ?? p.GetProp<StructProperty>("StartColor")) is { } sc)
                    SetRgb(emitter.InitialColor, ReadVectorDistribution(pcc, sc, Vector3.One));
                ReadStartAlpha(emitter, startAlpha);
                break;
            case "ParticleModuleColorOverLife":
            case "ParticleModuleColorScaleOverLife":
                if (Flag("bEmitterTime", false)) return false;
                if (new[] { "ColorOverLife", "ColorScaleOverLife" }.Any(name => Vector(name, Vector3.One).Mode == VfxDistributionMode.UniformRange)
                    || new[] { "AlphaOverLife", "AlphaScaleOverLife" }.Any(name => Float(name, 1f).Mode == VfxDistributionMode.UniformRange)) return false;
                if ((p.GetProp<StructProperty>("ColorScaleOverLifeRw") ?? p.GetProp<StructProperty>("ColorScaleOverLife")
                     ?? p.GetProp<StructProperty>("ColorOverLifeRw") ?? p.GetProp<StructProperty>("ColorOverLife")) is { } col)
                {
                    SetRgb(emitter.ColorOverLife, ReadVectorDistribution(pcc, col, Vector3.One));
                }
                if ((p.GetProp<StructProperty>("AlphaScaleOverLife") ?? p.GetProp<StructProperty>("AlphaOverLife")) is { } aol2)
                    emitter.OpacityOverLife = ReadFloatDistribution(pcc, aol2, 1f);
                if (mod.ClassName == "ParticleModuleColorOverLife" && Flag("bClampAlpha", true)) ClampToOne(emitter.OpacityOverLife);
                break;
            case "ParticleModuleRotation":
                if (p.GetProp<StructProperty>("StartRotation") is { } sr)
                    emitter.InitialRotation = ReadFloatDistribution(pcc, sr, 0f);
                break;
            case "ParticleModuleRotationRate":
                if (p.GetProp<StructProperty>("StartRotationRate") is { } srr)
                    emitter.RotationSpeed = ReadFloatDistribution(pcc, srr, 0f);
                break;
            case "ParticleModuleMeshRotation":
                if ((p.GetProp<StructProperty>("StartRotationRw") ?? p.GetProp<StructProperty>("StartRotation")) is { } mr)
                    emitter.MeshRotation = ReadVectorDistribution(pcc, mr, Vector3.Zero);
                break;
            case "ParticleModuleMeshRotationRate":
                if ((p.GetProp<StructProperty>("StartRotationRateRw") ?? p.GetProp<StructProperty>("StartRotationRate")) is { } mrr)
                    emitter.MeshRotationRate = ReadVectorDistribution(pcc, mrr, Vector3.Zero);
                break;
            case "ParticleModuleRotationOverLifetime":
                if (Flag("Scale", true) && p.GetProp<StructProperty>("RotationOverLife") is not null) return false;
                if (p.GetProp<StructProperty>("RotationOverLife") is { } rol)
                    emitter.RotationOverLife = ReadFloatDistribution(pcc, rol, 0f);
                break;
            case "ParticleModuleSubUVMovie":
                if (Float("FrameRate", 30f) is not { Mode: VfxDistributionMode.Constant, Constant: > 0f } frameRate || Flag("bUseEmitterTime", false)
                    || (p.GetProp<IntProperty>("StartingFrame")?.Value ?? 1) != 0) return false;
                emitter.SubUVFrameRate = frameRate.Constant;
                break;
            case "ParticleModuleSubUV":
            {
                // The editor can play all images once
                VfxFloatProperty index = Float("SubImageIndex", 0f);
                float last = (emitter.SubImagesHorizontal * emitter.SubImagesVertical) - 1;
                if (last > 0f && new[] { 0f, 0.25f, 0.5f, 0.75f, 1f }.Any(t => index.Mode == VfxDistributionMode.UniformRange || MathF.Abs(index.Evaluate(t) - (t * last)) > 0.005f * last)) return false;
                break;
            }
            case "ParticleModuleOrientationAxisLock":
                emitter.AxisLock = p.GetProp<EnumProperty>("LockAxisFlags")?.Value.Name switch
                {
                    "EPAL_X" => VfxAxisLock.PositiveX,
                    "EPAL_NEGATIVE_X" => VfxAxisLock.NegativeX,
                    "EPAL_Y" => VfxAxisLock.PositiveY,
                    "EPAL_NEGATIVE_Y" => VfxAxisLock.NegativeY,
                    "EPAL_Z" => VfxAxisLock.PositiveZ,
                    "EPAL_NEGATIVE_Z" => VfxAxisLock.NegativeZ,
                    "EPAL_ROTATE_X" => VfxAxisLock.RotateX,
                    "EPAL_ROTATE_Y" => VfxAxisLock.RotateY,
                    "EPAL_ROTATE_Z" => VfxAxisLock.RotateZ,
                    _ => VfxAxisLock.None
                };
                break;
            case "ParticleModuleBeamNoise":
            {
                VfxVectorProperty range = Vector("NoiseRange", Vector3.Zero);
                if (!HasOnly(p, "NoiseRange", "NoiseRangeRw", "bLowFreq_Enabled", "Frequency") || !Flag("bLowFreq_Enabled", false)
                    || p.GetProp<IntProperty>("Frequency")?.Value != Math.Max(2, emitter.BeamInterpolationPoints / 2)
                    || range.Mode != VfxDistributionMode.UniformRange || range.Min != -range.Max || range.Max != new Vector3(range.Max.X))
                {
                    return false;
                }
                emitter.BeamNoiseStrength = range.Max.X;
                break;
            }
            case "ParticleModuleBeamTarget":
            {
                VfxVectorProperty target = Vector("Target", emitter.BeamTargetOffset);
                emitter.BeamTargetOffset = target.Constant;
                if (!HasOnly(p, "Target", "TargetRw") || target.Mode != VfxDistributionMode.Constant) return false;
                break;
            }
            case "ParticleModuleCollision":
            {
                VfxVectorProperty damping = Vector("DampingFactor", new(0.5f));
                VfxFloatProperty delay = Float("DelayAmount", 0f), maximum = Float("MaxCollisions", 1f);
                string completion = p.GetProp<EnumProperty>("CollisionCompletionOption")?.Value.Name;
                if (damping.Mode != VfxDistributionMode.Constant || delay.Mode != VfxDistributionMode.Constant || maximum.Mode != VfxDistributionMode.Constant
                    || maximum.Constant is < 1f or > 100f || damping.Constant.X is < 0f or > 2f || damping.Constant.Z is < 0f or > 1.5f
                    || MathF.Abs(damping.Constant.X - damping.Constant.Y) > 0.001f || completion is not (null or "EPCC_Kill" or "EPCC_Freeze" or "EPCC_HaltCollisions"))
                {
                    return false;
                }
                emitter.CollisionEnabled = true;
                emitter.MaxCollisions = Math.Max(1, (int)MathF.Round(maximum.Constant));
                emitter.CollisionDelay = delay.Constant;
                // (sideways, what's left of the speed is the damping without the friction)
                emitter.Friction = 0f;
                emitter.DampingX = emitter.DampingY = damping.Constant.X;
                emitter.Bounce = damping.Constant.Z;
                emitter.KillOnCollision = completion == "EPCC_Kill";
                emitter.StopOnCollision = completion is null or "EPCC_Freeze";
                break;
            }
        }
        return true;
    }

    /// <summary>Copies a color distribution with its range or its keys. Values over 1 are kept: glowing particles use them.</summary>
    private static void SetRgb(VfxColorProperty color, VfxVectorProperty rgb)
    {
        (color.R, color.G, color.B) = (rgb.X, rgb.Y, rgb.Z);
        (color.MinR, color.MinG, color.MinB) = (rgb.MinX, rgb.MinY, rgb.MinZ);
        (color.MaxR, color.MaxG, color.MaxB) = (rgb.MaxX, rgb.MaxY, rgb.MaxZ);
        color.Mode = rgb.Mode;
        if (rgb.Mode != VfxDistributionMode.Curve) return;

        color.Curve.Clear();
        foreach (float t in rgb.CurveX.Concat(rgb.CurveY).Concat(rgb.CurveZ).Select(k => k.Time).Distinct().Order())
        {
            Vector3 c = rgb.Evaluate(t, 0.5f);
            color.Curve.Add(new VfxColorKeyframe(t, c.X, c.Y, c.Z, 1f));
        }
    }

    /// <summary>The strongest alpha becomes the emitter's opacity, and a range below it becomes the color's alpha range.</summary>
    private static void ReadStartAlpha(VfxEmitterDocument emitter, VfxFloatProperty alpha)
    {
        VfxColorProperty color = emitter.InitialColor;
        if (alpha.Mode != VfxDistributionMode.UniformRange)
        {
            emitter.Opacity = alpha.Constant;
            return;
        }

        emitter.Opacity = Math.Max(alpha.Min, alpha.Max);
        if (emitter.Opacity <= 0f || color.Mode == VfxDistributionMode.Curve) return;
        if (color.Mode == VfxDistributionMode.Constant)
        {
            (color.MinR, color.MinG, color.MinB) = (color.MaxR, color.MaxG, color.MaxB) = (color.R, color.G, color.B);
            color.Mode = VfxDistributionMode.UniformRange;
        }
        color.MinA = Math.Min(alpha.Min, alpha.Max) / emitter.Opacity;
        color.MaxA = 1f;
        color.A = (color.MinA + color.MaxA) * 0.5f;
    }

    // The lookup table is what the game plays (cooked effects often have nothing else), so the authored distribution is only used if it gives the same values

    private static VfxFloatProperty ReadFloatDistribution(IMEPackage pcc, StructProperty raw, float fallback)
    {
        VfxFloatProperty authored = ReadAuthoredFloat(raw.GetProp<ObjectProperty>("Distribution")?.ResolveToEntry(pcc) as ExportEntry, fallback);
        int samples = SampleCount(raw);
        if (samples == 0) return authored ?? new VfxFloatProperty(fallback);

        IVfxDistribution<float> played = ParticleSystemSourceAdapter.ReadFloatDistribution(raw, null, fallback);
        if (IsRange(raw)) return new VfxFloatProperty(played.Evaluate(0f, 0f), played.Evaluate(0f, 1f));
        float[] times = SampleTimes(raw, samples);
        float[] values = times.Select(t => played.Evaluate(t, 0.5f)).ToArray();
        float tolerance = Tolerance(values);
        if (authored is not null && times.Select((t, i) => Math.Abs(authored.Evaluate(t) - values[i])).All(error => error <= tolerance)) return authored;
        return values.Max() - values.Min() <= tolerance ? new VfxFloatProperty(values[0]) : VfxFloatProperty.FromCurve([.. Keys(times, values)]);
    }

    private static VfxFloatProperty ReadAuthoredFloat(ExportEntry distribution, float fallback)
    {
        PropertyCollection p = distribution?.GetProperties();
        switch (distribution?.ClassName)
        {
            case "DistributionFloatConstant":
                return new VfxFloatProperty(p.GetProp<FloatProperty>("Constant")?.Value ?? fallback);
            case "DistributionFloatUniform":
                return new VfxFloatProperty(p.GetProp<FloatProperty>("Min")?.Value ?? fallback, p.GetProp<FloatProperty>("Max")?.Value ?? fallback);
            case "DistributionFloatConstantCurve" when CurvePoints(p) is { Count: > 0 } points:
                return VfxFloatProperty.FromCurve([.. points.Select(point => new VfxCurveKeyframe(
                    point.GetProp<FloatProperty>("InVal")?.Value ?? 0f, point.GetProp<FloatProperty>("OutVal")?.Value ?? fallback, InterpMode(point)))]);
            default:
                return null;
        }
    }

    private static VfxVectorProperty ReadVectorDistribution(IMEPackage pcc, StructProperty raw, Vector3 fallback)
    {
        VfxVectorProperty authored = ReadAuthoredVector(raw.GetProp<ObjectProperty>("Distribution")?.ResolveToEntry(pcc) as ExportEntry, fallback);
        int samples = SampleCount(raw);
        if (samples == 0) return authored ?? new VfxVectorProperty(fallback);

        IVfxDistribution<Vector3> played = ParticleSystemSourceAdapter.ReadVectorDistribution(raw, null, fallback);
        if (IsRange(raw)) return new VfxVectorProperty(played.Evaluate(0f, 0f), played.Evaluate(0f, 1f));
        float[] times = SampleTimes(raw, samples);
        Vector3[] values = times.Select(t => played.Evaluate(t, 0.5f)).ToArray();
        float[] x = [.. values.Select(v => v.X)], y = [.. values.Select(v => v.Y)], z = [.. values.Select(v => v.Z)];
        float tolerance = Tolerance([.. x, .. y, .. z]);
        if (authored is not null && times.Select((t, i) => Vector3.Abs(authored.Evaluate(t, 0.5f) - values[i])).All(e => Math.Max(e.X, Math.Max(e.Y, e.Z)) <= tolerance)) return authored;
        if (values.All(v => (v - values[0]).Length() <= tolerance)) return new VfxVectorProperty(values[0]);

        var curve = new VfxVectorProperty { Mode = VfxDistributionMode.Curve };
        foreach (VfxCurveKeyframe key in Keys(times, x)) curve.CurveX.Add(key);
        foreach (VfxCurveKeyframe key in Keys(times, y)) curve.CurveY.Add(key);
        foreach (VfxCurveKeyframe key in Keys(times, z)) curve.CurveZ.Add(key);
        curve.Constant = values[0];
        return curve;
    }

    private static VfxVectorProperty ReadAuthoredVector(ExportEntry distribution, Vector3 fallback)
    {
        PropertyCollection p = distribution?.GetProperties();
        switch (distribution?.ClassName)
        {
            case "DistributionVectorConstant":
                return new VfxVectorProperty(ReadVector(p.GetProp<StructProperty>("Constant"), fallback));
            case "DistributionVectorUniform":
                return new VfxVectorProperty(ReadVector(p.GetProp<StructProperty>("Min"), fallback), ReadVector(p.GetProp<StructProperty>("Max"), fallback));
            case "DistributionVectorConstantCurve" when CurvePoints(p) is { Count: > 0 } points:
                var curve = new VfxVectorProperty { Mode = VfxDistributionMode.Curve };
                foreach (StructProperty point in points)
                {
                    float t = point.GetProp<FloatProperty>("InVal")?.Value ?? 0f;
                    Vector3 v = ReadVector(point.GetProp<StructProperty>("OutVal"), fallback);
                    curve.CurveX.Add(new VfxCurveKeyframe(t, v.X, InterpMode(point)));
                    curve.CurveY.Add(new VfxCurveKeyframe(t, v.Y, InterpMode(point)));
                    curve.CurveZ.Add(new VfxCurveKeyframe(t, v.Z, InterpMode(point)));
                }
                curve.Constant = curve.Evaluate(0f, 0.5f);
                return curve;
            default:
                return null;
        }
    }

    private static ArrayProperty<StructProperty> CurvePoints(PropertyCollection distribution)
        => distribution.GetProp<StructProperty>("ConstantCurve")?.GetProp<ArrayProperty<StructProperty>>("Points");

    private static VfxCurveInterpMode InterpMode(StructProperty point) => point.GetProp<EnumProperty>("InterpMode")?.Value.Name switch
    {
        null or "CIM_Linear" => VfxCurveInterpMode.Linear,
        "CIM_Constant" => VfxCurveInterpMode.Constant,
        _ => VfxCurveInterpMode.Smooth
    };

    /// <summary>
    /// Whether it changes in a way that the editor's curves don't have: by a parameter of the game, as a range with other limits over time, or after 1
    /// (a module that runs when a particle spawns goes by the emitter's time in seconds)
    /// </summary>
    private static bool CantBeACurve(IMEPackage pcc, StructProperty raw)
    {
        if (raw.GetProp<ObjectProperty>("Distribution")?.ResolveToEntry(pcc)?.ClassName.EndsWith("ParticleParameter", StringComparison.Ordinal) == true) return true;
        int count = SampleCount(raw);
        if (count <= 1) return false;
        float[] times = SampleTimes(raw, count);
        if (!IsRange(raw) && times[^1] <= 1.001f) return false;
        if (raw.StructType.Contains("Vector"))
        {
            IVfxDistribution<Vector3> played = ParticleSystemSourceAdapter.ReadVectorDistribution(raw, null, Vector3.Zero);
            return times.Any(t => (played.Evaluate(t, 0f) - played.Evaluate(times[0], 0f)).Length() > 0.001f || (played.Evaluate(t, 1f) - played.Evaluate(times[0], 1f)).Length() > 0.001f);
        }
        IVfxDistribution<float> values = ParticleSystemSourceAdapter.ReadFloatDistribution(raw, null, 0f);
        return times.Any(t => MathF.Abs(values.Evaluate(t, 0f) - values.Evaluate(times[0], 0f)) > 0.001f || MathF.Abs(values.Evaluate(t, 1f) - values.Evaluate(times[0], 1f)) > 0.001f);
    }

    private static bool IsRange(StructProperty raw) => raw.GetProp<ByteProperty>("Op")?.Value == 2;

    private static int ChunkSize(StructProperty raw) => Math.Max(1, (int)(raw.GetProp<ByteProperty>("LookupTableChunkSize")?.Value ?? 1));

    private static int SampleCount(StructProperty raw) => raw.Properties.FirstOrDefault(prop => prop.Name == "LookupTable") switch
    {
        ArrayProperty<StructProperty> vectors => vectors.Count / ChunkSize(raw),
        // (the lowest and the highest value come first)
        ArrayProperty<FloatProperty> floats => Math.Max(0, floats.Count - 2) / Math.Max(raw.StructType.Contains("Vector") ? 3 : 1, ChunkSize(raw)),
        _ => 0
    };

    private static float[] SampleTimes(StructProperty raw, int count)
    {
        float start = raw.GetProp<FloatProperty>("LookupTableStartTime")?.Value ?? 0f;
        float scale = raw.GetProp<FloatProperty>("LookupTableTimeScale")?.Value ?? 0f;
        if (count <= 1) return [0f];
        // (without a scale, the samples are spread evenly over the particle's life)
        return [.. Enumerable.Range(0, count).Select(i => scale > 0f ? start + (i / scale) : i / (count - 1f))];
    }

    private static void ClampToOne(VfxFloatProperty alpha)
    {
        if (alpha.Mode == VfxDistributionMode.Curve && alpha.Curve.Any(key => key.Value > 1f))
        {
            float[] times = [.. Enumerable.Range(0, 51).Select(i => i / 50f).Concat(alpha.Curve.Select(key => key.Time)).Distinct().Order()];
            VfxCurveKeyframe[] keys = [.. Keys(times, [.. times.Select(t => Math.Min(1f, alpha.Evaluate(t)))])];
            alpha.Curve.Clear();
            foreach (VfxCurveKeyframe key in keys) alpha.Curve.Add(key);
        }
        alpha.Constant = Math.Min(1f, alpha.Constant);
    }

    private static float Tolerance(float[] values) => Math.Max(1e-5f, values.Max(Math.Abs) * 1e-3f);

    /// <summary>The samples as a curve with straight lines, without the keys that are on the line between others</summary>
    private static IEnumerable<VfxCurveKeyframe> Keys(float[] times, float[] values)
    {
        float tolerance = Tolerance(values) * 0.5f;
        int last = 0;
        yield return new VfxCurveKeyframe(times[0], values[0]);
        for (int i = 2; i < times.Length; i++)
        {
            bool straight = true;
            for (int k = last + 1; k < i && straight; k++)
            {
                float onLine = float.Lerp(values[last], values[i], (times[k] - times[last]) / (times[i] - times[last]));
                straight = Math.Abs(onLine - values[k]) <= tolerance;
            }
            if (straight) continue;
            last = i - 1;
            yield return new VfxCurveKeyframe(times[last], values[last]);
        }
        if (times.Length > 1) yield return new VfxCurveKeyframe(times[^1], values[^1]);
    }

    /// <summary>An orbit that the VFX Creator's two settings can't describe is kept as it is.</summary>
    private static bool TryReadOrbit(IMEPackage pcc, PropertyCollection p, VfxEmitterDocument emitter)
    {
        if (emitter.OrbitRadius > 0f || p.Any(prop => prop.Name.Name is "ChainMode" or "OffsetOptions" or "RotationOptions" or "RotationRateOptions")) return false;
        VfxVectorProperty Read(string name)
            => (p.GetProp<StructProperty>(name + "Rw") ?? p.GetProp<StructProperty>(name)) is { } raw ? ReadVectorDistribution(pcc, raw, Vector3.Zero) : new VfxVectorProperty(Vector3.Zero);
        VfxVectorProperty offset = Read("OffsetAmount"), rotation = Read("RotationAmount"), rate = Read("RotationRateAmount");
        float radius = offset.Max.X, speed = rate.Max.Z;
        if (!Is(offset, new(-radius, -radius, 0f), new(radius, radius, 0f)) || !Is(rotation, Vector3.Zero, Vector3.UnitZ)
            || !Is(rate, new(0f, 0f, -speed), new(0f, 0f, speed)) || radius <= 0.01f || speed <= 0.001f)
        {
            return false;
        }
        emitter.OrbitRadius = radius;
        emitter.OrbitSpeed = speed;
        return true;

        static bool Is(VfxVectorProperty v, Vector3 min, Vector3 max)
            => v.Mode == VfxDistributionMode.UniformRange && (v.Min - min).Length() < 0.001f && (v.Max - max).Length() < 0.001f;
    }

    private static Vector3 ReadVector(StructProperty vec, Vector3 fallback)
    {
        if (vec is null) return fallback;
        return new Vector3(
            vec.GetProp<FloatProperty>("X")?.Value ?? fallback.X,
            vec.GetProp<FloatProperty>("Y")?.Value ?? fallback.Y,
            vec.GetProp<FloatProperty>("Z")?.Value ?? fallback.Z);
    }
}
