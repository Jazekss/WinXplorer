using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using WinXplorer.Services;

namespace WinXplorer.Views
{
    /// <summary>
    /// view.wxv "media": one big picture or video, the thumbnails under it (or beside it) and, on the side, the folder's
    /// subfolders and files (as a list, small or larger thumbnails). ← → (or the strips at the picture's sides, the wheel)
    /// go through them; Space plays / pauses a video; F or the corner button shows them on the whole screen. Videos
    /// remember where they were left off (offered when the folder is opened) and get a tick when watched.
    /// </summary>
    public sealed class MediaViewPage : WxvPage
    {
        private readonly ListBox _list = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        private readonly ListBox _strip = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        private readonly Grid _stage = new() { ClipToBounds = true };
        private readonly Image _image = new() { Stretch = Stretch.Uniform };
        private readonly MediaElement _video = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, ScrubbingEnabled = true, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
        private readonly TextBlock _playMark = new() { Text = "", FontSize = 54, Opacity = 0.75, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        private readonly VideoBar _bar;
        private readonly TextBlock _where = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520 };
        private readonly TextBlock _empty;
        private readonly Border _resume = new() { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 8, 8, 8), Visibility = Visibility.Collapsed };
        private readonly TextBlock _resumeText = new() { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 460 };
        private readonly StackPanel _viewBtns = new() { Orientation = Orientation.Horizontal };
        private List<MediaEntry> _items = new();
        private List<(string path, int depth, int count)> _folders = new();
        private string _current;
        private int _index = -1;
        private int _loadId;
        private (string path, TimeSpan pos)? _offer;
        private readonly Dictionary<string, ImageSource> _decoded = new(StringComparer.OrdinalIgnoreCase);

        public MediaViewPage(string folder, string file, WxvView v) : base(folder, file, v)
        {
            _where.SetResourceReference(TextBlock.ForegroundProperty, "FgDimBrush");
            _playMark.SetResourceReference(TextBlock.StyleProperty, "Glyph");
            _playMark.FontSize = 54;
            _empty = Dim(Loc.T("WxvMediaEmpty"), 14).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; t.Visibility = Visibility.Collapsed; });
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

            // ---- the stage: picture / video, with the click strips on both sides ----
            const double side = 56;
            _image.Margin = _video.Margin = new Thickness(side, 8, side, 8);
            _bar = new VideoBar(_video) { Margin = new Thickness(side, 0, side, 8), Visibility = Visibility.Collapsed };
            _bar.FullscreenRequested += Fullscreen;
            _bar.PlayingChanged += on => _playMark.Visibility = on || _video.Visibility != Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            _stage.Children.Add(_image);
            _stage.Children.Add(_video);
            _stage.Children.Add(_playMark);
            _stage.Children.Add(_empty);
            _stage.Children.Add(SideZone(true, side));
            _stage.Children.Add(SideZone(false, side));
            _stage.Children.Add(_bar);
            _stage.Children.Add(_bar.Notice);
            _stage.Children.Add(BuildResume());
            var fsBtn = new Button { Style = (Style)FindResource("IconBtn"), Width = 34, Height = 30, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 10, 0), ToolTip = Loc.T("Fullscreen") + "  (F)", Content = new TextBlock { Text = "", Style = (Style)FindResource("Glyph"), FontSize = 14 } };
            fsBtn.Click += (_, _) => Fullscreen();
            _stage.Children.Add(fsBtn);
            _stage.MouseWheel += (_, e) => { Step(e.Delta < 0 ? 1 : -1); e.Handled = true; };
            _image.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2 && _index >= 0) Fullscreen(); };
            _video.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 1) _bar.Toggle(); else if (e.ClickCount == 2) Fullscreen(); };
            _stage.MouseRightButtonUp += (_, e) => { e.Handled = true; StageMenu(); };

            // ---- thumbnails: the name shows when the mouse is on one; no scrollbar to cut them off – the wheel scrolls ----
            bool horizontal = V.ThumbsAt is not ("left" or "right");
            _strip.ItemTemplate = MediaEntry.Template(104, 74, false);
            _strip.ItemContainerStyle = (Style)FindResource("TileItem");
            _strip.ItemsPanel = (ItemsPanelTemplate)XamlReader.Parse(
                "<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><VirtualizingStackPanel Orientation='" + (horizontal ? "Horizontal" : "Vertical") + "'/></ItemsPanelTemplate>");
            VirtualizingPanel.SetIsVirtualizing(_strip, true);
            VirtualizingPanel.SetVirtualizationMode(_strip, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(_strip, ScrollUnit.Pixel);
            ScrollViewer.SetHorizontalScrollBarVisibility(_strip, horizontal ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(_strip, horizontal ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
            if (horizontal)
                _strip.PreviewMouseWheel += (_, e) =>
                {
                    if (FindScroll(_strip) is { } sv) sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
                    e.Handled = true;
                };
            _strip.SelectionChanged += (_, _) => { if (_strip.SelectedIndex >= 0 && _strip.SelectedIndex != _index) Show(_strip.SelectedIndex); };

            // ---- the side list: subfolders and files ----
            _list.ItemContainerStyle = (Style)FindResource("TileItem");
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetIsVirtualizing(_list, true);
            VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel);
            _list.PreviewMouseLeftButtonUp += (_, e) =>
            {
                if (ItemsControl.ContainerFromElement(_list, e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: MediaEntry m })
                {
                    if (m.IsFolder) LoadFolder(m.Path);
                    else if (_items.IndexOf(m) is var i and >= 0) Show(i);
                }
            };
            _list.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && _list.SelectedItem is MediaEntry { IsFolder: true } m) { LoadFolder(m.Path); e.Handled = true; }
                if (e.Key == Key.Back) { GoUp(); e.Handled = true; }
            };
            _list.SelectionChanged += (_, _) => { if (_list.IsKeyboardFocusWithin && _list.SelectedItem is MediaEntry { IsFolder: false } m && _items.IndexOf(m) is var i and >= 0 && i != _index) Show(i); };
            ApplyListLook();

            // ---- layout ----
            var content = new DockPanel();
            if (V.FoldersAt is "left" or "right")
            {
                var bottom = new DockPanel { Margin = new Thickness(4, 4, 4, 2) };
                foreach (var (mode, glyph, tip) in new[] { ("list", "", "WxvListList"), ("small", "", "WxvListSmall"), ("large", "", "WxvListLarge") })
                {
                    var b = new ToggleButton { Style = (Style)FindResource("Toggle"), Width = 32, Height = 28, Tag = mode, ToolTip = Loc.T(tip), Content = new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), FontSize = 14 }, IsChecked = V.MediaList == mode };
                    b.Click += (_, _) => { V.MediaList = mode; SaveView(); ApplyListLook(); };
                    _viewBtns.Children.Add(b);
                }
                var order = new ToggleButton { Style = (Style)FindResource("Toggle"), Width = 32, Height = 28, ToolTip = Loc.T("WxvFoldersFirst"), Content = new TextBlock { Text = "", Style = (Style)FindResource("Glyph"), FontSize = 14 }, IsChecked = V.FoldersFirst };
                order.Click += (_, _) => { V.FoldersFirst = order.IsChecked == true; SaveView(); FillList(); };
                DockPanel.SetDock(order, Dock.Right);
                bottom.Children.Add(order);
                bottom.Children.Add(_viewBtns);
                var sideBox = new DockPanel();
                var sep = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = bottom };
                sep.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                DockPanel.SetDock(sep, Dock.Bottom);
                sideBox.Children.Add(sep);
                sideBox.Children.Add(_list);
                var fp = new Border { Width = 264, BorderThickness = V.FoldersAt == "left" ? new Thickness(0, 0, 1, 0) : new Thickness(1, 0, 0, 0), Child = sideBox, Padding = new Thickness(4, 4, 4, 0) };
                fp.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                DockPanel.SetDock(fp, V.FoldersAt == "left" ? Dock.Left : Dock.Right);
                content.Children.Add(fp);
            }
            if (V.ThumbsAt != "none")
            {
                var tp = new Border { Child = _strip, Padding = new Thickness(4, 6, 4, 6) };
                tp.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                if (horizontal) { tp.BorderThickness = new Thickness(0, 1, 0, 0); DockPanel.SetDock(tp, Dock.Bottom); }
                else { tp.Width = 126; tp.BorderThickness = V.ThumbsAt == "left" ? new Thickness(0, 0, 1, 0) : new Thickness(1, 0, 0, 0); DockPanel.SetDock(tp, V.ThumbsAt == "left" ? Dock.Left : Dock.Right); }
                content.Children.Add(tp);
            }
            content.Children.Add(_stage);

            var head = Header(20, _where);
            head.Margin = new Thickness(20, 12, 16, 10);
            var root = new DockPanel();
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            root.Children.Add(content);
            Content = root;

            PreviewKeyDown += OnKey;
            MouseDown += (_, _) => { if (!_list.IsKeyboardFocusWithin) Focus(); };
            Loaded += (_, _) => { Focus(); VideoResume.Changed += OnResumeChanged; _ = Init(); };
            Unloaded += (_, _) => { VideoResume.Changed -= OnResumeChanged; _bar.Close(); };
        }

        private UIElement BuildResume()
        {
            _resume.Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x20, 0x20, 0x20));
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            sp.Children.Add(_resumeText);
            Button B(string text, bool accent, Action a)
            {
                var b = new Button { Style = (Style)FindResource(accent ? "AccentBtn" : "SubtleBtn"), Content = text, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(4, 0, 0, 0) };
                if (!accent) b.Foreground = Brushes.White;
                b.Click += (_, _) => a();
                return b;
            }
            sp.Children.Add(B(Loc.T("ResumeYes"), true, () =>
            {
                var o = _offer; _resume.Visibility = Visibility.Collapsed;
                if (o is { } x && _items.FindIndex(m => string.Equals(m.Path, x.path, StringComparison.OrdinalIgnoreCase)) is var i and >= 0)
                {
                    _index = -1;
                    Show(i, true);
                }
            }));
            sp.Children.Add(B(Loc.T("ResumeNo"), false, () => _resume.Visibility = Visibility.Collapsed));
            _resume.Child = sp;
            return _resume;
        }

        private void ApplyListLook()
        {
            foreach (ToggleButton b in _viewBtns.Children) b.IsChecked = (string)b.Tag == V.MediaList;
            string panel;
            switch (V.MediaList)
            {
                case "list":
                    _list.ItemTemplate = (DataTemplate)XamlReader.Parse(
                        "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
                        "<DockPanel Margin='4,2' Background='Transparent' ToolTip='{Binding Name}'>" +
                        "<Grid Width='34' Height='24' Margin='0,0,8,0'><Border CornerRadius='3' ClipToBounds='True'>" +
                        "<Image Source='{Binding Thumb}' Visibility='{Binding ThumbMark}' Stretch='UniformToFill'/></Border>" +
                        "<Image Source='{Binding FolderIcon}' Visibility='{Binding FolderMark}' Width='20' Height='20'/>" +
                        "<Border Visibility='{Binding WatchedMark}' Background='#E02E9E4F' CornerRadius='6' Width='12' Height='12' HorizontalAlignment='Right' VerticalAlignment='Top' Margin='0,-2,-3,0'>" +
                        "<TextBlock Text='&#xE73E;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='7' Foreground='White' HorizontalAlignment='Center' VerticalAlignment='Center'/></Border></Grid>" +
                        "<TextBlock Text='{Binding Name}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/></DockPanel></DataTemplate>");
                    panel = "<VirtualizingStackPanel/>";
                    break;
                case "large":
                    _list.ItemTemplate = MediaEntry.Template(118, 84, true);
                    panel = "<wtk:VirtualizingWrapPanel xmlns:wtk='clr-namespace:WpfToolkit.Controls;assembly=VirtualizingWrapPanel'/>";
                    break;
                default:
                    _list.ItemTemplate = MediaEntry.Template(76, 56, false);
                    panel = "<wtk:VirtualizingWrapPanel xmlns:wtk='clr-namespace:WpfToolkit.Controls;assembly=VirtualizingWrapPanel'/>";
                    break;
            }
            var src = _list.ItemsSource;
            _list.ItemsSource = null;
            _list.ItemsPanel = (ItemsPanelTemplate)XamlReader.Parse("<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" + panel + "</ItemsPanelTemplate>");
            _list.ItemsSource = src;
            if (_index >= 0 && _index < _items.Count) _list.SelectedItem = _items[_index];
        }

        private FrameworkElement SideZone(bool left, double width)
        {
            var z = new Border { Width = width, Background = Brushes.Transparent, Cursor = Cursors.Hand, HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right };
            var g = new TextBlock { Text = left ? "" : "", FontSize = 22, Opacity = 0.45, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.SetResourceReference(TextBlock.StyleProperty, "Glyph");
            g.FontSize = 22;
            z.Child = g;
            z.MouseLeftButtonDown += (_, e) => { e.Handled = true; Step(left ? -1 : 1); };
            return z;
        }

        // ---------------- folders and files ----------------
        private async Task Init()
        {
            _folders = await Task.Run(() => FolderViews.FoldersWith(Folder, V.MediaPattern));
            // start where there is something to see
            var first = _folders.FirstOrDefault(f => f.count > 0);
            LoadFolder(first.path ?? Folder);
        }

        private async void LoadFolder(string dir)
        {
            if (string.Equals(dir, _current, StringComparison.OrdinalIgnoreCase)) return;
            _current = dir;
            _bar.Close();
            _resume.Visibility = Visibility.Collapsed;
            var files = await Task.Run(() => FolderViews.Files(dir, V.MediaPattern, false)
                .Where(f => V.Item(Path.GetRelativePath(Folder, f.FullName))?.Hidden != true)
                .OrderBy(f => f.Name, Comparer<string>.Create(Interop.Native.StrCmpLogicalW)).ToList());
            if (!string.Equals(dir, _current, StringComparison.OrdinalIgnoreCase)) return;
            _items = files.Select(f => new MediaEntry { Path = f.FullName, Name = f.Name, IsVideo = FileTypes.Video.Contains(f.Extension.ToLowerInvariant()) }).ToList();
            _decoded.Clear();
            _index = -1;
            _strip.ItemsSource = _items;
            FillList();
            _empty.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_items.Count > 0) Show(0);
            else { _image.Source = null; _video.Visibility = Visibility.Collapsed; _bar.Visibility = Visibility.Collapsed; _where.Text = FileSystem.DisplayName(dir); }

            // a video here was left off half way: offer to go on with it
            if (V.AskResume && VideoResume.LastIn(dir) is { } last && _items.Any(m => string.Equals(m.Path, last.path, StringComparison.OrdinalIgnoreCase)))
            {
                _offer = last;
                _resumeText.Text = Loc.F("ResumeFolderAsk", Path.GetFileNameWithoutExtension(last.path), VideoResume.Format(last.pos));
                _resume.Visibility = Visibility.Visible;
            }
        }

        /// <summary>The side list: ".." (inside a subfolder), the subfolders with pictures / videos, the files.</summary>
        private void FillList()
        {
            if (_current == null) return;
            var list = new List<MediaEntry>();
            if (!string.Equals(_current.TrimEnd('\\'), Folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                list.Add(new MediaEntry { Path = Path.GetDirectoryName(_current.TrimEnd('\\')), Name = "..", IsFolder = true });
            var subs = _folders.Where(f => string.Equals(Path.GetDirectoryName(f.path.TrimEnd('\\')), _current.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                               .Select(f => new MediaEntry { Path = f.path, Name = Path.GetFileName(f.path), IsFolder = true }).ToList();
            var cmp = Comparer<string>.Create(Interop.Native.StrCmpLogicalW);
            if (V.FoldersFirst) { list.AddRange(subs.OrderBy(m => m.Name, cmp)); list.AddRange(_items); }
            else list.AddRange(subs.Concat(_items).OrderBy(m => m.IsFolder ? m.Name : Path.GetFileNameWithoutExtension(m.Name), cmp));
            _list.ItemsSource = list;
            if (_index >= 0 && _index < _items.Count) _list.SelectedItem = _items[_index];
        }

        private void GoUp()
        {
            if (_current != null && !string.Equals(_current.TrimEnd('\\'), Folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                LoadFolder(Path.GetDirectoryName(_current.TrimEnd('\\')));
        }

        private void Step(int d)
        {
            if (_items.Count == 0) return;
            Show(Math.Clamp(_index + d, 0, _items.Count - 1));
        }

        private async void Show(int i, bool play = false, TimeSpan? at = null)
        {
            if (i < 0 || i >= _items.Count) return;
            if (i == _index && (_image.Source != null || _video.Source != null)) return;
            _index = i;
            var e = _items[i];
            if (_strip.SelectedIndex != i) _strip.SelectedIndex = i;
            _strip.ScrollIntoView(e);
            if (_list.SelectedItem != e) { _list.SelectedItem = e; _list.ScrollIntoView(e); }
            _where.Text = $"{i + 1} / {_items.Count}   ·   {e.Name}";
            _bar.Close();
            int id = ++_loadId;
            if (e.IsVideo)
            {
                _image.Source = null;
                _video.Visibility = Visibility.Visible;
                _bar.Visibility = Visibility.Visible;
                int deg = await Task.Run(() => Interop.Shell.GetVideoOrientation(e.Path));
                if (id != _loadId) return;
                _video.LayoutTransform = deg != 0 ? new RotateTransform(deg) : Transform.Identity;
                // the first frame shows at once; it plays only on Space / a click (or by itself when the view says so)
                _bar.Load(e.Path, play || at != null || V.AutoPlay, true, at);
                _playMark.Visibility = _bar.Playing ? Visibility.Collapsed : Visibility.Visible;
                return;
            }
            _video.Visibility = Visibility.Collapsed;
            _bar.Visibility = Visibility.Collapsed;
            _playMark.Visibility = Visibility.Collapsed;
            if (_decoded.TryGetValue(e.Path, out var ready)) _image.Source = ready;
            else
            {
                _image.Source = e.Thumb;   // the thumbnail first, sharp picture right after
                var img = await Decode(e.Path);
                if (id != _loadId) return;
                if (img != null) _image.Source = img;
            }
            // the next one is decoded meanwhile, so → is instant
            if (i + 1 < _items.Count && !_items[i + 1].IsVideo && !_decoded.ContainsKey(_items[i + 1].Path)) _ = Decode(_items[i + 1].Path);
        }

        private async Task<ImageSource> Decode(string path)
        {
            var img = await MediaFullscreen.DecodeFull(path, 3000);
            if (img != null)
            {
                if (_decoded.Count > 6) _decoded.Clear();
                _decoded[path] = img;
            }
            return img;
        }

        private void Fullscreen()
        {
            if (_index < 0 || _index >= _items.Count) return;
            var e = _items[_index];
            TimeSpan? at = e.IsVideo && _video.Source != null ? _bar.Position : null;
            bool playing = _bar.Playing;
            _bar.Close();
            var fs = MediaFullscreen.Open(this, _items, _index, at, playing);
            // back where the full screen ended
            _index = -1;
            var back = Math.Max(0, fs.Index);
            if (back < _items.Count && _items[back].IsVideo) Show(back, fs.VideoPlaying, fs.VideoPosition);
            else Show(back);
            Focus();
        }

        private void OnResumeChanged(string path)
        {
            foreach (var m in _items) if (string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase)) m.Refresh();
        }

        // ---------------- keys and menu ----------------
        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.OriginalSource is TextBox) return;
            if (_list.IsKeyboardFocusWithin && e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Enter or Key.Back) return;
            switch (e.Key)
            {
                case Key.Left: case Key.Up: case Key.PageUp: Step(-1); break;
                case Key.Right: case Key.Down: case Key.PageDown: Step(1); break;
                case Key.Home: Show(0); break;
                case Key.End: Show(_items.Count - 1); break;
                case Key.Space: _bar.Toggle(); break;
                case Key.F: case Key.F11: Fullscreen(); break;
                case Key.Back: GoUp(); break;
                case Key.Enter: if (_index >= 0) FileOps.Open(_items[_index].Path); break;
                default: return;
            }
            e.Handled = true;
        }

        private void StageMenu()
        {
            if (_index < 0) return;
            var e = _items[_index];
            var cm = new ContextMenu();
            cm.Items.Add(MainWindow.MI(Loc.T("Fullscreen"), "", Fullscreen));
            cm.Items.Add(MainWindow.MI(Loc.T("Open"), "", () => FileOps.Open(e.Path)));
            cm.Items.Add(MainWindow.MI(Loc.T("OpenWith"), "", () => FileOps.OpenWith(e.Path)));
            cm.Items.Add(MainWindow.MI(Loc.T("OpenLocation"), "", () => RaiseOpenFolder(Path.GetDirectoryName(e.Path), false)));
            cm.Items.Add(MainWindow.MI(Loc.T("CopyPath"), "", () => FileOps.SetClipboardText(e.Path)));
            if (e.IsVideo)
            {
                bool w = VideoResume.Watched(e.Path);
                cm.Items.Add(MainWindow.MI(Loc.T(w ? "MarkUnwatched" : "MarkWatched"), "", () => VideoResume.SetWatched(e.Path, !w)));
            }
            cm.Items.Add(new Separator());
            cm.Items.Add(MainWindow.MI(Loc.T("WxvHide"), "", () =>
            {
                V.EnsureItem(Path.GetRelativePath(Folder, e.Path)).Hidden = true;
                SaveView();
                var at = _index;
                _items.RemoveAt(at);
                _strip.ItemsSource = null; _strip.ItemsSource = _items;
                FillList();
                _index = -1;
                if (_items.Count > 0) Show(Math.Min(at, _items.Count - 1)); else { _bar.Close(); _image.Source = null; _empty.Visibility = Visibility.Visible; }
            }));
            cm.Items.Add(MainWindow.MI(Loc.T("WxvSettings"), "", RaiseOpenEditor));
            cm.IsOpen = true;
        }

        private static ScrollViewer FindScroll(DependencyObject d)
        {
            if (d is ScrollViewer sv) return sv;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                if (FindScroll(VisualTreeHelper.GetChild(d, i)) is { } r) return r;
            return null;
        }
    }
}
