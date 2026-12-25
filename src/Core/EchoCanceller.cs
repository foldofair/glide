using System;

namespace Glide.Core
{
    /// <summary>
    /// Takes what the PC is playing out of what the microphone hears, so that the user is left. It learns by itself how
    /// the sound gets from the loudspeakers to the microphone (a partitioned Kalman filter in the frequency domain, which
    /// does not lose its way while somebody talks over the film) and then turns down what little is left of it.
    /// </summary>
    public sealed class EchoCanceller
    {
        /// <summary>16 milliseconds at a time, and how much later than that the sound may still arrive: 0.42 seconds.</summary>
        private const int Block = 256, Size = Block * 2, Bins = Block + 1, Parts = 26;
        private const double Keep = 0.9995, Least = 1e-9, Other = 0.1;

        private readonly Fourier _fft = new Fourier(Size);
        // The way through the room, how unsure it is, and what was played lately, each for every part and frequency.
        private readonly double[][] _wayR = Many(), _wayI = Many(), _doubt = Many(), _playedR = Many(), _playedI = Many();
        private readonly double[] _played = new double[Size], _near = new double[Bins];
        // Room for calculating, which would otherwise be a megabyte of new memory every second.
        private readonly double[] _r = new double[Size], _i = new double[Size], _er = new double[Bins], _ei = new double[Bins];
        private readonly double[] _sumR = new double[Size], _sumI = new double[Size], _power = new double[Bins];
        private readonly double[] _window = new double[Size], _left = new double[Size], _echo = new double[Size], _tail = new double[Block];
        private readonly double[] _leftPower = new double[Bins], _echoPower = new double[Bins], _leftMean = new double[Bins], _echoMean = new double[Bins], _gain = new double[Bins];
        private readonly double[] _together = new double[Bins], _alone = new double[Bins];
        private int _newest, _silent = int.MaxValue / 2;
        private double _heardSum, _cleanSum, _heardPeak, _now, _gate = 1;
        private int _since;

        public EchoCanceller()
        {
            for (int i = 0; i < Size; i++) _window[i] = Math.Sin(Math.PI * (i + 0.5) / Size);
            for (int p = 0; p < Parts; p++) for (int k = 0; k < Bins; k++) _doubt[p][k] = 1;
            for (int k = 0; k < Bins; k++) _gain[k] = 1;
        }

        private static double[][] Many() { var a = new double[Parts][]; for (int i = 0; i < Parts; i++) a[i] = new double[Bins]; return a; }

        /// <summary>By how much it has made the last second or so quieter, in decibels.</summary>
        public double Removed { get { return 10 * Math.Log10((_heardSum + Least) / (_cleanSum + Least)); } }

        /// <summary>When the sound of the PC arrives, in milliseconds.</summary>
        public int Delay
        {
            get
            {
                int best = 0;
                double most = 0;
                for (int p = 0; p < Parts; p++)
                {
                    double sum = 0;
                    for (int k = 0; k < Bins; k++) sum += _wayR[p][k] * _wayR[p][k] + _wayI[p][k] * _wayI[p][k];
                    if (sum > most) { most = sum; best = p; }
                }
                return best * Block * 1000 / SpeechEngine.Rate;
            }
        }

        /// <summary>Changes what was heard into what is left of it, 16 milliseconds later. False if that is only a leftover of what the PC plays.</summary>
        /// <param name="heard">Its length is a multiple of 256 samples.</param>
        /// <param name="played">What the PC played at the same time.</param>
        public bool Clean(float[] heard, float[] played)
        {
            bool other = false;
            for (int at = 0; at < heard.Length; at += Block) other |= Step(heard, played, at);
            return other;
        }

        private bool Step(float[] heard, float[] played, int at)
        {
            double loud = 0;
            for (int i = 0; i < Block; i++) loud = Math.Max(loud, Math.Abs(played[at + i]));
            _silent = loud > 1e-5 ? 0 : _silent + 1;

            Array.Copy(_left, Block, _left, 0, Block);
            Array.Copy(_echo, Block, _echo, 0, Block);
            Array.Copy(_played, Block, _played, 0, Block);
            for (int i = 0; i < Block; i++) _played[Block + i] = played[at + i];

            // Nothing has been playing for longer than any of it could still be heard.
            bool on = _silent <= Parts + 2;
            if (on) Learn(heard, at);
            else for (int i = 0; i < Block; i++) { _left[Block + i] = heard[at + i]; _echo[Block + i] = 0; }

            double before = 0, after = 0;
            for (int i = 0; i < Block; i++) before += heard[at + i] * (double)heard[at + i];
            TurnDown(heard, at, on);
            for (int i = 0; i < Block; i++) after += heard[at + i] * (double)heard[at + i];
            _heardSum += (before - _heardSum) / 60;
            _cleanSum += (after - _cleanSum) / 60;

            // Somebody in the room is about as loud as the film. What is left of the film is much quieter than it was just now.
            _heardPeak = Math.Max(before, _heardPeak * 0.965);
            _now += (after - _now) * 0.4;
            bool other = !on || _now > Other * _heardPeak;
            _since = other ? 0 : _since + 1;
            other = _since < 10; // Words have quiet places as well.
            double gate = other ? 1 : 0.15;
            for (int i = 0; i < Block; i++) { _gate += (gate - _gate) * (gate > _gate ? 0.05 : 0.004); heard[at + i] *= (float)_gate; }
            return other;
        }

        private void Learn(float[] heard, int at)
        {
            _newest = (_newest + Parts - 1) % Parts;
            Array.Copy(_played, _r, Size);
            Array.Clear(_i, 0, Size);
            _fft.Run(_r, _i, false);
            Array.Copy(_r, _playedR[_newest], Bins);
            Array.Copy(_i, _playedI[_newest], Bins);

            // What should arrive, if the room is what it seems to be.
            double[] sr = _sumR, si = _sumI, power = _power;
            Array.Clear(sr, 0, Size);
            Array.Clear(si, 0, Size);
            Array.Clear(power, 0, Bins);
            for (int p = 0; p < Parts; p++)
            {
                double[] xr = _playedR[(_newest + p) % Parts], xi = _playedI[(_newest + p) % Parts], wr = _wayR[p], wi = _wayI[p], d = _doubt[p];
                for (int k = 0; k < Bins; k++)
                {
                    sr[k] += wr[k] * xr[k] - wi[k] * xi[k];
                    si[k] += wr[k] * xi[k] + wi[k] * xr[k];
                    power[k] += d[k] * (xr[k] * xr[k] + xi[k] * xi[k]);
                }
            }
            Mirror(sr, si);
            _fft.Run(sr, si, true);
            Array.Clear(_r, 0, Size);
            Array.Clear(_i, 0, Size);
            for (int i = 0; i < Block; i++)
            {
                _echo[Block + i] = sr[Block + i];
                _r[Block + i] = _left[Block + i] = heard[at + i] - sr[Block + i];
            }

            // Where it was wrong, the way through the room gets corrected, the less so the more somebody else is speaking.
            _fft.Run(_r, _i, false);
            Array.Copy(_r, _er, Bins);
            Array.Copy(_i, _ei, Bins);
            for (int k = 0; k < Bins; k++)
            {
                double e = _er[k] * _er[k] + _ei[k] * _ei[k];
                _near[k] += (e - _near[k]) * (e > _near[k] ? 0.5 : 0.1);
            }
            for (int p = 0; p < Parts; p++)
            {
                double[] xr = _playedR[(_newest + p) % Parts], xi = _playedI[(_newest + p) % Parts], wr = _wayR[p], wi = _wayI[p], d = _doubt[p];
                for (int k = 0; k < Bins; k++)
                {
                    double x = xr[k] * xr[k] + xi[k] * xi[k], step = d[k] / (0.5 * power[k] + _near[k] + Least);
                    _r[k] = step * (xr[k] * _er[k] + xi[k] * _ei[k]);
                    _i[k] = step * (xr[k] * _ei[k] - xi[k] * _er[k]);
                    d[k] = Keep * Keep * (1 - 0.5 * step * x) * d[k] + (1 - Keep * Keep) * (wr[k] * wr[k] + wi[k] * wi[k]);
                }
                Mirror(_r, _i);
                _fft.Run(_r, _i, true);
                Array.Clear(_r, Block, Block);
                Array.Clear(_i, 0, Size);
                _fft.Run(_r, _i, false);
                for (int k = 0; k < Bins; k++) { wr[k] = Keep * (wr[k] + _r[k]); wi[k] = Keep * (wi[k] + _i[k]); }
            }
        }

        /// <summary>Loudspeakers and rooms are not quite as simple as that. What is left moves in step with the echo, and that shows how much it is.</summary>
        private void TurnDown(float[] heard, int at, bool on)
        {
            for (int i = 0; i < Size; i++) { _r[i] = _left[i] * _window[i]; _i[i] = _echo[i] * _window[i]; }
            _fft.Run(_r, _i, false); // Both at once: one as the real part, one as the imaginary part.
            double[] lr = _sumR, li = _sumI;
            for (int k = 0; k < Bins; k++)
            {
                int m = (Size - k) % Size;
                lr[k] = (_r[k] + _r[m]) / 2;
                li[k] = (_i[k] - _i[m]) / 2;
                double er = (_i[k] + _i[m]) / 2, ei = (_r[m] - _r[k]) / 2;
                double l = lr[k] * lr[k] + li[k] * li[k], e = er * er + ei * ei;
                if (on)
                {
                    double a = l - _leftMean[k], b = e - _echoMean[k];
                    _leftMean[k] += 0.05 * a;
                    _echoMean[k] += 0.05 * b;
                    _together[k] += 0.02 * (a * b - _together[k]);
                    _alone[k] += 0.02 * (b * b - _alone[k]);
                }
                _leftPower[k] = l;
                _echoPower[k] = Math.Max(e, 0.6 * _echoPower[k]);
            }
            for (int k = 0; k < Bins; k++)
            {
                double g = 1;
                if (on)
                {
                    double t = 0, o = Least * Least;
                    for (int j = Math.Max(0, k - 4); j <= Math.Min(Bins - 1, k + 4); j++) { t += _together[j]; o += _alone[j]; }
                    double leak = Math.Max(0.004, Math.Min(1, t / o));
                    g = Math.Max(0.03, 1 - 2.5 * leak * _echoPower[k] / (_leftPower[k] + Least));
                }
                _gain[k] += (g - _gain[k]) * (g < _gain[k] ? 0.7 : 0.5);
                _r[k] = lr[k] * _gain[k];
                _i[k] = li[k] * _gain[k];
            }
            Mirror(_r, _i);
            _fft.Run(_r, _i, true);
            for (int i = 0; i < Block; i++)
            {
                heard[at + i] = (float)(_tail[i] + _r[i] * _window[i]);
                _tail[i] = _r[Block + i] * _window[Block + i];
            }
        }

        private static void Mirror(double[] r, double[] i) { for (int k = 1; k < Block; k++) { r[Size - k] = r[k]; i[Size - k] = -i[k]; } }

        /// <summary>The fast Fourier transform.</summary>
        private sealed class Fourier
        {
            private readonly int _n;
            private readonly int[] _place;
            private readonly double[] _cos, _sin;

            public Fourier(int n)
            {
                _n = n;
                _place = new int[n];
                _cos = new double[n / 2];
                _sin = new double[n / 2];
                for (int i = 1; i < n; i++) _place[i] = _place[i >> 1] >> 1 | ((i & 1) != 0 ? n >> 1 : 0);
                for (int i = 0; i < n / 2; i++) { _cos[i] = Math.Cos(2 * Math.PI * i / n); _sin[i] = Math.Sin(2 * Math.PI * i / n); }
            }

            public void Run(double[] r, double[] i, bool back)
            {
                for (int k = 0; k < _n; k++)
                {
                    int p = _place[k];
                    if (p <= k) continue;
                    double t = r[k]; r[k] = r[p]; r[p] = t;
                    t = i[k]; i[k] = i[p]; i[p] = t;
                }
                for (int half = 1, step = _n / 2; half < _n; half *= 2, step /= 2)
                    for (int from = 0; from < _n; from += half * 2)
                        for (int k = 0, w = 0; k < half; k++, w += step)
                        {
                            int a = from + k, b = a + half;
                            double c = _cos[w], s = back ? _sin[w] : -_sin[w];
                            double tr = r[b] * c - i[b] * s, ti = r[b] * s + i[b] * c;
                            r[b] = r[a] - tr; i[b] = i[a] - ti;
                            r[a] += tr; i[a] += ti;
                        }
                if (back) for (int k = 0; k < _n; k++) { r[k] /= _n; i[k] /= _n; }
            }
        }
    }
}
