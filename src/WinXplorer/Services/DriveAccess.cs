using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace WinXplorer.Services
{
    /// <summary>
    /// Some drives have the root folder locked like the Windows drive: an ordinary account may make folders there,
    /// but not files (a drive that once held Windows, or was prepared by the Windows installer). Every new file,
    /// copy or move into such a root then needs administrator permission – Explorer silently gets it, WinXplorer
    /// has to ask each time. Offered once per drive: give the signed-in users the same rights in the root that
    /// a normal second drive has (one permission prompt), and the questions stop for good.
    /// </summary>
    public static class DriveAccess
    {
        private const string AuthenticatedUsers = "S-1-5-11", Users = "S-1-5-32-545";
        private static readonly HashSet<string> _asked = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The root folder of a drive that isn't the Windows drive (the only place the fix is offered).</summary>
        private static string FixableRoot(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            string root;
            try { root = Path.GetPathRoot(dir); } catch { return null; }
            if (root == null || root.Length != 3 || !FileOps.SameDir(root, dir)) return null;
            if (string.Equals(root, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase)) return null;
            try
            {
                var di = new DriveInfo(root);
                if (di.DriveType is not (DriveType.Fixed or DriveType.Removable) || di.DriveFormat != "NTFS") return null;
            }
            catch { return null; }
            return root;
        }

        /// <summary>
        /// False only for such a drive root where this account may not create files (everything else: true –
        /// the copy itself finds out and Windows asks as before).
        /// </summary>
        public static bool CanWrite(string dir)
        {
            var root = FixableRoot(dir);
            if (root == null) return true;
            try
            {
                var probe = Path.Combine(root, ".wx-" + Guid.NewGuid().ToString("N")[..8]);
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch (Exception ex) { return !ShellFileOp.IsDenied(ex); }
        }

        /// <summary>
        /// Asks once per drive whether to fix its root's permissions; true when fixed (the caller tries again the
        /// normal way). False = not such a drive, already asked, "only this time", or the permission prompt said no.
        /// </summary>
        public static bool OfferFix(string dir)
        {
            var root = FixableRoot(dir);
            if (root == null) return false;
            var app = Application.Current;
            if (app == null) return false;
            if (!app.Dispatcher.CheckAccess()) return app.Dispatcher.Invoke(() => OfferFix(dir));
            if (!_asked.Add(root)) return false;
            var drive = root.TrimEnd('\\');
            var owner = app.MainWindow is { IsVisible: true } w ? w : null;
            if (!Views.InputDialog.Confirm(owner, Loc.F("DriveAccessTitle", drive), Loc.F("DriveAccessAsk", drive),
                    Loc.T("DriveAccessFix"), Loc.T("DriveAccessOnce"))) return false;
            return Grant(root);
        }

        /// <summary>
        /// Signed-in users may change what's in the drive's root – as on a normal second drive. When the folders
        /// below already get these rights (usual), only the root itself changes: quick, nothing else is touched.
        /// </summary>
        private static bool Grant(string root)
        {
            var ace = InheritsModify(root) ? "M" : "(OI)(CI)M";
            var psi = new ProcessStartInfo("icacls.exe", $"{root} /grant *{AuthenticatedUsers}:{ace}")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            };
            Process p;
            try { p = Process.Start(psi); }
            catch { return false; }   // the user said no at the permission prompt
            if (p == null) return false;
            // giving rights to the folders below too can take a while on a big drive: keep the window alive meanwhile
            var t = Task.Run(() => { using (p) { p.WaitForExit(); return p.ExitCode; } });
            if (!t.Wait(300))
            {
                Mouse.OverrideCursor = Cursors.Wait;
                try
                {
                    var frame = new DispatcherFrame();
                    t.ContinueWith(_ => frame.Continue = false);
                    Dispatcher.PushFrame(frame);
                }
                finally { Mouse.OverrideCursor = null; }
            }
            bool ok = t.Result == 0 && CanWrite(root);
            Notify.Show(ok ? Loc.F("DriveAccessDone", root.TrimEnd('\\')) : Loc.F("DriveAccessFailed", root.TrimEnd('\\')));
            return ok;
        }

        /// <summary>Folders and files below the root already get "change" rights for signed-in users.</summary>
        private static bool InheritsModify(string root)
        {
            try
            {
                var acl = new DirectoryInfo(root).GetAccessControl(AccessControlSections.Access);
                foreach (FileSystemAccessRule r in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                {
                    if (r.AccessControlType != AccessControlType.Allow) continue;
                    if (r.IdentityReference.Value is not (AuthenticatedUsers or Users)) continue;
                    if ((r.FileSystemRights & FileSystemRights.Modify) != FileSystemRights.Modify) continue;
                    if (r.InheritanceFlags.HasFlag(InheritanceFlags.ContainerInherit) && r.InheritanceFlags.HasFlag(InheritanceFlags.ObjectInherit)) return true;
                }
            }
            catch { }
            return false;
        }
    }
}
