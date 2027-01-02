using System;
using System.Collections.Generic;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.VfxCreator.Models;

namespace LegendaryExplorer.Tools.VfxCreator.UI;

/// <summary>
/// Snapshot-based mergeable undo action for <see cref="VfxProjectDocument"/> edits,
/// integrating directly with LEX's standard <see cref="UndoHistory"/> and <see cref="HistoryButton"/>.
/// </summary>
internal sealed class VfxDocumentUndoAction(
    string description,
    string mergeKey,
    VfxProjectDocument beforeSnapshot,
    VfxProjectDocument afterSnapshot,
    Action<VfxProjectDocument> applySnapshot) : IMergeableUndoAction
{
    private readonly VfxProjectDocument before = beforeSnapshot.Clone();
    private VfxProjectDocument after = afterSnapshot.Clone();
    private readonly string key = mergeKey;

    public string Description { get; } = description;
    public bool IsOrphaned => false;
    public IEnumerable<object> Subjects => [];
    public IEnumerable<AssetReference> Assets => [];

    public void Undo() => applySnapshot(before.Clone());

    public void Redo() => applySnapshot(after.Clone());

    public bool TryMerge(IUndoAction next, bool continuous)
    {
        if (!continuous || string.IsNullOrEmpty(key) || next is not VfxDocumentUndoAction other || other.key != key)
        {
            return false;
        }
        after = other.after.Clone();
        return true;
    }
}
