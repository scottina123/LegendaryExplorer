using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;

namespace LegendaryExplorer.Tools.LevelEditor;

/// <summary>
/// Dialog for stripping baked lightmaps and/or shadowmaps across one or more open levels in the Level Editor.
/// When multiple levels are loaded, lets the user choose which writable levels to strip.
/// </summary>
public partial class StripStaticLightingWindow : Window, INotifyPropertyChanged
{
    public sealed class LevelChoice : INotifyPropertyChanged
    {
        private readonly Action onSelectionChanged;
        private bool isSelected;

        public OpenLevelFile File { get; }
        public bool IsWritable => !File.IsReadOnly;
        public string DisplayName => IsWritable ? File.FileName : $"{File.FileName} (read-only)";
        public string ToolTip => IsWritable ? File.FilePath : $"{File.FilePath} (read-only levels cannot be modified)";

        public bool IsSelected
        {
            get => isSelected;
            set
            {
                if (!IsWritable) value = false;
                if (isSelected == value) return;
                isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                onSelectionChanged();
            }
        }

        public LevelChoice(OpenLevelFile file, Action onSelectionChanged)
        {
            File = file;
            this.onSelectionChanged = onSelectionChanged;
            isSelected = !file.IsReadOnly;
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    private bool stripLightMaps = true;
    public bool StripLightMaps
    {
        get => stripLightMaps;
        set
        {
            if (stripLightMaps == value) return;
            stripLightMaps = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanStrip));
        }
    }

    private bool stripShadowMaps = true;
    public bool StripShadowMaps
    {
        get => stripShadowMaps;
        set
        {
            if (stripShadowMaps == value) return;
            stripShadowMaps = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanStrip));
        }
    }

    public IReadOnlyList<LevelChoice> Levels { get; }
    public bool HasMultipleLevels => Levels.Count > 1;
    public string SingleLevelName => Levels.Count == 1 ? Levels[0].DisplayName : string.Empty;
    public bool CanStrip => (StripLightMaps || StripShadowMaps) && Levels.Any(l => l.IsWritable && l.IsSelected);

    public IReadOnlyList<OpenLevelFile> SelectedFiles =>
        Levels.Where(l => l.IsWritable && l.IsSelected).Select(l => l.File).ToList();

    public StripStaticLightingWindow(Window owner, IEnumerable<OpenLevelFile> openFiles)
    {
        Owner = owner;
        Levels = openFiles.Select(f => new LevelChoice(f, () => OnPropertyChanged(nameof(CanStrip)))).ToList();
        DataContext = this;
        InitializeComponent();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (LevelChoice level in Levels)
        {
            if (level.IsWritable)
                level.IsSelected = true;
        }
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (LevelChoice level in Levels)
            level.IsSelected = false;
    }

    private void Strip_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStrip) return;
        DialogResult = true;
    }

    public event PropertyChangedEventHandler PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
