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
            public string Sha256 { get; init; }
        }

        public static Info Available { get; private set; }
        public static event Action Found;

        public static Version Current => Version.TryParse(AppState.Test("WINXPLORER_VERSION"), out var tv) ? tv : typeof(App).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

        private static readonly HttpClient Http = new(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };

        static UpdateCheck()
        {
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("WinXplorer-UpdateCheck");
            Http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        }

        /// <summary>A while after start, and then every 12 hours while WinXplorer runs.</summary>
        public static void Start()
        {
            // the installer of this (or an older) version isn't needed any more
            try
            {
                foreach (var f in Directory.GetFiles(Path.Combine(Path.GetTempPath(), "WinXplorer-update")))
                    if (Version.TryParse(Path.GetFileNameWithoutExtension(f).Split('-')[^1], out var v) && v <= Current) File.Delete(f);
            }
            catch { }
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
            string inst = null, sha = null; long size = 0;
            if (r.TryGetProperty("assets", out var assets))
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.GetProperty("name").GetString() ?? "";
                    if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !name.Contains("Setup", StringComparison.OrdinalIgnoreCase)) continue;
                    inst = a.GetProperty("browser_download_url").GetString();
                    size = a.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0;
                    if (a.TryGetProperty("digest", out var dg) && dg.GetString() is { } ds && ds.StartsWith("sha256:")) sha = ds[7..];
                    break;
                }
            var info = new Info
            {
                Version = ver,
                Page = r.TryGetProperty("html_url", out var h) ? h.GetString() : ReleasesUrl,
                Installer = inst,
                Size = size,
                Sha256 = sha,
                Notes = r.TryGetProperty("body", out var b) ? b.GetString() : null,
            };
            Available = info;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Found?.Invoke());
            return info;
        }

        /// <summary>The window is shown only once per new version (after that the pulsing button is enough).</summary>
        /// <summary>The version told about before this one wasn't installed either.</summary>
        public static bool Skipped(Info i) => i != null && Version.TryParse(AppState.Settings.UpdateAnnounced, out var told) && told > Current && told < i.Version;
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
            if (i.Sha256 != null)
            {
                string sum;
                await using (var c = File.OpenRead(part)) sum = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(c, ct));
                if (!sum.Equals(i.Sha256, StringComparison.OrdinalIgnoreCase)) { File.Delete(part); throw new IOException(Loc.T("UpdateDamaged")); }
            }
            File.Move(part, file, true);
            return file;
        }

        /// <summary>
        /// Installs over the running version without a wizard (only Windows' own Yes / No may appear). With
        /// <paramref name="reopen"/> the installer closes the windows and opens them again as they were.
        /// </summary>
        public static void RunInstaller(string file, bool reopen)
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var forAll = AppContext.BaseDirectory.StartsWith(programFiles + "\\", StringComparison.OrdinalIgnoreCase);
            Process.Start(new ProcessStartInfo(file)
            {
                UseShellExecute = true,
                Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /SP- " + (forAll ? "/ALLUSERS" : "/CURRENTUSER") + (reopen ? "" : " /NORUN"),
            });
        }

        // every window is a process of its own: the choice is kept in a file, and the last one to close installs
        private static string PendingFile => Path.Combine(AppState.DataDir, "pending-update.txt");

        public static void InstallOnExit(string file) { try { File.WriteAllText(PendingFile, file); } catch { } }

        /// <summary>WinXplorer is closing: install the update that was put off until now, when this was the last window.</summary>
        public static void ApplyPending()
        {
            try
            {
                if (!File.Exists(PendingFile)) return;
                var me = Process.GetCurrentProcess();
                foreach (var p in Process.GetProcessesByName(me.ProcessName))
                    if (p.Id != me.Id && p.SessionId == me.SessionId && p.MainWindowHandle != IntPtr.Zero) return;
                var file = File.ReadAllText(PendingFile).Trim();
                File.Delete(PendingFile);
                var name = Path.GetFileNameWithoutExtension(file);
                if (File.Exists(file) && Version.TryParse(name[(name.LastIndexOf('-') + 1)..], out var v) && v > Current) RunInstaller(file, false);
            }
            catch { }
        }
    }
}
