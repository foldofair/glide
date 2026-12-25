using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Glide.Core;

namespace Glide.Tests
{
    /// <summary>Steps that begin while Claude is still writing the rest of its reply.</summary>
    [Suite(Timed = true)]
    public static class EarlyTests
    {
        private const string Click = "left_click {\"coordinate\":[100,200]}";
        private const string TypeHi = "type {\"text\":\"hi\"}";
        private const string Save = "key {\"text\":\"ctrl+s\"}";

        private static void Until(Func<bool> done)
        {
            var clock = Stopwatch.StartNew();
            while (!done() && clock.ElapsedMilliseconds < 3000) Thread.Sleep(5);
        }

        private static string All(FakeDesk d) { lock (d.Done) return string.Join("|", d.Done); }

        /// <summary>A reply whose steps are all known before it is complete.</summary>
        private static ScriptedModel Arrives(ScriptedModel m, Action meanwhile, params string[] steps)
        {
            return m.Arriving(ahead => { ModelTurn t = m.Turn("Fills in the box.", steps); t.Calls.ForEach(ahead); meanwhile(); return t; });
        }

        public static void BeginsBeforeTheReplyIsComplete()
        {
            var d = new FakeDesk();
            string early = null;
            var m = Arrives(new ScriptedModel(), () => { Until(() => d.Done.Count == 2); Thread.Sleep(150); early = All(d); }, Click, TypeHi, Save).Say("ok");
            Check.Equal("Finished", d.Run(m).State.ToString(), "result");
            Check.Equal("Click 201,401|Type", early, "filling in a box does not wait, a shortcut that saves does");
            Check.Equal("Click 201,401|Type|KeyPress", All(d), "each step once");
            Check.Equal("OK|OK|OK+image", string.Join("|", m.Last), "one answer each");
            Check.Equal("True", string.Join("|", d.Held), "later steps are compared with the screen before the first one");
            Check.Equal(1, d.Activity.Count(a => a == "Fills in the box."), "the note is shown once");
        }

        public static void WhatMattersWaitsForTheWholeReply()
        {
            Action<string, FakeDesk, PolicyOptions, SessionOptions> waits = (what, d, policy, options) =>
            {
                string early = null;
                var m = Arrives(new ScriptedModel(), () => { Thread.Sleep(150); early = All(d) + d.Asked.Count; }, Click).Say("ok");
                d.Ask("Send Dana a message that I am late", m, options, policy);
                Check.Equal("0", early, what);
            };
            var send = new FakeDesk();
            send.TargetIs("Button", "Send");
            waits("a button, even one that was asked for", send, null, null);
            Check.Equal("Click 201,401", All(send), "and then it is pressed");
            var unknown = new FakeDesk { Target = () => new TargetInfo { Window = new IntPtr(1), ProcessName = "game" } };
            waits("something Windows cannot name", unknown, null, null);
            waits("every step, if the user wants to be asked for every step", new FakeDesk(), new PolicyOptions { Mode = ApprovalMode.Everything }, null);
            waits("a preview", new FakeDesk(), null, new SessionOptions { PreviewOnly = true });
        }

        public static void AfterABrokenReplyClaudeLooksFirst()
        {
            // The reply breaks off during the click. The typing was known already, but no longer begins.
            var d = new FakeDesk();
            var broken = new ManualResetEventSlim();
            d.OnExecute = a => { if (!broken.IsSet) broken.Wait(3000); };
            var m = new ScriptedModel();
            m.Arriving(ahead =>
            {
                m.Turn("Fills in the box.", Click, TypeHi).Calls.ForEach(ahead);
                Until(() => d.Previews.Count > 0);
                Thread.Sleep(50);
                ahead(null);
                broken.Set();
                return m.Turn("Fills in the box.", Click, TypeHi);
            }).Act(TypeHi).Say("ok");
            Check.Equal("Finished", d.Run(m).State.ToString(), "result");
            Check.Contains("error:Nothing of this call was carried out yet. An earlier reply of yours broke off after its first actions had been carried out: left_click.", m.Seen[1][0], "Claude is told what has been done");
            Check.Equal("error:" + AgentSession.HaltText + "+image", m.Seen[1][1], "and sees the screen as it is");
            Check.Equal("Click 201,401|Type", All(d), "nothing is done twice");

            d = new FakeDesk();
            m = new ScriptedModel();
            m.Arriving(ahead => { m.Turn("Fills in the box.", Click).Calls.ForEach(ahead); Until(() => d.Done.Count == 1); ahead(null); return new ModelTurn { Message = "I can\u2019t do that." }; });
            Check.Equal("I can\u2019t do that.", d.Run(m).Message, "or it says something instead");
            Check.Contains("broke off after these steps", string.Join("|", d.Activity), "the user sees what happened");
        }

        public static void PauseAndStopWorkAtAnyMoment()
        {
            var d = new FakeDesk();
            string paused = null;
            var m = new ScriptedModel();
            m.Arriving(ahead =>
            {
                ModelTurn t = m.Turn("Fills in the box.", Click, TypeHi);
                ahead(t.Calls[0]);
                Until(() => d.Done.Count == 1);
                d.Control.Pause("Paused by you.");
                ahead(t.Calls[1]);
                Thread.Sleep(150);
                paused = All(d);
                d.Control.Resume();
                return t;
            }).Say("ok");
            d.Run(m);
            Check.Equal("Click 201,401", paused, "nothing happens while it is paused");
            Check.Equal("Click 201,401", All(d), "nor from the old picture afterwards");
            Check.Contains("error:Error: The user took control for a while", m.Last[1], "Claude is told");

            d = new FakeDesk();
            m = new ScriptedModel();
            m.Arriving(ahead =>
            {
                ModelTurn t = m.Turn("Fills in the box.", Click, TypeHi);
                ahead(t.Calls[0]);
                Until(() => d.Done.Count == 1);
                d.Control.Stop("Stopped by you.");
                ahead(t.Calls[1]);
                Thread.Sleep(150);
                return t;
            });
            Check.Equal("Stopped", d.Run(m).State.ToString(), "stopped");
            Check.Equal("Click 201,401", All(d), "nothing more happens");
        }

        public static void AProblemHoldsBackTheRest()
        {
            var d = new FakeDesk();
            var m = Arrives(new ScriptedModel(), () => Thread.Sleep(100), Click, "left_click {\"coordinate\":[5000,1]}", TypeHi).Say("ok");
            d.Run(m);
            Check.Equal("Click 201,401", All(d), "only the first ran");
            Check.Contains("error:Error: That position is outside", m.Last[1], "why");
            Check.Equal("error:" + AgentSession.HaltText + "+image", m.Last[2], "the rest");

            d = new FakeDesk { Different = p => p.X > 300 };
            m = Arrives(new ScriptedModel(), () => Thread.Sleep(100), Click, "left_click {\"coordinate\":[400,200]}").Say("ok");
            d.Run(m);
            Check.Equal("Click 201,401", All(d), "a spot that has changed is not clicked");
            Check.Contains("error:Nothing from here on was carried out yet, because the screen has changed", m.Last[1], "Claude is told");
        }

        public static void SaysThatItIsDoneWhileItStillChecks()
        {
            var d = new FakeDesk();
            AgentState seen = AgentState.Ready;
            var m = new ScriptedModel();
            m.Arriving(ahead => { ModelTurn t = m.Turn("Fills in the box.", Click); t.Last = true; return t; })
                .Arriving(ahead => { lock (d.States) seen = d.States.Last(); d.Control.Touched(); return new ModelTurn { Message = "Done." }; });
            RunResult r = d.Run(m);
            Check.Equal("Checking", seen.ToString(), "while Claude looks once more");
            Check.Equal("Finished: Done.", r.State + ": " + r.Message, "a hand on the mouse does not hold it up");
            Check.Equal(1, d.TimesWatched, "nor does it wait for the hand to leave");

            // Claude finds something to do after all. The user has moved things, so it gets a new picture first.
            d = new FakeDesk();
            m = new ScriptedModel();
            m.Arriving(ahead => { ModelTurn t = m.Turn("Fills in the box.", Click); t.Last = true; return t; })
                .Arriving(ahead => { d.Control.Touched(); return m.Turn("Once more.", TypeHi); }).Act(TypeHi).Say("ok");
            d.Run(m);
            Check.Contains("error:Error: The user took control for a while", m.Seen[2][0], "not on an old picture");
            Check.Equal("Click 201,401|Type", All(d), "then it goes on");
            Check.That(d.TimesWatched >= 2, "and watches for the user again");

            d = new FakeDesk { OnExecute = a => { throw new ProtocolException("No."); } };
            m = new ScriptedModel();
            m.Arriving(ahead => { ModelTurn t = m.Turn("Fills in the box.", Click); t.Last = true; return t; }).Say("ok");
            d.Run(m);
            Check.That(!d.States.Contains(AgentState.Checking), "never after a step that failed");
        }

        // ----- which steps -----

        private static TargetInfo On(string process, string type, string name)
        {
            return new TargetInfo { Window = new IntPtr(5), ProcessId = 50, ProcessName = process, ControlType = type, ElementName = name, Resolved = true, IsEditable = type == "Edit" };
        }

        private static bool May(string member, string json, TargetInfo t)
        {
            ComputerAction a = ComputerAction.Parse(member, Json.ReadObject(json));
            var wishes = new Wishes();
            wishes.Begin("Send Anna a message, delete the old one and buy milk");
            return SafetyPolicy.MayBeginEarly(a, t, new SafetyPolicy(new PolicyOptions(), wishes).Evaluate(a, t));
        }

        public static void OnlyStepsThatDoNoHarmBeginEarly()
        {
            const string at = "{\"coordinate\":[1,1]}";
            TargetInfo box = On("whatsapp", "Edit", "Type a message"), send = On("whatsapp", "Button", "Send"), row = On("whatsapp", "ListItem", "Anna"), terminal = On("windowsterminal", "Edit", "PowerShell");
            Check.That(May("left_click", at, box), "into a box");
            Check.That(May("triple_click", at, box), "all of its text");
            Check.That(May("left_click", at, row), "a row in a list");
            Check.That(May("left_click", at, On("settings", "Thumb", "Thumb")), "the handle of a slider");
            Check.That(May("type", "{\"text\":\"Hello\"}", box), "typing");
            Check.That(May("scroll", "{\"coordinate\":[1,1],\"scroll_direction\":\"down\",\"scroll_amount\":3}", box), "scrolling");
            Check.That(May("mouse_move", at, send), "pointing");
            foreach (string k in new[] { "Tab", "ctrl+a", "Down", "End", "shift+Tab" }) Check.That(May("key", "{\"text\":\"" + k + "\"}", box), k);

            foreach (string k in new[] { "Return", "ctrl+Return", "Delete", "BackSpace", "ctrl+s", "ctrl+v", "ctrl+w", "alt+F4", "Escape", "space", "super+r", "ctrl+z" }) Check.That(!May("key", "{\"text\":\"" + k + "\"}", box), k + " waits");
            Check.That(!May("left_click", at, send), "a button waits");
            Check.That(!May("left_click", at, On("explorer", "Button", "OK")), "any button waits");
            Check.That(!May("left_click", at, On("chrome", "Hyperlink", "Home")), "a link waits");
            Check.That(!May("double_click", at, row), "opening something waits");
            Check.That(!May("right_click", at, box), "another mouse button waits");
            Check.That(!May("left_click_drag", "{\"start_coordinate\":[1,1],\"coordinate\":[5,5]}", box), "dragging waits");
            Check.That(!May("type", "{\"text\":\"Hello\\n\"}", box), "typing with Enter at the end waits");
            Check.That(!May("type", "{\"text\":\"dir\"}", terminal), "a command line waits");
            Check.That(!May("type", "{\"text\":\"Hello\"}", send), "typing outside a box waits");
        }
    }
}
