using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glide.Core;

namespace Glide.App
{
    /// <summary>A sheet in the painted window: what is on it, and where it is on its way to.</summary>
    public sealed class Sheet
    {
        public readonly FrameworkElement View;
        /// <summary>Where it belongs, in units of the window. An empty one means that the paint closes over it.</summary>
        public Rect To;
        /// <summary>How much of a thin coat of paint it has got: 1 at rest, 0 for the one that is being read.</summary>
        public double Coat;
        internal readonly Spring X = new Spring(0, .34, 1), Y = new Spring(0, .34, 1), W = new Spring(0, .3, .95), H = new Spring(0, .3, .95), Thin = new Spring(0, .16, 1), Ink = new Spring(0, .18, 1);
        internal bool Placed, Leaving;

        public Sheet(FrameworkElement view) { View = view; }
        internal Rect At { get { return new Rect(X.At, Y.At, Math.Max(0, W.At), Math.Max(0, H.At)); } }
        internal bool IsStill { get { return X.IsStill(.1) && Y.IsStill(.1) && W.IsStill(.1) && H.IsStill(.1) && Thin.IsStill(.004) && Ink.IsStill(.004); } }
        /// <summary>Something else is written on it now, which fades in.</summary>
        public void Fresh() { if (Placed) Ink.Jump(0); }
        internal void Rest() { foreach (Spring s in new[] { X, Y, W, H, Thin, Ink }) s.Jump(s.To); }
    }

    /// <summary>
    /// The painted ground of the window with its sheets. A sheet grows, moves and gives way by springs that can change their
    /// mind at any time, and the paint around it is worked out afresh for every picture. Nothing runs while nothing moves.
    /// </summary>
    public sealed class Ground : Panel
    {
        private const double Corner = 14;
        private readonly List<Sheet> _sheets = new List<Sheet>();
        private readonly Picture _paint = new Picture();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _last;
        private bool _moving;

        /// <summary>Gives every sheet its place for this size. Called whenever something may have changed.</summary>
        public Action<Size> Arranging;
        /// <summary>Everything is where it belongs at once.</summary>
        public bool Calm;

        public Ground()
        {
            Children.Add(_paint);
            Look.Changed += () => { _paint.Forget(); InvalidateArrange(); };
            Loaded += delegate { Calm = !SystemParameters.ClientAreaAnimation; };
            Unloaded += delegate { Watch(false); };
        }

        public IEnumerable<Sheet> Sheets { get { return _sheets; } }

        public void Add(Sheet s) { _sheets.Add(s); Children.Add(s.View); }

        /// <summary>Its coat has changed, and nothing else.</summary>
        public void Refresh(Sheet s) { s.Thin.To = s.Coat; if (Calm) s.Rest(); InvalidateArrange(); }

        /// <summary>The paint closes over it, then it is gone.</summary>
        public void Remove(Sheet s)
        {
            s.To = new Rect();
            s.View.IsHitTestVisible = false;
            if (Calm || !IsLoaded) { _sheets.Remove(s); Children.Remove(s.View); } else s.Leaving = true;
            InvalidateMeasure();
        }

        protected override Size MeasureOverride(Size size)
        {
            if (Arranging != null) Arranging(size);
            _paint.Measure(size);
            foreach (Sheet s in _sheets)
            {
                Aim(s);
                if (s.To.Width > 0) s.View.Measure(s.To.Size);
            }
            return size;
        }

        private void Aim(Sheet s)
        {
            bool gone = s.Leaving || s.To.Width <= 0 || s.To.Height <= 0;
            Rect to = gone ? new Rect(s.X.At + s.W.At / 2, s.Y.At + s.H.At / 2, 0, 0) : s.To;
            if (!s.Placed && !gone)
            {
                // It opens in the paint from its own middle, not from a corner.
                s.X.Jump(to.X + to.Width * .08); s.Y.Jump(to.Y + to.Height * .12); s.W.Jump(to.Width * .84); s.H.Jump(to.Height * .76);
                s.Thin.Jump(1); s.Ink.Jump(0);
                s.Placed = true;
                if (Calm || !IsLoaded) { s.X.Jump(to.X); s.Y.Jump(to.Y); s.W.Jump(to.Width); s.H.Jump(to.Height); s.Thin.Jump(s.Coat); s.Ink.Jump(1); }
            }
            s.X.To = to.X; s.Y.To = to.Y; s.W.To = to.Width; s.H.To = to.Height;
            s.Thin.To = s.Coat; s.Ink.To = gone ? 0 : 1;
            if (Calm || !IsLoaded) s.Rest();
        }

        /// <summary>While the window itself is being resized, its sheets keep up with it.</summary>
        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            if (info.PreviousSize.Width > 0) foreach (Sheet s in _sheets) if (s.Placed && !s.Leaving) { s.X.Jump(s.X.To); s.Y.Jump(s.Y.To); s.W.Jump(s.W.To); s.H.Jump(s.H.To); }
            InvalidateArrange();
        }

        protected override Size ArrangeOverride(Size size)
        {
            _paint.Arrange(new Rect(size));
            foreach (Sheet s in _sheets)
            {
                Rect at = s.At;
                bool there = s.Placed && at.Width > 1 && at.Height > 1;
                s.View.Visibility = there ? Visibility.Visible : Visibility.Hidden;
                if (!there) continue;
                Size full = s.To.Width > 0 ? s.To.Size : at.Size;
                s.View.Arrange(new Rect(at.TopLeft, full));
                s.View.Opacity = s.Ink.At;
                s.View.Clip = at.Width < full.Width - .5 || at.Height < full.Height - .5 ? new RectangleGeometry(new Rect(0, 0, Math.Max(0, at.Width - 4), Math.Max(0, at.Height - 4))) : null;
            }
            _paint.Draw(size, _sheets.Where(s => s.Placed).Select(s => new PaintedSheet { At = s.At, Coat = s.Thin.At }).ToList(), Corner);
            Watch(_sheets.Any(s => !s.IsStill || s.Leaving));
            return size;
        }

        private void Watch(bool on)
        {
            if (on == _moving) return;
            _moving = on;
            _last = _clock.Elapsed.TotalSeconds;
            if (on) CompositionTarget.Rendering += OnFrame; else CompositionTarget.Rendering -= OnFrame;
        }

        private void OnFrame(object sender, EventArgs e)
        {
            double at = _clock.Elapsed.TotalSeconds, dt = Math.Min(at - _last, .05);
            if (dt < .004) return; // WPF sometimes asks twice for the same picture.
            _last = at;
            foreach (Sheet s in _sheets) foreach (Spring p in new[] { s.X, s.Y, s.W, s.H, s.Thin, s.Ink }) p.Step(dt);
            foreach (Sheet s in _sheets.Where(s => s.IsStill).ToList())
            {
                s.Rest();
                if (!s.Leaving) continue;
                _sheets.Remove(s);
                Children.Remove(s.View);
            }
            InvalidateArrange();
        }

        /// <summary>The paint itself. Only what has changed since the last time is painted again.</summary>
        private sealed class Picture : FrameworkElement
        {
            private int[] _pixels;
            private WriteableBitmap _sheet;
            private List<PaintedSheet> _last;
            private int _w, _h;
            private double _unit;

            public Picture() { IsHitTestVisible = false; }
            public void Forget() { _last = null; }

            public void Draw(Size size, List<PaintedSheet> sheets, double corner)
            {
                double unit = VisualTreeHelper.GetDpi(this).DpiScaleX;
                int w = (int)Math.Ceiling(size.Width * unit), h = (int)Math.Ceiling(size.Height * unit);
                if (w <= 0 || h <= 0) return;
                if (_sheet == null || w != _w || h != _h || unit != _unit)
                {
                    _w = w; _h = h; _unit = unit;
                    _pixels = new int[w * h];
                    _sheet = new WriteableBitmap(w, h, 96 * unit, 96 * unit, PixelFormats.Pbgra32, null);
                    _last = null;
                    InvalidateVisual();
                }
                Int32Rect part = Changed(sheets);
                _last = sheets;
                if (part.Width <= 0) return;
                if (Look.Plain) { InvalidateVisual(); return; }
                Paint.Around(_pixels, w, h, part, sheets, corner, unit, Look.Paint, Look.PaintLight, Look.PaintDense, Look.Paper, Look.Coat);
                _sheet.WritePixels(part, _pixels, w * 4, part.X, part.Y);
            }

            private Int32Rect Changed(List<PaintedSheet> now)
            {
                if (_last == null || _last.Count != now.Count) return new Int32Rect(0, 0, _w, _h);
                Rect all = Rect.Empty;
                for (int i = 0; i < now.Count; i++)
                    if (now[i].At != _last[i].At || now[i].Coat != _last[i].Coat) { all.Union(now[i].At); all.Union(_last[i].At); }
                if (all.IsEmpty) return new Int32Rect(0, 0, 0, 0);
                all.Inflate(18, 18);
                int l = Math.Max(0, (int)(all.X * _unit)), t = Math.Max(0, (int)(all.Y * _unit)), r = Math.Min(_w, (int)(all.Right * _unit) + 1), b = Math.Min(_h, (int)(all.Bottom * _unit) + 1);
                return new Int32Rect(l, t, Math.Max(0, r - l), Math.Max(0, b - t));
            }

            protected override void OnRender(DrawingContext d)
            {
                if (_sheet == null) return;
                if (!Look.Plain) { d.DrawImage(_sheet, new Rect(0, 0, _w / _unit, _h / _unit)); return; }
                d.DrawRectangle(SystemColors.WindowBrush, null, new Rect(0, 0, _w / _unit, _h / _unit));
                if (_last != null) foreach (PaintedSheet s in _last) d.DrawRoundedRectangle(null, new Pen(SystemColors.WindowTextBrush, 1.5), s.At, 14, 14);
            }
        }
    }
}
