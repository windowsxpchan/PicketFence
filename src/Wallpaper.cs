using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PicketFence
{
    /// <summary>
    /// A small blurred copy of the wallpaper for each screen. Painting that behind a fence gives frosted glass
    /// on every Windows version, with no dependency on Aero, acrylic or the compositor.
    /// </summary>
    internal sealed class Wallpaper
    {
        const int Shrink = 12;
        /// <summary>Set by --wallpaper.</summary>
        public static string Override;

        readonly Dictionary<Rectangle, Bitmap> blurred = new Dictionary<Rectangle, Bitmap>();
        string signature = "";

        /// <summary>Rebuilds if the wallpaper or screens changed; returns true when they did.</summary>
        public bool Refresh()
        {
            Dictionary<Rectangle, string> paths = Paths();
            string style = Reg("WallpaperStyle", "10"), tile = Reg("TileWallpaper", "0");
            StringBuilder sb = new StringBuilder(style + tile + SystemColors.Desktop.ToArgb());
            foreach (KeyValuePair<Rectangle, string> p in paths)
                sb.Append('|').Append(p.Key).Append(p.Value).Append(File.Exists(p.Value) ? File.GetLastWriteTimeUtc(p.Value).Ticks : 0);
            if (sb.ToString() == signature) return false;
            signature = sb.ToString();
            foreach (Bitmap b in blurred.Values) b.Dispose();
            blurred.Clear();
            foreach (KeyValuePair<Rectangle, string> p in paths) blurred[p.Key] = Build(p.Key, p.Value, style, tile == "1");
            return true;
        }

        static string Reg(string name, string fallback)
        {
            if (Override != null) return fallback;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
            {
                object v = k == null ? null : k.GetValue(name);
                return v == null ? fallback : v.ToString();
            }
        }

        static Dictionary<Rectangle, string> Paths()
        {
            Dictionary<Rectangle, string> map = new Dictionary<Rectangle, string>();
            StringBuilder sb = new StringBuilder(260);
            Native.SystemParametersInfo(0x73, sb.Capacity, sb, 0); // SPI_GETDESKWALLPAPER
            string common = Override ?? sb.ToString();
            foreach (Screen s in Screen.AllScreens) map[s.Bounds] = common;
            if (Override != null || map.Count < 2 || Environment.OSVersion.Version < new Version(6, 2)) return map;
            object o = null;
            try
            {
                o = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C12C9CC5B")));
                IDesktopWallpaper w = (IDesktopWallpaper)o;
                uint n;
                w.GetMonitorDevicePathCount(out n);
                for (uint i = 0; i < n; i++)
                {
                    string id, path; Native.RECT r;
                    if (w.GetMonitorDevicePathAt(i, out id) != 0 || w.GetMonitorRECT(id, out r) != 0 || w.GetWallpaper(id, out path) != 0) continue;
                    Rectangle b = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
                    if (map.ContainsKey(b) && !string.IsNullOrEmpty(path)) map[b] = path;
                }
            }
            catch (Exception ex) { Log.Write("Per-monitor wallpaper unavailable", ex); }
            finally { if (o != null) Marshal.ReleaseComObject(o); }
            return map;
        }

        static Bitmap Build(Rectangle screen, string path, string style, bool tile)
        {
            Bitmap b = new Bitmap(Math.Max(8, screen.Width / Shrink), Math.Max(8, screen.Height / Shrink), PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.Clear(SystemColors.Desktop);
                try
                {
                    if (!string.IsNullOrEmpty(path) && File.Exists(path))
                        using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(path))) // never hold the user's file open
                        using (Image img = Image.FromStream(ms))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.ScaleTransform(b.Width / (float)screen.Width, b.Height / (float)screen.Height);
                            Paint(g, img, screen, style, tile);
                        }
                }
                catch (Exception ex) { Log.Write("Could not read the wallpaper", ex); }
            }
            Blur(b, 2); Blur(b, 2);
            return b;
        }

        static void Paint(Graphics g, Image img, Rectangle screen, string style, bool tile)
        {
            float w = screen.Width, h = screen.Height, ox = 0, oy = 0;
            if (tile)
            {
                for (float y = 0; y < h; y += img.Height) for (float x = 0; x < w; x += img.Width) g.DrawImage(img, x, y, img.Width, img.Height);
                return;
            }
            if (style == "22") // one picture spanning every monitor
            {
                Rectangle v = SystemInformation.VirtualScreen;
                ox = v.X - screen.X; oy = v.Y - screen.Y; w = v.Width; h = v.Height;
            }
            float sx = w / img.Width, sy = h / img.Height, k = 1;
            if (style == "2") { g.DrawImage(img, 0, 0, w, h); return; }
            if (style == "6") k = Math.Min(sx, sy);
            else if (style != "0") k = Math.Max(sx, sy);
            float iw = img.Width * k, ih = img.Height * k;
            g.DrawImage(img, ox + (w - iw) / 2, oy + (h - ih) / 2, iw, ih);
        }

        static void Blur(Bitmap b, int radius)
        {
            int w = b.Width, h = b.Height;
            BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            int[] a = new int[w * h], t = new int[w * h];
            Marshal.Copy(d.Scan0, a, 0, a.Length);
            Pass(a, t, w, h, 1, w, radius);
            Pass(t, a, h, w, w, 1, radius);
            Marshal.Copy(a, 0, d.Scan0, a.Length);
            b.UnlockBits(d);
        }

        static void Pass(int[] src, int[] dst, int len, int lines, int step, int stride, int radius)
        {
            int n = radius * 2 + 1;
            for (int l = 0; l < lines; l++)
                for (int i = 0; i < len; i++)
                {
                    int r = 0, g = 0, b = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int p = src[l * stride + Math.Max(0, Math.Min(len - 1, i + k)) * step];
                        r += (p >> 16) & 255; g += (p >> 8) & 255; b += p & 255;
                    }
                    dst[l * stride + i * step] = unchecked((int)0xFF000000) | (r / n) << 16 | (g / n) << 8 | (b / n);
                }
        }

        /// <summary>Draws the blurred wallpaper that lies behind an area of the desktop.</summary>
        public void Draw(Graphics g, Rectangle area)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            using (ImageAttributes ia = new ImageAttributes())
            {
                ia.SetWrapMode(WrapMode.TileFlipXY);
                foreach (KeyValuePair<Rectangle, Bitmap> p in blurred)
                {
                    Rectangle hit = Rectangle.Intersect(p.Key, area);
                    if (hit.Width <= 0 || hit.Height <= 0) continue;
                    float kx = p.Value.Width / (float)p.Key.Width, ky = p.Value.Height / (float)p.Key.Height;
                    g.DrawImage(p.Value, new Rectangle(hit.X - area.X, hit.Y - area.Y, hit.Width, hit.Height),
                        (hit.X - p.Key.X) * kx, (hit.Y - p.Key.Y) * ky, hit.Width * kx, hit.Height * ky, GraphicsUnit.Pixel, ia);
                }
            }
        }
    }
}
