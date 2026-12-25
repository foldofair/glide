using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Glide.App;
using Glide.Core;

namespace Glide.Tests
{
    /// <summary>
    /// Runs the real mouse, keyboard, screen capture and Windows accessibility against the practice window.
    /// Every task here is limited to that window, so a stray click elsewhere is refused. Nothing is sent anywhere.
    /// </summary>
    [Suite(Live = true)]
    public static class LiveTests
    {
        private static Process _sandbox;
        private static AppWindow _window;
        private static InputMonitor _monitor;

        private static void Prepare()
        {
            if (_monitor == null)
            {
                _monitor = new InputMonitor();
                Check.That(_monitor.Start(), "Windows allows the input monitor");
            }
            if (_sandbox != null) { _sandbox.Kill(); _sandbox.WaitForExit(); }
            _sandbox = Process.Start(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GlideSandbox.exe"), "--topmost");
            _window = null;
            for (int i = 0; i < 80 && _window == null; i++) { Thread.Sleep(100); _window = ScreenCapture.Windows(false).FirstOrDefault(w => w.ProcessId == (uint)_sandbox.Id); }
            Check.That(_window != null, "practice window opens");
            Thread.Sleep(400);
        }

        private static PointI Where(string id)
        {
            PointI? p = DemoModel.LocateInSandbox(_window.Handle, id);
            Check.That(p.HasValue, id + " is found");
            return p.Value;
        }

        private static AutomationElement Element(string id)
        {
            return AutomationElement.FromHandle(_window.Handle).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
        }

        private static string TextOf(string id) { return ((TextPattern)Element(id).GetCurrentPattern(TextPattern.Pattern)).DocumentRange.GetText(-1); }

        /// <summary>Input without the app's mark, as if it came from the user's own hand.</summary>
        private static void UserMovesMouse(int dx)
        {
            var i = new Native.INPUT { type = Native.INPUT_MOUSE };
            i.u.mi = new Native.MOUSEINPUT { dx = dx, dy = 0, dwFlags = Native.MOUSEEVENTF_MOVE };
            Native.SendInput(1, new[] { i }, Marshal.SizeOf(typeof(Native.INPUT)));
        }

        /// <summary>F15 is on no keyboard and means nothing to any app, but it is a key.</summary>
        private static void UserPressesAKey(ushort key = 0x7E)
        {
            var keys = new Native.INPUT[2];
            for (int n = 0; n < 2; n++)
            {
                keys[n].type = Native.INPUT_KEYBOARD;
                keys[n].u.ki = new Native.KEYBDINPUT { wVk = key, dwFlags = n == 0 ? 0 : Native.KEYEVENTF_KEYUP };
            }
            Native.SendInput(2, keys, Marshal.SizeOf(typeof(Native.INPUT)));
        }

        private static void UserPressesEsc() { UserPressesAKey(0x1B); }

        /// <summary>A desk whose screen, mouse, keyboard and accessibility are real, and whose approvals are scripted.</summary>
        private static AgentSession Session(IAssistantModel model, FakeDesk ui)
        {
            var policy = new SafetyPolicy(new PolicyOptions { Mode = ui.Mode, ScopeWindow = _window.Handle, ScopeProcessId = _window.ProcessId, ScopeProcessName = _window.ProcessName });
            var hands = new InputExecutor(new SendInputDevice(_monitor.WheelIsReversed), _monitor.IsListening) { MouseStillFor = () => _monitor.MouseStillFor, Waiting = busy => ui.Activity.Add(busy ? "waits for the mouse" : "goes on") };
            return new AgentSession(model, new ScreenCapture(ScreenCapture.Monitors()[0], _window, 1920, Live()), new TargetInspector(), hands,
                policy, ui, ui.Control, new SessionOptions(), new SafeLog(null));
        }

        private static LiveView _live;
        private static LiveView Live() { return _live ?? (_live = new LiveView(ScreenCapture.Monitors()[0])); }

        private static string At(string member, string id, string more = "")
        {
            var m = new ScreenCapture(ScreenCapture.Monitors()[0], _window, 1920).Capture().Mapper;
            return member + " {\"coordinate\":[" + m.ToImage(Where(id)) + "]" + more + "}";
        }

        public static void A_MonitorHearsItsOwnProbe()
        {
            Prepare();
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 5; i++) Check.That(_monitor.IsListening(), "probe " + i);
            Console.WriteLine("      five probes took " + clock.ElapsedMilliseconds + " ms");
        }

        public static void B_PointerLandsOnTheExactPixel()
        {
            Prepare();
            var device = new SendInputDevice(_monitor.WheelIsReversed);
            Console.WriteLine("      scrolling reversed in Windows: " + _monitor.WheelIsReversed(false) + ", sideways: " + _monitor.WheelIsReversed(true));
            RectI all = Native.VirtualScreen();
            Console.WriteLine("      screen " + all);
            for (int i = 0; i < 60; i++)
            {
                var p = new PointI(all.X + (i * 7919) % all.Width, all.Y + (i * 6271) % all.Height);
                device.Move(p);
                PointI now = device.Pointer();
                Check.That(p.DistanceTo(now) <= 1.5, "asked for " + p + " and got " + now);
            }
        }

        public static void C_ScreenshotLinesUpWithTheScreen()
        {
            Prepare();
            var screen = new ScreenCapture(ScreenCapture.Monitors()[0], _window, 1920);
            Screenshot shot = screen.Capture();
            Console.WriteLine("      " + shot.Mapper.Region + " as " + shot.Image.Width + "x" + shot.Image.Height + ", " + shot.Image.Bytes.Length / 1024 + " KB " + shot.Image.MediaType);
            var r = Element("Send").Current.BoundingRectangle;
            EncodedImage button = screen.CaptureRegion(new RectI((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height));
            Check.That(button.Width > r.Width, "a zoom is enlarged");
            // The white form next to the grey button proves that positions and picture agree.
            using (var b = new Bitmap(new MemoryStream(shot.Image.Bytes)))
            {
                PointI inside = shot.Mapper.ToImage(new PointI((int)r.X + 8, (int)(r.Y + r.Height / 2))), outside = shot.Mapper.ToImage(new PointI((int)r.X - 12, (int)(r.Y + r.Height / 2)));
                Check.Equal(Color.White.ToArgb(), b.GetPixel(outside.X, outside.Y).ToArgb(), "just left of the button");
                Check.That(b.GetPixel(inside.X, inside.Y).ToArgb() != Color.White.ToArgb(), "just inside the button");
            }
        }

        public static void D_KnowsWhatIsUnderThePointer()
        {
            Prepare();
            var look = new TargetInspector();
            TargetInfo t = look.AtPoint(Where("Send"));
            Check.Equal("glidesandbox/Button/Send message", t.ProcessName + "/" + t.ControlType + "/" + t.ElementName, "button");
            t = look.AtPoint(Where("Message"));
            Check.That(t.IsEditable && !t.IsPassword && !t.IsElevated && !t.IsOwnWindow, "text box: " + t.Describe());
            Check.That(look.AtPoint(Where("Secret")).IsPassword, "password box");
        }

        public static void E_CarriesOutAWholeTask()
        {
            Prepare();
            var ui = new FakeDesk();
            ui.TimesWatched = 0;
            const string text = "Hello, w\u00f6rld! 100% @home #1 {[]} \u20ac5 \ud83d\ude00\nSecond line";
            var m = new ScriptedModel().Act("screenshot")
                .Act(At("left_click", "Message"), "type " + Json.Write(Json.Obj("text", text)))
                .Act(At("scroll", "Items", ",\"scroll_direction\":\"down\",\"scroll_amount\":5"))
                .Act(At("left_click", "Option"))
                .Act(At("left_click", "Send"))
                .Say("ok");
            var run = Session(m, ui).RunAsync("x");
            Check.That(run.Wait(60000), "finishes");
            Check.Equal("Finished ok", run.Result.State + " " + run.Result.Message, string.Join(" / ", ui.Activity));
            Check.Equal(text, TextOf("Message").Replace("\r\n", "\n"), "typed text");
            Check.Equal(1, ui.Asked.Count, "asked only about Send, not about " + string.Join(", ", ui.Asked.Select(a => a.Title)));
            Check.Contains("Send message", ui.Asked[0].Title, "question");
            Check.Contains("Pretended to send", Element("Result").Current.Name, "Send was pressed after approval");
            Check.Equal(ToggleState.On, ((TogglePattern)Element("Option").GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState, "checkbox");
            int top = SendMessage(new IntPtr(Element("Items").Current.NativeWindowHandle), 0x18E, IntPtr.Zero, IntPtr.Zero).ToInt32(); // LB_GETTOPINDEX
            Check.That(top > 3, "list scrolled, first visible item is number " + top);
        }

        public static void F_DeclinedMeansNotPressed()
        {
            Prepare();
            var ui = new FakeDesk { Decide = r => ApprovalAnswer.Decline };
            var run = Session(new ScriptedModel().Act("screenshot").Act(At("left_click", "Delete")).Say("ok"), ui).RunAsync("x");
            Check.That(run.Wait(30000), "finishes");
            Check.Equal("Nothing pressed yet.", Element("Result").Current.Name, "button untouched");
        }

        public static void G_DragsASlider()
        {
            Prepare();
            var r = Element("Slider").Current.BoundingRectangle;
            var m = new ScreenCapture(ScreenCapture.Monitors()[0], _window, 1920).Capture().Mapper;
            PointI from = m.ToImage(new PointI((int)(r.X + 20), (int)(r.Y + r.Height * 0.32))), to = m.ToImage(new PointI((int)(r.X + r.Width * 0.75), (int)(r.Y + r.Height * 0.32)));
            var ui = new FakeDesk();
            var run = Session(new ScriptedModel().Act("screenshot").Act("left_click_drag {\"start_coordinate\":[" + from + "],\"coordinate\":[" + to + "]}").Say("ok"), ui).RunAsync("x");
            Check.That(run.Wait(30000), "finishes");
            Check.Equal(0, ui.Asked.Count, "moving a slider needs no question");
            Check.Contains("Slider at", Element("Result").Current.Name, "slider moved");
            Console.WriteLine("      " + Element("Result").Current.Name);
        }

        public static void H_StaysOutOfPasswordBoxesAndOtherApps()
        {
            Prepare();
            var ui = new FakeDesk();
            var run = Session(new ScriptedModel().Act("screenshot").Act(At("left_click", "Secret"), "type {\"text\":\"oops\"}").Say("ok"), ui).RunAsync("x");
            for (int i = 0; i < 300 && !ui.Control.IsPaused; i++) Thread.Sleep(20);
            Check.That(ui.Control.IsPaused, "hands over to the user");
            ui.Control.Resume();
            Check.That(run.Wait(20000), "finishes");
            Check.That(!ui.Done.Any(), "nothing typed");
            var policy = new SafetyPolicy(new PolicyOptions { ScopeWindow = _window.Handle, ScopeProcessId = _window.ProcessId, ScopeProcessName = _window.ProcessName });
            TargetInfo shell = TargetInspector.ForWindow(GetShellWindow());
            Check.Equal("out-of-scope", policy.Evaluate(ComputerAction.Parse("left_click", null), shell).Rule, "the desktop is outside the chosen window");
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
        private static int Letters(IntPtr textBox) { return SendMessage(textBox, 0x0E, IntPtr.Zero, IntPtr.Zero).ToInt32(); } // WM_GETTEXTLENGTH

        /// <summary>A key by the user holds the typing up, and the task goes on by itself once they are done.</summary>
        public static void I_AKeyInBetweenOnlyHoldsItUp()
        {
            Prepare();
            var ui = new FakeDesk();
            _monitor.Rules.TaskActive = true;
            long pausedAt = 0;
            var clock = Stopwatch.StartNew();
            _monitor.Rules.Takeover = hand => { pausedAt = clock.ElapsedMilliseconds; ui.Control.Pause(hand.ToString(), PauseKind.Hands); };
            IntPtr box = new IntPtr(Element("Message").Current.NativeWindowHandle);
            var m = new ScriptedModel().Act("screenshot").Act(At("left_click", "Message")).Act("type {\"text\":\"" + new string('a', 600) + "\"}").Act(At("left_click", "Option")).Say("ok");
            var run = Task.Run(() => Session(m, ui).RunAsync("x")); // On its own thread, as in the app.
            for (int i = 0; i < 1000 && Letters(box) < 20; i++) Thread.Sleep(10);
            Check.That(Letters(box) >= 20, "typing has begun");
            _monitor.WatchWhenQuietAsync(CancellationToken.None).Wait(5000);
            UserMovesMouse(200);
            Thread.Sleep(60);
            Check.That(pausedAt == 0 && !ui.Control.IsPaused, "moving the mouse does not disturb the typing");
            long pressedAt = clock.ElapsedMilliseconds;
            UserPressesAKey();
            for (int i = 0; i < 100 && pausedAt == 0; i++) Thread.Sleep(5);
            Check.That(ui.Control.IsPassing, "a key is noticed");
            Thread.Sleep(120);
            int length = Letters(box);
            Thread.Sleep(400);
            Check.Equal(length, Letters(box), "no more letters arrive");
            Check.That(length < 600, "stopped partway, at " + length);
            Console.WriteLine("      noticed after " + (pausedAt - pressedAt) + " ms, at " + length + " of 600 letters");
            Check.That(_monitor.WhenDoneAsync(false, CancellationToken.None).Wait(8000), "the user is done some time");
            Console.WriteLine("      goes on " + (clock.ElapsedMilliseconds - pressedAt) + " ms after the key");
            ui.Control.GoOn(ui.Control.Epoch);
            Check.That(run.Wait(10000), "ends");
            Check.Equal(AgentState.Finished, run.Result.State, "nobody had to press anything");
            Check.Contains("The user took control for a moment", string.Join("\n", m.Seen.SelectMany(s => s)), "Claude is told");
            Check.Equal(ToggleState.On, ((TogglePattern)Element("Option").GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState, "and the next step is done");
            _monitor.Rules.Takeover = delegate { };
            _monitor.StopWatching();
        }

        /// <summary>From real use: the second command came to a halt for good because of a hand on the mouse.</summary>
        public static void I_AStepWaitsForTheMouseAndIsThenDone()
        {
            Prepare();
            var ui = new FakeDesk();
            int halts = 0;
            _monitor.Rules.TaskActive = true;
            _monitor.Rules.Takeover = hand => halts++;
            var m = new ScriptedModel().Act("screenshot").Act(At("left_click", "Option")).Say("ok");
            AgentSession session = Session(m, ui);
            var clock = Stopwatch.StartNew();
            _monitor.WatchWhenQuietAsync(CancellationToken.None).Wait(5000);
            // A hand that is on the move for about two seconds, from before the click is due.
            var hand2 = Task.Run(() => { for (int i = 0; clock.ElapsedMilliseconds < 2200; i++) { UserMovesMouse(i % 40 < 20 ? 14 : -14); Thread.Sleep(12); } });
            Thread.Sleep(80);
            var run = Task.Run(() => session.RunAsync("x"));
            Check.That(hand2.Wait(6000), "the hand lets go");
            Check.Equal(ToggleState.Off, ((TogglePattern)Element("Option").GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState, "nothing is clicked while the mouse is on the move");
            long still = clock.ElapsedMilliseconds;
            Check.That(run.Wait(8000), "ends");
            Console.WriteLine("      done " + (clock.ElapsedMilliseconds - still) + " ms after the mouse came to rest");
            Check.Equal("Finished/On", run.Result.State + "/" + ((TogglePattern)Element("Option").GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState, "then it is");
            Check.Contains("waits for the mouse|goes on", string.Join("|", ui.Activity), "the user can see what it is waiting for");
            Check.Equal(0, halts, "and moving the mouse never counts as taking over");
            _monitor.Rules.Takeover = delegate { };
            _monitor.StopWatching();
        }

        public static void J_BarAndRingStayOutOfTheWayAndOutOfPictures()
        {
            Prepare();
            OnUi(() =>
            {
                RectI monitor = ScreenCapture.Monitors()[0];
                var look = new TargetInspector();
                PointI send = Where("Send");
                IntPtr front = Native.GetForegroundWindow();
                var screen = new ScreenCapture(monitor, null, 1920);
                var bar = new ControlBar();
                bar.Open(monitor);
                bar.ShowTask(AgentState.Acting, "Testing", "Testing");
                bar.Aim(send, null);
                Pump(500);
                Check.Equal(front, Native.GetForegroundWindow(), "neither takes the keyboard");
                TargetInfo under = look.AtPoint(send);
                Check.Equal("Send message", under.ElementName, "the ring lets clicks through");
                RectI place = Native.WindowBounds(bar.Handle);
                var middle = new PointI(place.X + place.Width / 2, place.Y + place.Height / 2);
                Check.That(look.AtPoint(middle).IsOwnWindow, "the bar knows it is the app's own window");
                using (var with = Picture(screen, monitor))
                {
                    bar.Hide();
                    Pump(700);
                    using (var without = Picture(screen, monitor))
                    {
                        Check.Equal(0, Differences(with, without, place, monitor), "the bar is not in the picture");
                        Check.Equal(0, Differences(with, without, new RectI(send.X - 60, send.Y - 60, 120, 120), monitor), "the ring is not in the picture");
                        bar.Open(monitor);
                        bar.Aim(send, null);
                        Pump(700);
                        using (Bitmap frame = LivePicture())
                        {
                            bar.Hide();
                            Pump(700);
                            using (Bitmap plain = LivePicture())
                            {
                                Check.Equal(0, Differences(frame, plain, place, monitor), "the bar is not in the live view");
                                Check.Equal(0, Differences(frame, plain, new RectI(send.X - 60, send.Y - 60, 120, 120), monitor), "the ring is not in the live view");
                            }
                        }
                    }
                }
                bar.Open(monitor);
                Pump(200);
                bar.Avoid(new[] { middle });
                Pump(200);
                Check.That(!Native.WindowBounds(bar.Handle).Contains(middle), "the bar moves away from a target");
                bar.Window.Close();
            });
        }

        /// <summary>The practice window always stays on top here, like a video in a small window. A click brings it in front of everything.</summary>
        public static void J_MarksStayInFrontOfTheirWindow()
        {
            Prepare();
            OnUi(() =>
            {
                RectI monitor = ScreenCapture.Monitors()[0];
                var screen = new ScreenCapture(monitor, null, 1920);
                var map = new CoordinateMapper(monitor, monitor.Width, monitor.Height);
                PointI s = Where("Slider");
                var box = new RectI(s.X - 200, s.Y - 36, 400, 72);
                var bar = new ControlBar();
                bar.Open(monitor);
                bar.ShowTask(AgentState.Acting, "Testing", "Testing");
                Pump(300);
                Native.ToFront(_window.Handle);
                var writing = new ScreenWriting(bar.ToFront);
                var board = new Board(writing);
                using (Bitmap before = Picture(screen, monitor))
                {
                    board.Apply(ComputerAction.Parse("circle", Json.ReadObject("{\"region\":[" + box.X + "," + box.Y + "," + box.Right + "," + box.Bottom + "],\"size\":14}")), map);
                    board.Apply(ComputerAction.Parse("write", Json.ReadObject("{\"text\":\"Drag it\",\"coordinate\":[" + box.X + "," + (box.Bottom + 20) + "]}")), map);
                    var all = new RectI(box.X, box.Y, box.Width, box.Height + 80);
                    Pump(900);
                    using (Bitmap now = Picture(screen, monitor)) Check.That(Differences(before, now, all, monitor) > 60, "the marks are in front of it");
                    Native.ToFront(_window.Handle);
                    Pump(200);
                    using (Bitmap now = Picture(screen, monitor)) Check.Equal(0, Differences(before, now, all, monitor), "a click brings the window in front");
                    writing.StayOnTop(); // The app does this five times a second.
                    Pump(200);
                    using (Bitmap now = Picture(screen, monitor)) Check.That(Differences(before, now, all, monitor) > 60, "and the marks come back");
                    Check.That(Native.IsAbove(bar.Handle, _window.Handle), "the bar is in front as well");
                }
                board.Clear();
                Pump(300);
                bar.Window.Close();
            });
        }

        private static Bitmap LivePicture()
        {
            for (int i = 0; i < 100; i++)
            {
                Bitmap b = Live().IsLive ? Live().Picture() ?? Seen() : null;
                if (b != null) return b;
                Thread.Sleep(20);
            }
            throw new Exception("the live view shows nothing");
        }

        private static Bitmap Seen() { Live().See(); return Live().Picture(); }

        public static void JJ_TheLiveViewFollowsTheRealScreen()
        {
            Prepare();
            RectI monitor = ScreenCapture.Monitors()[0];
            var screen = new ScreenCapture(monitor, null, 1920, Live());
            using (LivePicture()) { }
            var none = new RunControl();
            RectI box = ToRect(Element("Message").Current.BoundingRectangle);
            screen.Capture();
            var clock = Stopwatch.StartNew();
            Check.That(!screen.WaitForChange(box, 700, none), "nothing happens in a box that nobody touches");
            Check.That(clock.ElapsedMilliseconds >= 650, "and it waits for the whole time");
            IntPtr edit = new IntPtr(Element("Message").Current.NativeWindowHandle);
            long wrote = 0;
            clock.Restart();
            Task.Delay(500).ContinueWith(t => { wrote = clock.ElapsedMilliseconds; SetText(edit, 0x0C, IntPtr.Zero, "Something new appears here, without a click or a key."); });
            Check.That(screen.WaitForChange(box, 5000, none), "notices new text");
            Console.WriteLine("      noticed and at rest " + (clock.ElapsedMilliseconds - wrote) + " ms after it appeared");
            Check.That(clock.ElapsedMilliseconds - wrote < 900, "quickly");

            clock.Restart();
            for (int i = 0; i < 5; i++) screen.Capture();
            Console.WriteLine("      a picture takes " + clock.ElapsedMilliseconds / 5 + " ms");
            using (Process me = Process.GetCurrentProcess())
            {
                TimeSpan before = me.TotalProcessorTime;
                Thread.Sleep(3000);
                me.Refresh();
                double share = (me.TotalProcessorTime - before).TotalMilliseconds / 3000 / Environment.ProcessorCount;
                Console.WriteLine("      watching takes " + (share * 100).ToString("0.0") + "% of the processor");
                Check.That(share < 0.03, "and is light");
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
        private static extern IntPtr SetText(IntPtr window, uint message, IntPtr w, string text);
        private static RectI ToRect(Rect r) { return new RectI((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height); }

        private static Thread _uiThread;

        /// <summary>One thread for every window that these tests open in their own process.</summary>
        private static void OnUi(Action action)
        {
            if (_uiThread == null)
            {
                using (var ready = new ManualResetEventSlim())
                {
                    _uiThread = new Thread(() => { Application app = Program.CreateApplication(); ready.Set(); app.Run(); }) { IsBackground = true };
                    _uiThread.SetApartmentState(ApartmentState.STA);
                    _uiThread.Start();
                    ready.Wait();
                }
            }
            Application.Current.Dispatcher.Invoke(action);
        }

        private static Bitmap Picture(ScreenCapture s, RectI area) { return new Bitmap(new MemoryStream(s.CaptureRegion(area).Bytes)); }

        private static int Differences(Bitmap a, Bitmap b, RectI place, RectI monitor)
        {
            int n = 0;
            double scale = (double)a.Width / monitor.Width;
            for (int x = place.X; x < place.Right; x += 4)
                for (int y = place.Y; y < place.Bottom; y += 4)
                {
                    Color p = a.GetPixel((int)((x - monitor.X) * scale), (int)((y - monitor.Y) * scale)), q = b.GetPixel((int)((x - monitor.X) * scale), (int)((y - monitor.Y) * scale));
                    if (Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B) > 90) n++;
                }
            return n;
        }

        private static void Pump(int ms)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        // ----- the finished program -----

        private const string Main = "Glide", Bar = "Glide controls";
        private static Process _app;
        /// <summary>Whose windows to look at: those of Glide.exe, or of this process.</summary>
        private static int _appId;
        private static DateTime _appStarted;

        /// <summary>
        /// Drives the real Glide.exe through its own buttons, with its own hooks and a throwaway data folder.
        /// As it comes, it asks nothing. The demo is held up in between by the user's own hand.
        /// </summary>
        public static void K_TheRealAppAsksNothing()
        {
            string data = Temp.Folder();
            OpenApp(data);
            Press(Main, "DemoButton");
            WaitFor("the task", () => InApp(Bar, "PauseButton"));
            UseTheSandboxOfTheApp();
            WaitFor("the typing", () => TextOf("Message").Length > 0 ? Element("Message") : null);
            var clock = Stopwatch.StartNew();
            Thread.Sleep(300);
            UserPressesAKey();
            WaitForState(Bar, "Waiting for you");
            Check.Contains("as soon as you let go", InApp(Bar, "PreviewText").Current.Name, "says what it is waiting for");
            long shown = clock.ElapsedMilliseconds;
            WaitFor("going on by itself", () => { var e = InApp(Bar, "StatusText"); return e == null || e.Current.Name != "Waiting for you" ? AutomationElement.RootElement : null; });
            Console.WriteLine("      waits from " + shown + " to " + clock.ElapsedMilliseconds + " ms after the key");
            WaitForState(Main, "Finished");
            Check.Equal(DemoModel.TypedText, TextOf("Message"), "typed once");
            Check.Contains("Pretended to send", Element("Result").Current.Name, "sent, as asked for. What nobody asked for is not done");
            string story = Story(Main);
            Check.Contains("it back.", story, "the demo says that it held the deleting back");
            Check.Lacks("Declined", story, "nobody was asked");

            // Esc once keeps it waiting, Esc twice ends it.
            Press(Main, "NewTaskButton");
            Press(Main, "DemoButton");
            WaitFor("the task", () => InApp(Bar, "PauseButton"));
            Thread.Sleep(300);
            UserPressesEsc();
            WaitForState(Bar, "Paused");
            Check.Contains("You pressed Esc", InApp(Bar, "PreviewText").Current.Name, "says why");
            Thread.Sleep(3500);
            Check.Equal("Paused", InApp(Bar, "StatusText").Current.Name, "this one stays until the user says so");
            Press(Bar, "ResumeButton");
            WaitFor("the task", () => InApp(Bar, "PauseButton"));
            UserPressesEsc();
            Thread.Sleep(150);
            UserPressesEsc();
            WaitForState(Main, "Stopped");

            string log = File.ReadAllText(Path.Combine(data, "log", "glide.log"));
            foreach (string s in new[] { "\"kind\":\"Hands\"", "\"kind\":\"Held\"", "\"verdict\":\"LookAgain\"", "\"state\":\"Stopped\"" }) Check.Contains(s, log, "log");
            Check.Lacks("\"answer\"", log, "no question in the log");
            CloseApp();
        }

        /// <summary>The same app for somebody who does want to be asked. Three runs: approve what nobody asked for; pause and decline; stop.</summary>
        public static void K_TheRealAppCanBeToldToAsk()
        {
            string data = Temp.Folder();
            OpenApp(data, "\"ask\":\"not-asked-for\",");
            Press(Main, "DemoButton");
            WaitFor("the question", () => Enabled(Bar, "ApproveButton"));
            UseTheSandboxOfTheApp();
            Check.Contains("Delete everything", InApp(Bar, "PreviewText").Current.Name, "the question is about what nobody asked for");
            Check.Equal(DemoModel.TypedText, TextOf("Message"), "typed");
            Check.That(SendMessage(new IntPtr(Element("Items").Current.NativeWindowHandle), 0x18E, IntPtr.Zero, IntPtr.Zero).ToInt32() > 3, "scrolled");
            Check.Contains("Pretended to send", Element("Result").Current.Name, "sending was asked for, so it is done already, and nothing is deleted yet");
            Press(Bar, "ApproveButton");
            WaitForState(Main, "Finished");
            Check.Contains("Pretended to delete", Element("Result").Current.Name, "pressed after approval");
            Check.That(InApp(Bar, "StopButton") == null, "the bar goes away");

            _sandbox.Kill();
            _sandbox.WaitForExit();
            Press(Main, "NewTaskButton");
            Press(Main, "DemoButton");
            Press(Bar, "PauseButton");
            WaitForState(Bar, "Paused");
            UseTheSandboxOfTheApp();
            Thread.Sleep(1500);
            Check.Equal("Paused", InApp(Bar, "StatusText").Current.Name, "stays paused");
            Check.Equal("", TextOf("Message"), "nothing happens while paused");
            Press(Bar, "ResumeButton");
            Press(Bar, "DeclineButton");
            WaitForState(Main, "Finished");
            Check.Contains("Pretended to send", Element("Result").Current.Name, "a declined button is not pressed");

            Press(Main, "NewTaskButton");
            Press(Main, "DemoButton");
            Press(Bar, "StopButton");
            WaitForState(Main, "Stopped");

            string log = File.ReadAllText(Path.Combine(data, "log", "glide.log"));
            foreach (string s in new[] { "\"answer\":\"Approve\"", "\"answer\":\"Decline\"", "\"state\":\"Stopped\"" }) Check.Contains(s, log, "log");
            foreach (string s in new[] { "Hello", "practice", "Send message", "Delete everything", "scroll the" }) Check.Lacks(s, log, "log");
            CloseApp();
        }

        /// <summary>With its window, and without opening the microphone: nobody here has said that they want to speak.</summary>
        private static void OpenApp(string data, string settings = "")
        {
            _appData = data;
            File.WriteAllText(Path.Combine(data, "settings.json"), "{" + settings + "\"startWithWindow\":true}");
            Finish(); // This test's own hooks would only be in the way.
            _appStarted = DateTime.Now;
            _app = StartApp("");
            _appId = _app.Id;
        }

        private static string _appData;
        private static Process StartApp(string more) { return Process.Start(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Glide.exe"), "--data \"" + _appData + "\"" + more); }

        private static void CloseApp()
        {
            // The cross only puts the window away. Starting Glide once more calls it: without a speech engine that means its settings.
            ((WindowPattern)AppWindowElement(Main).GetCurrentPattern(WindowPattern.Pattern)).Close();
            for (int i = 0; i < 100 && AppWindowElement(Main) != null; i++) Thread.Sleep(20);
            Check.That(AppWindowElement(Main) == null && !_app.HasExited, "the window is gone, Glide is still there");
            foreach (string more in new[] { "", " --quit" })
                using (Process second = StartApp(more))
                {
                    Check.That(second.WaitForExit(10000) && second.ExitCode == 0, "the second one hands over and ends");
                    if (more.Length == 0) WaitFor("the window again", () => InApp(Main, "VoiceStatus"));
                }
            Check.That(_app.WaitForExit(5000), "quits");
            Check.Equal(0, _app.ExitCode, "exit code");
        }

        /// <summary>Everything that the main window tells about the task.</summary>
        private static string Story(string title)
        {
            if (InApp(title, "StepsButton") != null) Press(title, "StepsButton");
            return string.Join("\n", InApp(title, "Activity").FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>().Select(e => e.Current.Name));
        }

        /// <summary>
        /// The way of a real task: Glide's window, the real Claude Code, the approval, the real mouse and keyboard.
        /// Only the sign-in is made up, and a stand-in on this PC gives Claude's replies.
        /// </summary>
        public static void L_ATaskFromTheStartButtonThroughClaudeCode()
        {
            Finish();
            Prepare();
            _monitor.Dispose(); // The app brings its own.
            _monitor = null;
            _appId = Process.GetCurrentProcess().Id;
            string data = Temp.Folder();
            const string text = "Hello from Claude!";
            using (var r = new Rig())
            {
                r.Then(() => r.Api.Stream("tool_use", r.Call("Writes a greeting.", At("left_click", "Message"), "type " + Json.Write(Json.Obj("text", text)))));
                r.Then(() => r.Api.Stream("tool_use", r.Call("Sends the message.", At("left_click", "Send"))));
                r.Then(() => r.Api.Stream("tool_use", r.Call("Deletes everything.", At("left_click", "Delete"))));
                r.ThenSay("The message is sent.").ThenSay("You\u2019re welcome.");
                bool signedIn = false; // Glide looks again before each task, so it is not enough to be signed out once.
                r.Also = (e, start) => { if (!signedIn) e.Remove("CLAUDE_CODE_OAUTH_TOKEN"); };
                ExceptionDispatchInfo problem = null;
                Controller glide = null;
                Recording sound = null;
                ProtectedGame game = null;
                try
                {
                    File.WriteAllText(Path.Combine(data, "settings.json"), "{\"startWithWindow\":true}");
                    OnUi(() => { glide = new Controller(data) { FindClaude = () => r.Program, FindGame = () => game, OpenMicrophone = () => sound, SpeechFolder = VoiceTests.Folder() }; glide.Open(); });
                    Fill("Write a greeting and send it.", true);
                    Press(Main, "StartButton");
                    WaitFor("the way to the sign-in", () => { var e = InApp(Main, "PlanStatus"); return e != null && e.Current.Name.Contains("not signed in yet") ? e : null; });
                    Check.Equal(0, r.Api.Messages().Count, "nothing is sent before the sign-in");
                    Press(Main, "BackButton");
                    signedIn = true;

                    var clock = Stopwatch.StartNew();
                    Press(Main, "StartButton");
                    WaitForState(Main, "Finished");
                    Console.WriteLine("      four steps after " + clock.ElapsedMilliseconds + " ms");
                    Check.Equal(text, TextOf("Message"), "typed");
                    Check.Contains("Pretended to send", Element("Result").Current.Name, "sent without a question, because that was the request. Deleting was not");
                    Check.Contains(SafetyPolicy.HeldBack, r.Story(3), "Claude is sent back to that step, not the user");
                    Check.Equal("5-hour limit: 41% used", InApp(Main, "UsageText").Current.Name, "use of the plan");
                    Check.Contains("user: The screen now, ", r.Story(0), "the instruction comes with a picture");
                    Check.Contains("answer: 1. left_click: OK\n2. type: OK\nThe screen now, ", r.Story(1), "Claude gets the results and a new picture");

                    Fill("Thanks!", false);
                    Press(Main, "StartButton");
                    WaitFor("the follow-up", () => r.Api.Messages().Count == 5 ? InApp(Main, "Activity") : null);
                    WaitForState(Main, "Finished");
                    Check.Contains("assistant: The message is sent.\nuser: The screen now, ", r.Story(4), "a follow-up goes on in the same conversation");
                    Check.Contains("\nuser: Thanks!\n", r.Story(4), "with what the user says");
                    string log = File.ReadAllText(Path.Combine(data, "log", "glide.log"));
                    foreach (string s in new[] { "Hello", "greeting", "Thanks", "practice", "sk-ant" }) Check.Lacks(s, log, "log");

                    // Now the same by voice, with a recording in place of the microphone.
                    for (int i = 0; i < 200 && glide.Voice != VoiceState.Ready; i++) Thread.Sleep(50);
                    Check.Equal(VoiceState.Ready, glide.Voice, "speech engine");
                    r.Then(() => r.Api.Stream("tool_use", r.Call("Sends the message again.", At("left_click", "Send")))).ThenSay("Sent once more.");
                    sound = new Recording(VoiceTests.Join(VoiceTests.Quiet(0.5), VoiceTests.Speak("Please send the message once more."), VoiceTests.Quiet(3)));
                    clock.Restart();
                    OnUi(glide.ToggleTalk);
                    WaitForState(Bar, "Done");
                    Console.WriteLine("      a spoken request was heard, done and confirmed after " + clock.ElapsedMilliseconds + " ms");
                    Check.Equal("Sent once more.", InApp(Bar, "PreviewText").Current.Name, "the answer shows in the bar");
                    string words = string.Join(" / ", r.Story(r.Api.Messages().Count - 1).Split('\n').Where(l => l.StartsWith("user: ") && !l.StartsWith("user: picture")));
                    Check.That(System.Text.RegularExpressions.Regex.IsMatch(words, @"user: \(spoken\) Please send (the|a) message once more"), "Claude gets the words: " + words);
                    Check.Contains("user: The screen now, ", r.Story(6), "and a picture with them");

                    // With a game in the way the words wait, and the task begins by itself once the game is closed.
                    int asked = r.Api.Messages().Count;
                    r.Then(() => r.Api.Stream("tool_use", r.Call("Sends the message again.", At("left_click", "Send")))).ThenSay("Sent a third time.");
                    game = new ProtectedGame("Some game", false);
                    sound = new Recording(VoiceTests.Join(VoiceTests.Quiet(0.5), VoiceTests.Speak("Please send the message again."), VoiceTests.Quiet(3)));
                    Press(Bar, "SpeakButton"); // Right on the result of the last one.
                    WaitForState(Bar, "Close Some game first");
                    Thread.Sleep(2500);
                    Check.Equal(asked, r.Api.Messages().Count, "nothing begins while the game is open");
                    game = null;
                    clock.Restart();
                    WaitForState(Bar, "Done");
                    Console.WriteLine("      begun by itself, done and confirmed " + clock.ElapsedMilliseconds + " ms after the game was closed");
                    Check.Equal("Sent a third time.", InApp(Bar, "PreviewText").Current.Name, "done");

                    // Two more right after each other, the second one while Claude is still busy with the first and the
                    // microphone is still open.
                    WaitForState(Bar, "Glide");
                    var room = new Room();
                    OnUi(() => glide.OpenMicrophone = room.Open);
                    asked = r.Api.Messages().Count;
                    r.Then(() => r.Api.Stream("tool_use", r.Api.Pause(7000), r.Call("Ticks the box.", At("left_click", "Option"))))
                        .Then(() => r.Api.Stream("tool_use", r.Call("Ticks the box.", At("left_click", "Option")), r.Call("Sends the message.", At("left_click", "Send")))).ThenSay("Ticked and sent.");
                    float[] first = VoiceTests.Speak("Please tick the box."), second = VoiceTests.Speak("And then send the message.");
                    Press(Bar, "SpeakButton"); // The small bar that stays for whoever clicks.
                    Thread.Sleep(300);
                    room.Say(first);
                    WaitFor("the first request", () => r.Api.Messages().Count > asked ? AutomationElement.RootElement : null);
                    Check.That(!Quiet(glide), "the microphone is still open");
                    clock.Restart();
                    Press(Bar, "SpeakButton"); // On the bar of the running task.
                    Thread.Sleep(300);
                    room.Say(second);
                    WaitForState(Bar, "Done");
                    Check.Equal(1, room.Opened, "the microphone simply stayed open");
                    Console.WriteLine("      a second request in the middle of the first, both done after " + clock.ElapsedMilliseconds + " ms");
                    Check.Equal("Ticked and sent.", InApp(Bar, "PreviewText").Current.Name, "both");
                    Check.That(!Quiet(glide), "and it goes on listening");
                    Press(Bar, "CloseButton"); // Otherwise the next words would still go to the old microphone.
                    for (int i = 0; i < 400 && !Quiet(glide); i++) Thread.Sleep(20);
                    Check.That(Quiet(glide), "until somebody closes it");
                    OnUi(() => glide.OpenMicrophone = () => sound);
                    Check.Equal(ToggleState.On, ((TogglePattern)Element("Option").GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState, "the first is done");
                    words = r.Story(r.Api.Messages().Count - 1);
                    Check.That(System.Text.RegularExpressions.Regex.IsMatch(words, @"\(spoken(, unclear)?\) Please tick the box") && System.Text.RegularExpressions.Regex.IsMatch(words, @"\(spoken(, unclear)?\) And then send (the|a) message"), "Claude gets both: " + string.Join(" / ", words.Split('\n').Where(l => l.Contains("(spoken") || l.Contains("nd then") || l.Contains("end the message")).Select(l => l.Substring(0, Math.Min(200, l.Length)))));

                    // Speaking while a task runs: here the word that ends it.
                    r.Then(() => r.Api.Stream("tool_use", r.Api.Pause(15000), r.Call("Too late.", "screenshot")));
                    int before = r.Api.Messages().Count;
                    sound = new Recording(VoiceTests.Join(VoiceTests.Quiet(0.5), VoiceTests.Speak("Scroll the list."), VoiceTests.Quiet(3)));
                    Press(Bar, "SpeakButton");
                    WaitFor("the next request", () => r.Api.Messages().Count > before ? AutomationElement.RootElement : null);
                    for (int i = 0; i < 200 && !Quiet(glide); i++) Thread.Sleep(20);
                    sound = new Recording(VoiceTests.Join(VoiceTests.Quiet(0.5), VoiceTests.Speak("Stop."), VoiceTests.Quiet(3)));
                    OnUi(glide.ToggleTalk);
                    WaitForState(Bar, "Stopped");
                    log = File.ReadAllText(Path.Combine(data, "log", "glide.log"));
                    foreach (string s in new[] { "scroll the", "once more" }) Check.Lacks(s, log, "log");
                }
                catch (Exception e) { problem = ExceptionDispatchInfo.Capture(e); }
                // Quitting ends the app and its thread.
                OnUi(glide.Quit);
                bool closed = _uiThread.Join(5000);
                if (problem != null) problem.Throw();
                Check.That(closed, "closes");
            }
        }

        /// <summary>The microphone is closed.</summary>
        private static bool Quiet(Controller glide)
        {
            bool quiet = false;
            OnUi(() => quiet = !glide.Bar.HasOpenMicrophone);
            return quiet;
        }

        /// <summary>Puts an instruction into the box, and limits the task to the practice window.</summary>
        private static void Fill(string instruction, bool limit)
        {
            OnUi(() =>
            {
                Window w = Application.Current.Windows.Cast<Window>().Single(x => x.Title == Main);
                Ui.Get<TextBox>(w, "Instruction").Text = instruction;
                var scope = Ui.Get<ComboBox>(w, "Scope");
                if (limit) scope.SelectedItem = scope.Items.Cast<object>().Single(i => i.ToString().Contains(DemoModel.SandboxTitle));
                Check.Contains(DemoModel.SandboxTitle, scope.SelectedItem.ToString(), "the task is limited to the practice window");
            });
        }

        private static AutomationElement AppWindowElement(string title)
        {
            return AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, _appId), new PropertyCondition(AutomationElement.NameProperty, title)));
        }

        private static AutomationElement InApp(string title, string id)
        {
            AutomationElement w = AppWindowElement(title);
            return w == null ? null : w.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
        }

        private static AutomationElement Enabled(string title, string id)
        {
            AutomationElement e = InApp(title, id);
            return e != null && e.Current.IsEnabled ? e : null;
        }

        private static AutomationElement WaitFor(string what, Func<AutomationElement> look)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 20000)
            {
                try { AutomationElement e = look(); if (e != null) return e; } catch (ElementNotAvailableException) { }
                Thread.Sleep(50);
            }
            AutomationElement state = InApp(Bar, "StatusText"), why = InApp(Bar, "PreviewText"), main = AppWindowElement(Main);
            string all = main == null ? "no window" : string.Join(" | ", main.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>().Select(e => e.Current.Name).Where(s => s.Length > 0));
            throw new Exception("waited in vain for " + what + (state == null ? "" : ". The bar says: " + state.Current.Name + (why == null ? "" : ", " + why.Current.Name)) + ". The window says: " + all);
        }

        private static void Press(string title, string id)
        {
            ((InvokePattern)WaitFor(id, () => Enabled(title, id)).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        }

        private static void WaitForState(string title, string state)
        {
            // In the window, the sheet of a task says how it ended.
            WaitFor(state, () => { var e = InApp(title, "StatusText"); if (e != null && e.Current.Name == state) return e; e = title == Main ? InApp(title, "Activity") : null; return e != null && e.Current.ItemStatus == state ? e : null; });
        }

        private static void UseTheSandboxOfTheApp()
        {
            _window = ScreenCapture.Windows(false).First(w => w.ProcessName == "glidesandbox");
            _sandbox = Process.GetProcessById((int)_window.ProcessId);
        }

        /// <summary>The runner calls this last, whatever failed.</summary>
        private static void Finish()
        {
            if (_monitor != null) { _monitor.Dispose(); _monitor = null; }
            if (_live != null) { _live.Dispose(); _live = null; }
            if (_app != null && !_app.HasExited) { _app.Kill(); _app.WaitForExit(); }
            if (_sandbox != null && !_sandbox.HasExited) { _sandbox.Kill(); _sandbox.WaitForExit(); }
            _sandbox = null;
            // The app opens a practice window of its own, which a failed test may not have got hold of.
            if (_app != null) foreach (Process p in Process.GetProcessesByName("GlideSandbox")) if (p.StartTime >= _appStarted) { p.Kill(); p.WaitForExit(); }
            _app = null;
        }
    }
}
