using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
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
            // the details (size, dates, pages…) are in a small popup behind "i" – the document gets the whole height
            var details = _preview.DetachDetails();
            var infoBtn = new ToggleButton { Style = (Style)FindResource("Toggle"), Width = 34, Height = 30, Margin = new Thickness(6, 0, 0, 0), ToolTip = Loc.T("WxvDocInfo"), VerticalAlignment = VerticalAlignment.Top,
                                             Content = new TextBlock { Text = "\uE946", Style = (Style)FindResource("Glyph"), FontSize = 15 } };
            var infoFrame = new Border { Width = 420, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = details, Margin = new Thickness(0, 0, 8, 8) };
            infoFrame.SetResourceReference(Border.BackgroundProperty, "PopupBrush");
            infoFrame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            infoFrame.SetResourceReference(TextElement.ForegroundProperty, "FgBrush");
            infoFrame.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.3 };
            var infoPopup = new Popup { Child = infoFrame, PlacementTarget = infoBtn, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, HorizontalOffset = -386, VerticalOffset = 4 };
            infoBtn.Checked += (_, _) => infoPopup.IsOpen = true;
            infoBtn.Unchecked += (_, _) => infoPopup.IsOpen = false;
            // while it is open a click on the button only closes it (not close-and-reopen)
            infoPopup.Opened += (_, _) => infoBtn.IsHitTestVisible = false;
            infoPopup.Closed += (_, _) => { infoBtn.IsChecked = false; infoBtn.IsHitTestVisible = true; };
            var extras = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            extras.Children.Add(_openBtn);
            extras.Children.Add(infoBtn);
            var head = Header(20, extras);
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
                item.Items.Add(new TreeViewItem { Header = Loc.T("Loading"), Style = ItemStyle });   // the arrow, until it is opened
                var path = d.FullName;
                bool filled = false;
                item.Expanded += async (_, e) =>
                {
                    if (e.OriginalSource != item || filled) return;
                    filled = true;
                    await Fill(item.Items, path, depth + 1);
                    if (item.Items.Count == 0) item.Items.Add(new TreeViewItem { Header = Dim(Loc.T("WxvNoDocs"), 11.5), IsEnabled = false, Style = ItemStyle });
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
            if (depth == 0 && dirs.Count == 0 && docs.Count == 0) into.Add(new TreeViewItem { Header = Dim(Loc.T("WxvNoDocs"), 12), IsEnabled = false, Style = ItemStyle });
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
            return new TreeViewItem { Header = sp, Tag = tag, Padding = new Thickness(2, 3, 2, 3), Style = ItemStyle };
        }

        /// <summary>
        /// The tree's rows in the app's colours (WPF's own tree item forces the system's black text and blue selection,
        /// unreadable on the dark theme): a soft arrow, hover and selection like the other lists.
        /// </summary>
        private static Style _itemStyle;
        private static Style ItemStyle => _itemStyle ??= (Style)System.Windows.Markup.XamlReader.Parse(@"
<Style TargetType='TreeViewItem' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Setter Property='Foreground' Value='{DynamicResource FgBrush}'/>
  <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='TreeViewItem'>
        <StackPanel>
          <Border x:Name='bd' Background='Transparent' CornerRadius='4' Padding='{TemplateBinding Padding}'>
            <DockPanel>
              <ToggleButton x:Name='exp' DockPanel.Dock='Left' Width='18' Height='18' VerticalAlignment='Top' Margin='0,0,2,0' Focusable='False'
                            IsChecked='{Binding IsExpanded, RelativeSource={RelativeSource TemplatedParent}}' ClickMode='Press'>
                <ToggleButton.Template>
                  <ControlTemplate TargetType='ToggleButton'>
                    <Border Background='Transparent'>
                      <TextBlock x:Name='g' Text='&#xE76C;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='9' Foreground='{DynamicResource FgDimBrush}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property='IsChecked' Value='True'><Setter TargetName='g' Property='Text' Value='&#xE70D;'/></Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </ToggleButton.Template>
              </ToggleButton>
              <ContentPresenter ContentSource='Header'/>
            </DockPanel>
          </Border>
          <ItemsPresenter x:Name='items' Margin='14,0,0,0'/>
        </StackPanel>
        <ControlTemplate.Triggers>
          <Trigger Property='HasItems' Value='False'><Setter TargetName='exp' Property='Visibility' Value='Hidden'/></Trigger>
          <Trigger Property='IsExpanded' Value='False'><Setter TargetName='items' Property='Visibility' Value='Collapsed'/></Trigger>
          <Trigger SourceName='bd' Property='IsMouseOver' Value='True'><Setter TargetName='bd' Property='Background' Value='{DynamicResource HoverBrush}'/></Trigger>
          <Trigger Property='IsSelected' Value='True'><Setter TargetName='bd' Property='Background' Value='{DynamicResource SelectedBrush}'/></Trigger>
          <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.7'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>");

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
