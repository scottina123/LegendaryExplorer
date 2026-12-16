using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore.Packages;
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.PackageEditor;

public partial class MorphCreatorDialog : NotifyPropertyChangedWindowBase
{
    private sealed record ParentOption(ExportEntry Export, string Label);
    private sealed record SpeciesOption(BioMorphSpecies Species)
    {
        public string Label => System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(Species.ToDisplayName());
    }

    private readonly IMEPackage destination;
    private readonly CancellationTokenSource lifetime = new();
    private MorphCatalog catalog;
    private MorphDraft draft;
    private SpeciesOption current;
    private bool working;
    private bool closed;
    public ExportEntry CreatedMorph { get; private set; }

    public MorphCreatorDialog(Window owner, IMEPackage package, ExportEntry selected)
    {
        Owner = owner;
        destination = package;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Title = $"Create new morph — {package.Game} · {package.FileNameNoExtension}";
        var parents = package.Exports.Where(e => e.ClassName == "Package" && !e.IsTrash())
            .OrderBy(e => e.InstancedFullPath, StringComparer.OrdinalIgnoreCase)
            .Select(e => new ParentOption(e, e.InstancedFullPath)).Prepend(new ParentOption(null, "Package root")).ToList();
        Destination.ItemsSource = parents;
        Destination.SelectedItem = parents.FirstOrDefault(item => item.Export == selected) ?? parents[0];
        Editor.IsMorphDraft = true;
        // The asset list and attachment buttons live outside the editor's keyboard scope.
        KeyDown += (_, e) =>
        {
            if (!working && !Editor.IsKeyboardFocusWithin) Editor.HandleMorphHistoryShortcut(e);
        };
        Editor.MorphSaveHelpText = "Import morph adds this face and its dependencies to the open package. Save the package in Package Editor.";
        Editor.DraftAttachmentsChanged += RefreshAttachments;
        Editor.PropertyChanged += Editor_PropertyChanged;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= Window_Loaded;
        Editor.StartRendering();
        Status.Text = $"Loading the {destination.Game} Asset Database…";
        try
        {
            catalog = await MorphCatalog.LoadAsync(destination.Game, lifetime.Token);
            if (closed) return;
            Species.ItemsSource = catalog.Species.Select(key => new SpeciesOption(key)).ToList();
            Species.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            if (!closed) Status.Text = ex.Message;
        }
    }

    private async void Species_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Species.SelectedItem is not SpeciesOption next || next == current) return;
        if (Editor.HasUnsavedMorphChanges && MessageBox.Show(this,
                "Changing species resets the face, hair and gear. Discard the current preview?",
                "Change species", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            Species.SelectedItem = current;
            return;
        }

        SetWorking(true, $"Preparing the default {next.Label} head and materials…");
        var token = lifetime.Token;
        try
        {
            var nextDraft = await Task.Run(() => catalog.CreateDraft(destination.Game, next.Species, token), token);
            if (closed)
            {
                nextDraft.Dispose();
                return;
            }
            current = next;
            ShowTextureStorage(next.Species);
            var previous = draft;
            draft = nextDraft;
            try
            {
                Editor.LoadExport(draft.Face);
            }
            finally
            {
                previous?.Dispose();
            }
            RefreshAttachments();
            RefreshResults();
        }
        catch (Exception ex)
        {
            if (closed) return;
            Species.SelectedItem = current;
            Status.Text = ex.Message;
        }
        finally
        {
            SetWorking(false);
        }
    }

    private void ShowTextureStorage(BioMorphSpecies species)
    {
        bool bundled = species is BioMorphSpecies.TurianFemale or BioMorphSpecies.Drell or BioMorphSpecies.Prothean
            || species == BioMorphSpecies.Vorcha && destination.Game == MEGame.LE1;
        TextureStorage.Visibility = bundled ? Visibility.Visible : Visibility.Collapsed;
        if (!bundled) return;
        try
        {
            string cache = MorphTextureCache.ResolvePath(destination);
            TextureStorage.Text = cache == null
                ? "Outside a DLC mod, the face textures stay in the package."
                : $"Import writes new face textures to {Path.GetFileName(cache)} immediately. Save the package and run AutoTOC before playing.";
        }
        catch (Exception ex)
        {
            TextureStorage.Text = ex.Message;
        }
    }

    private void Search_Changed(object sender, TextChangedEventArgs e) => RefreshResults();
    private void Filter_Changed(object sender, RoutedEventArgs e) => RefreshResults();

    private void RefreshResults()
    {
        if (current == null) return;
        string text = Search.Text.Trim();
        var matches = catalog.Meshes
            .Where(mesh => MatchSpecies.IsChecked != true || mesh.Matches(current.Species))
            .Where(mesh => Category.SelectedIndex switch { 0 => mesh.IsHair, 1 => mesh.IsGear, _ => true })
            .Where(mesh => mesh.PortedPath.Contains(text, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Meshes.ItemsSource = matches;
        Results.Text = matches.Count == 0
            ? "No matches. Clear the species filter or try All skeletal meshes."
            : $"{matches.Count:N0} {(matches.Count == 1 ? "mesh" : "meshes")}. Check the fit in the preview.";
    }

    private void RefreshAttachments()
    {
        HairName.Text = Editor.DraftHair?.ObjectName.Instanced ?? "None";
        HairName.ToolTip = Editor.DraftHair?.InstancedFullPath;
        RemoveHair.IsEnabled = Editor.DraftHair != null;
        Gear.ItemsSource = Editor.DraftGear.ToList();
        Status.Text = "Preview only. Hair and gear are optional.";
    }

    private async void UseHair_Click(object sender, RoutedEventArgs e) => await AttachAsync(true);
    private async void AddGear_Click(object sender, RoutedEventArgs e) => await AttachAsync(false);
    private void RemoveHair_Click(object sender, RoutedEventArgs e) => Editor.RemoveDraftAttachment(Editor.DraftHair);
    private void RemoveGear_Click(object sender, RoutedEventArgs e) => Editor.RemoveDraftAttachment(Gear.SelectedItem as ExportEntry);

    private async Task AttachAsync(bool hair)
    {
        if (Meshes.SelectedItem is not MorphMesh mesh || working || !Editor.MorphPreviewReady) return;
        SetWorking(true, $"Preparing {mesh.Name} and its materials…");
        Editor.StopRendering();
        var token = lifetime.Token;
        try
        {
            var export = await Task.Run(() => mesh.PortInto(draft.Package, token), token);
            if (closed) return;
            Editor.SetDraftAttachment(export, hair);
            Status.Text = Editor.DraftHair != null && Editor.DraftGear.Any()
                ? "Hair and headgear can overlap. Rotate the preview to check the fit before importing."
                : "Preview only. Remove any unwanted meshes before importing.";
        }
        catch (Exception ex)
        {
            if (!closed) Status.Text = ex.Message;
        }
        finally
        {
            if (!closed) Editor.StartRendering();
            SetWorking(false);
        }
    }

    private void Editor_PropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MeshRenderer.MorphPreviewReady) or nameof(MeshRenderer.IsBusy))
            UpdateControls();
    }

    private void SetWorking(bool value, string message = null)
    {
        working = value;
        if (closed)
        {
            draft?.Dispose();
            return;
        }
        if (message != null) Status.Text = message;
        UpdateControls();
    }

    private void UpdateControls()
    {
        if (closed) return;
        bool ready = !working && !Editor.IsBusy && Editor.MorphPreviewReady;
        Options.IsEnabled = catalog != null && !working && !Editor.IsBusy;
        Editor.IsEnabled = !working && Editor.MorphPreviewReady;
        ImportButton.IsEnabled = ready;
        Meshes.IsEnabled = ready;
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        string name = MorphName.Text.Trim();
        var parent = ((ParentOption)Destination.SelectedItem).Export;
        if (MorphDraft.ValidateName(destination, parent, name) is { } error)
        {
            Status.Text = error;
            MorphName.Focus();
            MorphName.SelectAll();
            return;
        }
        try
        {
            await Editor.SaveWithSkinTintAsync(() =>
            {
                if (closed) return;
                Editor.ApplyMorphDraft();
                CreatedMorph = draft.Import(destination, parent, name);
                DialogResult = true;
            });
        }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
        }
    }

    private void Window_Closed(object sender, EventArgs e)
    {
        closed = true;
        lifetime.Cancel();
        lifetime.Dispose();
        Editor.DraftAttachmentsChanged -= RefreshAttachments;
        Editor.PropertyChanged -= Editor_PropertyChanged;
        Editor.StopRendering();
        Editor.Dispose();
        if (!working) draft?.Dispose();
    }
}
