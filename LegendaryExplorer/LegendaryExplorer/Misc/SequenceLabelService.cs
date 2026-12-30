using System.Windows;
using LegendaryExplorer.Dialogs;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Misc
{
    /// <summary>
    /// WPF-side facade for <see cref="SequenceSummaryDatabase"/> that ensures user custom sequence labels are
    /// loaded from LEX's AppData folder and provides the shared edit-label dialog across editors.
    /// </summary>
    public static class SequenceLabelService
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

                SequenceSummaryDatabase.LoadUserLabels(AppDirectories.AppDataFolder);
                _initialized = true;
            }
        }

        public static bool TryResolveSequenceEntry(IEntry entry, out IEntry sequenceEntry)
        {
            EnsureLoaded();
            return SequenceSummaryDatabase.TryResolveSequenceEntry(entry, out sequenceEntry);
        }

        public static string GetDisplayLabel(IEntry entry)
        {
            EnsureLoaded();
            return SequenceSummaryDatabase.GetDisplayLabel(entry);
        }

        /// <summary>
        /// Gets the unified subtitle for an entry that may represent either a BioConversation or a Kismet Sequence.
        /// Precedence for sequences: user custom sequence label -> BioConversation label (if conversation sequence) -> vanilla sequence summary.
        /// </summary>
        public static string GetUnifiedSubtitle(IEntry entry)
        {
            if (entry == null)
            {
                return null;
            }

            EnsureLoaded();
            ConversationLabelService.EnsureLoaded();

            if (SequenceSummaryDatabase.TryResolveSequenceEntry(entry, out IEntry seq))
            {
                string userSeqLabel = SequenceSummaryDatabase.GetUserLabel(seq);
                if (!string.IsNullOrWhiteSpace(userSeqLabel))
                {
                    return userSeqLabel;
                }

                string convLabel = ConversationLabelService.GetDisplayLabel(seq);
                if (!string.IsNullOrWhiteSpace(convLabel))
                {
                    return convLabel;
                }

                return SequenceSummaryDatabase.GetDefaultSummary(seq);
            }

            return ConversationLabelService.GetDisplayLabel(entry);
        }

        public static string GetUnifiedToolTip(IEntry entry)
        {
            if (entry == null)
            {
                return null;
            }

            EnsureLoaded();
            ConversationLabelService.EnsureLoaded();

            if (SequenceSummaryDatabase.TryResolveSequenceEntry(entry, out IEntry seq))
            {
                if (!string.IsNullOrWhiteSpace(SequenceSummaryDatabase.GetUserLabel(seq)))
                {
                    return SequenceSummaryDatabase.FormatLabelToolTip(seq);
                }

                if (ConversationLabelService.TryResolveConversationName(seq, out string convName))
                {
                    string convTip = ConversationLabelService.GetToolTip(seq.Game, convName);
                    if (!string.IsNullOrWhiteSpace(convTip))
                    {
                        return convTip;
                    }
                }

                return SequenceSummaryDatabase.FormatLabelToolTip(seq);
            }

            return ConversationLabelService.TryResolveConversationName(entry, out string name)
                ? ConversationLabelService.GetToolTip(entry.Game, name)
                : null;
        }

        public static SequenceLabelInfo SetUserLabel(IEntry sequenceEntry, string label)
        {
            EnsureLoaded();
            return SequenceSummaryDatabase.SetUserLabel(sequenceEntry, label, AppDirectories.AppDataFolder);
        }

        public static bool EditSequenceLabel(Window owner, IEntry entry)
        {
            if (!TryResolveSequenceEntry(entry, out IEntry seq))
            {
                return false;
            }

            SequenceLabelInfo current = SequenceSummaryDatabase.GetLabelInfo(seq);
            if (string.IsNullOrWhiteSpace(current.SequenceKey))
            {
                return false;
            }

            var dialog = new SequenceLabelDialog(seq.Game, current)
            {
                Owner = owner
            };

            if (dialog.ShowDialog() == true)
            {
                SequenceSummaryDatabase.SetUserLabel(seq, dialog.EnteredLabel, AppDirectories.AppDataFolder);
                return true;
            }

            return false;
        }
    }
}
