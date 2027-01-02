using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorerCore.Gammtek.Extensions;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Piccolo;
using Piccolo.Event;
using Piccolo.Nodes;
using Piccolo.Util;

namespace LegendaryExplorer.Tools.SequenceObjects
{
    public enum VarTypes { Int, Bool, Object, Float, StrRef, MatineeData, Extern, String, Vector, Rotator };

    public enum SequenceConnectionKind
    {
        Input,
        Output,
        Variable,
        Event,
        VariableIncoming,
        EventIncoming
    }

    public sealed record BreakConnectionRequest(
        SObj Node,
        SequenceConnectionKind Kind,
        int PinIndex,
        string PinDesc);

    public abstract class SeqEdEdge : PPath
    {
        public PNode Start;
        public PNode End;
        public SBox Originator;
        public int SourceConnectionIndex;
    }
    public class VarEdge : SeqEdEdge
    {
    }

    public sealed class EventEdge : VarEdge
    {
    }

    [DebuggerDisplay("ActionEdge | {Originator} to {InputIndex}")]
    public sealed class ActionEdge : SeqEdEdge
    {
        public int InputIndex;
    }

    [DebuggerDisplay("SObj | #{UIndex}: {export.ObjectName.Instanced}")]
     public abstract class SObj : PNode, IDisposable
      {
          private static Color _commentColor = Color.FromArgb(74, 63, 190);
          private static readonly Color IntColor = Color.FromArgb(34, 218, 218);//cyan
          private static readonly Color FloatColor = Color.FromArgb(23, 23, 213);//blue
          private static readonly Color BoolColor = Color.FromArgb(215, 37, 33); //red
          private static readonly Color ObjectColor = Color.FromArgb(219, 39, 217);//purple
          private static readonly Color InterpDataColor = Color.FromArgb(222, 123, 26);//orange
          private static readonly Color StringColor = Color.FromArgb(24, 219, 12);//lime green
          private static readonly Color VectorColor = Color.FromArgb(127, 123, 32);//dark gold
          private static readonly Color RotatorColor = Color.FromArgb(176, 97, 63);//burnt sienna
          protected static readonly Color EventColor = Color.FromArgb(214, 30, 28);
          protected static readonly Color TitleColor = Color.FromArgb(255, 255, 128);
          private static readonly Color ConversationLabelColor = Color.FromArgb(235, 64, 64);
          private static readonly Dictionary<int, SolidBrush> CachedBrushes = new();
          private static readonly Dictionary<int, Pen> CachedPens = new();
          private static readonly object GdiCacheLock = new();

          internal static SolidBrush GetCachedBrush(Color color)
          {
              int key = color.ToArgb();
              lock (GdiCacheLock)
              {
                  if (!CachedBrushes.TryGetValue(key, out SolidBrush brush))
                  {
                      brush = new SolidBrush(color);
                      CachedBrushes[key] = brush;
                  }
                  return brush;
              }
          }

          internal static Pen GetCachedPen(Color color)
          {
              int key = color.ToArgb();
              lock (GdiCacheLock)
              {
                  if (!CachedPens.TryGetValue(key, out Pen pen))
                  {
                      pen = new Pen(color);
                      CachedPens[key] = pen;
                  }
                  return pen;
              }
          }

          private static Color _titleBoxColor = Color.FromArgb(112, 112, 112);
          protected static Brush TitleBoxBrush => GetCachedBrush(_titleBoxColor);
          protected static readonly Brush MostlyTransparentBrush = new SolidBrush(Color.FromArgb(1, 255, 255, 255));
          private static Color _nodeBrushColor = Color.FromArgb(140, 140, 140);
          protected static Brush NodeBrush => GetCachedBrush(_nodeBrushColor);
          protected static readonly Pen SelectedPen = new(Color.FromArgb(255, 255, 0));
          private static Color _boxTextColor = Color.FromArgb(0, 0, 0); // Black text
          private static Color _connectionColor = Color.Black; // Base connection line color (black for light mode, white for dark mode)
          private static Color _varLinkColor = Color.Black; // Default color for untyped variable links (Extern, etc.)
          protected static bool draggingOutlink;
          protected static bool draggingInputlink;
          protected static bool draggingVarlink;
          protected static bool draggingVarlinkFromVariable;
          protected static bool draggingEventlink;
          protected static bool draggingEventlinkFromEvent;
          protected static PNode DragTarget;
          public static bool OutputNumbers;
          public const float BreakLinkButtonSize = 12;
          public const float BreakLinkButtonSpacing = 3;
          public const float InfoButtonSize = 13;
          public Action<BreakConnectionRequest> BreakConnectionRequested;
          public Action<SObj, Point> InfoRequested;
          internal readonly List<(BreakConnectionRequest Request, PPath Button)> BreakLinkButtons = new();
          internal PPath InfoButton { get; private set; }

          protected static bool IsDraggingAnyLink =>
              draggingOutlink
              || draggingInputlink
              || draggingVarlink
              || draggingVarlinkFromVariable
              || draggingEventlink
              || draggingEventlinkFromEvent;
         
         public static Color NodeBrushColor
         {
             get => _nodeBrushColor;
             set => _nodeBrushColor = value;
         }

         public static Color TitleBoxBrushColor
         {
             get => _titleBoxColor;
             set => _titleBoxColor = value;
         }

         public static Color CommentTextColor
         {
             get => _commentColor;
             set => _commentColor = value;
         }

         public static Color BoxTextColor
         {
             get => _boxTextColor;
             set => _boxTextColor = value;
         }

         public static Color ConnectionColor
         {
             get => _connectionColor;
             set => _connectionColor = value;
         }

         public static Color VarLinkColor
         {
             get => _varLinkColor;
             set => _varLinkColor = value;
         }

         protected IMEPackage Pcc;
         protected SequenceGraphEditor g;
         public RectangleF PosAtDragStart;

        protected ExportEntry export;
        public ExportEntry Export => export;
        public int UIndex => export.UIndex;
        public bool IsSubSequence => export.ClassName is "Sequence" or "PrefabSequence";
        public bool IsSequenceReference => export.ObjectName.Name.StartsWith("SequenceReference", StringComparison.OrdinalIgnoreCase);
        public string ConversationLabel
        {
            get
            {
                if (export.IsA("SFXSceneGroup"))
                {
                    return SceneShopHelper.FormatSceneGroupSubtitle(export);
                }

                if (export.IsA("SFXSceneShopNodeScene"))
                {
                    ExportEntry linkedScene = SceneShopHelper.GetLinkedSceneGroup(export);
                    return linkedScene != null
                        ? $"Scene: {SceneShopHelper.FormatSceneGroupSubtitle(linkedScene)}"
                        : "Scene: (Unlinked)";
                }

                return SequenceLabelService.GetUnifiedSubtitle(export);
            }
        }
        public virtual bool IsSelected { get; set; }

        protected Pen OutlinePen;
        protected readonly SText comment;
        protected readonly SText conversationLabelNode;
        protected PropertyCollection initialProperties;
        internal int? ObjPosX { get; }
        internal int? ObjPosY { get; }

        public string Comment => conversationLabelNode != null ? $"{comment.Text}{conversationLabelNode.Text}" : comment.Text;

         protected SObj(ExportEntry entry, SequenceGraphEditor grapheditor)
         {
             Pcc = entry.FileRef;
             export = entry;
             g = grapheditor;
             initialProperties = entry.GetProperties();
             ObjPosX = initialProperties.GetProp<IntProperty>("ObjPosX")?.Value;
             ObjPosY = initialProperties.GetProp<IntProperty>("ObjPosY")?.Value;
             comment = new SText(GetComment(initialProperties, out string bioConversationLabel), _commentColor, false)
             {
                 Pickable = false,
             };
             AddChild(comment);
             if (!string.IsNullOrWhiteSpace(bioConversationLabel))
             {
                 conversationLabelNode = new SText(bioConversationLabel.WordWrap(40) + "\n", ConversationLabelColor, false)
                 {
                     Pickable = false,
                 };
                 AddChild(conversationLabelNode);
             }
             PositionHeaderText();
             Pickable = true;
         }

         protected void PositionHeaderText(float baseY = 0)
         {
             float nextY = baseY;
             if (conversationLabelNode != null)
             {
                 nextY -= conversationLabelNode.Height;
                 conversationLabelNode.Y = nextY;
             }
             comment.Y = nextY - comment.Height;
         }

        public virtual void CreateConnections(List<SAction> actions, List<SVar> vars, List<SEvent> events) { }
        public virtual void CreateConnections(Dictionary<int, SAction> actions, Dictionary<int, SVar> vars, Dictionary<int, SEvent> events) { }
        public virtual void Layout(float x, float y) => SetOffset(x, y);

        public virtual IEnumerable<SeqEdEdge> Edges => Enumerable.Empty<SeqEdEdge>();

        protected PPath CreateInfoButton(float x, float y)
        {
            Pen normalPen = OutlinePen ?? Pens.Black;
            var button = PPath.CreateRectangle(0, 0, InfoButtonSize, InfoButtonSize, normalPen);
            button.Brush = TitleBoxBrush;
            button.Tag = SequenceGraphEditor.NonDraggableNodeTag;
            button.SetOffset(x, y);

            var label = new SText("?", BoxTextColor, shadows: false)
            {
                Pickable = false
            };
            label.SetOffset((InfoButtonSize - label.Width) / 2f, (InfoButtonSize - label.Height) / 2f - 0.5f);
            button.AddChild(label);
            button.MouseEnter += (_, _) =>
            {
                if (!IsDraggingAnyLink)
                {
                    button.Pen = SelectedPen;
                }
            };
            button.MouseLeave += (_, _) => button.Pen = normalPen;
            button.AddInputEventListener(new InfoButtonHandler(this));
            InfoButton = button;
            return button;
        }

        private sealed class InfoButtonHandler : PBasicInputEventHandler
        {
            private readonly SObj owner;

            public InfoButtonHandler(SObj owner)
            {
                this.owner = owner;
            }

            public override void OnMouseDown(object sender, PInputEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    e.Handled = true;
                }
            }

            public override void OnClick(object sender, PInputEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    e.Handled = true;
                    owner.InfoRequested?.Invoke(owner, Control.MousePosition);
                }
            }

            public override void OnDoubleClick(object sender, PInputEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    e.Handled = true;
                }
            }
        }

        protected PPath CreateBreakLinkButton(BreakConnectionRequest request, float x, float y)
        {
            Pen normalPen = OutlinePen ?? Pens.Black;
            var button = PPath.CreateRectangle(0, 0, BreakLinkButtonSize, BreakLinkButtonSize, normalPen);
            button.Brush = TitleBoxBrush;
            button.Tag = SequenceGraphEditor.NonDraggableNodeTag;
            button.SetOffset(x, y);

            var label = new SText("×", BoxTextColor, shadows: false)
            {
                Pickable = false
            };
            label.SetOffset((BreakLinkButtonSize - label.Width) / 2f, (BreakLinkButtonSize - label.Height) / 2f - 1);
            button.AddChild(label);
            button.MouseEnter += (_, _) =>
            {
                if (!IsDraggingAnyLink)
                {
                    button.Pen = SelectedPen;
                }
            };
            button.MouseLeave += (_, _) => button.Pen = normalPen;
            button.AddInputEventListener(new BreakLinkButtonHandler(this, request));
            BreakLinkButtons.Add((request, button));
            return button;
        }

        private sealed class BreakLinkButtonHandler : PBasicInputEventHandler
        {
            private readonly SObj owner;
            private readonly BreakConnectionRequest request;

            public BreakLinkButtonHandler(SObj owner, BreakConnectionRequest request)
            {
                this.owner = owner;
                this.request = request;
            }

            public override void OnMouseDown(object sender, PInputEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    e.Handled = true;
                }
            }

            public override void OnClick(object sender, PInputEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    e.Handled = true;
                    owner.BreakConnectionRequested?.Invoke(request);
                }
            }

            public override void OnDoubleClick(object sender, PInputEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    e.Handled = true;
                }
            }
        }

        private string GetComment(PropertyCollection properties, out string bioConversationLabel)
        {
            string res = "";
            bioConversationLabel = null;

            void AppendParsedLine(string text)
            {
                if (string.IsNullOrWhiteSpace(text))
                {
                    return;
                }

                if (!string.IsNullOrWhiteSpace(res) && !res.EndsWith("\n", StringComparison.Ordinal))
                {
                    res += "\n";
                }

                res += text;
                if (!res.EndsWith("\n", StringComparison.Ordinal))
                {
                    res += "\n";
                }
            }

            var comments = properties.GetProp<ArrayProperty<StrProperty>>("m_aObjComment");
            if (comments != null)
            {
                foreach (StrProperty s in comments)
                {
                    res += s + "\n";
                }
            }

            if (Settings.SequenceEditor_ShowParsedInfo)
            {
                //Parse and show relevant info so user doesn't have to dig info file to find

                //I am sure there is a more efficient way to do this we will want to move to if we expand this feature
                switch (export.ClassName)
                {
                    case "SFXSeqCond_CheckCurrentMap":
                        res += $"Current map: {properties.GetProp<NameProperty>("MapName")?.Value.Instanced ?? "None"}";
                        break;
                    case "BioSeqAct_ScalarMathUnit":
                        var op = properties.GetProp<EnumProperty>("Operation");
                        if (op == null)
                        {
                            res += "Operation: OP_Add"; // is this right? The class doesn't define anything as default
                        }
                        else
                        {
                            res += $"Operation: {op.Value}";
                        }
                        break;
                    case "BioSeqAct_AreaTransition":
                        var newMap = properties.GetProp<NameProperty>("AreaName");
                        var startPoint = properties.GetProp<NameProperty>("startPoint");
                        string newText = "";
                        if (newMap != null)
                        {
                            newText += $"Map: {newMap.Value.Instanced}\n";
                        }
                        if (startPoint != null)
                        {
                            newText += $"Startpoint: {startPoint.Value.Instanced}";
                        }
                        res += newText;
                        break;
                    case "SeqAct_Delay":
                        var delayValue = properties.GetProp<FloatProperty>("Duration");
                        res += $"Delay: {delayValue?.Value ?? 1}s";
                        break;
                    case "SFXSeqAct_InitLoadingMovies":
                        if (properties.GetProp<ObjectProperty>(@"Movie")?.ResolveToEntry(export.FileRef) is ExportEntry movieExp)
                        {
                            var movieName = movieExp.GetProperty<StrProperty>("MovieName");
                            res += $"Movie: {movieName?.Value}";
                            if (properties.GetProp<ObjectProperty>(@"ScreenTip")?.ResolveToEntry(export.FileRef) is
                                ExportEntry tipExp)
                            {
                                var defaultTip = tipExp.GetProperty<StringRefProperty>(@"Default_Body");
                                int? defTipId = defaultTip?.Value;
                                if (defTipId != null)
                                {
                                    res += $"\nDefaultTip: {TLKManagerWPF.GlobalFindStrRefbyID(defTipId.Value, export.FileRef).WordWrap(40)}";
                                }
                            }
                        }

                        break;
                    case "SeqEvent_Touch":
                    case "BioSeqEvt_OnAttacked":
                    case "BioSeqEvt_OnCastAt":
                    case "SeqEvent_Death":
                        var originator = properties.GetProp<ObjectProperty>("Originator");
                        if (originator != null && originator.Value != 0)
                        {
                            res += $"Originator: {export.FileRef.GetEntry(originator.Value)?.InstancedFullPath}";
                        }
                        break;
                    case "SFXSeqAct_AIFactory2":
                        var sets = properties.GetProp<ArrayProperty<StructProperty>>("SpawnSets");
                        if (sets != null)
                        {
                            for (int i = 0; i < sets.Count; i++)
                            {
                                var types = sets[i].GetProp<ArrayProperty<ObjectProperty>>("Types");
                                if (types != null)
                                {
                                    res += $"SpawnSet {i}:\n";
                                    foreach (ObjectProperty v in types)
                                    {
                                        res += $"  {v.ResolveToEntry(export.FileRef)?.FullPath}\n";
                                    }
                                }
                            }
                        }
                        break;
                    case "SeqAct_ConsoleCommand":
                        var commands = properties.GetProp<ArrayProperty<StrProperty>>("Commands");
                        if (commands != null)
                        {
                            res += "Commands:\n";
                            foreach (StrProperty c in commands)
                            {
                                res += $"   {c.Value}\n";
                            }
                        }
                        break;
                    case "SeqAct_PlaySound":
                        var soundObjRef = properties.GetProp<ObjectProperty>("PlaySound");
                        if (soundObjRef != null)
                        {
                            res += export.FileRef.GetEntry(soundObjRef.Value)?.InstancedFullPath ?? "";
                        }
                        break;
                    case "BioSeqAct_SetWeapon":
                        //This might depend on game

                        //ME1:
                        var weaponEnum = properties.GetProp<EnumProperty>("eWeapon");
                        if (weaponEnum != null)
                        {
                            res += weaponEnum.Value;
                        }
                        break;
                    case "BioSeqAct_BlackScreen":
                        if (properties.GetProp<EnumProperty>("m_eBlackScreenAction") is { } blackScreenProp)
                        {
                            res += blackScreenProp.Value.Name.Split('_').Last();
                        }
                        break;
                    case "BioSeqVar_StoryManagerInt":
                        var intId = properties.GetProp<IntProperty>("m_nIndex");
                        if (intId != null)
                        {
                            res += PlotDatabases.FindPlotIntPathByID(intId, export.Game) ?? "";
                            res += "\n";
                        }
                        break;
                    case "BioSeqVar_StoryManagerFloat":
                        var floatId = properties.GetProp<IntProperty>("m_nIndex");
                        if (floatId != null)
                        {
                            res += PlotDatabases.FindPlotFloatPathByID(floatId, export.Game) ?? "";
                            res += "\n";
                        }
                        break;
                    case "BioSeqVar_StoryManagerStateId":
                    case "BioSeqVar_StoryManagerBool":
                        var boolId = properties.GetProp<IntProperty>("m_nIndex");
                        if (boolId != null)
                        {
                            res += PlotDatabases.FindPlotBoolPathByID(boolId, export.Game) ?? "";
                            res += "\n";
                        }
                        break;
                    case "SFXSeqAct_AwardGAWAsset":
                    case "SFXSeqAct_AwardGAWAsset_Silent":
                        var asset = properties.GetProp<StrProperty>("AssetName");
                        if (asset != null)
                        {
                            res += asset.ToString();
                            res += "\n";
                        }
                        break;
                    case "BioSeqAct_PMCheckConditional":
                        {
                            var index = properties.GetProp<IntProperty>("m_nIndex");
                            if (index != null)
                            {
                                res += PlotDatabases.FindPlotConditionalPathByID(index.Value, export.Game) ?? $"Conditional {index.Value}";
                                res += "\n";
                            }
                        }
                        break;
                    case "BioSeqAct_PMCheckState":
                        {
                            var index = properties.GetProp<IntProperty>("m_nIndex");
                            if (index != null)
                            {
                                res += PlotDatabases.FindPlotBoolPathByID(index.Value, export.Game) ?? $"Plot Bool {index.Value}";
                                res += "\n";
                            }
                        }
                        break;
                    case "BioSeqAct_PMExecuteConsequence":
                    case "BioSeqAct_PMExecuteTransition":
                        {
                            var index = properties.GetProp<IntProperty>("m_nIndex");
                            if (index != null)
                            {
                                res += PlotDatabases.FindPlotTransitionPathByID(index.Value, export.Game) ?? $"Transition {index.Value}";
                                res += "\n";
                            }
                        }
                        break;
                    case "SeqAct_WwisePostEvent":
                        {
                            var wwise = properties.GetProp<ObjectProperty>("WwiseObject");
                            if (wwise != null && wwise.ResolveToEntry(export.FileRef) is IEntry ientry)
                            {
                                res += ientry.InstancedFullPath + "\n";
                            }
                        }
                        break;
                    case "BioSeqAct_StartConversation":
                    case "SFXSeqAct_StartConversation":
                    case "SeqAct_StartConversation":
                    case "SFXSeqAct_StartAmbientConv":
                        {
                            var convProp = properties.GetProp<ObjectProperty>("Conv") ?? properties.GetProp<ObjectProperty>("m_oConv");
                            if (convProp != null && convProp.Value != 0 && export.FileRef.TryGetEntry(convProp.Value, out IEntry convEntry))
                            {
                                string convName = convEntry.ObjectName.Instanced;
                                AppendParsedLine(convName);
                                string convLabel = ConversationLabelService.GetDisplayLabel(export.Game, convName);
                                if (!string.IsNullOrWhiteSpace(convLabel))
                                {
                                    bioConversationLabel = convLabel;
                                }
                            }
                        }
                        break;
                    case "SeqVar_Object":
                        {
                            var objValue = properties.GetProp<ObjectProperty>("ObjValue");
                            if (objValue != null && objValue.Value != 0
                                && export.FileRef.TryGetEntry(objValue.Value, out IEntry targetEntry)
                                && string.Equals(targetEntry.ClassName, "BioConversation", StringComparison.OrdinalIgnoreCase))
                            {
                                string convLabel = ConversationLabelService.GetDisplayLabel(export.Game, targetEntry.ObjectName.Instanced);
                                if (!string.IsNullOrWhiteSpace(convLabel))
                                {
                                    bioConversationLabel = convLabel;
                                }
                            }
                        }
                        break;
                    case "Sequence":
                    case "PrefabSequence":
                    case "SequenceReference":
                        {
                            if (SequenceLabelService.TryResolveSequenceEntry(export, out IEntry seqEntry)
                                && ConversationLabelService.TryResolveConversationName(seqEntry, out _))
                            {
                                string convLabel = SequenceLabelService.GetUnifiedSubtitle(export);
                                if (!string.IsNullOrWhiteSpace(convLabel))
                                {
                                    bioConversationLabel = convLabel;
                                }
                            }
                            else
                            {
                                string seqLabel = SequenceLabelService.GetUnifiedSubtitle(export);
                                if (!string.IsNullOrWhiteSpace(seqLabel))
                                {
                                    AppendParsedLine(seqLabel.WordWrap(40));
                                }
                            }
                        }
                        break;
                }

                if (export.ClassName == "SFXSceneShopNodePlotCheck"
                    && properties.GetProp<IntProperty>("m_nIndex") is { } plotIndex)
                {
                    ESFXSSPlotVarType type = properties.GetProp<EnumProperty>("VarType")
                        .GetEnumValOrDefault(ESFXSSPlotVarType.PlotVar_Unset);

                    string plotPath = type switch
                    {
                        ESFXSSPlotVarType.PlotVar_Float => PlotDatabases.FindPlotFloatPathByID(plotIndex.Value, export.Game),
                        ESFXSSPlotVarType.PlotVar_State => PlotDatabases.FindPlotBoolPathByID(plotIndex.Value, export.Game),
                        ESFXSSPlotVarType.PlotVar_Int => PlotDatabases.FindPlotIntPathByID(plotIndex.Value, export.Game),
                        _ => null
                    };

                    AppendParsedLine(plotPath);
                }

                if (export.IsA("SFXSceneShopNodeScene"))
                {
                    ExportEntry linkedScene = SceneShopHelper.GetLinkedSceneGroup(export);
                    if (linkedScene != null)
                    {
                        AppendParsedLine(SceneShopHelper.FormatSceneGroupSubtitle(linkedScene, includeAttachedCount: false));
                    }
                }

                if (properties.GetProp<NameProperty>("m_nmKismetBoolVarName") is { Value.Name: not "None" } kisVarName)
                {
                    AppendParsedLine(kisVarName.Value.Instanced);
                }
            }
            return res;
        }

        protected static Color GetColor(VarTypes t)
        {
            return t switch
            {
                VarTypes.Int => IntColor,
                VarTypes.Float => FloatColor,
                VarTypes.Bool => BoolColor,
                VarTypes.Object => ObjectColor,
                VarTypes.MatineeData => InterpDataColor,
                VarTypes.String => StringColor,
                VarTypes.Vector => VectorColor,
                VarTypes.Rotator => RotatorColor,
                _ => _varLinkColor
            };
        }

        protected static VarTypes GetVarType(string s)
        {
            if (s.Contains("InterpData"))
                return VarTypes.MatineeData;
            if (s.Contains("Int"))
                return VarTypes.Int;
            if (s.Contains("Bool"))
                return VarTypes.Bool;
            if (s.Contains("Object") || s.Contains("Player"))
                return VarTypes.Object;
            if (s.Contains("Float"))
                return VarTypes.Float;
            if (s.Contains("StrRef"))
                return VarTypes.StrRef;
            if (s.Contains("String"))
                return VarTypes.String;
            if (s.Contains("Vector"))
                return VarTypes.Vector;
            if (s.Contains("Rotator"))
                return VarTypes.Rotator;
            return VarTypes.Extern;
        }

        public virtual void Dispose()
        {
            BreakConnectionRequested = null;
            InfoRequested = null;
            InfoButton = null;
            BreakLinkButtons.Clear();
            if (ReferenceEquals(DragTarget, this))
            {
                DragTarget = null;
            }
            initialProperties = null;
            g = null;
            Pcc = null;
            export = null;
        }
    }

    [DebuggerDisplay("SVar | #{UIndex}: {export.ObjectName.Instanced}")]
    public class SVar : SObj
    {
        public const float RADIUS = 30;

        public readonly List<VarEdge> Connections = new();
        public override IEnumerable<SeqEdEdge> Edges => Connections;
        internal VarTypes Type { get; private protected set; }
        protected SText val;
        protected PPath shape;
        protected PPath connectionHandle;
        protected VariableConnectionDragHandler variableConnectionDragHandler;
        internal PPath ConnectionHandle => connectionHandle;
        public string Value
        {
            get => val?.Text;
            set
            {
                if (val != null)
                {
                    val.Text = value;
                }
            }
        }

        protected SVar(ExportEntry entry, SequenceGraphEditor grapheditor, bool deferVisualBuild)
            : base(entry, grapheditor)
        {
            variableConnectionDragHandler = new VariableConnectionDragHandler(grapheditor, this);
            if (!deferVisualBuild)
            {
                BuildDefaultVisual();
            }
        }

        public SVar(ExportEntry entry, SequenceGraphEditor grapheditor)
            : base(entry, grapheditor)
        {
            variableConnectionDragHandler = new VariableConnectionDragHandler(grapheditor, this);
            BuildDefaultVisual();
        }

        private void BuildDefaultVisual()
        {
            PropertyCollection properties = initialProperties ?? export.GetProperties();
            initialProperties = null;
            string s = export.ObjectName;
            s = s.Replace("BioSeqVar_", "");
            s = s.Replace("SFXSeqVar_", "");
            s = s.Replace("SeqVar_", "");
            Type = GetVarType(s);

            // Non-SequenceVariable objects used as var-like references (e.g. SFXSceneGroup)
            if (Type == VarTypes.Extern && !export.IsA("SequenceVariable"))
            {
                Type = VarTypes.Object;
            }
            const float w = RADIUS * 2;
            const float h = RADIUS * 2;
            Color typeColor = GetColor(Type);
            OutlinePen = GetCachedPen(typeColor);
            shape = PPath.CreateEllipse(0, 0, w, h, OutlinePen);
            shape.Brush = NodeBrush;
            shape.Pickable = false;
            AddChild(shape);
            SetBounds(0, 0, w, h);
            val = new SText(GetValue(properties).Truncate(Settings.SequenceEditor_MaxVarStringLength, true))
            {
                Pickable = false,
                TextAlignment = StringAlignment.Center
            };
            val.SetBounds(
                w / 2 - val.Width / 2,
                h / 2 - val.Height / 2,
                val.Width,
                val.Height);
            AddChild(val);
            if (properties.GetProp<NameProperty>("VarName") is { } nameProp)
            {
                var varName = new SText(nameProp.Value.Instanced, Color.Red, false)
                {
                    Pickable = false,
                    TextAlignment = StringAlignment.Center,
                };
                varName.SetBounds(w / 2 - varName.Width / 2, h, varName.Width, varName.Height);
                AddChild(varName);
            }

            connectionHandle = PPath.CreateRectangle(w / 2 - 5, -5, 10, 10, OutlinePen);
            connectionHandle.Brush = GetCachedBrush(typeColor);
            connectionHandle.Tag = SequenceGraphEditor.NonDraggableNodeTag;
            connectionHandle.AddInputEventListener(variableConnectionDragHandler);
            connectionHandle.MouseEnter += ConnectionHandle_MouseEnter;
            AddChild(connectionHandle);
            AddChild(CreateInfoButton(0, 0));
            MouseEnter += OnMouseEnter;
            MouseLeave += OnMouseLeave;
        }

        protected sealed class VariableConnectionDragHandler : PDragEventHandler
        {
            private readonly SequenceGraphEditor graphEditor;
            private readonly SVar variable;
            private VarEdge activeEdge;

            public VariableConnectionDragHandler(SequenceGraphEditor graphEditor, SVar variable)
            {
                this.graphEditor = graphEditor;
                this.variable = variable;
                MinDragStartDistance = 4;
            }

            public override bool DoesAcceptEvent(PInputEventArgs e) =>
                e.IsMouseEvent && (e.Button == MouseButtons.Left || e.IsMouseEnterOrMouseLeave) && !e.Handled;

            protected override void OnStartDrag(object sender, PInputEventArgs e)
            {
                if (activeEdge != null)
                {
                    graphEditor.edgeLayer.RemoveChild(activeEdge);
                    activeEdge.PathReference?.Dispose();
                    activeEdge = null;
                }
                variable.MoveToBack();
                e.Handled = true;
                DragTarget = null;
                var dragger = (PNode)sender;
                activeEdge = new VarEdge
                {
                    Pen = GetCachedPen(GetColor(variable.Type)),
                    Start = dragger,
                    End = variable
                };
                graphEditor.addEdge(activeEdge);
                base.OnStartDrag(sender, e);
                draggingVarlinkFromVariable = true;
            }

            protected override void OnDrag(object sender, PInputEventArgs e)
            {
                base.OnDrag(sender, e);
                e.Handled = true;
                if (activeEdge != null)
                {
                    SequenceGraphEditor.UpdateEdge(activeEdge);
                }
            }

            protected override void OnEndDrag(object sender, PInputEventArgs e)
            {
                var dragger = (PNode)sender;
                dragger.SetOffset(0, 0);
                if (activeEdge != null)
                {
                    graphEditor.edgeLayer.RemoveChild(activeEdge);
                    activeEdge.PathReference?.Dispose();
                    activeEdge = null;
                }
                base.OnEndDrag(sender, e);
                draggingVarlinkFromVariable = false;
                if (DragTarget != null)
                {
                    PNode target = DragTarget;
                    SBox.RestoreVarLinkTargetPen(target);
                    DragTarget = null;
                    SBox.CreateVarlink(target, variable);
                }
            }
        }

        private string GetValue(PropertyCollection props)
        {
            const string unknownValue = "???";
            try
            {
                switch (Type)
                {
                    case VarTypes.Int:
                        if (export.ClassName == "BioSeqVar_StoryManagerInt")
                        {
                            if (props.GetProp<StrProperty>("m_sRefName") is StrProperty m_sRefName)
                            {
                                AppendToComment(m_sRefName);
                            }
                            if (props.GetProp<IntProperty>("m_nIndex") is IntProperty m_nIndex)
                            {
                                return "Plot Int\n#" + m_nIndex.Value;
                            }
                        }

                        if (export.ClassName == "SeqVar_RandomInt")
                        {
                            IntProperty minV = props.GetProp<IntProperty>("Min") ?? 0;
                            IntProperty maxV = props.GetProp<IntProperty>("Max") ?? 0;
                            return $"Rand({minV.Value},{maxV.Value})";
                        }
                        if (props.GetProp<IntProperty>("IntValue") is IntProperty intValue)
                        {
                            return intValue.Value.ToString();
                        }
                        return "0";
                    case VarTypes.Float:
                        if (export.ClassName == "BioSeqVar_StoryManagerFloat")
                        {
                            if (props.GetProp<StrProperty>("m_sRefName") is StrProperty m_sRefName)
                            {
                                AppendToComment(m_sRefName);
                            }
                            if (props.GetProp<IntProperty>("m_nIndex") is IntProperty m_nIndex)
                            {
                                return "Plot Float\n#" + m_nIndex.Value;
                            }
                        }

                        if (export.ClassName == "SeqVar_FloatList")
                        {
                            var floatList = props.GetProp<ArrayProperty<FloatProperty>>("FloatList") ?? new ArrayProperty<FloatProperty>("FloatList");
                            string text = $"FloatList: {floatList.Count} item (s)";
                            if (floatList.Count > 0)
                                text += $"\n0: {floatList[0].Value}";
                            if (floatList.Count > 1)
                                text += $"\n1: {floatList[1].Value}";
                            if (floatList.Count > 2)
                                text += "\n...";

                            return text;
                        }
                        if (props.GetProp<FloatProperty>("FloatValue") is FloatProperty floatValue)
                        {
                            return floatValue.Value.ToString();
                        }

                        if (export.ClassName == "SeqVar_RandomFloat" && props.GetProp<FloatProperty>("Min") is FloatProperty minVal &&
                            props.GetProp<FloatProperty>("Max") is FloatProperty maxVal)
                        {
                            return $"{minVal.Value}\nto\n{maxVal.Value}";
                        }
                        return "0.00";
                    case VarTypes.Bool:
                        if (export.ClassName == "BioSeqVar_StoryManagerBool")
                        {
                            if (props.GetProp<StrProperty>("m_sRefName") is StrProperty m_sRefName)
                            {
                                AppendToComment(m_sRefName);
                            }
                            if (props.GetProp<IntProperty>("m_nIndex") is IntProperty m_nIndex)
                            {
                                return "Plot Bool\n#" + m_nIndex.Value;
                            }
                        }
                        if (props.GetProp<IntProperty>("bValue") is IntProperty bValue)
                        {
                            return (bValue.Value == 1).ToString();
                        }
                        return "False";
                    case VarTypes.Object:
                        if (export.ClassName == "SeqVar_Player")
                            return "Player";
                        foreach (Property prop in props)
                        {
                            switch (prop)
                            {
                                case NameProperty nameProp when nameProp.Name == "m_sObjectTagToFind":
                                    return ActorTagLookup.FormatTag(nameProp.Value.Instanced, export.FileRef);
                                case StrProperty strProp when strProp.Name == "m_sObjectTagToFind":
                                    return ActorTagLookup.FormatTag(strProp.Value, export.FileRef);
                                case ObjectProperty objProp when objProp.Name == "ObjValue":
                                    {
                                        IEntry entry = Pcc.GetEntry(objProp.Value);
                                        if (entry == null) return unknownValue;
                                        if (entry is ExportEntry objValueExport && objValueExport.GetProperty<NameProperty>("Tag") is NameProperty tagProp && tagProp.Value != objValueExport.ObjectName)
                                        {
                                            return $"#{entry.UIndex}\n{entry.ObjectName.Instanced}\n{ActorTagLookup.FormatTag(tagProp.Value.Instanced, export.FileRef)}";
                                        }
                                        return $"#{entry.UIndex}\n{entry.ObjectName.Instanced}";
                                    }
                                case ArrayProperty<ObjectProperty> objList when objList.Name == "ObjList":
                                    {
                                        string text = $"ObjList: {objList.Count} item (s)";
                                        if (objList.Count > 0)
                                            text += $"\n0: {objList[0].ResolveToEntry(export.FileRef)?.ObjectName.Instanced}";
                                        if (objList.Count > 1)
                                            text += $"\n1: {objList[1].ResolveToEntry(export.FileRef)?.ObjectName.Instanced}";
                                        if (objList.Count > 2)
                                            text += "\n...";

                                        return text;
                                    }
                            }
                        }
                        // Non-SequenceVariable objects displayed as var nodes (e.g. SFXSceneGroup)
                        if (!export.IsA("SequenceVariable"))
                        {
                            return $"#{UIndex}\n{Export.ObjectName.Instanced}";
                        }
                        return unknownValue;
                    case VarTypes.StrRef:
                        foreach (Property prop in props)
                        {
                            if (prop.Name == "m_srValue" || prop.Name == "m_srStringID")
                            {
                                if (prop is StringRefProperty strRefProp)
                                {
                                    return TLKManagerWPF.GlobalFindStrRefbyID(strRefProp.Value, export.FileRef.Game, export.FileRef);
                                }
                                else if (prop is IntProperty intProp)
                                {
                                    return TLKManagerWPF.GlobalFindStrRefbyID(intProp.Value, export.FileRef.Game, export.FileRef);
                                }
                            }
                        }
                        return unknownValue;
                    case VarTypes.String:
                        return props.GetProp<StrProperty>("StrValue")?.Value ?? unknownValue;
                    case VarTypes.Extern:
                        foreach (Property prop in props)
                        {
                            switch (prop)
                            {
                                //Named Variable
                                case NameProperty nameProp when nameProp.Name == "FindVarName":
                                    return $"< {nameProp.Value.Instanced} >";
                                //SeqVar_Name
                                case NameProperty nameProp when nameProp.Name == "NameValue":
                                    return nameProp.Value.Instanced;
                                //External
                                case StrProperty strProp when strProp.Name == "VariableLabel":
                                    return $"Extern:\n{strProp.Value}";
                            }
                        }
                        return unknownValue;
                    case VarTypes.MatineeData:
                        return $"#{UIndex}\n{Export.ObjectName.Instanced}";
                    case VarTypes.Vector:
                        if (props.GetProp<StructProperty>("VectValue") is { } vecStruct)
                        {
                            return CommonStructs.GetVector3(vecStruct).ToString();
                        }
                        return unknownValue;
                    case VarTypes.Rotator:
                        if (props.GetProp<StructProperty>("m_Rotator") is { } rotStruct)
                        {
                            return CommonStructs.GetRotator(rotStruct).ToString();
                        }
                        return unknownValue;

                    default:
                        return unknownValue;
                }
            }
            catch (Exception)
            {
                return unknownValue;
            }
        }

        private void AppendToComment(string s)
        {
            comment.Text += s + "\n";
            PositionHeaderText();
        }

        private bool _isSelected;
        public override bool IsSelected
        {
            get => _isSelected;
            set
            {
                _isSelected = value;
                if (value)
                {
                    shape.Pen = SelectedPen;
                    MoveToFront();
                }
                else
                {
                    shape.Pen = OutlinePen;
                }
            }
        }

        public override bool Intersects(RectangleF bounds)
        {
            float cx = Math.Clamp(RADIUS, bounds.Left, bounds.Right);
            float cy = Math.Clamp(RADIUS, bounds.Top, bounds.Bottom);
            float dx = cx - RADIUS;
            float dy = cy - RADIUS;
            return dx * dx + dy * dy <= RADIUS * RADIUS;
        }

        protected void OnMouseEnter(object sender, PInputEventArgs e)
        {
            if (draggingVarlink)
            {
                shape.Pen = SelectedPen;
                DragTarget = this;
            }
        }

        protected void ConnectionHandle_MouseEnter(object sender, PInputEventArgs e)
        {
            if (draggingVarlink)
            {
                shape.Pen = SelectedPen;
                DragTarget = this;
            }
        }

        protected void OnMouseLeave(object sender, PInputEventArgs e)
        {
            if (draggingVarlink)
            {
                shape.Pen = IsSelected ? SelectedPen : OutlinePen;
                if (ReferenceEquals(DragTarget, this))
                {
                    DragTarget = null;
                }
            }
        }

        public override void Layout(float x, float y)
        {
            if (Connections.Count > 0 && BreakConnectionRequested != null)
            {
                AddChild(CreateBreakLinkButton(
                    new BreakConnectionRequest(this, SequenceConnectionKind.VariableIncoming, -1, "Variable"),
                    Width / 2f + 5 + BreakLinkButtonSpacing,
                    -BreakLinkButtonSize / 2f));
            }
            base.Layout(x, y);
        }

        public override void Dispose()
        {
            MouseEnter -= OnMouseEnter;
            MouseLeave -= OnMouseLeave;
            if (variableConnectionDragHandler != null && connectionHandle != null)
            {
                connectionHandle.RemoveInputEventListener(variableConnectionDragHandler);
                connectionHandle.MouseEnter -= ConnectionHandle_MouseEnter;
            }
            base.Dispose();
        }
    }

    [DebuggerDisplay("SSceneGroup | #{UIndex}: {export.ObjectName.Instanced}")]
    public sealed class SSceneGroup : SVar
    {
        public const int MaxVisibleInterpGroups = 6;
        private const float MinCardWidth = 175f;
        private const float MaxCardWidth = 310f;
        private const float HorizontalPadding = 8f;
        private const float RowVerticalPadding = 2f;
        private const float SwatchSize = 7f;
        private const float SwatchGap = 5f;

        private readonly List<ExportEntry> attachedInterpGroups;
        private readonly List<(RectangleF Bounds, ExportEntry InterpGroup)> interpGroupRows = [];
        private readonly PPath titleBox;

        public IReadOnlyList<ExportEntry> AttachedInterpGroups => attachedInterpGroups;

        public SSceneGroup(ExportEntry entry, SequenceGraphEditor grapheditor)
            : base(entry, grapheditor, deferVisualBuild: true)
        {
            PropertyCollection properties = initialProperties ?? entry.GetProperties();
            initialProperties = null;

            Type = VarTypes.Object;
            Color typeColor = GetColor(Type);
            OutlinePen = GetCachedPen(typeColor);

            attachedInterpGroups = SceneShopHelper.GetAttachedInterpGroups(entry);
            string groupName = SceneShopHelper.GetGroupName(entry);
            string titleText = !string.IsNullOrEmpty(groupName)
                ? $"#{UIndex} : {ActorTagLookup.FormatTag(groupName, entry.FileRef)}"
                : $"#{UIndex} : {entry.ObjectName.Instanced}";

            var subheaderParts = new List<string>();
            if (!string.IsNullOrEmpty(groupName))
            {
                subheaderParts.Add(entry.ObjectName.Instanced);
            }
            float? duration = SceneShopHelper.GetSceneGroupDuration(entry);
            if (duration.HasValue)
            {
                subheaderParts.Add($"{duration.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}s");
            }
            float? playRate = SceneShopHelper.GetSceneGroupPlayRate(entry);
            if (playRate.HasValue)
            {
                subheaderParts.Add($"x{playRate.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}");
            }
            subheaderParts.Add(attachedInterpGroups.Count == 1 ? "1 group" : $"{attachedInterpGroups.Count} groups");
            string subheaderText = string.Join(" · ", subheaderParts);

            val = new SText(titleText.Truncate(44, true), TitleColor, false)
            {
                Pickable = false
            };

            Color subColor = BoxTextColor;
            var subheaderNode = new SText(subheaderText.Truncate(48, true), subColor, false)
            {
                Pickable = false
            };

            int visibleCount = Math.Min(attachedInterpGroups.Count, MaxVisibleInterpGroups);
            var rowNodes = new List<(SText TextNode, Color SwatchColor, ExportEntry Group)>(visibleCount);
            float maxContentWidth = Math.Max(val.Width + InfoButtonSize + HorizontalPadding * 2 + 6,
                subheaderNode.Width + HorizontalPadding * 2);

            for (int i = 0; i < visibleCount; i++)
            {
                ExportEntry group = attachedInterpGroups[i];
                string gName = ActorTagLookup.FormatTag(SceneShopHelper.GetInterpGroupDisplayName(group), group.FileRef);
                string trackSummary = SceneShopHelper.GetInterpGroupTrackSummary(group);
                string rowLabel = $"#{group.UIndex} {gName} [{trackSummary}]".Truncate(46, true);
                var rowText = new SText(rowLabel, BoxTextColor, false)
                {
                    Pickable = false
                };
                Color swatchColor = ResolveGroupColor(group);
                rowNodes.Add((rowText, swatchColor, group));
                maxContentWidth = Math.Max(maxContentWidth, HorizontalPadding * 2 + SwatchSize + SwatchGap + rowText.Width);
            }

            SText footerNode = null;
            if (attachedInterpGroups.Count == 0)
            {
                footerNode = new SText("(No attached InterpGroups)", BoxTextColor, false)
                {
                    Pickable = false
                };
                maxContentWidth = Math.Max(maxContentWidth, footerNode.Width + HorizontalPadding * 2);
            }
            else if (attachedInterpGroups.Count > MaxVisibleInterpGroups)
            {
                int remaining = attachedInterpGroups.Count - MaxVisibleInterpGroups;
                footerNode = new SText($"+{remaining} more InterpGroup{(remaining == 1 ? "" : "s")}...", TitleColor, false)
                {
                    Pickable = false
                };
                maxContentWidth = Math.Max(maxContentWidth, footerNode.Width + HorizontalPadding * 2);
            }

            float cardWidth = Math.Clamp(maxContentWidth, MinCardWidth, MaxCardWidth);
            float headerHeight = Math.Max(InfoButtonSize + 6, val.Height + 6) + subheaderNode.Height + 4;

            float y = headerHeight + 5;
            foreach (var (textNode, _, group) in rowNodes)
            {
                float rowHeight = Math.Max(textNode.Height, SwatchSize + 2) + RowVerticalPadding;
                interpGroupRows.Add((new RectangleF(2, y - 1, cardWidth - 4, rowHeight), group));
                y += rowHeight;
            }

            if (footerNode != null)
            {
                y += footerNode.Height + 4;
            }

            float cardHeight = Math.Max(headerHeight + 22, y + 4);

            shape = PPath.CreateRectangle(0, 0, cardWidth, cardHeight);
            shape.Pen = OutlinePen;
            shape.Brush = NodeBrush;
            shape.Pickable = false;
            AddChild(shape);

            titleBox = PPath.CreateRectangle(0, 0, cardWidth, headerHeight);
            titleBox.Pen = OutlinePen;
            titleBox.Brush = TitleBoxBrush;
            titleBox.Pickable = false;
            AddChild(titleBox);

            // Optional GroupColor accent bar along the left edge of the header
            Color sceneAccent = ResolveGroupColor(entry, fallback: typeColor);
            var accentStrip = PPath.CreateRectangle(1, 1, 3, headerHeight - 2);
            accentStrip.Pen = null;
            accentStrip.Brush = GetCachedBrush(sceneAccent);
            accentStrip.Pickable = false;
            AddChild(accentStrip);

            AddChild(CreateInfoButton(6, 4));
            val.SetBounds(6 + InfoButtonSize + 4, 3, cardWidth - (6 + InfoButtonSize + 10), val.Height);
            AddChild(val);

            subheaderNode.SetBounds(HorizontalPadding, Math.Max(InfoButtonSize + 5, val.Height + 5), cardWidth - HorizontalPadding * 2, subheaderNode.Height);
            AddChild(subheaderNode);

            float rowY = headerHeight + 5;
            foreach (var (textNode, swatchColor, _) in rowNodes)
            {
                float rowHeight = Math.Max(textNode.Height, SwatchSize + 2) + RowVerticalPadding;
                var swatch = PPath.CreateEllipse(HorizontalPadding, rowY + (textNode.Height - SwatchSize) / 2f, SwatchSize, SwatchSize);
                swatch.Pen = null;
                swatch.Brush = GetCachedBrush(swatchColor);
                swatch.Pickable = false;
                AddChild(swatch);

                textNode.SetBounds(HorizontalPadding + SwatchSize + SwatchGap, rowY, cardWidth - (HorizontalPadding * 2 + SwatchSize + SwatchGap), textNode.Height);
                AddChild(textNode);
                rowY += rowHeight;
            }

            if (footerNode != null)
            {
                footerNode.SetBounds(HorizontalPadding, rowY + 1, cardWidth - HorizontalPadding * 2, footerNode.Height);
                AddChild(footerNode);
            }

            SetBounds(0, 0, cardWidth, cardHeight);

            connectionHandle = PPath.CreateRectangle(cardWidth / 2f - 5, -5, 10, 10, OutlinePen);
            connectionHandle.Brush = GetCachedBrush(typeColor);
            connectionHandle.Tag = SequenceGraphEditor.NonDraggableNodeTag;
            connectionHandle.AddInputEventListener(variableConnectionDragHandler);
            connectionHandle.MouseEnter += ConnectionHandle_MouseEnter;
            AddChild(connectionHandle);

            MouseEnter += OnMouseEnter;
            MouseLeave += OnMouseLeave;
        }

        public override bool IsSelected
        {
            get => base.IsSelected;
            set
            {
                base.IsSelected = value;
                if (titleBox != null)
                {
                    titleBox.Pen = value ? SelectedPen : OutlinePen;
                }
            }
        }

        public override bool Intersects(RectangleF bounds) => Bounds.IntersectsWith(bounds);

        public ExportEntry HitTestInterpGroup(PointF localPoint)
        {
            foreach (var (rowBounds, group) in interpGroupRows)
            {
                if (rowBounds.Contains(localPoint))
                {
                    return group;
                }
            }

            return null;
        }

        private static Color ResolveGroupColor(ExportEntry group, Color? fallback = null)
        {
            Color defaultColor = fallback ?? Color.FromArgb(222, 123, 26);
            if (group?.GetProperty<StructProperty>(SceneShopHelper.GroupColorPropertyName) is { } colorStruct)
            {
                Color color = CommonStructs.GetColor(colorStruct);
                if (color.A > 0 && (color.R > 25 || color.G > 25 || color.B > 25))
                {
                    return Color.FromArgb(255, color.R, color.G, color.B);
                }
            }

            return defaultColor;
        }
    }

    [DebuggerDisplay("SFrame | #{UIndex}: {export.ObjectName.Instanced}")]
    public sealed class SFrame : SObj
    {
        public SFrame(ExportEntry entry, SequenceGraphEditor grapheditor)
            : base(entry, grapheditor)
        {
            float w = 0;
            float h = 0;
            PropertyCollection props = initialProperties ?? export.GetProperties();
            initialProperties = null;
            foreach (Property prop in props)
            {
                if (prop.Name == "SizeX")
                {
                    w = prop as IntProperty;
                }
                if (prop.Name == "SizeY")
                {
                    h = prop as IntProperty;
                }
            }
            OutlinePen = GetCachedPen(Color.Black);
            PPath titleBox = MakeTitleBox(export.ObjectName.Instanced);
            var shape = PPath.CreateRectangle(0, -titleBox.Height, w, h + titleBox.Height, OutlinePen);
            shape.Brush = null;
            shape.Pickable = false;
            AddChild(shape);
            titleBox.TranslateBy(0, -titleBox.Height);
            AddChild(titleBox);
            PositionHeaderText(-titleBox.Height);
            Bounds = new RectangleF(0, -titleBox.Height, titleBox.Width, titleBox.Height);
        }

        public override void Dispose()
        {
            base.Dispose();
        }

        private PPath MakeTitleBox(string s)
        {
            s = $"#{UIndex} : {s}";
            var title = new SText(s, TitleColor, x: InfoButtonSize + 6, y: 3)
            {
                TextAlignment = StringAlignment.Center,
                ConstrainWidthToTextWidth = false,
                Pickable = false
            };
            title.Width += 20;
            float boxWidth = title.Width + InfoButtonSize + 10;
            var titleBox = PPath.CreateRectangle(0, 0, boxWidth, title.Height + 5, OutlinePen);
            titleBox.Brush = TitleBoxBrush;
            titleBox.AddChild(title);
            titleBox.AddChild(CreateInfoButton(4, (titleBox.Height - InfoButtonSize) / 2f));
            titleBox.Pickable = false;
            return titleBox;
        }
    }

    [DebuggerDisplay("SBox | #{UIndex}: {export.ObjectName.Instanced}")]
    public abstract class SBox : SObj
    {
        public override IEnumerable<SeqEdEdge> Edges
        {
            get
            {
                foreach (OutputLink l in Outlinks)
                    foreach (ActionEdge e in l.Edges) yield return e;
                foreach (VarLink l in Varlinks)
                    foreach (VarEdge e in l.Edges) yield return e;
                foreach (EventLink l in EventLinks)
                    foreach (EventEdge e in l.Edges) yield return e;
            }
        }

        protected static Brush OutputBrush => GetCachedBrush(ConnectionColor);

        public struct OutputLink
        {
            public PPath Node;
            public List<int> Links;
            public List<int> InputIndices;
            public List<int> RawLinkIndices;
            public string Desc;
            public List<ActionEdge> Edges;
            public int PropertyIndex;
        }

        public struct VarLink
        {
            public PPath Node;
            public List<int> Links;
            public string Desc;
            public List<VarEdge> Edges;
            public VarTypes Type;
            public int PropertyIndex;
        }

        public struct EventLink
        {
            public PPath Node;
            public List<int> Links;
            public string Desc;
            public List<EventEdge> Edges;
            public int PropertyIndex;
        }

        public struct InputLink
        {
            public PPath Node;
            public string Desc;
            public List<ActionEdge> Edges;
            public int Index;
            public bool HasName;
        }

        protected PPath TitleBox;
        protected PPath VarLinkBox;
        protected PPath OutLinkBox;
        public Action<ExportEntry, string> AddLinkEntryRequested;
        public Action<ExportEntry, string, int> EditLinkEntryRequested;
        public Action<ExportEntry, string, int> RemoveLinkEntryRequested;
        public readonly List<OutputLink> Outlinks = new();
        public readonly List<VarLink> Varlinks = new();
        public readonly List<EventLink> EventLinks = new();
        private readonly VarDragHandler varDragHandler;
        private readonly OutputDragHandler outputDragHandler;
        private readonly EventDragHandler eventDragHandler;
        public const float AddLinkButtonSize = 12;
        public const float AddLinkButtonSpacing = 4;
        private static readonly PointF[] DownwardTrianglePoly = { new(-4, 0), new(4, 0), new(0, 10) };
        protected static PPath CreateActionLinkBox() => PPath.CreateRectangle(0, -4, 10, 8);
        private static PPath CreateVarLinkBox(Pen pen) => PPath.CreateRectangle(-4, 0, 8, 10, pen);

        protected SBox(ExportEntry entry, SequenceGraphEditor grapheditor)
            : base(entry, grapheditor)
        {
            varDragHandler = new VarDragHandler(grapheditor, this);
            outputDragHandler = new OutputDragHandler(grapheditor, this);
            eventDragHandler = new EventDragHandler(grapheditor, this);
        }

        public override void CreateConnections(List<SAction> actions, List<SVar> vars, List<SEvent> events)
        {
            var actionMap = new Dictionary<int, SAction>(actions.Count);
            foreach (SAction a in actions) actionMap.TryAdd(a.UIndex, a);
            var varMap = new Dictionary<int, SVar>(vars.Count);
            foreach (SVar v in vars) varMap.TryAdd(v.UIndex, v);
            var eventMap = new Dictionary<int, SEvent>(events.Count);
            foreach (SEvent ev in events) eventMap.TryAdd(ev.UIndex, ev);
            CreateConnections(actionMap, varMap, eventMap);
        }

        public override void CreateConnections(Dictionary<int, SAction> actions, Dictionary<int, SVar> vars, Dictionary<int, SEvent> events)
        {
            Pen connectionPen = GetCachedPen(ConnectionColor);
            Pen eventPen = GetCachedPen(EventColor);

            foreach (OutputLink outLink in Outlinks)
            {
                for (int j = 0; j < outLink.Links.Count; j++)
                {
                    if (actions.TryGetValue(outLink.Links[j], out SAction destAction))
                    {
                        PPath p1 = outLink.Node;
                        var edge = new ActionEdge
                        {
                            Pen = connectionPen,
                            Start = p1,
                            End = destAction,
                            Originator = this,
                            InputIndex = outLink.InputIndices[j],
                            SourceConnectionIndex = outLink.RawLinkIndices != null ? outLink.RawLinkIndices[j] : j
                        };
                        p1.Tag ??= new List<ActionEdge>();
                        ((List<ActionEdge>)p1.Tag).Add(edge);
                        destAction.InputEdges.Add(edge);
                        g.addEdge(edge, updateGeometry: false);
                        outLink.Edges.Add(edge);
                    }
                }
            }
            foreach (VarLink varLink in Varlinks)
            {
                for (int linkIndex = 0; linkIndex < varLink.Links.Count; linkIndex++)
                {
                    int link = varLink.Links[linkIndex];
                    if (vars.TryGetValue(link, out SVar destVar))
                    {
                        PPath p1 = varLink.Node;
                        var edge = new VarEdge
                        {
                            Pen = GetCachedPen(GetColor(destVar.Type)),
                            Start = p1,
                            End = destVar.ConnectionHandle,
                            Originator = this,
                            SourceConnectionIndex = linkIndex
                        };
                        p1.Tag ??= new List<VarEdge>();
                        ((List<VarEdge>)p1.Tag).Add(edge);
                        destVar.Connections.Add(edge);
                        g.addEdge(edge, updateGeometry: false);
                        varLink.Edges.Add(edge);
                    }
                }
            }
            foreach (EventLink eventLink in EventLinks)
            {
                for (int linkIndex = 0; linkIndex < eventLink.Links.Count; linkIndex++)
                {
                    int link = eventLink.Links[linkIndex];
                    if (events.TryGetValue(link, out SEvent destEvent))
                    {
                        PPath p1 = eventLink.Node;
                        var edge = new EventEdge
                        {
                            Pen = eventPen,
                            Start = p1,
                            End = destEvent,
                            Originator = this,
                            SourceConnectionIndex = linkIndex
                        };
                        p1.Tag ??= new List<EventEdge>();
                        ((List<EventEdge>)p1.Tag).Add(edge);
                        destEvent.Connections.Add(edge);
                        g.addEdge(edge, updateGeometry: false);
                        eventLink.Edges.Add(edge);
                    }
                }
            }
        }

        protected float GetTitleBox(string s, float w)
        {
            s = $"#{UIndex} : {s}";
            var title = new SText(s, TitleColor, x: InfoButtonSize + 6, y: 3)
            {
                TextAlignment = StringAlignment.Center,
                ConstrainWidthToTextWidth = false,
                Pickable = false
            };
            if (title.Width + InfoButtonSize + 26 > w)
            {
                w = title.Width + InfoButtonSize + 26;
            }
            title.Width = w - (InfoButtonSize + 10);
            TitleBox = PPath.CreateRectangle(0, 0, w, title.Height + 5, OutlinePen);
            TitleBox.Brush = TitleBoxBrush;
            TitleBox.AddChild(title);
            TitleBox.AddChild(CreateInfoButton(4, (TitleBox.Height - InfoButtonSize) / 2f));
            TitleBox.Pickable = false;
            return w;
        }

        protected bool SupportsNamedLinkEntry(string propertyName)
        {
            return !export.IsA("SFXSceneShopNode")
                   && GlobalUnrealObjectInfo.GetPropertyInfo(Pcc.Game, propertyName, export.ClassName) != null;
        }

        protected PPath CreateAddLinkButton(string propertyName, float x, float y)
        {
            var button = PPath.CreateRectangle(0, 0, AddLinkButtonSize, AddLinkButtonSize, OutlinePen);
            button.Brush = TitleBoxBrush;
            button.Tag = SequenceGraphEditor.NonDraggableNodeTag;
            button.SetOffset(x, y);

            var label = new SText("+", BoxTextColor, shadows: false)
            {
                Pickable = false
            };
            label.SetOffset((AddLinkButtonSize - label.Width) / 2, (AddLinkButtonSize - label.Height) / 2 - 1);
            button.AddChild(label);
            button.AddInputEventListener(new AddLinkButtonHandler(this, propertyName));
            return button;
        }

        protected void AttachEditLinkHandler(PNode node, string propertyName, int linkIndex)
        {
            if (node == null || export.IsA("SFXSceneShopNode"))
            {
                return;
            }

            node.AddInputEventListener(new EditLinkButtonHandler(this, propertyName, linkIndex));
        }

        protected void AttachRemoveLinkHandler(PNode node, string propertyName, int linkIndex)
        {
            if (node == null || export.IsA("SFXSceneShopNode"))
            {
                return;
            }

            node.AddInputEventListener(new RemoveLinkButtonHandler(this, propertyName, linkIndex));
        }

        protected void GetVarLinks(PropertyCollection properties)
        {
            var varLinksProp = properties.GetProp<ArrayProperty<StructProperty>>("VariableLinks");
            if (varLinksProp != null)
            {
                for (int propIdx = 0; propIdx < varLinksProp.Count; propIdx++)
                {
                    StructProperty prop = varLinksProp[propIdx];
                    PropertyCollection props = prop.Properties;
                    var linkedVars = props.GetProp<ArrayProperty<ObjectProperty>>("LinkedVariables");
                    if (linkedVars != null)
                    {
                        int expectedTypeIdx = props.GetProp<ObjectProperty>("ExpectedType")?.Value ?? 0;
                        var l = new VarLink
                        {
                            Links = new List<int>(linkedVars.Count),
                            Edges = new List<VarEdge>(),
                            Desc = props.GetProp<StrProperty>("LinkDesc")?.Value ?? string.Empty,
                            Type = GetVarType(Pcc.getObjectName(expectedTypeIdx)),
                            PropertyIndex = propIdx
                        };

                        foreach (ObjectProperty objProp in linkedVars)
                        {
                            l.Links.Add(objProp.Value);
                        }
                        PPath dragger;
                        Color typeColor = GetColor(l.Type);
                        Pen varPen = GetCachedPen(typeColor);
                        if (props.GetProp<BoolProperty>("bWriteable")?.Value == true)
                        {
                            l.Node = PPath.CreatePolygon(DownwardTrianglePoly, varPen);
                            dragger = PPath.CreatePolygon(DownwardTrianglePoly, varPen);
                        }
                        else
                        {
                            l.Node = CreateVarLinkBox(varPen);
                            dragger = CreateVarLinkBox(varPen);
                        }
                        l.Node.Brush = GetCachedBrush(typeColor);
                        l.Node.Pickable = false;
                        dragger.Brush = MostlyTransparentBrush;
                        dragger.SetBounds(l.Node.X, l.Node.Y, dragger.Width, dragger.Height);
                        dragger.AddInputEventListener(varDragHandler);
                        dragger.MouseEnter += ReverseVarLinkTarget_MouseEnter;
                        dragger.MouseLeave += (sender, e) => ReverseLinkTarget_MouseLeave(sender, e, varPen);
                        AttachEditLinkHandler(dragger, "VariableLinks", propIdx);
                        AttachRemoveLinkHandler(dragger, "VariableLinks", propIdx);
                        l.Node.AddChild(dragger);
                        Varlinks.Add(l);
                    }
                }
            }
            else if (export.IsA("SFXSceneShopNode"))
            {
                // SFXSceneShopNode subclasses use object properties as variable-like references
                GetSFXSceneShopNodeVarLinks(properties);
            }
        }

        private void GetSFXSceneShopNodeVarLinks(PropertyCollection properties)
        {
            // m_pLinkedScene on SFXSceneShopNodeScene points to an SFXSceneGroup (which is an InterpGroup)
            // Always show the var link box so users can drag connections even when unlinked
            if (export.IsA("SFXSceneShopNodeScene"))
            {
                var linkedScene = properties.GetProp<ObjectProperty>("m_pLinkedScene");
                int linkedUIndex = linkedScene is { Value: not 0 } ? linkedScene.Value : 0;
                CreateSFXSceneShopVarLink("Scene", linkedUIndex, VarTypes.Object);
            }
        }

        private void CreateSFXSceneShopVarLink(string desc, int linkedUIndex, VarTypes type)
        {
            var l = new VarLink
            {
                Links = linkedUIndex != 0 ? new List<int> { linkedUIndex } : new List<int>(),
                Edges = new List<VarEdge>(),
                Desc = desc,
                Type = type,
                PropertyIndex = Varlinks.Count
            };
            Color typeColor = GetColor(l.Type);
            Pen varPen = GetCachedPen(typeColor);
            l.Node = CreateVarLinkBox(varPen);
            l.Node.Brush = GetCachedBrush(typeColor);
            l.Node.Pickable = false;
            PPath dragger = CreateVarLinkBox(varPen);
            dragger.Brush = MostlyTransparentBrush;
            dragger.SetBounds(l.Node.X, l.Node.Y, dragger.Width, dragger.Height);
            dragger.AddInputEventListener(varDragHandler);
            dragger.MouseEnter += ReverseVarLinkTarget_MouseEnter;
            dragger.MouseLeave += (sender, e) => ReverseLinkTarget_MouseLeave(sender, e, varPen);
            l.Node.AddChild(dragger);
            Varlinks.Add(l);
        }

        protected void GetEventLinks(PropertyCollection properties)
        {
            var eventLinksProp = properties.GetProp<ArrayProperty<StructProperty>>("EventLinks");
            if (eventLinksProp != null)
            {
                Pen eventPen = GetCachedPen(EventColor);
                SolidBrush eventBrush = GetCachedBrush(EventColor);
                for (int propIdx = 0; propIdx < eventLinksProp.Count; propIdx++)
                {
                    StructProperty prop = eventLinksProp[propIdx];
                    PropertyCollection props = prop.Properties;
                    var linkedEvents = props.GetProp<ArrayProperty<ObjectProperty>>("LinkedEvents");
                    if (linkedEvents != null)
                    {
                        var l = new EventLink
                        {
                            Links = new List<int>(linkedEvents.Count),
                            Edges = new List<EventEdge>(),
                            Desc = props.GetProp<StrProperty>("LinkDesc")?.Value ?? string.Empty,
                            Node = CreateVarLinkBox(eventPen),
                            PropertyIndex = propIdx
                        };
                        l.Node.Brush = eventBrush;
                        l.Node.Pickable = false;
                        foreach (ObjectProperty objProp in linkedEvents)
                        {
                            l.Links.Add(objProp.Value);
                        }
                        PPath dragger = CreateVarLinkBox(eventPen);
                        dragger.Brush = MostlyTransparentBrush;
                        dragger.SetBounds(l.Node.X, l.Node.Y, dragger.Width, dragger.Height);
                        dragger.AddInputEventListener(eventDragHandler);
                        dragger.MouseEnter += ReverseEventLinkTarget_MouseEnter;
                        dragger.MouseLeave += (sender, e) => ReverseLinkTarget_MouseLeave(sender, e, eventPen);
                        l.Node.AddChild(dragger);
                        EventLinks.Add(l);
                    }
                }
            }
        }

        protected void GetOutputLinks(PropertyCollection properties)
        {
            var outLinksProp = properties.GetProp<ArrayProperty<StructProperty>>("OutputLinks");
            if (outLinksProp != null)
            {
                for (int propIdx = 0; propIdx < outLinksProp.Count; propIdx++)
                {
                    StructProperty prop = outLinksProp[propIdx];
                    PropertyCollection props = prop.Properties;
                    var linksProp = props.GetProp<ArrayProperty<StructProperty>>("Links");
                    if (linksProp != null)
                    {
                        var l = new OutputLink
                        {
                            Links = new List<int>(linksProp.Count),
                            InputIndices = new List<int>(linksProp.Count),
                            Edges = new List<ActionEdge>(),
                            Desc = props.GetProp<StrProperty>("LinkDesc")?.Value ?? string.Empty,
                            PropertyIndex = propIdx
                        };
                        foreach (StructProperty outputInputLink in linksProp)
                        {
                            l.Links.Add(outputInputLink.GetProp<ObjectProperty>("LinkedOp")?.Value ?? 0);
                            l.InputIndices.Add(outputInputLink.GetProp<IntProperty>("InputLinkIdx")?.Value ?? 0);
                        }
                        l.Node = CreateActionLinkBox();
                        l.Node.Brush = OutputBrush;
                        l.Node.Pickable = false;
                        PPath dragger = CreateActionLinkBox();
                        dragger.Brush = MostlyTransparentBrush;
                        dragger.SetBounds(l.Node.X, l.Node.Y, dragger.Width, dragger.Height);
                        dragger.AddInputEventListener(outputDragHandler);
                        dragger.MouseEnter += ReverseOutputLinkTarget_MouseEnter;
                        Pen normalPen = l.Node.Pen ?? Pens.Black;
                        dragger.MouseLeave += (sender, e) => ReverseLinkTarget_MouseLeave(sender, e, normalPen);
                        AttachEditLinkHandler(dragger, "OutputLinks", propIdx);
                        AttachRemoveLinkHandler(dragger, "OutputLinks", propIdx);
                        l.Node.AddChild(dragger);
                        Outlinks.Add(l);
                    }
                }
            }
            else if (export.IsA("SFXSceneShopNode"))
            {
                // SFXSceneShopNode uses m_aOutputPins instead of OutputLinks
                var outputPins = properties.GetProp<ArrayProperty<StructProperty>>("m_aOutputPins");
                if (outputPins != null)
                {
                    for (int pinIdx = 0; pinIdx < outputPins.Count; pinIdx++)
                    {
                        StructProperty pin = outputPins[pinIdx];
                        var l = new OutputLink
                        {
                            Links = new List<int>(),
                            InputIndices = new List<int>(),
                            RawLinkIndices = new List<int>(),
                            Edges = new List<ActionEdge>(),
                            Desc = pin.GetProp<StrProperty>("sLinkName")?.Value ?? "Pin",
                            PropertyIndex = pinIdx
                        };
                        var pinLinks = pin.GetProp<ArrayProperty<StructProperty>>("aLinks");
                        if (pinLinks != null)
                        {
                            for (int rawLinkIdx = 0; rawLinkIdx < pinLinks.Count; rawLinkIdx++)
                            {
                                StructProperty pinLink = pinLinks[rawLinkIdx];
                                var linkedNode = pinLink.GetProp<ObjectProperty>("pLinkedNode");
                                var linkedIndex = pinLink.GetProp<IntProperty>("nLinkedIndex");
                                if (linkedNode != null)
                                {
                                    l.Links.Add(linkedNode.Value);
                                    l.InputIndices.Add(linkedIndex?.Value ?? 0);
                                    l.RawLinkIndices.Add(rawLinkIdx);
                                }
                            }
                        }
                        l.Node = CreateActionLinkBox();
                        l.Node.Brush = OutputBrush;
                        l.Node.Pickable = false;
                        PPath dragger = CreateActionLinkBox();
                        dragger.Brush = MostlyTransparentBrush;
                        dragger.SetBounds(l.Node.X, l.Node.Y, dragger.Width, dragger.Height);
                        dragger.AddInputEventListener(outputDragHandler);
                        dragger.MouseEnter += ReverseOutputLinkTarget_MouseEnter;
                        Pen normalPen = l.Node.Pen ?? Pens.Black;
                        dragger.MouseLeave += (sender, e) => ReverseLinkTarget_MouseLeave(sender, e, normalPen);
                        AttachEditLinkHandler(dragger, "OutputLinks", pinIdx);
                        AttachRemoveLinkHandler(dragger, "OutputLinks", pinIdx);
                        l.Node.AddChild(dragger);
                        Outlinks.Add(l);
                    }
                }
            }
        }

        private sealed class OutputDragHandler : PDragEventHandler
        {
            private readonly SequenceGraphEditor graphEditor;
            private readonly SBox sObj;
            private ActionEdge activeEdge;

            public OutputDragHandler(SequenceGraphEditor graph, SBox obj)
            {
                graphEditor = graph;
                sObj = obj;
                MinDragStartDistance = 4;
            }
            public override bool DoesAcceptEvent(PInputEventArgs e)
            {
                return e.IsMouseEvent && (e.Button == MouseButtons.Left || e.IsMouseEnterOrMouseLeave) && !e.Handled;
            }

            protected override void OnStartDrag(object sender, PInputEventArgs e)
            {
                if (activeEdge != null)
                {
                    graphEditor.edgeLayer.RemoveChild(activeEdge);
                    activeEdge.PathReference?.Dispose();
                    activeEdge = null;
                }
                sObj.MoveToBack();
                e.Handled = true;
                DragTarget = null;
                PNode p1 = ((PNode)sender).Parent;
                PNode p2 = (PNode)sender;
                activeEdge = new ActionEdge
                {
                    Pen = GetCachedPen(ConnectionColor),
                    Start = p1,
                    End = p2,
                    Originator = sObj
                };
                graphEditor.addEdge(activeEdge);
                base.OnStartDrag(sender, e);
                draggingOutlink = true;
            }

            protected override void OnDrag(object sender, PInputEventArgs e)
            {
                base.OnDrag(sender, e);
                e.Handled = true;
                if (activeEdge != null)
                {
                    SequenceGraphEditor.UpdateEdge(activeEdge);
                }
            }

            protected override void OnEndDrag(object sender, PInputEventArgs e)
            {
                ((PNode)sender).SetOffset(0, 0);
                if (activeEdge != null)
                {
                    graphEditor.edgeLayer.RemoveChild(activeEdge);
                    activeEdge.PathReference?.Dispose();
                    activeEdge = null;
                }
                base.OnEndDrag(sender, e);
                draggingOutlink = false;
                if (DragTarget != null)
                {
                    CreateOutlink(((PPath)sender).Parent, DragTarget);
                    DragTarget = null;
                }
            }
        }

        private sealed class RemoveLinkButtonHandler : PBasicInputEventHandler
        {
            private readonly SBox owner;
            private readonly string propertyName;
            private readonly int linkIndex;

            public RemoveLinkButtonHandler(SBox owner, string propertyName, int linkIndex)
            {
                this.owner = owner;
                this.propertyName = propertyName;
                this.linkIndex = linkIndex;
            }

            public override void OnMouseDown(object sender, PInputEventArgs e)
            {
                if (e.Button == MouseButtons.Right)
                {
                    e.Handled = true;
                    owner.RemoveLinkEntryRequested?.Invoke(owner.export, propertyName, linkIndex);
                }
            }
        }

        private sealed class EditLinkButtonHandler : PBasicInputEventHandler
        {
            private readonly SBox owner;
            private readonly string propertyName;
            private readonly int linkIndex;

            public EditLinkButtonHandler(SBox owner, string propertyName, int linkIndex)
            {
                this.owner = owner;
                this.propertyName = propertyName;
                this.linkIndex = linkIndex;
            }

            public override void OnDoubleClick(object sender, PInputEventArgs e)
            {
                e.Handled = true;
                if (e.Button == MouseButtons.Left)
                {
                    owner.EditLinkEntryRequested?.Invoke(owner.export, propertyName, linkIndex);
                }
            }
        }

        private sealed class VarDragHandler : PDragEventHandler
        {
            private readonly SequenceGraphEditor graphEditor;
            private readonly SBox sObj;
            private VarEdge activeEdge;

            public VarDragHandler(SequenceGraphEditor graph, SBox obj)
            {
                graphEditor = graph;
                sObj = obj;
                MinDragStartDistance = 4;
            }

            public override bool DoesAcceptEvent(PInputEventArgs e)
            {
                return e.IsMouseEvent && (e.Button == MouseButtons.Left || e.IsMouseEnterOrMouseLeave) && !e.Handled;
            }

            protected override void OnStartDrag(object sender, PInputEventArgs e)
            {
                if (activeEdge != null)
                {
                    graphEditor.edgeLayer.RemoveChild(activeEdge);
                    activeEdge.PathReference?.Dispose();
                    activeEdge = null;
                }
                sObj.MoveToBack();
                e.Handled = true;
                DragTarget = null;
                PNode p1 = ((PNode)sender).Parent;
                PNode p2 = (PNode)sender;
                activeEdge = new VarEdge
                {
                    Pen = p1 is PPath parentPath ? parentPath.Pen : GetCachedPen(VarLinkColor),
                    Start = p1,
                    End = p2,
                    Originator = sObj
                };
                graphEditor.addEdge(activeEdge);
                base.OnStartDrag(sender, e);
                draggingVarlink = true;
            }

            protected override void OnDrag(object sender, PInputEventArgs e)
            {
                base.OnDrag(sender, e);
                e.Handled = true;
                if (activeEdge != null)
                {
                    SequenceGraphEditor.UpdateEdge(activeEdge);
                }
            }

            protected override void OnEndDrag(object sender, PInputEventArgs e)
            {
                ((PNode)sender).SetOffset(0, 0);
                if (activeEdge != null)
                {
                    graphEditor.edgeLayer.RemoveChild(activeEdge);
                    activeEdge.PathReference?.Dispose();
                    activeEdge = null;
                }
                base.OnEndDrag(sender, e);
                draggingVarlink = false;
                if (DragTarget is SVar targetVar)
                {
                    CreateVarlink(((PPath)sender).Parent, targetVar);
                    DragTarget = null;
                }
            }
        }

        private sealed class EventDragHandler : PDragEventHandler
        {
            private readonly SequenceGraphEditor graphEditor;
            private readonly SBox sObj;
            private EventEdge activeEdge;

            public EventDragHandler(SequenceGraphEditor graph, SBox obj)
            {
                graphEditor = graph;
                sObj = obj;
                MinDragStartDistance = 4;
            }

            public override bool DoesAcceptEvent(PInputEventArgs e)
            {
                return e.IsMouseEvent && (e.Button == MouseButtons.Left || e.IsMouseEnterOrMouseLeave) && !e.Handled;
            }

            protected override void OnStartDrag(object sender, PInputEventArgs e)
            {
                if (activeEdge != null)
                {
                    graphEditor.edgeLayer.RemoveChild(activeEdge);
                    activeEdge.PathReference?.Dispose();
                    activeEdge = null;
                }
                sObj.MoveToBack();
                e.Handled = true;
                DragTarget = null;
                PNode p1 = ((PNode)sender).Parent;
                PNode p2 = (PNode)sender;
                activeEdge = new EventEdge
                {
                    Pen = GetCachedPen(EventColor),
                    Start = p1,
                    End = p2,
                    Originator = sObj
                };
                graphEditor.addEdge(activeEdge);
                base.OnStartDrag(sender, e);
                draggingEventlink = true;
            }

            protected override void OnDrag(object sender, PInputEventArgs e)
            {
                base.OnDrag(sender, e);
                e.Handled = true;
                if (activeEdge != null)
                {
                    SequenceGraphEditor.UpdateEdge(activeEdge);
                }
            }

            protected override void OnEndDrag(object sender, PInputEventArgs e)
            {
                ((PNode)sender).SetOffset(0, 0);
                if (activeEdge != null)
                {
                    graphEditor.edgeLayer.RemoveChild(activeEdge);
                    activeEdge.PathReference?.Dispose();
                    activeEdge = null;
                }
                base.OnEndDrag(sender, e);
                draggingEventlink = false;
                if (DragTarget is SEvent targetEvent)
                {
                    targetEvent.SetHoverHighlight(false);
                    CreateEventlink(((PPath)sender).Parent, targetEvent);
                    DragTarget = null;
                }
            }
        }

        private sealed class AddLinkButtonHandler : PBasicInputEventHandler
        {
            private readonly SBox owner;
            private readonly string propertyName;

            public AddLinkButtonHandler(SBox owner, string propertyName)
            {
                this.owner = owner;
                this.propertyName = propertyName;
            }

            public override void OnMouseDown(object sender, PInputEventArgs e)
            {
                e.Handled = true;
            }

            public override void OnClick(object sender, PInputEventArgs e)
            {
                e.Handled = true;
                if (e.Button == MouseButtons.Left)
                {
                    owner.AddLinkEntryRequested?.Invoke(owner.export, propertyName);
                }
            }
        }

        private static void ReverseOutputLinkTarget_MouseEnter(object sender, PInputEventArgs e)
        {
            if (draggingInputlink && sender is PNode { Parent: PPath linkNode })
            {
                linkNode.Pen = SelectedPen;
                DragTarget = linkNode;
            }
        }

        private static void ReverseVarLinkTarget_MouseEnter(object sender, PInputEventArgs e)
        {
            if (draggingVarlinkFromVariable && sender is PNode { Parent: PPath linkNode })
            {
                linkNode.Pen = SelectedPen;
                DragTarget = linkNode;
            }
        }

        private static void ReverseEventLinkTarget_MouseEnter(object sender, PInputEventArgs e)
        {
            if (draggingEventlinkFromEvent && sender is PNode { Parent: PPath linkNode })
            {
                linkNode.Pen = SelectedPen;
                DragTarget = linkNode;
            }
        }

        private static void ReverseLinkTarget_MouseLeave(object sender, PInputEventArgs e, Pen normalPen)
        {
            if ((draggingInputlink || draggingVarlinkFromVariable || draggingEventlinkFromEvent)
                && sender is PNode { Parent: PPath linkNode })
            {
                linkNode.Pen = normalPen;
                if (ReferenceEquals(DragTarget, linkNode))
                {
                    DragTarget = null;
                }
            }
        }

        internal static void RestoreVarLinkTargetPen(PNode target)
        {
            var owner = target?.Parent?.Parent?.Parent as SBox;
            if (owner == null)
            {
                return;
            }

            foreach (VarLink link in owner.Varlinks)
            {
                if (ReferenceEquals(link.Node, target))
                {
                    ((PPath)target).Pen = GetCachedPen(GetColor(link.Type));
                    return;
                }
            }
        }

        internal static void CreateOutlink(PNode n1, PNode n2)
        {
            var start = (SBox)n1.Parent.Parent.Parent;
            var end = (SAction)n2.Parent.Parent.Parent;
            int outputIndex = -1;
            for (int i = 0; i < start.Outlinks.Count; i++)
            {
                OutputLink l = start.Outlinks[i];
                if (l.Node == n1)
                {
                    outputIndex = i;
                    break;
                }
            }
            if (outputIndex < 0)
                return;
            int inputIndex = -1;
            foreach (InputLink l in end.InLinks)
            {
                if (l.Node == n2)
                {
                    inputIndex = l.Index;
                }
            }
            if (inputIndex == -1)
                return;
            OutputLink outputLink = start.Outlinks[outputIndex];
            for (int i = 0; i < outputLink.Links.Count; i++)
            {
                if (outputLink.Links[i] == end.UIndex && outputLink.InputIndices[i] == inputIndex)
                    return;
            }
            int propIndex = outputLink.PropertyIndex;
            if (start.export.IsA("SFXSceneShopNode"))
            {
                CreateSFXSceneShopOutlink(start.export, propIndex, end.export, inputIndex);
            }
            else if (start.export.GetProperty<ArrayProperty<StructProperty>>("OutputLinks") is { } outputLinks
                     && propIndex >= 0 && propIndex < outputLinks.Count)
            {
                var links = outputLinks[propIndex].GetProp<ArrayProperty<StructProperty>>("Links")
                            ?? new ArrayProperty<StructProperty>("Links");
                links.Add(new StructProperty("SeqOpOutputInputLink", false,
                    new ObjectProperty(end.export, "LinkedOp"),
                    new IntProperty(inputIndex, "InputLinkIdx")));
                outputLinks[propIndex].Properties.AddOrReplaceProp(links);
                start.export.WriteProperty(outputLinks);
            }
        }

        private static void CreateSFXSceneShopOutlink(ExportEntry source, int outputIndex, ExportEntry destExport, int inputIndex)
        {
            var outputPins = source.GetProperty<ArrayProperty<StructProperty>>("m_aOutputPins");
            if (outputPins != null && outputIndex >= 0 && outputIndex < outputPins.Count)
            {
                StructProperty pin = outputPins[outputIndex];
                var pinLinks = pin.GetProp<ArrayProperty<StructProperty>>("aLinks")
                               ?? new ArrayProperty<StructProperty>("aLinks");
                pinLinks.Add(new StructProperty("SFXSSNodePinLink", false,
                    new ObjectProperty(destExport, "pLinkedNode"),
                    new IntProperty(inputIndex, "nLinkedIndex")));
                pin.Properties.AddOrReplaceProp(pinLinks);
                source.WriteProperty(outputPins);
            }
        }

        internal static void CreateVarlink(PNode p1, SVar end)
        {
            var start = (SBox)p1.Parent.Parent.Parent;
            int variableIndex = -1;
            for (int i = 0; i < start.Varlinks.Count; i++)
            {
                VarLink l = start.Varlinks[i];
                if (l.Node == p1)
                {
                    if (l.Links.Contains(end.UIndex))
                        return;
                    variableIndex = i;
                    break;
                }
            }
            if (variableIndex < 0)
                return;
            VarLink varLink = start.Varlinks[variableIndex];
            if (start.export.IsA("SFXSceneShopNode"))
            {
                // SFXSceneShopNode var links are direct object properties
                if (varLink.Desc == "Scene")
                {
                    start.export.WriteProperty(new ObjectProperty(end.UIndex, "m_pLinkedScene"));
                }
            }
            else if (start.export.GetProperty<ArrayProperty<StructProperty>>("VariableLinks") is { } variableLinks
                     && varLink.PropertyIndex >= 0 && varLink.PropertyIndex < variableLinks.Count)
            {
                var linkedVars = variableLinks[varLink.PropertyIndex].GetProp<ArrayProperty<ObjectProperty>>("LinkedVariables")
                                 ?? new ArrayProperty<ObjectProperty>("LinkedVariables");
                linkedVars.Add(new ObjectProperty(end.Export));
                variableLinks[varLink.PropertyIndex].Properties.AddOrReplaceProp(linkedVars);
                start.export.WriteProperty(variableLinks);
            }
        }

        internal static void CreateEventlink(PNode p1, SEvent end)
        {
            var start = (SBox)p1.Parent.Parent.Parent;
            int eventIndex = -1;
            for (int i = 0; i < start.EventLinks.Count; i++)
            {
                EventLink l = start.EventLinks[i];
                if (l.Node == p1)
                {
                    if (l.Links.Contains(end.UIndex))
                        return;
                    eventIndex = i;
                    break;
                }
            }
            if (eventIndex < 0)
                return;
            EventLink eventLink = start.EventLinks[eventIndex];
            if (start.export.GetProperty<ArrayProperty<StructProperty>>("EventLinks") is { } eventLinks
                && eventLink.PropertyIndex >= 0 && eventLink.PropertyIndex < eventLinks.Count)
            {
                var linkedEvents = eventLinks[eventLink.PropertyIndex].GetProp<ArrayProperty<ObjectProperty>>("LinkedEvents")
                                   ?? new ArrayProperty<ObjectProperty>("LinkedEvents");
                linkedEvents.Add(new ObjectProperty(end.export));
                eventLinks[eventLink.PropertyIndex].Properties.AddOrReplaceProp(linkedEvents);
                start.export.WriteProperty(eventLinks);
            }
        }
        public void RemoveOutlink(ActionEdge edge)
        {
            for (int i = 0; i < Outlinks.Count; i++)
            {
                OutputLink outLink = Outlinks[i];
                for (int j = 0; j < outLink.Edges.Count; j++)
                {
                    ActionEdge actionEdge = outLink.Edges[j];
                    if (actionEdge == edge)
                    {
                        RemoveOutlink(outLink.PropertyIndex, actionEdge.SourceConnectionIndex);
                        return;
                    }
                }
            }
        }

        public void RemoveOutlink(int linkconnection, int linkIndex)
        {
            if (export.IsA("SFXSceneShopNode"))
            {
                var outputPins = export.GetProperty<ArrayProperty<StructProperty>>("m_aOutputPins");
                if (outputPins != null && linkconnection >= 0 && linkconnection < outputPins.Count)
                {
                    var pinLinks = outputPins[linkconnection].GetProp<ArrayProperty<StructProperty>>("aLinks");
                    if (pinLinks != null && linkIndex >= 0 && linkIndex < pinLinks.Count)
                    {
                        pinLinks.RemoveAt(linkIndex);
                        export.WriteProperty(outputPins);
                    }
                }
            }
            else
            {
                var outLinksProp = export.GetProperty<ArrayProperty<StructProperty>>("OutputLinks");
                if (outLinksProp != null && linkconnection >= 0 && linkconnection < outLinksProp.Count)
                {
                    var links = outLinksProp[linkconnection].GetProp<ArrayProperty<StructProperty>>("Links");
                    if (links != null && linkIndex >= 0 && linkIndex < links.Count)
                    {
                        links.RemoveAt(linkIndex);
                        export.WriteProperty(outLinksProp);
                    }
                }
            }
        }

        public void RemoveVarlink(VarEdge edge)
        {
            for (int i = 0; i < Varlinks.Count; i++)
            {
                VarLink varlink = Varlinks[i];
                for (int j = 0; j < varlink.Edges.Count; j++)
                {
                    VarEdge varEdge = varlink.Edges[j];
                    if (varEdge == edge)
                    {
                        RemoveVarlink(varlink.PropertyIndex, varEdge.SourceConnectionIndex);
                        return;
                    }
                }
            }
        }

        public void RemoveVarlink(int linkconnection, int linkIndex)
        {
            if (export.IsA("SFXSceneShopNode"))
            {
                // SFXSceneShopNode var links are direct object properties (e.g. m_pLinkedScene)
                if (linkconnection >= 0 && linkconnection < Varlinks.Count && Varlinks[linkconnection].Desc == "Scene")
                {
                    export.WriteProperty(new ObjectProperty(0, "m_pLinkedScene"));
                }
                return;
            }
            var varLinksProp = export.GetProperty<ArrayProperty<StructProperty>>("VariableLinks");
            if (varLinksProp != null && linkconnection >= 0 && linkconnection < varLinksProp.Count)
            {
                var linkedVariables = varLinksProp[linkconnection]
                    .GetProp<ArrayProperty<ObjectProperty>>("LinkedVariables");
                if (linkedVariables != null && linkIndex >= 0 && linkIndex < linkedVariables.Count)
                {
                    linkedVariables.RemoveAt(linkIndex);
                    export.WriteProperty(varLinksProp);
                }
            }
        }

        public void RemoveEventlink(EventEdge edge)
        {
            for (int i = 0; i < EventLinks.Count; i++)
            {
                EventLink eventLink = EventLinks[i];
                for (int j = 0; j < eventLink.Edges.Count; j++)
                {
                    EventEdge eventEdge = eventLink.Edges[j];
                    if (eventEdge == edge)
                    {
                        RemoveEventlink(eventLink.PropertyIndex, eventEdge.SourceConnectionIndex);
                        return;
                    }
                }
            }
        }

        public void RemoveEventlink(int linkconnection, int linkIndex)
        {
            var eventLinksProp = export.GetProperty<ArrayProperty<StructProperty>>("EventLinks");
            if (eventLinksProp != null && linkconnection >= 0 && linkconnection < eventLinksProp.Count)
            {
                var linkedEvents = eventLinksProp[linkconnection]
                    .GetProp<ArrayProperty<ObjectProperty>>("LinkedEvents");
                if (linkedEvents != null && linkIndex >= 0 && linkIndex < linkedEvents.Count)
                {
                    linkedEvents.RemoveAt(linkIndex);
                    export.WriteProperty(eventLinksProp);
                }
            }
        }

        public override void Dispose()
        {
            AddLinkEntryRequested = null;
            EditLinkEntryRequested = null;
            RemoveLinkEntryRequested = null;
            if (outputDragHandler != null)
            {
                foreach (OutputLink x in Outlinks) x.Node[0].RemoveInputEventListener(outputDragHandler);
            }
            if (varDragHandler != null)
            {
                foreach (VarLink x in Varlinks) x.Node[0].RemoveInputEventListener(varDragHandler);
            }

            if (eventDragHandler != null)
            {
                foreach (EventLink x in EventLinks) x.Node[0].RemoveInputEventListener(eventDragHandler);
            }
            base.Dispose();
        }
    }

    [DebuggerDisplay("SEvent | #{UIndex}: {export.ObjectName.Instanced}")]
    public sealed class SEvent : SBox
    {
        public readonly List<EventEdge> Connections = new();
        public override IEnumerable<SeqEdEdge> Edges
        {
            get
            {
                foreach (EventEdge e in Connections) yield return e;
                foreach (SeqEdEdge e in base.Edges) yield return e;
            }
        }
        private PPath connectionHandle;
        private readonly EventConnectionDragHandler eventConnectionDragHandler;

        public SEvent(ExportEntry entry, SequenceGraphEditor grapheditor)
            : base(entry, grapheditor)
        {
            eventConnectionDragHandler = new EventConnectionDragHandler(grapheditor, this);
            OutlinePen = GetCachedPen(EventColor);
            PropertyCollection props = initialProperties ?? export.GetProperties();
            GetVarLinks(props);
            GetOutputLinks(props);
            MouseEnter += OnMouseEnter;
            MouseLeave += OnMouseLeave;
        }

        public override void Layout(float x, float y)
        {
            string s = export.ObjectName.Instanced;
            s = s.Replace("BioSeqEvt_", "");
            s = s.Replace("SFXSeqEvt_", "");
            s = s.Replace("SeqEvt_", "");
            s = s.Replace("SeqEvent_", "");
            float starty = 0;
            float w = 15;
            float midW = 0;
            VarLinkBox = new PPath(OutlinePen);
            PropertyCollection props = initialProperties ?? export.GetProperties();
            initialProperties = null;
            for (int i = 0; i < Varlinks.Count; i++)
            {
                VarLink varLink = Varlinks[i];
                string d = string.Join(",", varLink.Links.Select(l => $"#{l}"));
                var t2 = new SText(d + "\n" + varLink.Desc, x: w)
                {
                    Pickable = false
                };
                varLink.Node.TranslateBy(t2.X + t2.Width / 2, t2.Y + t2.Height);
                t2.AddChild(varLink.Node);
                VarLinkBox.AddChild(t2);
                if (varLink.Links.Count > 0 && BreakConnectionRequested != null)
                {
                    float breakX = t2.X + t2.Width + BreakLinkButtonSpacing;
                    float breakY = t2.Y + (t2.Height - BreakLinkButtonSize) / 2f;
                    VarLinkBox.AddChild(CreateBreakLinkButton(
                        new BreakConnectionRequest(this, SequenceConnectionKind.Variable, i, varLink.Desc),
                        breakX,
                        breakY));
                    w += t2.Width + BreakLinkButtonSpacing + BreakLinkButtonSize + 16;
                }
                else
                {
                    w += t2.Width + 20;
                }
            }
            if (Varlinks.Count != 0)
                VarLinkBox.AddRectangle(0, 0, w, VarLinkBox[0].Height);
            VarLinkBox.Pickable = false;
            VarLinkBox.Brush = NodeBrush;
            OutLinkBox = new PPath(OutlinePen);
            for (int i = 0; i < Outlinks.Count; i++)
            {
                string linkDesc = Outlinks[i].Desc;
                if (OutputNumbers && Outlinks[i].Links.Any())
                {
                    linkDesc += $": {string.Join(",", Outlinks[i].Links.Select(l => $"#{l}"))}";
                }
                var t2 = new SText(linkDesc)
                {
                    Pickable = false
                };
                float rowWidth = t2.Width + 10;
                t2.SetBounds(0 - t2.Width, starty + 3, t2.Width, t2.Height);
                Outlinks[i].Node.TranslateBy(0, t2.Y + t2.Height / 2);
                t2.AddChild(Outlinks[i].Node);
                OutLinkBox.AddChild(t2);
                if (Outlinks[i].Links.Count > 0 && BreakConnectionRequested != null)
                {
                    float breakX = t2.X - BreakLinkButtonSpacing - BreakLinkButtonSize;
                    float breakY = t2.Y + (t2.Height - BreakLinkButtonSize) / 2f;
                    OutLinkBox.AddChild(CreateBreakLinkButton(
                        new BreakConnectionRequest(this, SequenceConnectionKind.Output, i, Outlinks[i].Desc),
                        breakX,
                        breakY));
                    rowWidth += BreakLinkButtonSpacing + BreakLinkButtonSize;
                }
                if (rowWidth > midW) midW = rowWidth;
                starty += t2.Height + 6;
            }
            if (midW > 0)
            {
                OutLinkBox.AddPolygon(new[] { new PointF(0, 0), new PointF(0, starty), new PointF(-0.5f * midW, starty + 30), new PointF(0 - midW, starty), new PointF(0 - midW, 0), new PointF(midW / -2, -30) });
            }
            OutLinkBox.Pickable = false;
            OutLinkBox.Brush = NodeBrush;
            foreach (Property prop in props)
            {
                if (prop.Name.Name.Contains("EventName") || prop.Name == "sScriptName")
                    s += "\n\"" + (prop as NameProperty)?.Value.Instanced + "\"";
                else if (prop.Name == "InputLabel" || prop.Name == "sEvent")
                    s += "\n\"" + (prop as StrProperty)?.Value + "\"";
            }
            float tW = GetTitleBox(s, Math.Max(w, midW));
            w = tW;
            if (Varlinks.Count != 0)
            {
                VarLinkBox.Width = w;
            }
            float h = TitleBox.Height + 1;
            OutLinkBox.TranslateBy(TitleBox.Width / 2 + midW / 2, h + 30);
            h += OutLinkBox.Height + 1;
            VarLinkBox.TranslateBy(0, h);
            h += VarLinkBox.Height;
            bounds = new RectangleF(0, 0, w, h);
            AddChild(TitleBox);
            AddChild(VarLinkBox);
            AddChild(OutLinkBox);
            connectionHandle = PPath.CreateRectangle(TitleBox.Width / 2 - 5, -5, 10, 10, OutlinePen);
            connectionHandle.Brush = GetCachedBrush(EventColor);
            connectionHandle.Tag = SequenceGraphEditor.NonDraggableNodeTag;
            connectionHandle.AddInputEventListener(eventConnectionDragHandler);
            AddChild(connectionHandle);
            if (Connections.Count > 0 && BreakConnectionRequested != null)
            {
                AddChild(CreateBreakLinkButton(
                    new BreakConnectionRequest(this, SequenceConnectionKind.EventIncoming, -1, "Event"),
                    TitleBox.Width / 2f + 5 + BreakLinkButtonSpacing,
                    -BreakLinkButtonSize / 2f));
            }
            SetOffset(x, y);
        }

        private sealed class EventConnectionDragHandler : PDragEventHandler
        {
            private readonly SequenceGraphEditor graphEditor;
            private readonly SEvent sequenceEvent;
            private EventEdge activeEdge;

            public EventConnectionDragHandler(SequenceGraphEditor graphEditor, SEvent sequenceEvent)
            {
                this.graphEditor = graphEditor;
                this.sequenceEvent = sequenceEvent;
                MinDragStartDistance = 4;
            }

            public override bool DoesAcceptEvent(PInputEventArgs e) =>
                e.IsMouseEvent && (e.Button == MouseButtons.Left || e.IsMouseEnterOrMouseLeave) && !e.Handled;

            protected override void OnStartDrag(object sender, PInputEventArgs e)
            {
                if (activeEdge != null)
                {
                    graphEditor.edgeLayer.RemoveChild(activeEdge);
                    activeEdge.PathReference?.Dispose();
                    activeEdge = null;
                }
                e.Handled = true;
                DragTarget = null;
                var dragger = (PNode)sender;
                activeEdge = new EventEdge
                {
                    Pen = GetCachedPen(EventColor),
                    Start = dragger,
                    End = sequenceEvent
                };
                graphEditor.addEdge(activeEdge);
                base.OnStartDrag(sender, e);
                draggingEventlinkFromEvent = true;
            }

            protected override void OnDrag(object sender, PInputEventArgs e)
            {
                base.OnDrag(sender, e);
                e.Handled = true;
                if (activeEdge != null)
                {
                    SequenceGraphEditor.UpdateEdge(activeEdge);
                }
            }

            protected override void OnEndDrag(object sender, PInputEventArgs e)
            {
                var dragger = (PNode)sender;
                dragger.SetOffset(0, 0);
                if (activeEdge != null)
                {
                    graphEditor.edgeLayer.RemoveChild(activeEdge);
                    activeEdge.PathReference?.Dispose();
                    activeEdge = null;
                }
                base.OnEndDrag(sender, e);
                draggingEventlinkFromEvent = false;
                if (DragTarget != null)
                {
                    PNode target = DragTarget;
                    ((PPath)target).Pen = GetCachedPen(EventColor);
                    DragTarget = null;
                    SBox.CreateEventlink(target, sequenceEvent);
                }
            }
        }

        private bool _isSelected;

        public override bool IsSelected
        {
            get => _isSelected;
            set
            {
                _isSelected = value;
                if (TitleBox == null || VarLinkBox == null || OutLinkBox == null)
                {
                    return;
                }
                if (value)
                {
                    TitleBox.Pen = SelectedPen;
                    VarLinkBox.Pen = SelectedPen;
                    OutLinkBox.Pen = SelectedPen;
                    MoveToFront();
                }
                else
                {
                    TitleBox.Pen = OutlinePen;
                    VarLinkBox.Pen = OutlinePen;
                    OutLinkBox.Pen = OutlinePen;
                }
            }
        }

        internal void SetHoverHighlight(bool highlighted)
        {
            if (TitleBox == null || VarLinkBox == null || OutLinkBox == null)
            {
                return;
            }
            Pen pen = (highlighted || _isSelected) ? SelectedPen : OutlinePen;
            TitleBox.Pen = pen;
            VarLinkBox.Pen = pen;
            OutLinkBox.Pen = pen;
        }

        private void OnMouseEnter(object sender, PInputEventArgs e)
        {
            if (draggingEventlink)
            {
                SetHoverHighlight(true);
                DragTarget = this;
            }
        }

        private void OnMouseLeave(object sender, PInputEventArgs e)
        {
            if (draggingEventlink)
            {
                SetHoverHighlight(false);
                if (ReferenceEquals(DragTarget, this))
                {
                    DragTarget = null;
                }
            }
        }

        public override void Dispose()
        {
            MouseEnter -= OnMouseEnter;
            MouseLeave -= OnMouseLeave;
            connectionHandle?.RemoveInputEventListener(eventConnectionDragHandler);
            base.Dispose();
        }

        //public override bool Intersects(RectangleF bounds)
        //{
        //    Region hitregion = new Region(outLinkBox.PathReference);
        //    //hitregion.Union(titleBox.PathReference);
        //    //hitregion.Union(varLinkBox.PathReference);
        //    return hitregion.IsVisible(bounds);
        //}
    }

    [DebuggerDisplay("SAction | #{UIndex}: {export.ObjectName.Instanced}")]
    public sealed class SAction : SBox
    {
        public override IEnumerable<SeqEdEdge> Edges
        {
            get
            {
                if (InLinks != null)
                {
                    foreach (InputLink l in InLinks)
                        foreach (ActionEdge e in l.Edges) yield return e;
                }
                foreach (SeqEdEdge e in base.Edges) yield return e;
            }
        }
        public readonly List<ActionEdge> InputEdges = new();
        public List<InputLink> InLinks = new();
        private PNode inputLinkBox;
        private PPath box;

        private readonly InputDragHandler inputDragHandler;

        public SAction(ExportEntry entry, SequenceGraphEditor grapheditor)
            : base(entry, grapheditor)
        {
            inputDragHandler = new InputDragHandler(grapheditor, this);
            PropertyCollection properties = initialProperties ?? export.GetProperties();
            GetVarLinks(properties);
            GetEventLinks(properties);
            GetOutputLinks(properties);
        }

        private bool _isSelected;
        public override bool IsSelected
        {
            get => _isSelected;
            set
            {
                _isSelected = value;
                if (TitleBox == null || box == null)
                {
                    return;
                }
                if (value)
                {
                    TitleBox.Pen = SelectedPen;
                    box.Pen = SelectedPen;
                    MoveToFront();
                }
                else
                {
                    TitleBox.Pen = OutlinePen;
                    box.Pen = OutlinePen;
                }
            }
        }

        public override void Layout(float x, float y)
        {
            PropertyCollection properties = initialProperties ?? export.GetProperties();
            initialProperties = null;
            OutlinePen = GetCachedPen(Color.Black);
            string s = export.ObjectName.Instanced;
            s = s.Replace("BioSeqAct_", "").Replace("SFXSeqAct_", "")
                 .Replace("SeqAct_", "").Replace("SeqCond_", "");
            float starty = 8;
            float w = 20;
             float varLinkHeight = 0;
             VarLinkBox = new PPath();
             for (int i = 0; i < Varlinks.Count; i++)
             {
                 string d = string.Join(",", Varlinks[i].Links.Select(l => $"#{l}"));
                 var t2 = new SText($"{d}\n{Varlinks[i].Desc}", BoxTextColor, x: w)
                 {
                     Pickable = false
                 };
                 Varlinks[i].Node.TranslateBy(t2.X + t2.Width / 2, t2.Y + t2.Height);
                 t2.AddChild(Varlinks[i].Node);
                 VarLinkBox.AddChild(t2);
                 if (t2.Height > varLinkHeight) varLinkHeight = t2.Height;
                 if (Varlinks[i].Links.Count > 0 && BreakConnectionRequested != null)
                 {
                     float breakX = t2.X + t2.Width + BreakLinkButtonSpacing;
                     float breakY = t2.Y + (t2.Height - BreakLinkButtonSize) / 2f;
                     VarLinkBox.AddChild(CreateBreakLinkButton(
                         new BreakConnectionRequest(this, SequenceConnectionKind.Variable, i, Varlinks[i].Desc),
                         breakX,
                         breakY));
                     w += t2.Width + BreakLinkButtonSpacing + BreakLinkButtonSize + 16;
                 }
                 else
                 {
                     w += t2.Width + 20;
                 }
             }
             if (SupportsNamedLinkEntry("VariableLinks"))
             {
                 var addVariableButton = CreateAddLinkButton("VariableLinks", w, 0);
                 VarLinkBox.AddChild(addVariableButton);
                 if (addVariableButton.Height > varLinkHeight) varLinkHeight = addVariableButton.Height;
                 w += addVariableButton.Width + 20;
             }
             for (int i = 0; i < EventLinks.Count; i++)
             {
                 string d = string.Join(",", EventLinks[i].Links.Select(l => $"#{l}"));
                 var t2 = new SText($"{d}\n{EventLinks[i].Desc}", BoxTextColor, x: w)
                 {
                     Pickable = false
                 };
                 EventLinks[i].Node.TranslateBy(t2.X + t2.Width / 2, t2.Y + t2.Height);
                 t2.AddChild(EventLinks[i].Node);
                 VarLinkBox.AddChild(t2);
                 if (t2.Height > varLinkHeight) varLinkHeight = t2.Height;
                 if (EventLinks[i].Links.Count > 0 && BreakConnectionRequested != null)
                 {
                     float breakX = t2.X + t2.Width + BreakLinkButtonSpacing;
                     float breakY = t2.Y + (t2.Height - BreakLinkButtonSize) / 2f;
                     VarLinkBox.AddChild(CreateBreakLinkButton(
                         new BreakConnectionRequest(this, SequenceConnectionKind.Event, i, EventLinks[i].Desc),
                         breakX,
                         breakY));
                     w += t2.Width + BreakLinkButtonSpacing + BreakLinkButtonSize + 16;
                 }
                 else
                 {
                     w += t2.Width + 20;
                 }
             }
            if (varLinkHeight > 0)
                VarLinkBox.Height = varLinkHeight;
            VarLinkBox.Width = w;
            VarLinkBox.Pickable = false;
             OutLinkBox = new PPath();
             float outW = 0;
             for (int i = 0; i < Outlinks.Count; i++)
             {
                 string linkDesc = Outlinks[i].Desc;
                 if (OutputNumbers && Outlinks[i].Links.Any())
                 {
                     linkDesc += $": {string.Join(",", Outlinks[i].Links.Select(l => $"#{l}"))}";
                 }
                 var t2 = new SText(linkDesc, BoxTextColor);
                 float rowWidth = t2.Width + 10;
                 t2.SetBounds(0 - t2.Width, starty, t2.Width, t2.Height);
                 t2.Pickable = false;
                 Outlinks[i].Node.TranslateBy(0, t2.Y + t2.Height / 2);
                 t2.AddChild(Outlinks[i].Node);
                 OutLinkBox.AddChild(t2);
                 if (Outlinks[i].Links.Count > 0 && BreakConnectionRequested != null)
                 {
                     float breakX = t2.X - BreakLinkButtonSpacing - BreakLinkButtonSize;
                     float breakY = t2.Y + (t2.Height - BreakLinkButtonSize) / 2f;
                     OutLinkBox.AddChild(CreateBreakLinkButton(
                         new BreakConnectionRequest(this, SequenceConnectionKind.Output, i, Outlinks[i].Desc),
                         breakX,
                         breakY));
                     rowWidth += BreakLinkButtonSpacing + BreakLinkButtonSize;
                 }
                 if (rowWidth > outW) outW = rowWidth;
                 starty += t2.Height;
             }
             if (SupportsNamedLinkEntry("OutputLinks"))
             {
                 var addOutputButton = CreateAddLinkButton("OutputLinks", -AddLinkButtonSize, starty + AddLinkButtonSpacing);
                 OutLinkBox.AddChild(addOutputButton);
                 starty += addOutputButton.Height + AddLinkButtonSpacing;
                 if (addOutputButton.Width + 10 > outW)
                 {
                     outW = addOutputButton.Width + 10;
                 }
             }
             OutLinkBox.Pickable = false;
             inputLinkBox = new PNode();
             GetInputLinks(properties);
             float inW = 0;
             float inY = 8;
             for (int i = 0; i < InLinks.Count; i++)
             {
                 var t2 = new SText(InLinks[i].Desc, BoxTextColor, x: 3, y: inY);
                 float rowRight = t2.X + t2.Width;
                 t2.Pickable = false;
                 PPath inLinkNode = InLinks[i].Node;
                 inLinkNode.SetBounds(-10, t2.Y + t2.Height / 2 - 5, inLinkNode.Width, inLinkNode.Height);
                 t2.AddChild(inLinkNode);
                 inputLinkBox.AddChild(t2);
                 if (InLinks[i].Edges.Count > 0 && BreakConnectionRequested != null)
                 {
                     float breakX = t2.X + t2.Width + BreakLinkButtonSpacing;
                     float breakY = t2.Y + (t2.Height - BreakLinkButtonSize) / 2f;
                     inputLinkBox.AddChild(CreateBreakLinkButton(
                         new BreakConnectionRequest(this, SequenceConnectionKind.Input, InLinks[i].Index, InLinks[i].Desc),
                         breakX,
                         breakY));
                     rowRight = breakX + BreakLinkButtonSize;
                 }
                 if (rowRight > inW) inW = rowRight;
                 inY += t2.Height;
             }
             if (SupportsNamedLinkEntry("InputLinks"))
             {
                 var addInputButton = CreateAddLinkButton("InputLinks", 3, inY + AddLinkButtonSpacing);
                 inputLinkBox.AddChild(addInputButton);
                 inY += addInputButton.Height + AddLinkButtonSpacing;
                 inW = Math.Max(inW, 3 + addInputButton.Width);
             }
            inputLinkBox.Pickable = false;
            if (inY > starty) starty = inY;
            if (inW + outW + 10 > w) w = inW + outW + 10;
            foreach (var prop in properties)
            {
                switch (prop)
                {
                    case ObjectProperty objProp when objProp.Name == "oSequenceReference":
                        {
                            string seqName = Pcc.GetEntry(objProp.Value)?.ObjectName.Instanced ?? "";
                            if (Pcc.IsUExport(objProp.Value)
                                && seqName.StartsWith("Sequence")
                                && Pcc.GetUExport(objProp.Value).GetProperty<StrProperty>("ObjName") is StrProperty objNameProp)
                            {
                                seqName = objNameProp;
                            }
                            s += $"\n\"{seqName}\"";
                            break;
                        }
                    case NameProperty nameProp when nameProp.Name == "EventName" || nameProp.Name == "StateName":
                        s += $"\n\"{nameProp.Value.Instanced}\"";
                        break;
                    case StrProperty strProp when strProp.Name == "OutputLabel" || strProp.Name == "m_sMovieName":
                        s += $"\n\"{strProp}\"";
                        break;
                    case ObjectProperty objProp when objProp.Name == "m_pEffect":
                        s += $"\n\"{Pcc.GetEntry(objProp.Value)?.ObjectName.Instanced ?? ""}\"";
                        break;
                }
            }
            float tW = GetTitleBox(s, w);
            if (tW > w)
            {
                w = tW;
                TitleBox.Width = w;
            }
            TitleBox.SetBounds(0, 0, TitleBox.Width, TitleBox.Height);
            float h = TitleBox.Height + 2;
            inputLinkBox.TranslateBy(0, h);
            OutLinkBox.TranslateBy(w, h);
            h += starty + 8;
            VarLinkBox.TranslateBy(VarLinkBox.Width < w ? (w - VarLinkBox.Width) / 2 : 0, h);
            h += VarLinkBox.Height;
            box = PPath.CreateRectangle(0, TitleBox.Height + 2, w, h - (TitleBox.Height + 2), OutlinePen);
            box.Brush = NodeBrush;
            box.Pickable = false;
            this.Bounds = new RectangleF(0, 0, w, h);
            this.AddChild(box);
            this.AddChild(TitleBox);
            this.AddChild(VarLinkBox);
            this.AddChild(OutLinkBox);
            this.AddChild(inputLinkBox);
            SetOffset(x, y);
        }

        private void GetInputLinks(PropertyCollection properties)
        {
            InLinks = new List<InputLink>();
            var inputLinksProp = properties.GetProp<ArrayProperty<StructProperty>>("InputLinks");
            if (export.ClassName == "SequenceReference")
            {
                var oSequenceReference = properties.GetProp<ObjectProperty>("oSequenceReference");
                if (oSequenceReference != null)
                {
                    int referencedIndex = oSequenceReference.Value;
                    if (Pcc.TryGetUExport(referencedIndex, out ExportEntry exportRef))
                    {
                        inputLinksProp = exportRef.GetProperty<ArrayProperty<StructProperty>>("InputLinks");
                    }
                    else
                    {
                        var referencedFullPath = Pcc.GetEntry(referencedIndex)?.InstancedFullPath ?? $"#{referencedIndex}";
                        Debug.WriteLine($"Can't get input links of {referencedFullPath} because it is not an export.");
                    }
                }
            }

            void CreateInputLink(string desc, int idx, bool hasName = true)
            {
                var l = new InputLink
                {
                    Desc = desc,
                    HasName = hasName,
                    Index = idx,
                    Node = CreateActionLinkBox(),
                    Edges = new List<ActionEdge>()
                };
                l.Node.Brush = OutputBrush;
                l.Node.Tag = SequenceGraphEditor.NonDraggableNodeTag;
                l.Node.MouseEnter += InputLinkTarget_MouseEnter;
                l.Node.MouseLeave += InputLinkTarget_MouseLeave;
                l.Node.AddInputEventListener(inputDragHandler);
                AttachEditLinkHandler(l.Node, "InputLinks", idx);
                AttachRemoveLinkHandler(l.Node, "InputLinks", idx);
                InLinks.Add(l);
            }

            if (inputLinksProp != null)
            {
                for (int i = 0; i < inputLinksProp.Count; i++)
                {
                    CreateInputLink(inputLinksProp[i].GetProp<StrProperty>("LinkDesc")?.Value ?? string.Empty, i);
                }
            }
            else if (export.IsA("SFXSceneShopNode"))
            {
                // SFXSceneShopNode uses m_aInputPins instead of InputLinks
                var inputPins = properties.GetProp<ArrayProperty<StructProperty>>("m_aInputPins");
                if (inputPins != null)
                {
                    for (int i = 0; i < inputPins.Count; i++)
                    {
                        string desc = inputPins[i].GetProp<StrProperty>("sLinkName")?.Value ?? $"In {i}";
                        CreateInputLink(desc, i);
                    }
                }
            }
            else
            {
                try
                {
                    if (GlobalUnrealObjectInfo.GetSequenceObjectInfoInputLinks(export.Game, export.ClassName) is List<string> inputLinks)
                    {
                        for (int i = 0; i < inputLinks.Count; i++)
                        {
                            CreateInputLink(inputLinks[i], i);
                        }
                    }
                }
                catch (Exception)
                {
                    InLinks.Clear();
                }
            }
            if (InputEdges.Any())
            {
                int numInputs = InLinks.Count;
                foreach (ActionEdge edge in InputEdges)
                {
                    int inputNum = edge.InputIndex;
                    //if there are inputs with an index greater than is accounted for by
                    //the current number of inputs, create enough inputs to fill up to that index
                    //With current toolset advances this is unlikely to occur, but no harm in leaving it in
                    if (inputNum + 1 > numInputs)
                    {
                        for (int i = numInputs; i <= inputNum; i++)
                        {
                            CreateInputLink($":{i}", i, false);
                        }
                        numInputs = inputNum + 1;
                    }
                    //change the end of the edge to the input box, not the SAction
                    if (inputNum >= 0)
                    {
                        edge.End = InLinks[inputNum].Node;
                        InLinks[inputNum].Edges.Add(edge);
                    }
                }
            }
        }

        private sealed class InputDragHandler : PDragEventHandler
        {
            private readonly SequenceGraphEditor graphEditor;
            private readonly SAction action;
            private ActionEdge activeEdge;
            private InputLink activeInputLink;
            private PNode fixedAnchor;

            public InputDragHandler(SequenceGraphEditor graphEditor, SAction action)
            {
                this.graphEditor = graphEditor;
                this.action = action;
                MinDragStartDistance = 4;
            }

            public override bool DoesAcceptEvent(PInputEventArgs e)
            {
                return (e.IsMouseEnterOrMouseLeave || (e.IsMouseEvent && e.Button == MouseButtons.Left)) && !e.Handled;
            }

            protected override void OnStartDrag(object sender, PInputEventArgs e)
            {
                if (activeEdge != null)
                {
                    graphEditor.edgeLayer.RemoveChild(activeEdge);
                    activeEdge.PathReference?.Dispose();
                    activeEdge = null;
                }
                if (fixedAnchor?.Parent != null)
                {
                    fixedAnchor.Parent.RemoveChild(fixedAnchor);
                    fixedAnchor = null;
                }
                action.MoveToBack();
                e.Handled = true;
                DragTarget = null;
                var inputNode = (PPath)sender;
                activeInputLink = action.InLinks.First(link => ReferenceEquals(link.Node, inputNode));
                fixedAnchor = new PNode { Pickable = false };
                fixedAnchor.SetBounds(inputNode.X, inputNode.Y, inputNode.Width, inputNode.Height);
                inputNode.Parent.AddChild(fixedAnchor);
                fixedAnchor.MoveToBack();
                activeEdge = new ActionEdge
                {
                    Pen = GetCachedPen(ConnectionColor),
                    Start = inputNode,
                    End = fixedAnchor,
                    InputIndex = activeInputLink.Index
                };
                graphEditor.addEdge(activeEdge);
                base.OnStartDrag(sender, e);
                draggingInputlink = true;
            }

            protected override void OnDrag(object sender, PInputEventArgs e)
            {
                base.OnDrag(sender, e);
                e.Handled = true;
                if (activeEdge != null)
                {
                    SequenceGraphEditor.UpdateEdge(activeEdge);
                }
                if (activeInputLink.Edges != null)
                {
                    foreach (ActionEdge edge in activeInputLink.Edges)
                    {
                        SequenceGraphEditor.UpdateEdge(edge);
                    }
                }
            }

            protected override void OnEndDrag(object sender, PInputEventArgs e)
            {
                var inputNode = (PPath)sender;
                inputNode.SetOffset(0, 0);
                if (activeInputLink.Edges != null)
                {
                    foreach (ActionEdge edge in activeInputLink.Edges)
                    {
                        SequenceGraphEditor.UpdateEdge(edge);
                    }
                }
                if (activeEdge != null)
                {
                    graphEditor.edgeLayer.RemoveChild(activeEdge);
                    activeEdge.PathReference?.Dispose();
                    activeEdge = null;
                }
                if (fixedAnchor?.Parent != null)
                {
                    fixedAnchor.Parent.RemoveChild(fixedAnchor);
                }
                activeInputLink = default;
                fixedAnchor = null;
                base.OnEndDrag(sender, e);
                e.Handled = true;
                draggingInputlink = false;
                if (DragTarget != null)
                {
                    PNode target = DragTarget;
                    ((PPath)target).Pen = Pens.Black;
                    DragTarget = null;
                    SBox.CreateOutlink(target, inputNode);
                }
            }
        }

        private static void InputLinkTarget_MouseEnter(object sender, PInputEventArgs e)
        {
            if (draggingOutlink && sender is PPath inputNode)
            {
                inputNode.Pen = SelectedPen;
                DragTarget = inputNode;
            }
        }

        private void InputLinkTarget_MouseLeave(object sender, PInputEventArgs e)
        {
            if (draggingOutlink && sender is PPath inputNode)
            {
                inputNode.Pen = OutlinePen;
                if (ReferenceEquals(DragTarget, inputNode))
                {
                    DragTarget = null;
                }
            }
        }

        public override void Dispose()
        {
            if (InLinks != null)
            {
                foreach (InputLink x in InLinks)
                {
                    x.Node.MouseEnter -= InputLinkTarget_MouseEnter;
                    x.Node.MouseLeave -= InputLinkTarget_MouseLeave;
                    if (inputDragHandler != null)
                    {
                        x.Node.RemoveInputEventListener(inputDragHandler);
                    }
                }
            }
            base.Dispose();
        }
    }

    public sealed class SText : PText
    {
        private static readonly StringFormat NearStringFormat = new() { Alignment = StringAlignment.Near };
        private static readonly StringFormat CenterStringFormat = new() { Alignment = StringAlignment.Center };
        private static readonly StringFormat FarStringFormat = new() { Alignment = StringAlignment.Far };

        private readonly bool ShadowRendering;
        private static readonly Font GraphFont = AppTypography.CreateGraphDrawingFont();
        private static readonly float GraphFontSizeInPoints = GraphFont.SizeInPoints;

        public SText(string s, bool shadows = true, float scale = 1, float x = 0, float y = 0)
            : base(s, SObj.GetCachedBrush(Color.White), GraphFont, GraphFontSizeInPoints, x, y)
        {
            GlobalScale = scale;
            ShadowRendering = shadows;
        }

        public SText(string s, Color c, bool shadows = true, float scale = 1, float x = 0, float y = 0)
            : base(s, SObj.GetCachedBrush(c), GraphFont, GraphFontSizeInPoints, x, y)
        {
            GlobalScale = scale;
            ShadowRendering = shadows;
        }

        protected override void Paint(PPaintContext paintContext)
        {
            paintContext.Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            //paints dropshadow
            if (ShadowRendering && paintContext.Scale >= 1 && Text != null && TextBrush != null && Font != null)
            {
                Graphics g = paintContext.Graphics;
                float renderedFontSize = FontSizeInPoints * paintContext.Scale;
                if (renderedFontSize >= PUtil.GreekThreshold && renderedFontSize < PUtil.MaxFontSize)
                {
                    RectangleF shadowbounds = Bounds;
                    shadowbounds.Offset(1, 1);
                    StringFormat stringformat = TextAlignment switch
                    {
                        StringAlignment.Center => CenterStringFormat,
                        StringAlignment.Far => FarStringFormat,
                        _ => NearStringFormat
                    };
                    g.DrawString(Text, Font, Brushes.Black, shadowbounds, stringformat);
                }
            }
            base.Paint(paintContext);
        }
    }
}
