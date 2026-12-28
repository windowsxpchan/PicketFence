using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PicketFence
{
    /// <summary>One fence on the desktop: a per-pixel-alpha window that draws and handles everything itself.</summary>
    internal sealed class FenceWindow : Form
    {
        enum Drag { None, Pending, Move, Size, Marquee, Scroll, Items, Tab, Note }

        public readonly Fence Model;
        readonly Manager mgr;
        readonly float dpi;
        readonly Timer anim = new Timer(), hover = new Timer();
        readonly ToolTip tip = new ToolTip();
        readonly Font titleFont, itemFont;

        List<ShellItem> items = new List<ShellItem>();
        readonly Dictionary<string, bool> selected = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        int focus = -1, anchor = -1, hot = -1, dropAt = -1, scroll;
        bool hotTitle, peekOpen, renderQueued, closing;
        float height, alpha = 1, alphaTarget = 1;
        LayerSurface surface;
        Bitmap glass; Rectangle glassArea;

        Drag drag; Point downAt; Rectangle downBounds; string edges = ""; int downScroll; Rectangle marquee;
        bool collapseSelectionOnUp;
        Fence dragTab, overTab; FenceWindow torn; int overSince;
        /// <summary>While being dragged onto another fence's title: that fence's name.</summary>
        string stackOnto;
        /// <summary>Another fence is about to be dropped here as a tab.</summary>
        bool stackHere;
        Font noteFont; float noteHeight; string noteKey;

        public FenceWindow(Manager mgr, Fence model)
        {
            this.mgr = mgr; Model = model; dpi = mgr.Dpi;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Bounds = model.Bounds;
            Text = "PicketFence: " + model.Title;
            AllowDrop = true;
            titleFont = new Font("Segoe UI Semibold", 9.75f * dpi * 96 / 72, GraphicsUnit.Pixel);
            itemFont = new Font("Segoe UI", 9f * dpi * 96 / 72, GraphicsUnit.Pixel);
            height = TargetHeight();
            anim.Interval = 15; anim.Tick += delegate { Animate(); };
            hover.Interval = 200; hover.Tick += delegate { HoverTick(); };
            tip.InitialDelay = 600; tip.ReshowDelay = 200;
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams p = base.CreateParams; p.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW; return p; }
        }

        int S(float v) { return (int)Math.Round(v * dpi); }
        /// <summary>This window is the open desktop rather than a fence: no frame, icons placed freely.</summary>
        public bool Loose { get { return Model.Inbox; } }
        Rectangle[] cells = new Rectangle[0];
        int PicketH { get { return Model.Pickets ? S(11) : 0; } }
        int TitleH { get { return Loose ? 0 : S(30); } }
        int HeadH { get { return PicketH + TitleH; } }
        bool Collapsed { get { return Model.RolledUp && !peekOpen; } }
        int TargetHeight() { return Collapsed ? HeadH : Model.H; }
        Rectangle Body { get { return Loose ? new Rectangle(0, 0, Model.W, Model.H) : new Rectangle(S(8), HeadH + S(2), Model.W - S(16), Math.Max(0, (int)height - HeadH - S(9))); } }
        Rectangle MenuButton { get { return new Rectangle(Model.W - S(30), PicketH + S(3), S(24), S(24)); } }
        Rectangle RollButton { get { return new Rectangle(Model.W - S(54), PicketH + S(3), S(24), S(24)); } }
        public List<ShellItem> Items { get { return items; } }

        // ---- layout ------------------------------------------------------------------------

        int IconPx { get { return Model.View == ViewMode.List ? S(20) : S(Model.IconSize); } }
        Size Cell
        {
            get
            {
                if (Model.View == ViewMode.List) return new Size(Math.Max(1, Body.Width - S(8)), S(28));
                return new Size(Math.Max(S(78), IconPx + S(26)), IconPx + S(12) + itemFont.Height * 2 + S(4));
            }
        }
        public Size CellSize { get { return Cell; } }
        int Columns { get { return Model.View == ViewMode.List ? 1 : Math.Max(1, (Body.Width - S(6)) / Cell.Width); } }
        int ContentHeight { get { return Model.IsNote ? NoteHeight() : (items.Count + Columns - 1) / Columns * Cell.Height; } }
        int MaxScroll { get { return Loose ? 0 : Math.Max(0, ContentHeight - Body.Height); } }

        Rectangle CellRect(int i)
        {
            if (Loose)
            {
                Rectangle l = i < cells.Length ? cells[i] : Rectangle.Empty;
                l.Offset(-Model.X, -Model.Y);
                return l;
            }
            Size c = Cell; int cols = Columns; Rectangle b = Body;
            // Spread leftover width between columns so icons stay evenly spaced at any size.
            int w = Model.View == ViewMode.List ? c.Width : (b.Width - S(6)) / cols;
            return new Rectangle(b.X + i % cols * w, b.Y + i / cols * c.Height - scroll, w, c.Height);
        }

        int HitItem(Point p)
        {
            if (Model.IsNote || Collapsed || !Body.Contains(p)) return -1;
            for (int i = 0; i < items.Count; i++)
            {
                Rectangle r = CellRect(i);
                if (r.Contains(p)) { r.Inflate(-S(3), -S(1)); return r.Contains(p) ? i : -1; }
            }
            return -1;
        }

        int InsertIndex(Point p)
        {
            for (int i = 0; i < items.Count; i++)
            {
                Rectangle r = CellRect(i);
                if (p.Y >= r.Bottom || p.Y < r.Top) continue;
                if (Model.View == ViewMode.List) return p.Y < r.Top + r.Height / 2 ? i : i + 1;
                if (p.X < r.Left + r.Width / 2) return i;
                if (p.X < r.Right) return i + 1;
            }
            return items.Count;
        }

        string EdgesAt(Point p)
        {
            if (mgr.Config.Locked || Loose) return "";
            int m = S(6); string e = "";
            int h = (int)height;
            if (p.X < m) e += "L"; else if (p.X >= Model.W - m) e += "R";
            if (Collapsed) return e;
            if (p.Y < PicketH + S(4)) e += "T"; else if (p.Y >= h - m) e += "B";
            return e;
        }

        // ---- tabs --------------------------------------------------------------------------

        /// <summary>One rectangle per tab, or none when this fence stands alone. Leaves room for the title buttons.</summary>
        Rectangle[] TabRects(List<Fence> tabs)
        {
            if (Loose || tabs.Count < 2) return new Rectangle[0];
            Rectangle[] r = new Rectangle[tabs.Count];
            int left = S(8), w = Math.Min(S(150), Math.Max(1, (Model.W - left - S(58)) / tabs.Count));
            for (int i = 0; i < r.Length; i++) r[i] = new Rectangle(left + i * w, PicketH + S(3), w, TitleH - S(4));
            return r;
        }

        Fence TabAt(Point p)
        {
            List<Fence> tabs = mgr.Config.Tabs(Model);
            Rectangle[] r = TabRects(tabs);
            for (int i = 0; i < r.Length; i++) if (r[i].Contains(p)) return tabs[i];
            return null;
        }

        void NextTab(int by)
        {
            List<Fence> l = mgr.Config.Tabs(Model);
            if (l.Count > 1) mgr.ShowTab(l[(l.IndexOf(Model) + by + l.Count) % l.Count], true);
        }

        /// <summary>True when a screen point is on the title bar, where another fence can be dropped to stack it.</summary>
        public bool TitleContains(Point screen) { return !Loose && Visible && new Rectangle(Model.X, Model.Y, Model.W, HeadH).Contains(screen); }

        public void HintStack(string onto, bool here)
        {
            if (stackOnto == onto && stackHere == here) return;
            stackOnto = onto; stackHere = here; RequestRender();
        }

        /// <summary>Appears at once, already drawn, taking over from the tab that was showing.</summary>
        public void ShowNow(FenceWindow from)
        {
            if (from != null) peekOpen = from.peekOpen;
            glassArea = Rectangle.Empty;
            height = TargetHeight(); alpha = alphaTarget = 1;
            IntPtr force = Handle;
            scroll = Math.Min(scroll, MaxScroll);
            Render(); Show(); Attach();
            hover.Start();
        }

        public void HideNow()
        {
            hover.Stop(); anim.Stop();
            hot = dropAt = -1; hotTitle = peekOpen = stackHere = false; stackOnto = null; overTab = null; drag = Drag.None;
            if (Visible) Hide();
        }

        public void FollowTear(Point cursor)
        {
            Model.Bounds = new Rectangle(cursor.X - S(60), cursor.Y - PicketH - TitleH / 2, Model.W, Model.H);
            Render();
        }

        // ---- notes -------------------------------------------------------------------------

        Font NoteFont
        {
            get
            {
                float px = Model.TextSize * dpi * 96 / 72;
                if (noteFont == null || noteFont.Size != px) { if (noteFont != null) noteFont.Dispose(); noteFont = new Font("Segoe UI", px, GraphicsUnit.Pixel); }
                return noteFont;
            }
        }

        Rectangle NoteBody { get { Rectangle b = Body; b.Inflate(-S(4), -S(2)); return b; } }

        int NoteHeight()
        {
            int w = Math.Max(1, NoteBody.Width);
            string key = w + "/" + Model.TextSize + "/" + Model.Note;
            if (key != noteKey)
            {
                noteKey = key;
                using (Bitmap b = new Bitmap(1, 1))
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    noteHeight = g.MeasureString(Model.Note.EndsWith("\n") ? Model.Note + " " : Model.Note, NoteFont, w).Height;
                }
            }
            return (int)noteHeight;
        }

        void PaintNote(Graphics g, Color ink, bool light)
        {
            Rectangle b = NoteBody;
            Region old = g.Clip;
            g.SetClip(b);
            bool blank = Model.Note.Trim().Length == 0;
            string t = blank ? "Click to write" : Model.Note;
            RectangleF r = new RectangleF(b.X, b.Y - (blank ? 0 : scroll), b.Width, Math.Max(b.Height, blank ? 0 : NoteHeight()));
            if (!light) using (Brush shade = new SolidBrush(Color.FromArgb(blank ? 90 : 175, 0, 0, 0))) { RectangleF s = r; s.Offset(Math.Max(1, dpi), Math.Max(1, dpi)); g.DrawString(t, NoteFont, shade, s); }
            using (Brush text = new SolidBrush(Color.FromArgb(blank ? 150 : 255, ink))) g.DrawString(t, NoteFont, text, r);
            g.Clip = old;
            PaintThumb(g, ink);
        }

        /// <summary>Opens the text box over the note. The caret goes where the user clicked, or to the end.</summary>
        public void EditNote(Point? click, string insert)
        {
            if (Model.RolledUp) { Model.RolledUp = false; mgr.SaveSoon(); }
            height = TargetHeight(); Render();
            Color c = Parse(Model.Color);
            bool light = Model.Opacity > 45 && c.R * 0.299 + c.G * 0.587 + c.B * 0.114 > 150;
            Color ink = light ? Color.FromArgb(24, 28, 34) : Color.White;
            if (!light) c = Color.FromArgb(18 + c.R * 3 / 10, 20 + c.G * 3 / 10, 24 + c.B * 3 / 10); // solid, but as calm as the see-through note
            NoteEditor e = new NoteEditor(RectangleToScreen(NoteBody), Model.Note, (Font)NoteFont.Clone(), Color.FromArgb(255, c), ink, scroll, click, delegate(string t)
            {
                Model.Note = t;
                scroll = Math.Min(scroll, MaxScroll);
                mgr.SaveSoon(); RequestRender();
            });
            e.FormClosed += delegate { e.Dispose(); };
            e.Show();
            if (insert != null) e.Append(insert);
        }

        void CopyNote()
        {
            if (Model.Note.Length == 0) return;
            try { Clipboard.SetText(Model.Note.Replace("\n", "\r\n")); } catch (ExternalException ex) { Log.Write("Clipboard busy", ex); }
        }

        // ---- content -----------------------------------------------------------------------

        public void SetItems(List<ShellItem> list)
        {
            string focused = focus >= 0 && focus < items.Count ? items[focus].Path : null;
            items = list;
            Dictionary<string, bool> live = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            focus = -1; anchor = -1; hot = -1;
            for (int i = 0; i < items.Count; i++)
            {
                live[items[i].Path] = true;
                if (items[i].Path == focused) focus = i;
            }
            foreach (string s in new List<string>(selected.Keys)) if (!live.ContainsKey(s)) selected.Remove(s);
            if (Loose) PlaceLoose();
            scroll = Math.Min(scroll, MaxScroll);
            RequestRender();
        }

        void PlaceLoose()
        {
            Point?[] spots = new Point?[items.Count];
            Dictionary<string, Point> native = null;
            for (int i = 0; i < items.Count; i++)
            {
                Spot s = Model.FindSpot(items[i].Path);
                if (s != null) { spots[i] = new Point(s.X, s.Y); continue; }
                // Start from wherever Explorer has it, so nothing appears to jump.
                if (native == null) native = DesktopHost.IconPositions();
                Point p;
                if (native.TryGetValue(items[i].Path, out p)) spots[i] = new Point(p.X - (Cell.Width - IconPx) / 2, p.Y - S(6));
            }
            cells = Geometry.PlaceIcons(spots, Cell, mgr.WorkAreas(), mgr.OtherBounds(this));
            bool added = false;
            for (int i = 0; i < items.Count; i++)
                if (Model.FindSpot(items[i].Path) == null) { Model.SetSpot(items[i].Path, cells[i].Location); added = true; }
            if (added) mgr.SaveSoon();
        }

        /// <summary>True when a screen point is on the open desktop, not on one of its icons.</summary>
        public bool IsBare(Point screen) { return Loose && HitItem(PointToClient(screen)) < 0; }

        public bool Contains(string path)
        {
            foreach (ShellItem i in items) if (string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public void ModelChanged()
        {
            glassArea = Rectangle.Empty;
            Text = "PicketFence: " + Model.Title;
            if (Loose) PlaceLoose();
            scroll = Math.Min(scroll, MaxScroll);
            anim.Start();
            RequestRender();
        }

        public void ClearSelection()
        {
            if (selected.Count == 0) return;
            selected.Clear(); RequestRender();
        }

        List<ShellItem> Selection()
        {
            List<ShellItem> l = new List<ShellItem>();
            foreach (ShellItem i in items) if (selected.ContainsKey(i.Path)) l.Add(i);
            return l;
        }

        static List<string> RealPaths(List<ShellItem> l)
        {
            List<string> p = new List<string>();
            foreach (ShellItem i in l) if (!i.IsVirtual) p.Add(i.Path);
            return p;
        }

        // ---- animation ---------------------------------------------------------------------

        public void FadeTo(float a)
        {
            alphaTarget = a;
            if (a > 0 && !Visible) { alpha = 0; Show(); Attach(); }
            anim.Start();
        }

        void Animate()
        {
            if (closing) return;
            bool busy = false;
            float th = TargetHeight();
            if (Math.Abs(height - th) > 1) { height += (th - height) * 0.35f; busy = true; } else height = th;
            if (Math.Abs(alpha - alphaTarget) > 0.03f) { alpha += (alphaTarget - alpha) * 0.35f; busy = true; } else alpha = alphaTarget;
            if (!busy) anim.Stop();
            Render();
            if (alpha == 0 && Visible) { drag = Drag.None; Hide(); }
        }

        void HoverTick()
        {
            if (closing || mgr.MenuOpen || drag != Drag.None) return;
            Rectangle r = new Rectangle(Model.X, Model.Y, Model.W, (int)height);
            if (r.Contains(Cursor.Position)) return;
            hover.Stop();
            hot = -1; hotTitle = false;
            if (peekOpen) { peekOpen = false; anim.Start(); }
            RequestRender();
        }

        // ---- window plumbing ---------------------------------------------------------------

        // Peek raises fences only: a raised desktop layer would cover every window.
        bool Lifted { get { return mgr.Peeking && !Loose; } }

        /// <summary>
        /// Being owned by the desktop window keeps a fence above the wallpaper and visible through Win+D,
        /// while the WM_WINDOWPOSCHANGING handler keeps it underneath every ordinary window.
        /// </summary>
        public void Attach()
        {
            if (!IsHandleCreated) return;
            Native.SetOwner(Handle, Lifted ? IntPtr.Zero : mgr.OwnerFor(this)); // an owned window cannot rise above the desktop
            Native.SetWindowPos(Handle, Lifted ? Native.HWND_TOPMOST : Native.HWND_BOTTOM, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        protected override void WndProc(ref Message m)
        {
            if (ShellMenu.Forward(ref m)) return;
            if (m.Msg == Native.WM_WINDOWPOSCHANGING && mgr != null && !Lifted)
            {
                Native.WINDOWPOS p = (Native.WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(Native.WINDOWPOS));
                if ((p.flags & Native.SWP_NOZORDER) == 0 && p.after != Native.HWND_NOTOPMOST)
                {
                    p.after = Native.HWND_BOTTOM;
                    Marshal.StructureToPtr(p, m.LParam, false);
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void Dispose(bool disposing)
        {
            closing = true;
            if (disposing)
            {
                anim.Dispose(); hover.Dispose(); tip.Dispose(); titleFont.Dispose(); itemFont.Dispose();
                if (surface != null) surface.Dispose();
                if (glass != null) glass.Dispose();
                if (noteFont != null) noteFont.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---- drawing -----------------------------------------------------------------------

        public void RequestRender()
        {
            if (renderQueued || closing || !IsHandleCreated) return;
            renderQueued = true;
            BeginInvoke(new MethodInvoker(delegate { renderQueued = false; Render(); }));
        }

        public void Render()
        {
            if (closing || !IsHandleCreated) return;
            int w = Model.W, h = Math.Max(HeadH, (int)height);
            if (surface == null || surface.Width != w || surface.Height != h)
            {
                if (surface != null) surface.Dispose();
                surface = new LayerSurface(w, h);
            }
            using (Graphics g = Graphics.FromImage(surface.Bitmap)) Draw(g, w, h);
            surface.Present(Handle, Model.X, Model.Y, (byte)(alpha * 255));
        }

        /// <summary>Copies the current pixels, for --shot.</summary>
        public void DrawTo(Graphics g) { Render(); g.DrawImage(surface.Bitmap, Model.X, Model.Y, surface.Width, surface.Height); }

        static GraphicsPath Round(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(1, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>The fence outline: a rounded panel, optionally with pointed pickets along the top.</summary>
        GraphicsPath Outline(int w, int h)
        {
            Rectangle r = new Rectangle(0, PicketH, w - 1, h - 1 - PicketH);
            int rad = S(9);
            if (PicketH == 0) return Round(r, rad);
            GraphicsPath p = new GraphicsPath();
            int d = rad * 2, usable = w - 1 - d, n = Math.Max(1, usable / S(20));
            float step = usable / (float)n, side = step * 0.19f;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            for (int i = 0; i < n; i++)
            {
                float x = rad + i * step;
                p.AddLines(new PointF[] {
                    new PointF(x + side, r.Y), new PointF(x + side, S(6)), new PointF(x + step / 2, 0),
                    new PointF(x + step - side, S(6)), new PointF(x + step - side, r.Y) });
            }
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        internal static Color Parse(string html)
        {
            try { return ColorTranslator.FromHtml(html); }
            catch (Exception) { return Color.FromArgb(30, 42, 56); }
        }

        void Draw(Graphics g, int w, int h)
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            if (Loose)
            {
                g.Clear(Color.FromArgb(1, 0, 0, 0)); // invisible, but still receives clicks and drops
                PaintItems(g, Color.White, false);
                return;
            }
            Color tint = Parse(Model.Color);
            // Judge legibility on what shows through as well as on the tint itself.
            bool light = Model.Opacity > 45 && tint.R * 0.299 + tint.G * 0.587 + tint.B * 0.114 > 150;
            Color ink = light ? Color.FromArgb(24, 28, 34) : Color.White;

            using (GraphicsPath shape = Outline(w, h))
            {
                if (mgr.Config.Frosted)
                {
                    Rectangle area = new Rectangle(Model.X, Model.Y, w, Math.Max(h, Model.H));
                    if (glass == null || glassArea != area)
                    {
                        if (glass != null) glass.Dispose();
                        glass = new Bitmap(area.Width, area.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                        using (Graphics gg = Graphics.FromImage(glass)) mgr.Wallpaper.Draw(gg, area);
                        glassArea = area;
                    }
                    using (TextureBrush tb = new TextureBrush(glass, WrapMode.Clamp)) g.FillPath(tb, shape);
                }
                using (Brush b = new SolidBrush(Color.FromArgb(Math.Max(3, Model.Opacity * 255 / 100), tint))) g.FillPath(b, shape);
                Region old = g.Clip;
                g.SetClip(shape);
                using (Brush b = new SolidBrush(Color.FromArgb(light ? 26 : 12 + Model.Opacity * 26 / 100, light ? Color.White : Color.Black))) g.FillRectangle(b, 0, 0, w, HeadH);
                g.Clip = old;
                bool lit = dropAt >= 0 || stackHere;
                using (Pen p = new Pen(Color.FromArgb(lit ? 190 : 58, lit ? Theme.Accent : Color.White), lit ? 2 : 1)) g.DrawPath(p, shape);
            }

            PaintTitle(g, w, ink);
            if (h <= HeadH + S(6)) return;
            if (Model.IsNote) PaintNote(g, ink, light); else PaintItems(g, ink, light);
        }

        void PaintTitle(Graphics g, int w, Color ink)
        {
            Point c = PointToClient(Cursor.Position);
            List<Fence> tabs = mgr.Config.Tabs(Model);
            Rectangle[] rects = stackOnto != null ? new Rectangle[0] : TabRects(tabs);
            using (StringFormat f = new StringFormat(StringFormatFlags.NoWrap))
            {
                f.Alignment = StringAlignment.Center; f.LineAlignment = StringAlignment.Center; f.Trimming = StringTrimming.EllipsisCharacter;
                if (rects.Length == 0)
                {
                    int pad = hotTitle ? S(58) : S(12);
                    string t = stackOnto != null ? "Stack with " + stackOnto : Model.Title;
                    if (stackOnto == null && Collapsed && items.Count > 0) t += "  ·  " + items.Count;
                    PaintLabel(g, t, new RectangleF(pad, PicketH, Math.Max(1, w - pad * 2), TitleH), ink, 255, f);
                }
                for (int i = 0; i < rects.Length; i++)
                {
                    bool on = tabs[i] == Model, over = tabs[i] == overTab || (hotTitle && rects[i].Contains(c));
                    Rectangle r = rects[i];
                    if (on || over)
                        using (GraphicsPath gp = Round(new Rectangle(r.X + 1, r.Y, r.Width - 2, r.Height - 1), S(5)))
                        using (Brush b = new SolidBrush(Color.FromArgb(on ? 52 : 26, ink))) g.FillPath(b, gp);
                    if (on)
                        using (Pen p = new Pen(ink == Color.White ? Theme.Accent : Color.FromArgb(67, 83, 224), Math.Max(2, S(2)))) g.DrawLine(p, r.X + S(8), r.Bottom - S(1), r.Right - S(8), r.Bottom - S(1));
                    PaintLabel(g, tabs[i].Title, new RectangleF(r.X + S(4), r.Y, Math.Max(1, r.Width - S(8)), r.Height - S(1)), ink, on ? 255 : 190, f);
                }
            }
            if (!hotTitle) return;
            using (Pen p = new Pen(Color.FromArgb(220, ink), Math.Max(1.4f, 1.4f * dpi)))
            using (Brush hb = new SolidBrush(Color.FromArgb(45, ink)))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                Rectangle m = MenuButton, q = RollButton;
                foreach (Rectangle b in new Rectangle[] { m, q })
                    if (b.Contains(c)) using (GraphicsPath gp = Round(b, S(5))) g.FillPath(hb, gp);
                for (int i = -1; i <= 1; i++) g.DrawLine(p, m.X + S(7), m.Y + m.Height / 2 + i * S(4), m.Right - S(7), m.Y + m.Height / 2 + i * S(4));
                int up = Model.RolledUp ? 1 : -1, cx = q.X + q.Width / 2, cy = q.Y + q.Height / 2;
                g.DrawLines(p, new Point[] { new Point(cx - S(5), cy - up * S(2)), new Point(cx, cy + up * S(3)), new Point(cx + S(5), cy - up * S(2)) });
            }
        }

        void PaintLabel(Graphics g, string t, RectangleF r, Color ink, int strength, StringFormat f)
        {
            if (ink == Color.White)
                using (Brush shade = new SolidBrush(Color.FromArgb(175 * strength / 255, 0, 0, 0)))
                { RectangleF s = r; s.Offset(Math.Max(1, dpi), Math.Max(1, dpi)); g.DrawString(t, titleFont, shade, s, f); }
            using (Brush b = new SolidBrush(Color.FromArgb(strength, ink))) g.DrawString(t, titleFont, b, r, f);
        }

        void PaintItems(Graphics g, Color ink, bool light)
        {
            Rectangle body = Body;
            Region old = g.Clip;
            g.SetClip(body);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            bool list = Model.View == ViewMode.List;
            using (StringFormat f = new StringFormat())
            using (Brush text = new SolidBrush(ink))
            using (Brush shade = new SolidBrush(Color.FromArgb(light ? 0 : 175, 0, 0, 0)))
            {
                f.Trimming = StringTrimming.EllipsisCharacter;
                f.Alignment = list ? StringAlignment.Near : StringAlignment.Center;
                f.LineAlignment = list ? StringAlignment.Center : StringAlignment.Near;
                if (list) f.FormatFlags |= StringFormatFlags.NoWrap;
                f.FormatFlags |= StringFormatFlags.LineLimit;

                if (items.Count == 0 && !Loose)
                {
                    f.Alignment = f.LineAlignment = StringAlignment.Center;
                    using (Brush dim = new SolidBrush(Color.FromArgb(150, ink)))
                        g.DrawString(Model.IsPortal ? (Directory.Exists(Model.Folder) ? "This folder is empty" : "Folder not available") : "Drop things here", itemFont, dim, body, f);
                }

                for (int i = 0; i < items.Count; i++)
                {
                    Rectangle c = CellRect(i);
                    if (c.Bottom < body.Top || c.Top > body.Bottom) continue;
                    ShellItem it = items[i];
                    bool sel = selected.ContainsKey(it.Path);
                    Rectangle hl = c; hl.Inflate(-S(3), -S(1));
                    if (sel || i == hot || (i == focus && Focused))
                        using (GraphicsPath gp = Round(hl, S(6)))
                        {
                            using (Brush b = new SolidBrush(sel ? Color.FromArgb(95, Theme.Accent) : Color.FromArgb(i == hot ? 34 : 0, ink))) g.FillPath(b, gp);
                            if (sel || i == focus) using (Pen p = new Pen(Color.FromArgb(i == focus ? 170 : 90, sel ? Theme.Accent : ink))) g.DrawPath(p, gp);
                        }
                    int px = IconPx;
                    Bitmap icon = mgr.Icons.Get(it, px);
                    Rectangle box = list ? new Rectangle(c.X + S(9), c.Y + (c.Height - px) / 2, px, px) : new Rectangle(c.X + (c.Width - px) / 2, c.Y + S(6), px, px);
                    if (icon != null)
                    {
                        float k = Math.Min(1f, Math.Min(px / (float)icon.Width, px / (float)icon.Height));
                        int iw = (int)(icon.Width * k), ih = (int)(icon.Height * k);
                        g.DrawImage(icon, new Rectangle(box.X + (px - iw) / 2, box.Y + (px - ih) / 2, iw, ih));
                    }
                    RectangleF tr = list
                        ? new RectangleF(box.Right + S(8), c.Y, Math.Max(1, c.Right - box.Right - S(14)), c.Height)
                        : new RectangleF(c.X + S(4), box.Bottom + S(4), c.Width - S(8), itemFont.Height * 2 + S(2));
                    if (!light) { RectangleF sr = tr; sr.Offset(Math.Max(1, dpi), Math.Max(1, dpi)); g.DrawString(it.Name, itemFont, shade, sr, f); }
                    g.DrawString(it.Name, itemFont, text, tr, f);
                }
            }

            if (dropAt >= 0 && !Loose && !Model.IsPortal && Model.Sort == SortMode.Manual && items.Count > 0)
                using (Pen p = new Pen(Theme.Accent, S(2)))
                {
                    Rectangle c = CellRect(Math.Min(dropAt, items.Count - 1));
                    if (list) { int y = dropAt >= items.Count ? c.Bottom : c.Top; g.DrawLine(p, c.X + S(4), y, c.Right - S(4), y); }
                    else { int x = dropAt >= items.Count ? c.Right - 1 : c.X + 1; g.DrawLine(p, x, c.Y + S(6), x, c.Bottom - S(8)); }
                }
            if (drag == Drag.Marquee)
                using (Brush b = new SolidBrush(Color.FromArgb(50, Theme.Accent)))
                using (Pen p = new Pen(Color.FromArgb(200, Theme.Accent))) { g.FillRectangle(b, marquee); g.DrawRectangle(p, marquee); }
            g.Clip = old;
            PaintThumb(g, ink);
        }

        void PaintThumb(Graphics g, Color ink)
        {
            Rectangle th = Thumb();
            if (th.Height > 0)
                using (Brush b = new SolidBrush(Color.FromArgb(drag == Drag.Scroll ? 170 : 90, ink)))
                using (GraphicsPath gp = Round(th, th.Width / 2)) g.FillPath(b, gp);
        }

        Rectangle Thumb()
        {
            if (MaxScroll == 0 || Collapsed) return Rectangle.Empty;
            Rectangle b = Body;
            int h = Math.Max(S(24), b.Height * b.Height / ContentHeight);
            return new Rectangle(Model.W - S(9), b.Y + (b.Height - h) * scroll / MaxScroll, S(4), h);
        }

        void ScrollTo(int v)
        {
            v = Math.Max(0, Math.Min(MaxScroll, v));
            if (v == scroll) return;
            scroll = v; RequestRender();
        }

        // ---- mouse -------------------------------------------------------------------------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            tip.Hide(this);
            mgr.FenceClicked(this);
            downAt = Cursor.Position; downBounds = Model.Bounds; downScroll = scroll; collapseSelectionOnUp = false;
            int hit = HitItem(e.Location);
            bool ctrl = (ModifierKeys & Keys.Control) != 0, shift = (ModifierKeys & Keys.Shift) != 0;

            if (e.Button == MouseButtons.Left)
            {
                if (hotTitle && (MenuButton.Contains(e.Location) || RollButton.Contains(e.Location))) return;
                Rectangle th = Thumb(); th.Inflate(S(4), 0);
                edges = EdgesAt(e.Location);
                if (th.Height > 0 && th.Contains(e.Location) && edges == "") { drag = Drag.Scroll; return; }
                if (edges != "" && hit < 0) { drag = Drag.Size; return; }
                if (e.Y < HeadH)
                {
                    // The showing tab moves the whole stack; any other tab can be clicked, or pulled out.
                    dragTab = TabAt(e.Location);
                    drag = dragTab != null && dragTab != Model ? Drag.Tab : mgr.Config.Locked ? Drag.None : Drag.Move;
                    return;
                }
                if (Model.IsNote) { drag = Drag.Note; return; }
                if (hit < 0) { if (!ctrl) selected.Clear(); drag = Drag.Marquee; marquee = Rectangle.Empty; RequestRender(); return; }
                drag = Drag.Pending;
            }
            if (hit < 0) return;
            string path = items[hit].Path;
            if (shift && anchor >= 0 && e.Button == MouseButtons.Left)
            {
                if (!ctrl) selected.Clear();
                for (int i = Math.Min(anchor, hit); i <= Math.Max(anchor, hit); i++) selected[items[i].Path] = true;
            }
            else if (ctrl && e.Button == MouseButtons.Left)
            {
                if (!selected.Remove(path)) selected[path] = true;
                anchor = hit;
            }
            else
            {
                if (!selected.ContainsKey(path)) { selected.Clear(); selected[path] = true; }
                else collapseSelectionOnUp = e.Button == MouseButtons.Left;
                anchor = hit;
            }
            focus = hit;
            RequestRender();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            hover.Start();
            Point c = Cursor.Position;
            int dx = c.X - downAt.X, dy = c.Y - downAt.Y;
            switch (drag)
            {
                case Drag.Move:
                    // A plain click on the title must not snap the fence somewhere.
                    if (Model.Bounds == downBounds && Math.Abs(dx) < S(4) && Math.Abs(dy) < S(4)) return;
                    MoveBy(dx, dy); mgr.HintStack(this); return;
                case Drag.Tab:
                    if (torn == null && !mgr.Config.Locked && Math.Max(Math.Abs(dx), Math.Abs(dy)) > S(26)) torn = mgr.TearOff(dragTab, c);
                    if (torn != null) { torn.FollowTear(c); mgr.HintStack(torn); }
                    return;
                case Drag.Note: return;
                case Drag.Size: SizeBy(dx, dy); return;
                case Drag.Scroll:
                    Rectangle th = Thumb();
                    if (Body.Height > th.Height) ScrollTo(downScroll + dy * MaxScroll / (Body.Height - th.Height));
                    return;
                case Drag.Marquee:
                    Point a = PointToClient(downAt);
                    a.Y -= scroll - downScroll;
                    marquee = Rectangle.FromLTRB(Math.Min(a.X, e.X), Math.Min(a.Y, e.Y), Math.Max(a.X, e.X), Math.Max(a.Y, e.Y));
                    if ((ModifierKeys & Keys.Control) == 0) selected.Clear();
                    for (int i = 0; i < items.Count; i++)
                    {
                        Rectangle r = CellRect(i); r.Inflate(-S(8), -S(6));
                        if (r.IntersectsWith(marquee)) selected[items[i].Path] = true;
                    }
                    if (e.Y > Body.Bottom) ScrollTo(scroll + S(12)); else if (e.Y < Body.Top) ScrollTo(scroll - S(12));
                    RequestRender();
                    return;
                case Drag.Pending:
                    if (Math.Abs(dx) > SystemInformation.DragSize.Width || Math.Abs(dy) > SystemInformation.DragSize.Height) StartItemDrag();
                    return;
            }

            if (Collapsed && mgr.Config.HoverExpand && !mgr.MenuOpen) { peekOpen = true; anim.Start(); }
            int h = HitItem(e.Location);
            bool ht = e.Y < HeadH;
            string ed = h >= 0 ? "" : EdgesAt(e.Location);
            Cursor = ed == "L" || ed == "R" ? Cursors.SizeWE : ed == "T" || ed == "B" ? Cursors.SizeNS
                : ed == "LT" || ed == "RB" ? Cursors.SizeNWSE : ed == "RT" || ed == "LB" ? Cursors.SizeNESW
                : Model.IsNote && !Collapsed && Body.Contains(e.Location) ? Cursors.IBeam : Cursors.Default;
            if (h != hot)
            {
                hot = h;
                tip.SetToolTip(this, h < 0 ? null : TipFor(items[h]));
                RequestRender();
            }
            if (ht != hotTitle || ht) { hotTitle = ht; RequestRender(); }
        }

        static string TipFor(ShellItem i)
        {
            if (i.IsVirtual) return i.Name;
            string t = i.FileName + "\nModified " + i.Modified.ToString("g");
            if (!i.IsFolder) t += "\n" + SizeText(i.Size);
            return t;
        }

        static string SizeText(long n)
        {
            string[] u = { "bytes", "KB", "MB", "GB", "TB" };
            double d = n; int k = 0;
            while (d >= 1024 && k < 4) { d /= 1024; k++; }
            return d.ToString(k == 0 ? "0" : "0.#") + " " + u[k];
        }

        void MoveBy(int dx, int dy)
        {
            Rectangle r = downBounds; r.Offset(dx, dy);
            int full = r.Height; r.Height = (int)height;
            if (mgr.Config.Snap && (ModifierKeys & Keys.Alt) == 0)
                r = Geometry.SnapMove(r, mgr.OtherBounds(this), mgr.WorkAreas(), S(10), S(8));
            r.Height = full;
            Model.Bounds = r;
            Render();
        }

        public Rectangle VisibleBounds { get { return new Rectangle(Model.X, Model.Y, Model.W, Collapsed ? HeadH : Model.H); } }

        void SizeBy(int dx, int dy)
        {
            int l = downBounds.Left, t = downBounds.Top, r = downBounds.Right, b = downBounds.Bottom;
            if (edges.IndexOf('L') >= 0) l += dx;
            if (edges.IndexOf('R') >= 0) r += dx;
            if (edges.IndexOf('T') >= 0) t += dy;
            if (edges.IndexOf('B') >= 0) b += dy;
            Rectangle n = Rectangle.FromLTRB(l, t, r, b);
            if (mgr.Config.Snap && (ModifierKeys & Keys.Alt) == 0) n = Geometry.SnapSize(n, edges, mgr.OtherBounds(this), mgr.WorkAreas(), S(10), S(8));
            int mw = S(130), mh = S(110);
            if (n.Width < mw) { if (edges.IndexOf('L') >= 0) n.X = n.Right - mw; n.Width = mw; }
            if (n.Height < mh) { if (edges.IndexOf('T') >= 0) n.Y = n.Bottom - mh; n.Height = mh; }
            Model.Bounds = n;
            if (!Collapsed) height = n.Height;
            scroll = Math.Min(scroll, MaxScroll);
            Render();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Drag was = drag; drag = Drag.None;
            if (was == Drag.Tab)
            {
                FenceWindow t = torn; torn = null;
                if (t != null) mgr.Dropped(t, null); else mgr.ShowTab(dragTab, true);
                return;
            }
            if (was == Drag.Note)
            {
                if (Body.Contains(e.Location)) EditNote(Cursor.Position, null);
                return;
            }
            if (was == Drag.Move) { if (Model.Bounds != downBounds) mgr.Dropped(this, downBounds); return; }
            if (was == Drag.Size)
            {
                if (Model.Bounds != downBounds) mgr.BoundsChanged(this, downBounds, "resize fence");
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                if (was == Drag.None && e.Y < HeadH)
                {
                    if (MenuButton.Contains(e.Location)) { mgr.ShowFenceMenu(this, PointToScreen(new Point(MenuButton.Left, MenuButton.Bottom))); return; }
                    if (RollButton.Contains(e.Location)) { ToggleRoll(); return; }
                }
                int hit = HitItem(e.Location);
                if (was == Drag.Pending && collapseSelectionOnUp && hit >= 0) { selected.Clear(); selected[items[hit].Path] = true; }
                RequestRender();
            }
            else if (e.Button == MouseButtons.Right)
            {
                Fence tab = TabAt(e.Location);
                if (tab != null && tab != Model) { mgr.ShowFenceMenu(mgr.ShowTab(tab, true), Cursor.Position); return; }
                int hit = HitItem(e.Location);
                if (hit >= 0) ItemMenu(hit, Cursor.Position);
                else if (Loose) DesktopHost.BackgroundMenu(Cursor.Position);
                else mgr.ShowFenceMenu(this, Cursor.Position);
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left) return;
            int hit = HitItem(e.Location);
            if (hit >= 0) { drag = Drag.None; Shell.Open(items[hit].Path); mgr.EndPeek(); }
            else if (e.Y < HeadH && !(MenuButton.Contains(e.Location) || RollButton.Contains(e.Location))) { drag = Drag.None; ToggleRoll(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.Y < HeadH && Model.Group != null) { NextTab(e.Delta > 0 ? -1 : 1); return; }
            if ((ModifierKeys & Keys.Control) != 0 && Model.IsNote)
            {
                Model.TextSize = Math.Max(8, Math.Min(32, Model.TextSize + Math.Sign(e.Delta)));
                ModelChanged(); mgr.SaveSoon();
            }
            else if ((ModifierKeys & Keys.Control) != 0)
            {
                int[] sizes = { 32, 48, 64, 96 };
                int i = Array.IndexOf(sizes, Model.IconSize); if (i < 0) i = 1;
                Model.IconSize = sizes[Math.Max(0, Math.Min(3, i + Math.Sign(e.Delta)))];
                ModelChanged(); mgr.SaveSoon();
            }
            else ScrollTo(scroll - e.Delta * Math.Max(S(40), Cell.Height / 2) / 120);
        }

        public void ToggleRoll()
        {
            Model.RolledUp = !Model.RolledUp; peekOpen = false;
            anim.Start(); mgr.SaveSoon();
        }

        void ItemMenu(int hit, Point at)
        {
            // Explorer builds one menu per parent folder, so keep to the clicked item's siblings.
            string parent = items[hit].IsVirtual ? null : Path.GetDirectoryName(items[hit].Path);
            List<ShellItem> group = new List<ShellItem>();
            if (items[hit].IsVirtual) group.Add(items[hit]);
            else foreach (ShellItem i in Selection()) if (!i.IsVirtual && Shell.SamePath(Path.GetDirectoryName(i.Path), parent)) group.Add(i);
            mgr.MenuOpen = true;
            bool rename;
            try { rename = ShellMenu.Show(Handle, group, at, (ModifierKeys & Keys.Shift) != 0); }
            finally { mgr.MenuOpen = false; }
            if (rename) BeginRename(hit);
            mgr.SyncSoon();
        }

        // ---- keyboard ----------------------------------------------------------------------

        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            if (Loose && (k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down)) return StepLoose(k);
            switch (k)
            {
                case Keys.Control | Keys.Tab:
                case Keys.Control | Keys.PageDown: NextTab(1); return true;
                case Keys.Control | Keys.Shift | Keys.Tab:
                case Keys.Control | Keys.PageUp: NextTab(-1); return true;
            }
            if (Model.IsNote)
                switch (k)
                {
                    case Keys.Enter: EditNote(null, null); return true;
                    case Keys.Up: ScrollTo(scroll - NoteFont.Height); return true;
                    case Keys.Down: ScrollTo(scroll + NoteFont.Height); return true;
                    case Keys.Home: ScrollTo(0); return true;
                    case Keys.End: ScrollTo(MaxScroll); return true;
                    case Keys.Control | Keys.C: CopyNote(); return true;
                    case Keys.Control | Keys.V: EditNote(null, NoteEditor.ClipText()); return true;
                }
            int cols = Columns;
            switch (k)
            {
                case Keys.Left: return Step(-1);
                case Keys.Right: return Step(1);
                case Keys.Up: return Step(-cols);
                case Keys.Down: return Step(cols);
                case Keys.Home: return Step(-items.Count);
                case Keys.End: return Step(items.Count);
                case Keys.Enter: foreach (ShellItem i in Selection()) Shell.Open(i.Path); mgr.EndPeek(); return true;
                case Keys.F2: if (focus >= 0 && selected.Count > 0) BeginRename(focus); else if (!Loose) RenameTitle(); return true;
                case Keys.F5: mgr.Sync(); return true;
                case Keys.Escape: ClearSelection(); mgr.EndPeek(); return true;
                case Keys.Delete:
                    List<string> del = RealPaths(Selection());
                    if (del.Count > 0) { Shell.Recycle(Handle, del); mgr.SyncSoon(); }
                    return true;
                case Keys.Control | Keys.Z: mgr.UndoSoon(false); return true;
                case Keys.Control | Keys.Y:
                case Keys.Control | Keys.Shift | Keys.Z: mgr.UndoSoon(true); return true;
                case Keys.Control | Keys.F: mgr.ShowSearch(""); return true;
                case Keys.Control | Keys.A: foreach (ShellItem i in items) selected[i.Path] = true; RequestRender(); return true;
                case Keys.Control | Keys.C: ToClipboard(false); return true;
                case Keys.Control | Keys.X: ToClipboard(true); return true;
                case Keys.Control | Keys.V: Paste(); return true;
            }
            return base.ProcessCmdKey(ref msg, k);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (char.IsControl(e.KeyChar) || e.KeyChar == ' ') return;
            if (Model.IsNote) EditNote(null, e.KeyChar.ToString());
            else mgr.ShowSearch(e.KeyChar.ToString());
        }

        bool StepLoose(Keys k)
        {
            if (items.Count == 0) return true;
            if (focus < 0) { SelectOnly(0); return true; }
            Point a = CellRect(focus).Location;
            int best = -1; long score = long.MaxValue;
            for (int i = 0; i < items.Count; i++)
            {
                long dx = CellRect(i).X - a.X, dy = CellRect(i).Y - a.Y;
                long along = k == Keys.Left ? -dx : k == Keys.Right ? dx : k == Keys.Up ? -dy : dy;
                if (along <= 0) continue;
                long across = k == Keys.Left || k == Keys.Right ? dy : dx, d = along + 3 * Math.Abs(across);
                if (d < score) { score = d; best = i; }
            }
            if (best >= 0) SelectOnly(best);
            return true;
        }

        bool Step(int by)
        {
            if (items.Count > 0) SelectOnly(focus < 0 ? 0 : Math.Max(0, Math.Min(items.Count - 1, focus + by)));
            return true;
        }

        void SelectOnly(int i)
        {
            selected.Clear(); selected[items[i].Path] = true; focus = anchor = i;
            Rectangle r = CellRect(i), b = Body;
            if (r.Top < b.Top) ScrollTo(scroll + r.Top - b.Top); else if (r.Bottom > b.Bottom) ScrollTo(scroll + r.Bottom - b.Bottom);
            RequestRender();
        }

        /// <summary>Points out an item found by search.</summary>
        public void Reveal(string path)
        {
            mgr.ShowTab(Model, false);
            mgr.FenceClicked(this);
            for (int i = 0; i < items.Count; i++) if (items[i].Path == path) { SelectOnly(i); return; }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); RequestRender(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); RequestRender(); }

        void ToClipboard(bool cut)
        {
            List<string> p = RealPaths(Selection());
            if (p.Count == 0) return;
            DataObject d = new DataObject(DataFormats.FileDrop, p.ToArray());
            d.SetData("Preferred DropEffect", new MemoryStream(new byte[] { (byte)(cut ? 2 : 5), 0, 0, 0 }));
            try { Clipboard.SetDataObject(d, true); } catch (ExternalException ex) { Log.Write("Clipboard busy", ex); }
        }

        public void Paste()
        {
            if (Model.IsNote) return;
            try
            {
                IDataObject d = Clipboard.GetDataObject();
                string[] files = d == null ? null : d.GetData(DataFormats.FileDrop) as string[];
                if (files == null) return;
                MemoryStream s = d.GetData("Preferred DropEffect") as MemoryStream;
                bool move = s != null && (s.ReadByte() & 2) != 0;
                mgr.Import(this, files, !move, -1);
                if (move) Clipboard.Clear();
            }
            catch (ExternalException ex) { Log.Write("Clipboard busy", ex); }
        }

        // ---- rename ------------------------------------------------------------------------

        public void RenameTitle()
        {
            Rectangle at = new Rectangle(S(10), PicketH + S(3), Model.W - S(20), S(24));
            List<Fence> tabs = mgr.Config.Tabs(Model);
            if (tabs.Count > 1) { at.X = TabRects(tabs)[tabs.IndexOf(Model)].X; at.Width = S(150); }
            Rectangle r = RectangleToScreen(at);
            new InlineEdit(r, Model.Title, Model.Title.Length, titleFont, delegate(string t)
            {
                if (t.Trim().Length == 0 || t.Trim() == Model.Title) return;
                mgr.Checkpoint("rename fence");
                Model.Title = t.Trim(); ModelChanged(); mgr.SaveSoon();
            }).Show();
        }

        void BeginRename(int i)
        {
            if (i < 0 || i >= items.Count || items[i].IsVirtual) return;
            ShellItem it = items[i];
            Rectangle c = CellRect(i);
            Rectangle r = Model.View == ViewMode.List ? new Rectangle(c.X + S(32), c.Y + S(2), c.Width - S(34), S(24))
                : new Rectangle(c.X - S(10), c.Y + IconPx + S(9), c.Width + S(20), S(24));
            string file = it.FileName, hidden = file.Length > it.Name.Length ? file.Substring(it.Name.Length) : "";
            int stem = it.IsFolder ? it.Name.Length : Path.GetFileNameWithoutExtension(it.Name).Length;
            if (hidden.Length > 0) stem = it.Name.Length;
            new InlineEdit(RectangleToScreen(r), it.Name, stem, itemFont, delegate(string t)
            {
                t = t.Trim();
                if (t.Length == 0 || t == it.Name) return;
                if (t.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    MessageBox.Show("A file name can't contain any of these characters:\n\\ / : * ? \" < > |", "PicketFence", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                string to = Path.Combine(Path.GetDirectoryName(it.Path), t + hidden);
                if (Shell.Rename(IntPtr.Zero, it.Path, to) && (File.Exists(to) || Directory.Exists(to))) mgr.Renamed(it.Path, to);
                mgr.SyncSoon();
            }).Show();
        }

        // ---- drag and drop -----------------------------------------------------------------

        void StartItemDrag()
        {
            List<ShellItem> sel = Selection();
            if (sel.Count == 0) { drag = Drag.None; return; }
            drag = Drag.Items;
            DataObject d = new DataObject();
            List<string> real = RealPaths(sel);
            if (real.Count > 0) d.SetData(DataFormats.FileDrop, real.ToArray());
            d.SetData("PicketFence", "items");
            mgr.DragItems = sel; mgr.DragSource = this;
            try { DoDragDrop(d, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
            finally { mgr.DragItems = null; mgr.DragSource = null; drag = Drag.None; }
            mgr.SyncSoon();
        }

        ShellItem DropTarget(DragEventArgs e)
        {
            int i = HitItem(PointToClient(new Point(e.X, e.Y)));
            if (i < 0) return null;
            ShellItem t = items[i];
            if (mgr.DragItems != null) foreach (ShellItem s in mgr.DragItems) if (s.Path == t.Path) return null;
            // Only the middle of an icon counts as "onto it"; the sides mean "between".
            Rectangle c = CellRect(i); c.Inflate(-c.Width / 4, 0);
            if (Model.View == ViewMode.Icons && !c.Contains(PointToClient(new Point(e.X, e.Y)))) return null;
            return t.IsRecycleBin || (t.IsFolder && !t.IsVirtual) ? t : null;
        }

        static DragDropEffects EffectFor(DragEventArgs e, string[] files, string dir)
        {
            if ((e.KeyState & 8) != 0) return DragDropEffects.Copy;
            if ((e.KeyState & 4) != 0) return DragDropEffects.Move;
            bool same = files.Length > 0 && string.Equals(Path.GetPathRoot(files[0]), Path.GetPathRoot(dir), StringComparison.OrdinalIgnoreCase);
            DragDropEffects want = same ? DragDropEffects.Move : DragDropEffects.Copy;
            if ((e.AllowedEffect & want) != 0) return want;
            return e.AllowedEffect & (DragDropEffects.Copy | DragDropEffects.Move);
        }

        static string[] Files(DragEventArgs e) { return e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null; }

        bool IsReorder(DragEventArgs e) { return mgr.DragItems != null && !Model.IsPortal && !mgr.DragSource.Model.IsPortal && (e.KeyState & 8) == 0; }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            if (Collapsed) { peekOpen = true; anim.Start(); }
            hover.Start();
            // Hold over a tab to open it, or drop straight onto it.
            Fence tab = TabAt(PointToClient(new Point(e.X, e.Y)));
            if (tab == Model) tab = null;
            if (tab != overTab) { overTab = tab; overSince = Environment.TickCount; RequestRender(); }
            if (tab != null)
            {
                FenceWindow t = mgr.WindowOf(tab);
                t.OnDragOver(e); t.OnDragLeave(e);
                dropAt = hot = -1;
                if (unchecked(Environment.TickCount - overSince) > 450) mgr.ShowTab(tab, false);
                return;
            }
            if (Model.IsNote) { e.Effect = DragDropEffects.None; return; }
            string[] files = Files(e);
            ShellItem onto = DropTarget(e);
            Point p = PointToClient(new Point(e.X, e.Y));
            hot = onto == null ? -1 : items.IndexOf(onto);
            dropAt = onto == null ? InsertIndex(p) : -1;
            if (onto != null && files != null) e.Effect = onto.IsRecycleBin ? DragDropEffects.Move : EffectFor(e, files, onto.Path);
            else if (onto == null && IsReorder(e)) e.Effect = DragDropEffects.Move;
            else if (files != null) e.Effect = mgr.AllOnDesktop(files) && !Model.IsPortal && (e.KeyState & 8) == 0 ? DragDropEffects.Move : EffectFor(e, files, Model.IsPortal ? Model.Folder : Shell.UserDesktop);
            else { e.Effect = DragDropEffects.None; dropAt = -1; }
            if (p.Y > Body.Bottom - S(14)) ScrollTo(scroll + S(8)); else if (p.Y < Body.Top + S(10)) ScrollTo(scroll - S(8));
            RequestRender();
        }

        protected override void OnDragLeave(EventArgs e) { base.OnDragLeave(e); overTab = null; dropAt = hot = -1; RequestRender(); }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            Fence tab = TabAt(PointToClient(new Point(e.X, e.Y)));
            overTab = null;
            if (tab != null && tab != Model) { dropAt = hot = -1; RequestRender(); mgr.WindowOf(tab).OnDragDrop(e); return; }
            if (Model.IsNote) return;
            ShellItem onto = DropTarget(e);
            int index = InsertIndex(PointToClient(new Point(e.X, e.Y)));
            dropAt = hot = -1;
            RequestRender();
            string[] files = Files(e);
            DragDropEffects fx = e.Effect;
            // Report None for moves: the shell already did the work, so the source must not delete anything.
            e.Effect = fx == DragDropEffects.Copy ? DragDropEffects.Copy : DragDropEffects.None;
            if (onto != null && files != null)
            {
                if (onto.IsRecycleBin) Shell.Recycle(Handle, files);
                else if (fx == DragDropEffects.Copy) Shell.Copy(Handle, files, onto.Path);
                else Shell.Move(Handle, files, onto.Path);
                mgr.SyncSoon();
            }
            else if (Loose && (files != null || IsReorder(e)))
            {
                if (IsReorder(e) || mgr.AllOnDesktop(files)) mgr.Checkpoint("move icons");
                SetSpots(new Point(e.X, e.Y), files);
                if (IsReorder(e)) mgr.Reassign(mgr.DragItems, this, -1);
                else mgr.Import(this, files, fx == DragDropEffects.Copy, -1);
            }
            else if (IsReorder(e))
            {
                mgr.Checkpoint("move icons");
                mgr.Reassign(mgr.DragItems, this, IndexInModel(index));
            }
            else if (files != null) mgr.Import(this, files, fx == DragDropEffects.Copy, IndexInModel(index));
        }

        // Dragging loose icons keeps their arrangement; anything else lines up down from the pointer.
        void SetSpots(Point at, string[] files)
        {
            if (mgr.DragSource == this)
            {
                foreach (ShellItem s in mgr.DragItems)
                    for (int i = 0; i < items.Count; i++)
                        if (items[i].Path == s.Path) Model.SetSpot(s.Path, new Point(cells[i].X + at.X - downAt.X, cells[i].Y + at.Y - downAt.Y));
                return;
            }
            List<string> paths = new List<string>();
            if (mgr.DragItems != null && !mgr.DragSource.Model.IsPortal) foreach (ShellItem s in mgr.DragItems) paths.Add(s.Path);
            else foreach (string f in files) paths.Add(Shell.IsOnDesktop(f) ? f : Path.Combine(Shell.UserDesktop, Path.GetFileName(f)));
            for (int i = 0; i < paths.Count; i++) Model.SetSpot(paths[i], new Point(at.X - Cell.Width / 2, at.Y - Cell.Height / 3 + i * Cell.Height));
        }

        // Model lists remember items that are currently missing, so positions on screen need translating.
        int IndexInModel(int shown)
        {
            if (Model.IsPortal || Model.Sort != SortMode.Manual || shown >= items.Count) return -1;
            return Model.IndexOf(items[shown].Path);
        }
    }
}
