using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Dialogs;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.Meshplorer;

public partial class MeshplorerWindow
{
    private ExportEntry GetEditableContextMesh(object sender) => sender is MenuItem
    {
        Parent: ContextMenu { PlacementTarget: ListBoxItem { DataContext: ExportEntry export } }
    } && !IsBusy && !IsRendererBusy && export.FileRef == Pcc
      && Pcc.GetEntry(export.UIndex) == export && Mesh3DViewer.CanParse(export)
        ? export : null;

    private void MeshItemContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu contextMenu)
            return;

        ExportEntry export = contextMenu.PlacementTarget is ListBoxItem { DataContext: ExportEntry item } ? item : null;
        if (contextMenu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "GenerateStaticMeshCollision")) is { } generateCollisionItem)
        {
            bool isStaticMesh = StaticMeshCollisionHelper.IsSupportedStaticMeshExport(export);
            generateCollisionItem.Visibility = isStaticMesh ? Visibility.Visible : Visibility.Collapsed;
            generateCollisionItem.IsEnabled = isStaticMesh && !IsBusy && !IsRendererBusy;
        }
    }

    private async void GenerateCollision_Click(object sender, RoutedEventArgs e)
    {
        if (GetEditableContextMesh(sender) is not { } mesh
            || !StaticMeshCollisionHelper.IsSupportedStaticMeshExport(mesh)
            || !EndInlineMeshNameEdit(commit: true))
        {
            return;
        }

        var dialog = new GenerateStaticMeshCollisionDialog(this, [mesh]);
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        IMEPackage targetPcc = Pcc;
        StaticMeshCollisionMode mode = dialog.SelectedMode;
        int maxHulls = dialog.MaxHulls;

        BusyText = $"Generating collision for {mesh.ObjectName.Instanced}...";
        IsBusy = true;
        StaticMeshCollisionGenerationResult? result = null;
        try
        {
            await Task.Yield();
            if (!ReferenceEquals(Pcc, targetPcc) || targetPcc.GetEntry(mesh.UIndex) != mesh)
            {
                return;
            }

            using var cache = new PackageCache();
            result = StaticMeshCollisionHelper.GenerateCollision(mesh, mode, maxHulls, cache);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            MessageBox.Show(this, $"Could not generate collision:\n\n{exception.Message}", "Generate Collision",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally
        {
            if (ReferenceEquals(Pcc, targetPcc))
            {
                IsBusy = false;
            }
        }

        if (result is not { } generated || !ReferenceEquals(Pcc, targetPcc))
        {
            return;
        }

        MeshesView.Refresh();
        if (ReferenceEquals(CurrentExport, mesh))
        {
            BinaryInterpreterTab_BinaryInterpreter.LoadExport(mesh);
            InterpreterTab_Interpreter.LoadExport(mesh);
            if (generated.Status == StaticMeshCollisionStatus.HasCollision)
            {
                Mesh3DViewer.ShowCollisionMesh = true;
            }
            Mesh3DViewer.LoadExport(mesh);
        }
        else
        {
            if (generated.Status == StaticMeshCollisionStatus.HasCollision)
            {
                Mesh3DViewer.ShowCollisionMesh = true;
            }
            CurrentExport = mesh;
        }

        if (StatusBar_LeftMostText is not null)
        {
            StatusBar_LeftMostText.Text = generated.Status == StaticMeshCollisionStatus.PerTriangle
                ? $"Configured per-triangle collision for {mesh.ObjectName.Instanced}"
                : $"Generated collision for {mesh.ObjectName.Instanced} ({(generated.HullCount == 1 ? "1 convex hull" : $"{generated.HullCount} convex hulls")})";
        }
    }

    private void CloneMeshTree_Click(object sender, RoutedEventArgs e)
    {
        if (GetEditableContextMesh(sender) is not { } mesh || !EndInlineMeshNameEdit(commit: true))
            return;

        try
        {
            var clone = EntryCloner.CloneTree(mesh);
            RefreshMeshExports();
            if (!FilterExportList(clone))
            {
                MeshSearchBox.Clear();
                MeshSearchText = "";
            }
            CurrentExport = clone;
            MeshExportsList.ScrollIntoView(clone);
        }
        catch (Exception exception)
        {
            new ExceptionHandlerDialog(exception).ShowDialog();
        }
    }

    private async void TrashMeshTree_Click(object sender, RoutedEventArgs e)
    {
        if (GetEditableContextMesh(sender) is not { } mesh || !EndInlineMeshNameEdit(commit: true))
            return;

        var package = Pcc;
        var entriesToTrash = mesh.GetAllDescendants().Prepend(mesh).ToHashSet();
        BusyText = "Performing reference check...";
        IsBusy = true;
        try
        {
            IEntry referencedEntry = await Task.Run(() => FindExternalMeshTreeReference(entriesToTrash));
            if (Pcc != package || package.GetEntry(mesh.UIndex) != mesh || !Mesh3DViewer.CanParse(mesh))
                return;

            if (referencedEntry != null && MessageBox.Show(this,
                    $"#{referencedEntry.UIndex} {referencedEntry.InstancedFullPath} is referenced by other entries! " +
                    "These references will be broken if you trash it. Are you sure you want to proceed?",
                    "Trash warning", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }

            int selectedIndex = MeshExportsList.SelectedIndex;
            bool selectionTrashed = CurrentExport != null && entriesToTrash.Contains(CurrentExport);
            if (selectionTrashed)
            {
                // Unload the preview before its export is converted to trash or removed.
                CurrentExport = null;
            }

            EntryPruner.TrashEntries(package, entriesToTrash.OrderByDescending(entry => entry.InstancedFullPath.Count(c => c == '.')));
            RefreshMeshExports();
            if (selectionTrashed && MeshExportsList.Items.Count > 0)
            {
                CurrentExport = (ExportEntry)MeshExportsList.Items[Math.Clamp(selectedIndex, 0, MeshExportsList.Items.Count - 1)];
                MeshExportsList.ScrollIntoView(CurrentExport);
            }
        }
        catch (Exception exception)
        {
            new ExceptionHandlerDialog(exception).ShowDialog();
        }
        finally
        {
            IsBusy = false;
        }
    }

    internal static IEntry FindExternalMeshTreeReference(HashSet<IEntry> entriesToTrash) =>
        entriesToTrash.FirstOrDefault(entry => entry.GetEntriesThatReferenceThisOne().Keys
            .Any(referencer => !entriesToTrash.Contains(referencer)));

    private void RefreshMeshExports()
    {
        ExportEntry selected = CurrentExport;
        MeshExports.ReplaceAll(Pcc.Exports.Where(Mesh3DViewer.CanParse));
        if (selected != null && (!MeshExports.Contains(selected) || !MeshesView.Contains(selected)))
        {
            CurrentExport = null;
        }
        else if (selected != CurrentExport)
        {
            CurrentExport = selected;
        }
    }
}
