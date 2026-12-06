using System.Net;
using System.Text;
using LexCutscene.Style;

namespace LexCutscene.Gen;

/// <summary>
/// Generates a self-contained dark-mode interactive HTML storyboard for rapid review and the final 5% human polish
/// (inspired by Cine-AI): shows beat structure, 3D preview / live capture frames, camera metadata, measured AnimCatalog
/// kinematics per gesture, checker status, filters, lightbox zoom, and copyable spec.json direction override snippets.
/// </summary>
static class Storyboard
{
    public static object Generate(Plan plan, string outPath, string previewDir = null, string captureDir = null, CheckResult check = null)
    {
        StyleModel style = null;
        try { style = StyleModel.Load(); } catch { }

        string outDir = Path.GetDirectoryName(Path.GetFullPath(outPath)) ?? ".";
        Directory.CreateDirectory(outDir);

        string RelPath(string target)
        {
            if (string.IsNullOrEmpty(target) || !File.Exists(target)) return null;
            return Path.GetRelativePath(outDir, Path.GetFullPath(target)).Replace('\\', '/');
        }

        // Index optional live capture sheets by node id (node_001_R55.png)
        var capSheets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(captureDir) && Directory.Exists(captureDir))
        {
            foreach (var f in Directory.GetFiles(captureDir, "node_*.png"))
            {
                string stem = Path.GetFileNameWithoutExtension(f);
                int idx = stem.LastIndexOf('_');
                if (idx > 0) capSheets[stem[(idx + 1)..]] = RelPath(f);
            }
        }

        var nodes = plan.Nodes.Where(n => !n.Keep).ToList();
        int totalShots = nodes.Sum(n => n.Shots.Count);
        float totalDur = nodes.Sum(n => n.Length);
        var beatIndices = nodes.Select(n => n.Beat).Distinct().OrderBy(b => b).ToList();
        var sb = new StringBuilder();

        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.AppendLine($"<title>Storyboard — {H(plan.Conversation)}</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("""
            :root { --bg:#0e1015; --card:#171b24; --card2:#1d2230; --border:#2b3245; --text:#e8ecf5; --muted:#95a0b8; --accent:#5fa8ff; --warm:#f5a64b; --ok:#4cd38c; --warn:#f3c14b; --err:#f26b6b; }
            * { box-sizing:border-box; }
            body { margin:0; font-family:system-ui,-apple-system,Segoe UI,Roboto,sans-serif; background:var(--bg); color:var(--text); line-height:1.45; }
            header { position:sticky; top:0; z-index:20; background:rgba(14,16,21,0.95); backdrop-filter:blur(8px); border-bottom:1px solid var(--border); padding:14px 22px; }
            .top { display:flex; flex-wrap:wrap; align-items:center; gap:12px; justify-content:space-between; }
            h1 { margin:0; font-size:18px; letter-spacing:0.2px; }
            .stats { display:flex; flex-wrap:wrap; gap:8px; font-size:12px; }
            .pill { padding:3px 9px; border-radius:999px; background:var(--card2); border:1px solid var(--border); color:var(--muted); }
            .pill.accent { color:var(--accent); border-color:#35598a; }
            .pill.ok { color:var(--ok); border-color:#266647; }
            .pill.warn { color:var(--warn); border-color:#786022; }
            .pill.err { color:var(--err); border-color:#7a2b2b; }
            .controls { display:flex; flex-wrap:wrap; gap:8px; margin-top:10px; align-items:center; }
            input, select, button { background:var(--card2); color:var(--text); border:1px solid var(--border); border-radius:6px; padding:6px 10px; font-size:12px; }
            button { cursor:pointer; }
            button:hover { border-color:var(--accent); }
            main { max-width:1440px; margin:0 auto; padding:18px 22px 60px; }
            .beat-hdr { margin:24px 0 10px; padding:8px 12px; background:linear-gradient(90deg,#1a2233,transparent); border-left:3px solid var(--accent); border-radius:4px; display:flex; gap:12px; align-items:center; flex-wrap:wrap; }
            .beat-hdr strong { font-size:14px; }
            .node { background:var(--card); border:1px solid var(--border); border-radius:10px; padding:14px; margin-bottom:14px; }
            .node.has-moment { border-color:#78532a; }
            .node-hdr { display:flex; flex-wrap:wrap; gap:8px; align-items:center; justify-content:space-between; margin-bottom:8px; }
            .node-id { font-weight:700; font-size:15px; color:var(--accent); }
            .line { font-size:15px; color:#fff; margin:6px 0 12px; padding:8px 12px; background:var(--card2); border-radius:6px; border-left:3px solid var(--warm); }
            .line.silent { color:var(--muted); font-style:italic; border-left-color:var(--border); }
            .shots { display:grid; grid-template-columns:repeat(auto-fill,minmax(270px,1fr)); gap:10px; margin-bottom:10px; }
            .shot { background:#11141c; border:1px solid var(--border); border-radius:8px; overflow:hidden; }
            .shot img { width:100%; display:block; cursor:zoom-in; background:#090b0f; aspect-ratio:16/9; object-fit:cover; }
            .shot-meta { padding:7px 9px; font-size:11.5px; color:var(--muted); display:flex; flex-wrap:wrap; gap:6px; justify-content:space-between; }
            .shot-meta b { color:var(--text); }
            .cap-sheet { margin:8px 0 10px; }
            .cap-sheet img { width:100%; max-height:240px; object-fit:contain; border-radius:6px; border:1px solid #2b4c3b; cursor:zoom-in; background:#090b0f; }
            .perf { display:grid; grid-template-columns:repeat(auto-fit,minmax(300px,1fr)); gap:8px; margin-top:8px; }
            .actor-box { background:var(--card2); border:1px solid var(--border); border-radius:7px; padding:8px 10px; font-size:12px; }
            .actor-name { font-weight:600; color:var(--warm); margin-bottom:4px; }
            .gkey { padding:4px 0; border-top:1px dashed #293142; }
            .tag { display:inline-block; font-size:10.5px; padding:1px 6px; border-radius:4px; background:#252d3f; color:#b8c7e4; margin:2px 3px 0 0; }
            .tag.nod { background:#4b3519; color:#ffd08a; }
            .tag.high { background:#4a2328; color:#ff9ea8; }
            .override { margin-top:10px; padding-top:8px; border-top:1px solid var(--border); display:flex; flex-wrap:wrap; gap:6px; align-items:center; font-size:11.5px; }
            .override code { background:#0d1017; padding:4px 8px; border-radius:5px; color:#a9d4ff; font-size:11px; flex:1; min-width:220px; overflow-x:auto; }
            #lightbox { position:fixed; inset:0; background:rgba(0,0,0,0.88); display:none; align-items:center; justify-content:center; z-index:50; padding:20px; cursor:zoom-out; }
            #lightbox img { max-width:95vw; max-height:92vh; border-radius:8px; box-shadow:0 10px 40px #000; }
            .check-box { margin-bottom:14px; padding:10px 14px; border-radius:8px; background:var(--card); border:1px solid var(--border); font-size:12px; }
            .check-box ul { margin:4px 0 0 18px; padding:0; }
            """);
        sb.AppendLine("</style></head><body>");

        sb.AppendLine("<header><div class=\"top\">");
        sb.AppendLine($"<div><h1>{H(plan.Conversation)}</h1></div>");
        sb.AppendLine("<div class=\"stats\">");
        sb.AppendLine($"<span class=\"pill accent\">director: {H(plan.Director ?? "bioware_default")}</span>");
        sb.AppendLine($"<span class=\"pill\">{nodes.Count} nodes</span>");
        sb.AppendLine($"<span class=\"pill\">{totalShots} shots</span>");
        sb.AppendLine($"<span class=\"pill\">{totalDur:0.0}s</span>");
        sb.AppendLine($"<span class=\"pill\">seed {plan.Seed}</span>");
        if (check != null)
        {
            string cls = check.Ok ? (check.Warnings.Count == 0 ? "ok" : "warn") : "err";
            string txt = check.Ok ? $"check OK ({check.Warnings.Count} warn)" : $"check FAIL ({check.Hard.Count} hard, {check.Package.Count} pkg)";
            sb.AppendLine($"<span class=\"pill {cls}\">{H(txt)}</span>");
        }
        sb.AppendLine("</div></div>");

        sb.AppendLine("<div class=\"controls\">");
        sb.AppendLine("<input id=\"q\" type=\"search\" placeholder=\"Filter node ID, line, or clip...\" oninput=\"applyFilter()\">");
        sb.AppendLine("<select id=\"beatF\" onchange=\"applyFilter()\"><option value=\"\">All beats</option>");
        foreach (var b in beatIndices) sb.AppendLine($"<option value=\"{b}\">Beat {b}</option>");
        sb.AppendLine("</select>");
        sb.AppendLine("<select id=\"typeF\" onchange=\"applyFilter()\"><option value=\"\">All shot types</option><option value=\"two\">Two-shots</option><option value=\"ots\">OTS</option><option value=\"single\">Singles</option><option value=\"walk\">Walks</option><option value=\"moment\">Moments</option></select>");
        sb.AppendLine("<button onclick=\"copyAllOverrides()\">Copy Edited Directions JSON</button>");
        sb.AppendLine("</div></header><main>");

        if (check != null && (check.Hard.Count > 0 || check.Warnings.Count > 0 || check.Package.Count > 0))
        {
            sb.AppendLine("<div class=\"check-box\"><strong>Checker Report</strong><ul>");
            foreach (var h in check.Hard) sb.AppendLine($"<li style=\"color:var(--err)\">HARD: {H(h)}</li>");
            foreach (var p in check.Package) sb.AppendLine($"<li style=\"color:var(--err)\">PKG: {H(p)}</li>");
            foreach (var w in check.Warnings) sb.AppendLine($"<li style=\"color:var(--warn)\">WARN: {H(w)}</li>");
            sb.AppendLine("</ul></div>");
        }

        int curBeat = -999;
        foreach (var np in nodes)
        {
            if (np.Beat != curBeat)
            {
                curBeat = np.Beat;
                var bspec = plan.Spec?.Beats != null && curBeat >= 0 && curBeat < plan.Spec.Beats.Count ? plan.Spec.Beats[curBeat] : null;
                sb.AppendLine($"<div class=\"beat-hdr\" data-beat=\"{curBeat}\"><strong>Beat {curBeat}</strong>");
                if (bspec?.Mood != null) sb.AppendLine($"<span class=\"pill\">{H(bspec.Mood)}</span>");
                if (bspec?.Intimacy != null) sb.AppendLine($"<span class=\"pill\">{H(bspec.Intimacy)}</span>");
                if (bspec?.Pacing != null) sb.AppendLine($"<span class=\"pill\">pacing: {H(bspec.Pacing)}</span>");
                if (!string.IsNullOrWhiteSpace(bspec?.Notes)) sb.AppendLine($"<span style=\"color:var(--muted);font-size:12px\">{H(bspec.Notes)}</span>");
                sb.AppendLine("</div>");
            }

            var shotTypes = np.Shots.Select(s => s.Type).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (np.Gestures.Values.Any(g => g.Keys.Any(k => k.Why == "walk"))) shotTypes.Add("walk");
            if (np.Moment != null) shotTypes.Add("moment");
            string typesAttr = string.Join(",", shotTypes);
            string searchBlob = $"{np.Id} {np.Speaker} {np.Text} {string.Join(" ", np.Gestures.Values.SelectMany(g => g.Keys.Select(k => k.Set + "." + k.Anim)))}".ToLowerInvariant();

            sb.AppendLine($"<section class=\"node {(np.Moment != null ? "has-moment" : "")}\" data-node=\"{H(np.Id)}\" data-beat=\"{np.Beat}\" data-types=\"{H(typesAttr)}\" data-search=\"{H(searchBlob)}\">");
            sb.AppendLine("<div class=\"node-hdr\"><div>");
            sb.AppendLine($"<span class=\"node-id\">{H(np.Id)}</span> ");
            sb.AppendLine($"<span class=\"pill\">{H(np.Speaker ?? "none")}</span> ");
            sb.AppendLine($"<span class=\"pill\">{np.Length:0.0}s</span> ");
            sb.AppendLine($"<span class=\"pill\">{H(np.Mood ?? "")} / {H(np.Intimacy ?? "")}</span>");
            if (np.AfterWheel) sb.AppendLine(" <span class=\"pill accent\">wheel reply</span>");
            if (np.Moment != null) sb.AppendLine($" <span class=\"pill warn\">moment: {H(np.Moment)}</span>");
            if (np.Fade is { Length: >= 2 }) sb.AppendLine($" <span class=\"pill\">fade {np.Fade[0]:0.0}-{np.Fade[1]:0.0}s</span>");
            sb.AppendLine("</div></div>");

            if (!string.IsNullOrWhiteSpace(np.Text))
                sb.AppendLine($"<div class=\"line\">{H(np.Text)}</div>");
            else
                sb.AppendLine("<div class=\"line silent\">(silent / staging beat)</div>");

            if (capSheets.TryGetValue(np.Id, out var capImg) && capImg != null)
                sb.AppendLine($"<div class=\"cap-sheet\"><div style=\"font-size:11px;color:var(--ok);margin-bottom:3px\">Live LE3 Capture</div><img src=\"{H(capImg)}\" onclick=\"zoom(this.src)\"></div>");

            sb.AppendLine("<div class=\"shots\">");
            for (int i = 0; i < np.Shots.Count; i++)
            {
                var s = np.Shots[i];
                string frameImg = previewDir != null ? RelPath(Path.Combine(previewDir, "frames", $"{np.Id}_s{i + 1}.png")) : null;
                sb.AppendLine("<div class=\"shot\">");
                if (frameImg != null)
                    sb.AppendLine($"<img src=\"{H(frameImg)}\" loading=\"lazy\" onclick=\"zoom(this.src)\">");
                sb.AppendLine("<div class=\"shot-meta\">");
                sb.AppendLine($"<span><b>#{i + 1} {H(s.Size)} {H(s.Type)}</b> on {H(s.Subject)}</span>");
                sb.AppendLine($"<span>{s.Start:0.0}-{s.End:0.0}s | {H(s.Move)} | FOV {s.Fov:0}{(s.Held ? " | HELD" : "")}</span>");
                sb.AppendLine("</div></div>");
            }
            sb.AppendLine("</div>");

            if (np.Gestures.Count > 0)
            {
                sb.AppendLine("<div class=\"perf\">");
                foreach (var (actor, gp) in np.Gestures)
                {
                    sb.AppendLine("<div class=\"actor-box\">");
                    sb.AppendLine($"<div class=\"actor-name\">{H(actor)}</div>");
                    if (gp.StartPoseSet != null)
                        sb.AppendLine($"<div style=\"color:var(--muted);font-size:11px\">idle: {H(gp.StartPoseSet)}.{H(gp.StartPoseAnim)} (+{gp.StartPoseOffset:0.0}s)</div>");
                    foreach (var k in gp.Keys)
                    {
                        var meta = AnimCatalog.Get(k.Set, k.Anim, style);
                        sb.AppendLine("<div class=\"gkey\">");
                        sb.AppendLine($"<div><b>{k.T:0.00}s</b> {H(k.Set)}.<b>{H(k.Anim)}</b> <span style=\"color:var(--muted)\">w={k.Weight:0.00} in={k.BlendIn:0.00} ({H(k.Why ?? "")})</span></div>");
                        if (meta != null)
                        {
                            string armCls = meta.ArmEnergy >= 55 ? "tag high" : "tag";
                            sb.AppendLine($"<div><span class=\"{armCls}\">arm {meta.ArmEnergy:0}</span>");
                            if (meta.CorpusCount > 0) sb.AppendLine($"<span class=\"tag\">corpus {meta.CorpusCount}</span>");
                            foreach (var tg in meta.Tags)
                                sb.AppendLine($"<span class=\"{(tg == "head_nod" ? "tag nod" : "tag")}\">{H(tg)}</span>");
                            sb.AppendLine("</div>");
                        }
                        sb.AppendLine("</div>");
                    }
                    sb.AppendLine("</div>");
                }
                sb.AppendLine("</div>");
            }

            // Quick 5% human-polish override builder
            sb.AppendLine($"<div class=\"override\"><span>5% Polish:</span>");
            sb.AppendLine($"<select onchange=\"setOv('{H(np.Id)}','focus',this.value)\"><option value=\"\">focus (auto)</option><option>two</option><option>ots</option><option>speaker</option><option>listener</option></select>");
            sb.AppendLine($"<select onchange=\"setOv('{H(np.Id)}','size',this.value)\"><option value=\"\">size (auto)</option><option>CU</option><option>MCU</option><option>MS</option><option>WS</option></select>");
            sb.AppendLine($"<select onchange=\"setOv('{H(np.Id)}','move',this.value)\"><option value=\"\">move (auto)</option><option>static</option><option>push</option><option>drift</option><option>arc</option></select>");
            sb.AppendLine($"<code id=\"ov_{H(np.Id)}\">\"{H(np.Id)}\": {{}}</code>");
            sb.AppendLine($"<button onclick=\"copyOv('{H(np.Id)}')\">Copy</button></div>");

            sb.AppendLine("</section>");
        }

        sb.AppendLine("</main><div id=\"lightbox\" onclick=\"this.style.display='none'\"><img id=\"lbimg\"></div>");
        sb.AppendLine("<script>");
        sb.AppendLine("""
            const overrides = {};
            function zoom(src) { document.getElementById('lbimg').src = src; document.getElementById('lightbox').style.display = 'flex'; }
            function applyFilter() {
              const q = document.getElementById('q').value.trim().toLowerCase();
              const b = document.getElementById('beatF').value;
              const t = document.getElementById('typeF').value;
              document.querySelectorAll('section.node').forEach(el => {
                const okQ = !q || el.dataset.search.includes(q);
                const okB = !b || el.dataset.beat === b;
                const okT = !t || el.dataset.types.split(',').includes(t);
                el.style.display = (okQ && okB && okT) ? '' : 'none';
              });
            }
            function setOv(id, key, val) {
              overrides[id] = overrides[id] || {};
              if (!val) delete overrides[id][key]; else overrides[id][key] = val;
              if (Object.keys(overrides[id]).length === 0) delete overrides[id];
              document.getElementById('ov_' + id).textContent = '"' + id + '": ' + JSON.stringify(overrides[id] || {});
            }
            function copyOv(id) {
              navigator.clipboard?.writeText(document.getElementById('ov_' + id).textContent);
            }
            function copyAllOverrides() {
              navigator.clipboard?.writeText(JSON.stringify({ directions: overrides }, null, 2));
              alert('Copied ' + Object.keys(overrides).length + ' node direction override(s) to clipboard!');
            }
            """);
        sb.AppendLine("</script></body></html>");

        AnimCatalog.Save();
        File.WriteAllText(outPath, sb.ToString());
        return new { storyboard = outPath, nodes = nodes.Count, shots = totalShots };
    }

    static string H(string s) => WebUtility.HtmlEncode(s ?? "");
}
