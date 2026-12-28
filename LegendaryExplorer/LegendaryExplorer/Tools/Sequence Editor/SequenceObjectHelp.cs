using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows.Data;
using LegendaryExplorer.Tools.SequenceObjects;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.Sequence_Editor;

public interface IToolboxHelpItem
{
    string HelpSubtitle { get; }
    string HelpFullDescription { get; }
}

public readonly record struct SequenceObjectHelpContent(string Title, string Subtitle, string Summary, string Description, string NoteKey);

public static class SequenceObjectHelp
{
    private readonly record struct CuratedClassHelp(string Category, string Summary, string Description);

    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    private static readonly Dictionary<string, CuratedClassHelp> CuratedClasses = BuildCuratedClasses();

    public static bool IsSequenceObject(IEntry entry)
    {
        if (entry == null)
        {
            return false;
        }

        string className = entry.ClassName;
        if (string.IsNullOrEmpty(className))
        {
            return false;
        }

        if (className.Equals("InterpData", StringComparison.OrdinalIgnoreCase)
            || className.Equals("SFXSceneShopNode", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (entry.IsA("SequenceObject"))
        {
            return true;
        }

        return HasSequenceClassPrefix(className);
    }

    public static bool IsSequenceObjectClass(MEGame game, string className)
    {
        if (string.IsNullOrEmpty(className))
        {
            return false;
        }

        if (className.Equals("SequenceObject", StringComparison.OrdinalIgnoreCase)
            || className.Equals("InterpData", StringComparison.OrdinalIgnoreCase)
            || HasSequenceClassPrefix(className))
        {
            return true;
        }

        if (game != MEGame.Unknown)
        {
            return ClassInheritsFrom(game, className, "SequenceObject");
        }

        return false;
    }

    public static SequenceObjectHelpContent Resolve(IEntry entry)
    {
        if (entry == null)
        {
            return new SequenceObjectHelpContent(
                "Sequence Object",
                "",
                "Select a sequence object to see what it does.",
                "No sequence object information is available.",
                null);
        }

        SequenceObjectHelpContent baseHelp = ResolveClass(entry.Game, entry.ClassName);
        string title = entry.ObjectName.Instanced;
        string subtitle = string.Equals(title, entry.ClassName, StringComparison.OrdinalIgnoreCase)
            ? baseHelp.Subtitle
            : $"{baseHelp.Subtitle} · #{entry.UIndex}";

        var sb = new StringBuilder(baseHelp.Description);
        if (entry is ExportEntry export)
        {
            string comment = ReadObjComment(export);
            if (!string.IsNullOrWhiteSpace(comment))
            {
                sb.Append("\n\n• Author note: ").Append(comment);
            }
        }

        return new SequenceObjectHelpContent(
            title,
            subtitle,
            $"{title} — {baseHelp.Summary} Click for details.",
            sb.ToString(),
            baseHelp.NoteKey);
    }

    public static SequenceObjectHelpContent ResolveClass(MEGame game, string className) =>
        ResolveClassCore(game, className, explicitBaseClass: null);

    public static SequenceObjectHelpContent ResolveClassInfo(MEGame game, ClassInfo classInfo) =>
        classInfo is null
            ? ResolveClassCore(game, null, explicitBaseClass: null)
            : ResolveClassCore(game, classInfo.ClassName, classInfo.baseClass);

    private static SequenceObjectHelpContent ResolveClassCore(MEGame game, string className, string explicitBaseClass)
    {
        if (string.IsNullOrWhiteSpace(className))
        {
            return new SequenceObjectHelpContent(
                "Sequence Object",
                "Kismet Node",
                "A node inside a Kismet sequence.",
                "A building block used inside a Kismet sequence to control level events, cutscenes, or story logic.",
                null);
        }

        string noteKey = $"seq:{className.Trim()}";

        // 1. Direct match or inheritance walk through curated entries (using game-specific metadata and explicit baseClass).
        if (TryFindCurated(game, className, explicitBaseClass, out CuratedClassHelp curated, out string matchedClass))
        {
            string subtitle = string.Equals(matchedClass, className, StringComparison.OrdinalIgnoreCase)
                ? $"{curated.Category} · {className}"
                : $"{curated.Category} · {className} (type of {matchedClass})";
            return new SequenceObjectHelpContent(className, subtitle, curated.Summary, curated.Description, noteKey);
        }

        // 2. Plain-English synthesis for any other sequence object or class.
        string category = InferCategory(game, className, explicitBaseClass);
        string humanized = HumanizeClassName(className);
        string summary = BuildSynthesizedSummary(category, humanized);
        string description = BuildSynthesizedDescription(category, humanized, className);

        return new SequenceObjectHelpContent(
            className,
            $"{category} · {className}",
            summary,
            description,
            noteKey);
    }

    public static string GetSubtitleForClass(string className, MEGame game = MEGame.Unknown) =>
        ResolveClass(game, className).Summary;

    public static string GetSubtitleForItem(object item, MEGame game = MEGame.Unknown) => item switch
    {
        IToolboxHelpItem helpItem => helpItem.HelpSubtitle,
        ClassInfo classInfo => ResolveClassInfo(game, classInfo).Summary,
        SObj sObj => Resolve(sObj.Export).Summary,
        IEntry entry => Resolve(entry).Summary,
        string className => ResolveClass(game, className).Summary,
        _ => null
    };

    public static string GetFullDescriptionForItem(object item, MEGame game = MEGame.Unknown) => item switch
    {
        IToolboxHelpItem helpItem => helpItem.HelpFullDescription,
        ClassInfo classInfo => ResolveClassInfo(game, classInfo).Description,
        SObj sObj => Resolve(sObj.Export).Description,
        IEntry entry => Resolve(entry).Description,
        string className => ResolveClass(game, className).Description,
        _ => null
    };

    private static bool TryFindCurated(MEGame game, string className, string explicitBaseClass, out CuratedClassHelp help, out string matchedClass)
    {
        help = default;
        matchedClass = null;

        if (CuratedClasses.TryGetValue(className, out help))
        {
            matchedClass = className;
            return true;
        }

        var visited = new HashSet<string>(IgnoreCase) { className };
        string current = !string.IsNullOrEmpty(explicitBaseClass)
            ? explicitBaseClass
            : game != MEGame.Unknown
                ? GlobalUnrealObjectInfo.GetClassOrStructInfo(game, className)?.baseClass
                : null;

        while (!string.IsNullOrEmpty(current) && visited.Add(current))
        {
            // Stop before generic base classes so specialized classes still get a humanized name.
            if (current is "SequenceAction" or "SequenceEvent" or "SequenceCondition" or "SequenceVariable" or "SequenceOp" or "SequenceObject" or "Object")
            {
                break;
            }

            if (CuratedClasses.TryGetValue(current, out help))
            {
                matchedClass = current;
                return true;
            }

            current = game != MEGame.Unknown
                ? GlobalUnrealObjectInfo.GetClassOrStructInfo(game, current)?.baseClass
                : null;
        }

        return false;
    }

    private static string InferCategory(MEGame game, string className, string explicitBaseClass = null)
    {
        if (className.Contains("SeqEvent_", StringComparison.OrdinalIgnoreCase)
            || className.Contains("SeqEvt_", StringComparison.OrdinalIgnoreCase))
        {
            return "Event";
        }

        if (className.Contains("SeqCond_", StringComparison.OrdinalIgnoreCase))
        {
            return "Condition";
        }

        if (className.Contains("SeqVar_", StringComparison.OrdinalIgnoreCase))
        {
            return "Variable";
        }

        if (className.Contains("SeqAct_", StringComparison.OrdinalIgnoreCase))
        {
            return "Action";
        }

        if (className.Contains("SceneShop", StringComparison.OrdinalIgnoreCase))
        {
            return "Scene Shop";
        }

        if (className.Equals("Sequence", StringComparison.OrdinalIgnoreCase)
            || className.Contains("SequenceReference", StringComparison.OrdinalIgnoreCase))
        {
            return "Sequence";
        }

        if (game != MEGame.Unknown || !string.IsNullOrEmpty(explicitBaseClass))
        {
            if (ClassInheritsFrom(game, className, "SequenceEvent", explicitBaseClass)) return "Event";
            if (ClassInheritsFrom(game, className, "SequenceCondition", explicitBaseClass)) return "Condition";
            if (ClassInheritsFrom(game, className, "SequenceVariable", explicitBaseClass)) return "Variable";
            if (ClassInheritsFrom(game, className, "SequenceAction", explicitBaseClass)) return "Action";
            if (ClassInheritsFrom(game, className, "Sequence", explicitBaseClass)) return "Sequence";
        }

        return "Sequence Object";
    }

    private static bool ClassInheritsFrom(MEGame game, string className, string baseClass, string explicitBaseClass = null)
    {
        var visited = new HashSet<string>(IgnoreCase);
        string current = className;
        bool usedExplicitBase = false;
        while (!string.IsNullOrEmpty(current) && visited.Add(current))
        {
            if (string.Equals(current, baseClass, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!usedExplicitBase && !string.IsNullOrEmpty(explicitBaseClass))
            {
                usedExplicitBase = true;
                current = explicitBaseClass;
                continue;
            }

            current = game != MEGame.Unknown
                ? GlobalUnrealObjectInfo.GetClassOrStructInfo(game, current)?.baseClass
                : null;
        }
        return false;
    }

    private static string BuildSynthesizedSummary(string category, string humanized) => category switch
    {
        "Event" => $"Starts a flow when {humanized} happens.",
        "Action" => $"Performs {humanized} when triggered.",
        "Condition" => $"Checks {humanized} and picks which output path to follow.",
        "Variable" => $"Holds {humanized} data for connected nodes.",
        "Scene Shop" => $"Scene Shop cutscene block for {humanized}.",
        "Sequence" => $"Sub-sequence folder grouping Kismet nodes for {humanized}.",
        _ => $"Kismet node for {humanized}."
    };

    private static string BuildSynthesizedDescription(string category, string humanized, string className) => category switch
    {
        "Event" => $"Starts a chain of Kismet actions whenever {humanized} happens in the game.\n\n• Connect its right-side output pin to the first action you want to run.",
        "Action" => $"Runs {humanized} when a signal reaches its left-side input pin.\n\n• Connect any needed objects or values to its bottom variable pins, and chain the next step from its right-side output pin.",
        "Condition" => $"Checks {humanized} when triggered and branches to the matching right-side output pin (such as True or False).\n\n• Connect the values to test on the bottom pins.",
        "Variable" => $"Stores {humanized} data that actions and conditions can read or change.\n\n• Connect it to the bottom variable pin of any node that needs this value.",
        "Scene Shop" => $"Scene Shop node ({className}) representing {humanized} in a branching scene layout.",
        "Sequence" => $"A sub-sequence folder ({className}) containing its own group of Kismet nodes.",
        _ => $"Kismet sequence node ({className}) handling {humanized}."
    };

    private static bool HasSequenceClassPrefix(string className) =>
        className.Equals("Sequence", StringComparison.OrdinalIgnoreCase)
        || className.Equals("SequenceReference", StringComparison.OrdinalIgnoreCase)
        || className.Equals("SequenceFrame", StringComparison.OrdinalIgnoreCase)
        || className.StartsWith("SeqAct_", StringComparison.OrdinalIgnoreCase)
        || className.StartsWith("BioSeqAct_", StringComparison.OrdinalIgnoreCase)
        || className.StartsWith("SFXSeqAct_", StringComparison.OrdinalIgnoreCase)
        || className.StartsWith("SeqEvent_", StringComparison.OrdinalIgnoreCase)
        || className.StartsWith("BioSeqEvt_", StringComparison.OrdinalIgnoreCase)
        || className.StartsWith("SFXSeqEvt_", StringComparison.OrdinalIgnoreCase)
        || className.StartsWith("SeqCond_", StringComparison.OrdinalIgnoreCase)
        || className.StartsWith("BioSeqCond_", StringComparison.OrdinalIgnoreCase)
        || className.StartsWith("SFXSeqCond_", StringComparison.OrdinalIgnoreCase)
        || className.StartsWith("SeqVar_", StringComparison.OrdinalIgnoreCase)
        || className.StartsWith("BioSeqVar_", StringComparison.OrdinalIgnoreCase)
        || className.StartsWith("SFXSeqVar_", StringComparison.OrdinalIgnoreCase)
        || className.StartsWith("SFXSceneShopNode", StringComparison.OrdinalIgnoreCase);

    private static string ReadObjComment(ExportEntry export)
    {
        try
        {
            PropertyCollection props = export.GetProperties();
            if (props.GetProp<ArrayProperty<StrProperty>>("m_aObjComment") is { Count: > 0 } comments)
            {
                return string.Join(" / ", comments);
            }
            if (props.GetProp<StrProperty>("ObjComment") is { Value.Length: > 0 } singleComment)
            {
                return singleComment.Value;
            }
        }
        catch
        {
            // Ignore malformed exports when reading optional author comments.
        }
        return null;
    }

    internal static string HumanizeClassName(string className)
    {
        if (string.IsNullOrWhiteSpace(className))
        {
            return "this step";
        }

        string[] prefixes =
        [
            "BioSeqAct_", "SFXSeqAct_", "SeqAct_",
            "BioSeqEvt_", "SFXSeqEvt_", "SeqEvent_",
            "BioSeqCond_", "SFXSeqCond_", "SeqCond_",
            "BioSeqVar_", "SFXSeqVar_", "SeqVar_",
            "SFXSceneShopNode_", "BioSequence_", "SFXSequence_"
        ];

        string core = className.Trim();
        foreach (string prefix in prefixes)
        {
            if (core.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && core.Length > prefix.Length)
            {
                core = core[prefix.Length..];
                break;
            }
        }

        var sb = new StringBuilder(core.Length + 8);
        for (int i = 0; i < core.Length; i++)
        {
            char c = core[i];
            if (c == '_')
            {
                if (sb.Length > 0 && sb[^1] != ' ')
                {
                    sb.Append(' ');
                }
                continue;
            }

            if (i > 0 && char.IsUpper(c))
            {
                char prev = core[i - 1];
                bool nextIsLower = i + 1 < core.Length && char.IsLower(core[i + 1]);
                if (char.IsLower(prev) || char.IsDigit(prev) || (char.IsUpper(prev) && nextIsLower))
                {
                    if (sb.Length > 0 && sb[^1] != ' ')
                    {
                        sb.Append(' ');
                    }
                }
            }

            sb.Append(c);
        }

        return sb.Length > 0 ? sb.ToString() : className;
    }

    private static Dictionary<string, CuratedClassHelp> BuildCuratedClasses()
    {
        var d = new Dictionary<string, CuratedClassHelp>(IgnoreCase);

        void Add(string className, string category, string summary, string description = null) =>
            d[className] = new CuratedClassHelp(category, summary, description ?? summary);

        // ── Sequences, Frames & Cutscene Data ────────────────────────────────────────────
        Add("Sequence", "Sequence",
            "A folder that groups Kismet nodes and their connections together.",
            "Holds a group of Kismet events, actions, conditions, and variables.\n\n• Double-click it in the viewport (or click it in the Sequences tree) to open what's inside.");
        Add("SequenceReference", "Sequence",
            "A shortcut pointing to another Sequence stored elsewhere so it can be reused.",
            "Lets a sequence trigger another sequence stored in a different place without duplicating all of its nodes.");
        Add("SequenceFrame", "Comment Box",
            "A labeled box drawn behind nodes to visually organize the graph (does nothing in-game).",
            "Purely an organization box for modders and designers to group related nodes with a title. It has no effect when the game runs.");
        Add("InterpData", "Cutscene Data",
            "Holds a Matinee cutscene's tracks (cameras, character movement, gestures, voice, and lights).",
            "Stores all of the timeline tracks for a cutscene or dialogue line.\n\n• Connect it to a SeqAct_Interp node to play it.\n• Right-click and choose Open in Interp Editor (or use the InterpData tab below) to inspect its tracks.");

        // ── Events ───────────────────────────────────────────────────────────────────────
        Add("SeqEvent_LevelLoaded", "Event",
            "Fires automatically when the level finishes loading or becomes visible.",
            "Great starting point for level setup logic.\n\n• 'Loaded and Visible' fires when the level is ready on screen; 'Beginning of Level' fires once on initial load.");
        Add("SeqEvent_LevelBeginning", "Event", "Fires once right when the level starts.");
        Add("SeqEvent_LevelIsLive", "Event", "Fires as soon as the level is live and gameplay begins.");
        Add("SeqEvent_RemoteEvent", "Event",
            "Listens for a matching Activate Remote Event signal sent from anywhere else.",
            "Lets one sequence trigger another without drawing a wire between them.\n\n• Set its EventName to match a SeqAct_ActivateRemoteEvent node.");
        Add("SeqEvent_SequenceActivated", "Event",
            "Entry point that fires when this sub-sequence is triggered from its parent sequence.",
            "Adds an input pin to this sub-sequence so the parent sequence can start the nodes inside it.");
        Add("SeqEvent_Touch", "Event",
            "Fires when a character or object walks into or out of a trigger volume.",
            "Connect to a TriggerVolume in the level. 'Touched' fires on entering and 'UnTouched' fires on leaving.");
        Add("SeqEvent_Used", "Event", "Fires when the player interacts with (uses) the linked object or button.");
        Add("SeqEvent_Death", "Event", "Fires when the linked character or enemy dies.");
        Add("SeqEvent_TakeDamage", "Event", "Fires whenever the linked character or object takes damage.");
        Add("SeqEvent_Destroyed", "Event", "Fires when the linked object is destroyed.");
        Add("SeqEvent_SeeDeath", "Event", "Fires when an AI character witnesses someone die.");
        Add("SeqEvent_PlayerSpawned", "Event", "Fires when the player spawns into the level.");
        Add("SeqEvent_Console", "Event",
            "Fires when you type 'causeevent <name>' in the in-game console (great for testing!).",
            "Lets you manually trigger part of a sequence from the game console during mod testing.");
        Add("SeqEvent_Mover", "Event", "Fires when a moving object (like a door or elevator) finishes opening or closing.");
        Add("SeqEvent_RigidBodyCollision", "Event", "Fires when a physics object bumps into something.");
        Add("BioSeqEvt_ConvNode", "Event",
            "Fires when a conversation reaches the dialogue line matching this node's Export ID.",
            "Connects a BioConversation dialogue line to its cutscene clip (usually wired straight into a SeqAct_Interp).");
        Add("SFXSeqEvt_ConvNode", "Event",
            "Fires when a conversation reaches the dialogue line matching this node's Export ID.");
        Add("BioSeqEvt_OnPlayerUse", "Event", "Fires when the player clicks/interacts with a usable object.");
        Add("SFXSeqEvt_OnCombatChange", "Event", "Fires when the player enters or exits combat.");
        Add("BioSeqEvt_CombatChange", "Event", "Fires when the player enters or exits combat.");
        Add("SFXSeqEvt_SquadDeath", "Event", "Fires when squadmates are knocked out.");
        Add("BioSeqEvt_OnSquadDeath", "Event", "Fires when squadmates are knocked out.");
        Add("SFXSeqEvt_GetStreamingLevel", "Event", "Fires when a streaming level finishes loading or unloading.");

        // ── Actions ──────────────────────────────────────────────────────────────────────
        Add("SeqAct_Interp", "Action",
            "Plays a Matinee cutscene (from the connected InterpData) and controls its characters and cameras.",
            "Runs the cutscene stored in its connected InterpData.\n\n• Bottom pins link each character or camera group in the cutscene to real actors in the level.\n• Right-side 'Completed' fires when the cutscene finishes.");
        Add("SeqAct_Delay", "Action",
            "Waits a set number of seconds before triggering the next node.",
            "Pauses the flow for Duration seconds, then fires 'Finished'. Great for spacing out dialogue, camera cuts, or effects.");
        Add("SeqAct_DelaySwitch", "Action", "Fires each output link one after another with a short delay between each.");
        Add("SeqAct_Gate", "Action",
            "A gate that only lets signals through while it is Open.",
            "Use 'Open', 'Close', and 'Toggle' to control whether signals coming into 'Enter' are allowed to pass through to 'Exit'.");
        Add("SeqAct_Toggle", "Action", "Turns the linked object (light, trigger, particle effect, etc.) On, Off, or toggles it.");
        Add("SeqAct_ToggleHidden", "Action", "Hides or shows the linked characters or objects in the level.");
        Add("SeqAct_ToggleInput", "Action", "Locks or unlocks player controls (movement, camera look, or weapons).");
        Add("SeqAct_ToggleHUD", "Action", "Shows or hides the player's HUD (health bars, radar, crosshair).");
        Add("SeqAct_ToggleCinematicMode", "Action",
            "Turns cutscene mode on or off (hides HUD, locks player controls, and protects the player).",
            "Standard way to cleanly enter and exit a cutscene so the player can't walk around or die during it.");
        Add("SeqAct_FinishSequence", "Action",
            "Exits a sub-sequence and fires the matching output pin on the parent sequence.");
        Add("SeqAct_ActivateRemoteEvent", "Action",
            "Sends a named signal that triggers every matching Remote Event node in the level.",
            "Set EventName to match one or more SeqEvent_RemoteEvent nodes anywhere in the level.");
        Add("SeqAct_Log", "Action",
            "Prints a message or variable value to the screen/log (handy for debugging!).");
        Add("SeqAct_Switch", "Action", "Fires its output links one by one in order each time it is triggered.");
        Add("SeqAct_RandomSwitch", "Action", "Picks one of its output links at random each time it is triggered.");
        Add("SeqAct_RangeSwitch", "Action", "Picks an output link based on which number range the input falls into.");
        Add("SeqAct_PlaySound", "Action", "Plays a sound clip or audio cue.");
        Add("SeqAct_Teleport", "Action", "Instantly moves a character or object to another target's location.");
        Add("SeqAct_Destroy", "Action", "Removes/deletes the linked object from the level.");
        Add("SeqAct_AttachToActor", "Action", "Attaches one object to another object or character bone so they move together.");
        Add("SeqAct_ChangeCollision", "Action", "Turns physical collision on or off for the linked objects.");
        Add("SeqAct_SetBool", "Action", "Changes a True/False (Bool) variable to a new value.");
        Add("SeqAct_SetInt", "Action", "Changes a whole number (Int) variable to a new value.");
        Add("SeqAct_SetFloat", "Action", "Changes a decimal number (Float) variable to a new value.");
        Add("SeqAct_SetString", "Action", "Changes a text (String) variable to a new value.");
        Add("SeqAct_SetObject", "Action", "Changes an Object variable to point to a different object or character.");
        Add("SeqAct_SetVector", "Action", "Changes a 3D position/direction (Vector) variable to a new value.");
        Add("SeqAct_AddInt", "Action", "Adds two whole numbers together and stores the result.");
        Add("SeqAct_SubtractInt", "Action", "Subtracts one whole number from another and stores the result.");
        Add("SeqAct_MultiplyInt", "Action", "Multiplies two whole numbers and stores the result.");
        Add("SeqAct_DivideInt", "Action", "Divides one whole number by another and stores the result.");
        Add("SeqAct_AddFloat", "Action", "Adds two decimal numbers together and stores the result.");
        Add("SeqAct_SubtractFloat", "Action", "Subtracts one decimal number from another and stores the result.");
        Add("SeqAct_MultiplyFloat", "Action", "Multiplies two decimal numbers and stores the result.");
        Add("SeqAct_DivideFloat", "Action", "Divides one decimal number by another and stores the result.");
        Add("SeqAct_ModifyProperty", "Action", "Changes a specific property on a target object while the game is running.");
        Add("SeqAct_SetMaterial", "Action", "Swaps the material/texture on a 3D model while the game is running.");
        Add("SeqAct_SetMesh", "Action", "Swaps the 3D model on an actor while the game is running.");
        Add("SeqAct_StreamInTextures", "Action", "Pre-loads sharp textures ahead of time so they don't look blurry during a cutscene.");
        Add("SeqAct_LevelStreaming", "Action", "Loads or unloads a streaming level chunk in the background.");
        Add("SeqAct_MultiLevelStreaming", "Action", "Loads or unloads multiple streaming level chunks at once.");
        Add("SeqAct_ConsoleCommand", "Action", "Automatically runs a game console command.");
        Add("SeqAct_CameraFade", "Action", "Fades the screen smoothly to or from a solid color (usually black).");
        Add("SeqAct_SetCameraTarget", "Action", "Switches the player's camera view to the linked camera actor.");
        Add("SeqAct_Possess", "Action", "Switches player control to a different character.");
        Add("SeqAct_PlayCameraAnim", "Action", "Plays a short camera shake or camera animation.");
        Add("SeqAct_PlayFaceFXAnim", "Action", "Plays a facial animation or lip-sync clip on a character.");
        Add("SeqAct_AndGate", "Action", "Waits until ALL of its inputs have been triggered before firing its output.");
        Add("SeqAct_Timer", "Action", "Counts how many seconds pass between Start and Stop.");
        Add("BioSeqAct_StartConversation", "Action",
            "Starts a BioConversation dialogue with the linked character.",
            "Launches the chosen BioConversation asset (m_oConv) with the target speaker.");
        Add("SFXSeqAct_StartConversation", "Action", "Starts a BioConversation dialogue with the linked character.");
        Add("BioSeqAct_EndCurrentConvNode", "Action", "Ends the current dialogue line early and advances to the next one.");
        Add("BioSeqAct_PMCheckState", "Action",
            "Checks a Mass Effect plot True/False flag and takes the True or False output.",
            "Looks up plot bool m_nIndex in the player's save and branches to 'True' or 'False'.");
        Add("BioSeqAct_PMModifyState", "Action",
            "Sets a Mass Effect plot True/False flag on or off.",
            "Updates plot bool m_nIndex in the player's save to m_bValue (True or False).");
        Add("BioSeqAct_PMCheckConditional", "Action",
            "Runs a Mass Effect plot conditional check and takes the True or False output.",
            "Evaluates conditional ID m_nIndex (from Conditionals) and branches to 'True' or 'False'.");
        Add("BioSeqAct_PMExecuteTransition", "Action",
            "Runs a Mass Effect plot state transition to update story flags and variables.",
            "Executes state transition ID m_nIndex to apply story changes to the player's save.");
        Add("BioSeqAct_PMCheckIndex", "Action", "Checks a Mass Effect plot integer (number) variable.");
        Add("BioSeqAct_PMModifyIndex", "Action", "Changes a Mass Effect plot integer (number) variable.");
        Add("BioSeqAct_BlackScreen", "Action", "Fades or snaps the screen to black (and back out) for cutscenes or loading.");
        Add("BioSeqAct_PlayBinkMovie", "Action", "Plays a full-screen Bink (.bik) video cutscene.");
        Add("SFXSeqAct_PlayMovie", "Action", "Plays a full-screen Bink (.bik) video cutscene.");
        Add("BioSeqAct_SetStreamingState", "Action", "Loads or unloads named streaming level groups (like turning a room on or off).");
        Add("SFXSeqAct_SetStreamingState", "Action", "Loads or unloads named streaming level groups.");
        Add("BioSeqAct_CauseSave", "Action", "Triggers an automatic game save.");
        Add("SFXSeqAct_AutoSave", "Action", "Triggers an automatic game save.");
        Add("SFXSeqAct_PostWwiseEvent", "Action", "Plays or stops a Wwise sound or music event.");
        Add("WwisePostEvent", "Action", "Plays or stops a Wwise sound or music event.");
        Add("SFXSeqAct_SetMusicState", "Action", "Changes the current background music mood/state.");
        Add("BioSeqAct_SetMusicState", "Action", "Changes the current background music mood/state.");
        Add("SFXSeqAct_SetWeapon", "Action", "Equips a specific weapon on the linked character.");
        Add("SFXSeqAct_HolsterWeapon", "Action", "Makes the linked character draw or holster their weapon.");
        Add("SFXSeqAct_SetPlayerControl", "Action", "Locks or unlocks player movement and controls.");
        Add("SFXSeqAct_ShowSubtitle", "Action", "Displays a subtitle line on screen.");
        Add("BioSeqAct_ShowSubtitle", "Action", "Displays a subtitle line on screen.");
        Add("SFXSeqAct_FadeOut", "Action", "Fades the screen out to black.");
        Add("SFXSeqAct_FadeIn", "Action", "Fades the screen back in from black.");
        Add("SFXSeqAct_OpenGUI", "Action", "Opens an in-game menu or UI screen (like squad select or galaxy map).");
        Add("BioSeqAct_OpenGUI", "Action", "Opens an in-game menu or UI screen.");
        Add("SFXSeqAct_LoadArea", "Action", "Loads a different map/level.");
        Add("BioSeqAct_LoadLevel", "Action", "Loads a different map/level.");
        Add("SFXSeqAct_TeleportParty", "Action", "Teleports Shepard and squadmates to target spawn points.");
        Add("SFXSeqAct_Heal", "Action", "Restores health/shields on the linked character(s).");
        Add("SFXSeqAct_KillActor", "Action", "Instantly kills the linked character(s).");
        Add("SFXSeqAct_GiveXP", "Action", "Awards experience points (XP) to the player.");
        Add("SFXSeqAct_GiveCredits", "Action", "Gives (or takes) credits from the player.");
        Add("SFXSeqAct_UnlockAchievement", "Action", "Unlocks an achievement/trophy.");

        // ── Conditions ───────────────────────────────────────────────────────────────────
        Add("SeqCond_CompareBool", "Condition", "Checks if a True/False variable is True or False and picks that output.");
        Add("SeqCond_CompareInt", "Condition", "Compares two whole numbers (<, =, >) and follows the matching output.");
        Add("SeqCond_CompareFloat", "Condition", "Compares two decimal numbers (<, =, >) and follows the matching output.");
        Add("SeqCond_CompareObject", "Condition", "Checks whether two object links point to the exact same object.");
        Add("SeqCond_CompareString", "Condition", "Checks whether two text strings match.");
        Add("SeqCond_Increment", "Condition", "Adds to a whole number counter and checks whether it reached the target number.");
        Add("SeqCond_IncrementFloat", "Condition", "Adds to a decimal counter and checks whether it reached the target number.");
        Add("SeqCond_IsAlive", "Condition", "Checks whether the linked character is still alive.");
        Add("SeqCond_IsInCombat", "Condition", "Checks whether the player is currently in combat.");
        Add("SeqCond_SwitchObject", "Condition", "Matches an object against a list and fires the matching output.");
        Add("SeqCond_SwitchClass", "Condition", "Matches an object's class type against a list and fires the matching output.");
        Add("SeqCond_SwitchName", "Condition", "Matches a Name value against a list and fires the matching output.");
        Add("BioSeqCond_CheckPlotBool", "Condition", "Checks a Mass Effect plot True/False flag and branches True or False.");
        Add("SFXSeqCond_CheckPlotBool", "Condition", "Checks a Mass Effect plot True/False flag and branches True or False.");
        Add("BioSeqCond_IsPlayerFemale", "Condition", "Branches based on whether Shepard is Female or Male.");
        Add("SFXSeqCond_IsPlayerFemale", "Condition", "Branches based on whether Shepard is Female or Male.");
        Add("SFXSeqCond_IsSquadmateInParty", "Condition", "Checks whether a specific squadmate is currently in the active squad.");

        // ── Variables ────────────────────────────────────────────────────────────────────
        Add("SeqVar_Bool", "Variable", "Stores a True or False (on/off) value.");
        Add("SeqVar_Int", "Variable", "Stores a whole number (like 0, 1, or 10).");
        Add("SeqVar_Float", "Variable", "Stores a decimal number (like 1.5 or 0.25).");
        Add("SeqVar_String", "Variable", "Stores a piece of text.");
        Add("SeqVar_Name", "Variable", "Stores an Unreal Name value.");
        Add("SeqVar_Object", "Variable", "Points to a specific character, camera, or object in the level.");
        Add("SeqVar_ObjectList", "Variable", "Holds a list of multiple characters or objects.");
        Add("SeqVar_Player", "Variable", "Automatically points to the player (Shepard).");
        Add("SeqVar_External", "Variable", "A placeholder whose real value gets plugged in from the parent sequence.");
        Add("SeqVar_Named", "Variable", "Shares a variable by name with other nodes elsewhere in the sequence.");
        Add("SeqVar_RandomInt", "Variable", "Picks a random whole number between Min and Max each time it is read.");
        Add("SeqVar_RandomFloat", "Variable", "Picks a random decimal number between Min and Max each time it is read.");
        Add("SeqVar_Vector", "Variable", "Stores a 3D position or direction (X, Y, Z).");
        Add("BioSeqVar_ObjectFindByTag", "Variable",
            "Finds a character or object in the level by its Tag name (works even across different files!).");
        Add("SFXSeqVar_ObjectFindByTag", "Variable",
            "Finds a character or object in the level by its Tag name (works even across different files!).");
        Add("BioSeqVar_StoryManagerBool", "Variable", "Reads a Mass Effect plot True/False flag directly as a variable.");
        Add("SFXSeqVar_StoryManagerBool", "Variable", "Reads a Mass Effect plot True/False flag directly as a variable.");
        Add("BioSeqVar_StoryManagerInt", "Variable", "Reads a Mass Effect plot whole number directly as a variable.");
        Add("SFXSeqVar_StoryManagerInt", "Variable", "Reads a Mass Effect plot whole number directly as a variable.");
        Add("BioSeqVar_StoryManagerFloat", "Variable", "Reads a Mass Effect plot decimal number directly as a variable.");
        Add("BioSeqVar_StoryManagerStateId", "Variable", "Stores a Mass Effect plot state ID number.");
        Add("BioSeqVar_StrRef", "Variable", "Stores an in-game text ID (TLK StringRef).");

        return d;
    }
}

public sealed class ToolBoxItemSubtitleConverter : IValueConverter, IMultiValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        ConvertCore(value, MEGame.Unknown, parameter);

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        object item = values is { Length: > 0 } ? values[0] : null;
        MEGame game = values is { Length: > 1 } && values[1] is MEGame g ? g : MEGame.Unknown;
        return ConvertCore(item, game, parameter);
    }

    private static object ConvertCore(object value, MEGame game, object parameter)
    {
        string subtitle = SequenceObjectHelp.GetSubtitleForItem(value, game);
        if (string.Equals(parameter as string, "vis", StringComparison.OrdinalIgnoreCase))
        {
            return string.IsNullOrWhiteSpace(subtitle)
                ? System.Windows.Visibility.Collapsed
                : System.Windows.Visibility.Visible;
        }

        return subtitle;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class ToolBoxItemDescriptionConverter : IValueConverter, IMultiValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        SequenceObjectHelp.GetFullDescriptionForItem(value, MEGame.Unknown);

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        object item = values is { Length: > 0 } ? values[0] : null;
        MEGame game = values is { Length: > 1 } && values[1] is MEGame g ? g : MEGame.Unknown;
        return SequenceObjectHelp.GetFullDescriptionForItem(item, game);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
