using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.Packages;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace LegendaryExplorer.UserControls.SharedToolControls;

public partial class AnimationPreviewControl
{
    private ModelPreview<LEVertex> _gameShaderPreview;
    private WorldVertex[] _skeletonVertices = [];
    private float[] _skeletonFloatBuffer = [];
    private (int Parent, int Child)[] _skeletonBonePairs = [];
    private Buffer _skeletonVertexBuffer;
    private int _gameShaderLoadGeneration;
    private bool _loadingShaders;
    private bool _pendingEmptyCaches;
    private bool _disposed;

    private bool _renderWireframe;
    public bool RenderWireframe
    {
        get => _renderWireframe;
        set
        {
            if (!SetProperty(ref _renderWireframe, value)) return;
            if (value && RenderGameShader)
            {
                UpdateSkinningOneShot();
            }
        }
    }

    private bool _showSkeleton;
    public bool ShowSkeleton
    {
        get => _showSkeleton;
        set
        {
            if (!SetProperty(ref _showSkeleton, value)) return;
            if (value) UpdateSkeletonPreview();
            else DisposeSkeletonPreview();
        }
    }

    private bool _renderGameShader;
    public bool RenderGameShader
    {
        get => _renderGameShader;
        set
        {
            if (!SetProperty(ref _renderGameShader, value)) return;
            if (value)
            {
                if (_gameShaderPreview != null)
                {
                    UpdateSkinningOneShot();
                }
                QueueGameShaderPreview();
            }
            else
            {
                ++_gameShaderLoadGeneration;
                IsGameShaderLoading = false;
                GameShaderStatus = null;
                UpdateSkinningOneShot();
            }
        }
    }

    private bool _isGameShaderLoading;
    public bool IsGameShaderLoading
    {
        get => _isGameShaderLoading;
        private set
        {
            if (SetProperty(ref _isGameShaderLoading, value))
                OnPropertyChanged(nameof(CanUseGameShaders));
        }
    }

    private string _gameShaderStatus;
    public string GameShaderStatus
    {
        get => _gameShaderStatus;
        private set => SetProperty(ref _gameShaderStatus, value);
    }

    public bool CanUseGameShaders => !_disposed && !IsGameShaderLoading && _skm?.Export?.Game.IsMEGame() == true;
    internal Task GameShaderLoadingTask { get; private set; } = Task.CompletedTask;

    private void QueueGameShaderPreview()
    {
        if (!RenderGameShader || _disposed || _skm == null || !_meshContext.IsReady) return;
        bool needsPreview = _gameShaderPreview == null
            || _additionalMeshComponents.Values.Any(component => component.GameShaderPreview == null);
        if (!needsPreview && !_meshContext.HasPendingGameShaderLoads) return;
        if (_loadingShaders)
        {
            // Do not mutate _meshContext caches/shader queue while LoadPendingGameShaders() is running
            // on a background thread; LoadGameShaderPreviewAsync re-checks pending previews when done.
            return;
        }
        GameShaderLoadingTask = LoadGameShaderPreviewAsync();
    }

    private void EnsureGameShaderPreviewsCreated()
    {
        if (_skm is null || !_skm.Export.Game.IsMEGame()) return;
        _gameShaderPreview ??= new ModelPreview<LEVertex>(_meshContext, _skm, loadOnlyFirstLod: true);
        foreach (PreviewMeshComponent component in _additionalMeshComponents.Values)
            component.GameShaderPreview ??= new ModelPreview<LEVertex>(_meshContext, component.Mesh, loadOnlyFirstLod: true);
        UpdateSkinningOneShot();
    }

    private async Task LoadGameShaderPreviewAsync()
    {
        var mesh = _skm;
        if (_disposed || _loadingShaders || mesh is null || !mesh.Export.Game.IsMEGame()) return;
        int generation = ++_gameShaderLoadGeneration;
        _loadingShaders = true;
        IsGameShaderLoading = true;
        GameShaderStatus = "Loading in-game shaders...";
        try
        {
            // Creating the previews queues their materials' game shaders; loading them (shader-cache scanning
            // and shader creation) is expensive, so it runs off the UI thread.
            EnsureGameShaderPreviewsCreated();
            while (_meshContext.HasPendingGameShaderLoads)
            {
                try
                {
                    await Task.Run(() => _meshContext.LoadPendingGameShaders()).ConfigureAwait(true);
                }
                catch (AggregateException ex)
                {
                    // Materials whose shaders failed fall back to LEX's shader when rendered
                    System.Diagnostics.Debug.WriteLine($"Failed to load some game shaders: {ex}");
                }
                if (_disposed || generation != _gameShaderLoadGeneration || !ReferenceEquals(mesh, _skm))
                {
                    break;
                }
            }
            if (!_disposed && generation == _gameShaderLoadGeneration && ReferenceEquals(mesh, _skm))
            {
                GameShaderStatus = null;
            }
        }
        catch (Exception ex)
        {
            if (!_disposed && generation == _gameShaderLoadGeneration)
                ReportGameShaderFailure(ex);
        }
        finally
        {
            _loadingShaders = false;
            if (generation == _gameShaderLoadGeneration)
                IsGameShaderLoading = false;
        }
        if (_disposed)
        {
            SceneViewer?.Dispose();
            return;
        }
        if (_pendingEmptyCaches)
        {
            _pendingEmptyCaches = false;
            if (_skm is null)
            {
                _meshContext.EmptyCaches();
                return;
            }
        }
        if (RenderGameShader && _skm is not null && _meshContext.IsReady
            && (_gameShaderPreview == null
                || _additionalMeshComponents.Values.Any(component => component.GameShaderPreview == null)
                || _meshContext.HasPendingGameShaderLoads))
        {
            GameShaderLoadingTask = LoadGameShaderPreviewAsync();
        }
    }

    private void ReportGameShaderFailure(Exception exception)
    {
        RenderGameShader = false;
        GameShaderStatus = $"Could not preview in-game shaders: {exception.Message}";
        _gameShaderPreview?.Dispose();
        _gameShaderPreview = null;
        foreach (PreviewMeshComponent component in _additionalMeshComponents.Values)
        {
            component.GameShaderPreview?.Dispose();
            component.GameShaderPreview = null;
        }
    }

    private void ResetRenderingMesh()
    {
        ++_gameShaderLoadGeneration;
        IsGameShaderLoading = false;
        GameShaderStatus = null;
        _gameShaderPreview?.Dispose();
        _gameShaderPreview = null;
        _skeletonBonePairs = [];
        DisposeSkeletonPreview();
    }

    private void DisposeSkeletonPreview()
    {
        _skeletonVertexBuffer?.Dispose();
        _skeletonVertexBuffer = null;
        _skeletonVertices = [];
        _skeletonFloatBuffer = [];
    }

    private void RebuildSkeletonBonePairs()
    {
        if (_skm?.RefSkeleton is not { Length: > 1 } bones)
        {
            _skeletonBonePairs = [];
            return;
        }

        var pairs = new List<(int Parent, int Child)>(bones.Length - 1);
        for (int bone = 1; bone < bones.Length; bone++)
        {
            int parent = bones[bone].ParentIndex;
            if (parent < 0 || parent >= bone) continue;
            pairs.Add((parent, bone));
        }
        _skeletonBonePairs = pairs.ToArray();
    }

    private void UpdateSkeletonPreview(Matrix4x4[] precomputedTransforms = null)
    {
        if (!ShowSkeleton || _disposed || !_meshContext.IsReady || _skm == null) return;
        if (_skeletonBonePairs.Length == 0)
        {
            DisposeSkeletonPreview();
            return;
        }

        Matrix4x4[] transforms = precomputedTransforms;
        if (transforms == null)
        {
            if (_animPlayer != null)
            {
                _animPlayer.ComputeSkinningMatrices();
                transforms = _animPlayer.BoneComponentSpaceTransforms;
            }
            else
            {
                var bindPlayer = new LegendaryExplorerCore.Unreal.Animation.AnimSequencePlayer(_skm);
                transforms = bindPlayer.BoneComponentSpaceTransforms;
            }
        }
        if (transforms == null || transforms.Length < _skm.RefSkeleton.Length) return;

        int vertexCount = _skeletonBonePairs.Length * 2;
        if (_skeletonVertices.Length != vertexCount)
        {
            _skeletonVertices = new WorldVertex[vertexCount];
        }

        for (int i = 0; i < _skeletonBonePairs.Length; i++)
        {
            (int parent, int child) = _skeletonBonePairs[i];
            _skeletonVertices[i * 2] = BoneVertex(transforms[parent]);
            _skeletonVertices[i * 2 + 1] = BoneVertex(transforms[child]);
        }

        int floatsPerVertex = WorldVertex.Stride / sizeof(float);
        int floatCount = vertexCount * floatsPerVertex;
        if (_skeletonFloatBuffer.Length != floatCount)
        {
            _skeletonFloatBuffer = new float[floatCount];
        }

        Span<float> floatSpan = _skeletonFloatBuffer;
        for (int vertex = 0; vertex < vertexCount; vertex++)
            _skeletonVertices[vertex].ToFloats(floatSpan.Slice(vertex * floatsPerVertex, floatsPerVertex));

        int byteSize = floatCount * sizeof(float);
        if (_skeletonVertexBuffer?.Description.SizeInBytes == byteSize)
            _meshContext.ImmediateContext.UpdateSubresource(_skeletonFloatBuffer, _skeletonVertexBuffer);
        else
        {
            _skeletonVertexBuffer?.Dispose();
            _skeletonVertexBuffer = Buffer.Create(_meshContext.Device, BindFlags.VertexBuffer, _skeletonFloatBuffer);
        }

        // The renderer draws in Unreal space. A unit normal gives full brightness in the shader's lambert term
        static WorldVertex BoneVertex(Matrix4x4 transform) => new(transform.Translation, new Vector4(1, 1, 1, 0), Vector2.Zero);
    }

    private static readonly RenderPass[] RenderPasses = [RenderPass.Base, RenderPass.Hair, RenderPass.Lighting, RenderPass.Decals, RenderPass.Translucent];

    private void RenderMaterialPreviews()
    {
        _meshContext.UseGameShaders = RenderGameShader;
        _meshContext.RenderPasses(RenderPasses, pass =>
        {
            if (RenderGameShader && _gameShaderPreview != null)
                _gameShaderPreview.Render(pass, _meshContext, 0);
            else
                _meshPreview.Render(pass, _meshContext, 0);
            foreach (PreviewMeshComponent component in _additionalMeshComponents.Values)
            {
                if (RenderGameShader && component.GameShaderPreview != null)
                    component.GameShaderPreview.Render(pass, _meshContext, 0);
                else
                    component.Preview.Render(pass, _meshContext, 0);
            }
        });
    }

    private void RenderWireframePreview(ModelPreview<WorldVertex> preview)
    {
        if (preview is not { LODs.Count: > 0 }) return;
        _meshContext.RenderMeshAsWireframe(preview.LODs[0].Mesh);
    }

    private void RenderSkeletonPreview()
    {
        if (_skeletonVertexBuffer == null || _skeletonVertices.Length == 0) return;
        DeviceContext context = _meshContext.ImmediateContext;
        _meshContext.ClearDepthBuffer();
        _meshContext.Wireframe = false;
        _meshContext.DefaultEffect.PrepDraw(context, _meshContext.AlphaBlendState, _meshContext.GetWorldConstants(Matrix4x4.Identity));
        context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(_skeletonVertexBuffer, WorldVertex.Stride, 0));
        context.InputAssembler.PrimitiveTopology = PrimitiveTopology.LineList;
        context.PixelShader.SetShaderResource(0, _meshContext.WhiteTexView);
        try { context.Draw(_skeletonVertices.Length, 0); }
        finally { context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList; }
    }
}
