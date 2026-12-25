using System;
using System.Threading;
using System.Threading.Tasks;

namespace Glide.Core
{
    /// <summary>Thrown inside an action when the user pauses or takes over. Held keys are released on the way out.</summary>
    public sealed class UserInterruptException : Exception
    {
        public UserInterruptException() : base("Paused by the user.") { }
    }

    /// <summary>Why a task is held up, which also says what ends it.</summary>
    public enum PauseKind
    {
        /// <summary>The user wants it to wait until they say otherwise.</summary>
        Held,
        /// <summary>The user is busy with the mouse or the keyboard. It goes on as soon as their hands are off.</summary>
        Hands,
        /// <summary>The user has to type a password. It goes on as soon as they have.</summary>
        Password
    }

    /// <summary>
    /// The one switch every part of a run obeys. Pause and Stop may be called from any thread,
    /// including the keyboard/mouse hook, and take effect before the next single input event.
    /// </summary>
    public sealed class RunControl : IDisposable
    {
        private readonly object _gate = new object();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private TaskCompletionSource<bool> _resume;
        private volatile bool _paused;
        private volatile bool _stopped;
        private volatile PauseKind _kind;
        private int _epoch;

        public event Action Changed;
        public string PauseReason { get; private set; }
        public string StopReason { get; private set; }

        public bool IsPaused { get { return _paused; } }
        public PauseKind Kind { get { return _kind; } }
        /// <summary>Held up only until the user is done with something. Nobody has to press anything.</summary>
        public bool IsPassing { get { return _paused && _kind != PauseKind.Held; } }
        public bool IsStopped { get { return _stopped; } }
        public CancellationToken StopToken { get { return _stop.Token; } }
        /// <summary>Goes up on every pause, and whenever the user has done something. Anything planned under an older number is out of date.</summary>
        public int Epoch { get { return Volatile.Read(ref _epoch); } }

        public void Pause(string reason, PauseKind kind = PauseKind.Held)
        {
            lock (_gate)
            {
                // What would go on by itself can still be held.
                if (_stopped || _paused && (_kind == PauseKind.Held || kind != PauseKind.Held)) return;
                _kind = kind;
                PauseReason = reason;
                if (!_paused)
                {
                    _paused = true;
                    _epoch++;
                    _resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
            Raise();
        }

        /// <summary>The user did something while only the check was left. That is no reason to pause, but the last picture is out of date.</summary>
        public void Touched() { lock (_gate) if (!_paused && !_stopped) _epoch++; }

        public void Resume() { End(null); }

        /// <summary>The user is done. That ends the pause it was about, but neither a later one nor one that is held by now.</summary>
        /// <param name="epoch">The <see cref="Epoch"/> of that pause.</param>
        public void GoOn(int epoch) { End(epoch); }

        private void End(int? passing)
        {
            TaskCompletionSource<bool> r;
            lock (_gate)
            {
                if (_stopped || !_paused || passing.HasValue && (_kind == PauseKind.Held || _epoch != passing.Value)) return;
                _paused = false;
                PauseReason = null;
                r = _resume;
                _resume = null;
            }
            r.TrySetResult(true);
            Raise();
        }

        public void Stop(string reason)
        {
            TaskCompletionSource<bool> r;
            lock (_gate)
            {
                if (_stopped) return;
                _stopped = true;
                StopReason = reason;
                r = _resume;
                _resume = null;
            }
            // Cancel off this thread: the caller may be the input hook, which must return at once.
            // The _stopped flag above already blocks any further input.
            ThreadPool.QueueUserWorkItem(delegate { try { _stop.Cancel(); } catch (ObjectDisposedException) { } });
            if (r != null) r.TrySetResult(true);
            Raise();
        }

        /// <summary>Called immediately before each input event.</summary>
        public void Checkpoint()
        {
            if (_stopped) throw new OperationCanceledException("Stopped.");
            if (_paused) throw new UserInterruptException();
        }

        public async Task WaitWhilePausedAsync()
        {
            while (true)
            {
                Task wait;
                lock (_gate)
                {
                    if (_stopped) throw new OperationCanceledException("Stopped.");
                    if (!_paused) return;
                    wait = _resume.Task;
                }
                await wait.ConfigureAwait(false);
            }
        }

        /// <summary>Sleeps in short slices so that Pause and Stop are felt right away.</summary>
        public void Sleep(int milliseconds)
        {
            var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (true)
            {
                Checkpoint();
                double left = (until - DateTime.UtcNow).TotalMilliseconds;
                if (left <= 0) return;
                Thread.Sleep((int)Math.Min(15, Math.Max(1, left)));
            }
        }

        private void Raise()
        {
            var h = Changed;
            if (h != null) ThreadPool.QueueUserWorkItem(delegate { h(); });
        }

        public void Dispose() { _stop.Dispose(); }
    }
}
