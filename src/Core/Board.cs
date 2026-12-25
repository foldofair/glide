using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace Glide.Core
{
    /// <summary>One thing on top of the screen: a text, a mark around something, or a drawing. Sizes and places are physical pixels.</summary>
    public sealed class Drawing
    {
        public string Id;
        public ActionKind Kind;
        public string Text;
        /// <summary>Top left corner of a text, or where an arrow begins. Null for a text that goes to the middle of the screen.</summary>
        public PointI? At;
        /// <summary>The point of an arrow.</summary>
        public PointI To;
        /// <summary>What is circled or underlined.</summary>
        public RectI Around;
        /// <summary>An SVG path in the pixels of the picture that <see cref="Map"/> belongs to.</summary>
        public string Path;
        public CoordinateMapper Map;
        /// <summary>Size of the letters or width of the line. Null for the usual one.</summary>
        public double? Size;
        /// <summary>Where a text wraps. Null for the usual width.</summary>
        public double? MaxWidth;
        /// <summary>Colours as 0xRRGGBB. Null for Glide's own.</summary>
        public int? Colour, Ground;
        /// <summary>Letters only, without the paint behind them.</summary>
        public bool Bare;
        /// <summary>The place it takes up.</summary>
        public RectI Box;

        /// <summary>True for what points at something below. It means nothing any more once that has moved.</summary>
        public bool PointsAtSomething { get { return Kind == ActionKind.Circle || Kind == ActionKind.Underline || Kind == ActionKind.Arrow; } }

        public Drawing Copy() { return (Drawing)MemberwiseClone(); }
    }

    /// <summary>Puts drawings on the screen.</summary>
    public interface IBoardView
    {
        /// <summary>The place this would take up, moved as far as needed to be on the screen as a whole.</summary>
        RectI Measure(Drawing d);
        /// <summary>Shows it, instead of an earlier version with the same name.</summary>
        void Show(Drawing d);
        void Remove(Drawing d);
    }

    /// <summary>
    /// What Claude has written and drawn on top of the screen. Everything there has a name, so that it can be changed or
    /// taken away later. Belongs to the thread of the windows.
    /// </summary>
    public sealed class Board
    {
        public const int Most = 60, Gap = 12;
        private readonly IBoardView _view;
        private readonly List<Drawing> _items = new List<Drawing>();
        private int _named;

        public Board(IBoardView view) { _view = view; }

        public bool IsEmpty { get { return _items.Count == 0; } }
        public bool PointsAtSomething { get { return _items.Any(d => d.PointsAtSomething); } }
        public IList<Drawing> Items { get { return _items.AsReadOnly(); } }

        public void Clear()
        {
            foreach (Drawing d in _items) _view.Remove(d);
            _items.Clear();
        }

        /// <summary>Carries out one drawing action and returns the answer for Claude.</summary>
        /// <param name="map">Of the picture that the positions refer to.</param>
        public string Apply(ComputerAction a, CoordinateMapper map)
        {
            Drawing old = string.IsNullOrEmpty(a.Id) ? null : _items.FirstOrDefault(d => string.Equals(d.Id, a.Id, StringComparison.OrdinalIgnoreCase));
            if (a.Kind == ActionKind.Erase) return Erase(a, old);

            bool changes = old != null && old.Kind == a.Kind;
            Drawing now = changes ? old.Copy() : new Drawing { Kind = a.Kind, Id = old != null ? old.Id : string.IsNullOrEmpty(a.Id) ? NextName() : a.Id };
            Fill(now, a, map);
            string missing = Missing(now);
            if (missing != null) throw new ProtocolException(old == null && !string.IsNullOrEmpty(a.Id) ? "\u201C" + a.Id + "\u201D is not on the screen. To make it new, " + missing : a.Name + " needs more: " + missing);
            if (old == null && _items.Count >= Most) throw new ProtocolException("There is too much on the screen already. Erase something first.");

            now.Box = _view.Measure(now);
            if (now.Box.Width == 0) throw new ProtocolException("That is outside the picture.");
            if (now.Kind == ActionKind.Write && (!changes || a.At.HasValue)) MoveClear(now, map.Region);
            if (old != null) _items.Remove(old);
            _items.Add(now);
            _view.Show(now);
            if (now.Kind != ActionKind.Write) return "OK, id " + now.Id;
            PointI from = map.ToImage(new PointI(now.Box.X, now.Box.Y)), to = map.ToImage(new PointI(now.Box.Right, now.Box.Bottom));
            return "OK, id " + now.Id + ", covers [" + from.X + ", " + from.Y + ", " + to.X + ", " + to.Y + "]";
        }

        private string Erase(ComputerAction a, Drawing one)
        {
            if (string.IsNullOrEmpty(a.Id)) { Clear(); return "OK"; }
            if (one == null) return "\u201C" + a.Id + "\u201D is not on the screen.";
            _items.Remove(one);
            _view.Remove(one);
            return "OK";
        }

        private string NextName()
        {
            string name;
            do name = "d" + ++_named; while (_items.Any(d => string.Equals(d.Id, name, StringComparison.OrdinalIgnoreCase)));
            return name;
        }

        /// <summary>Takes over what the action says. The rest stays as it was.</summary>
        private static void Fill(Drawing d, ComputerAction a, CoordinateMapper map)
        {
            double scale = (double)map.Region.Width / map.ImageWidth;
            if (!string.IsNullOrEmpty(a.Text)) d.Text = a.Text;
            if (a.At.HasValue) d.At = map.ToScreen(a.At.Value);
            if (a.Kind == ActionKind.Arrow && a.HasEnd) d.To = map.ToScreen(a.To);
            if (a.HasRegion) d.Around = map.ToScreenRect(a.RegionTopLeft, a.RegionBottomRight);
            if (a.Path != null) { d.Path = a.Path; d.Map = map; }
            if (a.Size.HasValue) d.Size = a.Size.Value * scale;
            if (a.MaxWidth.HasValue) d.MaxWidth = a.MaxWidth.Value * scale;
            if (a.Colour.HasValue) d.Colour = a.Colour;
            if (a.Ground.HasValue) { d.Ground = a.Ground; d.Bare = false; }
            if (a.Bare) { d.Ground = null; d.Bare = true; }
        }

        private static string Missing(Drawing d)
        {
            switch (d.Kind)
            {
                case ActionKind.Write: return string.IsNullOrEmpty(d.Text) ? "send its text." : null;
                case ActionKind.Arrow: return !d.At.HasValue || d.To.Equals(new PointI()) ? "send start_coordinate and coordinate." : null;
                case ActionKind.Draw: return d.Path == null ? "send its path." : null;
                default: return d.Around.Width == 0 ? "send its region." : null;
            }
        }

        /// <summary>Claude cannot know how much room a text takes. Two texts never lie on top of each other if there is a free place next to it.</summary>
        private void MoveClear(Drawing d, RectI screen)
        {
            List<RectI> others = _items.Where(o => o.Kind == ActionKind.Write && o.Id != d.Id).Select(o => o.Box).ToList();
            RectI box = d.Box;
            Func<RectI, bool> free = b => others.All(o => b.Intersect(o).Width == 0);
            if (free(box)) return;
            var places = others.SelectMany(o => new[]
            {
                new RectI(box.X, o.Bottom + Gap, box.Width, box.Height), new RectI(box.X, o.Y - Gap - box.Height, box.Width, box.Height),
                new RectI(o.Right + Gap, box.Y, box.Width, box.Height), new RectI(o.X - Gap - box.Width, box.Y, box.Width, box.Height)
            });
            var here = new PointI(box.X, box.Y);
            RectI[] best = places.Where(b => free(b) && b.X >= screen.X && b.Y >= screen.Y && b.Right <= screen.Right && b.Bottom <= screen.Bottom)
                .OrderBy(b => here.DistanceTo(new PointI(b.X, b.Y))).Take(1).ToArray();
            if (best.Length > 0) { d.Box = best[0]; d.At = new PointI(best[0].X, best[0].Y); }
        }
    }

    /// <summary>Colours of what is on top of the screen, as 0xRRGGBB.</summary>
    public static class Colours
    {
        public const int Bluebell = 0xA1C8FA, Dense = 0x4880CF, Ink = 0x0F284D, Night = 0x14171D, White = 0xFFFFFF;

        /// <summary>The bare colours of a screen look harsh, so the common names mean calmer ones.</summary>
        private static readonly Dictionary<string, int> Named = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "red", 0xF0444A }, { "orange", 0xF27B35 }, { "yellow", 0xFFD34D }, { "green", 0x35A566 }, { "blue", Dense }, { "purple", 0x7A50CC }, { "pink", 0xEE6FA3 },
            { "black", Night }, { "gray", 0x7D8795 }, { "grey", 0x7D8795 }, { "brown", 0x8A5A3C }, { "white", White }
        };

        public static int Read(string text)
        {
            text = (text ?? "").Trim();
            int c;
            if (Named.TryGetValue(text, out c)) return c;
            try
            {
                bool code = text.StartsWith("#", StringComparison.Ordinal);
                if (code ? text.Length == 4 || text.Length == 7 : text.All(char.IsLetter) && text.Length > 0)
                {
                    var found = (Color)ColorConverter.ConvertFromString(text);
                    if (found.A == 255) return found.R << 16 | found.G << 8 | found.B;
                }
            }
            catch (FormatException) { }
            throw new ProtocolException("\u201C" + TargetInfo.Shorten(text, 30) + "\u201D is not a colour here. Use a name such as red, or #rrggbb.");
        }

        private static double Light(int c)
        {
            Func<int, double> part = shift => { double v = (c >> shift & 255) / 255.0; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); };
            return 0.2126 * part(16) + 0.7152 * part(8) + 0.0722 * part(0);
        }

        /// <summary>From 1 for the same colour to 21 for black on white.</summary>
        public static double Contrast(int a, int b)
        {
            double x = Light(a), y = Light(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        /// <summary>The colours of a text that can be read. Whatever was asked for stays, and the other one fits itself to it.</summary>
        public static void ForText(Drawing d, out int letters, out int ground)
        {
            if (d.Bare) { letters = d.Colour ?? White; ground = Contrast(letters, Night) >= Contrast(letters, White) ? Night : White; return; }
            if (d.Ground.HasValue)
            {
                ground = d.Ground.Value;
                letters = d.Colour ?? (Contrast(White, ground) >= 3.5 ? White : Contrast(Ink, ground) >= 4.5 ? Ink : Night);
                return;
            }
            int wanted = letters = d.Colour ?? Ink;
            var grounds = new[] { Bluebell, Night, White };
            ground = grounds.Concat(grounds.OrderByDescending(g => Contrast(wanted, g)).Take(1)).First(g => Contrast(wanted, g) >= 4.5 || g != Bluebell && Contrast(wanted, g) == grounds.Max(o => Contrast(wanted, o)));
        }
    }
}
