using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorer.Tools.Soundplorer;
using LegendaryExplorer.Tools.FaceFXEditor;
using LegendaryExplorer.Tools.InterpEditor;
using LegendaryExplorer.Tools.AFCCompactorWindow;
using LegendaryExplorer.Tools.AnimationImporterExporter;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.ConditionalsEditor;
using LegendaryExplorer.Tools.Meshplorer;
using LegendaryExplorer.Tools.PathfindingEditor;
using LegendaryExplorer.Tools.WwiseEditor;
using LegendaryExplorer.Tools.TFCCompactor;
using LegendaryExplorer.Tools.TFCEditor;
using LegendaryExplorer.Tools.MountEditor;
using LegendaryExplorer.ToolsetDev;
using LegendaryExplorer.ToolsetDev.MemoryAnalyzer;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using Newtonsoft.Json;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using System.Text;
using LegendaryExplorer.GameInterop;
using LegendaryExplorer.Tools.AnimationViewer;
using LegendaryExplorer.Tools.AssetViewer;
using LegendaryExplorer.Tools.ClassViewer;
using LegendaryExplorer.Tools.PlotDatabase;
using LegendaryExplorer.Tools.ScriptDebugger;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.SFXGalaxyEditor;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;
using LegendaryExplorer.Tools.PathfindingNetworkEditor;

namespace LegendaryExplorer;

public class Tool : DependencyObject
{
    public string name { get; set; }
    // Keep the saved tool identity and old search term while presenting the friendly name.
    public string DisplayName => name == "SFXGalaxy Editor (LE2/LE3)" ? "Galaxy Map Editor (LE2/LE3)" : name;
    public ImageSource icon { get; set; }
    public string Abbreviation { get; init; } = string.Empty;
    private Brush mainMenuAccent;
    public Brush MainMenuAccent => mainMenuAccent ??= MainWindow.ToolTileAppearance.CreateAccent(icon);
    public Action open { get; set; }
    public List<string> tags;
    public string category { get; set; }
    public string category2 { get; set; }
    public string description { get; set; }
    public Type type { get; set; }
    public bool IsFavorited
    {
        get => (bool)GetValue(IsFavoritedProperty);
        set => SetValue(IsFavoritedProperty, value);
    }

    // Using a DependencyProperty as the backing store for IsFavorited.  This enables animation, styling, binding, etc...
    public static readonly DependencyProperty IsFavoritedProperty =
        DependencyProperty.Register(nameof(IsFavorited), typeof(bool), typeof(Tool), new PropertyMetadata(false, OnIsFavoritedChanged));

    private static void OnIsFavoritedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((Tool)d).SetFavoriteMembership((bool)e.NewValue);
    }

    public bool IsPinnedToTaskbar
    {
        get => (bool)GetValue(IsPinnedToTaskbarProperty);
        set => SetValue(IsPinnedToTaskbarProperty, value);
    }

    public static readonly DependencyProperty IsPinnedToTaskbarProperty =
        DependencyProperty.Register(nameof(IsPinnedToTaskbar), typeof(bool), typeof(Tool),
            new PropertyMetadata(false, OnIsPinnedToTaskbarChanged));

    private static void OnIsPinnedToTaskbarChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((Tool)d).SetFavoriteMembership((bool)e.NewValue);

    private bool synchronizingMembership;

    private void SetFavoriteMembership(bool value)
    {
        if (synchronizingMembership) return;
        synchronizingMembership = true;
        try
        {
            IsFavorited = value;
            IsPinnedToTaskbar = value;
        }
        finally
        {
            synchronizingMembership = false;
        }
        ToolSet.SaveTaskbarPins(this);
    }
}

public static class ToolSet
{
    private const string ICON_COMING_SOON_RES_NAME = "iconPlaceholder";

    private static HashSet<Tool> items;
    private static bool synchronizingTaskbarPins;
    private static readonly List<Tool> taskbarPins = new();
    private static readonly IReadOnlyList<Tool> pinnedToolsView = taskbarPins.AsReadOnly();

    public static event EventHandler FavoritesChanged;
    public static event EventHandler TaskbarPinsChanged;

    public static IReadOnlyCollection<Tool> Items => items;
    public static IReadOnlyList<Tool> PinnedTools => pinnedToolsView;

    public static void Initialize()
    {
        ThemeManager.ThemeChanged -= ThemeManager_OnThemeChanged;
        ThemeManager.ThemeChanged += ThemeManager_OnThemeChanged;
        global::LE1GalaxyMapEditor.Theming.EditorThemeManager.WindowCloseCancelled -= LE1GalaxyMapEditor_OnWindowCloseCancelled;
        global::LE1GalaxyMapEditor.Theming.EditorThemeManager.WindowCloseCancelled += LE1GalaxyMapEditor_OnWindowCloseCancelled;
        ApplyLE1GalaxyMapEditorTheme();

        HashSet<Tool> set = new();

        #region Toolset Devs

#if DEBUG
        set.Add(new Tool
        {
            name = "AutoTOC",
            Abbreviation = "atoc",
            type = typeof(Tools.AutoTOC.AutoTOCWindow),
            icon = Application.Current.FindResource("iconAutoTOC") as ImageSource,
            open = () =>
            {
                (new Tools.AutoTOC.AutoTOCWindow()).Show();
            },
            tags = ["user", "toc", "tocing", "crash", "infinite", "loop", "loading"],
            category = "Toolset Devs",
            description = "AutoTOC is a tool for ME3 and LE that updates and/or creates the PCConsoleTOC.bin files associated with the base game and each DLC."
        });

        set.Add(new Tool
        {
            name = "Memory Analyzer",
            Abbreviation = "mem",
            type = typeof(MemoryAnalyzerUI),
            icon = Application.Current.FindResource("iconMemoryAnalyzer") as ImageSource,
            open = () =>
            {
                (new MemoryAnalyzerUI()).Show();
            },
            tags = ["utility", "toolsetdev"],
            category = "Toolset Devs",
            description = "Memory Analyzer allows you to track references to objects to help trace memory leaks."
        });

        set.Add(new Tool
        {
            name = "File Hex Analyzer",
            Abbreviation = "hex",
            type = typeof(FileHexViewer),
            icon = Application.Current.FindResource("iconFileHexAnalyzer") as ImageSource,
            open = () =>
            {
                (new FileHexViewer()).Show();
            },
            tags = ["utility", "toolsetdev", "hex"],
            category = "Toolset Devs",
            description = "File Hex Analyzer is a package hex viewer that shows references in the package hex. It also works with non-package files, but won't show any references, obviously."
        });

        set.Add(new Tool
        {
            name = "PSA Viewer",
            Abbreviation = "psa",
            type = typeof(PSAViewerWindow),
            icon = Application.Current.FindResource("iconPlaceholder") as ImageSource,
            open = () =>
            {
                (new PSAViewerWindow()).Show();
            },
            tags = ["utility", "toolsetdev", "animation"],
            category = "Toolset Devs",
            description = "PSA Viewer is a tool for viewing the contents of a PSA file."
        });

        set.Add(new Tool
        {
            name = "SFAR Explorer",
            Abbreviation = "sfar",
            type = typeof(Tools.SFARExplorer.SFARExplorerWindow),
            icon = Application.Current.FindResource("iconSFARExplorer") as ImageSource,
            open = () =>
            {
                (new Tools.SFARExplorer.SFARExplorerWindow()).Show();
            },
            tags = ["developer", "dlc"],
            category = "Toolset Devs",
            description = "SFAR Explorer allows you to explore and extract ME3 DLC archive files (SFAR).",
        });

        set.Add(new Tool
        {
            name = "Shader Comparison",
            Abbreviation = "shd",
            type = typeof(ToolsetDev.ShaderComparisonWindow),
            icon = Application.Current.FindResource("iconPlaceholder") as ImageSource,
            open = () =>
            {
                (new ToolsetDev.ShaderComparisonWindow()).Show();
            },
            tags = ["utility", "toolsetdev", "shader", "compare", "material", "hlsl"],
            category = "Toolset Devs",
            description = "Shader Comparison allows you to compare shaders from two different package files side-by-side, showing decompiled HLSL and parameter bindings from the shader cache."
        });

        set.Add(new Tool
        {
            name = "Pathfinding Network Editor",
            Abbreviation = "pne",
            type = typeof(PathfindingNetworkEditorWindow),
            icon = Application.Current.FindResource("iconPathfindingEditor") as ImageSource,
            open = () =>
            {
                (new PathfindingNetworkEditorWindow()).Show();
            },
            tags = ["user", "developer", "path", "ai", "combat", "spline", "spawn", "map", "path", "node", "cover", "level"],
            category = "Toolset Devs",
            description = "Pathfinding Network Editor is an editor for editing pathfinding nodes.",
        });
#endif
        #endregion

        #region Utilities
        set.Add(new Tool
        {
            name = "Animation Viewer",
            Abbreviation = "aniv",
            type = typeof(Tools.AnimationViewer.AnimationViewerWindow),
            icon = Application.Current.FindResource("iconAnimViewer") as ImageSource,
            open = () =>
            {
                if (Tools.AnimationViewer.AnimationViewerWindow.Instance == null)
                {
                    (new Tools.AnimationViewer.AnimationViewerWindow()).Show();
                }
                else
                {
                    Tools.AnimationViewer.AnimationViewerWindow.Instance.RestoreAndBringToFront();
                }
            },
            tags = ["utility", "animation", "gesture"],
            category = "Cinematic Tools",
            category2 = "Utilities",
            description = "Animation Viewer allows you to preview any animation in Mass Effect 3 (OT only)."
        });

#if DEBUG
        set.Add(new Tool
        {
            name = "Asset Viewer",
            Abbreviation = "asv",
            type = typeof(AssetViewerWindow),
            icon = Application.Current.FindResource("iconAssetViewer") as ImageSource,
            open = () =>
            {
                var gameDialog = new GameSelectionDialog(Application.Current.MainWindow, "Asset Viewer game selector",
                    promptText: "Choose a game to use Asset Viewer with:", supportedGames: AssetViewerWindow.SupportedGames,
                    defaultGame: GameController.GetRunningMEGame(AssetViewerWindow.SupportedGames) ?? MEGame.LE3,
                    hideUnsupportedGames: true);

                if (gameDialog.ShowDialog() == true)
                {
                    MEGame game = gameDialog.SelectedGame;
                    if (AssetViewerWindow.Instance(game) is { } instance)
                    {
                        instance.RestoreAndBringToFront();
                    }
                    else
                    {
                        (new AssetViewerWindow(game, true)).Show();
                    }
                }
            },
            tags = ["utility", "animation", "gesture"],
            category = "Cinematic Tools",
            category2 = "Utilities",
            description = "IN DEVELOPMENT: (LE ONLY) Asset Viewer allows you to preview game assets within the game. Asset types include meshes, animations, and particle systems."
        });

        set.Add(new Tool
        {
            name = "Object Instance Database Viewer",
            Abbreviation = "obj",
            type = typeof(Tools.ObjectInstanceViewer.ObjectInstanceDBViewerWindow),
            icon = Application.Current.FindResource("iconObjectDBViewer") as ImageSource,
            open = () =>
            {
                var gameDialog = new GameSelectionDialog(null, "Object Instance Database Viewer game selector",
                    promptText: "Choose a game to use Object Instance Database Viewer with:", defaultGame: MEGame.LE3);
                if (gameDialog.ShowDialog() == true)
                {
                    new Tools.ObjectInstanceViewer.ObjectInstanceDBViewerWindow(gameDialog.SelectedGame).Show();
                }
            },
            tags = ["utility", "database"],
            category = "Utilities",
            description = "Tool to locate objects in files by name using the Object Instance Databse (ObjectInstanceDB) system."
        });
#endif
        set.Add(new Tool
        {
            name = "Class Hierarchy Viewer",
            Abbreviation = "cls",
            type = typeof(Tools.ClassViewer.ClassViewerWindow),
            icon = Application.Current.FindResource("iconClassViewer") as ImageSource,
            open = () =>
            {
                var gameDialog = new GameSelectionDialog(null, "Class Hierarchy Viewer game selector",
                    promptText: "Choose a game to use Class Hierarchy Viewer with:", defaultGame: GameController.GetRunningMEGame() ?? MEGame.LE3);

                if (gameDialog.ShowDialog() == true)
                {
                    new ClassViewerWindow(gameDialog.SelectedGame).Show();
                }
            },
            tags = ["utility", "class", "property"],
            category = "Utilities",
            description = "Class Hierarchy Viewer shows you how classes and properties inherit from each other, and where some override."
        });
        set.Add(new Tool
        {
            name = "Live Level Editor",
            Abbreviation = "lle",
            type = typeof(Tools.LiveLevelEditor.LELiveLevelEditorWindow),
            icon = Application.Current.FindResource("iconLiveLevelEditor") as ImageSource,
            open = () =>
            {
                MEGame[] supportedGames = [MEGame.ME2, MEGame.ME3, MEGame.LE1, MEGame.LE2, MEGame.LE3, MEGame.LMP];
                var gameDialog = new GameSelectionDialog(null, "Live Level Editor game selector",
                    promptText: "Choose a game to use Live Level Editor with:", supportedGames: supportedGames,
                    defaultGame: GameController.GetRunningMEGame(supportedGames) ?? MEGame.LE3);

                if (gameDialog.ShowDialog() == true)
                {
                    MEGame game = gameDialog.SelectedGame;
                    if (game.IsLEGame())
                    {
                        if (Tools.LiveLevelEditor.LELiveLevelEditorWindow.Instance(game) is { } instance)
                        {
                            instance.RestoreAndBringToFront();
                        }
                        else
                        {
                            (new Tools.LiveLevelEditor.LELiveLevelEditorWindow(game)).Show();
                        }
                    }
                    else
                    {
                        if (Tools.LiveLevelEditor.LiveLevelEditorWindow.Instance(game) is { } instance)
                        {
                            instance.RestoreAndBringToFront();
                        }
                        else
                        {
                            (new Tools.LiveLevelEditor.LiveLevelEditorWindow(game)).Show();
                        }
                    }
                }
            },
            tags = ["utility"],
            category = "Utilities",
            description = "Live Level Editor allows you to preview the effect of property changes to Actors in game, to reduce iteration times."
        });

        set.Add(new Tool
        {
            name = "Script Debugger",
            Abbreviation = "dbg",
            type = typeof(ScriptDebuggerWindow),
            icon = Application.Current.FindResource("iconScriptDebugger") as ImageSource,
            open = () =>
            {
                var gameDialog = new GameSelectionDialog(Application.Current.MainWindow, "Script Debugger game selector",
                    promptText: "Choose a game to use Script Debugger with:", supportedGames: ScriptDebuggerWindow.SupportedGames,
                    defaultGame: GameController.GetRunningMEGame(ScriptDebuggerWindow.SupportedGames) ?? MEGame.LE3,
                    hideUnsupportedGames: true);

                if (gameDialog.ShowDialog() == true)
                {
                    MEGame game = gameDialog.SelectedGame;
                    if (ScriptDebuggerWindow.Instance(game) is { } instance)
                    {
                        instance.RestoreAndBringToFront();
                    }
                    else
                    {
                        (new ScriptDebuggerWindow(game)).Show();
                    }
                }
            },
            tags = ["utility", "unrealscript"],
            category = "Utilities",
            description = "Script Debugger lets you debug your UnrealScript for Legendary Edition games. Set breakpoints, step through code, and inspect and change the values of local and instance variables"
        });
        set.Add(new Tool
        {
            name = "AFC Compactor",
            Abbreviation = "afc",
            type = typeof(AFCCompactorWindow),
            icon = Application.Current.FindResource("iconAFCCompactor") as ImageSource,
            open = () =>
            {
                (new AFCCompactorWindow()).Show();
            },
            tags = ["utility", "deployment", "audio",],
            category = "Audio Tools",
            category2 = "Utilities",
            description = "AFC Compactor can compact your ME2 or ME3 Audio File Cache (AFC) files by removing unreferenced chunks. It also can be used to reduce or remove AFC dependencies so users do not have to have DLC installed for certain audio to work.",
        });
        //            set.Add(new Tool
        //            {
        //                name = "ASI Manager",
        //                type = typeof(ASI.ASIManager),
        //                icon = Application.Current.FindResource("iconASIManager") as ImageSource,
        //                open = () =>
        //                {
        //                    (new ASI.ASIManager()).Show();
        //                },
        //                tags = new List<string> { "utility", "asi", "debug", "log" },
        //                category = "Debugging",
        //                description = "ASI Manager allows you to install and uninstall ASI mods for all three Mass Effect Trilogy games. ASI mods allow you to run native mods that allow you to do things such as kismet logging or function call monitoring."
        //            });
        set.Add(new Tool
        {
            name = "Audio Localizer",
            Abbreviation = "aud",
            type = typeof(Tools.AudioLocalizer.AudioLocalizerWindow),
            icon = Application.Current.FindResource("iconAudioLocalizer") as ImageSource,
            open = () =>
            {
                (new Tools.AudioLocalizer.AudioLocalizerWindow()).Show();
            },
            tags = ["utility", "localization", "LOC_INT", "translation"],
            category = "Audio Tools",
            category2 = "Utilities",
            description = "Audio Localizer allows you to copy the afc offsets and filenames from localized files to your mods LOC_INT files."
        });
        //            set.Add(new Tool
        //            {
        //                name = "Bik Movie Extractor",
        //                type = typeof(BIKExtract),
        //                icon = Application.Current.FindResource("iconBikExtractor") as ImageSource,
        //                open = () =>
        //                {
        //                    (new BIKExtract()).Show();
        //                },
        //                tags = new List<string> { "utility", "bik", "movie", "bink", "video", "tfc" },
        //                category = "Extractors + Repackers",
        //                description = "BIK Movie Extractor is a utility for extracting BIK videos from the ME3 Movies.tfc. This file contains small resolution videos played during missions, such as footage of Miranda in Sanctuary.",
        //            });
        set.Add(new Tool
        {
            name = "Coalesced Compiler",
            Abbreviation = "csdc",
            type = typeof(Tools.CoalescedCompiler.CoalescedCompilerWindow),
            icon = Application.Current.FindResource("iconCoalescedCompiler") as ImageSource,
            open = () =>
            {
                (new Tools.CoalescedCompiler.CoalescedCompilerWindow()).Show();
            },
            tags = ["utility", "coal", "ini", "bin"],
            category = "Extractors + Repackers",
            category2 = "Utilities",
            description = "Coalesced Compiler converts between XML and BIN formats for coalesced files. These are key game files that help control a large amount of content.",
        });
        set.Add(new Tool
        {
            name = "Coalesced Editor",
            Abbreviation = "csde",
            type = typeof(Tools.CoalescedEditor.CoalescedEditorWindow),
            icon = Application.Current.FindResource("iconCoalescedEditor") as ImageSource,
            open = () =>
            {
                (new Tools.CoalescedEditor.CoalescedEditorWindow()).Show();
            },
            tags = ["utility", "coal", "ini", "bin", "editor", "coalesced"],
            category = "Extractors + Repackers",
            category2 = "Utilities",
            description = "Coalesced Editor opens Coalesced.bin files directly for in-editor editing without extracting to XML. Supports ME3, LE1, LE2, and LE3 coalesced formats.",
        });
        set.Add(new Tool
        {
            name = "DLC Unpacker",
            Abbreviation = "dlc",
            type = typeof(Tools.DLCUnpacker.DLCUnpackerWindow),
            icon = Application.Current.FindResource("iconDLCUnpacker") as ImageSource,
            open = () =>
            {
                if (ME3Directory.DefaultGamePath != null)
                {
                    new Tools.DLCUnpacker.DLCUnpackerWindow().Show();
                }
                else
                {
                    MessageBox.Show("DLC Unpacker only works with Mass Effect 3.");
                }
            },
            tags = ["utility", "dlc", "sfar", "unpack", "extract"],
            category = "Extractors + Repackers",
            description = "DLC Unpacker allows you to extract Mass Effect 3 OT DLC SFAR files, allowing you to access their contents for modding. This unpacker is based on MEM code, which is very fast and is compatible with the ALOT texture mod.",
        });
        set.Add(new Tool
        {
            name = "Hex Converter",
            Abbreviation = "hexc",
            icon = Application.Current.FindResource("iconHexConverter") as ImageSource,
            open = () =>
            {
                if (File.Exists(AppDirectories.HexConverterPath))
                {
                    Process.Start(AppDirectories.HexConverterPath, $"--theme {Settings.Global_Theme}");
                }
                else
                {
                    new HexConverter.MainWindow().Show();
                }
            },
            tags = ["utility", "code", "endian", "convert", "integer", "float"],
            category = "Utilities",
            description = "Hex Converter is a utility that converts among floats, signed/unsigned integers, and hex code in big/little endian.",
        });
        set.Add(new Tool
        {
            name = "Interp Editor",
            Abbreviation = "intp",
            type = typeof(InterpEditorWindow),
            icon = Application.Current.FindResource("iconInterpEditor") as ImageSource,
            open = () =>
            {
                (new InterpEditorWindow()).Show();
            },
            tags = ["utility", "dialogue", "matinee", "cutscene", "animcutscene", "interpdata"],
            category = "Cinematic Tools",
            description = "Interp Editor is a simplified version of UDK’s Matinee Editor. It loads interpdata objects and displays their children as tracks on a timeline, allowing the user to visualize the game content associated with a specific scene."
        });
#if DEBUG
        set.Add(new Tool
        {
            name = "LEX Custom Files Manager",
            Abbreviation = "lex",
            type = typeof(Tools.CustomFilesManager.CustomFilesManagerWindow),
            icon = Application.Current.FindResource("iconLexCustomFileManager") as ImageSource,
            open = () =>
            {
                (new Tools.CustomFilesManager.CustomFilesManagerWindow()).Show();
            },
            tags = ["utility", "startup", "import", "custom", "file", "class", "kismet"],
            category = "Utilities",
            description = "The LEX Custom Files Manager allows you to define custom files for use with the toolset, including specifying mod startup files that can be imported from and files to inventory the classes of on toolset boot."
        });
#endif
        set.Add(new Tool
        {
            name = "Mesh Explorer",
            Abbreviation = "msh",
            type = typeof(MeshplorerWindow),
            icon = Application.Current.FindResource("iconMeshplorer") as ImageSource,
            open = () =>
            {
                (new MeshplorerWindow()).Show();
            },
            tags = ["developer", "mesh", "meshplorer"],
            category = "Meshes + Textures",
            description = "Mesh Explorer loads and displays all meshes within a file. The tool skins most meshes with its associated texture. This tool works with all three games."
        });
        set.Add(new Tool
        {
            name = "Material Editor",
            Abbreviation = "mat",
            type = typeof(Tools.MaterialEditor.MaterialEditorWindow),
            icon = Application.Current.FindResource("iconMaterialEditor") as ImageSource,
            open = () =>
            {
                (new Tools.MaterialEditor.MaterialEditorWindow()).Show();
            },
            tags = ["developer", "material", "shader", "graph", "expression", "decal", "le1", "le2", "le3", "lmp"],
            category = "Meshes + Textures",
            description = "Material Editor lists the materials in a Legendary Edition package and edits their expression graphs, with a live preview. It compiles the edited material's shaders into the package.",
        });
        set.Add(new Tool
        {
            name = "VFX Creator",
            Abbreviation = "vfx",
            type = typeof(Tools.VfxCreator.UI.VfxCreatorWindow),
            icon = Application.Current.FindResource("iconMaterialEditor") as ImageSource,
            open = () =>
            {
                (new Tools.VfxCreator.UI.VfxCreatorWindow()).Show();
            },
            tags = ["developer", "vfx", "particle", "particlesystem", "emitter", "fx", "procedural", "texture", "flipbook"],
            category = "Meshes + Textures",
            description = "VFX Creator builds custom game-compatible particle systems from scratch or 80+ environmental presets with a real-time 3D preview, procedural texture & flipbook generator, timeline, and curve editor.",
        });
        set.Add(new Tool
        {
            name = "Animation Importer/Exporter",
            Abbreviation = "ani",
            type = typeof(AnimationImporterExporterWindow),
            icon = Application.Current.FindResource("iconAnimationImporter") as ImageSource,
            open = () =>
            {
                (new AnimationImporterExporterWindow()).Show();
            },
            tags = ["developer", "animation", "psa", "animset", "animsequence"],
            category = "Extractors + Repackers",
            description = "Import and Export AnimSequences from/to PSA and UDK"
        });
        set.Add(new Tool
        {
            name = "TLK Editor",
            Abbreviation = "tlke",
            type = typeof(TLKEditorExportLoader),
            icon = Application.Current.FindResource("iconTLKEditor") as ImageSource,
            open = () =>
            {
                var elhw = new ExportLoaderHostedWindow(new TLKEditorExportLoader())
                {
                    Title = ""
                };
                elhw.Show();
            },
            tags = ["utility", "dialogue", "subtitle", "text", "string"],
            category = "Core Editors",
            category2 = "Utilities",
            description = "TLK Editor is an editor for localized text, located in TLK files. These files are embedded in package files in Mass Effect 1 and stored externally in Mass Effect 2 and 3.",
        });
        set.Add(new Tool
        {
            name = "Package Dumper",
            Abbreviation = "dmp",
            type = typeof(Tools.PackageDumper.PackageDumperWindow),
            icon = Application.Current.FindResource("iconPackageDumper") as ImageSource,
            open = () =>
            {
                (new Tools.PackageDumper.PackageDumperWindow()).Show();
            },
            tags = ["utility", "package", "pcc", "text", "dump"],
            category = "Utilities",
            category2 = "Extractors + Repackers",
            description = "Package Dumper is a utility for dumping package information to files that can be searched with tools like GrepWin. Names, Imports, Exports, Properties and more are dumped."
        });
        set.Add(new Tool
        {
            name = "Dialogue Dumper",
            Abbreviation = "dmp",
            type = typeof(Tools.DialogueDumper.DialogueDumperWindow),
            icon = Application.Current.FindResource("iconDialogueDumper") as ImageSource,
            open = () =>
            {
                (new Tools.DialogueDumper.DialogueDumperWindow()).Show();
            },
            tags = ["utility", "convo", "dialogue", "text", "dump"],
            category = "Utilities",
            category2 = "Extractors + Repackers",
            description = "Dialogue Dumper is a utility for dumping conversation strings from games into an excel file. It shows the actor that spoke the line and which file the line is taken from. It also produces a table of who owns which conversation, for those that the owner is anonymous."
        });
        set.Add(new Tool
        {
            name = "Asset Database",
            Abbreviation = "adb",
            type = typeof(AssetDatabaseWindow),
            icon = Application.Current.FindResource("iconAssetDatabase") as ImageSource,
            open = () =>
            {
                (new AssetDatabaseWindow()).Show();
            },
            tags = ["utility", "mesh", "material", "class", "animation"],
            category = "Utilities",
            description = "Scans games and creates a database of classes, animations, materials, textures, particles and meshes. Individual assets can be opened directly from the interface with tools for editing."
        });
        set.Add(new Tool
        {
            name = "TFC Compactor",
            Abbreviation = "tfc",
            type = typeof(TFCCompactorWindow),
            icon = Application.Current.FindResource("iconTFCCompactor") as ImageSource,
            open = () =>
            {
                (new TFCCompactorWindow()).Show();
            },
            tags = ["utility", "deployment", "textures", "compression"],
            category = "Meshes + Textures",
            category2 = "Utilities",
            description = "TFC Compactor can compact your DLC mod TFC file by effectively removing unreferenced chunks and compressing the referenced textures. It can also reduce or remove TFC dependencies so users do not have to have DLC installed for certain textures to work.",
        });
        set.Add(new Tool
        {
            name = "TFC Editor",
            Abbreviation = "tfe",
            type = typeof(TFCEditorWindow),
            icon = Application.Current.FindResource("iconTFCEditor") as ImageSource,
            open = () =>
            {
                (new TFCEditorWindow()).Show();
            },
            tags = ["utility", "tfc", "textures", "extract", "clean", "compact"],
            category = "Meshes + Textures",
            category2 = "Utilities",
            description = "TFC Editor lets you inspect and preview textures stored inside a .tfc file, extract textures individually or in batch, and clean or compact unused TFC data by scanning your live DLC folder and any additional patch folders.",
        });
        #endregion

        #region Core Tools
        set.Add(new Tool
        {
            name = "Conditionals Editor",
            Abbreviation = "cnd",
            type = typeof(ConditionalsEditorWindow),
            icon = Application.Current.FindResource("iconConditionalsEditor") as ImageSource,
            open = () =>
            {
                (new ConditionalsEditorWindow()).Show();
            },
            tags = ["developer", "conditional", "plot", "boolean", "flag", "int", "integer", "cnd", "plotmanager", "le1", "le2", "le3"],
            category = "Core Editors",
            description = "Conditionals Editor is used to create and edit ME3/LE3 .cnd files as well as LE1/LE2 BioAutoConditionals inside PlotManager.pcc and DLC Startup packages.",
        });
        set.Add(new Tool
        {
            name = "Dialogue Editor",
            Abbreviation = "dlg",
            type = typeof(DialogueEditor.DialogueEditorWindow),
            icon = Application.Current.FindResource("iconDialogueEditor") as ImageSource,
            open = () =>
            {
                (new DialogueEditor.DialogueEditorWindow()).Show();
            },
            tags = ["developer", "me1", "me2", "me3", "cutscene"],
            category = "Core Editors",
            category2 = "Cinematic Tools",
            description = "Dialogue Editor is a visual tool used to edit in-game conversations for all games.",
        });
        set.Add(new Tool
        {
            name = "FaceFX Editor",
            Abbreviation = "ffx",
            type = typeof(FaceFXEditorWindow),
            icon = Application.Current.FindResource("iconFaceFXEditor") as ImageSource,
            open = () =>
            {
                (new FaceFXEditorWindow()).Show();
            },
            tags = ["developer", "fxa", "facefx", "lipsync", "fxe", "bones", "animation", "me3", "me3"],
            category = "Cinematic Tools",
            category2 = "Core Editors",
            description = "FaceFX Editor is the toolset’s highly-simplified version of FaceFX Studio. With this tool modders can edit FaceFX AnimSets (FXEs) for all three games.",
        });
        set.Add(new Tool
        {
            name = "Mount Editor",
            Abbreviation = "mnt",
            type = typeof(MountEditorWindow),
            icon = Application.Current.FindResource("iconMountEditor") as ImageSource,
            open = () =>
            {
                new MountEditorWindow().Show();
            },
            tags = ["developer", "mount", "dlc", "me2", "me3"],
            category = "Utilities",
            category2 = "Core Editors",
            description = "Mount Editor allows you to create or modify mount.dlc files, which are used in DLC for Mass Effect 2 and Mass Effect 3."
        });
        set.Add(new Tool
        {
            name = "TLK Manager",
            Abbreviation = "tlkm",
            type = typeof(TLKManagerWPF),
            icon = Application.Current.FindResource("iconTLKManager") as ImageSource,
            open = () =>
            {
                new TLKManagerWPF().Show();
            },
            tags = ["developer", "dialogue", "subtitle", "text", "string", "localize", "language"],
            category = "Core Editors",
            category2 = "Utilities",
            description = "TLK Manager manages loaded TLK files that are used to display string data in editor tools. You can also use it to extract and recompile TLK files."
        });
        set.Add(new Tool
        {
            name = "Package Editor",
            Abbreviation = "pkg",
            type = typeof(PackageEditorWindow),
            icon = Application.Current.FindResource("iconPackageEditor") as ImageSource,
            open = () =>
            {
                new PackageEditorWindow().Show();
            },
            tags = ["user", "developer", "pcc", "cloning", "import", "export", "sfm", "upk", ".u", "me2", "me1", "me3", "name"],
            category = "Core Editors",
            description = "Package Editor is Legendary Explorer's general purpose editing tool for Unreal package files in all games. " +
                          "Edit files in a single window with easy access to external tools such as Curve Editor and Sound Explorer."
        });
        set.Add(new Tool
        {
            name = "Pathfinding Editor",
            Abbreviation = "pth",
            type = typeof(PathfindingEditorWindow),
            icon = Application.Current.FindResource("iconPathfindingEditor") as ImageSource,
            open = () =>
            {
                (new PathfindingEditorWindow()).Show();
            },
            tags = ["user", "developer", "path", "ai", "combat", "spline", "spawn", "map", "path", "node", "cover", "level"],
            category = "Core Editors",
            description = "Pathfinding Editor allows you to modify pathing nodes so squadmates and enemies can move around a map. You can also edit placement of several different types of level objects such as StaticMeshes, Splines, CoverSlots, and more.",
        });
        set.Add(new Tool
        {
            name = "Plot Editor",
            Abbreviation = "plt",
            type = typeof(Tools.PlotEditor.PlotEditorWindow),
            icon = Application.Current.FindResource("iconPlotEditor") as ImageSource,
            open = () =>
            {
                var plotEd = new Tools.PlotEditor.PlotEditorWindow();
                plotEd.Show();
            },
            tags = ["developer", "codex", "state transition", "quest", "natives"],
            category = "Core Editors",
            description = "Plot Editor is used to examine, edit, and search plot maps in all 3 games for quests, state events, and codex entries."
        });
        set.Add(new Tool
        {
            name = "Plot Database",
            Abbreviation = "pdb",
            type = typeof(PlotManagerWindow),
            icon = Application.Current.FindResource("iconPlotDatabase") as ImageSource,
            open = () =>
            {
                var plotMan = new PlotManagerWindow();
                plotMan.Show();
            },
            tags = ["developer", "codex", "state transition", "quest", "plots", "database", "conditional"],
            category = "Core Editors",
            description = "Plot Database is used to view and create databases of plot elements from all three games. This tool is for reference only, and affects nothing in game."
        });
        set.Add(new Tool
        {
            name = "Sequence Editor",
            Abbreviation = "seq",
            type = typeof(SequenceEditorWPF),
            icon = Application.Current.FindResource("iconSequenceEditor") as ImageSource,
            open = () =>
            {
                (new SequenceEditorWPF()).Show();
            },
            tags = ["user", "developer", "kismet", "me1", "me2", "me3"],
            category = "Core Editors",
            description = "Sequence Editor is the toolset’s version of UDK’s UnrealKismet. With this cross-game tool, users can edit and create new sequences that control gameflow within and across levels.",
        });
        set.Add(new Tool
        {
            name = "Texture Studio",
            Abbreviation = "tex",
            type = typeof(Tools.TextureStudio.TextureStudioWindow),
            icon = Application.Current.FindResource("iconTextureStudio") as ImageSource,
            open = () =>
            {
                (new Tools.TextureStudio.TextureStudioWindow()).Show();
            },
            tags = ["texture", "developer", "studio", "graphics"],
            category = "Meshes + Textures",
            description = "THIS TOOL IS NOT COMPLETE AND MAY BREAK MODS. Texture Studio is a tool designed for texture editing files in a directory of files, such as a DLC mod. It is not the same as other tools such as Mass Effect Modder, which is a game wide replacement tool.",
        });
        set.Add(new Tool
        {
            name = "Sound Explorer",
            Abbreviation = "snd",
            type = typeof(SoundplorerWPF),
            icon = Application.Current.FindResource("iconSoundplorer") as ImageSource,
            open = () =>
            {
                (new SoundplorerWPF()).Show();
            },
            tags = ["user", "developer", "audio", "dialogue", "music", "wav", "ogg", "sound", "afc", "wwise", "bank", "soundplorer"],
            category = "Audio Tools",
            description = "Extract and play audio from all 3 games, and replace audio directly in Mass Effect 3 and Mass Effect 2 LE.",
        });
        set.Add(new Tool
        {
            name = "Wwise Bank Editor",
            Abbreviation = "wse",
            type = typeof(WwiseEditorWindow),
            icon = Application.Current.FindResource("iconWwiseGraphEditor") as ImageSource,
            open = () =>
            {
                (new WwiseEditorWindow()).Show();
            },
            tags = ["developer", "audio", "music", "sound", "wwise", "bank", "hirc", "graph"],
            category = "Audio Tools",
            description = "Full-featured LE2 and LE3 WwiseBank authoring tool. Browse and edit Wwise HIRC hierarchies (Events, Actions, Sounds, Containers, Interactive Music, Buses, Attenuations, States), wire relationships in an interactive node graph, import WAV audio natively, and sync paired WwiseEvent/WwiseStream exports."
        });
        set.Add(new Tool
        {
            name = "Level Editor",
            Abbreviation = "lvl",
            type = typeof(LevelEditor),
            icon = Application.Current.FindResource("iconLevelEditor") as ImageSource,
            open = () =>
            {
                (new LevelEditor()).Show();
            },
            tags = ["user", "developer", "me1", "me2", "me3"],
            category = "Core Editors",
            description = "Level Editor can display and edit Legendary Edition level files.",
        });
        set.Add(new Tool
        {
            name = "Lightmass Baker",
            Abbreviation = "lmb",
            type = typeof(Tools.LightmassBaker.LightmassBakerWindow),
            icon = Application.Current.FindResource("iconLightmassBaker") as ImageSource,
            open = () =>
            {
                (new Tools.LightmassBaker.LightmassBakerWindow()).Show();
            },
            tags = ["user", "developer", "me1", "me2", "me3", "lightmap", "lighting", "lightmass", "bake", "shadow"],
            category = "Meshes + Textures",
            description = "Lightmass Baker rebuilds static lighting for LE1, LE2 and LE3, preserving existing lightmap types and supporting shadow-only meshes. Requires UDK-2015-02.",
        });
        set.Add(new Tool
        {
            name = "SFXGalaxy Editor (LE2/LE3)",
            Abbreviation = "gme",
            type = typeof(SFXGalaxyEditorWindow),
            icon = Application.Current.FindResource("iconSFXGalaxyEditor") as ImageSource,
            open = () =>
            {
                (new SFXGalaxyEditorWindow()).Show();
            },
            tags = ["user", "developer", "galaxy", "map", "cluster", "system", "planet", "star", "relay", "le1", "le2", "le3"],
            category = "Core Editors",
            description = "Launch the dedicated LE1 Galaxy Map Editor, or edit the LE2/LE3 SFXGalaxy hierarchy, object properties, positions, planet orbits, and cluster relay connections.",
        });
        #endregion

        items = set;

        Settings.StaticPropertyChanged -= Settings_StaticPropertyChanged;
        Settings.StaticPropertyChanged += Settings_StaticPropertyChanged;
        LoadTaskbarPins(includeLegacyFavorites: true);
    }

    private static void ThemeManager_OnThemeChanged(object sender, bool isDarkMode) =>
        ApplyLE1GalaxyMapEditorTheme();

    private static void LE1GalaxyMapEditor_OnWindowCloseCancelled(object sender, EventArgs eventArgs) =>
        MainWindow.LEXMainWindow.IsAllowedToClose = false;

    public static void OpenLE1GalaxyMapEditor()
    {
        ApplyLE1GalaxyMapEditorTheme();
        global::LE1GalaxyMapEditor.LE1GalaxyMapEditorLauncher.CreateWindow().Show();
    }

    private static void ApplyLE1GalaxyMapEditorTheme()
    {
        global::LE1GalaxyMapEditor.Theming.EditorMessageBox.ShowHandler = SharedUI.ThemedMessageBox.Show;
        var theme = ThemeManager.CurrentTheme switch
        {
            AppTheme.Light => global::LE1GalaxyMapEditor.Theming.EditorTheme.Light,
            AppTheme.Dark => global::LE1GalaxyMapEditor.Theming.EditorTheme.Dark,
            _ => global::LE1GalaxyMapEditor.Theming.EditorTheme.ModernDark
        };
        global::LE1GalaxyMapEditor.Theming.EditorThemeManager.ApplyTheme(theme);
    }

    private static void Settings_StaticPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (synchronizingTaskbarPins) return;
        bool favoritesChanged = e.PropertyName == nameof(Settings.MainWindow_Favorites);
        if (!favoritesChanged && e.PropertyName != nameof(Settings.MainWindow_TaskbarPins)) return;
        string names = (favoritesChanged ? Settings.MainWindow_Favorites : Settings.MainWindow_TaskbarPins) ?? string.Empty;
        synchronizingTaskbarPins = true;
        try
        {
            // Presets and settings reloads must also see one favorites list.
            if (favoritesChanged) Settings.MainWindow_TaskbarPins = names;
            else Settings.MainWindow_Favorites = names;
        }
        finally
        {
            synchronizingTaskbarPins = false;
        }
        LoadTaskbarPins(names);
    }

    private static void LoadTaskbarPins(string savedNames = null, bool includeLegacyFavorites = false)
    {
        if (items == null) return;

        synchronizingTaskbarPins = true;
        try
        {
            taskbarPins.Clear();
            foreach (var tool in items)
            {
                tool.IsPinnedToTaskbar = false;
            }

            var toolsByName = items.Where(tool => tool.open != null)
                .ToDictionary(tool => tool.name, StringComparer.Ordinal);
            // Existing taskbar order wins; append legacy favorites once at startup.
            IEnumerable<string> names = (savedNames ?? Settings.MainWindow_TaskbarPins ?? string.Empty).Split(';');
            if (includeLegacyFavorites)
            {
                var oldFavorites = (Settings.MainWindow_Favorites ?? string.Empty).Split(';').ToHashSet(StringComparer.Ordinal);
                names = names.Concat(items.Where(tool => oldFavorites.Contains(tool.name))
                    .OrderBy(tool => tool.DisplayName, StringComparer.CurrentCultureIgnoreCase).Select(tool => tool.name));
            }
            foreach (string name in names)
            {
                if (toolsByName.TryGetValue(name, out var tool) && !tool.IsPinnedToTaskbar)
                {
                    tool.IsPinnedToTaskbar = true;
                    taskbarPins.Add(tool);
                }
            }
        }
        finally
        {
            synchronizingTaskbarPins = false;
        }

        TaskbarPinsChanged?.Invoke(null, EventArgs.Empty);
        FavoritesChanged?.Invoke(null, EventArgs.Empty);
    }

    internal static void SaveTaskbarPins(Tool changedTool)
    {
        if (items == null || synchronizingTaskbarPins || !items.Contains(changedTool)) return;

        synchronizingTaskbarPins = true;
        try
        {
            taskbarPins.RemoveAll(tool => !tool.IsPinnedToTaskbar || tool.open == null);
            if (changedTool.IsPinnedToTaskbar && changedTool.open != null && !taskbarPins.Contains(changedTool))
            {
                taskbarPins.Add(changedTool);
            }
            SaveFavoriteSettings();
        }
        finally
        {
            synchronizingTaskbarPins = false;
        }

        TaskbarPinsChanged?.Invoke(null, EventArgs.Empty);
        FavoritesChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Moves a pinned tool to a gap in the current list, from zero through Count.
    /// The gap is measured before removing the tool being moved.
    /// </summary>
    public static bool MovePinnedTool(Tool tool, int insertionIndex)
    {
        if (tool == null || items == null || synchronizingTaskbarPins || !items.Contains(tool)
            || !tool.IsPinnedToTaskbar || tool.open == null) return false;

        int sourceIndex = taskbarPins.IndexOf(tool);
        if (sourceIndex < 0) return false;

        int destinationIndex = Math.Clamp(insertionIndex > sourceIndex ? insertionIndex - 1 : insertionIndex,
            0, taskbarPins.Count - 1);
        if (destinationIndex == sourceIndex) return false;

        synchronizingTaskbarPins = true;
        try
        {
            taskbarPins.RemoveAt(sourceIndex);
            taskbarPins.Insert(destinationIndex, tool);
            SaveFavoriteSettings();
        }
        finally
        {
            synchronizingTaskbarPins = false;
        }

        TaskbarPinsChanged?.Invoke(null, EventArgs.Empty);
        return true;
    }

    private static void SaveFavoriteSettings()
    {
        string names = string.Join(';', taskbarPins.Select(tool => tool.name));
        // Keep the old setting compatible so removed favorites cannot return on restart.
        Settings.MainWindow_TaskbarPins = names;
        Settings.MainWindow_Favorites = names;
    }
}
