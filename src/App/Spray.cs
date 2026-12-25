using System;

namespace Glide.App
{
    /// <summary>
    /// The flecks of paint in the air around one body, as from a spray can. Each of them is really there: it comes off the
    /// edge, drifts in slow air, is left behind for a moment when the body moves, is blown outwards by a voice, and fades.
    /// Knows nothing about windows or the graphics card.
    /// </summary>
    public sealed class Spray
    {
        /// <summary>What the flecks have to know about their body, in units of 1/96 inch.</summary>
        public struct Edge
        {
            public double X, Y, HalfW, HalfH, Corner;
            /// <summary>How much of a haze there is, and how much of the body, from 0 to 1.</summary>
            public double Haze, There;
            /// <summary>How far the free edge gives way to the voice, which edge that is (1 for the lower one, -1 for the upper one), and the time of that wave.</summary>
            public double Swell, Free, Wave;
            /// <summary>From 0 to 1: how much the air is moved, by a voice or by the body itself.</summary>
            public double Stir;
        }

        private struct Fleck
        {
            /// <summary>Where on the way around the edge, from 0 to 1, and how far out, as a part of the reach.</summary>
            public float Along, Out;
            /// <summary>Where it belongs, where it is as seen from there, and how fast that changes.</summary>
            public float HomeX, HomeY, X, Y, SpeedX, SpeedY;
            public float Age, Life, Size, Tone, Weight;
        }

        /// <summary>How far the haze goes, how many flecks hang on each unit of the edge, and how far one can be left behind.</summary>
        public const double Reach = 11, Dense = 6, Left = 15;
        /// <summary>Four numbers for each fleck: where it is and how large, in pixels, and how much can be seen of it.</summary>
        public readonly float[] Seen;
        public int Count { get; private set; }
        /// <summary>The body has become smaller, and what is too much around it is still fading away.</summary>
        public bool Thins { get; private set; }
        /// <summary>The part of the screen with flecks in it, in units: left, top, right, bottom.</summary>
        public readonly double[] Box = new double[4];

        /// <summary>How long a fleck takes to fade, in seconds.</summary>
        private const float Fade = .45f;
        private readonly Fleck[] _all;
        private int _n;
        private double _time;
        private uint _dice = 2463534242;

        public Spray(int most) { _all = new Fleck[most]; Seen = new float[most * 4]; }

        /// <summary>The body has gone, or begins somewhere else.</summary>
        public void Clear() { _n = Count = 0; Thins = false; }

        private float Dice() { _dice ^= _dice << 13; _dice ^= _dice >> 17; _dice ^= _dice << 5; return (_dice >> 8) / 16777216f; }

        /// <param name="calm">Nobody wants movement: the flecks are there at once and stay where they are.</param>
        public void Step(double dt, Edge e, double unit, bool calm)
        {
            _time = (_time + dt * (1 + 1.6 * e.Stir)) % (200 * Math.PI); // All waves of the air begin anew together there.
            double straightX = Math.Max(0, e.HalfW - e.Corner), straightY = Math.Max(0, e.HalfH - e.Corner), arc = Math.PI / 2 * e.Corner, around = 4 * (straightX + straightY + arc);
            int want = e.Haze < .02 || e.There < .02 ? 0 : (int)Math.Min(_all.Length, Dense * around * Math.Min(1, e.Haze * 1.2));
            // Not all at once, and never all of the same age, or the haze would pulse.
            int more = calm ? want : Math.Min(want, _n + Math.Max(8, (int)(want * dt / .16)));
            bool filling = _n < want * .92;
            if (calm) _n = Math.Min(_n, want);
            while (_n < more) { _all[_n] = Born(filling || calm); Place(ref _all[_n], ref e, straightX, straightY, arc, around, true); _n++; }

            float h = (float)dt;
            double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue;
            int seen = 0;
            double haze = Math.Min(1, e.Haze * 1.6) * e.There;
            for (int i = 0; i < _n; i++)
            {
                if (!calm)
                {
                    _all[i].Age += h;
                    // Too many around a body that has become smaller would look like a cloud. They fade within a moment.
                    if (i >= want && _all[i].Life - _all[i].Age > Fade) _all[i].Life = _all[i].Age + Fade;
                    _all[i].Out += h * (.07f + .16f * _all[i].Weight) * (float)(1 + 1.6 * e.Stir);
                    if (_all[i].Age >= _all[i].Life || _all[i].Out >= 1)
                    {
                        if (_n > want) { _all[i--] = _all[--_n]; continue; }
                        _all[i] = Born(false);
                        Place(ref _all[i], ref e, straightX, straightY, arc, around, true);
                    }
                }
                double wide = Place(ref _all[i], ref e, straightX, straightY, arc, around, calm);
                if (!calm) Drift(ref _all[i], h, e.Stir);

                Fleck f = _all[i];
                double thin = 1 - f.Out, there = Math.Min(1, f.Age / .22) * Math.Min(1, (f.Life - f.Age) / Fade) * thin * (1.55 - .55 * thin) * (.35 + .65 * f.Tone) * haze * wide;
                if (there < .015) continue;
                double x = f.HomeX + f.X, y = f.HomeY + f.Y;
                Seen[4 * seen] = (float)(x * unit); Seen[4 * seen + 1] = (float)(y * unit); Seen[4 * seen + 2] = (float)Math.Max(.5, f.Size * unit); Seen[4 * seen + 3] = (float)there;
                seen++;
                l = Math.Min(l, x); t = Math.Min(t, y); r = Math.Max(r, x); b = Math.Max(b, y);
            }
            Count = seen;
            Thins = _n > want;
            Box[0] = l - 2; Box[1] = t - 2; Box[2] = r + 2; Box[3] = b + 2;
        }

        private Fleck Born(bool any)
        {
            // Most of them hang close to the edge, and small ones are far more frequent than large ones.
            float a = Dice(), b = Dice(), c = Dice(), life = 1.3f + 2.3f * Dice();
            var f = new Fleck { Along = Dice(), Out = .86f * (1 - (float)Math.Pow(1 - a, .42)), Size = .3f + .42f * b * b * b, Tone = c, Weight = Dice(), Life = life };
            if (any) f.Age = life * .8f * Dice();
            return f;
        }

        /// <summary>Finds the place at the edge that a fleck belongs to. Where that moves, the fleck is left behind at first.</summary>
        /// <returns>Where the haze is wide there is more to be seen of it: at the lower right.</returns>
        private static double Place(ref Fleck f, ref Edge e, double straightX, double straightY, double arc, double around, bool fresh)
        {
            // Clockwise from the left end of the upper edge.
            double s = f.Along * around, x, y, nx, ny;
            if (s < 2 * straightX) { x = s - straightX; y = -e.HalfH; nx = 0; ny = -1; }
            else if ((s -= 2 * straightX) < arc) { Turn(s / arc, straightX, -straightY, 0, e.Corner, out x, out y, out nx, out ny); }
            else if ((s -= arc) < 2 * straightY) { x = e.HalfW; y = s - straightY; nx = 1; ny = 0; }
            else if ((s -= 2 * straightY) < arc) { Turn(s / arc, straightX, straightY, 1, e.Corner, out x, out y, out nx, out ny); }
            else if ((s -= arc) < 2 * straightX) { x = straightX - s; y = e.HalfH; nx = 0; ny = 1; }
            else if ((s -= 2 * straightX) < arc) { Turn(s / arc, -straightX, straightY, 2, e.Corner, out x, out y, out nx, out ny); }
            else if ((s -= arc) < 2 * straightY) { x = -e.HalfW; y = straightY - s; nx = -1; ny = 0; }
            else { Turn(Math.Min(1, (s - 2 * straightY) / arc), -straightX, -straightY, 3, e.Corner, out x, out y, out nx, out ny); }

            double right = x / Math.Max(1, e.HalfW), low = y / Math.Max(1, e.HalfH), lean = Math.Max(0, Math.Min(1, (.45 * right + .55 * low + .9) / 2)), wide = .7 + .6 * lean * lean * (3 - 2 * lean);
            double along = Math.Max(-1, Math.Min(1, right));
            // The same wave that runs along the edge itself, see Paint.hlsl.
            double swell = e.Swell * (1 - along * along) * (.5 + .3 * Math.Sin(along * 4.1 + e.Wave * 5.3) + .2 * Math.Sin(along * 7.3 - e.Wave * 7.9)) * Math.Max(0, Math.Min(1, low * e.Free));
            double off = f.Out * Reach * wide * (1 + .4 * e.Stir) + .3;
            float homeX = (float)(e.X + x + nx * off), homeY = (float)(e.Y + y + ny * off + e.Free * swell);
            if (fresh) { f.X = f.Y = f.SpeedX = f.SpeedY = 0; }
            else
            {
                // What is further out has less to do with the body.
                float lag = .3f + .6f * f.Out + .1f * f.Weight;
                f.X += (f.HomeX - homeX) * lag; f.Y += (f.HomeY - homeY) * lag;
                // Each can only fall behind as far as its own weight lets it, so that a quick move draws the haze out softly
                // and does not leave a second outline standing in the air.
                float most = (float)Left * (.12f + .88f * f.Weight * f.Weight) * (.35f + .65f * f.Out), far = f.X * f.X + f.Y * f.Y;
                if (far > most * most) { far = most / (float)Math.Sqrt(far); f.X *= far; f.Y *= far; }
            }
            f.HomeX = homeX; f.HomeY = homeY;
            return .72 + .4 * (wide - .7);
        }

        private static void Turn(double part, double x0, double y0, int quarter, double corner, out double x, out double y, out double nx, out double ny)
        {
            double a = (quarter - 1 + part) * Math.PI / 2;
            nx = Math.Cos(a); ny = Math.Sin(a);
            x = x0 + nx * corner; y = y0 + ny * corner;
        }

        /// <summary>Nearly a cosine, and several times as fast.</summary>
        private static double Wave(double a)
        {
            a = a * .1591549430919 + 4096;
            a = Math.Abs(a - (int)a - .5) * 4 - 1;
            return a * (2 - Math.Abs(a));
        }

        /// <summary>The air turns slowly in itself, without sources or sinks. A soft pull brings back what was left behind.</summary>
        private void Drift(ref Fleck f, float h, double stir)
        {
            double x = f.HomeX + f.X, y = f.HomeY + f.Y, t = _time;
            double airX = Wave(y * .115 + t * .9) * .6 + Wave(y * .057 - x * .031 - t * .53 + 2) * .8, airY = Wave(x * .083 - t * .8 + 1) * .6 + Wave(x * .049 + y * .037 + t * .47 + 4) * .8;
            double push = (26 + 110 * stir) * (.5 + .8 * f.Weight), pull = 13 + 22 * (1 - f.Weight), drag = 5.2;
            f.SpeedX += (float)(airX * push - pull * f.X - drag * f.SpeedX) * h;
            f.SpeedY += (float)(airY * push - pull * f.Y - drag * f.SpeedY) * h;
            f.X += f.SpeedX * h; f.Y += f.SpeedY * h;
        }
    }
}
