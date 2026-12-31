using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LegendaryExplorer.Misc;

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
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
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
        /// The style of the progress bar under the busy content. Left unset, the bar takes the app's ProgressBar style;
        /// when set, BusyIndicator layers it onto the active theme's ProgressBar style and refreshes it on theme changes.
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
        //those defaults entirely (its setters would lose to local values), as the toolkit's did, while still inheriting the active theme's ProgressBar style.
        private void ApplyProgressBarStyle()
        {
            if (_progressBar == null) return;
            if (ProgressBarStyle is { } style)
            {
                _progressBar.ClearValue(ProgressBar.IsIndeterminateProperty);
                _progressBar.ClearValue(HeightProperty);
                _progressBar.ClearValue(MarginProperty);
                _progressBar.Style = ResolveProgressBarStyle(style);
            }
            else
            {
                _progressBar.ClearValue(StyleProperty);
                _progressBar.IsIndeterminate = true;
                _progressBar.Height = 15;
                _progressBar.Margin = new Thickness(8, 0, 8, 8);
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
            ThemeManager.ThemeChanged += OnThemeChanged;
            ApplyProgressBarStyle();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
        }

        private void OnThemeChanged(object sender, bool isDark)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(ApplyProgressBarStyle);
                return;
            }
            ApplyProgressBarStyle();
        }

        private Style ResolveProgressBarStyle(Style style)
        {
            Style themeStyle = _progressBar.TryFindResource(typeof(ProgressBar)) as Style;
            if (themeStyle == null || ReferenceEquals(style, themeStyle))
            {
                return style;
            }

            return RebaseProgressBarStyle(style, themeStyle);
        }

        private static Style RebaseProgressBarStyle(Style style, Style themeStyle)
        {
            if (ReferenceEquals(style, themeStyle) || ThemeManager.IsThemeStyle(typeof(ProgressBar), style))
            {
                return themeStyle;
            }

            Style newBase;
            if (style.BasedOn == null)
            {
                newBase = themeStyle;
            }
            else
            {
                newBase = RebaseProgressBarStyle(style.BasedOn, themeStyle);
                if (ReferenceEquals(newBase, style.BasedOn))
                {
                    return style;
                }
            }

            Type targetType = style.TargetType ?? typeof(ProgressBar);
            if (newBase.TargetType != null && !newBase.TargetType.IsAssignableFrom(targetType))
            {
                return style;
            }

            var composed = new Style(targetType, newBase);
            CopyStyleContents(style, composed);
            return composed;
        }

        private static void CopyStyleContents(Style source, Style target)
        {
            if (source.Resources.Count > 0 || source.Resources.MergedDictionaries.Count > 0)
            {
                target.Resources.MergedDictionaries.Add(source.Resources);
            }

            foreach (SetterBase setter in source.Setters)
            {
                if (setter is Setter propSetter)
                {
                    target.Setters.Add(new Setter(propSetter.Property, propSetter.Value, propSetter.TargetName));
                }
                else if (setter is EventSetter eventSetter)
                {
                    target.Setters.Add(new EventSetter(eventSetter.Event, eventSetter.Handler)
                    {
                        HandledEventsToo = eventSetter.HandledEventsToo
                    });
                }
            }

            foreach (TriggerBase trigger in source.Triggers)
            {
                target.Triggers.Add(trigger);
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
