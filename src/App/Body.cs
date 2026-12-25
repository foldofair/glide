using System;
using System.Collections.Generic;
using System.Windows;
using Glide.Core;

namespace Glide.App
{
    /// <summary>A value that moves like a weight on a spring. A new goal keeps the speed, so nothing ever jumps.</summary>
    public sealed class Spring
    {
        public double At, To, Speed;
        private double _w, _z;
        /// <param name="response">Seconds of one swing. Smaller is quicker.</param>
        /// <param name="damping">1 comes to rest without going too far, less than that goes a little beyond.</param>
        public Spring(double at, double response, double damping) { At = To = at; Tune(response, damping); }
        public void Tune(double response, double damping) { _w = 2 * Math.PI / response; _z = damping; }
        public void Jump(double to) { At = To = to; Speed = 0; }
        public double Step(double dt)
        {
            int n = Math.Max(1, (int)Math.Ceiling(dt / .003));
            double h = dt / n;
            for (; n > 0; n--) { Speed += (-2 * _z * _w * Speed - _w * _w * (At - To)) * h; At += Speed * h; }
            return At;
        }
        public bool IsStill(double near) { return Math.Abs(At - To) < near && Math.Abs(Speed) < near * 12; }
    }

    /// <summary>What a body says or asks for, as its colour.</summary>
    public enum Tint { Blue, Peach, Plum }

    /// <summary>Finished pixels, colour times opacity, blue first.</summary>
    public sealed class Picture { public byte[] Pixels; public int Width, Height; }

    /// <summary>What a body should look like. Handed over as a whole, so that its size and its words change in the same picture.</summary>
    public sealed class Pose
    {
        /// <summary>In units of 1/96 inch from the upper left corner of the monitor.</summary>
        public Rect At;
        public Tint Tint;
        /// <summary>Held together in a small, dense bar.</summary>
        public bool Dense;
        /// <summary>False while everything is held: only the firm core is left.</summary>
        public bool Haze = true;
        /// <summary>Goes along with the pointer. Only the size of <see cref="At"/> counts then.</summary>
        public bool Follows;
        /// <summary>The free edge follows the voice.</summary>
        public bool Listens;
        /// <summary>At the top of the screen: the upper edge stays where it is, and the lower one is free. At the bottom it is the other way round.</summary>
        public bool Hangs;
        /// <summary>Another key means other words, which come in anew. With the same key they only change.</summary>
        public string Key = "";
        public Picture Words;
    }

    /// <summary>
    /// One amount of paint and how it moves. At rest it is held in a small, dense bar at home. It opens to listen and to
    /// tell. While Glide works, a part of it goes along with the pointer, and a drop runs ahead to mark the target.
    /// Knows nothing about windows or the graphics card.
    /// </summary>
    public sealed class Life
    {
        /// <summary>How far shapes reach out to each other, and how far the haze goes, in units.</summary>
        public const double Flow = 15, Reach = 26;
        /// <summary>How far the edge gives way to a loud voice, in units.</summary>
        public const double Swell = 20;
        private const double Bud = .13;

        private sealed class Mass
        {
            public readonly Spring X = new Spring(0, .34, 1), Y = new Spring(0, .34, 1), W = new Spring(72, .28, .88), H = new Spring(8, .28, .93);
            public readonly Spring Peach = new Spring(0, .16, 1), Plum = new Spring(0, .16, 1), Dense = new Spring(1, .16, 1), Haze = new Spring(.45, .16, 1), There = new Spring(0, .16, 1), Ink = new Spring(0, .16, 1), Strain = new Spring(0, .2, .5);
            public Pose Pose;
            public double HalfW, HalfH, Seen;
            /// <summary>The flecks around it.</summary>
            public readonly Spray Spray;
            /// <summary>How far the paint inside has stayed behind, and how fast it comes along. Where the body was last.</summary>
            public double WashX, WashY, RushX, RushY, LastX, LastY;
            public Mass(int flecks) { Spray = new Spray(flecks); }
            public IEnumerable<Spring> Sizes { get { return new[] { X, Y, W, H }; } }
            public IEnumerable<Spring> Looks { get { return new[] { Peach, Plum, Dense, Haze, There, Ink, Strain }; } }
        }

        private readonly Mass _home = new Mass(7000), _worker = new Mass(2600);
        private readonly Spring _px = new Spring(0, .42, 1), _py = new Spring(0, .42, 1), _dx = new Spring(0, .2, 1), _dy = new Spring(0, .2, 1), _ds = new Spring(0, .16, 1), _open = new Spring(0, .16, 1), _lx = new Spring(0, .2, .7), _lean = new Spring(0, .22, .6);
        private readonly Spring[] _halo = { new Spring(0, .2, 1), new Spring(0, .2, 1), new Spring(0, .2, 1), new Spring(0, .2, 1) };
        private readonly double[] _goal = new double[4];
        /// <summary>After this time all waves in Paint.hlsl and Spray.cs are where they began, so the clocks can start again unseen.</summary>
        private const double Again = 200 * Math.PI;
        private double _level, _stir, _flow, _bud = 1, _left = 9, _clock, _side = -1;
        private bool _leaves;

        /// <summary>The size of the monitor in units, and pixels per unit.</summary>
        public double Width = 1280, Height = 720, Unit = 1;
        /// <summary>The user wants no movement: everything is where it belongs at once.</summary>
        public bool Calm;
        /// <summary>The processor has to paint, because there is no graphics card. Then the paint only moves together with a body.</summary>
        public bool Thrifty;
        /// <summary>No body moves or changes.</summary>
        public bool IsStill { get; private set; }
        /// <summary>The paint itself moves all the time: its grain, its shade and the flecks around it. Only while everything is held, and in the small dot at rest, does it stand still.</summary>
        public bool Lives { get { return !Calm && !Thrifty && (Is(_home) || Is(_worker)); } }
        private static bool Is(Mass m) { return m.Pose != null && m.Pose.Haze && !m.Pose.Dense; }
        /// <summary>The flecks around the bodies, four numbers for each, see <see cref="Spray.Seen"/>. A size below zero means the second body.</summary>
        public readonly float[] Flecks = new float[9600 * 4];
        public int FleckCount { get; private set; }
        /// <summary>The parts of the picture with something in them, in pixels. They never overlap. What lies between them need not be painted.</summary>
        public readonly List<RectI> Parts = new List<RectI>();
        /// <summary>Nothing is to be seen any more.</summary>
        public bool IsGone { get; private set; }
        /// <summary>The edge rises towards the pointer, so it has to be known where that is.</summary>
        public bool Notices { get { return _home.Pose != null && !_home.Pose.Dense && !_home.Pose.Listens && !Calm; } }
        /// <summary>Something goes along with the pointer.</summary>
        public bool Follows { get { return _worker.Pose != null && !_leaves; } }
        /// <summary>Where a body is right now, for tests: middle, size and how visible its words are.</summary>
        public double[] Of(bool worker) { Mass m = worker ? _worker : _home; return new[] { m.X.At, m.Y.At, m.W.At, m.H.At, m.Seen, m.There.At }; }

        /// <summary>Another monitor, or shown again after a while: everything begins at rest where it belongs.</summary>
        public void Begin(double width, double height, double unit, Rect rest, Point pointer)
        {
            Width = width; Height = height; Unit = unit;
            _home.Spray.Clear(); _worker.Spray.Clear(); _stir = 0;
            _home.Pose = null; _worker.Pose = null; _worker.There.Jump(0); _home.There.Jump(0);
            _home.X.Jump(rest.X + rest.Width / 2); _home.Y.Jump(rest.Y + rest.Height / 2); _home.W.Jump(rest.Width); _home.H.Jump(rest.Height);
            _home.Dense.Jump(1); _home.Haze.Jump(0); _home.Peach.Jump(0); _home.Plum.Jump(0); _home.Ink.Jump(0);
            _px.Jump(pointer.X); _py.Jump(pointer.Y); _open.Jump(0); _ds.Jump(0); _left = 9; _leaves = false;
        }

        /// <param name="worker">Null if nothing goes along with the pointer.</param>
        public void Show(Pose home, Pose worker)
        {
            if (worker != null && (_worker.Pose == null || _leaves))
            {
                if (_worker.Pose == null)
                {
                    // It divides from what is at home, whatever that looks like right now.
                    foreach (var p in new[] { new[] { _worker.X, _home.X }, new[] { _worker.Y, _home.Y }, new[] { _worker.W, _home.W }, new[] { _worker.H, _home.H }, new[] { _worker.Dense, _home.Dense }, new[] { _worker.Haze, _home.Haze }, new[] { _worker.Peach, _home.Peach }, new[] { _worker.Plum, _home.Plum } }) p[0].Jump(p[1].At);
                    _worker.There.Jump(1);
                    _worker.Spray.Clear();
                    _worker.LastX = _home.X.At; _worker.LastY = _home.Y.At; _worker.WashX = _worker.WashY = _worker.RushX = _worker.RushY = 0;
                }
                _left = 0;
                _leaves = false;
            }
            Take(_home, home);
            if (worker != null) Take(_worker, worker);
            else if (_worker.Pose != null && !_leaves)
            {
                _leaves = true;
                _worker.Pose = new Pose { Key = "home", At = new Rect(0, 0, 26, 22), Follows = true };
                _worker.Ink.Jump(0);
            }
            IsStill = false;
        }

        /// <summary>Everything draws together and is gone.</summary>
        public void Leave()
        {
            foreach (Mass m in new[] { _home, _worker }) if (m.Pose != null) { m.There.To = 0; m.Ink.To = 0; m.W.To *= .8; m.H.To *= .8; }
            Aim(null);
        }

        private static void Take(Mass m, Pose p)
        {
            if (m.Pose == null || m.Pose.Key != p.Key) { m.Ink.Jump(0); m.Ink.To = 1; }
            m.Pose = p;
            m.W.To = p.At.Width; m.H.To = p.At.Height;
            m.Peach.To = p.Tint == Tint.Peach ? 1 : 0; m.Plum.To = p.Tint == Tint.Plum ? 1 : 0;
            // Around something as small as the dot at rest, flecks would look like dirt on the screen.
            m.Dense.To = p.Dense ? 1 : 0; m.Haze.To = !p.Haze || p.Dense ? 0 : p.Tint == Tint.Plum ? .7 : 1;
            m.There.To = 1;
            // At home the edge next to the edge of the screen keeps its place, so the middle has to move exactly as the height does.
            m.Y.Tune(p.Follows ? .34 : .28, p.Follows ? 1 : .93);
        }

        /// <summary>The thing an action is about to use, or null. In units.</summary>
        public void Aim(Rect? target)
        {
            IsStill = false;
            if (target == null) { _open.To = 0; return; }
            Rect r = target.Value;
            double[] to = { r.X + r.Width / 2, r.Y + r.Height / 2, r.Width / 2 + 6, r.Height / 2 + 6 };
            bool same = _open.To > 0 && Math.Abs(to[0] - _goal[0]) + Math.Abs(to[1] - _goal[1]) < 1;
            for (int i = 0; i < 4; i++) { if (!same) _halo[i].Jump(i < 2 ? to[i] : 0); _halo[i].To = _goal[i] = to[i]; }
            if (!same) { Mass m = Doer; _dx.Jump(m.X.At); _dy.Jump(m.Y.At); _ds.Jump(0); _open.Jump(0); _bud = 0; }
            _dx.To = to[0]; _dy.To = to[1]; _open.To = 1;
        }

        /// <summary>Which edge at home is free to move: 1 for the lower one, -1 for the upper one.</summary>
        private int Free { get { return _home.Pose != null && _home.Pose.Hangs ? 1 : -1; } }
        private Mass Doer { get { return _worker.Pose != null ? _worker : _home; } }
        private static double Clamp(double v, double from, double to) { return Math.Max(from, Math.Min(to, v)); }

        /// <summary>Moves everything on and writes down what the shader needs.</summary>
        /// <param name="pointer">The mouse pointer, in units.</param>
        /// <param name="level">How loud the user speaks, from 0 to 1.</param>
        public void Step(double dt, Point pointer, double level, float[] c)
        {
            _clock += dt;
            var move = new List<Spring>(48);
            _px.To = pointer.X; _py.To = pointer.Y;
            move.Add(_px); move.Add(_py);
            foreach (Mass m in new[] { _home, _worker }) if (m.Pose != null) { move.AddRange(m.Looks); move.AddRange(m.Sizes); }
            Go(new[] { _px, _py }, dt);
            foreach (Mass m in new[] { _home, _worker })
            {
                if (m.Pose == null) continue;
                Steer(m);
                Go(m.Sizes, dt);
                // It stretches along the way and gets thinner by as much, so the amount of paint stays the same. Going up or down
                // because it grows is no way.
                m.Strain.To = Calm ? 0 : Clamp((Math.Abs(m.X.Speed) - Math.Max(0, Math.Abs(m.Y.Speed) - Math.Abs(m.H.Speed) / 2)) / 9000 * 1.6, -.07, .07);
                Go(m.Looks, dt);
                m.HalfW = Math.Max(8, m.W.At) * (1 + m.Strain.At) / 2; m.HalfH = Math.Max(6, m.H.At) / (1 + m.Strain.At) / 2;
                // Words wait until there is room for them and until the body has almost arrived.
                double full = Clamp((m.W.At / Math.Max(1, m.W.To) - .93) / .06, 0, 1) * Clamp((m.H.At / Math.Max(1, m.H.To) - .92) / .07, 0, 1) * Clamp(1.5 - Far(m.X.To - m.X.At, m.Y.To - m.Y.At) / 90, 0, 1);
                m.Seen = m.Pose.Words == null ? 0 : Math.Min(Clamp(m.Ink.At, 0, 1), full);
            }
            if (_leaves && Far(_worker.X.At - _home.X.At, _worker.Y.At - _home.Y.At) < _home.HalfW + 30) { _worker.There.To = 0; if (_worker.There.At < .02) { _worker.Pose = null; _leaves = false; } }

            double x = _home.X.At, y = _home.Y.At, w = Math.Max(8, _home.W.At), h = Math.Max(6, _home.H.At);
            // The voice: up at once, down a little slower, so that short gaps between sounds do not flicker.
            double loud = _home.Pose != null && _home.Pose.Listens && !Calm ? level : 0;
            _level += (loud - _level) * (1 - Math.Exp(-dt / (loud > _level ? .024 : .072)));
            Stir(dt);
            var balls = new double[12];
            double far = Drop(balls, dt, move);
            // A small one lets go when the words are taken.
            _left += dt;
            double t = _left / .75;
            if (t < 1 && !Calm) Put(balls, 1, x, y + Free * (h / 2 + 90 * t * t), 8 * (1 - t), 0);
            Lean(balls, pointer, dt, x, y, move);

            IsStill = _level < .004 && (t >= 1 || Calm) && _bud >= Bud && !_leaves && move.TrueForAll(s => s.IsStill(.02));
            IsGone = _home.There.At < .01 && _home.There.To <= 0 && (_worker.Pose == null || _worker.There.At < .01);
            FleckCount = 0;
            foreach (Mass m in new[] { _home, _worker })
            {
                if (m.Pose == null) { m.Spray.Clear(); continue; }
                m.Spray.Step(Lives || !IsStill || m.Spray.Thins ? dt : 0, EdgeOf(m), Unit, Calm);
                int n = Math.Min(m.Spray.Count, Flecks.Length / 4 - FleckCount);
                Buffer.BlockCopy(m.Spray.Seen, 0, Flecks, FleckCount * 16, n * 16);
                if (m == _worker) for (int i = 0; i < n; i++) Flecks[4 * (FleckCount + i) + 2] *= -1;
                FleckCount += n;
            }
            // What is too much around a smaller body has to be gone before the picture may stay as it is.
            if (_home.Spray.Thins || _worker.Spray.Thins) IsStill = false;
            Write(c, balls, far);
        }

        /// <summary>
        /// What moves in the paint itself. A voice and quick movements stir it up. It settles more slowly than that. Inside a
        /// body it stays behind a little when the body starts, and runs on a little when it stops.
        /// </summary>
        private void Stir(double dt)
        {
            double most = _level;
            foreach (Mass m in new[] { _home, _worker }) if (m.Pose != null) most = Math.Max(most, Math.Min(1, Far(m.X.Speed, m.Y.Speed) / 1500));
            if (Calm) most = 0;
            _stir += (most - _stir) * (1 - Math.Exp(-dt / (most > _stir ? .05 : .5)));
            if (Lives) _flow += dt * (1 + 2.4 * _stir);
            foreach (Mass m in new[] { _home, _worker })
            {
                if (m.Pose == null) continue;
                double x = m.X.At, y = m.Y.At;
                m.WashX = Clamp(m.WashX - (x - m.LastX) * .5, -16, 16); m.WashY = Clamp(m.WashY - (y - m.LastY) * .5, -16, 16);
                m.LastX = x; m.LastY = y;
                if (Calm) { m.WashX = m.WashY = m.RushX = m.RushY = 0; continue; }
                for (int i = 0; i < 4; i++)
                {
                    double h = dt / 4;
                    m.RushX += (-70 * m.WashX - 7 * m.RushX) * h; m.RushY += (-70 * m.WashY - 7 * m.RushY) * h;
                    m.WashX += m.RushX * h; m.WashY += m.RushY * h;
                }
            }
        }

        private Spray.Edge EdgeOf(Mass m)
        {
            return new Spray.Edge { X = m.X.At, Y = m.Y.At, HalfW = m.HalfW, HalfH = m.HalfH, Corner = Math.Min(m.HalfH, 22), Haze = Clamp(m.Haze.At, 0, 1), There = Clamp(m.There.At, 0, 1), Swell = m == _home ? _level * Swell : 0, Free = Free, Wave = _clock % Again, Stir = _stir };
        }

        /// <summary>Goes to where the pose wants it: a place of its own, next to the pointer, or back home.</summary>
        private void Steer(Mass m)
        {
            Pose p = m.Pose;
            double w = p.At.Width, h = p.At.Height;
            if (m == _worker && _leaves) { m.X.To = _home.X.At; m.Y.To = _home.Y.At; }
            else if (!p.Follows) { m.X.To = p.At.X + w / 2; m.Y.To = p.At.Y + h / 2; }
            else
            {
                // To the lower right of the pointer, and to its other side where there is no room.
                double x = _px.At + 34 + w / 2, y = _py.At + 54;
                if (x + w / 2 > Width - 20) x = _px.At - 26 - w / 2;
                if (y + h / 2 > Height - 20) y = _py.At - 44;
                m.X.To = Clamp(x, w / 2 + 20, Width - w / 2 - 20); m.Y.To = Clamp(y, h / 2 + 20, Height - h / 2 - 20);
            }
        }

        private void Go(IEnumerable<Spring> all, double dt) { foreach (Spring s in all) if (Calm) s.Jump(s.To); else s.Step(dt); }
        private static double Far(double x, double y) { return Math.Sqrt(x * x + y * y); }
        private static void Put(double[] balls, int i, double x, double y, double r, double body) { balls[4 * i] = x; balls[4 * i + 1] = y; balls[4 * i + 2] = r; balls[4 * i + 3] = body; }

        /// <summary>The drop swells out of the edge on the side it is heading for, the neck thins, then it lets go.</summary>
        private double Drop(double[] balls, double dt, List<Spring> move)
        {
            Mass m = Doer;
            double x = m.X.At, y = m.Y.At, far = Far(_dx.At - _goal[0], _dy.At - _goal[1]);
            if (Calm) { _bud = 1; far = 0; _ds.Jump(0); }
            else if (_open.To > 0 && _bud < Bud)
            {
                double ux = _goal[0] - x, uy = _goal[1] - y, n = Math.Max(1, Far(ux, uy));
                double rim = Math.Min(Math.Min(m.HalfW / Math.Max(.001, Math.Abs(ux / n)), m.HalfH / Math.Max(.001, Math.Abs(uy / n))), Far(m.HalfW, m.HalfH));
                if (_bud == 0) { _dx.Jump(x + ux / n * (rim - 14)); _dy.Jump(y + uy / n * (rim - 14)); }
                _bud += dt;
                double reach = n > 150 ? 20 * Math.Pow(Clamp(_bud / Bud, 0, 1), 1.6) : 0;
                _dx.To = x + ux / n * (rim - 6 + reach); _dy.To = y + uy / n * (rim - 6 + reach);
                if (_bud >= Bud || n <= 150) { _bud = 1; _dx.To = _goal[0]; _dy.To = _goal[1]; }
            }
            _ds.To = _open.To > 0 && far > 60 ? 13 : 0;
            var drop = new[] { _dx, _dy, _ds };
            Go(drop, dt);
            move.AddRange(drop);
            Put(balls, 0, _dx.At, _dy.At, Math.Max(0, _ds.At), m == _worker ? 1 : 0);
            if (far < 60 || _open.To <= 0) { Go(_halo, dt); Go(new[] { _open }, dt); }
            move.AddRange(_halo); move.Add(_open);
            return far;
        }

        /// <summary>The edge rises a little towards the user's pointer.</summary>
        private void Lean(double[] balls, Point p, double dt, double x, double y, List<Spring> move)
        {
            Mass m = _home;
            bool by = m.Pose != null && !m.Pose.Listens && !Calm && Math.Abs(p.X - x) < m.HalfW + 40 && Math.Abs(p.Y - y) < m.HalfH + 46;
            _lean.To = by && Math.Abs(p.Y - y) > m.HalfH - 12 ? 1 : 0;
            if (by) { double room = Math.Max(0, m.HalfW - 24); _lx.To = Clamp(p.X, x - room, x + room); _side = p.Y > y ? 1 : -1; if (_lean.At < .03) _lx.Jump(_lx.To); }
            var both = new[] { _lean, _lx };
            Go(both, dt);
            move.AddRange(both);
            double e = _lean.At, r = Math.Min(20, m.HalfH);
            if (e > .03) Put(balls, 2, _lx.At, y + _side * (m.HalfH - r + 9 * e * Math.Min(1, m.HalfH / 14)), r, 0);
        }

        // ----- for the shader -----

        private static readonly double[][][] Tints =
        {
            new[] { Rgb(0xA1C8FA), Rgb(0xACDCFC), Rgb(0x4880CF) }, new[] { Rgb(0xFFC6A9), Rgb(0xFED9BF), Rgb(0xCC6345) }, new[] { Rgb(0x7D3056), Rgb(0x964567), Rgb(0x622344) }
        };
        private static double[] Rgb(int c) { return new[] { (c >> 16 & 255) / 255.0, (c >> 8 & 255) / 255.0, (c & 255) / 255.0 }; }
        private static double Mix(double a, double b, double t) { return a + (b - a) * t; }

        private void Write(float[] c, double[] balls, double far)
        {
            Array.Clear(c, 0, c.Length);
            // Each body has a part of its own, and so do the drops on their way together with the outline of the target.
            var parts = new RectI?[3];
            Action<int, double, double, double, double> add = (part, l, t, r, b) =>
            {
                int left = (int)Math.Max(0, Math.Floor(l * Unit)), top = (int)Math.Max(0, Math.Floor(t * Unit)), right = (int)Math.Min(Math.Round(Width * Unit), Math.Ceiling(r * Unit)), bottom = (int)Math.Min(Math.Round(Height * Unit), Math.Ceiling(b * Unit));
                if (right > left && bottom > top) parts[part] = Both(parts[part], new RectI(left, top, right - left, bottom - top));
            };
            Action<int, double, double, double, double> cover = (part, x, y, hw, hh) => add(part, x - hw - Reach, y - hh - Reach, x + hw + Reach, y + hh + Reach);
            Set(c, 84, _level * Swell, Free, _clock % Again, 0);
            Set(c, 4, Math.Round(Width * Unit), Math.Round(Height * Unit), Unit, Flow);
            for (int i = 0; i < 2; i++)
            {
                Mass m = i == 0 ? _home : _worker;
                double there = m.Pose == null ? 0 : Clamp(m.There.At, 0, 1), peach = Clamp(m.Peach.At, 0, 1), plum = Clamp(m.Plum.At, 0, 1), dense = Clamp(m.Dense.At, 0, 1);
                Set(c, 8 + 4 * i, m.X.At, m.Y.At, m.HalfW, m.HalfH);
                Set(c, 16 + 4 * i, Math.Min(m.HalfH, 22), there, Clamp(m.Haze.At, 0, 1), Mix(.34, .22, peach));
                for (int k = 0; k < 3; k++)
                {
                    double[] v = { 0, 0, 0 };
                    for (int part = 0; part < 3; part++) v[part] = Mix(Mix(Tints[0][part][k], Tints[1][part][k], peach), Tints[2][part][k], plum);
                    c[24 + 4 * i + k] = (float)Mix(v[0], v[2], dense);
                    c[32 + 4 * i + k] = (float)Mix(v[1], Mix(v[2], v[0], .3), dense);
                    c[40 + 4 * i + k] = (float)Mix(v[2], v[2] * .82, dense);
                }
                Set(c, 88 + 4 * i, m.WashX, m.WashY, _flow % (10 * Again), _stir);
                if (there <= 0) continue;
                if (m.Spray.Count > 0) add(i, m.Spray.Box[0], m.Spray.Box[1], m.Spray.Box[2], m.Spray.Box[3]);
                cover(i, m.X.At, m.Y.At, m.HalfW, m.HalfH + (i == 0 ? _level * Swell : 0));
                Picture words = m.Pose.Words;
                if (words == null) continue;
                // On whole pixels: sharp at rest, and still in step with the body while it moves. At the top of the screen they
                // hang from the upper edge. At the bottom they stand on the lower one, where the signs are.
                double left = m.X.At * Unit - words.Width / 2.0;
                double top = m.Pose.Hangs ? (m.Y.At - m.HalfH) * Unit : m.Pose.Follows ? m.Y.At * Unit - words.Height / 2.0 : (m.Y.At + m.HalfH) * Unit - words.Height;
                Set(c, 68 + 4 * i, Math.Round(left), Math.Round(top), words.Width, words.Height);
                Set(c, 76 + 4 * i, m.Seen * there, 0, 0, 0);
            }
            for (int i = 0; i < 3; i++)
            {
                Set(c, 48 + 4 * i, balls[4 * i], balls[4 * i + 1], balls[4 * i + 2], balls[4 * i + 3]);
                if (balls[4 * i + 2] > .05) cover(2, balls[4 * i], balls[4 * i + 1], balls[4 * i + 2], balls[4 * i + 2]);
            }
            double seen = far < 60 || _open.To <= 0 ? Clamp(_open.At, 0, 1) : 0;
            if (seen > .004)
            {
                Set(c, 60, _halo[0].At, _halo[1].At, Math.Max(0, _halo[2].At), Math.Max(0, _halo[3].At));
                Set(c, 64, 9, 1.5, seen, 0);
                cover(2, _halo[0].At, _halo[1].At, Math.Max(0, _halo[2].At), Math.Max(0, _halo[3].At));
            }
            Parts.Clear();
            RectI? all = null;
            foreach (RectI? part in parts)
            {
                if (part == null) continue;
                all = Both(all, part.Value);
                RectI one = part.Value;
                // Whatever touches becomes one part, and that may touch the next.
                for (int i = 0; i < Parts.Count; i++) if (Touch(Parts[i], one)) { one = Both(Parts[i], one); Parts.RemoveAt(i); i = -1; }
                Parts.Add(one);
            }
            if (all != null) Set(c, 0, all.Value.X, all.Value.Y, all.Value.Right, all.Value.Bottom);
        }

        private static bool Touch(RectI a, RectI b) { return a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom; }
        private static RectI Both(RectI? a, RectI b)
        {
            if (a == null) return b;
            int l = Math.Min(a.Value.X, b.X), t = Math.Min(a.Value.Y, b.Y);
            return new RectI(l, t, Math.Max(a.Value.Right, b.Right) - l, Math.Max(a.Value.Bottom, b.Bottom) - t);
        }

        private static void Set(float[] c, int at, double x, double y, double z, double w) { c[at] = (float)x; c[at + 1] = (float)y; c[at + 2] = (float)z; c[at + 3] = (float)w; }
    }
}
