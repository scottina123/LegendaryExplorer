using System;
using System.Collections.Generic;

namespace LegendaryExplorerCore.Packages
{
    /// <summary>
    /// Applies staged export binary updates and captures prior bytes and dirty flags so a failed or
    /// cancelled save can restore <see cref="ExportEntry.Data"/>, <see cref="ExportEntry.DataChanged"/>,
    /// <see cref="ExportEntry.EntryHasPendingChanges"/>, and <see cref="IMEPackage.IsModified"/> cleanly.
    /// </summary>
    public sealed class ExportBinaryRollback
    {
        private readonly IMEPackage _package;
        private readonly bool _previousPackageIsModified;
        private readonly List<(ExportEntry Export, byte[] Data, bool DataChanged, bool EntryHasPendingChanges)> _entries;

        private ExportBinaryRollback(
            IMEPackage package,
            bool previousPackageIsModified,
            List<(ExportEntry Export, byte[] Data, bool DataChanged, bool EntryHasPendingChanges)> entries)
        {
            _package = package;
            _previousPackageIsModified = previousPackageIsModified;
            _entries = entries;
        }

        public static ExportBinaryRollback Apply(
            IMEPackage package,
            IReadOnlyList<(ExportEntry Export, byte[] BinaryData)> stagedExports)
        {
            ArgumentNullException.ThrowIfNull(package);
            ArgumentNullException.ThrowIfNull(stagedExports);

            bool previousPackageIsModified = package.IsModified;
            var snapshots = new List<(ExportEntry Export, byte[] Data, bool DataChanged, bool EntryHasPendingChanges)>(stagedExports.Count);

            using PackageEditScope scope = !package.IsInEditScope && package is UnrealPackageFile
                ? PackageEditScope.Begin(package)
                : null;
            try
            {
                foreach ((ExportEntry export, byte[] binaryData) in stagedExports)
                {
                    snapshots.Add((export, export.Data, export.DataChanged, export.EntryHasPendingChanges));
                    export.WriteBinary(binaryData);
                }
                scope?.Complete();
            }
            catch
            {
                if (scope == null)
                {
                    RestoreCore(package, previousPackageIsModified, snapshots);
                }
                throw;
            }

            return new ExportBinaryRollback(package, previousPackageIsModified, snapshots);
        }

        public void Rollback()
        {
            RestoreCore(_package, _previousPackageIsModified, _entries);
        }

        private static void RestoreCore(
            IMEPackage package,
            bool previousPackageIsModified,
            List<(ExportEntry Export, byte[] Data, bool DataChanged, bool EntryHasPendingChanges)> snapshots)
        {
            for (int i = snapshots.Count - 1; i >= 0; i--)
            {
                (ExportEntry export, byte[] data, bool dataChanged, bool entryHasPendingChanges) = snapshots[i];
                export.RestoreDataWithoutMarkingModified(data, dataChanged, entryHasPendingChanges);
            }

            package.IsModified = previousPackageIsModified;
        }
    }
}
