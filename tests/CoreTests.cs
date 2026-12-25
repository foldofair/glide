using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Glide.Core;

namespace Glide.Tests
{
    [Suite]
    public static class ActionTests
    {
        private static ComputerAction Parse(string member, string json) { return ComputerAction.Parse(member, Json.ReadObject(json)); }

        public static void ReadsEveryMemberOnOffer()
        {
            Check.Equal(ActionKind.Screenshot, Parse("screenshot", "{}").Kind, "screenshot");
            Check.Equal(ActionKind.CursorPosition, Parse("cursor_position", "{}").Kind, "cursor");
            var click = Parse("left_click", "{\"coordinate\":[10,20],\"text\":\"ctrl+shift\"}");
            Check.Equal("10,20", click.At.Value.ToString(), "click point");
            Check.Equal("CTRL,SHIFT", string.Join(",", click.Keys), "held keys");
            Check.That(!Parse("left_click", "{}").At.HasValue, "a click without a position stays where the pointer is");
            Check.Equal(MouseButton.Right, Parse("right_click", "{\"coordinate\":[1,2]}").Button, "right button");
            Check.Equal(MouseButton.Middle, Parse("middle_click", "{\"coordinate\":[1,2]}").Button, "middle button");
            Check.Equal(ActionKind.DoubleClick, Parse("double_click", "{\"coordinate\":[1,2]}").Kind, "double");
            Check.Equal(ActionKind.TripleClick, Parse("triple_click", "{\"coordinate\":[1,2]}").Kind, "triple");
            Check.Equal(ActionKind.Move, Parse("mouse_move", "{\"coordinate\":[1,2]}").Kind, "move");
            var drag = Parse("left_click_drag", "{\"start_coordinate\":[1,2],\"coordinate\":[30,40]}");
            Check.Equal("1,2 to 30,40", drag.At + " to " + drag.To, "drag");
            Check.Equal(5, Parse("scroll", "{\"scroll_direction\":\"down\",\"scroll_amount\":5,\"coordinate\":[1,2]}").ScrollY, "down");
            Check.Equal(-5, Parse("scroll", "{\"scroll_direction\":\"up\",\"scroll_amount\":5}").ScrollY, "up");
            Check.Equal(3, Parse("scroll", "{\"scroll_direction\":\"right\",\"scroll_amount\":3}").ScrollX, "right");
            Check.Equal("h\u00e9llo\n", Parse("type", "{\"text\":\"h\\u00e9llo\\n\"}").Text, "text");
            var key = Parse("key", "{\"text\":\"ctrl+s\",\"repeat\":3}");
            Check.Equal("CTRL,S x3", string.Join(",", key.Keys) + " x" + key.Repeat, "chord");
            Check.Equal(1.5, Parse("wait", "{\"duration\":1.5}").Seconds, "wait");
            var zoom = Parse("zoom", "{\"region\":[1,2,30,40]}");
            Check.Equal("1,2 30,40", zoom.RegionTopLeft + " " + zoom.RegionBottomRight, "zoom");
            var watch = Parse("wait", "{\"duration\":45,\"until_change\":true,\"region\":[1,2,30,40]}");
            Check.That(watch.UntilChange && watch.HasRegion && watch.Seconds == Math.Min(45, ComputerAction.MaxWatchSeconds) && !Parse("wait", "{\"duration\":1}").UntilChange, "waiting for something to happen");
        }

        public static void RejectsWhatItCannotTrust()
        {
            foreach (string member in new[] { "left_mouse_down", "left_mouse_up", "hold_key", "launch_missiles", "", null })
                Check.Throws<ProtocolException>(() => Parse(member, "{}"), member);
            Check.Throws<ProtocolException>(() => Parse("left_click", "{\"coordinate\":[1]}"), "one number");
            Check.Throws<ProtocolException>(() => Parse("left_click", "{\"coordinate\":[1,\"2\"]}"), "text as number");
            Check.Throws<ProtocolException>(() => Parse("left_click", "{\"coordinate\":[1,2],\"text\":\"a\"}"), "held letter");
            Check.Throws<ProtocolException>(() => Parse("mouse_move", "{}"), "missing position");
            Check.Throws<ProtocolException>(() => Parse("scroll", "{\"scroll_direction\":\"sideways\",\"scroll_amount\":1}"), "direction");
            Check.Throws<ProtocolException>(() => Parse("type", "{\"text\":\"\"}"), "empty text");
            Check.Throws<ProtocolException>(() => Parse("type", "{\"text\":\"" + new string('a', ComputerAction.MaxTextLength + 1) + "\"}"), "long text");
            Check.Throws<ProtocolException>(() => Parse("key", "{\"text\":\"ctrl+nonsense\"}"), "unknown key");
            Check.Throws<ProtocolException>(() => Parse("key", "{\"text\":\"a\",\"repeat\":1000}"), "too many repeats");
            Check.Throws<ProtocolException>(() => Parse("zoom", "{\"region\":[30,40,1,2]}"), "backwards region");
        }

        public static void LimitsLongWaitsAndScrolls()
        {
            Check.Equal((double)ComputerAction.MaxWaitSeconds, Parse("wait", "{\"duration\":300}").Seconds, "wait");
            Check.Equal(ComputerAction.MaxScrollClicks, Parse("scroll", "{\"scroll_direction\":\"down\",\"scroll_amount\":9999}").ScrollY, "scroll");
        }

        public static void UnderstandsKeyNames()
        {
            foreach (var pair in new Dictionary<string, string> { { "Return", "ENTER" }, { "BackSpace", "BACKSPACE" }, { "Page_Down", "PAGEDOWN" }, { "Next", "PAGEDOWN" }, { "super", "WIN" }, { "Escape", "ESC" }, { "KP_Enter", "ENTER" }, { "period", "." }, { "minus", "-" }, { "F11", "F11" }, { "XF86AudioPlay", "PLAYPAUSE" }, { "playpause", "PLAYPAUSE" }, { "volume_up", "VOLUMEUP" } })
            {
                Check.That(KeyMap.IsKnown(pair.Key), pair.Key + " is known");
                Check.Equal(pair.Value, KeyMap.Normalize(pair.Key), pair.Key);
            }
            Check.Equal("ctrl|+", string.Join("|", KeyMap.SplitChord("ctrl++")), "a plus sign as the key");
            Check.That(!KeyMap.IsKnown("F25") && !KeyMap.IsKnown("banana"), "unknown names");
        }
    }

    [Suite]
    public static class CoordinateTests
    {
        public static void MapsA4KScreenExactly()
        {
            var m = new CoordinateMapper(new RectI(0, 0, 3840, 2160), 1920, 1080);
            Check.Equal("1,1", m.ToScreen(new PointI(0, 0)).ToString(), "first pixel");
            Check.Equal("3839,2159", m.ToScreen(new PointI(1919, 1079)).ToString(), "last pixel");
            Check.Equal("1921,1081", m.ToScreen(new PointI(960, 540)).ToString(), "middle");
        }

        public static void EveryPixelComesBackToItself()
        {
            foreach (var region in new[] { new RectI(0, 0, 3840, 2160), new RectI(-2560, -300, 2560, 1440), new RectI(37, 91, 1111, 777), new RectI(0, 0, 1080, 1920), new RectI(5, 5, 640, 480) })
            {
                int w, h;
                CoordinateMapper.FitWithin(region.Width, region.Height, 1920, out w, out h);
                var m = new CoordinateMapper(region, w, h);
                for (int x = 0; x < w; x += 7)
                {
                    var p = new PointI(x, (x * 13) % h);
                    var s = m.ToScreen(p);
                    Check.That(region.Contains(s), "inside " + region);
                    Check.Equal(p.ToString(), m.ToImage(s).ToString(), "round trip in " + region);
                }
            }
        }

        public static void RefusesPointsOutsideThePicture()
        {
            var m = new CoordinateMapper(new RectI(0, 0, 3840, 2160), 1920, 1080);
            foreach (var p in new[] { new PointI(-1, 5), new PointI(1920, 5), new PointI(5, 1080) }) Check.Throws<ProtocolException>(() => m.ToScreen(p), p.ToString());
        }

        public static void PicturesStayInsideClaudesLimits()
        {
            foreach (int w in new[] { 640, 1920, 2560, 3840, 5120, 7680 })
                foreach (int h in new[] { 480, 1080, 1440, 2160, 3840, 5120 })
                {
                    int iw, ih;
                    CoordinateMapper.FitWithin(w, h, 1920, out iw, out ih);
                    int tokens = (int)(Math.Ceiling(iw / 28.0) * Math.Ceiling(ih / 28.0));
                    Check.That(Math.Max(iw, ih) <= 2000 && tokens <= 4784, w + "x" + h + " gives " + iw + "x" + ih);
                    Check.That(iw <= w && ih <= h, "never enlarged");
                }
        }

        public static void ZoomCoversTheRightArea()
        {
            var m = new CoordinateMapper(new RectI(-100, 50, 3840, 2160), 1920, 1080);
            Check.Equal("100,250 400x200", m.ToScreenRect(new PointI(100, 100), new PointI(300, 200)).ToString(), "zoom area");
            Check.Equal("3738,2208 2x2", m.ToScreenRect(new PointI(1919, 1079), new PointI(5000, 5000)).ToString(), "clamped at the corner");
        }

        /// <summary>Claude pays for a picture by its size. A zoom has to stay readable all the same.</summary>
        public static void AZoomIsAsLargeAsItHelps()
        {
            Func<int, int, double, string> size = (w, h, shown) => { int zw, zh; ScreenCapture.ZoomSize(w, h, shown, 1920, out zw, out zh); return zw + "x" + zh; };
            Check.Equal("600x240", size(200, 80, 0.5), "small print is enlarged");
            Check.Equal("1496x980", size(2992, 1960, 0.5), "a large area is as sharp as in the picture Claude has, and no larger");
            Check.Equal("1920x1080", size(3840, 2160, 0.5), "the whole screen");
            Check.Equal("1920x1080", size(1920, 1080, 1), "on a smaller screen");
            foreach (int w in new[] { 100, 700, 1300, 1900, 2600 })
                foreach (int h in new[] { 40, 300, 700, 1500 })
                {
                    int zw, zh;
                    ScreenCapture.ZoomSize(w, h, 0.5, 1920, out zw, out zh);
                    Check.That(zw >= w / 2 && zh >= h / 2, w + "x" + h + " is never smaller than in the picture");
                    Check.That(zw * zh <= Math.Max(800 * 784, w * h / 4) + 2000, w + "x" + h + " costs no more than it has to: " + zw + "x" + zh);
                }
        }

        public static void ShowsOnlyWhatIsNew()
        {
            Func<string, string> parts = news =>
            {
                var list = news.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split(',').Select(int.Parse).ToArray()).Select(n => new RectI(n[0], n[1], n[2], n[3])).ToList();
                List<RectI> p = ScreenCapture.PartsOf(list, 1920, 1080);
                return p == null ? "whole" : string.Join("|", p.Select(r => r.ToString()));
            };
            Check.Equal("", parts(""), "nothing");
            Check.Equal("396,366 224x84", parts("500,400,16,16"), "a tick in a box, with what is around it");
            Check.Equal("0,0 224x84|1696,996 224x84", parts("0,0,16,16|1904,1064,16,16"), "in opposite corners, inside the screen");
            Check.Equal(1, parts("500,400,16,16|560,420,16,16").Split('|').Length, "close together");
            Check.Equal("whole", parts("0,64,1920,980"), "another page");
            Check.Equal("whole", parts(string.Join("|", Enumerable.Range(0, 41).Select(i => i * 40 + ",500,16,16"))), "bits and pieces everywhere");
            var random = new Random(3);
            for (int i = 0; i < 300; i++)
            {
                var news = Enumerable.Range(0, 1 + random.Next(12)).Select(k => { int w = 16 * (1 + random.Next(20)), h = 16 * (1 + random.Next(12)); return new RectI(random.Next(1920 - w), random.Next(1080 - h), w, h); }).ToList();
                List<RectI> p = ScreenCapture.PartsOf(news, 1920, 1080);
                if (p == null) continue;
                Check.That(p.Count <= 5 && p.All(r => r.Intersect(new RectI(0, 0, 1920, 1080)).Equals(r)), "a few, all on the screen");
                Check.That(news.All(n => p.Any(r => r.Intersect(n).Equals(n))), "nothing that is new is left out");
            }
        }
    }

    [Suite]
    public static class SecretTests
    {
        private const string FakeKey = "sk-ant-api03-TESTONLY_not-a-real-key_0123456789abcdef";

        private static string TempFile(string name)
        {
            return Path.Combine(Temp.Folder(), name);
        }

        public static void RedactsSecrets()
        {
            foreach (string s in new[] { "key " + FakeKey + " bad", "Bearer abc.def", "x-api-key: 12345", "password=hunter2", "mail dana@example.com", "AKIAABCDEFGHIJKLMNOP" })
            {
                string clean = Redactor.Clean(s);
                foreach (string secret in new[] { "TESTONLY", "abc.def", "12345", "hunter2", "dana@", "AKIAABCD" }) Check.Lacks(secret, clean, s);
            }
            Check.Equal("max_tokens: Field required", Redactor.Clean("max_tokens: Field required"), "ordinary text stays");
        }

        public static void LogsAreCleanEvenIfMisused()
        {
            string path = TempFile("glide.log");
            var log = new SafeLog(path);
            log.Event("test", "oops", "failed with " + FakeKey, "count", 3, "nothing", null);
            string text = File.ReadAllText(path);
            Check.Lacks("TESTONLY", text, "key in log");
            Check.Contains("\"count\":3", text, "number");
            Check.Lacks("nothing", text, "empty values are left out");
        }

        public static void SettingsSurviveARoundTripAndDamage()
        {
            string path = TempFile("settings.json");
            new Settings { AllowKeyboard = false, Effort = "high", Model = ClaudeOptions.Opus, LongEdge = 1280, MaxSteps = 20, RunAfterSpeech = false, ListenForStop = true, TalkWithCtrlSpace = true, StartWithWindow = true, Place = Settings.Right }.Save(path);
            var s = Settings.Load(path);
            Check.That(!s.AllowKeyboard && s.Effort == "high" && s.Model == ClaudeOptions.Opus && s.LongEdge == 1280 && s.MaxSteps == 20, "values");
            Check.That(!s.RunAfterSpeech && s.ListenForStop && s.TalkWithCtrlSpace, "voice");
            Check.That(s.StartWithWindow && !new Settings().StartWithWindow, "the window comes first only for whoever wants that");
            Check.Equal("right/bottom", s.Place + "/" + new Settings().Place, "where it is on the screen");
            foreach (ApprovalMode mode in Enum.GetValues(typeof(ApprovalMode)))
            {
                new Settings { Ask = mode }.Save(path);
                Check.Equal(mode, Settings.Load(path).Ask, "when to ask");
            }
            File.WriteAllText(path, "{\"approveEverything\":true}");
            Check.Equal(ApprovalMode.Everything, Settings.Load(path).Ask, "a careful choice in an older version stays careful");
            File.WriteAllText(path, "{\"ask\":\"unasked\"}");
            Check.Equal(ApprovalMode.Never, Settings.Load(path).Ask, "what an older version did without having been told to is no choice");
            File.WriteAllText(path, "{\"model\":\"some-other-model\",\"maxSteps\":99999,\"effort\":\"extreme\",\"ask\":\"sometimes\"}");
            s = Settings.Load(path);
            Check.That(s.Model == ClaudeOptions.Sonnet && s.MaxSteps == 200 && s.Effort == "medium" && s.Ask == ApprovalMode.Never, "bad values are corrected");
            File.WriteAllText(path, "not json");
            Check.Equal(ClaudeOptions.Sonnet, Settings.Load(path).Model, "damaged file means defaults");
        }
    }
}
