using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.VfxCreator.Meshes;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.VfxCreator.Serialization;

public sealed record VfxPackageGenerationResult(
    ExportEntry ParticleSystemExport,
    IReadOnlyList<ExportEntry> GeneratedTextures,
    IReadOnlyList<IEntry> GeneratedMaterials,
    IReadOnlyList<string> Notices);

/// <summary>
/// Generates or updates a native, game-compatible UE3 <c>ParticleSystem</c> export hierarchy
/// (ParticleSystem -> ParticleSpriteEmitter -> ParticleLODLevel -> ParticleModule* -> Distribution*)
/// along with generated Texture2D and Material/MaterialInstanceConstant exports inside an <see cref="IMEPackage"/>.
/// </summary>
public static class VfxPackageGenerator
{
    public static async Task<VfxPackageGenerationResult> CommitToPackageAsync(
        IMEPackage package,
        VfxProjectDocument document,
        bool compileShaders = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(document);

        VfxValidationResult validation = VfxAssetValidator.Validate(document, package);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException("Cannot generate ParticleSystem:\n" + string.Join("\n", validation.Errors));
        }

        MEGame game = package.Game;
        var caps = VfxGameCapabilities.ForGame(game);
        var notices = new List<string>(validation.Warnings);
        var generatedTextures = new List<ExportEntry>();
        var generatedMaterials = new List<IEntry>();

        // Resolve or create destination package groups
        IEntry rootGroup = ResolveOrCreatePackageGroup(package, document.DestinationGroup);
        IEntry texGroup = ResolveOrCreatePackageGroup(package, CombinePath(document.DestinationGroup, document.TexturesSubgroup));
        IEntry matGroup = ResolveOrCreatePackageGroup(package, CombinePath(document.DestinationGroup, document.MaterialsSubgroup));

        // 1. Generate Texture2D exports for every referenced project texture
        var textureExportMap = new Dictionary<Guid, IEntry>();
        var copyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var referencedTextureIds = document.Emitters
            .SelectMany(e => new[] { e.Material.DiffuseTextureId, e.Material.NormalTextureId, e.Material.DistortionTextureId })
            .Where(id => id.HasValue)
            .Select(id => id.Value)
            .Distinct()
            .ToHashSet();

        foreach (ProceduralTextureDocument texDoc in document.Textures)
        {
            if (!referencedTextureIds.Contains(texDoc.Id)) continue;
            cancellationToken.ThrowIfCancellationRequested();

            if (texDoc.SourceMode == TextureSourceMode.ExistingPackageTexture &&
                !string.IsNullOrWhiteSpace(texDoc.ExistingPackageTexturePath) &&
                texDoc.Variation.IsNone)
            {
                if (package.FindEntry(texDoc.ExistingPackageTexturePath) is { } existingTex)
                {
                    textureExportMap[texDoc.Id] = existingTex;
                    continue;
                }
                // The material gets this texture from another package by itself
                if (document.Emitters.All(e => e.Material.DiffuseTextureId != texDoc.Id || e.Material.MaterialTextureId == texDoc.Id)) continue;
            }

            ExportEntry texExport = SaveTexture(package, texDoc, texGroup, copyNames);
            textureExportMap[texDoc.Id] = texExport;
            generatedTextures.Add(texExport);
        }

        // 2. Create or update ParticleSystem export
        ExportEntry psysExport = null;
        if (document.EditingParticleSystemUIndex is { } existingIdx && package.IsUExport(existingIdx))
        {
            ExportEntry candidate = package.GetUExport(existingIdx);
            if (candidate.ClassName == "ParticleSystem")
            {
                psysExport = candidate;
            }
        }

        string psysName = VfxMaterialGenerator.SanitizeAssetName(document.Name, "FX_CustomVFX");
        psysExport ??= package.CreateExport(NameReference.FromInstancedString(psysName), "ParticleSystem", rootGroup, indexed: false);
        psysExport.ObjectFlags |= UnrealFlags.EObjectFlags.Public | UnrealFlags.EObjectFlags.Standalone;

        // 3. Generate Materials and Emitters
        var emitterRefs = new ArrayProperty<ObjectProperty>("Emitters");

        for (int emitterIndex = 0; emitterIndex < document.Emitters.Count; emitterIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VfxEmitterDocument emitter = document.Emitters[emitterIndex];

            IEntry diffuseTex = ResolveEmitterTexture(package, emitter.Material.DiffuseTextureId, emitter.Material.ExistingDiffuseTexturePath, textureExportMap);
            IEntry normalTex = ResolveEmitterTexture(package, emitter.Material.NormalTextureId, emitter.Material.ExistingNormalTexturePath, textureExportMap);
            IEntry distortionTex = ResolveEmitterTexture(package, emitter.Material.DistortionTextureId, null, textureExportMap);

            VfxMaterialBuildOutcome matOutcome = await VfxMaterialGenerator.CreateOrResolveMaterialAsync(
                package, emitter, matGroup, diffuseTex, normalTex, distortionTex, compileShaders, cancellationToken,
                GetTextureReplacement(package, document, emitter, diffuseTex, texGroup, matGroup, copyNames));
            if (matOutcome.MaterialEntry is not null)
            {
                generatedMaterials.Add(matOutcome.MaterialEntry);
            }
            if (!string.IsNullOrWhiteSpace(matOutcome.DiagnosticNote))
            {
                notices.Add(matOutcome.DiagnosticNote);
            }

            IEntry meshEntry = ResolveMesh(package, document, emitter, psysName, matOutcome.MaterialEntry, copyNames, notices);
            ExportEntry emitterExport = BuildEmitterExport(package, psysExport, emitter, matOutcome.MaterialEntry, meshEntry, UsesMeshMaterials(document, emitter), caps, emitterIndex);
            emitterRefs.Add(new ObjectProperty(emitterExport.UIndex));
        }

        // 4. Write ParticleSystem properties
        WriteSystemProperties(psysExport, document, emitterRefs);
        document.EditingParticleSystemUIndex = psysExport.UIndex;

        return new VfxPackageGenerationResult(psysExport, generatedTextures, generatedMaterials, notices);
    }

    /// <summary>
    /// Writes only the ParticleSystem that saving would, for the preview: the emitters' materials and meshes are left out, and the document isn't changed.
    /// </summary>
    internal static ExportEntry CreatePreviewSystem(IMEPackage package, VfxProjectDocument document, IReadOnlyList<VfxEmitterDocument> emitters)
    {
        ExportEntry psysExport = package.CreateExport(NameReference.FromInstancedString(VfxMaterialGenerator.SanitizeAssetName(document.Name, "FX_CustomVFX")),
            "ParticleSystem", null, indexed: true);
        var caps = VfxGameCapabilities.ForGame(package.Game);
        var emitterRefs = new ArrayProperty<ObjectProperty>("Emitters");
        for (int i = 0; i < emitters.Count; i++)
        {
            emitterRefs.Add(new ObjectProperty(BuildEmitterExport(package, psysExport, emitters[i], null, null, UsesMeshMaterials(document, emitters[i]), caps, i).UIndex));
        }
        WriteSystemProperties(psysExport, document, emitterRefs);
        return psysExport;
    }

    private static void WriteSystemProperties(ExportEntry psysExport, VfxProjectDocument document, ArrayProperty<ObjectProperty> emitterRefs)
    {
        MEGame game = psysExport.Game;
        PropertyCollection psysProps = psysExport.GetProperties();
        psysProps.AddOrReplaceProp(emitterRefs);
        psysProps.AddOrReplaceProp(new FloatProperty(document.WarmupTime, "WarmupTime"));
        psysProps.AddOrReplaceProp(new FloatProperty(document.SystemDelay, "Delay"));
        if (document.UseSystemDelayRange)
        {
            psysProps.AddOrReplaceProp(new FloatProperty(document.SystemDelayLow, "DelayLow"));
            psysProps.AddOrReplaceProp(new BoolProperty(true, "bUseDelayRange"));
        }
        else
        {
            psysProps.RemoveNamedProperty("bUseDelayRange");
        }
        psysProps.AddOrReplaceProp(new BoolProperty(document.OrientZAxisTowardCamera, "bOrientZAxisTowardCamera"));
        psysProps.AddOrReplaceProp(new FloatProperty(1f / Math.Clamp(document.UpdateTimeFps, 15f, 120f), "UpdateTime_Delta"));
        psysProps.AddOrReplaceProp(new FloatProperty(document.UpdateTimeFps, "UpdateTime_FPS"));

        psysProps.AddOrReplaceProp(new BoolProperty(document.UseFixedBounds, "bUseFixedRelativeBoundingBox"));
        if (document.UseFixedBounds)
        {
            var boxFields = new PropertyCollection
            {
                CommonStructs.Vector3Prop(document.BoundsMinX, document.BoundsMinY, document.BoundsMinZ, "Min"),
                CommonStructs.Vector3Prop(document.BoundsMaxX, document.BoundsMaxY, document.BoundsMaxZ, "Max"),
                new ByteProperty(1, "IsValid")
            };
            psysProps.AddOrReplaceProp(new StructProperty("Box", boxFields, "FixedRelativeBoundingBox", GlobalUnrealObjectInfo.IsImmutable("Box", game)));
        }

        var lodDistances = new ArrayProperty<FloatProperty>("LODDistances");
        lodDistances.Add(new FloatProperty(0f));
        psysProps.AddOrReplaceProp(lodDistances);

        if (document.MaxDrawDistance > 0f)
        {
            psysProps.AddOrReplaceProp(new FloatProperty(document.MaxDrawDistance, "LODDistanceCheckTime"));
        }

        psysExport.WriteProperties(psysProps);
    }

    private static ExportEntry BuildEmitterExport(
        IMEPackage package,
        ExportEntry psysExport,
        VfxEmitterDocument emitter,
        IEntry materialEntry,
        IEntry meshEntry,
        bool usesMeshMaterials,
        VfxGameCapabilities caps,
        int index)
    {
        MEGame game = package.Game;

        ExportEntry emitterExport = package.CreateExport(
            NameReference.FromInstancedString("ParticleSpriteEmitter"),
            "ParticleSpriteEmitter",
            psysExport,
            indexed: true);

        ExportEntry lodExport = package.CreateExport(
            NameReference.FromInstancedString("ParticleLODLevel"),
            "ParticleLODLevel",
            emitterExport,
            indexed: true);

        var modules = new List<ExportEntry>();

        // 1. Required Module
        ExportEntry reqModule = CreateModule(package, lodExport, "ParticleModuleRequired");
        var reqProps = new PropertyCollection
        {
            new EnumProperty(ToScreenAlignment(emitter), "EParticleScreenAlignment", game, "ScreenAlignment"),
            new EnumProperty(ToSortMode(emitter.SortMode), "EParticleSortMode", game, "SortMode"),
            new EnumProperty(ToBurstMethod(emitter.BurstMethod), "EParticleBurstMethod", game, "ParticleBurstMethod"),
            new EnumProperty(ToSubUVInterp(emitter), "EParticleSubUVInterpMethod", game, "InterpolationMethod"),
            new IntProperty(emitter.SubImagesHorizontal, "SubImages_Horizontal"),
            new IntProperty(emitter.SubImagesVertical, "SubImages_Vertical"),
            new FloatProperty(emitter.Duration, "EmitterDuration"),
            new FloatProperty(emitter.DurationLow, "EmitterDurationLow"),
            new BoolProperty(emitter.UseDurationRange, "bEmitterDurationUseRange"),
            new IntProperty(emitter.Loops, "EmitterLoops"),
            new FloatProperty(emitter.Delay, "EmitterDelay"),
            new FloatProperty(emitter.DelayLow, "EmitterDelayLow"),
            new BoolProperty(emitter.UseDelayRange, "bEmitterDelayUseRange"),
            new BoolProperty(emitter.DelayFirstLoopOnly, "bDelayFirstLoopOnly"),
            new BoolProperty(emitter.UseLocalSpace, "bUseLocalSpace"),
            new BoolProperty(emitter.KillOnDeactivate, "bKillOnDeactivate"),
            new BoolProperty(emitter.KillOnCompleted, "bKillOnCompleted"),
            new IntProperty(emitter.MaxDrawCount, "MaxDrawCount"),
            new BoolProperty(emitter.UseMaxDrawCount, "bUseMaxDrawCount"),
            new BoolProperty(true, "bEnabled"),
            new ByteProperty(1, "LODValidity")
        };
        if (materialEntry is not null)
        {
            reqProps.Add(new ObjectProperty(materialEntry.UIndex, "Material"));
        }
        reqModule.WriteProperties(reqProps);

        // 2. Spawn Module
        ExportEntry spawnModule = CreateModule(package, lodExport, "ParticleModuleSpawn");
        var spawnProps = new PropertyCollection
        {
            BuildFloatDistribution(package, spawnModule, "Rate", emitter.SpawnRate),
            BuildFloatDistribution(package, spawnModule, "RateScale", new VfxFloatProperty(emitter.SpawnRateScale)),
            new EnumProperty(ToBurstMethod(emitter.BurstMethod), "EParticleBurstMethod", game, "ParticleBurstMethod"),
            new BoolProperty(true, "bProcessSpawnRate"),
            new BoolProperty(true, "bProcessBurstList"),
            new BoolProperty(true, "bEnabled"),
            new ByteProperty(1, "LODValidity")
        };
        if (emitter.Bursts.Count > 0)
        {
            var bursts = new ArrayProperty<StructProperty>("BurstList");
            foreach (VfxBurstEvent burst in emitter.Bursts)
            {
                var burstFields = new PropertyCollection
                {
                    new IntProperty(burst.Count, "Count"),
                    new IntProperty(burst.CountLow, "CountLow"),
                    new FloatProperty(burst.Time, "Time")
                };
                bursts.Add(new StructProperty("ParticleBurst", burstFields, isImmutable: GlobalUnrealObjectInfo.IsImmutable("ParticleBurst", game)));
            }
            spawnProps.Add(bursts);
        }
        spawnModule.WriteProperties(spawnProps);

        // 3. Optional TypeData Module (Mesh, Beam, Ribbon, Trail)
        List<ExportEntry> kept = emitter.PreservedModuleUIndexes.Where(package.IsUExport).Select(package.GetUExport).ToList();
        ExportEntry keptTypeData = kept.Find(module => IsTypeDataFor(module.ClassName, emitter.RenderMode, caps));
        ExportEntry typeDataModule = BuildTypeDataModule(package, lodExport, emitter, meshEntry, usesMeshMaterials, keptTypeData, caps, modules);
        // An edited setting replaces the module it was kept in
        kept.RemoveAll(module => module.ClassName.StartsWith(TypeDataPrefix, StringComparison.Ordinal)
            || (module.ClassName is "ParticleModuleBeamTarget" or "ParticleModuleBeamNoise" && modules.Any(written => written.ClassName == module.ClassName)));

        // 4. Lifetime Module
        ExportEntry lifeModule = CreateModule(package, lodExport, "ParticleModuleLifetime");
        lifeModule.WriteProperties(new PropertyCollection
        {
            BuildFloatDistribution(package, lifeModule, "Lifetime", emitter.Lifetime),
            new BoolProperty(true, "bEnabled")
        });
        modules.Add(lifeModule);

        // 5. Spawn Shape / Location Module
        BuildLocationModule(package, lodExport, emitter, caps, modules);

        // 6. Velocity & Radial Velocity Module
        ExportEntry velModule = CreateModule(package, lodExport, "ParticleModuleVelocity");
        var velProps = new PropertyCollection
        {
            BuildVectorDistribution(package, velModule, caps.UsesRwDistributions ? "StartVelocityRw" : "StartVelocity", emitter.InitialVelocity, caps.UsesRwDistributions),
            BuildFloatDistribution(package, velModule, "StartVelocityRadial", emitter.RadialSpeedVariation > 0f
                ? new VfxFloatProperty(emitter.RadialSpeed - emitter.RadialSpeedVariation, emitter.RadialSpeed + emitter.RadialSpeedVariation)
                : new VfxFloatProperty(emitter.RadialSpeed)),
            new BoolProperty(true, "bEnabled")
        };
        velModule.WriteProperties(velProps);
        modules.Add(velModule);

        // Optional Velocity Over Lifetime (including drag approximation if Drag > 0)
        if (!IsDefaultVector(emitter.VelocityOverLife, Vector3.One) || emitter.Drag > 0.001f)
        {
            VfxVectorProperty velLife = emitter.VelocityOverLife.Clone();
            if (emitter.Drag > 0.001f && velLife.Mode == VfxDistributionMode.Constant && velLife.Constant == Vector3.One)
            {
                // Encode exponential drag decay into VelocityOverLife curve for authentic in-game behavior
                velLife.Mode = VfxDistributionMode.Curve;
                velLife.CurveX.Clear(); velLife.CurveY.Clear(); velLife.CurveZ.Clear();
                for (int s = 0; s <= 4; s++)
                {
                    float t = s / 4f;
                    float factor = MathF.Exp(-emitter.Drag * t * Math.Max(0.25f, emitter.Lifetime.Evaluate(0f, 0.5f)));
                    velLife.CurveX.Add(new VfxCurveKeyframe(t, factor, VfxCurveInterpMode.Smooth));
                    velLife.CurveY.Add(new VfxCurveKeyframe(t, factor, VfxCurveInterpMode.Smooth));
                    velLife.CurveZ.Add(new VfxCurveKeyframe(t, factor, VfxCurveInterpMode.Smooth));
                }
            }
            ExportEntry velLifeModule = CreateModule(package, lodExport, "ParticleModuleVelocityOverLifetime");
            velLifeModule.WriteProperties(new PropertyCollection
            {
                BuildVectorDistribution(package, velLifeModule, caps.UsesRwDistributions ? "VelOverLifeRw" : "VelOverLife", velLife, caps.UsesRwDistributions),
                new BoolProperty(false, "Absolute"),
                new BoolProperty(true, "bEnabled")
            });
            modules.Add(velLifeModule);
        }

        // 7. Acceleration Module (Acceleration + Gravity + Wind)
        Vector3 combinedAccel = emitter.Acceleration.Constant + new Vector3(emitter.WindX, emitter.WindY, emitter.WindZ + emitter.Gravity);
        if (combinedAccel.LengthSquared() > 0.0001f || emitter.Acceleration.Mode != VfxDistributionMode.Constant)
        {
            VfxVectorProperty accelProp = emitter.Acceleration.Clone();
            Vector3 extra = new(emitter.WindX, emitter.WindY, emitter.WindZ + emitter.Gravity);
            accelProp.Constant += extra;
            accelProp.Min += extra;
            accelProp.Max += extra;
            foreach (var kf in accelProp.CurveX) kf.Value += extra.X;
            foreach (var kf in accelProp.CurveY) kf.Value += extra.Y;
            foreach (var kf in accelProp.CurveZ) kf.Value += extra.Z;

            ExportEntry accelModule = CreateModule(package, lodExport, "ParticleModuleAcceleration");
            accelModule.WriteProperties(new PropertyCollection
            {
                BuildVectorDistribution(package, accelModule, caps.UsesRwDistributions ? "AccelerationRw" : "Acceleration", accelProp, caps.UsesRwDistributions),
                new BoolProperty(true, "bEnabled")
            });
            modules.Add(accelModule);
        }

        if (!IsDefaultVector(emitter.AccelerationOverLife, Vector3.Zero))
        {
            ExportEntry accelLifeModule = CreateModule(package, lodExport, "ParticleModuleAccelerationOverLifetime");
            accelLifeModule.WriteProperties(new PropertyCollection
            {
                BuildVectorDistribution(package, accelLifeModule, caps.UsesRwDistributions ? "AccelOverLifeRw" : "AccelOverLife", emitter.AccelerationOverLife, caps.UsesRwDistributions),
                new BoolProperty(true, "bEnabled")
            });
            modules.Add(accelLifeModule);
        }

        // 8. Orbit / Turbulence Module
        if ((MathF.Abs(emitter.OrbitRadius) > 0.01f && MathF.Abs(emitter.OrbitSpeed) > 0.001f) || emitter.TurbulenceStrength > 0.1f)
        {
            float rad = emitter.OrbitRadius > 0.01f ? emitter.OrbitRadius : Math.Min(35f, emitter.TurbulenceStrength * 0.35f);
            float spd = MathF.Abs(emitter.OrbitSpeed) > 0.001f ? emitter.OrbitSpeed : emitter.TurbulenceFrequency * 0.25f;
            ExportEntry orbitModule = CreateModule(package, lodExport, "ParticleModuleOrbit");
            orbitModule.WriteProperties(new PropertyCollection
            {
                BuildVectorDistribution(package, orbitModule, caps.UsesRwDistributions ? "OffsetAmountRw" : "OffsetAmount", new VfxVectorProperty(new(-rad, -rad, 0f), new(rad, rad, 0f)), caps.UsesRwDistributions),
                BuildVectorDistribution(package, orbitModule, caps.UsesRwDistributions ? "RotationAmountRw" : "RotationAmount", new VfxVectorProperty(Vector3.Zero, new(0f, 0f, 1f)), caps.UsesRwDistributions),
                BuildVectorDistribution(package, orbitModule, caps.UsesRwDistributions ? "RotationRateAmountRw" : "RotationRateAmount", new VfxVectorProperty(new(0f, 0f, -spd), new(0f, 0f, spd)), caps.UsesRwDistributions),
                new BoolProperty(true, "bEnabled")
            });
            modules.Add(orbitModule);
        }

        // 9. Size & SizeOverLife Modules
        ExportEntry sizeModule = CreateModule(package, lodExport, "ParticleModuleSize");
        sizeModule.WriteProperties(new PropertyCollection
        {
            BuildVectorDistribution(package, sizeModule, caps.UsesRwDistributions ? "StartSizeRw" : "StartSize", emitter.InitialSize, caps.UsesRwDistributions),
            new BoolProperty(true, "bEnabled")
        });
        modules.Add(sizeModule);

        if (!IsDefaultVector(emitter.SizeOverLife, Vector3.One))
        {
            ExportEntry sizeLifeModule = CreateModule(package, lodExport, "ParticleModuleSizeMultiplyLife");
            sizeLifeModule.WriteProperties(new PropertyCollection
            {
                BuildVectorDistribution(package, sizeLifeModule, caps.UsesRwDistributions ? "LifeMultiplierRw" : "LifeMultiplier", emitter.SizeOverLife, caps.UsesRwDistributions),
                new BoolProperty(true, "MultiplyX"),
                new BoolProperty(true, "MultiplyY"),
                new BoolProperty(true, "MultiplyZ"),
                new BoolProperty(true, "bEnabled")
            });
            modules.Add(sizeLifeModule);
        }

        // 10. Color & ColorOverLife Modules
        ExportEntry colorModule = CreateModule(package, lodExport, "ParticleModuleColor");
        var initColorVec = ColorToVectorRgb(emitter.InitialColor, emitter.EmissiveIntensity);
        var initAlphaFloat = ColorToAlphaFloat(emitter.InitialColor, emitter.Opacity);
        colorModule.WriteProperties(new PropertyCollection
        {
            BuildVectorDistribution(package, colorModule, caps.UsesRwDistributions ? "StartColorRw" : "StartColor", initColorVec, caps.UsesRwDistributions),
            BuildFloatDistribution(package, colorModule, "StartAlpha", initAlphaFloat),
            new BoolProperty(true, "bClampAlpha"),
            new BoolProperty(true, "bEnabled")
        });
        modules.Add(colorModule);

        ExportEntry colorLifeModule = CreateModule(package, lodExport, emitter.ColorOverLifeReplacesColor ? "ParticleModuleColorOverLife" : "ParticleModuleColorScaleOverLife");
        string colorLife = emitter.ColorOverLifeReplacesColor ? "ColorOverLife" : "ColorScaleOverLife";
        var lifeRgb = BuildCombinedColorOverLifeRgb(emitter);
        var lifeAlpha = BuildCombinedAlphaOverLife(emitter);
        colorLifeModule.WriteProperties(new PropertyCollection
        {
            BuildVectorDistribution(package, colorLifeModule, caps.UsesRwDistributions ? colorLife + "Rw" : colorLife, lifeRgb, caps.UsesRwDistributions),
            BuildFloatDistribution(package, colorLifeModule, emitter.ColorOverLifeReplacesColor ? "AlphaOverLife" : "AlphaScaleOverLife", lifeAlpha),
            new BoolProperty(true, "bEnabled")
        });
        if (!emitter.ColorOverLifeReplacesColor) colorLifeModule.WriteProperty(new BoolProperty(false, "bEmitterTime"));
        modules.Add(colorLifeModule);

        // 11. Rotation Modules
        if (!IsDefaultFloat(emitter.InitialRotation, 0f))
        {
            ExportEntry rotModule = CreateModule(package, lodExport, "ParticleModuleRotation");
            rotModule.WriteProperties(new PropertyCollection
            {
                BuildFloatDistribution(package, rotModule, "StartRotation", emitter.InitialRotation),
                new BoolProperty(true, "bEnabled")
            });
            modules.Add(rotModule);
        }
        if (!IsDefaultFloat(emitter.RotationSpeed, 0f))
        {
            ExportEntry rotRateModule = CreateModule(package, lodExport, "ParticleModuleRotationRate");
            rotRateModule.WriteProperties(new PropertyCollection
            {
                BuildFloatDistribution(package, rotRateModule, "StartRotationRate", emitter.RotationSpeed),
                new BoolProperty(true, "bEnabled")
            });
            modules.Add(rotRateModule);
        }
        if (emitter.RenderMode == VfxCreatorRenderMode.Mesh)
        {
            AddMeshRotationModule("ParticleModuleMeshRotation", "StartRotation", emitter.MeshRotation);
            AddMeshRotationModule("ParticleModuleMeshRotationRate", "StartRotationRate", emitter.MeshRotationRate);
        }

        void AddMeshRotationModule(string className, string propName, VfxVectorProperty turns)
        {
            if (IsDefaultVector(turns, Vector3.Zero)) return;
            ExportEntry meshRotationModule = CreateModule(package, lodExport, className);
            meshRotationModule.WriteProperties(new PropertyCollection
            {
                BuildVectorDistribution(package, meshRotationModule, caps.UsesRwDistributions ? propName + "Rw" : propName, turns, caps.UsesRwDistributions),
                new BoolProperty(true, "bEnabled")
            });
            modules.Add(meshRotationModule);
        }
        if (!IsDefaultFloat(emitter.RotationOverLife, 0f))
        {
            ExportEntry rotLifeModule = CreateModule(package, lodExport, "ParticleModuleRotationOverLifetime");
            rotLifeModule.WriteProperties(new PropertyCollection
            {
                BuildFloatDistribution(package, rotLifeModule, "RotationOverLife", emitter.RotationOverLife),
                new BoolProperty(false, "Scale"),
                new BoolProperty(true, "bEnabled")
            });
            modules.Add(rotLifeModule);
        }

        // 12. Axis Lock Module
        if (emitter.AxisLock != VfxAxisLock.None)
        {
            ExportEntry lockModule = CreateModule(package, lodExport, "ParticleModuleOrientationAxisLock");
            lockModule.WriteProperties(new PropertyCollection
            {
                new EnumProperty(ToAxisLockEnum(emitter.AxisLock), "EParticleAxisLock", game, "LockAxisFlags"),
                new BoolProperty(true, "bEnabled")
            });
            modules.Add(lockModule);
        }

        // 13. SubUV Animation Module
        int totalSubImages = emitter.SubImagesHorizontal * emitter.SubImagesVertical;
        if (totalSubImages > 1)
        {
            if (emitter.SubUVFrameRate > 0f && caps.SupportsSubUVMovie)
            {
                ExportEntry subUvMovie = CreateModule(package, lodExport, "ParticleModuleSubUVMovie");
                subUvMovie.WriteProperties(new PropertyCollection
                {
                    BuildFloatDistribution(package, subUvMovie, "FrameRate", new VfxFloatProperty(emitter.SubUVFrameRate)),
                    new IntProperty(0, "StartingFrame"),
                    new BoolProperty(false, "bUseEmitterTime"),
                    new BoolProperty(true, "bEnabled")
                });
                modules.Add(subUvMovie);
            }
            else if (emitter.SubImagesOverLife)
            {
                var subUvCurve = VfxFloatProperty.FromCurve(
                    new VfxCurveKeyframe(0f, 0f),
                    new VfxCurveKeyframe(1f, totalSubImages - 1));
                ExportEntry subUv = CreateModule(package, lodExport, "ParticleModuleSubUV");
                subUv.WriteProperties(new PropertyCollection
                {
                    BuildFloatDistribution(package, subUv, "SubImageIndex", subUvCurve),
                    new BoolProperty(true, "bEnabled")
                });
                modules.Add(subUv);
            }
        }

        // 14. Collision Module
        if (emitter.CollisionEnabled)
        {
            ExportEntry colModule = CreateModule(package, lodExport, "ParticleModuleCollision");
            float xyDamp = Math.Clamp(1f - emitter.Friction, 0f, 1f) * emitter.DampingX;
            float zDamp = Math.Clamp(emitter.Bounce, 0f, 1.5f);
            string completion = emitter.KillOnCollision ? "EPCC_Kill"
                : emitter.StopOnCollision ? "EPCC_Freeze"
                : "EPCC_HaltCollisions";
            colModule.WriteProperties(new PropertyCollection
            {
                BuildVectorDistribution(package, colModule, caps.UsesRwDistributions ? "DampingFactorRw" : "DampingFactor", new VfxVectorProperty(new(xyDamp, xyDamp, zDamp)), caps.UsesRwDistributions),
                BuildFloatDistribution(package, colModule, "DelayAmount", new VfxFloatProperty(emitter.CollisionDelay)),
                BuildFloatDistribution(package, colModule, "MaxCollisions", new VfxFloatProperty(emitter.MaxCollisions)),
                new EnumProperty(completion, "EParticleCollisionComplete", game, "CollisionCompletionOption"),
                new BoolProperty(true, "bEnabled")
            });
            modules.Add(colModule);
        }

        // Ensure every generated module has LODValidity = 1 so UE3 activates it for LOD 0
        foreach (ExportEntry mod in modules)
        {
            PropertyCollection mp = mod.GetProperties();
            mp.AddOrReplaceProp(new ByteProperty(1, "LODValidity"));
            mod.WriteProperties(mp);
        }
        if (typeDataModule is not null && typeDataModule != keptTypeData)
        {
            PropertyCollection tp = typeDataModule.GetProperties();
            tp.AddOrReplaceProp(new ByteProperty(1, "LODValidity"));
            typeDataModule.WriteProperties(tp);
        }

        // 15. Re-attach any preserved unsupported modules from original ParticleSystem (non-destructive editing)
        var moduleArray = new ArrayProperty<ObjectProperty>("Modules");
        foreach (ExportEntry mod in modules)
        {
            moduleArray.Add(new ObjectProperty(mod.UIndex));
        }
        foreach (ExportEntry module in kept)
        {
            moduleArray.Add(new ObjectProperty(module.UIndex));
        }

        // Write LODLevel
        var lodProps = new PropertyCollection
        {
            new IntProperty(emitter.LodLevel, "Level"),
            new BoolProperty(emitter.IsEnabled, "bEnabled"),
            new ObjectProperty(reqModule.UIndex, "RequiredModule"),
            new ObjectProperty(spawnModule.UIndex, "SpawnModule"),
            moduleArray,
            new IntProperty(emitter.MaxParticles, "PeakActiveParticles")
        };
        if (typeDataModule is not null)
        {
            lodProps.Add(new ObjectProperty(typeDataModule.UIndex, "TypeDataModule"));
        }
        lodExport.WriteProperties(lodProps);

        // Write ParticleSpriteEmitter
        var lods = new ArrayProperty<ObjectProperty>("LODLevels") { new ObjectProperty(lodExport.UIndex) };
        var emitterProps = new PropertyCollection
        {
            new NameProperty(emitter.Name, "EmitterName"),
            lods,
            new IntProperty(emitter.MaxParticles, "InitialAllocationCount")
        };
        if (materialEntry is not null)
        {
            emitterProps.Add(new ObjectProperty(materialEntry.UIndex, "Material"));
        }
        emitterExport.WriteProperties(emitterProps);

        return emitterExport;
    }

    /// <summary>The game gives a beam that's always on a new particle when the last one dies. One that only has bursts is gone between them.</summary>
    internal static bool IsBeamAlwaysOn(VfxEmitterDocument emitter)
        => emitter.Bursts.Count == 0 || emitter.SpawnRate.Mode != VfxDistributionMode.Constant || emitter.SpawnRate.Constant > 0f;

    private const string TypeDataPrefix = "ParticleModuleTypeData";

    private static bool IsTypeDataFor(string className, VfxCreatorRenderMode mode, VfxGameCapabilities caps) => className switch
    {
        "ParticleModuleTypeDataMesh" => mode == VfxCreatorRenderMode.Mesh,
        "ParticleModuleTypeDataBeam2" => mode == VfxCreatorRenderMode.Beam,
        "ParticleModuleTypeDataRibbon" => mode == VfxCreatorRenderMode.Ribbon && caps.SupportsRibbonEmitters,
        "ParticleModuleTypeDataTrail2" => mode == VfxCreatorRenderMode.Trail || (mode == VfxCreatorRenderMode.Ribbon && !caps.SupportsRibbonEmitters),
        // One the editor doesn't know opens as sprites
        _ => mode is not (VfxCreatorRenderMode.Mesh or VfxCreatorRenderMode.Beam or VfxCreatorRenderMode.Ribbon or VfxCreatorRenderMode.Trail) && className.StartsWith(TypeDataPrefix, StringComparison.Ordinal)
    };

    /// <summary>Whether the emitter still has the material that its mesh, which is drawn with its own, came with</summary>
    private static bool UsesMeshMaterials(VfxProjectDocument document, VfxEmitterDocument emitter)
    {
        VfxMaterialAssignment material = emitter.Material;
        if (emitter.UnusedMaterialPath is not { } unused) return false;
        if (unused.Length == 0) return material.SourceKind != VfxMaterialSourceKind.ExistingPackageMaterial;
        return material.SourceKind == VfxMaterialSourceKind.ExistingPackageMaterial && material.ExistingMaterialPath == unused && !document.ShowsAnotherTexture(material);
    }

    /// <summary>Writes what was edited to a type data module that the editor's settings don't fully describe.</summary>
    private static void UpdateKeptTypeData(ExportEntry typeData, VfxEmitterDocument emitter, IEntry meshEntry, bool usesMeshMaterials)
    {
        PropertyCollection p = typeData.GetProperties();
        bool changed = false;
        void Set(bool differs, Property property)
        {
            if (!differs) return;
            p.AddOrReplaceProp(property);
            changed = true;
        }
        switch (typeData.ClassName)
        {
            case "ParticleModuleTypeDataMesh":
                if (meshEntry is not null) Set(p.GetProp<ObjectProperty>("Mesh")?.Value != meshEntry.UIndex, new ObjectProperty(meshEntry.UIndex, "Mesh"));
                Set((p.GetProp<BoolProperty>("bOverrideMaterial")?.Value ?? false) == usesMeshMaterials, new BoolProperty(!usesMeshMaterials, "bOverrideMaterial"));
                break;
            case "ParticleModuleTypeDataBeam2":
                Set(VfxPackageReader.ReadInterpolationPoints(p) != emitter.BeamInterpolationPoints, new IntProperty(emitter.BeamInterpolationPoints, "InterpolationPoints"));
                break;
            case "ParticleModuleTypeDataRibbon":
                Set(VfxPackageReader.ReadTilingDistance(p) != emitter.RibbonTilingDistance, new FloatProperty(emitter.RibbonTilingDistance, "TilingDistance"));
                break;
            case "ParticleModuleTypeDataTrail2":
                Set(VfxPackageReader.ReadTrailCount(p) != emitter.TrailMaxCount, new IntProperty(emitter.TrailMaxCount, "MaxParticleInTrailCount"));
                break;
        }
        if (changed) typeData.WriteProperties(p);
    }

    private static ExportEntry BuildTypeDataModule(
        IMEPackage package,
        ExportEntry lodExport,
        VfxEmitterDocument emitter,
        IEntry meshEntry,
        bool usesMeshMaterials,
        ExportEntry kept,
        VfxGameCapabilities caps,
        List<ExportEntry> modules)
    {
        if (kept is not null) UpdateKeptTypeData(kept, emitter, meshEntry, usesMeshMaterials);
        switch (emitter.RenderMode)
        {
            case not VfxCreatorRenderMode.Beam when kept is not null:
                return kept;
            case VfxCreatorRenderMode.Mesh:
            {
                ExportEntry td = CreateModule(package, lodExport, "ParticleModuleTypeDataMesh");
                var props = new PropertyCollection
                {
                    new BoolProperty(!usesMeshMaterials, "bOverrideMaterial"),
                    new BoolProperty(true, "bEnabled")
                };
                if (meshEntry is not null)
                {
                    props.Add(new ObjectProperty(meshEntry.UIndex, "Mesh"));
                }
                td.WriteProperties(props);
                return td;
            }
            case VfxCreatorRenderMode.Beam:
            {
                ExportEntry td = kept;
                if (td is null)
                {
                    td = CreateModule(package, lodExport, "ParticleModuleTypeDataBeam2");
                    td.WriteProperties(new PropertyCollection
                    {
                        new IntProperty(emitter.BeamInterpolationPoints, "InterpolationPoints"),
                        new IntProperty(1, "MaxBeamCount"),
                        // At once, as the game's own beams. The default is 10 units a second, which hardly leaves the start
                        new FloatProperty(0f, "Speed"),
                        new BoolProperty(IsBeamAlwaysOn(emitter), "bAlwaysOn"),
                        new BoolProperty(true, "bEnabled")
                    });
                }

                if (emitter.WritesBeamTarget || kept is null)
                {
                    ExportEntry targetMod = CreateModule(package, lodExport, "ParticleModuleBeamTarget");
                    targetMod.WriteProperties(new PropertyCollection
                    {
                        BuildVectorDistribution(package, targetMod, caps.UsesRwDistributions ? "TargetRw" : "Target", new VfxVectorProperty(emitter.BeamTargetOffset), caps.UsesRwDistributions),
                        new BoolProperty(true, "bEnabled")
                    });
                    modules.Add(targetMod);
                }

                if (emitter.BeamNoiseStrength > 0.1f)
                {
                    ExportEntry noiseMod = CreateModule(package, lodExport, "ParticleModuleBeamNoise");
                    noiseMod.WriteProperties(new PropertyCollection
                    {
                        new BoolProperty(true, "bLowFreq_Enabled"),
                        new IntProperty(Math.Max(2, emitter.BeamInterpolationPoints / 2), "Frequency"),
                        BuildVectorDistribution(package, noiseMod, caps.UsesRwDistributions ? "NoiseRangeRw" : "NoiseRange",
                            new VfxVectorProperty(new(-emitter.BeamNoiseStrength), new(emitter.BeamNoiseStrength)), caps.UsesRwDistributions),
                        new BoolProperty(true, "bEnabled")
                    });
                    modules.Add(noiseMod);
                }
                return td;
            }
            case VfxCreatorRenderMode.Ribbon when caps.SupportsRibbonEmitters:
            {
                ExportEntry td = CreateModule(package, lodExport, "ParticleModuleTypeDataRibbon");
                td.WriteProperties(new PropertyCollection
                {
                    new FloatProperty(emitter.RibbonTilingDistance, "TilingDistance"),
                    new IntProperty(1, "SheetsPerTrail"),
                    new BoolProperty(true, "bEnabled")
                });
                return td;
            }
            case VfxCreatorRenderMode.Ribbon:
            case VfxCreatorRenderMode.Trail:
            {
                ExportEntry td = CreateModule(package, lodExport, "ParticleModuleTypeDataTrail2");
                td.WriteProperties(new PropertyCollection
                {
                    new IntProperty(emitter.TrailMaxCount, "MaxParticleInTrailCount"),
                    new BoolProperty(true, "RenderGeometry"),
                    new BoolProperty(true, "bEnabled")
                });
                return td;
            }
            default:
                return null;
        }
    }

    private static void BuildLocationModule(
        IMEPackage package,
        ExportEntry lodExport,
        VfxEmitterDocument emitter,
        VfxGameCapabilities caps,
        List<ExportEntry> modules)
    {
        bool rw = caps.UsesRwDistributions;
        Vector3 offset = emitter.ShapeOffset;

        switch (emitter.SpawnShape)
        {
            case VfxSpawnShapeType.Point:
                if (offset.LengthSquared() > 0.0001f)
                {
                    ExportEntry loc = CreateModule(package, lodExport, "ParticleModuleLocation");
                    loc.WriteProperties(new PropertyCollection
                    {
                        BuildVectorDistribution(package, loc, rw ? "StartLocationRw" : "StartLocation", new VfxVectorProperty(offset), rw),
                        new BoolProperty(true, "bEnabled")
                    });
                    modules.Add(loc);
                }
                break;

            case VfxSpawnShapeType.Box:
            case VfxSpawnShapeType.Plane:
            {
                Vector3 half = emitter.SpawnShape == VfxSpawnShapeType.Plane
                    ? new Vector3(emitter.ShapeDimensionX * 0.5f, emitter.ShapeDimensionY * 0.5f, 0.5f)
                    : emitter.ShapeDimensions * 0.5f;
                ExportEntry loc = CreateModule(package, lodExport, "ParticleModuleLocation");
                loc.WriteProperties(new PropertyCollection
                {
                    BuildVectorDistribution(package, loc, rw ? "StartLocationRw" : "StartLocation", new VfxVectorProperty(offset - half, offset + half), rw),
                    new BoolProperty(true, "bEnabled")
                });
                modules.Add(loc);
                break;
            }

            case VfxSpawnShapeType.Sphere:
            case VfxSpawnShapeType.MeshSurface:
            {
                ExportEntry sphere = CreateModule(package, lodExport, "ParticleModuleLocationPrimitiveSphere");
                sphere.WriteProperties(new PropertyCollection
                {
                    BuildVectorDistribution(package, sphere, rw ? "StartLocationRw" : "StartLocation", new VfxVectorProperty(offset), rw),
                    BuildFloatDistribution(package, sphere, "StartRadius", new VfxFloatProperty(emitter.ShapeRadius)),
                    BuildFloatDistribution(package, sphere, "VelocityScale", new VfxFloatProperty(emitter.ShapeVelocityScale)),
                    new BoolProperty(emitter.SurfaceOnly, "SurfaceOnly"),
                    new BoolProperty(emitter.ShapeVelocity, "Velocity"),
                    new BoolProperty(true, "Positive_X"),
                    new BoolProperty(true, "Positive_Y"),
                    new BoolProperty(true, "Positive_Z"),
                    new BoolProperty(true, "Negative_X"),
                    new BoolProperty(true, "Negative_Y"),
                    new BoolProperty(true, "Negative_Z"),
                    new BoolProperty(true, "bEnabled")
                });
                modules.Add(sphere);
                break;
            }

            case VfxSpawnShapeType.Cylinder:
            case VfxSpawnShapeType.Ring:
            case VfxSpawnShapeType.Cone:
            {
                float height = emitter.SpawnShape == VfxSpawnShapeType.Ring ? 0.5f : emitter.ShapeHeight;
                bool surfaceOnly = emitter.SpawnShape == VfxSpawnShapeType.Ring || emitter.SurfaceOnly;
                string axisName = emitter.CylinderAxis switch
                {
                    VfxCylinderHeightAxis.X => "PMLPC_HEIGHTAXIS_X",
                    VfxCylinderHeightAxis.Y => "PMLPC_HEIGHTAXIS_Y",
                    _ => "PMLPC_HEIGHTAXIS_Z"
                };
                ExportEntry cyl = CreateModule(package, lodExport, "ParticleModuleLocationPrimitiveCylinder");
                cyl.WriteProperties(new PropertyCollection
                {
                    BuildVectorDistribution(package, cyl, rw ? "StartLocationRw" : "StartLocation", new VfxVectorProperty(offset), rw),
                    BuildFloatDistribution(package, cyl, "StartRadius", new VfxFloatProperty(emitter.ShapeRadius)),
                    BuildFloatDistribution(package, cyl, "StartHeight", new VfxFloatProperty(height)),
                    BuildFloatDistribution(package, cyl, "VelocityScale", new VfxFloatProperty(emitter.ShapeVelocityScale)),
                    new EnumProperty(axisName, "CylinderHeightAxis", package.Game, "HeightAxis"),
                    new BoolProperty(surfaceOnly, "SurfaceOnly"),
                    new BoolProperty(emitter.ShapeVelocity, "Velocity"),
                    new BoolProperty(emitter.SpawnShape == VfxSpawnShapeType.Ring, "RadialVelocity"),
                    new BoolProperty(true, "Positive_X"),
                    new BoolProperty(true, "Positive_Y"),
                    new BoolProperty(true, "Positive_Z"),
                    new BoolProperty(true, "Negative_X"),
                    new BoolProperty(true, "Negative_Y"),
                    new BoolProperty(true, "Negative_Z"),
                    new BoolProperty(true, "bEnabled")
                });
                modules.Add(cyl);
                break;
            }
        }
    }

    private static StructProperty BuildFloatDistribution(IMEPackage package, ExportEntry ownerModule, string propName, VfxFloatProperty prop)
    {
        MEGame game = package.Game;
        var table = new ArrayProperty<FloatProperty>("LookupTable");
        byte op;
        byte numElements;
        byte chunkSize;
        float timeScale = 0f;
        ExportEntry distExport;

        if (prop.Mode == VfxDistributionMode.UniformRange)
        {
            op = 2;
            numElements = 2;
            chunkSize = 2;
            float lo = Math.Min(prop.Min, prop.Max);
            float hi = Math.Max(prop.Min, prop.Max);
            // UE3 cooked LookupTable for Op=2: [min, max] header + 2 time samples [min, max, min, max]
            table.Add(new FloatProperty(lo));
            table.Add(new FloatProperty(hi));
            table.Add(new FloatProperty(lo));
            table.Add(new FloatProperty(hi));
            table.Add(new FloatProperty(lo));
            table.Add(new FloatProperty(hi));

            distExport = package.CreateExport(NameReference.FromInstancedString("DistributionFloatUniform"), "DistributionFloatUniform", ownerModule, indexed: true);
            distExport.WriteProperties(new PropertyCollection
            {
                new FloatProperty(lo, "Min"),
                new FloatProperty(hi, "Max")
            });
        }
        else if (prop.Mode == VfxDistributionMode.Curve && prop.Curve.Count > 0)
        {
            op = 1;
            numElements = 1;
            chunkSize = 1;
            float[] samples = prop.SampleLookupTable(21);
            timeScale = samples.Length - 1;
            table.Add(new FloatProperty(samples.Min()));
            table.Add(new FloatProperty(samples.Max()));
            foreach (float s in samples)
            {
                table.Add(new FloatProperty(s));
            }

            distExport = package.CreateExport(NameReference.FromInstancedString("DistributionFloatConstantCurve"), "DistributionFloatConstantCurve", ownerModule, indexed: true);
            var points = new ArrayProperty<StructProperty>("Points");
            foreach (VfxCurveKeyframe kf in prop.Curve.OrderBy(k => k.Time))
            {
                var ptFields = new PropertyCollection
                {
                    new FloatProperty(kf.Time, "InVal"),
                    new FloatProperty(kf.Value, "OutVal"),
                    new EnumProperty(ToInterpCurveMode(kf.InterpMode), "EInterpCurveMode", game, "InterpMode")
                };
                points.Add(new StructProperty("InterpCurvePointFloat", ptFields, isImmutable: GlobalUnrealObjectInfo.IsImmutable("InterpCurvePointFloat", game)));
            }
            var curveStruct = new StructProperty("InterpCurveFloat", new PropertyCollection { points }, "ConstantCurve", GlobalUnrealObjectInfo.IsImmutable("InterpCurveFloat", game));
            distExport.WriteProperties(new PropertyCollection { curveStruct });
        }
        else
        {
            op = 1;
            numElements = 1;
            chunkSize = 1;
            table.Add(new FloatProperty(prop.Constant));
            table.Add(new FloatProperty(prop.Constant));
            table.Add(new FloatProperty(prop.Constant));
            table.Add(new FloatProperty(prop.Constant));

            distExport = package.CreateExport(NameReference.FromInstancedString("DistributionFloatConstant"), "DistributionFloatConstant", ownerModule, indexed: true);
            distExport.WriteProperties(new PropertyCollection
            {
                new FloatProperty(prop.Constant, "Constant")
            });
        }

        var fields = new PropertyCollection
        {
            new ObjectProperty(distExport.UIndex, "Distribution"),
            new ByteProperty(op, "Op"),
            new ByteProperty(numElements, "LookupTableNumElements"),
            new ByteProperty(chunkSize, "LookupTableChunkSize"),
            new FloatProperty(0f, "LookupTableStartTime"),
            new FloatProperty(timeScale, "LookupTableTimeScale"),
            table
        };
        return new StructProperty("RawDistributionFloat", fields, propName, GlobalUnrealObjectInfo.IsImmutable("RawDistributionFloat", game));
    }

    private static StructProperty BuildVectorDistribution(IMEPackage package, ExportEntry ownerModule, string propName, VfxVectorProperty prop, bool useRwFormat)
    {
        MEGame game = package.Game;
        byte op;
        byte numElements;
        byte chunkSize;
        float timeScale = 0f;
        ExportEntry distExport;
        Vector3[] sampleVecs;

        if (prop.Mode == VfxDistributionMode.UniformRange)
        {
            op = 2;
            numElements = useRwFormat ? (byte)2 : (byte)3;
            chunkSize = useRwFormat ? (byte)2 : (byte)6;
            // Two identical [min, max] time slices match vanilla LE3 cooked BioRawDistributionRwVector3
            sampleVecs = [prop.Min, prop.Max, prop.Min, prop.Max];

            distExport = package.CreateExport(NameReference.FromInstancedString("DistributionVectorUniform"), "DistributionVectorUniform", ownerModule, indexed: true);
            distExport.WriteProperties(new PropertyCollection
            {
                CommonStructs.Vector3Prop(prop.Min, "Min"),
                CommonStructs.Vector3Prop(prop.Max, "Max")
            });
        }
        else if (prop.Mode == VfxDistributionMode.Curve && (prop.CurveX.Count > 0 || prop.CurveY.Count > 0 || prop.CurveZ.Count > 0))
        {
            op = 1;
            numElements = useRwFormat ? (byte)1 : (byte)3;
            chunkSize = useRwFormat ? (byte)1 : (byte)3;
            sampleVecs = prop.SampleLookupTable(21);
            timeScale = sampleVecs.Length - 1;

            distExport = package.CreateExport(NameReference.FromInstancedString("DistributionVectorConstantCurve"), "DistributionVectorConstantCurve", ownerModule, indexed: true);
            var points = new ArrayProperty<StructProperty>("Points");
            var times = prop.CurveX.Select(k => k.Time)
                .Concat(prop.CurveY.Select(k => k.Time))
                .Concat(prop.CurveZ.Select(k => k.Time))
                .Distinct()
                .OrderBy(t => t)
                .ToList();
            foreach (float t in times)
            {
                Vector3 val = prop.Evaluate(t, 0.5f);
                var ptFields = new PropertyCollection
                {
                    new FloatProperty(t, "InVal"),
                    CommonStructs.Vector3Prop(val, "OutVal"),
                    new EnumProperty("CIM_Linear", "EInterpCurveMode", game, "InterpMode")
                };
                points.Add(new StructProperty("InterpCurvePointVector", ptFields, isImmutable: GlobalUnrealObjectInfo.IsImmutable("InterpCurvePointVector", game)));
            }
            var curveStruct = new StructProperty("InterpCurveVector", new PropertyCollection { points }, "ConstantCurve", GlobalUnrealObjectInfo.IsImmutable("InterpCurveVector", game));
            distExport.WriteProperties(new PropertyCollection { curveStruct });
        }
        else
        {
            op = 1;
            numElements = useRwFormat ? (byte)1 : (byte)3;
            chunkSize = useRwFormat ? (byte)1 : (byte)3;
            sampleVecs = [prop.Constant, prop.Constant];

            distExport = package.CreateExport(NameReference.FromInstancedString("DistributionVectorConstant"), "DistributionVectorConstant", ownerModule, indexed: true);
            distExport.WriteProperties(new PropertyCollection
            {
                CommonStructs.Vector3Prop(prop.Constant, "Constant")
            });
        }

        if (useRwFormat)
        {
            var vecTable = new ArrayProperty<StructProperty>("LookupTable");
            float minOut = float.MaxValue;
            float maxOut = float.MinValue;
            foreach (Vector3 v in sampleVecs)
            {
                vecTable.Add(CommonStructs.Vector3Prop(v));
                minOut = Math.Min(minOut, Math.Min(v.X, Math.Min(v.Y, v.Z)));
                maxOut = Math.Max(maxOut, Math.Max(v.X, Math.Max(v.Y, v.Z)));
            }
            var fields = new PropertyCollection
            {
                new ObjectProperty(distExport.UIndex, "Distribution"),
                new ByteProperty(op, "Op"),
                new ByteProperty(numElements, "LookupTableNumElements"),
                new ByteProperty(chunkSize, "LookupTableChunkSize"),
                new FloatProperty(0f, "LookupTableStartTime"),
                new FloatProperty(timeScale, "LookupTableTimeScale"),
                new FloatProperty(minOut == float.MaxValue ? 0f : minOut, "LookupTableMinOut"),
                new FloatProperty(maxOut == float.MinValue ? 0f : maxOut, "LookupTableMaxOut"),
                vecTable
            };
            return new StructProperty("BioRawDistributionRwVector3", fields, propName, GlobalUnrealObjectInfo.IsImmutable("BioRawDistributionRwVector3", game));
        }
        else
        {
            var floatTable = new ArrayProperty<FloatProperty>("LookupTable");
            float minOut = sampleVecs.Min(v => Math.Min(v.X, Math.Min(v.Y, v.Z)));
            float maxOut = sampleVecs.Max(v => Math.Max(v.X, Math.Max(v.Y, v.Z)));
            floatTable.Add(new FloatProperty(minOut));
            floatTable.Add(new FloatProperty(maxOut));
            foreach (Vector3 v in sampleVecs)
            {
                floatTable.Add(new FloatProperty(v.X));
                floatTable.Add(new FloatProperty(v.Y));
                floatTable.Add(new FloatProperty(v.Z));
            }
            var fields = new PropertyCollection
            {
                new ObjectProperty(distExport.UIndex, "Distribution"),
                new ByteProperty(op, "Op"),
                new ByteProperty(numElements, "LookupTableNumElements"),
                new ByteProperty(chunkSize, "LookupTableChunkSize"),
                new FloatProperty(0f, "LookupTableStartTime"),
                new FloatProperty(timeScale, "LookupTableTimeScale"),
                floatTable
            };
            return new StructProperty("RawDistributionVector", fields, propName, GlobalUnrealObjectInfo.IsImmutable("RawDistributionVector", game));
        }
    }

    private static ExportEntry CreateModule(IMEPackage package, ExportEntry lodExport, string className)
        => package.CreateExport(NameReference.FromInstancedString(className), className, lodExport, indexed: true);

    /// <summary>Saves a texture. One that came from a package is saved as a copy, because other things in the package may use the original.</summary>
    internal static ExportEntry SaveTexture(IMEPackage package, ProceduralTextureDocument texture, IEntry parent, HashSet<string> copyNames = null)
    {
        if (texture.SourceMode != TextureSourceMode.ExistingPackageTexture) return ProceduralTextureEngine.CreateOrUpdateTexture2DExport(package, texture, parent);
        texture.SavedCopy = ChooseCopyName(package, parent, texture.Name, "Texture2D", texture.SavedCopy, copyNames ?? []);
        return ProceduralTextureEngine.CreateOrUpdateTexture2DExport(package, texture, parent, texture.SavedCopy.Name);
    }

    /// <summary>
    /// The name to save a changed copy of a package asset under: the one it already has in this package, or a new one. Nothing that was in
    /// the package before is overwritten.
    /// </summary>
    private static VfxSavedCopy ChooseCopyName(IMEPackage package, IEntry parent, string baseName, string className, VfxSavedCopy saved, HashSet<string> taken)
    {
        string Key(string name) => CombinePath(parent?.InstancedFullPath, name);
        if (saved is not null && saved.PackageFile == package.FilePath
            && package.FindEntry(Key(saved.Name)) is null or ExportEntry && (package.FindExport(Key(saved.Name))?.ClassName ?? className) == className
            && taken.Add(Key(saved.Name)))
        {
            return saved;
        }

        baseName = VfxMaterialGenerator.SanitizeAssetName(baseName, className);
        int marker = baseName.LastIndexOf("_Var", StringComparison.OrdinalIgnoreCase);
        if (marker > 0 && baseName[(marker + 4)..].All(char.IsDigit)) baseName = baseName[..marker];
        for (int i = 1; ; i++)
        {
            string name = $"{baseName}_Var{i}";
            if (package.FindEntry(Key(name)) is null && taken.Add(Key(name))) return new VfxSavedCopy(package.FilePath, name);
        }
    }

    /// <summary>Whether the emitter draws something other than its existing material's own texture, so it's saved with a copy of the material.</summary>
    internal static bool NeedsTextureReplacement(VfxProjectDocument document, VfxEmitterDocument emitter)
    {
        VfxMaterialAssignment mat = emitter.Material;
        if (mat.SourceKind != VfxMaterialSourceKind.ExistingPackageMaterial || mat.MaterialTextureId is null
            || document.FindTexture(mat.DiffuseTextureId) is not { } texture)
        {
            return false;
        }
        // A procedural texture is saved over the one the material already has
        return mat.DiffuseTextureId != mat.MaterialTextureId
            || (texture.SourceMode == TextureSourceMode.ExistingPackageTexture && !texture.Variation.IsNone);
    }

    /// <summary>What's needed to copy the emitter's existing material, if the emitter now draws something other than the material's own texture.</summary>
    private static VfxMaterialTextureReplacement GetTextureReplacement(IMEPackage package, VfxProjectDocument document, VfxEmitterDocument emitter,
        IEntry diffuseTexture, IEntry texturesGroup, IEntry materialsGroup, HashSet<string> copyNames)
    {
        VfxMaterialAssignment mat = emitter.Material;
        if (diffuseTexture is null || !NeedsTextureReplacement(document, emitter)) return null;
        ProceduralTextureDocument texture = document.FindTexture(mat.DiffuseTextureId);

        string className = null;
        return new VfxMaterialTextureReplacement(
            originalName =>
            {
                className ??= package.FindEntry(mat.ExistingMaterialPath) is { } original && VfxMaterialReader.FindTextureParameter(original) is null
                    ? "Material" : "MaterialInstanceConstant";
                mat.SavedCopy = ChooseCopyName(package, materialsGroup, originalName, className, mat.SavedCopy, copyNames);
                return mat.SavedCopy.Name;
            },
            alphaSource =>
            {
                if (texture is { SourceMode: TextureSourceMode.ExistingPackageTexture, SavedCopy: { } copy } && alphaSource != VfxOpacitySource.TextureAlpha)
                {
                    ProceduralTextureEngine.CreateOrUpdateTexture2DExport(package, texture, texturesGroup, copy.Name, alphaSource);
                }
            });
    }

    /// <summary>The emitter's mesh, which is saved first if it's generated or reshaped.</summary>
    private static IEntry ResolveMesh(IMEPackage package, VfxProjectDocument document, VfxEmitterDocument emitter, string psysName,
        IEntry material, HashSet<string> copyNames, List<string> notices)
    {
        if (emitter.RenderMode != VfxCreatorRenderMode.Mesh) return null;

        bool hasPackageMesh = !string.IsNullOrWhiteSpace(emitter.MeshAssetPath);
        IEntry packageMesh = hasPackageMesh ? package.FindEntry(emitter.MeshAssetPath) : null;
        if (!VfxMeshBuilder.NeedsNewMesh(emitter)) return packageMesh;
        if (package.Game is MEGame.ME1 or MEGame.ME2 or MEGame.UDK)
        {
            notices.Add($"{emitter.Name}: Generated and reshaped meshes can't be saved for {package.Game}{(packageMesh is null ? ". Assign a StaticMesh from the package instead." : ", so the original mesh is used.")}");
            return packageMesh;
        }
        if (VfxMeshBuilder.Build(emitter, package) is not { } mesh)
        {
            notices.Add($"{emitter.Name}: Mesh '{emitter.MeshAssetPath}' couldn't be read, so it wasn't reshaped.");
            return packageMesh;
        }

        IEntry group = ResolveOrCreatePackageGroup(package, CombinePath(document.DestinationGroup, "Meshes"));
        string name;
        if (hasPackageMesh)
        {
            emitter.MeshSavedCopy = ChooseCopyName(package, group, emitter.MeshAssetPath.Split('.')[^1], "StaticMesh", emitter.MeshSavedCopy, copyNames);
            name = emitter.MeshSavedCopy.Name;
        }
        else
        {
            string baseName = VfxMaterialGenerator.SanitizeAssetName($"SM_{psysName}_{emitter.Name}", "SM_VFX_Particle");
            name = baseName;
            for (int i = 2; !copyNames.Add(CombinePath(group?.InstancedFullPath, name)); i++) name = $"{baseName}{i}";
        }
        return VfxMeshBuilder.CreateOrUpdateExport(package, mesh, group, name, material);
    }

    private static IEntry ResolveEmitterTexture(
        IMEPackage package,
        Guid? projectTexId,
        string existingPath,
        Dictionary<Guid, IEntry> generatedMap)
    {
        if (projectTexId is { } id && generatedMap.TryGetValue(id, out IEntry generated))
        {
            return generated;
        }
        if (!string.IsNullOrWhiteSpace(existingPath))
        {
            return package.FindEntry(existingPath);
        }
        return null;
    }

    internal static IEntry ResolveOrCreatePackageGroup(IMEPackage package, string dottedPath)
    {
        if (string.IsNullOrWhiteSpace(dottedPath))
        {
            return null;
        }

        IEntry current = null;
        foreach (string segment in dottedPath.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string clean = VfxMaterialGenerator.SanitizeAssetName(segment, "VFX");
            current = package.CreatePackageExport(NameReference.FromInstancedString(clean), current, forcedExport: false, reuseExisting: true);
        }
        return current;
    }

    internal static string CombinePath(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a)) return b ?? string.Empty;
        if (string.IsNullOrWhiteSpace(b)) return a;
        return $"{a}.{b}";
    }

    private static VfxVectorProperty ColorToVectorRgb(VfxColorProperty color, float emissive)
    {
        float e = Math.Max(0.01f, emissive);
        if (color.Mode == VfxDistributionMode.UniformRange)
        {
            return new VfxVectorProperty(
                new Vector3(color.MinR * e, color.MinG * e, color.MinB * e),
                new Vector3(color.MaxR * e, color.MaxG * e, color.MaxB * e));
        }
        if (color.Mode == VfxDistributionMode.Curve && color.Curve.Count > 0)
        {
            var curve = new VfxVectorProperty { Mode = VfxDistributionMode.Curve };
            foreach (VfxColorKeyframe key in color.Curve.OrderBy(k => k.Time))
            {
                curve.CurveX.Add(new VfxCurveKeyframe(key.Time, key.R * e, key.InterpMode));
                curve.CurveY.Add(new VfxCurveKeyframe(key.Time, key.G * e, key.InterpMode));
                curve.CurveZ.Add(new VfxCurveKeyframe(key.Time, key.B * e, key.InterpMode));
            }
            curve.Constant = curve.Evaluate(0f, 0.5f);
            return curve;
        }
        return new VfxVectorProperty(new Vector3(color.R * e, color.G * e, color.B * e));
    }

    private static VfxFloatProperty ColorToAlphaFloat(VfxColorProperty color, float opacity)
    {
        if (color.Mode == VfxDistributionMode.UniformRange)
        {
            return new VfxFloatProperty(color.MinA * opacity, color.MaxA * opacity);
        }
        return new VfxFloatProperty(color.A * opacity);
    }

    /// <summary>Evenly spread, and at each of the curves' keys</summary>
    private static IEnumerable<float> ColorTimes(VfxEmitterDocument emitter)
        => Enumerable.Range(0, 11).Select(i => i / 10f)
            .Concat(emitter.ColorOverLife.Mode == VfxDistributionMode.Curve ? emitter.ColorOverLife.Curve.Select(k => k.Time) : [])
            .Concat(new[] { emitter.OpacityOverLife, emitter.EmissiveOverLife }.Where(c => c.Mode == VfxDistributionMode.Curve).SelectMany(c => c.Curve).Select(k => k.Time))
            .Distinct().Order();

    private static VfxVectorProperty BuildCombinedColorOverLifeRgb(VfxEmitterDocument emitter)
    {
        var prop = new VfxVectorProperty();
        foreach (float t in ColorTimes(emitter))
        {
            Vector4 c = emitter.ColorOverLife.Evaluate(t, 0.5f);
            float em = Math.Max(0f, emitter.EmissiveOverLife.Evaluate(t, 0.5f));
            prop.CurveX.Add(new VfxCurveKeyframe(t, c.X * em));
            prop.CurveY.Add(new VfxCurveKeyframe(t, c.Y * em));
            prop.CurveZ.Add(new VfxCurveKeyframe(t, c.Z * em));
        }
        prop.Mode = VfxDistributionMode.Curve;
        prop.Constant = prop.Evaluate(0f, 0.5f);
        return prop;
    }

    private static VfxFloatProperty BuildCombinedAlphaOverLife(VfxEmitterDocument emitter)
    {
        var prop = new VfxFloatProperty();
        foreach (float t in ColorTimes(emitter))
        {
            float colorAlpha = emitter.ColorOverLife.Evaluate(t, 0.5f).W;
            float opacityCurve = emitter.OpacityOverLife.Evaluate(t, 0.5f);
            prop.Curve.Add(new VfxCurveKeyframe(t, Math.Max(colorAlpha * opacityCurve, 0f)));
        }
        prop.Mode = VfxDistributionMode.Curve;
        prop.Constant = prop.Evaluate(0f, 0.5f);
        return prop;
    }

    private static bool IsDefaultFloat(VfxFloatProperty p, float expected)
        => p.Mode == VfxDistributionMode.Constant && MathF.Abs(p.Constant - expected) < 0.0001f;

    private static bool IsDefaultVector(VfxVectorProperty p, Vector3 expected)
        => p.Mode == VfxDistributionMode.Constant && Vector3.DistanceSquared(p.Constant, expected) < 0.0001f;

    private static string ToScreenAlignment(VfxEmitterDocument emitter)
    {
        if (emitter.RenderMode == VfxCreatorRenderMode.DirectionAlignedSprite)
        {
            return "PSA_Velocity";
        }
        return emitter.ScreenAlignment switch
        {
            // PSA_FacingCameraPosition is UE4 only; PSA_Square is UE3's camera-facing sprite
            VfxScreenAlignment.CameraFacing => "PSA_Square",
            VfxScreenAlignment.Rectangle => "PSA_Rectangle",
            VfxScreenAlignment.Velocity => "PSA_Velocity",
            VfxScreenAlignment.TypeSpecific => "PSA_TypeSpecific",
            _ => "PSA_Square"
        };
    }

    private static string ToSortMode(VfxSortMode mode) => mode switch
    {
        VfxSortMode.ViewProjectionDepth => "PSORTMODE_ViewProjDepth",
        VfxSortMode.DistanceToView => "PSORTMODE_DistanceToView",
        VfxSortMode.AgeOldestFirst => "PSORTMODE_Age_OldestFirst",
        VfxSortMode.AgeNewestFirst => "PSORTMODE_Age_NewestFirst",
        _ => "PSORTMODE_None"
    };

    private static string ToBurstMethod(VfxBurstMethod method)
        => method == VfxBurstMethod.Interpolated ? "EPBM_Interpolated" : "EPBM_Instant";

    private static string ToSubUVInterp(VfxEmitterDocument emitter)
    {
        if (emitter.SubImagesHorizontal <= 1 && emitter.SubImagesVertical <= 1) return "PSUVIM_None";
        return emitter.SubUVInterpolation switch
        {
            VfxSubUVInterpolation.Linear => "PSUVIM_Linear",
            VfxSubUVInterpolation.LinearBlend => "PSUVIM_Linear_Blend",
            VfxSubUVInterpolation.Random => "PSUVIM_Random",
            VfxSubUVInterpolation.RandomBlend => "PSUVIM_Random_Blend",
            _ => "PSUVIM_Linear_Blend"
        };
    }

    private static string ToAxisLockEnum(VfxAxisLock axis) => axis switch
    {
        VfxAxisLock.PositiveX => "EPAL_X",
        VfxAxisLock.NegativeX => "EPAL_NEGATIVE_X",
        VfxAxisLock.PositiveY => "EPAL_Y",
        VfxAxisLock.NegativeY => "EPAL_NEGATIVE_Y",
        VfxAxisLock.PositiveZ => "EPAL_Z",
        VfxAxisLock.NegativeZ => "EPAL_NEGATIVE_Z",
        VfxAxisLock.RotateX => "EPAL_ROTATE_X",
        VfxAxisLock.RotateY => "EPAL_ROTATE_Y",
        VfxAxisLock.RotateZ => "EPAL_ROTATE_Z",
        _ => "EPAL_NONE"
    };

    private static string ToInterpCurveMode(VfxCurveInterpMode mode) => mode switch
    {
        VfxCurveInterpMode.Constant => "CIM_Constant",
        VfxCurveInterpMode.Smooth => "CIM_CurveAuto",
        _ => "CIM_Linear"
    };
}
