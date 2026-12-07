using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using WinXplorer.Services;

namespace WinXplorer.Views
{
    /// <summary>
    /// view.wxv "games": the folder's shortcuts (games, programs) as big tiles. With the mouse on a tile its background
    /// slowly takes on the colour of the icon, and slowly lets it go again.
    /// </summary>
    public sealed class GamesViewPage : WxvPage
    {
        private readonly StackPanel _body = new() { Margin = new Thickness(22, 4, 22, 28) };

        public GamesViewPage(string folder, string file, WxvView v) : base(folder, file, v)
        {
            var head = Header();
            head.Margin = new Thickness(28, 20, 28, 12);
            var scroll = new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var root = new DockPanel();
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            root.Children.Add(scroll);
            Content = root;
            Loaded += async (_, _) => await Fill();
        }

        private async Task Fill()
        {
            var files = await Task.Run(() => FolderViews.Files(Folder, V.GamePattern, V.IncludeSubfolders, 3000)
                .Where(f => V.Item(Path.GetRelativePath(Folder, f.FullName))?.Hidden != true).ToList());
            _body.Children.Clear();
            if (files.Count == 0) { _body.Children.Add(Dim(Loc.T("WxvGamesEmpty"), 14).With(t => t.Margin = new Thickness(6, 20, 0, 0))); return; }
            var cmp = Comparer<string>.Create(Interop.Native.StrCmpLogicalW);
            foreach (var group in files.GroupBy(f => V.IncludeSubfolders ? Path.GetRelativePath(Folder, f.DirectoryName ?? Folder) : ".")
                                       .OrderBy(g => g.Key == "." ? "" : g.Key, cmp))
            {
                if (group.Key != ".")
                    _body.Children.Add(new TextBlock { Text = group.Key, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, _body.Children.Count == 0 ? 4 : 20, 0, 6) });
                var wrap = new WrapPanel();
                foreach (var f in group.OrderBy(f => Title(f), cmp)) wrap.Children.Add(Tile(f));
                _body.Children.Add(wrap);
            }
        }

        private string Title(FileInfo f) => V.Item(Path.GetRelativePath(Folder, f.FullName))?.Title is { Length: > 0 } t ? t : Path.GetFileNameWithoutExtension(f.Name);

        private FrameworkElement Tile(FileInfo f)
        {
            double size = Math.Clamp(V.TileSize, 90, 320);
            var rel = Path.GetRelativePath(Folder, f.FullName);
            var bg = new SolidColorBrush(Colors.Transparent);
            var tile = new Border { Width = size, CornerRadius = new CornerRadius(12), Margin = new Thickness(6), Padding = new Thickness(10, 14, 10, 10), Background = bg, Cursor = Cursors.Hand, BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, ToolTip = f.FullName };
            var sp = new StackPanel();
            var img = new Image { Width = size * 0.52, Height = size * 0.52, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 10) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            sp.Children.Add(img);
            sp.Children.Add(new TextBlock { Text = Title(f), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxHeight = 40, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 });
            tile.Child = sp;

            Color glow = Colors.Transparent;
            _ = Task.Run(async () =>
            {
                var custom = FolderViews.ResolveImage(Folder, V.Item(rel)?.Image);
                ImageSource src = custom != null ? await GetThumb(custom, 256) : await GetThumb(f.FullName, 256, iconOnly: true);
                var c = src is BitmapSource bs ? MainColor(bs) : (Color?)null;
                await Dispatcher.InvokeAsync(() => { img.Source = src; if (c is Color cc) glow = cc; });
            });

            // the colour comes in slowly and goes slowly (no jump), the picture itself is left alone
            tile.MouseEnter += (_, _) =>
            {
                if (!V.HoverColor) { tile.SetResourceReference(Border.BackgroundProperty, "HoverBrush"); return; }
                var to = glow == Colors.Transparent ? ((tile.TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Colors.SteelBlue) : glow;
                bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0x58, to.R, to.G, to.B), TimeSpan.FromMilliseconds(260)) { EasingFunction = new QuadraticEase() });
                tile.BorderBrush = new SolidColorBrush(Color.FromArgb(0x70, to.R, to.G, to.B));
            };
            tile.MouseLeave += (_, _) =>
            {
                if (!V.HoverColor) { tile.Background = bg; return; }
                var from = bg.Color;
                bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0, from.R, from.G, from.B), TimeSpan.FromMilliseconds(520)) { EasingFunction = new QuadraticEase() });
                tile.BorderBrush = Brushes.Transparent;
            };
            tile.MouseLeftButtonUp += (_, e) => { if (e.ChangedButton == MouseButton.Left) FileOps.Open(f.FullName); };
            tile.MouseRightButtonUp += (_, e) => { e.Handled = true; Menu(f, rel); };
            return tile;
        }

        /// <summary>The icon's own colour: the average of its colourful pixels (grey and see-through ones don't count), made a little brighter.</summary>
        private static Color? MainColor(BitmapSource src)
        {
            try
            {
                var b = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                int w = b.PixelWidth, h = b.PixelHeight;
                var px = new byte[w * h * 4];
                b.CopyPixels(px, w * 4, 0);
                double r = 0, g = 0, bl = 0, weight = 0;
                for (int i = 0; i < px.Length; i += 4 * 3)
                {
                    if (px[i + 3] < 140) continue;
                    int B = px[i], G = px[i + 1], R = px[i + 2];
                    int max = Math.Max(R, Math.Max(G, B)), min = Math.Min(R, Math.Min(G, B));
                    double sat = max == 0 ? 0 : (max - min) / (double)max;
                    if (sat < 0.25 || max < 50) continue;
                    double wgt = sat * sat;
                    r += R * wgt; g += G * wgt; bl += B * wgt; weight += wgt;
                }
                if (weight < 1) return null;
                r /= weight; g /= weight; bl /= weight;
                double m = Math.Max(r, Math.Max(g, bl));
                double k = m < 200 ? 200 / Math.Max(1, m) : 1;
                return Color.FromRgb((byte)Math.Min(255, r * k), (byte)Math.Min(255, g * k), (byte)Math.Min(255, bl * k));
            }
            catch { return null; }
        }

        private void Menu(FileInfo f, string rel)
        {
            var cm = new ContextMenu();
            cm.Items.Add(MainWindow.MI(Loc.T("Open"), "", () => FileOps.Open(f.FullName)));
            if (FileOps.CanRunAsAdmin(f.Extension)) cm.Items.Add(MainWindow.MI(Loc.T("RunAsAdmin"), "", () => FileOps.RunAsAdmin(f.FullName)));
            cm.Items.Add(MainWindow.MI(Loc.T("OpenLocation"), "", () =>
            {
                // a shortcut: where the game really is
                var target = f.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? Interop.Shell.ResolveShortcut(f.FullName) : null;
                RaiseOpenFolder(target != null && File.Exists(target) ? Path.GetDirectoryName(target) : f.DirectoryName, false);
            }));
            cm.Items.Add(new Separator());
            cm.Items.Add(MainWindow.MI(Loc.T("WxvHide"), "", async () => { V.EnsureItem(rel).Hidden = true; SaveView(); await Fill(); }));
            cm.Items.Add(MainWindow.MI(Loc.T("WxvSettings"), "", RaiseOpenEditor));
            cm.IsOpen = true;
        }
    }
}
