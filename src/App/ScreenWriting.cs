using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Glide.Core;
using Drawing = Glide.Core.Drawing;

namespace Glide.App
{
    /// <summary>
    /// Shows what Claude writes and draws, each thing in a window of its own that clicks pass through. Unlike the bar it
    /// is part of every screenshot and shared screen: others should see it, and Claude can check it.
    /// </summary>
    public sealed class ScreenWriting : IBoardView
    {
        private readonly Dictionary<string, Sheet> _sheets = new Dictionary<string, Sheet>(StringComparer.OrdinalIgnoreCase);
        private readonly Func<IntPtr> _below;
        private bool _visible = true;

        /// <param name="below">Brings what has to stay on top of the writing in front, and says which of its windows is the lowest.</param>
        public ScreenWriting(Func<IntPtr> below) { _below = below; }

        /// <summary>False while something else is in front of what the marks belong to.</summary>
        public bool Visible
        {
            get { return _visible; }
            set
            {
                if (_visible == value) return;
                _visible = value;
                foreach (Sheet s in _sheets.Values) s.Fade(value);
            }
        }

        // ----- whether marks still lie on what they were made for -----

        /// <summary>The window a mark points into, as it was at that moment.</summary>
        private struct Ground { public IntPtr Window; public RectI At; public string Title; }
        private readonly Dictionary<string, Ground> _grounds = new Dictionary<string, Ground>(StringComparer.OrdinalIgnoreCase);

        private static Ground GroundOf(Drawing d)
        {
            var g = new Ground { Window = WindowAt(d.Kind == ActionKind.Arrow ? d.To : Middle(d.Around)) };
            if (g.Window == IntPtr.Zero) return g;
            g.At = Native.WindowBounds(g.Window);
            // A count of new mail or a star for unsaved changes does not make it another page.
            g.Title = System.Text.RegularExpressions.Regex.Replace(Native.WindowText(g.Window), @"^(\(\d+\+?\)|\*|\s)+", "");
            return g;
        }

        private static PointI Middle(RectI r) { return new PointI(r.X + r.Width / 2, r.Y + r.Height / 2); }

        /// <summary>What lies there below the marks, which let everything through.</summary>
        private static IntPtr WindowAt(PointI p)
        {
            IntPtr hit = Native.WindowFromPoint(new Native.POINT { X = p.X, Y = p.Y });
            return hit == IntPtr.Zero ? hit : Native.GetAncestor(hit, Native.GA_ROOT);
        }

        /// <summary>A window that itself always stays on top comes in front of its marks as soon as it is clicked. This puts them back.</summary>
        public void StayOnTop()
        {
            if (!_sheets.Values.Any(s => s.Over != IntPtr.Zero && Native.IsAbove(s.Over, s.Handle))) return;
            // The bar has to stay in front of the writing, so it goes first.
            IntPtr bar = _below();
            foreach (Sheet s in _sheets.Values) s.GoBehind(bar);
        }

        /// <summary>False if a window that is marked has moved, shows another page or lies behind something else.</summary>
        public bool StillBelongs(IEnumerable<Drawing> all)
        {
            foreach (Drawing d in all.Where(d => d.PointsAtSomething))
            {
                Ground was, now = GroundOf(d);
                if (_grounds.TryGetValue(d.Id, out was) && (was.Window != now.Window || !was.At.Equals(now.At) || was.Title != now.Title)) return false;
            }
            return true;
        }

        /// <summary>True if the mouse or the keyboard is in a window that has marks on it.</summary>
        public bool AreOverPointerOrFront(IEnumerable<Drawing> all)
        {
            Native.POINT p;
            Native.GetCursorPos(out p);
            IntPtr hit = Native.WindowFromPoint(p), root = hit == IntPtr.Zero ? hit : Native.GetAncestor(hit, Native.GA_ROOT), front = Native.GetForegroundWindow();
            return all.Where(d => d.PointsAtSomething).Any(d => { Ground g; return _grounds.TryGetValue(d.Id, out g) && (g.Window == root || g.Window == front); });
        }

        private static RectI MonitorAt(PointI p) { List<RectI> all = ScreenCapture.Monitors(); return all.Where(m => m.Contains(p)).DefaultIfEmpty(all[0]).First(); }

        public RectI Measure(Drawing d)
        {
            if (d.Kind == ActionKind.Write)
            {
                RectI monitor = d.At.HasValue ? MonitorAt(d.At.Value) : MonitorAt(new PointI());
                return new TextLook(d, monitor, Native.ScaleAt(monitor)).Box;
            }
            PointI near = d.Kind == ActionKind.Arrow ? d.To : d.Kind == ActionKind.Draw ? new PointI(d.Map.Region.X, d.Map.Region.Y) : new PointI(d.Around.X, d.Around.Y);
            RectI whole = MonitorAt(near);
            double unit = Native.ScaleAt(whole);
            double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue, wide = (d.Size ?? 3 * unit) / 2;
            foreach (Point p in Hand.Draw(d, unit).SelectMany(s => s.Points)) { l = Math.Min(l, p.X); t = Math.Min(t, p.Y); r = Math.Max(r, p.X); b = Math.Max(b, p.Y); }
            return new RectI((int)(l - wide), (int)(t - wide), (int)(r - l + 2 * wide) + 1, (int)(b - t + 2 * wide) + 1).Intersect(whole);
        }

        public void Show(Drawing d)
        {
            Sheet old;
            bool had = _sheets.TryGetValue(d.Id, out old);
            RectI monitor = MonitorAt(Middle(d.Box));
            IntPtr bar = _below(), under = WindowAt(d.Kind == ActionKind.Arrow ? d.To : Middle(d.Box));
            // Something that only changes does not come in all over again.
            _sheets[d.Id] = new Sheet(Make(d, monitor), !had, bar) { Over = under == bar ? IntPtr.Zero : under };
            if (had) old.Leave();
            if (!_visible) Visible = true;
            if (d.PointsAtSomething) _grounds[d.Id] = GroundOf(d); else _grounds.Remove(d.Id);
        }

        public void Remove(Drawing d)
        {
            _grounds.Remove(d.Id);
            Sheet s;
            if (!_sheets.TryGetValue(d.Id, out s)) return;
            _sheets.Remove(d.Id);
            s.Leave();
        }

        /// <summary>The finished look of something, ready for a window or a picture.</summary>
        public static Paper Make(Drawing d, RectI monitor)
        {
            double unit = Native.ScaleAt(monitor);
            return d.Kind == ActionKind.Write ? (Paper)new TextPaper(new TextLook(d, monitor, unit)) : new LinePaper(d, monitor, unit);
        }

        /// <summary>One window, exactly as large as what it shows.</summary>
        private sealed class Sheet
        {
            private readonly Window _window;
            private readonly Paper _paper;
            public readonly IntPtr Handle;
            /// <summary>The window it lies on.</summary>
            public IntPtr Over;

            public Sheet(Paper paper, bool comesIn, IntPtr below)
            {
                _paper = paper;
                _window = new Window
                {
                    Title = "Glide writing", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true,
                    ShowInTaskbar = false, ShowActivated = false, Focusable = false, IsHitTestVisible = false, ResizeMode = ResizeMode.NoResize,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, Width = 1, Height = 1, Content = paper
                };
                IntPtr handle = Handle = new WindowInteropHelper(_window).EnsureHandle();
                Native.SetWindowLong(handle, Native.GWL_EXSTYLE, Native.GetWindowLong(handle, Native.GWL_EXSTYLE) | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED);
                Native.NeverFullScreen(handle);
                RectI at = paper.Place;
                // First to its monitor, whose scaling then counts, and only then to its size.
                Native.SetWindowPos(handle, IntPtr.Zero, at.X, at.Y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                double scale = HwndSource.FromHwnd(handle).CompositionTarget.TransformToDevice.M11;
                paper.RenderTransform = new ScaleTransform(1 / scale, 1 / scale);
                _window.Width = at.Width / scale;
                _window.Height = at.Height / scale;
                paper.Begin(comesIn && SystemParameters.ClientAreaAnimation);
                _window.Show();
                Native.SetWindowPos(handle, below == IntPtr.Zero ? new IntPtr(-1) : below, at.X, at.Y, at.Width, at.Height, Native.SWP_NOACTIVATE);
            }

            public void GoBehind(IntPtr bar) { Native.SetWindowPos(Handle, bar == IntPtr.Zero ? new IntPtr(-1) : bar, 0, 0, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOACTIVATE); }

            public void Fade(bool visible) { _paper.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(visible ? 1 : 0, TimeSpan.FromMilliseconds(visible ? 140 : 100))); }

            public void Leave()
            {
                _paper.End();
                var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 110 : 0));
                fade.Completed += delegate { _window.Close(); };
                _paper.BeginAnimation(UIElement.OpacityProperty, fade);
            }
        }
    }

    /// <summary>Something that comes onto the screen and then keeps still. Draws in physical pixels.</summary>
    public abstract class Paper : FrameworkElement
    {
        /// <summary>The part of the screen it covers, haze included.</summary>
        public RectI Place { get; protected set; }
        private readonly Stopwatch _clock = new Stopwatch();
        /// <summary>Seconds since it began. Large once it is finished.</summary>
        protected double Time = 100;
        protected abstract double Seconds { get; }

        protected Paper()
        {
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        }

        public void Begin(bool moving)
        {
            if (!moving) return;
            Time = 0;
            _clock.Restart();
            CompositionTarget.Rendering += Next;
        }

        public void End() { CompositionTarget.Rendering -= Next; }

        /// <summary>Shows it as it is at this moment, for pictures.</summary>
        public void At(double seconds) { Time = seconds; InvalidateVisual(); }

        private void Next(object sender, EventArgs e)
        {
            Time = _clock.Elapsed.TotalSeconds;
            if (Time >= Seconds) { Time = 100; End(); }
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size available) { return new Size(Place.Width, Place.Height); }
        protected override Size ArrangeOverride(Size final) { return new Size(Place.Width, Place.Height); }
        /// <summary>The element is larger than its window as long as it counts in physical pixels, so WPF must not cut it off.</summary>
        protected override Geometry GetLayoutClip(Size slot) { return null; }
    }

    /// <summary>Where the letters of a text go and how much room they take.</summary>
    public sealed class TextLook
    {
        public readonly double Unit, PadX, PadY;
        public readonly int Letters, Ground;
        public readonly bool Bare;
        public readonly FormattedText Text;
        /// <summary>The painted body on the screen.</summary>
        public readonly RectI Box;
        private static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI"), BigFont = new FontFamily("Segoe UI Variable Display, Segoe UI");

        public TextLook(Drawing d, RectI monitor, double unit)
        {
            Unit = unit;
            Bare = d.Bare;
            Colours.ForText(d, out Letters, out Ground);
            double size = Math.Max(9 * unit, Math.Min(d.Size ?? 16 * unit, monitor.Height * 0.8)), margin = 8 * unit;
            bool big = size > 26 * unit;
            // Large letters stand closer together and need less room around them.
            PadX = Bare ? 0 : Math.Min(15 * unit + (size - 16 * unit) * 0.26, size * 1.1);
            PadY = Bare ? 0 : Math.Min(9 * unit + (size - 16 * unit) * 0.06, size * 0.6);
            double widest = monitor.Width - 2 * margin - 2 * PadX;
            Text = new FormattedText(d.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(big ? BigFont : Font, FontStyles.Normal, big ? FontWeights.SemiBold : FontWeights.Medium, FontStretches.Normal), size, Brush(Letters), 1)
            {
                MaxTextWidth = Math.Max(size * 2, Math.Min(widest, d.MaxWidth ?? Math.Max(320 * unit, size * 20))),
                LineHeight = size * (big ? 1.18 : 1.4),
                Trimming = TextTrimming.None
            };
            int w = (int)Math.Ceiling(Text.WidthIncludingTrailingWhitespace + 2 * PadX), h = (int)Math.Ceiling(Text.Height + 2 * PadY);
            PointI at = d.At ?? new PointI(monitor.X + (monitor.Width - w) / 2, monitor.Y + (monitor.Height - h) / 2);
            Box = new RectI(Within(at.X, w, monitor.X, monitor.Right, margin), Within(at.Y, h, monitor.Y, monitor.Bottom, margin), w, h);
        }

        private static int Within(int at, int size, int from, int to, double margin) { return (int)Math.Max(from + margin, Math.Min(at, to - margin - size)); }

        public static Brush Brush(int c)
        {
            var b = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c));
            b.Freeze();
            return b;
        }
    }

    /// <summary>A text on Glide's paint. A drop of it lands at the left and spreads to its full size, and the words come in once there is room for them.</summary>
    public sealed class TextPaper : Paper
    {
        /// <summary>More pixels than this cannot be painted anew for every frame.</summary>
        private const int Movable = 700000;
        private readonly TextLook _look;
        private readonly int _haze;
        private readonly int[] _pixels;
        private readonly WriteableBitmap _sheet;
        private double _painted = -1;

        public TextPaper(TextLook look)
        {
            _look = look;
            RectI b = look.Box;
            _haze = (int)Math.Ceiling((look.Bare ? 5 : Paint.BodyHaze) * look.Unit);
            Place = new RectI(b.X - _haze, b.Y - _haze, b.Width + 2 * _haze, b.Height + 2 * _haze);
            if (look.Bare) return;
            _pixels = new int[Place.Width * Place.Height];
            _sheet = Paint.Sheet(Place.Width, Place.Height);
        }

        protected override double Seconds { get { return 0.5; } }

        protected override void OnRender(DrawingContext dc)
        {
            bool grows = _pixels != null && _pixels.Length <= Movable;
            double room = grows ? Motion.Spring(Time, 0.28, 0.88) : 1, seen = Math.Min(1, Time / 0.07), words = grows ? Motion.Smooth(0.72, 0.98, room) : seen;
            if (_pixels != null)
            {
                double w = _look.Box.Width, h = _look.Box.Height, low = Math.Min(h, 26 * _look.Unit), nowW = low + (w - low) * room, nowH = low + (h - low) * (grows ? Motion.Spring(Time, 0.28, 0.93) : 1);
                if (_painted != nowW + nowH)
                {
                    Paint.Body(_pixels, Place.Width, Place.Height, new Rect(_haze, _haze + (h - nowH) / 2, nowW, nowH), Math.Max(22, Math.Min(40, h / _look.Unit * 0.15)), _look.Unit, _look.Ground);
                    _sheet.WritePixels(new Int32Rect(0, 0, Place.Width, Place.Height), _pixels, Place.Width * 4, 0);
                    _painted = nowW + nowH;
                }
                dc.PushOpacity(seen);
                dc.DrawImage(_sheet, new Rect(0, 0, Place.Width, Place.Height));
                dc.Pop();
            }
            if (words <= 0) return;
            var at = new Point(_haze + _look.PadX, _haze + _look.PadY);
            dc.PushOpacity(words);
            if (_look.Bare)
            {
                // Bare letters get a breath of the opposite colour, so that they can be read on any ground.
                Geometry shape = _look.Text.BuildGeometry(at);
                foreach (double wide in new[] { 7.0, 4.5, 2.5 }) dc.DrawGeometry(null, new Pen(Soft(_look.Ground, 0.16), wide * _look.Unit) { LineJoin = PenLineJoin.Round }, shape);
            }
            dc.DrawText(_look.Text, at);
            dc.Pop();
        }

        private static Brush Soft(int c, double opacity)
        {
            var b = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)) { Opacity = opacity };
            b.Freeze();
            return b;
        }
    }

    /// <summary>Lines that are drawn before the user's eyes, one after the other, at the speed of a quick hand.</summary>
    public sealed class LinePaper : Paper
    {
        private readonly List<Stroke> _lines;
        private readonly WriteableBitmap _sheet;
        private readonly Pen _pen;
        private readonly double _length, _seconds;

        public LinePaper(Drawing d, RectI monitor, double unit)
        {
            int haze = (int)Math.Ceiling(Paint.LineHaze * unit);
            Place = new RectI(d.Box.X - haze, d.Box.Y - haze, d.Box.Width + 2 * haze, d.Box.Height + 2 * haze).Intersect(monitor);
            _lines = Hand.Draw(d, unit);
            foreach (Stroke s in _lines) for (int i = 0; i < s.Points.Length; i++) s.Points[i] = new Point(s.Points[i].X - Place.X, s.Points[i].Y - Place.Y);
            var pixels = new int[Place.Width * Place.Height];
            Paint.Lines(pixels, Place.Width, Place.Height, _lines, unit, d.Colour ?? Colours.Dense);
            _sheet = Paint.Sheet(Place.Width, Place.Height);
            _sheet.WritePixels(new Int32Rect(0, 0, Place.Width, Place.Height), pixels, Place.Width * 4, 0);
            // A pen that uncovers the finished drawing. So the line has its flecks from the start.
            var uncover = new ImageBrush(_sheet) { ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, Place.Width, Place.Height), ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, Stretch = Stretch.Fill };
            _pen = new Pen(uncover, (d.Size ?? 3 * unit) * 1.3 + 2 * haze) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            _length = _lines.Sum(s => s.Length);
            _seconds = Math.Max(0.18, Math.Min(0.6, 0.15 + _length / unit * 0.00042));
        }

        protected override double Seconds { get { return _seconds; } }

        protected override void OnRender(DrawingContext dc)
        {
            if (Time >= _seconds) { dc.DrawImage(_sheet, new Rect(0, 0, Place.Width, Place.Height)); return; }
            double left = _length * Motion.Smooth(0, 1, Time / _seconds);
            foreach (Stroke s in _lines)
            {
                if (left <= 0) return;
                int to = Math.Min(s.Points.Length - 1, (int)(s.Points.Length * Math.Min(1, left / Math.Max(s.Length, 0.01))));
                left -= s.Length;
                var line = new StreamGeometry();
                using (StreamGeometryContext c = line.Open())
                {
                    c.BeginFigure(s.Points[0], false, false);
                    for (int i = 6; i < to; i += 6) c.LineTo(s.Points[i], true, true);
                    c.LineTo(s.Points[to], true, true);
                }
                line.Freeze();
                dc.DrawGeometry(null, _pen, line);
            }
        }
    }

    /// <summary>The curves things move by.</summary>
    public static class Motion
    {
        /// <summary>From 0 to 1 like a weight on a spring that starts at rest.</summary>
        /// <param name="response">Seconds of one swing. Smaller is quicker.</param>
        /// <param name="damping">1 comes to rest without going too far, less than that goes a little beyond.</param>
        public static double Spring(double seconds, double response, double damping)
        {
            if (seconds <= 0) return 0;
            if (seconds > response * 6) return 1;
            double w = 2 * Math.PI / response, fall = Math.Exp(-damping * w * seconds);
            if (damping >= 1) return 1 - fall * (1 + w * seconds);
            double swing = w * Math.Sqrt(1 - damping * damping);
            return 1 - fall * (Math.Cos(swing * seconds) + damping * w / swing * Math.Sin(swing * seconds));
        }

        public static double Smooth(double from, double to, double v) { double t = Math.Max(0, Math.Min(1, (v - from) / (to - from))); return t * t * (3 - 2 * t); }
    }
}
