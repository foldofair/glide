using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Glide.Core;

namespace Glide.App
{
    /// <summary>What became of one instruction. Kept while Glide is open, and never written to the disk.</summary>
    public sealed class TaskRecord
    {
        public string Words = "";
        public bool Spoken, Running;
        public DateTime Began = DateTime.Now;
        /// <summary>The app in which it happened, and its window.</summary>
        public string App = "";
        public IntPtr Window;
        public AgentState State = AgentState.Looking;
        public string Answer = "";
        public int Actions, Pictures;
        public TimeSpan Took;
        /// <summary>The steps, one line each.</summary>
        public readonly List<string> Did = new List<string>();
        /// <summary>The apps it went through, each once, in the order in which they came.</summary>
        public readonly List<string> Through = new List<string>();
        public string Time { get { return Began.ToString("t", CultureInfo.CurrentCulture); } }

        /// <summary>What it took, and what left the PC for it.</summary>
        public string Facts()
        {
            string how = Actions == 0 ? (State == AgentState.Finished ? "Answered" : State == AgentState.Stopped ? "Stopped" : "Ended") + (Took.TotalSeconds < 1 ? "" : (State == AgentState.Finished ? " in " : " after ") + Long(Took))
                : State == AgentState.Finished ? Count(Actions, "step") + " in " + Long(Took) : (State == AgentState.Stopped ? "Stopped after " : "Ended after ") + Count(Actions, "step");
            string sent = Pictures == 0 ? "" : " " + Count(Pictures, "picture") + " went to Claude" + (Spoken ? ", your voice stayed here." : ".");
            return how + "." + sent;
        }

        private static string Count(int n, string what) { return n.ToString(CultureInfo.CurrentCulture) + " " + what + (n == 1 ? "" : "s"); }

        private static string Long(TimeSpan t)
        {
            int s = Math.Max(1, (int)Math.Round(t.TotalSeconds));
            return s < 90 ? Count(s, "second") : Count(s / 60, "minute") + (s % 60 == 0 ? "" : " " + Count(s % 60, "second"));
        }
    }

    /// <summary>
    /// The tasks of this conversation as a set of places: each lies in the app where it happened. The one that is being
    /// read is large, the others give way. The paint of the window lies between them.
    /// </summary>
    public sealed class Places
    {
        private sealed class Place
        {
            public string App;
            /// <summary>The newest one first.</summary>
            public readonly List<TaskRecord> Tasks = new List<TaskRecord>();
            public TaskRecord Shown;
            public bool Steps, Large;
            public Sheet Sheet;
            public Border Box;
            public double Wants;
            public StackPanel Did;
        }

        private const double Gap = 10, SmallHeight = 112, Wide = 860;
        /// <summary>From the edge of a sheet to what is written on it.</summary>
        internal const double Inset = 20;
        internal static readonly FontFamily Display = new FontFamily("Segoe UI Variable Display, Segoe UI");
        private readonly Ground _ground;
        private readonly List<Place> _all = new List<Place>();
        private Place _large, _now;

        /// <summary>The user wants the same once more, or to see the app where it happened, or to end what is running.</summary>
        public Action<TaskRecord> Again, Go;
        public Action Stop;

        public Places(Ground ground) { _ground = ground; }

        public bool IsEmpty { get { return _all.Count == 0; } }
        /// <summary>The task that is running, or the last one that was.</summary>
        public TaskRecord Latest { get; private set; }

        // ----- what happens -----

        public void Begin(TaskRecord r)
        {
            r.Running = true;
            Latest = r;
            _now = new Place { App = "", Shown = r };
            _now.Tasks.Add(r);
            Put(_now);
            Choose(_now);
        }

        /// <summary>One more line for the task that is running.</summary>
        /// <param name="app">Where that is, or "".</param>
        public void Did(string line, string app = "")
        {
            if (Latest == null) return;
            Latest.Did.Add(line);
            if (app.Length > 0 && !Latest.Through.Contains(app)) Latest.Through.Add(app);
            if (_now != null && _now.Did != null) { _now.Did.Children.Add(Step(line)); Now(_now); Measure(_now); var box = (ScrollViewer)_now.Box.Child; box.ScrollToEnd(); }
        }

        public void End()
        {
            if (_now == null) return;
            Place now = _now, before = _all.FirstOrDefault(p => p != now && p.App == Latest.App);
            _now = null;
            Latest.Running = false;
            now.App = Latest.App;
            if (before != null)
            {
                // The new one takes the older ones of the same app in.
                now.Tasks.AddRange(before.Tasks);
                Drop(before);
            }
            now.Steps = false;
            Fill(now);
        }

        public void Clear()
        {
            foreach (Place p in _all.ToList()) Drop(p);
            _large = _now = null;
            Latest = null;
            _ground.InvalidateMeasure();
        }

        private void Put(Place p)
        {
            p.Box = new Border { Background = Brushes.Transparent };
            p.Sheet = new Sheet(p.Box) { Coat = 1 };
            _all.Insert(0, p);
            _ground.Add(p.Sheet);
        }

        private void Drop(Place p) { _all.Remove(p); _ground.Remove(p.Sheet); }

        private void Choose(Place p)
        {
            Place old = _large;
            _large = p;
            if (old != null && old != p && _all.Contains(old)) { old.Steps = false; old.Shown = old.Tasks[0]; Fill(old); }
            Fill(p);
        }

        // ----- where they lie -----

        /// <summary>Gives every place its room inside this area. What does not fit any more is closed over.</summary>
        public void Arrange(Rect area)
        {
            if (_large == null || area.Width <= 0) return;
            List<Sheet> rest = _all.Where(p => p != _large).Select(p => p.Sheet).ToList();
            Lay(area, _large.Sheet, w => { if (w != _large.Sheet.To.Width || _large.Wants == 0) { _large.Sheet.To = new Rect(area.X, area.Y, w, 1); Measure(_large, false); } return Math.Max(_large.Wants, 180); }, rest, SmallHeight, !_large.Steps);
        }

        /// <summary>One large sheet, and small ones below it or, in a wide window, next to it.</summary>
        /// <param name="wants">The height that the large one needs at this width.</param>
        /// <param name="keepRow">One row of the small ones stays, even if the large one could use the room.</param>
        internal static void Lay(Rect area, Sheet large, Func<double, double> wants, IList<Sheet> small, double smallHeight, bool keepRow)
        {
            bool wide = area.Width >= Wide;
            double width = wide && small.Count > 0 ? Math.Round((area.Width - Gap) * .64) : area.Width;
            double side = wide || small.Count == 0 || !keepRow ? 0 : smallHeight + Gap, wanted = wants(width);
            // In a very small window the latest result matters more than the older ones.
            if (wanted > area.Height - side && area.Height - side < 260) side = 0;
            double height = Math.Min(wanted, area.Height - side);
            if (height < 150) height = area.Height;
            large.To = new Rect(area.X, area.Y, width, height);
            large.Coat = 0;

            double x0 = wide ? area.X + width + Gap : area.X, y0 = wide ? area.Y : area.Y + height + Gap, room = area.Bottom - y0;
            int columns = wide ? 1 : 2, rows = Math.Max(0, (int)((room + Gap) / (smallHeight + Gap)));
            double cell = wide ? area.Right - x0 : (area.Width - Gap) / 2;
            for (int i = 0; i < small.Count; i++)
            {
                bool fits = i < rows * columns;
                // A single one in the last row does not have to share it.
                bool alone = !wide && i == small.Count - 1 && i % 2 == 0;
                small[i].To = fits ? new Rect(x0 + i % columns * (cell + Gap), y0 + i / columns * (smallHeight + Gap), alone ? area.Width : cell, alone ? smallHeight - 20 : smallHeight) : new Rect(); // Its words fit on one line.
            }
        }
        public void Hide() { foreach (Place p in _all) p.Sheet.To = new Rect(); }

        private void Measure(Place p, bool tell = true)
        {
            var scroll = p.Box.Child as ScrollViewer;
            double width = p.Sheet.To.Width;
            if (scroll == null || width <= 0) { p.Wants = 0; if (tell) _ground.InvalidateMeasure(); return; }
            var content = (FrameworkElement)scroll.Content;
            content.Measure(new Size(width - 4, double.PositiveInfinity));
            p.Wants = Math.Ceiling(content.DesiredSize.Height) + 2 * ScrollRoom + 1;
            if (tell) _ground.InvalidateMeasure();
        }

        // ----- what is written on them -----

        private void Fill(Place p, bool fresh = true)
        {
            p.Large = p == _large;
            p.Did = null;
            p.Box.Child = p.Large ? Large(p) : Small(p);
            p.Wants = 0;
            if (fresh) p.Sheet.Fresh();
            _ground.InvalidateMeasure();
        }

        private static TextBlock Line(string text, double size, double line, string brush, bool strong = false)
        {
            var t = new TextBlock { Text = text, FontSize = size, LineHeight = line, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextWrapping = TextWrapping.Wrap };
            if (strong) t.FontWeight = FontWeights.SemiBold;
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }

        private static TextBlock Clock(TaskRecord r, string more = "")
        {
            TextBlock t = Line(r.Time + more, 12, 16, "Quiet");
            Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
            return t;
        }

        private static TextBlock Step(string text) { TextBlock t = Line(text, 14, 20, "Quiet"); t.Margin = new Thickness(0, 3, 0, 3); return t; }

        private static UIElement Icon(ImageSource icon) { return new Image { Source = icon, Width = 18, Height = 18, Margin = new Thickness(0, -1, 8, -1), VerticalAlignment = VerticalAlignment.Center }; }

        /// <summary>A small sheet that can be pressed as a whole.</summary>
        /// <param name="last">Stands at the bottom, or null.</param>
        internal static Button Card(Ground ground, Sheet sheet, ImageSource icon, string app, TextBlock text, TextBlock last, Action click)
        {
            var all = new Grid { Margin = new Thickness(Inset, 14, Inset - 4, 14) };
            all.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            all.RowDefinitions.Add(new RowDefinition());
            all.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var head = new DockPanel();
            if (icon != null) { UIElement i = Icon(icon); DockPanel.SetDock(i, Dock.Left); head.Children.Add(i); }
            TextBlock name = Line(app, 12, 16, "Quiet", true);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = text.TextTrimming = TextTrimming.CharacterEllipsis;
            head.Children.Add(name);
            text.MaxHeight = 40;
            text.VerticalAlignment = VerticalAlignment.Top;
            text.Margin = new Thickness(0, 4, 0, 0);
            Grid.SetRow(text, 1);
            all.Children.Add(head); all.Children.Add(text);
            if (last != null) { Grid.SetRow(last, 2); all.Children.Add(last); }
            var button = new Button { Content = all, Style = (Style)Application.Current.Resources["Place"] };
            AutomationProperties.SetName(button, app + ": " + text.Text);
            button.Click += delegate { click(); };
            button.MouseEnter += delegate { sheet.Coat = .4; ground.Refresh(sheet); };
            button.MouseLeave += delegate { if (sheet.Coat > 0) { sheet.Coat = 1; ground.Refresh(sheet); } };
            return button;
        }

        internal static TextBlock Text(string text, string brush = "Text") { return Line(text, 14, 20, brush); }

        private UIElement Small(Place p)
        {
            TaskRecord r = p.Tasks[0];
            p.Sheet.Coat = 1;
            return Card(_ground, p.Sheet, IconOf(p.App), p.App, Text(r.Answer, r.State == AgentState.Failed ? "Trouble" : "Text"), Clock(r, p.Tasks.Count > 1 ? ", " + (p.Tasks.Count - 1) + " more" : ""), () => Choose(p));
        }

        private readonly Dictionary<string, ImageSource> _icons = new Dictionary<string, ImageSource>();
        private ImageSource IconOf(string app) { ImageSource i; return _icons.TryGetValue(app, out i) ? i : null; }

        /// <summary>It is read in the background, so it may come after its place is there.</summary>
        public void ShowIcon(string app, ImageSource icon)
        {
            if (icon == null || _icons.ContainsKey(app)) return;
            _icons[app] = icon;
            foreach (Place p in _all) if (p.App == app) Fill(p, false);
        }

        private const double ScrollRoom = 6;

        private UIElement Large(Place p)
        {
            TaskRecord r = p.Shown;
            var all = new StackPanel { Margin = new Thickness(Inset, 13, Inset - 4, 15) };
            var head = new DockPanel();
            TextBlock time = Clock(r);
            DockPanel.SetDock(time, Dock.Right);
            head.Children.Add(time);
            ImageSource icon = r.Running ? null : IconOf(p.App);
            if (icon != null) { UIElement i = Icon(icon); DockPanel.SetDock(i, Dock.Left); head.Children.Add(i); }
            // Many tasks lead through several apps, and any of them may be the one that comes to mind.
            string[] others = r.Through.Where(a => a != p.App).ToArray();
            head.Children.Add(Line(r.Running ? "Working on it" : p.App + (others.Length == 0 ? "" : ", after " + (others.Length == 1 ? others[0] : string.Join(", ", others.Take(others.Length - 1)) + " and " + others.Last())), 12, 16, "Quiet", true));
            all.Children.Add(head);

            // Short answers are read at a glance, long ones like a letter.
            string title = r.Running ? r.Words : r.Answer;
            double size = title.Length <= 44 ? 28 : title.Length <= 100 ? 24 : title.Length <= 240 ? 18 : 15, line = size == 28 ? 36 : size == 24 ? 31 : size == 18 ? 26 : 23;
            TextBlock answer = Line(title, size, line, r.State == AgentState.Failed ? "Trouble" : "Text");
            if (size > 15) answer.FontFamily = Display;
            answer.Margin = new Thickness(0, 6, 0, 10);
            AutomationProperties.SetLiveSetting(answer, AutomationLiveSetting.Polite);
            all.Children.Add(answer);

            if (!r.Running)
            {
                all.Children.Add(Text("You " + (r.Spoken ? "said" : "wrote") + " \u201C" + r.Words + "\u201D"));
                TextBlock facts = Line(r.Facts(), 12, 18, "Quiet");
                facts.Margin = new Thickness(0, 3, 0, 0);
                all.Children.Add(facts);
            }
            if (r.Running || p.Steps)
            {
                p.Did = new StackPanel { Margin = new Thickness(0, r.Running ? 0 : 12, 0, 0) };
                foreach (string s in r.Did) p.Did.Children.Add(Step(s));
                if (r.Running) Now(p);
                all.Children.Add(p.Did);
            }

            // The one main button of the window is the one for the next instruction.
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            if (r.Running) row.Children.Add(Button("Stop", null, () => { if (Stop != null) Stop(); }));
            else
            {
                row.Children.Add(Button(r.State == AgentState.Finished ? "Do it again" : "Try again", null, () => { if (Again != null) Again(r); }));
                if (r.Window != IntPtr.Zero && Native.IsWindow(r.Window)) row.Children.Add(Button("Go there", null, () => { if (Go != null) Go(r); }));
                if (r.Did.Count > 0)
                {
                    Button steps = Button(p.Steps ? "Hide the steps" : "Show the steps", "QuietButton", () => { p.Steps = !p.Steps; Fill(p); });
                    steps.Name = "StepsButton";
                    row.Children.Add(steps);
                }
            }
            all.Children.Add(row);

            // What else happened in this app.
            if (!r.Running && p.Tasks.Count > 1)
            {
                var more = new StackPanel { Margin = new Thickness(-10, 12, -6, 0) };
                foreach (TaskRecord o in p.Tasks.Where(t => t != r).Take(20))
                {
                    TaskRecord other = o;
                    var both = new DockPanel();
                    TextBlock when = Clock(o), what = Text(o.Answer);
                    when.Margin = new Thickness(0, 3, 14, 0);
                    when.MinWidth = 34;
                    what.TextWrapping = TextWrapping.NoWrap;
                    what.TextTrimming = TextTrimming.CharacterEllipsis;
                    DockPanel.SetDock(when, Dock.Left);
                    both.Children.Add(when); both.Children.Add(what);
                    var b = new Button { Content = both, Style = (Style)Application.Current.Resources["Row"] };
                    AutomationProperties.SetName(b, o.Time + ": " + o.Answer);
                    b.Click += delegate { p.Shown = other; p.Steps = false; Fill(p); };
                    more.Children.Add(b);
                }
                all.Children.Add(more);
            }
            // The margin keeps the bar at the edge of the sheet, away from the flecks of paint.
            var box = new ScrollViewer { Name = "Activity", Content = all, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(0, ScrollRoom, 4, ScrollRoom) };
            AutomationProperties.SetName(box, r.Running ? "What Glide is doing" : p.App);
            AutomationProperties.SetItemStatus(box, r.Running ? "Working" : Ui.StateName(r.State));
            return box;
        }

        /// <summary>The last line is the one that is being done.</summary>
        private static void Now(Place p)
        {
            for (int i = 0; i < p.Did.Children.Count; i++) ((TextBlock)p.Did.Children[i]).SetResourceReference(TextBlock.ForegroundProperty, i == p.Did.Children.Count - 1 ? "Text" : "Quiet");
        }

        private static Button Button(string text, string style, Action what)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0) };
            if (style != null) b.Style = (Style)Application.Current.Resources[style];
            b.Click += delegate { what(); };
            return b;
        }
    }
}
