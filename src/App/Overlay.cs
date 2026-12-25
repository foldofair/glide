using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Glide.Core;

namespace Glide.App
{
    /// <summary>Loads the XAML files, which are built into the program as resources.</summary>
    public static class Ui
    {
        public static T Load<T>(string name) where T : class
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)) return (T)XamlReader.Load(s);
        }

        public static T Get<T>(FrameworkElement root, string name) where T : class
        {
            var found = root.FindName(name) as T;
            if (found == null) throw new InvalidOperationException("Missing UI element " + name);
            return found;
        }

        public static void Show(UIElement e, bool visible) { e.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; }
        public static Brush Brush(string key) { return (Brush)Application.Current.Resources[key]; }

        public static string StateName(AgentState s)
        {
            switch (s)
            {
                case AgentState.Looking: return "Looking at the screen";
                case AgentState.Thinking: return "Thinking";
                case AgentState.NeedsApproval: return "Your approval is needed";
                case AgentState.Acting: return "Working";
                case AgentState.Waiting: return "Waiting for you";
                case AgentState.Checking: return "Done, checking";
                default: return s.ToString();
            }
        }


    }

    /// <summary>
    /// Glide on the screen. At home, at an edge, it rests as a small dot, listens, asks and tells. While it works, a part of it
    /// goes along with the pointer and says what it is doing. This is the window that people click on and that programs for
    /// the blind read. It is not to be seen itself: the <see cref="Stage"/> paints both bodies, with a picture of the words on
    /// them. Clicking never takes the keyboard away from the app Claude is working in, and no picture for Claude shows any of it.
    /// </summary>
    public sealed class ControlBar
    {
        /// <summary>A small dot of paint, a row of signs, or something to read.</summary>
        private enum Form { Rest, Signs, Tell }

        private const double Widest = 430, SignsWidth = 116, SignsHeight = 44, Off = 8, Side = 12, Lift = 56, Dot = 10, Gap = 5;

        public readonly Window Window;
        public readonly Button Speak, Pause, Resume, Stop, Close, OpenGlide, Go, Again, Edit, Approve, Decline, Message;
        private readonly Button[] _all;
        private readonly TextBlock _status, _preview, _hint, _reason, _full, _says, _noteText;
        private readonly ScrollViewer _scroll;
        private readonly Border _frame, _fullBox, _mic, _level, _note;
        private readonly FrameworkElement _veil, _body, _words, _foot;
        private readonly StackPanel _inner, _approval, _check;
        private readonly DispatcherTimer _overTime;
        private readonly TargetRing _ring = new TargetRing();
        private Stage _stage;
        private IntPtr _handle;

        // What it shows.
        private Form _form;
        private Tint _tint;
        private string _key = "", _work;
        private bool _held, _workHeld, _on, _over, _overSoon, _shown, _broken, _watching;
        private int _watchUntil;
        private bool _called;
        private double _w = SignsWidth, _h = SignsHeight;
        private Picture _picture, _workPicture;

        // Where it is, in units of 1/96 inch from the upper left corner of the monitor.
        private double _scale = 1, _wide = 1280, _top, _bottom = 672, _drop, _lift;
        private Rect _at;
        private PointI[] _avoid = new PointI[0];
        private RectI[] _keepOff = new RectI[0];

        /// <summary>What the two bodies look like right now. The second one is null unless Glide is working.</summary>
        public Pose Home { get; private set; }
        public Pose Worker { get; private set; }

        public ControlBar()
        {
            Window = Ui.Load<Window>("ControlBar.xaml");
            Speak = Ui.Get<Button>(Window, "SpeakButton");
            Pause = Ui.Get<Button>(Window, "PauseButton");
            Resume = Ui.Get<Button>(Window, "ResumeButton");
            Stop = Ui.Get<Button>(Window, "StopButton");
            Close = Ui.Get<Button>(Window, "CloseButton");
            OpenGlide = Ui.Get<Button>(Window, "OpenButton");
            Go = Ui.Get<Button>(Window, "GoButton");
            Again = Ui.Get<Button>(Window, "AgainButton");
            Edit = Ui.Get<Button>(Window, "EditButton");
            Message = Ui.Get<Button>(Window, "MessageButton");
            _all = new[] { Speak, Pause, Resume, Stop, Close, OpenGlide, Go, Again, Edit, Message };
            Approve = Ui.Get<Button>(Window, "ApproveButton");
            Decline = Ui.Get<Button>(Window, "DeclineButton");
            _status = Ui.Get<TextBlock>(Window, "StatusText");
            _preview = Ui.Get<TextBlock>(Window, "PreviewText");
            _scroll = Ui.Get<ScrollViewer>(Window, "TextScroll");
            _hint = Ui.Get<TextBlock>(Window, "HintText");
            _reason = Ui.Get<TextBlock>(Window, "ApprovalReason");
            _full = Ui.Get<TextBlock>(Window, "FullText");
            _says = Ui.Get<TextBlock>(Window, "ClaudeSays");
            _frame = Ui.Get<Border>(Window, "Frame");
            _veil = Ui.Get<FrameworkElement>(Window, "Veil");
            _body = Ui.Get<FrameworkElement>(Window, "Body");
            _inner = Ui.Get<StackPanel>(Window, "Inner");
            _words = Ui.Get<FrameworkElement>(Window, "Words");
            _foot = Ui.Get<FrameworkElement>(Window, "Foot");
            _fullBox = Ui.Get<Border>(Window, "FullTextBox");
            _mic = Ui.Get<Border>(Window, "Mic");
            _level = Ui.Get<Border>(Window, "Level");
            _approval = Ui.Get<StackPanel>(Window, "Approval");
            _check = Ui.Get<StackPanel>(Window, "CheckRow");

            _noteText = new TextBlock { FontSize = 15, LineHeight = 21, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 340 };
            _note = new Border { Padding = new Thickness(20, 10, 20, 11), Child = _noteText, UseLayoutRounding = true };
            System.Windows.Documents.TextElement.SetFontFamily(_note, Window.FontFamily);
            TextOptions.SetTextRenderingMode(_note, TextRenderingMode.Grayscale);

            Window.SourceInitialized += delegate
            {
                _handle = new WindowInteropHelper(Window).Handle;
                Native.SetWindowLong(_handle, Native.GWL_EXSTYLE, Native.GetWindowLong(_handle, Native.GWL_EXSTYLE) | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
                if (!Stage.InPictures) Native.SetWindowDisplayAffinity(_handle, Native.WDA_EXCLUDEFROMCAPTURE);
                HwndSource.FromHwnd(_handle).AddHook(NoActivate);
            };
            Window.Closed += delegate { SystemParameters.StaticPropertyChanged -= OnSystem; if (_stage != null) _stage.Dispose(); _ring.Close(); };
            SystemParameters.StaticPropertyChanged += OnSystem;
            _overTime = new DispatcherTimer(DispatcherPriority.Input, Window.Dispatcher);
            _overTime.Tick += delegate { _overTime.Stop(); if (_over == _overSoon) return; _over = _overSoon; if (_form != Form.Rest) return; Arrange(); Send(); if (_over) { _called = true; GetUp(); } };
            Window.MouseEnter += delegate { Over(true); };
            Window.MouseLeave += delegate { Over(false); };
            // The buttons change softly when they are touched, and so has the picture of them.
            Window.PreviewMouseMove += delegate { Watch(260); };
            Window.PreviewMouseDown += delegate { Watch(260); };
            Window.PreviewMouseUp += delegate { Watch(260); };
            _scroll.ScrollChanged += delegate { if (_shown) Watch(60); };
            Dress();
        }

        private static IntPtr NoActivate(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            const int wmMouseActivate = 0x21, maNoActivate = 3;
            if (msg != wmMouseActivate) return IntPtr.Zero;
            handled = true;
            return new IntPtr(maNoActivate);
        }

        public IntPtr Handle { get { return _handle; } }
        /// <summary>Whatever else Glide shows on top of the screen belongs below this window.</summary>
        private IntPtr Lowest { get { return _stage != null && !Plain && _stage.Handle != IntPtr.Zero ? _stage.Handle : _handle; } }
        /// <summary>Where the bar is, and where Claude works if it may use the whole screen.</summary>
        public RectI Monitor { get; private set; }

        /// <summary>Without paint, as a plain window: for high contrast, or if nothing can be painted here.</summary>
        private bool Plain { get { return _broken || SystemParameters.HighContrast; } }

        private void OnSystem(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "HighContrast" && e.PropertyName != "ClientAreaAnimation") return;
            Window.Dispatcher.BeginInvoke(new Action(() => { if (_stage != null) _stage.Calm = !SystemParameters.ClientAreaAnimation; Dress(); if (_shown) { Arrange(); Send(); } }));
        }

        public void Open(RectI monitor)
        {
            if (_stage == null)
            {
                _stage = new Stage(() => Window.Dispatcher.BeginInvoke(new Action(() => { _broken = true; Dress(); if (_shown) { Arrange(); Send(); } })));
                _stage.Calm = !SystemParameters.ClientAreaAnimation;
            }
            Settle(monitor, Native.WorkArea(monitor), Native.ScaleAt(monitor));
            MakeRoom();
            new WindowInteropHelper(Window).EnsureHandle();
            _shown = true;
            _avoid = new PointI[0];
            Arrange();
            if (!Plain) _stage.Open(monitor, RestAt(0));
            Send();
            Window.Show();
        }

        /// <summary>Other programs may have something of their own on top of everything, right there.</summary>
        private void MakeRoom()
        {
            _drop = Native.HasOverlay(Pixels(new Rect(Middle(0) - 66, _top, 132, Lift))) ? Lift : 0;
            _lift = Native.HasOverlay(Pixels(new Rect(Middle(0) - 66, _bottom - Lift, 132, Lift))) ? Lift : 0;
        }

        /// <summary>Which part of the desktop it belongs to. No window is needed for that.</summary>
        /// <param name="work">What the taskbar leaves free.</param>
        public void Settle(RectI monitor, RectI work, double scale)
        {
            Monitor = monitor;
            _scale = scale;
            _wide = monitor.Width / scale;
            _top = (work.Y - monitor.Y) / scale;
            _bottom = (work.Bottom - monitor.Y) / scale;
        }

        public void Hide()
        {
            if (!_shown) return;
            _shown = false;
            Aim(null, null);
            if (_stage != null) _stage.Hide();
            Window.Hide();
        }

        // ----- what it shows -----

        /// <param name="heading">The status is worth a line of its own. Otherwise only programs for the blind read it.</param>
        private void Show(Form form, Tint tint, string status, bool heading, string text, params Button[] buttons)
        {
            // Without paint there is no second body, so everything is said here.
            if (Plain) { form = Form.Tell; heading = true; }
            text = text ?? "";
            if (form != Form.Rest && (!_shown || _form == Form.Rest && !_over)) _called = true;
            _form = form;
            _tint = tint;
            _held = false;
            _key = form == Form.Tell ? status + "\n" + text : "signs";

            bool news = _status.Text != status || form == Form.Tell && _preview.Text != text;
            _status.Text = status;
            if (_preview.Text != text) { _preview.Text = text; _scroll.ScrollToHome(); }
            Hush(_words, form != Form.Tell, new Thickness(24, 14, 24, buttons.Contains(Go) ? 6 : 2));
            Hush(_status, !heading, new Thickness());
            Ui.Show(_scroll, text.Length > 0);
            if (!heading && text.Length <= 90) Style(_preview, 17, 24, FontWeights.SemiBold);
            else Style(_preview, 15, 21, FontWeights.Normal);
            _hint.Text = "";
            Close.Content = "Close";
            Close.ToolTip = buttons.Contains(Go) ? "Close (Esc)" : "Close";
            foreach (Button b in _all) Ui.Show(b, buttons.Contains(b));
            Grid.SetColumn(Close, buttons.Contains(Speak) ? 2 : 1); // In the middle if it is the only one.
            Ui.Show(_check, buttons.Contains(Go));
            Ui.Show(_approval, false);
            Dress();
            if (news) Announce();
        }

        private static void Style(TextBlock t, double size, double line, FontWeight weight)
        {
            t.FontSize = size; t.LineHeight = line; t.FontWeight = weight;
            t.FontFamily = new FontFamily(size > 20 ? "Segoe UI Variable Display, Segoe UI" : "Segoe UI Variable Text, Segoe UI");
        }

        /// <summary>Still there for programs that read the screen aloud, but not to be seen.</summary>
        private static void Hush(FrameworkElement e, bool hushed, Thickness margin) { e.MaxHeight = e.MaxWidth = hushed ? 0 : double.PositiveInfinity; e.Opacity = hushed ? 0 : 1; e.Margin = hushed ? new Thickness() : margin; }

        private void Announce()
        {
            AutomationPeer peer = UIElementAutomationPeer.FromElement(_status);
            if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        /// <summary>The colours that belong to what it says.</summary>
        private void Dress()
        {
            bool plain = Plain, system = SystemParameters.HighContrast;
            int fill = _tint == Tint.Peach ? 0xFFC6A9 : _tint == Tint.Plum ? 0x7D3056 : 0xA1C8FA, ink = _tint == Tint.Peach ? 0x3E1D14 : _tint == Tint.Plum ? 0xFEF4F8 : 0x0F284D, quiet = _tint == Tint.Peach ? 0x723E2E : _tint == Tint.Plum ? 0xF5D8E4 : 0x314D72;
            Window.Resources["BodyFill"] = system ? SystemColors.WindowBrush : Solid(fill);
            Window.Resources["BodyInk"] = system ? SystemColors.WindowTextBrush : Solid(ink);
            Window.Resources["BodyQuiet"] = system ? SystemColors.WindowTextBrush : Solid(quiet);
            _noteText.Foreground = Solid(0x0F284D);
            _veil.Opacity = plain ? 1 : 0;
            // Almost nothing, but enough for Windows to see that there is something to click on.
            _frame.Background = plain ? (Brush)Window.Resources["BodyFill"] : new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            _frame.BorderBrush = system ? SystemColors.WindowTextBrush : null;
            _frame.BorderThickness = new Thickness(system ? 2 : 0);
            _frame.CornerRadius = new CornerRadius(plain ? 8 : 0);
        }

        private static SolidColorBrush Solid(int c) { var b = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)); b.Freeze(); return b; }

        private void Hint(string text) { _hint.Text = text ?? ""; }

        /// <param name="working">False if nothing goes along with the pointer any more.</param>
        private void Finish(bool working)
        {
            if (!working) _work = null;
            Ui.Show(_hint, _hint.Text.Length > 0);
            Ui.Show(_mic, _on && Plain);
            if (!_shown && Monitor.Width > 0 && _handle != IntPtr.Zero) { Open(Monitor); GetUp(); return; }
            Arrange();
            Send();
            GetUp();
            // Another window that always stays on top may have come in front of it.
            if (_shown) { if (!Plain) _stage.ToFront(); Native.ToFront(_handle); }
        }

        /// <summary>In front of everything: the paint, and above it the window that takes the clicks.</summary>
        /// <returns>The lower one of the two.</returns>
        public IntPtr ToFront()
        {
            IntPtr low = Lowest;
            if (low != IntPtr.Zero && low != _handle) Native.ToFront(low);
            if (_handle != IntPtr.Zero) Native.ToFront(_handle);
            return low;
        }

        /// <summary>The microphone stands up when the bar has been called.</summary>
        private void GetUp()
        {
            if (!_called || !_shown) return;
            _called = false;
            var little = Speak.Template.FindName("Little", Speak) as LittleMicrophone;
            if (little == null) return;
            little.StandUp();
            Watch(320);
        }

        /// <summary>What the part that goes along with the pointer says.</summary>
        private void Work(string words, bool held)
        {
            _workHeld = held;
            if (_work == words || Plain) { _work = words; return; }
            _work = words;
            _noteText.Text = words;
            Renew(_note);
            _note.Measure(new Size(Widest, double.PositiveInfinity));
            Size s = Whole(_note.DesiredSize.Width, _note.DesiredSize.Height);
            _note.Arrange(new Rect(s));
            _workPicture = Take(_note, s, null);
        }

        /// <summary>
        /// It listens. That can be seen from the microphone and from the edge, which follows the voice. What it understands
        /// is not written there: whoever speaks wants something done, not something to read. The window has the words.
        /// </summary>
        /// <param name="open">False for the moment until the microphone is open.</param>
        public void ShowListening(bool open, bool duringTask)
        {
            Show(Form.Signs, Tint.Blue, open ? "Listening" : "Opening the microphone", false, null, Speak, duringTask ? Pause : OpenGlide, duringTask ? Stop : Close);
            Pause.IsEnabled = !duringTask; // It waits already.
            Close.Content = "Stop listening";
            Close.ToolTip = "Stop listening";
            _workHeld = true;
            Finish(duringTask);
        }

        /// <summary>Words that are only used once the user has said that they are right.</summary>
        public void ShowCheck(string words, string why, bool duringTask)
        {
            Show(Form.Tell, Tint.Peach, "Is this right?", true, "\u201C" + words + "\u201D", Go, Again, Edit, Speak, duringTask ? Stop : Close);
            Style(_status, 17, 24, FontWeights.SemiBold);
            Hint(why);
            Finish(duringTask);
        }

        /// <summary>An instruction that begins by itself once the game is closed.</summary>
        public void ShowWaiting(string game)
        {
            Show(Form.Tell, Tint.Peach, "Close " + game + " first", true, null, Close);
            Style(_status, 17, 24, FontWeights.SemiBold);
            Hint("Its anti-cheat blocks the mouse and keyboard for every other program. This starts by itself as soon as the game is closed.");
            Close.Content = "Cancel"; // "Close" would sound as if it closed the game.
            Close.ToolTip = "Forget it";
            Finish(false);
        }

        /// <summary>Claude Code is starting, which takes a few seconds the first time.</summary>
        public void ShowStart()
        {
            Show(Form.Signs, Tint.Blue, "Starting Claude", false, null, Speak, Pause, Stop);
            Pause.IsEnabled = false; // It keeps its place, only paler, so the row does not get a hole.
            Work("Starting", false);
            Finish(true);
        }

        /// <param name="detail">For whoever has it read aloud, and for a pause.</param>
        /// <param name="work">What it says at the pointer.</param>
        /// <param name="needsUser">It cannot go on without the user.</param>
        public void ShowTask(AgentState s, string detail, string work = null, bool needsUser = false)
        {
            bool paused = s == AgentState.Paused, tells = paused || needsUser;
            Show(tells ? Form.Tell : Form.Signs, needsUser ? Tint.Peach : Tint.Blue, Ui.StateName(s), tells, detail,
                paused ? new[] { Speak, Resume, Stop, Message } : new[] { Speak, Pause, Stop });
            Style(_status, 17, 24, FontWeights.SemiBold);
            Pause.IsEnabled = s != AgentState.Checking;

            _held = paused && !needsUser;
            if (!tells) Work(work ?? "Looking", s == AgentState.Waiting);
            Finish(!tells);
        }

        /// <summary>The result. What comes next can be said right here.</summary>
        public void ShowAnswer(AgentState s, string text, string hint = null)
        {
            bool asks = s == AgentState.Finished && (text ?? "").TrimEnd().EndsWith("?");
            Show(Form.Tell, s == AgentState.Failed ? Tint.Plum : asks ? Tint.Peach : Tint.Blue, s == AgentState.Finished ? "Done" : Ui.StateName(s), false, text, Speak, Close, OpenGlide);
            Hint(hint);
            Finish(false);
        }

        /// <summary>Nothing is going on: a small dot that keeps still. It opens as soon as the pointer comes near.</summary>
        /// <param name="byName">The microphone is open, but only for Glide's name.</param>
        public void ShowRest(bool byName)
        {
            Show(Form.Rest, Tint.Blue, byName ? "Say \u201CGlide\u201D" : "Glide", false, null, Speak, Close, OpenGlide);
            Close.Content = "Hide";
            Close.ToolTip = byName ? "Hide and close the microphone" : "Hide until you call again";
            Finish(false);
        }

        public void ShowApproval(ApprovalRequest r)
        {
            Show(Form.Tell, Tint.Peach, Ui.StateName(AgentState.NeedsApproval), false, r.Title, Speak, Stop);
            Style(_preview, 17, 24, FontWeights.SemiBold);
            _reason.Text = r.Reason;
            _full.Text = r.FullText ?? "";
            Ui.Show(_fullBox, !string.IsNullOrEmpty(r.FullText));
            _says.Text = string.IsNullOrEmpty(r.ClaudeSays) ? "" : "Claude: " + r.ClaudeSays;
            Ui.Show(_says, _says.Text.Length > 0);
            Ui.Show(_approval, true);
            Finish(false);
        }

        /// <summary>The microphone is open.</summary>
        public bool HasOpenMicrophone { get { return _on; } }

        /// <summary>Shows whether the microphone is on, and how loud it is.</summary>
        public void SetMicrophone(bool on, float level)
        {
            // The ear hears loudness in steps, not in a straight line. Minus 50 decibels is a quiet room.
            double loud = !on || level <= 0 ? 0 : Math.Max(0, Math.Min(1, 1 + 20 * Math.Log10(level) / 50));
            if (_stage != null) _stage.SetLevel((float)loud);
            _level.Width = Math.Max(6, 160 * loud);
            if (_on == on) return;
            _on = on;
            Speak.Tag = on ? "on" : null;
            Ui.Show(_mic, on && Plain);
            Arrange();
            Send();
        }

        /// <summary>
        /// Marks what the next step is about: the control itself, or only the spot if nobody knows the control or it is too
        /// large to say anything. Nothing without a point and a box.
        /// </summary>
        public void Aim(PointI? point, RectI? box)
        {
            RectI? mark = null;
            if (box.HasValue && box.Value.Width <= 600 * _scale && box.Value.Height <= 300 * _scale && (point == null || box.Value.Contains(point.Value))) mark = box.Value.Intersect(Monitor);
            else if (point.HasValue) { int r = (int)(22 * _scale); mark = new RectI(point.Value.X - r, point.Value.Y - r, 2 * r, 2 * r); }
            if (_stage != null && !Plain) { _stage.Aim(mark); return; }
            if (mark.HasValue && _shown) _ring.ShowAt(mark.Value); else _ring.Hide();
        }

        // ----- the picture of it -----

        private void Over(bool over)
        {
            _overSoon = over;
            // A pointer that only passes by changes nothing. At rest it may well be on its way to something behind the bar.
            _overTime.Interval = TimeSpan.FromMilliseconds(!over ? 240 : _form == Form.Rest ? 200 : 80);
            _overTime.Stop();
            _overTime.Start();
            Watch(260);
        }

        private bool IsRest { get { return _form == Form.Rest && !_over; } }

        /// <summary>Lays out the words and the signs, and puts the window where they belong.</summary>
        private void Arrange()
        {
            _body.Width = _body.Height = double.NaN;
            _body.MinWidth = SignsWidth;
            Renew(_body);
            _body.Measure(new Size(Widest, double.PositiveInfinity));
            // Windows rounds what the words need, now and then downwards. A little more, so that no last word drops to a line
            // of its own. How many lines there are is only certain once the width is.
            _w = Whole(Math.Min(Widest, _body.DesiredSize.Width + (_form == Form.Tell ? 2 : 0)), 0).Width;
            _body.Width = _w;
            Renew(_body);
            _body.Measure(new Size(_w, double.PositiveInfinity));
            _body.Height = _h = Whole(0, _body.DesiredSize.Height).Height;
            var s = new Size(_w, _h);
            _body.Measure(s);
            _body.Arrange(new Rect(s));
            _body.UpdateLayout();
            Locate();
        }

        /// <summary>Has everything measured again now. Otherwise Windows does that later, and the size would be the one of the words before.</summary>
        private static void Renew(DependencyObject o)
        {
            var e = o as UIElement;
            if (e != null) { e.InvalidateMeasure(); e.InvalidateArrange(); }
            for (int i = VisualTreeHelper.GetChildrenCount(o) - 1; i >= 0; i--) Renew(VisualTreeHelper.GetChild(o, i));
        }

        /// <summary>Rounded up to whole pixels.</summary>
        private Size Whole(double w, double h) { return new Size(Math.Ceiling(w * _scale - .01) / _scale, Math.Ceiling(h * _scale - .01) / _scale); }

        private void Send()
        {
            bool rest = IsRest;
            if (!Plain && !rest) _picture = Take(_inner, new Size(_w, _h), _picture);
            Home = new Pose { At = rest ? RestAt(_spot) : _at, Tint = _tint, Dense = rest, Haze = !_held, Hangs = !_spots[_spot].Low, Listens = _on && !rest, Key = rest ? "rest" : _key, Words = rest ? null : _picture };
            Worker = _work == null || Plain ? null : new Pose { At = new Rect(0, 0, _workPicture.Width / _scale, _workPicture.Height / _scale), Follows = true, Haze = !_workHeld, Key = _work, Words = _workPicture };
            if (_shown && !Plain) _stage.Show(Home, Worker);
        }

        /// <summary>Takes the picture of the words again for a while.</summary>
        private void Watch(int ms)
        {
            _watchUntil = Environment.TickCount + ms;
            if (_watching || Plain) return;
            _watching = true;
            CompositionTarget.Rendering += OnFrame;
        }

        private void OnFrame(object sender, EventArgs e)
        {
            if (_shown && !IsRest && !Plain) { Picture before = _picture; _picture = Take(_inner, new Size(_w, _h), _picture); if (_picture != before) Send(); }
            if (Environment.TickCount - _watchUntil < 0) return;
            _watching = false;
            CompositionTarget.Rendering -= OnFrame;
        }

        private RenderTargetBitmap _paper;
        private byte[] _scratch = new byte[0];

        /// <returns>The last picture if nothing has changed.</returns>
        private Picture Take(FrameworkElement e, Size s, Picture last)
        {
            int w = Math.Max(1, (int)Math.Round(s.Width * _scale)), h = Math.Max(1, (int)Math.Round(s.Height * _scale)), size = w * h * 4;
            if (_paper == null || _paper.PixelWidth != w || _paper.PixelHeight != h || Math.Abs(_paper.DpiX - 96 * _scale) > .01) _paper = new RenderTargetBitmap(w, h, 96 * _scale, 96 * _scale, PixelFormats.Pbgra32);
            else _paper.Clear();
            _paper.Render(e);
            if (_scratch.Length < size) _scratch = new byte[size];
            _paper.CopyPixels(_scratch, w * 4, 0);
            if (last != null && last.Width == w && last.Height == h && memcmp(_scratch, last.Pixels, new IntPtr(size)) == 0) return last;
            var pixels = new byte[size];
            Buffer.BlockCopy(_scratch, 0, pixels, 0, size);
            return new Picture { Pixels = pixels, Width = w, Height = h };
        }

        [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int memcmp(byte[] a, byte[] b, IntPtr n);

        // ----- where it is -----

        /// <summary>How far along the edge, and which one: the lower or the upper.</summary>
        private struct Spot { public double Along; public bool Low; }

        /// <summary>Where it lives, and where it goes while it is in the way there: elsewhere at the same edge, or over to the other one.</summary>
        private Spot[] _spots = SpotsOf(Settings.Bottom);
        /// <summary>Which of them it is at.</summary>
        private int _spot;

        private static Spot[] SpotsOf(string place)
        {
            bool low = place != Settings.Top, right = place == Settings.Right;
            return new[] { new Spot { Along = right ? 1 : .5, Low = low }, new Spot { Along = right ? .5 : .78, Low = low }, new Spot { Along = .22, Low = low }, new Spot { Along = .5, Low = !low } };
        }

        /// <summary>Where the user wants to have it, see <see cref="Settings.Place"/>.</summary>
        public string Place { set { _spots = SpotsOf(value); if (_shown) MakeRoom(); Move(); } }

        /// <summary>Moves to a place that does not cover any of these spots. True if it had to move.</summary>
        public bool Avoid(PointI[] spots) { _avoid = spots; return Move(); }

        /// <summary>Does not cover these places if there is any other.</summary>
        public void KeepOff(RectI[] places) { _keepOff = places; Move(); }

        private bool Move()
        {
            Rect before = _at;
            Locate();
            if (!_shown || _at == before) return false;
            Send();
            return true;
        }

        /// <summary>The middle of the signs there.</summary>
        private double Middle(int spot) { return Math.Min(_wide * _spots[spot].Along, _wide - Side - SignsWidth / 2); }

        private Rect HomeAt(int spot, double w, double h)
        {
            return new Rect(Snap(Math.Max(Side, Math.Min(_wide - w - Side, Middle(spot) - w / 2))), Snap(_spots[spot].Low ? _bottom - Off - _lift - h : _top + Off + _drop), w, h);
        }

        /// <summary>The small dot lies right at the edge.</summary>
        private Rect RestAt(int spot)
        {
            return new Rect(Snap(Middle(spot) - Dot / 2), Snap(_spots[spot].Low ? _bottom - Gap - _lift - Dot : _top + Gap + _drop), Dot, Dot);
        }

        /// <summary>
        /// What reacts to the pointer. That is everything up to the edge, because a pointer that is pushed there must not lose
        /// it. At rest it is as small as can be, so that it is in nobody's way.
        /// </summary>
        private RectI Field(int spot)
        {
            bool low = _spots[spot].Low;
            Rect r = IsRest ? RestAt(spot) : HomeAt(spot, _w, _h);
            if (IsRest) r.Inflate(8, 5);
            if (!Plain && (low ? _lift : _drop) == 0) r = low ? new Rect(r.X, r.Y, r.Width, _bottom - r.Y) : new Rect(r.X, _top, r.Width, r.Bottom - _top);
            return Pixels(r);
        }

        private double Snap(double v) { return Math.Round(v * _scale) / _scale; }

        private RectI Pixels(Rect r) { return new RectI(Monitor.X + (int)Math.Round(r.X * _scale), Monitor.Y + (int)Math.Round(r.Y * _scale), (int)Math.Round(r.Width * _scale), (int)Math.Round(r.Height * _scale)); }

        private void Locate()
        {
            int clear = (int)(16 * _scale);
            // What Claude is about to click comes first, then what is written on the screen.
            _spot = Enumerable.Range(0, 4).Where(i => { RectI r = Field(i); return !_avoid.Any(a => new RectI(r.X - clear, r.Y - clear, r.Width + 2 * clear, r.Height + 2 * clear).Contains(a)); })
                .OrderBy(i => { RectI r = Field(i); return _keepOff.Count(k => k.Intersect(r).Width > 0); }).DefaultIfEmpty(0).First();
            _at = HomeAt(_spot, _w, _h);
            if (_handle == IntPtr.Zero || !_shown) return;
            _body.VerticalAlignment = Plain ? VerticalAlignment.Center : _spots[_spot].Low ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            RectI now = Field(_spot);
            Native.SetWindowPos(_handle, new IntPtr(-1), now.X, now.Y, now.Width, now.Height, Native.SWP_NOACTIVATE);
        }
    }

    /// <summary>A plain frame around what an action is about to use, for when nothing can be painted. Clicks pass straight through it.</summary>
    public sealed class TargetRing
    {
        private Window _window;
        private IntPtr _handle;

        private void Make()
        {
            _window = new Window
            {
                Title = "Glide target", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true,
                ShowInTaskbar = false, ShowActivated = false, Focusable = false, IsHitTestVisible = false, ResizeMode = ResizeMode.NoResize, Width = 56, Height = 56,
                Content = new Rectangle { Stroke = SystemParameters.HighContrast ? SystemColors.HighlightBrush : Ui.Brush("Accent"), StrokeThickness = 3, RadiusX = 9, RadiusY = 9 }
            };
            _window.SourceInitialized += delegate
            {
                _handle = new WindowInteropHelper(_window).Handle;
                Native.SetWindowLong(_handle, Native.GWL_EXSTYLE, Native.GetWindowLong(_handle, Native.GWL_EXSTYLE)
                    | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED);
                Native.SetWindowDisplayAffinity(_handle, Native.WDA_EXCLUDEFROMCAPTURE);
            };
        }

        public void ShowAt(RectI r)
        {
            if (_window == null) Make();
            new WindowInteropHelper(_window).EnsureHandle();
            _window.Show();
            const int around = 8;
            Native.SetWindowPos(_handle, new IntPtr(-1), r.X - around, r.Y - around, r.Width + 2 * around, r.Height + 2 * around, Native.SWP_NOACTIVATE);
        }

        public void Hide() { if (_window != null) _window.Hide(); }
        public void Close() { if (_window != null) _window.Close(); }
    }
}