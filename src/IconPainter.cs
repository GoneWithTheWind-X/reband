using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Reband
{
    /// <summary>
    /// The icons. The artwork is three vector drawings in assets\source (amber, green "5 GHz", grey), rendered by
    /// tools\render-icons.py to PNGs for every tray size and embedded in the .exe. This class picks the right
    /// picture for a state and size, adds the strike-through for "repair off", and writes the .ico.
    /// </summary>
    static class IconPainter
    {
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr handle);

        static readonly int[] EmbeddedSizes = { 16, 20, 24, 28, 32, 40, 48, 64, 128, 256 };

        // The named frames the tray uses.
        public static readonly string[] FrameNames =
        {
            "on5", "on24", "unknown", "offline", "gaveup",
            "retry0", "retry1", "retry2", "retry3", "drop1", "drop0", "ok1", "ok0",
            "on5-off", "on24-off", "offline-off"
        };

        /// <summary>Which drawing a frame uses.</summary>
        static string Artwork(string frame)
        {
            switch (frame)
            {
                case "on5": case "ok0": return "green";            // on 5 GHz
                case "ok1": return "green-lite";                    // pulse after a repair
                case "retry0": return "amber-0";                    // reconnecting: arcs light up one by one
                case "retry1": return "amber-1";
                case "retry2": return "amber-2";
                case "retry3": case "drop1": return "amber-3";      // a detected drop blinks amber / dim grey
                case "offline": case "drop0": return "grey-dim";    // not connected
                default: return "grey";                             // on 2.4 GHz, band unknown, gave up
            }
        }

        static string ResourceName(string artwork, int size) { return "Reband.icons." + artwork + "-" + size + ".png"; }

        /// <summary>One frame at the given pixel size: the embedded picture of exactly that size when there is one,
        /// otherwise the next larger one scaled down.</summary>
        public static Bitmap Frame(string name, int size)
        {
            bool off = name.EndsWith("-off", StringComparison.Ordinal);
            string artwork = Artwork(off ? name.Substring(0, name.Length - 4) : name);

            Assembly asm = Assembly.GetExecutingAssembly();
            int pick = -1;
            foreach (int s in EmbeddedSizes)
            {
                if (asm.GetManifestResourceInfo(ResourceName(artwork, s)) == null) continue;
                pick = s;
                if (s >= size) break;
            }
            if (pick < 0) throw new InvalidOperationException("Artwork is missing from the program: " + artwork);

            Bitmap result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            result.SetResolution(96f, 96f);           // keep pixel sizes independent of the screen scaling
            using (Stream stream = asm.GetManifestResourceStream(ResourceName(artwork, pick)))
            using (Bitmap source = new Bitmap(stream))
            using (Graphics g = Graphics.FromImage(result))
            using (ImageAttributes wrap = new ImageAttributes())
            {
                wrap.SetWrapMode(WrapMode.TileFlipXY);
                g.Clear(Color.Transparent);
                g.InterpolationMode = pick == size ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.DrawImage(source, new Rectangle(0, 0, size, size), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, wrap);
            }
            if (off) StrikeThrough(result);
            return result;
        }

        // "Repair off" / "card not supported": a white diagonal with a dark edge over the picture.
        static void StrikeThrough(Bitmap b)
        {
            float s = b.Width;
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                PointF a = new PointF(s * 0.20f, s * 0.17f), z = new PointF(s * 0.80f, s * 0.85f);
                using (Pen edge = new Pen(Color.FromArgb(215, 45, 45, 45), Math.Max(3.0f, s * 0.21f)))
                {
                    edge.StartCap = LineCap.Round; edge.EndCap = LineCap.Round;
                    g.DrawLine(edge, a, z);
                }
                using (Pen line = new Pen(Color.White, Math.Max(1.4f, s * 0.095f)))
                {
                    line.StartCap = LineCap.Round; line.EndCap = LineCap.Round;
                    g.DrawLine(line, a, z);
                }
            }
        }

        public static Icon ToIcon(Bitmap bitmap)
        {
            IntPtr h = bitmap.GetHicon();
            try { using (Icon borrowed = Icon.FromHandle(h)) return (Icon)borrowed.Clone(); }
            finally { DestroyIcon(h); }
        }

        public static Dictionary<string, Icon> BuildFrames(int size)
        {
            Dictionary<string, Icon> d = new Dictionary<string, Icon>();
            foreach (string name in FrameNames)
                using (Bitmap b = Frame(name, size)) d[name] = ToIcon(b);
            return d;
        }

        /// <summary>Writes the application icon (.ico) used for the .exe: plain 32-bit images, PNG for 256 px.</summary>
        public static void WriteAppIcon(string path)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
            List<byte[]> images = new List<byte[]>();
            foreach (int s in sizes)
                using (Bitmap b = Frame("on5", s)) images.Add(s >= 256 ? Png(b) : Dib(b));

            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using (BinaryWriter w = new BinaryWriter(File.Create(path)))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0);
                    w.Write((short)1); w.Write((short)32);
                    w.Write(images[i].Length); w.Write(offset);
                    offset += images[i].Length;
                }
                foreach (byte[] img in images) w.Write(img);
            }
        }

        static byte[] Png(Bitmap b)
        {
            using (MemoryStream ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); return ms.ToArray(); }
        }

        // Icon image as a device-independent bitmap: header, 32-bit pixels bottom-up, then an empty 1-bit mask.
        static byte[] Dib(Bitmap b)
        {
            int w = b.Width, h = b.Height;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                bw.Write(40); bw.Write(w); bw.Write(h * 2); bw.Write((short)1); bw.Write((short)32);
                bw.Write(0); bw.Write(w * h * 4); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
                BitmapData data = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    byte[] row = new byte[w * 4];
                    for (int y = h - 1; y >= 0; y--)
                    {
                        Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), row, 0, row.Length);
                        bw.Write(row);
                    }
                }
                finally { b.UnlockBits(data); }
                bw.Write(new byte[((w + 31) / 32) * 4 * h]);
                bw.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>Developer helper: overview pictures for the README and for checking the look at tray sizes.</summary>
        public static void ExportFrames(string dir)
        {
            Directory.CreateDirectory(dir);
            using (Bitmap b = Frame("on5", 256)) b.Save(Path.Combine(dir, "reband-256.png"), ImageFormat.Png);

            // Every frame at the actual tray sizes, on a light and a dark taskbar.
            int[] sizes = { 16, 20, 24, 28, 32 };
            int cell = 44;
            using (Bitmap sheet = new Bitmap(cell * FrameNames.Length, cell * sizes.Length * 2, PixelFormat.Format32bppArgb))
            {
                sheet.SetResolution(96f, 96f);
                using (Graphics g = Graphics.FromImage(sheet))
                {
                    g.Clear(Color.FromArgb(0xF3, 0xF3, 0xF3));
                    using (SolidBrush dark = new SolidBrush(Color.FromArgb(0x20, 0x20, 0x20)))
                        g.FillRectangle(dark, 0, cell * sizes.Length, sheet.Width, cell * sizes.Length);
                    for (int half = 0; half < 2; half++)
                        for (int r = 0; r < sizes.Length; r++)
                            for (int c = 0; c < FrameNames.Length; c++)
                                using (Bitmap b = Frame(FrameNames[c], sizes[r]))
                                    g.DrawImageUnscaled(b, c * cell + (cell - sizes[r]) / 2, (half * sizes.Length + r) * cell + (cell - sizes[r]) / 2);
                }
                sheet.Save(Path.Combine(dir, "tray-sizes.png"), ImageFormat.Png);
            }

            // README strip: the states a user sees, with captions.
            string[] show = { "on5", "retry1", "retry3", "on24", "offline", "on5-off" };
            string[] caption = { "On 5 GHz", "Reconnecting", "Reconnecting", "On 2.4 GHz", "Not connected", "Repair off" };
            int tile = 128, iconSize = 64;
            using (Bitmap strip = new Bitmap(tile * show.Length, 112, PixelFormat.Format32bppArgb))
            {
                strip.SetResolution(96f, 96f);
                using (Graphics g = Graphics.FromImage(strip))
                using (Font f = new Font("Segoe UI", 14f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (SolidBrush text = new SolidBrush(Color.FromArgb(0x7A, 0x82, 0x8C)))
                using (StringFormat center = new StringFormat())
                {
                    center.Alignment = StringAlignment.Center;
                    g.Clear(Color.Transparent);
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    for (int i = 0; i < show.Length; i++)
                    {
                        using (Bitmap b = Frame(show[i], iconSize)) g.DrawImageUnscaled(b, i * tile + (tile - iconSize) / 2, 8);
                        g.DrawString(caption[i], f, text, new RectangleF(i * tile, 82, tile, 24), center);
                    }
                }
                strip.Save(Path.Combine(dir, "states.png"), ImageFormat.Png);
            }
        }
    }
}
