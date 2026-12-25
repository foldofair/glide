using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Glide.Core
{
    /// <summary>What an action is expected to do to the screen, which decides how long to wait for it.</summary>
    public enum Reaction
    {
        /// <summary>Another action follows, so only a short breath.</summary>
        Between,
        /// <summary>Little, such as typed text or a ticked box.</summary>
        Small,
        /// <summary>A good part of the screen, such as a new page, a menu or a window.</summary>
        Big
    }

    /// <summary>
    /// Watches a monitor as live video and knows at any moment what has changed, where, and whether it has come to
    /// rest. Claude itself takes still pictures only, so this picks the moments worth showing. Nothing is stored: there
    /// is the newest frame, the one Claude saw last, and a few cut-outs of what came up in between.
    /// </summary>
    public sealed class LiveView : IDisposable
    {
        private const int Tile = 16, FrameMs = 30, NothingMs = 15, RelaxedMs = 500, SlotMs = 125;
        /// <summary>So few changed tiles are a blinking cursor or a clock, not a reaction.</summary>
        private const int Noise = 4;
        private const int StillMs = 180, LongestMs = 3000, BlindMs = 700;
        /// <summary>Something this small that keeps moving is a loading sign. Anything bigger is a video, and nobody waits for its end.</summary>
        private const int LoadingTiles = 40;

        private readonly RectI _monitor;
        private readonly Func<IFrameSource> _open;
        private readonly object _gate = new object();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Thread _thread;
        private volatile bool _ended, _relaxed;
        /// <summary>After a rest, there has been no look yet since somebody needs the pictures again.</summary>
        private volatile bool _old;
        private readonly AutoResetEvent _sooner = new AutoResetEvent(false);

        // Everything from here on belongs to _gate.
        private bool _coming;
        private int _stillMs = StillMs;
        private byte[] _frame;
        private int _width, _height, _columns, _rows;
        private ulong[] _hash;
        /// <summary>For each tile, in which of the last 16 time slots it changed. The newest slot is the lowest bit.</summary>
        private ushort[] _history;
        private long _slot;
        /// <summary>Tiles that kept moving before the last action, and so say nothing about it.</summary>
        private bool[] _restless;
        /// <summary>The tiles that moved inside a film when the last action began. None if there is no film.</summary>
        private readonly List<int> _film = new List<int>();
        private bool[] _touched;
        private int _touchedCount;
        private RectI _area;
        private long _mark, _lastMotion, _lastAny;
        /// <summary>The tiles that are different in the newest frame.</summary>
        private List<int> _changed;
        /// <summary>The same for each of the last frames.</summary>
        private readonly List<int>[] _lately = Enumerable.Range(0, 20).Select(i => new List<int>()).ToArray();
        private int _newest;
        /// <summary>Where the film is, in tiles, and how much of it usually moves from one frame to the next.</summary>
        private RectI _place;
        private double _usual;
        private byte[] _seen;
        private ulong[] _seenHash;
        /// <summary>The screen right before Claude's first step, while the next ones are not known yet.</summary>
        private byte[] _before;
        private ulong[] _beforeHash;
        private bool _unsettled, _idle;
        private readonly List<Passing> _passing = new List<Passing>();
        /// <summary>After this many looks in a row Claude gets the whole screen again, so that it does not have to remember too much.</summary>
        private const int LooksInParts = 15;
        private static long _looks;
        private int _inParts;

        /// <summary>The number of the last <see cref="See"/>, and that of the one before. No two views share a number.</summary>
        public long Look { get; private set; }
        public long Before { get; private set; }
        /// <summary>Where the last <see cref="See"/> differs from the one before, in pixels of a frame. Null if it is time for the whole.</summary>
        public List<RectI> News { get; private set; }

        /// <summary>Something that came up after Claude's last picture.</summary>
        private sealed class Passing { public RectI Box; public ulong[] Hash; public byte[] Pixels; public int Width, Height; public long At; }

        public LiveView(RectI monitor) : this(monitor, () => (IFrameSource)DesktopFrames.Open(monitor) ?? new PolledFrames(monitor)) { }

        /// <summary>For tests, which bring their own frames.</summary>
        public LiveView(RectI monitor, Func<IFrameSource> open)
        {
            _monitor = monitor;
            _open = open;
            _thread = new Thread(Watch) { IsBackground = true, Name = "Live view", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        public RectI Monitor { get { return _monitor; } }

        /// <summary>True while frames are coming in. If not, whoever needs a picture has to take one.</summary>
        public bool IsLive { get { lock (_gate) return _coming; } }

        /// <summary>
        /// Nobody needs the pictures right now, as while Glide only listens. A look now and then is enough to know which parts
        /// of the screen never rest. A film would otherwise keep half a processor core busy for nothing.
        /// </summary>
        public bool Relaxed
        {
            get { return _relaxed; }
            set { bool wake = _relaxed && !value; _old |= wake; _relaxed = value; if (wake) _sooner.Set(); }
        }

        private long Now { get { return _clock.ElapsedMilliseconds; } }

        public void Dispose()
        {
            _ended = true;
            _thread.Join(2000);
        }

        // ----- watching -----

        private void Watch()
        {
            IFrameSource source = null;
            byte[] next = null;
            try
            {
                while (!_ended)
                {
                    if (source == null)
                    {
                        // Behind the lock screen or an administrator prompt there is nothing to see.
                        if (Native.IsNormalDesktopActive()) source = _open();
                        if (source == null) { Thread.Sleep(100); continue; }
                        next = new byte[source.Width * source.Height * 4];
                        lock (_gate) _stillMs = Math.Max(StillMs, source.IntervalMs * 2 + 50);
                    }
                    long start = Now;
                    bool got, needed = !_relaxed;
                    try { got = source.Next(next, _old ? 0 : 60); }
                    catch (Exception e)
                    {
                        if (!(e is FramesLostException || e is ExternalException)) throw;
                        source.Dispose();
                        source = null;
                        lock (_gate) _coming = false;
                        Thread.Sleep(50);
                        continue;
                    }
                    if (got) next = Take(next, source.Width, source.Height);
                    lock (_gate)
                    {
                        if (_unsettled && Now - _lastMotion >= _stillMs) { _unsettled = false; Keep(); }
                        if (needed && _old) { _old = false; System.Threading.Monitor.PulseAll(_gate); }
                    }
                    // Windows also reports what is not for here, like each movement of the mouse or of Glide's own paint.
                    _sooner.WaitOne((int)Math.Max(1, (_relaxed ? RelaxedMs : got ? FrameMs : NothingMs) - (Now - start)));
                }
            }
            finally { if (source != null) source.Dispose(); }
        }

        /// <summary>Finds out where the new frame differs from the last one and takes it over. Returns a buffer for the next.</summary>
        private byte[] Take(byte[] next, int width, int height)
        {
            lock (_gate)
            {
                _coming = true;
                int stride = width * 4;
                bool first = _frame == null || width != _width || height != _height;
                if (first) Begin(width, height);
                Advance();
                int moved = 0;
                _changed = _lately[_newest = (_newest + 1) % _lately.Length];
                _changed.Clear();
                for (int r = 0; r < _rows; r++)
                {
                    int from = r * Tile * stride, lines = Math.Min(Tile, height - r * Tile);
                    if (!first && memcmp(ref next[from], ref _frame[from], new UIntPtr((uint)(lines * stride))) == 0) continue;
                    for (int c = 0; c < _columns; c++)
                    {
                        int i = r * _columns + c;
                        ulong h = Hash(next, stride, c * Tile, r * Tile, Math.Min(Tile, width - c * Tile), lines);
                        if (h == _hash[i]) continue;
                        _hash[i] = h;
                        if (first) continue;
                        _history[i] |= 1;
                        _changed.Add(i);
                    }
                }
                if (_film.Count > 0) NoticeCut();
                foreach (int i in _changed)
                {
                    if (!Counts(i)) continue;
                    moved++;
                    if (!_touched[i]) { _touched[i] = true; _touchedCount++; }
                }
                if (moved > Noise) { _lastMotion = Now; _unsettled = true; }
                if (_changed.Count > Noise) _lastAny = Now;
                byte[] old = first ? new byte[next.Length] : _frame;
                _frame = next;
                return old;
            }
        }

        private void Begin(int width, int height)
        {
            _width = width;
            _height = height;
            _columns = (width + Tile - 1) / Tile;
            _rows = (height + Tile - 1) / Tile;
            int n = _columns * _rows;
            _hash = new ulong[n];
            _history = new ushort[n];
            _restless = new bool[n];
            _touched = new bool[n];
            _touchedCount = 0;
            _film.Clear();
            foreach (var frame in _lately) frame.Clear();
            _area = new RectI(0, 0, _columns, _rows);
            _seen = null;
            _seenHash = null;
            _before = null;
            _beforeHash = null;
            _passing.Clear();
        }

        private static ulong Hash(byte[] f, int stride, int x, int y, int w, int h)
        {
            ulong v = 14695981039346656037;
            for (int r = 0; r < h; r++)
            {
                int at = (y + r) * stride + x * 4, end = at + w * 4;
                for (; at + 8 <= end; at += 8) { v = (v ^ BitConverter.ToUInt64(f, at)) * 1099511628211; v ^= v >> 29; }
                for (; at < end; at += 4) v = (v ^ BitConverter.ToUInt32(f, at)) * 1099511628211;
            }
            return v;
        }

        private void Advance()
        {
            long slot = Now / SlotMs;
            int by = (int)Math.Min(16, slot - _slot);
            if (by <= 0) return;
            _slot = slot;
            for (int i = 0; i < _history.Length; i++) _history[i] = (ushort)(_history[i] << by);
        }

        private static int Bits(int v) { int n = 0; for (; v != 0; v &= v - 1) n++; return n; }

        /// <summary>Has been moving without a break for the best part of a second.</summary>
        private bool Persists(int i) { return Bits(_history[i] & 0xFF) >= 6; }

        private bool InArea(int i) { return _area.Contains(new PointI(i % _columns, i / _columns)); }
        private bool Counts(int i) { return !_restless[i] && !Persists(i) && InArea(i); }

        // ----- after an action -----

        /// <summary>An action begins now. What moves from here on is its doing.</summary>
        /// <param name="screenArea">The part of the screen that matters.</param>
        public void Mark(RectI screenArea)
        {
            lock (_gate)
            {
                _mark = Now;
                _idle = false;
                if (_frame == null) return;
                Advance();
                _area = Tiles(screenArea);
                for (int i = 0; i < _history.Length; i++) _restless[i] = Bits(_history[i]) >= 8;
                FindFilm();
                Array.Clear(_touched, 0, _touched.Length);
                _touchedCount = 0;
            }
        }

        private const int FilmTiles = 300;

        /// <summary>
        /// In a film something moves all the time, but not everywhere: a face, then a car, then the picture changes. So the
        /// whole of it says nothing about an action, and not only what happens to move right now.
        /// </summary>
        private void FindFilm()
        {
            _film.Clear();
            for (int i = 0; i < _history.Length; i++) if (Bits(_history[i] & 0xFF) >= 2 && Bits(_history[i] >> 8) >= 2) _film.Add(i);
            if (_film.Count < FilmTiles) { _film.Clear(); return; }
            int left = 0, top = 0, right = _columns, bottom = _rows;
            for (int again = 0; again < 3; again++)
            {
                var across = new int[_columns];
                var down = new int[_rows];
                foreach (int i in _film)
                {
                    int c = i % _columns, r = i / _columns;
                    if (c < left || c >= right || r < top || r >= bottom) continue;
                    across[c]++;
                    down[r]++;
                }
                int width = right - left, height = bottom - top;
                while (left < right && across[left] * 8 < height) left++;
                while (right > left && across[right - 1] * 8 < height) right--;
                while (top < bottom && down[top] * 8 < width) top++;
                while (bottom > top && down[bottom - 1] * 8 < width) bottom--;
            }
            var place = new RectI(left, top, right - left, bottom - top);
            _film.RemoveAll(i => !place.Contains(new PointI(i % _columns, i / _columns)));
            if (_film.Count < FilmTiles || _film.Count * 3 < (right - left) * (bottom - top)) { _film.Clear(); return; }
            // As far as anything has changed at all lately: every part of a film does at some point.
            for (int again = 0; again < 2; again++)
            {
                while (left > 0 && Changed(left - 1, top, left, bottom)) left--;
                while (right < _columns && Changed(right, top, right + 1, bottom)) right++;
                while (top > 0 && Changed(left, top - 1, right, top)) top--;
                while (bottom < _rows && Changed(left, bottom, right, bottom + 1)) bottom++;
            }
            _place = new RectI(left, top, right - left, bottom - top);
            _usual = _lately.Select(ShareOf).OrderBy(s => s).ElementAt(_lately.Length / 2);
            Disregard(_place);
        }

        /// <summary>How much of the film is different in this frame, from 0 to 1.</summary>
        private double ShareOf(List<int> frame)
        {
            int n = 0;
            foreach (int i in frame) { int c = i % _columns - _place.X, r = i / _columns - _place.Y; if (c >= 0 && c < _place.Width && r >= 0 && r < _place.Height) n++; }
            return (double)n / (_place.Width * _place.Height);
        }

        private void Disregard(RectI place) { for (int r = place.Y; r < place.Y + place.Height; r++) for (int c = place.X; c < place.X + place.Width; c++) _restless[r * _columns + c] = true; }

        /// <summary>
        /// At a cut the whole picture of a film changes at once, also the parts that have not moved for a long time. That is
        /// no reaction to anything, and it shows how large the film really is.
        /// </summary>
        private void NoticeCut()
        {
            // Some films are never still anywhere. In those, a frame in which all of it changes says nothing.
            if (_usual >= 0.75 || ShareOf(_changed) < 0.9) return;
            var now = new HashSet<int>(_changed);
            int left = _place.X, top = _place.Y, right = left + _place.Width, bottom = top + _place.Height;
            Func<int, int, int, int, bool> whole = (l, t, r, b) =>
            {
                int n = 0;
                for (int y = t; y < b; y++) for (int x = l; x < r; x++) if (now.Contains(y * _columns + x)) n++;
                return n * 5 >= (r - l) * (b - t) * 4;
            };
            while (left > 0 && whole(left - 1, top, left, bottom)) left--;
            while (right < _columns && whole(right, top, right + 1, bottom)) right++;
            while (top > 0 && whole(left, top - 1, right, top)) top--;
            while (bottom < _rows && whole(left, bottom, right, bottom + 1)) bottom++;
            _place = new RectI(left, top, right - left, bottom - top);
            Disregard(_place);
        }

        /// <summary>Whether at least half of these tiles have changed within the last two seconds.</summary>
        private bool Changed(int left, int top, int right, int bottom)
        {
            int n = 0;
            for (int r = top; r < bottom; r++) for (int c = left; c < right; c++) if (_history[r * _columns + c] != 0) n++;
            return n * 2 >= (right - left) * (bottom - top);
        }

        /// <summary>The film has stopped, or something else is in its place. That is a reaction as well.</summary>
        private bool FilmIsOver()
        {
            if (_film.Count == 0) return false;
            int moving = 0;
            foreach (int i in _film) if ((_history[i] & 7) != 0) moving++;
            return moving * 10 < _film.Count;
        }

        /// <summary>Waits until the screen has reacted to the action and come to rest, but never for long.</summary>
        public void Settle(Reaction expected, RunControl control)
        {
            while (true)
            {
                control.Checkpoint();
                lock (_gate) if (IsCalm(expected)) return;
                Thread.Sleep(10);
            }
        }

        private bool IsCalm(Reaction expected)
        {
            long now = Now, since = now - _mark;
            if (!_coming) return since >= BlindMs;
            Advance();
            bool reacted = _touchedCount > Noise, still = now - _lastMotion >= _stillMs;
            if (expected == Reaction.Between) return since >= 800 || since >= 90 && (!reacted || now - _lastMotion >= _stillMs / 2);
            if (since >= LongestMs) return true;
            if (since < 120 || Native.PointerIsBusy() || IsLoading()) return false;
            if (FilmIsOver()) return now - _lastAny >= _stillMs;
            if (expected == Reaction.Big) reacted &= _touchedCount * 100 >= _area.Width * _area.Height;
            return reacted ? still : since >= (expected == Reaction.Big ? 900 : 220) && still;
        }

        /// <summary>Something small keeps moving. A blinking cursor does not: it rests for half a second between two changes.</summary>
        private bool IsLoading()
        {
            int n = 0;
            for (int i = 0; i < _history.Length; i++) if (_history[i] != 0 && !_restless[i] && (Bits(_history[i] & 7) >= 2 || Persists(i)) && InArea(i)) n++;
            return n > 0 && n <= LoadingTiles;
        }

        /// <summary>Waits until something has changed since Claude's last picture, and then until it is at rest. False if nothing did in this time.</summary>
        public bool WaitForChange(RectI screenArea, int longestMs, RunControl control)
        {
            Mark(screenArea);
            long start = Now;
            while (true)
            {
                control.Checkpoint();
                lock (_gate)
                {
                    if (_coming && _seenHash != null && Now - _lastMotion >= _stillMs)
                    {
                        Advance();
                        int n = 0;
                        for (int i = 0; i < _hash.Length && n <= Noise; i++) if (_hash[i] != _seenHash[i] && Counts(i)) n++;
                        if (n > Noise) return true;
                    }
                }
                if (Now - start >= longestMs) return false;
                Thread.Sleep(15);
            }
        }

        // ----- what Claude gets to see -----

        /// <summary>
        /// From now on, the newest frame is what Claude has seen. Returns what came and went since the time before, or
        /// null if no frames are coming in.
        /// </summary>
        public List<EncodedImage> See()
        {
            var gone = new List<EncodedImage>();
            lock (_gate)
            {
                for (long from = Now; _old && _coming && Now - from < 200; ) System.Threading.Monitor.Wait(_gate, 20);
                if (!_coming) return null;
                foreach (Passing p in _passing.Where(IsGone).Reverse().Take(3).Reverse())
                    using (Bitmap b = ToBitmap(p.Pixels, p.Width, p.Height))
                    {
                        EncodedImage e = ScreenCapture.Encode(b);
                        double seconds = (Now - p.At) / 1000.0;
                        e.Caption = "This came up about " + (seconds < 1.5 ? "a second" : Math.Round(seconds) + " seconds") + " before the next picture and is gone again:";
                        gone.Add(e);
                    }
                _passing.Clear();
                Before = Look;
                Look = Interlocked.Increment(ref _looks);
                bool whole = _seen == null || ++_inParts > LooksInParts;
                if (whole) _inParts = 0;
                // Even a single tile counts: it may be the tick in a box.
                News = whole ? null : Clusters(i => _hash[i] != _seenHash[i], 1).Select(b => new RectI(b.X * Tile, b.Y * Tile, b.Width * Tile, b.Height * Tile).Intersect(new RectI(0, 0, _width, _height))).ToList();
                if (_seen == null) _seen = new byte[_frame.Length];
                Buffer.BlockCopy(_frame, 0, _seen, 0, _frame.Length);
                _seenHash = (ulong[])_hash.Clone();
                _beforeHash = null;
                _idle = true;
            }
            return gone;
        }

        /// <summary>The frame of the last <see cref="See"/>, or null.</summary>
        public Bitmap Picture() { lock (_gate) return _seen == null ? null : ToBitmap(_seen, _width, _height); }

        /// <summary>
        /// Called once nothing moves any more. Cuts out what is new since Claude's last picture, for the case that it is
        /// gone by the next one, like a short message at the edge of the screen. Only while Claude is thinking: what comes
        /// and goes during its own actions, such as a menu, is no news.
        /// </summary>
        private void Keep()
        {
            if (!_idle || _seenHash == null) return;
            PointI pointer = ToFrame(Native.Pointer());
            var pointerTile = new PointI(pointer.X / Tile, pointer.Y / Tile);
            foreach (RectI box in Clusters(i => _hash[i] != _seenHash[i] && Counts(i), 12))
            {
                if (box.Width * box.Height * 3 > _columns * _rows) continue; // Most of the screen: that is another page, not a message.
                if (new RectI(box.X - 3, box.Y - 3, box.Width + 6, box.Height + 6).Contains(pointerTile)) continue; // The help text of a button.
                ulong[] hash = Cut(box);
                if (_passing.Any(p => p.Box.Equals(box) && p.Hash.SequenceEqual(hash))) continue;
                int x = box.X * Tile, y = box.Y * Tile, w = Math.Min(box.Width * Tile, _width - x), h = Math.Min(box.Height * Tile, _height - y);
                var pixels = new byte[w * h * 4];
                for (int r = 0; r < h; r++) Buffer.BlockCopy(_frame, ((y + r) * _width + x) * 4, pixels, r * w * 4, w * 4);
                _passing.Add(new Passing { Box = box, Hash = hash, Pixels = pixels, Width = w, Height = h, At = Now });
                if (_passing.Count > 8) _passing.RemoveAt(0);
            }
        }

        private ulong[] Cut(RectI box)
        {
            var hash = new ulong[box.Width * box.Height];
            for (int r = 0; r < box.Height; r++) Array.Copy(_hash, (box.Y + r) * _columns + box.X, hash, r * box.Width, box.Width);
            return hash;
        }

        private bool IsGone(Passing p)
        {
            int fresh = 0, gone = 0;
            for (int k = 0; k < p.Hash.Length; k++)
            {
                int i = (p.Box.Y + k / p.Box.Width) * _columns + p.Box.X + k % p.Box.Width;
                if (p.Hash[k] == _seenHash[i]) continue;
                fresh++;
                if (p.Hash[k] != _hash[i]) gone++;
            }
            return gone >= 12 && gone * 2 >= fresh;
        }

        /// <summary>Groups of tiles that lie close together, as the box around each. Groups smaller than the least number are left out.</summary>
        private IEnumerable<RectI> Clusters(Func<int, bool> belongs, int least)
        {
            var open = new HashSet<int>(Enumerable.Range(0, _hash.Length).Where(belongs));
            var boxes = new List<RectI>();
            var queue = new Queue<int>();
            while (open.Count >= least)
            {
                int first = open.First(), size = 0, l = int.MaxValue, t = int.MaxValue, r = 0, b = 0;
                queue.Enqueue(first);
                open.Remove(first);
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue(), x = i % _columns, y = i / _columns;
                    size++;
                    l = Math.Min(l, x); t = Math.Min(t, y); r = Math.Max(r, x); b = Math.Max(b, y);
                    for (int ny = Math.Max(0, y - 3); ny <= Math.Min(_rows - 1, y + 3); ny++)
                        for (int nx = Math.Max(0, x - 3); nx <= Math.Min(_columns - 1, x + 3); nx++)
                            if (open.Remove(ny * _columns + nx)) queue.Enqueue(ny * _columns + nx);
                }
                if (size >= least) boxes.Add(new RectI(l, t, r - l + 1, b - t + 1));
            }
            return boxes;
        }

        // ----- before an action -----

        /// <summary>
        /// Claude's first step begins while it still writes the next ones. Its later steps have to be compared with the
        /// screen as it is now, because the first one changes it. This holds until Claude sees a new picture.
        /// </summary>
        public void Hold(bool on)
        {
            lock (_gate)
            {
                _beforeHash = null;
                if (!on || _frame == null || _seen == null) return;
                if (_before == null) _before = new byte[_frame.Length];
                Buffer.BlockCopy(_frame, 0, _before, 0, _frame.Length);
                _beforeHash = (ulong[])_hash.Clone();
            }
        }

        /// <summary>
        /// True if this spot no longer shows what Claude's last picture showed there: the page moved on, or something
        /// covers it. Another shade under the pointer or a blinking cursor does not count.
        /// </summary>
        public bool LooksDifferent(PointI screenPoint)
        {
            lock (_gate)
            {
                if (!_coming || _seen == null) return false;
                PointI p = ToFrame(screenPoint);
                RectI spot = new RectI(p.X - 48, p.Y - 20, 96, 40).Intersect(new RectI(0, 0, _width, _height));
                if (spot.Width == 0) return false;
                Advance();
                ulong[] hash = _beforeHash ?? _hash;
                bool same = true;
                for (int r = spot.Y / Tile; r <= (spot.Bottom - 1) / Tile; r++)
                    for (int c = spot.X / Tile; c <= (spot.Right - 1) / Tile; c++)
                    {
                        int i = r * _columns + c;
                        if (Bits(_history[i]) >= 8) return false; // A video looks different all the time.
                        same &= hash[i] == _seenHash[i];
                    }
                return !same && !Alike(_seen, _beforeHash == null ? _frame : _before, _width, spot);
            }
        }

        /// <summary>Compares the shapes in two pictures and not their colours.</summary>
        private static bool Alike(byte[] one, byte[] two, int width, RectI spot)
        {
            double n = spot.Width * spot.Height, a = 0, b = 0, aa = 0, bb = 0, ab = 0;
            int changed = 0;
            for (int y = spot.Y; y < spot.Bottom; y++)
                for (int x = spot.X, i = (y * width + x) * 4; x < spot.Right; x++, i += 4)
                {
                    int p = (one[i] + 6 * one[i + 1] + 3 * one[i + 2]) / 10, q = (two[i] + 6 * two[i + 1] + 3 * two[i + 2]) / 10;
                    if (Math.Abs(p - q) > 40) changed++;
                    a += p; b += q; aa += p * p; bb += q * q; ab += p * q;
                }
            if (changed <= n * 0.04) return true;
            double va = aa / n - a / n * (a / n), vb = bb / n - b / n * (b / n), both = ab / n - a / n * (b / n);
            if (va < 40 && vb < 40) return true; // Two plain areas.
            // The other way round counts too: a selected line is often white on blue instead of black on white.
            return va > 0 && vb > 0 && Math.Abs(both) / Math.Sqrt(va * vb) >= 0.5;
        }

        // ----- positions -----

        private PointI ToFrame(PointI screen)
        {
            return new PointI((int)((long)(screen.X - _monitor.X) * _width / _monitor.Width), (int)((long)(screen.Y - _monitor.Y) * _height / _monitor.Height));
        }

        private RectI Tiles(RectI screen)
        {
            RectI r = screen.Intersect(_monitor);
            if (r.Width == 0) return new RectI(0, 0, _columns, _rows);
            PointI from = ToFrame(new PointI(r.X, r.Y)), to = ToFrame(new PointI(r.Right - 1, r.Bottom - 1));
            return new RectI(from.X / Tile, from.Y / Tile, to.X / Tile - from.X / Tile + 1, to.Y / Tile - from.Y / Tile + 1);
        }

        private static Bitmap ToBitmap(byte[] pixels, int w, int h)
        {
            var b = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            Marshal.Copy(pixels, 0, d.Scan0, w * h * 4);
            b.UnlockBits(d);
            return b;
        }

        [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int memcmp(ref byte a, ref byte b, UIntPtr count);
    }
}
