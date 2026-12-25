using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ExternalEditorTests
{
    private static readonly string s_program = Environment.ProcessPath!;

    [Fact]
    public void QuotesKeepPathsTogether()
    {
        Assert.Equal([@"C:\Program Files\Editor\edit.exe", "--new", "%s"], ExternalEditor.Split(@" ""C:\Program Files\Editor\edit.exe""  --new ""%s"" "));
        Assert.Empty(ExternalEditor.Split("  "));
    }

    [Fact]
    public void TheFileGoesWhereTheMarkerIsOrLast()
    {
        var marked = ExternalEditor.Prepare($"\"{s_program}\" -g \"%s:1\" -w", @"C:\t\a b.lsl", out var error);
        Assert.Equal(string.Empty, error);
        Assert.Equal(["-g", @"C:\t\a b.lsl:1", "-w"], marked!.ArgumentList);
        Assert.False(marked.UseShellExecute);

        Assert.Equal([@"C:\t\a.lsl"], ExternalEditor.Prepare(s_program, @"C:\t\a.lsl", out _)!.ArgumentList);
        Assert.True(ExternalEditor.Prepare(string.Empty, @"C:\t\a.lsl", out _)!.UseShellExecute);
    }

    [Theory]
    [InlineData(@"C:\no\such\program.exe %s")]
    [InlineData("no-such-program-anywhere")]
    [InlineData(@"..\edit.exe")]
    [InlineData("\"\"")]
    public void AMissingProgramIsSaid(string command)
    {
        Assert.Null(ExternalEditor.Prepare(command, "a.lsl", out var error));
        Assert.Contains("not found", error);
    }

    [Fact]
    public void ScriptNamesOfOthersMakeSafeFileNames()
    {
        var item = Guid.Parse("11111111-2222-3333-4444-555555555555");
        Assert.Equal("sl_script_Door v2_11111111222233334444555555555555.lsl", ExternalEditor.FileNameFor("Door/v2".Replace('/', ' '), Guid.Empty, item, luau: false));
        var hostile = ExternalEditor.FileNameFor("..\\..\\a\" & calc %PATH% ^|" + new string('x', 200), Guid.NewGuid(), item, luau: true);
        Assert.EndsWith(".luau", hostile);
        Assert.DoesNotContain(hostile, letter => letter is '\\' or '/' or '"' or '&' or '%' or '^' or '|');
        Assert.True(hostile.Length < 130);
        Assert.Equal("sl_script_11111111222233334444555555555555.lsl", ExternalEditor.FileNameFor("***", Guid.Empty, item, luau: false));
    }

    [Fact]
    public void ChangesByOthersAreSeenOnceAndOwnWritesNever()
    {
        var path = Path.Combine(Path.GetTempPath(), $"libfopslop-{Guid.NewGuid():N}.lsl");
        using (var file = new WatchedScriptFile(path))
        {
            file.Write("one");
            Assert.Null(file.ReadChange());

            // As editors do that put a new file in place of the old one
            File.WriteAllText(path + ".new", "two, longer");
            File.Move(path + ".new", path, overwrite: true);
            Assert.Equal("two, longer", file.ReadChange());
            Assert.Null(file.ReadChange());

            File.WriteAllText(path, string.Empty);
            Assert.Null(file.ReadChange());
            file.Write("three");
            Assert.Null(file.ReadChange());
            Assert.Equal("three", File.ReadAllText(path));

            file.WriteErrors(["(1, 2) : ERROR : Syntax error\r\n"], DateTimeOffset.Now);
            Assert.Contains("Syntax error", File.ReadAllText(path + ".log"));
        }

        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".log"));
    }
}
