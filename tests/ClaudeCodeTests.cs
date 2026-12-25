using System;
using System.CodeDom.Compiler;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Glide.Core;

namespace Glide.Tests
{
    [Suite]
    public static class ComputerToolTests
    {
        private static IDictionary<string, object> Input(string json) { return Json.ReadObject(json); }

        public static void OffersOnlyActionsTheAppKnows()
        {
            var tool = Json.ReadObject(Json.Write(ComputerTool.Definition()));
            var items = Json.Child(Json.Child(Json.Child(Json.Child(tool, "inputSchema"), "properties"), "actions"), "items");
            var names = ((IEnumerable)Json.Get(Json.Child(Json.Child(items, "properties"), "action"), "enum")).Cast<string>().ToList();
            Check.Equal(22, names.Count, "number of actions");
            foreach (string n in names)
            {
                try { ComputerAction.Parse(n, null); }
                catch (ProtocolException e) { Check.Lacks("not available", e.Message, n); }
            }
            foreach (string n in new[] { "left_mouse_down", "left_mouse_up", "hold_key" }) Check.That(!names.Contains(n), n + " is left out");
        }

        public static void ReadsSeveralActionsFromOneCall()
        {
            var calls = ComputerTool.Read("toolu_1", Input("{\"note\":\" Opens the menu. \",\"actions\":[{\"action\":\"left_click\",\"coordinate\":[1,2]},{\"action\":\"screenshot\"}]}"));
            Check.Equal("toolu_1/0 left_click|toolu_1/1 screenshot", string.Join("|", calls.Select(c => c.Id + " " + c.Name)), "calls");
            Check.That(calls.All(c => c.Note == "Opens the menu." && ComputerTool.CallId(c) == "toolu_1"), "note and call");
            Check.Equal("1,2", ComputerAction.Parse(calls[0].Name, calls[0].Input).At.ToString(), "position");
        }

        public static void RefusesCallsItCannotRead()
        {
            string many = string.Join(",", Enumerable.Repeat("{\"action\":\"screenshot\"}", 25));
            foreach (string json in new[] { "{}", "{\"actions\":[]}", "{\"actions\":\"screenshot\"}", "{\"actions\":[{\"coordinate\":[1,2]}]}", "{\"actions\":[" + many + "]}" })
            {
                var last = ComputerTool.Read("t", Input(json)).Last();
                Check.Contains("from 1 to 20 actions", Check.Throws<ProtocolException>(() => ComputerAction.Parse(last.Name, last.Input), json).Message, json);
            }
            Check.Equal(21, ComputerTool.Read("t", Input("{\"actions\":[" + many + "]}")).Count, "twenty actions and one refusal");
        }

        public static void AnswersWithNumberedLinesAndPictures()
        {
            var picture = new EncodedImage { Bytes = new byte[] { 1, 2, 3 }, MediaType = "image/png", Width = 1920, Height = 1080 };
            var calls = ComputerTool.Read("t", Input("{\"actions\":[{\"action\":\"screenshot\"},{\"action\":\"left_click\"},{\"action\":\"type\"}]}"));
            var last = ToolResult.Error("t/2", "The user declined this action.");
            last.Image = picture;
            var answer = Json.ReadObject(Json.Write(ComputerTool.Answer(calls, new[] { ToolResult.Picture("t/0", picture), ToolResult.Ok("t/1", "OK"), last })));
            var parts = Json.Objects(answer, "content").Select(p => Json.Str(p, "text") ?? Json.Str(p, "mimeType") + " " + Json.Str(p, "data")).ToList();
            Check.Equal("1. screenshot: 1920x1080 pixels:|image/png AQID|2. left_click: OK\n3. type: The user declined this action.\nThe screen now, 1920x1080 pixels:|image/png AQID", string.Join("|", parts), "answer");
            Check.Equal(null, Json.Get(answer, "isError"), "never marked as an error, because that would drop the picture");

            // Something came up and was gone again before the last picture.
            last = ToolResult.Ok("t/0", "OK");
            last.Image = picture;
            last.Passed.Add(new EncodedImage { Bytes = new byte[] { 9 }, MediaType = "image/jpeg", Width = 300, Height = 80, Caption = "This was here for a moment:" });
            answer = Json.ReadObject(Json.Write(ComputerTool.Answer(calls.Take(1).ToList(), new[] { last })));
            parts = Json.Objects(answer, "content").Select(p => Json.Str(p, "text") ?? Json.Str(p, "mimeType") + " " + Json.Str(p, "data")).ToList();
            Check.Equal("1. screenshot: OK\nThis was here for a moment:|image/jpeg CQ==|The screen now, 1920x1080 pixels:|image/png AQID", string.Join("|", parts), "what passed comes before what is there now");

            // Only two small things have changed, then nothing.
            last = ToolResult.Ok("t/0", "OK");
            last.Image = new EncodedImage { Width = 1920, Height = 1080, Parts = new List<EncodedImage> { new EncodedImage { Bytes = new byte[] { 1 }, MediaType = "image/png", Width = 224, Height = 84, X = 40, Y = 60 }, new EncodedImage { Bytes = new byte[] { 2 }, MediaType = "image/png", Width = 300, Height = 100, X = 900, Y = 0 } } };
            Func<string> told = () => string.Join("|", Json.Objects(Json.ReadObject(Json.Write(ComputerTool.Answer(calls.Take(1).ToList(), new[] { last }))), "content").Select(p => Json.Str(p, "text") ?? Json.Str(p, "mimeType") + " " + Json.Str(p, "data")));
            Check.Equal("1. screenshot: OK\nOnly this has changed on the screen since your last picture.\n224x84 pixels with the top left corner at [40, 60] on the screen:|image/png AQ==|300x100 pixels with the top left corner at [900, 0] on the screen:|image/png Ag==", told(), "each part with its place");
            last.Image.Parts.Clear();
            Check.Equal("1. screenshot: OK\nNothing on the screen has changed since your last picture.", told(), "no picture at all");
        }
    }

    /// <summary>Lines as Claude Code prints them, one after the other.</summary>
    public sealed class Printed
    {
        public readonly ReplyReader Reader = new ReplyReader(ClaudeOptions.Opus);
        public readonly List<string> Notices = new List<string>(), Progress = new List<string>(), Discarded = new List<string>();
        public PlanUse Plan;
        private int _id;

        public Printed()
        {
            Reader.Notice = Notices.Add;
            Reader.Progress = Progress.Add;
            Reader.Discarded = Discarded.Add;
            Reader.Plan = p => Plan = p;
        }

        public ModelTurn Line(params object[] fields) { return Reader.Read(Json.ReadObject(Json.Write(Json.Obj(fields)))); }
        public ModelTurn Stream(params object[] fields) { return Line("type", "stream_event", "event", Json.Obj(fields), "parent_tool_use_id", null); }
        public ModelTurn Limits(params object[] info) { return Line("type", "rate_limit_event", "rate_limit_info", Json.Obj(info)); }
        public ModelTurn Covered() { return Limits("status", "allowed", "overageStatus", "rejected", "isUsingOverage", false); }
        public ModelTurn FromSystem(string kind, params object[] fields) { return Line(new object[] { "type", "system", "subtype", kind }.Concat(fields).ToArray()); }
        public ModelTurn Init(object keySource, params string[] tools) { return FromSystem("init", "apiKeySource", keySource, "tools", tools); }
        public ModelTurn Result(string text) { return Line("type", "result", "subtype", "success", "is_error", false, "stop_reason", "end_turn", "result", text); }

        public object Text(string s) { return Json.Obj("type", "text", "text", s); }
        public object Thought(string s) { return Json.Obj("type", "thinking", "thinking", s); }
        public object Click(string note = "Clicks.")
        {
            return Json.Obj("type", "tool_use", "id", "t" + ++_id, "name", ReplyReader.Tool, "input", Json.Obj("note", note, "actions", new[] { Json.Obj("action", "left_click", "coordinate", new[] { 1, 2 }) }));
        }

        public void Start(string model = ClaudeOptions.Opus)
        {
            Stream("type", "message_start", "message", Json.Obj("model", model, "usage", Json.Obj("input_tokens", 10, "cache_read_input_tokens", 300)));
        }

        public ModelTurn Block(object block) { return Line("type", "assistant", "message", Json.Obj("model", ClaudeOptions.Opus, "content", new[] { block })); }

        /// <summary>A call as it is being written, in pieces of this size.</summary>
        public void Writes(object call, int size, int length = int.MaxValue)
        {
            var d = (IDictionary<string, object>)call;
            Stream("type", "content_block_start", "index", 0, "content_block", Json.Obj("type", "tool_use", "id", d["id"], "name", d["name"], "input", Json.Obj()));
            string all = Json.Write(d["input"]);
            for (int i = 0; i < Math.Min(length, all.Length); i += size) Stream("type", "content_block_delta", "index", 0, "delta", Json.Obj("type", "input_json_delta", "partial_json", all.Substring(i, Math.Min(size, all.Length - i))));
            if (length >= all.Length) Stream("type", "content_block_stop", "index", 0);
        }

        /// <summary>A whole reply. Without an end it breaks off, as when the connection is lost.</summary>
        public ModelTurn Reply(string end, params object[] blocks)
        {
            Start();
            foreach (object b in blocks) Check.Equal(null, Block(b), "nothing is given out while the reply is still arriving");
            if (end != null) Stream("type", "message_delta", "delta", Json.Obj("stop_reason", end), "usage", Json.Obj("output_tokens", 40));
            return Stream("type", "message_stop");
        }

        public static AssistantException Failure(string error, params object[] more)
        {
            var p = new Printed();
            p.Line(new object[] { "type", "assistant", "error", error, "is_api_error_message", true, "message", Json.Obj("model", "<synthetic>", "content", new[] { p.Text("Something odd, with key sk-ant-api03-TESTONLY0123") }) }.Concat(more).ToArray());
            return Check.Throws<AssistantException>(() => p.Line("type", "result", "subtype", "success", "is_error", true, "stop_reason", "stop_sequence", "result", "x"), error);
        }
    }

    [Suite]
    public static class ReplyReaderTests
    {
        public static void GivesOutAReplyOnceItIsCompleteAndCovered()
        {
            var p = new Printed();
            Check.Equal(null, p.Reply("tool_use", p.Thought("Opening the menu."), p.Text("Let me see."), p.Click(), p.Click("")), "not before the plan is confirmed");
            Check.That(p.Reader.WaitsForPlan, "it waits for that");
            ModelTurn t = p.Covered();
            Check.Equal("t1/0,t2/0", string.Join(",", t.Calls.Select(c => c.Id)), "both calls");
            Check.That(!t.Last, "more is to come, unless Claude says otherwise");
            Check.Equal("Let me see.|Clicks.|Opening the menu.", t.Message + "|" + t.Calls[0].Note + "|" + t.Calls[1].Note, "words and notes");
            Check.Equal("10/300/40", t.Usage.Input + "/" + t.Usage.CacheRead + "/" + t.Usage.Output, "tokens");
            Check.That(p.Reply("tool_use", p.Click()) != null, "the next one is given out at once");
            Check.Equal(0, p.Discarded.Count, "nothing was discarded");
        }

        public static void CarriesOutNothingFromAReplyThatDidNotEndNormally()
        {
            foreach (string end in new[] { null, "refusal", "max_tokens", "pause_turn", "model_context_window_exceeded", "end_turn", "something_new" })
            {
                var p = new Printed();
                p.Covered();
                Check.Equal(null, p.Reply(end, p.Click()), "not given out: " + end);
                Check.Equal("t1", string.Join(",", p.Discarded), "the call gets an answer that says so: " + end);
                Check.Equal(end == "refusal" ? 1 : 0, p.Notices.Count, "the user is told of a refusal: " + end);
                Check.Equal("t2/0", p.Reply("tool_use", p.Click()).Calls.Single().Id, "the next good reply counts: " + end);
            }
            var cut = new Printed();
            cut.Covered();
            cut.Start();
            cut.Block(cut.Click());
            Check.That(cut.Reply("tool_use", cut.Click()) != null, "a reply that never ended is replaced by the next");
            Check.Equal("t1", string.Join(",", cut.Discarded), "and its call is not carried out");
        }

        public static void GivesOutEachStepOnceItIsWritten()
        {
            const string first = "{\"note\":\"Types \\\"a}\\\\\\\" in [the] box\",\"actions\":[{\"action\":\"left_click\",\"coordinate\":[1,2]}", second = ",{\"action\":\"type\",\"text\":\"{\\\"x\\\":[1,2]} \\u00e9\"}", rest = "],\"last\":true}";
            string all = first + second + rest;
            foreach (int size in new[] { 1, 2, 7, 1000 })
            {
                var p = new PartialCall("t1");
                var got = new List<ToolCall>();
                for (int i = 0; i < all.Length; i += size)
                {
                    got.AddRange(p.Add(all.Substring(i, Math.Min(size, all.Length - i))));
                    int read = i + size;
                    Check.Equal((read >= first.Length ? 1 : 0) + (read >= first.Length + second.Length ? 1 : 0), got.Count, "after " + read + " letters in pieces of " + size);
                }
                var whole = ComputerTool.Read("t1", Json.ReadObject(all));
                Check.Equal(string.Join("|", whole.Select(c => c.Id + c.Name + c.Note + Json.Write(c.Input))), string.Join("|", got.Select(c => c.Id + c.Name + c.Note + Json.Write(c.Input))), "the same as in the whole call");
            }
            foreach (string odd in new[]
            {
                "{\"actions\":[{\"action\":\"left_click\",\"coordinate\":[1,2]}],\"note\":\"Too late.\"}", "{\"note\":\"\",\"actions\":[{\"action\":\"left_click\",\"coordinate\":[1,2]}]}",
                "{\"note\":\"x\",\"actions\":{\"a\":{\"action\":\"left_click\"}}}", "{\"note\":\"x\",\"other\":[{\"action\":\"left_click\"}]}", "{\"note\":\"x\",\"actions\":[[{\"action\":\"left_click\"}]]}", "{\"note\":\"x\",\"actions\":[{oops}]}", "[{\"action\":\"left_click\"}]", "}}]]{{"
            }) Check.Equal(0, new PartialCall("t").Add(odd).Count, "waits for the whole reply: " + odd);
            string many = "{\"note\":\"x\",\"actions\":[" + string.Join(",", Enumerable.Repeat("{\"action\":\"left_click\",\"coordinate\":[1,2]}", 25)) + "]}";
            Check.Equal(20, new PartialCall("t").Add(many).Count, "not more than are allowed");
        }

        public static void GivesOutNothingEarlyAfterABrokenReply()
        {
            var p = new Printed();
            var early = new List<string>();
            p.Reader.Ahead = c => { early.Add(c == null ? "broken" : c.Id); return true; };
            p.Covered();
            object call = p.Click();
            p.Start();
            p.Writes(call, 9);
            Check.Equal("t1/0", string.Join(",", early), "before the reply is complete");
            p.Block(call);
            Check.Equal(null, p.Stream("type", "message_delta", "delta", Json.Obj("stop_reason", "refusal"), "usage", Json.Obj("output_tokens", 4)), "not yet");
            Check.Equal(null, p.Stream("type", "message_stop"), "not given out as a whole");
            Check.That(p.Reader.MayHaveBegun("t1"), "Claude is told that it may have begun");
            Check.Equal("A safety check stopped Claude\u2019s reply. Nothing more from it was carried out.", p.Notices.Single(), "and so is the user");
            call = p.Click();
            p.Start();
            p.Writes(call, 9);
            p.Block(call);
            p.Stream("type", "message_delta", "delta", Json.Obj("stop_reason", "tool_use"), "usage", Json.Obj("output_tokens", 4));
            Check.Equal("t2/0", p.Stream("type", "message_stop").Calls.Single().Id, "the next reply counts");
            Check.Equal("t1/0,broken", string.Join(",", early), "but only as a whole");
            p.Start();
            p.Writes(p.Click(), 9);
            Check.Equal("t1/0,broken,t3/0", string.Join(",", early), "the one after it begins early again");

            // The connection is lost in the middle of a call, and Claude Code asks again.
            early.Clear();
            p.Start();
            Check.Equal("broken", string.Join(",", early), "noticed when the next reply starts");
            p.Writes(p.Click(), 9);
            Check.Equal("broken", string.Join(",", early), "which then waits");

            // Another tool, or nobody who wants to know.
            p = new Printed();
            p.Covered();
            p.Start();
            p.Writes(p.Click(), 9);
            Check.That(!p.Reader.MayHaveBegun("t1"), "nothing has begun if nobody listened");
        }

        public static void GivesUpWhenRepliesKeepBreakingOff()
        {
            var p = new Printed();
            p.Covered();
            for (int i = 0; i < 3; i++) p.Reply(null, p.Click());
            Check.Equal("broken_replies", Check.Throws<AssistantException>(() => p.Reply(null, p.Click()), "the fourth in a row").Kind, "reason");
        }

        public static void NeverRunsOnPaidUsage()
        {
            foreach (object[] info in new[]
            {
                new object[] { "status", "allowed", "overageStatus", "allowed" }, new object[] { "status", "allowed", "overageStatus", "allowed_warning" },
                new object[] { "status", "allowed", "isUsingOverage", true }, new object[] { "status", "allowed", "overageInUse", true }, new object[] { "overageEnabled", true }
            })
            {
                var p = new Printed();
                p.Reply("tool_use", p.Click());
                object[] now = info;
                Check.Contains("claude.ai/settings/usage", Check.Throws<AssistantException>(() => p.Limits(now), string.Join(" ", now)).Message, "says where to switch it off");
            }
            var over = new Printed();
            over.Reply("tool_use", over.Click());
            Check.Equal(null, over.Limits("status", "rejected", "overageStatus", "rejected"), "a reply past the limit of the plan is not trusted");
            Check.That(over.Reader.WaitsForPlan, "and never given out");
            over = new Printed();
            over.Reply("end_turn", over.Text("Hello."));
            Check.Equal("plan_unclear", Check.Throws<AssistantException>(() => over.Result("Hello."), "no word about the plan").Kind, "reason");
        }

        public static void InsistsOnThePlanAndOnItsOwnTool()
        {
            new Printed().Init("none", ReplyReader.Tool);
            foreach (object source in new object[] { "ANTHROPIC_API_KEY", "apiKeyHelper", null })
                Check.Equal("api_key", Check.Throws<AssistantException>(() => new Printed().Init(source, ReplyReader.Tool), "key").Kind, "key from " + source);
            Check.Equal("no_tool", Check.Throws<AssistantException>(() => new Printed().Init("none"), "no tool").Kind, "no connection to Glide");
            Check.Contains("Bash", Check.Throws<AssistantException>(() => new Printed().Init("none", ReplyReader.Tool, "Bash"), "another tool").Message, "a tool that goes around the checks");
        }

        public static void SaysWhenAnotherModelAnswers()
        {
            var p = new Printed();
            p.Covered();
            p.Start("claude-opus-5-6-20261210");
            Check.That(!p.Reader.ModelChanged, "a date in the name is no change");
            p.FromSystem("model_refusal_fallback", "original_model", "claude-opus-5-6", "fallback_model", "claude-opus-4-8");
            p.Start("claude-opus-4-8");
            Check.That(p.Reader.ModelChanged, "noticed");
            Check.Equal("A safety check stopped Claude Opus 5.6 again, so Claude Code goes on with Claude Opus 4.8.", p.Notices.Single(), "said once");
            p = new Printed();
            p.Start("claude-sonnet-5-6");
            p.Start("claude-sonnet-5-6");
            Check.Equal("Claude Code is using Claude Sonnet 5.6 for now, not Claude Opus 5.6.", p.Notices.Single(), "also without a reason given");
        }

        public static void GoesOnWhenTheUserAddedSomethingLate()
        {
            var p = new Printed();
            p.Covered();
            p.Reader.Sent();
            p.Line("type", "user", "isReplay", true);
            p.Reader.Sent();
            p.Reply("end_turn", p.Text("First."));
            Check.Equal(null, p.Result("First."), "the second message has not been read yet");
            p.Line("type", "user", "isReplay", true);
            p.Reply("end_turn", p.Text("Second."));
            Check.Equal("First.\nSecond.", p.Result("Second.").Message, "both answers");
            p.Reader.Sent();
            p.Line("type", "user", "isReplay", true);
            Check.Equal("Only this.", p.Result(" Only this. ").Message, "falls back to the result");
        }

        public static void SaysHowMuchOfThePlanIsUsed()
        {
            var p = new Printed();
            p.Covered();
            Check.Equal(null, p.Plan, "nothing known yet");
            p.Limits("status", "allowed", "unifiedWindows", Json.Obj("seven_day", Json.Obj("utilization", 0.34)));
            Check.Equal("34% of your weekly limit used", p.Plan.Describe(), "week");
            p.Limits("status", "allowed_warning", "rateLimitType", "five_hour", "utilization", 0.834, "unifiedWindows", Json.Obj("seven_day", Json.Obj("utilization", 0.34)));
            Check.Equal("83% of your 5-hour limit and 34% of your weekly limit used", p.Plan.Describe(), "both");
            Check.Equal("", new PlanUse().Describe(), "unknown");
        }

        public static void ExplainsProblemsInPlainWords()
        {
            AssistantException e = Printed.Failure("rate_limit", "api_error", "usage_limit_reached", "api_error_params", Json.Obj("rate_limit_info", Json.Obj("rateLimitType", "five_hour", "resetsAt", FakeAnthropic.Reset)));
            foreach (string part in new[] { "5-hour limit of your Claude plan", "It resets ", "Nothing extra was charged" }) Check.Contains(part, e.Message, "plan limit");
            Check.Contains("weekly limit", Printed.Failure("rate_limit", "api_error_params", Json.Obj("rate_limit_info", Json.Obj("rateLimitType", "seven_day_opus"))).Message, "weekly limit");
            Check.Contains("in a minute", Printed.Failure("rate_limit").Message, "too many requests");
            Check.Contains("sign in again", Printed.Failure("authentication_failed").Message, "sign-in");
            Check.Contains("internet connection", Printed.Failure("server_error", "api_error", "connection_failed").Message, "offline");
            Check.Contains("having trouble", Printed.Failure("server_error").Message, "trouble at Anthropic");
            Check.Contains("Claude Opus 5.6 is not available", Printed.Failure("model_not_found").Message, "model");
            e = Printed.Failure("unknown");
            Check.Contains("Something odd", e.Message, "details of anything else");
            Check.Lacks("TESTONLY", e.Message, "but never a key");
            var p = new Printed();
            Check.Equal("refusal", Check.Throws<AssistantException>(() => p.Line("type", "result", "subtype", "success", "is_error", true, "stop_reason", "refusal"), "declined").Kind, "declined");
            Check.Throws<AssistantException>(() => p.Line("type", "result", "subtype", "error_during_execution"), "an end that is not a success");
            p.FromSystem("api_retry", "attempt", 2, "max_retries", 6, "error_status", 529);
            p.FromSystem("api_retry", "attempt", 3, "max_retries", 6, "error_status", null);
            Check.Equal("Claude is busy. Trying again (2 of 6)|Can\u2019t reach Anthropic. Trying again (3 of 6)", string.Join("|", p.Progress), "second tries");
            var now = new DateTime(2026, 12, 24, 9, 0, 0);
            Check.Equal("at " + now.ToString("t"), ReplyReader.When(now, now), "today");
            Check.Contains("on ", ReplyReader.When(now.AddDays(3), now), "another day");
        }

        public static void IgnoresWhatItDoesNotKnow()
        {
            var p = new Printed();
            p.FromSystem("status", "status", "requesting");
            p.Line("type", "tool_progress", "elapsed_time_seconds", 30);
            p.Line("type", "something_new", "x", new[] { 1, 2 });
            p.Line("nothing", 1);
            Check.Equal(null, p.Line("type", "assistant", "parent_tool_use_id", "t9", "message", Json.Obj("content", new[] { p.Click() })), "helpers of Claude Code do not count");
            Check.Equal(0, p.Notices.Count + p.Progress.Count, "no messages");
        }
    }

    [Suite]
    public static class ClaudeCodeTests
    {
        /// <summary>A program that looks like Claude Code from the outside. It prints its arguments and its variables.</summary>
        private static string StandIn(string version, string product = "Claude Code")
        {
            string file = Path.Combine(Temp.Folder(), "claude.exe");
            string source = "using System; using System.Linq; [assembly: System.Reflection.AssemblyProduct(\"" + product + "\")] [assembly: System.Reflection.AssemblyFileVersion(\"" + version + "\")]" +
                "static class P { static void Main(string[] a) { foreach (string s in a) Console.WriteLine(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s)));" +
                "foreach (string k in Environment.GetEnvironmentVariables().Keys.Cast<string>()) Console.WriteLine(k + \"=\" + Environment.GetEnvironmentVariable(k)); } }";
            using (var compiler = CodeDomProvider.CreateProvider("CSharp"))
            {
                var made = compiler.CompileAssemblyFromSource(new CompilerParameters(new[] { "System.dll", "System.Core.dll" }, file) { GenerateExecutable = true }, source);
                Check.That(!made.Errors.HasErrors, "the stand-in compiles");
            }
            return file;
        }

        private static List<string> Run(ProcessStartInfo p)
        {
            p.CreateNoWindow = p.RedirectStandardOutput = true;
            using (Process c = Process.Start(p)) return c.StandardOutput.ReadToEnd().Split(new[] { "\r\n" }, StringSplitOptions.None).ToList();
        }

        public static void PicksACopyThatIsNewEnough()
        {
            string old = StandIn("2.1.200.0"), good = StandIn("2.1.354.0"), other = StandIn("9.0.0.0", "Something else"), missing = Path.Combine(Temp.Folder(), "claude.exe");
            Check.Equal(good, ClaudeCode.Choose(new[] { missing, other, old, good }).FileName, "the first that will do");
            ClaudeCode only = ClaudeCode.Choose(new[] { other, old });
            Check.Equal(old, only.FileName, "an old one is better than none");
            ClaudeStatus s = ClaudeCode.Check(only, Temp.Folder());
            Check.Equal(ClaudeState.TooOld, s.State, "state");
            Check.Contains("2.1.200", s.Message, "names the version");
            Check.Equal(null, ClaudeCode.Choose(new[] { missing, other }), "none");
            Check.Equal(ClaudeState.Missing, ClaudeCode.Check(null, Temp.Folder()).State, "missing");
        }

        /// <summary>Keys, tokens and other providers set on this PC must never reach Claude Code.</summary>
        public static void HidesEveryKeyFromClaudeCode()
        {
            string[] steering =
            {
                "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "ANTHROPIC_CUSTOM_HEADERS", "ANTHROPIC_MODEL", "ANTHROPIC_PROFILE", "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX",
                "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CONFIG_DIR", "AWS_BEARER_TOKEN_BEDROCK", "GOOGLE_APPLICATION_CREDENTIALS", "DISABLE_PROMPT_CACHING", "anthropic_api_key2"
            };
            ClaudeCode program = ClaudeCode.Choose(new[] { StandIn("2.1.355.0") });
            foreach (string name in steering) Environment.SetEnvironmentVariable(name, "TESTONLY");
            List<string> seen;
            try { seen = Run(program.Prepare("", Temp.Folder())); }
            finally { foreach (string name in steering) Environment.SetEnvironmentVariable(name, null); }
            Check.Equal("", string.Join(" ", seen.Where(l => l.Contains("TESTONLY"))), "passed on");
            string profile = seen.Single(l => l.StartsWith("ANTHROPIC_CONFIG_DIR=", StringComparison.OrdinalIgnoreCase));
            Check.Equal(0, Directory.GetFileSystemEntries(profile.Substring(profile.IndexOf('=') + 1)).Length, "a sign-in that is billed by use is looked for in an empty folder");
            Check.That(seen.Any(l => l.StartsWith("PATH=", StringComparison.OrdinalIgnoreCase)), "ordinary variables stay");
            Check.That(seen.Contains("FORCE_PROMPT_CACHING_5M=1"), "the cheaper way of remembering");
        }

        public static void ArgumentsArriveUnchanged()
        {
            ClaudeCode program = ClaudeCode.Choose(new[] { StandIn("2.1.355.0") });
            string[] sent = { "-p", "", "two words", "a \"quoted\" word", "C:\\folder\\", "C:\\my folder\\", "back\\\"slash", "{\"a\":\"C:\\\\x\\\\\"}", "line one\nline two \u2019 \u00e9", "tab\there", ComputerTool.Instructions };
            var got = Run(program.Prepare(ClaudeCode.CommandLine(sent), Temp.Folder())).Take(sent.Length).Select(l => Encoding.UTF8.GetString(Convert.FromBase64String(l))).ToList();
            for (int i = 0; i < sent.Length; i++) Check.Equal(sent[i], got[i], "argument " + i);
        }

        public static void AcceptsOnlyASignInWithThePlan()
        {
            Func<string, ClaudeState> state = json => ClaudeCode.Judge(json).State;
            const string plan = "\"loggedIn\":true,\"authMethod\":\"claude.ai\",\"apiProvider\":\"firstParty\"";
            Check.Equal(ClaudeState.Ready, state("{" + plan + "}"), "plan");
            Check.Equal(ClaudeState.SignedOut, state("{\"loggedIn\":false,\"authMethod\":\"none\",\"apiProvider\":\"firstParty\"}"), "signed out");
            foreach (string json in new[]
            {
                "{" + plan + ",\"apiKeySource\":\"ANTHROPIC_API_KEY\"}", "{\"loggedIn\":true,\"authMethod\":\"api_key\",\"apiProvider\":\"firstParty\"}", "{\"loggedIn\":true,\"authMethod\":\"api_key_helper\",\"apiProvider\":\"firstParty\"}",
                "{\"loggedIn\":true,\"authMethod\":\"claude.ai\",\"apiProvider\":\"bedrock\"}", "{\"loggedIn\":true,\"authMethod\":\"third_party\"}", "{\"loggedIn\":true}"
            }) Check.Equal(ClaudeState.NotThePlan, state(json), json);
            foreach (string json in new[] { null, "", "hello", "[]", "{}", "{\"loggedIn\":\"yes\"}" }) Check.Equal(ClaudeState.Unclear, state(json), json ?? "nothing");
            Check.Contains("your Claude Max plan.", ClaudeCode.Judge("{" + plan + ",\"subscriptionType\":\"max\"}").Message, "names the plan");
            foreach (string odd in new[] { "", ",\"subscriptionType\":null", ",\"subscriptionType\":\"a_new kind\"" }) Check.Contains("your Claude plan.", ClaudeCode.Judge("{" + plan + odd + "}").Message, "if it is known: " + odd);
        }

        /// <summary>The real Claude Code with a made-up sign-in in a new folder, and without a way to the internet.</summary>
        public static void SignsOut()
        {
            ClaudeCode program = ClaudeCode.Find();
            if (program == null || program.Version < ClaudeCode.Oldest) throw new SkipException("this PC has no Claude Code that is new enough");
            string folder = Temp.Folder();
            program.ForTests = e =>
            {
                foreach (string name in new[] { "CLAUDE_CONFIG_DIR", "LOCALAPPDATA", "APPDATA", "TEMP", "TMP" }) e[name] = folder;
                e["HTTPS_PROXY"] = e["HTTP_PROXY"] = "http://127.0.0.1:9";
            };
            Check.Equal(ClaudeState.SignedOut, ClaudeCode.Check(program, folder).State, "at first");
            var signIn = Json.Obj("accessToken", "sk-ant-oat01-made-up", "refreshToken", "sk-ant-ort01-made-up", "expiresAt", (FakeAnthropic.Reset + 86400) * 1000, "scopes", new[] { "user:inference", "user:profile" }, "subscriptionType", "pro");
            File.WriteAllText(Path.Combine(folder, ".credentials.json"), Json.Write(Json.Obj("claudeAiOauth", signIn)));
            ClaudeStatus now = ClaudeCode.Check(program, folder);
            if (now.State == ClaudeState.SignedOut) throw new SkipException("this Claude Code keeps its sign-in in another way");
            Check.Equal("Ready. Claude Code is signed in with your Claude Pro plan.", now.Message, "signed in");
            program.SignOut(folder);
            Check.Equal(ClaudeState.SignedOut, ClaudeCode.Check(program, folder).State, "signed out");
        }

        public static void AGroupEndsEverythingInIt()
        {
            Func<Process> wait = () => Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            var group = new ProcessGroup();
            using (Process inside = wait())
            using (Process outside = wait())
            {
                try
                {
                    group.Add(inside);
                    Check.That(group.Contains((uint)inside.Id) && !group.Contains((uint)outside.Id), "knows its own");
                    group.Dispose();
                    Check.That(inside.WaitForExit(3000), "ends at once");
                    Check.That(!outside.HasExited, "and nothing else does");
                    Check.That(!group.Contains((uint)outside.Id), "empty afterwards");
                }
                finally { if (!inside.HasExited) inside.Kill(); if (!outside.HasExited) outside.Kill(); }
            }
        }
    }

    /// <summary>Speaks to the app the way Claude Code does, through the real Glide.exe.</summary>
    [Suite]
    public static class ToolBridgeTests
    {
        private static Process Connect(string pipe)
        {
            return Process.Start(new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Glide.exe"), "--bridge " + pipe)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = new UTF8Encoding(false)
            });
        }

        private static void Send(Process p, params object[] message)
        {
            byte[] line = Encoding.UTF8.GetBytes(Json.Write(Json.Obj(message)) + "\n");
            p.StandardInput.BaseStream.Write(line, 0, line.Length);
            p.StandardInput.BaseStream.Flush();
        }

        private static IDictionary<string, object> Read(Process p)
        {
            var line = p.StandardOutput.ReadLineAsync();
            Check.That(line.Wait(10000) && line.Result != null, "an answer arrives");
            return Json.ReadObject(line.Result);
        }

        private static void Call(Process p, int id, string call)
        {
            Send(p, "jsonrpc", "2.0", "id", id, "method", "tools/call", "params", Json.Obj("name", "computer", "arguments", Json.Obj(), "_meta", Json.Obj("claudecode/toolUseId", call)));
        }

        public static void OffersTheToolAndHoldsCallsUntilTheyAreAnswered()
        {
            using (var bridge = new ToolBridge(id => true))
            {
                bridge.Start();
                using (Process p = Connect(bridge.Name))
                {
                    Send(p, "jsonrpc", "2.0", "id", 0, "method", "server/discover");
                    Check.Equal(-32601, Json.Int(Json.Child(Read(p), "error"), "code"), "unknown requests get an answer");
                    Send(p, "jsonrpc", "2.0", "id", 1, "method", "initialize", "params", Json.Obj("protocolVersion", "2025-06-18"));
                    Check.Equal("2025-06-18", Json.Str(Json.Child(Read(p), "result"), "protocolVersion"), "version");
                    Send(p, "jsonrpc", "2.0", "method", "notifications/initialized");
                    Send(p, "jsonrpc", "2.0", "id", "two", "method", "tools/list");
                    var list = Read(p);
                    Check.Equal("two", Json.Str(list, "id"), "text as ID");
                    Check.Equal("computer", Json.Str(Json.Objects(Json.Child(list, "result"), "tools").Single(), "name"), "one tool");

                    Call(p, 3, "a");
                    Send(p, "jsonrpc", "2.0", "id", 4, "method", "ping");
                    Check.Equal(4, Json.Int(Read(p), "id"), "a waiting call holds up nothing else");
                    bridge.Answer("b", Json.Obj("content", "second")); // Before the call itself has arrived.
                    string big = new string('x', 900000) + "\u00e9\ud83d\ude00";
                    bridge.Answer("a", Json.Obj("content", big));
                    var answer = Read(p);
                    Check.Equal(3, Json.Int(answer, "id"), "answer to the first call");
                    Check.That(big == Json.Str(Json.Child(answer, "result"), "content"), "a big answer arrives unchanged");
                    Call(p, 5, "b");
                    Check.Equal("second", Json.Str(Json.Child(Read(p), "result"), "content"), "answer to the second call");
                    bridge.Dispose();
                    Check.That(p.WaitForExit(3000), "the other end closes with the app");
                }
            }
        }

        public static void LetsNoOtherProgramIn()
        {
            uint asked = 0;
            using (var failed = new ManualResetEventSlim())
            using (var bridge = new ToolBridge(id => { asked = id; return false; }))
            {
                bridge.Failed = failed.Set;
                bridge.Start();
                using (Process p = Connect(bridge.Name))
                {
                    Check.That(p.WaitForExit(5000), "it is turned away");
                    Check.Equal((uint)p.Id, asked, "by its process ID");
                    Check.Equal("", p.StandardOutput.ReadToEnd(), "and learns nothing");
                }
                Check.That(failed.Wait(3000), "the app is told");
            }
        }

        public static void EndsWithoutItsApp()
        {
            using (Process p = Connect("glide-nobody-here"))
            {
                Check.That(p.WaitForExit(9000), "gives up");
                Check.Equal(1, p.ExitCode, "exit code");
            }
        }
    }
}
