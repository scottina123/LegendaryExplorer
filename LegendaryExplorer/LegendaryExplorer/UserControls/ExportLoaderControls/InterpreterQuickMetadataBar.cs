using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Matinee;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class InterpreterExportLoader
{
    public bool HideQuickMetadataBar
    {
        get => (bool)GetValue(HideQuickMetadataBarProperty);
        set => SetValue(HideQuickMetadataBarProperty, value);
    }

    public static readonly DependencyProperty HideQuickMetadataBarProperty = DependencyProperty.Register(
        nameof(HideQuickMetadataBar),
        typeof(bool),
        typeof(InterpreterExportLoader),
        new PropertyMetadata(false, HideQuickMetadataBarChangedCallback));

    public bool ShowQuickMetadataBar
    {
        get => !HideQuickMetadataBar;
        set
        {
            bool hide = !value;
            Settings.Interpreter_HideQuickMetadataBar = hide;
            HideQuickMetadataBar = hide;
        }
    }

    public ICommand ToggleQuickMetadataBarCommand { get; set; }

    public ObservableCollectionExtended<IndexedName> QuickMetadataObjectNameSuggestions { get; } = [];

    private bool _isQuickMetadataObjectNameSuggestionsOpen;
    public bool IsQuickMetadataObjectNameSuggestionsOpen
    {
        get => _isQuickMetadataObjectNameSuggestionsOpen;
        set => SetProperty(ref _isQuickMetadataObjectNameSuggestionsOpen, value);
    }

    private bool _syncingQuickMetadataFields;
    private bool _quickMetadataObjectNameSaveClickInProgress;
    private bool _quickMetadataObjectNameSuggestionClickInProgress;
    private bool _quickMetadataObjectIndexSaveClickInProgress;
    private bool _quickMetadataLinkSaveClickInProgress;
    private Window _quickMetadataHostWindow;
    private bool _quickMetadataDisposed;

    private static void HideQuickMetadataBarChangedCallback(DependencyObject obj, DependencyPropertyChangedEventArgs e)
    {
        var loader = (InterpreterExportLoader)obj;
        if ((bool)e.NewValue)
        {
            loader.IsQuickMetadataObjectNameSuggestionsOpen = false;
        }
        loader.OnPropertyChanged(nameof(ShowQuickMetadataBar));
    }

    public void ToggleQuickMetadataBar()
    {
        ShowQuickMetadataBar = !ShowQuickMetadataBar;
    }

    private void QuickMetadata_AttachHostWindowEvents()
    {
        if (_quickMetadataDisposed)
        {
            return;
        }

        Window hostWindow = Window.GetWindow(this);
        if (ReferenceEquals(hostWindow, _quickMetadataHostWindow))
        {
            return;
        }

        QuickMetadata_DetachHostWindowEvents();
        _quickMetadataHostWindow = hostWindow;
        if (_quickMetadataHostWindow != null)
        {
            _quickMetadataHostWindow.Deactivated += QuickMetadata_HostWindow_DismissSuggestions;
            _quickMetadataHostWindow.LocationChanged += QuickMetadata_HostWindow_DismissSuggestions;
        }
    }

    private void QuickMetadata_DetachHostWindowEvents()
    {
        if (_quickMetadataHostWindow != null)
        {
            _quickMetadataHostWindow.Deactivated -= QuickMetadata_HostWindow_DismissSuggestions;
            _quickMetadataHostWindow.LocationChanged -= QuickMetadata_HostWindow_DismissSuggestions;
            _quickMetadataHostWindow = null;
        }
    }

    private void QuickMetadata_HostWindow_DismissSuggestions(object sender, EventArgs e)
    {
        IsQuickMetadataObjectNameSuggestionsOpen = false;
    }

    private void QuickMetadata_Unloaded(object sender, RoutedEventArgs e)
    {
        IsQuickMetadataObjectNameSuggestionsOpen = false;
        QuickMetadata_ResetInteractionFlags();
        QuickMetadata_DetachHostWindowEvents();
    }

    private void QuickMetadata_Dispose()
    {
        _quickMetadataDisposed = true;
        IsQuickMetadataObjectNameSuggestionsOpen = false;
        QuickMetadata_ResetInteractionFlags();
        QuickMetadata_DetachHostWindowEvents();
        QuickMetadataObjectNameSuggestions.ClearEx();
    }

    private void QuickMetadata_ResetInteractionFlags()
    {
        _quickMetadataObjectNameSaveClickInProgress = false;
        _quickMetadataObjectNameSuggestionClickInProgress = false;
        _quickMetadataObjectIndexSaveClickInProgress = false;
        _quickMetadataLinkSaveClickInProgress = false;
    }

    private void QuickMetadata_ClearSaveButtonClickFlags(object sender, MouseEventArgs e)
    {
        QuickMetadata_ResetInteractionFlags();
    }

    public void RefreshQuickMetadataFields()
    {
        if (QuickMetadata_ObjectName_TextBox == null)
        {
            return;
        }

        _syncingQuickMetadataFields = true;
        try
        {
            QuickMetadata_ResetInteractionFlags();
            IsQuickMetadataObjectNameSuggestionsOpen = false;
            QuickMetadataObjectNameSuggestions.ClearEx();

            ExportEntry export = CurrentLoadedExport;
            if (export == null)
            {
                QuickMetadata_ObjectName_TextBox.Text = string.Empty;
                QuickMetadata_ObjectIndex_TextBox.Text = string.Empty;
                QuickMetadata_LinkUIndex_TextBox.Text = string.Empty;
                QuickMetadata_LinkDisplay_TextBox.Text = string.Empty;
                QuickMetadata_LinkDisplay_TextBox.ToolTip = "Current parent link for this export. Double-click to pick a new one.";
                return;
            }

            QuickMetadata_ObjectName_TextBox.Text = export.ObjectName.Name;
            QuickMetadata_ObjectIndex_TextBox.Text = export.indexValue.ToString();
            QuickMetadata_LinkUIndex_TextBox.Text = export.idxLink.ToString();
            string linkDisplay = EntryMetadataExportLoader.FormatUIndexDisplay(export.FileRef, export.idxLink, "0: Top Level");
            QuickMetadata_LinkDisplay_TextBox.Text = linkDisplay;
            QuickMetadata_LinkDisplay_TextBox.ToolTip = $"{linkDisplay}\nDouble-click to pick a new parent link.";

            UpdateRootExportHeaderDisplayName(export);
        }
        finally
        {
            _syncingQuickMetadataFields = false;
        }
    }

    private void ClearQuickMetadataFields()
    {
        if (QuickMetadata_ObjectName_TextBox == null)
        {
            return;
        }

        _syncingQuickMetadataFields = true;
        try
        {
            QuickMetadata_ResetInteractionFlags();
            IsQuickMetadataObjectNameSuggestionsOpen = false;
            QuickMetadataObjectNameSuggestions.ClearEx();
            QuickMetadata_ObjectName_TextBox.Text = string.Empty;
            QuickMetadata_ObjectIndex_TextBox.Text = string.Empty;
            QuickMetadata_LinkUIndex_TextBox.Text = string.Empty;
            QuickMetadata_LinkDisplay_TextBox.Text = string.Empty;
            QuickMetadata_LinkDisplay_TextBox.ToolTip = "Current parent link for this export. Double-click to pick a new one.";
        }
        finally
        {
            _syncingQuickMetadataFields = false;
        }
    }

    private void UpdateRootExportHeaderDisplayName(ExportEntry export)
    {
        if (export == null || PropertyNodes.Count == 0)
        {
            return;
        }

        UPropertyTreeViewEntry root = PropertyNodes[0];
        if (root?.Property != null)
        {
            return;
        }

        bool useFullPath = export.ClassName != "Class";
        root.DisplayName = GetExportHeaderDisplayName(export, useFullPath);
    }

    public override void SignalNamelistChanged()
    {
        base.SignalNamelistChanged();
        if (CurrentLoadedExport != null)
        {
            RefreshQuickMetadataFields();
        }
    }

    private bool ApplyQuickMetadataHeaderChange(ExportEntry exportEntry, byte[] updatedHeader)
    {
        if (exportEntry == null || updatedHeader == null)
        {
            return false;
        }

        var packageEditorWindow = QuickMetadata_FindAncestor<PackageEditorWindow>(this);
        TabControl activeTabControl = packageEditorWindow?.FindName("EditorTabs") as TabControl ?? QuickMetadata_FindAncestor<TabControl>(this);
        int? selectedTabIndex = activeTabControl?.SelectedIndex;
        ExportEntry savedExport = exportEntry;
        ExportEntry oldParent = exportEntry.Parent as ExportEntry;

        try
        {
            exportEntry.SetHeaderValuesFromByteArray(updatedHeader);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to save header changes:\n\n{ex.Message}");
            return false;
        }

        if (oldParent != exportEntry.Parent)
        {
            if (exportEntry.idxLink < 0)
            {
                if (oldParent != null)
                {
                    KismetHelper.SynchronizeSequenceObjectMembership(exportEntry, oldParent, null);
                    MatineeHelper.RemoveFromParentInterpList(exportEntry, oldParent);
                    StaticCollectionActor.SynchronizeCollectionMembership(exportEntry, oldParent, null);
                }
            }
            else
            {
                ExportEntry newParent = exportEntry.Parent as ExportEntry;
                foreach (ExportEntry movedExport in KismetHelper.MoveConnectedSequenceObjects(exportEntry, oldParent, newParent))
                {
                    MatineeHelper.RemoveFromParentInterpList(movedExport, oldParent);
                    MatineeHelper.AddToParentInterpList(movedExport);
                    StaticCollectionActor.SynchronizeCollectionMembership(movedExport, oldParent, newParent);
                }
            }
        }

        RefreshQuickMetadataFields();

        if (activeTabControl != null && selectedTabIndex is int selectedIndex && selectedIndex >= 0)
        {
            activeTabControl.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                if (!_quickMetadataDisposed
                    && ReferenceEquals(CurrentLoadedExport, savedExport)
                    && selectedIndex < activeTabControl.Items.Count
                    && activeTabControl.Items[selectedIndex] is TabItem tab
                    && tab.IsEnabled
                    && tab.Visibility == Visibility.Visible)
                {
                    activeTabControl.SelectedIndex = selectedIndex;
                }
            }));
        }

        return true;
    }

    private void QuickMetadata_RefreshObjectNameSuggestions(string text)
    {
        if (_syncingQuickMetadataFields || CurrentLoadedExport?.FileRef == null)
        {
            IsQuickMetadataObjectNameSuggestionsOpen = false;
            QuickMetadataObjectNameSuggestions.ClearEx();
            return;
        }

        List<IndexedName> suggestions = EntryMetadataExportLoader.BuildObjectNameSuggestions(CurrentLoadedExport.FileRef, text);
        QuickMetadataObjectNameSuggestions.ReplaceAll(suggestions);
        IsQuickMetadataObjectNameSuggestionsOpen = suggestions.Count > 0;
        if (QuickMetadata_ObjectNameSuggestions_ListBox != null)
        {
            QuickMetadata_ObjectNameSuggestions_ListBox.SelectedIndex = -1;
        }
    }

    private void QuickMetadata_RestoreObjectNameText()
    {
        bool wasSyncing = _syncingQuickMetadataFields;
        _syncingQuickMetadataFields = true;
        try
        {
            IsQuickMetadataObjectNameSuggestionsOpen = false;
            QuickMetadataObjectNameSuggestions.ClearEx();
            QuickMetadata_ObjectName_TextBox.Text = CurrentLoadedExport?.ObjectName.Name ?? string.Empty;
        }
        finally
        {
            _syncingQuickMetadataFields = wasSyncing;
        }
    }

    private void QuickMetadata_RestoreObjectIndexText()
    {
        bool wasSyncing = _syncingQuickMetadataFields;
        _syncingQuickMetadataFields = true;
        try
        {
            QuickMetadata_ObjectIndex_TextBox.Text = CurrentLoadedExport?.indexValue.ToString() ?? string.Empty;
        }
        finally
        {
            _syncingQuickMetadataFields = wasSyncing;
        }
    }

    private void QuickMetadata_RestoreLinkText()
    {
        bool wasSyncing = _syncingQuickMetadataFields;
        _syncingQuickMetadataFields = true;
        try
        {
            if (CurrentLoadedExport == null)
            {
                QuickMetadata_LinkUIndex_TextBox.Text = string.Empty;
                QuickMetadata_LinkDisplay_TextBox.Text = string.Empty;
                return;
            }

            QuickMetadata_LinkUIndex_TextBox.Text = CurrentLoadedExport.idxLink.ToString();
            string linkDisplay = EntryMetadataExportLoader.FormatUIndexDisplay(CurrentLoadedExport.FileRef, CurrentLoadedExport.idxLink, "0: Top Level");
            QuickMetadata_LinkDisplay_TextBox.Text = linkDisplay;
            QuickMetadata_LinkDisplay_TextBox.ToolTip = $"{linkDisplay}\nDouble-click to pick a new parent link.";
        }
        finally
        {
            _syncingQuickMetadataFields = wasSyncing;
        }
    }

    internal bool TryCommitQuickMetadataObjectName(bool allowAddNewName)
    {
        if (_syncingQuickMetadataFields || CurrentLoadedExport?.FileRef == null)
        {
            return false;
        }

        string text = QuickMetadata_ObjectName_TextBox.Text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            QuickMetadata_RestoreObjectNameText();
            return false;
        }

        ExportEntry exportEntry = CurrentLoadedExport;
        IMEPackage pcc = exportEntry.FileRef;
        int selectedNameIndex = pcc.findName(text);
        if (selectedNameIndex < 0)
        {
            if (!allowAddNewName)
            {
                QuickMetadata_RestoreObjectNameText();
                return false;
            }

            selectedNameIndex = pcc.FindNameOrAdd(text);
        }

        IsQuickMetadataObjectNameSuggestionsOpen = false;
        byte[] header = exportEntry.GenerateHeader();
        int currentNameIndex = EndianReader.ToInt32(header, ExportEntry.OFFSET_idxObjectName, pcc.Endian);
        if (currentNameIndex == selectedNameIndex)
        {
            QuickMetadata_RestoreObjectNameText();
            return true;
        }

        EndianBitConverter.WriteAsBytes(selectedNameIndex, header.AsSpan(ExportEntry.OFFSET_idxObjectName), pcc.Endian);
        return ApplyQuickMetadataHeaderChange(exportEntry, header);
    }

    internal bool TryCommitQuickMetadataObjectIndex(bool showError)
    {
        if (_syncingQuickMetadataFields || CurrentLoadedExport?.FileRef == null)
        {
            return false;
        }

        if (!int.TryParse(QuickMetadata_ObjectIndex_TextBox.Text?.Trim(), out int objectIndex))
        {
            if (showError)
            {
                MessageBox.Show("Enter a valid integer for Object index.");
            }

            QuickMetadata_RestoreObjectIndexText();
            return false;
        }

        ExportEntry exportEntry = CurrentLoadedExport;
        if (exportEntry.indexValue == objectIndex)
        {
            QuickMetadata_RestoreObjectIndexText();
            return true;
        }

        IMEPackage pcc = exportEntry.FileRef;
        byte[] header = exportEntry.GenerateHeader();
        EndianBitConverter.WriteAsBytes(objectIndex, header.AsSpan(ExportEntry.OFFSET_indexValue), pcc.Endian);
        return ApplyQuickMetadataHeaderChange(exportEntry, header);
    }

    internal bool TryCommitQuickMetadataLink(bool showError)
    {
        if (_syncingQuickMetadataFields || CurrentLoadedExport?.FileRef == null)
        {
            return false;
        }

        ExportEntry exportEntry = CurrentLoadedExport;
        IMEPackage pcc = exportEntry.FileRef;
        if (!int.TryParse(QuickMetadata_LinkUIndex_TextBox.Text?.Trim(), out int uIndex)
            || (uIndex != 0 && !pcc.IsEntry(uIndex)))
        {
            if (showError)
            {
                MessageBox.Show("Enter a valid export/import number for Link.");
            }

            QuickMetadata_RestoreLinkText();
            return false;
        }

        if (EntryMetadataExportLoader.WouldCreateLinkCycle(exportEntry, uIndex))
        {
            if (showError)
            {
                MessageBox.Show("Cannot link to self or a descendant, this will cause infinite recursion.");
            }

            QuickMetadata_RestoreLinkText();
            return false;
        }

        if (exportEntry.idxLink == uIndex)
        {
            QuickMetadata_RestoreLinkText();
            return true;
        }

        byte[] header = exportEntry.GenerateHeader();
        EndianBitConverter.WriteAsBytes(uIndex, header.AsSpan(ExportEntry.OFFSET_idxLink), pcc.Endian);
        return ApplyQuickMetadataHeaderChange(exportEntry, header);
    }

    private void QuickMetadata_ApplyObjectNameSuggestion(IndexedName selectedName)
    {
        if (selectedName == null)
        {
            return;
        }

        bool wasSyncing = _syncingQuickMetadataFields;
        _syncingQuickMetadataFields = true;
        try
        {
            QuickMetadata_ObjectName_TextBox.Text = selectedName.Name;
            QuickMetadata_ObjectName_TextBox.CaretIndex = QuickMetadata_ObjectName_TextBox.Text.Length;
        }
        finally
        {
            _syncingQuickMetadataFields = wasSyncing;
        }

        IsQuickMetadataObjectNameSuggestionsOpen = false;
        QuickMetadata_ObjectName_TextBox.Focus();
    }

    private void QuickMetadata_ObjectName_TextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        QuickMetadata_RefreshObjectNameSuggestions(QuickMetadata_ObjectName_TextBox.Text);
    }

    private void QuickMetadata_ObjectName_TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                if (!IsQuickMetadataObjectNameSuggestionsOpen || QuickMetadataObjectNameSuggestions.Count == 0)
                {
                    return;
                }

                if (QuickMetadata_ObjectNameSuggestions_ListBox.SelectedIndex < QuickMetadataObjectNameSuggestions.Count - 1)
                {
                    QuickMetadata_ObjectNameSuggestions_ListBox.SelectedIndex++;
                }
                else if (QuickMetadata_ObjectNameSuggestions_ListBox.SelectedIndex < 0)
                {
                    QuickMetadata_ObjectNameSuggestions_ListBox.SelectedIndex = 0;
                }
                QuickMetadata_ObjectNameSuggestions_ListBox.ScrollIntoView(QuickMetadata_ObjectNameSuggestions_ListBox.SelectedItem);
                e.Handled = true;
                break;
            case Key.Up:
                if (!IsQuickMetadataObjectNameSuggestionsOpen || QuickMetadataObjectNameSuggestions.Count == 0)
                {
                    return;
                }

                if (QuickMetadata_ObjectNameSuggestions_ListBox.SelectedIndex > 0)
                {
                    QuickMetadata_ObjectNameSuggestions_ListBox.SelectedIndex--;
                }
                else
                {
                    QuickMetadata_ObjectNameSuggestions_ListBox.SelectedIndex = -1;
                }
                if (QuickMetadata_ObjectNameSuggestions_ListBox.SelectedItem is not null)
                {
                    QuickMetadata_ObjectNameSuggestions_ListBox.ScrollIntoView(QuickMetadata_ObjectNameSuggestions_ListBox.SelectedItem);
                }
                e.Handled = true;
                break;
            case Key.Tab:
                if (IsQuickMetadataObjectNameSuggestionsOpen && QuickMetadata_ObjectNameSuggestions_ListBox.SelectedItem is IndexedName tabSelected)
                {
                    QuickMetadata_ApplyObjectNameSuggestion(tabSelected);
                    e.Handled = true;
                }
                break;
            case Key.Return:
                if (IsQuickMetadataObjectNameSuggestionsOpen && QuickMetadata_ObjectNameSuggestions_ListBox.SelectedItem is IndexedName enterSelected)
                {
                    QuickMetadata_ApplyObjectNameSuggestion(enterSelected);
                }
                TryCommitQuickMetadataObjectName(allowAddNewName: true);
                e.Handled = true;
                break;
            case Key.Escape:
                if (IsQuickMetadataObjectNameSuggestionsOpen)
                {
                    IsQuickMetadataObjectNameSuggestionsOpen = false;
                }
                else
                {
                    QuickMetadata_RestoreObjectNameText();
                }
                e.Handled = true;
                break;
        }
    }

    private void QuickMetadata_ObjectName_TextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_quickMetadataObjectNameSaveClickInProgress
            || _quickMetadataObjectNameSuggestionClickInProgress
            || ReferenceEquals(Keyboard.FocusedElement, QuickMetadata_ObjectNameSave_Button))
        {
            return;
        }

        IsQuickMetadataObjectNameSuggestionsOpen = false;
        QuickMetadata_RestoreObjectNameText();
    }

    private void QuickMetadata_ObjectNameSave_Button_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _quickMetadataObjectNameSaveClickInProgress = true;
    }

    private void QuickMetadata_ObjectNameSave_Button_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            TryCommitQuickMetadataObjectName(allowAddNewName: true);
        }
        finally
        {
            _quickMetadataObjectNameSaveClickInProgress = false;
        }
    }

    private void QuickMetadata_ObjectNameSuggestions_ListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (QuickMetadata_FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) != null)
        {
            _quickMetadataObjectNameSuggestionClickInProgress = true;
        }
    }

    private void QuickMetadata_ObjectNameSuggestions_ListBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_quickMetadataObjectNameSuggestionClickInProgress)
        {
            return;
        }

        try
        {
            ListBoxItem clickedItem = QuickMetadata_FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (clickedItem?.DataContext is IndexedName selectedName)
            {
                QuickMetadata_ApplyObjectNameSuggestion(selectedName);
            }
        }
        finally
        {
            _quickMetadataObjectNameSuggestionClickInProgress = false;
        }
    }

    private void QuickMetadata_ObjectIndex_TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return)
        {
            TryCommitQuickMetadataObjectIndex(showError: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            QuickMetadata_RestoreObjectIndexText();
            e.Handled = true;
        }
    }

    private void QuickMetadata_ObjectIndex_TextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_quickMetadataObjectIndexSaveClickInProgress
            || ReferenceEquals(Keyboard.FocusedElement, QuickMetadata_ObjectIndexSave_Button))
        {
            return;
        }

        QuickMetadata_RestoreObjectIndexText();
    }

    private void QuickMetadata_ObjectIndexSave_Button_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _quickMetadataObjectIndexSaveClickInProgress = true;
    }

    private void QuickMetadata_ObjectIndexSave_Button_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            TryCommitQuickMetadataObjectIndex(showError: true);
        }
        finally
        {
            _quickMetadataObjectIndexSaveClickInProgress = false;
        }
    }

    private void QuickMetadata_LinkPick_Button_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentLoadedExport?.FileRef == null)
        {
            return;
        }

        ExportEntry exportEntry = CurrentLoadedExport;
        IMEPackage pcc = exportEntry.FileRef;
        const string topLevelLabel = "0: Top Level";
        object defaultItem = exportEntry.idxLink != 0 && pcc.TryGetEntry(exportEntry.idxLink, out IEntry currentParent)
            ? currentParent
            : topLevelLabel;

        var (selectedNoOption, selectedEntry) = EntrySelector.GetEntryWithNoOption<IEntry>(
            Window.GetWindow(this),
            pcc,
            "Select a parent link for this entry.",
            predicate: entry => !EntryMetadataExportLoader.WouldCreateLinkCycle(exportEntry, entry.UIndex),
            defaultItem: defaultItem,
            selectLastItemByDefault: true,
            noOptionLabel: topLevelLabel);

        if (!selectedNoOption && selectedEntry == null)
        {
            return;
        }

        QuickMetadata_LinkUIndex_TextBox.Text = (selectedNoOption ? 0 : selectedEntry.UIndex).ToString();
        TryCommitQuickMetadataLink(showError: true);
    }

    private void QuickMetadata_LinkDisplay_TextBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        QuickMetadata_LinkPick_Button_Click(sender, e);
    }

    private void QuickMetadata_LinkUIndex_TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return)
        {
            TryCommitQuickMetadataLink(showError: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            QuickMetadata_RestoreLinkText();
            e.Handled = true;
        }
    }

    private void QuickMetadata_LinkUIndex_TextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_quickMetadataLinkSaveClickInProgress
            || ReferenceEquals(Keyboard.FocusedElement, QuickMetadata_LinkSave_Button))
        {
            return;
        }

        QuickMetadata_RestoreLinkText();
    }

    private void QuickMetadata_LinkSave_Button_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _quickMetadataLinkSaveClickInProgress = true;
    }

    private void QuickMetadata_LinkSave_Button_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            TryCommitQuickMetadataLink(showError: true);
        }
        finally
        {
            _quickMetadataLinkSaveClickInProgress = false;
        }
    }

    private static T QuickMetadata_FindAncestor<T>(DependencyObject dependencyObject) where T : DependencyObject
    {
        while (dependencyObject != null)
        {
            if (dependencyObject is T typedParent)
            {
                return typedParent;
            }

            dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
        }

        return null;
    }
}
