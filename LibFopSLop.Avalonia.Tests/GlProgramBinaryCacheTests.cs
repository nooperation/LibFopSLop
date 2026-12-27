using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class GlProgramBinaryCacheTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();

    [Fact]
    public void TheNewestThatFitStay()
    {
        Write("old", 40, days: 3);
        Write("middle", 40, days: 2);
        Write("new", 40, days: 1);

        Assert.Equal((1, 40L), GlProgramBinaryCache.Trim(_directory.FullName, Now, 100));
        Assert.Equal(["middle", "new"], Names());
        Assert.Equal((0, 0L), GlProgramBinaryCache.Trim(_directory.FullName, Now, 100));
    }

    [Fact]
    public void ASmallOldOneDoesNotOutliveALargeNewerOne()
    {
        Write("small", 10, days: 3);
        Write("large", 90, days: 2);
        Write("new", 50, days: 1);

        GlProgramBinaryCache.Trim(_directory.FullName, Now, 100);
        Assert.Equal(["new"], Names());
    }

    [Fact]
    public void WhatNobodyUsedForLongGoes_AndOtherFilesStay()
    {
        Write("unused", 10, days: 61);
        Write("used", 10, days: 59);
        File.WriteAllText(Path.Combine(_directory.FullName, "readme.txt"), "x");

        Assert.Equal((1, 10L), GlProgramBinaryCache.Trim(_directory.FullName, Now, 100));
        Assert.Equal(["readme", "used"], Names());
    }

    [Fact]
    public void AMissingFolderIsFine()
    {
        Assert.Equal((0, 0L), GlProgramBinaryCache.Trim(Path.Combine(_directory.FullName, "none"), Now, 100));
    }

    public void Dispose() => _directory.Delete(recursive: true);

    private string[] Names() => [.. _directory.GetFiles().Select(static file => Path.GetFileNameWithoutExtension(file.Name)).Order(StringComparer.Ordinal)];

    private void Write(string name, int bytes, int days)
    {
        var path = Path.Combine(_directory.FullName, name + ".bin");
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTimeUtc(path, Now.AddDays(-days));
    }
}
