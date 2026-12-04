using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LegendaryExplorer.SharedUI.Controls
{
    /// <summary>
    /// Shows its content, and while <see cref="IsBusy"/> covers it with a dimming overlay and a box holding <see cref="BusyContent"/> above a progress bar.
    /// The overlay appears <see cref="DisplayAfter"/> after IsBusy is set, so short operations do not flash it. Templates can read
    /// <see cref="IsContentVisible"/> or the "Visible"/"Hidden" and "Busy"/"Idle" visual states.
    /// </summary>
    [TemplatePart(Name = PART_ProgressBar, Type = typeof(ProgressBar))]
    [TemplateVisualState(GroupName = "VisibilityStates", Name = "Visible")]
    [TemplateVisualState(GroupName = "VisibilityStates", Name = "Hidden")]
    [TemplateVisualState(GroupName = "BusyStatusStates", Name = "Busy")]
    [TemplateVisualState(GroupName = "BusyStatusStates", Name = "Idle")]
    public class BusyIndicator : ContentControl
    {
        public const string PART_ProgressBar = "PART_ProgressBar";
        private readonly DispatcherTimer _displayAfterTimer;
        private ProgressBar _progressBar;

        static BusyIndicator()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(BusyIndicator), new FrameworkPropertyMetadata(typeof(BusyIndicator)));
            FocusableProperty.OverrideMetadata(typeof(BusyIndicator), new FrameworkPropertyMetadata(false));
        }

        public BusyIndicator()
        {
            _displayAfterTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
            _displayAfterTimer.Tick += (_, _) =>
            {
                _displayAfterTimer.Stop();
                SetContentVisible(true);
            };
        }

        public static readonly DependencyProperty IsBusyProperty = DependencyProperty.Register(nameof(IsBusy), typeof(bool), typeof(BusyIndicator),
            new FrameworkPropertyMetadata(false, (d, _) => ((BusyIndicator)d).OnIsBusyChanged()));
        public bool IsBusy
        {
            get => (bool)GetValue(IsBusyProperty);
            set => SetValue(IsBusyProperty, value);
        }

        public static readonly DependencyProperty BusyContentProperty = DependencyProperty.Register(nameof(BusyContent), typeof(object), typeof(BusyIndicator),
            new FrameworkPropertyMetadata("Please wait..."));
        public object BusyContent
        {
            get => GetValue(BusyContentProperty);
            set => SetValue(BusyContentProperty, value);
        }

        public static readonly DependencyProperty BusyContentTemplateProperty = DependencyProperty.Register(nameof(BusyContentTemplate), typeof(DataTemplate),
            typeof(BusyIndicator), new FrameworkPropertyMetadata(null));
        public DataTemplate BusyContentTemplate
        {
            get => (DataTemplate)GetValue(BusyContentTemplateProperty);
            set => SetValue(BusyContentTemplateProperty, value);
        }

        public static readonly DependencyProperty DisplayAfterProperty = DependencyProperty.Register(nameof(DisplayAfter), typeof(TimeSpan), typeof(BusyIndicator),
            new FrameworkPropertyMetadata(TimeSpan.FromSeconds(0.1)));
        public TimeSpan DisplayAfter
        {
            get => (TimeSpan)GetValue(DisplayAfterProperty);
            set => SetValue(DisplayAfterProperty, value);
        }

        public static readonly DependencyProperty OverlayStyleProperty = DependencyProperty.Register(nameof(OverlayStyle), typeof(Style), typeof(BusyIndicator),
            new FrameworkPropertyMetadata(null));
        /// <summary>The style of the Rectangle laid over the content while busy.</summary>
        public Style OverlayStyle
        {
            get => (Style)GetValue(OverlayStyleProperty);
            set => SetValue(OverlayStyleProperty, value);
        }

        public static readonly DependencyProperty ProgressBarStyleProperty = DependencyProperty.Register(nameof(ProgressBarStyle), typeof(Style),
            typeof(BusyIndicator), new FrameworkPropertyMetadata(null, (d, _) => ((BusyIndicator)d).ApplyProgressBarStyle()));
        /// <summary>
        /// The style of the progress bar under the busy content. Left unset, the bar takes the app's ProgressBar style; a style set here should be
        /// BasedOn <c>{StaticResource {x:Type ProgressBar}}</c> to keep the theme.
        /// </summary>
        public Style ProgressBarStyle
        {
            get => (Style)GetValue(ProgressBarStyleProperty);
            set => SetValue(ProgressBarStyleProperty, value);
        }

        private static readonly DependencyPropertyKey IsContentVisiblePropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsContentVisible), typeof(bool),
            typeof(BusyIndicator), new FrameworkPropertyMetadata(false));
        public static readonly DependencyProperty IsContentVisibleProperty = IsContentVisiblePropertyKey.DependencyProperty;
        /// <summary>Whether the busy overlay is showing: IsBusy, once <see cref="DisplayAfter"/> has passed.</summary>
        public bool IsContentVisible => (bool)GetValue(IsContentVisibleProperty);

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _progressBar = GetTemplateChild(PART_ProgressBar) as ProgressBar;
            ApplyProgressBarStyle();
            UpdateVisualStates(false);
        }

        //Without a ProgressBarStyle the bar keeps the app's ProgressBar style and gets the toolkit's defaults as local values; a given style replaces
        //those defaults entirely (its setters would lose to local values), as the toolkit's did
        private void ApplyProgressBarStyle()
        {
            if (_progressBar == null) return;
            if (ProgressBarStyle is { } style)
            {
                _progressBar.ClearValue(ProgressBar.IsIndeterminateProperty);
                _progressBar.ClearValue(HeightProperty);
                _progressBar.ClearValue(MarginProperty);
                _progressBar.Style = style;
            }
            else
            {
                _progressBar.ClearValue(StyleProperty);
                _progressBar.IsIndeterminate = true;
                _progressBar.Height = 15;
                _progressBar.Margin = new Thickness(8, 0, 8, 8);
            }
        }

        private void OnIsBusyChanged()
        {
            if (IsBusy)
            {
                if (DisplayAfter <= TimeSpan.Zero)
                {
                    SetContentVisible(true);
                }
                else
                {
                    _displayAfterTimer.Interval = DisplayAfter;
                    _displayAfterTimer.Start();
                }
            }
            else
            {
                _displayAfterTimer.Stop();
                SetContentVisible(false);
            }
            UpdateVisualStates(true);
        }

        private void SetContentVisible(bool visible)
        {
            SetValue(IsContentVisiblePropertyKey, visible);
            UpdateVisualStates(true);
        }

        private void UpdateVisualStates(bool useTransitions)
        {
            VisualStateManager.GoToState(this, IsBusy ? "Busy" : "Idle", useTransitions);
            VisualStateManager.GoToState(this, IsContentVisible ? "Visible" : "Hidden", useTransitions);
        }
    }
}
