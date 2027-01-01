using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;
using SkeletalMesh = LegendaryExplorerCore.Unreal.BinaryConverters.SkeletalMesh;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

/// <summary>
/// Pure math helpers for SkeletalMeshSocket transforms between bone-local space and mesh space.
/// Matches UE3's <c>USkeletalMeshSocket::GetSocketMatrix</c> convention
/// (<c>SocketLocal * BoneToMesh</c> in row-vector form).
/// </summary>
public static class SkeletalMeshSocketMath
{
    public static Matrix4x4[] ComputeBindPoseBoneTransforms(MeshBone[] bones)
    {
        if (bones is null || bones.Length == 0)
        {
            return [];
        }

        var transforms = new Matrix4x4[bones.Length];
        for (int i = 0; i < bones.Length; i++)
        {
            MeshBone bone = bones[i];
            Matrix4x4 local = Matrix4x4.CreateFromQuaternion(bone.Orientation)
                            * Matrix4x4.CreateTranslation(bone.Position);
            transforms[i] = bone.ParentIndex >= 0 && bone.ParentIndex < i
                ? local * transforms[bone.ParentIndex]
                : local;
        }

        return transforms;
    }

    public static Matrix4x4 ComputeSocketWorldMatrix(
        Vector3 relativeLocation,
        Rotator relativeRotation,
        Vector3 relativeScale,
        Matrix4x4 boneToMesh)
    {
        return ActorUtils.ComposeLocalToWorld(relativeLocation, relativeRotation, relativeScale) * boneToMesh;
    }

    public static Matrix4x4 ComputeSocketUnscaledWorldMatrix(
        Vector3 relativeLocation,
        Rotator relativeRotation,
        Matrix4x4 boneToMesh)
    {
        return ActorUtils.ComposeLocalToWorld(relativeLocation, relativeRotation, Vector3.One) * boneToMesh;
    }

    public static Vector3 WorldLocationToRelative(Vector3 worldLocation, Matrix4x4 boneToMesh)
    {
        return Matrix4x4.Invert(boneToMesh, out Matrix4x4 meshToBone)
            ? Vector3.Transform(worldLocation, meshToBone)
            : worldLocation;
    }

    public static Rotator RelativeRotationToWorld(Rotator relativeRotation, Matrix4x4 boneToMesh)
    {
        Matrix4x4 boneRotation = ExtractOrthonormalRotation(boneToMesh);
        return (relativeRotation.ToRotationMatrix() * boneRotation).GetRotator();
    }

    public static Rotator WorldRotationToRelative(Rotator worldRotation, Matrix4x4 boneToMesh)
    {
        Matrix4x4 boneRotation = ExtractOrthonormalRotation(boneToMesh);
        Matrix4x4 relativeMatrix = worldRotation.ToRotationMatrix() * Matrix4x4.Transpose(boneRotation);
        return relativeMatrix.GetRotator();
    }

    private static Matrix4x4 ExtractOrthonormalRotation(Matrix4x4 matrix)
    {
        Matrix4x4 unscaled = matrix.WithoutScaling();
        unscaled.M41 = 0;
        unscaled.M42 = 0;
        unscaled.M43 = 0;
        unscaled.M44 = 1;
        return unscaled;
    }
}

public sealed class SkeletalMeshSocketItem : NotifyPropertyChangedBase, IHitProxy, ITransformWidgetTarget
{
    private readonly MeshRenderer _owner;
    private bool _suppressUpdates;
    private Vector3 _scaleDragStartRelativeScale;

    private NameReference _socketName;
    private string _socketNameText;
    private NameReference _boneName;
    private Vector3 _relativeLocation;
    private Rotator _relativeRotation;
    private Vector3 _relativeScale;
    private SocketPreviewAttachment _previewAttachment;

    internal SkeletalMeshSocketItem(MeshRenderer owner, ExportEntry socketExport)
    {
        _owner = owner;
        SocketExport = socketExport;
        HitID = BatchedPrimitives.NoHitId;
        ReloadFromExport();
    }

    public ExportEntry SocketExport { get; }

    public int HitID { get; set; }
    public int HitPriority => IHitProxy.UIPriority;

    public bool HadRelativeScaleProperty { get; internal set; }

    public NameReference SocketName
    {
        get => _socketName;
        internal set
        {
            if (SetProperty(ref _socketName, value))
            {
                _socketNameText = value.Instanced;
                OnPropertyChanged(nameof(SocketNameText));
                OnPropertyChanged(nameof(DisplayLabel));
            }
        }
    }

    public string SocketNameText
    {
        get => _socketNameText;
        set => SetProperty(ref _socketNameText, value);
    }

    public NameReference BoneName
    {
        get => _boneName;
        internal set
        {
            if (SetProperty(ref _boneName, value))
            {
                OnPropertyChanged(nameof(SelectedBoneName));
                OnPropertyChanged(nameof(IsBoneMissing));
                OnPropertyChanged(nameof(BoneSummary));
                OnPropertyChanged(nameof(MissingBoneMessage));
            }
        }
    }

    public NameReference? SelectedBoneName
    {
        get => _owner.TryMatchMeshBoneName(_boneName, out NameReference matched) ? matched : null;
        set
        {
            if (_suppressUpdates || value is not { } chosen || chosen == _boneName)
            {
                return;
            }

            if (!_owner.TryMatchMeshBoneName(chosen, out NameReference matched))
            {
                return;
            }

            BoneName = matched;
            _owner.CommitSocketChanges(this);
        }
    }

    public bool IsBoneMissing => SelectedBoneName is null;

    public string MissingBoneMessage => IsBoneMissing
        ? $"Current bone \"{(_boneName.Name ?? "None")}\" is not in this mesh's skeleton. Choose a bone from the list."
        : null;

    public string DisplayLabel => string.IsNullOrWhiteSpace(_socketName.Name)
        ? SocketExport.ObjectName.Instanced
        : _socketName.Instanced;

    public string BoneSummary => IsBoneMissing
        ? $"Bone: {_boneName.Instanced} (not on mesh)"
        : $"Bone: {_boneName.Instanced}";

    public string ExportSummary => $"#{SocketExport.UIndex}";

    public SocketPreviewAttachment PreviewAttachment => _previewAttachment;

    public bool HasPreviewAttachment => _previewAttachment is not null;

    public string PreviewAttachmentSummary => _previewAttachment is null
        ? null
        : $"{_previewAttachment.DisplayName} ({_previewAttachment.MeshClassName})";

    public string PreviewAttachmentBadge
    {
        get
        {
            if (_previewAttachment is null) return null;
            string poseTag = _previewAttachment.HasHolsteredPose
                ? (_previewAttachment.IsHolstered ? " [Holstered]" : " [Normal]")
                : string.Empty;
            string hiddenTag = _previewAttachment.IsVisible ? string.Empty : " (hidden)";
            return $"Preview: {_previewAttachment.DisplayName}{poseTag}{hiddenTag}";
        }
    }

    public bool CanToggleWeaponHolstered => _previewAttachment?.HasHolsteredPose == true;

    public bool ShowNoHolsteredPoseHint => _previewAttachment is { IsWeaponMesh: true, HasHolsteredPose: false };

    public bool IsPreviewAttachmentVisible
    {
        get => _previewAttachment?.IsVisible ?? true;
        set
        {
            if (_previewAttachment is null || _previewAttachment.IsVisible == value) return;
            _previewAttachment.IsVisible = value;
            OnPropertyChanged(nameof(IsPreviewAttachmentVisible));
            OnPropertyChanged(nameof(PreviewAttachmentBadge));
            _owner.SceneViewer?.MarkRenderDirty();
        }
    }

    public bool IsPreviewAttachmentNormal
    {
        get => _previewAttachment is not null && !_previewAttachment.IsHolstered;
        set
        {
            if (value) SetPreviewAttachmentHolstered(false);
        }
    }

    public bool IsPreviewAttachmentHolstered
    {
        get => _previewAttachment is not null && _previewAttachment.IsHolstered;
        set
        {
            if (value) SetPreviewAttachmentHolstered(true);
        }
    }

    public void SetPreviewAttachmentHolstered(bool holstered)
    {
        if (_previewAttachment is null || !_previewAttachment.HasHolsteredPose || _previewAttachment.IsHolstered == holstered)
        {
            return;
        }

        _previewAttachment.IsHolstered = holstered;
        _owner.ApplySocketAttachmentPose(_previewAttachment);
        OnPropertyChanged(nameof(IsPreviewAttachmentNormal));
        OnPropertyChanged(nameof(IsPreviewAttachmentHolstered));
        OnPropertyChanged(nameof(PreviewAttachmentBadge));
    }

    internal void SetPreviewAttachment(SocketPreviewAttachment attachment)
    {
        if (ReferenceEquals(_previewAttachment, attachment))
        {
            return;
        }

        _previewAttachment?.Dispose();
        _previewAttachment = attachment;
        NotifyPreviewAttachmentChanged();
    }

    public void ClearPreviewAttachment()
    {
        if (_previewAttachment is null)
        {
            return;
        }

        _previewAttachment.Dispose();
        _previewAttachment = null;
        NotifyPreviewAttachmentChanged();
    }

    private void NotifyPreviewAttachmentChanged()
    {
        OnPropertyChanged(nameof(PreviewAttachment));
        OnPropertyChanged(nameof(HasPreviewAttachment));
        OnPropertyChanged(nameof(PreviewAttachmentSummary));
        OnPropertyChanged(nameof(PreviewAttachmentBadge));
        OnPropertyChanged(nameof(CanToggleWeaponHolstered));
        OnPropertyChanged(nameof(ShowNoHolsteredPoseHint));
        OnPropertyChanged(nameof(IsPreviewAttachmentVisible));
        OnPropertyChanged(nameof(IsPreviewAttachmentNormal));
        OnPropertyChanged(nameof(IsPreviewAttachmentHolstered));
    }

    public Vector3 RelativeLocation
    {
        get => _relativeLocation;
        internal set
        {
            if (SetProperty(ref _relativeLocation, value))
            {
                OnPropertyChanged(nameof(RelativeLocationX));
                OnPropertyChanged(nameof(RelativeLocationY));
                OnPropertyChanged(nameof(RelativeLocationZ));
            }
        }
    }

    public float RelativeLocationX
    {
        get => _relativeLocation.X;
        set => SetLocationComponent(0, value);
    }

    public float RelativeLocationY
    {
        get => _relativeLocation.Y;
        set => SetLocationComponent(1, value);
    }

    public float RelativeLocationZ
    {
        get => _relativeLocation.Z;
        set => SetLocationComponent(2, value);
    }

    public Rotator RelativeRotation
    {
        get => _relativeRotation;
        internal set
        {
            if (SetProperty(ref _relativeRotation, value))
            {
                OnPropertyChanged(nameof(RelativeRotationPitchDeg));
                OnPropertyChanged(nameof(RelativeRotationYawDeg));
                OnPropertyChanged(nameof(RelativeRotationRollDeg));
                OnPropertyChanged(nameof(RelativeRotationUnrealText));
            }
        }
    }

    public float RelativeRotationPitchDeg
    {
        get => _relativeRotation.Pitch.UnrealRotationUnitsToDegrees();
        set => SetRotationComponent(pitchDeg: value);
    }

    public float RelativeRotationYawDeg
    {
        get => _relativeRotation.Yaw.UnrealRotationUnitsToDegrees();
        set => SetRotationComponent(yawDeg: value);
    }

    public float RelativeRotationRollDeg
    {
        get => _relativeRotation.Roll.UnrealRotationUnitsToDegrees();
        set => SetRotationComponent(rollDeg: value);
    }

    public string RelativeRotationUnrealText =>
        $"Unreal units: Pitch {_relativeRotation.Pitch}, Yaw {_relativeRotation.Yaw}, Roll {_relativeRotation.Roll}";

    public Vector3 RelativeScale
    {
        get => _relativeScale;
        internal set
        {
            if (SetProperty(ref _relativeScale, value))
            {
                OnPropertyChanged(nameof(RelativeScaleX));
                OnPropertyChanged(nameof(RelativeScaleY));
                OnPropertyChanged(nameof(RelativeScaleZ));
            }
        }
    }

    public float RelativeScaleX
    {
        get => _relativeScale.X;
        set => SetScaleComponent(0, value);
    }

    public float RelativeScaleY
    {
        get => _relativeScale.Y;
        set => SetScaleComponent(1, value);
    }

    public float RelativeScaleZ
    {
        get => _relativeScale.Z;
        set => SetScaleComponent(2, value);
    }

    public void ReloadFromExport()
    {
        _suppressUpdates = true;
        try
        {
            PropertyCollection props = SocketExport.GetProperties();
            _socketName = props.GetProp<NameProperty>("SocketName")?.Value ?? NameReference.None;
            _socketNameText = _socketName.Instanced;
            _boneName = props.GetProp<NameProperty>("BoneName")?.Value ?? NameReference.None;

            StructProperty locProp = props.GetProp<StructProperty>("RelativeLocation");
            _relativeLocation = locProp is not null ? CommonStructs.GetVector3(locProp) : Vector3.Zero;

            StructProperty rotProp = props.GetProp<StructProperty>("RelativeRotation");
            _relativeRotation = rotProp is not null ? CommonStructs.GetRotator(rotProp) : default;

            StructProperty scaleProp = props.GetProp<StructProperty>("RelativeScale");
            HadRelativeScaleProperty = scaleProp is not null;
            _relativeScale = scaleProp is not null ? CommonStructs.GetVector3(scaleProp) : Vector3.One;
            _scaleDragStartRelativeScale = _relativeScale;

            OnPropertyChanged(nameof(SocketName));
            OnPropertyChanged(nameof(SocketNameText));
            OnPropertyChanged(nameof(DisplayLabel));
            OnPropertyChanged(nameof(BoneName));
            OnPropertyChanged(nameof(SelectedBoneName));
            OnPropertyChanged(nameof(IsBoneMissing));
            OnPropertyChanged(nameof(MissingBoneMessage));
            OnPropertyChanged(nameof(BoneSummary));
            OnPropertyChanged(nameof(RelativeLocation));
            OnPropertyChanged(nameof(RelativeLocationX));
            OnPropertyChanged(nameof(RelativeLocationY));
            OnPropertyChanged(nameof(RelativeLocationZ));
            OnPropertyChanged(nameof(RelativeRotation));
            OnPropertyChanged(nameof(RelativeRotationPitchDeg));
            OnPropertyChanged(nameof(RelativeRotationYawDeg));
            OnPropertyChanged(nameof(RelativeRotationRollDeg));
            OnPropertyChanged(nameof(RelativeRotationUnrealText));
            OnPropertyChanged(nameof(RelativeScale));
            OnPropertyChanged(nameof(RelativeScaleX));
            OnPropertyChanged(nameof(RelativeScaleY));
            OnPropertyChanged(nameof(RelativeScaleZ));
        }
        finally
        {
            _suppressUpdates = false;
        }
    }

    public bool ApplySocketNameText()
    {
        string trimmed = _socketNameText?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            SocketNameText = _socketName.Instanced;
            return false;
        }

        NameReference parsed = NameReference.FromInstancedString(trimmed);
        if (parsed == _socketName)
        {
            SocketNameText = _socketName.Instanced;
            return false;
        }

        SocketName = parsed;
        _owner.CommitSocketChanges(this);
        return true;
    }

    private void SetLocationComponent(int axis, float value)
    {
        if (_suppressUpdates || !float.IsFinite(value))
        {
            return;
        }

        Vector3 next = _relativeLocation;
        if (axis == 0) next.X = value;
        else if (axis == 1) next.Y = value;
        else next.Z = value;
        if (next == _relativeLocation)
        {
            return;
        }

        RelativeLocation = next;
        _owner.CommitSocketChanges(this);
    }

    private void SetRotationComponent(float? pitchDeg = null, float? yawDeg = null, float? rollDeg = null)
    {
        if (_suppressUpdates)
        {
            return;
        }

        if ((pitchDeg.HasValue && !float.IsFinite(pitchDeg.Value))
            || (yawDeg.HasValue && !float.IsFinite(yawDeg.Value))
            || (rollDeg.HasValue && !float.IsFinite(rollDeg.Value)))
        {
            return;
        }

        int pitch = pitchDeg.HasValue ? pitchDeg.Value.DegreesToUnrealRotationUnits() : _relativeRotation.Pitch;
        int yaw = yawDeg.HasValue ? yawDeg.Value.DegreesToUnrealRotationUnits() : _relativeRotation.Yaw;
        int roll = rollDeg.HasValue ? rollDeg.Value.DegreesToUnrealRotationUnits() : _relativeRotation.Roll;
        var next = new Rotator(pitch, yaw, roll);
        if (next == _relativeRotation)
        {
            return;
        }

        RelativeRotation = next;
        _owner.CommitSocketChanges(this);
    }

    private void SetScaleComponent(int axis, float value)
    {
        if (_suppressUpdates || !float.IsFinite(value))
        {
            return;
        }

        Vector3 next = _relativeScale;
        if (axis == 0) next.X = value;
        else if (axis == 1) next.Y = value;
        else next.Z = value;
        if (next == _relativeScale)
        {
            return;
        }

        RelativeScale = next;
        _owner.CommitSocketChanges(this);
    }

    public Matrix4x4 GetParentBoneWorldTransform() => _owner.GetSocketBoneWorldTransform(_boneName);

    public Matrix4x4 LocalToWorld =>
        SkeletalMeshSocketMath.ComputeSocketUnscaledWorldMatrix(_relativeLocation, _relativeRotation, GetParentBoneWorldTransform());

    Vector3 ITransformWidgetTarget.Location
    {
        get => LocalToWorld.Translation;
        set
        {
            Matrix4x4 boneToMesh = GetParentBoneWorldTransform();
            Vector3 rel = SkeletalMeshSocketMath.WorldLocationToRelative(value, boneToMesh);
            _suppressUpdates = true;
            try
            {
                RelativeLocation = rel;
            }
            finally
            {
                _suppressUpdates = false;
            }
            _owner.OnSocketTransformDragged(this);
        }
    }

    Rotator ITransformWidgetTarget.Rotation
    {
        get => SkeletalMeshSocketMath.RelativeRotationToWorld(_relativeRotation, GetParentBoneWorldTransform());
        set
        {
            Matrix4x4 boneToMesh = GetParentBoneWorldTransform();
            Rotator rel = SkeletalMeshSocketMath.WorldRotationToRelative(value, boneToMesh);
            _suppressUpdates = true;
            try
            {
                RelativeRotation = rel;
            }
            finally
            {
                _suppressUpdates = false;
            }
            _owner.OnSocketTransformDragged(this);
        }
    }

    float ITransformWidgetTarget.DrawScale
    {
        get => 1f;
        set
        {
            if (!float.IsFinite(value)) return;
            _suppressUpdates = true;
            try
            {
                RelativeScale = _scaleDragStartRelativeScale * value;
            }
            finally
            {
                _suppressUpdates = false;
            }
            _owner.OnSocketTransformDragged(this);
        }
    }

    Vector3 ITransformWidgetTarget.DrawScale3D
    {
        get => _relativeScale;
        set
        {
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z)) return;
            _suppressUpdates = true;
            try
            {
                RelativeScale = value;
            }
            finally
            {
                _suppressUpdates = false;
            }
            _owner.OnSocketTransformDragged(this);
        }
    }

    bool ITransformWidgetTarget.IsReadOnly => false;

    TransformSnapshot ITransformWidgetTarget.SnapshotTransform()
    {
        _scaleDragStartRelativeScale = _relativeScale;
        return new TransformSnapshot(
            ((ITransformWidgetTarget)this).Location,
            ((ITransformWidgetTarget)this).Rotation,
            1f,
            _relativeScale);
    }

    void ITransformWidgetTarget.RestoreTransform(TransformSnapshot snapshot)
    {
        Matrix4x4 boneToMesh = GetParentBoneWorldTransform();
        _suppressUpdates = true;
        try
        {
            RelativeLocation = SkeletalMeshSocketMath.WorldLocationToRelative(snapshot.Location, boneToMesh);
            RelativeRotation = SkeletalMeshSocketMath.WorldRotationToRelative(snapshot.Rotation, boneToMesh);
            RelativeScale = snapshot.DrawScale3D;
        }
        finally
        {
            _suppressUpdates = false;
        }
    }
}

public partial class MeshRenderer
{
    private LevelEditorRenderContext SocketRenderContext { get; set; }
    private SkeletalMesh _socketSkeletalMesh;
    private Matrix4x4[] _socketBindPoseBoneTransforms = [];
    private Dictionary<string, int> _socketBoneIndexByName = new(StringComparer.OrdinalIgnoreCase);
    private SkeletalMeshSocketItem _draggedSocketItem;
    private bool _pendingRestoreSocketEditorMode;
    private int? _pendingSelectedSocketUIndex;
    private string _socketLocationScrubAxes = "X";
    private double _socketLocationScrubAccumulator;
    private double _socketLocationScrubPreviousHorizontalChange;
    private bool _socketLocationScrubDirty;
    private string _socketRotationDialAxis = "Pitch";
    private bool _socketRotationDialDragging;
    private bool _socketRotationDialDirty;
    private double _socketRotationDialPreviousAngle;
    private double _socketRotationDialAngleAccumulator;
    private string _socketScaleScrubAxes = "All";
    private double _socketScaleScrubAccumulator;
    private double _socketScaleScrubPreviousHorizontalChange;
    private bool _socketScaleScrubDirty;

    /// <summary>True while this control is writing the mesh's Sockets array (add/remove socket).</summary>
    public bool IsUpdatingMeshSocketsProperty { get; private set; }

    /// <summary>True while this control is writing an individual SkeletalMeshSocket export.</summary>
    public bool IsWritingSocketExport { get; private set; }

    /// <summary>Raised after a socket is added, deleted, or modified in the package.</summary>
    public event EventHandler<ExportEntry> SocketsModified;

    public ObservableCollectionExtended<SkeletalMeshSocketItem> Sockets { get; } = [];
    public ObservableCollectionExtended<NameReference> SocketMeshBoneNames { get; } = [];

    private ICollectionView _filteredSocketMeshBoneNames;
    public ICollectionView FilteredSocketMeshBoneNames
    {
        get
        {
            if (_filteredSocketMeshBoneNames is null)
            {
                _filteredSocketMeshBoneNames = CollectionViewSource.GetDefaultView(SocketMeshBoneNames);
                _filteredSocketMeshBoneNames.Filter = FilterSocketBoneName;
            }
            return _filteredSocketMeshBoneNames;
        }
    }

    private bool FilterSocketBoneName(object obj)
    {
        if (obj is not NameReference boneName) return false;
        string filter = _socketBoneFilterText?.Trim();
        if (string.IsNullOrEmpty(filter)) return true;
        if (SelectedSocket is not null && SelectedSocket.BoneName == boneName) return true;
        return boneName.Instanced.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private string _socketBoneFilterText;
    public string SocketBoneFilterText
    {
        get => _socketBoneFilterText;
        set
        {
            if (SetProperty(ref _socketBoneFilterText, value))
            {
                FilteredSocketMeshBoneNames.Refresh();
            }
        }
    }

    private bool _allowSocketEditing;
    public bool AllowSocketEditing
    {
        get => _allowSocketEditing;
        set
        {
            if (SetProperty(ref _allowSocketEditing, value))
            {
                OnPropertyChanged(nameof(ShowSocketEditorToggle));
                if (!value && IsSocketEditorMode)
                {
                    IsSocketEditorMode = false;
                }
                OnPropertyChanged(nameof(ShowSocketEditorPanel));
                OnPropertyChanged(nameof(ShowLiveMaterialEditor));
            }
        }
    }

    public bool ShowSocketEditorToggle => AllowSocketEditing && IsSkeletalMesh && !IsMorphEditorMode;

    private bool _isSocketEditorMode;
    public bool IsSocketEditorMode
    {
        get => _isSocketEditorMode;
        set
        {
            bool effective = value && ShowSocketEditorToggle;
            if (SetProperty(ref _isSocketEditorMode, effective))
            {
                UpdateSocketEditorViewportState();
                OnPropertyChanged(nameof(ShowSocketEditorPanel));
                OnPropertyChanged(nameof(ShowLiveMaterialEditor));
            }
        }
    }

    public bool ShowSocketEditorPanel => IsSocketEditorMode && ShowSocketEditorToggle;

    private SkeletalMeshSocketItem _selectedSocket;
    public SkeletalMeshSocketItem SelectedSocket
    {
        get => _selectedSocket;
        set
        {
            if (SetProperty(ref _selectedSocket, value))
            {
                if (SocketRenderContext is not null)
                {
                    SocketRenderContext.TransformWidget.Attach = IsSocketEditorMode ? value : null;
                }
                if (!string.IsNullOrEmpty(_socketBoneFilterText))
                {
                    FilteredSocketMeshBoneNames.Refresh();
                }
                OnPropertyChanged(nameof(HasSelectedSocket));
                UpdateSocketRotationDialIndicator();
                SceneViewer?.MarkRenderDirty();
            }
        }
    }

    public bool HasSelectedSocket => SelectedSocket is not null;

    public string SocketEditorHeaderSubtitle => CurrentLoadedExport is not null
        ? $"{Sockets.Count} socket(s) on {CurrentLoadedExport.ObjectName.Instanced} ({SocketMeshBoneNames.Count} bones)"
        : "No skeletal mesh loaded";

    private bool _showSocketLabels = true;
    public bool ShowSocketLabels
    {
        get => _showSocketLabels;
        set
        {
            if (SetProperty(ref _showSocketLabels, value))
            {
                SceneViewer?.MarkRenderDirty();
            }
        }
    }

    private bool _useLocalSocketGizmo = true;
    public bool UseLocalSocketGizmo
    {
        get => _useLocalSocketGizmo;
        set
        {
            if (SetProperty(ref _useLocalSocketGizmo, value) && SocketRenderContext is not null)
            {
                SocketRenderContext.TransformWidget.UseLocalCoords = value;
                SceneViewer?.MarkRenderDirty();
            }
        }
    }

    private bool _socketSnapEnabled;
    public bool SocketSnapEnabled
    {
        get => _socketSnapEnabled;
        set
        {
            if (SetProperty(ref _socketSnapEnabled, value) && SocketRenderContext is not null)
            {
                SocketRenderContext.TransformWidget.TranslateSnapEnabled = value;
                SocketRenderContext.TransformWidget.RotateSnapEnabled = value;
                SocketRenderContext.TransformWidget.ScaleSnapEnabled = value;
            }
        }
    }

    private EWidgetMode _socketGizmoMode = EWidgetMode.Translate;
    public bool IsSocketTranslateMode
    {
        get => _socketGizmoMode == EWidgetMode.Translate;
        set { if (value) SetSocketGizmoMode(EWidgetMode.Translate); }
    }

    public bool IsSocketRotateMode
    {
        get => _socketGizmoMode == EWidgetMode.Rotate;
        set { if (value) SetSocketGizmoMode(EWidgetMode.Rotate); }
    }

    public bool IsSocketScaleMode
    {
        get => _socketGizmoMode == EWidgetMode.Scale;
        set { if (value) SetSocketGizmoMode(EWidgetMode.Scale); }
    }

    public void SetSocketGizmoMode(EWidgetMode mode)
    {
        _socketGizmoMode = mode;
        if (SocketRenderContext is not null)
        {
            SocketRenderContext.TransformWidget.Mode = mode;
        }
        OnPropertyChanged(nameof(IsSocketTranslateMode));
        OnPropertyChanged(nameof(IsSocketRotateMode));
        OnPropertyChanged(nameof(IsSocketScaleMode));
        SceneViewer?.MarkRenderDirty();
    }

    private void InitializeSocketEditorContext(LevelEditorRenderContext context)
    {
        SocketRenderContext = context;
        context.HitTestingEnabled = false;
        context.EnableTransformWidget();
        context.TransformWidget.UseLocalCoords = _useLocalSocketGizmo;
        context.TransformWidget.Mode = _socketGizmoMode;
        context.TransformWidget.TranslateSnapEnabled = _socketSnapEnabled;
        context.TransformWidget.TranslateSnapValue = 1f;
        context.TransformWidget.RotateSnapEnabled = _socketSnapEnabled;
        context.TransformWidget.RotateSnapValue = 5f;
        context.TransformWidget.ScaleSnapEnabled = _socketSnapEnabled;
        context.TransformWidget.ScaleSnapValue = 10f;
        context.TransformWidget.OnAnyDragEnded = OnSocketWidgetDragEnded;
        context.SelectHitProxy += OnSocketHitProxySelected;
    }

    private void DisposeSocketEditorContext()
    {
        if (SocketRenderContext is null) return;
        SocketRenderContext.SelectHitProxy -= OnSocketHitProxySelected;
        SocketRenderContext.TransformWidget.OnAnyDragEnded = null;
        ClearSocketHitProxies();
        SocketRenderContext.TransformWidget.Attach = null;
    }

    private void UpdateSocketEditorViewportState()
    {
        if (SocketRenderContext is null) return;
        SocketRenderContext.HitTestingEnabled = IsSocketEditorMode;
        if (IsSocketEditorMode)
        {
            if (SelectedSocket is null && Sockets.Count > 0)
            {
                SelectedSocket = Sockets[0];
            }
            SocketRenderContext.TransformWidget.Attach = SelectedSocket;
            SocketRenderContext.TransformWidget.Mode = _socketGizmoMode;
            SocketRenderContext.TransformWidget.UseLocalCoords = _useLocalSocketGizmo;
        }
        else
        {
            if (SocketRenderContext.IsDragging)
            {
                SocketRenderContext.EndDrag(DragEndReason.Cancelled);
            }
            SocketRenderContext.TransformWidget.Attach = null;
        }
        SceneViewer?.MarkRenderDirty();
    }

    private void OnSocketHitProxySelected(IHitProxy hitProxy)
    {
        if (!IsSocketEditorMode || hitProxy is not SkeletalMeshSocketItem socket)
        {
            return;
        }

        SelectedSocket = socket;
        // LevelEditorRenderContext clears TransformWidget.Attach right before firing SelectHitProxy;
        // always re-attach even if the clicked socket was already selected.
        if (SocketRenderContext is not null)
        {
            SocketRenderContext.TransformWidget.Attach = socket;
        }
        SceneViewer?.MarkRenderDirty();
    }

    internal void OnSocketTransformDragged(SkeletalMeshSocketItem item)
    {
        _draggedSocketItem = item;
        UpdateSocketRotationDialIndicator();
        SceneViewer?.MarkRenderDirty();
    }

    private void OnSocketWidgetDragEnded(DragEndReason reason)
    {
        SkeletalMeshSocketItem item = _draggedSocketItem ?? SelectedSocket;
        _draggedSocketItem = null;
        if (item is null) return;

        if (reason == DragEndReason.Completed)
        {
            CommitSocketChanges(item);
        }
        SceneViewer?.MarkRenderDirty();
    }

    internal void LoadSocketsForSkeletalMesh(SkeletalMesh skm)
    {
        int? previousSelectedUIndex = _pendingSelectedSocketUIndex ?? SelectedSocket?.SocketExport?.UIndex;
        bool restoreMode = _pendingRestoreSocketEditorMode;
        _pendingSelectedSocketUIndex = null;
        _pendingRestoreSocketEditorMode = false;
        DisposeAllSocketAttachments();
        ClearSocketHitProxies();
        Sockets.ClearEx();
        SocketMeshBoneNames.ClearEx();
        _socketSkeletalMesh = skm;
        _socketBindPoseBoneTransforms = SkeletalMeshSocketMath.ComputeBindPoseBoneTransforms(skm?.RefSkeleton);
        _socketBoneIndexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        if (skm?.RefSkeleton is { Length: > 0 } bones)
        {
            for (int i = 0; i < bones.Length; i++)
            {
                NameReference boneName = bones[i].Name;
                if (!string.IsNullOrWhiteSpace(boneName.Name))
                {
                    _socketBoneIndexByName.TryAdd(boneName.Instanced, i);
                }
            }
            SocketMeshBoneNames.ReplaceAll(SkeletalMeshBoneHelper.GetBoneNames(skm));
        }

        PopulateSocketsFromExport(previousSelectedUIndex);
        RestorePreservedSocketAttachments();
        if (restoreMode && ShowSocketEditorToggle)
        {
            IsSocketEditorMode = true;
        }
        OnPropertyChanged(nameof(ShowSocketEditorToggle));
        OnPropertyChanged(nameof(ShowSocketEditorPanel));
        OnPropertyChanged(nameof(SocketEditorHeaderSubtitle));
        UpdateSocketEditorViewportState();
    }

    public void RefreshSocketsFromPackage()
    {
        if (CurrentLoadedExport is null || !IsSkeletalMesh || _socketSkeletalMesh is null || IsWritingSocketExport)
        {
            return;
        }

        int? previousSelectedUIndex = SelectedSocket?.SocketExport?.UIndex;
        Dictionary<int, SocketPreviewAttachmentSpec> specs = CaptureSocketAttachmentSpecs();
        DisposeAllSocketAttachments();
        ClearSocketHitProxies();
        Sockets.ClearEx();
        PopulateSocketsFromExport(previousSelectedUIndex);
        _pendingPreservedSocketAttachments = specs;
        RestorePreservedSocketAttachments();
        OnPropertyChanged(nameof(SocketEditorHeaderSubtitle));
        UpdateSocketEditorViewportState();
    }

    private void PopulateSocketsFromExport(int? preferredSelectedUIndex)
    {
        if (CurrentLoadedExport is null || CurrentLoadedExport.FileRef is not IMEPackage package)
        {
            SelectedSocket = null;
            return;
        }

        ArrayProperty<ObjectProperty> socketsProp = CurrentLoadedExport.GetProperty<ArrayProperty<ObjectProperty>>("Sockets");
        if (socketsProp is not null)
        {
            var seen = new HashSet<int>();
            foreach (ObjectProperty objProp in socketsProp)
            {
                if (objProp.Value == 0 || !seen.Add(objProp.Value))
                {
                    continue;
                }

                if (package.TryGetUExport(objProp.Value, out ExportEntry socketExport)
                    && socketExport.IsA("SkeletalMeshSocket"))
                {
                    var item = new SkeletalMeshSocketItem(this, socketExport);
                    RegisterSocketHitProxy(item);
                    Sockets.Add(item);
                }
            }
        }

        SkeletalMeshSocketItem restored = preferredSelectedUIndex.HasValue
            ? Sockets.FirstOrDefault(s => s.SocketExport.UIndex == preferredSelectedUIndex.Value)
            : null;
        SelectedSocket = restored ?? Sockets.FirstOrDefault();
    }

    private void UnloadSocketEditor()
    {
        DisposeAllSocketAttachments();
        ClearSocketHitProxies();
        Sockets.ClearEx();
        SocketMeshBoneNames.ClearEx();
        _socketSkeletalMesh = null;
        _socketBindPoseBoneTransforms = [];
        _socketBoneIndexByName.Clear();
        _draggedSocketItem = null;
        _pendingRestoreSocketEditorMode = false;
        _pendingSelectedSocketUIndex = null;
        _pendingPreservedSocketAttachments = null;
        SelectedSocket = null;
        if (SocketRenderContext is not null)
        {
            if (SocketRenderContext.IsDragging)
            {
                SocketRenderContext.EndDrag(DragEndReason.Cancelled);
            }
            SocketRenderContext.TransformWidget.Attach = null;
            SocketRenderContext.HitTestingEnabled = false;
        }
        OnPropertyChanged(nameof(ShowSocketEditorToggle));
        OnPropertyChanged(nameof(ShowSocketEditorPanel));
        OnPropertyChanged(nameof(SocketEditorHeaderSubtitle));
    }

    private void RegisterSocketHitProxy(SkeletalMeshSocketItem item)
    {
        if (SocketRenderContext is not null && item is not null)
        {
            SocketRenderContext.AddHitProxy(item);
        }
    }

    private void ClearSocketHitProxies()
    {
        if (SocketRenderContext is null) return;
        foreach (SkeletalMeshSocketItem socket in Sockets)
        {
            SocketRenderContext.RemoveHitProxy(socket);
        }
    }

    internal bool TryMatchMeshBoneName(NameReference candidate, out NameReference matched)
    {
        foreach (NameReference boneName in SocketMeshBoneNames)
        {
            if (boneName == candidate)
            {
                matched = boneName;
                return true;
            }
        }

        foreach (NameReference boneName in SocketMeshBoneNames)
        {
            if (boneName.Instanced.Equals(candidate.Instanced, StringComparison.OrdinalIgnoreCase))
            {
                matched = boneName;
                return true;
            }
        }

        matched = default;
        return false;
    }

    internal Matrix4x4 GetSocketBoneWorldTransform(NameReference boneName)
    {
        if (string.IsNullOrWhiteSpace(boneName.Name)
            || !_socketBoneIndexByName.TryGetValue(boneName.Instanced, out int boneIndex))
        {
            return Matrix4x4.Identity;
        }

        if (_previewAnimationPlayer is { HasAnimation: true } player
            && player.BoneComponentSpaceTransforms is { Length: > 0 } animatedTransforms
            && (uint)boneIndex < (uint)animatedTransforms.Length)
        {
            return animatedTransforms[boneIndex];
        }

        if ((uint)boneIndex < (uint)_socketBindPoseBoneTransforms.Length)
        {
            return _socketBindPoseBoneTransforms[boneIndex];
        }

        return Matrix4x4.Identity;
    }

    internal void CommitSocketChanges(SkeletalMeshSocketItem item)
    {
        if (item?.SocketExport?.FileRef is not IMEPackage package)
        {
            return;
        }

        IsWritingSocketExport = true;
        try
        {
            PropertyCollection props = item.SocketExport.GetProperties();
            if (!string.IsNullOrWhiteSpace(item.SocketName.Name))
            {
                package.FindNameOrAdd(item.SocketName.Name);
            }
            if (!string.IsNullOrWhiteSpace(item.BoneName.Name))
            {
                package.FindNameOrAdd(item.BoneName.Name);
            }

            props.AddOrReplaceProp(new NameProperty(item.SocketName, "SocketName"));
            props.AddOrReplaceProp(new NameProperty(item.BoneName, "BoneName"));
            props.AddOrReplaceProp(CommonStructs.Vector3Prop(item.RelativeLocation, "RelativeLocation"));
            props.AddOrReplaceProp(CommonStructs.RotatorProp(item.RelativeRotation, "RelativeRotation"));

            if (item.HadRelativeScaleProperty || Vector3.DistanceSquared(item.RelativeScale, Vector3.One) > 1e-6f)
            {
                props.AddOrReplaceProp(CommonStructs.Vector3Prop(item.RelativeScale, "RelativeScale"));
                item.HadRelativeScaleProperty = true;
            }

            item.SocketExport.WriteProperties(props);
            SocketsModified?.Invoke(this, item.SocketExport);
            UpdateSocketRotationDialIndicator();
            SceneViewer?.MarkRenderDirty();
        }
        finally
        {
            IsWritingSocketExport = false;
        }
    }

    public SkeletalMeshSocketItem AddNewSocket(
        string baseName = "NewSocket",
        NameReference? boneName = null,
        Vector3? relativeLocation = null,
        Rotator? relativeRotation = null,
        Vector3? relativeScale = null)
    {
        if (CurrentLoadedExport is not ExportEntry meshExport
            || !meshExport.IsA("SkeletalMesh")
            || meshExport.FileRef is not IMEPackage package)
        {
            return null;
        }

        NameReference chosenSocketName = GenerateUniqueSocketName(baseName);
        NameReference chosenBone = boneName
            ?? (SelectedSocket is { IsBoneMissing: false } ? SelectedSocket.BoneName : SocketMeshBoneNames.FirstOrDefault());
        if (string.IsNullOrWhiteSpace(chosenBone.Name))
        {
            chosenBone = NameReference.None;
        }

        IsUpdatingMeshSocketsProperty = true;
        IsWritingSocketExport = true;
        try
        {
            ExportEntry socketExport = ExportCreator.CreateExport(package, "SkeletalMeshSocket", "SkeletalMeshSocket", meshExport);
            package.FindNameOrAdd(chosenSocketName.Name);
            package.FindNameOrAdd(chosenBone.Name);

            var socketProps = new PropertyCollection
            {
                new NameProperty(chosenSocketName, "SocketName"),
                new NameProperty(chosenBone, "BoneName"),
                CommonStructs.Vector3Prop(relativeLocation ?? Vector3.Zero, "RelativeLocation"),
                CommonStructs.RotatorProp(relativeRotation ?? default, "RelativeRotation")
            };
            if (relativeScale is { } scale && Vector3.DistanceSquared(scale, Vector3.One) > 1e-6f)
            {
                socketProps.Add(CommonStructs.Vector3Prop(scale, "RelativeScale"));
            }
            socketExport.WriteProperties(socketProps);

            PropertyCollection meshProps = meshExport.GetProperties();
            ArrayProperty<ObjectProperty> socketsProp = meshProps.GetProp<ArrayProperty<ObjectProperty>>("Sockets");
            if (socketsProp is null)
            {
                socketsProp = new ArrayProperty<ObjectProperty>("Sockets");
                meshProps.Add(socketsProp);
            }
            socketsProp.Add(new ObjectProperty(socketExport));
            meshExport.WriteProperties(meshProps);

            var item = new SkeletalMeshSocketItem(this, socketExport);
            RegisterSocketHitProxy(item);
            Sockets.Add(item);
            SelectedSocket = item;
            OnPropertyChanged(nameof(SocketEditorHeaderSubtitle));
            SocketsModified?.Invoke(this, meshExport);
            SceneViewer?.MarkRenderDirty();
            return item;
        }
        finally
        {
            IsWritingSocketExport = false;
            IsUpdatingMeshSocketsProperty = false;
        }
    }

    public bool DeleteSocket(SkeletalMeshSocketItem item)
    {
        if (item is null
            || CurrentLoadedExport is not ExportEntry meshExport
            || !meshExport.IsA("SkeletalMesh")
            || meshExport.FileRef is not IMEPackage package)
        {
            return false;
        }

        int index = Sockets.IndexOf(item);
        if (index < 0)
        {
            return false;
        }

        IsUpdatingMeshSocketsProperty = true;
        IsWritingSocketExport = true;
        try
        {
            PropertyCollection meshProps = meshExport.GetProperties();
            ArrayProperty<ObjectProperty> socketsProp = meshProps.GetProp<ArrayProperty<ObjectProperty>>("Sockets");
            if (socketsProp is not null)
            {
                for (int i = socketsProp.Count - 1; i >= 0; i--)
                {
                    if (socketsProp[i].Value == item.SocketExport.UIndex)
                    {
                        socketsProp.RemoveAt(i);
                    }
                }
                if (socketsProp.Count == 0)
                {
                    meshProps.RemoveNamedProperty("Sockets");
                }
                meshExport.WriteProperties(meshProps);
            }

            item.ClearPreviewAttachment();
            SocketRenderContext?.RemoveHitProxy(item);
            Sockets.RemoveAt(index);

            if (item.SocketExport.Parent == meshExport)
            {
                EntryPruner.TrashEntries(package, [item.SocketExport]);
            }

            SelectedSocket = Sockets.Count > 0
                ? Sockets[Math.Min(index, Sockets.Count - 1)]
                : null;
            OnPropertyChanged(nameof(SocketEditorHeaderSubtitle));
            SocketsModified?.Invoke(this, meshExport);
            SceneViewer?.MarkRenderDirty();
            return true;
        }
        finally
        {
            IsWritingSocketExport = false;
            IsUpdatingMeshSocketsProperty = false;
        }
    }

    private NameReference GenerateUniqueSocketName(string baseName)
    {
        string prefix = string.IsNullOrWhiteSpace(baseName) ? "NewSocket" : baseName.Trim();
        var existing = new HashSet<string>(Sockets.Select(s => s.SocketName.Instanced), StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(prefix))
        {
            return NameReference.FromInstancedString(prefix);
        }

        for (int i = 1; i < 10000; i++)
        {
            string candidate = $"{prefix}_{i}";
            if (!existing.Contains(candidate))
            {
                return NameReference.FromInstancedString(candidate);
            }
        }

        return new NameReference(prefix, Sockets.Count + 1);
    }

    public void FocusSelectedSocket()
    {
        if (SelectedSocket is null || MeshContext is null)
        {
            return;
        }

        Vector3 socketPos = SelectedSocket.LocalToWorld.Translation;
        if (MeshContext.Camera.FirstPerson)
        {
            MeshContext.Camera.Position = socketPos - MeshContext.Camera.CameraForward * MathF.Max(MeshContext.Camera.FocusDepth, 20f);
        }
        else
        {
            MeshContext.Camera.Position = socketPos;
            if (CurrentPreviewBounds() is { } bounds)
            {
                float maxFocus = MathF.Max(bounds.SphereRadius * 0.75f, 20f);
                MeshContext.Camera.FocusDepth = MathF.Min(MeshContext.Camera.FocusDepth, maxFocus);
            }
        }
        SceneViewer?.MarkRenderDirty();
    }

    private void RenderSocketsOverlay()
    {
        if (SocketRenderContext is null || !IsSocketEditorMode || !IsSkeletalMesh || IsMorphEditorMode)
        {
            return;
        }

        foreach (SkeletalMeshSocketItem socket in Sockets)
        {
            Matrix4x4 boneToMesh = socket.GetParentBoneWorldTransform();
            Matrix4x4 socketWorld = socket.LocalToWorld;
            Vector3 bonePos = boneToMesh.Translation;
            Vector3 socketPos = socketWorld.Translation;
            bool isSelected = ReferenceEquals(socket, SelectedSocket);

            float unitsPerPx = SocketRenderContext.WorldUnitsPerPixel(socketPos);
            float markerRadius = MathF.Max(unitsPerPx * (isSelected ? 7.5f : 5.5f), 0.35f);
            float axisLength = MathF.Max(unitsPerPx * (isSelected ? 28f : 18f), 1.5f);

            // Connector line from parent bone to socket
            if (Vector3.DistanceSquared(bonePos, socketPos) > 1e-4f)
            {
                Vector4 linkColor = isSelected
                    ? new Vector4(1f, 0.85f, 0.2f, 0.9f)
                    : new Vector4(0.25f, 0.8f, 1f, 0.6f);
                SocketRenderContext.UIPrimitives.AddLine(bonePos, socketPos, linkColor, BatchedPrimitives.NoHitId);
            }

            // Clickable octahedron marker at socket origin
            Vector4 markerColor = isSelected
                ? new Vector4(1f, 0.85f, 0.15f, 0.95f)
                : new Vector4(0.2f, 0.85f, 1f, 0.85f);
            DrawSocketOctahedron(socketPos, markerRadius, markerColor, socket.HitID);

            // Local orientation triad (X = red, Y = green, Z = blue)
            Vector3 xAxis = Vector3.Normalize(new Vector3(socketWorld.M11, socketWorld.M12, socketWorld.M13));
            Vector3 yAxis = Vector3.Normalize(new Vector3(socketWorld.M21, socketWorld.M22, socketWorld.M23));
            Vector3 zAxis = Vector3.Normalize(new Vector3(socketWorld.M31, socketWorld.M32, socketWorld.M33));
            float alpha = isSelected ? 1f : 0.7f;
            SocketRenderContext.UIPrimitives.AddLine(socketPos, socketPos + xAxis * axisLength, new Vector4(1f, 0.2f, 0.2f, alpha), socket.HitID);
            SocketRenderContext.UIPrimitives.AddLine(socketPos, socketPos + yAxis * axisLength, new Vector4(0.2f, 1f, 0.2f, alpha), socket.HitID);
            SocketRenderContext.UIPrimitives.AddLine(socketPos, socketPos + zAxis * axisLength, new Vector4(0.25f, 0.55f, 1f, alpha), socket.HitID);

            if (ShowSocketLabels && MeshContext.WorldToPixel(socketPos, out Vector2 pixel))
            {
                string label = isSelected ? $"[{socket.DisplayLabel}]" : socket.DisplayLabel;
                MeshContext.ScreenLabels.Add(new ScreenLabel(pixel.X, pixel.Y - 16, label));
            }
        }

        SocketRenderContext.DrawUI();
    }

    private void DrawSocketOctahedron(Vector3 center, float radius, Vector4 color, int hitId)
    {
        BatchedPrimitives.MeshBuilder mesh = SocketRenderContext.UIPrimitives.BuildMesh(
            color,
            hitId,
            Matrix4x4.CreateTranslation(center));
        mesh.AddVertex(0, 0, radius);   // 0: top
        mesh.AddVertex(0, 0, -radius);  // 1: bottom
        mesh.AddVertex(radius, 0, 0);   // 2: +X
        mesh.AddVertex(-radius, 0, 0);  // 3: -X
        mesh.AddVertex(0, radius, 0);   // 4: +Y
        mesh.AddVertex(0, -radius, 0);  // 5: -Y

        // Top pyramid
        mesh.AddTriangle(0, 2, 4);
        mesh.AddTriangle(0, 4, 3);
        mesh.AddTriangle(0, 3, 5);
        mesh.AddTriangle(0, 5, 2);
        // Bottom pyramid
        mesh.AddTriangle(1, 4, 2);
        mesh.AddTriangle(1, 3, 4);
        mesh.AddTriangle(1, 5, 3);
        mesh.AddTriangle(1, 2, 5);
    }

    private bool HandleSocketEditorKeyDown(KeyEventArgs e)
    {
        if (!IsSocketEditorMode)
        {
            return false;
        }

        switch (e.Key)
        {
            case Key.D1:
                SetSocketGizmoMode(EWidgetMode.Translate);
                e.Handled = true;
                return true;
            case Key.D2:
                SetSocketGizmoMode(EWidgetMode.Rotate);
                e.Handled = true;
                return true;
            case Key.D3:
                SetSocketGizmoMode(EWidgetMode.Scale);
                e.Handled = true;
                return true;
            case Key.Space:
                SetSocketGizmoMode(_socketGizmoMode switch
                {
                    EWidgetMode.Translate => EWidgetMode.Rotate,
                    EWidgetMode.Rotate => EWidgetMode.Scale,
                    _ => EWidgetMode.Translate
                });
                e.Handled = true;
                return true;
            case Key.F:
                FocusSelectedSocket();
                e.Handled = true;
                return true;
            case Key.Escape when SocketRenderContext?.IsDragging == true:
                SocketRenderContext.EndDrag(DragEndReason.Cancelled);
                e.Handled = true;
                return true;
            default:
                return false;
        }
    }

    #region UI Event Handlers

    private void AddSocket_Click(object sender, RoutedEventArgs e)
    {
        AddNewSocket();
    }

    private void DuplicateSocket_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSocket is not { } source) return;
        AddNewSocket(
            baseName: $"{source.DisplayLabel}_Copy",
            boneName: source.BoneName,
            relativeLocation: source.RelativeLocation,
            relativeRotation: source.RelativeRotation,
            relativeScale: source.RelativeScale);
    }

    private void DeleteSocket_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSocket is not { } socket) return;
        MessageBoxResult confirm = MessageBox.Show(
            Window.GetWindow(this),
            $"Delete socket \"{socket.DisplayLabel}\" ({socket.ExportSummary}) from this mesh?",
            "Delete Socket",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm == MessageBoxResult.Yes)
        {
            DeleteSocket(socket);
        }
    }

    private void FocusSocket_Click(object sender, RoutedEventArgs e)
    {
        FocusSelectedSocket();
    }

    private void SocketListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        FocusSelectedSocket();
    }

    private void ApplySocketName_Click(object sender, RoutedEventArgs e)
    {
        SelectedSocket?.ApplySocketNameText();
    }

    private void SocketNameTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SelectedSocket?.ApplySocketNameText();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SelectedSocket is { } socket)
        {
            socket.SocketNameText = socket.SocketName.Instanced;
            e.Handled = true;
        }
    }

    private void SocketNameTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        SelectedSocket?.ApplySocketNameText();
    }

    private void ZeroSocketLocation_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSocket is not { } socket) return;
        socket.RelativeLocation = Vector3.Zero;
        CommitSocketChanges(socket);
    }

    private void ZeroSocketRotation_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSocket is not { } socket) return;
        socket.RelativeRotation = default;
        CommitSocketChanges(socket);
    }

    private void ResetSocketScale_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSocket is not { } socket) return;
        socket.RelativeScale = Vector3.One;
        CommitSocketChanges(socket);
    }

    private static float GetSocketPanelGizmoSpeedMultiplier()
    {
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (modifiers.HasFlag(ModifierKeys.Shift)) return 5f;
        if (modifiers.HasFlag(ModifierKeys.Control)) return 0.2f;
        return 1f;
    }

    private void SocketLocationScrubAxis_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string axes })
        {
            _socketLocationScrubAxes = axes;
        }
    }

    private void SocketLocationScrubThumb_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (SelectedSocket is null)
        {
            e.Handled = true;
            return;
        }

        _socketLocationScrubAccumulator = 0;
        _socketLocationScrubPreviousHorizontalChange = 0;
        _socketLocationScrubDirty = false;
    }

    private void SocketLocationScrubThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (SelectedSocket is null || !double.IsFinite(e.HorizontalChange))
        {
            return;
        }

        double horizontalChange = e.HorizontalChange - _socketLocationScrubPreviousHorizontalChange;
        _socketLocationScrubPreviousHorizontalChange = e.HorizontalChange;
        _socketLocationScrubAccumulator += horizontalChange;
        double dragStep = Math.Max(SystemParameters.MinimumHorizontalDragDistance, 1d);
        int stepCount = (int)(_socketLocationScrubAccumulator / dragStep);
        if (stepCount == 0)
        {
            return;
        }

        _socketLocationScrubAccumulator -= stepCount * dragStep;
        float delta = stepCount * 0.5f * GetSocketPanelGizmoSpeedMultiplier();
        ApplySocketLocationScrubDelta(_socketLocationScrubAxes, delta);
        _socketLocationScrubDirty = true;
    }

    private void SocketLocationScrubThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_socketLocationScrubDirty && SelectedSocket is { } socket)
        {
            _socketLocationScrubDirty = false;
            CommitSocketChanges(socket);
        }
        SceneViewer?.MarkRenderDirty();
    }

    internal void ApplySocketLocationScrubDelta(string axes, float delta)
    {
        if (SelectedSocket is not { } socket || !float.IsFinite(delta) || string.IsNullOrEmpty(axes))
        {
            return;
        }

        var offset = new Vector3(
            axes.Contains('X') ? delta : 0f,
            axes.Contains('Y') ? delta : 0f,
            axes.Contains('Z') ? delta : 0f);
        if (offset == Vector3.Zero)
        {
            return;
        }

        socket.RelativeLocation += offset;
        SceneViewer?.MarkRenderDirty();
    }

    private void SocketRotationDialAxis_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string axis })
        {
            _socketRotationDialAxis = axis;
            UpdateSocketRotationDialIndicator();
        }
    }

    private void SocketRotationDial_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (SelectedSocket is null || SocketRotationDial is null)
        {
            return;
        }

        _socketRotationDialPreviousAngle = GetSocketRotationDialPointerAngle(e.GetPosition(SocketRotationDial));
        _socketRotationDialAngleAccumulator = 0;
        _socketRotationDialDirty = false;
        _socketRotationDialDragging = SocketRotationDial.CaptureMouse();
        e.Handled = true;
    }

    private void SocketRotationDial_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_socketRotationDialDragging || SelectedSocket is null || SocketRotationDial is null
            || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        double pointerAngle = GetSocketRotationDialPointerAngle(e.GetPosition(SocketRotationDial));
        double angleDelta = NormalizeSocketDialAngle(pointerAngle - _socketRotationDialPreviousAngle);
        _socketRotationDialPreviousAngle = pointerAngle;
        _socketRotationDialAngleAccumulator += angleDelta * GetSocketPanelGizmoSpeedMultiplier();

        float stepDeg = SocketSnapEnabled ? 5f : 1f;
        int stepCount = (int)(_socketRotationDialAngleAccumulator / stepDeg);
        if (stepCount == 0)
        {
            return;
        }

        _socketRotationDialAngleAccumulator -= stepCount * stepDeg;
        ApplySocketRotationDialDelta(_socketRotationDialAxis, stepCount * stepDeg);
        _socketRotationDialDirty = true;
        e.Handled = true;
    }

    private void SocketRotationDial_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_socketRotationDialDragging)
        {
            return;
        }

        _socketRotationDialDragging = false;
        SocketRotationDial?.ReleaseMouseCapture();
        FinishSocketRotationDialDrag();
        e.Handled = true;
    }

    private void SocketRotationDial_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_socketRotationDialDragging)
        {
            return;
        }

        _socketRotationDialDragging = false;
        FinishSocketRotationDialDrag();
    }

    private void FinishSocketRotationDialDrag()
    {
        if (_socketRotationDialDirty && SelectedSocket is { } socket)
        {
            _socketRotationDialDirty = false;
            CommitSocketChanges(socket);
        }
        SceneViewer?.MarkRenderDirty();
    }

    internal void ApplySocketRotationDialDelta(string axis, float deltaDegrees)
    {
        if (SelectedSocket is not { } socket || !float.IsFinite(deltaDegrees) || string.IsNullOrEmpty(axis))
        {
            return;
        }

        int deltaUnits = deltaDegrees.DegreesToUnrealRotationUnits();
        if (deltaUnits == 0)
        {
            return;
        }

        Rotator current = socket.RelativeRotation;
        int pitch = current.Pitch + (axis is "Pitch" or "All" ? deltaUnits : 0);
        int yaw = current.Yaw + (axis is "Yaw" or "All" ? deltaUnits : 0);
        int roll = current.Roll + (axis is "Roll" or "All" ? deltaUnits : 0);
        socket.RelativeRotation = new Rotator(pitch, yaw, roll);
        UpdateSocketRotationDialIndicator();
        SceneViewer?.MarkRenderDirty();
    }

    private void UpdateSocketRotationDialIndicator()
    {
        if (SocketRotationDialIndicator?.RenderTransform is not RotateTransform indicatorTransform)
        {
            return;
        }

        indicatorTransform.Angle = _socketRotationDialAxis switch
        {
            "Pitch" => SelectedSocket?.RelativeRotationPitchDeg ?? 0,
            "Yaw" => SelectedSocket?.RelativeRotationYawDeg ?? 0,
            "Roll" => SelectedSocket?.RelativeRotationRollDeg ?? 0,
            "All" => SelectedSocket?.RelativeRotationPitchDeg ?? 0,
            _ => 0
        };
    }

    private static double GetSocketRotationDialPointerAngle(Point pointerPosition)
    {
        const double center = 48d;
        return Math.Atan2(pointerPosition.Y - center, pointerPosition.X - center) * 180d / Math.PI + 90d;
    }

    private static double NormalizeSocketDialAngle(double angle)
    {
        while (angle > 180d) angle -= 360d;
        while (angle < -180d) angle += 360d;
        return angle;
    }

    private void SocketScaleScrubAxis_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string axes })
        {
            _socketScaleScrubAxes = axes;
        }
    }

    private void SocketScaleScrubThumb_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (SelectedSocket is null)
        {
            e.Handled = true;
            return;
        }

        _socketScaleScrubAccumulator = 0;
        _socketScaleScrubPreviousHorizontalChange = 0;
        _socketScaleScrubDirty = false;
    }

    private void SocketScaleScrubThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (SelectedSocket is null || !double.IsFinite(e.HorizontalChange))
        {
            return;
        }

        double horizontalChange = e.HorizontalChange - _socketScaleScrubPreviousHorizontalChange;
        _socketScaleScrubPreviousHorizontalChange = e.HorizontalChange;
        _socketScaleScrubAccumulator += horizontalChange;
        double dragStep = Math.Max(SystemParameters.MinimumHorizontalDragDistance, 1d);
        int stepCount = (int)(_socketScaleScrubAccumulator / dragStep);
        if (stepCount == 0)
        {
            return;
        }

        _socketScaleScrubAccumulator -= stepCount * dragStep;
        float delta = stepCount * 0.05f * GetSocketPanelGizmoSpeedMultiplier();
        ApplySocketScaleScrubDelta(_socketScaleScrubAxes, delta);
        _socketScaleScrubDirty = true;
    }

    private void SocketScaleScrubThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_socketScaleScrubDirty && SelectedSocket is { } socket)
        {
            _socketScaleScrubDirty = false;
            CommitSocketChanges(socket);
        }
        SceneViewer?.MarkRenderDirty();
    }

    internal void ApplySocketScaleScrubDelta(string axes, float delta)
    {
        if (SelectedSocket is not { } socket || !float.IsFinite(delta) || string.IsNullOrEmpty(axes))
        {
            return;
        }

        bool all = axes == "All";
        var scaleDelta = new Vector3(
            all || axes.Contains('X') ? delta : 0f,
            all || axes.Contains('Y') ? delta : 0f,
            all || axes.Contains('Z') ? delta : 0f);
        if (scaleDelta == Vector3.Zero)
        {
            return;
        }

        socket.RelativeScale += scaleDelta;
        SceneViewer?.MarkRenderDirty();
    }

    #endregion
}
