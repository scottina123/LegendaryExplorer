using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorerCore.Packages;
using Microsoft.Win32;
using PixelFormat = LegendaryExplorerCore.Textures.PixelFormat;

namespace LegendaryExplorer.Tools.VfxCreator.Controls;

public partial class ProceduralTextureEditorControl : UserControl
{
    private ObservableCollection<ProceduralTextureDocument> textures;
    private ProceduralTextureDocument selectedTexture;
    private ProceduralTextureLayer selectedLayer;
    private IMEPackage activePackage;
    private TextureChannelView channelView = TextureChannelView.RGBA;
    private readonly DispatcherTimer debounceTimer;
    private readonly DispatcherTimer flipbookTimer;
    private int animFrame;
    private bool suppressUiEvents;
    private readonly Random rng = new();

    public event Action<ProceduralTextureDocument> TextureModified;
    public event Action<ProceduralTextureDocument> AssignTextureRequested;
    public event Action<ProceduralTextureDocument> SaveTextureExportRequested;
    public event Action<ProceduralTextureDocument> PickPackageTextureRequested;

    public ProceduralTextureEditorControl()
    {
        InitializeComponent();

        GeneratorCombo.ItemsSource = Enum.GetValues<ProceduralGeneratorType>();
        BlendModeCombo.ItemsSource = Enum.GetValues<TextureLayerBlendMode>();
        AlphaModeCombo.ItemsSource = Enum.GetValues<TextureAlphaMode>();
        FormatCombo.ItemsSource = new[] { PixelFormat.DXT5, PixelFormat.DXT1, PixelFormat.BC7, PixelFormat.ARGB, PixelFormat.V8U8 };

        debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        debounceTimer.Tick += (_, _) =>
        {
            debounceTimer.Stop();
            RegeneratePreview();
            if (selectedTexture is not null) TextureModified?.Invoke(selectedTexture);
        };

        flipbookTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
        flipbookTimer.Tick += (_, _) => RenderNextFlipbookFrame();

        Unloaded += (_, _) =>
        {
            debounceTimer.Stop();
            flipbookTimer.Stop();
        };
    }

    public void BindTextures(ObservableCollection<ProceduralTextureDocument> list, IMEPackage package, Guid? selectId = null)
    {
        textures = list;
        activePackage = package;
        TexturesListBox.ItemsSource = textures;
        if (textures is { Count: > 0 })
        {
            ProceduralTextureDocument target = selectId is { } id
                ? textures.FirstOrDefault(t => t.Id == id) ?? textures[0]
                : textures[0];
            TexturesListBox.SelectedItem = target;
        }
        else
        {
            selectedTexture = null;
            selectedLayer = null;
            PreviewImage.Source = null;
        }
    }

    public void SelectTexture(Guid id)
    {
        if (textures is null) return;
        ProceduralTextureDocument found = textures.FirstOrDefault(t => t.Id == id);
        if (found is not null) TexturesListBox.SelectedItem = found;
    }

    private void TexturesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        selectedTexture = TexturesListBox.SelectedItem as ProceduralTextureDocument;
        PopulateTextureControls();
        RegeneratePreview();
    }

    private void PopulateTextureControls()
    {
        suppressUiEvents = true;
        try
        {
            if (selectedTexture is null)
            {
                LayersListBox.ItemsSource = null;
                return;
            }

            TexNameBox.Text = selectedTexture.Name;
            SelectComboTag(ResolutionCombo, selectedTexture.Resolution.ToString());
            FormatCombo.SelectedItem = selectedTexture.ExportFormat;

            TextureVariation variation = selectedTexture.Variation;
            VariationSeedBox.Value = variation.Seed;
            VariationWarpSlider.Value = variation.Warp;
            VariationStretchSlider.Value = variation.Stretch;
            VariationBendSlider.Value = variation.Bend;
            VariationDetailSlider.Value = variation.Detail;
            VariationHueSlider.Value = variation.Hue;
            VariationSaturationSlider.Value = variation.Saturation;

            FlipbookEnabledCheck.IsChecked = selectedTexture.Flipbook.IsEnabled;
            FlipFramesBox.Value = selectedTexture.Flipbook.FrameCount;
            FlipRowsBox.Value = selectedTexture.Flipbook.Rows;
            FlipColsBox.Value = selectedTexture.Flipbook.Columns;
            SelectComboTag(FlipFrameResCombo, selectedTexture.Flipbook.FrameResolution.ToString());
            FlipSpeedBox.Value = selectedTexture.Flipbook.AnimationSpeed;
            FlipEvolutionSlider.Value = selectedTexture.Flipbook.Evolution;
            FlipSeedBox.Value = selectedTexture.Flipbook.Seed;
            FlipSeamlessCheck.IsChecked = selectedTexture.Flipbook.SeamlessLoop;

            LayersListBox.ItemsSource = selectedTexture.Layers;
            LayersListBox.SelectedIndex = selectedTexture.Layers.Count > 0 ? 0 : -1;
            selectedLayer = LayersListBox.SelectedItem as ProceduralTextureLayer;
            PopulateLayerControls();
        }
        finally
        {
            suppressUiEvents = false;
        }
    }

    private void PopulateLayerControls()
    {
        suppressUiEvents = true;
        try
        {
            LayerControlsGrid.IsEnabled = selectedLayer is not null;
            if (selectedLayer is null) return;

            GeneratorCombo.SelectedItem = selectedLayer.GeneratorType;
            BlendModeCombo.SelectedItem = selectedLayer.BlendMode;
            OpacitySlider.Value = selectedLayer.Opacity;
            SeedBox.Value = selectedLayer.Seed;
            ScaleSlider.Value = selectedLayer.Scale;
            OctavesSlider.Value = selectedLayer.Octaves;
            FrequencySlider.Value = selectedLayer.Frequency;
            ContrastSlider.Value = selectedLayer.Contrast;
            BrightnessSlider.Value = selectedLayer.Brightness;
            SaturationSlider.Value = selectedLayer.Saturation;
            RotationSlider.Value = selectedLayer.RotationDegrees;
            BlurSlider.Value = selectedLayer.BlurRadius;
            EdgeSoftnessSlider.Value = selectedLayer.EdgeSoftness;
            AlphaModeCombo.SelectedItem = selectedLayer.AlphaMode;
            SeamlessCheck.IsChecked = selectedLayer.SeamlessTiling;
            MirrorHCheck.IsChecked = selectedLayer.MirrorHorizontal;
            MirrorVCheck.IsChecked = selectedLayer.MirrorVertical;

            if (selectedLayer.GradientStops.Count >= 2)
            {
                GradLowPicker.SelectedColor = selectedLayer.GradientStops[0].MediaColor;
                GradHighPicker.SelectedColor = selectedLayer.GradientStops[^1].MediaColor;
            }
        }
        finally
        {
            suppressUiEvents = false;
        }
    }

    private void ScheduleRegenerate()
    {
        if (suppressUiEvents || selectedTexture is null) return;
        debounceTimer.Stop();
        debounceTimer.Start();
    }

    public void RegeneratePreview()
    {
        if (PreviewImage is null || TextureInfoText is null) return;
        if (selectedTexture is null)
        {
            PreviewImage.Source = null;
            TextureInfoText.Text = "No texture selected";
            return;
        }

        if (AnimateFlipbookCheck.IsChecked == true && selectedTexture.Flipbook.IsEnabled)
        {
            RenderNextFlipbookFrame();
            return;
        }

        var (bgra, w, h) = ProceduralTextureEngine.RenderToBgra(selectedTexture, activePackage, maxResolutionOverride: 512);
        PreviewImage.Source = ProceduralTextureEngine.CreatePreviewBitmap(bgra, w, h, channelView);
        long kb = (long)selectedTexture.OutputWidth * selectedTexture.OutputHeight * 4 / 1024;
        string fbInfo = selectedTexture.Flipbook.IsEnabled ? $" · Flipbook {selectedTexture.Flipbook.Columns}×{selectedTexture.Flipbook.Rows} ({selectedTexture.Flipbook.FrameCount}f)" : "";
        TextureInfoText.Text = $"{selectedTexture.OutputWidth} × {selectedTexture.OutputHeight} · {selectedTexture.ExportFormat} · ~{kb} KB{fbInfo}";
    }

    private void RenderNextFlipbookFrame()
    {
        if (selectedTexture is null || !selectedTexture.Flipbook.IsEnabled)
        {
            flipbookTimer.Stop();
            return;
        }
        int frameSize = Math.Min(selectedTexture.Flipbook.FrameResolution, 256);
        int total = Math.Max(1, selectedTexture.Flipbook.FrameCount);
        animFrame = (animFrame + 1) % total;
        byte[] bgra = ProceduralTextureEngine.RenderFlipbookFrameBgra(selectedTexture, animFrame, frameSize);
        PreviewImage.Source = ProceduralTextureEngine.CreatePreviewBitmap(bgra, frameSize, frameSize, channelView);
        TextureInfoText.Text = $"Flipbook Preview: Frame {animFrame + 1}/{total} ({selectedTexture.Flipbook.AnimationSpeed:0.#} FPS)";
    }

    private void NewTexture_Click(object sender, RoutedEventArgs e)
    {
        if (textures is null) return;
        var doc = ProceduralTextureDocument.CreateDefault($"T_VFX_Custom_{textures.Count + 1}", ProceduralGeneratorType.Smoke, 256);
        textures.Add(doc);
        TexturesListBox.SelectedItem = doc;
        TextureModified?.Invoke(doc);
    }

    private void ImportImage_Click(object sender, RoutedEventArgs e)
    {
        if (textures is null) return;
        var dlg = new OpenFileDialog
        {
            Title = "Import External Image",
            Filter = "Images (*.png;*.tga;*.dds;*.bmp;*.jpg;*.jpeg)|*.png;*.tga;*.dds;*.bmp;*.jpg;*.jpeg|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        string name = "T_" + System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
        var doc = new ProceduralTextureDocument
        {
            Name = name,
            SourceMode = TextureSourceMode.ExternalImage,
            ExternalImagePath = dlg.FileName
        };
        textures.Add(doc);
        TexturesListBox.SelectedItem = doc;
        TextureModified?.Invoke(doc);
    }

    private void PickPackageTexture_Click(object sender, RoutedEventArgs e)
    {
        if (textures is null) return;
        var doc = new ProceduralTextureDocument
        {
            Name = $"T_VFX_Pkg_{textures.Count + 1}",
            SourceMode = TextureSourceMode.ExistingPackageTexture
        };
        PickPackageTextureRequested?.Invoke(doc);
        if (!string.IsNullOrWhiteSpace(doc.ExistingPackageTexturePath))
        {
            textures.Add(doc);
            TexturesListBox.SelectedItem = doc;
            TextureModified?.Invoke(doc);
        }
    }

    private void DuplicateTexture_Click(object sender, RoutedEventArgs e)
    {
        if (textures is null || selectedTexture is null) return;
        var copy = selectedTexture.Clone(newId: true);
        copy.Name += "_Copy";
        textures.Add(copy);
        TexturesListBox.SelectedItem = copy;
        TextureModified?.Invoke(copy);
    }

    private void DeleteTexture_Click(object sender, RoutedEventArgs e)
    {
        if (textures is null || selectedTexture is null || textures.Count <= 1) return;
        int idx = textures.IndexOf(selectedTexture);
        textures.Remove(selectedTexture);
        TexturesListBox.SelectedIndex = Math.Clamp(idx, 0, textures.Count - 1);
    }

    private void AssignToEmitter_Click(object sender, RoutedEventArgs e)
    {
        if (selectedTexture is not null) AssignTextureRequested?.Invoke(selectedTexture);
    }

    private void SaveExport_Click(object sender, RoutedEventArgs e)
    {
        if (selectedTexture is not null) SaveTextureExportRequested?.Invoke(selectedTexture);
    }

    private void Channel_Checked(object sender, RoutedEventArgs e)
    {
        if (PreviewImage is null) return;
        channelView = sender == ChanRgb ? TextureChannelView.RGB
            : sender == ChanR ? TextureChannelView.R
            : sender == ChanG ? TextureChannelView.G
            : sender == ChanB ? TextureChannelView.B
            : sender == ChanA ? TextureChannelView.A
            : TextureChannelView.RGBA;
        RegeneratePreview();
    }

    private void AnimateFlipbook_Changed(object sender, RoutedEventArgs e)
    {
        if (AnimateFlipbookCheck.IsChecked == true && selectedTexture?.Flipbook.IsEnabled == true)
        {
            flipbookTimer.Interval = TimeSpan.FromMilliseconds(1000.0 / Math.Clamp(selectedTexture.Flipbook.AnimationSpeed, 1f, 60f));
            flipbookTimer.Start();
        }
        else
        {
            flipbookTimer.Stop();
            RegeneratePreview();
        }
    }

    private void TexMeta_Changed(object sender, TextChangedEventArgs e)
    {
        if (suppressUiEvents || selectedTexture is null) return;
        selectedTexture.Name = TexNameBox.Text;
    }

    private void ResolutionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressUiEvents || selectedTexture is null) return;
        if (ResolutionCombo.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out int res))
        {
            selectedTexture.Resolution = res;
            ScheduleRegenerate();
        }
    }

    private void FormatCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressUiEvents || selectedTexture is null) return;
        if (FormatCombo.SelectedItem is PixelFormat fmt)
        {
            selectedTexture.ExportFormat = fmt;
            RegeneratePreview();
        }
    }

    private void AddLayer_Click(object sender, RoutedEventArgs e)
    {
        if (selectedTexture is null) return;
        selectedTexture.SourceMode = TextureSourceMode.Procedural;
        var layer = new ProceduralTextureLayer
        {
            Name = $"Layer {selectedTexture.Layers.Count + 1}",
            GeneratorType = ProceduralGeneratorType.FractalNoise,
            BlendMode = TextureLayerBlendMode.Multiply,
            Seed = rng.Next(1, 99999)
        };
        selectedTexture.Layers.Add(layer);
        LayersListBox.SelectedItem = layer;
        ScheduleRegenerate();
    }

    private void RemoveLayer_Click(object sender, RoutedEventArgs e)
    {
        if (selectedTexture is null || selectedLayer is null || selectedTexture.Layers.Count <= 1) return;
        int idx = selectedTexture.Layers.IndexOf(selectedLayer);
        selectedTexture.Layers.Remove(selectedLayer);
        LayersListBox.SelectedIndex = Math.Clamp(idx, 0, selectedTexture.Layers.Count - 1);
        ScheduleRegenerate();
    }

    private void MoveLayerUp_Click(object sender, RoutedEventArgs e)
    {
        if (selectedTexture is null || selectedLayer is null) return;
        int idx = selectedTexture.Layers.IndexOf(selectedLayer);
        if (idx > 0)
        {
            selectedTexture.Layers.Move(idx, idx - 1);
            ScheduleRegenerate();
        }
    }

    private void MoveLayerDown_Click(object sender, RoutedEventArgs e)
    {
        if (selectedTexture is null || selectedLayer is null) return;
        int idx = selectedTexture.Layers.IndexOf(selectedLayer);
        if (idx >= 0 && idx < selectedTexture.Layers.Count - 1)
        {
            selectedTexture.Layers.Move(idx, idx + 1);
            ScheduleRegenerate();
        }
    }

    private void LayersListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        selectedLayer = LayersListBox.SelectedItem as ProceduralTextureLayer;
        PopulateLayerControls();
    }

    private void LayerControl_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (suppressUiEvents || selectedLayer is null) return;
        if (GeneratorCombo.SelectedItem is ProceduralGeneratorType gen) selectedLayer.GeneratorType = gen;
        if (BlendModeCombo.SelectedItem is TextureLayerBlendMode bm) selectedLayer.BlendMode = bm;
        if (AlphaModeCombo.SelectedItem is TextureAlphaMode am) selectedLayer.AlphaMode = am;
        ScheduleRegenerate();
    }

    private void LayerSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (suppressUiEvents || selectedLayer is null) return;
        selectedLayer.Opacity = (float)OpacitySlider.Value;
        selectedLayer.Scale = (float)ScaleSlider.Value;
        selectedLayer.Octaves = (int)Math.Round(OctavesSlider.Value);
        selectedLayer.Frequency = (float)FrequencySlider.Value;
        selectedLayer.Contrast = (float)ContrastSlider.Value;
        selectedLayer.Brightness = (float)BrightnessSlider.Value;
        selectedLayer.Saturation = (float)SaturationSlider.Value;
        selectedLayer.RotationDegrees = (float)RotationSlider.Value;
        selectedLayer.BlurRadius = (float)BlurSlider.Value;
        selectedLayer.EdgeSoftness = (float)EdgeSoftnessSlider.Value;
        ScheduleRegenerate();
    }

    private void LayerNumeric_Changed(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (suppressUiEvents || selectedLayer is null) return;
        selectedLayer.Seed = SeedBox.Value ?? 1001;
        ScheduleRegenerate();
    }

    private void LayerProp_Changed(object sender, RoutedEventArgs e)
    {
        if (suppressUiEvents || selectedLayer is null) return;
        selectedLayer.SeamlessTiling = SeamlessCheck.IsChecked == true;
        selectedLayer.MirrorHorizontal = MirrorHCheck.IsChecked == true;
        selectedLayer.MirrorVertical = MirrorVCheck.IsChecked == true;
        ScheduleRegenerate();
    }

    private void RandomizeSeed_Click(object sender, RoutedEventArgs e)
    {
        if (selectedLayer is null) return;
        SeedBox.Value = rng.Next(1, 999999);
    }

    private void GradColor_Changed(object sender, RoutedPropertyChangedEventArgs<Color?> e)
    {
        if (suppressUiEvents || selectedLayer is null) return;
        if (selectedLayer.GradientStops.Count < 2)
        {
            selectedLayer.GradientStops.Clear();
            selectedLayer.GradientStops.Add(new TextureGradientStop(0f, 0f, 0f, 0f, 0f));
            selectedLayer.GradientStops.Add(new TextureGradientStop(1f, 1f, 1f, 1f, 1f));
        }
        if (GradLowPicker.SelectedColor is { } low) selectedLayer.GradientStops[0].MediaColor = low;
        if (GradHighPicker.SelectedColor is { } high) selectedLayer.GradientStops[^1].MediaColor = high;
        ScheduleRegenerate();
    }

    private void Flipbook_Changed(object sender, RoutedEventArgs e)
    {
        if (suppressUiEvents || selectedTexture is null) return;
        selectedTexture.Flipbook.IsEnabled = FlipbookEnabledCheck.IsChecked == true;
        selectedTexture.Flipbook.SeamlessLoop = FlipSeamlessCheck.IsChecked == true;
        if (FlipFrameResCombo.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out int fr))
        {
            selectedTexture.Flipbook.FrameResolution = fr;
        }
        ScheduleRegenerate();
    }

    private void FlipbookNum_Changed(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (suppressUiEvents || selectedTexture is null) return;
        selectedTexture.Flipbook.Rows = FlipRowsBox.Value ?? 4;
        selectedTexture.Flipbook.Columns = FlipColsBox.Value ?? 4;
        selectedTexture.Flipbook.FrameCount = FlipFramesBox.Value ?? 16;
        selectedTexture.Flipbook.AnimationSpeed = FlipSpeedBox.Value ?? 16f;
        selectedTexture.Flipbook.Seed = FlipSeedBox.Value ?? 4242;
        ScheduleRegenerate();
    }

    private void VariationNum_Changed(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (suppressUiEvents || selectedTexture is null) return;
        selectedTexture.Variation.Seed = VariationSeedBox.Value ?? 1;
        ScheduleRegenerate();
    }

    private void VariationSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (suppressUiEvents || selectedTexture is null) return;
        TextureVariation variation = selectedTexture.Variation;
        variation.Warp = (float)VariationWarpSlider.Value;
        variation.Stretch = (float)VariationStretchSlider.Value;
        variation.Bend = (float)VariationBendSlider.Value;
        variation.Detail = (float)VariationDetailSlider.Value;
        variation.Hue = (float)VariationHueSlider.Value;
        variation.Saturation = (float)VariationSaturationSlider.Value;
        ScheduleRegenerate();
    }

    private void ResetVariation_Click(object sender, RoutedEventArgs e)
    {
        if (selectedTexture is null) return;
        selectedTexture.Variation = new TextureVariation { Columns = selectedTexture.Variation.Columns, Rows = selectedTexture.Variation.Rows };
        PopulateTextureControls();
        ScheduleRegenerate();
    }

    private void FlipbookSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (suppressUiEvents || selectedTexture is null) return;
        selectedTexture.Flipbook.Evolution = (float)FlipEvolutionSlider.Value;
        ScheduleRegenerate();
    }

    private static void SelectComboTag(ComboBox combo, string tagValue)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag as string, tagValue, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }
}
