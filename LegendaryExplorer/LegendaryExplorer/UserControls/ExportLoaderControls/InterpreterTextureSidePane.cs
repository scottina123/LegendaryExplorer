using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class InterpreterExportLoader
{
    private TextureViewerExportLoader _textureSidePaneViewer;
    private PackageCache _textureSidePaneImportPackageCache;
    private IEntry _textureSidePaneEntry;
    private IEntry _textureSidePaneDismissedEntry;
    private int _textureSidePaneRequestVersion;
    private bool _suppressTextureSidePaneUpdate;
    private bool _textureSidePaneDisposed;
    private GridLength _savedTextureSidePaneWidth = new(0.85, GridUnitType.Star);

    internal static bool SupportsTextureSidePane(ExportEntry export) =>
        export != null
        && !export.IsDefaultObject
        && (export.IsA("MaterialInterface")
            || export.IsA("MaterialExpression")
            || export.IsA("BioMaterialOverride"));

    internal static bool IsPreviewableTextureEntry(IEntry entry) =>
        entry != null
        && entry is not ExportEntry { IsDefaultObject: true }
        && (entry.IsTexture() || entry.ClassName == "TextureCube");

    internal static IEntry ResolveSelectedTextureSidePaneEntry(UPropertyTreeViewEntry node)
    {
        if (node?.AttachedExport is not { } owner || !SupportsTextureSidePane(owner))
        {
            return null;
        }

        ObjectProperty textureProperty = node.Property switch
        {
            ObjectProperty op => op,
            StructProperty { StructType: "TextureParameterValue" or "TextureParameterValueOverTime" } sp => sp.GetProp<ObjectProperty>("ParameterValue"),
            StructProperty { StructType: "TextureOverride" } sp => sp.GetProp<ObjectProperty>("m_pTexture"),
            _ => null
        };

        if (textureProperty is null || textureProperty.Value == 0)
        {
            return null;
        }

        IEntry entry = owner.FileRef.GetEntry(textureProperty.Value);
        return IsPreviewableTextureEntry(entry) ? entry : null;
    }

    private void UpdateTextureSidePane(UPropertyTreeViewEntry selectedNode, bool forceReopen = false)
    {
        if (_suppressTextureSidePaneUpdate || _textureSidePaneDisposed || TextureSidePaneBorder == null)
        {
            return;
        }

        if (selectedNode != null && !ReferenceEquals(selectedNode.AttachedExport, CurrentLoadedExport))
        {
            _textureSidePaneDismissedEntry = null;
            HideTextureSidePane();
            return;
        }

        IEntry targetEntry = ResolveSelectedTextureSidePaneEntry(selectedNode);
        if (targetEntry == null)
        {
            _textureSidePaneDismissedEntry = null;
            HideTextureSidePane();
            return;
        }

        if (!forceReopen && _textureSidePaneDismissedEntry != null && IsSameTextureEntry(_textureSidePaneDismissedEntry, targetEntry))
        {
            return;
        }

        _textureSidePaneDismissedEntry = null;
        if (TextureSidePaneBorder.Visibility == Visibility.Visible
            && _textureSidePaneEntry != null
            && IsSameTextureEntry(_textureSidePaneEntry, targetEntry))
        {
            EnsureTextureSidePaneHost();
            return;
        }

        ShowTextureSidePane();
        _textureSidePaneEntry = targetEntry;
        int requestVersion = Interlocked.Increment(ref _textureSidePaneRequestVersion);

        if (targetEntry is ExportEntry textureExport)
        {
            DisposeTextureSidePaneImportCache();
            TextureSidePaneTitle.Text = $"{textureExport.UIndex} {textureExport.ObjectName.Instanced}";
            TextureSidePaneTitle.ToolTip = $"{textureExport.UIndex} {textureExport.InstancedFullPath}";
            TextureSidePanePopOutButton.Visibility = Visibility.Visible;
            _textureSidePaneViewer.IsReadOnly = false;
            _textureSidePaneViewer.LoadExport(textureExport);
        }
        else if (targetEntry is ImportEntry importEntry)
        {
            TextureSidePaneTitle.Text = $"{importEntry.UIndex} {importEntry.ObjectName.Instanced} (Imported — read-only)";
            TextureSidePaneTitle.ToolTip = $"{importEntry.UIndex} {importEntry.InstancedFullPath} (Imported — read-only)";
            TextureSidePanePopOutButton.Visibility = Visibility.Collapsed;
            _textureSidePaneViewer.IsReadOnly = true;
            _textureSidePaneViewer.ShowStatusMessage("Resolving imported texture…");
            DisposeTextureSidePaneImportCache();

            Task<(ExportEntry Resolved, PackageCache Cache, string Error)> resolveTask = Task.Run(() =>
            {
                if (Volatile.Read(ref _textureSidePaneDisposed)
                    || requestVersion != Volatile.Read(ref _textureSidePaneRequestVersion))
                {
                    return (Resolved: (ExportEntry)null, Cache: (PackageCache)null, Error: (string)null);
                }

                var cache = new PackageCache();
                try
                {
                    ExportEntry resolved = EntryImporter.ResolveImport(importEntry, cache);
                    if (Volatile.Read(ref _textureSidePaneDisposed)
                        || requestVersion != Volatile.Read(ref _textureSidePaneRequestVersion))
                    {
                        cache.Dispose();
                        return (Resolved: (ExportEntry)null, Cache: (PackageCache)null, Error: (string)null);
                    }
                    return (Resolved: resolved, Cache: cache, Error: (string)null);
                }
                catch (Exception ex)
                {
                    cache.Dispose();
                    return (Resolved: (ExportEntry)null, Cache: (PackageCache)null, Error: ex.Message);
                }
            });

            resolveTask.ContinueWith(task =>
            {
                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                {
                    if (task.Status == TaskStatus.RanToCompletion)
                    {
                        task.Result.Cache?.Dispose();
                    }
                    return;
                }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (task.IsFaulted)
                    {
                        if (!_textureSidePaneDisposed
                            && requestVersion == Volatile.Read(ref _textureSidePaneRequestVersion)
                            && TextureSidePaneBorder?.Visibility == Visibility.Visible)
                        {
                            _textureSidePaneViewer?.ShowStatusMessage(
                                $"Could not resolve imported texture: {task.Exception?.GetBaseException().Message}");
                        }
                        return;
                    }

                    var (resolved, cache, error) = task.Result;
                    if (_textureSidePaneDisposed
                        || requestVersion != Volatile.Read(ref _textureSidePaneRequestVersion)
                        || TextureSidePaneBorder?.Visibility != Visibility.Visible)
                    {
                        cache?.Dispose();
                        return;
                    }

                    if (error != null)
                    {
                        cache?.Dispose();
                        _textureSidePaneViewer?.ShowStatusMessage($"Could not resolve imported texture: {error}");
                        return;
                    }

                    if (!IsPreviewableTextureEntry(resolved))
                    {
                        cache?.Dispose();
                        _textureSidePaneViewer?.ShowStatusMessage($"Could not resolve imported texture {importEntry.InstancedFullPath}.");
                        return;
                    }

                    DisposeTextureSidePaneImportCache();
                    _textureSidePaneImportPackageCache = cache;
                    _textureSidePaneViewer.IsReadOnly = true;
                    _textureSidePaneViewer.LoadExport(resolved);
                }));
            }, TaskScheduler.Default);
        }
    }

    private void ShowTextureSidePane()
    {
        EnsureTextureSidePaneHost();
        if (TextureSidePaneBorder.Visibility != Visibility.Visible)
        {
            TextureSidePane_GridSplitter_ColumnDefinition.Width = new GridLength(5);
            TextureSidePane_ColumnDefinition.MinWidth = 260;
            TextureSidePane_ColumnDefinition.Width = _savedTextureSidePaneWidth.Value > 0
                ? _savedTextureSidePaneWidth
                : new GridLength(0.85, GridUnitType.Star);
            TextureSidePane_GridSplitter.Visibility = Visibility.Visible;
            TextureSidePaneBorder.Visibility = Visibility.Visible;
        }
    }

    private void EnsureTextureSidePaneHost()
    {
        var host = Window.GetWindow(this) as IBusyUIHost;
        if (_textureSidePaneViewer == null)
        {
            _textureSidePaneViewer = new TextureViewerExportLoader
            {
                CompactLayout = true,
                HostingControl = host
            };
            TextureSidePaneHost.Content = _textureSidePaneViewer;
        }
        else if (host != null && !ReferenceEquals(_textureSidePaneViewer.HostingControl, host))
        {
            _textureSidePaneViewer.HostingControl = host;
        }
    }

    private void ClearTextureSidePane()
    {
        _textureSidePaneDismissedEntry = null;
        HideTextureSidePane();
    }

    private void HideTextureSidePane()
    {
        Interlocked.Increment(ref _textureSidePaneRequestVersion);
        if (TextureSidePaneBorder?.Visibility == Visibility.Visible && TextureSidePane_ColumnDefinition.Width.Value > 0)
        {
            _savedTextureSidePaneWidth = TextureSidePane_ColumnDefinition.Width;
        }

        _textureSidePaneEntry = null;
        _textureSidePaneViewer?.UnloadExport();
        DisposeTextureSidePaneImportCache();

        if (TextureSidePaneBorder != null)
        {
            TextureSidePaneBorder.Visibility = Visibility.Collapsed;
            TextureSidePane_GridSplitter.Visibility = Visibility.Collapsed;
            TextureSidePane_GridSplitter_ColumnDefinition.Width = new GridLength(0);
            TextureSidePane_ColumnDefinition.MinWidth = 0;
            TextureSidePane_ColumnDefinition.Width = new GridLength(0);
            TextureSidePanePopOutButton.Visibility = Visibility.Collapsed;
            TextureSidePaneTitle.Text = string.Empty;
            TextureSidePaneTitle.ToolTip = null;
        }
    }

    private void DisposeTextureSidePaneImportCache()
    {
        _textureSidePaneImportPackageCache?.Dispose();
        _textureSidePaneImportPackageCache = null;
    }

    private void DisposeTextureSidePane()
    {
        _textureSidePaneDisposed = true;
        ClearTextureSidePane();
        _textureSidePaneViewer?.Dispose();
        _textureSidePaneViewer = null;
        if (TextureSidePaneHost != null)
        {
            TextureSidePaneHost.Content = null;
        }
    }

    private void CloseTextureSidePaneButton_Click(object sender, RoutedEventArgs e)
    {
        _textureSidePaneDismissedEntry = _textureSidePaneEntry;
        HideTextureSidePane();
    }

    private void PopOutTextureSidePaneButton_Click(object sender, RoutedEventArgs e)
    {
        if (_textureSidePaneViewer is { IsReadOnly: false, CurrentLoadedExport: not null })
        {
            _textureSidePaneViewer.PopOut();
        }
    }

    private void PropertyItem_PrimarySelectionBorder_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: UPropertyTreeViewEntry node }
            && ReferenceEquals(SelectedItem, node)
            && TextureSidePaneBorder?.Visibility != Visibility.Visible
            && !IsClickInsideButton(e.OriginalSource))
        {
            UpdateTextureSidePane(node, forceReopen: true);
        }
    }

    private void PropertyItem_InlineEditor_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: UPropertyTreeViewEntry node })
        {
            return;
        }

        if (!node.IsSelected)
        {
            node.IsSelected = true;
        }
        else if (!ReferenceEquals(SelectedItem, node))
        {
            ApplySelectedTreeItem(node);
        }
        else if (TextureSidePaneBorder?.Visibility != Visibility.Visible && !IsClickInsideButton(e.OriginalSource))
        {
            UpdateTextureSidePane(node, forceReopen: true);
        }
    }

    private static bool IsClickInsideButton(object originalSource)
    {
        for (DependencyObject current = originalSource as DependencyObject; current != null;)
        {
            if (current is ButtonBase)
            {
                return true;
            }
            DependencyObject visualParent = current is Visual or Visual3D ? VisualTreeHelper.GetParent(current) : null;
            current = visualParent ?? LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private static bool IsSameTextureEntry(IEntry a, IEntry b) =>
        a != null && b != null && ReferenceEquals(a.FileRef, b.FileRef) && a.UIndex == b.UIndex;
}
