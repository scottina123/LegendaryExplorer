using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.SharedUI.PeregrineTreeView;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.UserControls.ExportLoaderControls
{

    [DebuggerDisplay("BIN {Header}")]
    public class BinInterpNode() : NotifyPropertyChangedBase, ITreeItem
    {
        public enum ArrayPropertyChildAddAlgorithm : byte
        {
            None,
            FourBytes
        }

        public string Header { get; set; }
        public ITreeItem Parent { get; set; }

        private List<ITreeItem> _items = [];
        /// <summary>
        /// Children nodes of this item. They can be of different types (like UPropertyTreeViewEntry).
        /// </summary>
        public List<ITreeItem> Items
        {
            get => _items;
            set => SetProperty(ref _items, value);
        }

        /// <summary>
        /// Used to cache the UIndex of object refs
        /// </summary>
        public int UIndexValue { get; set; }
        /// <summary>
        /// An entry represented by a derived row whose binary offset contains other data.
        /// </summary>
        public int? ReferencedEntryUIndex { get; set; }
        public int Offset { get; set; } = -1;

        public int Length { get; set; }
        public NodeType Tag { get; set; }

        private bool _isVisible = true;
        public bool IsVisible
        {
            get => _isVisible;
            set => SetProperty(ref _isVisible, value);
        }

        /// <summary>
        /// Package index of a WwiseStream represented by this node, when it is a resolved stream reference.
        /// </summary>
        public int ReferencedWwiseStreamUIndex { get; set; }

        /// <summary>
        /// TLK ID parsed from the referenced WwiseStream name.
        /// </summary>
        public int? WwiseStreamTlkId { get; set; }

        /// <summary>
        /// Resolved subtitle for <see cref="WwiseStreamTlkId"/>.
        /// </summary>
        public string WwiseStreamSubtitle { get; set; }

        /// <summary>
        /// Text shown next to a resolved WwiseStream reference.
        /// </summary>
        public string WwiseStreamTlkDisplayText { get; set; }

        public bool IsWwiseStreamReference => ReferencedWwiseStreamUIndex > 0;
        public bool IsObjectReference => ReferencedEntryUIndex.HasValue || IsWwiseStreamReference
            || Tag is NodeType.ArrayLeafObject
                or NodeType.StructLeafObject
                or NodeType.ObjectProperty;
        /// <summary>
        /// Indicates that this object reference is a material slot and can use the material picker.
        /// </summary>
        public bool IsMaterialReference { get; set; }
        /// <summary>
        /// Indicates that this object reference is a texture slot and can use the texture picker with previews.
        /// </summary>
        public bool IsTextureReference { get; set; }
        internal MaterialTextureReference MaterialTexture { get; set; }
        public ArrayPropertyChildAddAlgorithm ArrayAddAlgorithm;

        private bool _isInlineEditing;
        public bool IsInlineEditing
        {
            get => _isInlineEditing;
            set
            {
                if (SetProperty(ref _isInlineEditing, value))
                {
                    OnPropertyChanged(nameof(ShowHeader));
                    OnPropertyChanged(nameof(ShowTextInlineEditor));
                    OnPropertyChanged(nameof(ShowObjectInlineEditor));
                    OnPropertyChanged(nameof(ShowNameInlineEditor));
                }
            }
        }

        internal bool AreChildInlineEditorsInitialized { get; set; }
        internal Action<BinInterpNode> OnExpandedInitializeChildren { get; set; }

        public bool IsInlineEditable => Tag is NodeType.ArrayLeafObject
            or NodeType.ArrayLeafName
            or NodeType.ArrayLeafEnum
            or NodeType.ArrayLeafBool
            or NodeType.ArrayLeafFloat
            or NodeType.ArrayLeafInt
            or NodeType.ArrayLeafByte
            or NodeType.StructLeafInt
            or NodeType.StructLeafFloat
            or NodeType.StructLeafObject
            or NodeType.StructLeafName
            or NodeType.StructLeafBool
            or NodeType.StructLeafByte
            or NodeType.StructLeafEnum
            or NodeType.Guid;

        public bool ShowHeader => true;
        public string InlineLabel
        {
            get
            {
                if (!IsInlineEditable || string.IsNullOrEmpty(Header))
                {
                    return Header;
                }

                int valueSeparator = Header.LastIndexOf(": ", StringComparison.Ordinal);
                return valueSeparator >= 0 ? Header[..(valueSeparator + 2)] : Header;
            }
        }
        public bool ShowTextInlineEditor => Tag is NodeType.StructLeafInt
            or NodeType.ArrayLeafInt
            or NodeType.StructLeafFloat
            or NodeType.ArrayLeafFloat
            or NodeType.StructLeafBool
            or NodeType.ArrayLeafBool
            or NodeType.StructLeafByte
            or NodeType.ArrayLeafByte
            or NodeType.Guid;
        public bool ShowObjectInlineEditor => Tag is NodeType.ArrayLeafObject
            or NodeType.StructLeafObject;
        public bool ShowNameInlineEditor => Tag is NodeType.StructLeafName
            or NodeType.StructLeafEnum
            or NodeType.ArrayLeafName
            or NodeType.ArrayLeafEnum;

        private string _inlineEditorValue;
        public string InlineEditorValue
        {
            get => _inlineEditorValue;
            set => SetProperty(ref _inlineEditorValue, value);
        }

        private string _inlineObjectDisplayValue;
        public string InlineObjectDisplayValue
        {
            get => _inlineObjectDisplayValue;
            set => SetProperty(ref _inlineObjectDisplayValue, value);
        }

        private string _inlineObjectIndexValue;
        public string InlineObjectIndexValue
        {
            get => _inlineObjectIndexValue;
            set => SetProperty(ref _inlineObjectIndexValue, value);
        }

        private IReadOnlyList<IndexedName> _inlineNameChoices;
        public IReadOnlyList<IndexedName> InlineNameChoices
        {
            get => _inlineNameChoices;
            set => SetProperty(ref _inlineNameChoices, value);
        }

        private string _inlineNameValue;
        public string InlineNameValue
        {
            get => _inlineNameValue;
            set => SetProperty(ref _inlineNameValue, value);
        }

        private string _inlineNameIndexValue;
        public string InlineNameIndexValue
        {
            get => _inlineNameIndexValue;
            set => SetProperty(ref _inlineNameIndexValue, value);
        }

        public void CancelInlineEdit()
        {
            IsInlineEditing = false;
            InlineEditorValue = null;
            InlineObjectDisplayValue = null;
            InlineObjectIndexValue = null;
            InlineNameChoices = null;
            InlineNameValue = null;
            InlineNameIndexValue = null;
        }

        private Brush _diffBackground;
        /// <summary>
        /// Background brush used to highlight differences when comparing parameter trees.
        /// </summary>
        public Brush DiffBackground
        {
            get => _diffBackground;
            set => SetProperty(ref _diffBackground, value);
        }

        protected bool _isExpanded;
        public virtual bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (SetProperty(ref _isExpanded, value) && value)
                {
                    OnExpandedInitializeChildren?.Invoke(this);
                }
            }
        }

        public BinInterpNode(string header) : this()
        {
            Header = header;
        }

        /// <summary>
        /// Recursively removes null nodes, which may happen due to conditional adds
        /// </summary>
        public void RemoveNullNodes()
        {
            Items.RemoveAll(x => x == null);
            foreach (var item in Items.OfType<BinInterpNode>())
            {
                item.RemoveNullNodes();
            }
        }

        public BinInterpNode(long pos, string text, NodeType nodeType = NodeType.Unknown) : this()
        {
            Header = pos >= 0 ? $"0x{pos:X8}: {text}" : text;
            if (pos >= 0)
            {
                Offset = (int)pos;
            }
            Tag = nodeType;
        }

        public int GetPos()
        {
            if (Offset >= 0) return Offset;
            return 0;
        }

        public int GetObjectRefValue(ExportEntry export)
        {
            if (MaterialTexture != null) return MaterialTexture.ReadIndex();
            if (UIndexValue != 0) return UIndexValue; //cached
            if (export != null && Tag is NodeType.ArrayLeafObject or NodeType.ObjectProperty or NodeType.StructLeafObject)
            {
                int pos = Offset;
                var data = export.DataReadOnly;
                if (pos >= 0 && pos <= data.Length - sizeof(int))
                {
                    UIndexValue = EndianReader.ToInt32(data, pos, export.FileRef.Endian);
                }
            }
            return UIndexValue;
        }

        public void PrintPretty(string indent, TextWriter str, bool last, ExportEntry associatedExport)
        {
            bool supressNewLine = false;
            if (Header != null)
            {
                str.Write(indent);
                if (last)
                {
                    str.Write("└─");
                    indent += "  ";
                }
                else
                {
                    str.Write("├─");
                    indent += "| ";
                }
                str.Write(Offset + ": " + Header);// + " "  " (" + PropertyType + ")");
            }
            else
            {
                supressNewLine = true;
            }

            for (int i = 0; i < Items.Count; i++)
            {
                if (!supressNewLine)
                {
                    str.Write("\n");
                }
                else
                {
                    supressNewLine = false;
                }
                (Items[i] as BinInterpNode)?.PrintPretty(indent, str, i == Items.Count - 1, associatedExport);
            }
        }

        public bool IsProgramaticallySelecting;
        private bool isSelected;
        public bool IsSelected
        {
            get => isSelected;
            set
            {
                if (!IsProgramaticallySelecting && isSelected != value)
                {
                    //user is selecting
                    isSelected = value;
                    OnPropertyChanged();
                    return;
                }
                // build a priority queue of dispatcher operations

                // All operations relating to tree item expansion are added with priority = DispatcherPriority.ContextIdle, so that they are
                // sorted before any operations relating to selection (which have priority = DispatcherPriority.ApplicationIdle).
                // This ensures that the visual container for all items are created before any selection operation is carried out.
                // First expand all ancestors of the selected item - those closest to the root first
                // Expanding a node will scroll as many of its children as possible into view - see perTreeViewItemHelper, but these scrolling
                // operations will be added to the queue after all of the parent expansions.
                if (value)
                {
                    var ancestorsToExpand = new Stack<ITreeItem>();

                    var parent = Parent;
                    while (parent != null)
                    {
                        if (!parent.IsExpanded)
                            ancestorsToExpand.Push(parent);

                        parent = parent.Parent;
                    }

                    while (ancestorsToExpand.Any())
                    {
                        var parentToExpand = ancestorsToExpand.Pop();
                        DispatcherHelper.AddToQueue(() => parentToExpand.IsExpanded = true, DispatcherPriority.ContextIdle);
                    }
                }

                //cancel if we're currently selected.
                if (isSelected == value)
                {
                    IsProgramaticallySelecting = false;
                    return;
                }

                // Set the item's selected state - use DispatcherPriority.ApplicationIdle so this operation is executed after all
                // expansion operations, no matter when they were added to the queue.
                // Selecting a node will also scroll it into view - see perTreeViewItemHelper
                DispatcherHelper.AddToQueue(() =>
                {
                    if (value != isSelected)
                    {
                        this.isSelected = value;
                        OnPropertyChanged(nameof(IsSelected));
                        IsProgramaticallySelecting = false;
                    }
                }, DispatcherPriority.ApplicationIdle);

                // note that by rule, a TreeView can only have one selected item, but this is handled automatically by 
                // the control - we aren't required to manually unselect the previously selected item.

                // execute all of the queued operations in descending DipatecherPriority order (expansion before selection)
                var unused = DispatcherHelper.ProcessQueueAsync();
            }
        }
    }

    public class BinInterpNodeLazy : BinInterpNode
    {
        private Func<int, List<ITreeItem>> _getChildrenCallback;

        public BinInterpNodeLazy(long pos, string text, Func<int, List<ITreeItem>> getChildrenCallback) : base(pos, text)
        {
            _getChildrenCallback = getChildrenCallback;
            Items.Add(new BinInterpNode());
        }

        public override bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (SetProperty(ref _isExpanded, value) && value)
                {
                    if (_getChildrenCallback is not null)
                    {
                        var callback = _getChildrenCallback;
                        _getChildrenCallback = null;
                        List<ITreeItem> loaded;
                        try
                        {
                            loaded = callback(Offset) ?? [];
                        }
                        catch (Exception ex)
                        {
                            loaded = [new BinInterpNode { Header = $"Error reading binary data: {ex}" }];
                        }
                        foreach (var item in loaded)
                        {
                            if (item is BinInterpNode child)
                            {
                                child.Parent = this;
                            }
                        }
                        AreChildInlineEditorsInitialized = false;
                        Items = loaded;
                    }
                    OnExpandedInitializeChildren?.Invoke(this);
                }
            }
        }
    }

    public class BinInterpNodeOffsetReference : BinInterpNode
    {
        public int OffsetTarget { get; set; } = -1;

        public BinInterpNodeOffsetReference(long pos, string text,
            NodeType nodeType = NodeType.ReferenceToOffset) : base(pos, text,
            nodeType)
        {
            
        }
    }
}
