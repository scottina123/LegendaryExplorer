using System.Numerics;
using LexCutscene.Dialogue;
using LexCutscene.Util;

namespace LexCutscene.Gen;

sealed class PacingLimits
{
    public float MinShotSeconds = 2f, MinReactionSeconds = 2.2f;
    public float MaxCmPerSecond = 9, MaxDegreesPerSecond = 2.25f, MaxFovPerSecond = 1.5f;
    public float MaxTravelCm = 35, MaxRotationDegrees = 10;

    public void Validate()
    {
        foreach (float v in new[] { MinShotSeconds, MinReactionSeconds, MaxCmPerSecond, MaxDegreesPerSecond,
                                     MaxFovPerSecond, MaxTravelCm, MaxRotationDegrees })
            if (!float.IsFinite(v) || v < 0) throw new UsageException("Pacing limits must be finite and nonnegative");
    }
}

sealed record PacingIssue(string Node, int Shot, string Subject, float Time, string Metric, float Value,
    float Limit, string Reason, string Route = null);

sealed class PacingReport
{
    public PacingLimits Limits;
    public List<string> SkippedNodes = [];
    public List<PacingIssue> Issues = [];
}

/// <summary>Review the visible edit without changing camera keys or the length of a line.</summary>
static class CameraPacing
{
    // Matinee can exist on a silent link even when LE3 goes straight to the following line.
    // A wheel's indefinite wait also cannot guarantee any time on the preceding camera.
    static bool Bypass(Plan plan, NodePlan n, NodeInfo info)
    {
        if (n.Length <= 0) return true;
        if (plan.Spec?.Directions.GetValueOrDefault(n.Id)?.SkipForPacing is bool skip) return skip;
        return string.IsNullOrWhiteSpace(n.Text) && string.IsNullOrWhiteSpace(info.Text)
            && !(info.SpeechEnd > info.VoStart) && !(n.Audio?.End > 0) && n.SpeechEnd <= n.SpeechStart
            && n.Moment == null && n.Fade == null;
    }

    // Only visible portions of moves count. Keys can pre-roll before the director cuts to the camera.
    sealed class Piece(NodePlan node, int index, float start, float end)
    {
        public readonly NodePlan Node = node;
        public readonly int Index = index;
        public readonly ShotPlan Shot = node.Shots[index];
        public readonly float Start = start, End = end;
        public readonly List<(Piece Next, string Via)> Holds = [];
        public float Shortest = float.PositiveInfinity;
        public Piece First;
        public string Route;
        public string Label => $"{Node.Id}[{Index}]";
    }

    static float Angle(Pose a, Pose b) =>
        new Vector3(MathX.Wrap(a.Roll - b.Roll), MathX.Wrap(a.Pitch - b.Pitch), MathX.Wrap(a.Yaw - b.Yaw)).Length();

    static bool Continuous(Piece a, Piece b)
    {
        if (a.Node != b.Node && a.Node.Fade != null) return false;
        var last = Scene.CamAt(a.Shot, a.End);
        var first = Scene.CamAt(b.Shot, b.Start);
        return Vector3.Distance(last.Pos, first.Pos) <= 1 && Angle(last, first) <= .35f && Math.Abs(last.Fov - first.Fov) <= .15f;
    }

    static void Motion(Piece p, PacingReport report)
    {
        var limits = report.Limits;
        float distance = 0, rotation = 0;
        (float Value, float At) speed = default, turn = default, zoom = default;
        float previous = p.Start;
        var a = Scene.CamAt(p.Shot, previous);
        foreach (float t in p.Shot.Keys.Select(k => k.T).Where(t => t > p.Start && t < p.End).Append(p.End))
        {
            float dt = t - previous;
            if (dt <= 0) continue;
            var b = Scene.CamAt(p.Shot, t);
            float cm = Vector3.Distance(a.Pos, b.Pos), degrees = Angle(a, b), lens = Math.Abs(a.Fov - b.Fov);
            if (cm / dt > speed.Value) speed = (cm / dt, previous);
            if (degrees / dt > turn.Value) turn = (degrees / dt, previous);
            if (lens / dt > zoom.Value) zoom = (lens / dt, previous);
            distance += cm;
            rotation += degrees;
            previous = t;
            a = b;
        }
        void Review(string metric, float at, float value, float limit, string units)
        {
            if (limit <= 0 || value <= limit + .001f) return;
            report.Issues.Add(new(p.Node.Id, p.Index, p.Shot.Subject, at, metric, value, limit,
                $"{p.Label} at {at:0.00}s on {p.Shot.Subject} has {metric} of {value:0.##} {units} (limit {limit:0.##}). Review travel or ease the move."));
        }
        Review("peak speed", speed.At, speed.Value, limits.MaxCmPerSecond, "cm/s");
        Review("peak turn", turn.At, turn.Value, limits.MaxDegreesPerSecond, "deg/s");
        Review("peak FOV change", zoom.At, zoom.Value, limits.MaxFovPerSecond, "deg/s");
        Review("total travel", p.Start, distance, limits.MaxTravelCm, "cm");
        Review("total rotation", p.Start, rotation, limits.MaxRotationDegrees, "deg");
    }

    public static PacingReport Review(Plan plan, DialogueDoc doc, Action<NodePlan, NodePlan> onCut = null)
    {
        var report = new PacingReport { Limits = plan.Spec?.Pacing ?? new() };
        report.Limits.Validate();
        var nodes = plan.Nodes.ToDictionary(n => n.Id);
        var info = doc.Nodes.ToDictionary(n => n.Id);
        var visible = new Dictionary<string, List<Piece>>();
        var skipped = new HashSet<string>();
        var reachable = new HashSet<string>();
        if (plan.Conversation != null && doc.Conversation != null &&
            !plan.Conversation.Equals(doc.Conversation, StringComparison.OrdinalIgnoreCase))
            throw new UsageException("Pacing needs dialogue from the same conversation as the plan");
        // A detached plan may lack conversation entry points. Start at each root in that case.
        var starts = doc.StartNodes.Count > 0 ? doc.StartNodes :
            info.Keys.Except(doc.Nodes.SelectMany(n => n.Next)).ToList();
        if (starts.Count == 0 && doc.Nodes.Count > 0) starts = [doc.Nodes[0].Id];
        var queue = new Queue<string>(starts);
        while (queue.TryDequeue(out string id))
        {
            if (!reachable.Add(id) || !info.TryGetValue(id, out var line)) continue;
            foreach (var next in line.Next) queue.Enqueue(next);
            if (!nodes.TryGetValue(id, out var n)) continue;
            if (Bypass(plan, n, line))
            {
                skipped.Add(id);
                report.SkippedNodes.Add(id);
                continue;
            }
            // Unedited spoken nodes break a hold. Their cameras aren't in a generated plan.
            if (n.Keep) continue;
            float end = n.Fade is { Length: >= 2 } ? Math.Min(n.Fade[1], n.Length) : n.Length;
            for (int i = 0; i < n.Shots.Count; i++)
            {
                var shot = n.Shots[i];
                // The director holds a camera until its next cut, even after its last movement key.
                float stop = i + 1 < n.Shots.Count ? Math.Min(n.Shots[i + 1].Start, end) : end;
                if (shot.Keys.Count == 0 || stop <= shot.Start) continue;
                var piece = new Piece(n, i, shot.Start, stop);
                if (!visible.TryGetValue(id, out var shots)) visible[id] = shots = [];
                shots.Add(piece);
                Motion(piece, report);
            }
        }

        // Each cut seeds a new clock. Only matched position, rotation and lens continue it.
        // Propagate the shortest clock through joins so a long lead-in on one branch cannot
        // mask a flash on another. Positive durations make cycles safe without enumerating paths.
        var pending = new PriorityQueue<Piece, float>();
        var ends = new List<(Piece Last, string Exit)>();
        void Offer(Piece p, Piece first, float elapsed, string route)
        {
            float duration = elapsed + (p.End - p.Start);
            if (duration >= p.Shortest) return;
            p.First = first;
            p.Shortest = duration;
            p.Route = route + p.Label;
            pending.Enqueue(p, duration);
        }
        void Connect(Piece from, Piece to, string via, string boundary = "end")
        {
            if (from != null && to != null && Continuous(from, to))
            {
                from.Holds.Add((to, via));
                return;
            }
            if (from != null && to != null && from.Node != to.Node) onCut?.Invoke(from.Node, to.Node);
            if (from != null) ends.Add((from, via + (to?.Label ?? boundary)));
            if (to != null) Offer(to, to, 0, "");
        }

        void Follow(Piece from, List<string> links)
        {
            var pass = new Queue<(string Id, string Via)>();
            var seen = new HashSet<string>();
            foreach (var id in links) pass.Enqueue((id, ""));
            if (links.Count == 0) Connect(from, null, "");
            while (pass.TryDequeue(out var entry))
            {
                var (id, via) = entry;
                if (!seen.Add(id)) continue;
                if (!skipped.Contains(id))
                {
                    Connect(from, visible.GetValueOrDefault(id)?.First(), via, id);
                    continue;
                }
                via += $"{id} (skipped) → ";
                if (info[id].Next.Count == 0) Connect(from, null, via);
                foreach (string next in info[id].Next) pass.Enqueue((next, via));
            }
        }

        Follow(null, starts);
        foreach (var line in doc.Nodes.Where(n => reachable.Contains(n.Id) && !skipped.Contains(n.Id)))
        {
            var shots = visible.GetValueOrDefault(line.Id);
            if (shots != null)
                for (int i = 1; i < shots.Count; i++) Connect(shots[i - 1], shots[i], "");
            Follow(shots?.Last(), line.Next);
        }
        while (pending.TryDequeue(out var p, out float duration))
        {
            if (duration > p.Shortest) continue;
            foreach (var (next, via) in p.Holds) Offer(next, p.First, duration, p.Route + " → " + via);
        }
        foreach (var (p, exit) in ends)
        {
            var first = p.First;
            if (first == null) continue;
            bool reaction = first.Shot.Role == "listener" || first.Shot.Subject != null && first.Shot.Subject == first.Node.Listener;
            float min = report.Limits.MinShotSeconds;
            if (reaction) min = Math.Max(min, report.Limits.MinReactionSeconds);
            if (p.Shortest + .001f >= min) continue;
            string route = p.Route + " → " + exit;
            string metric = reaction ? "short reaction" : "short shot";
            report.Issues.Add(new(first.Node.Id, first.Index, first.Shot.Subject, first.Start, metric, p.Shortest, min,
                $"{route} has a {metric} on {first.Shot.Subject} ({p.Shortest:0.00}s, target {min:0.00}s). Allow {min-p.Shortest:0.00}s more or hold the previous angle.", route));
        }
        return report;
    }
}
