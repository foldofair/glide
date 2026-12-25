using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using Glide.Core;

namespace Glide.App
{
    /// <summary>
    /// The window: a body of Glide's paint. In it lie the places where something was done, and the line for typing is the
    /// paint itself. The settings are a sheet of sentences.
    /// </summary>
    public sealed class MainWindow
    {
        private sealed class Choice
        {
            public object Value;
            public string Label;
            public override string ToString() { return Label; }
        }

        private const double BarHeight = 44, Side = 10, Widest = 1180, SettingsWidest = 760;
        /// <summary>What to say first: the app as people call it, as Windows calls it, and the words.</summary>
        private static readonly string[][] Examples =
        {
            new[] { "Edge", "MSEdge", "Open YouTube and look for rain sounds" }, new[] { "Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "Write me a shopping list for pancakes" },
            new[] { "Settings", "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel", "Show me how to add a printer" }
        };

        public readonly Window Window;
        private readonly Controller _c;
        private readonly TextBox _instruction;
        private readonly TextBlock _placeholder, _status, _usage, _noticeText, _planStatus, _voiceStatus, _voiceResult;
        private readonly Button _start, _talk, _newTask, _signIn, _signOut, _checkPlan, _voiceButton, _tryVoice, _settingsButton, _back;
        private readonly FrameworkElement _voiceProgress, _voicePart, _notice, _say, _name;
        private readonly ComboBox _scope;
        private readonly Ground _ground = new Ground();
        private readonly Places _places;
        private readonly Sheet _welcome, _settings;
        private readonly List<Sheet> _examples = new List<Sheet>();
        private readonly List<Word> _words = new List<Word>();
        private AgentState _state = AgentState.Ready;
        private bool _showsSettings;
        private double _voiceDone;
        /// <summary>Why Glide cannot work at the moment: a game is open. Null if there is none.</summary>
        private string _game;

        public MainWindow(Controller controller)
        {
            _c = controller;
            Look.Use(_c.Settings.Look);
            Window = Ui.Load<Window>("MainWindow.xaml");
            Look.Watch(Window.Dispatcher);
            _instruction = Ui.Get<TextBox>(Window, "Instruction");
            _placeholder = Ui.Get<TextBlock>(Window, "Placeholder");
            _status = Ui.Get<TextBlock>(Window, "StatusText");
            _usage = Ui.Get<TextBlock>(Window, "UsageText");
            _name = Ui.Get<FrameworkElement>(Window, "NameText");
            _notice = Ui.Get<FrameworkElement>(Window, "Notice");
            _noticeText = Ui.Get<TextBlock>(Window, "NoticeText");
            _planStatus = Ui.Get<TextBlock>(Window, "PlanStatus");
            _signIn = Ui.Get<Button>(Window, "SignInButton");
            _signOut = Ui.Get<Button>(Window, "SignOutButton");
            _checkPlan = Ui.Get<Button>(Window, "CheckPlanButton");
            _start = Ui.Get<Button>(Window, "StartButton");
            _talk = Ui.Get<Button>(Window, "TalkButton");
            _newTask = Ui.Get<Button>(Window, "NewTaskButton");
            _settingsButton = Ui.Get<Button>(Window, "SettingsButton");
            _back = Ui.Get<Button>(Window, "BackButton");
            _scope = Ui.Get<ComboBox>(Window, "Scope");
            _say = Ui.Get<FrameworkElement>(Window, "Say");
            _voiceStatus = Ui.Get<TextBlock>(Window, "VoiceStatus");
            _voiceResult = Ui.Get<TextBlock>(Window, "VoiceResult");
            _voiceButton = Ui.Get<Button>(Window, "VoiceButton");
            _tryVoice = Ui.Get<Button>(Window, "TryVoiceButton");
            _voiceProgress = Ui.Get<FrameworkElement>(Window, "VoiceProgress");
            _voicePart = Ui.Get<FrameworkElement>(Window, "VoicePart");

            Ui.Get<Border>(Window, "GroundBox").Child = _ground;
            _welcome = Lift("Welcome");
            _settings = Lift("SettingsView");
            _places = new Places(_ground) { Again = DoAgain, Go = r => Native.SetForegroundWindow(r.Window), Stop = () => _c.Stop() };
            _ground.Arranging = Arrange;
            _say.SizeChanged += delegate { _ground.InvalidateMeasure(); };

            _instruction.TextChanged += delegate
            {
                bool empty = _instruction.Text.Length == 0;
                Ui.Show(_placeholder, empty);
                // One main button: whoever types wants to send, everybody else to speak.
                _talk.Visibility = empty ? Visibility.Visible : Visibility.Hidden;
                _start.Visibility = empty ? Visibility.Hidden : Visibility.Visible;
                if (!empty) _c.GetReady();
            };
            _instruction.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key != Key.Enter || Keyboard.Modifiers == ModifierKeys.Shift) return;
                e.Handled = true;
                if (Keyboard.Modifiers == ModifierKeys.None) Submit();
            };
            _start.Click += delegate { Submit(); };
            _talk.Click += delegate { _c.ToggleTalk(); };
            _newTask.Click += delegate { Reset(); };
            Ui.Get<Button>(Window, "DemoButton").Click += delegate { Notify(_c.StartDemo()); };
            _settingsButton.Click += delegate { ShowSettings(true); CheckPlan(); };
            _back.Click += delegate { ShowSettings(false); };
            Window.PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape && _showsSettings) { e.Handled = true; ShowSettings(false); } };
            FillScope();
            _scope.DropDownOpened += delegate { FillScope(); };
            FillExamples();
            WireSettings();
            WireFrame();
            Window.Loaded += delegate { _instruction.Focus(); };
        }

        /// <summary>Takes a part of the XAML file and makes a sheet of it.</summary>
        private Sheet Lift(string name)
        {
            var part = Ui.Get<Border>(Window, name);
            ((Panel)part.Parent).Children.Remove(part);
            part.Visibility = Visibility.Visible;
            var sheet = new Sheet(part);
            _ground.Add(sheet);
            return sheet;
        }

        private void Arrange(Size size)
        {
            _say.Measure(new Size(size.Width, double.PositiveInfinity));
            double width = Math.Min(Widest, Math.Max(0, size.Width - 2 * Side)), left = Math.Round((size.Width - width) / 2);
            var all = new Rect(left, BarHeight, width, Math.Max(0, size.Height - BarHeight - (_showsSettings ? Side : _say.DesiredSize.Height)));
            double narrow = Math.Min(width, SettingsWidest);
            _settings.To = _showsSettings ? new Rect(Math.Round((size.Width - narrow) / 2), all.Y, narrow, all.Height) : new Rect();
            bool first = _places.IsEmpty && !_showsSettings;
            if (first) Places.Lay(all, _welcome, w => { _welcome.View.Measure(new Size(w, double.PositiveInfinity)); return Math.Ceiling(_welcome.View.DesiredSize.Height); }, _examples, 92, true);
            else { _welcome.To = new Rect(); foreach (Sheet s in _examples) s.To = new Rect(); }
            if (_showsSettings || first) _places.Hide(); else _places.Arrange(all);
        }

        // ----- the frame of the window, which is painted as well -----

        private void WireFrame()
        {
            WindowChrome.SetWindowChrome(Window, new WindowChrome { CaptionHeight = BarHeight - 6, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
            Button min = Ui.Get<Button>(Window, "MinButton"), max = Ui.Get<Button>(Window, "MaxButton"), close = Ui.Get<Button>(Window, "CloseButton");
            foreach (Button b in new[] { min, max, close, _newTask, _settingsButton, _back }) WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            min.Click += delegate { SystemCommands.MinimizeWindow(Window); };
            max.Click += delegate { TurnLarge(); };
            close.Click += delegate { SystemCommands.CloseWindow(Window); };
            var root = Ui.Get<FrameworkElement>(Window, "Root");
            Window.StateChanged += delegate
            {
                bool full = Window.WindowState == WindowState.Maximized;
                // Windows lets a window that fills the screen stand out over its edges.
                root.Margin = new Thickness(full ? 8 : 0);
                max.Content = full ? "\uE923" : "\uE922";
                System.Windows.Automation.AutomationProperties.SetName(max, full ? "Restore" : "Maximize");
            };
            Window.Activated += delegate { _name.Opacity = 1; };
            Window.Deactivated += delegate { _name.Opacity = 0.6; };
            Window.SourceInitialized += delegate
            {
                IntPtr handle = new WindowInteropHelper(Window).Handle;
                Action dress = () => Native.DressFrame(handle, Look.Night);
                dress();
                Look.Changed += dress;
                HwndSource.FromHwnd(handle).AddHook((IntPtr h, int m, IntPtr w, IntPtr l, ref bool handled) => MaxButton(max, m, l, ref handled));
            };
        }

        private void TurnLarge() { if (Window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(Window); else SystemCommands.MaximizeWindow(Window); }

        /// <summary>Windows only shows its layouts for halves and quarters of the screen if it knows which button makes a window large.</summary>
        private IntPtr MaxButton(Button max, int message, IntPtr where, ref bool handled)
        {
            const int HitTest = 0x84, Down = 0xA1, Up = 0xA2, Leave = 0x2A2, IsMaxButton = 9;
            if (message != HitTest && message != Down && message != Up) { if (message == Leave) max.Tag = null; return IntPtr.Zero; }
            bool on = false;
            if (max.IsVisible)
            {
                Point p = max.PointFromScreen(new Point((short)(where.ToInt64() & 0xFFFF), (short)(where.ToInt64() >> 16 & 0xFFFF)));
                on = p.X >= 0 && p.Y >= 6 && p.X < max.ActualWidth && p.Y < max.ActualHeight;
            }
            max.Tag = on ? "over" : null;
            if (!on) return IntPtr.Zero;
            handled = true;
            if (message == Up) TurnLarge();
            return message == HitTest ? new IntPtr(IsMaxButton) : IntPtr.Zero;
        }

        // ----- task -----

        private void FillScope()
        {
            var chosen = _scope.SelectedItem as Choice;
            var old = chosen == null ? null : chosen.Value as AppWindow;
            _scope.Items.Clear();
            _scope.Items.Add(new Choice { Label = "Whole screen" });
            foreach (AppWindow w in ScreenCapture.Windows(false)) _scope.Items.Add(new Choice { Value = w, Label = "Only " + w });
            _scope.SelectedItem = _scope.Items.Cast<Choice>().FirstOrDefault(c => old != null && c.Value != null && ((AppWindow)c.Value).Handle == old.Handle) ?? _scope.Items[0];
        }

        /// <summary>The first start looks like every later one: a set of places. Pressing one puts its words into the line, so that nothing starts by accident.</summary>
        private void FillExamples()
        {
            foreach (string[] e in Examples)
            {
                string[] one = e;
                var box = new Border { Background = System.Windows.Media.Brushes.Transparent };
                var sheet = new Sheet(box) { Coat = 1 };
                Action<System.Windows.Media.ImageSource> fill = icon => box.Child = Places.Card(_ground, sheet, icon, one[0], Places.Text("\u201C" + one[2] + "\u201D"), null, () => Write(one[2]));
                fill(null);
                _examples.Add(sheet);
                _ground.Add(sheet);
                ReadIcon(() => AppIcon.OfApp(one[1]), fill);
            }
        }

        /// <summary>Reading an icon can take a moment, and the window does not wait for it.</summary>
        private void ReadIcon(Func<System.Windows.Media.ImageSource> read, Action<System.Windows.Media.ImageSource> show)
        {
            Task.Run(read).ContinueWith(t => { if (!t.IsFaulted && t.Result != null) Window.Dispatcher.BeginInvoke(show, t.Result); });
        }
        private void Write(string text)
        {
            _instruction.Text = text;
            _instruction.CaretIndex = text.Length;
            _instruction.Focus();
        }

        /// <summary>The window Claude may work in, or null for the whole screen.</summary>
        public AppWindow Scope { get { return (AppWindow)((Choice)_scope.SelectedItem).Value; } }

        private async void Submit()
        {
            string text = _instruction.Text.Trim();
            if (text.Length == 0) { Notify("Type or say what Claude should do."); _instruction.Focus(); return; }
            if (_c.IsActive)
            {
                _instruction.Clear();
                _c.SendNote(text, false);
                return;
            }
            if (!_start.IsEnabled) return; // The last press is still being looked at.
            _start.IsEnabled = false;
            string problem = await _c.StartAsync(text, Scope, false);
            _start.IsEnabled = true;
            Notify(problem);
            if (problem == null) _instruction.Clear();
        }

        private async void DoAgain(TaskRecord r)
        {
            if (_c.IsActive) return;
            Notify(await _c.StartAsync(r.Words, Scope, false));
        }

        private void Reset()
        {
            _c.NewConversation();
            _places.Clear();
            Ui.Show(_newTask, false);
            _placeholder.Text = "Say it or type it";
            Notify(null);
            SetState(AgentState.Ready);
            _instruction.Focus();
        }

        public void TaskStarted(string instruction, bool spoken = false)
        {
            Notify(null);
            Ui.Show(_newTask, false);
            _scope.IsEnabled = false;
            _start.Content = "Send";
            _placeholder.Text = "Add something";
            _places.Begin(new TaskRecord { Words = instruction, Spoken = spoken });
        }

        public void AddUser(string text) { _places.Did("You: \u201C" + text + "\u201D"); }

        /// <param name="app">Where it happened, as people call it.</param>
        /// <param name="window">The window there, or zero.</param>
        public void TaskEnded(RunResult r, string app, IntPtr window)
        {
            SetState(r.State);
            _scope.IsEnabled = true;
            _start.Content = "Start";
            _placeholder.Text = "What next?";
            Ui.Show(_newTask, !_showsSettings);
            TaskRecord t = _places.Latest;
            if (t == null) return;
            t.App = app.Length == 0 ? "Windows" : char.ToUpper(app[0]) + app.Substring(1);
            t.Window = window;
            t.State = r.State;
            t.Answer = r.Message;
            t.Actions = r.Actions;
            t.Pictures = r.Pictures;
            t.Took = DateTime.Now - t.Began;
            _places.End();
            if (window != IntPtr.Zero) ReadIcon(() => AppIcon.Of(window), icon => _places.ShowIcon(t.App, icon));
        }

        public void SetState(AgentState s)
        {
            _state = s;
            bool held = _game != null && !_c.IsActive;
            _status.Text = held ? "Not ready yet" : Ui.StateName(s);
            // What has ended can be read on its sheet.
            Ui.Show(_status, held || s != AgentState.Ready && s != AgentState.Finished && s != AgentState.Stopped && s != AgentState.Failed);
        }

        /// <summary>Says that a game keeps Glide from working. Null takes that back, and leaves any other notice alone.</summary>
        public void ShowGame(string text)
        {
            if (text == _game) return;
            bool free = _noticeText.Text.Length == 0 || _noticeText.Text == _game;
            _game = text;
            if (free) Notify(null);
            SetState(_state);
        }

        public void ShowUsage(int steps, PlanUse plan)
        {
            string used = plan.Describe();
            _usage.Text = plan.Short();
            _usage.ToolTip = used.Length == 0 ? null : used + ".";
        }

        /// <param name="app">Where it was done.</param>
        public void AddStep(string text, string app = "")
        {
            // The Start menu and its like are only the way to somewhere.
            _places.Did(text, app.StartsWith("the ") || app.StartsWith("Windows") ? "" : app);
        }
        public void AddNotice(string text) { _places.Did(text); }

        /// <param name="text">Null if there is nothing to say, apart from a game that is in the way.</param>
        public void Notify(string text)
        {
            text = text ?? _game;
            _noticeText.Text = text ?? "";
            Ui.Show(_notice, !string.IsNullOrEmpty(text));
        }

        /// <param name="text">Goes into the box, to be changed there. Null leaves the box as it is.</param>
        public void ComeForward(string text = null)
        {
            if (!Window.IsVisible) Window.Show();
            if (Window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(Window);
            ShowSettings(false);
            Window.Activate();
            Write(text ?? _instruction.Text);
        }

        /// <summary>A task cannot start before the user has signed in.</summary>
        public void ShowSignIn(ClaudeStatus claude)
        {
            ComeForward();
            ShowSettings(true);
            ShowPlan(claude);
            _planStatus.BringIntoView();
        }

        // ----- voice -----

        public void ShowVoiceSettings()
        {
            ComeForward();
            ShowSettings(true);
            Ui.Get<FrameworkElement>(Window, "HowItListens").BringIntoView();
            _voiceButton.Focus();
        }

        /// <param name="part">How far a download has got, from 0 to 1.</param>
        /// <param name="what">What is being done just now.</param>
        public void ShowVoice(double part, string what)
        {
            bool busy = _c.Voice == VoiceState.Downloading;
            switch (_c.Voice)
            {
                case VoiceState.Missing:
                    _voiceStatus.Text = "To understand you, Glide needs a speech engine: " + SpeechFiles.Size + ". It then works on this PC without the internet. It understands English.";
                    break;
                case VoiceState.Downloading:
                    _voiceStatus.Text = (what ?? "Downloading") + "\u2026 " + (part * 100).ToString("0") + "%";
                    break;
                case VoiceState.Loading: _voiceStatus.Text = "Getting the speech engine ready\u2026"; break;
                case VoiceState.Ready: _voiceStatus.Text = "Your voice is understood on this PC. No sound leaves it, and none is stored." + (_c.Settings.KeepListening ? " The microphone stays open. After \u201Cthat\u2019s all\u201D it only listens for \u201CGlide\u201D." : ""); break;
                default: _voiceStatus.Text = _c.VoiceProblem; break;
            }
            _voiceStatus.SetResourceReference(TextBlock.ForegroundProperty, _c.Voice == VoiceState.Failed ? "Trouble" : "Quiet");
            _voiceDone = part;
            _voicePart.Width = Math.Max(8, part * _voiceProgress.ActualWidth);
            Ui.Show(_voiceProgress, busy);
            _voiceButton.Content = busy ? "Cancel" : _c.Voice == VoiceState.Failed ? "Download again" : "Download it";
            Ui.Show(_voiceButton, busy || _c.Voice == VoiceState.Missing || _c.Voice == VoiceState.Failed);
            Ui.Show(_tryVoice, _c.Voice == VoiceState.Ready);
        }

        private void TryVoice()
        {
            _voiceResult.Text = "Say a sentence. Nothing will be started.";
            Ui.Show(_voiceResult, true);
            _c.TryVoice((words, problem) => _voiceResult.Text = problem ?? (words == null ? "" : "I heard: \u201C" + words + "\u201D"));
        }

        // ----- settings -----

        public void ShowSettings(bool show)
        {
            if (show == _showsSettings) return;
            _showsSettings = show;
            if (show) foreach (Word w in _words) w.Refresh();
            _say.Visibility = show ? Visibility.Hidden : Visibility.Visible;
            Ui.Show(_settingsButton, !show);
            Ui.Show(_back, show);
            Ui.Show(_newTask, !show && !_places.IsEmpty && !_c.IsActive);
            _ground.InvalidateMeasure();
            if (show) _back.Focus(); else _instruction.Focus();
        }

        /// <summary>Asks Claude Code again whether it is ready, and shows the answer.</summary>
        private async void CheckPlan()
        {
            WaitForPlan("Checking\u2026");
            ShowPlan(await _c.CheckClaudeAsync());
        }

        public void ShowPlan(ClaudeStatus claude)
        {
            bool installed = claude.State != ClaudeState.Missing && claude.State != ClaudeState.TooOld;
            _planStatus.Text = claude.Message;
            _signIn.Content = claude.IsReady ? "Switch account" : "Sign _in";
            _signIn.Style = (Style)Application.Current.Resources[claude.IsReady ? typeof(Button) : (object)"Main"];
            _signIn.IsEnabled = installed;
            _signOut.IsEnabled = _checkPlan.IsEnabled = true;
            Ui.Show(_signOut, claude.IsReady);
            Ui.Show(Ui.Get<Button>(Window, "InstallButton"), !installed);
        }

        private void WaitForPlan(string text)
        {
            _planStatus.Text = text;
            _signIn.IsEnabled = _signOut.IsEnabled = _checkPlan.IsEnabled = false;
        }

        /// <summary>A running task belongs to the account it began with.</summary>
        private bool MayChangeAccount()
        {
            if (_c.IsActive) _planStatus.Text = "Stop the running task first.";
            return !_c.IsActive;
        }

        private async void SignIn()
        {
            if (!MayChangeAccount()) return;
            WaitForPlan("Claude Code opens your browser. Sign in there with the account that has your plan. A small window shows how it is going and closes when you are done. If the browser shows you a code, paste it into that window and nowhere else.");
            Reset(); // Another account must not get the conversation so far.
            try { await _c.SignInAsync(); }
            catch (Exception) { _planStatus.Text = "Windows did not let the sign-in start."; _signIn.IsEnabled = _checkPlan.IsEnabled = true; return; }
            CheckPlan();
        }

        private async void SignOut()
        {
            if (!MayChangeAccount() || MessageBox.Show(Window, "Sign Claude Code out on this PC? If you also use it outside Glide, for example in a terminal, it is signed out there too.", "Glide", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            WaitForPlan("Signing out\u2026");
            Reset();
            await _c.SignOutAsync();
            CheckPlan();
        }

        private Word About(string name, Func<string> sum = null)
        {
            var w = sum == null ? new Word(name) : new Word(name, sum);
            w.Changed = Save;
            _words.Add(w);
            return w;
        }

        /// <summary>One of several numbers. One that was set by hand in the file is in the list as well.</summary>
        private Word Number(string name, string unit, Func<int> now, Action<int> set, params int[] all)
        {
            Word w = About(name);
            foreach (int n in all.Concat(new[] { now() }).Distinct().OrderBy(n => n)) { int v = n; w.Or(v + " " + unit + (v == 1 ? "" : "s"), () => now() == v, () => set(v)); }
            return w;
        }

        private void WireSettings()
        {
            Settings s = _c.Settings;
            Word ask = About("When Glide asks you")
                .Or("never asks", () => !s.PreviewOnly && s.Ask == ApprovalMode.Never, () => { s.PreviewOnly = false; s.Ask = ApprovalMode.Never; })
                .Or("asks about anything unrequested", () => !s.PreviewOnly && s.Ask == ApprovalMode.Unasked, () => { s.PreviewOnly = false; s.Ask = ApprovalMode.Unasked; }, "Asks before it pays or does something you did not ask for")
                .Or("asks before consequences", () => !s.PreviewOnly && s.Ask == ApprovalMode.Consequential, () => { s.PreviewOnly = false; s.Ask = ApprovalMode.Consequential; }, "Asks before anything with consequences, such as sending or deleting")
                .Or("asks before every step", () => !s.PreviewOnly && s.Ask == ApprovalMode.Everything, () => { s.PreviewOnly = false; s.Ask = ApprovalMode.Everything; })
                .Or("only shows the first step", () => s.PreviewOnly, () => s.PreviewOnly = true, "Only shows the first step and carries out nothing");
            Word model = About("Model")
                .Or("Claude Sonnet 5.6", () => s.Model == ClaudeOptions.Sonnet, () => s.Model = ClaudeOptions.Sonnet, "Claude Sonnet 5.6, quicker and easier on your plan")
                .Or("Claude Opus 5.6", () => s.Model == ClaudeOptions.Opus, () => s.Model = ClaudeOptions.Opus, "Claude Opus 5.6, for difficult tasks");
            Word effort = About("How long Claude thinks")
                .Or("only briefly", () => s.Effort == "low", () => s.Effort = "low", "Only briefly, the fastest")
                .Or("as long as usual", () => s.Effort == "medium", () => s.Effort = "medium")
                .Or("thoroughly", () => s.Effort == "high", () => s.Effort = "high", "Thoroughly, the most careful");
            Word hands = About("What Glide may use", () =>
                {
                    var on = new List<string>();
                    if (s.AllowMouse) on.Add("the mouse");
                    if (s.AllowKeyboard) on.Add("the keyboard");
                    if (s.AllowScroll) on.Add("scrolling");
                    return on.Count == 0 ? "nothing, only look" : on.Count == 1 ? on[0] : string.Join(", ", on.Take(on.Count - 1)) + " and " + on.Last();
                })
                .Or("the mouse", () => s.AllowMouse, () => s.AllowMouse = !s.AllowMouse)
                .Or("the keyboard", () => s.AllowKeyboard, () => s.AllowKeyboard = !s.AllowKeyboard)
                .Or("scrolling", () => s.AllowScroll, () => s.AllowScroll = !s.AllowScroll);
            Word steps = Number("Most steps for one task", "step", () => s.MaxSteps, v => s.MaxSteps = v, 10, 20, 40, 80, 150);
            Word minutes = Number("Longest time for one task", "minute", () => s.MaxMinutes, v => s.MaxMinutes = v, 5, 15, 30, 60);
            Word detail = About("Pictures for Claude")
                .Or("in full detail", () => s.LongEdge == 1920, () => s.LongEdge = 1920)
                .Or("a little smaller", () => s.LongEdge != 1920, () => s.LongEdge = 1280, "A little smaller, which uses less of your plan");
            Fill("HowItWorks", new Sentence("Glide does what you say and {0}.", ask), new Sentence("It uses {0} and thinks {1}.", model, effort), new Sentence("It may use {0}.", hands),
                new Sentence("A task ends after {0} or {1}.", steps, minutes), new Sentence("Claude gets the pictures {0}.", detail));

            Word key = About("Key to speak")
                .Or("Ctrl+Alt+Space", () => !s.TalkWithCtrlSpace, () => s.TalkWithCtrlSpace = false)
                .Or("Ctrl+Space", () => s.TalkWithCtrlSpace, () => s.TalkWithCtrlSpace = true);
            Word begin = About("When a spoken task starts")
                .Or("as soon as you finish", () => s.RunAfterSpeech, () => s.RunAfterSpeech = true)
                .Or("when you say \u201Cgo\u201D", () => !s.RunAfterSpeech, () => s.RunAfterSpeech = false, "When you say \u201Cgo\u201D or press Go");
            Word after = About("What the microphone does afterwards")
                .Or("keeps listening", () => s.KeepListening, () => { s.KeepListening = true; s.ListenForStop = false; }, "Keeps listening. After \u201Cthat\u2019s all\u201D it waits until you say \u201CGlide\u201D")
                .Or("only listens for \u201Cstop\u201D", () => !s.KeepListening && s.ListenForStop, () => { s.KeepListening = false; s.ListenForStop = true; }, "Only listens for \u201Cstop\u201D and \u201Cpause\u201D while it works")
                .Or("closes the microphone", () => !s.KeepListening && !s.ListenForStop, () => s.KeepListening = s.ListenForStop = false);
            Fill("HowItListens", new Sentence("Press {0} anywhere and speak.", key), new Sentence("The task starts {0}.", begin), new Sentence("Then Glide {0}.", after));
            key.Changed += ShowTalkKey;
            after.Changed += () => ShowVoice(_voiceDone, null);
            ShowTalkKey();

            Word look = About("How this window looks")
                .Or("like the rest of Windows", () => s.Look == Look.Windows, () => Wear(Look.Windows))
                .Or("light", () => s.Look == Look.Light, () => Wear(Look.Light))
                .Or("dark", () => s.Look == Look.Dark, () => Wear(Look.Dark));
            Word start = About("What Glide starts with")
                .Or("listening right away", () => !s.StartWithWindow, () => s.StartWithWindow = false)
                .Or("opening this window", () => s.StartWithWindow, () => s.StartWithWindow = true);
            Word place = About("Where Glide is")
                .Or("at the bottom", () => s.Place == Settings.Bottom, () => s.Place = Settings.Bottom)
                .Or("in the bottom right corner", () => s.Place == Settings.Right, () => s.Place = Settings.Right)
                .Or("at the top", () => s.Place == Settings.Top, () => s.Place = Settings.Top);
            Fill("HowItLooks", new Sentence("Glide starts by {0}.", start), new Sentence("You find it {0} of the screen.", place), new Sentence("This window looks {0}.", look));
            Ui.Get<Button>(Window, "QuitButton").Click += delegate { _c.Quit(); };
            _voiceProgress.SizeChanged += delegate { _voicePart.Width = Math.Max(8, _voiceDone * _voiceProgress.ActualWidth); };
            _voiceButton.Click += delegate { if (_c.Voice == VoiceState.Downloading) _c.CancelDownload(); else _c.DownloadVoice(); };
            _tryVoice.Click += delegate { TryVoice(); };
            Ui.Get<Button>(Window, "LicenceButton").Click += delegate { Process.Start("https://www.nvidia.com/en-us/agreements/enterprise-software/nvidia-open-model-license/"); };

            _signIn.Click += delegate { SignIn(); };
            _signOut.Click += delegate { SignOut(); };
            _checkPlan.Click += delegate { CheckPlan(); };
            Ui.Get<Button>(Window, "InstallButton").Click += delegate { Process.Start("https://code.claude.com/docs/en/setup"); };
            Ui.Get<Button>(Window, "PrivacyButton").Click += delegate { Process.Start("https://claude.ai/settings/data-privacy-controls"); };
            Ui.Get<Button>(Window, "OpenLogButton").Click += delegate
            {
                string folder = System.IO.Path.Combine(_c.DataFolder, "log");
                Directory.CreateDirectory(folder);
                Process.Start("explorer.exe", "\"" + folder + "\"");
            };
        }

        private void Fill(string part, params Sentence[] sentences)
        {
            var box = Ui.Get<StackPanel>(Window, part);
            foreach (Sentence t in sentences) { t.Margin = new Thickness(0, box.Children.Count == 0 ? 0 : 6, 0, 0); box.Children.Add(t); }
        }

        private void Wear(string look) { _c.Settings.Look = look; Look.Use(look); foreach (Word w in _words) w.Refresh(); }

        private void Save() { _c.SaveSettings(); }

        private void ShowTalkKey()
        {
            _talk.ToolTip = "Speak (" + _c.TalkKey + ")";
            Ui.Get<TextBlock>(Window, "TalkKeyHint").Text = "Tap " + _c.TalkKey + " in any app and speak, or type it below.";
        }
    }
}
