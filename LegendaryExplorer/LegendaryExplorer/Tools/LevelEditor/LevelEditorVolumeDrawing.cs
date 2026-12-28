using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using Point = System.Windows.Point;
using ShaderFlags = LegendaryExplorer.Tools.LevelEditor.Scene3D.RenderContext.ShaderFlags;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.LevelEditor;

public partial class LevelEditor
{
    public VolumeDrawSettings VolumeDrawing { get; } = new();
    private readonly List<Vector2> _volumeCorners = [];
    private readonly Stack<Vector2[]> _volumeDrawHistory = new();
    private OpenLevelFile _volumeDrawFile;
    private Vector3 _volumeSurfaceNormal = Vector3.UnitZ;
    private bool _isDrawingVolume, _pickVolumeSurface, _volumeDraftValid;
    private int _volumeDrag = -1;
    private bool _volumeDragMoved;
    private int _volumeSelectedCorner = -1;
    private int _volumeHoverCorner = -1, _volumeHoverEdge = -1;
    private bool _volumeHoverHeight;
    private DepthStencilState _volumeXrayState;
    private string _volumeDrawStatus;
    public bool IsDrawingVolume { get => _isDrawingVolume; private set => SetProperty(ref _isDrawingVolume, value); }
    public bool CanFinishVolume => IsDrawingVolume && _volumeDraftValid && !IsBusy;
    public bool HasSelectedVolumeCorner => IsDrawingVolume && !IsEditingVolume && _volumeSelectedCorner >= 0 && _volumeSelectedCorner < _volumeCorners.Count;
    public string VolumeDrawTarget => _volumeDrawFile?.FileName;
    public string VolumeDrawStatus { get => _volumeDrawStatus; private set => SetProperty(ref _volumeDrawStatus, value); }

    private void DrawVolume_Click(object sender, RoutedEventArgs e)
    {
        if (IsDrawingVolume) { CancelVolumeDrawing(); return; }
        Vector3 defaultOrigin = SelectedActor?.Location
            ?? RenderContext.Camera.EyePosition + GetVolumeCameraForward(RenderContext.Camera) * 500;
        BeginVolumeDrawing(defaultOrigin);
    }

    private void BeginVolumeDrawing(Vector3 origin)
    {
        if (IsBusy || ActiveFile is not { } file) return;
        if (file.IsReadOnly)
        {
            MessageBox.Show(this, $"{file.FileName} is read-only. Unlock it or select a writable level to draw a volume.", "Draw volume");
            return;
        }
        if (!file.Package.Game.IsLEGame())
        {
            MessageBox.Show(this, "Drawing placed volumes with cooked collision is currently available for Legendary Edition levels.", "Draw volume");
            return;
        }
        CloseLevelLiveMaterialEditor();
        _volumeDrawFile = file;
        _volumeCorners.Clear();
        _volumeDrawHistory.Clear();
        _volumeDrag = -1;
        _volumeDragMoved = false;
        _volumeSelectedCorner = -1;
        _volumeHoverCorner = -1;
        _volumeHoverEdge = -1;
        _volumeHoverHeight = false;
        _pickVolumeSurface = false;
        _volumeSurfaceNormal = Vector3.UnitZ;
        VolumeDrawing.SetOrigin(origin);
        IsDrawingVolume = true;
        NotifyVolumeEditMode();
        OnPropertyChanged(nameof(HasSelectedVolumeCorner));
        OnPropertyChanged(nameof(VolumeDrawTarget));
        RebuildVolumeDraft();
        SceneViewer.Focus();
        SceneViewer.MarkRenderDirty();
    }

    private void CancelVolumeDrawing()
    {
        _volumeDrag = -1;
        _volumeDragMoved = false;
        _volumeSelectedCorner = -1;
        _volumeHoverCorner = -1;
        _volumeHoverEdge = -1;
        _volumeHoverHeight = false;
        if (SceneViewer.IsMouseCaptured) SceneViewer.ReleaseMouseCapture();
        _volumeCorners.Clear();
        _volumeDrawHistory.Clear();
        _volumeDrawFile = null;
        _pickVolumeSurface = false;
        _volumeDraftValid = false;
        _volumeEdit = null;
        _volumeEditVertex = -1;
        IsDrawingVolume = false;
        NotifyVolumeEditMode();
        OnPropertyChanged(nameof(HasSelectedVolumeCorner));
        OnPropertyChanged(nameof(CanFinishVolume));
        SceneViewer.MarkRenderDirty();
    }

    private void CancelVolumeDrawing_Click(object sender, RoutedEventArgs e) => CancelVolumeDrawing();
    private void VolumeDrawingSettingsChanged(object sender, PropertyChangedEventArgs e) { if (IsDrawingVolume) RebuildVolumeDraft(); }

    private void SaveVolumeDrawUndo() => _volumeDrawHistory.Push(_volumeCorners.ToArray());

    private void SetSelectedVolumeCorner(int index)
    {
        _volumeSelectedCorner = index >= 0 && index < _volumeCorners.Count ? index : -1;
        OnPropertyChanged(nameof(HasSelectedVolumeCorner));
    }

    private void RebuildVolumeDraft()
    {
        if (_volumeEdit != null) { RebuildVolumeEdit(); return; }
        _volumeDraftValid = false;
        if (_volumeSelectedCorner >= _volumeCorners.Count) SetSelectedVolumeCorner(_volumeCorners.Count - 1);
        try
        {
            if (string.IsNullOrWhiteSpace(VolumeDrawing.Name) || VolumeDrawing.Name.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
                throw new ArgumentException("Use a volume name containing letters, numbers and underscores.");
            if (!float.IsFinite(VolumeDrawing.Step) || VolumeDrawing.Step < 0.01f || VolumeDrawing.Step > 100000)
                throw new ArgumentException("Grid spacing must be between 0.01 and 100000 units.");
            _ = VolumeDrawing.GetPlane(_volumeSurfaceNormal).Extrude(_volumeCorners, VolumeDrawing.Height);
            _volumeDraftValid = true;
            VolumeDrawStatus = $"{_volumeCorners.Count} corners. Drag corners, click + on an edge (or Shift+click) to insert between corners, Delete removes selected. Enter creates; Esc cancels.";
        }
        catch (ArgumentException exception) { VolumeDrawStatus = exception.Message; }
        OnPropertyChanged(nameof(CanFinishVolume));
        SceneViewer.MarkRenderDirty();
    }

    private void UndoVolumeCorner_Click(object sender, RoutedEventArgs e)
    {
        if (_volumeEdit != null) { _volumeEdit.Undo(); SelectVolumeVertex(_volumeEditVertex); RebuildVolumeDraft(); return; }
        if (_volumeDrawHistory.TryPop(out Vector2[] previous))
        {
            _volumeCorners.Clear();
            _volumeCorners.AddRange(previous);
            SetSelectedVolumeCorner(_volumeSelectedCorner < _volumeCorners.Count ? _volumeSelectedCorner : _volumeCorners.Count - 1);
            RebuildVolumeDraft();
        }
    }

    private void RemoveVolumeCorner_Click(object sender, RoutedEventArgs e) => RemoveSelectedVolumeCorner();

    private void RemoveSelectedVolumeCorner()
    {
        if (_volumeEdit != null || _volumeSelectedCorner < 0 || _volumeSelectedCorner >= _volumeCorners.Count) return;
        SaveVolumeDrawUndo();
        int removed = _volumeSelectedCorner;
        _volumeCorners.RemoveAt(removed);
        SetSelectedVolumeCorner(_volumeCorners.Count > 0 ? Math.Min(removed, _volumeCorners.Count - 1) : -1);
        RebuildVolumeDraft();
    }

    private void PickVolumeSurface_Click(object sender, RoutedEventArgs e)
    {
        _pickVolumeSurface = true;
        VolumeDrawStatus = "Click a surface in the loaded level to position the work plane. Choose Surface to align it with that face.";
        SceneViewer.Focus();
    }

    private void VolumeAtSelection_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedActor != null) VolumeDrawing.SetOrigin(SelectedActor.GetBounds().Origin);
    }

    private void VolumeDrawing_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsDrawingVolume || Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox) return;
        if (e.Key == Key.Escape) { CancelVolumeDrawing(); e.Handled = true; }
        else if (e.Key == Key.Delete) { RemoveSelectedVolumeCorner(); e.Handled = true; }
        else if (e.Key == Key.Enter) { FinishVolumeDrawing_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Back || e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        { UndoVolumeCorner_Click(sender, e); e.Handled = true; }
    }

    internal static Vector3 GetVolumeCameraForward(SceneCamera camera) => camera.IsOrthographic ? -Vector3.UnitZ : camera.CameraForward;

    private (Vector3 Origin, Vector3 Direction) VolumeRay(Point pixel)
        => GetVolumeDrawingRay(RenderContext.Camera, SceneViewer.ActualWidth, SceneViewer.ActualHeight, pixel);

    internal static (Vector3 Origin, Vector3 Direction) GetVolumeDrawingRay(SceneCamera camera, double width, double height, Point pixel)
    {
        float scaleX = MathF.Max(camera.ViewportNdcScale.X, 0.0001f);
        float scaleY = MathF.Max(camera.ViewportNdcScale.Y, 0.0001f);
        float x = (float)(2 * pixel.X / Math.Max(width, 1) - 1) / scaleX;
        float y = (float)(1 - 2 * pixel.Y / Math.Max(height, 1)) / scaleY;
        if (camera.IsOrthographic)
        {
            // Orthographic (Top Down) view looks straight down -Z using OrthoScreenAxes, ignoring saved perspective Pitch/Yaw.
            var (right, up) = camera.OrthoScreenAxes;
            return (camera.Position + right * (x * camera.OrthoWidth / 2)
                    + up * (y * camera.OrthoWidth / MathF.Max(camera.aspect, 0.001f) / 2), -Vector3.UnitZ);
        }
        Matrix4x4 view = camera.ViewMatrix;
        Vector3 rightAxis = new(view.M11, view.M21, view.M31);
        Vector3 upAxis = new(view.M12, view.M22, view.M32);
        Vector3 forwardAxis = new(view.M13, view.M23, view.M33);
        float tangent = MathF.Tan(camera.FOV / 2);
        return (camera.EyePosition, Vector3.Normalize(forwardAxis + rightAxis * (x * tangent * camera.aspect) + upAxis * (y * tangent)));
    }

    internal static int FindNearestEdgeInsertIndex(IReadOnlyList<Vector2> corners, Vector2 point)
    {
        if (corners == null || corners.Count < 2) return corners?.Count ?? 0;
        if (corners.Count == 2) return 1;
        int bestEdge = corners.Count - 1;
        float bestDistSq = float.PositiveInfinity;
        for (int i = 0; i < corners.Count; i++)
        {
            Vector2 a = corners[i];
            Vector2 b = corners[(i + 1) % corners.Count];
            Vector2 ab = b - a;
            float lenSq = ab.LengthSquared();
            float t = lenSq > 1e-10f ? Math.Clamp(Vector2.Dot(point - a, ab) / lenSq, 0f, 1f) : 0f;
            float distSq = Vector2.DistanceSquared(point, a + ab * t);
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestEdge = i;
            }
        }
        return bestEdge + 1;
    }

    private int VolumeEdgeCount => _volumeCorners.Count < 2 ? 0 : _volumeCorners.Count == 2 ? 1 : _volumeCorners.Count;

    private Vector2 VolumeEdgeMidpoint(int edgeIndex)
        => (_volumeCorners[edgeIndex] + _volumeCorners[(edgeIndex + 1) % _volumeCorners.Count]) * 0.5f;

    private bool ProjectVolumePoint(Vector3 world, out Point point)
    {
        Vector4 p = Vector4.Transform(new Vector4(world, 1), RenderContext.Camera.ViewProjectionMatrix);
        point = default;
        if (p.W <= 0.00001f || !float.IsFinite(p.W)) return false;
        if (RenderContext.Camera.IsOrthographic && (p.Z < 0 || p.Z > p.W)) return false;
        point = new Point((p.X / p.W + 1) * SceneViewer.ActualWidth / 2, (1 - p.Y / p.W) * SceneViewer.ActualHeight / 2);
        return true;
    }

    private Vector2 VolumeHeightCorner => _volumeCorners.Count == 0 ? Vector2.Zero
        : _volumeCorners.Aggregate(Vector2.Zero, (sum, p) => sum + p) / _volumeCorners.Count;

    private bool CanDragHeightHandle(ModelDrawingPlane plane, Vector3 rayDirection)
        => _volumeCorners.Count >= 3 && MathF.Abs(Vector3.Dot(plane.Normal, rayDirection)) < 0.995f;

    private int HitTestVolumeCorner(ModelDrawingPlane plane, Point pixel, double maxDistance = 12)
    {
        int best = -1;
        double bestDistance = maxDistance;
        for (int i = 0; i < _volumeCorners.Count; i++)
        {
            if (!ProjectVolumePoint(plane.Point(_volumeCorners[i]), out Point projected)) continue;
            double distance = (projected - pixel).Length;
            if (distance < bestDistance) { bestDistance = distance; best = i; }
        }
        return best;
    }

    private int HitTestVolumeEdgeMidpoint(ModelDrawingPlane plane, Point pixel, double maxDistance = 11)
    {
        int edgeCount = VolumeEdgeCount;
        int best = -1;
        double bestDistance = maxDistance;
        for (int i = 0; i < edgeCount; i++)
        {
            if (!ProjectVolumePoint(plane.Point(VolumeEdgeMidpoint(i)), out Point projected)) continue;
            double distance = (projected - pixel).Length;
            if (distance < bestDistance) { bestDistance = distance; best = i; }
        }
        return best;
    }

    private bool HitTestVolumeHeightHandle(ModelDrawingPlane plane, Vector3 rayDirection, Point pixel, double maxDistance = 12)
        => CanDragHeightHandle(plane, rayDirection)
           && ProjectVolumePoint(plane.Point(VolumeHeightCorner, VolumeDrawing.Height), out Point heightPixel)
           && (heightPixel - pixel).Length < maxDistance;

    private bool VolumeDrawingMouseDown(MouseButtonEventArgs e)
    {
        if (!IsDrawingVolume || e.ChangedButton != MouseButton.Left) return false;
        e.Handled = true;
        SceneViewer.Focus();
        Point pixel = e.GetPosition(SceneViewer);
        var ray = VolumeRay(pixel);
        if (_volumeEdit != null) { BeginVolumeVertexDrag(pixel, ray.Origin, ray.Direction); return true; }
        if (_pickVolumeSurface)
        {
            float nearest = float.PositiveInfinity;
            Vector3 hit = default, normal = default;
            foreach (var actor in Actors.Where(RenderContext.IsActorVisible))
                foreach (var component in actor.Components.OfType<MeshComponentProxy>())
                    if (component.TryGetDrawingSurfaceHit(ray.Origin, ray.Direction, out Vector3 p, out Vector3 n, out float distance) && distance < nearest)
                    { nearest = distance; hit = p; normal = n; }
            if (float.IsFinite(nearest))
            {
                _volumeSurfaceNormal = normal;
                VolumeDrawing.SetOrigin(hit);
                _pickVolumeSurface = false;
                RebuildVolumeDraft();
            }
            else VolumeDrawStatus = "No mesh surface under the cursor. Click visible level geometry or enter the work-plane position.";
            return true;
        }
        try
        {
            var plane = VolumeDrawing.GetPlane(_volumeSurfaceNormal);
            int hitCorner = HitTestVolumeCorner(plane, pixel);
            if (hitCorner >= 0)
            {
                SaveVolumeDrawUndo();
                _volumeDrag = hitCorner;
                _volumeDragMoved = false;
                SetSelectedVolumeCorner(hitCorner);
                SceneViewer.MarkRenderDirty();
            }
            else if (HitTestVolumeHeightHandle(plane, ray.Direction, pixel))
            {
                _volumeDrag = -2;
                _volumeDragMoved = false;
            }
            else
            {
                int hitEdge = HitTestVolumeEdgeMidpoint(plane, pixel);
                if (hitEdge >= 0)
                {
                    if (_volumeCorners.Count >= 64) { VolumeDrawStatus = "Maximum 64 corners. Drag a corner, delete one, or undo."; return true; }
                    SaveVolumeDrawUndo();
                    Vector2 midpoint = VolumeEdgeMidpoint(hitEdge);
                    int insertAt = hitEdge + 1;
                    _volumeCorners.Insert(insertAt, midpoint);
                    SetSelectedVolumeCorner(insertAt);
                    _volumeDrag = insertAt;
                    _volumeDragMoved = true;
                    RebuildVolumeDraft();
                }
                else
                {
                    if (_volumeCorners.Count >= 64) { VolumeDrawStatus = "Maximum 64 corners. Drag a corner, delete one, or undo."; return true; }
                    if (!plane.IntersectRay(ray.Origin, ray.Direction, out Vector2 corner))
                    { VolumeDrawStatus = "The work plane is edge-on or behind the camera. Move the camera or change the plane."; return true; }
                    if (VolumeDrawing.Snap) corner = ModelDrawingPlane.Snap(corner, VolumeDrawing.Step);
                    SaveVolumeDrawUndo();
                    if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && _volumeCorners.Count >= 2)
                    {
                        int insertAt = FindNearestEdgeInsertIndex(_volumeCorners, corner);
                        _volumeCorners.Insert(insertAt, corner);
                        SetSelectedVolumeCorner(insertAt);
                        _volumeDrag = insertAt;
                    }
                    else
                    {
                        _volumeCorners.Add(corner);
                        SetSelectedVolumeCorner(_volumeCorners.Count - 1);
                        _volumeDrag = _volumeCorners.Count - 1;
                    }
                    _volumeDragMoved = true;
                    RebuildVolumeDraft();
                }
            }
            SceneViewer.CaptureMouse();
        }
        catch (ArgumentException exception) { VolumeDrawStatus = exception.Message; }
        return true;
    }

    private void VolumeDrawing_MouseMove(object sender, MouseEventArgs e)
    {
        if (!IsDrawingVolume) return;
        if (_volumeDrag == -1)
        {
            if (_volumeEdit == null && !_pickVolumeSurface) UpdateVolumeHover(e.GetPosition(SceneViewer));
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndVolumeDrag();
            return;
        }
        e.Handled = true;
        try
        {
            var ray = VolumeRay(e.GetPosition(SceneViewer));
            if (_volumeEdit != null) { MoveVolumeVertex(ray.Origin, ray.Direction); return; }
            var plane = VolumeDrawing.GetPlane(_volumeSurfaceNormal);
            if (_volumeDrag == -2)
            {
                Vector3 difference = plane.Point(VolumeHeightCorner) - ray.Origin;
                float b = Vector3.Dot(plane.Normal, ray.Direction), denominator = 1 - b * b;
                if (denominator > 0.0001f)
                {
                    float height = (b * Vector3.Dot(ray.Direction, difference) - Vector3.Dot(plane.Normal, difference)) / denominator;
                    if (VolumeDrawing.Snap) height = MathF.Round(height / VolumeDrawing.Step) * VolumeDrawing.Step;
                    VolumeDrawing.Height = MathF.Max(height, 0.1f);
                    _volumeDragMoved = true;
                }
            }
            else if (_volumeDrag >= 0 && _volumeDrag < _volumeCorners.Count && plane.IntersectRay(ray.Origin, ray.Direction, out Vector2 corner))
            {
                Vector2 updated = VolumeDrawing.Snap ? ModelDrawingPlane.Snap(corner, VolumeDrawing.Step) : corner;
                if (updated != _volumeCorners[_volumeDrag])
                {
                    _volumeCorners[_volumeDrag] = updated;
                    _volumeDragMoved = true;
                    RebuildVolumeDraft();
                }
            }
        }
        catch (ArgumentException exception) { VolumeDrawStatus = exception.Message; }
    }

    private void UpdateVolumeHover(Point pixel)
    {
        int newCorner = -1, newEdge = -1;
        bool newHeight = false;
        try
        {
            var plane = VolumeDrawing.GetPlane(_volumeSurfaceNormal);
            var ray = VolumeRay(pixel);
            newCorner = HitTestVolumeCorner(plane, pixel);
            if (newCorner < 0)
            {
                newHeight = HitTestVolumeHeightHandle(plane, ray.Direction, pixel);
                if (!newHeight) newEdge = HitTestVolumeEdgeMidpoint(plane, pixel);
            }
        }
        catch (ArgumentException) { /* Invalid plane settings */ }

        if (newCorner != _volumeHoverCorner || newEdge != _volumeHoverEdge || newHeight != _volumeHoverHeight)
        {
            _volumeHoverCorner = newCorner;
            _volumeHoverEdge = newEdge;
            _volumeHoverHeight = newHeight;
            SceneViewer.MarkRenderDirty();
        }
    }

    private void EndVolumeDrag()
    {
        if (_volumeEdit == null && _volumeDrag >= 0 && !_volumeDragMoved && _volumeDrawHistory.Count > 0)
            _volumeDrawHistory.Pop();
        _volumeDrag = -1;
        _volumeDragMoved = false;
        if (SceneViewer.IsMouseCaptured) SceneViewer.ReleaseMouseCapture();
    }

    private bool VolumeDrawingMouseUp(MouseButtonEventArgs e)
    {
        if (!IsDrawingVolume || e.ChangedButton != MouseButton.Left) return false;
        EndVolumeDrag();
        e.Handled = true;
        return true;
    }

    private async void FinishVolumeDrawing_Click(object sender, RoutedEventArgs e)
    {
        if (_volumeEdit != null) { CommitVolumeEdit(); return; }
        if (!CanFinishVolume || _volumeDrawFile is not { IsReadOnly: false } file || !OpenFiles.Contains(file)) return;
        var corners = _volumeCorners.ToArray();
        var plane = VolumeDrawing.GetPlane(_volumeSurfaceNormal);
        string name = VolumeDrawing.Name, kind = VolumeDrawing.ActorClass;
        float height = VolumeDrawing.Height;
        SetBusy("Creating volume model and collision...");
        try
        {
            // Package edits stay on the UI thread, matching the other actor creation tools.
            await Task.Yield();
            if (!OpenFiles.Contains(file) || file.IsReadOnly || _volumeDrawFile != file) return;
            ExportEntry export = DrawnVolumeBuilder.Create(file.LevelExport, name, kind, plane, corners, height,
                RenderContext.PackageCache, centerOrigin: true);
            ActorProxy actor = Actors.FirstOrDefault(a => a.Export == export);
            if (actor == null)
            {
                actor = ActorProxy.Create(this, export) ?? throw new InvalidOperationException("The created volume cannot be displayed.");
                actor.OwningFile = file;
                AddActor(actor);
            }
            if (!ShowVolumes) ShowVolumes = true;
            SelectActor(actor, false);
            file.RecalculateDirty();
            UpdateGlobalDirtyState();
            ClearUndoHistory();
            PruneSelectionHistory();
            CancelVolumeDrawing();
        }
        catch (Exception exception) { VolumeDrawStatus = $"Could not create volume: {exception.Message}"; }
        finally { EndBusy(); OnPropertyChanged(nameof(CanFinishVolume)); SceneViewer.MarkRenderDirty(); }
    }

    private float GetVolumeMarkerSize(Vector3 worldPos, float minSize)
    {
        if (RenderContext.Camera.IsOrthographic)
            return MathF.Max(RenderContext.Camera.OrthoWidth * 0.006f, minSize);
        return MathF.Max(Vector3.Distance(RenderContext.Camera.EyePosition, worldPos) * 0.008f, minSize);
    }

    private void RenderVolumeDrawing()
    {
        if (!IsDrawingVolume || !RenderContext.IsReady) return;
        if (_volumeEdit != null) { RenderVolumeEdit(); return; }
        try
        {
            var plane = VolumeDrawing.GetPlane(_volumeSurfaceNormal);
            float step = VolumeDrawing.Step;
            if (!float.IsFinite(step) || step <= 0) return;
            var lines = new List<WorldVertex>();
            void Line(Vector3 a, Vector3 b, Vector4 color)
            { lines.Add(new WorldVertex(a, color, Vector3.Zero)); lines.Add(new WorldVertex(b, color, Vector3.Zero)); }
            for (int i = -10; i <= 10; i++)
            {
                var grid = new Vector4(0.3f, 0.38f, 0.4f, 1);
                Line(plane.Point(new Vector2(-10 * step, i * step)), plane.Point(new Vector2(10 * step, i * step)), i == 0 ? new Vector4(1, 0.25f, 0.2f, 1) : grid);
                Line(plane.Point(new Vector2(i * step, -10 * step)), plane.Point(new Vector2(i * step, 10 * step)), i == 0 ? new Vector4(0.2f, 1, 0.3f, 1) : grid);
            }
            Vector4 outline = _volumeDraftValid ? new Vector4(0.1f, 0.8f, 1, 1) : new Vector4(1, 0.25f, 0.1f, 1);
            int edgeCount = VolumeEdgeCount;
            for (int i = 0; i < edgeCount; i++)
            {
                int next = (i + 1) % _volumeCorners.Count;
                Vector3 bottomA = plane.Point(_volumeCorners[i]), bottomB = plane.Point(_volumeCorners[next]);
                Vector3 topA = plane.Point(_volumeCorners[i], VolumeDrawing.Height), topB = plane.Point(_volumeCorners[next], VolumeDrawing.Height);
                Line(bottomA, bottomB, outline);
                Line(topA, topB, outline);
                // Edge midpoint '+' handle for inserting a corner between i and next.
                Vector3 mid = plane.Point(VolumeEdgeMidpoint(i));
                bool hovered = i == _volumeHoverEdge;
                float midSize = GetVolumeMarkerSize(mid, MathF.Max(step * 0.12f, 1)) * (hovered ? 1.15f : 0.75f);
                Vector4 midColor = hovered ? new Vector4(0.3f, 1, 0.4f, 1) : new Vector4(0.25f, 0.85f, 0.45f, 0.9f);
                Line(mid - plane.U * midSize, mid + plane.U * midSize, midColor);
                Line(mid - plane.V * midSize, mid + plane.V * midSize, midColor);
                if (hovered) Label(mid, "+");
            }
            for (int i = 0; i < _volumeCorners.Count; i++)
            {
                Vector3 bottom = plane.Point(_volumeCorners[i]), top = plane.Point(_volumeCorners[i], VolumeDrawing.Height);
                Line(bottom, top, outline);
                Vector4 markerColor = i == _volumeHoverCorner
                    ? new Vector4(0.3f, 1, 1, 1)
                    : i == _volumeSelectedCorner ? new Vector4(1, 0.85f, 0.1f, 1) : new Vector4(1, 1, 1, 1);
                Cross(bottom, markerColor);
                Label(bottom, (i + 1).ToString());
            }
            if (_volumeCorners.Count >= 3)
            {
                Vector3 handle = plane.Point(VolumeHeightCorner, VolumeDrawing.Height);
                Vector4 handleColor = _volumeHoverHeight ? new Vector4(1, 1, 0.4f, 1) : new Vector4(1, 0.85f, 0.1f, 1);
                Cross(handle, handleColor);
                Label(handle, $"Height {VolumeDrawing.Height:G5}");
            }
            void Cross(Vector3 p, Vector4 color)
            {
                float size = GetVolumeMarkerSize(p, MathF.Max(step * 0.15f, 1));
                Line(p - plane.U * size, p + plane.U * size, color);
                Line(p - plane.V * size, p + plane.V * size, color);
                Line(p - plane.Normal * size, p + plane.Normal * size, color);
            }
            void Label(Vector3 p, string text)
            {
                if (ProjectVolumePoint(p, out Point screen)) RenderContext.ScreenLabels.Add(new ScreenLabel(
                    (float)(screen.X * RenderContext.Width / Math.Max(SceneViewer.ActualWidth, 1)),
                    (float)(screen.Y * RenderContext.Height / Math.Max(SceneViewer.ActualHeight, 1)), text));
            }
            RenderVolumeLines(lines);
        }
        catch (ArgumentException) { /* Invalid numeric settings are reported in the drawing panel. */ }
    }
    private void RenderVolumeLines(List<WorldVertex> lines)
    {
        if (_volumeXrayState == null) _volumeXrayState = new DepthStencilState(RenderContext.Device, new DepthStencilStateDescription { IsDepthEnabled = false, IsStencilEnabled = false });
        var constants = RenderContext.GetWorldConstants(Matrix4x4.Identity);
        constants.Flags |= ShaderFlags.PrimitiveRendering;
        bool wireframe = RenderContext.Wireframe;
        try
        {
            RenderContext.Wireframe = false;
            if (VolumeDrawing.Xray) RenderContext.ImmediateContext.OutputMerger.SetDepthStencilState(_volumeXrayState);
            RenderContext.DefaultEffect.PrepDraw(RenderContext.ImmediateContext, RenderContext.AlphaBlendState, constants);
            RenderContext.DefaultEffect.PrepPrimitiveBuffers(RenderContext, CollectionsMarshal.AsSpan(lines), [], []);
            RenderContext.DefaultEffect.RenderPrimitives(RenderContext, PrimitiveTopology.LineList, 0, lines.Count);
        }
        finally
        {
            RenderContext.ImmediateContext.OutputMerger.SetDepthStencilState(RenderContext.DefaultDepthState);
            RenderContext.Wireframe = wireframe;
        }
    }
}
