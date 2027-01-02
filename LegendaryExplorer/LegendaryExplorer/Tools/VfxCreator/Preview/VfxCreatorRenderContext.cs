using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Color = System.Windows.Media.Color;

namespace LegendaryExplorer.Tools.VfxCreator.Preview;

public sealed record VfxPreviewStats(
    int ActiveParticles,
    int ActiveEmitters,
    double LastSimMilliseconds,
    float CurrentTime);

public sealed record VfxReferenceSocket(string Name, Matrix4x4 Transform);

/// <summary>
/// The VFX Creator's viewport. It's the VFX preview of Package Editor and the Asset Database, showing what the edited effect would be once it's saved:
/// its particle system, and the materials, textures and meshes made for it (<see cref="VfxPreviewAssets"/>). To that it adds the editor's own aids
/// (spawn shape, wind, collision plane, reference mesh), and it leaves the camera and the effect's size alone.
/// </summary>
public sealed class VfxCreatorRenderContext : VfxPreviewRenderContext
{
    private readonly VfxPreviewAssets assets;
    private readonly BatchedPrimitives primitives = new();
    private readonly Stopwatch simStopwatch = new();
    private IReadOnlyDictionary<VfxEmitterDefinition, VfxEmitterDocument> emitterMap = new Dictionary<VfxEmitterDefinition, VfxEmitterDocument>();
    private IReadOnlyList<string> buildWarnings = [];

    private VfxProjectDocument currentDocument;
    private VfxEmitterDocument selectedEmitter;
    private ModelPreview<WorldVertex> referenceMeshPreview;
    private Matrix4x4 referenceMeshTransform = Matrix4x4.Identity;
    private readonly List<VfxReferenceSocket> availableSockets = [];
    private Matrix4x4 activeAttachmentTransform = Matrix4x4.Identity;
    private double lastSimMs;

    public float PlaybackSpeed { get; set; } = 1f;
    public bool ShowBounds { get; set; } = true;
    public bool ShowSpawnShape { get; set; } = true;
    public bool ShowWindVector { get; set; } = true;
    public bool ShowCollisionPlane { get; set; }
    public bool EnableLighting { get; set; } = true;
    public IReadOnlyList<string> SimulationWarnings { get; private set; } = [];
    public IReadOnlyList<VfxReferenceSocket> AvailableSockets => availableSockets;

    /// <summary>Raised when shaders have been compiled, which changes the picture and <see cref="SimulationWarnings"/></summary>
    public event Action PreviewChanged;

    public VfxCreatorRenderContext()
    {
        assets = new VfxPreviewAssets { ShadersInstalled = ForgetShaderCache };
        assets.Changed += () =>
        {
            UpdateAssets();
            PreviewChanged?.Invoke();
        };
        ShowGroundPlane = true;
        ResetCamera();
        BackgroundColor = Color.FromRgb(0x1C, 0x1F, 0x26);
    }

    protected override bool FitsEffectToGrid => false;

    public override void DisposeResources()
    {
        referenceMeshPreview?.Dispose();
        referenceMeshPreview = null;
        base.DisposeResources();
        assets.Dispose();
    }

    protected override void TickSimulation(float timestep)
    {
        if (!Simulation.IsPlaying || timestep <= 0f) return;
        simStopwatch.Restart();
        base.TickSimulation(timestep * Math.Clamp(PlaybackSpeed, 0.05f, 4f));
        simStopwatch.Stop();
        lastSimMs = simStopwatch.Elapsed.TotalMilliseconds;
    }

    /// <param name="package">The package the effect is saved to, or null. It's only read</param>
    /// <param name="sourcePackage">The package the effect was loaded from, if that's another one</param>
    public void LoadDocument(VfxProjectDocument document, VfxEmitterDocument selected, IMEPackage package, bool resetSimulation = false, IMEPackage sourcePackage = null)
    {
        currentDocument = document;
        selectedEmitter = selected;

        if (document is null)
        {
            Unload();
            emitterMap = new Dictionary<VfxEmitterDefinition, VfxEmitterDocument>();
            SimulationWarnings = [];
            return;
        }

        assets.SetPackages(package, sourcePackage, document.TargetGame, TextureCache);
        VfxPreviewBuildResult built = VfxDocumentToPreviewBridge.BuildPreviewDefinition(document, package?.Game ?? sourcePackage?.Game ?? document.TargetGame, assets);
        emitterMap = built.EmitterMap;
        buildWarnings = built.ApproximationWarnings;
        built.Definition.SystemTransform = activeAttachmentTransform;
        Simulation.Loop = document.PreviewSettings.IsLooping;

        bool wasPlaying = Simulation.IsPlaying;
        float prevTime = Simulation.Time;
        Simulation.Load(built.Definition);
        if (!resetSimulation && prevTime > 0.02f)
        {
            SeekTo(Math.Min(prevTime, 4f), keepPlaying: wasPlaying);
        }
        else if (!wasPlaying && !resetSimulation)
        {
            Simulation.Pause();
        }
        UpdateAssets();
    }

    /// <summary>Gives the emitters the materials and meshes they'd be saved with. The simulation goes on.</summary>
    private void UpdateAssets()
    {
        if (currentDocument is null || Simulation.Definition is not { } definition) return;
        var warnings = new List<string>(buildWarnings);
        assets.BeginUpdate(TextureCache);
        foreach ((VfxEmitterDefinition shown, VfxEmitterDocument emitter) in emitterMap)
        {
            string warning;
            if (shown.MeshEmitter is { } mesh)
            {
                mesh.Mesh = assets.GetMesh(emitter, out warning);
                if (warning is not null) warnings.Add(warning);
            }
            shown.Material = assets.GetMaterial(currentDocument, emitter, shown, out warning);
            if (warning is not null) warnings.Add(warning);
        }
        LoadEdited(definition);
        assets.Trim(emitterMap.Count, TextureCache);

        if (assets.IsCompiling)
        {
            // Until then the preview has its own shaders' look, which needs no warning
            warnings.Add("Compiling the new material's shaders…");
        }
        else if (RuntimeWarning is { } runtimeWarning)
        {
            warnings.AddRange(runtimeWarning.Split(Environment.NewLine));
        }
        SimulationWarnings = warnings.Distinct().ToList();
    }

    public void SetSelectedEmitter(VfxEmitterDocument emitter) => selectedEmitter = emitter;

    /// <summary>A texture of the effect has been edited.</summary>
    public void RefreshProceduralTexture(ProceduralTextureDocument texture)
    {
        if (texture is not null) UpdateAssets();
    }

    public void SeekTo(float targetTime, bool keepPlaying = false)
    {
        if (Simulation.Definition is null) return;
        float clamped = Math.Clamp(targetTime, 0f, 30f);
        Simulation.Restart();
        float remaining = clamped;
        const float step = 1f / 30f;
        simStopwatch.Restart();
        while (remaining > 0.0001f)
        {
            float dt = Math.Min(remaining, step);
            Simulation.Tick(dt);
            remaining -= dt;
        }
        simStopwatch.Stop();
        lastSimMs = simStopwatch.Elapsed.TotalMilliseconds;
        if (!keepPlaying)
        {
            Simulation.Pause();
        }
    }

    public void StepFrame(int deltaFrames)
    {
        float fps = Math.Clamp(currentDocument?.UpdateTimeFps ?? 60f, 15f, 120f);
        float dt = 1f / fps;
        if (deltaFrames > 0)
        {
            bool wasPlaying = Simulation.IsPlaying;
            Simulation.Play();
            for (int i = 0; i < deltaFrames; i++)
            {
                Simulation.Tick(dt);
            }
            if (!wasPlaying) Simulation.Pause();
        }
        else if (deltaFrames < 0)
        {
            SeekTo(Math.Max(0f, Simulation.Time + (deltaFrames * dt)), keepPlaying: false);
        }
    }

    public void SetOrthographic(bool ortho)
    {
        Camera.IsOrthographic = ortho;
        if (ortho && Camera.OrthoWidth <= 1f)
        {
            Camera.OrthoWidth = 420f;
        }
    }

    public void SetShadingMode(VfxPreviewShadingMode mode)
    {
        ShadingMode = mode;
        SetUnlit(mode == VfxPreviewShadingMode.Unlit || !EnableLighting);
    }

    public void SetCustomBackgroundColor(Color color) => BackgroundColor = color;

    public void ResetCamera()
    {
        Camera.IsOrthographic = false;
        Camera.Yaw = MathF.PI * 0.78f;
        Camera.Pitch = -0.28f;
        Camera.FocusDepth = 360f;
        Camera.Position = new Vector3(0f, 0f, 70f);
    }

    public void LoadReferenceMesh(ExportEntry meshExport)
    {
        referenceMeshPreview?.Dispose();
        referenceMeshPreview = null;
        availableSockets.Clear();
        Attach(Matrix4x4.Identity);

        if (meshExport is null || !IsReady) return;

        if (meshExport.ClassName == "StaticMesh")
        {
            StaticMesh sm = ObjectBinary.From<StaticMesh>(meshExport);
            referenceMeshPreview = new ModelPreview<WorldVertex>(this, sm, 0);
            AlignReferenceMeshToGround();
        }
        else if (meshExport.ClassName == "SkeletalMesh")
        {
            SkeletalMesh skm = ObjectBinary.From<SkeletalMesh>(meshExport);
            referenceMeshPreview = new ModelPreview<WorldVertex>(this, skm);
            AlignReferenceMeshToGround();
            ExtractSkeletalSocketsAndBones(meshExport, skm);
        }
    }

    public void ClearReferenceMesh()
    {
        referenceMeshPreview?.Dispose();
        referenceMeshPreview = null;
        availableSockets.Clear();
        Attach(Matrix4x4.Identity);
    }

    public void SetAttachmentSocket(string socketName)
    {
        VfxReferenceSocket found = string.IsNullOrWhiteSpace(socketName) ? null
            : availableSockets.FirstOrDefault(s => string.Equals(s.Name, socketName, StringComparison.OrdinalIgnoreCase));
        Attach(found?.Transform ?? Matrix4x4.Identity);
    }

    private void Attach(Matrix4x4 transform)
    {
        activeAttachmentTransform = transform;
        if (Simulation.Definition is { } definition) definition.SystemTransform = transform;
    }

    public VfxPreviewStats GetStats() => new(Simulation.ParticleCount, Simulation.Emitters.Count, lastSimMs, Simulation.Time);

    private void AlignReferenceMeshToGround()
    {
        if (referenceMeshPreview?.LODs.Count is not > 0) return;
        BoxSphereBounds bounds = referenceMeshPreview.LODs[0].Mesh.BaseBounds;
        Vector3 min = bounds.Origin - bounds.BoxExtent;
        referenceMeshTransform = Matrix4x4.CreateTranslation(-bounds.Origin.X, -bounds.Origin.Y, -min.Z);
        referenceMeshPreview.UpdateLocalToWorld(referenceMeshTransform);
    }

    private void ExtractSkeletalSocketsAndBones(ExportEntry skmExport, SkeletalMesh skm)
    {
        availableSockets.Add(new VfxReferenceSocket("(Origin)", Matrix4x4.Identity));
        if (skm.RefSkeleton is not { Length: > 0 } bones) return;

        var boneMatrices = new Matrix4x4[bones.Length];
        var boneLookup = new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < bones.Length; i++)
        {
            MeshBone bone = bones[i];
            Matrix4x4 local = Matrix4x4.CreateFromQuaternion(bone.Orientation) * Matrix4x4.CreateTranslation(bone.Position);
            boneMatrices[i] = bone.ParentIndex >= 0 && bone.ParentIndex < i ? local * boneMatrices[bone.ParentIndex] : local;
            boneLookup[bone.Name.Instanced] = boneMatrices[i] * referenceMeshTransform;
        }

        // First enumerate actual SkeletalMeshSocket exports
        if (skmExport.GetProperty<ArrayProperty<ObjectProperty>>("Sockets") is { } socketRefs)
        {
            foreach (ObjectProperty sRef in socketRefs)
            {
                if (sRef.ResolveToEntry(skmExport.FileRef) is not ExportEntry socketExport) continue;
                PropertyCollection sp = socketExport.GetProperties();
                string sName = sp.GetProp<NameProperty>("SocketName")?.Value.Instanced ?? socketExport.ObjectName.Instanced;
                string bName = sp.GetProp<NameProperty>("BoneName")?.Value.Instanced;
                Vector3 relLoc = ReadVec(sp.GetProp<StructProperty>("RelativeLocation"));
                Matrix4x4 boneWorld = bName is not null && boneLookup.TryGetValue(bName, out Matrix4x4 bm) ? bm : referenceMeshTransform;
                availableSockets.Add(new VfxReferenceSocket($"Socket: {sName}", Matrix4x4.CreateTranslation(relLoc) * boneWorld));
            }
        }

        // Also include key bones for convenience
        foreach (var kv in boneLookup.Take(40))
        {
            availableSockets.Add(new VfxReferenceSocket($"Bone: {kv.Key}", kv.Value));
        }
    }

    private static Vector3 ReadVec(StructProperty s)
        => s is null ? Vector3.Zero : new Vector3(
            s.GetProp<FloatProperty>("X")?.Value ?? 0f,
            s.GetProp<FloatProperty>("Y")?.Value ?? 0f,
            s.GetProp<FloatProperty>("Z")?.Value ?? 0f);

    protected override void RenderSceneMeshes()
    {
        if (referenceMeshPreview is null) return;
        bool savedUnlit = RenderFlags.HasFlag(ShaderFlags.Unlit);
        SetUnlit(!EnableLighting);
        referenceMeshPreview.Render(RenderPass.Base, this, 0);
        SetUnlit(savedUnlit);
    }

    protected override void DrawHelpers()
    {
        DrawSceneAids();
        primitives.Render(this, clearDepth: false);
    }

    private void DrawSceneAids()
    {
        const int noHit = BatchedPrimitives.NoHitId;

        if (ShowGroundPlane)
        {
            var builder = primitives.BuildMesh(new Vector4(0.14f, 0.16f, 0.19f, 0.55f), noHit, Matrix4x4.Identity);
            builder.AddVertex(new Vector3(-300, -300, -0.5f));
            builder.AddVertex(new Vector3(300, -300, -0.5f));
            builder.AddVertex(new Vector3(300, 300, -0.5f));
            builder.AddVertex(new Vector3(-300, 300, -0.5f));
            builder.AddTriangle(0, 1, 2);
            builder.AddTriangle(0, 2, 3);
        }

        if (ShowGrid)
        {
            Vector4 majorColor = new(0.32f, 0.36f, 0.42f, 0.55f);
            Vector4 minorColor = new(0.22f, 0.25f, 0.30f, 0.35f);
            for (int i = -300; i <= 300; i += 30)
            {
                Vector4 col = (i % 90 == 0) ? majorColor : minorColor;
                primitives.AddLine(new Vector3(i, -300, 0), new Vector3(i, 300, 0), col, noHit);
                primitives.AddLine(new Vector3(-300, i, 0), new Vector3(300, i, 0), col, noHit);
            }
        }

        if (ShowCollisionPlane)
        {
            Vector4 colPlane = new(0.25f, 0.78f, 0.45f, 0.32f);
            var builder = primitives.BuildMesh(colPlane, noHit, Matrix4x4.Identity);
            builder.AddVertex(new Vector3(-220, -220, 0.2f));
            builder.AddVertex(new Vector3(220, -220, 0.2f));
            builder.AddVertex(new Vector3(220, 220, 0.2f));
            builder.AddVertex(new Vector3(-220, 220, 0.2f));
            builder.AddTriangle(0, 1, 2);
            builder.AddTriangle(0, 2, 3);
            DrawWireRectZ(new Vector3(0, 0, 0.5f), 220f, 220f, new Vector4(0.35f, 0.95f, 0.55f, 0.85f));
        }

        if (ShowOrigin)
        {
            Vector3 o = Vector3.Transform(Vector3.Zero, activeAttachmentTransform);
            primitives.AddLine(o, o + new Vector3(40, 0, 0), new Vector4(0.95f, 0.25f, 0.25f, 1f), noHit);
            primitives.AddLine(o, o + new Vector3(0, 40, 0), new Vector4(0.25f, 0.90f, 0.35f, 1f), noHit);
            primitives.AddLine(o, o + new Vector3(0, 0, 40), new Vector4(0.30f, 0.55f, 1.0f, 1f), noHit);
        }

        if (ShowBounds && currentDocument is { UseFixedBounds: true })
        {
            Vector3 min = new(currentDocument.BoundsMinX, currentDocument.BoundsMinY, currentDocument.BoundsMinZ);
            Vector3 max = new(currentDocument.BoundsMaxX, currentDocument.BoundsMaxY, currentDocument.BoundsMaxZ);
            DrawWireBox(min, max, new Vector4(0.95f, 0.78f, 0.25f, 0.65f));
        }

        if (ShowSpawnShape && selectedEmitter is not null)
        {
            DrawSpawnShapeGizmo(selectedEmitter);
        }

        if (ShowWindVector && selectedEmitter is not null)
        {
            Vector3 wind = selectedEmitter.Wind;
            if (wind.LengthSquared() > 0.25f)
            {
                Vector3 origin = Vector3.Transform(new Vector3(0, 0, 90f), activeAttachmentTransform);
                Vector3 dir = Vector3.Normalize(wind);
                float len = Math.Clamp(wind.Length() * 0.65f, 35f, 160f);
                Vector3 tip = origin + (dir * len);
                Vector4 cyan = new(0.25f, 0.88f, 1.0f, 0.95f);
                primitives.AddLine(origin, tip, cyan, noHit);
                Vector3 side = Vector3.Normalize(Vector3.Cross(dir, MathF.Abs(dir.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX));
                primitives.AddLine(tip, tip - (dir * 16f) + (side * 8f), cyan, noHit);
                primitives.AddLine(tip, tip - (dir * 16f) - (side * 8f), cyan, noHit);
            }
        }
    }

    private void DrawSpawnShapeGizmo(VfxEmitterDocument emitter)
    {
        Vector4 col = new(0.35f, 0.75f, 1.0f, 0.8f);
        Vector3 center = Vector3.Transform(emitter.ShapeOffset, activeAttachmentTransform);

        switch (emitter.SpawnShape)
        {
            case VfxSpawnShapeType.Point:
                primitives.AddLine(center - new Vector3(10, 0, 0), center + new Vector3(10, 0, 0), col, BatchedPrimitives.NoHitId);
                primitives.AddLine(center - new Vector3(0, 10, 0), center + new Vector3(0, 10, 0), col, BatchedPrimitives.NoHitId);
                primitives.AddLine(center - new Vector3(0, 0, 10), center + new Vector3(0, 0, 10), col, BatchedPrimitives.NoHitId);
                break;

            case VfxSpawnShapeType.Box:
            {
                Vector3 h = emitter.ShapeDimensions * 0.5f;
                DrawWireBox(center - h, center + h, col);
                break;
            }

            case VfxSpawnShapeType.Plane:
                DrawWireRectZ(center, emitter.ShapeDimensionX * 0.5f, emitter.ShapeDimensionY * 0.5f, col);
                break;

            case VfxSpawnShapeType.Sphere:
            case VfxSpawnShapeType.MeshSurface:
                DrawWireCircle(center, emitter.ShapeRadius, Vector3.UnitX, Vector3.UnitY, col);
                DrawWireCircle(center, emitter.ShapeRadius, Vector3.UnitX, Vector3.UnitZ, col);
                DrawWireCircle(center, emitter.ShapeRadius, Vector3.UnitY, Vector3.UnitZ, col);
                break;

            case VfxSpawnShapeType.Ring:
                DrawWireCircle(center, emitter.ShapeRadius, Vector3.UnitX, Vector3.UnitY, col);
                if (emitter.ShapeInnerRadius > 0.5f && emitter.ShapeInnerRadius < emitter.ShapeRadius)
                {
                    DrawWireCircle(center, emitter.ShapeInnerRadius, Vector3.UnitX, Vector3.UnitY, new Vector4(0.35f, 0.75f, 1f, 0.45f));
                }
                break;

            case VfxSpawnShapeType.Cylinder:
            {
                float halfH = emitter.ShapeHeight * 0.5f;
                DrawWireCircle(center + new Vector3(0, 0, halfH), emitter.ShapeRadius, Vector3.UnitX, Vector3.UnitY, col);
                DrawWireCircle(center - new Vector3(0, 0, halfH), emitter.ShapeRadius, Vector3.UnitX, Vector3.UnitY, col);
                for (int i = 0; i < 4; i++)
                {
                    float a = i * (MathF.PI * 0.5f);
                    Vector3 radial = new(MathF.Cos(a) * emitter.ShapeRadius, MathF.Sin(a) * emitter.ShapeRadius, 0f);
                    primitives.AddLine(center + radial - new Vector3(0, 0, halfH), center + radial + new Vector3(0, 0, halfH), col, BatchedPrimitives.NoHitId);
                }
                break;
            }

            case VfxSpawnShapeType.Cone:
            {
                float topR = emitter.ShapeRadius + (emitter.ShapeHeight * MathF.Tan(emitter.ConeAngleDegrees * (MathF.PI / 180f)));
                DrawWireCircle(center, Math.Max(1f, emitter.ShapeRadius), Vector3.UnitX, Vector3.UnitY, col);
                DrawWireCircle(center + new Vector3(0, 0, emitter.ShapeHeight), topR, Vector3.UnitX, Vector3.UnitY, col);
                for (int i = 0; i < 4; i++)
                {
                    float a = i * (MathF.PI * 0.5f);
                    Vector3 b = new(MathF.Cos(a) * emitter.ShapeRadius, MathF.Sin(a) * emitter.ShapeRadius, 0f);
                    Vector3 t = new(MathF.Cos(a) * topR, MathF.Sin(a) * topR, emitter.ShapeHeight);
                    primitives.AddLine(center + b, center + t, col, BatchedPrimitives.NoHitId);
                }
                break;
            }
        }
    }

    private void DrawWireBox(Vector3 min, Vector3 max, Vector4 color)
    {
        Vector3[] c =
        [
            new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z),
            new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z),
            new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z),
            new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z)
        ];
        int[] edges = [0, 1, 1, 2, 2, 3, 3, 0, 4, 5, 5, 6, 6, 7, 7, 4, 0, 4, 1, 5, 2, 6, 3, 7];
        for (int i = 0; i < edges.Length; i += 2)
        {
            primitives.AddLine(c[edges[i]], c[edges[i + 1]], color, BatchedPrimitives.NoHitId);
        }
    }

    private void DrawWireRectZ(Vector3 center, float hx, float hy, Vector4 color)
    {
        Vector3 p0 = center + new Vector3(-hx, -hy, 0);
        Vector3 p1 = center + new Vector3(hx, -hy, 0);
        Vector3 p2 = center + new Vector3(hx, hy, 0);
        Vector3 p3 = center + new Vector3(-hx, hy, 0);
        primitives.AddLine(p0, p1, color, BatchedPrimitives.NoHitId);
        primitives.AddLine(p1, p2, color, BatchedPrimitives.NoHitId);
        primitives.AddLine(p2, p3, color, BatchedPrimitives.NoHitId);
        primitives.AddLine(p3, p0, color, BatchedPrimitives.NoHitId);
    }

    private void DrawWireCircle(Vector3 center, float radius, Vector3 axisA, Vector3 axisB, Vector4 color)
    {
        const int segments = 28;
        Vector3 prev = center + (axisA * radius);
        for (int i = 1; i <= segments; i++)
        {
            float angle = (i / (float)segments) * MathF.Tau;
            Vector3 next = center + (axisA * (MathF.Cos(angle) * radius)) + (axisB * (MathF.Sin(angle) * radius));
            primitives.AddLine(prev, next, color, BatchedPrimitives.NoHitId);
            prev = next;
        }
    }
}
