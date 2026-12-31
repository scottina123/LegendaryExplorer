using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Dialogs;

public sealed record StringSelectorItem(string Value, string DisplayName, string Subtitle = null)
{
    public string SearchText => string.Join('\n', Value, DisplayName, Subtitle);
}

public sealed record StringSelectorMeshSource(
    ExportEntry LocalExport = null,
    string FilePath = null,
    int UIndex = 0);

public partial class StringSelectorDialog : NotifyPropertyChangedWindowBase
{
    private readonly Func<string, StringSelectorMeshSource> _meshPreviewResolver;
    private MeshRenderer _meshPreview;
    private IMEPackage _meshPreviewPcc;
    private CancellationTokenSource _meshPreviewCts;
    private bool _isLoaded;
    private bool _isClosing;

    public ObservableCollectionExtended<StringSelectorItem> AllItems { get; } = [];
    public ObservableCollectionExtended<StringSelectorItem> FilteredItems { get; } = [];

    private string searchText;
    public string SearchText
    {
        get => searchText;
        set
        {
            if (SetProperty(ref searchText, value))
            {
                UpdateFilteredItems();
            }
        }
    }

    private StringSelectorItem selectedItem;
    public StringSelectorItem SelectedItem
    {
        get => selectedItem;
        set
        {
            if (SetProperty(ref selectedItem, value))
            {
                if (_isLoaded && _meshPreviewResolver != null)
                {
                    _ = UpdateMeshPreviewAsync(value?.Value, debounceMs: 120);
                }
            }
        }
    }

    private string meshPreviewStatus = "Select a mesh to preview.";
    public string MeshPreviewStatus
    {
        get => meshPreviewStatus;
        private set => SetProperty(ref meshPreviewStatus, value);
    }

    public string DirectionsText { get; }

    public ICommand OKCommand { get; private set; }

    private StringSelectorDialog(Control owner, string promptText, string titleText, IEnumerable<StringSelectorItem> items,
        string defaultValue = "", bool topMost = false, Func<string, StringSelectorMeshSource> meshPreviewResolver = null)
    {
        DirectionsText = promptText;
        Title = titleText;
        Topmost = topMost;
        _meshPreviewResolver = meshPreviewResolver;

        AllItems.ReplaceAll(items?.DistinctBy(item => item.Value, StringComparer.OrdinalIgnoreCase) ?? []);

        DataContext = this;
        LoadCommands();
        InitializeComponent();

        if (_meshPreviewResolver != null)
        {
            ConfigureMeshPreviewPane();
        }

        if (owner != null)
        {
            Owner = owner as Window ?? GetWindow(owner);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        UpdateFilteredItems();
        SetInitialSelection(defaultValue);
        SearchTextBox.Focus();
    }

    private void ConfigureMeshPreviewPane()
    {
        Width = 1080;
        Height = 600;
        MinWidth = 760;
        MinHeight = 420;

        ListColumn.Width = new GridLength(360);
        ListColumn.MinWidth = 220;
        SplitterColumn.Width = new GridLength(5);
        PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
        PreviewColumn.MinWidth = 320;

        PreviewSplitter.Visibility = Visibility.Visible;
        MeshPreviewPane.Visibility = Visibility.Visible;

        _meshPreview = new MeshRenderer { ShowMeshTools = false };
        MeshPreviewHost.Content = _meshPreview;
    }

    public static string GetValue(Control owner, string promptText, string titleText, IEnumerable<string> items,
        string defaultValue = "", bool topMost = false, Func<string, StringSelectorMeshSource> meshPreviewResolver = null)
    {
        IEnumerable<StringSelectorItem> selectorItems = items?.Select(item => new StringSelectorItem(item, item));
        return GetValue(owner, promptText, titleText, selectorItems, defaultValue, topMost, meshPreviewResolver);
    }

    public static string GetValue(Control owner, string promptText, string titleText, IEnumerable<StringSelectorItem> items,
        string defaultValue = "", bool topMost = false, Func<string, StringSelectorMeshSource> meshPreviewResolver = null)
    {
        var dlg = new StringSelectorDialog(owner, promptText, titleText, items, defaultValue, topMost, meshPreviewResolver);
        return dlg.ShowDialog() == true ? dlg.SelectedItem?.Value ?? string.Empty : string.Empty;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        if (_meshPreview != null)
        {
            _meshPreview.StartRendering();
            _ = UpdateMeshPreviewAsync(SelectedItem?.Value, debounceMs: 0);
        }
    }

    private async Task UpdateMeshPreviewAsync(string selectedValue, int debounceMs)
    {
        if (_isClosing || _meshPreview == null || _meshPreviewResolver == null)
        {
            return;
        }

        _meshPreviewCts?.Cancel();
        _meshPreviewCts?.Dispose();
        var cts = new CancellationTokenSource();
        _meshPreviewCts = cts;
        CancellationToken ct = cts.Token;

        try
        {
            if (debounceMs > 0)
            {
                await Task.Delay(debounceMs, ct);
            }
            ct.ThrowIfCancellationRequested();

            if (_isClosing)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(selectedValue))
            {
                ClearMeshPreview("Select a mesh to preview.");
                return;
            }

            StringSelectorMeshSource source = _meshPreviewResolver(selectedValue);
            if (source == null)
            {
                ClearMeshPreview("No 3D preview available for this selection.");
                return;
            }

            if (source.LocalExport != null)
            {
                if (_meshPreview.CanParse(source.LocalExport))
                {
                    _meshPreview.LoadExport(source.LocalExport);
                    _meshPreviewPcc?.Dispose();
                    _meshPreviewPcc = null;
                    MeshPreviewStatus = $"{source.LocalExport.ObjectName.Instanced} (Current Package)";
                }
                else
                {
                    ClearMeshPreview("Selected export cannot be rendered as a 3D mesh.");
                }
                return;
            }

            if (string.IsNullOrEmpty(source.FilePath) || !File.Exists(source.FilePath))
            {
                ClearMeshPreview("Could not locate the source package for this mesh.");
                return;
            }

            MeshPreviewStatus = $"Loading {Path.GetFileName(source.FilePath)}...";
            IMEPackage openedPkg = null;
            try
            {
                openedPkg = await Task.Run(() => MEPackageHandler.OpenMEPackage(source.FilePath), ct);
            }
            catch (OperationCanceledException)
            {
                openedPkg?.Dispose();
                return;
            }

            if (ct.IsCancellationRequested || _isClosing)
            {
                openedPkg?.Dispose();
                return;
            }

            if (openedPkg != null && openedPkg.TryGetUExport(source.UIndex, out ExportEntry meshExport)
                && _meshPreview.CanParse(meshExport))
            {
                _meshPreview.LoadExport(meshExport);
                _meshPreviewPcc?.Dispose();
                _meshPreviewPcc = openedPkg;
                MeshPreviewStatus = $"{meshExport.ObjectName.Instanced} ({Path.GetFileName(source.FilePath)})";
            }
            else
            {
                openedPkg?.Dispose();
                ClearMeshPreview("Selected mesh export could not be resolved.");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_isClosing && !ct.IsCancellationRequested)
            {
                ClearMeshPreview($"Could not preview mesh: {ex.Message}");
            }
        }
    }

    private void ClearMeshPreview(string status)
    {
        _meshPreview?.UnloadExport();
        _meshPreviewPcc?.Dispose();
        _meshPreviewPcc = null;
        MeshPreviewStatus = status;
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        _isClosing = true;
        _meshPreviewCts?.Cancel();
        _meshPreviewCts?.Dispose();
        _meshPreviewCts = null;

        if (_meshPreview != null)
        {
            _meshPreview.StopRendering();
            _meshPreview.UnloadExport();
            _meshPreview.Dispose();
            _meshPreview = null;
        }

        _meshPreviewPcc?.Dispose();
        _meshPreviewPcc = null;
    }

    private void LoadCommands()
    {
        OKCommand = new GenericCommand(AcceptSelection, CanAcceptSelection);
    }

    private bool CanAcceptSelection()
    {
        return !string.IsNullOrWhiteSpace(SelectedItem?.Value);
    }

    private void AcceptSelection()
    {
        DialogResult = true;
    }

    private void SetInitialSelection(string defaultValue)
    {
        SelectedItem = FilteredItems.FirstOrDefault(item => item.Value.Equals(defaultValue, StringComparison.OrdinalIgnoreCase))
            ?? FilteredItems.FirstOrDefault();

        if (SelectedItem is not null)
        {
            SelectionListView.ScrollIntoView(SelectedItem);
        }
    }

    private void UpdateFilteredItems()
    {
        IEnumerable<StringSelectorItem> items = AllItems;
        string search = SearchText?.Trim();
        if (!string.IsNullOrWhiteSpace(search))
        {
            items = items.Where(item => item.SearchText.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        FilteredItems.ReplaceAll(items);

        if (SelectedItem is not null && FilteredItems.Contains(SelectedItem))
        {
            return;
        }

        SelectedItem = FilteredItems.FirstOrDefault();
    }

    private void SearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && OKCommand.CanExecute(null))
        {
            OKCommand.Execute(null);
        }
        else if (e.Key == Key.Down && FilteredItems.Count > 0)
        {
            SelectionListView.Focus();
        }
    }

    private void SelectionListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (OKCommand.CanExecute(null))
        {
            OKCommand.Execute(null);
        }
    }

    private void SelectionListView_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && OKCommand.CanExecute(null))
        {
            OKCommand.Execute(null);
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
