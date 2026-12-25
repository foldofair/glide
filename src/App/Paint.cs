using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glide.Core;
using Drawing = Glide.Core.Drawing;

namespace Glide.App
{
    /// <summary>
    /// Glide's paint: a firm core and around it a haze of fine flecks, as from a spray can. Everything is worked out per
    /// pixel, in physical pixels, so it is equally sharp at any display scaling.
    /// </summary>
    public static class Paint
    {
        /// <summary>How far the haze can reach, in units of 1/96 inch.</summary>
        public const double BodyHaze = 18, LineHaze = 7;
        private const float Blur = 11, Grain = 0.8f;
        private const int Tile = 512;
        private static readonly float[] Fine = new float[Tile * Tile], Lump = new float[Tile * Tile];

        static Paint()
        {
            // On this thread alone: others could not use the class before this is done, and would wait forever.
            for (int y = 0; y < Tile; y++)
                for (int x = 0; x < Tile; x++)
                {
                    Fine[y * Tile + x] = Hash(x + 791, y + 791) - 0.5f;
                    Lump[y * Tile + x] = Speck((x + 700) * 0.62f + 31, (y + 700) * 0.62f + 31);
                }
        }

        private static float Fract(float v) { return v - (float)Math.Floor(v); }

        private static float Hash(float x, float y)
        {
            float a = Fract(x * 0.1031f), b = Fract(y * 0.1031f), c = a, dot = a * (b + 33.33f) + b * (c + 33.33f) + c * (a + 33.33f);
            return Fract((a + dot + b + dot) * (c + dot));
        }

        private static float Speck(float x, float y)
        {
            float ix = (float)Math.Floor(x), iy = (float)Math.Floor(y), fx = x - ix, fy = y - iy;
            fx *= fx * (3 - 2 * fx);
            fy *= fy * (3 - 2 * fy);
            return Mix(Mix(Hash(ix, iy), Hash(ix + 1, iy), fx), Mix(Hash(ix, iy + 1), Hash(ix + 1, iy + 1), fx), fy) - 0.5f;
        }

        private static float Mix(float a, float b, float t) { return a + (b - a) * t; }
        private static float Clamp(float v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
        private static float Smooth(float from, float to, float v) { float t = Clamp((v - from) / (to - from)); return t * t * (3 - 2 * t); }

        /// <summary>A colour between 0 and 1.</summary>
        private struct Rgb
        {
            public float R, G, B;
            public static Rgb Of(int c) { return new Rgb { R = (c >> 16 & 255) / 255f, G = (c >> 8 & 255) / 255f, B = (c & 255) / 255f }; }
            public Rgb To(Rgb o, float t) { return new Rgb { R = Mix(R, o.R, t), G = Mix(G, o.G, t), B = Mix(B, o.B, t) }; }
            public Rgb Plus(float v) { return new Rgb { R = R + v, G = G + v, B = B + v }; }
        }

        private static int Pixel(Rgb core, float solid, Rgb mist, float dust)
        {
            float a = solid + dust;
            return (int)(a * 255 + 0.5f) << 24 | (int)((Clamp(core.R) * solid + Clamp(mist.R) * dust) * 255 + 0.5f) << 16
                | (int)((Clamp(core.G) * solid + Clamp(mist.G) * dust) * 255 + 0.5f) << 8 | (int)((Clamp(core.B) * solid + Clamp(mist.B) * dust) * 255 + 0.5f);
        }

        /// <summary>Paints a rounded body. The rest of the buffer becomes clear.</summary>
        /// <param name="body">In pixels of the buffer.</param>
        /// <param name="unit">Physical pixels per 1/96 inch.</param>
        public static void Body(int[] to, int width, int height, Rect body, double corner, double unit, int colour)
        {
            Rgb one = Rgb.Of(colour), two, deep;
            if (colour == Colours.Bluebell) { two = Rgb.Of(0xACDCFC); deep = Rgb.Of(Colours.Dense); }
            else { two = one.To(Rgb.Of(Colours.White), 0.16f); deep = one.To(new Rgb(), 0.3f); }
            float u = (float)unit, hx = (float)body.Width / 2 / u, hy = (float)body.Height / 2 / u, cx = (float)body.X / u + hx, cy = (float)body.Y / u + hy;
            float room = Math.Min(hx, hy), r = Math.Min((float)corner, room), sx = Math.Max(hx, 24), sy = Math.Max(hy, 24);
            float big = Smooth(5, 24, room), soft = Math.Max(Math.Min(2.4f, room * 0.5f), 1.3f / u);
            float calm = Math.Min(1, 60 / Math.Max(room, 1)); // The unevenness grows with the body. Otherwise a large one looks cloudy.
            int ox = (int)(cx * u) & Tile - 1, oy = (int)(cy * u) & Tile - 1;
            Parallel.For(0, height, y =>
            {
                float py = (y + 0.5f) / u - cy, ay = Math.Abs(py) - hy + r, qy = py / sy;
                for (int x = 0; x < width; x++)
                {
                    int at = y * width + x;
                    float px = (x + 0.5f) / u - cx, ax = Math.Abs(px) - hx + r;
                    float d = (ax > 0 && ay > 0 ? (float)Math.Sqrt(ax * ax + ay * ay) : Math.Max(ax, ay)) - r;
                    if (d > BodyHaze) { to[at] = 0; continue; }
                    float qx = px / sx, far = (float)Math.Sqrt(px / hx * (px / hx) + py / hy * (py / hy));
                    int k = (y - oy & Tile - 1) * Tile + (x - ox & Tile - 1);
                    float bit = Fine[k], lump = Lump[k];
                    // Light falls in from the upper left and the colour gathers towards the lower right, a little unevenly.
                    float drift = (float)(Math.Sin((px * 0.021 + py * 0.013) * calm + 1.1) + Math.Sin((py * 0.027 - px * 0.012) * calm + 4));
                    float fall = Smooth(0, 1.2f, qx * 0.36f + qy * 0.4f + 0.5f + drift * 0.09f);
                    float core = Smooth(0, 1, 0.5f - 0.6084f * d / soft);
                    float reach = Math.Min(Blur, room + 1.5f) * Mix(0.7f, 1.3f, Smooth(-0.9f, 1.1f, qx * 0.45f + qy * 0.55f)) * Mix(1, 1.2f, Smooth(0.9f, 1.35f, far));
                    float thin = Clamp(1 - Math.Max(d, 0) / Math.Max(reach, 0.01f)), thick = 0.5f * (float)Math.Pow(thin, 2.2);
                    float dust = Clamp(thick * Mix(1, 2 * Clamp(0.5f + bit * 0.85f + lump * 0.6f), Grain));
                    // Paint gathers along the edge and in the shade. The middle, where the words are, stays calm.
                    float rimward = 1 - Smooth(0, Math.Min(12, room * 0.8f), -d), paint = (bit * 0.7f + lump * 0.9f) * Grain * big;
                    Rgb f = one.To(two, 1 - fall).To(deep, fall * fall * Mix(0.34f, 0.22f, 0) * 0.65f + rimward * rimward * 0.11f * fall);
                    f = f.Plus(paint * Mix(0.035f, 0.13f, Clamp(Math.Max(rimward * Mix(0.6f, 1, fall), fall * fall * 0.55f))));
                    to[at] = Pixel(f, core, f.To(deep, 0.08f), (1 - core) * dust);
                }
            });
        }

        /// <summary>Paints lines drawn by hand: clear in the middle, with a breath of flecks around them.</summary>
        /// <param name="lines">Points in pixels of the buffer, at most one pixel apart, each with half the width of the line there.</param>
        public static void Lines(int[] to, int width, int height, IEnumerable<Stroke> lines, double unit, int colour)
        {
            float u = (float)unit, reach = (float)(LineHaze * unit);
            var distance = new float[width * height];
            for (int i = 0; i < distance.Length; i++) distance[i] = float.MaxValue;
            foreach (Stroke line in lines)
                for (int n = 0; n < line.Points.Length; n++)
                {
                    float x = (float)line.Points[n].X - 0.5f, y = (float)line.Points[n].Y - 0.5f, half = line.Half[n], all = half + reach;
                    int l = Math.Max(0, (int)(x - all)), r = Math.Min(width - 1, (int)(x + all) + 1), t = Math.Max(0, (int)(y - all)), b = Math.Min(height - 1, (int)(y + all) + 1);
                    for (int j = t; j <= b; j++)
                        for (int i = l; i <= r; i++)
                        {
                            float d = (float)Math.Sqrt((i - x) * (i - x) + (j - y) * (j - y)) - half;
                            if (d < distance[j * width + i]) distance[j * width + i] = d;
                        }
                }
            Rgb main = Rgb.Of(colour), light = main.To(Rgb.Of(Colours.White), 0.3f);
            Parallel.For(0, height, y =>
            {
                for (int x = 0; x < width; x++)
                {
                    int at = y * width + x, k = (y & Tile - 1) * Tile + (x & Tile - 1);
                    float d = distance[at] / u;
                    if (d > LineHaze) { to[at] = 0; continue; }
                    float bit = Fine[k], lump = Lump[k];
                    // The edge is a little rough, like chalk on paper that has some tooth.
                    float core = Smooth(0, 1, 0.5f - 0.6084f * (d + (bit * 0.5f + lump * 0.7f) * 0.7f) / Math.Max(1.2f, 1.3f / u));
                    float air = Clamp(1 - Math.Max(d, 0) / 6.5f), dust = 0.34f * air * air * Mix(1, 2 * Clamp(0.5f + bit * 0.85f + lump * 0.6f), Grain);
                    to[at] = Pixel(main.Plus((bit * 0.5f + lump) * 0.09f), core, light, (1 - core) * dust);
                }
            });
        }

        /// <summary>
        /// Paints a whole window except for the sheets that lie in it, as if they had been masked while spraying: the
        /// paint gathers along their edges, and a few flecks get onto the paper. Every pixel is covered afterwards.
        /// </summary>
        /// <param name="sheets">In units of 1/96 inch. Those with a coat are lightly painted over as well.</param>
        /// <param name="part">Only this part of the picture has to be painted again, in pixels.</param>
        public static void Around(int[] to, int width, int height, Int32Rect part, IList<PaintedSheet> sheets, double corner, double unit, int paint, int light, int dense, int paper, int coat)
        {
            Rgb one = Rgb.Of(paint), two = Rgb.Of(light), deep = Rgb.Of(dense), bare = Rgb.Of(paper), thinCoat = Rgb.Of(coat);
            int n = sheets.Count;
            float u = (float)unit, w = width / u, h = height / u;
            var cx = new float[n]; var cy = new float[n]; var hx = new float[n]; var hy = new float[n]; var cr = new float[n]; var c = new float[n];
            for (int i = 0; i < n; i++)
            {
                Rect r = sheets[i].At;
                hx[i] = (float)r.Width / 2; hy[i] = (float)r.Height / 2; cx[i] = (float)r.X + hx[i]; cy[i] = (float)r.Y + hy[i];
                cr[i] = Math.Min((float)corner, Math.Min(hx[i], hy[i])); c[i] = (float)sheets[i].Coat;
            }
            // Two slow waves, taken apart into what depends on x and what depends on y.
            var wave = new float[4, width];
            for (int x = part.X; x < part.X + part.Width; x++)
            {
                double px = (x + 0.5) / u;
                wave[0, x] = (float)Math.Sin(px * 0.0085 + 1.1); wave[1, x] = (float)Math.Cos(px * 0.0085 + 1.1);
                wave[2, x] = (float)Math.Sin(4 - px * 0.0048); wave[3, x] = (float)Math.Cos(4 - px * 0.0048);
            }
            Parallel.For(part.Y, part.Y + part.Height, y =>
            {
                float py = (y + 0.5f) / u, s0 = (float)Math.Sin(py * 0.0052), c0 = (float)Math.Cos(py * 0.0052), s1 = (float)Math.Sin(py * 0.0108), c1 = (float)Math.Cos(py * 0.0108);
                for (int x = part.X; x < part.X + part.Width; x++)
                {
                    float px = (x + 0.5f) / u, d = -99, coated = 0;
                    for (int i = 0; i < n; i++)
                    {
                        if (hx[i] <= 0 || hy[i] <= 0) continue;
                        float ax = Math.Abs(px - cx[i]) - hx[i] + cr[i], ay = Math.Abs(py - cy[i]) - hy[i] + cr[i];
                        float inside = cr[i] - (ax > 0 && ay > 0 ? (float)Math.Sqrt(ax * ax + ay * ay) : Math.Max(ax, ay));
                        if (inside > d) { d = inside; coated = c[i]; }
                    }
                    int k = (y & Tile - 1) * Tile + (x & Tile - 1);
                    float bit = Fine[k], lump = Lump[k], flecks = (bit * 0.7f + lump * 0.9f) * Grain;
                    Rgb below = bare;
                    if (d > -3 && coated > 0) below = bare.To(thinCoat, coated).Plus(flecks * 0.028f * coated);
                    if (d > 12) { to[y * width + x] = Pixel(below, 1, below, 0); continue; }
                    float drift = wave[0, x] * c0 + wave[1, x] * s0 + s1 * wave[3, x] + c1 * wave[2, x];
                    float fall = Smooth(0, 1.2f, (px / w - 0.5f) * 0.62f + (py / h - 0.5f) * 0.7f + 0.5f + drift * 0.1f);
                    float core = Smooth(0, 1, 0.5f - 0.6084f * d / 2.4f), thin = d < 11 && core < 1 ? Clamp(1 - Math.Max(d, 0) / 11) : 0;
                    float dust = thin <= 0 ? 0 : Clamp(0.42f * (float)Math.Pow(thin, 2.4) * Mix(1, 2 * Clamp(0.5f + bit * 0.85f + lump * 0.6f), Grain));
                    float rimward = 1 - Smooth(0, 14, -d);
                    Rgb f = one.To(two, 1 - fall).To(deep, fall * fall * 0.2f + rimward * rimward * 0.13f * fall);
                    f = f.Plus(flecks * Mix(0.05f, 0.12f, Clamp(Math.Max(rimward * Mix(0.5f, 1, fall), fall * fall * 0.6f))));
                    to[y * width + x] = Pixel(below.To(f.To(deep, 0.06f), (1 - core) * dust).To(f, core), 1, f, 0);
                }
            });
        }

        public static WriteableBitmap Sheet(int width, int height) { return new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null); }
    }

    /// <summary>A place in a painted window that is kept free of paint.</summary>
    public struct PaintedSheet
    {
        public Rect At;
        /// <summary>How much of a thin coat it has got, from 0 to 1.</summary>
        public double Coat;
    }

    /// <summary>One line of a hand.</summary>
    public sealed class Stroke
    {
        public Point[] Points;
        /// <summary>Half the width of the line at each point.</summary>
        public float[] Half;
        public double Length;
    }

    /// <summary>Turns a mark or a path into lines as a hand would draw them.</summary>
    public static class Hand
    {
        public static List<Stroke> Draw(Drawing d, double unit)
        {
            double wide = d.Size ?? 3 * unit;
            var lines = new List<Stroke>();
            switch (d.Kind)
            {
                case ActionKind.Circle: lines.Add(Press(Around(d.Around, unit), wide, unit, false)); break;
                case ActionKind.Underline: lines.Add(Press(Below(d.Around, unit), wide, unit, false)); break;
                case ActionKind.Arrow:
                    List<Point> shaft = Bow(d.At.Value, d.To);
                    lines.Add(Press(shaft, wide, unit, false));
                    lines.Add(Press(Head(shaft, wide, unit), wide, unit, false));
                    break;
                default:
                    double sx = (double)d.Map.Region.Width / d.Map.ImageWidth, sy = (double)d.Map.Region.Height / d.Map.ImageHeight;
                    PathGeometry flat = Geometry.Parse(d.Path).GetFlattenedPathGeometry(0.1, ToleranceType.Absolute);
                    foreach (PathFigure f in flat.Figures)
                    {
                        var points = new List<Point> { f.StartPoint };
                        foreach (PathSegment s in f.Segments)
                        {
                            var many = s as PolyLineSegment;
                            if (many != null) points.AddRange(many.Points); else points.Add(((LineSegment)s).Point);
                        }
                        if (f.IsClosed) points.Add(f.StartPoint);
                        for (int i = 0; i < points.Count; i++) points[i] = new Point(d.Map.Region.X + points[i].X * sx, d.Map.Region.Y + points[i].Y * sy);
                        lines.Add(Press(points, wide, unit, f.IsClosed));
                    }
                    break;
            }
            return lines;
        }

        /// <summary>Once around and a little further, without meeting its own beginning exactly.</summary>
        private static List<Point> Around(RectI r, double unit)
        {
            double a = r.Width / 2.0 + 13 * unit, b = r.Height / 2.0 + 10 * unit, seed = (r.X * 7 + r.Y * 13) % 100 / 100.0;
            double cx = r.X + r.Width / 2.0, cy = r.Y + r.Height / 2.0, tilt = Math.Min(0.035, 5 * unit / a) * (seed < 0.5 ? -1 : -0.6), start = -2.2 + seed * 0.3, turn = 2 * Math.PI + 0.42;
            // The wider the thing, the flatter the long sides, as a hand does it.
            double power = 2 / (a / b > 2.2 || b / a > 2.2 ? 2.7 : 2.25);
            var points = new List<Point>();
            int n = (int)Math.Max(60, (a + b) / unit / 3);
            for (int i = 0; i <= n; i++)
            {
                double t = (double)i / n, w = start + turn * t, c = Math.Cos(w), s = Math.Sin(w);
                double off = unit * (Mix(3.2, -2.2, t) + 1.1 * Math.Sin(w * 2 + seed * 6));
                double x = (a + off) * Math.Sign(c) * Math.Pow(Math.Abs(c), power), y = (b + off) * Math.Sign(s) * Math.Pow(Math.Abs(s), power);
                points.Add(new Point(cx + x + y * tilt, cy + y + x * tilt));
            }
            return points;
        }

        private static List<Point> Below(RectI r, double unit)
        {
            var points = new List<Point>();
            double from = r.X - 2 * unit, length = r.Width + 5 * unit, y = r.Bottom + 4 * unit;
            for (int i = 0; i <= 40; i++)
            {
                double t = i / 40.0;
                points.Add(new Point(from + length * t, y + unit * (1.1 * Math.Sin(t * 5.2 + 0.6) - 2.2 * t)));
            }
            return points;
        }

        private static List<Point> Bow(PointI from, PointI to)
        {
            double dx = to.X - from.X, dy = to.Y - from.Y, bend = 0.13 * (dx * (dy <= 0 ? 1 : -1) >= 0 ? 1 : -1);
            var middle = new Point(from.X + dx * 0.5 + dy * bend, from.Y + dy * 0.5 - dx * bend);
            var points = new List<Point>();
            for (int i = 0; i <= 48; i++)
            {
                double t = i / 48.0, u = 1 - t;
                points.Add(new Point(u * u * from.X + 2 * u * t * middle.X + t * t * to.X, u * u * from.Y + 2 * u * t * middle.Y + t * t * to.Y));
            }
            return points;
        }

        /// <summary>One movement: out, to the tip and back.</summary>
        private static List<Point> Head(List<Point> shaft, double wide, double unit)
        {
            Point tip = shaft[shaft.Count - 1], before = shaft[shaft.Count - 8];
            double way = Math.Atan2(tip.Y - before.Y, tip.X - before.X), total = (tip - shaft[0]).Length, size = Math.Min(11 * unit + wide * 1.2, total * 0.4);
            Func<double, double, Point> side = (angle, length) => new Point(tip.X - Math.Cos(way + angle) * length, tip.Y - Math.Sin(way + angle) * length);
            return new List<Point> { side(0.52, size), tip, side(-0.46, size * 0.92) };
        }

        private static double Mix(double a, double b, double t) { return a + (b - a) * t; }

        /// <summary>Walks along the line in steps of less than a pixel and gives it the pressure of a pen: light at the ends, never quite even.</summary>
        private static Stroke Press(List<Point> way, double wide, double unit, bool closed)
        {
            double total = 0;
            for (int i = 1; i < way.Count; i++) total += (way[i] - way[i - 1]).Length;
            var points = new List<Point>();
            var half = new List<float>();
            double done = 0, ends = Math.Min(16 * unit, total * 0.3), step = Math.Max(0.8, total / 60000);
            for (int i = 1; i < way.Count || i == 1; i++)
            {
                Point a = way[i - 1], b = way[Math.Min(i, way.Count - 1)];
                double length = (b - a).Length;
                int n = Math.Max(1, (int)Math.Ceiling(length / step));
                for (int k = 0; k < n; k++)
                {
                    double t = (double)k / n, at = done + length * t;
                    double end = closed || total < 4 * unit ? 1 : Math.Min(1, Math.Min(at, (total - at) * 0.8) / Math.Max(ends, 0.01));
                    points.Add(a + (b - a) * t);
                    half.Add((float)(wide / 2 * (0.5 + 0.5 * Math.Sqrt(Math.Max(0, end))) * (1 + 0.1 * Math.Sin(at / unit / 23) + 0.06 * Math.Sin(at / unit / 9 + 2))));
                }
                done += length;
            }
            return new Stroke { Points = points.ToArray(), Half = half.ToArray(), Length = total };
        }
    }
}
