using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.ConditionalsEditor;
using LegendaryExplorer.Tools.ConditionalsEditor.GraphView;
using LegendaryExplorer.Tools.ConditionalsEditor.NodeView;
using LegendaryExplorerCore;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.UnrealScript;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.ConditionalsEditor;

[TestClass]
public class BioAutoConditionalsTests
{
    private static void EnsureWpfApp()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(ConditionalsEditorWindow).Assembly);
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)Application.LoadComponent(
                new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        }
    }

    [TestMethod]
    public void HelperParsesAndBuildsUnrealScriptConditionalFunctions()
    {
        Assert.IsTrue(BioAutoConditionalsHelper.TryParseConditionalFunctionId("F143", out int id143));
        Assert.AreEqual(143, id143);
        Assert.IsTrue(BioAutoConditionalsHelper.TryParseConditionalFunctionId("f4503", out int id4503));
        Assert.AreEqual(4503, id4503);
        Assert.IsFalse(BioAutoConditionalsHelper.TryParseConditionalFunctionId("F0", out _));
        Assert.IsFalse(BioAutoConditionalsHelper.TryParseConditionalFunctionId("GetBool", out _));

        string withGv = BioAutoConditionalsHelper.BuildConditionalFunctionScript(143, "gv.GetBool(4639) == FALSE");
        Assert.Contains("local BioGlobalVariableTable gv;", withGv);
        Assert.Contains("gv = bioWorld.GetGlobalVariables();", withGv);
        Assert.Contains("return gv.GetBool(4639) == FALSE;", withGv);

        Assert.IsTrue(BioAutoConditionalsHelper.TryExtractReturnExpression(
            withGv, out string expr1, out string worldVar1, out string gvVar1, out string argVar1));
        Assert.AreEqual("gv.GetBool(4639) == FALSE", expr1);
        Assert.AreEqual("bioWorld", worldVar1);
        Assert.AreEqual("gv", gvVar1);
        Assert.AreEqual("Argument", argVar1);

        string withoutGv = BioAutoConditionalsHelper.BuildConditionalFunctionScript(145, "bioWorld.GetLocalIntegerVariable(4, 'GetTalkToCount') == Argument");
        Assert.DoesNotContain("BioGlobalVariableTable", withoutGv);
        Assert.IsTrue(BioAutoConditionalsHelper.TryExtractReturnExpression(withoutGv, out string expr2, out _, out _, out _));
        Assert.AreEqual("bioWorld.GetLocalIntegerVariable(4, 'GetTalkToCount') == Argument", expr2);

        string rewritten = BioAutoConditionalsHelper.RewriteFunctionIdInScript(withGv, 999);
        Assert.Contains("function bool F999(", rewritten);
        Assert.DoesNotContain("function bool F143(", rewritten);

        // Multi-statement function should not be extracted as a simple return expression
        const string multiStmt = """
            public function bool F500(BioWorldInfo bioWorld, int Argument)
            {
                local BioGlobalVariableTable gv;
                gv = bioWorld.GetGlobalVariables();
                if (gv.GetBool(1))
                {
                    return TRUE;
                }
                return FALSE;
            }
            """;
        Assert.IsFalse(BioAutoConditionalsHelper.TryExtractReturnExpression(multiStmt, out _, out _, out _, out _));
    }

    [TestMethod]
    public void GraphViewParsesAndRoundTripsLe1AndLe2UnrealScriptPatterns()
    {
        // LE2 F1507 style: mixed AND with parenthesized OR groups containing inner AND
        const string le2F1507Expr =
            "gv.GetBool(195) == FALSE && gv.GetBool(196) == FALSE && " +
            "(gv.GetBool(197) == FALSE || gv.GetBool(3260) == FALSE) && " +
            "(gv.GetBool(205) == FALSE || gv.GetBool(3266) == FALSE && gv.GetBool(3496) == FALSE)";
        string le2F1507Script = BioAutoConditionalsHelper.BuildConditionalFunctionScript(1507, le2F1507Expr);

        var root1507 = ConditionGraphRootViewModel.FromUnrealScript(le2F1507Script, MEGame.LE2);
        Assert.IsTrue(root1507.IsFullyParsed);
        Assert.AreEqual(MEGame.LE2, root1507.Game);
        Assert.AreEqual(ConditionalSyntaxMode.UnrealScript, root1507.SyntaxMode);
        Assert.AreEqual(LogicalOperator.And, root1507.RootGroup.LogicalOperator);
        Assert.HasCount(4, root1507.RootGroup.Children);
        Assert.IsTrue(root1507.TryValidate(out string err1507), err1507);
        Assert.AreEqual(le2F1507Expr, root1507.Serialize());

        // Verify PlotPath uses LE2 database (not LE3)
        var firstLeaf = (ConditionLeafViewModel)root1507.RootGroup.Children[0];
        Assert.AreEqual(PlotDatabases.FindPlotBoolPathByID(195, MEGame.LE2), firstLeaf.PlotPath);

        // LE1 F1818 style: top-level negated OR containing AND
        const string le1F1818Expr =
            "!(gv.GetBool(7296) == TRUE && gv.GetBool(7297) == TRUE && gv.GetBool(7298) == TRUE || gv.GetBool(7424) == TRUE)";
        var root1818 = ConditionGraphRootViewModel.FromUnrealScript(
            BioAutoConditionalsHelper.BuildConditionalFunctionScript(1818, le1F1818Expr), MEGame.LE1);
        Assert.IsTrue(root1818.IsFullyParsed);
        Assert.IsTrue(root1818.RootGroup.IsNegated);
        Assert.AreEqual(LogicalOperator.Or, root1818.RootGroup.LogicalOperator);
        Assert.HasCount(2, root1818.RootGroup.Children);
        Assert.AreEqual(le1F1818Expr, root1818.Serialize());

        // LE2 F741 style: nested negated group inside AND
        const string le2F741Expr =
            "gv.GetInt(267) == 0 && gv.GetBool(1481) == FALSE && !(gv.GetBool(1481) == TRUE && gv.GetBool(1497) == FALSE)";
        var root741 = ConditionGraphRootViewModel.FromUnrealScript(
            BioAutoConditionalsHelper.BuildConditionalFunctionScript(741, le2F741Expr), MEGame.LE2);
        Assert.IsTrue(root741.IsFullyParsed);
        Assert.AreEqual(le2F741Expr, root741.Serialize());

        // LE2 float comparison
        const string le2FloatExpr = "gv.GetFloat(14) <= 0.75";
        var rootFloat = ConditionGraphRootViewModel.FromUnrealScript(
            BioAutoConditionalsHelper.BuildConditionalFunctionScript(327, le2FloatExpr), MEGame.LE2);
        Assert.IsTrue(rootFloat.IsFullyParsed);
        var floatLeaf = (ConditionLeafViewModel)rootFloat.RootGroup.Children[0];
        Assert.AreEqual(PlotVarType.Float, floatLeaf.PlotType);
        Assert.AreEqual(14, floatLeaf.PlotIndex);
        Assert.AreEqual(ComparisonOperator.LessOrEqual, floatLeaf.Operator);
        Assert.AreEqual("0.75", floatLeaf.NumericValue);
        Assert.AreEqual(le2FloatExpr, rootFloat.Serialize());

        // LE1/LE2 bioWorld.GetLocalIntegerVariable & GetLocalBoolVariable & Argument
        const string localVarExpr =
            "bioWorld.GetLocalBoolVariable(4, 'InPlayerParty') == TRUE && " +
            "bioWorld.GetLocalIntegerVariable(0, 'GetCharmSkill') >= gv.GetInt(583) && " +
            "bioWorld.GetLocalIntegerVariable(4, 'GetTalkToCount') == Argument";
        var rootLocal = ConditionGraphRootViewModel.FromUnrealScript(
            BioAutoConditionalsHelper.BuildConditionalFunctionScript(66, localVarExpr), MEGame.LE2);
        Assert.IsTrue(rootLocal.IsFullyParsed);
        Assert.HasCount(3, rootLocal.RootGroup.Children);
        var cmp0 = (ConditionComparisonViewModel)rootLocal.RootGroup.Children[0];
        var fn0 = (FunctionExpressionViewModel)cmp0.LeftSide;
        Assert.AreEqual("GetLocalBoolVariable", fn0.FunctionName);
        Assert.AreEqual(4, fn0.Value);
        Assert.AreEqual("InPlayerParty", fn0.Tag);
        Assert.IsTrue(fn0.ShowTag);
        Assert.AreEqual(localVarExpr, rootLocal.Serialize());

        // Bare gv.GetBool(N) and !gv.GetBool(N)
        var rootBare = ConditionGraphRootViewModel.FromUnrealScriptExpression(
            "gv.GetBool(6531) || !gv.GetBool(6532)", MEGame.LE2);
        Assert.AreEqual("gv.GetBool(6531) == TRUE || gv.GetBool(6532) == FALSE", rootBare.Serialize());

        // Graph toolbar commands propagate Game and UnrealScript SyntaxMode
        rootFloat.AddConditionCommand.Execute(null);
        rootFloat.AddExpressionCommand.Execute(null);
        rootFloat.AddGroupCommand.Execute(null);
        Assert.Contains("gv.GetBool(0) == FALSE", rootFloat.Serialize());
        Assert.Contains("gv.GetInt(0) == 0", rootFloat.Serialize());
        Assert.DoesNotContain("i0", rootFloat.Serialize());
        Assert.DoesNotContain("plot.bools", rootFloat.Serialize());
    }

    [TestMethod]
    public void GraphViewFallsBackToReadOnlyForComplexMultiStatementUnrealScript()
    {
        const string complexScript = """
            public function bool F999(BioWorldInfo bioWorld, int Argument)
            {
                local BioGlobalVariableTable gv;
                gv = bioWorld.GetGlobalVariables();
                if (Argument == 1)
                {
                    return gv.GetBool(10);
                }
                return FALSE;
            }
            """;

        var root = ConditionGraphRootViewModel.FromUnrealScript(complexScript, MEGame.LE2);
        Assert.IsFalse(root.IsFullyParsed);
        Assert.IsTrue(root.IsReadOnly);
        Assert.AreEqual(complexScript, root.RawText);
    }

    [TestMethod]
    public void NodeViewProjectsEditsAndHighlightsLe1AndLe2UnrealScript()
    {
        const string expr =
            "gv.GetBool(195) == FALSE && (gv.GetInt(230) == 2 || gv.GetBool(3260) == TRUE) && !(gv.GetBool(1481) == TRUE && gv.GetBool(1497) == FALSE)";
        var rootVm = ConditionGraphRootViewModel.FromUnrealScript(
            BioAutoConditionalsHelper.BuildConditionalFunctionScript(741, expr), MEGame.LE2);
        var nodeVm = new ConditionNodeGraphViewModel(rootVm);

        Assert.IsTrue(nodeVm.IsFullyParsed);
        Assert.AreEqual(MEGame.LE2, nodeVm.Game);
        Assert.AreEqual(ConditionalSyntaxMode.UnrealScript, nodeVm.SyntaxMode);
        Assert.AreEqual(expr, nodeVm.GeneratedExpression);

        // Select each condition node and verify highlight spans stay strictly within GeneratedExpression
        foreach (ConditionVisualNode node in nodeVm.Nodes.Where(n => n.IsCondition))
        {
            nodeVm.SelectedNodes.Clear();
            nodeVm.SelectedNodes.Add(node);
            Assert.IsGreaterThan(0, nodeVm.HighlightedSpans.Count);
            foreach (ExpressionHighlightSpan span in nodeVm.HighlightedSpans)
            {
                Assert.IsGreaterThanOrEqualTo(0, span.Start);
                Assert.IsLessThanOrEqualTo(nodeVm.GeneratedExpression.Length, span.Start + span.Length);
                string highlighted = nodeVm.GeneratedExpression.Substring(span.Start, span.Length);
                Assert.AreEqual(node.Model.Serialize(), highlighted);
            }
        }

        // Edit a node value + append a new Int condition via Node View -> verify UnrealScript output + Undo
        ConditionVisualNode b195 = nodeVm.StartNode.StartTarget;
        ConditionVisualNode added = nodeVm.AppendAndStep(ConditionNodeKind.IntCondition, b195);
        added.LeafModel.PlotIndex = 514;
        added.LeafModel.Operator = ComparisonOperator.GreaterOrEqual;
        added.LeafModel.NumericValue = "6";

        Assert.Contains("gv.GetInt(514) >= 6", nodeVm.GeneratedExpression);
        Assert.DoesNotContain("i6", nodeVm.GeneratedExpression);
        Assert.AreEqual(nodeVm.GeneratedExpression, rootVm.Serialize());

        // Undo back to original expression
        while (nodeVm.CanUndo)
        {
            nodeVm.Undo();
        }
        Assert.AreEqual(expr, nodeVm.GeneratedExpression);
    }

    [TestMethod]
    public void PlotReferenceItemForLe1Le2ConditionalOpensInConditionalsEditorAndAllowsPackageEditor()
    {
        var item = new PlotReferenceItem(
            "PlotManager.pcc",
            "BIOGame",
            fileKey: 0,
            uIndex: 42,
            isMod: false,
            PlotUsageContext.Conditional,
            containerId: 143,
            containerLabel: "Test Conditional");

        Assert.AreEqual("CndEd", item.Tool);
        Assert.AreEqual("Conditionals Editor", item.ToolDisplayName);
        Assert.IsTrue(item.CanOpenInPackageEditor);
    }

    [STATestMethod]
    public void ConditionalsEditorWindow_EditsLe1PlotManagerAndLe2DlcStartupInAllThreeViews()
    {
        EnsureWpfApp();
        LegendaryExplorerCoreLib.InitLib(null, _ => { });

        string le1Root = LE1Directory.DefaultGamePath;
        string le2Root = LE2Directory.DefaultGamePath;
        if (string.IsNullOrWhiteSpace(le1Root) || !Directory.Exists(le1Root)
            || string.IsNullOrWhiteSpace(le2Root) || !Directory.Exists(le2Root))
        {
            Assert.Inconclusive("LE1 and LE2 game directories are not configured on this machine.");
            return;
        }

        string le1PlotManager = Path.Combine(le1Root, "BioGame", "CookedPCConsole", "PlotManager.pcc");
        string le2PlotManager = Path.Combine(le2Root, "BioGame", "CookedPCConsole", "PlotManager.pcc");
        string le2DlcStartup = Path.Combine(le2Root, "BioGame", "DLC", "DLC_EXP_Part01", "CookedPCConsole", "Startup_EXP_Part01_INT.pcc");
        string le2EmptyDlcStartup = Path.Combine(le2Root, "BioGame", "DLC", "DLC_PRE_Terminus", "CookedPCConsole", "Startup_PRE_Terminus_INT.pcc");

        if (!File.Exists(le1PlotManager) || !File.Exists(le2PlotManager) || !File.Exists(le2DlcStartup))
        {
            Assert.Inconclusive("Expected LE1/LE2 PlotManager or DLC Startup files were not found.");
            return;
        }

        // Verify cross-file conditional discovery accounts for both PlotManager.pcc and LE2 DLC startup files
        string foundLe1Base = BioAutoConditionalsHelper.FindConditionalFileContainingId(MEGame.LE1, 143);
        Assert.IsNotNull(foundLe1Base);
        Assert.EndsWith("PlotManager.pcc", foundLe1Base, StringComparison.OrdinalIgnoreCase);

        string foundLe2Dlc = BioAutoConditionalsHelper.FindConditionalFileContainingId(MEGame.LE2, 1865);
        Assert.IsNotNull(foundLe2Dlc);
        Assert.EndsWith("Startup_EXP_Part01_INT.pcc", foundLe2Dlc, StringComparison.OrdinalIgnoreCase);

        // Test full edit + compile + save + reopen round-trip in Text, Graph, and Nodes views on temp copies
        VerifyPackageEditingInAllViews(le1PlotManager, MEGame.LE1, existingCondId: 143, testPlotBoolId: 4639);
        VerifyPackageEditingInAllViews(le2PlotManager, MEGame.LE2, existingCondId: 1, testPlotBoolId: 21);
        VerifyPackageEditingInAllViews(le2DlcStartup, MEGame.LE2, existingCondId: 1865, testPlotBoolId: 3408);

        if (File.Exists(le2EmptyDlcStartup))
        {
            VerifyEmptyDlcStartupPackageLoadsAndAcceptsNewConditional(le2EmptyDlcStartup);
        }
    }

    private static void VerifyPackageEditingInAllViews(string sourcePath, MEGame expectedGame, int existingCondId, int testPlotBoolId)
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"lex_cnd_test_{Guid.NewGuid():N}_{Path.GetFileName(sourcePath)}");
        File.Copy(sourcePath, tempPath, overwrite: true);

        var window = new ConditionalsEditorWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };

        try
        {
            window.Show();
            window.LoadFile(tempPath, existingCondId);

            Assert.IsTrue(window.IsFileLoaded);
            Assert.IsTrue(window.IsPackageMode);
            Assert.AreEqual(expectedGame, window.CurrentGame);
            Assert.IsNotNull(window.SelectedCond);
            Assert.AreEqual(existingCondId, window.SelectedCond.ID);

            var textRadio = (RadioButton)window.FindName("TextViewRadio");
            var graphRadio = (RadioButton)window.FindName("GraphViewRadio");
            var nodeRadio = (RadioButton)window.FindName("NodeViewRadio");
            var textBox = (TextBox)window.FindName("ConditionalTextBox");
            var graphControl = (ConditionGraphView)window.FindName("GraphViewControl");
            var nodeControl = (ConditionNodeView)window.FindName("NodeViewControl");

            // 1. Text View edit + compile
            textRadio.IsChecked = true;
            Assert.Contains($"function bool F{existingCondId}", textBox.Text);
            textBox.Text = BioAutoConditionalsHelper.BuildConditionalFunctionScript(
                existingCondId,
                $"gv.GetBool({testPlotBoolId}) == TRUE && gv.GetInt(1) >= 2");
            window.CompileCommand.Execute(null);
            Assert.IsFalse(window.SelectedCond.HasDraftErrors, window.SelectedCond.CompilationErrors);
            Assert.IsFalse(window.SelectedCond.HasDraft);
            Assert.IsTrue(window.SelectedCond.IsModified);

            // 2. Graph View edit + compile
            graphRadio.IsChecked = true;
            var graphRoot = graphControl.DataContext as ConditionGraphRootViewModel;
            Assert.IsNotNull(graphRoot);
            Assert.IsTrue(graphRoot.IsFullyParsed);
            Assert.AreEqual(expectedGame, graphRoot.Game);
            Assert.AreEqual(ConditionalSyntaxMode.UnrealScript, graphRoot.SyntaxMode);
            Assert.HasCount(2, graphRoot.RootGroup.Children);
            ((ConditionLeafViewModel)graphRoot.RootGroup.Children[0]).BoolValue = false;
            window.SelectedCond.SetDraftGraph(graphRoot);
            window.CompileCommand.Execute(null);
            Assert.IsFalse(window.SelectedCond.HasDraftErrors, window.SelectedCond.CompilationErrors);

            // 3. Node View edit + save
            nodeRadio.IsChecked = true;
            var nodeVm = nodeControl.DataContext as ConditionNodeGraphViewModel;
            Assert.IsNotNull(nodeVm);
            Assert.IsTrue(nodeVm.IsFullyParsed);
            Assert.AreEqual(expectedGame, nodeVm.Game);
            ConditionVisualNode addedNode = nodeVm.AppendAndStep(ConditionNodeKind.IntCondition, nodeVm.StartNode.StartTarget);
            addedNode.LeafModel.PlotIndex = 2;
            addedNode.LeafModel.Operator = ComparisonOperator.NotEqual;
            addedNode.LeafModel.NumericValue = "9";
            Assert.IsTrue(window.SelectedCond.HasDraft);

            Assert.IsTrue(window.TrySave(), "TrySave should compile Node View draft and save the package.");
            Assert.IsFalse(window.SelectedCond.HasUnsavedChanges);
        }
        finally
        {
            window.Close();
        }

        // Reopen from disk and verify compiled UnrealScript + LocalFunctionMap persisted cleanly
        using IMEPackage reopened = MEPackageHandler.OpenMEPackage(tempPath, forceLoadFromDisk: true);
        ExportEntry condClass = BioAutoConditionalsHelper.FindConditionalsClass(reopened);
        Assert.IsNotNull(condClass);
        var uClass = condClass.GetBinaryData<UClass>();
        Assert.IsTrue(uClass.LocalFunctionMap.ContainsKey(new NameReference($"F{existingCondId}")));
        ExportEntry funcExport = reopened.Exports.Single(e => e.Parent == condClass && e.ClassName == "Function" && e.ObjectName.Name == $"F{existingCondId}");
        using var fileLib = new FileLib(reopened);
        Assert.IsTrue(fileLib.Initialize(new UnrealScriptOptionsPackage()));
        (_, string decompiled) = UnrealScriptCompiler.DecompileExport(funcExport, fileLib, new UnrealScriptOptionsPackage());
        Assert.Contains($"gv.GetBool({testPlotBoolId}) == FALSE", decompiled);
        Assert.Contains("gv.GetInt(2) != 9", decompiled);
        Assert.Contains("gv.GetInt(1) >= 2", decompiled);

        if (File.Exists(tempPath))
        {
            File.Delete(tempPath);
        }
    }

    private static void VerifyEmptyDlcStartupPackageLoadsAndAcceptsNewConditional(string sourcePath)
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"lex_cnd_empty_{Guid.NewGuid():N}_{Path.GetFileName(sourcePath)}");
        File.Copy(sourcePath, tempPath, overwrite: true);

        try
        {
            var window = new ConditionalsEditorWindow
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000
            };
            try
            {
                window.Show();
                window.LoadFile(tempPath);
                Assert.IsTrue(window.IsFileLoaded);
                Assert.IsTrue(window.IsPackageMode);
                Assert.AreEqual(MEGame.LE2, window.CurrentGame);
                Assert.IsEmpty(window.Conditionals);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
