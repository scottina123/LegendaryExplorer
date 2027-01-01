using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using LegendaryExplorer.Tools.ConditionalsEditor.GraphView;
using LegendaryExplorer.Tools.ConditionalsEditor.NodeView;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.PlotElements;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.ConditionalsEditor;

[TestClass]
public class ConditionNodeGraphTests
{
    [TestMethod]
    public void SequentialAndChainProjectsLeftToRightLikeKismetAndRoundTrips()
    {
        // Mirrors conditional #3239 style sequential AND chain
        const string expr =
            "((plot.ints[10614] == i0) && " +
            "(plot.ints[10164] != i0) && " +
            "(plot.bools[23776] == Bool true) && " +
            "(plot.bools[24502] == Bool true))";

        var rootVm = ConditionGraphRootViewModel.FromDecompiledText(expr);
        var nodeVm = new ConditionNodeGraphViewModel(rootVm);

        // Start + 4 conditions + ResultTrue + ResultFalse = 7 nodes
        Assert.HasCount(7, nodeVm.Nodes);
        Assert.AreEqual(0, nodeVm.DetachedNodeCount);
        Assert.AreEqual(expr, nodeVm.GeneratedExpression);

        // Verify strict sequential chain: Start -> C0 --True--> C1 --True--> C2 --True--> C3 --True--> ResultTrue
        ConditionVisualNode c0 = nodeVm.StartNode.StartTarget;
        Assert.IsNotNull(c0);
        Assert.AreEqual(10614, c0.LeafModel.PlotIndex);
        Assert.AreSame(nodeVm.ResultFalseNode, c0.FalseTarget);

        ConditionVisualNode c1 = c0.TrueTarget;
        Assert.AreEqual(10164, c1.LeafModel.PlotIndex);
        Assert.AreSame(nodeVm.ResultFalseNode, c1.FalseTarget);

        ConditionVisualNode c2 = c1.TrueTarget;
        Assert.AreEqual(23776, c2.LeafModel.PlotIndex);
        Assert.AreSame(nodeVm.ResultFalseNode, c2.FalseTarget);

        ConditionVisualNode c3 = c2.TrueTarget;
        Assert.AreEqual(24502, c3.LeafModel.PlotIndex);
        Assert.AreSame(nodeVm.ResultTrueNode, c3.TrueTarget);
        Assert.AreSame(nodeVm.ResultFalseNode, c3.FalseTarget);

        // Verify strictly increasing X coordinates left-to-right on the sequential chain
        Assert.IsLessThan(c0.Location.X, nodeVm.StartNode.Location.X);
        Assert.IsLessThan(c1.Location.X, c0.Location.X);
        Assert.IsLessThan(c2.Location.X, c1.Location.X);
        Assert.IsLessThan(c3.Location.X, c2.Location.X);
        Assert.IsLessThan(nodeVm.ResultTrueNode.Location.X, c3.Location.X);
    }

    [TestMethod]
    public void DeeplyNestedOrAndExpressionProjectsAndDecompilesWithoutNodeDuplication()
    {
        // Bool 180 && (Int 300 < 10 || (Bool 123 == false && Int 200 >= 5)) && Int 400 != 2
        const string expr =
            "((plot.bools[180] == Bool true) && " +
            "((plot.ints[300] < i10) || ((plot.bools[123] == Bool false) && (plot.ints[200] >= i5))) && " +
            "(plot.ints[400] != i2))";

        var rootVm = ConditionGraphRootViewModel.FromDecompiledText(expr);
        var nodeVm = new ConditionNodeGraphViewModel(rootVm);

        // Start + 5 conditions + ResultTrue + ResultFalse = 8 nodes
        Assert.HasCount(8, nodeVm.Nodes);

        ConditionVisualNode b180 = nodeVm.StartNode.StartTarget;
        ConditionVisualNode i300 = b180.TrueTarget;
        ConditionVisualNode i400 = i300.TrueTarget;
        ConditionVisualNode b123 = i300.FalseTarget;
        ConditionVisualNode i200 = b123.TrueTarget;

        Assert.AreEqual(180, b180.LeafModel.PlotIndex);
        Assert.AreEqual(300, i300.LeafModel.PlotIndex);
        Assert.AreEqual(400, i400.LeafModel.PlotIndex);
        Assert.AreEqual(123, b123.LeafModel.PlotIndex);
        Assert.AreEqual(200, i200.LeafModel.PlotIndex);
        Assert.AreSame(i400, i200.TrueTarget);
        Assert.AreSame(nodeVm.ResultTrueNode, i400.TrueTarget);

        // Edit a value in the nested branch to trigger flow -> AST post-dominator decompilation
        i200.LeafModel.NumericValue = "7";

        const string expectedAfterEdit =
            "((plot.bools[180] == Bool true) && " +
            "((plot.ints[300] < i10) || ((plot.bools[123] == Bool false) && (plot.ints[200] >= i7))) && " +
            "(plot.ints[400] != i2))";

        Assert.AreEqual(expectedAfterEdit, nodeVm.GeneratedExpression);
        Assert.AreEqual(expectedAfterEdit, rootVm.Serialize());

        // Verify round-trip compiles cleanly through ME3ConditionalsCompiler
        byte[] compiled = ME3ConditionalsCompiler.Compile(rootVm.Serialize());
        Assert.AreEqual(expectedAfterEdit, new CNDFile.ConditionalEntry { Data = compiled }.Decompile());
    }

    [TestMethod]
    public void DeeplyNestedNegatedGroupsAndArithmeticExpressionsRoundTripCleanly()
    {
        // Mirrors vanilla LE3 #2592 style nested negated groups + nested arithmetic comparison
        const string expr =
            "((((plot.ints[10178] != i0) && (plot.ints[10179] == i0)) == false) && " +
            "((((plot.ints[10676] == i0) || (plot.ints[10676] == plot.ints[10165])) && " +
            "(plot.ints[10456] != i0)) == false) && " +
            "(plot.bools[19181] == Bool true))";

        var rootVm = ConditionGraphRootViewModel.FromDecompiledText(expr);
        var nodeVm = new ConditionNodeGraphViewModel(rootVm);

        // Start + 6 condition nodes + ResultTrue + ResultFalse = 9 nodes
        Assert.HasCount(9, nodeVm.Nodes);

        // Trigger flow -> AST decompilation by editing the last bool ID and back
        ConditionVisualNode lastBool = nodeVm.Nodes.Single(n => n.IsLeaf && n.LeafModel.PlotIndex == 19181);
        lastBool.LeafModel.PlotIndex = 19182;
        lastBool.LeafModel.PlotIndex = 19181;

        Assert.AreEqual(expr, nodeVm.GeneratedExpression);
        Assert.IsTrue(rootVm.TryValidate(out string validationError), validationError);

        byte[] compiled = ME3ConditionalsCompiler.Compile(rootVm.Serialize());
        Assert.AreEqual(expr, new CNDFile.ConditionalEntry { Data = compiled }.Decompile());
    }

    [TestMethod]
    public void WireEditingBreakReconnectCycleRejectInsertSwapBypassAndCompileWork()
    {
        var rootVm = ConditionGraphRootViewModel.FromDecompiledText("(plot.bools[10] == Bool true)");
        var nodeVm = new ConditionNodeGraphViewModel(rootVm);

        int modifiedCount = 0;
        nodeVm.GraphModified += (_, _) => modifiedCount++;

        ConditionVisualNode b10 = nodeVm.StartNode.StartTarget;
        Assert.AreEqual(10, b10.LeafModel.PlotIndex);

        // Append AND step (chains on True)
        ConditionVisualNode i20 = nodeVm.AppendAndStep(ConditionNodeKind.IntCondition, b10);
        i20.LeafModel.PlotIndex = 20;
        i20.LeafModel.Operator = ComparisonOperator.GreaterThan;
        i20.LeafModel.NumericValue = "5";
        Assert.AreEqual("((plot.bools[10] == Bool true) && (plot.ints[20] > i5))", nodeVm.GeneratedExpression);
        Assert.IsGreaterThan(0, modifiedCount);

        // Cycle check: cannot wire i20.True back into b10.In
        Assert.IsFalse(nodeVm.Connect(i20.TrueOutPin, b10.InputPin));

        // Append OR branch off i20.False
        ConditionVisualNode f30 = nodeVm.AppendOrBranch(ConditionNodeKind.FloatCondition, i20);
        f30.LeafModel.PlotIndex = 30;
        f30.LeafModel.Operator = ComparisonOperator.LessOrEqual;
        f30.LeafModel.NumericValue = "2";
        Assert.AreEqual("((plot.bools[10] == Bool true) && ((plot.ints[20] > i5) || (plot.floats[30] <= f2)))", nodeVm.GeneratedExpression);

        // Verify compile + decompile round-trip
        byte[] compiled = ME3ConditionalsCompiler.Compile(rootVm.Serialize());
        Assert.AreEqual(nodeVm.GeneratedExpression, new CNDFile.ConditionalEntry { Data = compiled }.Decompile());

        // Break wire from i20.False -> f30: f30 becomes detached
        ConditionConnection wireToF30 = nodeVm.Connections.Single(c => c.Source == i20.FalseOutPin && c.Target == f30.InputPin);
        Assert.IsTrue(nodeVm.BreakConnection(wireToF30));
        Assert.AreEqual(1, nodeVm.DetachedNodeCount);
        Assert.IsTrue(f30.IsDetached);
        Assert.AreEqual("((plot.bools[10] == Bool true) && (plot.ints[20] > i5))", nodeVm.GeneratedExpression);

        // Reconnect i20.False -> f30.In
        Assert.IsTrue(nodeVm.Connect(i20.FalseOutPin, f30.InputPin));
        Assert.AreEqual(0, nodeVm.DetachedNodeCount);
        Assert.IsFalse(f30.IsDetached);

        // Swap True/False on b10 inverts b10
        Assert.IsTrue(nodeVm.SwapTrueFalse(b10));
        Assert.IsTrue(nodeVm.GeneratedExpression.Contains("== false", StringComparison.Ordinal));
        Assert.IsTrue(nodeVm.SwapTrueFalse(b10));

        // Bypass & delete i20: b10.True reconnects straight to i20.TrueTarget (ResultTrue)
        Assert.IsTrue(nodeVm.DeleteNode(i20, bypass: true));
        Assert.AreEqual("(plot.bools[10] == Bool true)", nodeVm.GeneratedExpression);
    }

    [TestMethod]
    public void PlotPathAndOperatorConvertersReturnReadableEnglish()
    {
        var leafConv = new PlotPathLeafNameConverter();
        var prefixConv = new PlotPathPrefixConverter();
        const string path = "LE3.DLC_EXP_Pack003.Global.Messages.Time_for_StartMission";

        Assert.AreEqual("Time_for_StartMission", leafConv.Convert(path, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.AreEqual("LE3.DLC_EXP_Pack003.Global.Messages", prefixConv.Convert(path, typeof(string), null, CultureInfo.InvariantCulture));

        var opConv = new ComparisonOperatorLabelConverter();
        Assert.AreEqual("equals", opConv.Convert(ComparisonOperator.Equal, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.AreEqual("does not equal", opConv.Convert(ComparisonOperator.NotEqual, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.AreEqual("less than", opConv.Convert(ComparisonOperator.LessThan, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.AreEqual("less than or equal", opConv.Convert(ComparisonOperator.LessOrEqual, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.AreEqual("greater than", opConv.Convert(ComparisonOperator.GreaterThan, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.AreEqual("greater than or equal", opConv.Convert(ComparisonOperator.GreaterOrEqual, typeof(string), null, CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void NestedOrAndGroupFramesAndSelectionHighlightingMatchExactExpressionSpans()
    {
        // Mirrors XOR-style nested conditional:
        // (((24410 == true && 24408 == false) || (24410 == false && 24408 == true)) && 24448 == false && 24447 == false)
        const string expr =
            "((((plot.bools[24410] == Bool true) && (plot.bools[24408] == Bool false)) || " +
            "((plot.bools[24410] == Bool false) && (plot.bools[24408] == Bool true))) && " +
            "(plot.bools[24448] == Bool false) && " +
            "(plot.bools[24447] == Bool false))";

        var rootVm = ConditionGraphRootViewModel.FromDecompiledText(expr);
        var nodeVm = new ConditionNodeGraphViewModel(rootVm);

        Assert.AreEqual(expr, nodeVm.GeneratedExpression);

        // Expect 1 outer OR frame (4 members) and 2 inner AND frames (2 members each);
        // flat root AND does not get a redundant outer box.
        Assert.HasCount(3, nodeVm.GroupFrames);
        ConditionGroupFrame orFrame = nodeVm.GroupFrames.Single(f => f.LogicalOperator == LogicalOperator.Or);
        ConditionGroupFrame[] innerAndFrames = nodeVm.GroupFrames.Where(f => f.LogicalOperator == LogicalOperator.And).ToArray();
        Assert.HasCount(2, innerAndFrames);
        Assert.HasCount(4, orFrame.MemberNodes);
        Assert.IsTrue(innerAndFrames.All(f => f.MemberNodes.Count == 2));

        // Outer OR frame must enclose both inner AND frames and have a horizontal "OR" divider between them
        foreach (ConditionGroupFrame inner in innerAndFrames)
        {
            Assert.IsLessThanOrEqualTo(inner.Bounds.Left, orFrame.Bounds.Left);
            Assert.IsLessThanOrEqualTo(inner.Bounds.Top, orFrame.Bounds.Top);
            Assert.IsGreaterThanOrEqualTo(inner.Bounds.Right, orFrame.Bounds.Right);
            Assert.IsGreaterThanOrEqualTo(inner.Bounds.Bottom, orFrame.Bounds.Bottom);
        }

        Assert.HasCount(1, orFrame.Dividers);
        Assert.AreEqual("OR", orFrame.Dividers[0].Label);
        double upperInnerBottom = innerAndFrames.Min(f => f.Bounds.Bottom);
        double lowerInnerTop = innerAndFrames.Max(f => f.Bounds.Top);
        Assert.IsGreaterThanOrEqualTo(upperInnerBottom - 1, orFrame.Dividers[0].Start.Y);
        Assert.IsLessThanOrEqualTo(lowerInnerTop + 1, orFrame.Dividers[0].Start.Y);

        // Duplicate plot IDs (24410 == true vs 24410 == false) must highlight their own exact occurrence
        ConditionVisualNode first24410 = nodeVm.Nodes.Single(n => n.IsLeaf && n.LeafModel.PlotIndex == 24410 && n.LeafModel.BoolValue);
        ConditionVisualNode second24410 = nodeVm.Nodes.Single(n => n.IsLeaf && n.LeafModel.PlotIndex == 24410 && !n.LeafModel.BoolValue);
        ConditionVisualNode last24447 = nodeVm.Nodes.Single(n => n.IsLeaf && n.LeafModel.PlotIndex == 24447);

        nodeVm.SelectedNodes.Add(first24410);
        Assert.HasCount(1, nodeVm.HighlightedSpans);
        Assert.AreEqual("(plot.bools[24410] == Bool true)",
            nodeVm.GeneratedExpression.Substring(nodeVm.HighlightedSpans[0].Start, nodeVm.HighlightedSpans[0].Length));
        Assert.IsTrue(orFrame.HasSelectedMember);
        Assert.IsFalse(orFrame.IsFullySelected);

        nodeVm.SelectedNodes.Clear();
        nodeVm.SelectedNodes.Add(second24410);
        Assert.HasCount(1, nodeVm.HighlightedSpans);
        Assert.AreEqual("(plot.bools[24410] == Bool false)",
            nodeVm.GeneratedExpression.Substring(nodeVm.HighlightedSpans[0].Start, nodeVm.HighlightedSpans[0].Length));

        // Multi-selecting two disjoint leaves highlights both distinct spans in order
        nodeVm.SelectedNodes.Add(last24447);
        Assert.HasCount(2, nodeVm.HighlightedSpans);
        Assert.AreEqual("(plot.bools[24410] == Bool false)",
            nodeVm.GeneratedExpression.Substring(nodeVm.HighlightedSpans[0].Start, nodeVm.HighlightedSpans[0].Length));
        Assert.AreEqual("(plot.bools[24447] == Bool false)",
            nodeVm.GeneratedExpression.Substring(nodeVm.HighlightedSpans[1].Start, nodeVm.HighlightedSpans[1].Length));

        // Clicking / selecting the OR group header selects all 4 members and highlights the full OR sub-expression
        nodeVm.SelectGroupFrame(orFrame);
        Assert.HasCount(4, nodeVm.SelectedNodes);
        Assert.IsTrue(orFrame.IsFullySelected);
        Assert.HasCount(1, nodeVm.HighlightedSpans);
        Assert.AreEqual(
            "(((plot.bools[24410] == Bool true) && (plot.bools[24408] == Bool false)) || ((plot.bools[24410] == Bool false) && (plot.bools[24408] == Bool true)))",
            nodeVm.GeneratedExpression.Substring(nodeVm.HighlightedSpans[0].Start, nodeVm.HighlightedSpans[0].Length));

        // After editing a node (which runs flow -> AST decompilation), spans & frames remain accurate
        nodeVm.SelectedNodes.Clear();
        nodeVm.SelectedNodes.Add(last24447);
        last24447.LeafModel.BoolValue = true;

        Assert.HasCount(3, nodeVm.GroupFrames);
        Assert.HasCount(1, nodeVm.HighlightedSpans);
        Assert.AreEqual("(plot.bools[24447] == Bool true)",
            nodeVm.GeneratedExpression.Substring(nodeVm.HighlightedSpans[0].Start, nodeVm.HighlightedSpans[0].Length));
    }

    [TestMethod]
    public void RootOrBranchesNaturallyStackVerticallyBelowFirstBranchWithDivider()
    {
        // Mirrors EmailDebug || Career_Score >= 32000
        const string expr = "((plot.bools[24807] == Bool true) || (plot.ints[10924] >= i32000))";
        var rootVm = ConditionGraphRootViewModel.FromDecompiledText(expr);
        var nodeVm = new ConditionNodeGraphViewModel(rootVm);

        ConditionVisualNode top = nodeVm.Nodes.Single(n => n.IsLeaf && n.LeafModel.PlotIndex == 24807);
        ConditionVisualNode bottom = nodeVm.Nodes.Single(n => n.IsLeaf && n.LeafModel.PlotIndex == 10924);
        ConditionGroupFrame orFrame = nodeVm.GroupFrames.Single(f => f.IsOr);

        // Second OR branch must be stacked cleanly below the first branch (not pushed to a second column)
        Assert.IsGreaterThan(top.Location.Y + 120, bottom.Location.Y);
        Assert.IsLessThan(120, Math.Abs(bottom.Location.X - top.Location.X));

        // Horizontal OR divider sits strictly between the two branches
        Assert.HasCount(1, orFrame.Dividers);
        Assert.AreEqual(orFrame.Dividers[0].Start.Y, orFrame.Dividers[0].End.Y, 0.01);
        Assert.IsGreaterThan(top.Location.Y + 100, orFrame.Dividers[0].Start.Y);
        Assert.IsLessThan(bottom.Location.Y, orFrame.Dividers[0].Start.Y);

        // TRUE terminal sits cleanly to the right of the OR box
        Assert.IsGreaterThan(orFrame.Bounds.Right, nodeVm.ResultTrueNode.Location.X);
    }

    [TestMethod]
    public void OrGroupBoxAndDividerAdjustLiveDuringNodeDragPreview()
    {
        // Mirrors ((EDI_in_Team2 == false || Unknown == true) && EDI == false)
        const string expr =
            "(((plot.bools[23892] == Bool false) || (plot.bools[0] == Bool true)) && " +
            "(plot.bools[17667] == Bool false))";

        var rootVm = ConditionGraphRootViewModel.FromDecompiledText(expr);
        var nodeVm = new ConditionNodeGraphViewModel(rootVm);

        ConditionGroupFrame orFrame = nodeVm.GroupFrames.Single(f => f.IsOr);
        Assert.HasCount(2, orFrame.Branches);
        Assert.HasCount(1, orFrame.Dividers);
        Assert.AreEqual("OR", orFrame.Dividers[0].Label);

        ConditionVisualNode topBranch = nodeVm.Nodes.Single(n => n.IsLeaf && n.LeafModel.PlotIndex == 23892);
        ConditionVisualNode bottomBranch = nodeVm.Nodes.Single(n => n.IsLeaf && n.LeafModel.PlotIndex == 0);
        ConditionVisualNode postOrNode = nodeVm.Nodes.Single(n => n.IsLeaf && n.LeafModel.PlotIndex == 17667);

        // Verify natural auto-layout stacks bottomBranch below topBranch and keeps postOrNode cleanly outside OR box
        Assert.IsGreaterThan(topBranch.Location.Y + 120, bottomBranch.Location.Y);
        Assert.IsLessThan(120, Math.Abs(bottomBranch.Location.X - topBranch.Location.X));
        Assert.IsGreaterThan(orFrame.Bounds.Right, postOrNode.Location.X);

        Rect initialBounds = orFrame.Bounds;
        double initialDividerY = orFrame.Dividers[0].Start.Y;

        // Simulate Nodify live drag preview moving bottom branch 300px further down
        bottomBranch.DragPreviewLocation = new Point(bottomBranch.Location.X, bottomBranch.Location.Y + 300);
        nodeVm.UpdateGroupFrameBounds();

        Assert.IsGreaterThan(initialBounds.Height + 250, orFrame.Bounds.Height);
        Assert.HasCount(1, orFrame.Dividers);
        Assert.IsGreaterThan(initialDividerY + 120, orFrame.Dividers[0].Start.Y);

        // Simulate dragging bottom branch side-by-side to the right of top branch -> vertical divider between them
        bottomBranch.DragPreviewLocation = new Point(topBranch.Location.X + 460, topBranch.Location.Y);
        nodeVm.UpdateGroupFrameBounds();

        Assert.HasCount(1, orFrame.Dividers);
        Assert.AreEqual(orFrame.Dividers[0].Start.X, orFrame.Dividers[0].End.X, 0.01);
        Assert.IsGreaterThan(topBranch.Location.X, orFrame.Dividers[0].Start.X);
        Assert.IsLessThan(bottomBranch.DragPreviewLocation.Value.X, orFrame.Dividers[0].Start.X);

        // Clearing drag preview (e.g. Esc cancel) restores exact committed bounds
        nodeVm.ClearDragPreviewLocations();
        Assert.AreEqual(initialBounds, orFrame.Bounds);
        Assert.AreEqual(initialDividerY, orFrame.Dividers[0].Start.Y, 0.01);
    }

    [TestMethod]
    public void NegatedNestedGroupProducesNotFrameAndHighlightsFullNegatedSpan()
    {
        const string expr =
            "((((plot.ints[10178] != i0) && (plot.ints[10179] == i0)) == false) && (plot.bools[19181] == Bool true))";

        var rootVm = ConditionGraphRootViewModel.FromDecompiledText(expr);
        var nodeVm = new ConditionNodeGraphViewModel(rootVm);

        ConditionGroupFrame notFrame = nodeVm.GroupFrames.Single(f => f.IsNegated);
        Assert.AreEqual("NOT (AND)", notFrame.Label);
        Assert.HasCount(2, notFrame.MemberNodes);

        nodeVm.SelectGroupFrame(notFrame);
        Assert.HasCount(1, nodeVm.HighlightedSpans);
        Assert.AreEqual(
            "(((plot.ints[10178] != i0) && (plot.ints[10179] == i0)) == false)",
            nodeVm.GeneratedExpression.Substring(nodeVm.HighlightedSpans[0].Start, nodeVm.HighlightedSpans[0].Length));
    }

    [TestMethod]
    public void ConditionNodeViewInstantiatesAndBindsWithoutXamlErrors()
    {
        Exception threadException = null;
        var thread = new Thread(() =>
        {
            try
            {
                const string expr = "((plot.bools[180] == Bool true) && ((plot.ints[300] < i10) || (plot.bools[123] == Bool false)))";
                var rootVm = ConditionGraphRootViewModel.FromDecompiledText(expr);
                var nodeVm = new ConditionNodeGraphViewModel(rootVm);

                var view = new ConditionNodeView
                {
                    DataContext = nodeVm
                };
                view.Measure(new Size(1100, 720));
                view.Arrange(new Rect(0, 0, 1100, 720));

                // Exercise selection highlight rendering and group frame selection on the STA UI thread
                ConditionVisualNode leaf = nodeVm.Nodes.First(n => n.IsLeaf);
                nodeVm.SelectedNodes.Add(leaf);
                ConditionGroupFrame orFrame = nodeVm.GroupFrames.Single(f => f.LogicalOperator == LogicalOperator.Or);
                nodeVm.SelectGroupFrame(orFrame);

                Assert.AreSame(nodeVm, view.DataContext);
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.IsNull(threadException, $"ConditionNodeView failed to instantiate/layout: {threadException}");
    }

    [TestMethod]
    public void UndoRedoSingleAndMultiStepRestoresNodesWiresAndExpressions()
    {
        const string initialExpr = "(plot.bools[10] == Bool true)";
        var rootVm = ConditionGraphRootViewModel.FromDecompiledText(initialExpr);
        var nodeVm = new ConditionNodeGraphViewModel(rootVm);

        Assert.IsFalse(nodeVm.CanUndo);
        Assert.IsFalse(nodeVm.CanRedo);
        Assert.HasCount(0, nodeVm.UndoDescriptions);
        Assert.HasCount(0, nodeVm.RedoDescriptions);

        ConditionVisualNode b10 = nodeVm.StartNode.StartTarget;

        // Step 1: Append AND step
        ConditionVisualNode i20 = nodeVm.AppendAndStep(ConditionNodeKind.IntCondition, b10);
        // Step 2: Edit PlotIndex
        i20.LeafModel.PlotIndex = 20;
        // Step 3: Edit Operator
        i20.LeafModel.Operator = ComparisonOperator.GreaterThan;
        // Step 4: Edit NumericValue
        i20.LeafModel.NumericValue = "5";
        string afterStep4 = nodeVm.GeneratedExpression;
        Assert.AreEqual("((plot.bools[10] == Bool true) && (plot.ints[20] > i5))", afterStep4);

        // Step 5: Swap True/False on b10
        Assert.IsTrue(nodeVm.SwapTrueFalse(b10));
        string afterStep5 = nodeVm.GeneratedExpression;
        Assert.AreNotEqual(afterStep4, afterStep5);

        Assert.IsTrue(nodeVm.CanUndo);
        Assert.IsFalse(nodeVm.CanRedo);
        Assert.HasCount(5, nodeVm.UndoDescriptions);
        Assert.IsTrue(nodeVm.UndoDescriptions[0].Contains("Swap True/False", StringComparison.Ordinal));

        // Undo 1 step -> back to afterStep4
        Assert.IsTrue(nodeVm.Undo());
        Assert.AreEqual(afterStep4, nodeVm.GeneratedExpression);
        Assert.AreEqual(afterStep4, rootVm.Serialize());
        Assert.HasCount(4, nodeVm.UndoDescriptions);
        Assert.HasCount(1, nodeVm.RedoDescriptions);

        // Multi-step undo (3 steps at once) -> back to step 1 (default Int[0] == i0)
        Assert.IsTrue(nodeVm.Undo(3));
        Assert.AreEqual("((plot.bools[10] == Bool true) && (plot.ints[0] == i0))", nodeVm.GeneratedExpression);
        Assert.HasCount(1, nodeVm.UndoDescriptions);
        Assert.HasCount(4, nodeVm.RedoDescriptions);

        // Undo final step -> back to initialExpr
        Assert.IsTrue(nodeVm.Undo());
        Assert.AreEqual(initialExpr, nodeVm.GeneratedExpression);
        Assert.AreEqual(initialExpr, rootVm.Serialize());
        Assert.IsFalse(nodeVm.CanUndo);
        Assert.IsTrue(nodeVm.CanRedo);
        Assert.HasCount(5, nodeVm.RedoDescriptions);

        // Multi-step redo (4 steps at once) -> back to afterStep4
        Assert.IsTrue(nodeVm.Redo(4));
        Assert.AreEqual(afterStep4, nodeVm.GeneratedExpression);
        Assert.HasCount(4, nodeVm.UndoDescriptions);
        Assert.HasCount(1, nodeVm.RedoDescriptions);

        // Performing a new edit clears the redo stack
        nodeVm.AppendOrBranch(ConditionNodeKind.BoolCondition);
        Assert.IsFalse(nodeVm.CanRedo);
        Assert.HasCount(0, nodeVm.RedoDescriptions);
        Assert.HasCount(5, nodeVm.UndoDescriptions);
    }

    [TestMethod]
    public void InlineTypingCoalescesAndPlotTypeCascadeAndAtomicEditRecordSingleStep()
    {
        var rootVm = ConditionGraphRootViewModel.FromDecompiledText("(plot.bools[10] == Bool true)");
        var nodeVm = new ConditionNodeGraphViewModel(rootVm);
        ConditionVisualNode b10 = nodeVm.StartNode.StartTarget;

        // Rapid consecutive typing into PlotIndex coalesces into 1 history step
        b10.LeafModel.PlotIndex = 2;
        b10.LeafModel.PlotIndex = 24;
        b10.LeafModel.PlotIndex = 245;
        Assert.HasCount(1, nodeVm.UndoDescriptions);
        Assert.AreEqual("(plot.bools[245] == Bool true)", nodeVm.GeneratedExpression);

        // Focus boundary splits the next edit into a separate step
        nodeVm.CommitInlineEditBoundary();
        b10.LeafModel.PlotIndex = 999;
        Assert.HasCount(2, nodeVm.UndoDescriptions);

        // Changing PlotType resets NumericValue = "0" internally; should still be 1 undo step
        b10.LeafModel.PlotType = PlotVarType.Int;
        Assert.HasCount(3, nodeVm.UndoDescriptions);
        Assert.AreEqual("(plot.ints[999] == i0)", nodeVm.GeneratedExpression);

        // Atomic edit (e.g. Plot Picker changing both PlotType and PlotIndex) records 1 step
        nodeVm.RunAtomicEdit("Pick plot Float[42]", () =>
        {
            b10.LeafModel.PlotType = PlotVarType.Float;
            b10.LeafModel.PlotIndex = 42;
        });
        Assert.HasCount(4, nodeVm.UndoDescriptions);
        Assert.AreEqual("Pick plot Float[42]", nodeVm.UndoDescriptions[0]);
        Assert.AreEqual("(plot.floats[42] == f0)", nodeVm.GeneratedExpression);

        // Undo atomic edit -> back to Int[999]
        Assert.IsTrue(nodeVm.Undo());
        Assert.AreEqual("(plot.ints[999] == i0)", nodeVm.GeneratedExpression);

        // Undo PlotType change -> back to Bool[999] == true
        Assert.IsTrue(nodeVm.Undo());
        Assert.AreEqual("(plot.bools[999] == Bool true)", nodeVm.GeneratedExpression);

        // Undo second PlotIndex edit -> back to 245
        Assert.IsTrue(nodeVm.Undo());
        Assert.AreEqual("(plot.bools[245] == Bool true)", nodeVm.GeneratedExpression);

        // Undo coalesced typing -> straight back to 10
        Assert.IsTrue(nodeVm.Undo());
        Assert.AreEqual("(plot.bools[10] == Bool true)", nodeVm.GeneratedExpression);
        Assert.IsFalse(nodeVm.CanUndo);
    }

    [TestMethod]
    public void MoveAutoLayoutDuplicateAndBatchCutRecordAndRestoreCleanly()
    {
        const string expr = "((plot.bools[10] == Bool true) && (plot.ints[20] > i5))";
        var rootVm = ConditionGraphRootViewModel.FromDecompiledText(expr);
        var nodeVm = new ConditionNodeGraphViewModel(rootVm);

        // Initial auto-layout (recordHistory: false) must not pollute undo stack
        nodeVm.AutoLayout(recordHistory: false);
        Assert.IsFalse(nodeVm.CanUndo);

        int graphModifiedCount = 0;
        nodeVm.GraphModified += (_, _) => graphModifiedCount++;

        ConditionVisualNode b10 = nodeVm.StartNode.StartTarget;
        Point originalPos = b10.Location;

        // Drag-move b10 -> 1 location-only undo step, does NOT raise GraphModified
        nodeVm.MoveStartedCommand.Execute(null);
        b10.Location = new Point(originalPos.X + 180, originalPos.Y + 95);
        nodeVm.MoveCompletedCommand.Execute(null);

        Assert.HasCount(1, nodeVm.UndoDescriptions);
        Assert.AreEqual(0, graphModifiedCount);

        // No-op drag (same position) records nothing
        nodeVm.MoveStartedCommand.Execute(null);
        nodeVm.MoveCompletedCommand.Execute(null);
        Assert.HasCount(1, nodeVm.UndoDescriptions);

        // User Auto Layout moves b10 back and records 1 undo step
        nodeVm.AutoLayout(recordHistory: true);
        Assert.HasCount(2, nodeVm.UndoDescriptions);
        Assert.AreEqual("Auto Layout", nodeVm.UndoDescriptions[0]);
        Assert.AreEqual(0, graphModifiedCount);

        // Undo Auto Layout -> restores dragged position
        Assert.IsTrue(nodeVm.Undo());
        Assert.AreEqual(originalPos.X + 180, b10.Location.X, 0.01);
        Assert.AreEqual(originalPos.Y + 95, b10.Location.Y, 0.01);

        // Undo Move -> restores original position
        Assert.IsTrue(nodeVm.Undo());
        Assert.AreEqual(originalPos.X, b10.Location.X, 0.01);
        Assert.AreEqual(originalPos.Y, b10.Location.Y, 0.01);

        // Duplicate unattached node -> Undo removes it, Redo restores it
        int countBeforeDup = nodeVm.Nodes.Count;
        ConditionVisualNode dup = nodeVm.DuplicateNode(b10);
        Assert.IsNotNull(dup);
        Assert.HasCount(countBeforeDup + 1, nodeVm.Nodes);
        Assert.AreEqual(1, nodeVm.DetachedNodeCount);

        Assert.IsTrue(nodeVm.Undo());
        Assert.HasCount(countBeforeDup, nodeVm.Nodes);
        Assert.AreEqual(0, nodeVm.DetachedNodeCount);

        Assert.IsTrue(nodeVm.Redo());
        Assert.HasCount(countBeforeDup + 1, nodeVm.Nodes);
        Assert.AreEqual(1, nodeVm.DetachedNodeCount);

        // Batch-cut multiple wires via CuttingStarted/RemoveConnection/CuttingCompleted -> single undo step
        var wiresToCut = nodeVm.Connections.Take(2).ToList();
        Assert.HasCount(2, wiresToCut);
        int historyBeforeCut = nodeVm.UndoDescriptions.Count;
        nodeVm.CuttingStartedCommand.Execute(null);
        foreach (ConditionConnection wire in wiresToCut)
        {
            nodeVm.RemoveConnectionCommand.Execute(wire);
        }
        nodeVm.CuttingCompletedCommand.Execute(null);

        Assert.HasCount(historyBeforeCut + 1, nodeVm.UndoDescriptions);
        Assert.AreEqual("Cut 2 connections", nodeVm.UndoDescriptions[0]);
        Assert.AreNotEqual(expr, nodeVm.GeneratedExpression);

        // Undo batch cut restores both wires and original expression in one step
        Assert.IsTrue(nodeVm.Undo());
        Assert.AreEqual(expr, nodeVm.GeneratedExpression);
    }

    [TestMethod]
    public void ConditionNodeViewHistoryButtonsBindAndExecuteMultiStepUndoRedoOnStaThread()
    {
        Exception threadException = null;
        var thread = new Thread(() =>
        {
            try
            {
                const string initialExpr = "(plot.bools[180] == Bool true)";
                var rootVm = ConditionGraphRootViewModel.FromDecompiledText(initialExpr);
                var nodeVm = new ConditionNodeGraphViewModel(rootVm);

                var view = new ConditionNodeView
                {
                    DataContext = nodeVm
                };
                var hostWindow = new Window
                {
                    Content = view,
                    Width = 1100,
                    Height = 720,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    Left = -10000,
                    Top = -10000
                };
                try
                {
                    hostWindow.Show();
                    hostWindow.UpdateLayout();

                    Assert.IsFalse(view.UndoHistoryButton.IsEnabled);
                    Assert.IsFalse(view.RedoHistoryButton.IsEnabled);

                    nodeVm.AppendAndStep(ConditionNodeKind.IntCondition);
                    nodeVm.AppendOrBranch(ConditionNodeKind.FloatCondition);

                    Assert.IsTrue(view.UndoHistoryButton.IsEnabled);
                    Assert.IsFalse(view.RedoHistoryButton.IsEnabled);
                    Assert.HasCount(2, nodeVm.UndoDescriptions);

                    // Multi-step apply through the history dropdown button
                    view.UndoHistoryButton.Apply(2);
                    Assert.AreEqual(initialExpr, nodeVm.GeneratedExpression);
                    Assert.IsFalse(view.UndoHistoryButton.IsEnabled);
                    Assert.IsTrue(view.RedoHistoryButton.IsEnabled);

                    view.RedoHistoryButton.Apply(1);
                    Assert.IsTrue(view.UndoHistoryButton.IsEnabled);
                    Assert.IsTrue(view.RedoHistoryButton.IsEnabled);
                    Assert.AreEqual("((plot.bools[180] == Bool true) && (plot.ints[0] == i0))", nodeVm.GeneratedExpression);
                }
                finally
                {
                    hostWindow.Close();
                }
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.IsNull(threadException, $"ConditionNodeView history buttons failed: {threadException}");
    }

    [TestMethod]
    public void NodeAndWireContextMenuSubmenuActionsWorkEvenAfterPlacementTargetClears()
    {
        Exception threadException = null;
        var thread = new Thread(() =>
        {
            try
            {
                const string initialExpr = "(plot.bools[180] == Bool true)";
                var rootVm = ConditionGraphRootViewModel.FromDecompiledText(initialExpr);
                var nodeVm = new ConditionNodeGraphViewModel(rootVm);

                var view = new ConditionNodeView
                {
                    DataContext = nodeVm
                };
                var hostWindow = new Window
                {
                    Content = view,
                    Width = 1100,
                    Height = 720,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    Left = -10000,
                    Top = -10000
                };
                try
                {
                    hostWindow.Show();
                    hostWindow.UpdateLayout();

                    ConditionVisualNode b180 = nodeVm.StartNode.StartTarget;
                    var container = (Nodify.ItemContainer)view.NodeCanvas.ItemContainerGenerator.ContainerFromItem(b180);
                    Assert.IsNotNull(container);
                    Assert.IsNotNull(container.ContextMenu);

                    // Helper to raise real WPF ContextMenuOpening event on an element
                    static void RaiseContextMenuOpening(FrameworkElement target)
                    {
                        var args = (System.Windows.Controls.ContextMenuEventArgs)Activator.CreateInstance(
                            typeof(System.Windows.Controls.ContextMenuEventArgs),
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                            binder: null,
                            args: [target, true],
                            culture: null)!;
                        args.RoutedEvent = System.Windows.Controls.ContextMenuService.ContextMenuOpeningEvent;
                        target.RaiseEvent(args);
                    }

                    // Simulate WPF opening the node context menu, then clearing PlacementTarget on close before MenuItem.Click fires
                    RaiseContextMenuOpening(container);
                    container.ContextMenu.PlacementTarget = null;

                    var addNextMenu = container.ContextMenu.Items.OfType<System.Windows.Controls.MenuItem>()
                        .Single(m => Equals(m.Header, "Add Next on True (AND Step)"));
                    var addIntAndItem = addNextMenu.Items.OfType<System.Windows.Controls.MenuItem>()
                        .Single(m => Equals(m.Tag, "IntCondition"));
                    addIntAndItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));

                    Assert.AreEqual("((plot.bools[180] == Bool true) && (plot.ints[0] == i0))", nodeVm.GeneratedExpression);
                    Assert.HasCount(1, nodeVm.UndoDescriptions);

                    // Now test "Add Fallback on False (OR Branch)" on b180 after PlacementTarget clears
                    RaiseContextMenuOpening(container);
                    container.ContextMenu.PlacementTarget = null;

                    var addFallbackMenu = container.ContextMenu.Items.OfType<System.Windows.Controls.MenuItem>()
                        .Single(m => Equals(m.Header, "Add Fallback on False (OR Branch)"));
                    var addFloatOrItem = addFallbackMenu.Items.OfType<System.Windows.Controls.MenuItem>()
                        .Single(m => Equals(m.Tag, "FloatCondition"));
                    addFloatOrItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));

                    Assert.AreEqual(
                        "(((plot.bools[180] == Bool true) || (plot.floats[0] == f0)) && (plot.ints[0] == i0))",
                        nodeVm.GeneratedExpression);
                    Assert.HasCount(2, nodeVm.UndoDescriptions);
                }
                finally
                {
                    hostWindow.Close();
                }
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.IsNull(threadException, $"Node/wire context menu test failed: {threadException}");
    }

    [TestMethod]
    public void SemanticPlotLabeling_SetsPersistsClearsAndSyncsAcrossNodesWithoutMarkingGraphDirty()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_nodeview_plotlabels_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        PlotDatabases.ResetAllUserPlotLabels();
        PlotDatabases.LoadAllUserPlotLabels(tempDir);

        try
        {
            // Uses a real LE3 bool (197), real LE3 int (10184), and an expression comparison referencing the same int + an unknown float
            const string expr =
                "((plot.bools[197] == Bool false) && " +
                "(plot.ints[10184] != i0) && " +
                "((plot.ints[10184] + i1) > plot.floats[999123]))";

            var rootVm = ConditionGraphRootViewModel.FromDecompiledText(expr);
            var nodeVm = new ConditionNodeGraphViewModel(rootVm);

            bool graphModifiedRaised = false;
            nodeVm.GraphModified += (_, _) => graphModifiedRaised = true;

            ConditionVisualNode boolNode = nodeVm.StartNode.StartTarget;
            ConditionVisualNode intNode = boolNode.TrueTarget;
            ConditionVisualNode cmpNode = intNode.TrueTarget;

            var intOperand = (PlotRefExpressionViewModel)((ArithmeticExpressionViewModel)cmpNode.ComparisonModel.LeftSide).Operands[0];
            var floatOperand = (PlotRefExpressionViewModel)cmpNode.ComparisonModel.RightSide;

            string originalBoolFallback = boolNode.LeafModel.FallbackPlotPath;
            string originalIntFallback = intNode.LeafModel.FallbackPlotPath;
            Assert.IsFalse(string.IsNullOrWhiteSpace(originalBoolFallback));
            Assert.IsFalse(string.IsNullOrWhiteSpace(originalIntFallback));
            Assert.IsFalse(boolNode.LeafModel.HasUserPlotLabel);
            Assert.IsFalse(intNode.LeafModel.HasUserPlotLabel);
            Assert.AreEqual("Unknown plot variable", floatOperand.DisplayTitle);

            // Set semantic label with a dot (must NOT be split like a BioWare dotted path)
            nodeVm.SetPlotSemanticLabel(boolNode.LeafModel, "Dr. Jack died in ME2", tempDir);
            Assert.IsTrue(boolNode.LeafModel.HasUserPlotLabel);
            Assert.AreEqual("Dr. Jack died in ME2", boolNode.LeafModel.DisplayTitle);
            Assert.AreEqual(originalBoolFallback, boolNode.LeafModel.DisplaySubtitle);
            Assert.AreEqual("Dr. Jack died in ME2", boolNode.LeafModel.PlotPath);

            // Setting label on int leaf also updates the PlotRefExpressionViewModel referencing the same int AND GraphRoot
            nodeVm.SetPlotSemanticLabel(intNode.LeafModel, "Priority Citadel II Completed", tempDir);
            Assert.AreEqual("Priority Citadel II Completed", intNode.LeafModel.DisplayTitle);
            Assert.AreEqual(originalIntFallback, intNode.LeafModel.DisplaySubtitle);
            Assert.AreEqual("Priority Citadel II Completed", intOperand.DisplayTitle);
            Assert.AreEqual(originalIntFallback, intOperand.DisplaySubtitle);
            var rootIntLeaf = rootVm.RootGroup.Children.OfType<ConditionLeafViewModel>().Single(l => l.PlotIndex == 10184);
            Assert.AreEqual("Priority Citadel II Completed", rootIntLeaf.DisplayTitle);

            // Setting label on an unknown/custom float operand
            nodeVm.SetPlotSemanticLabel(floatOperand, "Custom Mod Threshold", tempDir);
            Assert.IsTrue(floatOperand.HasUserPlotLabel);
            Assert.AreEqual("Custom Mod Threshold", floatOperand.DisplayTitle);
            Assert.AreEqual(string.Empty, floatOperand.DisplaySubtitle);

            // Semantic label edits must NEVER mark conditional expression dirty or pollute undo stack
            Assert.IsFalse(graphModifiedRaised, "Setting semantic plot labels should not raise GraphModified.");
            Assert.IsFalse(nodeVm.CanUndo, "Setting semantic plot labels should not push conditional undo entries.");
            Assert.AreEqual(expr, nodeVm.GeneratedExpression);

            // Reload from disk to verify persistence
            PlotDatabases.ResetAllUserPlotLabels();
            PlotDatabases.LoadAllUserPlotLabels(tempDir);
            Assert.IsTrue(PlotDatabases.TryGetUserBoolLabel(197, MEGame.LE3, out string reloadedBool));
            Assert.AreEqual("Dr. Jack died in ME2", reloadedBool);
            Assert.IsTrue(PlotDatabases.TryGetUserIntLabel(10184, MEGame.LE3, out string reloadedInt));
            Assert.AreEqual("Priority Citadel II Completed", reloadedInt);
            Assert.IsTrue(PlotDatabases.TryGetUserFloatLabel(999123, MEGame.LE3, out string reloadedFloat));
            Assert.AreEqual("Custom Mod Threshold", reloadedFloat);

            // Clear label reverts to BioWare fallback path
            nodeVm.SetPlotSemanticLabel(boolNode.LeafModel, "", tempDir);
            Assert.IsFalse(boolNode.LeafModel.HasUserPlotLabel);
            Assert.AreEqual(originalBoolFallback, boolNode.LeafModel.PlotPath);
            Assert.IsFalse(PlotDatabases.TryGetUserBoolLabel(197, MEGame.LE3, out _));
            Assert.IsFalse(graphModifiedRaised);
            Assert.IsFalse(nodeVm.CanUndo);
        }
        finally
        {
            PlotDatabases.ResetAllUserPlotLabels();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void NodeView_RendersSemanticLabelControlsAndContextMenuItems()
    {
        Exception threadException = null;
        var thread = new Thread(() =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"lex_nodeview_ui_labels_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            PlotDatabases.ResetAllUserPlotLabels();
            PlotDatabases.LoadAllUserPlotLabels(tempDir);

            try
            {
                const string expr = "((plot.bools[197] == Bool false) && (plot.ints[10184] != i0))";
                var rootVm = ConditionGraphRootViewModel.FromDecompiledText(expr);
                var nodeVm = new ConditionNodeGraphViewModel(rootVm);
                nodeVm.SetPlotSemanticLabel(PlotVarType.Bool, 197, "Jack dead in ME2", MEGame.LE3, tempDir);

                var view = new ConditionNodeView { DataContext = nodeVm };
                var hostWindow = new Window
                {
                    Content = view,
                    Width = 1100,
                    Height = 720,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    Left = -10000,
                    Top = -10000
                };
                try
                {
                    hostWindow.Show();
                    hostWindow.UpdateLayout();

                    ConditionVisualNode b197 = nodeVm.StartNode.StartTarget;
                    var container = (Nodify.ItemContainer)view.NodeCanvas.ItemContainerGenerator.ContainerFromItem(b197);
                    Assert.IsNotNull(container);
                    Assert.IsNotNull(container.ContextMenu);

                    var setLabelItem = container.ContextMenu.Items.OfType<System.Windows.Controls.MenuItem>()
                        .Single(m => Equals(m.Header, "Set Semantic Label..."));
                    var clearLabelItem = container.ContextMenu.Items.OfType<System.Windows.Controls.MenuItem>()
                        .Single(m => Equals(m.Header, "Clear Semantic Label"));

                    Assert.AreEqual(Visibility.Visible, setLabelItem.Visibility);
                    Assert.AreEqual(Visibility.Visible, clearLabelItem.Visibility);
                    Assert.IsTrue(b197.LeafModel.HasUserPlotLabel);

                    // Toggle inline editing state on the leaf model and verify layout updates cleanly without throwing
                    b197.LeafModel.SemanticLabelDraft = b197.LeafModel.UserPlotLabel;
                    b197.LeafModel.IsEditingSemanticLabel = true;
                    hostWindow.UpdateLayout();
                    b197.LeafModel.IsEditingSemanticLabel = false;
                    hostWindow.UpdateLayout();

                    Assert.IsFalse(nodeVm.CanUndo);
                }
                finally
                {
                    hostWindow.Close();
                }
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
            finally
            {
                PlotDatabases.ResetAllUserPlotLabels();
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.IsNull(threadException, $"NodeView semantic label UI test failed: {threadException}");
    }

    [TestMethod]
    public void ExpressionCompare_AddSwitchRemoveSwapAndUndoRedoWorkCleanly()
    {
        var rootVm = ConditionGraphRootViewModel.FromDecompiledText("Bool false");
        var nodeVm = new ConditionNodeGraphViewModel(rootVm);

        // Replace starter literal with a new Expression Compare node
        ConditionVisualNode exprNode = nodeVm.AddConditionNode(ConditionNodeKind.Expression, attachFromPin: nodeVm.StartNode.StartOutPin, spliceExistingTarget: false);
        Assert.IsNotNull(exprNode.ComparisonModel);
        ConditionComparisonViewModel cmp = exprNode.ComparisonModel;

        // Default Node View Expression Compare starts ready to compare two plot variables
        Assert.AreEqual(ExpressionKind.Plot, cmp.LeftKind);
        Assert.AreEqual(ExpressionKind.Plot, cmp.RightKind);
        Assert.AreEqual("(plot.ints[0] == plot.ints[0])", nodeVm.GeneratedExpression);

        // Configure both plot variables and operator
        ((PlotRefExpressionViewModel)cmp.LeftSide).PlotIndex = 10165;
        ((PlotRefExpressionViewModel)cmp.RightSide).PlotIndex = 10269;
        cmp.Operator = ComparisonOperator.NotEqual;
        Assert.AreEqual("(plot.ints[10165] != plot.ints[10269])", nodeVm.GeneratedExpression);

        // Add another element (Literal) to the left side -> wraps into Arithmetic (plot.ints[10165] + i0)
        nodeVm.AddElementToComparisonSide(cmp, isRightSide: false, ExpressionKind.Literal);
        Assert.IsTrue(cmp.IsLeftArithmetic);
        var leftArith = (ArithmeticExpressionViewModel)cmp.LeftSide;
        Assert.HasCount(2, leftArith.Operands);
        ((LiteralExpressionViewModel)leftArith.Operands[1]).Value = "i2";
        Assert.AreEqual("((plot.ints[10165] + i2) != plot.ints[10269])", nodeVm.GeneratedExpression);

        // Add a 3rd element (Plot) to the arithmetic expression and verify newly subscribed operand edits propagate
        nodeVm.AddArithmeticOperand(leftArith, ExpressionKind.Plot);
        Assert.HasCount(3, leftArith.Operands);
        ((PlotRefExpressionViewModel)leftArith.Operands[2]).PlotIndex = 500;
        Assert.AreEqual("((plot.ints[10165] + i2 + plot.ints[500]) != plot.ints[10269])", nodeVm.GeneratedExpression);

        // Change operand kind inside arithmetic (3rd operand Plot -> Literal)
        nodeVm.SetArithmeticOperandKind(leftArith, leftArith.Operands[2], ExpressionKind.Literal);
        ((LiteralExpressionViewModel)leftArith.Operands[2]).Value = "i5";
        Assert.AreEqual("((plot.ints[10165] + i2 + i5) != plot.ints[10269])", nodeVm.GeneratedExpression);

        // Remove 3rd operand -> remains 2-operand arithmetic
        nodeVm.RemoveArithmeticOperand(cmp, leftArith, leftArith.Operands[2]);
        Assert.IsTrue(cmp.IsLeftArithmetic);
        Assert.HasCount(2, leftArith.Operands);
        Assert.AreEqual("((plot.ints[10165] + i2) != plot.ints[10269])", nodeVm.GeneratedExpression);

        // Verify compiles cleanly to .cnd bytecode
        byte[] compiled = ME3ConditionalsCompiler.Compile(nodeVm.GeneratedExpression);
        Assert.IsGreaterThan(0, compiled.Length);

        // Remove 2nd operand from 2-operand arithmetic -> cleanly unwraps back to single PlotRef
        nodeVm.RemoveArithmeticOperand(cmp, leftArith, leftArith.Operands[1]);
        Assert.IsFalse(cmp.IsLeftArithmetic);
        Assert.AreEqual(ExpressionKind.Plot, cmp.LeftKind);
        Assert.AreEqual("(plot.ints[10165] != plot.ints[10269])", nodeVm.GeneratedExpression);

        // Undo restores the 2-operand arithmetic!
        Assert.IsTrue(nodeVm.Undo());
        exprNode = nodeVm.StartNode.StartTarget;
        Assert.IsTrue(exprNode.ComparisonModel.IsLeftArithmetic);
        Assert.AreEqual("((plot.ints[10165] + i2) != plot.ints[10269])", nodeVm.GeneratedExpression);

        // Redo re-applies the unwrap
        Assert.IsTrue(nodeVm.Redo());
        exprNode = nodeVm.StartNode.StartTarget;
        Assert.IsFalse(exprNode.ComparisonModel.IsLeftArithmetic);
        Assert.AreEqual("(plot.ints[10165] != plot.ints[10269])", nodeVm.GeneratedExpression);

        // Swap left and right sides
        nodeVm.SwapComparisonSides(exprNode.ComparisonModel);
        Assert.AreEqual("(plot.ints[10269] != plot.ints[10165])", nodeVm.GeneratedExpression);

        // Reset right side from Plot -> Literal, then switch back to Plot
        nodeVm.ResetComparisonSide(exprNode.ComparisonModel, isRightSide: true);
        Assert.AreEqual(ExpressionKind.Literal, exprNode.ComparisonModel.RightKind);
        Assert.IsFalse(exprNode.ComparisonModel.CanResetRight);
        Assert.AreEqual("(plot.ints[10269] != i0)", nodeVm.GeneratedExpression);

        nodeVm.SetComparisonSideKind(exprNode.ComparisonModel, isRightSide: true, ExpressionKind.Plot);
        Assert.AreEqual(ExpressionKind.Plot, exprNode.ComparisonModel.RightKind);
        Assert.IsTrue(exprNode.ComparisonModel.CanResetRight);
        Assert.AreEqual("(plot.ints[10269] != plot.ints[0])", nodeVm.GeneratedExpression);
    }

    [TestMethod]
    public void NodeView_RendersExpressionCompareControlsAndArithmeticOperandsCleanly()
    {
        Exception threadException = null;
        var thread = new Thread(() =>
        {
            try
            {
                const string expr = "(((plot.ints[10165] + i2) != plot.ints[10269]) && (plot.ints[100] == plot.ints[200]))";
                var rootVm = ConditionGraphRootViewModel.FromDecompiledText(expr);
                var nodeVm = new ConditionNodeGraphViewModel(rootVm);

                var view = new ConditionNodeView { DataContext = nodeVm };
                var hostWindow = new Window
                {
                    Content = view,
                    Width = 1100,
                    Height = 720,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    Left = -10000,
                    Top = -10000
                };
                try
                {
                    hostWindow.Show();
                    hostWindow.UpdateLayout();

                    ConditionVisualNode firstCmp = nodeVm.StartNode.StartTarget;
                    Assert.IsTrue(firstCmp.IsComparison);
                    Assert.IsTrue(firstCmp.ComparisonModel.IsLeftArithmetic);

                    // Exercise adding and removing an operand while WPF templates are live-bound
                    var arith = (ArithmeticExpressionViewModel)firstCmp.ComparisonModel.LeftSide;
                    nodeVm.AddArithmeticOperand(arith, ExpressionKind.Plot);
                    hostWindow.UpdateLayout();
                    Assert.HasCount(3, arith.Operands);

                    nodeVm.RemoveArithmeticOperand(firstCmp.ComparisonModel, arith, arith.Operands[2]);
                    hostWindow.UpdateLayout();
                    Assert.HasCount(2, arith.Operands);

                    nodeVm.RemoveArithmeticOperand(firstCmp.ComparisonModel, arith, arith.Operands[1]);
                    hostWindow.UpdateLayout();
                    Assert.IsFalse(firstCmp.ComparisonModel.IsLeftArithmetic);
                }
                finally
                {
                    hostWindow.Close();
                }
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.IsNull(threadException, $"NodeView Expression Compare UI test failed: {threadException}");
    }
}
