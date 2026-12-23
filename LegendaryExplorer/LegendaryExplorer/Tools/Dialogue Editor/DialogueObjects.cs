using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorer.Dialogs;
using Piccolo;
using Piccolo.Event;
using Piccolo.Nodes;
using Piccolo.Util;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using LegendaryExplorer.SharedUI;
using static LegendaryExplorer.Tools.TlkManagerNS.TLKManagerWPF;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.DialogueEditor
{
    public enum DialogueConnectionKind
    {
        Input,
        Output
    }

    public sealed record DialogueBreakConnectionRequest(
        DObj Node,
        DialogueConnectionKind Kind,
        int PinIndex,
        string PinDesc);

    public class PlotFieldEditorInfo
    {
        public string FieldTag;
        public RectangleF Bounds;
        public bool IsConditionalSection;
        public bool IsFloat;
    }

    [DebuggerDisplay("DiagEdEdge | {originator} to {inputIndex}")]
    public class DiagEdEdge : PPath
    {
        public PNode start;
        public PNode end;
        public DBox originator;
        public int inputIndex;
        public Color BaseColor;
        private bool hasVisualState;
        private int lastAppliedColorArgb;
        private bool lastAppliedHighlighted;
        private bool lastAppliedDimmed;

        public DObj GetEndOwner()
        {
            for (PNode node = end; node is not null; node = node.Parent)
            {
                if (node is DObj owner)
                {
                    return owner;
                }
            }

            return null;
        }

        public void ApplyVisualState(bool isHighlighted, bool isDimmed)
        {
            int argb = BaseColor.ToArgb();
            if (hasVisualState
                && lastAppliedColorArgb == argb
                && lastAppliedHighlighted == isHighlighted
                && lastAppliedDimmed == isDimmed)
            {
                return;
            }

            hasVisualState = true;
            lastAppliedColorArgb = argb;
            lastAppliedHighlighted = isHighlighted;
            lastAppliedDimmed = isDimmed;
            Pen = DObj.CreateConnectionPen(BaseColor, isHighlighted, isDimmed);
        }
    }

    [DebuggerDisplay("DObj | #{" + nameof(NodeUID) + "}")]
    public abstract class DObj : PNode, IDisposable
    {
        public IMEPackage pcc;
        public ConvGraphEditor g;
        public static Color paraintColor = Color.Blue;
        public static Color renintColor = Color.Red;
        public static Color agreeColor = Color.DodgerBlue;
        public static Color disagreeColor = Color.Tomato;
        public static Color friendlyColor = Color.FromArgb(3, 3, 116);//dark blue
        public static Color hostileColor = Color.FromArgb(116, 3, 3);//dark red
        public static Color entryColor = Color.DarkGoldenrod;
        public static Color entryPenColor = Color.Black;
        public static Color replyColor = Color.CadetBlue;
        public static Color replyPenColor = Color.Black;
        public static Color connectionColor = Color.Black;  // Base connection line color (black for light mode, white for dark mode)
        protected static readonly Color EventColor = Color.FromArgb(214, 30, 28);
        public static Color titleColor = Color.FromArgb(255, 255, 128);
        public static Color titleBoxColor = Color.FromArgb(112, 112, 112);
        public static Color backgroundColor = Color.FromArgb(128, 128, 128);
        public static Color graphBackgroundColor = Color.FromArgb(30, 30, 30);
        public static Color boxColor = Color.FromArgb(140, 140, 140);
        public static Color boxTextColor = Color.White;
        public static Color linkTextColor = Color.Black;  // Color for link paraphrase text
        protected static Brush titleBoxBrush = new SolidBrush(Color.FromArgb(112, 112, 112));
        public static Brush _titleBoxBrush
        {
            get => titleBoxBrush;
            set
            {
                titleBoxBrush?.Dispose();
                titleBoxBrush = value;
            }
        }
        protected static readonly Brush mostlyTransparentBrush = new SolidBrush(Color.FromArgb(1, 255, 255, 255));
        public static Brush _nodeBrush = new SolidBrush(Color.FromArgb(140, 140, 140));
        protected static Brush nodeBrush => _nodeBrush;
        protected static readonly Pen selectedPen = new Pen(Color.FromArgb(255, 255, 0));
        private const float DefaultConnectionWidth = 1f;
        private const float HighlightedConnectionWidth = 2.5f;
        private const int DefaultConnectionAlpha = 255;
        private const int DimmedConnectionAlpha = 72;
        private static readonly Dictionary<int, SolidBrush> CachedSolidBrushes = new();
        private static readonly Dictionary<(int Argb, int WidthKey), Pen> CachedPens = new();
        private static readonly Dictionary<(int Argb, bool Highlighted, bool Dimmed), Pen> CachedConnectionPens = new();
        private static readonly object GdiCacheLock = new();

        internal static SolidBrush GetCachedSolidBrush(Color color)
        {
            int argb = color.ToArgb();
            lock (GdiCacheLock)
            {
                if (!CachedSolidBrushes.TryGetValue(argb, out var brush))
                {
                    brush = new SolidBrush(color);
                    CachedSolidBrushes[argb] = brush;
                }
                return brush;
            }
        }

        internal static Pen GetCachedPen(Color color, float width = 1f)
        {
            int argb = color.ToArgb();
            int widthKey = (int)MathF.Round(width * 100f);
            var key = (argb, widthKey);
            lock (GdiCacheLock)
            {
                if (!CachedPens.TryGetValue(key, out var pen))
                {
                    pen = new Pen(color, width);
                    CachedPens[key] = pen;
                }
                return pen;
            }
        }

        public static bool draggingOutlink;
        public static bool draggingInputlink;
        public static int draggedInputIndex = -1;
        public static DiagNode draggedInputOwner;
        public static PNode dragTarget;
        public static bool OutputNumbers;
        public const float BreakLinkButtonSize = 12;
        public const float BreakLinkButtonSpacing = 3;
        internal readonly List<(DialogueBreakConnectionRequest Request, PPath Button)> BreakLinkButtons = new();

        public RectangleF posAtDragStart;

        protected string listname;
        public string ListName => listname;
        public int NodeUID;
        public ExportEntry Export => export;
        public virtual bool IsSelected { get; set; }

        protected ExportEntry export;
        protected Pen outlinePen;
        protected DText comment;

        protected DObj(ConvGraphEditor ConvGraphEditor)
        {
            g = ConvGraphEditor;
        }

        public virtual void CreateConnections(IList<DObj> objects) { }
        public virtual void CreateConnections(IReadOnlyDictionary<int, DiagNode> nodesById) { }
        public virtual void Layout(float x, float y) => SetOffset(x, y);
        public virtual IEnumerable<DiagEdEdge> Edges => Enumerable.Empty<DiagEdEdge>();
        internal virtual void CollectEdges(HashSet<DiagEdEdge> target) { }

        protected PPath CreateBreakLinkButton(
            DialogueBreakConnectionRequest request,
            float x,
            float y,
            Action<DialogueBreakConnectionRequest> onBreak)
        {
            var normalPen = GetCachedPen(Color.FromArgb(150, boxTextColor));
            var button = PPath.CreateRectangle(0, 0, BreakLinkButtonSize, BreakLinkButtonSize);
            button.Brush = GetCachedSolidBrush(Color.FromArgb(30, boxTextColor));
            button.Pen = normalPen;
            button.Tag = ConvGraphEditor.NonDraggableNodeTag;
            button.SetOffset(x, y);

            var label = new DText("×", boxTextColor, false)
            {
                Pickable = false
            };
            label.SetOffset((BreakLinkButtonSize - label.Width) / 2f, (BreakLinkButtonSize - label.Height) / 2f - 1);
            button.AddChild(label);

            button.MouseEnter += (_, _) =>
            {
                if (!draggingOutlink && !draggingInputlink)
                {
                    button.Pen = selectedPen;
                }
            };
            button.MouseLeave += (_, _) => button.Pen = normalPen;
            button.MouseDown += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    e.Handled = true;
                }
            };
            button.Click += (_, e) =>
            {
                if (e.Button != MouseButtons.Left)
                {
                    return;
                }

                e.Handled = true;
                onBreak?.Invoke(request);
            };
            button.DoubleClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    e.Handled = true;
                }
            };

            BreakLinkButtons.Add((request, button));
            return button;
        }

        protected Color getColor(EReplyCategory t) =>
            t switch
            {
                EReplyCategory.REPLY_CATEGORY_PARAGON_INTERRUPT => paraintColor,
                EReplyCategory.REPLY_CATEGORY_RENEGADE_INTERRUPT => renintColor,
                EReplyCategory.REPLY_CATEGORY_AGREE => agreeColor,
                EReplyCategory.REPLY_CATEGORY_DISAGREE => disagreeColor,
                EReplyCategory.REPLY_CATEGORY_FRIENDLY => friendlyColor,
                EReplyCategory.REPLY_CATEGORY_HOSTILE => hostileColor,
                _ => connectionColor
            };

        internal static string GetReplyCategoryAcronym(EReplyCategory category) =>
            category switch
            {
                EReplyCategory.REPLY_CATEGORY_DEFAULT => "D",
                EReplyCategory.REPLY_CATEGORY_AGREE => "A",
                EReplyCategory.REPLY_CATEGORY_DISAGREE => "DI",
                EReplyCategory.REPLY_CATEGORY_FRIENDLY => "F",
                EReplyCategory.REPLY_CATEGORY_HOSTILE => "H",
                EReplyCategory.REPLY_CATEGORY_INVESTIGATE => "I",
                EReplyCategory.REPLY_CATEGORY_RENEGADE_INTERRUPT => "RI",
                EReplyCategory.REPLY_CATEGORY_PARAGON_INTERRUPT => "PI",
                _ => "D"
            };

        public static Pen CreateConnectionPen(Color baseColor, bool isHighlighted = false, bool isDimmed = false)
        {
            var key = (baseColor.ToArgb(), isHighlighted, isDimmed);
            lock (GdiCacheLock)
            {
                if (!CachedConnectionPens.TryGetValue(key, out var pen))
                {
                    int alpha = isDimmed ? DimmedConnectionAlpha : DefaultConnectionAlpha;
                    float width = isHighlighted ? HighlightedConnectionWidth : DefaultConnectionWidth;

                    pen = new Pen(Color.FromArgb(alpha, baseColor), width)
                    {
                        StartCap = System.Drawing.Drawing2D.LineCap.Round,
                        EndCap = System.Drawing.Drawing2D.LineCap.Round,
                        LineJoin = System.Drawing.Drawing2D.LineJoin.Round
                    };
                    CachedConnectionPens[key] = pen;
                }
                return pen;
            }
        }

        protected static Brush CreateTitleBoxBrush()
        {
            return titleBoxBrush is SolidBrush sb ? GetCachedSolidBrush(sb.Color) : GetCachedSolidBrush(boxColor);
        }

        protected static Brush CreateNodeBrush()
        {
            return _nodeBrush is SolidBrush sb ? GetCachedSolidBrush(sb.Color) : GetCachedSolidBrush(boxColor);
        }

        internal static T FindAncestor<T>(PNode node) where T : class
        {
            for (PNode current = node; current is not null; current = current.Parent)
            {
                if (current is T match)
                {
                    return match;
                }
            }

            return null;
        }

        public virtual void Dispose()
        {
            BreakLinkButtons.Clear();
            g = null;
            pcc = null;
            export = null;
        }
    }

    [DebuggerDisplay("DBox | #{" + nameof(NodeUID) + "}")]
    public abstract class DBox : DObj
    {
        public override IEnumerable<DiagEdEdge> Edges => Outlinks.SelectMany(l => l.Edges);
        internal override void CollectEdges(HashSet<DiagEdEdge> target)
        {
            for (int i = 0; i < Outlinks.Count; i++)
            {
                var edges = Outlinks[i].Edges;
                if (edges == null) continue;
                for (int j = 0; j < edges.Count; j++)
                {
                    target.Add(edges[j]);
                }
            }
        }
        protected static readonly Brush outputBrush = new SolidBrush(Color.Black);
        public static Color lineColor = Color.FromArgb(74, 63, 190);
        public static float LineScaleOption = 1.0f;
        public static bool LinesAtTop;
        public struct OutputLink
        {
            public PPath node;
            public List<int> Links;
            public int InputIndices;
            public string Desc;
            public string Detail;
            public List<DiagEdEdge> Edges;
            public EReplyCategory RCat;
        }

        public struct InputLink
        {
            public PPath node;
            public string Desc;
            public int index;
            public bool hasName;
            public List<DiagEdEdge> Edges;
        }

        protected PPath titleBox;
        protected PPath outLinkBox;
        public readonly List<OutputLink> Outlinks = new List<OutputLink>();
        protected readonly OutputDragHandler outputDragHandler;
        protected PPath CreateActionLinkBox() => PPath.CreateRectangle(0, -4, 10, 8);

        protected DBox(ConvGraphEditor ConvGraphEditor)
            : base(ConvGraphEditor)
        {
            outputDragHandler = new OutputDragHandler(ConvGraphEditor, this);
        }

        protected PBasicInputEventHandler CreateOutgoingLinkDoubleClickHandler(int linkIndex)
        {
            var handler = new PBasicInputEventHandler();
            handler.DoubleClick = (_, e) =>
            {
                if (this is DiagNode diagNode && e.Button == MouseButtons.Left)
                {
                    diagNode.EditOutgoingLink(linkIndex);
                    e.Handled = true;
                }
            };
            return handler;
        }

        public override void CreateConnections(IList<DObj> objects)
        {
            var nodesById = new Dictionary<int, DiagNode>(objects.Count);
            for (int i = 0; i < objects.Count; i++)
            {
                if (objects[i] is DiagNode diagNode)
                {
                    nodesById.TryAdd(diagNode.NodeID, diagNode);
                }
            }
            CreateConnections(nodesById);
        }

        public override void CreateConnections(IReadOnlyDictionary<int, DiagNode> nodesById)
        {
            foreach (OutputLink outLink in Outlinks)
            {
                foreach (int link in outLink.Links)
                {
                    if (nodesById.TryGetValue(link, out DiagNode destAction))
                    {
                        PPath p1 = outLink.node;
                        var edge = new DiagEdEdge();
                        if (p1.Tag == null)
                            p1.Tag = new List<DiagEdEdge>();
                        ((List<DiagEdEdge>)p1.Tag).Add(edge);
                        destAction.InputEdges.Add(edge);
                        edge.BaseColor = getColor(outLink.RCat);
                        edge.ApplyVisualState(isHighlighted: false, isDimmed: false);
                        edge.start = p1;
                        edge.end = destAction;
                        edge.originator = this;
                        edge.inputIndex = outLink.InputIndices;
                        g.addEdge(edge);
                        outLink.Edges.Add(edge);
                    }
                }
            }
        }

        public void RecreateConnections(IList<DObj> objects)
        {
            var nodesById = new Dictionary<int, DiagNode>(objects.Count);
            for (int i = 0; i < objects.Count; i++)
            {
                if (objects[i] is DiagNode diagNode)
                {
                    nodesById.TryAdd(diagNode.NodeID, diagNode);
                }
            }
            RecreateConnections(nodesById);
        }

        public void RecreateConnections(IReadOnlyDictionary<int, DiagNode> nodesById)
        {
            HashSet<DiagNode> affectedDestinations = null;
            List<DiagEdEdge> createdEdges = null;
            foreach (OutputLink outLink in Outlinks)
            {
                foreach (int link in outLink.Links)
                {
                    if (nodesById.TryGetValue(link, out DiagNode destAction))
                    {
                        PPath p1 = outLink.node;
                        var edge = new DiagEdEdge();
                        if (p1.Tag == null)
                            p1.Tag = new List<DiagEdEdge>();
                        ((List<DiagEdEdge>)p1.Tag).Add(edge);
                        destAction.InputEdges.Add(edge);
                        edge.BaseColor = getColor(outLink.RCat);
                        edge.ApplyVisualState(isHighlighted: false, isDimmed: false);
                        edge.start = p1;
                        edge.end = destAction.InLinks != null && outLink.InputIndices >= 0 && outLink.InputIndices < destAction.InLinks.Count
                            ? destAction.InLinks[outLink.InputIndices].node
                            : destAction;
                        edge.originator = this;
                        edge.inputIndex = outLink.InputIndices;
                        g.edgeLayer.AddChild(edge);
                        outLink.Edges.Add(edge);
                        affectedDestinations ??= [];
                        affectedDestinations.Add(destAction);
                        createdEdges ??= [];
                        createdEdges.Add(edge);
                    }
                }
            }

            if (affectedDestinations != null)
            {
                foreach (DiagNode dest in affectedDestinations)
                {
                    dest.RefreshInputLinks();
                }
            }

            if (createdEdges != null)
            {
                foreach (DiagEdEdge edge in createdEdges)
                {
                    ConvGraphEditor.UpdateEdge(edge);
                }
            }
        }

        public void RemoveConnections()
        {
            foreach (OutputLink outLink in Outlinks)
            {
                DiagEdEdge[] edges = outLink.Edges.ToArray();
                foreach (var e in edges)
                {
                    if (e.GetEndOwner() is DiagNode destAction)
                    {
                        destAction.InputEdges.Remove(e);
                        if (destAction.InLinks != null)
                        {
                            foreach (var inputLink in destAction.InLinks)
                            {
                                while (inputLink.Edges?.Remove(e) == true)
                                {
                                }
                            }
                        }
                        destAction.SyncInputBreakButtons();
                    }

                    if (outLink.node?.Tag is List<DiagEdEdge> taggedEdges)
                    {
                        taggedEdges.Remove(e);
                        if (taggedEdges.Count == 0)
                        {
                            outLink.node.Tag = null;
                        }
                    }

                    g.edgeLayer.RemoveChild(e);
                }
                outLink.Edges.Clear();
            }
        }

        protected float GetTitleBox(string s, float w)
        {
            DText title = new DText(s, boxTextColor)
            {
                TextAlignment = StringAlignment.Center,
                ConstrainWidthToTextWidth = false,
                X = 0,
                Y = 3,
                Pickable = false
            };
            if (title.Width + 20 > w)
            {
                w = title.Width + 20;
            }
            title.Width = w;
            titleBox = PPath.CreateRectangle(0, 0, w, title.Height + 5);
            titleBox.Pen = outlinePen;
            titleBox.Brush = CreateTitleBoxBrush();
            titleBox.AddChild(title);
            titleBox.Pickable = false;
            return w;
        }

        protected float GetTitlePlusLineBox(string s, string l, string n, float w)
        {
            DText nodeID = new DText(n, boxTextColor) //Add node count to left side
            {
                TextAlignment = StringAlignment.Near,
                ConstrainWidthToTextWidth = false,
                X = 0,
                Y = 3,
                Pickable = false
            };
            float nodeIDWidth = nodeID.Width + 4;

            DText title = new DText(s, boxTextColor)
            {
                TextAlignment = StringAlignment.Center,
                ConstrainWidthToTextWidth = false,
                X = nodeIDWidth,
                Y = 3,
                Pickable = false
            };
            if (title.Width + nodeIDWidth + 20 > w)
            {
                w = title.Width + nodeIDWidth + 20;
            }
            title.Width = w - nodeIDWidth;

            float lineX = w / LineScaleOption + 5;
            float lineY = 3;
            if (LinesAtTop)
            {
                lineX = 2;
                lineY = -title.Height + 2;
            }
            DText line = null;
            if (LineScaleOption > 0)
            {
                line = new DText(l, lineColor, false, LineScaleOption) //Add line string to right side
                {
                    TextAlignment = StringAlignment.Near,
                    ConstrainWidthToTextWidth = false,
                    ConstrainHeightToTextHeight = false,
                    X = lineX,
                    Y = lineY,
                    Pickable = false
                };
            }

            titleBox = PPath.CreateRectangle(0, 0, w, title.Height + 5);
            titleBox.Pen = GetCachedPen(entryPenColor);
            if (NodeUID < 1000)
            {
                titleBox.Brush = GetCachedSolidBrush(entryColor);
            }
            else if (NodeUID < 2000)
            {
                titleBox.Brush = GetCachedSolidBrush(replyColor);
            }
            else
            {
                titleBox.Brush = CreateTitleBoxBrush();
            }
            titleBox.AddChild(nodeID);
            titleBox.AddChild(title);
            if (LineScaleOption > 0)
            {
                titleBox.AddChild(line);
            }
            titleBox.Pickable = false;
            return w;
        }

        protected class OutputDragHandler : PDragEventHandler
        {
            private readonly ConvGraphEditor ConvGraphEditor;
            private readonly DBox DObj;

            public OutputDragHandler(ConvGraphEditor graph, DBox obj)
            {
                ConvGraphEditor = graph;
                DObj = obj;
                MinDragStartDistance = 4f;
            }

            private static PNode ResolveDropTarget(PInputEventArgs e)
            {
                if (dragTarget != null)
                {
                    return dragTarget;
                }

                for (PNode node = e.InputManager?.MouseOver?.PickedNode; node is not null; node = node.Parent)
                {
                    if (node is PPath path
                        && global::LegendaryExplorer.DialogueEditor.DObj.FindAncestor<DiagNode>(path) is DiagNode inputOwner
                        && inputOwner.InLinks != null
                        && inputOwner.InLinks.Any(link => ReferenceEquals(link.node, path)))
                    {
                        return path;
                    }

                    if (node is DiagNode diagNode && diagNode.InLinks?.Count > 0)
                    {
                        return diagNode;
                    }
                }

                return null;
            }

            public override bool DoesAcceptEvent(PInputEventArgs e)
            {
                return (e.IsMouseEnterOrMouseLeave || (e.IsMouseEvent && e.Button == MouseButtons.Left)) && !e.Handled;
            }

            protected override void OnStartDrag(object sender, PInputEventArgs e)
            {
                DObj.MoveToBack();
                e.Handled = true;
                dragTarget = null;
                PNode p1 = ((PNode)sender).Parent;
                PNode p2 = (PNode)sender;
                var edge = new DiagEdEdge();
                if (p1.Tag == null)
                    p1.Tag = new List<DiagEdEdge>();
                if (p2.Tag == null)
                    p2.Tag = new List<DiagEdEdge>();
                ((List<DiagEdEdge>)p1.Tag).Add(edge);
                ((List<DiagEdEdge>)p2.Tag).Add(edge);
                edge.start = p1;
                edge.end = p2;
                Color dragColor = global::LegendaryExplorer.DialogueEditor.DObj.connectionColor;
                if (p1 is PPath startPath)
                {
                    if (startPath.Pen is not null)
                    {
                        dragColor = startPath.Pen.Color;
                    }
                    else if (startPath.Brush is SolidBrush brush)
                    {
                        dragColor = brush.Color;
                    }
                }
                edge.BaseColor = dragColor;
                edge.ApplyVisualState(isHighlighted: false, isDimmed: false);
                edge.originator = DObj;
                ConvGraphEditor.addEdge(edge);
                base.OnStartDrag(sender, e);
                draggingOutlink = true;
            }

            protected override void OnDrag(object sender, PInputEventArgs e)
            {
                base.OnDrag(sender, e);
                e.Handled = true;
                ConvGraphEditor.UpdateEdge(((List<DiagEdEdge>)((PNode)sender).Tag)[0]);
            }

            protected override void OnEndDrag(object sender, PInputEventArgs e)
            {
                DiagEdEdge edge = ((List<DiagEdEdge>)((PNode)sender).Tag)[0];
                ((PNode)sender).SetOffset(0, 0);
                ((List<DiagEdEdge>)((PNode)sender).Parent.Tag).Remove(edge);
                ConvGraphEditor.edgeLayer.RemoveChild(edge);
                ((List<DiagEdEdge>)((PNode)sender).Tag).RemoveAt(0);
                base.OnEndDrag(sender, e);
                draggingOutlink = false;

                PNode resolvedDropTarget = ResolveDropTarget(e);
                if (dragTarget is PPath highlightedInputPin)
                {
                    highlightedInputPin.Pen = GetCachedPen(connectionColor);
                }
                dragTarget = null;

                if (resolvedDropTarget != null)
                {
                    DObj.CreateOutlink(((PPath)sender).Parent, resolvedDropTarget);
                }
            }
        }

        public virtual void CreateOutlink(PNode n1, PNode n2) { }

        public void RemoveOutlink(DiagEdEdge edge)
        {
            for (int i = 0; i < Outlinks.Count; i++)
            {
                OutputLink outLink = Outlinks[i];
                for (int j = 0; j < outLink.Edges.Count; j++)
                {
                    DiagEdEdge DiagEdEdge = outLink.Edges[j];
                    if (DiagEdEdge == edge)
                    {
                        RemoveOutlinks(new[] { i });
                        return;
                    }
                }
            }
        }

        public virtual void RemoveOutlink(int linkconnection, int linkIndex) { }

        public virtual void RemoveOutlinks(IEnumerable<int> linkConnections)
        {
            foreach (int linkConnection in linkConnections.Distinct().OrderByDescending(index => index))
            {
                RemoveOutlink(linkConnection, 0);
            }
        }

        public int FindOutlinkIndex(DiagEdEdge edge) =>
            Outlinks.FindIndex(outlink => outlink.Edges.Contains(edge));

        protected void AttachOutputDragHandler(PPath linkNode, PPath dragger)
        {
            Color normalColor = linkNode.Pen?.Color ?? connectionColor;
            dragger.AddInputEventListener(outputDragHandler);
            dragger.MouseEnter += ReverseOutputLinkTarget_MouseEnter;
            dragger.MouseLeave += (sender, e) => ReverseOutputLinkTarget_MouseLeave(sender, e, normalColor);
        }

        private static bool IsValidReverseDragSource(DBox candidateOwner)
        {
            if (draggedInputOwner is DiagNodeEntry)
            {
                if (draggedInputIndex == 0)
                    return candidateOwner is DStart;
                if (draggedInputIndex == 1)
                    return candidateOwner is DiagNodeReply;
            }
            else if (draggedInputOwner is DiagNodeReply)
            {
                if (draggedInputIndex == 0)
                    return candidateOwner is DiagNodeEntry;
            }
            return false;
        }

        private static void ReverseOutputLinkTarget_MouseEnter(object sender, PInputEventArgs e)
        {
            if (draggingInputlink
                && sender is PNode { Parent: PPath linkNode }
                && FindAncestor<DBox>(linkNode) is DBox owner
                && IsValidReverseDragSource(owner)
                && owner.Outlinks.Any(link => ReferenceEquals(link.node, linkNode) && link.InputIndices == draggedInputIndex))
            {
                linkNode.Pen = selectedPen;
                dragTarget = linkNode;
            }
        }

        private static void ReverseOutputLinkTarget_MouseLeave(object sender, PInputEventArgs e, Color normalColor)
        {
            if (draggingInputlink && sender is PNode { Parent: PPath linkNode })
            {
                linkNode.Pen = GetCachedPen(normalColor);
                if (ReferenceEquals(dragTarget, linkNode))
                {
                    dragTarget = null;
                }
            }
        }

        internal static void RestoreOutputLinkTargetPen(PNode target)
        {
            if (target is not PPath linkNode || FindAncestor<DBox>(linkNode) is not DBox owner)
            {
                return;
            }

            int idx = owner.Outlinks.FindIndex(link => ReferenceEquals(link.node, linkNode));
            if (idx >= 0)
            {
                linkNode.Pen = GetCachedPen(owner.getColor(owner.Outlinks[idx].RCat));
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            if (outputDragHandler != null)
            {
                foreach (var x in Outlinks)
                {
                    if (x.node is { ChildrenCount: > 0 })
                    {
                        x.node[0].RemoveInputEventListener(outputDragHandler);
                    }
                }
            }
        }
    }

    [DebuggerDisplay("DStart | #{" + nameof(NodeUID) + "}")]
    public sealed class DStart : DBox
    {
        public int StartNumber;
        public int Order;
        private readonly DialogueEditorWindow Editor;

        public DStart(DialogueEditorWindow editor, int orderKey, int StartNbr, float x, float y, ConvGraphEditor ConvGraphEditor)
            : base(ConvGraphEditor)
        {
            NodeUID = 2000 + StartNbr;
            Editor = editor;
            Order = orderKey;
            string ordinal = DialogueEditorWindow.AddOrdinal(orderKey + 1);
            StartNumber = StartNbr;
            outlinePen = GetCachedPen(EventColor);
            listname = $"{ordinal} Start Node: {StartNbr}";

            float starty = 0;
            float w = 15;
            float midW = 50;
            GetTitleBox(listname, 20);

            w += titleBox.Width;
            OutputLink l = new OutputLink
            {
                Links = new List<int>(1) { StartNbr },
                InputIndices = 0,
                Edges = new List<DiagEdEdge>(),
                Desc = $"Out {StartNbr}",
                RCat = EReplyCategory.REPLY_CATEGORY_DEFAULT
            };
            l.node = CreateActionLinkBox();
            l.node.Brush = GetCachedSolidBrush(connectionColor);
            l.node.Pen = GetCachedPen(connectionColor);
            l.node.Pickable = false;

            PPath dragger = CreateActionLinkBox();
            dragger.Brush = mostlyTransparentBrush;
            dragger.Pen = GetCachedPen(connectionColor);
            dragger.X = l.node.X;
            dragger.Y = l.node.Y;
            AttachOutputDragHandler(l.node, dragger);
            l.node.AddChild(dragger);
            Outlinks.Add(l);
            outLinkBox = new PPath();
            DText t2 = new DText($"{StartNbr} :");
            float rowWidth = t2.Width + BreakLinkButtonSpacing + BreakLinkButtonSize + 10;
            if (rowWidth > midW) midW = rowWidth;
            t2.X = 0 - t2.Width;
            t2.Y = starty - 10;
            t2.Pickable = false;
            t2.AddChild(l.node);
            outLinkBox.AddChild(t2);
            float breakX = t2.X - BreakLinkButtonSpacing - BreakLinkButtonSize;
            float breakY = t2.Y + (t2.Height - BreakLinkButtonSize) / 2f;
            outLinkBox.AddChild(CreateBreakLinkButton(
                new DialogueBreakConnectionRequest(this, DialogueConnectionKind.Output, 0, l.Desc),
                breakX,
                breakY,
                req => Editor?.PromptOrBreakConnectionFromGraph(req)));
            outLinkBox.AddPolygon(new[] { new PointF(0, 0), new PointF(0, starty), new PointF(-0.5f * midW, starty + 30), new PointF(0 - midW, starty), new PointF(0 - midW, 0), new PointF(midW / -2, -30) });
            outLinkBox.Pickable = false;
            outLinkBox.Pen = outlinePen;
            outLinkBox.Brush = CreateNodeBrush();
            float h = titleBox.Height + 1;
            outLinkBox.TranslateBy(titleBox.Width / 2 + midW / 2, h + 30);

            h += outLinkBox.Height + 1;
            bounds = new RectangleF(0, 0, w, h);
            AddChild(titleBox);
            AddChild(outLinkBox);
            Pickable = true;
            SetOffset(x, y);
            MouseEnter += OnMouseEnter;
            MouseLeave += OnMouseLeave;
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
                    titleBox.Pen = selectedPen;
                    outLinkBox.Pen = selectedPen;
                    MoveToFront();
                }
                else
                {
                    titleBox.Pen = outlinePen;
                    outLinkBox.Pen = outlinePen;
                }
            }
        }

        public override void CreateOutlink(PNode n1, PNode n2)
        {
            DStart start = FindAncestor<DStart>(n1);
            DiagNode end = FindAncestor<DiagNode>(n2);
            if (start == null || end == null)
            {
                return;
            }

            if (end.GetType() != typeof(DiagNodeEntry))
            {
                MessageBox.Show("You cannot link start nodes to replies.\r\nStarts must link to entries.", "Dialogue Editor");
                return;
            }
            Editor.RetargetStartLinkInPlace(this, (DiagNodeEntry)end);
        }

        internal void RetargetLinkInPlace(DiagNodeEntry end)
        {
            if (end == null || Outlinks.Count == 0)
            {
                return;
            }

            OutputLink outLink = Outlinks[0];
            StartNumber = end.NodeID;
            NodeUID = 2000 + StartNumber;
            listname = $"{DialogueEditorWindow.AddOrdinal(Order + 1)} Start Node: {StartNumber}";
            outLink.Desc = $"Out {StartNumber}";
            outLink.Links.Clear();
            outLink.Links.Add(StartNumber);
            Outlinks[0] = outLink;

            if (titleBox != null && titleBox.Count() > 0 && titleBox[0] is DText titleText)
            {
                titleText.Text = listname;
            }
            if (outLinkBox != null && outLinkBox.Count() > 0 && outLinkBox[0] is DText linkText)
            {
                linkText.Text = $"{StartNumber} :";
                linkText.X = -linkText.Width;
                if (BreakLinkButtons.Count > 0)
                {
                    var (oldRequest, breakButton) = BreakLinkButtons[0];
                    BreakLinkButtons[0] = (oldRequest with { PinDesc = outLink.Desc }, breakButton);
                    breakButton.SetOffset(linkText.X - BreakLinkButtonSpacing - BreakLinkButtonSize,
                        linkText.Y + (linkText.Height - BreakLinkButtonSize) / 2f);
                }
            }

            if (end.InLinks == null || end.InLinks.Count == 0)
            {
                return;
            }

            foreach (DiagEdEdge edge in outLink.Edges.Distinct())
            {
                if (edge.GetEndOwner() is DiagNode oldEnd)
                {
                    oldEnd.InputEdges.Remove(edge);
                    if (oldEnd.InLinks != null)
                    {
                        foreach (InputLink inputLink in oldEnd.InLinks)
                        {
                            while (inputLink.Edges.Remove(edge))
                            {
                            }
                        }
                    }
                    oldEnd.SyncInputBreakButtons();
                }

                edge.inputIndex = 0;
                edge.end = end.InLinks[0].node;
                if (!end.InputEdges.Contains(edge))
                {
                    end.InputEdges.Add(edge);
                }
                if (!end.InLinks[0].Edges.Contains(edge))
                {
                    end.InLinks[0].Edges.Add(edge);
                }
                end.SyncInputBreakButtons();
                ConvGraphEditor.UpdateEdge(edge);
            }

            if (outLink.Edges.Count == 0)
            {
                RecreateConnections(Editor.CurrentObjects);
            }

            InvalidateFullBounds();
            InvalidatePaint();
        }

        public void OnMouseEnter(object sender, PInputEventArgs e)
        {
        }

        public void OnMouseLeave(object sender, PInputEventArgs e)
        {
        }

    }

    [DebuggerDisplay("DiagNode | #{NodeUID}")]
    public abstract class DiagNode : DBox
    {
        private static readonly Color SpeakerHighlightOutlineColor = Color.DarkOrange;
        public override IEnumerable<DiagEdEdge> Edges => (InLinks?.SelectMany(l => l.Edges) ?? Enumerable.Empty<DiagEdEdge>()).Union(base.Edges);
        internal override void CollectEdges(HashSet<DiagEdEdge> target)
        {
            base.CollectEdges(target);
            if (InLinks == null) return;
            for (int i = 0; i < InLinks.Count; i++)
            {
                var edges = InLinks[i].Edges;
                if (edges == null) continue;
                for (int j = 0; j < edges.Count; j++)
                {
                    target.Add(edges[j]);
                }
            }
        }
        public List<DiagEdEdge> InputEdges = new List<DiagEdEdge>();
        public List<InputLink> InLinks;
        protected PNode inputLinkBox;
        protected PPath box;
        protected float originalX;
        protected float originalY;
        public StructProperty NodeProp;
        public DialogueNodeExtended Node;
        public int NodeID;
        public ObservableCollectionExtended<ReplyChoiceNode> Links = new ObservableCollectionExtended<ReplyChoiceNode>();
        static readonly Color insideTextColor = Color.FromArgb(213, 213, 213);//white
        protected readonly InputDragHandler inputDragHandler;
        protected DialogueEditorWindow Editor;
        private RectangleF lineStrRefEditorBounds;
        private readonly List<PlotFieldEditorInfo> plotFieldEditors = [];
        private string plotSectionStateKey;
        private PNode plotChecksSection;
        private PNode plotTransitionsSection;
        private PNode matineeSection;
        private float plotSectionsStartY;
        private float baseBoxHeightWithoutPlotSections;
        private float nodeBoxWidth;
        private bool isSpeakerHighlighted;
        private readonly List<(int InputListIndex, PPath Button)> inputBreakButtons = [];

        public DiagNode(DialogueEditorWindow editor, DialogueNodeExtended node, float x, float y, ConvGraphEditor ConvGraphEditor)
            : base(ConvGraphEditor)
        {
            Editor = editor;
            Node = node;
            NodeProp = node.NodeProp;
            NodeID = Node.NodeCount;
            pcc = editor.Pcc;
            originalX = x;
            originalY = y;
            inputDragHandler = new InputDragHandler(ConvGraphEditor, this);

            plotSectionStateKey = BuildPlotSectionStateKey();
            var sectionStates = Editor?.PlotSectionStates;
            if (sectionStates != null && sectionStates.TryGetValue(plotSectionStateKey, out var savedState))
            {
                Node.PlotChecksExpanded = savedState.checksExpanded;
                Node.PlotTransitionsExpanded = savedState.transitionsExpanded;
                Node.MatineeExpanded = savedState.matineeExpanded;
            }
            else if (sectionStates != null)
            {
                sectionStates[plotSectionStateKey] = (Node.PlotChecksExpanded, Node.PlotTransitionsExpanded, Node.MatineeExpanded);
            }
        }

        private string BuildPlotSectionStateKey() =>
            $"{pcc?.FilePath}|{Editor?.SelectedConv?.Export?.UIndex}:{Node.IsReply}:{Node.NodeCount}";

        public void EditOutgoingLink(int linkIndex)
        {
            Editor?.EditGraphOutgoingLink(this, linkIndex);
        }

        public bool IsSpeakerHighlighted
        {
            get => isSpeakerHighlighted;
            set
            {
                if (isSpeakerHighlighted == value)
                {
                    return;
                }

                isSpeakerHighlighted = value;
                ApplyAccentVisualState();
            }
        }

        public void SyncIdentityFromNode()
        {
            NodeProp = Node.NodeProp;
            NodeID = Node.IsReply ? Node.NodeCount + 1000 : Node.NodeCount;
            NodeUID = NodeID;
            listname = $"{(Node.IsReply ? "R" : "E")}{Node.NodeCount} {Node.Line}";
            plotSectionStateKey = BuildPlotSectionStateKey();
        }

        private void SavePlotSectionState()
        {
            var sectionStates = Editor?.PlotSectionStates;
            if (sectionStates != null && !string.IsNullOrEmpty(plotSectionStateKey))
            {
                sectionStates[plotSectionStateKey] = (Node.PlotChecksExpanded, Node.PlotTransitionsExpanded, Node.MatineeExpanded);
            }
        }

        protected void ApplyAccentVisualState()
        {
            if (titleBox == null || box == null)
            {
                return;
            }

            if (IsSelected)
            {
                titleBox.Pen = selectedPen;
                box.Pen = selectedPen;
                MoveToFront();
                return;
            }

            var outlineColor = IsSpeakerHighlighted ? SpeakerHighlightOutlineColor : GetDefaultOutlineColor();
            var outline = GetCachedPen(outlineColor);
            titleBox.Pen = outline;
            box.Pen = outline;
        }

        private Color GetDefaultOutlineColor()
        {
            return NodeUID switch
            {
                < 1000 => entryPenColor,
                < 2000 => replyPenColor,
                _ => Color.Black
            };
        }

        private string GetListenerDisplayName()
        {
            var listener = Editor?.ListenersList?.FirstOrDefault(s => s.SpeakerID == Node.Listener);
            if (listener != null)
            {
                return listener.DisplayName;
            }

            return Node.Listener.ToString();
        }

        private PPath CreateNodeParticipantSelectorButton(float x, float y, bool isSpeaker)
        {
            var button = PPath.CreateRectangle(x, y, 12, 12);
            button.Brush = new SolidBrush(Color.FromArgb(30, boxTextColor));
            button.Pen = new Pen(Color.FromArgb(150, boxTextColor));

            button.Click += (_, e) =>
            {
                if (e.Button != MouseButtons.Left)
                {
                    return;
                }

                e.Handled = true;
                ShowNodeParticipantSelectorMenu(isSpeaker);
            };

            titleBox.AddChild(button);
            return button;
        }

        private void ShowNodeParticipantSelectorMenu(bool isSpeaker)
        {
            if (Editor?.SelectedConv == null || (isSpeaker && Node.IsReply))
            {
                return;
            }

            var menu = new ContextMenuStrip
            {
                ShowImageMargin = true,
                ShowCheckMargin = true
            };
            var participantIcon = CreateParticipantMenuIcon();
            menu.Disposed += (_, __) => participantIcon.Dispose();
            menu.Closed += (_, __) => Editor.Dispatcher.BeginInvoke(new Action(menu.Dispose));
            var source = isSpeaker ? Editor.SelectedSpeakerList : Editor.ListenersList;

            foreach (var speaker in source)
            {
                int speakerId = speaker.SpeakerID;
                var item = new ToolStripMenuItem(speaker.DisplayName)
                {
                    Checked = (isSpeaker ? Node.SpeakerIndex : Node.Listener) == speakerId,
                    Image = participantIcon
                };

                item.Click += (_, __) =>
                {
                    if (isSpeaker)
                    {
                        Editor.UpdateNodeSpeakerFromGraph(Node, speakerId);
                    }
                    else
                    {
                        Editor.UpdateNodeListenerFromGraph(Node, speakerId);
                    }
                };

                menu.Items.Add(item);
            }

            ApplyThemeToSelectorMenu(menu);

            if (menu.Items.Count > 0)
            {
                menu.Show(Cursor.Position);
            }
            else
            {
                menu.Dispose();
            }
        }

        private static Bitmap CreateParticipantMenuIcon()
        {
            var image = new Bitmap(16, 16);
            using var graphics = Graphics.FromImage(image);
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Color color = LegendaryExplorer.Misc.AppSettings.Settings.Global_DarkMode_Enabled
                ? Color.FromArgb(0xE0, 0xE0, 0xE0)
                : SystemColors.ControlText;
            using var brush = new SolidBrush(color);
            graphics.FillEllipse(brush, 5, 1, 6, 6);
            graphics.FillEllipse(brush, 2, 8, 12, 7);
            return image;
        }

        private static void ApplyThemeToSelectorMenu(ContextMenuStrip menu)
        {
            bool isDarkMode = LegendaryExplorer.Misc.AppSettings.Settings.Global_DarkMode_Enabled;
            if (isDarkMode)
            {
                Color bg = Color.FromArgb(0x2D, 0x2D, 0x30);
                Color fg = Color.FromArgb(0xE0, 0xE0, 0xE0);
                menu.Renderer = new DarkSelectorMenuRenderer();
                menu.BackColor = bg;
                menu.ForeColor = fg;
                foreach (ToolStripItem item in menu.Items)
                {
                    item.BackColor = bg;
                    item.ForeColor = fg;
                }
            }
            else
            {
                menu.Renderer = null;
                menu.RenderMode = ToolStripRenderMode.ManagerRenderMode;
                menu.BackColor = SystemColors.Control;
                menu.ForeColor = SystemColors.ControlText;
                foreach (ToolStripItem item in menu.Items)
                {
                    item.BackColor = SystemColors.Control;
                    item.ForeColor = SystemColors.ControlText;
                }
            }
        }

        private sealed class DarkSelectorMenuRenderer : ToolStripProfessionalRenderer
        {
            private static readonly Color BackgroundColor = Color.FromArgb(0x2D, 0x2D, 0x30);
            private static readonly Color BorderColor = Color.FromArgb(0x3F, 0x3F, 0x46);
            private static readonly Color SeparatorColor = Color.FromArgb(0x3F, 0x3F, 0x46);
            private static readonly Color HighlightColor = Color.FromArgb(0x3E, 0x3E, 0x42);
            private static readonly Color TextColor = Color.FromArgb(0xE0, 0xE0, 0xE0);
            private static readonly Color DisabledTextColor = Color.FromArgb(0x65, 0x65, 0x69);

            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                using var brush = new SolidBrush(BackgroundColor);
                e.Graphics.FillRectangle(brush, e.AffectedBounds);
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                using var pen = new Pen(BorderColor);
                var rect = new Rectangle(0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
                e.Graphics.DrawRectangle(pen, rect);
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                using var brush = new SolidBrush(e.Item.Selected && e.Item.Enabled ? HighlightColor : BackgroundColor);
                e.Graphics.FillRectangle(brush, new Rectangle(Point.Empty, e.Item.Size));
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? TextColor : DisabledTextColor;
                base.OnRenderItemText(e);
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                int y = e.Item.Height / 2;
                using var pen = new Pen(SeparatorColor);
                e.Graphics.DrawLine(pen, 0, y, e.Item.Width, y);
            }
        }

        private float BuildSpeakerListenerTitleBox(float minimumWidth)
        {
            string nodeIdText = Node.IsReply ? $"R{Node.NodeCount}" : $"E{Node.NodeCount}";
            string speakerText = $"S: {Node.SpeakerTag?.DisplayName ?? "Unknown"}";
            string listenerText = $"L: {GetListenerDisplayName()}";

            const float rowTextPadding = 2f;
            const float leftPadding = 4f;
            const float rightPadding = 4f;
            const float segmentSpacing = 8f;

            var nodeId = new DText(nodeIdText, boxTextColor)
            {
                TextAlignment = StringAlignment.Near,
                ConstrainWidthToTextWidth = false,
                Pickable = false
            };

            var speaker = new DText(speakerText, boxTextColor)
            {
                TextAlignment = StringAlignment.Near,
                ConstrainWidthToTextWidth = false,
                Pickable = !Node.IsReply
            };
            if (!Node.IsReply)
            {
                speaker.Tag = ConvGraphEditor.NonDraggableNodeTag;
                speaker.Click += (_, e) =>
                {
                    if (e.Button != MouseButtons.Left) return;
                    e.Handled = true;
                    ShowNodeParticipantSelectorMenu(true);
                };
            }

            var listener = new DText(listenerText, boxTextColor)
            {
                TextAlignment = StringAlignment.Near,
                ConstrainWidthToTextWidth = false,
                Pickable = true,
                Tag = ConvGraphEditor.NonDraggableNodeTag
            };
            listener.Click += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                e.Handled = true;
                ShowNodeParticipantSelectorMenu(false);
            };

            float rowHeight = MathF.Max(nodeId.Height, MathF.Max(speaker.Height, listener.Height)) + (rowTextPadding * 2);

            float x = leftPadding;
            nodeId.X = x;
            nodeId.Y = rowTextPadding;
            x += nodeId.Width + segmentSpacing;
            float divider1X = x - (segmentSpacing / 2);

            speaker.X = x;
            speaker.Y = rowTextPadding;
            x += speaker.Width + segmentSpacing;
            float divider2X = x - (segmentSpacing / 2);

            listener.X = x;
            listener.Y = rowTextPadding;
            x += listener.Width + rightPadding;

            float titleWidth = MathF.Max(minimumWidth, x);
            float titleHeight = rowHeight;

            titleBox = PPath.CreateRectangle(0, 0, titleWidth, titleHeight);
            titleBox.Pen = GetCachedPen(entryPenColor);
            if (NodeUID < 1000)
            {
                titleBox.Brush = GetCachedSolidBrush(entryColor);
            }
            else if (NodeUID < 2000)
            {
                titleBox.Brush = GetCachedSolidBrush(replyColor);
            }
            else
            {
                titleBox.Brush = CreateTitleBoxBrush();
            }

            var divider1 = PPath.CreateLine(divider1X, 2, divider1X, titleHeight - 2);
            divider1.Pen = GetCachedPen(Color.FromArgb(150, boxTextColor));
            divider1.Pickable = false;

            var divider2 = PPath.CreateLine(divider2X, 2, divider2X, titleHeight - 2);
            divider2.Pen = GetCachedPen(Color.FromArgb(150, boxTextColor));
            divider2.Pickable = false;

            titleBox.AddChild(nodeId);
            titleBox.AddChild(speaker);
            titleBox.AddChild(listener);
            titleBox.AddChild(divider1);
            titleBox.AddChild(divider2);

            titleBox.Pickable = false;
            return titleWidth;
        }

        private PNode CreateLineStringRefEditor(float width, float y)
        {
            float editorX = 4;
            float editorWidth = MathF.Max(width - 8, 80);
            const float searchButtonWidth = 18;
            float valueEditorWidth = editorWidth - searchButtonWidth;

            var text = new DText(Node.LineStrRef.ToString(), boxTextColor)
            {
                X = editorX + 4,
                Pickable = false,
                ConstrainWidthToTextWidth = false,
                Width = valueEditorWidth - 8
            };

            float editorHeight = MathF.Max(18, text.Height + 4);
            lineStrRefEditorBounds = new RectangleF(editorX, y, valueEditorWidth, editorHeight);
            text.Y = y + ((editorHeight - text.Height) / 2);

            var editorBox = PPath.CreateRectangle(editorX, y, valueEditorWidth, editorHeight);
            editorBox.Brush = CreateNodeBrush();
            editorBox.Pen = GetCachedPen(Color.FromArgb(120, boxTextColor));
            editorBox.Tag = ConvGraphEditor.NonDraggableNodeTag;

            editorBox.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left)
                {
                    return;
                }

                e.Handled = true;
                PointF relativeToNode = e.GetPositionRelativeTo(this);
                var clickOffsetInEditor = new PointF(relativeToNode.X - editorX, relativeToNode.Y - y);
                clickOffsetInEditor.X = MathF.Max(0, MathF.Min(valueEditorWidth, clickOffsetInEditor.X));
                clickOffsetInEditor.Y = MathF.Max(0, MathF.Min(editorHeight, clickOffsetInEditor.Y));
                Editor.BeginInlineLineStrRefEdit(this, Cursor.Position, valueEditorWidth, editorHeight, clickOffsetInEditor);
            };

            var searchButton = PPath.CreateRectangle(editorX + valueEditorWidth, y, searchButtonWidth, editorHeight);
            searchButton.Brush = GetCachedSolidBrush(Color.FromArgb(30, boxTextColor));
            searchButton.Pen = GetCachedPen(Color.FromArgb(150, boxTextColor));
            searchButton.Tag = ConvGraphEditor.NonDraggableNodeTag;
            searchButton.Click += (_, e) =>
            {
                if (e.Button != MouseButtons.Left)
                {
                    return;
                }

                e.Handled = true;
                Editor.SelectNodeLineStrRefFromTlkText(this);
            };

            var searchLabel = new DText("...", boxTextColor)
            {
                Pickable = false,
                ConstrainWidthToTextWidth = false,
                TextAlignment = StringAlignment.Center,
                X = editorX + valueEditorWidth,
                Y = y + ((editorHeight - text.Height) / 2),
                Width = searchButtonWidth
            };

            var container = new PNode();
            container.AddChild(editorBox);
            container.AddChild(text);
            container.AddChild(searchButton);
            container.AddChild(searchLabel);
            container.Pickable = true;
            return container;
        }

        private PNode CreateReplyStringRefPicker(int linkIndex, float x, float y, float width, float height)
        {
            var searchButton = PPath.CreateRectangle(x, y, width, height);
            searchButton.Brush = GetCachedSolidBrush(Color.FromArgb(30, boxTextColor));
            searchButton.Pen = GetCachedPen(Color.FromArgb(150, boxTextColor));
            searchButton.Tag = ConvGraphEditor.NonDraggableNodeTag;
            searchButton.MouseDown += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    e.Handled = true;
                }
            };
            searchButton.Click += (_, e) =>
            {
                if (e.Button != MouseButtons.Left)
                {
                    return;
                }

                e.Handled = true;
                if (e.Shift)
                {
                    int replyIndex = linkIndex >= 0 && linkIndex < Links.Count ? Links[linkIndex].Index : -1;
                    if (replyIndex >= 0 && replyIndex < (Editor.SelectedConv?.ReplyList.Count ?? 0))
                    {
                        Editor.SelectDialogueNodeByIndex(replyIndex, isReply: true, centerView: true);
                    }
                    return;
                }

                Editor.SelectGraphOutgoingLinkStrRefFromTlkText(this, linkIndex);
            };

            var searchLabel = new DText("...", boxTextColor)
            {
                Pickable = false,
                ConstrainWidthToTextWidth = false,
                TextAlignment = StringAlignment.Center,
                X = x,
                Width = width
            };
            searchLabel.Y = y + (height - searchLabel.Height) / 2;
            searchButton.AddChild(searchLabel);
            return searchButton;
        }

        private PNode CreateMatineeSection(float y, float width, out float sectionHeight)
        {
            var container = new PNode();
            float innerY = y;

            var divider = PPath.CreateLine(4, innerY, width - 4, innerY);
            divider.Pen = GetCachedPen(Color.FromArgb(120, boxTextColor));
            divider.Pickable = false;
            container.AddChild(divider);
            innerY += 3;

            string arrow = Node.MatineeExpanded ? "\u25BE" : "\u25B8";
            var arrowText = new DText(arrow, PlotHeaderColor, false)
            {
                TextAlignment = StringAlignment.Near,
                ConstrainWidthToTextWidth = true,
                X = 6,
                Y = innerY,
                Pickable = false
            };
            var headerLabel = new DText("Matinee", PlotHeaderColor, false)
            {
                TextAlignment = StringAlignment.Near,
                ConstrainWidthToTextWidth = false,
                X = arrowText.X + arrowText.Width + 8,
                Y = innerY,
                Pickable = false,
                Width = width - (arrowText.X + arrowText.Width + 14)
            };

            var headerHitBox = PPath.CreateRectangle(arrowText.X - 2, innerY, arrowText.Width + 6, arrowText.Height);
            headerHitBox.Brush = mostlyTransparentBrush;
            headerHitBox.Pen = null;
            headerHitBox.Pickable = true;
            headerHitBox.Tag = ConvGraphEditor.NonDraggableNodeTag;
            headerHitBox.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                e.Handled = true;
                Node.MatineeExpanded = !Node.MatineeExpanded;
                SavePlotSectionState();
                RefreshPlotSectionsInPlace();
                g?.Refresh();
            };

            container.AddChild(arrowText);
            container.AddChild(headerLabel);
            container.AddChild(headerHitBox);
            innerY += Math.Max(arrowText.Height, headerLabel.Height);

            if (Node.MatineeExpanded)
            {
                int exportId = Node.NodeProp.GetProp<IntProperty>("nExportID")?.Value ?? 0;
                int cameraIntimacy = Node.NodeProp.GetProp<IntProperty>("nCameraIntimacy")?.Value ?? 0;
                float interpLength = Node.InterpData?.GetProperty<FloatProperty>("InterpLength")?.Value ?? 0f;

                container.AddChild(CreatePlotFieldEditor(
                    "Interp Length:",
                    Node.InterpData != null ? interpLength.ToString("0.###", CultureInfo.InvariantCulture) : "No data",
                    "InterpLength",
                    ref innerY,
                    width,
                    false,
                    isEditable: Node.InterpData != null,
                    isFloatField: true));

                container.AddChild(CreatePlotFieldEditor(
                    "Export ID:",
                    exportId.ToString(),
                    "ExportID",
                    ref innerY,
                    width,
                    false,
                    isEditable: true));

                container.AddChild(CreatePlotFieldEditor(
                    "Cam Intimacy:",
                    cameraIntimacy.ToString(),
                    "CameraIntimacy",
                    ref innerY,
                    width,
                    false));
            }

            innerY += 3;
            sectionHeight = innerY - y;
            container.Pickable = false;
            return container;
        }

        public Rectangle GetLineStrRefEditorViewBounds()
        {
            if (g?.Camera == null || box == null)
            {
                return Rectangle.Empty;
            }

            RectangleF globalBounds = box.LocalToGlobal(lineStrRefEditorBounds);
            RectangleF screenBounds = g.Camera.ViewToLocal(globalBounds);
            return Rectangle.Round(screenBounds);
        }

        public void SyncInlineLineStrRefEditorPosition()
        {
            Editor?.UpdateInlineLineStrRefEditorPosition(this);
        }

        private static readonly float DefaultLineStrRefEditorHeight = MathF.Max(18f, DText.SingleLineHeight + 4f);

        private static float GetLineStringRefEditorHeight() => DefaultLineStrRefEditorHeight;

        private static readonly Color PlotHeaderColor = Color.FromArgb(218, 165, 32);
        private static readonly Color PlotLabelColor = Color.FromArgb(180, 180, 180);

        private static string GetLastPathSection(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath))
            {
                return "No data";
            }

            int lastDot = fullPath.LastIndexOf('.');
            return lastDot >= 0 && lastDot < fullPath.Length - 1
                ? fullPath[(lastDot + 1)..]
                : fullPath;
        }

        private PNode CreatePlotChecksSection(float y, float width, out float sectionHeight)
        {
            var container = new PNode();
            float innerY = y;

            // Divider line
            var divider = PPath.CreateLine(4, innerY, width - 4, innerY);
            divider.Pen = GetCachedPen(Color.FromArgb(120, boxTextColor));
            divider.Pickable = false;
            container.AddChild(divider);
            innerY += 3;

            // Only the arrow toggles collapse so the rest of the header can drag the node.
            string arrow = Node.PlotChecksExpanded ? "\u25BE" : "\u25B8";
            var arrowText = new DText(arrow, PlotHeaderColor, false)
            {
                TextAlignment = StringAlignment.Near,
                ConstrainWidthToTextWidth = true,
                X = 6,
                Y = innerY,
                Pickable = false
            };
            var headerLabel = new DText("Plot checks", PlotHeaderColor, false)
            {
                TextAlignment = StringAlignment.Near,
                ConstrainWidthToTextWidth = false,
                X = arrowText.X + arrowText.Width + 8,
                Y = innerY,
                Pickable = false,
                Width = width - (arrowText.X + arrowText.Width + 14)
            };

            var headerHitBox = PPath.CreateRectangle(arrowText.X - 2, innerY, arrowText.Width + 6, arrowText.Height);
            headerHitBox.Brush = mostlyTransparentBrush;
            headerHitBox.Pen = null;
            headerHitBox.Pickable = true;
            headerHitBox.Tag = ConvGraphEditor.NonDraggableNodeTag;
            headerHitBox.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                e.Handled = true;
                Node.PlotChecksExpanded = !Node.PlotChecksExpanded;
                SavePlotSectionState();
                RefreshPlotSectionsInPlace();
                g?.Refresh();
            };

            container.AddChild(arrowText);
            container.AddChild(headerLabel);
            container.AddChild(headerHitBox);
            innerY += Math.Max(arrowText.Height, headerLabel.Height);

            // Always-visible summary in header area for quick glance
            if (string.IsNullOrEmpty(Node.ConditionalPlotPath) && Node.ConditionalOrBool >= 0 && pcc != null)
            {
                Node.ConditionalPlotPath = Node.FiresConditional
                    ? PlotDatabases.FindPlotConditionalPathByID(Node.ConditionalOrBool, pcc.Game)
                    : PlotDatabases.FindPlotBoolPathByID(Node.ConditionalOrBool, pcc.Game);
            }

            if (Node.ConditionalOrBool >= 0)
            {
                string condKind = Node.FiresConditional ? "Cnd" : "Bool";
                string condSummary = $"{condKind}:{Node.ConditionalOrBool} ({Node.ConditionalParam}) {GetLastPathSection(Node.ConditionalPlotPath)}";
                var condSummaryText = new DText(condSummary, PlotLabelColor, false)
                {
                    TextAlignment = StringAlignment.Near,
                    ConstrainWidthToTextWidth = false,
                    ConstrainHeightToTextHeight = true,
                    X = 6,
                    Y = innerY,
                    Pickable = false,
                    Width = width - 12
                };
                container.AddChild(condSummaryText);

                if (!string.IsNullOrEmpty(Node.ConditionalPlotPath))
                {
                    var summaryOverlay = PPath.CreateRectangle(6, condSummaryText.Y, width - 12, condSummaryText.Height);
                    summaryOverlay.Brush = mostlyTransparentBrush;
                    summaryOverlay.Pen = null;
                    summaryOverlay.Pickable = true;
                    string fullPath = Node.ConditionalPlotPath;
                    summaryOverlay.MouseEnter += (_, _) => g?.ShowPlotTooltip(fullPath, Cursor.Position);
                    summaryOverlay.MouseLeave += (_, _) => g?.HidePlotTooltip();
                    container.AddChild(summaryOverlay);
                }

                innerY += condSummaryText.Height;
            }

            if (Node.PlotChecksExpanded)
            {
                // Conditional/Bool type — inline editable dropdown
                string typeLabel = Node.FiresConditional ? "Conditional" : "Bool";
                container.AddChild(CreatePlotFieldEditor("Cnd/Bool:", typeLabel,
                    "FiresConditional", ref innerY, width, true));

                // Conditional ID — inline editable box
                string cndLabel = Node.FiresConditional ? "Conditional" : "Bool";
                container.AddChild(CreatePlotFieldEditor($"{cndLabel}:", Node.ConditionalOrBool.ToString(),
                    "ConditionalOrBool", ref innerY, width, true));

                // Conditional Parameter — inline editable box
                container.AddChild(CreatePlotFieldEditor("Cnd Param:", Node.ConditionalParam.ToString(),
                    "ConditionalParam", ref innerY, width, true));

                // Plot path (always shown, resolved live from plot database)
                {
                    // Resolve now if not already cached
                    if (string.IsNullOrEmpty(Node.ConditionalPlotPath) && Node.ConditionalOrBool >= 0 && pcc != null)
                    {
                        Node.ConditionalPlotPath = Node.FiresConditional
                            ? PlotDatabases.FindPlotConditionalPathByID(Node.ConditionalOrBool, pcc.Game)
                            : PlotDatabases.FindPlotBoolPathByID(Node.ConditionalOrBool, pcc.Game);
                    }

                    string displayPath = !string.IsNullOrEmpty(Node.ConditionalPlotPath)
                        ? Node.ConditionalPlotPath
                        : "No data";
                    var pathLine = new DText(displayPath, PlotLabelColor, false)
                    {
                        TextAlignment = StringAlignment.Near, ConstrainWidthToTextWidth = false,
                        ConstrainHeightToTextHeight = true,
                        X = 6, Y = innerY, Pickable = false, Width = width - 12
                    };
                    container.AddChild(pathLine);
                    innerY += pathLine.Height;

                    // Tooltip overlay (only when a real path exists)
                    if (!string.IsNullOrEmpty(Node.ConditionalPlotPath))
                    {
                        var overlay = PPath.CreateRectangle(6, pathLine.Y, width - 12, pathLine.Height);
                        overlay.Brush = mostlyTransparentBrush;
                        overlay.Pen = null;
                        overlay.Pickable = true;
                        overlay.Tag = ConvGraphEditor.NonDraggableNodeTag;
                        overlay.MouseEnter += (_, _) => g?.ShowPlotTooltip(displayPath, Cursor.Position);
                        overlay.MouseLeave += (_, _) => g?.HidePlotTooltip();
                        overlay.MouseDown += (_, e) =>
                        {
                            if (e.Button != MouseButtons.Left) return;
                            e.Handled = true;
                            Editor?.OpenPlotToolFromGraph(this, false);
                        };
                        container.AddChild(overlay);
                    }
                }
            }

            innerY += 3;
            sectionHeight = innerY - y;
            container.Pickable = false;
            return container;
        }

        private PNode CreatePlotTransitionsSection(float y, float width, out float sectionHeight)
        {
            var container = new PNode();
            float innerY = y;

            // Divider line
            var divider = PPath.CreateLine(4, innerY, width - 4, innerY);
            divider.Pen = GetCachedPen(Color.FromArgb(120, boxTextColor));
            divider.Pickable = false;
            container.AddChild(divider);
            innerY += 3;

            // Only the arrow toggles collapse so the rest of the header can drag the node.
            string arrow = Node.PlotTransitionsExpanded ? "\u25BE" : "\u25B8";
            var arrowText = new DText(arrow, PlotHeaderColor, false)
            {
                TextAlignment = StringAlignment.Near,
                ConstrainWidthToTextWidth = true,
                X = 6,
                Y = innerY,
                Pickable = false
            };
            var headerLabel = new DText("Plot transitions", PlotHeaderColor, false)
            {
                TextAlignment = StringAlignment.Near,
                ConstrainWidthToTextWidth = false,
                X = arrowText.X + arrowText.Width + 8,
                Y = innerY,
                Pickable = false,
                Width = width - (arrowText.X + arrowText.Width + 14)
            };

            var headerHitBox = PPath.CreateRectangle(arrowText.X - 2, innerY, arrowText.Width + 6, arrowText.Height);
            headerHitBox.Brush = mostlyTransparentBrush;
            headerHitBox.Pen = null;
            headerHitBox.Pickable = true;
            headerHitBox.Tag = ConvGraphEditor.NonDraggableNodeTag;
            headerHitBox.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                e.Handled = true;
                Node.PlotTransitionsExpanded = !Node.PlotTransitionsExpanded;
                SavePlotSectionState();
                RefreshPlotSectionsInPlace();
                g?.Refresh();
            };

            container.AddChild(arrowText);
            container.AddChild(headerLabel);
            container.AddChild(headerHitBox);
            innerY += Math.Max(arrowText.Height, headerLabel.Height);

            // Always-visible summary in header area for quick glance
            if (string.IsNullOrEmpty(Node.TransitionPlotPath) && Node.Transition >= 0 && pcc != null)
            {
                Node.TransitionPlotPath = PlotDatabases.FindPlotTransitionPathByID(Node.Transition, pcc.Game);
            }

            if (Node.Transition >= 0)
            {
                string transSummary = $"Trans:{Node.Transition} ({Node.TransitionParam}) {GetLastPathSection(Node.TransitionPlotPath)}";
                var transSummaryText = new DText(transSummary, PlotLabelColor, false)
                {
                    TextAlignment = StringAlignment.Near,
                    ConstrainWidthToTextWidth = false,
                    ConstrainHeightToTextHeight = true,
                    X = 6,
                    Y = innerY,
                    Pickable = false,
                    Width = width - 12
                };
                container.AddChild(transSummaryText);

                if (!string.IsNullOrEmpty(Node.TransitionPlotPath))
                {
                    var summaryOverlay = PPath.CreateRectangle(6, transSummaryText.Y, width - 12, transSummaryText.Height);
                    summaryOverlay.Brush = mostlyTransparentBrush;
                    summaryOverlay.Pen = null;
                    summaryOverlay.Pickable = true;
                    string fullPath = Node.TransitionPlotPath;
                    summaryOverlay.MouseEnter += (_, _) => g?.ShowPlotTooltip(fullPath, Cursor.Position);
                    summaryOverlay.MouseLeave += (_, _) => g?.HidePlotTooltip();
                    container.AddChild(summaryOverlay);
                }

                innerY += transSummaryText.Height;
            }

            if (Node.PlotTransitionsExpanded)
            {
                // Transition ID — inline editable box
                container.AddChild(CreatePlotFieldEditor("Transition:", Node.Transition.ToString(),
                    "Transition", ref innerY, width, false));

                // Transition Parameter — inline editable box
                container.AddChild(CreatePlotFieldEditor("Trans Param:", Node.TransitionParam.ToString(),
                    "TransitionParam", ref innerY, width, false));

                // Plot path (always shown, resolved live from plot database)
                {
                    // Resolve now if not already cached
                    if (string.IsNullOrEmpty(Node.TransitionPlotPath) && Node.Transition >= 0 && pcc != null)
                    {
                        Node.TransitionPlotPath = PlotDatabases.FindPlotTransitionPathByID(Node.Transition, pcc.Game);
                    }

                    string displayPath = !string.IsNullOrEmpty(Node.TransitionPlotPath)
                        ? Node.TransitionPlotPath
                        : "No data";
                    var pathLine = new DText(displayPath, PlotLabelColor, false)
                    {
                        TextAlignment = StringAlignment.Near, ConstrainWidthToTextWidth = false,
                        ConstrainHeightToTextHeight = true,
                        X = 6, Y = innerY, Pickable = false, Width = width - 12
                    };
                    container.AddChild(pathLine);
                    innerY += pathLine.Height;

                    // Tooltip overlay (only when a real path exists)
                    if (!string.IsNullOrEmpty(Node.TransitionPlotPath))
                    {
                        var overlay = PPath.CreateRectangle(6, pathLine.Y, width - 12, pathLine.Height);
                        overlay.Brush = mostlyTransparentBrush;
                        overlay.Pen = null;
                        overlay.Pickable = true;
                        overlay.Tag = ConvGraphEditor.NonDraggableNodeTag;
                        overlay.MouseEnter += (_, _) => g?.ShowPlotTooltip(displayPath, Cursor.Position);
                        overlay.MouseLeave += (_, _) => g?.HidePlotTooltip();
                        overlay.MouseDown += (_, e) =>
                        {
                            if (e.Button != MouseButtons.Left) return;
                            e.Handled = true;
                            Editor?.OpenPlotToolFromGraph(this, true);
                        };
                        container.AddChild(overlay);
                    }
                }
            }

            innerY += 3;
            sectionHeight = innerY - y;
            container.Pickable = false;
            return container;
        }

        /// <summary>
        /// Creates an inline editable field box (like the LineStrRef editor) for a plot field.
        /// The box renders in the Piccolo graph; clicking it spawns a WinForms TextBox overlay at the exact position.
        /// </summary>
        private PNode CreatePlotFieldEditor(string label, string value, string fieldTag, ref float y, float width, bool isConditionalSection, bool isEditable = true, bool isFloatField = false)
        {
            float editorX = 4;
            float editorWidth = MathF.Max(width - 8, 80);
            bool hasPlotPickerButton = isEditable && fieldTag is "ConditionalOrBool" or "Transition";
            bool isTransitionField = fieldTag == "Transition";
            bool hasOpenPlotButton = hasPlotPickerButton && (isTransitionField || Node.FiresConditional);
            const float openButtonWidth = 18;
            const float buttonGap = 2;
            const float searchButtonWidth = 18;
            float rightButtonsWidth = hasPlotPickerButton
                ? (hasOpenPlotButton ? openButtonWidth + buttonGap + searchButtonWidth : searchButtonWidth)
                : 0;
            float valueEditorWidth = editorWidth - rightButtonsWidth;

            var labelText = new DText($"{label} ", PlotLabelColor, false)
            {
                X = editorX + 2, Pickable = false,
                ConstrainWidthToTextWidth = true
            };
            float labelWidth = labelText.Width;

            var valueText = new DText(value, boxTextColor, false)
            {
                X = editorX + labelWidth + 4, Pickable = false,
                ConstrainWidthToTextWidth = false,
                Width = MathF.Max(valueEditorWidth - labelWidth - 8, 12)
            };

            float editorHeight = MathF.Max(18, MathF.Max(labelText.Height, valueText.Height) + 4);
            var bounds = new RectangleF(editorX, y, valueEditorWidth, editorHeight);

            // Track this field's bounds for inline editing
            PlotFieldEditorInfo fieldInfo = null;
            if (isEditable)
            {
                fieldInfo = new PlotFieldEditorInfo { FieldTag = fieldTag, Bounds = bounds, IsConditionalSection = isConditionalSection, IsFloat = isFloatField };
                plotFieldEditors.Add(fieldInfo);
            }

            labelText.Y = y + ((editorHeight - labelText.Height) / 2);
            valueText.Y = y + ((editorHeight - valueText.Height) / 2);

            var editorBox = PPath.CreateRectangle(editorX, y, valueEditorWidth, editorHeight);
            editorBox.Brush = CreateNodeBrush();
            editorBox.Pen = GetCachedPen(Color.FromArgb(80, boxTextColor));
            if (isEditable)
            {
                editorBox.Tag = ConvGraphEditor.NonDraggableNodeTag;
            }

            if (fieldTag == "FiresConditional")
            {
                editorBox.DoubleClick += (_, e) =>
                {
                    if (!isEditable || e.Button != MouseButtons.Left)
                    {
                        return;
                    }

                    e.Handled = true;
                    Editor?.ToggleNodeFiresConditionalFromGraph(Node);
                };
            }
            else
            {
                // On click, spawn a TextBox overlay at this exact position (like LineStrRef editor)
                editorBox.MouseDown += (_, e) =>
                {
                    if (!isEditable)
                    {
                        return;
                    }
                    if (e.Button != MouseButtons.Left) return;
                    e.Handled = true;
                    Editor?.BeginInlinePlotFieldEdit(this, fieldInfo);
                };
            }

            var container = new PNode();
            container.AddChild(editorBox);
            container.AddChild(labelText);
            container.AddChild(valueText);

            if (hasOpenPlotButton)
            {
                int plotId = isTransitionField ? Node.Transition : Node.ConditionalOrBool;
                bool canOpen = plotId > 0;
                float openX = editorX + valueEditorWidth;

                Color baseFillColor = canOpen
                    ? Color.FromArgb(80, 48, 145, 210)
                    : Color.FromArgb(24, 48, 145, 210);
                Color hoverFillColor = Color.FromArgb(135, 62, 168, 235);
                Color borderColor = canOpen
                    ? Color.FromArgb(220, 95, 190, 245)
                    : Color.FromArgb(85, 95, 190, 245);
                Color iconColor = canOpen
                    ? Color.FromArgb(245, 230, 248, 255)
                    : Color.FromArgb(100, 180, 215, 235);

                string conditionalTargetName = pcc?.Game.IsGame3() == true ? "Conditionals Editor" : "Plot Database";
                string openTooltip = isTransitionField
                    ? (canOpen ? $"Open Transition {plotId} in Plot Editor" : "No transition set")
                    : (canOpen ? $"Open Conditional {plotId} in {conditionalTargetName}" : "No conditional set");

                var baseFillBrush = GetCachedSolidBrush(baseFillColor);
                var hoverFillBrush = GetCachedSolidBrush(hoverFillColor);
                var openButton = PPath.CreateRectangle(openX, y, openButtonWidth, editorHeight);
                openButton.Brush = baseFillBrush;
                openButton.Pen = GetCachedPen(borderColor);
                openButton.Tag = ConvGraphEditor.NonDraggableNodeTag;
                openButton.MouseEnter += (_, _) =>
                {
                    if (canOpen)
                    {
                        openButton.Brush = hoverFillBrush;
                        g?.Refresh();
                    }
                    g?.ShowPlotTooltip(openTooltip, Cursor.Position);
                };
                openButton.MouseLeave += (_, _) =>
                {
                    if (canOpen)
                    {
                        openButton.Brush = baseFillBrush;
                        g?.Refresh();
                    }
                    g?.HidePlotTooltip();
                };
                openButton.MouseDown += (_, e) =>
                {
                    if (e.Button == MouseButtons.Left)
                    {
                        e.Handled = true;
                    }
                };
                openButton.Click += (_, e) =>
                {
                    if (e.Button != MouseButtons.Left)
                    {
                        return;
                    }

                    e.Handled = true;
                    if (canOpen)
                    {
                        Editor?.OpenPlotToolFromGraph(this, isTransitionField);
                    }
                };

                // Vector "open in external editor" icon (box + top-right arrow) so it looks distinct from "..."
                float cx = openX + (openButtonWidth / 2f);
                float cy = y + (editorHeight / 2f);
                float left = cx - 4.5f;
                float right = cx + 4.5f;
                float top = cy - 4.5f;
                float bottom = cy + 4.5f;

                var iconPen = GetCachedPen(iconColor, 1.35f);
                PPath MakeIconLine(float x1, float y1, float x2, float y2)
                {
                    var line = PPath.CreateLine(x1, y1, x2, y2);
                    line.Pen = iconPen;
                    line.Pickable = false;
                    return line;
                }

                container.AddChild(openButton);
                // Open box (top-left, left, bottom, bottom-right)
                container.AddChild(MakeIconLine(cx + 0.5f, top + 1.5f, left, top + 1.5f));
                container.AddChild(MakeIconLine(left, top + 1.5f, left, bottom));
                container.AddChild(MakeIconLine(left, bottom, right - 1.5f, bottom));
                container.AddChild(MakeIconLine(right - 1.5f, bottom, right - 1.5f, cy - 0.5f));
                // Diagonal arrow pointing top-right
                container.AddChild(MakeIconLine(cx - 1.0f, cy + 1.0f, right, top));
                container.AddChild(MakeIconLine(right - 3.5f, top, right, top));
                container.AddChild(MakeIconLine(right, top, right, top + 3.5f));
            }

            if (hasPlotPickerButton)
            {
                float searchX = editorX + valueEditorWidth + (hasOpenPlotButton ? openButtonWidth + buttonGap : 0);
                string searchTooltip = isTransitionField
                    ? "Search Plot Transitions..."
                    : (Node.FiresConditional ? "Search Plot Conditionals..." : "Search Plot Bools...");

                var searchButton = PPath.CreateRectangle(searchX, y, searchButtonWidth, editorHeight);
                searchButton.Brush = GetCachedSolidBrush(Color.FromArgb(30, boxTextColor));
                searchButton.Pen = GetCachedPen(Color.FromArgb(150, boxTextColor));
                searchButton.Tag = ConvGraphEditor.NonDraggableNodeTag;
                searchButton.MouseEnter += (_, _) => g?.ShowPlotTooltip(searchTooltip, Cursor.Position);
                searchButton.MouseLeave += (_, _) => g?.HidePlotTooltip();
                searchButton.MouseDown += (_, e) =>
                {
                    if (e.Button == MouseButtons.Left)
                    {
                        e.Handled = true;
                    }
                };
                searchButton.Click += (_, e) =>
                {
                    if (e.Button != MouseButtons.Left)
                    {
                        return;
                    }

                    e.Handled = true;
                    Editor?.PickNodePlotFromGraph(this, isTransitionField);
                };

                var searchLabel = new DText("...", boxTextColor)
                {
                    Pickable = false,
                    ConstrainWidthToTextWidth = false,
                    TextAlignment = StringAlignment.Center,
                    X = searchX,
                    Y = y + ((editorHeight - valueText.Height) / 2),
                    Width = searchButtonWidth
                };

                container.AddChild(searchButton);
                container.AddChild(searchLabel);
            }
            container.Pickable = true;

            y += editorHeight;
            return container;
        }

        /// <summary>Gets the screen-space bounds for a plot field editor, for positioning a WinForms TextBox overlay.</summary>
        public Rectangle GetPlotFieldEditorViewBounds(PlotFieldEditorInfo fieldInfo)
        {
            if (g?.Camera == null || box == null) return Rectangle.Empty;
            RectangleF globalBounds = box.LocalToGlobal(fieldInfo.Bounds);
            RectangleF screenBounds = g.Camera.ViewToLocal(globalBounds);
            return Rectangle.Round(screenBounds);
        }

        /// <summary>Syncs the position of any active inline plot field editor when the node is dragged.</summary>
        public void SyncInlinePlotFieldEditorPosition()
        {
            Editor?.UpdateInlinePlotFieldEditorPosition(this);
        }

        public void RefreshPlotSectionsInPlace()
        {
            if (box == null || titleBox == null)
            {
                return;
            }

            Editor?.CancelInlinePlotFieldEditForNode(this);
            plotFieldEditors.Clear();

            if (plotChecksSection != null)
            {
                box.RemoveChild(plotChecksSection);
                plotChecksSection = null;
            }

            if (plotTransitionsSection != null)
            {
                box.RemoveChild(plotTransitionsSection);
                plotTransitionsSection = null;
            }

            if (matineeSection != null)
            {
                box.RemoveChild(matineeSection);
                matineeSection = null;
            }

            float nextSectionY = plotSectionsStartY;
            plotChecksSection = CreatePlotChecksSection(nextSectionY, nodeBoxWidth, out float checksSectionHeight);
            nextSectionY += checksSectionHeight;

            plotTransitionsSection = CreatePlotTransitionsSection(nextSectionY, nodeBoxWidth, out float transitionsSectionHeight);
            nextSectionY += transitionsSectionHeight;

            matineeSection = CreateMatineeSection(nextSectionY, nodeBoxWidth, out float matineeSectionHeight);
            nextSectionY += matineeSectionHeight;

            box.AddChild(plotChecksSection);
            box.AddChild(plotTransitionsSection);
            box.AddChild(matineeSection);

            float newBoxHeight = baseBoxHeightWithoutPlotSections + checksSectionHeight + transitionsSectionHeight + matineeSectionHeight;
            box.Bounds = new RectangleF(0, titleBox.Height + 2, nodeBoxWidth, newBoxHeight);
            Bounds = new RectangleF(0, 0, nodeBoxWidth, titleBox.Height + 2 + newBoxHeight);

            MoveToFront();
            InvalidateFullBounds();
            InvalidatePaint();
        }

        private bool _isSelected;
        public override bool IsSelected
        {
            get => _isSelected;
            set
            {
                _isSelected = value;
                ApplyAccentVisualState();
            }
        }

        public override void Layout(float x, float y)
        {
            plotFieldEditors.Clear();
            BreakLinkButtons.Clear();
            inputBreakButtons.Clear();
            if (NodeUID < 1000)
            {
                outlinePen = GetCachedPen(entryPenColor);
            }
            else if (NodeUID < 2000)
            {
                outlinePen = GetCachedPen(replyPenColor);
            }
            else
            {
                outlinePen = GetCachedPen(Color.Black);
            }
            float starty = 8;
            float w = 160;

            //OutputLinks
            outLinkBox = new PPath();
            float outW = 0;
            for (int i = 0; i < Outlinks.Count; i++)
            {
                string outLinkText = $"{Outlinks[i].Desc} ({GetReplyCategoryAcronym(Outlinks[i].RCat)})";
                if (!string.IsNullOrWhiteSpace(Outlinks[i].Detail))
                {
                    outLinkText = $"{outLinkText} {Outlinks[i].Detail}";
                }

                Color outLinkTextColor = Outlinks[i].RCat == EReplyCategory.REPLY_CATEGORY_DEFAULT
                    ? boxTextColor
                    : getColor(Outlinks[i].RCat);
                DText t2 = new DText(outLinkText, outLinkTextColor);
                if (i < Links.Count)
                {
                    var doubleClickHandler = CreateOutgoingLinkDoubleClickHandler(i);
                    t2.AddInputEventListener(doubleClickHandler);
                    if (Outlinks[i].node.Count() > 0)
                    {
                        Outlinks[i].node[0].AddInputEventListener(doubleClickHandler);
                    }
                    t2.Pickable = true;
                }
                if (!string.IsNullOrWhiteSpace(Outlinks[i].Detail))
                {
                    t2.ConstrainWidthToTextWidth = false;
                    t2.ConstrainHeightToTextHeight = true;
                    t2.Width = 180;
                }
                bool showTlkPicker = !Node.IsReply && i < Links.Count;
                bool showBreakButton = Outlinks[i].Links.Count > 0;
                const float pickerWidth = 18;
                const float pickerMargin = 4;
                const float buttonGap = 2;
                float breakWidth = showBreakButton ? BreakLinkButtonSize : 0;
                float rightControlsSpace = 0;
                if (showTlkPicker && showBreakButton)
                {
                    rightControlsSpace = pickerMargin + pickerWidth + buttonGap + breakWidth + pickerMargin;
                }
                else if (showTlkPicker)
                {
                    rightControlsSpace = pickerWidth + pickerMargin * 2;
                }
                else if (showBreakButton)
                {
                    rightControlsSpace = pickerMargin + breakWidth + pickerMargin;
                }
                float rowWidth = t2.Width + rightControlsSpace;
                float pickerHeight = MathF.Max(18, GetLineStringRefEditorHeight());
                float rowHeight = showTlkPicker
                    ? MathF.Max(t2.Height, pickerHeight)
                    : MathF.Max(t2.Height, showBreakButton ? BreakLinkButtonSize : 0);
                if (rowWidth + 10 > outW) outW = rowWidth + 10;
                t2.X = -rowWidth;
                t2.Y = starty + (rowHeight - t2.Height) / 2;
                if (showTlkPicker)
                {
                    outLinkBox.AddChild(CreateReplyStringRefPicker(i, -pickerWidth - pickerMargin,
                        starty + (rowHeight - pickerHeight) / 2, pickerWidth, pickerHeight));
                }
                if (showBreakButton)
                {
                    float breakX = showTlkPicker
                        ? -pickerMargin - pickerWidth - buttonGap - breakWidth
                        : -pickerMargin - breakWidth;
                    float breakY = starty + (rowHeight - BreakLinkButtonSize) / 2f;
                    outLinkBox.AddChild(CreateBreakLinkButton(
                        new DialogueBreakConnectionRequest(this, DialogueConnectionKind.Output, i, Outlinks[i].Desc),
                        breakX,
                        breakY,
                        req => Editor?.PromptOrBreakConnectionFromGraph(req)));
                }
                starty += rowHeight;
                if (!t2.Pickable)
                {
                    t2.Pickable = false;
                }
                Outlinks[i].node.TranslateBy(0, t2.Y + t2.Height / 2);
                t2.AddChild(Outlinks[i].node);
                outLinkBox.AddChild(t2);

                if (i < Outlinks.Count - 1)
                {
                    float dividerY = starty + 1;
                    PPath divider = PPath.CreateLine(-rowWidth, dividerY, 0, dividerY);
                    divider.Pen = GetCachedPen(Color.FromArgb(120, boxTextColor));
                    divider.Pickable = false;
                    outLinkBox.AddChild(divider);
                    starty += 3;
                }
            }
            outLinkBox.Pickable = false;
            float outY = starty;

            //InputLinks
            inputLinkBox = new PNode();
            GetInputLinks(Node);
            float inW = 0;
            float inY = 8;
            for (int i = 0; i < InLinks.Count; i++)
            {
                DText t2 = new DText(InLinks[i].Desc);
                t2.X = 3;
                t2.Y = inY;
                t2.Pickable = false;
                InLinks[i].node.X = -10;
                InLinks[i].node.Y = t2.Y + t2.Height / 2 - 5;
                t2.AddChild(InLinks[i].node);
                inputLinkBox.AddChild(t2);

                float breakX = t2.X + t2.Width + BreakLinkButtonSpacing;
                float breakY = t2.Y + (t2.Height - BreakLinkButtonSize) / 2f;
                PPath breakButton = CreateBreakLinkButton(
                    new DialogueBreakConnectionRequest(this, DialogueConnectionKind.Input, i, InLinks[i].Desc),
                    breakX,
                    breakY,
                    req => Editor?.PromptOrBreakConnectionFromGraph(req));
                inputLinkBox.AddChild(breakButton);
                inputBreakButtons.Add((i, breakButton));

                float rowRight = breakX + BreakLinkButtonSize;
                if (rowRight > inW) inW = rowRight;
                inY += t2.Height;
            }
            SyncInputBreakButtons();
            inputLinkBox.Pickable = false;
            if (inY > outY) starty = inY;
            if (inW + outW + 10 > w) w = inW + outW + 10;

            //TitleBox
            float tW = BuildSpeakerListenerTitleBox(w);
            if (tW > w)
            {
                w = tW;
                titleBox.Width = w;
            }
            titleBox.X = 0;
            titleBox.Y = 0;
            float bodyTopY = titleBox.Height + 2;
            float h = bodyTopY;

            //Inside Text +  Box
            string type = "";
            if (Node.IsReply)
            {
                string t = Node.ReplyType.ToString().Substring(6);
                type = $"{t}";
            }
            string spokenLine = string.IsNullOrWhiteSpace(Node.Line) ? string.Empty : $"{Node.Line}\r\n";
            string d = $"{spokenLine}{type}";

            DText insidetext = new DText(d, boxTextColor, true)
            {
                TextAlignment = StringAlignment.Center,
                ConstrainWidthToTextWidth = false,
                ConstrainHeightToTextHeight = true,
                X = 0,
                Y = bodyTopY + 5,
                Pickable = false
            };
            insidetext.Width = MathF.Max(w - 12, 140);
            h += insidetext.Height;
            float iw = insidetext.Width;
            if (iw > w) { w = iw; }

            // String ref editor (placed before plot sections)
            float nextSectionY = insidetext.Y + insidetext.Height;
            float lineStrRefEditorHeight = GetLineStringRefEditorHeight();
            h += lineStrRefEditorHeight;
            float lineStrRefY = nextSectionY + 3;
            nextSectionY += lineStrRefEditorHeight + 3;

            bool hasTlkSection = !string.IsNullOrWhiteSpace(Node.Line) || Node.LineStrRef >= 0;
            float connectionSectionY = nextSectionY + 5;
            inputLinkBox.TranslateBy(0, connectionSectionY);
            float connectionsBottomY = connectionSectionY + starty + 8;
            h = connectionsBottomY;

            // Plot conditional/bool and transition sections
            plotSectionsStartY = connectionsBottomY;
            baseBoxHeightWithoutPlotSections = connectionsBottomY - bodyTopY;

            // Always show plot checks section (matches Plot Control tab)
            plotChecksSection = CreatePlotChecksSection(connectionsBottomY, w, out float checksSectionHeight);
            h += checksSectionHeight;
            nextSectionY = connectionsBottomY + checksSectionHeight;

            // Always show plot transitions section (matches Plot Control tab)
            plotTransitionsSection = CreatePlotTransitionsSection(nextSectionY, w, out float transitionsSectionHeight);
            h += transitionsSectionHeight;
            nextSectionY += transitionsSectionHeight;

            // Matinee data section
            matineeSection = CreateMatineeSection(nextSectionY, w, out float matineeSectionHeight);
            h += matineeSectionHeight;
            nextSectionY += matineeSectionHeight;
            nodeBoxWidth = w;

            outLinkBox.TranslateBy(w, connectionSectionY);
            box = PPath.CreateRectangle(0, titleBox.Height + 2, w, h - (titleBox.Height + 2));
            box.Brush = CreateNodeBrush();
            box.Pen = outlinePen;
            box.Pickable = false;

            if (hasTlkSection)
            {
                float dividerY = connectionSectionY;
                PPath tlkDivider = PPath.CreateLine(4, dividerY, w - 4, dividerY);
                tlkDivider.Pen = GetCachedPen(Color.FromArgb(120, boxTextColor));
                tlkDivider.Pickable = false;
                box.AddChild(tlkDivider);
            }

            insidetext.TranslateBy((w - iw) / 2, 0);
            box.AddChild(insidetext);
            box.AddChild(CreateLineStringRefEditor(w, lineStrRefY));
            box.AddChild(plotChecksSection);
            box.AddChild(plotTransitionsSection);
            box.AddChild(matineeSection);
            Bounds = new RectangleF(0, 0, w, h);
            AddChild(box);
            AddChild(titleBox);
            AddChild(outLinkBox);
            AddChild(inputLinkBox);
            SetOffset(x, y);
            ApplyAccentVisualState();
        }
        public virtual void GetOutputLinks(DialogueNodeExtended node) { }
        public void GetInputLinks(DialogueNodeExtended node = null)
        {
            InLinks = new List<InputLink>();

            void CreateInputLink(string desc, int idx, bool hasName = true)
            {
                InputLink l = new InputLink
                {
                    Desc = desc,
                    hasName = hasName,
                    index = idx,
                    node = CreateActionLinkBox(),
                    Edges = new List<DiagEdEdge>()
                };
                l.node.Brush = GetCachedSolidBrush(connectionColor);
                l.node.Pen = GetCachedPen(connectionColor);
                l.node.MouseEnter += OnMouseEnter;
                l.node.MouseLeave += OnMouseLeave;
                l.node.AddInputEventListener(inputDragHandler);
                InLinks.Add(l);
            }

            if (node != null && !node.IsReply)
            {
                CreateInputLink("Start", 0, true);
            }
            CreateInputLink("In", 1, true);

            if (InputEdges.Any())
            {
                int numInputs = InLinks.Count;
                foreach (DiagEdEdge edge in InputEdges)
                {
                    int inputNum = edge.inputIndex;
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
                    //change the end of the edge to the input box, not the DiagNode
                    if (inputNum >= 0)
                    {
                        edge.end = InLinks[inputNum].node;
                        if (!InLinks[inputNum].Edges.Contains(edge))
                        {
                            InLinks[inputNum].Edges.Add(edge);
                        }
                    }
                }
            }
        }
        public void RefreshInputLinks()
        {
            if (InLinks == null)
            {
                return;
            }

            foreach (InputLink inputLink in InLinks)
            {
                inputLink.Edges.Clear();
            }

            foreach (DiagEdEdge edge in InputEdges.Distinct())
            {
                int inputNum = edge.inputIndex;
                if (inputNum >= 0 && inputNum < InLinks.Count)
                {
                    edge.end = InLinks[inputNum].node;
                    InLinks[inputNum].Edges.Add(edge);
                }
            }

            SyncInputBreakButtons();
        }

        internal void SyncInputBreakButtons()
        {
            if (InLinks == null)
            {
                return;
            }

            foreach ((int inputListIndex, PPath button) in inputBreakButtons)
            {
                bool hasConnections = inputListIndex >= 0
                                      && inputListIndex < InLinks.Count
                                      && InLinks[inputListIndex].Edges.Count > 0;
                button.Visible = hasConnections;
                button.Pickable = hasConnections;
            }
        }

        protected sealed class InputDragHandler : PDragEventHandler
        {
            private readonly ConvGraphEditor graphEditor;
            private readonly DiagNode owner;
            private DiagEdEdge activeEdge;
            private InputLink activeInputLink;
            private PNode fixedAnchor;

            public InputDragHandler(ConvGraphEditor graphEditor, DiagNode owner)
            {
                this.graphEditor = graphEditor;
                this.owner = owner;
                MinDragStartDistance = 4f;
            }

            public override bool DoesAcceptEvent(PInputEventArgs e)
            {
                return (e.IsMouseEnterOrMouseLeave || (e.IsMouseEvent && e.Button == MouseButtons.Left)) && !e.Handled;
            }

            protected override void OnStartDrag(object sender, PInputEventArgs e)
            {
                owner.MoveToBack();
                e.Handled = true;
                dragTarget = null;
                var inputNode = (PPath)sender;
                int inputIdx = owner.InLinks.FindIndex(link => ReferenceEquals(link.node, inputNode));
                if (inputIdx < 0)
                {
                    return;
                }
                activeInputLink = owner.InLinks[inputIdx];
                draggedInputIndex = inputIdx;
                draggedInputOwner = owner;
                fixedAnchor = new PNode { Pickable = false };
                fixedAnchor.SetBounds(inputNode.X, inputNode.Y, inputNode.Width, inputNode.Height);
                inputNode.Parent.AddChild(fixedAnchor);
                fixedAnchor.MoveToBack();
                activeEdge = new DiagEdEdge
                {
                    BaseColor = connectionColor,
                    start = inputNode,
                    end = fixedAnchor,
                    inputIndex = activeInputLink.index
                };
                activeEdge.ApplyVisualState(isHighlighted: false, isDimmed: false);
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
                    ConvGraphEditor.UpdateEdge(activeEdge);
                }
                if (activeInputLink.Edges != null)
                {
                    for (int i = 0; i < activeInputLink.Edges.Count; i++)
                    {
                        ConvGraphEditor.UpdateEdge(activeInputLink.Edges[i]);
                    }
                }
            }

            protected override void OnEndDrag(object sender, PInputEventArgs e)
            {
                var inputNode = (PPath)sender;
                inputNode.SetOffset(0, 0);
                if (activeInputLink.Edges != null)
                {
                    for (int i = 0; i < activeInputLink.Edges.Count; i++)
                    {
                        ConvGraphEditor.UpdateEdge(activeInputLink.Edges[i]);
                    }
                }
                if (activeEdge != null)
                {
                    graphEditor.edgeLayer.RemoveChild(activeEdge);
                }
                fixedAnchor?.Parent?.RemoveChild(fixedAnchor);
                activeEdge = null;
                activeInputLink = default;
                fixedAnchor = null;
                base.OnEndDrag(sender, e);
                e.Handled = true;
                draggingInputlink = false;
                draggedInputIndex = -1;
                draggedInputOwner = null;

                if (dragTarget != null)
                {
                    PNode target = dragTarget;
                    DBox.RestoreOutputLinkTargetPen(target);
                    dragTarget = null;
                    FindAncestor<DBox>(target)?.CreateOutlink(target, inputNode);
                }
            }
        }

        public void OnMouseEnter(object sender, PInputEventArgs e)
        {
            if (draggingOutlink)
            {
                ((PPath)sender).Pen = selectedPen;
                dragTarget = (PPath)sender;
            }
        }

        public void OnMouseLeave(object sender, PInputEventArgs e)
        {
            if (!draggingOutlink && !ReferenceEquals(dragTarget, sender))
            {
                return;
            }

            ((PPath)sender).Pen = GetCachedPen(connectionColor);
            if (ReferenceEquals(dragTarget, sender))
            {
                dragTarget = null;
            }
        }

        public override void Dispose()
        {
            inputBreakButtons.Clear();
            base.Dispose();
            if (inputDragHandler != null && InLinks != null)
            {
                foreach (var x in InLinks)
                {
                    x.node?.RemoveInputEventListener(inputDragHandler);
                }
            }
        }

        public abstract void CreateLink(DiagNode fromNode, DiagNode toNode);
    }

    public sealed class DiagNodeEntry : DiagNode
    {
        public DiagNodeEntry(DialogueEditorWindow editor, DialogueNodeExtended node, float x, float y, ConvGraphEditor ConvGraphEditor)
            : base(editor, node, x, y, ConvGraphEditor)
        {
            Node = node;
            NodeProp = node.NodeProp;
            NodeID = node.NodeCount;
            NodeUID = NodeID;
            originalX = x;
            originalY = y;
            listname = $"E{NodeID} {node.Line}";

            GetOutputLinks(Node);
        }

        private bool _isSelected;
        public override bool IsSelected
        {
            get => _isSelected;
            set
            {
                _isSelected = value;
                ApplyAccentVisualState();
            }
        }
        public override void GetOutputLinks(DialogueNodeExtended node)
        {
            if (node != null)
            {
                Links.Clear();
                Outlinks.Clear();
                var rcarray = NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew");
                if (rcarray != null)
                {
                    try
                    {
                        foreach (var rc in rcarray)
                        {
                            var replychoice = new ReplyChoiceNode(-1, "", -1, EReplyCategory.REPLY_CATEGORY_DEFAULT, "No data")
                            {
                                Order = Links.Count
                            };
                            var nIDprop = rc.GetProp<IntProperty>("nIndex");
                            if (nIDprop != null)
                            {
                                replychoice.Index = nIDprop.Value;
                            }

                            var strRefPara = rc.GetProp<StringRefProperty>("srParaphrase");
                            if (strRefPara != null)
                            {
                                replychoice.ReplyStrRef = strRefPara.Value;
                                replychoice.ReplyLine = GlobalFindStrRefbyID(replychoice.ReplyStrRef, pcc);
                            }

                            var rcatprop = rc.GetProp<EnumProperty>("Category");
                            if (rcatprop != null)
                            {
                                Enum.TryParse(rcatprop.Value.Name, out EReplyCategory eReply);
                                replychoice.RCategory = eReply;
                            }
                            Links.Add(replychoice);
                        }
                    }
                    catch
                    {
                        //ignore
                    }
                }
                if (Links.Count > 0)
                {
                    int n = 0;
                    foreach (var reply in Links)
                    {
                        OutputLink l = new OutputLink
                        {
                            Links = new List<int>(),
                            InputIndices = new int(),
                            Edges = new List<DiagEdEdge>(),
                            Desc = n.ToString(),
                            Detail = null,
                            RCat = reply.RCategory
                        };

                        int linkedOp = reply.Index + 1000;
                        l.Links.Add(linkedOp);
                        l.InputIndices = 0;

                        l.Desc = "R" + reply.Index;
                            if (!OutputNumbers)
                            {
                                l.Detail = reply.ReplyLine;
                            }
                        l.node = CreateActionLinkBox();
                        var linkcolor = getColor(reply.RCategory);
                        l.node.Brush = GetCachedSolidBrush(linkcolor);
                        l.node.Pen = GetCachedPen(linkcolor);
                        l.node.Pickable = false;

                        PPath dragger = CreateActionLinkBox();
                        dragger.Brush = mostlyTransparentBrush;
                        dragger.Pen = GetCachedPen(linkcolor);
                        dragger.X = l.node.X;
                        dragger.Y = l.node.Y;
                        AttachOutputDragHandler(l.node, dragger);
                        l.node.AddChild(dragger);
                        Outlinks.Add(l);
                        n++;
                    }
                }
                else //Create default node.
                {
                    OutputLink l = new OutputLink
                    {
                        Links = new List<int>(),
                        InputIndices = 0,
                        Edges = new List<DiagEdEdge>(),
                        Desc = "Out:",
                        RCat = EReplyCategory.REPLY_CATEGORY_DEFAULT,
                        node = CreateActionLinkBox()
                    };

                    l.node.Brush = GetCachedSolidBrush(connectionColor);
                    l.node.Pen = GetCachedPen(connectionColor);
                    l.node.Pickable = false;
                    PPath dragger = CreateActionLinkBox();
                    dragger.Brush = mostlyTransparentBrush;
                    dragger.Pen = GetCachedPen(connectionColor);
                    dragger.X = l.node.X;
                    dragger.Y = l.node.Y;
                    AttachOutputDragHandler(l.node, dragger);
                    l.node.AddChild(dragger);
                    Outlinks.Add(l);
                }
            }
        }
        public override void CreateOutlink(PNode n1, PNode n2)
        {
            DiagNode start = FindAncestor<DiagNode>(n1);
            DiagNode end = FindAncestor<DiagNode>(n2);
            if (start == null || end == null)
            {
                return;
            }

            CreateLink(start, end);
        }
        public override void RemoveOutlink(int linkconnection, int linkIndex)
        {
            RemoveOutlinks(new[] { linkconnection });
        }

        public override void RemoveOutlinks(IEnumerable<int> linkConnections)
        {
            var replyList = NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew");
            if (replyList == null)
            {
                return;
            }

            bool removed = false;
            foreach (int linkConnection in linkConnections.Distinct().OrderByDescending(index => index))
            {
                if (linkConnection >= 0 && linkConnection < replyList.Count)
                {
                    replyList.RemoveAt(linkConnection);
                    removed = true;
                }
            }

            if (removed)
            {
                NodeProp.Properties.AddOrReplaceProp(replyList);
                Editor.PushLocalGraphChanges(this);
            }
        }

        public override void CreateLink(DiagNode start, DiagNode end)
        {
            if (end.GetType() != typeof(DiagNodeReply))
            {
                MessageBox.Show("You cannot link entry nodes to entries.\r\nEntries must link to replies.", "Dialogue Editor");
                return;
            }
            var startNode = start.NodeID;
            var endNode = end.NodeID;

            var newReplyListProp = new ArrayProperty<StructProperty>("ReplyListNew");
            var oldReplyListProp = start.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew");
            DialogueLinkEditDialogResult linkOptions = Editor.PromptForNewEntryLinkOptions(start, end);
            if (linkOptions == null)
            {
                return;
            }

            if (oldReplyListProp != null && oldReplyListProp.Count > 0)
            {
                foreach (var rprop in oldReplyListProp)
                {
                    newReplyListProp.Add(rprop);
                }
            }
            newReplyListProp.Insert(Math.Clamp(linkOptions.SelectedOrder, 0, newReplyListProp.Count), new StructProperty("BioDialogReplyListDetails", new PropertyCollection
            {
                new IntProperty(endNode - 1000, "nIndex"),
                new StringRefProperty(linkOptions.ReplyStrRef, "srParaphrase"),
                new StrProperty("", "sParaphrase"),
                new EnumProperty(linkOptions.SelectedCategory, "EReplyCategory", Editor.Pcc.Game, "Category"),
                new NoneProperty()
            }));

            start.NodeProp.Properties.AddOrReplaceProp(newReplyListProp);
            Editor.EnsureInterruptTrackForReplyCategory(start.Node, linkOptions.SelectedCategory);
            Editor.PushLocalGraphChanges(start);
        }
    }

    public sealed class DiagNodeReply : DiagNode
    {
        public DiagNodeReply(DialogueEditorWindow editor, DialogueNodeExtended node, float x, float y, ConvGraphEditor ConvGraphEditor)
            : base(editor, node, x, y, ConvGraphEditor)
        {
            Editor = editor;
            Node = node;
            NodeProp = node.NodeProp;
            NodeID = Node.NodeCount + 1000;
            NodeUID = NodeID;
            listname = $"R{Node.NodeCount} {node.Line}";
            GetOutputLinks(Node);
            originalX = x;
            originalY = y;
        }
        private bool _isSelected;
        public override bool IsSelected
        {
            get => _isSelected;
            set
            {
                _isSelected = value;
                ApplyAccentVisualState();
            }
        }
        public override void GetOutputLinks(DialogueNodeExtended node)
        {
            if (node != null)
            {
                Outlinks.Clear();
                Links.Clear();
                var replytoEntryList = node.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList");
                if (replytoEntryList != null && replytoEntryList.Count > 0)
                {
                    int n = 0;
                    foreach (var prop in replytoEntryList)
                    {
                        OutputLink l = new OutputLink
                        {
                            Links = new List<int>(),
                            InputIndices = 1,
                            Edges = new List<DiagEdEdge>(),
                            Desc = n.ToString(),
                            RCat = EReplyCategory.REPLY_CATEGORY_DEFAULT
                        };

                        int linkedOp = prop.Value;
                        l.Links.Add(linkedOp);

                        l.Desc = "E" + linkedOp;
                        l.node = CreateActionLinkBox();
                        l.node.Brush = GetCachedSolidBrush(connectionColor);
                        l.node.Pen = GetCachedPen(connectionColor);
                        l.node.Pickable = false;
                        PPath dragger = CreateActionLinkBox();
                        dragger.Brush = mostlyTransparentBrush;
                        dragger.Pen = GetCachedPen(connectionColor);
                        dragger.X = l.node.X;
                        dragger.Y = l.node.Y;
                        AttachOutputDragHandler(l.node, dragger);
                        l.node.AddChild(dragger);
                        Outlinks.Add(l);

                        //Add to links package (0-based Order matching DiagNodeEntry)
                        var replychoice = new ReplyChoiceNode(linkedOp, "", -1, EReplyCategory.REPLY_CATEGORY_DEFAULT, "No data")
                        {
                            Order = n
                        };
                        Links.Add(replychoice);
                        n++;
                    }
                }
                else //Create default node.
                {
                    OutputLink l = new OutputLink
                    {
                        Links = new List<int>(),
                        InputIndices = 1,
                        Edges = new List<DiagEdEdge>(),
                        Desc = "Out:",
                        RCat = EReplyCategory.REPLY_CATEGORY_DEFAULT,
                        node = CreateActionLinkBox()
                    };

                    l.node.Brush = GetCachedSolidBrush(connectionColor);
                    l.node.Pen = GetCachedPen(connectionColor);
                    l.node.Pickable = false;
                    PPath dragger = CreateActionLinkBox();
                    dragger.Brush = mostlyTransparentBrush;
                    dragger.Pen = GetCachedPen(connectionColor);
                    dragger.X = l.node.X;
                    dragger.Y = l.node.Y;
                    AttachOutputDragHandler(l.node, dragger);
                    l.node.AddChild(dragger);
                    Outlinks.Add(l);
                }
            }
        }
        public override void CreateOutlink(PNode n1, PNode n2)
        {
            DiagNode start = FindAncestor<DiagNode>(n1);
            DiagNode end = FindAncestor<DiagNode>(n2);
            if (start == null || end == null)
            {
                return;
            }

            CreateLink(start, end);
        }
        public override void RemoveOutlink(int linkconnection, int linkIndex)
        {
            RemoveOutlinks(new[] { linkconnection });
        }

        public override void RemoveOutlinks(IEnumerable<int> linkConnections)
        {
            var entryList = NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList");
            if (entryList == null)
            {
                return;
            }

            bool removed = false;
            foreach (int linkConnection in linkConnections.Distinct().OrderByDescending(index => index))
            {
                if (linkConnection >= 0 && linkConnection < entryList.Count)
                {
                    entryList.RemoveAt(linkConnection);
                    removed = true;
                }
            }

            if (removed)
            {
                NodeProp.Properties.AddOrReplaceProp(entryList);
                Editor.PushLocalGraphChanges(this);
            }
        }

        public override void CreateLink(DiagNode start, DiagNode end)
        {
            if (end.GetType() != typeof(DiagNodeEntry))
            {
                MessageBox.Show("You cannot link reply nodes to replies.\r\nReplies must link to entries.", "Dialogue Editor");
                return;
            }

            var startNode = start.NodeID;
            var endNode = end.NodeID;

            var newEntriesProp = new ArrayProperty<IntProperty>("EntryList");
            var oldEntriesProp = start.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList");
            int insertionIndex = Editor.PromptForLinkInsertionIndex("Choose where the new link should be inserted in the node's outgoing link list.", oldEntriesProp?.Count ?? 0) ?? -1;
            if (insertionIndex < 0)
            {
                return;
            }
            if (oldEntriesProp != null)
            {
                foreach (var i in oldEntriesProp)
                {
                    newEntriesProp.Add(i);
                }
            }

            newEntriesProp.Insert(Math.Clamp(insertionIndex, 0, newEntriesProp.Count), new IntProperty(endNode));
            start.NodeProp.Properties.AddOrReplaceProp(newEntriesProp);  //Push to Property

            Editor.PushLocalGraphChanges(start);
        }
    }
    public class DText : PText
    {
        private static readonly Font GraphFont = AppTypography.CreateGraphDrawingFont();
        private static readonly float GraphFontSizeInPoints = GraphFont.SizeInPoints;
        internal static readonly float SingleLineHeight = GraphFont.GetHeight();
        private static readonly StringFormat NearStringFormat = new() { Alignment = StringAlignment.Near };
        private static readonly StringFormat CenterStringFormat = new() { Alignment = StringAlignment.Center };
        private static readonly StringFormat FarStringFormat = new() { Alignment = StringAlignment.Far };
        public bool shadowRendering { get; set; }

        public DText(string s, bool shadows = true, float scale = 1)
            : base(s, DObj.GetCachedSolidBrush(DObj.boxTextColor), GraphFont, GraphFontSizeInPoints, 0, 0)
        {
            base.GlobalScale = scale;
            shadowRendering = shadows;
        }

        public DText(string s, Color c, bool shadows = true, float scale = 1)
            : base(s, DObj.GetCachedSolidBrush(c), GraphFont, GraphFontSizeInPoints, 0, 0)
        {
            base.GlobalScale = scale;
            shadowRendering = shadows;
        }

        private static StringFormat GetStringFormat(StringAlignment alignment) => alignment switch
        {
            StringAlignment.Center => CenterStringFormat,
            StringAlignment.Far => FarStringFormat,
            _ => NearStringFormat
        };

        protected override void Paint(PPaintContext paintContext)
        {
            paintContext.Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            //paints dropshadow
            if (shadowRendering && paintContext.Scale >= 1 && base.Text != null && base.TextBrush != null && base.Font != null)
            {
                Graphics g = paintContext.Graphics;
                float renderedFontSize = FontSizeInPoints * paintContext.Scale;
                if (renderedFontSize >= PUtil.GreekThreshold && renderedFontSize < PUtil.MaxFontSize)
                {
                    RectangleF shadowbounds = Bounds;
                    shadowbounds.Offset(1, 1);
                    g.DrawString(base.Text, base.Font, Brushes.Black, shadowbounds, GetStringFormat(base.TextAlignment));
                }
            }
            base.Paint(paintContext);
        }
    }
}
