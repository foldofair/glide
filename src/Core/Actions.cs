using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace Glide.Core
{
    public struct PointI
    {
        public readonly int X;
        public readonly int Y;
        public PointI(int x, int y) { X = x; Y = y; }
        public override string ToString() { return X + "," + Y; }
        public double DistanceTo(PointI o) { double dx = X - o.X, dy = Y - o.Y; return Math.Sqrt(dx * dx + dy * dy); }
    }

    public struct RectI : IEquatable<RectI>
    {
        public readonly int X, Y, Width, Height;
        public RectI(int x, int y, int w, int h) { X = x; Y = y; Width = w; Height = h; }
        public int Right { get { return X + Width; } }
        public int Bottom { get { return Y + Height; } }
        public bool Contains(PointI p) { return p.X >= X && p.Y >= Y && p.X < Right && p.Y < Bottom; }
        public RectI Intersect(RectI o)
        {
            int l = Math.Max(X, o.X), t = Math.Max(Y, o.Y), r = Math.Min(Right, o.Right), b = Math.Min(Bottom, o.Bottom);
            return r > l && b > t ? new RectI(l, t, r - l, b - t) : new RectI(l, t, 0, 0);
        }
        public bool Equals(RectI o) { return X == o.X && Y == o.Y && Width == o.Width && Height == o.Height; }
        public override bool Equals(object o) { return o is RectI && Equals((RectI)o); }
        public override int GetHashCode() { return X ^ (Y << 8) ^ (Width << 16) ^ (Height << 24); }
        public override string ToString() { return X + "," + Y + " " + Width + "x" + Height; }
    }

    public enum ActionKind { Click, DoubleClick, TripleClick, Drag, Move, Scroll, KeyPress, Type, Wait, Screenshot, Zoom, CursorPosition, Remember, Forget, Write, Circle, Underline, Arrow, Draw, Erase }
    public enum MouseButton { Left, Right, Middle }

    /// <summary>Claude sent something that does not match the documented format. The text goes back to Claude.</summary>
    public sealed class ProtocolException : Exception
    {
        public ProtocolException(string message) : base(message) { }
    }

    /// <summary>
    /// One validated action. Names and fields are those of Anthropic's computer toolset
    /// (computer_toolset_20260801), plus a few that write and draw on top of the screen. Coordinates are still in screenshot pixels.
    /// </summary>
    public sealed class ComputerAction
    {
        public const int MaxTextLength = 100000;
        public const int MaxRepeat = 100;
        public const int MaxWaitSeconds = 30;
        /// <summary>The limit for a wait that ends as soon as something happens.</summary>
        public const int MaxWatchSeconds = 120;
        public const int MaxScrollClicks = 30;
        public const int MaxWrittenLength = 600, MaxPathLength = 12000;

        /// <summary>
        /// The actions on offer. Anthropic's toolset can also hold a button or key across several steps. That
        /// would let one consequential act arrive as pieces that each look harmless, so it is left out here.
        /// </summary>
        public static readonly string[] Members =
        {
            "screenshot", "left_click", "double_click", "triple_click", "right_click", "middle_click", "mouse_move",
            "left_click_drag", "scroll", "type", "key", "wait", "zoom", "cursor_position", "remember", "forget",
            "write", "circle", "underline", "arrow", "draw", "erase"
        };

        public ActionKind Kind;
        /// <summary>Null for clicks and scrolls that happen wherever the pointer already is.</summary>
        public PointI? At;
        /// <summary>End of a drag or of an arrow.</summary>
        public PointI To;
        public bool HasEnd;
        public int ScrollX, ScrollY;
        public MouseButton Button = MouseButton.Left;
        public List<string> Keys = new List<string>();
        public int Repeat = 1;
        public string Text = "";
        /// <summary>A long text that goes in at once, by the clipboard.</summary>
        public bool Paste;
        public double Seconds;
        /// <summary>A wait that ends as soon as the screen has changed.</summary>
        public bool UntilChange;
        /// <summary>A part of the picture: what to zoom in on, or what to watch.</summary>
        public bool HasRegion;
        public PointI RegionTopLeft, RegionBottomRight;

        /// <summary>The name of a list that is kept, or of something on top of the screen.</summary>
        public string Id;
        // Only for what is written and drawn on top of the screen. Null means as usual, or as before.
        public string Path;
        public double? Size, MaxWidth;
        public int? Colour, Ground;
        public bool Bare;
        /// <summary>What Claude calls this action.</summary>
        public string Name;

        public bool IsClick { get { return Kind == ActionKind.Click || Kind == ActionKind.DoubleClick || Kind == ActionKind.TripleClick; } }
        public bool IsMouse { get { return IsClick || Kind == ActionKind.Drag || Kind == ActionKind.Move; } }
        public bool IsKeyboard { get { return Kind == ActionKind.KeyPress || Kind == ActionKind.Type; } }
        public bool HasPoint { get { return IsMouse || Kind == ActionKind.Scroll; } }
        /// <summary>Actions that only look or wait, and so never touch the computer.</summary>
        public bool IsPassive
        {
            get { return Kind == ActionKind.Wait || Kind == ActionKind.Screenshot || Kind == ActionKind.Zoom || Kind == ActionKind.CursorPosition; }
        }

        /// <summary>Actions that only change what Glide keeps for the user, see <see cref="Notebook"/>.</summary>
        public bool IsNote { get { return Kind == ActionKind.Remember || Kind == ActionKind.Forget; } }

        /// <summary>Actions that show something on top of the screen and never touch what is below.</summary>
        public bool IsDrawing { get { return Kind >= ActionKind.Write; } }

        /// <summary>Every position Claude gave, for checking against the screenshot's edges.</summary>
        public IEnumerable<PointI> GivenPoints()
        {
            if ((HasPoint || IsDrawing) && At.HasValue) yield return At.Value;
            if (Kind == ActionKind.Drag || HasEnd) yield return To;
            if (HasRegion) yield return RegionTopLeft;
        }

        public static ComputerAction Parse(string member, IDictionary<string, object> input)
        {
            input = input ?? new Dictionary<string, object>();
            var a = new ComputerAction { Name = member };
            switch (member)
            {
                case "screenshot": a.Kind = ActionKind.Screenshot; break;
                case "cursor_position": a.Kind = ActionKind.CursorPosition; break;
                case "zoom": a.Kind = ActionKind.Zoom; a.ReadRegion(input); break;
                case "wait": a.Kind = ActionKind.Wait; a.ReadDuration(input); break;
                case "left_click": a.ReadClick(input, ActionKind.Click, MouseButton.Left); break;
                case "right_click": a.ReadClick(input, ActionKind.Click, MouseButton.Right); break;
                case "middle_click": a.ReadClick(input, ActionKind.Click, MouseButton.Middle); break;
                case "double_click": a.ReadClick(input, ActionKind.DoubleClick, MouseButton.Left); break;
                case "triple_click": a.ReadClick(input, ActionKind.TripleClick, MouseButton.Left); break;
                case "mouse_move":
                    a.Kind = ActionKind.Move;
                    a.At = Required(input, "coordinate");
                    break;
                case "left_click_drag":
                    a.Kind = ActionKind.Drag;
                    a.At = Required(input, "start_coordinate");
                    a.To = Required(input, "coordinate");
                    a.ReadModifiers(input);
                    break;
                case "scroll":
                    a.Kind = ActionKind.Scroll;
                    a.At = Optional(input, "coordinate");
                    a.ReadScroll(input);
                    a.ReadModifiers(input);
                    break;
                case "type":
                    a.Kind = ActionKind.Type;
                    a.Text = Json.Str(input, "text");
                    if (string.IsNullOrEmpty(a.Text)) throw new ProtocolException("type needs text.");
                    if (a.Text.Length > MaxTextLength) throw new ProtocolException("The text is too long. Send at most " + MaxTextLength + " characters at a time.");
                    break;
                case "key":
                    a.Kind = ActionKind.KeyPress;
                    a.ReadChord(input);
                    break;
                case "remember":
                case "forget":
                    a.Kind = member == "remember" ? ActionKind.Remember : ActionKind.Forget;
                    a.Id = TargetInfo.Shorten(Json.Str(input, "id") ?? "", 60);
                    a.Text = Json.Str(input, "text") ?? "";
                    break;
                case "write":
                    a.ReadLook(input, ActionKind.Write);
                    a.Text = (Json.Str(input, "text") ?? "").Trim();
                    if (a.Text.Length > MaxWrittenLength) throw new ProtocolException("That is too much to read on the screen. Write at most " + MaxWrittenLength + " characters.");
                    a.At = Optional(input, "coordinate");
                    break;
                case "circle":
                case "underline":
                    a.ReadLook(input, member == "circle" ? ActionKind.Circle : ActionKind.Underline);
                    if (Json.Get(input, "region") != null) a.ReadRegion(input);
                    break;
                case "arrow":
                    a.ReadLook(input, ActionKind.Arrow);
                    a.At = Optional(input, "start_coordinate");
                    a.HasEnd = Json.Get(input, "coordinate") != null;
                    if (a.HasEnd) a.To = Required(input, "coordinate");
                    break;
                case "draw":
                    a.ReadLook(input, ActionKind.Draw);
                    a.ReadPath(input);
                    break;
                case "erase":
                    a.Kind = ActionKind.Erase;
                    a.Id = Json.Str(input, "id");
                    break;
                case null:
                    throw new ProtocolException("Send from 1 to " + ComputerTool.MaxActions + " actions in one call, and give each one its name in \u201Caction\u201D.");
                default:
                    throw new ProtocolException("The action \u201C" + TargetInfo.Shorten(member, 40) + "\u201D is not available here.");
            }
            return a;
        }

        private void ReadLook(IDictionary<string, object> d, ActionKind kind)
        {
            Kind = kind;
            Id = TargetInfo.Shorten((Json.Str(d, "id") ?? "").Trim(), 40);
            Size = Positive(d, "size");
            MaxWidth = Positive(d, "max_width");
            string colour = Json.Str(d, "color"), ground = Json.Str(d, "background");
            if (!string.IsNullOrEmpty(colour)) Colour = Colours.Read(colour);
            Bare = ground == "none";
            if (!Bare && !string.IsNullOrEmpty(ground)) Ground = Colours.Read(ground);
        }

        private static double? Positive(IDictionary<string, object> d, string key)
        {
            double? v = Json.Number(d, key);
            if (v.HasValue && !(v.Value >= 1 && v.Value <= 4000)) throw new ProtocolException(key + " must be a number of pixels, at least 1.");
            return v;
        }

        private void ReadPath(IDictionary<string, object> d)
        {
            Path = Json.Str(d, "path");
            if (Path == null) return;
            if (Path.Length > MaxPathLength) throw new ProtocolException("The path is too long. Draw it in several parts.");
            try { if (System.Windows.Media.Geometry.Parse(Path).Bounds.IsEmpty) throw new FormatException(); }
            catch (Exception e)
            {
                if (!(e is FormatException || e is InvalidOperationException || e is ArgumentException || e is OverflowException)) throw;
                throw new ProtocolException("The path could not be read. Send an SVG path such as M 100 200 L 300 200.");
            }
        }

        private void ReadClick(IDictionary<string, object> d, ActionKind kind, MouseButton button)
        {
            Kind = kind; Button = button;
            At = Optional(d, "coordinate");
            ReadModifiers(d);
        }

        private static PointI? Optional(IDictionary<string, object> d, string key)
        {
            return Json.Get(d, key) == null ? (PointI?)null : Required(d, key);
        }

        private static PointI Required(IDictionary<string, object> d, string key)
        {
            int[] v = Json.Ints(d, key);
            if (v == null || v.Length != 2) throw new ProtocolException(key + " must be [x, y].");
            return new PointI(v[0], v[1]);
        }

        private void ReadRegion(IDictionary<string, object> d)
        {
            int[] v = Json.Ints(d, "region");
            if (v == null || v.Length != 4 || v[2] <= v[0] || v[3] <= v[1]) throw new ProtocolException("region must be [x0, y0, x1, y1], top left to bottom right.");
            HasRegion = true;
            RegionTopLeft = new PointI(v[0], v[1]);
            RegionBottomRight = new PointI(v[2], v[3]);
        }

        private void ReadDuration(IDictionary<string, object> d)
        {
            double? s = Json.Number(d, "duration");
            if (s == null || s < 0) throw new ProtocolException("wait needs a duration in seconds.");
            UntilChange = Json.BoolOr(d, "until_change", false);
            if (UntilChange && Json.Get(d, "region") != null) ReadRegion(d);
            Seconds = Math.Min(UntilChange ? MaxWatchSeconds : MaxWaitSeconds, s.Value);
        }

        private void ReadScroll(IDictionary<string, object> d)
        {
            int? amount = Json.Int(d, "scroll_amount");
            if (amount == null || amount < 0) throw new ProtocolException("scroll needs scroll_amount.");
            int n = Math.Min(MaxScrollClicks, amount.Value);
            switch (Json.Str(d, "scroll_direction"))
            {
                case "down": ScrollY = n; break;
                case "up": ScrollY = -n; break;
                case "right": ScrollX = n; break;
                case "left": ScrollX = -n; break;
                default: throw new ProtocolException("scroll_direction must be up, down, left or right.");
            }
        }

        private void ReadModifiers(IDictionary<string, object> d)
        {
            string s = Json.Str(d, "text");
            if (string.IsNullOrEmpty(s)) return;
            foreach (string part in KeyMap.SplitChord(s))
            {
                if (!KeyMap.IsModifier(part)) throw new ProtocolException("Only shift, ctrl, alt and super can be held during a mouse action.");
                AddKey(part);
            }
        }

        private void ReadChord(IDictionary<string, object> d)
        {
            string s = Json.Str(d, "text");
            if (string.IsNullOrEmpty(s)) throw new ProtocolException("key needs text such as Return or ctrl+s.");
            foreach (string part in KeyMap.SplitChord(s))
            {
                if (!KeyMap.IsKnown(part)) throw new ProtocolException("Unknown key \u201C" + TargetInfo.Shorten(part, 20) + "\u201D. Send one key or one +-joined combination.");
                AddKey(part);
            }
            // A lone capital letter means the capital letter. In ctrl+A it is only a way of writing ctrl+a.
            if (s.Length == 1 && char.IsUpper(s[0])) Keys.Insert(0, "SHIFT");
            if (Keys.Count == 0 || Keys.Count > 5) throw new ProtocolException("Send one key or one +-joined combination.");
            if (Json.Get(d, "repeat") != null)
            {
                int? r = Json.Int(d, "repeat");
                if (r == null || r < 1 || r > MaxRepeat) throw new ProtocolException("repeat must be from 1 to " + MaxRepeat + ".");
                Repeat = r.Value;
            }
        }

        private void AddKey(string key)
        {
            string n = KeyMap.Normalize(key);
            if (!Keys.Contains(n)) Keys.Add(n);
        }

        /// <summary>Plain-language description. <paramref name="target"/> may be null.</summary>
        public string Describe(TargetInfo target)
        {
            string where = target == null ? "" : target.Describe();
            string on = where.Length == 0 ? "" : " " + where;
            string app = target == null ? "" : target.AppLabel;
            string held = IsKeyboard || Keys.Count == 0 ? "" : " while holding " + string.Join("+", Keys);
            switch (Kind)
            {
                case ActionKind.Click: return (Button == MouseButton.Left ? "Click" : Button == MouseButton.Right ? "Right-click" : "Middle-click") + on + held;
                case ActionKind.DoubleClick: return "Double-click" + on + held;
                case ActionKind.TripleClick: return "Triple-click" + on + held;
                case ActionKind.Move: return "Move the pointer to" + (on.Length == 0 ? " a point" : on);
                case ActionKind.Drag: return "Drag from" + (on.Length == 0 ? " a point" : on) + held;
                case ActionKind.Scroll:
                    string dir = ScrollY > 0 ? "down" : ScrollY < 0 ? "up" : ScrollX > 0 ? "right" : ScrollX < 0 ? "left" : "nowhere";
                    return "Scroll " + dir + (app.Length == 0 ? "" : " in " + app) + held;
                case ActionKind.KeyPress: return "Press " + string.Join("+", Keys) + (Repeat > 1 ? " " + Repeat + " times" : "") + (app.Length == 0 ? "" : " in " + app);
                case ActionKind.Type: return "Type " + Text.Length + (Text.Length == 1 ? " character" : " characters") + (app.Length == 0 ? "" : " into " + app);
                case ActionKind.Wait: return "Wait a moment";
                case ActionKind.Zoom: return "Look closer";
                case ActionKind.CursorPosition: return "Check the pointer position";
                case ActionKind.Remember: return "Make a note";
                case ActionKind.Forget: return "Take out a note";
                case ActionKind.Write: return "Write on the screen";
                case ActionKind.Circle: return "Circle something on the screen";
                case ActionKind.Underline: return "Underline something on the screen";
                case ActionKind.Arrow: return "Point at something on the screen";
                case ActionKind.Draw: return "Draw on the screen";
                case ActionKind.Erase: return "Erase from the screen";
                default: return "Look at the screen";
            }
        }
    }

    /// <summary>
    /// Converts screenshot pixels to physical screen pixels. This is the piece that goes wrong on
    /// Windows machines with display scaling: every number here is a physical pixel, never a
    /// scaled one, and the captured area may start at a negative position on a second monitor.
    /// </summary>
    public sealed class CoordinateMapper
    {
        public readonly RectI Region;
        public readonly int ImageWidth, ImageHeight;

        public CoordinateMapper(RectI region, int imageWidth, int imageHeight)
        {
            if (region.Width <= 0 || region.Height <= 0 || imageWidth <= 0 || imageHeight <= 0) throw new ArgumentException("Empty capture area.");
            Region = region; ImageWidth = imageWidth; ImageHeight = imageHeight;
        }

        public bool InImage(PointI p) { return p.X >= 0 && p.Y >= 0 && p.X < ImageWidth && p.Y < ImageHeight; }

        public PointI ToScreen(PointI p)
        {
            if (!InImage(p)) throw new ProtocolException("That position is outside the screenshot (" + ImageWidth + "x" + ImageHeight + ").");
            // Aim at the centre of the screen area that the screenshot pixel covers.
            int x = Region.X + (int)Math.Floor((p.X + 0.5) * Region.Width / ImageWidth);
            int y = Region.Y + (int)Math.Floor((p.Y + 0.5) * Region.Height / ImageHeight);
            return new PointI(Math.Min(x, Region.Right - 1), Math.Min(y, Region.Bottom - 1));
        }

        public PointI ToImage(PointI screen)
        {
            int x = (int)Math.Floor((screen.X - Region.X + 0.5) * ImageWidth / Region.Width);
            int y = (int)Math.Floor((screen.Y - Region.Y + 0.5) * ImageHeight / Region.Height);
            return new PointI(Math.Max(0, Math.Min(ImageWidth - 1, x)), Math.Max(0, Math.Min(ImageHeight - 1, y)));
        }

        /// <summary>Screen area for a zoom. The far corner may touch the image's edge, so it is clamped.</summary>
        public RectI ToScreenRect(PointI topLeft, PointI bottomRight)
        {
            if (!InImage(topLeft)) throw new ProtocolException("That region is outside the screenshot (" + ImageWidth + "x" + ImageHeight + ").");
            int r = Math.Min(bottomRight.X, ImageWidth), b = Math.Min(bottomRight.Y, ImageHeight);
            int l = Region.X + (int)((long)topLeft.X * Region.Width / ImageWidth);
            int t = Region.Y + (int)((long)topLeft.Y * Region.Height / ImageHeight);
            int right = Region.X + (int)((long)r * Region.Width / ImageWidth);
            int bottom = Region.Y + (int)((long)b * Region.Height / ImageHeight);
            return new RectI(l, t, Math.Max(1, right - l), Math.Max(1, bottom - t));
        }

        /// <summary>
        /// Largest size whose long edge fits, keeping proportions. Never enlarges. The app uses at most
        /// 1920, which stays inside Claude's image limits (2576 px, 4784 visual tokens) for any shape.
        /// </summary>
        public static void FitWithin(int width, int height, int maxLongEdge, out int w, out int h)
        {
            double scale = Math.Min(1.0, (double)maxLongEdge / Math.Max(width, height));
            w = Math.Max(1, (int)Math.Round(width * scale));
            h = Math.Max(1, (int)Math.Round(height * scale));
        }
    }
}
