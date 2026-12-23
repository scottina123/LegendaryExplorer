using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using LegendaryExplorer.Misc;
using Microsoft.WindowsAPICodePack.Dialogs;

namespace LegendaryExplorer.Tools.TFCEditor
{
    public partial class TFCBatchExtractDialog : Window, INotifyPropertyChanged
    {
        public IReadOnlyList<string> FormatOptions { get; } = [".png", ".dds", ".tga"];

        public string SummaryText { get; }

        private string _outputFolder;
        public string OutputFolder
        {
            get => _outputFolder;
            set
            {
                if (SetProperty(ref _outputFolder, value))
                    OnPropertyChanged(nameof(CanExtract));
            }
        }

        private string _selectedFormat = ".png";
        public string SelectedFormat
        {
            get => _selectedFormat;
            set => SetProperty(ref _selectedFormat, value);
        }

        public bool CanExtract => !string.IsNullOrWhiteSpace(OutputFolder);

        public TFCBatchExtractDialog(int itemCount, string defaultFolder)
        {
            SummaryText = $"Extract {itemCount} item{(itemCount == 1 ? "" : "s")} from TFC:";
            _outputFolder = defaultFolder ?? "";
            InitializeComponent();
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new CommonOpenFileDialog("Select output folder for extracted textures")
            {
                IsFolderPicker = true,
                EnsurePathExists = false
            };
            if (DirectoryMemory.ShowDialog(dlg, this, fallback: OutputFolder) == CommonFileDialogResult.Ok)
            {
                OutputFolder = dlg.FileName;
            }
        }

        private void Extract_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;
            field = value;
            OnPropertyChanged(name);
            return true;
        }
        private void OnPropertyChanged([CallerMemberName] string name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
