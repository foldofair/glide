using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Glide.App
{
    /// <summary>
    /// The microphone as a small object made in Blender (art\microphone.py): neutral clay, tinted here for whatever it lies on.
    /// It stands up when Glide is called, and its head turns when the pointer comes. Both can turn back at any moment,
    /// because every position is a picture of its own.
    /// </summary>
    public sealed class LittleMicrophone : FrameworkElement
    {
        private const int Rises = 14, Leans = 10, Cell = 96;
        private static readonly Dictionary<long, BitmapSource[]> Tinted = new Dictionary<long, BitmapSource[]>();
        private static byte[] _clay;

        private static DependencyProperty Property(string name, Type type, object first) { return DependencyProperty.Register(name, type, typeof(LittleMicrophone), new FrameworkPropertyMetadata(first, FrameworkPropertyMetadataOptions.AffectsRender)); }
        public static readonly DependencyProperty InkProperty = Property("Ink", typeof(Brush), Brushes.Black), GroundProperty = Property("Ground", typeof(Brush), Brushes.White);
        public static readonly DependencyProperty StandingProperty = Property("Standing", typeof(double), 1.0), TurnedProperty = Property("Turned", typeof(double), 0.0);

        /// <summary>The colour of the words beside it, and of what it lies on.</summary>
        public Brush Ink { get { return (Brush)GetValue(InkProperty); } set { SetValue(InkProperty, value); } }
        public Brush Ground { get { return (Brush)GetValue(GroundProperty); } set { SetValue(GroundProperty, value); } }
        /// <summary>From lying on its back (0) to standing (1).</summary>
        public double Standing { get { return (double)GetValue(StandingProperty); } set { SetValue(StandingProperty, value); } }
        /// <summary>How far the head has turned to the pointer.</summary>
        public double Turned { get { return (double)GetValue(TurnedProperty); } set { SetValue(TurnedProperty, value); } }

        public LittleMicrophone()
        {
            IsHitTestVisible = false;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            bool listens = false;
            Loaded += delegate
            {
                if (listens) return;
                DependencyObject up = this;
                while (up != null && !(up is ButtonBase)) up = VisualTreeHelper.GetParent(up);
                var button = up as ButtonBase;
                if (button == null) return;
                listens = true;
                button.MouseEnter += delegate { Turn(true); };
                button.MouseLeave += delegate { Turn(false); };
            };
        }

        /// <summary>Notices the pointer, and turns back faster than it came.</summary>
        public void Turn(bool toPointer) { Move(TurnedProperty, toPointer ? 1 : 0, toPointer ? 150 : 100); }

        /// <summary>Glide has been called.</summary>
        public void StandUp()
        {
            BeginAnimation(StandingProperty, null);
            Standing = 1;
            if (SystemParameters.ClientAreaAnimation) BeginAnimation(StandingProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        private void Move(DependencyProperty what, double to, int ms)
        {
            // Whoever wants a still screen sees the highlight behind it, and that is enough.
            if (!SystemParameters.ClientAreaAnimation) return;
            BeginAnimation(what, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        protected override void OnRender(DrawingContext d)
        {
            int at = Standing < 1 ? (int)Math.Round(Math.Max(0, Standing) * (Rises - 1)) : Rises - 1 + (int)Math.Round(Math.Max(0, Math.Min(1, Turned)) * Leans);
            d.DrawImage(Pictures(ColorOf(Ink), ColorOf(Ground))[at], new Rect(RenderSize));
        }

        private static Color ColorOf(Brush b) { var s = b as SolidColorBrush; return s == null ? Colors.Black : s.Color; }
        private static Color Mix(Color a, Color b, double t) { return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t)); }
        private static double Light(Color c) { return .2126 * c.R + .7152 * c.G + .0722 * c.B; }

        private static BitmapSource[] Pictures(Color ink, Color ground)
        {
            long key = (ink.R * 65536L + ink.G * 256 + ink.B) * 16777216 + ground.R * 65536 + ground.G * 256 + ground.B;
            BitmapSource[] all;
            if (Tinted.TryGetValue(key, out all)) return all;
            const int count = Rises + Leans, stride = count * Cell * 4;
            if (_clay == null)
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Microphone.png"))
                {
                    var clay = new FormatConvertedBitmap(BitmapFrame.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
                    var read = new byte[stride * Cell];
                    clay.CopyPixels(read, stride, 0);
                    _clay = read;
                }
            // Dark on a light ground, the light side comes nearer to the ground. Light on a dark one, the shadows do.
            bool dark = Light(ink) < Light(ground), flat = SystemParameters.HighContrast;
            Color shade = flat || dark ? ink : Mix(ink, ground, .46), lit = flat ? ink : dark ? Mix(ink, ground, .5) : Mix(ink, Colors.White, .6);
            all = new BitmapSource[count];
            for (int n = 0; n < count; n++)
            {
                var px = new byte[Cell * Cell * 4];
                for (int y = 0; y < Cell; y++)
                    for (int x = 0; x < Cell; x++)
                    {
                        int from = y * stride + (n * Cell + x) * 4, to = (y * Cell + x) * 4, a = _clay[from + 3];
                        double t = Math.Max(0, Math.Min(1, (_clay[from + 1] / 255.0 - .32) / .5));
                        Color c = Mix(shade, lit, t * t * (3 - 2 * t));
                        px[to] = (byte)(c.B * a / 255); px[to + 1] = (byte)(c.G * a / 255); px[to + 2] = (byte)(c.R * a / 255); px[to + 3] = (byte)a;
                    }
                all[n] = BitmapSource.Create(Cell, Cell, 96, 96, PixelFormats.Pbgra32, null, px, Cell * 4);
                all[n].Freeze();
            }
            return Tinted[key] = all;
        }
    }
}