using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Startup;

namespace LegendaryExplorer.MainWindow.Development
{
    /// <summary>
    /// Standalone progress window shown when "Rebuild LEX and Launch" is invoked while Legendary Explorer is not running.
    /// Reuses <see cref="DevelopmentService"/> and <see cref="LexBuilder"/> so the build matches Settings > Development.
    /// </summary>
    public partial class RebuildLexWindow : Window
    {
        private readonly Action _releaseSingleInstance;
        private readonly bool _autoStart;
        private CancellationTokenSource _buildCts;
        private bool _closingAfterSuccess;
        private bool _started;

        private DevelopmentService Service => DevelopmentService.Instance;

        public RebuildLexWindow(Action releaseSingleInstance = null, bool autoStart = true)
        {
            _releaseSingleInstance = releaseSingleInstance;
            _autoStart = autoStart;
            InitializeComponent();
            TaskbarIdentity.Attach(this);
            CustomWindowChrome.ApplyCustomChrome(this);
            DataContext = Service;
            Service.LogAppended += OnLogAppended;
            Loaded += OnLoaded;
            Closing += OnWindowClosing;
            Closed += OnWindowClosed;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_autoStart && !_started)
            {
                _started = true;
                _ = StartBuildAsync();
            }
        }

        private async Task StartBuildAsync()
        {
            _buildCts?.Dispose();
            _buildCts = new CancellationTokenSource();
            bool succeeded = await Service.RebuildAndLaunchStandaloneAsync(_buildCts.Token, _releaseSingleInstance);
            if (succeeded)
            {
                _closingAfterSuccess = true;
                Close();
            }
        }

        private void OnLogAppended(object sender, EventArgs e)
        {
            if (LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]);
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            _buildCts?.Cancel();
        }

        private void Retry_Click(object sender, RoutedEventArgs e)
        {
            _ = StartBuildAsync();
        }

        private void LaunchExisting_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                {
                    _releaseSingleInstance?.Invoke();
                    Process.Start(new ProcessStartInfo(exe)
                    {
                        WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory,
                        UseShellExecute = true
                    });
                }
            }
            catch (Exception ex)
            {
                Service.AppendLog($"Could not launch Legendary Explorer: {ex.Message}", DevLogKind.Error);
                return;
            }
            Close();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (Service.IsBuilding && !_closingAfterSuccess)
            {
                _buildCts?.Cancel();
            }
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            Service.LogAppended -= OnLogAppended;
            _buildCts?.Dispose();
            _buildCts = null;
        }

        private void LogList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && LogList.SelectedItems.Count > 0)
            {
                var lines = LogList.SelectedItems.OfType<DevLogLine>().OrderBy(l => LogList.Items.IndexOf(l)).Select(l => l.Text);
                Clipboard.SetText(string.Join(Environment.NewLine, lines));
                e.Handled = true;
            }
        }
    }
}
