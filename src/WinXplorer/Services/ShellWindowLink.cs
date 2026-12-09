using System;
using System.IO;
using System.Runtime.InteropServices;

namespace WinXplorer.Services
{
    /// <summary>
    /// Makes a WinXplorer window known to Windows the way Explorer's windows are (the "ShellWindows" list). Programs that
    /// show a file in its folder – a browser's "Show in folder", "Open file location"… – call SHOpenFolderAndSelectItems:
    /// Windows opens the folder (in WinXplorer when it is the default), then looks for the window showing that folder in this
    /// list and asks its view to select the file. Without being in the list the folder opened but nothing was selected.
    /// </summary>
    public sealed class ShellWindowLink : IDisposable
    {
        private readonly IShellWindows _windows;
        // Windows compares the folder's id list byte for byte, and the same folder has more than one form (one made from
        // the path through "This PC", one through the user's folder with its times in it) – so the window is in the list
        // once for each form, and a program finds it whichever form it uses.
        private readonly (Browser browser, int cookie)[] _entries;
        private string _path;
        internal byte[] Folder;

        /// <summary>A file Windows asks to select (full path).</summary>
        public event Action<string> SelectRequested;

        private readonly IntPtr _hwnd;
        private readonly int[] _pending;

        private ShellWindowLink(IShellWindows windows, IntPtr hwnd)
        {
            _windows = windows;
            _hwnd = hwnd;
            _entries = new (Browser, int)[2];
            _pending = new int[2];
        }

        public static ShellWindowLink Create(IntPtr hwnd)
        {
            try
            {
                var t = Type.GetTypeFromCLSID(CLSID_ShellWindows);
                if (t == null || Activator.CreateInstance(t) is not IShellWindows w) return null;
                return new ShellWindowLink(w, hwnd);
            }
            catch { return null; }
        }

        /// <summary>The folder the window shows now.</summary>
        public void Update(string path)
        {
            if (string.IsNullOrEmpty(path) || string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)) return;
            var forms = Forms(path);
            if (forms.Length == 0) return;
            _path = path;
            Folder = forms[0];
            for (int i = 0; i < _entries.Length; i++)
            {
                var v = PidlVariant(forms[Math.Min(i, forms.Length - 1)]);
                try
                {
                    if (_entries[i].browser == null)
                    {
                        // the way Windows' own browsers announce themselves: pending, then the window, then where it is
                        var empty = Marshal.AllocHGlobal(24);
                        for (int k = 0; k < 24; k += 8) Marshal.WriteInt64(empty, k, 0);
                        try { _windows.RegisterPending(GetCurrentThreadId(), v, empty, SWC_BROWSER, out _pending[i]); }
                        catch { }
                        finally { Marshal.FreeHGlobal(empty); }
                        var br = new Browser(this, _hwnd);
                        _windows.Register(br, _hwnd.ToInt32(), SWC_BROWSER, out var cookie);
                        _entries[i] = (br, cookie);
                    }
                    _windows.OnNavigate(_entries[i].cookie, v);
                }
                catch { }
                finally { VariantClear(v); Marshal.FreeHGlobal(v); }
            }
        }

        public void Activated()
        {
            foreach (var e in _entries) if (e.browser != null) try { _windows.OnActivated(e.cookie, true); } catch { }
        }

        public void Dispose()
        {
            foreach (var e in _entries) if (e.browser != null) try { _windows.Revoke(e.cookie); } catch { }
            foreach (var c in _pending) if (c != 0) try { _windows.Revoke(c); } catch { }
            try { Marshal.ReleaseComObject(_windows); } catch { }
        }

        /// <summary>The id list forms of a folder (parsed and made from the path).</summary>
        private static byte[][] Forms(string path)
        {
            var list = new System.Collections.Generic.List<byte[]>();
            void Add(IntPtr pidl)
            {
                if (pidl == IntPtr.Zero) return;
                try
                {
                    var b = new byte[ILGetSize(pidl)];
                    Marshal.Copy(pidl, b, 0, b.Length);
                    if (!list.Exists(x => x.AsSpan().SequenceEqual(b))) list.Add(b);
                }
                finally { ILFree(pidl); }
            }
            if (ShellDevices.Is(path)) Add(ShellDevices.Pidl(path));
            else
            {
                var p = path == FileSystem.ThisPC ? ShellDevices.ThisPcId : path.Length > 3 ? path.TrimEnd('\\') : path;
                Add(SHParseDisplayName(p, IntPtr.Zero, out var pp, 0, out _) == 0 ? pp : IntPtr.Zero);
                if (!p.StartsWith("::", StringComparison.Ordinal)) Add(ILCreateFromPathW(p));
            }
            return list.ToArray();
        }

        private static IntPtr PidlVariant(byte[] bytes)
        {
            var sa = SafeArrayCreateVector(17 /* VT_UI1 */, 0, (uint)bytes.Length);
            SafeArrayAccessData(sa, out var data);
            Marshal.Copy(bytes, 0, data, bytes.Length);
            SafeArrayUnaccessData(sa);
            var v = Marshal.AllocHGlobal(24);
            for (int i = 0; i < 24; i += 8) Marshal.WriteInt64(v, i, 0);
            Marshal.WriteInt16(v, 0, 0x2000 | 17);   // VT_ARRAY | VT_UI1
            Marshal.WriteIntPtr(v, 8, sa);
            return v;
        }

        /// <summary>The item Windows means: the folder's id list plus the child's.</summary>
        private void Select(IntPtr child)
        {
            var folder = Folder;
            if (folder == null || child == IntPtr.Zero) return;
            var f = Marshal.AllocCoTaskMem(folder.Length);
            Marshal.Copy(folder, 0, f, folder.Length);
            try
            {
                var full = ILCombine(f, child);
                if (full == IntPtr.Zero) return;
                try
                {
                    if (SHGetNameFromIDList(full, 0x80058000 /* FILESYSPATH */, out var s) != 0 || s == IntPtr.Zero)
                        if (SHGetNameFromIDList(full, 0x80028000 /* DESKTOPABSOLUTEPARSING */, out s) != 0 || s == IntPtr.Zero) return;
                    var path = Marshal.PtrToStringUni(s);
                    Marshal.FreeCoTaskMem(s);
                    if (!string.IsNullOrEmpty(path)) SelectRequested?.Invoke(path);
                }
                finally { ILFree(full); }
            }
            finally { Marshal.FreeCoTaskMem(f); }
        }

        // ---------------- what Windows talks to ----------------
        /// <summary>
        /// The window's stand-in: the browser (IServiceProvider → IShellBrowser) and its view (IShellView). Windows only
        /// uses SelectItem; the rest answer "not supported".
        /// </summary>
        [ComVisible(true), ClassInterface(ClassInterfaceType.AutoDispatch)]
        public sealed class Browser : IWebBrowserApp, IServiceProvider, IShellBrowser, IShellView
        {
            private readonly ShellWindowLink _owner;
            private readonly IntPtr _hwnd;
            internal Browser(ShellWindowLink owner, IntPtr hwnd) { _owner = owner; _hwnd = hwnd; }

            // a little of what scripts read from Explorer windows (Shell.Application.Windows())
            public string LocationName => _owner._path == null ? "" : Path.GetFileName(_owner._path.TrimEnd('\\')) is { Length: > 0 } n ? n : _owner._path;
            public string LocationURL => _owner._path == null || ShellDevices.Is(_owner._path) ? "" : new Uri(_owner._path).AbsoluteUri;
            public long HWND => _hwnd.ToInt64();
            public string FullName => Environment.ProcessPath ?? "";
            public string Name => "WinXplorer";
            public bool Visible => true;

            // IWebBrowserApp (what Windows asks for first): only the window and where it is mean anything here
            int IWebBrowserApp.GetTypeInfoCount(out uint n) { n = 0; return 0; }
            int IWebBrowserApp.GetTypeInfo(uint i, uint l, out IntPtr t) { t = IntPtr.Zero; return E_NOTIMPL; }
            int IWebBrowserApp.GetIDsOfNames(ref Guid r, IntPtr names, uint c, uint l, IntPtr ids) => E_NOTIMPL;
            int IWebBrowserApp.Invoke(int id, ref Guid r, uint l, ushort f, IntPtr p, IntPtr res, IntPtr ex, IntPtr arg) => E_NOTIMPL;
            int IWebBrowserApp.GoBack() => E_NOTIMPL;
            int IWebBrowserApp.GoForward() => E_NOTIMPL;
            int IWebBrowserApp.GoHome() => E_NOTIMPL;
            int IWebBrowserApp.GoSearch() => E_NOTIMPL;
            int IWebBrowserApp.Navigate(IntPtr url, IntPtr a, IntPtr b, IntPtr c, IntPtr d) => E_NOTIMPL;
            int IWebBrowserApp.Refresh() => 0;
            int IWebBrowserApp.Refresh2(IntPtr level) => 0;
            int IWebBrowserApp.Stop() => 0;
            int IWebBrowserApp.get_Application(out IntPtr d) { d = Marshal.GetIDispatchForObject(this); return 0; }
            int IWebBrowserApp.get_Parent(out IntPtr d) { d = IntPtr.Zero; return E_NOTIMPL; }
            int IWebBrowserApp.get_Container(out IntPtr d) { d = IntPtr.Zero; return E_NOTIMPL; }
            int IWebBrowserApp.get_Document(out IntPtr d) { d = Marshal.GetIDispatchForObject(this); return 0; }
            int IWebBrowserApp.get_TopLevelContainer(out short b) { b = -1; return 0; }
            int IWebBrowserApp.get_Type(out IntPtr t) { t = IntPtr.Zero; return E_NOTIMPL; }
            int IWebBrowserApp.get_Left(out int v) { v = 0; return 0; }
            int IWebBrowserApp.put_Left(int v) => 0;
            int IWebBrowserApp.get_Top(out int v) { v = 0; return 0; }
            int IWebBrowserApp.put_Top(int v) => 0;
            int IWebBrowserApp.get_Width(out int v) { v = 0; return 0; }
            int IWebBrowserApp.put_Width(int v) => 0;
            int IWebBrowserApp.get_Height(out int v) { v = 0; return 0; }
            int IWebBrowserApp.put_Height(int v) => 0;
            int IWebBrowserApp.get_LocationName(out IntPtr s) { s = Marshal.StringToBSTR(LocationName); return 0; }
            int IWebBrowserApp.get_LocationURL(out IntPtr s) { s = Marshal.StringToBSTR(LocationURL); return 0; }
            int IWebBrowserApp.get_Busy(out short b) { b = 0; return 0; }
            int IWebBrowserApp.Quit() => E_NOTIMPL;
            int IWebBrowserApp.ClientToWindow(ref int w, ref int h) => 0;
            int IWebBrowserApp.PutProperty(IntPtr name, Variant16 v) => E_NOTIMPL;
            int IWebBrowserApp.GetProperty(IntPtr name, IntPtr v) => E_NOTIMPL;
            int IWebBrowserApp.get_Name(out IntPtr s) { s = Marshal.StringToBSTR(Name); return 0; }
            int IWebBrowserApp.get_HWND(out IntPtr h) { h = _hwnd; return 0; }
            int IWebBrowserApp.get_FullName(out IntPtr s) { s = Marshal.StringToBSTR(FullName); return 0; }
            int IWebBrowserApp.get_Path(out IntPtr s) { s = Marshal.StringToBSTR(AppContext.BaseDirectory); return 0; }
            int IWebBrowserApp.get_Visible(out short b) { b = -1; return 0; }
            int IWebBrowserApp.put_Visible(short b) => 0;
            int IWebBrowserApp.get_StatusBar(out short b) { b = 0; return 0; }
            int IWebBrowserApp.put_StatusBar(short b) => 0;
            int IWebBrowserApp.get_StatusText(out IntPtr s) { s = IntPtr.Zero; return E_NOTIMPL; }
            int IWebBrowserApp.put_StatusText(IntPtr s) => E_NOTIMPL;
            int IWebBrowserApp.get_ToolBar(out int v) { v = 0; return 0; }
            int IWebBrowserApp.put_ToolBar(int v) => 0;
            int IWebBrowserApp.get_MenuBar(out short b) { b = 0; return 0; }
            int IWebBrowserApp.put_MenuBar(short b) => 0;
            int IWebBrowserApp.get_FullScreen(out short b) { b = 0; return 0; }
            int IWebBrowserApp.put_FullScreen(short b) => 0;

            int IServiceProvider.QueryService(ref Guid service, ref Guid riid, out IntPtr ppv)
            {
                ppv = IntPtr.Zero;
                var unk = Marshal.GetIUnknownForObject(this);
                try { return Marshal.QueryInterface(unk, ref riid, out ppv); }
                finally { Marshal.Release(unk); }
            }

            // IShellBrowser
            int IShellBrowser.GetWindow(out IntPtr hwnd) { hwnd = _hwnd; return 0; }
            int IShellBrowser.ContextSensitiveHelp(bool enter) => E_NOTIMPL;
            int IShellBrowser.InsertMenusSB(IntPtr h, IntPtr w) => E_NOTIMPL;
            int IShellBrowser.SetMenuSB(IntPtr h, IntPtr o, IntPtr w) => E_NOTIMPL;
            int IShellBrowser.RemoveMenusSB(IntPtr h) => E_NOTIMPL;
            int IShellBrowser.SetStatusTextSB(string s) => E_NOTIMPL;
            int IShellBrowser.EnableModelessSB(bool e) => E_NOTIMPL;
            int IShellBrowser.TranslateAcceleratorSB(IntPtr m, ushort id) => E_NOTIMPL;
            int IShellBrowser.BrowseObject(IntPtr pidl, uint flags) => E_NOTIMPL;
            int IShellBrowser.GetViewStateStream(uint mode, out IntPtr stm) { stm = IntPtr.Zero; return E_NOTIMPL; }
            int IShellBrowser.GetControlWindow(uint id, out IntPtr hwnd) { hwnd = IntPtr.Zero; return E_NOTIMPL; }
            int IShellBrowser.SendControlMsg(uint id, uint msg, IntPtr w, IntPtr l, out IntPtr ret) { ret = IntPtr.Zero; return E_NOTIMPL; }
            int IShellBrowser.QueryActiveShellView(out IShellView view) { view = this; return 0; }
            int IShellBrowser.OnViewWindowActive(IShellView view) => 0;
            int IShellBrowser.SetToolbarItems(IntPtr buttons, uint n, uint flags) => E_NOTIMPL;

            // IShellView
            int IShellView.GetWindow(out IntPtr hwnd) { hwnd = _hwnd; return 0; }
            int IShellView.ContextSensitiveHelp(bool enter) => E_NOTIMPL;
            int IShellView.TranslateAccelerator(IntPtr msg) => 1;
            int IShellView.EnableModeless(bool e) => E_NOTIMPL;
            int IShellView.UIActivate(uint state) => 0;
            int IShellView.Refresh() => 0;
            int IShellView.CreateViewWindow(IntPtr prev, IntPtr fs, IShellBrowser sb, IntPtr rect, out IntPtr hwnd) { hwnd = IntPtr.Zero; return E_NOTIMPL; }
            int IShellView.DestroyViewWindow() => E_NOTIMPL;
            int IShellView.GetCurrentInfo(IntPtr fs) => E_NOTIMPL;
            int IShellView.AddPropertySheetPages(uint r, IntPtr f, IntPtr l) => E_NOTIMPL;
            int IShellView.SaveViewState() => 0;
            int IShellView.SelectItem(IntPtr pidlItem, uint flags)
            {
                if ((flags & SVSI_SELECT) != 0 || (flags & SVSI_FOCUSED) != 0 || flags == 0) _owner.Select(pidlItem);
                return 0;
            }
            int IShellView.GetItemObject(uint item, ref Guid riid, out IntPtr ppv) { ppv = IntPtr.Zero; return E_NOTIMPL; }
        }

        // ---------------- interop ----------------
        private const int SWC_BROWSER = 1, E_NOTIMPL = unchecked((int)0x80004001), E_NOINTERFACE = unchecked((int)0x80004002);
        private const uint SVSI_SELECT = 0x1, SVSI_FOCUSED = 0x10;
        private static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
        private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
        private static readonly Guid SID_SShellBrowser = new("000214E2-0000-0000-C000-000000000046");

        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IShellWindows
        {
            int Count { get; }
            [return: MarshalAs(UnmanagedType.IDispatch)] object Item([MarshalAs(UnmanagedType.Struct)] object index);
            [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
            void Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass, out int cookie);
            void RegisterPending(int threadId, IntPtr loc, IntPtr locRoot, int swClass, out int cookie);
            void Revoke(int cookie);
            void OnNavigate(int cookie, IntPtr loc);
            void OnActivated(int cookie, [MarshalAs(UnmanagedType.VariantBool)] bool active);
            [return: MarshalAs(UnmanagedType.IDispatch)] object FindWindowSW(IntPtr loc, IntPtr locRoot, int swClass, out int hwnd, int options);
            void OnCreated(int cookie, [MarshalAs(UnmanagedType.IUnknown)] object punk);
            void ProcessAttachDetach([MarshalAs(UnmanagedType.VariantBool)] bool attach);
        }

        /// <summary>A VARIANT passed by value (16 bytes on x86, 24 on x64 – only its size matters here).</summary>
        [StructLayout(LayoutKind.Sequential)] public struct Variant16 { public long a, b, c; }

        [ComImport, Guid("0002DF05-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IWebBrowserApp
        {
            [PreserveSig] int GetTypeInfoCount(out uint n);
            [PreserveSig] int GetTypeInfo(uint i, uint lcid, out IntPtr info);
            [PreserveSig] int GetIDsOfNames(ref Guid riid, IntPtr names, uint count, uint lcid, IntPtr ids);
            [PreserveSig] int Invoke(int id, ref Guid riid, uint lcid, ushort flags, IntPtr pars, IntPtr result, IntPtr excep, IntPtr argErr);
            [PreserveSig] int GoBack();
            [PreserveSig] int GoForward();
            [PreserveSig] int GoHome();
            [PreserveSig] int GoSearch();
            [PreserveSig] int Navigate(IntPtr url, IntPtr flags, IntPtr target, IntPtr post, IntPtr headers);
            [PreserveSig] int Refresh();
            [PreserveSig] int Refresh2(IntPtr level);
            [PreserveSig] int Stop();
            [PreserveSig] int get_Application(out IntPtr d);
            [PreserveSig] int get_Parent(out IntPtr d);
            [PreserveSig] int get_Container(out IntPtr d);
            [PreserveSig] int get_Document(out IntPtr d);
            [PreserveSig] int get_TopLevelContainer(out short b);
            [PreserveSig] int get_Type(out IntPtr t);
            [PreserveSig] int get_Left(out int v);
            [PreserveSig] int put_Left(int v);
            [PreserveSig] int get_Top(out int v);
            [PreserveSig] int put_Top(int v);
            [PreserveSig] int get_Width(out int v);
            [PreserveSig] int put_Width(int v);
            [PreserveSig] int get_Height(out int v);
            [PreserveSig] int put_Height(int v);
            [PreserveSig] int get_LocationName(out IntPtr s);
            [PreserveSig] int get_LocationURL(out IntPtr s);
            [PreserveSig] int get_Busy(out short b);
            [PreserveSig] int Quit();
            [PreserveSig] int ClientToWindow(ref int w, ref int h);
            [PreserveSig] int PutProperty(IntPtr name, Variant16 v);
            [PreserveSig] int GetProperty(IntPtr name, IntPtr v);
            [PreserveSig] int get_Name(out IntPtr s);
            [PreserveSig] int get_HWND(out IntPtr h);
            [PreserveSig] int get_FullName(out IntPtr s);
            [PreserveSig] int get_Path(out IntPtr s);
            [PreserveSig] int get_Visible(out short b);
            [PreserveSig] int put_Visible(short b);
            [PreserveSig] int get_StatusBar(out short b);
            [PreserveSig] int put_StatusBar(short b);
            [PreserveSig] int get_StatusText(out IntPtr s);
            [PreserveSig] int put_StatusText(IntPtr s);
            [PreserveSig] int get_ToolBar(out int v);
            [PreserveSig] int put_ToolBar(int v);
            [PreserveSig] int get_MenuBar(out short b);
            [PreserveSig] int put_MenuBar(short b);
            [PreserveSig] int get_FullScreen(out short b);
            [PreserveSig] int put_FullScreen(short b);
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IServiceProvider
        {
            [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr ppv);
        }

        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellBrowser
        {
            [PreserveSig] int GetWindow(out IntPtr hwnd);
            [PreserveSig] int ContextSensitiveHelp(bool enter);
            [PreserveSig] int InsertMenusSB(IntPtr hmenuShared, IntPtr menuWidths);
            [PreserveSig] int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
            [PreserveSig] int RemoveMenusSB(IntPtr hmenuShared);
            [PreserveSig] int SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string text);
            [PreserveSig] int EnableModelessSB(bool enable);
            [PreserveSig] int TranslateAcceleratorSB(IntPtr msg, ushort id);
            [PreserveSig] int BrowseObject(IntPtr pidl, uint flags);
            [PreserveSig] int GetViewStateStream(uint mode, out IntPtr stream);
            [PreserveSig] int GetControlWindow(uint id, out IntPtr hwnd);
            [PreserveSig] int SendControlMsg(uint id, uint msg, IntPtr wParam, IntPtr lParam, out IntPtr ret);
            [PreserveSig] int QueryActiveShellView(out IShellView view);
            [PreserveSig] int OnViewWindowActive(IShellView view);
            [PreserveSig] int SetToolbarItems(IntPtr buttons, uint count, uint flags);
        }

        [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellView
        {
            [PreserveSig] int GetWindow(out IntPtr hwnd);
            [PreserveSig] int ContextSensitiveHelp(bool enter);
            [PreserveSig] int TranslateAccelerator(IntPtr msg);
            [PreserveSig] int EnableModeless(bool enable);
            [PreserveSig] int UIActivate(uint state);
            [PreserveSig] int Refresh();
            [PreserveSig] int CreateViewWindow(IntPtr previous, IntPtr folderSettings, IShellBrowser browser, IntPtr rect, out IntPtr hwnd);
            [PreserveSig] int DestroyViewWindow();
            [PreserveSig] int GetCurrentInfo(IntPtr folderSettings);
            [PreserveSig] int AddPropertySheetPages(uint reserved, IntPtr addPage, IntPtr lParam);
            [PreserveSig] int SaveViewState();
            [PreserveSig] int SelectItem(IntPtr pidlItem, uint flags);
            [PreserveSig] int GetItemObject(uint item, ref Guid riid, out IntPtr ppv);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr pbc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
        [DllImport("shell32.dll")] private static extern uint ILGetSize(IntPtr pidl);
        [DllImport("kernel32.dll")] private static extern int GetCurrentThreadId();
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr ILCreateFromPathW(string path);
        [DllImport("oleaut32.dll")] private static extern IntPtr SafeArrayCreateVector(ushort vt, int lowerBound, uint count);
        [DllImport("oleaut32.dll")] private static extern int SafeArrayAccessData(IntPtr sa, out IntPtr data);
        [DllImport("oleaut32.dll")] private static extern int SafeArrayUnaccessData(IntPtr sa);
        [DllImport("oleaut32.dll")] private static extern int VariantClear(IntPtr v);
        [DllImport("shell32.dll")] private static extern void ILFree(IntPtr pidl);
        [DllImport("shell32.dll")] private static extern IntPtr ILCombine(IntPtr a, IntPtr b);
        [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr name);
    }
}
