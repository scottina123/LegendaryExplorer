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

    static readonly Tool[] Tools =
    [
        new("read_dialogue", "read-dialogue", "The whole conversation: every node and branch, speakers, text, wheel slots, lengths and speech phrases (FaceFX). Read this first, all of it.",
            [("pcc", "string", "LOC package holding the BioConversation (path or file name)", true), ("conv", "string", "conversation name", true),
             ("main", "string", "main (non-LOC) package with the StartConversation and BioStage", false), ("format", "string", "script (readable, default) or json", false)]),
        new("probe_level", "probe-level", "Look at the level: walkable floor, clearance, candidate spots for actors (S1, S2 ...) and the stage marks, with a labelled top-down PNG (open it).",
            [("level", "string", "level package(s) with the geometry, comma separated", true), ("pcc", "string", "LOC package (centres the probe on the conversation's stage)", false),
             ("conv", "string", "conversation name", false), ("main", "string", "main package", false), ("around", "string", "x,y,z centre instead of the stage", false),
             ("radius", "number", "cm, default 900", false), ("exclude", "string", "geometry to ignore: 'Mesh' or 'Mesh@z>895', ';' separated", false), ("out", "string", "output folder", false)]),
        new("style_report", "style", "BioWare's measured cutscene style (shot sizes, cut rhythm, camera motion, gestures, blocking).",
            [("section", "string", "framing | editing | motion | performance | blocking", false)], Sub: "report"),
        new("plan", "plan", "Generate a new cutscene from a spec file (intent only: beats, marks, walks, moods). Writes plan.json and a beat sheet; no package writes.",
            [("spec", "string", "path of the spec JSON", true), ("seed", "integer", "variation seed", false), ("variants", "integer", "how many versions", false),
             ("out", "string", "plan.json path (default next to the spec)", false), ("report", "boolean", "return the beat sheet instead of the summary", false)]),
        new("check", "check", "Validate a plan (camera clearance and visibility over time, BioWare's style ranges, novelty) and the compiled package if present.",
            [("plan", "string", "plan.json", true), ("pcc", "string", "compiled LOC package (default: out/ next to the plan)", false), ("main", "string", "compiled main package", false)]),
        new("preview", "preview", "Render every shot (level geometry + actor figures) to contact sheets, or start/middle/end frames of one node. Look at them.",
            [("plan", "string", "plan.json", true), ("node", "string", "node id for full-size frames", false), ("out", "string", "output folder", false)]),
        new("compile", "compile", "Write a plan into the packages. Default: copies in out/ next to the plan. in_place backs up the originals and overwrites them.",
            [("plan", "string", "plan.json", true), ("out_dir", "string", "folder for the written copies", false), ("in_place", "boolean", "write the original packages (after a backup)", false)]),
        new("capture", "capture", "Play a compiled scene in LE3 (throwaway test DLC + LEX interop ASI; LE3 must be closed) and record the game window: frames, overview sheets and a sheet per node. Look at them.",
            [("scene", "string", "scene JSON: levels, main, loc, conversation, choices, start", true), ("out", "string", "output folder", false),
             ("seconds", "number", "recording length, default 120", false), ("fps", "number", "frames per second, default 8", false)]),
        new("capture_sheet", "capture-sheet", "Contact sheet of a recorded capture between two times.",
            [("capture", "string", "capture folder", true), ("from", "number", "start, s", true), ("to", "number", "end, s", true), ("step", "number", "s between frames, default 0.5", false)]),
        new("clip", "clip", "Root path and yaw of an animation clip over time (where a clip leaves the actor).",
            [("set", "string", "AnimSet name", true), ("anim", "string", "sequence name", true), ("step", "number", "s, default 0.25", false)]),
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
                        ["instructions"] = "LE3 cutscene generator. Read the whole dialogue (read_dialogue), look at the level (probe_level + its PNG), write a spec of intent, then plan -> preview -> check -> compile. Never author keys or copy BioWare timelines; change the spec or seed instead.",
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
