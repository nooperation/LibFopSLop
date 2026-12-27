using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class PortableDataTests : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("portable-").FullName;

        public void Dispose() => Directory.Delete(_root, recursive: true);

        private string Write(string path, string text)
        {
            var full = Path.Combine(_root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
            return full;
        }

        [Fact]
        public void FolderBesideTheProgramDecides()
        {
            var program = Path.Combine(_root, "program");
            Directory.CreateDirectory(program);
            Assert.Equal("usual", PortableData.RootFor(program, "usual"));

            Assert.Null(PortableData.Prepare(program));

            Assert.Equal(Path.Combine(program, PortableData.FolderName), PortableData.RootFor(program, "usual"));
        }

        [Fact]
        public void CopiesWhatCannotBeFetchedAgainOnce()
        {
            var program = Path.Combine(_root, "program");
            var usual = Path.Combine(_root, "usual");
            var folder = Path.Combine(program, PortableData.FolderName);
            Directory.CreateDirectory(program);
            Write("usual/viewer/settings.json", "mine");
            Write("usual/viewer/a.resident/logs/chat.txt", "hello");
            Write("usual/viewer/a.resident/cache/big.bin", "x");
            Write("usual/viewer/shader-cache/s.bin", "x");
            Write("usual/viewer/inventory-cache-1.json", "x");
            Write("usual/assets/v1/a.bin", "x");
            Write("usual/mute/m.txt", "x");
            Write("usual/smoke-test.json", "x");
            PortableData.Prepare(program);

            Assert.Equal(0, PortableData.FinishCopy(usual, folder));

            var copied = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/')).Order(StringComparer.Ordinal);
            Assert.Equal(["mute/m.txt", "viewer/a.resident/logs/chat.txt", "viewer/settings.json"], copied);
            Assert.True(File.Exists(Path.Combine(usual, "viewer/settings.json")));

            // The next start must not bring the old settings back
            Write("program/LibFopSLop-data/viewer/settings.json", "changed");
            PortableData.FinishCopy(usual, folder);
            Assert.Equal("changed", File.ReadAllText(Path.Combine(folder, "viewer/settings.json")));
        }

        [Fact]
        public void SaysWhyTheFolderCannotBeMade()
        {
            var file = Write("notafolder", "x");

            Assert.NotNull(PortableData.Prepare(file));
        }
    }
}
