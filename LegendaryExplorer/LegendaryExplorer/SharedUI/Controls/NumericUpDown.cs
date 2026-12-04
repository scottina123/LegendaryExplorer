using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace LegendaryExplorer.SharedUI.Controls
{
    /// <summary>Which side of a <see cref="NumericUpDownBase"/> the spin buttons sit on.</summary>
    public enum SpinnerLocation
    {
        Left,
        Right
    }

    /// <summary>Non-finite values a floating-point up/down accepts from typed text.</summary>
    [Flags]
    public enum AllowedSpecialValues
    {
        None = 0,
        NaN = 1,
        PositiveInfinity = 2,
        NegativeInfinity = 4,
        AnyInfinity = PositiveInfinity | NegativeInfinity,
        Any = NaN | AnyInfinity
    }

    /// <summary>
    /// The type-independent part of the numeric up/down controls: the text, formatting and spinner layout that the shared template in
    /// Themes/Generic.xaml binds to. The template is a plain <see cref="AutoSelectTextBox"/>, which takes the app's TextBox style, with two
    /// <see cref="RepeatButton"/>s laid inside its border: a numeric field therefore looks exactly like every other text box in each theme.
    /// </summary>
    [TemplatePart(Name = PART_TextBox, Type = typeof(TextBox))]
    [TemplatePart(Name = PART_IncreaseButton, Type = typeof(ButtonBase))]
    [TemplatePart(Name = PART_DecreaseButton, Type = typeof(ButtonBase))]
    public abstract class NumericUpDownBase : Control
    {
        public const string PART_TextBox = "PART_TextBox";
        public const string PART_IncreaseButton = "PART_IncreaseButton";
        public const string PART_DecreaseButton = "PART_DecreaseButton";

        static NumericUpDownBase()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(NumericUpDownBase), new FrameworkPropertyMetadata(typeof(NumericUpDownBase)));
            //Tab goes straight to the text box; focusing the control itself (Focus(), access keys) forwards there too
            KeyboardNavigation.IsTabStopProperty.OverrideMetadata(typeof(NumericUpDownBase), new FrameworkPropertyMetadata(false));
        }

        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(NumericUpDownBase),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((NumericUpDownBase)d).OnTextChanged(),
                null, false, UpdateSourceTrigger.LostFocus));
        public string Text
        {
            get => (string)GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }

        public static readonly DependencyProperty FormatStringProperty = DependencyProperty.Register(nameof(FormatString), typeof(string), typeof(NumericUpDownBase),
            new FrameworkPropertyMetadata(string.Empty, (d, _) => ((NumericUpDownBase)d).OnFormatChanged()));
        /// <summary>A .NET numeric format ("F3", "P2") or a composite format containing {0}.</summary>
        public string FormatString
        {
            get => (string)GetValue(FormatStringProperty);
            set => SetValue(FormatStringProperty, value);
        }

        public static readonly DependencyProperty CultureInfoProperty = DependencyProperty.Register(nameof(CultureInfo), typeof(CultureInfo), typeof(NumericUpDownBase),
            new FrameworkPropertyMetadata(CultureInfo.CurrentCulture, (d, _) => ((NumericUpDownBase)d).OnFormatChanged()));
        public CultureInfo CultureInfo
        {
            get => (CultureInfo)GetValue(CultureInfoProperty);
            set => SetValue(CultureInfoProperty, value);
        }

        public static readonly DependencyProperty ParsingNumberStyleProperty = DependencyProperty.Register(nameof(ParsingNumberStyle), typeof(NumberStyles),
            typeof(NumericUpDownBase), new FrameworkPropertyMetadata(NumberStyles.Any));
        public NumberStyles ParsingNumberStyle
        {
            get => (NumberStyles)GetValue(ParsingNumberStyleProperty);
            set => SetValue(ParsingNumberStyleProperty, value);
        }

        public static readonly DependencyProperty AllowInputSpecialValuesProperty = DependencyProperty.Register(nameof(AllowInputSpecialValues),
            typeof(AllowedSpecialValues), typeof(NumericUpDownBase), new FrameworkPropertyMetadata(AllowedSpecialValues.None));
        /// <summary>For the floating-point up/downs: whether typed NaN or infinities are accepted.</summary>
        public AllowedSpecialValues AllowInputSpecialValues
        {
            get => (AllowedSpecialValues)GetValue(AllowInputSpecialValuesProperty);
            set => SetValue(AllowInputSpecialValuesProperty, value);
        }

        public static readonly DependencyProperty WatermarkProperty = DependencyProperty.Register(nameof(Watermark), typeof(object), typeof(NumericUpDownBase),
            new FrameworkPropertyMetadata(null));
        /// <summary>Shown while the box is empty and unfocused (through <see cref="Controls.Watermark"/> on the text box).</summary>
        public object Watermark
        {
            get => GetValue(WatermarkProperty);
            set => SetValue(WatermarkProperty, value);
        }

        /// <summary>The width the spin buttons take inside the text box.</summary>
        public const double SpinnerWidth = 16;

        private static readonly DependencyPropertyKey TextPaddingPropertyKey = DependencyProperty.RegisterReadOnly(nameof(TextPadding), typeof(Thickness),
            typeof(NumericUpDownBase), new FrameworkPropertyMetadata(new Thickness(2, 1, 2 + SpinnerWidth, 1)));
        public static readonly DependencyProperty TextPaddingProperty = TextPaddingPropertyKey.DependencyProperty;
        /// <summary><see cref="Control.Padding"/> plus room for the spin buttons, which the template overlays inside the text box.</summary>
        public Thickness TextPadding => (Thickness)GetValue(TextPaddingProperty);

        public static readonly DependencyProperty ButtonSpinnerLocationProperty = DependencyProperty.Register(nameof(ButtonSpinnerLocation),
            typeof(SpinnerLocation), typeof(NumericUpDownBase), new FrameworkPropertyMetadata(SpinnerLocation.Right, (d, _) => ((NumericUpDownBase)d).UpdateTextPadding()));
        public SpinnerLocation ButtonSpinnerLocation
        {
            get => (SpinnerLocation)GetValue(ButtonSpinnerLocationProperty);
            set => SetValue(ButtonSpinnerLocationProperty, value);
        }

        public static readonly DependencyProperty ShowButtonSpinnerProperty = DependencyProperty.Register(nameof(ShowButtonSpinner), typeof(bool),
            typeof(NumericUpDownBase), new FrameworkPropertyMetadata(true, (d, _) => ((NumericUpDownBase)d).UpdateTextPadding()));
        public bool ShowButtonSpinner
        {
            get => (bool)GetValue(ShowButtonSpinnerProperty);
            set => SetValue(ShowButtonSpinnerProperty, value);
        }

        public static readonly DependencyProperty AllowSpinProperty = DependencyProperty.Register(nameof(AllowSpin), typeof(bool), typeof(NumericUpDownBase),
            new FrameworkPropertyMetadata(true, (d, _) => ((NumericUpDownBase)d).UpdateSpinState()));
        /// <summary>Whether the buttons, arrow keys and mouse wheel change the value.</summary>
        public bool AllowSpin
        {
            get => (bool)GetValue(AllowSpinProperty);
            set => SetValue(AllowSpinProperty, value);
        }

        public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(nameof(IsReadOnly), typeof(bool), typeof(NumericUpDownBase),
            new FrameworkPropertyMetadata(false, (d, _) => ((NumericUpDownBase)d).UpdateSpinState()));
        public bool IsReadOnly
        {
            get => (bool)GetValue(IsReadOnlyProperty);
            set => SetValue(IsReadOnlyProperty, value);
        }

        public static readonly DependencyProperty TextAlignmentProperty = DependencyProperty.Register(nameof(TextAlignment), typeof(TextAlignment),
            typeof(NumericUpDownBase), new FrameworkPropertyMetadata(TextAlignment.Right));
        public TextAlignment TextAlignment
        {
            get => (TextAlignment)GetValue(TextAlignmentProperty);
            set => SetValue(TextAlignmentProperty, value);
        }

        public static readonly DependencyProperty ClipValueToMinMaxProperty = DependencyProperty.Register(nameof(ClipValueToMinMax), typeof(bool),
            typeof(NumericUpDownBase), new FrameworkPropertyMetadata(false, (d, _) => ((NumericUpDownBase)d).OnRangeChanged()));
        /// <summary>Typed values outside the range are clamped; otherwise they are rejected and the previous value is kept.</summary>
        public bool ClipValueToMinMax
        {
            get => (bool)GetValue(ClipValueToMinMaxProperty);
            set => SetValue(ClipValueToMinMaxProperty, value);
        }

        public static readonly DependencyProperty DisplayDefaultValueOnEmptyTextProperty = DependencyProperty.Register(nameof(DisplayDefaultValueOnEmptyText),
            typeof(bool), typeof(NumericUpDownBase), new FrameworkPropertyMetadata(false, (d, _) => ((NumericUpDownBase)d).OnDefaultValueChanged()));
        /// <summary>When the text is cleared, show the default value instead of leaving the box empty.</summary>
        public bool DisplayDefaultValueOnEmptyText
        {
            get => (bool)GetValue(DisplayDefaultValueOnEmptyTextProperty);
            set => SetValue(DisplayDefaultValueOnEmptyTextProperty, value);
        }

        public static readonly DependencyProperty UpdateValueOnEnterKeyProperty = DependencyProperty.Register(nameof(UpdateValueOnEnterKey), typeof(bool),
            typeof(NumericUpDownBase), new FrameworkPropertyMetadata(false));
        /// <summary>Typed text becomes the value only on Enter or focus loss, rather than as it is typed.</summary>
        public bool UpdateValueOnEnterKey
        {
            get => (bool)GetValue(UpdateValueOnEnterKeyProperty);
            set => SetValue(UpdateValueOnEnterKeyProperty, value);
        }

        private static readonly DependencyPropertyKey CanIncreasePropertyKey = DependencyProperty.RegisterReadOnly(nameof(CanIncrease), typeof(bool),
            typeof(NumericUpDownBase), new FrameworkPropertyMetadata(true));
        public static readonly DependencyProperty CanIncreaseProperty = CanIncreasePropertyKey.DependencyProperty;
        public bool CanIncrease => (bool)GetValue(CanIncreaseProperty);

        private static readonly DependencyPropertyKey CanDecreasePropertyKey = DependencyProperty.RegisterReadOnly(nameof(CanDecrease), typeof(bool),
            typeof(NumericUpDownBase), new FrameworkPropertyMetadata(true));
        public static readonly DependencyProperty CanDecreaseProperty = CanDecreasePropertyKey.DependencyProperty;
        public bool CanDecrease => (bool)GetValue(CanDecreaseProperty);

        public static readonly RoutedEvent ValueChangedEvent = EventManager.RegisterRoutedEvent(nameof(ValueChanged), RoutingStrategy.Bubble,
            typeof(RoutedPropertyChangedEventHandler<object>), typeof(NumericUpDownBase));
        /// <summary>Raised whenever <c>Value</c> changes; the arguments carry the old and new value boxed as the control's nullable number type.</summary>
        public event RoutedPropertyChangedEventHandler<object> ValueChanged
        {
            add => AddHandler(ValueChangedEvent, value);
            remove => RemoveHandler(ValueChangedEvent, value);
        }

        /// <summary>The text box from the template, once applied.</summary>
        public TextBox TextBox { get; private set; }
        private ButtonBase _increaseButton;
        private ButtonBase _decreaseButton;

        protected bool IsTextChangedFromUI;
        private bool _isSyncing;

        protected NumericUpDownBase()
        {
            IsKeyboardFocusWithinChanged += (_, e) =>
            {
                if (!(bool)e.NewValue)
                {
                    CommitInput();
                }
            };
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == PaddingProperty)
            {
                UpdateTextPadding();
            }
        }

        private void UpdateTextPadding()
        {
            Thickness padding = Padding;
            double spinner = ShowButtonSpinner ? SpinnerWidth : 0;
            SetValue(TextPaddingPropertyKey, ButtonSpinnerLocation == SpinnerLocation.Left
                ? new Thickness(padding.Left + spinner, padding.Top, padding.Right, padding.Bottom)
                : new Thickness(padding.Left, padding.Top, padding.Right + spinner, padding.Bottom));
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (TextBox != null)
            {
                TextBox.TextChanged -= TextBox_TextChanged;
                TextBox.PreviewKeyDown -= TextBox_PreviewKeyDown;
            }
            if (_increaseButton != null) _increaseButton.Click -= IncreaseButton_Click;
            if (_decreaseButton != null) _decreaseButton.Click -= DecreaseButton_Click;

            TextBox = GetTemplateChild(PART_TextBox) as TextBox;
            _increaseButton = GetTemplateChild(PART_IncreaseButton) as ButtonBase;
            _decreaseButton = GetTemplateChild(PART_DecreaseButton) as ButtonBase;

            if (TextBox != null)
            {
                TextBox.Text = Text;
                TextBox.TextChanged += TextBox_TextChanged;
                TextBox.PreviewKeyDown += TextBox_PreviewKeyDown;
            }
            if (_increaseButton != null) _increaseButton.Click += IncreaseButton_Click;
            if (_decreaseButton != null) _decreaseButton.Click += DecreaseButton_Click;
            UpdateSpinState();
        }

        protected override void OnAccessKey(AccessKeyEventArgs e)
        {
            TextBox?.Focus();
            base.OnAccessKey(e);
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            if (ReferenceEquals(e.NewFocus, this) && TextBox != null)
            {
                TextBox.Focus();
                e.Handled = true;
            }
        }

        //the arrows are handled on the text box, inside the control, so PreviewKeyDown handlers set on the control itself still see them first
        private void TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key is Key.Up or Key.Down && CanSpin)
            {
                Spin(e.Key == Key.Up);
                e.Handled = true;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == Key.Enter)
            {
                //a failed commit is consumed so that a dialog's default button does not accept the bad input
                e.Handled = !CommitInput();
            }
        }

        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            base.OnPreviewMouseWheel(e);
            //only a focused box spins, so scrolling a panel full of numbers past the mouse does not change them
            if (!e.Handled && CanSpin && TextBox is { IsKeyboardFocusWithin: true } && e.Delta != 0)
            {
                Spin(e.Delta > 0);
                e.Handled = true;
            }
        }

        private bool CanSpin => AllowSpin && !IsReadOnly && IsEnabled;

        private void IncreaseButton_Click(object sender, RoutedEventArgs e)
        {
            if (CanSpin) Spin(true);
        }

        private void DecreaseButton_Click(object sender, RoutedEventArgs e)
        {
            if (CanSpin) Spin(false);
        }

        private void TextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsKeyboardFocusWithin)
            {
                return;
            }
            try
            {
                IsTextChangedFromUI = true;
                Text = ((TextBox)sender).Text;
            }
            finally
            {
                IsTextChangedFromUI = false;
            }
        }

        private void OnTextChanged()
        {
            if (!IsInitialized) return;
            if (UpdateValueOnEnterKey && IsTextChangedFromUI) return;
            SyncTextAndValue(true, Text);
        }

        private void OnFormatChanged()
        {
            if (IsInitialized)
            {
                SyncTextAndValue(false, null);
            }
        }

        protected void OnDefaultValueChanged()
        {
            if (IsInitialized && string.IsNullOrEmpty(Text))
            {
                SyncTextAndValue(true, Text);
            }
        }

        /// <summary>Parses the current text into the value; false when the text is not a valid number in range.</summary>
        public bool CommitInput() => SyncTextAndValue(true, Text);

        /// <summary>
        /// Keeps Text and Value in step, following the rules the Extended WPF Toolkit up/downs used: typing updates the value as soon as the text
        /// parses (unless <see cref="UpdateValueOnEnterKey"/>), invalid text keeps the old value, and the text is reformatted from the value whenever the
        /// change did not come from typing (focus loss, Enter, a spin or a programmatic change).
        /// </summary>
        protected bool SyncTextAndValue(bool updateValueFromText, string text, bool forceTextUpdate = false)
        {
            if (_isSyncing) return true;
            _isSyncing = true;
            bool parsedTextIsValid = true;
            try
            {
                if (updateValueFromText)
                {
                    if (string.IsNullOrEmpty(text))
                    {
                        SetValueFromDefault();
                    }
                    else
                    {
                        parsedTextIsValid = TrySetValueFromText(text);
                    }
                }

                if (!IsTextChangedFromUI)
                {
                    bool shouldKeepEmpty = !forceTextUpdate && string.IsNullOrEmpty(Text) && IsValueDefault() && !DisplayDefaultValueOnEmptyText;
                    if (!shouldKeepEmpty)
                    {
                        string newText = ConvertValueToText();
                        if (!Equals(Text, newText))
                        {
                            Text = newText;
                        }
                    }
                    if (TextBox != null && TextBox.Text != Text)
                    {
                        TextBox.Text = Text;
                    }
                }
                UpdateSpinState();
            }
            finally
            {
                _isSyncing = false;
            }
            return parsedTextIsValid;
        }

        protected void UpdateSpinState()
        {
            bool allowed = AllowSpin && !IsReadOnly;
            SetValue(CanIncreasePropertyKey, allowed && CanSpinIncrease());
            SetValue(CanDecreasePropertyKey, allowed && CanSpinDecrease());
        }

        protected abstract void SetValueFromDefault();
        protected abstract bool TrySetValueFromText(string text);
        protected abstract bool IsValueDefault();
        protected abstract string ConvertValueToText();
        protected abstract bool CanSpinIncrease();
        protected abstract bool CanSpinDecrease();
        protected abstract void Spin(bool increase);
        protected abstract void OnRangeChanged();
    }

    /// <summary>
    /// A numeric text box with spin buttons for one number type. <c>Value</c>, <c>Minimum</c>, <c>Maximum</c>, <c>Increment</c> and <c>DefaultValue</c> are
    /// nullable as they were in the Extended WPF Toolkit, so existing bindings and handlers keep working unchanged.
    /// </summary>
    public abstract class NumericUpDown<T> : NumericUpDownBase where T : struct, INumber<T>, IMinMaxValue<T>
    {
        private bool _internalValueSet;

        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(T?), typeof(NumericUpDown<T>),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((NumericUpDown<T>)d).OnValueChanged((T?)e.OldValue, (T?)e.NewValue), null, false, UpdateSourceTrigger.PropertyChanged));
        public T? Value
        {
            get => (T?)GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(nameof(Minimum), typeof(T?), typeof(NumericUpDown<T>),
            new FrameworkPropertyMetadata(T.MinValue, (d, _) => ((NumericUpDown<T>)d).OnRangeChanged()));
        public T? Minimum
        {
            get => (T?)GetValue(MinimumProperty);
            set => SetValue(MinimumProperty, value);
        }

        public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(T?), typeof(NumericUpDown<T>),
            new FrameworkPropertyMetadata(T.MaxValue, (d, _) => ((NumericUpDown<T>)d).OnRangeChanged()));
        public T? Maximum
        {
            get => (T?)GetValue(MaximumProperty);
            set => SetValue(MaximumProperty, value);
        }

        public static readonly DependencyProperty IncrementProperty = DependencyProperty.Register(nameof(Increment), typeof(T?), typeof(NumericUpDown<T>),
            new FrameworkPropertyMetadata(T.One, (d, _) => ((NumericUpDown<T>)d).UpdateSpinState()));
        public T? Increment
        {
            get => (T?)GetValue(IncrementProperty);
            set => SetValue(IncrementProperty, value);
        }

        public static readonly DependencyProperty DefaultValueProperty = DependencyProperty.Register(nameof(DefaultValue), typeof(T?), typeof(NumericUpDown<T>),
            new FrameworkPropertyMetadata(null, (d, _) => ((NumericUpDown<T>)d).OnDefaultValueChanged()));
        /// <summary>The value an empty box stands for, and where spinning an empty box starts.</summary>
        public T? DefaultValue
        {
            get => (T?)GetValue(DefaultValueProperty);
            set => SetValue(DefaultValueProperty, value);
        }

        protected override void OnInitialized(EventArgs e)
        {
            base.OnInitialized(e);
            //a box whose value is neither set nor bound takes its value from any Text given in XAML; otherwise the text is formatted from the value
            bool updateValueFromText = ReadLocalValue(ValueProperty) == DependencyProperty.UnsetValue
                                       && BindingOperations.GetBindingExpressionBase(this, ValueProperty) == null
                                       && Value == null;
            SyncTextAndValue(updateValueFromText, Text, !updateValueFromText);
        }

        private void SetValueInternal(T? value)
        {
            _internalValueSet = true;
            try
            {
                Value = value;
            }
            finally
            {
                _internalValueSet = false;
            }
        }

        protected virtual void OnValueChanged(T? oldValue, T? newValue)
        {
            if (!_internalValueSet && IsInitialized)
            {
                SyncTextAndValue(false, null, true);
            }
            UpdateSpinState();
            RaiseEvent(new RoutedPropertyChangedEventArgs<object>(oldValue, newValue, ValueChangedEvent));
        }

        protected override void OnRangeChanged()
        {
            UpdateSpinState();
            if (ClipValueToMinMax && Value is { } value)
            {
                T? clipped = Clamp(value);
                if (!Equals(clipped, Value)) Value = clipped;
            }
        }

        protected override void SetValueFromDefault() => SetValueInternal(DefaultValue);

        protected override bool IsValueDefault() => Equals(Value, DefaultValue);

        protected override bool TrySetValueFromText(string text)
        {
            if (!TryConvertTextToValue(text, out T? newValue))
            {
                return false;
            }
            if (!Equals(newValue, Value))
            {
                SetValueInternal(newValue);
            }
            return true;
        }

        private bool TryConvertTextToValue(string text, out T? result)
        {
            result = null;
            if (string.IsNullOrEmpty(text)) return true;

            string currentValueText = ConvertValueToText();
            if (Equals(currentValueText, text))
            {
                result = Value;
                return true;
            }

            T parsed;
            if (IsPercentFormat(FormatString))
            {
                NumberFormatInfo info = NumberFormatInfo.GetInstance(CultureInfo);
                if (!decimal.TryParse(text.Replace(info.PercentSymbol, null), NumberStyles.Any, info, out decimal percent))
                {
                    return false;
                }
                parsed = T.CreateSaturating(percent / 100);
            }
            else if (!T.TryParse(text, ParsingNumberStyle, CultureInfo, out parsed))
            {
                //the formatted text can carry decoration from a composite FormatString ("{0} px"); accept the number typed among the same decoration
                char[] decoration = currentValueText.Where(c => !char.IsDigit(c)).ToArray();
                if (decoration.Length == 0) return false;
                char[] typedDecoration = text.Where(c => !char.IsDigit(c)).ToArray();
                if (decoration.Except(typedDecoration).Any()) return false;
                string stripped = typedDecoration.Aggregate(text, (current, c) => current.Replace(c.ToString(), string.Empty));
                if (!T.TryParse(stripped, ParsingNumberStyle, CultureInfo, out parsed)) return false;
            }

            if (!IsAllowedSpecialValue(parsed)) return false;

            if (ClipValueToMinMax)
            {
                result = Clamp(parsed);
                return true;
            }
            //a value outside the range is rejected (the old value stays), unless it is the default value
            if (!Equals((T?)parsed, DefaultValue) && (IsLower(parsed, Minimum) || IsGreater(parsed, Maximum)))
            {
                return false;
            }
            result = parsed;
            return true;
        }

        private bool IsAllowedSpecialValue(T value)
        {
            AllowedSpecialValues allowed = AllowInputSpecialValues;
            if (T.IsNaN(value)) return (allowed & AllowedSpecialValues.NaN) != 0;
            if (T.IsPositiveInfinity(value)) return (allowed & AllowedSpecialValues.PositiveInfinity) != 0;
            if (T.IsNegativeInfinity(value)) return (allowed & AllowedSpecialValues.NegativeInfinity) != 0;
            return true;
        }

        private static bool IsPercentFormat(string format)
        {
            if (string.IsNullOrEmpty(format)) return false;
            int index = format.IndexOf('P');
            if (index < 0) return false;
            //a quoted 'P' is literal text, not the percent specifier
            return !(format[..index].Contains('\'') && format[index..].Contains('\''));
        }

        protected override string ConvertValueToText()
        {
            if (Value is not { } value) return string.Empty;
            string format = FormatString ?? string.Empty;
            return format.Contains("{0", StringComparison.Ordinal)
                ? string.Format(CultureInfo, format, value)
                : value.ToString(format, CultureInfo);
        }

        protected override bool CanSpinIncrease() => Increment != null && (Value is not { } value || Maximum is not { } max || value < max);

        protected override bool CanSpinDecrease() => Increment != null && (Value is not { } value || Minimum is not { } min || value > min);

        protected override void Spin(bool increase)
        {
            //an empty box spins to its default value (or zero) first
            if (Value is not { } value)
            {
                Value = Clamp(DefaultValue ?? T.Zero);
                return;
            }
            if (Increment is not { } increment)
            {
                return;
            }
            if (increase ? !CanSpinIncrease() : !CanSpinDecrease())
            {
                return;
            }
            Value = Clamp(increase ? SaturatingAdd(value, increment) : SaturatingSubtract(value, increment));
        }

        private static T SaturatingAdd(T a, T b)
        {
            try
            {
                return checked(a + b);
            }
            catch (OverflowException)
            {
                return T.IsNegative(b) ? T.MinValue : T.MaxValue;
            }
        }

        private static T SaturatingSubtract(T a, T b)
        {
            try
            {
                return checked(a - b);
            }
            catch (OverflowException)
            {
                return T.IsNegative(b) ? T.MaxValue : T.MinValue;
            }
        }

        private T? Clamp(T value)
        {
            if (IsLower(value, Minimum)) return Minimum;
            if (IsGreater(value, Maximum)) return Maximum;
            return value;
        }

        private static bool IsLower(T value, T? bound) => bound is { } b && value < b;
        private static bool IsGreater(T value, T? bound) => bound is { } b && value > b;
    }

    public class IntegerUpDown : NumericUpDown<int>
    {
    }

    public class ByteUpDown : NumericUpDown<byte>
    {
    }

    public class SingleUpDown : NumericUpDown<float>
    {
        static SingleUpDown()
        {
            //floats spin and clamp across the whole real line, as the toolkit's SingleUpDown did
            MinimumProperty.OverrideMetadata(typeof(SingleUpDown), new FrameworkPropertyMetadata(float.NegativeInfinity));
            MaximumProperty.OverrideMetadata(typeof(SingleUpDown), new FrameworkPropertyMetadata(float.PositiveInfinity));
        }
    }

    public class DoubleUpDown : NumericUpDown<double>
    {
        static DoubleUpDown()
        {
            MinimumProperty.OverrideMetadata(typeof(DoubleUpDown), new FrameworkPropertyMetadata(double.NegativeInfinity));
            MaximumProperty.OverrideMetadata(typeof(DoubleUpDown), new FrameworkPropertyMetadata(double.PositiveInfinity));
        }
    }
}
