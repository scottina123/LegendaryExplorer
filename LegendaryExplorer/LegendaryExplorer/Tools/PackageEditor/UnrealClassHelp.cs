using System;
using System.Collections.Generic;
using System.Text;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.PackageEditor;

public readonly record struct ClassHelpContent(string Title, string Subtitle, string Summary, string Description, string NoteKey);

public static class UnrealClassHelp
{
    private readonly record struct CuratedClassInfo(string Category, string Summary, string Description);

    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    private static readonly Dictionary<string, CuratedClassInfo> CuratedClasses = BuildCuratedClasses();

    public static ClassHelpContent Resolve(IEntry entry)
    {
        if (entry == null)
        {
            return new ClassHelpContent(
                "Object",
                "",
                "Select an entry in the tree to see what its class does.",
                "No entry information is available.",
                null);
        }

        // Reuse SequenceObjectHelp (and its shared seq:* user note keys) for all sequence/cutscene graph objects.
        if (SequenceObjectHelp.IsSequenceObject(entry))
        {
            SequenceObjectHelpContent seqHelp = SequenceObjectHelp.Resolve(entry);
            return new ClassHelpContent(seqHelp.Title, seqHelp.Subtitle, seqHelp.Summary, seqHelp.Description, seqHelp.NoteKey);
        }

        string className = entry.ClassName ?? "Object";
        string title = entry.ObjectName.Instanced;
        string noteKey = $"class:{className.Trim()}";

        string category;
        string summary;
        string baseDescription;
        string matchedClass;

        if (TryFindCurated(entry.Game, className, out CuratedClassInfo curated, out matchedClass))
        {
            category = curated.Category;
            summary = curated.Summary;
            baseDescription = curated.Description;
        }
        else
        {
            string baseClass = entry.Game != MEGame.Unknown
                ? GlobalUnrealObjectInfo.GetClassOrStructInfo(entry.Game, className)?.baseClass
                : null;
            string humanized = HumanizeClassName(className);
            category = InferFallbackCategory(className, baseClass);
            summary = string.IsNullOrEmpty(baseClass) || baseClass.Equals("Object", StringComparison.OrdinalIgnoreCase)
                ? $"A {humanized} asset/object in this file."
                : $"A {humanized} object (a specialized kind of {baseClass}).";
            baseDescription = string.IsNullOrEmpty(baseClass) || baseClass.Equals("Object", StringComparison.OrdinalIgnoreCase)
                ? $"An Unreal object of class {className} ({humanized})."
                : $"An Unreal object of class {className} ({humanized}), built on top of {baseClass}.";
            matchedClass = className;
        }

        string classLabel = string.Equals(matchedClass, className, StringComparison.OrdinalIgnoreCase)
            ? $"{category} · {className}"
            : $"{category} · {className} (type of {matchedClass})";
        string subtitle = $"{classLabel} · #{entry.UIndex}";

        var sb = new StringBuilder(baseDescription);
        if (entry is ImportEntry)
        {
            sb.Append("\n\n• Import: this entry is a link to an object defined in another game file.");
        }
        else if (entry is ExportEntry export && export.IsDefaultObject)
        {
            sb.Append("\n\n• Default object: stores the default starting property values for all objects of this class.");
        }

        return new ClassHelpContent(
            title,
            subtitle,
            $"{className} — {summary} Click for details.",
            sb.ToString(),
            noteKey);
    }

    public static ClassHelpContent ResolveClass(MEGame game, string className, string explicitSuperClass = null)
    {
        if (string.IsNullOrWhiteSpace(className))
        {
            return new ClassHelpContent(
                "Class",
                "",
                "Select a class to see what it does.",
                "No class information is available.",
                null);
        }

        string trimmedClass = className.Trim();
        if (SequenceObjectHelp.IsSequenceObjectClass(game, trimmedClass))
        {
            var seqInfo = new ClassInfo { ClassName = trimmedClass, baseClass = explicitSuperClass };
            SequenceObjectHelpContent seqHelp = SequenceObjectHelp.ResolveClassInfo(game, seqInfo);
            return new ClassHelpContent(
                seqHelp.Title,
                seqHelp.Subtitle,
                $"{trimmedClass} — {seqHelp.Summary} Click for details.",
                seqHelp.Description,
                seqHelp.NoteKey);
        }

        string noteKey = $"class:{trimmedClass}";
        string category;
        string summary;
        string description;
        string matchedClass;

        if (TryFindCurated(game, trimmedClass, explicitSuperClass, out CuratedClassInfo curated, out matchedClass))
        {
            category = curated.Category;
            summary = curated.Summary;
            description = curated.Description;
        }
        else
        {
            string baseClass = !string.IsNullOrWhiteSpace(explicitSuperClass)
                ? explicitSuperClass
                : game != MEGame.Unknown
                    ? GlobalUnrealObjectInfo.GetClassOrStructInfo(game, trimmedClass)?.baseClass
                    : null;
            string humanized = HumanizeClassName(trimmedClass);
            category = InferFallbackCategory(trimmedClass, baseClass);
            summary = string.IsNullOrEmpty(baseClass) || baseClass.Equals("Object", StringComparison.OrdinalIgnoreCase)
                ? $"A {humanized} asset/object class."
                : $"A {humanized} class (a specialized kind of {baseClass}).";
            description = string.IsNullOrEmpty(baseClass) || baseClass.Equals("Object", StringComparison.OrdinalIgnoreCase)
                ? $"An Unreal class named {trimmedClass} ({humanized})."
                : $"An Unreal class named {trimmedClass} ({humanized}), built on top of {baseClass}.";
            matchedClass = trimmedClass;
        }

        string subtitle = string.Equals(matchedClass, trimmedClass, StringComparison.OrdinalIgnoreCase)
            ? $"{category} · {trimmedClass}"
            : $"{category} · {trimmedClass} (type of {matchedClass})";

        return new ClassHelpContent(
            trimmedClass,
            subtitle,
            $"{trimmedClass} — {summary} Click for details.",
            description,
            noteKey);
    }

    private static bool TryFindCurated(MEGame game, string className, out CuratedClassInfo info, out string matchedClass) =>
        TryFindCurated(game, className, explicitSuperClass: null, out info, out matchedClass);

    private static bool TryFindCurated(MEGame game, string className, string explicitSuperClass, out CuratedClassInfo info, out string matchedClass)
    {
        info = default;
        matchedClass = null;

        if (string.IsNullOrWhiteSpace(className))
        {
            return false;
        }

        if (CuratedClasses.TryGetValue(className, out info))
        {
            matchedClass = className;
            return true;
        }

        var visited = new HashSet<string>(IgnoreCase) { className };
        string current = !string.IsNullOrWhiteSpace(explicitSuperClass)
            ? explicitSuperClass
            : game != MEGame.Unknown
                ? GlobalUnrealObjectInfo.GetClassOrStructInfo(game, className)?.baseClass
                : null;
        while (!string.IsNullOrEmpty(current) && visited.Add(current))
        {
            if (current.Equals("Object", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (CuratedClasses.TryGetValue(current, out info))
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

    private static string InferFallbackCategory(string className, string baseClass)
    {
        if (className.EndsWith("Component", StringComparison.OrdinalIgnoreCase)) return "Component";
        if (className.EndsWith("Actor", StringComparison.OrdinalIgnoreCase)) return "Level Actor";
        if (className.EndsWith("Volume", StringComparison.OrdinalIgnoreCase)) return "Level Volume";
        if (className.EndsWith("Track", StringComparison.OrdinalIgnoreCase)
            || className.Contains("InterpTrack", StringComparison.OrdinalIgnoreCase)
            || className.Contains("EvtSysTrack", StringComparison.OrdinalIgnoreCase)) return "Cutscene Track";
        if (className.Contains("MaterialExpression", StringComparison.OrdinalIgnoreCase)) return "Shader Node";
        if (className.Contains("ParticleModule", StringComparison.OrdinalIgnoreCase)) return "VFX Rule";
        if (className.Contains("AnimNode", StringComparison.OrdinalIgnoreCase)) return "AnimTree Node";
        if (className.Contains("SkelControl", StringComparison.OrdinalIgnoreCase)) return "Bone Controller";
        if (className.EndsWith("Property", StringComparison.OrdinalIgnoreCase)) return "Class Property";
        if (!string.IsNullOrEmpty(baseClass) && !baseClass.Equals("Object", StringComparison.OrdinalIgnoreCase))
        {
            return baseClass;
        }
        return "Class";
    }

    internal static string HumanizeClassName(string className)
    {
        if (string.IsNullOrWhiteSpace(className))
        {
            return "object";
        }

        string core = className.Trim();
        string[] prefixes = ["Bio", "SFX", "RB_", "UI"];
        foreach (string prefix in prefixes)
        {
            if (core.Length > prefix.Length
                && core.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && (prefix.EndsWith('_') || char.IsUpper(core[prefix.Length])))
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
                if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
                continue;
            }

            if (i > 0 && char.IsUpper(c))
            {
                char prev = core[i - 1];
                bool nextIsLower = i + 1 < core.Length && char.IsLower(core[i + 1]);
                if (char.IsLower(prev) || char.IsDigit(prev) || (char.IsUpper(prev) && nextIsLower))
                {
                    if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
                }
            }

            sb.Append(c);
        }

        return sb.Length > 0 ? sb.ToString() : className;
    }

    private static Dictionary<string, CuratedClassInfo> BuildCuratedClasses()
    {
        var d = new Dictionary<string, CuratedClassInfo>(IgnoreCase);

        void Add(string className, string category, string summary, string description = null) =>
            d[className] = new CuratedClassInfo(category, summary, description ?? summary);

        // ── Folders, Worlds & Levels ─────────────────────────────────────────────────────
        Add("Package", "Folder",
            "A folder inside the file used to group related assets together (like models, textures, or animations).");
        Add("World", "Level",
            "The main container for a game map/level and everything placed inside it.");
        Add("Level", "Level",
            "Holds all the placed actors (characters, props, lights, triggers, and cutscenes) in this map chunk.");
        Add("WorldInfo", "Level Settings",
            "Global rules and settings for this level (gravity, lighting defaults, kill height, and music).");
        Add("BioWorldInfo", "Level Settings",
            "Global Mass Effect level settings (lighting, music, ambient sound, and gameplay rules).");
        Add("LevelStreaming", "Level Streaming",
            "Controls when a sub-level chunk loads into or unloads from memory.");
        Add("Model", "Level Geometry",
            "Built-in static level geometry (floors, walls, and BSP shapes compiled into the map).");
        Add("ModelComponent", "Level Geometry",
            "Renders a chunk of built-in static level geometry.");
        Add("Polys", "Level Geometry",
            "Stores the raw polygon surfaces for built-in level geometry.");

        // ── Dialogues, Stages & Cutscene Tracks ──────────────────────────────────────────
        Add("BioConversation", "Dialogue",
            "A full Mass Effect dialogue tree — holds NPC lines, player wheel choices, speaker list, plot checks, and links to cutscene clips.",
            "Stores an entire conversation.\n\n• Open it in Dialogue Editor to visually edit lines, wheel choices, speakers, and plot flags.");
        Add("BioStage", "Cutscene Stage",
            "A conversation stage defining where characters stand (marks) and where cutscene cameras sit.");
        Add("InterpGroup", "Cutscene Group",
            "A group of timeline tracks inside a Matinee cutscene representing one character, prop, or camera.");
        Add("InterpGroupDirector", "Cutscene Director",
            "The master camera-switching group inside a Matinee cutscene (contains the Director cut track).");
        Add("BioEvtSysTrackGesture", "Cutscene Track",
            "Controls a character's starting stance, transitions, poses, and talking gestures during a cutscene.");
        Add("BioEvtSysTrackVOElements", "Cutscene Track",
            "Plays spoken voice lines and triggers lip-sync at specific times in a cutscene.");
        Add("BioEvtSysTrackLookAt", "Cutscene Track",
            "Controls where a character's eyes, head, and upper body look during a cutscene.");
        Add("BioEvtSysTrackDOF", "Cutscene Track",
            "Controls camera blur (Depth of Field) — what distance is sharp and how blurry the background looks.");
        Add("BioEvtSysTrackLighting", "Cutscene Track",
            "Animates cutscene lights (color, brightness, or on/off) over time.");
        Add("BioEvtSysTrackSwitchCamera", "Cutscene Track",
            "Switches between stage or cutscene camera angles during dialogue.");
        Add("BioEvtSysTrackProp", "Cutscene Track",
            "Controls equipping, holding, firing, or putting away props and weapons during a cutscene.");
        Add("BioEvtSysTrackSetFacing", "Cutscene Track",
            "Turns a character to face a target or direction during a cutscene.");
        Add("BioEvtSysTrackInterrupt", "Cutscene Track",
            "Defines when a Paragon or Renegade interrupt prompt appears during a cutscene.");
        Add("BioEvtSysTrackSubtitles", "Cutscene Track",
            "Displays timed subtitle lines during a cutscene.");
        Add("BioEvtSysTrackSound", "Cutscene Track",
            "Plays timed sound effects during a cutscene.");
        Add("InterpTrackMove", "Cutscene Track",
            "Moves and rotates a character, prop, or camera along a 3D path over time.");
        Add("InterpTrackDirector", "Cutscene Track",
            "Switches between different cameras (camera cuts) during a cutscene.");
        Add("InterpTrackAnimControl", "Cutscene Track",
            "Plays animation clips on a character or animated model along a cutscene timeline.");
        Add("InterpTrackEvent", "Cutscene Track",
            "Fires Kismet event triggers at specific moments during a cutscene.");
        Add("InterpTrackFade", "Cutscene Track",
            "Fades the entire screen to or from black over time.");
        Add("InterpTrackFloatProp", "Cutscene Track",
            "Changes a number property (like camera zoom/FOV or light brightness) smoothly over time.");
        Add("InterpTrackVectorProp", "Cutscene Track",
            "Changes a 3D position or color property smoothly over time.");
        Add("InterpTrackColorProp", "Cutscene Track",
            "Changes a color property smoothly over time.");
        Add("InterpTrackToggle", "Cutscene Track",
            "Turns a light, effect, or object on and off at specific times in a cutscene.");
        Add("InterpTrackVisibility", "Cutscene Track",
            "Hides or shows an object at specific times in a cutscene.");
        Add("InterpTrackSound", "Cutscene Track",
            "Plays sound clips at specific times in a cutscene.");
        Add("InterpTrackFaceFX", "Cutscene Track",
            "Plays facial animation and lip-sync clips along a cutscene timeline.");
        Add("InterpTrack", "Cutscene Track",
            "One timeline track inside a Matinee cutscene controlling a specific behavior over time.");

        // ── 3D Models, Characters, Skeletons & Morphs ────────────────────────────────────
        Add("StaticMesh", "3D Model",
            "A non-animated 3D model (like walls, furniture, crates, ships, or props).",
            "Stores the 3D shape, collision, and default materials for a rigid object.\n\n• Open it in Meshplorer to preview or replace the 3D mesh.");
        Add("StaticMeshActor", "Level Actor",
            "Places a non-animated StaticMesh 3D model into the level at a specific position, rotation, and scale.");
        Add("StaticMeshCollectionActor", "Level Actor",
            "Groups many static 3D props together in the level for faster rendering.");
        Add("StaticMeshComponent", "Component",
            "Attaches a StaticMesh 3D model (and optional material overrides) to an actor in the level.");
        Add("SkeletalMesh", "3D Character / Rigged Model",
            "An animated 3D model with skeleton bones (characters, heads, hair, outfits, weapons, creatures).",
            "Stores the rigged 3D mesh, skeleton, LODs, and default materials.\n\n• Open it in Meshplorer to inspect or import an updated mesh.");
        Add("SkeletalMeshActor", "Level Actor",
            "Places an animated SkeletalMesh into the level.");
        Add("SkeletalMeshComponent", "Component",
            "Attaches an animated SkeletalMesh (plus its materials, animations, and morphs) to a character or actor.");
        Add("BioMorphFace", "Character Head Morph",
            "A character's custom face shape, hair, accessories, skin/eye/hair colors, and facial bone tweaks.",
            "Defines how a character's head looks.\n\n• Use the Morph Editor tab to preview and edit features, hair, and colors.");
        Add("MorphTargetSet", "Morphs",
            "A pack of face or body shape morphs that can bend and reshape a SkeletalMesh.");
        Add("MorphTarget", "Morph",
            "One saved shape deformation (like a facial expression or slider shape) for a SkeletalMesh.");
        Add("PhysicsAsset", "Physics / Ragdoll",
            "Ragdoll joints and physical collision shapes attached to a character's skeleton.");
        Add("RB_BodySetup", "Physics Collision",
            "Physical collision hull/shapes for a 3D model so characters and bullets don't pass through it.");
        Add("Pawn", "Character",
            "A character, squadmate, NPC, or enemy placed in the level.");
        Add("BioPawn", "Character",
            "A Mass Effect character (Shepard, squadmate, NPC, or enemy) with head/body meshes, animations, and AI.");
        Add("SFXStuntActor", "Cutscene Character",
            "A lightweight character stand-in placed specifically for cutscenes and conversations.");
        Add("CameraActor", "Camera",
            "A camera placed in the level for cutscenes or special views.");

        // ── Animations & FaceFX ──────────────────────────────────────────────────────────
        Add("AnimSequence", "Animation",
            "A single animation clip (walking, talking gesture, idle stance, sitting, combat move, etc.).");
        Add("AnimSet", "Animation Pack",
            "A pack of animation clips (AnimSequences) that share the same skeleton bones.");
        Add("BioDynamicAnimSet", "Cutscene Animation Pack",
            "A Mass Effect animation pack loaded dynamically for cutscenes and conversations.");
        Add("BioAnimSetData", "Skeleton Data",
            "Shared bone list and retargeting data used by one or more AnimSets.");
        Add("AnimTree", "Animation Blueprint",
            "A graph controlling how idle, walking, combat, and facial animations blend together on a character.");
        Add("AnimNode", "AnimTree Node",
            "One building block inside an AnimTree that plays, blends, or switches animations.");
        Add("SkelControlBase", "Bone Controller",
            "Procedurally adjusts skeleton bones while the game runs (like head look-at, weapon aim, or foot placement).");
        Add("FaceFXAsset", "FaceFX Rig",
            "A character's facial bone/morph rig used to drive lip-sync and facial expressions.");
        Add("FaceFXAnimSet", "FaceFX Lip-Sync Pack",
            "A pack of lip-sync and facial expression animations linked to spoken dialogue lines.");

        // ── Materials, Textures & Shaders ────────────────────────────────────────────────
        Add("Texture2D", "Texture Image",
            "A 2D image texture (color/diffuse, normal/bump map, specular/mask, UI icon, etc.).",
            "Stores an image used by materials or UI.\n\n• Use the Texture tab to preview or replace it.");
        Add("TextureCube", "Cubemap Texture",
            "A 6-sided cube image used for glossy reflections and skyboxes.");
        Add("TextureMovie", "Video Texture",
            "A Bink video played directly on an in-game screen or surface.");
        Add("Material", "Master Material",
            "A master shader defining how a surface reacts to light, color, transparency, and textures.");
        Add("MaterialInstanceConstant", "Material Instance",
            "A customizable copy of a Material that swaps textures, colors, and shine settings without rebuilding shaders.");
        Add("MaterialInstance", "Material Instance",
            "A customizable copy of a parent Material with overridden colors, numbers, or textures.");
        Add("DecalMaterial", "Decal Material",
            "A material designed to be stamped flat onto walls or floors (grime, signs, scorch marks).");
        Add("DecalActor", "Level Decal",
            "Stamps a flat DecalMaterial onto nearby walls or floors in the level.");
        Add("MaterialExpression", "Shader Node",
            "One math, color, or texture block inside a Material's shader graph.");
        Add("ShaderCache", "Compiled Shaders",
            "Pre-compiled graphics card shader code for materials stored in this file.");

        // ── Lighting & Post-Processing ───────────────────────────────────────────────────
        Add("PointLight", "Light", "A light bulb placed in the level that shines outward in all directions.");
        Add("PointLightComponent", "Light Component", "Shines light outward in all directions up to its Radius.");
        Add("SpotLight", "Light", "A cone-shaped spotlight placed in the level pointing in one direction.");
        Add("SpotLightComponent", "Light Component", "Shines a focused cone of light in one direction.");
        Add("DirectionalLight", "Light", "A distant sun/moon light shining parallel rays across the whole level.");
        Add("DirectionalLightComponent", "Light Component", "Shines parallel sun/moon light rays across the whole level.");
        Add("SkyLight", "Light", "Soft ambient fill light illuminating shadowed areas.");
        Add("SkyLightComponent", "Light Component", "Adds soft ambient fill light to shadowed areas.");
        Add("LightComponent", "Light Component", "Emits light (with configurable brightness, color, shadows, and lighting channels).");
        Add("PostProcessVolume", "Visual Mood Volume",
            "An invisible area that adjusts color grading, bloom, blur, and lighting mood when the camera enters it.");
        Add("LightMapTexture2D", "Baked Lighting", "Pre-baked lighting image painted onto static level surfaces.");
        Add("ShadowMapTexture2D", "Baked Shadows", "Pre-baked shadow image painted onto static level surfaces.");
        Add("ShadowMap2D", "Baked Shadows", "Links a static surface to its pre-baked shadow map.");

        // ── Audio & Localization ─────────────────────────────────────────────────────────
        Add("WwiseEvent", "Sound / Music Event",
            "A playable audio trigger (voice line, sound effect, or music cue) that references Wwise audio streams or banks.");
        Add("WwiseStream", "Audio Clip",
            "Compressed audio data (voice, SFX, or music) stored inside this file or in an external .afc file.");
        Add("WwiseBank", "Sound Bank",
            "A Wwise container packing multiple sound effects and audio playback rules together.");
        Add("SoundCue", "Audio Cue",
            "A playable sound effect or audio graph (common in ME1/LE1).");
        Add("SoundNodeWave", "Audio Clip",
            "Raw audio waveform clip played by a SoundCue.");
        Add("BioTlkFile", "Text Table (TLK)",
            "Stores localized in-game text strings (dialogue, subtitles, item names) looked up by StringRef ID.");
        Add("BioTlkFileSet", "Text Table Set",
            "Groups male/female or multi-language BioTlkFile text tables together.");

        // ── VFX / Particles ──────────────────────────────────────────────────────────────
        Add("ParticleSystem", "Visual Effect (VFX)",
            "A visual effect made of particle emitters (fire, smoke, sparks, biotics, holograms, rain).");
        Add("ParticleEmitter", "VFX Layer",
            "One particle layer inside a ParticleSystem.");
        Add("ParticleLODLevel", "VFX Detail Level",
            "Holds the behavior modules for one detail level of a ParticleEmitter.");
        Add("ParticleModule", "VFX Behavior Rule",
            "Controls one aspect of particles (spawn rate, color, size, speed, gravity, or lifetime).");
        Add("Emitter", "Level VFX",
            "Places a ParticleSystem visual effect into the level.");
        Add("ParticleSystemComponent", "VFX Component",
            "Plays a ParticleSystem visual effect attached to an actor.");

        // ── UI, Data Tables, Code & Navigation ───────────────────────────────────────────
        Add("GFxMovieInfo", "UI / Menu Screen",
            "A Scaleform Flash UI screen or HUD graphic (menus, HUD bars, codex, loading screens).");
        Add("SwfMovie", "UI / Menu Screen",
            "A Scaleform Flash UI movie asset (HUD or menu graphics).");
        Add("Bio2DA", "Data Table (2DA)",
            "A spreadsheet-style data table used by Mass Effect for game stats, items, appearances, and settings.");
        Add("Bio2DANumberedRows", "Data Table (2DA)",
            "A numbered spreadsheet-style data table used by Mass Effect for game stats and settings.");
        Add("Class", "Script Class Blueprint",
            "An UnrealScript class definition specifying the properties, default values, and code functions for objects of this type.");
        Add("Function", "Script Function",
            "Compiled UnrealScript code defining one action or calculation on its parent Class.");
        Add("State", "Script State",
            "A mode inside an UnrealScript Class that groups state-specific functions and behavior.");
        Add("ScriptStruct", "Data Group Blueprint",
            "Defines a reusable group of fields (a Struct) used by UnrealScript properties.");
        Add("Struct", "Data Group Blueprint",
            "Defines a reusable group of fields used by UnrealScript.");
        Add("Enum", "Choice List Blueprint",
            "Defines a named list of preset choices used by enum properties.");
        Add("Property", "Class Property Definition",
            "Defines one property slot (its name and data type) on an UnrealScript Class or Struct.");
        Add("ObjectRedirector", "Asset Shortcut",
            "Redirects old references to an asset that was moved or renamed.");
        Add("TriggerVolume", "Trigger Zone",
            "An invisible 3D box in the level that fires Kismet events when characters walk into or out of it.");
        Add("BlockingVolume", "Invisible Wall",
            "An invisible solid wall placed in the level to stop characters from walking out of bounds.");
        Add("Volume", "Level Zone",
            "An invisible 3D box area in the level used for triggers, collision barriers, lighting, or special zone effects.");
        Add("BioTriggerStream", "Streaming Trigger",
            "An invisible Mass Effect zone that loads or unloads streaming level chunks when the player enters it.");
        Add("NavigationPoint", "AI Waypoint",
            "A pathfinding or spawn marker used by characters and AI to navigate the level.");
        Add("CoverLink", "Combat Cover",
            "Defines a wall or barrier that characters can take combat cover behind.");
        Add("Actor", "Level Object",
            "An object placed inside a level (has a Location, Rotation, and Scale, plus attached components).");
        Add("ActorComponent", "Component",
            "A modular part attached to a level actor (such as a mesh, light, sound, or collision shape).");
        Add("Object", "Base Object",
            "The most basic Unreal object type that all other assets and classes build upon.");

        return d;
    }
}
