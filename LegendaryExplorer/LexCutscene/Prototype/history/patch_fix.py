p='Director.cs'; s=open(p,encoding='utf-8').read()
def rep(o,n):
    global s
    assert o in s, o[:70]; s=s.replace(o,n)
# unwrap rotation keys
rep('''        var lTpl = lookup.GetProp<ArrayProperty<StructProperty>>("Points")[0];''','''        var lTpl = lookup.GetProp<ArrayProperty<StructProperty>>("Points")[0];
        // Unwrap angles so each key turns the short way from the previous one.
        for (int i = 1; i < keys.Count; i++)
        {
            Vector3 prev = keys[i - 1].Rot, cur = keys[i].Rot;
            cur.X = prev.X + Wrap(cur.X - prev.X); cur.Y = prev.Y + Wrap(cur.Y - prev.Y); cur.Z = prev.Z + Wrap(cur.Z - prev.Z);
            keys[i] = (keys[i].T, keys[i].Pos, cur);
        }''')
rep('''    static int StableHash(string s)''','''    static float Wrap(float d) { d %= 360f; if (d > 180) d -= 360; if (d < -180) d += 360; return d; }

    // Unique object names: clones must not share name+index under one parent.
    static readonly Dictionary<string, int> NextNumber = new(StringComparer.OrdinalIgnoreCase);
    static void Rename(ExportEntry e)
    {
        string name = e.ObjectName.Name;
        if (!NextNumber.TryGetValue(name, out int n))
            n = e.FileRef.Exports.Where(x => string.Equals(x.ObjectName.Name, name, StringComparison.OrdinalIgnoreCase)).Select(x => x.ObjectName.Number).DefaultIfEmpty(0).Max() + 1;
        e.ObjectName = new NameReference(name, n);
        NextNumber[name] = n + 1;
    }

    static int StableHash(string s)''')
rep('''        var clone = EntryCloner.CloneEntry(template, newParentUIndex: parent.UIndex);
        clone.WriteProperties(props);
        return clone;''','''        var clone = EntryCloner.CloneEntry(template, newParentUIndex: parent.UIndex);
        Rename(clone);
        clone.WriteProperties(props);
        return clone;''')
rep('''        var clone = EntryCloner.CloneTree(template);
        clone.Parent = parent;
        return clone;''','''        var clone = EntryCloner.CloneTree(template);
        clone.Parent = parent;
        Rename(clone);
        foreach (var child in clone.FileRef.Exports.Where(x => x.Parent == clone)) Rename(child);
        return clone;''')
rep('''        var g = EntryCloner.CloneEntry(template, newParentUIndex: interp.UIndex);
        var props = g.GetProperties();''','''        var g = EntryCloner.CloneEntry(template, newParentUIndex: interp.UIndex);
        Rename(g);
        var props = g.GetProperties();''')
rep('''            var dirGroup = EntryCloner.CloneEntry(tDirGroup, newParentUIndex: interp.UIndex);''','''            var dirGroup = EntryCloner.CloneEntry(tDirGroup, newParentUIndex: interp.UIndex);
            Rename(dirGroup);''')
open(p,'w',encoding='utf-8').write(s); print('ok')
