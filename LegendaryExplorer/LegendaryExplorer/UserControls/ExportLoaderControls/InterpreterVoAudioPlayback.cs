using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.SharedUI;
using SoundpanelControl = LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel.Soundpanel;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class InterpreterExportLoader
{
    /// <summary>Allows a host to reuse its own audio player for line previews.</summary>
    public RelayCommand VoAudioPreviewCommand
    {
        get => (RelayCommand)GetValue(VoAudioPreviewCommandProperty);
        set => SetValue(VoAudioPreviewCommandProperty, value);
    }

    public static readonly DependencyProperty VoAudioPreviewCommandProperty = DependencyProperty.Register(
        nameof(VoAudioPreviewCommand), typeof(RelayCommand), typeof(InterpreterExportLoader), new PropertyMetadata(null));

    public RelayCommand PlayVoAudioCommand { get; private set; }
    public RelayCommand PlayMaleVoAudioCommand { get; private set; }
    public RelayCommand PlayFemaleVoAudioCommand { get; private set; }
    public RelayCommand StopVoAudioPreviewCommand { get; private set; }

    private SoundpanelControl voAudioPreviewPlayer;
    private VoTrackAudioImportResolver voTrackAudioImportResolver;
    private readonly Dictionary<(UPropertyTreeViewEntry Node, bool IsFemale, bool Stream), IEntry> voTrackAudioEntryCache = [];
    private ContextMenu voAudioMenu;

    private void LoadVoAudioPlaybackCommands()
    {
        PlayMaleVoAudioCommand = CreateVoAudioPlaybackCommand(isFemale: false);
        PlayFemaleVoAudioCommand = CreateVoAudioPlaybackCommand(isFemale: true);
        PlayVoAudioCommand = new RelayCommand(ChooseVoAudio, parameter =>
            parameter is Button { DataContext: UPropertyTreeViewEntry node }
            && (PlayMaleVoAudioCommand.CanExecute(node) || PlayFemaleVoAudioCommand.CanExecute(node)));
        StopVoAudioPreviewCommand = new RelayCommand(_ => ClearVoAudioPreview());
    }

    private RelayCommand CreateVoAudioPlaybackCommand(bool isFemale) => new(
        parameter =>
        {
            if (GetVoTrackAudioNavigationEntry(parameter as UPropertyTreeViewEntry, isFemale, stream: true) is { } audio)
            {
                if (VoAudioPreviewCommand is { } command)
                {
                    if (command.CanExecute(audio))
                    {
                        command.Execute(audio);
                    }
                }
                else
                {
                    PreviewVoTrackAudio(audio);
                }
            }
        },
        parameter => GetVoTrackAudioNavigationEntry(parameter as UPropertyTreeViewEntry, isFemale, stream: true) is { } audio
                     && (VoAudioPreviewCommand == null || VoAudioPreviewCommand.CanExecute(audio)));

    private void ChooseVoAudio(object parameter)
    {
        if (parameter is not Button { DataContext: UPropertyTreeViewEntry node } button)
        {
            return;
        }

        IEntry male = GetVoTrackAudioNavigationEntry(node, isFemale: false, stream: true);
        IEntry female = GetVoTrackAudioNavigationEntry(node, isFemale: true, stream: true);
        if (male == null && female == null)
        {
            return;
        }

        CloseVoAudioMenu();
        if (male == null || female == null || ReferenceEquals(male, female))
        {
            (male != null ? PlayMaleVoAudioCommand : PlayFemaleVoAudioCommand).Execute(node);
            return;
        }

        voAudioMenu = new ContextMenu { PlacementTarget = button };
        voAudioMenu.Closed += VoAudioMenu_Closed;
        voAudioMenu.Items.Add(new MenuItem
        {
            Header = "Play male audio", Command = PlayMaleVoAudioCommand, CommandParameter = node
        });
        voAudioMenu.Items.Add(new MenuItem
        {
            Header = "Play female audio", Command = PlayFemaleVoAudioCommand, CommandParameter = node
        });
        button.ContextMenu = voAudioMenu;
        voAudioMenu.IsOpen = true;
    }

    /// <summary>
    /// Previews a resolved line without changing the host editor's selection.
    /// </summary>
    private void PreviewVoTrackAudio(IEntry audio)
    {
        ClearVoAudioPreview();
        VoAudioPreviewBorder.Visibility = Visibility.Visible;
        VoAudioPreviewDescription.Text = audio.InstancedFullPath;
        VoAudioPreviewDescription.ToolTip = audio.InstancedFullPath;
        try
        {
            ExportEntry audioExport = audio as ExportEntry;
            if (audio is ImportEntry import)
            {
                audioExport = ResolveVoTrackAudioImport(import);
            }

            if (audioExport?.ClassName != "WwiseStream")
            {
                SetVoAudioPreviewStatus("Could not resolve this line's audio stream.");
                return;
            }

            if (voAudioPreviewPlayer == null)
            {
                voAudioPreviewPlayer = new SoundpanelControl
                {
                    MiniPlayerMode = true, PlayBackOnlyMode = true, GenerateWaveformGraph = false
                };
                VoAudioPreviewHost.Content = voAudioPreviewPlayer;
            }

            voAudioPreviewPlayer.LoadExport(audioExport);
            if (voAudioPreviewPlayer.CurrentLoadedExport == null || !voAudioPreviewPlayer.StartOrPausePlaying())
            {
                SetVoAudioPreviewStatus("Could not play this audio. Check that its audio data and AFC file are available.");
            }
        }
        catch (Exception exception)
        {
            voAudioPreviewPlayer?.StopPlaying();
            SetVoAudioPreviewStatus($"Could not play this audio: {exception.Message}");
        }
    }

    private void SetVoAudioPreviewStatus(string message)
    {
        VoAudioPreviewStatus.Text = message;
        VoAudioPreviewStatus.Visibility = Visibility.Visible;
    }

    private void VoAudioMenu_Closed(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, voAudioMenu))
        {
            CloseVoAudioMenu();
        }
    }

    private void CloseVoAudioMenu()
    {
        if (voAudioMenu != null)
        {
            ContextMenu menu = voAudioMenu;
            voAudioMenu = null;
            menu.Closed -= VoAudioMenu_Closed;
            menu.IsOpen = false;
            if (menu.PlacementTarget is Button button && ReferenceEquals(button.ContextMenu, menu))
            {
                button.ClearValue(ContextMenuProperty);
            }
            menu.PlacementTarget = null;
            menu.Items.Clear();
        }
    }

    private void ClearVoAudioPreview()
    {
        CloseVoAudioMenu();
        voAudioPreviewPlayer?.StopPlaying();
        voAudioPreviewPlayer?.UnloadExport();
        VoAudioPreviewBorder.Visibility = Visibility.Collapsed;
        VoAudioPreviewDescription.Text = string.Empty;
        VoAudioPreviewDescription.ToolTip = null;
        VoAudioPreviewStatus.Text = string.Empty;
        VoAudioPreviewStatus.Visibility = Visibility.Collapsed;
    }

    private void ClearVoTrackAudioEntryCache()
    {
        voTrackAudioEntryCache.Clear();
    }

    private ExportEntry ResolveVoTrackAudioImport(ImportEntry import) =>
        (voTrackAudioImportResolver ??= new VoTrackAudioImportResolver()).Resolve(import);

    private void ClearVoTrackAudio()
    {
        ClearVoAudioPreview();
        voTrackAudioEntryCache.Clear();
        voTrackAudioImportResolver?.Dispose();
        voTrackAudioImportResolver = null;
    }

    private void InterpreterVoAudio_Unloaded(object sender, RoutedEventArgs e) => ClearVoTrackAudio();

    private void DisposeVoAudioPreview()
    {
        Unloaded -= InterpreterVoAudio_Unloaded;
        ClearVoTrackAudio();
        voAudioPreviewPlayer?.Dispose();
        voAudioPreviewPlayer = null;
        VoAudioPreviewHost.Content = null;
    }
}
