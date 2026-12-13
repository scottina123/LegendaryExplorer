using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.ConditionalsEditor.GraphView;
using LegendaryExplorerCore.Misc;

namespace LegendaryExplorer.Tools.ConditionalsEditor.NodeView
{
    public enum ConditionNodeKind
    {
        BoolCondition,
        IntCondition,
        FloatCondition,
        Expression,
        Function,
        BoolLiteral,
        RawExpression
    }

    public enum FlowNodeRole
    {
        Start,
        Condition,
        ResultTrue,
        ResultFalse
    }

    public enum FlowPinKind
    {
        In,
        StartOut,
        TrueOut,
        FalseOut
    }

    public sealed class ConditionPin : NotifyPropertyChangedBase
    {
        internal static readonly Brush StartPinBrush = FreezeBrush(System.Windows.Media.Color.FromRgb(203, 213, 225));
        internal static readonly Brush TruePinBrush = FreezeBrush(System.Windows.Media.Color.FromRgb(74, 222, 128));
        internal static readonly Brush FalsePinBrush = FreezeBrush(System.Windows.Media.Color.FromRgb(248, 113, 113));
        internal static readonly Brush InputPinBrush = FreezeBrush(System.Windows.Media.Color.FromRgb(186, 198, 218));

        public ConditionVisualNode Owner { get; }
        public FlowPinKind Kind { get; }
        public bool IsInput => Kind == FlowPinKind.In;
        public bool IsOutput => !IsInput;
        public string Label => Kind switch
        {
            FlowPinKind.In => "In",
            FlowPinKind.StartOut => "Out",
            FlowPinKind.TrueOut => "True",
            FlowPinKind.FalseOut => "False",
            _ => string.Empty
        };

        private Point _anchor;
        public Point Anchor
        {
            get => _anchor;
            set => SetProperty(ref _anchor, value);
        }

        private bool _isConnected;
        public bool IsConnected
        {
            get => _isConnected;
            set => SetProperty(ref _isConnected, value);
        }

        private Brush _color;
        public Brush Color
        {
            get => _color;
            set => SetProperty(ref _color, value);
        }

        public string ToolTipText => Kind switch
        {
            FlowPinKind.In => "Execution input. Drag from a True/False/Out pin to connect here. Alt+click to break incoming wires.",
            FlowPinKind.StartOut => "Conditional entry point. Drag to the first condition to evaluate.",
            FlowPinKind.TrueOut => "Evaluates next when this condition is TRUE (AND chain). Drag to a node, or drop on canvas to add.",
            FlowPinKind.FalseOut => "Evaluates next when this condition is FALSE (OR branch / fail). Drag to a node, or drop on canvas to add.",
            _ => string.Empty
        };

        public ConditionPin(ConditionVisualNode owner, FlowPinKind kind, Brush color = null)
        {
            Owner = owner;
            Kind = kind;
            _color = color ?? kind switch
            {
                FlowPinKind.StartOut => StartPinBrush,
                FlowPinKind.TrueOut => TruePinBrush,
                FlowPinKind.FalseOut => FalsePinBrush,
                _ => InputPinBrush
            };
        }

        private static Brush FreezeBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    public sealed class ConditionConnection : NotifyPropertyChangedBase
    {
        private static readonly Brush SoftFalseWireBrush = FreezeBrush(System.Windows.Media.Color.FromRgb(196, 92, 92));

        public ConditionPin Source { get; }
        public ConditionPin Target { get; }
        public bool IsTrueWire => Source.Kind == FlowPinKind.TrueOut;
        public bool IsFalseWire => Source.Kind == FlowPinKind.FalseOut;
        public bool IsFailureShortcut => Source.Kind == FlowPinKind.FalseOut && Target.Owner.IsResultFalse;
        public Brush Color { get; }
        public double WireOpacity => IsFailureShortcut ? 0.58 : 0.96;
        public double WireThickness => IsFailureShortcut ? 1.7 : 2.3;

        public ConditionConnection(ConditionPin source, ConditionPin target)
        {
            Source = source;
            Target = target;
            Color = source.Kind switch
            {
                FlowPinKind.TrueOut => ConditionPin.TruePinBrush,
                FlowPinKind.FalseOut => IsFailureShortcut ? SoftFalseWireBrush : ConditionPin.FalsePinBrush,
                _ => ConditionPin.StartPinBrush
            };
        }

        private static Brush FreezeBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    public sealed class ConditionVisualNode : NotifyPropertyChangedBase
    {
        private static readonly Brush StartAccentBrush = FreezeBrush(Color.FromRgb(148, 163, 184));
        private static readonly Brush StartHeaderBrush = FreezeBrush(Color.FromRgb(38, 46, 58));
        private static readonly Brush ResultTrueAccentBrush = FreezeBrush(Color.FromRgb(74, 222, 128));
        private static readonly Brush ResultTrueHeaderBrush = FreezeBrush(Color.FromRgb(22, 58, 40));
        private static readonly Brush ResultFalseAccentBrush = FreezeBrush(Color.FromRgb(248, 113, 113));
        private static readonly Brush ResultFalseHeaderBrush = FreezeBrush(Color.FromRgb(64, 26, 30));

        private static readonly Brush BoolAccentBrush = FreezeBrush(Color.FromRgb(47, 186, 152));
        private static readonly Brush BoolHeaderBrush = FreezeBrush(Color.FromRgb(24, 52, 48));
        private static readonly Brush IntAccentBrush = FreezeBrush(Color.FromRgb(224, 138, 56));
        private static readonly Brush IntHeaderBrush = FreezeBrush(Color.FromRgb(58, 42, 24));
        private static readonly Brush FloatAccentBrush = FreezeBrush(Color.FromRgb(74, 158, 232));
        private static readonly Brush FloatHeaderBrush = FreezeBrush(Color.FromRgb(26, 44, 64));
        private static readonly Brush ExprAccentBrush = FreezeBrush(Color.FromRgb(100, 146, 238));
        private static readonly Brush ExprHeaderBrush = FreezeBrush(Color.FromRgb(30, 42, 68));
        private static readonly Brush FuncAccentBrush = FreezeBrush(Color.FromRgb(204, 102, 154));
        private static readonly Brush FuncHeaderBrush = FreezeBrush(Color.FromRgb(56, 30, 46));
        private static readonly Brush LiteralAccentBrush = FreezeBrush(Color.FromRgb(88, 174, 166));
        private static readonly Brush LiteralHeaderBrush = FreezeBrush(Color.FromRgb(28, 50, 50));
        private static readonly Brush RawAccentBrush = FreezeBrush(Color.FromRgb(202, 168, 72));
        private static readonly Brush RawHeaderBrush = FreezeBrush(Color.FromRgb(54, 46, 24));
        private static readonly Brush DetachedAccentBrush = FreezeBrush(Color.FromRgb(138, 144, 156));

        public FlowNodeRole Role { get; }
        public ConditionNodeViewModel Model { get; }

        public ConditionLeafViewModel LeafModel => Model as ConditionLeafViewModel;
        public ConditionBoolLiteralViewModel BoolLiteralModel => Model as ConditionBoolLiteralViewModel;
        public ConditionComparisonViewModel ComparisonModel => Model as ConditionComparisonViewModel;
        public ConditionFunctionViewModel FunctionModel => Model as ConditionFunctionViewModel;
        public ConditionComplexLeafViewModel ComplexLeafModel => Model as ConditionComplexLeafViewModel;

        public bool IsStart => Role == FlowNodeRole.Start;
        public bool IsCondition => Role == FlowNodeRole.Condition;
        public bool IsResultTrue => Role == FlowNodeRole.ResultTrue;
        public bool IsResultFalse => Role == FlowNodeRole.ResultFalse;
        public bool IsTerminal => IsResultTrue || IsResultFalse;

        public bool IsLeaf => Model is ConditionLeafViewModel;
        public bool IsBoolLiteral => Model is ConditionBoolLiteralViewModel;
        public bool IsComparison => Model is ConditionComparisonViewModel;
        public bool IsFunction => Model is ConditionFunctionViewModel;
        public bool IsComplexLeaf => Model is ConditionComplexLeafViewModel;

        public bool CanDelete => IsCondition;
        public bool HasInputPin => !IsStart;

        public ConditionPin InputPin { get; }
        public ConditionPin StartOutPin { get; }
        public ConditionPin TrueOutPin { get; }
        public ConditionPin FalseOutPin { get; }

        public ConditionVisualNode StartTarget { get; set; }
        public ConditionVisualNode TrueTarget { get; set; }
        public ConditionVisualNode FalseTarget { get; set; }

        private bool _isDetached;
        public bool IsDetached
        {
            get => _isDetached;
            set
            {
                if (SetProperty(ref _isDetached, value))
                {
                    RefreshAppearance();
                }
            }
        }

        private bool _isCollapsed;
        public bool IsCollapsed
        {
            get => _isCollapsed;
            set
            {
                if (SetProperty(ref _isCollapsed, value))
                {
                    OnPropertyChanged(nameof(IsExpanded));
                }
            }
        }

        public bool IsExpanded => !IsCollapsed;

        private Point _location;
        public Point Location
        {
            get => _location;
            set => SetProperty(ref _location, value);
        }

        private Size _measuredSize;
        public Size MeasuredSize
        {
            get => _measuredSize;
            set => SetProperty(ref _measuredSize, value);
        }

        public Brush AccentBrush { get; private set; }
        public Brush HeaderTintBrush { get; private set; }

        public ICommand ToggleCollapseCommand { get; }

        public ConditionVisualNode(FlowNodeRole role, ConditionNodeViewModel model = null)
        {
            Role = role;
            Model = model;
            ToggleCollapseCommand = new GenericCommand(() => IsCollapsed = !IsCollapsed);

            RefreshAppearance();

            switch (role)
            {
                case FlowNodeRole.Start:
                    StartOutPin = new ConditionPin(this, FlowPinKind.StartOut);
                    break;
                case FlowNodeRole.Condition:
                    InputPin = new ConditionPin(this, FlowPinKind.In);
                    TrueOutPin = new ConditionPin(this, FlowPinKind.TrueOut);
                    FalseOutPin = new ConditionPin(this, FlowPinKind.FalseOut);
                    break;
                case FlowNodeRole.ResultTrue:
                    InputPin = new ConditionPin(this, FlowPinKind.In, ResultTrueAccentBrush);
                    break;
                case FlowNodeRole.ResultFalse:
                    InputPin = new ConditionPin(this, FlowPinKind.In, ResultFalseAccentBrush);
                    break;
            }
        }

        public void RefreshAppearance()
        {
            Brush accent;
            Brush header;

            switch (Role)
            {
                case FlowNodeRole.Start:
                    accent = StartAccentBrush;
                    header = StartHeaderBrush;
                    break;
                case FlowNodeRole.ResultTrue:
                    accent = ResultTrueAccentBrush;
                    header = ResultTrueHeaderBrush;
                    break;
                case FlowNodeRole.ResultFalse:
                    accent = ResultFalseAccentBrush;
                    header = ResultFalseHeaderBrush;
                    break;
                default:
                    switch (Model)
                    {
                        case ConditionLeafViewModel leaf:
                            (accent, header) = leaf.PlotType switch
                            {
                                PlotVarType.Int => (IntAccentBrush, IntHeaderBrush),
                                PlotVarType.Float => (FloatAccentBrush, FloatHeaderBrush),
                                _ => (BoolAccentBrush, BoolHeaderBrush)
                            };
                            break;
                        case ConditionComparisonViewModel:
                            accent = ExprAccentBrush;
                            header = ExprHeaderBrush;
                            break;
                        case ConditionFunctionViewModel:
                            accent = FuncAccentBrush;
                            header = FuncHeaderBrush;
                            break;
                        case ConditionBoolLiteralViewModel:
                            accent = LiteralAccentBrush;
                            header = LiteralHeaderBrush;
                            break;
                        default:
                            accent = RawAccentBrush;
                            header = RawHeaderBrush;
                            break;
                    }
                    break;
            }

            AccentBrush = IsDetached ? DetachedAccentBrush : accent;
            HeaderTintBrush = header;

            OnPropertyChanged(nameof(AccentBrush));
            OnPropertyChanged(nameof(HeaderTintBrush));
        }

        private static Brush FreezeBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>
    /// Kismet / Sequence Editor-style sequential True/False flow graph ViewModel.
    /// Projects a <see cref="ConditionGraphRootViewModel"/> into a Start -> Condition(True/False) -> ResultTrue/ResultFalse
    /// flowchart, and decompiles direct wire/node edits cleanly back into <see cref="ConditionGraphRootViewModel"/>.
    /// </summary>
    public sealed class ConditionNodeGraphViewModel : NotifyPropertyChangedBase
    {
        private const double HorizontalGap = 82;
        private const double VerticalGap = 28;
        private const double DetachedGapY = 64;
        private const double DetachedGapX = 44;

        private readonly HashSet<INotifyPropertyChanged> _subscribedProperties = new();
        private readonly HashSet<INotifyCollectionChanged> _subscribedCollections = new();
        private string _lastSyncedSignature;
        private bool _suppressPropertySync;

        public ConditionGraphRootViewModel GraphRoot { get; }

        public bool IsFullyParsed => GraphRoot?.IsFullyParsed ?? false;
        public bool IsReadOnly => !IsFullyParsed;
        public string RawText => GraphRoot?.RawText;

        public ConditionVisualNode StartNode { get; private set; }
        public ConditionVisualNode ResultTrueNode { get; private set; }
        public ConditionVisualNode ResultFalseNode { get; private set; }

        public ObservableCollection<ConditionVisualNode> Nodes { get; } = new();
        public ObservableCollection<ConditionConnection> Connections { get; } = new();
        public ObservableCollection<ConditionVisualNode> SelectedNodes { get; } = new();

        private string _generatedExpression;
        public string GeneratedExpression
        {
            get => _generatedExpression;
            private set => SetProperty(ref _generatedExpression, value);
        }

        private int _detachedNodeCount;
        public int DetachedNodeCount
        {
            get => _detachedNodeCount;
            private set
            {
                if (SetProperty(ref _detachedNodeCount, value))
                {
                    OnPropertyChanged(nameof(HasDetachedNodes));
                    OnPropertyChanged(nameof(DetachedStatusText));
                }
            }
        }

        public bool HasDetachedNodes => DetachedNodeCount > 0;

        public string DetachedStatusText => DetachedNodeCount == 1
            ? "1 unattached node (connect from Start/True/False to include)"
            : $"{DetachedNodeCount} unattached nodes (connect to include)";

        private string _statusMessage;
        public string StatusMessage
        {
            get => _statusMessage;
            set => SetProperty(ref _statusMessage, value);
        }

        public ICommand ConnectCommand { get; }
        public ICommand DisconnectCommand { get; }
        public ICommand RemoveConnectionCommand { get; }
        public ICommand AutoLayoutCommand { get; }
        public ICommand DeleteNodeCommand { get; }
        public ICommand DeleteAndBypassNodeCommand { get; }
        public ICommand DeleteSelectedCommand { get; }
        public ICommand DuplicateNodeCommand { get; }
        public ICommand DisconnectNodeCommand { get; }
        public ICommand SwapTrueFalseCommand { get; }
        public ICommand SelectBranchCommand { get; }

        public event EventHandler GraphModified;
        public event EventHandler<ConditionPin> EmptyCanvasConnectionRequested;

        public ConditionNodeGraphViewModel(ConditionGraphRootViewModel graphRoot)
        {
            GraphRoot = graphRoot ?? throw new ArgumentNullException(nameof(graphRoot));

            ConnectCommand = new RelayCommand(HandleConnectCommand);
            DisconnectCommand = new RelayCommand(HandleDisconnectCommand);
            RemoveConnectionCommand = new RelayCommand(HandleRemoveConnectionCommand);
            AutoLayoutCommand = new GenericCommand(AutoLayout);
            DeleteNodeCommand = new RelayCommand(param =>
            {
                if (param is ConditionVisualNode node) DeleteNode(node, bypass: false);
            });
            DeleteAndBypassNodeCommand = new RelayCommand(param =>
            {
                if (param is ConditionVisualNode node) DeleteNode(node, bypass: true);
            });
            DeleteSelectedCommand = new GenericCommand(DeleteSelectedNodes);
            DuplicateNodeCommand = new RelayCommand(param =>
            {
                if (param is ConditionVisualNode node) DuplicateNode(node);
            });
            DisconnectNodeCommand = new RelayCommand(param =>
            {
                if (param is ConditionVisualNode node) DisconnectAllWires(node);
            });
            SwapTrueFalseCommand = new RelayCommand(param =>
            {
                if (param is ConditionVisualNode node) SwapTrueFalse(node);
            });
            SelectBranchCommand = new RelayCommand(param =>
            {
                if (param is ConditionVisualNode node) SelectReachableFrom(node);
            });

            BuildFlowFromGraphRoot(applyAutoLayout: true);
        }

        /// <summary>
        /// Re-projects the flow graph if the underlying <see cref="GraphRoot"/> was edited externally (e.g. in Graph View).
        /// Preserves the existing flow graph and layout if nothing changed externally.
        /// </summary>
        public void SyncFromUnderlyingModel()
        {
            string currentSig = GraphRoot?.GetStateSignature();
            if (!string.Equals(currentSig, _lastSyncedSignature, StringComparison.Ordinal))
            {
                BuildFlowFromGraphRoot(applyAutoLayout: true);
            }
            else
            {
                RefreshGeneratedExpression();
            }
        }

        public void DisposeSubscriptions()
        {
            foreach (INotifyPropertyChanged npc in _subscribedProperties)
            {
                npc.PropertyChanged -= OnModelPropertyChanged;
            }
            _subscribedProperties.Clear();

            foreach (INotifyCollectionChanged ncc in _subscribedCollections)
            {
                ncc.CollectionChanged -= OnModelCollectionChanged;
            }
            _subscribedCollections.Clear();
        }

        public ConditionVisualNode FindVisualNode(ConditionNodeViewModel model)
        {
            return model == null ? null : Nodes.FirstOrDefault(n => ReferenceEquals(n.Model, model));
        }

        #region Project AST -> Kismet Flow Graph

        private void BuildFlowFromGraphRoot(bool applyAutoLayout)
        {
            _suppressPropertySync = true;
            try
            {
                DisposeSubscriptions();
                Nodes.Clear();
                Connections.Clear();
                SelectedNodes.Clear();

                StartNode = new ConditionVisualNode(FlowNodeRole.Start);
                ResultTrueNode = new ConditionVisualNode(FlowNodeRole.ResultTrue);
                ResultFalseNode = new ConditionVisualNode(FlowNodeRole.ResultFalse);

                if (GraphRoot?.RootGroup != null && GraphRoot.IsFullyParsed)
                {
                    Nodes.Add(StartNode);
                    ConditionVisualNode entry = ProjectAstNode(GraphRoot.RootGroup, ResultTrueNode, ResultFalseNode);
                    StartNode.StartTarget = entry;
                    Nodes.Add(ResultTrueNode);
                    Nodes.Add(ResultFalseNode);

                    RebuildConnectionsAndReachability();
                    if (applyAutoLayout)
                    {
                        ComputeAutoLayout();
                    }
                }

                _lastSyncedSignature = GraphRoot?.GetStateSignature();
                RefreshGeneratedExpression();
            }
            finally
            {
                _suppressPropertySync = false;
            }
        }

        private ConditionVisualNode ProjectAstNode(
            ConditionNodeViewModel astNode,
            ConditionVisualNode onTrue,
            ConditionVisualNode onFalse)
        {
            if (astNode is ConditionGroupViewModel group)
            {
                if (group.IsNegated)
                {
                    (onTrue, onFalse) = (onFalse, onTrue);
                }

                if (group.Children.Count == 0)
                {
                    return onFalse;
                }

                if (group.LogicalOperator == LogicalOperator.And)
                {
                    ConditionVisualNode nextEntry = onTrue;
                    for (int i = group.Children.Count - 1; i >= 0; i--)
                    {
                        nextEntry = ProjectAstNode(group.Children[i], onTrue: nextEntry, onFalse: onFalse);
                    }
                    return nextEntry;
                }
                else
                {
                    ConditionVisualNode nextEntry = onFalse;
                    for (int i = group.Children.Count - 1; i >= 0; i--)
                    {
                        nextEntry = ProjectAstNode(group.Children[i], onTrue: onTrue, onFalse: nextEntry);
                    }
                    return nextEntry;
                }
            }

            // Leaf condition (Bool/Int/Float, Comparison, Function, BoolLiteral, RawExpression)
            ConditionNodeViewModel clonedModel = DeepCloneLeaf(astNode);
            SubscribeModel(clonedModel);

            var visual = new ConditionVisualNode(FlowNodeRole.Condition, clonedModel)
            {
                TrueTarget = onTrue,
                FalseTarget = onFalse
            };
            Nodes.Add(visual);
            return visual;
        }

        private void RebuildConnectionsAndReachability()
        {
            Connections.Clear();

            foreach (ConditionVisualNode node in Nodes)
            {
                if (node.InputPin != null) node.InputPin.IsConnected = false;
                if (node.StartOutPin != null) node.StartOutPin.IsConnected = false;
                if (node.TrueOutPin != null) node.TrueOutPin.IsConnected = false;
                if (node.FalseOutPin != null) node.FalseOutPin.IsConnected = false;
            }

            var nodeSet = new HashSet<ConditionVisualNode>(Nodes);

            foreach (ConditionVisualNode node in Nodes)
            {
                if (node.IsStart && node.StartTarget != null)
                {
                    if (nodeSet.Contains(node.StartTarget) && node.StartTarget.InputPin != null)
                    {
                        AddConnectionVisual(node.StartOutPin, node.StartTarget.InputPin);
                    }
                    else
                    {
                        node.StartTarget = null;
                    }
                }
                else if (node.IsCondition)
                {
                    if (node.TrueTarget != null)
                    {
                        if (nodeSet.Contains(node.TrueTarget) && node.TrueTarget.InputPin != null)
                        {
                            AddConnectionVisual(node.TrueOutPin, node.TrueTarget.InputPin);
                        }
                        else
                        {
                            node.TrueTarget = null;
                        }
                    }

                    if (node.FalseTarget != null)
                    {
                        if (nodeSet.Contains(node.FalseTarget) && node.FalseTarget.InputPin != null)
                        {
                            AddConnectionVisual(node.FalseOutPin, node.FalseTarget.InputPin);
                        }
                        else
                        {
                            node.FalseTarget = null;
                        }
                    }
                }
            }

            // Compute reachability from StartNode
            var reachable = new HashSet<ConditionVisualNode>();
            if (StartNode != null)
            {
                var queue = new Queue<ConditionVisualNode>();
                reachable.Add(StartNode);
                queue.Enqueue(StartNode);
                while (queue.Count > 0)
                {
                    ConditionVisualNode cur = queue.Dequeue();
                    foreach (ConditionVisualNode next in GetOutgoingTargets(cur))
                    {
                        if (next != null && reachable.Add(next))
                        {
                            queue.Enqueue(next);
                        }
                    }
                }
            }

            int detached = 0;
            foreach (ConditionVisualNode node in Nodes)
            {
                bool isDetached = node.IsCondition && !reachable.Contains(node);
                node.IsDetached = isDetached;
                if (isDetached)
                {
                    detached++;
                }
            }

            DetachedNodeCount = detached;
        }

        private void AddConnectionVisual(ConditionPin source, ConditionPin target)
        {
            source.IsConnected = true;
            target.IsConnected = true;
            Connections.Add(new ConditionConnection(source, target));
        }

        private static IEnumerable<ConditionVisualNode> GetOutgoingTargets(ConditionVisualNode node)
        {
            if (node.IsStart && node.StartTarget != null)
            {
                yield return node.StartTarget;
            }
            else if (node.IsCondition)
            {
                if (node.TrueTarget != null) yield return node.TrueTarget;
                if (node.FalseTarget != null) yield return node.FalseTarget;
            }
        }

        #endregion

        #region Decompile Kismet Flow Graph -> ConditionGraphRootViewModel

        private sealed class DecompiledExpr
        {
            public bool IsConstTrue { get; init; }
            public bool IsConstFalse { get; init; }
            public ConditionNodeViewModel Node { get; init; }

            public static readonly DecompiledExpr True = new() { IsConstTrue = true };
            public static readonly DecompiledExpr False = new() { IsConstFalse = true };
            public static DecompiledExpr FromNode(ConditionNodeViewModel node) => new() { Node = node };
        }

        private void CommitFlowToGraphRoot()
        {
            if (GraphRoot == null || !GraphRoot.IsFullyParsed)
            {
                return;
            }

            _suppressPropertySync = true;
            try
            {
                RebuildConnectionsAndReachability();

                ConditionVisualNode entry = StartNode?.StartTarget ?? ResultFalseNode;
                DecompiledExpr expr = DecompileFlow(entry, ResultTrueNode, ResultFalseNode, depth: 0);

                ConditionGroupViewModel newRoot;
                if (expr.IsConstTrue)
                {
                    newRoot = new ConditionGroupViewModel { LogicalOperator = LogicalOperator.And };
                    ConditionBoolLiteralViewModel lit = ConditionBoolLiteralViewModel.Create(true, newRoot);
                    newRoot.Children.Add(lit);
                }
                else if (expr.IsConstFalse)
                {
                    newRoot = new ConditionGroupViewModel { LogicalOperator = LogicalOperator.And };
                    ConditionBoolLiteralViewModel lit = ConditionBoolLiteralViewModel.Create(false, newRoot);
                    newRoot.Children.Add(lit);
                }
                else if (expr.Node is ConditionGroupViewModel group)
                {
                    group.Parent = null;
                    newRoot = group;
                }
                else
                {
                    newRoot = new ConditionGroupViewModel { LogicalOperator = LogicalOperator.And };
                    expr.Node.Parent = newRoot;
                    newRoot.Children.Add(expr.Node);
                }

                GraphRoot.RootGroup = newRoot;
                _lastSyncedSignature = GraphRoot.GetStateSignature();
                RefreshGeneratedExpression();
            }
            finally
            {
                _suppressPropertySync = false;
            }

            GraphModified?.Invoke(this, EventArgs.Empty);
        }

        private DecompiledExpr DecompileFlow(
            ConditionVisualNode node,
            ConditionVisualNode localTrue,
            ConditionVisualNode localFalse,
            int depth)
        {
            if (depth > 128 || node == null || node == localFalse || node == ResultFalseNode)
            {
                return DecompiledExpr.False;
            }

            if (node == localTrue || node == ResultTrueNode)
            {
                return DecompiledExpr.True;
            }

            if (!node.IsCondition)
            {
                return DecompiledExpr.False;
            }

            ConditionVisualNode t = node.TrueTarget ?? ResultFalseNode;
            ConditionVisualNode f = node.FalseTarget ?? ResultFalseNode;

            // Normalize terminal aliases
            bool tIsTrue = t == localTrue || t == ResultTrueNode;
            bool tIsFalse = t == localFalse || t == ResultFalseNode;
            bool fIsTrue = f == localTrue || f == ResultTrueNode;
            bool fIsFalse = f == localFalse || f == ResultFalseNode;

            if (t == f)
            {
                return DecompileFlow(t, localTrue, localFalse, depth + 1);
            }

            if (tIsTrue && fIsFalse)
            {
                return DecompiledExpr.FromNode(DeepCloneLeaf(node.Model));
            }

            if (tIsFalse && fIsTrue)
            {
                return NegateExpr(DecompiledExpr.FromNode(DeepCloneLeaf(node.Model)));
            }

            // Direct single-step short-circuit cases (fast path)
            if (fIsFalse)
            {
                return CombineAnd(
                    DecompiledExpr.FromNode(DeepCloneLeaf(node.Model)),
                    DecompileFlow(t, localTrue, localFalse, depth + 1));
            }

            if (tIsTrue)
            {
                return CombineOr(
                    DecompiledExpr.FromNode(DeepCloneLeaf(node.Model)),
                    DecompileFlow(f, localTrue, localFalse, depth + 1));
            }

            if (tIsFalse)
            {
                return CombineAnd(
                    NegateExpr(DecompiledExpr.FromNode(DeepCloneLeaf(node.Model))),
                    DecompileFlow(f, localTrue, localFalse, depth + 1));
            }

            if (fIsTrue)
            {
                return CombineOr(
                    NegateExpr(DecompiledExpr.FromNode(DeepCloneLeaf(node.Model))),
                    DecompileFlow(t, localTrue, localFalse, depth + 1));
            }

            // Post-dominator factoring for nested branches:
            // 1) If every path from `node` to `localTrue` passes through some join condition J,
            //    then node == (node reaches J before localFalse) AND (J reaches localTrue).
            ConditionVisualNode andJoin = FindNearestDominatorOnPathsTo(node, targetExit: localTrue, stopBoundary: localFalse);
            if (andJoin != null)
            {
                DecompiledExpr prefix = DecompileFlow(node, localTrue: andJoin, localFalse: localFalse, depth + 1);
                DecompiledExpr suffix = DecompileFlow(andJoin, localTrue: localTrue, localFalse: localFalse, depth + 1);
                return CombineAnd(prefix, suffix);
            }

            // 2) Symmetrically, if every path from `node` to `localFalse` passes through some join condition J,
            //    then node == (node reaches localTrue before J) OR (J reaches localTrue).
            ConditionVisualNode orJoin = FindNearestDominatorOnPathsTo(node, targetExit: localFalse, stopBoundary: localTrue);
            if (orJoin != null)
            {
                DecompiledExpr prefix = DecompileFlow(node, localTrue: localTrue, localFalse: orJoin, depth + 1);
                DecompiledExpr suffix = DecompileFlow(orJoin, localTrue: localTrue, localFalse: localFalse, depth + 1);
                return CombineOr(prefix, suffix);
            }

            // 3) General if-then-else fallback: (C && T) || (NOT(C) && F)
            DecompiledExpr cExpr = DecompiledExpr.FromNode(DeepCloneLeaf(node.Model));
            DecompiledExpr tExpr = DecompileFlow(t, localTrue, localFalse, depth + 1);
            DecompiledExpr fExpr = DecompileFlow(f, localTrue, localFalse, depth + 1);
            return CombineOr(CombineAnd(cExpr, tExpr), CombineAnd(NegateExpr(cExpr), fExpr));
        }

        /// <summary>
        /// Finds the nearest condition node J (distinct from start, targetExit, stopBoundary) such that
        /// `targetExit` is reachable from `start` (without crossing `stopBoundary`) and EVERY path from
        /// `start` to `targetExit` passes through J.
        /// </summary>
        private ConditionVisualNode FindNearestDominatorOnPathsTo(
            ConditionVisualNode start,
            ConditionVisualNode targetExit,
            ConditionVisualNode stopBoundary)
        {
            // Collect all condition nodes reachable from start before hitting targetExit/stopBoundary/terminals,
            // in BFS distance order from start.
            var bfsOrder = new List<ConditionVisualNode>();
            var visited = new HashSet<ConditionVisualNode> { start };
            var queue = new Queue<ConditionVisualNode>();
            queue.Enqueue(start);
            bool exitReachable = false;

            while (queue.Count > 0)
            {
                ConditionVisualNode cur = queue.Dequeue();
                foreach (ConditionVisualNode next in GetEffectiveTargets(cur))
                {
                    if (IsSameExit(next, targetExit))
                    {
                        exitReachable = true;
                        continue;
                    }

                    if (IsSameExit(next, stopBoundary) || next.IsTerminal)
                    {
                        continue;
                    }

                    if (visited.Add(next))
                    {
                        bfsOrder.Add(next);
                        queue.Enqueue(next);
                    }
                }
            }

            if (!exitReachable || bfsOrder.Count == 0)
            {
                return null;
            }

            // Test each candidate in BFS order: J dominates all paths to targetExit iff removing J makes targetExit unreachable,
            // AND no node strictly before J bypasses J directly to a global terminal outside (targetExit, stopBoundary).
            foreach (ConditionVisualNode candidate in bfsOrder)
            {
                if (!CanReachExitAvoiding(start, targetExit, stopBoundary, blocked: candidate) &&
                    !PrefixEscapesToBypassTerminal(start, targetExit, stopBoundary, candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private bool PrefixEscapesToBypassTerminal(
            ConditionVisualNode start,
            ConditionVisualNode targetExit,
            ConditionVisualNode stopBoundary,
            ConditionVisualNode join)
        {
            // When targetExit is already a global terminal (ResultTrue/ResultFalse), the other terminal is stopBoundary
            // (if stopBoundary is also a global terminal) and no unexpected escape is possible.
            bool checkTrueEscape = targetExit != ResultTrueNode && stopBoundary != ResultTrueNode;
            bool checkFalseEscape = targetExit != ResultFalseNode && stopBoundary != ResultFalseNode;
            if (!checkTrueEscape && !checkFalseEscape)
            {
                return false;
            }

            var visited = new HashSet<ConditionVisualNode> { start, join };
            var queue = new Queue<ConditionVisualNode>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                ConditionVisualNode cur = queue.Dequeue();
                foreach (ConditionVisualNode next in GetEffectiveTargets(cur))
                {
                    if (next == join || IsSameExit(next, targetExit) || IsSameExit(next, stopBoundary))
                    {
                        continue;
                    }

                    if ((checkTrueEscape && next == ResultTrueNode) ||
                        (checkFalseEscape && next == ResultFalseNode))
                    {
                        return true;
                    }

                    if (!next.IsTerminal && visited.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }

            return false;
        }

        private bool CanReachExitAvoiding(
            ConditionVisualNode start,
            ConditionVisualNode targetExit,
            ConditionVisualNode stopBoundary,
            ConditionVisualNode blocked)
        {
            var visited = new HashSet<ConditionVisualNode> { start, blocked };
            var queue = new Queue<ConditionVisualNode>();
            queue.Enqueue(start);

            while (queue.Count > 0)
            {
                ConditionVisualNode cur = queue.Dequeue();
                foreach (ConditionVisualNode next in GetEffectiveTargets(cur))
                {
                    if (next == blocked)
                    {
                        continue;
                    }

                    if (IsSameExit(next, targetExit))
                    {
                        return true;
                    }

                    if (IsSameExit(next, stopBoundary) || next.IsTerminal)
                    {
                        continue;
                    }

                    if (visited.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }

            return false;
        }

        private IEnumerable<ConditionVisualNode> GetEffectiveTargets(ConditionVisualNode node)
        {
            if (node.IsCondition)
            {
                yield return node.TrueTarget ?? ResultFalseNode;
                yield return node.FalseTarget ?? ResultFalseNode;
            }
        }

        private bool IsSameExit(ConditionVisualNode node, ConditionVisualNode exit)
        {
            if (node == exit) return true;
            if (exit == ResultTrueNode && node == ResultTrueNode) return true;
            if (exit == ResultFalseNode && node == ResultFalseNode) return true;
            return false;
        }

        private static DecompiledExpr NegateExpr(DecompiledExpr expr)
        {
            if (expr.IsConstTrue) return DecompiledExpr.False;
            if (expr.IsConstFalse) return DecompiledExpr.True;

            // Double negation cancels cleanly
            if (expr.Node is ConditionGroupViewModel grp && grp.IsNegated)
            {
                if (grp.Children.Count == 1)
                {
                    return DecompiledExpr.FromNode(DeepCloneAst(grp.Children[0], null));
                }

                var unnegated = (ConditionGroupViewModel)DeepCloneAst(grp, null);
                unnegated.IsNegated = false;
                return DecompiledExpr.FromNode(unnegated);
            }

            if (expr.Node is ConditionGroupViewModel plainGrp)
            {
                var negated = (ConditionGroupViewModel)DeepCloneAst(plainGrp, null);
                negated.IsNegated = true;
                return DecompiledExpr.FromNode(negated);
            }

            var wrapper = new ConditionGroupViewModel
            {
                LogicalOperator = LogicalOperator.And,
                IsNegated = true
            };
            ConditionNodeViewModel clonedChild = DeepCloneAst(expr.Node, wrapper);
            wrapper.Children.Add(clonedChild);
            return DecompiledExpr.FromNode(wrapper);
        }

        private static bool TryUnwrapNegated(ConditionNodeViewModel node, out ConditionNodeViewModel inner)
        {
            if (node is ConditionGroupViewModel grp && grp.IsNegated)
            {
                if (grp.Children.Count == 1)
                {
                    inner = DeepCloneAst(grp.Children[0], null);
                    return true;
                }

                var copy = (ConditionGroupViewModel)DeepCloneAst(grp, null);
                copy.IsNegated = false;
                inner = copy;
                return true;
            }

            inner = null;
            return false;
        }

        private static DecompiledExpr CombineAnd(DecompiledExpr left, DecompiledExpr right)
        {
            if (left.IsConstFalse || right.IsConstFalse) return DecompiledExpr.False;
            if (left.IsConstTrue) return right;
            if (right.IsConstTrue) return left;

            // De Morgan fold: NOT(A) && NOT(B) -> NOT(A || B)
            if (TryUnwrapNegated(left.Node, out ConditionNodeViewModel leftInner) &&
                TryUnwrapNegated(right.Node, out ConditionNodeViewModel rightInner))
            {
                DecompiledExpr orCombined = CombineOr(DecompiledExpr.FromNode(leftInner), DecompiledExpr.FromNode(rightInner));
                return NegateExpr(orCombined);
            }

            return CombineLogical(LogicalOperator.And, left.Node, right.Node);
        }

        private static DecompiledExpr CombineOr(DecompiledExpr left, DecompiledExpr right)
        {
            if (left.IsConstTrue || right.IsConstTrue) return DecompiledExpr.True;
            if (left.IsConstFalse) return right;
            if (right.IsConstFalse) return left;

            // De Morgan fold: NOT(A) || NOT(B) -> NOT(A && B)
            if (TryUnwrapNegated(left.Node, out ConditionNodeViewModel leftInner) &&
                TryUnwrapNegated(right.Node, out ConditionNodeViewModel rightInner))
            {
                DecompiledExpr andCombined = CombineAnd(DecompiledExpr.FromNode(leftInner), DecompiledExpr.FromNode(rightInner));
                return NegateExpr(andCombined);
            }

            return CombineLogical(LogicalOperator.Or, left.Node, right.Node);
        }

        private static DecompiledExpr CombineLogical(LogicalOperator op, ConditionNodeViewModel left, ConditionNodeViewModel right)
        {
            var group = new ConditionGroupViewModel { LogicalOperator = op };
            AppendFlattened(group, left, op);
            AppendFlattened(group, right, op);
            return DecompiledExpr.FromNode(group);
        }

        private static void AppendFlattened(ConditionGroupViewModel targetGroup, ConditionNodeViewModel node, LogicalOperator op)
        {
            if (node is ConditionGroupViewModel sub && !sub.IsNegated && (sub.LogicalOperator == op || sub.Children.Count == 1))
            {
                foreach (ConditionNodeViewModel child in sub.Children)
                {
                    AppendFlattened(targetGroup, child, op);
                }
                return;
            }

            ConditionNodeViewModel copy = DeepCloneAst(node, targetGroup);
            targetGroup.Children.Add(copy);
        }

        #endregion

        #region Interactive Editing Operations

        private void HandleConnectCommand(object value)
        {
            if (value is not ITuple { Length: 2 } pair || pair[0] is not ConditionPin sourcePin)
            {
                return;
            }

            if (pair[1] == null)
            {
                EmptyCanvasConnectionRequested?.Invoke(this, sourcePin);
                return;
            }

            if (pair[1] is not ConditionPin targetPin)
            {
                return;
            }

            Connect(sourcePin, targetPin);
        }

        private void HandleDisconnectCommand(object value)
        {
            if (value is ConditionPin pin)
            {
                DisconnectPin(pin);
            }
        }

        private void HandleRemoveConnectionCommand(object value)
        {
            if (value is ConditionConnection conn)
            {
                BreakConnection(conn);
            }
        }

        public bool Connect(ConditionPin pinA, ConditionPin pinB)
        {
            if (pinA == null || pinB == null || pinA.Owner == pinB.Owner)
            {
                return false;
            }

            if (pinA.IsInput == pinB.IsInput)
            {
                StatusMessage = "Connect an Out / True / False pin to an In pin.";
                return false;
            }

            ConditionPin outPin = pinA.IsOutput ? pinA : pinB;
            ConditionPin inPin = pinA.IsInput ? pinA : pinB;

            ConditionVisualNode srcNode = outPin.Owner;
            ConditionVisualNode dstNode = inPin.Owner;

            if (dstNode.IsStart)
            {
                StatusMessage = "Start cannot be a connection target.";
                return false;
            }

            if (CanReach(dstNode, srcNode))
            {
                StatusMessage = "Cannot create a circular loop in a conditional.";
                return false;
            }

            StatusMessage = null;
            SetPinTarget(outPin, dstNode);
            CommitFlowToGraphRoot();
            return true;
        }

        public bool BreakConnection(ConditionConnection connection)
        {
            if (connection == null)
            {
                return false;
            }

            SetPinTarget(connection.Source, null);
            StatusMessage = null;
            CommitFlowToGraphRoot();
            return true;
        }

        public bool DisconnectPin(ConditionPin pin)
        {
            if (pin == null)
            {
                return false;
            }

            bool changed = false;
            if (pin.IsOutput)
            {
                if (GetPinTarget(pin) != null)
                {
                    SetPinTarget(pin, null);
                    changed = true;
                }
            }
            else
            {
                foreach (ConditionVisualNode node in Nodes)
                {
                    if (node.IsStart && node.StartTarget == pin.Owner)
                    {
                        node.StartTarget = null;
                        changed = true;
                    }
                    else if (node.IsCondition)
                    {
                        if (node.TrueTarget == pin.Owner) { node.TrueTarget = null; changed = true; }
                        if (node.FalseTarget == pin.Owner) { node.FalseTarget = null; changed = true; }
                    }
                }
            }

            if (changed)
            {
                StatusMessage = null;
                CommitFlowToGraphRoot();
            }

            return changed;
        }

        public void DisconnectAllWires(ConditionVisualNode node)
        {
            if (node == null || !node.IsCondition)
            {
                return;
            }

            node.TrueTarget = null;
            node.FalseTarget = null;
            foreach (ConditionVisualNode other in Nodes)
            {
                if (other.IsStart && other.StartTarget == node) other.StartTarget = null;
                if (other.IsCondition)
                {
                    if (other.TrueTarget == node) other.TrueTarget = null;
                    if (other.FalseTarget == node) other.FalseTarget = null;
                }
            }

            StatusMessage = null;
            CommitFlowToGraphRoot();
        }

        /// <summary>
        /// Adds a new condition node. Optionally chains it from <paramref name="attachFromPin"/> (e.g. Start.Out, True, or False).
        /// </summary>
        public ConditionVisualNode AddConditionNode(
            ConditionNodeKind kind,
            ConditionPin attachFromPin = null,
            Point? preferredLocation = null,
            bool spliceExistingTarget = true)
        {
            if (GraphRoot == null || !GraphRoot.IsFullyParsed)
            {
                return null;
            }

            ConditionNodeViewModel model = CreateLeafModel(kind);
            if (model == null)
            {
                return null;
            }

            SubscribeModel(model);
            var newNode = new ConditionVisualNode(FlowNodeRole.Condition, model);

            if (attachFromPin != null)
            {
                ConditionVisualNode previousTarget = GetPinTarget(attachFromPin);
                SetPinTarget(attachFromPin, newNode);

                if (attachFromPin.Kind == FlowPinKind.StartOut)
                {
                    newNode.TrueTarget = spliceExistingTarget && previousTarget != null && previousTarget != ResultFalseNode
                        ? previousTarget
                        : ResultTrueNode;
                    newNode.FalseTarget = ResultFalseNode;
                }
                else if (attachFromPin.Kind == FlowPinKind.TrueOut)
                {
                    // Chaining sequentially on True (AND step)
                    newNode.TrueTarget = spliceExistingTarget && previousTarget != null
                        ? previousTarget
                        : ResultTrueNode;
                    newNode.FalseTarget = ResultFalseNode;
                }
                else if (attachFromPin.Kind == FlowPinKind.FalseOut)
                {
                    // Branching on False (OR fallback): inherits parent's True target so OR branch joins cleanly!
                    ConditionVisualNode parentTrue = attachFromPin.Owner.TrueTarget ?? ResultTrueNode;
                    newNode.TrueTarget = parentTrue;
                    newNode.FalseTarget = spliceExistingTarget && previousTarget != null
                        ? previousTarget
                        : ResultFalseNode;
                }
            }
            else
            {
                // Unattached standalone node ready to be wired
                newNode.TrueTarget = null;
                newNode.FalseTarget = null;
            }

            // Insert before terminals so Nodes order stays neat
            int insertIdx = Nodes.IndexOf(ResultTrueNode);
            if (insertIdx >= 0)
            {
                Nodes.Insert(insertIdx, newNode);
            }
            else
            {
                Nodes.Add(newNode);
            }

            if (preferredLocation.HasValue)
            {
                newNode.Location = preferredLocation.Value;
            }
            else if (attachFromPin != null)
            {
                Size srcSize = GetNodeSize(attachFromPin.Owner);
                double yOffset = attachFromPin.Kind == FlowPinKind.FalseOut ? srcSize.Height + VerticalGap : 0;
                newNode.Location = new Point(
                    Math.Round(attachFromPin.Owner.Location.X + srcSize.Width + HorizontalGap),
                    Math.Round(attachFromPin.Owner.Location.Y + yOffset));
            }
            else
            {
                double maxY = Nodes.Where(n => n != newNode)
                    .Select(n => n.Location.Y + GetNodeSize(n).Height)
                    .DefaultIfEmpty(40)
                    .Max();
                newNode.Location = new Point(40, Math.Round(maxY + DetachedGapY));
            }

            StatusMessage = null;
            CommitFlowToGraphRoot();

            SelectedNodes.Clear();
            SelectedNodes.Add(newNode);
            return newNode;
        }

        /// <summary>
        /// Inserts a new condition node directly onto an existing wire, preserving sequential flow.
        /// </summary>
        public ConditionVisualNode InsertConditionOnWire(ConditionConnection connection, ConditionNodeKind kind)
        {
            if (connection == null)
            {
                return null;
            }

            Point mid = new(
                Math.Round((connection.Source.Owner.Location.X + connection.Target.Owner.Location.X) / 2.0),
                Math.Round((connection.Source.Owner.Location.Y + connection.Target.Owner.Location.Y) / 2.0));

            return AddConditionNode(kind, attachFromPin: connection.Source, preferredLocation: mid, spliceExistingTarget: true);
        }

        /// <summary>
        /// Appends a new condition sequentially onto the end of the flow (after the selected node's True pin,
        /// or right before ResultTrue if nothing is selected).
        /// </summary>
        public ConditionVisualNode AppendAndStep(ConditionNodeKind kind, ConditionVisualNode afterNode = null)
        {
            ConditionVisualNode anchor = afterNode
                ?? (SelectedNodes.Count == 1 && SelectedNodes[0].IsCondition ? SelectedNodes[0] : null);

            if (anchor != null && anchor.IsCondition)
            {
                return AddConditionNode(kind, anchor.TrueOutPin, spliceExistingTarget: true);
            }

            // If Start goes straight to terminal, attach to Start.Out
            if (StartNode?.StartTarget == null || StartNode.StartTarget.IsTerminal)
            {
                return AddConditionNode(kind, StartNode?.StartOutPin, spliceExistingTarget: false);
            }

            // Otherwise find the last condition node feeding into ResultTrue (or last reachable condition)
            ConditionVisualNode tail = Nodes.LastOrDefault(n => n.IsCondition && !n.IsDetached && n.TrueTarget == ResultTrueNode)
                ?? Nodes.LastOrDefault(n => n.IsCondition && !n.IsDetached);

            return tail != null
                ? AddConditionNode(kind, tail.TrueOutPin, spliceExistingTarget: true)
                : AddConditionNode(kind, StartNode?.StartOutPin, spliceExistingTarget: true);
        }

        /// <summary>
        /// Adds an OR fallback branch off the selected node's False pin (or off the last reachable condition's False pin).
        /// </summary>
        public ConditionVisualNode AppendOrBranch(ConditionNodeKind kind, ConditionVisualNode afterNode = null)
        {
            ConditionVisualNode anchor = afterNode
                ?? (SelectedNodes.Count == 1 && SelectedNodes[0].IsCondition ? SelectedNodes[0] : null)
                ?? Nodes.LastOrDefault(n => n.IsCondition && !n.IsDetached);

            if (anchor != null && anchor.IsCondition)
            {
                return AddConditionNode(kind, anchor.FalseOutPin, spliceExistingTarget: true);
            }

            return AddConditionNode(kind, StartNode?.StartOutPin, spliceExistingTarget: false);
        }

        public bool DeleteNode(ConditionVisualNode node, bool bypass = false)
        {
            if (node == null || !node.IsCondition)
            {
                return false;
            }

            ConditionVisualNode replacement = bypass
                ? (node.TrueTarget ?? node.FalseTarget)
                : null;

            foreach (ConditionVisualNode other in Nodes)
            {
                if (other == node) continue;
                if (other.IsStart && other.StartTarget == node) other.StartTarget = replacement;
                if (other.IsCondition)
                {
                    if (other.TrueTarget == node) other.TrueTarget = replacement;
                    if (other.FalseTarget == node) other.FalseTarget = replacement;
                }
            }

            Nodes.Remove(node);
            SelectedNodes.Remove(node);
            StatusMessage = null;
            CommitFlowToGraphRoot();
            return true;
        }

        public void DeleteSelectedNodes()
        {
            List<ConditionVisualNode> toDelete = SelectedNodes.Where(n => n.IsCondition).ToList();
            if (toDelete.Count == 0)
            {
                return;
            }

            var deleteSet = new HashSet<ConditionVisualNode>(toDelete);
            foreach (ConditionVisualNode other in Nodes)
            {
                if (other.IsStart && other.StartTarget != null && deleteSet.Contains(other.StartTarget))
                    other.StartTarget = null;
                if (other.IsCondition)
                {
                    if (other.TrueTarget != null && deleteSet.Contains(other.TrueTarget)) other.TrueTarget = null;
                    if (other.FalseTarget != null && deleteSet.Contains(other.FalseTarget)) other.FalseTarget = null;
                }
            }

            foreach (ConditionVisualNode node in toDelete)
            {
                Nodes.Remove(node);
                SelectedNodes.Remove(node);
            }

            StatusMessage = null;
            CommitFlowToGraphRoot();
        }

        public bool SwapTrueFalse(ConditionVisualNode node)
        {
            if (node == null || !node.IsCondition)
            {
                return false;
            }

            (node.TrueTarget, node.FalseTarget) = (node.FalseTarget, node.TrueTarget);
            StatusMessage = null;
            CommitFlowToGraphRoot();
            return true;
        }

        public ConditionVisualNode DuplicateNode(ConditionVisualNode node)
        {
            if (node == null || !node.IsCondition)
            {
                return null;
            }

            ConditionNodeViewModel cloneModel = DeepCloneLeaf(node.Model);
            SubscribeModel(cloneModel);
            var clone = new ConditionVisualNode(FlowNodeRole.Condition, cloneModel)
            {
                Location = new Point(Math.Round(node.Location.X + 36), Math.Round(node.Location.Y + 48))
            };

            int insertIdx = Nodes.IndexOf(ResultTrueNode);
            if (insertIdx >= 0) Nodes.Insert(insertIdx, clone);
            else Nodes.Add(clone);

            RebuildConnectionsAndReachability();
            SelectedNodes.Clear();
            SelectedNodes.Add(clone);
            return clone;
        }

        public void SelectReachableFrom(ConditionVisualNode startNode)
        {
            if (startNode == null)
            {
                return;
            }

            SelectedNodes.Clear();
            var visited = new HashSet<ConditionVisualNode> { startNode };
            var queue = new Queue<ConditionVisualNode>();
            queue.Enqueue(startNode);

            while (queue.Count > 0)
            {
                ConditionVisualNode cur = queue.Dequeue();
                if (cur.IsCondition)
                {
                    SelectedNodes.Add(cur);
                }

                foreach (ConditionVisualNode next in GetOutgoingTargets(cur))
                {
                    if (next != null && !next.IsTerminal && visited.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }
        }

        #endregion

        #region Sequential Kismet Auto Layout

        public void AutoLayout()
        {
            if (GraphRoot?.RootGroup == null || !GraphRoot.IsFullyParsed || StartNode == null)
            {
                return;
            }

            ComputeAutoLayout();
        }

        private void ComputeAutoLayout()
        {
            if (StartNode == null || ResultTrueNode == null || ResultFalseNode == null)
            {
                return;
            }

            // 1. Collect reachable condition nodes in topological order and assign columns (longest path from Start)
            var col = new Dictionary<ConditionVisualNode, int> { [StartNode] = 0 };
            var lane = new Dictionary<ConditionVisualNode, int> { [StartNode] = 0 };
            var reachableConditions = new List<ConditionVisualNode>();
            var visited = new HashSet<ConditionVisualNode> { StartNode };

            // Compute topological order via Kahn's algorithm on reachable non-terminal nodes
            var reachableSet = new HashSet<ConditionVisualNode> { StartNode };
            var bfs = new Queue<ConditionVisualNode>();
            bfs.Enqueue(StartNode);
            while (bfs.Count > 0)
            {
                ConditionVisualNode cur = bfs.Dequeue();
                foreach (ConditionVisualNode next in GetOutgoingTargets(cur))
                {
                    if (next != null && !next.IsTerminal && reachableSet.Add(next))
                    {
                        bfs.Enqueue(next);
                    }
                }
            }

            var inDegree = reachableSet.ToDictionary(n => n, _ => 0);
            foreach (ConditionVisualNode u in reachableSet)
            {
                foreach (ConditionVisualNode v in GetOutgoingTargets(u).Distinct())
                {
                    if (v != null && reachableSet.Contains(v))
                    {
                        inDegree[v]++;
                    }
                }
            }

            var topoQueue = new Queue<ConditionVisualNode>();
            topoQueue.Enqueue(StartNode);
            var topoOrder = new List<ConditionVisualNode>();
            while (topoQueue.Count > 0)
            {
                ConditionVisualNode u = topoQueue.Dequeue();
                topoOrder.Add(u);
                if (u.IsCondition)
                {
                    reachableConditions.Add(u);
                }

                int uCol = col.GetValueOrDefault(u, 0);
                int uLane = lane.GetValueOrDefault(u, 0);

                // Process True/Start edge first so the main happy path stays on lane uLane
                if (u.IsStart && u.StartTarget != null && reachableSet.Contains(u.StartTarget))
                {
                    ConditionVisualNode v = u.StartTarget;
                    col[v] = Math.Max(col.GetValueOrDefault(v, 0), uCol + 1);
                    if (!lane.ContainsKey(v)) lane[v] = uLane;
                    if (--inDegree[v] == 0) topoQueue.Enqueue(v);
                }
                else if (u.IsCondition)
                {
                    bool bothBranchToConditions =
                        u.TrueTarget != null && reachableSet.Contains(u.TrueTarget) &&
                        u.FalseTarget != null && reachableSet.Contains(u.FalseTarget) &&
                        u.TrueTarget != u.FalseTarget;

                    if (u.TrueTarget != null && reachableSet.Contains(u.TrueTarget))
                    {
                        ConditionVisualNode v = u.TrueTarget;
                        col[v] = Math.Max(col.GetValueOrDefault(v, 0), uCol + 1);
                        if (!lane.ContainsKey(v)) lane[v] = uLane;
                        else lane[v] = Math.Min(lane[v], uLane);
                        if (--inDegree[v] == 0) topoQueue.Enqueue(v);
                    }

                    if (u.FalseTarget != null && reachableSet.Contains(u.FalseTarget) && u.FalseTarget != u.TrueTarget)
                    {
                        ConditionVisualNode v = u.FalseTarget;
                        col[v] = Math.Max(col.GetValueOrDefault(v, 0), uCol + 1);
                        int preferredFalseLane = bothBranchToConditions ? uLane + 1 : uLane;
                        if (!lane.ContainsKey(v)) lane[v] = preferredFalseLane;
                        if (--inDegree[v] == 0) topoQueue.Enqueue(v);
                    }
                }
            }

            // Include any remaining reachable condition nodes (defensive)
            foreach (ConditionVisualNode n in reachableSet)
            {
                if (n.IsCondition && !reachableConditions.Contains(n))
                {
                    reachableConditions.Add(n);
                    col.TryAdd(n, 1);
                    lane.TryAdd(n, 0);
                }
            }

            int maxConditionCol = reachableConditions.Count > 0 ? reachableConditions.Max(n => col[n]) : 0;
            int terminalCol = maxConditionCol + 1;

            // Group nodes by column
            var columns = new Dictionary<int, List<ConditionVisualNode>>();
            void AddToColumn(int c, ConditionVisualNode n)
            {
                if (!columns.TryGetValue(c, out List<ConditionVisualNode> list))
                {
                    list = new List<ConditionVisualNode>();
                    columns[c] = list;
                }
                list.Add(n);
            }

            AddToColumn(0, StartNode);
            foreach (ConditionVisualNode cNode in reachableConditions)
            {
                AddToColumn(col[cNode], cNode);
            }

            // Compute X coordinate for each column based on widest node in each column
            var colX = new Dictionary<int, double>();
            double curX = 40;
            for (int c = 0; c <= terminalCol; c++)
            {
                colX[c] = curX;
                if (columns.TryGetValue(c, out List<ConditionVisualNode> list) && list.Count > 0)
                {
                    double maxW = list.Max(n => GetNodeSize(n).Width);
                    curX += maxW + HorizontalGap;
                }
            }

            // Compute vertical Y baseline per lane across all columns so horizontal chains align cleanly
            int maxLane = lane.Values.DefaultIfEmpty(0).Max();
            var laneHeight = new Dictionary<int, double>();
            for (int l = 0; l <= maxLane; l++)
            {
                double maxH = reachableConditions
                    .Where(n => lane.GetValueOrDefault(n, 0) == l)
                    .Select(n => GetNodeSize(n).Height)
                    .DefaultIfEmpty(116)
                    .Max();
                laneHeight[l] = maxH;
            }

            var laneY = new Dictionary<int, double>();
            double curY = 48;
            for (int l = 0; l <= maxLane; l++)
            {
                laneY[l] = curY;
                curY += laneHeight[l] + VerticalGap;
            }

            // Place StartNode vertically centered with lane 0
            double startHeight = GetNodeSize(StartNode).Height;
            StartNode.Location = new Point(Math.Round(colX[0]), Math.Round(laneY[0] + Math.Max(0, (laneHeight[0] - startHeight) / 2.0)));

            // Place condition nodes column by column, preventing any same-column overlap
            double lowestMainBottom = laneY[0] + laneHeight[0];
            for (int c = 1; c <= maxConditionCol; c++)
            {
                if (!columns.TryGetValue(c, out List<ConditionVisualNode> list))
                {
                    continue;
                }

                list.Sort((a, b) => lane.GetValueOrDefault(a, 0).CompareTo(lane.GetValueOrDefault(b, 0)));
                double minNextY = 48;
                foreach (ConditionVisualNode n in list)
                {
                    double desiredY = laneY.GetValueOrDefault(lane.GetValueOrDefault(n, 0), minNextY);
                    double placedY = Math.Max(desiredY, minNextY);
                    n.Location = new Point(Math.Round(colX[c]), Math.Round(placedY));

                    double bottom = placedY + GetNodeSize(n).Height;
                    minNextY = bottom + VerticalGap;
                    lowestMainBottom = Math.Max(lowestMainBottom, bottom);
                }
            }

            // Place ResultTrue on lane 0 and ResultFalse cleanly underneath the main flow
            double trueHeight = GetNodeSize(ResultTrueNode).Height;
            double falseHeight = GetNodeSize(ResultFalseNode).Height;
            double trueY = laneY[0] + Math.Max(0, (laneHeight[0] - trueHeight) / 2.0);
            double falseY = Math.Max(trueY + trueHeight + 48, lowestMainBottom + 24);
            ResultTrueNode.Location = new Point(Math.Round(colX[terminalCol]), Math.Round(trueY));
            ResultFalseNode.Location = new Point(Math.Round(colX[terminalCol]), Math.Round(falseY));

            lowestMainBottom = Math.Max(lowestMainBottom, falseY + falseHeight);

            // Place any detached (unreachable) condition nodes neatly in a row below the main graph
            List<ConditionVisualNode> detachedNodes = Nodes.Where(n => n.IsDetached).ToList();
            if (detachedNodes.Count > 0)
            {
                double dx = 40;
                double dy = lowestMainBottom + DetachedGapY;
                foreach (ConditionVisualNode detached in detachedNodes)
                {
                    detached.Location = new Point(Math.Round(dx), Math.Round(dy));
                    dx += GetNodeSize(detached).Width + DetachedGapX;
                }
            }
        }

        private Size GetNodeSize(ConditionVisualNode node)
        {
            if (node.MeasuredSize.Width > 20 && node.MeasuredSize.Height > 20)
            {
                return node.MeasuredSize;
            }

            if (node.IsStart) return new Size(124, 54);
            if (node.IsTerminal) return new Size(134, 54);
            if (node.IsCollapsed) return new Size(270, 44);

            return node.Model switch
            {
                ConditionLeafViewModel => new Size(305, 134),
                ConditionBoolLiteralViewModel => new Size(235, 98),
                ConditionComparisonViewModel cmp => EstimateComparisonSize(cmp),
                ConditionFunctionViewModel => new Size(295, 146),
                ConditionComplexLeafViewModel => new Size(310, 104),
                _ => new Size(280, 118)
            };
        }

        private static Size EstimateComparisonSize(ConditionComparisonViewModel cmp)
        {
            Size left = EstimateExpressionSize(cmp.LeftSide);
            Size right = EstimateExpressionSize(cmp.RightSide);
            double width = Math.Clamp(Math.Max(left.Width, right.Width) + 56, 330, 540);
            double height = 46 + left.Height + 34 + right.Height + 20;
            return new Size(width, height);
        }

        private static Size EstimateExpressionSize(ExpressionNodeViewModel expr)
        {
            return expr switch
            {
                PlotRefExpressionViewModel p => new Size(270, string.IsNullOrWhiteSpace(p.PlotPath) ? 34 : 56),
                LiteralExpressionViewModel => new Size(160, 30),
                FunctionExpressionViewModel => new Size(260, 68),
                ArithmeticExpressionViewModel arith => EstimateArithmeticSize(arith),
                _ => new Size(220, 32)
            };
        }

        private static Size EstimateArithmeticSize(ArithmeticExpressionViewModel arith)
        {
            double maxChildWidth = 220;
            double totalHeight = 36;
            foreach (ExpressionNodeViewModel operand in arith.Operands)
            {
                Size childSize = EstimateExpressionSize(operand);
                maxChildWidth = Math.Max(maxChildWidth, childSize.Width + 18);
                totalHeight += childSize.Height + 4;
            }
            return new Size(Math.Min(maxChildWidth, 490), totalHeight + 10);
        }

        #endregion

        #region Subscriptions & Helpers

        private void SubscribeModel(ConditionNodeViewModel model)
        {
            SubscribePropertyChanged(model);
            if (model is ConditionComparisonViewModel cmp)
            {
                SubscribeExpression(cmp.LeftSide);
                SubscribeExpression(cmp.RightSide);
            }
        }

        private void SubscribeExpression(ExpressionNodeViewModel expr)
        {
            if (expr == null) return;
            SubscribePropertyChanged(expr);
            if (expr is ArithmeticExpressionViewModel arith)
            {
                SubscribeCollectionChanged(arith.Operands);
                foreach (ExpressionNodeViewModel op in arith.Operands)
                {
                    SubscribeExpression(op);
                }
            }
        }

        private void SubscribePropertyChanged(INotifyPropertyChanged npc)
        {
            if (npc != null && _subscribedProperties.Add(npc))
            {
                npc.PropertyChanged += OnModelPropertyChanged;
            }
        }

        private void SubscribeCollectionChanged(INotifyCollectionChanged ncc)
        {
            if (ncc != null && _subscribedCollections.Add(ncc))
            {
                ncc.CollectionChanged += OnModelCollectionChanged;
            }
        }

        private void OnModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_suppressPropertySync)
            {
                return;
            }

            if (sender is ConditionNodeViewModel nodeModel)
            {
                FindVisualNode(nodeModel)?.RefreshAppearance();
            }

            if (sender is ConditionComparisonViewModel cmp &&
                (e.PropertyName == nameof(ConditionComparisonViewModel.LeftSide) ||
                 e.PropertyName == nameof(ConditionComparisonViewModel.RightSide)))
            {
                SubscribeExpression(cmp.LeftSide);
                SubscribeExpression(cmp.RightSide);
            }

            CommitFlowToGraphRoot();
        }

        private void OnModelCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (_suppressPropertySync)
            {
                return;
            }

            CommitFlowToGraphRoot();
        }

        private bool CanReach(ConditionVisualNode from, ConditionVisualNode target)
        {
            if (from == target) return true;
            var visited = new HashSet<ConditionVisualNode> { from };
            var queue = new Queue<ConditionVisualNode>();
            queue.Enqueue(from);
            while (queue.Count > 0)
            {
                ConditionVisualNode cur = queue.Dequeue();
                foreach (ConditionVisualNode next in GetOutgoingTargets(cur))
                {
                    if (next == target) return true;
                    if (next != null && visited.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }
            return false;
        }

        private static ConditionVisualNode GetPinTarget(ConditionPin pin)
        {
            return pin.Kind switch
            {
                FlowPinKind.StartOut => pin.Owner.StartTarget,
                FlowPinKind.TrueOut => pin.Owner.TrueTarget,
                FlowPinKind.FalseOut => pin.Owner.FalseTarget,
                _ => null
            };
        }

        private static void SetPinTarget(ConditionPin pin, ConditionVisualNode target)
        {
            switch (pin.Kind)
            {
                case FlowPinKind.StartOut:
                    pin.Owner.StartTarget = target;
                    break;
                case FlowPinKind.TrueOut:
                    pin.Owner.TrueTarget = target;
                    break;
                case FlowPinKind.FalseOut:
                    pin.Owner.FalseTarget = target;
                    break;
            }
        }

        private void RefreshGeneratedExpression()
        {
            GeneratedExpression = GraphRoot != null
                ? (GraphRoot.IsFullyParsed ? GraphRoot.Serialize() : GraphRoot.RawText)
                : string.Empty;
        }

        private static ConditionNodeViewModel CreateLeafModel(ConditionNodeKind kind)
        {
            return kind switch
            {
                ConditionNodeKind.BoolCondition => ConditionLeafViewModel.Create(PlotVarType.Bool, 0, ComparisonOperator.Equal, true, "0", null),
                ConditionNodeKind.IntCondition => ConditionLeafViewModel.Create(PlotVarType.Int, 0, ComparisonOperator.Equal, false, "0", null),
                ConditionNodeKind.FloatCondition => ConditionLeafViewModel.Create(PlotVarType.Float, 0, ComparisonOperator.Equal, false, "0", null),
                ConditionNodeKind.Expression => ConditionComparisonViewModel.Create(
                    PlotRefExpressionViewModel.Create(PlotVarType.Int, 0),
                    ComparisonOperator.Equal,
                    LiteralExpressionViewModel.Create("i0"),
                    null),
                ConditionNodeKind.Function => ConditionFunctionViewModel.Create("", 0, null),
                ConditionNodeKind.BoolLiteral => ConditionBoolLiteralViewModel.Create(true, null),
                ConditionNodeKind.RawExpression => ConditionComplexLeafViewModel.Create("Bool false", null),
                _ => null
            };
        }

        private static ConditionNodeViewModel DeepCloneLeaf(ConditionNodeViewModel source)
        {
            return DeepCloneAst(source, null);
        }

        private static ConditionNodeViewModel DeepCloneAst(ConditionNodeViewModel source, ConditionGroupViewModel newParent)
        {
            switch (source)
            {
                case ConditionLeafViewModel leaf:
                    return ConditionLeafViewModel.Create(leaf.PlotType, leaf.PlotIndex, leaf.Operator, leaf.BoolValue, leaf.NumericValue, newParent);
                case ConditionBoolLiteralViewModel literal:
                    return ConditionBoolLiteralViewModel.Create(literal.Value, newParent);
                case ConditionFunctionViewModel func:
                    return ConditionFunctionViewModel.Create(func.FunctionName, func.Value, newParent, func.Tag);
                case ConditionComplexLeafViewModel complex:
                    return ConditionComplexLeafViewModel.Create(complex.RawExpression, newParent);
                case ConditionComparisonViewModel cmp:
                    return ConditionComparisonViewModel.Create(
                        CloneExpression(cmp.LeftSide), cmp.Operator, CloneExpression(cmp.RightSide), newParent);
                case ConditionGroupViewModel group:
                    var clonedGroup = new ConditionGroupViewModel
                    {
                        LogicalOperator = group.LogicalOperator,
                        IsNegated = group.IsNegated,
                        UseExplicitBoolNegation = group.UseExplicitBoolNegation,
                        Parent = newParent
                    };
                    foreach (ConditionNodeViewModel child in group.Children)
                    {
                        ConditionNodeViewModel childClone = DeepCloneAst(child, clonedGroup);
                        if (childClone != null)
                        {
                            clonedGroup.Children.Add(childClone);
                        }
                    }
                    return clonedGroup;
                default:
                    return null;
            }
        }

        private static ExpressionNodeViewModel CloneExpression(ExpressionNodeViewModel expr)
        {
            return expr switch
            {
                PlotRefExpressionViewModel p => PlotRefExpressionViewModel.Create(p.PlotType, p.PlotIndex),
                LiteralExpressionViewModel l => LiteralExpressionViewModel.Create(l.Value),
                FunctionExpressionViewModel f => FunctionExpressionViewModel.Create(f.FunctionName, f.Value, f.Tag),
                ArithmeticExpressionViewModel a => ArithmeticExpressionViewModel.Create(a.Operator, a.Operands.Select(CloneExpression)),
                _ => LiteralExpressionViewModel.Create(expr?.Serialize() ?? "i0")
            };
        }

        #endregion
    }
}
