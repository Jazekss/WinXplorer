using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using WinXplorer.Models;

namespace WinXplorer.Services
{
    /// <summary>
    /// Phones, cameras and other portable (MTP) devices: they have no drive letter, only a place in Windows' shell
    /// ("This PC › Galaxy S23 › Internal storage › DCIM"). WinXplorer keeps them as their shell parsing names
    /// ("::{20D04FE0-…}\\\?\usb#…") and reads / copies them through the shell – the same way Explorer does.
    /// </summary>
    public static class ShellDevices
    {
        public const string ThisPcId = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";

        /// <summary>A place that only exists in the shell (a phone and everything on it).</summary>
        public static bool Is(string path) => path != null && path.StartsWith("::{", StringComparison.Ordinal) && path.Length > ThisPcId.Length;

        // ---------------- reading ----------------
        /// <summary>Phones / cameras plugged in now (shown in This PC next to the drives).</summary>
        public static List<FileItem> Devices()
        {
            var list = new List<FileItem>();
            try
            {
                Sta(() =>
                {
                    foreach (var (it, attrs) in Children(ThisPcId))
                    {
                        try
                        {
                            if ((attrs & SFGAO_FILESYSTEM) != 0 || (attrs & SFGAO_FOLDER) == 0) continue;
                            var parsing = Name(it, SIGDN_DESKTOPABSOLUTEPARSING);
                            if (parsing == null || !parsing.Contains(@"\\?\")) continue;   // devices only (not network places, Linux…)
                            Remember(parsing, it);
                            list.Add(new FileItem
                            {
                                Name = Name(it, SIGDN_NORMALDISPLAY) ?? parsing, FullPath = parsing,
                                IsDirectory = true, IsDrive = true, IsShell = true, Attributes = 0x10,
                            });
                        }
                        finally { Marshal.ReleaseComObject(it); }
                    }
                    return 0;
                }, 4000);
            }
            catch { }
            Known = list;
            return list;
        }

        /// <summary>The devices found the last time (for the sidebar, without asking Windows again).</summary>
        public static IReadOnlyList<FileItem> Known { get; private set; } = Array.Empty<FileItem>();

        /// <summary>Something that changes when a device is plugged in or out.</summary>
        public static string Signature(IEnumerable<FileItem> list) => string.Join("|", list.Select(d => d.FullPath));

        /// <summary>What is inside a device folder.</summary>
        public static List<FileItem> List(string path, bool showHidden, CancellationToken ct)
        {
            return Sta(() =>
            {
                var list = new List<FileItem>();
                foreach (var (it, attrs) in Children(path))
                {
                    try
                    {
                        if (ct.IsCancellationRequested) break;
                        if (!showHidden && (attrs & SFGAO_HIDDEN) != 0) continue;
                        bool dir = (attrs & SFGAO_FOLDER) != 0 && (attrs & SFGAO_STREAM) == 0;
                        var parsing = Name(it, SIGDN_DESKTOPABSOLUTEPARSING);
                        if (parsing == null) continue;
                        Remember(parsing, it);
                        string name = dir ? Name(it, SIGDN_NORMALDISPLAY) : Str(it, PKEY_FileName) ?? Name(it, SIGDN_PARENTRELATIVEEDITING) ?? Name(it, SIGDN_NORMALDISPLAY);
                        list.Add(new FileItem
                        {
                            Name = name ?? "?", FullPath = parsing, IsDirectory = dir, IsShell = true,
                            Attributes = dir ? 0x10u : 0x80u,
                            Size = dir ? 0 : (long)U64(it, PKEY_Size),
                            Modified = Time(it, PKEY_DateModified), Created = Time(it, PKEY_DateCreated),
                        });
                    }
                    finally { Marshal.ReleaseComObject(it); }
                }
                return list;
            }, 60000) ?? throw new IOException(Loc.T("NotResponding"));
        }

        /// <summary>The folder above (This PC for a device itself).</summary>
        public static string Parent(string path)
        {
            try
            {
                return Sta(() =>
                {
                    var it = Item(path);
                    try
                    {
                        it.GetParent(out var pp);
                        if (pp == IntPtr.Zero) return FileSystem.ThisPC;
                        var parent = (IShellItem2)Marshal.GetObjectForIUnknown(pp);
                        Marshal.Release(pp);
                        try
                        {
                            var p = Name(parent, SIGDN_DESKTOPABSOLUTEPARSING);
                            return Is(p) ? p : FileSystem.ThisPC;
                        }
                        finally { Marshal.ReleaseComObject(parent); }
                    }
                    finally { Marshal.ReleaseComObject(it); }
                }, 3000) ?? FileSystem.ThisPC;
            }
            catch { return FileSystem.ThisPC; }
        }

        private static readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The name Windows shows for it ("Galaxy S23", "Internal storage", "DCIM").</summary>
        public static string DisplayName(string path)
        {
            lock (_names) if (_names.TryGetValue(path, out var n)) return n;
            string name = null;
            try
            {
                name = Sta(() =>
                {
                    var it = Item(path);
                    try { return Name(it, SIGDN_NORMALDISPLAY); }
                    finally { Marshal.ReleaseComObject(it); }
                }, 3000);
            }
            catch { }
            name ??= path[(path.LastIndexOf('\\') + 1)..];
            lock (_names) _names[path] = name;
            return name;
        }

        /// <summary>The way up to it, for the address bar: (name, path) from the device down to this folder.</summary>
        public static List<(string name, string path)> Chain(string path)
        {
            var chain = new List<(string, string)>();
            for (var p = path; Is(p) && chain.Count < 40; p = Parent(p)) chain.Insert(0, (DisplayName(p), p));
            return chain;
        }

        /// <summary>Paths of the items in a drag / clipboard that came from the shell (a phone in Explorer or here) – null when none.</summary>
        public static string[] FromData(System.Windows.IDataObject data)
        {
            try
            {
                if (data == null || !data.GetDataPresent(CFSTR_SHELLIDLIST)) return null;
                if (data.GetData(CFSTR_SHELLIDLIST) is not MemoryStream ms) return null;
                var bytes = ms.ToArray();
                int count = BitConverter.ToInt32(bytes, 0);
                if (count <= 0) return null;
                var h = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                try
                {
                    var basePtr = h.AddrOfPinnedObject();
                    var folder = basePtr + BitConverter.ToInt32(bytes, 4);
                    var result = new List<string>();
                    for (int i = 1; i <= count; i++)
                    {
                        var child = basePtr + BitConverter.ToInt32(bytes, 4 + 4 * i);
                        var full = ILCombine(folder, child);
                        try
                        {
                            if (SHGetNameFromIDList(full, SIGDN_DESKTOPABSOLUTEPARSING, out var p) == 0 && p != IntPtr.Zero)
                            {
                                var name = Marshal.PtrToStringUni(p);
                                Marshal.FreeCoTaskMem(p);
                                result.Add(name);
                                if (Is(name))
                                {
                                    var pb = new byte[ILGetSize(full)];
                                    Marshal.Copy(full, pb, 0, pb.Length);
                                    lock (_pidls) _pidls[name] = pb;
                                }
                            }
                        }
                        finally { ILFree(full); }
                    }
                    return result.Count > 0 ? result.ToArray() : null;
                }
                finally { h.Free(); }
            }
            catch { return null; }
        }

        /// <summary>
        /// Windows' own data object for these items (what Explorer puts on the clipboard / drags): other programs
        /// and Explorer can paste / drop phone files only through it. Call on the UI thread.
        /// </summary>
        public static object DataObject(string[] paths)
        {
            var pidls = new List<IntPtr>();
            try
            {
                foreach (var p in paths)
                    if (Pidl(p) is var pidl && pidl != IntPtr.Zero) pidls.Add(pidl);
                if (pidls.Count == 0) return null;
                if (SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out var arr) != 0 || arr == IntPtr.Zero) return null;
                try
                {
                    var bhid = BHID_DataObject; var iid = IID_IDataObject;
                    if (BindArray(arr, ref bhid, ref iid, out var dobj) != 0 || dobj == IntPtr.Zero) return null;
                    var o = Marshal.GetObjectForIUnknown(dobj);
                    Marshal.Release(dobj);
                    return o;
                }
                finally { Marshal.Release(arr); }
            }
            catch { return null; }
            finally { foreach (var p in pidls) ILFree(p); }
        }

        /// <summary>Opens it with its program, like a double-click in Explorer (Windows copies a phone's file over first).</summary>
        public static void Open(string path)
        {
            var pidl = Pidl(path);
            if (pidl == IntPtr.Zero) return;
            try
            {
                var info = new SHELLEXECUTEINFO
                {
                    cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(), fMask = SEE_MASK_INVOKEIDLIST | SEE_MASK_FLAG_NO_UI,
                    hwnd = FileOps.MainHwnd, lpIDList = pidl, nShow = 1,
                };
                if (!ShellExecuteExW(ref info)) Notify.Show(new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
            finally { ILFree(pidl); }
        }

        // ---------------- helpers ----------------
        /// <summary>Runs shell work on its own STA thread (portable devices answer there) and waits for it.</summary>
        private static T Sta<T>(Func<T> work, int timeoutMs)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA && System.Windows.Application.Current?.Dispatcher.CheckAccess() != true)
                return work();
            T result = default;
            Exception error = null;
            var t = new Thread(() => { try { result = work(); } catch (Exception ex) { error = ex; } }) { IsBackground = true, Name = "ShellDevice" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            if (!t.Join(timeoutMs)) return default;
            if (error != null) throw error;
            return result;
        }

        private static IShellItem2 Item(string path)
        {
            var pidl = Pidl(path);
            if (pidl == IntPtr.Zero) throw new DirectoryNotFoundException(path);
            try
            {
                var iid = typeof(IShellItem2).GUID;
                Marshal.ThrowExceptionForHR(SHCreateItemFromIDList(pidl, ref iid, out var p));
                var it = (IShellItem2)Marshal.GetObjectForIUnknown(p);
                Marshal.Release(p);
                return it;
            }
            finally { ILFree(pidl); }
        }

        // A phone's storage ("…\SID-{20001,,32207896576}") and what is on it can't always be found again from its name
        // (Windows answers "value does not fall within the expected range"), so the shell's own id of everything seen is kept.
        private static readonly Dictionary<string, byte[]> _pidls = new(StringComparer.OrdinalIgnoreCase);

        private static void Remember(string path, IShellItem2 it)
        {
            try
            {
                if (SHGetIDListFromObject(it, out var pidl) != 0 || pidl == IntPtr.Zero) return;
                try
                {
                    var bytes = new byte[ILGetSize(pidl)];
                    Marshal.Copy(pidl, bytes, 0, bytes.Length);
                    lock (_pidls) { if (_pidls.Count > 20000) _pidls.Clear(); _pidls[path] = bytes; }
                }
                finally { ILFree(pidl); }
            }
            catch { }
        }

        /// <summary>The shell id of a device path (free it with ILFree); IntPtr.Zero when it can't be found.</summary>
        internal static IntPtr Pidl(string path)
        {
            if (string.IsNullOrEmpty(path)) return IntPtr.Zero;
            byte[] b;
            lock (_pidls) _pidls.TryGetValue(path, out b);
            if (b != null)
            {
                var m = Marshal.AllocCoTaskMem(b.Length);
                Marshal.Copy(b, 0, m, b.Length);
                return m;
            }
            if (SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, out _) == 0 && pidl != IntPtr.Zero) return pidl;
            if (!Is(path)) return IntPtr.Zero;
            // walk down from the nearest folder that is known, looking at what each one holds
            int cut = path.LastIndexOf('\\');
            if (cut <= ThisPcId.Length) return IntPtr.Zero;
            var parent = path[..cut];
            try
            {
                Sta(() =>
                {
                    foreach (var (it, _) in Children(parent))
                    {
                        try
                        {
                            var p = Name(it, SIGDN_DESKTOPABSOLUTEPARSING);
                            if (p != null) Remember(p, it);
                        }
                        finally { Marshal.ReleaseComObject(it); }
                    }
                    return 0;
                }, 20000);
            }
            catch { }
            lock (_pidls) _pidls.TryGetValue(path, out b);
            if (b == null) return IntPtr.Zero;
            var mm = Marshal.AllocCoTaskMem(b.Length);
            Marshal.Copy(b, 0, mm, b.Length);
            return mm;
        }

        private static IEnumerable<(IShellItem2 item, uint attrs)> Children(string path)
        {
            var folder = Item(path);
            IEnumShellItems en;
            try
            {
                var bhid = BHID_EnumItems; var iid = typeof(IEnumShellItems).GUID;
                folder.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out var pe);
                en = (IEnumShellItems)Marshal.GetObjectForIUnknown(pe);
                Marshal.Release(pe);
            }
            finally { Marshal.ReleaseComObject(folder); }
            try
            {
                while (en.Next(1, out var p, out var got) == 0 && got == 1 && p != IntPtr.Zero)
                {
                    IShellItem2 it;
                    try { it = (IShellItem2)Marshal.GetObjectForIUnknown(p); }
                    catch { Marshal.Release(p); continue; }
                    Marshal.Release(p);
                    uint a = 0;
                    try { it.GetAttributes(SFGAO_FOLDER | SFGAO_FILESYSTEM | SFGAO_STREAM | SFGAO_HIDDEN, out a); } catch { }
                    yield return (it, a);
                }
            }
            finally { Marshal.ReleaseComObject(en); }
        }

        private static string Name(IShellItem2 it, uint sigdn)
        {
            try
            {
                it.GetDisplayName(sigdn, out var p);
                if (p == IntPtr.Zero) return null;
                var s = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                return string.IsNullOrEmpty(s) ? null : s;
            }
            catch { return null; }
        }

        private static string Str(IShellItem2 it, PROPERTYKEY key)
        {
            if (it.GetString(ref key, out var p) != 0 || p == IntPtr.Zero) return null;
            var s = Marshal.PtrToStringUni(p);
            Marshal.FreeCoTaskMem(p);
            return string.IsNullOrEmpty(s) ? null : s;
        }

        private static ulong U64(IShellItem2 it, PROPERTYKEY key) => it.GetUInt64(ref key, out var v) == 0 ? v : 0;

        private static DateTime Time(IShellItem2 it, PROPERTYKEY key)
        {
            try { return it.GetFileTime(ref key, out var ft) == 0 && ft > 0 ? DateTime.FromFileTime(ft) : DateTime.MinValue; }
            catch { return DateTime.MinValue; }
        }

        // ---------------- interop ----------------
        private const uint SFGAO_FOLDER = 0x20000000, SFGAO_FILESYSTEM = 0x40000000, SFGAO_STREAM = 0x00400000, SFGAO_HIDDEN = 0x00080000;
        private const uint SIGDN_NORMALDISPLAY = 0, SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000, SIGDN_PARENTRELATIVEEDITING = 0x80031001;
        private const string CFSTR_SHELLIDLIST = "Shell IDList Array";
        private static readonly Guid BHID_EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");
        private static readonly Guid BHID_DataObject = new("b8c0bd9f-ed24-455c-83e6-d5390c4fe8c4");
        private static readonly Guid IID_IDataObject = new("0000010e-0000-0000-c000-000000000046");

        [StructLayout(LayoutKind.Sequential)] private struct PROPERTYKEY { public Guid fmtid; public uint pid; }
        private static PROPERTYKEY Key(string g, uint pid) => new() { fmtid = new Guid(g), pid = pid };
        private static readonly PROPERTYKEY PKEY_Size = Key("b725f130-47ef-101a-a5f1-02608c9eebac", 12);
        private static readonly PROPERTYKEY PKEY_DateModified = Key("b725f130-47ef-101a-a5f1-02608c9eebac", 14);
        private static readonly PROPERTYKEY PKEY_DateCreated = Key("b725f130-47ef-101a-a5f1-02608c9eebac", 15);
        private static readonly PROPERTYKEY PKEY_FileName = Key("41cf5ae0-f75a-4806-bd87-59c7d9248eb9", 100);

        [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem2
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IntPtr ppsi);
            void GetDisplayName(uint sigdnName, out IntPtr ppszName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IntPtr psi, uint hint, out int piOrder);
            void GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
            void GetPropertyStoreWithCreateObject(int flags, IntPtr punk, ref Guid riid, out IntPtr ppv);
            void GetPropertyStoreForKeys(IntPtr keys, uint cKeys, int flags, ref Guid riid, out IntPtr ppv);
            void GetPropertyDescriptionList(ref PROPERTYKEY key, ref Guid riid, out IntPtr ppv);
            void Update(IntPtr pbc);
            void GetProperty(ref PROPERTYKEY key, IntPtr ppropvar);
            void GetCLSID(ref PROPERTYKEY key, out Guid clsid);
            [PreserveSig] int GetFileTime(ref PROPERTYKEY key, out long ft);
            [PreserveSig] int GetInt32(ref PROPERTYKEY key, out int i);
            [PreserveSig] int GetString(ref PROPERTYKEY key, out IntPtr psz);
            [PreserveSig] int GetUInt32(ref PROPERTYKEY key, out uint ui);
            [PreserveSig] int GetUInt64(ref PROPERTYKEY key, out ulong ull);
            [PreserveSig] int GetBool(ref PROPERTYKEY key, out int b);
        }

        [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEnumShellItems
        {
            [PreserveSig] int Next(uint celt, out IntPtr rgelt, out uint pceltFetched);
            [PreserveSig] int Skip(uint celt);
            [PreserveSig] int Reset();
            [PreserveSig] int Clone(out IntPtr ppenum);
        }

        /// <summary>IShellItemArray::BindToHandler through its vtable (slot 3), so the array needs no interface declaration.</summary>
        private static int BindArray(IntPtr arr, ref Guid bhid, ref Guid riid, out IntPtr ppv)
        {
            var vtbl = Marshal.ReadIntPtr(arr);
            var fn = Marshal.GetDelegateForFunctionPointer<BindFn>(Marshal.ReadIntPtr(vtbl, 3 * IntPtr.Size));
            return fn(arr, IntPtr.Zero, ref bhid, ref riid, out ppv);
        }
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int BindFn(IntPtr self, IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHELLEXECUTEINFO
        {
            public int cbSize; public uint fMask; public IntPtr hwnd;
            public string lpVerb, lpFile, lpParameters, lpDirectory;
            public int nShow; public IntPtr hInstApp, lpIDList; public string lpClass;
            public IntPtr hkeyClass; public uint dwHotKey; public IntPtr hIcon, hProcess;
        }
        private const uint SEE_MASK_INVOKEIDLIST = 0x0000000C, SEE_MASK_FLAG_NO_UI = 0x00000400;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ShellExecuteExW(ref SHELLEXECUTEINFO info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        internal static extern int SHParseDisplayName(string name, IntPtr pbc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
        [DllImport("shell32.dll")] internal static extern int SHCreateShellItemArrayFromIDLists(uint cidl, IntPtr[] rgpidl, out IntPtr ppsiItemArray);
        [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr ppszName);
        [DllImport("shell32.dll")] private static extern IntPtr ILCombine(IntPtr a, IntPtr b);
        [DllImport("shell32.dll")] internal static extern void ILFree(IntPtr pidl);
        [DllImport("shell32.dll")] private static extern uint ILGetSize(IntPtr pidl);
        [DllImport("shell32.dll")] private static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object punk, out IntPtr ppidl);
        [DllImport("shell32.dll")] private static extern int SHCreateItemFromIDList(IntPtr pidl, ref Guid riid, out IntPtr ppv);
    }
}
