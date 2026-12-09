using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WinXplorer.Services
{
    /// <summary>
    /// Looks (now and then, quietly) whether a newer WinXplorer has been published. When there is one, WinXplorer says so
    /// once with a small window; after that only a softly pulsing download button stays in the toolbar – no nagging.
    /// The new version can be downloaded and installed from there, or its page opened.
    /// </summary>
    public static class UpdateCheck
    {
        public const string Repo = "Jazekss/WinXplorer";
        /// <summary>Where the releases are listed (the website's download links point there too).</summary>
        public const string ReleasesUrl = "https://github.com/" + Repo + "/releases/latest";

        public sealed class Info
        {
            public Version Version { get; init; }
            public string Page { get; init; }
            public string Installer { get; init; }
            public long Size { get; init; }
            public string Notes { get; init; }
        }

        public static Info Available { get; private set; }
        public static event Action Found;

        public static Version Current => typeof(App).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

        private static readonly HttpClient Http = new(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };

        static UpdateCheck()
        {
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("WinXplorer-UpdateCheck");
            Http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        }

        /// <summary>A while after start, and then every 12 hours while WinXplorer runs.</summary>
        public static void Start()
        {
            if (!AppState.Settings.CheckUpdates) return;
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(15));
                while (true)
                {
                    try { await CheckNow(); } catch { }
                    await Task.Delay(TimeSpan.FromHours(12));
                }
            });
        }

        public static async Task<Info> CheckNow()
        {
            var json = await Http.GetStringAsync("https://api.github.com/repos/" + Repo + "/releases/latest");
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
            if (r.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return null;
            var tag = r.GetProperty("tag_name").GetString()?.TrimStart('v', 'V') ?? "";
            if (!Version.TryParse(tag, out var ver)) return null;
            ver = new Version(ver.Major, ver.Minor, Math.Max(0, ver.Build));
            AppState.Settings.LastUpdateCheck = DateTime.Now;
            if (ver <= Current) return null;
            string inst = null; long size = 0;
            if (r.TryGetProperty("assets", out var assets))
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.GetProperty("name").GetString() ?? "";
                    if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !name.Contains("Setup", StringComparison.OrdinalIgnoreCase)) continue;
                    inst = a.GetProperty("browser_download_url").GetString();
                    size = a.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0;
                    break;
                }
            var info = new Info
            {
                Version = ver,
                Page = r.TryGetProperty("html_url", out var h) ? h.GetString() : ReleasesUrl,
                Installer = inst,
                Size = size,
                Notes = r.TryGetProperty("body", out var b) ? b.GetString() : null,
            };
            Available = info;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Found?.Invoke());
            return info;
        }

        /// <summary>The window is shown only once per new version (after that the pulsing button is enough).</summary>
        public static bool ShouldAnnounce(Info i) => i != null && AppState.Settings.UpdateAnnounced != i.Version.ToString();
        public static void MarkAnnounced(Info i) { if (i != null) { AppState.Settings.UpdateAnnounced = i.Version.ToString(); AppState.Save(); } }

        /// <summary>Downloads the installer to the temp folder (progress 0…1); null when it failed.</summary>
        public static async Task<string> Download(Info i, IProgress<double> progress, CancellationToken ct)
        {
            if (i?.Installer == null) return null;
            var dir = Path.Combine(Path.GetTempPath(), "WinXplorer-update");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "WinXplorer-Setup-" + i.Version + ".exe");
            var part = file + ".part";
            using (var resp = await Http.GetAsync(i.Installer, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? i.Size;
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(part);
                var buf = new byte[1 << 16];
                long got = 0; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    got += n;
                    if (total > 0) progress?.Report(Math.Min(1, got / (double)total));
                }
                if (i.Size > 0 && got != i.Size) throw new IOException("Download incomplete");
            }
            File.Move(part, file, true);
            return file;
        }

        /// <summary>Starts the installer (it closes WinXplorer, updates and opens the windows again).</summary>
        public static void RunInstaller(string file)
        {
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
    }
}
