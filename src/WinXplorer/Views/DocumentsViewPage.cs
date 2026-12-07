using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinXplorer.Services;

namespace WinXplorer.Views
{
    /// <summary>
    /// view.wxv "documents": a tree of the folders and documents (Word, Excel, PDF, PowerPoint…) on one side, the selected
    /// document's preview on the other. Names are shown whole (they wrap); resting the mouse on a document shows a small
    /// preview after a moment (can be switched off).
    /// </summary>
    public sealed class DocumentsViewPage : WxvPage
    {
        private readonly TreeView _tree = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        private readonly PreviewPanel _preview = new();
        private readonly ColumnDefinition _treeCol = new() { Width = new GridLength(340), MinWidth = 180 };
        private readonly List<(TextBlock text, int depth)> _names = new();
        private readonly DispatcherTimer _hoverTimer = new();
        private Popup _hoverPopup;
        private PreviewPanel _hoverPreview;
        private string _hoverPath, _selected;
        private readonly Button _openBtn;

        public DocumentsViewPage(string folder, string file, WxvView v) : base(folder, file, v)
        {
            _openBtn = ToolBtn("", Loc.T("Open"), () => { if (_selected != null) FileOps.Open(_selected); });
            _openBtn.IsEnabled = false;
            var head = Header(20, _openBtn);
            head.Margin = new Thickness(20, 12, 16, 10);

            bool right = V.TreeAt == "right";
            var g = new Grid();
            var split = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
            var treeBox = new Border { Child = _tree, Padding = new Thickness(6, 4, 2, 4), BorderThickness = right ? new Thickness(1, 0, 0, 0) : new Thickness(0, 0, 1, 0) };
            treeBox.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            var prevCol = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 };
            if (right)
            {
                g.ColumnDefinitions.Add(prevCol); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(_treeCol);
                Grid.SetColumn(_preview, 0); Grid.SetColumn(split, 1); Grid.SetColumn(treeBox, 2);
            }
            else
            {
                g.ColumnDefinitions.Add(_treeCol); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(prevCol);
                Grid.SetColumn(treeBox, 0); Grid.SetColumn(split, 1); Grid.SetColumn(_preview, 2);
            }
            g.Children.Add(treeBox); g.Children.Add(split); g.Children.Add(_preview);

            var root = new DockPanel();
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            root.Children.Add(g);
            Content = root;

            _tree.SetResourceReference(ForegroundProperty, "FgBrush");
            ScrollViewer.SetHorizontalScrollBarVisibility(_tree, ScrollBarVisibility.Disabled);
            _tree.SizeChanged += (_, _) => FitNames();
            _tree.SelectedItemChanged += (_, _) => { if (_tree.SelectedItem is TreeViewItem { Tag: FileInfo f }) Select(f.FullName); };
            _hoverTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(V.HoverDelay, 0.3, 5));
            _hoverTimer.Tick += (_, _) => { _hoverTimer.Stop(); ShowHover(); };
            Loaded += (_, _) => { _preview.Show(null, null); _ = Fill(_tree.Items, Folder, 0); };
            Unloaded += (_, _) => { HideHover(); _preview.Clear(); };
        }

        // ---------------- the tree ----------------
        /// <summary>A folder's subfolders (filled when opened) and its documents.</summary>
        private async Task Fill(ItemCollection into, string dir, int depth)
        {
            var (dirs, docs) = await Task.Run(() =>
            {
                var d = FolderViews.SubfoldersOf(dir).ToList();
                var f = FolderViews.Files(dir, V.DocPattern, false, 5000)
                    .Where(x => V.Item(Path.GetRelativePath(Folder, x.FullName))?.Hidden != true)
                    .OrderBy(x => x.Name, Comparer<string>.Create(Interop.Native.StrCmpLogicalW)).ToList();
                return (d, f);
            });
            into.Clear();
            foreach (var d in dirs)
            {
                var item = Node(d.Name, IconService.FolderIcon, depth, d);
                item.Items.Add(new TreeViewItem { Header = Loc.T("Loading") });   // the arrow, until it is opened
                var path = d.FullName;
                bool filled = false;
                item.Expanded += async (_, e) =>
                {
                    if (e.OriginalSource != item || filled) return;
                    filled = true;
                    await Fill(item.Items, path, depth + 1);
                    if (item.Items.Count == 0) item.Items.Add(new TreeViewItem { Header = Dim(Loc.T("WxvNoDocs"), 11.5), IsEnabled = false });
                };
                into.Add(item);
            }
            foreach (var f in docs)
            {
                var item = Node(f.Name, IconService.TypeIcon(f.Extension.ToLowerInvariant()), depth, f);
                item.ToolTip = null;
                item.MouseDoubleClick += (_, e) => { if (e.OriginalSource is DependencyObject o && ItemOf(o) == item) { e.Handled = true; FileOps.Open(f.FullName); } };
                if (V.HoverPreview)
                {
                    item.MouseEnter += (_, _) => { HideHover(); _hoverPath = f.FullName; _hoverTimer.Stop(); _hoverTimer.Start(); };
                    item.MouseLeave += (_, _) => { _hoverTimer.Stop(); HideHover(); };
                }
                item.MouseRightButtonUp += (_, e) => { if (ItemOf(e.OriginalSource as DependencyObject) == item) { e.Handled = true; item.IsSelected = true; FileMenu(f.FullName); } };
                into.Add(item);
            }
            if (depth == 0 && dirs.Count == 0 && docs.Count == 0) into.Add(new TreeViewItem { Header = Dim(Loc.T("WxvNoDocs"), 12), IsEnabled = false });
        }

        private static TreeViewItem ItemOf(DependencyObject o)
        {
            for (; o != null; o = VisualTreeHelper.GetParent(o)) if (o is TreeViewItem t) return t;
            return null;
        }

        private TreeViewItem Node(string name, ImageSource icon, int depth, object tag)
        {
            var sp = new Grid();
            sp.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            sp.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sp.Children.Add(new Image { Source = icon, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
            // the whole name, wrapped when it is long
            var t = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(t, 1); sp.Children.Add(t);
            _names.Add((t, depth));
            FitName(t, depth);
            return new TreeViewItem { Header = sp, Tag = tag, Padding = new Thickness(2, 3, 2, 3) };
        }

        private void FitName(TextBlock t, int depth) => t.MaxWidth = Math.Max(80, _tree.ActualWidth - 24 - 40 - depth * 19);

        private void FitNames()
        {
            if (_tree.ActualWidth <= 0) return;
            foreach (var (t, d) in _names) FitName(t, d);
        }

        // ---------------- preview ----------------
        private void Select(string path)
        {
            _selected = path;
            _openBtn.IsEnabled = true;
            var item = FileSystem.Stat(path, Path.GetDirectoryName(path));
            _preview.Show(item, Pane);
        }

        private void ShowHover()
        {
            var p = _hoverPath;
            if (p == null || !IsMouseOver || p == _selected) return;
            if (_hoverPopup == null)
            {
                _hoverPreview = new PreviewPanel { QuickView = true, HoverMode = true };
                var frame = new Border { Width = 460, Height = 360, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = _hoverPreview, Padding = new Thickness(2) };
                frame.SetResourceReference(Border.BackgroundProperty, "PopupBrush");
                frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                _hoverPopup = new Popup { Child = frame, AllowsTransparency = false, Placement = PlacementMode.MousePoint, HorizontalOffset = 18, VerticalOffset = 18, StaysOpen = true, Focusable = false };
            }
            var item = FileSystem.Stat(p, Path.GetDirectoryName(p));
            if (item == null) return;
            _hoverPreview.Show(item, Pane);
            _hoverPopup.IsOpen = true;
        }

        private void HideHover()
        {
            _hoverPath = null;
            if (_hoverPopup is { IsOpen: true }) { _hoverPopup.IsOpen = false; _hoverPreview.Clear(); }
        }

        private void FileMenu(string path)
        {
            var cm = new ContextMenu();
            cm.Items.Add(MainWindow.MI(Loc.T("Open"), "", () => FileOps.Open(path)));
            cm.Items.Add(MainWindow.MI(Loc.T("OpenWith"), "", () => FileOps.OpenWith(path)));
            cm.Items.Add(MainWindow.MI(Loc.T("OpenLocation"), "", () => RaiseOpenFolder(Path.GetDirectoryName(path), false)));
            cm.Items.Add(MainWindow.MI(Loc.T("CopyPath"), "", () => FileOps.SetClipboardText(path)));
            cm.Items.Add(new Separator());
            cm.Items.Add(MainWindow.MI(Loc.T("WxvHide"), "", () =>
            {
                V.EnsureItem(Path.GetRelativePath(Folder, path)).Hidden = true;
                SaveView();
                if (_tree.SelectedItem is TreeViewItem t && ItemsControl.ItemsControlFromItemContainer(t) is ItemsControl parent) parent.Items.Remove(t);
            }));
            cm.Items.Add(MainWindow.MI(Loc.T("WxvSettings"), "", RaiseOpenEditor));
            cm.IsOpen = true;
        }
    }
}
