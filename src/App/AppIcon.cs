using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glide.Core;

namespace Glide.App
{
    /// <summary>The icon by which people know an app, as Windows shows it on the taskbar. Null if there is none.</summary>
    public static class AppIcon
    {
        private const int Size = 64;

        /// <summary>Of the app that this window belongs to.</summary>
        public static ImageSource Of(IntPtr window)
        {
            string id = Id(window), file = id == null ? File(window) : null;
            return (id == null ? null : Read("shell:AppsFolder\\" + id)) ?? (file == null ? null : Read(file));
        }

        /// <param name="id">What Windows calls the app, for example MSEdge.</param>
        public static ImageSource OfApp(string id) { return Read("shell:AppsFolder\\" + id); }

        /// <summary>Apps from the store share one program for their windows, so its file would have the wrong icon.</summary>
        private static string Id(IntPtr window)
        {
            Guid kind = typeof(IPropertyStore).GUID;
            IPropertyStore store;
            if (Native.WindowClass(window) != "ApplicationFrameWindow" || SHGetPropertyStoreForWindow(window, ref kind, out store) != 0) return null;
            var key = new PropertyKey { Kind = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Number = 5 };
            var value = new PropVariant();
            try { return store.GetValue(ref key, out value) == 0 && value.Type == 31 ? Marshal.PtrToStringUni(value.Text) : null; }
            finally { PropVariantClear(ref value); Marshal.ReleaseComObject(store); }
        }

        private static string File(IntPtr window)
        {
            uint pid;
            Native.GetWindowThreadProcessId(window, out pid);
            IntPtr process = OpenProcess(0x1000, false, pid); // Only to ask for its name.
            if (process == IntPtr.Zero) return null;
            try
            {
                var name = new StringBuilder(1024);
                int length = name.Capacity;
                return QueryFullProcessImageName(process, 0, name, ref length) ? name.ToString() : null;
            }
            finally { CloseHandle(process); }
        }

        private static ImageSource Read(string path)
        {
            Guid kind = typeof(IShellItemImageFactory).GUID;
            IShellItemImageFactory item;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref kind, out item) != 0) return null;
            IntPtr picture = IntPtr.Zero;
            try
            {
                if (item.GetImage(new Wide { X = Size, Y = Size }, 4, out picture) != 0) return null; // The icon, never a preview.
                var d = new Dib();
                if (GetObject(picture, Marshal.SizeOf(typeof(Dib)), ref d) == 0 || d.Bits == IntPtr.Zero || d.BitsPerPixel != 32) return null;
                var bytes = new byte[d.WidthBytes * d.Height];
                Marshal.Copy(d.Bits, bytes, 0, bytes.Length);
                if (d.InfoHeight > 0)
                {
                    // It is stored upside down.
                    var turned = new byte[bytes.Length];
                    for (int y = 0; y < d.Height; y++) Buffer.BlockCopy(bytes, y * d.WidthBytes, turned, (d.Height - 1 - y) * d.WidthBytes, d.WidthBytes);
                    bytes = turned;
                }
                BitmapSource s = BitmapSource.Create(d.Width, d.Height, 96, 96, PixelFormats.Pbgra32, null, bytes, d.WidthBytes);
                s.Freeze();
                return s;
            }
            finally { if (picture != IntPtr.Zero) DeleteObject(picture); Marshal.ReleaseComObject(item); }
        }

        [StructLayout(LayoutKind.Sequential)] private struct Wide { public int X, Y; }
        [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct PropertyKey { public Guid Kind; public int Number; }
        [StructLayout(LayoutKind.Sequential)] private struct PropVariant { public ushort Type, A, B, C; public IntPtr Text, Rest; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Dib
        {
            public int Type, Width, Height, WidthBytes;
            public short Planes, BitsPerPixel;
            public IntPtr Bits;
            public int InfoSize, InfoWidth, InfoHeight;
            public short InfoPlanes, InfoBits;
            public int Compression, ImageSize, PerMeterX, PerMeterY, Used, Important, Red, Green, Blue;
            public IntPtr Section;
            public int Offset;
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory { [PreserveSig] int GetImage(Wide size, int flags, out IntPtr picture); }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint i, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid kind, out IShellItemImageFactory item);
        [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid kind, out IPropertyStore store);
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
        [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr picture, int size, ref Dib d);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr picture);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int length);
    }
}
