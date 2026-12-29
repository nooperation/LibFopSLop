namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The synthetic soft puff the loading-avatar cloud uses. The official viewer fetches
    /// cloud-particle.j2c for LLVOAvatar::idleUpdateLoadingEffect; this generates an equivalent
    /// white radial puff with value-noise edges so no external asset is needed.
    /// </summary>
    public static class WorldCloudParticleTexture
    {
        /// <summary>Stable id the cloud emitters reference; it can never collide with a real asset.</summary>
        public static Guid Id { get; } = new("c10dc10d-c10d-c10d-c10d-c10dc10dc10d");

        public const int Size = 64;

        public static WorldTextureAsset Create()
        {
            const int size = Size;
            var rgba = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var u = (x + 0.5f) / size * 2f - 1f;
                    var v = (y + 0.5f) / size * 2f - 1f;
                    var radius = MathF.Sqrt((u * u) + (v * v));
                    var falloff = Math.Clamp(1f - radius, 0f, 1f);
                    // Two octaves of cheap value noise break the perfect circle into a soft puff.
                    var noise = 0.65f
                        + (0.25f * Noise(u * 5.3f, v * 5.3f))
                        + (0.10f * Noise((u * 11.7f) + 17.3f, (v * 11.7f) - 9.1f));
                    var alpha = falloff * falloff * noise;
                    var offset = ((y * size) + x) * 4;
                    rgba[offset] = 255;
                    rgba[offset + 1] = 255;
                    rgba[offset + 2] = 255;
                    rgba[offset + 3] = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
                }
            }

            return new WorldTextureAsset(Id, size, size, rgba, HasAlpha: true);
        }

        /// <summary>Deterministic value noise in [0, 1] (no dependency on a random generator).</summary>
        private static float Noise(float x, float y)
        {
            var ix = (int)MathF.Floor(x);
            var iy = (int)MathF.Floor(y);
            var fx = x - ix;
            var fy = y - iy;
            var a = Hash(ix, iy);
            var b = Hash(ix + 1, iy);
            var c = Hash(ix, iy + 1);
            var d = Hash(ix + 1, iy + 1);
            var sx = fx * fx * (3f - (2f * fx));
            var sy = fy * fy * (3f - (2f * fy));
            return MathF.Sqrt(MathF.Max(0f, Lerp(Lerp(a, b, sx), Lerp(c, d, sx), sy)));
        }

        private static float Lerp(float from, float to, float amount)
        {
            return from + ((to - from) * amount);
        }

        private static float Hash(int x, int y)
        {
            var value = (uint)((x * 374761393) + (y * 668265263));
            value = (value ^ (value >> 13)) * 1274126177u;
            value ^= value >> 16;
            return (value & 0xFFFFFF) / (float)0xFFFFFF;
        }
    }
}
