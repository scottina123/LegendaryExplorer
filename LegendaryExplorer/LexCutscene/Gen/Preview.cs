using System.Numerics;
using LexCutscene.Util;

namespace LexCutscene.Gen;

/// <summary>
/// Software render of each shot through its camera: level triangles (flat shaded, depth-fogged) and simple actor
/// figures (body, head, a nose showing facing), with the shot label. Contact sheets of 4x4 frames for the agent to
/// review; with --node, start/middle/end frames of every shot of that node at a larger size.
/// </summary>
static class Preview
{
    static readonly (byte, byte, byte)[] ActorColours = [(70, 140, 235), (235, 140, 50), (90, 200, 110), (200, 90, 200), (220, 220, 80)];

    public static object Run(Plan plan, string outDir, string node)
    {
        var scene = Scene.Load(plan);
        Directory.CreateDirectory(outDir);
        var colours = new Dictionary<string, (byte, byte, byte)>();
        int ci = 0;
        foreach (var a in plan.Actors.Keys.OrderBy(a => a == "Player" ? 0 : 1)) colours[a] = ActorColours[ci++ % ActorColours.Length];
        var written = new List<string>();
        if (node != null)
        {
            var np = plan.Nodes.FirstOrDefault(n => n.Id.Equals(node, StringComparison.OrdinalIgnoreCase)) ?? throw new UsageException($"no node {node} in the plan");
            for (int i = 0; i < np.Shots.Count; i++)
            {
                var s = np.Shots[i];
                foreach (var (tag, t) in new[] { ("a", s.Start + 0.02f), ("b", (s.Start + s.End) / 2), ("c", s.End - 0.05f) })
                {
                    var c = Render(scene, np, s, t, 768, 432, colours, $"{np.Id} shot {i + 1} {s.Size} {s.Type} on {s.Subject} {s.Move} t={t:0.0}s");
                    string path = Path.Combine(outDir, $"{np.Id}_shot{i + 1}{tag}.png");
                    c.Save(path); written.Add(path);
                }
            }
            return new { frames = written };
        }
        const int W = 384, H = 216, Cols = 4, Rows = 4;
        var frames = plan.Nodes.Where(n => !n.Keep).SelectMany(n => n.Shots.Select((s, i) => (n, s, i))).ToList();
        for (int page = 0; page * Cols * Rows < frames.Count; page++)
        {
            var sheet = new Canvas(Cols * W, Rows * (H + 14), (20, 20, 22));
            var chunk = frames.Skip(page * Cols * Rows).Take(Cols * Rows).ToList();
            for (int k = 0; k < chunk.Count; k++)
            {
                var (n, s, i) = chunk[k];
                var c = Render(scene, n, s, (s.Start + s.End) / 2, W, H, colours, null);
                int x = (k % Cols) * W, y = (k / Cols) * (H + 14);
                sheet.Paste(c, x, y + 14);
                string text = n.Text is { Length: > 30 } tx ? tx[..29] + "~" : n.Text ?? "";
                sheet.Text(x + 2, y + 3, $"{n.Id} {i + 1}/{n.Shots.Count} {s.Size} {s.Type} {Short(s.Subject)} {(s.Move != "static" ? "MOVE " : "")}{text}", (230, 230, 230), 1, false);
            }
            string path = Path.Combine(outDir, $"sheet_{page + 1:00}.png");
            sheet.Save(path); written.Add(path);
        }
        return new { sheets = written, frames = frames.Count, legend = "blue = Player, orange = owner, green = others; the small block on a head is the nose (facing). Each frame is the middle of its shot." };
    }

    static string Short(string s) => s is { Length: > 10 } ? s[..10] : s;

    public static Canvas Render(Scene scene, NodePlan np, ShotPlan shot, float t, int w, int h, Dictionary<string, (byte, byte, byte)> colours, string label)
    {
        var pose = Scene.CamAt(shot, t);
        var r = new Raster(w, h, pose);
        if (scene.Geo != null)
            foreach (var (a, b, c, _) in scene.Geo.Tris)
            {
                if (Vector3.DistanceSquared(a, pose.Pos) > 2500 * 2500) continue;
                r.Tri(a, b, c, (150, 150, 158), true);
            }
        var bodies = scene.BodiesAt(np, t);
        foreach (var (actor, (origin, eye)) in bodies.At)
        {
            float yaw = np.ActorKeys.TryGetValue(actor, out var keys) ? keys.LastOrDefault(k => k.T <= t + 1e-3f)?.Yaw ?? keys[0].Yaw : 0;
            var col = colours.GetValueOrDefault(actor, ((byte)200, (byte)200, (byte)200));
            r.Cylinder(new Vector3(origin.X, origin.Y, origin.Z - 88), eye.Z - 16 - (origin.Z - 88), 21, col);
            r.Sphere(eye + new Vector3(0, 0, 2), 11, col);
            var nose = eye + MathX.Dir(yaw) * 11 - new Vector3(0, 0, 2);
            r.Sphere(nose, 4, ((byte)240, (byte)240, (byte)240));
        }
        var canvas = r.ToCanvas();
        if (label != null) canvas.Text(4, 4, label, (240, 240, 240));
        return canvas;
    }

    /// <summary>Z-buffered triangle rasteriser with near-plane clipping (camera conventions as in MathX.Project).</summary>
    sealed class Raster
    {
        readonly int w, h; readonly float[] z; readonly Canvas canvas;
        readonly Vector3 cam, f, rgt, up; readonly float th, tv;
        const float Near = 4;

        public Raster(int w, int h, Pose p)
        {
            this.w = w; this.h = h; z = new float[w * h];
            canvas = new Canvas(w, h, (28, 30, 36));
            cam = p.Pos; f = MathX.Forward(p.Pitch, p.Yaw);
            rgt = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, f)); up = Vector3.Cross(f, rgt);
            th = MathF.Tan(p.Fov * MathX.Rad / 2); tv = th * 9f / 16f;
        }

        public Canvas ToCanvas() => canvas;

        public void Tri(Vector3 a, Vector3 b, Vector3 c, (byte R, byte G, byte B) col, bool fog)
        {
            var n = Vector3.Cross(b - a, c - a);
            if (n.LengthSquared() < 1e-6f) return;
            n = Vector3.Normalize(n);
            float lambert = 0.35f + 0.65f * MathF.Abs(Vector3.Dot(n, Vector3.Normalize(new Vector3(0.4f, 0.3f, 0.85f))));
            float facing = MathF.Abs(Vector3.Dot(n, f));
            float shade = 0.55f * lambert + 0.45f * facing;
            Span<Vector3> poly = stackalloc Vector3[4]; int count = 0;
            Span<Vector3> v = [ToCam(a), ToCam(b), ToCam(c)];
            for (int i = 0; i < 3; i++)
            {
                var p = v[i]; var q = v[(i + 1) % 3];
                bool pin = p.Z >= Near, qin = q.Z >= Near;
                if (pin) poly[count++] = p;
                if (pin != qin) { float u = (Near - p.Z) / (q.Z - p.Z); poly[count++] = Vector3.Lerp(p, q, u); }
            }
            if (count < 3) return;
            for (int i = 1; i < count - 1; i++) Fill(poly[0], poly[i], poly[i + 1], col, shade, fog);
        }

        Vector3 ToCam(Vector3 p) { var d = p - cam; return new Vector3(Vector3.Dot(d, rgt), Vector3.Dot(d, up), Vector3.Dot(d, f)); }

        void Fill(Vector3 a, Vector3 b, Vector3 c, (byte R, byte G, byte B) col, float shade, bool fog)
        {
            Vector3 S(Vector3 p) => new((p.X / (p.Z * th) * 0.5f + 0.5f) * w, (0.5f - p.Y / (p.Z * tv) * 0.5f) * h, 1 / p.Z);
            var p0 = S(a); var p1 = S(b); var p2 = S(c);
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(p0.X, MathF.Min(p1.X, p2.X)))), x1 = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(p0.X, MathF.Max(p1.X, p2.X))));
            int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(p0.Y, MathF.Min(p1.Y, p2.Y)))), y1 = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(p0.Y, MathF.Max(p1.Y, p2.Y))));
            if (x0 > x1 || y0 > y1) return;
            float area = (p1.X - p0.X) * (p2.Y - p0.Y) - (p1.Y - p0.Y) * (p2.X - p0.X);
            if (MathF.Abs(area) < 1e-6f) return;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float w0 = ((p1.X - px) * (p2.Y - py) - (p1.Y - py) * (p2.X - px)) / area;
                    float w1 = ((p2.X - px) * (p0.Y - py) - (p2.Y - py) * (p0.X - px)) / area;
                    float w2 = 1 - w0 - w1;
                    if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                    float iz = w0 * p0.Z + w1 * p1.Z + w2 * p2.Z;
                    int idx = y * w + x;
                    if (iz <= z[idx]) continue;
                    z[idx] = iz;
                    float s = shade;
                    if (fog) s *= Math.Clamp(1.15f - (1 / iz) / 1800f, 0.35f, 1f);
                    canvas.Set(x, y, ((byte)Math.Min(255, col.R * s), (byte)Math.Min(255, col.G * s), (byte)Math.Min(255, col.B * s)));
                }
        }

        public void Cylinder(Vector3 baseCentre, float height, float radius, (byte, byte, byte) col)
        {
            const int N = 12;
            for (int i = 0; i < N; i++)
            {
                var d0 = MathX.Dir(i * 360f / N) * radius; var d1 = MathX.Dir((i + 1) * 360f / N) * radius;
                var a = baseCentre + d0; var b = baseCentre + d1; var top = new Vector3(0, 0, height);
                Tri(a, b, b + top, col, false); Tri(a, b + top, a + top, col, false);
                Tri(baseCentre + top, a + top, b + top, col, false);
            }
        }

        public void Sphere(Vector3 c, float radius, (byte, byte, byte) col)
        {
            const int Lat = 6, Lon = 10;
            for (int i = 0; i < Lat; i++)
                for (int j = 0; j < Lon; j++)
                {
                    Vector3 P(int la, int lo)
                    {
                        float th0 = MathF.PI * la / Lat - MathF.PI / 2, ph = 2 * MathF.PI * lo / Lon;
                        return c + radius * new Vector3(MathF.Cos(th0) * MathF.Cos(ph), MathF.Cos(th0) * MathF.Sin(ph), MathF.Sin(th0));
                    }
                    Tri(P(i, j), P(i + 1, j), P(i + 1, j + 1), col, false);
                    Tri(P(i, j), P(i + 1, j + 1), P(i, j + 1), col, false);
                }
        }
    }
}
