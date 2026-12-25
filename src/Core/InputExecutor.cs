using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Glide.Core
{
    /// <summary>The raw mouse and keyboard. Tests replace it with a recorder, so most tests move nothing.</summary>
    public interface IInputDevice
    {
        void Move(PointI screenPoint);
        void Button(MouseButton button, bool down);
        void Wheel(int delta, bool horizontal);
        void Key(ushort virtualKey, bool down);
        void Characters(string oneCharacter);
        PointI Pointer();
        IntPtr Foreground();
    }

    /// <summary>Sends input through Windows' SendInput. Every event carries a mark so it can be told apart from the user's.</summary>
    public sealed class SendInputDevice : IInputDevice
    {
        public static readonly IntPtr Mark = new IntPtr(0x474C4944);
        /// <summary>Marks a wheel event that the input monitor measures and keeps from every app.</summary>
        public static readonly IntPtr WheelProbeMark = new IntPtr(0x474C4957);
        private readonly Func<bool, bool> _wheelReversed;

        /// <param name="wheelReversed">Says whether Windows turns the wheel round, for sideways (true) or up and down (false).</param>
        public SendInputDevice(Func<bool, bool> wheelReversed) { _wheelReversed = wheelReversed; }

        public void Move(PointI p) { Send(MoveTo(p)); }

        private static Native.INPUT MoveTo(PointI p)
        {
            RectI v = Native.VirtualScreen();
            // Windows wants 0..65535 across all monitors and rounds down when converting back, so round up here.
            int x = (int)(((long)(p.X - v.X) * 65536 + v.Width - 1) / v.Width);
            int y = (int)(((long)(p.Y - v.Y) * 65536 + v.Height - 1) / v.Height);
            return Mouse(x, y, 0, Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK);
        }

        public void Button(MouseButton b, bool down)
        {
            Send(Mouse(0, 0, 0, ButtonFlag(b, down, Native.GetSystemMetrics(Native.SM_SWAPBUTTON) != 0)));
        }

        /// <summary>SendInput names physical buttons. With the buttons swapped in Windows, the right one does a normal click.</summary>
        public static uint ButtonFlag(MouseButton b, bool down, bool swapped)
        {
            if (b == MouseButton.Middle) return down ? Native.MOUSEEVENTF_MIDDLEDOWN : Native.MOUSEEVENTF_MIDDLEUP;
            if ((b == MouseButton.Left) != swapped) return down ? Native.MOUSEEVENTF_LEFTDOWN : Native.MOUSEEVENTF_LEFTUP;
            return down ? Native.MOUSEEVENTF_RIGHTDOWN : Native.MOUSEEVENTF_RIGHTUP;
        }

        public void Wheel(int delta, bool horizontal)
        {
            if (_wheelReversed(horizontal)) delta = -delta;
            Send(Mouse(0, 0, unchecked((uint)delta), horizontal ? Native.MOUSEEVENTF_HWHEEL : Native.MOUSEEVENTF_WHEEL));
        }

        public void Key(ushort vk, bool down)
        {
            uint flags = (down ? 0 : Native.KEYEVENTF_KEYUP) | (KeyMap.IsExtended(vk) ? Native.KEYEVENTF_EXTENDEDKEY : 0);
            Send(Keyboard(vk, (ushort)Native.MapVirtualKey(vk, 0), flags));
        }

        /// <summary>One character, which may be two UTF-16 units. Independent of the keyboard layout.</summary>
        public void Characters(string s)
        {
            var list = new List<Native.INPUT>();
            foreach (char c in s) list.Add(Keyboard(0, c, Native.KEYEVENTF_UNICODE));
            foreach (char c in s) list.Add(Keyboard(0, c, Native.KEYEVENTF_UNICODE | Native.KEYEVENTF_KEYUP));
            Send(list.ToArray());
        }

        public PointI Pointer() { return PointerNow(); }

        private static PointI PointerNow()
        {
            Native.POINT p;
            Native.GetCursorPos(out p);
            return new PointI(p.X, p.Y);
        }

        public IntPtr Foreground() { return Native.GetForegroundWindow(); }

        /// <summary>
        /// Two events that change nothing, used to check that the input monitor is still listening: a move to
        /// where the pointer already is, and the release of a key that does not exist. Windows does not
        /// report a move by zero pixels, so that would not do.
        /// </summary>
        public static void SendProbe()
        {
            Send(MoveTo(PointerNow()), Keyboard(0xE8, 0, Native.KEYEVENTF_KEYUP));
        }

        public static void SendWheelProbe(bool horizontal)
        {
            Native.INPUT i = Mouse(0, 0, 120, horizontal ? Native.MOUSEEVENTF_HWHEEL : Native.MOUSEEVENTF_WHEEL);
            i.u.mi.dwExtraInfo = WheelProbeMark;
            Send(i);
        }

        private static Native.INPUT Mouse(int x, int y, uint data, uint flags)
        {
            var i = new Native.INPUT { type = Native.INPUT_MOUSE };
            i.u.mi = new Native.MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags, dwExtraInfo = Mark };
            return i;
        }

        private static Native.INPUT Keyboard(ushort vk, ushort scan, uint flags)
        {
            var i = new Native.INPUT { type = Native.INPUT_KEYBOARD };
            i.u.ki = new Native.KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = Mark };
            return i;
        }

        private static void Send(params Native.INPUT[] inputs)
        {
            if (Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Native.INPUT))) == inputs.Length) return;
            ProtectedGame game = ProtectedGame.Find();
            throw new AssistantException(game != null ? game.Problem : "Windows takes no mouse and keyboard input from other programs right now, so Glide can\u2019t do anything. A game with anti-cheat software or a security program can cause that. Close it, then try again.", "input_blocked");
        }
    }

    /// <summary>
    /// Turns one approved action into input events. Pause and Stop are checked before every event, and
    /// anything held down is let go whatever happens. There is only one pointer: if the user is moving the mouse, this
    /// waits until they are done and then does the step that needs it.
    /// </summary>
    public sealed class InputExecutor : IActionExecutor
    {
        private const ushort VkEnter = 0x0D, VkTab = 0x09, VkShift = 0x10, VkV = 0x56;
        /// <summary>The mouse is being moved right now, and it is free again. And after how long the user is told that Glide waits for it.</summary>
        private const int MovingMs = 150, FreeMs = 500, TellMs = 700;
        /// <summary>How far the pointer may be from where it was put, in pixels: right before a click, and while scrolling.</summary>
        private const int AtTargetPx = 3, HeldPx = 24;
        private readonly IInputDevice _d;
        private readonly Func<bool> _supervised;
        private readonly Stack<ushort> _held = new Stack<ushort>();

        /// <param name="supervised">Says whether the user's own mouse and keyboard are being watched. Without that nothing runs.</param>
        public InputExecutor(IInputDevice device, Func<bool> supervised) { _d = device; _supervised = supervised; }

        /// <summary>For how many milliseconds the user has not moved the mouse.</summary>
        public Func<int> MouseStillFor = delegate { return int.MaxValue; };
        /// <summary>Called with true if a step has to wait for the mouse for longer than a moment, and with false once it goes on.</summary>
        public Action<bool> Waiting = delegate { };
        /// <summary>For long texts. Without it, every text is typed letter by letter.</summary>
        public IPasteboard Pasteboard;
        /// <summary>Windows that did not fetch a text. There it is typed the next time.</summary>
        private readonly HashSet<IntPtr> _pastesNothing = new HashSet<IntPtr>();
        private const int TakenMs = 3000, ReadMs = 120, BackMs = 600;

        public void Execute(ComputerAction a, PointI at, PointI to, RunControl control, Action lastCheck)
        {
            control.Checkpoint();
            if (!_supervised()) throw new AssistantException("Windows no longer tells Glide what you do with the mouse and keyboard, so Esc could not have stopped it. The task has ended. Restart Glide and try again.", "not_watching");
            Native.timeBeginPeriod(1); // Otherwise Windows rounds every short wait up to about 15 ms.
            try
            {
                if (a.HasPoint) Reach(at, control, a.Kind == ActionKind.Move ? null : lastCheck);
                else lastCheck();
                if (!a.IsKeyboard) foreach (string k in a.Keys) Hold(k, control);
                switch (a.Kind)
                {
                    case ActionKind.Move: break;
                    case ActionKind.Click: Click(a.Button, 1, control); break;
                    case ActionKind.DoubleClick: Click(a.Button, 2, control); break;
                    case ActionKind.TripleClick: Click(a.Button, 3, control); break;
                    case ActionKind.Drag: Drag(at, to, control); break;
                    case ActionKind.Scroll: Scroll(a, at, control); break;
                    case ActionKind.KeyPress: Press(a, control); break;
                    case ActionKind.Type: Enter(a, control); break;
                }
            }
            finally
            {
                Native.timeEndPeriod(1);
                LetGo();
            }
        }

        private void LetGo() { while (_held.Count > 0) _d.Key(_held.Pop(), false); }

        /// <summary>Brings the pointer there, and makes sure that it still is there once the last check is over.</summary>
        private void Reach(PointI p, RunControl control, Action lastCheck)
        {
            int inVain = 0;
            while (true)
            {
                if (MouseStillFor() < MovingMs) WaitForMouse(control);
                if (MoveTo(p, control))
                {
                    if (lastCheck != null) lastCheck();
                    if (_d.Pointer().DistanceTo(p) <= AtTargetPx) return;
                }
                if (MouseStillFor() < 1000) WaitForMouse(control);
                // Nobody has touched the mouse, so something else is holding on to the pointer.
                else if (++inVain == 3) throw new ProtocolException("The pointer could not reach that spot, so nothing was clicked.");
            }
        }

        private void WaitForMouse(RunControl control)
        {
            var clock = Stopwatch.StartNew();
            bool told = false;
            try
            {
                while (MouseStillFor() < FreeMs)
                {
                    control.Sleep(30);
                    if (!told && clock.ElapsedMilliseconds > TellMs) Waiting(told = true);
                }
            }
            finally { if (told) Waiting(false); }
        }

        /// <summary>Moves in small steps, so the user can see where the pointer is going, then checks that it arrived. False if it did not.</summary>
        private bool MoveTo(PointI p, RunControl control)
        {
            PointI from = _d.Pointer();
            int steps = Math.Min(14, 1 + (int)(from.DistanceTo(p) / 60));
            for (int i = 1; i <= steps; i++)
            {
                control.Checkpoint();
                if (MouseStillFor() < MovingMs) return false; // Two hands on one mouse only get in each other's way.
                double t = (double)i / steps;
                _d.Move(i == steps ? p : new PointI(from.X + (int)((p.X - from.X) * t), from.Y + (int)((p.Y - from.Y) * t)));
                control.Sleep(8);
            }
            if (_d.Pointer().DistanceTo(p) > 2)
            {
                control.Checkpoint();
                _d.Move(p);
                control.Sleep(30);
                if (_d.Pointer().DistanceTo(p) > 2) return false;
            }
            control.Sleep(35); // Gives the app time to react to the pointer, so the last check sees what a click would hit.
            return true;
        }

        private void Click(MouseButton b, int times, RunControl control)
        {
            for (int i = 0; i < times; i++)
            {
                control.Checkpoint();
                _d.Button(b, true);
                // Not interruptible: a press must always be followed by its release.
                Thread.Sleep(25);
                _d.Button(b, false);
                if (i + 1 < times) control.Sleep(50);
            }
        }

        private void Drag(PointI from, PointI to, RunControl control)
        {
            control.Checkpoint();
            _d.Button(MouseButton.Left, true);
            bool arrived = false;
            try
            {
                control.Sleep(120);
                const int steps = 24;
                for (int i = 1; i <= steps; i++)
                {
                    control.Checkpoint();
                    _d.Move(new PointI(from.X + (to.X - from.X) * i / steps, from.Y + (to.Y - from.Y) * i / steps));
                    control.Sleep(12);
                }
                control.Sleep(120);
                // A bump against the mouse must not decide where it is dropped.
                for (int i = 0; _d.Pointer().DistanceTo(to) > AtTargetPx; i++)
                {
                    if (i == 8) throw new ProtocolException("The mouse was being moved during the drag, so it was let go where it began. Check the new picture.");
                    control.Checkpoint();
                    _d.Move(to);
                    control.Sleep(120);
                }
                arrived = true;
            }
            finally
            {
                // Interrupted halfway: drop it where it came from rather than wherever the pointer happens to be.
                if (!arrived) _d.Move(from);
                _d.Button(MouseButton.Left, false);
            }
        }

        private void Scroll(ComputerAction a, PointI at, RunControl control)
        {
            int clicks = Math.Max(Math.Abs(a.ScrollX), Math.Abs(a.ScrollY));
            for (int i = 0; i < clicks; i++)
            {
                control.Checkpoint();
                if (_d.Pointer().DistanceTo(at) > HeldPx) Reach(at, control, null); // What scrolls is whatever is under the pointer.
                if (a.ScrollY != 0) _d.Wheel(a.ScrollY > 0 ? -120 : 120, false);
                else _d.Wheel(a.ScrollX > 0 ? 120 : -120, true);
                control.Sleep(25);
            }
        }

        private void Press(ComputerAction a, RunControl control)
        {
            // Ctrl+V has to find what the user or Claude has copied, not the text that was pasted a moment ago.
            if (Pasteboard != null && a.Keys.Count > 1) Pasteboard.WaitUntilBack();
            string main = a.Keys.FirstOrDefault(k => !KeyMap.IsModifier(k));
            if (main == null)
            {
                foreach (string k in a.Keys) Hold(k, control); // For example the Windows key on its own.
                Thread.Sleep(30);
                return;
            }
            bool shift;
            ushort vk = KeyMap.ToVirtualKey(main, out shift);
            if (vk == 0)
            {
                if (a.Keys.Count > 1) throw new ProtocolException("The current keyboard layout has no key for \u201C" + main + "\u201D.");
                for (int i = 0; i < a.Repeat; i++) { control.Checkpoint(); _d.Characters(main); control.Sleep(20); }
                return;
            }
            foreach (string k in a.Keys) if (KeyMap.IsModifier(k)) Hold(k, control);
            if (shift && !a.Keys.Contains("SHIFT")) Hold("SHIFT", control);
            for (int i = 0; i < a.Repeat; i++) { Tap(vk, control); control.Sleep(20); }
        }

        private void Enter(ComputerAction a, RunControl control)
        {
            string text = a.Text.Replace("\r\n", "\n").Replace('\r', '\n'), body = text.TrimEnd('\n');
            IntPtr window = _d.Foreground();
            if (!a.Paste) TypeText(text, control, false);
            else if (Pasteboard == null || _pastesNothing.Contains(window) || !Pasteboard.Offer(body.Replace("\n", "\r\n"))) TypeText(text, control, true);
            else
            {
                Paste(window, control);
                // Line breaks at the end are meant as Enter.
                for (int i = body.Length; i < text.Length; i++) Tap(VkEnter, control);
            }
        }

        /// <summary>Presses Ctrl+V and waits until the app has fetched the text.</summary>
        private void Paste(IntPtr window, RunControl control)
        {
            bool taken = false, before = Pasteboard.IsTaken, pressed = false;
            try
            {
                control.Checkpoint();
                if (_d.Foreground() != window) throw new ProtocolException("Another window came to the front, so nothing was typed.");
                bool ignored;
                ushort v = KeyMap.ToVirtualKey("v", out ignored);
                Hold("CTRL", control);
                pressed = true;
                Tap(v == 0 ? VkV : v, control);
                LetGo();
                // Some other program looks at everything on the clipboard, so nobody can tell when the app has done so.
                if (before) { control.Sleep(500); taken = true; }
                var clock = Stopwatch.StartNew();
                while (!taken && clock.ElapsedMilliseconds < TakenMs) { control.Sleep(10); taken = Pasteboard.IsTaken; }
                if (taken) control.Sleep(ReadMs);
            }
            finally { Pasteboard.PutBack(taken ? BackMs : pressed ? 1500 : 0); }
            if (taken) return;
            _pastesNothing.Add(window);
            throw new ProtocolException("The app did not take the text. Probably no text box is selected. Click the box first.");
        }

        /// <param name="soft">Line breaks inside the text must not send it, as Enter does in a chat.</param>
        private void TypeText(string text, RunControl control, bool soft)
        {
            IntPtr window = _d.Foreground();
            int end = text.TrimEnd('\n').Length;
            for (int i = 0; i < text.Length; i++)
            {
                control.Checkpoint();
                if (_d.Foreground() != window)
                    throw new ProtocolException("Another window came to the front while typing. Only the first " + i + " of " + text.Length + " characters were typed.");
                char c = text[i];
                if (c == '\n' && soft && i < end) { Hold("SHIFT", control); Tap(VkEnter, control); LetGo(); }
                else if (c == '\n') Tap(VkEnter, control);
                else if (c == '\t') Tap(VkTab, control);
                else if (char.IsHighSurrogate(c) && i + 1 < text.Length) { _d.Characters(text.Substring(i, 2)); i++; }
                else _d.Characters(c.ToString());
                if (i % 2 == 1) control.Sleep(6); // Roughly 300 characters a second. Some apps lose characters if they come any faster.
            }
        }

        private void Tap(ushort vk, RunControl control)
        {
            control.Checkpoint();
            _d.Key(vk, true);
            Thread.Sleep(12);
            _d.Key(vk, false);
        }

        private void Hold(string key, RunControl control)
        {
            control.Checkpoint();
            bool ignored;
            ushort vk = KeyMap.ToVirtualKey(key, out ignored);
            _d.Key(vk, true);
            _held.Push(vk);
            Thread.Sleep(12);
        }
    }
}
