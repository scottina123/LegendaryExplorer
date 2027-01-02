namespace LegendaryExplorer.Tools.VfxCreator.Models;

/// <summary>
/// The name that a changed copy of a package's own texture, mesh or material was saved under in <paramref name="PackageFile"/>. Saving again
/// writes to the same copy instead of making another.
/// </summary>
public sealed record VfxSavedCopy(string PackageFile, string Name);
