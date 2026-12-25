using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Glide.Core;

namespace Glide.App
{
    /// <summary>
    /// A part of a sentence that the user can change. In the sentence it says what holds now, and pressing it opens the
    /// alternatives right there. To programs for the blind it is a button with a name of its own.
    /// </summary>
    public sealed class Word
    {
        private sealed class Way
        {
            /// <summary>What the sentence says then, and what the list says.</summary>
            public string Says, Label;
            public Func<bool> IsOn;
            public Action Choose;
        }

        private readonly string _name;
        private readonly bool _several;
        private readonly Func<string> _sum;
        private readonly List<Way> _ways = new List<Way>();
        private Hyperlink _link;
        private Run _run;
        private Sentence _in;
        private Popup _open;
        private bool _over;

        /// <summary>Something was chosen.</summary>
        public Action Changed;

        /// <param name="name">What it is about, for those who do not see the sentence.</param>
        public Word(string name) { _name = name; }

        /// <summary>Several may hold at the same time.</summary>
        /// <param name="sum">What the sentence says about all of them.</param>
        public Word(string name, Func<string> sum) { _name = name; _several = true; _sum = sum; }

        /// <param name="says">The words in the sentence.</param>
        /// <param name="label">The words in the list, if they are different.</param>
        public Word Or(string says, Func<bool> isOn, Action choose, string label = null)
        {
            _ways.Add(new Way { Says = says, Label = label ?? char.ToUpperInvariant(says[0]) + says.Substring(1), IsOn = isOn, Choose = choose });
            return this;
        }

        /// <summary>What holds now.</summary>
        public string Text { get { if (_several) return _sum(); Way now = _ways.FirstOrDefault(w => w.IsOn()); return now == null ? "\u2026" : now.Says; } }

        /// <summary>The setting may have been changed somewhere else.</summary>
        public void Refresh()
        {
            if (_run == null) return;
            // The blanks at the end leave room for the arrow, which must never stand alone on the next line.
            _run.Text = Text + "\u00A0\u00A0\u00A0";
            AutomationProperties.SetName(_link, _name + ": " + Text);
            _in.InvalidateArrange();
        }

        internal Inline In(Sentence sentence)
        {
            _in = sentence;
            _run = new Run { FontWeight = FontWeights.SemiBold };
            _link = new Hyperlink(_run) { TextDecorations = null, FocusVisualStyle = null, Cursor = Cursors.Hand };
            _link.Click += delegate { Open(); };
            _link.MouseEnter += delegate { _over = true; Dress(); };
            _link.MouseLeave += delegate { _over = false; Dress(); };
            _link.GotKeyboardFocus += delegate { Dress(); };
            _link.LostKeyboardFocus += delegate { Dress(); };
            _link.PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Space || e.Key == Key.Up || e.Key == Key.Down || e.SystemKey == Key.Down) { e.Handled = true; Open(); } };
            AutomationProperties.SetHelpText(_link, "Opens the alternatives");
            Refresh();
            Dress();
            return _link;
        }

        /// <summary>At rest it is only a little stronger than the words around it. Under the pointer Glide's paint comes up behind it.</summary>
        internal void Dress()
        {
            bool open = _open != null && _open.IsOpen, painted = open || _over;
            _link.SetResourceReference(TextElement.ForegroundProperty, painted ? "WordOver" : "WordInk");
            _in.Mark(this, painted, open, _link.IsKeyboardFocused && InputManager.Current.MostRecentInputDevice is KeyboardDevice);
        }

        /// <summary>The boxes around its words, one for each line.</summary>
        internal List<Rect> Lines()
        {
            var lines = new List<Rect>();
            TextPointer at = _run.ContentStart, end = _run.ContentEnd;
            while (at != null && at.CompareTo(end) < 0)
            {
                TextPointer next = at.GetNextInsertionPosition(LogicalDirection.Forward) ?? end;
                if (next.CompareTo(at) <= 0 || next.CompareTo(end) > 0) next = end;
                Rect here = at.GetCharacterRect(LogicalDirection.Forward), after = next.GetCharacterRect(LogicalDirection.Backward);
                if (!here.IsEmpty && !after.IsEmpty && Math.Abs(here.Top - after.Top) < 12)
                {
                    var one = new Rect(here.X, here.Y, Math.Max(0, after.X - here.X), here.Height);
                    if (lines.Count > 0 && Math.Abs(lines[lines.Count - 1].Top - one.Top) < 12) lines[lines.Count - 1] = Rect.Union(lines[lines.Count - 1], one); else lines.Add(one);
                }
                at = next;
            }
            return lines;
        }

        private void Open()
        {
            var list = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), SelectionMode = SelectionMode.Single };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            KeyboardNavigation.SetDirectionalNavigation(list, KeyboardNavigationMode.Cycle);
            AutomationProperties.SetName(list, _name);
            foreach (Way way in _ways)
            {
                Way w = way;
                var item = new ListBoxItem { Content = new TextBlock { Text = w.Label, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 20 }, Style = (Style)Application.Current.Resources["Option"], Tag = w.IsOn() ? "on" : null };
                TextSearch.SetText(item, w.Label);
                AutomationProperties.SetName(item, w.Label + (w.IsOn() ? ", chosen" : ""));
                Action take = () =>
                {
                    w.Choose();
                    Refresh();
                    if (Changed != null) Changed();
                    if (_several) item.Tag = w.IsOn() ? "on" : null; else Close();
                };
                item.PreviewMouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; take(); };
                item.PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter || e.Key == Key.Space) { e.Handled = true; take(); } };
                list.Items.Add(item);
            }
            var box = new Border { Style = (Style)Application.Current.Resources["Menu"], MinWidth = 200, MaxWidth = 380, Child = list };
            TextElement.SetFontFamily(box, new FontFamily("Segoe UI Variable Text, Segoe UI"));
            // Below the last of its lines, with the words of the list under the words of the sentence.
            Rect at = Lines().DefaultIfEmpty(new Rect(0, 0, 1, 24)).Last();
            _open = new Popup { PlacementTarget = _in.Words, PlacementRectangle = at, Placement = PlacementMode.Bottom, HorizontalOffset = -40, VerticalOffset = 4, AllowsTransparency = true, StaysOpen = false, PopupAnimation = SystemParameters.ClientAreaAnimation ? PopupAnimation.Fade : PopupAnimation.None, Child = box };
            _open.PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape || e.Key == Key.Tab) { e.Handled = true; Close(); } };
            _open.Closed += delegate { Dress(); };
            _open.IsOpen = true;
            Dress();
            var first = list.Items.Cast<ListBoxItem>().FirstOrDefault(i => (string)i.Tag == "on") ?? (ListBoxItem)list.Items[0];
            first.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() => first.Focus()));
        }

        private void Close()
        {
            if (_open == null) return;
            _open.IsOpen = false;
            _link.Focus();
        }
    }

    /// <summary>A sentence with words that can be changed: "Stop after {0} or {1}."</summary>
    public sealed class Sentence : Grid
    {
        /// <summary>What belongs to one word and lies behind the text: its paint, its arrow and the ring of the keyboard.</summary>
        private sealed class Marks
        {
            public Canvas Paint;
            public Path Arrow, Ring;
            public List<Rect> At = new List<Rect>();
            public bool Painted;
        }

        internal readonly TextBlock Words;
        private readonly Canvas _behind = new Canvas { IsHitTestVisible = false };
        private readonly Dictionary<Word, Marks> _marks = new Dictionary<Word, Marks>();

        public Sentence(string text, params Word[] words)
        {
            Words = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 18, LineHeight = 30, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") };
            Words.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            Children.Add(_behind);
            Children.Add(Words);
            foreach (Word w in words)
            {
                var m = new Marks { Paint = new Canvas { Opacity = 0 }, Arrow = new Path { Data = Geometry.Parse("M0,0 L3.8,3.8 L7.6,0"), StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, RenderTransformOrigin = new Point(.5, .5) }, Ring = new Path { StrokeThickness = 2, Visibility = Visibility.Collapsed } };
                m.Ring.SetResourceReference(Shape.StrokeProperty, "Text");
                _marks[w] = m;
                _behind.Children.Add(m.Paint); _behind.Children.Add(m.Arrow); _behind.Children.Add(m.Ring);
            }
            foreach (string part in Regex.Split(text, @"(\{\d\})"))
                if (part.Length == 3 && part[0] == '{') Words.Inlines.Add(words[part[1] - '0'].In(this)); else if (part.Length > 0) Words.Inlines.Add(new Run(part));
        }

        protected override Size ArrangeOverride(Size size)
        {
            Size done = base.ArrangeOverride(size);
            Place();
            return done;
        }

        /// <summary>The words may have moved to another line.</summary>
        private void Place()
        {
            foreach (var pair in _marks)
            {
                Marks m = pair.Value;
                List<Rect> now = pair.Key.Lines();
                if (now.Count == 0 || now.SequenceEqual(m.At)) continue;
                m.At = now;
                Rect last = now[now.Count - 1];
                Canvas.SetLeft(m.Arrow, last.Right - 10);
                Canvas.SetTop(m.Arrow, last.Y + last.Height / 2 + 1);
                var ring = new GeometryGroup();
                foreach (Rect r in now) ring.Children.Add(new RectangleGeometry(new Rect(r.X - 5, r.Y - 2, r.Width + 7, r.Height + 4), 7, 7));
                m.Ring.Data = ring;
                m.Paint.Children.Clear();
                if (m.Painted) Cover(m);
            }
        }

        internal void Mark(Word w, bool painted, bool open, bool focus)
        {
            Marks m = _marks[w];
            m.Painted = painted;
            if (painted && m.Paint.Children.Count == 0) Cover(m);
            m.Paint.BeginAnimation(OpacityProperty, new DoubleAnimation(painted ? 1 : 0, TimeSpan.FromMilliseconds(painted ? 90 : 140)));
            m.Arrow.SetResourceReference(Shape.StrokeProperty, painted ? "WordOver" : "WordInk");
            m.Arrow.RenderTransform = open ? new RotateTransform(180) : null;
            m.Ring.Visibility = focus && !open ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>A small body of Glide's paint behind each line.</summary>
        private void Cover(Marks m)
        {
            double unit = VisualTreeHelper.GetDpi(this).DpiScaleX;
            foreach (Rect r in m.At)
            {
                var body = new Rect(r.X - 4, r.Y - 1, r.Width + 5, r.Height + 2);
                double haze = Look.Plain ? 0 : 14;
                FrameworkElement patch;
                if (Look.Plain) { var plain = new Border(); plain.SetResourceReference(Border.BackgroundProperty, "MainFill"); patch = plain; }
                else
                {
                    int w = (int)Math.Ceiling((body.Width + 2 * haze) * unit), h = (int)Math.Ceiling((body.Height + 2 * haze) * unit);
                    var pixels = new int[w * h];
                    Glide.App.Paint.Body(pixels, w, h, new Rect(haze * unit, haze * unit, body.Width * unit, body.Height * unit), 9, unit, Look.Night ? 0x3B5B8C : Colours.Bluebell);
                    patch = new Image { Source = BitmapSource.Create(w, h, 96 * unit, 96 * unit, PixelFormats.Pbgra32, null, pixels, w * 4), Stretch = Stretch.Fill };
                }
                patch.Width = body.Width + 2 * haze;
                patch.Height = body.Height + 2 * haze;
                Canvas.SetLeft(patch, body.X - haze);
                Canvas.SetTop(patch, body.Y - haze);
                m.Paint.Children.Add(patch);
            }
        }
    }
}
