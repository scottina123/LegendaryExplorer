using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Lightmaps.Lightmass;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.SharpDX;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Microsoft.Win32;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace LegendaryExplorer.Tools.LevelEditor;

public partial class LevelEditor
{
    private string _actorFilterText = "";
    private string _levelFilterText = "";
    private bool _isSyncingOutlinerSelection;
    private bool _isSyncingLevelTabs;

    private readonly OutlinerLevelTab _allLevelsTab = new(null);
    private readonly Dictionary<OpenLevelFile, OutlinerLevelTab> _levelTabsByFile = [];
    public ObservableCollectionExtended<OutlinerLevelTab> LevelTabs { get; } = [];

    private OutlinerLevelTab _selectedLevelTab;
    public OutlinerLevelTab SelectedLevelTab
    {
        get => _selectedLevelTab;
        set
        {
            if (_isSyncingLevelTabs && value is null) return;
            OutlinerLevelTab resolved = value ?? _allLevelsTab;
            if (SetProperty(ref _selectedLevelTab, resolved))
            {
                OnPropertyChanged(nameof(SelectedOutlinerFile));
                OnPropertyChanged(nameof(IsAllLevelsSelected));
                OnPropertyChanged(nameof(OutlinerActorCountText));
                RefreshOutlinerView();
            }
        }
    }

    public OpenLevelFile SelectedOutlinerFile => SelectedLevelTab?.File;
    public bool IsAllLevelsSelected => SelectedOutlinerFile is null;
    public bool HasMultipleOpenFiles => OpenFiles.Count > 1;

    private void SyncLevelTabs()
    {
        OpenLevelFile previousFile = SelectedOutlinerFile;
        foreach (OpenLevelFile stale in _levelTabsByFile.Keys.Where(f => !OpenFiles.Contains(f)).ToArray())
        {
            _levelTabsByFile.Remove(stale);
        }

        var desired = new List<OutlinerLevelTab>(OpenFiles.Count + 1) { _allLevelsTab };
        foreach (OpenLevelFile file in OpenFiles.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase))
        {
            if (!_levelTabsByFile.TryGetValue(file, out var tab))
            {
                _levelTabsByFile[file] = tab = new OutlinerLevelTab(file);
            }
            if (MatchesLevelFilter(file))
            {
                desired.Add(tab);
            }
        }

        _isSyncingLevelTabs = true;
        try
        {
            if (!LevelTabs.SequenceEqual(desired))
            {
                LevelTabs.ReplaceAll(desired);
            }
        }
        finally
        {
            _isSyncingLevelTabs = false;
        }

        OutlinerLevelTab target = previousFile is not null && _levelTabsByFile.TryGetValue(previousFile, out var previousTab)
            ? previousTab
            : _allLevelsTab;
        if (!ReferenceEquals(SelectedLevelTab, target))
        {
            SelectedLevelTab = target;
        }
        else
        {
            OnPropertyChanged(nameof(SelectedLevelTab));
            OnPropertyChanged(nameof(OutlinerActorCountText));
        }
        OnPropertyChanged(nameof(HasMultipleOpenFiles));
    }

    private bool MatchesLevelFilter(OpenLevelFile file)
    {
        if (string.IsNullOrEmpty(_levelFilterText)) return true;
        return file.FileName.Contains(_levelFilterText, StringComparison.OrdinalIgnoreCase)
               || file.FilePath.Contains(_levelFilterText, StringComparison.OrdinalIgnoreCase);
    }

    private void LevelFilter_TextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _levelFilterText = ((TextBox)sender).Text.Trim();
        SyncLevelTabs();
    }

    private void SwitchOutlinerToLevel(OpenLevelFile file)
    {
        if (file is null || SelectedOutlinerFile is null || SelectedOutlinerFile == file) return;
        if (!MatchesLevelFilter(file) && LevelFilter_TextBox is not null)
        {
            LevelFilter_TextBox.Clear();
        }
        if (_levelTabsByFile.TryGetValue(file, out var owningTab))
        {
            SelectedLevelTab = owningTab;
        }
    }

    private void RefreshOutlinerView()
    {
        if (ActorsView is null) return;
        bool wasSyncing = _isSyncingOutlinerSelection;
        _isSyncingOutlinerSelection = true;
        try
        {
            ActorsView.Refresh();
        }
        finally
        {
            _isSyncingOutlinerSelection = wasSyncing;
        }
        if (!wasSyncing) SyncOutlinerSelection();
    }

    // Store expansion by category identity, not its recycled visual container.
    private readonly Dictionary<(string Category, object Name), OutlinerGroupState> _outlinerGroupStates = [];

    internal OutlinerGroupState GetOutlinerGroupState(CollectionViewGroup group)
    {
        var key = ((string)null, group.Name);
        if (!_outlinerGroupStates.TryGetValue(key, out var state))
        {
            // Categories start collapsed, matching upstream.
            _outlinerGroupStates[key] = state = new OutlinerGroupState
            {
                Category = group.Name is string name ? RenderContext.GetCategoryState(name) : null,
                IsExpanded = group.Name is not string
            };
        }
        return state;
    }

    /// <summary>The categories of the open levels' actors, whatever the outliner's search and grouping. Updated as the View menu opens</summary>
    public IReadOnlyList<OutlinerCategoryState> ViewMenuCategories { get; private set; } = [];

    private void ViewMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        // The event bubbles up from the categories' own submenu, whose items must stay as they are while it opens.
        if (e.OriginalSource != sender) return;
        ViewMenuCategories = [.. Actors.Select(actor => actor.Category).Distinct().Order(StringComparer.CurrentCulture).Select(RenderContext.GetCategoryState)];
        OnPropertyChanged(nameof(ViewMenuCategories));
    }

    private void CollapseOutlinerGroups_Clicked(object sender, RoutedEventArgs e)
    {
        // Include cached groups hidden by the current search as well as unrealized groups.
        foreach (var state in _outlinerGroupStates.Values) state.IsExpanded = false;
        foreach (CollectionViewGroup group in ActorsView.Groups) CollapseGroup(group);

        void CollapseGroup(CollectionViewGroup group)
        {
            GetOutlinerGroupState(group).IsExpanded = false;
            if (!group.IsBottomLevel)
            {
                foreach (CollectionViewGroup child in group.Items) CollapseGroup(child);
            }
        }
    }

    private void RevealActorInOutliner(ActorProxy actor)
    {
        SwitchOutlinerToLevel(actor.OwningFile);
        foreach (CollectionViewGroup group in ActorsView.Groups)
        {
            if (Equals(group.Name, actor.Category))
            {
                GetOutlinerGroupState(group).IsExpanded = true;
            }
        }
        // A hidden outliner (another tab is in front) has no rows to scroll to: scroll when it's shown, if the actor is still selected then.
        if (!MeshExportsList.IsVisible)
        {
            _revealWhenOutlinerShown = actor;
            return;
        }
        _revealWhenOutlinerShown = null;
        MeshExportsList.UpdateLayout();
        // A group that just expanded has its rows placed by estimated heights, so the first scroll can land
        // up to a group's worth off. Its rows are measured by then, so scrolling again lands on the actor.
        for (int attempt = 0; attempt < 3 && !IsOutlinerRowInView(actor); attempt++)
        {
            MeshExportsList.ScrollIntoView(actor);
            MeshExportsList.UpdateLayout();
        }
    }

    //the actor revealed while the outliner was hidden
    private ActorProxy _revealWhenOutlinerShown;

    private void MeshExportsList_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!MeshExportsList.IsVisible || _revealWhenOutlinerShown is null) return;
        // Once the tab's content is laid out, so the rows can be measured.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var actor = _revealWhenOutlinerShown;
            _revealWhenOutlinerShown = null;
            if (actor is not null && RenderContext.IsActorSelected(actor) && MeshExportsList.IsVisible) RevealActorInOutliner(actor);
        });
    }

    private bool IsOutlinerRowInView(ActorProxy actor)
    {
        if (MeshExportsList.ItemContainerGenerator.ContainerFromItem(actor) is not ListBoxItem { IsVisible: true } row) return false;
        // The list's scroll viewer fills it: no border, padding or horizontal scroll bar.
        Rect bounds = row.TransformToAncestor(MeshExportsList).TransformBounds(new Rect(row.RenderSize));
        return bounds.Top >= -0.5 && bounds.Bottom <= MeshExportsList.ActualHeight + 0.5;
    }

    private sealed class OutlinerActorComparer : System.Collections.IComparer
    {
        public static readonly OutlinerActorComparer Instance = new();

        public int Compare(object x, object y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is not ActorProxy a) return -1;
            if (y is not ActorProxy b) return 1;
            int cmp = StringComparer.CurrentCulture.Compare(a.Category, b.Category);
            if (cmp != 0) return cmp;
            cmp = StringComparer.CurrentCulture.Compare(a.DisplayText, b.DisplayText);
            if (cmp != 0) return cmp;
            cmp = StringComparer.CurrentCulture.Compare(a.OwningFileName, b.OwningFileName);
            if (cmp != 0) return cmp;
            return a.SortIndex.CompareTo(b.SortIndex);
        }
    }

    private void UpdateOutlinerGrouping()
    {
        var selection = RenderContext.SelectedActors.ToArray();
        _isSyncingOutlinerSelection = true;
        try
        {
            using (ActorsView.DeferRefresh())
            {
                ActorsView.GroupDescriptions.Clear();
                ActorsView.SortDescriptions.Clear();
                ActorsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ActorProxy.Category)));
                if (ActorsView is ListCollectionView listView)
                {
                    listView.CustomSort = OutlinerActorComparer.Instance;
                }
                else
                {
                    ActorsView.SortDescriptions.Add(new SortDescription(nameof(ActorProxy.Category), ListSortDirection.Ascending));
                    ActorsView.SortDescriptions.Add(new SortDescription(nameof(ActorProxy.DisplayText), ListSortDirection.Ascending));
                    ActorsView.SortDescriptions.Add(new SortDescription(nameof(ActorProxy.OwningFileName), ListSortDirection.Ascending));
                    ActorsView.SortDescriptions.Add(new SortDescription(nameof(ActorProxy.SortIndex), ListSortDirection.Ascending));
                }
            }
        }
        finally
        {
            _isSyncingOutlinerSelection = false;
        }
        // Refresh can temporarily clear ListBox selection. Restore without moving the camera.
        SetSelection(selection, focus: false);
        if (RenderContext.PrimarySelectedActor is { } primary) MeshExportsList?.ScrollIntoView(primary);
    }

    private bool ActorFilter(object obj)
    {
        if (obj is not ActorProxy actor) return false;
        if (SelectedOutlinerFile is { } selectedFile && actor.OwningFile != selectedFile) return false;
        if (string.IsNullOrEmpty(_actorFilterText)) return true;
        return actor.DisplayText.Contains(_actorFilterText, StringComparison.OrdinalIgnoreCase)
               //fork: also the actor's Tag and its outliner subtitle (an emitter's particle system, a flare's template)
               || actor.Tag.Instanced?.Contains(_actorFilterText, StringComparison.OrdinalIgnoreCase) == true
               || actor.DisplaySubtitle?.Contains(_actorFilterText, StringComparison.OrdinalIgnoreCase) == true
               || actor.ClassName.Contains(_actorFilterText, StringComparison.OrdinalIgnoreCase)
               || actor.CoverageLabel.Contains(_actorFilterText, StringComparison.OrdinalIgnoreCase)
               || actor.Category.Contains(_actorFilterText, StringComparison.OrdinalIgnoreCase)
               || (int.TryParse(_actorFilterText.TrimStart('#'), out int index) && actor.Export?.UIndex == index);
    }

    private void ActorFilter_TextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _actorFilterText = ((TextBox)sender).Text.Trim();
        RefreshOutlinerView();
    }

    private void SyncOutlinerSelection()
    {
        if (MeshExportsList is null || _isSyncingOutlinerSelection) return;
        _isSyncingOutlinerSelection = true;
        try
        {
            var desired = RenderContext.SelectedActors.Where(ActorFilter).ToHashSet();
            if (desired.Count == 0)
            {
                if (MeshExportsList.SelectedItems.Count > 0) MeshExportsList.UnselectAll();
                return;
            }
            var current = MeshExportsList.SelectedItems.OfType<ActorProxy>().ToHashSet();
            // Only what differs: clearing and adding back a large selection costs WPF's Selector a search of its selection per item
            if (current.Count > 0 && !current.Overlaps(desired))
            {
                MeshExportsList.UnselectAll();
                current.Clear();
            }
            else
            {
                foreach (var actor in current.Where(a => !desired.Contains(a)).ToList()) MeshExportsList.SelectedItems.Remove(actor);
            }
            foreach (var actor in RenderContext.SelectedActors)
            {
                if (desired.Contains(actor) && !current.Contains(actor)) MeshExportsList.SelectedItems.Add(actor);
            }
        }
        finally
        {
            _isSyncingOutlinerSelection = false;
        }
    }

    private void MeshExportsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingOutlinerSelection) return;
        // WPF deselects a row itself when the row leaves the list, as live grouping does with a selected actor whose category changes (it comes back
        // unselected): that isn't the user's doing, so the selection stays, and its row is selected again once WPF is done
        if (e.AddedItems.Count == 0 && !e.RemovedItems.Cast<object>().Any(MeshExportsList.Items.Contains))
        {
            Dispatcher.InvokeAsync(SyncOutlinerSelection, DispatcherPriority.Background);
            return;
        }
        // Selection order is kept, so the row chosen last becomes the active pivot: for a Shift range, which WPF adds in the list's order, the row clicked or
        // moved to, which ListBoxItem focuses before it's selected. Without Ctrl, Extended mode replaces selection rather than toggling, so drop any actors
        // hidden by an active filter.
        var ordered = RenderContext.SelectedActors.ToList();
        var addedList = e.AddedItems.OfType<ActorProxy>().ToList();
        var removedSet = e.RemovedItems.OfType<ActorProxy>().ToHashSet();
        var addedSet = addedList.ToHashSet();
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            var visibleSelected = MeshExportsList.SelectedItems.OfType<ActorProxy>().ToHashSet();
            ordered.RemoveAll(a => !visibleSelected.Contains(a) || removedSet.Contains(a) || addedSet.Contains(a));
        }
        else if (removedSet.Count > 0 || addedSet.Count > 0)
        {
            ordered.RemoveAll(a => removedSet.Contains(a) || addedSet.Contains(a));
        }
        var chosen = (Keyboard.FocusedElement as ListBoxItem)?.DataContext as ActorProxy;
        foreach (var added in addedList)
        {
            if (added != chosen) ordered.Add(added);
        }
        if (chosen is not null && addedSet.Contains(chosen))
        {
            ordered.Add(chosen);
        }
        // Only focus camera on an unmodified single-actor click in the Outliner (not while building a multi-selection).
        bool focus = ordered.Count == 1 && e.AddedItems.Count == 1 && Keyboard.Modifiers == ModifierKeys.None;
        SetSelection(ordered, focus: focus, syncOutliner: false);
    }

    /// <summary>
    /// Runs a programmatic mutation on <see cref="Actors"/> while suppressing WPF Outliner
    /// <see cref="MeshExportsList_SelectionChanged"/> events, then reconciles Outliner highlights.
    /// </summary>
    private void MutateActors(Action mutation)
    {
        bool wasSyncing = _isSyncingOutlinerSelection;
        _isSyncingOutlinerSelection = true;
        try
        {
            mutation();
        }
        finally
        {
            _isSyncingOutlinerSelection = wasSyncing;
        }
        if (!wasSyncing) SyncOutlinerSelection();
    }

    private const string OutlinerCollectionDragFormat = "LEX.LevelEditor.OutlinerCollectionComponents";
    private Point? _outlinerDragStartPoint;
    private ActorProxy _outlinerDragSourceActor;

    private static bool IsShiftDraggableCollectionComponent(ActorProxy actor) =>
        actor is { IsDraft: false, IsReadOnly: false, Export: { IsDefaultObject: false, IsArchetype: false, IsClass: false } export }
        && (export.IsA("StaticMeshComponent") || export.IsA("LightComponent"));

    private void ActorRow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: ActorProxy clickedActor }
            && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
            && CanMutateScene
            && IsShiftDraggableCollectionComponent(clickedActor))
        {
            _outlinerDragStartPoint = e.GetPosition(MeshExportsList);
            _outlinerDragSourceActor = clickedActor;
        }
        else
        {
            _outlinerDragStartPoint = null;
            _outlinerDragSourceActor = null;
        }

        if (sender is ListBoxItem { IsSelected: true, DataContext: ActorProxy actor }
            && Keyboard.Modifiers == ModifierKeys.None
            && SelectionCount > MeshExportsList.SelectedItems.Count)
        {
            // Clicking the sole visible selected row won't fire SelectionChanged in WPF;
            // replace the selection explicitly so actors hidden by an active filter are dropped.
            SetSelection([actor], focus: false, syncOutliner: false);
        }
    }

    private void MeshExportsList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _outlinerDragStartPoint = null;
            _outlinerDragSourceActor = null;
            return;
        }

        if (_outlinerDragStartPoint is not { } startPoint
            || _outlinerDragSourceActor is not { } sourceActor
            || !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
            || !CanMutateScene)
        {
            return;
        }

        Point current = e.GetPosition(MeshExportsList);
        if (Math.Abs(current.X - startPoint.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(current.Y - startPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _outlinerDragStartPoint = null;
        _outlinerDragSourceActor = null;

        List<ActorProxy> dragged = RenderContext.IsActorSelected(sourceActor)
            ? RenderContext.SelectedActors.Where(IsShiftDraggableCollectionComponent).Distinct().ToList()
            : [sourceActor];
        if (dragged.Count == 0)
        {
            return;
        }

        DragDrop.DoDragDrop(MeshExportsList, new DataObject(OutlinerCollectionDragFormat, dragged), DragDropEffects.Move);
    }

    private ActorProxy GetOutlinerDropTargetActor(DependencyObject originalSource)
    {
        if (originalSource is null) return null;
        return ItemsControl.ContainerFromElement(MeshExportsList, originalSource) is ListBoxItem { DataContext: ActorProxy actor }
            ? actor
            : null;
    }

    private static List<ActorProxy> GetDroppableCollectionComponents(IReadOnlyList<ActorProxy> dragged, ActorProxy targetActor)
    {
        if (dragged is null || dragged.Count == 0
            || targetActor is not { IsDraft: false, IsReadOnly: false, Export: { } targetExport }
            || !StaticCollectionActor.IsStaticCollectionActor(targetExport))
        {
            return [];
        }

        return dragged
            .Where(a => IsShiftDraggableCollectionComponent(a)
                        && ReferenceEquals(a.Export.FileRef, targetExport.FileRef)
                        && !ReferenceEquals(a.Export.Parent, targetExport)
                        && StaticCollectionActor.IsCompatibleComponent(targetExport, a.Export))
            .ToList();
    }

    private void MeshExportsList_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(OutlinerCollectionDragFormat))
        {
            return;
        }

        e.Handled = true;
        if (!CanMutateScene
            || e.Data.GetData(OutlinerCollectionDragFormat) is not IReadOnlyList<ActorProxy> dragged
            || GetOutlinerDropTargetActor(e.OriginalSource as DependencyObject) is not { } targetActor
            || GetDroppableCollectionComponents(dragged, targetActor).Count == 0)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Effects = DragDropEffects.Move;
    }

    private void MeshExportsList_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(OutlinerCollectionDragFormat))
        {
            return;
        }

        e.Handled = true;
        if (!CanMutateScene
            || e.Data.GetData(OutlinerCollectionDragFormat) is not IReadOnlyList<ActorProxy> dragged
            || GetOutlinerDropTargetActor(e.OriginalSource as DependencyObject) is not { } targetActor
            || targetActor.OwningFile is not { IsReadOnly: false } file
            || !OpenFiles.Contains(file))
        {
            return;
        }

        List<ActorProxy> movable = GetDroppableCollectionComponents(dragged, targetActor);
        if (movable.Count == 0)
        {
            return;
        }

        ExportEntry targetCollection = targetActor.Export;
        var affectedCollections = new HashSet<ExportEntry> { targetCollection };
        foreach (ActorProxy actor in movable)
        {
            if (actor.Export.Parent is ExportEntry oldParent && StaticCollectionActor.IsStaticCollectionActor(oldParent))
            {
                affectedCollections.Add(oldParent);
            }
        }

        if (!ConfirmCollectionDirectPackageEdit(file, affectedCollections, "Move Component to Collection"))
        {
            return;
        }

        try
        {
            using var scope = PackageEditScope.Begin(file.Package);
            foreach (ActorProxy actor in movable)
            {
                ExportEntry component = actor.Export;
                ExportEntry oldParent = component.Parent as ExportEntry;
                System.Numerics.Matrix4x4? liveTransform = actor is CollectionActorComponentProxy
                    ? ActorUtils.ComposeLocalToWorld(actor.Location, actor.Rotation, actor.DrawScale * actor.DrawScale3D, actor.PrePivot)
                    : null;
                component.idxLink = targetCollection.UIndex;
                StaticCollectionActor.SynchronizeCollectionMembership(component, oldParent, targetCollection, liveTransform);
            }
            scope.Complete();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ThemedMessageBox.Show(this, $"Failed to move component to {targetCollection.ObjectName.Instanced}:\n{ex.Message}", "Move Component to Collection");
        }
    }

    private void ActorRow_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { IsSelected: true } item && SelectionCount > 1)
        {
            // Keep the multi-selection intact when opening the context menu on an already-selected outliner row.
            item.Focus();
            e.Handled = true;
        }
    }

    private void SelectAndRevealActor(ActorProxy actor, bool focus = true)
    {
        SwitchOutlinerToLevel(actor.OwningFile);
        if (!ActorFilter(actor)) ActorFilter_TextBox.Clear();
        SelectActor(actor, focus);
        RevealActorInOutliner(actor);
    }

    private void Goto_TextBox_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return && !e.IsRepeat)
        {
            GotoButton_Clicked(null, null);
        }
    }

    private void GotoButton_Clicked(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(Goto_TextBox.Text, out int uIdx))
        {
            ActorProxy actor = SelectedOutlinerFile is { } file
                ? Actors.FirstOrDefault(a => a.OwningFile == file && a.Export?.UIndex == uIdx)
                  ?? Actors.FirstOrDefault(a => a.Export?.UIndex == uIdx)
                : Actors.FirstOrDefault(a => a.Export?.UIndex == uIdx);
            if (actor is not null)
            {
                SelectAndRevealActor(actor);
            }
        }
    }
}
