namespace LibFopSLop.Client.Voice
{
    /// <summary>
    /// The voice output an audio device pulls: the sum of one <see cref="VoicePlayback"/> per open connection. Each voice
    /// server mixes its own region into one stream, so estate voice next to a region border plays the agent's region and
    /// up to eight neighbours at once (the official viewer plays every connection's track through one device). Gain is
    /// applied once here; the streams run at unity. Adding or removing a stream is copy-on-write, so the device thread
    /// never takes a lock.
    /// </summary>
    public sealed class VoiceMix : IVoiceAudioSource
    {
        private readonly object _gate = new();
        private IVoiceAudioSource[] _streams = [];
        private float[] _scratch = [];
        private float _level;
        private float _peak;

        /// <summary>Output gain (1 = unity).</summary>
        public float Volume { get; set; } = 1f;

        /// <summary>Muted output still decodes every stream (levels stay current) but plays silence.</summary>
        public bool Muted { get; set; }

        /// <summary>Receives every buffer exactly as it is played (after gain), the echo canceller's far-end reference.</summary>
        public VoiceEchoCanceller? EchoReference { get; set; }

        /// <summary>The streams being mixed (snapshot).</summary>
        public IReadOnlyList<IVoiceAudioSource> Streams => Volatile.Read(ref _streams);

        public void Add(IVoiceAudioSource stream)
        {
            lock (_gate)
            {
                if (Array.IndexOf(_streams, stream) < 0)
                {
                    Volatile.Write(ref _streams, [.. _streams, stream]);
                }
            }
        }

        public void Remove(IVoiceAudioSource stream)
        {
            lock (_gate)
            {
                var index = Array.IndexOf(_streams, stream);
                if (index >= 0)
                {
                    var next = new IVoiceAudioSource[_streams.Length - 1];
                    _streams.AsSpan(0, index).CopyTo(next);
                    _streams.AsSpan(index + 1).CopyTo(next.AsSpan(index));
                    Volatile.Write(ref _streams, next);
                }
            }
        }

        /// <summary>The least any playing stream can supply without concealing (see <see cref="IVoiceAudioSource.BufferedFrames"/>).</summary>
        public int BufferedFrames
        {
            get
            {
                var least = int.MaxValue;
                foreach (var stream in Volatile.Read(ref _streams))
                {
                    least = Math.Min(least, stream.BufferedFrames);
                }

                return least;
            }
        }

        /// <summary>Counters summed over the streams; buffer, delay, jitter and levels are the largest of them.</summary>
        public VoicePlaybackStats Stats
        {
            get
            {
                long received = 0, late = 0, duplicates = 0, lost = 0, fec = 0, concealed = 0, underruns = 0, trimmed = 0, errors = 0;
                int buffered = 0, target = 0;
                double jitter = 0;
                var playing = false;
                foreach (var source in Volatile.Read(ref _streams))
                {
                    if (source is not VoicePlayback stream)
                    {
                        continue;
                    }

                    var stats = stream.Stats;
                    received += stats.PacketsReceived;
                    late += stats.Late;
                    duplicates += stats.Duplicates;
                    lost += stats.Lost;
                    fec += stats.FecRecovered;
                    concealed += stats.Concealed;
                    underruns += stats.Underruns;
                    trimmed += stats.Trimmed;
                    errors += stats.DecodeErrors;
                    buffered = Math.Max(buffered, stats.BufferedMs);
                    target = Math.Max(target, stats.TargetDelayMs);
                    jitter = Math.Max(jitter, stats.JitterMs);
                    playing |= stats.Playing;
                }

                return new VoicePlaybackStats(received, late, duplicates, lost, fec, concealed, underruns, trimmed, errors,
                    buffered, target, jitter, Volatile.Read(ref _level), Volatile.Read(ref _peak), playing);
            }
        }

        private static void AddInto(Span<float> target, ReadOnlySpan<float> source)
        {
            var vectors = System.Runtime.InteropServices.MemoryMarshal.Cast<float, System.Numerics.Vector<float>>(target);
            var sources = System.Runtime.InteropServices.MemoryMarshal.Cast<float, System.Numerics.Vector<float>>(source);
            for (var i = 0; i < vectors.Length; i++)
            {
                vectors[i] += sources[i];
            }

            for (var i = vectors.Length * System.Numerics.Vector<float>.Count; i < target.Length; i++)
            {
                target[i] += source[i];
            }
        }

        private static void Scale(Span<float> target, float gain)
        {
            var vectors = System.Runtime.InteropServices.MemoryMarshal.Cast<float, System.Numerics.Vector<float>>(target);
            for (var i = 0; i < vectors.Length; i++)
            {
                vectors[i] *= gain;
            }

            for (var i = vectors.Length * System.Numerics.Vector<float>.Count; i < target.Length; i++)
            {
                target[i] *= gain;
            }
        }

        /// <inheritdoc />
        public void Read(Span<float> stereo)
        {
            var streams = Volatile.Read(ref _streams);
            if (streams.Length == 0)
            {
                stereo.Clear();
            }
            else
            {
                streams[0].Read(stereo);
                if (streams.Length > 1)
                {
                    if (_scratch.Length < stereo.Length)
                    {
                        _scratch = new float[stereo.Length];
                    }

                    var scratch = _scratch.AsSpan(0, stereo.Length);
                    for (var index = 1; index < streams.Length; index++)
                    {
                        streams[index].Read(scratch);
                        AddInto(stereo, scratch);
                    }
                }
            }

            var sum = 0.0;
            var peak = 0f;
            for (var i = 0; i < stereo.Length; i++)
            {
                var sample = stereo[i];
                sum += sample * sample;
                var magnitude = Math.Abs(sample);
                if (magnitude > peak)
                {
                    peak = magnitude;
                }
            }

            Volatile.Write(ref _level, stereo.Length > 0 ? (float)Math.Sqrt(sum / stereo.Length) : 0f);
            Volatile.Write(ref _peak, Math.Max(peak, _peak * 0.95f));
            var gain = Muted ? 0f : Volume;
            if (gain != 1f)
            {
                Scale(stereo, gain);
            }

            EchoReference?.PushRender(stereo);
        }
    }
}
