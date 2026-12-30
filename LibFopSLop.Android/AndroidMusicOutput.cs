using System.IO.Pipelines;
using Android.Media;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Audio;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Phone;

/// <summary>
/// Plays a music stream with Android's decoders. Its MediaPlayer is made for files: a live station that sends no faster than it
/// is heard makes it pause every few seconds, and it never begins with AAC.
/// </summary>
internal sealed class AndroidMusicOutput : IMusicOutput
{
    // A station sends some seconds at once when one joins it; what is over waits here
    private const int LongestQueue = 512 * 1024;

    private Playing? _playing;
    private CancellationTokenSource? _opening;

    public event EventHandler? PlaybackStopped;

    public event Action? MusicTitleChanged;

    public GuardedMusicStream? MusicStream => _playing?.Stream;

    public bool IsPlaying => _playing is not null;

    public float Volume
    {
        get;
        set
        {
            field = Math.Clamp(value, 0f, 1f);
            _playing?.SetVolume(field);
        }
    }

    public async Task<bool> PlayStreamAsync(Uri address, StreamHopApproval approve)
    {
        Stop();
        using var opening = new CancellationTokenSource();
        _opening = opening;
        Playing? playing = null;
        try
        {
            var stream = await GuardedMusicStream.OpenAsync(address, approve, opening.Token, isServed: false).ConfigureAwait(true);
            playing = new Playing(stream, Volume);
            playing.Ended += End;
            await playing.StartAsync().WaitAsync(opening.Token).ConfigureAwait(true);
            // Stopped between the start and this line
            opening.Token.ThrowIfCancellationRequested();
            _opening = null;
            _playing = playing;
            stream.TitleChanged += () => Dispatcher.UIThread.Post(() => MusicTitleChanged?.Invoke());
            MusicTitleChanged?.Invoke();
            return true;
        }
        catch
        {
            playing?.Dispose();
            if (opening.IsCancellationRequested)
            {
                return false;
            }

            _opening = null;
            throw;
        }
    }

    public void Stop()
    {
        var opening = _opening;
        _opening = null;
        opening?.Cancel();
        if (_playing is { } playing)
        {
            _playing = null;
            playing.Dispose();
            MusicTitleChanged?.Invoke();
        }
    }

    public void Dispose() => Stop();

    private void End(Playing ended) => Dispatcher.UIThread.Post(() =>
    {
        if (ReferenceEquals(_playing, ended))
        {
            Stop();
            PlaybackStopped?.Invoke(this, EventArgs.Empty);
        }
    });

    /// <summary>One stream from its first byte to its end, on a thread of its own.</summary>
    private sealed class Playing(GuardedMusicStream stream, float volume) : IDisposable
    {
        private const int BytesPerSample = 2;
        private const int TrackSeconds = 8;
        private const long DecoderWaitMicroseconds = 10_000;
        // Every call to the decoder wakes a thread of its own, so it gets several frames at once
        private const int FramesTogether = 8;
        private const int LargestInput = 8 * 1024;
        // So much is ready before it is heard, at the start and after the station fell behind
        private const double ReadySeconds = 1.5;
        private const double LowSeconds = 0.05;
        // With more than this ready the thread sleeps, and does the work of some seconds at once afterwards
        private const double RestSeconds = 1;

        private readonly Pipe _pipe = new(new PipeOptions(pauseWriterThreshold: LongestQueue, resumeWriterThreshold: LongestQueue / 2, useSynchronizationContext: false));
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _gate = new();
        private readonly ManualResetEventSlim _stopped = new();
        private readonly bool _isAac = stream.ContentType == "audio/aac";
        private volatile bool _isStopping;
        private float _volume = volume;
        private MediaCodec? _decoder;
        private AudioTrack? _track;
        private int _frameBytes;
        private int _sampleRate;
        private long _written;
        private readonly byte[] _input = new byte[LargestInput];
        private int _inputLength;
        private int _inputFrames;
        private long _taken;
        private long _decoded;
        private bool _isHeard;

        public event Action<Playing>? Ended;

        public GuardedMusicStream Stream { get; } = stream;

        /// <summary>Done when it is heard.</summary>
        public Task StartAsync()
        {
            if (Stream.ContentType is not ("audio/mpeg" or "audio/aac"))
            {
                throw new NotSupportedException($"this phone cannot play {Stream.ContentType}.");
            }

            _ = FetchAsync();
            new Thread(Run) { IsBackground = true, Name = "Music" }.Start();
            return _started.Task;
        }

        public void SetVolume(float volume)
        {
            lock (_gate)
            {
                _volume = volume;
                _track?.SetVolume(volume);
            }
        }

        public void Dispose()
        {
            _isStopping = true;
            _stopped.Set();
            Stream.Dispose();
            _pipe.Reader.CancelPendingRead();
            lock (_gate)
            {
                if (_track is { State: AudioTrackState.Initialized } track)
                {
                    // Ends a wait for room in it
                    track.Pause();
                    track.Flush();
                }
            }
        }

        private async Task FetchAsync()
        {
            await Stream.CopyToAsync(_pipe.Writer.AsStream(leaveOpen: true)).ConfigureAwait(false);
            await _pipe.Writer.CompleteAsync().ConfigureAwait(false);
        }

        private void Run()
        {
            try
            {
                Play();
                _started.TrySetException(new InvalidOperationException("the station sends no sound."));
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("parcel-music", "Playing failed.", new { error = exception.ToString() });
                _started.TrySetException(new InvalidOperationException("this phone cannot play its sound."));
            }
            finally
            {
                DiagnosticsHub.Record("parcel-music", "Playing ended.", new { frames = _taken, samples = _decoded });
                _pipe.Reader.Complete();
                lock (_gate)
                {
                    _track?.Release();
                    _track = null;
                }

                _decoder?.Release();
                _decoder = null;
                Ended?.Invoke(this);
            }
        }

        private void Play()
        {
            var frames = new MusicFrames(_isAac);
            var current = default(MusicFrames.Format);
            while (_isStopping == false)
            {
                while (_isStopping == false && frames.TryTake(out var frame))
                {
                    if (frames.Current != current)
                    {
                        // Between two programs a station may change it
                        FeedAll();
                        current = frames.Current;
                        Prepare(current);
                    }

                    if (_inputFrames == FramesTogether || _inputLength + frame.Length > LargestInput)
                    {
                        FeedAll();
                    }

                    frame.Span.CopyTo(_input.AsSpan(_inputLength));
                    _inputLength += frame.Length;
                    _inputFrames++;
                }

                FeedAll();

                Rest();
                var read = _pipe.Reader.ReadAsync().AsTask().GetAwaiter().GetResult();
                foreach (var part in read.Buffer)
                {
                    frames.Add(part.Span);
                }

                _pipe.Reader.AdvanceTo(read.Buffer.End);
                if (read.IsCompleted && read.Buffer.IsEmpty)
                {
                    HearOut();
                    return;
                }
            }
        }

        private void Rest()
        {
            if (_isHeard && _track is { } track && Queued(track) - RestSeconds is > 0 and var spare)
            {
                _stopped.Wait(TimeSpan.FromSeconds(spare));
            }
        }

        private void Prepare(MusicFrames.Format format)
        {
            _decoder?.Release();
            var kind = _isAac ? MediaFormat.MimetypeAudioAac : MediaFormat.MimetypeAudioMpeg;
            using var wanted = MediaFormat.CreateAudioFormat(kind, format.SampleRate, format.Channels);
            wanted.SetInteger(MediaFormat.KeyMaxInputSize, LargestInput);
            if (_isAac)
            {
                wanted.SetInteger(MediaFormat.KeyIsAdts, 1);
                wanted.SetByteBuffer("csd-0", Java.Nio.ByteBuffer.Wrap([(byte)(format.Setup >> 8), (byte)format.Setup]));
            }

            _decoder = MediaCodec.CreateDecoderByType(kind);
            _decoder.Configure(wanted, null, null, MediaCodecConfigFlags.None);
            _decoder.Start();
        }

        private void FeedAll()
        {
            if (_inputLength == 0 || _decoder is not { } decoder)
            {
                return;
            }

            var index = decoder.DequeueInputBuffer(DecoderWaitMicroseconds);
            while (index < 0 && _isStopping == false)
            {
                Drain(waits: true);
                index = decoder.DequeueInputBuffer(DecoderWaitMicroseconds);
            }

            if (index < 0)
            {
                return;
            }

            using var input = decoder.GetInputBuffer(index)!;
            input.Clear();
            input.Put(_input, 0, _inputLength);
            decoder.QueueInputBuffer(index, 0, _inputLength, 0, MediaCodecBufferFlags.None);
            _taken += _inputFrames;
            (_inputLength, _inputFrames) = (0, 0);
            Drain(waits: false);
        }

        private void Drain(bool waits)
        {
            var decoder = _decoder!;
            using var info = new MediaCodec.BufferInfo();
            while (_isStopping == false)
            {
                var index = decoder.DequeueOutputBuffer(info, waits ? DecoderWaitMicroseconds : 0);
                if (index == (int)MediaCodecInfoState.OutputFormatChanged)
                {
                    using var format = decoder.OutputFormat;
                    Open(format.GetInteger(MediaFormat.KeySampleRate), format.GetInteger(MediaFormat.KeyChannelCount));
                    continue;
                }

                if (index < 0)
                {
                    return;
                }

                if (_track is { } track && info.Size > 0)
                {
                    using var sound = decoder.GetOutputBuffer(index)!;
                    Write(track, sound, info.Size);
                    _decoded += info.Size / _frameBytes;
                }

                decoder.ReleaseOutputBuffer(index, false);
            }
        }

        private void Open(int sampleRate, int channels)
        {
            var frameBytes = channels * BytesPerSample;
            if (_track is not null && sampleRate == _sampleRate && frameBytes == _frameBytes)
            {
                return;
            }

            HearOut();
            var made = new AudioTrack.Builder()
                .SetAudioAttributes(PhoneMusic.Attributes)
                .SetAudioFormat(new AudioFormat.Builder().SetEncoding(Encoding.Pcm16bit)!.SetSampleRate(sampleRate)!
                    .SetChannelMask(channels == 1 ? ChannelOut.Mono : channels == 2 ? ChannelOut.Stereo : ChannelOut.FivePointOne)!.Build()!)
                .SetBufferSizeInBytes(sampleRate * TrackSeconds * frameBytes)
                .SetTransferMode(AudioTrackMode.Stream)
                // Long buffers, so that the processor may sleep between them
                .SetPerformanceMode(AudioTrackPerformanceMode.PowerSaving)
                .Build();
            lock (_gate)
            {
                _track?.Release();
                _track = made;
                made.SetVolume(_volume);
            }

            (_sampleRate, _frameBytes, _written, _isHeard) = (sampleRate, frameBytes, 0, false);
        }

        private void Write(AudioTrack track, Java.Nio.ByteBuffer sound, int size)
        {
            if (_isHeard && Queued(track) < LowSeconds)
            {
                // The station fell behind: one longer silence instead of many short ones
                _isHeard = false;
                track.Pause();
                DiagnosticsHub.Record("parcel-music", "The station fell behind.");
            }

            var left = size;
            while (left > 0 && _isStopping == false)
            {
                var written = track.Write(sound, left, WriteMode.Blocking);
                if (written < 0)
                {
                    throw new InvalidOperationException($"Android takes no sound: {written}.");
                }

                left -= written;
                _written += written / _frameBytes;
                if (_isHeard == false && (written == 0 || Queued(track) >= ReadySeconds))
                {
                    Begin(track);
                }
            }
        }

        private void Begin(AudioTrack track)
        {
            lock (_gate)
            {
                if (_isStopping == false)
                {
                    track.Play();
                    _isHeard = true;
                    _started.TrySetResult();
                }
            }
        }

        /// <summary>Plays what is left: a file has an end, and so has a station that goes away.</summary>
        private void HearOut()
        {
            if (_track is not { } track || _written == 0)
            {
                return;
            }

            if (_isHeard == false)
            {
                Begin(track);
            }

            while (_isStopping == false && Queued(track) > LowSeconds)
            {
                _stopped.Wait(50);
            }
        }

        // The position is a 32-bit number that wraps after some hours
        private double Queued(AudioTrack track) => (uint)((uint)_written - (uint)track.PlaybackHeadPosition) / (double)_sampleRate;
    }
}
