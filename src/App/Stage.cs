using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using Glide.Core;

namespace Glide.App
{
    /// <summary>
    /// The see-through window in which Glide's paint moves, as large as the monitor, with a thread of its own that paints
    /// it. Clicks pass through it, it never gets the keyboard, and no picture of the screen shows it. What people click on
    /// is the <see cref="ControlBar"/>, which hands over its words as a picture, so that both move in the same step.
    /// </summary>
    public sealed class Stage : IDisposable
    {
        /// <summary>Tests and recordings of the look itself need to see it.</summary>
        public static bool InPictures;

        private readonly object _gate = new object();
        private List<Action> _todo = new List<Action>();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly Thread _thread;
        private volatile bool _closing, _works;
        private volatile float _level;

        // Everything from here on belongs to the thread.
        private readonly Life _life = new Life();
        private readonly Picture[] _words = new Picture[2];
        private readonly float[] _numbers = new float[Layer.Numbers];
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private Layer _layer;
        private IntPtr _window;
        private RectI _monitor;
        private bool _visible, _leaving;
        private double _last, _unit = 1;
        private int _failed;

        /// <summary>There is nothing to paint with. Called on the painting thread.</summary>
        private readonly Action _broke;

        public Stage(Action broke)
        {
            _broke = broke;
            _thread = new Thread(Run) { IsBackground = true, Name = "Paint", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }


        /// <summary>The window, so that others can be put below it.</summary>
        public IntPtr Handle { get { return _window; } }

        /// <summary>The user does not want movement: everything is where it belongs at once.</summary>
        public bool Calm { set { Do(() => _life.Calm = value); } }

        private void Do(Action a) { lock (_gate) _todo.Add(a); _wake.Set(); }

        // ----- from the thread of the windows. The places are in pixels of the whole desktop. -----

        /// <param name="rest">Where it rests, in units from the corner of the monitor. It comes out of there.</param>
        public void Open(RectI monitor, Rect rest) { Do(() => { bool fresh = !_visible || !_monitor.Equals(monitor); _leaving = false; if (fresh) Begin(monitor, rest); Raise(); }); }
        public void Show(Pose home, Pose worker) { Do(() => { _life.Show(home, worker); Words(0, home); Words(1, worker); }); }
        /// <summary>The thing the next action is about, or null.</summary>
        public void Aim(RectI? target)
        {
            Do(() =>
            {
                if (target == null) { _life.Aim(null); return; }
                RectI r = target.Value;
                _life.Aim(new Rect((r.X - _monitor.X) / _unit, (r.Y - _monitor.Y) / _unit, r.Width / _unit, r.Height / _unit));
            });
        }
        /// <summary>How loud the user speaks, from 0 to 1.</summary>
        public void SetLevel(float level) { bool quiet = _level <= 0; _level = level; if (level > 0 && quiet) _wake.Set(); }
        public void Hide() { Do(() => { if (_visible) { _leaving = true; _life.Leave(); } }); }
        /// <summary>In front of other windows that always stay on top as well.</summary>
        public void ToFront() { Do(Raise); }

        public void Dispose()
        {
            _closing = true;
            _wake.Set();
            _thread.Join(2000);
        }

        // ----- the thread -----

        private void Run()
        {
            try { Connect(ScreenCapture.Monitors()[0]); _works = true; }
            catch (Exception e) { if (!CanHappen(e)) throw; Lose(); _broke(); }
            while (!_closing)
            {
                List<Action> todo;
                lock (_gate) { todo = _todo; _todo = new List<Action>(); }
                try
                {
                    foreach (Action a in todo) a();
                    if (_works) Next(todo.Count > 0); else _wake.WaitOne();
                    _failed = 0;
                }
                catch (Exception e)
                {
                    if (!CanHappen(e)) throw;
                    // The driver was updated, or the graphics card was taken away. It gets another chance or two.
                    Lose();
                    try { if (++_failed > 3) throw new InvalidOperationException("graphics"); Thread.Sleep(200 * _failed); Connect(_monitor); }
                    catch (Exception again) { if (!CanHappen(again)) throw; _works = false; Lose(); _broke(); }
                }
            }
            Lose();
        }

        private static bool CanHappen(Exception e) { return e is InvalidOperationException || e is DllNotFoundException || e is EntryPointNotFoundException || e is ExternalException; }

        private void Next(bool news)
        {
            if (!_visible) { Wait(-1); return; }
            Point pointer = Pointer();
            bool quiet = _life.IsStill && !news && _level <= .02f;
            if (quiet && !_life.Lives)
            {
                // Nothing moves, so the picture stays as it is. The pointer is looked for now and then if something depends on it.
                int pause = _life.Follows ? 15 : _life.Notices ? 40 : -1;
                Wait(pause);
                Point now = Pointer();
                lock (_gate) if (_todo.Count == 0 && _level <= .02f && (pause < 0 || Math.Abs(now.X - pointer.X) + Math.Abs(now.Y - pointer.Y) < .1)) return;
                _last = _clock.Elapsed.TotalSeconds - 1 / 60.0;
                return;
            }
            WaitForSingleObject(_layer.Ready, 100);
            Pump();
            double at = _clock.Elapsed.TotalSeconds, dt = Math.Max(.001, Math.Min(at - _last, .05));
            _last = at;
            _life.Step(dt, Pointer(), _level, _numbers);
            // Paint that only drifts by itself is slow, so every second picture of the screen is enough for it.
            bool drifts = quiet && _life.IsStill;
            _layer.Draw(_numbers, null, _life.Flecks, _life.FleckCount, _life.Parts, drifts ? 2 : 1);
            DesktopFrames.Ours = new PaintedArea(_life.Parts.Select(p => new RectI(_monitor.X + p.X, _monitor.Y + p.Y, p.Width, p.Height)).ToArray(), drifts ? 4 : 48);
            if (_leaving && _life.IsGone) { _visible = _leaving = false; ShowWindow(_window, 0); }
        }

        private void Wait(int ms)
        {
            IntPtr wake = _wake.SafeWaitHandle.DangerousGetHandle();
            MsgWaitForMultipleObjectsEx(1, ref wake, ms < 0 ? 0xFFFFFFFF : (uint)ms, 0x4FF, 4);
            Pump();
        }

        private static void Pump() { Native.MSG m; while (PeekMessageW(out m, IntPtr.Zero, 0, 0, 1)) DispatchMessageW(ref m); }

        private Point Pointer()
        {
            PointI p = Native.Pointer();
            return new Point((p.X - _monitor.X) / _unit, (p.Y - _monitor.Y) / _unit);
        }

        private void Raise() { if (_window != IntPtr.Zero) Native.ToFront(_window); }

        private void Begin(RectI monitor, Rect rest)
        {
            if (monitor.Width != _monitor.Width || monitor.Height != _monitor.Height) { Lose(); Connect(monitor); }
            _monitor = monitor;
            _unit = Native.ScaleAt(monitor);
            _life.Begin(monitor.Width / _unit, monitor.Height / _unit, _unit, rest, Pointer());
            Native.SetWindowPos(_window, new IntPtr(-1), monitor.X, monitor.Y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            Array.Clear(_numbers, 0, _numbers.Length);
            _layer.Draw(_numbers); // Nothing of the last time may flash up.
            Native.ShowWindow(_window, Native.SW_SHOWNOACTIVATE);
            _visible = true;
            _last = _clock.Elapsed.TotalSeconds - 1 / 60.0;
        }

        private void Words(int body, Pose p)
        {
            Picture now = p == null ? null : p.Words;
            // Words that are about to go stay until nothing is to be seen of them any more.
            if (now == null || now == _words[body]) return;
            _words[body] = now;
            _layer.SetWords(body, now.Pixels, now.Width, now.Height);
        }

        private void Connect(RectI monitor)
        {
            _monitor = monitor;
            // Not copied through memory, on top, clicks pass, no button in the taskbar, never active.
            const int how = 0x00200000 | 8 | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            _window = CreateWindowExW(how, "Static", "Glide paint", 0x80000000, monitor.X, monitor.Y, monitor.Width, monitor.Height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (_window == IntPtr.Zero) throw new InvalidOperationException("window");
            Native.NeverFullScreen(_window);
            SetLayeredWindowAttributes(_window, 0, 255, 2);
            if (!InPictures) Native.SetWindowDisplayAffinity(_window, Native.WDA_EXCLUDEFROMCAPTURE);
            string shader = Shader();
            try { _layer = new Layer(_window, monitor.Width, monitor.Height, shader); }
            catch (InvalidOperationException) { _layer = new Layer(_window, monitor.Width, monitor.Height, shader, false); }
            _life.Thrifty = _layer.ByProcessor;
            for (int i = 0; i < 2; i++) if (_words[i] != null) _layer.SetWords(i, _words[i].Pixels, _words[i].Width, _words[i].Height);
            if (_visible) Native.ShowWindow(_window, Native.SW_SHOWNOACTIVATE);
        }

        private void Lose()
        {
            if (_layer != null) _layer.Dispose();
            _layer = null;
            if (_window != IntPtr.Zero) DestroyWindow(_window);
            _window = IntPtr.Zero;
        }

        /// <summary>How the paint looks, for the graphics card.</summary>
        public static string Shader()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Paint.hlsl"))
            using (var r = new StreamReader(s)) return r.ReadToEnd();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowExW(int ex, string kind, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr module, IntPtr p);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int how);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool PeekMessageW(out Native.MSG m, IntPtr h, uint a, uint b, uint remove);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref Native.MSG m);
        [DllImport("user32.dll")] private static extern uint MsgWaitForMultipleObjectsEx(uint n, ref IntPtr handles, uint ms, uint mask, uint flags);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr h, uint ms);
    }
}
