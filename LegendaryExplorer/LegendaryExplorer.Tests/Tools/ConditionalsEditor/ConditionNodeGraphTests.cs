using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using LegendaryExplorer.Tools.ConditionalsEditor.GraphView;
using LegendaryExplorer.Tools.ConditionalsEditor.NodeView;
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
}
