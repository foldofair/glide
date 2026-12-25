using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Glide.Core;

namespace Glide.Tests
{
    // ----- stand-ins for the task loop -----

    public sealed class ScriptedModel : IAssistantModel
    {
        private readonly Queue<Func<ModelTurn>> _turns = new Queue<Func<ModelTurn>>();
        private int _id;

        /// <summary>What came with each request: the results as "OK", "image" or "error:" and the text, then anything the user said.</summary>
        public readonly List<List<string>> Seen = new List<List<string>>();
        public List<string> Last { get { return Seen[Seen.Count - 1]; } }
        public bool Abandoned;
        /// <summary>What Claude says each step is for.</summary>
        public string Note = "";

        /// <summary>Each step is "name json", for example: left_click {"coordinate":[1,2]}</summary>
        public ScriptedModel Act(params string[] steps)
        {
            string note = Note;
            _turns.Enqueue(() => Turn(note, steps));
            return this;
        }

        public ModelTurn Turn(string note, params string[] steps)
        {
            var t = new ModelTurn { Message = "Working on it." };
            foreach (string s in steps)
            {
                int space = s.IndexOf(' ');
                t.Calls.Add(new ToolCall { Id = "c/" + _id++, Name = space < 0 ? s : s.Substring(0, space), Input = space < 0 ? null : Json.ReadObject(s.Substring(space)), Note = note });
            }
            return t;
        }

        /// <summary>A reply that takes its time. The function gives out steps early, as the real connection does, and returns the whole reply.</summary>
        public ScriptedModel Arriving(Func<Action<ToolCall>, ModelTurn> reply)
        {
            _slow = true;
            _turns.Enqueue(() => { Action<ToolCall> to = Ahead; return reply(c => { if (to != null) to(c); }); });
            return this;
        }

        private bool _slow;

        public ScriptedModel Say(string text) { _turns.Enqueue(() => new ModelTurn { Message = text }); return this; }
        public ScriptedModel Fail(string text) { _turns.Enqueue(() => { throw new AssistantException(text, "test"); }); return this; }

        /// <summary>Like Act, but something happens while Claude is still thinking.</summary>
        public ScriptedModel While(Action happens, params string[] steps)
        {
            Act(steps);
            var all = _turns.ToList();
            var last = all.Last();
            all[all.Count - 1] = () => { happens(); return last(); };
            _turns.Clear();
            all.ForEach(_turns.Enqueue);
            return this;
        }

        public Task<ModelTurn> NextAsync(IList<ToolResult> answers, string userText, EncodedImage screen, CancellationToken stop)
        {
            var seen = answers.Select(r => (r.IsError ? "error:" : "") + string.Join("+", new[] { r.Text, r.Image == null ? null : "image" }.Where(p => p != null))).ToList();
            if (userText != null) seen.Add("user:" + userText + (screen == null ? "" : "+image"));
            Seen.Add(seen);
            Func<ModelTurn> next = _turns.Dequeue();
            return _slow ? Task.Run(next) : Task.FromResult(next());
        }

        public void Abandon() { Abandoned = true; }
        public Action<ToolCall> Ahead { get; set; }
    }
    public sealed class FakeDesk : IScreen, ITargetInspector, IActionExecutor, ISessionUi
    {
        public readonly RunControl Control = new RunControl();
        public readonly List<string> Done = new List<string>();
        public readonly List<ApprovalRequest> Asked = new List<ApprovalRequest>();
        public readonly List<string> Activity = new List<string>();
        public Func<ApprovalRequest, ApprovalAnswer> Decide = r => ApprovalAnswer.Approve;
        public Func<TargetInfo> Target = () => new TargetInfo { Window = new IntPtr(1), ProcessId = 7, ProcessName = "notepad", ElementName = "Text editor", ControlType = "Edit", Resolved = true, IsEditable = true };
        public Action<ComputerAction> OnExecute = a => { };
        /// <summary>When it asks. The tests about questions need some, so this is not how Glide comes.</summary>
        public ApprovalMode Mode = ApprovalMode.Unasked;
        public bool Current = true;
        /// <summary>How often the screen cannot be read before it can, and whether that is for good.</summary>
        public int Locked;
        public bool Gone;
        public int Captures;
        public int TimesWatched;
        /// <summary>Whether this spot has changed since the last picture.</summary>
        public Func<PointI, bool> Different = p => false;
        /// <summary>Whether something happens while Claude waits for it.</summary>
        public bool Changes = true;
        public readonly List<string> Previews = new List<string>();
        /// <summary>What the screen was given time for.</summary>
        public readonly List<Reaction> Settled = new List<Reaction>();
        /// <summary>What the screen looks like.</summary>
        public EncodedImage Picture = new EncodedImage { Bytes = new byte[] { 1, 2, 3 }, MediaType = "image/png", Width = 1920, Height = 1080 };

        public Screenshot Capture()
        {
            if (Locked > 0) { Locked--; throw new ScreenUnavailableException("The screen is locked.", Gone); }
            Captures++;
            return new Screenshot { Image = Picture, Mapper = new CoordinateMapper(new RectI(0, 0, 3840, 2160), 1920, 1080) };
        }

        public EncodedImage CaptureRegion(RectI r) { Done.Add("zoom " + r); return Picture; }
        public bool IsCurrent(Screenshot s) { return Current; }
        public PointI PointerPosition() { return new PointI(500, 600); }
        public void Mark() { }
        public void Settle(Reaction expected, RunControl control) { Settled.Add(expected); }
        public bool LooksDifferent(PointI p) { return Different(p); }
        public void Hold(bool on) { Held.Add(on); }
        public readonly List<bool> Held = new List<bool>();
        public bool WaitForChange(RectI? area, int longestMs, RunControl control) { Done.Add("wait " + longestMs + (area.HasValue ? " " + area.Value : "")); return Changes; }
        public TargetInfo AtPoint(PointI p) { return Target(); }
        public TargetInfo Focused() { return Target(); }
        public void Execute(ComputerAction a, PointI at, PointI to, RunControl c, Action lastCheck) { c.Checkpoint(); lastCheck(); OnExecute(a); Done.Add(a.Kind + (a.HasPoint ? " " + at : "")); }
        public void OnState(AgentState s, string d) { lock (States) States.Add(s); }
        public readonly List<AgentState> States = new List<AgentState>();
        public void OnPreview(StepPreview p) { lock (Previews) Previews.Add(p == null ? "" : p.Text); }
        public string Shown() { lock (Previews) return string.Join("|", Previews); }
        public void OnActivity(string t) { Activity.Add(t); }
        public void OnSteps(int steps) { }
        public string Draw(ComputerAction a, CoordinateMapper map) { Drawn.Add(a.Name + " " + a.Id); return OnDraw(a, map); }
        public Func<ComputerAction, CoordinateMapper, string> OnDraw = (a, map) => "OK, id " + a.Id;
        public readonly List<string> Drawn = new List<string>();
        public void ClearSpots(params PointI[] p) { }
        public Task WatchUserAsync(bool on, CancellationToken stop) { if (on) TimesWatched++; return Task.FromResult(0); }
        public Task<ApprovalAnswer> AskAsync(ApprovalRequest r, CancellationToken stop) { Asked.Add(r); return Task.FromResult(Decide(r)); }

        public AgentSession Session(IAssistantModel m, SessionOptions o = null, PolicyOptions p = null, SafeLog log = null)
        {
            return new AgentSession(m, this, this, this, new SafetyPolicy(p ?? new PolicyOptions { Mode = Mode }), this, Control, o ?? new SessionOptions(), log ?? new SafeLog(null));
        }

        /// <summary>An instruction that allows nothing with consequences, so whatever has some needs a question.</summary>
        public RunResult Run(IAssistantModel m, SessionOptions o = null, PolicyOptions p = null, SafeLog log = null) { return Ask("do something", m, o, p, log); }

        public RunResult Ask(string instruction, IAssistantModel m, SessionOptions o = null, PolicyOptions p = null, SafeLog log = null)
        {
            var t = Session(m, o, p, log).RunAsync(instruction);
            if (!t.Wait(10000)) throw new Exception("the loop hung");
            return t.Result;
        }

        public void TargetIs(string type, string name) { Target = () => new TargetInfo { Window = new IntPtr(1), ProcessId = 7, ProcessName = "mail", ElementName = name, ControlType = type, Resolved = true }; }
    }

    [Suite]
    public static class SessionTests
    {
        private const string Click = "left_click {\"coordinate\":[100,200]}";
        private const string TypeHi = "type {\"text\":\"hi\"}";

        /// <summary>A screenshot shows what is new, like any other look. If nothing was done since the last one, Claude has lost track and wants everything.</summary>
        public static void AScreenshotFirstShowsEverything()
        {
            var d = new FakeDesk();
            int whole = 0;
            EncodedImage all = d.Picture;
            d.Picture = new EncodedImage { Width = 1920, Height = 1080, Look = 2, Before = 1, Parts = new List<EncodedImage>(), TakeWhole = () => { whole++; return all; } };
            d.Run(new ScriptedModel().Act(Click, "screenshot").Say("Done."));
            Check.Equal(0, whole, "after a step");
            d.Run(new ScriptedModel().Act("screenshot").Say("Done."));
            Check.Equal(1, whole, "as the first action");
        }

        public static void LooksActsAndFinishes()
        {
            var d = new FakeDesk();
            var m = new ScriptedModel().Act("screenshot").Act(Click, TypeHi).Say("All done.");
            var r = d.Run(m);
            Check.Equal("Finished: All done.", r.State + ": " + r.Message, "result");
            Check.Equal("Click 201,401|Type", string.Join("|", d.Done), "real positions on a 4K screen");
            Check.Equal("user:do something+image", string.Join("|", m.Seen[0]), "the instruction comes with a picture");
            Check.Equal("image", string.Join("|", m.Seen[1]), "a screenshot is its own answer");
            Check.Equal("OK|OK+image", string.Join("|", m.Last), "one answer each, and a fresh picture at the end");
            Check.Equal(3, r.Steps, "steps");
            Check.That(!m.Abandoned, "the conversation stays open for a follow-up");
        }

        public static void StopsABatchAtTheFirstFailure()
        {
            var d = new FakeDesk();
            var m = new ScriptedModel().Act("screenshot").Act(Click, "left_click {\"coordinate\":[5000,1]}", TypeHi, "screenshot").Say("ok");
            d.Run(m);
            Check.Equal("OK", m.Last[0], "first");
            Check.Contains("error:Error: That position is outside", m.Last[1], "second");
            Check.Equal("error:" + AgentSession.HaltText, m.Last[2], "third");
            Check.Equal("error:" + AgentSession.HaltText + "+image", m.Last[3], "fourth, with a fresh picture to go on from");
            Check.Equal(1, d.Done.Count, "only the first ran");
        }

        public static void BeginsAtOnceWithTheFirstPicture()
        {
            var d = new FakeDesk();
            var m = new ScriptedModel().Act(Click).Say("ok");
            Check.Equal(2, d.Run(m).Steps, "no reply is spent on looking");
            Check.Equal("Click 201,401", d.Done.Single(), "acts on the picture that came with the instruction");
        }

        public static void AskingForItIsThePermission()
        {
            var d = new FakeDesk { Decide = r => ApprovalAnswer.Decline };
            d.TargetIs("Button", "Send");
            Check.Equal("Finished", d.Ask("Send Dana a message that I am late", new ScriptedModel().Act(Click).Say("Sent.")).State.ToString(), "result");
            Check.Equal("0/Click 201,401", d.Asked.Count + "/" + d.Done.Single(), "sent without a question");

            d = new FakeDesk { Decide = r => ApprovalAnswer.Decline };
            d.TargetIs("Button", "Send");
            d.Ask("Write Dana a message that I am late, but don't send it", new ScriptedModel().Act(Click).Say("ok"));
            Check.Equal("1/0", d.Asked.Count + "/" + d.Done.Count, "asks if it was not wanted");

            // Asked for later, while the task is running.
            d = new FakeDesk { Decide = r => ApprovalAnswer.Decline };
            AgentSession s = null;
            var m = new ScriptedModel().While(() => { s.AddUserNote("okay, send it now", true); d.TargetIs("Button", "Send"); }, Click).Say("Sent.");
            s = d.Session(m);
            Check.That(s.RunAsync("Write Dana a message").Wait(5000), "finishes");
            Check.Equal("0/1", d.Asked.Count + "/" + d.Done.Count, "a later wish counts as well");
            Check.Equal("OK+image|user:(spoken) okay, send it now", string.Join("|", m.Last), "Claude hears that it was spoken");
        }

        public static void WithoutQuestionsClaudeLooksTwice()
        {
            var d = new FakeDesk { Mode = ApprovalMode.Never };
            d.TargetIs("Button", "Send");
            var m = new ScriptedModel().Act(Click, TypeHi).Act(Click).Say("Sent.");
            RunResult r = d.Ask("open the chat with Dana", m);
            Check.Equal("Finished/0/Click 201,401", r.State + "/" + d.Asked.Count + "/" + string.Join("|", d.Done), "it goes through the second time, and nobody was asked");
            Check.Contains("error:" + SafetyPolicy.HeldBack, m.Seen[1][0], "Claude is told why it did not at first");
            Check.Equal("error:" + AgentSession.HaltText + "+image", m.Seen[1][1], "and gets a new picture");
            Check.That(!d.States.Contains(AgentState.Paused) && !d.States.Contains(AgentState.NeedsApproval), "the user sees nothing of it");
        }

        public static void WhatCostsMoneyIsLeftReady()
        {
            var d = new FakeDesk { Mode = ApprovalMode.Never };
            d.TargetIs("Button", "Place your order");
            var m = new ScriptedModel().Act(Click).Say("The shirt is in the cart for $20.");
            RunResult r = d.Ask("put the blue shirt in the cart", m);
            Check.Equal("Finished/0/0", r.State + "/" + d.Asked.Count + "/" + d.Done.Count, "nothing pressed, nobody asked");
            Check.Contains("Leave everything ready", m.Last[0], "Claude is told what to do instead");
            Check.Contains("Left for you: Click \u201CPlace your order\u201D", string.Join("|", d.Activity), "and the user sees it in the list");
        }

        public static void MarksWhatWasSpoken()
        {
            var m = new ScriptedModel().Say("ok");
            Check.That(new FakeDesk().Session(m).RunAsync("open the mail from Sean", true).Wait(5000), "finishes");
            Check.Equal("user:(spoken) open the mail from Sean+image", m.Last.Single(), "so that Claude allows for misheard names");
            m = new ScriptedModel().Say("ok");
            Check.That(new FakeDesk().Session(m).RunAsync("open the mail from Sean", true, true).Wait(5000), "finishes");
            Check.Equal("user:(spoken, unclear) open the mail from Sean+image", m.Last.Single(), "and for more than that if the speech engine was not sure");
        }

        public static void WhatIsSaidTooLateIsNotLost()
        {
            var d = new FakeDesk();
            AgentSession s = d.Session(new ScriptedModel().Say("ok"));
            Check.That(s.RunAsync("open the mail").Wait(5000), "finishes");
            s.AddUserNote("and now the next one", true, true);
            UserNote late = s.TakeUnread().Single();
            Check.Equal("and now the next one/True/True", late.Text + "/" + late.Spoken + "/" + late.Unclear, "it is there for the next task");
            Check.Equal(0, s.TakeUnread().Count, "once");
        }

        public static void DoesNotActOnAnOutdatedPicture()
        {
            var d = new FakeDesk { Different = p => p.X == 201 };
            var m = new ScriptedModel().Act(TypeHi, Click, TypeHi).Act(Click).Act(Click).Say("ok");
            d.Run(m);
            Check.Contains("error:Nothing was carried out yet, because the screen has changed", m.Seen[1][0], "Claude is told");
            Check.Equal("error:" + AgentSession.HaltText + "+image", m.Seen[1][2], "and gets a new picture");
            Check.Equal("Click 201,401", string.Join("|", d.Done), "where nothing ever rests, the third try goes ahead");

            d = new FakeDesk { Different = p => p.X > 300 };
            d.Run(new ScriptedModel().Act(Click).Say("ok"));
            Check.Equal(1, d.Done.Count, "changes elsewhere do not matter");
        }

        public static void WhatCannotBeBroughtBackCanBeStoppedInTime()
        {
            var d = new FakeDesk();
            d.TargetIs("Button", "Delete permanently");
            var run = Task.Run(() => d.Session(new ScriptedModel().Act(Click).Say("ok")).RunAsync("delete the old report permanently"));
            for (int i = 0; i < 200 && !d.Shown().Contains("Esc stops it"); i++) Thread.Sleep(10);
            Check.Contains("In 2 seconds: ", d.Shown(), "announced");
            Thread.Sleep(200);
            Check.Equal("0/0", d.Asked.Count + "/" + d.Done.Count, "no question, and nothing has happened yet");
            d.Control.Stop("Stopped by you.");
            Check.That(run.Wait(2000), "ends at once");
            Check.Equal(0, d.Done.Count, "nothing was deleted");
        }

        public static void LooksAgainWithoutBotheringTheUser()
        {
            var d = new FakeDesk();
            d.TargetIs("Button", "Bold");
            var m = new ScriptedModel().Act(TypeHi).Act(TypeHi).Say("ok");
            d.Run(m);
            Check.Contains("No text box seems to be selected", m.Seen[1][0], "Claude is told");
            Check.Equal("0/Type", d.Asked.Count + "/" + d.Done.Single(), "and may insist, without a question");
        }

        public static void WaitsForSomethingToHappen()
        {
            var d = new FakeDesk();
            var m = new ScriptedModel().Act("wait {\"duration\":20,\"until_change\":true,\"region\":[100,100,300,200]}").Say("ok");
            d.Run(m);
            Check.Contains("OK", d.Run(new ScriptedModel().Act("wait {\"duration\":0.1}").Say("ok")).Message.ToUpperInvariant(), "a plain wait");
            Check.Equal("wait 20000 200,200 400x200", d.Done.Single(), "watches the chosen part of the real screen");
            Check.Contains("Something changed after ", m.Last[0], "and says how it went");
            d = new FakeDesk { Changes = false };
            m = new ScriptedModel().Act("wait {\"duration\":2,\"until_change\":true}").Say("ok");
            d.Run(m);
            Check.Contains("Nothing changed for ", m.Last[0], "or that nothing came");
        }

        public static void GivesTheScreenTimeToReact()
        {
            var d = new FakeDesk();
            d.Run(new ScriptedModel().Act(Click, TypeHi, "key {\"text\":\"Return\"}").Say("ok"));
            Check.Equal("Between|Between|Big", string.Join("|", d.Settled), "a moment between actions, and rest before the picture");
        }

        public static void AsksAndHonoursADecline()
        {
            var d = new FakeDesk { Decide = r => ApprovalAnswer.Decline };
            d.TargetIs("Button", "Send");
            var m = new ScriptedModel().Act("screenshot").Act(Click, TypeHi).Say("Understood.");
            d.Run(m);
            Check.Equal(1, d.Asked.Count, "asked once");
            Check.Contains("Send", d.Asked[0].Title, "the question names the button");
            Check.Equal("Working on it.", d.Asked[0].ClaudeSays, "with Claude's explanation");
            Check.Equal(0, d.Done.Count, "nothing ran");
            Check.Equal("error:" + AgentSession.HaltText + "+image", m.Last[1], "the step after it is skipped");
            Check.Contains("declined", m.Last[0], "Claude is told");
        }

        public static void ShowsTheExactTextBeforeTypingIt()
        {
            var d = new FakeDesk();
            var m = new ScriptedModel().Act("screenshot").Act("type {\"text\":\"card 4242 4242 4242 4242\"}").Say("ok");
            d.Run(m);
            Check.Equal("card 4242 4242 4242 4242", d.Asked.Single().FullText, "full text");
            Check.Equal("Type", d.Done.Single(), "typed after approval");
        }

        public static void DoesNotActIfTheScreenChangedDuringApproval()
        {
            var d = new FakeDesk();
            d.TargetIs("Button", "Send");
            d.Decide = r => { d.TargetIs("Button", "Delete all"); return ApprovalAnswer.Approve; };
            var m = new ScriptedModel().Act("screenshot").Act(Click).Say("ok");
            d.Run(m);
            Check.Equal(0, d.Done.Count, "approval for Send does not cover Delete all");
            Check.Contains("screen changed", m.Last[0], "Claude is told");
        }

        public static void DoesNotActIfARiskyButtonAppearsJustBeforeTheClick()
        {
            var d = new FakeDesk();
            int looks = 0;
            d.Target = () => new TargetInfo { Window = new IntPtr(1), ProcessId = 7, ProcessName = "mail", ElementName = looks++ == 0 ? "Open" : "Delete", ControlType = "Button", Resolved = true };
            var m = new ScriptedModel().Act("screenshot").Act(Click).Say("ok");
            d.Run(m);
            Check.Equal(0, d.Done.Count, "nothing ran");
            Check.Contains("screen changed", m.Last[0], "Claude is told");
        }

        public static void DoesNotActIfTheWindowMoved()
        {
            var d = new FakeDesk();
            var m = new ScriptedModel().Act("screenshot").Act(Click).Say("ok");
            d.Current = false;
            d.Run(m);
            Check.Equal(0, d.Done.Count, "nothing ran");
            Check.Contains("window moved", m.Last[0], "Claude is told");
        }

        public static void StopDuringApprovalEndsTheTask()
        {
            var d = new FakeDesk { Decide = r => ApprovalAnswer.Stop };
            d.TargetIs("Button", "Send");
            var m = new ScriptedModel().Act("screenshot").Act(Click).Say("never reached");
            var r2 = d.Run(m);
            Check.Equal(AgentState.Stopped, r2.State, "state");
            Check.Equal(0, d.Done.Count, "nothing ran");
            Check.Equal(2, m.Seen.Count, "no further request");
            Check.That(m.Abandoned, "the connection to Claude is closed");
        }

        public static void ShowsWhatEachStepIsFor()
        {
            var d = new FakeDesk();
            d.TargetIs("Button", "Send");
            var m = new ScriptedModel { Note = "I'll send the message." }.Act("screenshot").Act(Click, Click).Say("ok");
            d.Run(m);
            Check.Equal("I'll send the message.", d.Asked[0].ClaudeSays, "the question shows it");
            Check.Equal(2, d.Activity.Count(a => a == "I'll send the message."), "and the list shows it once for each reply");
        }

        public static void TakingOverMakesClaudeLookAgain()
        {
            var d = new FakeDesk();
            bool first = true;
            d.OnExecute = a =>
            {
                if (!first) return;
                first = false;
                d.Control.Pause("moved");
                Task.Delay(80).ContinueWith(t => d.Control.Resume());
                d.Control.Checkpoint();
            };
            var m = new ScriptedModel().Act("screenshot").Act(Click, TypeHi).Act(TypeHi).Say("ok");
            var r = d.Run(m);
            Check.Equal(AgentState.Finished, r.State, "carries on afterwards");
            Check.Contains("The user took control", m.Seen[2][0], "Claude is told");
            Check.Equal("error:" + AgentSession.HaltText + "+image", m.Seen[2][1], "and gets a new picture, taken after the user is done");
            Check.Equal("Type", string.Join("|", d.Done), "only the step after that picture ran");
        }
        /// <summary>A click or a key by the user comes and goes. The loop waits for that, and does not call it a pause.</summary>
        public static void AHandOnTheMouseIsWaitedOut()
        {
            var d = new FakeDesk();
            bool first = true;
            d.OnExecute = a =>
            {
                if (!first) return;
                first = false;
                d.Control.Pause("The user clicked.", PauseKind.Hands);
                int epoch = d.Control.Epoch;
                Task.Delay(80).ContinueWith(t => d.Control.GoOn(epoch));
                d.Control.Checkpoint();
            };
            var m = new ScriptedModel().Act(Click).Act(Click).Say("ok");
            Check.Equal(AgentState.Finished, d.Run(m).State, "goes on by itself");
            Check.Contains("The user took control for a moment", m.Seen[1][0], "Claude is told");
            Check.Equal("Click 201,401", d.Done.Single(), "and does it again");
            Check.That(!d.States.Contains(AgentState.Paused), "nothing says that it is paused");
        }

        public static void KeepsWatchingAfterATakeoverWhileClaudeThinks()
        {
            var d = new FakeDesk();
            var m = new ScriptedModel().Act("screenshot").While(() => { d.Control.Pause("moved"); d.Control.Resume(); }, Click).Say("ok");
            d.Run(m);
            Check.Equal(2, d.TimesWatched, "watching starts again after the pause");
            Check.Equal(0, d.Done.Count, "and the old positions are not used");
            Check.Contains("the screen may have changed", m.Last[0], "Claude is told");
        }

        public static void PasswordBoxesHandOverToTheUser()
        {
            var d = new FakeDesk();
            d.Target = () => new TargetInfo { Window = new IntPtr(1), ProcessName = "chrome", ControlType = "Edit", ElementName = "Password", IsPassword = true, IsEditable = true, Resolved = true };
            var m = new ScriptedModel().Act("screenshot").Act(TypeHi).Say("ok");
            var run = d.Session(m).RunAsync("x");
            for (int i = 0; i < 200 && !d.Control.IsPaused; i++) Thread.Sleep(10);
            Check.That(d.Control.IsPassing && d.Control.Kind == PauseKind.Password, "paused for the user, until the password is there");
            Check.Contains("password", d.Control.PauseReason, "says why");
            for (int i = 0; i < 200 && !d.States.Contains(AgentState.Paused); i++) Thread.Sleep(10);
            Check.That(d.States.Contains(AgentState.Paused), "and that shows");
            d.Control.GoOn(d.Control.Epoch);
            Check.That(run.Wait(5000), "finishes after that");
            Check.Equal(0, d.Done.Count, "nothing typed");
        }

        public static void PreviewOnlyCarriesOutNothing()
        {
            var d = new FakeDesk();
            var m = new ScriptedModel().Act("screenshot").Act(Click);
            var r = d.Run(m, new SessionOptions { PreviewOnly = true });
            Check.Equal(AgentState.Finished, r.State, "state");
            Check.Contains("Nothing was carried out", r.Message, "message");
            Check.Equal(0, d.Done.Count, "nothing ran");
            Check.That(m.Abandoned, "the reply that was left open is closed");
        }

        public static void PassesOnWhatTheUserAdds()
        {
            var d = new FakeDesk();
            AgentSession s = null;
            var m = new ScriptedModel().Act("screenshot").Act(Click).Say("Done.");
            d.OnExecute = a => s.AddUserNote("make it blue");
            s = d.Session(m);
            Check.That(s.RunAsync("x").Wait(5000), "finishes");
            Check.Equal("OK+image|user:make it blue", string.Join("|", m.Last), "arrives with the results");

            d = new FakeDesk();
            m = new ScriptedModel().Act("screenshot").While(() => s.AddUserNote("and now red")).Say("Changed.");
            s = d.Session(m);
            var run = s.RunAsync("x");
            Check.That(run.Wait(5000), "finishes");
            Check.Equal("user:and now red+image", string.Join("|", m.Last), "a late one makes Claude go on");
            Check.Equal("Changed.", run.Result.Message, "the last word counts");
            Check.Contains("Working on it.", string.Join("|", d.Activity), "the earlier one is still shown");
        }
        public static void KeepsToItsLimits()
        {
            var m = new ScriptedModel();
            for (int i = 0; i < 10; i++) m.Act("screenshot");
            var r = new FakeDesk().Run(m, new SessionOptions { MaxSteps = 4 });
            Check.Equal("Failed/4", r.State + "/" + m.Seen.Count, "stops after four requests");
            Check.That(m.Abandoned, "the connection to Claude is closed");
        }

        public static void OnlyWorkCountsTowardsTheTimeLimit()
        {
            var limit = new SessionOptions { MaxMinutes = 0.01 }; // 0.6 seconds
            var d = new FakeDesk { Decide = r => { Thread.Sleep(800); return ApprovalAnswer.Approve; } };
            d.TargetIs("Button", "Send");
            d.OnExecute = a => { d.Control.Pause("moved"); Task.Delay(800).ContinueWith(t => d.Control.Resume()); d.Control.Checkpoint(); };
            Check.Equal("ok", d.Run(new ScriptedModel().Act("screenshot").Act(Click).Say("ok"), limit).Message, "not the time for a decision or a pause");
            Check.Contains("limit of 0", new FakeDesk().Run(new ScriptedModel().Act("screenshot").While(() => Thread.Sleep(800), "screenshot").Say("ok"), limit).Message, "but the time Claude takes");
        }

        public static void WaitsOutALockedScreen()
        {
            var d = new FakeDesk { Locked = 2 };
            var r = d.Run(new ScriptedModel().Act("screenshot").Say("ok"));
            Check.Equal(AgentState.Finished, r.State, "carries on by itself once the screen is back");
            Check.Equal(2, d.Captures, "the first picture and the one Claude asked for");
            Check.Equal(1, d.States.Count(s => s == AgentState.Waiting), "says once that it is waiting");
        }

        public static void AWindowThatIsGoneEndsTheTask()
        {
            var d = new FakeDesk { Locked = 1000, Gone = true };
            var r = d.Run(new ScriptedModel().Say("never reached"), new SessionOptions { GoneMs = 500 });
            Check.Equal("Failed: The screen is locked.", r.State + ": " + r.Message, "with the reason, and not for ever");
            Check.That(d.Locked > 990 && d.Locked < 999, "after a few more tries: " + (1000 - d.Locked));
        }

        public static void AProblemEndsTheTaskWithItsReason()
        {
            var d = new FakeDesk();
            var m = new ScriptedModel().Act("screenshot").Fail("You\u2019ve reached the limit of your plan.");
            var r = d.Run(m);
            Check.Equal("Failed: You\u2019ve reached the limit of your plan.", r.State + ": " + r.Message, "result");
            Check.That(m.Abandoned, "the connection to Claude is closed");
        }
        public static void ZoomAndPointerAnswerInScreenshotTerms()
        {
            var d = new FakeDesk();
            var m = new ScriptedModel().Act("screenshot").Act("cursor_position", "zoom {\"region\":[100,100,300,200]}").Say("ok");
            d.Run(m);
            Check.Equal("X=250, Y=300|image", string.Join("|", m.Last), "answers");
            Check.Equal("zoom 200,200 400x200", d.Done.Single(), "zoom area in real pixels");
        }

        public static void RefusesWhatIsNotOnOffer()
        {
            var d = new FakeDesk();
            var m = new ScriptedModel().Act("screenshot").Act("left_mouse_down").Say("ok");
            d.Run(m);
            Check.Contains("not available", m.Last[0], "holding a button down");
            Check.Equal(0, d.Done.Count, "nothing ran");
        }
        public static void TheLogHoldsNothingPrivate()
        {
            string path = Path.Combine(Temp.Folder(), "glide.log");
            var d = new FakeDesk();
            d.Target = () => new TargetInfo { Window = new IntPtr(1), ProcessName = "notepad", WindowTitle = "Diary of Dana", ElementName = "Secret page", ControlType = "Edit", IsEditable = true, Resolved = true };
            var m = new ScriptedModel().Act("screenshot").Act(Click, "type {\"text\":\"my private words 4242 4242 4242 4242\"}").Say("I wrote the diary entry.");
            d.Session(m, null, null, new SafeLog(path)).RunAsync("write in my diary").Wait(5000);
            string log = File.ReadAllText(path);
            Check.Contains("\"rule\":\"sensitive-text\"", log, "rules are logged");
            foreach (string s in new[] { "diary", "Dana", "Secret page", "private", "4242" }) Check.Lacks(s, log, "log");
        }
    }

    /// <summary>Writes down input events and moves nothing.</summary>
    public sealed class Recorder : IInputDevice
    {
        public readonly List<string> Events = new List<string>();
        public Action<string> After = e => { };
        public IntPtr Front = new IntPtr(1);
        /// <summary>Where the pointer is.</summary>
        public PointI At = new PointI(10, 10);
        private void Add(string e) { Events.Add(e); After(e); }
        public void Move(PointI p) { At = p; Add("move " + p); }
        public void Button(MouseButton b, bool down) { Add(b + (down ? " down" : " up")); }
        public void Wheel(int d, bool h) { Add((h ? "hwheel " : "wheel ") + d); }
        public void Key(ushort vk, bool down) { Add("key " + vk.ToString("X2") + (down ? " down" : " up")); }
        public void Characters(string s) { Add("char " + s); }
        public PointI Pointer() { return At; }
        public IntPtr Foreground() { return Front; }
        public string NonMoves() { return string.Join("|", Events.Where(e => !e.StartsWith("move"))); }

        /// <summary>Everything pressed has been let go.</summary>
        public void AssertNothingHeld()
        {
            foreach (string down in Events.Where(e => e.EndsWith(" down")).Distinct())
                Check.Equal(Events.Count(e => e == down), Events.Count(e => e == down.Replace(" down", " up")), "released: " + down);
        }
    }

    [Suite(Timed = true)]
    public static class ExecutorTests
    {
        private static ComputerAction Do(string member, string json) { return ComputerAction.Parse(member, Json.ReadObject(json)); }
        private static void Run(Recorder r, ComputerAction a, RunControl c, PointI at, PointI to) { new InputExecutor(r, () => true).Execute(a, at, to, c, () => { }); }
        private static Recorder Run(ComputerAction a) { var r = new Recorder(); Run(r, a, new RunControl(), new PointI(300, 400), new PointI(700, 500)); return r; }

        public static void ClicksWhereItShould()
        {
            var r = Run(Do("double_click", "{\"coordinate\":[1,1]}"));
            Check.Equal("move 300,400", r.Events.Last(e => e.StartsWith("move")), "position");
            Check.Equal("Left down|Left up|Left down|Left up", r.NonMoves(), "buttons");
            Check.Equal("key 11 down|Left down|Left up|key 11 up", Run(Do("left_click", "{\"coordinate\":[1,1],\"text\":\"ctrl\"}")).NonMoves(), "ctrl+click");
        }

        public static void ChecksOnceMoreWithThePointerInPlace()
        {
            foreach (string s in new[] { "left_click {\"coordinate\":[1,1],\"text\":\"ctrl\"}", "left_click_drag {\"start_coordinate\":[1,1],\"coordinate\":[9,9]}", "scroll {\"coordinate\":[1,1],\"scroll_direction\":\"down\",\"scroll_amount\":2}", "key {\"text\":\"ctrl+s\"}", "type {\"text\":\"hi\"}" })
            {
                var r = new Recorder();
                ComputerAction a = Do(s.Substring(0, s.IndexOf(' ')), s.Substring(s.IndexOf(' ')));
                Check.Throws<ProtocolException>(() => new InputExecutor(r, () => true).Execute(a, new PointI(300, 400), new PointI(700, 500), new RunControl(), () => { r.Events.Add("check"); throw new ProtocolException("changed"); }), s);
                Check.Equal("check", r.NonMoves(), "nothing pressed: " + s);
                if (a.HasPoint) Check.Equal("move 300,400|check", string.Join("|", r.Events.Skip(r.Events.Count - 2)), "pointer in place: " + s);
            }
        }

        public static void ScrollsTheRightWay()
        {
            Check.Equal("wheel -120|wheel -120", Run(Do("scroll", "{\"scroll_direction\":\"down\",\"scroll_amount\":2}")).NonMoves(), "down");
            Check.Equal("hwheel 120", Run(Do("scroll", "{\"scroll_direction\":\"right\",\"scroll_amount\":1}")).NonMoves(), "right");
        }

        public static void KnowsAboutSwappedMouseButtons()
        {
            Check.Equal(Native.MOUSEEVENTF_LEFTDOWN, SendInputDevice.ButtonFlag(MouseButton.Left, true, false), "usual");
            Check.Equal(Native.MOUSEEVENTF_RIGHTDOWN, SendInputDevice.ButtonFlag(MouseButton.Left, true, true), "left-handed click");
            Check.Equal(Native.MOUSEEVENTF_LEFTUP, SendInputDevice.ButtonFlag(MouseButton.Right, false, true), "left-handed right-click");
            Check.Equal(Native.MOUSEEVENTF_MIDDLEUP, SendInputDevice.ButtonFlag(MouseButton.Middle, false, true), "middle stays");
        }

        public static void PressesKeysAndTypesText()
        {
            Check.Equal("key 10 down|key 41 down|key 41 up|key 10 up", Run(Do("key", "{\"text\":\"A\"}")).NonMoves(), "capital letter");
            Check.Equal("key 11 down|key 41 down|key 41 up|key 11 up", Run(Do("key", "{\"text\":\"ctrl+A\"}")).NonMoves(), "ctrl+A means ctrl+a");
            Check.Equal("key 11 down|key 53 down|key 53 up|key 11 up", Run(Do("key", "{\"text\":\"ctrl+s\"}")).NonMoves(), "ctrl+s");
            Check.Equal("key 5B down|key 5B up", Run(Do("key", "{\"text\":\"super\"}")).NonMoves(), "Windows key");
            Check.Equal("char a|key 0D down|key 0D up|key 09 down|key 09 up|char \u00e9|char \ud83d\ude00", Run(Do("type", "{\"text\":\"a\\r\\n\\t\\u00e9\\ud83d\\ude00\"}")).NonMoves(), "text with line break, tab, accent and emoji");
        }

        public static void PauseStopsBeforeTheNextEventAndLetsGo()
        {
            var c = new RunControl();
            var r = new Recorder();
            r.After = e => { if (e == "char c") c.Pause("test"); };
            Check.Throws<UserInterruptException>(() => Run(r, Do("type", "{\"text\":\"abcdef\"}"), c, new PointI(), new PointI()), "typing");
            Check.Equal("char a|char b|char c", r.NonMoves(), "nothing after the pause");

            c = new RunControl();
            r = new Recorder();
            r.After = e => { if (e == "key 11 down") c.Stop("test"); };
            Check.Throws<OperationCanceledException>(() => Run(r, Do("key", "{\"text\":\"ctrl+s\"}"), c, new PointI(), new PointI()), "stopping");
            Check.Equal("key 11 down|key 11 up", r.NonMoves(), "ctrl released, S never pressed");
        }

        public static void AnInterruptedDragIsPutBack()
        {
            var c = new RunControl();
            var r = new Recorder();
            int moves = 0;
            r.After = e => { if (e.StartsWith("move") && r.Events.Contains("Left down") && ++moves == 5) c.Pause("test"); };
            Check.Throws<UserInterruptException>(() => Run(r, Do("left_click_drag", "{\"start_coordinate\":[1,1],\"coordinate\":[9,9]}"), c, new PointI(300, 400), new PointI(700, 500)), "drag");
            Check.Equal("move 300,400|Left up", string.Join("|", r.Events.Skip(r.Events.Count - 2)), "back to the start, then released");
            r.AssertNothingHeld();
        }

        /// <summary>The user's hand on the mouse, for an executor that only pretends to have one.</summary>
        private sealed class HandOnMouse
        {
            private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
            private long _last = -100000;
            public readonly List<bool> Told = new List<bool>();
            public long Now { get { return _clock.ElapsedMilliseconds; } }
            /// <summary>Until when it keeps moving.</summary>
            public long BusyUntil;
            public int StillFor() { if (Now < BusyUntil) _last = Now; return (int)(Now - _last); }
            /// <summary>One push, away from where the pointer was.</summary>
            public void Push(Recorder r, int by) { r.At = new PointI(r.At.X + by, r.At.Y); _last = Now; }
            public InputExecutor On(Recorder r) { return new InputExecutor(r, () => true) { MouseStillFor = StillFor, Waiting = Told.Add }; }
        }

        public static void AClickWaitsUntilTheMouseIsStill()
        {
            var r = new Recorder();
            var hand = new HandOnMouse { BusyUntil = 900 };
            long pressed = 0;
            r.After = e => { if (e == "Left down") pressed = hand.Now; };
            hand.On(r).Execute(Do("left_click", "{\"coordinate\":[1,1]}"), new PointI(300, 400), new PointI(), new RunControl(), () => { });
            Check.Equal("Left down|Left up", r.NonMoves(), "done in the end");
            Check.Equal("move 300,400", r.Events.Last(e => e.StartsWith("move")), "at the right spot");
            Check.That(pressed >= 1300, "but not while the mouse is being used: " + pressed);
            Check.Equal("True|False", string.Join("|", hand.Told), "the user is told what it is waiting for");

            hand = new HandOnMouse();
            r = new Recorder();
            hand.On(r).Execute(Do("left_click", "{\"coordinate\":[1,1]}"), new PointI(300, 400), new PointI(), new RunControl(), () => { });
            Check.That(hand.Now < 400 && hand.Told.Count == 0, "without a hand on the mouse nothing waits: " + hand.Now);

            // Typing needs no pointer.
            hand = new HandOnMouse { BusyUntil = 5000 };
            r = new Recorder();
            hand.On(r).Execute(Do("type", "{\"text\":\"abc\"}"), new PointI(), new PointI(), new RunControl(), () => { });
            Check.That(hand.Now < 400, "typing goes on while the mouse is being moved");
        }

        public static void APointerThatWasPulledAwayComesBack()
        {
            var r = new Recorder();
            var hand = new HandOnMouse();
            int checks = 0;
            // Pulled away in the last moment: after the way there, before the click.
            hand.On(r).Execute(Do("left_click", "{\"coordinate\":[1,1]}"), new PointI(300, 400), new PointI(), new RunControl(), () => { if (++checks == 1) hand.Push(r, 90); });
            Check.Equal("2/Left down|Left up", checks + "/" + r.NonMoves(), "looked at again, then clicked once");
            Check.Equal("move 300,400", r.Events.Last(e => e.StartsWith("move")), "at the right spot");

            r = new Recorder();
            r.After = e => { if (e.StartsWith("move")) r.At = new PointI(5, 5); };
            var x = Check.Throws<ProtocolException>(() => new InputExecutor(r, () => true).Execute(Do("left_click", "{\"coordinate\":[1,1]}"), new PointI(300, 400), new PointI(), new RunControl(), () => { }), "held in place by something else");
            Check.Equal("The pointer could not reach that spot, so nothing was clicked./", x.Message + "/" + r.NonMoves(), "gives up and says so");
        }

        public static void ABumpDoesNotDecideWhereSomethingIsDropped()
        {
            var r = new Recorder();
            var hand = new HandOnMouse();
            int arrived = 0;
            r.After = e => { if (e == "move 700,500" && ++arrived <= 2) hand.Push(r, 200); };
            hand.On(r).Execute(Do("left_click_drag", "{\"start_coordinate\":[1,1],\"coordinate\":[9,9]}"), new PointI(300, 400), new PointI(700, 500), new RunControl(), () => { });
            Check.Equal("move 700,500|Left up", string.Join("|", r.Events.Skip(r.Events.Count - 2)), "brought back to the goal first");

            r = new Recorder();
            r.After = e => { if (e == "move 700,500") r.At = new PointI(5, 5); };
            Check.Throws<ProtocolException>(() => new InputExecutor(r, () => true).Execute(Do("left_click_drag", "{\"start_coordinate\":[1,1],\"coordinate\":[9,9]}"), new PointI(300, 400), new PointI(700, 500), new RunControl(), () => { }), "never gets there");
            Check.Equal("move 300,400|Left up", string.Join("|", r.Events.Skip(r.Events.Count - 2)), "then it is put back");
            r.AssertNothingHeld();
        }

        public static void EscEndsTheWaitForTheMouse()
        {
            var r = new Recorder();
            var hand = new HandOnMouse { BusyUntil = 20000 };
            var c = new RunControl();
            Task.Delay(150).ContinueWith(t => c.Stop("test"));
            Check.Throws<OperationCanceledException>(() => hand.On(r).Execute(Do("left_click", "{\"coordinate\":[1,1]}"), new PointI(300, 400), new PointI(), c, () => { }), "stopped");
            Check.That(hand.Now < 1000 && r.Events.Count == 0, "at once, and nothing was touched");
        }

        public static void StopsTypingWhenAnotherWindowAppears()
        {
            var r = new Recorder();
            r.After = e => { if (e == "char b") r.Front = new IntPtr(2); };
            var x = Check.Throws<ProtocolException>(() => Run(r, Do("type", "{\"text\":\"abcdef\"}"), new RunControl(), new PointI(), new PointI()), "typing");
            Check.Contains("first 2 of 6", x.Message, "says how far it got");
        }

        public static void DoesNothingUnlessTheUserCanTakeOver()
        {
            var r = new Recorder();
            Check.Throws<AssistantException>(() => new InputExecutor(r, () => false).Execute(Do("left_click", "{\"coordinate\":[1,1]}"), new PointI(1, 1), new PointI(), new RunControl(), () => { }), "unsupervised");
            Check.Equal(0, r.Events.Count, "no events");
        }

        public static void SendsNothingWhileAGameIsInTheWay()
        {
            var game = new ProtectedGame("Some game", false);
            Check.Contains("Some game is open", game.Problem, "names it");
            Check.Contains("until you close the game", game.Problem, "says what to do");
            var r = new Recorder();
            Func<bool> watch = () => { throw new AssistantException(game.Problem, "game_open"); };
            foreach (string s in new[] { "left_click {\"coordinate\":[1,1]}", "type {\"text\":\"hi\"}", "key {\"text\":\"ctrl+s\"}", "scroll {\"scroll_direction\":\"down\",\"scroll_amount\":2}" })
                Check.Throws<AssistantException>(() => new InputExecutor(r, watch).Execute(Do(s.Substring(0, s.IndexOf(' ')), s.Substring(s.IndexOf(' '))), new PointI(1, 1), new PointI(), new RunControl(), () => { }), s);
            Check.Equal(0, r.Events.Count, "no events");

            // One that is opened in the middle of a task ends the task, and the user is told why.
            var d = new FakeDesk { OnExecute = a => { throw new AssistantException(game.Problem, "game_open"); } };
            RunResult run = d.Run(new ScriptedModel().Act("left_click {\"coordinate\":[100,100]}").Say("ok"));
            Check.Equal("Failed: " + game.Problem, run.State + ": " + run.Message, "result");
        }

        public static void KnowsTheGameByItsProgram()
        {
            Check.Equal("VALORANT", ProtectedGame.NameOf("VALORANT-Win64-Shipping"), "the game");
            // What stays open after the game is closed must not count.
            foreach (string s in new[] { "vgtray", "vgc", "RiotClientServices", "Riot Client", "notepad", "", null }) Check.Equal(null, ProtectedGame.NameOf(s), "not the game: " + s);
            Check.Equal(System.Diagnostics.Process.GetProcessesByName("VALORANT-Win64-Shipping").Length > 0, ProtectedGame.Find() != null, "whatever is open on this PC, looking works");
            int me = System.Diagnostics.Process.GetCurrentProcess().Id;
            Check.Equal("GlideTests.exe", Native.Programs().Where(p => p.Key == me).Select(p => p.Value).FirstOrDefault(), "the list has names and numbers");
        }

        public static void AlreadyStoppedMeansNoEvents()
        {
            var c = new RunControl();
            c.Stop("test");
            var r = new Recorder();
            Check.Throws<OperationCanceledException>(() => Run(r, Do("left_click", "{\"coordinate\":[1,1]}"), c, new PointI(1, 1), new PointI()), "stopped");
            Check.Equal(0, r.Events.Count, "no events");
        }
    }

    [Suite]
    public static class TakeoverTests
    {
        private sealed class Desk
        {
            public readonly TakeoverRules Rules = new TakeoverRules { TaskActive = true };
            public int Takeovers, Stops, Holds;
            public HandOn Hand;
            /// <summary>Whether Esc can hold anything up at the moment.</summary>
            public bool CanHold = true;
            public readonly List<Hotkey> Hotkeys = new List<Hotkey>();
            /// <summary>What the end of each press of the talk key meant.</summary>
            public readonly List<string> Talk = new List<string>();
            public bool TalkIsOfUse = true;
            public long Now;
            public Desk()
            {
                Rules.Takeover = h => { Takeovers++; Hand = h; };
                Rules.HoldRequested = () => { if (CanHold) Holds++; return CanHold; };
                Rules.StopRequested = () => Stops++;
                Rules.HotkeyPressed = h => { Hotkeys.Add(h); return h != Hotkey.Talk || TalkIsOfUse; };
                Rules.TalkReleased = held => Talk.Add(held ? "held" : "tapped");
                Rules.Watch(true);
            }
            public void Mouse(int x, int y, bool ours = false) { Rules.Handle(new InputEvent { IsMove = true, At = new PointI(x, y), Ours = ours }); }
            public bool Key(uint vk, bool ctrlAlt = false, bool injected = false, bool ours = false, int hold = 20)
            {
                bool eaten = Down(vk, ctrlAlt, ctrlAlt, injected, ours);
                Now += hold;
                Rules.Handle(new InputEvent { IsKey = true, Key = vk, Ours = ours, Milliseconds = Now });
                return eaten;
            }

            public bool Down(uint vk, bool ctrl, bool alt, bool injected = false, bool ours = false)
            {
                return Rules.Handle(new InputEvent { IsKey = true, IsKeyDown = true, Key = vk, Ctrl = ctrl, Alt = alt, Injected = injected, Ours = ours, Milliseconds = Now });
            }

            /// <summary>The letter key goes up. Ctrl and Alt may be up already.</summary>
            public bool Up(uint vk) { return Rules.Handle(new InputEvent { IsKey = true, Key = vk, Milliseconds = Now }); }
        }

        private const uint Space = 0x20;

        public static void TheTalkKeyKnowsATapFromAHold()
        {
            var d = new Desk();
            Check.That(d.Down(Space, true, true), "no other app sees it");
            d.Now += 120;
            Check.That(d.Up(Space), "nor its end");
            Check.Equal("tapped", d.Talk.Single(), "a tap: listen until a pause");

            d = new Desk();
            d.Down(Space, true, true);
            for (int i = 0; i < 30; i++) { d.Now += 33; Check.That(d.Down(Space, true, true), "nor the repeats of a key that is held"); }
            Check.That(d.Up(Space), "nor its end");
            Check.Equal("held/1", d.Talk.Single() + "/" + d.Hotkeys.Count, "a hold: listen until it is let go");
            Check.Equal(0, d.Takeovers, "speaking to Glide is not taking over");
            Check.That(!d.Down(Space, false, false) && !d.Up(Space), "a space afterwards is just a space");
        }

        public static void TheTalkKeyCanBeCtrlSpace()
        {
            var d = new Desk();
            Check.That(!d.Down(Space, true, false), "Ctrl+Space belongs to other apps at first");
            d = new Desk();
            d.Rules.TalkWithCtrlSpace = true;
            Check.That(d.Down(Space, true, false), "until it is chosen");
            d.Up(Space);
            Check.Equal("tapped", d.Talk.Single(), "and works the same way");
            Check.That(!d.Down(Space, true, true), "then the longer one is free again");
            d = new Desk { TalkIsOfUse = false };
            Check.That(!d.Down(Space, true, true) && !d.Up(Space), "a key that did nothing is passed on");
            Check.That(!new Desk().Down(Space, true, true, true), "another program cannot switch the microphone on");
        }

        public static void EscClosesWhatIsOpenFirst()
        {
            var d = new Desk();
            bool open = true;
            d.Rules.Dismiss = () => { bool was = open; open = false; return was; };
            Check.That(d.Key(0x1B), "used up by the bar");
            Check.Equal("0/0", d.Holds + "/" + d.Stops, "and nothing to do with the task");
            d.Now += 100;
            d.Key(0x1B);
            Check.Equal(1, d.Stops, "twice in a row still stops the task");
        }

        /// <summary>From real use: a hand on the mouse once paused the task for good.</summary>
        public static void MovingTheMouseDisturbsNothing()
        {
            var d = new Desk();
            for (int i = 0; i < 40; i++) d.Mouse(100 + i * 40, 100 + i * 20);
            d.Mouse(900, 900, true);
            d.Mouse(20, 20);
            Check.Equal(0, d.Takeovers, "however far it goes");
            Check.That(d.Rules.IsWatching, "and a click still counts");
        }

        public static void AClickAKeyOrTheWheelIsNoticed()
        {
            var d = new Desk();
            d.Key(0x41);
            Check.Equal("1/Keyboard", d.Takeovers + "/" + d.Hand, "key");
            d.Key(0x42);
            Check.Equal(1, d.Takeovers, "once is enough");
            d = new Desk();
            d.Rules.Handle(new InputEvent { At = new PointI(100, 100) });
            Check.Equal("1/Mouse", d.Takeovers + "/" + d.Hand, "click");
            d = new Desk();
            d.Rules.Handle(new InputEvent { IsWheel = true });
            Check.Equal("1/Mouse", d.Takeovers + "/" + d.Hand, "wheel");
        }

        public static void WhatDoesNotCount()
        {
            var d = new Desk();
            d.Key(0x41, false, true, true);
            d.Rules.Handle(new InputEvent { Ours = true });
            Check.Equal(0, d.Takeovers, "what Glide itself presses");
            foreach (uint k in new uint[] { 0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB2, 0xB3 }) d.Key(k);
            Check.Equal(0, d.Takeovers, "louder, quieter and the next song");
            d.Rules.Watch(false);
            d.Key(0x41);
            Check.Equal(0, d.Takeovers, "anything while nobody is watching");
        }

        public static void EscHoldsAndEscTwiceStops()
        {
            var d = new Desk();
            Check.That(d.Key(0x1B), "no other app sees it");
            Check.Equal("1/0/0", d.Holds + "/" + d.Stops + "/" + d.Takeovers, "the first Esc holds the task");
            d.Now += 200;
            Check.That(d.Key(0x1B), "nor this one");
            Check.Equal(1, d.Stops, "the second stops it");
            d = new Desk();
            d.Key(0x1B);
            d.Now += 2000;
            d.CanHold = false;
            Check.That(!d.Key(0x1B), "while the task is held up already, Esc belongs to the other apps");
            Check.Equal(0, d.Stops, "and too slow is not a double press");
            d = new Desk();
            d.Rules.TaskActive = false;
            Check.That(!d.Key(0x1B) && d.Holds == 0, "without a task it belongs to them anyway");
        }

        public static void HoldingEscIsOnePress()
        {
            var d = new Desk();
            for (int i = 0; i < 5; i++) d.Rules.Handle(new InputEvent { IsKey = true, IsKeyDown = true, Key = 0x1B, Milliseconds = i * 30 });
            Check.Equal(0, d.Stops, "key repeat");
        }

        public static void OnlyAPhysicalKeyCanApprove()
        {
            var d = new Desk();
            Check.That(d.Key(0x0D, true), "the user's hotkey works and is not passed on");
            Check.Equal(Hotkey.GoOn, d.Hotkeys.Single(), "go on");
            d.Key(0x0D, true, true);
            d.Key(0x0D, true, true, true);
            Check.Equal(1, d.Hotkeys.Count, "neither another program nor Claude can press it");
            d.Key(0x0D);
            Check.Equal(1, d.Hotkeys.Count, "Enter alone is not the hotkey");
        }

        public static void APassingPauseEndsByItselfAndAHeldOneDoesNot()
        {
            var c = new RunControl();
            c.Pause("You are using the mouse.", PauseKind.Hands);
            int first = c.Epoch;
            Check.That(c.IsPassing, "goes on by itself");
            c.GoOn(first);
            Check.That(!c.IsPaused, "once the user is done");

            c.Pause("You are using the mouse.", PauseKind.Hands);
            int second = c.Epoch;
            c.GoOn(first);
            Check.That(c.IsPaused, "the end of an earlier one says nothing about this one");
            c.Pause("You pressed Esc.");
            Check.Equal("Held/You pressed Esc./" + second, c.Kind + "/" + c.PauseReason + "/" + c.Epoch, "Esc keeps it");
            c.GoOn(second);
            Check.That(c.IsPaused && !c.IsPassing, "so it no longer ends by itself");
            c.Pause("You are using the mouse.", PauseKind.Hands);
            Check.Equal(PauseKind.Held, c.Kind, "whatever the mouse does");
            c.Resume();
            Check.That(!c.IsPaused, "only the user ends it");
            c.Stop("test");
            c.Pause("too late");
            Check.That(!c.IsPaused, "after the end there is nothing to pause");
            c = new RunControl();
            c.Pause("You are using the mouse.", PauseKind.Hands);
            c.Stop("test");
            c.GoOn(c.Epoch);
            c.Resume();
            Check.That(c.IsStopped, "nor to go on with, if it was stopped during a pause");
        }
    }
}
