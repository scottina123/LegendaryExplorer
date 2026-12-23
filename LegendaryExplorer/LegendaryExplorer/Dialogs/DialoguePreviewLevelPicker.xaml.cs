using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.InterpEditor;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Packages;
using Microsoft.Win32;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Dialogs;

public partial class DialoguePreviewLevelPicker : TrackingNotifyPropertyChangedWindowBase
{
    private readonly bool allowUnassignedHenchmen;
    private readonly MEGame game;
    private readonly LevelCameraPreset currentCamera;
    private readonly IMEPackage conversationPackage;
    private readonly CancellationTokenSource discoveryCts = new();
    private bool isClosed;

    public sealed record HenchmanChoice(string ActorTag, string DisplayName);

    public sealed class HenchmanSlotSelection
    {
        public CurveEditor3D.DialoguePreviewHenchmanSlot Slot { get; init; }
        public IReadOnlyList<HenchmanChoice> Choices { get; init; }
        public string SelectedHenchmanTag { get; set; }
    }

    private sealed record RecentLevelSetItem(string DisplayName, IReadOnlyList<string> FilePaths)
    {
        public string FileCountText => $"{FilePaths.Count} package{(FilePaths.Count == 1 ? string.Empty : "s")}";
        public string TooltipText => string.Join("\n", FilePaths.Select(Path.GetFileName));
    }

    public ObservableCollection<string> SelectedFiles { get; } = [];
    public ObservableCollection<HenchmanSlotSelection> HenchmanSlots { get; } = [];
    public IReadOnlyList<string> SelectedLevelPaths => SelectedFiles.ToArray();
    public LevelCameraPreset SelectedCameraPreset { get; private set; }
    public IReadOnlyDictionary<string, string> HenchmanAssignments => HenchmanSlots
        .Where(slot => !string.IsNullOrWhiteSpace(slot.SelectedHenchmanTag))
        .ToDictionary(slot => slot.Slot.SlotTag, slot => slot.SelectedHenchmanTag,
            StringComparer.OrdinalIgnoreCase);

    // Retained for API compatibility; conversation previews now resolve on-demand without requiring a cache.
    public DialogueCachePreset SelectedCachePreset => null;
    public string NewCacheLabel => null;

    public CurveEditor3D.DialoguePreviewPlayerSelection PlayerSelection
    {
        get
        {
            string genderName = (PlayerGenderComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
            return CurveEditor3D.DialoguePreviewPlayerSelection.ForGender(
                Enum.TryParse(genderName, out CurveEditor3D.DialoguePreviewPlayerGender gender)
                    ? gender
                    : CurveEditor3D.DialoguePreviewPlayerGender.Female);
        }
    }

    public DialoguePreviewLevelPicker() : this(MEGame.Unknown, null, null, false)
    {
    }

    public DialoguePreviewLevelPicker(MEGame game, ConversationExtended conversation,
        DialogueNodeExtended startNode, bool includeCache,
        bool requirePlayerGenderSelection = false,
        LevelCameraPreset currentCamera = null) : base("Dialogue Preview Options", false)
    {
        this.game = game;
        this.currentCamera = currentCamera;
        conversationPackage = conversation?.Export?.FileRef;
        SelectedFiles.CollectionChanged += (_, _) => SelectedCameraPreset = null;
        allowUnassignedHenchmen = game is MEGame.LE1 or MEGame.LE2;
        InitializeComponent();
        if (requirePlayerGenderSelection)
        {
            Title = "Scene Actor Generation Options";
            PlayerGenderComboBox.SelectedIndex = -1;
            LoadPreviewButton.Content = "Generate Actors";
        }
        IReadOnlyList<HenchmanChoice> henchmanChoices = GetHenchmanChoices(game);
        foreach (CurveEditor3D.DialoguePreviewHenchmanSlot slot in
                 CurveEditor3D.GetDialoguePreviewHenchmanSlots(conversation, startNode, includeCache))
        {
            HenchmanSlots.Add(new HenchmanSlotSelection
            {
                Slot = slot,
                Choices = henchmanChoices,
                SelectedHenchmanTag = allowUnassignedHenchmen ? string.Empty : null,
            });
        }
        HenchmanGroupBox.Visibility = HenchmanSlots.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Height = HenchmanSlots.Count > 0 ? 660 : 520;
        MinHeight = 400;

        RecentSetsList.ItemsSource = CurveEditor3D.GetDialoguePreviewRecentLevelSets()
            .Select(set => new RecentLevelSetItem(set.DisplayName, set.FilePaths))
            .ToArray();

        AutoDetectLevelsButton.IsEnabled = conversationPackage is not null;
        Loaded += DialoguePreviewLevelPicker_Loaded;
        Closed += (_, _) =>
        {
            isClosed = true;
            discoveryCts.Cancel();
            discoveryCts.Dispose();
        };
    }

    private async void DialoguePreviewLevelPicker_Loaded(object sender, RoutedEventArgs e)
    {
        if (conversationPackage is null)
        {
            return;
        }
        await DiscoverLevelsAsync(showEmptyNotice: false);
    }

    private async Task DiscoverLevelsAsync(bool showEmptyNotice)
    {
        if (conversationPackage is null || isClosed)
        {
            return;
        }

        AutoDetectLevelsButton.IsEnabled = false;
        try
        {
            IReadOnlyList<string> discovered = await Task.Run(
                () => DialoguePreviewTracks.DiscoverConversationLevelPaths(conversationPackage),
                discoveryCts.Token);
            if (isClosed)
            {
                return;
            }
            if (discovered.Count == 0)
            {
                if (showEmptyNotice)
                {
                    MessageBox.Show(this,
                        "No companion BioA/BioP level packages were found next to this conversation package.",
                        "Auto-Detect Levels", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return;
            }
            AddPaths(discovered);
        }
        catch (OperationCanceledException)
        {
            // Window closed while scanning
        }
        catch (Exception ex)
        {
            if (!isClosed && showEmptyNotice)
            {
                MessageBox.Show(this, $"Failed to auto-detect companion level packages: {ex.Message}",
                    "Auto-Detect Levels", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            if (!isClosed)
            {
                AutoDetectLevelsButton.IsEnabled = conversationPackage is not null;
            }
        }
    }

    internal static IReadOnlyList<HenchmanChoice> GetHenchmanChoices(MEGame game)
    {
        IEnumerable<HenchmanChoice> choices = CurveEditor3D.GetDialoguePreviewHenchmanTags(game)
            .Select(tag => new HenchmanChoice(tag, GetHenchmanDisplayName(tag)));
        if (game is MEGame.LE1 or MEGame.LE2)
        {
            choices = choices.Prepend(new HenchmanChoice(string.Empty, "None"));
        }
        return choices.ToArray();
    }

    internal static string GetHenchmanDisplayName(string actorTag)
    {
        if (string.IsNullOrWhiteSpace(actorTag))
        {
            return string.Empty;
        }

        string knownName = actorTag.ToLowerInvariant() switch
        {
            "hench_humanmale" => "Kaidan",
            "hench_humanfemale" => "Ashley",
            "hench_turian" => "Garrus",
            "hench_asari" => "Liara",
            "hench_quarian" => "Tali",
            "hench_krogan" => "Wrex",
            "hench_jenkins" => "Jenkins",
            "hench_professor" => "Mordin",
            "hench_vixen" => "Miranda",
            "hench_leading" => "Jacob",
            "hench_mystic" => "Samara",
            "hench_thief" => "Kasumi",
            "hench_veteran" => "Zaeed",
            "hench_grunt" => "Grunt",
            "hench_geth" => "Legion",
            "hench_liara" => "Liara",
            "hench_garrus" => "Garrus",
            "hench_assassin" => "Thane",
            "hench_convict" => "Jack",
            "hench_kenson" => "Kenson",
            _ => null,
        };
        if (knownName is not null)
        {
            return knownName;
        }
        string name = actorTag.StartsWith("hench_", StringComparison.OrdinalIgnoreCase)
            ? actorTag["hench_".Length..]
            : actorTag;
        return CultureInfo.CurrentCulture.TextInfo.ToTitleCase(name.Replace('_', ' '));
    }

    internal static bool CachePresetMatchesSearch(DialogueCachePreset preset, string search)
    {
        if (preset is null)
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(search))
        {
            return true;
        }

        search = search.Trim();
        return preset.Label?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true
               || preset.PccName?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true
               || preset.DialogueName?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true
               || preset.SourceFilePath?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true
               || preset.SavedDisplay.Contains(search, StringComparison.CurrentCultureIgnoreCase);
    }

    private async void AutoDetectLevels_Click(object sender, RoutedEventArgs e)
    {
        await DiscoverLevelsAsync(showEmptyNotice: true);
    }

    private void AddRecentSet_Click(object sender, RoutedEventArgs e) => AddSelectedRecentSet();

    private void RecentSetsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindVisualAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }
        AddSelectedRecentSet();
    }

    private static T FindVisualAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match)
            {
                return match;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void AddSelectedRecentSet()
    {
        if (RecentSetsList.SelectedItem is RecentLevelSetItem set)
        {
            AddPaths(set.FilePaths);
        }
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new()
        {
            Title = "Add level packages",
            Filter = "Unreal packages|*.pcc;*.upk;*.u|All files|*.*",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            AddPaths(dialog.FileNames);
        }
    }

    private void LevelPresets_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new LevelPresetsDialog(game == MEGame.Unknown ? null : game, SelectedFiles,
            currentCamera: currentCamera)
        {
            Owner = this
        };
        if (dialog.ShowDialog() != true || dialog.SelectedPreset is not { } preset)
        {
            return;
        }

        SelectedFiles.Clear();
        AddPaths(preset.FilePaths);
        SelectedCameraPreset = dialog.SelectedCameraPreset;
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        if (paths is null)
        {
            return;
        }
        foreach (string path in paths.Where(File.Exists))
        {
            if (!SelectedFiles.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                SelectedFiles.Add(path);
            }
        }
    }

    private void RemoveFiles_Click(object sender, RoutedEventArgs e)
    {
        foreach (string path in SelectedFilesList.SelectedItems.Cast<string>().ToArray())
        {
            SelectedFiles.Remove(path);
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (PlayerGenderComboBox.SelectedItem is not ComboBoxItem)
        {
            MessageBox.Show(this, "Choose whether the player actor should be male or female.",
                "Player Gender Required", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!allowUnassignedHenchmen
            && HenchmanSlots.Any(slot => string.IsNullOrWhiteSpace(slot.SelectedHenchmanTag)))
        {
            MessageBox.Show(this, "Choose a squadmate for every detected henchman slot.",
                "Squad Assignment Required", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
    }
}
