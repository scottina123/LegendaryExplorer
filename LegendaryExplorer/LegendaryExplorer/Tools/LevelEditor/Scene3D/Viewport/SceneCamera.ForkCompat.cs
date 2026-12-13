using System;
using System.Numerics;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.SharpDX;

namespace LegendaryExplorer.Tools.LevelEditor.Scene3D;

/// <summary>
/// Fork camera API on upstream's camera
/// </summary>
public partial class SceneCamera
{
    private float roll;

    /// <summary>
    /// Roll around the view direction, in radians (fork: cinematic camera previews, matinee camera keys). Zero keeps upstream's world-up view
    /// </summary>
    public float Roll
    {
        get => roll;
        set
        {
            roll = value.Wrap(0, MathF.PI * 2);
            if (MathF.Abs(roll) < 1e-6f || MathF.Abs(roll - MathF.PI * 2) < 1e-6f) roll = 0;
            CalcViewMatrix();
        }
    }

    /// <summary>
    /// Fork: half the orthographic view's height in world units. Upstream stores the width (<see cref="OrthoWidth"/>); this converts with <see cref="aspect"/>
    /// </summary>
    public float OrthoSize
    {
        get => OrthoWidth / (2f * MathF.Max(aspect, float.Epsilon));
        set => OrthoWidth = value * 2f * MathF.Max(aspect, float.Epsilon);
    }

    /// <summary>
    /// Fork: the far plane. Upstream's perspective projection has none (infinite reversed Z), so this is the orthographic view's depth range
    /// (<see cref="OrthoDepthRange"/>); setting it doesn't clip perspective views
    /// </summary>
    public float ZFar
    {
        get => OrthoDepthRange;
        set => OrthoDepthRange = value;
    }

    /// <summary>
    /// Scales clip-space X and Y, so the view fills only a centered part of the render target (letterboxing for
    /// <see cref="MeshRenderContext.ConstrainedAspectRatio"/>). One for a view that fills it
    /// </summary>
    internal Vector2 ViewportNdcScale { get; set; } = Vector2.One;

    private Matrix4x4 ApplyViewportScale(Matrix4x4 projection)
    {
        Vector2 scale = ViewportNdcScale;
        if (scale == Vector2.One) return projection;
        //row vectors: clip.x is the dot of the point with column 1, clip.y with column 2
        projection.M11 *= scale.X; projection.M21 *= scale.X; projection.M31 *= scale.X; projection.M41 *= scale.X;
        projection.M12 *= scale.Y; projection.M22 *= scale.Y; projection.M32 *= scale.Y; projection.M42 *= scale.Y;
        return projection;
    }

    /// <summary>
    /// Fork: the ray through a point of the view, from the near plane into the scene. The point is in normalized device coordinates
    /// (-1 to 1, Y up). Depth is reversed with the perspective far plane at infinity, so this unprojects depths 1 (near) and 0.5:
    /// unprojecting depth 0, as a forward-depth ray would, lands at infinity and gives no ray at all
    /// </summary>
    public (Vector3 Origin, Vector3 Direction) GetViewRay(float ndcX, float ndcY)
    {
        if (!Matrix4x4.Invert(ProjectionMatrix, out Matrix4x4 clipToView)) return (EyePosition, CameraForward);
        //unprojected into view space, then turned into the world: inverting the whole view-projection loses precision far from the world origin
        Vector4 near = Vector4.Transform(new Vector4(ndcX, ndcY, 1, 1), clipToView);
        Vector4 far = Vector4.Transform(new Vector4(ndcX, ndcY, 0.5f, 1), clipToView);
        Vector3 nearView = new Vector3(near.X, near.Y, near.Z) / near.W;
        Vector3 farView = new Vector3(far.X, far.Y, far.Z) / far.W;
        //the view is a rotation and a translation, so its inverse rotation is its transpose
        Matrix4x4 view = ViewMatrix;
        Matrix4x4 viewToWorld = Matrix4x4.Transpose(view with { M41 = 0, M42 = 0, M43 = 0 });
        Vector3 origin = Vector3.TransformNormal(nearView - view.Translation, viewToWorld);
        Vector3 direction = Vector3.TransformNormal(farView - nearView, viewToWorld);
        return (origin, direction.LengthSquared() > 0 ? Vector3.Normalize(direction) : CameraForward);
    }

    /// <summary>
    /// Fork: <see cref="GetViewRay(float, float)"/> through a point of a viewport of the given size, such as a mouse position in WPF units
    /// </summary>
    public (Vector3 Origin, Vector3 Direction) GetViewRay(double x, double y, double width, double height)
        => GetViewRay((float)(x / Math.Max(width, 1) * 2 - 1), (float)(1 - y / Math.Max(height, 1) * 2));
}
