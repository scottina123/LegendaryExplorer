using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.Sequence_Editor;

internal sealed class SceneShopPickerItem
{
    public ExportEntry Export { get; init; }
    public string Title { get; init; }
    public string Subtitle { get; init; }
    public string Badge { get; init; }
    public string SearchBlob { get; init; }
    public Brush AccentBrush { get; init; }
}

public partial class SceneShopPickerDialog : Window
{
    private readonly List<SceneShopPickerItem> allItems;

    internal SceneShopPickerItem SelectedPickerItem { get; private set; }
    public string EnteredNewName => NewNameTextBox.Text?.Trim();
    public bool IsOptionChecked => OptionCheckBox.IsChecked == true;

    internal SceneShopPickerDialog(Window owner, string title, string prompt, IReadOnlyList<SceneShopPickerItem> items,
        ExportEntry preselectExport = null, string confirmButtonText = "Select",
        bool showNewNameInput = false, string defaultNewName = null,
        string optionCheckboxLabel = null, bool defaultOptionChecked = false)
    {
        InitializeComponent();
        Owner = owner;
        Title = title;
        PromptTextBlock.Text = prompt;
        ConfirmButton.Content = confirmButtonText;
        allItems = items?.ToList() ?? [];

        if (showNewNameInput)
        {
            NewNamePanel.Visibility = Visibility.Visible;
            if (!string.IsNullOrWhiteSpace(defaultNewName))
            {
                NewNameTextBox.Text = defaultNewName;
            }
        }

        if (!string.IsNullOrWhiteSpace(optionCheckboxLabel))
        {
            OptionCheckBox.Content = optionCheckboxLabel;
            OptionCheckBox.IsChecked = defaultOptionChecked;
            OptionCheckBox.Visibility = Visibility.Visible;
        }

        ApplyFilter(preselectExport);
    }

    internal static ExportEntry PickSceneGroup(Window owner, ExportEntry interpData, ExportEntry sceneShopGameData,
        ExportEntry currentSceneGroup, string title, string prompt, string confirmButtonText = "Select")
    {
        List<ExportEntry> sceneGroups = SceneShopHelper.GetAllSceneGroups(interpData);
        if (sceneGroups.Count == 0)
        {
            return null;
        }

        var items = new List<SceneShopPickerItem>(sceneGroups.Count);
        foreach (ExportEntry sg in sceneGroups)
        {
            string displayName = SceneShopHelper.GetSceneGroupDisplayName(sg);
            List<ExportEntry> attached = SceneShopHelper.GetAttachedInterpGroups(interpData, sg);
            string attachedPreview = attached.Count == 0
                ? "No attached InterpGroups"
                : string.Join(", ", attached.Take(4).Select(SceneShopHelper.GetInterpGroupDisplayName))
                  + (attached.Count > 4 ? $" (+{attached.Count - 4} more)" : "");

            float? duration = SceneShopHelper.GetSceneGroupDuration(sg);
            int refCount = sceneShopGameData != null
                ? SceneShopHelper.GetReferencingSceneNodes(sceneShopGameData, sg).Count
                : 0;

            var badgeParts = new List<string> { attached.Count == 1 ? "1 group" : $"{attached.Count} groups" };
            if (duration.HasValue)
            {
                badgeParts.Add($"{duration.Value.ToString("0.##", CultureInfo.InvariantCulture)}s");
            }
            if (refCount > 0)
            {
                badgeParts.Add(refCount == 1 ? "1 link" : $"{refCount} links");
            }

            string titleText = $"#{sg.UIndex} {displayName}";
            if (!string.Equals(displayName, sg.ObjectName.Instanced, StringComparison.Ordinal))
            {
                titleText += $" ({sg.ObjectName.Instanced})";
            }

            items.Add(new SceneShopPickerItem
            {
                Export = sg,
                Title = titleText,
                Subtitle = attachedPreview,
                Badge = string.Join(" · ", badgeParts),
                SearchBlob = $"{sg.UIndex} #{sg.UIndex} {displayName} {sg.ObjectName.Instanced} {attachedPreview}",
                AccentBrush = CreateAccentBrush(sg, Color.FromRgb(219, 39, 217))
            });
        }

        var dlg = new SceneShopPickerDialog(owner, title, prompt, items,
            preselectExport: currentSceneGroup,
            confirmButtonText: confirmButtonText);
        return dlg.ShowDialog() == true ? dlg.SelectedPickerItem?.Export : null;
    }

    internal static ExportEntry PickInterpGroup(Window owner, ExportEntry interpData, ExportEntry currentOrExcludedGroup,
        string title, string prompt, string confirmButtonText,
        bool showNewNameInput, string defaultNewName,
        string optionCheckboxLabel, bool defaultOptionChecked,
        out string enteredNewName, out bool optionChecked)
    {
        enteredNewName = null;
        optionChecked = defaultOptionChecked;

        if (interpData == null)
        {
            return null;
        }

        IMEPackage pcc = interpData.FileRef;
        var groupsProp = interpData.GetProperty<ArrayProperty<ObjectProperty>>(SceneShopHelper.InterpGroupsPropertyName);
        var items = new List<SceneShopPickerItem>();
        ExportEntry currentScene = null;

        if (groupsProp != null)
        {
            foreach (ObjectProperty groupRef in groupsProp)
            {
                if (!pcc.TryGetUExport(groupRef.Value, out ExportEntry candidate))
                {
                    continue;
                }

                if (candidate.IsA("SFXSceneGroup"))
                {
                    currentScene = candidate;
                    continue;
                }

                string groupName = SceneShopHelper.GetInterpGroupDisplayName(candidate);
                string ownerLabel = currentScene != null
                    ? $"Scene: {SceneShopHelper.GetSceneGroupDisplayName(currentScene)} (#{currentScene.UIndex})"
                    : "Shared (unparented)";
                string trackSummary = SceneShopHelper.GetInterpGroupTrackSummary(candidate, maxLabels: 4);
                int trackCount = SceneShopHelper.GetInterpTracks(candidate).Count;

                items.Add(new SceneShopPickerItem
                {
                    Export = candidate,
                    Title = $"#{candidate.UIndex} {groupName} ({candidate.ClassName})",
                    Subtitle = $"{ownerLabel}  ·  Tracks: {trackSummary}",
                    Badge = trackCount == 1 ? "1 track" : $"{trackCount} tracks",
                    SearchBlob = $"{candidate.UIndex} #{candidate.UIndex} {groupName} {candidate.ObjectName.Instanced} {candidate.ClassName} {ownerLabel} {trackSummary}",
                    AccentBrush = CreateAccentBrush(candidate, Color.FromRgb(222, 123, 26))
                });
            }
        }

        if (items.Count == 0)
        {
            return null;
        }

        var dlg = new SceneShopPickerDialog(owner, title, prompt, items,
            preselectExport: currentOrExcludedGroup,
            confirmButtonText: confirmButtonText,
            showNewNameInput: showNewNameInput,
            defaultNewName: defaultNewName,
            optionCheckboxLabel: optionCheckboxLabel,
            defaultOptionChecked: defaultOptionChecked);

        if (dlg.ShowDialog() == true && dlg.SelectedPickerItem?.Export != null)
        {
            enteredNewName = dlg.EnteredNewName;
            optionChecked = dlg.IsOptionChecked;
            return dlg.SelectedPickerItem.Export;
        }

        return null;
    }

    private static Brush CreateAccentBrush(ExportEntry export, Color fallback)
    {
        if (export?.GetProperty<StructProperty>(SceneShopHelper.GroupColorPropertyName) is { } colorStruct)
        {
            var c = CommonStructs.GetColor(colorStruct);
            if (c.A > 0 && (c.R > 25 || c.G > 25 || c.B > 25))
            {
                var brush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
                brush.Freeze();
                return brush;
            }
        }

        var fallbackBrush = new SolidColorBrush(fallback);
        fallbackBrush.Freeze();
        return fallbackBrush;
    }

    private void Dialog_Loaded(object sender, RoutedEventArgs e)
    {
        SearchTextBox.Focus();
        if (ItemsListBox.SelectedItem != null)
        {
            ItemsListBox.ScrollIntoView(ItemsListBox.SelectedItem);
        }
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyFilter((ItemsListBox.SelectedItem as SceneShopPickerItem)?.Export);
    }

    private void ApplyFilter(ExportEntry preferredExport)
    {
        string query = SearchTextBox.Text?.Trim() ?? string.Empty;
        List<SceneShopPickerItem> filtered = string.IsNullOrEmpty(query)
            ? allItems
            : allItems.Where(item => MatchesQuery(item.SearchBlob, query)).ToList();

        ItemsListBox.ItemsSource = filtered;
        CountTextBlock.Text = filtered.Count == allItems.Count
            ? $"{allItems.Count} item{(allItems.Count == 1 ? "" : "s")}"
            : $"{filtered.Count} of {allItems.Count} items";

        SceneShopPickerItem match = preferredExport != null
            ? filtered.FirstOrDefault(i => i.Export == preferredExport)
            : null;
        ItemsListBox.SelectedItem = match ?? filtered.FirstOrDefault();
        ConfirmButton.IsEnabled = ItemsListBox.SelectedItem != null;
    }

    private static bool MatchesQuery(string searchBlob, string query)
    {
        if (string.IsNullOrEmpty(searchBlob))
        {
            return false;
        }

        foreach (string token in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!searchBlob.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private void ItemsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ConfirmButton.IsEnabled = ItemsListBox.SelectedItem is SceneShopPickerItem;
    }

    private void ItemsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsListBox.SelectedItem is SceneShopPickerItem)
        {
            ConfirmSelection();
        }
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        ConfirmSelection();
    }

    private void ConfirmSelection()
    {
        if (ItemsListBox.SelectedItem is not SceneShopPickerItem item)
        {
            return;
        }

        SelectedPickerItem = item;
        DialogResult = true;
    }

    private void Dialog_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && SearchTextBox.IsKeyboardFocusWithin && ItemsListBox.Items.Count > 0)
        {
            int next = Math.Min(ItemsListBox.SelectedIndex + 1, ItemsListBox.Items.Count - 1);
            ItemsListBox.SelectedIndex = Math.Max(0, next);
            ItemsListBox.ScrollIntoView(ItemsListBox.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && SearchTextBox.IsKeyboardFocusWithin && ItemsListBox.Items.Count > 0)
        {
            int prev = Math.Max(ItemsListBox.SelectedIndex - 1, 0);
            ItemsListBox.SelectedIndex = prev;
            ItemsListBox.ScrollIntoView(ItemsListBox.SelectedItem);
            e.Handled = true;
        }
    }
}
