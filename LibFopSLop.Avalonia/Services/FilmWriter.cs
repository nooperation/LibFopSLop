using System.Numerics;
using System.Runtime.InteropServices;
using NAudio.MediaFoundation;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Writes an MP4 file, H.264 with AAC sound, with the encoders that are part of Windows (Media Foundation's sink writer).
    /// All calls come from one thread of the multithreaded COM apartment, as thread pool threads and <see cref="FilmRecorder"/>'s are.
    /// </summary>
    public sealed class FilmWriter : IDisposable
    {
        public const int SoundSampleRate = 48000;
        public const int MostWidth = 3840;
        public const int MostHeight = 2160;

        private const long TicksPerSecond = 10_000_000;

        private static readonly Guid s_video = new("73646976-0000-0010-8000-00AA00389B71");
        private static readonly Guid s_audio = new("73647561-0000-0010-8000-00AA00389B71");
        private static readonly Guid s_h264 = new("34363248-0000-0010-8000-00AA00389B71");
        private static readonly Guid s_rgb32 = new("00000016-0000-0010-8000-00AA00389B71");
        private static readonly Guid s_aac = new("00001610-0000-0010-8000-00AA00389B71");
        private static readonly Guid s_pcm = new("00000001-0000-0010-8000-00AA00389B71");

        // mfapi.h, mfreadwrite.h
        private static readonly Guid s_majorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid s_subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid s_averageBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        private static readonly Guid s_interlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        private static readonly Guid s_frameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid s_frameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        private static readonly Guid s_pixelAspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        private static readonly Guid s_defaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        private static readonly Guid s_channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
        private static readonly Guid s_samplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
        private static readonly Guid s_bitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
        private static readonly Guid s_blockAlignment = new("322de230-9eeb-43bd-ab7a-ff412251541d");
        private static readonly Guid s_bytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");

        private readonly int _width;
        private readonly int _height;
        private readonly long _frameTicks;
        private readonly int _videoStream;
        private readonly int _soundStream = -1;
        private readonly byte[] _picture;
        private IMFSinkWriter? _writer;
        private long _lastFrameTime = -1;

        public FilmWriter(string path, int width, int height, int framesPerSecond, bool withSound)
        {
            ArgumentOutOfRangeException.ThrowIfNotEqual(width % 2, 0);
            ArgumentOutOfRangeException.ThrowIfNotEqual(height % 2, 0);
            _width = width;
            _height = height;
            _frameTicks = TicksPerSecond / framesPerSecond;
            _picture = new byte[width * height * 4];
            MediaFoundationApi.Startup();
            (_writer, _videoStream, _soundStream) = Open(path, framesPerSecond, withSound);
        }

        /// <summary>Enough for a moving 3D picture: about 7 Mbit/s for 1920 x 1080 at 30 frames.</summary>
        public static int VideoBitrate(int width, int height, int framesPerSecond)
        {
            return (int)Math.Clamp((long)width * height * framesPerSecond * 11 / 100, 1_000_000, 40_000_000);
        }

        /// <summary>Adds a picture: RGBA, the bottom line first as OpenGL has it.</summary>
        public void WriteFrame(ReadOnlySpan<byte> pixels, TimeSpan time)
        {
            var writer = _writer ?? throw new ObjectDisposedException(nameof(FilmWriter));
            var length = _width * _height * 4;
            ArgumentOutOfRangeException.ThrowIfLessThan(pixels.Length, length);
            // Two pictures of one moment are refused
            var start = Math.Max(time.Ticks, _lastFrameTime + 1);
            _lastFrameTime = start;
            ToBgra(pixels[..length], _picture);
            WriteSample(writer, _videoStream, start, _frameTicks, _picture, length);
        }

        /// <summary>Adds the last picture once more, for a while in which there is no other.</summary>
        public void RepeatFrame(TimeSpan time)
        {
            var writer = _writer ?? throw new ObjectDisposedException(nameof(FilmWriter));
            if (_lastFrameTime >= 0 && time.Ticks > _lastFrameTime)
            {
                _lastFrameTime = time.Ticks;
                WriteSample(writer, _videoStream, time.Ticks, _frameTicks, _picture, _picture.Length);
            }
        }

        /// <summary>Adds interleaved stereo sound of <see cref="SoundSampleRate"/>.</summary>
        public void WriteSound(ReadOnlySpan<short> samples, TimeSpan time)
        {
            var writer = _writer ?? throw new ObjectDisposedException(nameof(FilmWriter));
            if (_soundStream < 0 || samples.IsEmpty)
            {
                return;
            }

            var bytes = MemoryMarshal.AsBytes(samples).ToArray();
            WriteSample(writer, _soundStream, time.Ticks, samples.Length / 2 * TicksPerSecond / SoundSampleRate, bytes, bytes.Length);
        }

        /// <summary>Completes the file. Without it no player can read it.</summary>
        public void Finish()
        {
            var writer = _writer ?? throw new ObjectDisposedException(nameof(FilmWriter));
            writer.DoFinalize();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _writer, null) is { } writer)
            {
                Marshal.ReleaseComObject(writer);
            }
        }

        private static void WriteSample(IMFSinkWriter writer, int stream, long time, long duration, byte[] source, int length)
        {
            var buffer = MediaFoundationApi.CreateMemoryBuffer(length);
            var sample = MediaFoundationApi.CreateSample();
            try
            {
                buffer.Lock(out var pointer, out _, out _);
                Marshal.Copy(source, 0, pointer, length);
                buffer.Unlock();
                buffer.SetCurrentLength(length);
                sample.AddBuffer(buffer);
                sample.SetSampleTime(time);
                sample.SetSampleDuration(duration);
                writer.WriteSample(stream, sample);
            }
            finally
            {
                // Pictures are large: they may not wait for the garbage collector
                Marshal.ReleaseComObject(sample);
                Marshal.ReleaseComObject(buffer);
            }
        }

        /// <summary>Swaps red and blue.</summary>
        internal static void ToBgra(ReadOnlySpan<byte> rgba, Span<byte> bgra)
        {
            var source = MemoryMarshal.Cast<byte, uint>(rgba);
            var target = MemoryMarshal.Cast<byte, uint>(bgra);
            var index = 0;
            if (Vector.IsHardwareAccelerated)
            {
                var keep = new Vector<uint>(0xFF00FF00);
                var low = new Vector<uint>(0x000000FF);
                for (; index <= source.Length - Vector<uint>.Count; index += Vector<uint>.Count)
                {
                    var pixel = new Vector<uint>(source[index..]);
                    ((pixel & keep) | ((pixel & low) << 16) | ((pixel >>> 16) & low)).CopyTo(target[index..]);
                }
            }

            for (; index < source.Length; index++)
            {
                var pixel = source[index];
                target[index] = (pixel & 0xFF00FF00) | ((pixel & 0xFF) << 16) | ((pixel >> 16) & 0xFF);
            }
        }

        private (IMFSinkWriter Writer, int Video, int Sound) Open(string path, int framesPerSecond, bool withSound)
        {
            // Without attributes the encoder is Microsoft's, on the processor. The one of the graphics card
            // (MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS) measured no cheaper on an Intel Iris Xe, and depends on the driver.
            MediaFoundationInterop.MFCreateSinkWriterFromURL(path, null!, null!, out var writer);
            try
            {
                var output = VideoType(s_h264, framesPerSecond);
                output.SetUINT32(s_averageBitrate, VideoBitrate(_width, _height, framesPerSecond));
                writer.AddStream(output, out var video);
                var input = VideoType(s_rgb32, framesPerSecond);
                // Negative: the bottom line comes first
                input.SetUINT32(s_defaultStride, -_width * 4);
                writer.SetInputMediaType(video, input, null!);
                var sound = -1;
                if (withSound)
                {
                    var aac = SoundType(s_aac, bytesPerSecond: 24000);
                    writer.AddStream(aac, out sound);
                    var pcm = SoundType(s_pcm, bytesPerSecond: SoundSampleRate * 4);
                    pcm.SetUINT32(s_blockAlignment, 4);
                    writer.SetInputMediaType(sound, pcm, null!);
                }

                writer.BeginWriting();
                return (writer, video, sound);
            }
            catch
            {
                Marshal.ReleaseComObject(writer);
                throw;
            }
        }

        private IMFMediaType VideoType(Guid subtype, int framesPerSecond)
        {
            const int Progressive = 2;
            var type = MediaFoundationApi.CreateMediaType();
            type.SetGUID(s_majorType, s_video);
            type.SetGUID(s_subtype, subtype);
            type.SetUINT32(s_interlaceMode, Progressive);
            type.SetUINT64(s_frameSize, Pair(_width, _height));
            type.SetUINT64(s_frameRate, Pair(framesPerSecond, 1));
            type.SetUINT64(s_pixelAspect, Pair(1, 1));
            return type;
        }

        private static IMFMediaType SoundType(Guid subtype, int bytesPerSecond)
        {
            var type = MediaFoundationApi.CreateMediaType();
            type.SetGUID(s_majorType, s_audio);
            type.SetGUID(s_subtype, subtype);
            type.SetUINT32(s_bitsPerSample, 16);
            type.SetUINT32(s_samplesPerSecond, SoundSampleRate);
            type.SetUINT32(s_channels, 2);
            type.SetUINT32(s_bytesPerSecond, bytesPerSecond);
            return type;
        }

        private static long Pair(int high, int low) => ((long)high << 32) | (uint)low;
    }
}
