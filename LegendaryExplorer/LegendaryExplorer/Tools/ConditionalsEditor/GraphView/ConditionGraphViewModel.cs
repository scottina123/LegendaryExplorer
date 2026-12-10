using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.PlotElements;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.Tools.ConditionalsEditor.GraphView
{
    /// <summary>
    /// Represents a plot variable type in a condition.
    /// </summary>
    public enum PlotVarType
    {
        Bool,
        Int,
        Float
    }

    /// <summary>
    /// Represents a comparison operator.
    /// </summary>
    public enum ComparisonOperator
    {
        Equal,
        NotEqual,
        LessThan,
        LessOrEqual,
        GreaterThan,
        GreaterOrEqual
    }

    /// <summary>
    /// Represents a logical operator for groups.
    /// </summary>
    public enum LogicalOperator
    {
        And,
        Or
    }

    /// <summary>
    /// Represents an arithmetic operator in an expression.
    /// </summary>
    public enum ArithmeticOperator
    {
        Add,
        Subtract,
        Multiply,
        Divide
    }

    /// <summary>
    /// Base class for items in the condition graph tree.
    /// </summary>
    public abstract class ConditionNodeViewModel : NotifyPropertyChangedBase
    {
        private ConditionGroupViewModel _parent;
        public ConditionGroupViewModel Parent
        {
            get => _parent;
            set => SetProperty(ref _parent, value);
        }

        /// <summary>
        /// Serializes this node back to the text format understood by <see cref="ME3ConditionalsCompiler"/>.
        /// </summary>
        public abstract string Serialize();

        /// <summary>
        /// Produces a structural signature used for dirty-state detection in Graph View.
        /// Distinguishes structural edits (such as empty nested groups or negation toggles)
        /// even when <see cref="Serialize"/> produces identical text.
        /// </summary>
        public virtual string GetStateSignature() => $"{GetType().Name}:{Serialize()}";
    }

    /// <summary>
    /// ViewModel for a single leaf condition (e.g. plot.bools[123], plot.ints[456] == i5).
    /// </summary>
    public class ConditionLeafViewModel : ConditionNodeViewModel
    {
        private PlotVarType _plotType;
        public PlotVarType PlotType
        {
            get => _plotType;
            set
            {
                if (SetProperty(ref _plotType, value))
                {
                    OnPropertyChanged(nameof(IsBoolType));
                    OnPropertyChanged(nameof(IsNumericType));
                    UpdatePlotPath();
                    // Reset value defaults on type change
                    if (value == PlotVarType.Bool)
                    {
                        BoolValue = true;
                        Operator = ComparisonOperator.Equal;
                    }
                    else
                    {
                        NumericValue = "0";
                    }
                }
            }
        }

        private int _plotIndex;
        public int PlotIndex
        {
            get => _plotIndex;
            set
            {
                if (SetProperty(ref _plotIndex, value))
                {
                    UpdatePlotPath();
                }
            }
        }

        private string _plotPath;
        public string PlotPath
        {
            get => _plotPath;
            set => SetProperty(ref _plotPath, value);
        }

        private ComparisonOperator _operator = ComparisonOperator.Equal;
        public ComparisonOperator Operator
        {
            get => _operator;
            set => SetProperty(ref _operator, value);
        }

        private bool _boolValue = true;
        public bool BoolValue
        {
            get => _boolValue;
            set => SetProperty(ref _boolValue, value);
        }

        private string _numericValue = "0";
        public string NumericValue
        {
            get => _numericValue;
            set => SetProperty(ref _numericValue, value);
        }

        public bool IsBoolType => PlotType == PlotVarType.Bool;
        public bool IsNumericType => PlotType != PlotVarType.Bool;

        public ICommand DeleteCommand { get; }

        public ConditionLeafViewModel()
        {
            DeleteCommand = new GenericCommand(Delete);
        }

        /// <summary>
        /// Factory method that sets all fields directly, bypassing <see cref="SetProperty{T}"/>
        /// to avoid default-value equality checks dropping the assignment.
        /// Call this instead of using object initializers from the parser.
        /// </summary>
        public static ConditionLeafViewModel Create(PlotVarType plotType, int plotIndex,
            ComparisonOperator op, bool boolValue, string numericValue,
            ConditionGroupViewModel parent)
        {
            var vm = new ConditionLeafViewModel();
            vm._plotType = plotType;
            vm._plotIndex = plotIndex;
            vm._operator = op;
            vm._boolValue = boolValue;
            vm._numericValue = numericValue;
            vm.Parent = parent;
            vm.UpdatePlotPath();
            return vm;
        }

        private void Delete()
        {
            Parent?.Children.Remove(this);
        }

        private void UpdatePlotPath()
        {
            PlotElement element = PlotType switch
            {
                PlotVarType.Bool => PlotDatabases.FindPlotBoolByID(_plotIndex, MEGame.LE3),
                PlotVarType.Int => PlotDatabases.FindPlotIntByID(_plotIndex, MEGame.LE3),
                PlotVarType.Float => PlotDatabases.FindPlotFloatByID(_plotIndex, MEGame.LE3),
                _ => null
            };
            PlotPath = element?.Path;
        }

        public override string Serialize()
        {
            string plotRef = PlotType switch
            {
                PlotVarType.Bool => $"plot.bools[{PlotIndex}]",
                PlotVarType.Int => $"plot.ints[{PlotIndex}]",
                PlotVarType.Float => $"plot.floats[{PlotIndex}]",
                _ => $"plot.bools[{PlotIndex}]"
            };

            if (PlotType == PlotVarType.Bool)
            {
                // Always use expression form to preserve original bytecode structure.
                // Bare "plot.bools[x]" compiles to a table lookup (0x60), while
                // "(plot.bools[x] == Bool true)" compiles to an expression (0x50).
                // Using expression form ensures round-trip fidelity.
                string boolStr = BoolValue ? "true" : "false";
                return $"({plotRef} {OperatorToString(Operator)} Bool {boolStr})";
            }
            else
            {
                string valPrefix = PlotType == PlotVarType.Float ? "f" : "i";
                return $"({plotRef} {OperatorToString(Operator)} {valPrefix}{NumericValue})";
            }
        }

        private static string OperatorToString(ComparisonOperator op) => op switch
        {
            ComparisonOperator.Equal => "==",
            ComparisonOperator.NotEqual => "!=",
            ComparisonOperator.LessThan => "<",
            ComparisonOperator.LessOrEqual => "<=",
            ComparisonOperator.GreaterThan => ">",
            ComparisonOperator.GreaterOrEqual => ">=",
            _ => "=="
        };
    }

    /// <summary>
    /// ViewModel for a constant boolean literal condition ("Bool true" / "Bool false").
    /// </summary>
    public class ConditionBoolLiteralViewModel : ConditionNodeViewModel
    {
        private bool _value;
        public bool Value
        {
            get => _value;
            set => SetProperty(ref _value, value);
        }

        public ICommand DeleteCommand { get; }

        public ConditionBoolLiteralViewModel()
        {
            DeleteCommand = new GenericCommand(Delete);
        }

        public static ConditionBoolLiteralViewModel Create(bool value, ConditionGroupViewModel parent)
        {
            return new ConditionBoolLiteralViewModel
            {
                _value = value,
                Parent = parent
            };
        }

        private void Delete()
        {
            Parent?.Children.Remove(this);
        }

        public override string Serialize() => Value ? "Bool true" : "Bool false";
    }

    /// <summary>
    /// ViewModel for a complex expression that cannot be represented as a simple comparison leaf.
    /// Displays the raw expression text as read-only within the graph structure.
    /// </summary>
    public class ConditionComplexLeafViewModel : ConditionNodeViewModel
    {
        private string _rawExpression;
        public string RawExpression
        {
            get => _rawExpression;
            set => SetProperty(ref _rawExpression, value);
        }

        public ICommand DeleteCommand { get; }

        public ConditionComplexLeafViewModel()
        {
            DeleteCommand = new GenericCommand(Delete);
        }

        public static ConditionComplexLeafViewModel Create(string rawExpression, ConditionGroupViewModel parent)
        {
            return new ConditionComplexLeafViewModel
            {
                _rawExpression = rawExpression,
                Parent = parent
            };
        }

        private void Delete()
        {
            Parent?.Children.Remove(this);
        }

        public override string Serialize() => RawExpression;
    }

    /// <summary>
    /// Base class for expression-level nodes (operands in comparisons and arithmetic).
    /// </summary>
    public abstract class ExpressionNodeViewModel : NotifyPropertyChangedBase
    {
        public abstract string Serialize();
    }

    /// <summary>
    /// A plot variable reference expression: plot.bools[x], plot.ints[x], plot.floats[x].
    /// </summary>
    public class PlotRefExpressionViewModel : ExpressionNodeViewModel
    {
        private PlotVarType _plotType;
        public PlotVarType PlotType
        {
            get => _plotType;
            set
            {
                if (SetProperty(ref _plotType, value))
                {
                    UpdatePlotPath();
                }
            }
        }

        private int _plotIndex;
        public int PlotIndex
        {
            get => _plotIndex;
            set
            {
                if (SetProperty(ref _plotIndex, value))
                {
                    UpdatePlotPath();
                }
            }
        }

        private string _plotPath;
        public string PlotPath
        {
            get => _plotPath;
            set => SetProperty(ref _plotPath, value);
        }

        public static PlotRefExpressionViewModel Create(PlotVarType plotType, int plotIndex)
        {
            var vm = new PlotRefExpressionViewModel();
            vm._plotType = plotType;
            vm._plotIndex = plotIndex;
            vm.UpdatePlotPath();
            return vm;
        }

        private void UpdatePlotPath()
        {
            PlotElement element = PlotType switch
            {
                PlotVarType.Bool => PlotDatabases.FindPlotBoolByID(_plotIndex, MEGame.LE3),
                PlotVarType.Int => PlotDatabases.FindPlotIntByID(_plotIndex, MEGame.LE3),
                PlotVarType.Float => PlotDatabases.FindPlotFloatByID(_plotIndex, MEGame.LE3),
                _ => null
            };
            PlotPath = element?.Path;
        }

        public override string Serialize() => PlotType switch
        {
            PlotVarType.Bool => $"plot.bools[{PlotIndex}]",
            PlotVarType.Int => $"plot.ints[{PlotIndex}]",
            PlotVarType.Float => $"plot.floats[{PlotIndex}]",
            _ => $"plot.bools[{PlotIndex}]"
        };
    }

    /// <summary>
    /// A literal value expression: i5, f3.5, a0, Bool true, etc.
    /// </summary>
    public class LiteralExpressionViewModel : ExpressionNodeViewModel
    {
        private string _value;
        public string Value
        {
            get => _value;
            set => SetProperty(ref _value, value);
        }

        public static LiteralExpressionViewModel Create(string value)
        {
            return new LiteralExpressionViewModel { _value = value };
        }

        public override string Serialize() => Value;
    }

    /// <summary>
    /// A function call expression used as an operand in comparisons: Function :name Value:value [Tag:tag].
    /// </summary>
    public class FunctionExpressionViewModel : ExpressionNodeViewModel
    {
        private string _functionName = "";
        public string FunctionName
        {
            get => _functionName;
            set => SetProperty(ref _functionName, value);
        }

        private int _value;
        public int Value
        {
            get => _value;
            set => SetProperty(ref _value, value);
        }

        private string _tag;
        public string Tag
        {
            get => _tag;
            set
            {
                if (SetProperty(ref _tag, value))
                {
                    OnPropertyChanged(nameof(HasTag));
                }
            }
        }

        public bool HasTag => !string.IsNullOrEmpty(Tag);

        public static FunctionExpressionViewModel Create(string functionName, int value, string tag = null)
        {
            return new FunctionExpressionViewModel
            {
                _functionName = functionName,
                _value = value,
                _tag = tag
            };
        }

        public override string Serialize()
        {
            string result = $"Function :{FunctionName} Value:{Value}";
            if (!string.IsNullOrEmpty(Tag))
                result += $" Tag:{Tag}";
            return result;
        }
    }

    /// <summary>
    /// An arithmetic expression: (a + b), (a - b), (-a), (a * b), or (a / b).
    /// </summary>
    public class ArithmeticExpressionViewModel : ExpressionNodeViewModel
    {
        private ArithmeticOperator _operator;
        public ArithmeticOperator Operator
        {
            get => _operator;
            set => SetProperty(ref _operator, value);
        }

        public ObservableCollection<ExpressionNodeViewModel> Operands { get; } = new();

        public static ArithmeticExpressionViewModel Create(ArithmeticOperator op, IEnumerable<ExpressionNodeViewModel> operands)
        {
            var vm = new ArithmeticExpressionViewModel();
            vm._operator = op;
            foreach (var operand in operands)
                vm.Operands.Add(operand);
            return vm;
        }

        public override string Serialize()
        {
            if (Operator == ArithmeticOperator.Subtract && Operands.Count == 1)
            {
                return $"(-{Operands[0].Serialize()})";
            }

            string opStr = Operator switch
            {
                ArithmeticOperator.Add => " + ",
                ArithmeticOperator.Subtract => " - ",
                ArithmeticOperator.Multiply => " * ",
                ArithmeticOperator.Divide => " / ",
                _ => " + "
            };
            return "(" + string.Join(opStr, Operands.Select(o => o.Serialize())) + ")";
        }
    }

    /// <summary>
    /// A comparison condition with arbitrary expression sides.
    /// Used for complex comparisons that can't be represented by <see cref="ConditionLeafViewModel"/>.
    /// </summary>
    public class ConditionComparisonViewModel : ConditionNodeViewModel
    {
        private ExpressionNodeViewModel _leftSide;
        public ExpressionNodeViewModel LeftSide
        {
            get => _leftSide;
            set => SetProperty(ref _leftSide, value);
        }

        private ComparisonOperator _operator;
        public ComparisonOperator Operator
        {
            get => _operator;
            set => SetProperty(ref _operator, value);
        }

        private ExpressionNodeViewModel _rightSide;
        public ExpressionNodeViewModel RightSide
        {
            get => _rightSide;
            set => SetProperty(ref _rightSide, value);
        }

        public ICommand DeleteCommand { get; }

        public ConditionComparisonViewModel()
        {
            DeleteCommand = new GenericCommand(Delete);
        }

        public static ConditionComparisonViewModel Create(
            ExpressionNodeViewModel left, ComparisonOperator op, ExpressionNodeViewModel right,
            ConditionGroupViewModel parent)
        {
            return new ConditionComparisonViewModel
            {
                _leftSide = left,
                _operator = op,
                _rightSide = right,
                Parent = parent
            };
        }

        private void Delete()
        {
            Parent?.Children.Remove(this);
        }

        private static string OperatorToString(ComparisonOperator op) => op switch
        {
            ComparisonOperator.Equal => "==",
            ComparisonOperator.NotEqual => "!=",
            ComparisonOperator.LessThan => "<",
            ComparisonOperator.LessOrEqual => "<=",
            ComparisonOperator.GreaterThan => ">",
            ComparisonOperator.GreaterOrEqual => ">=",
            _ => "=="
        };

        public override string Serialize()
        {
            return $"({LeftSide.Serialize()} {OperatorToString(Operator)} {RightSide.Serialize()})";
        }
    }

    /// <summary>
    /// A function call condition: Function :name Value:value.
    /// </summary>
    public class ConditionFunctionViewModel : ConditionNodeViewModel
    {
        private string _functionName = "";
        public string FunctionName
        {
            get => _functionName;
            set => SetProperty(ref _functionName, value);
        }

        private int _value;
        public int Value
        {
            get => _value;
            set => SetProperty(ref _value, value);
        }

        private string _tag;
        public string Tag
        {
            get => _tag;
            set
            {
                if (SetProperty(ref _tag, value))
                {
                    OnPropertyChanged(nameof(HasTag));
                }
            }
        }

        public bool HasTag => !string.IsNullOrEmpty(Tag);

        public ICommand DeleteCommand { get; }

        public ConditionFunctionViewModel()
        {
            DeleteCommand = new GenericCommand(Delete);
        }

        public static ConditionFunctionViewModel Create(string functionName, int value, ConditionGroupViewModel parent, string tag = null)
        {
            return new ConditionFunctionViewModel
            {
                _functionName = functionName,
                _value = value,
                _tag = tag,
                Parent = parent
            };
        }

        private void Delete()
        {
            Parent?.Children.Remove(this);
        }

        public override string Serialize()
        {
            string result = $"Function :{FunctionName} Value:{Value}";
            if (!string.IsNullOrEmpty(Tag))
                result += $" Tag:{Tag}";
            return result;
        }
    }

    /// <summary>
    /// ViewModel for a logical group (AND/OR) containing child conditions or sub-groups.
    /// </summary>
    public class ConditionGroupViewModel : ConditionNodeViewModel
    {
        private LogicalOperator _logicalOperator = LogicalOperator.And;
        public LogicalOperator LogicalOperator
        {
            get => _logicalOperator;
            set => SetProperty(ref _logicalOperator, value);
        }

        private bool _isNegated;
        public bool IsNegated
        {
            get => _isNegated;
            set => SetProperty(ref _isNegated, value);
        }

        /// <summary>
        /// Preserves "== Bool false" (opcode 7) vs "== false" (opcode 6 unary NOT) for round-trip fidelity.
        /// </summary>
        internal bool UseExplicitBoolNegation { get; set; }

        public ObservableCollection<ConditionNodeViewModel> Children { get; } = new();

        public ICommand AddConditionCommand { get; }
        public ICommand AddExpressionCommand { get; }
        public ICommand AddFunctionCommand { get; }
        public ICommand AddGroupCommand { get; }
        public ICommand DeleteGroupCommand { get; }

        public ConditionGroupViewModel()
        {
            AddConditionCommand = new GenericCommand(AddCondition);
            AddExpressionCommand = new GenericCommand(AddExpression);
            AddFunctionCommand = new GenericCommand(AddFunction);
            AddGroupCommand = new GenericCommand(AddGroup);
            DeleteGroupCommand = new GenericCommand(DeleteGroup, CanDeleteGroup);
        }

        private void AddCondition()
        {
            var leaf = ConditionLeafViewModel.Create(PlotVarType.Bool, 0,
                ComparisonOperator.Equal, false, "0", this);
            Children.Add(leaf);
        }

        private void AddExpression()
        {
            var left = PlotRefExpressionViewModel.Create(PlotVarType.Int, 0);
            var right = LiteralExpressionViewModel.Create("i0");
            var comp = ConditionComparisonViewModel.Create(left, ComparisonOperator.Equal, right, this);
            Children.Add(comp);
        }

        private void AddFunction()
        {
            var func = ConditionFunctionViewModel.Create("", 0, this);
            Children.Add(func);
        }

        private void AddGroup()
        {
            var group = new ConditionGroupViewModel
            {
                LogicalOperator = LogicalOperator == LogicalOperator.And ? LogicalOperator.Or : LogicalOperator.And,
                Parent = this
            };
            Children.Add(group);
        }

        private void DeleteGroup()
        {
            Parent?.Children.Remove(this);
        }

        private bool CanDeleteGroup() => Parent != null;

        public override string Serialize()
        {
            if (Children.Count == 0)
                return IsNegated ? "Bool true" : "Bool false";

            string negRhs = UseExplicitBoolNegation ? "Bool false" : "false";

            if (Children.Count == 1)
            {
                string single = Children[0].Serialize();
                return IsNegated ? $"({single} == {negRhs})" : single;
            }

            string opStr = LogicalOperator == LogicalOperator.And ? " && " : " || ";
            var parts = Children.Select(c => c.Serialize());
            string combined = "(" + string.Join(opStr, parts) + ")";
            return IsNegated ? $"({combined} == {negRhs})" : combined;
        }

        public override string GetStateSignature()
        {
            string childrenSig = string.Join(",", Children.Select(c => c.GetStateSignature()));
            return $"Group({LogicalOperator},Neg={IsNegated},[{childrenSig}])";
        }

        /// <summary>
        /// Returns true if <paramref name="candidate"/> is this group or any descendant group.
        /// Used to prevent circular drag-drop.
        /// </summary>
        public bool IsOrContains(ConditionNodeViewModel candidate)
        {
            if (candidate == this) return true;
            foreach (var child in Children)
            {
                if (child == candidate) return true;
                if (child is ConditionGroupViewModel subGroup && subGroup.IsOrContains(candidate))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Root ViewModel for the condition graph view. Wraps the top-level group.
    /// </summary>
    public class ConditionGraphRootViewModel : NotifyPropertyChangedBase
    {
        private ConditionGroupViewModel _rootGroup;
        public ConditionGroupViewModel RootGroup
        {
            get => _rootGroup;
            set => SetProperty(ref _rootGroup, value);
        }

        /// <summary>
        /// When true, the decompiled text was fully parsed into the graph and
        /// can be safely serialized back. When false, the expression is too complex
        /// for the graph editor and should be displayed as read-only text.
        /// </summary>
        private bool _isFullyParsed = true;
        public bool IsFullyParsed
        {
            get => _isFullyParsed;
            set
            {
                if (SetProperty(ref _isFullyParsed, value))
                {
                    OnPropertyChanged(nameof(IsReadOnly));
                }
            }
        }

        /// <summary>
        /// Inverse of <see cref="IsFullyParsed"/> for XAML binding convenience.
        /// </summary>
        public bool IsReadOnly => !IsFullyParsed;

        /// <summary>
        /// The original decompiled text, stored for display when the graph
        /// cannot represent the expression.
        /// </summary>
        private string _rawText;
        public string RawText
        {
            get => _rawText;
            set => SetProperty(ref _rawText, value);
        }

        public ICommand AddConditionCommand { get; }
        public ICommand AddExpressionCommand { get; }
        public ICommand AddFunctionCommand { get; }
        public ICommand AddGroupCommand { get; }

        public ConditionGraphRootViewModel()
        {
            AddConditionCommand = new GenericCommand(AddConditionToRoot);
            AddExpressionCommand = new GenericCommand(AddExpressionToRoot);
            AddFunctionCommand = new GenericCommand(AddFunctionToRoot);
            AddGroupCommand = new GenericCommand(AddGroupToRoot);
        }

        private void AddConditionToRoot()
        {
            RootGroup?.AddConditionCommand.Execute(null);
        }

        private void AddExpressionToRoot()
        {
            RootGroup?.AddExpressionCommand.Execute(null);
        }

        private void AddFunctionToRoot()
        {
            RootGroup?.AddFunctionCommand.Execute(null);
        }

        private void AddGroupToRoot()
        {
            RootGroup?.AddGroupCommand.Execute(null);
        }

        /// <summary>
        /// Serializes the entire graph back to conditional text for the compiler.
        /// </summary>
        public string Serialize()
        {
            return RootGroup?.Serialize() ?? "Bool false";
        }

        /// <summary>
        /// Produces a structural signature for dirty-state comparison in Graph View.
        /// </summary>
        public string GetStateSignature()
        {
            return RootGroup?.GetStateSignature() ?? string.Empty;
        }

        public bool TryValidate(out string message)
        {
            message = null;
            if (RootGroup == null)
            {
                message = "Graph has no root group.";
                return false;
            }

            if (RootGroup.IsNegated && RootGroup.Children.Count == 0)
            {
                message = "A negated group must contain at least one condition.";
                return false;
            }

            foreach (var group in EnumerateGroups(RootGroup))
            {
                if (group.Parent != null)
                {
                    if (group.IsNegated && group.Children.Count < 1)
                    {
                        message = "All negated nested groups must contain at least one condition. Add a condition or delete the group.";
                        return false;
                    }
                    if (!group.IsNegated && group.Children.Count < 2)
                    {
                        message = "All nested groups must contain at least two conditions. Add another condition or delete the group.";
                        return false;
                    }
                }

                foreach (var child in group.Children)
                {
                    if (child is ConditionFunctionViewModel func && string.IsNullOrWhiteSpace(func.FunctionName))
                    {
                        message = "Function name cannot be empty.";
                        return false;
                    }
                    if (child is ConditionComparisonViewModel cmp &&
                        (HasEmptyFunctionName(cmp.LeftSide) || HasEmptyFunctionName(cmp.RightSide)))
                    {
                        message = "Function name cannot be empty.";
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool HasEmptyFunctionName(ExpressionNodeViewModel expr)
        {
            if (expr is FunctionExpressionViewModel func)
            {
                return string.IsNullOrWhiteSpace(func.FunctionName);
            }
            if (expr is ArithmeticExpressionViewModel arith)
            {
                return arith.Operands.Any(HasEmptyFunctionName);
            }
            return false;
        }

        private static IEnumerable<ConditionGroupViewModel> EnumerateGroups(ConditionGroupViewModel group)
        {
            yield return group;
            foreach (var child in group.Children)
            {
                if (child is ConditionGroupViewModel childGroup)
                {
                    foreach (var nested in EnumerateGroups(childGroup))
                    {
                        yield return nested;
                    }
                }
            }
        }

        /// <summary>
        /// Parses decompiled conditional text into the graph ViewModel tree.
        /// </summary>
        public static ConditionGraphRootViewModel FromDecompiledText(string text)
        {
            var root = new ConditionGraphRootViewModel();
            root.RawText = text;
            text = text.Trim();

            if (string.IsNullOrEmpty(text))
            {
                root.RootGroup = new ConditionGroupViewModel { LogicalOperator = LogicalOperator.And };
                return root;
            }

            var node = ParseNode(text, null);
            if (node is ConditionGroupViewModel group)
            {
                root.RootGroup = group;
            }
            else
            {
                // Single leaf — wrap in a group
                var wrapper = new ConditionGroupViewModel { LogicalOperator = LogicalOperator.And };
                node.Parent = wrapper;
                wrapper.Children.Add(node);
                root.RootGroup = wrapper;
            }

            return root;
        }

        private static ConditionNodeViewModel ParseNode(string text, ConditionGroupViewModel parent)
        {
            text = text.Trim();

            // Bool literal: "Bool true" / "Bool false"
            if (text.Equals("Bool true", StringComparison.OrdinalIgnoreCase))
            {
                return ConditionBoolLiteralViewModel.Create(true, parent);
            }
            if (text.Equals("Bool false", StringComparison.OrdinalIgnoreCase))
            {
                return ConditionBoolLiteralViewModel.Create(false, parent);
            }

            // Bare plot.bools[x] — treated as bool == true
            var bareBoolMatch = Regex.Match(text, @"^plot\.bools\[(-?\d+)\]$", RegexOptions.IgnoreCase);
            if (bareBoolMatch.Success)
            {
                return ConditionLeafViewModel.Create(PlotVarType.Bool,
                    int.Parse(bareBoolMatch.Groups[1].Value),
                    ComparisonOperator.Equal, true, "0", parent);
            }

            // Parenthesized expression
            if (text.StartsWith("(") && FindMatchingCloseParen(text, 0) == text.Length - 1)
            {
                string inner = text.Substring(1, text.Length - 2).Trim();

                // Try splitting by top-level && or ||
                var (parts, logicalOp) = SplitByTopLevelLogical(inner);
                if (parts != null && parts.Count > 1)
                {
                    return BuildGroupFromParts(parts, logicalOp, parent);
                }

                // Try comparison: "left op right"
                var comparison = TryParseComparison(inner, parent);
                if (comparison != null) return comparison;

                // Unary logical NOT: "(<expr> == false)" or negated parenthesized group "((<group>) == Bool false)"
                if (TryStripTrailingNegation(inner, out string negatedInner, out bool explicitBoolFalse))
                {
                    return ParseNegatedNode(negatedInner, parent, explicitBoolFalse);
                }

                // Try depth-aware comparison parsing for complex operands (e.g. plot-to-plot, functions, arithmetic expressions)
                if (TrySplitAtComparisonOperator(inner, out string cmpLeft, out string cmpOp, out string cmpRight))
                {
                    var leftExpr = ParseExpression(cmpLeft);
                    var rightExpr = ParseExpression(cmpRight);
                    return ConditionComparisonViewModel.Create(leftExpr, ParseOperator(cmpOp), rightExpr, parent);
                }

                // Try parsing inner as a node (handles extra wrapping parens)
                if (!string.IsNullOrEmpty(inner))
                {
                    var innerResult = ParseNode(inner, parent);
                    if (innerResult is not ConditionComplexLeafViewModel)
                    {
                        return innerResult;
                    }
                }

                // Inner was complex or empty — preserve outer parens for correct serialization
                return ConditionComplexLeafViewModel.Create(text, parent);
            }

            // Unparenthesized top-level && or || (e.g. typed in Text View or split from mixed operators)
            var (bareParts, bareLogicalOp) = SplitByTopLevelLogical(text);
            if (bareParts != null && bareParts.Count > 1)
            {
                return BuildGroupFromParts(bareParts, bareLogicalOp, parent);
            }

            // Unparenthesized simple comparison
            var bareSimpleComparison = TryParseComparison(text, parent);
            if (bareSimpleComparison != null) return bareSimpleComparison;

            // Unparenthesized unary logical NOT
            if (TryStripTrailingNegation(text, out string bareNegatedInner, out bool bareExplicitBoolFalse))
            {
                return ParseNegatedNode(bareNegatedInner, parent, bareExplicitBoolFalse);
            }

            // Bare plot.ints[x] != 0 (produced by decompiler for int-as-bool)
            var intNonZeroMatch = Regex.Match(text, @"^plot\.ints\[(-?\d+)\]\s*!=\s*0$", RegexOptions.IgnoreCase);
            if (intNonZeroMatch.Success)
            {
                return ConditionLeafViewModel.Create(PlotVarType.Int,
                    int.Parse(intNonZeroMatch.Groups[1].Value),
                    ComparisonOperator.NotEqual, false, "0", parent);
            }

            // Bare plot.floats[x] != 0
            var floatNonZeroMatch = Regex.Match(text, @"^plot\.floats\[(-?\d+)\]\s*!=\s*0$", RegexOptions.IgnoreCase);
            if (floatNonZeroMatch.Success)
            {
                return ConditionLeafViewModel.Create(PlotVarType.Float,
                    int.Parse(floatNonZeroMatch.Groups[1].Value),
                    ComparisonOperator.NotEqual, false, "0", parent);
            }

            // Complex comparison (e.g. (arithmetic_expr) != 0)
            if (TrySplitAtComparisonOperator(text, out string bareLeft, out string bareOp, out string bareRight))
            {
                var leftExpr = ParseExpression(bareLeft);
                var rightExpr = ParseExpression(bareRight);
                return ConditionComparisonViewModel.Create(leftExpr, ParseOperator(bareOp), rightExpr, parent);
            }

            // Function call: "Function :name Value:value" optionally with " Tag:tag"
            var funcMatch = Regex.Match(text, @"^Function\s*:\s*(\S+)\s+Value\s*:\s*(-?\d+)(?:\s+Tag\s*:\s*(\S+))?$", RegexOptions.IgnoreCase);
            if (funcMatch.Success)
            {
                string funcName = funcMatch.Groups[1].Value;
                int funcValue = int.Parse(funcMatch.Groups[2].Value);
                string tag = funcMatch.Groups[3].Success ? funcMatch.Groups[3].Value : null;
                return ConditionFunctionViewModel.Create(funcName, funcValue, parent, tag);
            }

            // Unrecognized expression — editable text fallback
            return ConditionComplexLeafViewModel.Create(text, parent);
        }

        private static ConditionGroupViewModel BuildGroupFromParts(List<string> parts, LogicalOperator logicalOp, ConditionGroupViewModel parent)
        {
            var group = new ConditionGroupViewModel
            {
                LogicalOperator = logicalOp,
                Parent = parent
            };
            foreach (var part in parts)
            {
                var child = ParseNode(part.Trim(), group);
                child.Parent = group;
                group.Children.Add(child);
            }
            return group;
        }

        private static ConditionNodeViewModel ParseNegatedNode(string innerExpr, ConditionGroupViewModel parent, bool explicitBoolFalse)
        {
            var child = ParseNode(innerExpr, parent);
            if (child is ConditionGroupViewModel childGroup && !childGroup.IsNegated)
            {
                childGroup.IsNegated = true;
                childGroup.UseExplicitBoolNegation = explicitBoolFalse;
                childGroup.Parent = parent;
                return childGroup;
            }

            var wrapper = new ConditionGroupViewModel
            {
                LogicalOperator = LogicalOperator.And,
                IsNegated = true,
                UseExplicitBoolNegation = explicitBoolFalse,
                Parent = parent
            };
            child.Parent = wrapper;
            wrapper.Children.Add(child);
            return wrapper;
        }

        /// <summary>
        /// Detects trailing unary logical NOT ("&lt;expr&gt; == false") or negated parenthesized expression
        /// ("(&lt;expr&gt;) == Bool false") at depth 0.
        /// </summary>
        private static bool TryStripTrailingNegation(string text, out string innerExpr, out bool explicitBoolFalse)
        {
            int depth = 0;
            int lastEqIndex = -1;
            for (int i = 0; i < text.Length - 1; i++)
            {
                char c = text[i];
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (depth == 0 && c == '=' && text[i + 1] == '=')
                {
                    lastEqIndex = i;
                    i++;
                }
            }

            if (lastEqIndex > 0)
            {
                string right = text.Substring(lastEqIndex + 2).Trim();
                string left = text.Substring(0, lastEqIndex).Trim();
                if (left.Length > 0)
                {
                    if (right.Equals("false", StringComparison.OrdinalIgnoreCase))
                    {
                        innerExpr = left;
                        explicitBoolFalse = false;
                        return true;
                    }
                    if (Regex.IsMatch(right, @"^Bool\s+false$", RegexOptions.IgnoreCase) &&
                        left.StartsWith("(") && FindMatchingCloseParen(left, 0) == left.Length - 1)
                    {
                        innerExpr = left;
                        explicitBoolFalse = true;
                        return true;
                    }
                }
            }

            innerExpr = null;
            explicitBoolFalse = false;
            return false;
        }

        private static ConditionNodeViewModel TryParseComparison(string inner, ConditionGroupViewModel parent)
        {
            // Bool comparison: "plot.bools[x] OP Bool true" or "plot.bools[x] OP Bool false"
            // The decompiler produces "Bool true" / "Bool false" as the RHS for bool comparisons
            var boolCompMatch = Regex.Match(inner,
                @"^plot\.bools\[(-?\d+)\]\s*(==|!=|<=|>=|<|>)\s*Bool\s+(true|false)$", RegexOptions.IgnoreCase);
            if (boolCompMatch.Success)
            {
                bool val = boolCompMatch.Groups[3].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
                var op = ParseOperator(boolCompMatch.Groups[2].Value);
                return ConditionLeafViewModel.Create(PlotVarType.Bool,
                    int.Parse(boolCompMatch.Groups[1].Value),
                    op, val, "0", parent);
            }

            // Bool comparison: "plot.bools[x] == false" (legacy/alternate format)
            var boolFalseMatch = Regex.Match(inner, @"^plot\.bools\[(-?\d+)\]\s*==\s*false$", RegexOptions.IgnoreCase);
            if (boolFalseMatch.Success)
            {
                return ConditionLeafViewModel.Create(PlotVarType.Bool,
                    int.Parse(boolFalseMatch.Groups[1].Value),
                    ComparisonOperator.Equal, false, "0", parent);
            }

            // Int comparison: "plot.ints[x] OP iVALUE" or "plot.ints[x] OP VALUE"
            var intMatch = Regex.Match(inner, @"^plot\.ints\[(-?\d+)\]\s*(==|!=|<=|>=|<|>)\s*i?(-?\d+)$", RegexOptions.IgnoreCase);
            if (intMatch.Success)
            {
                return ConditionLeafViewModel.Create(PlotVarType.Int,
                    int.Parse(intMatch.Groups[1].Value),
                    ParseOperator(intMatch.Groups[2].Value), false,
                    intMatch.Groups[3].Value, parent);
            }

            // Float comparison: "plot.floats[x] OP fVALUE"
            var floatMatch = Regex.Match(inner, @"^plot\.floats\[(-?\d+)\]\s*(==|!=|<=|>=|<|>)\s*f?(-?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?)$", RegexOptions.IgnoreCase);
            if (floatMatch.Success)
            {
                return ConditionLeafViewModel.Create(PlotVarType.Float,
                    int.Parse(floatMatch.Groups[1].Value),
                    ParseOperator(floatMatch.Groups[2].Value), false,
                    floatMatch.Groups[3].Value, parent);
            }

            return null;
        }

        private static PlotVarType ParsePlotVarType(string s) => s.ToLowerInvariant() switch
        {
            "bools" => PlotVarType.Bool,
            "ints" => PlotVarType.Int,
            "floats" => PlotVarType.Float,
            _ => PlotVarType.Bool
        };

        private static ComparisonOperator ParseOperator(string op) => op switch
        {
            "==" => ComparisonOperator.Equal,
            "!=" => ComparisonOperator.NotEqual,
            "<" => ComparisonOperator.LessThan,
            "<=" => ComparisonOperator.LessOrEqual,
            ">" => ComparisonOperator.GreaterThan,
            ">=" => ComparisonOperator.GreaterOrEqual,
            _ => ComparisonOperator.Equal
        };

        /// <summary>
        /// Splits an expression string by top-level || or && (not inside parentheses).
        /// When both appear at depth 0, splits by || first (lower precedence) so && sub-expressions group together.
        /// </summary>
        private static (List<string> parts, LogicalOperator op) SplitByTopLevelLogical(string text)
        {
            var orParts = SplitBySpecificLogicalOperator(text, "||");
            if (orParts is { Count: > 1 })
            {
                return (orParts, LogicalOperator.Or);
            }

            var andParts = SplitBySpecificLogicalOperator(text, "&&");
            if (andParts is { Count: > 1 })
            {
                return (andParts, LogicalOperator.And);
            }

            return (null, LogicalOperator.And);
        }

        private static List<string> SplitBySpecificLogicalOperator(string text, string opToken)
        {
            var parts = new List<string>();
            int depth = 0;
            int start = 0;
            bool found = false;

            for (int i = 0; i < text.Length - 1; i++)
            {
                char c = text[i];
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (depth == 0 && text[i] == opToken[0] && text[i + 1] == opToken[1])
                {
                    parts.Add(text.Substring(start, i - start).Trim());
                    i++;
                    start = i + 1;
                    found = true;
                }
            }

            if (found)
            {
                parts.Add(text.Substring(start).Trim());
                return parts;
            }

            return null;
        }

        /// <summary>
        /// Finds the index of the closing ')' that matches the opening '(' at <paramref name="openIndex"/>.
        /// Returns -1 if not found.
        /// </summary>
        private static int FindMatchingCloseParen(string text, int openIndex)
        {
            int depth = 0;
            for (int i = openIndex; i < text.Length; i++)
            {
                if (text[i] == '(') depth++;
                else if (text[i] == ')')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        /// <summary>
        /// Tries to find a comparison operator (==, !=, &lt;, &lt;=, &gt;, &gt;=) at depth 0 in the text
        /// and split into left operand, operator, and right operand.
        /// </summary>
        private static bool TrySplitAtComparisonOperator(string text, out string left, out string op, out string right)
        {
            int depth = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (depth == 0 && i + 1 < text.Length)
                {
                    string twoChar = text.Substring(i, 2);
                    if (twoChar is "==" or "!=" or "<=" or ">=")
                    {
                        left = text.Substring(0, i).Trim();
                        op = twoChar;
                        right = text.Substring(i + 2).Trim();
                        if (left.Length > 0 && right.Length > 0) return true;
                    }
                    if (c is '<' or '>' && text[i + 1] != '=')
                    {
                        left = text.Substring(0, i).Trim();
                        op = c.ToString();
                        right = text.Substring(i + 1).Trim();
                        if (left.Length > 0 && right.Length > 0) return true;
                    }
                }
            }
            left = op = right = null;
            return false;
        }

        /// <summary>
        /// Parses a value-level expression into an <see cref="ExpressionNodeViewModel"/> tree.
        /// Handles plot references, functions, literals, and parenthesized arithmetic.
        /// </summary>
        private static ExpressionNodeViewModel ParseExpression(string text)
        {
            text = text.Trim();

            // Plot reference: plot.TYPE[index]
            var plotMatch = Regex.Match(text, @"^plot\.(bools|ints|floats)\[(-?\d+)\]$", RegexOptions.IgnoreCase);
            if (plotMatch.Success)
            {
                var type = ParsePlotVarType(plotMatch.Groups[1].Value);
                int index = int.Parse(plotMatch.Groups[2].Value);
                return PlotRefExpressionViewModel.Create(type, index);
            }

            // Function call expression: "Function :name Value:value" optionally with " Tag:tag"
            var funcMatch = Regex.Match(text, @"^Function\s*:\s*(\S+)\s+Value\s*:\s*(-?\d+)(?:\s+Tag\s*:\s*(\S+))?$", RegexOptions.IgnoreCase);
            if (funcMatch.Success)
            {
                string funcName = funcMatch.Groups[1].Value;
                int funcValue = int.Parse(funcMatch.Groups[2].Value);
                string tag = funcMatch.Groups[3].Success ? funcMatch.Groups[3].Value : null;
                return FunctionExpressionViewModel.Create(funcName, funcValue, tag);
            }

            // Parenthesized expression (arithmetic or extra wrapping parens)
            if (text.StartsWith("(") && FindMatchingCloseParen(text, 0) == text.Length - 1)
            {
                string inner = text.Substring(1, text.Length - 2).Trim();
                if (string.IsNullOrEmpty(inner))
                {
                    return LiteralExpressionViewModel.Create(text);
                }

                // Try splitting by + at depth 0
                var addParts = SplitByTopLevelArithmetic(inner, '+');
                if (addParts is { Count: > 1 })
                {
                    return ArithmeticExpressionViewModel.Create(
                        ArithmeticOperator.Add, addParts.Select(p => ParseExpression(p.Trim())));
                }

                // Try splitting by binary - at depth 0
                var subParts = SplitByTopLevelArithmetic(inner, '-');
                if (subParts is { Count: > 1 })
                {
                    return ArithmeticExpressionViewModel.Create(
                        ArithmeticOperator.Subtract, subParts.Select(p => ParseExpression(p.Trim())));
                }

                // Try splitting by * at depth 0
                var mulParts = SplitByTopLevelArithmetic(inner, '*');
                if (mulParts is { Count: > 1 })
                {
                    return ArithmeticExpressionViewModel.Create(
                        ArithmeticOperator.Multiply, mulParts.Select(p => ParseExpression(p.Trim())));
                }

                // Try splitting by / at depth 0
                var divParts = SplitByTopLevelArithmetic(inner, '/');
                if (divParts is { Count: > 1 })
                {
                    return ArithmeticExpressionViewModel.Create(
                        ArithmeticOperator.Divide, divParts.Select(p => ParseExpression(p.Trim())));
                }

                // Unary minus expression: e.g. (-i6), (-plot.ints[5]), (-(a + b))
                if (inner.StartsWith("-") && inner.Length > 1)
                {
                    string operandText = inner.Substring(1).Trim();
                    if (!string.IsNullOrEmpty(operandText))
                    {
                        return ArithmeticExpressionViewModel.Create(
                            ArithmeticOperator.Subtract, new[] { ParseExpression(operandText) });
                    }
                }

                // Only unwrap extra wrapping parens when inner is a self-contained expression;
                // never strip parens from unrecognized compound expressions (e.g. boolean ops).
                var innerExpr = ParseExpression(inner);
                if (innerExpr is not LiteralExpressionViewModel)
                {
                    return innerExpr;
                }

                return LiteralExpressionViewModel.Create(text);
            }

            // Literal (catch-all): i5, f3.5, a0, Bool true, false, etc.
            return LiteralExpressionViewModel.Create(text);
        }

        /// <summary>
        /// Splits an expression by a single-character arithmetic operator (+, -, *, /) at depth 0.
        /// Returns null if the operator was not found.
        /// </summary>
        private static List<string> SplitByTopLevelArithmetic(string text, char op)
        {
            var parts = new List<string>();
            int depth = 0;
            int start = 0;
            bool found = false;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (depth == 0 && c == op)
                {
                    if (op == '-')
                    {
                        // Ignore unary leading '-' and signed prefixes like a-1, i-5, f-3.5, 1e-5
                        if (i == 0) continue;
                        char prev = text[i - 1];
                        if (!char.IsWhiteSpace(prev) && prev != ')' && prev != ']')
                        {
                            continue;
                        }
                    }

                    string segment = text.Substring(start, i - start).Trim();
                    if (segment.Length == 0) continue;

                    parts.Add(segment);
                    start = i + 1;
                    found = true;
                }
            }

            if (found)
            {
                string trailing = text.Substring(start).Trim();
                if (trailing.Length > 0)
                {
                    parts.Add(trailing);
                    return parts;
                }
            }
            return null;
        }
    }
}
