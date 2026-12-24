using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Lightmaps.Lightmass;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Microsoft.Win32;
using LegendaryExplorer.Tools.PackageEditor;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.LevelEditor;

public partial class LevelEditor
{
    private readonly LinkedFileEdits LinkedEdits = new();
    public ExportEntry GetDecalDestinationLevel(IMEPackage package) =>
        OpenFiles.FirstOrDefault(f => f.Package == package && !f.IsReadOnly)?.LevelExport;

    /// <summary>Register files changed by one committed operation so they are saved or discarded together.</summary>
    internal void RegisterLinkedFileEdits(params OpenLevelFile[] files) => LinkedEdits.Register(files);

    private bool CanSaveLinkedFiles(IEnumerable<OpenLevelFile> files)
    {
        if (files.FirstOrDefault(f => f.IsReadOnly) is not { } blocked) return true;
        MessageBox.Show(this, $"Saving these linked edits also requires saving {blocked.FileName}, which is read-only.", "Linked file edits");
        return false;
    }

    private async void DeleteActor(object parameter)
    {
        var targets = ResolveActionTargets(parameter);
        if (targets.Count == 0) return;
        if ((SceneMutationRefusal ?? DeleteRefusal(targets)) is { } refusal)
        {
            StatusBar_LeftMostText.Text = $"Nothing was deleted. {refusal}";
            return;
        }
        try
        {
            var drafts = targets.Where(a => a.IsDraft).ToList();
            var committed = targets.Where(a => !a.IsDraft).ToList();
            if (committed.Count == 0)
            {
                UndoHistory.Push(drafts.Count == 1
                    ? drafts[0].DeleteDraft()
                    : PendingActorDeletion.DeleteTogether(drafts.Select(d => (d, (ActorDeletionPlan)null)).ToList()));
                return;
            }
            string checkingLabel = committed.Count == 1 ? committed[0].ActorName : $"{committed.Count} actors";
            ActorDeletionPlan[] plans = await WhileCheckingReferences(checkingLabel, () => ActorDeletionPlan.PrepareTogetherAsync(committed));
            if (!CanMutateScene) throw new InvalidOperationException("The editor state changed during reference inspection. Retry deletion.");
            IReadOnlyList<ActorProxy> going = committed;
            var committedSet = committed.ToHashSet();
            bool hasExternalAttached = committed.Any(a => ActorDeletionPlan.AttachedActors(a).Any(att => !committedSet.Contains(att)));
            if (hasExternalAttached)
            {
                var attached = await WhileCheckingReferences(checkingLabel, () => ActorDeletionPlan.FindAttachedAsync(committed, plans));
                //(with nothing to decide, what can't be deleted is detached, as the deletion's status says: mostly navigation points, on most of what's placed)
                if (attached.All.Going.Count > committed.Count)
                {
                    if (AskAboutAttached(attached) is not { } chosen) return;
                    (going, plans) = (chosen.Going, chosen.Plans);
                }
            }
            for (int i = 0; i < plans.Length; i++) plans[i].RequireAllowed();
            var (decals, withDecals) = await WhileCheckingReferences(checkingLabel, () => ActorDeletionPlan.FindEmptiedDecalsAsync(going, plans));
            if (decals.Count != 0)
            {
                string subject = targets.Count == 1 ? targets[0].ActorName : "the selected actors";
                string question = decals.Count == 1 ? $"Deleting {subject} leaves the decal {decals[0].ActorName} with nothing to project onto. Delete it too?"
                    : $"Deleting {subject} leaves {decals.Count} decals with nothing to project onto. Delete them too?\n\n{ActorDeletionPlan.Listed(decals.Select(d => d.ActorName).ToArray())}";
                var answer = MessageBox.Show(this, question, "Delete actor", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
                if (answer is not (MessageBoxResult.Yes or MessageBoxResult.No)) return;
                if (answer == MessageBoxResult.Yes) (going, plans) = ([.. going, .. decals], withDecals);
            }
            if (!CanMutateScene) throw new InvalidOperationException("The editor state changed during reference inspection. Retry deletion.");
            var allDeletions = new List<(ActorProxy Actor, ActorDeletionPlan Plan)>(drafts.Count + going.Count);
            foreach (var draft in drafts) allDeletions.Add((draft, null));
            for (int i = 0; i < going.Count; i++) allDeletions.Add((going[i], plans[i]));
            UndoHistory.Push(allDeletions.Count == 1
                ? allDeletions[0].Actor.Delete(allDeletions[0].Plan)
                : PendingActorDeletion.DeleteTogether(allDeletions));
        }
        catch (ActorDeletionBlockedException blocked)
        {
            //(the editor waits for it, while what it lists is changed in the Sequence Editor)
            new DeletionBlockedDialog(blocked).ShowOver(this);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            MessageBox.Show(this, error.Message, "Delete actor");
        }
    }

    private async Task<T> WhileCheckingReferences<T>(string label, Func<Task<T>> check)
    {
        SetBusy($"Checking references to {label}...");
        try { return await check(); }
        finally { EndBusy(); }
    }

    /// <summary>Asks what's to go with an actor of what's attached to it (<see cref="AttachedDependents.Question"/>)</summary>
    /// <returns>The answer, or null if its deletion was cancelled</returns>
    /// <summary>Shows <paramref name="export"/> in a Package Editor: one that already has its package, if one does</summary>
    internal static void OpenInPackageEditor(ExportEntry export)
    {
        if (export.FileRef.Users.OfType<PackageEditorWindow>().FirstOrDefault() is { } editor)
        {
            editor.GoToNumber(export.UIndex);
            editor.RestoreAndBringToFront();
            return;
        }
        editor = new PackageEditorWindow();
        editor.Show();
        editor.LoadPackage(export.FileRef, export.UIndex);
        editor.Activate();
    }

    private DeletionChoice AskAboutAttached(AttachedDependents attached)
    {
        bool anyRequired = attached.Least.Going.Count > attached.BaseCount;
        bool anyOptional = attached.Least.Going.Count < attached.All.Going.Count;
        return MessageBox.Show(this, attached.Question(), "Delete actor", anyOptional ? MessageBoxButton.YesNoCancel : MessageBoxButton.OKCancel, MessageBoxImage.Question,
            anyRequired ? MessageBoxResult.Cancel : MessageBoxResult.No) switch
        {
            MessageBoxResult.Yes or MessageBoxResult.OK => attached.All,
            MessageBoxResult.No => attached.Least,
            _ => null
        };
    }

    /// <summary>
    /// Upgrade to Actor. A member with nothing else pending is upgraded in its package straight away, as the fork's other menu edits write (and as the
    /// Package Editor's Upgrade to Actor does), and its view replaced by the actor's. A copy that isn't committed yet, or a member with other uncommitted
    /// changes (which are written to it as a member), is upgraded by the next commit instead
    /// </summary>
    private void UpgradeActor(object parameter)
    {
        var targets = ResolveActionTargets(parameter);
        if (targets.Count == 0) return;
        if ((SceneMutationRefusal ?? UpgradeRefusal(targets)) is { } refusal)
        {
            MessageBox.Show(this, refusal, "Upgrade to Actor");
            return;
        }
        var members = targets.Where(a => a.IsCollectionMember).ToList();
        try
        {
            // Upgraded by the next commit: copies that aren't committed yet, and members with other uncommitted changes (written to them as members)
            var deferred = members.Where(m => m.IsDraft || m.HasChangesBesidesUpgrade || m.Export is null).ToList();
            if (deferred.Count > 0)
            {
                UndoHistory.Push(CollectionMemberUpgrade.UpgradeTogether(deferred));
                MessageBox.Show(this, deferred.Count == 1
                    ? $"{deferred[0].ActorName} has uncommitted changes, so it becomes an actor when changes are committed."
                    : $"{deferred.Count} of the members have uncommitted changes, so they become actors when changes are committed.", "Upgrade to Actor");
            }
            // Fork: the rest are upgraded in their packages now
            foreach (var member in members.Except(deferred))
            {
                var actorExport = CollectionMemberUpgrade.UpgradeInPackage(member.Export, RenderContext.PackageCache);
                ReplaceUpgradedMember(member, actorExport);
            }
            UpdateGlobalDirtyState();
        }
        catch (Exception error) when (error is not OutOfMemoryException) { MessageBox.Show(this, error.Message, "Upgrade to Actor"); }
    }

    /// <summary>Replaces the view of a member whose component is now <paramref name="actorExport"/>'s with a view of that actor, which stays selected if the member was</summary>
    private void ReplaceUpgradedMember(ActorProxy member, ExportEntry actorExport)
    {
        var file = member.OwningFile;
        var oldId = member.Id;
        var prevSelected = RenderContext.SelectedActors.ToList();
        bool wasSelected = prevSelected.Contains(member);
        RemoveActor(member);
        var actor = ActorProxy.Create(this, actorExport);
        if (actor is not null)
        {
            actor.OwningFile = file;
            AddActor(actor);
            selectionHistory.UpdateActors(id => id == oldId ? actor.Id : id);
            if (wasSelected)
            {
                SetSelection([.. prevSelected.Select(a => a == member ? actor : a)
                    .Where(a => a is { IsDisposed: false, IsInScene: true })], recordHistory: false);
            }
        }
        PruneSelectionHistory();
    }

    /// <summary>
    /// Commits every writable file's changes at once: never some files' alone, since a commit clears the undo history, which would lose the others'
    /// </summary>
    private bool CommitChanges() => PackageIsLoaded() && CommitChangesForFiles(OpenFiles.Where(f => !f.IsReadOnly));

    private bool CommitChangesForFiles(IEnumerable<OpenLevelFile> requested)
    {
        // A save or preview refresh reads the packages on another thread, and a scene edit or history step would be cut in two
        if (!CanMutateScene)
        {
            MessageBox.Show(this, SceneMutationRefusal, "Commit Changes");
            return false;
        }
        CancelViewportDrag();
        var files = requested.ToHashSet();
        // Other files' assets are opened from disk once for the commit, by the decal migration and the commit's own copying
        using var sources = new PackageCache();
        DecalPackageMigration migration;
        try
        {
            // Include receiving files so their pending receiver transforms are committed with the decal.
            var pending = new Queue<OpenLevelFile>(files);
            while (pending.TryDequeue(out var file))
            {
                foreach (var decal in file.Actors.OfType<DecalActorProxy>())
                {
                    decal.PrepareDecalCommit();
                    if (decal.ProjectionPackage != file.Package)
                    {
                        var target = OpenFiles.Single(f => f.Package == decal.ProjectionPackage);
                        if (files.Add(target)) pending.Enqueue(target);
                    }
                }
            }
            foreach (var spline in files.SelectMany(f => f.Actors).OfType<SplineActorProxy>().Where(s => s.IsDirty))
                spline.ValidateConnectionsForCommit();
            migration = DecalPackageMigration.Prepare(files.SelectMany(f => f.Actors).OfType<DecalActorProxy>(), sources);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            MessageBox.Show(this, error.Message, "Commit Changes");
            return false;
        }
        var movedReplacements = new Dictionary<ActorProxy, ActorProxy>();
        using (migration)
        {
            // Before the commit begins, which then installs them: the shaders of the terrains its materials change, compiled with progress shown
            var terrainBuilds = CompileTerrainsForCommit(OpenFiles.Where(files.Contains));
            if (terrainBuilds is null) return false;
            // The decal migration and every actor write are one package edit: a failure anywhere restores all the files and leaves every edit pending.
            // It's made on this thread, and with pending deletions it includes a scan of each package for references. Only the cursor shows it: drawing
            // the busy overlay first would mean running the dispatcher's queue in the middle of the commit
            Exception failure = null;
            // Collection members the commit makes actors of (Upgrade to Actor, or a decal that needs one). Their views are of the member, so they're
            // replaced by views of the actors afterwards, as a migrated actor's is. A copy of a member is drawn from its new export like any other copy
            var moved = migration.Moves.Select(m => (ActorProxy)m.Actor).ToHashSet();
            var upgrading = files.SelectMany(f => f.Actors).Where(a => a.UpgradePending && !a.IsDraft && a.Export is not null && !moved.Contains(a)).ToList();
            Mouse.OverrideCursor = Cursors.Wait;
            try { ActorCommit.Commit(OpenFiles.Where(files.Contains).ToList(), migration.Apply, migration.Moves.Select(m => (ActorProxy)m.Actor).ToHashSet(), sources, terrainBuilds: terrainBuilds); }
            catch (Exception error) when (error is not OutOfMemoryException) { failure = error; }
            finally
            {
                Mouse.OverrideCursor = null;
                foreach (var build in terrainBuilds) build.Dispose();
            }
            if (failure is not null)
            {
                MessageBox.Show(this, $"Nothing was committed: {failure.Message}", "Commit Changes");
                return false;
            }
            ClearCommittedMaterials(OpenFiles.Where(files.Contains));
            var prevSelected = RenderContext.SelectedActors.ToList();
            if (migration.Moves.Count > 0)
            {
                var removedMoves = new List<ActorProxy>(migration.Moves.Count);
                foreach (var move in migration.Moves)
                {
                    var target = OpenFiles.Single(f => f.Package == move.Destination);
                    RegisterLinkedFileEdits(move.Actor.OwningFile, target);
                    removedMoves.Add(move.Actor);
                }
                RemoveActors(removedMoves);

                var addedMoves = new List<ActorProxy>(migration.Moves.Count);
                foreach (var move in migration.Moves)
                {
                    var actor = ActorProxy.Create(this, move.Destination.GetUExport(move.ActorIndex));
                    actor.OwningFile = OpenFiles.Single(f => f.Package == move.Destination);
                    addedMoves.Add(actor);
                    movedReplacements[move.Actor] = actor;
                }
                AddActors(addedMoves);
            }
            if (movedReplacements.Count > 0 && prevSelected.Any(movedReplacements.ContainsKey))
            {
                SetSelection([.. prevSelected.Select(a => movedReplacements.GetValueOrDefault(a, a))], recordHistory: false);
            }
            foreach (var member in upgrading)
            {
                // The commit moved the member's component under the actor it made (CollectionMemberUpgrade.MakeActor)
                if (member.Export.Parent is ExportEntry actorExport && actorExport != member.MemberCollection) ReplaceUpgradedMember(member, actorExport);
            }
        }
        UpdateGlobalDirtyState();
        //(undone pastes go with the history, which releases their copied actors. A committed paste's view still has its copied actor until it's drawn from
        //its export: ProcessPreviewUpdates)
        ClearUndoHistory();
        PruneSelectionHistory(movedReplacements.ToDictionary(pair => pair.Key.Id, pair => pair.Value.Id));
        //(the history's steps, and the committed actors' picks, are let go of: an empty history raises nothing)
        ReleaseUnused();
        return true;
    }

    private void ClearUndoHistory()
    {
        UndoHistory.Clear();
        _preEditSnapshot = selectedActor?.SnapshotTransform();
        _preEditLightSettings = SelectedLight?.Settings;
    }

    private async void SaveAllFiles()
    {
        if (!CanChangeFiles) return;
        //(every file is read-only meanwhile, which a save would skip)
        if (IsMaterialEditing)
        {
            MessageBox.Show(this, MaterialEditingRefusal, "Save All");
            return;
        }
        if (IsDirty)
        {
            switch (MessageBox.Show("Do you want to commit your Level Editor changes before saving all files?", "Uncommitted changes", MessageBoxButton.YesNoCancel))
            {
                case MessageBoxResult.Yes:
                    CommitChanges();
                    if (IsDirty) return;
                    break;
                case MessageBoxResult.No:
                    break;
                case MessageBoxResult.Cancel:
                default:
                    return;
            }
        }
        if (!CanChangeFiles || IsMaterialEditing) return;
        if (!CanSaveLinkedFiles(LinkedEdits.FilesWithPendingEdits)) return;
        try
        {
            foreach (var file in OpenFiles.ToList())
            {
                if (!file.IsDisposed && !file.IsReadOnly && file.Package.IsModified)
                {
                    //fork: warns when this isn't the highest mounted copy of the file
                    if (!await file.Package.SaveWithMountWarningAsync(this)) return;
                }
            }
            LinkedEdits.RemoveSavedGroups();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            MessageBox.Show(this, $"Could not save files:\n{ex.Message}", "Save All");
        }
    }

    private async void SaveSingleFileExecute(object parameter)
    {
        if (!CanChangeFiles) return;
        OpenLevelFile file = ResolveFileParameter(parameter);
        if (file is null) return;
        if (IsMaterialEditing)
        {
            MessageBox.Show(this, MaterialEditingRefusal, $"Save {file.FileName}");
            return;
        }
        if (file.IsReadOnly) return;

        if (file.IsDirty)
        {
            switch (MessageBox.Show($"Do you want to commit your Level Editor changes (to every file) before saving {file.FileName}?", "Uncommitted changes", MessageBoxButton.YesNoCancel))
            {
                case MessageBoxResult.Yes:
                    if (!CommitChanges()) return;
                    break;
                case MessageBoxResult.No:
                    break;
                case MessageBoxResult.Cancel:
                default:
                    return;
            }
        }
        if (!CanChangeFiles || IsMaterialEditing || !OpenFiles.Contains(file)) return;
        var filesToSave = LinkedEdits.GetLinkedFiles(file).ToList();
        if (!CanSaveLinkedFiles(filesToSave)) return;
        try
        {
            foreach (var related in filesToSave)
            {
                if (related.IsDisposed) continue;
                //fork: warns when this isn't the highest mounted copy of the file
                if (!await related.Package.SaveWithMountWarningAsync(this)) return;
            }
            LinkedEdits.RemoveSavedGroups();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            MessageBox.Show(this, $"Could not save {file.FileName}:\n{ex.Message}", $"Save {file.FileName}");
        }
    }
}
