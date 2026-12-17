using System.Text;
using System.Text.Json.Nodes;
using LexCutscene.Util;

namespace LexCutscene;

/// <summary>
/// Minimal MCP server (JSON-RPC 2.0, one message per line on stdio) exposing the verbs as tools. Everything the verbs
/// or the core library print goes to stderr so stdout carries protocol messages only.
/// </summary>
static class Mcp
{
    sealed record Tool(string Name, string Verb, string Description, (string Name, string Type, string Doc, bool Required)[] Params, string Sub = null);

    static readonly (string Name,string Type,string Doc,bool Required)[] RigOptions =
    [
        ("plan","string","Plan JSON",true), ("cast","string","Mesh and landmark overrides JSON",false),
        ("pcc","string","Compiled LOC package",false), ("main","string","Compiled main package",false)
    ];

    static readonly Tool[] Tools =
    [
        new("read_dialogue", "read-dialogue", "The whole conversation: every node and branch, speakers, text, wheel slots, lengths and speech phrases (FaceFX). Read this first, all of it.",
            [("pcc", "string", "LOC package holding the BioConversation (path or file name)", true), ("conv", "string", "conversation name", true),
             ("main", "string", "main (non-LOC) package with the StartConversation and BioStage", false), ("format", "string", "script (readable, default) or json", false)]),
        new("probe_level", "probe-level", "Look at the level: walkable floor, clearance, candidate spots for actors (S1, S2 ...), sibling dressing & SceneCapture2DActor warnings, and the stage marks, with a labelled top-down PNG (open it).",
            [("level", "string", "level package(s) with the geometry, comma separated", true), ("pcc", "string", "LOC package (centres the probe on the conversation's stage)", false),
             ("conv", "string", "conversation name", false), ("main", "string", "main package", false), ("around", "string", "x,y,z centre instead of the stage", false),
             ("radius", "number", "cm, default 900", false), ("exclude", "string", "geometry to ignore: 'Mesh' or 'Mesh@z>895', ';' separated", false),
             ("include_siblings", "boolean", "also load discovered sibling BioD_* dressing levels into geometry", false), ("out", "string", "output folder", false)]),
        new("style_report", "style", "BioWare's measured cutscene style (shot sizes, cut rhythm, camera motion, gestures, blocking).",
            [("section", "string", "framing | editing | motion | performance | blocking", false)], Sub: "report"),
        new("plan", "plan", "Generate a cutscene from a spec. Writes a plan and beat sheet with camera pacing issues for each variant.",
            [("spec", "string", "path of the spec JSON", true), ("seed", "integer", "variation seed", false), ("variants", "integer", "how many versions", false),
             ("out", "string", "plan.json path (default next to the spec)", false), ("report", "boolean", "return the beat sheet instead of the summary", false)]),
        new("pacing", "pacing", "Find short shots across dialogue branches and fast or heavy camera moves. Reports skipped silent nodes.",
            [("plan", "string", "Plan JSON", true), ("dialogue", "string", "Optional read-dialogue JSON instead of the source packages", false)]),
        new("check", "check", "Validate a plan (camera pacing, clearance, visibility, style ranges, novelty) and the compiled package if present.",
            [("plan", "string", "plan.json", true), ("pcc", "string", "compiled LOC package (default: out/ next to the plan)", false), ("main", "string", "compiled main package", false)]),
        new("preview", "preview", "Render every shot (level geometry + articulated 3D actor skeletons) to contact sheets + interactive storyboard.html, or start/middle/end frames of one node.",
            [("plan", "string", "plan.json", true), ("node", "string", "node id for full-size frames", false), ("out", "string", "output folder", false)]),
        new("storyboard", "storyboard", "Generate a self-contained interactive HTML storyboard with shots, measured animation kinematics, check status, and 5% polish direction override snippets.",
            [("plan", "string", "plan.json", true), ("preview", "string", "preview folder", false), ("capture", "string", "optional live capture folder", false),
             ("check", "boolean", "embed checker results", false), ("out", "string", "output storyboard.html path", false)]),
        new("compile", "compile", "Write a plan into the packages. Default: copies in out/ next to the plan. in_place backs up the originals and overwrites them.",
            [("plan", "string", "plan.json", true), ("out_dir", "string", "folder for the written copies", false), ("in_place", "boolean", "write the original packages (after a backup)", false)]),
        new("deploy", "deploy", "Copy compiled main + LOC packages into a target DLC folder, auto-locating existing targets and verifying SHA-256 (no TOC writes).",
            [("plan", "string", "plan.json", true), ("dlc", "string", "DLC folder name (e.g. DLC_MOD_JamesR) or full directory path", true),
             ("from", "string", "compiled output directory (default: out/ next to plan.json)", false),
             ("backup", "boolean", "create timestamped .bak backups of existing target packages before overwriting", false),
             ("dry_run", "boolean", "resolve targets and report hashes without copying", false)]),
        new("capture", "capture", "Play a compiled scene (or a fast single-node slice via node + count) in LE3 and record the game window: frames, overview sheets and a sheet per node.",
            [("scene", "string", "scene JSON: levels, main, loc, conversation, choices, start, gender, inputs", true), ("node", "string", "optional start node ID (e.g. R69 or E44) for fast single-node capture", false),
             ("count", "integer", "optional max nodes to play (e.g. 1 or 2) for fast capture", false),
             ("gender", "string", "optional player gender override ('female' or 'male')", false),
             ("keys", "string", "optional timed keypresses 't:key,...' (e.g. '6.5:enter,12.0:down,12.3:enter') for multi-wheel or skip testing", false),
             ("out", "string", "output folder", false),
             ("seconds", "number", "recording length in seconds (default: auto-sized to path)", false), ("fps", "number", "frames per second, default 8", false)]),
        new("capture_sheet", "capture-sheet", "Contact sheet of a recorded capture between two times.",
            [("capture", "string", "capture folder", true), ("from", "number", "start, s", true), ("to", "number", "end, s", true), ("step", "number", "s between frames, default 0.5", false)]),
        new("clip", "clip", "Root path and yaw of an animation clip over time (where a clip leaves the actor).",
            [("set", "string", "AnimSet name", true), ("anim", "string", "sequence name", true), ("step", "number", "s, default 0.25", false)]),
        new("anim_catalog_build", "anim-catalog", "Build/refresh the measured bone-kinematics + BioWare corpus animation catalog.",
            [("limit", "integer", "max clips to analyze, default 350", false)], Sub: "build"),
        new("anim_catalog_query", "anim-catalog", "Query LE3 animations by real measured kinematics (arm energy, head_nod/head_shake/subtle_hand/expressive_arm tags) and BioWare corpus mood/role usage.",
              [("description","string","Descriptive motion search such as gentle stationary listener",false),
               ("tag", "string", "kinematic tag (head_only, head_nod, head_shake, head_tilt, look_down, subtle_hand, expressive_arm, broad_arm, two_arm, body_shift, walk, turn_180)", false),
             ("mood", "string", "BioWare corpus mood (warm, tender, playful, sad, tense, angry, neutral)", false),
             ("role", "string", "speaker | listener", false),
             ("max_arm_energy", "number", "upper bound on measured arm energy (0..100)", false),
             ("min_arm_energy", "number", "lower bound on measured arm energy (0..100)", false),
             ("no_nod", "boolean", "exclude clips with head nods", false),
             ("limit", "integer", "max results, default 30", false)], Sub: "query"),
        new("assets","assets","List actual mesh, stream and FaceFX exports.",
            [("pcc","string","Package",true),("query","string","Path substring",false),("bones","boolean","Include bind skeleton",false)]),
        new("profile","profile","Measure per-character preferences from a dialogue or nodes.jsonl corpus.",
            [("actor","string","Actor tag",true),("pcc","string","LOC package",false),("main","string","Main package",false),
             ("conv","string","Conversation",false),("corpus","string","Corpus directory",false),("out","string","Profile JSON",false)]),
        new("voice","voice","Analyze actual dialogue audio and supplied or approximate word boundaries.",
            [("pcc","string","LOC package",true),("conv","string","Conversation",true),("main","string","Main package",false),
             ("node","string","Node",true),("stream","integer","Wwise export",false),("gender","string","female or male",false),
             ("wave","string","WAV override",false),("words","string","Timed word JSON",false),("out","string","Output JSON",false)]),
        new("sample","sample","Evaluate skeletal landmarks at a node time.",
            [.. RigOptions,("node","string","Node",true),("time","number","Seconds",true)]),
        new("rig_preview","rig-preview","Create a scrubbable WebGL preview with local meshes and contact overlays.",
            [.. RigOptions,("node","string","Node",true),("fps","integer","Sample rate",false),("geometry","boolean","Include level geometry",false),("out","string","Output HTML",true)]),
        new("audit","audit","Validate geometry and compiled packages, score acting and measure joints and contacts.",
            [.. RigOptions,("node","string","Limit motion analysis",false),("fps","integer","Sample rate",false),("out","string","Report JSON",false)]),
        new("controls","controls","Check installed interop and actual LE3 console functions.",[]),
        new("session","session","Launch a temporary LE3 preview and execute a local rehearsal script.",
            [("scene","string","Scene JSON",true),("commands","string","Command file",true),("node","string","Start node",false),
             ("count","integer","Number of nodes",false),("gender","string","female or male",false),("fps","integer","Step rate",false),("out","string","Output folder",true)]),
        new("branches","branches","List dialogue routes. Set capture to play each in LE3.",
            [("scene","string","Scene JSON",true),("node","string","Start node",false),("count","integer","Node limit",false),
             ("limit","integer","Route limit",false),("capture","boolean","Launch game for each route",false),("out","string","Fresh output folder",false),
             ("gender","string","female or male",false),("fps","integer","Capture rate",false),("seconds","number","Duration",false)]),
        new("compare","compare","Synchronize two recorded sequences in a local HTML page.",
            [("before","string","First capture folder",true),("after","string","Second capture folder",true),
             ("offset","number","After offset in seconds",false),("out","string","Output HTML",true)]),
        new("search_anims", "search-anims", "Search all indexed LE3 animations across the entire game (sets, sequence names, lengths, source files) so any clip can be imported into the scene.",
            [("query", "string", "space-separated search keywords (e.g. 'kiss', 'hug', 'sit')", true), ("skeleton", "string", "optional skeleton filter (HMM, HMF)", false),
             ("min_length", "number", "minimum length in seconds", false), ("limit", "integer", "max results, default 50", false)]),
    ];

    public static int Serve()
    {
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        Console.SetOut(Console.Error); // nothing but protocol on stdout
        var stdin = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        string line;
        while ((line = stdin.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonNode msg;
            try { msg = JsonNode.Parse(line); }
            catch { Write(stdout, Error(null, -32700, "parse error")); continue; }
            var id = msg["id"]?.DeepClone();
            string method = msg["method"]?.GetValue<string>();
            if (id == null) continue; // notification
            try
            {
                JsonNode result = method switch
                {
                    "initialize" => new JsonObject
                    {
                        ["protocolVersion"] = msg["params"]?["protocolVersion"]?.GetValue<string>() ?? "2024-11-05",
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                        ["serverInfo"] = new JsonObject { ["name"] = "lexcut", ["version"] = "1.0" },
                        ["instructions"] = "LE3 cutscene generator. Read the whole dialogue (read_dialogue, note lead-ins and stage directions), look at the level (probe_level + its PNG), write a spec of intent (beats with mood/intimacy/pacing/cameraMotion/poses/walks, optional per-node directions, moments), then plan -> preview -> check -> compile -> capture. Never author keys or copy BioWare timelines; change the spec or seed instead.",
                    },
                    "ping" => new JsonObject(),
                    "tools/list" => new JsonObject { ["tools"] = new JsonArray(Tools.Select(Describe).ToArray()) },
                    "tools/call" => Call(msg["params"]),
                    _ => throw new McpError(-32601, $"unknown method {method}"),
                };
                Write(stdout, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });
            }
            catch (McpError e) { Write(stdout, Error(id, e.Code, e.Message)); }
            catch (Exception e) { Write(stdout, Error(id, -32603, e.Message)); }
        }
        return 0;
    }

    sealed class McpError(int code, string message) : Exception(message) { public int Code = code; }

    static JsonNode Describe(Tool t)
    {
        var props = new JsonObject();
        foreach (var p in t.Params) props[p.Name] = new JsonObject { ["type"] = p.Type, ["description"] = p.Doc };
        return new JsonObject
        {
            ["name"] = t.Name, ["description"] = t.Description,
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object", ["properties"] = props,
                ["required"] = new JsonArray(t.Params.Where(p => p.Required).Select(p => (JsonNode)p.Name).ToArray()),
            },
        };
    }

    static JsonNode Call(JsonNode p)
    {
        string name = p?["name"]?.GetValue<string>();
        var tool = Tools.FirstOrDefault(t => t.Name == name) ?? throw new McpError(-32602, $"unknown tool {name}");
        var argv = new List<string>();
        if (tool.Sub != null) argv.Add(tool.Sub);
        if (tool.Name == "read_dialogue" && p["arguments"]?["format"] == null) argv.AddRange(["--format", "script"]);
        if (p["arguments"] is JsonObject args)
            foreach (var (k, v) in args)
            {
                if (v == null) continue;
                string key = "--" + k.Replace('_', '-');
                if (v is JsonValue jv && jv.TryGetValue(out bool b)) { if (b) argv.Add(key); continue; }
                argv.Add(key); argv.Add(v is JsonValue s && s.TryGetValue(out string str) ? str : v.ToJsonString());
            }
        try
        {
            var a = new Args(argv);
            if (tool.Verb == "session") a.Require("commands");
            Env.Configure(a);
            string text = Verbs.Run(tool.Verb, a);
            return new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text ?? "" }) };
        }
        catch (Exception e)
        {
            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = $"{(e is UsageException ? "usage" : e.GetType().Name)}: {e.Message}" }),
                ["isError"] = true,
            };
        }
    }

    static JsonObject Error(JsonNode id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

    static void Write(StreamWriter w, JsonNode n) => w.WriteLine(n.ToJsonString());
}
