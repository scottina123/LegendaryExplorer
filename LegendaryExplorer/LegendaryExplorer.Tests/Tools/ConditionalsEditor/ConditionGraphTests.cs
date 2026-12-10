using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using LegendaryExplorer.Tools.ConditionalsEditor.GraphView;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.ConditionalsEditor;

[TestClass]
public class ConditionGraphTests
{
    [TestMethod]
    public void NegatedNestedGroupsParseSerializeAndCompileRoundTrip()
    {
        // Mirrors vanilla LE3 Conditionals.cnd #2592 (Chakwas_in_med)
        const string expr =
            "((((plot.ints[10178] != i0) && (plot.ints[10179] == i0)) == false) && " +
            "((((plot.ints[10676] == i0) || (plot.ints[10676] == plot.ints[10165])) && " +
            "(plot.ints[10456] != i0) && (plot.ints[10165] > plot.ints[10456])) == false) && " +
            "(plot.bools[19181] == Bool true))";

        var vm = ConditionGraphRootViewModel.FromDecompiledText(expr);

        Assert.IsTrue(vm.IsFullyParsed);
        Assert.IsFalse(vm.RootGroup.IsNegated);
        Assert.AreEqual(LogicalOperator.And, vm.RootGroup.LogicalOperator);
        Assert.HasCount(3, vm.RootGroup.Children);

        // First child: negated AND group with two int leaves
        var child0 = vm.RootGroup.Children[0] as ConditionGroupViewModel;
        Assert.IsNotNull(child0, "First negated nested group should parse as ConditionGroupViewModel.");
        Assert.IsTrue(child0.IsNegated);
        Assert.AreEqual(LogicalOperator.And, child0.LogicalOperator);
        Assert.HasCount(2, child0.Children);

        // Second child: negated AND group containing nested OR group and plot-to-plot comparison
        var child1 = vm.RootGroup.Children[1] as ConditionGroupViewModel;
        Assert.IsNotNull(child1, "Second negated nested group should parse as ConditionGroupViewModel.");
        Assert.IsTrue(child1.IsNegated);
        Assert.AreEqual(LogicalOperator.And, child1.LogicalOperator);
        Assert.HasCount(3, child1.Children);

        var innerOr = child1.Children[0] as ConditionGroupViewModel;
        Assert.IsNotNull(innerOr);
        Assert.IsFalse(innerOr.IsNegated);
        Assert.AreEqual(LogicalOperator.Or, innerOr.LogicalOperator);
        Assert.IsInstanceOfType<ConditionComparisonViewModel>(innerOr.Children[1]);

        Assert.IsTrue(vm.TryValidate(out string validationError), validationError);
        Assert.AreEqual(expr, vm.Serialize());

        byte[] compiled = ME3ConditionalsCompiler.Compile(vm.Serialize());
        string decompiled = new CNDFile.ConditionalEntry { Data = compiled }.Decompile();
        Assert.AreEqual(expr, decompiled);
    }

    [TestMethod]
    public void TopLevelNegatedGroupAndDoubleNegationRoundTrip()
    {
        const string topNegated = "(((plot.bools[10] == Bool true) && (plot.bools[20] == Bool false)) == false)";
        var vm1 = ConditionGraphRootViewModel.FromDecompiledText(topNegated);
        Assert.IsTrue(vm1.RootGroup.IsNegated);
        Assert.AreEqual(LogicalOperator.And, vm1.RootGroup.LogicalOperator);
        Assert.HasCount(2, vm1.RootGroup.Children);
        Assert.AreEqual(topNegated, vm1.Serialize());

        byte[] compiled1 = ME3ConditionalsCompiler.Compile(vm1.Serialize());
        Assert.AreEqual(topNegated, new CNDFile.ConditionalEntry { Data = compiled1 }.Decompile());

        const string doubleNegated = "((((plot.bools[10] == Bool true) && (plot.bools[20] == Bool false)) == false) == false)";
        var vm2 = ConditionGraphRootViewModel.FromDecompiledText(doubleNegated);
        Assert.IsTrue(vm2.RootGroup.IsNegated);
        Assert.HasCount(1, vm2.RootGroup.Children);
        var inner = vm2.RootGroup.Children[0] as ConditionGroupViewModel;
        Assert.IsNotNull(inner);
        Assert.IsTrue(inner.IsNegated);
        Assert.AreEqual(doubleNegated, vm2.Serialize());

        byte[] compiled2 = ME3ConditionalsCompiler.Compile(vm2.Serialize());
        Assert.AreEqual(doubleNegated, new CNDFile.ConditionalEntry { Data = compiled2 }.Decompile());
    }

    [TestMethod]
    public void ExplicitBoolFalseNegatedNestedGroupParsesAsNegatedGroupAndRoundTrips()
    {
        // Mirrors vanilla LE3 Conditionals.cnd #2523
        const string expr =
            "((plot.ints[10213] <= i0) && " +
            "(((plot.bools[20674] == Bool true) && (plot.ints[10167] > i0) && " +
            "(plot.bools[19211] == Bool false) && (plot.bools[19214] == Bool false)) == Bool false) && " +
            "(plot.bools[21942] == Bool false))";

        var vm = ConditionGraphRootViewModel.FromDecompiledText(expr);
        Assert.HasCount(3, vm.RootGroup.Children);

        var negatedGroup = vm.RootGroup.Children[1] as ConditionGroupViewModel;
        Assert.IsNotNull(negatedGroup, "Nested group compared to Bool false should parse as a negated ConditionGroupViewModel.");
        Assert.IsTrue(negatedGroup.IsNegated);
        Assert.AreEqual(LogicalOperator.And, negatedGroup.LogicalOperator);
        Assert.HasCount(4, negatedGroup.Children);

        Assert.AreEqual(expr, vm.Serialize());

        byte[] compiled = ME3ConditionalsCompiler.Compile(vm.Serialize());
        Assert.AreEqual(expr, new CNDFile.ConditionalEntry { Data = compiled }.Decompile());
    }

    [TestMethod]
    public void PlotToPlotComparisonsPreserveBothPlotReferences()
    {
        const string expr =
            "((plot.bools[17668] == plot.bools[17675]) && " +
            "(plot.ints[10207] < plot.ints[10165]) && " +
            "(plot.floats[100] >= plot.floats[200]))";

        var vm = ConditionGraphRootViewModel.FromDecompiledText(expr);
        Assert.HasCount(3, vm.RootGroup.Children);

        foreach (var child in vm.RootGroup.Children)
        {
            var cmp = child as ConditionComparisonViewModel;
            Assert.IsNotNull(cmp, "Plot-to-plot comparisons must parse as ConditionComparisonViewModel.");
            Assert.IsInstanceOfType<PlotRefExpressionViewModel>(cmp.LeftSide);
            Assert.IsInstanceOfType<PlotRefExpressionViewModel>(cmp.RightSide);
        }

        Assert.AreEqual(expr, vm.Serialize());

        byte[] compiled = ME3ConditionalsCompiler.Compile(vm.Serialize());
        Assert.AreEqual(expr, new CNDFile.ConditionalEntry { Data = compiled }.Decompile());
    }

    [TestMethod]
    public void ConstantBoolLiteralsDoNotCorruptToPlotBoolZero()
    {
        var vmTrue = ConditionGraphRootViewModel.FromDecompiledText("Bool true");
        Assert.HasCount(1, vmTrue.RootGroup.Children);
        var litTrue = vmTrue.RootGroup.Children[0] as ConditionBoolLiteralViewModel;
        Assert.IsNotNull(litTrue);
        Assert.IsTrue(litTrue.Value);
        Assert.AreEqual("Bool true", vmTrue.Serialize());

        var vmFalse = ConditionGraphRootViewModel.FromDecompiledText("Bool false");
        var litFalse = vmFalse.RootGroup.Children[0] as ConditionBoolLiteralViewModel;
        Assert.IsNotNull(litFalse);
        Assert.IsFalse(litFalse.Value);
        Assert.AreEqual("Bool false", vmFalse.Serialize());

        const string nested = "(Bool false && (plot.ints[10375] == i0))";
        var vmNested = ConditionGraphRootViewModel.FromDecompiledText(nested);
        Assert.IsInstanceOfType<ConditionBoolLiteralViewModel>(vmNested.RootGroup.Children[0]);
        Assert.AreEqual(nested, vmNested.Serialize());
    }

    [TestMethod]
    public void UnaryMinusIntExpressionDecompilesParsesAndRecompilesByteExact()
    {
        // Vanilla DLC_EXP_Pack002 #3138: (plot.ints[10796] <= (-i6))
        byte[] vanillaBytes =
        [
            0x50, 0x0A, 0x02, 0x00, 0x04, 0x00, 0x09, 0x00,
            0x61, 0x2C, 0x2A, 0x00, 0x00,
            0x51, 0x01, 0x01, 0x00, 0x02, 0x00, 0x11, 0x06, 0x00, 0x00, 0x00
        ];

        string decompiled = new CNDFile.ConditionalEntry { Data = vanillaBytes }.Decompile();
        Assert.AreEqual("(plot.ints[10796] <= (-i6))", decompiled);

        var vm = ConditionGraphRootViewModel.FromDecompiledText(decompiled);
        Assert.HasCount(1, vm.RootGroup.Children);
        var cmp = vm.RootGroup.Children[0] as ConditionComparisonViewModel;
        Assert.IsNotNull(cmp);
        var arith = cmp.RightSide as ArithmeticExpressionViewModel;
        Assert.IsNotNull(arith);
        Assert.AreEqual(ArithmeticOperator.Subtract, arith.Operator);
        Assert.HasCount(1, arith.Operands);
        Assert.AreEqual("i6", ((LiteralExpressionViewModel)arith.Operands[0]).Value);

        Assert.AreEqual(decompiled, vm.Serialize());

        byte[] recompiled = ME3ConditionalsCompiler.Compile(vm.Serialize());
        CollectionAssert.AreEqual(vanillaBytes, recompiled);
    }

    [TestMethod]
    public void NegativeArgAndBinaryArithmeticParseWithoutFalseSplitting()
    {
        const string argExpr = "(plot.ints[10296] == a-1)";
        var argVm = ConditionGraphRootViewModel.FromDecompiledText(argExpr);
        var argCmp = argVm.RootGroup.Children[0] as ConditionComparisonViewModel;
        Assert.IsNotNull(argCmp);
        Assert.IsInstanceOfType<LiteralExpressionViewModel>(argCmp.RightSide);
        Assert.AreEqual("a-1", ((LiteralExpressionViewModel)argCmp.RightSide).Value);
        Assert.AreEqual(argExpr, argVm.Serialize());

        const string subExpr = "((plot.ints[10] - plot.ints[20]) >= i5)";
        var subVm = ConditionGraphRootViewModel.FromDecompiledText(subExpr);
        var subCmp = subVm.RootGroup.Children[0] as ConditionComparisonViewModel;
        Assert.IsNotNull(subCmp);
        var subArith = subCmp.LeftSide as ArithmeticExpressionViewModel;
        Assert.IsNotNull(subArith);
        Assert.AreEqual(ArithmeticOperator.Subtract, subArith.Operator);
        Assert.HasCount(2, subArith.Operands);
        Assert.AreEqual(subExpr, subVm.Serialize());

        byte[] compiled = ME3ConditionalsCompiler.Compile(subExpr);
        Assert.AreEqual(subExpr, new CNDFile.ConditionalEntry { Data = compiled }.Decompile());
    }

    [TestMethod]
    public void FunctionExpressionsInComparisonsAndStandaloneCompileCleanly()
    {
        const string cmpFunc = "(Function :InFullDecisionMode Value:0 == Bool true)";
        var vm = ConditionGraphRootViewModel.FromDecompiledText(cmpFunc);
        var cmp = vm.RootGroup.Children[0] as ConditionComparisonViewModel;
        Assert.IsNotNull(cmp);
        var funcExpr = cmp.LeftSide as FunctionExpressionViewModel;
        Assert.IsNotNull(funcExpr);
        Assert.AreEqual("InFullDecisionMode", funcExpr.FunctionName);
        Assert.AreEqual(0, funcExpr.Value);
        Assert.AreEqual(cmpFunc, vm.Serialize());

        // Standalone function and function as last operand of group
        const string standalone = "Function :InPlayerParty Value:4";
        byte[] standaloneBytes = ME3ConditionalsCompiler.Compile(standalone);
        Assert.AreEqual(standalone, new CNDFile.ConditionalEntry { Data = standaloneBytes }.Decompile());

        const string lastOperand = "((plot.bools[100] == Bool true) && Function :InPlayerParty Value:4)";
        byte[] lastOpBytes = ME3ConditionalsCompiler.Compile(lastOperand);
        Assert.AreEqual(lastOperand, new CNDFile.ConditionalEntry { Data = lastOpBytes }.Decompile());
    }

    [TestMethod]
    public void UnparenthesizedAndMixedPrecedenceLogicalExpressionsParseIntoNestedGroups()
    {
        const string expr = "(plot.bools[1] == Bool true) || (plot.bools[2] == Bool true) && (plot.bools[3] == Bool true)";
        var vm = ConditionGraphRootViewModel.FromDecompiledText(expr);

        Assert.AreEqual(LogicalOperator.Or, vm.RootGroup.LogicalOperator);
        Assert.HasCount(2, vm.RootGroup.Children);
        Assert.IsInstanceOfType<ConditionLeafViewModel>(vm.RootGroup.Children[0]);
        var andGroup = vm.RootGroup.Children[1] as ConditionGroupViewModel;
        Assert.IsNotNull(andGroup);
        Assert.AreEqual(LogicalOperator.And, andGroup.LogicalOperator);
        Assert.HasCount(2, andGroup.Children);

        Assert.AreEqual(
            "((plot.bools[1] == Bool true) || ((plot.bools[2] == Bool true) && (plot.bools[3] == Bool true)))",
            vm.Serialize());
    }

    [TestMethod]
    public void TryValidateAllowsSingleChildNegatedNestedGroupAndRejectsEmptyOrNonNegatedSingleChild()
    {
        // Single child inside negated nested group is valid: ((plot.ints[1] == i2) == false)
        var validNeg = ConditionGraphRootViewModel.FromDecompiledText("((plot.bools[1] == Bool true) && ((plot.ints[2] == i3) == false))");
        Assert.IsTrue(validNeg.TryValidate(out string err1), err1);

        // Single child inside non-negated nested group is invalid
        var invalidSub = new ConditionGraphRootViewModel { RootGroup = new ConditionGroupViewModel() };
        var nested = new ConditionGroupViewModel { Parent = invalidSub.RootGroup, IsNegated = false };
        nested.Children.Add(ConditionLeafViewModel.Create(PlotVarType.Bool, 1, ComparisonOperator.Equal, true, "0", nested));
        invalidSub.RootGroup.Children.Add(nested);
        Assert.IsFalse(invalidSub.TryValidate(out _));

        // Empty negated root group is invalid
        var emptyNegRoot = new ConditionGraphRootViewModel
        {
            RootGroup = new ConditionGroupViewModel { IsNegated = true }
        };
        Assert.IsFalse(emptyNegRoot.TryValidate(out _));
    }

    [TestMethod]
    public void DragDropSupportsRootTargetBlocksCyclesAndReordersAccurately()
    {
        var vm = ConditionGraphRootViewModel.FromDecompiledText(
            "((plot.bools[1] == Bool true) && ((plot.bools[2] == Bool true) || (plot.bools[3] == Bool true)) && (plot.bools[4] == Bool true))");

        var root = vm.RootGroup;
        var leaf1 = root.Children[0];
        var subGroup = (ConditionGroupViewModel)root.Children[1];
        var leaf2 = subGroup.Children[0];
        var leaf4 = root.Children[2];

        // ResolveTargetGroup must work for both ConditionGraphRootViewModel and ConditionGroupViewModel
        Assert.AreSame(root, ConditionDragDropBehavior.ResolveTargetGroup(vm));
        Assert.AreSame(subGroup, ConditionDragDropBehavior.ResolveTargetGroup(subGroup));

        // Nested child group inside subGroup
        var deepGroup = new ConditionGroupViewModel { LogicalOperator = LogicalOperator.And, Parent = subGroup };
        subGroup.Children.Add(deepGroup);

        // Cannot drop a group onto itself or its own descendant
        Assert.IsFalse(ConditionDragDropBehavior.CanDropNode(subGroup, subGroup));
        Assert.IsFalse(ConditionDragDropBehavior.CanDropNode(subGroup, deepGroup));

        // CAN drop a nested group up into its parent/ancestor
        Assert.IsTrue(ConditionDragDropBehavior.CanDropNode(deepGroup, root));
        Assert.IsTrue(ConditionDragDropBehavior.CanDropNode(deepGroup, subGroup));

        // Move deepGroup out to root
        Assert.IsTrue(ConditionDragDropBehavior.MoveNode(deepGroup, root, 0));
        Assert.AreSame(root, deepGroup.Parent);
        Assert.AreSame(deepGroup, root.Children[0]);

        // Reorder leaf1 after leaf4 inside root (same-group forward move)
        int leaf1Idx = root.Children.IndexOf(leaf1);
        Assert.IsTrue(ConditionDragDropBehavior.MoveNode(leaf1, root, root.Children.Count));
        Assert.AreSame(leaf1, root.Children[^1]);
        Assert.AreNotEqual(leaf1Idx, root.Children.IndexOf(leaf1));

        // Move leaf2 from subGroup out to root
        Assert.IsTrue(ConditionDragDropBehavior.MoveNode(leaf2, root, 1));
        Assert.AreSame(root, leaf2.Parent);
        Assert.AreSame(leaf2, root.Children[1]);
    }

    [STATestMethod]
    public void ConditionGraphViewRendersNegatedNestedGroupsAndStronglyTypedBoolComboBoxes()
    {
        const string expr =
            "((((plot.ints[10178] != i0) && (plot.ints[10179] == i0)) == false) && " +
            "(plot.bools[19181] == Bool true) && Bool false)";
        var vm = ConditionGraphRootViewModel.FromDecompiledText(expr);

        var view = new ConditionGraphView { DataContext = vm, Width = 900, Height = 600 };
        view.Measure(new Size(900, 600));
        view.Arrange(new Rect(0, 0, 900, 600));
        view.UpdateLayout();

        int checkedNotToggles = 0;
        int boolComboBoxesWithBoolSelection = 0;

        void Walk(DependencyObject current)
        {
            if (current is ToggleButton tb && Equals(tb.Content, "NOT") && tb.IsChecked == true)
            {
                checkedNotToggles++;
            }
            if (current is ComboBox cb && cb.SelectedItem is bool)
            {
                boolComboBoxesWithBoolSelection++;
            }

            int count = VisualTreeHelper.GetChildrenCount(current);
            for (int i = 0; i < count; i++)
            {
                Walk(VisualTreeHelper.GetChild(current, i));
            }
        }

        Walk(view);

        Assert.AreEqual(1, checkedNotToggles, "Expected exactly one checked NOT toggle for the negated nested group.");
        Assert.IsGreaterThanOrEqualTo(2, boolComboBoxesWithBoolSelection, "Expected strongly-typed bool ComboBoxes for both the bool leaf and bool literal.");
    }
}
