using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Glide.Core;

namespace Glide.Tests
{
    /// <summary>A screen that only exists in memory. A frame comes whenever something was painted.</summary>
    public sealed class PaintedScreen : IFrameSource
    {
        private readonly Bitmap _canvas = new Bitmap(1920, 1080, PixelFormat.Format32bppRgb);
        private int _painted, _sent;
        public volatile bool Lost;

        public PaintedScreen() { Paint(g => { g.Clear(Color.White); for (int y = 40; y < 1040; y += 40) Write(g, "The quick brown fox jumps over the lazy dog, line " + y, 60, y); }); }

        public int Width { get { return 1920; } }
        public int Height { get { return 1080; } }
        public int IntervalMs { get { return 16; } }

        public void Paint(Action<Graphics> draw)
        {
            lock (_canvas)
            {
                using (Graphics g = Graphics.FromImage(_canvas)) draw(g);
                _painted++;
            }
        }

        public static void Write(Graphics g, string text, int x, int y) { using (var f = new Font("Segoe UI", 16, GraphicsUnit.Pixel)) g.DrawString(text, f, Brushes.Black, x, y); }

        public bool Next(byte[] into, int waitMs)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                if (Lost) throw new FramesLostException();
                lock (_canvas)
                    if (_painted != _sent)
                    {
                        _sent = _painted;
                        BitmapData d = _canvas.LockBits(new Rectangle(0, 0, 1920, 1080), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                        Marshal.Copy(d.Scan0, into, 0, into.Length);
                        _canvas.UnlockBits(d);
                        return true;
                    }
                if (clock.ElapsedMilliseconds >= waitMs) return false;
                Thread.Sleep(2);
            }
        }

        public void Dispose() { _sent = 0; }
    }

    /// <summary>The live view of a painted screen.</summary>
    public sealed class PaintedDesk : IDisposable
    {
        /// <summary>Far away from every real monitor, so that the real pointer is never on it.</summary>
        public static readonly RectI Place = new RectI(100000, 100000, 1920, 1080);
        public readonly PaintedScreen Screen = new PaintedScreen();
        public readonly LiveView View;
        public readonly RunControl Control = new RunControl();
        private readonly List<Thread> _painters = new List<Thread>();
        private volatile bool _over;

        public PaintedDesk()
        {
            View = new LiveView(Place, () => Screen);
            Until(() => View.IsLive, "frames arrive");
            Thread.Sleep(250);
            View.See();
        }

        public static void Until(Func<bool> done, string what)
        {
            for (int i = 0; i < 300; i++) { if (done()) return; Thread.Sleep(10); }
            throw new Exception("never happened: " + what);
        }

        /// <summary>Paints over and over, like a video or a loading sign.</summary>
        public void Keep(RectI area, int forMs)
        {
            var clock = Stopwatch.StartNew();
            var t = new Thread(() =>
            {
                var random = new Random(1);
                while (!_over && clock.ElapsedMilliseconds < forMs)
                {
                    using (var b = new SolidBrush(Color.FromArgb(random.Next(256), random.Next(256), random.Next(256)))) Screen.Paint(g => g.FillRectangle(b, area.X, area.Y, area.Width, area.Height));
                    Thread.Sleep(33);
                }
            });
            _painters.Add(t);
            t.Start();
        }

        /// <summary>Like a real film: now this moves, now that, much of it not at all for a while, and then the whole picture changes.</summary>
        public void KeepFilm(RectI area, int forMs)
        {
            var clock = Stopwatch.StartNew();
            var t = new Thread(() =>
            {
                var random = new Random(1);
                int[] from = { 0, 0 };
                for (int frame = 0; !_over && clock.ElapsedMilliseconds < forMs; frame++)
                {
                    Screen.Paint(g =>
                    {
                        if (frame % 45 == 0) using (var b = new SolidBrush(Color.FromArgb(random.Next(256), random.Next(256), random.Next(256)))) g.FillRectangle(b, area.X, area.Y, area.Width, area.Height);
                        if (frame % 15 == 0) { from[0] = random.Next(area.Width / 3); from[1] = random.Next(area.Height / 3); }
                        for (int i = 0; i < 120; i++) using (var b = new SolidBrush(Color.FromArgb(random.Next(256), random.Next(256), random.Next(256)))) g.FillRectangle(b, area.X + from[0] + random.Next(area.Width * 2 / 3 - 40), area.Y + from[1] + random.Next(area.Height * 2 / 3 - 40), 40, 40);
                    });
                    Thread.Sleep(41);
                }
            });
            _painters.Add(t);
            t.Start();
        }

        public void After(int ms, Action<Graphics> draw)
        {
            var t = new Thread(() => { Thread.Sleep(ms); Screen.Paint(draw); });
            _painters.Add(t);
            t.Start();
        }

        /// <summary>How long it takes until the screen is thought to be ready after an action.</summary>
        public long Settle(Reaction expected)
        {
            View.Mark(Place);
            var clock = Stopwatch.StartNew();
            View.Settle(expected, Control);
            return clock.ElapsedMilliseconds;
        }

        public void Dispose() { _over = true; _painters.ForEach(t => t.Join()); View.Dispose(); }

        public static void Page(Graphics g) { g.Clear(Color.WhiteSmoke); for (int y = 20; y < 1040; y += 30) PaintedScreen.Write(g, "Another page altogether with other words on line " + y * 7, 200, y); }
        public static void Notice(Graphics g) { g.FillRectangle(Brushes.DarkSlateGray, 1500, 900, 380, 120); using (var f = new Font("Segoe UI", 20, GraphicsUnit.Pixel)) g.DrawString("Message sent. Undo", f, Brushes.White, 1530, 940); }
        public static void NoNotice(Graphics g) { g.FillRectangle(Brushes.White, 1500, 900, 380, 120); }
        public static void Between(long from, long to, long ms, string what) { Check.That(ms >= from && ms <= to, what + ": expected " + from + " to " + to + " ms but it took " + ms); }
    }

    /// <summary>A film that fills the screen, or a screen on which only something moves that is of no interest.</summary>
    public sealed class RestlessScreen : IFrameSource
    {
        private readonly bool _film;
        public volatile int Asked;
        public RestlessScreen(bool film) { _film = film; }
        public int Width { get { return 640; } }
        public int Height { get { return 360; } }
        public int IntervalMs { get { return 16; } }
        public bool Next(byte[] into, int waitMs)
        {
            int n = ++Asked;
            for (int i = 0; i < into.Length; i += 64) into[i] = (byte)(n * 7 + i);
            return _film;
        }
        public void Dispose() { }
    }

    [Suite(Parts = 3, Timed = true)]
    public static class RelaxedViewTests
    {
        private static int AskedIn(RestlessScreen screen, int ms) { int before = screen.Asked; Thread.Sleep(ms); return screen.Asked - before; }

        /// <summary>Glide listens for hours, and a film may be playing all the time.</summary>
        public static void WhileNobodyNeedsItOnlyALookNowAndThen()
        {
            var film = new RestlessScreen(true);
            using (var view = new LiveView(new RectI(0, 0, 640, 360), () => film) { Relaxed = true })
            {
                Thread.Sleep(150);
                int calm = AskedIn(film, 2000);
                Check.That(calm >= 3 && calm <= 5, "often enough to know what never rests, and no more: " + calm);
                Thread.Sleep(60);
                int before = film.Asked;
                view.Relaxed = false;
                Thread.Sleep(45);
                Check.That(film.Asked > before, "there is a fresh picture as soon as somebody needs one");
                int busy = AskedIn(film, 500);
                Check.That(busy >= 11, "and then many of them: " + busy);
            }
        }

        public static void TheFewLooksAreEnoughToKnowAFilm()
        {
            using (var d = new PaintedDesk())
            {
                d.KeepFilm(new RectI(300, 100, 1300, 740), 5000);
                d.View.Relaxed = true;
                Thread.Sleep(2400);
                d.View.Relaxed = false;
                Thread.Sleep(300);
                PaintedDesk.Between(150, 450, d.Settle(Reaction.Small), "typed text, right after waking");
                PaintedDesk.Between(800, 1300, d.Settle(Reaction.Big), "a click without effect");
            }
        }

        public static void TheFirstPictureAfterARestIsNotAnOldOne()
        {
            using (var d = new PaintedDesk())
                for (int i = 0; i < 5; i++)
                {
                    d.View.Relaxed = true;
                    Thread.Sleep(560 + i * 90);
                    Color now = Color.FromArgb(40 * i, 200, 90);
                    d.Screen.Paint(g => g.Clear(now));
                    d.View.Relaxed = false;
                    var clock = Stopwatch.StartNew();
                    d.View.See();
                    long took = clock.ElapsedMilliseconds;
                    using (Bitmap b = d.View.Picture()) Check.Equal(now.ToArgb(), Color.FromArgb(255, b.GetPixel(900, 500)).ToArgb(), "what is there now, time " + i);
                    Check.That(took < 120, "without a long wait: " + took + " ms");
                }
        }

        public static void WhatIsOfNoInterestDoesNotKeepItBusy()
        {
            var screen = new RestlessScreen(false);
            using (new LiveView(new RectI(0, 0, 640, 360), () => screen)) { int n = AskedIn(screen, 500); Check.That(n >= 10 && n <= 36, "asked " + n + " times in half a second"); }
        }
    }

    [Suite(Parts = 3, Timed = true)]
    public static class SettleTests
    {
        public static void GoesOnAsSoonAsThePageIsThere()
        {
            using (var d = new PaintedDesk())
            {
                d.After(300, PaintedDesk.Page);
                PaintedDesk.Between(440, 700, d.Settle(Reaction.Big), "one change after 300 ms");
                d.After(100, g => g.Clear(Color.White));
                d.After(500, PaintedDesk.Page);
                PaintedDesk.Between(200, 1000, d.Settle(Reaction.Big), "blank first, then the page");
            }
        }

        public static void DoesNotWaitLongIfNothingHappens()
        {
            using (var d = new PaintedDesk())
            {
                PaintedDesk.Between(150, 330, d.Settle(Reaction.Small), "typed text");
                PaintedDesk.Between(800, 1050, d.Settle(Reaction.Big), "a click without effect");
                PaintedDesk.Between(60, 160, d.Settle(Reaction.Between), "another action follows");
            }
        }

        public static void IsNotHeldUpByWhatAlwaysMoves()
        {
            using (var d = new PaintedDesk())
            {
                d.Keep(new RectI(900, 300, 800, 450), 6000);
                Thread.Sleep(2200);
                PaintedDesk.Between(150, 330, d.Settle(Reaction.Small), "with a video running");
                d.After(200, g => { g.FillRectangle(Brushes.Beige, 0, 0, 800, 1080); });
                PaintedDesk.Between(340, 650, d.Settle(Reaction.Big), "a change next to the video");
            }
        }

        /// <summary>From the first evening: with a video on the screen there was a wait of up to three seconds after each step.</summary>
        public static void AFilmHoldsNothingUp()
        {
            using (var d = new PaintedDesk())
            {
                d.KeepFilm(new RectI(300, 100, 1300, 740), 7500);
                Thread.Sleep(2300);
                var each = Enumerable.Range(0, 8).Select(i => d.Settle(Reaction.Between)).ToList();
                Check.That(each.Count(ms => ms <= 200) >= 6 && each.Max() <= 500, "another action follows, now and then right at a change of the picture: " + string.Join(" ", each));
                PaintedDesk.Between(150, 450, d.Settle(Reaction.Small), "typed text");
                PaintedDesk.Between(800, 1300, d.Settle(Reaction.Big), "a click without effect");
                d.After(200, g => g.FillRectangle(Brushes.Beige, 0, 860, 1920, 220));
                PaintedDesk.Between(340, 800, d.Settle(Reaction.Big), "a change next to the film");
            }
            using (var d = new PaintedDesk())
            {
                d.KeepFilm(new RectI(300, 100, 1300, 740), 2600);
                Thread.Sleep(2400);
                PaintedDesk.Between(350, 850, d.Settle(Reaction.Big), "the film has been stopped, which is what was asked for");
            }
        }

        public static void WaitsForALoadingSign()
        {
            using (var d = new PaintedDesk())
            {
                d.View.Mark(PaintedDesk.Place);
                d.Screen.Paint(PaintedDesk.Page);
                d.Keep(new RectI(944, 528, 32, 32), 1500);
                var clock = Stopwatch.StartNew();
                d.View.Settle(Reaction.Big, d.Control);
                PaintedDesk.Between(1300, 2700, clock.ElapsedMilliseconds, "until the sign has stopped");
            }
            using (var d = new PaintedDesk())
            {
                d.Keep(new RectI(944, 528, 32, 32), 6000);
                PaintedDesk.Between(2900, 3300, d.Settle(Reaction.Big), "but not for ever");
            }
        }

        public static void StopEndsTheWait()
        {
            using (var d = new PaintedDesk())
            {
                new Thread(() => { Thread.Sleep(100); d.Control.Stop("test"); }).Start();
                var clock = Stopwatch.StartNew();
                Check.Throws<OperationCanceledException>(() => d.Settle(Reaction.Big), "stopped");
                PaintedDesk.Between(80, 250, clock.ElapsedMilliseconds, "at once");
            }
        }

    }

    [Suite(Timed = true)]
    public static class LiveViewTests
    {
        public static void ShowsWhatCameAndWent()
        {
            using (var d = new PaintedDesk())
            {
                d.Screen.Paint(PaintedDesk.Notice);
                Thread.Sleep(500);
                d.Screen.Paint(PaintedDesk.NoNotice);
                Thread.Sleep(400);
                List<EncodedImage> passed = d.View.See();
                Check.Equal(1, passed.Count, "one cut-out");
                Check.That(passed[0].Width >= 380 && passed[0].Width < 500 && passed[0].Height >= 120 && passed[0].Height < 200, "of the notice alone: " + passed[0].Width + "x" + passed[0].Height);
                Check.Contains("gone again", passed[0].Caption, "explained");
                Check.Equal(0, d.View.See().Count, "shown once");

                d.Screen.Paint(PaintedDesk.Notice);
                Thread.Sleep(500);
                Check.Equal(0, d.View.See().Count, "still there, so the picture itself shows it");
            }
        }

        /// <summary>Each look says where it differs from the one before. Nothing may be missing, or Claude would believe that it is as before.</summary>
        public static void SaysWhatIsNewSinceTheLastLook()
        {
            using (var d = new PaintedDesk())
            {
                Func<Action<Graphics>, List<RectI>> after = draw => { if (draw != null) { d.Screen.Paint(draw); Thread.Sleep(120); } d.View.See(); return d.View.News; };
                long look = d.View.Look;
                Check.Equal(0, after(null).Count, "nothing");
                Check.That(d.View.Before == look && d.View.Look > look, "each look has its number and knows the one before");
                Check.Equal("592,400 16x16", after(g => g.FillRectangle(Brushes.Black, 600, 405, 3, 3)).Single().ToString(), "even something tiny");
                Check.Equal("1904,1072 16x8", after(g => g.FillRectangle(Brushes.Red, 1915, 1077, 3, 3)).Single().ToString(), "in the corner");
                Check.Equal(2, after(g => { g.FillRectangle(Brushes.Blue, 100, 100, 200, 60); g.FillRectangle(Brushes.Blue, 1400, 800, 200, 60); }).Count, "two places");
                for (int i = 0; i < 11; i++) Check.Equal(0, after(null).Count, "still nothing");
                Check.Equal(null, after(null), "now and then all of it");
                Check.Equal(0, after(null).Count, "and on from there");
                using (var other = new PaintedDesk()) Check.That(other.View.Look > d.View.Look, "another view never has the same number");
            }
        }

        public static void ItsOwnMenusAreNoNews()
        {
            using (var d = new PaintedDesk())
            {
                d.View.Mark(PaintedDesk.Place);
                d.Screen.Paint(PaintedDesk.Notice);
                Thread.Sleep(500);
                d.Screen.Paint(PaintedDesk.NoNotice);
                Thread.Sleep(300);
                Check.Equal(0, d.View.See().Count, "opened and closed by its own actions");
            }
        }

        public static void NoticesWhenASpotIsNoLongerWhatItWas()
        {
            using (var d = new PaintedDesk())
            {
                var spot = new PointI(PaintedDesk.Place.X + 200, PaintedDesk.Place.Y + 212);
                Action<Action<Graphics>> paint = draw => { d.Screen.Paint(draw); Thread.Sleep(150); };
                Check.That(!d.View.LooksDifferent(spot), "nothing happened");
                paint(g => g.FillRectangle(Brushes.Black, 260, 205, 2, 18));
                Check.That(!d.View.LooksDifferent(spot), "a text cursor");
                paint(g => { using (var b = new SolidBrush(Color.FromArgb(40, 0, 90, 200))) g.FillRectangle(b, 40, 200, 900, 26); });
                Check.That(!d.View.LooksDifferent(spot), "the shade of a row under the pointer");
                paint(PaintedDesk.Page);
                Check.That(d.View.LooksDifferent(spot), "another page");
                d.View.See();
                Check.That(!d.View.LooksDifferent(spot), "Claude has seen it");
                d.View.Hold(true);
                paint(g => g.FillRectangle(Brushes.WhiteSmoke, 150, 100, 400, 300));
                Check.That(!d.View.LooksDifferent(spot), "changed by Claude's own first step");
                d.View.Hold(false);
                Check.That(d.View.LooksDifferent(spot), "the text is gone");
                d.View.Hold(true);
                Check.That(d.View.LooksDifferent(spot), "it was gone before the first step");
                d.View.See();
                Check.That(!d.View.LooksDifferent(spot), "a new picture starts afresh");
            }
        }

        public static void WaitsForSomethingToHappen()
        {
            using (var d = new PaintedDesk())
            {
                d.After(400, PaintedDesk.Notice);
                var clock = Stopwatch.StartNew();
                Check.That(d.View.WaitForChange(PaintedDesk.Place, 5000, d.Control), "noticed");
                PaintedDesk.Between(500, 900, clock.ElapsedMilliseconds, "soon after it came");
                d.View.See();
                d.After(100, PaintedDesk.NoNotice);
                Check.That(!d.View.WaitForChange(new RectI(PaintedDesk.Place.X, PaintedDesk.Place.Y, 800, 600), 700, d.Control), "not in the part that matters");
            }
        }

    }

    [Suite(Timed = true)]
    public static class LiveViewWaitTests
    {
        public static void SurvivesALostScreen()
        {
            using (var d = new PaintedDesk())
            {
                d.Screen.Lost = true;
                PaintedDesk.Until(() => !d.View.IsLive, "it is noticed");
                Check.Equal(null, d.View.See(), "no picture meanwhile");
                PaintedDesk.Between(600, 900, d.Settle(Reaction.Big), "waits a fixed time instead");
                d.Screen.Lost = false;
                PaintedDesk.Until(() => d.View.IsLive, "it comes back");
                Check.Equal(0, d.View.See().Count, "and works");
                using (Bitmap b = d.View.Picture()) Check.Equal(1920, b.Width, "picture");
            }
        }
    }
}