using LibFopSLop.Avalonia.Services;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class GraphicsPresetStoreTests : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "fopslop-presets-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }

        [Fact]
        public void SavesLoadsAndDeletesNamedPresetsWithDefaultFirst()
        {
            var store = new GraphicsPresetStore(_directory);
            var settings = new ViewerSettings { WorldQualityLevel = 3, WorldDrawDistance = 256, WorldAvatarMaxComplexity = 80000, WorldTonemap = false };

            Assert.Equal([GraphicsPresetStore.DefaultName], store.Names());
            Assert.True(store.Save("Fast / Low?", settings));
            Assert.True(store.Save("Ultra", settings));
            Assert.Equal([GraphicsPresetStore.DefaultName, "Fast / Low?", "Ultra"], store.Names());

            var values = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(store.Load("Fast / Low?"));
            Assert.Equal(3, values[nameof(ViewerSettings.WorldQualityLevel)]);
            Assert.Equal(256, values[nameof(ViewerSettings.WorldDrawDistance)]);
            Assert.Equal(80000u, values[nameof(ViewerSettings.WorldAvatarMaxComplexity)]);
            Assert.Equal(false, values[nameof(ViewerSettings.WorldTonemap)]);
            Assert.Equal(GraphicsPresetStore.SettingNames.Count, values.Count);
            Assert.True(GraphicsPresetStore.Matches(values, settings));

            settings.WorldDrawDistance = 64;
            Assert.False(GraphicsPresetStore.Matches(values, settings));

            Assert.True(store.Delete("Ultra"));
            Assert.False(store.Delete("Ultra"));
            Assert.Null(store.Load("Ultra"));
            Assert.Equal([GraphicsPresetStore.DefaultName, "Fast / Low?"], store.Names());
        }

        [Fact]
        public void DefaultIsBuiltInAndProtected()
        {
            var store = new GraphicsPresetStore(_directory);
            var settings = new ViewerSettings { WorldQualityLevel = 0 };

            Assert.False(store.Save("default", settings));
            Assert.False(store.Save("  ", settings));
            Assert.False(store.Delete(GraphicsPresetStore.DefaultName));
            var defaults = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(store.Load(GraphicsPresetStore.DefaultName));
            Assert.Equal(new ViewerSettings().WorldQualityLevel, defaults[nameof(ViewerSettings.WorldQualityLevel)]);
            Assert.True(GraphicsPresetStore.Matches(defaults, new ViewerSettings()));
        }

        [Fact]
        public void UnknownKeysAndCorruptFilesAreTolerated()
        {
            var store = new GraphicsPresetStore(_directory);
            Directory.CreateDirectory(_directory);
            File.WriteAllText(Path.Combine(_directory, "Old.json"), "{\"WorldDrawDistance\":96,\"RenderRetiredThing\":5}");
            File.WriteAllText(Path.Combine(_directory, "Broken.json"), "{not json");

            var old = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(store.Load("Old"));
            Assert.Equal(96, Assert.Single(old).Value);
            Assert.Null(store.Load("Broken"));
        }
    }
}
