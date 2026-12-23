using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using WinXplorer.Interop;

namespace WinXplorer.Services
{
    /// <summary>
    /// File work in places only administrators may change (Program Files, Windows, another user's folders…) with ONE
    /// question. Windows' own way asks twice: "You need administrator permission – Continue", then User Account Control.
    /// Here it is known beforehand that rights are missing, so a second WinXplorer is started as administrator for this
    /// one job (one User Account Control prompt); it does the job and quits. WinXplorer itself stays a normal program –
    /// everything opened from it would run as administrator too, and nothing could be dragged in from other programs.
    /// </summary>
    public static class Elevated
    {
        public const string Arg = "--elevated";

        public enum Result { Done, Failed, Refused, Unavailable }

        public sealed class Request
        {
            public string Op { get; set; }          // shell | rename | mkdir | put
            public uint Func { get; set; }          // shell: FO_COPY / FO_MOVE / FO_DELETE
            public ushort Flags { get; set; }
            public string[] From { get; set; }
            public string[] To { get; set; }        // shell: one folder; rename: new full paths; put: the target
        }

        // ---------------- are rights missing? ----------------
        private const uint DELETE = 0x10000, ADD_FILE = 0x2, ADD_SUBDIR = 0x4;

        /// <summary>
        /// Copying / moving these into <paramref name="destDir"/> needs administrator rights (and asking for them can help).
        /// </summary>
        public static bool NeededFor(IReadOnlyList<string> src, string destDir, bool move)
        {
            if (!CanHelp(src.Append(destDir))) return false;
            uint want = 0;
            foreach (var s in src) want |= Directory.Exists(s) ? ADD_SUBDIR : ADD_FILE;
            return Denied(destDir, want) || move && src.Take(200).Any(s => Denied(s, DELETE));
        }

        public static bool NeededToDelete(IReadOnlyList<string> paths) => CanHelp(paths) && paths.Take(200).Any(s => Denied(s, DELETE));

        /// <summary>Only for drives of this PC: an administrator's process doesn't see mapped network drives, and has no more rights there.</summary>
        private static bool CanHelp(IEnumerable<string> paths) =>
            !Environment.IsPrivilegedProcess && paths.Select(p => { try { return Path.GetPathRoot(p); } catch { return null; } })
                .Distinct(StringComparer.OrdinalIgnoreCase).All(LocalRoot);

        private static bool LocalRoot(string root)
        {
            if (root == null || root.Length != 3 || root[1] != ':') return false;   // \\server\share, a phone…
            try { if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable)) return false; } catch { return false; }
            // "subst" drives exist only for the user's own session
            var sb = new StringBuilder(260);
            return QueryDosDeviceW(root[..2], sb, sb.Capacity) == 0 || !sb.ToString().StartsWith(@"\??\");
        }

        /// <summary>Asks Windows for the right without using it: nothing is created or changed.</summary>
        private static bool Denied(string path, uint access)
        {
            const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
            var h = CreateFileW(path, access, 7, IntPtr.Zero, 3 /* OPEN_EXISTING */, backupSemantics | openReparsePoint, IntPtr.Zero);
            if (h != new IntPtr(-1)) { CloseHandle(h); return false; }
            return Marshal.GetLastWin32Error() == 5;
        }

        /// <summary>False when User Account Control is set to let administrators through without asking.</summary>
        public static bool Asks
        {
            get
            {
                try
                {
                    using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
                    return k?.GetValue("EnableLUA") is not 0 && k?.GetValue("ConsentPromptBehaviorAdmin") is not 0;
                }
                catch { return false; }
            }
        }

        // ---------------- asking for the job ----------------
        /// <summary>Copy / move / delete with Windows' own progress and "replace?" dialogs.</summary>
        public static Result Shell(uint func, string[] from, string to, ushort flags) =>
            Run(new Request { Op = "shell", Func = func, Flags = flags, From = from, To = to == null ? null : new[] { to } });

        public static Result Rename(IReadOnlyList<(string from, string to)> pairs) =>
            CanHelp(pairs.Select(p => p.from)) ? Run(new Request { Op = "rename", From = pairs.Select(p => p.from).ToArray(), To = pairs.Select(p => p.to).ToArray() }) : Result.Unavailable;

        public static Result NewFolder(string path) =>
            CanHelp(new[] { path }) ? Run(new Request { Op = "mkdir", To = new[] { path } }) : Result.Unavailable;

        /// <summary>Copies a prepared file to its place (never over an existing one).</summary>
        public static Result Put(string tmp, string target) =>
            CanHelp(new[] { tmp, target }) ? Run(new Request { Op = "put", From = new[] { tmp }, To = new[] { target } }) : Result.Unavailable;

        private static Result Run(Request r)
        {
            string file = null;
            try
            {
                var dir = Path.Combine(Path.GetTempPath(), "WinXplorer");
                Directory.CreateDirectory(dir);
                file = Path.Combine(dir, "elevated-" + Guid.NewGuid().ToString("N") + ".json");
                var bytes = JsonSerializer.SerializeToUtf8Bytes(r);
                File.WriteAllBytes(file, bytes);
                // the job's fingerprint goes on the command line: another program changing the file after the prompt
                // would otherwise get its own job done as administrator
                var psi = new ProcessStartInfo(Environment.ProcessPath!, $"{Arg} \"{file}\" {Convert.ToHexString(SHA256.HashData(bytes))}")
                {
                    UseShellExecute = true, Verb = "runas", ErrorDialog = false, WorkingDirectory = AppContext.BaseDirectory,
                };
                Process p;
                try { p = Process.Start(psi); }
                catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return Result.Refused; }
                catch { return Result.Unavailable; }
                if (p == null) return Result.Unavailable;
                using (p)
                {
                    Wait(p);
                    return p.ExitCode == 0 ? Result.Done : Result.Failed;
                }
            }
            catch { return Result.Failed; }
            finally { if (file != null) try { File.Delete(file); } catch { } }
        }

        /// <summary>Waits for the helper; on the UI thread the window stays alive meanwhile.</summary>
        private static void Wait(Process p)
        {
            var app = Application.Current;
            if (app == null || !app.Dispatcher.CheckAccess()) { p.WaitForExit(); return; }
            var t = Task.Run(() => p.WaitForExit());
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                var frame = new DispatcherFrame();
                t.ContinueWith(_ => frame.Continue = false);
                Dispatcher.PushFrame(frame);
            }
            finally { Mouse.OverrideCursor = null; }
        }

        // ---------------- the administrator's side ----------------
        /// <summary>Does the job described in the file (this process runs as administrator). Returns the exit code.</summary>
        public static int Perform(string[] args)
        {
            try
            {
                if (args.Length != 3) return 2;
                var bytes = File.ReadAllBytes(args[1]);
                if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), args[2], StringComparison.OrdinalIgnoreCase)) return 3;
                var r = JsonSerializer.Deserialize<Request>(bytes);
                switch (r.Op)
                {
                    case "shell":
                        if (r.Func is not (Native.FO_COPY or Native.FO_MOVE or Native.FO_DELETE)) return 2;
                        var op = new Native.SHFILEOPSTRUCT
                        {
                            wFunc = r.Func,
                            pFrom = string.Join("\0", r.From) + "\0\0",
                            pTo = r.To == null ? null : r.To[0] + "\0\0",
                            fFlags = r.Flags,
                        };
                        return Native.SHFileOperationW(ref op) == 0 && op.fAnyOperationsAborted == 0 ? 0 : 1;
                    case "rename":
                        var errors = new List<string>();
                        FileOps.RenameBatch(r.From.Zip(r.To, (a, b) => (a, b)).ToList(), errors, record: false);
                        return errors.Count == 0 ? 0 : 1;
                    case "mkdir":
                        Directory.CreateDirectory(r.To[0]);
                        return 0;
                    case "put":
                        File.Copy(r.From[0], r.To[0], false);
                        return 0;
                }
                return 2;
            }
            catch { return 1; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint QueryDosDeviceW(string device, StringBuilder target, int max);
    }
}
