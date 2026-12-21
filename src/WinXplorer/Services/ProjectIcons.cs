using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Windows.Media;

namespace WinXplorer.Services
{
    /// <summary>
    /// The picture a tab shows for a folder: inside a project of a projects view (view.wxv) – also deep in its
    /// subfolders – the project's logo; inside a folder with its own icon (desktop.ini) that icon; else null.
    /// So with many projects open, every tab says at a glance which project it is in.
    /// </summary>
    public static class ProjectIcons
    {
        private sealed record Hit(string Logo, string IconFolder, DateTime At);
        private static readonly ConcurrentDictionary<string, Hit> _hits = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, (DateTime stamp, WxvView view)> _views = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, ImageSource> _images = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The tab picture for this folder, or null when it has none of its own.</summary>
        public static ImageSource For(string path)
        {
            var hit = Find(path);
            if (hit == null) return null;
            if (hit.Logo != null) return Image(hit.Logo);
            try { return IconService.GetPathIcon(hit.IconFolder); } catch { return null; }
        }

        private static Hit Find(string path)
        {
            if (string.IsNullOrEmpty(path) || path.StartsWith(@"\\") || path.StartsWith("::") || !Path.IsPathRooted(path)
                || ShellDevices.Is(path) || Archives.Split(path) != null) return null;
            if (_hits.TryGetValue(path, out var h) && DateTime.UtcNow - h.At < TimeSpan.FromSeconds(30)) return h.Logo == null && h.IconFolder == null ? null : h;
            h = Look(path) ?? new Hit(null, null, DateTime.UtcNow);
            _hits[path] = h;
            return h.Logo == null && h.IconFolder == null ? null : h;
        }

        private static Hit Look(string path)
        {
            try
            {
                var d = new DirectoryInfo(path.TrimEnd('\\'));
                for (int level = 0; d?.Parent != null && level < 12; level++, d = d.Parent)
                {
                    // a project of a projects view: the view sits in its parent (or, with categories, its grandparent)
                    if (ProjectView(d.Parent.FullName, "folders") is { } v1 && Logo(d.Parent.FullName, v1, d) is { } l1) return new Hit(l1, null, DateTime.UtcNow);
                    if (d.Parent.Parent != null && ProjectView(d.Parent.Parent.FullName, "categories") is { } v2 && Logo(d.Parent.Parent.FullName, v2, d) is { } l2)
                        return new Hit(l2, null, DateTime.UtcNow);
                    // a folder the user gave its own icon (not Windows' own folders like Documents)
                    if (OwnIcon(d.FullName)) return new Hit(null, d.FullName, DateTime.UtcNow);
                }
            }
            catch { }
            return null;
        }

        private static WxvView ProjectView(string folder, string source)
        {
            var f = Path.Combine(folder, FolderViews.FileName);
            if (!File.Exists(f)) return null;
            var stamp = File.GetLastWriteTimeUtc(f);
            if (!_views.TryGetValue(f, out var c) || c.stamp != stamp) _views[f] = c = (stamp, FolderViews.Load(f));
            var v = c.view;
            if (v == null || !v.Enabled || v.Source != source || v.Layout is "media" or "documents" or "games") return null;
            return v;
        }

        private static string Logo(string viewFolder, WxvView v, DirectoryInfo project)
        {
            var rel = Path.GetRelativePath(viewFolder, project.FullName);
            return FolderViews.ResolveImage(viewFolder, v.Item(rel)?.Image) ?? FolderViews.FindLogo(project);
        }

        private static bool OwnIcon(string dir)
        {
            var ini = Path.Combine(dir, "desktop.ini");
            if (!File.Exists(ini)) return false;
            try
            {
                var lines = File.ReadLines(ini).Take(40).Select(l => l.Trim()).ToList();
                return !lines.Any(l => l.StartsWith("LocalizedResourceName", StringComparison.OrdinalIgnoreCase))
                    && lines.Any(l => l.StartsWith("IconResource", StringComparison.OrdinalIgnoreCase) || l.StartsWith("IconFile", StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }

        private static ImageSource Image(string file)
        {
            DateTime stamp;
            try { stamp = File.GetLastWriteTimeUtc(file); } catch { return null; }
            var key = file + "|" + stamp.Ticks;
            if (_images.TryGetValue(key, out var img)) return img;
            try
            {
                var (src, _) = ImageLoader.Load(file, 64);
                if (src != null && src.CanFreeze && !src.IsFrozen) src.Freeze();
                if (src != null) _images[key] = src;
                return src;
            }
            catch { return null; }
        }
    }
}
