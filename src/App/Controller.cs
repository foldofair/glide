using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Glide.Core;

namespace Glide.App
{
    /// <summary>What there is to understand speech with.</summary>
    public enum VoiceState { Missing, Downloading, Loading, Ready, Failed }

    /// <summary>
    /// Connects the windows, the microphone, the input monitor and the task loop. The loop runs on a background
    /// thread and reports here; everything visible happens on the UI thread, and all of the bar in <see cref="Render"/>.
    /// </summary>
    public sealed class Controller : ISessionUi
    {
        private const int ApproveDelayMs = 500;
        /// <summary>A click in between is over sooner than this. Only a longer wait for the user is worth a word.</summary>
        private const int TellMs = 1100;
        /// <summary>Until this long after a task, "stop" is still about the task. Later it is about the music or the video that is playing.</summary>
        private const int JustEndedMs = 5000;
        /// <summary>How long an instruction waits for a game to be closed.</summary>
        private const int WaitForGameMs = 120000;
        /// <summary>How long the anti-cheat software may take to let go once the game is closed.</summary>
        private const int LetGoMs = 10000;
        /// <summary>After so long without a word, Glide gets out of the way of a film. It goes on listening.</summary>
        private const int OpenEarMs = 120000;
        private const string LetGo = "Glide goes on as soon as you let go of the mouse and keyboard. Esc keeps it paused.";
        private const string Writing = "Glide goes on as soon as you have sent your message or left its window.";

        public readonly string DataFolder;
        public readonly Settings Settings;
        /// <summary>Tests put their own stand-ins here.</summary>
        public Func<ClaudeCode> FindClaude = ClaudeCode.Find;
        public Func<ISound> OpenMicrophone = () => new Microphone();
        public Func<ProtectedGame> FindGame = ProtectedGame.Find;
        public Func<bool> FullScreen = Native.IsFullScreen;
        public string SpeechFolder;
        public readonly SafeLog Log;
        /// <summary>What the user has asked Glide to keep.</summary>
        public readonly Notebook Notebook;
        private readonly Dispatcher _ui;
        private readonly InputMonitor _monitor = new InputMonitor();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private MainWindow _main;
        private IntPtr _mainHandle;
        private ControlBar _bar;
        private Tray _tray;
        /// <summary>The user wants Glide to end, not only its window to go. / They know where it is without the window.</summary>
        private bool _quitting, _told;
        public ControlBar Bar { get { return _bar; } }

        /// <summary>What Claude has written and drawn on top of the screen. It stays after the task.</summary>
        private Board _board;
        private ScreenWriting _writing;
        private readonly DispatcherTimer _boardTime;
        private bool _monitorStarted;

        // One task at a time.
        private RunControl _control;
        private AgentSession _session;
        /// <summary>True while Claude Code is being started for a task that is about to begin.</summary>
        private volatile bool _beginning;
        /// <summary>What it is about, and what the user has added since. Empty if they have changed their mind.</summary>
        private readonly List<UserNote> _next = new List<UserNote>();
        /// <summary>Claude, with the conversation so far. Null until there is one.</summary>
        private ClaudeCodeModel _claude;
        private readonly Pasteboard _pasteboard = new Pasteboard();
        /// <summary>What the user has asked for in this conversation.</summary>
        private Wishes _wishes = new Wishes();
        private bool _conversation;
        private LiveView _live;
        private AgentState _state = AgentState.Ready;
        private string _detail = "";
        /// <summary>What the task itself last reported, to go back to after a pause.</summary>
        private volatile AgentState _loopState = AgentState.Ready;
        private string _loopDetail = "";
        private int _steps;
        /// <summary>The last instruction was spoken, so the user is not at the main window.</summary>
        private bool _spoken;
        /// <summary>How often in a row something was said that was not meant for Glide.</summary>
        private int _overheard;
        /// <summary>The user has talked to Glide and has not sent it away since. So while it does nothing else, it listens for its name.</summary>
        private bool _onCall;
        /// <summary>What is wrong with the microphone. The user knows it already, so trying again goes on quietly.</summary>
        private string _problem;
        /// <summary>When something was last said, or could have been.</summary>
        private long _lastWord;
        private PcSurroundings _around;
        private long _endedAt = -JustEndedMs;
        private PlanUse _plan = new PlanUse();
        private volatile TaskCompletionSource<ApprovalAnswer> _ask;
        private ApprovalRequest _request;
        private long _askShownAt;

        // The end of a task, shown in the bar for a while.
        private string _answer;
        private AgentState _answerState;
        private readonly DispatcherTimer _answerTime;
        /// <summary>The user has sent the small dot away. It comes back with the next instruction.</summary>
        private bool _hidden;
        private readonly DispatcherTimer _restTime;
        /// <summary>What Glide is doing, in Claude's words if there are any. It stays for a moment after the step.</summary>
        private string _doing;
        private readonly DispatcherTimer _doingTime;

        // Voice.
        private readonly Dictation _dictation, _ears;
        private readonly DispatcherTimer _levelTime;
        private volatile Task<SpeechEngine> _engine;
        private CancellationTokenSource _download;
        /// <summary>The words so far while the user is speaking, else null.</summary>
        private volatile string _words;
        /// <summary>The microphone is open. / The talk key was pressed to say that this was all.</summary>
        private bool _open, _finishing;
        /// <summary>Words that wait for the user's word that they are right, and why.</summary>
        private volatile string _pending;
        private string _pendingWhy;
        /// <summary>The task is only held up because the user is speaking, and goes on by itself afterwards.</summary>
        private bool _heldByVoice;
        private Action<string, string> _trial;

        // A game that keeps Glide from using the mouse and the keyboard.
        private readonly DispatcherTimer _gameTime;
        /// <summary>What the user has asked for. It begins as soon as the game is closed.</summary>
        private string _waiting, _waitingFor;
        private bool _waitingUnclear;
        private long _waitingUntil;
        /// <summary>When the game was closed, or 0 while it is open.</summary>
        private long _gameClosedAt;

        public VoiceState Voice { get; private set; }
        public string VoiceProblem { get; private set; }

        public Controller(string dataFolder)
        {
            DataFolder = dataFolder;
            Settings = Settings.Load(SettingsPath);
            Log = new SafeLog(Path.Combine(dataFolder, "log", "glide.log"));
            Notebook = new Notebook(Path.Combine(dataFolder, "notes.txt"));
            _ui = Dispatcher.CurrentDispatcher;
            SpeechFolder = Path.Combine(dataFolder, "speech");
            _dictation = new Dictation(Engine, () => OpenMicrophone());
            _ears = new Dictation(Engine, () => OpenMicrophone()) { StaysOn = true };
            _answerTime = new DispatcherTimer(DispatcherPriority.Normal, _ui) { Interval = TimeSpan.FromMilliseconds(250) };
            _levelTime = new DispatcherTimer(DispatcherPriority.Render, _ui) { Interval = TimeSpan.FromMilliseconds(16) };
            _doingTime = new DispatcherTimer(DispatcherPriority.Normal, _ui) { Interval = TimeSpan.FromMilliseconds(900) };
            _boardTime = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(200) };
            _gameTime = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromSeconds(1) };
            _restTime = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromSeconds(1) };
        }

        private string SettingsPath { get { return Path.Combine(DataFolder, "settings.json"); } }
        /// <summary>Where Claude Code works. It gets nothing to read there and leaves nothing of a task behind.</summary>
        private string ClaudeFolder { get { return Path.Combine(DataFolder, "claude-code"); } }
        public bool IsActive { get { return _control != null; } }
        public string TalkKey { get { return Settings.TalkWithCtrlSpace ? "Ctrl+Space" : "Ctrl+Alt+Space"; } }

        public void Open()
        {
            _main = new MainWindow(this);
            _bar = new ControlBar { Place = Settings.Place };
            _writing = new ScreenWriting(_bar.ToFront);
            _board = new Board(_writing);
            _bar.Pause.Click += delegate { Pause("Paused by you."); };
            _bar.Resume.Click += delegate { Resume(); };
            _bar.Stop.Click += delegate { Stop(); };
            _bar.Approve.Click += delegate { Answer(ApprovalAnswer.Approve); };
            _bar.Decline.Click += delegate { Answer(ApprovalAnswer.Decline); };
            _bar.Close.Click += delegate { OnClose(); };
            _bar.OpenGlide.Click += delegate { OpenMain(); };
            _bar.Speak.Click += delegate { ToggleTalk(); };
            _bar.Speak.ToolTip = "Speak (" + TalkKey + ")";
            _bar.Go.Click += delegate { UsePending(); };
            _bar.Again.Click += delegate { StartListening(false); };
            _bar.Message.Click += delegate { OpenMain(); };
            _bar.Edit.Click += delegate { OpenMain(); };

            // These run inside the Windows input hook, so they only set flags and return at once.
            _monitor.Rules.Takeover = hand =>
            {
                RunControl c = _control;
                if (c == null) return;
                if (_loopState == AgentState.Checking) c.Touched();
                else c.Pause(hand == HandOn.Mouse ? "You are using the mouse." : "You are using the keyboard.", PauseKind.Hands);
            };
            _monitor.Rules.HoldRequested = () =>
            {
                RunControl c = _control;
                if (c == null || _ask != null || _loopState == AgentState.Checking || c.IsStopped || c.IsPaused && !c.IsPassing) return false;
                c.Pause("You pressed Esc.");
                return true;
            };
            _monitor.Rules.StopRequested = Stop;
            _monitor.Rules.HotkeyPressed = OnHotkey;
            _monitor.Rules.TalkReleased = held => Post(() => OnTalkReleased(held));
            _monitor.Rules.Dismiss = OnEsc;
            _monitor.Rules.Scrolled = () => { if (_marked) Post(OnScrolled); };
            _monitor.Rules.TalkWithCtrlSpace = Settings.TalkWithCtrlSpace;
            _monitorStarted = _monitor.Start();

            _dictation.KeepOpen = () => _dictation.MoreMs == OpenEarMs;
            _dictation.LookAround = () => _around = new PcSurroundings();
            _dictation.CountsAnyway = CountsAnyway;
            _ears.LookAround = () => new PcSurroundings();
            _dictation.Opened += () => Post(() => { _open = true; _problem = null; if (_dictation.IsOpen) _bar.SetMicrophone(true, 0); Render(); });
            _dictation.Heard += words => Post(() => OnHeard(words));
            _dictation.Said += t => Post(() => OnSaid(t));
            _dictation.Settled += () => Post(OnSettled);
            _dictation.Ended += problem => Post(() => OnListeningEnded(problem));
            _ears.Said += t => Post(() => OnRemark(t));
            _answerTime.Tick += delegate { OnAnswerTime(); };
            _boardTime.Tick += delegate { _writing.Visible = _writing.StillBelongs(_board.Items); _writing.StayOnTop(); };
            _gameTime.Tick += delegate { OnGameTime(); };
            _restTime.Tick += delegate { OnRestTime(); };
            _doingTime.Tick += delegate { _doingTime.Stop(); _doing = null; if (IsActive) Render(); };
            _levelTime.Tick += delegate { _bar.SetMicrophone(_dictation.IsListening, _dictation.Level); if (!_dictation.IsListening) _levelTime.Stop(); };

            _main.Window.StateChanged += delegate { Render(); };
            _main.Window.Closing += (s, e) => { if (_quitting) { Stop(); return; } e.Cancel = true; PutWindowAway(); };
            Application.Current.SessionEnding += delegate { _quitting = true; };
            _main.Window.Closed += delegate
            {
                if (_tray != null) _tray.Dispose();
                _gameTime.Stop();
                _restTime.Stop();
                NewConversation();
                _dictation.Dispose();
                _ears.Dispose();
                if (_download != null) _download.Cancel();
                ReleaseLive();
                _bar.Window.Close();
                _monitor.Dispose();
                Application.Current.Shutdown();
            };
            // All it takes to begin is to say something. The window only comes if that is not possible yet, or if somebody wants it.
            bool window = Settings.StartWithWindow || !SpeechFiles.AreIn(SpeechFolder);
            _mainHandle = new WindowInteropHelper(_main.Window).EnsureHandle();
            if (window) _main.Window.Show();
            _bar.Open(MonitorFor(null, !window));
            Render();
            LoadVoice();
            Log.Event("app_start", "input_monitor", _monitorStarted, "game_open", GameInTheWay() != null);
            if (!window) { StartListening(false); CheckSignIn(); }
            _ui.BeginInvoke(new Action(() => { if (!_quitting) _tray = new Tray(Call, OpenMain, OpenNotes, Quit); }), DispatcherPriority.Background);
        }

        /// <summary>Glide was started once more, or its icon was pressed: it listens.</summary>
        public void Call() { if (_words == null && !_quitting) StartListening(false); }

        /// <summary>Glide has been started once more. If a new version is waiting, this is the moment for it.</summary>
        public void CallAgain()
        {
            if (!NewVersion.IsWaiting || IsActive || _beginning || _quitting) { Call(); return; }
            Log.Event("new_version");
            NewVersion.StartAgain();
            Quit();
        }

        /// <summary>Shows the notes in the user's own editor.</summary>
        private void OpenNotes()
        {
            if (File.Exists(Notebook.File)) Process.Start("notepad.exe", "\"" + Notebook.File + "\"");
            else ShowAnswer(AgentState.Finished, "There are no notes yet. Say \u201Cnote down\u201D and what you want to keep.");
        }

        public void Quit()
        {
            if (_quitting) return;
            _quitting = true;
            _main.Window.Close();
        }

        /// <summary>The cross of the window only closes the window. Glide itself is what is at the edge of the screen.</summary>
        private void PutWindowAway()
        {
            _main.ShowSettings(false);
            _main.Window.Hide();
            if (_told || !IsResting && !IsAwake) return;
            _told = true;
            ShowAnswer(AgentState.Finished, "I\u2019m still here. Quit me from my icon next to the clock.");
        }

        /// <summary>Without a sign-in nothing can be done, so that comes before the first instruction.</summary>
        private async void CheckSignIn()
        {
            ClaudeCodeModel claude = Claude();
            try { await claude.Prepare(); }
            catch (Exception) { return; } // The first task says what is wrong.
            if (claude != _claude || IsActive || _beginning || claude.Status == null || claude.Status.IsReady) return;
            CloseBar();
            _main.ShowSignIn(claude.Status);
        }

        private void Post(Action a) { _ui.BeginInvoke(a); }

        public void SaveSettings()
        {
            _monitor.Rules.TalkWithCtrlSpace = Settings.TalkWithCtrlSpace;
            _bar.Speak.ToolTip = "Speak (" + TalkKey + ")";
            _bar.Place = Settings.Place;
            bool on = Settings.KeepListening;
            if (!on || _words != null && _trial == null) { _onCall = on; StayOpen(on); }
            if (!on && _words == null) _dictation.Cancel();
            try { Settings.Save(SettingsPath); }
            catch (IOException) { _main.Notify("The settings could not be saved."); }
            catch (UnauthorizedAccessException) { _main.Notify("The settings could not be saved."); }
        }

        // ----- the sign-in, which Claude Code handles and keeps -----

        public Task<ClaudeStatus> CheckClaudeAsync() { return Task.Run(() => ClaudeCode.Check(FindClaude(), ClaudeFolder)); }

        /// <summary>Lets Claude Code sign the user in, in a window of its own and the browser. Ends when that window closes.</summary>
        public Task SignInAsync()
        {
            return Task.Run(delegate
            {
                ClaudeCode program = FindClaude();
                if (program == null) return;
                using (Process p = program.StartSignIn(ClaudeFolder)) p.WaitForExit();
            });
        }

        public Task SignOutAsync()
        {
            return Task.Run(delegate
            {
                ClaudeCode program = FindClaude();
                if (program != null) program.SignOut(ClaudeFolder);
            });
        }

        private ClaudeCodeModel Claude()
        {
            var options = new ClaudeOptions { Model = Settings.Model, Effort = Settings.Effort };
            if (_claude != null) _claude.Use(options);
            else _claude = new ClaudeCodeModel(ClaudeFolder, options, FindClaude) { Notice = OnNotice, Progress = OnProgress, Plan = OnPlan, Notebook = Notebook };
            return _claude;
        }

        /// <summary>The user is about to ask for something, so Claude Code can already start. Nothing is sent yet.</summary>
        public void GetReady() { if (!IsActive && !_beginning) Claude().Prepare(); }

        // ----- starting and steering a task -----

        /// <summary>
        /// Returns null if the task started, or a sentence saying why it did not. The sentence is empty if the user has
        /// to sign in first, which the main window then shows. Whatever goes wrong ends up in that sentence and in the log.
        /// </summary>
        public Task<string> StartAsync(string instruction, AppWindow scope, bool spoken) { return StartAsync(new UserNote { Text = instruction, Spoken = spoken }, scope); }

        private async Task<string> StartAsync(UserNote wish, AppWindow scope)
        {
            try { return await BeginAsync(wish, scope); }
            catch (Exception e)
            {
                var known = e as AssistantException; // Its message is meant for the user.
                Log.Event("cannot_start", "type", e.GetType().Name, "kind", known == null ? null : known.Kind, "at", e.TargetSite == null ? "" : e.TargetSite.Name);
                return known != null ? known.Message : "That did not start (" + e.GetType().Name + "). Try again.";
            }
        }

        private async Task<string> BeginAsync(UserNote wish, AppWindow scope)
        {
            string problem = CannotStart();
            if (problem != null) return problem;
            _next.Clear();
            _next.Add(wish);
            ClaudeCodeModel claude = Claude();
            if (claude.Status == null || !claude.Status.IsReady)
            {
                _beginning = true;
                Render();
                try { await claude.Prepare(); } finally { _beginning = false; }
                if (_next.Count == 0) { Render(); return ""; }
                if (claude != _claude || IsActive) return "That did not start. Try again.";
                if (claude.Status != null && !claude.Status.IsReady)
                {
                    Log.Event("cannot_start", "kind", "claude_code_" + claude.Status.State);
                    Render();
                    _main.ShowSignIn(claude.Status);
                    return "";
                }
            }
            _conversation = true;
            // Whatever the user has added in the meantime belongs to it.
            var all = new UserNote { Text = string.Join("\n", _next.Select(n => n.Text)), Spoken = _next.Any(n => n.Spoken), Unclear = _next.Any(n => n.Unclear) };
            Run(all, scope, claude, MonitorFor(scope, all.Spoken));
            return null;
        }

        public string StartDemo()
        {
            string problem = CannotStart();
            if (problem != null) return problem;
            AppWindow window = OpenSandbox();
            if (window == null) return "The practice window did not open. Build the app again with build.cmd.";
            NewConversation(); // The script's messages must never be mixed into a real conversation.
            RectI monitor = MonitorFor(window, false);
            var positions = new ScreenCapture(monitor, window, Settings.LongEdge);
            var model = new DemoModel(delegate(string id)
            {
                PointI? p = DemoModel.LocateInSandbox(window.Handle, id);
                return p == null ? (PointI?)null : positions.Capture().Mapper.ToImage(p.Value);
            }, 900);
            Run(new UserNote { Text = DemoModel.Instruction }, window, model, monitor);
            return null;
        }

        private string CannotStart()
        {
            if (IsActive || _beginning) return "A task is already running.";
            AssistantException problem = InputProblem();
            if (problem == null) return null;
            Log.Event("cannot_start", "kind", problem.Kind);
            return problem.Message;
        }

        // ----- whether the mouse and the keyboard can be used at all -----

        /// <summary>Null if Windows takes input from Glide and the user can take over at any moment. Nothing starts otherwise.</summary>
        private AssistantException InputProblem()
        {
            ProtectedGame game = GameInTheWay();
            if (game != null) return new AssistantException(game.Problem, "game_open");
            try { if (_monitorStarted && _monitor.IsListening()) return null; }
            catch (AssistantException e) { return e; }
            return new AssistantException("Windows did not let Glide see your mouse and keyboard, so Esc could not stop a task. Restart Glide and try again.", "not_watching");
        }

        /// <summary>The game that keeps Glide from working, or null. The main window says so for as long as it is open.</summary>
        private ProtectedGame GameInTheWay()
        {
            ProtectedGame game = FindGame();
            _main.ShowGame(game == null ? null : game.Problem);
            if (game != null) _gameTime.Start();
            return game;
        }

        /// <summary>Keeps what the user has asked for until the game is closed.</summary>
        private void WaitFor(ProtectedGame game, UserNote wish)
        {
            Log.Event("waiting", "kind", "game_open");
            _waitingUnclear = wish.Unclear || _waiting != null && _waitingUnclear;
            _waiting = _waiting == null ? wish.Text : _waiting + "\n" + wish.Text;
            _waitingFor = game.Name;
            _waitingUntil = _clock.ElapsedMilliseconds + WaitForGameMs;
            ReleaseLive();
            Render();
        }

        private void OnGameTime()
        {
            long now = _clock.ElapsedMilliseconds;
            bool open = GameInTheWay() != null;
            if (open) _gameClosedAt = 0; else if (_gameClosedAt == 0) _gameClosedAt = now;
            _gameTime.IsEnabled = open || _waiting != null;
            // The user may be saying something else by now. Those words count then.
            if (_waiting == null || _beginning || _words != null) return;
            // Nobody wants something to begin long after they have asked for it.
            if (open && now > _waitingUntil) { _waiting = null; Render(); }
            if (open || now - _gameClosedAt < LetGoMs && InputProblem() != null) return;
            string text = _waiting;
            _waiting = null;
            Use(text, _waitingUnclear); // If something is still in the way, this says so.
        }

        /// <summary>
        /// "Whole screen" means one monitor: the one with the chosen window, else the one this app is on, or for a spoken
        /// instruction the one the user is working on.
        /// </summary>
        private RectI MonitorFor(AppWindow scope, bool spoken)
        {
            IntPtr window = scope != null ? scope.Handle : spoken ? Native.GetForegroundWindow() : new WindowInteropHelper(_main.Window).Handle;
            return window == IntPtr.Zero ? ScreenCapture.Monitors()[0] : ScreenCapture.MonitorOf(window);
        }

        private LiveView Live(RectI monitor)
        {
            if (_live != null && !_live.Monitor.Equals(monitor)) ReleaseLive();
            if (_live == null) _live = new LiveView(monitor);
            _live.Relaxed = false; // Until there is nothing to do any more, see Render.
            return _live;
        }

        /// <summary>The screen is only watched while Glide listens or works.</summary>
        private void ReleaseLive()
        {
            LiveView live = _live;
            _live = null;
            if (live != null) Task.Run(() => live.Dispose());
        }

        private void Run(UserNote wish, AppWindow scope, IAssistantModel model, RectI monitor)
        {
            var control = new RunControl();
            var policy = new SafetyPolicy(new PolicyOptions
            {
                Mode = Settings.Ask,
                AllowMouse = Settings.AllowMouse, AllowKeyboard = Settings.AllowKeyboard, AllowScroll = Settings.AllowScroll,
                ScopeWindow = scope == null ? IntPtr.Zero : scope.Handle, ScopeProcessId = scope == null ? 0 : scope.ProcessId, ScopeProcessName = scope == null ? "" : scope.ProcessName
            }, _wishes);
            _control = control;
            _steps = 0;
            _answer = null;
            _waiting = null;
            _spoken = wish.Spoken;
            _loopState = AgentState.Looking;
            _loopDetail = "";
            _doing = null;
            var hands = new InputExecutor(new SendInputDevice(_monitor.WheelIsReversed), _monitor.IsListening)
            {
                MouseStillFor = () => _monitor.MouseStillFor,
                Pasteboard = _pasteboard,
                Waiting = busy => Post(() => OnMouseBusy(control, busy))
            };
            _session = new AgentSession(model, new ScreenCapture(monitor, scope, Settings.LongEdge, Live(monitor)), new TargetInspector(), hands,
                policy, this, control, new SessionOptions { MaxSteps = Settings.MaxSteps, MaxMinutes = Settings.MaxMinutes, PreviewOnly = Settings.PreviewOnly }, Log) { Notebook = Notebook };
            control.Changed += () =>
            {
                if (control.IsPassing) GoOnWhenDone(control);
                Post(() => OnPauseChanged(control));
            };

            bool windowWasOpen = _main.Window.IsVisible && _main.Window.WindowState != WindowState.Minimized;
            _main.TaskStarted(wish.Text, wish.Spoken);
            _bar.Open(monitor);
            SetState(AgentState.Looking, "");
            if (scope != null) Native.SetForegroundWindow(scope.Handle);
            _main.Window.WindowState = WindowState.Minimized;
            _monitor.Rules.TaskActive = true;
            ListenForStop();

            AgentSession session = _session;
            Task.Run(() => session.RunAsync(wish.Text, wish.Spoken, wish.Unclear)).ContinueWith(t => Post(() =>
            {
                _ears.Cancel();
                _monitor.Rules.TaskActive = false;
                _control = null;
                _session = null;
                _request = null;
                _heldByVoice = false;
                _endedAt = _clock.ElapsedMilliseconds;
                _bar.Aim(null, null);
                _bar.Avoid(new PointI[0]);
                RunResult r = t.IsFaulted ? new RunResult { State = AgentState.Failed, Message = "Something went wrong, so the task was stopped." } : t.Result;
                bool notForMe = wish.Spoken && r.State == AgentState.Finished && r.Message.Trim().TrimEnd('.').Equals(ComputerTool.NotForMe.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
                if (notForMe) r.Message = "That did not sound as if it was meant for Glide, so nothing was done.";
                _overheard = notForMe ? _overheard + 1 : 0;
                // The user is talking to somebody else, and each of those sentences would cost a little of their plan.
                if (_overheard > 2 && _words == null) { _overheard = 0; Doze(); }
                _lastWord = _endedAt;
                IntPtr front = Native.GetForegroundWindow();
                _main.TaskEnded(r, TargetInfo.AppOf(front), front);
                // What the user added in the very last moment, when Claude had finished already, is the next task.
                List<UserNote> late = session.TakeUnread();
                bool more = late.Count > 0 && _conversation && r.State != AgentState.Stopped;
                if (more) foreach (UserNote note in late) Begin(note, scope);
                if (!IsActive && !_beginning && !IsAwake) ReleaseLive();
                if (more) return;
                // Back on the screen, but without taking the keyboard from whatever the user is doing. Whoever speaks is
                // looking at what has just been opened, and nobody wants it in front of what was just drawn on.
                if (_spoken || IsAwake || !_board.IsEmpty) windowWasOpen = false;
                if (notForMe) Render();
                else if (windowWasOpen) { Native.ShowWindow(_mainHandle, Native.SW_SHOWNOACTIVATE); Render(); }
                else ShowAnswer(r.State, r.Message);
            }));
        }

        /// <summary>Starts something that nobody is waiting for the start of. A problem is shown in the bar.</summary>
        private async void Begin(UserNote wish, AppWindow scope)
        {
            if (IsActive) { SendNote(wish.Text, wish.Spoken, wish.Unclear); return; }
            if (_beginning) { _next.Add(wish); return; }
            string problem = await StartAsync(wish, scope);
            if (!string.IsNullOrEmpty(problem)) ShowAnswer(AgentState.Failed, problem);
        }

        /// <summary>Gives Claude a message in the middle of a task, then carries on.</summary>
        public void SendNote(string text, bool spoken, bool unclear = false)
        {
            var s = _session;
            if (s == null) return;
            _spoken = spoken;
            _main.AddUser(text);
            s.AddUserNote(text, spoken, unclear);
            Resume();
        }

        public void NewConversation()
        {
            if (_claude != null) _claude.Dispose();
            _claude = null;
            _wishes = new Wishes();
            _conversation = false;
            _plan = new PlanUse();
            ClearBoard();
        }

        public void Pause(string reason) { var c = _control; if (c != null) c.Pause(reason); }

        public void Resume()
        {
            var c = _control;
            if (c == null) return;
            if (!_ui.CheckAccess()) { Post(Resume); return; }
            _heldByVoice = false;
            _pending = null;
            _main.Window.WindowState = WindowState.Minimized;
            if (_state == AgentState.Paused || _state == AgentState.Waiting) ShowWork();
            c.Resume();
            Render();
        }

        public void Stop()
        {
            var c = _control;
            if (c != null) c.Stop("Stopped by you.");
            else if (_beginning && _ui.CheckAccess()) { _next.Clear(); Render(); }
        }

        // ----- the user's own hands on the mouse and the keyboard -----

        /// <summary>A pause shows at once, even while waiting for Claude's reply. One for the user's hands only shows if it lasts.</summary>
        private void OnPauseChanged(RunControl control)
        {
            if (_control != control || control.IsStopped) return;
            if (control.IsPaused) _bar.Aim(null, null);
            if (_request != null) return;
            if (control.IsPaused) { if (control.Kind != PauseKind.Hands) SetState(AgentState.Paused, control.PauseReason); }
            else if (_state == AgentState.Paused || _state == AgentState.Waiting) ShowWork();
        }

        /// <summary>The user is doing something themselves. Once they are done, the task goes on without anybody having to press anything.</summary>
        private async void GoOnWhenDone(RunControl control)
        {
            int epoch = control.Epoch;
            bool password = control.Kind == PauseKind.Password;
            try
            {
                Task done = WhenDoneAsync(password, control.StopToken);
                if (!password && await Task.WhenAny(done, Task.Delay(TellMs, control.StopToken)).ConfigureAwait(false) != done)
                {
                    string why = Native.GetForegroundWindow() == _mainHandle ? Writing : LetGo;
                    Post(() => { if (_control == control && control.IsPaused && control.Kind == PauseKind.Hands && _request == null) SetState(AgentState.Waiting, why); });
                }
                await done.ConfigureAwait(false);
                control.GoOn(epoch);
            }
            catch (OperationCanceledException) { }
        }

        private async Task WhenDoneAsync(bool password, CancellationToken stop)
        {
            // While Glide's own window is in front, the user is writing something for it.
            do { await _monitor.WhenDoneAsync(password, stop).ConfigureAwait(false); password = false; } while (Native.GetForegroundWindow() == _mainHandle);
        }

        /// <summary>The next step needs the pointer while the user is moving it. Nothing is interrupted: the step follows once the mouse is still.</summary>
        private void OnMouseBusy(RunControl control, bool busy)
        {
            if (_control != control || control.IsPaused) return;
            if (busy) SetState(AgentState.Waiting, LetGo); else if (_state == AgentState.Waiting) ShowWork();
        }

        /// <summary>Back to what the task itself last reported.</summary>
        private void ShowWork()
        {
            bool held = _loopState == AgentState.Paused || _loopState == AgentState.Waiting;
            SetState(held ? AgentState.Looking : _loopState, held ? "" : _loopDetail);
        }

        // ----- keys, called inside the input hook -----

        private bool OnHotkey(Hotkey key)
        {
            switch (key)
            {
                case Hotkey.GoOn:
                    if (_ask != null) { Answer(ApprovalAnswer.Approve); return true; }
                    if (_pending != null) { Post(UsePending); return true; }
                    if (_control != null && _control.IsPaused) { Resume(); return true; }
                    return false;
                case Hotkey.Decline:
                    if (_ask != null) { Answer(ApprovalAnswer.Decline); return true; }
                    if (_pending != null) { Post(CloseBar); return true; }
                    return false;
                default:
                    // Pressed while the user is speaking, it ends that once it is let go. So whoever holds it may still go on.
                    Post(() => { _finishing = _words != null; StartListening(true); });
                    return true;
            }
        }

        private void OnTalkReleased(bool held) { if (held && _dictation.Patient) _dictation.Now(); else if (held) _dictation.Stop(); else if (_finishing) EndWords(); else _dictation.HandsFree(); }

        private bool OnEsc()
        {
            // What waits for a game to be closed stays: many games need Esc for that.
            if (_words != null || _pending != null) { Post(CloseBar); return true; }
            if (_beginning) { Post(Stop); return true; }
            // The microphone that is still open has a button of its own. Esc belongs to the app that the user is in.
            if (IsActive || !_drawn) return false;
            Post(() => { ClearBoard(); _answer = null; Render(); });
            return true;
        }

        // ----- writing on top of the screen -----

        /// <summary>For the input hook, which must not wait: whether there is anything, and whether any of it points at something below.</summary>
        private volatile bool _drawn, _marked;

        public string Draw(ComputerAction action, CoordinateMapper map)
        {
            string answer = null;
            ProtocolException problem = null;
            _ui.Invoke(new Action(() =>
            {
                try { answer = _board.Apply(action, map); }
                catch (ProtocolException e) { problem = e; }
                OnBoardChanged();
            }));
            if (problem != null) throw problem;
            return answer;
        }

        private void OnBoardChanged()
        {
            _drawn = !_board.IsEmpty;
            _marked = _board.PointsAtSomething;
            _boardTime.IsEnabled = _drawn;
            if (!_marked) _writing.Visible = true;
            _bar.KeepOff(_board.Items.Select(d => d.Box).ToArray());
        }

        private void ClearBoard()
        {
            if (_board == null || _board.IsEmpty) return;
            _board.Clear();
            OnBoardChanged();
        }

        /// <summary>Marks do not move with a page. Once it scrolls they would point at the wrong things.</summary>
        private void OnScrolled() { if (_board.PointsAtSomething && _writing.AreOverPointerOrFront(_board.Items)) ClearBoard(); }

        // ----- voice -----

        /// <summary>Waits for the engine if it is still being loaded. Called on the listening thread.</summary>
        private SpeechEngine Engine()
        {
            Task<SpeechEngine> t = _engine;
            if (t == null) throw new SpeechException("The speech engine is missing. Open Settings > Voice.");
            return t.GetAwaiter().GetResult();
        }

        private void SetVoice(VoiceState state, string problem = null)
        {
            Voice = state;
            VoiceProblem = problem;
            _main.ShowVoice(0, null);
        }

        private void LoadVoice()
        {
            if (!SpeechFiles.AreIn(SpeechFolder)) { SetVoice(VoiceState.Missing); return; }
            SetVoice(VoiceState.Loading);
            string folder = SpeechFolder;
            var engine = Task.Run(() => new SpeechEngine(folder));
            _engine = engine;
            engine.ContinueWith(t => Post(() =>
            {
                if (t.IsFaulted) _engine = null;
                SetVoice(t.IsFaulted ? VoiceState.Failed : VoiceState.Ready, t.IsFaulted ? t.Exception.GetBaseException().Message : null);
            }));
        }

        /// <summary>Fetches the speech engine after the user has asked for it in the settings.</summary>
        public async void DownloadVoice()
        {
            if (_download != null) return;
            _download = new CancellationTokenSource();
            CancellationToken stop = _download.Token;
            SetVoice(VoiceState.Downloading);
            string folder = SpeechFolder, problem = null;
            long last = 0;
            Action<string, double> progress = (what, part) =>
            {
                if (part < 1 && _clock.ElapsedMilliseconds - last < 100) return;
                last = _clock.ElapsedMilliseconds;
                Post(() => { if (Voice == VoiceState.Downloading) _main.ShowVoice(part, what); });
            };
            try { await Task.Run(() => SpeechFiles.Install(folder, progress, stop)); }
            catch (OperationCanceledException) { problem = ""; }
            catch (SpeechException e) { problem = e.Message; }
            _download = null;
            if (problem == null) LoadVoice();
            else if (problem.Length == 0) SetVoice(VoiceState.Missing);
            else SetVoice(VoiceState.Failed, problem);
        }

        public void CancelDownload() { if (_download != null) _download.Cancel(); }

        /// <summary>For the buttons: speak, or finish speaking.</summary>
        public void ToggleTalk()
        {
            if (_words != null) EndWords(); else StartListening(false);
        }

        /// <summary>The user does not want to wait for the pause. If nothing has been said, they do not want to say anything.</summary>
        private void EndWords()
        {
            if (!_dictation.Patient) _dictation.Stop();
            else if (string.IsNullOrEmpty(_words)) CloseBar();
            else _dictation.Now();
        }

        /// <summary>Lets the user see what is understood. Nothing is started, whatever they say.</summary>
        /// <param name="result">Gets the words, or a problem.</param>
        public void TryVoice(Action<string, string> result)
        {
            if (IsActive || _words != null) return;
            _trial = result;
            StartListening(false);
        }

        /// <summary>
        /// Listens from now on. After an instruction the microphone stays open for a moment. Pressing the key or the button
        /// then means the next instruction, never "that was all".
        /// </summary>
        private void StartListening(bool held)
        {
            if (_engine == null)
            {
                _trial = null;
                _main.ShowVoiceSettings();
                return;
            }
            _ears.Cancel();
            _dictation.OnlyByName = false;
            _problem = null;
            if (_trial == null) _onCall = Settings.KeepListening;
            _lastWord = _clock.ElapsedMilliseconds;
            StayOpen(Settings.KeepListening && _trial == null);
            // The microphone comes first, everything else can wait for a moment.
            bool open = _dictation.Start(held);
            if (_words != null) return;
            _open = open;
            _words = "";
            _pending = null;
            _answer = null;
            _hidden = false;
            _levelTime.Start();
            if (IsActive) HoldForVoice(); else Attend();
            Render();
        }

        /// <summary>Whether the microphone stays open after an instruction, or closes after a moment.</summary>
        private void StayOpen(bool on)
        {
            _dictation.Patient = on;
            _dictation.MoreMs = on ? OpenEarMs : 2500;
        }

        /// <summary>An instruction is about to come, so everything it will need can already start.</summary>
        private void Attend()
        {
            RectI monitor = MonitorFor(_trial != null ? null : _main.Scope, _trial == null);
            _bar.Open(monitor);
            if (_trial != null) return;
            if (GameInTheWay() == null) Live(monitor);
            GetReady();
        }

        /// <summary>
        /// The user is done for now. Glide makes itself small and watches nothing any more, but it still hears its name.
        /// If they have sent it away, or have chosen so in the settings, the microphone closes.
        /// </summary>
        private void Doze()
        {
            _words = null;
            if (!_onCall || _trial != null) { _dictation.Cancel(); return; }
            _ears.Cancel();
            StayOpen(true);
            _levelTime.Stop();
            _bar.SetMicrophone(_dictation.Doze(), 0);
            if (!IsActive && !_beginning) ReleaseLive();
        }

        /// <summary>The microphone is open, and not only for the name.</summary>
        private bool IsAwake { get { return _dictation.IsOpen && !_dictation.OnlyByName; } }

        /// <summary>While the user speaks, the task waits. A question does so anyway.</summary>
        private void HoldForVoice()
        {
            if (_ask != null || _heldByVoice) return;
            // The talk key is a key as well, so the task may already be waiting for the user's hands. That would have passed anyway.
            _heldByVoice = !_control.IsPaused || _control.IsPassing;
            Pause("Listening to you.");
        }

        /// <summary>Nobody has said anything yet. It goes on listening, but takes up less room.</summary>
        private void OnSettled()
        {
            if (_words != "" || !_dictation.IsOpen) return;
            _words = null;
            if (IsActive && _heldByVoice && _pending == null) Resume();
            Render();
        }

        private void OnHeard(string words)
        {
            if (!_dictation.IsListening || _dictation.OnlyByName) return;
            _lastWord = _clock.ElapsedMilliseconds;
            if (IsActive && _words == null && _pending == null) HoldForVoice(); // The user goes on speaking right after an instruction.
            bool begins = _words == null;
            _words = words;
            if (!begins) return; // The words themselves are not shown.
            _levelTime.Start();
            if (!IsActive && _live == null) Attend(); // It has been called by its name.
            Render();
        }

        /// <summary>What needs no name while a task runs: it holds the task up, or lets it go on after that.</summary>
        private bool CountsAnyway(string text)
        {
            RunControl control = _control;
            SpokenCommand c = SpokenCommands.In(text);
            return control != null && (c == SpokenCommand.Stop || c == SpokenCommand.Pause || c == SpokenCommand.GoOn && control.IsPaused && !control.IsPassing && _ask == null && _pending == null);
        }

        private void OnSaid(Transcript t)
        {
            if (_dictation.OnlyByName && !CountsAnyway(t.Text)) return; // Too late, the user is done.
            string called = _trial == null ? SpokenCommands.AfterName(t.Text) : null, text = called ?? t.Text;
            bool unasked = t.Unasked && called == null;
            SpokenCommand command = SpokenCommands.In(text);
            PcSurroundings around = _around;
            // How it was heard, but never what.
            Log.Event("heard", "words", t.Text.Split(' ').Length, "called", called != null, "unasked", t.Unasked, "unclear", t.Unsure, "ms_after_last_word", t.LateMs, "played_sound_removed_db", around == null ? 0 : Math.Round(around.Removed), "played_sound_arrives_after_ms", around == null ? 0 : around.Delay);
            _words = null;
            _lastWord = _clock.ElapsedMilliseconds;
            if (called == "") { StartListening(false); return; } // The instruction comes next.
            // Only if there is something to clear. Otherwise it is an instruction like any other.
            if (command == SpokenCommand.Clear && (IsActive || _pending != null || _board.IsEmpty)) command = SpokenCommand.None;
            // The same goes for these if Glide is doing nothing. Then it is the music or the video that should stop.
            if ((command == SpokenCommand.Stop || command == SpokenCommand.Pause) && IsIdle) command = SpokenCommand.None;
            if (command == SpokenCommand.Enough && (_ask != null || _pending != null)) command = text.IndexOf("no", StringComparison.OrdinalIgnoreCase) == 0 ? SpokenCommand.No : SpokenCommand.Yes;
            if (_trial != null) { FinishTrial(text, null); _dictation.Cancel(); }
            else if (command == SpokenCommand.Enough) CloseBar();
            else if (command == SpokenCommand.Stop || command == SpokenCommand.Forget) { if (IsActive || _beginning) Stop(); else CloseBar(); }
            else if (command == SpokenCommand.Clear) { ClearBoard(); _answer = null; }
            else if (_ask != null && command != SpokenCommand.None)
            {
                if (command == SpokenCommand.Yes || command == SpokenCommand.GoOn) Answer(ApprovalAnswer.Approve);
                else if (command == SpokenCommand.No) Answer(ApprovalAnswer.Decline);
            }
            else if (_pending != null && command != SpokenCommand.None)
            {
                if (command == SpokenCommand.Yes || command == SpokenCommand.GoOn) UsePending();
                else if (command == SpokenCommand.No) DropPending();
            }
            else if (IsActive && command == SpokenCommand.Pause) { _heldByVoice = false; Pause("You said \u201Cpause\u201D."); SetState(AgentState.Paused, "You said \u201Cpause\u201D."); }
            else if (IsActive && command == SpokenCommand.GoOn) Resume();
            // "Yes" on its own only means something as the answer to a question from Claude.
            else if (command == SpokenCommand.None ? SpokenCommands.IsNothing(text) : command == SpokenCommand.Pause || IsActive || !_conversation) { if (IsActive && _heldByVoice) Resume(); }
            // Nobody had pressed anything, and it was drowned in another sound, or nothing is going on and it is hardly a word: a noise.
            else if (unasked && t.Unsure && command == SpokenCommand.None && (t.Drowned || !IsActive && !_beginning && text.Trim().Count(c => c == ' ') < 2)) { if (IsActive && _heldByVoice) Resume(); }
            // Whoever wants no questions gets none about their words either. Claude hears that they were unclear.
            else if (t.Unsure && command == SpokenCommand.None && Settings.Ask != ApprovalMode.Never) Check(text, "I\u2019m not sure I heard that right. Say \u201Cyes\u201D or press Go, or say it again.");
            else if (!Settings.RunAfterSpeech && command == SpokenCommand.None) Check(text, "Say \u201Cgo\u201D or press Go to start.");
            else Use(text, t.Unsure);
            Render();
        }

        /// <summary>There is nothing of Glide's own that a short word could be about.</summary>
        private bool IsIdle { get { return !IsActive && !_beginning && _pending == null && _waiting == null && _clock.ElapsedMilliseconds - _endedAt > JustEndedMs; } }

        private void Check(string text, string why)
        {
            _pendingWhy = why;
            _pending = text;
        }

        private void UsePending()
        {
            string text = _pending;
            _pending = null;
            if (text != null) Use(text);
        }

        private void DropPending()
        {
            _pending = null;
            // The microphone may be open for a long time yet. The task only waits while something is being said.
            if (IsActive && _heldByVoice && _words == null) Resume();
            else if (!IsActive && !IsAwake) ReleaseLive();
            Render();
        }

        /// <summary>The words count: they are an instruction, or belong to the running task.</summary>
        /// <param name="unclear">The speech engine was not sure about them.</param>
        private void Use(string text, bool unclear = false)
        {
            var wish = new UserNote { Text = text, Spoken = true, Unclear = unclear };
            ProtectedGame game = IsActive || _beginning ? null : GameInTheWay();
            // In the middle of the game nobody is about to close it, so a short word is enough.
            if (game != null && !game.IsInFront) WaitFor(game, wish); else Begin(wish, _main.Scope);
        }

        private void OnListeningEnded(string problem)
        {
            if (_dictation.IsListening) return; // The user has begun to speak again in the meantime.
            _words = null;
            _bar.SetMicrophone(false, 0);
            if (_trial != null) FinishTrial(null, problem);
            else if (IsActive)
            {
                if (_heldByVoice && _pending == null) Resume();
                ListenForStop();
            }
            else if (_pending == null && !_beginning)
            {
                ReleaseLive();
                if (problem != null && problem != _problem) { _problem = problem; ShowAnswer(AgentState.Failed, problem); return; }
            }
            Render();
        }

        private void FinishTrial(string words, string problem)
        {
            Action<string, string> done = _trial;
            _trial = null;
            done(words, problem);
        }

        /// <summary>The button in the bar. Pressed while nothing is going on, it sends Glide away altogether.</summary>
        private void OnClose()
        {
            if (IsResting) { _hidden = true; _onCall = false; }
            CloseBar();
        }

        /// <summary>Esc or the button in the bar: whatever it was about is forgotten. A running task goes on.</summary>
        private void CloseBar()
        {
            Doze();
            _answer = null;
            _waiting = null;
            DropPending();
        }

        private void ListenForStop()
        {
            if (Settings.ListenForStop && IsActive && _engine != null && !_dictation.IsListening) _ears.Start(false);
        }

        /// <summary>Something said during a task without the talk key. Only two words count here, since anybody in the room could be speaking.</summary>
        private void OnRemark(Transcript t)
        {
            SpokenCommand command = SpokenCommands.In(t.Text);
            if (command == SpokenCommand.Stop) Stop();
            else if (command == SpokenCommand.Pause) Pause("You said \u201Cpause\u201D.");
        }

        // ----- the bar -----

        /// <summary>Shows whatever matters most right now.</summary>
        private void Render()
        {
            _restTime.IsEnabled = IsIdling || IsActive && _onCall && !_dictation.IsListening;
            if (_live != null) _live.Relaxed = !IsActive && !_beginning && _pending == null && _waiting == null;
            if (_request != null) _bar.ShowApproval(_request);
            else if (_words != null) _bar.ShowListening(_open || _words != "", IsActive);
            else if (_pending != null) _bar.ShowCheck(_pending, _pendingWhy, IsActive);
            else if (IsActive) _bar.ShowTask(_state, _detail, Doing, NeedsUser);
            else if (IsStarting) _bar.ShowStart();
            else if (_waiting != null) _bar.ShowWaiting(_waitingFor);
            else if (_answer != null) _bar.ShowAnswer(_answerState, _answer, _board.IsEmpty ? null : "Press Esc or say \u201Cclear it\u201D to clean the screen.");
            else if (OutOfTheWay) { _bar.Hide(); return; }
            else if (IsAwake) _bar.ShowListening(true, false);
            else _bar.ShowRest(_dictation.IsOpen);
            if (_request != null) _bar.Approve.IsEnabled = _clock.ElapsedMilliseconds - Interlocked.Read(ref _askShownAt) >= ApproveDelayMs;
        }

        private bool IsStarting { get { return _beginning && _next.Count > 0; } }
        /// <summary>There is nothing to show or to do. It may be listening.</summary>
        private bool IsIdling { get { return !IsActive && !IsStarting && _words == null && _pending == null && _waiting == null && _answer == null; } }
        private bool IsResting { get { return IsIdling && !IsAwake; } }

        /// <summary>The bar does not stay in front of a film or a game. While it listens, it only leaves once nobody has said anything for a while.</summary>
        private bool OutOfTheWay { get { return IsAwake ? _clock.ElapsedMilliseconds - _lastWord > OpenEarMs && FullScreen() : _hidden || FullScreen(); } }

        private void OnRestTime()
        {
            // In a game people talk to each other, and Glide could not do anything there anyway.
            if (_dictation.IsOpen && FullScreen())
            {
                ProtectedGame game = FindGame();
                if (game != null && game.IsInFront) { CloseBar(); _dictation.Cancel(); return; }
            }
            // The game is over, or a headset was taken off and put on again.
            else if (_onCall && _engine != null && !_dictation.IsListening && !FullScreen()) Doze();
            if (_bar.Window.IsVisible == OutOfTheWay) Render();
        }

        /// <summary>What it says at the pointer while it works.</summary>
        private string Doing
        {
            get
            {
                if (_state == AgentState.Checking) return "Done, checking";
                if (_state == AgentState.Waiting) return "After you";
                if (_state == AgentState.Thinking && _detail.Length > 0) return _detail; // Something keeps Claude from answering.
                return _doing ?? "Looking";
            }
        }

        /// <summary>It cannot go on by itself: there is a password to type, or the screen is locked.</summary>
        private bool NeedsUser { get { return _state == AgentState.Paused ? _control.Kind == PauseKind.Password : _state == AgentState.Waiting && _detail != LetGo && _detail != Writing; } }

        private void SetState(AgentState s, string detail)
        {
            _state = s;
            _detail = detail ?? "";
            _main.SetState(s);
            Render();
        }

        private void ShowAnswer(AgentState state, string text)
        {
            _answer = text;
            _answerState = state;
            // Long enough to read it. A question may take some thought.
            _answerTime.Tag = text.TrimEnd().EndsWith("?") ? 40000 : Math.Max(4000, Math.Min(20000, 2500 + text.Length * 60));
            _answerTime.Start();
            Render();
        }

        private void OnAnswerTime()
        {
            if (_answer == null) { _answerTime.Stop(); return; }
            if (_bar.Window.IsMouseOver) return;
            int left = (int)_answerTime.Tag - 250;
            _answerTime.Tag = left;
            if (left > 0) return;
            _answer = null;
            Render();
        }

        /// <summary>The link in the bar.</summary>
        private void OpenMain()
        {
            string text = _pending;
            _answer = null;
            Doze();
            _main.ComeForward(text);
            // The task stays held up, since the user is about to type.
            _heldByVoice = false;
            _pending = null;
            Render();
        }

        // ----- ISessionUi: called from the task's thread -----

        public void OnState(AgentState state, string detail)
        {
            _loopState = state;
            Post(() =>
            {
                _loopDetail = state == AgentState.Thinking ? "" : state == AgentState.Checking ? "You can use the mouse again." : detail;
                if (state == AgentState.Looking || state == AgentState.Checking) _bar.Aim(null, null);
                if (state == AgentState.Looking || state == AgentState.Thinking) { if (_doing != null && !_doingTime.IsEnabled) _doingTime.Start(); }
                else _doingTime.Stop();
                // The end of a task shows as soon as everything is put away, see Run.
                if (!IsActive || state == AgentState.Finished || state == AgentState.Stopped || state == AgentState.Failed) return;
                // A pause that arrived in the meantime is the newer news. One for the user's hands only counts once it shows.
                bool held = _control.IsPaused && (_control.Kind != PauseKind.Hands || _state == AgentState.Waiting);
                if (!held || state == AgentState.Paused || state == AgentState.NeedsApproval) SetState(state, _loopDetail);
            });
        }

        public void OnPreview(StepPreview step)
        {
            Post(() =>
            {
                if (_control == null || _control.IsPaused) return;
                _detail = step == null ? "" : step.Text;
                if (step != null)
                {
                    _doingTime.Stop();
                    // Without Claude's own words the step itself, but without what kind of thing it is and in which app.
                    _doing = (step.Note.Length > 0 ? step.Note : Regex.Replace(step.Text, "(?<=\u201D) \\([^)]*\\).*$", "")).TrimEnd('.');
                }
                Render();
                _bar.Aim(step == null ? null : step.At, step == null ? null : step.Box);
            });
        }

        public void OnActivity(string text) { string app = TargetInfo.AppOf(Native.GetForegroundWindow()); Post(() => _main.AddStep(text, app)); }

        public void OnSteps(int steps) { Post(() => { _steps = steps; _main.ShowUsage(steps, _plan); }); }

        // From Claude Code, on a background thread as well.
        private void OnPlan(PlanUse plan) { Post(() => { _plan = plan; _main.ShowUsage(_steps, plan); }); }
        private void OnNotice(string text) { Post(() => _main.AddNotice(text)); }
        private void OnProgress(string text) { Post(() => { if (_state == AgentState.Thinking) SetState(_state, text); }); }

        public void ClearSpots(params PointI[] spots)
        {
            bool moved = false;
            _ui.Invoke(new Action(() => moved = _bar.Avoid(spots)));
            if (moved) Thread.Sleep(40); // Lets Windows finish moving the bar.
        }

        public async Task<ApprovalAnswer> AskAsync(ApprovalRequest request, CancellationToken stop)
        {
            var ask = new TaskCompletionSource<ApprovalAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref _askShownAt, _clock.ElapsedMilliseconds);
            _ask = ask;
            Post(() =>
            {
                if (_ask != ask) return;
                _request = request;
                Render();
                _bar.Aim(request.At, request.Box);
                System.Media.SystemSounds.Asterisk.Play();
            });
            var enable = Task.Delay(ApproveDelayMs + 20, stop).ContinueWith(t => Post(() => { if (_request == request) Render(); }));
            try
            {
                using (stop.Register(() => ask.TrySetCanceled())) return await ask.Task.ConfigureAwait(false);
            }
            finally
            {
                _ask = null;
                Post(() => { if (_request == request) _request = null; _bar.Aim(null, null); Render(); });
            }
        }

        private void Answer(ApprovalAnswer a)
        {
            var ask = _ask;
            if (ask == null) return;
            if (a == ApprovalAnswer.Approve && _clock.ElapsedMilliseconds - Interlocked.Read(ref _askShownAt) < ApproveDelayMs) return;
            ask.TrySetResult(a);
        }

        public async Task WatchUserAsync(bool watch, CancellationToken stop)
        {
            if (!watch) { _monitor.StopWatching(); return; }
            Task quiet = _monitor.WatchWhenQuietAsync(stop);
            if (await Task.WhenAny(quiet, Task.Delay(TellMs, stop)).ConfigureAwait(false) != quiet)
                Post(() => { if (IsActive && !quiet.IsCompleted && !_control.IsPaused) SetState(AgentState.Waiting, LetGo); });
            await quiet.ConfigureAwait(false);
            Post(() => { if (IsActive && _state == AgentState.Waiting && _detail == LetGo && !_control.IsPaused) ShowWork(); });
        }

        // ----- practice window -----

        private static AppWindow OpenSandbox()
        {
            Func<AppWindow> find = () => ScreenCapture.Windows(false).FirstOrDefault(w => w.Title == DemoModel.SandboxTitle && w.ProcessName == "glidesandbox");
            AppWindow open = find();
            string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GlideSandbox.exe");
            if (open == null && File.Exists(exe))
            {
                using (Process.Start(exe, "--topmost")) { }
                for (int i = 0; i < 50 && open == null; i++) { Thread.Sleep(100); open = find(); }
            }
            else if (open != null && Native.IsIconic(open.Handle)) Native.ShowWindow(open.Handle, Native.SW_RESTORE);
            return open;
        }
    }
}
