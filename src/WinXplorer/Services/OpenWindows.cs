using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using WinXplorer.Models;
using WinXplorer.Services;

namespace WinXplorer
{
    /// <summary>
    /// What each open window shows, kept in a small file per window (…\JKapps\WinXplorer\windows\&lt;process&gt;.txt) while
    /// it is open: the installer reads them to say which windows and tabs it is about to close (and can reopen).
    /// Also the tabs of a second window saved for a restart (the main window keeps its tabs in the settings).
    /// </summary>
    public static class OpenWindows
    {
        public static string Dir => Path.Combine(AppState.DataDir, "windows");
        private static string Own => Path.Combine(Dir, Environment.ProcessId + ".txt");
        private static DispatcherTimer _timer;
        private static string _last;
        private static Func<IReadOnlyList<(string title, string path, bool selected)>> _read;

        /// <summary>Starts keeping this window's file up to date (checked every 2 seconds, written only when it changed).</summary>
        public static void Track(Func<IReadOnlyList<(string title, string path, bool selected)>> read)
        {
            _read = read;
            try
            {
                Directory.CreateDirectory(Dir);
                // files left behind by windows that are gone (a crash, a forced shutdown)
                foreach (var f in Directory.EnumerateFiles(Dir, "*.txt"))
                {
                    if (!int.TryParse(Path.GetFileNameWithoutExtension(f), out var pid) || pid == Environment.ProcessId) continue;
                    bool alive;
                    try { using var p = Process.GetProcessById(pid); alive = p.ProcessName.Equals("WinXplorer", StringComparison.OrdinalIgnoreCase); }
                    catch { alive = false; }
                    if (!alive) try { File.Delete(f); } catch { }
                }
            }
            catch { }
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _timer.Tick += (_, _) => Write();
            _timer.Start();
            Write();
        }

        /// <summary>One line per tab: "*" for the tab in front, the tab's name, a tab, its folder.</summary>
        private static void Write()
        {
            try
            {
                var tabs = _read?.Invoke();
                if (tabs == null || tabs.Count == 0) return;
                var sb = new StringBuilder();
                foreach (var (title, path, sel) in tabs)
                    sb.Append(sel ? "*" : " ").Append(title).Append('\t').Append(ShellDevices.Is(path) ? title : path).Append("\r\n");
                var text = sb.ToString();
                if (text == _last) return;
                _last = text;
                File.WriteAllText(Own, text, new UTF8Encoding(true));
            }
            catch { }
        }

        public static void Stop()
        {
            _timer?.Stop();
            try { File.Delete(Own); } catch { }
        }

        // ---------------- a second window's tabs for a restart ----------------
        private sealed class Saved
        {
            public List<SavedTab> Tabs { get; set; }
            public int Selected { get; set; }
        }

        /// <summary>Saves the tabs to a file; returns its path (null when it couldn't).</summary>
        public static string SaveTabs(List<SavedTab> tabs, int selected)
        {
            try
            {
                var dir = Path.Combine(AppState.DataDir, "restore");
                Directory.CreateDirectory(dir);
                var f = Path.Combine(dir, Guid.NewGuid().ToString("N")[..12] + ".json");
                File.WriteAllText(f, JsonSerializer.Serialize(new Saved { Tabs = tabs, Selected = selected }));
                return f;
            }
            catch { return null; }
        }

        /// <summary>Reads (and removes) tabs saved by <see cref="SaveTabs"/>.</summary>
        public static (List<SavedTab> tabs, int selected) LoadTabs(string file)
        {
            try
            {
                var s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file));
                try { File.Delete(file); } catch { }
                return (s?.Tabs?.Where(t => t?.Left != null).ToList(), s?.Selected ?? 0);
            }
            catch { return (null, 0); }
        }
    }
}
