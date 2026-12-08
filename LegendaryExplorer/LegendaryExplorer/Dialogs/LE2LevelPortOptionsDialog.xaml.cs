using System.IO;
using System.Windows;
using LegendaryExplorer.Misc;

namespace LegendaryExplorer.Dialogs
{
    /// <summary>Options for Scottina's "Port LE2 level to LE3", asked after the BioP is picked. Every option starts off.</summary>
    public partial class LE2LevelPortOptionsDialog : NotifyPropertyChangedWindowBase
    {
        public string Heading { get; }

        private bool _useHighestMountedFiles;
        public bool UseHighestMountedFiles { get => _useHighestMountedFiles; set => SetProperty(ref _useHighestMountedFiles, value); }

        private bool _createAndShowWeapons;
        public bool CreateAndShowWeapons { get => _createAndShowWeapons; set => SetProperty(ref _createAndShowWeapons, value); }

        private bool _useCasualAppearance;
        public bool UseCasualAppearance { get => _useCasualAppearance; set => SetProperty(ref _useCasualAppearance, value); }

        public LE2LevelPortOptionsDialog(Window owner, string bioPPath)
        {
            Owner = owner;
            Heading = $"Porting {Path.GetFileName(bioPPath)}";
            InitializeComponent();
        }

        private void Continue_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    }
}
