using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glide.App;
using Glide.Core;
using Drawing = Glide.Core.Drawing;

namespace Glide.Tests
{
    /// <summary>Remembers what is on the screen. A text is 10 pixels wide per letter and 40 high.</summary>
    public sealed class FakeView : IBoardView
    {
        public readonly List<string> Seen = new List<string>();
        public RectI Measure(Drawing d)
        {
            if (d.Kind != ActionKind.Write) return d.Kind == ActionKind.Arrow ? new RectI(d.At.Value.X, d.At.Value.Y, 50, 50) : d.Around.Width > 0 ? d.Around : new RectI(0, 0, 10, 10);
            PointI at = d.At ?? new PointI(1000, 1000);
            return new RectI(at.X, at.Y, d.Text.Length * 10, 40);
        }
        public void Show(Drawing d) { Seen.Add("+" + d.Id); }
        public void Remove(Drawing d) { Seen.Add("-" + d.Id); }
    }

    [Suite]
    public static class BoardTests
    {
        // Two physical pixels for every pixel of the picture.
        private static readonly CoordinateMapper Map = new CoordinateMapper(new RectI(0, 0, 3840, 2160), 1920, 1080);

        private static string Do(Board b, string member, string json) { return b.Apply(ComputerAction.Parse(member, Json.ReadObject(json)), Map); }

        public static void EverythingHasANameAndCanBeChanged()
        {
            var view = new FakeView();
            var b = new Board(view);
            Check.Equal("OK, id answer, covers [100, 50, 125, 70]", Do(b, "write", "{\"text\":\"Hello\",\"coordinate\":[100,50],\"id\":\"answer\",\"color\":\"red\"}"), "written");
            Check.Contains("OK, id answer", Do(b, "write", "{\"id\":\"answer\",\"size\":60}"), "bigger");
            Drawing d = b.Items.Single();
            Check.Equal("Hello", d.Text, "the text stays");
            Check.Equal(120.0, d.Size.Value, "letters in physical pixels");
            Check.Equal(0xF0444A, d.Colour.Value, "the colour stays");
            Check.Equal("201,101", d.At.Value.X + "," + d.At.Value.Y, "the place stays");
            Do(b, "write", "{\"id\":\"ANSWER\",\"background\":\"none\"}");
            Check.That(b.Items.Single().Bare, "without paint");
            Do(b, "write", "{\"id\":\"answer\",\"background\":\"black\"}");
            Check.That(!b.Items.Single().Bare, "with paint again");
            Check.Equal("OK, id d1", Do(b, "circle", "{\"region\":[10,10,60,30]}"), "a name of its own");
            Check.That(b.PointsAtSomething, "a circle points at something");
            Check.Equal("OK", Do(b, "erase", "{\"id\":\"d1\"}"), "one goes");
            Check.That(!b.PointsAtSomething && !b.IsEmpty, "the other stays");
            Check.Equal("OK", Do(b, "erase", "{}"), "everything goes");
            Check.That(b.IsEmpty, "empty");
            Check.Equal("+answer,+answer,+answer,+answer,+d1,-d1,-answer", string.Join(",", view.Seen), "what the screen saw");
        }

        public static void SaysWhatIsMissing()
        {
            var b = new Board(new FakeView());
            Check.Contains("not on the screen", Check.Throws<ProtocolException>(() => Do(b, "write", "{\"id\":\"answer\",\"size\":60}"), "bigger, but gone").Message, "says so");
            Check.Contains("region", Check.Throws<ProtocolException>(() => Do(b, "circle", "{}"), "circle").Message, "says so");
            Check.Contains("start_coordinate", Check.Throws<ProtocolException>(() => Do(b, "arrow", "{\"coordinate\":[5,5]}"), "arrow").Message, "says so");
            Check.Contains("path", Check.Throws<ProtocolException>(() => Do(b, "draw", "{}"), "draw").Message, "says so");
            Check.Contains("SVG", Check.Throws<ProtocolException>(() => Do(b, "draw", "{\"path\":\"M 1 1 Q hello\"}"), "bad path").Message, "says so");
            Check.Contains("not a colour", Check.Throws<ProtocolException>(() => Do(b, "write", "{\"text\":\"a\",\"color\":\"file:///c:/x\"}"), "bad colour").Message, "says so");
            Check.Throws<ProtocolException>(() => Do(b, "write", "{\"text\":\"a\",\"size\":0}"), "no size");
            Check.Throws<ProtocolException>(() => Do(b, "write", "{\"text\":\"" + new string('a', 601) + "\"}"), "too long");
            Check.Contains("not on the screen", Do(b, "erase", "{\"id\":\"x\"}"), "erasing nothing is no mistake");
            Check.That(b.IsEmpty, "nothing appeared");
            for (int i = 0; i < Board.Most; i++) Do(b, "circle", "{\"region\":[1,1,5,5]}");
            Check.Throws<ProtocolException>(() => Do(b, "circle", "{\"region\":[1,1,5,5]}"), "full");
            b.Clear();
            Check.That(b.IsEmpty, "cleared");
        }

        public static void TextsDoNotCoverEachOther()
        {
            var b = new Board(new FakeView());
            Do(b, "write", "{\"text\":\"First remark\",\"coordinate\":[100,100]}");
            Check.Equal("OK, id d2, covers [100, 126, 165, 146]", Do(b, "write", "{\"text\":\"Second remark\",\"coordinate\":[100,105]}"), "moves to the nearest free place");
            Do(b, "write", "{\"text\":\"Third remark\",\"coordinate\":[100,110]}");
            RectI[] all = b.Items.Select(d => d.Box).ToArray();
            for (int i = 0; i < 3; i++) for (int j = i + 1; j < 3; j++) Check.Equal(0, all[i].Intersect(all[j]).Width, i + " and " + j);
        }

        public static void TextCanAlwaysBeRead()
        {
            int letters, ground;
            foreach (string name in "red,orange,yellow,green,blue,purple,pink,black,white,gray,brown,teal,navy,#123456,#fed,lime".Split(','))
            {
                Colours.ForText(new Drawing { Colour = Colours.Read(name) }, out letters, out ground);
                Check.Equal(Colours.Read(name), letters, name + " is what was asked for");
                Check.That(Colours.Contrast(letters, ground) >= 4.4, name + " letters have " + Colours.Contrast(letters, ground).ToString("0.0"));
                Colours.ForText(new Drawing { Ground = Colours.Read(name) }, out letters, out ground);
                Check.Equal(Colours.Read(name), ground, name + " behind it");
                Check.That(Colours.Contrast(letters, ground) >= 3.5, "letters on " + name + " have " + Colours.Contrast(letters, ground).ToString("0.0"));
            }
            Colours.ForText(new Drawing(), out letters, out ground);
            Check.Equal(Colours.Ink + "," + Colours.Bluebell, letters + "," + ground, "Glide's own look");
        }

        public static void DrawingNeedsNoQuestionAndNoMouse()
        {
            var d = new FakeDesk();
            var m = new ScriptedModel().Act("circle {\"region\":[10,10,60,30],\"id\":\"it\"}", "write {\"text\":\"Here\",\"coordinate\":[70,10]}").Say("There it is.");
            var r = d.Run(m, null, new PolicyOptions { Mode = ApprovalMode.Everything });
            Check.Equal(AgentState.Finished, r.State, "ends well: " + r.Message);
            Check.Equal("circle it,write ", string.Join(",", d.Drawn), "both drawn");
            Check.Equal(0, d.Asked.Count, "no question");
            Check.Equal(0, d.Done.Count, "nothing touched");
        }

        public static void ASpokenClearIsKnown()
        {
            Check.Equal(SpokenCommand.Clear, SpokenCommands.In("Clear it."), "clear it");
            Check.Equal(SpokenCommand.Clear, SpokenCommands.In("Glide, get rid of that please."), "get rid of that");
            Check.Equal(SpokenCommand.None, SpokenCommands.In("Clear my calendar for Friday."), "an instruction");
        }

        public static void ScrollingIsNoticed()
        {
            var rules = new TakeoverRules();
            int n = 0;
            rules.Scrolled = () => n++;
            rules.Handle(new InputEvent { IsWheel = true });
            rules.Handle(new InputEvent { IsWheel = true, Ours = true });
            rules.Handle(new InputEvent { IsKey = true, IsKeyDown = true, Key = 0x22 });
            rules.Handle(new InputEvent { IsKey = true, IsKeyDown = true, Key = 0x41 });
            rules.Handle(new InputEvent { IsMove = true });
            Check.Equal(3, n, "wheel by hand, wheel by Claude, page down");
        }
    }

    /// <summary>Paints the writing as it appears on the screen and saves pictures to bin\ui for review.</summary>
    [Suite]
    public static class WritingPictures
    {
        private static readonly RectI Screen = new RectI(0, 0, 1920, 1080);
        private static readonly CoordinateMapper Map = new CoordinateMapper(Screen, 960, 540);

        /// <summary>A stand-in for a page: lines of text, a heading and a picture.</summary>
        private static void Page(DrawingContext dc, Color back, Color ink, bool photo)
        {
            dc.DrawRectangle(new SolidColorBrush(back), null, new Rect(0, 0, Screen.Width, Screen.Height));
            if (photo)
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(236, 214, 178), Color.FromRgb(61, 92, 78), 60), null, new Rect(0, 0, Screen.Width, Screen.Height));
                var r = new Random(4);
                for (int i = 0; i < 260; i++) dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(120, (byte)r.Next(256), (byte)r.Next(256), (byte)r.Next(200))), null, new Point(r.Next(1920), r.Next(1080)), r.Next(8, 90), r.Next(8, 60));
                return;
            }
            var brush = new SolidColorBrush(ink);
            Action<string, double, double, double> text = (s, x, y, size) => dc.DrawText(new FormattedText(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush, 1), new Point(x, y));
            text("Quarterly report", 260, 120, 54);
            for (int i = 0; i < 17; i++) text("Sales in the third quarter grew in every region, while costs stayed close to the plan for the year.", 260, 220 + i * 44, 25);
        }

        private static void Save(string name, Action<DrawingContext> ground, double seconds, params string[] actions)
        {
            var writing = new ScreenWriting(() => IntPtr.Zero);
            var items = new List<Drawing>();
            var board = new Board(new Recorder(writing, items));
            foreach (string a in actions) { int i = a.IndexOf(' '); board.Apply(ComputerAction.Parse(a.Substring(0, i), Json.ReadObject(a.Substring(i + 1))), Map); }
            var canvas = new Canvas { Width = Screen.Width, Height = Screen.Height };
            var clock = Stopwatch.StartNew();
            foreach (Drawing d in items)
            {
                Paper p = ScreenWriting.Make(d, Screen);
                p.At(seconds);
                Canvas.SetLeft(p, p.Place.X);
                Canvas.SetTop(p, p.Place.Y);
                canvas.Children.Add(p);
            }
            canvas.Measure(new Size(Screen.Width, Screen.Height));
            canvas.Arrange(new Rect(0, 0, Screen.Width, Screen.Height));
            canvas.UpdateLayout();
            var back = new DrawingVisual();
            using (DrawingContext dc = back.RenderOpen()) ground(dc);
            var picture = new RenderTargetBitmap(Screen.Width, Screen.Height, 96, 96, PixelFormats.Pbgra32);
            picture.Render(back);
            picture.Render(canvas);
            Console.WriteLine("      " + name + ": " + items.Count + " things in " + clock.ElapsedMilliseconds + " ms");
            string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ui");
            Directory.CreateDirectory(folder);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(picture));
            using (var f = File.Create(Path.Combine(folder, name + ".png"))) png.Save(f);
        }

        /// <summary>Measures like the real thing, but only keeps a list.</summary>
        private sealed class Recorder : IBoardView
        {
            private readonly ScreenWriting _real;
            private readonly List<Drawing> _items;
            public Recorder(ScreenWriting real, List<Drawing> items) { _real = real; _items = items; }
            public RectI Measure(Drawing d) { return _real.Measure(d); }
            public void Show(Drawing d) { _items.RemoveAll(o => o.Id == d.Id); _items.Add(d); }
            public void Remove(Drawing d) { _items.Remove(d); }
        }

        private static readonly string[] Notes =
        {
            "write {\"id\":\"1\",\"text\":\"1  Say by how much. A number is easier to remember.\",\"coordinate\":[690,60],\"max_width\":170}",
            "arrow {\"start_coordinate\":[690,82],\"coordinate\":[400,112]}",
            "circle {\"region\":[130,108,392,126]}",
            "write {\"id\":\"2\",\"text\":\"2  Which plan? Add a link.\",\"coordinate\":[690,170],\"max_width\":170}",
            "underline {\"region\":[404,196,630,212]}",
            "draw {\"path\":\"M 760 300 q -6 -26 8 -40 q 12 -4 10 14 l -4 20 h 28 q 14 2 10 14 l -10 34 q -4 8 -14 8 h -30 l -14 -8 v -34 z M 740 306 h 14 v 46 h -14 z\"}",
            "write {\"text\":\"Good heading\",\"coordinate\":[130,28]}",
            "underline {\"region\":[130,62,330,92],\"color\":\"red\"}"
        };

        public static void OnALightPage() { Save("writing-light", dc => Page(dc, Colors.White, Color.FromRgb(40, 44, 52), false), 100, Notes); }
        public static void OnADarkPage() { Save("writing-dark", dc => Page(dc, Color.FromRgb(24, 26, 31), Color.FromRgb(214, 218, 226), false), 100, Notes); }

        public static void OnAPhoto()
        {
            Save("writing-photo", dc => Page(dc, Colors.White, Colors.Black, true), 100,
                "write {\"text\":\"42\",\"size\":110,\"color\":\"red\",\"coordinate\":[60,40]}",
                "write {\"text\":\"Running late,\\nback at 3\",\"size\":54,\"coordinate\":[330,50]}",
                "write {\"text\":\"Letters only\",\"size\":40,\"background\":\"none\",\"coordinate\":[60,260]}",
                "write {\"text\":\"and in black\",\"size\":24,\"color\":\"black\",\"background\":\"none\",\"coordinate\":[60,330]}",
                "write {\"text\":\"\u20B9 1,299\",\"coordinate\":[420,270]}", "write {\"text\":\"\u20B9 1,149\",\"coordinate\":[560,270]}", "circle {\"region\":[560,270,612,292]}",
                "write {\"text\":\"On red\",\"size\":30,\"background\":\"red\",\"coordinate\":[420,340]}", "write {\"text\":\"On yellow\",\"size\":30,\"background\":\"yellow\",\"coordinate\":[560,340]}",
                "arrow {\"start_coordinate\":[700,470],\"coordinate\":[850,400],\"color\":\"white\",\"size\":5}", "draw {\"path\":\"M 100 440 C 150 380 200 500 250 440 S 350 380 400 440\",\"size\":8,\"color\":\"yellow\"}");
        }

        public static void WhileItComesIn()
        {
            foreach (double t in new[] { 0.05, 0.12, 0.2 }) Save("writing-at-" + (int)(t * 1000), dc => Page(dc, Colors.White, Color.FromRgb(40, 44, 52), false), t, Notes);
        }
    }
}
