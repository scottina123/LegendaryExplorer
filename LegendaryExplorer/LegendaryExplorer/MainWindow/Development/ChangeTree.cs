using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using LegendaryExplorer.Misc;

namespace LegendaryExplorer.MainWindow.Development
{
    public enum ChangeTreeNodeKind { Repository, Folder, File }

    /// <summary>
    /// A row of the Push to Beta changes tree: the repository, a folder (chains of single-folder folders are compacted into one row, as in
    /// Visual Studio's Git Changes), or a changed file. Folders show a three-state tick for the files under them.
    /// </summary>
    public sealed class ChangeTreeNode : NotifyPropertyChangedBase
    {
        private readonly ChangesTree _tree;

        internal ChangeTreeNode(ChangesTree tree, ChangeTreeNodeKind kind, string name, string path, ChangeTreeNode parent, GitChange change = null)
        {
            _tree = tree;
            Kind = kind;
            Name = name;
            Path = path;
            Parent = parent;
            Change = change;
            Depth = parent == null ? 0 : parent.Depth + 1;
        }

        public ChangeTreeNodeKind Kind { get; }
        public bool IsFile => Kind == ChangeTreeNodeKind.File;
        public bool IsContainer => Kind != ChangeTreeNodeKind.File;
        public bool IsRepository => Kind == ChangeTreeNodeKind.Repository;

        /// <summary>Display name: a file name, or a folder chain such as "Misc\AppSettings".</summary>
        public string Name { get; internal set; }
        /// <summary>Repository-relative path with forward slashes ("" for the repository).</summary>
        public string Path { get; internal set; }
        public ChangeTreeNode Parent { get; }
        public GitChange Change { get; }
        public int Depth { get; internal set; }
        public List<ChangeTreeNode> Children { get; } = new();

        public Thickness Indent => new(Depth * 16, 0, 0, 0);

        public string StatusLetter => Change?.StatusLetter ?? "";
        public string ToolTip => Change?.ToolTip ?? (IsRepository ? Path : Path.Replace('/', '\\'));
        public bool IsDeleted => Change != null && Change.StatusLetter == "D";

        public ImageSource Icon => Kind switch
        {
            ChangeTreeNodeKind.File when Change.IsNestedRepository => ShellIcons.Folder,
            ChangeTreeNodeKind.File => ShellIcons.ForFile(Name),
            _ => ShellIcons.Folder,
        };

        private bool _isExpanded = true;
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (!IsContainer || !SetProperty(ref _isExpanded, value)) return;
                _tree.OnExpandedChanged(this);
            }
        }

        internal void SetExpandedSilently(bool expanded)
        {
            _isExpanded = expanded;
            OnPropertyChanged(nameof(IsExpanded));
        }

        // Counts of selectable / ticked files under a container, kept up to date as files are ticked
        internal int SelectableFiles;
        internal int SelectedFiles;

        public bool IsCheckable => IsFile ? Change.IsSelectable : SelectableFiles > 0;

        /// <summary>Files: ticked. Containers: all, none, or some (null) of the files under them.</summary>
        public bool? IsChecked
        {
            get
            {
                if (IsFile) return Change.IsSelected;
                if (SelectedFiles == 0) return false;
                return SelectedFiles == SelectableFiles ? true : null;
            }
            set => _tree.SetChecked(this, value != false);
        }

        internal void NotifyChecked() => OnPropertyChanged(nameof(IsChecked));

        public IEnumerable<ChangeTreeNode> DescendantFiles()
        {
            if (IsFile)
            {
                yield return this;
                yield break;
            }
            foreach (var child in Children)
            {
                foreach (var file in child.DescendantFiles()) yield return file;
            }
        }

        public IEnumerable<ChangeTreeNode> DescendantContainers()
        {
            foreach (var child in Children.Where(c => c.IsContainer))
            {
                yield return child;
                foreach (var grandchild in child.DescendantContainers()) yield return grandchild;
            }
        }
    }

    /// <summary>
    /// Builds the changes tree and keeps <see cref="Rows"/>, the flattened list of visible rows a virtualized list shows.
    /// </summary>
    public sealed class ChangesTree
    {
        public ObservableCollection<ChangeTreeNode> Rows { get; } = new();
        public ChangeTreeNode Root { get; private set; }

        // Folders the user collapsed, by path, kept across refreshes. Everything else starts expanded, as in Visual Studio.
        private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
        private bool _rebuilding;

        public event EventHandler CheckedChanged;

        public void Build(string repositoryRoot, IReadOnlyList<GitChange> changes)
        {
            _rebuilding = true;
            try
            {
                foreach (var change in _fileIndex.Keys) change.SelectionChanged -= OnFileSelectionChanged;
                _fileIndex.Clear();

                Rows.Clear();
                Root = null;
                if (changes.Count == 0) return;

                var root = new ChangeTreeNode(this, ChangeTreeNodeKind.Repository, repositoryRoot ?? "Repository", "", null);
                var folders = new Dictionary<string, ChangeTreeNode>(StringComparer.Ordinal) { [""] = root };
                foreach (var change in changes)
                {
                    var path = change.Path.TrimEnd('/');
                    int slash = path.LastIndexOf('/');
                    var parent = GetFolder(slash < 0 ? "" : path[..slash], folders);
                    var fileName = slash < 0 ? path : path[(slash + 1)..];
                    if (change.IsNestedRepository) fileName += "/";
                    var fileNode = new ChangeTreeNode(this, ChangeTreeNodeKind.File, fileName, change.Path, parent, change);
                    parent.Children.Add(fileNode);
                    _fileIndex[change] = fileNode;
                    change.SelectionChanged += OnFileSelectionChanged;
                }

                Compact(root);
                Sort(root);
                SetDepths(root, 0);
                Count(root);
                foreach (var container in root.DescendantContainers().Prepend(root))
                {
                    if (_collapsed.Contains(container.Path)) container.SetExpandedSilently(false);
                }
                Root = root;
                AddVisible(root);
            }
            finally
            {
                _rebuilding = false;
            }
        }

        private ChangeTreeNode GetFolder(string path, Dictionary<string, ChangeTreeNode> folders)
        {
            if (folders.TryGetValue(path, out var folder)) return folder;
            int slash = path.LastIndexOf('/');
            var parent = GetFolder(slash < 0 ? "" : path[..slash], folders);
            folder = new ChangeTreeNode(this, ChangeTreeNodeKind.Folder, slash < 0 ? path : path[(slash + 1)..], path, parent);
            parent.Children.Add(folder);
            folders[path] = folder;
            return folder;
        }

        /// <summary>A folder whose only content is one folder is shown as one row, "Parent\Child", like Visual Studio.</summary>
        private static void Compact(ChangeTreeNode node)
        {
            for (int i = 0; i < node.Children.Count; i++)
            {
                var child = node.Children[i];
                if (!child.IsContainer) continue;
                while (child.Children.Count == 1 && child.Children[0].Kind == ChangeTreeNodeKind.Folder)
                {
                    var only = child.Children[0];
                    child.Name = child.Name + "\\" + only.Name;
                    child.Path = only.Path;
                    child.Children.Clear();
                    child.Children.AddRange(only.Children);
                }
                Compact(child);
            }
        }

        private static void Sort(ChangeTreeNode node)
        {
            // Folders first, then files, each by name (Visual Studio's order)
            node.Children.Sort((a, b) => a.IsContainer != b.IsContainer
                ? (a.IsContainer ? -1 : 1)
                : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            foreach (var child in node.Children.Where(c => c.IsContainer)) Sort(child);
        }

        private static void SetDepths(ChangeTreeNode node, int depth)
        {
            node.Depth = depth;
            foreach (var child in node.Children) SetDepths(child, depth + 1);
        }

        private static void Count(ChangeTreeNode node)
        {
            if (node.IsFile) return;
            node.SelectableFiles = node.SelectedFiles = 0;
            foreach (var child in node.Children)
            {
                if (child.IsFile)
                {
                    if (child.Change.IsSelectable) node.SelectableFiles++;
                    if (child.Change.IsSelected) node.SelectedFiles++;
                }
                else
                {
                    Count(child);
                    node.SelectableFiles += child.SelectableFiles;
                    node.SelectedFiles += child.SelectedFiles;
                }
            }
        }

        private void OnFileSelectionChanged(object sender, EventArgs e)
        {
            if (_rebuilding || sender is not GitChange change) return;
            if (!_fileIndex.TryGetValue(change, out var file)) return;
            int delta = change.IsSelected ? 1 : -1;
            file.NotifyChecked();
            for (var folder = file.Parent; folder != null; folder = folder.Parent)
            {
                folder.SelectedFiles += delta;
                folder.NotifyChecked();
            }
            if (!_bulk) CheckedChanged?.Invoke(this, EventArgs.Empty);
        }

        // GitChange has reference equality
        private readonly Dictionary<GitChange, ChangeTreeNode> _fileIndex = new();

        private bool _bulk;

        /// <summary>Ticks or clears every selectable file under <paramref name="node"/>.</summary>
        public void SetChecked(ChangeTreeNode node, bool isChecked) => SetChecked(new[] { node }, isChecked);

        public void SetChecked(IEnumerable<ChangeTreeNode> nodes, bool isChecked)
        {
            _bulk = true;
            try
            {
                foreach (var file in nodes.SelectMany(n => n.DescendantFiles()).Distinct().ToList())
                {
                    file.Change.IsSelected = isChecked;
                }
            }
            finally
            {
                _bulk = false;
            }
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }

        internal void OnExpandedChanged(ChangeTreeNode node)
        {
            if (node.IsExpanded) _collapsed.Remove(node.Path);
            else _collapsed.Add(node.Path);
            if (_rebuilding) return;

            int index = Rows.IndexOf(node);
            if (index < 0) return;
            if (node.IsExpanded)
            {
                var rows = new List<ChangeTreeNode>();
                foreach (var child in node.Children) CollectVisible(child, rows);
                for (int i = 0; i < rows.Count; i++) Rows.Insert(index + 1 + i, rows[i]);
            }
            else
            {
                while (index + 1 < Rows.Count && Rows[index + 1].Depth > node.Depth) Rows.RemoveAt(index + 1);
            }
        }

        public void SetAllExpanded(ChangeTreeNode node, bool expanded)
        {
            foreach (var container in node.DescendantContainers().Prepend(node))
            {
                container.SetExpandedSilently(expanded);
                if (expanded) _collapsed.Remove(container.Path);
                else _collapsed.Add(container.Path);
            }
            Rows.Clear();
            if (Root != null) AddVisible(Root);
        }

        private void AddVisible(ChangeTreeNode node)
        {
            var rows = new List<ChangeTreeNode>();
            CollectVisible(node, rows);
            foreach (var row in rows) Rows.Add(row);
        }

        private static void CollectVisible(ChangeTreeNode node, List<ChangeTreeNode> rows)
        {
            rows.Add(node);
            if (node.IsContainer && node.IsExpanded)
            {
                foreach (var child in node.Children) CollectVisible(child, rows);
            }
        }
    }
}
