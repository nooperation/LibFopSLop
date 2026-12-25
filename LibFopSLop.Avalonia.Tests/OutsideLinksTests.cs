using System.Runtime.Versioning;
using LibFopSLop.Avalonia.Services;
using Microsoft.Win32;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class OutsideLinksTests
{
    [Theory]
    [InlineData("secondlife://Ahern/128/128/30", true)]
    [InlineData("secondlife:///app/agent/00000000-0000-0000-0000-000000000001/about", true)]
    [InlineData("https://maps.secondlife.com/secondlife/Ahern/128/128/30", true)]
    [InlineData("x-grid-location-info://util.agni.lindenlab.com/region/Ahern/128/128/30", true)]
    [InlineData("https://example.com/secondlife/Ahern", false)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData("secondlife://Ahern/128\n/128", false)]
    [InlineData("Ahern/128/128/30", false)]
    [InlineData("", false)]
    public void OnlySecondLifeLinksAreTaken(string text, bool expected)
    {
        Assert.Equal(expected, OutsideLinks.IsLink(text));
    }

    [Fact]
    public void TheSwitchNamesTheLink()
    {
        Assert.Equal("secondlife://Ahern", OutsideLinks.FromArguments(["--lite", "--URL", "secondlife://Ahern"]));
        Assert.Equal("secondlife://Ahern", OutsideLinks.FromArguments(["secondlife://Ahern"]));
        Assert.Null(OutsideLinks.FromArguments(["--url"]));
        Assert.Null(OutsideLinks.FromArguments(["--url", "https://example.com", "secondlife://Ahern"]));
    }

    [Fact]
    public async Task ARunningViewerGetsTheLinkAndNothingElse()
    {
        var pipe = $"LibFopSLop.Tests.{Guid.NewGuid():N}";
        Assert.False(OutsideLinks.TrySend("secondlife://Ahern", pipe));

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var received = new TaskCompletionSource<string>();
        var listening = OutsideLinks.ListenAsync(link => received.TrySetResult(link), stop.Token, pipe);
        await SendAsync("https://example.com");
        await SendAsync("secondlife://Ahern/1/2/3");

        Assert.Equal("secondlife://Ahern/1/2/3", await received.Task.WaitAsync(stop.Token));
        await stop.CancelAsync();
        await listening;

        async Task SendAsync(string text)
        {
            while (await Task.Run(() => OutsideLinks.TrySend(text, pipe)) == false)
            {
                await Task.Delay(20, stop.Token);
            }
        }
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void SwitchingOffGivesTheLinksBack()
    {
        if (OperatingSystem.IsWindows() == false)
        {
            return;
        }

        // Never the real place, which decides what the user's browser opens
        var root = $@"Software\LibFopSLop.Tests\{Guid.NewGuid():N}";
        try
        {
            using (var command = Registry.CurrentUser.CreateSubKey($@"{root}\secondlife\shell\open\command"))
            {
                command.SetValue(null, "other viewer");
            }

            var registration = new LinkHandlerRegistration(@"C:\viewer.exe", root);
            Assert.False(registration.IsRegistered);
            registration.Register();
            registration.Register();
            Assert.True(registration.IsRegistered);

            registration.Unregister();
            Assert.False(registration.IsRegistered);
            using var restored = Registry.CurrentUser.OpenSubKey($@"{root}\secondlife\shell\open\command");
            Assert.Equal("other viewer", restored?.GetValue(null));
            Assert.Null(Registry.CurrentUser.OpenSubKey($@"{root}\x-grid-location-info"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
            using var parent = Registry.CurrentUser.OpenSubKey(@"Software\LibFopSLop.Tests");
            if (parent is { SubKeyCount: 0, ValueCount: 0 })
            {
                Registry.CurrentUser.DeleteSubKey(@"Software\LibFopSLop.Tests", throwOnMissingSubKey: false);
            }
        }
    }
}
