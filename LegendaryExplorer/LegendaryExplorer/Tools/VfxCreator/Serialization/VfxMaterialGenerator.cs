using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.MaterialEditor;
using LegendaryExplorer.Tools.MaterialShaderCompilation;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Shaders;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Material = LegendaryExplorerCore.Unreal.BinaryConverters.Material;

namespace LegendaryExplorer.Tools.VfxCreator.Serialization;

/// <param name="GeneratedFrom">The emitter settings the material was generated from. Null for an existing material or an instance of one</param>
public sealed record VfxMaterialBuildOutcome(IEntry MaterialEntry, bool ShadersCompiled, string DiagnosticNote, VfxEmitterDocument GeneratedFrom = null);

/// <summary>Asks for a copy of an emitter's existing material that draws another texture.</summary>
/// <param name="ChooseName">Gives the name to save the copy under, from the original's name.</param>
/// <param name="BakeAlpha">Gives the new texture an alpha channel, if the original material read its opacity from elsewhere.</param>
public sealed record VfxMaterialTextureReplacement(Func<string, string> ChooseName, Action<VfxOpacitySource> BakeAlpha);

/// <summary>
/// Generates native UE3 particle <c>Material</c> and <c>MaterialInstanceConstant</c> exports from VFX Creator
/// material assignments, including expression graphs, particle usage flags, and LE1/LE2/LE3 shader compilation.
/// </summary>
public static class VfxMaterialGenerator
{
    public static async Task<VfxMaterialBuildOutcome> CreateOrResolveMaterialAsync(
        IMEPackage package,
        VfxEmitterDocument emitter,
        IEntry materialsParent,
        IEntry diffuseTexture,
        IEntry normalTexture,
        IEntry distortionTexture,
        bool compileShaders = true,
        CancellationToken cancellationToken = default,
        VfxMaterialTextureReplacement replacement = null)
    {
        VfxMaterialAssignment mat = emitter.Material;

        // 1. Existing material directly assigned
        if (mat.SourceKind == VfxMaterialSourceKind.ExistingPackageMaterial && !string.IsNullOrWhiteSpace(mat.ExistingMaterialPath))
        {
            IEntry existing = package.FindEntry(mat.ExistingMaterialPath);
            if (existing is not null && replacement is not null && diffuseTexture is not null)
            {
                string copyName = replacement.ChooseName(mat.MaterialName);
                if (VfxMaterialReader.FindTextureParameter(existing) is { } parameter)
                {
                    return new VfxMaterialBuildOutcome(CreateInstanceWithTexture(package, existing, materialsParent, copyName, parameter, diffuseTexture), true, null);
                }

                // The texture is built into the material, so only another material can draw a different one
                replacement.BakeAlpha(mat.OpacitySource);
                VfxEmitterDocument copy = emitter.Clone();
                copy.Material.SourceKind = VfxMaterialSourceKind.GeneratedPreset;
                copy.Material.MaterialName = copyName;
                // A loaded effect's colors already hold these
                copy.EmissiveIntensity = copy.Opacity = 1f;
                VfxMaterialBuildOutcome outcome = await CreateOrResolveMaterialAsync(
                    package, copy, materialsParent, diffuseTexture, normalTexture, distortionTexture, compileShaders, cancellationToken);
                return outcome with
                {
                    DiagnosticNote = string.Join(" ", new[]
                    {
                        $"{emitter.Name}: {existing.ObjectName.Instanced} can't be given another texture, so {copyName} was made instead with the same blend mode and lighting. Anything else the original material does isn't in it.",
                        outcome.DiagnosticNote
                    }.Where(n => n is not null))
                };
            }
            if (existing is not null)
            {
                if (existing is ExportEntry existingExp && existingExp.ClassName == "Material")
                {
                    if (existingExp.GetBinaryData<Material>()?.SM3MaterialResource?.UniformExpressionTextures is { Length: > 0 } texRefs)
                    {
                        foreach (int tIdx in texRefs)
                        {
                            if (package.TryGetUExport(tIdx, out ExportEntry texExp))
                            {
                                Textures.ProceduralTextureEngine.RepairInvalidTextureMetadata(texExp);
                            }
                        }
                    }

                    if (compileShaders && package.Game.IsLEGame() && ShaderCacheManipulator.IsMaterialBroken(existingExp))
                    {
                        return await CompileAndInstallMaterialShadersAsync(package, existingExp, cancellationToken);
                    }
                }
                return new VfxMaterialBuildOutcome(existing, true, null);
            }
        }

        // 2. MaterialInstanceConstant referencing an existing parent material
        if (mat.SourceKind == VfxMaterialSourceKind.MaterialInstance && !string.IsNullOrWhiteSpace(mat.ParentMaterialPath))
        {
            IEntry parentMat = package.FindEntry(mat.ParentMaterialPath);
            if (parentMat is not null)
            {
                ExportEntry mic = CreateMaterialInstanceConstant(package, mat, materialsParent, parentMat, diffuseTexture, normalTexture);
                return new VfxMaterialBuildOutcome(mic, true, null);
            }
        }

        // 3. Generated native particle Material with expression graph (+ LE shader compilation)
        ExportEntry matExport = CreateParticleMaterialExport(
            package, emitter, materialsParent, diffuseTexture, normalTexture, distortionTexture);

        if (!compileShaders || !package.Game.IsLEGame())
        {
            string note = package.Game.IsLEGame()
                ? null
                : $"Generated material export {matExport.ObjectName.Instanced} for {package.Game}. For OT/UDK games, assign or instance an existing compiled particle material for in-game shader rendering.";
            return new VfxMaterialBuildOutcome(matExport, false, note, emitter);
        }

        return await CompileAndInstallMaterialShadersAsync(package, matExport, cancellationToken);
    }

    private static async Task<VfxMaterialBuildOutcome> CompileAndInstallMaterialShadersAsync(
        IMEPackage package,
        ExportEntry matExport,
        CancellationToken cancellationToken)
    {
        string shaderDir = MaterialShaderBuilds.FindShaderDirectory(package.Game);
        if (string.IsNullOrWhiteSpace(shaderDir) || !Directory.Exists(shaderDir))
        {
            return new VfxMaterialBuildOutcome(
                matExport,
                false,
                $"Material {matExport.ObjectName.Instanced} created with full expression graph, but {package.Game} shader sources were not found (set game path in LEX Settings to auto-compile shaders).");
        }

        try
        {
            var compilerService = new MaterialShaderCompilationService(
                new MaterialShaderCompilationOptions { Enabled = true },
                new LE3MaterialShaderCompilerBackend());

            var snapshot = LE3ShaderSourceSnapshot.FromDirectory(shaderDir, 1252);
            var resourceContext = matExport.GetBinaryData<Material>()?.SM3MaterialResource ?? MaterialResource.Create();
            var request = new MaterialShaderCompileRequest
            {
                Material = matExport,
                Resource = resourceContext,
                ResourceId = Guid.NewGuid(),
                FriendlyName = matExport.MemoryFullPath,
                SourceProvider = () => snapshot,
                GetTextureMetadata = entry => ReadTextureMetadata(entry)
            };

            MaterialShaderCompileResult compileResult = await compilerService.CompileMaterialAsync(request, cancellationToken: cancellationToken);
            if (compileResult.Outcome == MaterialShaderCompileOutcome.SucceededFragment && compileResult.Fragment is { Success: true, IsCompleteShaderSet: true })
            {
                new LE3MaterialShaderInstaller().Install(compileResult, package);
                return new VfxMaterialBuildOutcome(matExport, true, null);
            }

            string err = compileResult.Errors.FirstOrDefault() ?? compileResult.Exception?.Message ?? compileResult.Outcome.ToString();
            return new VfxMaterialBuildOutcome(
                matExport,
                false,
                $"Material {matExport.ObjectName.Instanced} created, but shader compilation did not complete ({err}). You can open it in Material Editor to inspect or recompile.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new VfxMaterialBuildOutcome(
                matExport,
                false,
                $"Material {matExport.ObjectName.Instanced} created, shader compilation skipped: {ex.Message}");
        }
    }

    public static ExportEntry CreateMaterialInstanceConstant(
        IMEPackage package,
        VfxMaterialAssignment mat,
        IEntry parentGroup,
        IEntry parentMaterial,
        IEntry diffuseTexture,
        IEntry normalTexture)
    {
        string name = SanitizeAssetName(mat.MaterialName, "MI_VFX_Particle");
        ExportEntry mic = package.Exports.FirstOrDefault(e =>
            e.IsA("MaterialInstanceConstant") &&
            e.Parent == parentGroup &&
            string.Equals(e.ObjectName.Instanced, name, StringComparison.OrdinalIgnoreCase));

        mic ??= package.CreateExport(NameReference.FromInstancedString(name), "MaterialInstanceConstant", parentGroup, indexed: false);
        mic.ObjectFlags |= UnrealFlags.EObjectFlags.Public | UnrealFlags.EObjectFlags.Standalone;

        PropertyCollection props = mic.GetProperties();
        props.AddOrReplaceProp(new ObjectProperty(parentMaterial.UIndex, "Parent"));

        var scalars = new ArrayProperty<StructProperty>("ScalarParameterValues");
        scalars.Add(MakeScalarParam(package.Game, "EmissiveIntensity", mat.EmissiveIntensity));
        scalars.Add(MakeScalarParam(package.Game, "OpacityScale", mat.OpacityScale));
        if (mat.DistortionStrength > 0.001f)
        {
            scalars.Add(MakeScalarParam(package.Game, "DistortionStrength", mat.DistortionStrength));
        }
        foreach (VfxMaterialParameterEntry p in mat.Parameters.Where(p => !p.IsVector && !string.IsNullOrWhiteSpace(p.Name)))
        {
            scalars.Add(MakeScalarParam(package.Game, p.Name, p.ScalarValue));
        }
        props.AddOrReplaceProp(scalars);

        var vectors = new ArrayProperty<StructProperty>("VectorParameterValues");
        foreach (VfxMaterialParameterEntry p in mat.Parameters.Where(p => p.IsVector && !string.IsNullOrWhiteSpace(p.Name)))
        {
            vectors.Add(MakeVectorParam(package.Game, p.Name, p.R, p.G, p.B, p.A));
        }
        if (vectors.Count > 0)
        {
            props.AddOrReplaceProp(vectors);
        }

        var textures = new ArrayProperty<StructProperty>("TextureParameterValues");
        if (diffuseTexture is not null)
        {
            textures.Add(MakeTextureParam(package.Game, "DiffuseTexture", diffuseTexture.UIndex));
        }
        if (normalTexture is not null)
        {
            textures.Add(MakeTextureParam(package.Game, "NormalTexture", normalTexture.UIndex));
        }
        if (textures.Count > 0)
        {
            props.AddOrReplaceProp(textures);
        }

        mic.WriteProperties(props);
        return mic;
    }

    /// <summary>A MaterialInstanceConstant that's the same as <paramref name="original"/> except for one texture.</summary>
    private static ExportEntry CreateInstanceWithTexture(IMEPackage package, IEntry original, IEntry parentGroup, string name, NameReference parameter, IEntry texture)
    {
        // An instance with its own shaders has to be the parent: its copy couldn't find them
        PropertyCollection props = original is ExportEntry { ClassName: "MaterialInstanceConstant" } instance
                                   && instance.GetProperty<BoolProperty>("bHasStaticPermutationResource")?.Value != true
            ? instance.GetProperties()
            : [new ObjectProperty(original.UIndex, "Parent")];

        ExportEntry mic = package.Exports.FirstOrDefault(e => e.ClassName == "MaterialInstanceConstant" && e.Parent == parentGroup
            && string.Equals(e.ObjectName.Instanced, name, StringComparison.OrdinalIgnoreCase));
        mic ??= package.CreateExport(NameReference.FromInstancedString(name), "MaterialInstanceConstant", parentGroup, indexed: false);
        mic.ObjectFlags |= UnrealFlags.EObjectFlags.Public | UnrealFlags.EObjectFlags.Standalone;

        ArrayProperty<StructProperty> textures = props.GetProp<ArrayProperty<StructProperty>>("TextureParameterValues") ?? new ArrayProperty<StructProperty>("TextureParameterValues");
        if (textures.FirstOrDefault(t => t.GetProp<NameProperty>("ParameterName")?.Value == parameter) is { } value)
        {
            value.Properties.AddOrReplaceProp(new ObjectProperty(texture.UIndex, "ParameterValue"));
        }
        else
        {
            textures.Add(MakeTextureParam(package.Game, parameter.Instanced, texture.UIndex));
        }
        props.AddOrReplaceProp(textures);
        mic.WriteProperties(props);
        return mic;
    }

    public static ExportEntry CreateParticleMaterialExport(
        IMEPackage package,
        VfxEmitterDocument emitter,
        IEntry parentGroup,
        IEntry diffuseTexture,
        IEntry normalTexture,
        IEntry distortionTexture)
    {
        VfxMaterialAssignment mat = emitter.Material;
        string name = SanitizeAssetName(mat.MaterialName, $"M_VFX_{emitter.Name}");

        ExportEntry matExport = package.Exports.FirstOrDefault(e =>
            e.ClassName == "Material" &&
            e.Parent == parentGroup &&
            string.Equals(e.ObjectName.Instanced, name, StringComparison.OrdinalIgnoreCase));

        matExport ??= package.CreateExport(NameReference.FromInstancedString(name), "Material", parentGroup, indexed: false);
        matExport.ObjectFlags |= UnrealFlags.EObjectFlags.Public | UnrealFlags.EObjectFlags.Standalone;

        MEGame game = package.Game;
        var expressions = new List<ExportEntry>();

        bool isSubUV = emitter.SubImagesHorizontal > 1 || emitter.SubImagesVertical > 1 || emitter.RenderMode == VfxCreatorRenderMode.SubUV;

        // 1. Primary Texture Sampler (ParticleSubUV or TextureSampleParameter2D)
        ExportEntry texExpr = null;
        if (diffuseTexture is not null)
        {
            string texClass = isSubUV ? "MaterialExpressionParticleSubUV" : "MaterialExpressionTextureSampleParameter2D";
            texExpr = CreateExpression(package, matExport, texClass, -520, -120);
            var texProps = new PropertyCollection
            {
                new ObjectProperty(diffuseTexture.UIndex, "Texture")
            };
            if (!isSubUV)
            {
                texProps.Add(new NameProperty("DiffuseTexture", "ParameterName"));
                texProps.Add(CommonStructs.GuidProp(Guid.NewGuid(), "ExpressionGUID"));
            }
            texProps.Add(new IntProperty(-520, "MaterialExpressionEditorX"));
            texProps.Add(new IntProperty(-120, "MaterialExpressionEditorY"));
            texExpr.WriteProperties(texProps);
            expressions.Add(texExpr);
        }

        // 2. Vertex Color (receives Particle Color + Alpha from Cascade)
        ExportEntry vcExpr = CreateExpression(package, matExport, "MaterialExpressionVertexColor", -520, 120);
        vcExpr.WriteProperties(new PropertyCollection
        {
            new IntProperty(-520, "MaterialExpressionEditorX"),
            new IntProperty(120, "MaterialExpressionEditorY")
        });
        expressions.Add(vcExpr);

        // 3. EmissiveIntensity scalar parameter
        ExportEntry emissiveParam = CreateExpression(package, matExport, "MaterialExpressionScalarParameter", -520, 260);
        emissiveParam.WriteProperties(new PropertyCollection
        {
            new NameProperty("EmissiveIntensity", "ParameterName"),
            new FloatProperty(Math.Max(0.01f, mat.EmissiveIntensity * emitter.EmissiveIntensity), "DefaultValue"),
            CommonStructs.GuidProp(Guid.NewGuid(), "ExpressionGUID"),
            new IntProperty(-520, "MaterialExpressionEditorX"),
            new IntProperty(260, "MaterialExpressionEditorY")
        });
        expressions.Add(emissiveParam);

        // 4. Multiply Texture.RGB * VertexColor.RGB
        ExportEntry colorSource = vcExpr;
        if (texExpr is not null)
        {
            ExportEntry mulColor = CreateExpression(package, matExport, "MaterialExpressionMultiply", -280, -60);
            mulColor.WriteProperties(new PropertyCollection
            {
                MakeExpressionInput("ExpressionInput", "A", texExpr.UIndex, 0, 0, game),
                MakeExpressionInput("ExpressionInput", "B", vcExpr.UIndex, 0, 0, game),
                new IntProperty(-280, "MaterialExpressionEditorX"),
                new IntProperty(-60, "MaterialExpressionEditorY")
            });
            expressions.Add(mulColor);
            colorSource = mulColor;
        }

        // 5. Multiply Color * EmissiveIntensity
        ExportEntry mulEmissive = CreateExpression(package, matExport, "MaterialExpressionMultiply", -120, 20);
        mulEmissive.WriteProperties(new PropertyCollection
        {
            MakeExpressionInput("ExpressionInput", "A", colorSource.UIndex, 0, 0, game),
            MakeExpressionInput("ExpressionInput", "B", emissiveParam.UIndex, 0, 0, game),
            new IntProperty(-120, "MaterialExpressionEditorX"),
            new IntProperty(20, "MaterialExpressionEditorY")
        });
        expressions.Add(mulEmissive);

        // 6. Opacity chain: Texture.A * VertexColor.A * OpacityScale
        ExportEntry opacityParam = CreateExpression(package, matExport, "MaterialExpressionScalarParameter", -520, 380);
        opacityParam.WriteProperties(new PropertyCollection
        {
            new NameProperty("OpacityScale", "ParameterName"),
            new FloatProperty(Math.Clamp(mat.OpacityScale * emitter.Opacity, 0f, 4f), "DefaultValue"),
            CommonStructs.GuidProp(Guid.NewGuid(), "ExpressionGUID"),
            new IntProperty(-520, "MaterialExpressionEditorX"),
            new IntProperty(380, "MaterialExpressionEditorY")
        });
        expressions.Add(opacityParam);

        ExportEntry alphaBase = vcExpr;
        int alphaBaseMask = 8; // MaskA
        if (texExpr is not null)
        {
            ExportEntry mulAlpha = CreateExpression(package, matExport, "MaterialExpressionMultiply", -280, 180);
            mulAlpha.WriteProperties(new PropertyCollection
            {
                MakeExpressionInput("ExpressionInput", "A", texExpr.UIndex, 4, 8, game), // Alpha output / MaskA
                MakeExpressionInput("ExpressionInput", "B", vcExpr.UIndex, 4, 8, game),
                new IntProperty(-280, "MaterialExpressionEditorX"),
                new IntProperty(180, "MaterialExpressionEditorY")
            });
            expressions.Add(mulAlpha);
            alphaBase = mulAlpha;
            alphaBaseMask = 0;
        }

        ExportEntry mulOpacityScale = CreateExpression(package, matExport, "MaterialExpressionMultiply", -120, 220);
        mulOpacityScale.WriteProperties(new PropertyCollection
        {
            MakeExpressionInput("ExpressionInput", "A", alphaBase.UIndex, alphaBaseMask != 0 ? 4 : 0, alphaBaseMask, game),
            MakeExpressionInput("ExpressionInput", "B", opacityParam.UIndex, 0, 0, game),
            new IntProperty(-120, "MaterialExpressionEditorX"),
            new IntProperty(220, "MaterialExpressionEditorY")
        });
        expressions.Add(mulOpacityScale);

        // 7. Optional Normal Map
        ExportEntry normalExpr = null;
        if (normalTexture is not null)
        {
            normalExpr = CreateExpression(package, matExport, "MaterialExpressionTextureSampleParameter2D", -320, 440);
            normalExpr.WriteProperties(new PropertyCollection
            {
                new ObjectProperty(normalTexture.UIndex, "Texture"),
                new NameProperty("NormalTexture", "ParameterName"),
                CommonStructs.GuidProp(Guid.NewGuid(), "ExpressionGUID"),
                new IntProperty(-320, "MaterialExpressionEditorX"),
                new IntProperty(440, "MaterialExpressionEditorY")
            });
            expressions.Add(normalExpr);
        }

        // 8. Optional Distortion chain
        ExportEntry distortionOutput = null;
        if (mat.DistortionStrength > 0.001f && (distortionTexture ?? normalTexture ?? diffuseTexture) is { } distTex)
        {
            ExportEntry distSample = CreateExpression(package, matExport, "MaterialExpressionTextureSampleParameter2D", -380, 560);
            distSample.WriteProperties(new PropertyCollection
            {
                new ObjectProperty(distTex.UIndex, "Texture"),
                new NameProperty("DistortionTexture", "ParameterName"),
                CommonStructs.GuidProp(Guid.NewGuid(), "ExpressionGUID"),
                new IntProperty(-380, "MaterialExpressionEditorX"),
                new IntProperty(560, "MaterialExpressionEditorY")
            });
            expressions.Add(distSample);

            ExportEntry distScalar = CreateExpression(package, matExport, "MaterialExpressionScalarParameter", -380, 680);
            distScalar.WriteProperties(new PropertyCollection
            {
                new NameProperty("DistortionStrength", "ParameterName"),
                new FloatProperty(mat.DistortionStrength, "DefaultValue"),
                CommonStructs.GuidProp(Guid.NewGuid(), "ExpressionGUID"),
                new IntProperty(-380, "MaterialExpressionEditorX"),
                new IntProperty(680, "MaterialExpressionEditorY")
            });
            expressions.Add(distScalar);

            distortionOutput = CreateExpression(package, matExport, "MaterialExpressionMultiply", -160, 600);
            distortionOutput.WriteProperties(new PropertyCollection
            {
                MakeExpressionInput("ExpressionInput", "A", distSample.UIndex, 0, 0, game),
                MakeExpressionInput("ExpressionInput", "B", distScalar.UIndex, 0, 0, game),
                new IntProperty(-160, "MaterialExpressionEditorX"),
                new IntProperty(600, "MaterialExpressionEditorY")
            });
            expressions.Add(distortionOutput);
        }

        // Assemble Material root properties
        var props = new PropertyCollection
        {
            new EnumProperty(ToUnrealBlendMode(mat.BlendMode, game), "EBlendMode", game, "BlendMode"),
            new EnumProperty(mat.IsUnlit ? "MLM_Unlit" : "MLM_Phong", "EMaterialLightingModel", game, "LightingModel"),
            new BoolProperty(mat.TwoSided, "TwoSided"),
            new BoolProperty(true, "bUsedWithParticleSprites")
        };

        if (isSubUV)
        {
            props.Add(new BoolProperty(true, "bUsedWithParticleSubUV"));
        }
        if (emitter.RenderMode is VfxCreatorRenderMode.Beam or VfxCreatorRenderMode.Ribbon or VfxCreatorRenderMode.Trail)
        {
            props.Add(new BoolProperty(true, "bUsedWithBeamTrails"));
        }
        if (emitter.RenderMode == VfxCreatorRenderMode.Mesh)
        {
            props.Add(new BoolProperty(true, "bUsedWithInstancedMeshParticles"));
        }
        if (mat.BlendMode == VfxBlendMode.Masked)
        {
            props.Add(new FloatProperty(mat.OpacityMaskClipValue, "OpacityMaskClipValue"));
        }
        if (emitter.DisableDepthTest)
        {
            props.Add(new BoolProperty(true, "bDisableDepthTest"));
        }

        // Connect Material inputs
        if (mat.IsUnlit)
        {
            props.Add(MakeExpressionInput("ColorMaterialInput", "EmissiveColor", mulEmissive.UIndex, 0, 0, game));
        }
        else
        {
            props.Add(MakeExpressionInput("ColorMaterialInput", "DiffuseColor", colorSource.UIndex, 0, 0, game));
            props.Add(MakeExpressionInput("ColorMaterialInput", "EmissiveColor", mulEmissive.UIndex, 0, 0, game));
        }

        if (mat.BlendMode == VfxBlendMode.Masked)
        {
            props.Add(MakeExpressionInput("ScalarMaterialInput", "OpacityMask", mulOpacityScale.UIndex, 0, 0, game));
        }
        else if (mat.BlendMode != VfxBlendMode.Opaque)
        {
            props.Add(MakeExpressionInput("ScalarMaterialInput", "Opacity", mulOpacityScale.UIndex, 0, 0, game));
        }

        if (normalExpr is not null)
        {
            props.Add(MakeExpressionInput("VectorMaterialInput", "Normal", normalExpr.UIndex, 0, 0, game));
        }
        if (distortionOutput is not null)
        {
            props.Add(MakeExpressionInput("Vector2MaterialInput", "Distortion", distortionOutput.UIndex, 0, 0, game));
        }

        var exprArray = new ArrayProperty<ObjectProperty>("Expressions");
        foreach (ExportEntry expr in expressions)
        {
            exprArray.Add(new ObjectProperty(expr.UIndex));
        }
        props.Add(exprArray);

        int[] uniformTextures = new[] { diffuseTexture, normalTexture, distortionTexture }
            .Where(t => t is not null)
            .Select(t => t.UIndex)
            .Distinct()
            .ToArray();

        Material matBin = Material.Create();
        matBin.SM3MaterialResource.ID = Guid.NewGuid();
        matBin.SM3MaterialResource.UniformExpressionTextures = uniformTextures;
        matExport.WritePropertiesAndBinary(props, matBin);
        return matExport;
    }

    private static ExportEntry CreateExpression(IMEPackage package, ExportEntry material, string className, int x, int y)
    {
        ExportEntry expr = package.CreateExport(NameReference.FromInstancedString(className), className, material, indexed: true);
        expr.ObjectFlags |= UnrealFlags.EObjectFlags.Transactional;
        return expr;
    }

    private static StructProperty MakeExpressionInput(string structType, string propName, int expressionUIndex, int outputIndex, int mask, MEGame game)
    {
        var fields = new PropertyCollection
        {
            new ObjectProperty(expressionUIndex, "Expression"),
            new IntProperty(outputIndex, "OutputIndex"),
            new IntProperty(mask != 0 ? 1 : 0, "Mask"),
            new IntProperty((mask & 1) != 0 ? 1 : 0, "MaskR"),
            new IntProperty((mask & 2) != 0 ? 1 : 0, "MaskG"),
            new IntProperty((mask & 4) != 0 ? 1 : 0, "MaskB"),
            new IntProperty((mask & 8) != 0 ? 1 : 0, "MaskA")
        };
        return new StructProperty(structType, fields, propName, GlobalUnrealObjectInfo.IsImmutable(structType, game));
    }

    private static StructProperty MakeScalarParam(MEGame game, string paramName, float value)
    {
        var fields = new PropertyCollection
        {
            new NameProperty(paramName, "ParameterName"),
            new FloatProperty(value, "ParameterValue"),
            CommonStructs.GuidProp(Guid.NewGuid(), "ExpressionGUID")
        };
        return new StructProperty("ScalarParameterValue", fields, isImmutable: GlobalUnrealObjectInfo.IsImmutable("ScalarParameterValue", game));
    }

    private static StructProperty MakeVectorParam(MEGame game, string paramName, float r, float g, float b, float a)
    {
        var fields = new PropertyCollection
        {
            new NameProperty(paramName, "ParameterName"),
            CommonStructs.LinearColorProp(r, g, b, a, "ParameterValue"),
            CommonStructs.GuidProp(Guid.NewGuid(), "ExpressionGUID")
        };
        return new StructProperty("VectorParameterValue", fields, isImmutable: GlobalUnrealObjectInfo.IsImmutable("VectorParameterValue", game));
    }

    private static StructProperty MakeTextureParam(MEGame game, string paramName, int textureUIndex)
    {
        var fields = new PropertyCollection
        {
            new NameProperty(NameReference.FromInstancedString(paramName), "ParameterName"),
            new ObjectProperty(textureUIndex, "ParameterValue"),
            CommonStructs.GuidProp(Guid.NewGuid(), "ExpressionGUID")
        };
        return new StructProperty("TextureParameterValue", fields, isImmutable: GlobalUnrealObjectInfo.IsImmutable("TextureParameterValue", game));
    }

    internal static MaterialShaderCompiler.TextureCompilationMetadata ReadTextureMetadata(IEntry entry)
    {
        if (entry is ExportEntry export)
        {
            var props = export.GetProperties();
            string format = props.GetProp<EnumProperty>("Format")?.Value.Name ?? "PF_DXT5";
            string compression = props.GetProp<EnumProperty>("CompressionSettings")?.Value.Name ?? "TC_Default";
            return new MaterialShaderCompiler.TextureCompilationMetadata(
                MaterialShaderCompiler.TextureDimension.Texture2D,
                compression,
                format: format);
        }
        return new MaterialShaderCompiler.TextureCompilationMetadata(
            MaterialShaderCompiler.TextureDimension.Texture2D,
            "TC_Default",
            format: "PF_DXT5");
    }

    /// <summary>
    /// The EBlendMode value for <paramref name="mode"/>. Modes the game's enum doesn't have are replaced by the nearest one it
    /// has: the game loads an unknown enum name as an out-of-range byte rather than reporting it.
    /// </summary>
    public static string ToUnrealBlendMode(VfxBlendMode mode, MEGame game) => mode switch
    {
        VfxBlendMode.Opaque => "BLEND_Opaque",
        VfxBlendMode.Masked => "BLEND_Masked",
        VfxBlendMode.Additive => "BLEND_Additive",
        VfxBlendMode.Modulate => "BLEND_Modulate",
        // UDK only. It brightens the background (Dest + Source * Dest), so Additive is the nearest
        VfxBlendMode.ModulateAndAdd => game == MEGame.UDK ? "BLEND_ModulateAndAdd" : "BLEND_Additive",
        VfxBlendMode.SoftMasked => game is MEGame.ME1 or MEGame.ME2 ? "BLEND_Masked" : "BLEND_SoftMasked",
        VfxBlendMode.AlphaComposite => game == MEGame.ME1 ? "BLEND_Translucent" : "BLEND_AlphaComposite",
        _ => "BLEND_Translucent"
    };

    public static string SanitizeAssetName(string raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        string cleaned = new string(raw.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        return string.IsNullOrEmpty(cleaned) ? fallback : cleaned;
    }
}
