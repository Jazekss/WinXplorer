using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WinXplorer.Models;

namespace WinXplorer.Services
{
    /// <summary>
    /// Ready-made menus for the menu builder: for every kind (pictures, folders, programs…) the commands that make sense
    /// there, together with the programs found on this PC – Photoshop and Illustrator for pictures, VLC for video…
    /// </summary>
    public static class MenuTemplates
    {
        /// <summary>simple = the usual commands; apps = also the programs of this PC; full = everything that applies.</summary>
        public static readonly string[] Variants = { "simple", "apps", "full" };
        public static string Title(string variant) => Loc.T("Tpl_" + variant);

        /// <summary>A program that can go into a menu.</summary>
        public sealed record Pick(string Name, string Command, System.Windows.Media.ImageSource Icon, bool Row = false);

        /// <param name="Exe">File name of the program (without .exe); a trailing * = begins with.</param>
        /// <param name="Kinds">Menus it belongs to; "+" in front = as an icon in the top row.</param>
        /// <param name="Many">It opens several files at once.</param>
        private sealed record Known(string Exe, string Name, string Kinds, bool Many = true);

        // in order of preference within a kind
        private static readonly Known[] Programs =
        {
            new("photoshop", "Adobe Photoshop", "+image"),
            new("illustrator", "Adobe Illustrator", "+image"),
            new("affinity*", null, "+image"),
            new("gimp*", "GIMP", "+image"),
            new("krita", "Krita", "+image"),
            new("paintdotnet", "Paint.NET", "+image"),
            new("inkscape", "Inkscape", "image"),
            new("xnviewmp", "XnView MP", "image"),
            new("irfanview*", "IrfanView", "image"),
            new("i_view64", "IrfanView", "image"),
            new("vlc", "VLC", "+video,audio"),
            new("adobe premiere pro", "Adobe Premiere Pro", "+video"),
            new("afterfx", "Adobe After Effects", "video"),
            new("resolve", "DaVinci Resolve", "video", false),
            new("mpc-hc64", "MPC-HC", "+video"),
            new("mpc-be64", "MPC-BE", "+video"),
            new("potplayermini64", "PotPlayer", "+video"),
            new("kmplayer64", "KMPlayer", "video"),
            new("handbrake", "HandBrake", "video", false),
            new("aimp", "AIMP", "+audio"),
            new("foobar2000", "foobar2000", "+audio"),
            new("audacity", "Audacity", "+audio"),
            new("adobe audition", "Adobe Audition", "audio"),
            new("mediainfo", "MediaInfo", "video,audio", false),
            new("notepad++", "Notepad++", "+document,+item"),
            new("code", "Visual Studio Code", "+document,+item,+folder,background"),
            new("sublime_text", "Sublime Text", "+document,+item,folder"),
            new("wiztree*", "WizTree", "folder", false),
            new("windirstat", "WinDirStat", "folder", false),
            new("7zfm", "7-Zip", "+archive", false),
            new("winrar", "WinRAR", "+archive", false),
        };

        private static string ExeName(string command)
        {
            try { return Path.GetFileNameWithoutExtension(CustomCommands.Split(command).exe).ToLowerInvariant(); } catch { return ""; }
        }

        private static bool Is(Known k, string exe) => k.Exe.EndsWith('*') ? exe.StartsWith(k.Exe[..^1]) : exe == k.Exe;

        /// <summary>JKapps that take files (sent straight into them).</summary>
        public static List<Pick> OwnApps() => JkApps.Installed.Select(a => new Pick(a.Name, JkApps.Prefix + a.Name, JkApps.IconOf(a))).ToList();

        /// <summary>The known programs installed here, for one menu (null = all of them).</summary>
        public static List<Pick> Found(IReadOnlyList<AppEntry> installed, string key)
        {
            var list = new List<Pick>();
            foreach (var k in Programs)
            {
                var kinds = k.Kinds.Split(',');
                if (key != null && !kinds.Any(x => x.TrimStart('+') == key)) continue;
                var app = installed.FirstOrDefault(a => !a.IsStoreApp && Is(k, ExeName(a.Command)));
                if (app == null) continue;
                var exe = CustomCommands.Split(app.Command).exe;
                list.Add(new Pick(k.Name ?? app.Name, $"\"{exe}\" " + (k.Many && key != "background" ? "%*" : "\"%1\""), app.Icon, kinds.Contains("+" + key)));
            }
            return list;
        }

        /// <summary>All other programs of this PC (alphabetical, Windows apps last).</summary>
        public static List<Pick> Others(IReadOnlyList<AppEntry> installed)
        {
            var taken = installed.Where(a => !a.IsStoreApp && (Programs.Any(k => Is(k, ExeName(a.Command))) || JkApps.All.Any(j => ExeName(a.Command) == Path.GetFileNameWithoutExtension(j.Exe)))).ToHashSet();
            return installed.Where(a => !taken.Contains(a)).Select(a => new Pick(a.Name, a.Command, a.Icon)).ToList();
        }

        /// <summary>The menu command that opens files with this program: the one there already is, or a new one.</summary>
        public static CustomCommand Ensure(Pick p, Action<string> added = null)
        {
            string Plain(string args) => args.Replace("\"", "").Trim() is "" or "%1" or "%*" ? "" : args;
            var (exe, args) = CustomCommands.Split(p.Command);
            var old = CustomCommands.All.FirstOrDefault(c =>
            {
                var (e, a) = CustomCommands.Split(c.Command);
                return string.Equals(Environment.ExpandEnvironmentVariables(e), exe, StringComparison.OrdinalIgnoreCase) && Plain(a) == Plain(args);
            });
            if (old != null) return old;
            var n = CustomCommands.Add(Loc.F("OpenWithName", p.Name), p.Command);
            added?.Invoke(n.Id);
            return n;
        }

        private const string S = MenuCatalog.Separator, Apps = "apps";

        private static string[] Simple(string key) => key switch
        {
            "folder" => new[] { "open", "openNewTab", "openOtherPane", Apps, S, "compressZip", "pinSidebar", "terminal", "copyPath" },
            "archive" => new[] { "open", "openWith", Apps, "extractHere", "openLocation", S, "rename", "copyTo", "moveTo", "scanAv", "copyPath" },
            "program" => new[] { "open", "openTarget", "runAsAdmin", "runInTerminal", "runInTerminalAdmin", "openLocation", Apps, S, "rename", "pinStart", "pinTaskbar", "shortcutDesktop", "scanAv", "copyPath" },
            "alt" => new[] { "copyPath", "copyShortPath", "copyName", "shortcutDesktop", S, "openOtherPane", "terminal" },
            "background" => new[] { "view", "sortBy", "refresh", S, "paste", "undo", S, "newFile", "newFolder", S, "terminal", Apps, "copyPath", "pinSidebar" },
            "item" => new[] { "open", "openNewTab", "openWith", Apps, "quickView", "openTarget", "openLocation", S, "mount", "extractHere", "compressZip", "copyTo", "moveTo", "copyPath" },
            _ => new[] { "open", "openWith", Apps, "quickView", "openLocation", S, "rename", "copyTo", "moveTo", "compressZip", "copyPath" },
        };

        private static List<string> RowFor(string key) => key switch
        {
            "background" => new() { "paste", "undo", "newFolder", "refresh" },
            "program" => new() { "copy", "cut", "paste", "delete", "runAsAdmin" },
            "image" or "video" or "audio" => new() { "copy", "cut", "paste", "delete" },
            _ => new() { "copy", "cut", "paste", "rename", "delete" },
        };

        /// <summary>Builds the menu. <paramref name="added"/> gets the ids of the program commands that had to be made for it.</summary>
        public static FullMenu Build(string key, string variant, IReadOnlyList<AppEntry> installed, Action<string> added = null)
        {
            var menu = new FullMenu { Row = RowFor(key) };
            IEnumerable<string> ids = Simple(key);
            if (variant == "full")
            {
                var all = (key == "background" ? MenuCatalog.DefaultBackgroundMenu() : MenuCatalog.DefaultItemMenu())
                    .Select(e => e.Id).Where(id => !MenuCatalog.FixedLast.Contains(id)).ToList();
                all.Insert(key == "background" ? all.Count : all.IndexOf("openWith") + 1, Apps);
                ids = all;
            }
            // our own apps and the best programs right there, the others in a submenu
            var direct = new List<string>();
            var more = new List<string>();
            if (variant != "simple" && key != "alt")
            {
                var found = Found(installed, key);
                foreach (var p in found.Where(p => p.Row).Take(Math.Min(3, 8 - menu.Row.Count)))
                    menu.Row.Add(Ensure(p, added).Id);
                if (key is "image" or "item" or "document")
                    foreach (var p in OwnApps().Where(p => (p.Name == "Note+") != (key == "image")))
                        direct.Add(Ensure(p, added).Id);
                foreach (var p in found)
                {
                    var id = Ensure(p, added).Id;
                    if (menu.Row.Contains(id) || direct.Contains(id)) continue;
                    if (direct.Count < 3) direct.Add(id); else more.Add(id);
                }
                if (more.Count == 1) { direct.AddRange(more); more.Clear(); }
            }
            foreach (var id in ids)
            {
                if (id == Apps)
                {
                    foreach (var d in direct) menu.Entries.Add(new MenuEntry { Id = d });
                    if (more.Count > 0)
                    {
                        menu.Entries.Add(new MenuEntry { Id = MenuCatalog.SubPrefix + Guid.NewGuid().ToString("N")[..8], Label = Loc.T("TplMorePrograms") });
                        foreach (var m in more) menu.Entries.Add(new MenuEntry { Id = m });
                        menu.Entries.Add(new MenuEntry { Id = MenuCatalog.SubEnd });
                    }
                    continue;
                }
                if (menu.Row.Contains(id)) continue;   // an icon already
                if (id == S && (menu.Entries.Count == 0 || menu.Entries[^1].Id == S)) continue;
                menu.Entries.Add(new MenuEntry { Id = id });
            }
            while (menu.Entries.Count > 0 && menu.Entries[^1].Id == S) menu.Entries.RemoveAt(menu.Entries.Count - 1);
            return menu;
        }
    }
}
