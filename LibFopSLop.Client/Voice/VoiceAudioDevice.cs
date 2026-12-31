namespace LibFopSLop.Client.Voice
{
    /// <summary>Pulled by an audio device's render thread: fill <paramref name="stereo"/> with 48 kHz interleaved stereo floats.</summary>
    public interface IVoiceAudioSource
    {
        /// <summary>Fills the whole buffer (silence when nothing is playing). Called on the device thread; must not block.</summary>
        void Read(Span<float> stereo);

        /// <summary>
        /// Frames (48 kHz) the source can supply now without concealing. A device holding enough queued audio pulls no more
        /// than this, so after a pause it waits for the receive backlog instead of concealing ahead of it (V14).
        /// <see cref="int.MaxValue"/> when the source never runs short (or plays silence).
        /// </summary>
        int BufferedFrames => int.MaxValue;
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

        /// <summary>
        /// Render wake-ups that found the device buffer already empty: the output glitched because the render thread ran
        /// late (V14). 0 for backends that cannot tell.
        /// </summary>
        long RenderStarvations => 0;

        /// <summary>Render wake-ups more than one device period after the previous one (V14).</summary>
        long RenderLateWakes => 0;

        /// <summary>Longest time one render fill (mix, decode, write) took since the previous call, in ms; resets.</summary>
        double TakeMaxRenderFillMs() => 0;

        /// <summary>How often the render stream went along to another default endpoint.</summary>
        int RenderMoves => 0;

        /// <summary>Whether the microphone comes with everything the device plays already taken out of it, as phones do.</summary>
        bool CancelsEcho => false;

        /// <summary>Whether the microphone comes with steady noise already taken out of it.</summary>
        bool SuppressesNoise => false;

        /// <summary>Audio kept queued in the output device, in milliseconds (0 when the backend does not say).</summary>
        int RenderQueueMs => 0;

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
