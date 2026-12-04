using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace LegendaryExplorer.SharedUI.Controls
{
    /// <summary>
    /// A button that opens <see cref="DropDownContent"/> in a popup below it. The popup closes on Escape, on a click outside it, and (with
    /// <see cref="CloseOnFocusLoss"/>) when keyboard focus leaves the button and its popup.
    /// </summary>
    [TemplatePart(Name = PART_Popup, Type = typeof(Popup))]
    public class DropDownButton : ContentControl
    {
        public const string PART_Popup = "PART_Popup";

        static DropDownButton()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(DropDownButton), new FrameworkPropertyMetadata(typeof(DropDownButton)));
            KeyboardNavigation.IsTabStopProperty.OverrideMetadata(typeof(DropDownButton), new FrameworkPropertyMetadata(false));
        }

        public static readonly DependencyProperty DropDownContentProperty = DependencyProperty.Register(nameof(DropDownContent), typeof(object),
            typeof(DropDownButton), new FrameworkPropertyMetadata(null));
        public object DropDownContent
        {
            get => GetValue(DropDownContentProperty);
            set => SetValue(DropDownContentProperty, value);
        }

        public static readonly DependencyProperty DropDownContentBackgroundProperty = DependencyProperty.Register(nameof(DropDownContentBackground),
            typeof(System.Windows.Media.Brush), typeof(DropDownButton), new FrameworkPropertyMetadata(null));
        public System.Windows.Media.Brush DropDownContentBackground
        {
            get => (System.Windows.Media.Brush)GetValue(DropDownContentBackgroundProperty);
            set => SetValue(DropDownContentBackgroundProperty, value);
        }

        public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(DropDownButton),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((DropDownButton)d).OnIsOpenChanged((bool)e.NewValue)));
        public bool IsOpen
        {
            get => (bool)GetValue(IsOpenProperty);
            set => SetValue(IsOpenProperty, value);
        }

        public static readonly DependencyProperty MaxDropDownHeightProperty = DependencyProperty.Register(nameof(MaxDropDownHeight), typeof(double),
            typeof(DropDownButton), new FrameworkPropertyMetadata(SystemParameters.PrimaryScreenHeight / 2.0));
        public double MaxDropDownHeight
        {
            get => (double)GetValue(MaxDropDownHeightProperty);
            set => SetValue(MaxDropDownHeightProperty, value);
        }

        public static readonly DependencyProperty DropDownPositionProperty = DependencyProperty.Register(nameof(DropDownPosition), typeof(PlacementMode),
            typeof(DropDownButton), new FrameworkPropertyMetadata(PlacementMode.Bottom));
        public PlacementMode DropDownPosition
        {
            get => (PlacementMode)GetValue(DropDownPositionProperty);
            set => SetValue(DropDownPositionProperty, value);
        }

        public static readonly DependencyProperty CloseOnFocusLossProperty = DependencyProperty.Register(nameof(CloseOnFocusLoss), typeof(bool),
            typeof(DropDownButton), new FrameworkPropertyMetadata(true));
        /// <summary>Close the popup when keyboard focus moves out of the button and its popup (a click outside always closes it).</summary>
        public bool CloseOnFocusLoss
        {
            get => (bool)GetValue(CloseOnFocusLossProperty);
            set => SetValue(CloseOnFocusLossProperty, value);
        }

        public static readonly RoutedEvent OpenedEvent = EventManager.RegisterRoutedEvent(nameof(Opened), RoutingStrategy.Bubble, typeof(RoutedEventHandler),
            typeof(DropDownButton));
        public event RoutedEventHandler Opened
        {
            add => AddHandler(OpenedEvent, value);
            remove => RemoveHandler(OpenedEvent, value);
        }

        public static readonly RoutedEvent ClosedEvent = EventManager.RegisterRoutedEvent(nameof(Closed), RoutingStrategy.Bubble, typeof(RoutedEventHandler),
            typeof(DropDownButton));
        public event RoutedEventHandler Closed
        {
            add => AddHandler(ClosedEvent, value);
            remove => RemoveHandler(ClosedEvent, value);
        }

        protected Popup Popup { get; private set; }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (Popup != null)
            {
                Popup.Closed -= Popup_Closed;
            }
            Popup = GetTemplateChild(PART_Popup) as Popup;
            if (Popup != null)
            {
                Popup.Closed += Popup_Closed;
            }
        }

        //the popup closes itself on a click outside (StaysOpen=False); keep IsOpen in step
        private void Popup_Closed(object sender, System.EventArgs e)
        {
            if (IsOpen)
            {
                SetCurrentValue(IsOpenProperty, false);
            }
        }

        protected virtual void OnIsOpenChanged(bool isOpen)
        {
            RaiseEvent(new RoutedEventArgs(isOpen ? OpenedEvent : ClosedEvent, this));
        }

        protected override void OnIsKeyboardFocusWithinChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnIsKeyboardFocusWithinChanged(e);
            if (CloseOnFocusLoss && !(bool)e.NewValue && IsOpen)
            {
                SetCurrentValue(IsOpenProperty, false);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!e.Handled && IsOpen && e.Key == Key.Escape)
            {
                SetCurrentValue(IsOpenProperty, false);
                e.Handled = true;
            }
        }
    }

    /// <summary>
    /// A <see cref="DropDownButton"/> split in two: the main part raises <see cref="Click"/>, the arrow part opens the drop-down.
    /// </summary>
    public class SplitButton : DropDownButton
    {
        static SplitButton()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(SplitButton), new FrameworkPropertyMetadata(typeof(SplitButton)));
        }

        public static readonly RoutedEvent ClickEvent = EventManager.RegisterRoutedEvent(nameof(Click), RoutingStrategy.Bubble, typeof(RoutedEventHandler),
            typeof(SplitButton));
        public event RoutedEventHandler Click
        {
            add => AddHandler(ClickEvent, value);
            remove => RemoveHandler(ClickEvent, value);
        }

        public const string PART_ActionButton = "PART_ActionButton";
        private ButtonBase _actionButton;

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (_actionButton != null)
            {
                _actionButton.Click -= ActionButton_Click;
            }
            _actionButton = GetTemplateChild(PART_ActionButton) as ButtonBase;
            if (_actionButton != null)
            {
                _actionButton.Click += ActionButton_Click;
            }
        }

        private void ActionButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            RaiseEvent(new RoutedEventArgs(ClickEvent, this));
        }
    }
}
