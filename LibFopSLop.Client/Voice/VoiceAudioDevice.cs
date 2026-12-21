namespace LibFopSLop.Client.Voice
{
    /// <summary>Pulled by an audio device's render thread: fill <paramref name="stereo"/> with 48 kHz interleaved stereo floats.</summary>
    public interface IVoiceAudioSource
    {
        /// <summary>Fills the whole buffer (silence when nothing is playing). Called on the device thread; must not block.</summary>
        void Read(Span<float> stereo);
    }

    /// <summary>
    /// A 48 kHz audio endpoint for voice. Implementations are OS specific (WASAPI first; Core Audio, AAudio and PulseAudio
    /// later); everything above this interface is cross-platform.
    /// </summary>
    public interface IVoiceAudioDevice : IDisposable
    {
        /// <summary>Human-readable name of the render endpoint in use (empty before playback starts).</summary>
        string OutputName { get; }

        /// <summary>Human-readable name of the capture endpoint in use (empty before capture starts).</summary>
        string InputName { get; }

        /// <summary>True while the render stream is running.</summary>
        bool IsPlaying { get; }

        /// <summary>True while the capture stream is running.</summary>
        bool IsCapturing { get; }

        /// <summary>Last device failure (stream could not be opened or was invalidated), if any.</summary>
        string? LastError { get; }

        /// <summary>Starts rendering <paramref name="source"/> on <paramref name="outputId"/> (null: system default).</summary>
        void StartPlayback(IVoiceAudioSource source, string? outputId = null);

        void StopPlayback();

        /// <summary>Starts capture on <paramref name="inputId"/> (null: system default); <paramref name="onSamples"/> receives 48 kHz mono floats on the device thread.</summary>
        void StartCapture(Action<ReadOnlySpan<float>> onSamples, string? inputId = null);

        void StopCapture();

        /// <summary>Active render endpoints (id, name).</summary>
        IReadOnlyList<VoiceAudioEndpoint> ListOutputs();

        /// <summary>Active capture endpoints (id, name).</summary>
        IReadOnlyList<VoiceAudioEndpoint> ListInputs();
    }

    public readonly record struct VoiceAudioEndpoint(string Id, string Name, bool IsDefault);

    /// <summary>A device that renders nowhere (unsupported platforms, tests). Playback is pulled by a 20 ms timer so streams keep moving.</summary>
    public sealed class NullVoiceAudioDevice : IVoiceAudioDevice
    {
        private readonly object _gate = new();
        private Timer? _timer;
        private IVoiceAudioSource? _source;
        private readonly float[] _buffer = new float[960 * 2];

        public string OutputName => _timer != null ? "null" : string.Empty;
        public string InputName => string.Empty;
        public bool IsPlaying => _timer != null;
        public bool IsCapturing => false;
        public string? LastError => null;

        public void StartPlayback(IVoiceAudioSource source, string? outputId = null)
        {
            lock (_gate)
            {
                _source = source;
                _timer ??= new Timer(_ => Pull(), null, 20, 20);
            }
        }

        private void Pull()
        {
            lock (_gate)
            {
                _source?.Read(_buffer);
            }
        }

        public void StopPlayback()
        {
            lock (_gate)
            {
                _timer?.Dispose();
                _timer = null;
                _source = null;
            }
        }

        public void StartCapture(Action<ReadOnlySpan<float>> onSamples, string? inputId = null)
        {
        }

        public void StopCapture()
        {
        }

        public IReadOnlyList<VoiceAudioEndpoint> ListOutputs() => [];

        public IReadOnlyList<VoiceAudioEndpoint> ListInputs() => [];

        public void Dispose() => StopPlayback();
    }
}
