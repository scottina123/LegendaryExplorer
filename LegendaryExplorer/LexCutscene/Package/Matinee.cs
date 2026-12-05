using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;

namespace LexCutscene;

/// <summary>Read/write helpers for InterpData groups and tracks.</summary>
static class Matinee
{
    public static List<ExportEntry> Groups(ExportEntry interp) =>
        (interp.GetProperty<ArrayProperty<ObjectProperty>>("InterpGroups") ?? new ArrayProperty<ObjectProperty>("InterpGroups"))
        .Select(o => o.ResolveToEntry(interp.FileRef) as ExportEntry).Where(e => e != null).ToList();

    public static List<ExportEntry> Tracks(ExportEntry group) =>
        (group.GetProperty<ArrayProperty<ObjectProperty>>("InterpTracks") ?? new ArrayProperty<ObjectProperty>("InterpTracks"))
        .Select(o => o.ResolveToEntry(group.FileRef) as ExportEntry).Where(e => e != null).ToList();

    public static string GroupName(ExportEntry g) =>
        g.GetProperty<NameProperty>("GroupName")?.Value.Instanced ?? (g.ClassName == "InterpGroupDirector" ? "Director" : g.ObjectName.Instanced);

    public static void SetTracks(ExportEntry group, IEnumerable<ExportEntry> tracks)
    {
        var list = tracks.ToList();
        foreach (var t in list) t.Parent = group;
        group.WriteProperty(new ArrayProperty<ObjectProperty>(list.Select(t => new ObjectProperty(t)).ToList(), "InterpTracks"));
    }

    public static void SetGroups(ExportEntry interp, IEnumerable<ExportEntry> groups) =>
        interp.WriteProperty(new ArrayProperty<ObjectProperty>(groups.Select(g => new ObjectProperty(g)).ToList(), "InterpGroups"));

    /// <summary>Functional tracks that a director must never remove (events, fades, audio, movies).</summary>
    public static bool IsFunctional(string cls) =>
        cls is "InterpTrackEvent" or "InterpTrackFade" or "SFXInterpTrackBlackScreen" or "SFXInterpTrackMovieBink" or "InterpTrackColorScale"
            or "BioEvtSysTrackVOElements" or "InterpTrackFaceFX" or "SFXInterpTrackPlayFaceOnlyVO" or "BioEvtSysTrackInterrupt" or "SFXInterpTrackToggleHidden"
        || cls.Contains("Wwise") || cls.Contains("Sound") || cls.Contains("Foley");

    static readonly Dictionary<(IMEPackage, string), int> nextNumber = new();

    /// <summary>Gives an export a free instance number for its name.</summary>
    public static void Rename(ExportEntry e, string name = null)
    {
        name ??= e.ObjectName.Name;
        var key = (e.FileRef, name.ToLowerInvariant());
        if (!nextNumber.TryGetValue(key, out int n))
            n = e.FileRef.Exports.Where(x => string.Equals(x.ObjectName.Name, name, StringComparison.OrdinalIgnoreCase)).Select(x => x.ObjectName.Number).DefaultIfEmpty(0).Max() + 1;
        e.ObjectName = new NameReference(name, n);
        nextNumber[key] = n + 1;
    }

    public static ExportEntry CloneWith(ExportEntry template, ExportEntry parent, PropertyCollection props)
    {
        var clone = EntryCloner.CloneEntry(template, newParentUIndex: parent.UIndex);
        Rename(clone);
        clone.WriteProperties(props);
        return clone;
    }

    public static ExportEntry CloneTree(ExportEntry template, ExportEntry parent)
    {
        var clone = EntryCloner.CloneTree(template);
        clone.Parent = parent;
        Rename(clone);
        foreach (var child in clone.FileRef.Exports.Where(x => x.Parent == clone)) Rename(child);
        return clone;
    }
}
