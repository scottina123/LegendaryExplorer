using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Dialogue;

static class Dump
{
    public static void Prop(Property p, int depth, IMEPackage pcc)
    {
        string ind = new string(' ', depth * 2);
        switch (p)
        {
            case StructProperty s:
                if (s.StructType is "Vector") { Console.WriteLine($"{ind}{p.Name} V({s.GetProp<FloatProperty>("X")?.Value},{s.GetProp<FloatProperty>("Y")?.Value},{s.GetProp<FloatProperty>("Z")?.Value})"); break; }
                Console.WriteLine($"{ind}{p.Name} ({s.StructType})"); foreach (var c in s.Properties) Prop(c, depth + 1, pcc); break;
            case ArrayProperty<StructProperty> a:
                Console.WriteLine($"{ind}{p.Name} [struct x{a.Count}]");
                for (int i = 0; i < Math.Min(a.Count, 2); i++) { Console.WriteLine($"{ind}  [{i}] ({a[i].StructType})"); foreach (var c in a[i].Properties) Prop(c, depth + 2, pcc); }
                break;
            case ArrayPropertyBase ab: Console.WriteLine($"{ind}{p.Name} [{ab.GetType().Name} x{ab.Count}] " + string.Join(",", ab.Properties.Take(5).Select(x => x is ObjectProperty o ? $"#{o.Value}" : x is NameProperty n ? n.Value.Instanced : x.ToString()))); break;
            case ObjectProperty o: Console.WriteLine($"{ind}{p.Name} = #{o.Value} {o.ResolveToEntry(pcc)?.ClassName}"); break;
            case NameProperty n: Console.WriteLine($"{ind}{p.Name} = '{n.Value.Instanced}'"); break;
            case FloatProperty f: Console.WriteLine($"{ind}{p.Name} = {f.Value}"); break;
            case IntProperty i: Console.WriteLine($"{ind}{p.Name} = {i.Value}"); break;
            case BoolProperty b: Console.WriteLine($"{ind}{p.Name} = {b.Value}"); break;
            case EnumProperty e: Console.WriteLine($"{ind}{p.Name} = {e.EnumType}.{e.Value.Instanced}"); break;
            case StrProperty st: Console.WriteLine($"{ind}{p.Name} = \"{st.Value}\""); break;
            case StringRefProperty sr: Console.WriteLine($"{ind}{p.Name} = strref {sr.Value}"); break;
            case ByteProperty by: Console.WriteLine($"{ind}{p.Name} = byte {by.Value}"); break;
            case NoneProperty: break;
            default: Console.WriteLine($"{ind}{p.Name} <{p.GetType().Name}>"); break;
        }
    }
    public static void Export(ExportEntry ex, int depth = 0)
    {
        Console.WriteLine($"{new string(' ', depth * 2)}== #{ex.UIndex} {ex.ClassName} {ex.ObjectName.Instanced}");
        foreach (var p in ex.GetProperties()) Prop(p, depth + 1, ex.FileRef);
    }
    public static void Interp(ExportEntry interp)
    {
        Export(interp);
        foreach (var g in interp.GetProperty<ArrayProperty<ObjectProperty>>("InterpGroups"))
        {
            var ge = (ExportEntry)g.ResolveToEntry(interp.FileRef);
            Export(ge, 1);
            foreach (var t in ge.GetProperty<ArrayProperty<ObjectProperty>>("InterpTracks") ?? new ArrayProperty<ObjectProperty>("InterpTracks")) Export((ExportEntry)t.ResolveToEntry(interp.FileRef), 2);
        }
    }
}
