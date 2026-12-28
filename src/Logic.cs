using System;
using System.Text;
using System.Collections.Generic;
using System.Drawing;

namespace PicketFence
{
    public static class Notes
    {
        public const int MaxLength = 50000;

        /// <summary>Plain text that is safe to store as XML: Unix line ends, and none of the characters XML forbids.</summary>
        public static string Clean(string s)
        {
            s = s.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\v', '\n');
            StringBuilder b = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { b.Append(c).Append(s[++i]); continue; }
                if (char.IsSurrogate(c) || c > 0xFFFD || (c < ' ' && c != '\n' && c != '\t')) continue;
                b.Append(c);
            }
            return b.ToString();
        }
    }

    /// <summary>
    /// Fence rules: semicolon-separated wildcards and @groups, e.g. "@images; invoice*.pdf; !draft*".
    /// A leading ! excludes. The first fence whose rule matches wins.
    /// </summary>
    public static class Rules
    {
        static readonly Dictionary<string, string> groups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static Rules()
        {
            groups["@apps"] = "lnk url exe appref-ms msi bat cmd ps1";
            groups["@documents"] = "doc docx odt rtf txt md pdf xls xlsx csv ods ppt pptx odp epub one pages";
            groups["@images"] = "png jpg jpeg gif bmp tif tiff webp svg ico heic psd raw cr2 nef ai xcf";
            groups["@media"] = "mp3 wav flac ogg m4a wma aac mp4 mkv avi mov wmv webm m4v mpg mpeg";
            groups["@archives"] = "zip rar 7z tar gz bz2 xz iso cab";
            groups["@code"] = "cs c cpp h py js ts html css json xml yml yaml java go rs sh sql ini cfg";
        }

        public static bool Matches(string rule, string fileName, bool isFolder)
        {
            if (string.IsNullOrEmpty(rule)) return false;
            bool hit = false;
            foreach (string raw in rule.Split(';'))
            {
                string p = raw.Trim();
                if (p.Length == 0) continue;
                bool not = p[0] == '!';
                if (not) p = p.Substring(1).Trim();
                if (!One(p, fileName, isFolder)) continue;
                if (not) return false;
                hit = true;
            }
            return hit;
        }

        static bool One(string p, string name, bool isFolder)
        {
            if (string.Equals(p, "@folders", StringComparison.OrdinalIgnoreCase)) return isFolder;
            string exts;
            if (groups.TryGetValue(p, out exts))
            {
                if (isFolder) return false;
                int dot = name.LastIndexOf('.');
                return dot >= 0 && Array.IndexOf(exts.Split(' '), name.Substring(dot + 1).ToLowerInvariant()) >= 0;
            }
            return Wildcard(p, name);
        }

        /// <summary>Case-insensitive * and ? match, linear backtracking so no pattern can blow up.</summary>
        public static bool Wildcard(string p, string s)
        {
            int i = 0, j = 0, star = -1, mark = 0;
            while (i < s.Length)
            {
                if (j < p.Length && p[j] == '*') { star = j++; mark = i; }
                else if (j < p.Length && (p[j] == '?' || char.ToUpperInvariant(p[j]) == char.ToUpperInvariant(s[i]))) { i++; j++; }
                else if (star >= 0) { j = star + 1; i = ++mark; }
                else return false;
            }
            while (j < p.Length && p[j] == '*') j++;
            return j == p.Length;
        }
    }

    public static class Finder
    {
        /// <summary>Lower is better; -1 means no match. Start of name, then start of a word, then anywhere, then scattered words.</summary>
        public static int Rank(string query, string name)
        {
            query = query.Trim();
            if (query.Length == 0 || name == null) return -1;
            int at = name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
            if (at == 0) return 0;
            for (int i = at; i > 0; i = i + 1 < name.Length ? name.IndexOf(query, i + 1, StringComparison.CurrentCultureIgnoreCase) : -1)
                if (!char.IsLetterOrDigit(name[i - 1])) return 1;
            if (at > 0) return 2;
            foreach (string word in query.Split(' '))
                if (word.Length > 0 && name.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) < 0) return -1;
            return 3;
        }
    }

    public static class ReleaseInfo
    {
        /// <summary>Reads the version out of GitHub's release description, or null if there isn't a sensible one.</summary>
        public static Version Parse(string json)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(json ?? "", "\"tag_name\"\\s*:\\s*\"v?(\\d{1,5})\\.(\\d{1,5})(?:\\.(\\d{1,5}))?\"");
            if (!m.Success) return null;
            return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
        }

        public static bool IsNewer(Version latest, Version mine)
        {
            return latest != null && latest > new Version(mine.Major, mine.Minor, Math.Max(0, mine.Build));
        }
    }

    public static class Geometry
    {
        /// <summary>Nudges a moving rectangle so its edges line up with nearby edges.</summary>
        public static Rectangle SnapMove(Rectangle r, IList<Rectangle> fences, IList<Rectangle> screens, int reach, int gap)
        {
            int dx = Best(new int[] { r.Left, r.Right }, Lines(r, fences, screens, true, gap), reach);
            int dy = Best(new int[] { r.Top, r.Bottom }, Lines(r, fences, screens, false, gap), reach);
            r.Offset(dx, dy);
            return r;
        }

        /// <summary>Snaps only the dragged edges. Edges are a combination of L, T, R and B.</summary>
        public static Rectangle SnapSize(Rectangle r, string edges, IList<Rectangle> fences, IList<Rectangle> screens, int reach, int gap)
        {
            int l = r.Left, t = r.Top, rt = r.Right, b = r.Bottom;
            List<int>[] v = Lines(r, fences, screens, true, gap), h = Lines(r, fences, screens, false, gap);
            if (edges.IndexOf('L') >= 0) l += Best(new int[] { l, int.MinValue }, v, reach);
            if (edges.IndexOf('R') >= 0) rt += Best(new int[] { int.MinValue, rt }, v, reach);
            if (edges.IndexOf('T') >= 0) t += Best(new int[] { t, int.MinValue }, h, reach);
            if (edges.IndexOf('B') >= 0) b += Best(new int[] { int.MinValue, b }, h, reach);
            return Rectangle.FromLTRB(l, t, rt, b);
        }

        // [0] = targets for the near (left/top) edge, [1] = targets for the far (right/bottom) edge.
        static List<int>[] Lines(Rectangle r, IList<Rectangle> fences, IList<Rectangle> screens, bool x, int gap)
        {
            List<int> near = new List<int>(), far = new List<int>();
            foreach (Rectangle s in screens)
            {
                int a = x ? s.Left : s.Top, z = x ? s.Right : s.Bottom;
                near.Add(a); near.Add(a + gap); far.Add(z); far.Add(z - gap);
            }
            foreach (Rectangle f in fences)
            {
                // Only fences that are roughly alongside should attract.
                bool close = x ? r.Top <= f.Bottom + 60 && f.Top <= r.Bottom + 60 : r.Left <= f.Right + 60 && f.Left <= r.Right + 60;
                if (!close) continue;
                int a = x ? f.Left : f.Top, z = x ? f.Right : f.Bottom;
                near.Add(a); near.Add(z + gap); far.Add(z); far.Add(a - gap);
            }
            return new List<int>[] { near, far };
        }

        static int Best(int[] edge, List<int>[] targets, int reach)
        {
            int best = 0, dist = reach + 1;
            for (int e = 0; e < 2; e++)
            {
                if (edge[e] == int.MinValue) continue;
                foreach (int t in targets[e])
                {
                    int d = Math.Abs(t - edge[e]);
                    if (d < dist) { dist = d; best = t - edge[e]; }
                }
            }
            return best;
        }

        /// <summary>Keeps a rectangle on whichever screen it overlaps most, or the nearest one.</summary>
        public static Rectangle Clamp(Rectangle r, IList<Rectangle> screens)
        {
            if (screens.Count == 0) return r;
            Rectangle best = screens[0]; long score = long.MinValue;
            foreach (Rectangle s in screens)
            {
                Rectangle i = Rectangle.Intersect(r, s);
                long v = (long)i.Width * i.Height;
                if (v == 0)
                {
                    long dx = (r.Left + r.Right) / 2 - (s.Left + s.Right) / 2, dy = (r.Top + r.Bottom) / 2 - (s.Top + s.Bottom) / 2;
                    v = -(dx * dx + dy * dy);
                }
                if (v > score) { score = v; best = s; }
            }
            r.Width = Math.Min(r.Width, best.Width); r.Height = Math.Min(r.Height, best.Height);
            r.X = Math.Max(best.Left, Math.Min(r.X, best.Right - r.Width));
            r.Y = Math.Max(best.Top, Math.Min(r.Y, best.Bottom - r.Height));
            return r;
        }

        /// <summary>
        /// Lays loose icons on each screen's grid. Icons with a spot take the nearest free cell to it, earlier ones first;
        /// the rest fill free columns from the top left, keeping clear of the areas to avoid.
        /// </summary>
        public static Rectangle[] PlaceIcons(Point?[] spots, Size cell, IList<Rectangle> areas, IList<Rectangle> avoid)
        {
            List<Rectangle> free = new List<Rectangle>();
            foreach (Rectangle a in areas)
            {
                // Spread the leftover space between cells so the grid reaches both edges, as Explorer's does.
                int cols = a.Width / cell.Width, rows = a.Height / cell.Height;
                for (int x = 0; x < cols; x++)
                    for (int y = 0; y < rows; y++)
                        free.Add(new Rectangle(a.Left + (cols > 1 ? x * (a.Width - cell.Width) / (cols - 1) : 0), a.Top + (rows > 1 ? y * (a.Height - cell.Height) / (rows - 1) : 0), cell.Width, cell.Height));
            }
            Rectangle[] result = new Rectangle[spots.Length];
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < spots.Length; i++)
                {
                    if (spots[i].HasValue != (pass == 0)) continue;
                    int best = -1; long dist = long.MaxValue;
                    for (int k = 0; k < free.Count; k++)
                    {
                        if (pass == 0)
                        {
                            long dx = free[k].X - spots[i].Value.X, dy = free[k].Y - spots[i].Value.Y, d = dx * dx + dy * dy;
                            if (d < dist) { dist = d; best = k; }
                            continue;
                        }
                        if (best < 0) best = k; // better under a fence than nowhere
                        bool clear = true;
                        foreach (Rectangle r in avoid) if (r.IntersectsWith(free[k])) { clear = false; break; }
                        if (clear) { best = k; break; }
                    }
                    if (best >= 0) { result[i] = free[best]; free.RemoveAt(best); }
                    else result[i] = new Rectangle(areas.Count > 0 ? areas[0].Location : Point.Empty, cell); // more icons than room
                }
            return result;
        }

        /// <summary>First gap, scanning down then right, that fits the size without touching anything taken.</summary>
        public static Rectangle FindSpace(Size size, IList<Rectangle> taken, Rectangle area, int gap)
        {
            size.Width = Math.Min(size.Width, area.Width - 2 * gap); size.Height = Math.Min(size.Height, area.Height - 2 * gap);
            List<int> xs = new List<int>(), ys = new List<int>();
            xs.Add(area.Left + gap); ys.Add(area.Top + gap);
            foreach (Rectangle t in taken) { xs.Add(t.Right + gap); ys.Add(t.Bottom + gap); }
            xs.Sort(); ys.Sort();
            foreach (int x in xs)
                foreach (int y in ys)
                {
                    Rectangle r = new Rectangle(x, y, size.Width, size.Height);
                    if (r.Left < area.Left || r.Top < area.Top || r.Right > area.Right - gap || r.Bottom > area.Bottom - gap) continue;
                    bool clear = true;
                    foreach (Rectangle t in taken) if (t.IntersectsWith(r)) { clear = false; break; }
                    if (clear) return r;
                }
            int n = taken.Count % 8;
            return new Rectangle(area.Left + gap + n * 28, area.Top + gap + n * 28, size.Width, size.Height);
        }
    }
}
