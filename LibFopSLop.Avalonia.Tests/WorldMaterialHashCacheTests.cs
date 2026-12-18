using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldMaterialHashCacheTests
    {
        [Fact]
        public void CachedHashMatchesTheRecordHashAndLeavesEqualityAlone()
        {
            var cached = new WorldSurfaceMaterial { TextureId = Guid.NewGuid(), Color = new Vector4(0.5f, 1f, 1f, 1f), Glow = 0.2f };
            var fresh = cached with { };

            Assert.Equal(cached.GetHashCode(), cached.CachedHashCode);
            Assert.Equal(cached.CachedHashCode, cached.CachedHashCode);
            // One instance has a filled cache slot, the other does not: still equal, same hash.
            Assert.Equal(cached, fresh);
            Assert.Equal(cached.GetHashCode(), fresh.GetHashCode());
            Assert.True(WorldSurfaceMaterial.CachedHashComparer.Instance.Equals(cached, fresh));
        }

        [Fact]
        public void WithCloneDoesNotReuseTheSourceHash()
        {
            var source = new WorldSurfaceMaterial { TextureId = Guid.NewGuid() };
            _ = source.CachedHashCode;
            var changed = source with { Glow = 0.75f };

            Assert.Equal(changed.GetHashCode(), changed.CachedHashCode);
            Assert.NotEqual(source.CachedHashCode, changed.CachedHashCode);
        }

        [Fact]
        public void StaticPackHashesMatchTheAutoAlphaVariants()
        {
            var maskable = new WorldSurfaceMaterial { TextureId = Guid.NewGuid() };
            var (hash, blend, mask) = maskable.StaticPackHashes;
            Assert.Equal(maskable.GetHashCode(), hash);
            Assert.Equal(maskable.WithAutoAlphaBlend().GetHashCode(), blend);
            Assert.Equal(maskable.WithAutoAlphaMask().GetHashCode(), mask);

            var glowing = maskable with { Glow = 0.5f, AutoDetectAlpha = false };
            var (glowHash, glowBlend, glowMask) = glowing.StaticPackHashes;
            Assert.Equal(glowing.GetHashCode(), glowHash);
            Assert.Equal(glowHash, glowBlend);
            Assert.Equal(glowHash, glowMask);
        }
    }
}
