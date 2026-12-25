using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Glide.Core
{
    /// <summary>What else could be the reason that the microphone hears words: the PC is playing something, or the user is speaking to another program.</summary>
    public interface ISurroundings : IDisposable
    {
        /// <summary>How loud the PC has been playing since the last call, from 0 to 1.</summary>
        float Playing();
        /// <summary>True if another program has begun to use the microphone since this object was made.</summary>
        bool OthersListen();
        /// <summary>Takes out of it what the PC itself is playing. False if there is nothing else in it.</summary>
        /// <param name="heard">The next piece from the microphone.</param>
        /// <param name="waiting">How many more pieces have come in since.</param>
        bool Clean(float[] heard, int waiting);
    }

    /// <summary>
    /// Tells the user's own voice from the sound of the loudspeakers. Both are only looked at as levels, one for every
    /// piece of sound: words from the loudspeakers get louder and quieter in step with what the PC is playing, a moment later.
    /// </summary>
    public static class Echo
    {
        /// <summary>How many pieces later the microphone may hear what the PC plays. Wireless loudspeakers take a third of a second.</summary>
        public const int Latest = 12;
        /// <summary>Below this nothing is playing that anybody could hear.</summary>
        private const float Audible = 0.004f;

        /// <summary>From 0 to 1: how much what was heard moves in step with what was played.</summary>
        /// <param name="played">Begins <see cref="Latest"/> pieces before what was heard, and ends with it.</param>
        public static double Likeness(float[] heard, float[] played)
        {
            double best = 0;
            double[] h = Soft(heard, 0.002);
            double[] p = Soft(played, Audible);
            for (int late = 0; late <= Latest; late++) best = Math.Max(best, Correlation(h, p, Latest - late));
            return best;
        }

        /// <summary>A tenth of a second is enough: the film may just have begun.</summary>
        public static bool IsPlaying(float[] played) { return played.Count(v => v > Audible) > 3; }

        /// <summary>How loud it is when somebody speaks: the louder quarter of it.</summary>
        public static float Loudness(float[] levels)
        {
            if (levels.Length == 0) return 0;
            return levels.OrderByDescending(v => v).Take(Math.Max(1, levels.Length / 4)).Average();
        }

        /// <summary>As the ear hears it, evened out over three pieces.</summary>
        private static double[] Soft(float[] v, double least)
        {
            double[] log = v.Select(x => Math.Log10(Math.Max(least, x))).ToArray();
            return log.Select((x, i) => (log[Math.Max(0, i - 1)] + x + log[Math.Min(log.Length - 1, i + 1)]) / 3).ToArray();
        }

        private static double Correlation(double[] a, double[] b, int offset)
        {
            double ma = 0, mb = 0, ab = 0, aa = 0, bb = 0;
            for (int i = 0; i < a.Length; i++) { ma += a[i]; mb += b[i + offset]; }
            ma /= a.Length;
            mb /= a.Length;
            for (int i = 0; i < a.Length; i++) { double x = a[i] - ma, y = b[i + offset] - mb; ab += x * y; aa += x * x; bb += y * y; }
            return aa < 1e-6 || bb < 1e-6 ? 0 : ab / Math.Sqrt(aa * bb);
        }
    }

    /// <summary>
    /// The last seconds of what the PC has played, each sample in its place in time. Nothing arrives while nothing is
    /// playing, and the microphone runs by a clock of its own, so both are lined up by the time of day.
    /// </summary>
    public sealed class PlayedSound
    {
        private const int Rate = SpeechEngine.Rate, Room = Rate * 8, WaitMs = 25;
        /// <summary>The loudspeakers are always a little later than this, and so much later it has arrived here.</summary>
        private const int Lead = Rate / 60;
        /// <summary>Two clocks drift apart. So far they may, before it gets lined up anew.</summary>
        private const int Apart = Rate / 40;

        private readonly object _gate = new object();
        private readonly float[] _sound = new float[Room];
        private readonly Func<long> _clock;
        private long _origin = -1, _end;
        private long _given, _shift = long.MinValue, _least = long.MaxValue;
        private int _seen;

        public PlayedSound() : this(() => (long)(Stopwatch.GetTimestamp() * (10000000.0 / Stopwatch.Frequency))) { }

        /// <summary>For tests, which bring their own time, in units of 100 nanoseconds.</summary>
        public PlayedSound(Func<long> clock) { _clock = clock; _origin = clock(); }

        private long Place(long time) { return (time - _origin) * Rate / 10000000; }

        /// <param name="time">When the first sample was played.</param>
        public void Add(float[] part, long time)
        {
            lock (_gate)
            {
                long from = Place(time);
                if (Math.Abs(from - _end) < Rate / 100) from = _end; // The next part: without a seam.
                if (from < 0) return;
                for (long i = Math.Max(_end, from - Room); i < from; i++) _sound[i % Room] = 0;
                for (int i = 0; i < part.Length; i++) _sound[(from + i) % Room] = part[i];
                _end = from + part.Length;
            }
        }

        /// <summary>What was played while the microphone took this piece. Silence where there was none.</summary>
        /// <param name="waiting">How many more pieces have come in since.</param>
        public void At(float[] piece, int waiting)
        {
            _given += piece.Length;
            // The earliest arrival is the truest: a piece may be fetched too late, but never too early.
            long shift = Place(_clock()) - (long)waiting * piece.Length - _given;
            _least = Math.Min(_least, shift);
            if (_shift == long.MinValue || _shift - _least > Apart) _shift = _least;
            if (++_seen >= Rate / piece.Length * 2)
            {
                if (_least - _shift > Apart) _shift = _least; // Some of it got lost on the way.
                _least = long.MaxValue;
                _seen = 0;
            }
            long end = _shift + _given - Lead;
            if (waiting == 0 && IsLate(end)) { var clock = Stopwatch.StartNew(); while (clock.ElapsedMilliseconds < WaitMs && IsLate(end)) Thread.Sleep(1); }
            lock (_gate)
                for (int i = 0; i < piece.Length; i++)
                {
                    long at = end - piece.Length + i;
                    piece[i] = at >= 0 && at < _end && at >= _end - Room ? _sound[at % Room] : 0;
                }
        }

        /// <summary>Something is playing, and the last bit of it has not arrived yet.</summary>
        private bool IsLate(long end) { lock (_gate) return _end < end && _end > end - Rate / 20; }
    }
    /// <summary>
    /// Asks Windows what the PC is playing and which programs have the microphone open. What is played is only there to be
    /// taken out of what the microphone hears: the last seconds are in memory, and nothing is stored or written down.
    /// If Windows does not answer, nothing is playing and nobody else is listening.
    /// </summary>
    public sealed class PcSurroundings : ISurroundings
    {
        private const int Render = 0, Capture = 1, Active = 1, EveryMs = 6, AgainMs = 2000;
        private static readonly int Own = Process.GetCurrentProcess().Id;
        private readonly HashSet<int> _before;
        private readonly object _gate = new object();
        private volatile bool _closed;
        private float _loudest;
        private readonly PlayedSound _played = new PlayedSound();
        private readonly EchoCanceller _canceller = new EchoCanceller();
        private float[] _same = new float[0];

        public PcSurroundings()
        {
            _before = Listeners();
            new Thread(Watch) { IsBackground = true, Name = "Loudness" }.Start();
        }

        /// <summary>A level only counts for the moment, so it has to be asked for all the time.</summary>
        private void Watch()
        {
            IAudioMeterInformation meter = null;
            Loopback sound = null;
            int since = 0;
            while (!_closed)
            {
                try
                {
                    if (sound == null || Environment.TickCount - since > AgainMs)
                    {
                        string now = NameOf(Render);
                        if (sound == null || sound.Device != now)
                        {
                            if (sound != null) sound.Dispose();
                            sound = Loopback.Open(now);
                        }
                    }
                    if (sound != null && !sound.Read(_played)) { sound.Dispose(); sound = null; }
                    // Headphones may have been plugged in in the meantime.
                    if (meter == null || Environment.TickCount - since > AgainMs) { meter = Of<IAudioMeterInformation>(Render, 0); since = Environment.TickCount; }
                    float peak = 0;
                    if (meter == null) Thread.Sleep(500);
                    else if (meter.GetPeakValue(out peak) != 0) meter = null;
                    else lock (_gate) _loudest = Math.Max(_loudest, peak);
                }
                catch (COMException) { meter = null; }
                catch (InvalidCastException) { meter = null; }
                Thread.Sleep(EveryMs);
            }
            if (sound != null) sound.Dispose();
        }

        private static string NameOf(int flow)
        {
            IMMDevice device;
            string name;
            return ((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(flow, 0, out device) == 0 && device.GetId(out name) == 0 ? name : "";
        }

        /// <summary>How much quieter the last second has become without it, in decibels.</summary>
        public double Removed { get { return _canceller.Removed; } }
        /// <summary>How many milliseconds the sound takes from Windows to the loudspeakers and on to the microphone, roughly.</summary>
        public int Delay { get { return _canceller.Delay; } }

        public bool Clean(float[] heard, int waiting)
        {
            if (_same.Length != heard.Length) _same = new float[heard.Length];
            _played.At(_same, waiting);
            return _canceller.Clean(heard, _same);
        }

        public float Playing() { lock (_gate) { float v = _loudest; _loudest = 0; return v; } }
        public bool OthersListen() { return Listeners().Any(p => !_before.Contains(p)); }
        public void Dispose() { _closed = true; }

        /// <summary>The programs, other than this one, that have a microphone open right now.</summary>
        private static HashSet<int> Listeners()
        {
            var found = new HashSet<int>();
            try
            {
                // Programs for talking may use another microphone than all others.
                foreach (int role in new[] { 0, 2 })
                {
                    var manager = Of<IAudioSessionManager2>(Capture, role);
                    IAudioSessionEnumerator all;
                    int count;
                    if (manager == null || manager.GetSessionEnumerator(out all) != 0 || all.GetCount(out count) != 0) continue;
                    for (int i = 0; i < count; i++)
                    {
                        IAudioSessionControl2 one;
                        int state;
                        uint process;
                        if (all.GetSession(i, out one) == 0 && one.GetState(out state) == 0 && state == Active && one.GetProcessId(out process) == 0 && process != Own) found.Add((int)process);
                    }
                }
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            return found;
        }

        /// <summary>What goes to the loudspeakers, as Windows hands it out to programs that ask.</summary>
        private sealed class Loopback : IDisposable
        {
            public string Device;
            private IAudioClient _client;
            private IAudioCaptureClient _sound;
            private float[] _part = new float[0];

            /// <summary>One that stays silent if Windows does not hand it out.</summary>
            public static Loopback Open(string device)
            {
                var one = new Loopback { Device = device };
                var client = Of<IAudioClient>(Render, 0);
                var format = new Format { Tag = 3, Channels = 1, Rate = SpeechEngine.Rate, BytesPerSecond = SpeechEngine.Rate * 4, Align = 4, Bits = 32 };
                Guid id = typeof(IAudioCaptureClient).GUID;
                object found;
                // 0x20000: what is being played. 0x88000000: turned into this format by Windows. Half a second of room.
                if (client == null || client.Initialize(0, 0x88020000, 5000000, 0, ref format, IntPtr.Zero) != 0 || client.GetService(ref id, out found) != 0 || client.Start() != 0) return one;
                one._client = client;
                one._sound = (IAudioCaptureClient)found;
                return one;
            }

            /// <summary>False if the device is gone.</summary>
            public bool Read(PlayedSound to)
            {
                if (_sound == null) return true;
                while (true)
                {
                    IntPtr data;
                    int count, flags;
                    long position, time;
                    int answer = _sound.GetBuffer(out data, out count, out flags, out position, out time);
                    if (answer < 0) return false;
                    if (answer != 0 || count == 0) return true;
                    if (_part.Length != count) _part = new float[count];
                    if ((flags & 2) != 0) Array.Clear(_part, 0, count); else Marshal.Copy(data, _part, 0, count);
                    if (_sound.ReleaseBuffer(count) < 0) return false;
                    to.Add(_part, time);
                }
            }

            public void Dispose() { if (_client != null) _client.Stop(); _client = null; _sound = null; }
        }

        private static T Of<T>(int flow, int role) where T : class
        {
            IMMDevice device;
            object found;
            Guid id = typeof(T).GUID;
            if (((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(flow, role, out device) != 0) return null;
            return device.Activate(ref id, 23, IntPtr.Zero, out found) == 0 ? found as T : null;
        }

        // ----- Windows. Methods that are not used only keep their place. -----

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            void EnumAudioEndpoints();
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid id, int context, IntPtr with, [MarshalAs(UnmanagedType.IUnknown)] out object found);
            void OpenPropertyStore();
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct Format { public short Tag, Channels; public int Rate, BytesPerSecond; public short Align, Bits, Extra; }

        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig] int Initialize(int shared, uint how, long length, long period, ref Format format, IntPtr session);
            void GetBufferSize();
            void GetStreamLatency();
            void GetCurrentPadding();
            void IsFormatSupported();
            void GetMixFormat();
            void GetDevicePeriod();
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            void Reset();
            void SetEventHandle();
            [PreserveSig] int GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object found);
        }

        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out int count, out int flags, out long position, out long time);
            [PreserveSig] int ReleaseBuffer(int count);
            [PreserveSig] int GetNextPacketSize(out int count);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float peak);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            void GetAudioSessionControl();
            void GetSimpleAudioVolume();
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator all);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int i, out IAudioSessionControl2 session);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int state);
            void GetDisplayName();
            void SetDisplayName();
            void GetIconPath();
            void SetIconPath();
            void GetGroupingParam();
            void SetGroupingParam();
            void RegisterAudioSessionNotification();
            void UnregisterAudioSessionNotification();
            void GetSessionIdentifier();
            void GetSessionInstanceIdentifier();
            [PreserveSig] int GetProcessId(out uint process);
        }
    }
}
