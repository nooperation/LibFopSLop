using System.Diagnostics;
using Android.Media;
using Android.Media.Audiofx;
using LibFopSLop.Client.Voice;

namespace LibFopSLop.Phone;

/// <summary>
/// Sound through Android's <see cref="AudioTrack"/>: world sounds, previews and what is heard of voice. Android chooses the
/// loudspeaker, headphones or Bluetooth and moves along by itself, except while the user talks (<see cref="VoiceRoute"/>).
/// The microphone is Android's one for calls, which leaves out what the phone itself plays, music and world sounds too.
/// </summary>
internal sealed class AndroidAudioDevice(bool isForVoice) : IVoiceAudioDevice
{
    private const int SampleRate = 48000;
    private const int Channels = 2;
    private const int PeriodFrames = SampleRate / 100;
    private const int QueueMilliseconds = 80;
    private const int MicrophoneQueueMilliseconds = 200;
    // While nothing is heard the source is only read on now and then; the first word may then come this much later
    private const int PeriodsPerLook = 5;
    // A stream that plays nothing keeps the sound hardware awake
    private static readonly TimeSpan s_silenceKept = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan s_openAgain = TimeSpan.FromMilliseconds(200);
    private static readonly bool s_cancelsEcho = AcousticEchoCanceler.IsAvailable;
    private static readonly bool s_suppressesNoise = NoiseSuppressor.IsAvailable;

    private readonly Lock _gate = new();
    private Thread? _captureThread;
    private volatile bool _isCaptureStopping;
    private long _starvations;
    private Thread? _thread;
    private volatile IVoiceAudioSource? _source;
    private volatile bool _isStopping;

    public string OutputName => IsPlaying ? "Android" : string.Empty;

    public string InputName => IsCapturing ? "Android" : string.Empty;

    public bool IsPlaying => _thread is { IsAlive: true };

    public bool IsCapturing => _captureThread is { IsAlive: true };

    public bool CancelsEcho => s_cancelsEcho;

    public bool SuppressesNoise => s_suppressesNoise;

    public long RenderStarvations => Interlocked.Read(ref _starvations);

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

    public void StartCapture(Action<ReadOnlySpan<float>> onSamples, string? inputId = null)
    {
        lock (_gate)
        {
            EndCapture();
            LastError = null;
            _isCaptureStopping = false;
            _captureThread = new Thread(() => Capture(onSamples)) { IsBackground = true, Name = "Microphone" };
            _captureThread.Start();
        }
    }

    public void StopCapture()
    {
        lock (_gate)
        {
            EndCapture();
        }
    }

    private void EndCapture()
    {
        _isCaptureStopping = true;
        _captureThread?.Join();
        _captureThread = null;
    }

    public IReadOnlyList<VoiceAudioEndpoint> ListOutputs() => [new VoiceAudioEndpoint("android", "Android", IsDefault: true)];

    public IReadOnlyList<VoiceAudioEndpoint> ListInputs() => [new VoiceAudioEndpoint("android", "Android", IsDefault: true)];

    public void Dispose()
    {
        StopCapture();
        StopPlayback();
    }

    private void Capture(Action<ReadOnlySpan<float>> onSamples)
    {
        AudioRecord? record = null;
        AudioEffect? echo = null;
        AudioEffect? noise = null;
        try
        {
            Android.OS.Process.SetThreadPriority(Android.OS.ThreadPriority.UrgentAudio);
            var samples = new float[PeriodFrames];
            while (_isCaptureStopping == false)
            {
                if (record is null)
                {
                    record = OpenMicrophone();
                    // On most phones they are part of this source; asked for by name they are on all that have them
                    echo = s_cancelsEcho ? AcousticEchoCanceler.Create(record.AudioSessionId) : null;
                    echo?.SetEnabled(true);
                    noise = s_suppressesNoise ? NoiseSuppressor.Create(record.AudioSessionId) : null;
                    noise?.SetEnabled(true);
                    record.StartRecording();
                    if (record.RecordingState != RecordState.Recording)
                    {
                        throw new InvalidOperationException("Another app uses the microphone.");
                    }
                }

                var read = record.Read(samples, 0, samples.Length, (int)AudioRecordReadOptions.Blocking);
                if (read > 0)
                {
                    onSamples(samples.AsSpan(0, read));
                }
                else if (read < 0)
                {
                    // Dead after the sound system was started anew
                    Release();
                    Thread.Sleep(s_openAgain);
                }
            }
        }
        catch (Exception exception) when (exception is Java.Lang.Exception or InvalidOperationException)
        {
            LastError = exception.Message;
        }
        finally
        {
            Release();
        }

        void Release()
        {
            echo?.Release();
            noise?.Release();
            record?.Release();
            (echo, noise, record) = (null, null, null);
        }
    }

    private static AudioRecord OpenMicrophone()
    {
        if (MainActivity.MayUseMicrophone == false)
        {
            throw new InvalidOperationException("The microphone is not allowed.");
        }

        var format = new AudioFormat.Builder().SetEncoding(Encoding.PcmFloat)!.SetSampleRate(SampleRate)!.SetChannelMask((ChannelOut)ChannelIn.Mono)!.Build()!;
        var least = AudioRecord.GetMinBufferSize(SampleRate, ChannelIn.Mono, Encoding.PcmFloat);
        var record = new AudioRecord.Builder()
            .SetAudioSource(AudioSource.VoiceCommunication)!
            .SetAudioFormat(format)!
            // Room for a pause of the memory's cleaning up; what waits in it is sent late, not lost
            .SetBufferSizeInBytes(Math.Max(least, MicrophoneQueueMilliseconds * SampleRate / 1000 * sizeof(float)))!
            .Build()!;
        if (record.State != State.Initialized)
        {
            record.Release();
            throw new InvalidOperationException("Android did not open the microphone.");
        }

        return record;
    }

    private void Play()
    {
        AudioTrack? track = null;
        try
        {
            Android.OS.Process.SetThreadPriority(Android.OS.ThreadPriority.Audio);
            var isTalking = IsForTalking;
            var underruns = 0;
            track = Open(isTalking);
            track.Play();
            var samples = new float[PeriodFrames * Channels];
            var silentSince = 0L;
            var isPaused = false;
            var silentPeriods = 0;
            while (_isStopping == false && _source is { } source)
            {
                if (isTalking != IsForTalking)
                {
                    // Android routes by what a stream was opened for
                    isTalking = isTalking == false;
                    underruns = 0;
                    track.Release();
                    track = null;
                    track = Open(isTalking);
                    if (isPaused == false)
                    {
                        track.Play();
                    }
                }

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
                if (isForVoice && VoiceRoute.IsInterrupted)
                {
                    // The telephone rings or is talked on; the voices go on unheard
                    samples.AsSpan().Clear();
                }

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
                else if (isPaused == false && isTalking == false && Stopwatch.GetElapsedTime(silentSince) > s_silenceKept)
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
                if (track.UnderrunCount is var count && count != underruns)
                {
                    // Counted anew by each stream
                    Interlocked.Add(ref _starvations, Math.Max(0, count - underruns));
                    underruns = count;
                }

                if (written < 0)
                {
                    // Dead after the sound system was started anew: once more with a new one, as soon as there is one
                    track.Release();
                    track = null;
                    underruns = 0;
                    while (track is null)
                    {
                        if (_isStopping)
                        {
                            return;
                        }

                        track = OpenAgain(isTalking);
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
    private AudioTrack? OpenAgain(bool isTalking)
    {
        AudioTrack? track = null;
        try
        {
            track = Open(isTalking);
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

    private bool IsForTalking => isForVoice && VoiceRoute.IsTalking;

    private AudioTrack Open(bool isTalking)
    {
        var format = new AudioFormat.Builder().SetEncoding(Encoding.PcmFloat)!.SetSampleRate(SampleRate)!.SetChannelMask(ChannelOut.Stereo)!.Build()!;
        var least = AudioTrack.GetMinBufferSize(SampleRate, ChannelOut.Stereo, Encoding.PcmFloat);
        var track = new AudioTrack.Builder()
            .SetAudioAttributes(new AudioAttributes.Builder()
                // For a call only while there is one: that has its own volume, and Android stops the music of other apps for it
                .SetUsage(isTalking ? AudioUsageKind.VoiceCommunication : AudioUsageKind.Game)!
                .SetContentType(isForVoice ? AudioContentType.Speech : AudioContentType.Sonification)!
                .Build()!)
            .SetAudioFormat(format)
            .SetTransferMode(AudioTrackMode.Stream)
            .SetBufferSizeInBytes(Math.Max(least, QueueMilliseconds * SampleRate / 1000 * Channels * sizeof(float)))
            .Build();
        return track.State == AudioTrackState.Initialized ? track : throw new InvalidOperationException("Android did not open a sound output.");
    }
}
