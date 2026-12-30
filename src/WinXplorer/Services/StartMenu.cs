using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace WinXplorer.Services
{
    /// <summary>
    /// Programs in the Start menu's list of apps (and in its search), added and removed from WinXplorer: a shortcut in the
    /// user's own Start menu folder. Pinning itself – a tile at the top of Start, a button on the taskbar – Windows allows
    /// only from its own windows ("access denied" for every other program), so that last step is the user's.
    /// </summary>
    public static class StartMenu
    {
        private static string Dir => Environment.GetEnvironmentVariable("WINXPLORER_DATA") is { Length: > 0 } test
            ? Path.Combine(test, "Start Menu") : Environment.GetFolderPath(Environment.SpecialFolder.Programs);

        private static Dictionary<string, string> Added => AppState.Settings.StartShortcuts ??= new();

        private static string KeyOf(string path) => Added.Keys.FirstOrDefault(k => k.Equals(path, StringComparison.OrdinalIgnoreCase));

        /// <summary>Added from here and still there.</summary>
        public static bool Has(string path) => KeyOf(path) is { } k && File.Exists(Added[k]);

        /// <summary>The uninstaller: the shortcuts made from here go too.</summary>
        public static void RemoveAll()
        {
            foreach (var lnk in Added.Values.ToList()) try { File.Delete(lnk); } catch { }
        }

        public static void Toggle(string path)
        {
            try
            {
                if (Has(path))
                {
                    var key = KeyOf(path);
                    File.Delete(Added[key]);   // the shortcut WinXplorer made – the program itself stays
                    Added.Remove(key);
                    AppState.Save();
                    Notify.Show(Loc.T("StartRemoved"));
                    return;
                }
                Directory.CreateDirectory(Dir);
                var lnk = FileOps.UniqueName(Dir, Name(path), ".lnk");
                if (Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase)) File.Copy(path, lnk);
                else
                {
                    dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
                    try
                    {
                        var l = sh.CreateShortcut(lnk);
                        l.TargetPath = path;
                        l.WorkingDirectory = Path.GetDirectoryName(path) ?? "";
                        l.Save();
                        Marshal.FinalReleaseComObject(l);
                    }
                    finally { Marshal.FinalReleaseComObject(sh); }
                }
                if (KeyOf(path) is { } old) Added.Remove(old);
                Added[path] = lnk;
                AppState.Save();
                Notify.Show(Loc.F("StartAdded", Path.GetFileNameWithoutExtension(lnk)));
            }
            catch (Exception ex) { Notify.Show(ex.Message); }
        }

        /// <summary>The program's own name ("Notepad++"), the file's when it has none.</summary>
        private static string Name(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)) return name;
            try
            {
                var d = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
                if (string.IsNullOrEmpty(d) || d.Length > 60) return name;
                foreach (var ch in Path.GetInvalidFileNameChars()) d = d.Replace(ch, ' ');
                return d.Trim().TrimEnd('.') is { Length: > 0 } n ? n : name;
            }
            catch { return name; }
        }
    }
}
