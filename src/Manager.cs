using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PicketFence
{
    /// <summary>Owns the fences, keeps them in step with the desktop, and runs the tray icon.</summary>
    internal sealed class Manager : ApplicationContext
    {
        public Config Config;
        public readonly Store Store;
        public readonly float Dpi;
        public readonly Wallpaper Wallpaper = new Wallpaper();
        public readonly IconCache Icons;
        public IntPtr Host;
        public bool Peeking, MenuOpen;
        /// <summary>The shortcut that was actually available, or null.</summary>
        public string HotkeyName;
        public List<ShellItem> DragItems; public FenceWindow DragSource;

        readonly bool demo, updates;
        readonly Dictionary<string, FenceWindow> windows = new Dictionary<string, FenceWindow>();
        readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        readonly Timer syncTimer = new Timer(), saveTimer = new Timer(), pulse = new Timer();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly Control ui = new Control();
        readonly Sink sink;
        SettingsForm settings;
        readonly History history = new History();
        SearchBox search;
        Version newVersion;
        bool checking;
        bool hidden, exiting, peekSettling;
        long recycled = -1;
        string screens;

        public Manager(Store store, bool demo, bool autostart, bool updates)
        {
            Store = store; this.demo = demo; this.updates = updates;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Dpi = g.DpiX / 96f;
            ui.CreateControl();
            IntPtr force = ui.Handle;
            Icons = new IconCache(ui);
            Icons.Ready += delegate(string path) { foreach (FenceWindow w in windows.Values) if (w.Contains(path)) w.RequestRender(); };
            Config = store.Load();
            screens = ScreenKey();
            Config.Inbox.Bounds = SystemInformation.VirtualScreen;
            if (autostart) SettingsForm.PrepareAutostart(store.IsNew || Config.Upgraded);
            if (Config.Upgraded) SaveSoon();
            sink = new Sink(this);

            syncTimer.Interval = 250; syncTimer.Tick += delegate { syncTimer.Stop(); Sync(); };
            saveTimer.Interval = 800; saveTimer.Tick += delegate { SaveNow(); };
            pulse.Interval = 1500; pulse.Tick += delegate { Pulse(); };

            Wallpaper.Refresh();
            Host = DesktopHost.Host();
            Rebuild();
            Watch();
            ApplySettings();
            BuildTray();
            pulse.Start();
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            if (store.IsNew && !demo) ui.BeginInvoke(new MethodInvoker(Welcome));
        }

        // ---- windows -----------------------------------------------------------------------

        void Rebuild()
        {
            foreach (FenceWindow w in windows.Values) w.Dispose();
            windows.Clear();
            // The open desktop comes first: it owns the fences, which keeps them above it.
            if (Config.HideNativeIcons) AddWindow(Config.Inbox);
            foreach (Fence f in Config.Fences) if (!f.Inbox) AddWindow(f);
            Sync();
        }

        FenceWindow AddWindow(Fence f)
        {
            FenceWindow w = new FenceWindow(this, f);
            windows[f.Id] = w;
            if (f.Showing && (!hidden || f.KeepVisible)) { w.Show(); w.Attach(); w.Render(); }
            return w;
        }

        public ICollection<FenceWindow> Windows { get { return windows.Values; } }

        // ---- tabs --------------------------------------------------------------------------

        public FenceWindow WindowOf(Fence f) { return windows[f.Id]; }

        /// <summary>Brings a tab to the front of its stack.</summary>
        public FenceWindow ShowTab(Fence f, bool focus)
        {
            FenceWindow w = windows[f.Id];
            if (f.Showing) return w;
            Config.ShareTabs();
            FenceWindow from = null;
            foreach (Fence o in Config.Tabs(f)) if (o.Front) from = windows[o.Id];
            Config.ShowTab(f);
            // Show the new one before hiding the old, or Windows would hand the focus to some other program.
            w.ShowNow(from);
            if (focus) w.Activate();
            Arrange(); SaveSoon();
            return w;
        }

        /// <summary>Makes what is on screen match which tabs are at the front.</summary>
        void Arrange()
        {
            Config.ShareTabs();
            foreach (FenceWindow w in windows.Values) if (!w.Loose && w.Model.Showing && !w.Visible && (!hidden || w.Model.KeepVisible)) w.ShowNow(null);
            foreach (FenceWindow w in windows.Values) if (!w.Loose && !w.Model.Showing) w.HideNow(); else if (!w.Loose) w.ModelChanged();
        }

        FenceWindow StackTarget(FenceWindow me)
        {
            foreach (FenceWindow w in windows.Values) if (w != me && w.TitleContains(Cursor.Position)) return w;
            return null;
        }

        public void HintStack(FenceWindow me)
        {
            FenceWindow t = me == null ? null : StackTarget(me);
            foreach (FenceWindow w in windows.Values) w.HintStack(w == me && t != null ? t.Model.Title : null, w == t && t != null);
        }

        /// <summary>A fence was let go after a drag: either it stays there, or it joins the fence whose title it is on.</summary>
        public void Dropped(FenceWindow w, Rectangle? before)
        {
            FenceWindow t = StackTarget(w);
            HintStack(null);
            if (before != null)
            {
                Rectangle now = w.Model.Bounds;
                w.Model.Bounds = before.Value;
                Checkpoint(t == null ? "move fence" : "stack fences");
                w.Model.Bounds = now;
            }
            if (t != null) { Config.Stack(w.Model, t.Model); w.Activate(); Arrange(); }
            else w.Model.Remember(screens);
            SaveSoon();
        }

        /// <summary>Pulls a tab out into a fence of its own.</summary>
        public FenceWindow TearOff(Fence f, Point? cursor)
        {
            Checkpoint("separate tab");
            FenceWindow w = windows[f.Id];
            Config.ShareTabs();
            Config.Unstack(f);
            f.RolledUp = false;
            if (cursor != null) w.FollowTear(cursor.Value);
            else
            {
                List<Rectangle> taken = new List<Rectangle>();
                foreach (Fence o in Config.Fences) if (!o.Inbox && o != f && o.Showing) taken.Add(windows[o.Id].VisibleBounds);
                f.Bounds = Geometry.FindSpace(f.Bounds.Size, taken, Screen.FromRectangle(f.Bounds).WorkingArea, S(12));
            }
            f.Remember(screens);
            Arrange(); SaveSoon();
            return w;
        }

        void AddTab(FenceWindow w, bool note, string folder)
        {
            Checkpoint("add tab");
            Fence m = w.Model, f = Create(note ? "Note" : folder == null ? "New tab" : FolderTitle(folder), m.Bounds);
            f.Color = m.Color; f.Opacity = m.Opacity; f.IconSize = m.IconSize; f.Pickets = m.Pickets;
            f.Folder = folder; if (note) f.Note = "";
            m.RolledUp = false;
            Config.Fences.Add(f);
            Config.Stack(f, m);
            FenceWindow n = AddWindow(f);
            n.Activate();
            Arrange(); SaveSoon();
            if (folder != null) Watch();
            Sync();
            if (note) n.EditNote(null, null); else if (folder == null) n.RenameTitle();
        }

        ToolStripMenuItem TabMenu(FenceWindow w)
        {
            Fence f = w.Model;
            ToolStripMenuItem m = Item("Tabs", null);
            m.DropDownItems.Add(Item("New fence tab", delegate { AddTab(w, false, null); }));
            m.DropDownItems.Add(Item("New note tab", delegate { AddTab(w, true, null); }));
            m.DropDownItems.Add(Item("New folder tab…", delegate { string d = PickFolder(); if (d != null) AddTab(w, false, d); }));
            m.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem join = Item("Stack with", null);
            foreach (Fence o in Config.Fences)
            {
                if (o.Inbox || o == f || !o.Showing) continue;
                Fence onto = o;
                List<string> names = new List<string>();
                foreach (Fence t in Config.Tabs(o)) names.Add(t.Title.Replace("&", "&&"));
                join.DropDownItems.Add(Item(string.Join(", ", names.ToArray()), delegate { Checkpoint("stack fences"); Config.Stack(f, onto); w.Activate(); Arrange(); SaveSoon(); }));
            }
            join.Enabled = join.DropDownItems.Count > 0;
            m.DropDownItems.Add(join);
            ToolStripMenuItem split = Item("Separate this tab", delegate { TearOff(f, null).Activate(); });
            split.Enabled = f.Group != null;
            m.DropDownItems.Add(split);
            return m;
        }

        // ---- undo --------------------------------------------------------------------------

        /// <summary>Call just before changing the layout, with what the change is ("move fence").</summary>
        public void Checkpoint(string what) { history.Record(Config, what); }

        /// <summary>Deferred, because undoing replaces the very window whose key press asked for it.</summary>
        public void UndoSoon(bool redo) { ui.BeginInvoke(new MethodInvoker(delegate { Undo(redo); })); }

        void Undo(bool redo)
        {
            if (DragItems != null || !(redo ? history.Redo(Config) : history.Undo(Config))) return;
            EndPeek();
            FitToScreens(); Rebuild(); Watch(); SaveSoon();
            FenceWindow l = LooseWindow;
            if (l != null && l.Visible) l.Activate(); // so Ctrl+Z can be pressed again
        }

        public void ShowSearch(string text)
        {
            if (search != null && !search.IsDisposed) { search.Activate(); return; }
            if (hidden) SetHidden(false);
            search = new SearchBox(this, text);
            search.Show();
        }

        // ---- updates -----------------------------------------------------------------------

        /// <summary>Asks GitHub for the latest version. Quiet unless there is news, or the user asked.</summary>
        public void CheckUpdates(Action<string> report)
        {
            if (checking) return;
            checking = true;
            Config.LastUpdateCheck = DateTime.UtcNow; SaveSoon();
            Updates.Check(ui, delegate(Version v)
            {
                checking = false;
                if (exiting) return;
                bool newer = ReleaseInfo.IsNewer(v, Updates.Current);
                bool news = newer && !v.Equals(newVersion);
                if (newer) newVersion = v;
                if (report != null) report(v == null ? "Couldn't reach GitHub." : newer ? "Version " + v + " is available." : "You're up to date.");
                else if (news)
                {
                    Log.Write("Version " + v + " is available", null);
                    tray.ShowBalloonTip(10000, "PicketFence " + v + " is available", "Click to open the download page.", ToolTipIcon.Info);
                }
            });
        }

        FenceWindow LooseWindow { get { FenceWindow w; return windows.TryGetValue(Config.Inbox.Id, out w) ? w : null; } }

        public IntPtr OwnerFor(FenceWindow w)
        {
            FenceWindow l = LooseWindow;
            return w.Loose || l == null || !l.IsHandleCreated ? Host : l.Handle;
        }

        public IList<Rectangle> OtherBounds(FenceWindow me)
        {
            List<Rectangle> l = new List<Rectangle>();
            foreach (FenceWindow w in windows.Values) if (w != me && !w.Loose && w.Visible) l.Add(w.VisibleBounds);
            return l;
        }

        public IList<Rectangle> WorkAreas()
        {
            List<Rectangle> l = new List<Rectangle>();
            foreach (Screen s in Screen.AllScreens) if (s.Primary) l.Insert(0, s.WorkingArea); else l.Add(s.WorkingArea);
            return l;
        }

        static string ScreenKey()
        {
            List<string> l = new List<string>();
            foreach (Screen s in Screen.AllScreens) l.Add(s.Bounds.X + "," + s.Bounds.Y + "," + s.Bounds.Width + "x" + s.Bounds.Height);
            l.Sort(StringComparer.Ordinal);
            return string.Join(";", l.ToArray());
        }

        void OnDisplayChanged(object sender, EventArgs e)
        {
            if (exiting) return;
            ui.BeginInvoke(new MethodInvoker(delegate { screens = ScreenKey(); FitToScreens(); Wallpaper.Refresh(); RefreshAll(); }));
        }

        /// <summary>Uses the layout last seen with these monitors, or nudges fences back into view.</summary>
        void FitToScreens()
        {
            foreach (Fence f in Config.Fences)
            {
                if (f.Inbox) { f.Bounds = SystemInformation.VirtualScreen; continue; }
                Placement p = f.FindPlacement(screens);
                f.Bounds = p != null ? new Rectangle(p.X, p.Y, p.W, p.H) : Geometry.Clamp(f.Bounds, WorkAreas());
            }
        }

        public void BoundsChanged(FenceWindow w, Rectangle before, string what)
        {
            Rectangle now = w.Model.Bounds;
            w.Model.Bounds = before;
            Checkpoint(what);
            w.Model.Bounds = now;
            w.Model.Remember(screens); SaveSoon();
        }

        public void RefreshAll() { foreach (FenceWindow w in windows.Values) w.ModelChanged(); }

        public void FenceClicked(FenceWindow me) { foreach (FenceWindow w in windows.Values) if (w != me) w.ClearSelection(); }

        void Pulse()
        {
            if (exiting) return;
            IntPtr h = DesktopHost.Host();
            if (h != Host)
            {
                // Explorer restarted and took its owned windows with it.
                Host = h;
                if (!Peeking) Rebuild();
            }
            KeepIconsHidden();
            if (updates && Config.CheckUpdates && (DateTime.UtcNow - Config.LastUpdateCheck).Duration().TotalHours >= 24) CheckUpdates(null);
            if (Wallpaper.Refresh()) RefreshAll();
            long n = Shell.RecycleCount();
            if (n != recycled) { if (recycled >= 0) { Icons.Forget(Shell.RecycleBin); foreach (FenceWindow w in windows.Values) if (w.Contains(Shell.RecycleBin)) w.RequestRender(); } recycled = n; }
        }

        void KeepIconsHidden() { if (!demo) DesktopHost.ShowIcons(!Config.HideNativeIcons && !hidden); }

        // ---- syncing with the file system --------------------------------------------------

        public void SyncSoon() { if (exiting) return; syncTimer.Stop(); syncTimer.Start(); }

        public void Sync()
        {
            if (exiting) return;
            if (DragItems != null) { SyncSoon(); return; }
            List<ShellItem> all = Shell.Desktop();
            Dictionary<string, List<ShellItem>> per = new Dictionary<string, List<ShellItem>>();
            foreach (Fence f in Config.Fences) per[f.Id] = f.IsPortal ? Shell.Folder(f.Folder, 2000) : new List<ShellItem>();
            bool changed = false;
            foreach (ShellItem i in all)
            {
                Fence owner = Config.OwnerOf(i.Path);
                if (owner == null) { owner = RuleFor(i) ?? Config.Inbox; owner.Items.Add(i.Path); changed = true; }
                per[owner.Id].Add(i);
            }
            foreach (Fence f in Config.Fences)
            {
                Shell.Sort(per[f.Id], f);
                FenceWindow w;
                if (windows.TryGetValue(f.Id, out w)) w.SetItems(per[f.Id]);
            }
            if (changed) SaveSoon();
        }

        Fence RuleFor(ShellItem i)
        {
            if (i.IsVirtual) return null;
            foreach (Fence f in Config.Fences) if (!f.IsPortal && Rules.Matches(f.Rule, i.FileName, i.IsFolder)) return f;
            return null;
        }

        void Watch()
        {
            foreach (FileSystemWatcher w in watchers) w.Dispose();
            watchers.Clear();
            List<string> dirs = Shell.DesktopFolders();
            foreach (Fence f in Config.Fences) if (f.IsPortal && !dirs.Contains(f.Folder)) dirs.Add(f.Folder);
            foreach (string d in dirs)
            {
                try
                {
                    FileSystemWatcher w = new FileSystemWatcher(d);
                    w.SynchronizingObject = ui;
                    w.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Attributes;
                    w.Created += delegate { SyncSoon(); };
                    w.Deleted += delegate { SyncSoon(); };
                    w.Changed += delegate { SyncSoon(); };
                    w.Error += delegate { SyncSoon(); };
                    w.Renamed += delegate(object s, RenamedEventArgs e)
                    {
                        // Programs that save via a temp file rename over an item that already has a home.
                        if (Config.OwnerOf(e.FullPath) == null) Renamed(e.OldFullPath, e.FullPath);
                        SyncSoon();
                    };
                    w.EnableRaisingEvents = true;
                    watchers.Add(w);
                }
                catch (Exception ex) { Log.Write("Cannot watch " + d, ex); }
            }
        }

        public void Renamed(string from, string to) { Config.Rename(from, to); history.Renamed(from, to); SaveSoon(); }

        public bool AllOnDesktop(string[] files)
        {
            foreach (string f in files) if (!Shell.IsOnDesktop(f)) return false;
            return true;
        }

        public void Reassign(List<ShellItem> moving, FenceWindow target, int index)
        {
            string before = index >= 0 && index < target.Model.Items.Count ? target.Model.Items[index] : null;
            foreach (ShellItem i in moving) if (i.Path == before) before = null; // dropped onto itself
            if (before == null && index >= 0)
                for (int k = index; k < target.Model.Items.Count && before == null; k++)
                    if (!moving.Exists(delegate(ShellItem m) { return m.Path == target.Model.Items[k]; })) before = target.Model.Items[k];
            foreach (ShellItem i in moving) Config.Assign(i.Path, target.Model, before == null ? -1 : target.Model.IndexOf(before));
            SaveSoon(); SyncSoon();
        }

        /// <summary>Brings outside files into a fence, touching the disk only if they aren't on the desktop already.</summary>
        public void Import(FenceWindow target, string[] files, bool copy, int index)
        {
            Fence f = target.Model;
            string dir = f.IsPortal ? f.Folder : Shell.UserDesktop;
            List<string> outside = new List<string>();
            string before = index >= 0 && index < f.Items.Count ? f.Items[index] : null;
            foreach (string p in files)
            {
                bool here = f.IsPortal ? Shell.SamePath(Path.GetDirectoryName(p), dir) : Shell.IsOnDesktop(p);
                if (here && !copy) { if (!f.IsPortal) Config.Assign(p, f, before == null ? -1 : f.IndexOf(before)); continue; }
                if (here) continue;
                outside.Add(p);
                // Claim the destination first so the file lands here rather than wherever a rule says.
                if (!f.IsPortal) Config.Assign(Path.Combine(dir, Path.GetFileName(p)), f, before == null ? -1 : f.IndexOf(before));
            }
            if (outside.Count > 0) { if (copy) Shell.Copy(target.Handle, outside, dir); else Shell.Move(target.Handle, outside, dir); }
            SaveSoon(); SyncSoon();
        }

        // ---- saving and snapshots ----------------------------------------------------------

        public void SaveSoon() { Config.ShareTabs(); saveTimer.Stop(); saveTimer.Start(); }

        void SaveNow()
        {
            saveTimer.Stop();
            try { Store.Save(Config); }
            catch (Exception ex) { Log.Write("Could not save the layout", ex); }
        }

        public void Restore(string path)
        {
            Config c;
            try { c = Store.Read(path); }
            catch (Exception ex)
            {
                MessageBox.Show("That snapshot couldn't be read.\n\n" + ex.Message, "PicketFence", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Store.Snapshot(Config, "Before restore " + DateTime.Now.ToString("yyyy-MM-dd HH.mm"));
            Checkpoint("restore snapshot");
            c.KeepNotes(Config);
            Config = c;
            FitToScreens(); Rebuild(); Watch(); ApplySettings(); SaveNow();
        }

        // ---- adding, removing, tidying -----------------------------------------------------

        int S(float v) { return (int)(v * Dpi); }

        Fence Create(string title, Rectangle at)
        {
            Fence f = new Fence();
            f.Title = title; f.Color = Config.DefaultColor; f.Opacity = Config.DefaultOpacity; f.IconSize = Config.DefaultIconSize;
            f.Bounds = at; f.Remember(screens);
            return f;
        }

        void Add(Fence f) { Config.Fences.Add(f); AddWindow(f); SaveSoon(); }

        public void DrawNew(string folder, bool note)
        {
            SetHidden(false);
            Rectangle r;
            using (DrawOverlay o = new DrawOverlay(Dpi)) { if (o.ShowDialog() != DialogResult.OK) return; r = o.Result; }
            Checkpoint(note ? "new note" : "new fence");
            Fence f = Create(note ? "Note" : folder == null ? "New fence" : FolderTitle(folder), r);
            f.Folder = folder; if (note) f.Note = "";
            Add(f);
            if (folder != null) Watch();
            Sync();
            if (note) { windows[f.Id].Activate(); windows[f.Id].EditNote(null, null); }
            else if (folder == null) { windows[f.Id].Activate(); windows[f.Id].RenameTitle(); }
        }

        static string FolderTitle(string d) { string n = Path.GetFileName(d.TrimEnd('\\')); return n.Length == 0 ? d : n; }

        static string PickFolder()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "Choose a folder to show on your desktop";
                return d.ShowDialog() == DialogResult.OK ? d.SelectedPath : null;
            }
        }

        void Remove(FenceWindow w)
        {
            Fence f = w.Model;
            string q = f.IsNote ? "Remove the note \"" + f.Title + "\" and its text? You can bring it back with Undo until PicketFence closes."
                : f.IsPortal ? "Remove the \"" + f.Title + "\" portal? The folder and its files stay where they are."
                : "Remove \"" + f.Title + "\"? Its " + w.Items.Count + " item(s) go back to the open desktop. No files are deleted.";
            if (MessageBox.Show(q, "PicketFence", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            Checkpoint(f.IsNote ? "remove note" : "remove fence");
            Config.ShareTabs();
            Config.Unstack(f);
            Config.Fences.Remove(f);
            windows.Remove(f.Id);
            foreach (string p in f.Items) Config.Assign(p, Config.Inbox, -1);
            Arrange();
            w.Dispose();
            if (f.IsPortal) Watch();
            Sync(); SaveSoon();
        }

        static readonly string[,] categories =
        {
            { "Apps", "@apps" }, { "Folders", "@folders" }, { "Documents", "@documents" }, { "Pictures", "@images" }, { "Media", "@media" }, { "Archives", "@archives" }
        };

        /// <summary>Sorts whatever is loose on the desktop into fences by type; anything already filed is left alone.</summary>
        public void Tidy()
        {
            Store.Snapshot(Config, "Before tidy " + DateTime.Now.ToString("yyyy-MM-dd HH.mm"));
            Checkpoint("tidy desktop");
            SetHidden(false);
            Dictionary<string, List<ShellItem>> found = new Dictionary<string, List<ShellItem>>();
            List<ShellItem> loose = new List<ShellItem>();
            foreach (ShellItem i in Shell.Desktop()) { Fence o = Config.OwnerOf(i.Path); if ((o == null || o.Inbox) && !i.IsVirtual) loose.Add(i); }
            Shell.Sort(loose, NameOrder());
            foreach (ShellItem i in loose)
            {
                Fence f = RuleFor(i);
                if (f != null) { Config.Assign(i.Path, f, -1); continue; }
                for (int c = 0; c < categories.GetLength(0); c++)
                {
                    if (!Rules.Matches(categories[c, 1], i.FileName, i.IsFolder)) continue;
                    if (!found.ContainsKey(categories[c, 0])) found[categories[c, 0]] = new List<ShellItem>();
                    found[categories[c, 0]].Add(i);
                    break;
                }
            }

            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            int gap = S(12), cellW = Math.Max(78, Config.DefaultIconSize + 26), cellH = Config.DefaultIconSize + 52;
            List<Rectangle> taken = new List<Rectangle>();
            foreach (Fence f in Config.Fences) if (!f.Inbox) taken.Add(windows[f.Id].VisibleBounds);
            for (int c = 0; c < categories.GetLength(0); c++)
            {
                List<ShellItem> l;
                if (!found.TryGetValue(categories[c, 0], out l)) continue;
                Rectangle r = Geometry.FindSpace(SizeFor(l.Count, cellW, cellH), taken, area, gap);
                taken.Add(r);
                Fence f = Create(categories[c, 0], r);
                f.Rule = categories[c, 1];
                foreach (ShellItem i in l) Config.Assign(i.Path, f, -1);
                Add(f);
            }
            // Icons left loose may now be underneath a new fence, so let those find a clear cell.
            List<Rectangle> covered = new List<Rectangle>(OtherBounds(LooseWindow));
            Config.Inbox.Spots.RemoveAll(delegate(Spot s) { return covered.Exists(delegate(Rectangle r) { return r.IntersectsWith(new Rectangle(s.X, s.Y, S(cellW), S(cellH))); }); });
            Sync(); SaveSoon();
        }

        /// <summary>Stacks the loose icons neatly from the top left, by name.</summary>
        void LineUp()
        {
            List<ShellItem> loose = new List<ShellItem>();
            foreach (ShellItem i in Shell.Desktop()) if (Config.Inbox.IndexOf(i.Path) >= 0) loose.Add(i);
            Shell.Sort(loose, NameOrder());
            FenceWindow w = LooseWindow;
            if (w == null) return;
            Checkpoint("line up icons");
            Point?[] none = new Point?[loose.Count];
            Rectangle[] at = Geometry.PlaceIcons(none, w.CellSize, WorkAreas(), OtherBounds(w));
            for (int i = 0; i < loose.Count; i++) Config.Inbox.SetSpot(loose[i].Path, at[i].Location);
            Sync(); SaveSoon();
        }

        static Fence NameOrder() { Fence f = new Fence(); f.Sort = SortMode.Name; return f; }

        Size SizeFor(int count, int cellW, int cellH)
        {
            int cols = count <= 3 ? 3 : count <= 12 ? 4 : 5, rows = Math.Max(1, Math.Min(3, (count + cols - 1) / cols));
            return new Size(S(cols * cellW + 24), S(rows * cellH + 44));
        }

        void Welcome()
        {
            if (Config.Fences.Count > 1) return;
            DialogResult r = MessageBox.Show(
                "Your icons stay where they are, and you can drag any of them into a fence.\n\nWould you like PicketFence to sort them into fences by type now? No files are moved.\n\n" +
                "PicketFence will start with Windows. You can change that, and add fences, from its icon by the clock.", "Welcome to PicketFence", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r == DialogResult.Yes) Tidy();
            else SaveNow();
        }

        // ---- hide, peek --------------------------------------------------------------------

        public void SetHidden(bool hide)
        {
            hidden = hide;
            foreach (FenceWindow w in windows.Values) if (w.Model.Showing) w.FadeTo(hide && !w.Model.KeepVisible ? 0 : 1);
            KeepIconsHidden();
        }

        public void TogglePeek() { if (Peeking) EndPeek(); else BeginPeek(); }

        void BeginPeek()
        {
            if (hidden) SetHidden(false);
            Peeking = true; peekSettling = true;
            FenceWindow first = null;
            foreach (FenceWindow w in windows.Values) { w.Attach(); if (first == null) first = w; }
            if (first != null) { Native.SetForegroundWindow(first.Handle); first.Activate(); }
            Timer t = new Timer();
            t.Interval = 300; t.Tick += delegate { t.Dispose(); peekSettling = false; };
            t.Start();
        }

        public void EndPeek()
        {
            if (!Peeking) return;
            Peeking = false;
            foreach (FenceWindow w in windows.Values)
            {
                if (!w.IsHandleCreated) continue;
                Native.SetWindowPos(w.Handle, Native.HWND_NOTOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                w.Attach();
            }
        }

        // ---- settings, menus ---------------------------------------------------------------

        public void ApplySettings()
        {
            if (Config.HideNativeIcons != (LooseWindow != null)) Rebuild();
            KeepIconsHidden();
            sink.SetHotkey(Config.PeekHotkey && !demo);
        }

        public void ShowSettings()
        {
            if (settings == null || settings.IsDisposed) settings = new SettingsForm(this);
            settings.Show(); settings.Activate();
        }

        public static void OpenDownloads()
        {
            try { using (System.Diagnostics.Process.Start(Updates.Download)) { } }
            catch (Exception ex) { Log.Write("Could not open the browser", ex); }
        }

        void BuildTray()
        {
            tray.BalloonTipClicked += delegate { OpenDownloads(); };
            tray.Icon = Theme.AppIcon(SystemInformation.SmallIconSize);
            tray.Text = "PicketFence";
            ContextMenuStrip m = Theme.Menu();
            m.Opening += delegate { m.Items.Clear(); FillGlobal(m.Items, true); };
            m.Items.Add("PicketFence");
            tray.ContextMenuStrip = m;
            tray.MouseDoubleClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) TogglePeek(); };
            tray.Visible = !demo;
        }

        static ToolStripMenuItem Item(string text, EventHandler click) { return new ToolStripMenuItem(text, null, click); }
        static ToolStripMenuItem Check(string text, bool on, EventHandler click) { ToolStripMenuItem i = Item(text, click); i.Checked = on; return i; }

        void FillGlobal(ToolStripItemCollection m, bool isTray)
        {
            m.Add(Item("New fence…", delegate { DrawNew(null, false); }));
            m.Add(Item("New note…", delegate { DrawNew(null, true); }));
            m.Add(Item("New folder portal…", delegate { string d = PickFolder(); if (d != null) DrawNew(d, false); }));
            m.Add(Item("Tidy my desktop into fences", delegate { Tidy(); }));
            m.Add(Item("Line up loose icons", delegate { LineUp(); }));
            m.Add(new ToolStripSeparator());
            ToolStripMenuItem undo = Item(history.NextUndo == null ? "Undo" : "Undo " + history.NextUndo, delegate { UndoSoon(false); });
            undo.Enabled = history.NextUndo != null; undo.ShortcutKeyDisplayString = "Ctrl+Z";
            ToolStripMenuItem redo = Item(history.NextRedo == null ? "Redo" : "Redo " + history.NextRedo, delegate { UndoSoon(true); });
            redo.Enabled = history.NextRedo != null; redo.ShortcutKeyDisplayString = "Ctrl+Y";
            ToolStripMenuItem find = Item("Search…", delegate { ShowSearch(""); });
            find.ShortcutKeyDisplayString = "Ctrl+F";
            m.Add(undo); m.Add(redo); m.Add(find);
            m.Add(new ToolStripSeparator());
            if (isTray)
            {
                if (newVersion != null) m.Add(Item("Get version " + newVersion + "…", delegate { OpenDownloads(); }));
                ToolStripMenuItem peek = Item("Bring fences to front", delegate { TogglePeek(); });
                if (HotkeyName != null) peek.ShortcutKeyDisplayString = HotkeyName;
                m.Add(peek);
                m.Add(Check("Hide fences", hidden, delegate { SetHidden(!hidden); }));
            }
            m.Add(Check("Lock layout", Config.Locked, delegate { Config.Locked = !Config.Locked; SaveSoon(); }));
            m.Add(Item("Settings…", delegate { ShowSettings(); }));
            if (isTray) { m.Add(new ToolStripSeparator()); m.Add(Item("Exit", delegate { Quit(); })); }
        }

        public void ShowFenceMenu(FenceWindow w, Point at)
        {
            Fence f = w.Model;
            ContextMenuStrip m = Theme.Menu();
            EventHandler done = delegate { w.ModelChanged(); SaveSoon(); };
            m.Items.Add(Item("Rename", delegate { w.RenameTitle(); }));
            m.Items.Add(Item(f.RolledUp ? "Unroll" : "Roll up", delegate { w.ToggleRoll(); }));
            if (f.IsPortal) m.Items.Add(Item("Open folder", delegate { Shell.Open(f.Folder); }));
            if (f.IsNote) m.Items.Add(Item("Edit text", delegate { w.EditNote(null, null); }));
            ToolStripMenuItem paste = Item("Paste", delegate { w.Paste(); });
            try { paste.Enabled = Clipboard.ContainsFileDropList(); } catch (ExternalException) { paste.Enabled = false; }
            if (!f.IsNote) m.Items.Add(paste);
            m.Items.Add(TabMenu(w));
            m.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem view = Item("View", null), sort = Item("Sort by", null), colour = Item("Colour", null);
            int[] sizes = { 32, 48, 64, 96 }; string[] names = { "Small icons", "Medium icons", "Large icons", "Huge icons" };
            int[] points = { 9, 10, 13, 18 }; string[] texts = { "Small text", "Medium text", "Large text", "Huge text" };
            for (int i = 0; i < points.Length && f.IsNote; i++)
            {
                int pt = points[i];
                view.DropDownItems.Add(Check(texts[i], f.TextSize == pt, delegate { Checkpoint("change note look"); f.TextSize = pt; done(null, null); }));
            }
            for (int i = 0; i < sizes.Length && !f.IsNote; i++)
            {
                int size = sizes[i];
                view.DropDownItems.Add(Check(names[i], f.View == ViewMode.Icons && f.IconSize == size, delegate { Checkpoint("change fence look"); f.View = ViewMode.Icons; f.IconSize = size; done(null, null); }));
            }
            if (!f.IsNote) view.DropDownItems.Add(Check("List", f.View == ViewMode.List, delegate { Checkpoint("change fence look"); f.View = ViewMode.List; done(null, null); }));
            view.DropDownItems.Add(new ToolStripSeparator());
            view.DropDownItems.Add(Check("Picket trim", f.Pickets, delegate { Checkpoint("change fence look"); f.Pickets = !f.Pickets; done(null, null); }));
            view.DropDownItems.Add(Check("Stay visible when fences are hidden", f.KeepVisible, delegate { f.KeepVisible = !f.KeepVisible; SaveSoon(); }));
            foreach (SortMode mode in (SortMode[])Enum.GetValues(typeof(SortMode)))
            {
                SortMode pick = mode;
                if (f.IsPortal && pick == SortMode.Manual) continue;
                bool on = f.Sort == pick || (f.IsPortal && pick == SortMode.Name && f.Sort == SortMode.Manual);
                sort.DropDownItems.Add(Check(pick.ToString(), on, delegate { Checkpoint("sort fence"); f.Sort = pick; SaveSoon(); Sync(); }));
            }
            sort.DropDownItems.Add(new ToolStripSeparator());
            sort.DropDownItems.Add(Check("Reverse", f.Descending, delegate { Checkpoint("sort fence"); f.Descending = !f.Descending; SaveSoon(); Sync(); }));
            for (int i = 0; i < Theme.Colours.GetLength(0); i++)
            {
                string hex = Theme.Colours[i, 1];
                ToolStripMenuItem c = Item(Theme.Colours[i, 0], delegate { Checkpoint("change fence look"); f.Color = hex; done(null, null); });
                c.Image = Theme.Swatch(FenceWindow.Parse(hex));
                colour.DropDownItems.Add(c);
            }
            m.Items.Add(view); if (!f.IsNote) m.Items.Add(sort); m.Items.Add(colour);
            m.Items.Add(Item(f.IsNote ? "Note options…" : "Fence options…", delegate
            {
                using (FenceDialog d = new FenceDialog(f, delegate { Checkpoint("change fence options"); })) if (d.ShowDialog() == DialogResult.OK) { w.ModelChanged(); SaveSoon(); if (d.ApplyRule) ApplyRule(f); Sync(); }
            }));
            ToolStripMenuItem rm = Item(f.IsNote ? "Remove note" : f.Group != null ? "Remove this tab" : "Remove fence", delegate { Remove(w); });
            m.Items.Add(rm);
            m.Items.Add(new ToolStripSeparator());
            FillGlobal(m.Items, false);
            MenuOpen = true;
            m.Closed += delegate { MenuOpen = false; ui.BeginInvoke(new MethodInvoker(m.Dispose)); };
            Native.SetForegroundWindow(w.Handle);
            m.Show(at);
        }

        void ApplyRule(Fence f)
        {
            foreach (ShellItem i in Shell.Desktop())
                if (!i.IsVirtual && Rules.Matches(f.Rule, i.FileName, i.IsFolder) && f.IndexOf(i.Path) < 0) Config.Assign(i.Path, f, -1);
        }

        // ---- lifetime ----------------------------------------------------------------------

        public void Quit()
        {
            if (exiting) return;
            SaveNow();
            exiting = true;
            tray.Visible = false;
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            pulse.Stop(); syncTimer.Stop();
            foreach (FileSystemWatcher w in watchers) w.Dispose();
            foreach (FenceWindow w in windows.Values) w.Dispose();
            sink.DestroyHandle();
            Icons.Dispose();
            if (!demo) DesktopHost.ShowIcons(true);
            ExitThread();
        }

        /// <summary>Paints the wallpaper and every fence into a PNG, so docs never show a real desktop.</summary>
        public void Shot(string file, string wallpaper)
        {
            Timer t = new Timer();
            int quiet = 0;
            t.Interval = 400;
            t.Tick += delegate
            {
                if (!Icons.Idle) { quiet = 0; return; }
                if (++quiet < 4) return;
                t.Dispose();
                Rectangle b = Screen.PrimaryScreen.Bounds;
                using (Bitmap bmp = new Bitmap(b.Width, b.Height))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    if (wallpaper != null) using (Image i = Image.FromFile(wallpaper)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(i, 0, 0, b.Width, b.Height); }
                    foreach (Fence f in Config.Fences) if (f.Showing) windows[f.Id].DrawTo(g);
                    bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                }
                Quit();
            };
            t.Start();
        }

        /// <summary>A hidden top-level window for hotkeys, raw mouse input and broadcasts.</summary>
        sealed class Sink : NativeWindow
        {
            readonly Manager m;
            readonly int taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated"), show = Native.RegisterWindowMessage(Program.ShowMessage);
            int lastClick; Point lastAt; bool lastBare, hotkey;

            public Sink(Manager m)
            {
                this.m = m;
                CreateParams p = new CreateParams();
                p.Caption = "PicketFenceSink"; p.ExStyle = Native.WS_EX_TOOLWINDOW;
                CreateHandle(p);
                Native.RAWINPUTDEVICE d = new Native.RAWINPUTDEVICE();
                d.UsagePage = 1; d.Usage = 2; d.Flags = 0x100; d.Target = Handle; // mouse, even when in the background
                Native.RegisterRawInputDevices(new Native.RAWINPUTDEVICE[] { d }, 1, Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE)));
            }

            public void SetHotkey(bool on)
            {
                if (on == hotkey) return;
                if (on)
                {
                    // Ctrl+Alt+Space is popular, so fall back to Ctrl+Alt+F when something else owns it.
                    if (Native.RegisterHotKey(Handle, 1, 3, 0x20)) m.HotkeyName = "Ctrl+Alt+Space";
                    else if (Native.RegisterHotKey(Handle, 1, 3, 0x46)) m.HotkeyName = "Ctrl+Alt+F";
                    hotkey = m.HotkeyName != null;
                    if (!hotkey) Log.Write("No free shortcut for bringing fences to the front", null);
                }
                else { Native.UnregisterHotKey(Handle, 1); hotkey = false; m.HotkeyName = null; }
            }

            protected override void WndProc(ref Message msg)
            {
                if (msg.Msg == Native.WM_INPUT) RawMouse(msg.LParam);
                else if (msg.Msg == Native.WM_HOTKEY) m.TogglePeek();
                else if (msg.Msg == taskbarCreated) m.Host = new IntPtr(-1); // forces a rebuild on the next pulse
                else if (msg.Msg == show && !m.demo) m.ShowSettings();
                else if (msg.Msg == 0x16 && msg.WParam != IntPtr.Zero) m.Quit(); // WM_ENDSESSION
                base.WndProc(ref msg);
            }

            void RawMouse(IntPtr h)
            {
                int header = 8 + 2 * IntPtr.Size, size = 0;
                Native.GetRawInputData(h, 0x10000003, IntPtr.Zero, ref size, header);
                if (size <= 0 || size > 256) return;
                IntPtr buf = Marshal.AllocHGlobal(size);
                int buttons;
                try
                {
                    if (Native.GetRawInputData(h, 0x10000003, buf, ref size, header) <= 0) return;
                    buttons = (ushort)Marshal.ReadInt16(buf, header + 4);
                }
                finally { Marshal.FreeHGlobal(buf); }
                if ((buttons & 0x15) == 0) return; // no button went down
                Point p = Cursor.Position;
                if (m.Peeking && !m.peekSettling && !m.MenuOpen && m.OutsideFences(p)) m.EndPeek();
                if ((buttons & 1) == 0 || !m.Config.DoubleClickHides || m.demo) return;
                int now = Environment.TickCount;
                Size d = SystemInformation.DoubleClickSize;
                FenceWindow under = Control.FromHandle(Native.WindowFromPoint(new Native.POINT(p.X, p.Y))) as FenceWindow;
                bool bare = under != null ? under.IsBare(p) : DesktopHost.IsBareDesktop(p);
                if (bare && lastBare && unchecked(now - lastClick) <= SystemInformation.DoubleClickTime &&
                    Math.Abs(p.X - lastAt.X) <= d.Width && Math.Abs(p.Y - lastAt.Y) <= d.Height)
                {
                    lastBare = false;
                    m.SetHidden(!m.hidden);
                    return;
                }
                lastBare = bare; lastClick = now; lastAt = p;
            }
        }

        bool OutsideFences(Point p)
        {
            Control c = Control.FromHandle(Native.WindowFromPoint(new Native.POINT(p.X, p.Y)));
            FenceWindow w = c as FenceWindow;
            return c == null || (w != null && w.Loose);
        }
    }
}
