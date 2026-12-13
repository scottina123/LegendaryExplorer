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
