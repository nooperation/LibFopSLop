using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class DiskCacheFolderTests
{
    [Fact]
    public void OnlyOldTemporaryFilesAreDeleted()
    {
        var directory = Directory.CreateTempSubdirectory("fopslop-trim-");
        try
        {
            var old = Path.Combine(directory.FullName, "a.rgba.1.tmp");
            var recent = Path.Combine(directory.FullName, "b.rgba.2.tmp");
            var entry = Path.Combine(directory.FullName, "c.rgba");
            foreach (var path in new[] { old, recent, entry })
            {
                File.WriteAllBytes(path, new byte[10]);
            }

            var now = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(old, now - TimeSpan.FromDays(2));
            File.SetLastWriteTimeUtc(entry, now - TimeSpan.FromDays(2));

            Assert.Equal(10, DiskCacheFolder.DeleteAbandonedTemporaryFiles(directory.FullName, now));
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(recent));
            Assert.True(File.Exists(entry));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
