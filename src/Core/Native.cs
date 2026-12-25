using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Glide.Core
{
    /// <summary>All Win32 declarations live here so the rest of the code stays readable.</summary>
    public static class Native
    {
        // ----- input -----
        public const uint INPUT_MOUSE = 0;
        public const uint INPUT_KEYBOARD = 1;
        public const uint MOUSEEVENTF_MOVE = 0x0001;
        public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        public const uint MOUSEEVENTF_LEFTUP = 0x0004;
        public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        public const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        public const uint MOUSEEVENTF_XDOWN = 0x0080;
        public const uint MOUSEEVENTF_XUP = 0x0100;
        public const uint MOUSEEVENTF_WHEEL = 0x0800;
        public const uint MOUSEEVENTF_HWHEEL = 0x1000;
        public const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
        public const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_UNICODE = 0x0004;

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT { public uint type; public InputUnion u; }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [DllImport("user32.dll")]
        public static extern uint MapVirtualKey(uint code, uint mapType);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern short VkKeyScanEx(char ch, IntPtr layout);
        [DllImport("user32.dll")]
        public static extern IntPtr GetKeyboardLayout(uint threadId);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetCursorPos(out POINT p);
        /// <summary>Where the mouse pointer is.</summary>
        public static PointI Pointer()
        {
            POINT p;
            GetCursorPos(out p);
            return new PointI(p.X, p.Y);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CURSORINFO { public int Size, Flags; public IntPtr Cursor; public POINT At; }
        [DllImport("user32.dll")]
        private static extern bool GetCursorInfo(ref CURSORINFO info);
        [DllImport("user32.dll")]
        private static extern IntPtr LoadCursor(IntPtr module, IntPtr name);
        private static readonly IntPtr Hourglass = LoadCursor(IntPtr.Zero, new IntPtr(32514)), ArrowAndHourglass = LoadCursor(IntPtr.Zero, new IntPtr(32650));

        /// <summary>True while the pointer shows that a program is busy or starting.</summary>
        public static bool PointerIsBusy()
        {
            var i = new CURSORINFO { Size = Marshal.SizeOf(typeof(CURSORINFO)) };
            return GetCursorInfo(ref i) && i.Cursor != IntPtr.Zero && (i.Cursor == Hourglass || i.Cursor == ArrowAndHourglass);
        }

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int index);
        public const int SM_SWAPBUTTON = 23, SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

        // ----- hooks -----
        public const int WH_KEYBOARD_LL = 13;
        public const int WH_MOUSE_LL = 14;
        public const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
        public const int WM_MOUSEMOVE = 0x0200, WM_MOUSEWHEEL = 0x020A;
        public const int WM_QUIT = 0x0012;

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT { public uint vkCode; public uint scanCode; public uint flags; public uint time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData; public uint flags; public uint time; public IntPtr dwExtraInfo; }

        public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();
        [StructLayout(LayoutKind.Sequential)]
        public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public POINT pt; }
        [DllImport("user32.dll")]
        public static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);

        // ----- windows -----
        public const uint GA_ROOT = 2;
        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();
        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int state);
        /// <summary>True while a film, a game or a presentation fills the whole screen.</summary>
        public static bool IsFullScreen() { int state; return SHQueryUserNotificationState(out state) == 0 && state >= 2 && state <= 4; }
        [DllImport("user32.dll", EntryPoint = "SetPropW", CharSet = CharSet.Unicode)]
        private static extern bool SetProp(IntPtr hwnd, string name, IntPtr value);
        /// <summary>A see-through window as large as the screen is no film and no game. Windows would take it for one, and Glide would make way for itself.</summary>
        public static void NeverFullScreen(IntPtr hwnd) { SetProp(hwnd, "NonRudeHWND", new IntPtr(1)); }
        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hwnd, int cmd);
        public const int SW_SHOWNOACTIVATE = 4, SW_RESTORE = 9;
        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        public static extern int DwmGetWindowAttributeInt(IntPtr hwnd, int attr, out int value, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>The thin line that Windows draws around a window, and its menus. Older versions of Windows leave them as they are.</summary>
        public static void DressFrame(IntPtr window, bool dark)
        {
            int night = dark ? 1 : 0, line = dark ? 0x5A4431 : 0xE0AE7E; // Blue, green, red.
            DwmSetWindowAttribute(window, 20, ref night, 4);
            DwmSetWindowAttribute(window, 34, ref line, 4);
        }
        public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        public const int DWMWA_CLOAKED = 14;
        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);

        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        public const uint GW_HWNDPREV = 3;

        /// <summary>Puts a window in front of all others, also of those that always stay on top, without giving it the keyboard.</summary>
        public static void ToFront(IntPtr hwnd) { SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); }

        /// <summary>True if the first window lies in front of the second.</summary>
        public static bool IsAbove(IntPtr first, IntPtr second)
        {
            IntPtr h = GetWindow(second, GW_HWNDPREV);
            // The order can change while this looks. That must not keep it going for ever.
            for (int i = 0; h != IntPtr.Zero && i < 1000; i++, h = GetWindow(h, GW_HWNDPREV)) if (h == first) return true;
            return false;
        }

        public const uint WDA_NONE = 0, WDA_EXCLUDEFROMCAPTURE = 0x11;
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

        // ----- capture -----
        [DllImport("user32.dll")]
        public static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
        public const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;
        [DllImport("winmm.dll")]
        public static extern uint timeBeginPeriod(uint milliseconds);
        [DllImport("winmm.dll")]
        public static extern uint timeEndPeriod(uint milliseconds);
        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
        [DllImport("gdi32.dll")]
        public static extern int SetStretchBltMode(IntPtr dc, int mode);

        public delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, ref RECT bounds, IntPtr data);
        [DllImport("user32.dll")]
        public static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

        // ----- desktop / process -----
        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll")]
        public static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetUserObjectInformation(IntPtr obj, int index, StringBuilder info, int length, out int needed);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr h);

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int what, IntPtr to, int size, out int needed);
        private static readonly object ProgramGate = new object();
        private static IntPtr _programs;
        private static int _programSize;

        /// <summary>
        /// The number and the file name of every program that is running. .NET asks Windows for the same list, but then
        /// describes each of their threads as well, which takes more than a megabyte each time.
        /// </summary>
        public static List<KeyValuePair<int, string>> Programs()
        {
            const int processes = 5, tooSmall = unchecked((int)0xC0000004);
            var all = new List<KeyValuePair<int, string>>(400);
            lock (ProgramGate)
            {
                int needed = 1 << 20, status;
                do
                {
                    if (needed > _programSize)
                    {
                        Marshal.FreeHGlobal(_programs);
                        _programs = IntPtr.Zero;
                        _programs = Marshal.AllocHGlobal(_programSize = needed + (needed >> 2));
                    }
                    status = NtQuerySystemInformation(processes, _programs, _programSize, out needed);
                }
                while (status == tooSmall);
                if (status < 0) return all;
                for (IntPtr at = _programs; ; )
                {
                    IntPtr name = Marshal.ReadIntPtr(at, 0x40);
                    if (name != IntPtr.Zero) all.Add(new KeyValuePair<int, string>((int)Marshal.ReadIntPtr(at, 0x50), Marshal.PtrToStringUni(name, Marshal.ReadInt16(at, 0x38) / 2)));
                    int next = Marshal.ReadInt32(at);
                    if (next == 0) return all;
                    at += next;
                }
            }
        }        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool GetTokenInformation(IntPtr token, int cls, out int info, int length, out int needed);
        public const int TokenElevation = 20;

        // ----- processes that end together, and who is at the other end of a pipe -----
        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct IO_COUNTERS { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION Basic;
            public IO_COUNTERS Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }
        public const int JobObjectExtendedLimitInformation = 9;
        public const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateJobObject(IntPtr security, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetInformationJobObject(IntPtr job, int cls, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int length);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool inside);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool TerminateJobObject(IntPtr job, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);

        // ----- helpers -----
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, uint flags);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int kind, out uint x, out uint y);

        /// <summary>Physical pixels per 1/96 inch on this monitor, such as 1.5 at 150 %.</summary>
        public static double ScaleAt(RectI monitor)
        {
            uint x, y;
            IntPtr m = MonitorFromPoint(new POINT { X = monitor.X + monitor.Width / 2, Y = monitor.Y + monitor.Height / 2 }, 2);
            return GetDpiForMonitor(m, 0, out x, out y) == 0 && x > 0 ? x / 96.0 : 1;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO { public int Size; public RECT Whole, Work; public uint Flags; }
        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        /// <summary>The part of a monitor that the taskbar leaves free.</summary>
        public static RectI WorkArea(RectI monitor)
        {
            var i = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
            IntPtr m = MonitorFromPoint(new POINT { X = monitor.X + monitor.Width / 2, Y = monitor.Y + monitor.Height / 2 }, 2);
            return GetMonitorInfo(m, ref i) ? new RectI(i.Work.Left, i.Work.Top, i.Work.Right - i.Work.Left, i.Work.Bottom - i.Work.Top) : monitor;
        }

        /// <summary>True if another program shows something of its own on top of everything there, such as the button of a dictation app.</summary>
        public static bool HasOverlay(RectI place)
        {
            bool found = false;
            uint own = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            EnumWindows((h, l) =>
            {
                if ((GetWindowLong(h, GWL_EXSTYLE) & 8) == 0 || !IsWindowVisible(h)) return true;
                uint pid;
                int cloaked;
                GetWindowThreadProcessId(h, out pid);
                if (pid == own || WindowClass(h).StartsWith("Shell_") || DwmGetWindowAttributeInt(h, DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return true;
                RECT r;
                GetWindowRect(h, out r);
                found = new RectI(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top).Intersect(place).Width > 0;
                return !found;
            }, IntPtr.Zero);
            return found;
        }

        public static string WindowText(IntPtr hwnd)
        {
            var sb = new StringBuilder(512);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string WindowClass(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static RectI VirtualScreen()
        {
            return new RectI(GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
                GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));
        }

        /// <summary>Visible bounds of a window, without the invisible resize border Windows adds.</summary>
        public static RectI WindowBounds(IntPtr hwnd)
        {
            RECT r;
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf(typeof(RECT))) != 0)
                GetWindowRect(hwnd, out r);
            return new RectI(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }

        /// <summary>
        /// True when the normal desktop is receiving input. False on the lock screen and on the
        /// secure desktop used by administrator (UAC) prompts, where nothing should be attempted.
        /// </summary>
        public static bool IsNormalDesktopActive()
        {
            IntPtr desk = OpenInputDesktop(0, false, 0x0001);
            if (desk == IntPtr.Zero) return false;
            try
            {
                int needed;
                var name = new StringBuilder(256);
                if (!GetUserObjectInformation(desk, 2, name, name.Capacity * 2, out needed)) return false;
                return string.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseDesktop(desk); }
        }

        /// <summary>
        /// True if the process runs as administrator. Windows silently drops input sent from a normal
        /// process to an elevated one, so the assistant has to know rather than click into nothing.
        /// </summary>
        public static bool IsProcessElevated(uint pid)
        {
            IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process == IntPtr.Zero) return true;
            try
            {
                IntPtr token;
                if (!OpenProcessToken(process, 0x0008, out token)) return true;
                try
                {
                    int elevated, needed;
                    if (!GetTokenInformation(token, TokenElevation, out elevated, 4, out needed)) return true;
                    return elevated != 0;
                }
                finally { CloseHandle(token); }
            }
            finally { CloseHandle(process); }
        }
    }
}
