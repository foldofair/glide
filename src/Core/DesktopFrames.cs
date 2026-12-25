using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace Glide.Core
{
    /// <summary>A picture that keeps changing, such as that of a screen.</summary>
    public interface IFrameSource : IDisposable
    {
        int Width { get; }
        int Height { get; }
        /// <summary>The time between two frames, at best.</summary>
        int IntervalMs { get; }
        /// <summary>
        /// Waits for the next frame and writes it into the buffer: blue, green, red and one unused byte for each
        /// pixel, row by row from the top. Returns false if none came in this time.
        /// </summary>
        bool Next(byte[] into, int waitMs);
    }

    /// <summary>The frames stopped coming, for example because the screen was locked or its resolution changed.</summary>
    public sealed class FramesLostException : Exception { }

    /// <summary>Parts of the screen, as an object that can be handed over between threads in one step.</summary>
    public sealed class PaintedArea
    {
        private readonly RectI[] _boxes;
        private readonly int _spare;
        /// <param name="spare">How far the paint may have moved on since.</param>
        public PaintedArea(RectI[] boxes, int spare) { _boxes = boxes; _spare = spare; }

        public bool Covers(int left, int top, int right, int bottom)
        {
            foreach (RectI b in _boxes) if (left >= b.X - _spare && top >= b.Y - _spare && right <= b.Right + _spare && bottom <= b.Bottom + _spare) return true;
            return false;
        }
    }

    /// <summary>
    /// Live video of one monitor, straight from the graphics card (Windows calls it desktop duplication). A frame
    /// comes whenever something on the screen has changed, and costs next to nothing while nothing does. The
    /// graphics card also shrinks the frames, by half as often as it takes. To be used from one thread.
    /// </summary>
    public sealed class DesktopFrames : IFrameSource
    {
        /// <summary>The longer side of a picture for Claude. Frames are halved as long as they do not get smaller than this.</summary>
        internal const int Enough = 1920;
        private const int WaitTimeout = unchecked((int)0x887A0027);
        /// <summary>
        /// Where Glide's own paint has just moved. It is not in the frames, but Windows sends one for each of its steps. A
        /// frame in which only that has changed can wait a little, as something below might have changed with it.
        /// </summary>
        public static volatile PaintedArea Ours;
        private const int OursMs = 120;

        private readonly List<IntPtr> _owned = new List<IntPtr>();
        private IntPtr _context, _duplication, _halves, _view, _readable;
        private uint _level;
        private RectI _monitor;
        private readonly Native.RECT[] _changed = new Native.RECT[64];
        /// <summary>A frame is on the graphics card that nobody has got yet, and since when the last one was handed out.</summary>
        private bool _owed;
        private readonly Stopwatch _since = Stopwatch.StartNew();
        private Acquire _acquire;
        private Changes _changes;
        private Simple _release;
        private CopyRegion _copy;
        private MakeHalves _makeHalves;
        private Map _map;
        private Unmap _unmap;

        public int Width { get; private set; }
        public int Height { get; private set; }
        public int IntervalMs { get { return 16; } }

        private DesktopFrames() { }

        /// <summary>Returns null if Windows does not offer live frames of this monitor, as in a remote session.</summary>
        public static DesktopFrames Open(RectI monitor)
        {
            var frames = new DesktopFrames();
            try { if (frames.Connect(monitor)) return frames; }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            frames.Dispose();
            return null;
        }

        private bool Connect(RectI monitor)
        {
            IntPtr factory, device;
            Guid factory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"), output1 = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
            if (CreateDXGIFactory1(ref factory1, out factory) < 0) return false;
            Own(factory);
            IntPtr adapter, output;
            if (!Find(factory, monitor, out adapter, out output)) return false;
            int level;
            // The device has to live on the graphics card that the monitor is connected to.
            if (D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, null, 0, 7, out device, out level, out _context) < 0) return false;
            Own(device);
            Own(_context);
            IntPtr output1Pointer;
            if (Marshal.QueryInterface(output, ref output1, out output1Pointer) < 0) return false;
            Own(output1Pointer);
            if (Method<Duplicate>(output1Pointer, 22)(output1Pointer, device, out _duplication) < 0) return false;
            Own(_duplication);

            _monitor = monitor;
            Width = monitor.Width;
            Height = monitor.Height;
            for (; Math.Max(Width, Height) >= 2 * Enough; Width /= 2, Height /= 2) _level++;
            var create = Method<CreateTexture>(device, 5);
            if (_level > 0)
            {
                var whole = new TextureDesc { Width = (uint)monitor.Width, Height = (uint)monitor.Height, Mips = _level + 1, Items = 1, Format = 87, Samples = 1, Bind = 0x28, Misc = 1 };
                if (create(device, ref whole, IntPtr.Zero, out _halves) < 0) return false;
                Own(_halves);
                if (Method<CreateView>(device, 7)(device, _halves, IntPtr.Zero, out _view) < 0) return false;
                Own(_view);
            }
            var small = new TextureDesc { Width = (uint)Width, Height = (uint)Height, Mips = 1, Items = 1, Format = 87, Samples = 1, Usage = 3, Cpu = 0x20000 };
            if (create(device, ref small, IntPtr.Zero, out _readable) < 0) return false;
            Own(_readable);

            _acquire = Method<Acquire>(_duplication, 8);
            _changes = Method<Changes>(_duplication, 9);
            _release = Method<Simple>(_duplication, 14);
            _map = Method<Map>(_context, 14);
            _unmap = Method<Unmap>(_context, 15);
            _copy = Method<CopyRegion>(_context, 46);
            _makeHalves = Method<MakeHalves>(_context, 54);
            return true;
        }

        /// <summary>Finds the monitor and the graphics card it hangs on. A turned monitor delivers turned frames, so it is left out.</summary>
        private bool Find(IntPtr factory, RectI monitor, out IntPtr adapter, out IntPtr output)
        {
            var adapters = Method<Enumerate>(factory, 12);
            output = IntPtr.Zero;
            for (uint i = 0; adapters(factory, i, out adapter) >= 0; i++)
            {
                Own(adapter);
                var outputs = Method<Enumerate>(adapter, 7);
                for (uint j = 0; outputs(adapter, j, out output) >= 0; j++)
                {
                    Own(output);
                    OutputDesc d;
                    if (Method<Describe>(output, 7)(output, out d) < 0 || d.Attached == 0 || d.Rotation > 1) continue;
                    if (new RectI(d.Desktop.Left, d.Desktop.Top, d.Desktop.Right - d.Desktop.Left, d.Desktop.Bottom - d.Desktop.Top).Equals(monitor)) return true;
                }
            }
            return false;
        }

        public bool Next(byte[] into, int waitMs)
        {
            FrameInfo info;
            IntPtr resource;
            int result = _acquire(_duplication, (uint)waitMs, out info, out resource);
            if (result == WaitTimeout)
            {
                if (!_owed) return false;
                Fetch(into);
                return true;
            }
            if (result < 0) throw new FramesLostException();
            try
            {
                if (info.LastPresentTime == 0) return false; // Only the pointer has moved, and that is not in the picture.
                Take(resource);
                if (_since.ElapsedMilliseconds < OursMs && OnlyOurs(info)) { _owed = true; return false; }
                Fetch(into);
                return true;
            }
            finally
            {
                Marshal.Release(resource);
                _release(_duplication);
            }
        }

        /// <summary>True if nothing but Glide's own paint has moved.</summary>
        private bool OnlyOurs(FrameInfo info)
        {
            PaintedArea ours = Ours;
            if (ours == null || info.MetadataSize == 0) return false;
            uint needed;
            if (_changes(_duplication, (uint)(_changed.Length * Marshal.SizeOf(typeof(Native.RECT))), _changed, out needed) < 0) return false;
            // Moved areas are listed separately, and then this is not all.
            int n = (int)needed / Marshal.SizeOf(typeof(Native.RECT));
            if (n == 0 || needed < info.MetadataSize) return false;
            for (int i = 0; i < n; i++)
            {
                Native.RECT r = _changed[i];
                if (!ours.Covers(r.Left + _monitor.X, r.Top + _monitor.Y, r.Right + _monitor.X, r.Bottom + _monitor.Y)) return false;
            }
            return true;
        }

        /// <summary>Copies a frame within the graphics card and shrinks it there.</summary>
        private void Take(IntPtr resource)
        {
            Guid texture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            IntPtr frame;
            if (Marshal.QueryInterface(resource, ref texture2D, out frame) < 0) throw new FramesLostException();
            try
            {
                _copy(_context, _level > 0 ? _halves : _readable, 0, 0, 0, 0, frame, 0, IntPtr.Zero);
            }
            finally { Marshal.Release(frame); }
        }

        /// <summary>Gets it from there, which is what costs time.</summary>
        private void Fetch(byte[] into)
        {
            _owed = false;
            _since.Restart();
            if (_level > 0)
            {
                _makeHalves(_context, _view);
                _copy(_context, _readable, 0, 0, 0, 0, _halves, _level, IntPtr.Zero);
            }
            Mapped m;
            if (_map(_context, _readable, 0, 1, 0, out m) < 0) throw new FramesLostException();
            try
            {
                int row = Width * 4;
                if (m.RowPitch == row) Marshal.Copy(m.Data, into, 0, row * Height);
                else for (int y = 0; y < Height; y++) Marshal.Copy(new IntPtr(m.Data.ToInt64() + (long)y * m.RowPitch), into, y * row, row);
            }
            finally { _unmap(_context, _readable, 0); }
        }

        private void Own(IntPtr o) { _owned.Add(o); }

        public void Dispose()
        {
            for (int i = _owned.Count - 1; i >= 0; i--) if (_owned[i] != IntPtr.Zero) Marshal.Release(_owned[i]);
            _owned.Clear();
        }

        // ----- Direct3D. Its objects have hundreds of methods, so the few in use are called by their number. -----

        private static T Method<T>(IntPtr o, int number) where T : class
        {
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), number * IntPtr.Size), typeof(T));
        }

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid type, out IntPtr factory);
        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, int[] levels, uint count, uint sdk, out IntPtr device, out int level, out IntPtr context);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Simple(IntPtr o);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Enumerate(IntPtr o, uint number, out IntPtr found);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Describe(IntPtr output, out OutputDesc d);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Duplicate(IntPtr output, IntPtr device, out IntPtr duplication);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Acquire(IntPtr duplication, uint waitMs, out FrameInfo info, out IntPtr resource);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Changes(IntPtr duplication, uint size, [Out] Native.RECT[] changed, out uint needed);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTexture(IntPtr device, ref TextureDesc d, IntPtr data, out IntPtr texture);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateView(IntPtr device, IntPtr texture, IntPtr d, out IntPtr view);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void CopyRegion(IntPtr context, IntPtr to, uint toLevel, uint x, uint y, uint z, IntPtr from, uint fromLevel, IntPtr box);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void MakeHalves(IntPtr context, IntPtr view);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Map(IntPtr context, IntPtr texture, uint level, int access, uint flags, out Mapped m);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void Unmap(IntPtr context, IntPtr texture, uint level);

        [StructLayout(LayoutKind.Sequential)]
        private struct FrameInfo { public long LastPresentTime, LastPointerTime; public uint Frames; public int Coalesced, Protected; public int PointerX, PointerY, PointerVisible; public uint MetadataSize, ShapeSize; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OutputDesc { [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public Native.RECT Desktop; public int Attached, Rotation; public IntPtr Monitor; }
        [StructLayout(LayoutKind.Sequential)]
        private struct TextureDesc { public uint Width, Height, Mips, Items, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Mapped { public IntPtr Data; public int RowPitch, DepthPitch; }
    }

    /// <summary>
    /// The way for screens without live video, such as remote sessions and turned monitors: takes a picture
    /// five times a second.
    /// </summary>
    public sealed class PolledFrames : IFrameSource
    {
        private const int IntervalMs = 200;
        private readonly RectI _monitor;
        private readonly Bitmap _small;
        private long _last;

        public int Width { get; private set; }
        public int Height { get; private set; }
        int IFrameSource.IntervalMs { get { return IntervalMs; } }

        public PolledFrames(RectI monitor)
        {
            _monitor = monitor;
            Width = monitor.Width;
            Height = monitor.Height;
            while (Math.Max(Width, Height) >= 2 * DesktopFrames.Enough) { Width /= 2; Height /= 2; }
            _small = new Bitmap(Width, Height, PixelFormat.Format32bppRgb);
        }

        public bool Next(byte[] into, int waitMs)
        {
            long now = Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency, due = _last + IntervalMs - now;
            if (due > waitMs) { Thread.Sleep(waitMs); return false; }
            if (due > 0) Thread.Sleep((int)due);
            _last = Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;
            using (Graphics g = Graphics.FromImage(_small))
            {
                IntPtr screen = Native.GetDC(IntPtr.Zero), target = g.GetHdc();
                bool ok;
                try
                {
                    Native.SetStretchBltMode(target, 4); // averages the pixels
                    ok = Native.StretchBlt(target, 0, 0, Width, Height, screen, _monitor.X, _monitor.Y, _monitor.Width, _monitor.Height, Native.SRCCOPY);
                }
                finally { g.ReleaseHdc(target); Native.ReleaseDC(IntPtr.Zero, screen); }
                if (!ok) throw new FramesLostException();
            }
            BitmapData d = _small.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try { Marshal.Copy(d.Scan0, into, 0, Width * 4 * Height); }
            finally { _small.UnlockBits(d); }
            return true;
        }

        public void Dispose() { _small.Dispose(); }
    }
}
