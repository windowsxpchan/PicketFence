using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PicketFence
{
    /// <summary>
    /// The text box that opens over a note while it is being written. A per-pixel-alpha fence can't hold child
    /// controls, so this floats above it. Every change goes straight to the note, so nothing is lost on a crash.
    /// </summary>
    internal sealed class NoteEditor : Form
    {
        readonly RichTextBox box = new RichTextBox();
        bool done;

        public NoteEditor(Rectangle at, string text, Font font, Color back, Color ink, int scroll, Point? click, Action<string> changed)
        {
            Text = "PicketFence note";
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            BackColor = back;
            box.BorderStyle = BorderStyle.None; box.Dock = DockStyle.Fill; box.BackColor = back; box.ForeColor = ink; box.Font = font;
            box.DetectUrls = false; box.AcceptsTab = true; box.HideSelection = false; box.MaxLength = Notes.MaxLength;
            box.ScrollBars = RichTextBoxScrollBars.Vertical; box.AccessibleName = "Note text";
            Controls.Add(box);
            Bounds = at;
            box.Text = text;
            box.TextChanged += delegate { changed(Notes.Clean(box.Text)); };
            Shown += delegate
            {
                Activate(); box.Focus();
                NativePoint p = new NativePoint(); p.Y = scroll;
                SendMessage(box.Handle, 0x4DE, IntPtr.Zero, ref p); // EM_SETSCROLLPOS
                box.Select(click == null ? box.TextLength : CaretAt(box.PointToClient(click.Value)), 0);
                if (click == null) box.ScrollToCaret();
            };
            Deactivate += delegate { Finish(); };
        }

        int CaretAt(Point p)
        {
            int n = box.TextLength;
            if (n == 0) return 0;
            int i = box.GetCharIndexFromPosition(p);
            // It never reports the position after the last character.
            Point last = box.GetPositionFromCharIndex(n);
            return i >= n - 1 && (p.X >= last.X - 3 || p.Y > last.Y + box.Font.Height) ? n : i;
        }

        /// <summary>Types into the note as if from the keyboard, so it can be undone.</summary>
        public void Insert(string text) { if (!string.IsNullOrEmpty(text)) box.SelectedText = text; }
        public void Append(string text) { box.Select(box.TextLength, 0); Insert(text); }

        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            if (k == Keys.Escape) { Finish(); return true; }
            // Plain text only: no fonts, colours or pictures from the clipboard.
            if (k == (Keys.Control | Keys.V) || k == (Keys.Shift | Keys.Insert)) { Insert(ClipText()); return true; }
            // RichTextBox formatting shortcuts would be thrown away on save.
            if (k == (Keys.Control | Keys.E) || k == (Keys.Control | Keys.R) || k == (Keys.Control | Keys.L) || k == (Keys.Control | Keys.J)) return true;
            return base.ProcessCmdKey(ref msg, k);
        }

        public static string ClipText()
        {
            try { return Clipboard.ContainsText() ? Notes.Clean(Clipboard.GetText()) : ""; }
            catch (ExternalException ex) { Log.Write("Clipboard busy", ex); return ""; }
        }

        void Finish()
        {
            if (done || !IsHandleCreated) return;
            done = true;
            BeginInvoke(new MethodInvoker(Close));
        }

        [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; }
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, ref NativePoint p);
    }
}
