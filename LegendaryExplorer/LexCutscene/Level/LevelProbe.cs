using System.Numerics;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LexCutscene.Dialogue;
using LexCutscene.Util;

namespace LexCutscene.Level;

sealed class ProbeResult
{
    public float[] Center; public float Radius, FloorZ, PawnZ;
    public List<string> Packages = new(), Notes = new();
    public List<string> SiblingLevels = new();
    public List<string> SceneCaptures = new();
    public List<Spot> Spots = new();
    public List<NamedPoint> NavPoints = new(), StageBones = new();
    public string Map; public float CmPerPixel;
    public string Legend = "Top-down, +X right, +Y down (as seen from above). Grey = walls/furniture between knee and head height; " +
                           "green = clear floor at this storey (brighter = more room); blue dots = navigation points; orange = stage marks; " +
                           "white S# = candidate spots for actors (best first). Grid lines every 100 cm, world coordinates on the edges.";
}

sealed class Spot { public string Id; public float[] Pos; public float Clearance; public float NavDistance; }
sealed class NamedPoint { public string Name; public float[] Pos; public float Yaw; }

/// <summary>"Looking at a level": where people can stand, how much room there is, and a map the agent can read.</summary>
static class LevelProbe
{
    public const float PawnAboveFloor = 88; // pawn origin height over the floor

    public static ProbeResult Run(List<string> packages, Vector3 around, float radius, List<GeoExclude> excludes, string outDir, StageInfo stage = null, Geometry geo = null, bool includeSiblings = false)
    {
        var siblings = DiscoverSiblings(packages);
        var loadList = includeSiblings
            ? packages.Concat(siblings).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : packages;
        geo ??= Geometry.Load(loadList, around, radius, excludes);
        var res = new ProbeResult { Center = MathX.A(around), Radius = radius, Packages = loadList, SiblingLevels = siblings };
        res.Notes.AddRange(geo.Notes);
        res.Notes.Add($"{geo.Meshes.Count} mesh instances, {geo.Tris.Count} triangles, {geo.NavPoints.Count} navigation points within {radius} cm");
        if (siblings.Count > 0 && !includeSiblings)
            res.Notes.Add($"sibling dressing levels available (pass --include-siblings to probe their props): {string.Join(", ", siblings)}");
        // Scan loaded packages + discovered sibling dressing levels for active SceneCapture2DActors (e.g. Project Variety's
        // SceneCapCam) whose RTT can bleed onto static BioStage wheel cameras if not guarded.
        foreach (var pkg in loadList.Concat(siblings).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string resolved = Env.TryResolvePackage(pkg);
            if (resolved == null) continue;
            try
            {
                using var pcc = Env.Open(resolved);
                foreach (var sc in pcc.Exports.Where(e => e.ClassName == "SceneCapture2DActor" && !e.IsDefaultObject))
                {
                    if (sc.GetProperty<BoolProperty>("bHidden")?.Value == true) continue;
                    string tag = sc.GetProperty<NameProperty>("Tag")?.Value.Instanced ?? sc.ObjectName.Instanced;
                    string entry = $"{Path.GetFileName(resolved)}: {sc.ObjectName.Instanced} (Tag={tag})";
                    res.SceneCaptures.Add(entry);
                }
            }
            catch { }
        }
        if (res.SceneCaptures.Count > 0)
            res.Notes.Add($"WARNING: active SceneCapture2DActor(s) found ({string.Join("; ", res.SceneCaptures)}) — Compiler.WriteWheelCameras guards SceneCapCam automatically");
        // Reference storey: the floor under the conversation's own stage marks when known (BioWare put people there),
        // else under the probe centre.
        var markFloors = (stage?.Bones.Where(b => b.IsNode) ?? []).Select(b => geo.Floor(b.World + new Vector3(0, 0, 150), 400)).OfType<float>().OrderBy(z => z).ToList();
        float floorZ = markFloors.Count > 0 ? markFloors[markFloors.Count / 2] : geo.Floor(around + new Vector3(0, 0, 120), 600) ?? around.Z - PawnAboveFloor;
        if (markFloors.Count > 0) res.Notes.Add($"floor under the stage marks: {string.Join(", ", markFloors.Select(z => z.ToString("0")))} (using {floorZ:0})");
        res.FloorZ = MathF.Round(floorZ, 1);
        res.PawnZ = MathF.Round(floorZ + PawnAboveFloor, 1);

        // Walkable cells at this storey, with clearance.
        const float step = 40;
        var cells = new List<(Vector3 P, float Clear)>();
        for (float x = around.X - radius; x <= around.X + radius; x += step)
            for (float y = around.Y - radius; y <= around.Y + radius; y += step)
            {
                if (MathX.FlatDist(new Vector3(x, y, 0), around) > radius) continue;
                var f = geo.Floor(new Vector3(x, y, floorZ + 150), 300);
                if (f is not { } fz || MathF.Abs(fz - floorZ) > 30) continue;
                var p = new Vector3(x, y, fz);
                cells.Add((p, geo.Clearance(p)));
            }

        // Candidate spots: the roomiest cells, spaced out; nav points raise confidence that the floor is real.
        foreach (var c in cells.OrderByDescending(c => c.Clear).ThenBy(c => MathX.FlatDist(c.P, around)))
        {
            if (c.Clear < 60) break;
            if (res.Spots.Any(s => MathX.FlatDist(new Vector3(s.Pos[0], s.Pos[1], 0), c.P) < 110)) continue;
            float nav = geo.NavPoints.Count == 0 ? -1 : geo.NavPoints.Min(n => MathX.FlatDist(n.Pos, c.P));
            res.Spots.Add(new Spot { Id = "S" + (res.Spots.Count + 1), Pos = MathX.A(c.P + new Vector3(0, 0, PawnAboveFloor)), Clearance = MathF.Round(c.Clear), NavDistance = MathF.Round(nav) });
            if (res.Spots.Count >= 30) break;
        }
        foreach (var n in geo.NavPoints) res.NavPoints.Add(new NamedPoint { Name = n.Class, Pos = MathX.A(n.Pos) });
        if (stage != null)
            foreach (var b in stage.Bones.Where(b => b.IsNode)) res.StageBones.Add(new NamedPoint { Name = b.Name, Pos = MathX.A(b.World), Yaw = MathF.Round(b.Yaw, 1) });

        if (outDir != null)
        {
            var map = new TopDown(around, radius, 760);
            map.DrawGeometry(geo, floorZ);
            foreach (var c in cells) map.FloorCell(c.P, step, c.Clear);
            map.Grid();
            foreach (var n in geo.NavPoints) map.Point(n.Pos, (70, 130, 255), 2.5f);
            foreach (var b in res.StageBones) map.Mark(V(b.Pos), b.Yaw, (255, 150, 40), b.Name);
            foreach (var s in res.Spots) map.Label(V(s.Pos), (240, 240, 240), s.Id);
            Directory.CreateDirectory(outDir);
            res.Map = Path.GetFullPath(Path.Combine(outDir, "probe.png"));
            res.CmPerPixel = map.CmPerPixel;
            map.Canvas.Save(res.Map);
        }
        return res;
    }

    /// <summary>Finds co-loaded sibling BioD_* / BioA_* dressing packages for the same area/room (e.g. BioA_Nor_100Cabin -> BioD_Nor_100cabin, BioD_Nor_103CabinExtras...).</summary>
    public static List<string> DiscoverSiblings(IEnumerable<string> packages)
    {
        var given = packages.Select(p => Path.GetFileNameWithoutExtension(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prefixes = new List<(string Area, string RoomWord)>();
        foreach (var name in given)
        {
            var parts = name.Split('_');
            if (parts.Length < 3 || !(parts[0].Equals("BioA", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("BioD", StringComparison.OrdinalIgnoreCase)))
                continue;
            string area = parts[1];
            string room = parts[2];
            // Extract trailing alphabetic room keyword (e.g. "100Cabin" -> "Cabin") and numeric prefix ("100").
            string word = new string(room.SkipWhile(char.IsDigit).ToArray());
            if (word.Length >= 4) prefixes.Add((area, word));
        }
        if (prefixes.Count == 0) return [];
        Env.InitLib();
        var loaded = MELoadedFiles.GetFilesLoadedInGame(MEGame.LE3, includeModDLC: true);
        var found = new List<string>();
        foreach (var fn in loaded.Keys)
        {
            if (!fn.EndsWith(".pcc", StringComparison.OrdinalIgnoreCase) || fn.Contains("_LOC_", StringComparison.OrdinalIgnoreCase)) continue;
            string stem = Path.GetFileNameWithoutExtension(fn);
            if (given.Contains(stem)) continue;
            var parts = stem.Split('_');
            if (parts.Length < 3 || !(parts[0].Equals("BioD", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("BioA", StringComparison.OrdinalIgnoreCase))) continue;
            if (stem.Contains("Conv", StringComparison.OrdinalIgnoreCase) || stem.Contains("Rom", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var (area, word) in prefixes)
                if (parts[1].Equals(area, StringComparison.OrdinalIgnoreCase) && parts[2].Contains(word, StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(fn);
                    break;
                }
        }
        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
    }

    static Vector3 V(float[] a) => new(a[0], a[1], a[2]);
}

/// <summary>Top-down map renderer shared by the probe and the plan preview.</summary>
sealed class TopDown
{
    public readonly Canvas Canvas;
    public readonly float CmPerPixel;
    readonly Vector3 center; readonly float radius; readonly int size;

    public TopDown(Vector3 center, float radius, int size)
    {
        this.center = center; this.radius = radius; this.size = size;
        CmPerPixel = 2 * radius / size;
        Canvas = new Canvas(size, size, (34, 34, 38));
    }

    public Vector2 Px(Vector3 p) => new((p.X - center.X + radius) / CmPerPixel, (p.Y - center.Y + radius) / CmPerPixel);

    public void DrawGeometry(Geometry geo, float floorZ)
    {
        foreach (var (a, b, c, _) in geo.Tris)
        {
            float lo = MathF.Min(a.Z, MathF.Min(b.Z, c.Z)), hi = MathF.Max(a.Z, MathF.Max(b.Z, c.Z));
            if (hi < floorZ + 25 || lo > floorZ + 200) continue;
            var n = Vector3.Cross(b - a, c - a);
            if (n.LengthSquared() > 1e-6f && MathF.Abs(Vector3.Normalize(n).Z) > 0.8f && hi < floorZ + 40) continue; // steps/floor plates, not obstacles
            Fill(Px(a), Px(b), Px(c), (120, 120, 128));
        }
    }

    void Fill(Vector2 a, Vector2 b, Vector2 c, (byte, byte, byte) col)
    {
        int x0 = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))), x1 = (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X)));
        int y0 = (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))), y1 = (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)));
        if (x1 < 0 || y1 < 0 || x0 >= size || y0 >= size) return;
        float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (MathF.Abs(area) < 0.5f)
        {
            // Wall seen edge-on: draw its outline.
            Canvas.Line(a.X, a.Y, b.X, b.Y, col); Canvas.Line(b.X, b.Y, c.X, c.Y, col); Canvas.Line(c.X, c.Y, a.X, a.Y, col);
            return;
        }
        for (int y = Math.Max(0, y0); y <= Math.Min(size - 1, y1); y++)
            for (int x = Math.Max(0, x0); x <= Math.Min(size - 1, x1); x++)
            {
                float px = x + 0.5f, py = y + 0.5f;
                float w0 = (b.X - a.X) * (py - a.Y) - (b.Y - a.Y) * (px - a.X);
                float w1 = (c.X - b.X) * (py - b.Y) - (c.Y - b.Y) * (px - b.X);
                float w2 = (a.X - c.X) * (py - c.Y) - (a.Y - c.Y) * (px - c.X);
                if ((w0 >= 0 && w1 >= 0 && w2 >= 0) || (w0 <= 0 && w1 <= 0 && w2 <= 0)) Canvas.Set(x, y, col);
            }
    }

    public void FloorCell(Vector3 p, float step, float clearance)
    {
        var c = Px(p); float h = step / CmPerPixel / 2;
        float g = Math.Clamp(clearance / 120f, 0, 1);
        var col = ((byte)(30 + 20 * g), (byte)(70 + 120 * g), (byte)(40 + 30 * g));
        for (int y = (int)(c.Y - h); y < (int)(c.Y + h); y++)
            for (int x = (int)(c.X - h); x < (int)(c.X + h); x++)
                if ((uint)x < size && (uint)y < size)
                {
                    int i = (y * size + x) * 3;
                    if (Canvas.Px[i] == 34 && Canvas.Px[i + 1] == 34) Canvas.Set(x, y, col); // don't paint over walls
                }
    }

    public void Grid()
    {
        float start = MathF.Ceiling((center.X - radius) / 100) * 100;
        for (float x = start; x <= center.X + radius; x += 100)
        {
            float px = Px(new Vector3(x, 0, 0)).X;
            for (int y = 0; y < size; y += 3) Canvas.Blend((int)px, y, (200, 200, 200), 0.18f);
            if (((int)MathF.Round(x) / 100) % 2 == 0) Canvas.Text((int)px + 2, 2, ((int)x).ToString(), (180, 180, 180));
        }
        start = MathF.Ceiling((center.Y - radius) / 100) * 100;
        for (float y = start; y <= center.Y + radius; y += 100)
        {
            float py = Px(new Vector3(0, y, 0)).Y;
            for (int x = 0; x < size; x += 3) Canvas.Blend(x, (int)py, (200, 200, 200), 0.18f);
            if (((int)MathF.Round(y) / 100) % 2 == 0) Canvas.Text(2, (int)py + 2, ((int)y).ToString(), (180, 180, 180));
        }
        Canvas.Text(size - 60, size - 12, "+X >", (220, 220, 220));
        Canvas.Text(size - 30, size - 40, "+Y", (220, 220, 220));
    }

    public void Point(Vector3 p, (byte, byte, byte) col, float r) { var c = Px(p); Canvas.Disc(c.X, c.Y, r, col); }

    public void Mark(Vector3 p, float yaw, (byte, byte, byte) col, string label)
    {
        var c = Px(p); Canvas.Disc(c.X, c.Y, 4, col);
        var d = MathX.Dir(yaw) * (28 / CmPerPixel);
        Canvas.Line(c.X, c.Y, c.X + d.X, c.Y + d.Y, col, 2);
        if (label != null) Canvas.Text((int)c.X + 6, (int)c.Y + 4, label, col);
    }

    public void Label(Vector3 p, (byte, byte, byte) col, string text)
    {
        var c = Px(p); Canvas.Disc(c.X, c.Y, 5, col); Canvas.Disc(c.X, c.Y, 2, (20, 20, 20));
        Canvas.Text((int)c.X + 7, (int)c.Y - 4, text, col);
    }

    /// <summary>A camera: position, view direction and field-of-view wedge.</summary>
    public void Camera(Vector3 p, float yaw, float hfov, (byte, byte, byte) col, string label)
    {
        var c = Px(p);
        float len = 120 / CmPerPixel;
        var l = MathX.Dir(yaw - hfov / 2) * len; var r = MathX.Dir(yaw + hfov / 2) * len;
        Canvas.Line(c.X, c.Y, c.X + l.X, c.Y + l.Y, col); Canvas.Line(c.X, c.Y, c.X + r.X, c.Y + r.Y, col);
        Canvas.Disc(c.X, c.Y, 3, col);
        if (label != null) Canvas.Text((int)c.X + 5, (int)c.Y + 5, label, col);
    }
}
