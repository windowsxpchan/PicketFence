using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Xml.Serialization;

namespace PicketFence
{
    public enum ViewMode { Icons, List }
    public enum SortMode { Manual, Name, Type, Date, Size }

    /// <summary>Where a fence sits for one particular monitor arrangement.</summary>
    public class Placement
    {
        [XmlAttribute] public string Screens;
        [XmlAttribute] public int X, Y, W, H;
    }

    /// <summary>Where a loose icon sits, in virtual-screen pixels.</summary>
    public class Spot
    {
        [XmlAttribute] public string Path;
        [XmlAttribute] public int X, Y;
    }

    public class Fence
    {
        [XmlAttribute] public string Id = Guid.NewGuid().ToString("N");
        [XmlAttribute] public string Title = "New fence";
        /// <summary>Null for a desktop fence; a directory path for a folder portal.</summary>
        [XmlAttribute] public string Folder;
        /// <summary>Not a visible fence: the open desktop, holding every item that is not in one.</summary>
        [XmlAttribute] public bool Inbox;
        [XmlAttribute] public int X, Y, W = 340, H = 240;
        [XmlAttribute] public bool RolledUp, KeepVisible, Pickets, Descending;
        [XmlAttribute] public string Color = "#1E2A38";
        [XmlAttribute] public int Opacity = 25;
        [XmlAttribute] public int IconSize = 48;
        [XmlAttribute] public ViewMode View;
        [XmlAttribute] public SortMode Sort;
        [XmlAttribute] public string Rule = "";
        /// <summary>Fences sharing a value are tabs in one stack, in list order. Only the front one is shown.</summary>
        [XmlAttribute] public string Group;
        [XmlAttribute] public bool Front;
        /// <summary>The text of a note, or null for any other fence.</summary>
        public string Note;
        [XmlAttribute] public int TextSize = 10;
        public List<string> Items = new List<string>();
        public List<Placement> Placements = new List<Placement>();
        public List<Spot> Spots = new List<Spot>();

        [XmlIgnore] public bool IsPortal { get { return !string.IsNullOrEmpty(Folder); } }
        [XmlIgnore] public bool IsNote { get { return Note != null; } }
        /// <summary>False for a tab that is behind another.</summary>
        [XmlIgnore] public bool Showing { get { return Group == null || Front; } }
        [XmlIgnore] public Rectangle Bounds
        {
            get { return new Rectangle(X, Y, W, H); }
            set { X = value.X; Y = value.Y; W = value.Width; H = value.Height; }
        }

        public int IndexOf(string path)
        {
            for (int i = 0; i < Items.Count; i++)
                if (string.Equals(Items[i], path, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        public Spot FindSpot(string path)
        {
            foreach (Spot s in Spots) if (string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase)) return s;
            return null;
        }

        public void SetSpot(string path, Point at)
        {
            Spot s = FindSpot(path);
            if (s == null) { s = new Spot(); s.Path = path; Spots.Add(s); }
            s.X = at.X; s.Y = at.Y;
        }

        public Placement FindPlacement(string screens)
        {
            foreach (Placement p in Placements) if (p.Screens == screens) return p;
            return null;
        }

        public void Remember(string screens)
        {
            Placement p = FindPlacement(screens);
            if (p == null) { p = new Placement(); p.Screens = screens; Placements.Add(p); }
            p.X = X; p.Y = Y; p.W = W; p.H = H;
        }
    }

    public class Config
    {
        [XmlAttribute] public int Version = 3;
        /// <summary>Set when a file from before 1.2 was loaded.</summary>
        [XmlIgnore] public bool Upgraded;
        public bool HideNativeIcons = true;
        public bool DoubleClickHides = true;
        public bool PeekHotkey = true;
        public bool Snap = true;
        public bool Locked = false;
        public bool Frosted = false;
        public bool HoverExpand = true;
        public bool CheckUpdates = true;
        public DateTime LastUpdateCheck;
        public string DefaultColor = "#1E2A38";
        public int DefaultOpacity = 25;
        public int DefaultIconSize = 48;
        public List<Fence> Fences = new List<Fence>();

        /// <summary>Moves a path so exactly one desktop fence owns it.</summary>
        public void Assign(string path, Fence target, int index)
        {
            foreach (Fence f in Fences)
            {
                if (f.IsPortal) continue;
                int i;
                while ((i = f.IndexOf(path)) >= 0)
                {
                    if (f == target && i < index) index--;
                    f.Items.RemoveAt(i);
                }
            }
            if (index < 0 || index > target.Items.Count) index = target.Items.Count;
            target.Items.Insert(index, path);
        }

        // ---- tabs ----

        /// <summary>Every fence in this one's stack, in tab order. Just itself when it isn't stacked.</summary>
        public List<Fence> Tabs(Fence f)
        {
            if (f.Group == null) { List<Fence> one = new List<Fence>(); one.Add(f); return one; }
            return Fences.FindAll(delegate(Fence o) { return o.Group == f.Group; });
        }

        public void ShowTab(Fence f) { if (f.Group != null) foreach (Fence o in Tabs(f)) o.Front = o == f; }

        /// <summary>Adds a fence, with any tabs of its own, to the end of another's stack and brings it to the front.</summary>
        public void Stack(Fence f, Fence onto)
        {
            if (f == onto || f.Inbox || onto.Inbox || (f.Group != null && f.Group == onto.Group)) return;
            List<Fence> moving = Tabs(f), there = Tabs(onto);
            Fence shown = there.Find(delegate(Fence o) { return o.Showing; }) ?? onto;
            if (onto.Group == null) onto.Group = Guid.NewGuid().ToString("N");
            foreach (Fence m in moving) { Fences.Remove(m); m.Group = onto.Group; }
            Fences.InsertRange(Fences.IndexOf(there[there.Count - 1]) + 1, moving);
            Share(shown);
            ShowTab(f);
        }

        /// <summary>Takes one tab out of its stack. A neighbour comes to the front if it was showing.</summary>
        public void Unstack(Fence f)
        {
            if (f.Group == null) return;
            List<Fence> l = Tabs(f);
            int at = l.IndexOf(f);
            l.Remove(f);
            f.Group = null; f.Front = false;
            if (l.Count == 1) { l[0].Group = null; l[0].Front = false; }
            else if (!l.Exists(delegate(Fence o) { return o.Front; })) l[Math.Min(at, l.Count - 1)].Front = true;
        }

        void Share(Fence from)
        {
            foreach (Fence o in Tabs(from))
            {
                if (o == from) continue;
                o.Bounds = from.Bounds; o.RolledUp = from.RolledUp; o.KeepVisible = from.KeepVisible;
                o.Placements = new List<Placement>();
                foreach (Placement p in from.Placements) { Placement c = new Placement(); c.Screens = p.Screens; c.X = p.X; c.Y = p.Y; c.W = p.W; c.H = p.H; o.Placements.Add(c); }
            }
        }

        /// <summary>Tabs hidden behind another take on its position, size and rolled-up state.</summary>
        public void ShareTabs() { foreach (Fence f in Fences) if (f.Group != null && f.Front) Share(f); }

        /// <summary>Writing isn't layout: notes keep their current text when an older arrangement comes back.</summary>
        public void KeepNotes(Config from)
        {
            foreach (Fence f in Fences)
            {
                if (!f.IsNote) continue;
                Fence o = from.Fences.Find(delegate(Fence x) { return x.Id == f.Id && x.IsNote; });
                if (o != null) f.Note = o.Note;
            }
        }

        public Fence OwnerOf(string path)
        {
            foreach (Fence f in Fences) if (!f.IsPortal && f.IndexOf(path) >= 0) return f;
            return null;
        }

        public void Rename(string from, string to)
        {
            if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return;
            foreach (Fence f in Fences)
            {
                Spot s = f.FindSpot(from);
                if (s != null) { f.Spots.RemoveAll(delegate(Spot o) { return o != s && string.Equals(o.Path, to, StringComparison.OrdinalIgnoreCase); }); s.Path = to; }
                int i = f.IndexOf(from);
                if (i < 0) continue;
                int stale = f.IndexOf(to);
                f.Items[i] = to;
                if (stale >= 0) f.Items.RemoveAt(stale);
            }
        }

        /// <summary>Repairs hand-edited or older files: one inbox, sane sizes, no nulls.</summary>
        public void Normalise()
        {
            if (Version < 2)
            {
                // 1.0 painted a blurred wallpaper behind fences by default; later versions are see-through.
                Frosted = false;
                if (DefaultOpacity == 62) DefaultOpacity = 25;
                foreach (Fence f in Fences) if (f != null && f.Opacity == 62) f.Opacity = 25;
            }
            // Before 1.2 loose icons were kept in a catch-all fence; now they sit on the desktop itself.
            if (Version < 3) { Version = 3; Upgraded = true; }
            Fence inbox = null;
            Dictionary<string, bool> ids = new Dictionary<string, bool>();
            Fences.RemoveAll(delegate(Fence f) { return f == null; });
            foreach (Fence f in Fences)
            {
                if (string.IsNullOrEmpty(f.Id) || ids.ContainsKey(f.Id)) f.Id = Guid.NewGuid().ToString("N");
                ids[f.Id] = true;
                if (f.Items == null) f.Items = new List<string>();
                if (f.Placements == null) f.Placements = new List<Placement>();
                if (f.Spots == null) f.Spots = new List<Spot>();
                f.Spots.RemoveAll(delegate(Spot s) { return s == null || s.Path == null; });
                if (f.Title == null) f.Title = "";
                if (f.Rule == null) f.Rule = "";
                f.W = Math.Max(120, f.W); f.H = Math.Max(80, f.H);
                f.Opacity = Math.Max(0, Math.Min(100, f.Opacity));
                f.IconSize = Math.Max(16, Math.Min(256, f.IconSize));
                if (f.IsPortal) f.Inbox = false;
                if (f.IsNote)
                {
                    f.Folder = null; f.Inbox = false; f.Rule = "";
                    f.Items.Clear(); // anything listed here would be invisible; it goes back to the desktop
                    f.Note = Notes.Clean(f.Note);
                }
                f.TextSize = Math.Max(6, Math.Min(48, f.TextSize));
                if (f.Inbox || string.IsNullOrEmpty(f.Group)) { f.Group = null; f.Front = false; }
                if (f.Inbox) { if (inbox == null) inbox = f; else f.Inbox = false; }
            }
            if (inbox == null)
            {
                inbox = new Fence();
                inbox.Title = "Desktop"; inbox.Inbox = true;
                inbox.Color = DefaultColor; inbox.Opacity = DefaultOpacity; inbox.IconSize = DefaultIconSize;
                Fences.Insert(0, inbox);
            }
            inbox.Title = "Desktop"; inbox.Rule = "";
            inbox.RolledUp = inbox.Pickets = inbox.KeepVisible = false;
            inbox.View = ViewMode.Icons; inbox.Sort = SortMode.Manual;
            foreach (Fence f in Fences)
            {
                if (f.Group == null) continue;
                List<Fence> l = Tabs(f);
                if (l.Count == 1) { f.Group = null; f.Front = false; }
                else ShowTab(l.Find(delegate(Fence o) { return o.Front; }) ?? l[0]);
            }
            ShareTabs();
        }

        public Config Clone()
        {
            XmlSerializer x = new XmlSerializer(typeof(Config));
            using (MemoryStream m = new MemoryStream()) { x.Serialize(m, this); m.Position = 0; return (Config)x.Deserialize(m); }
        }

        public Fence Inbox { get { foreach (Fence f in Fences) if (f.Inbox) return f; return null; } }
    }

    /// <summary>Undo and redo for the arrangement of fences and icons. Settings and files on disk are not part of it.</summary>
    public class History
    {
        class Step { public string What; public Config State; }
        const int Limit = 50;
        readonly List<Step> undo = new List<Step>(), redo = new List<Step>();

        public string NextUndo { get { return undo.Count == 0 ? null : undo[undo.Count - 1].What; } }
        public string NextRedo { get { return redo.Count == 0 ? null : redo[redo.Count - 1].What; } }

        /// <summary>Call just before a change.</summary>
        public void Record(Config now, string what)
        {
            Push(undo, now, what);
            if (undo.Count > Limit) undo.RemoveAt(0);
            redo.Clear();
        }

        static void Push(List<Step> to, Config now, string what)
        {
            Step s = new Step(); s.What = what; s.State = now.Clone();
            to.Add(s);
        }

        public bool Undo(Config c) { return Swap(c, undo, redo); }
        public bool Redo(Config c) { return Swap(c, redo, undo); }

        static bool Swap(Config c, List<Step> from, List<Step> to)
        {
            if (from.Count == 0) return false;
            Step s = from[from.Count - 1]; from.RemoveAt(from.Count - 1);
            Push(to, c, s.What);
            s.State.KeepNotes(c);
            c.Fences = s.State.Fences;
            return true;
        }

        /// <summary>Files renamed on disk must keep their place when an older state comes back.</summary>
        public void Renamed(string from, string to)
        {
            foreach (Step s in undo) s.State.Rename(from, to);
            foreach (Step s in redo) s.State.Rename(from, to);
        }
    }

    /// <summary>Loads and saves the layout, plus named snapshots of it.</summary>
    public class Store
    {
        public readonly string Dir;
        public string ConfigPath { get { return Path.Combine(Dir, "layout.xml"); } }
        public string SnapshotDir { get { return Path.Combine(Dir, "Snapshots"); } }
        public bool IsNew;

        public Store(string dir) { Dir = dir; Directory.CreateDirectory(dir); }

        public Config Load()
        {
            IsNew = false;
            foreach (string path in new string[] { ConfigPath, ConfigPath + ".bak" })
            {
                if (!File.Exists(path)) continue;
                try { return Read(path); }
                catch (Exception ex)
                {
                    Log.Write("Could not read " + path, ex);
                    try { File.Copy(path, path + ".broken", true); } catch (IOException) { }
                }
            }
            IsNew = true;
            Config c = new Config();
            c.Normalise();
            return c;
        }

        public static Config Read(string path)
        {
            using (FileStream s = File.OpenRead(path))
            {
                Config c = (Config)new XmlSerializer(typeof(Config)).Deserialize(s);
                c.Normalise();
                return c;
            }
        }

        public void Save(Config c)
        {
            string tmp = ConfigPath + ".tmp";
            Write(c, tmp);
            if (File.Exists(ConfigPath)) File.Replace(tmp, ConfigPath, ConfigPath + ".bak", true);
            else File.Move(tmp, ConfigPath);
        }

        static void Write(Config c, string path)
        {
            using (FileStream s = File.Create(path)) new XmlSerializer(typeof(Config)).Serialize(s, c);
        }

        public string Snapshot(Config c, string name)
        {
            Directory.CreateDirectory(SnapshotDir);
            foreach (char ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '-');
            name = name.Trim().TrimEnd('.');
            if (name.Length == 0) name = "Snapshot";
            string path = Path.Combine(SnapshotDir, name + ".xml");
            for (int n = 2; File.Exists(path); n++) path = Path.Combine(SnapshotDir, name + " (" + n + ").xml");
            Write(c, path);
            return path;
        }

        public string[] Snapshots()
        {
            if (!Directory.Exists(SnapshotDir)) return new string[0];
            string[] files = Directory.GetFiles(SnapshotDir, "*.xml");
            Array.Sort(files, delegate(string a, string b) { return File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)); });
            return files;
        }
    }

    internal static class Log
    {
        public static string File_ = null;
        public static void Write(string what, Exception ex)
        {
            if (File_ == null) return;
            try
            {
                FileInfo fi = new FileInfo(File_);
                if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                File.AppendAllText(File_, DateTime.Now.ToString("s") + "  " + what + Environment.NewLine + (ex == null ? "" : ex + Environment.NewLine));
            }
            catch (Exception) { /* logging must never take the desktop down */ }
        }
    }
}
