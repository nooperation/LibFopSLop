using System.Diagnostics;
using Android.Media;
using LibFopSLop.Client.Voice;

namespace LibFopSLop.Phone;

/// <summary>
/// Sound through Android's <see cref="AudioTrack"/>: world sounds, previews and what is heard of voice. Android chooses the
/// loudspeaker, headphones or Bluetooth and moves along by itself. No microphone yet (docs/android-todo.md, PH12).
/// </summary>
internal sealed class AndroidAudioDevice(bool isForVoice) : IVoiceAudioDevice
{
    private const int SampleRate = 48000;
    private const int Channels = 2;
    private const int PeriodFrames = SampleRate / 100;
    private const int QueueMilliseconds = 80;
    // While nothing is heard the source is only read on now and then; the first word may then come this much later
    private const int PeriodsPerLook = 5;
    // A stream that plays nothing keeps the sound hardware awake
    private static readonly TimeSpan s_silenceKept = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan s_openAgain = TimeSpan.FromMilliseconds(200);

    private readonly Lock _gate = new();
    private Thread? _thread;
    private volatile IVoiceAudioSource? _source;
    private volatile bool _isStopping;

    public string OutputName => IsPlaying ? "Android" : string.Empty;

    public string InputName => string.Empty;

    public bool IsPlaying => _thread is { IsAlive: true };

    public bool IsCapturing => false;

    public string? LastError { get; private set; }

    public int RenderQueueMs => IsPlaying ? QueueMilliseconds : 0;

    public void StartPlayback(IVoiceAudioSource source, string? outputId = null)
    {
        lock (_gate)
        {
            _source = source;
            if (_thread is { IsAlive: true })
            {
                return;
            }

            LastError = null;
            _isStopping = false;
            _thread = new Thread(Play) { IsBackground = true, Name = "Sound" };
            _thread.Start();
        }
    }

    public void StopPlayback()
    {
        lock (_gate)
        {
            _isStopping = true;
            _thread?.Join();
            _thread = null;
            _source = null;
        }
    }

    public void StartCapture(Action<ReadOnlySpan<float>> onSamples, string? inputId = null) => LastError = "The microphone cannot be used on Android yet.";

    public void StopCapture()
    {
    }

    public IReadOnlyList<VoiceAudioEndpoint> ListOutputs() => [new VoiceAudioEndpoint("android", "Android", IsDefault: true)];

    public IReadOnlyList<VoiceAudioEndpoint> ListInputs() => [];

    public void Dispose() => StopPlayback();

    private void Play()
    {
        AudioTrack? track = null;
        try
        {
            Android.OS.Process.SetThreadPriority(Android.OS.ThreadPriority.Audio);
            track = Open();
            track.Play();
            var samples = new float[PeriodFrames * Channels];
            var silentSince = 0L;
            var isPaused = false;
            var silentPeriods = 0;
            while (_isStopping == false && _source is { } source)
            {
                if (isPaused == false && source.BufferedFrames < PeriodFrames)
                {
                    // Voice that has not arrived yet; what is queued bridges the wait
                    Thread.Sleep(5);
                    if (source.BufferedFrames < PeriodFrames)
                    {
                        Thread.Sleep(5);
                    }
                }

                source.Read(samples);
                if (samples.AsSpan().ContainsAnyExcept(0f))
                {
                    silentSince = 0;
                    if (isPaused)
                    {
                        isPaused = false;
                        track.Play();
                    }
                }
                else if (silentSince == 0)
                {
                    silentSince = Stopwatch.GetTimestamp();
                }
                else if (isPaused == false && Stopwatch.GetElapsedTime(silentSince) > s_silenceKept)
                {
                    isPaused = true;
                    track.Pause();
                    track.Flush();
                }

                if (isPaused)
                {
                    // The source goes on in time, heard or not
                    silentPeriods++;
                    if (silentPeriods >= PeriodsPerLook)
                    {
                        Thread.Sleep(silentPeriods * PeriodFrames * 1000 / SampleRate);
                        silentPeriods = 0;
                    }

                    continue;
                }

                // Waits while the queue is full, which keeps the pace
                var written = track.Write(samples, 0, samples.Length, WriteMode.Blocking);
                if (written < 0)
                {
                    // Dead after the sound system was started anew: once more with a new one, as soon as there is one
                    track.Release();
                    track = null;
                    while (track is null)
                    {
                        if (_isStopping)
                        {
                            return;
                        }

                        track = OpenAgain();
                    }
                }
            }
        }
        catch (Exception exception) when (exception is Java.Lang.Exception or InvalidOperationException)
        {
            LastError = exception.Message;
        }
        finally
        {
            track?.Release();
        }
    }

    /// <summary>Null, after a moment, while the sound system is not back yet.</summary>
    private AudioTrack? OpenAgain()
    {
        AudioTrack? track = null;
        try
        {
            track = Open();
            track.Play();
            LastError = null;
            return track;
        }
        catch (Exception exception) when (exception is Java.Lang.Exception or InvalidOperationException)
        {
            LastError = exception.Message;
            track?.Release();
            Thread.Sleep(s_openAgain);
            return null;
        }
    }

    private AudioTrack Open()
    {
        var format = new AudioFormat.Builder().SetEncoding(Encoding.PcmFloat)!.SetSampleRate(SampleRate)!.SetChannelMask(ChannelOut.Stereo)!.Build()!;
        var least = AudioTrack.GetMinBufferSize(SampleRate, ChannelOut.Stereo, Encoding.PcmFloat);
        var track = new AudioTrack.Builder()
            .SetAudioAttributes(new AudioAttributes.Builder()
                // Not VoiceCommunication: that plays through the earpiece, as for a call, and has its own volume
                .SetUsage(AudioUsageKind.Game)!
                .SetContentType(isForVoice ? AudioContentType.Speech : AudioContentType.Sonification)!
                .Build()!)
            .SetAudioFormat(format)
            .SetTransferMode(AudioTrackMode.Stream)
            .SetBufferSizeInBytes(Math.Max(least, QueueMilliseconds * SampleRate / 1000 * Channels * sizeof(float)))
            .Build();
        return track.State == AudioTrackState.Initialized ? track : throw new InvalidOperationException("Android did not open a sound output.");
    }
}
