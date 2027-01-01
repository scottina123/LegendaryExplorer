using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.Tools.PackageEditor.Experiments;
using LegendaryExplorer.Tools.SequenceObjects;
using LegendaryExplorerCore.Gammtek.Extensions.Collections.Generic;
using LegendaryExplorerCore.Matinee;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Piccolo.Event;
using Color = System.Windows.Media.Color;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.Sequence_Editor;

public sealed class SceneGroupAttachedTreeItem : NotifyPropertyChangedBase
{
    public ExportEntry Export { get; }
    public ExportEntry OwningInterpGroup { get; }
    public bool IsInterpGroup { get; }
    public bool IsTrack => !IsInterpGroup;
    public string PrimaryText { get; }
    public string SecondaryText { get; }
    public string BadgeText { get; }
    public System.Windows.Media.Brush AccentBrush { get; }
    public ObservableCollectionExtended<SceneGroupAttachedTreeItem> Children { get; } = [];

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public SceneGroupAttachedTreeItem(ExportEntry export, bool isInterpGroup, ExportEntry owningInterpGroup,
        string primaryText, string secondaryText, string badgeText, System.Windows.Media.Brush accentBrush)
    {
        Export = export;
        IsInterpGroup = isInterpGroup;
        OwningInterpGroup = owningInterpGroup;
        PrimaryText = primaryText;
        SecondaryText = secondaryText;
        BadgeText = badgeText;
        AccentBrush = accentBrush;
    }

    public IEnumerable<SceneGroupAttachedTreeItem> Flatten()
    {
        yield return this;
        foreach (SceneGroupAttachedTreeItem child in Children)
        {
            foreach (SceneGroupAttachedTreeItem nested in child.Flatten())
            {
                yield return nested;
            }
        }
    }
}

public partial class SequenceEditorWPF
{
    public ObservableCollectionExtended<SceneGroupAttachedTreeItem> SceneGroupAttachedNodes { get; } = new();

    private ExportEntry _activeSceneShopNode;
    private ExportEntry _activeSceneGroup;
    private ExportEntry _activeSceneGroupInterpData;
    private ExportEntry _sceneGroupContextClickedInterpGroup;
    private SceneGroupAttachedTreeItem _sceneGroupTreeContextItem;
    private int _suppressSceneGroupInterpreterUnloadDepth;
    private DispatcherOperation _pendingSceneGroupEditorsReload;
    private IMEPackage _lastSceneGroupMetadataPcc;

    private string _sceneGroupTabHeader = "Scene Group";
    public string SceneGroupTabHeader
    {
        get => _sceneGroupTabHeader;
        private set => SetProperty(ref _sceneGroupTabHeader, value);
    }

    private string _sceneGroupHeaderTitle = string.Empty;
    public string SceneGroupHeaderTitle
    {
        get => _sceneGroupHeaderTitle;
        private set => SetProperty(ref _sceneGroupHeaderTitle, value);
    }

    private string _sceneGroupHeaderDetails = string.Empty;
    public string SceneGroupHeaderDetails
    {
        get => _sceneGroupHeaderDetails;
        private set => SetProperty(ref _sceneGroupHeaderDetails, value);
    }

    private bool _hasActiveSceneGroup;
    public bool HasActiveSceneGroup
    {
        get => _hasActiveSceneGroup;
        private set => SetProperty(ref _hasActiveSceneGroup, value);
    }

    private bool _isActiveSceneShopNodeScene;
    public bool IsActiveSceneShopNodeScene
    {
        get => _isActiveSceneShopNodeScene;
        private set => SetProperty(ref _isActiveSceneShopNodeScene, value);
    }

    private bool _hasSelectedAttachedInterpGroup;
    public bool HasSelectedAttachedInterpGroup
    {
        get => _hasSelectedAttachedInterpGroup;
        private set => SetProperty(ref _hasSelectedAttachedInterpGroup, value);
    }

    private bool _canMoveSelectedInterpGroupUp;
    public bool CanMoveSelectedInterpGroupUp
    {
        get => _canMoveSelectedInterpGroupUp;
        private set => SetProperty(ref _canMoveSelectedInterpGroupUp, value);
    }

    private bool _canMoveSelectedInterpGroupDown;
    public bool CanMoveSelectedInterpGroupDown
    {
        get => _canMoveSelectedInterpGroupDown;
        private set => SetProperty(ref _canMoveSelectedInterpGroupDown, value);
    }

    private void UpdateSceneGroupPanelForSelection(SObj selectedObj, int? preferredExportUIndex = null,
        bool activateTab = false)
    {
        if (selectedObj?.Export == null || Pcc == null || selectedObj.Export.IsTrash())
        {
            ClearSceneGroupPanel();
            return;
        }

        ExportEntry export = selectedObj.Export;
        ExportEntry sceneNode = null;
        ExportEntry sceneGroup = null;

        if (export.IsA("SFXSceneGroup"))
        {
            sceneGroup = export;
        }
        else if (export.IsA("SFXSceneShopNodeScene"))
        {
            sceneNode = export;
            sceneGroup = SceneShopHelper.GetLinkedSceneGroup(export);
        }
        else
        {
            ClearSceneGroupPanel();
            return;
        }

        ExportEntry interpData = null;
        if (sceneGroup != null)
        {
            SceneShopHelper.TryGetParentInterpData(sceneGroup, out interpData);
        }
        if (interpData == null && sceneNode != null)
        {
            SceneShopHelper.TryGetParentInterpData(sceneNode, out interpData);
        }
        if (interpData == null && SelectedSequence != null)
        {
            SceneShopHelper.TryGetParentInterpData(SelectedSequence, out interpData);
        }

        _activeSceneShopNode = sceneNode;
        _activeSceneGroup = sceneGroup;
        _activeSceneGroupInterpData = interpData;
        IsActiveSceneShopNodeScene = sceneNode != null;
        HasActiveSceneGroup = sceneGroup != null && interpData != null;

        if (SceneGroupTab != null)
        {
            SceneGroupTab.Visibility = Visibility.Visible;
        }

        RebuildSceneGroupPanel(preferredExportUIndex);

        if (activateTab && SceneGroupTab != null && BottomTabControl != null)
        {
            BottomTabControl.SelectedItem = SceneGroupTab;
        }
    }

    private void RebuildSceneGroupPanel(int? preferredExportUIndex = null)
    {
        if (Pcc == null || (_activeSceneShopNode == null && _activeSceneGroup == null))
        {
            ClearSceneGroupPanel();
            return;
        }

        if (_lastSceneGroupMetadataPcc != Pcc && SceneGroup_MetadataEditor != null)
        {
            SceneGroup_MetadataEditor.LoadPccData(Pcc);
            _lastSceneGroupMetadataPcc = Pcc;
        }

        var previouslyExpanded = SceneGroupAttachedNodes
            .Where(item => item.IsExpanded && item.Export != null)
            .Select(item => item.Export.UIndex)
            .ToHashSet();

        int? selectedUIndex = preferredExportUIndex
            ?? (SceneGroupInterpTreeView?.SelectedItem as SceneGroupAttachedTreeItem)?.Export?.UIndex;

        _suppressSceneGroupInterpreterUnloadDepth++;
        try
        {
            SceneGroupAttachedNodes.ClearEx();

            if (_activeSceneGroup == null || _activeSceneGroup.IsTrash())
            {
                HasActiveSceneGroup = false;
                SceneGroupTabHeader = "Scene Group (Unlinked)";
                SceneGroupHeaderTitle = _activeSceneShopNode != null
                    ? $"#{_activeSceneShopNode.UIndex} {_activeSceneShopNode.ObjectName.Instanced} — No Scene Group Linked"
                    : "No Scene Group";
                SceneGroupHeaderDetails = "Use 'Change Scene...' or drag from the Scene pin to link an SFXSceneGroup.";
                UpdateSelectedAttachedInterpGroupButtonState(null);
                if (_activeSceneShopNode != null)
                {
                    LoadSceneGroupEditors(_activeSceneShopNode);
                }
                else
                {
                    UnloadSceneGroupEditors();
                }
                return;
            }

            if (_activeSceneGroupInterpData == null)
            {
                SceneShopHelper.TryGetParentInterpData(_activeSceneGroup, out _activeSceneGroupInterpData);
            }

            HasActiveSceneGroup = _activeSceneGroupInterpData != null;

            string displayName = SceneShopHelper.GetSceneGroupDisplayName(_activeSceneGroup);
            List<ExportEntry> attachedGroups = _activeSceneGroupInterpData != null
                ? SceneShopHelper.GetAttachedInterpGroups(_activeSceneGroupInterpData, _activeSceneGroup)
                : [];
            float? duration = SceneShopHelper.GetSceneGroupDuration(_activeSceneGroup);
            float? playRate = SceneShopHelper.GetSceneGroupPlayRate(_activeSceneGroup);
            List<ExportEntry> refs = SelectedSequence?.IsA("SFXSceneShopGameData") == true
                ? SceneShopHelper.GetReferencingSceneNodes(SelectedSequence, _activeSceneGroup)
                : [];

            SceneGroupTabHeader = $"Scene Group ({attachedGroups.Count})";
            SceneGroupHeaderTitle = $"#{_activeSceneGroup.UIndex} {displayName}";

            var detailParts = new List<string> { _activeSceneGroup.ObjectName.Instanced };
            if (duration.HasValue)
            {
                detailParts.Add($"{duration.Value.ToString("0.##", CultureInfo.InvariantCulture)}s");
            }
            if (playRate.HasValue)
            {
                detailParts.Add($"rate x{playRate.Value.ToString("0.##", CultureInfo.InvariantCulture)}");
            }
            detailParts.Add(attachedGroups.Count == 1 ? "1 attached InterpGroup" : $"{attachedGroups.Count} attached InterpGroups");
            if (refs.Count > 0)
            {
                detailParts.Add(refs.Count == 1
                    ? $"linked by #{refs[0].UIndex}"
                    : $"linked by {refs.Count} nodes");
            }
            else
            {
                detailParts.Add("unreferenced");
            }
            SceneGroupHeaderDetails = string.Join("  ·  ", detailParts);

            var builtNodes = new List<SceneGroupAttachedTreeItem>(attachedGroups.Count);
            foreach (ExportEntry group in attachedGroups)
            {
                string groupName = SceneShopHelper.GetInterpGroupDisplayName(group);
                List<ExportEntry> tracks = SceneShopHelper.GetInterpTracks(group);
                string secondary = group.ClassName == "InterpGroup"
                    ? group.ObjectName.Instanced
                    : $"{group.ClassName} · {group.ObjectName.Instanced}";
                string badge = tracks.Count == 1 ? "1 track" : $"{tracks.Count} tracks";

                var groupNode = new SceneGroupAttachedTreeItem(
                    group,
                    isInterpGroup: true,
                    owningInterpGroup: group,
                    primaryText: $"#{group.UIndex} {groupName}",
                    secondaryText: secondary,
                    badgeText: badge,
                    accentBrush: CreateSceneGroupAccentBrush(group, Color.FromRgb(222, 123, 26)))
                {
                    IsExpanded = previouslyExpanded.Contains(group.UIndex) || attachedGroups.Count <= 3
                };

                foreach (ExportEntry track in tracks)
                {
                    string shortLabel = SceneShopHelper.GetTrackShortLabel(track);
                    var trackNode = new SceneGroupAttachedTreeItem(
                        track,
                        isInterpGroup: false,
                        owningInterpGroup: group,
                        primaryText: $"#{track.UIndex} {shortLabel}",
                        secondaryText: track.ClassName,
                        badgeText: string.Empty,
                        accentBrush: CreateTrackAccentBrush(track));
                    groupNode.Children.Add(trackNode);
                }

                builtNodes.Add(groupNode);
            }

            SceneGroupAttachedNodes.AddRange(builtNodes);

            SceneGroupAttachedTreeItem toSelect = null;
            if (selectedUIndex.HasValue)
            {
                toSelect = SceneGroupAttachedNodes
                    .SelectMany(n => n.Flatten())
                    .FirstOrDefault(n => n.Export?.UIndex == selectedUIndex.Value);
            }

            toSelect ??= SceneGroupAttachedNodes.FirstOrDefault();

            if (toSelect != null)
            {
                if (toSelect.IsTrack)
                {
                    SceneGroupAttachedTreeItem parentGroupNode = SceneGroupAttachedNodes
                        .FirstOrDefault(n => n.Export == toSelect.OwningInterpGroup);
                    if (parentGroupNode != null)
                    {
                        parentGroupNode.IsExpanded = true;
                    }
                }
                toSelect.IsSelected = true;
                LoadSceneGroupEditors(toSelect.Export);
                UpdateSelectedAttachedInterpGroupButtonState(toSelect);
            }
            else
            {
                LoadSceneGroupEditors(_activeSceneGroup);
                UpdateSelectedAttachedInterpGroupButtonState(null);
            }
        }
        finally
        {
            _suppressSceneGroupInterpreterUnloadDepth--;
        }
    }

    private void ClearSceneGroupPanel()
    {
        _activeSceneShopNode = null;
        _activeSceneGroup = null;
        _activeSceneGroupInterpData = null;
        _sceneGroupTreeContextItem = null;
        HasActiveSceneGroup = false;
        IsActiveSceneShopNodeScene = false;
        SceneGroupTabHeader = "Scene Group";
        SceneGroupHeaderTitle = string.Empty;
        SceneGroupHeaderDetails = string.Empty;
        SceneGroupAttachedNodes.ClearEx();
        UpdateSelectedAttachedInterpGroupButtonState(null);

        if (_suppressSceneGroupInterpreterUnloadDepth == 0)
        {
            UnloadSceneGroupEditors();
        }

        if (SceneGroupTab != null)
        {
            SceneGroupTab.Visibility = Visibility.Collapsed;
            if (BottomTabControl != null && BottomTabControl.SelectedItem == SceneGroupTab)
            {
                BottomTabControl.SelectedIndex = 0;
            }
        }
    }

    private void LoadSceneGroupEditors(ExportEntry export)
    {
        if (export == null || export.IsTrash())
        {
            UnloadSceneGroupEditors();
            return;
        }

        SceneGroup_InterpreterWPF?.LoadExport(export);
        SceneGroup_MetadataEditor?.LoadExport(export);
    }

    private void UnloadSceneGroupEditors()
    {
        SceneGroup_InterpreterWPF?.UnloadExport();
        SceneGroup_MetadataEditor?.UnloadExport();
    }

    private void QueueSceneGroupEditorsReload(int exportUIndex)
    {
        _pendingSceneGroupEditorsReload?.Abort();
        _pendingSceneGroupEditorsReload = Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
        {
            _pendingSceneGroupEditorsReload = null;
            ExportEntry selected = GetSelectedSceneGroupTreeExport() ?? _activeSceneGroup;
            if (selected != null && selected.UIndex == exportUIndex && !selected.IsTrash())
            {
                LoadSceneGroupEditors(selected);
            }
        }));
    }

    private void HandleSceneShopPackageUpdates(List<PackageUpdate> relevantUpdates)
    {
        if (Pcc == null || relevantUpdates.Count == 0)
        {
            return;
        }

        bool isSceneShopActive = SelectedSequence?.IsA("SFXSceneShopGameData") == true;
        ExportEntry parentInterpData = _activeSceneGroupInterpData;
        if (parentInterpData == null && isSceneShopActive)
        {
            SceneShopHelper.TryGetParentInterpData(SelectedSequence, out parentInterpData);
        }

        if (!isSceneShopActive && parentInterpData == null)
        {
            return;
        }

        var updatedSet = relevantUpdates.Select(u => u.Index).ToHashSet();
        bool parentInterpDataChanged = parentInterpData != null && updatedSet.Contains(parentInterpData.UIndex);

        var watchedTreeIndexes = SceneGroupAttachedNodes
            .SelectMany(n => n.Flatten())
            .Where(n => n.Export != null)
            .Select(n => n.Export.UIndex)
            .ToHashSet();
        if (_activeSceneGroup != null)
        {
            watchedTreeIndexes.Add(_activeSceneGroup.UIndex);
        }

        bool attachedGroupsChanged = false;
        if (isSceneShopActive && parentInterpData != null)
        {
            // Any InterpGroup/InterpTrack under parentInterpData could affect SSceneGroup cards
            foreach (int uIndex in updatedSet)
            {
                if (watchedTreeIndexes.Contains(uIndex))
                {
                    attachedGroupsChanged = true;
                    break;
                }
                if (Pcc.TryGetUExport(uIndex, out ExportEntry exp)
                    && (exp.IsA("InterpGroup") || exp.IsA("InterpTrack"))
                    && exp.IsDescendantOf(parentInterpData))
                {
                    attachedGroupsChanged = true;
                    break;
                }
            }
        }

        if (parentInterpDataChanged || attachedGroupsChanged)
        {
            if (isSceneShopActive)
            {
                RefreshView();
            }

            if (_activeSceneGroup != null || _activeSceneShopNode != null)
            {
                ExportEntry selectedTreeExport = GetSelectedSceneGroupTreeExport();
                if (!parentInterpDataChanged
                    && selectedTreeExport != null
                    && updatedSet.Contains(selectedTreeExport.UIndex)
                    && relevantUpdates.All(u => u.Change == PackageChange.ExportData))
                {
                    if (SceneGroup_InterpreterWPF != null && !SceneGroup_InterpreterWPF.ConsumePendingPropertyWrite(selectedTreeExport))
                    {
                        QueueSceneGroupEditorsReload(selectedTreeExport.UIndex);
                    }
                    RebuildSceneGroupPanel(selectedTreeExport.UIndex);
                }
                else
                {
                    RebuildSceneGroupPanel();
                }
            }
        }
    }

    private SceneGroupAttachedTreeItem GetSelectedSceneGroupTreeItem()
        => SceneGroupInterpTreeView?.SelectedItem as SceneGroupAttachedTreeItem;

    private ExportEntry GetSelectedSceneGroupTreeExport()
        => GetSelectedSceneGroupTreeItem()?.Export;

    private ExportEntry GetEffectiveSelectedAttachedInterpGroup()
    {
        SceneGroupAttachedTreeItem item = _sceneGroupTreeContextItem ?? GetSelectedSceneGroupTreeItem();
        return item?.OwningInterpGroup;
    }

    private void UpdateSelectedAttachedInterpGroupButtonState(SceneGroupAttachedTreeItem item)
    {
        ExportEntry group = item?.OwningInterpGroup;
        if (group == null || !HasActiveSceneGroup)
        {
            HasSelectedAttachedInterpGroup = false;
            CanMoveSelectedInterpGroupUp = false;
            CanMoveSelectedInterpGroupDown = false;
            return;
        }

        HasSelectedAttachedInterpGroup = true;
        int idx = -1;
        for (int i = 0; i < SceneGroupAttachedNodes.Count; i++)
        {
            if (SceneGroupAttachedNodes[i].Export == group)
            {
                idx = i;
                break;
            }
        }

        CanMoveSelectedInterpGroupUp = idx > 0;
        CanMoveSelectedInterpGroupDown = idx >= 0 && idx < SceneGroupAttachedNodes.Count - 1;
    }

    private static System.Windows.Media.Brush CreateSceneGroupAccentBrush(ExportEntry export, Color fallback)
    {
        if (export?.GetProperty<StructProperty>(SceneShopHelper.GroupColorPropertyName) is { } colorStruct)
        {
            var c = CommonStructs.GetColor(colorStruct);
            if (c.A > 0 && (c.R > 25 || c.G > 25 || c.B > 25))
            {
                var b = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
                b.Freeze();
                return b;
            }
        }

        var fb = new SolidColorBrush(fallback);
        fb.Freeze();
        return fb;
    }

    private static System.Windows.Media.Brush CreateTrackAccentBrush(ExportEntry track)
    {
        Color color = track.ClassName switch
        {
            "SFXInterpTrackMovieBink" => Color.FromRgb(178, 102, 255),
            "InterpTrackMove" => Color.FromRgb(76, 175, 80),
            "InterpTrackDirector" => Color.FromRgb(255, 193, 7),
            "InterpTrackEvent" => Color.FromRgb(244, 67, 54),
            "InterpTrackFloatProp" => Color.FromRgb(66, 165, 245),
            _ => Color.FromRgb(144, 164, 174)
        };
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void SceneGroupInterpTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        _sceneGroupTreeContextItem = null;
        if (e.NewValue is SceneGroupAttachedTreeItem item)
        {
            LoadSceneGroupEditors(item.Export);
            UpdateSelectedAttachedInterpGroupButtonState(item);
        }
        else if (_suppressSceneGroupInterpreterUnloadDepth == 0)
        {
            UpdateSelectedAttachedInterpGroupButtonState(null);
            if (_activeSceneGroup != null)
            {
                LoadSceneGroupEditors(_activeSceneGroup);
            }
            else
            {
                UnloadSceneGroupEditors();
            }
        }
    }

    private void SceneGroupInterpTreeView_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        while (source is not TreeViewItem && source != null)
        {
            source = VisualTreeHelper.GetParent(source);
        }

        if (source is TreeViewItem tvi)
        {
            tvi.IsSelected = true;
            tvi.Focus();
            _sceneGroupTreeContextItem = tvi.DataContext as SceneGroupAttachedTreeItem;
        }
    }

    private void SceneGroupTreeContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu)
        {
            return;
        }

        SceneGroupAttachedTreeItem item = _sceneGroupTreeContextItem ?? GetSelectedSceneGroupTreeItem();
        bool isGroup = item?.IsInterpGroup == true;
        bool isTrack = item?.IsTrack == true;
        bool isMoveTrack = isTrack && item.Export?.ClassName == "InterpTrackMove";

        SetContextMenuVisibilityByTag(menu, "GroupAction", isGroup);
        SetContextMenuVisibilityByTag(menu, "TrackAction", isTrack);
        SetContextMenuVisibilityByTag(menu, "MoveTrackAction", isMoveTrack);
        SetContextMenuVisibilityByTag(menu, "AnyItemAction", item != null);
    }

    private void SceneGroupTreeContextMenu_Closed(object sender, RoutedEventArgs e)
    {
        _sceneGroupTreeContextItem = null;
    }

    private static void SetContextMenuVisibilityByTag(ItemsControl parent, string tag, bool visible)
    {
        Visibility visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        foreach (object child in parent.Items)
        {
            if (child is MenuItem mi)
            {
                if (string.Equals(mi.Tag as string, tag, StringComparison.Ordinal))
                {
                    mi.Visibility = visibility;
                }
            }
            else if (child is Separator sep && string.Equals(sep.Tag as string, tag, StringComparison.Ordinal))
            {
                sep.Visibility = visibility;
            }
        }
    }

    // --- Graph Interactions for SSceneGroup and SFXSceneShopNodeScene ---

    private void TryHandleSceneGroupGraphClick(SObj obj, PInputEventArgs e, bool isDoubleClick)
    {
        if (obj is SSceneGroup sceneGroupNode)
        {
            PointF localPos = e.GetPositionRelativeTo(sceneGroupNode);
            ExportEntry hitInterpGroup = sceneGroupNode.HitTestInterpGroup(localPos);
            if (hitInterpGroup != null)
            {
                UpdateSceneGroupPanelForSelection(sceneGroupNode, hitInterpGroup.UIndex, activateTab: true);
                e.Handled = true;
                return;
            }

            if (isDoubleClick)
            {
                UpdateSceneGroupPanelForSelection(sceneGroupNode, activateTab: true);
                e.Handled = true;
            }
        }
        else if (isDoubleClick && obj.Export.IsA("SFXSceneShopNodeScene"))
        {
            ExportEntry linked = SceneShopHelper.GetLinkedSceneGroup(obj.Export);
            if (linked != null)
            {
                UpdateSceneGroupPanelForSelection(obj, activateTab: true);
            }
            else
            {
                ChangeLinkedSceneGroupForNode(obj.Export);
            }
            e.Handled = true;
        }
    }

    private void CaptureSceneGroupRightClickHit(SObj obj, PInputEventArgs e)
    {
        _sceneGroupContextClickedInterpGroup = null;
        if (obj is SSceneGroup sceneGroupNode)
        {
            PointF localPos = e.GetPositionRelativeTo(sceneGroupNode);
            _sceneGroupContextClickedInterpGroup = sceneGroupNode.HitTestInterpGroup(localPos);
        }
    }

    private void ConfigureSceneShopNodeContextMenu(ContextMenu contextMenu, SObj obj)
    {
        bool isSceneNode = obj.Export.IsA("SFXSceneShopNodeScene");
        bool isSceneGroup = obj.Export.IsA("SFXSceneGroup");
        ExportEntry linkedScene = isSceneNode ? SceneShopHelper.GetLinkedSceneGroup(obj.Export) : (isSceneGroup ? obj.Export : null);
        bool hasLinkedScene = linkedScene != null;
        bool hasInterpData = hasLinkedScene && SceneShopHelper.TryGetParentInterpData(linkedScene, out _);

        if (contextMenu.GetChild("sceneClickedInterpGroupMenuItem") is MenuItem clickedGroupMenu)
        {
            clickedGroupMenu.Items.Clear();
            if (isSceneGroup && _sceneGroupContextClickedInterpGroup is { } clickedGroup && hasInterpData)
            {
                string groupLabel = $"#{clickedGroup.UIndex} {SceneShopHelper.GetInterpGroupDisplayName(clickedGroup)}";
                clickedGroupMenu.Header = $"InterpGroup: {groupLabel}";
                clickedGroupMenu.Visibility = Visibility.Visible;

                var inspectItem = new MenuItem { Header = "Inspect in Scene Group tab" };
                inspectItem.Click += (_, _) => UpdateSceneGroupPanelForSelection(obj, clickedGroup.UIndex, activateTab: true);
                clickedGroupMenu.Items.Add(inspectItem);

                var cloneReplaceItem = new MenuItem { Header = "Clone & Replace (In-Place)..." };
                cloneReplaceItem.Click += (_, _) => CloneAndReplaceInterpGroupInPlace(linkedScene, clickedGroup);
                clickedGroupMenu.Items.Add(cloneReplaceItem);

                var replaceFromItem = new MenuItem { Header = "Replace with Clone of Another InterpGroup..." };
                replaceFromItem.Click += (_, _) => ReplaceInterpGroupFromPicker(linkedScene, clickedGroup);
                clickedGroupMenu.Items.Add(replaceFromItem);

                var dupItem = new MenuItem { Header = "Duplicate InterpGroup in Scene" };
                dupItem.Click += (_, _) => DuplicateAttachedInterpGroup(linkedScene, clickedGroup);
                clickedGroupMenu.Items.Add(dupItem);

                clickedGroupMenu.Items.Add(new Separator());

                var removeItem = new MenuItem { Header = "Remove from Scene Group" };
                removeItem.Click += (_, _) => RemoveAttachedInterpGroupWithPrompt(linkedScene, clickedGroup, trash: false);
                clickedGroupMenu.Items.Add(removeItem);

                var trashItem = new MenuItem { Header = "Trash InterpGroup and Tracks" };
                trashItem.Click += (_, _) => RemoveAttachedInterpGroupWithPrompt(linkedScene, clickedGroup, trash: true);
                clickedGroupMenu.Items.Add(trashItem);

                clickedGroupMenu.Items.Add(new Separator());

                var openPackEdItem = new MenuItem { Header = "Open InterpGroup in Package Editor" };
                openPackEdItem.Click += (_, _) => OpenExportInPackageEditor(clickedGroup);
                clickedGroupMenu.Items.Add(openPackEdItem);
            }
            else
            {
                clickedGroupMenu.Visibility = Visibility.Collapsed;
            }
        }

        if (contextMenu.GetChild("sceneChangeLinkedSceneMenuItem") is MenuItem changeSceneItem)
        {
            changeSceneItem.Visibility = isSceneNode ? Visibility.Visible : Visibility.Collapsed;
        }

        if (contextMenu.GetChild("sceneCloneAndReplaceMenuItem") is MenuItem cloneReplaceSceneItem)
        {
            cloneReplaceSceneItem.Visibility = hasInterpData ? Visibility.Visible : Visibility.Collapsed;
        }

        if (contextMenu.GetChild("sceneJumpToLinkedSceneMenuItem") is MenuItem jumpSceneItem)
        {
            jumpSceneItem.Visibility = isSceneNode && hasLinkedScene ? Visibility.Visible : Visibility.Collapsed;
        }

        if (contextMenu.GetChild("sceneInspectAttachedGroupsMenuItem") is MenuItem inspectGroupsItem)
        {
            inspectGroupsItem.Visibility = hasInterpData ? Visibility.Visible : Visibility.Collapsed;
        }

        if (contextMenu.GetChild("sceneAddInterpGroupMenuItem") is MenuItem addGroupItem)
        {
            addGroupItem.Visibility = hasInterpData ? Visibility.Visible : Visibility.Collapsed;
        }

        if (contextMenu.GetChild("sceneShopContextSeparator") is Separator sep)
        {
            sep.Visibility = isSceneNode || isSceneGroup ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // --- Context Menu & Toolbar Click Handlers ---

    private void SceneChangeLinkedScene_Clicked(object sender, RoutedEventArgs e)
    {
        ExportEntry node = _activeSceneShopNode
            ?? (CurrentObjects_ListBox.SelectedItem as SObj)?.Export;
        if (node != null && node.IsA("SFXSceneShopNodeScene"))
        {
            ChangeLinkedSceneGroupForNode(node);
        }
    }

    private void SceneCloneAndReplace_Clicked(object sender, RoutedEventArgs e)
    {
        SObj selected = CurrentObjects_ListBox.SelectedItem as SObj;
        if (selected?.Export.IsA("SFXSceneShopNodeScene") == true)
        {
            ExportEntry linked = SceneShopHelper.GetLinkedSceneGroup(selected.Export);
            if (linked != null)
            {
                CloneAndReplaceSceneGroupInteractive(linked, [selected.Export]);
            }
            return;
        }

        ExportEntry targetScene = _activeSceneGroup
            ?? (selected?.Export.IsA("SFXSceneGroup") == true ? selected.Export : null);
        if (targetScene != null)
        {
            List<ExportEntry> refs = SelectedSequence?.IsA("SFXSceneShopGameData") == true
                ? SceneShopHelper.GetReferencingSceneNodes(SelectedSequence, targetScene)
                : [];
            CloneAndReplaceSceneGroupInteractive(targetScene, refs);
        }
    }

    private void SceneJumpToLinkedScene_Clicked(object sender, RoutedEventArgs e)
    {
        if (CurrentObjects_ListBox.SelectedItem is SObj { Export: { } export }
            && export.IsA("SFXSceneShopNodeScene")
            && SceneShopHelper.GetLinkedSceneGroup(export) is { } linkedScene)
        {
            SObj targetObj = CurrentObjects.FirstOrDefault(o => o.Export == linkedScene);
            if (targetObj != null)
            {
                panToSelection = true;
                CurrentObjects_ListBox.SelectedItems.Clear();
                CurrentObjects_ListBox.SelectedItem = targetObj;
            }
        }
    }

    private void SceneInspectAttachedGroups_Clicked(object sender, RoutedEventArgs e)
    {
        if (CurrentObjects_ListBox.SelectedItem is SObj obj)
        {
            UpdateSceneGroupPanelForSelection(obj, activateTab: true);
        }
    }

    private void SceneAddInterpGroup_Clicked(object sender, RoutedEventArgs e)
    {
        ExportEntry sceneGroup = ResolveContextSceneGroup();
        if (sceneGroup != null)
        {
            AddNewInterpGroupToSceneInteractive(sceneGroup, isDirector: false);
        }
    }

    private void SceneGroup_Rename_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSceneGroup == null)
        {
            return;
        }

        string current = SceneShopHelper.GetGroupName(_activeSceneGroup);
        string input = PromptDialog.Prompt(this,
            $"Enter new GroupName for #{_activeSceneGroup.UIndex} {_activeSceneGroup.ObjectName.Instanced}:",
            "Rename Scene Group",
            current);
        if (input == null)
        {
            return;
        }

        SceneShopHelper.SetGroupName(_activeSceneGroup, input);
        RefreshView();
        RebuildSceneGroupPanel();
    }

    private void SceneGroup_OpenInInterpEditor_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSceneGroupInterpData == null)
        {
            return;
        }

        AllowWindowRefocus = false;
        var viewer = new InterpEditor.InterpEditorWindow();
        viewer.Show();
        viewer.LoadFile(Pcc.FilePath);
        if (viewer.Pcc != null && viewer.Pcc.TryGetUExport(_activeSceneGroupInterpData.UIndex, out ExportEntry targetInterp))
        {
            viewer.SelectedInterpData = targetInterp;
        }
    }

    private void SceneGroup_AddNewGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSceneGroup != null)
        {
            AddNewInterpGroupToSceneInteractive(_activeSceneGroup, isDirector: false);
        }
    }

    private void SceneGroup_AddDirectorGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSceneGroup != null)
        {
            AddNewInterpGroupToSceneInteractive(_activeSceneGroup, isDirector: true);
        }
    }

    private void SceneGroup_CloneFromOtherScene_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSceneGroup == null || _activeSceneGroupInterpData == null)
        {
            return;
        }

        ExportEntry source = SceneShopPickerDialog.PickInterpGroup(
            this,
            _activeSceneGroupInterpData,
            currentOrExcludedGroup: null,
            title: "Clone InterpGroup into Scene Group",
            prompt: $"Select an InterpGroup to deep-clone and attach to '{SceneShopHelper.GetSceneGroupDisplayName(_activeSceneGroup)}':",
            confirmButtonText: "Clone & Attach",
            showNewNameInput: true,
            defaultNewName: null,
            optionCheckboxLabel: null,
            defaultOptionChecked: false,
            out string newName,
            out _);

        if (source == null)
        {
            return;
        }

        ExportEntry cloned = SceneShopHelper.CloneAndAttachInterpGroup(
            _activeSceneGroupInterpData,
            _activeSceneGroup,
            source,
            newGroupName: newName,
            insertAfterGroup: GetEffectiveSelectedAttachedInterpGroup());

        if (cloned != null)
        {
            RefreshAfterSceneGroupEdit(cloned.UIndex);
        }
    }

    private void SceneGroup_AddMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } btn)
        {
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        }
    }

    private void SceneGroup_CloneAndReplaceGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSceneGroup != null && GetEffectiveSelectedAttachedInterpGroup() is { } group)
        {
            CloneAndReplaceInterpGroupInPlace(_activeSceneGroup, group);
        }
    }

    private void SceneGroup_ReplaceGroupFromOther_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSceneGroup != null && GetEffectiveSelectedAttachedInterpGroup() is { } group)
        {
            ReplaceInterpGroupFromPicker(_activeSceneGroup, group);
        }
    }

    private void SceneGroup_DuplicateGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSceneGroup != null && GetEffectiveSelectedAttachedInterpGroup() is { } group)
        {
            DuplicateAttachedInterpGroup(_activeSceneGroup, group);
        }
    }

    private void SceneGroup_MoveGroupUp_Click(object sender, RoutedEventArgs e)
    {
        MoveSelectedAttachedInterpGroup(-1);
    }

    private void SceneGroup_MoveGroupDown_Click(object sender, RoutedEventArgs e)
    {
        MoveSelectedAttachedInterpGroup(1);
    }

    private void SceneGroup_MoveGroupToScene_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSceneGroup == null || _activeSceneGroupInterpData == null
            || GetEffectiveSelectedAttachedInterpGroup() is not { } group)
        {
            return;
        }

        ExportEntry destScene = SceneShopPickerDialog.PickSceneGroup(
            this,
            _activeSceneGroupInterpData,
            SelectedSequence?.IsA("SFXSceneShopGameData") == true ? SelectedSequence : null,
            _activeSceneGroup,
            "Move InterpGroup to Another Scene Group",
            $"Select the destination SFXSceneGroup for #{group.UIndex} {SceneShopHelper.GetInterpGroupDisplayName(group)}:",
            "Move");

        if (destScene == null || destScene == _activeSceneGroup)
        {
            return;
        }

        if (SceneShopHelper.MoveAttachedInterpGroupToSceneGroup(_activeSceneGroupInterpData, group, destScene))
        {
            RefreshAfterSceneGroupEdit();
        }
    }

    private void SceneGroup_RemoveGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSceneGroup != null && GetEffectiveSelectedAttachedInterpGroup() is { } group)
        {
            RemoveAttachedInterpGroupWithPrompt(_activeSceneGroup, group, trash: false);
        }
    }

    private void SceneGroup_TrashGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSceneGroup != null && GetEffectiveSelectedAttachedInterpGroup() is { } group)
        {
            RemoveAttachedInterpGroupWithPrompt(_activeSceneGroup, group, trash: true);
        }
    }

    private void SceneGroup_AddTrack_Click(object sender, RoutedEventArgs e)
    {
        if (GetEffectiveSelectedAttachedInterpGroup() is not { } group)
        {
            return;
        }

        if (ClassPickerDlg.GetClass(this, MatineeHelper.GetInterpTracks(group.Game), "Choose Track to Add", "Add") is ClassInfo info)
        {
            ExportEntry trackExport = MatineeHelper.AddNewTrackToGroup(group, info.ClassName);
            MatineeHelper.AddDefaultPropertiesToTrack(trackExport);
            RefreshAfterSceneGroupEdit(trackExport.UIndex);
        }
    }

    private void SceneGroup_CloneTrack_Click(object sender, RoutedEventArgs e)
    {
        SceneGroupAttachedTreeItem item = _sceneGroupTreeContextItem ?? GetSelectedSceneGroupTreeItem();
        if (item is not { IsTrack: true, Export: { } track, OwningInterpGroup: { } group })
        {
            return;
        }

        ExportEntry cloned = EntryCloner.CloneTree(track);
        cloned.Parent = group;
        MatineeHelper.AddToParentInterpList(cloned, group);
        RefreshAfterSceneGroupEdit(cloned.UIndex);
    }

    private void SceneGroup_TrashTrack_Click(object sender, RoutedEventArgs e)
    {
        SceneGroupAttachedTreeItem item = _sceneGroupTreeContextItem ?? GetSelectedSceneGroupTreeItem();
        if (item is not { IsTrack: true, Export: { } track, OwningInterpGroup: { } group })
        {
            return;
        }

        if (MessageBox.Show(this,
                $"Trash track #{track.UIndex} {track.ObjectName.Instanced} ({track.ClassName}) and remove it from #{group.UIndex}?",
                "Trash InterpTrack",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        MatineeHelper.RemoveFromParentInterpList(track, group);
        EntryPruner.TrashEntryAndDescendants(track);
        RefreshAfterSceneGroupEdit(group.UIndex);
    }

    private void SceneGroup_ShiftTrackMove_Click(object sender, RoutedEventArgs e)
    {
        SceneGroupAttachedTreeItem item = _sceneGroupTreeContextItem ?? GetSelectedSceneGroupTreeItem();
        if (item?.Export?.ClassName == "InterpTrackMove")
        {
            if (PackageEditorExperimentsM.PromptAndShiftInterpTrackMove(item.Export, this))
            {
                RefreshAfterSceneGroupEdit(item.Export.UIndex);
            }
        }
    }

    private void SceneGroup_OpenItemInPackageEditor_Click(object sender, RoutedEventArgs e)
    {
        ExportEntry target = (_sceneGroupTreeContextItem ?? GetSelectedSceneGroupTreeItem())?.Export ?? _activeSceneGroup;
        if (target != null)
        {
            OpenExportInPackageEditor(target);
        }
    }

    private void SceneGroup_CopyItemUIndex_Click(object sender, RoutedEventArgs e)
    {
        ExportEntry target = (_sceneGroupTreeContextItem ?? GetSelectedSceneGroupTreeItem())?.Export ?? _activeSceneGroup;
        if (target != null)
        {
            Clipboard.SetText(target.UIndex.ToString(CultureInfo.InvariantCulture));
        }
    }

    // --- Core Interactive Operations ---

    private ExportEntry ResolveContextSceneGroup()
    {
        if (CurrentObjects_ListBox.SelectedItem is SObj { Export: { } export })
        {
            if (export.IsA("SFXSceneGroup"))
            {
                return export;
            }
            if (export.IsA("SFXSceneShopNodeScene"))
            {
                return SceneShopHelper.GetLinkedSceneGroup(export);
            }
        }

        return _activeSceneGroup;
    }

    private void ChangeLinkedSceneGroupForNode(ExportEntry sceneNode)
    {
        if (sceneNode == null || !sceneNode.IsA("SFXSceneShopNodeScene"))
        {
            return;
        }

        if (!SceneShopHelper.TryGetParentInterpData(sceneNode, out ExportEntry interpData)
            && (SelectedSequence == null || !SceneShopHelper.TryGetParentInterpData(SelectedSequence, out interpData)))
        {
            MessageBox.Show(this, "Could not locate the parent InterpData for this Scene Shop node.",
                "Scene Group", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ExportEntry currentLinked = SceneShopHelper.GetLinkedSceneGroup(sceneNode);
        ExportEntry chosen = SceneShopPickerDialog.PickSceneGroup(
            this,
            interpData,
            SelectedSequence?.IsA("SFXSceneShopGameData") == true ? SelectedSequence : null,
            currentLinked,
            "Change Linked Scene Group",
            $"Select an SFXSceneGroup for #{sceneNode.UIndex} {sceneNode.ObjectName.Instanced}:",
            "Assign Scene");

        if (chosen == null || chosen == currentLinked)
        {
            return;
        }

        SceneShopHelper.SetLinkedSceneGroup(sceneNode, chosen);
        RefreshView();
        if (CurrentObjects.FirstOrDefault(o => o.Export == sceneNode) is SObj nodeObj)
        {
            UpdateSceneGroupPanelForSelection(nodeObj);
        }
    }

    private void CloneAndReplaceSceneGroupInteractive(ExportEntry sceneGroup, IReadOnlyList<ExportEntry> sceneNodesToRepoint)
    {
        if (sceneGroup == null || !sceneGroup.IsA("SFXSceneGroup"))
        {
            return;
        }

        List<ExportEntry> attached = SceneShopHelper.GetAttachedInterpGroups(sceneGroup);
        string currentName = SceneShopHelper.GetSceneGroupDisplayName(sceneGroup);
        string suggested = SceneShopHelper.SuggestClonedName(currentName);

        string repointInfo = sceneNodesToRepoint.Count switch
        {
            0 => "No SFXSceneShopNodeScene currently points to this scene group; the clone will be added to the graph.",
            1 => $"#{sceneNodesToRepoint[0].UIndex} {sceneNodesToRepoint[0].ObjectName.Instanced} will be updated to link to the new clone.",
            _ => $"All {sceneNodesToRepoint.Count} referencing SFXSceneShopNodeScene nodes will be updated to link to the new clone."
        };

        string newGroupName = PromptDialog.Prompt(
            this,
            $"Clone #{sceneGroup.UIndex} '{currentName}' and its {attached.Count} attached InterpGroup{(attached.Count == 1 ? "" : "s")}.\n{repointInfo}\n\nNew Scene GroupName:",
            "Clone & Replace Scene Group",
            suggested);

        if (newGroupName == null)
        {
            return;
        }

        SceneGroupCloneResult result = SceneShopHelper.CloneAndReplaceSceneGroup(sceneGroup, sceneNodesToRepoint, newGroupName);
        if (result == null)
        {
            MessageBox.Show(this, "Could not clone the Scene Group because its parent InterpData could not be found.",
                "Clone & Replace Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // Place the cloned SSceneGroup right near the original so it's immediately visible
        if (CurrentObjects.FirstOrDefault(o => o.Export == sceneGroup) is SObj origObj)
        {
            customSaveData[result.ClonedSceneGroup.UIndex] =
                new PointF(origObj.OffsetX + origObj.Width + 24f, origObj.OffsetY);
        }
        else
        {
            customSaveData[result.ClonedSceneGroup.UIndex] =
                new PointF(graphEditor.Camera.ViewCenterX, graphEditor.Camera.ViewCenterY);
        }

        RefreshView();

        // Select the newly cloned scene group (or keep the scene node selected if that's what the user acted on)
        ExportEntry selectExport = sceneNodesToRepoint.Count == 1 && CurrentObjects_ListBox.SelectedItem is SObj sel && sel.Export == sceneNodesToRepoint[0]
            ? sceneNodesToRepoint[0]
            : result.ClonedSceneGroup;
        if (CurrentObjects.FirstOrDefault(o => o.Export == selectExport) is SObj targetObj)
        {
            panToSelection = false;
            CurrentObjects_ListBox.SelectedItems.Clear();
            CurrentObjects_ListBox.SelectedItem = targetObj;
            UpdateSceneGroupPanelForSelection(targetObj, activateTab: true);
        }
    }

    private void CloneAndReplaceInterpGroupInPlace(ExportEntry sceneGroup, ExportEntry existingGroup)
    {
        if (sceneGroup == null || existingGroup == null
            || !SceneShopHelper.TryGetParentInterpData(sceneGroup, out ExportEntry interpData))
        {
            return;
        }

        string currentName = SceneShopHelper.GetInterpGroupDisplayName(existingGroup);
        string suggested = SceneShopHelper.SuggestClonedName(currentName);
        string newGroupName = PromptDialog.Prompt(
            this,
            $"Deep-clone #{existingGroup.UIndex} '{currentName}' (including all of its tracks) and replace it inside '{SceneShopHelper.GetSceneGroupDisplayName(sceneGroup)}'.\n\nNew GroupName (leave blank to keep '{currentName}'):",
            "Clone & Replace InterpGroup",
            suggested);

        if (newGroupName == null)
        {
            return;
        }

        ExportEntry cloned = SceneShopHelper.CloneAndReplaceAttachedInterpGroup(
            interpData,
            sceneGroup,
            existingGroup,
            existingGroup,
            newGroupName: string.IsNullOrWhiteSpace(newGroupName) ? null : newGroupName,
            trashReplacedGroup: false);

        if (cloned != null)
        {
            RefreshAfterSceneGroupEdit(cloned.UIndex);
        }
    }

    private void ReplaceInterpGroupFromPicker(ExportEntry sceneGroup, ExportEntry existingGroup)
    {
        if (sceneGroup == null || existingGroup == null
            || !SceneShopHelper.TryGetParentInterpData(sceneGroup, out ExportEntry interpData))
        {
            return;
        }

        string existingLabel = $"#{existingGroup.UIndex} {SceneShopHelper.GetInterpGroupDisplayName(existingGroup)}";
        ExportEntry source = SceneShopPickerDialog.PickInterpGroup(
            this,
            interpData,
            currentOrExcludedGroup: existingGroup,
            title: "Replace InterpGroup with Clone",
            prompt: $"Choose an InterpGroup to deep-clone and place in slot of {existingLabel} inside '{SceneShopHelper.GetSceneGroupDisplayName(sceneGroup)}':",
            confirmButtonText: "Clone & Replace",
            showNewNameInput: true,
            defaultNewName: null,
            optionCheckboxLabel: $"Also trash replaced group ({existingLabel}) and its tracks",
            defaultOptionChecked: false,
            out string newName,
            out bool trashReplaced);

        if (source == null)
        {
            return;
        }

        ExportEntry cloned = SceneShopHelper.CloneAndReplaceAttachedInterpGroup(
            interpData,
            sceneGroup,
            existingGroup,
            source,
            newGroupName: newName,
            trashReplacedGroup: trashReplaced);

        if (cloned != null)
        {
            RefreshAfterSceneGroupEdit(cloned.UIndex);
        }
    }

    private void DuplicateAttachedInterpGroup(ExportEntry sceneGroup, ExportEntry sourceGroup)
    {
        if (sceneGroup == null || sourceGroup == null
            || !SceneShopHelper.TryGetParentInterpData(sceneGroup, out ExportEntry interpData))
        {
            return;
        }

        string suggested = SceneShopHelper.SuggestClonedName(SceneShopHelper.GetInterpGroupDisplayName(sourceGroup));
        ExportEntry cloned = SceneShopHelper.CloneAndAttachInterpGroup(
            interpData,
            sceneGroup,
            sourceGroup,
            newGroupName: suggested,
            insertAfterGroup: sourceGroup);

        if (cloned != null)
        {
            RefreshAfterSceneGroupEdit(cloned.UIndex);
        }
    }

    private void AddNewInterpGroupToSceneInteractive(ExportEntry sceneGroup, bool isDirector)
    {
        if (sceneGroup == null || !SceneShopHelper.TryGetParentInterpData(sceneGroup, out ExportEntry interpData))
        {
            return;
        }

        string groupName = null;
        if (!isDirector)
        {
            groupName = PromptDialog.Prompt(
                this,
                $"Enter GroupName for the new InterpGroup attached to '{SceneShopHelper.GetSceneGroupDisplayName(sceneGroup)}':",
                "Add InterpGroup to Scene Group",
                "NewGroup");
            if (groupName == null)
            {
                return;
            }
        }

        ExportEntry created = SceneShopHelper.AttachNewInterpGroup(interpData, sceneGroup, groupName, isDirector);
        if (created != null)
        {
            RefreshAfterSceneGroupEdit(created.UIndex);
        }
    }

    private void MoveSelectedAttachedInterpGroup(int delta)
    {
        if (_activeSceneGroup == null || _activeSceneGroupInterpData == null
            || GetEffectiveSelectedAttachedInterpGroup() is not { } group)
        {
            return;
        }

        if (SceneShopHelper.MoveAttachedInterpGroup(_activeSceneGroupInterpData, _activeSceneGroup, group, delta))
        {
            RefreshAfterSceneGroupEdit(group.UIndex);
        }
    }

    private void RemoveAttachedInterpGroupWithPrompt(ExportEntry sceneGroup, ExportEntry interpGroup, bool trash)
    {
        if (sceneGroup == null || interpGroup == null
            || !SceneShopHelper.TryGetParentInterpData(sceneGroup, out ExportEntry interpData))
        {
            return;
        }

        string action = trash ? "Trash and remove" : "Remove";
        if (MessageBox.Show(this,
                $"{action} #{interpGroup.UIndex} {SceneShopHelper.GetInterpGroupDisplayName(interpGroup)} from '{SceneShopHelper.GetSceneGroupDisplayName(sceneGroup)}'?",
                trash ? "Trash Attached InterpGroup" : "Remove Attached InterpGroup",
                MessageBoxButton.YesNo,
                trash ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        if (SceneShopHelper.RemoveAttachedInterpGroup(interpData, sceneGroup, interpGroup, trash))
        {
            RefreshAfterSceneGroupEdit();
        }
    }

    private void RefreshAfterSceneGroupEdit(int? preferredTreeExportUIndex = null)
    {
        RefreshView();
        if (_activeSceneGroup != null || _activeSceneShopNode != null)
        {
            RebuildSceneGroupPanel(preferredTreeExportUIndex);
        }
        if (InterpDataTreeNodes.Count > 0)
        {
            RefreshInterpDataTreePreserveState(preferredTreeExportUIndex);
        }
    }

    private void OpenExportInPackageEditor(ExportEntry export)
    {
        if (export == null || Pcc == null)
        {
            return;
        }

        AllowWindowRefocus = false;
        var p = new PackageEditorWindow();
        p.Show();
        p.LoadFile(Pcc.FilePath, export.UIndex);
        p.Activate();
    }
}
