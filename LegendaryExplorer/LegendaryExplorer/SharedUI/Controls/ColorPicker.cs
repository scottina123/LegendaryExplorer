using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace LegendaryExplorer.SharedUI.Controls
{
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
    /// Edits a colour with a saturation/value square, a hue bar, R/G/B/A fields and a hex box. Hue is kept while the colour is a gray, so dragging
    /// through black or white and back does not lose it.
    /// </summary>
    [TemplatePart(Name = PART_ColorShadingCanvas, Type = typeof(FrameworkElement))]
    [TemplatePart(Name = PART_ColorShadeSelector, Type = typeof(FrameworkElement))]
    [TemplatePart(Name = PART_SpectrumBar, Type = typeof(FrameworkElement))]
    [TemplatePart(Name = PART_SpectrumMarker, Type = typeof(FrameworkElement))]
    public class ColorCanvas : Control
    {
        public const string PART_ColorShadingCanvas = "PART_ColorShadingCanvas";
        public const string PART_ColorShadeSelector = "PART_ColorShadeSelector";
        public const string PART_SpectrumBar = "PART_SpectrumBar";
        public const string PART_SpectrumMarker = "PART_SpectrumMarker";

        private FrameworkElement _shading;
        private FrameworkElement _shadeSelector;
        private FrameworkElement _spectrum;
        private FrameworkElement _spectrumMarker;
        private double _hue, _saturation, _value;
        private bool _syncing;

        static ColorCanvas()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(ColorCanvas), new FrameworkPropertyMetadata(typeof(ColorCanvas)));
        }

        public static readonly DependencyProperty SelectedColorProperty = DependencyProperty.Register(nameof(SelectedColor), typeof(Color?), typeof(ColorCanvas),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((ColorCanvas)d).OnSelectedColorChanged((Color?)e.OldValue, (Color?)e.NewValue)));
        public Color? SelectedColor
        {
            get => (Color?)GetValue(SelectedColorProperty);
            set => SetValue(SelectedColorProperty, value);
        }

        public static readonly DependencyProperty UsingAlphaChannelProperty = DependencyProperty.Register(nameof(UsingAlphaChannel), typeof(bool),
            typeof(ColorCanvas), new FrameworkPropertyMetadata(true, (d, _) => ((ColorCanvas)d).OnUsingAlphaChannelChanged()));
        public bool UsingAlphaChannel
        {
            get => (bool)GetValue(UsingAlphaChannelProperty);
            set => SetValue(UsingAlphaChannelProperty, value);
        }

        public static readonly DependencyProperty RProperty = RegisterChannel(nameof(R));
        public byte R { get => (byte)GetValue(RProperty); set => SetValue(RProperty, value); }
        public static readonly DependencyProperty GProperty = RegisterChannel(nameof(G));
        public byte G { get => (byte)GetValue(GProperty); set => SetValue(GProperty, value); }
        public static readonly DependencyProperty BProperty = RegisterChannel(nameof(B));
        public byte B { get => (byte)GetValue(BProperty); set => SetValue(BProperty, value); }
        public static readonly DependencyProperty AProperty = RegisterChannel(nameof(A), 255);
        public byte A { get => (byte)GetValue(AProperty); set => SetValue(AProperty, value); }

        private static DependencyProperty RegisterChannel(string name, byte defaultValue = 0) => DependencyProperty.Register(name, typeof(byte),
            typeof(ColorCanvas), new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, _) => ((ColorCanvas)d).OnChannelChanged()));

        public static readonly DependencyProperty HexadecimalStringProperty = DependencyProperty.Register(nameof(HexadecimalString), typeof(string),
            typeof(ColorCanvas), new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((ColorCanvas)d).OnHexadecimalStringChanged((string)e.NewValue)));
        /// <summary>#AARRGGBB (or #RRGGBB without the alpha channel); a colour name or any form <see cref="ColorConverter"/> reads is accepted.</summary>
        public string HexadecimalString
        {
            get => (string)GetValue(HexadecimalStringProperty);
            set => SetValue(HexadecimalStringProperty, value);
        }

        private static readonly DependencyPropertyKey HueColorPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HueColor), typeof(Color),
            typeof(ColorCanvas), new FrameworkPropertyMetadata(Colors.Red));
        public static readonly DependencyProperty HueColorProperty = HueColorPropertyKey.DependencyProperty;
        /// <summary>The fully saturated colour of the current hue, which the shading square is drawn from.</summary>
        public Color HueColor => (Color)GetValue(HueColorProperty);

        public static readonly RoutedEvent SelectedColorChangedEvent = EventManager.RegisterRoutedEvent(nameof(SelectedColorChanged), RoutingStrategy.Bubble,
            typeof(RoutedPropertyChangedEventHandler<Color?>), typeof(ColorCanvas));
        public event RoutedPropertyChangedEventHandler<Color?> SelectedColorChanged
        {
            add => AddHandler(SelectedColorChangedEvent, value);
            remove => RemoveHandler(SelectedColorChangedEvent, value);
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            Unhook(_shading);
            Unhook(_spectrum);
            if (_shading != null) _shading.SizeChanged -= Part_SizeChanged;
            if (_spectrum != null) _spectrum.SizeChanged -= Part_SizeChanged;

            _shading = GetTemplateChild(PART_ColorShadingCanvas) as FrameworkElement;
            _shadeSelector = GetTemplateChild(PART_ColorShadeSelector) as FrameworkElement;
            _spectrum = GetTemplateChild(PART_SpectrumBar) as FrameworkElement;
            _spectrumMarker = GetTemplateChild(PART_SpectrumMarker) as FrameworkElement;

            Hook(_shading);
            Hook(_spectrum);
            if (_shading != null) _shading.SizeChanged += Part_SizeChanged;
            if (_spectrum != null) _spectrum.SizeChanged += Part_SizeChanged;
            SyncFromColor(SelectedColor);
        }

        private void Hook(FrameworkElement element)
        {
            if (element == null) return;
            element.MouseLeftButtonDown += Part_MouseLeftButtonDown;
            element.MouseMove += Part_MouseMove;
            element.MouseLeftButtonUp += Part_MouseLeftButtonUp;
        }

        private void Unhook(FrameworkElement element)
        {
            if (element == null) return;
            element.MouseLeftButtonDown -= Part_MouseLeftButtonDown;
            element.MouseMove -= Part_MouseMove;
            element.MouseLeftButtonUp -= Part_MouseLeftButtonUp;
        }

        private void Part_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateMarkers();

        private void Part_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var element = (FrameworkElement)sender;
            element.CaptureMouse();
            PickAt(element, e.GetPosition(element));
            e.Handled = true;
        }

        private void Part_MouseMove(object sender, MouseEventArgs e)
        {
            var element = (FrameworkElement)sender;
            if (element.IsMouseCaptured)
            {
                PickAt(element, e.GetPosition(element));
            }
        }

        private void Part_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            ((FrameworkElement)sender).ReleaseMouseCapture();
        }

        private void PickAt(FrameworkElement element, Point point)
        {
            double x = element.ActualWidth > 0 ? Math.Clamp(point.X / element.ActualWidth, 0, 1) : 0;
            double y = element.ActualHeight > 0 ? Math.Clamp(point.Y / element.ActualHeight, 0, 1) : 0;
            if (ReferenceEquals(element, _shading))
            {
                _saturation = x;
                _value = 1 - y;
            }
            else
            {
                _hue = y * 360;
                if (_hue >= 360) _hue = 0;
                SetValue(HueColorPropertyKey, HsvToColor(_hue, 1, 1, 255));
            }
            Color color = HsvToColor(_hue, _saturation, _value, UsingAlphaChannel ? A : (byte)255);
            _syncing = true;
            try
            {
                //HSV is the source here: keep it as is rather than recomputing it from the rounded RGB
                SelectedColor = color;
                SetChannels(color);
            }
            finally
            {
                _syncing = false;
            }
            UpdateMarkers();
        }

        private void OnSelectedColorChanged(Color? oldValue, Color? newValue)
        {
            if (!_syncing)
            {
                SyncFromColor(newValue);
            }
            RaiseEvent(new RoutedPropertyChangedEventArgs<Color?>(oldValue, newValue, SelectedColorChangedEvent));
        }

        private void SyncFromColor(Color? color)
        {
            bool wasSyncing = _syncing;
            _syncing = true;
            try
            {
                if (color is { } c)
                {
                    SetChannels(c);
                    ColorToHsv(c, out double h, out double s, out double v);
                    //a gray has no hue (and black no saturation): keep the ones the user had
                    if (s > 0 && v > 0) _hue = h;
                    if (v > 0) _saturation = s;
                    _value = v;
                }
                else
                {
                    HexadecimalString = string.Empty;
                }
                SetValue(HueColorPropertyKey, HsvToColor(_hue, 1, 1, 255));
            }
            finally
            {
                _syncing = wasSyncing;
            }
            UpdateMarkers();
        }

        private void SetChannels(Color c)
        {
            R = c.R;
            G = c.G;
            B = c.B;
            A = c.A;
            HexadecimalString = FormatHex(c);
        }

        private string FormatHex(Color c) => UsingAlphaChannel ? $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        private void OnChannelChanged()
        {
            if (_syncing) return;
            SelectedColor = Color.FromArgb(UsingAlphaChannel ? A : (byte)255, R, G, B);
        }

        private void OnHexadecimalStringChanged(string text)
        {
            if (_syncing || string.IsNullOrWhiteSpace(text)) return;
            try
            {
                if (ColorConverter.ConvertFromString(text.Trim()) is Color color)
                {
                    if (!UsingAlphaChannel) color.A = 255;
                    SelectedColor = color;
                    return;
                }
            }
            catch (FormatException)
            {
            }
            //not a colour: show the current one again
            Dispatcher.BeginInvoke(() => SyncFromColor(SelectedColor));
        }

        private void OnUsingAlphaChannelChanged()
        {
            if (!UsingAlphaChannel && SelectedColor is { A: not 255 } color)
            {
                color.A = 255;
                SelectedColor = color;
            }
            else
            {
                SyncFromColor(SelectedColor);
            }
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

        internal static Color HsvToColor(double hue, double saturation, double value, byte alpha)
        {
            double c = value * saturation;
            double hp = (hue % 360) / 60;
            double x = c * (1 - Math.Abs(hp % 2 - 1));
            (double r, double g, double b) = hp switch
            {
                < 1 => (c, x, 0d),
                < 2 => (x, c, 0d),
                < 3 => (0d, c, x),
                < 4 => (0d, x, c),
                < 5 => (x, 0d, c),
                _ => (c, 0d, x)
            };
            double m = value - c;
            return Color.FromArgb(alpha, ToByte(r + m), ToByte(g + m), ToByte(b + m));
        }

        private static byte ToByte(double channel) => (byte)Math.Round(Math.Clamp(channel, 0, 1) * 255);

        internal static void ColorToHsv(Color color, out double hue, out double saturation, out double value)
        {
            double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double delta = max - min;
            value = max;
            saturation = max > 0 ? delta / max : 0;
            if (delta <= 0)
            {
                hue = 0;
                return;
            }
            if (max == r) hue = 60 * ((g - b) / delta % 6);
            else if (max == g) hue = 60 * ((b - r) / delta + 2);
            else hue = 60 * ((r - g) / delta + 4);
            if (hue < 0) hue += 360;
        }
    }

    /// <summary>
    /// A colour swatch button whose drop-down offers a palette of standard and named colours and a <see cref="ColorCanvas"/> for any other colour.
    /// </summary>
    [TemplatePart(Name = PART_Popup, Type = typeof(Popup))]
    public class ColorPicker : Control
    {
        public const string PART_Popup = "PART_Popup";

        static ColorPicker()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(ColorPicker), new FrameworkPropertyMetadata(typeof(ColorPicker)));
        }

        public ColorPicker()
        {
            AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(PaletteButton_Click));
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
        /// <summary>The selected colour's name, or its hex value when it has none.</summary>
        public string SelectedColorText => (string)GetValue(SelectedColorTextProperty);

        public static readonly DependencyProperty UsingAlphaChannelProperty = DependencyProperty.Register(nameof(UsingAlphaChannel), typeof(bool),
            typeof(ColorPicker), new FrameworkPropertyMetadata(true));
        public bool UsingAlphaChannel
        {
            get => (bool)GetValue(UsingAlphaChannelProperty);
            set => SetValue(UsingAlphaChannelProperty, value);
        }

        public static readonly DependencyProperty ShowStandardColorsProperty = DependencyProperty.Register(nameof(ShowStandardColors), typeof(bool),
            typeof(ColorPicker), new FrameworkPropertyMetadata(true));
        public bool ShowStandardColors
        {
            get => (bool)GetValue(ShowStandardColorsProperty);
            set => SetValue(ShowStandardColorsProperty, value);
        }

        public static readonly DependencyProperty ShowAvailableColorsProperty = DependencyProperty.Register(nameof(ShowAvailableColors), typeof(bool),
            typeof(ColorPicker), new FrameworkPropertyMetadata(true));
        public bool ShowAvailableColors
        {
            get => (bool)GetValue(ShowAvailableColorsProperty);
            set => SetValue(ShowAvailableColorsProperty, value);
        }

        public static readonly DependencyProperty ShowDropDownButtonProperty = DependencyProperty.Register(nameof(ShowDropDownButton), typeof(bool),
            typeof(ColorPicker), new FrameworkPropertyMetadata(true));
        public bool ShowDropDownButton
        {
            get => (bool)GetValue(ShowDropDownButtonProperty);
            set => SetValue(ShowDropDownButtonProperty, value);
        }

        public static readonly DependencyProperty DisplayColorAndNameProperty = DependencyProperty.Register(nameof(DisplayColorAndName), typeof(bool),
            typeof(ColorPicker), new FrameworkPropertyMetadata(false));
        public bool DisplayColorAndName
        {
            get => (bool)GetValue(DisplayColorAndNameProperty);
            set => SetValue(DisplayColorAndNameProperty, value);
        }

        public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(ColorPicker),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((ColorPicker)d).OnIsOpenChanged((bool)e.NewValue)));
        public bool IsOpen
        {
            get => (bool)GetValue(IsOpenProperty);
            set => SetValue(IsOpenProperty, value);
        }

        public static readonly RoutedEvent SelectedColorChangedEvent = EventManager.RegisterRoutedEvent(nameof(SelectedColorChanged), RoutingStrategy.Bubble,
            typeof(RoutedPropertyChangedEventHandler<Color?>), typeof(ColorPicker));
        public event RoutedPropertyChangedEventHandler<Color?> SelectedColorChanged
        {
            add => AddHandler(SelectedColorChangedEvent, value);
            remove => RemoveHandler(SelectedColorChangedEvent, value);
        }

        public static readonly RoutedEvent OpenedEvent = EventManager.RegisterRoutedEvent(nameof(Opened), RoutingStrategy.Bubble, typeof(RoutedEventHandler),
            typeof(ColorPicker));
        public event RoutedEventHandler Opened
        {
            add => AddHandler(OpenedEvent, value);
            remove => RemoveHandler(OpenedEvent, value);
        }

        public static readonly RoutedEvent ClosedEvent = EventManager.RegisterRoutedEvent(nameof(Closed), RoutingStrategy.Bubble, typeof(RoutedEventHandler),
            typeof(ColorPicker));
        public event RoutedEventHandler Closed
        {
            add => AddHandler(ClosedEvent, value);
            remove => RemoveHandler(ClosedEvent, value);
        }

        private void OnSelectedColorChanged(Color? oldValue, Color? newValue)
        {
            SetValue(SelectedColorTextPropertyKey, newValue is { } c
                ? StandardColors.Concat(AvailableColors).FirstOrDefault(item => item.Color == c)?.Name ?? $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}"
                : string.Empty);
            RaiseEvent(new RoutedPropertyChangedEventArgs<Color?>(oldValue, newValue, SelectedColorChangedEvent));
        }

        private void OnIsOpenChanged(bool isOpen)
        {
            RaiseEvent(new RoutedEventArgs(isOpen ? OpenedEvent : ClosedEvent, this));
        }

        //a palette swatch is a Button whose Tag is its colour; picking one closes the drop-down
        private void PaletteButton_Click(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is Button { Tag: Color color } && IsOpen)
            {
                SelectedColor = color;
                SetCurrentValue(IsOpenProperty, false);
                e.Handled = true;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!e.Handled && IsOpen && e.Key is Key.Escape or Key.Enter)
            {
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
}
