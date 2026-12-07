using System.Numerics;
using LexCutscene.Dialogue;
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
        var wheelChoices = LoadWheelChoices(plan);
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
                    var c = Render(scene, np, s, t, 768, 432, colours, $"{np.Id} shot {i + 1} {s.Size} {s.Type} on {s.Subject} {s.Move} t={t:0.0}s",
                        np.IsWheelHub ? wheelChoices.GetValueOrDefault(np.Id) : null);
                    string path = Path.Combine(outDir, $"{np.Id}_shot{i + 1}{tag}.png");
                    c.Save(path); written.Add(path);
                }
            }
            return new { frames = written };
        }
        const int W = 384, H = 216, Cols = 4, Rows = 4;
        string framesDir = Path.Combine(outDir, "frames");
        Directory.CreateDirectory(framesDir);
        var frames = plan.Nodes.Where(n => !n.Keep).SelectMany(n => n.Shots.Select((s, i) => (n, s, i))).ToList();
        for (int page = 0; page * Cols * Rows < frames.Count; page++)
        {
            var sheet = new Canvas(Cols * W, Rows * (H + 14), (20, 20, 22));
            var chunk = frames.Skip(page * Cols * Rows).Take(Cols * Rows).ToList();
            for (int k = 0; k < chunk.Count; k++)
            {
                var (n, s, i) = chunk[k];
                var c = Render(scene, n, s, (s.Start + s.End) / 2, W, H, colours, null,
                    n.IsWheelHub ? wheelChoices.GetValueOrDefault(n.Id) : null);
                c.Save(Path.Combine(framesDir, $"{n.Id}_s{i + 1}.png"));
                int x = (k % Cols) * W, y = (k / Cols) * (H + 14);
                sheet.Paste(c, x, y + 14);
                string text = n.Text is { Length: > 30 } tx ? tx[..29] + "~" : n.Text ?? "";
                sheet.Text(x + 2, y + 3, $"{n.Id} {i + 1}/{n.Shots.Count} {(n.IsWheelHub ? "[WHEEL] " : "")}{s.Size} {s.Type} {Short(s.Subject)} {(s.Move != "static" ? "MOVE " : "")}{text}", (230, 230, 230), 1, false);
            }
            string path = Path.Combine(outDir, $"sheet_{page + 1:00}.png");
            sheet.Save(path); written.Add(path);
        }
        string sbPath = Path.Combine(outDir, "storyboard.html");
        Storyboard.Generate(plan, sbPath, previewDir: outDir);
        return new { sheets = written, frames = frames.Count, framesDir, storyboard = sbPath, legend = "blue = Player, orange = owner, green = others; articulated limbs reflect live AnimSequence pose; yellow visor arrow shows facing & head pitch. Each frame is the middle of its shot." };
    }

    static string Short(string s) => s is { Length: > 10 } ? s[..10] : s;

    public static Canvas Render(Scene scene, NodePlan np, ShotPlan shot, float t, int w, int h, Dictionary<string, (byte, byte, byte)> colours, string label, List<(string Category, string Text)> wheelChoices = null)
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
            float fallbackYaw = np.ActorKeys.TryGetValue(actor, out var keys) && keys.Count > 0 ? keys.LastOrDefault(k => k.T <= t + 1e-3f)?.Yaw ?? keys[0].Yaw : 0;
            float yaw = bodies.Yaw.TryGetValue(actor, out var liveYaw) ? liveYaw : fallbackYaw;
            var col = colours.GetValueOrDefault(actor, ((byte)200, (byte)200, (byte)200));
            var (ps, weight, walking) = ActivePose(np, actor, t);
            DrawFigure(r, origin, eye, yaw, col, ps, weight, walking);
        }
        var canvas = r.ToCanvas();
        if (np.IsWheelHub) DrawWheelOverlay(canvas, wheelChoices);
        if (label != null) canvas.Text(4, 4, label, (240, 240, 240));
        return canvas;
    }

    static Dictionary<string, List<(string Category, string Text)>> LoadWheelChoices(Plan plan)
    {
        var map = new Dictionary<string, List<(string Category, string Text)>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (string.IsNullOrWhiteSpace(plan.Pcc) || !File.Exists(Env.ResolvePackage(plan.Pcc))) return map;
            var doc = DialogueReader.Read(plan.Pcc, plan.Conversation, plan.Main);
            foreach (var hub in plan.Nodes.Where(n => n.IsWheelHub))
            {
                var dn = doc.Node(hub.Id);
                if (dn == null || dn.Next.Count <= 1) continue;
                var list = new List<(string Category, string Text)>();
                foreach (var rid in dn.Next)
                    if (doc.Node(rid) is { } rn)
                        list.Add((rn.Category ?? "", !string.IsNullOrWhiteSpace(rn.Paraphrase) ? rn.Paraphrase : rn.Text ?? rid));
                if (list.Count > 0) map[hub.Id] = list;
            }
        }
        catch { /* preview works without dialogue choices */ }
        return map;
    }

    /// <summary>Draws a mock ME3 dialogue wheel overlay at the bottom center of wheel-hub preview frames.</summary>
    static void DrawWheelOverlay(Canvas c, List<(string Category, string Text)> choices)
    {
        int cx = c.W / 2, cy = c.H - Math.Max(20, c.H / 9);
        float rx = Math.Max(14f, c.W * 0.045f), ry = rx * 0.52f;
        // Subtle dark vignette strip behind wheel text so labels stay readable
        for (int y = Math.Max(0, cy - (int)ry - 16); y < c.H; y++)
            for (int x = 0; x < c.W; x++) c.Blend(x, y, (8, 12, 18), 0.42f);
        // Wheel ring (blue ellipse)
        for (int s = 0; s < 36; s++)
        {
            float a0 = s * MathF.PI * 2f / 36f, a1 = (s + 1) * MathF.PI * 2f / 36f;
            c.Line(cx + MathF.Cos(a0) * rx, cy + MathF.Sin(a0) * ry, cx + MathF.Cos(a1) * rx, cy + MathF.Sin(a1) * ry, (70, 165, 245), 2);
        }
        c.Disc(cx, cy, Math.Max(3f, ry * 0.35f), (25, 45, 70));
        c.Text(c.W - 58, 4, "WHEEL", (110, 200, 255), 1, true);
        if (choices == null || choices.Count == 0) return;

        string Trim(string s, int max) => s.Length > max ? s[..(max - 1)] + "~" : s;
        int maxChars = c.W >= 600 ? 28 : 17;
        foreach (var (cat, txt) in choices)
        {
            string label = Trim(txt, maxChars);
            int tx, ty;
            if (cat.Contains("INVESTIGATE", StringComparison.OrdinalIgnoreCase))
            {
                tx = Math.Max(4, cx - (int)rx - 12 - label.Length * 6); ty = cy - 4;
                c.Line(cx - rx, cy, cx - rx - 10, cy, (140, 210, 255), 1);
            }
            else if (cat.Contains("DISAGREE", StringComparison.OrdinalIgnoreCase) || cat.Contains("RENEGADE", StringComparison.OrdinalIgnoreCase))
            {
                tx = Math.Min(c.W - label.Length * 6 - 4, cx + (int)rx + 12); ty = Math.Min(c.H - 10, cy + (int)ry + 2);
                c.Line(cx + rx * 0.8f, cy + ry * 0.5f, tx - 3, ty + 4, (245, 115, 105), 1);
            }
            else if (cat.Contains("AGREE", StringComparison.OrdinalIgnoreCase) || cat.Contains("PARAGON", StringComparison.OrdinalIgnoreCase))
            {
                tx = Math.Min(c.W - label.Length * 6 - 4, cx + (int)rx + 12); ty = Math.Max(4, cy - (int)ry - 10);
                c.Line(cx + rx * 0.8f, cy - ry * 0.5f, tx - 3, ty + 4, (120, 205, 255), 1);
            }
            else
            {
                tx = Math.Min(c.W - label.Length * 6 - 4, cx + (int)rx + 12); ty = cy - 4;
                c.Line(cx + rx, cy, tx - 3, ty + 4, (170, 220, 255), 1);
            }
            c.Text(tx, ty, label, (235, 245, 255), 1, false);
        }
    }

    static (PoseSample Pose, float Weight, bool Walking) ActivePose(NodePlan np, string actor, float t)
    {
        if (!np.Gestures.TryGetValue(actor, out var gp)) return (null, 0, false);
        GestureKey active = null;
        foreach (var k in gp.Keys)
        {
            if (k.T > t + 0.01f) continue;
            float len = Clips.Length(k.Set, k.Anim);
            if (float.IsNaN(len) || len <= 0) len = 2.5f;
            float end = k.T + (len - k.StartOffset) / MathF.Max(0.1f, k.Rate);
            if (t <= end + 0.05f || k.PlayUntilNext) active = k;
        }
        if (active != null)
        {
            float ct = MathF.Max(0, (t - active.T) * MathF.Max(0.1f, active.Rate) + active.StartOffset);
            return (AnimCatalog.SamplePose(active.Set, active.Anim, ct), Math.Clamp(active.Weight, 0.2f, 1f), active.Why == "walk");
        }
        if (gp.StartPoseSet != null && gp.StartPoseAnim != null)
            return (AnimCatalog.SamplePose(gp.StartPoseSet, gp.StartPoseAnim, gp.StartPoseOffset + t), 0.35f, false);
        return (null, 0, false);
    }

    static void DrawFigure(Raster r, Vector3 origin, Vector3 eye, float yaw, (byte R, byte G, byte B) col, PoseSample ps, float weight, bool walking)
    {
        float footZ = origin.Z - 88f;
        float h = Math.Clamp(eye.Z - footZ, 125f, 195f);
        float torsoYaw = yaw + (ps?.TorsoYaw ?? 0) * weight * 0.45f;
        var fwd = MathX.Dir(torsoYaw);
        var rgt = new Vector3(-fwd.Y, fwd.X, 0);
        var up = Vector3.UnitZ;

        var dark = ((byte)(col.R * 0.65f), (byte)(col.G * 0.65f), (byte)(col.B * 0.65f));
        var skin = ((byte)Math.Min(255, col.R + 40), (byte)Math.Min(255, col.G + 35), (byte)Math.Min(255, col.B + 30));

        var pelvis = new Vector3(origin.X, origin.Y, footZ + h * 0.53f);
        var chest = new Vector3(origin.X, origin.Y, footZ + h * 0.80f);
        var neck = new Vector3(origin.X, origin.Y, eye.Z - 11f);

        // Torso & pelvis
        r.Segment(pelvis, chest, 14f, col);
        r.Segment(chest, neck, 8f, dark);

        // Legs (animated stride when walking)
        float stride = walking && ps != null ? MathF.Sin(ps.WalkPhase) * 20f : 0f;
        for (int side = -1; side <= 1; side += 2)
        {
            var hip = pelvis + rgt * (side * 10f);
            float swing = side * stride;
            var knee = new Vector3(hip.X, hip.Y, footZ + h * 0.27f) + fwd * (swing * 0.55f);
            var foot = new Vector3(hip.X, hip.Y, footZ + 4f) + fwd * swing;
            r.Segment(hip, knee, 7.5f, dark);
            r.Segment(knee, foot, 6f, dark);
        }

        // Articulated arms driven by AnimCatalog.SamplePose
        float ArmAngle(float deg) => Math.Clamp(deg * weight, 0f, 95f) * MathX.Rad;
        for (int side = -1; side <= 1; side += 2)
        {
            var sh = chest + rgt * (side * 19f) + up * 4f;
            float raise = side < 0 ? ArmAngle(ps?.LeftArmRaise ?? 6f) : ArmAngle(ps?.RightArmRaise ?? 6f);
            float outDeg = (side < 0 ? -(ps?.LeftArmOut ?? 0f) : (ps?.RightArmOut ?? 0f)) * weight * 0.5f;
            float elbowBend = Math.Clamp((side < 0 ? ps?.LeftElbowBend ?? 12f : ps?.RightElbowBend ?? 12f) * weight, 8f, 115f) * MathX.Rad;
            if (walking && ps != null) raise = MathF.Max(raise, MathF.Abs(MathF.Sin(ps.WalkPhase)) * 0.35f);

            var upperDir = Vector3.Normalize(-up * MathF.Cos(raise) + fwd * MathF.Sin(raise) + rgt * (side * (0.18f + MathF.Max(0, outDeg / 90f))));
            var elbow = sh + upperDir * 28f;
            var foreDir = Vector3.Normalize(upperDir * MathF.Cos(elbowBend) + fwd * MathF.Sin(elbowBend) + up * (MathF.Sin(elbowBend) * 0.45f) - rgt * (side * 0.15f));
            var hand = elbow + foreDir * 26f;

            r.Segment(sh, elbow, 5.5f, col);
            r.Segment(elbow, hand, 4.5f, skin);
            r.Sphere(hand, 4.5f, skin);
        }

        // Head + high-visibility yellow facing visor/arrow reflecting live yaw & head pitch/yaw
        float headYaw = yaw + (ps?.HeadYaw ?? 0) * weight * 0.65f;
        float headPitch = Math.Clamp((ps?.HeadPitch ?? 0) * weight * 0.65f, -35f, 35f);
        var headFwd = MathX.Forward(headPitch, headYaw);
        var headPos = eye + new Vector3(0, 0, 2);
        r.Sphere(headPos, 10.5f, col);
        r.Segment(headPos + headFwd * 6f, headPos + headFwd * 22f, 2.8f, ((byte)245, (byte)225, (byte)75));
        r.Sphere(headPos + headFwd * 11f, 3.6f, ((byte)250, (byte)245, (byte)220));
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

        public void Segment(Vector3 a, Vector3 b, float radius, (byte, byte, byte) col)
        {
            var axis = b - a;
            float len = axis.Length();
            if (len < 1e-3f) return;
            var dir = axis / len;
            var refUp = MathF.Abs(dir.Z) < 0.92f ? Vector3.UnitZ : Vector3.UnitX;
            var u = Vector3.Normalize(Vector3.Cross(dir, refUp)) * radius;
            var v = Vector3.Cross(dir, u);
            const int N = 6;
            for (int i = 0; i < N; i++)
            {
                float a0 = 2f * MathF.PI * i / N, a1 = 2f * MathF.PI * (i + 1) / N;
                var o0 = u * MathF.Cos(a0) + v * MathF.Sin(a0);
                var o1 = u * MathF.Cos(a1) + v * MathF.Sin(a1);
                Tri(a + o0, a + o1, b + o1, col, false);
                Tri(a + o0, b + o1, b + o0, col, false);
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
