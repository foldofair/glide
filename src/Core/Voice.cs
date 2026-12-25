using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace Glide.Core
{
    /// <summary>Where the sound comes from: the microphone, or a recording in tests. 16,000 samples a second, one channel.</summary>
    public interface ISound : IDisposable
    {
        /// <summary>Waits for the next piece and fills the buffer with it. False at the end of a recording, or if the microphone is gone.</summary>
        bool Read(float[] piece);
        /// <summary>How many pieces have come in so far, whether or not they have been read. Any thread may ask, at any time.</summary>
        int Arrived { get; }
    }

    /// <summary>The microphone that is the default one in Windows. It is open for as long as this object lives.</summary>
    public sealed class Microphone : ISound
    {
        private const int Count = 128, HeaderSize = 48, Bytes = SpeechDetector.Piece * 2, Done = 1;
        private readonly AutoResetEvent _arrived = new AutoResetEvent(false);
        private readonly short[] _samples = new short[SpeechDetector.Piece];
        private readonly object _gate = new object();
        private IntPtr _device, _memory;
        private int _read;

        public Microphone()
        {
            var format = new Format { Tag = 1, Channels = 1, Rate = SpeechEngine.Rate, BytesPerSecond = SpeechEngine.Rate * 2, Align = 2, Bits = 16 };
            // 0xFFFFFFFF stands for the default microphone, 0x50000 for "tell me through this event".
            if (waveInOpen(out _device, 0xFFFFFFFF, ref format, _arrived.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x50000) != 0)
            {
                _arrived.Dispose();
                throw new SpeechException("The microphone could not be opened. Check that one is connected, and that Settings > Privacy & security > Microphone lets desktop apps use it.");
            }
            // Four seconds of room, so that nothing gets lost while the engine is busy.
            _memory = Marshal.AllocHGlobal(Count * (HeaderSize + Bytes));
            for (int i = 0; i < Count * HeaderSize; i += 8) Marshal.WriteInt64(_memory, i, 0);
            for (int i = 0; i < Count; i++)
            {
                Marshal.WriteIntPtr(Header(i), 0, Data(i));
                Marshal.WriteInt32(Header(i), 8, Bytes);
                waveInPrepareHeader(_device, Header(i), HeaderSize);
                waveInAddBuffer(_device, Header(i), HeaderSize);
            }
            waveInStart(_device);
        }

        private IntPtr Header(int i) { return IntPtr.Add(_memory, i * HeaderSize); }
        private IntPtr Data(int i) { return IntPtr.Add(_memory, Count * HeaderSize + i * Bytes); }

        public bool Read(float[] piece)
        {
            int next = _read % Count;
            while (!IsDone(next)) if (!_arrived.WaitOne(1500)) return false;
            Marshal.Copy(Data(next), _samples, 0, _samples.Length);
            for (int i = 0; i < _samples.Length; i++) piece[i] = _samples[i] / 32768f;
            lock (_gate)
            {
                _read++;
                return waveInAddBuffer(_device, Header(next), HeaderSize) == 0;
            }
        }

        private bool IsDone(int i) { return (Marshal.ReadInt32(Header(i), 24) & Done) != 0; }

        public int Arrived
        {
            get
            {
                lock (_gate)
                {
                    int n = 0;
                    while (_device != IntPtr.Zero && n < Count && IsDone((_read + n) % Count)) n++;
                    return _read + n;
                }
            }
        }

        public void Dispose()
        {
            IntPtr device;
            lock (_gate) { device = _device; _device = IntPtr.Zero; } // Closing takes a while, and nobody should have to wait for it.
            if (device == IntPtr.Zero) return;
            waveInReset(device);
            for (int i = 0; i < Count; i++) waveInUnprepareHeader(device, Header(i), HeaderSize);
            waveInClose(device);
            Marshal.FreeHGlobal(_memory);
            _arrived.Dispose();
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct Format { public short Tag, Channels; public int Rate, BytesPerSecond; public short Align, Bits, Extra; }

        [DllImport("winmm.dll")]
        private static extern int waveInOpen(out IntPtr device, uint number, ref Format format, IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")]
        private static extern int waveInPrepareHeader(IntPtr device, IntPtr header, int size);
        [DllImport("winmm.dll")]
        private static extern int waveInUnprepareHeader(IntPtr device, IntPtr header, int size);
        [DllImport("winmm.dll")]
        private static extern int waveInAddBuffer(IntPtr device, IntPtr header, int size);
        [DllImport("winmm.dll")]
        private static extern int waveInStart(IntPtr device);
        [DllImport("winmm.dll")]
        private static extern int waveInReset(IntPtr device);
        [DllImport("winmm.dll")]
        private static extern int waveInClose(IntPtr device);
    }

    /// <summary>
    /// Listens to the user and writes down what they say. The microphone is open only from <see cref="Start"/> until
    /// <see cref="Ended"/>. The sound stays in memory, is never stored, and is forgotten right afterwards.
    /// Events arrive on a background thread.
    /// </summary>
    public sealed class Dictation : IDisposable
    {
        /// <summary>After an instruction the microphone stays open this long, so that one can simply go on speaking.</summary>
        public volatile int MoreMs = 2500;
        /// <summary>If nobody says anything at first, it goes on listening for just as long, without a word about it.</summary>
        public volatile bool Patient;
        /// <summary>As long as this is true after an instruction, the microphone stays open however quiet it is.</summary>
        public Func<bool> KeepOpen = () => false;
        /// <summary>What else could be speaking.</summary>
        public Func<ISurroundings> LookAround = () => null;

        private const int NothingMs = 8000, LongestMs = 180000, FirstStepMs = 350, SamplesPerMs = SpeechEngine.Rate / 1000;
        /// <summary>So long ago the user may have begun to speak before it shows that it is them.</summary>
        private const int JoinMs = 1500;
        /// <summary>Nobody needs longer than this to say "stop".</summary>
        private const int RemarkMs = 3500;
        /// <summary>The name comes at the beginning. After this much of a speech, the second before it included, it is not worth looking for any more.</summary>
        private const int NameMs = 3000, NamePauseMs = 700, IdleMs = 8000;
        /// <summary>Longer speeches are written down in parts, each ending at a pause. That keeps every part quick.</summary>
        private const int PartMs = 15000;
        /// <summary>Whoever says no word for that long has finished, even if something still sounds like a voice.</summary>
        private const int NoWordsMs = 1200;
        /// <summary>So much of the end shows whether somebody is still saying words.</summary>
        private const int LatelyMs = 2000;

        private readonly Func<SpeechEngine> _engine;
        private readonly Func<ISound> _open;
        private readonly object _gate = new object();
        private volatile Listening _now;

        /// <summary>The microphone is open: from here on, nothing gets lost.</summary>
        public event Action Opened;
        /// <summary>The words so far, while the user is still speaking.</summary>
        public event Action<string> Heard;
        /// <summary>One finished instruction, and whether the engine was unsure about it.</summary>
        public event Action<Transcript> Said;
        /// <summary>Nobody has said anything yet. It goes on listening, as it does after an instruction.</summary>
        public event Action Settled;
        /// <summary>The microphone is closed again. With a sentence for the user if something went wrong, else null.</summary>
        public event Action<string> Ended;

        /// <summary>
        /// While this is true, nothing counts until somebody calls Glide by its name, which ends it. Everything else is
        /// only looked at for the name, here on this PC, and is forgotten right away.
        /// </summary>
        public volatile bool OnlyByName;
        /// <summary>What counts then even without the name, such as "stop" during a task.</summary>
        public Func<string, bool> CountsAnyway = text => false;

        /// <summary>For listening to "stop" during a task: goes on until told otherwise, and looks only at short remarks.</summary>
        public bool StaysOn;

        /// <param name="engine">Returns the engine once it is loaded. May throw a <see cref="SpeechException"/>.</param>
        /// <param name="open">Opens the microphone.</param>
        public Dictation(Func<SpeechEngine> engine, Func<ISound> open) { _engine = engine; _open = open; }

        private sealed class Listening
        {
            public volatile bool Held, Stopped, Cancelled, IsOpen;
            /// <summary>The user has asked to speak once more while the microphone was still open.</summary>
            public volatile bool Again;
            /// <summary>Where in the sound the user was done with an instruction. On a slow PC, the words before that may still have to be read.</summary>
            public readonly ConcurrentQueue<int> Ends = new ConcurrentQueue<int>();
            /// <summary>The same for the last one.</summary>
            public volatile int StopsAt;
            public volatile ISound Sound;
            /// <summary>Up to now, with the piece that is just coming in.</summary>
            public int Here { get { ISound s = Sound; return s == null ? 0 : s.Arrived + 1; } }
            /// <summary>What is being said right now does not count any more.</summary>
            public volatile bool Forget;
            /// <summary>How loud it is right now, from 0 to 1.</summary>
            public volatile float Level;
        }

        public bool IsListening { get { return _now != null; } }
        /// <summary>It listens, and nobody has told it to stop.</summary>
        public bool IsOpen { get { Listening l = _now; return l != null && !l.Stopped && !l.Cancelled; } }
        public float Level { get { Listening l = _now; return l == null ? 0 : l.Level; } }

        /// <summary>
        /// Listens for an instruction. If the microphone is still open after the last one, it stays open and the time for
        /// saying something begins anew. True in that case.
        /// </summary>
        /// <param name="held">True while a key is held down. A pause then ends nothing; only letting go does.</param>
        public bool Start(bool held)
        {
            lock (_gate)
            {
                Listening old = _now;
                if (old != null && !old.Stopped && !old.Cancelled) { old.Held = held; old.Forget = false; old.Again = true; return old.IsOpen; }
                var l = new Listening { Held = held };
                _now = l;
                new Thread(() => Listen(l)) { IsBackground = true, Name = "Listening" }.Start();
                return false;
            }
        }

        /// <summary>Forgets what is being said, and from now on listens only for Glide's name. Opens the microphone if it is closed. True if it was open.</summary>
        public bool Doze()
        {
            lock (_gate)
            {
                OnlyByName = true;
                bool open = Start(false);
                _now.Again = false;
                _now.Forget = true;
                return open;
            }
        }

        /// <summary>The key was only tapped: from now on, a pause ends the instruction.</summary>
        public void HandsFree() { Listening l = _now; if (l != null) l.Held = false; }

        /// <summary>That was the instruction: it counts at once, without waiting for a pause. The microphone stays open for the next one.</summary>
        public void Now() { Listening l = _now; if (l != null) { l.Ends.Enqueue(l.Here); l.Held = false; } }

        /// <summary>That was all: takes what was said so far and closes the microphone.</summary>
        public void Stop() { Listening l = _now; if (l != null && !l.Stopped) { l.StopsAt = l.Here; l.Stopped = true; } }

        /// <summary>Closes the microphone and forgets what was said.</summary>
        public void Cancel() { Listening l = _now; if (l != null) l.Cancelled = true; }

        public void Dispose() { Cancel(); }

        private void Listen(Listening me)
        {
            string problem = null;
            ISurroundings around = null;
            try
            {
                // The microphone comes first: it keeps the beginning while the engine may still be loading.
                using (ISound sound = _open())
                {
                    me.Sound = sound;
                    me.IsOpen = true;
                    var opened = Opened;
                    if (opened != null) opened();
                    around = LookAround();
                    SpeechEngine engine = _engine();
                    using (SpeechDetector detector = engine.NewDetector()) problem = Hear(me, sound, engine, detector, around);
                }
            }
            catch (SpeechException e) { problem = e.Message; }
            finally { if (around != null) around.Dispose(); }
            bool last, again;
            lock (_gate)
            {
                if (_now == me) _now = null;
                last = _now == null;
                again = last && problem == null && me.Again && !me.Stopped && !me.Cancelled;
            }
            if (again) Start(me.Held); // Asked for in the very moment in which it closed.
            else if (last) Raise(Ended, me.Cancelled ? null : problem);
        }

        /// <summary>What has been said since the last instruction ended.</summary>
        private sealed class Speech
        {
            /// <summary>Text of earlier parts, which will not change any more.</summary>
            public string Before = "";
            public bool Unsure;
            /// <summary>The part being worked on: its sound, its text, and how much of the sound that text covers.</summary>
            public float[] Sound = new float[SpeechEngine.Rate * 20];
            public int Length, Covered;
            public Transcript Now = new Transcript { Text = "" };
            /// <summary>Where speech was last heard in this part, or 0, and where the last word is that is known of.</summary>
            public int Spoken, Word;

            /// <summary>It counts, and the user has seen some of it already.</summary>
            public bool Shown;
            /// <summary>It counts, and has been written down at least once.</summary>
            public bool Counted;
            /// <summary>It goes on for a while already and did not begin with Glide's name, so nobody has to look at the rest.</summary>
            public bool Idle;
            /// <summary>It is something like "stop", which counts although nobody has called Glide.</summary>
            public bool Steers;
            /// <summary>How often in a row it seemed to be the user, although the PC is playing something.</summary>
            public int Votes;
            /// <summary>How loud the loudest second of it was.</summary>
            public float Loudest;

            public string Text { get { return (Before + " " + Now.Text).Trim(); } }

            public void Add(float[] piece)
            {
                if (Length + piece.Length > Sound.Length) Array.Resize(ref Sound, Sound.Length * 2);
                Array.Copy(piece, 0, Sound, Length, piece.Length);
                Length += piece.Length;
            }

            /// <summary>Keeps only the end of it, which counts as written down.</summary>
            public void Forget(int keep)
            {
                int gone = Math.Max(0, Length - keep);
                Array.Copy(Sound, gone, Sound, 0, Length -= gone);
                Spoken = Math.Max(1, Spoken - gone);
                Covered = Length;
            }

            public void NextPart()
            {
                Before = Text;
                Unsure |= Now.Unsure;
                Now = new Transcript { Text = "" };
                Length = Covered = Spoken = Word = 0;
            }
        }

        /// <summary>How loud it was in the room, and how loud the PC was playing, for every piece of the last two minutes.</summary>
        private sealed class Levels
        {
            private const int Room = 4096;
            /// <summary>As the microphone heard it, what was left without the PC's own sound, and how loud that was.</summary>
            private readonly float[] _raw = new float[Room], _heard = new float[Room], _played = new float[Room];
            private int _count;
            /// <summary>In which piece there was last nothing but the PC's own sound, and all of it could be taken out.</summary>
            private int _clean = int.MinValue / 2;
            /// <summary>How loud the user speaks, from the last instruction they had pressed something for. 0 if unknown.</summary>
            private float _voice;

            /// <param name="other">There was something else than the PC's own sound.</param>
            public void Add(float raw, float heard, float played, bool other) { _raw[_count % Room] = raw; _heard[_count % Room] = heard; _played[_count % Room] = played; _count++; if (!other) _clean = _count; }

            private float[] Last(float[] of, int n) { return Enumerable.Range(_count - n, n).Select(i => i < 0 ? 0 : of[i % Room]).ToArray(); }

            public void LearnVoice(int pieces) { _voice = Echo.Loudness(Last(_heard, Math.Min(Room / 2, pieces))); }

            /// <summary>
            /// Whether the last words are the user's, and not from the loudspeakers or from the other end of the room.
            /// Measured with made-up sound: a film comes to a likeness of 0.9 and more, a song to 0.7, and somebody who
            /// talks over them mostly stays below 0.5.
            /// </summary>
            /// <param name="asked">The user has just asked to speak. If nothing is playing, it can only be them.</param>
            /// <param name="unclear">Some of what is playing may be in it.</param>
            public bool IsUser(int pieces, bool asked, out bool playing, out bool unclear)
            {
                // Between one and two seconds. Less says nothing about where a sound comes from, and more would still
                // show the film after the user has begun to speak.
                int n = Math.Max(36, Math.Min(62, pieces));
                float[] heard = Last(_heard, n), played = Last(_played, n + Echo.Latest);
                playing = Echo.IsPlaying(played);
                unclear = false;
                if (asked && !playing) return true;
                int own = Math.Min(n, Math.Max(8, pieces));
                float loud = Echo.Loudness(Last(_heard, own));
                // Somebody in the room is about as loud as the film. What could not be taken out of the film is much quieter than it was.
                if (loud < _voice * (playing ? 0.3f : 0.15f) || playing && loud < Echo.Loudness(Last(_raw, own)) * 0.2f) return false;
                double likeness = playing ? Echo.Likeness(heard, played) : 0;
                unclear = likeness > 0.5 && _count - _clean > 600;
                return likeness < (WasClean(pieces) ? CleanLimit : 0.7);
            }

            private const double CleanLimit = 0.9;
            /// <summary>Right before these words nothing was left of what the PC plays. So whatever there is now is most likely the user.</summary>
            private bool WasClean(int pieces) { return _count - _clean <= pieces + 60; }

            /// <summary>
            /// Whether the user has finished, although there is still a voice: one that follows what the PC plays, or one
            /// that is much further away. For when the sound of the PC could not be taken out.
            /// </summary>
            public bool IsSomebodyElse(Speech s)
            {
                float now = Echo.Loudness(Last(_heard, 30));
                s.Loudest = Math.Max(s.Loudest, now);
                if (now < s.Loudest * 0.2f) return true;
                float[] played = Last(_played, 50 + Echo.Latest);
                return Echo.IsPlaying(played) && Echo.Likeness(Last(_heard, 50), played) > (WasClean(s.Length / SpeechDetector.Piece) ? CleanLimit : 0.75);
            }
        }

        private string Hear(Listening me, ISound sound, SpeechEngine engine, SpeechDetector detector, ISurroundings around)
        {
            var levels = new Levels();
            // Words only count if they are the user's. If nobody had pressed anything, they also have to be meant for Glide.
            Func<Speech, bool, bool, bool> counts = (x, over, asked) =>
            {
                bool playing, unclear;
                if (around == null || x.Shown) return true;
                if (!levels.IsUser(x.Length / SpeechDetector.Piece, asked, out playing, out unclear) || !asked && around.OthersListen()) { x.Votes = 0; return false; }
                x.Unsure |= unclear;
                return ++x.Votes >= (playing && !over ? 2 : 1);
            };
            var piece = new float[SpeechDetector.Piece];
            var clock = new System.Diagnostics.Stopwatch();
            var s = new Speech();
            bool any = StaysOn, silent = true; // Nobody has asked that one to listen.
            int waited = 0, total = 0, step = FirstStepMs;
            Action write = () =>
            {
                Transcript now = engine.Transcribe(s.Sound, s.Length);
                if (now.Text.Length > 0) { s.Now = now; s.Word = now.LastMs * SamplesPerMs; } // A single word is sometimes there at first and gone with the silence after it.
                s.Covered = s.Length;
            };
            // Whatever has been said by now is all of it.
            Action close = () =>
            {
                if (OnlyByName) return;
                if (s.Spoken > 0 && s.Covered <= s.Spoken && counts(s, true, !any)) write();
                any |= Finish(s, any, levels);
                s = new Speech();
            };

            int read = 0, end;
            while (!me.Cancelled)
            {
                if (me.Again) { me.Again = false; any = StaysOn; waited = total = 0; if (s.Idle || !s.Shown && s.Text.Length > 0) s = new Speech(); } // That was for somebody else.
                if (me.Forget) { me.Forget = false; any = true; s = new Speech(); }
                if (!sound.Read(piece)) break;
                while (me.Ends.TryPeek(out end) && read >= end) { me.Ends.TryDequeue(out end); close(); }
                if (me.Stopped && read >= me.StopsAt) break;
                read++;
                // Until the end that the user has set, a pause ends nothing.
                bool held = me.Held || me.Stopped || !me.Ends.IsEmpty;
                float raw = piece.Max(v => Math.Abs(v));
                silent &= raw == 0;
                bool user = around == null || around.Clean(piece, sound.Arrived - read);
                me.Level = piece.Max(v => Math.Abs(v));
                levels.Add(raw, me.Level, around == null ? 0 : around.Playing(), user);
                s.Add(piece);
                total += piece.Length;
                if (!StaysOn && !OnlyByName && total > LongestMs * SamplesPerMs) break;
                user &= detector.Hears(piece);
                if (user && s.Shown && around != null && !held) user = !levels.IsSomebodyElse(s);
                if (user) s.Spoken = s.Length;
                if (s.Spoken == 0)
                {
                    // Nobody is speaking. Only the last second is kept, for the engine to see how speech begins.
                    if (s.Length > SpeechEngine.Rate) Array.Copy(s.Sound, piece.Length, s.Sound, 0, s.Length -= piece.Length);
                    if (any && s.Before.Length == 0) { total = 0; if (KeepOpen()) { waited = 0; continue; } }
                    waited += piece.Length;
                    if (held || StaysOn) continue;
                    if (s.Before.Length > 0) { if (waited > PauseMs(s.Before) * SamplesPerMs) { any |= Finish(s, any, levels); s = new Speech(); waited = 0; } }
                    else if (waited > (any ? MoreMs : NothingMs) * SamplesPerMs)
                    {
                        // A microphone that sends nothing at all is worth a word, though.
                        if (any || !Patient || silent) break;
                        any = true;
                        waited = 0;
                        var settled = Settled;
                        if (settled != null) settled();
                    }
                    continue;
                }
                waited = 0;

                int quiet = s.Length - s.Spoken;
                if (s.Idle || StaysOn && s.Length > RemarkMs * SamplesPerMs)
                {
                    // Somebody is having a conversation. After a while the name may come up in the middle of it.
                    if (quiet > 0 || s.Idle && s.Length > IdleMs * SamplesPerMs) s = new Speech();
                    else if (!s.Idle) s.Length = s.Spoken = RemarkMs * SamplesPerMs + 1;
                    continue;
                }
                // Finding out whose words they are takes no time, so it does not have to wait on a slow PC. Writing them down does.
                int pace = s.Counted ? step : FirstStepMs;
                if (quiet > 0 ? s.Covered <= s.Spoken : Heard != null && s.Length - s.Covered >= pace * SamplesPerMs)
                {
                    // Before anything holds up the task or shows up on the screen. While only the name counts, that comes later.
                    if (OnlyByName ? around != null && around.OthersListen() : !counts(s, quiet > 0, !any))
                    {
                        // As long as it goes on, the user may still join in, or may just have done so.
                        if (quiet > 0) s = new Speech(); else s.Forget(JoinMs * SamplesPerMs);
                        continue;
                    }
                    s.Counted = true;
                    if (s.Shown && quiet == 0)
                    {
                        // After the first words, it only matters whether more of them come. All of it is written down at the end.
                        if (s.Length - s.Word <= NoWordsMs * SamplesPerMs) continue;
                        if (!held)
                        {
                            Transcript lately = engine.Transcribe(s.Sound, s.Length, Math.Max(0, s.Length - LatelyMs * SamplesPerMs));
                            s.Word = SpokenCommands.IsNothing(lately.Text) ? 0 : lately.LastMs * SamplesPerMs;
                        }
                        if (held || s.Length - s.Word <= NoWordsMs * SamplesPerMs) { s.Covered = s.Length; Raise(Heard, s.Text); continue; }
                    }
                    clock.Restart();
                    write();
                    // Leaves the PC time for other things. A name comes at the beginning, so the longer it goes on, the less there is to find out.
                    step = Math.Max(FirstStepMs, Math.Max((int)clock.ElapsedMilliseconds * 2, OnlyByName ? s.Length / SamplesPerMs / 3 : 0));
                    if (me.Forget || me.Cancelled) continue;
                    // A fan or people next door can sound like somebody who goes on speaking, but there are no words in it.
                    int wordless = s.Length - s.Now.LastMs * SamplesPerMs;
                    bool over = quiet == 0 && !held && wordless > NoWordsMs * SamplesPerMs;
                    if (over && SpokenCommands.IsNothing(s.Text))
                    {
                        s.Now = new Transcript { Text = "" };
                        s.Forget(JoinMs * SamplesPerMs);
                        step = NoWordsMs;
                        continue;
                    }
                    s.Now.Drowned = over;
                    if (over) s.Spoken = Math.Max(1, s.Length - (quiet = wordless));
                    if (OnlyByName)
                    {
                        // Whoever says exactly that name means Glide, unless it comes out of the loudspeakers. What only
                        // sounds like it could be about anybody, so it has to be the user's voice.
                        bool called = SpokenCommands.IsCalled(s.Text) ? !levels.IsSomebodyElse(s) : quiet > 0 && SpokenCommands.AfterName(s.Text) != null && counts(s, true, false);
                        if (!called)
                        {
                            s.Steers = quiet > 0 && CountsAnyway(s.Text) && counts(s, true, false);
                            s.Idle = !s.Steers && s.Length > NameMs * SamplesPerMs;
                            // Whatever follows must not get in the way of a "stop". "Go on" may be the beginning of something else.
                            if (over || s.Steers && SpokenCommands.In(s.Text) != SpokenCommand.GoOn) { if (s.Steers) Finish(s, true, levels); s = new Speech(); }
                            continue;
                        }
                        lock (_gate)
                        {
                            if (me.Forget) continue; // The user has sent it to sleep just now.
                            OnlyByName = false;
                        }
                        total = 0;
                    }
                    // A "yeah" may be nothing but a noise, and the task should not wait for that.
                    if (s.Now.Text.Length > 0 && !SpokenCommands.IsNothing(s.Text)) { s.Shown = true; Raise(Heard, s.Text); }
                    if (over && s.Now.Text.Length == 0) { any |= Finish(s, any, levels); s = new Speech(); continue; }
                }
                if (quiet == 0) continue;
                if (OnlyByName)
                {
                    // On its own the name is easily misheard. Together with what comes after a short pause it is not.
                    if (quiet <= (s.Steers ? PauseMs(s.Text) - SpeechDetector.EndsAfterMs : s.Text.Split(' ').Length > 2 ? 0 : NamePauseMs) * SamplesPerMs) continue;
                    if (s.Steers) Finish(s, true, levels);
                    s = new Speech();
                }
                else if (s.Now.Text.Length == 0) s.NextPart(); // It sounded like speech, but there are no words in it.
                else if (StaysOn || !held && quiet > (PauseMs(s.Text) - SpeechDetector.EndsAfterMs) * SamplesPerMs) { any |= Finish(s, any, levels); s = new Speech(); }
                else if (s.Length > PartMs * SamplesPerMs) s.NextPart();
            }

            if (me.Cancelled) return null;
            close();
            if (any || me.Stopped && !me.Held && !silent) return null; // Whoever switches it off knows that they said nothing.
            return silent && total > SpeechEngine.Rate ? "Your microphone sends no sound at all. Check whether it is muted, and that Settings > Privacy & security > Microphone lets desktop apps use it."
                : "I didn\u2019t hear any words.";
        }

        /// <summary>Passes on what was said. False if that was nothing.</summary>
        /// <param name="unasked">Nobody had pressed anything for it.</param>
        private bool Finish(Speech s, bool unasked, Levels levels)
        {
            if (s.Text.Length == 0) return false;
            if (!unasked) levels.LearnVoice(s.Length / SpeechDetector.Piece);
            var h = Said;
            if (h != null) h(new Transcript { Text = s.Text, Unsure = s.Unsure || s.Now.Unsure || SpokenCommands.IsOddWord(s.Text), Unasked = unasked, Drowned = s.Now.Drowned, LateMs = Math.Max(0, s.Length - s.Spoken) / SamplesPerMs });
            return true;
        }

        private static void Raise(Action<string> e, string s) { if (e != null) e(s); }

        private static readonly HashSet<string> Unfinished = new HashSet<string>((
            "and or but to the a an of for with that then in on at from into my your his her their our this these those because so if is are was when while where who which what how " +
            "not no please like as by about um uh er hmm").Split(' '));

        /// <summary>
        /// How long a pause has to be for the instruction to be over. Short after a sentence that is complete, longer
        /// when it obviously goes on: "Send a message to ..."
        /// </summary>
        public static int PauseMs(string text)
        {
            string t = (SpokenCommands.AfterName(text) ?? text).TrimEnd();
            if (t.Length == 0) return text.Length == 0 ? 1000 : 1600; // Only the name so far: most people go on.
            char end = t[t.Length - 1];
            string last = Regex.Match(t.ToLowerInvariant(), "[a-z']+(?=[^a-z']*$)").Value;
            // "Open ... the settings." Nobody is done after the first word.
            if (end == ',' || end == ':' || Unfinished.Contains(last) && SpokenCommands.In(t) == SpokenCommand.None || Regex.IsMatch(t, "^((hey|okay|ok|please),? )?(hey|open|search|find|type|write|click|send|show|tell|put|add|move)[^a-z]*$", RegexOptions.IgnoreCase)) return 1600;
            return end == '.' || end == '?' || end == '!' ? 550 : 800;
        }
    }

    public enum SpokenCommand { None, Stop, Forget, Pause, GoOn, Yes, No, Clear, Enough }

    /// <summary>Short remarks that steer Glide itself and are not instructions for Claude.</summary>
    public static class SpokenCommands
    {
        private static readonly Dictionary<string, SpokenCommand> Known = new Dictionary<string, SpokenCommand>();

        static SpokenCommands()
        {
            Add(SpokenCommand.Stop, "stop,stop it,stop that,stop now,stop stop");
            Add(SpokenCommand.Forget, "cancel,cancel that,cancel it,never mind,nevermind,forget it,forget that,abort");
            Add(SpokenCommand.Pause, "pause,pause now,wait,wait wait,hold on,hang on,wait a second,wait a moment,wait a minute");
            Add(SpokenCommand.GoOn, "go on,continue,carry on,resume,keep going");
            Add(SpokenCommand.Yes, "yes,yeah,yep,yes please,sure,okay,ok,go ahead,yes go ahead,do it,yes do it,correct,that's right,approve,go");
            Add(SpokenCommand.No, "no,nope,no thanks,don't,do not,don't do it,don't do that,decline,wrong");
            Add(SpokenCommand.Enough, "that's all,that is all,that's it,that'll be all,that will be all,that was all,that's all thanks,that's all thank you,that's it thanks,that's it thank you,thanks,thank you,thank you very much,thank you so much,thanks a lot,many thanks,great thanks,great thank you,perfect thanks,perfect thank you,okay thanks,okay thank you,ok thanks,ok thank you,no that's all,no thank you that's all,nothing else,i'm done,we're done,stop listening,don't listen,goodbye,good bye,bye,bye bye,okay bye,ok bye");
            Add(SpokenCommand.Clear, "clear,clear it,clear that,clear everything,clear the screen,clear my screen,clean the screen,erase,erase it,erase that,erase everything,wipe it,wipe that,wipe the screen,get rid of it,get rid of that,remove the drawing,remove the drawings,remove the text");
        }

        private static void Add(SpokenCommand c, string all) { foreach (string s in all.Split(',')) Known.Add(s, c); }

        public static SpokenCommand In(string text)
        {
            SpokenCommand c;
            return Known.TryGetValue(Regex.Replace(Plain(AfterName(text) ?? text), "( please| glide)+$", ""), out c) ? c : SpokenCommand.None;
        }

        private static string Plain(string text)
        {
            return Regex.Replace(Regex.Replace(text.ToLowerInvariant().Replace('\u2019', '\''), "[^a-z0-9' ]", " "), " +", " ").Trim();
        }

        private static readonly HashSet<string> Words = new HashSet<string>((
            "undo redo send save close next back previous copy paste cut refresh reload scroll enter submit delete open minimize minimise maximize maximise quit exit search play mute unmute help done again").Split(' '));

        /// <summary>
        /// True for a single word that is no instruction, such as "Seven." This is what a mumbled "send it" can turn
        /// into, so it counts as unclear.
        /// </summary>
        public static bool IsOddWord(string text)
        {
            string t = Plain(text);
            return t.Length > 0 && t.IndexOf(' ') < 0 && !Known.ContainsKey(t) && !Words.Contains(t) && !IsNothing(t);
        }

        private static readonly HashSet<string> Fillers = new HashSet<string>("uh um hmm hm mm mhm mm-hmm ah oh er huh eh ooh wow yeah bye okay ok hey you thanks so".Split(' '));

        private static readonly Regex Name = new Regex("^\\W*((hey|hay|hai|hi|high|hello|yo|ok|okay|oh|so|and|now|please|well|um|uh|yeah|yes|yep|no|right|alright)\\W+){0,2}glide(?![a-z'])", RegexOptions.IgnoreCase);

        /// <summary>
        /// What the engine makes of the name at the beginning: "Clyde", "Galide", "High glide", "Haglide". Taken
        /// from 756 recordings of nine sentences. What could as well be an ordinary word only counts after a "hey" or the like.
        /// </summary>
        private static readonly Regex Alike = new Regex(
            "^\\W*((hey|hay|hai|hi|high|hello|yo|ok|okay)\\W+)?(g[aeo]?l(i|y|ai|ia|ie|aie)(d|de|ded|te|ght)|c(o?ll?)(i|y|ia)de?|gly|glaud)(?![a-z'])" +
            "|^\\W*(hey|hay|hai|hi|high|hello|yo|ok|okay)\\W+(g[aeo]?l(i|ai|aiv|ive|otted)|clive|claude|(light|live|lide)(?=,))(?![a-z'])" +
            "|^\\W*h(a|e|i|y|ai|ay|ey)(g|k|c)[aeo]?[lw](i|y|ai|ia)(d|de|te|ght|ve|fe|se)(?![a-z'])" +
            "|^\\W*h[ai]ke\\W+(glide|light|life|lies|live)(?![a-z'])", RegexOptions.IgnoreCase);

        /// <summary>It begins with exactly that name.</summary>
        public static bool IsCalled(string text) { return Name.IsMatch(text.Replace('\u2019', '\'')); }

        /// <summary>What is said to Glide after calling it by its name: "Hey Glide, open YouTube." Null if nobody has called it.</summary>
        public static string AfterName(string text)
        {
            string t = text.Replace('\u2019', '\'');
            Match m = Name.Match(t);
            if (!m.Success) m = Alike.Match(t);
            return m.Success ? Regex.Replace(text.Substring(m.Length), "^\\W+", "") : null;
        }

        /// <summary>True for sounds and bits such as "Uh." or "Yeah.", which nobody means as an instruction.</summary>
        public static bool IsNothing(string text)
        {
            return Regex.Matches(text.ToLowerInvariant(), "[a-z'\\-]+").Cast<Match>().All(m => Fillers.Contains(m.Value)) && !Regex.IsMatch(text, "[0-9]");
        }
    }
}
