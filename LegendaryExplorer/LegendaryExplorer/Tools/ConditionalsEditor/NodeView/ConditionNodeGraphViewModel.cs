using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.ConditionalsEditor.GraphView;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.PlotElements;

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

        internal int NodeId { get; set; }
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

        /// <summary>
        /// Live world-space position while Nodify is preview-dragging this node (before Location is committed on drop).
        /// </summary>
        public Point? DragPreviewLocation { get; set; }

        /// <summary>
        /// Current visual world-space location (live drag preview if dragging, otherwise committed Location).
        /// </summary>
        public Point EffectiveLocation => DragPreviewLocation ?? Location;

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

    public readonly record struct ExpressionHighlightSpan(int Start, int Length);

    public readonly record struct GroupDividerLine(Point Start, Point End, Point BadgeCenter, string Label);

    public sealed class ConditionGroupBranch
    {
        public IReadOnlyList<ConditionVisualNode> MemberNodes { get; init; } = [];
        public IReadOnlyList<ConditionGroupFrame> ChildFrames { get; init; } = [];
        public Rect Bounds { get; set; }
    }

    /// <summary>
    /// Visual backdrop group frame rendered behind condition cards to make nested OR / AND / NOT scopes
    /// immediately obvious on the sequential Kismet canvas.
    /// </summary>
    public sealed class ConditionGroupFrame
    {
        public LogicalOperator LogicalOperator { get; init; }
        public bool IsNegated { get; init; }
        public int NestingDepth { get; init; }
        public IReadOnlyList<ConditionVisualNode> MemberNodes { get; init; } = [];
        public IReadOnlyList<ConditionGroupFrame> ChildFrames { get; init; } = [];
        public IReadOnlyList<ConditionGroupBranch> Branches { get; init; } = [];
        public List<GroupDividerLine> Dividers { get; } = new();
        public int ExprStart { get; init; }
        public int ExprLength { get; init; }

        public Rect Bounds { get; set; }
        public Rect HeaderRect { get; set; }
        public bool HasSelectedMember { get; set; }
        public bool IsFullySelected { get; set; }

        public bool IsOr => LogicalOperator == LogicalOperator.Or;

        public string Label => (IsNegated, LogicalOperator) switch
        {
            (true, LogicalOperator.And) => "NOT (AND)",
            (true, LogicalOperator.Or) => "NOT (OR)",
            (false, LogicalOperator.Or) => "OR",
            _ => "AND"
        };

        public string Subtitle => (IsNegated, LogicalOperator) switch
        {
            (true, LogicalOperator.And) => "must NOT all pass",
            (true, LogicalOperator.Or) => "none may pass",
            (false, LogicalOperator.Or) => "any branch passes",
            _ => "all must pass"
        };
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

        public const int MaxHistoryEntries = 100;
        private static readonly TimeSpan InlineEditCoalesceWindow = TimeSpan.FromMilliseconds(1500);

        private sealed record VisualNodeSnapshot(
            int NodeId,
            FlowNodeRole Role,
            ConditionNodeViewModel Model,
            Point Location,
            bool IsCollapsed,
            Size MeasuredSize,
            int? StartTargetId,
            int? TrueTargetId,
            int? FalseTargetId);

        private sealed record FlowGraphSnapshot(
            IReadOnlyList<VisualNodeSnapshot> Nodes,
            int[] SelectedNodeIds,
            ConditionGroupViewModel RootGroup,
            Dictionary<ConditionNodeViewModel, int> RootLeafNodeIds);

        private sealed record HistoryEntry(
            FlowGraphSnapshot Snapshot,
            string Description,
            bool AffectsExpression,
            bool IsLocationOnly);

        private sealed record InlineEditCoalesceState(
            object Target,
            string PropertyName,
            DateTime TimestampUtc,
            bool IsPlotTypeCascade,
            PlotVarType CascadePlotType);

        private readonly HashSet<INotifyPropertyChanged> _subscribedProperties = new();
        private readonly HashSet<ConditionVisualNode> _subscribedVisuals = new();
        private readonly HashSet<INotifyCollectionChanged> _subscribedCollections = new();
        private readonly Dictionary<ConditionVisualNode, List<ExpressionHighlightSpan>> _nodeExpressionSpans = new();
        private readonly List<HistoryEntry> _undoStack = new();
        private readonly List<HistoryEntry> _redoStack = new();
        private Dictionary<ConditionNodeViewModel, int> _currentRootLeafNodeIds = new();
        private FlowGraphSnapshot _currentSnapshot;
        private FlowGraphSnapshot _moveStartSnapshot;
        private List<ConditionConnection> _cuttingBatch;
        private InlineEditCoalesceState _activeInlineEdit;
        private int _nextNodeId = 1;
        private string _lastSyncedSignature;
        private bool _suppressPropertySync;
        private bool _suppressSelectionEvents;
        private bool _isInAtomicEdit;
        private bool _atomicEditChanged;

        public ConditionGraphRootViewModel GraphRoot { get; }
        public MEGame Game => GraphRoot?.Game ?? MEGame.LE3;
        public ConditionalSyntaxMode SyntaxMode => GraphRoot?.SyntaxMode ?? ConditionalSyntaxMode.Cnd;

        public bool IsFullyParsed => GraphRoot?.IsFullyParsed ?? false;
        public bool IsReadOnly => !IsFullyParsed;
        public string RawText => GraphRoot?.RawText;

        public ConditionVisualNode StartNode { get; private set; }
        public ConditionVisualNode ResultTrueNode { get; private set; }
        public ConditionVisualNode ResultFalseNode { get; private set; }

        public ObservableCollection<ConditionVisualNode> Nodes { get; } = new();
        public ObservableCollection<ConditionConnection> Connections { get; } = new();
        public ObservableCollection<ConditionVisualNode> SelectedNodes { get; } = new();
        public ObservableCollection<ConditionGroupFrame> GroupFrames { get; } = new();

        public IReadOnlyList<ExpressionHighlightSpan> HighlightedSpans { get; private set; } = [];

        public event EventHandler VisualOverlayChanged;
        public event EventHandler HighlightedSpansChanged;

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

        public bool CanUndo => IsFullyParsed && _undoStack.Count > 0;
        public bool CanRedo => IsFullyParsed && _redoStack.Count > 0;
        public IReadOnlyList<string> UndoDescriptions => GetHistoryDescriptions(_undoStack);
        public IReadOnlyList<string> RedoDescriptions => GetHistoryDescriptions(_redoStack);

        public ICommand UndoCommand { get; }
        public ICommand RedoCommand { get; }
        public ICommand ConnectCommand { get; }
        public ICommand DisconnectCommand { get; }
        public ICommand RemoveConnectionCommand { get; }
        public ICommand CuttingStartedCommand { get; }
        public ICommand CuttingCompletedCommand { get; }
        public ICommand MoveStartedCommand { get; }
        public ICommand MoveCompletedCommand { get; }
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

            UndoCommand = new RelayCommand(param => Undo(param as int? ?? 1));
            RedoCommand = new RelayCommand(param => Redo(param as int? ?? 1));
            ConnectCommand = new RelayCommand(HandleConnectCommand);
            DisconnectCommand = new RelayCommand(HandleDisconnectCommand);
            RemoveConnectionCommand = new RelayCommand(HandleRemoveConnectionCommand);
            CuttingStartedCommand = new GenericCommand(BeginCutting);
            CuttingCompletedCommand = new GenericCommand(CompleteCutting);
            MoveStartedCommand = new GenericCommand(BeginMove);
            MoveCompletedCommand = new GenericCommand(CompleteMove);
            AutoLayoutCommand = new GenericCommand(() => AutoLayout(recordHistory: true));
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

            SelectedNodes.CollectionChanged += SelectedNodes_CollectionChanged;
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
                FlowGraphSnapshot before = _currentSnapshot;
                BuildFlowFromGraphRoot(applyAutoLayout: true);
                if (before != null && IsFullyParsed)
                {
                    RecordHistoryEntry(before, "Sync changes from Graph View", affectsExpression: true, isLocationOnly: false);
                }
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

            foreach (ConditionVisualNode visual in _subscribedVisuals)
            {
                visual.PropertyChanged -= OnVisualNodePropertyChanged;
            }
            _subscribedVisuals.Clear();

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

        /// <summary>
        /// Saves or clears a user-defined semantic label for a Bool, Int, or Float plot element in <see cref="PlotDatabases"/>
        /// and refreshes all matching plot nodes without marking the conditional bytecode modified.
        /// </summary>
        public void SetPlotSemanticLabel(IPlotElementReference plotElement, string newLabel, string appDataFolder = null)
        {
            if (plotElement == null)
            {
                return;
            }

            SetPlotSemanticLabel(plotElement.PlotType, plotElement.PlotIndex, newLabel, plotElement.Game, appDataFolder);
        }

        /// <summary>
        /// Saves or clears a user-defined semantic label for a Bool, Int, or Float plot element in <see cref="PlotDatabases"/>
        /// and refreshes all matching plot nodes without marking the conditional bytecode modified.
        /// </summary>
        public void SetPlotSemanticLabel(PlotVarType plotType, int plotIndex, string newLabel, MEGame? game = null, string appDataFolder = null)
        {
            MEGame targetGame = game ?? Game;
            if (!targetGame.IsGame1() && !targetGame.IsGame2() && !targetGame.IsGame3())
            {
                return;
            }

            PlotElementType elementType = PlotElementLabelHelper.ToPlotElementType(plotType);
            string folder = appDataFolder ?? AppDirectories.AppDataFolder;
            PlotDatabases.SetUserPlotLabel(plotIndex, elementType, targetGame, newLabel, folder);
            RefreshPlotLabels(targetGame, elementType, plotIndex);
        }

        /// <summary>
        /// Refreshes displayed plot labels for all nodes in this canvas and underlying <see cref="GraphRoot"/>
        /// matching the given game, plot element type, and plot ID.
        /// </summary>
        public void RefreshPlotLabels(MEGame changedGame, PlotElementType elementType, int plotId)
        {
            if (!PlotElementLabelHelper.MatchesGame(Game, changedGame))
            {
                return;
            }

            bool prevSuppress = _suppressPropertySync;
            _suppressPropertySync = true;
            try
            {
                foreach (ConditionVisualNode node in Nodes)
                {
                    if (node.Model != null)
                    {
                        ConditionGraphRootViewModel.RefreshNodePlotLabels(node.Model, elementType, plotId);
                    }
                }

                GraphRoot?.RefreshPlotLabels(changedGame, elementType, plotId);
            }
            finally
            {
                _suppressPropertySync = prevSuppress;
            }
        }

        #region Expression Compare Editing

        public void SetComparisonSideKind(ConditionComparisonViewModel cmp, bool isRightSide, ExpressionKind newKind)
        {
            if (cmp == null || !IsFullyParsed)
            {
                return;
            }

            ExpressionNodeViewModel current = isRightSide ? cmp.RightSide : cmp.LeftSide;
            if (current?.Kind == newKind)
            {
                return;
            }

            ExpressionNodeViewModel replacement = CreateExpressionForKind(newKind, current);
            string sideName = isRightSide ? "right" : "left";
            RunAtomicEdit($"Change {sideName} expression to {FormatExpressionKind(newKind)}", () =>
            {
                if (isRightSide)
                {
                    cmp.RightSide = replacement;
                }
                else
                {
                    cmp.LeftSide = replacement;
                }
                SubscribeExpression(replacement);
            });
        }

        public void AddElementToComparisonSide(ConditionComparisonViewModel cmp, bool isRightSide, ExpressionKind elementKind)
        {
            if (cmp == null || !IsFullyParsed)
            {
                return;
            }

            ExpressionNodeViewModel current = isRightSide ? cmp.RightSide : cmp.LeftSide;
            ExpressionNodeViewModel newElement = CreateDefaultExpression(elementKind);
            string sideName = isRightSide ? "right" : "left";
            RunAtomicEdit($"Add {FormatExpressionKind(elementKind)} to {sideName} expression", () =>
            {
                if (current is ArithmeticExpressionViewModel arith)
                {
                    arith.Operands.Add(newElement);
                    SubscribeExpression(newElement);
                }
                else
                {
                    ExpressionNodeViewModel first = current ?? CreateDefaultExpression(ExpressionKind.Plot);
                    var wrapped = ArithmeticExpressionViewModel.Create(ArithmeticOperator.Add, [first, newElement]);
                    if (isRightSide)
                    {
                        cmp.RightSide = wrapped;
                    }
                    else
                    {
                        cmp.LeftSide = wrapped;
                    }
                    SubscribeExpression(wrapped);
                }
            });
        }

        public void ResetComparisonSide(ConditionComparisonViewModel cmp, bool isRightSide)
        {
            if (cmp == null || !IsFullyParsed)
            {
                return;
            }

            ExpressionNodeViewModel current = isRightSide ? cmp.RightSide : cmp.LeftSide;
            if (current == null)
            {
                return;
            }

            ExpressionNodeViewModel replacement;
            string description;
            string sideName = isRightSide ? "right" : "left";
            if (current is ArithmeticExpressionViewModel arith && arith.Operands.Count > 0)
            {
                replacement = arith.Operands[0];
                description = $"Collapse {sideName} math expression";
            }
            else if (current is not LiteralExpressionViewModel)
            {
                replacement = CreateDefaultExpression(ExpressionKind.Literal);
                description = $"Clear {sideName} expression to literal";
            }
            else
            {
                return;
            }

            RunAtomicEdit(description, () =>
            {
                if (isRightSide)
                {
                    cmp.RightSide = replacement;
                }
                else
                {
                    cmp.LeftSide = replacement;
                }
                SubscribeExpression(replacement);
            });
        }

        public void SwapComparisonSides(ConditionComparisonViewModel cmp)
        {
            if (cmp == null || !IsFullyParsed)
            {
                return;
            }

            RunAtomicEdit("Swap comparison sides", () =>
            {
                (cmp.LeftSide, cmp.RightSide) = (cmp.RightSide, cmp.LeftSide);
            });
        }

        public void AddArithmeticOperand(ArithmeticExpressionViewModel arith, ExpressionKind elementKind)
        {
            if (arith == null || !IsFullyParsed)
            {
                return;
            }

            ExpressionNodeViewModel newElement = CreateDefaultExpression(elementKind);
            RunAtomicEdit($"Add {FormatExpressionKind(elementKind)} operand", () =>
            {
                arith.Operands.Add(newElement);
                SubscribeExpression(newElement);
            });
        }

        public void SetArithmeticOperandKind(ArithmeticExpressionViewModel arith, ExpressionNodeViewModel operand, ExpressionKind newKind)
        {
            if (arith == null || operand == null || !IsFullyParsed || operand.Kind == newKind)
            {
                return;
            }

            int idx = arith.Operands.IndexOf(operand);
            if (idx < 0)
            {
                return;
            }

            ExpressionNodeViewModel replacement = CreateExpressionForKind(newKind, operand);
            RunAtomicEdit($"Change operand to {FormatExpressionKind(newKind)}", () =>
            {
                arith.Operands[idx] = replacement;
                SubscribeExpression(replacement);
            });
        }

        public void RemoveArithmeticOperand(ConditionComparisonViewModel cmp, ArithmeticExpressionViewModel arith, ExpressionNodeViewModel operand)
        {
            if (cmp == null || arith == null || operand == null || !IsFullyParsed)
            {
                return;
            }

            int idx = arith.Operands.IndexOf(operand);
            if (idx < 0)
            {
                return;
            }

            RunAtomicEdit("Remove expression element", () =>
            {
                if (arith.Operands.Count > 2)
                {
                    arith.Operands.RemoveAt(idx);
                }
                else if (arith.Operands.Count == 2)
                {
                    ExpressionNodeViewModel remaining = arith.Operands[idx == 0 ? 1 : 0];
                    if (TryReplaceExpression(cmp, arith, remaining))
                    {
                        SubscribeExpression(remaining);
                    }
                    else
                    {
                        arith.Operands.RemoveAt(idx);
                    }
                }
                else
                {
                    ExpressionNodeViewModel fallback = CreateDefaultExpression(ExpressionKind.Literal);
                    if (TryReplaceExpression(cmp, arith, fallback))
                    {
                        SubscribeExpression(fallback);
                    }
                }
            });
        }

        private ExpressionNodeViewModel CreateExpressionForKind(ExpressionKind kind, ExpressionNodeViewModel existing)
        {
            return kind switch
            {
                ExpressionKind.Plot => existing is ArithmeticExpressionViewModel a && a.Operands.OfType<PlotRefExpressionViewModel>().FirstOrDefault() is { } existingPlot
                    ? CloneExpression(existingPlot)
                    : CreateDefaultExpression(ExpressionKind.Plot),
                ExpressionKind.Literal => existing is ArithmeticExpressionViewModel a && a.Operands.OfType<LiteralExpressionViewModel>().FirstOrDefault() is { } existingLit
                    ? CloneExpression(existingLit)
                    : CreateDefaultExpression(ExpressionKind.Literal),
                ExpressionKind.Function => existing is ArithmeticExpressionViewModel a && a.Operands.OfType<FunctionExpressionViewModel>().FirstOrDefault() is { } existingFn
                    ? CloneExpression(existingFn)
                    : CreateDefaultExpression(ExpressionKind.Function),
                ExpressionKind.Arithmetic => existing is not null and not ArithmeticExpressionViewModel
                    ? ArithmeticExpressionViewModel.Create(ArithmeticOperator.Add, [existing, CreateDefaultExpression(ExpressionKind.Plot)])
                    : CreateDefaultExpression(ExpressionKind.Arithmetic),
                _ => CreateDefaultExpression(ExpressionKind.Literal)
            };
        }

        private ExpressionNodeViewModel CreateDefaultExpression(ExpressionKind kind)
        {
            bool isUs = SyntaxMode == ConditionalSyntaxMode.UnrealScript;
            return kind switch
            {
                ExpressionKind.Plot => PlotRefExpressionViewModel.Create(PlotVarType.Int, 0, Game, SyntaxMode),
                ExpressionKind.Literal => LiteralExpressionViewModel.Create(isUs ? "0" : "i0"),
                ExpressionKind.Function => isUs
                    ? FunctionExpressionViewModel.Create("GetLocalIntegerVariable", 0, "", SyntaxMode)
                    : FunctionExpressionViewModel.Create("", 0, null, SyntaxMode),
                ExpressionKind.Arithmetic => ArithmeticExpressionViewModel.Create(
                    ArithmeticOperator.Add,
                    [
                        PlotRefExpressionViewModel.Create(PlotVarType.Int, 0, Game, SyntaxMode),
                        LiteralExpressionViewModel.Create(isUs ? "0" : "i0")
                    ]),
                _ => LiteralExpressionViewModel.Create(isUs ? "0" : "i0")
            };
        }

        private static bool TryReplaceExpression(ConditionComparisonViewModel cmp, ExpressionNodeViewModel target, ExpressionNodeViewModel replacement)
        {
            if (ReferenceEquals(cmp.LeftSide, target))
            {
                cmp.LeftSide = replacement;
                return true;
            }

            if (ReferenceEquals(cmp.RightSide, target))
            {
                cmp.RightSide = replacement;
                return true;
            }

            return TryReplaceInSubExpression(cmp.LeftSide, target, replacement)
                || TryReplaceInSubExpression(cmp.RightSide, target, replacement);
        }

        private static bool TryReplaceInSubExpression(ExpressionNodeViewModel container, ExpressionNodeViewModel target, ExpressionNodeViewModel replacement)
        {
            if (container is not ArithmeticExpressionViewModel arith)
            {
                return false;
            }

            for (int i = 0; i < arith.Operands.Count; i++)
            {
                if (ReferenceEquals(arith.Operands[i], target))
                {
                    arith.Operands[i] = replacement;
                    return true;
                }

                if (TryReplaceInSubExpression(arith.Operands[i], target, replacement))
                {
                    return true;
                }
            }

            return false;
        }

        private static string FormatExpressionKind(ExpressionKind kind) => kind switch
        {
            ExpressionKind.Plot => "Plot",
            ExpressionKind.Literal => "Literal",
            ExpressionKind.Function => "Function",
            ExpressionKind.Arithmetic => "Math",
            _ => kind.ToString()
        };

        #endregion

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
                GroupFrames.Clear();
                _nodeExpressionSpans.Clear();

                StartNode = new ConditionVisualNode(FlowNodeRole.Start) { NodeId = _nextNodeId++ };
                ResultTrueNode = new ConditionVisualNode(FlowNodeRole.ResultTrue) { NodeId = _nextNodeId++ };
                ResultFalseNode = new ConditionVisualNode(FlowNodeRole.ResultFalse) { NodeId = _nextNodeId++ };

                var leafToVisual = new Dictionary<ConditionNodeViewModel, ConditionVisualNode>();
                if (GraphRoot?.RootGroup != null && GraphRoot.IsFullyParsed)
                {
                    Nodes.Add(StartNode);
                    ConditionVisualNode entry = ProjectAstNode(GraphRoot.RootGroup, ResultTrueNode, ResultFalseNode, leafToVisual);
                    StartNode.StartTarget = entry;
                    Nodes.Add(ResultTrueNode);
                    Nodes.Add(ResultFalseNode);

                    RebuildConnectionsAndReachability();
                    RebuildExpressionSpansAndGroupFrames(GraphRoot.RootGroup, leafToVisual);
                    if (applyAutoLayout)
                    {
                        ComputeAutoLayout();
                    }
                    UpdateGroupFrameBounds();
                }

                _currentRootLeafNodeIds = leafToVisual.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.NodeId);
                _lastSyncedSignature = GraphRoot?.GetStateSignature();
                RefreshGeneratedExpression();
                RecomputeHighlightedSpans();
                _currentSnapshot = IsFullyParsed ? CaptureSnapshot() : null;
            }
            finally
            {
                _suppressPropertySync = false;
            }
        }

        private ConditionVisualNode ProjectAstNode(
            ConditionNodeViewModel astNode,
            ConditionVisualNode onTrue,
            ConditionVisualNode onFalse,
            Dictionary<ConditionNodeViewModel, ConditionVisualNode> leafToVisual)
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
                        nextEntry = ProjectAstNode(group.Children[i], onTrue: nextEntry, onFalse: onFalse, leafToVisual);
                    }
                    return nextEntry;
                }
                else
                {
                    ConditionVisualNode nextEntry = onFalse;
                    for (int i = group.Children.Count - 1; i >= 0; i--)
                    {
                        nextEntry = ProjectAstNode(group.Children[i], onTrue: onTrue, onFalse: nextEntry, leafToVisual);
                    }
                    return nextEntry;
                }
            }

            // Leaf condition (Bool/Int/Float, Comparison, Function, BoolLiteral, RawExpression)
            ConditionNodeViewModel clonedModel = DeepCloneLeaf(astNode);
            SubscribeModel(clonedModel);

            var visual = new ConditionVisualNode(FlowNodeRole.Condition, clonedModel)
            {
                NodeId = _nextNodeId++,
                TrueTarget = onTrue,
                FalseTarget = onFalse
            };
            SubscribeVisualNode(visual);
            Nodes.Add(visual);
            leafToVisual[astNode] = visual;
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
                var leafToVisual = new Dictionary<ConditionNodeViewModel, ConditionVisualNode>();
                DecompiledExpr expr = DecompileFlow(entry, ResultTrueNode, ResultFalseNode, depth: 0, leafToVisual);

                ConditionGroupViewModel newRoot;
                if (expr.IsConstTrue)
                {
                    newRoot = CreateGroup(LogicalOperator.And);
                    ConditionBoolLiteralViewModel lit = ConditionBoolLiteralViewModel.Create(true, newRoot, SyntaxMode);
                    newRoot.Children.Add(lit);
                }
                else if (expr.IsConstFalse)
                {
                    newRoot = CreateGroup(LogicalOperator.And);
                    ConditionBoolLiteralViewModel lit = ConditionBoolLiteralViewModel.Create(false, newRoot, SyntaxMode);
                    newRoot.Children.Add(lit);
                }
                else if (expr.Node is ConditionGroupViewModel group)
                {
                    group.Parent = null;
                    group.Game = Game;
                    group.SyntaxMode = SyntaxMode;
                    newRoot = group;
                }
                else
                {
                    newRoot = CreateGroup(LogicalOperator.And);
                    expr.Node.Parent = newRoot;
                    newRoot.Children.Add(expr.Node);
                }

                GraphRoot.RootGroup = newRoot;
                _currentRootLeafNodeIds = leafToVisual.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.NodeId);
                _lastSyncedSignature = GraphRoot.GetStateSignature();
                RebuildExpressionSpansAndGroupFrames(newRoot, leafToVisual);
                UpdateGroupFrameBounds();
                RefreshGeneratedExpression();
                RecomputeHighlightedSpans();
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
            int depth,
            Dictionary<ConditionNodeViewModel, ConditionVisualNode> leafToVisual)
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
                return DecompileFlow(t, localTrue, localFalse, depth + 1, leafToVisual);
            }

            DecompiledExpr MakeLeaf()
            {
                ConditionNodeViewModel leafClone = DeepCloneLeaf(node.Model);
                leafToVisual[leafClone] = node;
                return DecompiledExpr.FromNode(leafClone);
            }

            if (tIsTrue && fIsFalse)
            {
                return MakeLeaf();
            }

            if (tIsFalse && fIsTrue)
            {
                return NegateExpr(MakeLeaf(), leafToVisual);
            }

            // Direct single-step short-circuit cases (fast path)
            if (fIsFalse)
            {
                return CombineAnd(MakeLeaf(), DecompileFlow(t, localTrue, localFalse, depth + 1, leafToVisual), leafToVisual);
            }

            if (tIsTrue)
            {
                return CombineOr(MakeLeaf(), DecompileFlow(f, localTrue, localFalse, depth + 1, leafToVisual), leafToVisual);
            }

            if (tIsFalse)
            {
                return CombineAnd(NegateExpr(MakeLeaf(), leafToVisual), DecompileFlow(f, localTrue, localFalse, depth + 1, leafToVisual), leafToVisual);
            }

            if (fIsTrue)
            {
                return CombineOr(NegateExpr(MakeLeaf(), leafToVisual), DecompileFlow(t, localTrue, localFalse, depth + 1, leafToVisual), leafToVisual);
            }

            // Post-dominator factoring for nested branches:
            ConditionVisualNode andJoin = FindNearestDominatorOnPathsTo(node, targetExit: localTrue, stopBoundary: localFalse);
            if (andJoin != null)
            {
                DecompiledExpr prefix = DecompileFlow(node, localTrue: andJoin, localFalse: localFalse, depth + 1, leafToVisual);
                DecompiledExpr suffix = DecompileFlow(andJoin, localTrue: localTrue, localFalse: localFalse, depth + 1, leafToVisual);
                return CombineAnd(prefix, suffix, leafToVisual);
            }

            ConditionVisualNode orJoin = FindNearestDominatorOnPathsTo(node, targetExit: localFalse, stopBoundary: localTrue);
            if (orJoin != null)
            {
                DecompiledExpr prefix = DecompileFlow(node, localTrue: localTrue, localFalse: orJoin, depth + 1, leafToVisual);
                DecompiledExpr suffix = DecompileFlow(orJoin, localTrue: localTrue, localFalse: localFalse, depth + 1, leafToVisual);
                return CombineOr(prefix, suffix, leafToVisual);
            }

            // General if-then-else fallback: (C && T) || (NOT(C) && F)
            DecompiledExpr cExpr = MakeLeaf();
            DecompiledExpr tExpr = DecompileFlow(t, localTrue, localFalse, depth + 1, leafToVisual);
            DecompiledExpr fExpr = DecompileFlow(f, localTrue, localFalse, depth + 1, leafToVisual);
            return CombineOr(
                CombineAnd(cExpr, tExpr, leafToVisual),
                CombineAnd(NegateExpr(MakeLeaf(), leafToVisual), fExpr, leafToVisual),
                leafToVisual);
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

        private ConditionGroupViewModel CreateGroup(LogicalOperator op, bool isNegated = false)
        {
            return new ConditionGroupViewModel
            {
                LogicalOperator = op,
                IsNegated = isNegated,
                Game = Game,
                SyntaxMode = SyntaxMode
            };
        }

        private DecompiledExpr NegateExpr(DecompiledExpr expr, Dictionary<ConditionNodeViewModel, ConditionVisualNode> leafToVisual)
        {
            if (expr.IsConstTrue) return DecompiledExpr.False;
            if (expr.IsConstFalse) return DecompiledExpr.True;

            // Double negation cancels cleanly
            if (expr.Node is ConditionGroupViewModel grp && grp.IsNegated)
            {
                if (grp.Children.Count == 1)
                {
                    return DecompiledExpr.FromNode(DeepCloneAst(grp.Children[0], null, leafToVisual));
                }

                var unnegated = (ConditionGroupViewModel)DeepCloneAst(grp, null, leafToVisual);
                unnegated.IsNegated = false;
                return DecompiledExpr.FromNode(unnegated);
            }

            if (expr.Node is ConditionGroupViewModel plainGrp)
            {
                var negated = (ConditionGroupViewModel)DeepCloneAst(plainGrp, null, leafToVisual);
                negated.IsNegated = true;
                return DecompiledExpr.FromNode(negated);
            }

            ConditionGroupViewModel wrapper = CreateGroup(LogicalOperator.And, isNegated: true);
            ConditionNodeViewModel clonedChild = DeepCloneAst(expr.Node, wrapper, leafToVisual);
            wrapper.Children.Add(clonedChild);
            return DecompiledExpr.FromNode(wrapper);
        }

        private static bool TryUnwrapNegated(ConditionNodeViewModel node, out ConditionNodeViewModel inner, Dictionary<ConditionNodeViewModel, ConditionVisualNode> leafToVisual)
        {
            if (node is ConditionGroupViewModel grp && grp.IsNegated)
            {
                if (grp.Children.Count == 1)
                {
                    inner = DeepCloneAst(grp.Children[0], null, leafToVisual);
                    return true;
                }

                var copy = (ConditionGroupViewModel)DeepCloneAst(grp, null, leafToVisual);
                copy.IsNegated = false;
                inner = copy;
                return true;
            }

            inner = null;
            return false;
        }

        private DecompiledExpr CombineAnd(DecompiledExpr left, DecompiledExpr right, Dictionary<ConditionNodeViewModel, ConditionVisualNode> leafToVisual)
        {
            if (left.IsConstFalse || right.IsConstFalse) return DecompiledExpr.False;
            if (left.IsConstTrue) return right;
            if (right.IsConstTrue) return left;

            // De Morgan fold: NOT(A) && NOT(B) -> NOT(A || B)
            if (TryUnwrapNegated(left.Node, out ConditionNodeViewModel leftInner, leafToVisual) &&
                TryUnwrapNegated(right.Node, out ConditionNodeViewModel rightInner, leafToVisual))
            {
                DecompiledExpr orCombined = CombineOr(DecompiledExpr.FromNode(leftInner), DecompiledExpr.FromNode(rightInner), leafToVisual);
                return NegateExpr(orCombined, leafToVisual);
            }

            return CombineLogical(LogicalOperator.And, left.Node, right.Node, leafToVisual);
        }

        private DecompiledExpr CombineOr(DecompiledExpr left, DecompiledExpr right, Dictionary<ConditionNodeViewModel, ConditionVisualNode> leafToVisual)
        {
            if (left.IsConstTrue || right.IsConstTrue) return DecompiledExpr.True;
            if (left.IsConstFalse) return right;
            if (right.IsConstFalse) return left;

            // De Morgan fold: NOT(A) || NOT(B) -> NOT(A && B)
            if (TryUnwrapNegated(left.Node, out ConditionNodeViewModel leftInner, leafToVisual) &&
                TryUnwrapNegated(right.Node, out ConditionNodeViewModel rightInner, leafToVisual))
            {
                DecompiledExpr andCombined = CombineAnd(DecompiledExpr.FromNode(leftInner), DecompiledExpr.FromNode(rightInner), leafToVisual);
                return NegateExpr(andCombined, leafToVisual);
            }

            return CombineLogical(LogicalOperator.Or, left.Node, right.Node, leafToVisual);
        }

        private DecompiledExpr CombineLogical(LogicalOperator op, ConditionNodeViewModel left, ConditionNodeViewModel right, Dictionary<ConditionNodeViewModel, ConditionVisualNode> leafToVisual)
        {
            ConditionGroupViewModel group = CreateGroup(op);
            AppendFlattened(group, left, op, leafToVisual);
            AppendFlattened(group, right, op, leafToVisual);
            return DecompiledExpr.FromNode(group);
        }

        private static void AppendFlattened(ConditionGroupViewModel targetGroup, ConditionNodeViewModel node, LogicalOperator op, Dictionary<ConditionNodeViewModel, ConditionVisualNode> leafToVisual)
        {
            if (node is ConditionGroupViewModel sub && !sub.IsNegated && (sub.LogicalOperator == op || sub.Children.Count == 1))
            {
                foreach (ConditionNodeViewModel child in sub.Children)
                {
                    AppendFlattened(targetGroup, child, op, leafToVisual);
                }
                return;
            }

            ConditionNodeViewModel copy = DeepCloneAst(node, targetGroup, leafToVisual);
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
            if (value is not ConditionConnection conn)
            {
                return;
            }

            if (_cuttingBatch != null)
            {
                if (!_cuttingBatch.Contains(conn))
                {
                    _cuttingBatch.Add(conn);
                }
                return;
            }

            BreakConnection(conn);
        }

        private void BeginCutting()
        {
            if (IsFullyParsed)
            {
                _cuttingBatch = new List<ConditionConnection>();
            }
        }

        private void CompleteCutting()
        {
            List<ConditionConnection> cut = _cuttingBatch;
            _cuttingBatch = null;
            if (!IsFullyParsed || cut is not { Count: > 0 })
            {
                return;
            }

            List<ConditionConnection> liveConnections = cut
                .Where(c => c?.Source != null && GetPinTarget(c.Source) == c.Target?.Owner)
                .Distinct()
                .ToList();
            if (liveConnections.Count == 0)
            {
                return;
            }

            FlowGraphSnapshot before = CaptureSnapshot();
            foreach (ConditionConnection conn in liveConnections)
            {
                SetPinTarget(conn.Source, null);
            }

            StatusMessage = null;
            CommitFlowToGraphRoot();

            string description = liveConnections.Count == 1
                ? $"Break connection {DescribePin(liveConnections[0].Source)} → {DescribeNode(liveConnections[0].Target.Owner)}"
                : $"Cut {liveConnections.Count} connections";
            RecordHistoryEntry(before, description, affectsExpression: true, isLocationOnly: false);
        }

        private void BeginMove()
        {
            if (IsFullyParsed)
            {
                CommitInlineEditBoundary();
                _moveStartSnapshot = CaptureSnapshot();
            }
        }

        private void CompleteMove()
        {
            FlowGraphSnapshot before = _moveStartSnapshot;
            _moveStartSnapshot = null;
            if (!IsFullyParsed || before == null)
            {
                return;
            }

            List<ConditionVisualNode> moved = GetMovedNodes(before);
            if (moved.Count == 0)
            {
                return;
            }

            string description = moved.Count == 1
                ? $"Move {DescribeNode(moved[0])}"
                : $"Move {moved.Count} nodes";
            RecordHistoryEntry(before, description, affectsExpression: false, isLocationOnly: true);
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

            if (GetPinTarget(outPin) == dstNode)
            {
                return false;
            }

            FlowGraphSnapshot before = CaptureSnapshot();
            StatusMessage = null;
            SetPinTarget(outPin, dstNode);
            CommitFlowToGraphRoot();
            RecordHistoryEntry(before, $"Connect {DescribePin(outPin)} → {DescribeNode(dstNode)}", affectsExpression: true, isLocationOnly: false);
            return true;
        }

        public bool BreakConnection(ConditionConnection connection)
        {
            if (connection == null)
            {
                return false;
            }

            if (GetPinTarget(connection.Source) == null)
            {
                return false;
            }

            FlowGraphSnapshot before = CaptureSnapshot();
            string description = $"Break connection {DescribePin(connection.Source)} → {DescribeNode(connection.Target?.Owner)}";
            SetPinTarget(connection.Source, null);
            StatusMessage = null;
            CommitFlowToGraphRoot();
            RecordHistoryEntry(before, description, affectsExpression: true, isLocationOnly: false);
            return true;
        }

        public bool DisconnectPin(ConditionPin pin)
        {
            if (pin == null)
            {
                return false;
            }

            FlowGraphSnapshot before = CaptureSnapshot();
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
                RecordHistoryEntry(before, $"Disconnect {DescribePin(pin)}", affectsExpression: true, isLocationOnly: false);
            }

            return changed;
        }

        public void DisconnectAllWires(ConditionVisualNode node)
        {
            if (node == null || !node.IsCondition)
            {
                return;
            }

            FlowGraphSnapshot before = CaptureSnapshot();
            bool changed = false;
            if (node.TrueTarget != null) { node.TrueTarget = null; changed = true; }
            if (node.FalseTarget != null) { node.FalseTarget = null; changed = true; }
            foreach (ConditionVisualNode other in Nodes)
            {
                if (other.IsStart && other.StartTarget == node) { other.StartTarget = null; changed = true; }
                if (other.IsCondition)
                {
                    if (other.TrueTarget == node) { other.TrueTarget = null; changed = true; }
                    if (other.FalseTarget == node) { other.FalseTarget = null; changed = true; }
                }
            }

            if (!changed)
            {
                return;
            }

            StatusMessage = null;
            CommitFlowToGraphRoot();
            RecordHistoryEntry(before, $"Disconnect wires on {DescribeNode(node)}", affectsExpression: true, isLocationOnly: false);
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
            string description = attachFromPin == null
                ? $"Add unattached {DescribeNodeKind(kind)}"
                : attachFromPin.Kind switch
                {
                    FlowPinKind.TrueOut => $"Add {DescribeNodeKind(kind)} (AND)",
                    FlowPinKind.FalseOut => $"Add {DescribeNodeKind(kind)} (OR)",
                    _ => $"Add {DescribeNodeKind(kind)}"
                };

            return AddConditionNodeCore(kind, attachFromPin, preferredLocation, spliceExistingTarget, description);
        }

        private ConditionVisualNode AddConditionNodeCore(
            ConditionNodeKind kind,
            ConditionPin attachFromPin,
            Point? preferredLocation,
            bool spliceExistingTarget,
            string historyDescription)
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

            FlowGraphSnapshot before = CaptureSnapshot();

            SubscribeModel(model);
            var newNode = new ConditionVisualNode(FlowNodeRole.Condition, model) { NodeId = _nextNodeId++ };
            SubscribeVisualNode(newNode);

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
                if (attachFromPin.Kind == FlowPinKind.FalseOut)
                {
                    // Place OR fallback branches directly below the parent (with a subtle indent so the branch wire is clear)
                    newNode.Location = new Point(
                        Math.Round(attachFromPin.Owner.Location.X + 44),
                        Math.Round(attachFromPin.Owner.Location.Y + srcSize.Height + 104));
                }
                else
                {
                    newNode.Location = new Point(
                        Math.Round(attachFromPin.Owner.Location.X + srcSize.Width + HorizontalGap),
                        Math.Round(attachFromPin.Owner.Location.Y));
                }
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
            RecordHistoryEntry(before, historyDescription, affectsExpression: attachFromPin != null, isLocationOnly: false);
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

            return AddConditionNodeCore(kind, attachFromPin: connection.Source, preferredLocation: mid, spliceExistingTarget: true,
                historyDescription: $"Insert {DescribeNodeKind(kind)} on wire");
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
                return AddConditionNodeCore(kind, anchor.TrueOutPin, preferredLocation: null, spliceExistingTarget: true,
                    historyDescription: $"Add {DescribeNodeKind(kind)} (AND)");
            }

            // If Start goes straight to terminal, attach to Start.Out
            if (StartNode?.StartTarget == null || StartNode.StartTarget.IsTerminal)
            {
                return AddConditionNodeCore(kind, StartNode?.StartOutPin, preferredLocation: null, spliceExistingTarget: false,
                    historyDescription: $"Add {DescribeNodeKind(kind)}");
            }

            // Otherwise find the last condition node feeding into ResultTrue (or last reachable condition)
            ConditionVisualNode tail = Nodes.LastOrDefault(n => n.IsCondition && !n.IsDetached && n.TrueTarget == ResultTrueNode)
                ?? Nodes.LastOrDefault(n => n.IsCondition && !n.IsDetached);

            return tail != null
                ? AddConditionNodeCore(kind, tail.TrueOutPin, preferredLocation: null, spliceExistingTarget: true,
                    historyDescription: $"Add {DescribeNodeKind(kind)} (AND)")
                : AddConditionNodeCore(kind, StartNode?.StartOutPin, preferredLocation: null, spliceExistingTarget: true,
                    historyDescription: $"Add {DescribeNodeKind(kind)}");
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
                return AddConditionNodeCore(kind, anchor.FalseOutPin, preferredLocation: null, spliceExistingTarget: true,
                    historyDescription: $"Add {DescribeNodeKind(kind)} (OR)");
            }

            return AddConditionNodeCore(kind, StartNode?.StartOutPin, preferredLocation: null, spliceExistingTarget: false,
                historyDescription: $"Add {DescribeNodeKind(kind)}");
        }

        public bool DeleteNode(ConditionVisualNode node, bool bypass = false)
        {
            if (node == null || !node.IsCondition)
            {
                return false;
            }

            FlowGraphSnapshot before = CaptureSnapshot();
            string description = bypass
                ? $"Bypass & delete {DescribeNode(node)}"
                : $"Delete {DescribeNode(node)}";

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
            RecordHistoryEntry(before, description, affectsExpression: true, isLocationOnly: false);
            return true;
        }

        public void DeleteSelectedNodes()
        {
            List<ConditionVisualNode> toDelete = SelectedNodes.Where(n => n.IsCondition).ToList();
            if (toDelete.Count == 0)
            {
                return;
            }

            FlowGraphSnapshot before = CaptureSnapshot();
            string description = toDelete.Count == 1
                ? $"Delete {DescribeNode(toDelete[0])}"
                : $"Delete {toDelete.Count} nodes";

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
            RecordHistoryEntry(before, description, affectsExpression: true, isLocationOnly: false);
        }

        public bool SwapTrueFalse(ConditionVisualNode node)
        {
            if (node == null || !node.IsCondition)
            {
                return false;
            }

            bool changed = node.TrueTarget != node.FalseTarget;
            FlowGraphSnapshot before = changed ? CaptureSnapshot() : null;
            (node.TrueTarget, node.FalseTarget) = (node.FalseTarget, node.TrueTarget);
            StatusMessage = null;
            CommitFlowToGraphRoot();
            if (changed)
            {
                RecordHistoryEntry(before, $"Swap True/False on {DescribeNode(node)}", affectsExpression: true, isLocationOnly: false);
            }
            return true;
        }

        public ConditionVisualNode DuplicateNode(ConditionVisualNode node)
        {
            if (node == null || !node.IsCondition)
            {
                return null;
            }

            FlowGraphSnapshot before = CaptureSnapshot();

            ConditionNodeViewModel cloneModel = DeepCloneLeaf(node.Model);
            SubscribeModel(cloneModel);
            var clone = new ConditionVisualNode(FlowNodeRole.Condition, cloneModel)
            {
                NodeId = _nextNodeId++,
                Location = new Point(Math.Round(node.Location.X + 36), Math.Round(node.Location.Y + 48))
            };
            SubscribeVisualNode(clone);

            int insertIdx = Nodes.IndexOf(ResultTrueNode);
            if (insertIdx >= 0) Nodes.Insert(insertIdx, clone);
            else Nodes.Add(clone);

            RebuildConnectionsAndReachability();
            SelectedNodes.Clear();
            SelectedNodes.Add(clone);
            RecordHistoryEntry(before, $"Duplicate {DescribeNode(node)}", affectsExpression: false, isLocationOnly: false);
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

        public void AutoLayout(bool recordHistory = true)
        {
            if (GraphRoot?.RootGroup == null || !GraphRoot.IsFullyParsed || StartNode == null)
            {
                return;
            }

            FlowGraphSnapshot before = recordHistory ? CaptureSnapshot() : null;
            ComputeAutoLayout();
            if (recordHistory)
            {
                if (before != null && GetMovedNodes(before).Count > 0)
                {
                    RecordHistoryEntry(before, "Auto Layout", affectsExpression: false, isLocationOnly: true);
                }
            }
            else
            {
                _currentSnapshot = CaptureSnapshot();
            }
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

            // Build OR-frame branch lookup so OR fallback branches stack vertically below Branch 0
            // instead of drifting to the right like an AND chain.
            List<ConditionGroupFrame> orFrames = GroupFrames
                .Where(f => f.IsOr && f.Branches.Count >= 2)
                .OrderByDescending(f => f.NestingDepth) // innermost first
                .ToList();

            var nodeBranchMembership = new Dictionary<ConditionVisualNode, List<(ConditionGroupFrame Frame, int BranchIndex)>>();
            var xIndent = new Dictionary<ConditionVisualNode, double>();
            foreach (ConditionGroupFrame frame in orFrames)
            {
                for (int b = 0; b < frame.Branches.Count; b++)
                {
                    foreach (ConditionVisualNode member in frame.Branches[b].MemberNodes)
                    {
                        if (!nodeBranchMembership.TryGetValue(member, out var list))
                        {
                            list = [];
                            nodeBranchMembership[member] = list;
                        }
                        list.Add((frame, b));
                        if (b > 0)
                        {
                            xIndent[member] = 44;
                        }
                    }
                }
            }

            bool TryGetOrBranchTransition(ConditionVisualNode src, ConditionVisualNode dst, out ConditionGroupFrame hitFrame, out int srcIdx, out int dstIdx)
            {
                if (nodeBranchMembership.TryGetValue(src, out var srcList) &&
                    nodeBranchMembership.TryGetValue(dst, out var dstList))
                {
                    // srcList is ordered innermost-first
                    foreach (var (frame, sIdx) in srcList)
                    {
                        foreach (var (dFrame, dIdx) in dstList)
                        {
                            if (ReferenceEquals(frame, dFrame) && dIdx > sIdx)
                            {
                                hitFrame = frame;
                                srcIdx = sIdx;
                                dstIdx = dIdx;
                                return true;
                            }
                        }
                    }
                }

                hitFrame = null;
                srcIdx = -1;
                dstIdx = -1;
                return false;
            }

            var frameStartCol = new Dictionary<ConditionGroupFrame, int>();
            var frameMaxCol = new Dictionary<ConditionGroupFrame, int>();
            var frameTopLane = new Dictionary<ConditionGroupFrame, int>();
            var frameBranchMaxLane = new Dictionary<(ConditionGroupFrame Frame, int BranchIndex), int>();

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

                // Record OR frame column/lane footprints for u before propagating to outgoing targets
                if (nodeBranchMembership.TryGetValue(u, out var uMemberships))
                {
                    foreach (var (frame, bIdx) in uMemberships)
                    {
                        if (bIdx == 0)
                        {
                            frameStartCol[frame] = frameStartCol.TryGetValue(frame, out int curStart) ? Math.Min(curStart, uCol) : uCol;
                            frameTopLane[frame] = frameTopLane.TryGetValue(frame, out int curTop) ? Math.Min(curTop, uLane) : uLane;
                        }
                        frameMaxCol[frame] = frameMaxCol.TryGetValue(frame, out int curMax) ? Math.Max(curMax, uCol) : uCol;
                        var key = (frame, bIdx);
                        frameBranchMaxLane[key] = frameBranchMaxLane.TryGetValue(key, out int curBranchMax) ? Math.Max(curBranchMax, uLane) : uLane;
                    }
                }

                void PropagateEdge(ConditionVisualNode v, bool isFalseEdge, bool bothBranchToConditions)
                {
                    if (TryGetOrBranchTransition(u, v, out ConditionGroupFrame orFrame, out int srcBranchIdx, out int dstBranchIdx))
                    {
                        // Stack fallback branch directly beneath Branch 0 (same starting column, next free lane)
                        int targetCol = frameStartCol.TryGetValue(orFrame, out int startC) ? startC : uCol;
                        col[v] = col.TryGetValue(v, out int existingCol) ? Math.Max(existingCol, targetCol) : targetCol;

                        int prevMaxLane = uLane;
                        for (int k = 0; k < dstBranchIdx; k++)
                        {
                            if (frameBranchMaxLane.TryGetValue((orFrame, k), out int bMax))
                            {
                                prevMaxLane = Math.Max(prevMaxLane, bMax);
                            }
                        }
                        int targetLane = prevMaxLane + 1;
                        lane[v] = lane.TryGetValue(v, out int existingLane) ? Math.Max(existingLane, targetLane) : targetLane;
                    }
                    else
                    {
                        // Forward sequential step: advance column past u (and past any OR frame that u is exiting)
                        int nextCol = uCol + 1;
                        int preferredLane = (isFalseEdge && bothBranchToConditions) ? uLane + 1 : uLane;

                        if (uMemberships != null)
                        {
                            nodeBranchMembership.TryGetValue(v, out var vMemberships);
                            foreach (var (frame, _) in uMemberships)
                            {
                                bool vInsideFrame = vMemberships != null && vMemberships.Any(m => ReferenceEquals(m.Frame, frame));
                                if (!vInsideFrame)
                                {
                                    if (frameMaxCol.TryGetValue(frame, out int fMaxCol))
                                    {
                                        nextCol = Math.Max(nextCol, fMaxCol + 1);
                                    }
                                    if (frameTopLane.TryGetValue(frame, out int fTopLane))
                                    {
                                        preferredLane = Math.Min(preferredLane, fTopLane);
                                    }
                                }
                            }
                        }

                        col[v] = Math.Max(col.GetValueOrDefault(v, 0), nextCol);
                        if (!lane.ContainsKey(v))
                        {
                            lane[v] = preferredLane;
                        }
                        else if (!isFalseEdge)
                        {
                            lane[v] = Math.Min(lane[v], preferredLane);
                        }
                    }

                    if (--inDegree[v] == 0)
                    {
                        topoQueue.Enqueue(v);
                    }
                }

                // Process True/Start edge first so the main happy path stays on lane uLane
                if (u.IsStart && u.StartTarget != null && reachableSet.Contains(u.StartTarget))
                {
                    PropagateEdge(u.StartTarget, isFalseEdge: false, bothBranchToConditions: false);
                }
                else if (u.IsCondition)
                {
                    bool bothBranchToConditions =
                        u.TrueTarget != null && reachableSet.Contains(u.TrueTarget) &&
                        u.FalseTarget != null && reachableSet.Contains(u.FalseTarget) &&
                        u.TrueTarget != u.FalseTarget;

                    if (u.TrueTarget != null && reachableSet.Contains(u.TrueTarget))
                    {
                        PropagateEdge(u.TrueTarget, isFalseEdge: false, bothBranchToConditions);
                    }

                    if (u.FalseTarget != null && reachableSet.Contains(u.FalseTarget) && u.FalseTarget != u.TrueTarget)
                    {
                        PropagateEdge(u.FalseTarget, isFalseEdge: true, bothBranchToConditions);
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

            int maxFrameDepth = GroupFrames.Count > 0 ? GroupFrames.Max(f => f.NestingDepth) : -1;
            double effectiveVerticalGap = maxFrameDepth >= 1 ? 112 : (GroupFrames.Count > 0 ? 104 : VerticalGap);
            double effectiveHorizontalGap = GroupFrames.Count > 0 ? 104 : HorizontalGap;

            // Compute X coordinate for each column based on widest node (including any OR fallback indent) in each column
            var colX = new Dictionary<int, double>();
            double curX = 48;
            for (int c = 0; c <= terminalCol; c++)
            {
                colX[c] = curX;
                if (columns.TryGetValue(c, out List<ConditionVisualNode> list) && list.Count > 0)
                {
                    double maxW = list.Max(n => xIndent.GetValueOrDefault(n, 0) + GetNodeSize(n).Width);
                    curX += maxW + effectiveHorizontalGap;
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
            double curY = GroupFrames.Count > 0 ? 96 : 48;
            for (int l = 0; l <= maxLane; l++)
            {
                laneY[l] = curY;
                curY += laneHeight[l] + effectiveVerticalGap;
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
                double minNextY = GroupFrames.Count > 0 ? 96 : 48;
                foreach (ConditionVisualNode n in list)
                {
                    double desiredY = laneY.GetValueOrDefault(lane.GetValueOrDefault(n, 0), minNextY);
                    double placedY = Math.Max(desiredY, minNextY);
                    n.Location = new Point(Math.Round(colX[c] + xIndent.GetValueOrDefault(n, 0)), Math.Round(placedY));

                    double bottom = placedY + GetNodeSize(n).Height;
                    minNextY = bottom + effectiveVerticalGap;
                    lowestMainBottom = Math.Max(lowestMainBottom, bottom);
                }
            }

            // Place ResultTrue on lane 0 and ResultFalse cleanly underneath the main flow
            double trueHeight = GetNodeSize(ResultTrueNode).Height;
            double falseHeight = GetNodeSize(ResultFalseNode).Height;
            double trueY = laneY[0] + Math.Max(0, (laneHeight[0] - trueHeight) / 2.0);
            double falseY = Math.Max(trueY + trueHeight + 48, lowestMainBottom + 48);
            ResultTrueNode.Location = new Point(Math.Round(colX[terminalCol]), Math.Round(trueY));
            ResultFalseNode.Location = new Point(Math.Round(colX[terminalCol]), Math.Round(falseY));

            lowestMainBottom = Math.Max(lowestMainBottom, falseY + falseHeight);

            // Place any detached (unreachable) condition nodes neatly in a row below the main graph
            List<ConditionVisualNode> detachedNodes = Nodes.Where(n => n.IsDetached).ToList();
            if (detachedNodes.Count > 0)
            {
                double dx = 48;
                double dy = lowestMainBottom + DetachedGapY;
                foreach (ConditionVisualNode detached in detachedNodes)
                {
                    detached.Location = new Point(Math.Round(dx), Math.Round(dy));
                    dx += GetNodeSize(detached).Width + DetachedGapX;
                }
            }

            UpdateGroupFrameBounds();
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

            if (IsDerivedModelProperty(sender, e.PropertyName))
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

            if (_isInAtomicEdit)
            {
                _atomicEditChanged = true;
                return;
            }

            FlowGraphSnapshot before = _currentSnapshot;
            CommitFlowToGraphRoot();
            if (before != null)
            {
                RecordInlinePropertyEdit(before, sender, e.PropertyName);
            }
        }

        private void OnModelCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.NewItems != null)
            {
                foreach (object item in e.NewItems)
                {
                    if (item is ExpressionNodeViewModel newExpr)
                    {
                        SubscribeExpression(newExpr);
                    }
                }
            }

            if (_suppressPropertySync)
            {
                return;
            }

            if (_isInAtomicEdit)
            {
                _atomicEditChanged = true;
                return;
            }

            FlowGraphSnapshot before = _currentSnapshot;
            CommitFlowToGraphRoot();
            if (before != null)
            {
                RecordHistoryEntry(before, "Edit arithmetic operands", affectsExpression: true, isLocationOnly: false);
            }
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

        #region Nested Group Frames & Expression Highlighting

        private void SubscribeVisualNode(ConditionVisualNode visual)
        {
            if (visual != null && _subscribedVisuals.Add(visual))
            {
                visual.PropertyChanged += OnVisualNodePropertyChanged;
            }
        }

        public void ClearDragPreviewLocations()
        {
            bool anyCleared = false;
            foreach (ConditionVisualNode node in Nodes)
            {
                if (node.DragPreviewLocation.HasValue)
                {
                    node.DragPreviewLocation = null;
                    anyCleared = true;
                }
            }

            if (anyCleared)
            {
                UpdateGroupFrameBounds();
            }
        }

        private void OnVisualNodePropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(ConditionVisualNode.Location) or nameof(ConditionVisualNode.MeasuredSize) or nameof(ConditionVisualNode.IsCollapsed))
            {
                UpdateGroupFrameBounds();
                if (!_suppressPropertySync && e.PropertyName == nameof(ConditionVisualNode.IsCollapsed) && IsFullyParsed)
                {
                    _currentSnapshot = CaptureSnapshot();
                }
            }
        }

        private void SelectedNodes_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (_suppressSelectionEvents)
            {
                return;
            }

            RecomputeHighlightedSpans();
            UpdateGroupFrameBounds();
        }

        public void SelectGroupFrame(ConditionGroupFrame frame)
        {
            if (frame == null) return;
            SelectedNodes.Clear();
            foreach (ConditionVisualNode member in frame.MemberNodes)
            {
                if (!SelectedNodes.Contains(member))
                {
                    SelectedNodes.Add(member);
                }
            }
        }

        private void RebuildExpressionSpansAndGroupFrames(
            ConditionGroupViewModel rootGroup,
            Dictionary<ConditionNodeViewModel, ConditionVisualNode> leafToVisual)
        {
            GroupFrames.Clear();
            _nodeExpressionSpans.Clear();

            if (rootGroup == null) return;

            var sb = new StringBuilder();
            var allFrames = new List<ConditionGroupFrame>();
            SerializeAndCollectFrames(rootGroup, isRoot: true, frameDepth: 0, sb, leafToVisual, allFrames);

            // Order outermost first (lowest NestingDepth first) for clean painter's-order rendering
            foreach (ConditionGroupFrame frame in allFrames.OrderBy(f => f.NestingDepth))
            {
                GroupFrames.Add(frame);
            }
        }

        private (List<ConditionVisualNode> Members, List<ConditionGroupFrame> DirectChildFrames) SerializeAndCollectFrames(
            ConditionNodeViewModel node,
            bool isRoot,
            int frameDepth,
            StringBuilder sb,
            Dictionary<ConditionNodeViewModel, ConditionVisualNode> leafToVisual,
            List<ConditionGroupFrame> allFrames)
        {
            if (node is not ConditionGroupViewModel group)
            {
                int start = sb.Length;
                sb.Append(node.Serialize());
                int len = sb.Length - start;

                var members = new List<ConditionVisualNode>();
                if (leafToVisual.TryGetValue(node, out ConditionVisualNode visual))
                {
                    members.Add(visual);
                    if (!_nodeExpressionSpans.TryGetValue(visual, out List<ExpressionHighlightSpan> list))
                    {
                        list = [];
                        _nodeExpressionSpans[visual] = list;
                    }
                    list.Add(new ExpressionHighlightSpan(start, len));
                }

                return (members, []);
            }

            // Mirror ConditionGroupViewModel.Serialize() byte-for-byte while collecting spans & nested frames
            int groupStart = sb.Length;
            var allMembers = new List<ConditionVisualNode>();
            var childFrames = new List<ConditionGroupFrame>();
            var branches = new List<ConditionGroupBranch>();

            bool isUnrealScript = group.SyntaxMode == ConditionalSyntaxMode.UnrealScript;
            if (group.Children.Count == 0)
            {
                sb.Append(isUnrealScript
                    ? (group.IsNegated ? "TRUE" : "FALSE")
                    : (group.IsNegated ? "Bool true" : "Bool false"));
                return (allMembers, childFrames);
            }

            string negRhs = group.UseExplicitBoolNegation ? "Bool false" : "false";
            bool shouldShowFrame = isRoot
                ? (group.LogicalOperator == LogicalOperator.Or || group.IsNegated)
                : (group.Children.Count >= 2 || group.IsNegated);

            int nextDepth = shouldShowFrame ? frameDepth + 1 : frameDepth;

            if (isUnrealScript)
            {
                if (group.Children.Count == 1)
                {
                    if (group.IsNegated) sb.Append("!(");
                    var (childMembers, subFrames) = SerializeAndCollectFrames(group.Children[0], isRoot: false, nextDepth, sb, leafToVisual, allFrames);
                    allMembers.AddRange(childMembers);
                    childFrames.AddRange(subFrames);
                    branches.Add(new ConditionGroupBranch
                    {
                        MemberNodes = childMembers.Distinct().ToList(),
                        ChildFrames = subFrames
                    });
                    if (group.IsNegated) sb.Append(')');
                }
                else
                {
                    if (group.IsNegated) sb.Append("!(");
                    string opStr = group.LogicalOperator == LogicalOperator.And ? " && " : " || ";
                    for (int i = 0; i < group.Children.Count; i++)
                    {
                        if (i > 0) sb.Append(opStr);
                        bool wrapChild = group.LogicalOperator == LogicalOperator.And
                            && ConditionGroupViewModel.NeedsParenthesesInUnrealScriptAnd(group.Children[i]);
                        if (wrapChild) sb.Append('(');
                        var (childMembers, subFrames) = SerializeAndCollectFrames(group.Children[i], isRoot: false, nextDepth, sb, leafToVisual, allFrames);
                        if (wrapChild) sb.Append(')');
                        allMembers.AddRange(childMembers);
                        childFrames.AddRange(subFrames);
                        branches.Add(new ConditionGroupBranch
                        {
                            MemberNodes = childMembers.Distinct().ToList(),
                            ChildFrames = subFrames
                        });
                    }
                    if (group.IsNegated) sb.Append(')');
                }
            }
            else if (group.Children.Count == 1)
            {
                if (group.IsNegated) sb.Append('(');
                var (childMembers, subFrames) = SerializeAndCollectFrames(group.Children[0], isRoot: false, nextDepth, sb, leafToVisual, allFrames);
                allMembers.AddRange(childMembers);
                childFrames.AddRange(subFrames);
                branches.Add(new ConditionGroupBranch
                {
                    MemberNodes = childMembers.Distinct().ToList(),
                    ChildFrames = subFrames
                });
                if (group.IsNegated)
                {
                    sb.Append(" == ").Append(negRhs).Append(')');
                }
            }
            else
            {
                if (group.IsNegated) sb.Append('(');
                sb.Append('(');
                string opStr = group.LogicalOperator == LogicalOperator.And ? " && " : " || ";
                for (int i = 0; i < group.Children.Count; i++)
                {
                    if (i > 0) sb.Append(opStr);
                    var (childMembers, subFrames) = SerializeAndCollectFrames(group.Children[i], isRoot: false, nextDepth, sb, leafToVisual, allFrames);
                    allMembers.AddRange(childMembers);
                    childFrames.AddRange(subFrames);
                    branches.Add(new ConditionGroupBranch
                    {
                        MemberNodes = childMembers.Distinct().ToList(),
                        ChildFrames = subFrames
                    });
                }
                sb.Append(')');
                if (group.IsNegated)
                {
                    sb.Append(" == ").Append(negRhs).Append(')');
                }
            }

            int groupLen = sb.Length - groupStart;
            List<ConditionVisualNode> distinctMembers = allMembers.Distinct().ToList();

            if (shouldShowFrame && distinctMembers.Count > 0)
            {
                var frame = new ConditionGroupFrame
                {
                    LogicalOperator = group.LogicalOperator,
                    IsNegated = group.IsNegated,
                    NestingDepth = frameDepth,
                    MemberNodes = distinctMembers,
                    ChildFrames = childFrames,
                    Branches = branches,
                    ExprStart = groupStart,
                    ExprLength = groupLen
                };
                allFrames.Add(frame);
                return (distinctMembers, [frame]);
            }

            return (distinctMembers, childFrames);
        }

        public void UpdateGroupFrameBounds()
        {
            if (GroupFrames.Count == 0)
            {
                VisualOverlayChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            var selectedSet = new HashSet<ConditionVisualNode>(SelectedNodes);

            // Compute innermost frames first so outer frames enclose inner frames cleanly
            foreach (ConditionGroupFrame frame in GroupFrames.OrderByDescending(f => f.NestingDepth))
            {
                // Compute each direct branch's live bounding box (tracking drag previews in real time)
                foreach (ConditionGroupBranch branch in frame.Branches)
                {
                    Rect branchRect = Rect.Empty;
                    foreach (ConditionVisualNode member in branch.MemberNodes)
                    {
                        branchRect.Union(new Rect(member.EffectiveLocation, GetNodeSize(member)));
                    }
                    foreach (ConditionGroupFrame child in branch.ChildFrames)
                    {
                        if (!child.Bounds.IsEmpty)
                        {
                            branchRect.Union(child.Bounds);
                        }
                    }
                    branch.Bounds = branchRect;
                }

                Rect rect = Rect.Empty;
                foreach (ConditionVisualNode member in frame.MemberNodes)
                {
                    rect.Union(new Rect(member.EffectiveLocation, GetNodeSize(member)));
                }
                foreach (ConditionGroupFrame child in frame.ChildFrames)
                {
                    if (!child.Bounds.IsEmpty)
                    {
                        rect.Union(child.Bounds);
                    }
                }

                frame.Dividers.Clear();

                if (!rect.IsEmpty)
                {
                    const double padX = 18;
                    const double padTop = 36;
                    const double padBottom = 16;
                    frame.Bounds = new Rect(
                        rect.X - padX,
                        rect.Y - padTop,
                        rect.Width + padX * 2,
                        rect.Height + padTop + padBottom);
                    frame.HeaderRect = new Rect(frame.Bounds.X + 10, frame.Bounds.Y + 6, Math.Min(210, frame.Bounds.Width - 20), 22);

                    // Compute OR divider lines separating each alternative branch inside the OR frame
                    if (frame.IsOr && frame.Branches.Count >= 2)
                    {
                        ComputeOrBranchDividers(frame);
                    }
                }
                else
                {
                    frame.Bounds = Rect.Empty;
                    frame.HeaderRect = Rect.Empty;
                }

                frame.HasSelectedMember = frame.MemberNodes.Any(selectedSet.Contains);
                frame.IsFullySelected = frame.MemberNodes.Count > 0 && frame.MemberNodes.All(selectedSet.Contains);
            }

            VisualOverlayChanged?.Invoke(this, EventArgs.Empty);
        }

        private static void ComputeOrBranchDividers(ConditionGroupFrame frame)
        {
            List<Rect> branchRects = frame.Branches
                .Select(b => b.Bounds)
                .Where(r => !r.IsEmpty)
                .ToList();

            if (branchRects.Count < 2)
            {
                return;
            }

            // Kismet OR branches stack on separate vertical lanes (top-to-bottom), even when diagonally offset
            // across columns (e.g. XOR patterns). Prefer a horizontal divider whenever branches have vertical
            // separation, and only switch to a vertical divider when placed side-by-side on the same row.
            double minCy = branchRects.Min(r => r.Top + r.Height / 2.0);
            double maxCy = branchRects.Max(r => r.Top + r.Height / 2.0);
            double minCx = branchRects.Min(r => r.Left + r.Width / 2.0);
            double maxCx = branchRects.Max(r => r.Left + r.Width / 2.0);
            double verticalSpan = maxCy - minCy;
            double horizontalSpan = maxCx - minCx;
            bool verticalStack = verticalSpan >= 40 || verticalSpan >= horizontalSpan;

            if (verticalStack)
            {
                branchRects.Sort((a, b) => (a.Top + a.Height / 2.0).CompareTo(b.Top + b.Height / 2.0));
                double lineLeft = frame.Bounds.Left + 10;
                double lineRight = frame.Bounds.Right - 10;
                double centerX = (lineLeft + lineRight) / 2.0;
                double minY = frame.Bounds.Top + 34;
                double maxY = frame.Bounds.Bottom - 10;

                for (int i = 0; i < branchRects.Count - 1; i++)
                {
                    Rect upper = branchRects[i];
                    Rect lower = branchRects[i + 1];
                    double midY = lower.Top >= upper.Bottom
                        ? (upper.Bottom + lower.Top) / 2.0
                        : ((upper.Top + upper.Height / 2.0) + (lower.Top + lower.Height / 2.0)) / 2.0;

                    midY = Math.Clamp(midY, minY, Math.Max(minY, maxY));
                    frame.Dividers.Add(new GroupDividerLine(
                        new Point(lineLeft, midY),
                        new Point(lineRight, midY),
                        new Point(centerX, midY),
                        "OR"));
                }
            }
            else
            {
                branchRects.Sort((a, b) => (a.Left + a.Width / 2.0).CompareTo(b.Left + b.Width / 2.0));
                double lineTop = frame.Bounds.Top + 32;
                double lineBottom = frame.Bounds.Bottom - 10;
                double centerY = (lineTop + lineBottom) / 2.0;
                double minX = frame.Bounds.Left + 14;
                double maxX = frame.Bounds.Right - 14;

                for (int i = 0; i < branchRects.Count - 1; i++)
                {
                    Rect left = branchRects[i];
                    Rect right = branchRects[i + 1];
                    double midX = right.Left >= left.Right
                        ? (left.Right + right.Left) / 2.0
                        : ((left.Left + left.Width / 2.0) + (right.Left + right.Width / 2.0)) / 2.0;

                    midX = Math.Clamp(midX, minX, Math.Max(minX, maxX));
                    frame.Dividers.Add(new GroupDividerLine(
                        new Point(midX, lineTop),
                        new Point(midX, lineBottom),
                        new Point(midX, centerY),
                        "OR"));
                }
            }
        }

        private void RecomputeHighlightedSpans()
        {
            List<ConditionVisualNode> selectedConditions = SelectedNodes.Where(n => n.IsCondition).ToList();
            if (selectedConditions.Count == 0 || string.IsNullOrEmpty(GeneratedExpression))
            {
                HighlightedSpans = [];
                HighlightedSpansChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            // If selection exactly matches a group frame's members, highlight that whole nested group expression!
            var selectedSet = new HashSet<ConditionVisualNode>(selectedConditions);
            ConditionGroupFrame exactGroup = GroupFrames.FirstOrDefault(f =>
                f.MemberNodes.Count == selectedSet.Count && f.MemberNodes.All(selectedSet.Contains));

            if (exactGroup != null && exactGroup.ExprLength > 0)
            {
                HighlightedSpans = [new ExpressionHighlightSpan(exactGroup.ExprStart, exactGroup.ExprLength)];
                HighlightedSpansChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            // Otherwise collect and merge all selected leaf spans
            var rawSpans = new List<ExpressionHighlightSpan>();
            foreach (ConditionVisualNode sel in selectedConditions)
            {
                if (_nodeExpressionSpans.TryGetValue(sel, out List<ExpressionHighlightSpan> spans))
                {
                    rawSpans.AddRange(spans);
                }
            }

            if (rawSpans.Count == 0)
            {
                HighlightedSpans = [];
                HighlightedSpansChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            rawSpans.Sort((a, b) => a.Start.CompareTo(b.Start));
            var merged = new List<ExpressionHighlightSpan> { rawSpans[0] };
            for (int i = 1; i < rawSpans.Count; i++)
            {
                ExpressionHighlightSpan prev = merged[^1];
                ExpressionHighlightSpan cur = rawSpans[i];
                if (cur.Start <= prev.Start + prev.Length)
                {
                    int newEnd = Math.Max(prev.Start + prev.Length, cur.Start + cur.Length);
                    merged[^1] = new ExpressionHighlightSpan(prev.Start, newEnd - prev.Start);
                }
                else
                {
                    merged.Add(cur);
                }
            }

            HighlightedSpans = merged;
            HighlightedSpansChanged?.Invoke(this, EventArgs.Empty);
        }

        #endregion

        private void RefreshGeneratedExpression()
        {
            GeneratedExpression = GraphRoot != null
                ? (GraphRoot.IsFullyParsed ? GraphRoot.Serialize() : GraphRoot.RawText)
                : string.Empty;
        }

        private ConditionNodeViewModel CreateLeafModel(ConditionNodeKind kind)
        {
            bool isUs = SyntaxMode == ConditionalSyntaxMode.UnrealScript;
            return kind switch
            {
                ConditionNodeKind.BoolCondition => ConditionLeafViewModel.Create(PlotVarType.Bool, 0, ComparisonOperator.Equal, true, "0", null, Game, SyntaxMode),
                ConditionNodeKind.IntCondition => ConditionLeafViewModel.Create(PlotVarType.Int, 0, ComparisonOperator.Equal, false, "0", null, Game, SyntaxMode),
                ConditionNodeKind.FloatCondition => ConditionLeafViewModel.Create(PlotVarType.Float, 0, ComparisonOperator.Equal, false, "0", null, Game, SyntaxMode),
                ConditionNodeKind.Expression => ConditionComparisonViewModel.Create(
                    PlotRefExpressionViewModel.Create(PlotVarType.Int, 0, Game, SyntaxMode),
                    ComparisonOperator.Equal,
                    PlotRefExpressionViewModel.Create(PlotVarType.Int, 0, Game, SyntaxMode),
                    null,
                    SyntaxMode),
                ConditionNodeKind.Function => isUs
                    ? ConditionFunctionViewModel.Create("GetLocalBoolVariable", 0, null, "", SyntaxMode)
                    : ConditionFunctionViewModel.Create("", 0, null, null, SyntaxMode),
                ConditionNodeKind.BoolLiteral => ConditionBoolLiteralViewModel.Create(true, null, SyntaxMode),
                ConditionNodeKind.RawExpression => ConditionComplexLeafViewModel.Create(isUs ? "FALSE" : "Bool false", null),
                _ => null
            };
        }

        private static ConditionNodeViewModel DeepCloneLeaf(ConditionNodeViewModel source)
        {
            return DeepCloneAst(source, null);
        }

        private static ConditionNodeViewModel DeepCloneAst(
            ConditionNodeViewModel source,
            ConditionGroupViewModel newParent,
            Dictionary<ConditionNodeViewModel, ConditionVisualNode> leafToVisual = null)
        {
            ConditionNodeViewModel cloned;
            switch (source)
            {
                case ConditionLeafViewModel leaf:
                    cloned = ConditionLeafViewModel.Create(leaf.PlotType, leaf.PlotIndex, leaf.Operator, leaf.BoolValue, leaf.NumericValue, newParent, leaf.Game, leaf.SyntaxMode);
                    break;
                case ConditionBoolLiteralViewModel literal:
                    cloned = ConditionBoolLiteralViewModel.Create(literal.Value, newParent, literal.SyntaxMode);
                    break;
                case ConditionFunctionViewModel func:
                    cloned = ConditionFunctionViewModel.Create(func.FunctionName, func.Value, newParent, func.Tag, func.SyntaxMode);
                    break;
                case ConditionComplexLeafViewModel complex:
                    cloned = ConditionComplexLeafViewModel.Create(complex.RawExpression, newParent);
                    break;
                case ConditionComparisonViewModel cmp:
                    cloned = ConditionComparisonViewModel.Create(
                        CloneExpression(cmp.LeftSide), cmp.Operator, CloneExpression(cmp.RightSide), newParent, cmp.SyntaxMode);
                    break;
                case ConditionGroupViewModel group:
                    var clonedGroup = new ConditionGroupViewModel
                    {
                        LogicalOperator = group.LogicalOperator,
                        IsNegated = group.IsNegated,
                        UseExplicitBoolNegation = group.UseExplicitBoolNegation,
                        Game = group.Game,
                        SyntaxMode = group.SyntaxMode,
                        Parent = newParent
                    };
                    foreach (ConditionNodeViewModel child in group.Children)
                    {
                        ConditionNodeViewModel childClone = DeepCloneAst(child, clonedGroup, leafToVisual);
                        if (childClone != null)
                        {
                            clonedGroup.Children.Add(childClone);
                        }
                    }
                    return clonedGroup;
                default:
                    return null;
            }

            if (leafToVisual != null && leafToVisual.TryGetValue(source, out ConditionVisualNode visual))
            {
                leafToVisual[cloned] = visual;
            }
            return cloned;
        }

        private static ExpressionNodeViewModel CloneExpression(ExpressionNodeViewModel expr)
        {
            return expr switch
            {
                PlotRefExpressionViewModel p => PlotRefExpressionViewModel.Create(p.PlotType, p.PlotIndex, p.Game, p.SyntaxMode),
                LiteralExpressionViewModel l => LiteralExpressionViewModel.Create(l.Value),
                FunctionExpressionViewModel f => FunctionExpressionViewModel.Create(f.FunctionName, f.Value, f.Tag, f.SyntaxMode),
                ArithmeticExpressionViewModel a => ArithmeticExpressionViewModel.Create(a.Operator, a.Operands.Select(CloneExpression)),
                _ => LiteralExpressionViewModel.Create(expr?.Serialize() ?? "i0")
            };
        }

        #endregion

        #region Undo / Redo History

        /// <summary>
        /// Undoes up to <paramref name="count"/> history steps. Returns true if at least one step was undone.
        /// </summary>
        public bool Undo(int count = 1) => ApplyHistorySteps(_undoStack, _redoStack, count);

        /// <summary>
        /// Redoes up to <paramref name="count"/> history steps. Returns true if at least one step was redone.
        /// </summary>
        public bool Redo(int count = 1) => ApplyHistorySteps(_redoStack, _undoStack, count);

        /// <summary>
        /// Clears all undo and redo history entries, keeping the current graph state as the new baseline.
        /// </summary>
        public void ClearHistory()
        {
            _undoStack.Clear();
            _redoStack.Clear();
            _activeInlineEdit = null;
            _moveStartSnapshot = null;
            _cuttingBatch = null;
            _currentSnapshot = IsFullyParsed ? CaptureSnapshot() : null;
            RaiseHistoryChanged();
        }

        /// <summary>
        /// Marks the end of an inline text edit so the next edit to the same field creates a new history entry.
        /// </summary>
        public void CommitInlineEditBoundary()
        {
            _activeInlineEdit = null;
        }

        /// <summary>
        /// Groups multiple model mutations (e.g. Plot Picker setting both type and ID) into a single undo step.
        /// </summary>
        public void RunAtomicEdit(string description, Action editAction)
        {
            if (editAction == null || !IsFullyParsed)
            {
                return;
            }

            if (_isInAtomicEdit)
            {
                editAction();
                return;
            }

            FlowGraphSnapshot before = CaptureSnapshot();
            _isInAtomicEdit = true;
            _atomicEditChanged = false;
            try
            {
                editAction();
            }
            finally
            {
                _isInAtomicEdit = false;
            }

            if (_atomicEditChanged)
            {
                CommitFlowToGraphRoot();
                RecordHistoryEntry(before, description, affectsExpression: true, isLocationOnly: false);
            }
        }

        private bool ApplyHistorySteps(List<HistoryEntry> from, List<HistoryEntry> to, int count)
        {
            if (!IsFullyParsed || count <= 0 || from.Count == 0)
            {
                return false;
            }

            _activeInlineEdit = null;
            _moveStartSnapshot = null;
            _cuttingBatch = null;

            FlowGraphSnapshot liveState = CaptureSnapshot();
            FlowGraphSnapshot targetState = liveState;
            bool anyAffectsExpression = false;
            bool allLocationOnly = true;

            int stepsToApply = Math.Min(count, from.Count);
            for (int i = 0; i < stepsToApply; i++)
            {
                int topIdx = from.Count - 1;
                HistoryEntry entry = from[topIdx];
                from.RemoveAt(topIdx);

                to.Add(entry with { Snapshot = targetState });
                targetState = entry.Snapshot;
                anyAffectsExpression |= entry.AffectsExpression;
                allLocationOnly &= entry.IsLocationOnly;
            }

            RestoreSnapshot(targetState, isLocationOnly: allLocationOnly, notifyGraphModified: anyAffectsExpression);
            RaiseHistoryChanged();
            return true;
        }

        private void RecordHistoryEntry(FlowGraphSnapshot before, string description, bool affectsExpression, bool isLocationOnly)
        {
            if (before == null || !IsFullyParsed)
            {
                return;
            }

            _activeInlineEdit = null;
            _undoStack.Add(new HistoryEntry(before, description, affectsExpression, isLocationOnly));
            if (_undoStack.Count > MaxHistoryEntries)
            {
                _undoStack.RemoveAt(0);
            }
            _redoStack.Clear();
            _currentSnapshot = CaptureSnapshot();
            RaiseHistoryChanged();
        }

        private void RecordInlinePropertyEdit(FlowGraphSnapshot before, object sender, string propertyName)
        {
            DateTime now = DateTime.UtcNow;

            // Absorb synchronous side-effect property resets fired by ConditionLeafViewModel.PlotType setter
            if (_activeInlineEdit is { IsPlotTypeCascade: true } cascade &&
                ReferenceEquals(cascade.Target, sender) &&
                (now - cascade.TimestampUtc).TotalMilliseconds <= 100 &&
                _undoStack.Count > 0 &&
                IsPlotTypeCascadeSideEffect(sender, propertyName, cascade.CascadePlotType))
            {
                _redoStack.Clear();
                _currentSnapshot = CaptureSnapshot();
                return;
            }

            string description = DescribeInlinePropertyEdit(sender, propertyName);

            if (IsCoalescableTextProperty(sender, propertyName) &&
                _activeInlineEdit is { IsPlotTypeCascade: false } active &&
                ReferenceEquals(active.Target, sender) &&
                string.Equals(active.PropertyName, propertyName, StringComparison.Ordinal) &&
                (now - active.TimestampUtc) <= InlineEditCoalesceWindow &&
                _undoStack.Count > 0)
            {
                int topIdx = _undoStack.Count - 1;
                _undoStack[topIdx] = _undoStack[topIdx] with { Description = description };
                _activeInlineEdit = active with { TimestampUtc = now };
                _redoStack.Clear();
                _currentSnapshot = CaptureSnapshot();
                RaiseHistoryChanged();
                return;
            }

            _undoStack.Add(new HistoryEntry(before, description, AffectsExpression: true, IsLocationOnly: false));
            if (_undoStack.Count > MaxHistoryEntries)
            {
                _undoStack.RemoveAt(0);
            }

            if (sender is ConditionLeafViewModel leaf && propertyName == nameof(ConditionLeafViewModel.PlotType))
            {
                _activeInlineEdit = new InlineEditCoalesceState(sender, propertyName, now, IsPlotTypeCascade: true, leaf.PlotType);
            }
            else if (IsCoalescableTextProperty(sender, propertyName))
            {
                _activeInlineEdit = new InlineEditCoalesceState(sender, propertyName, now, IsPlotTypeCascade: false, PlotVarType.Bool);
            }
            else
            {
                _activeInlineEdit = null;
            }

            _redoStack.Clear();
            _currentSnapshot = CaptureSnapshot();
            RaiseHistoryChanged();
        }

        private FlowGraphSnapshot CaptureSnapshot()
        {
            var nodeSnapshots = new List<VisualNodeSnapshot>(Nodes.Count);
            foreach (ConditionVisualNode node in Nodes)
            {
                nodeSnapshots.Add(new VisualNodeSnapshot(
                    node.NodeId,
                    node.Role,
                    node.Model != null ? DeepCloneLeaf(node.Model) : null,
                    node.Location,
                    node.IsCollapsed,
                    node.MeasuredSize,
                    node.StartTarget?.NodeId,
                    node.TrueTarget?.NodeId,
                    node.FalseTarget?.NodeId));
            }

            int[] selectedIds = SelectedNodes.Select(n => n.NodeId).ToArray();
            var clonedLeafIds = new Dictionary<ConditionNodeViewModel, int>();
            ConditionGroupViewModel clonedRoot = GraphRoot?.RootGroup != null
                ? (ConditionGroupViewModel)DeepCloneAstWithLeafMap(GraphRoot.RootGroup, null, _currentRootLeafNodeIds, clonedLeafIds)
                : null;

            return new FlowGraphSnapshot(nodeSnapshots, selectedIds, clonedRoot, clonedLeafIds);
        }

        private void RestoreSnapshot(FlowGraphSnapshot snapshot, bool isLocationOnly, bool notifyGraphModified)
        {
            if (snapshot == null)
            {
                return;
            }

            if (isLocationOnly && TryApplyLocationsOnly(snapshot))
            {
                _currentSnapshot = CaptureSnapshot();
                return;
            }

            _suppressPropertySync = true;
            _suppressSelectionEvents = true;
            try
            {
                DisposeSubscriptions();
                Nodes.Clear();
                Connections.Clear();
                SelectedNodes.Clear();
                GroupFrames.Clear();
                _nodeExpressionSpans.Clear();

                var byId = new Dictionary<int, ConditionVisualNode>(snapshot.Nodes.Count);
                StartNode = null;
                ResultTrueNode = null;
                ResultFalseNode = null;

                foreach (VisualNodeSnapshot snap in snapshot.Nodes)
                {
                    ConditionNodeViewModel clonedModel = snap.Model != null ? DeepCloneLeaf(snap.Model) : null;
                    if (clonedModel != null)
                    {
                        SubscribeModel(clonedModel);
                    }

                    var visual = new ConditionVisualNode(snap.Role, clonedModel)
                    {
                        NodeId = snap.NodeId,
                        Location = snap.Location,
                        IsCollapsed = snap.IsCollapsed,
                        MeasuredSize = snap.MeasuredSize
                    };
                    SubscribeVisualNode(visual);

                    if (snap.NodeId >= _nextNodeId)
                    {
                        _nextNodeId = snap.NodeId + 1;
                    }

                    switch (snap.Role)
                    {
                        case FlowNodeRole.Start: StartNode = visual; break;
                        case FlowNodeRole.ResultTrue: ResultTrueNode = visual; break;
                        case FlowNodeRole.ResultFalse: ResultFalseNode = visual; break;
                    }

                    Nodes.Add(visual);
                    byId[snap.NodeId] = visual;
                }

                foreach (VisualNodeSnapshot snap in snapshot.Nodes)
                {
                    ConditionVisualNode visual = byId[snap.NodeId];
                    if (snap.StartTargetId.HasValue && byId.TryGetValue(snap.StartTargetId.Value, out ConditionVisualNode startTarget))
                    {
                        visual.StartTarget = startTarget;
                    }
                    if (snap.TrueTargetId.HasValue && byId.TryGetValue(snap.TrueTargetId.Value, out ConditionVisualNode trueTarget))
                    {
                        visual.TrueTarget = trueTarget;
                    }
                    if (snap.FalseTargetId.HasValue && byId.TryGetValue(snap.FalseTargetId.Value, out ConditionVisualNode falseTarget))
                    {
                        visual.FalseTarget = falseTarget;
                    }
                }

                var restoredLeafNodeIds = new Dictionary<ConditionNodeViewModel, int>();
                ConditionGroupViewModel restoredRoot = snapshot.RootGroup != null
                    ? (ConditionGroupViewModel)DeepCloneAstWithLeafMap(snapshot.RootGroup, null, snapshot.RootLeafNodeIds, restoredLeafNodeIds)
                    : null;

                var leafToVisual = new Dictionary<ConditionNodeViewModel, ConditionVisualNode>(restoredLeafNodeIds.Count);
                foreach ((ConditionNodeViewModel leaf, int nodeId) in restoredLeafNodeIds)
                {
                    if (byId.TryGetValue(nodeId, out ConditionVisualNode visual))
                    {
                        leafToVisual[leaf] = visual;
                    }
                }

                GraphRoot.RootGroup = restoredRoot;
                _currentRootLeafNodeIds = restoredLeafNodeIds;
                _lastSyncedSignature = GraphRoot.GetStateSignature();

                RebuildConnectionsAndReachability();
                RebuildExpressionSpansAndGroupFrames(restoredRoot, leafToVisual);

                foreach (int selectedId in snapshot.SelectedNodeIds)
                {
                    if (byId.TryGetValue(selectedId, out ConditionVisualNode selected))
                    {
                        SelectedNodes.Add(selected);
                    }
                }

                StatusMessage = null;
                UpdateGroupFrameBounds();
                RefreshGeneratedExpression();
                RecomputeHighlightedSpans();
                _currentSnapshot = CaptureSnapshot();
            }
            finally
            {
                _suppressSelectionEvents = false;
                _suppressPropertySync = false;
            }

            if (notifyGraphModified)
            {
                GraphModified?.Invoke(this, EventArgs.Empty);
            }
        }

        private bool TryApplyLocationsOnly(FlowGraphSnapshot snapshot)
        {
            if (Nodes.Count != snapshot.Nodes.Count)
            {
                return false;
            }

            var byId = new Dictionary<int, ConditionVisualNode>(Nodes.Count);
            for (int i = 0; i < Nodes.Count; i++)
            {
                if (Nodes[i].NodeId != snapshot.Nodes[i].NodeId)
                {
                    return false;
                }
                byId[Nodes[i].NodeId] = Nodes[i];
            }

            _suppressPropertySync = true;
            _suppressSelectionEvents = true;
            try
            {
                for (int i = 0; i < Nodes.Count; i++)
                {
                    Nodes[i].DragPreviewLocation = null;
                    Nodes[i].Location = snapshot.Nodes[i].Location;
                    Nodes[i].IsCollapsed = snapshot.Nodes[i].IsCollapsed;
                }

                SelectedNodes.Clear();
                foreach (int selectedId in snapshot.SelectedNodeIds)
                {
                    if (byId.TryGetValue(selectedId, out ConditionVisualNode selected))
                    {
                        SelectedNodes.Add(selected);
                    }
                }

                StatusMessage = null;
                UpdateGroupFrameBounds();
                RecomputeHighlightedSpans();
            }
            finally
            {
                _suppressSelectionEvents = false;
                _suppressPropertySync = false;
            }

            return true;
        }

        private List<ConditionVisualNode> GetMovedNodes(FlowGraphSnapshot before)
        {
            var moved = new List<ConditionVisualNode>();
            var beforeById = before.Nodes.ToDictionary(n => n.NodeId);
            foreach (ConditionVisualNode node in Nodes)
            {
                if (beforeById.TryGetValue(node.NodeId, out VisualNodeSnapshot oldSnap) &&
                    (Math.Abs(node.Location.X - oldSnap.Location.X) > 0.5 ||
                     Math.Abs(node.Location.Y - oldSnap.Location.Y) > 0.5))
                {
                    moved.Add(node);
                }
            }
            return moved;
        }

        private static IReadOnlyList<string> GetHistoryDescriptions(List<HistoryEntry> stack)
        {
            if (stack.Count == 0)
            {
                return Array.Empty<string>();
            }

            var result = new string[stack.Count];
            for (int i = 0; i < stack.Count; i++)
            {
                result[i] = stack[stack.Count - 1 - i].Description;
            }
            return result;
        }

        private void RaiseHistoryChanged()
        {
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            OnPropertyChanged(nameof(UndoDescriptions));
            OnPropertyChanged(nameof(RedoDescriptions));
        }

        private static bool IsDerivedModelProperty(object sender, string propertyName)
        {
            return propertyName switch
            {
                nameof(ConditionNodeViewModel.Parent) => true,
                nameof(ConditionLeafViewModel.IsBoolType) when sender is ConditionLeafViewModel => true,
                nameof(ConditionLeafViewModel.IsNumericType) when sender is ConditionLeafViewModel => true,
                nameof(ConditionLeafViewModel.PlotPath) when sender is ConditionLeafViewModel => true,
                nameof(ConditionLeafViewModel.UserPlotLabel) when sender is ConditionLeafViewModel => true,
                nameof(ConditionLeafViewModel.FallbackPlotPath) when sender is ConditionLeafViewModel => true,
                nameof(ConditionLeafViewModel.HasUserPlotLabel) when sender is ConditionLeafViewModel => true,
                nameof(ConditionLeafViewModel.DisplayTitle) when sender is ConditionLeafViewModel => true,
                nameof(ConditionLeafViewModel.DisplaySubtitle) when sender is ConditionLeafViewModel => true,
                nameof(ConditionLeafViewModel.PlotLabelToolTip) when sender is ConditionLeafViewModel => true,
                nameof(ConditionLeafViewModel.IsEditingSemanticLabel) when sender is ConditionLeafViewModel => true,
                nameof(ConditionLeafViewModel.SemanticLabelDraft) when sender is ConditionLeafViewModel => true,
                nameof(PlotRefExpressionViewModel.PlotPath) when sender is PlotRefExpressionViewModel => true,
                nameof(PlotRefExpressionViewModel.UserPlotLabel) when sender is PlotRefExpressionViewModel => true,
                nameof(PlotRefExpressionViewModel.FallbackPlotPath) when sender is PlotRefExpressionViewModel => true,
                nameof(PlotRefExpressionViewModel.HasUserPlotLabel) when sender is PlotRefExpressionViewModel => true,
                nameof(PlotRefExpressionViewModel.DisplayTitle) when sender is PlotRefExpressionViewModel => true,
                nameof(PlotRefExpressionViewModel.DisplaySubtitle) when sender is PlotRefExpressionViewModel => true,
                nameof(PlotRefExpressionViewModel.PlotLabelToolTip) when sender is PlotRefExpressionViewModel => true,
                nameof(PlotRefExpressionViewModel.IsEditingSemanticLabel) when sender is PlotRefExpressionViewModel => true,
                nameof(PlotRefExpressionViewModel.SemanticLabelDraft) when sender is PlotRefExpressionViewModel => true,
                nameof(ConditionFunctionViewModel.HasTag) when sender is ConditionFunctionViewModel => true,
                nameof(ConditionFunctionViewModel.ShowTag) when sender is ConditionFunctionViewModel => true,
                nameof(FunctionExpressionViewModel.HasTag) when sender is FunctionExpressionViewModel => true,
                nameof(FunctionExpressionViewModel.ShowTag) when sender is FunctionExpressionViewModel => true,
                nameof(ConditionComparisonViewModel.LeftKind) when sender is ConditionComparisonViewModel => true,
                nameof(ConditionComparisonViewModel.RightKind) when sender is ConditionComparisonViewModel => true,
                nameof(ConditionComparisonViewModel.IsLeftArithmetic) when sender is ConditionComparisonViewModel => true,
                nameof(ConditionComparisonViewModel.IsRightArithmetic) when sender is ConditionComparisonViewModel => true,
                nameof(ConditionComparisonViewModel.CanResetLeft) when sender is ConditionComparisonViewModel => true,
                nameof(ConditionComparisonViewModel.CanResetRight) when sender is ConditionComparisonViewModel => true,
                _ => false
            };
        }

        private static bool IsPlotTypeCascadeSideEffect(object sender, string propertyName, PlotVarType cascadePlotType)
        {
            if (sender is not ConditionLeafViewModel leaf)
            {
                return false;
            }

            if (cascadePlotType == PlotVarType.Bool)
            {
                return (propertyName == nameof(ConditionLeafViewModel.BoolValue) && leaf.BoolValue) ||
                       (propertyName == nameof(ConditionLeafViewModel.Operator) && leaf.Operator == ComparisonOperator.Equal);
            }

            return propertyName == nameof(ConditionLeafViewModel.NumericValue) && leaf.NumericValue == "0";
        }

        private static bool IsCoalescableTextProperty(object sender, string propertyName)
        {
            return sender switch
            {
                ConditionLeafViewModel => propertyName is nameof(ConditionLeafViewModel.PlotIndex) or nameof(ConditionLeafViewModel.NumericValue),
                ConditionFunctionViewModel => propertyName is nameof(ConditionFunctionViewModel.FunctionName) or nameof(ConditionFunctionViewModel.Value) or nameof(ConditionFunctionViewModel.Tag),
                ConditionComplexLeafViewModel => propertyName == nameof(ConditionComplexLeafViewModel.RawExpression),
                PlotRefExpressionViewModel => propertyName == nameof(PlotRefExpressionViewModel.PlotIndex),
                LiteralExpressionViewModel => propertyName == nameof(LiteralExpressionViewModel.Value),
                FunctionExpressionViewModel => propertyName is nameof(FunctionExpressionViewModel.FunctionName) or nameof(FunctionExpressionViewModel.Value) or nameof(FunctionExpressionViewModel.Tag),
                _ => false
            };
        }

        private string DescribeInlinePropertyEdit(object sender, string propertyName)
        {
            switch (sender)
            {
                case ConditionLeafViewModel leaf:
                {
                    ConditionVisualNode visual = FindVisualNode(leaf);
                    string nodeLabel = visual != null ? DescribeNode(visual) : $"{leaf.PlotType}[{leaf.PlotIndex}]";
                    return propertyName switch
                    {
                        nameof(ConditionLeafViewModel.PlotType) => $"Change type to {leaf.PlotType} on {nodeLabel}",
                        nameof(ConditionLeafViewModel.PlotIndex) => $"Change plot ID to {leaf.PlotIndex} ({nodeLabel})",
                        nameof(ConditionLeafViewModel.Operator) => $"Change operator to {FormatOperator(leaf.Operator)} on {nodeLabel}",
                        nameof(ConditionLeafViewModel.BoolValue) => $"Set {nodeLabel} to {(leaf.BoolValue ? "True" : "False")}",
                        nameof(ConditionLeafViewModel.NumericValue) => $"Set {nodeLabel} value to {leaf.NumericValue}",
                        _ => $"Edit {nodeLabel}"
                    };
                }
                case ConditionBoolLiteralViewModel lit:
                    return $"Set Bool Literal to {(lit.Value ? "True" : "False")}";
                case ConditionComparisonViewModel cmp:
                    return propertyName == nameof(ConditionComparisonViewModel.Operator)
                        ? $"Change compare operator to {FormatOperator(cmp.Operator)}"
                        : "Edit Expression Compare";
                case ConditionFunctionViewModel fn:
                    return propertyName switch
                    {
                        nameof(ConditionFunctionViewModel.FunctionName) => $"Edit function name ({Truncate(fn.FunctionName, 24)})",
                        nameof(ConditionFunctionViewModel.Value) => $"Edit function value → {fn.Value}",
                        nameof(ConditionFunctionViewModel.Tag) => $"Edit function tag ({Truncate(fn.Tag, 24)})",
                        _ => "Edit Function Check"
                    };
                case ConditionComplexLeafViewModel:
                    return "Edit Raw Expression";
                case PlotRefExpressionViewModel plotRef:
                    return propertyName == nameof(PlotRefExpressionViewModel.PlotType)
                        ? $"Change operand type to {plotRef.PlotType}"
                        : $"Change operand plot ID to {plotRef.PlotIndex}";
                case LiteralExpressionViewModel litExpr:
                    return $"Edit literal → {Truncate(litExpr.Value, 24)}";
                case FunctionExpressionViewModel fnExpr:
                    return propertyName switch
                    {
                        nameof(FunctionExpressionViewModel.FunctionName) => $"Edit operand function ({Truncate(fnExpr.FunctionName, 24)})",
                        nameof(FunctionExpressionViewModel.Value) => $"Edit operand function value → {fnExpr.Value}",
                        nameof(FunctionExpressionViewModel.Tag) => $"Edit operand function tag ({Truncate(fnExpr.Tag, 24)})",
                        _ => "Edit operand function"
                    };
                case ArithmeticExpressionViewModel arith:
                    return $"Change arithmetic operator to {arith.Operator}";
                default:
                    return "Edit condition";
            }
        }

        private static string DescribeNodeKind(ConditionNodeKind kind) => kind switch
        {
            ConditionNodeKind.BoolCondition => "Bool Condition",
            ConditionNodeKind.IntCondition => "Int Condition",
            ConditionNodeKind.FloatCondition => "Float Condition",
            ConditionNodeKind.Expression => "Expression Compare",
            ConditionNodeKind.Function => "Function Check",
            ConditionNodeKind.BoolLiteral => "Bool Literal",
            ConditionNodeKind.RawExpression => "Raw Expression",
            _ => "Condition"
        };

        private static string DescribePin(ConditionPin pin)
        {
            if (pin == null) return "pin";
            if (pin.Kind == FlowPinKind.StartOut) return "Start";
            return $"{DescribeNode(pin.Owner)}.{pin.Label}";
        }

        private static string DescribeNode(ConditionVisualNode node)
        {
            if (node == null) return "node";
            return node.Role switch
            {
                FlowNodeRole.Start => "Start",
                FlowNodeRole.ResultTrue => "TRUE",
                FlowNodeRole.ResultFalse => "FALSE",
                _ => node.Model switch
                {
                    ConditionLeafViewModel leaf => FormatLeafLabel(leaf),
                    ConditionComparisonViewModel => "Expression Compare",
                    ConditionFunctionViewModel fn => string.IsNullOrWhiteSpace(fn.FunctionName)
                        ? "Function Check"
                        : $"Fn:{Truncate(fn.FunctionName, 24)}",
                    ConditionBoolLiteralViewModel lit => lit.Value ? "Bool true" : "Bool false",
                    ConditionComplexLeafViewModel => "Raw Expression",
                    _ => "Condition"
                }
            };
        }

        private static string FormatLeafLabel(ConditionLeafViewModel leaf)
        {
            string baseRef = $"{leaf.PlotType}[{leaf.PlotIndex}]";
            if (leaf.HasUserPlotLabel)
            {
                return $"{Truncate(leaf.UserPlotLabel, 26)} ({baseRef})";
            }

            if (string.IsNullOrWhiteSpace(leaf.PlotPath))
            {
                return baseRef;
            }

            int lastDot = leaf.PlotPath.LastIndexOf('.');
            string leafName = lastDot >= 0 && lastDot < leaf.PlotPath.Length - 1
                ? leaf.PlotPath[(lastDot + 1)..]
                : leaf.PlotPath;
            return $"{Truncate(leafName, 26)} ({baseRef})";
        }

        private static string FormatOperator(ComparisonOperator op) => op switch
        {
            ComparisonOperator.Equal => "==",
            ComparisonOperator.NotEqual => "!=",
            ComparisonOperator.LessThan => "<",
            ComparisonOperator.LessOrEqual => "<=",
            ComparisonOperator.GreaterThan => ">",
            ComparisonOperator.GreaterOrEqual => ">=",
            _ => "=="
        };

        private static string Truncate(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLen)
            {
                return text ?? string.Empty;
            }
            return text[..(maxLen - 1)] + "…";
        }

        private static ConditionNodeViewModel DeepCloneAstWithLeafMap(
            ConditionNodeViewModel source,
            ConditionGroupViewModel newParent,
            IReadOnlyDictionary<ConditionNodeViewModel, int> sourceLeafNodeIds,
            Dictionary<ConditionNodeViewModel, int> targetLeafNodeIds)
        {
            ConditionNodeViewModel cloned;
            switch (source)
            {
                case ConditionLeafViewModel leaf:
                    cloned = ConditionLeafViewModel.Create(leaf.PlotType, leaf.PlotIndex, leaf.Operator, leaf.BoolValue, leaf.NumericValue, newParent, leaf.Game, leaf.SyntaxMode);
                    break;
                case ConditionBoolLiteralViewModel literal:
                    cloned = ConditionBoolLiteralViewModel.Create(literal.Value, newParent, literal.SyntaxMode);
                    break;
                case ConditionFunctionViewModel func:
                    cloned = ConditionFunctionViewModel.Create(func.FunctionName, func.Value, newParent, func.Tag, func.SyntaxMode);
                    break;
                case ConditionComplexLeafViewModel complex:
                    cloned = ConditionComplexLeafViewModel.Create(complex.RawExpression, newParent);
                    break;
                case ConditionComparisonViewModel cmp:
                    cloned = ConditionComparisonViewModel.Create(
                        CloneExpression(cmp.LeftSide), cmp.Operator, CloneExpression(cmp.RightSide), newParent, cmp.SyntaxMode);
                    break;
                case ConditionGroupViewModel group:
                    var clonedGroup = new ConditionGroupViewModel
                    {
                        LogicalOperator = group.LogicalOperator,
                        IsNegated = group.IsNegated,
                        UseExplicitBoolNegation = group.UseExplicitBoolNegation,
                        Game = group.Game,
                        SyntaxMode = group.SyntaxMode,
                        Parent = newParent
                    };
                    foreach (ConditionNodeViewModel child in group.Children)
                    {
                        ConditionNodeViewModel childClone = DeepCloneAstWithLeafMap(child, clonedGroup, sourceLeafNodeIds, targetLeafNodeIds);
                        if (childClone != null)
                        {
                            clonedGroup.Children.Add(childClone);
                        }
                    }
                    return clonedGroup;
                default:
                    return null;
            }

            if (sourceLeafNodeIds != null && sourceLeafNodeIds.TryGetValue(source, out int nodeId))
            {
                targetLeafNodeIds[cloned] = nodeId;
            }
            return cloned;
        }

        #endregion
    }
}
