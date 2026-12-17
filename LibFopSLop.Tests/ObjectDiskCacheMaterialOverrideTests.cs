using System.Globalization;
using System.Numerics;
using System.Text;
using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    /// <summary>M4: GLTF material overrides persist with the object cache (LLVOCache generic extras).</summary>
    public sealed class ObjectDiskCacheMaterialOverrideTests
    {
        [Fact]
        public void OverridesRoundTripAcrossInstancesAndLeaveWithTheirRow()
        {
            var root = Path.Combine(Path.GetTempPath(), "fopslop-override-cache-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
            try
            {
                var handle = 0x000003E80000012CUL;
                var message = Encoding.UTF8.GetBytes("{id:i17,te:[i0],od:[{mf:r0.5}]}");
                var snapshot = new WorldObjectSnapshot(Guid.NewGuid(), handle, 17, 0, Vector3.Zero, Quaternion.Identity, Vector3.One, ObjectFlags.None, null);
                var cacheId = Guid.NewGuid();
                using (var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = root }))
                {
                    cache.HasEntries(handle, cacheId);
                    cache.Store(handle, 17, crc: 5, snapshot);
                    cache.StoreMaterialOverride(handle, 17, message);
                    cache.StoreMaterialOverride(handle, 18, message);
                    cache.StoreMaterialOverride(handle, 18, null);
                    Assert.False(cache.TryGetMaterialOverride(handle, 18, out _));
                }

                using (var reloaded = new ObjectDiskCache(new ObjectCacheOptions { Directory = root }))
                {
                    Assert.True(reloaded.HasEntries(handle, cacheId));
                    Assert.True(reloaded.TryGetMaterialOverride(handle, 17, out var stored));
                    Assert.Equal(message, stored);

                    // Removing the row (kill) erases the override with it.
                    reloaded.Remove(handle, 17);
                    Assert.False(reloaded.TryGetMaterialOverride(handle, 17, out _));

                    // A new region cache id drops overrides like rows.
                    reloaded.StoreMaterialOverride(handle, 19, message);
                    reloaded.HasEntries(handle, Guid.NewGuid());
                    Assert.False(reloaded.TryGetMaterialOverride(handle, 19, out _));
                }
            }
            finally
            {
                try
                {
                    if (Directory.Exists(root))
                    {
                        Directory.Delete(root, recursive: true);
                    }
                }
                catch (IOException)
                {
                }
            }
        }
    }
}
