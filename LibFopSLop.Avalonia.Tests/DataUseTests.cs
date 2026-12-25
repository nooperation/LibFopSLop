using System.Net;
using System.Net.Sockets;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class DataUseTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("libfopslop-data").FullName;
    private readonly DayClock _clock = new();

    private string File => Path.Combine(_folder, "data-use.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void DaysAddUpToTheMonthAndSurviveARestart()
    {
        using (var first = new DataUse(File, _clock, listen: false))
        {
            first.Note(new DataAmount(100, 10));
            first.Note(new DataAmount(300, 10));
            Assert.Equal(new DataAmount(300, 10), first.Session);
            _clock.Now = _clock.Now.AddDays(1);
            first.Note(new DataAmount(350, 20));
            Assert.Equal(new DataAmount(50, 10), first.Today);
            Assert.Equal(new DataAmount(350, 20), first.ThisMonth);
        }

        using var second = new DataUse(File, _clock, listen: false);
        Assert.Equal(default, second.Session);
        // All that was not yet written goes to the day it is written on
        Assert.Equal(new DataAmount(350, 20), second.ThisMonth);
        _clock.Now = _clock.Now.AddMonths(1);
        Assert.Equal(default, second.ThisMonth);
    }

    [Fact]
    public void TwoViewersAddToTheSameFile()
    {
        var one = new DataUse(File, _clock, listen: false);
        var two = new DataUse(File, _clock, listen: false);
        one.Note(new DataAmount(1000, 0));
        two.Note(new DataAmount(500, 5));
        one.Dispose();
        two.Dispose();
        using var later = new DataUse(File, _clock, listen: false);
        Assert.Equal(new DataAmount(1500, 5), later.Today);
    }

    [Fact]
    public void ADamagedFileStartsAgain()
    {
        System.IO.File.WriteAllText(File, "{ \"2026-12-24\": [1");
        using var use = new DataUse(File, _clock, listen: false);
        use.Note(new DataAmount(7, 1));
        Assert.Equal(new DataAmount(7, 1), use.Today);
    }

    [Fact]
    public async Task TheRuntimeCountsUdp()
    {
        using var use = new DataUse(File);
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var sender = new UdpClient();
        var packet = new byte[1000];
        for (var wait = 0; wait < 100 && use.Session.In < 5000; wait++)
        {
            await sender.SendAsync(packet, (IPEndPoint)receiver.Client.LocalEndPoint!);
            await receiver.ReceiveAsync();
            await Task.Delay(100);
        }

        Assert.True(use.Session.In >= 5000);
        Assert.True(use.Session.Out >= 5000);
    }

    private sealed class DayClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
