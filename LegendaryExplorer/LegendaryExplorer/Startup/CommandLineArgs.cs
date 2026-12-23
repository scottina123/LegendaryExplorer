using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.DialogueEditor;
using LegendaryExplorer.MainWindow.Development;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.CoalescedEditor;
using LegendaryExplorer.Tools.ConditionalsEditor;
using LegendaryExplorer.Tools.FaceFXEditor;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.MaterialEditor;
using LegendaryExplorer.Tools.Meshplorer;
using LegendaryExplorer.Tools.MountEditor;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.Tools.PathfindingEditor;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorer.Tools.Soundplorer;
using LegendaryExplorer.Tools.SFXGalaxyEditor;
using LegendaryExplorer.Tools.TFCEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Startup
{
    public static class CommandLineArgs
    {
        public const string RebuildAndLaunchOption = "--rebuild-and-launch";

        private const string PackageEditorTool = "Package Editor";
        private const string DialogueEditorTool = "Dialogue Editor";
        private const string SequenceEditorTool = "Sequence Editor";
        private const string LevelEditorTool = "Level Editor";
        private const string MeshplorerTool = "Meshplorer";

        public static bool IsRebuildAndLaunchRequest(string[] args) =>
            args != null && args.Any(a => string.Equals(a, RebuildAndLaunchOption, StringComparison.OrdinalIgnoreCase));

        // Documentation: 
        // https://github.com/dotnet/command-line-api
        public static RootCommand CreateCLIHandler()
        {
            var root = new RootCommand()
            {
                new Option<FileInfo>(["--open", "-o"], "A file you would like to open in the toolset"),
                new Option<string>(["--tool", "-t"], "The tool to open"),
                new Option<int>("--UIndex", "UIndex in the file to open"),
                new Option<bool>([RebuildAndLaunchOption], "Rebuild Legendary Explorer from source and launch the new build")
            };

            root.Handler = CommandHandler.Create<FileInfo, string, int, bool>(HandleCLIArgs);
            return root;
        }

        // Method parameters MUST match option names in the RootCommand
        private static void HandleCLIArgs(FileInfo open, string tool, int UIndex, bool rebuildAndLaunch)
        {
            if (rebuildAndLaunch)
            {
                DevelopmentService.Instance.TriggerRebuildAndLaunch();
                return;
            }

            var file = open;

            // Handle file opening
            if (file?.Exists ?? false)
            {
                switch(tool)
                {
                    case "PackageEditor":
                        OpenPackageEditorAsync(file.FullName, UIndex, StartPreopenPackage(file.FullName));
                        break;
                    case "SequenceEditor":
                        OpenTool<SequenceEditorWPF>((s) => s.LoadFileAndGoTo(file.FullName, UIndex));
                        break;
                    case "DialogueEditor":
                        OpenTool<DialogueEditorWindow>((s) => s.LoadFile(file.FullName, UIndex));
                        break;
                    case "LevelEditor":
                        OpenTool<LevelEditor>(async l => await l.LoadFileAsync(file.FullName));
                        break;
                    case "SFXGalaxyEditor":
                        OpenTool<SFXGalaxyEditorWindow>(editor => editor.LoadFile(file.FullName));
                        break;
                    case "SoundExplorer":
                    case "Soundplorer":
                        OpenTool<SoundplorerWPF>(s => s.LoadFile(file.FullName));
                        break;
                    case "MaterialEditor":
                        OpenTool<MaterialEditorWindow>(m => m.LoadFile(file.FullName));
                        break;
                    case "TFCEditor":
                        OpenTool<TFCEditorWindow>(t => t.LoadFile(file.FullName));
                        break;
                    default:
                        OpenFile(file.FullName, UIndex);
                        break;

                }
            }

            // Handle tool opening without a file
            else
            {
                // Tool must have a parameterless constructor for this to work
                switch (tool)
                {
                    case "PackageEditor":
                        OpenTool<PackageEditorWindow>();
                        break;
                    case "SequenceEditor":
                        OpenTool<SequenceEditorWPF>();
                        break;
                    case "SoundExplorer":
                    case "Soundplorer":
                        OpenTool<SoundplorerWPF>();
                        break;
                    case "DialogueEditor":
                        OpenTool<DialogueEditorWindow>();
                        break;
                    case "LevelEditor":
                        OpenTool<LevelEditor>();
                        break;
                    case "SFXGalaxyEditor":
                        OpenTool<SFXGalaxyEditorWindow>();
                        break;
                    case "PathfindingEditor":
                        OpenTool<PathfindingEditorWindow>();
                        break;
                    case "MeshExplorer":
                    case "Meshplorer":
                        OpenTool<MeshplorerWindow>();
                        break;
                    case "MaterialEditor":
                        OpenTool<MaterialEditorWindow>();
                        break;
                    case "FaceFXEditor":
                        OpenTool<FaceFXEditorWindow>();
                        break;
                    case "AssetDB":
                        (new AssetDatabaseWindow()).Show();
                        break;
                    case "TFCEditor":
                        OpenTool<TFCEditorWindow>();
                        break;
                }
            }
        }

        /// <summary>
        /// Opens a file in the tool appropriate for its extension. PCC files prompt the user to choose a tool.
        /// </summary>
        /// <returns>True if the file type is supported and was handed to a tool (or the tool chooser)</returns>
        public static bool OpenFile(string fileName, int uIndex = 0)
        {
            string extension = Path.GetExtension(fileName);
            switch (extension.ToLower())
            {
                case ".pcc":
                case ".sfm":
                case ".upk":
                case ".u":
                case ".udk":
                    OpenPackageFile(fileName, uIndex, extension);
                    return true;
                case ".tlk":
                    var elhw = new ExportLoaderHostedWindow(new TLKEditorExportLoader(), fileName)
                    {
                        Title = $"TLK Editor - {fileName}"
                    };
                    elhw.Show();
                    return true;
                case ".dlc":
                    var me = new MountEditorWindow();
                    me.Show();
                    me.LoadFile(fileName);
                    return true;
                case ".isb":
                case ".afc":
                    OpenTool<SoundplorerWPF>(s => s.LoadFile(fileName));
                    return true;
                case ".cnd":
                    var ce = new ConditionalsEditorWindow();
                    ce.Show();
                    ce.LoadFile(fileName);
                    return true;
                case ".tfc":
                    OpenTool<TFCEditorWindow>(t => t.LoadFile(fileName));
                    return true;
                case ".bin":
                    if (CoalescedEditorWindow.IsCoalescedBinFileName(fileName))
                    {
                        OpenTool<CoalescedEditorWindow>(w => w.LoadCoalescedFile(fileName));
                        return true;
                    }
                    return false;
            }
            return false;
        }

        /// <summary>
        /// Prompts the user to choose which tool should open a package file and opens it in the selected tool.
        /// </summary>
        public static void OpenPackageWithToolSelector(string fileName, int uIndex = 0, Window owner = null)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return;

            // Start reading and decompressing the package into MEPackageHandler's shared cache
            // while the user chooses a tool in OpenPccToolSelector.
            Task<IMEPackage> preopenTask = StartPreopenPackage(fileName);
            string selectedTool = OpenPccToolSelector.GetTool(fileName, owner);

            switch (selectedTool)
            {
                case PackageEditorTool:
                    OpenPackageEditorAsync(fileName, uIndex, preopenTask);
                    break;
                case DialogueEditorTool:
                    OpenTool<DialogueEditorWindow>((d) => d.LoadFile(fileName, uIndex));
                    DisposePreopenedPackageAsync(preopenTask);
                    break;
                case SequenceEditorTool:
                    OpenTool<SequenceEditorWPF>((s) => s.LoadFileAndGoTo(fileName, uIndex));
                    DisposePreopenedPackageAsync(preopenTask);
                    break;
                case LevelEditorTool:
                    OpenTool<LevelEditor>(l => _ = LoadLevelAndDisposePreopenAsync(l, fileName, preopenTask));
                    break;
                case MeshplorerTool:
                    OpenTool<MeshplorerWindow>((m) => m.LoadFile(fileName, uIndex));
                    DisposePreopenedPackageAsync(preopenTask);
                    break;
                default:
                    DisposePreopenedPackageAsync(preopenTask);
                    break;
            }
        }

        private static void OpenPackageFile(string fileName, int uIndex, string extension)
        {
            if (extension.Equals(".pcc", StringComparison.OrdinalIgnoreCase))
            {
                OpenPackageWithToolSelector(fileName, uIndex);
            }
            else
            {
                OpenPackageEditorAsync(fileName, uIndex, StartPreopenPackage(fileName));
            }
        }

        internal static Task<IMEPackage> StartPreopenPackage(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName) || !File.Exists(fileName))
            {
                return Task.FromResult<IMEPackage>(null);
            }

            return Task.Run(() =>
            {
                try
                {
                    return MEPackageHandler.OpenMEPackage(fileName);
                }
                catch
                {
                    return null;
                }
            });
        }

        internal static void DisposePreopenedPackageAsync(Task<IMEPackage> preopenTask)
        {
            if (preopenTask == null)
            {
                return;
            }

            if (preopenTask.IsCompleted)
            {
                if (preopenTask.IsCompletedSuccessfully)
                {
                    preopenTask.Result?.Dispose();
                }
                return;
            }

            _ = preopenTask.ContinueWith(static t =>
            {
                if (t.IsCompletedSuccessfully)
                {
                    t.Result?.Dispose();
                }
            }, TaskScheduler.Default);
        }

        private static async Task LoadLevelAndDisposePreopenAsync(LevelEditor levelEditor, string fileName, Task<IMEPackage> preopenTask)
        {
            try
            {
                await levelEditor.LoadFileAsync(fileName);
            }
            finally
            {
                DisposePreopenedPackageAsync(preopenTask);
            }
        }

        private static void OpenPackageEditorAsync(string fileName, int uIndex, Task<IMEPackage> preopenTask)
        {
            Cursor previousCursor = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.AppStarting;
            PackageEditorWindow editor;
            try
            {
                editor = new PackageEditorWindow();
                editor.IsBusy = true;
                editor.BusyText = $"Loading {Path.GetFileName(fileName)}";
                editor.Show();
                editor.Activate();
            }
            finally
            {
                Mouse.OverrideCursor = previousCursor;
            }

            if (preopenTask != null && preopenTask.IsCompleted)
            {
                IMEPackage preopened = preopenTask.IsCompletedSuccessfully ? preopenTask.Result : null;
                try
                {
                    if (preopened != null)
                    {
                        editor.LoadPackage(preopened, uIndex);
                    }
                    else
                    {
                        editor.LoadFile(fileName, uIndex);
                    }
                }
                finally
                {
                    preopened?.Dispose();
                }
                return;
            }

            _ = FinishPackageEditorLoadAsync(editor, fileName, uIndex, preopenTask);
        }

        private static async Task FinishPackageEditorLoadAsync(PackageEditorWindow editor, string fileName, int uIndex, Task<IMEPackage> preopenTask)
        {
            IMEPackage preopened = null;
            try
            {
                preopened = preopenTask != null ? await preopenTask : null;
                if (!editor.IsLoaded)
                {
                    return;
                }

                if (preopened != null)
                {
                    editor.LoadPackage(preopened, uIndex);
                }
                else
                {
                    editor.LoadFile(fileName, uIndex);
                }
            }
            finally
            {
                preopened?.Dispose();
            }
        }

        private static void OpenTool<T>(Action<T> toolAction = null)
            where T : System.Windows.Window, new()
        {
            Cursor previousCursor = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.AppStarting;
            try
            {
                var editor = new T();
                editor.Show();
                toolAction?.Invoke(editor);
                editor.Activate();
            }
            finally
            {
                Mouse.OverrideCursor = previousCursor;
            }
        }
    }
}
