using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PicketFence
{
    /// <summary>Type-to-find across every fence, portal and loose icon.</summary>
    internal sealed class SearchBox : Form
    {
        sealed class Hit { public ShellItem Item; public FenceWindow Window; public int Rank; }

        readonly Manager mgr;
        readonly TextBox box = new TextBox();
        readonly ListBox list = new ListBox();
        readonly Label none = new Label();
        readonly Font small = new Font("Segoe UI", 8.5f);
        readonly int icon, row;

        public SearchBox(Manager mgr, string text)
        {
            this.mgr = mgr;
            float d = mgr.Dpi;
            icon = (int)(24 * d); row = (int)(36 * d);
            Text = "Search PicketFence";
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(32, 38, 46);
            int w = (int)(460 * d), pad = (int)(14 * d);
            box.BorderStyle = BorderStyle.None; box.BackColor = BackColor; box.ForeColor = Color.White;
            box.Font = new Font("Segoe UI", 15f); box.SetBounds(pad, pad, w - pad * 2, box.PreferredHeight);
            box.AccessibleName = "Search icons";
            list.BorderStyle = BorderStyle.None; list.BackColor = BackColor; list.ForeColor = Color.White; list.Font = new Font("Segoe UI", 10f);
            list.DrawMode = DrawMode.OwnerDrawFixed; list.ItemHeight = row; list.IntegralHeight = false; list.TabStop = false;
            list.SetBounds(pad / 2, box.Bottom + pad, w - pad, 0);
            none.Text = "No matching icons"; none.ForeColor = Color.FromArgb(160, 170, 180); none.Font = list.Font; none.AutoSize = true; none.Location = new Point(pad, box.Bottom + pad);
            Controls.Add(box); Controls.Add(list); Controls.Add(none);

            Rectangle s = Screen.FromPoint(Cursor.Position).WorkingArea;
            Bounds = new Rectangle(s.X + (s.Width - w) / 2, s.Y + s.Height / 5, w, box.Bottom + pad);
            box.Text = text;
            Fill();
            box.TextChanged += delegate { Fill(); };
            list.DrawItem += DrawRow;
            list.MouseClick += delegate { OpenPicked(); };
            list.SelectedIndexChanged += delegate { Hit h = list.SelectedItem as Hit; if (h != null) h.Window.Reveal(h.Item.Path); };
            Action<string> ready = delegate { list.Invalidate(); };
            mgr.Icons.Ready += ready;
            FormClosed += delegate { mgr.Icons.Ready -= ready; small.Dispose(); Dispose(); };
            Shown += delegate { Activate(); box.Focus(); box.SelectionStart = box.TextLength; };
            Deactivate += delegate { if (IsHandleCreated) BeginInvoke(new MethodInvoker(Close)); };
        }

        void Fill()
        {
            List<Hit> hits = new List<Hit>();
            foreach (FenceWindow w in mgr.Windows)
                foreach (ShellItem i in w.Items)
                {
                    int r = Finder.Rank(box.Text, i.Name);
                    if (r < 0) r = Finder.Rank(box.Text, i.FileName);
                    if (r < 0) continue;
                    Hit h = new Hit(); h.Item = i; h.Window = w; h.Rank = r;
                    hits.Add(h);
                }
            hits.Sort(delegate(Hit a, Hit b) { return a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank) : string.Compare(a.Item.Name, b.Item.Name, StringComparison.CurrentCultureIgnoreCase); });
            if (hits.Count > 8) hits.RemoveRange(8, hits.Count - 8);
            list.BeginUpdate();
            list.Items.Clear();
            foreach (Hit h in hits) list.Items.Add(h);
            if (hits.Count > 0) list.SelectedIndex = 0;
            list.EndUpdate();
            none.Visible = hits.Count == 0 && box.Text.Trim().Length > 0;
            list.Visible = hits.Count > 0;
            list.Height = hits.Count * row;
            Height = hits.Count > 0 ? list.Bottom + box.Top / 2 : none.Visible ? none.Bottom + box.Top : box.Bottom + box.Top;
        }

        void DrawRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            Hit h = (Hit)list.Items[e.Index];
            Rectangle r = e.Bounds;
            bool on = (e.State & DrawItemState.Selected) != 0;
            using (Brush b = new SolidBrush(on ? Color.FromArgb(67, 83, 160) : BackColor)) e.Graphics.FillRectangle(b, r);
            Bitmap pic = mgr.Icons.Get(h.Item, icon);
            int gap = (row - icon) / 2;
            if (pic != null)
            {
                float k = Math.Min(1f, Math.Min(icon / (float)pic.Width, icon / (float)pic.Height));
                int w = (int)(pic.Width * k), t = (int)(pic.Height * k);
                e.Graphics.DrawImage(pic, r.X + gap + (icon - w) / 2, r.Y + (row - t) / 2, w, t);
            }
            const TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            int side = r.Width / 3, left = r.X + icon + gap * 2;
            TextRenderer.DrawText(e.Graphics, h.Item.Name, list.Font, new Rectangle(left, r.Y, r.Right - side - left, row), Color.White, f);
            TextRenderer.DrawText(e.Graphics, h.Window.Loose ? "Desktop" : h.Window.Model.Title, small, new Rectangle(r.Right - side, r.Y, side - gap, row), Color.FromArgb(170, 180, 195), f | TextFormatFlags.Right);
        }

        void OpenPicked()
        {
            Hit h = list.SelectedItem as Hit;
            if (h == null) return;
            Shell.Open(h.Item.Path);
            mgr.EndPeek();
            Close();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            if (k == Keys.Escape) { Close(); return true; }
            if (k == Keys.Enter) { OpenPicked(); return true; }
            if ((k == Keys.Down || k == Keys.Up) && list.Items.Count > 0)
            {
                list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, list.SelectedIndex + (k == Keys.Down ? 1 : -1)));
                return true;
            }
            return base.ProcessCmdKey(ref msg, k);
        }
    }
}
