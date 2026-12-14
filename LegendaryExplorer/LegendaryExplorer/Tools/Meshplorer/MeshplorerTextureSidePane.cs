using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LegendaryExplorer.Misc;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;

namespace LegendaryExplorer.Tools.Meshplorer;

public partial class MeshplorerWindow
{
    private TextureViewerExportLoader _textureSidePaneViewer;
    private PackageCache _textureSidePaneImportPackageCache;
    private IEntry _textureSidePaneEntry;
    private IEntry _textureSidePaneDismissedEntry;
    private int _textureSidePaneRequestVersion;
    private bool _textureSidePaneDisposed;
    private GridLength _savedTextureSidePaneWidth = new(0.85, GridUnitType.Star);

    private void BinaryInterpreter_SelectedTextureReferenceChanged(object sender, SelectedTextureReferenceEventArgs e)
    {
        UpdateTextureSidePane(e.TextureEntry, e.ForceReopen);
    }

    internal void UpdateTextureSidePane(IEntry targetEntry, bool forceReopen = false)
    {
        if (_textureSidePaneDisposed || TextureSidePaneBorder == null)
        {
            return;
        }

        if (!InterpreterExportLoader.IsPreviewableTextureEntry(targetEntry))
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

            Task.Run(() =>
            {
                var cache = new PackageCache();
                try
                {
                    ExportEntry resolved = EntryImporter.ResolveImport(importEntry, cache);
                    return (resolved, cache, error: (string)null);
                }
                catch (Exception ex)
                {
                    cache.Dispose();
                    return (resolved: (ExportEntry)null, cache: (PackageCache)null, error: ex.Message);
                }
            }).ContinueWithOnUIThread(task =>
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

                if (!InterpreterExportLoader.IsPreviewableTextureEntry(resolved))
                {
                    cache?.Dispose();
                    _textureSidePaneViewer?.ShowStatusMessage($"Could not resolve imported texture {importEntry.InstancedFullPath}.");
                    return;
                }

                DisposeTextureSidePaneImportCache();
                _textureSidePaneImportPackageCache = cache;
                _textureSidePaneViewer.IsReadOnly = true;
                _textureSidePaneViewer.LoadExport(resolved);
            });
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
        if (_textureSidePaneViewer == null)
        {
            _textureSidePaneViewer = new TextureViewerExportLoader
            {
                CompactLayout = true,
                HostingControl = this
            };
            _textureSidePaneViewer.TextureModified += TextureSidePaneViewer_TextureModified;
            TextureSidePaneHost.Content = _textureSidePaneViewer;
        }
        else if (!ReferenceEquals(_textureSidePaneViewer.HostingControl, this))
        {
            _textureSidePaneViewer.HostingControl = this;
        }
    }

    private void TextureSidePaneViewer_TextureModified(object sender, ExportEntry export)
    {
        if (!_textureSidePaneDisposed && CurrentExport != null && ReferenceEquals(export?.FileRef, Pcc))
        {
            Mesh3DViewer.LoadExport(CurrentExport);
        }
    }

    private void HandleTextureSidePanePackageUpdates(List<PackageUpdate> updates)
    {
        if (_textureSidePaneDisposed
            || _textureSidePaneEntry is not ExportEntry loadedTexture
            || TextureSidePaneBorder?.Visibility != Visibility.Visible)
        {
            return;
        }

        if (!updates.Any(upd => upd.Change.HasFlag(PackageChange.Export) && upd.Index == loadedTexture.UIndex))
        {
            return;
        }

        if (Pcc?.GetEntry(loadedTexture.UIndex) is not ExportEntry currentTexture
            || !InterpreterExportLoader.IsPreviewableTextureEntry(currentTexture))
        {
            ClearTextureSidePane();
            return;
        }

        if (updates.Any(upd => upd.Change.HasFlag(PackageChange.ExportData) && upd.Index == loadedTexture.UIndex)
            && _textureSidePaneViewer?.IsModifyingTexture != true)
        {
            _textureSidePaneViewer?.LoadExport(currentTexture);
            if (CurrentExport != null
                && !updates.Any(upd => upd.Change == PackageChange.ExportData && upd.Index == CurrentExport.UIndex))
            {
                Mesh3DViewer.LoadExport(CurrentExport);
            }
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
        if (_textureSidePaneViewer != null)
        {
            _textureSidePaneViewer.TextureModified -= TextureSidePaneViewer_TextureModified;
            _textureSidePaneViewer.Dispose();
            _textureSidePaneViewer = null;
        }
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

    private static bool IsSameTextureEntry(IEntry a, IEntry b) =>
        a != null && b != null && ReferenceEquals(a.FileRef, b.FileRef) && a.UIndex == b.UIndex;
}
