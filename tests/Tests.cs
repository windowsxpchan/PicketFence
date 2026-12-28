using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;

namespace PicketFence
{
    /// <summary>Dependency-free tests for everything that doesn't need a desktop. Exit code is the failure count.</summary>
    internal static class Tests
    {
        static int failed, passed;
        static void Is(object want, object got, string what)
        {
            if (Equals(want, got)) { passed++; return; }
            failed++;
            Console.WriteLine("FAIL " + what + ": expected " + want + ", got " + got);
        }

        static int Main()
        {
            RuleTests(); HistoryTests(); FinderTests(); UpdateTests(); GeometryTests(); AssignTests(); TabTests(); NoteTests(); StoreTests();
            Console.WriteLine(passed + " passed, " + failed + " failed (CLR " + Environment.Version + ")");
            return failed;
        }

        static void RuleTests()
        {
            Is(true, Rules.Matches("*.pdf", "Report.PDF", false), "wildcard ignores case");
            Is(true, Rules.Matches("@images; invoice*", "Invoice 12.docx", false), "second pattern");
            Is(false, Rules.Matches("*.pdf; !draft*", "draft one.pdf", false), "exclusion");
            Is(false, Rules.Matches("!draft*; *.pdf", "draft one.pdf", false), "exclusion works in any order");
            Is(true, Rules.Matches("@folders", "Stuff", true), "folder group");
            Is(false, Rules.Matches("@folders", "Stuff", false), "folder group skips files");
            Is(false, Rules.Matches("@images", "holiday.png", true), "a folder named like an image is no image");
            Is(false, Rules.Matches("", "x", false), "empty rule");
            Is(false, Rules.Matches(" ; ;", "x", false), "blank patterns");
            Is(true, Rules.Wildcard("a?c*z", "abc--z"), "question mark");
            Is(false, Rules.Wildcard("a?c", "ac"), "question mark needs a character");
            DateTime t = DateTime.UtcNow;
            Rules.Wildcard("*a*a*a*a*a*a*a*a*a*b", new string('a', 5000));
            Is(true, (DateTime.UtcNow - t).TotalSeconds < 1, "pathological pattern stays fast");
        }

        static void HistoryTests()
        {
            Config c = new Config(); c.Normalise();
            Fence f = new Fence(); f.Title = "one"; c.Fences.Add(f); c.Assign("a", f, -1);
            History h = new History();
            Is(false, h.Undo(c), "nothing to undo");
            h.Record(c, "remove fence");
            c.Fences.Remove(f); c.Assign("a", c.Inbox, -1); c.DefaultColor = "#123456";
            Is("remove fence", h.NextUndo, "names the step");
            Is(true, h.Undo(c), "undo");
            Is("one", c.OwnerOf("a").Title, "fence and its icon come back");
            Is("#123456", c.DefaultColor, "settings are left alone");
            Is(true, h.Redo(c), "redo");
            Is(true, c.OwnerOf("a").Inbox, "redo removes it again");
            h.Renamed("a", "b"); c.Rename("a", "b"); h.Undo(c);
            Is("one", c.OwnerOf("b").Title, "undo follows files renamed since");
            h.Record(c, "x");
            Is(null, h.NextRedo, "a new change clears redo");
            for (int i = 0; i < 80; i++) h.Record(c, "x");
            int n = 0; while (h.Undo(c)) n++;
            Is(50, n, "history is capped");
        }

        static void FinderTests()
        {
            Is(0, Finder.Rank("cal", "Calculator"), "start of name");
            Is(1, Finder.Rank("map", "Character Map"), "start of word");
            Is(1, Finder.Rank("a", "ba a"), "later word start beats an earlier middle match");
            Is(2, Finder.Rank("lat", "Calculator"), "middle");
            Is(3, Finder.Rank("quote fence", "Fence quotes"), "words in any order");
            Is(-1, Finder.Rank("zebra", "Calculator"), "no match");
            Is(-1, Finder.Rank("  ", "Calculator"), "blank query");
        }

        static void UpdateTests()
        {
            Is(new Version(1, 4, 0), ReleaseInfo.Parse("{\"id\":1,\"tag_name\": \"v1.4.0\",\"name\":\"x\"}"), "reads the tag");
            Is(new Version(2, 0, 0), ReleaseInfo.Parse("{\"tag_name\":\"2.0\"}"), "short tag");
            Is(null, ReleaseInfo.Parse("{\"message\":\"rate limited\"}"), "no tag");
            Is(null, ReleaseInfo.Parse("{\"tag_name\":\"v1.4.0-beta\"}"), "ignores odd tags");
            Is(true, ReleaseInfo.IsNewer(new Version(1, 10, 0), new Version(1, 9, 0, 0)), "numeric, not alphabetic");
            Is(false, ReleaseInfo.IsNewer(new Version(1, 3, 0), new Version(1, 3, 0, 0)), "same version");
            Is(false, ReleaseInfo.IsNewer(null, new Version(1, 0)), "unreachable");
        }

        static void GeometryTests()
        {
            Rectangle screen = new Rectangle(0, 0, 1000, 800);
            Rectangle[] scr = { screen }, none = { };
            Is(new Rectangle(0, 100, 200, 200), Geometry.SnapMove(new Rectangle(3, 100, 200, 200), none, scr, 10, 8), "snap to screen edge");
            Is(new Rectangle(40, 100, 200, 200), Geometry.SnapMove(new Rectangle(40, 100, 200, 200), none, scr, 10, 8), "no snap out of reach");
            Is(new Rectangle(308, 100, 200, 200), Geometry.SnapMove(new Rectangle(312, 103, 200, 200), new Rectangle[] { new Rectangle(100, 100, 200, 200) }, scr, 10, 8), "snap beside a fence with a gap");
            Is(new Rectangle(100, 100, 292, 200), Geometry.SnapSize(new Rectangle(100, 100, 289, 200), "R", new Rectangle[] { new Rectangle(400, 100, 200, 200) }, scr, 10, 8), "resize snaps the dragged edge only");
            Is(new Rectangle(800, 600, 200, 200), Geometry.Clamp(new Rectangle(5000, 5000, 200, 200), scr), "clamp off-screen");
            Is(new Rectangle(0, 0, 1000, 800), Geometry.Clamp(new Rectangle(-50, -50, 4000, 4000), scr), "clamp oversized");
            Rectangle second = new Rectangle(1000, 0, 1000, 800);
            Is(new Rectangle(1200, 10, 200, 200), Geometry.Clamp(new Rectangle(1200, 10, 200, 200), new Rectangle[] { screen, second }), "stays on second screen");
            Rectangle a = Geometry.FindSpace(new Size(300, 300), none, screen, 10);
            Rectangle b = Geometry.FindSpace(new Size(300, 300), new Rectangle[] { a }, screen, 10);
            Rectangle c = Geometry.FindSpace(new Size(300, 300), new Rectangle[] { a, b }, screen, 10);
            Is(false, a.IntersectsWith(b) || a.IntersectsWith(c) || b.IntersectsWith(c), "found spaces do not overlap");
            Is(true, screen.Contains(a) && screen.Contains(b) && screen.Contains(c), "found spaces are on screen");
            Size cell = new Size(100, 100);
            Rectangle[] p = Geometry.PlaceIcons(new Point?[] { new Point(310, 290), new Point(305, 305), null, new Point(9000, 0) }, cell, scr, new Rectangle[] { new Rectangle(0, 0, 150, 800) });
            Is(new Rectangle(300, 300, 100, 100), p[0], "loose icon snaps to the nearest cell");
            Is(false, p[0] == p[1], "loose icons never stack");
            Is(new Rectangle(200, 0, 100, 100), p[2], "new icons keep clear of fences");
            Is(new Rectangle(900, 0, 100, 100), p[3], "icons from a missing monitor come back into view");
            Is(3, Geometry.PlaceIcons(new Point?[3], new Size(900, 700), scr, none).Length, "survives more icons than room");
        }

        static void AssignTests()
        {
            Config c = new Config(); c.Normalise();
            Fence f = new Fence(); c.Fences.Add(f);
            foreach (string s in new string[] { "a", "b", "c", "d" }) c.Assign(s, f, -1);
            c.Assign("a", f, 3);
            Is("b,c,a,d", string.Join(",", f.Items.ToArray()), "reorder forwards");
            c.Assign("d", f, 0);
            Is("d,b,c,a", string.Join(",", f.Items.ToArray()), "reorder backwards");
            c.Assign("B", c.Inbox, -1);
            Is(1, c.Inbox.Items.Count, "moves between fences ignoring case");
            Is(3, f.Items.Count, "leaves the old fence");
            c.Rename("c", "z");
            Is("d,z,a", string.Join(",", f.Items.ToArray()), "rename keeps its place");
            c.Rename("a", "A");
            Is(3, f.Items.Count, "case-only rename loses nothing");
            f.SetSpot("z", new Point(5, 6)); c.Rename("z", "y");
            Is(5, f.FindSpot("Y").X, "rename keeps an icon's spot");
        }

        static Fence Named(Config c, string id) { Fence f = new Fence(); f.Id = f.Title = id; c.Fences.Add(f); return f; }
        static string Order(Config c, Fence f) { string s = ""; foreach (Fence o in c.Tabs(f)) s += o.Id + (o.Front ? "*" : ""); return s; }

        static void TabTests()
        {
            Config c = new Config(); c.Normalise();
            Fence a = Named(c, "a"), x = Named(c, "x"), b = Named(c, "b"), d = Named(c, "d");
            a.Bounds = new Rectangle(1, 2, 300, 200); a.RolledUp = true; a.Remember("s");
            c.Stack(b, a);
            Is("ab*", Order(c, a), "the dropped fence becomes the front tab");
            Is(a.Bounds, b.Bounds, "and takes the stack's place");
            Is(true, b.RolledUp && b.FindPlacement("s").X == 1, "and its other shared state");
            Is(false, a.Showing, "the other tab is hidden");
            Is("x", Order(c, x), "a lone fence is its own only tab");
            c.Stack(x, d); c.Stack(d, a);
            Is("abd*x", Order(c, a), "stacks merge, keeping tab order");
            c.Stack(a, b); Is("abd*x", Order(c, a), "stacking within a stack does nothing");
            c.Stack(c.Inbox, a); Is(null, c.Inbox.Group, "the desktop can't be stacked");
            d.Bounds = new Rectangle(50, 60, 400, 300); c.ShareTabs();
            Is(d.Bounds, x.Bounds, "moving the front tab moves them all");
            a.FindPlacement("s").X = 99; Is(1, b.FindPlacement("s").X, "placements are copies");
            c.Unstack(d);
            Is("abx*", Order(c, a), "a neighbour takes over");
            Is(true, d.Showing && d.Group == null, "the separated tab stands alone");
            c.Unstack(a); c.Unstack(b);
            Is(true, x.Group == null && x.Showing, "the last tab is an ordinary fence again");
            a.Group = b.Group = "g"; d.Group = "lonely"; a.Front = b.Front = true; c.Normalise();
            Is("a*b", Order(c, a), "exactly one tab is at the front");
            Is(null, d.Group, "a stack of one is no stack");
            a.Front = b.Front = false; c.Normalise();
            Is("a*b", Order(c, a), "a stack always shows something");
        }

        static void NoteTests()
        {
            Is("a\nb\nc\nd\te", Notes.Clean("a\r\nb\rc\vd\te"), "line ends are unified");
            Is("ok" + "\U0001F600", Notes.Clean("o\0k\x1b\uffff\ud800\U0001F600"), "characters XML forbids are dropped, emoji kept");
            Config c = new Config(); c.Normalise();
            Fence n = Named(c, "n"); n.Note = ""; n.Items.Add("lost"); c.Normalise();
            Is(true, n.IsNote && n.Items.Count == 0, "an empty note is still a note, and holds no icons");
            n.Note = "  first\n\n<b>&\tend\n"; n.TextSize = 14;
            Fence r = c.Clone().Fences[1];
            Is(n.Note, r.Note, "text survives saving");
            Is(14, r.TextSize, "text size survives saving");
            Is(false, c.Clone().Inbox.IsNote, "other fences don't become notes");
            History h = new History();
            h.Record(c, "move fence"); n.X = 500; n.Note = "typed later";
            h.Undo(c);
            Is("typed later", c.Fences[1].Note, "undo never takes back writing");
            Is(false, c.Fences[1].X == 500, "but does take back the move");
            h.Record(c, "remove note"); c.Fences.RemoveAt(1); h.Undo(c);
            Is("typed later", c.Fences[1].Note, "a removed note comes back with its text");
        }

        static void StoreTests()
        {
            string dir = Path.Combine(Path.GetTempPath(), "PicketFenceTests-" + Guid.NewGuid().ToString("N"));
            try
            {
                Store s = new Store(dir);
                Config c = s.Load();
                Is(true, s.IsNew, "first run");
                Is(true, c.Inbox != null, "always an inbox");
                Fence f = new Fence(); f.Title = "Ünïcode & <tags>"; f.Rule = "@apps"; f.Items.Add(@"C:\x\y.lnk"); f.Bounds = new Rectangle(-900, 5, 300, 200); f.Remember("s1"); f.SetSpot("q", new Point(-7, 8));
                c.Fences.Add(f);
                s.Save(c); s.Save(c);
                Config r = s.Load();
                Is(false, s.IsNew, "second run");
                Is("Ünïcode & <tags>", r.Fences[1].Title, "title survives");
                Is(-900, r.Fences[1].FindPlacement("s1").X, "placement survives");
                Is(-7, r.Fences[1].FindSpot("q").X, "spots survive");
                Is(@"C:\x\y.lnk", r.Fences[1].Items[0], "items survive");
                File.WriteAllText(s.ConfigPath, "<Config><Fen");
                Is(2, s.Load().Fences.Count, "falls back to the backup when damaged");
                Is(true, File.Exists(s.ConfigPath + ".broken"), "keeps the damaged file");
                s.Snapshot(c, "a/b:c"); s.Snapshot(c, "a/b:c");
                Is(2, s.Snapshots().Length, "snapshots never overwrite");
                Config v1 = new Config(); v1.Version = 1; v1.Frosted = true; v1.Fences.Add(new Fence()); v1.Fences[0].Opacity = 62; v1.Normalise();
                Is(true, v1.Upgraded, "older layouts are flagged");
                Is(false, v1.Frosted, "1.0 layouts become see-through");
                Is(25, v1.Fences[0].Opacity, "1.0 default tint is lightened");
                v1.Frosted = true; v1.Normalise();
                Is(true, v1.Frosted, "choosing frosted glass afterwards sticks");
                r.Fences[0].Inbox = r.Fences[1].Inbox = true; r.Normalise();
                Is(true, r.Fences[0].Inbox && !r.Fences[1].Inbox, "only one inbox");
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
