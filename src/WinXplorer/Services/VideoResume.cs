using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Threading;

namespace WinXplorer.Services
{
    /// <summary>
    /// Where each video was left off, and which ones were watched to the end – so a film can go on from there next time.
    /// A place is only remembered after the video really played a while (half a minute), not when it was only skimmed
    /// through and closed. Kept in the data folder (video-resume.json).
    /// </summary>
    public static class VideoResume
    {
        public sealed class Mark
        {
            public double Pos { get; set; }
            public double Len { get; set; }
            public bool Watched { get; set; }
            public DateTime When { get; set; }
        }

        /// <summary>How long a video has to play before its place is remembered.</summary>
        public const double MinPlayed = 30;

        private static readonly string FilePath = Path.Combine(AppState.DataDir, "video-resume.json");
        private static Dictionary<string, Mark> _marks;
        private static DispatcherTimer _saveTimer;

        public static event Action<string> Changed;

        private static Dictionary<string, Mark> Marks
        {
            get
            {
                if (_marks != null) return _marks;
                try
                {
                    if (File.Exists(FilePath))
                        _marks = JsonSerializer.Deserialize<Dictionary<string, Mark>>(File.ReadAllText(FilePath));
                }
                catch { }
                _marks = new Dictionary<string, Mark>(_marks ?? new(), StringComparer.OrdinalIgnoreCase);
                return _marks;
            }
        }

        /// <summary>Where to go on from (null: from the start).</summary>
        public static TimeSpan? Resume(string path)
        {
            lock (Marks) return Marks.TryGetValue(path, out var m) && m.Pos >= MinPlayed ? TimeSpan.FromSeconds(m.Pos) : null;
        }

        public static bool Watched(string path)
        {
            lock (Marks) return Marks.TryGetValue(path, out var m) && m.Watched;
        }

        /// <summary>How far it was watched (0…1, 0 when not started or finished).</summary>
        public static double Progress(string path)
        {
            lock (Marks) return Marks.TryGetValue(path, out var m) && m.Len > 0 && m.Pos >= MinPlayed ? Math.Clamp(m.Pos / m.Len, 0, 1) : 0;
        }

        /// <summary>
        /// The player stops / closes / goes to another file: <paramref name="played"/> = seconds it really played this time.
        /// Near the end it counts as watched; after a real while of playing the place is kept; a quick look changes nothing.
        /// </summary>
        public static void Report(string path, TimeSpan pos, TimeSpan len, double played)
        {
            if (string.IsNullOrEmpty(path) || len <= TimeSpan.Zero) return;
            double p = pos.TotalSeconds, l = len.TotalSeconds;
            lock (Marks)
            {
                Marks.TryGetValue(path, out var m);
                if (p >= l - Math.Max(20, l * 0.03) && played >= Math.Min(MinPlayed, l * 0.5))
                {
                    m ??= new Mark();
                    m.Watched = true; m.Pos = 0; m.Len = l; m.When = DateTime.Now;
                    Marks[path] = m;
                }
                else if (played >= MinPlayed && p >= MinPlayed)
                {
                    m ??= new Mark();
                    m.Pos = p; m.Len = l; m.When = DateTime.Now;
                    Marks[path] = m;
                }
                else return;
            }
            Changed?.Invoke(path);
            SaveSoon();
        }

        /// <summary>Played to the end.</summary>
        public static void Ended(string path, TimeSpan len) => Report(path, len, len, double.MaxValue);

        /// <summary>"No, from the start": the place is forgotten (watched stays).</summary>
        public static void Forget(string path)
        {
            lock (Marks)
            {
                if (!Marks.TryGetValue(path, out var m)) return;
                m.Pos = 0;
                if (!m.Watched) Marks.Remove(path);
            }
            Changed?.Invoke(path);
            SaveSoon();
        }

        public static void SetWatched(string path, bool watched)
        {
            lock (Marks)
            {
                Marks.TryGetValue(path, out var m);
                if (m == null) { if (!watched) return; m = Marks[path] = new Mark(); }
                m.Watched = watched; m.When = DateTime.Now;
                if (watched) m.Pos = 0;
                if (!m.Watched && m.Pos < MinPlayed) Marks.Remove(path);
            }
            Changed?.Invoke(path);
            SaveSoon();
        }

        /// <summary>The video in this folder that was left off most recently (to offer going on with it).</summary>
        public static (string path, TimeSpan pos)? LastIn(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            var prefix = dir.TrimEnd('\\') + "\\";
            lock (Marks)
            {
                var m = Marks.Where(k => k.Value.Pos >= MinPlayed && k.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                                         && k.Key.IndexOf('\\', prefix.Length) < 0 && File.Exists(k.Key))
                             .OrderByDescending(k => k.Value.When).FirstOrDefault();
                return m.Key == null ? null : (m.Key, TimeSpan.FromSeconds(m.Value.Pos));
            }
        }

        public static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

        private static void SaveSoon()
        {
            var d = System.Windows.Application.Current?.Dispatcher;
            if (d == null) { Save(); return; }
            d.BeginInvoke(() =>
            {
                if (_saveTimer == null)
                {
                    _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                    _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); Save(); };
                }
                _saveTimer.Stop();
                _saveTimer.Start();
            });
        }

        public static void Save()
        {
            try
            {
                string json;
                lock (Marks)
                {
                    // the oldest are let go after a while
                    if (Marks.Count > 3000)
                        foreach (var k in Marks.OrderBy(k => k.Value.When).Take(Marks.Count - 3000).Select(k => k.Key).ToList()) Marks.Remove(k);
                    json = JsonSerializer.Serialize(Marks);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, json);
            }
            catch { }
        }
    }

    /// <summary>Counts how long a player really plays (not how far it was jumped).</summary>
    public sealed class PlayClock
    {
        private readonly Stopwatch _sw = new();
        public void Run(bool on) { if (on) _sw.Start(); else _sw.Stop(); }
        public double Seconds => _sw.Elapsed.TotalSeconds;
        public void Reset() => _sw.Reset();
    }
}
