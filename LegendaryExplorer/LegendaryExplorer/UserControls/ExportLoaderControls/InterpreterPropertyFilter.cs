using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class InterpreterExportLoader
{
    private string _propertyFilterText = string.Empty;
    public string PropertyFilterText
    {
        get => _propertyFilterText;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _propertyFilterText, normalized))
            {
                OnPropertyChanged(nameof(HasPropertyFilterText));
                ApplyPropertyFilter();
            }
        }
    }

    public bool HasPropertyFilterText => !string.IsNullOrWhiteSpace(_propertyFilterText);

    private string _propertyFilterStatusText = string.Empty;
    public string PropertyFilterStatusText
    {
        get => _propertyFilterStatusText;
        private set => SetProperty(ref _propertyFilterStatusText, value);
    }

    private HashSet<string> _preFilterExpandedNodePaths = [];
    private bool _hasPreFilterExpandedState;

    private void ClearPropertyFilterButton_Click(object sender, RoutedEventArgs e)
    {
        PropertyFilterText = string.Empty;
        PropertyFilter_TextBox?.Focus();
    }

    private void PropertyFilter_TextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(PropertyFilterText))
        {
            PropertyFilterText = string.Empty;
            e.Handled = true;
        }
    }

    private void ResetPropertyFilterPreState()
    {
        _preFilterExpandedNodePaths.Clear();
        _hasPreFilterExpandedState = false;
    }

    private void ClearPropertyFilterForUnload()
    {
        ResetPropertyFilterPreState();
        _propertyFilterText = string.Empty;
        OnPropertyChanged(nameof(PropertyFilterText));
        OnPropertyChanged(nameof(HasPropertyFilterText));
        PropertyFilterStatusText = string.Empty;
    }

    internal static bool IsEffectivelyVisible(UPropertyTreeViewEntry node)
    {
        for (UPropertyTreeViewEntry current = node; current != null; current = current.UPParent)
        {
            if (!current.IsVisible)
            {
                return false;
            }
        }

        return node != null;
    }

    internal void RevealNodeUnderActiveFilter(UPropertyTreeViewEntry node)
    {
        if (node == null || !HasPropertyFilterText)
        {
            return;
        }

        for (UPropertyTreeViewEntry current = node; current != null; current = current.UPParent)
        {
            current.IsVisibleByFilter = true;
            if (!ReferenceEquals(current, node))
            {
                current.IsExpanded = true;
            }
        }
    }

    internal void ApplyPropertyFilter(bool capturePreFilterStateIfNeeded = true)
    {
        string query = _propertyFilterText?.Trim();
        if (string.IsNullOrEmpty(query))
        {
            HashSet<string> restorePaths = _hasPreFilterExpandedState ? _preFilterExpandedNodePaths : null;
            foreach (UPropertyTreeViewEntry root in PropertyNodes)
            {
                ResetFilterVisibilityAndExpansion(root, restorePaths, isRoot: true, nodePath: string.Empty);
            }

            ResetPropertyFilterPreState();
            PropertyFilterStatusText = string.Empty;
            return;
        }

        if (CurrentLoadedExport?.ClassName == "Class")
        {
            PropertyFilterStatusText = "0 matches";
            return;
        }

        if (capturePreFilterStateIfNeeded && !_hasPreFilterExpandedState && PropertyNodes.Count > 0)
        {
            _preFilterExpandedNodePaths = CaptureExpandedNodePaths();
            _hasPreFilterExpandedState = true;
        }

        string[] tokens = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        HashSet<string> preFilterPaths = _hasPreFilterExpandedState ? _preFilterExpandedNodePaths : null;
        int matchCount = 0;

        foreach (UPropertyTreeViewEntry root in PropertyNodes)
        {
            root.IsVisibleByFilter = true;
            root.IsExpanded = true;
            for (int i = 0; i < root.ChildrenProperties.Count; i++)
            {
                ApplyPropertyFilterRecursive(root.ChildrenProperties[i], tokens, preFilterPaths, i.ToString(), ref matchCount);
            }
        }

        PropertyFilterStatusText = matchCount == 1 ? "1 match" : $"{matchCount} matches";
        ClearSelectionIfHiddenByFilter();
    }

    private void ClearSelectionIfHiddenByFilter()
    {
        bool treeSelectedHidden = TreeSelectedItem != null && !IsEffectivelyVisible(TreeSelectedItem);
        bool selectedHidden = SelectedItem != null && !IsEffectivelyVisible(SelectedItem);
        if (!treeSelectedHidden && !selectedHidden)
        {
            return;
        }

        if (TreeSelectedItem != null)
        {
            TreeSelectedItem.IsSelected = false;
            TreeSelectedItem = null;
        }

        if (SelectedItem != null)
        {
            SelectedItem.IsSelected = false;
            ApplySelectedTreeItem(null);
        }
    }

    private static bool ApplyPropertyFilterRecursive(
        UPropertyTreeViewEntry node,
        string[] tokens,
        HashSet<string> preFilterExpandedPaths,
        string nodePath,
        ref int matchCount)
    {
        if (!node.IsBaseVisible)
        {
            return false;
        }

        bool selfMatches = NodeOrLinkedMatchesTokens(node, tokens);
        if (selfMatches)
        {
            matchCount++;
        }

        bool anyChildMatches = false;
        int childCount = node.ChildrenProperties.Count;
        for (int i = 0; i < childCount; i++)
        {
            string childPath = $"{nodePath}.{i}";
            if (ApplyPropertyFilterRecursive(node.ChildrenProperties[i], tokens, preFilterExpandedPaths, childPath, ref matchCount))
            {
                anyChildMatches = true;
            }
        }

        if (anyChildMatches)
        {
            node.IsVisibleByFilter = true;
            node.IsExpanded = true;
            return true;
        }

        if (selfMatches)
        {
            node.IsVisibleByFilter = true;
            if (childCount > 0)
            {
                node.IsExpanded = preFilterExpandedPaths != null && preFilterExpandedPaths.Contains(nodePath);
                ShowSubtreeAndRestoreExpansion(node, preFilterExpandedPaths, nodePath);
            }
            return true;
        }

        node.IsVisibleByFilter = false;
        if (childCount > 0)
        {
            node.IsExpanded = preFilterExpandedPaths != null && preFilterExpandedPaths.Contains(nodePath);
        }
        return false;
    }

    private static void ShowSubtreeAndRestoreExpansion(UPropertyTreeViewEntry parent, HashSet<string> preFilterExpandedPaths, string parentPath)
    {
        int childCount = parent.ChildrenProperties.Count;
        for (int i = 0; i < childCount; i++)
        {
            UPropertyTreeViewEntry child = parent.ChildrenProperties[i];
            if (!child.IsBaseVisible)
            {
                continue;
            }

            child.IsVisibleByFilter = true;
            if (child.ChildrenProperties.Count > 0)
            {
                string childPath = $"{parentPath}.{i}";
                child.IsExpanded = preFilterExpandedPaths != null && preFilterExpandedPaths.Contains(childPath);
                ShowSubtreeAndRestoreExpansion(child, preFilterExpandedPaths, childPath);
            }
        }
    }

    private static void ResetFilterVisibilityAndExpansion(UPropertyTreeViewEntry node, HashSet<string> preFilterExpandedPaths, bool isRoot, string nodePath)
    {
        if (!node.IsBaseVisible)
        {
            return;
        }

        node.IsVisibleByFilter = true;
        int childCount = node.ChildrenProperties.Count;
        if (preFilterExpandedPaths != null)
        {
            if (isRoot)
            {
                node.IsExpanded = true;
            }
            else if (childCount > 0)
            {
                node.IsExpanded = preFilterExpandedPaths.Contains(nodePath);
            }
        }

        for (int i = 0; i < childCount; i++)
        {
            string childPath = isRoot ? i.ToString() : $"{nodePath}.{i}";
            ResetFilterVisibilityAndExpansion(node.ChildrenProperties[i], preFilterExpandedPaths, isRoot: false, childPath);
        }
    }

    internal static bool NodeOrLinkedMatchesTokens(UPropertyTreeViewEntry node, string[] tokens)
    {
        foreach (string token in tokens)
        {
            if (!NodeMatchesToken(node, token)
                && (node.LinkedNode == null || !NodeMatchesToken(node.LinkedNode, token))
                && (node.SecondLinkedNode == null || !NodeMatchesToken(node.SecondLinkedNode, token)))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool NodeMatchesToken(UPropertyTreeViewEntry node, string token)
    {
        if (node == null)
        {
            return false;
        }

        if (ContainsToken(node.DisplayName, token)
            || ContainsToken(node.ParsedValue, token)
            || ContainsToken(node.EditableValue, token)
            || ContainsToken(node.VoTrackSubtitle, token)
            || ContainsToken(node.StreamingLevelPackageName, token)
            || ContainsToken(node.StaticMeshCollisionSubtitle, token)
            || ContainsToken(node.AdvancedModeText, token))
        {
            return true;
        }

        switch (node.Property)
        {
            case NameProperty np:
                if (ContainsToken(node.InlineNameValue, token)
                    || ContainsToken(np.Value.Name, token)
                    || ContainsToken(np.Value.Instanced, token)
                    || (np.Value.Number > 0 && ContainsToken($"{np.Value.Name}_{np.Value.Number}", token)))
                {
                    return true;
                }
                break;
            case ObjectProperty:
                if (ContainsToken(node.InlineObjectDisplayValue, token)
                    || ContainsToken(node.InlineObjectIndexValue, token))
                {
                    return true;
                }
                break;
            case EnumProperty ep:
                if (ContainsToken(ep.Value.Instanced, token)
                    || ContainsToken(node.InlineEnumValue.Instanced, token))
                {
                    return true;
                }
                break;
            case StrProperty sp:
                if (ContainsToken(sp.Value, token)
                    || ContainsToken(node.InlineEditorValue, token))
                {
                    return true;
                }
                break;
            case IntProperty or FloatProperty or StringRefProperty:
                if (ContainsToken(node.InlineEditorValue, token))
                {
                    return true;
                }
                break;
            case StructProperty { StructType: "Color" or "LinearColor" }:
                if (ContainsToken(node.ColorStructCode, token))
                {
                    return true;
                }
                break;
        }

        if (node.Property is { } prop && ContainsToken(prop.Name.Instanced, token))
        {
            return true;
        }

        if (node.Property != null && ContainsToken(node.PropertyType, token))
        {
            return true;
        }

        return false;
    }

    private static bool ContainsToken(string value, string token) =>
        !string.IsNullOrEmpty(value) && value.Contains(token, StringComparison.OrdinalIgnoreCase);
}
