namespace LibFopSLop.Client.Sounds
{
    /// <summary>
    /// How coarsely a spectrum may be rounded before it is heard: the energy of half-Bark bands, spread to their neighbours,
    /// less a distance that is larger for tones than for noise, and never below the threshold of hearing.
    /// </summary>
    internal sealed class VorbisMasking
    {
        private const double BandsPerBark = 2;
        private const int FlatnessReach = 5;
        private const double NoiseDistance = 6.5;
        private const double ToneDistance = 27;

        /// <summary>
        /// Low bands are only a few lines wide, so close tones cannot be told from noise there; more is asked of all of them,
        /// less and less up to this height in Bark (about 4 kHz).
        /// </summary>
        private const double LowDistance = 16;
        private const double LowEnd = 17;

        /// <summary>The flatness, in decibels, that noise reaches after the smoothing here, and that a clear tone has.</summary>
        private const double NoiseFlatness = 2.5;
        private const double ToneFlatness = 11;

        /// <summary>The level in decibels that a full-scale sound is assumed to be played at.</summary>
        private const double FullScaleLevel = 108;

        private readonly int _bins;
        private readonly int[] _bandStarts;
        private readonly double[] _quiet;
        private readonly double[] _power;
        private readonly double[] _allowed;
        private readonly double[] _noiseDistances;
        private readonly double _toneDistance;

        /// <param name="extraDistance">More precision in decibels than the masking asks for.</param>
        public VorbisMasking(int bins, int sampleRate, double extraDistance)
        {
            _bins = bins;
            _quiet = new double[bins];
            _power = new double[bins];
            var starts = new List<int>();
            var last = -1;
            for (var bin = 0; bin < bins; bin++)
            {
                var hertz = (bin + 0.5) * sampleRate / (2.0 * bins);
                var band = (int)(Bark(hertz) * BandsPerBark);
                if (band != last)
                {
                    starts.Add(bin);
                    last = band;
                }

                var kilohertz = Math.Max(0.06, hertz / 1000);
                var level = (3.64 * Math.Pow(kilohertz, -0.8)) - (6.5 * Math.Exp(-0.6 * Math.Pow(kilohertz - 3.3, 2))) + (0.0006 * Math.Pow(kilohertz, 4));
                _quiet[bin] = Math.Pow(10, (Math.Min(level, FullScaleLevel) - FullScaleLevel) / 10) / 4;
            }

            _bandStarts = [.. starts, bins];
            _allowed = new double[starts.Count];
            _toneDistance = ToneDistance + extraDistance;
            _noiseDistances = [.. starts.Select(bin => NoiseDistance + extraDistance + (LowDistance * Math.Max(0, 1 - (Bark((bin + 0.5) * sampleRate / (2.0 * bins)) / LowEnd))))];
        }

        /// <summary>The step size for each line of the spectrum.</summary>
        public void Steps(ReadOnlySpan<float> spectrum, Span<float> steps)
        {
            for (var bin = 0; bin < _bins; bin++)
            {
                // A tone moves between a line and its neighbours from block to block; together they stay
                var slope = (bin + 1 < _bins ? spectrum[bin + 1] : 0) - (bin > 0 ? spectrum[bin - 1] : 0);
                _power[bin] = (((double)spectrum[bin] * spectrum[bin]) + ((double)slope * slope)) / 3 + 1e-14;
            }

            for (var band = 0; band < _allowed.Length; band++)
            {
                var from = _bandStarts[band];
                var to = _bandStarts[band + 1];
                var mean = Mean(from, to);
                var distance = _noiseDistances[band] + ((_toneDistance - _noiseDistances[band]) * Tonality(from, to));
                _allowed[band] = mean * Math.Pow(10, -distance / 10);
            }

            // Louder low bands hide what is above them better than the other way round
            var spread = 0.0;
            Span<double> heard = stackalloc double[_allowed.Length];
            for (var band = 0; band < _allowed.Length; band++)
            {
                spread = Math.Max(_allowed[band], spread * Math.Pow(10, -1.2 / BandsPerBark));
                heard[band] = spread;
            }

            spread = 0;
            for (var band = _allowed.Length - 1; band >= 0; band--)
            {
                spread = Math.Max(_allowed[band], spread * Math.Pow(10, -2.7 / BandsPerBark));
                heard[band] = Math.Max(heard[band], spread);
            }

            for (var band = 0; band < _allowed.Length; band++)
            {
                for (var bin = _bandStarts[band]; bin < _bandStarts[band + 1]; bin++)
                {
                    // Rounding to steps of size s adds noise of s * s / 12
                    steps[bin] = (float)Math.Sqrt(12 * Math.Max(heard[band], _quiet[bin]));
                }
            }
        }

        private double Mean(int from, int to)
        {
            var sum = 0.0;
            for (var bin = from; bin < to; bin++)
            {
                sum += _power[bin];
            }

            return sum / (to - from);
        }

        /// <summary>0 for noise, 1 for a tone: how far the geometric mean is below the plain one around the band.</summary>
        private double Tonality(int from, int to)
        {
            from = Math.Max(0, from - FlatnessReach);
            to = Math.Min(_bins, to + FlatnessReach);
            var logarithms = 0.0;
            for (var bin = from; bin < to; bin++)
            {
                logarithms += Math.Log10(_power[bin]);
            }

            var flatness = 10 * (Math.Log10(Mean(from, to)) - (logarithms / (to - from)));
            return Math.Clamp((flatness - NoiseFlatness) / (ToneFlatness - NoiseFlatness), 0, 1);
        }

        private static double Bark(double hertz) =>
            (13.1 * Math.Atan(0.00074 * hertz)) + (2.24 * Math.Atan(1.85e-8 * hertz * hertz)) + (1e-4 * hertz);
    }
}
