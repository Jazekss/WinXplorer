using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WinXplorer.Services;
using WinXplorer.ViewModels;

namespace WinXplorer.Views
{
    /// <summary>
    /// A folder's page from its view.wxv (cards, media, documents or games): the title on top with "open as folder" and
    /// the view's settings, and the events the pane listens to.
    /// </summary>
    public abstract class WxvPage : UserControl
    {
        public event Action<string, bool> OpenFolder;   // path, new tab
        public event Action OpenPlain, OpenEditor;
        /// <summary>The view's "hide the navigation pane" was switched (true = hidden).</summary>
        public event Action<bool> SidebarChanged;

        protected readonly string Folder, ViewFile;
        protected readonly WxvView V;
        /// <summary>The pane the page is shown in (previews use it).</summary>
        public PaneViewModel Pane { get; set; }

        protected WxvPage(string folder, string file, WxvView v)
        {
            Folder = folder; ViewFile = file; V = v;
            Focusable = true;
            SetResourceReference(BackgroundProperty, "ContentBrush");
            SetResourceReference(ForegroundProperty, "FgBrush");
        }

        /// <summary>The page for this view's layout.</summary>
        public static WxvPage Create(string folder, string file, WxvView v) => v.Layout switch
        {
            "media" => new MediaViewPage(folder, file, v),
            "documents" => new DocumentsViewPage(folder, file, v),
            "games" => new GamesViewPage(folder, file, v),
            _ => new FolderViewControl(folder, file, v),
        };

        protected void RaiseOpenFolder(string path, bool newTab) => OpenFolder?.Invoke(path, newTab);
        protected void RaiseOpenPlain() => OpenPlain?.Invoke();
        protected void RaiseOpenEditor() => OpenEditor?.Invoke();

        /// <summary>Title (and subtitle) with the two buttons on the right; <paramref name="extra"/> sits between them.</summary>
        protected DockPanel Header(double titleSize = 26, UIElement extra = null)
        {
            var head = new DockPanel();
            var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            // this view without the window's navigation pane (remembered in the view)
            var side = new System.Windows.Controls.Primitives.ToggleButton { Style = (Style)FindResource("Toggle"), Width = 34, Height = 30, Margin = new Thickness(6, 0, 0, 0), IsChecked = !V.HideSidebar,
                                                                           ToolTip = Loc.T("WxvSidebarTip"), Content = new TextBlock { Text = "", Style = (Style)FindResource("Glyph"), FontSize = 14 } };
            side.Click += (_, _) => { V.HideSidebar = side.IsChecked != true; SaveView(); SidebarChanged?.Invoke(V.HideSidebar); };
            tools.Children.Add(side);
            tools.Children.Add(ToolBtn("", Loc.T("WxvOpenPlain"), RaiseOpenPlain));
            tools.Children.Add(ToolBtn("", Loc.T("WxvSettings"), RaiseOpenEditor));
            DockPanel.SetDock(tools, Dock.Right); head.Children.Add(tools);
            if (extra != null) { DockPanel.SetDock(extra, Dock.Right); head.Children.Add(extra); }
            var titles = new StackPanel();
            titles.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(V.Title) ? FileSystem.DisplayName(Folder) : V.Title, FontSize = titleSize, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.IsNullOrWhiteSpace(V.Subtitle)) titles.Children.Add(Dim(V.Subtitle, 13).With(t => t.Margin = new Thickness(0, 2, 0, 0)));
            head.Children.Add(titles);
            return head;
        }

        protected static TextBlock Dim(string text, double size = 12)
        {
            var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
            t.SetResourceReference(TextBlock.ForegroundProperty, "FgDimBrush");
            return t;
        }

        protected Button ToolBtn(string glyph, string text, Action a)
        {
            var b = new Button { Style = (Style)FindResource("SubtleBtn"), Margin = new Thickness(6, 0, 0, 0), ToolTip = text };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), FontSize = 14, Margin = new Thickness(0, 0, 8, 0) });
            sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            b.Content = sp;
            b.Click += (_, _) => a();
            return b;
        }

        protected void SaveView()
        {
            var err = FolderViews.Save(ViewFile, V);
            if (err != null) Notify.Show(err);
        }

        // ---------------- thumbnails (pictures, videos, icons) ----------------
        private static readonly SemaphoreSlim _decoders = new(4);
        private static readonly ConcurrentDictionary<string, ImageSource> _thumbs = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// A small picture of the file into <paramref name="target"/>: Windows' thumbnail (pictures and videos alike), or
        /// WinXplorer's own decoder for pictures Windows can't do. <paramref name="iconOnly"/>: the file's big icon.
        /// </summary>
        public static async Task LoadThumb(string path, int size, Image target, bool iconOnly = false)
        {
            var img = await GetThumb(path, size, iconOnly);
            if (img != null) target.Source = img;
        }

        public static async Task<ImageSource> GetThumb(string path, int size, bool iconOnly = false)
        {
            DateTime stamp;
            try { stamp = System.IO.File.GetLastWriteTimeUtc(path); } catch { return null; }
            var key = path + "|" + size + "|" + iconOnly + "|" + stamp.Ticks;
            if (_thumbs.TryGetValue(key, out var cached)) return cached;
            await _decoders.WaitAsync();
            try
            {
                var img = await ImageLoader.RunSta(() =>
                {
                    try
                    {
                        ImageSource src = Interop.Shell.GetThumbnail(path, size, iconOnly ? Interop.Shell.SIIGBF_ICONONLY | Interop.Shell.SIIGBF_BIGGERSIZEOK : Interop.Shell.SIIGBF_BIGGERSIZEOK);
                        if (src == null && !iconOnly && FileTypes.IsViewableImage(path)) (src, _) = ImageLoader.Load(path, size);
                        if (src != null && src.CanFreeze && !src.IsFrozen) src.Freeze();
                        return src;
                    }
                    catch { return null; }
                });
                if (img == null) return null;
                if (_thumbs.Count > 4000) _thumbs.Clear();
                _thumbs[key] = img;
                return img;
            }
            finally { _decoders.Release(); }
        }
    }
}
