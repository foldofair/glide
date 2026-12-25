using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Glide.Core
{
    public enum AgentState
    {
        Ready, Looking, Thinking, NeedsApproval, Acting, Paused,
        /// <summary>Held up only for as long as the user is busy with the mouse or the keyboard. It goes on by itself.</summary>
        Waiting,
        /// <summary>The work should be done, and Claude looks once more whether it is. The user has the mouse again.</summary>
        Checking,
        Finished, Stopped, Failed
    }

    public enum ApprovalAnswer { Approve, Decline, Stop }

    public sealed class ApprovalRequest
    {
        public string Title;
        public string Reason;
        /// <summary>Exact text that would be typed, if any, so nothing is approved unseen.</summary>
        public string FullText;
        /// <summary>What Claude said about this step.</summary>
        public string ClaudeSays;
        /// <summary>The spot it is about, and the control there, if known.</summary>
        public PointI? At;
        public RectI? Box;
    }

    /// <summary>The step that comes next, for the user to see.</summary>
    public sealed class StepPreview
    {
        /// <summary>What it does: Click "Save" (button) in Notepad.</summary>
        public string Text = "";
        /// <summary>What Claude says it is for, in a few words, or empty.</summary>
        public string Note = "";
        /// <summary>The spot it uses, and the control there, if known.</summary>
        public PointI? At;
        public RectI? Box;
    }

    public sealed class SessionOptions
    {
        public int MaxSteps = 40;
        public double MaxMinutes = 15;
        public bool PreviewOnly;
        /// <summary>How long a step is shown before it runs, on top of the way of the pointer, which shows it as well.</summary>
        public int PreviewMs;
        /// <summary>How long to wait for a monitor or a window that is gone. A monitor that wakes up can be missing for a moment.</summary>
        public int GoneMs = 5000;
    }

    /// <summary>A picture of the screen, plus everything needed to turn its pixels back into screen positions.</summary>
    public sealed class Screenshot
    {
        public EncodedImage Image;
        public CoordinateMapper Mapper;
        /// <summary>Position of the captured window or monitor, to notice if it moves.</summary>
        public RectI Bounds;
        /// <summary>Pause counter at the time of capture; see <see cref="RunControl.Epoch"/>.</summary>
        public int Epoch;
        /// <summary>What came up since the picture before and is gone again.</summary>
        public List<EncodedImage> Passed = new List<EncodedImage>();
    }

    public interface IScreen
    {
        Screenshot Capture();
        EncodedImage CaptureRegion(RectI screenArea);
        /// <summary>False if the captured window has since moved, resized or closed.</summary>
        bool IsCurrent(Screenshot shot);
        PointI PointerPosition();
        /// <summary>An action begins now, so what changes from here on is its doing.</summary>
        void Mark();
        /// <summary>Waits until the screen has reacted to the last action and come to rest.</summary>
        void Settle(Reaction expected, RunControl control);
        /// <summary>True if this spot no longer shows what the last picture showed there.</summary>
        bool LooksDifferent(PointI screenPoint);
        /// <summary>From now until the next picture, <see cref="LooksDifferent"/> judges the screen as it is at this moment (true), or as it is when asked (false).</summary>
        void Hold(bool on);
        /// <summary>Waits until something is new since the last picture. False if nothing was in this time.</summary>
        bool WaitForChange(RectI? screenArea, int longestMs, RunControl control);
    }

    public interface IActionExecutor
    {
        /// <summary>
        /// Carries out one action at positions already converted to the screen.
        /// Must call <see cref="RunControl.Checkpoint"/> before every input event, and lastCheck once the
        /// pointer is in place but nothing has been pressed yet. lastCheck throws if the action must not go ahead.
        /// </summary>
        void Execute(ComputerAction action, PointI at, PointI to, RunControl control, Action lastCheck);
    }

    /// <summary>The visible side of a run. All members may be called from a background thread.</summary>
    public interface ISessionUi
    {
        void OnState(AgentState state, string detail);
        /// <param name="step">Null if there is none any more.</param>
        void OnPreview(StepPreview step);
        void OnActivity(string text);
        void OnSteps(int steps);
        /// <summary>Writes or draws on top of the screen, or erases there. Returns the answer for Claude.</summary>
        /// <param name="map">Of the picture that the positions refer to.</param>
        string Draw(ComputerAction action, CoordinateMapper map);
        /// <summary>Moves the assistant's own windows away from spots that are about to be used.</summary>
        void ClearSpots(params PointI[] screenPoints);
        Task<ApprovalAnswer> AskAsync(ApprovalRequest request, CancellationToken stop);
        /// <summary>Waits for the user's hand to leave the mouse, then starts watching for takeover (true), or stops watching (false).</summary>
        Task WatchUserAsync(bool watch, CancellationToken stop);
    }

    /// <summary>Something the user has typed or said while a task was running.</summary>
    public sealed class UserNote
    {
        public string Text;
        public bool Spoken, Unclear;
    }

    public sealed class RunResult
    {
        public AgentState State;
        public string Message = "";
        /// <summary>Replies from Claude.</summary>
        public int Steps;
        /// <summary>What was carried out on this PC, and how many pictures went to Claude for it.</summary>
        public int Actions, Pictures;
        public Usage Usage = new Usage();
    }

    /// <summary>
    /// The loop: ask Claude, check each proposed action, act, take a fresh picture, repeat.
    /// It ends when Claude stops asking for actions, on Stop, on an error, or at a limit.
    /// </summary>
    public sealed class AgentSession
    {
        /// <summary>Fixed wording from Anthropic's documentation for actions skipped after a failure.</summary>
        public const string HaltText = "Not executed: an earlier computer action in this turn failed.";

        private readonly IAssistantModel _model;
        private readonly IScreen _screen;
        private readonly ITargetInspector _inspector;
        private readonly IActionExecutor _executor;
        private readonly SafetyPolicy _policy;
        private readonly ISessionUi _ui;
        private readonly RunControl _control;
        private readonly SessionOptions _options;
        private readonly SafeLog _log;
        /// <summary>What the user has asked Glide to keep.</summary>
        public Notebook Notebook;
        /// <summary>How often the screen is tried again while it cannot be read.</summary>
        private const int ScreenRetryMs = 400;
        private readonly ConcurrentQueue<UserNote> _notes = new ConcurrentQueue<UserNote>();
        /// <summary>How long the task has been running. Waiting for the user does not count.</summary>
        private readonly Stopwatch _working = new Stopwatch();
        private Screenshot _shot;
        /// <summary>Pause counter when the user was last being watched. A takeover ends the watching.</summary>
        private int _watchedEpoch;
        /// <summary>The first wait for the user to let go of the mouse. Claude thinks in the meantime, but nothing is done before it ends.</summary>
        private Task _letGo = Task.FromResult(0);
        /// <summary>What the last action may still be doing to the screen. Null if that has been waited for.</summary>
        private Reaction? _expected;
        /// <summary>The last action only drew on top of the screen, so the next drawing does not have to wait for it.</summary>
        private bool _drew;
        /// <summary>Long texts that Claude has written in this task. It names one if it has to go in again, instead of writing it anew.</summary>
        private readonly Dictionary<string, string> _kept = new Dictionary<string, string>();
        /// <summary>Counts on over all tasks, so that a name from an earlier one never stands for another text.</summary>
        private static int _names;
        /// <summary>How often in a row a reply came to nothing because the screen had moved on.</summary>
        private int _outdated;
        /// <summary>Claude's last actions are done, and it only has to confirm that.</summary>
        private bool _checking;
        /// <summary>The note that is in the list of steps already.</summary>
        private string _shownNote;
        private int _acted, _pictures;

        public AgentSession(IAssistantModel model, IScreen screen, ITargetInspector inspector, IActionExecutor executor,
            SafetyPolicy policy, ISessionUi ui, RunControl control, SessionOptions options, SafeLog log)
        {
            _model = model; _screen = screen; _inspector = inspector; _executor = executor;
            _policy = policy; _ui = ui; _control = control; _options = options; _log = log;
        }

        /// <summary>Marks spoken words, because names in them may be misheard. Claude knows what it means.</summary>
        /// <param name="unclear">The speech engine was not sure about them.</param>
        private static string Mark(string text, bool spoken, bool unclear) { return unclear ? "(spoken, unclear) " + text : spoken ? "(spoken) " + text : text; }

        /// <summary>Passes on something the user typed or said while the task was running. Claude sees it with the next results.</summary>
        public void AddUserNote(string text, bool spoken = false, bool unclear = false)
        {
            _policy.Wishes.Add(text);
            _notes.Enqueue(new UserNote { Text = text, Spoken = spoken, Unclear = unclear });
        }

        private string TakeNotes()
        {
            List<UserNote> all = TakeUnread();
            return all.Count == 0 ? null : string.Join("\n", all.Select(n => Mark(n.Text, n.Spoken, n.Unclear)));
        }

        /// <summary>What the user has added and Claude has not been told yet. After the end of a task, that is the next one.</summary>
        public List<UserNote> TakeUnread()
        {
            var all = new List<UserNote>();
            UserNote n;
            while (_notes.TryDequeue(out n)) all.Add(n);
            return all;
        }

        /// <summary>Ends a run early with a normal message, not an error.</summary>
        private sealed class PreviewDoneException : Exception { public PreviewDoneException(string m) : base(m) { } }

        public async Task<RunResult> RunAsync(string instruction, bool spoken = false, bool unclear = false)
        {
            _policy.Wishes.Begin(instruction);
            var result = new RunResult();
            var clock = Stopwatch.StartNew();
            bool complete = false;
            var leaving = CancellationTokenSource.CreateLinkedTokenSource(_control.StopToken);
            _letGo = WatchAsync(leaving.Token);
            _working.Restart();
            _log.Event("run_start", "preview_only", _options.PreviewOnly);
            try
            {
                await LoopAsync(Mark(instruction, spoken, unclear), result).ConfigureAwait(false);
                complete = true;
            }
            catch (OperationCanceledException)
            {
                result.State = AgentState.Stopped;
                result.Message = _control.StopReason ?? "Stopped.";
            }
            catch (PreviewDoneException e) { result.State = AgentState.Finished; result.Message = e.Message; }
            catch (AssistantException e)
            {
                result.State = AgentState.Failed;
                result.Message = e.Message;
                _log.Event("problem", "kind", e.Kind);
            }
            catch (ProtocolException e) { result.State = AgentState.Failed; result.Message = e.Message; }
            catch (Exception e)
            {
                result.State = AgentState.Failed;
                result.Message = "Something went wrong (" + e.GetType().Name + "), so the task was stopped.";
                _log.Event("unexpected_error", "type", e.GetType().Name, "at", e.TargetSite == null ? "" : e.TargetSite.Name);
            }
            leaving.Cancel();
            try { await _letGo.ConfigureAwait(false); } catch (Exception) { }
            leaving.Dispose();
            if (!complete) _model.Abandon();
            result.Actions = _acted;
            result.Pictures = _pictures;
            _log.Event("run_end", "state", result.State.ToString(), "steps", result.Steps, "seconds", (int)clock.Elapsed.TotalSeconds,
                "input_tokens", result.Usage.Input + result.Usage.CacheRead + result.Usage.CacheWrite, "output_tokens", result.Usage.Output);
            try { await _ui.WatchUserAsync(false, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            _ui.OnPreview(null);
            _ui.OnState(result.State, result.Message);
            return result;
        }

        private async Task LoopAsync(string instruction, RunResult result)
        {
            CancellationToken stop = _control.StopToken;
            var answers = new List<ToolResult>();
            string say = instruction;
            while (true)
            {
                await LookGateAsync().ConfigureAwait(false);
                if (result.Steps >= _options.MaxSteps) throw new AssistantException("Reached the limit of " + _options.MaxSteps + " steps for one task. Send a follow-up to carry on.", "step_limit");
                if (_working.Elapsed.TotalMinutes >= _options.MaxMinutes) throw new AssistantException("Reached the limit of " + _options.MaxMinutes + " minutes for one task. Send a follow-up to carry on.", "time_limit");

                // What the user says goes out together with a picture. That saves Claude the first look.
                if (answers.Count == 0) _shot = await ObserveAsync().ConfigureAwait(false);
                Show(AgentState.Thinking, "Step " + (result.Steps + 1));
                var begun = new List<ToolResult>();
                ModelTurn turn = await AskAsync(answers, say, answers.Count == 0 ? _shot.Image : null, begun).ConfigureAwait(false);
                stop.ThrowIfCancellationRequested();
                result.Steps++;
                result.Usage.Add(turn.Usage);
                if (turn.Message.Length > 0) _policy.Wishes.ClaudeSaid = turn.Message;
                _ui.OnSteps(result.Steps);
                _log.Event("claude_turn", "actions", turn.Calls.Count, "begun", begun.Count, "cache_read", turn.Usage.CacheRead, "new_tokens", turn.Usage.Input + turn.Usage.CacheWrite, "output_tokens", turn.Usage.Output);

                if (turn.Calls.Count > 0)
                {
                    if (turn.Message.Length > 0) _ui.OnActivity(turn.Message);
                    await _letGo.ConfigureAwait(false);
                    answers = await RunBatchAsync(turn, begun).ConfigureAwait(false);
                    say = TakeNotes();
                    if (say != null) _checking = false;
                    continue;
                }
                if (begun.Count > 0) _ui.OnActivity("Claude\u2019s reply broke off after these steps, and it answered once more.");

                // Claude is done, unless the user has added something in the meantime.
                answers = new List<ToolResult>();
                say = TakeNotes();
                if (say == null)
                {
                    result.State = AgentState.Finished;
                    result.Message = turn.Message.Length == 0 ? "Claude finished without a message." : turn.Message;
                    return;
                }
                if (turn.Message.Length > 0) _ui.OnActivity(turn.Message);
            }
        }

        // ----- while the reply is still arriving -----

        /// <summary>Asks Claude, and begins with the first steps of the reply while the rest is still being written.</summary>
        /// <param name="begun">Gets the results of these steps.</param>
        private async Task<ModelTurn> AskAsync(List<ToolResult> answers, string say, EncodedImage picture, List<ToolResult> begun)
        {
            var early = new EarlySteps();
            _shownNote = null;
            Func<EncodedImage, int> sent = i => i == null || i.Parts != null && i.Parts.Count == 0 ? 0 : 1;
            _pictures += sent(picture) + answers.Sum(a => sent(a.Image) + a.Passed.Count);
            if (!_options.PreviewOnly) _model.Ahead = early.Add;
            try
            {
                Task<ModelTurn> reply = _model.NextAsync(answers, say, picture, _control.StopToken);
                Task over = reply.ContinueWith(t => early.Over.Cancel(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                try { while (await BeginAsync(early, begun).ConfigureAwait(false)) { } }
                catch (OperationCanceledException) { if (!early.Over.IsCancellationRequested || _control.IsStopped) throw; }
                await over.ConfigureAwait(false);
                return await reply.ConfigureAwait(false);
            }
            finally { _model.Ahead = null; }
        }

        /// <summary>The steps of a reply that is still arriving.</summary>
        private sealed class EarlySteps
        {
            public readonly ConcurrentQueue<ToolCall> Known = new ConcurrentQueue<ToolCall>();
            public readonly SemaphoreSlim Arrived = new SemaphoreSlim(0);
            /// <summary>The whole reply is here, or it broke off. Either way, no further step begins early.</summary>
            public readonly CancellationTokenSource Over = new CancellationTokenSource();

            public void Add(ToolCall step)
            {
                if (step == null) { Over.Cancel(); return; }
                Known.Enqueue(step);
                Arrived.Release();
            }
        }

        /// <summary>Carries out the next step that is known already. False if the rest has to wait for the whole reply.</summary>
        private async Task<bool> BeginAsync(EarlySteps early, List<ToolResult> begun)
        {
            await early.Arrived.WaitAsync(early.Over.Token).ConfigureAwait(false);
            ToolCall call;
            if (!early.Known.TryDequeue(out call)) return false;
            await _letGo.ConfigureAwait(false);
            await PauseGateAsync().ConfigureAwait(false);
            if (early.Over.IsCancellationRequested) return false;
            if (begun.Count == 0) _screen.Hold(true);
            ToolResult r = HasMoved(call) ? null : await RunCallAsync(call, call.Note, true).ConfigureAwait(false);
            if (r == null) return false;
            r.Did = call.Name;
            begun.Add(r);
            return !r.IsError;
        }

        /// <summary>Runs the actions of one reply in order and stops at the first that does not succeed.</summary>
        /// <param name="begun">Steps that have been carried out while the reply was still arriving.</param>
        private async Task<List<ToolResult>> RunBatchAsync(ModelTurn turn, List<ToolResult> begun)
        {
            List<ToolCall> calls = turn.Calls;
            var results = new List<ToolResult>();
            bool failed = false;
            await PauseGateAsync().ConfigureAwait(false);
            if (begun.Count == 0) _screen.Hold(false);
            else if (begun.Select(r => r.Id).SequenceEqual(calls.Take(begun.Count).Select(c => c.Id)))
            {
                results.AddRange(begun);
                failed = begun[begun.Count - 1].IsError;
            }
            else
            {
                // They belonged to a reply that broke off. This one was written without knowing of them.
                _log.Event("reply_broke_off", "begun", begun.Count);
                results.Add(ToolResult.Error(calls[0].Id, "Nothing of this call was carried out yet. An earlier reply of yours broke off after its first actions had been carried out: " + string.Join(", ", begun.Select(r => r.Did)) + ". Check the new picture and go on from there."));
                failed = true;
            }
            if (!failed && IsOutdated(calls.Skip(results.Count)))
            {
                results.Add(ToolResult.Error(calls[results.Count].Id, "Nothing " + (results.Count == 0 ? "" : "from here on ") + "was carried out yet, because the screen has changed since your picture: the spot you chose shows something else now. Check the new picture."));
                failed = true;
            }
            foreach (ToolCall call in calls.Skip(results.Count))
            {
                if (failed) { results.Add(ToolResult.Error(call.Id, HaltText)); continue; }
                ToolResult r = await RunCallAsync(call, call.Note.Length > 0 ? call.Note : turn.Message).ConfigureAwait(false);
                failed = r.IsError;
                results.Add(r);
            }
            KeepTexts(calls, results);
            _checking = turn.Last && !failed;
            if (_checking) _log.Event("checking");
            ToolResult last = results[results.Count - 1];
            if (last.Image == null)
            {
                // Always finish on a fresh view, even if Claude did not ask for one.
                _shot = await ObserveAsync().ConfigureAwait(false);
                last.Image = _shot.Image;
                last.Passed = _shot.Passed;
            }
            return results;
        }

        /// <summary>Writing a long text takes Claude half a minute or more. If it did not arrive, that must not happen twice.</summary>
        private void KeepTexts(List<ToolCall> calls, List<ToolResult> results)
        {
            for (int i = 0; i < calls.Count; i++)
            {
                if (calls[i].Name != "type" || calls[i].Input == null) continue;
                string name = Json.Str(calls[i].Input, "kept"), text = Json.Str(calls[i].Input, "text");
                if (string.IsNullOrEmpty(name))
                {
                    if (text == null || text.Length < SafetyPolicy.LongText) continue;
                    _kept[name = "t" + Interlocked.Increment(ref _names)] = text;
                }
                else if (!_kept.ContainsKey(name)) continue;
                results[i].Text += results[i].IsError ? " The app has kept the text. Do not write it again: use type with kept \u201C" + name + "\u201D and without text." : " (text kept as \u201C" + name + "\u201D)";
            }
        }

        /// <summary>What an action was given, with a kept text put in for its name.</summary>
        private IDictionary<string, object> InputOf(ToolCall call)
        {
            string text, name = call.Name == "type" && call.Input != null ? Json.Str(call.Input, "kept") : null;
            if (string.IsNullOrEmpty(name)) return call.Input;
            if (!_kept.TryGetValue(name, out text)) throw new ProtocolException("No text is kept as \u201C" + name + "\u201D any more. Send the text itself.");
            return Json.Obj("text", text);
        }

        /// <summary>
        /// Claude needs a few seconds for a reply, and the screen does not wait. This compares the spots it chose with what
        /// is there now, before anything is touched. Where things never rest, the third reply in a row goes ahead all the same.
        /// </summary>
        private bool IsOutdated(IEnumerable<ToolCall> calls)
        {
            if (calls.Any(HasMoved))
            {
                _outdated++;
                _log.Event("outdated_picture");
                return true;
            }
            _outdated = 0;
            return false;
        }

        private bool HasMoved(ToolCall call)
        {
            if (_shot == null || _shot.Epoch != _control.Epoch || _outdated >= 2 || !_screen.IsCurrent(_shot)) return false;
            ComputerAction a;
            try { a = ComputerAction.Parse(call.Name, call.Input); }
            catch (ProtocolException) { return false; } // Refused with its reason when its turn comes.
            return a.HasPoint && a.At.HasValue && _shot.Mapper.InImage(a.At.Value) && _screen.LooksDifferent(_shot.Mapper.ToScreen(a.At.Value));
        }

        /// <summary>Tells the user where things stand. Once the work is done, looking and thinking are only the check.</summary>
        private void Show(AgentState state, string detail)
        {
            if (_checking) _ui.OnState(AgentState.Checking, ""); else _ui.OnState(state, detail);
        }

        /// <summary>For a look or a question to Claude. Neither has to wait for the user's hand if only the check is left.</summary>
        private Task LookGateAsync() { return _checking && !_control.IsPaused && !_control.IsStopped ? Task.FromResult(0) : PauseGateAsync(); }

        private async Task PauseGateAsync()
        {
            // The counter also catches a pause that began and ended while Claude was still thinking.
            while (_control.IsPaused || _control.Epoch != _watchedEpoch)
            {
                if (_control.IsPaused)
                {
                    await _ui.WatchUserAsync(false, _control.StopToken).ConfigureAwait(false);
                    _ui.OnPreview(null);
                    // A hand on the mouse comes and goes. The app shows it if it stays.
                    if (_control.Kind != PauseKind.Hands) _ui.OnState(AgentState.Paused, _control.PauseReason);
                    _log.Event("paused", "kind", _control.Kind.ToString());
                    _working.Stop();
                    await _control.WaitWhilePausedAsync().ConfigureAwait(false);
                    _working.Start();
                    _log.Event("resumed");
                }
                await WatchAsync(_control.StopToken).ConfigureAwait(false);
            }
            _control.StopToken.ThrowIfCancellationRequested();
        }

        private async Task WatchAsync(CancellationToken stop)
        {
            int epoch = _control.Epoch;
            await _ui.WatchUserAsync(true, stop).ConfigureAwait(false);
            _watchedEpoch = Math.Max(_watchedEpoch, epoch);
        }

        /// <summary>Lets the screen settle, then takes a picture. Waits first if the user has control.</summary>
        private async Task<Screenshot> ObserveAsync()
        {
            string missing = null;
            var since = new Stopwatch();
            while (true)
            {
                await LookGateAsync().ConfigureAwait(false);
                if (missing == null) Show(AgentState.Looking, "");
                string problem = null;
                try
                {
                    var clock = Stopwatch.StartNew();
                    if (_expected.HasValue)
                    {
                        _screen.Settle(_expected.Value, _control);
                        _log.Event("settled", "after", _expected.Value.ToString(), "ms", (int)clock.ElapsedMilliseconds);
                        _expected = null;
                    }
                    int epoch = _control.Epoch;
                    Screenshot shot = _screen.Capture();
                    shot.Epoch = epoch;
                    return shot;
                }
                catch (UserInterruptException) { }
                catch (ScreenUnavailableException e)
                {
                    if (e.ForGood && since.ElapsedMilliseconds > _options.GoneMs) throw new AssistantException(e.Message, "screen_gone");
                    problem = e.Message;
                }
                if (problem == null) continue;
                // It comes back once the user has unlocked the screen, for example. Nobody has to press anything for that.
                if (problem != missing)
                {
                    _log.Event("no_screen");
                    _ui.OnPreview(null);
                    _ui.OnState(AgentState.Waiting, problem);
                    missing = problem;
                    since.Restart();
                }
                _working.Stop();
                await Task.Delay(ScreenRetryMs, _control.StopToken).ConfigureAwait(false);
                _working.Start();
            }
        }

        /// <param name="early">The reply is still arriving. Then the result is null if this step has to wait for the rest.</param>
        private async Task<ToolResult> RunCallAsync(ToolCall call, string says, bool early = false)
        {
            await PauseGateAsync().ConfigureAwait(false);
            _checking = false;
            try
            {
                ComputerAction action = ComputerAction.Parse(call.Name, InputOf(call));
                if (early && (action.IsPassive || action.IsNote)) return null;
                if (!early) ShowNote(call, says);
                switch (action.Kind)
                {
                    case ActionKind.Screenshot:
                        // If nothing has been done since the last picture, Claude wants all of it.
                        bool all = !_expected.HasValue;
                        _shot = await ObserveAsync().ConfigureAwait(false);
                        ToolResult seen = ToolResult.Picture(call.Id, all ? _shot.Image.Whole() : _shot.Image);
                        seen.Passed = _shot.Passed;
                        return seen;
                    case ActionKind.Wait:
                        _ui.OnPreview(new StepPreview { Text = action.UntilChange ? "Waiting for something to happen" : "Waiting a moment", Note = call.Note });
                        if (!action.UntilChange) { _control.Sleep((int)(action.Seconds * 1000)); return ToolResult.Ok(call.Id, "OK"); }
                        if (_shot != null) foreach (var p in action.GivenPoints()) _shot.Mapper.ToScreen(p);
                        var clock = Stopwatch.StartNew();
                        bool changed = _screen.WaitForChange(_shot == null || !action.HasRegion ? (RectI?)null : _shot.Mapper.ToScreenRect(action.RegionTopLeft, action.RegionBottomRight), (int)(action.Seconds * 1000), _control);
                        return ToolResult.Ok(call.Id, (changed ? "Something changed after " : "Nothing changed for ") + clock.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " seconds.");
                }

                if (action.IsNote) return ToolResult.Ok(call.Id, Note(call, action));
                if (action.IsDrawing) return Draw(call, action, says, early);

                // Gives the action before this one a moment to take effect, such as a box that a click has opened.
                if (_expected.HasValue) _screen.Settle(Reaction.Between, _control);
                RequireCurrentView();
                foreach (var p in action.GivenPoints()) _shot.Mapper.ToScreen(p); // throws if outside the picture
                switch (action.Kind)
                {
                    case ActionKind.Zoom:
                        return ToolResult.Picture(call.Id, _screen.CaptureRegion(_shot.Mapper.ToScreenRect(action.RegionTopLeft, action.RegionBottomRight)));
                    case ActionKind.CursorPosition:
                        PointI c = _shot.Mapper.ToImage(_screen.PointerPosition());
                        return ToolResult.Ok(call.Id, "X=" + c.X + ", Y=" + c.Y);
                    default:
                        string problem = await ActAsync(call, action, says, early).ConfigureAwait(false);
                        return problem == Later ? null : problem == null ? ToolResult.Ok(call.Id, "OK") : ToolResult.Error(call.Id, problem);
                }
            }
            catch (ProtocolException e) { return ToolResult.Error(call.Id, "Error: " + e.Message); }
            catch (ScreenUnavailableException) { return ToolResult.Error(call.Id, "The screen could not be read just then. Check the new picture."); }
            catch (UserInterruptException)
            {
                return ToolResult.Error(call.Id, "The user took control for a moment, so this action was interrupted and may be only partly done. Check the new picture, then carry on.");
            }
        }

        /// <summary>Keeps something for the user, or takes it out again. That happens in Glide's own file, so there is nothing to ask.</summary>
        private string Note(ToolCall call, ComputerAction action)
        {
            string what = action.Describe(null);
            _ui.OnPreview(new StepPreview { Text = what, Note = call.Note });
            _log.Event("note", "kind", action.Kind.ToString());
            if (_options.PreviewOnly) WouldDo(what);
            _ui.OnState(AgentState.Acting, what);
            return action.Kind == ActionKind.Remember ? Notebook.Keep(action.Id, action.Text) : Notebook.Forget(action.Id, action.Text);
        }

        /// <summary>Shows something on top of the screen. That changes nothing below and takes nothing from the user, so there is nothing to ask.</summary>
        private ToolResult Draw(ToolCall call, ComputerAction action, string says, bool early)
        {
            if (_expected.HasValue && !_drew) _screen.Settle(Reaction.Between, _control);
            if (action.Kind != ActionKind.Erase)
            {
                RequireCurrentView();
                foreach (var p in action.GivenPoints()) _shot.Mapper.ToScreen(p); // throws if outside the picture
            }
            if (early) ShowNote(call, says);
            string what = action.Describe(null);
            _ui.OnPreview(new StepPreview { Text = what, Note = call.Note });
            _log.Event("drawing", "kind", action.Kind.ToString());
            if (_options.PreviewOnly) WouldDo(what);
            _ui.OnState(AgentState.Acting, what);
            _screen.Mark();
            string answer = _ui.Draw(action, _shot.Mapper);
            _expected = Reaction.Small;
            _drew = true;
            return ToolResult.Ok(call.Id, answer);
        }

        private void WouldDo(string description)
        {
            _ui.OnActivity("Would do: " + description);
            throw new PreviewDoneException("Preview only. The first step would be: " + description + ". Nothing was carried out.");
        }

        private void ShowNote(ToolCall call, string says)
        {
            if (call.Note.Length > 0 && call.Note != _shownNote && call.Note != _policy.Wishes.ClaudeSaid) _ui.OnActivity(_shownNote = call.Note);
        }

        private void RequireCurrentView()
        {
            if (_shot == null) throw new ProtocolException("Take a screenshot first.");
            if (_shot.Epoch != _control.Epoch) throw new ProtocolException("The user took control for a while, so the screen may have changed. Check the new picture.");
            if (!_screen.IsCurrent(_shot)) throw new ProtocolException("The window moved, changed size or closed. Check the new picture.");
        }

        /// <summary>Stands for a step that waits for the whole reply.</summary>
        private const string Later = "later";

        /// <summary>Checks one action, asks if needed, and carries it out. Returns null, or why it did not happen.</summary>
        private async Task<string> ActAsync(ToolCall call, ComputerAction action, string says, bool early)
        {
            PointI at = action.HasPoint ? (action.At.HasValue ? _shot.Mapper.ToScreen(action.At.Value) : _screen.PointerPosition()) : new PointI();
            PointI to = action.Kind == ActionKind.Drag ? _shot.Mapper.ToScreen(action.To) : at;
            PointI? marker = action.HasPoint ? at : (PointI?)null;
            if (action.HasPoint) _ui.ClearSpots(at, to);

            TargetInfo target = Inspect(action, at);
            Decision decision = Judge(action, target, to, says);
            if (early)
            {
                // The rule about a missing text box remembers that it has spoken, so its answer counts at once.
                if (decision.Verdict != Verdict.LookAgain && !SafetyPolicy.MayBeginEarly(action, target, decision)) return Later;
                ShowNote(call, says);
            }
            string description = action.Describe(target);
            // Where the keyboard writes is worth a mark as well.
            RectI? box = marker.HasValue || action.Kind == ActionKind.Type && target.IsEditable ? target.Box : null;
            _ui.OnPreview(new StepPreview { Text = description, Note = call.Note, At = marker, Box = box });
            _log.Event("action", "kind", action.Kind.ToString(), "verdict", decision.Verdict.ToString(), "rule", decision.Rule);

            if (decision.Verdict == Verdict.Block)
            {
                _ui.OnActivity((decision.ForClaude == null ? "Blocked: " : "Left for you: ") + description + ". " + decision.Reason);
                if (decision.Rule == "password")
                {
                    _control.Pause(decision.Reason, PauseKind.Password);
                    return "This is a password box. The user has been asked to fill it in personally. The new picture shows where things stand.";
                }
                return decision.ForClaude ?? "The app does not allow this: " + decision.Reason + " Do not look for a way around it.";
            }

            if (decision.Verdict == Verdict.LookAgain) return decision.Reason;

            if (_options.PreviewOnly) WouldDo(description);

            bool approved = false;
            if (decision.Verdict == Verdict.Confirm)
            {
                approved = await ConfirmAsync(new ApprovalRequest
                {
                    Title = description,
                    Reason = decision.Reason,
                    FullText = decision.FullText ?? (action.Kind == ActionKind.Type ? action.Text : null),
                    ClaudeSays = says,
                    At = marker,
                    Box = box
                }).ConfigureAwait(false);
                if (!approved)
                {
                    _ui.OnActivity("Declined: " + description);
                    return "The user declined this action. Do not try to do the same thing another way. Adapt, or ask the user.";
                }
            }
            else if (decision.NoticeMs > 0)
            {
                // This cannot be brought back. The user has asked for it, so there is no question, but time to press Esc.
                _ui.OnPreview(new StepPreview { Text = "In " + decision.NoticeMs / 1000 + " seconds: " + description + ". Esc stops it.", Note = "Esc stops it. " + call.Note, At = marker, Box = box });
                _control.Sleep(decision.NoticeMs);
            }
            else _control.Sleep(_options.PreviewMs);

            // In this order, so that a hand on the mouse is noticed either way: before this line as a change, after it as a takeover.
            _ui.OnState(AgentState.Acting, description);
            RequireCurrentView();
            // Time has passed since the check above: the user was deciding, a dialog may have opened, and in some
            // apps the pointer alone swaps in another button. So look once more right before pressing anything.
            var begun = Stopwatch.StartNew();
            Action lastCheck = delegate
            {
                // If the user needed the mouse themselves for a while, it has to be the very same place as before.
                bool late = begun.ElapsedMilliseconds > 1500;
                if (late) RequireCurrentView();
                TargetInfo now = Inspect(action, at);
                Verdict v = Judge(action, now, to, says, false).Verdict;
                bool same = target.SameTargetAs(now);
                // An approval covers only what was shown.
                if (approved ? v != Verdict.Block && same : v == Verdict.Allow && (same || !late)) { _screen.Mark(); return; }
                _ui.OnActivity("Skipped, because the screen changed: " + description);
                throw new ProtocolException("The screen changed before this action could run, so it was not carried out. Check the new picture.");
            };
            _screen.Mark();
            _expected = Expect(action, target);
            action.Paste = SafetyPolicy.IsPasted(action, target);
            _drew = false;
            try { _executor.Execute(action, at, to, _control, lastCheck); }
            catch (UserInterruptException) { _ui.OnActivity("Interrupted: " + description); throw; }
            _policy.NoteExecuted(action, target);
            _acted++;
            _ui.OnActivity(description);
            return null;
        }

        private static readonly HashSet<string> QuietKeys = new HashSet<string> { "A", "C", "X", "V", "Z", "Y", "B", "I", "U", "LEFT", "RIGHT", "UP", "DOWN", "HOME", "END", "BACKSPACE", "DELETE", "SPACE" };

        /// <summary>How much this is likely to change on the screen.</summary>
        private static Reaction Expect(ComputerAction a, TargetInfo t)
        {
            switch (a.Kind)
            {
                case ActionKind.Click:
                case ActionKind.DoubleClick:
                    return t.IsEditable || t.ControlType == "CheckBox" || t.ControlType == "RadioButton" ? Reaction.Small : Reaction.Big;
                case ActionKind.KeyPress:
                    string main = a.Keys.LastOrDefault() ?? "";
                    return QuietKeys.Contains(main) || main.Length == 1 && a.Keys.Count == 1 ? Reaction.Small : Reaction.Big;
                case ActionKind.Type:
                    return a.Text.IndexOf('\n') >= 0 ? Reaction.Big : Reaction.Small;
                default:
                    return Reaction.Small;
            }
        }

        private TargetInfo Inspect(ComputerAction action, PointI at)
        {
            return action.HasPoint ? _inspector.AtPoint(at) : _inspector.Focused();
        }

        /// <summary>For a drag, both ends count: the drop point may be in a different, forbidden app.</summary>
        /// <param name="remember">False for the last look before pressing, which Claude never hears of.</param>
        private Decision Judge(ComputerAction action, TargetInfo target, PointI to, string says, bool remember = true)
        {
            Decision d = _policy.Evaluate(action, target, says, remember);
            if (action.Kind == ActionKind.Drag && d.Verdict != Verdict.Block)
            {
                Decision end = _policy.Evaluate(action, _inspector.AtPoint(to), "", false);
                if (end.Verdict == Verdict.Block) return end;
            }
            return d;
        }

        private async Task<bool> ConfirmAsync(ApprovalRequest ask)
        {
            await _ui.WatchUserAsync(false, _control.StopToken).ConfigureAwait(false);
            _ui.OnState(AgentState.NeedsApproval, ask.Title);
            _working.Stop();
            ApprovalAnswer answer = await _ui.AskAsync(ask, _control.StopToken).ConfigureAwait(false);
            _working.Start();
            _log.Event("approval", "answer", answer.ToString());
            if (answer == ApprovalAnswer.Stop) _control.Stop("Stopped by you.");
            if (_control.IsStopped) throw new OperationCanceledException("Stopped.");
            await WatchAsync(_control.StopToken).ConfigureAwait(false);
            _control.Checkpoint();
            return answer == ApprovalAnswer.Approve;
        }
    }
}
