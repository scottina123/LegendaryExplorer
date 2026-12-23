using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.SharpDX;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.Animation;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class MeshRenderer
{
    // Hair and each entry in m_oOtherMeshes have their own bind pose, bone indices and LOD counts.
    private sealed class MorphAttachment(ExportEntry export, SkeletalMesh mesh, bool hair) : IDisposable
    {
        public readonly ExportEntry Export = export;
        public readonly bool Hair = hair;
        public readonly MeshBone[] Bind = CloneSkeleton(mesh.RefSkeleton);
        public readonly MeshBone[] Edited = CloneSkeleton(mesh.RefSkeleton);
        public readonly MorphSkinInfluences[][] Influences = BuildMorphSkinningInfluences(mesh);
        public readonly Vector3[][] Positions = mesh.LODModels
            .Select(lod => lod.VertexBufferGPUSkin.VertexData.Select(v => v.Position).ToArray()).ToArray();
        public ModelPreview<WorldVertex> StandardPreview;
        public ModelPreview<LEVertex> GamePreview;
        public MorphFaceFxPlayer Player;
        public bool[] GameLodDirty = [];
        public bool[] StandardLodDirty = [];

        public void Dispose()
        {
            StandardPreview?.Dispose();
            GamePreview?.Dispose();
        }
    }

    private readonly List<MorphAttachment> morphAttachments = [];
    private MorphAttachment MorphHair => morphAttachments.FirstOrDefault(item => item.Hair);
    private MeshBone[] MorphHairBindSkeleton => MorphHair?.Bind ?? [];
    private MorphSkinInfluences[][] MorphHairSkinningInfluences => MorphHair?.Influences ?? [];
    private ModelPreview<WorldVertex> MorphHairLEXPreview => MorphHair?.StandardPreview;
    private ModelPreview<LEVertex> MorphHairGameShaderPreview => MorphHair?.GamePreview;

    private MorphAttachment BuildAttachment(ExportEntry export, SkeletalMesh mesh, bool hair)
    {
        var item = new MorphAttachment(export, mesh, hair);
        try
        {
            if (item.Positions.Length == 0 || item.Positions[0].Length == 0)
                throw new InvalidDataException("The mesh has no vertices.");
            if (GameShaderPreview != null)
                item.GamePreview = new ModelPreview<LEVertex>(MeshContext, mesh);
            item.StandardPreview = new ModelPreview<WorldVertex>(MeshContext, mesh);
            return item;
        }
        catch
        {
            item.Dispose();
            throw;
        }
    }

    private string LoadMorphAttachments(MeshPreviewLoad load)
    {
        foreach (var (export, mesh, hair) in load.Attachments)
        {
            try
            {
                morphAttachments.Add(BuildAttachment(export, mesh, hair));
                if (hair) MorphHairMeshPath = $"m_oHairMesh: {export.InstancedFullPath} ({Path.GetFileName(export.FileRef.FilePath)})";
            }
            catch (Exception exception)
            {
                load.AttachmentErrors.Add($"Could not render {export.ObjectName.Instanced}: {exception.Message}");
            }
        }
        if (!HasUnsavedMorphChanges) SetInitialMorphState();
        return string.Join(" ", load.AttachmentErrors);
    }

    private void FlushDirtyMorphAttachmentGeometry()
    {
        if (morphAttachments.Count == 0) return;
        bool needUpdate = false;
        foreach (var item in morphAttachments)
        {
            if (item.Positions.Length == 0) continue;
            int lod = Math.Clamp(CurrentLOD, 0, item.Positions.Length - 1);
            bool needGame = RenderGameShader && item.GamePreview is not null && lod < item.GameLodDirty.Length && item.GameLodDirty[lod];
            bool needStandard = (RenderSolid || RenderWireframe) && item.StandardPreview is not null && lod < item.StandardLodDirty.Length && item.StandardLodDirty[lod];
            if (needGame || needStandard)
            {
                needUpdate = true;
                break;
            }
        }
        if (needUpdate) UpdateMorphAttachmentGeometry(currentLodOnly: true);
    }

    private void UpdateMorphAttachmentGeometry(bool currentLodOnly = false)
    {
        if (morphAttachments.Count == 0) return;
        var positions = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        foreach (MorphBoneEditorItem item in MorphSkeletonItems)
        {
            positions[item.Name] = item.Position;
        }
        foreach (var item in morphAttachments)
        {
            if (item.Bind.Length == 0) continue;
            if (item.GameLodDirty.Length != item.Positions.Length)
            {
                item.GameLodDirty = new bool[item.Positions.Length];
                item.StandardLodDirty = new bool[item.Positions.Length];
            }
            Array.Fill(item.GameLodDirty, true);
            Array.Fill(item.StandardLodDirty, true);

            for (int i = 0; i < item.Edited.Length; i++)
                item.Edited[i].Position = positions.GetValueOrDefault(item.Bind[i].Name.Instanced, item.Bind[i].Position);

            Matrix4x4[] matrices;
            if (morphFaceFxPoseActive && item.Player != null)
            {
                item.Player.SetCurrentTime((float)morphFaceFxPosition);
                matrices = item.Player.ComputeSkinningMatrices();
            }
            else matrices = ComputeSkinningMatrices(item.Bind, item.Edited);

            bool updateGame = RenderGameShader && item.GamePreview is not null;
            bool updateStandard = (RenderSolid || RenderWireframe || !updateGame) && item.StandardPreview is not null;
            int targetLod = Math.Clamp(CurrentLOD, 0, Math.Max(0, item.Positions.Length - 1));
            for (int lod = 0; lod < item.Positions.Length; lod++)
            {
                if (lod != targetLod) continue;
                var game = updateGame ? item.GamePreview?.LODs.ElementAtOrDefault(lod)?.Mesh : null;
                var standard = updateStandard ? item.StandardPreview?.LODs.ElementAtOrDefault(lod)?.Mesh : null;
                if (game is null && standard is null) continue;
                for (int i = 0; i < item.Positions[lod].Length; i++)
                {
                    var position = SkinPosition(item.Positions[lod][i], lod, i, matrices, item.Influences);
                    if (game is not null && i < game.Vertices.Count) game.Vertices[i] = game.Vertices[i].WithPosition(position);
                    if (standard is not null && i < standard.Vertices.Count) standard.Vertices[i] = standard.Vertices[i].WithPosition(position);
                }
                if (game is not null)
                {
                    UploadMorphMeshVertices(game);
                    item.GameLodDirty[lod] = false;
                }
                if (standard is not null)
                {
                    UploadMorphMeshVertices(standard);
                    item.StandardLodDirty[lod] = false;
                }
            }
        }
    }

    internal bool IsMorphAttachmentHidden(bool hair) => hair ? HideMorphHair : HideMorphGear;

    private void RenderMorphAttachments(RenderPass pass)
    {
        foreach (var item in morphAttachments)
        {
            if (IsMorphAttachmentHidden(item.Hair)) continue;
            MeshContext.Wireframe = false;
            if (RenderSolid && item.StandardPreview is { LODs.Count: > 0 } standard)
                standard.Render(pass, MeshContext, Math.Clamp(CurrentLOD, 0, standard.LODs.Count - 1));
            if (RenderGameShader && item.GamePreview is { LODs.Count: > 0 } game)
                game.Render(pass, MeshContext, Math.Clamp(CurrentLOD, 0, game.LODs.Count - 1));
        }
    }

    private void RenderMorphAttachmentWireframes()
    {
        if (!RenderWireframe) return;
        foreach (var item in morphAttachments)
        {
            if (IsMorphAttachmentHidden(item.Hair) || item.StandardPreview is not { LODs.Count: > 0 } preview) continue;
            MeshContext.RenderMeshAsWireframe(preview.LODs[Math.Clamp(CurrentLOD, 0, preview.LODs.Count - 1)].Mesh);
        }
    }

    private void DisposeMorphAttachments()
    {
        foreach (var item in morphAttachments) item.Dispose();
        morphAttachments.Clear();
    }

    // Keep only mesh references in history. Reuse live previews and build missing ones
    // before releasing any of the current attachments in case an asset fails to load.
    private bool RestoreMorphAttachments((ExportEntry Export, bool Hair)[] requested)
    {
        if (requested.SequenceEqual(morphAttachments.Select(a => (a.Export, a.Hair)))) return false;
        var remaining = morphAttachments.ToList();
        var restored = new List<MorphAttachment>();
        try
        {
            foreach (var (export, hair) in requested)
            {
                var existing = remaining.FirstOrDefault(a => a.Export == export && a.Hair == hair);
                if (existing != null) remaining.Remove(existing);
                restored.Add(existing ?? BuildAttachment(export, ObjectBinary.From<SkeletalMesh>(export), hair));
            }
        }
        catch
        {
            foreach (var added in restored.Except(morphAttachments)) added.Dispose();
            throw;
        }
        foreach (var removed in remaining) removed.Dispose();
        morphAttachments.Clear();
        morphAttachments.AddRange(restored);
        return true;
    }

    private bool isMorphDraft;
    internal bool IsMorphDraft
    {
        get => isMorphDraft;
        set
        {
            isMorphDraft = value;
            // Showing every available feature at once would cover the new face in callouts.
            if (value) ShowMorphRegionLabels = false;
            OnPropertyChanged(nameof(ShowMorphSaveButtons));
        }
    }

    public bool ShowMorphSaveButtons => !IsMorphDraft;
    private bool morphPreviewReady;
    public bool MorphPreviewReady
    {
        get => morphPreviewReady;
        private set => SetProperty(ref morphPreviewReady, value);
    }

    internal ExportEntry DraftHair => MorphHair?.Export;
    internal IEnumerable<ExportEntry> DraftGear => morphAttachments.Where(a => !a.Hair).Select(a => a.Export);
    internal event Action DraftAttachmentsChanged;

    // Replacing an accessory must not reload the face or lose the user's live sculpt.
    internal void SetDraftAttachment(ExportEntry mesh, bool hair)
    {
        if (!IsMorphDraft || !MorphPreviewReady || mesh.ClassName != "SkeletalMesh" || mesh.FileRef != CurrentLoadedExport.FileRef
            || mesh == MorphBaseHeadExport)
            throw new InvalidOperationException("Choose a mesh in the current morph preview.");
        if (morphAttachments.Any(item => item.Export == mesh))
            throw new InvalidOperationException("This mesh is already attached.");
        var added = BuildAttachment(mesh, ObjectBinary.From<SkeletalMesh>(mesh), hair);
        if (hair)
        {
            if (MorphHair is { } previous)
            {
                morphAttachments.Remove(previous);
                previous.Dispose();
            }
            RemoveMorphHairMesh = false;
            HideMorphHair = false;
        }
        else
        {
            HideMorphGear = false;
        }
        morphAttachments.Add(added);
        SyncDraftAttachments();
        MarkMorphChanged(hair ? $"Set hair to {mesh.ObjectName.Instanced}" : $"Add gear {mesh.ObjectName.Instanced}");
        if (SelectedMorphFaceFxLine != null) PrepareMorphFaceFxLine();
        UpdateMorphAttachmentGeometry();
        ApplyMorphMaterialOverridePreview();
        LoadGameShaders();
    }

    internal void RemoveDraftAttachment(ExportEntry mesh)
    {
        if (IsMorphDraft) RemoveMorphAttachment(morphAttachments.FirstOrDefault(item => item.Export == mesh));
    }

    private void RemoveMorphAttachment(MorphAttachment item)
    {
        if (item == null) return;
        morphAttachments.Remove(item);
        item.Dispose();
        if (IsMorphDraft)
        {
            SyncDraftAttachments();
            MarkMorphChanged($"Remove {(item.Hair ? "hair" : "gear")} {item.Export.ObjectName.Instanced}");
        }
    }

    private void SyncDraftAttachments()
    {
        ClearMorphViewportSelection();
        InvalidateMorphRegions();
        MorphHairMeshPath = DraftHair is { } hair ? $"m_oHairMesh: {hair.InstancedFullPath}" : "m_oHairMesh is not set.";
        var props = CurrentLoadedExport.GetProperties();
        props.AddOrReplaceProp(new ObjectProperty(DraftHair?.UIndex ?? 0, "m_oHairMesh"));
        props.AddOrReplaceProp(new ArrayProperty<ObjectProperty>(DraftGear.Select(e => new ObjectProperty(e.UIndex)), "m_oOtherMeshes"));
        CurrentLoadedExport.WriteProperties(props);
        DraftAttachmentsChanged?.Invoke();
    }

    internal void ApplyMorphDraft()
    {
        if (!IsMorphDraft || !MorphPreviewReady || !CanEditMorph)
            throw new InvalidOperationException("Wait for the morph preview to finish loading.");
        WriteMorphEditorValues(CurrentLoadedExport);
    }
}
