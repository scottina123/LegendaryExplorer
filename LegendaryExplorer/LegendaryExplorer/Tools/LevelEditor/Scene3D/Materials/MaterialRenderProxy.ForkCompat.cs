using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.BinaryConverters.Shaders;

namespace LegendaryExplorer.Tools.LevelEditor.Scene3D;

/// <summary>
/// Fork material API on upstream's <see cref="MaterialRenderProxy"/>: the constructors the fork's VFX/lens-flare/morph code uses, and live
/// parameter editing (<see cref="ILiveMaterialRenderProxy"/>). Shaders still load through upstream's shader map lookup and the parameters feed its
/// uniform expressions.
/// </summary>
public partial class MaterialRenderProxy : ILiveMaterialRenderProxy
{
    /// <summary>The material export this was read from. Null for compiled resources (terrain)</summary>
    public ExportEntry MaterialExport { get; private set; }

    /// <summary>Fork: whether the fork's sRGB pipeline was requested. Upstream samples linear views regardless</summary>
    public bool UseSrgbColorManagement { get; private set; }

    /// <summary>
    /// Fork: a material, optionally starting from another proxy's effective parameters (a live-edited copy). Its shaders load as upstream's do
    /// (queued or on first use)
    /// </summary>
    public MaterialRenderProxy(MeshRenderContext context, ExportEntry export, MaterialRenderProxy parameterSource, bool useSrgbColorManagement = false)
        : this(context, export)
    {
        UseSrgbColorManagement = useSrgbColorManagement;
        if (parameterSource is not null) CopyEffectiveParametersFrom(parameterSource);
    }

    /// <summary>
    /// Fork: as above, for a mesh with a static light-map of <paramref name="lightMapType"/>; its shaders are queued for loading
    /// </summary>
    public MaterialRenderProxy(MeshRenderContext context, ExportEntry export, MaterialRenderProxy parameterSource, bool useSrgbColorManagement,
        ELightMapType lightMapType)
        : this(context, export, parameterSource, useSrgbColorManagement)
    {
        QueueGameShaderLoad(lightMapType);
    }

    /// <summary>
    /// Fork: a material drawn with another vertex factory (particle sprites, beams and trails, mesh emitters, lens flares). Its base pass
    /// shaders for that factory are loaded now, so the caller can check them (<see cref="UnrealVertexShader"/>, <see cref="GameShaderError"/>)
    /// </summary>
    public MaterialRenderProxy(MeshRenderContext context, ExportEntry export, string vertexFactoryType)
        : this(context, export)
    {
        VertexFactoryType = string.IsNullOrWhiteSpace(vertexFactoryType) ? VERTEX_FACTORY_TYPE_NAME : vertexFactoryType;
        LoadBaseShaders();
    }

    /// <summary>
    /// Whether any of its uniform expressions change with time, so frames that draw it can't be reused
    /// </summary>
    public bool HasFrameDependentUniforms => ShaderMap is { } map
        && (map.UniformVertexScalarExpressions ?? []).Concat(map.UniformVertexVectorExpressions ?? [])
            .Concat(map.UniformPixelScalarExpressions ?? []).Concat(map.UniformPixelVectorExpressions ?? [])
            .Concat(map.Uniform2DTextureExpressions ?? []).Concat(map.UniformCubeTextureExpressions ?? [])
            .Any(expression => !expression.IsNotFrameDependent);

    /// <summary>
    /// Fork: writes the base pass parameters of <see cref="UnrealVertexShader"/> and <see cref="UnrealPixelShader"/>, lit by the preview lighting.
    /// For VFX and lens-flare draws, which have no static lighting or light environment
    /// </summary>
    internal void UpdateShaderParams(Span<byte> vertexConstantBuffer, Span<byte> pixelConstantBuffer, MeshRenderContext context, IShaderPrimitive mesh)
        => UpdateShaderParams(vertexConstantBuffer, pixelConstantBuffer, context, mesh, UnrealVertexShader, UnrealPixelShader, staticLighting: null,
            usePreviewLighting: true);

    /// <summary>
    /// Fork: whether every texture the material samples is loaded (the fork skipped human eyelash materials until theirs were). Upstream binds
    /// a white texture for any that isn't, so materials can always draw
    /// </summary>
    public bool HasRequiredTextures(MeshRenderContext context) => true;

    #region Live parameter editing

    /// <summary>Effective scalar parameters: inherited defaults, instance values and preview overrides</summary>
    public IReadOnlyDictionary<string, float> ScalarParameters => ScalarParameterValues;

    /// <summary>Effective vector parameters: inherited defaults, instance values and preview overrides</summary>
    public IReadOnlyDictionary<string, LinearColor> VectorParameters => VectorParameterValues;

    private readonly Dictionary<string, (bool Exists, float Value)> PreviewScalarBaselines = [];
    private readonly Dictionary<string, (bool Exists, LinearColor Value)> PreviewVectorBaselines = [];
    private readonly Dictionary<string, (bool Exists, string Value)> PreviewTextureBaselines = [];

    private void InvalidateUniformParameters() => CachedPixelFrameNumber = CachedVertexFrameNumber = uint.MaxValue;

    public void SetScalarParameter(string parameterName, float value)
    {
        PreviewScalarBaselines.TryAdd(parameterName, ScalarParameterValues.TryGetValue(parameterName, out float baseline) ? (true, baseline) : (false, default));
        ScalarParameterValues[parameterName] = value;
        InvalidateUniformParameters();
    }

    public void SetVectorParameter(string parameterName, LinearColor value)
    {
        PreviewVectorBaselines.TryAdd(parameterName, VectorParameterValues.TryGetValue(parameterName, out LinearColor baseline) ? (true, baseline) : (false, default));
        VectorParameterValues[parameterName] = value;
        InvalidateUniformParameters();
    }

    public void RemoveScalarParameter(string parameterName)
    {
        PreviewScalarBaselines.TryAdd(parameterName, ScalarParameterValues.TryGetValue(parameterName, out float baseline) ? (true, baseline) : (false, default));
        ScalarParameterValues.Remove(parameterName);
        InvalidateUniformParameters();
    }

    public void RemoveVectorParameter(string parameterName)
    {
        PreviewVectorBaselines.TryAdd(parameterName, VectorParameterValues.TryGetValue(parameterName, out LinearColor baseline) ? (true, baseline) : (false, default));
        VectorParameterValues.Remove(parameterName);
        InvalidateUniformParameters();
    }

    /// <summary>
    /// Previews a texture parameter. <paramref name="texture"/> is the loaded texture for <paramref name="texturePath"/>;
    /// null (or an empty path) explicitly clears the parameter so it binds no texture instead of falling back to the cooked default.
    /// </summary>
    public void SetPreviewTextureParameter(string parameterName, string texturePath, PreviewTextureCache.TextureEntry texture)
    {
        if (string.IsNullOrEmpty(parameterName))
        {
            return;
        }
        PreviewTextureBaselines.TryAdd(parameterName, TextureParameterValues.TryGetValue(parameterName, out string baseline) ? (true, baseline) : (false, default));
        if (string.IsNullOrEmpty(texturePath) || texture is null)
        {
            TextureParameterValues[parameterName] = null;
        }
        else
        {
            TextureMap ??= new Dictionary<string, PreviewTextureCache.TextureEntry>(StringComparer.OrdinalIgnoreCase);
            TextureMap[texturePath] = texture;
            TextureParameterValues[parameterName] = texturePath;
        }
        InvalidateUniformParameters();
    }

    /// <summary>Keeps the preview overrides as the material's values (after they've been written to the package)</summary>
    public void CommitPreviewParameterOverrides()
    {
        PreviewScalarBaselines.Clear();
        PreviewVectorBaselines.Clear();
        PreviewTextureBaselines.Clear();
    }

    /// <summary>Puts back the values the preview overrides replaced</summary>
    public void ResetPreviewParameterOverrides()
    {
        foreach ((string name, (bool exists, float value)) in PreviewScalarBaselines)
        {
            if (exists) ScalarParameterValues[name] = value;
            else ScalarParameterValues.Remove(name);
        }
        foreach ((string name, (bool exists, LinearColor value)) in PreviewVectorBaselines)
        {
            if (exists) VectorParameterValues[name] = value;
            else VectorParameterValues.Remove(name);
        }
        foreach ((string name, (bool exists, string value)) in PreviewTextureBaselines)
        {
            if (exists) TextureParameterValues[name] = value;
            else TextureParameterValues.Remove(name);
        }
        CommitPreviewParameterOverrides();
        InvalidateUniformParameters();
    }

    /// <summary>Fork (morph editor): whether the material defines the scalar parameter, ignoring preview overrides</summary>
    internal bool DefinesScalarParameter(string name) => PreviewScalarBaselines.TryGetValue(name, out var baseline)
        ? baseline.Exists : ScalarParameterValues.ContainsKey(name);

    /// <summary>Fork (morph editor): whether the material defines the vector parameter, ignoring preview overrides</summary>
    internal bool DefinesVectorParameter(string name) => PreviewVectorBaselines.TryGetValue(name, out var baseline)
        ? baseline.Exists : VectorParameterValues.ContainsKey(name);

    /// <summary>
    /// Fork (morph editor): whether the material defines the texture parameter, ignoring preview overrides. A material instance's
    /// TextureParameterValues entry counts even when it sets no texture
    /// </summary>
    internal bool DefinesTextureParameter(string name) =>
        (PreviewTextureBaselines.TryGetValue(name, out var baseline) ? baseline.Exists : TextureParameterValues.ContainsKey(name))
        || DeclaredTextureParameters.Contains(name);

    private HashSet<string> declaredTextureParameters;

    //the TextureParameterValues names of the material instance and its parents
    private HashSet<string> DeclaredTextureParameters
    {
        get
        {
            if (declaredTextureParameters is not null) return declaredTextureParameters;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visited = new HashSet<ExportEntry>();
            ExportEntry material = MaterialExport;
            while (material is not null && visited.Add(material) && material.IsA("MaterialInstance"))
            {
                var props = material.GetProperties();
                if (props.GetProp<LegendaryExplorerCore.Unreal.ArrayProperty<LegendaryExplorerCore.Unreal.StructProperty>>("TextureParameterValues") is { } textureValues)
                {
                    foreach (var textureValue in textureValues)
                    {
                        if (textureValue.GetProp<LegendaryExplorerCore.Unreal.NameProperty>("ParameterName") is { } parameterName)
                        {
                            names.Add(parameterName.Value.Instanced);
                        }
                    }
                }
                material = props.GetProp<LegendaryExplorerCore.Unreal.ObjectProperty>("Parent") is { } parent
                    ? parent.ResolveToExport(material.FileRef, Context.PackageCache)
                    : null;
            }
            return declaredTextureParameters = names;
        }
    }

    internal void CopyEffectiveParametersFrom(MaterialRenderProxy source)
    {
        foreach ((string name, float value) in source.ScalarParameterValues) ScalarParameterValues[name] = value;
        foreach ((string name, LinearColor value) in source.VectorParameterValues) VectorParameterValues[name] = value;
        foreach ((string name, string value) in source.TextureParameterValues) TextureParameterValues[name] = value;
        if (source.TextureMap is not null)
        {
            TextureMap ??= new Dictionary<string, PreviewTextureCache.TextureEntry>(StringComparer.OrdinalIgnoreCase);
            foreach ((string path, PreviewTextureCache.TextureEntry texture) in source.TextureMap) TextureMap.TryAdd(path, texture);
        }
        InvalidateUniformParameters();
    }

    /// <summary>
    /// Fork (VFX mesh emitters): sets the per-particle uniform vector parameters that UE3's mesh-emitter material
    /// expressions (<c>MaterialExpressionMeshEmitterVertexColor</c>, <c>MaterialExpressionMeshEmitterDynamicParameter</c>,
    /// and <c>MaterialExpressionMeshSubUV</c>/<c>Blend</c>) read during rendering.
    /// </summary>
    internal void SetMeshEmitterParameters(Vector4 particleColor, Vector4 dynamicParameter,
        Vector4? subUvScale = null, Vector4? subUvOffset0 = null, Vector4? subUvOffset1 = null)
    {
        VectorParameterValues["MeshEmitterVertexColor"] = new LinearColor(particleColor.X, particleColor.Y, particleColor.Z, particleColor.W);
        VectorParameterValues["MeshEmitterDynamicParameter"] = new LinearColor(dynamicParameter.X, dynamicParameter.Y, dynamicParameter.Z, dynamicParameter.W);
        if (subUvScale is { } scale)
        {
            VectorParameterValues["TextureScaleParameter"] = new LinearColor(scale.X, scale.Y, scale.Z, scale.W);
        }
        if (subUvOffset0 is { } offset0)
        {
            VectorParameterValues["TextureOffsetParameter"] = new LinearColor(offset0.X, offset0.Y, offset0.Z, offset0.W);
        }
        if (subUvOffset1 is { } offset1)
        {
            VectorParameterValues["TextureOffset1Parameter"] = new LinearColor(offset1.X, offset1.Y, offset1.Z, offset1.W);
        }
        InvalidateUniformParameters();
    }

    #endregion
}
