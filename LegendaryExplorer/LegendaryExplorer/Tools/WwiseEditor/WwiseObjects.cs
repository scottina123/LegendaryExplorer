using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorerCore.Gammtek.Extensions;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Helpers;
using Color = System.Drawing.Color;
using WwiseStreamHelper = LegendaryExplorer.UnrealExtensions.AudioStreamHelper;

namespace LegendaryExplorer.Tools.WwiseEditor
{
    /// <summary>A link between a port of one node and another node, drawn as a bezier curve.</summary>
    public abstract class WwiseEdEdge
    {
        /// <summary>The port the link leaves from.</summary>
        public WwiseLinkAnchor start;

        /// <summary>The node the link points at.</summary>
        public WwiseHircObjNode end;

        /// <summary>The node that owns <see cref="start"/>.</summary>
        public WwiseHircObjNode originator;

        public Pen Pen { get; set; }

        /// <summary>The curve, in graph coordinates (set by <see cref="WwiseGraphEditor.UpdateEdge"/>).</summary>
        public Geometry Geometry { get; internal set; }
    }

    public class VarEdge : WwiseEdEdge
    {
    }

    public class ActionEdge : WwiseEdEdge
    {
    }

    public enum WwiseHircReferenceKind
    {
        Operation,
        HierarchyChild,
        Effect,
        Attenuation,
        OutputBus
    }

    /// <summary>A link port on a node: the small box links are drawn from.</summary>
    public sealed class WwiseLinkAnchor
    {
        /// <summary>Ports are outlined with a 1px pen; like the old graph, their bounds include half of it.</summary>
        private const double StrokeOutset = 0.5;

        internal WwiseLinkAnchor(WwiseHircObjNode owner, Rect localRect, Brush fill)
        {
            Owner = owner;
            LocalRect = localRect;
            Fill = fill;
        }

        public WwiseHircObjNode Owner { get; }

        /// <summary>The port's box in its node's coordinates.</summary>
        public Rect LocalRect { get; internal set; }

        public Brush Fill { get; }

        /// <summary>The port's bounds (stroke included) in graph coordinates.</summary>
        public Rect GlobalBounds
        {
            get
            {
                Rect r = LocalRect;
                r.Offset(Owner.OffsetX, Owner.OffsetY);
                r.Inflate(StrokeOutset, StrokeOutset);
                return r;
            }
        }
    }

    /// <summary>
    /// A node of the Wwise graph: a HIRC object of a bank, or a package export linked to one.
    /// Nodes are plain objects that lay themselves out and draw into a <see cref="DrawingContext"/>;
    /// <see cref="WwiseGraphEditor"/> hosts and positions them.
    /// </summary>
    public abstract class WwiseHircObjNode : IDisposable
    {
        public WwiseGraphEditor g;
        private static Color _commentColor = Color.FromArgb(74, 63, 190);
        protected static Color commentColor => _commentColor;
        protected static readonly Color intColor = Color.FromArgb(34, 218, 218);//cyan
        protected static readonly Color floatColor = Color.FromArgb(23, 23, 213);//blue
        protected static readonly Color boolColor = Color.FromArgb(215, 37, 33); //red
        protected static readonly Color objectColor = Color.FromArgb(219, 39, 217);//purple
        protected static readonly Color interpDataColor = Color.FromArgb(222, 123, 26);//orange
        protected static readonly Color stringColor = Color.FromArgb(24, 219, 12);//lime green
        protected static readonly Color vectorColor = Color.FromArgb(127, 123, 32);//dark gold
        protected static readonly Color EventColor = Color.FromArgb(214, 30, 28);
        private static Color _boxTextColor = Color.FromArgb(255, 255, 128);
        protected static Color titleColor => _boxTextColor;
        private static Color _titleBoxColor = Color.FromArgb(112, 112, 112);
        protected static Brush titleBoxBrush => ToBrush(_titleBoxColor);
        private static Color _nodeBrushColor = Color.FromArgb(140, 140, 140);
        protected static Brush nodeBrush => ToBrush(_nodeBrushColor);
        protected static readonly Pen selectedPen = ToPen(Color.FromArgb(255, 255, 0));
        private static readonly Pen portPen = ToPen(Color.Black);
        private static readonly Brush defaultTextBrush = ToBrush(Color.White);
        private static readonly Brush shadowBrush = ToBrush(Color.Black);
        public static bool OutputNumbers;

        /// <summary>Pixels per DIP used to shape node text. Set by the graph from the monitor's DPI.</summary>
        internal static double TextPixelsPerDip = 1.0;

        public Rect posAtDragStart;

        public virtual bool IsSelected
        {
            get => _isSelected;
            set
            {
                _isSelected = value;
                if (value)
                {
                    MoveToFront();
                }
                Invalidate();
            }
        }
        private bool _isSelected;

        protected WwiseBankParsed.HIRCObject hircObject;
        protected readonly WwiseHircSemanticInfo? SemanticInfo;
        protected Pen outlinePen;
        private string _comment;

        public virtual uint ID => hircObject?.ID ?? 0;

        public string SemanticTypeName => SemanticInfo?.TypeName;
        public string EventPreview => SemanticInfo?.EventPreview;
        public IReadOnlyList<uint> ChildIds => SemanticInfo?.ChildIds ?? Array.Empty<uint>();
        public IReadOnlyList<uint> EffectIds => SemanticInfo?.EffectIds ?? Array.Empty<uint>();
        public uint? AttenuationId => SemanticInfo?.AttenuationId;
        public uint? OutputBusId => SemanticInfo?.OutputBusId;
        public uint? ParentId => SemanticInfo?.ParentId;

        /// <summary>The text shown above the node (its ID).</summary>
        public string Comment
        {
            get => _comment;
            protected set
            {
                _comment = value ?? "";
                RebuildCommentText();
            }
        }

        protected WwiseHircObjNode(WwiseBankParsed.HIRCObject hircObj, WwiseGraphEditor grapheditor,
            WwiseHircSemanticInfo? semanticInfo = null)
        {
            hircObject = hircObj;
            SemanticInfo = semanticInfo;
            g = grapheditor;
            Comment = GetComment();
        }

        #region Geometry and placement

        /// <summary>The node's own bounds, in its local coordinates.</summary>
        public Rect Bounds
        {
            get => _bounds;
            protected set
            {
                _bounds = value;
                _fullBounds = null;
            }
        }
        private Rect _bounds = new(0, 0, 0, 0);

        /// <summary>The bounds of the node and everything it draws (comment, ports, labels), in local coordinates.</summary>
        public virtual Rect FullBounds
        {
            get
            {
                if (_fullBounds is Rect cached)
                {
                    return cached;
                }

                Rect full = _bounds;
                if (_commentText != null)
                {
                    full.Union(_commentText.Bounds);
                }
                foreach (DrawItem item in _items)
                {
                    full.Union(item.Bounds);
                }
                _fullBounds = full;
                return full;
            }
        }
        private Rect? _fullBounds;

        /// <summary>The node's position in the graph.</summary>
        public double OffsetX { get; private set; }

        /// <inheritdoc cref="OffsetX"/>
        public double OffsetY { get; private set; }

        public Point Offset => new(OffsetX, OffsetY);

        public double X => _bounds.X;
        public double Y => _bounds.Y;
        public double Width => _bounds.Width;
        public double Height => _bounds.Height;

        /// <summary><see cref="Bounds"/> in graph coordinates.</summary>
        public Rect GlobalBounds
        {
            get
            {
                Rect r = _bounds;
                r.Offset(OffsetX, OffsetY);
                return r;
            }
        }

        /// <summary><see cref="FullBounds"/> in graph coordinates.</summary>
        public Rect GlobalFullBounds
        {
            get
            {
                Rect r = FullBounds;
                r.Offset(OffsetX, OffsetY);
                return r;
            }
        }

        public void SetOffset(double x, double y)
        {
            OffsetX = x;
            OffsetY = y;
            Host?.UpdatePosition();
        }

        public void OffsetBy(double dx, double dy) => SetOffset(OffsetX + dx, OffsetY + dy);

        /// <summary>Whether a graph-space point picks this node.</summary>
        public bool ContainsGraphPoint(Point graphPoint) =>
            HitTestLocal(new Point(graphPoint.X - OffsetX, graphPoint.Y - OffsetY));

        /// <summary>Whether a local-space point picks this node.</summary>
        protected virtual bool HitTestLocal(Point localPoint) => _bounds.Contains(localPoint);

        /// <summary>Whether this node's pickable area intersects a rectangle in local coordinates.</summary>
        public virtual bool Intersects(Rect localRect) => _bounds.IntersectsWith(localRect);

        /// <summary>Draw order among the graph's nodes; higher is drawn (and picked) first.</summary>
        internal int ZOrder { get; set; }

        /// <summary>The element that renders this node, while it is in a graph.</summary>
        internal WwiseNodeVisual Host { get; set; }

        /// <summary>Draws this node above every other node of its graph.</summary>
        public void MoveToFront() => g?.BringToFront(this);

        /// <summary>Redraws the node.</summary>
        protected void Invalidate() => Host?.InvalidateVisual();

        #endregion

        public virtual void Layout()
        {
        }
        public virtual void Layout(double x, double y) => SetOffset(x, y);
        protected string GetComment() => GetIDString(ID);

        public static string GetIDString(uint id)
        {
            if (Misc.AppSettings.Settings.Soundplorer_ReverseIDDisplayEndianness)
            {
                id = id.Swap();
            }

            return $"{id:X8}";
        }

        protected Color GetColor(HIRCType t)
        {
            return t switch
            {
                HIRCType.SoundSXFSoundVoice => intColor,
                HIRCType.EventAction => interpDataColor,
                HIRCType.Event => boolColor,
                HIRCType.ActorMixer => stringColor,
                _ => Color.Black
            };
        }

        public virtual void Dispose()
        {
            g = null;
        }

        public virtual IEnumerable<WwiseEdEdge> Edges => Outlinks.SelectMany(l => l.Edges).Cast<WwiseEdEdge>()
                                                                .Union(Varlinks.SelectMany(l => l.Edges)).Union(InputEdges);

        public List<InputLink> InLinks = new();
        public List<WwiseEdEdge> InputEdges = new();

        private static Color _connectionColor = Color.Black;
        private static Color _boxOutlineColor = Color.Black;
        protected static Brush outputBrush => ToBrush(_connectionColor);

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

        public static Color BoxOutlineColor
        {
            get => _boxOutlineColor;
            set => _boxOutlineColor = value;
        }

        public static Color ConnectionColor
        {
            get => _connectionColor;
            set => _connectionColor = value;
        }

        public struct OutputLink
        {
            public WwiseLinkAnchor node;
            public List<uint> Links;
            public string Desc;
            public List<ActionEdge> Edges;
            public WwiseHircReferenceKind ReferenceKind;
        }

        public struct VarLink
        {
            public WwiseLinkAnchor node;
            public List<uint> Links;
            public string Desc;
            public List<VarEdge> Edges;
        }

        public struct InputLink
        {
            public WwiseLinkAnchor node;
            public string Desc;
            public int index;
            public bool hasName;
            public List<ActionEdge> Edges;
        }

        public readonly List<OutputLink> Outlinks = new();
        public readonly List<VarLink> Varlinks = new();
        protected WwiseLinkAnchor CreateActionLinkBox(Brush fill) => new(this, new Rect(0, -4, 10, 8), fill);
        protected WwiseLinkAnchor CreateVarLinkBox(Brush fill) => new(this, new Rect(-4, 0, 8, 10), fill);

        /// <summary>Pen of the links that point at this node from a variable link port.</summary>
        protected virtual Pen IncomingVarLinkPen => ToPen(_connectionColor);

        public virtual void CreateConnections(IList<WwiseHircObjNode> objects)
        {
            foreach (OutputLink outLink in Outlinks)
            {
                foreach (uint idLink in outLink.Links)
                {
                    foreach (var destObj in objects.Except(objects.OfType<WExport>()))
                    {
                        if (destObj.ID == idLink)
                        {
                            var edge = new ActionEdge
                            {
                                Pen = ToPen(GetReferenceColor(outLink.ReferenceKind),
                                    outLink.ReferenceKind == WwiseHircReferenceKind.Operation ? 1 : 2),
                                start = outLink.node,
                                end = destObj,
                                originator = this
                            };
                            destObj.InputEdges.Add(edge);
                            g?.AddEdge(edge);
                            outLink.Edges.Add(edge);
                        }
                    }
                }
            }
            foreach (VarLink varLink in Varlinks)
            {
                foreach (uint link in varLink.Links)
                {
                    foreach (var destVar in objects)
                    {
                        if (destVar is WExport wExp && wExp.Export.UIndex == link || destVar is WGeneric wGen && wGen.ID == link)
                        {
                            var edge = new VarEdge
                            {
                                Pen = destVar.IncomingVarLinkPen,
                                start = varLink.node,
                                end = destVar,
                                originator = this
                            };
                            destVar.InputEdges.Add(edge);
                            g?.AddEdge(edge);
                            varLink.Edges.Add(edge);
                        }
                    }
                }
            }
        }

        protected virtual void GetLinks(){}

        internal static Color GetReferenceColor(WwiseHircReferenceKind kind) => kind switch
        {
            WwiseHircReferenceKind.HierarchyChild => Color.FromArgb(94, 183, 255),
            WwiseHircReferenceKind.Effect => Color.FromArgb(255, 214, 64),
            WwiseHircReferenceKind.Attenuation => Color.FromArgb(108, 210, 130),
            WwiseHircReferenceKind.OutputBus => Color.FromArgb(210, 135, 255),
            _ => _connectionColor
        };

        #region Drawing

        /// <summary>How a shape is outlined.</summary>
        protected enum OutlineKind
        {
            /// <summary>No outline.</summary>
            None,
            /// <summary>The node's outline pen; yellow while the node is selected.</summary>
            Node,
            /// <summary>A black 1px outline (link ports).</summary>
            Port
        }

        protected abstract class DrawItem
        {
            public abstract Rect Bounds { get; }
        }

        private sealed class ShapeItem : DrawItem
        {
            public Geometry Geometry;
            public Brush Fill;
            public OutlineKind Outline;
            public override Rect Bounds => Geometry.Bounds;
        }

        private sealed class PortItem : DrawItem
        {
            public WwiseLinkAnchor Anchor;
            public override Rect Bounds => Anchor.LocalRect;
        }

        /// <summary>A block of node text and its optional drop shadow.</summary>
        protected sealed class NodeText : DrawItem
        {
            private readonly FormattedText _text;
            private readonly FormattedText _shadow;
            private Point _origin;

            internal NodeText(string text, Brush brush, bool shadow, double centerInWidth)
            {
                text ??= "";
                _text = CreateFormattedText(text, brush);
                if (centerInWidth > 0)
                {
                    _text.MaxTextWidth = centerInWidth;
                    _text.TextAlignment = TextAlignment.Center;
                    Width = centerInWidth;
                }
                else
                {
                    Width = _text.WidthIncludingTrailingWhitespace;
                }
                Height = text.Length == 0 ? 0 : _text.Height;
                if (shadow && text.Length > 0)
                {
                    _shadow = CreateFormattedText(text, shadowBrush);
                    if (centerInWidth > 0)
                    {
                        _shadow.MaxTextWidth = centerInWidth;
                        _shadow.TextAlignment = TextAlignment.Center;
                    }
                }
            }

            public bool IsEmpty => Height == 0;
            public double Width { get; }
            public double Height { get; }

            public double X
            {
                get => _origin.X;
                set => _origin.X = value;
            }

            public double Y
            {
                get => _origin.Y;
                set => _origin.Y = value;
            }

            public override Rect Bounds => IsEmpty ? Rect.Empty : new Rect(_origin.X, _origin.Y, Width, Height);

            internal void Draw(DrawingContext dc, bool drawShadow)
            {
                if (IsEmpty)
                {
                    return;
                }
                if (drawShadow && _shadow != null)
                {
                    dc.DrawText(_shadow, new Point(_origin.X + 1, _origin.Y + 1));
                }
                dc.DrawText(_text, _origin);
            }

            internal void Translate(double dx, double dy)
            {
                _origin.X += dx;
                _origin.Y += dy;
            }
        }

        /// <summary>A group of draw items that is positioned as one block during layout.</summary>
        protected sealed class DrawGroup
        {
            private readonly List<object> _members = [];

            internal void Add(NodeText text) => _members.Add(text);
            internal void Add(WwiseLinkAnchor anchor) => _members.Add(anchor);

            /// <summary>Moves every text and port of the group.</summary>
            internal void Translate(double dx, double dy)
            {
                foreach (object member in _members)
                {
                    switch (member)
                    {
                        case NodeText text:
                            text.Translate(dx, dy);
                            break;
                        case WwiseLinkAnchor anchor:
                            Rect r = anchor.LocalRect;
                            r.Offset(dx, dy);
                            anchor.LocalRect = r;
                            break;
                    }
                }
            }
        }

        private readonly List<DrawItem> _items = [];
        private NodeText _commentText;

        /// <summary>Removes everything the node draws except its comment.</summary>
        protected void ClearDrawing()
        {
            _items.Clear();
            _fullBounds = null;
        }

        /// <summary>Adds a filled and/or outlined shape, drawn after everything added before it.</summary>
        protected void AddShape(Geometry geometry, Brush fill, OutlineKind outline)
        {
            if (geometry.CanFreeze)
            {
                geometry.Freeze();
            }
            _items.Add(new ShapeItem { Geometry = geometry, Fill = fill, Outline = outline });
            _fullBounds = null;
        }

        protected void AddText(NodeText text)
        {
            _items.Add(text);
            _fullBounds = null;
        }

        protected void AddPort(WwiseLinkAnchor anchor)
        {
            _items.Add(new PortItem { Anchor = anchor });
            _fullBounds = null;
        }

        /// <summary>White node text, with a drop shadow when zoomed in to 100% or more.</summary>
        protected static NodeText CreateText(string text) => new(text, defaultTextBrush, shadow: true, centerInWidth: 0);

        protected static NodeText CreateText(string text, Color color, bool shadow = true, double centerInWidth = 0) =>
            new(text, ToBrush(color), shadow, centerInWidth);

        private void RebuildCommentText()
        {
            _commentText = new NodeText(_comment, ToBrush(commentColor), shadow: false, centerInWidth: 0);
            _commentText.Y = -_commentText.Height;
            _fullBounds = null;
            Invalidate();
        }

        /// <summary>
        /// Builds the title bar: a box of at least <paramref name="w"/> wide with the centered title.
        /// Returns the box width.
        /// </summary>
        protected double GetTitleBox(string s, double w, out double titleHeight)
        {
            NodeText measure = CreateText(s, titleColor);
            if (measure.Width + 20 > w)
            {
                w = measure.Width + 20;
            }

            titleHeight = measure.Height + 5;
            return w;
        }

        /// <summary>Adds the title bar built by <see cref="GetTitleBox"/> at the final node width.</summary>
        protected void AddTitleBox(string s, double w, double titleHeight)
        {
            AddShape(new RectangleGeometry(new Rect(0, 0, w, titleHeight)), titleBoxBrush, OutlineKind.Node);
            NodeText title = CreateText(s, titleColor, shadow: true, centerInWidth: w);
            title.Y = 3;
            AddText(title);
        }

        /// <summary>Draws the node in its local coordinates.</summary>
        internal void Draw(DrawingContext dc, bool drawShadows)
        {
            _commentText?.Draw(dc, drawShadows);
            Pen nodePen = IsSelected ? selectedPen : outlinePen;
            foreach (DrawItem item in _items)
            {
                switch (item)
                {
                    case ShapeItem shape:
                        Pen pen = shape.Outline switch
                        {
                            OutlineKind.Node => nodePen,
                            OutlineKind.Port => portPen,
                            _ => null
                        };
                        dc.DrawGeometry(shape.Fill, pen, shape.Geometry);
                        break;
                    case PortItem port:
                        dc.DrawRectangle(port.Anchor.Fill, portPen, port.Anchor.LocalRect);
                        break;
                    case NodeText text:
                        text.Draw(dc, drawShadows);
                        break;
                }
            }
        }

        private static FormattedText CreateFormattedText(string text, Brush brush) =>
            new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, AppTypography.GraphTypeface,
                AppTypography.GraphFontSize, brush, TextPixelsPerDip);

        protected static Brush ToBrush(Color color)
        {
            var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(color.A, color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }

        protected static Pen ToPen(Color color, double thickness = 1)
        {
            var pen = new Pen(ToBrush(color), thickness);
            pen.Freeze();
            return pen;
        }

        #endregion
    }

    public sealed class WExport : WwiseHircObjNode
    {
        public const float RADIUS = 30;

        public override uint ID { get; }

        public readonly ExportEntry Export;

        private readonly NodeText val;
        private readonly Pen classPen;

        public string Value => _value;
        private readonly string _value;

        public WExport(ExportEntry entry, double x, double y, WwiseGraphEditor grapheditor)
            : base(null, grapheditor)
        {
            Export = entry;
            ID = GetExportId(Export);
            const double w = RADIUS * 2;
            const double h = RADIUS * 2;
            classPen = ToPen(Export.ClassName switch
            {
                "WwiseEvent" => boolColor,
                "WwiseStream" => intColor,
                _ => BoxOutlineColor
            });
            outlinePen = classPen;
            AddShape(new EllipseGeometry(new Rect(0, 0, w, h)), nodeBrush, OutlineKind.Node);
            Bounds = new Rect(0, 0, w, h);
            _value = GetValue();
            NodeText measure = CreateText(_value);
            val = CreateText(_value, Color.White, shadow: true, centerInWidth: measure.Width + 0.5);
            val.X = w / 2 - val.Width / 2;
            val.Y = h / 2 - val.Height / 2;
            AddText(val);
            SetOffset(x, y);
            Comment = "";
        }

        public string GetValue() => BuildDisplayValue(Export, TLKManagerWPF.GlobalFindStrRefbyID);

        internal static uint GetExportId(ExportEntry export)
        {
            if (export.ClassName == "WwiseEvent" && export.FileRef.Game == MEGame.LE2)
            {
                return export.GetBinaryData<WwiseEvent>().WwiseEventID;
            }

            return (export.GetProperty<IntProperty>("Id")?.Value ?? 0).ReinterpretAsUint();
        }

        internal static string BuildDisplayValue(ExportEntry export, Func<int, IMEPackage, string> resolveTlk)
        {
            string exportLabel = $"#{export.UIndex} {export.ObjectName.Instanced}";
            if (export.ClassName != "WwiseEvent"
                || WwiseHelper.GetTlkIdFromWwiseEventName(export.ObjectName.Name) is not int tlkId)
            {
                return exportLabel;
            }

            try
            {
                string tlkText = resolveTlk(tlkId, export.FileRef);
                if (!string.IsNullOrWhiteSpace(tlkText)
                    && !tlkText.Equals("No Data", StringComparison.OrdinalIgnoreCase))
                {
                    return $"{exportLabel}\nTLK {tlkId}: {tlkText.Trim().WordWrap(60)}";
                }
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Wwise Editor: Could not resolve TLK {tlkId}: {exception.Message}");
            }

            return exportLabel;
        }

        /// <summary>Links into an export take the export's class color.</summary>
        protected override Pen IncomingVarLinkPen => classPen;

        protected override bool HitTestLocal(Point localPoint) =>
            EllipseIntersects(new Rect(localPoint, localPoint)) || val.Bounds.Contains(localPoint);

        /// <summary>The circle and the label (which can be wider than the circle) are both pickable.</summary>
        public override bool Intersects(Rect localRect) =>
            EllipseIntersects(localRect) || val.Bounds.IntersectsWith(localRect);

        private bool EllipseIntersects(Rect localRect)
        {
            // Nearest point of the rectangle to the circle's center, in units of the radii.
            Rect b = Bounds;
            double rx = b.Width / 2, ry = b.Height / 2;
            double cx = b.X + rx, cy = b.Y + ry;
            double nx = (Math.Clamp(cx, localRect.Left, localRect.Right) - cx) / rx;
            double ny = (Math.Clamp(cy, localRect.Top, localRect.Bottom) - cy) / ry;
            return nx * nx + ny * ny <= 1;
        }
    }

    public sealed class WEvent : WwiseHircObjNode
    {
        public WwiseBankParsed.Event Event => (WwiseBankParsed.Event)hircObject;

        public WEvent(WwiseBankParsed.Event hircEvent, double x, double y, WwiseGraphEditor grapheditor,
            WwiseHircSemanticInfo? semanticInfo = null)
            : base(hircEvent, grapheditor, semanticInfo)
        {
            outlinePen = ToPen(EventColor);
            const string s = "Event";
            double starty = 0;
            double w = 15;
            double midW = 0;
            GetLinks();

            // Variable links: labels side by side, each with its port hanging below it.
            var varGroup = new DrawGroup();
            var varTexts = new List<NodeText>();
            var varPorts = new List<WwiseLinkAnchor>();
            double varHeight = 0;
            foreach (var varLink in Varlinks)
            {
                string d = string.Join(",", varLink.Links.Select(l => $"#{l}"));
                NodeText t2 = CreateText(d + "\n" + varLink.Desc);
                t2.X = w;
                t2.Y = 0;
                w += t2.Width + 20;
                varLink.node.LocalRect = Translated(varLink.node.LocalRect, t2.X + t2.Width / 2, t2.Y + t2.Height);
                varGroup.Add(t2);
                varGroup.Add(varLink.node);
                varTexts.Add(t2);
                varPorts.Add(varLink.node);
                if (varTexts.Count == 1)
                {
                    varHeight = t2.Height;
                }
            }

            // Output links: right-aligned labels inside a diamond-ended box, each with its port on the right edge.
            var outGroup = new DrawGroup();
            var outTexts = new List<NodeText>();
            var outPorts = new List<WwiseLinkAnchor>();
            for (int i = 0; i < Outlinks.Count; i++)
            {
                string linkDesc = Outlinks[i].Desc;
                if (OutputNumbers && Outlinks[i].Links.Any())
                {
                    linkDesc += $": {string.Join(",", Outlinks[i].Links.Select(l => $"#{l}"))}";
                }
                NodeText t2 = CreateText(linkDesc);
                if (t2.Width + 10 > midW) midW = t2.Width + 10;
                t2.X = 0 - t2.Width;
                t2.Y = starty + 3;
                starty += t2.Height + 6;
                Outlinks[i].node.LocalRect = Translated(Outlinks[i].node.LocalRect, 0, t2.Y + t2.Height / 2);
                outGroup.Add(t2);
                outGroup.Add(Outlinks[i].node);
                outTexts.Add(t2);
                outPorts.Add(Outlinks[i].node);
            }

            double tW = GetTitleBox(s, w, out double titleHeight);
            double titleWidth = tW;
            double varWidth = w;
            if (tW > w)
            {
                if (midW > tW)
                {
                    w = midW;
                    titleWidth = w;
                }
                else
                {
                    w = tW;
                }
                varWidth = w;
            }

            // The title box is outlined with a 1px pen; the old graph stacked its stroked height.
            double h = titleHeight + 1 + 1;
            double outDx = titleWidth / 2 + midW / 2;
            double outDy = h + 30;
            outGroup.Translate(outDx, outDy);
            var polygon = CreatePolygon(
                new Point(0, 0), new Point(0, starty), new Point(-0.5 * midW, starty + 30),
                new Point(0 - midW, starty), new Point(0 - midW, 0), new Point(midW / -2, -30));
            polygon.Transform = new TranslateTransform(outDx, outDy);
            h += starty + 60 + 1;
            double varTop = h;
            varGroup.Translate(0, varTop);
            h += varHeight;
            Bounds = new Rect(0, 0, w, h);

            // Draw order: title bar, link-export box, then the event-action box.
            AddTitleBox(s, titleWidth, titleHeight);
            if (Varlinks.Count != 0)
            {
                AddShape(new RectangleGeometry(new Rect(0, varTop, varWidth, varHeight)), nodeBrush, OutlineKind.Node);
            }
            varTexts.ForEach(AddText);
            varPorts.ForEach(AddPort);
            AddShape(polygon, nodeBrush, OutlineKind.Node);
            outTexts.ForEach(AddText);
            outPorts.ForEach(AddPort);
            SetOffset(x, y);
        }

        protected override void GetLinks()
        {
            if (Event.EventActions.Any())
            {
                var l = new OutputLink
                {
                    Desc = "Event Actions",
                    Links = Event.EventActions.Clone(),
                    Edges = new List<ActionEdge>(),
                    node = CreateActionLinkBox(outputBrush)
                };
                Outlinks.Add(l);
            }

            var varLink = new VarLink
            {
                Desc = "Linked Export(s)",
                Edges = new List<VarEdge>(),
                Links = new List<uint>(),
                node = CreateVarLinkBox(outputBrush)
            };
            Varlinks.Add(varLink);
        }

        private static Geometry CreatePolygon(params Point[] points)
        {
            var geometry = new StreamGeometry();
            using (StreamGeometryContext ctx = geometry.Open())
            {
                ctx.BeginFigure(points[0], isFilled: true, isClosed: true);
                ctx.PolyLineTo(points.Skip(1).ToArray(), isStroked: true, isSmoothJoin: false);
            }
            return geometry;
        }

        private static Rect Translated(Rect r, double dx, double dy)
        {
            r.Offset(dx, dy);
            return r;
        }
    }

    public class WGeneric : WwiseHircObjNode
    {
        protected double originalX;
        protected double originalY;

        public WGeneric(WwiseBankParsed.HIRCObject hircO, double x, double y, WwiseGraphEditor grapheditor,
            WwiseHircSemanticInfo? semanticInfo = null)
            : base(hircO, grapheditor, semanticInfo)
        {
            originalX = x;
            originalY = y;
            AddSemanticLinks();
        }

        public override void Layout()
        {
            Layout(originalX, originalY);
        }

        public override void Layout(double x, double y)
        {
            ClearDrawing();
            outlinePen = ToPen(BoxOutlineColor);
            string s = GetTitle();
            double starty = 8;
            double w = 20;
            string description = GetDescription();
            NodeText descriptionText = null;
            if (!string.IsNullOrWhiteSpace(description))
            {
                descriptionText = CreateText(description);
                descriptionText.X = 5;
                descriptionText.Y = starty;
                w = Math.Max(w, descriptionText.Width + 10);
                starty += descriptionText.Height + 5;
            }

            // Variable links: labels side by side, each with its port hanging below it.
            var varGroup = new DrawGroup();
            var varTexts = new List<NodeText>();
            var varPorts = new List<WwiseLinkAnchor>();
            double varHeight = 0;
            for (int i = 0; i < Varlinks.Count; i++)
            {
                string d = string.Join(",", Varlinks[i].Links.Select(l => $"#{l}"));
                NodeText t2 = CreateText($"{d}\n{Varlinks[i].Desc}");
                t2.X = w;
                t2.Y = 0;
                w += t2.Width + 20;
                Varlinks[i].node.LocalRect = PortRect(-4, 0, 8, 10,
                    t2.X + t2.Width / 2, t2.Y + t2.Height);
                varGroup.Add(t2);
                varGroup.Add(Varlinks[i].node);
                varTexts.Add(t2);
                varPorts.Add(Varlinks[i].node);
                if (i == 0)
                {
                    varHeight = t2.Height;
                }
            }
            double varWidth = w;

            // Output links: right-aligned labels on the right edge, each with its port outside the box.
            var outGroup = new DrawGroup();
            var outTexts = new List<NodeText>();
            var outPorts = new List<WwiseLinkAnchor>();
            double outW = 0;
            for (int i = 0; i < Outlinks.Count; i++)
            {
                string linkDesc = Outlinks[i].Desc;
                if (OutputNumbers && Outlinks[i].Links.Any())
                {
                    linkDesc += $": {string.Join(",", Outlinks[i].Links.Select(l => $"#{l}"))}";
                }
                NodeText t2 = CreateText(linkDesc);
                if (t2.Width + 10 > outW) outW = t2.Width + 10;
                t2.X = 0 - t2.Width;
                t2.Y = starty;
                starty += t2.Height;
                Outlinks[i].node.LocalRect = PortRect(0, -4, 10, 8, 0, t2.Y + t2.Height / 2);
                outGroup.Add(t2);
                outGroup.Add(Outlinks[i].node);
                outTexts.Add(t2);
                outPorts.Add(Outlinks[i].node);
            }

            // Input side: the description and any input links.
            var inGroup = new DrawGroup();
            var inTexts = new List<NodeText>();
            double inW = 0;
            double inY = starty;
            if (descriptionText != null)
            {
                inGroup.Add(descriptionText);
                inTexts.Add(descriptionText);
                inW = descriptionText.Width + 10;
            }
            var inPorts = new List<WwiseLinkAnchor>();
            for (int i = 0; i < InLinks.Count; i++)
            {
                NodeText t2 = CreateText(InLinks[i].Desc);
                if (t2.Width > inW) inW = t2.Width;
                t2.X = 3;
                t2.Y = inY;
                inY += t2.Height;
                if (InLinks[i].node != null)
                {
                    InLinks[i].node.LocalRect = new Rect(-10, t2.Y + t2.Height / 2 - 5,
                        InLinks[i].node.LocalRect.Width, InLinks[i].node.LocalRect.Height);
                    inGroup.Add(InLinks[i].node);
                    inPorts.Add(InLinks[i].node);
                }
                inGroup.Add(t2);
                inTexts.Add(t2);
            }
            if (inY > starty) starty = inY;
            if (inW + outW + 10 > w) w = inW + outW + 10;
            double tW = GetTitleBox(s, w, out double titleHeight);
            if (tW > w)
            {
                w = tW;
            }

            // The title box is outlined with a 1px pen; the old graph stacked its stroked height.
            double h = titleHeight + 1 + 2;
            inGroup.Translate(0, h);
            outGroup.Translate(w, h);
            h += starty + 8;
            varGroup.Translate(varWidth < w ? (w - varWidth) / 2 : 0, h);
            h += varHeight;
            Bounds = new Rect(0, 0, w, h);

            // Draw order: box, title bar, variable links, output links, input side.
            double boxTop = titleHeight + 1 + 2;
            AddShape(new RectangleGeometry(new Rect(0, boxTop, w, h - boxTop)), nodeBrush, OutlineKind.Node);
            AddTitleBox(s, w, titleHeight);
            varTexts.ForEach(AddText);
            varPorts.ForEach(AddPort);
            outTexts.ForEach(AddText);
            outPorts.ForEach(AddPort);
            inTexts.ForEach(AddText);
            inPorts.ForEach(AddPort);
            SetOffset(x, y);
            Invalidate();
        }

        /// <summary>The port box at its default place, moved by (<paramref name="dx"/>, <paramref name="dy"/>).</summary>
        private static Rect PortRect(double x, double y, double width, double height,
            double dx, double dy) => new(x + dx, y + dy, width, height);

        protected virtual string GetTitle()
        {
            return SemanticInfo?.TypeName ?? WwiseStreamHelper.GetHircObjTypeString(hircObject.Type);
        }

        protected virtual string GetDescription() => JoinDescription(
            SemanticInfo?.Description, CompactEventPreview(SemanticInfo?.EventPreview));

        private void AddSemanticLinks()
        {
            AddSemanticLink("Children", ChildIds, WwiseHircReferenceKind.HierarchyChild);
            AddSemanticLink("Effects", EffectIds, WwiseHircReferenceKind.Effect);
            if (AttenuationId is uint attenuationId)
            {
                AddSemanticLink("Attenuation", [attenuationId], WwiseHircReferenceKind.Attenuation);
            }
            if (OutputBusId is uint outputBusId)
            {
                AddSemanticLink("Output bus", [outputBusId], WwiseHircReferenceKind.OutputBus);
            }
        }

        private void AddSemanticLink(string description, IEnumerable<uint> ids,
            WwiseHircReferenceKind referenceKind)
        {
            List<uint> links = ids?.Where(id => id != 0).Distinct().ToList() ?? [];
            if (links.Count == 0)
            {
                return;
            }

            Outlinks.Add(new OutputLink
            {
                Desc = description,
                Links = links,
                Edges = [],
                node = CreateActionLinkBox(ToBrush(GetReferenceColor(referenceKind))),
                ReferenceKind = referenceKind
            });
        }

        internal static string CompactEventPreview(string preview, int maximumLines = 6)
        {
            if (string.IsNullOrWhiteSpace(preview))
            {
                return null;
            }

            string[] lines = preview.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length <= maximumLines)
            {
                return string.Join(Environment.NewLine, lines);
            }

            return string.Join(Environment.NewLine, lines.Take(maximumLines))
                   + $"{Environment.NewLine}… ({lines.Length - maximumLines} more lines)";
        }

        private static string JoinDescription(params string[] parts) => string.Join(Environment.NewLine,
            parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    public sealed class WEventAction : WGeneric
    {
        public WwiseBankParsed.EventAction  EventAction => (WwiseBankParsed.EventAction)hircObject;

        public WEventAction(WwiseBankParsed.EventAction evtAct, double x, double y, WwiseGraphEditor grapheditor,
            WwiseHircSemanticInfo? semanticInfo = null) : base(evtAct, x, y, grapheditor, semanticInfo)
        {
            GetLinks();
        }

        protected override string GetTitle()
        {
            string actionName = SemanticInfo?.Description ??
                                WwiseStreamHelper.GetEventActionTypeString(EventAction.ActionType);
            return $"{base.GetTitle()}: {actionName}";
        }

        protected override string GetDescription() => CompactEventPreview(SemanticInfo?.EventPreview);

        protected override void GetLinks()
        {
            if (EventAction.ReferencedObjectID != 0)
            {
                var l = new OutputLink
                {
                    Desc = "Referenced object",
                    Links = new List<uint>{EventAction.ReferencedObjectID},
                    Edges = new List<ActionEdge>(),
                    node = CreateActionLinkBox(outputBrush)
                };
                Outlinks.Add(l);
            }
        }
    }

    public sealed class WSoundSFXVoice : WGeneric
    {
        public WwiseBankParsed.SoundSFXVoice SoundSFXVoice => (WwiseBankParsed.SoundSFXVoice)hircObject;

        public WSoundSFXVoice(WwiseBankParsed.SoundSFXVoice ssfxv, double x, double y,
            WwiseGraphEditor grapheditor, WwiseHircSemanticInfo? semanticInfo = null)
            : base(ssfxv, x, y, grapheditor, semanticInfo)
        {
            GetLinks();
        }

        protected override string GetTitle()
        {
            return $"{base.GetTitle()}: {SoundSFXVoice.State}, {SoundSFXVoice.SoundType}";
        }

        protected override void GetLinks()
        {
            if (SoundSFXVoice.AudioID != 0)
            {
                var l = new VarLink
                {
                    Desc = "Referenced object",
                    Links = new List<uint> { SoundSFXVoice.AudioID },
                    Edges = new List<VarEdge>(),
                    node = CreateVarLinkBox(outputBrush)
                };
                Varlinks.Add(l);
            }
        }
    }
}
