using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Glide.Core
{
    /// <summary>What was said, as far as the engine can tell.</summary>
    public struct Transcript
    {
        public string Text;
        /// <summary>The engine was guessing. This is what another language, mumbling or a very noisy room looks like.</summary>
        public bool Unsure;
        /// <summary>Nobody had asked Glide to listen for this. The microphone was still open from the instruction before.</summary>
        public bool Unasked;
        /// <summary>How many milliseconds after the last word it counted as finished.</summary>
        public int LateMs;
        /// <summary>No pause followed, only a sound without words that went on, such as people next door.</summary>
        public bool Drowned;
        /// <summary>Where in the sound the last word is, in milliseconds.</summary>
        public int LastMs;
    }

    /// <summary>The speech engine cannot be used. The message is for the user.</summary>
    public sealed class SpeechException : Exception
    {
        public SpeechException(string message) : base(message) { }
    }

    /// <summary>
    /// Speech recognition on this PC, without the internet: NVIDIA's Parakeet Unified model, run by the open source
    /// engine sherpa-onnx. It writes down what it hears and is not a chat model, so it does not make up sentences.
    /// </summary>
    public sealed class SpeechEngine : IDisposable
    {
        public const int Rate = 16000;
        private readonly object _gate = new object();
        private readonly string _folder;
        private IntPtr _recognizer;

        /// <summary>Takes a second or two. Throws a <see cref="SpeechException"/> if it cannot be used.</summary>
        /// <param name="threads">How many processor cores it may use. 0 means half of them, up to eight.</param>
        public SpeechEngine(string folder, int threads = 0)
        {
            _folder = folder;
            // Checked first, because the engine ends the whole program over a missing file.
            if (!SpeechFiles.AreIn(folder)) throw new SpeechException("The files for speech recognition are missing or incomplete.");
            // Loaded by their full path: Windows has an older onnxruntime.dll of its own, which must not be picked.
            foreach (string library in new[] { "onnxruntime.dll", Library })
                if (LoadLibraryEx(Path.Combine(folder, library), IntPtr.Zero, 8) == IntPtr.Zero)
                    throw new SpeechException("Windows could not load " + library + " (error " + Marshal.GetLastWin32Error() + ").");
            using (var text = new NativeText())
            {
                var c = new RecognizerConfig
                {
                    SampleRate = Rate, FeatureSize = 80, Encoder = text.Of(Path.Combine(folder, "encoder.int8.onnx")), Decoder = text.Of(Path.Combine(folder, "decoder.int8.onnx")),
                    Joiner = text.Of(Path.Combine(folder, "joiner.int8.onnx")), Tokens = text.Of(Path.Combine(folder, "tokens.txt")), Threads = threads > 0 ? threads : Math.Max(2, Math.Min(8, Environment.ProcessorCount / 2)),
                    Provider = text.Of(Thrifty(folder)), ModelType = text.Of("nemo_transducer"), Method = text.Of("greedy_search"), Paths = 4
                };
                _recognizer = SherpaOnnxCreateOfflineRecognizer(ref c);
            }
            if (_recognizer == IntPtr.Zero) throw new SpeechException("The speech engine did not start.");
            Transcribe(new float[Rate], Rate); // The first time is slow, so it had better be now.
        }

        /// <summary>
        /// Two habits of the engine that only a file can change. While its threads wait for each other they run in
        /// circles, which takes up to four times the processor and makes nothing faster. And it keeps all the memory that
        /// the longest sentence so far has taken, which is half a gigabyte.
        /// </summary>
        private static string Thrifty(string folder)
        {
            const string thrifty = "SessionConfig.session.intra_op.allow_spinning=0\nEnableCpuMemArena=0\n";
            string file = Path.Combine(folder, "engine.txt");
            try { if (!File.Exists(file) || File.ReadAllText(file) != thrifty) File.WriteAllText(file, thrifty); }
            catch (IOException) { return "cpu"; }
            catch (UnauthorizedAccessException) { return "cpu"; }
            return "cpu:" + file;
        }

        /// <summary>Writes down what is said in the first samples of a recording. Empty if there are no words in it.</summary>
        /// <param name="from">Leaves out what comes before.</param>
        public Transcript Transcribe(float[] samples, int count, int from = 0)
        {
            lock (_gate)
            {
                if (_recognizer == IntPtr.Zero) return new Transcript { Text = "" };
                IntPtr stream = SherpaOnnxCreateOfflineStream(_recognizer);
                try
                {
                    // It wants to hear that the last word is over. Without the silence, a short one such as "Stop" is often lost.
                    var all = new float[count - from + Rate / 2];
                    Array.Copy(samples, from, all, 0, count - from);
                    SherpaOnnxAcceptWaveformOffline(stream, Rate, all, all.Length);
                    SherpaOnnxDecodeOfflineStream(_recognizer, stream);
                    IntPtr p = SherpaOnnxGetOfflineStreamResult(stream);
                    if (p == IntPtr.Zero) return new Transcript { Text = "" };
                    try
                    {
                        var r = (Result)Marshal.PtrToStructure(p, typeof(Result));
                        var sure = new float[r.LogProbs == IntPtr.Zero ? 0 : r.Count];
                        if (sure.Length > 0) Marshal.Copy(r.LogProbs, sure, 0, sure.Length);
                        string said = NativeText.Read(r.Text).Replace("<unk>", "").Trim();
                        var last = new[] { (count - from) / (float)Rate };
                        if (r.Times != IntPtr.Zero && r.Pieces != IntPtr.Zero)
                        {
                            int n = r.Count - 1; // A full stop may come long after the last word.
                            while (n > 0 && !NativeText.Read(Marshal.ReadIntPtr(r.Pieces, n * IntPtr.Size)).Any(char.IsLetterOrDigit)) n--;
                            if (n >= 0) Marshal.Copy(IntPtr.Add(r.Times, n * 4), last, 0, 1);
                        }
                        return new Transcript { Text = said, LastMs = (int)(last[0] * 1000) + from / (Rate / 1000), Unsure = sure.Length > 0 && WasGuessing(sure.Average(), sure.Min(), said.Split(' ').Length) };
                    }
                    finally { SherpaOnnxDestroyOfflineRecognizerResult(p); }
                }
                finally { SherpaOnnxDestroyOfflineStream(stream); }
            }
        }

        /// <summary>
        /// Was the engine guessing? The limits come from the recordings that this engine was chosen with: they ask about
        /// 7 of 595 correct texts, and about every recording in another language. Short remarks score lower by nature.
        /// </summary>
        /// <param name="mean">How sure it was on average: 0 is certain, and the lower the less so.</param>
        /// <param name="lowest">The same for the bit it was least sure about.</param>
        private static bool WasGuessing(float mean, float lowest, int words)
        {
            return words < 4 ? mean < -0.35f || lowest < -1.3f : mean < -0.165f || lowest < -1.0f;
        }

        public SpeechDetector NewDetector() { return new SpeechDetector(_folder); }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_recognizer != IntPtr.Zero) SherpaOnnxDestroyOfflineRecognizer(_recognizer);
                _recognizer = IntPtr.Zero;
            }
        }

        // ----- sherpa-onnx 2.0.4, 64 bit. Only the settings in use are named. The others stay zero, which means "not set". -----

        internal const string Library = "sherpa-onnx-c-api.dll";
        private const CallingConvention C = CallingConvention.Cdecl;

        [StructLayout(LayoutKind.Explicit, Size = 640)]
        private struct RecognizerConfig
        {
            [FieldOffset(0)] public int SampleRate;
            [FieldOffset(4)] public int FeatureSize;
            [FieldOffset(8)] public IntPtr Encoder;
            [FieldOffset(16)] public IntPtr Decoder;
            [FieldOffset(24)] public IntPtr Joiner;
            [FieldOffset(104)] public IntPtr Tokens;
            [FieldOffset(112)] public int Threads;
            [FieldOffset(120)] public IntPtr Provider;
            [FieldOffset(128)] public IntPtr ModelType;
            [FieldOffset(544)] public IntPtr Method;
            [FieldOffset(552)] public int Paths;
        }

        [StructLayout(LayoutKind.Explicit, Size = 128)]
        private struct Result
        {
            [FieldOffset(0)] public IntPtr Text;
            [FieldOffset(8)] public IntPtr Times;
            [FieldOffset(16)] public int Count;
            [FieldOffset(32)] public IntPtr Pieces;
            [FieldOffset(80)] public IntPtr LogProbs;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string file, IntPtr zero, uint flags);
        [DllImport(Library, CallingConvention = C)]
        private static extern IntPtr SherpaOnnxCreateOfflineRecognizer(ref RecognizerConfig config);
        [DllImport(Library, CallingConvention = C)]
        private static extern void SherpaOnnxDestroyOfflineRecognizer(IntPtr recognizer);
        [DllImport(Library, CallingConvention = C)]
        private static extern IntPtr SherpaOnnxCreateOfflineStream(IntPtr recognizer);
        [DllImport(Library, CallingConvention = C)]
        private static extern void SherpaOnnxDestroyOfflineStream(IntPtr stream);
        [DllImport(Library, CallingConvention = C)]
        private static extern void SherpaOnnxAcceptWaveformOffline(IntPtr stream, int rate, float[] samples, int count);
        [DllImport(Library, CallingConvention = C)]
        private static extern void SherpaOnnxDecodeOfflineStream(IntPtr recognizer, IntPtr stream);
        [DllImport(Library, CallingConvention = C)]
        private static extern IntPtr SherpaOnnxGetOfflineStreamResult(IntPtr stream);
        [DllImport(Library, CallingConvention = C)]
        private static extern void SherpaOnnxDestroyOfflineRecognizerResult(IntPtr result);
    }

    /// <summary>
    /// Tells whether somebody is speaking right now (the Silero model). Only then are words looked for, so that
    /// coughs, typing, fans and music do not turn into text.
    /// </summary>
    public sealed class SpeechDetector : IDisposable
    {
        /// <summary>How many samples it wants at a time: 32 milliseconds.</summary>
        public const int Piece = 512;
        /// <summary>Speech counts as over after this much silence.</summary>
        public const int EndsAfterMs = 200;
        private IntPtr _detector;

        internal SpeechDetector(string folder)
        {
            using (var text = new NativeText())
            {
                var c = new DetectorConfig
                {
                    Model = text.Of(Path.Combine(folder, "silero_vad.onnx")), Threshold = 0.5f, MinSilence = EndsAfterMs / 1000f, MinSpeech = 0.2f, Window = Piece, MaxSpeech = 60,
                    SampleRate = SpeechEngine.Rate, Threads = 1, Provider = text.Of("cpu")
                };
                _detector = SherpaOnnxCreateVoiceActivityDetector(ref c, 70);
            }
            if (_detector == IntPtr.Zero) throw new SpeechException("The speech detector did not start.");
        }

        /// <summary>Takes the next piece of sound. True while somebody is speaking.</summary>
        public bool Hears(float[] piece)
        {
            SherpaOnnxVoiceActivityDetectorAcceptWaveform(_detector, piece, Piece);
            while (SherpaOnnxVoiceActivityDetectorEmpty(_detector) == 0) SherpaOnnxVoiceActivityDetectorPop(_detector);
            return SherpaOnnxVoiceActivityDetectorDetected(_detector) != 0;
        }

        public void Dispose()
        {
            if (_detector != IntPtr.Zero) SherpaOnnxDestroyVoiceActivityDetector(_detector);
            _detector = IntPtr.Zero;
        }

        private const CallingConvention C = CallingConvention.Cdecl;

        [StructLayout(LayoutKind.Explicit, Size = 88)]
        private struct DetectorConfig
        {
            [FieldOffset(0)] public IntPtr Model;
            [FieldOffset(8)] public float Threshold;
            [FieldOffset(12)] public float MinSilence;
            [FieldOffset(16)] public float MinSpeech;
            [FieldOffset(20)] public int Window;
            [FieldOffset(24)] public float MaxSpeech;
            [FieldOffset(32)] public int SampleRate;
            [FieldOffset(36)] public int Threads;
            [FieldOffset(40)] public IntPtr Provider;
        }

        [DllImport(SpeechEngine.Library, CallingConvention = C)]
        private static extern IntPtr SherpaOnnxCreateVoiceActivityDetector(ref DetectorConfig config, float bufferSeconds);
        [DllImport(SpeechEngine.Library, CallingConvention = C)]
        private static extern void SherpaOnnxDestroyVoiceActivityDetector(IntPtr detector);
        [DllImport(SpeechEngine.Library, CallingConvention = C)]
        private static extern void SherpaOnnxVoiceActivityDetectorAcceptWaveform(IntPtr detector, float[] samples, int count);
        [DllImport(SpeechEngine.Library, CallingConvention = C)]
        private static extern int SherpaOnnxVoiceActivityDetectorDetected(IntPtr detector);
        [DllImport(SpeechEngine.Library, CallingConvention = C)]
        private static extern int SherpaOnnxVoiceActivityDetectorEmpty(IntPtr detector);
        [DllImport(SpeechEngine.Library, CallingConvention = C)]
        private static extern void SherpaOnnxVoiceActivityDetectorPop(IntPtr detector);
    }

    /// <summary>Texts handed to the engine, which wants UTF-8. They are freed together once it has read them.</summary>
    internal sealed class NativeText : IDisposable
    {
        private readonly List<IntPtr> _all = new List<IntPtr>();

        public IntPtr Of(string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s + "\0");
            IntPtr p = Marshal.AllocHGlobal(b.Length);
            _all.Add(p);
            Marshal.Copy(b, 0, p, b.Length);
            return p;
        }

        public static string Read(IntPtr p)
        {
            if (p == IntPtr.Zero) return "";
            int n = 0;
            while (Marshal.ReadByte(p, n) != 0) n++;
            var b = new byte[n];
            Marshal.Copy(p, b, 0, n);
            return Encoding.UTF8.GetString(b);
        }

        public void Dispose() { foreach (IntPtr p in _all) Marshal.FreeHGlobal(p); }
    }
}
