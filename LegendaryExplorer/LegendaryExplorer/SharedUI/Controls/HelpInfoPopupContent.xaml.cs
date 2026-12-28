using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace LegendaryExplorer.SharedUI.Controls;

public partial class HelpInfoPopupContent : UserControl
{
    private readonly DispatcherTimer _saveDebounceTimer;
    private readonly DispatcherTimer _copyFeedbackTimer;
    private bool _isLoadingContent;

    public event EventHandler CloseRequested;

    public string NoteKey { get; private set; }
    public string Title => TitleTextBlock.Text;
    public string Subtitle => SubtitleTextBlock.Text;
    public string LexNotes => LexNotesTextBox.Text;
    public string UserNotes => UserNotesTextBox.Text;

    public HelpInfoPopupContent()
    {
        InitializeComponent();

        _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _saveDebounceTimer.Tick += (_, _) =>
        {
            _saveDebounceTimer.Stop();
            CommitUserNotes();
        };

        _copyFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        _copyFeedbackTimer.Tick += (_, _) =>
        {
            _copyFeedbackTimer.Stop();
            CopyLexNotesButton.Content = "Copy";
        };
    }

    public void LoadContent(string noteKey, string title, string subtitle, string lexNotes)
    {
        CommitUserNotes();

        _isLoadingContent = true;
        try
        {
            NoteKey = noteKey;
            TitleTextBlock.Text = title ?? string.Empty;
            SubtitleTextBlock.Text = subtitle ?? string.Empty;
            SubtitleTextBlock.Visibility = string.IsNullOrWhiteSpace(subtitle)
                ? Visibility.Collapsed
                : Visibility.Visible;
            LexNotesTextBox.Text = lexNotes ?? string.Empty;
            LexNotesTextBox.ScrollToHome();

            string savedNote = UserHelpNotesStore.GetNote(noteKey);
            UserNotesTextBox.Text = savedNote;
            UserNotesTextBox.CaretIndex = savedNote.Length;
            UserNotesStatusTextBlock.Text = string.IsNullOrEmpty(savedNote) ? string.Empty : "Saved";
            UpdatePlaceholderVisibility();

            _copyFeedbackTimer.Stop();
            CopyLexNotesButton.Content = "Copy";
        }
        finally
        {
            _isLoadingContent = false;
        }
    }

    public void CommitUserNotes()
    {
        _saveDebounceTimer.Stop();
        if (_isLoadingContent || string.IsNullOrWhiteSpace(NoteKey))
        {
            return;
        }

        string text = UserNotesTextBox.Text ?? string.Empty;
        UserHelpNotesStore.SetNote(NoteKey, text);
        UserNotesStatusTextBlock.Text = string.IsNullOrWhiteSpace(text) ? string.Empty : "Saved";
    }

    private void UpdatePlaceholderVisibility()
    {
        UserNotesPlaceholderTextBlock.Visibility = string.IsNullOrEmpty(UserNotesTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UserNotesTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdatePlaceholderVisibility();
        if (_isLoadingContent)
        {
            return;
        }

        UserNotesStatusTextBlock.Text = "Saving...";
        _saveDebounceTimer.Stop();
        _saveDebounceTimer.Start();
    }

    private void UserNotesTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        CommitUserNotes();
    }

    private void CopyLexNotesButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        string textToCopy = !string.IsNullOrEmpty(LexNotesTextBox.SelectedText)
            ? LexNotesTextBox.SelectedText
            : LexNotesTextBox.Text;

        if (!string.IsNullOrEmpty(textToCopy))
        {
            try
            {
                Clipboard.SetText(textToCopy);
                CopyLexNotesButton.Content = "Copied";
                _copyFeedbackTimer.Stop();
                _copyFeedbackTimer.Start();
            }
            catch
            {
                // Clipboard can occasionally be locked by another Windows process.
            }
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        CommitUserNotes();
        CloseRequested?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    private void HelpInfoPopupContent_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CommitUserNotes();
            CloseRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }
}
