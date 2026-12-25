// Paints Glide's icon in every size that Windows asks for. Run make-icon.cmd.
//
// The mark: a body of Glide's paint, and through it the way Glide moves, a curve that leaves slowly, hurries in the
// middle and arrives slowly. The smaller the picture, the wider that gap and the less there is besides it.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

static class GlideIcon
{
    // Everything is measured in hundredths of the picture.
    struct Shape { public double Width, Height, Corner, Low, Gap, Past, Steep, Round; }

    static readonly int[] Sizes = { 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 128, 256 };

    static Shape For(int size)
    {
        if (size <= 20) return new Shape { Width = 98, Height = 94, Corner = 30, Low = 70, Gap = 12, Past = 0, Steep = .56, Round = 7 };
        if (size <= 40) return new Shape { Width = 92, Height = 90, Corner = 30, Low = 70, Gap = 10.5, Past = 1.5, Steep = .60, Round = 8 };
        if (size <= 64) return new Shape { Width = 89, Height = 88, Corner = 30, Low = 70, Gap = 9.5, Past = 2.5, Steep = .62, Round = 9 };
        return new Shape { Width = 86, Height = 85, Corner = 30, Low = 69.5, Gap = 8.5, Past = 3, Steep = .63, Round = 9 };
    }

    static readonly int[] Upper = { 0xB4E0FD, 0x8DBCF8, 0x4C88E0 }, Lower = { 0x3D7EE0, 0x2459B4, 0x12336F };

    // ----- shapes, as the distance to their edge, positive inside -----

    static double Outer(double x, double y, Shape s)
    {
        const double n = 2.6; // a little squarer than a circle
        double qx = Math.Abs(x - 50) - s.Width / 2 + s.Corner, qy = Math.Abs(y - 50) - s.Height / 2 + s.Corner;
        double corner = Math.Pow(Math.Pow(Math.Max(0, qx), n) + Math.Pow(Math.Max(0, qy), n), 1 / n);
        return s.Corner - (corner + Math.Min(0, Math.Max(qx, qy)));
    }

    /// <summary>Two edges that meet in a round corner.</summary>
    static double Both(double a, double b, double round)
    {
        double u = Math.Max(0, round - a), v = Math.Max(0, round - b);
        return Math.Min(Math.Min(a, b), round - Math.Sqrt(u * u + v * v));
    }

    static PointF[] Curve(Shape s)
    {
        double from = 50 - s.Width / 2 - 12, to = 50 + s.Width / 2 + 12, a = from + (to - from) * s.Steep, b = to - (to - from) * s.Steep;
        return Enumerable.Range(0, 201).Select(i =>
        {
            double t = i / 200.0, u = 1 - t;
            return new PointF((float)(u * u * u * from + 3 * u * u * t * a + 3 * u * t * t * b + t * t * t * to),
                (float)(u * u * u * s.Low + 3 * u * u * t * s.Low + 3 * u * t * t * (100 - s.Low) + t * t * t * (100 - s.Low)));
        }).ToArray();
    }

    /// <summary>The distance to the curve, positive above it.</summary>
    static double Above(PointF[] c, double x, double y)
    {
        double best = double.MaxValue;
        int at = 0;
        for (int i = 0; i < c.Length - 1; i++)
        {
            double dx = c[i + 1].X - c[i].X, dy = c[i + 1].Y - c[i].Y, t = Math.Max(0, Math.Min(1, ((x - c[i].X) * dx + (y - c[i].Y) * dy) / (dx * dx + dy * dy)));
            double ex = c[i].X + dx * t - x, ey = c[i].Y + dy * t - y, d = ex * ex + ey * ey;
            if (d < best) { best = d; at = i; }
        }
        double side = (c[at + 1].X - (double)c[at].X) * (y - c[at].Y) - (c[at + 1].Y - (double)c[at].Y) * (x - c[at].X);
        return Math.Sqrt(best) * (side < 0 ? 1 : -1);
    }

    // ----- paint -----

    static double Smooth(double a, double b, double v) { v = Math.Max(0, Math.Min(1, (v - a) / (b - a))); return v * v * (3 - 2 * v); }

    static double Grain(int x, int y)
    {
        unchecked { uint h = (uint)(x * 374761393 + y * 668265263); h = (h ^ (h >> 13)) * 1274126177; return ((h ^ (h >> 16)) & 0xffffff) / (double)0x1000000; }
    }

    static double[] Colour(int[] paint, double t)
    {
        double m = Smooth(0, .5, t), n = Smooth(.45, 1, t);
        return new[] { 16, 8, 0 }.Select(s =>
        {
            double a = (paint[0] >> s & 255) / 255.0, b = (paint[1] >> s & 255) / 255.0, c = (paint[2] >> s & 255) / 255.0, ab = a + (b - a) * m;
            return ab + (c - ab) * n;
        }).ToArray();
    }

    static Bitmap Paint(int size)
    {
        Shape s = For(size);
        PointF[] curve = Curve(s);
        double unit = 100.0 / size;
        bool grainy = size >= 64; // smaller than that, grain is only dirt
        var px = new int[size * size];
        Parallel.For(0, size, new ParallelOptions { MaxDegreeOfParallelism = 6 }, iy =>
        {
            for (int ix = 0; ix < size; ix++)
            {
                double x = (ix + .5) * unit, y = (iy + .5) * unit, r = 0, g = 0, b = 0, alpha = 0;
                for (int half = 0; half < 2; half++)
                {
                    double way = half == 0 ? 1 : -1, past = s.Past * way;
                    // Both halves have moved a little past each other.
                    Func<double, double, double> inside = (px1, py1) => Both(Outer(px1 - past, py1, s), way * Above(curve, px1, py1) - s.Gap / 2, s.Round);
                    double d = inside(x, y), cover = Math.Max(0, Math.Min(1, d / unit + .5));
                    // The haze: the same paint in fine flecks just outside the edge.
                    if (grainy && cover < 1 && d > -3 && Grain(ix + half * 91, iy) < .42 * Math.Exp(d * 1.25)) cover = Math.Max(cover, .45);
                    if (cover <= 0) continue;

                    double nx = (x - (50 - s.Width / 2 + past)) / s.Width, ny = (y - (50 - s.Height / 2 + half * s.Height * .15)) / (s.Height * .85);
                    double hx = Math.Min(16, inside(x + 1.2, y)) - Math.Min(16, inside(x - 1.2, y)), hy = Math.Min(16, inside(x, y + 1.2)) - Math.Min(16, inside(x, y - 1.2));
                    // Light from the upper left, only on the shoulder.
                    double shoulder = Math.Pow(Math.Max(0, 1 - Math.Max(0, d) / 15), 2), t = .10 + .30 * nx + .62 * ny + .34 * shoulder * (hx * -.45 + hy * -.9) / 2.4;
                    if (grainy) t += (Grain(ix, iy + 7) - .5) * .13;
                    double[] c = Colour(half == 0 ? Upper : Lower, Math.Max(0, Math.Min(1, t)));
                    r = r * (1 - cover) + c[0] * cover; g = g * (1 - cover) + c[1] * cover; b = b * (1 - cover) + c[2] * cover;
                    alpha += cover * (1 - alpha);
                }
                if (alpha <= 0) continue;
                px[iy * size + ix] = (int)(alpha * 255 + .5) << 24 | (int)(Math.Min(1, r / alpha) * 255 + .5) << 16 | (int)(Math.Min(1, g / alpha) * 255 + .5) << 8 | (int)(Math.Min(1, b / alpha) * 255 + .5);
            }
        });
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        BitmapData data = bmp.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(px, 0, data.Scan0, px.Length);
        bmp.UnlockBits(data);
        return bmp;
    }

    // ----- the file -----

    static byte[] Entry(Bitmap b)
    {
        var m = new MemoryStream();
        int n = b.Width;
        if (n > 64) { b.Save(m, ImageFormat.Png); return m.ToArray(); }
        var w = new BinaryWriter(m);
        w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32); w.Write(0); w.Write(n * n * 4);
        for (int i = 0; i < 4; i++) w.Write(0);
        for (int y = n - 1; y >= 0; y--) for (int x = 0; x < n; x++) w.Write(b.GetPixel(x, y).ToArgb());
        for (int y = n - 1; y >= 0; y--)
        {
            var row = new byte[(n + 31) / 32 * 4];
            for (int x = 0; x < n; x++) if (b.GetPixel(x, y).A == 0) row[x / 8] |= (byte)(128 >> x % 8);
            w.Write(row);
        }
        return m.ToArray();
    }

    static void Main(string[] args)
    {
        var entries = Sizes.Select(s => Entry(Paint(s))).ToList();
        using (var w = new BinaryWriter(File.Create(args[0])))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)Sizes.Length);
            int at = 6 + 16 * Sizes.Length;
            for (int i = 0; i < Sizes.Length; i++)
            {
                w.Write((byte)(Sizes[i] & 255)); w.Write((byte)(Sizes[i] & 255)); w.Write((short)0); w.Write((short)1); w.Write((short)32);
                w.Write(entries[i].Length); w.Write(at);
                at += entries[i].Length;
            }
            foreach (byte[] e in entries) w.Write(e);
        }
        if (args.Length > 1) using (Bitmap big = Paint(512)) big.Save(args[1]);
    }
}