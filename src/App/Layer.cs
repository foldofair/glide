using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Glide.Core;

namespace Glide.App
{
    /// <summary>
    /// A see-through picture as large as the screen that the graphics card paints and Windows lays over everything.
    /// Nothing is copied through main memory. To be used from one thread. The numbers are the places of the functions in
    /// the interfaces of Direct3D 11, DXGI and DirectComposition, all of which are part of Windows.
    /// </summary>
    public sealed class Layer : IDisposable
    {
        /// <summary>How many numbers the shader gets for each picture.</summary>
        public const int Numbers = 96;
        private const int MostFlecks = 9600;
        private readonly List<IntPtr> _owned = new List<IntPtr>();
        private IntPtr _device, _context, _swap, _target, _constants, _picture, _corner, _paint, _over, _flecks, _flecksView, _place, _fleck;
        private readonly IntPtr[] _words = new IntPtr[2], _wordsView = new IntPtr[2];
        private readonly int _w, _h;
        private readonly bool _offscreen;
        private Native.RECT[] _before = new Native.RECT[0];
        private int _frames;
        /// <summary>Signalled as soon as Windows takes the next picture.</summary>
        public IntPtr Ready { get; private set; }
        /// <summary>There is no graphics card, or Windows only pretends that there is one, as in many virtual machines.</summary>
        public bool ByProcessor { get; private set; }

        /// <param name="window">Zero for a picture that is only read back.</param>
        /// <param name="card">False to have the processor do the work of the graphics card.</param>
        public Layer(IntPtr window, int width, int height, string shader, bool card = true)
        {
            _w = width; _h = height; _offscreen = window == IntPtr.Zero;
            int level;
            try
            {
                Check(D3D11CreateDevice(IntPtr.Zero, card ? 1 : 5, IntPtr.Zero, 0x20, null, 0, 7, out _device, out level, out _context), "device");
                Own(_device); Own(_context);
                ByProcessor = IsPretended();
                if (_offscreen) _picture = Texture(width, height, 0, 0x20, 0, null);
                else Connect(window);
                Check(Method<Make>(_device, 9)(_device, _picture, IntPtr.Zero, out _target), "target"); Own(_target);
                byte[] v = Compile(shader, "corner", "vs_5_0"), p = Compile(shader, "paint", "ps_5_0");
                Check(Method<MakeShader>(_device, 12)(_device, v, new IntPtr(v.Length), IntPtr.Zero, out _corner), "corner"); Own(_corner);
                Check(Method<MakeShader>(_device, 15)(_device, p, new IntPtr(p.Length), IntPtr.Zero, out _paint), "paint"); Own(_paint);
                Check(Method<MakeFrom>(_device, 3)(_device, new[] { Numbers * 4, 0, 4, 0, 0, 0 }, IntPtr.Zero, out _constants), "constants"); Own(_constants);
                byte[] place = Compile(shader, "place", "vs_5_0"), fleck = Compile(shader, "fleck", "ps_5_0");
                Check(Method<MakeShader>(_device, 12)(_device, place, new IntPtr(place.Length), IntPtr.Zero, out _place), "place"); Own(_place);
                Check(Method<MakeShader>(_device, 15)(_device, fleck, new IntPtr(fleck.Length), IntPtr.Zero, out _fleck), "fleck"); Own(_fleck);
                Check(Method<MakeFrom>(_device, 3)(_device, new[] { MostFlecks * 16, 0, 8, 0, 0, 0 }, IntPtr.Zero, out _flecks), "flecks"); Own(_flecks);
                Check(Method<MakeView>(_device, 7)(_device, _flecks, new[] { 2, 1, 0, MostFlecks, 0, 0 }, out _flecksView), "flecks 2"); Own(_flecksView);
                var over = new int[66]; // colour + (1 - alpha) * what is below
                over[2] = 1; over[3] = 2; over[4] = 6; over[5] = 1; over[6] = 2; over[7] = 6; over[8] = 1; over[9] = 15;
                Check(Method<MakeState>(_device, 20)(_device, over, out _over), "over"); Own(_over);
            }
            catch { Dispose(); throw; }
        }

        /// <summary>The graphics card that Windows makes up has a number of its own.</summary>
        private bool IsPretended()
        {
            Guid dxgiDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            IntPtr dxgi, adapter;
            Check(Marshal.QueryInterface(_device, ref dxgiDevice, out dxgi), "dxgi"); Own(dxgi);
            Check(Method<MakeSimple>(dxgi, 7)(dxgi, out adapter), "adapter"); Own(adapter);
            var d = new int[80]; // 128 letters of its name, then who made it and which one it is
            Check(Method<Tell>(adapter, 8)(adapter, d), "adapter 2");
            return d[64] == 0x1414 && d[65] == 0x8C;
        }

        private void Connect(IntPtr window)
        {
            Guid dxgiDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"), factory2 = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
            Guid swap2 = new Guid("a8be2ac4-199f-4946-b331-79599fb98de7"), texture = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            Guid composition = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");
            IntPtr dxgi, factory, swap1, dcomp, target, visual;
            Check(Marshal.QueryInterface(_device, ref dxgiDevice, out dxgi), "dxgi"); Own(dxgi);
            Check(CreateDXGIFactory2(0, ref factory2, out factory), "factory"); Own(factory);
            // Width, height, BGRA, not stereo, one sample, drawn into, two pictures, stretched, flipped, see-through, with a signal
            var d = new[] { _w, _h, 87, 0, 1, 0, 0x20, 2, 0, 3, 1, 0x40 };
            Check(Method<MakeSwap>(factory, 24)(factory, _device, d, IntPtr.Zero, out swap1), "pictures"); Own(swap1);
            Check(Marshal.QueryInterface(swap1, ref swap2, out _swap), "pictures 2"); Own(_swap);
            Check(Method<SetNumber>(_swap, 31)(_swap, 1), "latency");
            Ready = Method<GetHandle>(_swap, 33)(_swap);
            Check(Method<GetBuffer>(_swap, 9)(_swap, 0, ref texture, out _picture), "picture"); Own(_picture);
            Check(DCompositionCreateDevice(dxgi, ref composition, out dcomp), "composition"); Own(dcomp);
            Check(Method<MakeTarget>(dcomp, 6)(dcomp, window, 1, out target), "window"); Own(target);
            Check(Method<MakeSimple>(dcomp, 7)(dcomp, out visual), "visual"); Own(visual);
            Check(Method<Set>(visual, 15)(visual, _swap), "content");
            Check(Method<Set>(target, 3)(target, visual), "root");
            Check(Method<Simple>(dcomp, 3)(dcomp), "commit");
        }

        /// <summary>The words on a body. They are painted in the same step, so they cannot lag behind.</summary>
        public void SetWords(int body, byte[] pixels, int w, int h)
        {
            if (_wordsView[body] != IntPtr.Zero) { Marshal.Release(_wordsView[body]); Marshal.Release(_words[body]); _owned.Remove(_wordsView[body]); _owned.Remove(_words[body]); _wordsView[body] = _words[body] = IntPtr.Zero; }
            if (pixels == null) return;
            _words[body] = Texture(w, h, 1, 8, 0, pixels);
            Check(Method<Make>(_device, 7)(_device, _words[body], IntPtr.Zero, out _wordsView[body]), "words"); Own(_wordsView[body]);
        }

        private static readonly float[] Clear = new float[4];

        /// <param name="c">What the shader needs to know. The first four are the part of the picture that is painted.</param>
        /// <param name="flecks">What is in the air around the bodies: middle, radius and how visible, for each.</param>
        /// <param name="parts">What to paint of that part of the picture, without overlaps. Null for all of it.</param>
        /// <param name="every">2 to show it for two pictures of the screen.</param>
        public void Draw(float[] c, float[] background = null, float[] flecks = null, int count = 0, IList<RectI> parts = null, int every = 1)
        {
            Method<OutputTo>(_context, 33)(_context, 1, ref _target, IntPtr.Zero);
            Method<View>(_context, 44)(_context, 1, new[] { 0f, 0, _w, _h, 0, 1 });
            Method<ClearTo>(_context, 50)(_context, _target, background ?? Clear);
            var all = new Native.RECT { Left = Math.Max(0, (int)c[0]), Top = Math.Max(0, (int)c[1]), Right = Math.Min(_w, (int)c[2]), Bottom = Math.Min(_h, (int)c[3]) };
            Native.RECT[] now = all.Right <= all.Left || all.Bottom <= all.Top ? new Native.RECT[0] : parts == null ? new[] { all } : parts.Select(p => new Native.RECT { Left = p.X, Top = p.Y, Right = p.Right, Bottom = p.Bottom }).ToArray();
            if (now.Length > 0)
            {
                Method<One>(_context, 24)(_context, new IntPtr(5));
                Method<Slots>(_context, 7)(_context, 0, 1, ref _constants);
                Method<Slots>(_context, 16)(_context, 0, 1, ref _constants);
                Method<Blending>(_context, 35)(_context, _over, null, 0xFFFFFFFF);
                for (int i = 0; i < 2; i++) { IntPtr v = _wordsView[i]; Method<Slots>(_context, 8)(_context, (uint)i, 1, ref v); }
                Method<Update>(_context, 48)(_context, _constants, 0, IntPtr.Zero, c, 0, 0);
                if (flecks != null && count > 0)
                {
                    Method<UpdatePart>(_context, 48)(_context, _flecks, 0, new[] { 0, 0, 0, count * 16, 1, 1 }, flecks, 0, 0);
                    Method<Slots>(_context, 25)(_context, 2, 1, ref _flecksView);
                    Method<Shader>(_context, 11)(_context, _place, IntPtr.Zero, 0);
                    Method<Shader>(_context, 9)(_context, _fleck, IntPtr.Zero, 0);
                    Method<DrawMany>(_context, 21)(_context, 4, (uint)count, 0, 0);
                }
                Method<Shader>(_context, 11)(_context, _corner, IntPtr.Zero, 0);
                Method<Shader>(_context, 9)(_context, _paint, IntPtr.Zero, 0);
                foreach (Native.RECT part in now)
                {
                    if (parts != null)
                    {
                        c[0] = part.Left; c[1] = part.Top; c[2] = part.Right; c[3] = part.Bottom;
                        Method<Update>(_context, 48)(_context, _constants, 0, IntPtr.Zero, c, 0, 0);
                    }
                    Method<DrawNow>(_context, 13)(_context, 4, 0);
                }
                c[0] = all.Left; c[1] = all.Top; c[2] = all.Right; c[3] = all.Bottom;
            }
            _frames++;
            if (_offscreen) return;

            // Only what has changed is put together anew by Windows.
            Native.RECT[] changed = _frames < 3 ? new[] { new Native.RECT { Right = _w, Bottom = _h } }
                : now.Length == _before.Length ? now.Select((p, i) => Around(new[] { p, _before[i] })).ToArray()
                : new[] { Around(now.Concat(_before)) };
            _before = now;
            GCHandle pin = GCHandle.Alloc(changed, GCHandleType.Pinned);
            var how = new PresentHow { Count = (uint)changed.Length, Changed = pin.AddrOfPinnedObject() };
            int hr = Method<Present>(_swap, 22)(_swap, (uint)every, 0, ref how);
            pin.Free();
            Check(hr, "show");
        }

        private static Native.RECT Around(IEnumerable<Native.RECT> all) { return all.Aggregate((a, b) => new Native.RECT { Left = Math.Min(a.Left, b.Left), Top = Math.Min(a.Top, b.Top), Right = Math.Max(a.Right, b.Right), Bottom = Math.Max(a.Bottom, b.Bottom) }); }

        private IntPtr Texture(int w, int h, int usage, int bind, int cpu, byte[] pixels)
        {
            var d = new[] { w, h, 1, 1, 87, 1, 0, usage, bind, cpu, 0 };
            IntPtr t, data = IntPtr.Zero;
            GCHandle pin = GCHandle.Alloc(pixels ?? new byte[0], GCHandleType.Pinned);
            if (pixels != null)
            {
                data = Marshal.AllocHGlobal(16);
                Marshal.WriteIntPtr(data, pin.AddrOfPinnedObject());
                Marshal.WriteInt32(data, 8, w * 4);
                Marshal.WriteInt32(data, 12, 0);
            }
            int hr = Method<MakeFrom>(_device, 5)(_device, d, data, out t);
            pin.Free();
            if (data != IntPtr.Zero) Marshal.FreeHGlobal(data);
            Check(hr, "texture"); Own(t);
            return t;
        }

        /// <summary>The finished picture, for looking at it without a screen.</summary>
        public Bitmap Read()
        {
            IntPtr copy = Texture(_w, _h, 3, 0, 0x20000, null);
            Method<Two>(_context, 47)(_context, copy, _picture);
            Mapped m;
            Check(Method<Map>(_context, 14)(_context, copy, 0, 1, 0, out m), "read");
            var b = new Bitmap(_w, _h, PixelFormat.Format32bppPArgb);
            BitmapData d = b.LockBits(new Rectangle(0, 0, _w, _h), ImageLockMode.WriteOnly, b.PixelFormat);
            var row = new byte[_w * 4];
            for (int y = 0; y < _h; y++) { Marshal.Copy(new IntPtr(m.Data.ToInt64() + (long)y * m.RowPitch), row, 0, row.Length); Marshal.Copy(row, 0, d.Scan0 + y * d.Stride, row.Length); }
            b.UnlockBits(d);
            Method<Unmap>(_context, 15)(_context, copy, 0);
            return b;
        }

        private static byte[] Compile(string source, string entry, string target)
        {
            byte[] text = Encoding.ASCII.GetBytes(source);
            IntPtr code, errors;
            int hr = D3DCompile(text, new IntPtr(text.Length), null, IntPtr.Zero, IntPtr.Zero, entry, target, 1 << 15, 0, out code, out errors);
            if (hr < 0) throw new InvalidOperationException(errors == IntPtr.Zero ? "Shader " + hr : Marshal.PtrToStringAnsi(Method<GetHandle>(errors, 3)(errors)));
            if (errors != IntPtr.Zero) Marshal.Release(errors);
            var bytes = new byte[Method<GetHandle>(code, 4)(code).ToInt64()];
            Marshal.Copy(Method<GetHandle>(code, 3)(code), bytes, 0, bytes.Length);
            Marshal.Release(code);
            return bytes;
        }

        private static void Check(int hr, string what) { if (hr < 0) throw new InvalidOperationException(what + " 0x" + hr.ToString("X8")); }
        private void Own(IntPtr o) { _owned.Add(o); }
        public void Dispose() { for (int i = _owned.Count - 1; i >= 0; i--) Marshal.Release(_owned[i]); _owned.Clear(); }

        private static readonly Dictionary<KeyValuePair<long, Type>, object> Known = new Dictionary<KeyValuePair<long, Type>, object>();
        private static T Method<T>(IntPtr o, int number) where T : class
        {
            IntPtr f = Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), number * IntPtr.Size);
            var key = new KeyValuePair<long, Type>(f.ToInt64(), typeof(T));
            object d;
            if (!Known.TryGetValue(key, out d)) Known[key] = d = Marshal.GetDelegateForFunctionPointer(f, typeof(T));
            return (T)d;
        }

        [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, int[] levels, uint count, uint sdk, out IntPtr device, out int level, out IntPtr context);
        [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory2(uint flags, ref Guid type, out IntPtr factory);
        [DllImport("dcomp.dll")] private static extern int DCompositionCreateDevice(IntPtr dxgi, ref Guid type, out IntPtr device);
        [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)] private static extern int D3DCompile(byte[] source, IntPtr length, string name, IntPtr defines, IntPtr include, string entry, string target, uint flags, uint flags2, out IntPtr code, out IntPtr errors);

        private delegate int Simple(IntPtr o);
        private delegate int Tell(IntPtr o, [Out] int[] d);
        private delegate void One(IntPtr o, IntPtr a);
        private delegate void Two(IntPtr o, IntPtr a, IntPtr b);
        private delegate int Set(IntPtr o, IntPtr a);
        private delegate int SetNumber(IntPtr o, uint n);
        private delegate IntPtr GetHandle(IntPtr o);
        private delegate int Make(IntPtr o, IntPtr of, IntPtr d, out IntPtr made);
        private delegate int MakeSimple(IntPtr o, out IntPtr made);
        private delegate int MakeFrom(IntPtr o, int[] d, IntPtr data, out IntPtr made);
        private delegate int MakeState(IntPtr o, int[] d, out IntPtr made);
        private delegate int MakeShader(IntPtr o, byte[] code, IntPtr length, IntPtr linkage, out IntPtr made);
        private delegate int MakeSwap(IntPtr o, IntPtr device, int[] d, IntPtr output, out IntPtr made);
        private delegate int MakeTarget(IntPtr o, IntPtr window, int top, out IntPtr made);
        private delegate int GetBuffer(IntPtr o, uint n, ref Guid type, out IntPtr made);
        private delegate int Present(IntPtr o, uint every, uint flags, ref PresentHow how);
        private delegate void OutputTo(IntPtr o, uint n, ref IntPtr target, IntPtr depth);
        private delegate void View(IntPtr o, uint n, float[] v);
        private delegate void ClearTo(IntPtr o, IntPtr target, float[] c);
        private delegate void Shader(IntPtr o, IntPtr shader, IntPtr classes, uint n);
        private delegate void Slots(IntPtr o, uint first, uint n, ref IntPtr what);
        private delegate void Blending(IntPtr o, IntPtr state, float[] factor, uint mask);
        private delegate void Update(IntPtr o, IntPtr to, uint part, IntPtr box, float[] data, uint row, uint depth);
        private delegate void UpdatePart(IntPtr o, IntPtr to, uint part, int[] box, float[] data, uint row, uint depth);
        private delegate int MakeView(IntPtr o, IntPtr of, int[] d, out IntPtr made);
        private delegate void DrawNow(IntPtr o, uint n, uint first);
        private delegate void DrawMany(IntPtr o, uint corners, uint n, uint first, uint firstOne);
        private delegate int Map(IntPtr context, IntPtr texture, uint level, int access, uint flags, out Mapped m);
        private delegate void Unmap(IntPtr context, IntPtr texture, uint level);
        [StructLayout(LayoutKind.Sequential)] private struct Mapped { public IntPtr Data; public int RowPitch, DepthPitch; }
        [StructLayout(LayoutKind.Sequential)] private struct PresentHow { public uint Count; public IntPtr Changed, Scrolled, Offset; }
    }
}
