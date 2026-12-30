using System;
using System.Windows;
using LegendaryExplorer.Dialogs;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Misc
{
    /// <summary>
    /// WPF-side facade for <see cref="ConversationSummaryDatabase"/> that ensures user custom labels are loaded
    /// from LEX's AppData folder and provides the shared edit-label dialog across editors.
    /// </summary>
    public static class ConversationLabelService
    {
        private static bool _initialized;
        private static readonly object InitLock = new();

        public static void EnsureLoaded()
        {
            if (_initialized)
            {
                return;
            }

            lock (InitLock)
            {
                if (_initialized)
                {
                    return;
                }

                ConversationSummaryDatabase.LoadUserLabels(AppDirectories.AppDataFolder);
                _initialized = true;
            }
        }

        public static string GetDisplayLabel(MEGame game, string conversationName)
        {
            EnsureLoaded();
            return ConversationSummaryDatabase.GetDisplayLabel(game, conversationName);
        }

        public static string GetDisplayLabel(IEntry entry)
        {
            EnsureLoaded();
            return ConversationSummaryDatabase.GetDisplayLabelForEntry(entry);
        }

        public static ConversationLabelInfo GetLabelInfo(MEGame game, string conversationName)
        {
            EnsureLoaded();
            return ConversationSummaryDatabase.GetLabelInfo(game, conversationName);
        }

        public static string GetToolTip(MEGame game, string conversationName)
        {
            EnsureLoaded();
            return ConversationSummaryDatabase.FormatLabelToolTip(game, conversationName);
        }

        public static bool TryResolveConversationName(IEntry entry, out string conversationName)
        {
            EnsureLoaded();
            return ConversationSummaryDatabase.TryResolveConversationName(entry, out conversationName);
        }

        public static ConversationLabelInfo SetUserLabel(MEGame game, string conversationName, string label)
        {
            EnsureLoaded();
            return ConversationSummaryDatabase.SetUserLabel(game, conversationName, label, AppDirectories.AppDataFolder);
        }

        /// <summary>
        /// Opens the themed dialog allowing the user to set, edit, or clear a custom plain-English label
        /// for <paramref name="conversationName"/>. Returns true if the user saved changes.
        /// </summary>
        public static bool EditConversationLabel(Window owner, MEGame game, string conversationName)
        {
            if (string.IsNullOrWhiteSpace(conversationName) || ConversationSummaryDatabase.GetGameNumber(game) == 0)
            {
                return false;
            }

            EnsureLoaded();
            ConversationLabelInfo current = ConversationSummaryDatabase.GetLabelInfo(game, conversationName);
            var dialog = new ConversationLabelDialog(game, current)
            {
                Owner = owner
            };

            if (dialog.ShowDialog() == true)
            {
                ConversationSummaryDatabase.SetUserLabel(game, conversationName, dialog.EnteredLabel, AppDirectories.AppDataFolder);
                return true;
            }

            return false;
        }
    }
}
