using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.Animation;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;
using SkeletalMesh = LegendaryExplorerCore.Unreal.BinaryConverters.SkeletalMesh;
using StaticMesh = LegendaryExplorerCore.Unreal.BinaryConverters.StaticMesh;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

/// <summary>
/// Temporary mesh attached to a <see cref="SkeletalMeshSocketItem"/> inside Meshplorer's 3D viewport
/// for visual socket alignment. Never modifies the mesh or socket exports.
/// </summary>
public sealed class SocketPreviewAttachment : IDisposable
{
    public string DisplayName { get; }
    public string MeshClassName { get; }
    public string SourceFilePath { get; }
    public int SourceUIndex { get; }
    public bool IsSkeletalMesh { get; }
    public bool IsWeaponMesh { get; }
    public bool HasHolsteredPose => HolsteredPosePlayer is not null;
    public string HolsteredSequenceName { get; }

    internal IMEPackage OwnedPackage { get; }
    internal ExportEntry SourceExport { get; }
    internal SkeletalMesh SkeletalBinary { get; }
    internal StaticMesh StaticBinary { get; }
    internal ModelPreview<WorldVertex> StandardPreview { get; set; }
    internal ModelPreview<LEVertex> GamePreview { get; set; }
    internal LegacySkinnedMeshRenderer SkinnedRenderer { get; set; }
    internal AnimSequencePlayer NormalPosePlayer { get; }
    internal AnimSequencePlayer HolsteredPosePlayer { get; }
    internal AnimSequencePlayer BindPosePlayer { get; }
    internal float HolsteredPoseTime { get; }
    internal Matrix4x4 MeshOriginOffset { get; }
    internal IReadOnlyList<string> FallbackAnimPackagePaths { get; }

    public bool IsVisible { get; set; } = true;
    public bool IsHolstered { get; set; }

    internal SocketPreviewAttachment(
        ExportEntry sourceExport,
        IMEPackage ownedPackage,
        string sourceFilePath,
        SkeletalMesh skeletalBinary,
        StaticMesh staticBinary,
        ResolvedWeaponPoses weaponPoses,
        IReadOnlyList<string> fallbackAnimPackagePaths)
    {
        SourceExport = sourceExport;
        OwnedPackage = ownedPackage;
        SourceFilePath = sourceFilePath;
        SourceUIndex = sourceExport.UIndex;
        DisplayName = sourceExport.ObjectName.Instanced;
        MeshClassName = sourceExport.ClassName;
        SkeletalBinary = skeletalBinary;
        StaticBinary = staticBinary;
        IsSkeletalMesh = skeletalBinary is not null;
        IsWeaponMesh = weaponPoses?.IsWeaponMesh == true;
        NormalPosePlayer = weaponPoses?.NormalPosePlayer;
        HolsteredPosePlayer = weaponPoses?.HolsteredPosePlayer;
        HolsteredPoseTime = weaponPoses?.HolsteredPoseTime ?? 0f;
        HolsteredSequenceName = weaponPoses?.HolsteredSequenceName;
        FallbackAnimPackagePaths = fallbackAnimPackagePaths ?? [];

        if (skeletalBinary is not null)
        {
            MeshOriginOffset = Matrix4x4.CreateTranslation(skeletalBinary.Origin)
                             * ActorUtils.ComposeLocalToWorld(Vector3.Zero, skeletalBinary.RotOrigin, Vector3.One);
            if (skeletalBinary.RefSkeleton is { Length: > 0 })
            {
                BindPosePlayer = new AnimSequencePlayer(skeletalBinary);
                BindPosePlayer.ComputeSkinningMatrices();
            }
        }
        else
        {
            MeshOriginOffset = Matrix4x4.Identity;
        }
    }

    internal AnimSequencePlayer ActivePosePlayer => IsHolstered
        ? HolsteredPosePlayer ?? NormalPosePlayer ?? BindPosePlayer
        : NormalPosePlayer ?? BindPosePlayer;

    public void Dispose()
    {
        StandardPreview?.Dispose();
        StandardPreview = null;
        GamePreview?.Dispose();
        GamePreview = null;
        OwnedPackage?.Dispose();
    }
}

public sealed record SocketPreviewAttachmentSpec(
    string SourceFilePath,
    int SourceUIndex,
    bool IsHolstered,
    bool IsVisible,
    IReadOnlyList<string> FallbackAnimPackagePaths);

public partial class MeshRenderer
{
    private Dictionary<int, SocketPreviewAttachmentSpec> _pendingPreservedSocketAttachments;

    /// <summary>
    /// Temporarily attaches a StaticMesh or SkeletalMesh export to <paramref name="socket"/> for
    /// viewport preview. Passing <paramref name="externalFilePath"/> opens that package and disposes
    /// it automatically when the attachment is cleared or unloaded.
    /// </summary>
    public async Task<bool> AttachPreviewMeshToSocketAsync(
        SkeletalMeshSocketItem socket,
        string externalFilePath,
        int exportUIndex,
        bool startHolstered = false,
        bool isVisible = true,
        IReadOnlyList<string> fallbackAnimPackagePaths = null)
    {
        if (socket is null || CurrentLoadedExport?.FileRef is not IMEPackage currentPackage)
        {
            return false;
        }

        int loadGeneration = _loadGeneration;
        BusyText = "Loading preview attachment…";
        BusyProgressIndeterminate = true;
        IsBusy = true;

        SocketPreviewAttachment attachment = null;
        try
        {
            attachment = await Task.Run(() =>
            {
                IMEPackage ownedPackage = null;
                try
                {
                    IMEPackage sourcePkg;
                    if (!string.IsNullOrWhiteSpace(externalFilePath))
                    {
                        ownedPackage = MEPackageHandler.OpenMEPackage(externalFilePath);
                        sourcePkg = ownedPackage;
                    }
                    else
                    {
                        sourcePkg = currentPackage;
                    }

                    if (!sourcePkg.TryGetUExport(exportUIndex, out ExportEntry meshExport))
                    {
                        throw new InvalidOperationException($"Export #{exportUIndex} was not found in the selected package.");
                    }

                    SkeletalMesh skm = null;
                    StaticMesh stm = null;
                    ResolvedWeaponPoses poses = null;

                    if (meshExport.IsA("SkeletalMesh"))
                    {
                        skm = ObjectBinary.From<SkeletalMesh>(meshExport);
                        poses = SocketWeaponPoseResolver.ResolveWeaponPoses(meshExport, skm, fallbackAnimPackagePaths);
                    }
                    else if (meshExport.IsA("StaticMesh"))
                    {
                        stm = ObjectBinary.From<StaticMesh>(meshExport);
                    }
                    else
                    {
                        throw new InvalidOperationException($"Only StaticMesh and SkeletalMesh exports can be attached (selected {meshExport.ClassName}).");
                    }

                    return new SocketPreviewAttachment(
                        meshExport,
                        ownedPackage,
                        externalFilePath,
                        skm,
                        stm,
                        poses,
                        fallbackAnimPackagePaths)
                    {
                        IsVisible = isVisible,
                        IsHolstered = startHolstered && poses?.HasHolsteredPose == true
                    };
                }
                catch
                {
                    ownedPackage?.Dispose();
                    throw;
                }
            }).ConfigureAwait(true);

            if (_disposed || loadGeneration != _loadGeneration || !Sockets.Contains(socket))
            {
                attachment.Dispose();
                return false;
            }

            if (MeshContext.IsReady)
            {
                BuildSocketAttachmentGpuPreview(attachment);
            }

            socket.SetPreviewAttachment(attachment);
            if (MeshContext.HasPendingGameShaderLoads)
            {
                LoadGameShaders();
            }
            SceneViewer?.MarkRenderDirty();
            return true;
        }
        catch (Exception ex)
        {
            attachment?.Dispose();
            MessageBox.Show(
                Window.GetWindow(this),
                $"Could not attach preview mesh:\n{ex.Message}",
                "Attachment Preview Error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    internal void BuildSocketAttachmentGpuPreview(SocketPreviewAttachment attachment)
    {
        if (attachment is null || !MeshContext.IsReady)
        {
            return;
        }

        if (attachment.SkeletalBinary is { } skm)
        {
            if (attachment.StandardPreview is null)
            {
                attachment.StandardPreview = new ModelPreview<WorldVertex>(MeshContext, skm, loadOnlyFirstLod: true);
            }
            if (CanUseGameShaders && RenderGameShader && attachment.GamePreview is null)
            {
                attachment.GamePreview = new ModelPreview<LEVertex>(MeshContext, skm, loadOnlyFirstLod: true);
            }
            if (attachment.SkinnedRenderer is null && skm.LODModels.Length > 0 && skm.RefSkeleton is { Length: > 0 })
            {
                var skinned = new LegacySkinnedMeshRenderer();
                skinned.BuildFromSkeletalMesh(attachment.SourceExport.Game, skm.LODModels[0]);
                attachment.SkinnedRenderer = skinned;
            }
            ApplySocketAttachmentPose(attachment);
        }
        else if (attachment.StaticBinary is { } stm)
        {
            if (attachment.StandardPreview is null)
            {
                attachment.StandardPreview = new ModelPreview<WorldVertex>(MeshContext, stm, 0);
            }
            if (CanUseGameShaders && RenderGameShader && attachment.GamePreview is null)
            {
                attachment.GamePreview = new ModelPreview<LEVertex>(MeshContext, stm, 0);
            }
        }
    }

    internal void ApplySocketAttachmentPose(SocketPreviewAttachment attachment)
    {
        if (attachment is null || !MeshContext.IsReady
            || attachment.SkinnedRenderer is null
            || attachment.ActivePosePlayer is not { } player)
        {
            return;
        }

        if (attachment.IsHolstered && attachment.HolsteredPosePlayer is not null)
        {
            player.CurrentTime = attachment.HolsteredPoseTime;
        }
        else
        {
            player.CurrentTime = 0f;
        }

        player.ComputeSkinningMatrices();
        if (attachment.StandardPreview is { LODs.Count: > 0 })
        {
            attachment.SkinnedRenderer.UpdateSkinning(MeshContext.ImmediateContext, attachment.StandardPreview.LODs[0].Mesh, player);
        }
        if (attachment.GamePreview is { LODs.Count: > 0 })
        {
            attachment.SkinnedRenderer.UpdateSkinning(MeshContext.ImmediateContext, attachment.GamePreview.LODs[0].Mesh, player);
        }
        SceneViewer?.MarkRenderDirty();
    }

    private void UpdateSocketAttachmentTransforms()
    {
        if (!IsSkeletalMesh || IsMorphEditorMode || Sockets.Count == 0 || !MeshContext.IsReady)
        {
            return;
        }

        bool queuedGameShaders = false;
        foreach (SkeletalMeshSocketItem socket in Sockets)
        {
            if (socket.PreviewAttachment is not { IsVisible: true } attachment)
            {
                continue;
            }

            if (attachment.StandardPreview is null
                || (CanUseGameShaders && RenderGameShader && attachment.GamePreview is null))
            {
                BuildSocketAttachmentGpuPreview(attachment);
                queuedGameShaders = queuedGameShaders || MeshContext.HasPendingGameShaderLoads;
            }

            Matrix4x4 socketWorld = SkeletalMeshSocketMath.ComputeSocketWorldMatrix(
                socket.RelativeLocation,
                socket.RelativeRotation,
                socket.RelativeScale,
                socket.GetParentBoneWorldTransform());
            Matrix4x4 world = attachment.MeshOriginOffset * socketWorld;

            if (attachment.StandardPreview is { LODs.Count: > 0 })
            {
                attachment.StandardPreview.LODs[0].Mesh.LocalToWorld = world;
            }
            if (attachment.GamePreview is { LODs.Count: > 0 })
            {
                attachment.GamePreview.LODs[0].Mesh.LocalToWorld = world;
            }
        }

        if (queuedGameShaders)
        {
            LoadGameShaders();
        }
    }

    private void RenderSocketAttachments(RenderPass pass)
    {
        if (!IsSkeletalMesh || IsMorphEditorMode || Sockets.Count == 0)
        {
            return;
        }

        foreach (SkeletalMeshSocketItem socket in Sockets)
        {
            if (socket.PreviewAttachment is not { IsVisible: true } attachment)
            {
                continue;
            }

            MeshContext.Wireframe = false;
            if (RenderSolid && attachment.StandardPreview is { LODs.Count: > 0 } standard)
            {
                standard.Render(pass, MeshContext, 0);
            }
            if (RenderGameShader && attachment.GamePreview is { LODs.Count: > 0 } game)
            {
                game.Render(pass, MeshContext, 0);
            }
        }
    }

    private void RenderSocketAttachmentWireframes()
    {
        if (!RenderWireframe || !IsSkeletalMesh || IsMorphEditorMode || Sockets.Count == 0)
        {
            return;
        }

        foreach (SkeletalMeshSocketItem socket in Sockets)
        {
            if (socket.PreviewAttachment is not { IsVisible: true } attachment
                || attachment.StandardPreview is not { LODs.Count: > 0 } standard)
            {
                continue;
            }

            MeshContext.RenderMeshAsWireframe(standard.LODs[0].Mesh);
        }
    }

    private Dictionary<int, SocketPreviewAttachmentSpec> CaptureSocketAttachmentSpecs()
    {
        Dictionary<int, SocketPreviewAttachmentSpec> specs = null;
        foreach (SkeletalMeshSocketItem socket in Sockets)
        {
            if (socket.PreviewAttachment is not { } attachment)
            {
                continue;
            }

            specs ??= [];
            specs[socket.SocketExport.UIndex] = new SocketPreviewAttachmentSpec(
                attachment.SourceFilePath,
                attachment.SourceUIndex,
                attachment.IsHolstered,
                attachment.IsVisible,
                attachment.FallbackAnimPackagePaths);
        }
        return specs;
    }

    private void RestorePreservedSocketAttachments()
    {
        Dictionary<int, SocketPreviewAttachmentSpec> specs = _pendingPreservedSocketAttachments;
        _pendingPreservedSocketAttachments = null;
        if (specs is null || specs.Count == 0)
        {
            return;
        }

        foreach ((int socketUIndex, SocketPreviewAttachmentSpec spec) in specs)
        {
            SkeletalMeshSocketItem socket = Sockets.FirstOrDefault(s => s.SocketExport.UIndex == socketUIndex);
            if (socket is not null)
            {
                _ = AttachPreviewMeshToSocketAsync(
                    socket,
                    spec.SourceFilePath,
                    spec.SourceUIndex,
                    spec.IsHolstered,
                    spec.IsVisible,
                    spec.FallbackAnimPackagePaths);
            }
        }
    }

    private void DisposeAllSocketAttachments()
    {
        foreach (SkeletalMeshSocketItem socket in Sockets)
        {
            socket.ClearPreviewAttachment();
        }
    }

    #region Attachment Picker UI Handlers

    private async void AttachWeaponPreview_Click(object sender, RoutedEventArgs e)
    {
        await PickAndAttachSkeletalMeshAsync("Attach Weapon Preview", initialDbFilter: "WPN_", startOnAssetDatabaseTab: true);
    }

    private async void AttachSkeletalMeshPreview_Click(object sender, RoutedEventArgs e)
    {
        await PickAndAttachSkeletalMeshAsync("Attach Skeletal Mesh Preview");
    }

    private async Task PickAndAttachSkeletalMeshAsync(string title, string initialDbFilter = null, bool startOnAssetDatabaseTab = false)
    {
        if (SelectedSocket is not { } socket || CurrentLoadedExport?.FileRef is not IMEPackage package)
        {
            return;
        }

        var picker = new SkeletalMeshPickerDialog(
            package.Game,
            package,
            Window.GetWindow(this),
            title: title,
            initialDbFilter: initialDbFilter,
            startOnAssetDatabaseTab: startOnAssetDatabaseTab);
        if (picker.ShowDialog() != true || picker.SelectedResult is not { } result)
        {
            return;
        }

        await AttachPreviewMeshToSocketAsync(
            socket,
            result.FilePath,
            result.UIndex,
            fallbackAnimPackagePaths: picker.SelectedAlternateFilePaths);
    }

    private async void AttachStaticMeshPreview_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSocket is not { } socket || CurrentLoadedExport?.FileRef is not IMEPackage package)
        {
            return;
        }

        var picker = new StaticMeshPickerDialog(
            package.Game,
            package,
            Window.GetWindow(this),
            title: "Attach Static Mesh Preview");
        if (picker.ShowDialog() != true || picker.SelectedResult is not { } result)
        {
            return;
        }

        await AttachPreviewMeshToSocketAsync(socket, result.FilePath, result.UIndex);
    }

    private void ClearSocketAttachmentPreview_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSocket is not { } socket) return;
        socket.ClearPreviewAttachment();
        SceneViewer?.MarkRenderDirty();
    }

    #endregion
}
