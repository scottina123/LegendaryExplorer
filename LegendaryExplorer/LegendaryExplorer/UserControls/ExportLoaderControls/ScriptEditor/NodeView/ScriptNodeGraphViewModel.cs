using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LegendaryExplorer.SharedUI;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.UnrealScript.Analysis.Visitors;
using LegendaryExplorerCore.UnrealScript.Language.Tree;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.NodeView
{
    public enum ScriptNodeKind
    {
        Entry,
        // Executable statements
        Call,
        SetVariable,
        Branch,
        ForLoop,
        WhileLoop,
        ForEachLoop,
        DoUntilLoop,
        Switch,
        Return,
        Break,
        Continue,
        Stop,
        Label,
        Goto,
        Assert,
        Comment,
        RawStatement,
        // Default properties & Subobjects
        PropertyAssign,
        Subobject,
        // Declarations
        VarDecl,
        ConstDecl,
        EnumDecl,
        StructDecl
    }

    public enum ScriptPinKind
    {
        In,
        ExecOut,
        NextOut,
        TrueOut,
        FalseOut,
        LoopBodyOut,
        LoopCompletedOut,
        SwitchCaseOut,
        SwitchDefaultOut,
        SwitchAfterOut,
        SubobjectPropsOut,
        StructMembersOut,
        StructDefaultsOut
    }

    public enum ScriptTargetKind
    {
        FunctionBody,
        StateBody,
        DefaultProperties,
        ClassDeclarations,
        StandaloneStruct,
        StandaloneEnum,
        StandaloneVariable,
        StandaloneConst
    }

    public sealed class ScriptLocalVariable : NotifyPropertyChangedBase
    {
        private string _declaration;
        public string Declaration
        {
            get => _declaration;
            set => SetProperty(ref _declaration, value);
        }

        public ScriptLocalVariable(string declaration)
        {
            _declaration = declaration;
        }
    }

    public sealed class ScriptEnumValueItem : NotifyPropertyChangedBase
    {
        private string _name;
        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        public ScriptEnumValueItem(string name)
        {
            _name = name;
        }
    }

    public sealed class ScriptTargetItem
    {
        public ScriptTargetKind Kind { get; }
        public string DisplayName { get; }
        public string HeaderSignature { get; }
        public ASTNode AstNode { get; }
        public Function FunctionAst => AstNode as Function;
        public State StateAst => AstNode as State;
        public Class ClassAst => AstNode as Class;
        public DefaultPropertiesBlock DefaultsAst => AstNode as DefaultPropertiesBlock;
        public Struct StructAst => AstNode as Struct;
        public Enumeration EnumAst => AstNode as Enumeration;
        public VariableDeclaration VarAst => AstNode as VariableDeclaration;
        public Const ConstAst => AstNode as Const;

        /// <summary>Inclusive start index in full source to replace on edit.</summary>
        public int ReplaceStartIndex { get; set; }
        /// <summary>Exclusive end index in full source to replace on edit.</summary>
        public int ReplaceEndIndex { get; set; }
        public string BaseIndent { get; }
        public bool NeedsDefaultsHeaderPrefix { get; set; }
        public string DefaultsKeyword { get; }

        public CodeBody CodeBody => FunctionAst?.Body ?? StateAst?.Body ?? DefaultsAst;
        public bool IsExecutable => Kind is ScriptTargetKind.FunctionBody or ScriptTargetKind.StateBody;
        public bool IsDefaults => Kind == ScriptTargetKind.DefaultProperties;
        public bool IsDeclarations => Kind is ScriptTargetKind.ClassDeclarations or ScriptTargetKind.StandaloneStruct
            or ScriptTargetKind.StandaloneEnum or ScriptTargetKind.StandaloneVariable or ScriptTargetKind.StandaloneConst;

        public ScriptTargetItem(
            ScriptTargetKind kind,
            string displayName,
            string headerSignature,
            ASTNode astNode,
            int replaceStartIndex,
            int replaceEndIndex,
            string baseIndent,
            bool needsDefaultsHeaderPrefix = false,
            string defaultsKeyword = "defaultproperties")
        {
            Kind = kind;
            DisplayName = displayName;
            HeaderSignature = headerSignature;
            AstNode = astNode;
            ReplaceStartIndex = replaceStartIndex;
            ReplaceEndIndex = replaceEndIndex;
            BaseIndent = baseIndent;
            NeedsDefaultsHeaderPrefix = needsDefaultsHeaderPrefix;
            DefaultsKeyword = defaultsKeyword;
        }

        public override string ToString() => DisplayName;
    }

    public sealed class ScriptPin : NotifyPropertyChangedBase
    {
        internal static readonly Brush ExecPinBrush = FreezeBrush(System.Windows.Media.Color.FromRgb(210, 220, 236));
        internal static readonly Brush TruePinBrush = FreezeBrush(System.Windows.Media.Color.FromRgb(74, 222, 128));
        internal static readonly Brush FalsePinBrush = FreezeBrush(System.Windows.Media.Color.FromRgb(248, 113, 113));
        internal static readonly Brush LoopBodyPinBrush = FreezeBrush(System.Windows.Media.Color.FromRgb(96, 165, 250));
        internal static readonly Brush SwitchCasePinBrush = FreezeBrush(System.Windows.Media.Color.FromRgb(192, 132, 252));
        internal static readonly Brush DefaultsPinBrush = FreezeBrush(System.Windows.Media.Color.FromRgb(251, 191, 36));
        internal static readonly Brush InputPinBrush = FreezeBrush(System.Windows.Media.Color.FromRgb(186, 198, 218));

        public ScriptVisualNode Owner { get; }
        public ScriptPinKind Kind { get; }
        public bool IsInput => Kind == ScriptPinKind.In;
        public bool IsOutput => !IsInput;
        public bool IsSwitchCase => Kind == ScriptPinKind.SwitchCaseOut;

        private string _label;
        public string Label
        {
            get => _label;
            set => SetProperty(ref _label, value);
        }

        private string _caseValue;
        public string CaseValue
        {
            get => _caseValue;
            set => SetProperty(ref _caseValue, value);
        }

        private ScriptVisualNode _target;
        public ScriptVisualNode Target
        {
            get => _target;
            set => SetProperty(ref _target, value);
        }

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

        public Brush Color { get; }

        public string ToolTipText => Kind switch
        {
            ScriptPinKind.In => "Input connection. Drag from an output pin to connect. Alt+click to break incoming wires.",
            ScriptPinKind.ExecOut => "Entry flow. Drag to the first node.",
            ScriptPinKind.NextOut => "Next item in sequence. Drag to another node or drop on canvas to add.",
            ScriptPinKind.TrueOut => "Executed when the If condition is TRUE.",
            ScriptPinKind.FalseOut => "Executed when the If condition is FALSE.",
            ScriptPinKind.LoopBodyOut => "Statements executed inside each iteration of the loop.",
            ScriptPinKind.LoopCompletedOut => "Executed after the loop finishes.",
            ScriptPinKind.SwitchCaseOut => "Executed when the switch matches this Case value.",
            ScriptPinKind.SwitchDefaultOut => "Executed when no Case matches (default branch).",
            ScriptPinKind.SwitchAfterOut => "Executed after the Switch block finishes.",
            ScriptPinKind.SubobjectPropsOut => "Properties and nested subobjects defined inside this Subobject.",
            ScriptPinKind.StructMembersOut => "Member variable declarations inside this Struct.",
            ScriptPinKind.StructDefaultsOut => "Default property assignments (structdefaultproperties) for this Struct.",
            _ => string.Empty
        };

        public ScriptPin(ScriptVisualNode owner, ScriptPinKind kind, string label = null, string caseValue = null)
        {
            Owner = owner;
            Kind = kind;
            _caseValue = caseValue;
            _label = label ?? kind switch
            {
                ScriptPinKind.In => "In",
                ScriptPinKind.ExecOut => "Start",
                ScriptPinKind.NextOut => "Next",
                ScriptPinKind.TrueOut => "True",
                ScriptPinKind.FalseOut => "False",
                ScriptPinKind.LoopBodyOut => "Loop Body",
                ScriptPinKind.LoopCompletedOut => "Completed",
                ScriptPinKind.SwitchCaseOut => "Case",
                ScriptPinKind.SwitchDefaultOut => "Default",
                ScriptPinKind.SwitchAfterOut => "After",
                ScriptPinKind.SubobjectPropsOut => "Properties",
                ScriptPinKind.StructMembersOut => "Members",
                ScriptPinKind.StructDefaultsOut => "Defaults",
                _ => string.Empty
            };
            Color = kind switch
            {
                ScriptPinKind.In => InputPinBrush,
                ScriptPinKind.TrueOut => TruePinBrush,
                ScriptPinKind.FalseOut => FalsePinBrush,
                ScriptPinKind.LoopBodyOut or ScriptPinKind.SubobjectPropsOut or ScriptPinKind.StructMembersOut => LoopBodyPinBrush,
                ScriptPinKind.SwitchCaseOut or ScriptPinKind.SwitchDefaultOut => SwitchCasePinBrush,
                ScriptPinKind.StructDefaultsOut => DefaultsPinBrush,
                _ => ExecPinBrush
            };
        }

        private static Brush FreezeBrush(System.Windows.Media.Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    public sealed class ScriptConnection : NotifyPropertyChangedBase
    {
        public ScriptPin Source { get; }
        public ScriptPin Target { get; }
        public Brush Color => Source.Color;

        public ScriptConnection(ScriptPin source, ScriptPin target)
        {
            Source = source;
            Target = target;
        }
    }

    public sealed class ScriptVisualNode : NotifyPropertyChangedBase
    {
        private static readonly Brush EntryAccent = FreezeBrush(System.Windows.Media.Color.FromRgb(74, 222, 128));
        private static readonly Brush EntryHeader = FreezeBrush(System.Windows.Media.Color.FromRgb(22, 54, 40));
        private static readonly Brush CallAccent = FreezeBrush(System.Windows.Media.Color.FromRgb(74, 158, 232));
        private static readonly Brush CallHeader = FreezeBrush(System.Windows.Media.Color.FromRgb(24, 44, 66));
        private static readonly Brush SetAccent = FreezeBrush(System.Windows.Media.Color.FromRgb(47, 186, 152));
        private static readonly Brush SetHeader = FreezeBrush(System.Windows.Media.Color.FromRgb(22, 52, 46));
        private static readonly Brush BranchAccent = FreezeBrush(System.Windows.Media.Color.FromRgb(224, 138, 56));
        private static readonly Brush BranchHeader = FreezeBrush(System.Windows.Media.Color.FromRgb(58, 40, 22));
        private static readonly Brush LoopAccent = FreezeBrush(System.Windows.Media.Color.FromRgb(129, 140, 248));
        private static readonly Brush LoopHeader = FreezeBrush(System.Windows.Media.Color.FromRgb(36, 38, 68));
        private static readonly Brush SwitchAccent = FreezeBrush(System.Windows.Media.Color.FromRgb(192, 132, 252));
        private static readonly Brush SwitchHeader = FreezeBrush(System.Windows.Media.Color.FromRgb(48, 32, 66));
        private static readonly Brush ReturnAccent = FreezeBrush(System.Windows.Media.Color.FromRgb(244, 114, 182));
        private static readonly Brush ReturnHeader = FreezeBrush(System.Windows.Media.Color.FromRgb(62, 28, 48));
        private static readonly Brush JumpAccent = FreezeBrush(System.Windows.Media.Color.FromRgb(251, 146, 60));
        private static readonly Brush JumpHeader = FreezeBrush(System.Windows.Media.Color.FromRgb(60, 36, 20));
        private static readonly Brush LabelAccent = FreezeBrush(System.Windows.Media.Color.FromRgb(251, 191, 36));
        private static readonly Brush LabelHeader = FreezeBrush(System.Windows.Media.Color.FromRgb(56, 46, 20));
        private static readonly Brush CommentAccent = FreezeBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
        private static readonly Brush CommentHeader = FreezeBrush(System.Windows.Media.Color.FromRgb(38, 43, 52));
        private static readonly Brush DetachedAccent = FreezeBrush(System.Windows.Media.Color.FromRgb(138, 144, 156));

        public ScriptNodeKind Kind { get; }

        public bool IsEntry => Kind == ScriptNodeKind.Entry;
        public bool IsCall => Kind == ScriptNodeKind.Call;
        public bool IsSetVariable => Kind == ScriptNodeKind.SetVariable;
        public bool IsBranch => Kind == ScriptNodeKind.Branch;
        public bool IsForLoop => Kind == ScriptNodeKind.ForLoop;
        public bool IsWhileLoop => Kind == ScriptNodeKind.WhileLoop;
        public bool IsForEachLoop => Kind == ScriptNodeKind.ForEachLoop;
        public bool IsDoUntilLoop => Kind == ScriptNodeKind.DoUntilLoop;
        public bool IsLoop => Kind is ScriptNodeKind.ForLoop or ScriptNodeKind.WhileLoop or ScriptNodeKind.ForEachLoop or ScriptNodeKind.DoUntilLoop;
        public bool IsSwitch => Kind == ScriptNodeKind.Switch;
        public bool IsReturn => Kind == ScriptNodeKind.Return;
        public bool IsSimpleTerminal => Kind is ScriptNodeKind.Break or ScriptNodeKind.Continue or ScriptNodeKind.Stop;
        public bool IsLabel => Kind == ScriptNodeKind.Label;
        public bool IsGoto => Kind == ScriptNodeKind.Goto;
        public bool IsAssert => Kind == ScriptNodeKind.Assert;
        public bool IsComment => Kind == ScriptNodeKind.Comment;
        public bool IsRawStatement => Kind == ScriptNodeKind.RawStatement;

        public bool IsPropertyAssign => Kind == ScriptNodeKind.PropertyAssign;
        public bool IsSubobject => Kind == ScriptNodeKind.Subobject;
        public bool IsVarDecl => Kind == ScriptNodeKind.VarDecl;
        public bool IsConstDecl => Kind == ScriptNodeKind.ConstDecl;
        public bool IsEnumDecl => Kind == ScriptNodeKind.EnumDecl;
        public bool IsStructDecl => Kind == ScriptNodeKind.StructDecl;

        private bool _showLocalsEditor;
        public bool ShowLocalsEditor
        {
            get => _showLocalsEditor;
            set => SetProperty(ref _showLocalsEditor, value);
        }

        private bool _isStandaloneRoot;
        public bool IsStandaloneRoot
        {
            get => _isStandaloneRoot;
            set
            {
                if (SetProperty(ref _isStandaloneRoot, value))
                {
                    OnPropertyChanged(nameof(CanDelete));
                    OnPropertyChanged(nameof(HasInputPin));
                }
            }
        }

        public bool CanDelete => !IsEntry && !IsStandaloneRoot;
        public bool HasInputPin => !IsEntry && !IsStandaloneRoot;

        private string _customHeaderTitle;
        public string HeaderTitle
        {
            get => _customHeaderTitle ?? Kind switch
            {
                ScriptNodeKind.Entry => "ENTRY",
                ScriptNodeKind.Call => "Call / Action",
                ScriptNodeKind.SetVariable => "Set Variable",
                ScriptNodeKind.Branch => "Branch (If / Else)",
                ScriptNodeKind.ForLoop => "For Loop",
                ScriptNodeKind.WhileLoop => "While Loop",
                ScriptNodeKind.ForEachLoop => "ForEach Loop",
                ScriptNodeKind.DoUntilLoop => "Do-Until Loop",
                ScriptNodeKind.Switch => "Switch",
                ScriptNodeKind.Return => "Return",
                ScriptNodeKind.Break => "Break",
                ScriptNodeKind.Continue => "Continue",
                ScriptNodeKind.Stop => "Stop (State)",
                ScriptNodeKind.Label => "State Label",
                ScriptNodeKind.Goto => "Goto Label",
                ScriptNodeKind.Assert => "Assert",
                ScriptNodeKind.Comment => "Comment",
                ScriptNodeKind.RawStatement => "UnrealScript Statement",
                ScriptNodeKind.PropertyAssign => "Default Property",
                ScriptNodeKind.Subobject => "Subobject",
                ScriptNodeKind.VarDecl => "Variable Declaration",
                ScriptNodeKind.ConstDecl => "Const Declaration",
                ScriptNodeKind.EnumDecl => "Enum Declaration",
                ScriptNodeKind.StructDecl => "Struct Declaration",
                _ => "Node"
            };
            set => SetProperty(ref _customHeaderTitle, value);
        }

        // Editable fields (shared cleanly across node kinds)
        private string _primaryText = string.Empty;
        public string PrimaryText
        {
            get => _primaryText;
            set => SetProperty(ref _primaryText, value);
        }

        private string _secondaryText = string.Empty;
        public string SecondaryText
        {
            get => _secondaryText;
            set => SetProperty(ref _secondaryText, value);
        }

        private string _tertiaryText = string.Empty;
        public string TertiaryText
        {
            get => _tertiaryText;
            set => SetProperty(ref _tertiaryText, value);
        }

        private bool _isTemplate;
        /// <summary>Used by Subobject nodes: false = Begin Object, true = Begin Template.</summary>
        public bool IsTemplate
        {
            get => _isTemplate;
            set => SetProperty(ref _isTemplate, value);
        }

        public ObservableCollection<ScriptLocalVariable> Locals { get; } = new();
        public ObservableCollection<ScriptEnumValueItem> EnumValues { get; } = new();

        public ScriptPin InputPin { get; }
        public ObservableCollection<ScriptPin> OutputPins { get; } = new();

        public ScriptPin PrimaryOutPin => OutputPins.FirstOrDefault();
        public ScriptPin FindOutputPin(ScriptPinKind kind) => OutputPins.FirstOrDefault(p => p.Kind == kind);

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

        public ScriptVisualNode(ScriptNodeKind kind, bool isStandaloneRoot = false)
        {
            Kind = kind;
            _isStandaloneRoot = isStandaloneRoot;
            ToggleCollapseCommand = new GenericCommand(() => IsCollapsed = !IsCollapsed);

            if (!IsEntry && !isStandaloneRoot)
            {
                InputPin = new ScriptPin(this, ScriptPinKind.In);
            }

            switch (kind)
            {
                case ScriptNodeKind.Entry:
                    OutputPins.Add(new ScriptPin(this, ScriptPinKind.ExecOut));
                    break;
                case ScriptNodeKind.Branch:
                    OutputPins.Add(new ScriptPin(this, ScriptPinKind.TrueOut));
                    OutputPins.Add(new ScriptPin(this, ScriptPinKind.FalseOut));
                    break;
                case ScriptNodeKind.ForLoop:
                case ScriptNodeKind.WhileLoop:
                case ScriptNodeKind.ForEachLoop:
                case ScriptNodeKind.DoUntilLoop:
                    OutputPins.Add(new ScriptPin(this, ScriptPinKind.LoopBodyOut));
                    OutputPins.Add(new ScriptPin(this, ScriptPinKind.LoopCompletedOut));
                    break;
                case ScriptNodeKind.Switch:
                    OutputPins.Add(new ScriptPin(this, ScriptPinKind.SwitchDefaultOut));
                    OutputPins.Add(new ScriptPin(this, ScriptPinKind.SwitchAfterOut));
                    break;
                case ScriptNodeKind.Subobject:
                    OutputPins.Add(new ScriptPin(this, ScriptPinKind.SubobjectPropsOut));
                    OutputPins.Add(new ScriptPin(this, ScriptPinKind.NextOut));
                    break;
                case ScriptNodeKind.StructDecl:
                    OutputPins.Add(new ScriptPin(this, ScriptPinKind.StructMembersOut));
                    OutputPins.Add(new ScriptPin(this, ScriptPinKind.StructDefaultsOut));
                    if (!isStandaloneRoot)
                    {
                        OutputPins.Add(new ScriptPin(this, ScriptPinKind.NextOut));
                    }
                    break;
                case ScriptNodeKind.Return:
                case ScriptNodeKind.Break:
                case ScriptNodeKind.Continue:
                case ScriptNodeKind.Stop:
                    break;
                default:
                    if (!isStandaloneRoot)
                    {
                        OutputPins.Add(new ScriptPin(this, ScriptPinKind.NextOut));
                    }
                    break;
            }

            RefreshAppearance();
        }

        public ScriptPin AddSwitchCasePin(string caseValue)
        {
            if (!IsSwitch) return null;
            var pin = new ScriptPin(this, ScriptPinKind.SwitchCaseOut, label: "Case", caseValue: caseValue ?? "0");
            int defaultIdx = OutputPins.ToList().FindIndex(p => p.Kind == ScriptPinKind.SwitchDefaultOut);
            if (defaultIdx >= 0) OutputPins.Insert(defaultIdx, pin);
            else OutputPins.Add(pin);
            return pin;
        }

        public void RefreshAppearance()
        {
            (Brush accent, Brush header) = Kind switch
            {
                ScriptNodeKind.Entry => (EntryAccent, EntryHeader),
                ScriptNodeKind.Call => (CallAccent, CallHeader),
                ScriptNodeKind.SetVariable or ScriptNodeKind.PropertyAssign or ScriptNodeKind.VarDecl => (SetAccent, SetHeader),
                ScriptNodeKind.Branch => (BranchAccent, BranchHeader),
                ScriptNodeKind.ForLoop or ScriptNodeKind.WhileLoop or ScriptNodeKind.ForEachLoop or ScriptNodeKind.DoUntilLoop or ScriptNodeKind.StructDecl => (LoopAccent, LoopHeader),
                ScriptNodeKind.Switch or ScriptNodeKind.Subobject or ScriptNodeKind.EnumDecl => (SwitchAccent, SwitchHeader),
                ScriptNodeKind.Return => (ReturnAccent, ReturnHeader),
                ScriptNodeKind.Break or ScriptNodeKind.Continue or ScriptNodeKind.Stop or ScriptNodeKind.Goto => (JumpAccent, JumpHeader),
                ScriptNodeKind.Label or ScriptNodeKind.ConstDecl => (LabelAccent, LabelHeader),
                ScriptNodeKind.Comment => (CommentAccent, CommentHeader),
                _ => (CallAccent, CallHeader)
            };

            AccentBrush = IsDetached ? DetachedAccent : accent;
            HeaderTintBrush = header;
            OnPropertyChanged(nameof(AccentBrush));
            OnPropertyChanged(nameof(HeaderTintBrush));
        }

        private static Brush FreezeBrush(System.Windows.Media.Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>
    /// Blueprint / Sequence Editor-style node graph ViewModel for UnrealScript IDE.
    /// Supports Functions, States, Classes (Declarations + Defaults + Functions + States),
    /// DefaultProperties / Properties blocks, Structs, Enums, Variables, and Consts.
    /// </summary>
    public sealed class ScriptNodeGraphViewModel : NotifyPropertyChangedBase
    {
        private const double HorizontalGap = 80;
        private const double VerticalGap = 28;
        private const double DetachedGapY = 64;
        private const double DetachedGapX = 44;

        private readonly HashSet<INotifyPropertyChanged> _subscribedNodes = new();
        private string _currentFullSource = string.Empty;
        private bool _suppressEmit;

        public ObservableCollection<ScriptTargetItem> Targets { get; } = new();
        public ObservableCollection<ScriptVisualNode> Nodes { get; } = new();
        public ObservableCollection<ScriptConnection> Connections { get; } = new();
        public ObservableCollection<ScriptVisualNode> SelectedNodes { get; } = new();

        public ScriptVisualNode EntryNode { get; private set; }

        private ScriptTargetItem _selectedTarget;
        public ScriptTargetItem SelectedTarget
        {
            get => _selectedTarget;
            set
            {
                if (SetProperty(ref _selectedTarget, value) && value != null)
                {
                    LoadSelectedTarget();
                    NotifyTargetModeProperties();
                }
            }
        }

        public bool HasMultipleTargets => Targets.Count > 1;
        public bool IsExecutableTarget => SelectedTarget?.IsExecutable == true;
        public bool IsDefaultsTarget => SelectedTarget?.IsDefaults == true;
        public bool IsClassDeclarationsTarget => SelectedTarget?.Kind == ScriptTargetKind.ClassDeclarations;
        public bool IsStandaloneStructTarget => SelectedTarget?.Kind == ScriptTargetKind.StandaloneStruct;
        public bool IsSingleDeclarationTarget => SelectedTarget?.Kind is ScriptTargetKind.StandaloneEnum or ScriptTargetKind.StandaloneVariable or ScriptTargetKind.StandaloneConst;

        private bool _isSupported;
        public bool IsSupported
        {
            get => _isSupported;
            private set
            {
                if (SetProperty(ref _isSupported, value))
                {
                    OnPropertyChanged(nameof(IsUnsupported));
                }
            }
        }

        public bool IsUnsupported => !IsSupported;

        private string _unsupportedMessage = "Load an UnrealScript export to use Node View.";
        public string UnsupportedMessage
        {
            get => _unsupportedMessage;
            private set => SetProperty(ref _unsupportedMessage, value);
        }

        private string _generatedCodePreview = string.Empty;
        public string GeneratedCodePreview
        {
            get => _generatedCodePreview;
            private set => SetProperty(ref _generatedCodePreview, value);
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
            ? "1 unattached node (wire In to include in generated script)"
            : $"{DetachedNodeCount} unattached nodes (wire In to include)";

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
        public ICommand AddLocalVariableCommand { get; }
        public ICommand RemoveLocalVariableCommand { get; }
        public ICommand AddSwitchCaseCommand { get; }
        public ICommand RemoveSwitchCaseCommand { get; }
        public ICommand AddEnumValueCommand { get; }
        public ICommand RemoveEnumValueCommand { get; }

        public event EventHandler<string> ScriptSourceGenerated;
        public event EventHandler<ScriptPin> EmptyCanvasConnectionRequested;

        public ScriptNodeGraphViewModel()
        {
            ConnectCommand = new RelayCommand(HandleConnectCommand);
            DisconnectCommand = new RelayCommand(HandleDisconnectCommand);
            RemoveConnectionCommand = new RelayCommand(HandleRemoveConnectionCommand);
            AutoLayoutCommand = new GenericCommand(AutoLayout);
            DeleteNodeCommand = new RelayCommand(p => { if (p is ScriptVisualNode n) DeleteNode(n, bypass: false); });
            DeleteAndBypassNodeCommand = new RelayCommand(p => { if (p is ScriptVisualNode n) DeleteNode(n, bypass: true); });
            DeleteSelectedCommand = new GenericCommand(DeleteSelectedNodes);
            DuplicateNodeCommand = new RelayCommand(p => { if (p is ScriptVisualNode n) DuplicateNode(n); });
            DisconnectNodeCommand = new RelayCommand(p => { if (p is ScriptVisualNode n) DisconnectAllWires(n); });
            SwapTrueFalseCommand = new RelayCommand(p => { if (p is ScriptVisualNode n) SwapTrueFalse(n); });
            SelectBranchCommand = new RelayCommand(p => { if (p is ScriptVisualNode n) SelectDownstream(n); });
            AddLocalVariableCommand = new GenericCommand(() => AddLocalVariable("local int NewVar;"));
            RemoveLocalVariableCommand = new RelayCommand(p => { if (p is ScriptLocalVariable v) RemoveLocalVariable(v); });
            AddSwitchCaseCommand = new RelayCommand(p => { if (p is ScriptVisualNode n) AddSwitchCase(n, "0"); });
            RemoveSwitchCaseCommand = new RelayCommand(p => { if (p is ScriptPin pin) RemoveSwitchCase(pin); });
            AddEnumValueCommand = new RelayCommand(p => { if (p is ScriptVisualNode n) AddEnumValue(n, "NewValue"); });
            RemoveEnumValueCommand = new RelayCommand(p => { if (p is ScriptEnumValueItem item) RemoveEnumValue(item); });
        }

        private void NotifyTargetModeProperties()
        {
            OnPropertyChanged(nameof(HasMultipleTargets));
            OnPropertyChanged(nameof(IsExecutableTarget));
            OnPropertyChanged(nameof(IsDefaultsTarget));
            OnPropertyChanged(nameof(IsClassDeclarationsTarget));
            OnPropertyChanged(nameof(IsStandaloneStructTarget));
            OnPropertyChanged(nameof(IsSingleDeclarationTarget));
        }

        public void LoadFromAst(ASTNode ast, string fullSource, string preferredTargetName = null)
        {
            _suppressEmit = true;
            try
            {
                _currentFullSource = fullSource ?? string.Empty;
                Targets.Clear();
                ClearGraph();

                if (ast == null)
                {
                    IsSupported = false;
                    UnsupportedMessage = "Waiting for UnrealScript to finish parsing, or script has syntax errors. Fix errors in Code view to open Node View.";
                    NotifyTargetModeProperties();
                    return;
                }

                CollectTargets(ast, _currentFullSource);

                if (Targets.Count == 0)
                {
                    IsSupported = false;
                    UnsupportedMessage = $"Unable to project {ast.GetType().Name} into Node View.";
                    NotifyTargetModeProperties();
                    return;
                }

                IsSupported = true;
                ScriptTargetItem chosen = !string.IsNullOrEmpty(preferredTargetName)
                    ? Targets.FirstOrDefault(t => string.Equals(t.DisplayName, preferredTargetName, StringComparison.Ordinal)) ?? Targets[0]
                    : Targets[0];

                _selectedTarget = chosen;
                OnPropertyChanged(nameof(SelectedTarget));
                LoadSelectedTarget();
                NotifyTargetModeProperties();
            }
            finally
            {
                _suppressEmit = false;
            }
        }

        #region Target Discovery (Functions, States, Classes, Defaults, Structs, Enums, Vars, Consts)

        private void CollectTargets(ASTNode ast, string source)
        {
            switch (ast)
            {
                case Function func:
                    AddFunctionTarget(func, prefix: null, source);
                    break;
                case State state:
                    AddStateTargets(state, source);
                    break;
                case DefaultPropertiesBlock defaults:
                    AddDefaultsTarget(defaults, displayName: defaults.IsNormalExport ? "Properties" : "DefaultProperties", source);
                    break;
                case Struct strct:
                    Targets.Add(new ScriptTargetItem(
                        ScriptTargetKind.StandaloneStruct,
                        $"Struct: {strct.Name}",
                        $"struct {strct.Name}",
                        strct,
                        0,
                        source.Length,
                        string.Empty));
                    break;
                case Enumeration en:
                    Targets.Add(new ScriptTargetItem(
                        ScriptTargetKind.StandaloneEnum,
                        $"Enum: {en.Name}",
                        $"enum {en.Name}",
                        en,
                        0,
                        source.Length,
                        string.Empty));
                    break;
                case VariableDeclaration varDecl:
                    Targets.Add(new ScriptTargetItem(
                        ScriptTargetKind.StandaloneVariable,
                        $"Variable: {varDecl.Name}",
                        $"var {varDecl.Name}",
                        varDecl,
                        0,
                        source.Length,
                        string.Empty));
                    break;
                case Const cnst:
                    Targets.Add(new ScriptTargetItem(
                        ScriptTargetKind.StandaloneConst,
                        $"Const: {cnst.Name}",
                        $"const {cnst.Name}",
                        cnst,
                        0,
                        source.Length,
                        string.Empty));
                    break;
                case Class cls:
                    AddClassTargets(cls, source);
                    break;
            }
        }

        private void AddClassTargets(Class cls, string source)
        {
            // 1. Class Declarations target (vars, consts, enums, structs)
            (int declStart, int declEnd) = LocateClassDeclarationsSpan(cls, source);
            string classHeader = cls.Parent != null
                ? $"Class {cls.Name} extends {cls.Parent.Name}"
                : $"Class {cls.Name}";
            Targets.Add(new ScriptTargetItem(
                ScriptTargetKind.ClassDeclarations,
                $"Class: {cls.Name} (Declarations)",
                classHeader,
                cls,
                declStart,
                declEnd,
                string.Empty));

            // 2. Class DefaultProperties target (updates existing block or appends a new defaultproperties block)
            if (cls.DefaultProperties != null &&
                TryLocateDefaultsBraces(source, cls.DefaultProperties.StartPos, out int defOpen, out int defClose, out string keyword))
            {
                Targets.Add(new ScriptTargetItem(
                    ScriptTargetKind.DefaultProperties,
                    "DefaultProperties",
                    keyword,
                    cls.DefaultProperties,
                    defOpen,
                    defClose + 1,
                    DetectLineIndent(source, defOpen),
                    needsDefaultsHeaderPrefix: false,
                    defaultsKeyword: keyword));
            }
            else
            {
                Targets.Add(new ScriptTargetItem(
                    ScriptTargetKind.DefaultProperties,
                    "DefaultProperties",
                    "defaultproperties",
                    cls.DefaultProperties ?? new DefaultPropertiesBlock(),
                    source.Length,
                    source.Length,
                    string.Empty,
                    needsDefaultsHeaderPrefix: true,
                    defaultsKeyword: "defaultproperties"));
            }

            // 3. Functions & States in the Class
            foreach (Function func in cls.Functions)
            {
                AddFunctionTarget(func, prefix: null, source);
            }
            foreach (State state in cls.States)
            {
                AddStateTargets(state, source);
            }
        }

        private void AddDefaultsTarget(DefaultPropertiesBlock defaults, string displayName, string source)
        {
            if (TryLocateDefaultsBraces(source, defaults.StartPos, out int openBrace, out int closeBrace, out string keyword))
            {
                Targets.Add(new ScriptTargetItem(
                    ScriptTargetKind.DefaultProperties,
                    displayName,
                    keyword,
                    defaults,
                    openBrace,
                    closeBrace + 1,
                    DetectLineIndent(source, openBrace),
                    needsDefaultsHeaderPrefix: false,
                    defaultsKeyword: keyword));
            }
            else
            {
                string kw = defaults.IsNormalExport ? "properties" : "defaultproperties";
                Targets.Add(new ScriptTargetItem(
                    ScriptTargetKind.DefaultProperties,
                    displayName,
                    kw,
                    defaults,
                    0,
                    source.Length,
                    string.Empty,
                    needsDefaultsHeaderPrefix: true,
                    defaultsKeyword: kw));
            }
        }

        private void AddFunctionTarget(Function func, string prefix, string source)
        {
            if (func?.Body == null) return;
            if (!TryLocateBodyBraces(source, func.Body.StartPos, func.StartPos, out int openBrace, out int closeBrace))
            {
                return;
            }

            string signature = SafeFormatFunctionSignature(func);
            string name = string.IsNullOrEmpty(prefix) ? $"Function: {func.Name}()" : $"{prefix} → {func.Name}()";
            string baseIndent = DetectLineIndent(source, openBrace);
            Targets.Add(new ScriptTargetItem(ScriptTargetKind.FunctionBody, name, signature, func, openBrace, closeBrace + 1, baseIndent));
        }

        private void AddStateTargets(State state, string source)
        {
            if (state == null) return;

            if (state.Body != null && TryLocateBodyBraces(source, state.Body.StartPos, state.StartPos, out int openBrace, out int closeBrace))
            {
                string baseIndent = DetectLineIndent(source, openBrace);
                Targets.Add(new ScriptTargetItem(ScriptTargetKind.StateBody, $"State: {state.Name} (Body)", $"state {state.Name}", state, openBrace, closeBrace + 1, baseIndent));
            }

            if (state.Functions != null)
            {
                foreach (Function func in state.Functions)
                {
                    AddFunctionTarget(func, prefix: $"State {state.Name}", source);
                }
            }
        }

        private static (int Start, int End) LocateClassDeclarationsSpan(Class cls, string source)
        {
            if (string.IsNullOrEmpty(source)) return (0, 0);

            // Find end of "Class ...;" header statement
            int headerEnd = FindFirstTopLevelSemicolon(source);
            int start = headerEnd >= 0 ? headerEnd + 1 : 0;

            // Earliest start position of functions, states, replication, or defaultproperties
            int end = source.Length;
            void ConsiderPos(int p)
            {
                if (p >= start && p < end) end = p;
            }

            foreach (Function f in cls.Functions) ConsiderPos(f.StartPos);
            foreach (State s in cls.States) ConsiderPos(s.StartPos);
            if (cls.ReplicationBlock != null && cls.ReplicationBlock.StartPos >= start)
            {
                int repIdx = source.LastIndexOf("replication", Math.Min(cls.ReplicationBlock.StartPos, source.Length - 1), StringComparison.OrdinalIgnoreCase);
                ConsiderPos(repIdx >= start ? repIdx : cls.ReplicationBlock.StartPos);
            }
            if (TryLocateDefaultsKeyword(source, start, out int defKwIdx, out _))
            {
                ConsiderPos(defKwIdx);
            }

            return (start, Math.Max(start, end));
        }

        private static int FindFirstTopLevelSemicolon(string source)
        {
            int depth = 0;
            for (int i = 0; i < source.Length; i++)
            {
                char c = source[i];
                if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
                {
                    while (i < source.Length && source[i] != '\n') i++;
                    continue;
                }
                if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
                {
                    int close = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = close >= 0 ? close + 1 : source.Length;
                    continue;
                }
                if (c == '(') depth++;
                else if (c == ')') depth = Math.Max(0, depth - 1);
                else if (depth == 0 && c == ';') return i;
            }
            return -1;
        }

        private static bool TryLocateDefaultsKeyword(string source, int startFrom, out int keywordIndex, out string keyword)
        {
            keywordIndex = -1;
            keyword = "defaultproperties";
            if (string.IsNullOrEmpty(source)) return false;

            string[] keywords = ["defaultproperties", "structdefaultproperties", "properties"];
            int best = int.MaxValue;
            string bestKw = null;

            foreach (string kw in keywords)
            {
                int pos = Math.Max(0, startFrom);
                while (pos < source.Length)
                {
                    int idx = source.IndexOf(kw, pos, StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) break;
                    bool leftOk = idx == 0 || !(char.IsLetterOrDigit(source[idx - 1]) || source[idx - 1] == '_');
                    int after = idx + kw.Length;
                    bool rightOk = after >= source.Length || !(char.IsLetterOrDigit(source[after]) || source[after] == '_');
                    if (leftOk && rightOk)
                    {
                        // Verify followed by '{' (ignoring whitespace)
                        int j = after;
                        while (j < source.Length && char.IsWhiteSpace(source[j])) j++;
                        if (j < source.Length && source[j] == '{')
                        {
                            if (idx < best)
                            {
                                best = idx;
                                bestKw = source.Substring(idx, kw.Length);
                            }
                            break;
                        }
                    }
                    pos = idx + kw.Length;
                }
            }

            if (best < int.MaxValue)
            {
                keywordIndex = best;
                keyword = bestKw;
                return true;
            }
            return false;
        }

        private static bool TryLocateDefaultsBraces(string source, int hintPos, out int openBrace, out int closeBrace, out string keyword)
        {
            openBrace = -1;
            closeBrace = -1;
            keyword = "defaultproperties";
            if (string.IsNullOrEmpty(source)) return false;

            if (TryLocateDefaultsKeyword(source, 0, out int kwIdx, out keyword))
            {
                if (ScriptFallbackBodyParser.TryFindBraceSpan(source, kwIdx, out openBrace, out closeBrace))
                {
                    return true;
                }
            }

            if (hintPos >= 0 && hintPos < source.Length &&
                ScriptFallbackBodyParser.TryFindBraceSpan(source, hintPos, out openBrace, out closeBrace))
            {
                return true;
            }

            return false;
        }

        private static bool TryLocateBodyBraces(string source, int bodyStartPos, int ownerStartPos, out int openBrace, out int closeBrace)
        {
            openBrace = -1;
            closeBrace = -1;
            if (string.IsNullOrEmpty(source)) return false;

            if (bodyStartPos >= 0 && bodyStartPos < source.Length)
            {
                int search = bodyStartPos;
                if (source[search] != '{')
                {
                    int backBrace = source.LastIndexOf('{', Math.Min(search, source.Length - 1));
                    if (backBrace >= Math.Max(0, ownerStartPos)) search = backBrace;
                }
                if (ScriptFallbackBodyParser.TryFindBraceSpan(source, search, out openBrace, out closeBrace))
                {
                    return true;
                }
            }

            if (ownerStartPos >= 0 && ownerStartPos < source.Length)
            {
                int semi = source.IndexOf(';', ownerStartPos);
                int brace = source.IndexOf('{', ownerStartPos);
                if (brace >= 0 && (semi < 0 || brace < semi))
                {
                    return ScriptFallbackBodyParser.TryFindBraceSpan(source, brace, out openBrace, out closeBrace);
                }
            }

            int firstBrace = source.IndexOf('{');
            return firstBrace >= 0 && ScriptFallbackBodyParser.TryFindBraceSpan(source, firstBrace, out openBrace, out closeBrace);
        }

        #endregion

        #region Load Target Into Visual Nodes

        private void LoadSelectedTarget()
        {
            bool prevSuppress = _suppressEmit;
            _suppressEmit = true;
            try
            {
                ClearGraph();
                if (_selectedTarget == null) return;

                switch (_selectedTarget.Kind)
                {
                    case ScriptTargetKind.FunctionBody:
                    case ScriptTargetKind.StateBody:
                        LoadExecutableTarget();
                        break;
                    case ScriptTargetKind.DefaultProperties:
                        LoadDefaultsTarget();
                        break;
                    case ScriptTargetKind.ClassDeclarations:
                        LoadClassDeclarationsTarget();
                        break;
                    case ScriptTargetKind.StandaloneStruct:
                        LoadStandaloneStructTarget();
                        break;
                    case ScriptTargetKind.StandaloneEnum:
                        LoadStandaloneEnumTarget();
                        break;
                    case ScriptTargetKind.StandaloneVariable:
                        LoadStandaloneVariableTarget();
                        break;
                    case ScriptTargetKind.StandaloneConst:
                        LoadStandaloneConstTarget();
                        break;
                }

                RebuildConnectionsAndReachability();
                ComputeAutoLayout();
                GeneratedCodePreview = EmitSelectedTargetCode();
            }
            finally
            {
                _suppressEmit = prevSuppress;
            }
        }

        private void LoadExecutableTarget()
        {
            EntryNode = CreateAndTrackNode(ScriptNodeKind.Entry);
            EntryNode.HeaderTitle = _selectedTarget.Kind == ScriptTargetKind.FunctionBody ? "FUNCTION ENTRY" : "STATE ENTRY";
            EntryNode.PrimaryText = _selectedTarget.HeaderSignature;
            EntryNode.ShowLocalsEditor = _selectedTarget.Kind == ScriptTargetKind.FunctionBody;

            CodeBody body = _selectedTarget.CodeBody;
            bool hasRichStatements = body?.Statements is { Count: > 0 };

            if (hasRichStatements)
            {
                if (_selectedTarget.FunctionAst?.Locals != null)
                {
                    foreach (VariableDeclaration local in _selectedTarget.FunctionAst.Locals)
                    {
                        string decl = $"local {SafeFormatNode(local)};".Replace(";;", ";");
                        AddLocalVariableInternal(decl);
                    }
                }
                EntryNode.PrimaryOutPin.Target = ProjectAstStatements(body.Statements, continuation: null);
            }
            else
            {
                string innerText = GetSelectedTargetInnerBraceText();
                (List<string> locals, List<ScriptFallbackBodyParser.ParsedStmt> parsedStmts) =
                    ScriptFallbackBodyParser.ParseBody(innerText);

                foreach (string loc in locals)
                {
                    AddLocalVariableInternal(loc.EndsWith(';') ? loc : $"{loc};");
                }
                EntryNode.PrimaryOutPin.Target = ProjectFallbackStatements(parsedStmts, continuation: null);
            }
        }

        private void LoadDefaultsTarget()
        {
            EntryNode = CreateAndTrackNode(ScriptNodeKind.Entry);
            EntryNode.HeaderTitle = _selectedTarget.DefaultsKeyword.ToUpperInvariant();
            EntryNode.PrimaryText = _selectedTarget.DefaultsKeyword;
            EntryNode.ShowLocalsEditor = false;

            DefaultPropertiesBlock defaults = _selectedTarget.DefaultsAst;
            if (defaults?.Statements is { Count: > 0 })
            {
                EntryNode.PrimaryOutPin.Target = ProjectDefaultsStatements(defaults.Statements, continuation: null);
            }
            else if (!_selectedTarget.NeedsDefaultsHeaderPrefix)
            {
                string innerText = GetSelectedTargetInnerBraceText();
                List<ScriptFallbackBodyParser.ParsedStmt> parsed = ScriptFallbackBodyParser.ParseDefaultsBody(innerText);
                EntryNode.PrimaryOutPin.Target = ProjectFallbackDefaults(parsed, continuation: null);
            }
        }

        private void LoadClassDeclarationsTarget()
        {
            Class cls = _selectedTarget.ClassAst;
            EntryNode = CreateAndTrackNode(ScriptNodeKind.Entry);
            EntryNode.HeaderTitle = "CLASS DECLARATIONS";
            EntryNode.PrimaryText = _selectedTarget.HeaderSignature;
            EntryNode.ShowLocalsEditor = false;

            var declNodes = new List<ScriptVisualNode>();

            // TypeDeclarations contains Const, Enumeration, and Struct declarations
            if (cls.TypeDeclarations != null)
            {
                foreach (VariableType typeDecl in cls.TypeDeclarations)
                {
                    switch (typeDecl)
                    {
                        case Const cnst:
                            declNodes.Add(BuildConstNode(cnst, isStandalone: false));
                            break;
                        case Enumeration en:
                            declNodes.Add(BuildEnumNode(en, isStandalone: false));
                            break;
                        case Struct st:
                            declNodes.Add(BuildStructNode(st, isStandalone: false));
                            break;
                    }
                }
            }

            // VariableDeclarations contains class `var` properties
            if (cls.VariableDeclarations != null)
            {
                foreach (VariableDeclaration varDecl in cls.VariableDeclarations)
                {
                    if (varDecl.IsSynthetic) continue;
                    declNodes.Add(BuildVarDeclNode(varDecl, isStandalone: false));
                }
            }

            // Chain sequentially from Entry -> Decl 1 -> Decl 2 -> ...
            ScriptVisualNode prev = EntryNode;
            foreach (ScriptVisualNode node in declNodes)
            {
                ScriptPin outPin = prev.IsStructDecl
                    ? prev.FindOutputPin(ScriptPinKind.NextOut)
                    : prev.PrimaryOutPin;
                if (outPin != null)
                {
                    outPin.Target = node;
                }
                prev = node;
            }
        }

        private void LoadStandaloneStructTarget()
        {
            EntryNode = BuildStructNode(_selectedTarget.StructAst, isStandalone: true);
        }

        private void LoadStandaloneEnumTarget()
        {
            EntryNode = BuildEnumNode(_selectedTarget.EnumAst, isStandalone: true);
        }

        private void LoadStandaloneVariableTarget()
        {
            EntryNode = BuildVarDeclNode(_selectedTarget.VarAst, isStandalone: true);
        }

        private void LoadStandaloneConstTarget()
        {
            EntryNode = BuildConstNode(_selectedTarget.ConstAst, isStandalone: true);
        }

        private ScriptVisualNode BuildVarDeclNode(VariableDeclaration varDecl, bool isStandalone)
        {
            var node = CreateAndTrackNode(ScriptNodeKind.VarDecl, isStandalone);
            SplitVariableDeclaration(varDecl, out string specifiers, out string typeName, out string varName);
            node.SecondaryText = specifiers;
            node.TertiaryText = typeName;
            node.PrimaryText = varName;
            return node;
        }

        private ScriptVisualNode BuildConstNode(Const cnst, bool isStandalone)
        {
            var node = CreateAndTrackNode(ScriptNodeKind.ConstDecl, isStandalone);
            node.PrimaryText = cnst.Name ?? "MY_CONST";
            node.SecondaryText = cnst.Value ?? "0";
            return node;
        }

        private ScriptVisualNode BuildEnumNode(Enumeration en, bool isStandalone)
        {
            var node = CreateAndTrackNode(ScriptNodeKind.EnumDecl, isStandalone);
            node.PrimaryText = en.Name ?? "EMyEnum";
            if (en.Values != null)
            {
                foreach (EnumValue val in en.Values)
                {
                    AddEnumValueInternal(node, val.Name);
                }
            }
            return node;
        }

        private ScriptVisualNode BuildStructNode(Struct st, bool isStandalone)
        {
            var node = CreateAndTrackNode(ScriptNodeKind.StructDecl, isStandalone);
            node.PrimaryText = st.Name ?? "FMyStruct";
            node.SecondaryText = FormatStructSpecifiers(st);
            node.TertiaryText = st.Parent?.Name ?? string.Empty;

            // Chain member variables on Members pin
            if (st.VariableDeclarations is { Count: > 0 })
            {
                ScriptVisualNode firstMember = null;
                ScriptVisualNode prevMember = null;
                foreach (VariableDeclaration member in st.VariableDeclarations)
                {
                    if (member.IsSynthetic) continue;
                    ScriptVisualNode mNode = BuildVarDeclNode(member, isStandalone: false);
                    firstMember ??= mNode;
                    if (prevMember != null) prevMember.PrimaryOutPin.Target = mNode;
                    prevMember = mNode;
                }
                node.FindOutputPin(ScriptPinKind.StructMembersOut).Target = firstMember;
            }

            // Chain structdefaultproperties on Defaults pin
            if (st.DefaultProperties?.Statements is { Count: > 0 })
            {
                node.FindOutputPin(ScriptPinKind.StructDefaultsOut).Target =
                    ProjectDefaultsStatements(st.DefaultProperties.Statements, continuation: null);
            }

            return node;
        }

        private string GetSelectedTargetInnerBraceText()
        {
            if (_selectedTarget == null ||
                _selectedTarget.ReplaceStartIndex < 0 ||
                _selectedTarget.ReplaceEndIndex <= _selectedTarget.ReplaceStartIndex + 1 ||
                _selectedTarget.ReplaceEndIndex > _currentFullSource.Length)
            {
                return string.Empty;
            }

            return _currentFullSource.Substring(
                _selectedTarget.ReplaceStartIndex + 1,
                _selectedTarget.ReplaceEndIndex - _selectedTarget.ReplaceStartIndex - 2);
        }

        #endregion

        #region Project Defaults & Statements

        private ScriptVisualNode ProjectDefaultsStatements(IReadOnlyList<Statement> stmts, ScriptVisualNode continuation)
        {
            if (stmts == null || stmts.Count == 0) return continuation;
            ScriptVisualNode next = continuation;
            for (int i = stmts.Count - 1; i >= 0; i--)
            {
                next = ProjectDefaultsStatement(stmts[i], next);
            }
            return next;
        }

        private ScriptVisualNode ProjectDefaultsStatement(Statement stmt, ScriptVisualNode next)
        {
            switch (stmt)
            {
                case Subobject sub:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Subobject);
                    node.PrimaryText = sub.NameDeclaration ?? "Subobject0";
                    node.SecondaryText = sub.Class?.Name ?? "Object";
                    node.IsTemplate = sub.IsTemplate;
                    node.FindOutputPin(ScriptPinKind.SubobjectPropsOut).Target = ProjectDefaultsStatements(sub.Statements, null);
                    node.FindOutputPin(ScriptPinKind.NextOut).Target = next;
                    return node;
                }
                case AssignStatement assign:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.PropertyAssign);
                    node.PrimaryText = SafeFormatNode(assign.Target);
                    node.SecondaryText = SafeFormatNode(assign.Value);
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                case CommentStatement comment:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Comment);
                    node.PrimaryText = string.Join(Environment.NewLine, comment.CommentLines);
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                default:
                {
                    string raw = SafeFormatNode(stmt);
                    var node = CreateAndTrackNode(ScriptNodeKind.PropertyAssign);
                    int eq = raw.IndexOf('=');
                    if (eq > 0)
                    {
                        node.PrimaryText = raw[..eq].Trim();
                        node.SecondaryText = raw[(eq + 1)..].Trim().TrimEnd(';');
                    }
                    else
                    {
                        node.PrimaryText = raw;
                        node.SecondaryText = string.Empty;
                    }
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
            }
        }

        private ScriptVisualNode ProjectFallbackDefaults(IReadOnlyList<ScriptFallbackBodyParser.ParsedStmt> stmts, ScriptVisualNode continuation)
        {
            if (stmts == null || stmts.Count == 0) return continuation;
            ScriptVisualNode next = continuation;
            for (int i = stmts.Count - 1; i >= 0; i--)
            {
                switch (stmts[i])
                {
                    case ScriptFallbackBodyParser.ParsedSubobject sub:
                    {
                        var node = CreateAndTrackNode(ScriptNodeKind.Subobject);
                        node.PrimaryText = sub.ObjectName;
                        node.SecondaryText = sub.ClassName;
                        node.IsTemplate = sub.IsTemplate;
                        node.FindOutputPin(ScriptPinKind.SubobjectPropsOut).Target = ProjectFallbackDefaults(sub.Body, null);
                        node.FindOutputPin(ScriptPinKind.NextOut).Target = next;
                        next = node;
                        break;
                    }
                    case ScriptFallbackBodyParser.ParsedProperty prop:
                    {
                        var node = CreateAndTrackNode(ScriptNodeKind.PropertyAssign);
                        node.PrimaryText = prop.Name;
                        node.SecondaryText = prop.Value;
                        node.PrimaryOutPin.Target = next;
                        next = node;
                        break;
                    }
                    case ScriptFallbackBodyParser.ParsedComment cm:
                    {
                        var node = CreateAndTrackNode(ScriptNodeKind.Comment);
                        node.PrimaryText = cm.Text;
                        node.PrimaryOutPin.Target = next;
                        next = node;
                        break;
                    }
                }
            }
            return next;
        }

        private ScriptVisualNode ProjectAstStatements(IReadOnlyList<Statement> statements, ScriptVisualNode continuation)
        {
            if (statements == null || statements.Count == 0) return continuation;
            ScriptVisualNode next = continuation;
            for (int i = statements.Count - 1; i >= 0; i--)
            {
                next = ProjectAstStatement(statements[i], next);
            }
            return next;
        }

        private ScriptVisualNode ProjectAstStatement(Statement stmt, ScriptVisualNode next)
        {
            if (stmt == null) return next;

            switch (stmt)
            {
                case VariableDeclaration localDecl:
                    AddLocalVariableInternal($"local {SafeFormatNode(localDecl)};".Replace(";;", ";"));
                    return next;
                case CodeBody nestedBody:
                    return ProjectAstStatements(nestedBody.Statements, next);
                case AssignStatement assign:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.SetVariable);
                    node.PrimaryText = SafeFormatNode(assign.Target);
                    node.SecondaryText = SafeFormatNode(assign.Value);
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                case ExpressionOnlyStatement exprStmt:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Call);
                    node.PrimaryText = SafeFormatNode(exprStmt.Value);
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                case IfStatement ifStmt:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Branch);
                    node.PrimaryText = SafeFormatNode(ifStmt.Condition);
                    node.FindOutputPin(ScriptPinKind.TrueOut).Target = ProjectAstStatements(ifStmt.Then?.Statements, next);
                    node.FindOutputPin(ScriptPinKind.FalseOut).Target = ifStmt.Else != null
                        ? ProjectAstStatements(ifStmt.Else.Statements, next)
                        : next;
                    return node;
                }
                case ForLoop forLoop:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.ForLoop);
                    node.SecondaryText = forLoop.Init != null ? TrimTrailingSemicolon(SafeFormatNode(forLoop.Init)) : string.Empty;
                    node.PrimaryText = forLoop.Condition != null ? SafeFormatNode(forLoop.Condition) : string.Empty;
                    node.TertiaryText = forLoop.Update != null ? TrimTrailingSemicolon(SafeFormatNode(forLoop.Update)) : string.Empty;
                    node.FindOutputPin(ScriptPinKind.LoopBodyOut).Target = ProjectAstStatements(forLoop.Body?.Statements, null);
                    node.FindOutputPin(ScriptPinKind.LoopCompletedOut).Target = next;
                    return node;
                }
                case WhileLoop whileLoop:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.WhileLoop);
                    node.PrimaryText = SafeFormatNode(whileLoop.Condition);
                    node.FindOutputPin(ScriptPinKind.LoopBodyOut).Target = ProjectAstStatements(whileLoop.Body?.Statements, null);
                    node.FindOutputPin(ScriptPinKind.LoopCompletedOut).Target = next;
                    return node;
                }
                case ForEachLoop forEach:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.ForEachLoop);
                    node.PrimaryText = SafeFormatNode(forEach.IteratorCall);
                    node.FindOutputPin(ScriptPinKind.LoopBodyOut).Target = ProjectAstStatements(forEach.Body?.Statements, null);
                    node.FindOutputPin(ScriptPinKind.LoopCompletedOut).Target = next;
                    return node;
                }
                case DoUntilLoop doUntil:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.DoUntilLoop);
                    node.PrimaryText = SafeFormatNode(doUntil.Condition);
                    node.FindOutputPin(ScriptPinKind.LoopBodyOut).Target = ProjectAstStatements(doUntil.Body?.Statements, null);
                    node.FindOutputPin(ScriptPinKind.LoopCompletedOut).Target = next;
                    return node;
                }
                case SwitchStatement sw:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Switch);
                    node.PrimaryText = SafeFormatNode(sw.Expression);
                    node.FindOutputPin(ScriptPinKind.SwitchAfterOut).Target = next;
                    ProjectAstSwitchBody(node, sw.Body?.Statements);
                    return node;
                }
                case ReturnStatement ret:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Return);
                    node.PrimaryText = ret.Value != null ? SafeFormatNode(ret.Value) : string.Empty;
                    return node;
                }
                case BreakStatement:
                    return CreateAndTrackNode(ScriptNodeKind.Break);
                case ContinueStatement:
                    return CreateAndTrackNode(ScriptNodeKind.Continue);
                case StopStatement:
                    return CreateAndTrackNode(ScriptNodeKind.Stop);
                case StateGoto gotoStmt:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Goto);
                    node.PrimaryText = SafeFormatNode(gotoStmt.LabelExpression);
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                case Label label:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Label);
                    node.PrimaryText = label.Name ?? "Begin";
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                case AssertStatement assertStmt:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Assert);
                    node.PrimaryText = SafeFormatNode(assertStmt.Condition);
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                case CommentStatement comment:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Comment);
                    node.PrimaryText = string.Join(Environment.NewLine, comment.CommentLines);
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                default:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.RawStatement);
                    node.PrimaryText = SafeFormatNode(stmt);
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
            }
        }

        private void ProjectAstSwitchBody(ScriptVisualNode switchNode, List<Statement> bodyStmts)
        {
            if (bodyStmts == null || bodyStmts.Count == 0) return;
            ScriptPin currentPin = null;
            var currentStmts = new List<Statement>();

            void Flush()
            {
                if (currentPin != null && currentStmts.Count > 0)
                {
                    currentPin.Target = ProjectAstStatements(currentStmts, null);
                }
                currentStmts.Clear();
            }

            foreach (Statement s in bodyStmts)
            {
                if (s is CaseStatement cs)
                {
                    Flush();
                    currentPin = switchNode.AddSwitchCasePin(SafeFormatNode(cs.Value));
                    SubscribeObject(currentPin);
                }
                else if (s is DefaultCaseStatement)
                {
                    Flush();
                    currentPin = switchNode.FindOutputPin(ScriptPinKind.SwitchDefaultOut);
                }
                else
                {
                    currentPin ??= switchNode.FindOutputPin(ScriptPinKind.SwitchDefaultOut);
                    currentStmts.Add(s);
                }
            }
            Flush();
        }

        private ScriptVisualNode ProjectFallbackStatements(IReadOnlyList<ScriptFallbackBodyParser.ParsedStmt> stmts, ScriptVisualNode continuation)
        {
            if (stmts == null || stmts.Count == 0) return continuation;
            ScriptVisualNode next = continuation;
            for (int i = stmts.Count - 1; i >= 0; i--)
            {
                next = ProjectFallbackStatement(stmts[i], next);
            }
            return next;
        }

        private ScriptVisualNode ProjectFallbackStatement(ScriptFallbackBodyParser.ParsedStmt stmt, ScriptVisualNode next)
        {
            switch (stmt)
            {
                case ScriptFallbackBodyParser.ParsedAssign assign:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.SetVariable);
                    node.PrimaryText = assign.Target;
                    node.SecondaryText = assign.Value;
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                case ScriptFallbackBodyParser.ParsedCall call:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Call);
                    node.PrimaryText = call.Expression;
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                case ScriptFallbackBodyParser.ParsedIf ifS:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Branch);
                    node.PrimaryText = ifS.Condition;
                    node.FindOutputPin(ScriptPinKind.TrueOut).Target = ProjectFallbackStatements(ifS.ThenBranch, next);
                    node.FindOutputPin(ScriptPinKind.FalseOut).Target = ifS.ElseBranch != null
                        ? ProjectFallbackStatements(ifS.ElseBranch, next)
                        : next;
                    return node;
                }
                case ScriptFallbackBodyParser.ParsedFor f:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.ForLoop);
                    node.SecondaryText = f.Init;
                    node.PrimaryText = f.Condition;
                    node.TertiaryText = f.Update;
                    node.FindOutputPin(ScriptPinKind.LoopBodyOut).Target = ProjectFallbackStatements(f.Body, null);
                    node.FindOutputPin(ScriptPinKind.LoopCompletedOut).Target = next;
                    return node;
                }
                case ScriptFallbackBodyParser.ParsedWhile w:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.WhileLoop);
                    node.PrimaryText = w.Condition;
                    node.FindOutputPin(ScriptPinKind.LoopBodyOut).Target = ProjectFallbackStatements(w.Body, null);
                    node.FindOutputPin(ScriptPinKind.LoopCompletedOut).Target = next;
                    return node;
                }
                case ScriptFallbackBodyParser.ParsedForEach fe:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.ForEachLoop);
                    node.PrimaryText = fe.Iterator;
                    node.FindOutputPin(ScriptPinKind.LoopBodyOut).Target = ProjectFallbackStatements(fe.Body, null);
                    node.FindOutputPin(ScriptPinKind.LoopCompletedOut).Target = next;
                    return node;
                }
                case ScriptFallbackBodyParser.ParsedDoUntil du:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.DoUntilLoop);
                    node.PrimaryText = du.Condition;
                    node.FindOutputPin(ScriptPinKind.LoopBodyOut).Target = ProjectFallbackStatements(du.Body, null);
                    node.FindOutputPin(ScriptPinKind.LoopCompletedOut).Target = next;
                    return node;
                }
                case ScriptFallbackBodyParser.ParsedSwitch sw:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Switch);
                    node.PrimaryText = sw.Expression;
                    node.FindOutputPin(ScriptPinKind.SwitchAfterOut).Target = next;
                    foreach (ScriptFallbackBodyParser.ParsedSwitchCase c in sw.Cases)
                    {
                        ScriptPin pin = c.IsDefault
                            ? node.FindOutputPin(ScriptPinKind.SwitchDefaultOut)
                            : node.AddSwitchCasePin(c.Value);
                        SubscribeObject(pin);
                        pin.Target = ProjectFallbackStatements(c.Body, null);
                    }
                    return node;
                }
                case ScriptFallbackBodyParser.ParsedReturn r:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Return);
                    node.PrimaryText = r.Value;
                    return node;
                }
                case ScriptFallbackBodyParser.ParsedBreak:
                    return CreateAndTrackNode(ScriptNodeKind.Break);
                case ScriptFallbackBodyParser.ParsedContinue:
                    return CreateAndTrackNode(ScriptNodeKind.Continue);
                case ScriptFallbackBodyParser.ParsedStop:
                    return CreateAndTrackNode(ScriptNodeKind.Stop);
                case ScriptFallbackBodyParser.ParsedGoto g:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Goto);
                    node.PrimaryText = g.Target;
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                case ScriptFallbackBodyParser.ParsedLabel l:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Label);
                    node.PrimaryText = l.Name;
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                case ScriptFallbackBodyParser.ParsedAssert a:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Assert);
                    node.PrimaryText = a.Condition;
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                case ScriptFallbackBodyParser.ParsedComment cm:
                {
                    var node = CreateAndTrackNode(ScriptNodeKind.Comment);
                    node.PrimaryText = cm.Text;
                    node.PrimaryOutPin.Target = next;
                    return node;
                }
                default:
                    return next;
            }
        }

        #endregion

        #region Flow Graph -> UnrealScript Code Generation (Executable + Defaults + Declarations)

        public string EmitBodyCode(string baseIndent = "") => EmitExecutableBodyCode(baseIndent);

        public string EmitSelectedTargetCode()
        {
            if (_selectedTarget == null || EntryNode == null) return string.Empty;

            string baseIndent = _selectedTarget.BaseIndent ?? string.Empty;
            return _selectedTarget.Kind switch
            {
                ScriptTargetKind.FunctionBody or ScriptTargetKind.StateBody => EmitExecutableBodyCode(baseIndent),
                ScriptTargetKind.DefaultProperties => EmitDefaultsTargetCode(baseIndent),
                ScriptTargetKind.ClassDeclarations => EmitClassDeclarationsCode(),
                ScriptTargetKind.StandaloneStruct => EmitStructDeclaration(EntryNode, string.Empty).TrimEnd(),
                ScriptTargetKind.StandaloneEnum => EmitEnumDeclaration(EntryNode, string.Empty).TrimEnd(),
                ScriptTargetKind.StandaloneVariable => EmitVarDeclaration(EntryNode, string.Empty).TrimEnd(),
                ScriptTargetKind.StandaloneConst => EmitConstDeclaration(EntryNode, string.Empty).TrimEnd(),
                _ => string.Empty
            };
        }

        private string EmitDefaultsTargetCode(string baseIndent)
        {
            var sb = new StringBuilder();
            if (_selectedTarget.NeedsDefaultsHeaderPrefix)
            {
                sb.AppendLine();
                sb.AppendLine();
                sb.Append(baseIndent).AppendLine(_selectedTarget.DefaultsKeyword);
            }

            sb.Append(baseIndent).AppendLine("{");
            EmitDefaultsSequence(sb, EntryNode.PrimaryOutPin?.Target, baseIndent + "    ", depth: 0);
            sb.Append(baseIndent).Append('}');
            return sb.ToString();
        }

        private void EmitDefaultsSequence(StringBuilder sb, ScriptVisualNode current, string indent, int depth)
        {
            if (depth > 32) return;
            var visited = new HashSet<ScriptVisualNode>();
            while (current != null && visited.Add(current))
            {
                switch (current.Kind)
                {
                    case ScriptNodeKind.PropertyAssign:
                    {
                        string propName = string.IsNullOrWhiteSpace(current.PrimaryText) ? "PropertyName" : current.PrimaryText.Trim();
                        string propVal = (current.SecondaryText ?? string.Empty).Trim();
                        sb.Append(indent).Append(propName).Append(" = ").AppendLine(propVal);
                        current = current.PrimaryOutPin?.Target;
                        break;
                    }
                    case ScriptNodeKind.Subobject:
                    {
                        string kw = current.IsTemplate ? "Template" : "Object";
                        string clsName = string.IsNullOrWhiteSpace(current.SecondaryText) ? "Object" : current.SecondaryText.Trim();
                        string objName = string.IsNullOrWhiteSpace(current.PrimaryText) ? "Subobject0" : current.PrimaryText.Trim();
                        sb.Append(indent).AppendLine($"Begin {kw} Class={clsName} Name={objName}");
                        EmitDefaultsSequence(sb, current.FindOutputPin(ScriptPinKind.SubobjectPropsOut)?.Target, indent + "    ", depth + 1);
                        sb.Append(indent).AppendLine($"End {kw}");
                        current = current.FindOutputPin(ScriptPinKind.NextOut)?.Target;
                        break;
                    }
                    case ScriptNodeKind.Comment:
                    {
                        foreach (string line in (current.PrimaryText ?? string.Empty).Replace("\r\n", "\n").Split('\n'))
                        {
                            sb.Append(indent).Append("// ").AppendLine(line);
                        }
                        current = current.PrimaryOutPin?.Target;
                        break;
                    }
                    default:
                        current = current.PrimaryOutPin?.Target;
                        break;
                }
            }
        }

        private string EmitClassDeclarationsCode()
        {
            var sb = new StringBuilder();
            var visited = new HashSet<ScriptVisualNode>();
            ScriptVisualNode current = EntryNode?.PrimaryOutPin?.Target;

            while (current != null && visited.Add(current))
            {
                switch (current.Kind)
                {
                    case ScriptNodeKind.ConstDecl:
                        sb.Append(EmitConstDeclaration(current, string.Empty));
                        current = current.PrimaryOutPin?.Target;
                        break;
                    case ScriptNodeKind.EnumDecl:
                        sb.Append(EmitEnumDeclaration(current, string.Empty));
                        current = current.PrimaryOutPin?.Target;
                        break;
                    case ScriptNodeKind.StructDecl:
                        sb.Append(EmitStructDeclaration(current, string.Empty));
                        current = current.FindOutputPin(ScriptPinKind.NextOut)?.Target;
                        break;
                    case ScriptNodeKind.VarDecl:
                        sb.Append(EmitVarDeclaration(current, string.Empty));
                        current = current.PrimaryOutPin?.Target;
                        break;
                    case ScriptNodeKind.Comment:
                        foreach (string line in (current.PrimaryText ?? string.Empty).Replace("\r\n", "\n").Split('\n'))
                        {
                            sb.Append("// ").AppendLine(line);
                        }
                        current = current.PrimaryOutPin?.Target;
                        break;
                    default:
                        current = current.PrimaryOutPin?.Target;
                        break;
                }
            }

            string inner = sb.ToString().TrimEnd();
            if (string.IsNullOrEmpty(inner))
            {
                return Environment.NewLine + Environment.NewLine;
            }
            return Environment.NewLine + Environment.NewLine + inner + Environment.NewLine + Environment.NewLine;
        }

        private static string EmitVarDeclaration(ScriptVisualNode node, string indent)
        {
            string spec = string.IsNullOrWhiteSpace(node.SecondaryText) ? "var" : node.SecondaryText.Trim();
            if (!spec.StartsWith("var", StringComparison.OrdinalIgnoreCase))
            {
                spec = "var " + spec;
            }
            string type = string.IsNullOrWhiteSpace(node.TertiaryText) ? "int" : node.TertiaryText.Trim();
            string name = string.IsNullOrWhiteSpace(node.PrimaryText) ? "NewVar" : TrimTrailingSemicolon(node.PrimaryText.Trim());
            return $"{indent}{spec} {type} {name};{Environment.NewLine}";
        }

        private static string EmitConstDeclaration(ScriptVisualNode node, string indent)
        {
            string name = string.IsNullOrWhiteSpace(node.PrimaryText) ? "MY_CONST" : node.PrimaryText.Trim();
            string val = string.IsNullOrWhiteSpace(node.SecondaryText) ? "0" : TrimTrailingSemicolon(node.SecondaryText.Trim());
            return $"{indent}const {name} = {val};{Environment.NewLine}";
        }

        private static string EmitEnumDeclaration(ScriptVisualNode node, string indent)
        {
            var sb = new StringBuilder();
            string name = string.IsNullOrWhiteSpace(node.PrimaryText) ? "EMyEnum" : node.PrimaryText.Trim();
            sb.Append(indent).Append("enum ").AppendLine(name);
            sb.Append(indent).AppendLine("{");
            foreach (ScriptEnumValueItem val in node.EnumValues)
            {
                string item = (val.Name ?? string.Empty).Trim().TrimEnd(',');
                if (!string.IsNullOrEmpty(item))
                {
                    sb.Append(indent).Append("    ").Append(item).AppendLine(",");
                }
            }
            sb.Append(indent).AppendLine("};");
            return sb.ToString();
        }

        private string EmitStructDeclaration(ScriptVisualNode node, string indent)
        {
            var sb = new StringBuilder();
            string spec = (node.SecondaryText ?? string.Empty).Trim();
            string name = string.IsNullOrWhiteSpace(node.PrimaryText) ? "FMyStruct" : node.PrimaryText.Trim();
            string parent = (node.TertiaryText ?? string.Empty).Trim();

            sb.Append(indent).Append("struct ");
            if (!string.IsNullOrEmpty(spec)) sb.Append(spec).Append(' ');
            sb.Append(name);
            if (!string.IsNullOrEmpty(parent)) sb.Append(" extends ").Append(parent);
            sb.AppendLine();
            sb.Append(indent).AppendLine("{");

            // Emit member variables
            var visited = new HashSet<ScriptVisualNode>();
            ScriptVisualNode member = node.FindOutputPin(ScriptPinKind.StructMembersOut)?.Target;
            while (member != null && visited.Add(member))
            {
                if (member.IsVarDecl)
                {
                    sb.Append(EmitVarDeclaration(member, indent + "    "));
                }
                else if (member.IsComment)
                {
                    sb.Append(indent).Append("    // ").AppendLine(member.PrimaryText);
                }
                member = member.PrimaryOutPin?.Target;
            }

            // Emit structdefaultproperties if any defaults are wired
            ScriptVisualNode defStart = node.FindOutputPin(ScriptPinKind.StructDefaultsOut)?.Target;
            if (defStart != null)
            {
                sb.AppendLine();
                sb.Append(indent).AppendLine("    structdefaultproperties");
                sb.Append(indent).AppendLine("    {");
                EmitDefaultsSequence(sb, defStart, indent + "        ", depth: 0);
                sb.Append(indent).AppendLine("    }");
            }

            sb.Append(indent).AppendLine("};");
            return sb.ToString();
        }

        private string EmitExecutableBodyCode(string baseIndent)
        {
            var sb = new StringBuilder();
            string innerIndent = baseIndent + "    ";
            sb.AppendLine("{");

            if (EntryNode != null)
            {
                foreach (ScriptLocalVariable local in EntryNode.Locals)
                {
                    string decl = (local.Declaration ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(decl)) continue;
                    if (!decl.StartsWith("local ", StringComparison.OrdinalIgnoreCase)) decl = "local " + decl;
                    if (!decl.EndsWith(';')) decl += ";";
                    sb.Append(innerIndent).AppendLine(decl);
                }

                ScriptVisualNode first = EntryNode.PrimaryOutPin?.Target;
                if (first != null)
                {
                    EmitSequence(sb, first, stopNode: null, indent: innerIndent, depth: 0);
                }
            }

            sb.Append(baseIndent).Append('}');
            return sb.ToString();
        }

        private void EmitSequence(StringBuilder sb, ScriptVisualNode current, ScriptVisualNode stopNode, string indent, int depth)
        {
            if (depth > 64) return;
            var localVisited = new HashSet<ScriptVisualNode>();

            while (current != null && current != stopNode && localVisited.Add(current))
            {
                switch (current.Kind)
                {
                    case ScriptNodeKind.SetVariable:
                    {
                        string lhs = string.IsNullOrWhiteSpace(current.PrimaryText) ? "VarName" : current.PrimaryText.Trim();
                        string rhs = string.IsNullOrWhiteSpace(current.SecondaryText) ? "0" : current.SecondaryText.Trim();
                        sb.Append(indent).Append(lhs).Append(" = ").Append(rhs).AppendLine(";");
                        current = current.PrimaryOutPin?.Target;
                        break;
                    }
                    case ScriptNodeKind.Call:
                    {
                        string expr = string.IsNullOrWhiteSpace(current.PrimaryText) ? "/* action */" : TrimTrailingSemicolon(current.PrimaryText.Trim());
                        sb.Append(indent).Append(expr).AppendLine(expr.StartsWith("/*", StringComparison.Ordinal) ? string.Empty : ";");
                        current = current.PrimaryOutPin?.Target;
                        break;
                    }
                    case ScriptNodeKind.Return:
                    {
                        string val = (current.PrimaryText ?? string.Empty).Trim();
                        sb.Append(indent).Append(string.IsNullOrEmpty(val) ? "return;" : $"return {TrimTrailingSemicolon(val)};").AppendLine();
                        return;
                    }
                    case ScriptNodeKind.Break:
                        sb.Append(indent).AppendLine("break;");
                        return;
                    case ScriptNodeKind.Continue:
                        sb.Append(indent).AppendLine("continue;");
                        return;
                    case ScriptNodeKind.Stop:
                        sb.Append(indent).AppendLine("stop;");
                        return;
                    case ScriptNodeKind.Label:
                    {
                        string labelIndent = indent.Length >= 4 ? indent[..^4] : indent;
                        string name = string.IsNullOrWhiteSpace(current.PrimaryText) ? "Begin" : current.PrimaryText.Trim().TrimEnd(':');
                        sb.Append(labelIndent).Append(name).AppendLine(":");
                        current = current.PrimaryOutPin?.Target;
                        break;
                    }
                    case ScriptNodeKind.Goto:
                    {
                        string target = string.IsNullOrWhiteSpace(current.PrimaryText) ? "'Begin'" : TrimTrailingSemicolon(current.PrimaryText.Trim());
                        sb.Append(indent).Append("goto ").Append(target).AppendLine(";");
                        current = current.PrimaryOutPin?.Target;
                        break;
                    }
                    case ScriptNodeKind.Assert:
                    {
                        string cond = string.IsNullOrWhiteSpace(current.PrimaryText) ? "true" : current.PrimaryText.Trim();
                        sb.Append(indent).Append("assert(").Append(cond).AppendLine(");");
                        current = current.PrimaryOutPin?.Target;
                        break;
                    }
                    case ScriptNodeKind.Comment:
                    {
                        foreach (string line in (current.PrimaryText ?? string.Empty).Replace("\r\n", "\n").Split('\n'))
                        {
                            sb.Append(indent).Append("// ").AppendLine(line);
                        }
                        current = current.PrimaryOutPin?.Target;
                        break;
                    }
                    case ScriptNodeKind.RawStatement:
                    {
                        string raw = (current.PrimaryText ?? string.Empty).Trim();
                        if (!string.IsNullOrEmpty(raw)) sb.Append(indent).AppendLine(raw);
                        current = current.PrimaryOutPin?.Target;
                        break;
                    }
                    case ScriptNodeKind.Branch:
                    {
                        ScriptVisualNode trueTarget = current.FindOutputPin(ScriptPinKind.TrueOut)?.Target;
                        ScriptVisualNode falseTarget = current.FindOutputPin(ScriptPinKind.FalseOut)?.Target;
                        string cond = string.IsNullOrWhiteSpace(current.PrimaryText) ? "true" : current.PrimaryText.Trim();

                        ScriptVisualNode merge = FindMergeNode(trueTarget, falseTarget, stopNode);
                        if (merge == stopNode && trueTarget != null && falseTarget != null && falseTarget != stopNode && BranchAlwaysTerminates(trueTarget, stopNode))
                        {
                            sb.Append(indent).Append("if (").Append(cond).AppendLine(")");
                            sb.Append(indent).AppendLine("{");
                            EmitSequence(sb, trueTarget, stopNode, indent + "    ", depth + 1);
                            sb.Append(indent).AppendLine("}");
                            current = falseTarget;
                            break;
                        }

                        sb.Append(indent).Append("if (").Append(cond).AppendLine(")");
                        sb.Append(indent).AppendLine("{");
                        if (trueTarget != null && trueTarget != merge)
                        {
                            EmitSequence(sb, trueTarget, merge, indent + "    ", depth + 1);
                        }
                        sb.Append(indent).AppendLine("}");

                        if (falseTarget != null && falseTarget != merge && falseTarget != stopNode)
                        {
                            sb.Append(indent).AppendLine("else");
                            sb.Append(indent).AppendLine("{");
                            EmitSequence(sb, falseTarget, merge, indent + "    ", depth + 1);
                            sb.Append(indent).AppendLine("}");
                        }

                        current = merge;
                        break;
                    }
                    case ScriptNodeKind.ForLoop:
                    {
                        string init = (current.SecondaryText ?? string.Empty).Trim();
                        string cond = (current.PrimaryText ?? string.Empty).Trim();
                        string upd = (current.TertiaryText ?? string.Empty).Trim();
                        sb.Append(indent).Append($"for ({init}; {cond}; {upd})").AppendLine();
                        sb.Append(indent).AppendLine("{");
                        ScriptVisualNode bodyStart = current.FindOutputPin(ScriptPinKind.LoopBodyOut)?.Target;
                        if (bodyStart != null) EmitSequence(sb, bodyStart, null, indent + "    ", depth + 1);
                        sb.Append(indent).AppendLine("}");
                        current = current.FindOutputPin(ScriptPinKind.LoopCompletedOut)?.Target;
                        break;
                    }
                    case ScriptNodeKind.WhileLoop:
                    {
                        string cond = string.IsNullOrWhiteSpace(current.PrimaryText) ? "true" : current.PrimaryText.Trim();
                        sb.Append(indent).Append("while (").Append(cond).AppendLine(")");
                        sb.Append(indent).AppendLine("{");
                        ScriptVisualNode bodyStart = current.FindOutputPin(ScriptPinKind.LoopBodyOut)?.Target;
                        if (bodyStart != null) EmitSequence(sb, bodyStart, null, indent + "    ", depth + 1);
                        sb.Append(indent).AppendLine("}");
                        current = current.FindOutputPin(ScriptPinKind.LoopCompletedOut)?.Target;
                        break;
                    }
                    case ScriptNodeKind.ForEachLoop:
                    {
                        string iter = string.IsNullOrWhiteSpace(current.PrimaryText) ? "AllActors(class'Actor', A)" : current.PrimaryText.Trim();
                        sb.Append(indent).Append("foreach ").AppendLine(iter);
                        sb.Append(indent).AppendLine("{");
                        ScriptVisualNode bodyStart = current.FindOutputPin(ScriptPinKind.LoopBodyOut)?.Target;
                        if (bodyStart != null) EmitSequence(sb, bodyStart, null, indent + "    ", depth + 1);
                        sb.Append(indent).AppendLine("}");
                        current = current.FindOutputPin(ScriptPinKind.LoopCompletedOut)?.Target;
                        break;
                    }
                    case ScriptNodeKind.DoUntilLoop:
                    {
                        string cond = string.IsNullOrWhiteSpace(current.PrimaryText) ? "true" : current.PrimaryText.Trim();
                        sb.Append(indent).AppendLine("do");
                        sb.Append(indent).AppendLine("{");
                        ScriptVisualNode bodyStart = current.FindOutputPin(ScriptPinKind.LoopBodyOut)?.Target;
                        if (bodyStart != null) EmitSequence(sb, bodyStart, null, indent + "    ", depth + 1);
                        sb.Append(indent).Append("} until (").Append(cond).AppendLine(");");
                        current = current.FindOutputPin(ScriptPinKind.LoopCompletedOut)?.Target;
                        break;
                    }
                    case ScriptNodeKind.Switch:
                    {
                        string expr = string.IsNullOrWhiteSpace(current.PrimaryText) ? "Value" : current.PrimaryText.Trim();
                        ScriptVisualNode after = current.FindOutputPin(ScriptPinKind.SwitchAfterOut)?.Target;
                        sb.Append(indent).Append("switch (").Append(expr).AppendLine(")");
                        sb.Append(indent).AppendLine("{");

                        foreach (ScriptPin pin in current.OutputPins)
                        {
                            if (pin.Kind == ScriptPinKind.SwitchCaseOut)
                            {
                                string val = string.IsNullOrWhiteSpace(pin.CaseValue) ? "0" : pin.CaseValue.Trim();
                                sb.Append(indent).Append("    case ").Append(val).AppendLine(":");
                                if (pin.Target != null && pin.Target != after)
                                {
                                    EmitSequence(sb, pin.Target, after, indent + "        ", depth + 1);
                                }
                            }
                            else if (pin.Kind == ScriptPinKind.SwitchDefaultOut && pin.Target != null && pin.Target != after)
                            {
                                sb.Append(indent).AppendLine("    default:");
                                EmitSequence(sb, pin.Target, after, indent + "        ", depth + 1);
                            }
                        }

                        sb.Append(indent).AppendLine("}");
                        current = after;
                        break;
                    }
                    default:
                        current = current.PrimaryOutPin?.Target;
                        break;
                }
            }
        }

        private static ScriptVisualNode FindMergeNode(ScriptVisualNode branchA, ScriptVisualNode branchB, ScriptVisualNode stopNode)
        {
            if (branchA == null || branchB == null) return stopNode;
            if (branchA == branchB) return branchA;

            var reachA = CollectReachableWithDistance(branchA, stopNode);
            var reachB = CollectReachableWithDistance(branchB, stopNode);

            ScriptVisualNode best = null;
            int bestScore = int.MaxValue;
            foreach ((ScriptVisualNode node, int distA) in reachA)
            {
                if (reachB.TryGetValue(node, out int distB) && distA + distB < bestScore)
                {
                    bestScore = distA + distB;
                    best = node;
                }
            }
            return best ?? stopNode;
        }

        private static Dictionary<ScriptVisualNode, int> CollectReachableWithDistance(ScriptVisualNode start, ScriptVisualNode stopNode)
        {
            var dist = new Dictionary<ScriptVisualNode, int>();
            if (start == null || start == stopNode) return dist;

            var queue = new Queue<(ScriptVisualNode Node, int Dist)>();
            dist[start] = 0;
            queue.Enqueue((start, 0));

            while (queue.Count > 0)
            {
                (ScriptVisualNode cur, int d) = queue.Dequeue();
                foreach (ScriptVisualNode next in GetContinuationTargets(cur))
                {
                    if (next == null || next == stopNode) continue;
                    if (!dist.ContainsKey(next))
                    {
                        dist[next] = d + 1;
                        queue.Enqueue((next, d + 1));
                    }
                }
            }
            return dist;
        }

        private static IEnumerable<ScriptVisualNode> GetContinuationTargets(ScriptVisualNode node)
        {
            if (node.IsLoop) yield return node.FindOutputPin(ScriptPinKind.LoopCompletedOut)?.Target;
            else if (node.IsSwitch) yield return node.FindOutputPin(ScriptPinKind.SwitchAfterOut)?.Target;
            else foreach (ScriptPin pin in node.OutputPins) yield return pin.Target;
        }

        private static bool BranchAlwaysTerminates(ScriptVisualNode start, ScriptVisualNode stopNode)
        {
            var visited = new HashSet<ScriptVisualNode>();
            var stack = new Stack<ScriptVisualNode>();
            stack.Push(start);
            while (stack.Count > 0)
            {
                ScriptVisualNode cur = stack.Pop();
                if (cur == null || cur == stopNode) return false;
                if (!visited.Add(cur)) continue;

                if (cur.Kind is ScriptNodeKind.Return or ScriptNodeKind.Break or ScriptNodeKind.Continue or ScriptNodeKind.Stop)
                    continue;

                if (cur.IsBranch)
                {
                    ScriptVisualNode t = cur.FindOutputPin(ScriptPinKind.TrueOut)?.Target;
                    ScriptVisualNode f = cur.FindOutputPin(ScriptPinKind.FalseOut)?.Target;
                    if (t == null || f == null || t == stopNode || f == stopNode) return false;
                    stack.Push(t);
                    stack.Push(f);
                }
                else
                {
                    ScriptVisualNode next = cur.IsLoop
                        ? cur.FindOutputPin(ScriptPinKind.LoopCompletedOut)?.Target
                        : cur.IsSwitch
                            ? cur.FindOutputPin(ScriptPinKind.SwitchAfterOut)?.Target
                            : cur.PrimaryOutPin?.Target;
                    if (next == null || next == stopNode) return false;
                    stack.Push(next);
                }
            }
            return true;
        }

        private void CommitGraphToScript()
        {
            RebuildConnectionsAndReachability();
            if (_selectedTarget == null) return;

            string emitted = EmitSelectedTargetCode();
            GeneratedCodePreview = emitted;
            if (_suppressEmit) return;

            int start = Math.Clamp(_selectedTarget.ReplaceStartIndex, 0, _currentFullSource.Length);
            int end = Math.Clamp(_selectedTarget.ReplaceEndIndex, start, _currentFullSource.Length);
            int oldLength = end - start;

            string updatedFull = _currentFullSource.Remove(start, oldLength).Insert(start, emitted);
            int delta = emitted.Length - oldLength;

            _currentFullSource = updatedFull;

            if (_selectedTarget.NeedsDefaultsHeaderPrefix)
            {
                // Locate the newly appended '{ ... }' brace span for subsequent edits
                int newBrace = updatedFull.IndexOf('{', start);
                if (newBrace >= 0 && ScriptFallbackBodyParser.TryFindBraceSpan(updatedFull, newBrace, out int open, out int close))
                {
                    _selectedTarget.ReplaceStartIndex = open;
                    _selectedTarget.ReplaceEndIndex = close + 1;
                    _selectedTarget.NeedsDefaultsHeaderPrefix = false;
                }
                else
                {
                    _selectedTarget.ReplaceStartIndex = start;
                    _selectedTarget.ReplaceEndIndex = start + emitted.Length;
                }
            }
            else
            {
                _selectedTarget.ReplaceEndIndex = start + emitted.Length;
            }

            // Keep sibling target ranges in sync when editing inside a Class or State
            foreach (ScriptTargetItem other in Targets)
            {
                if (other == _selectedTarget) continue;
                if (other.ReplaceStartIndex >= end)
                {
                    other.ReplaceStartIndex += delta;
                    other.ReplaceEndIndex += delta;
                }
                else if (other.ReplaceStartIndex < start && other.ReplaceEndIndex >= end)
                {
                    other.ReplaceEndIndex += delta;
                }
            }

            ScriptSourceGenerated?.Invoke(this, _currentFullSource);
        }

        #endregion

        #region Interactive Graph Editing Operations

        private void HandleConnectCommand(object value)
        {
            if (value is not ITuple { Length: 2 } pair || pair[0] is not ScriptPin sourcePin) return;
            if (pair[1] == null)
            {
                EmptyCanvasConnectionRequested?.Invoke(this, sourcePin);
                return;
            }
            if (pair[1] is not ScriptPin targetPin) return;
            Connect(sourcePin, targetPin);
        }

        private void HandleDisconnectCommand(object value) { if (value is ScriptPin pin) DisconnectPin(pin); }
        private void HandleRemoveConnectionCommand(object value) { if (value is ScriptConnection conn) BreakConnection(conn); }

        public bool Connect(ScriptPin pinA, ScriptPin pinB)
        {
            if (pinA == null || pinB == null || pinA.Owner == pinB.Owner) return false;
            if (pinA.IsInput == pinB.IsInput)
            {
                StatusMessage = "Connect an output pin to an In pin.";
                return false;
            }

            ScriptPin outPin = pinA.IsOutput ? pinA : pinB;
            ScriptPin inPin = pinA.IsInput ? pinA : pinB;

            if (!inPin.Owner.HasInputPin)
            {
                StatusMessage = "Entry node cannot be a connection target.";
                return false;
            }

            if (CanReach(inPin.Owner, outPin.Owner))
            {
                StatusMessage = "Cannot create a cycle.";
                return false;
            }

            StatusMessage = null;
            outPin.Target = inPin.Owner;
            CommitGraphToScript();
            return true;
        }

        public bool BreakConnection(ScriptConnection connection)
        {
            if (connection == null) return false;
            connection.Source.Target = null;
            StatusMessage = null;
            CommitGraphToScript();
            return true;
        }

        public bool DisconnectPin(ScriptPin pin)
        {
            if (pin == null) return false;
            bool changed = false;
            if (pin.IsOutput)
            {
                if (pin.Target != null) { pin.Target = null; changed = true; }
            }
            else
            {
                foreach (ScriptVisualNode n in Nodes)
                {
                    foreach (ScriptPin outPin in n.OutputPins)
                    {
                        if (outPin.Target == pin.Owner) { outPin.Target = null; changed = true; }
                    }
                }
            }

            if (changed)
            {
                StatusMessage = null;
                CommitGraphToScript();
            }
            return changed;
        }

        public void DisconnectAllWires(ScriptVisualNode node)
        {
            if (node == null || !node.CanDelete) return;
            foreach (ScriptPin outPin in node.OutputPins) outPin.Target = null;
            foreach (ScriptVisualNode other in Nodes)
            {
                foreach (ScriptPin outPin in other.OutputPins)
                {
                    if (outPin.Target == node) outPin.Target = null;
                }
            }
            StatusMessage = null;
            CommitGraphToScript();
        }

        public ScriptVisualNode AddNode(
            ScriptNodeKind kind,
            ScriptPin attachFromPin = null,
            Point? preferredLocation = null,
            bool spliceExistingTarget = true)
        {
            if (!IsSupported || kind == ScriptNodeKind.Entry) return null;

            ScriptVisualNode newNode = CreateNodeWithDefaults(kind);

            if (attachFromPin != null && attachFromPin.IsOutput)
            {
                ScriptVisualNode previousTarget = attachFromPin.Target;
                attachFromPin.Target = newNode;

                if (spliceExistingTarget && previousTarget != null)
                {
                    ScriptPin continuationOut = GetDefaultContinuationPin(newNode);
                    if (continuationOut != null) continuationOut.Target = previousTarget;
                }
            }

            if (preferredLocation.HasValue)
            {
                newNode.Location = preferredLocation.Value;
            }
            else if (attachFromPin != null)
            {
                Size srcSize = GetNodeSize(attachFromPin.Owner);
                double yOffset = attachFromPin.Kind is ScriptPinKind.FalseOut or ScriptPinKind.LoopBodyOut
                    or ScriptPinKind.SwitchCaseOut or ScriptPinKind.SwitchDefaultOut
                    or ScriptPinKind.SubobjectPropsOut or ScriptPinKind.StructMembersOut or ScriptPinKind.StructDefaultsOut
                    ? srcSize.Height + VerticalGap
                    : 0;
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
            CommitGraphToScript();
            SelectedNodes.Clear();
            SelectedNodes.Add(newNode);
            return newNode;
        }

        public ScriptVisualNode AppendNode(ScriptNodeKind kind, ScriptVisualNode afterNode = null)
        {
            // Special convenience for StandaloneStruct: adding VarDecl chains onto Members, adding PropertyAssign chains onto Defaults!
            if (IsStandaloneStructTarget && EntryNode is { IsStructDecl: true } && afterNode == null)
            {
                ScriptPin structPin = kind == ScriptNodeKind.PropertyAssign
                    ? FindTailPin(EntryNode.FindOutputPin(ScriptPinKind.StructDefaultsOut))
                    : FindTailPin(EntryNode.FindOutputPin(ScriptPinKind.StructMembersOut));
                if (structPin != null)
                {
                    return AddNode(kind, attachFromPin: structPin, spliceExistingTarget: true);
                }
            }

            ScriptVisualNode anchor = afterNode ?? (SelectedNodes.Count == 1 ? SelectedNodes[0] : null);
            if (anchor != null)
            {
                ScriptPin pin = GetDefaultContinuationPin(anchor);
                if (pin != null) return AddNode(kind, attachFromPin: pin, spliceExistingTarget: true);
            }

            ScriptPin tailPin = FindMainTailOutputPin() ?? EntryNode?.PrimaryOutPin;
            return AddNode(kind, attachFromPin: tailPin, spliceExistingTarget: true);
        }

        public ScriptVisualNode InsertNodeOnWire(ScriptConnection connection, ScriptNodeKind kind)
        {
            if (connection == null) return null;
            Point mid = new(
                Math.Round((connection.Source.Owner.Location.X + connection.Target.Owner.Location.X) / 2.0),
                Math.Round((connection.Source.Owner.Location.Y + connection.Target.Owner.Location.Y) / 2.0));
            return AddNode(kind, attachFromPin: connection.Source, preferredLocation: mid, spliceExistingTarget: true);
        }

        public bool DeleteNode(ScriptVisualNode node, bool bypass = false)
        {
            if (node == null || !node.CanDelete) return false;
            ScriptVisualNode replacement = bypass ? GetDefaultContinuationPin(node)?.Target : null;

            foreach (ScriptVisualNode other in Nodes)
            {
                if (other == node) continue;
                foreach (ScriptPin outPin in other.OutputPins)
                {
                    if (outPin.Target == node) outPin.Target = replacement;
                }
            }

            Nodes.Remove(node);
            SelectedNodes.Remove(node);
            StatusMessage = null;
            CommitGraphToScript();
            return true;
        }

        public void DeleteSelectedNodes()
        {
            List<ScriptVisualNode> toDelete = SelectedNodes.Where(n => n.CanDelete).ToList();
            if (toDelete.Count == 0) return;

            var deleteSet = new HashSet<ScriptVisualNode>(toDelete);
            foreach (ScriptVisualNode other in Nodes)
            {
                foreach (ScriptPin outPin in other.OutputPins)
                {
                    if (outPin.Target != null && deleteSet.Contains(outPin.Target)) outPin.Target = null;
                }
            }

            foreach (ScriptVisualNode node in toDelete)
            {
                Nodes.Remove(node);
                SelectedNodes.Remove(node);
            }

            StatusMessage = null;
            CommitGraphToScript();
        }

        public bool SwapTrueFalse(ScriptVisualNode node)
        {
            if (node == null || !node.IsBranch) return false;
            ScriptPin t = node.FindOutputPin(ScriptPinKind.TrueOut);
            ScriptPin f = node.FindOutputPin(ScriptPinKind.FalseOut);
            if (t == null || f == null) return false;
            (t.Target, f.Target) = (f.Target, t.Target);
            StatusMessage = null;
            CommitGraphToScript();
            return true;
        }

        public ScriptVisualNode DuplicateNode(ScriptVisualNode source)
        {
            if (source == null || !source.CanDelete) return null;
            ScriptVisualNode clone = CreateAndTrackNode(source.Kind);
            clone.PrimaryText = source.PrimaryText;
            clone.SecondaryText = source.SecondaryText;
            clone.TertiaryText = source.TertiaryText;
            clone.IsTemplate = source.IsTemplate;

            if (source.IsSwitch)
            {
                foreach (ScriptPin p in source.OutputPins.Where(p => p.IsSwitchCase))
                {
                    SubscribeObject(clone.AddSwitchCasePin(p.CaseValue));
                }
            }
            if (source.IsEnumDecl)
            {
                foreach (ScriptEnumValueItem v in source.EnumValues) AddEnumValueInternal(clone, v.Name);
            }

            clone.Location = new Point(Math.Round(source.Location.X + 36), Math.Round(source.Location.Y + 48));
            RebuildConnectionsAndReachability();
            SelectedNodes.Clear();
            SelectedNodes.Add(clone);
            return clone;
        }

        public void SelectDownstream(ScriptVisualNode startNode)
        {
            if (startNode == null) return;
            SelectedNodes.Clear();
            var visited = new HashSet<ScriptVisualNode> { startNode };
            var queue = new Queue<ScriptVisualNode>();
            queue.Enqueue(startNode);
            while (queue.Count > 0)
            {
                ScriptVisualNode cur = queue.Dequeue();
                if (cur.CanDelete) SelectedNodes.Add(cur);
                foreach (ScriptPin p in cur.OutputPins)
                {
                    if (p.Target != null && visited.Add(p.Target)) queue.Enqueue(p.Target);
                }
            }
        }

        public ScriptLocalVariable AddLocalVariable(string declaration = "local int NewVar;")
        {
            if (EntryNode == null) return null;
            ScriptLocalVariable v = AddLocalVariableInternal(declaration);
            CommitGraphToScript();
            return v;
        }

        public void RemoveLocalVariable(ScriptLocalVariable local)
        {
            if (EntryNode == null || local == null) return;
            if (EntryNode.Locals.Remove(local)) CommitGraphToScript();
        }

        public ScriptPin AddSwitchCase(ScriptVisualNode switchNode, string caseValue = "0")
        {
            if (switchNode == null || !switchNode.IsSwitch) return null;
            ScriptPin pin = switchNode.AddSwitchCasePin(caseValue);
            SubscribeObject(pin);
            CommitGraphToScript();
            return pin;
        }

        public void RemoveSwitchCase(ScriptPin casePin)
        {
            if (casePin == null || !casePin.IsSwitchCase) return;
            if (casePin.Owner.OutputPins.Remove(casePin)) CommitGraphToScript();
        }

        public ScriptEnumValueItem AddEnumValue(ScriptVisualNode enumNode, string name = "NewValue")
        {
            if (enumNode == null || !enumNode.IsEnumDecl) return null;
            ScriptEnumValueItem item = AddEnumValueInternal(enumNode, name);
            CommitGraphToScript();
            return item;
        }

        public void RemoveEnumValue(ScriptEnumValueItem item)
        {
            if (item == null) return;
            ScriptVisualNode owner = Nodes.FirstOrDefault(n => n.IsEnumDecl && n.EnumValues.Contains(item));
            if (owner != null && owner.EnumValues.Remove(item)) CommitGraphToScript();
        }

        #endregion

        #region Auto Layout

        public void AutoLayout()
        {
            if (!IsSupported || EntryNode == null) return;
            ComputeAutoLayout();
        }

        private void ComputeAutoLayout()
        {
            if (EntryNode == null) return;

            var reachableSet = new HashSet<ScriptVisualNode> { EntryNode };
            var bfs = new Queue<ScriptVisualNode>();
            bfs.Enqueue(EntryNode);
            while (bfs.Count > 0)
            {
                ScriptVisualNode cur = bfs.Dequeue();
                foreach (ScriptPin p in cur.OutputPins)
                {
                    if (p.Target != null && reachableSet.Add(p.Target)) bfs.Enqueue(p.Target);
                }
            }

            var inDegree = reachableSet.ToDictionary(n => n, _ => 0);
            foreach (ScriptVisualNode u in reachableSet)
            {
                foreach (ScriptVisualNode v in u.OutputPins.Select(p => p.Target).Where(t => t != null && reachableSet.Contains(t)).Distinct())
                {
                    inDegree[v]++;
                }
            }

            var col = new Dictionary<ScriptVisualNode, int> { [EntryNode] = 0 };
            var lane = new Dictionary<ScriptVisualNode, int> { [EntryNode] = 0 };
            var topoQueue = new Queue<ScriptVisualNode>();
            topoQueue.Enqueue(EntryNode);
            var ordered = new List<ScriptVisualNode>();

            while (topoQueue.Count > 0)
            {
                ScriptVisualNode u = topoQueue.Dequeue();
                ordered.Add(u);

                int uCol = col.GetValueOrDefault(u, 0);
                int uLane = lane.GetValueOrDefault(u, 0);

                int branchStep = 0;
                var seenTargets = new HashSet<ScriptVisualNode>();
                foreach (ScriptPin pin in u.OutputPins)
                {
                    ScriptVisualNode v = pin.Target;
                    if (v == null || !reachableSet.Contains(v) || !seenTargets.Add(v)) continue;

                    col[v] = Math.Max(col.GetValueOrDefault(v, 0), uCol + 1);
                    int desiredLane = pin.Kind switch
                    {
                        ScriptPinKind.ExecOut or ScriptPinKind.NextOut or ScriptPinKind.TrueOut
                            or ScriptPinKind.LoopCompletedOut or ScriptPinKind.SwitchAfterOut => uLane,
                        ScriptPinKind.StructMembersOut when u.IsStandaloneRoot => uLane,
                        _ => uLane + (++branchStep)
                    };

                    if (!lane.ContainsKey(v)) lane[v] = desiredLane;
                    else lane[v] = Math.Min(lane[v], desiredLane);

                    if (--inDegree[v] == 0) topoQueue.Enqueue(v);
                }
            }

            foreach (ScriptVisualNode n in reachableSet)
            {
                if (!ordered.Contains(n))
                {
                    ordered.Add(n);
                    col.TryAdd(n, 1);
                    lane.TryAdd(n, 0);
                }
            }

            int maxCol = ordered.Max(n => col.GetValueOrDefault(n, 0));
            var columns = new Dictionary<int, List<ScriptVisualNode>>();
            foreach (ScriptVisualNode n in ordered)
            {
                int c = col.GetValueOrDefault(n, 0);
                if (!columns.TryGetValue(c, out List<ScriptVisualNode> list))
                {
                    list = [];
                    columns[c] = list;
                }
                list.Add(n);
            }

            var colX = new Dictionary<int, double>();
            double curX = 40;
            for (int c = 0; c <= maxCol; c++)
            {
                colX[c] = curX;
                if (columns.TryGetValue(c, out List<ScriptVisualNode> list) && list.Count > 0)
                {
                    curX += list.Max(n => GetNodeSize(n).Width) + HorizontalGap;
                }
            }

            int maxLane = lane.Values.DefaultIfEmpty(0).Max();
            var laneHeight = new Dictionary<int, double>();
            for (int l = 0; l <= maxLane; l++)
            {
                laneHeight[l] = ordered
                    .Where(n => lane.GetValueOrDefault(n, 0) == l)
                    .Select(n => GetNodeSize(n).Height)
                    .DefaultIfEmpty(112)
                    .Max();
            }

            var laneY = new Dictionary<int, double>();
            double curY = 48;
            for (int l = 0; l <= maxLane; l++)
            {
                laneY[l] = curY;
                curY += laneHeight[l] + VerticalGap;
            }

            double lowestBottom = 48;
            for (int c = 0; c <= maxCol; c++)
            {
                if (!columns.TryGetValue(c, out List<ScriptVisualNode> list)) continue;
                list.Sort((a, b) => lane.GetValueOrDefault(a, 0).CompareTo(lane.GetValueOrDefault(b, 0)));

                double minNextY = 48;
                foreach (ScriptVisualNode n in list)
                {
                    double desiredY = laneY.GetValueOrDefault(lane.GetValueOrDefault(n, 0), minNextY);
                    double placedY = Math.Max(desiredY, minNextY);
                    n.Location = new Point(Math.Round(colX[c]), Math.Round(placedY));

                    double bottom = placedY + GetNodeSize(n).Height;
                    minNextY = bottom + VerticalGap;
                    lowestBottom = Math.Max(lowestBottom, bottom);
                }
            }

            List<ScriptVisualNode> detached = Nodes.Where(n => n.IsDetached).ToList();
            if (detached.Count > 0)
            {
                double dx = 40;
                double dy = lowestBottom + DetachedGapY;
                foreach (ScriptVisualNode n in detached)
                {
                    n.Location = new Point(Math.Round(dx), Math.Round(dy));
                    dx += GetNodeSize(n).Width + DetachedGapX;
                }
            }
        }

        private static Size GetNodeSize(ScriptVisualNode node)
        {
            if (node.MeasuredSize.Width > 20 && node.MeasuredSize.Height > 20) return node.MeasuredSize;
            if (node.IsCollapsed) return new Size(250, 44);

            return node.Kind switch
            {
                ScriptNodeKind.Entry => new Size(300, Math.Max(92, 74 + node.Locals.Count * 28)),
                ScriptNodeKind.ForLoop or ScriptNodeKind.VarDecl or ScriptNodeKind.StructDecl => new Size(310, 178),
                ScriptNodeKind.EnumDecl => new Size(290, Math.Max(136, 98 + node.EnumValues.Count * 28)),
                ScriptNodeKind.Switch => new Size(300, Math.Max(136, 98 + node.OutputPins.Count * 28)),
                ScriptNodeKind.SetVariable or ScriptNodeKind.PropertyAssign or ScriptNodeKind.ConstDecl or ScriptNodeKind.Subobject => new Size(305, 148),
                ScriptNodeKind.Branch => new Size(295, 134),
                ScriptNodeKind.Break or ScriptNodeKind.Continue or ScriptNodeKind.Stop => new Size(165, 76),
                _ => new Size(290, 118)
            };
        }

        #endregion

        #region Helpers & Subscriptions

        private void ClearGraph()
        {
            foreach (INotifyPropertyChanged npc in _subscribedNodes) npc.PropertyChanged -= OnChildPropertyChanged;
            _subscribedNodes.Clear();

            Nodes.Clear();
            Connections.Clear();
            SelectedNodes.Clear();
            EntryNode = null;
            DetachedNodeCount = 0;
            GeneratedCodePreview = string.Empty;
        }

        private ScriptVisualNode CreateAndTrackNode(ScriptNodeKind kind, bool isStandaloneRoot = false)
        {
            var node = new ScriptVisualNode(kind, isStandaloneRoot);
            SubscribeObject(node);
            foreach (ScriptPin p in node.OutputPins) SubscribeObject(p);
            Nodes.Add(node);
            return node;
        }

        private ScriptVisualNode CreateNodeWithDefaults(ScriptNodeKind kind)
        {
            ScriptVisualNode node = CreateAndTrackNode(kind);
            switch (kind)
            {
                case ScriptNodeKind.Call: node.PrimaryText = "LogInternal(\"Hello\")"; break;
                case ScriptNodeKind.SetVariable: node.PrimaryText = "MyVar"; node.SecondaryText = "0"; break;
                case ScriptNodeKind.Branch: node.PrimaryText = "true"; break;
                case ScriptNodeKind.ForLoop: node.SecondaryText = "i = 0"; node.PrimaryText = "i < 10"; node.TertiaryText = "i++"; break;
                case ScriptNodeKind.WhileLoop: node.PrimaryText = "bRunning"; break;
                case ScriptNodeKind.ForEachLoop: node.PrimaryText = "AllActors(class'Actor', A)"; break;
                case ScriptNodeKind.DoUntilLoop: node.PrimaryText = "bDone"; break;
                case ScriptNodeKind.Switch:
                    node.PrimaryText = "Mode";
                    SubscribeObject(node.AddSwitchCasePin("0"));
                    break;
                case ScriptNodeKind.Return: node.PrimaryText = string.Empty; break;
                case ScriptNodeKind.Label: node.PrimaryText = "Begin"; break;
                case ScriptNodeKind.Goto: node.PrimaryText = "'Begin'"; break;
                case ScriptNodeKind.Assert: node.PrimaryText = "true"; break;
                case ScriptNodeKind.Comment: node.PrimaryText = "Note"; break;
                case ScriptNodeKind.RawStatement: node.PrimaryText = "Sleep(0.0);"; break;
                case ScriptNodeKind.PropertyAssign: node.PrimaryText = "MyProperty"; node.SecondaryText = "0"; break;
                case ScriptNodeKind.Subobject: node.SecondaryText = "Object"; node.PrimaryText = "NewSubobject"; break;
                case ScriptNodeKind.VarDecl: node.SecondaryText = "var()"; node.TertiaryText = "int"; node.PrimaryText = "NewVar"; break;
                case ScriptNodeKind.ConstDecl: node.PrimaryText = "MY_CONST"; node.SecondaryText = "1"; break;
                case ScriptNodeKind.EnumDecl:
                    node.PrimaryText = "EMyEnum";
                    AddEnumValueInternal(node, "Value_Default");
                    break;
                case ScriptNodeKind.StructDecl: node.PrimaryText = "FMyStruct"; node.SecondaryText = string.Empty; node.TertiaryText = string.Empty; break;
            }
            return node;
        }

        private ScriptLocalVariable AddLocalVariableInternal(string declaration)
        {
            var local = new ScriptLocalVariable(declaration);
            SubscribeObject(local);
            EntryNode?.Locals.Add(local);
            return local;
        }

        private ScriptEnumValueItem AddEnumValueInternal(ScriptVisualNode enumNode, string name)
        {
            var item = new ScriptEnumValueItem(name);
            SubscribeObject(item);
            enumNode.EnumValues.Add(item);
            return item;
        }

        private void SubscribeObject(INotifyPropertyChanged obj)
        {
            if (obj != null && _subscribedNodes.Add(obj)) obj.PropertyChanged += OnChildPropertyChanged;
        }

        private void OnChildPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_suppressEmit) return;

            if (sender is ScriptVisualNode &&
                e.PropertyName is nameof(ScriptVisualNode.PrimaryText) or nameof(ScriptVisualNode.SecondaryText)
                    or nameof(ScriptVisualNode.TertiaryText) or nameof(ScriptVisualNode.IsTemplate))
            {
                CommitGraphToScript();
            }
            else if (sender is ScriptLocalVariable && e.PropertyName == nameof(ScriptLocalVariable.Declaration))
            {
                CommitGraphToScript();
            }
            else if (sender is ScriptEnumValueItem && e.PropertyName == nameof(ScriptEnumValueItem.Name))
            {
                CommitGraphToScript();
            }
            else if (sender is ScriptPin && e.PropertyName == nameof(ScriptPin.CaseValue))
            {
                CommitGraphToScript();
            }
        }

        private void RebuildConnectionsAndReachability()
        {
            Connections.Clear();
            var nodeSet = new HashSet<ScriptVisualNode>(Nodes);

            foreach (ScriptVisualNode n in Nodes)
            {
                if (n.InputPin != null) n.InputPin.IsConnected = false;
                foreach (ScriptPin outPin in n.OutputPins) outPin.IsConnected = false;
            }

            foreach (ScriptVisualNode n in Nodes)
            {
                foreach (ScriptPin outPin in n.OutputPins)
                {
                    if (outPin.Target != null)
                    {
                        if (nodeSet.Contains(outPin.Target) && outPin.Target.InputPin != null)
                        {
                            outPin.IsConnected = true;
                            outPin.Target.InputPin.IsConnected = true;
                            Connections.Add(new ScriptConnection(outPin, outPin.Target.InputPin));
                        }
                        else
                        {
                            outPin.Target = null;
                        }
                    }
                }
            }

            var reachable = new HashSet<ScriptVisualNode>();
            if (EntryNode != null)
            {
                var q = new Queue<ScriptVisualNode>();
                reachable.Add(EntryNode);
                q.Enqueue(EntryNode);
                while (q.Count > 0)
                {
                    ScriptVisualNode cur = q.Dequeue();
                    foreach (ScriptPin p in cur.OutputPins)
                    {
                        if (p.Target != null && reachable.Add(p.Target)) q.Enqueue(p.Target);
                    }
                }
            }

            int detached = 0;
            foreach (ScriptVisualNode n in Nodes)
            {
                bool isDetached = n.CanDelete && !reachable.Contains(n);
                n.IsDetached = isDetached;
                if (isDetached) detached++;
            }
            DetachedNodeCount = detached;
        }

        private bool CanReach(ScriptVisualNode from, ScriptVisualNode target)
        {
            if (from == target) return true;
            var visited = new HashSet<ScriptVisualNode> { from };
            var queue = new Queue<ScriptVisualNode>();
            queue.Enqueue(from);
            while (queue.Count > 0)
            {
                ScriptVisualNode cur = queue.Dequeue();
                foreach (ScriptPin p in cur.OutputPins)
                {
                    if (p.Target == target) return true;
                    if (p.Target != null && visited.Add(p.Target)) queue.Enqueue(p.Target);
                }
            }
            return false;
        }

        private static ScriptPin GetDefaultContinuationPin(ScriptVisualNode node)
        {
            if (node == null) return null;
            if (node.IsLoop) return node.FindOutputPin(ScriptPinKind.LoopCompletedOut);
            if (node.IsSwitch) return node.FindOutputPin(ScriptPinKind.SwitchAfterOut);
            if (node.IsSubobject || node.IsStructDecl) return node.FindOutputPin(ScriptPinKind.NextOut);
            if (node.IsBranch) return node.FindOutputPin(ScriptPinKind.TrueOut);
            return node.PrimaryOutPin;
        }

        private ScriptPin FindMainTailOutputPin() => FindTailPin(EntryNode?.PrimaryOutPin);

        private static ScriptPin FindTailPin(ScriptPin startPin)
        {
            if (startPin == null) return null;
            ScriptPin pin = startPin;
            var visited = new HashSet<ScriptVisualNode> { startPin.Owner };
            while (pin?.Target != null && visited.Add(pin.Target))
            {
                ScriptPin nextPin = GetDefaultContinuationPin(pin.Target);
                if (nextPin == null) return pin;
                pin = nextPin;
            }
            return pin;
        }

        private static void SplitVariableDeclaration(VariableDeclaration varDecl, out string specifiers, out string typeName, out string varName)
        {
            varName = varDecl.IsStaticArray ? $"{varDecl.Name}[{varDecl.ArrayLength}]" : varDecl.Name;
            string full = SafeFormatNode(varDecl).Trim().TrimEnd(';');

            // Strip trailing varName from full formatted string
            string withoutName = full.EndsWith(varName, StringComparison.OrdinalIgnoreCase)
                ? full[..^varName.Length].TrimEnd()
                : full;

            // Extract type token from the end of withoutName (handles array<...>, class<...>, delegate<...>, or simple type)
            int splitIdx = FindTypeStartIndex(withoutName);
            if (splitIdx > 0)
            {
                specifiers = withoutName[..splitIdx].Trim();
                typeName = withoutName[splitIdx..].Trim();
            }
            else
            {
                specifiers = "var";
                typeName = varDecl.VarType?.Name ?? "int";
            }
        }

        private static int FindTypeStartIndex(string s)
        {
            int angle = 0;
            for (int i = s.Length - 1; i >= 0; i--)
            {
                char c = s[i];
                if (c == '>') angle++;
                else if (c == '<') angle = Math.Max(0, angle - 1);
                else if (angle == 0 && char.IsWhiteSpace(c))
                {
                    return i + 1;
                }
            }
            return -1;
        }

        private static string FormatStructSpecifiers(Struct st)
        {
            var specs = new List<string>();
            if (st.Flags.HasFlag(LegendaryExplorerCore.Unreal.UnrealFlags.ScriptStructFlags.Native)) specs.Add("native");
            if (st.Flags.HasFlag(LegendaryExplorerCore.Unreal.UnrealFlags.ScriptStructFlags.Export)) specs.Add("export");
            if (st.Flags.HasFlag(LegendaryExplorerCore.Unreal.UnrealFlags.ScriptStructFlags.Transient)) specs.Add("transient");
            if (st.Flags.HasFlag(LegendaryExplorerCore.Unreal.UnrealFlags.ScriptStructFlags.Immutable)) specs.Add("immutable");
            else if (st.Flags.HasFlag(LegendaryExplorerCore.Unreal.UnrealFlags.ScriptStructFlags.Atomic)) specs.Add("atomic");
            if (st.Flags.HasFlag(LegendaryExplorerCore.Unreal.UnrealFlags.ScriptStructFlags.ImmutableWhenCooked)) specs.Add("immutablewhencooked");
            if (st.Flags.HasFlag(LegendaryExplorerCore.Unreal.UnrealFlags.ScriptStructFlags.StrictConfig)) specs.Add("strictconfig");
            return string.Join(" ", specs);
        }

        private static string SafeFormatNode(ASTNode node)
        {
            if (node == null) return string.Empty;
            try
            {
                return CodeBuilderVisitor<PlainTextCodeFormatter, string>.GetOutput(node)?.Trim() ?? string.Empty;
            }
            catch
            {
                return node.ToString() ?? string.Empty;
            }
        }

        private static string SafeFormatFunctionSignature(Function func)
        {
            try
            {
                return CodeBuilderVisitor<PlainTextCodeFormatter, string>.GetFunctionSignature(func)?.Trim() ?? $"function {func.Name}()";
            }
            catch
            {
                return $"function {func.Name}()";
            }
        }

        private static string TrimTrailingSemicolon(string text) => text.EndsWith(';') ? text[..^1].TrimEnd() : text;

        private static string DetectLineIndent(string source, int index)
        {
            if (string.IsNullOrEmpty(source) || index <= 0) return string.Empty;
            int lineStart = source.LastIndexOf('\n', Math.Min(index - 1, source.Length - 1)) + 1;
            int i = lineStart;
            while (i < index && (source[i] == ' ' || source[i] == '\t')) i++;
            return source[lineStart..i];
        }

        #endregion
    }
}
