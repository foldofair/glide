using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Glide.Core;

namespace Glide.Tests
{
    /// <summary>
    /// Fails if understanding speech takes much more of the PC again than it has to. The limits compare the PC with
    /// itself, so they mean the same on a slow one. Runs with test.cmd --speed.
    /// </summary>
    [Suite(Speed = true)]
    public static class SpeedTests
    {
        private static readonly string[] Orders =
        {
            "Open the settings.", "Pause the video.", "Scroll down.", "Search for red running shoes and open the first result.",
            "Write a short letter to my landlord and tell him that the heating in the kitchen has not worked since Monday."
        };
        private static SpeechEngine _engine;
        private static SpeechEngine Engine { get { return _engine ?? (_engine = new SpeechEngine(VoiceTests.Folder())); } }
        private static void Finish() { if (_engine != null) _engine.Dispose(); }

        private static double Processor() { using (Process me = Process.GetCurrentProcess()) return me.TotalProcessorTime.TotalMilliseconds; }
        private static double Memory() { using (Process me = Process.GetCurrentProcess()) return me.PrivateMemorySize64 / 1048576.0; }

        private static float[] Sound(int seconds) { float[] one = VoiceTests.Speak(Orders[4]); return Enumerable.Range(0, seconds * SpeechEngine.Rate).Select(i => one[i % one.Length]).ToArray(); }

        public static void TheEngineDoesNotRunInCircles()
        {
            float[] sound = Sound(2);
            Engine.Transcribe(sound, sound.Length);
            double before = Processor();
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 12; i++) Engine.Transcribe(sound, sound.Length);
            double busy = (Processor() - before) / clock.Elapsed.TotalMilliseconds;
            int threads = Math.Max(2, Math.Min(8, Environment.ProcessorCount / 2));
            Console.WriteLine("      two seconds of speech: " + clock.ElapsedMilliseconds / 12 + " ms, " + busy.ToString("0.0") + " cores busy (limit " + threads + ")");
            Check.That(busy <= threads, "more cores are busy than it has threads: " + busy.ToString("0.0"));
        }

        public static void ALongSentenceDoesNotKeepItsMemory()
        {
            Engine.Transcribe(new float[SpeechEngine.Rate], SpeechEngine.Rate);
            double before = Memory();
            float[] sound = Sound(15);
            Engine.Transcribe(sound, sound.Length);
            double more = Memory() - before;
            Console.WriteLine("      after a sentence of 15 seconds: " + more.ToString("0") + " MB more (limit 100)");
            Check.That(more < 100, more.ToString("0") + " MB stay behind");
        }

        public static void NothingIsWrittenDownAgainAndAgain()
        {
            var all = new List<float>(VoiceTests.Quiet(1));
            foreach (string s in Orders) { all.AddRange(VoiceTests.Speak(s)); all.AddRange(VoiceTests.Quiet(1.5)); }
            float[] sound = all.ToArray();
            Engine.Transcribe(sound, sound.Length);
            double start = Processor();
            Engine.Transcribe(sound, sound.Length);
            double once = Processor() - start;
            int said = 0;
            using (var ended = new ManualResetEventSlim())
            using (var d = new Dictation(() => Engine, () => new Recording(sound)) { KeepOpen = () => true })
            {
                d.Heard += s => { };
                d.Said += s => said++;
                d.Ended += p => ended.Set();
                start = Processor();
                d.Start(false);
                Check.That(ended.Wait(60000), "it ends");
            }
            double times = (Processor() - start) / once;
            Console.WriteLine("      five instructions take " + times.ToString("0.0") + " times the work of writing them down once (limit 4)");
            Check.Equal(Orders.Length, said, "instructions");
            Check.That(times < 4, "that is " + times.ToString("0.0") + " times the work");
        }
    }
}