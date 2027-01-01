using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LE1GalaxyMapEditor.Theming;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.WwiseEditor;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinFormsDialogResult = System.Windows.Forms.DialogResult;
using WinFormsMessageBoxButtons = System.Windows.Forms.MessageBoxButtons;
using WinFormsMessageBoxDefaultButton = System.Windows.Forms.MessageBoxDefaultButton;
using WinFormsMessageBoxIcon = System.Windows.Forms.MessageBoxIcon;
using WinFormsMessageBoxOptions = System.Windows.Forms.MessageBoxOptions;

namespace LegendaryExplorer.Tests.SharedUI;

[TestClass]
public class ThemedMessageBoxTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    private static readonly OpCode[] SingleByteOpCodes = new OpCode[256];
    private static readonly OpCode[] MultiByteOpCodes = new OpCode[256];

    static ThemedMessageBoxTests()
    {
        foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode opCode) continue;
            ushort value = unchecked((ushort)opCode.Value);
            if (value < 0x100)
            {
                SingleByteOpCodes[value] = opCode;
            }
            else if ((value & 0xFF00) == 0xFE00)
            {
                MultiByteOpCodes[value & 0xFF] = opCode;
            }
        }
    }

    [TestMethod]
    public void CompiledAssembliesInterceptAllNativeMessageBoxShowCalls()
    {
        Assembly lexAssembly = typeof(ThemedMessageBox).Assembly;
        Assembly galaxyMapAssembly = typeof(EditorMessageBox).Assembly;

        Type lexInterceptors = lexAssembly.GetType("LegendaryExplorer.Generated.MessageBoxInterceptors");
        Assert.IsNotNull(lexInterceptors,
            "LegendaryExplorer.dll must contain the generated MessageBoxInterceptors class.");

        Type galaxyInterceptors = galaxyMapAssembly.GetType("LegendaryExplorer.Generated.MessageBoxInterceptors");
        Assert.IsNotNull(galaxyInterceptors,
            "LE1GalaxyMapEditor.dll must contain the generated MessageBoxInterceptors class.");

        List<string> lexDirectCallers = FindDirectNativeMessageBoxCallers(lexAssembly)
            .Where(caller => !caller.StartsWith("LegendaryExplorer.SharedUI.ThemedMessageBox.", StringComparison.Ordinal))
            .ToList();
        Assert.AreEqual(0, lexDirectCallers.Count,
            $"Found unintercepted native MessageBox.Show calls in LegendaryExplorer.dll:{Environment.NewLine}{string.Join(Environment.NewLine, lexDirectCallers)}");

        List<string> galaxyDirectCallers = FindDirectNativeMessageBoxCallers(galaxyMapAssembly);
        Assert.AreEqual(0, galaxyDirectCallers.Count,
            $"Found unintercepted native MessageBox.Show calls in LE1GalaxyMapEditor.dll:{Environment.NewLine}{string.Join(Environment.NewLine, galaxyDirectCallers)}");
    }

    [STATestMethod]
    public void WwiseEditorMessageBoxCallsRouteToThemedMessageBox()
    {
        string capturedCaption = null;
        string capturedMessage = null;
        MessageBoxButton capturedButton = default;
        MessageBoxImage capturedImage = default;
        MessageBoxResult capturedDefault = default;

        ThemedMessageBox.TestShowHook = (_, text, caption, button, icon, defaultResult, _) =>
        {
            capturedMessage = text;
            capturedCaption = caption;
            capturedButton = button;
            capturedImage = icon;
            capturedDefault = defaultResult;
            return MessageBoxResult.Cancel;
        };

        try
        {
            var window = new WwiseEditorWindow(new WwiseBankEditorState());
            using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("TestWwisePrompt.pcc", MEGame.LE3);
            MessageBoxResult result = window.PromptForPackageSave(pkg);

            Assert.AreEqual(MessageBoxResult.Cancel, result);
            Assert.AreEqual("Unsaved Package Changes", capturedCaption);
            Assert.IsNotNull(capturedMessage);
            StringAssert.Contains(capturedMessage, "TestWwisePrompt.pcc");
            Assert.AreEqual(MessageBoxButton.YesNoCancel, capturedButton);
            Assert.AreEqual(MessageBoxImage.Warning, capturedImage);
            Assert.AreEqual(MessageBoxResult.Cancel, capturedDefault);
        }
        finally
        {
            ThemedMessageBox.TestShowHook = null;
        }
    }

    [STATestMethod]
    public void ThemedMessageBoxFollowsDarkAndModernDarkThemes()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(App).Assembly);

        bool previousSuppress = CustomWindowChrome.SuppressAutomaticWindowChrome;
        CustomWindowChrome.SuppressAutomaticWindowChrome = true;
        try
        {
            foreach ((string themeFile, Color expectedBg, Color expectedFg, Color expectedBarBg) in new[]
                     {
                         ("DarkTheme.xaml", Color.FromRgb(0x2D, 0x2D, 0x30), Color.FromRgb(0xE0, 0xE0, 0xE0), Color.FromRgb(0x3E, 0x3E, 0x42)),
                         ("ModernDarkTheme.xaml", Color.FromRgb(0x10, 0x1A, 0x25), Color.FromRgb(0xE8, 0xF0, 0xF5), Color.FromRgb(0x20, 0x35, 0x47))
                     })
            {
                var theme = (ResourceDictionary)Application.LoadComponent(
                    new Uri($"/LegendaryExplorer;component/{themeFile}", UriKind.Relative));

                Window dialog = ThemedMessageBox.BuildDialogWindow(
                    owner: null,
                    messageBoxText: "Dark theme test message",
                    caption: "Theme Test",
                    icon: MessageBoxImage.Warning,
                    specs: [new(MessageBoxResult.Yes, "_Yes"), new(MessageBoxResult.No, "_No")],
                    defaultResult: MessageBoxResult.Yes,
                    dismissResult: MessageBoxResult.No,
                    rightToLeft: true,
                    rightAlign: true,
                    onResultSelected: _ => { });
                dialog.Resources.MergedDictionaries.Add(theme);

                Assert.AreEqual(expectedBg, ((SolidColorBrush)dialog.Background).Color, $"{themeFile} dialog background");
                Assert.AreEqual(expectedFg, ((SolidColorBrush)dialog.Foreground).Color, $"{themeFile} dialog foreground");
                Assert.AreEqual(FlowDirection.RightToLeft, dialog.FlowDirection);

                var root = (DockPanel)dialog.Content;
                var buttonBar = root.Children.OfType<Border>().Single();
                Assert.AreEqual(expectedBarBg, ((SolidColorBrush)buttonBar.Background).Color, $"{themeFile} button bar background");

                var body = root.Children.OfType<DockPanel>().Single();
                var textBlock = body.Children.OfType<TextBlock>().Single();
                Assert.AreEqual(expectedFg, ((SolidColorBrush)textBlock.Foreground).Color, $"{themeFile} text foreground");
                Assert.AreEqual(TextAlignment.Right, textBlock.TextAlignment);
            }
        }
        finally
        {
            CustomWindowChrome.SuppressAutomaticWindowChrome = previousSuppress;
        }
    }

    [TestMethod]
    public void WinFormsMessageBoxAdapterRoutesThroughThemedMessageBox()
    {
        string capturedText = null;
        string capturedCaption = null;
        WinFormsMessageBoxButtons capturedButtons = default;
        WinFormsMessageBoxIcon capturedIcon = default;
        WinFormsMessageBoxDefaultButton capturedDefault = default;
        WinFormsMessageBoxOptions capturedOptions = default;

        ThemedMessageBox.TestShowWinFormsHook = (_, text, caption, buttons, icon, defaultButton, options) =>
        {
            capturedText = text;
            capturedCaption = caption;
            capturedButtons = buttons;
            capturedIcon = icon;
            capturedDefault = defaultButton;
            capturedOptions = options;
            return WinFormsDialogResult.Retry;
        };

        try
        {
            WinFormsDialogResult result = ThemedMessageBox.ShowWinForms(
                owner: null,
                text: "Retry operation?",
                caption: "WinForms Test",
                buttons: WinFormsMessageBoxButtons.AbortRetryIgnore,
                icon: WinFormsMessageBoxIcon.Exclamation,
                defaultButton: WinFormsMessageBoxDefaultButton.Button2,
                options: WinFormsMessageBoxOptions.RightAlign);

            Assert.AreEqual(WinFormsDialogResult.Retry, result);
            Assert.AreEqual("Retry operation?", capturedText);
            Assert.AreEqual("WinForms Test", capturedCaption);
            Assert.AreEqual(WinFormsMessageBoxButtons.AbortRetryIgnore, capturedButtons);
            Assert.AreEqual(WinFormsMessageBoxIcon.Exclamation, capturedIcon);
            Assert.AreEqual(WinFormsMessageBoxDefaultButton.Button2, capturedDefault);
            Assert.AreEqual(WinFormsMessageBoxOptions.RightAlign, capturedOptions);
        }
        finally
        {
            ThemedMessageBox.TestShowWinFormsHook = null;
        }
    }

    [TestMethod]
    public void EditorMessageBoxDelegatesToHostThemedMessageBox()
    {
        var previousHandler = EditorMessageBox.ShowHandler;
        string capturedCaption = null;
        ThemedMessageBox.TestShowHook = (_, _, caption, _, _, _, _) =>
        {
            capturedCaption = caption;
            return MessageBoxResult.OK;
        };
        EditorMessageBox.ShowHandler = ThemedMessageBox.Show;

        try
        {
            MessageBoxResult result = EditorMessageBox.Show(null, "Planet error", "Planet Designer", MessageBoxButton.OK, MessageBoxImage.Information);
            Assert.AreEqual(MessageBoxResult.OK, result);
            Assert.AreEqual("Planet Designer", capturedCaption);
        }
        finally
        {
            EditorMessageBox.ShowHandler = previousHandler;
            ThemedMessageBox.TestShowHook = null;
        }
    }

    private static List<string> FindDirectNativeMessageBoxCallers(Assembly assembly)
    {
        var callers = new List<string>();
        const BindingFlags allMethods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t != null).ToArray();
        }

        foreach (Type type in types)
        {
            foreach (MethodBase method in type.GetMethods(allMethods).Cast<MethodBase>().Concat(type.GetConstructors(allMethods)))
            {
                MethodBody body;
                try
                {
                    body = method.GetMethodBody();
                }
                catch
                {
                    continue;
                }

                byte[] il = body?.GetILAsByteArray();
                if (il == null || il.Length == 0) continue;

                Type[] genericTypeArgs = type.IsGenericType ? type.GetGenericArguments() : Type.EmptyTypes;
                Type[] genericMethodArgs = method is MethodInfo mi && mi.IsGenericMethod ? mi.GetGenericArguments() : Type.EmptyTypes;

                foreach (int token in EnumerateCallTokens(il))
                {
                    MethodBase target;
                    try
                    {
                        target = method.Module.ResolveMethod(token, genericTypeArgs, genericMethodArgs);
                    }
                    catch
                    {
                        continue;
                    }

                    if (target?.Name == "Show"
                        && (target.DeclaringType == typeof(System.Windows.MessageBox)
                            || target.DeclaringType == typeof(System.Windows.Forms.MessageBox)))
                    {
                        callers.Add($"{type.FullName}.{method.Name} -> {target.DeclaringType.FullName}.Show");
                    }
                }
            }
        }

        return callers;
    }

    private static IEnumerable<int> EnumerateCallTokens(byte[] il)
    {
        int i = 0;
        while (i < il.Length)
        {
            byte code = il[i++];
            OpCode opCode;
            if (code == 0xFE)
            {
                if (i >= il.Length) yield break;
                opCode = MultiByteOpCodes[il[i++]];
            }
            else
            {
                opCode = SingleByteOpCodes[code];
            }

            switch (opCode.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    i += 1;
                    break;
                case OperandType.InlineVar:
                    i += 2;
                    break;
                case OperandType.InlineI:
                case OperandType.InlineBrTarget:
                case OperandType.InlineField:
                case OperandType.InlineSig:
                case OperandType.InlineString:
                case OperandType.InlineTok:
                case OperandType.InlineType:
                case OperandType.ShortInlineR:
                    i += 4;
                    break;
                case OperandType.InlineMethod:
                    if (i + 4 > il.Length) yield break;
                    int token = BitConverter.ToInt32(il, i);
                    i += 4;
                    yield return token;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    i += 8;
                    break;
                case OperandType.InlineSwitch:
                    if (i + 4 > il.Length) yield break;
                    int count = BitConverter.ToInt32(il, i);
                    i += 4 + (count * 4);
                    break;
                default:
                    yield break;
            }
        }
    }
}
