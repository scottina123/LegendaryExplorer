using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using LegendaryExplorer.SharedUI;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.Dialogs;

public partial class GenerateStaticMeshCollisionDialog : Window
{
    public StaticMeshCollisionMode SelectedMode { get; private set; } = StaticMeshCollisionMode.AutoConvex;
    public int MaxHulls { get; private set; } = StaticMeshCollisionHelper.DefaultAutoConvexMaxHulls;

    public GenerateStaticMeshCollisionDialog(Window owner, IReadOnlyList<ExportEntry> targets)
    {
        Owner = owner;
        InitializeComponent();
        CustomWindowChrome.ApplyCustomChrome(this);

        if (targets is { Count: 1 })
        {
            ExportEntry target = targets[0];
            TargetHeaderText.Text = $"Generate collision for {target.ObjectName.Instanced}";
            StaticMeshCollisionStatus status = StaticMeshCollisionHelper.GetCollisionStatus(target);
            string summary = StaticMeshCollisionHelper.GetCollisionSummary(target);
            CurrentStatusText.Text = status == StaticMeshCollisionStatus.NoCollision
                ? "Current collision: No collision."
                : $"Current collision: {summary}. Generating will replace the existing collision.";
        }
        else
        {
            int count = targets?.Count ?? 0;
            TargetHeaderText.Text = $"Generate collision for {count} static meshes";
            int withCollision = targets?.Count(t => StaticMeshCollisionHelper.GetCollisionStatus(t) is StaticMeshCollisionStatus.HasCollision or StaticMeshCollisionStatus.PerTriangle) ?? 0;
            int withoutCollision = count - withCollision;
            CurrentStatusText.Text = withCollision > 0
                ? $"{withoutCollision} without collision, {withCollision} with existing collision (will be replaced)."
                : $"None of the {count} selected static meshes currently have collision.";
        }

        UpdateOptionsEnabled();
    }

    private void ModeRadio_Checked(object sender, RoutedEventArgs e)
    {
        UpdateOptionsEnabled();
    }

    private void UpdateOptionsEnabled()
    {
        if (AutoConvexOptionsPanel is null || AutoConvexRadio is null)
            return;

        AutoConvexOptionsPanel.IsEnabled = AutoConvexRadio.IsChecked == true;
    }

    private void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (SingleHullRadio.IsChecked == true)
            SelectedMode = StaticMeshCollisionMode.SingleConvexHull;
        else if (BoundingBoxRadio.IsChecked == true)
            SelectedMode = StaticMeshCollisionMode.BoundingBox;
        else if (PerTriangleRadio.IsChecked == true)
            SelectedMode = StaticMeshCollisionMode.PerTriangle;
        else
            SelectedMode = StaticMeshCollisionMode.AutoConvex;

        MaxHulls = Math.Clamp(
            MaxHullsUpDown.Value ?? StaticMeshCollisionHelper.DefaultAutoConvexMaxHulls,
            StaticMeshCollisionHelper.MinAutoConvexMaxHulls,
            StaticMeshCollisionHelper.MaxAutoConvexMaxHulls);

        DialogResult = true;
    }
}
