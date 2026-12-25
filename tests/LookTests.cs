using System;
using System.Drawing;
using System.Linq;
using System.Windows;
using Glide.App;
using Glide.Core;
using Point = System.Windows.Point;

namespace Glide.Tests
{
    /// <summary>How the paint moves and what it looks like. All of it without a window.</summary>
    [Suite]
    public static class LookTests
    {
        private static readonly Rect Rest = new Rect(604, 640, 72, 8);
        private static readonly Picture Words = new Picture { Pixels = Enumerable.Repeat((byte)255, 100 * 20 * 4).ToArray(), Width = 100, Height = 20 };
        private static readonly Point Away = new Point(200, 200);

        private static Life AtRest(bool calm = false)
        {
            var life = new Life { Calm = calm };
            life.Begin(1280, 720, 1, Rest, Away);
            life.Show(new Pose { At = Rest, Dense = true, Key = "rest" }, null);
            Run(life, 1);
            return life;
        }

        private static float[] Run(Life life, double seconds, double level = 0, Point? pointer = null, Action<float[]> each = null)
        {
            var c = new float[Layer.Numbers];
            for (int i = 0; i < seconds * 60; i++) { life.Step(1 / 60.0, pointer ?? Away, level, c); if (each != null) each(c); }
            return c;
        }

        private static Pose Listening() { return new Pose { At = new Rect(582, 8, 116, 44), Listens = true, Hangs = true, Key = "signs", Words = Words }; }

        public static void AtRestNothingIsPainted()
        {
            Life life = AtRest();
            Check.That(life.IsStill, "comes to rest");
            Check.That(!life.Follows && !life.Notices, "and does not look for the pointer");
            double[] at = life.Of(false);
            Check.That(Math.Abs(at[0] - 640) < .1 && Math.Abs(at[1] - 644) < .1 && Math.Abs(at[2] - 72) < .1, "in its place");
        }

        /// <summary>No words are written while somebody speaks, so this is how they know that they are heard.</summary>
        public static void TheEdgeFollowsTheVoice()
        {
            Life life = AtRest();
            life.Show(Listening(), null);
            Check.That(Math.Abs(Run(life, 1.2)[84]) < .1, "calm while it is quiet");
            float[] c = Run(life, .3, .5);
            Check.That(c[84] > 8, "it swells at once: " + c[84]);
            Check.That(Math.Abs(c[10] - 58) < .6 && Math.Abs(c[8] - 640) < .6, "and stays as small as it is, in its place");
            Check.That(Math.Abs(Run(life, .6)[84]) < .1, "and is calm again right after the last word");
        }

        /// <summary>If Glide is at the upper edge of the screen, what grows there grows downwards, and so does the voice.</summary>
        public static void AtTheTopTheUpperEdgeStays()
        {
            var life = new Life();
            life.Begin(1280, 720, 1, new Rect(604, 3, 72, 6), Away);
            life.Show(new Pose { At = new Rect(604, 3, 72, 6), Dense = true, Hangs = true, Key = "rest" }, null);
            Run(life, 1);
            Func<double, Pose> says = height => new Pose { At = new Rect(470, 8, 340, height), Listens = true, Hangs = true, Key = "words", Words = Words };
            life.Show(says(57), null);
            Run(life, 1.2);
            life.Show(says(113), null);
            float[] loud = Run(life, 1, .8, null, c =>
            {
                Check.That(Math.Abs(c[9] - c[11] - 8) < .3, "the upper edge is at " + (c[9] - c[11]));
                Check.That(Math.Abs(c[69] - 8) <= 1, "and so are the words that are there already: " + c[69]);
            });
            using (var layer = new Layer(IntPtr.Zero, 1280, 720, Stage.Shader(), false))
            {
                Func<float[], bool, int> edge = (c, lower) => { layer.Draw(c); using (Bitmap b = layer.Read()) return Enumerable.Range(0, 160).Where(y => Enumerable.Range(0, 30).Any(i => b.GetPixel(500 + i * 9, y).A > 250)).Select(y => lower ? y : -y).Max(); };
                Check.That(edge(loud, true) > 121 + 6, "the voice moves the lower edge: " + edge(loud, true));
                Check.Equal(edge(Run(life, 2), false), edge(loud, false), "and leaves the upper one alone");
                Check.That(Math.Abs(edge(Run(life, .1), true) - 121) < 3, "which lies still when it is quiet");
            }
        }

        /// <summary>At the lower edge everything is the other way round: it grows upwards, and the signs stay where they are.</summary>
        public static void AtTheBottomTheLowerEdgeStays()
        {
            var life = new Life();
            var rest = new Rect(604, 663, 72, 6);
            life.Begin(1280, 720, 1, rest, Away);
            life.Show(new Pose { At = rest, Dense = true, Key = "rest" }, null);
            Run(life, 1);
            Func<double, Pose> says = height => new Pose { At = new Rect(470, 664 - height, 340, height), Listens = true, Key = "words", Words = Words };
            life.Show(says(57), null);
            Run(life, 1.2);
            life.Show(says(113), null);
            float[] loud = Run(life, 1, .8, null, c =>
            {
                Check.That(Math.Abs(c[9] + c[11] - 664) < .3, "the lower edge is at " + (c[9] + c[11]));
                Check.That(Math.Abs(c[69] + 20 - 664) <= 1, "and so are the signs: " + c[69]);
            });
            using (var layer = new Layer(IntPtr.Zero, 1280, 720, Stage.Shader(), false))
            {
                Func<float[], bool, int> edge = (c, lower) => { layer.Draw(c); using (Bitmap b = layer.Read()) return Enumerable.Range(500, 200).Where(y => Enumerable.Range(0, 30).Any(i => b.GetPixel(500 + i * 9, y).A > 250)).Select(y => lower ? y : -y).Max(); };
                Check.That(-edge(loud, false) < 551 - 6, "the voice moves the upper edge: " + -edge(loud, false));
                Check.Equal(edge(Run(life, 2), true), edge(loud, true), "and leaves the lower one alone");
            }
        }

        public static void WordsWaitUntilThereIsRoom()
        {
            Life life = AtRest();
            life.Show(new Pose { At = new Rect(440, 560, 400, 90), Key = "answer", Words = Words }, null);
            bool seen = false;
            Run(life, 1.5, 0, null, c =>
            {
                double[] at = life.Of(false);
                if (at[4] > .02) { seen = true; Check.That(at[2] > 400 * .9 && at[3] > 90 * .9, "words show in a body of " + at[2] + " x " + at[3]); }
            });
            Check.That(seen && life.Of(false)[4] > .99, "then they are there");
        }

        public static void APartOfItGoesAlongWithThePointerAndComesBack()
        {
            Life life = AtRest();
            var home = new Pose { At = new Rect(582, 622, 116, 44), Key = "signs", Words = Words };
            life.Show(home, new Pose { At = new Rect(0, 0, 140, 42), Follows = true, Key = "Looking", Words = Words });
            Run(life, 1.5);
            double[] at = life.Of(true);
            Check.That(life.Follows && Math.Abs(at[0] - (200 + 34 + 70)) < 2 && Math.Abs(at[1] - 254) < 2, "next to the pointer: " + at[0] + ", " + at[1]);
            var corner = new Point(1270, 712);
            Run(life, 2, 0, corner);
            at = life.Of(true);
            Check.That(at[0] + 70 <= 1280 && at[1] + 21 <= 720, "stays on the screen");
            life.Show(home, null);
            Run(life, 1.5, 0, corner);
            Check.That(!life.Follows && life.Of(true)[5] < .02 && life.IsStill, "one body again, and it rests");
        }

        public static void ADropRunsToTheTargetAndBecomesItsOutline()
        {
            Life life = AtRest();
            life.Show(new Pose { At = new Rect(582, 622, 116, 44), Key = "signs", Words = Words }, new Pose { At = new Rect(0, 0, 140, 42), Follows = true, Key = "Looking", Words = Words });
            Run(life, 1.5);
            life.Aim(new Rect(900, 100, 120, 40));
            bool drop = false, early = false;
            float[] end = Run(life, 1.2, 0, null, c => { double left = Math.Abs(c[48] - 960) + Math.Abs(c[49] - 120); if (c[50] > 5) { drop = true; early |= left > 200 && c[66] > .05; } });
            Check.That(drop && !early, "first the drop, then the outline");
            Check.That(end[66] > .99 && Math.Abs(end[60] - 960) < .5 && Math.Abs(end[62] - 66) < .5 && Math.Abs(end[63] - 26) < .5, "around the whole button, with some room");
            Check.That(end[50] < .1, "the drop has gone into it");
            life.Aim(null);
            Check.That(Run(life, 1)[66] < .01, "and it goes away");
        }

        public static void WhoeverWantsNoMovementGetsNone()
        {
            Life life = AtRest(true);
            life.Show(new Pose { At = new Rect(440, 560, 400, 90), Key = "answer", Words = Words }, new Pose { At = new Rect(0, 0, 140, 42), Follows = true, Key = "Looking", Words = Words });
            life.Aim(new Rect(900, 100, 120, 40));
            float[] c = Run(life, 1 / 60.0, 1);
            double[] at = life.Of(false);
            Check.That(at[2] == 400 && at[3] == 90 && at[4] > .99, "home is there at once");
            Check.That(Math.Abs(life.Of(true)[0] - 304) < .01 && c[66] == 1 && c[50] == 0, "the part at the pointer and the outline as well");
            Check.That(life.IsStill, "and nothing moves");
        }

        public static void ItLeavesAltogether()
        {
            Life life = AtRest();
            life.Show(Listening(), null);
            Run(life, 1);
            life.Leave();
            Run(life, .8);
            Check.That(life.IsGone, "gone");
            life.Show(Listening(), null);
            Run(life, .5);
            Check.That(!life.IsGone && life.Of(false)[5] > .9, "and back");
        }

        /// <summary>The real program for the graphics card, done by the processor here so that it runs on any PC.</summary>
        public static void ThePaintIsBlueWithWordsOnItAndClearAround()
        {
            using (var layer = new Layer(IntPtr.Zero, 1280, 720, Stage.Shader(), false))
            {
                Life life = AtRest();
                life.Show(new Pose { At = new Rect(440, 560, 400, 90), Key = "answer", Words = Words }, null);
                layer.SetWords(0, Words.Pixels, Words.Width, Words.Height);
                layer.Draw(Run(life, 1.5), null, life.Flecks, life.FleckCount);
                using (Bitmap b = layer.Read())
                {
                    Color body = b.GetPixel(800, 600), words = b.GetPixel(640, 640), far = b.GetPixel(300, 300);
                    double rim = Seen(b, new Rectangle(560, 550, 160, 4)), further = Seen(b, new Rectangle(560, 540, 160, 4));
                    Check.That(body.A == 255 && body.B > 200 && body.B > body.R + 40, "the body is blue: " + body);
                    Check.That(words.R > 250 && words.G > 250, "the words are on it: " + words);
                    Check.Equal(0, (int)far.A, "nothing far away from it");
                    Check.That(rim > .04 && rim < .8 && further < rim / 3, "haze around it that gets thinner: " + rim + ", " + further);
                }
            }
        }

        /// <summary>How much of a part of the picture is covered, from 0 to 1.</summary>
        private static double Seen(Bitmap b, Rectangle part)
        {
            double sum = 0;
            for (int y = part.Top; y < part.Bottom; y++) for (int x = part.Left; x < part.Right; x++) sum += b.GetPixel(x, y).A;
            return sum / 255 / (part.Width * part.Height);
        }

        /// <summary>By how much two pictures differ on average, in shades out of 255.</summary>
        private static double Differ(Bitmap a, Bitmap b, Rectangle part)
        {
            double sum = 0;
            for (int y = part.Top; y < part.Bottom; y++)
                for (int x = part.Left; x < part.Right; x++)
                {
                    Color p = a.GetPixel(x, y), q = b.GetPixel(x, y);
                    sum += (Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B) + Math.Abs(p.A - q.A)) / 4.0;
                }
            return sum / (part.Width * part.Height);
        }

        private static Bitmap Paint(Layer layer, Life life, double seconds)
        {
            layer.Draw(Run(life, seconds), null, life.Flecks, life.FleckCount);
            return layer.Read();
        }

        /// <summary>The grain, the shade and the haze are never at rest while there is something to see, but nothing in them may flicker.</summary>
        public static void ThePaintLives()
        {
            Rectangle inside = new Rectangle(460, 575, 100, 60), haze = new Rectangle(460, 547, 300, 11);
            using (var layer = new Layer(IntPtr.Zero, 1280, 720, Stage.Shader(), false))
            {
                Life life = AtRest();
                Check.That(!life.Lives, "the small dot at rest costs nothing");
                life.Show(new Pose { At = new Rect(440, 560, 400, 90), Key = "answer", Words = Words }, null);
                using (Bitmap a = Paint(layer, life, 4), next = Paint(layer, life, 1 / 60.0), later = Paint(layer, life, 1))
                {
                    Check.That(life.IsStill && life.Lives, "the body has come to rest, the paint in it has not");
                    double step = Differ(a, next, inside), drift = Differ(a, later, inside), stepHaze = Differ(a, next, haze), driftHaze = Differ(a, later, haze);
                    Check.That(drift > 1.2 && driftHaze > 4, "after a second it looks different: " + drift + ", " + driftHaze);
                    Check.That(step < 1.8 && stepHaze < driftHaze / 3, "from one picture to the next there is hardly a change: " + step + ", " + stepHaze);
                }
            }
        }

        /// <summary>Between the bar and the part at the pointer nothing is painted, so a change on the screen there is seen at once.</summary>
        public static void OnlyWhatIsThereIsPainted()
        {
            using (var layer = new Layer(IntPtr.Zero, 1280, 720, Stage.Shader(), false))
            {
                Life life = AtRest();
                life.Show(Listening(), new Pose { At = new Rect(0, 0, 140, 42), Follows = true, Key = "Looking", Words = Words });
                float[] c = Run(life, 3, 0, new Point(200, 500));
                Check.Equal(2, life.Parts.Count, "two parts");
                Check.That(life.Parts.Sum(p => p.Width * p.Height) * 4 < (c[2] - c[0]) * (c[3] - c[1]), "that are far smaller than everything around them");
                layer.Draw(c, null, life.Flecks, life.FleckCount);
                Bitmap whole = layer.Read();
                layer.Draw(c, null, life.Flecks, life.FleckCount, life.Parts);
                using (whole) using (Bitmap parts = layer.Read()) Check.Equal(0.0, Differ(whole, parts, new Rectangle(0, 0, 1280, 720)), "and nothing is missing");
                var ours = new PaintedArea(life.Parts.Select(p => new RectI(p.X, p.Y, p.Width, p.Height)).ToArray(), 4);
                RectI one = life.Parts[0], two = life.Parts[1];
                Check.That(ours.Covers(one.X, one.Y, one.Right, one.Bottom) && ours.Covers(two.X, two.Y, two.Right, two.Bottom), "its own paint is known");
                Check.That(!ours.Covers(400, 250, 420, 270) && !ours.Covers((int)c[0], (int)c[1], (int)c[2], (int)c[3]), "a change between them is not taken for it");
                Run(life, 2, 0, new Point(640, 40));
                Check.Equal(1, life.Parts.Count, "what touches is painted in one go");
            }
        }

        public static void WhoeverWantsNoMovementGetsStillPaint()
        {
            using (var layer = new Layer(IntPtr.Zero, 1280, 720, Stage.Shader(), false))
            {
                Life life = AtRest(true);
                life.Show(new Pose { At = new Rect(440, 560, 400, 90), Key = "answer", Words = Words }, null);
                using (Bitmap a = Paint(layer, life, .5), later = Paint(layer, life, 1))
                {
                    Check.That(!life.Lives && life.FleckCount > 1000, "the haze is there, and nothing has to be painted again");
                    Check.Equal(0.0, Differ(a, later, new Rectangle(400, 530, 480, 150)), "nothing in it moves");
                }
            }
        }

        /// <summary>The haze belongs to the size a body has now, not to the one it had before, and also if nothing is painted afterwards.</summary>
        public static void ASmallerBodyKeepsNoHazeOfALargerOne()
        {
            var rest = new Pose { At = Rest, Dense = true, Key = "rest" };
            foreach (bool calm in new[] { false, true })
            {
                Life fresh = AtRest(calm), used = AtRest(calm);
                fresh.Show(rest, null);
                Run(fresh, 3);
                used.Show(new Pose { At = new Rect(440, 300, 400, 300), Key = "answer", Words = Words }, null);
                Run(used, 3);
                int large = used.FleckCount;
                used.Show(rest, null);
                // As on the screen: painted until it is still, and then no more.
                int steps = 0;
                do { Run(used, 1 / 60.0); steps++; } while (!used.IsStill && steps < 300);
                Check.That(used.IsStill && !used.Lives && steps < 120, "it comes to rest soon: " + steps + " steps");
                Check.That(large > 500 && used.FleckCount == 0 && fresh.FleckCount == 0, "calm " + calm + ": from " + large + " to " + used.FleckCount + ", and a new one has " + fresh.FleckCount);
            }
        }

        /// <summary>Without a graphics card every picture costs the processor something, and Glide listens for hours.</summary>
        public static void WithoutAGraphicsCardThePaintRests()
        {
            using (var layer = new Layer(IntPtr.Zero, 64, 64, Stage.Shader(), false)) Check.That(layer.ByProcessor, "it is known who paints");
            Life life = AtRest();
            life.Thrifty = true;
            life.Show(Listening(), null);
            Run(life, 3);
            Check.That(life.IsStill && !life.Lives && life.FleckCount > 500, "the haze is there, and nothing has to be painted again");
        }

        /// <summary>Neither a loud voice nor a quick movement may blow the haze away or leave a second outline standing in the air.</summary>
        public static void TheHazeStaysWithItsBody()
        {
            Life life = AtRest();
            life.Show(Listening(), new Pose { At = new Rect(0, 0, 140, 42), Follows = true, Key = "Looking", Words = Words });
            Run(life, 2, 0, new Point(200, 300));
            double most = 0;
            int least = int.MaxValue;
            Run(life, 1.5, .9, new Point(900, 500), c =>
            {
                double[] at = life.Of(true);
                int n = 0;
                for (int i = 0; i < life.FleckCount; i++)
                {
                    if (life.Flecks[4 * i + 2] > 0) continue;
                    n++;
                    double x = Math.Max(0, Math.Abs(life.Flecks[4 * i] - at[0]) - at[2] / 2), y = Math.Max(0, Math.Abs(life.Flecks[4 * i + 1] - at[1]) - at[3] / 2);
                    most = Math.Max(most, Math.Sqrt(x * x + y * y));
                }
                least = Math.Min(least, n);
            });
            Check.That(most < 40, "none is further away than " + most);
            Check.That(least > 500, "and none of the haze is lost on the way: " + least);
        }
    }
}
