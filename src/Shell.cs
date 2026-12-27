using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PicketFence
{
    internal sealed class ShellItem
    {
        /// <summary>A file system path, or "::{CLSID}" for virtual items such as the Recycle Bin.</summary>
        public string Path;
        public string Name;
        public bool IsFolder, IsVirtual;
        public DateTime Modified;
        public long Size;

        public string FileName { get { return IsVirtual ? Name : System.IO.Path.GetFileName(Path); } }
        public string Ext { get { return IsVirtual || IsFolder ? "" : System.IO.Path.GetExtension(Path).ToLowerInvariant(); } }
        public bool IsRecycleBin { get { return Path == Shell.RecycleBin; } }
    }

    internal static class Shell
    {
        public const string RecycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";
        const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        static readonly string[] virtuals =
        {
            "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", RecycleBin, "::{59031A47-3F72-44A7-89C5-5595FE6B30EE}",
            "::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", "::{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}"
        };

        /// <summary>Set by --desktop: use one ordinary folder in place of the real desktop.</summary>
        public static string DesktopOverride;

        public static string UserDesktop
        {
            get { return DesktopOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); }
        }

        public static List<string> DesktopFolders()
        {
            List<string> dirs = new List<string>();
            dirs.Add(UserDesktop);
            if (DesktopOverride == null)
            {
                StringBuilder sb = new StringBuilder(260);
                Native.SHGetSpecialFolderPath(IntPtr.Zero, sb, 0x19, false); // public desktop
                if (sb.Length > 0) dirs.Add(sb.ToString());
            }
            dirs.RemoveAll(delegate(string d) { return string.IsNullOrEmpty(d) || !Directory.Exists(d); });
            return dirs;
        }

        public static bool IsOnDesktop(string path)
        {
            string parent = Path.GetDirectoryName(path);
            foreach (string d in DesktopFolders()) if (SamePath(parent, d)) return true;
            return false;
        }

        public static bool SamePath(string a, string b)
        {
            if (a == null || b == null) return false;
            return string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        static int Flag(string key, string name, int fallback)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key))
                {
                    object v = k == null ? null : k.GetValue(name);
                    return v is int ? (int)v : fallback;
                }
            }
            catch (Exception) { return fallback; }
        }

        public static bool UserHidesDesktopIcons { get { return Flag(Advanced, "HideIcons", 0) == 1; } }

        public static List<ShellItem> Desktop()
        {
            List<ShellItem> list = new List<ShellItem>();
            for (int i = 0; i < virtuals.Length; i++)
            {
                bool isBin = virtuals[i] == RecycleBin;
                if (DesktopOverride != null ? !isBin : Flag(@"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel", virtuals[i].Substring(2), isBin ? 0 : 1) != 0) continue;
                ShellItem v = new ShellItem();
                v.Path = virtuals[i]; v.IsVirtual = true; v.Name = VirtualName(v.Path);
                list.Add(v);
            }
            foreach (string d in DesktopFolders()) list.AddRange(Folder(d, int.MaxValue));
            return list;
        }

        public static List<ShellItem> Folder(string dir, int max)
        {
            List<ShellItem> list = new List<ShellItem>();
            bool showHidden = Flag(Advanced, "Hidden", 2) == 1, showSystem = Flag(Advanced, "ShowSuperHidden", 0) == 1;
            bool hideExt = Flag(Advanced, "HideFileExt", 1) == 1;
            try
            {
                foreach (FileSystemInfo f in new DirectoryInfo(dir).GetFileSystemInfos())
                {
                    if (list.Count >= max) break;
                    try
                    {
                        FileAttributes a = f.Attributes;
                        if (f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                        if ((a & FileAttributes.Hidden) != 0 && (!showHidden || ((a & FileAttributes.System) != 0 && !showSystem))) continue;
                        ShellItem s = new ShellItem();
                        s.Path = f.FullName; s.IsFolder = f is DirectoryInfo; s.Modified = f.LastWriteTime;
                        if (!s.IsFolder) s.Size = ((FileInfo)f).Length;
                        s.Name = f.Name;
                        string e = f.Extension.ToLowerInvariant();
                        if (!s.IsFolder && f.Name.Length > e.Length && (hideExt || e == ".lnk" || e == ".url" || e == ".pif" || e == ".appref-ms"))
                            s.Name = Path.GetFileNameWithoutExtension(f.Name);
                        list.Add(s);
                    }
                    catch (IOException) { /* vanished between listing and reading */ }
                }
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)) throw;
            }
            return list;
        }

        static string VirtualName(string path)
        {
            IntPtr pidl; uint attr;
            if (Native.SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out attr) != 0) return path;
            try
            {
                Native.SHFILEINFO fi = new Native.SHFILEINFO();
                Native.SHGetFileInfo(pidl, 0, ref fi, Marshal.SizeOf(typeof(Native.SHFILEINFO)), 0x208); // PIDL | DISPLAYNAME
                return string.IsNullOrEmpty(fi.display) ? path : fi.display;
            }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }

        public static void Sort(List<ShellItem> items, Fence fence)
        {
            if (fence.Sort == SortMode.Manual && !fence.IsPortal)
            {
                Dictionary<string, int> order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < fence.Items.Count; i++) order[fence.Items[i]] = i;
                items.Sort(delegate(ShellItem a, ShellItem b) { return order[a.Path].CompareTo(order[b.Path]); });
                return;
            }
            int sign = fence.Descending ? -1 : 1;
            items.Sort(delegate(ShellItem a, ShellItem b)
            {
                int ga = a.IsVirtual ? 0 : a.IsFolder ? 1 : 2, gb = b.IsVirtual ? 0 : b.IsFolder ? 1 : 2;
                if (ga != gb) return ga.CompareTo(gb);
                int c = 0;
                if (fence.Sort == SortMode.Type) c = string.Compare(a.Ext, b.Ext, StringComparison.OrdinalIgnoreCase);
                else if (fence.Sort == SortMode.Date) c = b.Modified.CompareTo(a.Modified);
                else if (fence.Sort == SortMode.Size) c = b.Size.CompareTo(a.Size);
                if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                return c * sign;
            });
        }

        // ---- actions -----------------------------------------------------------------------

        public static void Open(string path) { Start(path, null); }

        public static void Start(string path, string args)
        {
            // ShellExecute can block on slow drives and UAC prompts, so keep it off the desktop's thread.
            Thread t = new Thread(delegate()
            {
                try
                {
                    ProcessStartInfo si;
                    if (path.StartsWith("::")) si = new ProcessStartInfo("explorer.exe", path);
                    else
                    {
                        si = new ProcessStartInfo(path);
                        if (args != null) si.Arguments = args;
                        si.WorkingDirectory = Path.GetDirectoryName(path);
                    }
                    si.UseShellExecute = true;
                    using (Process.Start(si)) { }
                }
                catch (Exception ex)
                {
                    System.ComponentModel.Win32Exception w = ex as System.ComponentModel.Win32Exception;
                    if (w != null && w.NativeErrorCode == 1223) return; // user cancelled UAC
                    MessageBox.Show(ex.Message, Path.GetFileName(path), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        const uint FO_MOVE = 1, FO_COPY = 2, FO_DELETE = 3, FO_RENAME = 4;
        const ushort FOF_ALLOWUNDO = 0x40;

        static bool Operate(IntPtr hwnd, uint func, IEnumerable<string> from, string to)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string f in from) sb.Append(f).Append('\0');
            if (sb.Length == 0) return false;
            Native.SHFILEOPSTRUCT op = new Native.SHFILEOPSTRUCT();
            op.hwnd = hwnd; op.func = func; op.flags = FOF_ALLOWUNDO;
            op.from = sb.Append('\0').ToString();
            op.to = to == null ? null : to + "\0\0";
            return Native.SHFileOperation(ref op) == 0;
        }

        public static bool Copy(IntPtr h, IEnumerable<string> files, string dir) { return Operate(h, FO_COPY, files, dir); }
        public static bool Move(IntPtr h, IEnumerable<string> files, string dir) { return Operate(h, FO_MOVE, files, dir); }
        public static bool Recycle(IntPtr h, IEnumerable<string> files) { return Operate(h, FO_DELETE, files, null); }
        public static bool Rename(IntPtr h, string from, string to) { return Operate(h, FO_RENAME, new string[] { from }, to); }

        public static long RecycleCount()
        {
            Native.SHQUERYRBINFO q = new Native.SHQUERYRBINFO();
            q.Size = Marshal.SizeOf(typeof(Native.SHQUERYRBINFO));
            return Native.SHQueryRecycleBin(null, ref q) == 0 ? q.Items : -1;
        }

    }

    /// <summary>Shows Explorer's own right-click menu for a set of items.</summary>
    internal static class ShellMenu
    {
        static IContextMenu2 menu2;
        static IContextMenu3 menu3;
        static readonly Guid SfUiObject = new Guid("3981e225-f559-11d3-8e3a-00c04f6837d5");

        /// <summary>Returns true if the user picked Rename, which the caller must do itself.</summary>
        public static bool Show(IntPtr hwnd, List<ShellItem> items, Point at, bool extended)
        {
            List<IntPtr> pidls = new List<IntPtr>();
            IntPtr menu = IntPtr.Zero, buffer = IntPtr.Zero;
            object obj = null; IShellItemArray array = null;
            try
            {
                foreach (ShellItem i in items)
                {
                    IntPtr p; uint a;
                    if (Native.SHParseDisplayName(i.Path, IntPtr.Zero, out p, 0, out a) == 0) pidls.Add(p);
                }
                if (pidls.Count == 0) return false;
                Native.SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out array);
                array.BindToHandler(IntPtr.Zero, SfUiObject, typeof(IContextMenu).GUID, out obj);
                IContextMenu cm = (IContextMenu)obj;
                menu2 = obj as IContextMenu2; menu3 = obj as IContextMenu3;
                menu = Native.CreatePopupMenu();
                if (cm.QueryContextMenu(menu, 0, 1, 0x7FFF, (uint)(0x10 | (extended ? 0x100 : 0))) < 0) return false; // CANRENAME | EXTENDEDVERBS
                Native.SetForegroundWindow(hwnd);
                int cmd = Native.TrackPopupMenuEx(menu, 0x102, at.X, at.Y, hwnd, IntPtr.Zero); // RETURNCMD | RIGHTBUTTON
                if (cmd <= 0) return false;
                buffer = Marshal.AllocCoTaskMem(512);
                Marshal.WriteInt16(buffer, 0);
                if (cm.GetCommandString(new UIntPtr((uint)(cmd - 1)), 4, IntPtr.Zero, buffer, 255) == 0 &&
                    string.Equals(Marshal.PtrToStringUni(buffer), "rename", StringComparison.OrdinalIgnoreCase)) return true;
                Native.CMINVOKECOMMANDINFO ci = new Native.CMINVOKECOMMANDINFO();
                ci.Size = Marshal.SizeOf(typeof(Native.CMINVOKECOMMANDINFO));
                ci.hwnd = hwnd; ci.verb = new IntPtr(cmd - 1); ci.show = 1;
                cm.InvokeCommand(ref ci);
            }
            catch (COMException ex) { Log.Write("Shell menu failed", ex); }
            catch (IOException ex) { Log.Write("Shell menu failed", ex); }
            finally
            {
                menu2 = null; menu3 = null;
                if (menu != IntPtr.Zero) Native.DestroyMenu(menu);
                if (buffer != IntPtr.Zero) Marshal.FreeCoTaskMem(buffer);
                foreach (IntPtr p in pidls) Marshal.FreeCoTaskMem(p);
                if (obj != null) Marshal.ReleaseComObject(obj);
                if (array != null) Marshal.ReleaseComObject(array);
            }
            return false;
        }

        /// <summary>Owner-drawn and lazily filled submenus (Open with, Send to) need these messages.</summary>
        public static bool Forward(ref Message m)
        {
            if (menu2 == null && menu3 == null) return false;
            if (m.Msg != Native.WM_INITMENUPOPUP && m.Msg != Native.WM_DRAWITEM && m.Msg != Native.WM_MEASUREITEM && m.Msg != Native.WM_MENUCHAR) return false;
            IntPtr r = IntPtr.Zero;
            if (menu3 != null) menu3.HandleMenuMsg2((uint)m.Msg, m.WParam, m.LParam, out r);
            else if (m.Msg == Native.WM_MENUCHAR) return false;
            else menu2.HandleMenuMsg((uint)m.Msg, m.WParam, m.LParam);
            m.Result = m.Msg == Native.WM_MENUCHAR ? r : m.Msg == Native.WM_INITMENUPOPUP ? IntPtr.Zero : new IntPtr(1);
            return true;
        }
    }

    /// <summary>Loads icons and thumbnails on a background thread. Get never blocks.</summary>
    internal sealed class IconCache : IDisposable
    {
        sealed class Job { public string Key, Path; public int Size; }
        readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, bool> pending = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        readonly LinkedList<Job> queue = new LinkedList<Job>();
        readonly Control ui;
        bool stop;
        public event Action<string> Ready;

        public IconCache(Control ui)
        {
            this.ui = ui;
            Thread t = new Thread(Work);
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true; t.Name = "Icons";
            t.Start();
        }

        public bool Idle { get { lock (queue) return pending.Count == 0; } }

        public Bitmap Get(ShellItem item, int size)
        {
            string key = size + "|" + item.Modified.Ticks + "|" + item.Path;
            Bitmap b;
            if (cache.TryGetValue(key, out b)) return b;
            lock (queue)
            {
                if (!pending.ContainsKey(key))
                {
                    pending[key] = true;
                    Job j = new Job(); j.Key = key; j.Path = item.Path; j.Size = size;
                    queue.AddLast(j);
                    Monitor.Pulse(queue);
                }
            }
            return null;
        }

        public void Forget(string path)
        {
            List<string> dead = new List<string>();
            foreach (string k in cache.Keys) if (k.EndsWith("|" + path, StringComparison.OrdinalIgnoreCase)) dead.Add(k);
            foreach (string k in dead) { if (cache[k] != null) cache[k].Dispose(); cache.Remove(k); }
        }

        void Work()
        {
            while (true)
            {
                Job j;
                lock (queue)
                {
                    while (queue.Count == 0 && !stop) Monitor.Wait(queue);
                    if (stop) return;
                    j = queue.First.Value; queue.RemoveFirst();
                }
                Bitmap b = null;
                try { b = Load(j.Path, j.Size); }
                catch (Exception ex) { Log.Write("No icon for an item", ex); }
                try
                {
                    ui.BeginInvoke(new MethodInvoker(delegate
                    {
                        lock (queue) pending.Remove(j.Key);
                        if (cache.Count > 1500) { foreach (Bitmap old in cache.Values) if (old != null) old.Dispose(); cache.Clear(); }
                        cache[j.Key] = b ?? Blank(j.Size);
                        if (Ready != null) Ready(j.Path);
                    }));
                }
                catch (InvalidOperationException) { return; } // shutting down
            }
        }

        static Bitmap Load(string path, int size)
        {
            object o;
            Native.SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out o);
            IntPtr hbm = IntPtr.Zero;
            try
            {
                int hr = ((IShellItemImageFactory)o).GetImage(new Native.SIZE(size, size), 0, out hbm);
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                return FromHBitmap(hbm);
            }
            finally
            {
                if (hbm != IntPtr.Zero) Native.DeleteObject(hbm);
                Marshal.ReleaseComObject(o);
            }
        }

        static Bitmap FromHBitmap(IntPtr hbm)
        {
            Native.BITMAP bm;
            Native.GetObject(hbm, Marshal.SizeOf(typeof(Native.BITMAP)), out bm);
            Native.BITMAPINFOHEADER bi = new Native.BITMAPINFOHEADER();
            bi.Size = Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER));
            bi.Width = bm.Width; bi.Height = -bm.Height; bi.Planes = 1; bi.BitCount = 32;
            int[] px = new int[bm.Width * bm.Height];
            IntPtr dc = Native.GetDC(IntPtr.Zero);
            Native.GetDIBits(dc, hbm, 0, (uint)bm.Height, px, ref bi, 0);
            Native.ReleaseDC(IntPtr.Zero, dc);
            bool alpha = false, straight = false;
            foreach (int p in px)
            {
                int a = (p >> 24) & 255;
                if (a != 0) alpha = true;
                // Handlers disagree on premultiplication; a channel brighter than its alpha gives straight ones away.
                if (((p >> 16) & 255) > a || ((p >> 8) & 255) > a || (p & 255) > a) straight = true;
            }
            if (!alpha) for (int i = 0; i < px.Length; i++) px[i] |= unchecked((int)0xFF000000);
            PixelFormat format = alpha && straight ? PixelFormat.Format32bppArgb : PixelFormat.Format32bppPArgb;
            Bitmap b = new Bitmap(bm.Width, bm.Height, format);
            BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.WriteOnly, format);
            Marshal.Copy(px, 0, d.Scan0, px.Length);
            b.UnlockBits(d);
            return b;
        }

        static Bitmap Blank(int size)
        {
            Bitmap b = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b))
            using (Brush f = new SolidBrush(Color.FromArgb(230, 238, 241, 245)))
            using (Pen p = new Pen(Color.FromArgb(150, 90, 100, 115)))
            {
                Rectangle r = new Rectangle(size / 5, size / 10, size * 3 / 5, size * 4 / 5);
                g.FillRectangle(f, r); g.DrawRectangle(p, r);
            }
            return b;
        }

        public void Dispose() { lock (queue) { stop = true; Monitor.Pulse(queue); } }
    }

    /// <summary>Finds Explorer's desktop windows and toggles its icon view.</summary>
    internal static class DesktopHost
    {
        /// <summary>The top-level window (Progman or a WorkerW) that holds the icon view.</summary>
        public static IntPtr Host()
        {
            IntPtr found = IntPtr.Zero;
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        static IntPtr IconView()
        {
            IntPtr host = Host();
            if (host == IntPtr.Zero) return IntPtr.Zero;
            IntPtr def = Native.FindWindowEx(host, IntPtr.Zero, "SHELLDLL_DefView", null);
            return Native.FindWindowEx(def, IntPtr.Zero, "SysListView32", null);
        }

        public static void ShowIcons(bool show)
        {
            IntPtr lv = IconView();
            if (lv == IntPtr.Zero) return;
            if (show && Shell.UserHidesDesktopIcons) return;
            if (Native.IsWindowVisible(lv) != show) Native.ShowWindow(lv, show ? Native.SW_SHOWNA : Native.SW_HIDE);
        }

        /// <summary>Explorer's own icon positions in screen pixels, keyed by path. Empty if it won't say.</summary>
        public static Dictionary<string, Point> IconPositions()
        {
            Dictionary<string, Point> map = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
            if (Shell.DesktopOverride != null) return map;
            try
            {
                IShellWindows windows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")));
                object loc = 0, root = null, browser, view, folder; int hwnd;
                object desktop = windows.FindWindowSW(ref loc, ref root, 8, out hwnd, 1); // SWC_DESKTOP, SWFO_NEEDDISPATCH
                if (desktop == null) return map;
                ((IOleServiceProvider)desktop).QueryService(new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"), typeof(IShellBrowser).GUID, out browser);
                ((IShellBrowser)browser).QueryActiveShellView(out view);
                IFolderView fv = (IFolderView)view;
                fv.GetFolder(typeof(IShellFolder).GUID, out folder);
                int n;
                fv.ItemCount(2, out n);
                Point origin = SystemInformation.VirtualScreen.Location;
                for (int i = 0; i < n; i++)
                {
                    IntPtr pidl; Native.POINT p; object item; string name;
                    fv.Item(i, out pidl);
                    try
                    {
                        fv.GetItemPosition(pidl, out p);
                        Native.SHCreateItemWithParent(IntPtr.Zero, (IShellFolder)folder, pidl, typeof(IShellItem).GUID, out item);
                        if (((IShellItem)item).GetDisplayName(0x80028000, out name) == 0 && name != null) map[name] = new Point(p.X + origin.X, p.Y + origin.Y);
                    }
                    finally { Marshal.FreeCoTaskMem(pidl); }
                }
            }
            catch (Exception ex) { Log.Write("Could not read Explorer's icon positions", ex); }
            return map;
        }

        /// <summary>Opens Explorer's own right-click menu for the empty desktop.</summary>
        public static void BackgroundMenu(Point at)
        {
            IntPtr host = Host(), view = Native.FindWindowEx(host, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (view == IntPtr.Zero) return;
            Native.SetForegroundWindow(host);
            Native.PostMessage(view, 0x7B, view, new IntPtr((at.Y << 16) | (at.X & 0xFFFF))); // WM_CONTEXTMENU
        }

        /// <summary>True when the point is bare desktop, not an icon, fence or window.</summary>
        public static bool IsBareDesktop(Point p)
        {
            IntPtr h = Native.WindowFromPoint(new Native.POINT(p.X, p.Y));
            string c = Native.ClassName(h);
            if (c == "Progman" || c == "WorkerW" || c == "SHELLDLL_DefView") return true;
            if (c != "SysListView32" || Native.ClassName(Native.GetParent(h)) != "SHELLDLL_DefView") return false;
            IntPtr selected;
            Native.SendMessageTimeout(h, 0x1032, IntPtr.Zero, IntPtr.Zero, 2, 200, out selected); // LVM_GETSELECTEDCOUNT
            return selected == IntPtr.Zero;
        }
    }
}
