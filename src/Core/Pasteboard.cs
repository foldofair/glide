using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Glide.Core
{
    /// <summary>Lends out the clipboard for a single paste.</summary>
    public interface IPasteboard
    {
        /// <summary>Puts a text there. False if the clipboard is busy or holds something that could not be put back afterwards.</summary>
        bool Offer(string text);
        /// <summary>True once an app has fetched the text.</summary>
        bool IsTaken { get; }
        /// <summary>Puts back what was there before, after this time. Does not wait for it.</summary>
        void PutBack(int inMs);
        /// <summary>Returns once the clipboard holds what it held before.</summary>
        void WaitUntilBack();
    }

    /// <summary>
    /// The clipboard of Windows. What the user has copied is read into memory, comes back a moment later, and goes nowhere
    /// else. The text for the paste stays out of the clipboard history and off the user's other devices.
    /// </summary>
    public sealed class Pasteboard : IPasteboard
    {
        private Loan _loan;

        public bool Offer(string text)
        {
            WaitUntilBack();
            var loan = new Loan(text);
            if (!loan.Begin()) return false;
            _loan = loan;
            return true;
        }

        public bool IsTaken { get { Loan l = _loan; return l != null && l.IsTaken; } }
        public void PutBack(int inMs) { Loan l = _loan; if (l != null) l.End(inMs); }
        public void WaitUntilBack() { Loan l = _loan; if (l != null) l.Over.WaitOne(5000); _loan = null; }

        /// <summary>One text on the clipboard, with a window and a thread of its own, because Windows asks a window for the text.</summary>
        private sealed class Loan
        {
            private const int WM_RENDERFORMAT = 0x0305, OpenMs = 300, SaveMs = 700, BeginMs = 2000, LongestMs = 15000;
            private const uint UnicodeText = 13, Movable = 0x0002;
            private const long MostBytes = 64L << 20;
            private static readonly IntPtr MessageOnly = new IntPtr(-3);
            /// <summary>Handles of other kinds, which cannot be copied as bytes. Windows makes the picture ones anew from the others.</summary>
            private static readonly HashSet<uint> NotBytes = new HashSet<uint> { 2, 3, 9, 14, 0x80, 0x81, 0x82, 0x83, 0x8E };
            /// <summary>These only mean something as long as the app they come from still owns the clipboard.</summary>
            private static readonly HashSet<string> Bound = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DataObject", "Ole Private Data", "OleClipboardPersistOnFlush", "Link Source", "Link Source Descriptor", "Embed Source", "Embedded Object", "Object Descriptor" };
            private static readonly string[] KeepOut = { "ExcludeClipboardContentFromMonitorProcessing", "Clipboard Viewer Ignore" };
            private static readonly string[] No = { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" };

            private readonly string _text;
            private readonly object _gate = new object();
            private readonly ManualResetEvent _begun = new ManualResetEvent(false);
            public readonly ManualResetEvent Over = new ManualResetEvent(false);
            private readonly List<KeyValuePair<uint, byte[]>> _saved = new List<KeyValuePair<uint, byte[]>>();
            private Dispatcher _loop;
            /// <summary>Shutting the dispatcher down would take the window with it, and with that the right to put things back.</summary>
            private DispatcherFrame _until;
            private bool _late, _holds;
            private volatile bool _taken;

            public Loan(string text) { _text = text; }

            public bool IsTaken { get { return _taken; } }

            public bool Begin()
            {
                // Not a background thread: should Glide be closed in this moment, the clipboard is still put back.
                var t = new Thread(Run) { Name = "Clipboard" };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                _begun.WaitOne(BeginMs);
                lock (_gate) { if (!_holds) _late = true; return _holds; }
            }

            public void End(int inMs) { After(inMs); }

            private void After(int ms)
            {
                _loop.BeginInvoke(new Action(delegate
                {
                    var timer = new DispatcherTimer(DispatcherPriority.Normal, _loop) { Interval = TimeSpan.FromMilliseconds(ms) };
                    timer.Tick += delegate { timer.Stop(); _until.Continue = false; };
                    timer.Start();
                }));
            }

            private void Run()
            {
                try
                {
                    _loop = Dispatcher.CurrentDispatcher;
                    _until = new DispatcherFrame(); // Belongs to the thread that makes it.
                    using (var window = new HwndSource(new HwndSourceParameters("Glide") { ParentWindow = MessageOnly, WindowStyle = 0, Width = 0, Height = 0 }))
                    {
                        window.AddHook(OnMessage);
                        IntPtr w = window.Handle;
                        if (!Take(w)) return;
                        _begun.Set();
                        After(LongestMs); // Whatever happens to the task, the user gets the clipboard back.
                        Dispatcher.PushFrame(_until);
                        GiveBack(w);
                    }
                }
                // Nothing about the clipboard is worth ending Glide for. The text is typed instead, or Claude hears that nobody took it.
                catch (Exception) { }
                finally
                {
                    _begun.Set();
                    Over.Set();
                    if (!_loop.HasShutdownStarted) _loop.InvokeShutdown();
                }
            }

            private static bool Open(IntPtr window)
            {
                var clock = Stopwatch.StartNew();
                while (!OpenClipboard(window))
                {
                    if (clock.ElapsedMilliseconds > OpenMs) return false;
                    Thread.Sleep(10);
                }
                return true;
            }

            private bool Take(IntPtr window)
            {
                if (!Open(window)) return false;
                try
                {
                    if (!Save()) return false;
                    lock (_gate)
                    {
                        if (_late || !EmptyClipboard()) return false;
                        _holds = true;
                    }
                    SetClipboardData(UnicodeText, IntPtr.Zero); // Windows asks for it as soon as somebody wants it.
                    foreach (string name in KeepOut) Put(RegisterClipboardFormat(name), new byte[4]);
                    foreach (string name in No) Put(RegisterClipboardFormat(name), new byte[4]);
                    return true;
                }
                finally { CloseClipboard(); }
            }

            /// <summary>Reads everything that is there. False if it is too much, or of a kind that could not be put back.</summary>
            private bool Save()
            {
                var clock = Stopwatch.StartNew();
                long size = 0;
                int found = 0;
                for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f))
                {
                    found++;
                    if (NotBytes.Contains(f) || f >= 0x200 && f < 0x400) continue;
                    if (f >= 0xC000)
                    {
                        var name = new StringBuilder(200);
                        GetClipboardFormatName(f, name, name.Capacity);
                        if (name.ToString() == "FileContents") return false; // Files that only exist inside another app.
                        if (Bound.Contains(name.ToString())) continue;
                    }
                    IntPtr h = GetClipboardData(f);
                    if (h == IntPtr.Zero) continue;
                    long n = (long)GlobalSize(h).ToUInt64();
                    if ((size += n) > MostBytes || clock.ElapsedMilliseconds > SaveMs) return false;
                    IntPtr p = GlobalLock(h);
                    if (p == IntPtr.Zero) continue;
                    var bytes = new byte[n];
                    try { Marshal.Copy(p, bytes, 0, bytes.Length); } finally { GlobalUnlock(h); }
                    _saved.Add(new KeyValuePair<uint, byte[]>(f, bytes));
                }
                return found == 0 || _saved.Count > 0;
            }

            private void GiveBack(IntPtr window)
            {
                // Something else has been copied in the meantime, so that is what belongs there.
                if (GetClipboardOwner() != window || !Open(window)) return;
                try
                {
                    if (GetClipboardOwner() != window || !EmptyClipboard()) return;
                    foreach (var part in _saved) Put(part.Key, part.Value);
                    // It is in the history already.
                    if (_saved.Count > 0) foreach (string name in No) Put(RegisterClipboardFormat(name), new byte[4]);
                }
                finally { CloseClipboard(); }
            }

            private IntPtr OnMessage(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
            {
                if (message == WM_RENDERFORMAT && (uint)w.ToInt64() == UnicodeText)
                {
                    Put(UnicodeText, Encoding.Unicode.GetBytes(_text + "\0"));
                    _taken = true;
                    handled = true;
                }
                return IntPtr.Zero;
            }

            private static void Put(uint format, byte[] bytes)
            {
                IntPtr h = GlobalAlloc(Movable, new UIntPtr((uint)Math.Max(1, bytes.Length)));
                if (h == IntPtr.Zero) return;
                IntPtr p = GlobalLock(h);
                if (p != IntPtr.Zero) { Marshal.Copy(bytes, 0, p, bytes.Length); GlobalUnlock(h); }
                if (p == IntPtr.Zero || SetClipboardData(format, h) == IntPtr.Zero) GlobalFree(h); // Otherwise it belongs to Windows now.
            }

            [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr window);
            [DllImport("user32.dll")] private static extern bool CloseClipboard();
            [DllImport("user32.dll")] private static extern bool EmptyClipboard();
            [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
            [DllImport("user32.dll")] private static extern uint EnumClipboardFormats(uint after);
            [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
            [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClipboardFormatName(uint format, StringBuilder name, int room);
            [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
            [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr h);
            [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr h);
            [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr h);
            [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr h);
        }
    }
}