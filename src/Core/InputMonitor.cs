using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Glide.Core
{
    public enum Hotkey { GoOn, Decline, Talk }

    /// <summary>What the user has used while a task runs.</summary>
    public enum HandOn { Mouse, Keyboard }

    /// <summary>One keyboard or mouse event, as the rules below need to see it.</summary>
    public struct InputEvent
    {
        public bool IsKey;
        public bool IsKeyDown;
        public bool IsMove, IsWheel;
        public uint Key;
        public PointI At;
        /// <summary>Sent by this app.</summary>
        public bool Ours;
        /// <summary>Sent by any program and not by a physical device.</summary>
        public bool Injected;
        public bool Ctrl, Alt;
        public long Milliseconds;
    }

    /// <summary>
    /// Decides what the user's own input means. Kept apart from the Windows hook so it can be tested.
    /// While a task runs, a click or a key that this app did not send means that the user is doing something themselves.
    /// Moving the mouse means nothing yet: whoever needs the pointer just then waits for it, see <see cref="InputExecutor"/>.
    /// </summary>
    public sealed class TakeoverRules
    {
        public const int DoubleEscMs = 700;
        /// <summary>Holding the talk key at least this long means: listen until I let go. Anything shorter is a tap.</summary>
        public const int HoldMs = 350;
        private const uint VkEsc = 0x1B, VkEnter = 0x0D, VkBackspace = 0x08, VkSpace = 0x20, VkPageUp = 0x21, VkPageDown = 0x22, VkMute = 0xAD, VkPlayPause = 0xB3;

        /// <summary>The user has clicked, scrolled or pressed a key while they were being watched. Reported once.</summary>
        public Action<HandOn> Takeover = delegate { };
        /// <summary>Esc was pressed during a task. Returns true if that holds it up, in which case no other app sees it.</summary>
        public Func<bool> HoldRequested = delegate { return false; };
        public Action StopRequested = delegate { };
        /// <summary>Returns true if the hotkey was of use, in which case no other app sees it.</summary>
        public Func<Hotkey, bool> HotkeyPressed = delegate { return false; };
        /// <summary>The talk key was let go. True if it had been held down, false if it was only tapped.</summary>
        public Action<bool> TalkReleased = delegate { };
        /// <summary>Esc was pressed. Returns true if it closed something of this app, in which case no other app sees it.</summary>
        public Func<bool> Dismiss = delegate { return false; };
        /// <summary>The user or Claude scrolled with the wheel or a page key.</summary>
        public Action Scrolled = delegate { };
        /// <summary>Ctrl+Space instead of Ctrl+Alt+Space.</summary>
        public volatile bool TalkWithCtrlSpace;

        private volatile bool _watching;
        private bool _escHeld, _escUsed;
        private long _lastEsc = long.MinValue / 2;
        private bool _talkHeld;
        private long _talkSince;

        /// <summary>True while a task exists, running or paused. Esc twice stops it.</summary>
        public volatile bool TaskActive;
        public bool IsWatching { get { return _watching; } }

        public void Watch(bool on) { _watching = on; }

        /// <summary>Louder, quieter, next song: whoever presses these is not working on the same thing as Glide.</summary>
        internal static bool IsMediaKey(uint key) { return key >= VkMute && key <= VkPlayPause; }

        /// <summary>Returns true if the event should be kept from other apps.</summary>
        public bool Handle(InputEvent e)
        {
            if (e.IsWheel || e.IsKey && e.IsKeyDown && (e.Key == VkPageUp || e.Key == VkPageDown)) Scrolled();
            if (e.Ours) return false;
            if (e.IsKey) return HandleKey(e);
            if (_watching && !e.IsMove) TakeOver(HandOn.Mouse);
            return false;
        }

        private bool HandleKey(InputEvent e)
        {
            if (e.Key == VkEsc)
            {
                if (!e.IsKeyDown) { _escHeld = false; return false; }
                bool repeat = _escHeld; // Holding Esc down is one press, not two.
                _escHeld = true;
                if (repeat) return _escUsed;
                if (TaskActive && e.Milliseconds - _lastEsc <= DoubleEscMs) { _lastEsc = long.MinValue / 2; StopRequested(); return _escUsed = true; }
                _lastEsc = e.Milliseconds;
                return _escUsed = !e.Injected && Dismiss() || TaskActive && HoldRequested();
            }
            if (e.Key == VkSpace && _talkHeld)
            {
                // Windows repeats a key that is held down. No app sees any of it.
                if (e.IsKeyDown) return true;
                _talkHeld = false;
                TalkReleased(e.Milliseconds - _talkSince >= HoldMs);
                return true;
            }
            if (!e.IsKeyDown) return false;
            // Only a physical key press may approve something. Another program cannot press it for the user.
            if (e.Ctrl && !e.Injected)
            {
                if (e.Alt && e.Key == VkEnter && HotkeyPressed(Hotkey.GoOn)) return true;
                if (e.Alt && e.Key == VkBackspace && HotkeyPressed(Hotkey.Decline)) return true;
                if (e.Alt != TalkWithCtrlSpace && e.Key == VkSpace && HotkeyPressed(Hotkey.Talk))
                {
                    _talkHeld = true;
                    _talkSince = e.Milliseconds;
                    return true;
                }
            }
            if (_watching && !IsMediaKey(e.Key)) TakeOver(HandOn.Keyboard);
            return false;
        }

        private void TakeOver(HandOn what) { _watching = false; Takeover(what); }
    }

    /// <summary>
    /// Listens to all keyboard and mouse input while the app is open, through Windows' low-level hooks.
    /// Nothing is recorded or stored: each event is judged by <see cref="TakeoverRules"/> and forgotten.
    /// </summary>
    public sealed class InputMonitor : IDisposable
    {
        public readonly TakeoverRules Rules = new TakeoverRules();
        /// <summary>Nobody is busy with the mouse or the keyboard if nothing has been pressed for this long.</summary>
        private const int QuietMs = 250;
        /// <summary>How long the user has to leave everything alone before Glide goes on after they have done something in between.</summary>
        private const int AfterClickMs = 1000, AfterKeyMs = 2000, AfterMoveMs = 500;
        /// <summary>The same for a password: after the last key, and after a click if a password manager has filled it in.</summary>
        private const int AfterPasswordMs = 3000, AfterFillingMs = 6000;
        /// <summary>A hand that rests on the mouse trembles, and some mice do so on their own. That is no movement.</summary>
        private const int StillPx = 6;
        private readonly ManualResetEventSlim _started = new ManualResetEventSlim();
        private readonly Native.HookProc _keyProc, _mouseProc; // Kept here so they are not garbage collected.
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private Thread _thread;
        private uint _threadId;
        private IntPtr _keyHook, _mouseHook;
        private long _lastMove = -10000, _lastPress = -10000, _lastKey = -10000;
        /// <summary>Where the pointer last was when it really moved. Only for the thread with the hooks.</summary>
        private PointI _rest;
        private int _ownKeys, _ownMouse, _wheelProbe;

        public InputMonitor() { _keyProc = OnKey; _mouseProc = OnMouse; }

        /// <summary>Returns false if Windows refused the hooks. Tasks must not run then.</summary>
        public bool Start()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "Input monitor", Priority = ThreadPriority.Highest };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            _started.Wait(3000);
            return _keyHook != IntPtr.Zero && _mouseHook != IntPtr.Zero;
        }

        private void Loop()
        {
            _threadId = Native.GetCurrentThreadId();
            IntPtr module = Native.GetModuleHandle(null);
            _keyHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _keyProc, module, 0);
            _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, module, 0);
            _started.Set();
            Native.MSG m;
            while (Native.GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { }
            if (_keyHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_keyHook);
            if (_mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_mouseHook);
        }

        /// <summary>
        /// Windows silently drops a hook that once answered too slowly. This sends two events that do
        /// nothing and checks that both arrive, so a lost hook is noticed before anything is clicked.
        /// </summary>
        /// <exception cref="AssistantException">Windows takes no input from Glide, with the reason for the user.</exception>
        public bool IsListening()
        {
            ProtectedGame game = ProtectedGame.Find();
            if (game != null) throw new AssistantException(game.Problem, "game_open");
            int keys = Volatile.Read(ref _ownKeys), mouse = Volatile.Read(ref _ownMouse);
            SendInputDevice.SendProbe();
            for (int i = 0; i < 60; i++)
            {
                if (Volatile.Read(ref _ownKeys) != keys && Volatile.Read(ref _ownMouse) != mouse) return true;
                Thread.Sleep(10);
            }
            return false;
        }

        /// <summary>
        /// True if Windows is set to scroll the other way round ("Down motion scrolls up"). Windows applies
        /// that to input from programs too, so without this every scroll would go the wrong way. It is
        /// measured and not looked up: a marked wheel event is sent, and the hook keeps it from every app.
        /// </summary>
        public bool WheelIsReversed(bool horizontal)
        {
            Volatile.Write(ref _wheelProbe, 0);
            SendInputDevice.SendWheelProbe(horizontal);
            for (int i = 0; i < 200 && Volatile.Read(ref _wheelProbe) == 0; i++) Thread.Sleep(1);
            int seen = Volatile.Read(ref _wheelProbe);
            if (seen == 0) throw new ProtocolException("The scroll direction could not be determined, so nothing was scrolled.");
            return seen < 0;
        }

        /// <summary>Waits until nothing is being pressed, then starts watching for the user to do something themselves.</summary>
        public async Task WatchWhenQuietAsync(CancellationToken stop)
        {
            while (Since(ref _lastPress) < QuietMs || Since(ref _lastKey) < QuietMs || AnythingHeld()) await Task.Delay(40, stop).ConfigureAwait(false);
            Rules.Watch(true);
        }

        public void StopWatching() { Rules.Watch(false); }

        /// <summary>For how many milliseconds the user has not moved the mouse.</summary>
        public int MouseStillFor { get { return (int)Math.Min(int.MaxValue, Since(ref _lastMove)); } }

        private long Since(ref long moment) { return _clock.ElapsedMilliseconds - Volatile.Read(ref moment); }

        /// <summary>Waits until the user is done with what they are doing themselves.</summary>
        /// <param name="password">True if they first have to fill in a password.</param>
        public async Task WhenDoneAsync(bool password, CancellationToken stop)
        {
            long from = _clock.ElapsedMilliseconds;
            while (true)
            {
                await Task.Delay(40, stop).ConfigureAwait(false);
                bool typed = Volatile.Read(ref _lastKey) >= from;
                if (password && !typed && Volatile.Read(ref _lastPress) < from) continue; // They have not begun yet.
                if (Since(ref _lastKey) < (password ? AfterPasswordMs : AfterKeyMs) || Since(ref _lastPress) < (password && !typed ? AfterFillingMs : AfterClickMs)) continue;
                if (Since(ref _lastMove) >= AfterMoveMs && !AnythingHeld()) return;
            }
        }

        private static bool AnythingHeld()
        {
            foreach (int vk in new[] { 0x01, 0x02, 0x04, 0x10, 0x11, 0x12, 0x5B, 0x5C }) if (Native.GetAsyncKeyState(vk) < 0) return true;
            return false;
        }

        private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                var k = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                int msg = wParam.ToInt32();
                var e = new InputEvent
                {
                    IsKey = true,
                    IsKeyDown = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN,
                    Key = k.vkCode,
                    Ours = k.dwExtraInfo == SendInputDevice.Mark,
                    Injected = (k.flags & 0x10) != 0,
                    Ctrl = Native.GetAsyncKeyState(0x11) < 0,
                    Alt = Native.GetAsyncKeyState(0x12) < 0,
                    Milliseconds = _clock.ElapsedMilliseconds
                };
                if (e.Ours) Interlocked.Increment(ref _ownKeys); else if (!TakeoverRules.IsMediaKey(e.Key)) Volatile.Write(ref _lastKey, e.Milliseconds);
                if (Judge(e)) return new IntPtr(1);
            }
            return Native.CallNextHookEx(_keyHook, code, wParam, lParam);
        }

        private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                var m = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                if (m.dwExtraInfo == SendInputDevice.WheelProbeMark)
                {
                    Volatile.Write(ref _wheelProbe, (short)(m.mouseData >> 16) < 0 ? -1 : 1);
                    return new IntPtr(1);
                }
                var e = new InputEvent
                {
                    IsMove = wParam.ToInt32() == Native.WM_MOUSEMOVE,
                    IsWheel = wParam.ToInt32() == Native.WM_MOUSEWHEEL,
                    At = new PointI(m.pt.X, m.pt.Y),
                    Ours = m.dwExtraInfo == SendInputDevice.Mark,
                    Injected = (m.flags & 1) != 0,
                    Milliseconds = _clock.ElapsedMilliseconds
                };
                if (e.Ours) Interlocked.Increment(ref _ownMouse);
                else if (!e.IsMove) Volatile.Write(ref _lastPress, e.Milliseconds);
                else if (_rest.DistanceTo(e.At) > StillPx) Volatile.Write(ref _lastMove, e.Milliseconds);
                else e.At = _rest;
                if (e.Ours || e.IsMove) _rest = e.At;
                Judge(e);
            }
            return Native.CallNextHookEx(_mouseHook, code, wParam, lParam);
        }

        private bool Judge(InputEvent e)
        {
            // An exception escaping into Windows would end the app, so nothing may get past here.
            try { return Rules.Handle(e); } catch (Exception) { return false; }
        }

        public void Dispose()
        {
            if (_thread == null) return;
            Native.PostThreadMessage(_threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(1000);
            _thread = null;
        }
    }
}
