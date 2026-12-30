using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Media;

namespace WinXplorer.Services
{
    /// <summary>
    /// Sending files to the other JKapps. They take them from their "inbox" folder
    /// (%LOCALAPPDATA%\JKapps\&lt;App&gt;\inbox) – the same way Brauzer sends pictures and texts to them:
    /// &lt;id&gt;.json = { v, kind: "text" | "image", title, text, file, source, time }, a picture beside it as &lt;id&gt;.&lt;ext&gt;.
    /// Note+ also gets path (the file itself, so the tab can save back into it), target "notes" (its Notes mode, not a
    /// project) and open = true (show it right away) – like "Edit with Notepad++". Older Note+ versions ignore these.
    /// As a menu command: <c>jkapp:AniSprite</c>, <c>jkapp:Note+</c>.
    /// </summary>
    public static class JkApps
    {
        public const string Prefix = "jkapp:";
        private const long MaxText = 10 << 20, MaxImage = 64 << 20;

        public sealed record App(string Name, string Exe, bool Texts);

        public static readonly App[] All = { new("AniSprite", "anisprite.exe", false), new("Note+", "noteplus.exe", true) };

        private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".svg" };
        private static readonly HashSet<string> Texts = new(
            (".txt .text .md .markdown .csv .tsv .log .nfo .json .jsonc .json5 .xml .xsd .xsl .yml .yaml .toml .ini .cfg .conf .config .properties .reg .inf .url " +
             ".html .htm .xhtml .css .scss .sass .less .js .mjs .cjs .jsx .ts .tsx .vue .svelte .php .phtml .twig .cs .csproj .sln .xaml .vb .fs .c .h .cpp .hpp .cc " +
             ".java .kt .kts .gradle .py .pyw .rb .go .rs .swift .dart .lua .pl .r .sql .ps1 .psm1 .bat .cmd .sh .iss .nsi .nsh .srt .vtt .tex .diff .patch " +
             ".htaccess .gitignore .gitattributes .editorconfig .env .dockerignore .npmrc").Split(' '), StringComparer.OrdinalIgnoreCase);

        public static App Get(string command) =>
            command != null && command.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? All.FirstOrDefault(a => a.Name.Equals(command[Prefix.Length..].Trim(), StringComparison.OrdinalIgnoreCase)) : null;

        public static string ExeOf(App a)
        {
            var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "JKapps", a.Name, a.Exe);
            return File.Exists(p) ? p : null;
        }

        public static IEnumerable<App> Installed => All.Where(a => ExeOf(a) != null);

        public static ImageSource IconOf(App a) => ExeOf(a) is { } exe ? IconService.GetPathIcon(exe) : null;

        public static bool Takes(App a, string file)
        {
            var ext = Path.GetExtension(file);
            // pictures go to AniSprite; into a note they are dragged or pasted
            return a.Texts ? Texts.Contains(ext) : Images.Contains(ext);
        }

        private static string Inbox(App a)
        {
            // tests never put anything into the real apps
            var root = Environment.GetEnvironmentVariable("WINXPLORER_DATA") is { Length: > 0 } test ? test
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(root, "JKapps", a.Name, "inbox");
        }

        /// <summary>Puts the files into the app's inbox and opens the app. Runs on a background thread.</summary>
        public static void Send(App a, IList<string> paths)
        {
            var files = paths.Where(p => Takes(a, p)).ToList();
            if (files.Count == 0) { Notify.Show(Loc.F("JkAppCant", a.Name)); return; }
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    int n = 0;
                    foreach (var f in files) if (Put(a, f)) n++;
                    if (n == 0) { Notify.Show(Loc.F("JkAppCant", a.Name)); return; }
                    Notify.Show(Loc.F("JkAppSent", a.Name, Loc.Items(n)));
                    Open(a);
                }
                catch (Exception ex) { Notify.Show(a.Name + ": " + ex.Message); }
            });
        }

        internal static bool Put(App a, string path)
        {
            var ext = Path.GetExtension(path);
            bool image = Images.Contains(ext);
            if (new FileInfo(path).Length > (image ? MaxImage : MaxText)) return false;
            var dir = Inbox(a);
            Directory.CreateDirectory(dir);
            var id = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N")[..6];
            var title = Path.GetFileNameWithoutExtension(path);
            var time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            object item;
            if (image)
            {
                var file = id + ext.ToLowerInvariant();
                File.Copy(path, Path.Combine(dir, file));
                try { File.SetAttributes(Path.Combine(dir, file), FileAttributes.Normal); } catch { }
                item = new { v = 1, kind = "image", title, file, url = "", pageUrl = "", source = "WinXplorer", time, path, target = "notes", open = true };
            }
            else item = new { v = 1, kind = "text", title = Path.GetFileName(path), text = ReadText(path), url = "", source = "WinXplorer", time, path, target = "notes", open = true };
            // the app reads *.json: it appears there only when it is complete
            var tmp = Path.Combine(dir, id + ".tmp");
            File.WriteAllText(tmp, JsonSerializer.Serialize(item));
            File.Move(tmp, Path.Combine(dir, id + ".json"));
            return true;
        }

        /// <summary>UTF-8 / UTF-16, or the old Windows ("ANSI") encoding when the file isn't valid UTF-8.</summary>
        private static string ReadText(string path)
        {
            var bytes = File.ReadAllBytes(path);
            try
            {
                using var r = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true);
                return r.ReadToEnd();
            }
            catch (DecoderFallbackException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                int page = 0;   // by WinXplorer's language: Baltic for Latvian even when Windows itself is in English
                try { page = System.Globalization.CultureInfo.GetCultureInfo(Loc.Code).TextInfo.ANSICodePage; } catch { }
                return Encoding.GetEncoding(page).GetString(bytes);
            }
        }

        /// <summary>Brings the running app to the front, or starts it.</summary>
        private static void Open(App a)
        {
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(a.Exe)))
                using (p)
                {
                    var h = p.MainWindowHandle;
                    if (h == IntPtr.Zero) continue;
                    if (IsIconic(h)) ShowWindow(h, 9 /* SW_RESTORE */);
                    SetForegroundWindow(h);
                    return;
                }
            if (ExeOf(a) is { } exe) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
        }

        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    }
}
