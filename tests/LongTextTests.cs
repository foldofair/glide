using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Glide.Core;

namespace Glide.Tests
{
    /// <summary>A clipboard that only writes down what happens.</summary>
    public sealed class FakeBoard : IPasteboard
    {
        public readonly List<string> Events = new List<string>();
        public bool Free = true, Taken = true;
        public bool Offer(string text) { Events.Add("offer " + text); return Free; }
        public bool IsTaken { get { return Taken && Asked++ > 0; } }
        /// <summary>The first look is the one before the paste.</summary>
        public int Asked;
        public void PutBack(int inMs) { Events.Add("back"); }
        public void WaitUntilBack() { Events.Add("wait"); }
    }

    /// <summary>Long texts go in at once, and Claude never has to write one twice.</summary>
    [Suite]
    public static class LongTextTests
    {
        private static readonly string Lines = string.Join("\n", Enumerable.Range(1, 40).Select(i => "Line number " + i));
        private const string Paste = "key 11 down|key 56 down|key 56 up|key 11 up", Enter = "|key 0D down|key 0D up", SoftEnter = "|key 10 down|key 0D down|key 0D up|key 10 up";

        private static ComputerAction Type(string text) { ComputerAction a = ComputerAction.Parse("type", Json.Obj("text", text)); a.Paste = true; return a; }
        private static void Run(InputExecutor e, ComputerAction a) { e.Execute(a, new PointI(), new PointI(), new RunControl(), () => { }); }

        public static void GoInAtOnce()
        {
            var r = new Recorder();
            var b = new FakeBoard();
            var e = new InputExecutor(r, () => true) { Pasteboard = b };
            Run(e, Type(Lines + "\n"));
            Check.Equal(Paste + Enter, r.NonMoves(), "one paste, then Enter for the break at the end");
            Check.Equal("offer " + Lines.Replace("\n", "\r\n") + "|back", string.Join("|", b.Events), "and the clipboard goes back");
            Run(e, ComputerAction.Parse("key", Json.Obj("text", "ctrl+v")));
            Check.Equal("wait", b.Events.Last(), "a paste of Claude's own finds what was copied before");
            r.AssertNothingHeld();
        }

        public static void AreTypedIfTheClipboardIsBusy()
        {
            var r = new Recorder();
            Run(new InputExecutor(r, () => true) { Pasteboard = new FakeBoard { Free = false } }, Type("a\nb\n"));
            Check.Equal("char a" + SoftEnter + "|char b" + Enter, r.NonMoves(), "a break in the middle does not send half a message");
        }

        public static void SaySoIfNobodyTakesThem()
        {
            var r = new Recorder();
            var e = new InputExecutor(r, () => true) { Pasteboard = new FakeBoard { Taken = false } };
            Check.Contains("Click the box first", Check.Throws<ProtocolException>(() => Run(e, Type("ab")), "nobody").Message, "what to do");
            Check.Equal(Paste, r.NonMoves(), "no Enter after it");
            r.Events.Clear();
            Run(e, Type("ab"));
            Check.Equal("char a|char b", r.NonMoves(), "typed the next time");
        }

        public static void AreNotWrittenTwice()
        {
            var d = new FakeDesk();
            var texts = new List<string>();
            int tries = 0;
            d.OnExecute = a => { if (a.Kind != ActionKind.Type) return; if (++tries == 1) throw new ProtocolException("The app did not take the text."); texts.Add(a.Text + "/" + a.Paste); };
            string long_ = "type " + Json.Write(Json.Obj("text", Lines)), name = null;
            var m = new ScriptedModel().Act(long_, "key {\"text\":\"Return\"}");
            var again = new List<string>();
            var model = new Follow(m, answers =>
            {
                Match found = Regex.Match(answers, "kept \u201C(t\\d+)\u201D");
                if (found.Success) { name = found.Groups[1].Value; again.Add(name); }
                return name;
            });
            d.Run(model);
            Check.Equal(Lines + "/True", texts.Single(), "the whole text, though Claude only named it");
            Check.Contains("error:Error: The app did not take the text. The app has kept the text.", m.Seen[1][0], "it is told so");
            Check.Contains("OK (text kept as \u201C" + name + "\u201D)", m.Seen[2][0], "and may name it once more");
            Check.Contains("error:Error: No text is kept as \u201Ct0\u201D", m.Seen[3][0], "an unknown name");
        }

        /// <summary>Answers with the name of the kept text, then with a name that does not exist, then ends.</summary>
        private sealed class Follow : IAssistantModel
        {
            private readonly ScriptedModel _m;
            private readonly Func<string, string> _name;
            private int _n;
            public Follow(ScriptedModel m, Func<string, string> name) { _m = m; _name = name; }
            public Action<ToolCall> Ahead { get { return _m.Ahead; } set { _m.Ahead = value; } }
            public void Abandon() { _m.Abandon(); }
            public System.Threading.Tasks.Task<ModelTurn> NextAsync(IList<ToolResult> answers, string userText, EncodedImage screen, CancellationToken stop)
            {
                _n++;
                if (_n == 2) _m.Act("type {\"kept\":\"" + _name(answers[0].Text) + "\"}");
                if (_n == 3) _m.Act("type {\"kept\":\"t0\"}");
                if (_n == 4) _m.Say("Done.");
                return _m.NextAsync(answers, userText, screen, stop);
            }
        }

        public static void NeedNoTextBoxThatWindowsKnowsOf()
        {
            var page = new TargetInfo { Window = new IntPtr(5), ProcessId = 50, ProcessName = "msedge", ControlType = "Document", ElementName = "Untitled document", Resolved = true };
            var click = ComputerAction.Parse("left_click", Json.ReadObject("{\"coordinate\":[1,1]}"));
            var p = new SafetyPolicy(new PolicyOptions { Mode = ApprovalMode.Never });
            Check.Equal(Verdict.Allow, p.Evaluate(Type(Lines), page).Verdict, "a long text is pasted, so its letters cannot be shortcuts");
            Check.Equal(Verdict.LookAgain, p.Evaluate(Type("hello"), page).Verdict, "a short one is asked about once");
            Check.Equal(Verdict.Allow, p.Evaluate(Type("hello"), page).Verdict, "and goes the second time");
            p.NoteExecuted(Type("hello"), page);
            p.NoteExecuted(click, page);
            Check.Equal(Verdict.Allow, p.Evaluate(Type("again"), page).Verdict, "after a click there is no second question");
            foreach (string app in new[] { "excel", "mstsc", "windowsterminal" })
                Check.That(!SafetyPolicy.IsPasted(Type(Lines), new TargetInfo { Window = new IntPtr(5), ProcessName = app, ControlType = "Edit", Resolved = true, IsEditable = true }), "typed as before: " + app);
        }

        // ----- the real clipboard code, on a clipboard that belongs to this test alone -----

        /// <summary>Windows keeps one clipboard for each window station. In a new one, nobody else's is touched.</summary>
        public static void TheClipboardComesBackAsItWas()
        {
            var p = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--clipboard") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (Process c = Process.Start(p))
            {
                string said = c.StandardOutput.ReadToEnd().Trim();
                c.WaitForExit();
                Check.Equal("fine", said, "in a clipboard of its own");
            }
        }

        internal static string OnAClipboardOfItsOwn()
        {
            IntPtr station = CreateWindowStation(null, 0, 0x37F, IntPtr.Zero);
            if (station == IntPtr.Zero || !SetProcessWindowStation(station)) return "no window station";
            IntPtr desk = CreateDesktop("test", null, IntPtr.Zero, 0, 0x1FF, IntPtr.Zero);
            if (desk == IntPtr.Zero) return "no desktop";
            string result = "no end";
            var t = new Thread(() => { try { SetThreadDesktop(desk); result = Try(); } catch (Exception e) { result = e.ToString(); } });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(20000);
            return result;
        }

        private static string Try()
        {
            uint own = RegisterClipboardFormat("Glide test");
            string file = "C:\\a\u00e9.txt";
            Write(new[] { new KeyValuePair<uint, byte[]>(13, Encoding.Unicode.GetBytes("before\0")), new KeyValuePair<uint, byte[]>(own, Encoding.Unicode.GetBytes(file)) });
            var board = new Pasteboard();
            if (!board.Offer("one\r\ntwo \u20AC")) return "not offered";
            if (board.IsTaken) return "taken by nobody";
            if (RegisteredText("CanIncludeInClipboardHistory") == null) return "goes into the history";
            string got = Read(13);
            if (got != "one\r\ntwo \u20AC") return "pasted <" + got + ">";
            if (!board.IsTaken) return "does not notice that it was taken";
            board.PutBack(50);
            board.WaitUntilBack();
            if (Read(13) != "before" || Read(own) != file) return "came back as <" + Read(13) + "> and <" + Read(own) + ">";

            // Whatever is copied in the meantime is newer, so it stays.
            if (!board.Offer("three")) return "not offered again";
            Write(new[] { new KeyValuePair<uint, byte[]>(13, Encoding.Unicode.GetBytes("copied since\0")) });
            board.PutBack(0);
            board.WaitUntilBack();
            if (Read(13) != "copied since") return "overwrites what was copied since";

            // An empty clipboard is empty again.
            OpenClipboard(IntPtr.Zero); EmptyClipboard(); CloseClipboard();
            if (!board.Offer("four")) return "not offered on an empty clipboard";
            board.PutBack(0);
            board.WaitUntilBack();
            if (Read(13) != null) return "leaves something behind";

            // Files that live inside another app could not be put back, so they are left alone.
            Write(new[] { new KeyValuePair<uint, byte[]>(RegisterClipboardFormat("FileContents"), new byte[4]) });
            if (board.Offer("five")) return "takes what it cannot put back";
            // And so is a clipboard that somebody keeps open.
            OpenClipboard(IntPtr.Zero);
            var held = new ManualResetEvent(false);
            bool offered = true;
            var other = new Thread(() => { offered = new Pasteboard().Offer("six"); held.Set(); });
            other.Start();
            held.WaitOne(5000);
            CloseClipboard();
            return offered ? "takes it from somebody who is using it" : "fine";
        }

        private static string RegisteredText(string name) { return Read(RegisterClipboardFormat(name)); }

        private static void Write(IEnumerable<KeyValuePair<uint, byte[]>> parts)
        {
            Open();
            EmptyClipboard();
            foreach (var part in parts)
            {
                IntPtr h = GlobalAlloc(2, new UIntPtr((uint)part.Value.Length)), p = GlobalLock(h);
                Marshal.Copy(part.Value, 0, p, part.Value.Length);
                GlobalUnlock(h);
                SetClipboardData(part.Key, h);
            }
            CloseClipboard();
        }

        private static string Read(uint format)
        {
            Open();
            try
            {
                IntPtr h = GetClipboardData(format);
                if (h == IntPtr.Zero) return null;
                var bytes = new byte[(int)GlobalSize(h).ToUInt64()];
                Marshal.Copy(GlobalLock(h), bytes, 0, bytes.Length);
                GlobalUnlock(h);
                return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
            }
            finally { CloseClipboard(); }
        }

        private static void Open() { for (int i = 0; !OpenClipboard(IntPtr.Zero) && i < 100; i++) Thread.Sleep(10); }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowStation(string name, uint flags, uint access, IntPtr security);
        [DllImport("user32.dll")] private static extern bool SetProcessWindowStation(IntPtr station);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDesktop(string name, string device, IntPtr mode, uint flags, uint access, IntPtr security);
        [DllImport("user32.dll")] private static extern bool SetThreadDesktop(IntPtr desktop);
        [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr window);
        [DllImport("user32.dll")] private static extern bool CloseClipboard();
        [DllImport("user32.dll")] private static extern bool EmptyClipboard();
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
        [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr h);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr h);
        [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr h);
    }
}