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
using System.Windows.Threading;
using WinXplorer.Services;
using WinXplorer.ViewModels;

namespace WinXplorer.Views
{
    /// <summary>
    /// view.wxv "media": one big picture or video, the thumbnails under it (or beside it) and the folders with pictures on
    /// the side. ← → (or the strips at the picture's sides, the wheel) go through them; Space plays / pauses a video –
    /// videos don't start by themselves unless the view says so.
    /// </summary>
    public sealed class MediaViewPage : WxvPage
    {
        /// <summary>One picture / video in the strip (its thumbnail is loaded when the strip first shows it).</summary>
        public sealed class Entry : ObservableObject
        {
            public string Path { get; init; }
            public string Name { get; init; }
            public bool IsVideo { get; init; }
            public Visibility VideoMark => IsVideo ? Visibility.Visible : Visibility.Collapsed;
            private ImageSource _thumb;
            private bool _asked;
            public ImageSource Thumb
            {
                get
                {
                    if (!_asked) { _asked = true; _ = Fill(); }
                    return _thumb;
                }
            }
            private async Task Fill() { _thumb = await GetThumb(Path, 160); if (_thumb != null) OnPropertyChanged(nameof(Thumb)); }
        }

        private readonly ListBox _folders = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        private readonly ListBox _strip = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        private readonly Grid _stage = new() { ClipToBounds = true };
        private readonly Image _image = new() { Stretch = Stretch.Uniform };
        private readonly MediaElement _video = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, ScrubbingEnabled = true, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
        private readonly TextBlock _playMark = new() { Text = "", FontSize = 54, Opacity = 0.75, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        private readonly Grid _videoBar = new() { Height = 34, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed };
        private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 10, 0), IsMoveToPointEnabled = true };
        private readonly TextBlock _time = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Margin = new Thickness(0, 0, 12, 0), Foreground = Brushes.White };
        private readonly TextBlock _playBtnGlyph = new() { Text = "", FontSize = 14, Foreground = Brushes.White };
        private readonly TextBlock _where = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520 };
        private readonly TextBlock _empty;
        private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private List<Entry> _items = new();
        private string _current;
        private int _index = -1;
        private bool _playing, _seeking;
        private int _loadId;
        private readonly Dictionary<string, ImageSource> _decoded = new(StringComparer.OrdinalIgnoreCase);

        public MediaViewPage(string folder, string file, WxvView v) : base(folder, file, v)
        {
            _where.SetResourceReference(TextBlock.ForegroundProperty, "FgDimBrush");
            _playMark.SetResourceReference(TextBlock.StyleProperty, "Glyph");
            _playMark.FontSize = 54;
            _empty = Dim(Loc.T("WxvMediaEmpty"), 14).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; t.Visibility = Visibility.Collapsed; });
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

            // ---- the stage: picture / video, with the click strips on both sides ----
            const double side = 56;   // at least 40 px each side, the whole height; no hover effect over the picture
            _image.Margin = _video.Margin = new Thickness(side, 8, side, 8);
            _stage.Children.Add(_image);
            _stage.Children.Add(_video);
            _stage.Children.Add(_playMark);
            _stage.Children.Add(_empty);
            _stage.Children.Add(SideZone(true, side));
            _stage.Children.Add(SideZone(false, side));
            BuildVideoBar();
            _stage.Children.Add(_videoBar);
            _stage.MouseWheel += (_, e) => { Step(e.Delta < 0 ? 1 : -1); e.Handled = true; };
            _image.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2 && _index >= 0) FileOps.Open(_items[_index].Path); };
            _video.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 1) TogglePlay(); };
            _stage.MouseRightButtonUp += (_, e) => { e.Handled = true; StageMenu(); };
            _video.MediaOpened += (_, _) => { _seek.Maximum = Math.Max(1, _video.NaturalDuration.HasTimeSpan ? _video.NaturalDuration.TimeSpan.TotalSeconds : 1); UpdateTime(); };
            _video.MediaEnded += (_, _) => { _video.Pause(); _video.Position = TimeSpan.Zero; SetPlaying(false); };
            _clock.Tick += (_, _) => UpdateTime();

            // ---- thumbnails ----
            bool horizontal = V.ThumbsAt is not ("left" or "right");
            _strip.ItemTemplate = (DataTemplate)XamlReader.Parse(
                "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
                "<Grid Width='104' Height='74' Margin='1'><Border CornerRadius='4' ClipToBounds='True' Background='#20808080'>" +
                "<Image Source='{Binding Thumb}' Stretch='UniformToFill' RenderOptions.BitmapScalingMode='HighQuality'/></Border>" +
                "<Border Visibility='{Binding VideoMark}' Background='#A0000000' CornerRadius='3' Padding='4,1' Margin='4' HorizontalAlignment='Left' VerticalAlignment='Bottom'>" +
                "<TextBlock Text='&#xE714;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='10' Foreground='White'/></Border></Grid></DataTemplate>");
            _strip.ItemsPanel = (ItemsPanelTemplate)XamlReader.Parse(
                "<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><VirtualizingStackPanel Orientation='" + (horizontal ? "Horizontal" : "Vertical") + "'/></ItemsPanelTemplate>");
            VirtualizingPanel.SetIsVirtualizing(_strip, true);
            VirtualizingPanel.SetVirtualizationMode(_strip, VirtualizationMode.Recycling);
            ScrollViewer.SetHorizontalScrollBarVisibility(_strip, horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(_strip, horizontal ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
            _strip.SelectionChanged += (_, _) => { if (_strip.SelectedIndex >= 0 && _strip.SelectedIndex != _index) Show(_strip.SelectedIndex); };

            // ---- folders ----
            _folders.SelectionChanged += (_, _) => { if (_folders.SelectedItem is ListBoxItem { Tag: string p }) LoadFolder(p); };

            // ---- layout ----
            var content = new DockPanel();
            if (V.FoldersAt is "left" or "right")
            {
                var fp = new Border { Width = 240, BorderThickness = V.FoldersAt == "left" ? new Thickness(0, 0, 1, 0) : new Thickness(1, 0, 0, 0), Child = _folders, Padding = new Thickness(4) };
                fp.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                DockPanel.SetDock(fp, V.FoldersAt == "left" ? Dock.Left : Dock.Right);
                content.Children.Add(fp);
            }
            if (V.ThumbsAt != "none")
            {
                var tp = new Border { Child = _strip, Padding = new Thickness(4) };
                tp.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                if (horizontal) { tp.Height = 96; tp.BorderThickness = new Thickness(0, 1, 0, 0); DockPanel.SetDock(tp, Dock.Bottom); }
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
            MouseDown += (_, _) => Focus();
            Loaded += (_, _) => { Focus(); _ = Init(); };
            Unloaded += (_, _) => { _clock.Stop(); _video.Stop(); _video.Source = null; };
        }

        private FrameworkElement SideZone(bool left, double width)
        {
            // a plain strip the whole height: a click goes back / on; the arrow is always faintly there (no hover change)
            var z = new Border { Width = width, Background = Brushes.Transparent, Cursor = Cursors.Hand, HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right, ToolTip = null };
            var g = new TextBlock { Text = left ? "" : "", FontSize = 22, Opacity = 0.45, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.SetResourceReference(TextBlock.StyleProperty, "Glyph");
            g.FontSize = 22;
            z.Child = g;
            z.MouseLeftButtonDown += (_, e) => { e.Handled = true; Step(left ? -1 : 1); };
            return z;
        }

        private void BuildVideoBar()
        {
            _videoBar.Background = new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0));
            _videoBar.Margin = new Thickness(56, 0, 56, 8);
            _videoBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _videoBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _videoBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _playBtnGlyph.SetResourceReference(TextBlock.StyleProperty, "Glyph");
            _playBtnGlyph.Foreground = Brushes.White;
            _playBtnGlyph.FontSize = 14;
            var play = new Button { Style = (Style)FindResource("IconBtn"), Width = 34, Height = 30, Content = _playBtnGlyph, ToolTip = Loc.T("WxvPlayPause") };
            play.Click += (_, _) => TogglePlay();
            _videoBar.Children.Add(play);
            Grid.SetColumn(_seek, 1); _videoBar.Children.Add(_seek);
            Grid.SetColumn(_time, 2); _videoBar.Children.Add(_time);
            _seek.PreviewMouseDown += (_, _) => _seeking = true;
            _seek.PreviewMouseUp += (_, _) => { _seeking = false; _video.Position = TimeSpan.FromSeconds(_seek.Value); };
            _seek.ValueChanged += (_, _) => { if (_seeking) _video.Position = TimeSpan.FromSeconds(_seek.Value); };
        }

        // ---------------- folders and files ----------------
        private async Task Init()
        {
            var folders = await Task.Run(() => FolderViews.FoldersWith(Folder, V.MediaPattern));
            _folders.Items.Clear();
            foreach (var (path, depth, count) in folders)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(depth * 14, 2, 0, 2) };
                var icon = new TextBlock { Text = "", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
                icon.SetResourceReference(TextBlock.StyleProperty, "Glyph");
                icon.FontSize = 13;
                sp.Children.Add(icon);
                sp.Children.Add(new TextBlock { Text = depth == 0 ? (string.IsNullOrWhiteSpace(V.Title) ? FileSystem.DisplayName(path) : V.Title) : Path.GetFileName(path), VerticalAlignment = VerticalAlignment.Center });
                if (count > 0) sp.Children.Add(Dim("  " + count, 11).With(t => t.VerticalAlignment = VerticalAlignment.Center));
                _folders.Items.Add(new ListBoxItem { Content = sp, Tag = path, ToolTip = path, Style = (Style)FindResource("NavItem") });
            }
            // start where there is something to see
            int first = folders.FindIndex(f => f.count > 0);
            if (_folders.Items.Count > 0) _folders.SelectedIndex = Math.Max(0, first);
            else LoadFolder(Folder);
        }

        private async void LoadFolder(string dir)
        {
            if (string.Equals(dir, _current, StringComparison.OrdinalIgnoreCase)) return;
            _current = dir;
            StopVideo();
            var files = await Task.Run(() => FolderViews.Files(dir, V.MediaPattern, false)
                .Where(f => V.Item(Path.GetRelativePath(Folder, f.FullName))?.Hidden != true)
                .OrderBy(f => f.Name, Comparer<string>.Create(Interop.Native.StrCmpLogicalW)).ToList());
            if (!string.Equals(dir, _current, StringComparison.OrdinalIgnoreCase)) return;
            _items = files.Select(f => new Entry { Path = f.FullName, Name = f.Name, IsVideo = FileTypes.Video.Contains(f.Extension.ToLowerInvariant()) }).ToList();
            _decoded.Clear();
            _index = -1;
            _strip.ItemsSource = _items;
            _empty.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_items.Count > 0) Show(0);
            else { _image.Source = null; _where.Text = FileSystem.DisplayName(dir); }
        }

        private void Step(int d)
        {
            if (_items.Count == 0) return;
            Show(Math.Clamp(_index + d, 0, _items.Count - 1));
        }

        private async void Show(int i)
        {
            if (i < 0 || i >= _items.Count) return;
            if (i == _index && (_image.Source != null || _video.Source != null)) return;
            _index = i;
            var e = _items[i];
            if (_strip.SelectedIndex != i) _strip.SelectedIndex = i;
            _strip.ScrollIntoView(e);
            _where.Text = $"{i + 1} / {_items.Count}   ·   {e.Name}";
            StopVideo();
            int id = ++_loadId;
            if (e.IsVideo)
            {
                _image.Source = null;
                _video.Visibility = Visibility.Visible;
                _videoBar.Visibility = Visibility.Visible;
                int deg = await Task.Run(() => Interop.Shell.GetVideoOrientation(e.Path));
                if (id != _loadId) return;
                _video.LayoutTransform = deg != 0 ? new RotateTransform(deg) : Transform.Identity;
                _video.Source = new Uri(e.Path);
                // the first frame shows at once; it plays only on Space / a click (or by itself when the view says so)
                _video.Play();
                if (V.AutoPlay) SetPlaying(true);
                else { _video.Pause(); _video.Position = TimeSpan.Zero; SetPlaying(false); }
                return;
            }
            _video.Visibility = Visibility.Collapsed;
            _videoBar.Visibility = Visibility.Collapsed;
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
            var img = await ImageLoader.RunSta(() =>
            {
                try
                {
                    var (src, _) = ImageLoader.Load(path, 3000);
                    if (src != null && src.CanFreeze && !src.IsFrozen) src.Freeze();
                    return src;
                }
                catch { return null; }
            });
            if (img != null)
            {
                if (_decoded.Count > 6) _decoded.Clear();
                _decoded[path] = img;
            }
            return img;
        }

        // ---------------- video ----------------
        private void TogglePlay()
        {
            if (_index < 0 || !_items[_index].IsVideo || _video.Source == null) return;
            if (_playing) _video.Pause(); else _video.Play();
            SetPlaying(!_playing);
        }

        private void SetPlaying(bool on)
        {
            _playing = on;
            _playMark.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            _playBtnGlyph.Text = on ? "" : "";
            if (on) _clock.Start(); else _clock.Stop();
            UpdateTime();
        }

        private void StopVideo()
        {
            _clock.Stop();
            _playing = false;
            if (_video.Source != null) { _video.Stop(); _video.Source = null; }
            _video.Visibility = Visibility.Collapsed;
            _videoBar.Visibility = Visibility.Collapsed;
            _playMark.Visibility = Visibility.Collapsed;
        }

        private void UpdateTime()
        {
            if (_video.Source == null) return;
            var pos = _video.Position;
            var len = _video.NaturalDuration.HasTimeSpan ? _video.NaturalDuration.TimeSpan : TimeSpan.Zero;
            if (!_seeking) _seek.Value = Math.Min(_seek.Maximum, pos.TotalSeconds);
            static string F(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
            _time.Text = F(pos) + " / " + F(len);
        }

        // ---------------- keys and menu ----------------
        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.OriginalSource is TextBox) return;
            switch (e.Key)
            {
                case Key.Left: case Key.Up: case Key.PageUp: Step(-1); break;
                case Key.Right: case Key.Down: case Key.PageDown: Step(1); break;
                case Key.Home: Show(0); break;
                case Key.End: Show(_items.Count - 1); break;
                case Key.Space: TogglePlay(); break;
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
            cm.Items.Add(MainWindow.MI(Loc.T("Open"), "", () => FileOps.Open(e.Path)));
            cm.Items.Add(MainWindow.MI(Loc.T("OpenWith"), "", () => FileOps.OpenWith(e.Path)));
            cm.Items.Add(MainWindow.MI(Loc.T("OpenLocation"), "", () => RaiseOpenFolder(Path.GetDirectoryName(e.Path), false)));
            cm.Items.Add(MainWindow.MI(Loc.T("CopyPath"), "", () => FileOps.SetClipboardText(e.Path)));
            cm.Items.Add(new Separator());
            cm.Items.Add(MainWindow.MI(Loc.T("WxvHide"), "", () =>
            {
                V.EnsureItem(Path.GetRelativePath(Folder, e.Path)).Hidden = true;
                SaveView();
                var at = _index;
                _items.RemoveAt(at);
                _strip.ItemsSource = null; _strip.ItemsSource = _items;
                _index = -1;
                if (_items.Count > 0) Show(Math.Min(at, _items.Count - 1)); else { StopVideo(); _image.Source = null; _empty.Visibility = Visibility.Visible; }
            }));
            cm.Items.Add(MainWindow.MI(Loc.T("WxvSettings"), "", RaiseOpenEditor));
            cm.IsOpen = true;
        }
    }
}
