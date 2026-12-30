using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WinXplorer.Services;

namespace WinXplorer.Views
{
    /// <summary>
    /// Pictures and videos on the whole screen. Moving the mouse shows the name on top, the video's bar and the other
    /// pictures / videos along the bottom (their names when the mouse is on them); they fade away again when the mouse
    /// rests. ← → / the wheel / the screen's sides go through them, Space plays, Esc (or F, F11, a double click) leaves.
    /// </summary>
    public sealed class MediaFullscreen : Window
    {
        private readonly IList<MediaEntry> _items;
        private readonly Grid _root = new() { Background = Brushes.Black };
        private readonly Image _image = new() { Stretch = Stretch.Uniform };
        private readonly MediaElement _video = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, ScrubbingEnabled = true, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
        private readonly VideoBar _bar;
        private readonly ListBox _strip = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Focusable = false };
        private readonly Border _bottom = new() { VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(24, 10, 24, 22) };
        private readonly Border _top = new() { VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(24, 14, 24, 24), IsHitTestVisible = false };
        private readonly TextBlock _name = new() { Foreground = Brushes.White, FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(2.5) };
        private readonly Dictionary<string, ImageSource> _decoded = new(StringComparer.OrdinalIgnoreCase);
        private Point _lastMouse;
        private bool _chrome = true;
        private int _loadId;

        public int Index { get; private set; } = -1;
        /// <summary>Where the video was when the window closed (to go on in the page it came from).</summary>
        public TimeSpan VideoPosition { get; private set; }
        public bool VideoPlaying { get; private set; }

        public MediaFullscreen(IList<MediaEntry> items, int index, TimeSpan? videoAt = null, bool play = false)
        {
            _items = items;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Background = Brushes.Black;
            Title = "WinXplorer";
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

            _bar = new VideoBar(_video, false) { Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
            _root.Children.Add(_image);
            _root.Children.Add(_video);
            _root.Children.Add(Side(true));
            _root.Children.Add(Side(false));

            // ---- top: the name ----
            _top.Background = new LinearGradientBrush(Color.FromArgb(0xA0, 0, 0, 0), Colors.Transparent, 90);
            _top.Child = _name;
            _root.Children.Add(_top);

            // ---- bottom: the video bar and the others ----
            _strip.ItemTemplate = MediaEntry.Template(132, 88, false);
            _strip.ItemContainerStyle = (Style)FindResource("TileItem");
            _strip.ItemsPanel = (ItemsPanelTemplate)System.Windows.Markup.XamlReader.Parse(
                "<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><VirtualizingStackPanel Orientation='Horizontal'/></ItemsPanelTemplate>");
            VirtualizingPanel.SetIsVirtualizing(_strip, true);
            VirtualizingPanel.SetScrollUnit(_strip, ScrollUnit.Pixel);
            ScrollViewer.SetHorizontalScrollBarVisibility(_strip, ScrollBarVisibility.Hidden);
            ScrollViewer.SetVerticalScrollBarVisibility(_strip, ScrollBarVisibility.Disabled);
            _strip.HorizontalAlignment = HorizontalAlignment.Center;
            _strip.ItemsSource = _items;
            _strip.SelectionChanged += (_, _) => { if (_strip.SelectedIndex >= 0 && _strip.SelectedIndex != Index) Show(_strip.SelectedIndex); };
            _strip.PreviewMouseWheel += (_, e) =>
            {
                if (FindScroll(_strip) is { } sv) sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
                e.Handled = true;
            };
            var bottom = new StackPanel();
            bottom.Children.Add(_bar);
            bottom.Children.Add(_strip);
            _bottom.Child = bottom;
            _bottom.Background = new LinearGradientBrush(Colors.Transparent, Color.FromArgb(0xC0, 0, 0, 0), 90);
            _root.Children.Add(_bottom);
            _root.Children.Add(_bar.Notice);
            Content = _root;

            _idle.Tick += (_, _) => { if (!_bottom.IsMouseOver) SetChrome(false); };
            MouseMove += (_, e) =>
            {
                var p = e.GetPosition(this);
                if ((p - _lastMouse).Length < 3) return;
                _lastMouse = p;
                SetChrome(true);
            };
            MouseWheel += (_, e) => { if (!_bottom.IsMouseOver) Step(e.Delta < 0 ? 1 : -1); };
            _video.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 1) _bar.Toggle(); };
            _root.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) Close(); };
            PreviewKeyDown += OnKey;
            _bar.PlayingChanged += on => { if (on) _idle.Start(); };
            Loaded += (_, _) =>
            {
                // the whole screen the window is on (WindowState Maximized would leave the taskbar showing)
                WindowState = WindowState.Maximized;
                Show(index, videoAt, play);
                SetChrome(true);
            };
            Closing += (_, _) =>
            {
                VideoPlaying = _bar.Playing;
                VideoPosition = _bar.Position;
                _bar.Close();
                _idle.Stop();
            };
        }

        /// <summary>Shows it full screen over the window <paramref name="owner"/> is in.</summary>
        public static MediaFullscreen Open(DependencyObject owner, IList<MediaEntry> items, int index, TimeSpan? videoAt = null, bool play = false)
        {
            var w = new MediaFullscreen(items, index, videoAt, play);
            var ow = owner == null ? null : GetWindow(owner);
            if (ow != null)
            {
                w.Owner = ow;
                // start on the owner's screen; Maximized then fills that screen
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = ow.Left + 20; w.Top = ow.Top + 20; w.Width = 400; w.Height = 300;
            }
            w.ShowDialog();
            return w;
        }

        private FrameworkElement Side(bool left)
        {
            var z = new Border { Width = 90, Background = Brushes.Transparent, Cursor = Cursors.Hand, HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right, Margin = new Thickness(0, 80, 0, 160) };
            var g = new TextBlock { Text = left ? "" : "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 28, Foreground = Brushes.White, Opacity = 0, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            z.Child = g;
            z.MouseEnter += (_, _) => g.Opacity = 0.8;
            z.MouseLeave += (_, _) => g.Opacity = 0;
            z.MouseLeftButtonDown += (_, e) => { e.Handled = true; Step(left ? -1 : 1); };
            return z;
        }

        private void SetChrome(bool on)
        {
            if (on) { _idle.Stop(); _idle.Start(); }
            if (on == _chrome) return;
            _chrome = on;
            var a = new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(on ? 150 : 400));
            _bottom.BeginAnimation(OpacityProperty, a);
            _top.BeginAnimation(OpacityProperty, a);
            _bottom.IsHitTestVisible = on;
            Cursor = on ? null : Cursors.None;
        }

        private void Step(int d)
        {
            if (_items.Count == 0) return;
            Show(Math.Clamp(Index + d, 0, _items.Count - 1));
        }

        private async void Show(int i, TimeSpan? at = null, bool play = false)
        {
            if (i < 0 || i >= _items.Count || i == Index) return;
            Index = i;
            var e = _items[i];
            if (_strip.SelectedIndex != i) _strip.SelectedIndex = i;
            _strip.ScrollIntoView(e);
            _name.Text = $"{e.Name}     {i + 1} / {_items.Count}";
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
                _bar.Load(e.Path, play || at != null, true, at);
                return;
            }
            _video.Visibility = Visibility.Collapsed;
            _bar.Visibility = Visibility.Collapsed;
            if (_decoded.TryGetValue(e.Path, out var ready)) _image.Source = ready;
            else
            {
                _image.Source = e.Thumb;
                var img = await Decode(e.Path);
                if (id != _loadId) return;
                if (img != null) _image.Source = img;
            }
            if (i + 1 < _items.Count && !_items[i + 1].IsVideo && !_items[i + 1].IsFolder && !_decoded.ContainsKey(_items[i + 1].Path)) _ = Decode(_items[i + 1].Path);
        }

        private async Task<ImageSource> Decode(string path)
        {
            var img = await DecodeFull(path, 8000);
            if (img != null)
            {
                if (_decoded.Count > 6) _decoded.Clear();
                _decoded[path] = img;
            }
            return img;
        }

        /// <summary>A picture decoded (on a background thread) up to <paramref name="maxPixels"/> on its long side.</summary>
        public static Task<ImageSource> DecodeFull(string path, int maxPixels) => ImageLoader.RunSta(() =>
        {
            try
            {
                var (src, _) = ImageLoader.Load(path, maxPixels);
                if (src != null && src.CanFreeze && !src.IsFrozen) src.Freeze();
                return src;
            }
            catch { return null; }
        });

        private void OnKey(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape: case Key.F: case Key.F11: Close(); break;
                case Key.Left: case Key.PageUp: Step(-1); break;
                case Key.Right: case Key.PageDown: Step(1); break;
                case Key.Home: Show(0); break;
                case Key.End: Show(_items.Count - 1); break;
                case Key.Space: case Key.K: _bar.Toggle(); SetChrome(true); break;
                case Key.Up: _bar.ChangeVolume(0.05); SetChrome(true); break;
                case Key.Down: _bar.ChangeVolume(-0.05); SetChrome(true); break;
                case Key.J: _bar.Seek(-10); SetChrome(true); break;
                case Key.L: _bar.Seek(10); SetChrome(true); break;
                default: return;
            }
            e.Handled = true;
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
