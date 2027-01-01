using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.Services;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FilmTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("film").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void SwapsRedAndBlue()
    {
        var rgba = Enumerable.Range(0, 4 * 37).Select(static value => (byte)value).ToArray();
        var bgra = new byte[rgba.Length];
        FilmWriter.ToBgra(rgba, bgra);
        for (var pixel = 0; pixel < rgba.Length; pixel += 4)
        {
            Assert.Equal([rgba[pixel + 2], rgba[pixel + 1], rgba[pixel], rgba[pixel + 3]], bgra[pixel..(pixel + 4)]);
        }
    }

    [Fact]
    public async Task AFilmCanBePlayedAgain()
    {
        const int Width = 320;
        const int Height = 180;
        var path = Path.Combine(_folder, "film.mp4");
        await Task.Run(() =>
        {
            // The upper half red, the lower half blue; OpenGL has the lower line first
            var pixels = new byte[Width * Height * 4];
            for (var pixel = 0; pixel < Width * Height; pixel++)
            {
                pixels[(pixel * 4) + (pixel < Width * Height / 2 ? 2 : 0)] = 255;
                pixels[(pixel * 4) + 3] = 255;
            }

            var tone = new short[FilmWriter.SoundSampleRate / 30 * 2];
            for (var sample = 0; sample < tone.Length; sample++)
            {
                tone[sample] = (short)(8000 * Math.Sin(sample / 2 * Math.Tau * 480 / FilmWriter.SoundSampleRate));
            }

            using var writer = new FilmWriter(path, Width, Height, 30, withSound: true);
            for (var frame = 0; frame < 30; frame++)
            {
                writer.WriteFrame(pixels, TimeSpan.FromSeconds(frame / 30d));
                writer.WriteSound(tone, TimeSpan.FromSeconds(frame / 30d));
            }

            writer.Finish();
        });

        var (frames, picture) = await Task.Run(() => ReadPictures(path));
        Assert.InRange(frames, 29, 31);
        // BGRA, the upper line first
        AssertColor(picture, Width * 4 * 20, blue: false);
        AssertColor(picture, Width * 4 * 160, blue: true);

        using var sound = new MediaFoundationReader(path);
        Assert.InRange(sound.TotalTime.TotalSeconds, 0.9, 1.2);
        var bytes = new byte[sound.WaveFormat.AverageBytesPerSecond];
        Assert.True(sound.Read(bytes, 0, bytes.Length) > 0);
        Assert.True(MemoryMarshal.Cast<byte, short>(bytes).ToArray().Max() > 6000);
    }

    [Theory]
    [InlineData(1600, 900, 0, 1600, 900)]
    [InlineData(1600, 900, 480, 854, 480)]
    [InlineData(801, 601, 1080, 800, 600)]
    [InlineData(5120, 1440, 0, 3840, 1080)]
    [InlineData(10, 10, 0, 64, 64)]
    public void FitsTheShapeOfTheView(int viewWidth, int viewHeight, int mostHeight, int width, int height)
    {
        Assert.Equal((width, height), FilmOptions.Fit(viewWidth, viewHeight, mostHeight));
    }

    [Theory]
    [InlineData(60, 30, 300)]
    [InlineData(75, 30, 300)]
    [InlineData(30, 30, 300)]
    [InlineData(20, 30, 200)]
    [InlineData(144, 60, 600)]
    public async Task TakesPicturesAtTheRateOfTheFilm(int viewerRate, int filmRate, int expected)
    {
        var recorder = new FilmRecorder(Path.Combine(_folder, "rate.mp4"), new FilmOptions(64, 64, filmRate, WithSound: false, WithInterface: false));
        var taken = Enumerable.Range(0, viewerRate * 10).Count(frame => recorder.TakesPictureNow(TimeSpan.FromSeconds(frame / (double)viewerRate)));
        Assert.InRange(taken, expected * 0.97, expected * 1.03);
        var result = await recorder.StopAsync();
        Assert.NotNull(result.Problem);
        Assert.False(File.Exists(result.Path));
    }

    [Fact]
    public async Task ATimeLapseFilmTakesFewPicturesAndPlaysThemQuickly()
    {
        var options = new FilmOptions(64, 64, 30, WithSound: false, WithInterface: false) { Lapse = TimeSpan.FromSeconds(5) };
        var recorder = new FilmRecorder(Path.Combine(_folder, "lapse.mp4"), options);
        // Ten minutes of a viewer with 20 frames a second
        var taken = 0;
        for (var frame = 0; frame < 20 * 600; frame++)
        {
            var now = TimeSpan.FromSeconds(frame / 20d);
            if (recorder.TakesPictureNow(now))
            {
                taken++;
                recorder.AddPicture(recorder.RentPicture(), now);
                while (recorder.Frames < taken)
                {
                    await Task.Delay(1);
                }
            }
        }

        var result = await recorder.StopAsync();
        Assert.Null(result.Problem);
        Assert.InRange(taken, 119, 121);
        Assert.Equal(taken, result.Frames);
        Assert.Equal(taken / 30d, result.Duration.TotalSeconds, 0.01);
        var (frames, _) = await Task.Run(() => ReadPictures(result.Path));
        Assert.Equal(taken, frames);
    }

    [Fact]
    public async Task SoundStaysWithThePictureOverAGap()
    {
        var recorder = new FilmRecorder(Path.Combine(_folder, "new folder", "gap.mp4"), new FilmOptions(64, 64, 30, WithSound: true, WithInterface: false));
        var block = new float[FilmWriter.SoundSampleRate / 50 * 2];
        for (var frame = 0; frame < 60; frame++)
        {
            recorder.AddPicture(recorder.RentPicture(), recorder.Elapsed);
            // The device stops after a third of the time
            if (frame < 20)
            {
                recorder.AddSound(block);
            }

            await Task.Delay(33);
        }

        // Much longer than two seconds on a busy computer
        var filmed = recorder.Elapsed.TotalSeconds;
        var result = await recorder.StopAsync();
        Assert.Null(result.Problem);
        Assert.Equal(60, result.Frames);
        Assert.InRange(result.Duration.TotalSeconds, 1.8, filmed + 0.5);
        using var sound = new MediaFoundationReader(result.Path);
        Assert.InRange(sound.TotalTime.TotalSeconds, result.Duration.TotalSeconds - 0.6, result.Duration.TotalSeconds + 0.3);
        // After the end nothing is taken any more
        recorder.AddSound(block);
        Assert.False(recorder.TakesPictureNow(TimeSpan.FromHours(1)));
    }

    [Fact]
    public async Task ThePictureStandsStillWhileTheViewIsHidden()
    {
        var recorder = new FilmRecorder(Path.Combine(_folder, "hidden.mp4"), new FilmOptions(64, 64, 30, WithSound: true, WithInterface: false));
        var block = new float[FilmWriter.SoundSampleRate / 50 * 2];
        for (var step = 0; step < 250; step++)
        {
            // Sound all the time, no picture from the first to the fourth second
            if (step is < 50 or > 200)
            {
                recorder.AddPicture(recorder.RentPicture(), recorder.Elapsed);
            }

            recorder.AddSound(block);
            await Task.Delay(20);
        }

        var result = await recorder.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(result.Problem);
        using var sound = new MediaFoundationReader(result.Path);
        Assert.InRange(sound.TotalTime.TotalSeconds, result.Duration.TotalSeconds - 0.6, result.Duration.TotalSeconds + 0.6);
    }

    [Fact]
    public async Task AFolderThatCannotBeMadeIsToldOf()
    {
        var file = Path.Combine(_folder, "file");
        await File.WriteAllTextAsync(file, "x");
        var recorder = new FilmRecorder(Path.Combine(file, "film.mp4"), new FilmOptions(64, 64, 30, WithSound: false, WithInterface: false));
        var result = await recorder.Finished.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.StartsWith("The film could not be written", result.Problem);
        recorder.AddPicture(recorder.RentPicture(), TimeSpan.Zero);
    }

    private static void AssertColor(byte[] picture, int offset, bool blue)
    {
        Assert.InRange(picture[offset], blue ? 200 : 0, blue ? 255 : 60);
        Assert.InRange(picture[offset + 2], blue ? 0 : 200, blue ? 60 : 255);
    }

    /// <summary>Decodes the film: how many pictures, and one from the middle.</summary>
    internal static (int Count, byte[] Picture) ReadPictures(string path)
    {
        MediaFoundationApi.Startup();
        var attributes = MediaFoundationApi.CreateAttributes(1);
        // MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING
        attributes.SetUINT32(new Guid("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d"), 1);
        MediaFoundationInterop.MFCreateSourceReaderFromURL(path, attributes, out var reader);
        const int FirstVideoStream = unchecked((int)0xFFFFFFFC);
        var type = MediaFoundationApi.CreateMediaType();
        type.SetGUID(new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), new Guid("73646976-0000-0010-8000-00AA00389B71"));
        type.SetGUID(new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), new Guid("00000016-0000-0010-8000-00AA00389B71"));
        reader.SetCurrentMediaType(FirstVideoStream, IntPtr.Zero, type);
        var count = 0;
        byte[] picture = [];
        while (true)
        {
            reader.ReadSample(FirstVideoStream, 0, out _, out var flags, out _, out var sample);
            if (sample is not null)
            {
                if (++count == 15)
                {
                    sample.ConvertToContiguousBuffer(out var buffer);
                    buffer.Lock(out var pointer, out _, out var length);
                    picture = new byte[length];
                    Marshal.Copy(pointer, picture, 0, length);
                    buffer.Unlock();
                }

                Marshal.ReleaseComObject(sample);
            }

            if (((int)flags & 2) != 0)
            {
                break;
            }
        }

        Marshal.ReleaseComObject(reader);
        return (count, picture);
    }
}
