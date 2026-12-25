using System.Collections.Concurrent;
using System.Diagnostics;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What to film: the size of the picture, how many a second, and whether sound and the interface are in it.</summary>
    public sealed record FilmOptions(int Width, int Height, int FramesPerSecond, bool WithSound, bool WithInterface)
    {
        /// <summary>The time from one picture to the next in a time-lapse film; zero films at real speed.</summary>
        public TimeSpan Lapse { get; init; }

        public bool IsLapse => Lapse > TimeSpan.Zero;

        /// <summary>
        /// The largest even size with the shape of the view that is not higher than wanted and that the encoder takes.
        /// It never enlarges.
        /// </summary>
        public static (int Width, int Height) Fit(int viewWidth, int viewHeight, int mostHeight)
        {
            const int Smallest = 64;
            var limit = mostHeight <= 0 ? FilmWriter.MostHeight : Math.Min(mostHeight, FilmWriter.MostHeight);
            var scale = Math.Min(1d, Math.Min(limit / (double)Math.Max(viewHeight, 1), FilmWriter.MostWidth / (double)Math.Max(viewWidth, 1)));
            return (Even(viewWidth * scale), Even(viewHeight * scale));

            static int Even(double side) => Math.Max(Smallest, (int)Math.Round(side / 2) * 2);
        }
    }

    /// <summary>A finished film, or why there is none.</summary>
    public sealed record FilmResult(string Path, int Frames, int Dropped, TimeSpan Duration, string? Problem)
    {
        /// <summary>How long it plays; a time-lapse film can be shorter than a second.</summary>
        public string Length => Duration.TotalSeconds < 10 ? $"{Duration.TotalSeconds:0.0} seconds" : $"{Duration.TotalSeconds:0} seconds";
    }

    /// <summary>
    /// Films to an MP4 file. The render thread hands over pictures and the sound device thread what it plays; both only copy.
    /// A thread of its own encodes and writes. When it cannot keep up, pictures are left out rather than the viewer slowed down.
    /// </summary>
    public sealed class FilmRecorder
    {
        private const int MostWaitingPictures = 4;
        private const long LeastFreeBytes = 200_000_000;

        private readonly BlockingCollection<Entry> _queue = [];
        private readonly ConcurrentBag<byte[]> _spare = [];
        private readonly TaskCompletionSource<FilmResult> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly long _started = Stopwatch.GetTimestamp();
        private int _waitingPictures;
        private int _frames;
        private int _dropped;
        private long _nextFrame;
        private long _soundFrames;
        private int _stopping;
        private long _progress;
        private readonly Timer _watch;

        public FilmRecorder(string path, FilmOptions options)
        {
            Path = path;
            Options = options;
            _progress = _started;
            _watch = new Timer(_ => GiveUpWhenStuck(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            new Thread(Run) { IsBackground = true, Name = "Film encoder", Priority = ThreadPriority.BelowNormal }.Start();
        }

        private readonly record struct Entry(byte[]? Picture, short[]? Sound, TimeSpan Time);

        public string Path { get; }

        public FilmOptions Options { get; }

        public int Frames => Volatile.Read(ref _frames);

        public int Dropped => Volatile.Read(ref _dropped);

        public TimeSpan Elapsed => Stopwatch.GetElapsedTime(_started);

        public bool IsStopping => Volatile.Read(ref _stopping) != 0;

        /// <summary>Completes when the file is closed, also when the recording ended by itself (a full disk, a failed encoder).</summary>
        public Task<FilmResult> Finished => _finished.Task;

        /// <summary>
        /// True when it is time for the next picture. A viewer slower than the film's rate gives every frame it has. Render
        /// thread only.
        /// </summary>
        public bool TakesPictureNow(TimeSpan now)
        {
            if (IsStopping)
            {
                return false;
            }

            var step = Options.IsLapse ? Options.Lapse.Ticks : TimeSpan.TicksPerSecond / Options.FramesPerSecond;
            // A frame that comes a little early counts, otherwise 60 frames a second would give 20 instead of 30
            if (now.Ticks < _nextFrame - (step / 8))
            {
                return false;
            }

            _nextFrame = Math.Max(_nextFrame + step, now.Ticks - step);
            if (Volatile.Read(ref _waitingPictures) >= MostWaitingPictures)
            {
                Interlocked.Increment(ref _dropped);
                return false;
            }

            return true;
        }

        /// <summary>A buffer for one picture, RGBA.</summary>
        public byte[] RentPicture() => _spare.TryTake(out var spare) ? spare : new byte[Options.Width * Options.Height * 4];

        /// <summary>Hands over a picture from <see cref="RentPicture"/>, the bottom line first.</summary>
        public void AddPicture(byte[] picture, TimeSpan time)
        {
            Interlocked.Increment(ref _waitingPictures);
            if (TryAdd(new Entry(picture, null, time)) == false)
            {
                Interlocked.Decrement(ref _waitingPictures);
            }
        }

        /// <summary>Takes a copy of what the sound device plays: interleaved stereo at <see cref="FilmWriter.SoundSampleRate"/>.</summary>
        public void AddSound(ReadOnlySpan<float> stereo)
        {
            if (Options.WithSound == false || IsStopping || stereo.IsEmpty)
            {
                return;
            }

            var samples = new short[stereo.Length];
            for (var index = 0; index < samples.Length; index++)
            {
                samples[index] = (short)(Math.Clamp(stereo[index], -1f, 1f) * short.MaxValue);
            }

            TryAdd(new Entry(null, samples, Elapsed));
        }

        /// <summary>Ends the film and completes the file.</summary>
        public Task<FilmResult> StopAsync()
        {
            if (Interlocked.Exchange(ref _stopping, 1) == 0)
            {
                // The last picture of a time-lapse film may be older than the watch allows
                Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
                _queue.CompleteAdding();
            }

            return _finished.Task;
        }

        private bool TryAdd(Entry entry)
        {
            try
            {
                return _queue.TryAdd(entry);
            }
            catch (InvalidOperationException)
            {
                // Stopped in this moment
                return false;
            }
        }

        private void Run()
        {
            string? problem = null;
            var last = TimeSpan.Zero;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                using var writer = new FilmWriter(Path, Options.Width, Options.Height, Options.FramesPerSecond, Options.WithSound);
                var checkedAt = TimeSpan.Zero;
                foreach (var entry in _queue.GetConsumingEnumerable())
                {
                    Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
                    if (entry.Picture is { } picture)
                    {
                        var time = Options.IsLapse ? TimeSpan.FromSeconds(_frames / (double)Options.FramesPerSecond) : entry.Time;
                        CatchUpSound(writer, time);
                        writer.WriteFrame(picture, time);
                        _spare.Add(picture);
                        Interlocked.Decrement(ref _waitingPictures);
                        Interlocked.Increment(ref _frames);
                        last = Options.IsLapse ? TimeSpan.FromSeconds(_frames / (double)Options.FramesPerSecond) : entry.Time;
                    }
                    else if (entry.Sound is { } sound && _frames > 0)
                    {
                        if (entry.Time - last > TimeSpan.FromSeconds(0.25))
                        {
                            // The view is hidden or the viewer busy. The file's writer lets no stream run far ahead of the
                            // other: it would block here, where the next picture could never come.
                            writer.RepeatFrame(entry.Time);
                            last = entry.Time;
                        }

                        WriteSound(writer, sound, entry.Time);
                    }

                    if (entry.Time - checkedAt > TimeSpan.FromSeconds(5))
                    {
                        checkedAt = entry.Time;
                        if (IsStopping == false && FreeBytes() < LeastFreeBytes)
                        {
                            problem = "The disk is nearly full, so the film ended here.";
                            _ = StopAsync();
                        }
                    }
                }

                if (_frames > 0)
                {
                    Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
                    writer.Finish();
                }
                else
                {
                    problem = "Nothing was filmed: the world view did not show.";
                }
            }
            catch (Exception exception)
            {
                // Any fault of the encoder ends the film, not the viewer
                _ = StopAsync();
                _frames = 0;
                problem = $"The film could not be written: {exception.Message}";
            }

            if (_frames == 0)
            {
                DeleteFile();
            }

            _spare.Clear();
            _watch.Dispose();
            _finished.TrySetResult(new FilmResult(Path, _frames, Dropped, last, problem));
        }

        /// <summary>
        /// An encoder that does not come back may not keep the user waiting for the end of the film, or of the viewer. Its thread
        /// is left behind.
        /// </summary>
        private void GiveUpWhenStuck()
        {
            const double MostSeconds = 15;
            var hasWork = IsStopping || Volatile.Read(ref _waitingPictures) >= MostWaitingPictures;
            if (hasWork && Stopwatch.GetElapsedTime(Volatile.Read(ref _progress)).TotalSeconds > MostSeconds)
            {
                _watch.Dispose();
                _ = StopAsync();
                _finished.TrySetResult(new FilmResult(Path, 0, Dropped, TimeSpan.Zero, "The video encoder of Windows stopped answering, so there is no film."));
            }
        }

        /// <summary>
        /// Sound is counted by its samples, which run evenly; the clock only fills a gap or drops what is too much, when the
        /// device stopped for a while or runs at another speed.
        /// </summary>
        private void WriteSound(FilmWriter writer, short[] samples, TimeSpan end)
        {
            const long MostApart = FilmWriter.SoundSampleRate / 5;
            var count = samples.Length / 2;
            var apart = FramesAt(end) - count - _soundFrames;
            if (apart > MostApart)
            {
                WriteSilence(writer, apart);
            }
            else if (apart < -MostApart)
            {
                return;
            }

            writer.WriteSound(samples, TimeOf(_soundFrames));
            _soundFrames += count;
        }

        /// <summary>Without a sound device nothing comes, and the file's writer would wait for it in vain.</summary>
        private void CatchUpSound(FilmWriter writer, TimeSpan time)
        {
            var missing = FramesAt(time) - _soundFrames;
            if (Options.WithSound && missing > FilmWriter.SoundSampleRate / 2)
            {
                WriteSilence(writer, missing - (FilmWriter.SoundSampleRate / 4));
            }
        }

        private void WriteSilence(FilmWriter writer, long frames)
        {
            while (frames > 0)
            {
                var part = (int)Math.Min(frames, FilmWriter.SoundSampleRate);
                writer.WriteSound(new short[part * 2], TimeOf(_soundFrames));
                _soundFrames += part;
                frames -= part;
            }
        }

        private static long FramesAt(TimeSpan time) => (long)(time.TotalSeconds * FilmWriter.SoundSampleRate);

        private static TimeSpan TimeOf(long frames) => TimeSpan.FromTicks(frames * TimeSpan.TicksPerSecond / FilmWriter.SoundSampleRate);

        private long FreeBytes()
        {
            try
            {
                return new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(Path))!).AvailableFreeSpace;
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
            {
                // A network folder has no drive to ask
                return long.MaxValue;
            }
        }

        private void DeleteFile()
        {
            try
            {
                File.Delete(Path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"The unfinished film {Path} could not be deleted: {exception.Message}");
            }
        }
    }
}
