using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace Glide.Core
{
    /// <summary>The screen cannot be read right now. The task waits with this text and goes on by itself.</summary>
    public sealed class ScreenUnavailableException : Exception
    {
        /// <summary>This hardly ever comes back, so there is no point in waiting for long.</summary>
        public readonly bool ForGood;
        public ScreenUnavailableException(string message, bool forGood = false) : base(message) { ForGood = forGood; }
    }

    public sealed class AppWindow
    {
        public IntPtr Handle;
        public uint ProcessId;
        public string ProcessName;
        public string Title;
        public override string ToString() { return TargetInfo.Shorten(Title, 60); }
    }

    /// <summary>Takes pictures of one monitor, or of one app's window. All positions are physical pixels.</summary>
    public sealed class ScreenCapture : IScreen
    {
        /// <summary>Claude Code compresses any bigger picture once more, which blurs small print.</summary>
        public const int MaxBytes = 480000;
        private readonly RectI _monitor;
        private readonly AppWindow _window;
        private readonly int _longEdge;
        private readonly LiveView _live;

        /// <param name="live">The live view of this monitor. Without it, waiting for the screen is a guess.</param>
        public ScreenCapture(RectI monitor, AppWindow onlyWindow, int longEdge, LiveView live = null)
        {
            _monitor = monitor; _window = onlyWindow; _longEdge = longEdge; _live = live;
        }

        public Screenshot Capture()
        {
            if (!Native.IsNormalDesktopActive())
                throw new ScreenUnavailableException("Windows is showing the lock screen or an administrator prompt. Glide goes on once you have dealt with it.");
            RectI bounds = Bounds();
            RectI region = _window == null ? bounds : WithDialogs(bounds);
            region = region.Intersect(Native.VirtualScreen());
            if (region.Width < 1 || region.Height < 1) throw new ScreenUnavailableException("The window is off the screen. Glide goes on once it is back.");
            int w, h;
            CoordinateMapper.FitWithin(region.Width, region.Height, _longEdge, out w, out h);
            var shot = new Screenshot { Mapper = new CoordinateMapper(region, w, h), Bounds = bounds };
            List<EncodedImage> passed = _live == null ? null : _live.See();
            if (passed != null) shot.Passed = passed;
            using (Bitmap frame = passed != null && _window == null ? _live.Picture() : null)
                shot.Image = frame == null ? Grab(region, w, h) : Look(frame, region, w, h);
            return shot;
        }

        /// <summary>The live view as it was seen last: whole, or only what is new in it.</summary>
        private EncodedImage Look(Bitmap frame, RectI region, int w, int h)
        {
            double x = (double)w / frame.Width, y = (double)h / frame.Height;
            List<RectI> parts = _live.News == null ? null : PartsOf(_live.News.Select(r => new RectI((int)(r.X * x), (int)(r.Y * y), (int)Math.Ceiling(r.Width * x), (int)Math.Ceiling(r.Height * y))).ToList(), w, h);
            EncodedImage look = parts == null ? Shrink(frame, w, h) : new EncodedImage { Width = w, Height = h };
            look.Look = _live.Look;
            look.Before = _live.Before;
            if (parts == null) return look;
            look.TakeWhole = delegate
            {
                using (Bitmap again = _live.Picture())
                {
                    EncodedImage whole = again == null ? Grab(region, w, h) : Shrink(again, w, h);
                    whole.Look = look.Look;
                    return whole;
                }
            };
            using (Bitmap small = w == frame.Width && h == frame.Height ? null : Smaller(frame, w, h))
                look.Parts = parts.Select(p =>
                {
                    using (Bitmap cut = (small ?? frame).Clone(new Rectangle(p.X, p.Y, p.Width, p.Height), PixelFormat.Format24bppRgb))
                    {
                        EncodedImage part = Encode(cut);
                        part.X = p.X;
                        part.Y = p.Y;
                        return part;
                    }
                }).ToList();
            return look;
        }

        // Claude counts a picture in squares of 28 pixels. A part also costs the words that say where it is.
        private const int Square = 28, WordsOfPart = 25, MostParts = 5;
        private static int Cost(int w, int h) { return ((w + Square - 1) / Square) * ((h + Square - 1) / Square); }
        private static int Cost(RectI r) { return WordsOfPart + Cost(r.Width, r.Height); }

        /// <summary>
        /// The cut-outs that show these areas with a little of what is around them, joined wherever that costs less than two.
        /// Null if the whole picture hardly costs more.
        /// </summary>
        public static List<RectI> PartsOf(List<RectI> news, int w, int h)
        {
            if (news.Count > 40) return null;
            var screen = new RectI(0, 0, w, h);
            var parts = news.Select(r =>
            {
                int wide = Math.Max(r.Width + 32, 8 * Square), high = Math.Max(r.Height + 32, 3 * Square);
                int x = Math.Max(0, Math.Min(w - wide, r.X + r.Width / 2 - wide / 2)), y = Math.Max(0, Math.Min(h - high, r.Y + r.Height / 2 - high / 2));
                return new RectI(x, y, wide, high).Intersect(screen);
            }).ToList();
            while (true)
            {
                int least = parts.Count > MostParts ? int.MaxValue : 0, one = -1, two = -1;
                RectI joined = screen;
                for (int i = 0; i < parts.Count; i++)
                    for (int k = i + 1; k < parts.Count; k++)
                    {
                        RectI a = parts[i], b = parts[k];
                        int l = Math.Min(a.X, b.X), t = Math.Min(a.Y, b.Y);
                        var both = new RectI(l, t, Math.Max(a.Right, b.Right) - l, Math.Max(a.Bottom, b.Bottom) - t);
                        int more = Cost(both) - Cost(a) - Cost(b);
                        if (more < least) { least = more; one = i; two = k; joined = both; }
                    }
                if (one < 0) break;
                parts[one] = joined;
                parts.RemoveAt(two);
            }
            return parts.Sum(p => Cost(p)) * 10 <= Cost(w, h) * 9 ? parts : null;
        }

        // ----- the live view -----

        private RectI Area()
        {
            try { return Bounds(); }
            catch (ScreenUnavailableException) { return _monitor; }
        }

        public void Mark() { if (_live != null) _live.Mark(Area()); }

        public void Settle(Reaction expected, RunControl control)
        {
            if (_live != null) _live.Settle(expected, control);
            else control.Sleep(expected == Reaction.Between ? 60 : 700);
        }

        public bool LooksDifferent(PointI screenPoint) { return _live != null && _live.LooksDifferent(screenPoint); }

        public void Hold(bool on) { if (_live != null) _live.Hold(on); }

        public bool WaitForChange(RectI? screenArea, int longestMs, RunControl control)
        {
            if (_live != null) return _live.WaitForChange(screenArea ?? Area(), longestMs, control);
            control.Sleep(Math.Min(longestMs, 3000));
            return true;
        }

        public EncodedImage CaptureRegion(RectI area)
        {
            area = area.Intersect(Native.VirtualScreen());
            if (area.Width < 1 || area.Height < 1) throw new ProtocolException("That region is empty.");
            int w, h;
            ZoomSize(area.Width, area.Height, Math.Min(1, (double)_longEdge / Math.Max(_monitor.Width, _monitor.Height)), _longEdge, out w, out h);
            return Grab(area, w, h);
        }

        /// <summary>
        /// How large a zoom is. Enlarging a small area helps Claude read small print. A large one would cost more than the
        /// whole screen, so it is not enlarged. It is never smaller than in the picture Claude has either: small print is
        /// about 8 pixels high there, and in a test Claude began to misread letters below 7.
        /// </summary>
        /// <param name="shown">Pixels in that picture for one pixel of the screen.</param>
        public static void ZoomSize(int width, int height, double shown, int longEdge, out int w, out int h)
        {
            int longer = Math.Max(width, height);
            double scale = Math.Min(Math.Min(3.0, 1200.0 / longer), Math.Sqrt(800.0 * Square * Square / ((double)width * height)));
            scale = Math.Min(Math.Max(scale, shown), (double)longEdge / longer);
            w = Math.Max(1, (int)Math.Round(width * scale));
            h = Math.Max(1, (int)Math.Round(height * scale));
        }

        public bool IsCurrent(Screenshot shot)
        {
            try { return Bounds().Equals(shot.Bounds); }
            catch (ScreenUnavailableException) { return false; }
        }

        public PointI PointerPosition()
        {
            Native.POINT p;
            Native.GetCursorPos(out p);
            return new PointI(p.X, p.Y);
        }

        private RectI Bounds()
        {
            if (_window == null)
            {
                var monitors = Monitors();
                if (monitors.Contains(_monitor)) return _monitor;
                throw new ScreenUnavailableException("The monitor was switched off or its resolution changed, so the task ended. Say it again to go on there.", true);
            }
            if (!Native.IsWindow(_window.Handle)) throw new ScreenUnavailableException("The window you limited the task to was closed, so the task ended.", true);
            if (Native.IsIconic(_window.Handle) || !Native.IsWindowVisible(_window.Handle))
                throw new ScreenUnavailableException("The window you chose is minimised. Glide goes on once it is open.");
            return Native.WindowBounds(_window.Handle);
        }

        /// <summary>Includes dialogs of the same app, such as Save As, which can stick out of the main window.</summary>
        private RectI WithDialogs(RectI r)
        {
            foreach (var w in Windows(true))
            {
                if (w.ProcessId != _window.ProcessId || w.Handle == _window.Handle || Native.WindowClass(w.Handle) != "#32770") continue;
                RectI d = Native.WindowBounds(w.Handle);
                int l = Math.Min(r.X, d.X), t = Math.Min(r.Y, d.Y);
                r = new RectI(l, t, Math.Max(r.Right, d.Right) - l, Math.Max(r.Bottom, d.Bottom) - t);
            }
            return r;
        }

        /// <summary>Main monitor first.</summary>
        public static List<RectI> Monitors()
        {
            var list = new List<RectI>();
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr m, IntPtr dc, ref Native.RECT r, IntPtr data)
            {
                list.Add(new RectI(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
                return true;
            }, IntPtr.Zero);
            return list.OrderBy(m => m.X == 0 && m.Y == 0 ? 0 : 1).ToList();
        }

        /// <summary>The monitor that shows the middle of this window, or the main one.</summary>
        public static RectI MonitorOf(IntPtr window)
        {
            RectI w = Native.WindowBounds(window);
            var middle = new PointI(w.X + w.Width / 2, w.Y + w.Height / 2);
            var all = Monitors();
            foreach (RectI m in all) if (m.Contains(middle)) return m;
            return all[0];
        }

        /// <summary>Open app windows, front to back. Skips hidden ones, this app's own, and Windows' shell parts.</summary>
        public static List<AppWindow> Windows(bool includeUntitled)
        {
            var list = new List<AppWindow>();
            uint own = (uint)Process.GetCurrentProcess().Id;
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h)) return true;
                int cloaked;
                if (Native.DwmGetWindowAttributeInt(h, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return true;
                string title = Native.WindowText(h);
                if (title.Length == 0 && !includeUntitled) return true;
                if (!includeUntitled && (Native.GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0) return true;
                string cls = Native.WindowClass(h);
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd") return true;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid == own) return true;
                string name = "";
                try { using (var p = Process.GetProcessById((int)pid)) name = p.ProcessName.ToLowerInvariant(); } catch (Exception) { }
                if (name == "textinputhost") return true;
                list.Add(new AppWindow { Handle = h, ProcessId = pid, ProcessName = name, Title = title });
                return true;
            }, IntPtr.Zero);
            return list;
        }

        private static EncodedImage Grab(RectI area, int w, int h)
        {
            using (var full = new Bitmap(area.Width, area.Height, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(full))
                {
                    IntPtr screen = Native.GetDC(IntPtr.Zero);
                    IntPtr target = g.GetHdc();
                    bool ok;
                    try { ok = Native.BitBlt(target, 0, 0, area.Width, area.Height, screen, area.X, area.Y, Native.SRCCOPY | Native.CAPTUREBLT); }
                    finally { g.ReleaseHdc(target); Native.ReleaseDC(IntPtr.Zero, screen); }
                    if (!ok) throw new ScreenUnavailableException("Windows would not let the screen be read. Glide goes on once the screen can be seen again.");
                }
                return Shrink(full, w, h);
            }
        }

        private static EncodedImage Shrink(Bitmap full, int w, int h)
        {
            if (w == full.Width && h == full.Height) return Encode(full);
            using (Bitmap small = Smaller(full, w, h)) return Encode(small);
        }

        private static Bitmap Smaller(Bitmap full, int w, int h)
        {
            var small = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(small))
            using (var edges = new ImageAttributes())
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                edges.SetWrapMode(WrapMode.TileFlipXY); // avoids a faint dark border
                g.DrawImage(full, new Rectangle(0, 0, w, h), 0, 0, full.Width, full.Height, GraphicsUnit.Pixel, edges);
            }
            return small;
        }

        public static EncodedImage Encode(Bitmap b)
        {
            using (var m = new MemoryStream())
            {
                b.Save(m, ImageFormat.Png);
                if (m.Length <= MaxBytes) return Encoded(b, m, "image/png");
            }
            ImageCodecInfo jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
            for (long quality = 90; ; quality -= 15)
            {
                using (var m = new MemoryStream())
                using (var options = new EncoderParameters(1))
                {
                    options.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                    b.Save(m, jpeg, options);
                    if (m.Length <= MaxBytes || quality <= 30) return Encoded(b, m, "image/jpeg");
                }
            }
        }

        private static EncodedImage Encoded(Bitmap b, MemoryStream m, string type) { return new EncodedImage { Bytes = m.ToArray(), MediaType = type, Width = b.Width, Height = b.Height }; }
    }
}