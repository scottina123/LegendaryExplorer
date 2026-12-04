using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace LegendaryExplorer.SharedUI.Controls
{
    /// <summary>
    /// Placeholder text for any <see cref="TextBox"/> or <see cref="ComboBox"/>: <c>lexui:Watermark.Content="Search..."</c>. The text is drawn in an
    /// adorner over the control, so the control keeps the app theme's own template, and is shown while the control is empty and unfocused.
    /// </summary>
    public static class Watermark
    {
        public static readonly DependencyProperty ContentProperty = DependencyProperty.RegisterAttached("Content", typeof(object), typeof(Watermark),
            new FrameworkPropertyMetadata(null, OnContentChanged));

        public static object GetContent(DependencyObject element) => element.GetValue(ContentProperty);
        public static void SetContent(DependencyObject element, object value) => element.SetValue(ContentProperty, value);

        private static readonly DependencyProperty AdornerProperty = DependencyProperty.RegisterAttached("Adorner", typeof(WatermarkAdorner), typeof(Watermark));

        private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Control control || d is not (TextBox or ComboBox))
            {
                return;
            }
            bool hadContent = e.OldValue != null;
            bool hasContent = e.NewValue != null;
            if (!hadContent && hasContent)
            {
                control.Loaded += Control_Loaded;
                control.Unloaded += Control_Unloaded;
                control.IsVisibleChanged += Control_StateChanged;
                control.IsKeyboardFocusWithinChanged += Control_StateChanged;
                switch (control)
                {
                    case TextBox textBox:
                        textBox.TextChanged += Control_TextChanged;
                        break;
                    case ComboBox comboBox:
                        comboBox.SelectionChanged += Control_SelectionChanged;
                        comboBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(Control_TextChanged));
                        break;
                }
                if (control.IsLoaded)
                {
                    Attach(control);
                }
            }
            else if (hadContent && !hasContent)
            {
                control.Loaded -= Control_Loaded;
                control.Unloaded -= Control_Unloaded;
                control.IsVisibleChanged -= Control_StateChanged;
                control.IsKeyboardFocusWithinChanged -= Control_StateChanged;
                switch (control)
                {
                    case TextBox textBox:
                        textBox.TextChanged -= Control_TextChanged;
                        break;
                    case ComboBox comboBox:
                        comboBox.SelectionChanged -= Control_SelectionChanged;
                        comboBox.RemoveHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(Control_TextChanged));
                        break;
                }
                Detach(control);
            }
            else
            {
                Update(control);
            }
        }

        private static void Control_Loaded(object sender, RoutedEventArgs e) => Attach((Control)sender);
        private static void Control_Unloaded(object sender, RoutedEventArgs e) => Detach((Control)sender);
        private static void Control_StateChanged(object sender, DependencyPropertyChangedEventArgs e) => Update((Control)sender);
        private static void Control_TextChanged(object sender, TextChangedEventArgs e) => Update((Control)sender);
        private static void Control_SelectionChanged(object sender, SelectionChangedEventArgs e) => Update((Control)sender);

        private static void Attach(Control control)
        {
            if (control.GetValue(AdornerProperty) is WatermarkAdorner)
            {
                Update(control);
                return;
            }
            if (AdornerLayer.GetAdornerLayer(control) is not { } layer)
            {
                return;
            }
            var adorner = new WatermarkAdorner(control);
            layer.Add(adorner);
            control.SetValue(AdornerProperty, adorner);
            Update(control);
        }

        private static void Detach(Control control)
        {
            if (control.GetValue(AdornerProperty) is not WatermarkAdorner adorner)
            {
                return;
            }
            AdornerLayer.GetAdornerLayer(control)?.Remove(adorner);
            if (VisualTreeHelper.GetParent(adorner) is AdornerLayer parentLayer)
            {
                parentLayer.Remove(adorner);
            }
            control.ClearValue(AdornerProperty);
        }

        private static void Update(Control control)
        {
            if (control.GetValue(AdornerProperty) is not WatermarkAdorner adorner)
            {
                return;
            }
            object content = GetContent(control);
            adorner.SetContent(content);
            adorner.Visibility = content != null && control.IsVisible && !control.IsKeyboardFocusWithin && IsEmpty(control)
                ? Visibility.Visible
                : Visibility.Hidden;
        }

        private static bool IsEmpty(Control control) => control switch
        {
            TextBox textBox => string.IsNullOrEmpty(textBox.Text),
            ComboBox { IsEditable: true } comboBox => string.IsNullOrEmpty(comboBox.Text),
            ComboBox comboBox => comboBox.SelectedItem == null,
            _ => false
        };

        /// <summary>Draws the watermark over the text area of its control, in the control's font and the theme's gray text colour.</summary>
        private sealed class WatermarkAdorner : Adorner
        {
            private readonly ContentPresenter _presenter;
            private readonly Control _control;

            public WatermarkAdorner(Control control) : base(control)
            {
                _control = control;
                IsHitTestVisible = false;
                _presenter = new ContentPresenter
                {
                    IsHitTestVisible = false,
                };
                //a theme's implicit TextBlock style would set the text's colour and font directly, over what it should inherit from here
                _presenter.Resources.Add(typeof(TextBlock), new Style(typeof(TextBlock)));
                _presenter.SetResourceReference(TextElement.ForegroundProperty, SystemColors.GrayTextBrushKey);
                foreach (DependencyProperty property in new[]
                         {
                             TextElement.FontFamilyProperty, TextElement.FontSizeProperty, TextElement.FontStyleProperty, TextElement.FontWeightProperty,
                             TextElement.FontStretchProperty
                         })
                {
                    _presenter.SetBinding(property, new System.Windows.Data.Binding(property.Name) { Source = control });
                }
                AddVisualChild(_presenter);
            }

            public void SetContent(object content)
            {
                if (!ReferenceEquals(_presenter.Content, content))
                {
                    _presenter.Content = content;
                }
            }

            protected override int VisualChildrenCount => 1;
            protected override Visual GetVisualChild(int index) => index == 0 ? _presenter : throw new ArgumentOutOfRangeException(nameof(index));

            //where the control draws its text: inside its border and padding, plus the small inset TextBox and ComboBox leave before the first character
            private Thickness TextMargin
            {
                get
                {
                    Thickness border = _control.BorderThickness;
                    Thickness padding = _control.Padding;
                    double inset = _control is TextBox ? 2 : 0;
                    double right = _control is ComboBox ? SystemParameters.VerticalScrollBarWidth : 0;
                    return new Thickness(border.Left + padding.Left + inset, border.Top + padding.Top, border.Right + padding.Right + right,
                        border.Bottom + padding.Bottom);
                }
            }

            //the text area inside the control; measured and arranged at this one size, since measuring the presenter at a different size in arrange
            //would change its desired size, re-invalidate this adorner's measure and loop forever
            private Size TextArea(Thickness margin)
            {
                Size size = AdornedElement.RenderSize;
                return new Size(Math.Max(0, size.Width - margin.Left - margin.Right), Math.Max(0, size.Height - margin.Top - margin.Bottom));
            }

            protected override Size MeasureOverride(Size constraint)
            {
                _presenter.Measure(TextArea(TextMargin));
                return AdornedElement.RenderSize;
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                Thickness margin = TextMargin;
                Size area = TextArea(margin);
                double width = area.Width;
                double height = area.Height;
                double desired = Math.Min(_presenter.DesiredSize.Height, height);
                double top = _control.VerticalContentAlignment switch
                {
                    VerticalAlignment.Top => margin.Top,
                    VerticalAlignment.Bottom => margin.Top + height - desired,
                    VerticalAlignment.Stretch when _control is TextBox => margin.Top,
                    _ => margin.Top + (height - desired) / 2
                };
                double left = margin.Left;
                if (_control.HorizontalContentAlignment is HorizontalAlignment.Center or HorizontalAlignment.Right)
                {
                    double desiredWidth = Math.Min(_presenter.DesiredSize.Width, width);
                    left += _control.HorizontalContentAlignment == HorizontalAlignment.Center ? (width - desiredWidth) / 2 : width - desiredWidth;
                    width = desiredWidth;
                }
                _presenter.Arrange(new Rect(left, top, width, desired));
                return finalSize;
            }
        }
    }

    /// <summary>
    /// A <see cref="TextBox"/> with placeholder text. It is a real TextBox and takes the app's TextBox style, so it themes exactly like every other
    /// text box; set <see cref="Style"/> BasedOn <c>{StaticResource {x:Type TextBox}}</c> when giving it a style of its own.
    /// </summary>
    public class WatermarkTextBox : TextBox
    {
        public WatermarkTextBox()
        {
            SetResourceReference(StyleProperty, typeof(TextBox));
        }

        public static readonly DependencyProperty WatermarkProperty = DependencyProperty.Register(nameof(Watermark), typeof(object), typeof(WatermarkTextBox),
            new FrameworkPropertyMetadata(null, (d, e) => LegendaryExplorer.SharedUI.Controls.Watermark.SetContent(d, e.NewValue)));
        public object Watermark
        {
            get => GetValue(WatermarkProperty);
            set => SetValue(WatermarkProperty, value);
        }
    }

    /// <summary>
    /// A <see cref="TextBox"/> that selects all of its text when it receives focus, including from a click (a second click then places the caret).
    /// Takes the app's TextBox style.
    /// </summary>
    public class AutoSelectTextBox : TextBox
    {
        public AutoSelectTextBox()
        {
            SetResourceReference(StyleProperty, typeof(TextBox));
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            SelectAll();
        }

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonDown(e);
            if (!IsKeyboardFocusWithin)
            {
                Focus();
                e.Handled = true;
            }
        }
    }
}
