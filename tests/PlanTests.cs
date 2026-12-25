using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Glide.Core;

namespace Glide.Tests
{
    /// <summary>
    /// Glide's own connection, the real Claude Code and a stand-in for Anthropic's servers, all on this PC.
    /// The sign-in is made up and every folder is new, so the user's own sign-in and plan are never touched.
    /// </summary>
    public sealed class Rig : IDisposable
    {
        private const string Token = "sk-ant-oat01-fake-token-for-a-local-test";
        private readonly Queue<Func<string>> _replies = new Queue<Func<string>>();

        public readonly FakeAnthropic Api = new FakeAnthropic { ExtraHeaders = FakeAnthropic.Plan("allowed", "rejected") };
        public readonly string Folder = Temp.Folder();
        public readonly ClaudeCode Program;
        public readonly ClaudeCodeModel Model;
        public readonly List<string> Notices = new List<string>(), Progress = new List<string>();
        public readonly CancellationTokenSource Stop = new CancellationTokenSource();
        public PlanUse Plan;
        /// <summary>Changes the variables for Claude Code. The number says which start this is: 1 asks about the sign-in, 2 opens the conversation.</summary>
        public Action<StringDictionary, int> Also = (e, start) => { };

        public Rig()
        {
            Program = ClaudeCode.Find();
            if (Program == null || Program.Version < ClaudeCode.Oldest) throw new SkipException("this PC has no Claude Code that is new enough");
            int starts = 0;
            Program.ForTests = e =>
            {
                e["ANTHROPIC_BASE_URL"] = Api.Address;
                e["CLAUDE_CODE_OAUTH_TOKEN"] = Token;
                foreach (string name in new[] { "CLAUDE_CONFIG_DIR", "LOCALAPPDATA", "APPDATA", "TEMP", "TMP" }) e[name] = Directory.CreateDirectory(Path.Combine(Folder, name)).FullName;
                Also(e, ++starts);
            };
            Api.Reply = delegate
            {
                Func<string> next;
                lock (_replies) next = _replies.Count == 0 ? () => Api.Say("Nothing more was planned.") : _replies.Dequeue();
                Api.Status = 200;
                return next();
            };
            Model = new ClaudeCodeModel(Folder, new ClaudeOptions(), () => Program) { Notice = Notices.Add, Progress = Progress.Add, Plan = p => Plan = p };
        }

        /// <summary>What the stand-in answers next.</summary>
        public Rig Then(Func<string> reply) { lock (_replies) _replies.Enqueue(reply); return this; }
        public Rig ThenSay(string text) { return Then(() => Api.Say(text)); }
        public Rig ThenAct(string note, params string[] steps) { return Then(() => Api.Stream("tool_use", Call(note, steps))); }

        /// <summary>A call of Glide's tool. Each step is "name json", for example: left_click {"coordinate":[1,2]}</summary>
        public object Call(string note, params string[] steps)
        {
            return Api.Tool(ReplyReader.Tool, Json.Obj("note", note, "actions", steps.Select(s =>
            {
                int space = s.IndexOf(' ');
                IDictionary<string, object> a = space < 0 ? Json.Obj() : Json.ReadObject(s.Substring(space));
                a["action"] = space < 0 ? s : s.Substring(0, space);
                return a;
            }).ToArray()));
        }

        public ModelTurn Say(string text, params ToolResult[] answers) { return Show(null, text, answers); }

        /// <summary>Says something together with a picture of the screen.</summary>
        public ModelTurn Show(EncodedImage screen, string text, params ToolResult[] answers)
        {
            Task<ModelTurn> t = Model.NextAsync(answers, text, screen, Stop.Token);
            Check.That(t.Wait(60000), "Claude Code answers");
            return t.Result;
        }

        public string Problem(string text, params ToolResult[] answers) { return Check.Throws<AssistantException>(() => Say(text, answers), "a problem").Kind; }

        /// <summary>A picture the way the app sends it. A detailed one is half noise, which is harder to compress than any real screen.</summary>
        public static EncodedImage Picture(bool detailed)
        {
            using (var b = new Bitmap(1920, 1080, PixelFormat.Format24bppRgb))
            {
                BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.WriteOnly, b.PixelFormat);
                var pixels = new byte[d.Stride * d.Height / 2];
                if (detailed) new Random(5).NextBytes(pixels);
                Marshal.Copy(pixels, 0, d.Scan0, pixels.Length);
                b.UnlockBits(d);
                return ScreenCapture.Encode(b);
            }
        }

        /// <summary>The conversation as it stands in a request, one line for each part.</summary>
        public string Story(int request)
        {
            var b = new StringBuilder();
            foreach (var m in Json.Objects(Json.ReadObject(Api.Messages()[request].Body), "messages")) Tell(b, Json.Str(m, "role"), m);
            return b.ToString();
        }

        private static void Tell(StringBuilder b, string who, IDictionary<string, object> m)
        {
            if (Json.Str(m, "content") != null) b.Append(who).Append(": ").Append(Json.Str(m, "content")).Append('\n');
            foreach (var p in Json.Objects(m, "content"))
            {
                switch (Json.Str(p, "type"))
                {
                    case "text": b.Append(who).Append(": ").Append(Json.Str(p, "text")).Append('\n'); break;
                    case "image": b.Append(who).Append(": picture ").Append(Json.Str(Json.Child(p, "source"), "data")).Append('\n'); break;
                    case "tool_use": b.Append("call: ").Append(Json.Write(Json.Get(p, "input"))).Append('\n'); break;
                    case "tool_result": Tell(b, "answer", p); break;
                }
            }
        }

        /// <summary>The Claude Code of this conversation and everything it started.</summary>
        public List<int> Processes()
        {
            var all = new List<int> { Model.ProcessId };
            using (var search = new ManagementObjectSearcher("SELECT ProcessId FROM Win32_Process WHERE ParentProcessId = " + Model.ProcessId))
                foreach (ManagementBaseObject o in search.Get()) all.Add(Convert.ToInt32(o["ProcessId"]));
            return all;
        }

        public static bool IsRunning(int process)
        {
            try { using (Process p = Process.GetProcessById(process)) return !p.HasExited; }
            catch (ArgumentException) { return false; }
        }

        public void Dispose()
        {
            Model.Dispose();
            Api.Dispose();
        }
    }

    [Suite]
    public static class PlanConversationTests
    {
        public static void AConversationFromStartToEnd()
        {
            using (var r = new Rig())
            {
                r.Then(() => r.Api.Stream("tool_use", r.Api.Text("Let me look."), r.Call("Looks at the screen.", "screenshot")));
                r.ThenAct("Fills in the zebra form.", "left_click {\"coordinate\":[10,20]}", "type {\"text\":\"zebra crossing\"}").ThenSay("All done.").ThenSay("You\u2019re welcome.").ThenSay("Hello again.");

                ModelTurn t = r.Say("Please fill in the zebra form.");
                Check.Equal("Let me look.|screenshot|Looks at the screen.", t.Message + "|" + t.Calls.Single().Name + "|" + t.Calls[0].Note, "first reply");
                FakeAnthropic.Request first = r.Api.Messages()[0];
                var body = Json.ReadObject(first.Body);
                Check.That(first.Headers["Authorization"].StartsWith("Bearer sk-ant-oat01-"), "uses the sign-in with the plan");
                Check.That(!first.Headers.ContainsKey("x-api-key"), "and no key");
                Check.Equal("claude-sonnet-5-6/medium", Json.Str(body, "model") + "/" + Json.Str(Json.Child(body, "output_config"), "effort"), "model and effort");
                Check.Equal(ReplyReader.Tool, string.Join(",", Json.Objects(body, "tools").Where(x => !Json.BoolOr(x, "defer_loading", false)).Select(x => Json.Str(x, "name"))), "Claude gets one tool");
                Check.That(Json.Objects(body, "system").Any(s => Json.Str(s, "text") == ComputerTool.Instructions), "the instructions arrive word for word");
                Check.Contains("user: Please fill in the zebra form.", r.Story(0), "the request");
                Check.Equal("41% of your 5-hour limit and 34% of your weekly limit used", r.Plan.Describe(), "use of the plan");

                EncodedImage picture = Rig.Picture(true);
                Check.That(picture.MediaType == "image/jpeg" && picture.Bytes.Length > 300000 && picture.Bytes.Length <= ScreenCapture.MaxBytes, "a detailed picture: " + picture.Bytes.Length);
                t = r.Say(null, ToolResult.Picture(t.Calls[0].Id, picture));
                Check.Equal("left_click|type", string.Join("|", t.Calls.Select(c => c.Name)), "second reply");
                Check.That(r.Story(1).Contains("answer: 1. screenshot: 1920x1080 pixels:\nanswer: picture " + Convert.ToBase64String(picture.Bytes) + "\n"), "the picture arrives unchanged");

                ToolResult typed = ToolResult.Error(t.Calls[1].Id, "The user declined this action.");
                typed.Image = Rig.Picture(false);
                t = r.Say(null, ToolResult.Ok(t.Calls[0].Id, "OK"), typed);
                Check.Equal("All done./0", t.Message + "/" + t.Calls.Count, "the end");
                Check.Contains("answer: 1. left_click: OK\n2. type: The user declined this action.\nThe screen now, 1920x1080 pixels:\nanswer: picture ", r.Story(2), "both answers");

                int process = r.Model.ProcessId;
                Check.Equal("You\u2019re welcome.", r.Say("Thanks!").Message, "a follow-up");
                Check.Equal(process, r.Model.ProcessId, "goes to the same process");
                Check.Contains("assistant: All done.\nuser: Thanks!", r.Story(3), "and the conversation goes on");

                r.Model.Abandon();
                Check.Equal("Hello again.", r.Say("Are you still there?").Message, "after a stop");
                Check.That(process != r.Model.ProcessId, "a new process begins");
                foreach (string part in new[] { "only a record", "User: Please fill in the zebra form.", "You: Fills in the zebra form.", "App: The user declined this action.", "You: All done.", "App: The task ended here", "The user now says:\nAre you still there?" })
                    Check.Contains(part, r.Story(4), "with a record of what came before");
                Check.Lacks("picture ", r.Story(4), "but without the pictures");

                r.Model.Dispose();
                // The program that was closed a moment ago may still be putting its own files away. Every one of them has to be looked at.
                for (int left = 60; ; left--)
                {
                    try
                    {
                        foreach (string file in Directory.GetFiles(r.Folder, "*", SearchOption.AllDirectories))
                            Check.Lacks("zebra", Encoding.UTF8.GetString(File.ReadAllBytes(file)), "nothing of the conversation stays on the disk: " + file);
                        break;
                    }
                    catch (IOException) { if (left == 0) throw; }
                    Thread.Sleep(50);
                }
            }
        }

        /// <summary>After a long task the next one begins afresh, so that it is as quick as the first.</summary>
        public static void ALongConversationEndsWithItsTask()
        {
            using (var r = new Rig())
            {
                r.ThenAct("Opens it.", "left_click {\"coordinate\":[10,20]}").ThenSay("It is open.").ThenSay("And closed.");
                r.Api.Read = ClaudeCodeModel.FreshFrom;
                ModelTurn t = r.Say("Open the zebra folder.");
                int process = r.Model.ProcessId;
                Check.That(process != 0, "stays in the middle of a task");
                Check.Equal("It is open.", r.Say(null, ToolResult.Ok(t.Calls[0].Id, "OK")).Message, "the end");
                r.Api.Read = 300;
                Check.Equal("And closed.", r.Say("Now close it.").Message, "the next task");
                Check.That(process != r.Model.ProcessId, "is a new conversation");
                Check.Contains("User: Open the zebra folder.\nYou: Opens it.\nYou: It is open.\n\nThe user now says:\nNow close it.", r.Story(2), "that knows what came before");
                process = r.Model.ProcessId;
                r.ThenSay("Yes.");
                r.Say("Is it closed?");
                Check.Equal(process, r.Model.ProcessId, "a short one goes on");
            }
        }

        /// <summary>After a rest Claude would have to read the whole conversation again at the full price, so the next task gets a new one.</summary>
        public static void AfterARestANewConversationIsReady()
        {
            using (var r = new Rig())
            {
                r.Model.AtHandMs = 300;
                string summary = "Meera asks about seven." + new string('.', 3000) + "Kavya sent the zebra pictures.";
                r.ThenSay(summary).ThenSay("Sent.");
                r.Say("Sum up my messages.");
                int process = r.Model.ProcessId;
                PaintedDesk.Until(() => r.Model.IsReady && r.Model.ProcessId != 0 && r.Model.ProcessId != process, "another one is ready");
                process = r.Model.ProcessId;
                r.Say("Thank the last one.");
                Check.Equal(process, r.Model.ProcessId, "and is used");
                Check.Contains("User: Sum up my messages.\nYou: " + summary + "\n\nThe user now says:\nThank the last one.", r.Story(1), "nothing was sent meanwhile, and it knows all of a long answer");
            }
        }

        /// <summary>Claude gets only what is new on the screen, but never without having seen the rest.</summary>
        public static void OnlyWhatIsNewIsSent()
        {
            using (var r = new Rig())
            {
                Func<byte, long, long, EncodedImage> look = (color, before, number) => new EncodedImage
                {
                    Width = 1920, Height = 1080, Before = before, Look = number,
                    Parts = new List<EncodedImage> { Small(color, 224, 84) },
                    TakeWhole = () => { EncodedImage whole = Small(color, 1920, 1080); whole.Look = number; return whole; }
                };
                Func<EncodedImage, string> data = i => Convert.ToBase64String(i.Bytes);
                r.ThenAct("Opens it.", "left_click {\"coordinate\":[10,20]}").ThenSay("It is open.").ThenSay("Yes.").ThenSay("No.").ThenSay("Here.");
                ModelTurn t = r.Show(look(10, 4, 5), "Open the folder.");
                Check.Contains(data(Small(10, 1920, 1080)), r.Story(0), "a new conversation begins with the whole screen");
                ToolResult ok = ToolResult.Ok(t.Calls[0].Id, "OK");
                ok.Image = look(20, 5, 6);
                r.Say(null, ok);
                Check.Contains("[0, 0] on the screen:", r.Story(1), "then the part and its place");
                Check.That(r.Story(1).Contains(data(Small(20, 224, 84))) && !r.Story(1).Contains(data(Small(20, 1920, 1080))), "and nothing else");
                EncodedImage same = look(30, 6, 7);
                same.Parts.Clear();
                r.Show(same, "Is it open?");
                Check.Contains("Nothing on the screen has changed since your last picture.", r.Story(2), "no picture if nothing is new");
                r.Show(look(40, 8, 9), "And now?");
                Check.Contains(data(Small(40, 1920, 1080)), r.Story(3), "the whole screen if Claude has missed a look");
                r.Model.Abandon();
                r.Show(look(50, 9, 10), "Are you there?");
                Check.Contains(data(Small(50, 1920, 1080)), r.Story(4), "and after a new beginning");
            }
        }

        private static EncodedImage Small(byte color, int w, int h)
        {
            using (var b = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(b)) g.Clear(Color.FromArgb(color, color, color));
                return ScreenCapture.Encode(b);
            }
        }

        /// <summary>Claude Code can start while the user is still speaking. That must neither send anything nor lose anything.</summary>
        public static void StartsAheadOfTime()
        {
            using (var r = new Rig())
            {
                r.ThenAct("Opens it.", "left_click {\"coordinate\":[10,20]}").ThenSay("It is open.").ThenSay("Here again.");
                Check.Equal(null, r.Model.Status, "nobody has asked about the sign-in yet");
                Check.That(r.Model.Prepare().Wait(60000), "starts");
                Check.That(r.Model.IsReady && r.Model.Status.IsReady, "ready and signed in");
                r.Model.Prepare().Wait(1000);
                Check.Equal(0, r.Api.Messages().Count, "nothing is sent, so nothing of the plan is used");
                int process = r.Model.ProcessId;

                EncodedImage screen = Rig.Picture(true);
                var clock = Stopwatch.StartNew();
                ModelTurn t = r.Show(screen, "Open the folder.");
                Console.WriteLine("      first reply after " + clock.ElapsedMilliseconds + " ms");
                Check.Equal("left_click/" + process, t.Calls.Single().Name + "/" + r.Model.ProcessId, "the first reply already acts, in the same process");
                Check.Contains("user: The screen now, 1920x1080 pixels:\nuser: picture " + Convert.ToBase64String(screen.Bytes) + "\nuser: Open the folder.", r.Story(0), "the picture arrives with the instruction, unchanged");
                r.Say(null, ToolResult.Ok(t.Calls[0].Id, "OK"));

                r.Model.Abandon();
                Check.That(r.Model.Prepare().Wait(60000), "starts again after a stop");
                Check.Equal("Here again.", r.Show(screen, "Are you there?").Message, "goes on");
                Check.Contains("User: Open the folder.", r.Story(2), "and still knows what came before");
            }
            using (var r = new Rig())
            {
                r.Also = (e, start) => e.Remove("CLAUDE_CODE_OAUTH_TOKEN");
                Check.That(r.Model.Prepare().Wait(60000), "ends without an error");
                Check.Equal(ClaudeState.SignedOut, r.Model.Status.State, "and says that the sign-in is missing");
            }
        }

        /// <summary>Every step adds a picture, so a long task reaches the size limit of a request at some point.</summary>
        public static void ALongConversationIsSummedUpAndGoesOn()
        {
            using (var r = new Rig())
            {
                for (int i = 0; i < 6; i++) r.ThenAct("Step " + i + ".", "screenshot");
                r.Then(() => r.Api.Error(413, "request_too_large")).ThenSay("<analysis>x</analysis><summary>Six steps are done.</summary>").ThenAct("Goes on.", "screenshot").ThenSay("All done.");
                ModelTurn t = r.Say("A long task.");
                for (int i = 0; i < 6; i++) t = r.Say(null, ToolResult.Picture(t.Calls[0].Id, Rig.Picture(false)));
                Check.Equal("Goes on.", t.Calls.Single().Note, "the next step");
                Check.Equal("", t.Message, "the summary is not taken for a message to the user");
                Check.Contains("Six steps are done.", r.Story(r.Api.Messages().Count - 1), "Claude goes on from the summary");
                Check.Contains("sums it up", string.Join("|", r.Progress), "the user sees why it takes a moment");
                Check.Equal("All done.", r.Say(null, ToolResult.Picture(t.Calls[0].Id, Rig.Picture(false))).Message, "the end");
            }
        }

        public static void WhatTheUserAddsArrivesWithTheAnswers()
        {
            using (var r = new Rig())
            {
                r.ThenAct("Looks.", "screenshot").ThenSay("Blue it is.");
                ModelTurn t = r.Say("Draw a house.");
                t = r.Say("Make it blue.", ToolResult.Picture(t.Calls[0].Id, Rig.Picture(false)));
                Check.Equal("Blue it is.", t.Message, "reply");
                Check.Equal(2, r.Api.Messages().Count, "no request in between");
                Check.Contains("Make it blue.", r.Story(1), "Claude sees both at once");
            }
        }
    }

    /// <summary>Cases in which nothing may be carried out, or nothing more.</summary>
    [Suite(Parts = 3)]
    public static class PlanSafetyTests
    {
        private const string Click = "left_click {\"coordinate\":[1,2]}";

        public static void ActsOnlyOnRepliesThatEndNormally()
        {
            foreach (string how in new[] { "refusal", "max_tokens", "lost" })
            {
                using (var r = new Rig())
                {
                    r.Then(() => r.Api.Stream(how, r.Call("Must not run.", Click), how == "lost" ? r.Api.Lost() : r.Api.Pause(300)));
                    r.ThenAct("May run.", "screenshot");
                    ModelTurn t = r.Say("Go.");
                    Check.Equal("May run.", t.Calls.Single().Note, "only the good reply counts after: " + how);
                    if (how != "refusal") Check.Contains("answer: Nothing was carried out", r.Story(1), "Claude is told after: " + how);
                    Check.Equal(how == "refusal" ? "A safety check stopped Claude\u2019s reply. Nothing from it was carried out." : "", string.Join("|", r.Notices), "the user is told after: " + how);
                }
            }
        }

        public static void WaitsUntilTheWholeReplyIsHere()
        {
            using (var r = new Rig())
            {
                long sent = 0;
                var clock = Stopwatch.StartNew();
                r.Then(() => { sent = clock.ElapsedMilliseconds; return r.Api.Stream("tool_use", r.Call("One.", Click), r.Api.Pause(1500), r.Call("Two.", Click)); });
                ModelTurn t = r.Say("Go.");
                Check.Equal("One.|Two.", string.Join("|", t.Calls.Select(c => c.Note)), "both calls");
                Check.That(clock.ElapsedMilliseconds - sent >= 1400, "not before the end of the reply, but after " + (clock.ElapsedMilliseconds - sent) + " ms");
                r.ThenSay("ok");
                Check.Equal("ok", r.Say(null, ToolResult.Ok(t.Calls[0].Id, "first"), ToolResult.Ok(t.Calls[1].Id, "second")).Message, "goes on");
                Check.Contains("answer: 1. left_click: first", r.Story(1), "first answer");
                Check.Contains("answer: 1. left_click: second", r.Story(1), "second answer");
            }
        }

        public static void TellsOfAStepWhileTheReplyIsStillArriving()
        {
            using (var r = new Rig())
            {
                var clock = Stopwatch.StartNew();
                var early = new List<string>();
                long first = 0;
                r.Model.Ahead = c => { lock (early) { if (early.Count == 0) first = clock.ElapsedMilliseconds; early.Add(c == null ? "broken" : c.Name + " " + c.Note); } };
                r.Then(() => r.Api.Stream("tool_use", r.Api.Slowly(r.Call("Fills it in.", Click, "type {\"text\":\"hi\"}"), r.Api.Pause(1200))));
                ModelTurn t = r.Say("Go.");
                long whole = clock.ElapsedMilliseconds;
                Check.Equal("left_click Fills it in.|type Fills it in.", string.Join("|", early), "both steps, in order");
                Check.That(whole - first >= 900, "the first one long before the end, not " + (whole - first) + " ms");
                Check.Equal(2, t.Calls.Count, "the whole reply");

                // This time the connection is lost after the first step. Claude Code asks again by itself.
                early.Clear();
                r.Then(() => r.Api.Stream("tool_use", r.Api.Slowly(r.Call("Fills it in.", Click, Click), r.Api.Lost()))).ThenAct("Once more.", Click);
                t = r.Say(null, ToolResult.Ok(t.Calls[0].Id, "OK"), ToolResult.Ok(t.Calls[1].Id, "OK"));
                Check.Equal("Once more.", t.Calls.Single().Note, "only the good reply counts");
                Check.Equal("left_click Fills it in.|broken", string.Join("|", early), "and nothing of it begins early");
            }
        }

        public static void StopsBeforeAnythingCostsExtra()
        {
            using (var r = new Rig())
            {
                r.Api.ExtraHeaders = FakeAnthropic.Plan("allowed", "allowed");
                r.ThenAct("Must not run.", Click);
                Check.Equal("paid_usage", r.Problem("Go."), "paid extra usage is on");
                Check.Equal(1, r.Api.Messages().Count, "one request in all");
            }
            using (var r = new Rig())
            {
                r.Api.ExtraHeaders = FakeAnthropic.Plan("rejected", "allowed", 1);
                r.ThenAct("Must not run.", Click);
                string kind = r.Problem("Go.");
                Check.That(kind == "paid_usage" || kind == "plan_unclear", "this reply was paid for: " + kind);
                Check.Equal(1, r.Api.Messages().Count, "one request in all");
            }
            // Switched on during a task, before and after the limit of the plan is reached.
            foreach (string status in new[] { "allowed", "allowed_warning", "rejected" })
            {
                using (var r = new Rig())
                {
                    r.ThenAct("Looks.", "screenshot").Then(() => { r.Api.ExtraHeaders = FakeAnthropic.Plan(status, "allowed", 0.99); return r.Api.Stream("tool_use", r.Call("Looks again.", "screenshot")); });
                    ModelTurn t = r.Say("Go.");
                    try { t = r.Say(null, ToolResult.Ok(t.Calls[0].Id, "OK")); }
                    catch (AggregateException) { t = null; }
                    if (t != null) Check.Equal("paid_usage", r.Problem(null, ToolResult.Ok(t.Calls[0].Id, "OK")), "switched on during a task, " + status);
                    Thread.Sleep(500); // Long enough for a request that should not have been made to arrive.
                    Check.Equal(2, r.Api.Messages().Count, "no further request, " + status);
                }
            }
            // The news can come after the step has begun. Then it ends the task before anything else is sent.
            using (var r = new Rig())
            {
                r.ThenAct("Looks.", "screenshot").Then(() => { r.Api.ExtraHeaders = FakeAnthropic.Plan("allowed", "allowed"); return FakeAnthropic.ClosingLate(r.Api.Stream("tool_use", r.Call("Looks again.", "screenshot")), 600); });
                ModelTurn t = r.Say("Go.");
                t = r.Say(null, ToolResult.Ok(t.Calls[0].Id, "OK"));
                Thread.Sleep(1000); // The step itself.
                Check.Equal("paid_usage", r.Problem(null, ToolResult.Ok(t.Calls[0].Id, "OK")), "late news");
                Thread.Sleep(500);
                Check.Equal(2, r.Api.Messages().Count, "no further request after late news");
            }
        }

        public static void NeverWorksWithAKey()
        {
            using (var r = new Rig())
            {
                r.Also = (e, start) => e["ANTHROPIC_API_KEY"] = "sk-ant-api03-made-up-for-a-local-test";
                Check.Equal("claude_code_NotThePlan", r.Problem("Go."), "a key is noticed at the start");
                Check.Equal(0, r.Api.Messages().Count, "and nothing is sent");
            }
            using (var r = new Rig())
            {
                r.Also = (e, start) => { if (start > 1) e["ANTHROPIC_API_KEY"] = "sk-ant-api03-made-up-for-a-local-test"; };
                r.ThenAct("Must not run.", Click);
                Check.Equal("api_key", r.Problem("Go."), "and once more before the first reply counts");
            }
            using (var r = new Rig())
            {
                r.Also = (e, start) => e.Remove("CLAUDE_CODE_OAUTH_TOKEN");
                Check.Equal("claude_code_SignedOut", r.Problem("Go."), "without a sign-in");
                Check.Equal(0, r.Api.Messages().Count, "nothing is sent either");
            }
        }
    }

    /// <summary>What the user sees when something is in the way.</summary>
    [Suite(Parts = 2)]
    public static class PlanProblemTests
    {
        public static void SaysWhenTheLimitOfThePlanIsReached()
        {
            using (var r = new Rig())
            {
                r.Then(() => { r.Api.ExtraHeaders = FakeAnthropic.Plan("rejected", "rejected", 1); return r.Api.Error(429, "rate_limit_error"); });
                AssistantException e = Check.Throws<AssistantException>(() => r.Say("Go."), "limit");
                foreach (string part in new[] { "5-hour limit of your Claude plan", "It resets ", "Nothing extra was charged" }) Check.Contains(part, e.Message, e.Kind);
            }
        }

        public static void SaysWhenTheSignInHasEnded()
        {
            using (var r = new Rig())
            {
                for (int i = 0; i < 4; i++) r.Then(() => r.Api.Error(401, "authentication_error"));
                Check.Equal("signed_out", r.Problem("Go."), "kind");
            }
        }

        public static void SaysWhenTheConversationIsTooLong()
        {
            using (var r = new Rig())
            {
                r.ThenAct("Looks.", "screenshot").Then(() => r.Api.Error(413, "request_too_large"));
                ModelTurn t = r.Say("Go.");
                Check.Equal("too_long", r.Problem(null, ToolResult.Ok(t.Calls[0].Id, "OK")), "nothing to sum up yet");
                r.Model.Abandon();
                r.ThenSay("Here again.");
                Check.Equal("Here again.", r.Say("Carry on.").Message, "a follow-up works");
                Check.Contains("User: Go.", r.Story(r.Api.Messages().Count - 1), "and knows what came before");
            }
        }

        public static void TriesAgainWhenClaudeIsBusy()
        {
            using (var r = new Rig())
            {
                r.Then(() => r.Api.Error(529, "overloaded_error")).ThenSay("Here I am.");
                Check.Equal("Here I am.", r.Say("Go.").Message, "gets through");
                Check.Equal("Claude is busy. Trying again (1 of 6)", string.Join("|", r.Progress), "says so");
            }
        }

        public static void SaysWhenThereIsNoConnection()
        {
            using (var r = new Rig())
            {
                r.Also = (e, start) => { e["ANTHROPIC_BASE_URL"] = "http://127.0.0.1:9"; e["CLAUDE_CODE_MAX_RETRIES"] = "1"; };
                Check.Equal("offline", r.Problem("Go."), "kind");
                Check.Equal("Can\u2019t reach Anthropic. Trying again (1 of 1)", string.Join("|", r.Progress), "says so");
            }
        }

        public static void SaysWhenClaudeCodeEndsByItself()
        {
            using (var r = new Rig())
            {
                r.ThenAct("Looks.", "screenshot");
                ModelTurn t = r.Say("Go.");
                using (Process p = Process.GetProcessById(r.Model.ProcessId)) { p.Kill(); p.WaitForExit(); }
                Check.Equal("ended", r.Problem(null, ToolResult.Ok(t.Calls[0].Id, "OK")), "kind");
                r.Model.Abandon();
                r.ThenSay("Back again.");
                Check.Equal("Back again.", r.Say("Hello?").Message, "the next task works");
            }
        }

        public static void SaysWhenAnotherModelTakesOver()
        {
            using (var r = new Rig())
            {
                r.Then(() => r.Api.Stream("refusal")).Then(() => r.Api.Stream("refusal")).Then(() => { r.Api.Model = "claude-sonnet-5"; return r.Api.Say("Hello from another model."); });
                Check.Equal("Hello from another model.", r.Say("Go.").Message, "reply");
                Check.Contains("goes on with Claude Sonnet 5.", string.Join("|", r.Notices), "the user is told");
                int process = r.Model.ProcessId;
                r.Then(() => { r.Api.Model = "claude-sonnet-5-6"; return r.Api.Say("Back."); });
                Check.Equal("Back.", r.Say("And now?").Message, "next task");
                Check.That(process != r.Model.ProcessId, "starts afresh");
                Check.Equal("claude-sonnet-5-6", Json.Str(Json.ReadObject(r.Api.Messages().Last().Body), "model"), "with the chosen model again");
            }
        }
    }

    /// <summary>The whole loop with the real Claude Code. Only the screen, the mouse and the keyboard are stand-ins.</summary>
    [Suite]
    public static class PlanTaskTests
    {
        public static void CarriesOutATask()
        {
            using (var r = new Rig())
            {
                var d = new FakeDesk { Picture = Rig.Picture(false) };
                d.TargetIs("Button", "Send");
                r.ThenAct("Looks once more.", "screenshot").ThenAct("Sends the message.", "left_click {\"coordinate\":[100,200]}").ThenSay("The message is sent.");
                RunResult done = d.Run(r.Model);
                Check.Equal("Finished: The message is sent.", done.State + ": " + done.Message, "result");
                Check.Equal("Click 201,401", string.Join("|", d.Done), "carried out");
                Check.Equal("Sends the message.", d.Asked.Single().ClaudeSays, "after asking, with Claude\u2019s own words");
                Check.Contains("answer: 1. left_click: OK\nThe screen now, 1920x1080 pixels:\nanswer: picture " + Convert.ToBase64String(d.Picture.Bytes), r.Story(2), "Claude gets the result and a new picture");
                Check.Equal(3, done.Steps, "steps");
                Check.That(Rig.IsRunning(r.Model.ProcessId), "ready for a follow-up");
            }
        }

        public static void StopEndsEverythingAtOnce()
        {
            using (var r = new Rig())
            {
                var d = new FakeDesk { Picture = Rig.Picture(false) };
                var asked = new ManualResetEventSlim();
                r.ThenAct("Looks at the screen.", "screenshot").Then(() => { asked.Set(); return r.Api.Stream("tool_use", r.Api.Pause(20000), r.Call("Too late.", "screenshot")); });
                Task<RunResult> run = Task.Run(() => d.Session(r.Model).RunAsync("Go."));
                Check.That(asked.Wait(30000), "Claude is thinking");
                List<int> processes = r.Processes();
                Check.That(processes.Count >= 2, "Claude Code and its connection to Glide");
                var clock = Stopwatch.StartNew();
                d.Control.Stop("You stopped it.");
                Check.That(run.Wait(3000), "ends");
                Console.WriteLine("      stopped after " + clock.ElapsedMilliseconds + " ms");
                Check.Equal("Stopped: You stopped it.", run.Result.State + ": " + run.Result.Message, "result");
                while (clock.ElapsedMilliseconds < 3000 && processes.Any(Rig.IsRunning)) Thread.Sleep(20);
                Check.Equal("", string.Join(",", processes.Where(Rig.IsRunning)), "still running");
            }
        }
    }
}
