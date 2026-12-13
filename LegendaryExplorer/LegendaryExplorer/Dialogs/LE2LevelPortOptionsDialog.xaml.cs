using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.PackageEditor.Experiments;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Dialogs
{
    /// <summary>Options for Scottina's "Port LE2 level to LE3", asked after the BioP is picked. Every option starts off.</summary>
    public partial class LE2LevelPortOptionsDialog : NotifyPropertyChangedWindowBase
    {
        private readonly string _sourceBioPName;
        private readonly string _sourceLevelName;
        private readonly HashSet<string> _existingLE3Files;

        public string Heading { get; }

        private bool _useHighestMountedFiles;
        public bool UseHighestMountedFiles { get => _useHighestMountedFiles; set => SetProperty(ref _useHighestMountedFiles, value); }

        private bool _renameLevel;
        public bool RenameLevel
        {
            get => _renameLevel;
            set
            {
                if (SetProperty(ref _renameLevel, value))
                    NotifyRenameStateChanged();
            }
        }

        private string _newLevelName;
        public string NewLevelName
        {
            get => _newLevelName;
            set
            {
                if (SetProperty(ref _newLevelName, value))
                    NotifyRenameStateChanged();
            }
        }

        private bool _portBioSnd = true;
        public bool PortBioSnd
        {
            get => _portBioSnd;
            set
            {
                if (SetProperty(ref _portBioSnd, value))
                    NotifySoundStateChanged();
            }
        }

        private string _afcName = "";
        public string AfcName
        {
            get => _afcName;
            set
            {
                if (SetProperty(ref _afcName, value))
                    NotifySoundStateChanged();
            }
        }

        private bool _createAndShowWeapons;
        public bool CreateAndShowWeapons { get => _createAndShowWeapons; set => SetProperty(ref _createAndShowWeapons, value); }

        private bool _useCasualAppearance;
        public bool UseCasualAppearance { get => _useCasualAppearance; set => SetProperty(ref _useCasualAppearance, value); }

        /// <summary>The normalized new level name to apply, or null if renaming is off, invalid, or unchanged.</summary>
        public string EffectiveNewLevelName
        {
            get
            {
                if (!RenameLevel || !LE2LevelPorter.IsValidLevelName(NewLevelName, out _)) return null;
                string normalized = LE2LevelPorter.NormalizeLevelName(NewLevelName);
                return normalized != null && !string.Equals(normalized, _sourceLevelName, StringComparison.Ordinal)
                    ? normalized
                    : null;
            }
        }

        /// <summary>The normalized user-entered AFC base name (without .afc), or null when left blank to use the auto-incrementing sample name.</summary>
        public string EffectiveAfcName =>
            !PortBioSnd || string.IsNullOrWhiteSpace(AfcName) || !LE2BioSndConverter.IsValidAfcName(AfcName, out _)
                ? null
                : LE2BioSndConverter.NormalizeAfcName(AfcName);

        private string CurrentEffectiveLevelBase => EffectiveNewLevelName ?? _sourceLevelName;

        public string AfcWatermark => $"{LE2BioSndConverter.DefaultSampleAfcBaseName(CurrentEffectiveLevelBase)} (default)";

        public string AfcPreview
        {
            get
            {
                if (!PortBioSnd)
                    return "BioS / BioSnd sound files will not be ported.";
                if (string.IsNullOrWhiteSpace(AfcName))
                    return $"Leave blank to use sample name {LE2BioSndConverter.DefaultSampleAfcBaseName(CurrentEffectiveLevelBase)}.afc (increments if it already exists in destination).";
                if (!LE2BioSndConverter.IsValidAfcName(AfcName, out string error))
                    return error;
                return $"Ported sound streams will be packed into {LE2BioSndConverter.NormalizeAfcName(AfcName)}.afc.";
            }
        }

        public bool CanContinue =>
            (!RenameLevel || LE2LevelPorter.IsValidLevelName(NewLevelName, out _)) &&
            (!PortBioSnd || string.IsNullOrWhiteSpace(AfcName) || LE2BioSndConverter.IsValidAfcName(AfcName, out _));

        public string RenamePreview
        {
            get
            {
                string soundSuffix = PortBioSnd ? $", BioS/BioSnd_{_sourceLevelName}*.pcc" : "";
                if (!RenameLevel)
                    return $"Output keeps original names ({_sourceBioPName}.pcc, BioA_{_sourceLevelName}*.pcc{soundSuffix}).";
                if (!LE2LevelPorter.IsValidLevelName(NewLevelName, out string error))
                    return error;
                string normalized = LE2LevelPorter.NormalizeLevelName(NewLevelName);
                if (string.Equals(normalized, _sourceLevelName, StringComparison.Ordinal))
                    return $"Same as original name ({_sourceBioPName}.pcc will not be renamed).";
                string bioPOut = _sourceBioPName.StartsWith("BioP_", StringComparison.OrdinalIgnoreCase)
                    ? $"BioP_{normalized}"
                    : normalized;
                string soundLine = PortBioSnd ? $"\nBioS/BioSnd_{_sourceLevelName}*.pcc → BioS/BioSnd_{normalized}*.pcc" : "";
                return $"{_sourceBioPName}.pcc → {bioPOut}.pcc\nBioA_{_sourceLevelName}*.pcc → BioA_{normalized}*.pcc{soundLine}";
            }
        }

        public string CollisionWarning
        {
            get
            {
                string targetBioP = _sourceBioPName;
                if (RenameLevel && LE2LevelPorter.IsValidLevelName(NewLevelName, out _))
                {
                    string normalized = LE2LevelPorter.NormalizeLevelName(NewLevelName);
                    targetBioP = _sourceBioPName.StartsWith("BioP_", StringComparison.OrdinalIgnoreCase)
                        ? $"BioP_{normalized}"
                        : normalized;
                }
                string fileName = targetBioP + ".pcc";
                return _existingLE3Files.Contains(fileName)
                    ? $"Note: {fileName} already exists in LE3.{(RenameLevel ? " Pick another name to avoid overriding it." : " Enable rename to avoid overriding it.")}"
                    : null;
            }
        }

        public bool HasCollisionWarning => !string.IsNullOrEmpty(CollisionWarning);

        public LE2LevelPortOptionsDialog(Window owner, string bioPPath)
        {
            Owner = owner;
            _sourceBioPName = Path.GetFileNameWithoutExtension(bioPPath) ?? "";
            _sourceLevelName = LE2LevelPorter.ExtractLevelName(_sourceBioPName);
            _newLevelName = _sourceLevelName;
            _existingLE3Files = LoadExistingLE3Files();
            Heading = $"Porting {Path.GetFileName(bioPPath)}";
            InitializeComponent();
        }

        private static HashSet<string> LoadExistingLE3Files()
        {
            try
            {
                return new HashSet<string>(MELoadedFiles.GetFilesLoadedInGame(MEGame.LE3).Keys, StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        private void NotifyRenameStateChanged()
        {
            OnPropertyChanged(nameof(CanContinue));
            OnPropertyChanged(nameof(RenamePreview));
            OnPropertyChanged(nameof(CollisionWarning));
            OnPropertyChanged(nameof(HasCollisionWarning));
            OnPropertyChanged(nameof(EffectiveNewLevelName));
            OnPropertyChanged(nameof(AfcWatermark));
            OnPropertyChanged(nameof(AfcPreview));
        }

        private void NotifySoundStateChanged()
        {
            OnPropertyChanged(nameof(CanContinue));
            OnPropertyChanged(nameof(RenamePreview));
            OnPropertyChanged(nameof(AfcWatermark));
            OnPropertyChanged(nameof(AfcPreview));
            OnPropertyChanged(nameof(EffectiveAfcName));
        }

        private void Continue_Click(object sender, RoutedEventArgs e)
        {
            if (!CanContinue) return;
            DialogResult = true;
        }
    }
}
