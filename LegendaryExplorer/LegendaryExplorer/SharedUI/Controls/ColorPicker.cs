using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace LegendaryExplorer.SharedUI.Controls
{
    /// <summary>Which channels a <see cref="ColorCanvas"/> edits; RGB is bytes or floats by its <see cref="ColorPickerKind"/>.</summary>
    public enum ColorInputMode
    {
        Rgb,
        Hsv
    }

    /// <summary>Which page of a <see cref="ColorPicker"/>'s drop-down is shown.</summary>
    public enum ColorMode
    {
        ColorPalette,
        ColorCanvas
    }

    /// <summary>A named colour in a <see cref="ColorPicker"/> palette.</summary>
    public sealed class ColorItem
    {
        public ColorItem(Color color, string name)
        {
            Color = color;
            Name = name;
        }

        public Color Color { get; }
        public string Name { get; }
        public SolidColorBrush Brush => new(Color);
    }

    /// <summary>
    /// Edits a colour with a saturation/value square, a hue bar, RGB or HSV channel sliders and a colour code box, with an eyedropper, copy and paste.
    /// Hue is kept while the colour is a gray, so dragging through black or white and back does not lose it.
    /// <para>
    /// <see cref="Kind"/> says what the colour is. <see cref="ColorPickerKind.Byte"/>: 8-bit sRGB (Color.FromArgb). <see cref="ColorPickerKind.HdrFloat"/>:
    /// an unbounded linear colour kept in the Color's ScA/ScR/ScG/ScB floats (Color.FromScRgb), whose channels may be over 1 or negative; it is edited as
    /// R/G/B/A floats, or as HSV plus an exposure in stops, shown in sRGB or with <see cref="UseSrgbPreview"/> off as its raw linear values.
    /// </para>
    /// </summary>
    [TemplatePart(Name = PART_ColorShadingCanvas, Type = typeof(FrameworkElement))]
    [TemplatePart(Name = PART_ColorShadeSelector, Type = typeof(FrameworkElement))]
    [TemplatePart(Name = PART_SpectrumBar, Type = typeof(FrameworkElement))]
    [TemplatePart(Name = PART_SpectrumMarker, Type = typeof(FrameworkElement))]
    [TemplatePart(Name = PART_HexadecimalTextBox, Type = typeof(TextBox))]
    [TemplatePart(Name = PART_OriginalSwatchButton, Type = typeof(ButtonBase))]
    [TemplatePart(Name = PART_EyedropperButton, Type = typeof(ButtonBase))]
    [TemplatePart(Name = PART_CopyButton, Type = typeof(ButtonBase))]
    [TemplatePart(Name = PART_PasteButton, Type = typeof(ButtonBase))]
    [TemplatePart(Name = PART_ScRSlider, Type = typeof(RangeBase))]
    [TemplatePart(Name = PART_ScGSlider, Type = typeof(RangeBase))]
    [TemplatePart(Name = PART_ScBSlider, Type = typeof(RangeBase))]
    [TemplatePart(Name = PART_ScASlider, Type = typeof(RangeBase))]
    [TemplatePart(Name = PART_ExposureSlider, Type = typeof(RangeBase))]
    [TemplatePart(Name = PART_EvMinus2Button, Type = typeof(ButtonBase))]
    [TemplatePart(Name = PART_EvMinus1Button, Type = typeof(ButtonBase))]
    [TemplatePart(Name = PART_EvResetButton, Type = typeof(ButtonBase))]
    [TemplatePart(Name = PART_EvPlus1Button, Type = typeof(ButtonBase))]
    [TemplatePart(Name = PART_EvPlus2Button, Type = typeof(ButtonBase))]
    public class ColorCanvas : Control
    {
        public const string PART_ColorShadingCanvas = "PART_ColorShadingCanvas";
        public const string PART_ColorShadeSelector = "PART_ColorShadeSelector";
        public const string PART_SpectrumBar = "PART_SpectrumBar";
        public const string PART_SpectrumMarker = "PART_SpectrumMarker";
        public const string PART_HexadecimalTextBox = "PART_HexadecimalTextBox";
        public const string PART_OriginalSwatchButton = "PART_OriginalSwatchButton";
        public const string PART_EyedropperButton = "PART_EyedropperButton";
        public const string PART_CopyButton = "PART_CopyButton";
        public const string PART_PasteButton = "PART_PasteButton";
        public const string PART_ScRSlider = "PART_ScRSlider";
        public const string PART_ScGSlider = "PART_ScGSlider";
        public const string PART_ScBSlider = "PART_ScBSlider";
        public const string PART_ScASlider = "PART_ScASlider";
        public const string PART_ExposureSlider = "PART_ExposureSlider";
        public const string PART_EvMinus2Button = "PART_EvMinus2Button";
        public const string PART_EvMinus1Button = "PART_EvMinus1Button";
        public const string PART_EvResetButton = "PART_EvResetButton";
        public const string PART_EvPlus1Button = "PART_EvPlus1Button";
        public const string PART_EvPlus2Button = "PART_EvPlus2Button";
        public const string PART_RSlider = "PART_RSlider";
        public const string PART_GSlider = "PART_GSlider";
        public const string PART_BSlider = "PART_BSlider";
        public const string PART_OpacitySlider = "PART_OpacitySlider";
        public const string PART_HSlider = "PART_HSlider";
        public const string PART_SSlider = "PART_SSlider";
        public const string PART_VSlider = "PART_VSlider";

        //the byte and HSV sliders, which only need wheel scrubbing from here
        private static readonly string[] WheelSliderParts = [PART_RSlider, PART_GSlider, PART_BSlider, PART_OpacitySlider, PART_HSlider, PART_SSlider, PART_VSlider];

        /// <summary>Which way a Ctrl-drag on the saturation/value square is held to</summary>
        private enum AxisLock
        {
            None,
            Horizontal,
            Vertical
        }

        private FrameworkElement _shading;
        private FrameworkElement _shadeSelector;
        private FrameworkElement _spectrum;
        private FrameworkElement _spectrumMarker;
        private TextBox _hexadecimalTextBox;
        private ButtonBase _originalSwatchButton;
        private ButtonBase _eyedropperButton;
        private ButtonBase _copyButton;
        private ButtonBase _pasteButton;
        private RangeBase _scRSlider;
        private RangeBase _scGSlider;
        private RangeBase _scBSlider;
        private RangeBase _scASlider;
        private RangeBase _exposureSlider;
        private ButtonBase[] _evButtons = [];
        private RangeBase[] _wheelSliders = [];

        //kept apart from the colour so hue doesn't snap to red on black/white/gray, and exposure survives a black colour
        private double _hue, _saturation, _value = 1, _exposure;

        //set while the channels are written from the colour, so they don't write it back
        private bool _syncing;
        private bool _suppressSliderSync;
        //set while the colour is made from the HSV kept here, which is kept as it is rather than recomputed from the colour
        private bool _isInternalColorUpdate;
        private bool _isDraggingSlider;

        private Point _dragStart, _lastDragPoint;
        private AxisLock _axisLock;
        private bool _isStandalonePicking;

        static ColorCanvas()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(ColorCanvas), new FrameworkPropertyMetadata(typeof(ColorCanvas)));
        }

        public ColorCanvas()
        {
            SetValue(HSliderBrushPropertyKey, ColorUtilities.CreateHsvSpectrumBrush(vertical: false));
            AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _isDraggingSlider = true));
            AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
            {
                _isDraggingSlider = false;
                SyncFloatSliders();
            }));
        }

        #region Colour

        public static readonly DependencyProperty SelectedColorProperty = DependencyProperty.Register(nameof(SelectedColor), typeof(Color?), typeof(ColorCanvas),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((ColorCanvas)d).OnSelectedColorChanged((Color?)e.OldValue, (Color?)e.NewValue)));
        public Color? SelectedColor
        {
            get => (Color?)GetValue(SelectedColorProperty);
            set => SetValue(SelectedColorProperty, value);
        }

        public static readonly DependencyProperty OriginalColorProperty = DependencyProperty.Register(nameof(OriginalColor), typeof(Color?), typeof(ColorCanvas),
            new FrameworkPropertyMetadata(null, (d, _) => ((ColorCanvas)d).UpdateOriginalColorBrush()));
        /// <summary>The colour before this edit (a <see cref="ColorPicker"/>'s colour when it opened); its swatch, when set, sets it back.</summary>
        public Color? OriginalColor
        {
            get => (Color?)GetValue(OriginalColorProperty);
            set => SetValue(OriginalColorProperty, value);
        }

        public static readonly DependencyProperty UsingAlphaChannelProperty = DependencyProperty.Register(nameof(UsingAlphaChannel), typeof(bool),
            typeof(ColorCanvas), new FrameworkPropertyMetadata(true, (d, _) => ((ColorCanvas)d).OnUsingAlphaChannelChanged()));
        public bool UsingAlphaChannel
        {
            get => (bool)GetValue(UsingAlphaChannelProperty);
            set => SetValue(UsingAlphaChannelProperty, value);
        }

        /// <summary>What the canvas edits. Set by each usage for the value it's bound to.</summary>
        public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(ColorPickerKind), typeof(ColorCanvas),
            new FrameworkPropertyMetadata(ColorPickerKind.Byte, (d, _) => ((ColorCanvas)d).OnColorInterpretationChanged()));
        public ColorPickerKind Kind
        {
            get => (ColorPickerKind)GetValue(KindProperty);
            set => SetValue(KindProperty, value);
        }

        /// <summary>HdrFloat only: show and edit the linear colour in sRGB (on), or show and edit its raw linear values as they are (off).</summary>
        public static readonly DependencyProperty UseSrgbPreviewProperty = DependencyProperty.Register(nameof(UseSrgbPreview), typeof(bool), typeof(ColorCanvas),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorCanvas)d).OnColorInterpretationChanged()));
        public bool UseSrgbPreview
        {
            get => (bool)GetValue(UseSrgbPreviewProperty);
            set => SetValue(UseSrgbPreviewProperty, value);
        }

        /// <summary>Whether the channel sliders are RGB (bytes, or floats for HdrFloat) or HSV.</summary>
        public static readonly DependencyProperty InputModeProperty = DependencyProperty.Register(nameof(InputMode), typeof(ColorInputMode), typeof(ColorCanvas),
            new FrameworkPropertyMetadata(ColorInputMode.Rgb));
        public ColorInputMode InputMode
        {
            get => (ColorInputMode)GetValue(InputModeProperty);
            set => SetValue(InputModeProperty, value);
        }

        public static readonly DependencyProperty ShowEyedropperProperty = DependencyProperty.Register(nameof(ShowEyedropper), typeof(bool), typeof(ColorCanvas),
            new FrameworkPropertyMetadata(true));
        public bool ShowEyedropper
        {
            get => (bool)GetValue(ShowEyedropperProperty);
            set => SetValue(ShowEyedropperProperty, value);
        }

        #endregion

        #region Channels

        public static readonly DependencyProperty RProperty = RegisterByteChannel(nameof(R), 0);
        public byte R { get => (byte)GetValue(RProperty); set => SetValue(RProperty, value); }
        public static readonly DependencyProperty GProperty = RegisterByteChannel(nameof(G), 0);
        public byte G { get => (byte)GetValue(GProperty); set => SetValue(GProperty, value); }
        public static readonly DependencyProperty BProperty = RegisterByteChannel(nameof(B), 0);
        public byte B { get => (byte)GetValue(BProperty); set => SetValue(BProperty, value); }
        public static readonly DependencyProperty AProperty = RegisterByteChannel(nameof(A), 255);
        public byte A { get => (byte)GetValue(AProperty); set => SetValue(AProperty, value); }

        private static DependencyProperty RegisterByteChannel(string name, byte defaultValue) => DependencyProperty.Register(name, typeof(byte),
            typeof(ColorCanvas), new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, _) => ((ColorCanvas)d).OnByteChannelChanged()));

        //the linear channels of an HdrFloat colour: unbounded, alpha included; a value that isn't finite is refused, keeping the channel as it was
        public static readonly DependencyProperty ScRProperty = RegisterFloatChannel(nameof(ScR), 0f);
        public float ScR { get => (float)GetValue(ScRProperty); set => SetValue(ScRProperty, value); }
        public static readonly DependencyProperty ScGProperty = RegisterFloatChannel(nameof(ScG), 0f);
        public float ScG { get => (float)GetValue(ScGProperty); set => SetValue(ScGProperty, value); }
        public static readonly DependencyProperty ScBProperty = RegisterFloatChannel(nameof(ScB), 0f);
        public float ScB { get => (float)GetValue(ScBProperty); set => SetValue(ScBProperty, value); }
        public static readonly DependencyProperty ScAProperty = RegisterFloatChannel(nameof(ScA), 1f);
        public float ScA { get => (float)GetValue(ScAProperty); set => SetValue(ScAProperty, value); }

        private static DependencyProperty RegisterFloatChannel(string name, float defaultValue) => DependencyProperty.Register(name, typeof(float),
            typeof(ColorCanvas), new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, _) => ((ColorCanvas)d).OnFloatChannelChanged(), (_, value) => float.IsFinite((float)value) ? value : DependencyProperty.UnsetValue));

        public static readonly DependencyProperty HueProperty = RegisterHsv(nameof(Hue), 0);
        /// <summary>The hue in degrees, [0, 360].</summary>
        public double Hue { get => (double)GetValue(HueProperty); set => SetValue(HueProperty, value); }
        public static readonly DependencyProperty SaturationProperty = RegisterHsv(nameof(Saturation), 0);
        /// <summary>The saturation in percent, [0, 100].</summary>
        public double Saturation { get => (double)GetValue(SaturationProperty); set => SetValue(SaturationProperty, value); }
        public static readonly DependencyProperty ValueProperty = RegisterHsv(nameof(Value), 100);
        /// <summary>The value (brightness) in percent, [0, 100].</summary>
        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

        private static DependencyProperty RegisterHsv(string name, double defaultValue) => DependencyProperty.Register(name, typeof(double),
            typeof(ColorCanvas), new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((ColorCanvas)d).OnHsvPropertyChanged(e.Property, (double)e.NewValue)));

        /// <summary>
        /// HdrFloat only: the colour's brightness in stops. Changing it scales the colour by 2 to the change, keeping its hue, and any negative channels, as
        /// they were.
        /// </summary>
        public static readonly DependencyProperty ExposureProperty = DependencyProperty.Register(nameof(Exposure), typeof(double), typeof(ColorCanvas),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((ColorCanvas)d).OnExposureChanged((double)e.OldValue, (double)e.NewValue),
                (_, value) => double.IsFinite((double)value) ? value : DependencyProperty.UnsetValue));
        public double Exposure
        {
            get => (double)GetValue(ExposureProperty);
            set => SetValue(ExposureProperty, value);
        }

        public static readonly DependencyProperty HexadecimalStringProperty = DependencyProperty.Register(nameof(HexadecimalString), typeof(string),
            typeof(ColorCanvas), new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((ColorCanvas)d).OnHexadecimalStringChanged((string)e.NewValue)));
        /// <summary>
        /// The colour code box: #AARRGGBB (#RRGGBB without the alpha channel) for Byte, sc#a, r, g, b (sc#r, g, b) for HdrFloat. Anything
        /// <see cref="ColorUtilities.TryParseColor"/> reads is accepted.
        /// </summary>
        public string HexadecimalString
        {
            get => (string)GetValue(HexadecimalStringProperty);
            set => SetValue(HexadecimalStringProperty, value);
        }

        #endregion

        #region Read-only previews

        private static readonly DependencyPropertyKey HueColorPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HueColor), typeof(Color),
            typeof(ColorCanvas), new FrameworkPropertyMetadata(Colors.Red));
        public static readonly DependencyProperty HueColorProperty = HueColorPropertyKey.DependencyProperty;
        /// <summary>The fully saturated colour of the current hue, which the shading square is drawn from.</summary>
        public Color HueColor => (Color)GetValue(HueColorProperty);

        private static readonly DependencyPropertyKey IsCurrentColorHdrPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsCurrentColorHdr), typeof(bool),
            typeof(ColorCanvas), new FrameworkPropertyMetadata(false));
        public static readonly DependencyProperty IsCurrentColorHdrProperty = IsCurrentColorHdrPropertyKey.DependencyProperty;
        /// <summary>Whether an HdrFloat colour has a channel outside [0, 1].</summary>
        public bool IsCurrentColorHdr => (bool)GetValue(IsCurrentColorHdrProperty);

        private static readonly DependencyPropertyKey PreviewColorBrushPropertyKey = RegisterReadOnlyBrush(nameof(PreviewColorBrush), Brushes.Transparent);
        public static readonly DependencyProperty PreviewColorBrushProperty = PreviewColorBrushPropertyKey.DependencyProperty;
        /// <summary>The selected colour as its swatch shows it (see <see cref="ColorUtilities.ToPreviewColor"/>).</summary>
        public Brush PreviewColorBrush => (Brush)GetValue(PreviewColorBrushProperty);

        private static readonly DependencyPropertyKey TonemappedColorBrushPropertyKey = RegisterReadOnlyBrush(nameof(TonemappedColorBrush), null);
        public static readonly DependencyProperty TonemappedColorBrushProperty = TonemappedColorBrushPropertyKey.DependencyProperty;
        /// <summary>
        /// HdrFloat only: the selected colour through <see cref="ColorUtilities.HdrTonemapper"/>, as the viewport shows a lit scene colour. Null without a
        /// tonemapper.
        /// </summary>
        public Brush TonemappedColorBrush => (Brush)GetValue(TonemappedColorBrushProperty);

        private static readonly DependencyPropertyKey OriginalColorBrushPropertyKey = RegisterReadOnlyBrush(nameof(OriginalColorBrush), Brushes.Transparent);
        public static readonly DependencyProperty OriginalColorBrushProperty = OriginalColorBrushPropertyKey.DependencyProperty;
        public Brush OriginalColorBrush => (Brush)GetValue(OriginalColorBrushProperty);

        //the channel sliders' gradients, from the colour as it's shown
        private static readonly DependencyPropertyKey RSliderBrushPropertyKey = RegisterReadOnlyBrush(nameof(RSliderBrush), Brushes.Red);
        public static readonly DependencyProperty RSliderBrushProperty = RSliderBrushPropertyKey.DependencyProperty;
        public Brush RSliderBrush => (Brush)GetValue(RSliderBrushProperty);

        private static readonly DependencyPropertyKey GSliderBrushPropertyKey = RegisterReadOnlyBrush(nameof(GSliderBrush), Brushes.Lime);
        public static readonly DependencyProperty GSliderBrushProperty = GSliderBrushPropertyKey.DependencyProperty;
        public Brush GSliderBrush => (Brush)GetValue(GSliderBrushProperty);

        private static readonly DependencyPropertyKey BSliderBrushPropertyKey = RegisterReadOnlyBrush(nameof(BSliderBrush), Brushes.Blue);
        public static readonly DependencyProperty BSliderBrushProperty = BSliderBrushPropertyKey.DependencyProperty;
        public Brush BSliderBrush => (Brush)GetValue(BSliderBrushProperty);

        private static readonly DependencyPropertyKey ASliderBrushPropertyKey = RegisterReadOnlyBrush(nameof(ASliderBrush), Brushes.White);
        public static readonly DependencyProperty ASliderBrushProperty = ASliderBrushPropertyKey.DependencyProperty;
        public Brush ASliderBrush => (Brush)GetValue(ASliderBrushProperty);

        private static readonly DependencyPropertyKey HSliderBrushPropertyKey = RegisterReadOnlyBrush(nameof(HSliderBrush), null);
        public static readonly DependencyProperty HSliderBrushProperty = HSliderBrushPropertyKey.DependencyProperty;
        public Brush HSliderBrush => (Brush)GetValue(HSliderBrushProperty);

        private static readonly DependencyPropertyKey SSliderBrushPropertyKey = RegisterReadOnlyBrush(nameof(SSliderBrush), Brushes.White);
        public static readonly DependencyProperty SSliderBrushProperty = SSliderBrushPropertyKey.DependencyProperty;
        public Brush SSliderBrush => (Brush)GetValue(SSliderBrushProperty);

        private static readonly DependencyPropertyKey VSliderBrushPropertyKey = RegisterReadOnlyBrush(nameof(VSliderBrush), Brushes.White);
        public static readonly DependencyProperty VSliderBrushProperty = VSliderBrushPropertyKey.DependencyProperty;
        public Brush VSliderBrush => (Brush)GetValue(VSliderBrushProperty);

        private static DependencyPropertyKey RegisterReadOnlyBrush(string name, Brush defaultValue) =>
            DependencyProperty.RegisterReadOnly(name, typeof(Brush), typeof(ColorCanvas), new FrameworkPropertyMetadata(defaultValue));

        #endregion

        #region Events

        public static readonly RoutedEvent SelectedColorChangedEvent = EventManager.RegisterRoutedEvent(nameof(SelectedColorChanged), RoutingStrategy.Bubble,
            typeof(RoutedPropertyChangedEventHandler<Color?>), typeof(ColorCanvas));
        public event RoutedPropertyChangedEventHandler<Color?> SelectedColorChanged
        {
            add => AddHandler(SelectedColorChangedEvent, value);
            remove => RemoveHandler(SelectedColorChangedEvent, value);
        }

        /// <summary>
        /// The eyedropper button was clicked. The <see cref="ColorPicker"/> the canvas is in handles it, picking with its drop-down closed; when nothing
        /// handles it, the canvas picks by itself.
        /// </summary>
        public static readonly RoutedEvent EyedropperRequestedEvent = EventManager.RegisterRoutedEvent(nameof(EyedropperRequested), RoutingStrategy.Bubble,
            typeof(RoutedEventHandler), typeof(ColorCanvas));
        public event RoutedEventHandler EyedropperRequested
        {
            add => AddHandler(EyedropperRequestedEvent, value);
            remove => RemoveHandler(EyedropperRequestedEvent, value);
        }

        #endregion

        #region Template

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            UnhookTemplateParts();

            _shading = GetTemplateChild(PART_ColorShadingCanvas) as FrameworkElement;
            _shadeSelector = GetTemplateChild(PART_ColorShadeSelector) as FrameworkElement;
            _spectrum = GetTemplateChild(PART_SpectrumBar) as FrameworkElement;
            _spectrumMarker = GetTemplateChild(PART_SpectrumMarker) as FrameworkElement;
            _hexadecimalTextBox = GetTemplateChild(PART_HexadecimalTextBox) as TextBox;
            _originalSwatchButton = GetTemplateChild(PART_OriginalSwatchButton) as ButtonBase;
            _eyedropperButton = GetTemplateChild(PART_EyedropperButton) as ButtonBase;
            _copyButton = GetTemplateChild(PART_CopyButton) as ButtonBase;
            _pasteButton = GetTemplateChild(PART_PasteButton) as ButtonBase;
            _scRSlider = GetTemplateChild(PART_ScRSlider) as RangeBase;
            _scGSlider = GetTemplateChild(PART_ScGSlider) as RangeBase;
            _scBSlider = GetTemplateChild(PART_ScBSlider) as RangeBase;
            _scASlider = GetTemplateChild(PART_ScASlider) as RangeBase;
            _exposureSlider = GetTemplateChild(PART_ExposureSlider) as RangeBase;
            _evButtons = new[] { PART_EvMinus2Button, PART_EvMinus1Button, PART_EvResetButton, PART_EvPlus1Button, PART_EvPlus2Button }
                .Select(part => GetTemplateChild(part) as ButtonBase).ToArray();
            _wheelSliders = WheelSliderParts.Select(part => GetTemplateChild(part) as RangeBase).Where(slider => slider != null).ToArray();

            if (_shading != null)
            {
                _shading.MouseLeftButtonDown += Shading_MouseLeftButtonDown;
                _shading.MouseMove += Shading_MouseMove;
                _shading.MouseLeftButtonUp += Part_MouseLeftButtonUp;
                _shading.LostMouseCapture += Shading_LostMouseCapture;
                _shading.KeyDown += Shading_KeyDown;
                _shading.SizeChanged += Part_SizeChanged;
            }
            if (_spectrum != null)
            {
                _spectrum.MouseLeftButtonDown += Spectrum_MouseLeftButtonDown;
                _spectrum.MouseMove += Spectrum_MouseMove;
                _spectrum.MouseLeftButtonUp += Part_MouseLeftButtonUp;
                _spectrum.MouseWheel += Spectrum_MouseWheel;
                _spectrum.SizeChanged += Part_SizeChanged;
            }
            if (_originalSwatchButton != null) _originalSwatchButton.Click += OriginalSwatchButton_Click;
            if (_eyedropperButton != null) _eyedropperButton.Click += EyedropperButton_Click;
            if (_copyButton != null) _copyButton.Click += CopyButton_Click;
            if (_pasteButton != null) _pasteButton.Click += PasteButton_Click;
            foreach (RangeBase slider in new[] { _scRSlider, _scGSlider, _scBSlider, _scASlider })
            {
                if (slider == null) continue;
                slider.ValueChanged += FloatSlider_ValueChanged;
                slider.PreviewMouseWheel += Slider_PreviewMouseWheel;
            }
            if (_exposureSlider != null)
            {
                _exposureSlider.ValueChanged += ExposureSlider_ValueChanged;
                _exposureSlider.PreviewMouseWheel += Slider_PreviewMouseWheel;
            }
            foreach (ButtonBase button in _evButtons)
            {
                if (button != null) button.Click += EvButton_Click;
            }
            foreach (RangeBase slider in _wheelSliders)
            {
                slider.PreviewMouseWheel += Slider_PreviewMouseWheel;
            }

            UpdateFromColor(SelectedColor, updateHsvFromColor: true);
            UpdateOriginalColorBrush();
        }

        private void UnhookTemplateParts()
        {
            if (_shading != null)
            {
                _shading.MouseLeftButtonDown -= Shading_MouseLeftButtonDown;
                _shading.MouseMove -= Shading_MouseMove;
                _shading.MouseLeftButtonUp -= Part_MouseLeftButtonUp;
                _shading.LostMouseCapture -= Shading_LostMouseCapture;
                _shading.KeyDown -= Shading_KeyDown;
                _shading.SizeChanged -= Part_SizeChanged;
            }
            if (_spectrum != null)
            {
                _spectrum.MouseLeftButtonDown -= Spectrum_MouseLeftButtonDown;
                _spectrum.MouseMove -= Spectrum_MouseMove;
                _spectrum.MouseLeftButtonUp -= Part_MouseLeftButtonUp;
                _spectrum.MouseWheel -= Spectrum_MouseWheel;
                _spectrum.SizeChanged -= Part_SizeChanged;
            }
            if (_originalSwatchButton != null) _originalSwatchButton.Click -= OriginalSwatchButton_Click;
            if (_eyedropperButton != null) _eyedropperButton.Click -= EyedropperButton_Click;
            if (_copyButton != null) _copyButton.Click -= CopyButton_Click;
            if (_pasteButton != null) _pasteButton.Click -= PasteButton_Click;
            foreach (RangeBase slider in new[] { _scRSlider, _scGSlider, _scBSlider, _scASlider })
            {
                if (slider == null) continue;
                slider.ValueChanged -= FloatSlider_ValueChanged;
                slider.PreviewMouseWheel -= Slider_PreviewMouseWheel;
            }
            if (_exposureSlider != null)
            {
                _exposureSlider.ValueChanged -= ExposureSlider_ValueChanged;
                _exposureSlider.PreviewMouseWheel -= Slider_PreviewMouseWheel;
            }
            foreach (ButtonBase button in _evButtons)
            {
                if (button != null) button.Click -= EvButton_Click;
            }
            foreach (RangeBase slider in _wheelSliders)
            {
                slider.PreviewMouseWheel -= Slider_PreviewMouseWheel;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            //Enter sets the colour from the code box, as leaving it does (the key is left unhandled, so a picker's drop-down still closes on it)
            if (e.Key == Key.Enter && _hexadecimalTextBox != null && ReferenceEquals(e.OriginalSource, _hexadecimalTextBox))
            {
                BindingOperations.GetBindingExpression(_hexadecimalTextBox, TextBox.TextProperty)?.UpdateSource();
            }
        }

        #endregion

        #region Mouse and keyboard

        private void Part_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateMarkers();

        private void Part_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => ((FrameworkElement)sender).ReleaseMouseCapture();

        private void Shading_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _shading.Focus();
            Point p = e.GetPosition(_shading);
            _dragStart = p;
            _lastDragPoint = p;
            _axisLock = AxisLock.None;
            _shading.CaptureMouse();
            PickShade(p);
            e.Handled = true;
        }

        //Shift: fine, at a fifth of the pointer's movement. Ctrl: held to the axis it has moved furthest along
        private void Shading_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_shading.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;

            Point raw = e.GetPosition(_shading);
            Point effective = raw;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                double w = Math.Max(1.0, _shading.ActualWidth);
                double h = Math.Max(1.0, _shading.ActualHeight);
                effective = new Point(_saturation * w + (raw.X - _lastDragPoint.X) * 0.2, (1 - _value) * h + (raw.Y - _lastDragPoint.Y) * 0.2);
            }
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                double dx = Math.Abs(raw.X - _dragStart.X);
                double dy = Math.Abs(raw.Y - _dragStart.Y);
                if (_axisLock == AxisLock.None && (dx > 4 || dy > 4))
                {
                    _axisLock = dx >= dy ? AxisLock.Horizontal : AxisLock.Vertical;
                }
                if (_axisLock == AxisLock.Horizontal) effective.Y = _dragStart.Y;
                else if (_axisLock == AxisLock.Vertical) effective.X = _dragStart.X;
            }
            else
            {
                _axisLock = AxisLock.None;
            }
            _lastDragPoint = raw;
            PickShade(effective);
        }

        private void Shading_LostMouseCapture(object sender, MouseEventArgs e) => _axisLock = AxisLock.None;

        //arrows nudge saturation (left/right) and value (up/down); Shift finer
        private void Shading_KeyDown(object sender, KeyEventArgs e)
        {
            double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.005 : 0.025;
            switch (e.Key)
            {
                case Key.Left: _saturation = Math.Clamp(_saturation - step, 0, 1); break;
                case Key.Right: _saturation = Math.Clamp(_saturation + step, 0, 1); break;
                case Key.Up: _value = Math.Clamp(_value + step, 0, 1); break;
                case Key.Down: _value = Math.Clamp(_value - step, 0, 1); break;
                default: return;
            }
            SetColorFromHsv();
            e.Handled = true;
        }

        private void PickShade(Point point)
        {
            _saturation = _shading.ActualWidth > 0 ? Math.Clamp(point.X / _shading.ActualWidth, 0, 1) : 0;
            _value = _shading.ActualHeight > 0 ? 1 - Math.Clamp(point.Y / _shading.ActualHeight, 0, 1) : 1;
            SetColorFromHsv();
        }

        private void Spectrum_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _spectrum.CaptureMouse();
            PickHue(e.GetPosition(_spectrum));
            e.Handled = true;
        }

        private void Spectrum_MouseMove(object sender, MouseEventArgs e)
        {
            if (_spectrum.IsMouseCaptured)
            {
                PickHue(e.GetPosition(_spectrum));
            }
        }

        private void PickHue(Point point)
        {
            double y = _spectrum.ActualHeight > 0 ? Math.Clamp(point.Y / _spectrum.ActualHeight, 0, 1) : 0;
            _hue = y * 360;
            if (_hue >= 360) _hue = 0;
            SetColorFromHsv();
        }

        //the wheel nudges the hue: 5 degrees, a fifth of that with Shift, 5 times it with Ctrl
        private void Spectrum_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            double step = 5 * WheelStepFactor();
            _hue = ((_hue + (e.Delta > 0 ? -step : step)) % 360 + 360) % 360;
            SetColorFromHsv();
            e.Handled = true;
        }

        private static double WheelStepFactor() =>
            Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.2 : Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 5.0 : 1.0;

        private void Slider_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not RangeBase { IsEnabled: true } slider) return;
            double step = (slider.SmallChange > 0 ? slider.SmallChange : (slider.Maximum - slider.Minimum) / 100.0) * WheelStepFactor();
            slider.Value = Math.Clamp(slider.Value + (e.Delta > 0 ? step : -step), slider.Minimum, slider.Maximum);
            e.Handled = true;
        }

        private void FloatSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressSliderSync || _syncing) return;
            float value = (float)e.NewValue;
            if (ReferenceEquals(sender, _scRSlider)) ScR = value;
            else if (ReferenceEquals(sender, _scGSlider)) ScG = value;
            else if (ReferenceEquals(sender, _scBSlider)) ScB = value;
            else if (ReferenceEquals(sender, _scASlider)) ScA = value;
        }

        private void ExposureSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressSliderSync || _syncing) return;
            Exposure = Math.Round(e.NewValue, 3);
        }

        private void EvButton_Click(object sender, RoutedEventArgs e)
        {
            int index = Array.IndexOf(_evButtons, sender);
            Exposure = index switch
            {
                0 => Math.Round(Exposure - 2.0, 3),
                1 => Math.Round(Exposure - 1.0, 3),
                3 => Math.Round(Exposure + 1.0, 3),
                4 => Math.Round(Exposure + 2.0, 3),
                _ => 0.0
            };
            e.Handled = true;
        }

        private void OriginalSwatchButton_Click(object sender, RoutedEventArgs e)
        {
            if (OriginalColor.HasValue)
            {
                SelectedColor = OriginalColor;
            }
            e.Handled = true;
        }

        private void EyedropperButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            var request = new RoutedEventArgs(EyedropperRequestedEvent, this);
            RaiseEvent(request);
            if (request.Handled || _isStandalonePicking) return;

            //not in a picker: pick with the canvas where it is, and put the colour back if picking is cancelled
            Color? beforePick = SelectedColor;
            _isStandalonePicking = true;
            ScreenColorPicker.StartPicking(ApplyPickedScreenColor,
                picked =>
                {
                    try
                    {
                        ApplyPickedScreenColor(picked);
                    }
                    finally
                    {
                        _isStandalonePicking = false;
                    }
                },
                () =>
                {
                    try
                    {
                        SelectedColor = beforePick;
                    }
                    finally
                    {
                        _isStandalonePicking = false;
                    }
                });
        }

        /// <summary>
        /// Sets the colour to a colour picked from the screen, keeping the current alpha. The colour shows as the pixel did: for HdrFloat, it's the pixel's
        /// linear colour, or with <see cref="UseSrgbPreview"/> off, its values unconverted.
        /// </summary>
        internal void ApplyPickedScreenColor(Color picked)
        {
            Color? current = SelectedColor;
            if (Kind == ColorPickerKind.HdrFloat)
            {
                float alpha = UsingAlphaChannel && current.HasValue ? current.Value.ScA : 1f;
                SelectedColor = UseSrgbPreview
                    ? Color.FromScRgb(alpha, picked.ScR, picked.ScG, picked.ScB)
                    : Color.FromScRgb(alpha, picked.R / 255f, picked.G / 255f, picked.B / 255f);
            }
            else
            {
                byte alpha = UsingAlphaChannel && current.HasValue ? current.Value.A : (byte)255;
                SelectedColor = Color.FromArgb(alpha, picked.R, picked.G, picked.B);
            }
        }

        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (SelectedColor is not { } color) return;
            try
            {
                Clipboard.SetText(ColorUtilities.FormatColorCode(color, Kind, UsingAlphaChannel));
            }
            catch (ExternalException)
            {
                //another process has the clipboard open; nothing is copied
            }
        }

        private void PasteButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            string text;
            try
            {
                if (!Clipboard.ContainsText()) return;
                text = Clipboard.GetText();
            }
            catch (ExternalException)
            {
                //another process has the clipboard open; nothing is pasted
                return;
            }
            if (ColorUtilities.TryParseColor(text, Kind, UsingAlphaChannel, out Color parsed))
            {
                SelectedColor = parsed;
            }
        }

        #endregion

        #region Colour updates

        private void OnSelectedColorChanged(Color? oldValue, Color? newValue)
        {
            UpdateFromColor(newValue, updateHsvFromColor: !_isInternalColorUpdate);
            RaiseEvent(new RoutedPropertyChangedEventArgs<Color?>(oldValue, newValue, SelectedColorChangedEvent));
        }

        //Kind and UseSrgbPreview don't change the colour, only how it's shown and decomposed
        private void OnColorInterpretationChanged()
        {
            UpdateFromColor(SelectedColor, updateHsvFromColor: true);
            UpdateOriginalColorBrush();
        }

        private void OnUsingAlphaChannelChanged()
        {
            //a Byte colour loses its alpha when the channel is turned off, as it always has here; an HdrFloat colour only does when it's next edited
            if (!UsingAlphaChannel && Kind == ColorPickerKind.Byte && SelectedColor is { A: not 255 } color)
            {
                color.A = 255;
                SelectedColor = color;
            }
            else
            {
                UpdateFromColor(SelectedColor, updateHsvFromColor: false);
            }
        }

        private void OnByteChannelChanged()
        {
            if (_syncing) return;
            SelectedColor = ColorUtilities.ToKind(Color.FromArgb(UsingAlphaChannel ? A : (byte)255, R, G, B), Kind, UsingAlphaChannel);
        }

        private void OnFloatChannelChanged()
        {
            if (_syncing) return;
            SelectedColor = ColorUtilities.ToKind(Color.FromScRgb(UsingAlphaChannel ? ScA : 1f, ScR, ScG, ScB), Kind, UsingAlphaChannel);
        }

        //only the edited one is read back: the others show rounded values, which would round the colour's
        private void OnHsvPropertyChanged(DependencyProperty property, double value)
        {
            if (_syncing) return;
            if (property == HueProperty) _hue = Math.Clamp(value, 0, 360);
            else if (property == SaturationProperty) _saturation = Math.Clamp(value / 100, 0, 1);
            else _value = Math.Clamp(value / 100, 0, 1);
            SetColorFromHsv();
        }

        private void OnExposureChanged(double oldValue, double newValue)
        {
            if (_syncing) return;
            //by the change, as Exposure shows the exposure kept here rounded
            double delta = newValue - oldValue;
            _exposure += delta;
            //a Byte colour has no exposure, and there's no colour to scale without one
            if (Kind != ColorPickerKind.HdrFloat || SelectedColor is not { } color)
            {
                SyncExposureSlider();
                return;
            }

            float scale = (float)Math.Pow(2.0, delta);
            Color scaled = Color.FromScRgb(color.ScA, color.ScR * scale, color.ScG * scale, color.ScB * scale);
            if (!float.IsFinite(scaled.ScR) || !float.IsFinite(scaled.ScG) || !float.IsFinite(scaled.ScB))
            {
                //too bright for a float: refused
                _exposure -= delta;
                _syncing = true;
                try
                {
                    SetCurrentValue(ExposureProperty, oldValue);
                }
                finally
                {
                    _syncing = false;
                }
                SyncExposureSlider();
                return;
            }

            SetColorInternal(scaled);
        }

        /// <summary>Sets the colour from the hue, saturation, value and exposure kept here, keeping them as they are.</summary>
        private void SetColorFromHsv()
        {
            float alpha = !UsingAlphaChannel ? 1f
                : Kind == ColorPickerKind.Byte ? (SelectedColor?.A ?? A) / 255f
                : SelectedColor?.ScA ?? ScA;
            SetColorInternal(ColorUtilities.ComposeColor(_hue, _saturation, _value, _exposure, alpha, Kind, UseSrgbPreview));
        }

        private void SetColorInternal(Color color)
        {
            _isInternalColorUpdate = true;
            try
            {
                SelectedColor = color;
            }
            finally
            {
                _isInternalColorUpdate = false;
            }
            //the colour may round to the one it was, which changes nothing: the markers still follow the HSV kept here
            UpdateHsvDisplay();
            UpdateMarkers();
        }

        /// <summary>Writes the channels, code and previews from the colour, and with <paramref name="updateHsvFromColor"/> the HSV kept here too.</summary>
        private void UpdateFromColor(Color? color, bool updateHsvFromColor)
        {
            bool wasSyncing = _syncing;
            _syncing = true;
            try
            {
                if (color is { } c)
                {
                    A = c.A;
                    R = c.R;
                    G = c.G;
                    B = c.B;
                    ScA = c.ScA;
                    ScR = c.ScR;
                    ScG = c.ScG;
                    ScB = c.ScB;

                    if (updateHsvFromColor)
                    {
                        var (h, s, v, ev, hasHue, hasSaturation) = ColorUtilities.DecomposeColor(c, Kind, UseSrgbPreview);
                        //a gray has no hue (and black no saturation): keep the ones the user had
                        if (hasHue) _hue = h;
                        if (hasSaturation) _saturation = s;
                        _value = v;
                        _exposure = ev;
                    }
                    HexadecimalString = ColorUtilities.FormatColorCode(c, Kind, UsingAlphaChannel);
                    SetValue(IsCurrentColorHdrPropertyKey, Kind == ColorPickerKind.HdrFloat && ColorUtilities.IsHdrColor(c));
                }
                else
                {
                    HexadecimalString = string.Empty;
                    SetValue(IsCurrentColorHdrPropertyKey, false);
                }
            }
            finally
            {
                _syncing = wasSyncing;
            }
            UpdateHsvDisplay();
            SyncFloatSliders();
            UpdateMarkers();
            UpdatePreviewBrushes();
        }

        private void UpdateHsvDisplay()
        {
            bool wasSyncing = _syncing;
            _syncing = true;
            try
            {
                Hue = Math.Round(_hue, 1);
                Saturation = Math.Round(_saturation * 100, 1);
                Value = Math.Round(_value * 100, 1);
                Exposure = Math.Round(_exposure, 3);
                SetValue(HueColorPropertyKey, ColorUtilities.ConvertHsvToRgb(_hue, 1, 1));
            }
            finally
            {
                _syncing = wasSyncing;
            }
            SyncExposureSlider();
            UpdateHsvSliderBrushes();
        }

        private void OnHexadecimalStringChanged(string text)
        {
            if (_syncing || string.IsNullOrWhiteSpace(text)) return;
            if (ColorUtilities.TryParseColor(text, Kind, UsingAlphaChannel, out Color parsed) && !Nullable.Equals(SelectedColor, parsed))
            {
                SelectedColor = parsed;
                return;
            }
            //not a colour, or the colour it already is: show the colour's code again
            Dispatcher.BeginInvoke(() => UpdateFromColor(SelectedColor, updateHsvFromColor: false));
        }

        /// <summary>
        /// Puts the float sliders at the channels' values, over ranges of whole numbers, from [0, 1] up, that hold the colour channels, and alpha. The ranges
        /// are kept as they are while a slider is dragged, so its thumb stays under the pointer.
        /// </summary>
        private void SyncFloatSliders()
        {
            _suppressSliderSync = true;
            try
            {
                double min = _scRSlider?.Minimum ?? 0, max = _scRSlider?.Maximum ?? 1;
                double alphaMin = _scASlider?.Minimum ?? 0, alphaMax = _scASlider?.Maximum ?? 1;
                if (!_isDraggingSlider)
                {
                    max = Math.Max(1.0, Math.Ceiling(Math.Max(ScR, Math.Max(ScG, ScB))));
                    min = Math.Min(0.0, Math.Floor(Math.Min(ScR, Math.Min(ScG, ScB))));
                    alphaMax = Math.Max(1.0, Math.Ceiling(ScA));
                    alphaMin = Math.Min(0.0, Math.Floor(ScA));
                }
                SyncSlider(_scRSlider, ScR, min, max);
                SyncSlider(_scGSlider, ScG, min, max);
                SyncSlider(_scBSlider, ScB, min, max);
                SyncSlider(_scASlider, ScA, alphaMin, alphaMax);
            }
            finally
            {
                _suppressSliderSync = false;
            }
        }

        private void SyncExposureSlider()
        {
            if (_exposureSlider == null) return;
            _suppressSliderSync = true;
            try
            {
                SyncSlider(_exposureSlider, _exposure, Math.Min(-4.0, Math.Floor(_exposure)), Math.Max(8.0, Math.Ceiling(_exposure)));
            }
            finally
            {
                _suppressSliderSync = false;
            }
        }

        private static void SyncSlider(RangeBase slider, double value, double min, double max)
        {
            if (slider == null) return;
            if (slider.Minimum != min) slider.Minimum = min;
            if (slider.Maximum != max) slider.Maximum = max;
            slider.Value = Math.Clamp(value, min, max);
        }

        private void UpdateMarkers()
        {
            if (_shading != null && _shadeSelector != null)
            {
                Canvas.SetLeft(_shadeSelector, _saturation * _shading.ActualWidth - _shadeSelector.Width / 2);
                Canvas.SetTop(_shadeSelector, (1 - _value) * _shading.ActualHeight - _shadeSelector.Height / 2);
            }
            if (_spectrum != null && _spectrumMarker != null)
            {
                Canvas.SetTop(_spectrumMarker, _hue / 360 * _spectrum.ActualHeight - _spectrumMarker.ActualHeight / 2);
            }
        }

        private void UpdatePreviewBrushes()
        {
            if (SelectedColor is not { } c)
            {
                SetValue(PreviewColorBrushPropertyKey, Brushes.Transparent);
                SetValue(TonemappedColorBrushPropertyKey, null);
                return;
            }

            Color display = ColorUtilities.ToPreviewColor(c, Kind, UseSrgbPreview);
            SetValue(PreviewColorBrushPropertyKey, FrozenBrush(display));
            SetValue(TonemappedColorBrushPropertyKey, Kind == ColorPickerKind.HdrFloat && ColorUtilities.HdrTonemapper is { } tonemap
                ? FrozenBrush(tonemap(c))
                : null);

            byte r = display.R, g = display.G, b = display.B;
            SetValue(RSliderBrushPropertyKey, HorizontalGradient(Color.FromRgb(0, g, b), Color.FromRgb(255, g, b)));
            SetValue(GSliderBrushPropertyKey, HorizontalGradient(Color.FromRgb(r, 0, b), Color.FromRgb(r, 255, b)));
            SetValue(BSliderBrushPropertyKey, HorizontalGradient(Color.FromRgb(r, g, 0), Color.FromRgb(r, g, 255)));
            SetValue(ASliderBrushPropertyKey, HorizontalGradient(Color.FromArgb(0, r, g, b), Color.FromArgb(255, r, g, b)));
        }

        private void UpdateHsvSliderBrushes()
        {
            SetValue(SSliderBrushPropertyKey, HorizontalGradient(ColorUtilities.ConvertHsvToRgb(_hue, 0, _value), ColorUtilities.ConvertHsvToRgb(_hue, 1, _value)));
            SetValue(VSliderBrushPropertyKey, HorizontalGradient(Colors.Black, ColorUtilities.ConvertHsvToRgb(_hue, _saturation, 1)));
        }

        private void UpdateOriginalColorBrush()
        {
            SetValue(OriginalColorBrushPropertyKey, OriginalColor is { } original
                ? FrozenBrush(ColorUtilities.ToPreviewColor(original, Kind, UseSrgbPreview))
                : Brushes.Transparent);
        }

        private static SolidColorBrush FrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static LinearGradientBrush HorizontalGradient(Color start, Color end)
        {
            var brush = new LinearGradientBrush(start, end, new Point(0, 0.5), new Point(1, 0.5))
            {
                ColorInterpolationMode = ColorInterpolationMode.SRgbLinearInterpolation
            };
            brush.Freeze();
            return brush;
        }

        #endregion

        internal static void ColorToHsv(Color color, out double hue, out double saturation, out double value) =>
            (hue, saturation, value) = ColorUtilities.ConvertRgbToHsv(color.R, color.G, color.B);
    }

    /// <summary>
    /// A colour swatch button whose drop-down has a <see cref="ColorCanvas"/> with pinned and recent colours, and a palette of standard and named colours.
    /// Set <see cref="Kind"/> to what the bound colour is (see <see cref="ColorCanvas"/>).
    /// </summary>
    [TemplatePart(Name = PART_Popup, Type = typeof(Popup))]
    [TemplatePart(Name = PART_ColorCanvas, Type = typeof(ColorCanvas))]
    [TemplatePart(Name = PART_PinnedColors, Type = typeof(ItemsControl))]
    [TemplatePart(Name = PART_InlineRecentColors, Type = typeof(ItemsControl))]
    [TemplatePart(Name = PART_PinColorButton, Type = typeof(ButtonBase))]
    public class ColorPicker : Control
    {
        public const string PART_Popup = "PART_Popup";
        public const string PART_ColorCanvas = "PART_ColorCanvas";
        public const string PART_PinnedColors = "PART_PinnedColors";
        public const string PART_InlineRecentColors = "PART_InlineRecentColors";
        public const string PART_PinColorButton = "PART_PinColorButton";

        private const int MaxRecentColorsCount = 12;
        private const int MaxPinnedColorsCount = 12;

        // The recent (when UseSharedRecentColors) and pinned colours the pickers of each kind share, indexed by kind: an HdrFloat picker's colours would be
        // clamped when picked in a Byte one. Per thread, as a collection can only change on the thread whose pickers show it.
        [ThreadStatic]
        private static ObservableCollection<ColorItem>[] t_sharedRecentColors;
        [ThreadStatic]
        private static ObservableCollection<ColorItem>[] t_sharedPinnedColors;

        private static ObservableCollection<ColorItem> SharedRecentColors(ColorPickerKind kind) => SharedSwatches(ref t_sharedRecentColors, kind);
        private static ObservableCollection<ColorItem> SharedPinnedColors(ColorPickerKind kind) => SharedSwatches(ref t_sharedPinnedColors, kind);

        private static ObservableCollection<ColorItem> SharedSwatches(ref ObservableCollection<ColorItem>[] byKind, ColorPickerKind kind)
        {
            byKind ??= [new ObservableCollection<ColorItem>(), new ObservableCollection<ColorItem>()];
            return byKind[(int)kind];
        }

        private ItemsControl _pinnedColors;
        private ItemsControl _inlineRecentColors;
        private ButtonBase _pinColorButton;
        private Color? _initialColor;
        private bool _isEyedropperActive;

        static ColorPicker()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(ColorPicker), new FrameworkPropertyMetadata(typeof(ColorPicker)));
        }

        public ColorPicker()
        {
            AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(PaletteButton_Click));
            AddHandler(ColorCanvas.EyedropperRequestedEvent, new RoutedEventHandler(ColorCanvas_EyedropperRequested));
            SetCurrentValue(RecentColorsProperty, UseSharedRecentColors ? SharedRecentColors(Kind) : new ObservableCollection<ColorItem>());
            SetCurrentValue(PinnedColorsProperty, SharedPinnedColors(Kind));
        }

        /// <summary>The ten colours the toolkit's picker offered first.</summary>
        public static IReadOnlyList<ColorItem> StandardColors { get; } =
        [
            new(Colors.Transparent, "Transparent"), new(Colors.White, "White"), new(Colors.Gray, "Gray"), new(Colors.Black, "Black"),
            new(Colors.Red, "Red"), new(Colors.Green, "Green"), new(Colors.Blue, "Blue"), new(Colors.Yellow, "Yellow"), new(Colors.Orange, "Orange"),
            new(Colors.Purple, "Purple")
        ];

        /// <summary>The named WPF colours, ordered by hue then brightness so the palette reads as bands.</summary>
        public static IReadOnlyList<ColorItem> AvailableColors { get; } = typeof(Colors).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Select(p => new ColorItem((Color)p.GetValue(null)!, p.Name))
            .Where(item => item.Color.A == 255)
            .GroupBy(item => item.Color)
            .Select(group => group.First())
            .OrderBy(item => PaletteKey(item.Color))
            .ToList();

        private static (int, double, double) PaletteKey(Color color)
        {
            ColorCanvas.ColorToHsv(color, out double h, out double s, out double v);
            //grays first, then colours by hue band
            return s < 0.1 ? (0, -v, 0) : (1 + (int)(h / 30), s, -v);
        }

        #region Colour

        public static readonly DependencyProperty SelectedColorProperty = DependencyProperty.Register(nameof(SelectedColor), typeof(Color?), typeof(ColorPicker),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((ColorPicker)d).OnSelectedColorChanged((Color?)e.OldValue, (Color?)e.NewValue)));
        public Color? SelectedColor
        {
            get => (Color?)GetValue(SelectedColorProperty);
            set => SetValue(SelectedColorProperty, value);
        }

        private static readonly DependencyPropertyKey SelectedColorTextPropertyKey = DependencyProperty.RegisterReadOnly(nameof(SelectedColorText),
            typeof(string), typeof(ColorPicker), new FrameworkPropertyMetadata(string.Empty));
        public static readonly DependencyProperty SelectedColorTextProperty = SelectedColorTextPropertyKey.DependencyProperty;
        /// <summary>A Byte colour's name, or its code when it has none; an HdrFloat colour's code (see <see cref="ColorUtilities.FormatColorCode"/>).</summary>
        public string SelectedColorText => (string)GetValue(SelectedColorTextProperty);

        private static readonly DependencyPropertyKey InitialColorPropertyKey = DependencyProperty.RegisterReadOnly(nameof(InitialColor), typeof(Color?),
            typeof(ColorPicker), new FrameworkPropertyMetadata(null));
        public static readonly DependencyProperty InitialColorProperty = InitialColorPropertyKey.DependencyProperty;
        /// <summary>The colour when the drop-down was opened, which Escape puts back.</summary>
        public Color? InitialColor => (Color?)GetValue(InitialColorProperty);

        public static readonly DependencyProperty UsingAlphaChannelProperty = DependencyProperty.Register(nameof(UsingAlphaChannel), typeof(bool),
            typeof(ColorPicker), new FrameworkPropertyMetadata(true, (d, _) => ((ColorPicker)d).OnColorInterpretationChanged()));
        public bool UsingAlphaChannel
        {
            get => (bool)GetValue(UsingAlphaChannelProperty);
            set => SetValue(UsingAlphaChannelProperty, value);
        }

        /// <summary>What the picker edits. Set by each usage for the value it's bound to.</summary>
        public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(ColorPickerKind), typeof(ColorPicker),
            new FrameworkPropertyMetadata(ColorPickerKind.Byte, OnKindChanged));
        public ColorPickerKind Kind
        {
            get => (ColorPickerKind)GetValue(KindProperty);
            set => SetValue(KindProperty, value);
        }

        /// <summary>HdrFloat only: show and edit the linear colour in sRGB (on), or show and edit its raw linear values as they are (off).</summary>
        public static readonly DependencyProperty UseSrgbPreviewProperty = DependencyProperty.Register(nameof(UseSrgbPreview), typeof(bool), typeof(ColorPicker),
            new FrameworkPropertyMetadata(true, (d, _) => ((ColorPicker)d).OnColorInterpretationChanged()));
        public bool UseSrgbPreview
        {
            get => (bool)GetValue(UseSrgbPreviewProperty);
            set => SetValue(UseSrgbPreviewProperty, value);
        }

        private static readonly DependencyPropertyKey IsCurrentColorHdrPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsCurrentColorHdr), typeof(bool),
            typeof(ColorPicker), new FrameworkPropertyMetadata(false));
        public static readonly DependencyProperty IsCurrentColorHdrProperty = IsCurrentColorHdrPropertyKey.DependencyProperty;
        /// <summary>Whether an HdrFloat colour has a channel outside [0, 1].</summary>
        public bool IsCurrentColorHdr => (bool)GetValue(IsCurrentColorHdrProperty);

        private static readonly DependencyPropertyKey PreviewColorBrushPropertyKey = DependencyProperty.RegisterReadOnly(nameof(PreviewColorBrush), typeof(Brush),
            typeof(ColorPicker), new FrameworkPropertyMetadata(Brushes.Transparent));
        public static readonly DependencyProperty PreviewColorBrushProperty = PreviewColorBrushPropertyKey.DependencyProperty;
        /// <summary>The selected colour as its swatch shows it (see <see cref="ColorUtilities.ToPreviewColor"/>).</summary>
        public Brush PreviewColorBrush => (Brush)GetValue(PreviewColorBrushProperty);

        private static readonly DependencyPropertyKey OpaquePreviewColorBrushPropertyKey = DependencyProperty.RegisterReadOnly(nameof(OpaquePreviewColorBrush), typeof(Brush),
            typeof(ColorPicker), new FrameworkPropertyMetadata(Brushes.Transparent));
        public static readonly DependencyProperty OpaquePreviewColorBrushProperty = OpaquePreviewColorBrushPropertyKey.DependencyProperty;
        /// <summary><see cref="PreviewColorBrush"/> with alpha forced opaque so low/zero-alpha colours stay identifiable.</summary>
        public Brush OpaquePreviewColorBrush => (Brush)GetValue(OpaquePreviewColorBrushProperty);

        #endregion

        #region Drop-down

        public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(ColorPicker),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((ColorPicker)d).OnIsOpenChanged((bool)e.NewValue)));
        public bool IsOpen
        {
            get => (bool)GetValue(IsOpenProperty);
            set => SetValue(IsOpenProperty, value);
        }

        /// <summary>Which page of the drop-down is shown: the canvas (the default) or the palette.</summary>
        public static readonly DependencyProperty ColorModeProperty = DependencyProperty.Register(nameof(ColorMode), typeof(ColorMode), typeof(ColorPicker),
            new FrameworkPropertyMetadata(ColorMode.ColorCanvas, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
        public ColorMode ColorMode
        {
            get => (ColorMode)GetValue(ColorModeProperty);
            set => SetValue(ColorModeProperty, value);
        }

        public static readonly DependencyProperty MaxDropDownWidthProperty = DependencyProperty.Register(nameof(MaxDropDownWidth), typeof(double),
            typeof(ColorPicker), new FrameworkPropertyMetadata(300.0));
        /// <summary>The drop-down's width.</summary>
        public double MaxDropDownWidth
        {
            get => (double)GetValue(MaxDropDownWidthProperty);
            set => SetValue(MaxDropDownWidthProperty, value);
        }

        public static readonly DependencyProperty ShowStandardColorsProperty = RegisterFlag(nameof(ShowStandardColors), true);
        public bool ShowStandardColors
        {
            get => (bool)GetValue(ShowStandardColorsProperty);
            set => SetValue(ShowStandardColorsProperty, value);
        }

        public static readonly DependencyProperty ShowAvailableColorsProperty = RegisterFlag(nameof(ShowAvailableColors), true);
        public bool ShowAvailableColors
        {
            get => (bool)GetValue(ShowAvailableColorsProperty);
            set => SetValue(ShowAvailableColorsProperty, value);
        }

        public static readonly DependencyProperty ShowRecentColorsProperty = RegisterFlag(nameof(ShowRecentColors), true);
        public bool ShowRecentColors
        {
            get => (bool)GetValue(ShowRecentColorsProperty);
            set => SetValue(ShowRecentColorsProperty, value);
        }

        public static readonly DependencyProperty ShowPinnedColorsProperty = RegisterFlag(nameof(ShowPinnedColors), true);
        public bool ShowPinnedColors
        {
            get => (bool)GetValue(ShowPinnedColorsProperty);
            set => SetValue(ShowPinnedColorsProperty, value);
        }

        public static readonly DependencyProperty ShowEyedropperProperty = RegisterFlag(nameof(ShowEyedropper), true);
        public bool ShowEyedropper
        {
            get => (bool)GetValue(ShowEyedropperProperty);
            set => SetValue(ShowEyedropperProperty, value);
        }

        public static readonly DependencyProperty ShowTabHeadersProperty = RegisterFlag(nameof(ShowTabHeaders), true);
        /// <summary>Whether the drop-down's page tabs are shown; without them, <see cref="ColorMode"/> alone says which page shows.</summary>
        public bool ShowTabHeaders
        {
            get => (bool)GetValue(ShowTabHeadersProperty);
            set => SetValue(ShowTabHeadersProperty, value);
        }

        public static readonly DependencyProperty ShowDropDownButtonProperty = RegisterFlag(nameof(ShowDropDownButton), true);
        public bool ShowDropDownButton
        {
            get => (bool)GetValue(ShowDropDownButtonProperty);
            set => SetValue(ShowDropDownButtonProperty, value);
        }

        public static readonly DependencyProperty DisplayColorAndNameProperty = RegisterFlag(nameof(DisplayColorAndName), false);
        public bool DisplayColorAndName
        {
            get => (bool)GetValue(DisplayColorAndNameProperty);
            set => SetValue(DisplayColorAndNameProperty, value);
        }

        public static readonly DependencyProperty DisplayColorTooltipProperty = RegisterFlag(nameof(DisplayColorTooltip), true);
        /// <summary>Whether the swatches show their names as tooltips.</summary>
        public bool DisplayColorTooltip
        {
            get => (bool)GetValue(DisplayColorTooltipProperty);
            set => SetValue(DisplayColorTooltipProperty, value);
        }

        private static DependencyProperty RegisterFlag(string name, bool defaultValue) =>
            DependencyProperty.Register(name, typeof(bool), typeof(ColorPicker), new FrameworkPropertyMetadata(defaultValue));

        public static readonly DependencyProperty AdvancedTabHeaderProperty = RegisterText(nameof(AdvancedTabHeader), "Picker");
        public string AdvancedTabHeader
        {
            get => (string)GetValue(AdvancedTabHeaderProperty);
            set => SetValue(AdvancedTabHeaderProperty, value);
        }

        public static readonly DependencyProperty StandardTabHeaderProperty = RegisterText(nameof(StandardTabHeader), "Palette");
        public string StandardTabHeader
        {
            get => (string)GetValue(StandardTabHeaderProperty);
            set => SetValue(StandardTabHeaderProperty, value);
        }

        public static readonly DependencyProperty StandardColorsHeaderProperty = RegisterText(nameof(StandardColorsHeader), "Standard colors");
        public string StandardColorsHeader
        {
            get => (string)GetValue(StandardColorsHeaderProperty);
            set => SetValue(StandardColorsHeaderProperty, value);
        }

        public static readonly DependencyProperty AvailableColorsHeaderProperty = RegisterText(nameof(AvailableColorsHeader), "Available colors");
        public string AvailableColorsHeader
        {
            get => (string)GetValue(AvailableColorsHeaderProperty);
            set => SetValue(AvailableColorsHeaderProperty, value);
        }

        public static readonly DependencyProperty RecentColorsHeaderProperty = RegisterText(nameof(RecentColorsHeader), "Recent");
        public string RecentColorsHeader
        {
            get => (string)GetValue(RecentColorsHeaderProperty);
            set => SetValue(RecentColorsHeaderProperty, value);
        }

        private static DependencyProperty RegisterText(string name, string defaultValue) =>
            DependencyProperty.Register(name, typeof(string), typeof(ColorPicker), new FrameworkPropertyMetadata(defaultValue));

        #endregion

        #region Recent and pinned colours

        public static readonly DependencyProperty RecentColorsProperty = DependencyProperty.Register(nameof(RecentColors),
            typeof(ObservableCollection<ColorItem>), typeof(ColorPicker), new FrameworkPropertyMetadata(null));
        /// <summary>The colours last picked, most recent first; shared by every picker of the same kind unless <see cref="UseSharedRecentColors"/> is off.</summary>
        public ObservableCollection<ColorItem> RecentColors
        {
            get => (ObservableCollection<ColorItem>)GetValue(RecentColorsProperty);
            set => SetValue(RecentColorsProperty, value);
        }

        public static readonly DependencyProperty UseSharedRecentColorsProperty = DependencyProperty.Register(nameof(UseSharedRecentColors), typeof(bool),
            typeof(ColorPicker), new FrameworkPropertyMetadata(true, (d, e) =>
            {
                var picker = (ColorPicker)d;
                picker.SetCurrentValue(RecentColorsProperty, (bool)e.NewValue ? SharedRecentColors(picker.Kind) : new ObservableCollection<ColorItem>());
            }));
        public bool UseSharedRecentColors
        {
            get => (bool)GetValue(UseSharedRecentColorsProperty);
            set => SetValue(UseSharedRecentColorsProperty, value);
        }

        public static readonly DependencyProperty PinnedColorsProperty = DependencyProperty.Register(nameof(PinnedColors),
            typeof(ObservableCollection<ColorItem>), typeof(ColorPicker), new FrameworkPropertyMetadata(null));
        /// <summary>The colours pinned with the drop-down's pin button (right-click one to unpin it); shared by every picker of the same kind.</summary>
        public ObservableCollection<ColorItem> PinnedColors
        {
            get => (ObservableCollection<ColorItem>)GetValue(PinnedColorsProperty);
            set => SetValue(PinnedColorsProperty, value);
        }

        #endregion

        #region Events

        public static readonly RoutedEvent SelectedColorChangedEvent = EventManager.RegisterRoutedEvent(nameof(SelectedColorChanged), RoutingStrategy.Bubble,
            typeof(RoutedPropertyChangedEventHandler<Color?>), typeof(ColorPicker));
        public event RoutedPropertyChangedEventHandler<Color?> SelectedColorChanged
        {
            add => AddHandler(SelectedColorChangedEvent, value);
            remove => RemoveHandler(SelectedColorChangedEvent, value);
        }

        /// <summary>The drop-down was opened. Not raised again when it reopens after the eyedropper has picked, which is the same edit.</summary>
        public static readonly RoutedEvent OpenedEvent = EventManager.RegisterRoutedEvent(nameof(Opened), RoutingStrategy.Bubble, typeof(RoutedEventHandler),
            typeof(ColorPicker));
        public event RoutedEventHandler Opened
        {
            add => AddHandler(OpenedEvent, value);
            remove => RemoveHandler(OpenedEvent, value);
        }

        /// <summary>The drop-down was closed. Not raised when the eyedropper closes it to pick.</summary>
        public static readonly RoutedEvent ClosedEvent = EventManager.RegisterRoutedEvent(nameof(Closed), RoutingStrategy.Bubble, typeof(RoutedEventHandler),
            typeof(ColorPicker));
        public event RoutedEventHandler Closed
        {
            add => AddHandler(ClosedEvent, value);
            remove => RemoveHandler(ClosedEvent, value);
        }

        #endregion

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (_pinnedColors != null) _pinnedColors.PreviewMouseRightButtonUp -= PinnedColors_PreviewMouseRightButtonUp;
            if (_pinColorButton != null) _pinColorButton.Click -= PinColorButton_Click;

            _pinnedColors = GetTemplateChild(PART_PinnedColors) as ItemsControl;
            _inlineRecentColors = GetTemplateChild(PART_InlineRecentColors) as ItemsControl;
            _pinColorButton = GetTemplateChild(PART_PinColorButton) as ButtonBase;

            if (_pinnedColors != null) _pinnedColors.PreviewMouseRightButtonUp += PinnedColors_PreviewMouseRightButtonUp;
            if (_pinColorButton != null) _pinColorButton.Click += PinColorButton_Click;
            UpdateColorText();
        }

        private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var picker = (ColorPicker)d;
            //the shared swatches the picker shows are its kind's
            var oldKind = (ColorPickerKind)e.OldValue;
            var newKind = (ColorPickerKind)e.NewValue;
            if (ReferenceEquals(picker.RecentColors, SharedRecentColors(oldKind))) picker.SetCurrentValue(RecentColorsProperty, SharedRecentColors(newKind));
            if (ReferenceEquals(picker.PinnedColors, SharedPinnedColors(oldKind))) picker.SetCurrentValue(PinnedColorsProperty, SharedPinnedColors(newKind));
            picker.OnColorInterpretationChanged();
        }

        private void OnColorInterpretationChanged() => UpdateColorText();

        private void OnSelectedColorChanged(Color? oldValue, Color? newValue)
        {
            UpdateColorText();
            RaiseEvent(new RoutedPropertyChangedEventArgs<Color?>(oldValue, newValue, SelectedColorChangedEvent));
        }

        private void UpdateColorText()
        {
            Color? color = SelectedColor;
            SetValue(SelectedColorTextPropertyKey, color is { } c ? FormatColorText(c) : string.Empty);
            SetValue(IsCurrentColorHdrPropertyKey, color is { } hdr && Kind == ColorPickerKind.HdrFloat && ColorUtilities.IsHdrColor(hdr));
            Brush preview = Brushes.Transparent;
            Brush opaquePreview = Brushes.Transparent;
            if (color is { } p)
            {
                Color previewColor = ColorUtilities.ToPreviewColor(p, Kind, UseSrgbPreview);
                var brush = new SolidColorBrush(previewColor);
                brush.Freeze();
                preview = brush;

                previewColor.A = 255;
                var opaqueBrush = new SolidColorBrush(previewColor);
                opaqueBrush.Freeze();
                opaquePreview = opaqueBrush;
            }
            SetValue(PreviewColorBrushPropertyKey, preview);
            SetValue(OpaquePreviewColorBrushPropertyKey, opaquePreview);
        }

        //a Byte picker names a named colour; otherwise it's the kind's code, whatever made the colour
        private string FormatColorText(Color color)
        {
            if (Kind == ColorPickerKind.Byte && StandardColors.Concat(AvailableColors).FirstOrDefault(item => item.Color == color) is { } named)
            {
                return named.Name;
            }
            return ColorUtilities.FormatColorCode(color, Kind, UsingAlphaChannel);
        }

        private void OnIsOpenChanged(bool isOpen)
        {
            //the eyedropper closes the drop-down while picking and reopens it after, all within the one edit
            if (_isEyedropperActive) return;

            if (isOpen)
            {
                _initialColor = SelectedColor;
                SetValue(InitialColorPropertyKey, SelectedColor);
            }
            else if (SelectedColor is { } color && !Nullable.Equals(SelectedColor, _initialColor))
            {
                RecordRecentColor(color);
            }
            RaiseEvent(new RoutedEventArgs(isOpen ? OpenedEvent : ClosedEvent, this));
        }

        //a swatch is a Button whose Tag is its colour. A palette swatch closes the drop-down; a pinned or recent one beside the canvas doesn't
        private void PaletteButton_Click(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is not Button { Tag: Color color } button || !IsOpen) return;

            SelectedColor = ColorUtilities.ToKind(color, Kind, UsingAlphaChannel);
            e.Handled = true;
            if (IsWithin(button, _pinnedColors) || IsWithin(button, _inlineRecentColors)) return;

            if (SelectedColor is { } picked) RecordRecentColor(picked);
            SetCurrentValue(IsOpenProperty, false);
        }

        private static bool IsWithin(DependencyObject element, DependencyObject ancestor)
        {
            if (ancestor == null) return false;
            for (DependencyObject d = element; d != null; d = VisualTreeHelper.GetParent(d))
            {
                if (ReferenceEquals(d, ancestor)) return true;
            }
            return false;
        }

        private void PinColorButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (SelectedColor is not { } color || PinnedColors == null || PinnedColors.Any(item => item.Color == color)) return;

            PinnedColors.Insert(0, new ColorItem(color, FormatColorText(color)));
            while (PinnedColors.Count > MaxPinnedColorsCount)
            {
                PinnedColors.RemoveAt(PinnedColors.Count - 1);
            }
        }

        private void PinnedColors_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (PinnedColors == null) return;
            for (var d = e.OriginalSource as DependencyObject; d != null && !ReferenceEquals(d, _pinnedColors); d = VisualTreeHelper.GetParent(d))
            {
                if (d is FrameworkElement { DataContext: ColorItem item } && PinnedColors.Contains(item))
                {
                    PinnedColors.Remove(item);
                    e.Handled = true;
                    return;
                }
            }
        }

        private void RecordRecentColor(Color color)
        {
            if (RecentColors == null) return;
            for (int i = RecentColors.Count - 1; i >= 0; i--)
            {
                if (RecentColors[i].Color == color)
                {
                    if (i == 0) return;
                    RecentColors.RemoveAt(i);
                }
            }
            RecentColors.Insert(0, new ColorItem(color, FormatColorText(color)));
            while (RecentColors.Count > MaxRecentColorsCount)
            {
                RecentColors.RemoveAt(RecentColors.Count - 1);
            }
        }

        /// <summary>
        /// Picks from the screen with the drop-down closed so it doesn't hide what's under it, then reopens it. Closing and reopening it doesn't end the
        /// edit: <see cref="Opened"/> and <see cref="Closed"/> aren't raised, and the original colour, and what Escape puts back, stay what they were when
        /// it opened.
        /// </summary>
        private void ColorCanvas_EyedropperRequested(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is not ColorCanvas canvas) return;
            e.Handled = true;
            if (_isEyedropperActive) return;

            Color? beforePick = SelectedColor;
            _isEyedropperActive = true;
            SetCurrentValue(IsOpenProperty, false);

            //picking ends even when setting the colour throws (a SelectedColorChanged handler can): otherwise the picker would stay picking, and never open,
            //close or pick again
            ScreenColorPicker.StartPicking(canvas.ApplyPickedScreenColor,
                picked =>
                {
                    try
                    {
                        canvas.ApplyPickedScreenColor(picked);
                    }
                    finally
                    {
                        EndEyedropper();
                    }
                },
                () =>
                {
                    try
                    {
                        SelectedColor = beforePick;
                    }
                    finally
                    {
                        EndEyedropper();
                    }
                });
        }

        private void EndEyedropper()
        {
            SetCurrentValue(IsOpenProperty, true);
            _isEyedropperActive = false;
        }

        //F4 or Alt+Up/Down opens or closes the drop-down; Enter closes it, and Escape closes it putting back the colour it opened with
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled) return;

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool toggleKey = key == Key.F4 && Keyboard.Modifiers == ModifierKeys.None
                             || key is Key.Up or Key.Down && Keyboard.Modifiers == ModifierKeys.Alt;
            if (!IsOpen)
            {
                if (toggleKey)
                {
                    SetCurrentValue(IsOpenProperty, true);
                    e.Handled = true;
                }
                return;
            }
            if (toggleKey || key == Key.Enter)
            {
                SetCurrentValue(IsOpenProperty, false);
                e.Handled = true;
            }
            else if (key == Key.Escape)
            {
                SelectedColor = _initialColor;
                SetCurrentValue(IsOpenProperty, false);
                e.Handled = true;
            }
        }
    }

    /// <summary>Converts a <see cref="Color"/> (or null, as transparent) to a frozen brush.</summary>
    [ValueConversion(typeof(Color?), typeof(SolidColorBrush))]
    public sealed class ColorToSolidBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var brush = new SolidColorBrush(value is Color color ? color : Colors.Transparent);
            brush.Freeze();
            return brush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is SolidColorBrush brush ? brush.Color : Binding.DoNothing;
    }

    /// <summary>
    /// A swatch's brush, showing its colour as the picker showing it would show the colour once picked (see <see cref="ColorUtilities.ToPreviewColor"/>).
    /// Values: the colour, and the picker's <see cref="ColorPicker.Kind"/> and <see cref="ColorPicker.UseSrgbPreview"/> (Byte and on when missing).
    /// </summary>
    public sealed class ColorPreviewBrushConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length == 0 || values[0] is not Color color) return Brushes.Transparent;
            ColorPickerKind kind = values.Length > 1 && values[1] is ColorPickerKind k ? k : ColorPickerKind.Byte;
            bool useSrgbPreview = values.Length <= 2 || values[2] is not bool srgb || srgb;
            var brush = new SolidColorBrush(ColorUtilities.ToPreviewColor(ColorUtilities.ToKind(color, kind, usingAlphaChannel: true), kind, useSrgbPreview));
            brush.Freeze();
            return brush;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>
    /// Whether an enum value is the parameter (an {x:Static} value of the same enum), for a RadioButton's IsChecked or a TabItem's IsSelected. Checking or
    /// selecting sets the value to the parameter.
    /// </summary>
    public sealed class EnumEqualityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Equals(value, parameter);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is true ? parameter : Binding.DoNothing;
    }
}
