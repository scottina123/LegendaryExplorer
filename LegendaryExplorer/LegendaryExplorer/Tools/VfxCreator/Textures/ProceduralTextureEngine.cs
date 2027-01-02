using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Textures;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using PixelFormat = LegendaryExplorerCore.Textures.PixelFormat;

namespace LegendaryExplorer.Tools.VfxCreator.Textures;

/// <summary>
/// Synthesizes procedural textures and animated flipbook atlases to BGRA32 buffers, WPF preview bitmaps
/// (with RGB/Alpha channel isolation), and native UE3 Texture2D exports.
/// </summary>
public static class ProceduralTextureEngine
{
    /// <summary>
    /// Generates BGRA32 pixel data (matching <see cref="PixelFormat.ARGB"/> / DXGI B8G8R8A8_UNORM) for a texture document.
    /// </summary>
    public static (byte[] BgraPixels, int Width, int Height) RenderToBgra(
        ProceduralTextureDocument doc,
        IMEPackage package = null,
        int? maxResolutionOverride = null)
    {
        if (doc is null)
        {
            return (CreateSolidBgra(32, 32, 255, 255, 255, 255), 32, 32);
        }

        var (pixels, width, height) = RenderSourceBgra(doc, package, maxResolutionOverride);
        bool flipbook = doc.SourceMode == TextureSourceMode.Procedural && doc.Flipbook.IsEnabled;
        pixels = doc.Variation.Apply(pixels, width, height,
            flipbook ? Math.Max(1, doc.Flipbook.Columns) : doc.Variation.Columns,
            flipbook ? Math.Max(1, doc.Flipbook.Rows) : doc.Variation.Rows);
        return (pixels, width, height);
    }

    /// <summary>The texture before its <see cref="ProceduralTextureDocument.Variation"/>. The pixels may be shared: don't write to them.</summary>
    private static (byte[] BgraPixels, int Width, int Height) RenderSourceBgra(ProceduralTextureDocument doc, IMEPackage package, int? maxResolutionOverride)
    {

        if (doc.SourceMode == TextureSourceMode.ExternalImage && !string.IsNullOrWhiteSpace(doc.ExternalImagePath) && File.Exists(doc.ExternalImagePath))
        {
            return LoadExternalImageAsBgra(doc.ExternalImagePath, maxResolutionOverride);
        }

        if (doc.SourceMode == TextureSourceMode.ExistingPackageTexture && !string.IsNullOrWhiteSpace(doc.ExistingPackageTexturePath))
        {
            if (TryLoadPackageTextureAsBgra(package, doc, maxResolutionOverride, out byte[] pkgPixels, out int pw, out int ph))
            {
                return (pkgPixels, pw, ph);
            }
        }

        if (doc.Flipbook.IsEnabled)
        {
            return RenderFlipbookAtlasBgra(doc, maxResolutionOverride);
        }

        int size = maxResolutionOverride.HasValue ? Math.Min(doc.Resolution, maxResolutionOverride.Value) : doc.Resolution;
        size = Math.Clamp(size, 16, 2048);
        byte[] pixels = RenderSingleFrameBgra(doc, size, size, 0f, false);
        return (pixels, size, size);
    }

    public static byte[] RenderFlipbookFrameBgra(ProceduralTextureDocument doc, int frameIndex, int frameSize)
    {
        int totalFrames = Math.Max(1, doc.Flipbook.FrameCount);
        float phase = (frameIndex % totalFrames) / (float)totalFrames;
        byte[] frame = RenderSingleFrameBgra(doc, frameSize, frameSize, phase, doc.Flipbook.SeamlessLoop, doc.Flipbook.Evolution, doc.Flipbook.Seed);
        return doc.Variation.Apply(frame, frameSize, frameSize, 1, 1);
    }

    private static (byte[] BgraPixels, int Width, int Height) RenderFlipbookAtlasBgra(ProceduralTextureDocument doc, int? maxResolutionOverride)
    {
        int cols = Math.Max(1, doc.Flipbook.Columns);
        int rows = Math.Max(1, doc.Flipbook.Rows);
        int frameRes = doc.Flipbook.FrameResolution;
        if (maxResolutionOverride.HasValue)
        {
            int maxDim = Math.Max(cols, rows);
            frameRes = Math.Clamp(Math.Min(frameRes, maxResolutionOverride.Value / maxDim), 16, 512);
        }

        int atlasW = cols * frameRes;
        int atlasH = rows * frameRes;
        byte[] atlas = new byte[atlasW * atlasH * 4];
        int totalFrames = Math.Clamp(doc.Flipbook.FrameCount, 1, rows * cols);

        Parallel.For(0, totalFrames, frameIdx =>
        {
            float phase = frameIdx / (float)totalFrames;
            byte[] frame = RenderSingleFrameBgra(doc, frameRes, frameRes, phase, doc.Flipbook.SeamlessLoop, doc.Flipbook.Evolution, doc.Flipbook.Seed);
            int col = frameIdx % cols;
            int row = frameIdx / cols;
            int dstX = col * frameRes;
            int dstY = row * frameRes;

            for (int y = 0; y < frameRes; y++)
            {
                int srcOff = y * frameRes * 4;
                int dstOff = (((dstY + y) * atlasW) + dstX) * 4;
                Buffer.BlockCopy(frame, srcOff, atlas, dstOff, frameRes * 4);
            }
        });

        return (atlas, atlasW, atlasH);
    }

    public static byte[] RenderSingleFrameBgra(
        ProceduralTextureDocument doc,
        int width,
        int height,
        float timePhase,
        bool loopTime,
        float evolution = 1f,
        int seedOffset = 0)
    {
        var accum = new Vector4[width * height];
        bool hasAnyLayer = false;

        foreach (ProceduralTextureLayer layer in doc.Layers)
        {
            if (!layer.IsEnabled) continue;
            hasAnyLayer = true;

            Vector4[] layerBuf = EvaluateLayer(layer, width, height, timePhase, loopTime, evolution, seedOffset);
            if (layer.BlurRadius > 0.25f)
            {
                layerBuf = ApplyBoxBlur(layerBuf, width, height, Math.Clamp((int)MathF.Round(layer.BlurRadius), 1, 12), layer.SeamlessTiling);
            }

            CompositeLayer(accum, layerBuf, layer.BlendMode, layer.Opacity);
        }

        if (!hasAnyLayer)
        {
            Array.Fill(accum, Vector4.One);
        }

        var bgra = new byte[width * height * 4];
        for (int i = 0; i < accum.Length; i++)
        {
            Vector4 c = accum[i];
            int idx = i * 4;
            bgra[idx + 0] = (byte)Math.Clamp(MathF.Round(c.Z * 255f), 0f, 255f); // B
            bgra[idx + 1] = (byte)Math.Clamp(MathF.Round(c.Y * 255f), 0f, 255f); // G
            bgra[idx + 2] = (byte)Math.Clamp(MathF.Round(c.X * 255f), 0f, 255f); // R
            bgra[idx + 3] = (byte)Math.Clamp(MathF.Round(c.W * 255f), 0f, 255f); // A
        }
        return bgra;
    }

    private static Vector4[] EvaluateLayer(
        ProceduralTextureLayer layer,
        int width,
        int height,
        float timePhase,
        bool loopTime,
        float evolution,
        int seedOffset)
    {
        var buffer = new Vector4[width * height];
        float rad = layer.RotationDegrees * (MathF.PI / 180f);
        float cosR = MathF.Cos(rad);
        float sinR = MathF.Sin(rad);
        TextureGradientStop[] sortedStops = layer.GradientStops.OrderBy(s => s.Position).ToArray();
        int effectiveSeed = layer.Seed + seedOffset;

        Parallel.For(0, height, y =>
        {
            float vRaw = (y + 0.5f) / height;
            if (layer.MirrorVertical) vRaw = vRaw > 0.5f ? 1f - vRaw : vRaw;

            for (int x = 0; x < width; x++)
            {
                float uRaw = (x + 0.5f) / width;
                if (layer.MirrorHorizontal) uRaw = uRaw > 0.5f ? 1f - uRaw : uRaw;

                float u = uRaw;
                float v = vRaw;
                if (MathF.Abs(rad) > 0.0001f)
                {
                    float du = uRaw - 0.5f;
                    float dv = vRaw - 0.5f;
                    u = ((du * cosR) - (dv * sinR)) + 0.5f;
                    v = ((du * sinR) + (dv * cosR)) + 0.5f;
                    if (layer.SeamlessTiling)
                    {
                        u -= MathF.Floor(u);
                        v -= MathF.Floor(v);
                    }
                }

                var (rawVal, genAlpha, overrideRgb) = ProceduralNoiseMath.EvaluateGenerator(
                    layer.GeneratorType,
                    u,
                    v,
                    layer.Scale,
                    layer.Octaves,
                    layer.Frequency,
                    layer.EdgeSoftness,
                    timePhase,
                    evolution,
                    layer.SeamlessTiling,
                    loopTime,
                    effectiveSeed);

                float adjusted = Math.Clamp(((rawVal - 0.5f) * layer.Contrast) + 0.5f + layer.Brightness, 0f, 1f);

                Vector4 rgba;
                if (overrideRgb is { } rgb)
                {
                    rgba = new Vector4(rgb.X, rgb.Y, rgb.Z, genAlpha);
                }
                else
                {
                    rgba = SampleGradient(sortedStops, adjusted);
                    rgba.W = layer.AlphaMode switch
                    {
                        TextureAlphaMode.FromLuminance => adjusted,
                        TextureAlphaMode.FromGeneratorAlpha => Math.Clamp(genAlpha * rgba.W, 0f, 1f),
                        TextureAlphaMode.SolidOpaque => 1f,
                        TextureAlphaMode.RadialSoftMask => Math.Clamp(rgba.W * RadialSoftFalloff(u, v, layer.EdgeSoftness), 0f, 1f),
                        TextureAlphaMode.InvertedLuminance => 1f - adjusted,
                        _ => adjusted
                    };
                }

                if (MathF.Abs(layer.Saturation - 1f) > 0.001f && overrideRgb is null)
                {
                    float lum = (rgba.X * 0.299f) + (rgba.Y * 0.587f) + (rgba.Z * 0.114f);
                    rgba.X = Math.Clamp(lum + ((rgba.X - lum) * layer.Saturation), 0f, 1f);
                    rgba.Y = Math.Clamp(lum + ((rgba.Y - lum) * layer.Saturation), 0f, 1f);
                    rgba.Z = Math.Clamp(lum + ((rgba.Z - lum) * layer.Saturation), 0f, 1f);
                }

                buffer[(y * width) + x] = rgba;
            }
        });

        return buffer;
    }

    private static float RadialSoftFalloff(float u, float v, float softness)
    {
        float dx = (u - 0.5f) * 2f;
        float dy = (v - 0.5f) * 2f;
        float d = MathF.Sqrt((dx * dx) + (dy * dy));
        return 1f - ProceduralNoiseMath.Smoothstep(Math.Clamp(1f - softness, 0f, 0.95f), 1f, d);
    }

    private static Vector4 SampleGradient(TextureGradientStop[] stops, float t)
    {
        if (stops.Length == 0) return new Vector4(t, t, t, t);
        if (stops.Length == 1 || t <= stops[0].Position)
        {
            var s = stops[0];
            return new Vector4(s.R, s.G, s.B, s.A);
        }
        if (t >= stops[^1].Position)
        {
            var s = stops[^1];
            return new Vector4(s.R, s.G, s.B, s.A);
        }

        for (int i = 0; i < stops.Length - 1; i++)
        {
            var a = stops[i];
            var b = stops[i + 1];
            if (t >= a.Position && t <= b.Position)
            {
                float span = b.Position - a.Position;
                float f = span <= 0.00001f ? 1f : (t - a.Position) / span;
                return Vector4.Lerp(new Vector4(a.R, a.G, a.B, a.A), new Vector4(b.R, b.G, b.B, b.A), f);
            }
        }
        var last = stops[^1];
        return new Vector4(last.R, last.G, last.B, last.A);
    }

    private static void CompositeLayer(Vector4[] dst, Vector4[] src, TextureLayerBlendMode mode, float opacity)
    {
        if (opacity <= 0.0001f) return;

        for (int i = 0; i < dst.Length; i++)
        {
            Vector4 b = dst[i];
            Vector4 s = src[i];

            if (mode == TextureLayerBlendMode.AlphaMask)
            {
                float mask = Math.Clamp(s.W * opacity + (1f - opacity), 0f, 1f);
                dst[i] = new Vector4(b.X * mask, b.Y * mask, b.Z * mask, b.W * mask);
                continue;
            }

            Vector3 blendedRgb = mode switch
            {
                TextureLayerBlendMode.Add => Vector3.Clamp(new Vector3(b.X + s.X, b.Y + s.Y, b.Z + s.Z), Vector3.Zero, Vector3.One),
                TextureLayerBlendMode.Multiply => new Vector3(b.X * s.X, b.Y * s.Y, b.Z * s.Z),
                TextureLayerBlendMode.Screen => new Vector3(1f - ((1f - b.X) * (1f - s.X)), 1f - ((1f - b.Y) * (1f - s.Y)), 1f - ((1f - b.Z) * (1f - s.Z))),
                TextureLayerBlendMode.Overlay => new Vector3(OverlayChan(b.X, s.X), OverlayChan(b.Y, s.Y), OverlayChan(b.Z, s.Z)),
                TextureLayerBlendMode.Subtract => Vector3.Clamp(new Vector3(b.X - s.X, b.Y - s.Y, b.Z - s.Z), Vector3.Zero, Vector3.One),
                TextureLayerBlendMode.Lighten => new Vector3(MathF.Max(b.X, s.X), MathF.Max(b.Y, s.Y), MathF.Max(b.Z, s.Z)),
                TextureLayerBlendMode.Darken => new Vector3(MathF.Min(b.X, s.X), MathF.Min(b.Y, s.Y), MathF.Min(b.Z, s.Z)),
                _ => new Vector3(s.X, s.Y, s.Z)
            };

            float alphaWeight = mode == TextureLayerBlendMode.Normal ? s.W * opacity : opacity;
            Vector3 outRgb = Vector3.Lerp(new Vector3(b.X, b.Y, b.Z), blendedRgb, alphaWeight);
            float outA = mode switch
            {
                TextureLayerBlendMode.Multiply => b.W * Math.Clamp((s.W * opacity) + (1f - opacity), 0f, 1f),
                TextureLayerBlendMode.Add or TextureLayerBlendMode.Screen => Math.Clamp(b.W + (s.W * opacity), 0f, 1f),
                TextureLayerBlendMode.Subtract => Math.Clamp(b.W - (s.W * opacity), 0f, 1f),
                _ => Math.Clamp(b.W + (s.W * opacity * (1f - b.W)), 0f, 1f)
            };

            dst[i] = new Vector4(outRgb.X, outRgb.Y, outRgb.Z, outA);
        }
    }

    private static float OverlayChan(float b, float s) => b < 0.5f ? 2f * b * s : 1f - (2f * (1f - b) * (1f - s));

    private static Vector4[] ApplyBoxBlur(Vector4[] src, int width, int height, int radius, bool wrap)
    {
        var temp = new Vector4[src.Length];
        var dst = new Vector4[src.Length];
        float inv = 1f / ((radius * 2) + 1);

        // Horizontal pass
        Parallel.For(0, height, y =>
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                Vector4 sum = Vector4.Zero;
                for (int k = -radius; k <= radius; k++)
                {
                    int sx = wrap ? ((x + k) % width + width) % width : Math.Clamp(x + k, 0, width - 1);
                    sum += src[row + sx];
                }
                temp[row + x] = sum * inv;
            }
        });

        // Vertical pass
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                Vector4 sum = Vector4.Zero;
                for (int k = -radius; k <= radius; k++)
                {
                    int sy = wrap ? ((y + k) % height + height) % height : Math.Clamp(y + k, 0, height - 1);
                    sum += temp[(sy * width) + x];
                }
                dst[(y * width) + x] = sum * inv;
            }
        });

        return dst;
    }

    /// <summary>Converts BGRA32 pixel data to a WPF BitmapSource with optional channel isolation.</summary>
    public static BitmapSource CreatePreviewBitmap(byte[] bgraPixels, int width, int height, TextureChannelView channelView = TextureChannelView.RGBA)
    {
        byte[] display = bgraPixels;
        if (channelView != TextureChannelView.RGBA)
        {
            display = new byte[bgraPixels.Length];
            for (int i = 0; i < bgraPixels.Length; i += 4)
            {
                byte b = bgraPixels[i + 0];
                byte g = bgraPixels[i + 1];
                byte r = bgraPixels[i + 2];
                byte a = bgraPixels[i + 3];
                switch (channelView)
                {
                    case TextureChannelView.RGB:
                        display[i + 0] = b; display[i + 1] = g; display[i + 2] = r; display[i + 3] = 255;
                        break;
                    case TextureChannelView.R:
                        display[i + 0] = r; display[i + 1] = r; display[i + 2] = r; display[i + 3] = 255;
                        break;
                    case TextureChannelView.G:
                        display[i + 0] = g; display[i + 1] = g; display[i + 2] = g; display[i + 3] = 255;
                        break;
                    case TextureChannelView.B:
                        display[i + 0] = b; display[i + 1] = b; display[i + 2] = b; display[i + 3] = 255;
                        break;
                    case TextureChannelView.A:
                        display[i + 0] = a; display[i + 1] = a; display[i + 2] = a; display[i + 3] = 255;
                        break;
                }
            }
        }

        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, display, width * 4);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Creates or updates a native UE3 Texture2D export in <paramref name="package"/> from a procedural or imported texture.</summary>
    public static ExportEntry CreateOrUpdateTexture2DExport(
        IMEPackage package,
        ProceduralTextureDocument doc,
        IEntry parent,
        string overrideName = null,
        VfxOpacitySource alphaSource = VfxOpacitySource.TextureAlpha,
        IMEPackage sourcePackage = null)
    {
        // Where the package texture it's made from is, if that isn't where it's saved
        sourcePackage ??= package;
        // Read before anything is created or changed
        ExportEntry original = doc.SourceMode == TextureSourceMode.ExistingPackageTexture ? sourcePackage.FindExport(doc.ExistingPackageTexturePath ?? "") : null;
        PropertyCollection originalProps = original?.GetProperties();
        var (bgra, width, height) = RenderToBgra(doc, sourcePackage);
        bgra = WithAlphaFrom(bgra, alphaSource);
        PixelFormat targetFormat = ResolveSupportedFormat(package.Game, doc.ExportFormat);
        string exportName = string.IsNullOrWhiteSpace(overrideName) ? doc.Name : overrideName;

        ExportEntry existing = package.Exports.FirstOrDefault(e =>
            e.ClassName == "Texture2D" &&
            e.Parent == parent &&
            string.Equals(e.ObjectName.Instanced, exportName, StringComparison.OrdinalIgnoreCase));

        Guid textureGuid = Guid.Empty;
        if (existing is not null)
        {
            try
            {
                textureGuid = ObjectBinary.From<UTexture2D>(existing)?.TextureGuid ?? Guid.Empty;
            }
            catch
            {
                textureGuid = Guid.Empty;
            }
        }
        if (textureGuid == Guid.Empty)
        {
            textureGuid = Guid.NewGuid();
        }

        ExportEntry texExport = existing ?? package.CreateExport(
            NameReference.FromInstancedString(exportName),
            "Texture2D",
            parent,
            indexed: false);
        texExport.ObjectFlags |= UnrealFlags.EObjectFlags.Public | UnrealFlags.EObjectFlags.Standalone;

        var image = Image.LoadFromRaw(bgra, PixelFormat.ARGB, width, height);
        if (doc.GenerateMipmaps)
        {
            image.correctMips(targetFormat);
        }
        else if (targetFormat != PixelFormat.ARGB)
        {
            image.ConvertMipsTo(targetFormat);
        }

        var binary = UTexture2D.Create();
        binary.SourceArt = [];
        binary.TextureGuid = textureGuid;
        foreach (MipMap mip in image.mipMaps)
        {
            binary.Mips.Add(new UTexture2D.Texture2DMipMap(mip.data, mip.width, mip.height));
        }

        PropertyCollection props = texExport.GetProperties();
        props.AddOrReplaceProp(new EnumProperty(Image.getEngineFormatType(targetFormat), "EPixelFormat", package.Game, "Format"));
        // No LODGroup, so the texture is in the default TEXTUREGROUP_World. LE3 draws a package-stored NeverStream texture in any
        // VFX_* or Environment_* group from its 1x1 mip: every particle is a flat square. Tested in game with VFX_128, VFX_512,
        // VFX_1024 and Environment_1024; only World shows the whole texture.
        props.RemoveNamedProperty("LODGroup");
        props.AddOrReplaceProp(new IntProperty(width, "SizeX"));
        props.AddOrReplaceProp(new IntProperty(height, "SizeY"));
        props.AddOrReplaceProp(new IntProperty(width, "OriginalSizeX"));
        props.AddOrReplaceProp(new IntProperty(height, "OriginalSizeY"));
        // UE3 uses MipTailBaseIdx (0-based index of the smallest mip) to determine how many mips to upload to D3D11.
        // Leaving it unset (0) causes the game to upload only the 1x1 tail mip (solid average-color squares).
        props.AddOrReplaceProp(new IntProperty(Math.Max(0, binary.Mips.Count - 1), "MipTailBaseIdx"));
        props.AddOrReplaceProp(new BoolProperty(true, "NeverStream"));
        props.RemoveNamedProperty("TFCFileGuid");
        props.RemoveNamedProperty("TextureFileCacheName");

        bool seamless = doc.Layers.Any(l => l.IsEnabled && l.SeamlessTiling);
        if (!seamless)
        {
            props.AddOrReplaceProp(new EnumProperty("TA_Clamp", "TextureAddress", package.Game, "AddressX"));
            props.AddOrReplaceProp(new EnumProperty("TA_Clamp", "TextureAddress", package.Game, "AddressY"));
        }
        else
        {
            props.RemoveNamedProperty("AddressX");
            props.RemoveNamedProperty("AddressY");
        }

        if (originalProps is not null)
        {
            // How the original is sampled belongs to its look
            foreach (string name in (ReadOnlySpan<string>)["SRGB", "AddressX", "AddressY"])
            {
                props.RemoveNamedProperty(name);
                if (originalProps.FirstOrDefault(p => p.Name == name) is { } value) props.Add(value);
            }
        }

        if (!doc.GenerateMipmaps)
        {
            props.AddOrReplaceProp(new BoolProperty(true, "CompressionNoMipmaps"));
        }
        else
        {
            props.RemoveNamedProperty("CompressionNoMipmaps");
        }

        if (targetFormat is PixelFormat.ATI2 or PixelFormat.BC5)
        {
            props.AddOrReplaceProp(new BoolProperty(false, "SRGB"));
            props.AddOrReplaceProp(new EnumProperty("TC_Normalmap", "TextureCompressionSettings", package.Game, "CompressionSettings"));
        }

        texExport.WritePropertiesAndBinary(props, binary);
        if (package.Game.IsLEGame())
        {
            Texture2D.UpdateLODBiasForTexture(texExport);
        }

        return texExport;
    }

    /// <summary>
    /// Repairs invalid <c>LODGroup</c>, missing <c>MipTailBaseIdx</c>/<c>OriginalSizeX/Y</c>, or empty
    /// <c>TextureGuid</c> on a package-local <c>Texture2D</c> export (e.g., textures generated before those
    /// fields were fixed). Leaves valid textures untouched.
    /// </summary>
    public static bool RepairInvalidTextureMetadata(ExportEntry texExport)
    {
        if (texExport is null || texExport.ClassName != "Texture2D") return false;
        MEGame game = texExport.Game;
        PropertyCollection props = texExport.GetProperties();
        UTexture2D bin = ObjectBinary.From<UTexture2D>(texExport);
        bool propsDirty = false;
        bool binDirty = false;

        // Earlier versions of the VFX Creator put their textures in TEXTUREGROUP_Effects (which the games don't have), then in
        // TEXTUREGROUP_VFX_1024. Both show only the 1x1 mip in game. Shipping VFX_1024 textures are streamed from a TFC, so they're left alone.
        if (props.GetProp<EnumProperty>("LODGroup") is { } lodGroup)
        {
            List<NameReference> validGroups = GlobalUnrealObjectInfo.GetEnumValues(game, "TextureGroup");
            bool invalid = validGroups is { Count: > 0 } && !validGroups.Any(v => v.Instanced.Equals(lodGroup.Value.Instanced, StringComparison.OrdinalIgnoreCase));
            bool neverStreamVfx = lodGroup.Value.Instanced.Equals("TEXTUREGROUP_VFX_1024", StringComparison.OrdinalIgnoreCase)
                                  && props.GetProp<BoolProperty>("NeverStream")?.Value == true
                                  && props.GetProp<NameProperty>("TextureFileCacheName") is null;
            if (invalid || neverStreamVfx)
            {
                props.RemoveNamedProperty("LODGroup");
                propsDirty = true;
            }
        }

        if (bin.Mips.Count > 0)
        {
            int expectedTail = bin.Mips.Count - 1;
            if (props.GetProp<IntProperty>("MipTailBaseIdx") is null)
            {
                props.AddOrReplaceProp(new IntProperty(expectedTail, "MipTailBaseIdx"));
                propsDirty = true;
            }
            int sizeX = props.GetProp<IntProperty>("SizeX")?.Value ?? bin.Mips[0].SizeX;
            int sizeY = props.GetProp<IntProperty>("SizeY")?.Value ?? bin.Mips[0].SizeY;
            if (props.GetProp<IntProperty>("OriginalSizeX") is null && sizeX > 0)
            {
                props.AddOrReplaceProp(new IntProperty(sizeX, "OriginalSizeX"));
                propsDirty = true;
            }
            if (props.GetProp<IntProperty>("OriginalSizeY") is null && sizeY > 0)
            {
                props.AddOrReplaceProp(new IntProperty(sizeY, "OriginalSizeY"));
                propsDirty = true;
            }
        }

        if (game != MEGame.ME1 && bin.TextureGuid == Guid.Empty)
        {
            bin.TextureGuid = Guid.NewGuid();
            binDirty = true;
        }

        if (!texExport.ObjectFlags.HasFlag(UnrealFlags.EObjectFlags.Public) || !texExport.ObjectFlags.HasFlag(UnrealFlags.EObjectFlags.Standalone))
        {
            texExport.ObjectFlags |= UnrealFlags.EObjectFlags.Public | UnrealFlags.EObjectFlags.Standalone;
            propsDirty = true;
        }

        if (binDirty)
        {
            texExport.WritePropertiesAndBinary(props, bin);
        }
        else if (propsDirty)
        {
            texExport.WriteProperties(props);
        }

        if ((propsDirty || binDirty) && game.IsLEGame())
        {
            Texture2D.UpdateLODBiasForTexture(texExport);
        }

        return propsDirty || binDirty;
    }

    public static PixelFormat ResolveSupportedFormat(MEGame game, PixelFormat requested)
    {
        if (requested == PixelFormat.BC7 && !game.IsLEGame())
        {
            return PixelFormat.DXT5;
        }
        return requested == PixelFormat.Unknown ? PixelFormat.DXT5 : requested;
    }

    private static (byte[] BgraPixels, int Width, int Height) LoadExternalImageAsBgra(string path, int? maxResolutionOverride)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".dds" || ext == ".tga")
        {
            var img = Image.LoadFromFile(path, PixelFormat.ARGB);
            var top = img.mipMaps[0];
            return (top.data, top.width, top.height);
        }

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(path, UriKind.Absolute);
        bitmap.EndInit();
        bitmap.Freeze();

        BitmapSource source = bitmap;
        if (maxResolutionOverride.HasValue && (source.PixelWidth > maxResolutionOverride.Value || source.PixelHeight > maxResolutionOverride.Value))
        {
            double scale = maxResolutionOverride.Value / (double)Math.Max(source.PixelWidth, source.PixelHeight);
            var transformed = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            transformed.Freeze();
            source = transformed;
        }

        if (source.Format != PixelFormats.Bgra32)
        {
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            converted.Freeze();
            source = converted;
        }

        int w = source.PixelWidth;
        int h = source.PixelHeight;
        var pixels = new byte[w * h * 4];
        source.CopyPixels(pixels, w * 4, 0);
        return (pixels, w, h);
    }

    /// <summary>Decoded package textures. Every edit in the VFX Creator redraws the preview, and decoding a big texture each time would be slow.</summary>
    private static readonly ConcurrentDictionary<(string File, string Path, int? MaxResolution), (ulong Content, byte[] Bgra, int Width, int Height)> DecodedPackageTextures = new();

    private static bool TryLoadPackageTextureAsBgra(IMEPackage package, ProceduralTextureDocument doc, int? maxResolution, out byte[] bgra, out int width, out int height)
    {
        bgra = null;
        width = height = 0;
        IMEPackage opened = null;
        try
        {
            string file = doc.ExistingPackageTextureFile;
            bool otherPackage = !string.IsNullOrEmpty(file) && !string.Equals(file, package?.FilePath, StringComparison.OrdinalIgnoreCase);
            var key = (otherPackage ? file : package?.FilePath ?? "", doc.ExistingPackageTexturePath, maxResolution);
            if (otherPackage && DecodedPackageTextures.TryGetValue(key, out var fromOther))
            {
                (_, bgra, width, height) = fromOther;
                return true;
            }

            if (otherPackage) package = opened = MEPackageHandler.OpenMEPackage(file);
            if (package?.FindExport(doc.ExistingPackageTexturePath) is not { } export || !export.IsA("Texture2D")) return false;

            ulong content = XxHash64.HashToUInt64(export.DataReadOnly);
            if (DecodedPackageTextures.TryGetValue(key, out var decoded) && decoded.Content == content)
            {
                (_, bgra, width, height) = decoded;
                return true;
            }

            var tex2d = new Texture2D(export);
            Texture2DMipInfo mip = tex2d.GetTopMip();
            if (maxResolution is { } max && Math.Max(mip.width, mip.height) > max)
            {
                mip = tex2d.Mips.Where(m => m.storageType != StorageTypes.empty && Math.Max(m.width, m.height) <= max).MaxBy(m => m.width * m.height) ?? mip;
            }
            PixelFormat format = Image.getPixelFormatType(export.GetProperty<EnumProperty>("Format")?.Value.Name ?? "PF_DXT5");
            var image = new Image([new MipMap(Texture2D.GetTextureData(mip, package.Game), mip.width, mip.height, format)], format);
            image.correctMips(PixelFormat.ARGB);
            (bgra, width, height) = (image.mipMaps[0].data, image.mipMaps[0].width, image.mipMaps[0].height);
            if (bgra.Length < width * height * 4) return false;
            if (maxResolution is not null) DecodedPackageTextures[key] = (content, bgra, width, height);
            return true;
        }
        catch (Exception)
        {
            // Missing TFC, or a format that can't be decoded
            return false;
        }
        finally
        {
            opened?.Dispose();
        }
    }

    /// <summary>For a material that reads alpha from a texture whose own opacity is in its colors.</summary>
    private static byte[] WithAlphaFrom(byte[] bgra, VfxOpacitySource source)
    {
        if (source == VfxOpacitySource.TextureAlpha) return bgra;
        var result = (byte[])bgra.Clone();
        for (int i = 0; i < result.Length; i += 4)
        {
            result[i + 3] = source switch
            {
                VfxOpacitySource.TextureLuminance => (byte)Math.Clamp(MathF.Round((result[i + 2] * 0.2126f) + (result[i + 1] * 0.7152f) + (result[i] * 0.0722f)), 0f, 255f),
                VfxOpacitySource.TextureRed => result[i + 2],
                VfxOpacitySource.TextureGreen => result[i + 1],
                VfxOpacitySource.TextureBlue => result[i],
                _ => 255
            };
        }
        return result;
    }

    private static byte[] CreateSolidBgra(int w, int h, byte r, byte g, byte b, byte a)
    {
        var buf = new byte[w * h * 4];
        for (int i = 0; i < buf.Length; i += 4)
        {
            buf[i + 0] = b;
            buf[i + 1] = g;
            buf[i + 2] = r;
            buf[i + 3] = a;
        }
        return buf;
    }
}
