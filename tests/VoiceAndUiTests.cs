using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Glide.App;
using Glide.Core;

namespace Glide.Tests
{
    /// <summary>Sound that was made beforehand, in place of the microphone.</summary>
    public sealed class Recording : ISound
    {
        private readonly float[] _samples;
        private int _at;
        /// <summary>Called before each piece, with the position in milliseconds.</summary>
        public Action<int> Before = ms => { };
        public Recording(float[] samples) { _samples = samples; }

        public bool Read(float[] piece)
        {
            Before(_at / 16);
            if (_at + piece.Length > _samples.Length) return false;
            Array.Copy(_samples, _at, piece, 0, piece.Length);
            _at += piece.Length;
            return true;
        }

        public int Arrived { get { return _at / SpeechDetector.Piece; } }
        public void Dispose() { }
    }

    /// <summary>A quiet room at the speed of a real microphone, in which something is said now and then.</summary>
    public sealed class Room
    {
        private readonly object _gate = new object();
        private float[] _saying = new float[0];
        private int _at;
        public int Opened;

        public void Say(float[] sound) { lock (_gate) { _saying = sound; _at = 0; } }
        public ISound Open() { Interlocked.Increment(ref Opened); return new Ear { Room = this }; }

        private sealed class Ear : ISound
        {
            public Room Room;
            private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
            private readonly Random _noise = new Random(3);
            private long _given;

            public bool Read(float[] piece)
            {
                _given += piece.Length;
                int wait = (int)(_given * 1000 / SpeechEngine.Rate - _clock.ElapsedMilliseconds);
                if (wait > 0) Thread.Sleep(wait);
                lock (Room._gate)
                    for (int i = 0; i < piece.Length; i++) piece[i] = (float)((_noise.NextDouble() * 2 - 1) * 0.001) + (Room._at < Room._saying.Length ? Room._saying[Room._at++] : 0);
                return true;
            }

            public int Arrived { get { return (int)(_clock.ElapsedMilliseconds * 16 / SpeechDetector.Piece); } }
            public void Dispose() { }
        }
    }

    /// <summary>
    /// The real speech engine with speech made by Windows itself. The microphone is never opened. Skipped if the engine
    /// has not been downloaded. GLIDE_SPEECH can name another folder with it.
    /// </summary>
    [Suite(Parts = 4)]
    public static class VoiceTests
    {
        private static SpeechEngine _engine;
        private static readonly object Gate = new object();

        internal static string Folder()
        {
            string folder = Environment.GetEnvironmentVariable("GLIDE_SPEECH") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Glide", "speech");
            if (!SpeechFiles.AreIn(folder)) throw new SkipException("the speech engine is not on this PC");
            return folder;
        }

        private static SpeechEngine Engine() { lock (Gate) return _engine ?? (_engine = new SpeechEngine(Folder())); }

        private static void Finish() { if (_engine != null) _engine.Dispose(); }

        private static readonly object Mouth = new object();

        /// <summary>One sentence at a time: the voice of Windows brings the whole program down if two threads speak at once.</summary>
        internal static float[] Speak(string text) { lock (Mouth) return SpeakAlone(text); }

        private static float[] SpeakAlone(string text)
        {
            using (var wave = new MemoryStream())
            using (var voice = new SpeechSynthesizer())
            {
                if (!voice.GetInstalledVoices().Any(v => v.Enabled)) throw new SkipException("no voice on this PC");
                voice.SetOutputToAudioStream(wave, new SpeechAudioFormatInfo(SpeechEngine.Rate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                voice.Speak(text);
                var bytes = wave.ToArray();
                return Enumerable.Range(0, bytes.Length / 2).Select(i => BitConverter.ToInt16(bytes, i * 2) / 32768f).ToArray();
            }
        }

        /// <summary>A quiet room. Total silence would mean that the microphone is muted.</summary>
        internal static float[] Quiet(double seconds, double loud = 0.001)
        {
            var r = new Random(7);
            return Enumerable.Range(0, (int)(seconds * SpeechEngine.Rate)).Select(i => (float)((r.NextDouble() * 2 - 1) * loud)).ToArray();
        }

        internal static float[] Join(params float[][] parts) { return parts.SelectMany(p => p).ToArray(); }

        private sealed class Heard
        {
            public readonly List<string> Said = new List<string>(), SoFar = new List<string>();
            public string Problem;
            public Dictation Dictation;
        }

        private static Heard Listen(float[] sound, bool held = false, bool staysOn = false, Action<Dictation, int> meanwhile = null)
        {
            SpeechEngine engine = Engine();
            var h = new Heard();
            using (var ended = new ManualResetEventSlim())
            {
                var recording = new Recording(sound);
                h.Dictation = new Dictation(() => engine, () => recording) { StaysOn = staysOn };
                if (meanwhile != null) recording.Before = ms => meanwhile(h.Dictation, ms);
                h.Dictation.Heard += s => h.SoFar.Add(s);
                h.Dictation.Said += t => h.Said.Add(t.Text);
                h.Dictation.Ended += p => { h.Problem = p; ended.Set(); };
                h.Dictation.Start(held);
                Check.That(ended.Wait(30000), "listening ends");
                Check.That(!h.Dictation.IsListening, "and the microphone is closed");
            }
            return h;
        }

        private static string Plain(string s) { return Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9 ]", ""); }

        public static void WritesDownWhatIsSaid()
        {
            foreach (string s in new[] { "Open the calendar and show me next week.", "Send a message to my sister that I will be ten minutes late.", "Search for flights from Chennai to Mumbai.", "Scroll down and open the second result." })
            {
                Heard h = Listen(Join(Quiet(0.6), Speak(s), Quiet(4)));
                Check.Equal(null, h.Problem, "no problem");
                Check.Equal(Plain(s).Replace("ten", "10"), Plain(h.Said.Single()).Replace("ten", "10"), "word for word");
                Check.That(h.SoFar.Count > 1, "words appear while the user is still speaking");
            }
        }

        public static void InventsNothing()
        {
            var r = new Random(3);
            var sounds = new Dictionary<string, float[]>
            {
                { "a quiet room", Quiet(9) }, { "a loud fan", Quiet(9, 0.2) },
                { "a hum", Enumerable.Range(0, 9 * SpeechEngine.Rate).Select(i => (float)(0.3 * Math.Sin(i * 2 * Math.PI * 120 / SpeechEngine.Rate))).ToArray() },
                { "typing", Enumerable.Range(0, 9 * SpeechEngine.Rate).Select(i => (float)(i % 2900 < 120 ? (r.NextDouble() - 0.5) * 0.8 : (r.NextDouble() - 0.5) * 0.002)).ToArray() }
            };
            foreach (var s in sounds)
            {
                Heard h = Listen(s.Value);
                Check.Equal("", string.Join("|", h.Said), s.Key);
                Check.Equal("I didn\u2019t hear any words.", h.Problem, s.Key);
            }
            Check.Contains("sends no sound at all", Listen(new float[9 * SpeechEngine.Rate]).Problem, "a muted microphone is named as such");
        }

        /// <summary>Glide listens as soon as it is started. Nobody has to say something at once, and nobody is told off for being quiet.</summary>
        public static void WhoeverHasJustStartedItMayTakeTheirTime()
        {
            int settled = 0;
            Action<Dictation, int> patient = (d, ms) => { if (ms == 0) { d.Patient = true; d.MoreMs = 5000; d.Settled += () => settled++; } };
            Heard h = Listen(Join(Quiet(11), Speak("Open the settings."), Quiet(8)), false, false, patient);
            Check.Equal("open the settings/1/", string.Join("|", h.Said.Select(Plain)) + "/" + settled + "/" + h.Problem, "eleven seconds later");
            h = Listen(Quiet(20), false, false, patient);
            Check.Equal("0/2/", h.Said.Count + "/" + settled + "/" + h.Problem, "it closes by itself, without a complaint");
            Check.Contains("sends no sound at all", Listen(new float[9 * SpeechEngine.Rate], false, false, patient).Problem, "but a muted microphone is worth a word");
            Check.Equal(null, Listen(Quiet(6), false, false, (d, ms) => { if (ms > 2000) d.Stop(); }).Problem, "whoever switches it off knows that they said nothing");
        }

        public static void APauseEndsAnInstructionAndTheNextMayFollow()
        {
            Heard h = Listen(Join(Quiet(0.5), Speak("Open the settings."), Quiet(1.6), Speak("Now close them again."), Quiet(4)));
            Check.Equal("open the settings|now close them again", string.Join("|", h.Said.Select(Plain)), "two instructions without pressing anything in between");
        }

        /// <summary>
        /// From a run with the installed app: the microphone is still open for a moment after an instruction. Asking to
        /// speak just then closed it, and the next instruction was lost.
        /// </summary>
        public static void WhoeverAsksAgainRightAwayIsHeard()
        {
            float[] first = Join(Quiet(0.5), Speak("Open the settings."));
            int again = first.Length / 16 + 2200;
            bool asked = false;
            Heard h = Listen(Join(first, Quiet(6), Speak("Now close them again."), Quiet(4)), false, false, (d, ms) => { if (!asked && ms > again) { asked = true; Check.That(d.Start(false), "still open"); } });
            Check.Equal("open the settings|now close them again", string.Join("|", h.Said.Select(Plain)), "both, although the second one takes its time");

            // And while the last instruction is still being written down.
            SpeechEngine engine = Engine();
            var said = new List<string>();
            int ends = 0;
            using (var ended = new ManualResetEventSlim())
            {
                var one = new Recording(first);
                var sounds = new Queue<ISound>(new ISound[] { one, new Recording(Join(Quiet(0.5), Speak("Now close them again."), Quiet(4))) });
                var d = new Dictation(() => engine, () => { lock (sounds) return sounds.Dequeue(); });
                one.Before = ms => { if (ms > first.Length / 16 - 60) { one.Before = x => { }; d.Stop(); d.Start(false); } };
                d.Said += t => { lock (said) said.Add(Plain(t.Text)); };
                d.Ended += p => { Interlocked.Increment(ref ends); ended.Set(); };
                d.Start(true);
                Check.That(ended.Wait(30000), "listening ends");
                Thread.Sleep(100);
                Check.Equal("now close them again|open the settings/1", string.Join("|", said.OrderBy(s => s)) + "/" + ends, "both, and the end is only told once");
            }
        }

        /// <summary>What the PC plays, as Windows tells it.</summary>
        private sealed class Player : ISurroundings
        {
            public float[] Sound = new float[0];
            public Func<bool> Others = () => false;
            private int _piece;
            public float Playing()
            {
                int from = _piece++ * SpeechDetector.Piece;
                float loud = 0;
                for (int i = from; i < from + SpeechDetector.Piece && i < Sound.Length; i++) loud = Math.Max(loud, Math.Abs(Sound[i]));
                return loud;
            }
            public bool OthersListen() { return Others(); }
            /// <summary>Whether Windows hands out what is played. If not, only its loudness is known.</summary>
            public bool Hides;
            private readonly EchoCanceller _canceller = new EchoCanceller();
            private int _cleaned;
            public bool Clean(float[] heard, int waiting)
            {
                var same = new float[heard.Length];
                for (int i = 0; i < same.Length && _cleaned + i < Sound.Length; i++) same[i] = Sound[_cleaned + i];
                _cleaned += same.Length;
                return Hides || _canceller.Clean(heard, same);
            }
            public void Dispose() { }
        }

        /// <summary>What a microphone hears of it: later, more quietly, and with the walls.</summary>
        private static float[] FromLoudspeakers(float[] sound, double gain, int lateMs)
        {
            var heard = new float[sound.Length];
            var r = new Random(5);
            var walls = Enumerable.Range(0, 40).Select(i => { double t = r.NextDouble() * 0.35; return new { At = (int)((lateMs / 1000.0 + t) * SpeechEngine.Rate), Gain = (float)(gain * 0.3 * (r.NextDouble() * 2 - 1) * Math.Exp(-t * 11)) }; }).ToList();
            walls.Add(new { At = lateMs * 16, Gain = (float)gain });
            foreach (var w in walls) for (int i = w.At; i < heard.Length; i++) heard[i] += w.Gain * sound[i - w.At];
            return heard;
        }

        private static float[] Mix(float[] a, float[] b, double at) { var all = (float[])a.Clone(); int from = (int)(at * SpeechEngine.Rate); for (int i = 0; i < b.Length && from + i < all.Length; i++) all[from + i] += b[i]; return all; }

        private static string AllSaid(float[] sound, Func<bool> keepOpen, ISurroundings around, Action<Transcript> each = null)
        {
            SpeechEngine engine = Engine();
            var said = new List<string>();
            using (var ended = new ManualResetEventSlim())
            {
                var d = new Dictation(() => engine, () => new Recording(sound)) { KeepOpen = keepOpen, LookAround = () => around };
                d.Heard += s => { };
                d.Said += t => { said.Add(Plain(t.Text)); if (each != null) each(t); };
                d.Ended += p => ended.Set();
                d.Start(false);
                Check.That(ended.Wait(30000), "listening ends");
            }
            return string.Join("|", said);
        }

        /// <summary>One click, then one instruction after the other, however long each takes.</summary>
        public static void TheMicrophoneStaysOpenWhileTheTaskRuns()
        {
            float[] sound = Join(Quiet(0.5), Speak("Open the settings."), Quiet(12), Speak("Now close them again."), Quiet(8));
            var unasked = new List<bool>();
            Check.Equal("open the settings|now close them again", AllSaid(sound, () => true, new Player(), t => unasked.Add(t.Unasked)), "twelve seconds later");
            Check.Equal("False,True", string.Join(",", unasked), "only the first one was asked for");
            Check.Equal("open the settings", AllSaid(sound, () => false, new Player()), "closed after a moment if nothing is going on");
        }

        public static void AFilmGivesNoInstructions()
        {
            float[] first = Join(Quiet(0.5), Speak("Play the film."), Quiet(1.5));
            float[] film = Speak("Welcome back. Today we look at five small apartments, and the last one is only nine square metres. Open the door and close the window, because the kitchen is where the clever ideas are. Send me your own ideas and delete nothing.");
            float[] played = Join(Quiet(first.Length / 16000.0, 0), film, Quiet(6, 0));
            float[] room = Mix(FromLoudspeakers(played, 0.25, 90), first, 0).Zip(Quiet(played.Length / 16000.0), (a, b) => a + b).ToArray();
            int said = 0;
            Check.Equal("play the film", AllSaid(room, () => true, new Player { Sound = played }), "nothing of the film");
            Check.Equal("play the film|glide make it full screen", AllSaid(Mix(room, Speak("Glide, make it full screen."), first.Length / 16000.0 + 5), () => true, new Player { Sound = played }, t => { if (t.Unsure) said++; }), "but the user, who talks over it");
            Check.Equal(0, said, "and that is clear, since the film is no longer in it");
        }

        /// <summary>What was said, and how many milliseconds after its beginning Glide had it.</summary>
        private static List<KeyValuePair<string, int>> SaidWhen(float[] sound, ISurroundings around, Action<Dictation, int> meanwhile = null)
        {
            SpeechEngine engine = Engine();
            var said = new List<KeyValuePair<string, int>>();
            int now = 0;
            using (var ended = new ManualResetEventSlim())
            {
                var recording = new Recording(sound);
                var d = new Dictation(() => engine, () => recording) { KeepOpen = () => true, Patient = true, MoreMs = 120000, LookAround = () => around };
                recording.Before = ms => { now = ms; if (meanwhile != null) meanwhile(d, ms); };
                d.Heard += s => { };
                d.Said += t => said.Add(new KeyValuePair<string, int>(Plain(t.Text) + (t.Unsure ? t.Drowned ? " ??" : " ?" : ""), now));
                d.Ended += p => ended.Set();
                d.Start(false);
                Check.That(ended.Wait(60000), "listening ends");
            }
            return said;
        }

        private static float[] _film;
        /// <summary>Half a minute in which somebody is nearly always speaking.</summary>
        private static float[] Film()
        {
            lock (Gate) return _film ?? (_film = Join(Quiet(0.2, 0), Speak("Welcome back. Today we look at five small apartments, and the last one is only nine square metres. Open the door and close the window, because the kitchen is where the clever ideas are. Send me your own ideas and delete nothing."),
                Speak("I told you not to come here. You never listen, do you? There is a car outside, and the driver will not wait for more than ten minutes.")));
        }

        private static void OverTheFilm(double loud, bool hides, string expected)
        {
            float[] film = Film(), first = Speak("Pause the video."), second = Speak("Open the settings.");
            float[] room = Mix(Mix(FromLoudspeakers(film, loud, 90), first, 5), second, 14).Zip(Quiet(film.Length / 16000.0 + 1), (a, b) => a + b).ToArray();
            var said = SaidWhen(room, new Player { Sound = film, Hides = hides });
            string all = string.Join(", ", said.Select(s => s.Key + " at " + s.Value));
            if (expected != null) Check.Equal(expected, string.Join("|", said.Select(s => s.Key)), "both, and nothing of the film");
            Check.Equal(2, said.Count, "both are over although the film goes on: " + all);
            int late = hides ? 2500 : 900;
            Check.That(said[0].Value < 5000 + first.Length / 16 + late && said[1].Value < 14000 + second.Length / 16 + late, "right after the last word: " + all);
        }

        /// <summary>From the first evening with the installed app: with a film playing there was never a pause, so the user had to press the sign for "done" each time.</summary>
        public static void AnInstructionEndsWithTheUserEvenIfTheFilmGoesOn() { OverTheFilm(0.15, false, "pause the video|open the settings"); }
        public static void TheSameWithALoudFilm() { OverTheFilm(0.4, false, "pause the video|open the settings"); }
        /// <summary>Then some of the film gets into the words, but nobody has to press anything.</summary>
        public static void TheSameIfWindowsDoesNotHandOutTheSound() { OverTheFilm(0.1, true, null); }

        /// <summary>Two streams that know nothing of each other: one arrives in bits and with holes, the other one is fetched late or not at all.</summary>
        public static void WhatIsPlayedIsLinedUpWithWhatIsHeard()
        {
            long now = 0;
            var played = new PlayedSound(() => now);
            Func<double, float> wave = s => (float)(0.3 * Math.Sin(s * 2 * Math.PI * 7) + 0.2 * Math.Sin(s * 2 * Math.PI * 1.3));
            Func<double, bool> on = s => s > 1 && s < 4 || s > 5.5;
            var piece = new float[SpeechDetector.Piece];
            double given = 0.02, worst = 0;
            int next = 0;
            for (int ms = 0; ms < 9000; ms++)
            {
                now = ms * 10000L;
                // Windows hands it out every 10 milliseconds, and not at all while nothing is playing.
                if (ms % 10 == 0 && on(ms / 1000.0)) played.Add(Enumerable.Range(0, 160).Select(i => wave((ms + i / 16.0) / 1000)).ToArray(), now);
                // The program is busy for a second, and then fetches everything at once.
                if (ms > 2500 && ms < 3500) continue;
                while (ms / 1000.0 >= given + 0.032)
                {
                    given += 0.032;
                    int waiting = (int)((ms / 1000.0 - given) / 0.032);
                    played.At(piece, waiting);
                    if (++next < 20) continue;
                    for (int i = 0; i < piece.Length; i++)
                    {
                        double at = given - 1 / 60.0 - (piece.Length - i) / 16000.0;
                        if (on(at - 0.03) && on(at + 0.03)) worst = Math.Max(worst, Math.Abs(piece[i] - wave(at)));
                    }
                }
            }
            Check.That(worst < 0.03, "never further off than two milliseconds: " + worst);
        }

        public static void AFilmAloneSaysNothingToGlide()
        {
            foreach (double loud in new[] { 0.1, 0.5 })
                Check.Equal("", string.Join("|", SaidWhen(FromLoudspeakers(Film(), loud, 90), new Player { Sound = Film() }).Select(s => s.Key + " at " + s.Value)), "played at " + loud);
        }
        public static void WordsForAnotherProgramAreNotForGlide()
        {
            float[] sound = Join(Quiet(0.5), Speak("Open the letter."), Quiet(2), Speak("Dear Dana, thank you for the flowers."), Quiet(4));
            Check.Equal("open the letter", AllSaid(sound, () => true, new Player { Others = () => true }), "another program has the microphone now");
        }

        /// <summary>Dozing: what Glide makes of it, and whether it is still dozing at the end.</summary>
        private static string Dozing(float[] sound, ISurroundings around = null, Action<Dictation, int> meanwhile = null, Func<string, bool> anyway = null)
        {
            Dictation d = null;
            var said = SaidWhen(sound, around ?? new Player(), (x, ms) => { if (d == null) { (d = x).OnlyByName = true; if (anyway != null) d.CountsAnyway = anyway; } if (meanwhile != null) meanwhile(x, ms); });
            return string.Join("|", said.Select(s => SpokenCommands.AfterName(s.Key.TrimEnd('?', ' ')) ?? "(" + s.Key + ")")) + (d.OnlyByName ? " dozing" : " awake");
        }

        /// <summary>Said by the user on 25 December: calling it should be enough, without a click.</summary>
        public static void ItsNameWakesIt()
        {
            float[] talk = Speak("Well, I told him that we should write a letter about the garden, because nobody else will."), order = Speak("Open the door and close the window.");
            Check.Equal(" dozing", Dozing(Join(Quiet(0.5), talk, Quiet(1.5), order, Quiet(2), Speak("Stop."), Quiet(3))), "what people say to each other is not for Glide");
            Check.Equal("open the calculator awake", Dozing(Join(Quiet(0.5), talk, Quiet(1.5), Speak("Hey Glide, open the calculator."), Quiet(3))), "called and told in one go");
            Check.Equal("|(open the settings)|(now close them again) awake", Dozing(Join(Quiet(12), Speak("Glide."), Quiet(2.5), Speak("Open the settings."), Quiet(2), Speak("Now close them again."), Quiet(3))), "only called: then everything counts again");
            Check.Equal("(stop it) dozing", Dozing(Join(Quiet(0.5), order, Quiet(1), Speak("Stop it."), Quiet(1.5), order, Quiet(3)), null, null, s => SpokenCommands.In(s) == SpokenCommand.Stop), "\u201Cstop\u201D needs no name during a task, and what is said afterwards is still not for Glide");
        }

        /// <summary>Many voices at once, as from next door: it sounds like somebody speaking, but there are no words in it.</summary>
        private static float[] Murmur(double seconds)
        {
            float[] film = Film();
            return Enumerable.Range(0, (int)(seconds * SpeechEngine.Rate)).Select(i => Enumerable.Range(0, 8).Sum(k => film[(2 * film.Length - i % film.Length - k * 50021 % film.Length) % film.Length]) * 0.12f).ToArray();
        }

        /// <summary>From real use: it waited for up to two and a half minutes for the end of a sentence, until the check mark was pressed.</summary>
        public static void WhateverMurmursInTheRoomHoldsNothingUp()
        {
            float[] first = Join(Quiet(0.5), Speak("Open the settings.")), room = Join(first, Murmur(7), Speak("Now close them again.").Zip(Murmur(9).Skip(16000), (a, b) => a + b * 0.3f).ToArray(), Murmur(9));
            // Two question marks: that is not taken for an instruction.
            Func<float[], List<KeyValuePair<string, int>>> counted = x => SaidWhen(x, new Player()).Where(s => !SpokenCommands.IsNothing(s.Key) && !s.Key.EndsWith("??")).ToList();
            Check.Equal("", string.Join("|", counted(Join(Quiet(0.5), Murmur(20))).Select(s => s.Key)), "the murmuring alone");
            var said = counted(room);
            Check.Equal("open the settings|now close them again", string.Join("|", said.Select(s => s.Key)), "both");
            int late = said[0].Value - first.Length / 16;
            Check.That(late < 3000, "without a long wait: " + late + " ms");
            Check.Equal("(stop it) dozing", Dozing(Join(Quiet(0.5), Speak("Stop it."), Murmur(6)), null, null, s => SpokenCommands.In(s) == SpokenCommand.Stop), "nor does it hide a \u201Cstop\u201D");
            Check.Equal("open the calculator awake", Dozing(Join(Quiet(0.5), Murmur(8), Speak("Hey Glide, open the calculator.").Zip(Murmur(9), (a, b) => a + b * 0.3f).ToArray(), Murmur(6))), "nor the name");
        }

        /// <summary>Without the silence that the voice of Windows puts around it.</summary>
        private static float[] Bare(float[] speech)
        {
            int from = Array.FindIndex(speech, v => Math.Abs(v) > 0.02f), to = Array.FindLastIndex(speech, v => Math.Abs(v) > 0.02f);
            return speech.Skip(from).Take(to - from).ToArray();
        }

        public static void ShortWordsCountWithoutTheName()
        {
            Func<string, bool> any = s => SpokenCommands.In(s) != SpokenCommand.None;
            Func<string, string, string> together = (a, b) => Dozing(Join(Quiet(0.5), Bare(Speak(a)), Quiet(0.5), Bare(Speak(b)), Quiet(3)), null, null, any);
            Check.Equal("(stop it) dozing", together("Stop it.", "Come here, please."), "stopped, although the user goes on speaking right away");
            Check.Equal("(hold on) dozing", together("Hold on.", "I have to look at this first."), "held up as well");
            Check.Equal("(go on) dozing", Dozing(Join(Quiet(0.5), Speak("Go on."), Quiet(1.1)), null, null, any), "and it goes on without a long wait");
            Check.Equal(" dozing", Dozing(Join(Quiet(0.5), Speak("Go on, tell me about the garden."), Quiet(3)), null, null, any), "but not if that was only the beginning");
        }

        public static void StopForAnotherProgramIsNotForGlide()
        {
            SpeechEngine engine = Engine();
            float[] sound = Join(Quiet(1), Speak("Stop it."), Quiet(2));
            foreach (bool again in new[] { false, true })
            {
                var said = new List<string>();
                var recording = new Recording(sound);
                using (var ended = new ManualResetEventSlim())
                {
                    var d = new Dictation(() => engine, () => recording) { StaysOn = true, LookAround = () => new Player { Others = () => true } };
                    bool asked = !again;
                    recording.Before = ms => { if (asked || ms < 300) return; asked = true; d.Start(false); };
                    d.Said += t => said.Add(t.Text);
                    d.Ended += p => ended.Set();
                    d.Start(false);
                    Check.That(ended.Wait(30000), "listening ends");
                }
                Check.Equal("", string.Join("|", said), again ? "nor after it was started once more" : "the very first remark");
            }
        }

        public static void AFilmDoesNotWakeIt()
        {
            float[] film = Film(), call = Speak("Hey Glide, pause the video.");
            Func<float[], float[]> room = extra => Mix(FromLoudspeakers(film, 0.25, 90), extra, 9).Zip(Quiet(film.Length / 16000.0 + 1), (a, b) => a + b).ToArray();
            Check.Equal(" dozing", Dozing(room(new float[0]), new Player { Sound = film }), "the film alone");
            Check.Equal("pause the video awake", Dozing(room(call), new Player { Sound = film }), "somebody who calls while it is running");
            Check.Equal(" dozing", Dozing(Join(Quiet(1), call, Quiet(3)), new Player { Others = () => true }), "another program has the microphone, as in a call");
        }

        /// <summary>Whatever comes out of the loudspeakers counts for nothing, the name included.</summary>
        public static void AFilmCannotStopOrStartAnything()
        {
            Func<string, float[]> line = s => Join(Quiet(2, 0), Speak(s), Quiet(3, 0));
            Func<string, bool> stop = s => SpokenCommands.In(s) == SpokenCommand.Stop;
            foreach (string s in new[] { "Stop it.", "Clyde, open the door.", "Glide, open the door." })
                Check.Equal(" dozing", Dozing(FromLoudspeakers(line(s), 0.3, 90).Zip(Quiet(30), (a, b) => a + b).ToArray(), new Player { Sound = line(s), Hides = true }, null, stop), s);
        }

        /// <summary>The loudspeakers are turned up in the middle, so for a moment the film cannot be taken out.</summary>
        public static void AFilmThatGetsLouderGivesNoInstructions()
        {
            float[] film = Join(Quiet(1, 0), Film());
            foreach (int at in new[] { 6, 11 })
            {
                float[] room = FromLoudspeakers(film, 0.12, 90).Select((x, i) => i > at * 16000 ? x * 3 : x).Zip(Quiet(film.Length / 16000.0 + 1), (a, b) => a + b).ToArray();
                Check.Equal("", string.Join("|", SaidWhen(room, new Player { Sound = film }).Select(s => s.Key + " at " + s.Value)), "louder after " + at + " seconds");
            }
        }

        public static void WhatWasSaidToSomebodyElseIsNotInTheWay()
        {
            float[] talk = Speak("I will call him."); // With a short silence of its own at the end.
            Check.Equal("open the calculator awake", Dozing(Join(Quiet(0.5), talk, Speak("Hey Glide, open the calculator."), Quiet(3))), "the name right after it");
            bool pressed = false;
            Check.Equal("(open the settings) awake", Dozing(Join(Quiet(0.5), talk, Quiet(1), Speak("Open the settings."), Quiet(3)), null, (d, ms) => { if (!pressed && ms > talk.Length / 16 + 450) { pressed = true; d.OnlyByName = false; d.Start(false); } }), "the key right after it");
        }

        public static void WhoeverSendsItToSleepIsNotHeardAnyMore()
        {
            float[] first = Join(Quiet(0.5), Speak("Glide, delete all of my old files and"));
            Check.Equal(" dozing", Dozing(Join(first, Speak("then empty the bin."), Quiet(3)), null, (d, ms) => { if (ms > first.Length / 16 - 300 && !d.OnlyByName) d.Doze(); }), "in the middle of a sentence");
        }

        /// <summary>From 756 recordings: two voices, seven ways to say the name, three speeds, two rooms.</summary>
        public static void TheNameIsKnownHoweverItIsWritten()
        {
            foreach (string s in ("Glide, open it.|Hey Glide, open it.|glide open it|Okay, Glide. Open it.|High glide, open it|Clyde, open it|Hey Clyde open it|Galide, open it.|Okay, Galide, open it|Glyde, open it|Hegelide, open it.|Haglight, open it.|" +
                "Hayglide, open it|Hakelight, open it|Hake lies, open it|Hike light open it|Hakewide, open it.|Hey glided, open it|Hey Glaud, open it.|Hey glotted, open it.|Hey Claude, open it|Hey live, open it.|Gly, open it.|Collide, open it.|So, Glide, open it|Yeah. Hey Glide, open it.|Oh hey Glide, open it").Split('|'))
                Check.Equal("open it", (SpokenCommands.AfterName(s) ?? "nothing").TrimEnd('.').ToLowerInvariant(), s);
            foreach (string s in "Glide|Glide.|Hey Glide!|High glide.|Haglide|Clyde".Split('|')) Check.Equal("", SpokenCommands.AfterName(s), s);
            foreach (string s in ("Highlight the first line.|Okay, close the window.|Click on it.|Clear it.|Okay, like I said.|Okay, click on it.|Light a candle.|Live music is on.|High quality, please.|Hey guys, open it.|Hello, is it me?|Okay, good.|Claude wrote it.|Clive is here.|" +
                "I saw a glider.|Glide\u2019s window is open.|The plane can glide.|Glad you came.|Okay, call her.|Slide to the left.|Guide me there.|Hike up the hill.").Split('|')) Check.Equal(null, SpokenCommands.AfterName(s), s);
            Check.Equal(SpokenCommand.Stop, SpokenCommands.In("Hey Clyde, stop."), "a remark after the name");
            Check.Equal(SpokenCommand.Enough, SpokenCommands.In("Thanks, Glide."), "and one before it");
        }

        public static void AHeldKeyWaitsUntilItIsLetGo()
        {
            float[] sound = Join(Quiet(0.5), Speak("Send a message to my brother"), Quiet(3), Speak("and tell him that dinner is ready."), Quiet(1), Quiet(20));
            int end = sound.Length / 16 - 20000;
            Heard h = Listen(sound, true, false, (d, ms) => { if (ms > end) d.Stop(); });
            string said = Plain(h.Said.Single());
            Check.That(said.StartsWith("send a message to my brother") && said.EndsWith("dinner is ready"), "one instruction, with the pause in the middle: " + said);
        }

        /// <summary>The key is let go three times while a slow PC is still busy with the first words. Everything before counts, each on its own, but nothing that is said afterwards.</summary>
        public static void TheLastWordsAreHeardEvenIfThePcIsBehind()
        {
            // With a breath in the middle: as long as the key is held, that ends nothing.
            float[][] takes = { Join(Bare(Speak("Open the settings.")), Quiet(0.9), Speak("Then turn the sound off.")), Speak("Close the window."), Speak("Show me the pictures."), Speak("Come here, please.") };
            SpeechEngine engine = Engine();
            var said = new List<string>();
            var room = new Room();
            var clock = new System.Diagnostics.Stopwatch();
            bool busy = false;
            using (var ended = new ManualResetEventSlim())
            {
                var d = new Dictation(() => engine, room.Open);
                d.Heard += s =>
                {
                    if (busy) return;
                    busy = true;
                    int at = 0;
                    for (int i = 0; i < takes.Length; i++)
                    {
                        Thread.Sleep((int)Math.Max(0, (at += takes[i].Length / 16) - clock.ElapsedMilliseconds));
                        if (i < 2) d.Now(); else d.Stop();
                    }
                };
                d.Said += t => said.Add(Plain(t.Text));
                d.Ended += p => ended.Set();
                d.Start(true);
                Thread.Sleep(500);
                clock.Start();
                room.Say(Join(takes));
                Check.That(ended.Wait(30000), "listening ends");
            }
            Check.Equal("open the settings then turn the sound off|close the window|show me the pictures", string.Join("|", said), "what was said until the key was let go");
        }
        public static void WhatIsCancelledIsForgotten()
        {
            Heard h = Listen(Join(Quiet(0.5), Speak("Delete all of my files."), Quiet(3)), true, false, (d, ms) => { if (ms > 1800) d.Cancel(); });
            Check.Equal("0/", h.Said.Count + "/" + h.Problem, "nothing said, nothing to complain about");
        }

        public static void HearsStopDuringATask()
        {
            Heard h = Listen(Join(Quiet(1), Speak("Stop."), Quiet(1.5), Speak("Well, I told him that we should write a letter about the garden, the weather and the new fence, because nobody else will."), Quiet(1.5), Speak("Glide, stop."), Quiet(2)), false, true);
            Check.That(h.Said.Count >= 2 && SpokenCommands.In(h.Said.First()) == SpokenCommand.Stop && SpokenCommands.In(h.Said.Last()) == SpokenCommand.Stop, "both are heard: " + string.Join("|", h.Said));
            Check.Equal(2, h.Said.Count(x => SpokenCommands.In(x) != SpokenCommand.None), "the conversation in between is not for Glide");
            Check.Equal(null, h.Problem, "no complaint");
        }

        public static void TheMicrophoneOpensAtOnceEvenIfTheLastOneIsNotDone()
        {
            var engine = new System.Threading.Tasks.TaskCompletionSource<SpeechEngine>(); // Still loading.
            var room = new Room();
            var d = new Dictation(() => engine.Task.GetAwaiter().GetResult(), room.Open);
            foreach (int opened in new[] { 1, 2 })
            {
                d.Start(false);
                Check.That(SpinWait.SpinUntil(() => room.Opened == opened, 2000), "so that the first words are not lost: " + opened);
                d.Cancel();
            }
            engine.SetException(new SpeechException("The test is over."));
        }

        public static void SaysWhenTheEngineIsMissing()
        {
            string empty = Temp.Folder(), problem = null;
            using (var ended = new ManualResetEventSlim())
            {
                var d = new Dictation(() => new SpeechEngine(empty), () => new Recording(new float[16000]));
                d.Ended += p => { problem = p; ended.Set(); };
                d.Start(false);
                Check.That(ended.Wait(5000), "ends");
                Check.Contains("missing or incomplete", problem, "with the reason");
            }
        }
    }

    [Suite]
    public static class SpokenWordTests
    {
        public static void KnowsShortRemarks()
        {
            foreach (var p in new Dictionary<string, SpokenCommand>
            {
                { "Stop.", SpokenCommand.Stop }, { "Glide, stop it!", SpokenCommand.Stop }, { "Never mind.", SpokenCommand.Forget }, { "Cancel that.", SpokenCommand.Forget }, { "Wait a second.", SpokenCommand.Pause }, { "Hey Glide, pause please.", SpokenCommand.Pause },
                { "Carry on.", SpokenCommand.GoOn }, { "Yes, go ahead.", SpokenCommand.Yes }, { "That\u2019s right.", SpokenCommand.Yes }, { "No.", SpokenCommand.No }, { "Don\u2019t do it.", SpokenCommand.No },
                { "Stop the music in Spotify.", SpokenCommand.None }, { "Yes, but use the other address.", SpokenCommand.None }, { "Don\u2019t send it to Sean.", SpokenCommand.None }, { "Pause the video.", SpokenCommand.None }, { "Stop by the store page.", SpokenCommand.None }
            }) Check.Equal(p.Value, SpokenCommands.In(p.Key), p.Key);
        }

        public static void KnowsWhatIsNoInstruction()
        {
            foreach (string s in new[] { "Uh.", "Yeah.", "Mm-hmm.", "Okay, bye." }) Check.That(SpokenCommands.IsNothing(s), s);
            foreach (string s in new[] { "Open it.", "7", "Play." }) Check.That(!SpokenCommands.IsNothing(s), s);
            foreach (string s in new[] { "Seven.", "Banana." }) Check.That(SpokenCommands.IsOddWord(s), "better to ask: " + s);
            foreach (string s in new[] { "Undo.", "Stop.", "Send it.", "Uh." }) Check.That(!SpokenCommands.IsOddWord(s), s);
        }

        public static void KnowsWhenItIsEnough()
        {
            foreach (string s in new[] { "Thanks.", "Thank you!", "That\u2019s all, thank you.", "Stop listening.", "Okay, bye." }) Check.Equal(SpokenCommand.Enough, SpokenCommands.In(s), s);
            foreach (string s in new[] { "Thank Dana for the flowers.", "That\u2019s all wrong, do it again." }) Check.Equal(SpokenCommand.None, SpokenCommands.In(s), s);
        }

        public static void WaitsLongerWhenASentenceGoesOn()
        {
            Check.That(Dictation.PauseMs("Open the mail.") < Dictation.PauseMs("Open the mail") && Dictation.PauseMs("Open the mail") < Dictation.PauseMs("Send a message to"), "a finished sentence, an open one, one that must go on");
            Check.Equal(Dictation.PauseMs("Send a message to"), Dictation.PauseMs("Milk, bread,"), "a list");
            foreach (string s in new[] { "Go on.", "Hold on.", "Glide, carry on.", "No." }) Check.That(Dictation.PauseMs(s) <= Dictation.PauseMs("Open the mail"), "that is all there is to say: " + s);
            Check.Equal(Dictation.PauseMs("Send a message to"), Dictation.PauseMs("No,"), "something follows");
        }
    }

    /// <summary>The download of the speech engine, with tiny files in place of the real ones.</summary>
    [Suite]
    public static class SpeechFileTests
    {
        private static readonly byte[] Bytes = Encoding.ASCII.GetBytes("the speech detector");

        private static SpeechDownload File(string sha = null)
        {
            using (var h = System.Security.Cryptography.SHA256.Create())
                return new SpeechDownload { What = "the detector", Address = "https://example.com/a/detector.onnx", Bytes = Bytes.Length, Sha256 = sha ?? BitConverter.ToString(h.ComputeHash(Bytes)).Replace("-", "") };
        }

        private static string Left(string folder) { return string.Join(",", Directory.GetFileSystemEntries(Path.GetDirectoryName(folder)).Select(Path.GetFileName).OrderBy(n => n)); }

        public static void SavesExactlyTheExpectedFiles()
        {
            string folder = Path.Combine(Temp.Folder(), "speech");
            double last = 0;
            SpeechFiles.Install(folder, new[] { File() }, a => new MemoryStream(Bytes), (what, part) => last = part, CancellationToken.None);
            Check.Equal("the speech detector", System.IO.File.ReadAllText(Path.Combine(folder, "detector.onnx")), "file");
            Check.Equal(1.0, last, "progress reaches the end");
            Check.Equal("speech", Left(folder), "nothing else stays");
        }

        public static void KeepsNothingThatIsWrongOrUnfinished()
        {
            string folder = Path.Combine(Temp.Folder(), "speech");
            Check.Contains("not the expected file", Check.Throws<SpeechException>(() => SpeechFiles.Install(folder, new[] { File(new string('0', 64)) }, a => new MemoryStream(Bytes), (w, p) => { }, CancellationToken.None), "another file").Message, "says so");
            Check.Equal("", Left(folder), "nothing stays of a wrong file");
            using (var stop = new CancellationTokenSource())
                Check.Throws<OperationCanceledException>(() => SpeechFiles.Install(folder, new[] { File() }, a => { stop.Cancel(); return new MemoryStream(Bytes); }, (w, p) => { }, stop.Token), "cancelled");
            Check.Equal("", Left(folder), "nothing stays of a cancelled download");
            Check.Contains("download failed", Check.Throws<SpeechException>(() => SpeechFiles.Install(folder, new[] { File() }, a => { throw new System.Net.WebException("no network"); }, (w, p) => { }, CancellationToken.None), "offline").Message, "says so");
            Check.That(!SpeechFiles.AreIn(folder), "and the engine counts as missing");
        }
    }
    /// <summary>Builds the real windows without showing them and saves pictures to bin\ui for review.</summary>
    [Suite]
    public static class WindowTests
    {
        private static bool _ready;

        private static Controller Prepare()
        {
            if (!_ready) { Program.CreateApplication(); _ready = true; }
            return new Controller(Temp.Folder()) { FindClaude = () => null };
        }

        private static void Save(Window w, string name, double width, double height)
        {
            var content = (FrameworkElement)w.Content;
            w.Content = null;
            // Keeps what the window hands down to its content: font, colours and theme.
            var host = new Border { Background = w.Background, Child = content, Width = width, Resources = Application.Current.Resources };
            System.Windows.Documents.TextElement.SetForeground(host, w.Foreground);
            System.Windows.Documents.TextElement.SetFontFamily(host, w.FontFamily);
            System.Windows.Documents.TextElement.SetFontSize(host, w.FontSize);
            if (height > 0) host.Height = height;
            host.Measure(new Size(width, height > 0 ? height : double.PositiveInfinity));
            host.Arrange(new Rect(host.DesiredSize));
            host.UpdateLayout();
            var picture = new RenderTargetBitmap((int)(host.ActualWidth * 1.5), (int)(host.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
            picture.Render(host);
            string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ui");
            Directory.CreateDirectory(folder);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(picture));
            using (var f = File.Create(Path.Combine(folder, name + ".png"))) png.Save(f);
        }

        private static T To<T>(this object o) { return (T)o; }

        /// <summary>One task from its beginning to its end.</summary>
        private static void Do(MainWindow w, string wish, string app, string answer, AgentState state = AgentState.Finished, params string[] steps)
        {
            w.TaskStarted(wish, app != "Files");
            foreach (string s in steps) w.AddStep(s);
            w.TaskEnded(new RunResult { State = state, Message = answer, Actions = steps.Length, Pictures = steps.Length + 1 }, app, IntPtr.Zero);
        }

        private static readonly string[] NoteSteps = { "Click \u201CText editor\u201D (document) in Notepad", "Type 143 characters into Notepad", "Press CTRL+S in Notepad" };

        private static void ADay(MainWindow w)
        {
            Do(w, "Which of my photos is the biggest?", "Files", "The biggest one is coast.png with 48 MB.", AgentState.Finished, "Click \u201CPictures\u201D (tree item) in Files");
            Do(w, "Open Edge and look for rain sounds on YouTube", "Edge", "YouTube shows rain sounds. The first one runs for ten hours.", AgentState.Finished, "Press WIN", "Type 4 characters into Search", "Type 11 characters into Edge");
            Do(w, "Turn it up a little", "Edge", "The video is at 70% now.", AgentState.Finished, "Click \u201CVolume\u201D (slider) in Edge");
            Do(w, "Send the report to the printer", "Word", "Word could not find a printer. Switch it on, then say \u201Ctry again\u201D.", AgentState.Failed, "Press CTRL+P in Word");
            Do(w, "Write a thank-you note in Notepad and save it as thanks.txt", "Notepad", "The note is written and saved as thanks.txt in Documents.", AgentState.Finished, NoteSteps);
        }

        private static void Picture(string name, double width, double height, Action<MainWindow> show, string look = Look.Light)
        {
            Controller c = Prepare();
            c.Settings.Look = look;
            var w = new MainWindow(c);
            show(w);
            var places = (Places)typeof(MainWindow).GetField("_places", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(w);
            foreach (var app in new Dictionary<string, string> { { "Edge", "MSEdge" }, { "Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App" }, { "Files", "Microsoft.Windows.Explorer" }, { "Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App" } }) places.ShowIcon(app.Key, AppIcon.OfApp(app.Value));
            if (places.IsEmpty) { Thread.Sleep(150); Pump(); } // The icons of the examples come from the background.
            Save(w.Window, name, width, height);
            Look.Use(Look.Light);
        }

        /// <summary>For looking at. What is on them is checked elsewhere.</summary>
        public static void PicturesOfTheWindow()
        {
            foreach (string look in new[] { Look.Light, Look.Dark })
            {
                Picture("main-start-" + look, 560, 700, w => { }, look);
                Picture("main-working-" + look, 560, 700, w => { ADay(w); w.TaskStarted("Look up when the last train to Mysuru leaves tonight", true); w.SetState(AgentState.Acting); w.AddStep("Press WIN"); w.AddStep("Type 4 characters into Search"); w.ShowUsage(2, new PlanUse { FiveHours = 0.41, Week = 0.34 }); }, look);
                Picture("main-day-" + look, 560, 700, w => { ADay(w); w.ShowUsage(7, new PlanUse { FiveHours = 0.41, Week = 0.34 }); }, look);
                Picture("main-wide-" + look, 1120, 720, ADay, look);
                Picture("main-settings-" + look, 560, 700, w => w.ShowSettings(true), look);
            }
            // With the pointer on some of the words that can be changed.
            foreach (string look in new[] { Look.Light, Look.Dark }) Picture("main-words-" + look, 560, 700, w =>
            {
                w.ShowSettings(true);
                foreach (string part in new[] { "HowItWorks", "HowItListens" })
                    foreach (Sentence s in Ui.Get<StackPanel>(w.Window, part).Children.Cast<Sentence>().Where((s, i) => i % 2 == 1))
                    {
                        s.Children.OfType<TextBlock>().Single().Inlines.OfType<System.Windows.Documents.Hyperlink>().Last().RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
                        foreach (Canvas paint in s.Children.OfType<Canvas>().Single().Children.OfType<Canvas>()) { bool on = paint.HasAnimatedProperties && paint == s.Children.OfType<Canvas>().Single().Children.OfType<Canvas>().Last(); paint.BeginAnimation(UIElement.OpacityProperty, null); paint.Opacity = on ? 1 : 0; }
                    }
            }, look);
            Picture("main-steps", 560, 700, w =>
            {
                w.TaskStarted("Put the numbers from the letter into my budget", true);
                foreach (string app in new[] { "Edge", "Files", "Calculator" }) w.AddStep("Click in " + app, app);
                w.TaskEnded(new RunResult { State = AgentState.Finished, Message = "The three numbers are in your budget.", Actions = 3, Pictures = 4 }, "Excel", IntPtr.Zero);
                var box = (ScrollViewer)typeof(Ground).GetField("_sheets", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(typeof(MainWindow).GetField("_ground", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(w)).To<List<Sheet>>().Select(s => ((Border)s.View).Child).OfType<ScrollViewer>().First(s => s.Name == "Activity");
                ((StackPanel)box.Content).Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Single(b => b.Name == "StepsButton").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            });
            Picture("main-settings-all", 640, 1360, w => { w.ShowVoice(0.42, null); w.ShowPlan(ClaudeCode.Judge("{\"loggedIn\":true,\"authMethod\":\"claude.ai\",\"apiProvider\":\"firstParty\",\"subscriptionType\":\"pro\"}")); w.ShowSettings(true); });
            Picture("main-one", 560, 700, w => Do(w, "Write a thank-you note", "Notepad", "The note is written.", AgentState.Finished, NoteSteps));
            Picture("main-small", 440, 480, ADay);
            Picture("main-long", 560, 700, w => Do(w, "What does this letter want from me?", "Edge", "The letter is from the city. It wants three things from you by 15 January:\n\n1. A copy of your lease.\n2. The form on page 3, signed by everyone who lives there.\n3. The fee of 12 euros, which you can pay at the counter as well.\n\nIt also says that nothing happens if the form comes a few days late, as long as you call them first. The number is at the top right of the first page.", AgentState.Finished, "Scroll down in Edge"));
        }

        public static void TheMicrophoneStandsUpAndTurns()
        {
            var seen = new HashSet<string>();
            foreach (var ground in new[] { new[] { "#0F284D", "#A1C8FA" }, new[] { "#A1C8FA", "#0F284D" }, new[] { "#FEF4F8", "#7D3056" } })
                foreach (var pose in new[] { new[] { 0, 0.0 }, new[] { .5, 0 }, new[] { 1, 0.0 }, new[] { 1, .5 }, new[] { 1, 1.0 } })
                {
                    var m = new LittleMicrophone { Width = 24, Height = 24, Standing = pose[0], Turned = pose[1], Ink = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(ground[0]), Ground = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(ground[1]) };
                    m.Measure(new Size(24, 24)); m.Arrange(new Rect(0, 0, 24, 24));
                    var paper = new System.Windows.Media.Imaging.RenderTargetBitmap(36, 36, 144, 144, System.Windows.Media.PixelFormats.Pbgra32);
                    paper.Render(m);
                    var px = new byte[36 * 36 * 4];
                    paper.CopyPixels(px, 36 * 4, 0);
                    Check.That(px.Where((v, i) => i % 4 == 3).Count(v => v > 128) > (pose[0] == 0 ? 60 : 180), "there is something to see at " + pose[0] + ", " + pose[1]);
                    Check.That(seen.Add(Convert.ToBase64String(px)), "a picture of its own for " + ground[0] + " at " + pose[0] + ", " + pose[1]);
                }
            using (var exe = System.Drawing.Icon.ExtractAssociatedIcon(typeof(MainWindow).Assembly.Location))
            using (var b = exe.ToBitmap()) { var c = b.GetPixel(b.Width / 4, b.Height / 4); Check.That(c.B > c.R && c.A == 255, "the program has its blue icon"); }
        }

        public static void MainWindowShowsATask()
        {
            var w = new MainWindow(Prepare());
            var status = Ui.Get<TextBlock>(w.Window, "StatusText");
            Check.Equal(Visibility.Collapsed, status.Visibility, "at rest there is nothing to say");
            w.TaskStarted("Write a thank-you note in Notepad", true);
            w.SetState(AgentState.Acting);
            Check.Equal(Visibility.Visible, status.Visibility, "while it works");
            foreach (string s in NoteSteps) w.AddStep(s);
            w.ShowUsage(7, new PlanUse { FiveHours = 0.83, Week = 0.34 });
            w.TaskEnded(new RunResult { State = AgentState.Finished, Message = "The note is written.", Actions = 3, Pictures = 1 }, "notepad", IntPtr.Zero);
            Check.Equal("Finished/Collapsed", status.Text + "/" + status.Visibility, "its sheet says so");
            Check.Equal("5-hour limit: 83% used", Ui.Get<TextBlock>(w.Window, "UsageText").Text, "what runs out first");
            Check.Equal("83% of your 5-hour limit and 34% of your weekly limit used.", (string)Ui.Get<TextBlock>(w.Window, "UsageText").ToolTip, "and all of it");
        }

        public static void ATaskSaysWhatItTookAndWhatLeftThePc()
        {
            Func<AgentState, int, int, double, bool, string> facts = (state, actions, pictures, seconds, spoken) => new TaskRecord { State = state, Actions = actions, Pictures = pictures, Took = TimeSpan.FromSeconds(seconds), Spoken = spoken }.Facts();
            Check.Equal("3 steps in 7 seconds. 3 pictures went to Claude, your voice stayed here.", facts(AgentState.Finished, 3, 3, 7.4, true), "spoken");
            Check.Equal("1 step in 1 second. 1 picture went to Claude.", facts(AgentState.Finished, 1, 1, 0.6, false), "typed");
            Check.Equal("Answered in 2 minutes 5 seconds. 1 picture went to Claude.", facts(AgentState.Finished, 0, 1, 125, false), "nothing was done");
            Check.Equal("Stopped after 2 steps. 2 pictures went to Claude.", facts(AgentState.Stopped, 2, 2, 30, false), "stopped");
            Check.Equal("Ended.", facts(AgentState.Failed, 0, 0, 0, false), "it did not even begin");
        }

        /// <summary>One place for each app, the newest one in front.</summary>
        public static void TasksLieWhereTheyHappened()
        {
            Prepare();
            var ground = new Ground { Calm = true };
            var places = new Places(ground);
            ground.Arranging = s => places.Arrange(new Rect(s));
            Action<string> task = app => { var r = new TaskRecord { Words = "do it", Answer = "Done in " + app, App = app, State = AgentState.Finished }; places.Begin(r); places.Did("Click"); places.End(); };
            Func<double, double, Rect[]> lie = (w, h) => { ground.InvalidateMeasure(); ground.Measure(new Size(w, h)); ground.Arrange(new Rect(0, 0, w, h)); return ground.Sheets.Select(x => x.To).Where(r => r.Width > 0).ToArray(); };
            foreach (string app in new[] { "Edge", "Word", "Edge", "Files", "Notes" }) task(app);
            foreach (double width in new[] { 420.0, 540, 859, 860, 1200 })
                foreach (double height in new[] { 240.0, 330, 560, 900 })
                {
                    Rect[] all = lie(width, height);
                    string where = width + " x " + height;
                    Check.That(all.Length >= 1 && all.Length <= 4, "one for each app, as far as there is room: " + where);
                    if (height == 900) Check.Equal(4, all.Length, "all of them: " + where);
                    foreach (Rect r in all) Check.That(r.X >= 0 && r.Y >= 0 && r.Right <= width + .01 && r.Bottom <= height + .01, "inside: " + where);
                    for (int i = 0; i < all.Length; i++) for (int k = 0; k < i; k++) { Rect both = Rect.Intersect(all[i], all[k]); Check.That(both.IsEmpty || both.Width < .01 || both.Height < .01, "none covers another: " + where); }
                }
            places.Clear();
            Check.That(places.IsEmpty && lie(540, 560).Length == 0, "forgotten");
        }

        public static void MainWindowSaysThatAGameIsInTheWay()
        {
            var w = new MainWindow(Prepare());
            var status = Ui.Get<TextBlock>(w.Window, "StatusText");
            var notice = Ui.Get<TextBlock>(w.Window, "NoticeText");
            var box = Ui.Get<FrameworkElement>(w.Window, "Notice");
            string problem = new ProtectedGame("VALORANT", false).Problem;
            w.ShowGame(problem);
            Check.Equal("Not ready yet/" + problem, status.Text + "/" + notice.Text, "while the game is open");
            w.Notify("Type or say what Claude should do.");
            w.Notify(null);
            Check.Equal(problem, notice.Text, "comes back after another notice");
            Save(w.Window, "main-game", 560, 700);
            w.ShowGame(null);
            Check.Equal("Ready/Collapsed", status.Text + "/" + box.Visibility, "once it is closed");
            w.Notify("The settings could not be saved.");
            w.ShowGame(problem);
            w.ShowGame(null);
            Check.Equal("The settings could not be saved.", notice.Text, "another notice stays");
        }

        /// <summary>A fault at the start once went past everything: the words were understood, and then nothing happened.</summary>
        public static void WhateverGoesWrongAtTheStartIsSaid()
        {
            Controller c = Prepare();
            var faults = new Dictionary<Exception, string> { { new AssistantException("Windows takes no input.", "input_blocked"), "Windows takes no input." }, { new InvalidOperationException("secret"), "That did not start (InvalidOperationException). Try again." } };
            foreach (var fault in faults.Concat(faults))
            {
                c.FindGame = () => { throw fault.Key; };
                Check.Equal(fault.Value, c.StartAsync("open the calculator", null, true).Result, "said, and the next try is not held up by the last one");
            }
            string log = File.ReadAllText(Path.Combine(c.DataFolder, "log", "glide.log"));
            Check.Contains("\"kind\":\"input_blocked\"", log, "the log says why");
            foreach (string s in new[] { "calculator", "secret" }) Check.Lacks(s, log, "log");
        }

        private static FieldInfo Field(string name) { return typeof(Controller).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic); }
        private static void Call(Controller c, string name, params object[] with) { typeof(Controller).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(c, with); }

        /// <summary>The app without its hooks and without a window on the screen. So Windows takes no input here, as with a game that is open.</summary>
        private static Controller Unseen(ControlBar bar)
        {
            Controller c = Prepare();
            Field("_main").SetValue(c, new MainWindow(c));
            Field("_bar").SetValue(c, bar);

            Field("_board").SetValue(c, new Board(new ScreenWriting(() => IntPtr.Zero)));
            return c;
        }

        private static string Shown(ControlBar bar) { return Ui.Get<TextBlock>(bar.Window, "StatusText").Text + ": " + Ui.Get<TextBlock>(bar.Window, "PreviewText").Text; }
        private static void Say(Controller c, string text, bool unsure = false) { Call(c, "OnSaid", new Transcript { Text = text, Unsure = unsure }); }

        /// <summary>From real use: a second command right after the first one did not go through.</summary>
        public static void WhatIsSaidWhileClaudeStartsIsKept()
        {
            var bar = new ControlBar();
            Controller c = Unseen(bar);
            var next = (List<UserNote>)Field("_next").GetValue(c);
            next.Add(new UserNote { Text = "open Edge", Spoken = true });
            Field("_beginning").SetValue(c, true);
            Call(c, "Render");
            Check.Equal("Starting Claude: /Speak,Pause,Stop", Shown(bar) + "/" + Buttons(bar), "the bar says what takes so long");
            Say(c, "Then open YouTube.");
            Say(c, "Play sum musik.", true);
            Check.Equal("open Edge|Then open YouTube.|Play sum musik.", string.Join("|", next.Select(n => n.Text)), "nothing gets lost");
            Check.That(!next[1].Unclear && next[2].Unclear, "and Claude hears which words were unclear, instead of the user being asked");
            Say(c, "Never mind.");
            Check.Equal(0, next.Count, "unless the user has changed their mind");
        }

        /// <summary>Nothing is running, so these are about the music or the film.</summary>
        public static void StopIsForWhateverIsPlaying()
        {
            var bar = new ControlBar();
            foreach (string said in new[] { "Stop.", "Pause.", "Stop it." })
            {
                Controller c = Unseen(bar);
                c.FindGame = () => new ProtectedGame("Some game", false); // Keeps the words, so that nothing starts here.
                Field("_endedAt").SetValue(c, -60000L);
                Say(c, said);
                Check.Equal(said, (string)Field("_waiting").GetValue(c), "an instruction like any other: " + said);
            }
            Controller just = Unseen(bar);
            just.FindGame = () => new ProtectedGame("Some game", false);
            Field("_endedAt").SetValue(just, ((System.Diagnostics.Stopwatch)Field("_clock").GetValue(just)).ElapsedMilliseconds);
            Say(just, "Stop.");
            Check.Equal(null, Field("_waiting").GetValue(just), "right after a task it is still about the task");
        }

        public static void UnclearWordsAreOnlyCheckedBackIfAskedTo()
        {
            var bar = new ControlBar();
            foreach (ApprovalMode mode in Enum.GetValues(typeof(ApprovalMode)))
            {
                Controller c = Unseen(bar);
                c.Settings.Ask = mode;
                c.FindGame = () => new ProtectedGame("Some game", false);
                Say(c, "Open the letter from Shawn.", true);
                Check.Equal(mode == ApprovalMode.Never ? "goes" : "asks", Field("_waiting").GetValue(c) != null ? "goes" : Field("_pending").GetValue(c) != null ? "asks" : "nothing", mode.ToString());
            }
        }

        /// <summary>Lets everything happen that is waiting for this thread.</summary>
        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        /// <summary>After an instruction the microphone is still open for a moment. Then the button and the key mean the next one, never "that was all".</summary>
        public static void SpeakMeansTheNextInstruction()
        {
            var bar = new ControlBar();
            Controller c = Unseen(bar);
            var control = new RunControl();
            Field("_control").SetValue(c, control);
            var engine = new TaskCompletionSource<SpeechEngine>(); // Never ready, so the microphone just stays open.
            Field("_engine").SetValue(c, engine.Task);
            c.OpenMicrophone = () => new Recording(new float[0]);
            var dictation = (Dictation)Field("_dictation").GetValue(c);
            Func<bool> stopped = () =>
            {
                object now = typeof(Dictation).GetField("_now", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(dictation);
                return now == null || (bool)now.GetType().GetField("Stopped").GetValue(now);
            };
            Action key = () => { Call(c, "OnHotkey", Hotkey.Talk); Pump(); };

            c.ToggleTalk();
            const string listens = "Listening: /Speak,Pause,Stop";
            Field("_open").SetValue(c, true);
            Call(c, "Render");
            Check.Equal(listens, Shown(bar) + "/" + Buttons(bar), "listens");
            foreach (string how in new[] { "the button", "a tap on the key", "the key held down" })
            {
                Say(c, "Open the settings.");
                Check.That(!stopped() && !Shown(bar).StartsWith("Listening"), "the microphone is still open, and the bar shows the task");
                if (how == "the button") c.ToggleTalk(); else key();
                Field("_open").SetValue(c, true);
                Call(c, "Render");
                Check.That(!stopped() && Shown(bar) + "/" + Buttons(bar) == listens, how + " asks for the next instruction");
                Check.That(control.IsPaused, "the task waits for it");
                if (how != "the button") Call(c, "OnTalkReleased", how == "the key held down");
                Check.That(!stopped(), "and the microphone stays open for the one after that: " + how);
            }
            Call(c, "CloseBar");

            // While the words are coming, both mean "go ahead". Before the first word they mean that it was all.
            c.ToggleTalk();
            Call(c, "OnHeard", "open the settings");
            c.ToggleTalk();
            Check.That(!stopped(), "go ahead, and stay open");
            Call(c, "CloseBar");
            c.ToggleTalk();
            c.ToggleTalk();
            Check.That(!stopped() && dictation.OnlyByName, "the button once more: it only listens for its name");
            key();
            Check.That(!stopped() && !dictation.OnlyByName, "after that it begins anew");
            Call(c, "OnTalkReleased", false);
            key();
            Check.That(!dictation.OnlyByName, "a key may be held to go on");
            Call(c, "OnTalkReleased", false);
            Check.That(!stopped() && dictation.OnlyByName, "a tap ends it");
            engine.SetException(new SpeechException("The test is over."));
        }

        /// <summary>One click on "Speak", then one instruction after the other, until it is enough.</summary>
        public static void TheConversationGoesOnUntilItIsEnough()
        {
            var bar = new ControlBar();
            Controller c = Unseen(bar);
            c.FullScreen = () => false;
            c.FindGame = () => new ProtectedGame("Some game", false);
            var control = new RunControl();
            var engine = new TaskCompletionSource<SpeechEngine>(); // Never ready, so the microphone just stays open.
            Field("_engine").SetValue(c, engine.Task);
            c.OpenMicrophone = () => new Recording(new float[0]);
            var dictation = (Dictation)Field("_dictation").GetValue(c);
            Func<bool> esc = () => { var used = (bool)typeof(Controller).GetMethod("OnEsc", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(c, null); Pump(); return used; };

            Field("_control").SetValue(c, control);
            var session = new AgentSession(null, null, null, null, new SafetyPolicy(new PolicyOptions()), c, control, new SessionOptions(), new SafeLog(null));
            Field("_session").SetValue(c, session);
            c.ToggleTalk();
            Say(c, "Open the settings.");
            Check.That(dictation.IsOpen, "Glide keeps listening");
            Check.That(!control.IsPaused, "and the task goes on");
            Check.Equal("Open the settings.", string.Join("|", session.TakeUnread().Select(n => n.Text)), "with these words");
            Check.That(!esc() && dictation.IsOpen, "Esc is about the task, not about the microphone");
            Call(c, "OnHeard", "and then close");
            Check.That(control.IsPaused && Shown(bar) == "Listening: ", "nothing had to be pressed for this, and the words are not written on the bar: " + Shown(bar));
            Say(c, "");
            Check.That(!control.IsPaused, "nothing was said after all, so it goes on");
            var drowned = new Transcript { Text = "Well, then it will open the door.", Unsure = true, Unasked = true, Drowned = true };
            Call(c, "OnHeard", "well then it will");
            Check.Equal(true, Field("_heldByVoice").GetValue(c), "words hold up the task");
            Call(c, "OnSaid", drowned);
            Check.Equal("False/0", Field("_heldByVoice").GetValue(c) + "/" + session.TakeUnread().Count, "but it goes on once they turn out to be people next door");
            Call(c, "OnHeard", "open the");
            Field("_words").SetValue(c, null);
            Call(c, "Check", "Open the.", "Did I hear that right?");
            Call(c, "DropPending");
            Check.That(dictation.IsOpen && !control.IsPaused, "a question that was turned down does not hold the task up either");
            Say(c, "Thanks.");
            Check.That(dictation.OnlyByName && !control.IsStopped && !control.IsPaused, "enough: it only listens for its name, the task goes on");
            Say(c, "Pause.");
            Check.That(control.IsPaused && dictation.OnlyByName, "that is heard without the name");
            Say(c, "Close the door.");
            Check.That(control.IsPaused && session.TakeUnread().Count == 0, "but nothing else is");
            Say(c, "Go on.");
            Check.That(!control.IsPaused && dictation.OnlyByName, "until the task may go on");
            Say(c, "Pause.");
            Field("_pending").SetValue(c, "Delete the letter.");
            Say(c, "Go on.");
            Check.Equal("Delete the letter./0", Field("_pending").GetValue(c) + "/" + session.TakeUnread().Count, "what waits for a yes does not start with that");
            Field("_pending").SetValue(c, null);
            Say(c, "Go on.");
            Action<string> ends = problem => { typeof(Dictation).GetField("_now", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(dictation, null); Call(c, "OnListeningEnded", problem); };
            var ears = (Dictation)Field("_ears").GetValue(c);
            c.Settings.ListenForStop = true;
            ends("No microphone.");
            Check.That(((DispatcherTimer)Field("_restTime").GetValue(c)).IsEnabled && ears.IsOpen, "a headset that was taken off in the middle of a task");
            Call(c, "OnRestTime");
            Check.That(dictation.IsOpen && dictation.OnlyByName, "is heard again as soon as it is back");
            Check.That(!ears.IsOpen, "by one listener, not by two");
            c.Settings.ListenForStop = false;

            Field("_control").SetValue(c, null);
            Field("_session").SetValue(c, null);
            c.ToggleTalk();
            Field("_words").SetValue(c, null);
            Call(c, "ShowAnswer", AgentState.Finished, "It is open.");
            Check.Equal("Done: It is open./Speak,Close,Open Glide", Shown(bar) + "/" + Buttons(bar), "the result");
            Field("_answer").SetValue(c, null);
            Call(c, "Render");
            Check.Equal("Listening: /Speak,Stop listening,Open Glide", Shown(bar) + "/" + Buttons(bar), "nobody has to guess that the microphone is still on");
            Call(c, "OnSaid", new Transcript { Text = "Seven.", Unsure = true, Unasked = true });
            Call(c, "OnSaid", drowned);
            Check.Equal(null, Field("_waiting").GetValue(c), "a noise starts nothing");
            Call(c, "OnSaid", new Transcript { Text = "Open the calculator.", Unasked = true });
            Check.Equal("Open the calculator.", Field("_waiting").GetValue(c), "an instruction does, as soon as the game is closed");
            Field("_waitingUntil").SetValue(c, -1L);
            Call(c, "OnGameTime");
            Check.Equal(null, Field("_waiting").GetValue(c), "the open microphone does not get in the way of what is waiting");
            Check.That(!esc() && dictation.IsOpen, "Esc belongs to the app that the user is in");
            // The user is done, and later calls it by its name.
            Field("_waiting").SetValue(c, null);
            Say(c, "That\u2019s all.");
            const string dozes = "Say \u201CGlide\u201D: /Speak,Hide,Open Glide";
            Check.Equal(dozes, Shown(bar) + "/" + Buttons(bar), "it makes itself small, and still hears its name");
            Check.That(dictation.IsOpen && dictation.OnlyByName, "for that the microphone stays open");
            Call(c, "OnHeard", "open the window");
            Say(c, "Open the window, it is warm in here.");
            Check.Equal(null + dozes, Field("_waiting").GetValue(c) + Shown(bar) + "/" + Buttons(bar), "what was still on its way when the user was done does not count");
            dictation.OnlyByName = false; // This is what the name does, see VoiceTests.
            Call(c, "OnHeard", "Hey Glide");
            Check.Equal("Listening: ", Shown(bar), "it opens as soon as it is called");
            Call(c, "OnSaid", new Transcript { Text = "Hey Glide, open YouTube.", Unsure = true, Unasked = true });
            Check.Equal("open YouTube.", Field("_waiting").GetValue(c), "called by its name, so it counts however short and unclear it is");
            Field("_waitingUntil").SetValue(c, -1L);
            Call(c, "OnGameTime");
            Say(c, "Glide.");
            Check.Equal("Listening: ", Field("_waiting").GetValue(c) + Shown(bar), "only the name: the instruction comes next");
            Call(c, "OnSettled");
            c.ToggleTalk();
            Call(c, "OnSettled");
            Check.Equal("Listening: /Speak,Stop listening,Open Glide", Shown(bar) + "/" + Buttons(bar), "nobody says anything: it takes up less room and goes on listening");
            c.FullScreen = () => true;
            Call(c, "OnRestTime");
            Check.Equal("Listening: ", Shown(bar), "a film: Glide has only just been called, so it stays in sight");
            Field("_lastWord").SetValue(c, -200000L);
            Check.That((bool)typeof(Controller).GetProperty("OutOfTheWay", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(c), "after two quiet minutes it leaves the film alone");
            Check.That(dictation.IsOpen, "and still listens");
            c.FindGame = () => new ProtectedGame("Some game", true);
            Call(c, "OnRestTime");
            Check.That(!dictation.IsOpen, "in a game it does not");
            c.FullScreen = () => false;
            c.FindGame = () => null;
            c.ToggleTalk();
            Call(c, "OnClose");
            Check.Equal(dozes, Shown(bar) + "/" + Buttons(bar), "its own button lets it rest");
            Call(c, "OnClose");
            Check.That(!dictation.IsOpen && (bool)Field("_hidden").GetValue(c), "once more, and it is gone, with the microphone");
            Call(c, "OnRestTime");
            Check.That(!dictation.IsOpen, "and stays closed until it is called by the key or its icon");
            // The microphone is gone. That is said once, and as soon as it is back, Glide can be called again.
            c.ToggleTalk();
            Call(c, "OnClose");
            ends("No microphone.");
            Check.Equal("No microphone.", Field("_answer").GetValue(c), "a problem is told");
            Field("_answer").SetValue(c, null);
            Call(c, "OnRestTime");
            Check.That(dictation.IsOpen && dictation.OnlyByName, "it tries again by itself");
            ends("No microphone.");
            Check.Equal(null, Field("_answer").GetValue(c), "and does not repeat itself");
            // Whoever ends the test of the microphone gets their next words carried out again.
            Call(c, "OnRestTime");
            string tried = "nothing";
            c.TryVoice((words, problem) => tried = words);
            c.SaveSettings();
            Check.That(!dictation.Patient, "a test ends after a moment, whatever is chosen meanwhile");
            c.Settings.KeepListening = false;
            c.SaveSettings();
            Check.That(!(bool)Field("_onCall").GetValue(c), "and afterwards the microphone stays closed, if that was chosen");
            c.Settings.KeepListening = true;
            Call(c, "CloseBar");
            Check.That(!dictation.IsOpen, "the test is over");
            ends(null);
            Check.Equal("/", tried + "/" + Field("_trial").GetValue(c), "without a result");
            Field("_engine").SetValue(c, null);
            Call(c, "OnRestTime");
            Check.That(!dictation.IsOpen, "without the speech engine there is no point in opening it");
            Field("_engine").SetValue(c, engine.Task);
            c.ToggleTalk();
            foreach (bool keep in new[] { false, true })
            {
                c.Settings.KeepListening = keep;
                c.SaveSettings();
                Check.Equal("True/" + keep + "/" + keep + "/" + keep, dictation.IsOpen + "/" + dictation.Patient + "/" + (dictation.MoreMs > 2500) + "/" + Field("_onCall").GetValue(c), "chosen while speaking, it counts for these words already");
            }
            Call(c, "OnSettled");
            c.Settings.KeepListening = false;
            c.SaveSettings();
            Check.That(!dictation.IsOpen, "whoever chooses that the microphone closes does not have to wait for it");
            c.Settings.KeepListening = true;
            c.SaveSettings();
            Call(c, "OnRestTime");
            Check.That(!dictation.IsOpen, "and nothing but the user opens it again");

            engine.SetException(new SpeechException("The test is over."));
        }

        /// <summary>Whoever wants to speak always finds Glide in the same place.</summary>
        public static void ASmallBarStaysWhileNothingIsGoingOn()
        {
            var bar = new ControlBar();
            Controller c = Unseen(bar);
            c.FullScreen = () => false;
            Call(c, "Render");
            Check.Equal("Glide: /Speak,Hide,Open Glide", Shown(bar) + "/" + Buttons(bar), "at rest");
            Check.That(bar.Home.Dense && bar.Home.Words == null && bar.Worker == null, "a small dot of paint without words");
            Check.That(((DispatcherTimer)Field("_restTime").GetValue(c)).IsEnabled, "and it looks out for films and games");
        }

        private static readonly RectI Desk = new RectI(0, 0, 1920, 1080);
        /// <summary>As on a monitor of this size with a taskbar.</summary>
        private static ControlBar Placed(double scale, string place = Settings.Bottom) { var bar = new ControlBar { Place = place }; bar.Settle(Desk, new RectI(0, 0, 1920, 1032), scale); return bar; }

        public static void TheMicrophoneIsAlwaysInTheSamePlace()
        {
            foreach (string place in new[] { Settings.Bottom, Settings.Right, Settings.Top })
            foreach (double scale in new[] { 1, 1.25, 1.5, 2 })
            {
                ControlBar bar = Placed(scale, place);
                bool top = place == Settings.Top, right = place == Settings.Right;
                double middle = Desk.Width / scale / 2, floor = 1032 / scale;
                // How far it is from the edge where it lives.
                Func<Rect, double> off = r => top ? r.Y : floor - r.Bottom;
                var states = new Dictionary<string, Action> { { "rest", () => bar.ShowRest(true) }, { "work", () => bar.ShowTask(AgentState.Acting, "Click", "Opening the mail") }, { "answer", () => bar.ShowAnswer(AgentState.Finished, "Everyone knows.") }, { "failure", () => bar.ShowAnswer(AgentState.Failed, new string('x', 30) + " " + new string('y', 200)) }, { "pause", () => bar.ShowTask(AgentState.Paused, "You pressed Esc.") } };
                double edge = 0;
                foreach (var s in states)
                {
                    s.Value();
                    Rect at = bar.Home.At;
                    if (right) Check.That(at.Right < Desk.Width / scale - 4 && at.X > middle, s.Key + " is on the right, scale " + scale);
                    else Check.That(Math.Abs(at.X + at.Width / 2 - middle) < 1.01, s.Key + " is in the middle, scale " + scale);
                    if (s.Key == "rest") { Check.That(off(at) > 0 && off(at) + at.Height < 16 && at.Width == at.Height && at.Width < 11, "at rest it is a dot right at the edge, " + place + ", scale " + scale); continue; }
                    if (edge == 0) edge = off(at);
                    Check.That(Math.Abs(off(at) - edge) < .001 && edge > 4 && edge < 12 && bar.Home.Hangs == top, s.Key + " stays at the same edge, " + place + ", scale " + scale);
                    Check.That(bar.Home.Words.Width == (int)Math.Round(at.Width * scale) && bar.Home.Words.Height == (int)Math.Round(at.Height * scale), s.Key + ": the picture of the words has the size of the body, scale " + scale);
                }
                bar.ShowTask(AgentState.Acting, "Click", "Opening the mail");
                Rect works = bar.Home.At;
                bar.ShowListening(true, false);
                Check.Equal(works, bar.Home.At, "it is as small while it listens as while it works, scale " + scale);
            }
        }

        /// <summary>Windows used to take the see-through window for a film. Glide then hid from itself and came back, once a second.</summary>
        public static void GlideDoesNotTakeItselfForAFilm()
        {
            if (Native.IsFullScreen()) return; // Something else fills the screen right now, so this could not be told apart.
            RectI monitor = ScreenCapture.Monitors()[0];
            using (var stage = new Stage(() => { }))
            {
                // Nothing is painted in it, so there is nothing to see.
                stage.Open(monitor, new Rect(100, 100, 10, 10));
                for (int i = 0; i < 100 && !(stage.Handle != IntPtr.Zero && Native.IsWindowVisible(stage.Handle)); i++) Thread.Sleep(20);
                Check.That(Native.IsWindowVisible(stage.Handle), "the window is there");
                Thread.Sleep(300);
                Check.That(!Native.IsFullScreen(), "and Windows does not take it for a film");
            }
        }

        public static void TheBarLeavesWhatClaudeIsAboutToClick()
        {
            ControlBar bar = Placed(1.5);
            bar.ShowTask(AgentState.Acting, "Click", "Opening the mail");
            Rect home = bar.Home.At;
            var middle = new PointI((int)((home.X + home.Width / 2) * 1.5), (int)((home.Y + home.Height / 2) * 1.5));
            bar.Avoid(new[] { middle });
            bar.ShowTask(AgentState.Acting, "Click", "Opening the mail");
            Check.That(!bar.Home.At.Contains(new Point(middle.X / 1.5, middle.Y / 1.5)), "somewhere else");
            bar.Avoid(new PointI[0]);
            bar.ShowTask(AgentState.Acting, "Click", "Opening the mail");
            Check.Equal(home, bar.Home.At, "and back");
            // Something along the whole edge, such as the buttons of a video that fills the screen.
            bar.Avoid(Enumerable.Range(0, 39).Select(i => new PointI(i * 50, 1000)).ToArray());
            bar.ShowTask(AgentState.Acting, "Click", "Opening the mail");
            Check.That(bar.Home.At.Y < 100 && bar.Home.Hangs, "then at the other edge");
            bar.Place = Settings.Top;
            bar.Avoid(Enumerable.Range(0, 39).Select(i => new PointI(i * 50, 30)).ToArray());
            bar.ShowTask(AgentState.Acting, "Click", "Opening the mail");
            Check.That(bar.Home.At.Y > 500 && !bar.Home.Hangs, "and the other way round");
        }

        public static void WhatWasSaidWaitsUntilTheGameIsClosed()
        {
            var bar = new ControlBar();
            Controller c = Unseen(bar);
            Func<string> shown = () => Shown(bar);
            Func<object> waiting = () => Field("_waiting").GetValue(c);
            var game = new ProtectedGame("VALORANT", false);
            const string words = "open the calculator", keeps = "Close VALORANT first: ";
            c.FindGame = () => game;

            Call(c, "Use", words, false);
            Call(c, "OnGameTime");
            Check.Equal(keeps, shown(), "while the game is open");
            Call(c, "Use", "and add 27 and 15", false);
            Check.Equal(words + "\nand add 27 and 15", waiting(), "a second sentence belongs to the first");
            Field("_waitingUntil").SetValue(c, -1L);
            Call(c, "OnGameTime");
            Check.Equal(null, waiting(), "not for ever");

            Call(c, "Use", words, false);
            Call(c, "CloseBar");
            Check.Equal(null, waiting(), "Cancel");

            Call(c, "Use", words, false);
            game = null;
            Call(c, "OnGameTime");
            Check.Equal(keeps, shown(), "the anti-cheat software may need a moment to let go");
            Field("_gameClosedAt").SetValue(c, -20000L);
            Call(c, "OnGameTime");
            Check.Contains("Failed: Windows did not let Glide see", shown(), "then the user is told what is wrong");
            Check.Equal(null, waiting(), "once");

            game = new ProtectedGame("VALORANT", true);
            Call(c, "Use", words, false);
            Check.Contains("Failed: VALORANT is open", shown(), "in the middle of the game a short word is enough");
            Check.Equal(null, waiting(), "and nothing waits");
        }

        public static void SettingsShowTheStateOfThePlan()
        {
            var states = new[]
            {
                ClaudeCode.Judge("{\"loggedIn\":true,\"authMethod\":\"claude.ai\",\"apiProvider\":\"firstParty\",\"subscriptionType\":\"pro\"}"),
                ClaudeCode.Judge("{\"loggedIn\":false,\"authMethod\":\"none\",\"apiProvider\":\"firstParty\"}"),
                ClaudeCode.Check(null, null)
            };
            foreach (ClaudeStatus s in states)
            {
                var w = new MainWindow(Prepare());
                w.ShowSettings(true);
                w.ShowPlan(s);
                Check.Equal(s.Message, Ui.Get<TextBlock>(w.Window, "PlanStatus").Text, "message");
                Check.Equal(s.State != ClaudeState.Missing, Ui.Get<Button>(w.Window, "SignInButton").IsEnabled, "sign-in button, " + s.State);
                Check.Equal(s.IsReady, Ui.Get<Button>(w.Window, "SignOutButton").Visibility == Visibility.Visible, "sign-out button, " + s.State);
                Check.Equal(s.State == ClaudeState.Missing, Ui.Get<Button>(w.Window, "InstallButton").Visibility == Visibility.Visible, "help with installing, " + s.State);
                Save(w.Window, "settings-" + s.State, 600, 1420);
            }
        }

        public static void SettingsShowTheStateOfTheVoice()
        {
            foreach (VoiceState s in Enum.GetValues(typeof(VoiceState)))
            {
                Controller c = Prepare();
                typeof(Controller).GetProperty("Voice").GetSetMethod(true).Invoke(c, new object[] { s });
                typeof(Controller).GetProperty("VoiceProblem").GetSetMethod(true).Invoke(c, new object[] { s == VoiceState.Failed ? "The download failed: no connection." : null });
                var w = new MainWindow(c);
                w.ShowVoice(0.42, "Downloading the speech model");
                string text = Ui.Get<TextBlock>(w.Window, "VoiceStatus").Text;
                Check.That(text.Length > 0, "a sentence for " + s);
                if (s == VoiceState.Missing) Check.Contains(SpeechFiles.Size, text, "says how big the download is before it begins");
                if (s == VoiceState.Downloading) Check.Contains("42%", text, "progress");
                Check.Equal(s == VoiceState.Ready, Ui.Get<Button>(w.Window, "TryVoiceButton").Visibility == Visibility.Visible, "trial, " + s);
                Check.Equal(s == VoiceState.Missing || s == VoiceState.Downloading || s == VoiceState.Failed, Ui.Get<Button>(w.Window, "VoiceButton").Visibility == Visibility.Visible, "download button, " + s);
            }
        }

        private static string Buttons(ControlBar bar)
        {
            return string.Join(",", new[] { bar.Speak, bar.Pause, bar.Resume, bar.Go, bar.Again, bar.Edit, bar.Stop, bar.Close, bar.Message, bar.OpenGlide }.Where(b => b.Visibility == Visibility.Visible).Select(b => (string)b.Content));
        }

        public static void ControlBarShowsEachState()
        {
            Prepare();
            var looks = new Dictionary<string, Action<ControlBar>>
            {
                { "bar-listening|Speak,Stop listening,Open Glide", b => { b.ShowListening(true, false); b.SetMicrophone(true, 0.2f); } },
                { "bar-listening-during-task|Speak,Pause,Stop", b => { b.ShowListening(true, true); b.SetMicrophone(true, 0.05f); } },
                { "bar-check|Speak,Go,Say it again,Edit the text,Close", b => b.ShowCheck("Send Sean the report", "I\u2019m not sure I heard that right. Say \u201Cyes\u201D or press Go, or say it again.", false) },
                { "bar-waiting|Cancel", b => b.ShowWaiting("VALORANT") },
                { "bar-working|Speak,Pause,Stop", b => b.ShowTask(AgentState.Acting, "Click \u201CNew note\u201D (button) in Notes", "Starting a new note") },
                { "bar-paused|Speak,Resume,Stop,Change the instructions", b => b.ShowTask(AgentState.Paused, "You pressed Esc.") },
                { "bar-hands|Speak,Pause,Stop", b => b.ShowTask(AgentState.Waiting, "Glide goes on as soon as you let go of the mouse and keyboard. Esc keeps it paused.", "After you") },
                { "bar-start|Speak,Pause,Stop", b => b.ShowStart() },
                { "bar-rest|Speak,Hide,Open Glide", b => b.ShowRest(true) },
                { "bar-checking|Speak,Pause,Stop", b => b.ShowTask(AgentState.Checking, "You can use the mouse again.", "Done, checking") },
                { "bar-answer|Speak,Close,Open Glide", b => b.ShowAnswer(AgentState.Finished, "Your message to Dana is sent: \u201CRunning ten minutes late, sorry!\u201D") },
                { "bar-approval|Speak,Stop", b => b.ShowApproval(new ApprovalRequest { Title = "Click \u201CPlace order\u201D (button) in Chrome", Reason = "This can cost money, so check the price first.", ClaudeSays = "Orders the desk lamp for 1,299 rupees." }) }
            };
            foreach (var look in looks)
            {
                string[] name = look.Key.Split('|');
                var bar = new ControlBar();
                look.Value(bar);
                Check.Equal(name[1], Buttons(bar), "buttons, " + name[0]);
                Check.Equal(name[0] == "bar-approval", Ui.Get<StackPanel>(bar.Window, "Approval").Visibility == Visibility.Visible, "question, " + name[0]);
                Check.That(bar.Home.At.Width > 0 && (bar.Home.Words != null) == (name[0] != "bar-rest"), "words to paint, " + name[0]);
                if (new[] { "bar-listening", "bar-listening-during-task", "bar-working", "bar-hands", "bar-start", "bar-checking" }.Contains(name[0])) Check.Equal(116.0, bar.Home.At.Width, "the row of signs is always the same, " + name[0]);
                Check.Equal(name[0] != "bar-checking" && name[0] != "bar-start" && name[0] != "bar-listening-during-task", bar.Pause.IsEnabled, "whether it can be paused, " + name[0]);
            }
            // The same bar goes from one state to the next all the time.
            var one = new ControlBar();
            foreach (var look in looks.Concat(looks.Reverse())) { look.Value(one); Check.Equal(look.Key.Split('|')[1], Buttons(one), "after another state, " + look.Key); }
        }
    }
}