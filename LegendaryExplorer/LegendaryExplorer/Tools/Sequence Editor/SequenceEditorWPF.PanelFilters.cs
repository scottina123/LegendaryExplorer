using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Controls;

namespace LegendaryExplorer.Tools.Sequence_Editor;

public partial class SequenceEditorWPF
{
    private string sequencesFilterText = string.Empty;
    private string currentObjectsFilterText = string.Empty;
    private readonly Dictionary<TreeViewEntry, bool> sequenceExpansionBeforeFilter = new();

    public string CurrentObjectsFilterText
    {
        get => currentObjectsFilterText;
        private set => SetProperty(ref currentObjectsFilterText, value);
    }

    private void CurrentObjectsSearchBox_TextChanged(SearchBox sender, string newText)
    {
        // Filter row visibility, keeping the complete list available to graph selection and navigation.
        CurrentObjectsFilterText = newText.Trim();
    }

    private void SequencesSearchBox_TextChanged(SearchBox sender, string newText)
    {
        sequencesFilterText = newText.Trim();
        ApplySequenceTreeFilter();
    }

    private void ApplySequenceTreeFilter()
    {
        var parsed = SequencePanelFilter.Parse(sequencesFilterText);
        foreach (var root in TreeViewRootNodes)
        {
            ApplySequenceTreeFilter(root, parsed);
        }

        if (parsed.IsEmpty)
        {
            sequenceExpansionBeforeFilter.Clear();
        }
    }

    private bool ApplySequenceTreeFilter(TreeViewEntry node, SequencePanelFilter.ParsedFilter filter)
    {
        bool filtering = !filter.IsEmpty;
        if (filtering)
        {
            sequenceExpansionBeforeFilter.TryAdd(node, node.IsExpanded);
        }

        bool hasVisibleChild = false;
        foreach (var child in node.Sublinks)
        {
            hasVisibleChild |= ApplySequenceTreeFilter(child, filter);
        }

        string displayLabel = node.DisplayName;
        if (!string.IsNullOrEmpty(displayLabel) && displayLabel.StartsWith('#'))
        {
            int colonIdx = displayLabel.IndexOf(": ", StringComparison.Ordinal);
            if (colonIdx >= 0)
            {
                displayLabel = displayLabel[(colonIdx + 2)..];
            }
        }

        node.IsVisibleInTree = hasVisibleChild
            || filter.Matches(displayLabel, node.UIndex)
            || filter.Matches(node.Entry?.ObjectName.Instanced, node.UIndex)
            || filter.Matches(node.ConversationLabel, node.UIndex);

        if (filtering && hasVisibleChild)
        {
            node.IsExpanded = true;
        }
        else if (!filtering && sequenceExpansionBeforeFilter.TryGetValue(node, out bool wasExpanded))
        {
            node.IsExpanded = wasExpanded;
        }

        return node.IsVisibleInTree;
    }
}

internal static class SequencePanelFilter
{
    internal readonly struct ParsedFilter
    {
        public readonly string Text;
        public readonly bool IsEmpty;
        public readonly bool HasExportId;
        public readonly bool IsExplicitIndex;
        public readonly int ExportId;

        public ParsedFilter(string filter)
        {
            if (string.IsNullOrWhiteSpace(filter))
            {
                Text = string.Empty;
                IsEmpty = true;
                HasExportId = false;
                IsExplicitIndex = false;
                ExportId = 0;
                return;
            }

            Text = filter.Trim();
            IsEmpty = false;
            IsExplicitIndex = Text.StartsWith('#');
            string indexText = IsExplicitIndex ? Text[1..] : Text;
            HasExportId = int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out ExportId);
        }

        public bool Matches(string name, int uIndex)
        {
            if (IsEmpty)
            {
                return true;
            }

            if (HasExportId)
            {
                if (uIndex == ExportId)
                {
                    return true;
                }
                if (IsExplicitIndex)
                {
                    return false;
                }
            }

            return name?.Contains(Text, StringComparison.OrdinalIgnoreCase) == true;
        }
    }

    internal static ParsedFilter Parse(string filter) => new(filter);

    internal static bool Matches(string name, int uIndex, string filter) => Parse(filter).Matches(name, uIndex);
}

public sealed class SequencePanelFilterVisibilityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 3 || values[1] is not int uIndex)
        {
            return Visibility.Collapsed;
        }

        var filter = SequencePanelFilter.Parse(values[2] as string);
        if (filter.Matches(values[0] as string, uIndex))
        {
            return Visibility.Visible;
        }

        if (values.Length >= 4 && filter.Matches(values[3] as string, uIndex))
        {
            return Visibility.Visible;
        }

        return Visibility.Collapsed;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
