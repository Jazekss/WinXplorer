using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Effects;
using Ellipse = System.Windows.Shapes.Ellipse;
using Path = System.IO.Path;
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
            // names on / off
            var names = new ToggleButton { Style = (Style)FindResource("Toggle"), Width = 34, Height = 30, IsChecked = V.ShowNames, ToolTip = Loc.T("WxvShowNames"), VerticalAlignment = VerticalAlignment.Top,
                                           Content = new TextBlock { Text = "", Style = (Style)FindResource("Glyph"), FontSize = 15 } };
            names.Click += async (_, _) => { V.ShowNames = names.IsChecked == true; SaveView(); await Fill(); };
            var head = Header(26, names);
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

        private string Title(FileInfo f) => V.Item(Path.GetRelativePath(Folder, f.FullName))?.Title is { Length: > 0 } t ? t : CleanName(f.Name);

        /// <summary>
        /// A shortcut's name without what Windows added: "Asterigos.exe - saisne.lnk" → "Asterigos" (" - Shortcut",
        /// " - saisne", " - Verknüpfung"… in any language, and the ".exe").
        /// </summary>
        public static string CleanName(string fileName)
        {
            var n = Path.GetFileNameWithoutExtension(fileName);
            if (Path.GetExtension(fileName).ToLowerInvariant() is ".lnk" or ".url")
            {
                var m = System.Text.RegularExpressions.Regex.Match(n, @"^(.+?)\s+-\s+(\p{L}+)(\s*\(\d+\))?$");
                if (m.Success && ShortcutWords.Contains(m.Groups[2].Value)) n = m.Groups[1].Value;
            }
            foreach (var x in new[] { ".exe", ".lnk", ".url", ".bat", ".cmd" })
                if (n.EndsWith(x, StringComparison.OrdinalIgnoreCase)) n = n[..^x.Length];
            n = n.Replace('_', ' ').Trim();
            return n.Length > 0 ? n : Path.GetFileNameWithoutExtension(fileName);
        }

        private static readonly HashSet<string> ShortcutWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "Shortcut", "saisne", "Saīsne", "nuoroda", "Otsetee", "Verknüpfung", "Raccourci", "Ярлык", "Skrót", "Snelkoppeling", "Collegamento",
            "Acceso directo", "Atalho", "Genvej", "Snarvei", "Genväg", "Pikakuvake", "Zástupce", "Parancsikon", "Kısayol", "Ярлик", "Προσαρμογή",
            "Comandă rapidă", "Prečica", "Bližnjica", "Odkaz", "ショートカット", "快捷方式", "바로 가기",
        };

        private FrameworkElement Tile(FileInfo f)
        {
            double size = Math.Clamp(V.TileSize, 90, 320);
            double icon = size * 0.52;
            var rel = Path.GetRelativePath(Folder, f.FullName);

            // the tile itself takes no clicks – only the icon and the name do (a smaller, invisible hit area)
            var tile = new Grid { Width = size, Margin = new Thickness(6), Background = null };
            var hit = new StackPanel { Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand, ToolTip = f.FullName, Margin = new Thickness(0, 10, 0, 8) };

            // behind the icon: a soft round glow of its colour (no square)
            var glowBrush = new RadialGradientBrush { GradientStops = { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1) } };
            var halo = new Ellipse { Width = icon * 1.9, Height = icon * 1.9, Fill = glowBrush, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var img = new Image { Width = icon, Height = icon, Stretch = Stretch.Uniform, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            // the glow around the icon follows its own shape (a shadow of its pixels, not of its box)
            var shine = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 0, Opacity = 0, Color = Colors.White, RenderingBias = RenderingBias.Quality };
            img.Effect = shine;
            var iconBox = new Grid { Width = icon, Height = icon, HorizontalAlignment = HorizontalAlignment.Center };
            iconBox.Children.Add(new Canvas { Width = icon, Height = icon, ClipToBounds = false, IsHitTestVisible = false }.With(c => { Canvas.SetLeft(halo, (icon - halo.Width) / 2); Canvas.SetTop(halo, (icon - halo.Height) / 2); c.Children.Add(halo); }));
            iconBox.Children.Add(img);
            hit.Children.Add(iconBox);
            if (V.ShowNames)
                hit.Children.Add(new TextBlock { Text = Title(f), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxHeight = 40, MaxWidth = size - 16, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13, Margin = new Thickness(0, 10, 0, 0) });
            else hit.ToolTip = Title(f);
            tile.Children.Add(hit);

            Color glow = Colors.Transparent;
            _ = Task.Run(async () =>
            {
                var custom = FolderViews.ResolveImage(Folder, V.Item(rel)?.Image);
                ImageSource src = custom != null ? await GetThumb(custom, 256, iconOnly: Path.GetExtension(custom).ToLowerInvariant() is ".exe" or ".ico" or ".lnk" or ".dll") : await GetThumb(f.FullName, 256, iconOnly: true);
                var c = src is BitmapSource bs ? MainColor(bs) : (Color?)null;
                await Dispatcher.InvokeAsync(() => { img.Source = src; if (c is Color cc) glow = cc; });
            });

            var scale = (ScaleTransform)img.RenderTransform;
            var ease = new QuadraticEase();
            void Animate(bool on)
            {
                var to = glow == Colors.Transparent ? ((tile.TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Colors.SteelBlue) : glow;
                var inT = TimeSpan.FromMilliseconds(on ? 280 : 520);
                if (V.HoverColor)
                {
                    glowBrush.GradientStops[0].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(Color.FromArgb((byte)(on ? 0x70 : 0), to.R, to.G, to.B), inT) { EasingFunction = ease });
                    glowBrush.GradientStops[1].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(Color.FromArgb(0, to.R, to.G, to.B), inT));
                }
                shine.Color = to;
                // the light comes out of the icon: the glow grows and brightens, the icon lifts a little
                shine.BeginAnimation(DropShadowEffect.BlurRadiusProperty, new DoubleAnimation(on ? 26 : 0, inT) { EasingFunction = ease });
                shine.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(on ? 0.95 : 0, inT) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(on ? 1.07 : 1, inT) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(on ? 1.07 : 1, inT) { EasingFunction = ease });
            }
            hit.MouseEnter += (_, _) => Animate(true);
            hit.MouseLeave += (_, _) => Animate(false);
            hit.MouseLeftButtonUp += (_, e) => { if (e.ChangedButton == MouseButton.Left) FileOps.Open(f.FullName); };
            hit.MouseRightButtonUp += (_, e) => { e.Handled = true; Menu(f, rel); };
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
            cm.Items.Add(MainWindow.MI(Loc.T("WxvRenameTile"), "\uE8AC", async () =>
            {
                var cur = V.Item(rel)?.Title ?? Title(f);
                var t = InputDialog.Ask(Window.GetWindow(this), Loc.T("WxvRenameTile"), Loc.T("WxvTileName"), cur);
                if (t == null) return;
                V.EnsureItem(rel).Title = string.IsNullOrWhiteSpace(t) || t == CleanName(f.Name) ? null : t.Trim();
                SaveView(); await Fill();
            }));
            cm.Items.Add(MainWindow.MI(Loc.T("WxvChangeIcon"), "\uE91B", async () =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Loc.T("WxvIconFilter") + "|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.ico;*.exe|*.*|*.*" };
                if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
                try
                {
                    var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
                    // a program's icon is taken from where it is; a picture is copied next to the view
                    V.EnsureItem(rel).Image = ext is ".exe" ? dlg.FileName : FolderViews.AddImage(Folder, dlg.FileName);
                    SaveView(); await Fill();
                }
                catch (Exception ex) { Notify.Show(ex.Message); }
            }));
            if (V.Item(rel) is { } it && (it.Title != null || it.Image != null))
                cm.Items.Add(MainWindow.MI(Loc.T("WxvResetTile"), "\uE777", async () => { it.Title = null; it.Image = null; SaveView(); await Fill(); }));
            cm.Items.Add(MainWindow.MI(Loc.T("WxvHide"), "", async () => { V.EnsureItem(rel).Hidden = true; SaveView(); await Fill(); }));
            cm.Items.Add(MainWindow.MI(Loc.T("WxvSettings"), "", RaiseOpenEditor));
            cm.IsOpen = true;
        }
    }
}
