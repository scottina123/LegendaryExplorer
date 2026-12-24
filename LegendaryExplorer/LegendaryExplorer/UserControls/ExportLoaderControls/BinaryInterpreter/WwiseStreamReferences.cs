using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class BinaryInterpreterWPF
{
    private Visibility _wwiseStreamFilterVisibility = Visibility.Collapsed;
    public Visibility WwiseStreamFilterVisibility
    {
        get => _wwiseStreamFilterVisibility;
        set => SetProperty(ref _wwiseStreamFilterVisibility, value);
    }

    private string _wwiseStreamFilterText;
    public string WwiseStreamFilterText
    {
        get => _wwiseStreamFilterText;
        set
        {
            if (SetProperty(ref _wwiseStreamFilterText, value))
            {
                ApplyWwiseStreamFilter();
            }
        }
    }

    private static Dictionary<uint, ExportEntry> BuildWwiseStreamIdMap(IMEPackage pcc)
    {
        var map = new Dictionary<uint, ExportEntry>();
        if (pcc is null)
        {
            return map;
        }
        foreach (ExportEntry stream in pcc.Exports)
        {
            if (stream.ClassName == "WwiseStream" && stream.GetProperty<IntProperty>("Id") is { } idProperty)
            {
                map.TryAdd(unchecked((uint)idProperty.Value), stream);
            }
        }
        return map;
    }

    internal static void AttachWwiseStreamReference(BinInterpNode node, ExportEntry stream, bool includeStreamPathInHeader = false)
    {
        if (node is null || stream?.ClassName != "WwiseStream")
        {
            return;
        }

        node.ReferencedWwiseStreamUIndex = stream.UIndex;
        node.WwiseStreamTlkId = WwiseHelper.GetTlkIdFromWwiseStreamName(stream.ObjectName.Name);
        if (node.WwiseStreamTlkId is int tlkId)
        {
            try
            {
                string subtitle = TLKManagerWPF.GlobalFindStrRefbyID(tlkId, stream.FileRef);
                if (!string.IsNullOrWhiteSpace(subtitle)
                    && !subtitle.Equals("No Data", StringComparison.OrdinalIgnoreCase))
                {
                    node.WwiseStreamSubtitle = subtitle;
                }
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Binary Interpreter: Could not resolve TLK {tlkId}: {exception.Message}");
            }

            node.WwiseStreamTlkDisplayText = node.WwiseStreamSubtitle is null
                ? $"TLK {tlkId}: No subtitle found"
                : $"TLK {tlkId}: {node.WwiseStreamSubtitle}";
        }
        else
        {
            node.WwiseStreamTlkDisplayText = "No TLK ID found";
        }

        if (includeStreamPathInHeader)
        {
            node.Header += $" | WwiseStream #{stream.UIndex}: {stream.InstancedFullPath}";
        }
    }

    private void ApplyWwiseStreamFilter()
    {
        if (TreeViewItems.Count == 0)
        {
            return;
        }

        string trimmedFilter = WwiseStreamFilterText?.Trim();
        bool hasFilter = !string.IsNullOrEmpty(trimmedFilter);
        foreach (BinInterpNode root in TreeViewItems)
        {
            ApplyWwiseStreamFilter(root, trimmedFilter, hasFilter);
        }
    }

    private static void ApplyWwiseStreamFilter(BinInterpNode node, string trimmedFilter, bool hasFilter)
    {
        bool visible = !hasFilter
                       || !node.IsWwiseStreamReference
                       || WwiseHelper.MatchesWwiseStreamTlkFilter(
                           node.WwiseStreamTlkId,
                           node.WwiseStreamSubtitle,
                           trimmedFilter);
        node.IsVisible = visible;

        if (!visible && node.IsWwiseStreamReference)
        {
            return;
        }

        var items = node.Items;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is BinInterpNode child)
            {
                ApplyWwiseStreamFilter(child, trimmedFilter, hasFilter);
            }
        }
    }

}
