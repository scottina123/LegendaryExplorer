using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.Dialogue_Editor;
using LegendaryExplorerCore.Packages;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Dialogs;

public partial class SavedDialogueNodeLibraryDialog : Window
{
    private readonly List<SavedDialogueNode> _items;
    private readonly MEGame _destinationGame;
    private string _defaultStatusText = string.Empty;

    public SavedDialogueNode SelectedNode { get; private set; }

    public SavedDialogueNodeLibraryDialog(MEGame destinationGame)
    {
        InitializeComponent();
        CustomWindowChrome.ApplyCustomChrome(this);
        _destinationGame = destinationGame;
        _items = SavedDialogueNodeLibrary.Load().ToList();
        RefreshItems();
        SearchTextBox.Focus();
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshItems();

    private void RefreshItems()
    {
        if (NodeListBox == null)
        {
            return;
        }

        string search = SearchTextBox?.Text.Trim() ?? string.Empty;
        List<SavedDialogueNode> filtered = _items
            .Where(item => search.Length == 0
                || (item.Name?.Contains(search, StringComparison.CurrentCultureIgnoreCase) ?? false)
                || item.Game.ToString().Contains(search, StringComparison.OrdinalIgnoreCase)
                || item.NodeType.Contains(search, StringComparison.OrdinalIgnoreCase)
                || (item.LinePreview?.Contains(search, StringComparison.CurrentCultureIgnoreCase) ?? false))
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        NodeListBox.ItemsSource = filtered;
        _defaultStatusText = filtered.Count == _items.Count
            ? $"{filtered.Count} saved node(s)"
            : $"{filtered.Count} of {_items.Count} saved node(s)";
        StatusTextBlock.Text = _defaultStatusText;
        NodeListBox.SelectedIndex = filtered.Count > 0 ? 0 : -1;
    }

    private void NodeListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SavedDialogueNode selectedItem = NodeListBox.SelectedItem as SavedDialogueNode;
        bool selected = selectedItem != null;
        RenameButton.IsEnabled = selected;
        DeleteButton.IsEnabled = selected;
        ApplyButton.IsEnabled = selected && selectedItem.Game == _destinationGame;
        if (selected && !ApplyButton.IsEnabled)
        {
            StatusTextBlock.Text = $"This node targets {selectedItem.Game}; the current conversation is {_destinationGame}.";
        }
        else
        {
            StatusTextBlock.Text = _defaultStatusText;
        }
    }

    private void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (NodeListBox.SelectedItem is not SavedDialogueNode item || item.Game != _destinationGame)
        {
            return;
        }
        SelectedNode = item;
        DialogResult = true;
    }

    private void NodeListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindVisualAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }
        if (ApplyButton.IsEnabled)
        {
            ApplyButton_Click(sender, e);
        }
    }

    private static T FindVisualAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match)
            {
                return match;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void RenameButton_Click(object sender, RoutedEventArgs e)
    {
        if (NodeListBox.SelectedItem is not SavedDialogueNode item)
        {
            return;
        }
        string name = PromptDialog.Prompt(this, "Saved node name:", "Rename Saved Dialogue Node", item.Name)?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }
        try
        {
            SavedDialogueNodeLibrary.Rename(item, name);
            RefreshItems();
            NodeListBox.SelectedItem = item;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Unable to rename saved node: {ex.Message}", "Rename Saved Dialogue Node",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (NodeListBox.SelectedItem is not SavedDialogueNode item
            || MessageBox.Show(this, $"Delete saved node '{item.Name}'?", "Delete Saved Dialogue Node",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }
        try
        {
            SavedDialogueNodeLibrary.Delete(item);
            _items.Remove(item);
            RefreshItems();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Unable to delete saved node: {ex.Message}", "Delete Saved Dialogue Node",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
