using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PicketFence
{
    internal static class Theme
    {
        public static readonly Color Accent = Color.FromArgb(126, 142, 255);
        public static readonly string[,] Colours =
        {
            { "Slate", "#1E2A38" }, { "Midnight", "#0E1116" }, { "Moss", "#1F4D3A" }, { "Barn red", "#7A2A2A" }, { "Plum", "#4A2C5E" },
            { "Harbour", "#1D4F73" }, { "Honey", "#B9791F" }, { "Whitewash", "#F2F4F1" }
        };

        public static Icon AppIcon(Size size)
        {
            using (Stream s = typeof(Theme).Assembly.GetManifestResourceStream("PicketFence.ico"))
                return s == null ? SystemIcons.Application : new Icon(s, size);
        }

        public static Bitmap Swatch(Color c)
        {
            Bitmap b = new Bitmap(16, 16);
            using (Graphics g = Graphics.FromImage(b))
            using (Brush f = new SolidBrush(c)) { g.FillRectangle(f, 1, 1, 14, 14); g.DrawRectangle(Pens.Gray, 1, 1, 13, 13); }
            return b;
        }

        public static ContextMenuStrip Menu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Renderer = new DarkRenderer();
            m.Font = new Font("Segoe UI", 9f);
            return m;
        }

        sealed class DarkRenderer : ToolStripProfessionalRenderer
        {
            public DarkRenderer() : base(new DarkColours()) { RoundedEdges = false; }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Color.FromArgb(236, 240, 243) : Color.FromArgb(120, 130, 140);
                base.OnRenderItemText(e);
            }
            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Color.FromArgb(180, 190, 200); base.OnRenderArrow(e); }
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                Rectangle r = e.ImageRectangle;
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (Pen p = new Pen(Accent, 2))
                    e.Graphics.DrawLines(p, new Point[] { new Point(r.X + 3, r.Y + r.Height / 2), new Point(r.X + r.Width / 2 - 1, r.Bottom - 4), new Point(r.Right - 2, r.Y + 4) });
            }
        }

        sealed class DarkColours : ProfessionalColorTable
        {
            static readonly Color back = Color.FromArgb(32, 38, 46), hover = Color.FromArgb(52, 64, 76), line = Color.FromArgb(64, 74, 86);
            public override Color ToolStripDropDownBackground { get { return back; } }
            public override Color ImageMarginGradientBegin { get { return back; } }
            public override Color ImageMarginGradientMiddle { get { return back; } }
            public override Color ImageMarginGradientEnd { get { return back; } }
            public override Color MenuBorder { get { return line; } }
            public override Color MenuItemBorder { get { return hover; } }
            public override Color MenuItemSelected { get { return hover; } }
            public override Color MenuItemSelectedGradientBegin { get { return hover; } }
            public override Color MenuItemSelectedGradientEnd { get { return hover; } }
            public override Color SeparatorDark { get { return line; } }
            public override Color SeparatorLight { get { return back; } }
        }
    }

    /// <summary>A small text box that floats over a label. Enter or clicking away commits, Esc cancels.</summary>
    internal sealed class InlineEdit : Form
    {
        readonly TextBox box = new TextBox();
        readonly Action<string> commit;
        bool done;

        public InlineEdit(Rectangle at, string text, int select, Font font, Action<string> commit)
        {
            this.commit = commit;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Accent; Padding = new Padding(1);
            box.Font = new Font(font.FontFamily, font.Size, FontStyle.Regular, font.Unit); box.Text = text; box.BorderStyle = BorderStyle.FixedSingle; box.Dock = DockStyle.Fill;
            Controls.Add(box);
            Bounds = new Rectangle(at.X, at.Y, at.Width, box.PreferredHeight + 2);
            Shown += delegate { Activate(); box.Focus(); box.Select(0, select); };
            Deactivate += delegate { Finish(true); };
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            if (k == Keys.Enter) { Finish(true); return true; }
            if (k == Keys.Escape) { Finish(false); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }

        void Finish(bool ok)
        {
            if (done) return;
            done = true;
            string t = box.Text;
            BeginInvoke(new MethodInvoker(delegate { Close(); if (ok) commit(t); }));
        }
    }

    /// <summary>Dims the desktop so the user can drag out a rectangle for a new fence.</summary>
    internal sealed class DrawOverlay : Form
    {
        Point start; bool down;
        readonly float dpi;
        public Rectangle Result;

        public DrawOverlay(float dpi)
        {
            this.dpi = dpi;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            Bounds = SystemInformation.VirtualScreen;
            BackColor = Color.FromArgb(14, 20, 26); Opacity = 0.55; Cursor = Cursors.Cross; KeyPreview = true;
            Shown += delegate { Activate(); };
        }

        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel; }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { down = true; start = e.Location; } else DialogResult = DialogResult.Cancel;
        }

        Rectangle Current(Point p) { return Rectangle.FromLTRB(Math.Min(p.X, start.X), Math.Min(p.Y, start.Y), Math.Max(p.X, start.X), Math.Max(p.Y, start.Y)); }
        protected override void OnMouseMove(MouseEventArgs e) { if (down) Invalidate(); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!down) return;
            Rectangle r = Current(e.Location);
            // A plain click means "a normal-sized one, here".
            if (r.Width < 20 && r.Height < 20) r = new Rectangle(start.X, start.Y, (int)(340 * dpi), (int)(240 * dpi));
            r.Width = Math.Max(r.Width, (int)(130 * dpi)); r.Height = Math.Max(r.Height, (int)(110 * dpi));
            Result = RectangleToScreen(r);
            DialogResult = DialogResult.OK;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Rectangle s = RectangleToClient(Screen.FromPoint(Cursor.Position).Bounds);
            using (Font f = new Font("Segoe UI", 18f)) TextRenderer.DrawText(e.Graphics, "Drag to draw a fence   ·   Esc to cancel", f, new Rectangle(s.X, s.Y + s.Height / 8, s.Width, 60), Color.White);
            if (!down) return;
            Rectangle r = Current(PointToClient(Cursor.Position));
            using (Brush b = new SolidBrush(Color.FromArgb(67, 83, 160))) e.Graphics.FillRectangle(b, r);
            using (Pen p = new Pen(Theme.Accent, 3)) e.Graphics.DrawRectangle(p, r);
        }
    }

    internal abstract class DialogBase : Form
    {
        protected readonly TableLayoutPanel Grid = new TableLayoutPanel();
        protected readonly ToolTip Tips = new ToolTip();

        protected DialogBase(string title)
        {
            Text = title; Font = new Font("Segoe UI", 9f);
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; Icon = Theme.AppIcon(new Size(32, 32));
            BackColor = Color.White;
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Grid.AutoSize = true; Grid.AutoSizeMode = AutoSizeMode.GrowAndShrink; Grid.ColumnCount = 2; Grid.Padding = new Padding(16, 12, 16, 12);
            Controls.Add(Grid);
        }

        protected void Heading(string t)
        {
            Label l = new Label(); l.Text = t; l.AutoSize = true; l.Font = new Font("Segoe UI Semibold", 11f); l.ForeColor = Color.FromArgb(67, 83, 224); l.Margin = new Padding(0, 10, 0, 4);
            Grid.Controls.Add(l); Grid.SetColumnSpan(l, 2);
        }

        protected T Row<T>(string label, T c) where T : Control
        {
            Label l = new Label(); l.Text = label; l.AutoSize = true; l.Anchor = AnchorStyles.Left; l.Margin = new Padding(0, 6, 12, 6);
            Grid.Controls.Add(l); c.Anchor = AnchorStyles.Left; Grid.Controls.Add(c);
            return c;
        }

        protected CheckBox Tick(string label, bool on)
        {
            CheckBox c = new CheckBox(); c.Text = label; c.Checked = on; c.AutoSize = true; c.Margin = new Padding(2, 3, 0, 3);
            Grid.Controls.Add(c); Grid.SetColumnSpan(c, 2);
            return c;
        }

        protected static Button Btn(string t, EventHandler h)
        {
            Button b = new Button(); b.Text = t; b.AutoSize = true; b.Padding = new Padding(6, 1, 6, 1); b.UseVisualStyleBackColor = true;
            if (h != null) b.Click += h;
            return b;
        }

        protected FlowLayoutPanel Buttons(params Control[] cs)
        {
            FlowLayoutPanel p = new FlowLayoutPanel(); p.AutoSize = true; p.WrapContents = false; p.Margin = new Padding(0, 6, 0, 0);
            p.Controls.AddRange(cs); Grid.Controls.Add(p); Grid.SetColumnSpan(p, 2);
            return p;
        }

        protected static Button ColourButton(string hex, Action<string> picked)
        {
            Button b = new Button(); b.Width = 90; b.Height = 26; b.FlatStyle = FlatStyle.Flat; b.BackColor = FenceWindow.Parse(hex);
            b.AccessibleName = "Fence colour";
            b.Click += delegate
            {
                using (ColorDialog d = new ColorDialog())
                {
                    d.FullOpen = true; d.Color = b.BackColor;
                    if (d.ShowDialog() != DialogResult.OK) return;
                    b.BackColor = d.Color; picked("#" + d.Color.R.ToString("X2") + d.Color.G.ToString("X2") + d.Color.B.ToString("X2"));
                }
            };
            return b;
        }

        protected static TrackBar Slider(int value)
        {
            TrackBar t = new TrackBar(); t.Minimum = 0; t.Maximum = 100; t.TickStyle = TickStyle.None; t.AutoSize = false; t.Width = 220; t.Height = 28; t.Value = Math.Max(0, Math.Min(100, value));
            return t;
        }
    }

    internal sealed class FenceDialog : DialogBase
    {
        public bool ApplyRule;

        public FenceDialog(Fence f, MethodInvoker saving) : base("Fence options")
        {
            string colour = f.Color;
            TextBox title = new TextBox(); title.Text = f.Title; title.Width = 260; Row("Title", title);
            Row("Colour", ColourButton(f.Color, delegate(string c) { colour = c; }));
            TrackBar op = Row("Tint strength", Slider(f.Opacity));
            CheckBox pick = Tick("Picket trim along the top", f.Pickets), keep = Tick("Stay visible when fences are hidden", f.KeepVisible);
            TextBox rule = new TextBox(); rule.Text = f.Rule; rule.Width = 260; CheckBox now = null;
            if (!f.IsPortal && !f.IsNote)
            {
                Row("Collect items like", rule);
                Label l = new Label(); l.AutoSize = true; l.MaximumSize = new Size(390, 0); l.ForeColor = Color.DimGray;
                l.Text = "Separate with semicolons. Use wildcards (invoice*.pdf), a leading ! to exclude, or a group:\n@apps  @folders  @documents  @images  @media  @archives  @code";
                Grid.Controls.Add(l); Grid.SetColumnSpan(l, 2);
                now = Tick("Also collect matching items from other fences now", false);
            }
            Button ok = Btn("Save", delegate
            {
                saving();
                f.Title = title.Text.Trim().Length == 0 ? f.Title : title.Text.Trim(); f.Color = colour; f.Opacity = op.Value; f.Pickets = pick.Checked; f.KeepVisible = keep.Checked; f.Rule = rule.Text.Trim();
                ApplyRule = now != null && now.Checked;
                DialogResult = DialogResult.OK;
            }), cancel = Btn("Cancel", null);
            cancel.DialogResult = DialogResult.Cancel;
            Buttons(ok, cancel); AcceptButton = ok; CancelButton = cancel;
        }
    }

    internal sealed class SettingsForm : DialogBase
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        readonly Manager mgr;
        readonly ListBox snaps = new ListBox();

        public SettingsForm(Manager m) : base("PicketFence settings")
        {
            mgr = m;
            Heading("Desktop");
            Bind(Tick("Start with Windows", Autostart), delegate(bool v) { Autostart = v; });
            Bind(Tick("Let PicketFence show the desktop icons", m.Config.HideNativeIcons), delegate(bool v) { m.Config.HideNativeIcons = v; });
            Bind(Tick("Double-click the desktop to hide or show fences", m.Config.DoubleClickHides), delegate(bool v) { m.Config.DoubleClickHides = v; });
            Bind(Tick((m.HotkeyName ?? "Ctrl+Alt+Space") + " brings fences to the front", m.Config.PeekHotkey), delegate(bool v) { m.Config.PeekHotkey = v; });
            Bind(Tick("Open rolled-up fences on hover", m.Config.HoverExpand), delegate(bool v) { m.Config.HoverExpand = v; });
            Bind(Tick("Snap to edges and other fences (hold Alt to skip)", m.Config.Snap), delegate(bool v) { m.Config.Snap = v; });
            Bind(Tick("Lock layout", m.Config.Locked), delegate(bool v) { m.Config.Locked = v; });

            Bind(Tick("Check GitHub for new versions once a day", m.Config.CheckUpdates), delegate(bool v) { m.Config.CheckUpdates = v; });
            Label news = new Label(); news.AutoSize = true; news.Margin = new Padding(8, 8, 0, 0);
            Buttons(Btn("Check now", delegate
            {
                news.Text = "Checking…";
                m.CheckUpdates(delegate(string s) { if (!news.IsDisposed) news.Text = s; });
            }), Btn("Open downloads", delegate { Manager.OpenDownloads(); }), news);

            Heading("Look");
            Bind(Tick("Frosted glass (blur the wallpaper behind fences)", m.Config.Frosted), delegate(bool v) { m.Config.Frosted = v; });
            Row("Colour", ColourButton(m.Config.DefaultColor, delegate(string c) { m.Config.DefaultColor = c; m.SaveSoon(); }));
            TrackBar op = Row("Tint strength", Slider(m.Config.DefaultOpacity));
            op.ValueChanged += delegate { m.Config.DefaultOpacity = op.Value; m.SaveSoon(); };
            Buttons(Btn("Use for every fence", delegate
            {
                foreach (Fence f in m.Config.Fences) { f.Color = m.Config.DefaultColor; f.Opacity = m.Config.DefaultOpacity; }
                m.RefreshAll(); m.SaveSoon();
            }));

            Heading("Layout snapshots");
            snaps.Width = 360; snaps.Height = 92; snaps.IntegralHeight = false; Grid.Controls.Add(snaps); Grid.SetColumnSpan(snaps, 2);
            Buttons(
                Btn("Take snapshot", delegate { m.Store.Snapshot(m.Config, "Layout " + DateTime.Now.ToString("yyyy-MM-dd HH.mm")); Fill(); }),
                Btn("Restore", delegate { if (Picked != null) { m.Restore(Picked); Close(); } }),
                Btn("Delete", delegate { if (Picked != null) { Shell.Recycle(Handle, new string[] { Picked }); Fill(); } }));
            Fill();

            Label v2 = new Label(); v2.AutoSize = true; v2.ForeColor = Color.DimGray; v2.Margin = new Padding(0, 14, 0, 0);
            v2.Text = "PicketFence " + typeof(SettingsForm).Assembly.GetName().Version.ToString(3) + "   ·   .NET " + Environment.Version.ToString(2);
            Grid.Controls.Add(v2); Grid.SetColumnSpan(v2, 2);
        }

        void Bind(CheckBox c, Action<bool> set)
        {
            c.CheckedChanged += delegate { set(c.Checked); mgr.ApplySettings(); mgr.RefreshAll(); mgr.SaveSoon(); };
        }

        sealed class Snap { public string Path; public override string ToString() { return System.IO.Path.GetFileNameWithoutExtension(Path); } }
        string Picked { get { Snap s = snaps.SelectedItem as Snap; return s == null ? null : s.Path; } }
        void Fill()
        {
            snaps.Items.Clear();
            foreach (string f in mgr.Store.Snapshots()) { Snap s = new Snap(); s.Path = f; snaps.Items.Add(s); }
            if (snaps.Items.Count > 0) snaps.SelectedIndex = 0;
        }

        /// <summary>Turns start-up on once, and follows the exe if it was moved. The user's later choice is kept.</summary>
        public static void PrepareAutostart(bool enable)
        {
            try
            {
                string old = AutostartPath;
                if (old != null && !File.Exists(old)) enable = true;
                if (enable) Autostart = true;
            }
            catch (Exception ex) { Log.Write("Could not set PicketFence to start with Windows", ex); }
        }

        static bool Autostart
        {
            get { return Shell.SamePath(AutostartPath, Application.ExecutablePath); }
            set { AutostartPath = value ? Application.ExecutablePath : null; }
        }

        /// <summary>The exe Windows starts at sign-in, or null.</summary>
        public static string AutostartPath
        {
            get
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    string v = k == null ? null : k.GetValue("PicketFence") as string;
                    return v == null ? null : v.Trim('"');
                }
            }
            set
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (value != null) k.SetValue("PicketFence", "\"" + value + "\""); else k.DeleteValue("PicketFence", false);
            }
        }
    }
}
