using System;
using System.Collections.Generic;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

// Mesh texture rows refer to slots in a material export, not offsets in the mesh binary.
internal sealed class MaterialTextureReference
{
    private readonly string collectionName;
    private readonly int index;
    private bool hasCachedIndex;
    private int cachedIndex;
    private int cachedDataLength;
    private ulong cachedDataFingerprint;

    public MaterialTextureReference(ExportEntry material, string collectionName, int index, string label)
    {
        Material = material;
        this.collectionName = collectionName;
        this.index = index;
        Label = label;
    }

    internal MaterialTextureReference(ExportEntry material, string collectionName, int index, string label, int initialValue, int dataLength, ulong dataFingerprint)
        : this(material, collectionName, index, label)
    {
        hasCachedIndex = true;
        cachedIndex = initialValue;
        cachedDataLength = dataLength;
        cachedDataFingerprint = dataFingerprint;
    }

    public ExportEntry Material { get; }
    public string Label { get; }

    private static ulong ComputeFingerprint(ReadOnlySpan<byte> data)
    {
        int mid = data.Length / 2;
        var h1 = new HashCode();
        h1.AddBytes(data[..mid]);
        var h2 = new HashCode();
        h2.AddBytes(data[mid..]);
        return ((ulong)(uint)h1.ToHashCode() << 32) | (uint)h2.ToHashCode();
    }

    public int ReadIndex()
    {
        if (Material is null)
            return 0;

        var data = Material.DataReadOnly;
        int len = data.Length;
        ulong fp = ComputeFingerprint(data);
        if (hasCachedIndex && cachedDataLength == len && cachedDataFingerprint == fp)
        {
            return cachedIndex;
        }

        int value = ReadIndexUncached();
        cachedIndex = value;
        cachedDataLength = len;
        cachedDataFingerprint = fp;
        hasCachedIndex = true;
        return value;
    }

    private int ReadIndexUncached()
    {
        if (index < 0)
            return 0;

        switch (collectionName)
        {
            case "TextureParameterValues":
                var parameters = Material.GetProperty<ArrayProperty<StructProperty>>(collectionName);
                if (parameters is null || index >= parameters.Count)
                    return 0;
                return parameters[index].GetProp<ObjectProperty>("ParameterValue")?.Value ?? 0;
            case "ReferencedTextures":
                var references = Material.GetProperty<ArrayProperty<ObjectProperty>>(collectionName);
                if (references is null || index >= references.Count)
                    return 0;
                return references[index].Value;
            default:
                if (Material.IsDefaultObject || Material.propsEnd() >= Material.DataSize)
                    return 0;
                var textures = ObjectBinary.From<Material>(Material)?.SM3MaterialResource?.UniformExpressionTextures;
                if (textures is null || index >= textures.Length)
                    return 0;
                return textures[index];
        }
    }

    public void WriteIndex(int value)
    {
        if (Material is null)
            throw new InvalidOperationException("Material export is no longer available.");
        if (value != 0 && Material.FileRef.GetEntry(value)?.IsA("Texture") != true)
            throw new ArgumentException("Select a texture from this package, or 0 for None.");

        int oldValue = ReadIndex();
        if (value == oldValue)
            return;

        switch (collectionName)
        {
            case "TextureParameterValues":
                var parameters = Material.GetProperty<ArrayProperty<StructProperty>>(collectionName);
                if (parameters is null || index < 0 || index >= parameters.Count
                    || parameters[index].GetProp<ObjectProperty>("ParameterValue") is not { } paramProp)
                    throw new InvalidOperationException("The texture parameter slot no longer exists in this material.");
                paramProp.Value = value;
                Material.WriteProperty(parameters);
                break;
            case "ReferencedTextures":
                var textures = Material.GetProperty<ArrayProperty<ObjectProperty>>(collectionName);
                if (textures is null || index < 0 || index >= textures.Count)
                    throw new InvalidOperationException("The referenced texture slot no longer exists in this material.");
                textures[index].Value = value;
                Material.WriteProperty(textures);
                break;
            default:
                if (Material.IsDefaultObject || Material.propsEnd() >= Material.DataSize)
                    throw new InvalidOperationException("This material export does not contain binary resource data.");
                var binary = ObjectBinary.From<Material>(Material);
                var sm3 = binary?.SM3MaterialResource;
                if (sm3?.UniformExpressionTextures is null || index < 0 || index >= sm3.UniformExpressionTextures.Length)
                    throw new InvalidOperationException("The uniform texture slot no longer exists in this material.");

                sm3.UniformExpressionTextures[index] = value;
                if (Material.Game < MEGame.ME3)
                {
                    if (sm3.Uniform2DTextureExpressions is not null && index < sm3.Uniform2DTextureExpressions.Length)
                    {
                        sm3.Uniform2DTextureExpressions[index].TextureIndex = value;
                    }
                    if (Material.Game == MEGame.ME1 && sm3.Me1MaterialUniformExpressionsList is not null)
                    {
                        foreach (var exprList in sm3.Me1MaterialUniformExpressionsList)
                        {
                            if (exprList?.Uniform2DTextureExpressions is not null
                                && index < exprList.Uniform2DTextureExpressions.Length
                                && exprList.Uniform2DTextureExpressions[index].TextureIndex == oldValue)
                            {
                                exprList.Uniform2DTextureExpressions[index].TextureIndex = value;
                            }
                        }
                    }
                }
                if (binary.SM2MaterialResource is { UniformExpressionTextures: { } sm2Textures } sm2
                    && index < sm2Textures.Length && sm2Textures[index] == oldValue)
                {
                    sm2Textures[index] = value;
                    if (Material.Game < MEGame.ME3
                        && sm2.Uniform2DTextureExpressions is not null
                        && index < sm2.Uniform2DTextureExpressions.Length
                        && sm2.Uniform2DTextureExpressions[index].TextureIndex == oldValue)
                    {
                        sm2.Uniform2DTextureExpressions[index].TextureIndex = value;
                    }
                }
                Material.WriteBinary(binary);
                break;
        }

        var updatedData = Material.DataReadOnly;
        cachedIndex = value;
        cachedDataLength = updatedData.Length;
        cachedDataFingerprint = ComputeFingerprint(updatedData);
        hasCachedIndex = true;
    }

    public static IEnumerable<MaterialTextureReference> Enumerate(ExportEntry material)
    {
        var visited = new HashSet<ExportEntry>();
        // Only follow local parents: indices from another package cannot be edited here.
        while (material != null && visited.Add(material))
        {
            var data = material.DataReadOnly;
            int dataLen = data.Length;
            ulong dataFp = ComputeFingerprint(data);
            var props = material.GetProperties();
            if (material.ClassName is "Material" or "DecalMaterial")
            {
                if (!material.IsDefaultObject && material.propsEnd() < material.DataSize)
                {
                    var textures = ObjectBinary.From<Material>(material)?.SM3MaterialResource?.UniformExpressionTextures;
                    if (textures is not null)
                    {
                        for (int i = 0; i < textures.Length; i++)
                            yield return new MaterialTextureReference(material, "UniformExpressionTextures", i, $"Texture[{i}]", textures[i], dataLen, dataFp);
                    }
                }
            }
            else if (material.IsA("MaterialInstance"))
            {
                if (props.GetProp<ArrayProperty<StructProperty>>("TextureParameterValues") is { } parameters)
                {
                    for (int i = 0; i < parameters.Count; i++)
                    {
                        if (parameters[i].GetProp<ObjectProperty>("ParameterValue") is { } paramValue)
                        {
                            string name = parameters[i].GetProp<NameProperty>("ParameterName")?.Value.Instanced ?? $"Texture[{i}]";
                            yield return new MaterialTextureReference(material, "TextureParameterValues", i, name, paramValue.Value, dataLen, dataFp);
                        }
                    }
                }
                if (props.GetProp<ArrayProperty<ObjectProperty>>("ReferencedTextures") is { } references)
                {
                    for (int i = 0; i < references.Count; i++)
                        yield return new MaterialTextureReference(material, "ReferencedTextures", i, $"ReferencedTexture[{i}]", references[i].Value, dataLen, dataFp);
                }
            }

            var parent = props.GetProp<ObjectProperty>(material.ClassName == "RvrEffectsMaterialUser" ? "m_pBaseMaterial" : "Parent");
            material = parent == null ? null : material.FileRef.GetEntry(parent.Value) as ExportEntry;
        }
    }
}
