using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class StartArgumentsTests
{
    [Fact]
    public void AnAccountAndAPlaceAreRead()
    {
        Assert.Equal(new StartArguments("First Last", null), StartArguments.Read(["--account", "First Last"]));
        Assert.Equal(new StartArguments("First Last", "home"), StartArguments.Read(["--place", "home", "--ACCOUNT", " First Last "]));
    }

    [Theory]
    [InlineData()]
    [InlineData("--account")]
    [InlineData("--account", "--place", "home")]
    [InlineData("--place", "home")]
    [InlineData("--url", "secondlife://Ahern/1/2/3", "--account", "First Last")]
    [InlineData("--account", "First Last", "secondlife:///app/teleport/Ahern")]
    [InlineData("--url", "nothing", "--account", "First Last")]
    public void ALinkNeverChoosesTheAccount(params string[] arguments) => Assert.Null(StartArguments.Read(arguments));

    [Fact]
    public void AShortcutHasNoRoomForMoreArguments()
    {
        Assert.Equal("--account \"First Last\"", AccountShortcut.ArgumentsFor("First Last "));
        Assert.Null(AccountShortcut.ArgumentsFor("First\" --place \"x"));
        Assert.Equal("Second Life - a_b.lnk", AccountShortcut.FileNameFor("a/b"));
    }

    [Fact]
    public void AShortcutIsWritten()
    {
        if (OperatingSystem.IsWindows() == false)
        {
            return;
        }

        var folder = Directory.CreateTempSubdirectory("fopslop-shortcut-");
        try
        {
            var path = AccountShortcut.Create(folder.FullName, "First Last", @"C:\Windows\notepad.exe");
            var text = System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(path)) + System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(path)[1..]);
            Assert.Contains("--account \"First Last\"", text);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void TheEndOfABlockSaysTheDateWhenItIsNotToday()
    {
        var now = new DateTimeOffset(2026, 12, 25, 10, 0, 0, DateTimeOffset.Now.Offset);
        Assert.Equal($"{now.AddHours(1):t}", TimedBlock.UntilText(now.AddHours(1), now));
        Assert.Equal($"{now.AddDays(1):g}", TimedBlock.UntilText(now.AddDays(1), now));
    }
}
