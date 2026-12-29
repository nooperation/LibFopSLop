using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The legacy TextureEntry bump codes 3-17 (LLStandardBumpmap, app_settings/std_bump.ini). Each
    /// code names a grid texture whose last channel is a height field; the viewer turns it into a
    /// normal map once (LLBumpImageList::generateNormalMapFromAlpha) and samples it with the face's
    /// diffuse texture coordinates (bumpF.glsl). Faces reference the generated map through a
    /// viewer-local synthetic texture id, so it caches, uploads and binds like any normal map.
    /// </summary>
    public static class WorldStandardBumpMaps
    {
        public const int FirstCode = 3;

        public const int LastCode = 17;

        /// <summary>RenderNormalMapScale's default.</summary>
        public const float NormalMapScale = 64f;

        // std_bump.ini order: woodgrain, bark, bricks, checker, concrete, crustytile, cutstone, discs,
        // gravel, petridish, siding, stonetile, stucco, suction, weave.
        private static readonly Guid[] s_sourceIds =
        [
            new("058c75c0-a0d5-f2f8-43f3-e9699a89c2fc"),
            new("6c9fa78a-1c69-2168-325b-3e03ffa348ce"),
            new("b8eed5f0-64b7-6e12-b67f-43fa8e773440"),
            new("9deab416-9c63-78d6-d558-9a156f12044c"),
            new("db9d39ec-a896-c287-1ced-64566217021e"),
            new("f2d7b6f6-4200-1e9a-fd5b-96459e950f94"),
            new("d9258671-868f-7511-c321-7baef9e948a4"),
            new("d21e44ca-ff1c-a96e-b2ef-c0753426b7d9"),
            new("4726f13e-bd07-f2fb-feb0-bfa2ac58ab61"),
            new("e569711a-27c2-aad4-9246-0c910239a179"),
            new("073c9723-540c-5449-cdd4-0e87fdc159e3"),
            new("ae874d1a-93ef-54fb-5fd3-eb0cb156afc0"),
            new("92e66e00-f56f-598a-7997-048aa64cde18"),
            new("83b77fc6-10b4-63ec-4de7-f40629f238c5"),
            new("735198cf-6ea0-2550-e222-21d3c6a341ae"),
        ];

        // Viewer-local ids for the generated normal maps: a fixed prefix plus the bump code.
        private static readonly Guid[] s_normalMapIds = Enumerable
            .Range(FirstCode, LastCode - FirstCode + 1)
            .Select(code => new Guid(0x53544442, 0x554d, 0x504e, 0x4f, 0x52, 0x4d, 0x41, 0x4c, 0x00, 0x00, (byte)code))
            .ToArray();

        public static bool IsStandardCode(byte bump)
        {
            return bump is >= FirstCode and <= LastCode;
        }

        /// <summary>The grid texture of a standard bump code.</summary>
        public static Guid SourceTextureId(byte bump)
        {
            return IsStandardCode(bump) ? s_sourceIds[bump - FirstCode] : Guid.Empty;
        }

        /// <summary>The synthetic id of the generated normal map for a standard bump code.</summary>
        public static Guid NormalMapId(byte bump)
        {
            return IsStandardCode(bump) ? s_normalMapIds[bump - FirstCode] : Guid.Empty;
        }

        public static bool TryGetCode(Guid normalMapId, out byte bump)
        {
            var index = Array.IndexOf(s_normalMapIds, normalMapId);
            bump = index < 0 ? (byte)0 : (byte)(index + FirstCode);
            return index >= 0;
        }

        /// <summary>
        /// LLBumpImageList::generateNormalMapFromAlpha on decoded RGBA rows (top-down). The height is
        /// the image's last channel: alpha when the texture has one, otherwise blue (equal to the grey
        /// value of a one-channel image). Neighbours wrap; the normal is the sum of the four cross
        /// products of the right/down/left/up height deltas against <see cref="NormalMapScale"/>.
        /// The official writes the height into alpha, which the bump pass ignores; alpha is 255 here
        /// because our normal-map alpha scales legacy glossiness.
        /// </summary>
        public static byte[] GenerateNormalMap(int width, int height, ReadOnlySpan<byte> rgba, bool heightInAlpha)
        {
            if (width <= 0 || height <= 0 || rgba.Length < width * height * 4)
            {
                throw new ArgumentException("The source pixels are incomplete.", nameof(rgba));
            }

            var channel = heightInAlpha ? 3 : 2;
            var output = new byte[width * height * 4];
            var scale = NormalMapScale;
            for (var row = 0; row < height; row++)
            {
                // Rows are top-down here; the official raw image is bottom-up, so its "j - 1" (up
                // vector) is the next row down in this buffer and its "j + 1" (down) the previous one.
                var above = row == 0 ? height - 1 : row - 1;
                var below = row == height - 1 ? 0 : row + 1;
                for (var column = 0; column < width; column++)
                {
                    var right = column == width - 1 ? 0 : column + 1;
                    var left = column == 0 ? width - 1 : column - 1;
                    float centre = rgba[((row * width) + column) * 4 + channel];
                    var rightVector = new Vector3(scale, 0, rgba[((row * width) + right) * 4 + channel] - centre);
                    var leftVector = new Vector3(-scale, 0, rgba[((row * width) + left) * 4 + channel] - centre);
                    var upVector = new Vector3(0, -scale, rgba[((below * width) + column) * 4 + channel] - centre);
                    var downVector = new Vector3(0, scale, rgba[((above * width) + column) * 4 + channel] - centre);
                    var normal = Vector3.Cross(rightVector, downVector)
                        + Vector3.Cross(downVector, leftVector)
                        + Vector3.Cross(leftVector, upVector)
                        + Vector3.Cross(upVector, rightVector);
                    normal = Vector3.Normalize(normal) * 0.5f + new Vector3(0.5f);
                    var index = ((row * width) + column) * 4;
                    output[index] = (byte)(normal.X * 255);
                    output[index + 1] = (byte)(normal.Y * 255);
                    output[index + 2] = (byte)(normal.Z * 255);
                    output[index + 3] = byte.MaxValue;
                }
            }

            return output;
        }
    }
}
