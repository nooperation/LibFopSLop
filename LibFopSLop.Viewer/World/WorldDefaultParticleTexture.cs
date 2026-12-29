using LibFopSLop.Jpeg2000;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The default particle sprite. A particle source with a null image id uses the viewer's
    /// <c>pixiesmall</c> texture (llviewerobject.cpp:6437-6447; LLViewerPartSourceScript's default
    /// <c>pixiesmall.j2c</c>, llviewerpartsource.cpp:117-119), sampled with clamped edges. The
    /// 2,845-byte codestream from the official viewer's skin is embedded and decoded with the
    /// in-tree JPEG 2000 decoder (a 128x128 white sprite whose alpha is a soft round glow); a
    /// procedural soft dot is the fallback if decoding ever fails.
    /// </summary>
    public static class WorldDefaultParticleTexture
    {
        /// <summary>Stable id for the sprite; it can never collide with a real asset.</summary>
        public static Guid Id { get; } = new("d0d0d0d0-91e5-4a11-a11e-0000000000d0");

        private static readonly Lazy<WorldTextureAsset> s_asset = new(Decode);

        /// <summary>The decoded sprite (cached; the pixel array must not be modified).</summary>
        public static WorldTextureAsset Asset => s_asset.Value;

        /// <summary>True when <see cref="Asset"/> came from the embedded codestream, not the fallback.</summary>
        public static bool IsOfficialSprite => s_asset.Value.Width == 128 && s_asset.Value.Height == 128;

        private static WorldTextureAsset Decode()
        {
            try
            {
                var bitmap = Jpeg2000Decoder.DecodeRgba(Convert.FromBase64String(PixieSmallCodestream));
                if (bitmap.Width > 0 && bitmap.Height > 0 && bitmap.Rgba.Length == bitmap.Width * bitmap.Height * 4)
                {
                    return new WorldTextureAsset(Id, bitmap.Width, bitmap.Height, bitmap.Rgba, HasAlpha: true);
                }
            }
            catch (Exception exception) when (exception is FormatException or InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException)
            {
            }

            return CreateProceduralDot();
        }

        /// <summary>A white 64x64 sprite whose alpha falls off smoothly from the centre to the edge.</summary>
        public static WorldTextureAsset CreateProceduralDot()
        {
            const int size = 64;
            var rgba = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var u = (x + 0.5f) / size * 2f - 1f;
                    var v = (y + 0.5f) / size * 2f - 1f;
                    var radius = MathF.Sqrt((u * u) + (v * v));
                    // A bright core with a long soft halo, like pixiesmall's alpha profile.
                    var core = Math.Clamp(1f - (radius / 0.12f), 0f, 1f);
                    var halo = MathF.Pow(Math.Clamp(1f - radius, 0f, 1f), 2.2f) * 0.75f;
                    var alpha = MathF.Max(core, halo);
                    var offset = ((y * size) + x) * 4;
                    rgba[offset] = 255;
                    rgba[offset + 1] = 255;
                    rgba[offset + 2] = 255;
                    rgba[offset + 3] = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
                }
            }

            return new WorldTextureAsset(Id, size, size, rgba, HasAlpha: true);
        }

        // newview/skins/default/textures/pixiesmall.j2c from the official viewer, base64.
        private const string PixieSmallCodestream =
              "/0//UQAyAAAAAACAAAAAgAAAAAAAAAAAAAAAgAAAAIAAAAAAAAAAAAAEBwEBBwEBBwEBBwEB/1IADAAAAAQBBQQEAAD/XAAjInce"
            + "dwB3AHbibwBvAG7iZ0xnTGdkUANQA1BFV9JX0ldh/2QAEQABS2FrYWR1LXY0LjIuMf+QAAoAAAAACp8AAf+T39hEFABRhiMgAAYR"
            + "zj+2rT9iUH2AgN+QqBDM7kglR0H+JVSfFVCFxFA7M+azBICAgMH0joPmGwPlEhicCT3hs40FrYrDNP60GjnsCDpWV0O+VsJWhyPn"
            + "QsCCmkQSAICAgMHxjoPlKwHjAEtTxtPKW+V/RjuhCnlwKUOmH8l7cT6zw/oVEUDiTha8HDfPKe3LItnXZvk0wQtjgICAwPhpIHw0"
            + "MD4WgJCQ2rsCzsqpF9r1tzbeb5GQLo3bWV3jDCfLNTlGqHgn0TtxDoPMF8FUaTsO4vzBRmLZSe1R3/l8mFYWVJAEn/G5C8o6IoVc"
            + "tPfdlIqwMnuYuQbWuo0qw0659eafaz1JgICAw9RQ9SQdo8bsIrONgN/6Z0e5vbwXqXFHE0HThJFodDBx4s3DtBpyD4K9ymXB2bgy"
            + "JGoeWVWnEf8cAXah8vt+puL0w/YLO2nYSeRQVpa6VT8SqZ64qB23U3bbvN65PA3K3usgx+83BlwhotMgO3dSuICAgMHaiDKA8GlB"
            + "Okb82m99qHDRIadMJNYWTcamB8yeVvQZDKVRsRJq0j7OJJAPGumo8oyVAp+fTTeAgID8YYDL1NCkFQmAgID8AvxhvjDANKTyFSvI"
            + "XsLGrfFSkXZBtMOAgID8p74zPxmQgZ+5RG8T0AC47g9TZ+u+s7CCE9y52Yz8k94dTjz92lBNIJL+fq0xeXV2dzWaXs40rl+2XKVR"
            + "l4lLR3lxgxq4lqcJJrDVIg9EeLOIEtdSDTCAgID8NA+F/2G0aVmbAxFTNd1bA8W8Si5nBSP9vsykXWd/TvQXevsU8JqecnLy1Lhj"
            + "1UlVYIYBo7Zz8TIX3H0EcWS1otfuUXYwAj41cD2Ve1pcWcuXBHE6mRsgoVyLYGFHdFvgx+FOxzsIqOaTsYiX+/Ohqh3LlCStvrjy"
            + "s2hqVgjYOv6NzEASmnPYAk6zr+0FftqWPc1H2tHysNTlf36gC0LaKzmn/zhkeVLsRiGIQzMYT6B904Jm22nUrB6AgID8dZfE/3gq"
            + "oGKUILzayKdI6GrC3pqy0xu7oEDS5CFFcP1GcEU1KlLQZnaeBcsOo0I+PDcnMTOBR/faF04LNUSdPs9JW4TUCu1WHKHXA3ddbczy"
            + "O60Hroa8w8xJvz85khjJOau/tqi2NbPzC8ypQZyPBMG8SPxV7kgoIy5qCRfvITv+VUWXfipAaHD05bl346VzHnT3TOVZnH4XHOu5"
            + "pm9IRJNUksGOp0cmuEOhFeCCCWZ+oPvunzoXoivSKGF0p+5mDZkcyezZesX9LKrgV3bFMRixiKujU1v6P5YH3SNnEbLHv9p0fAmK"
            + "DhXsNYJFXO9pbYTVOlkKeh/ozEIi1imkfjer5NyKUvWXOky4Jb6HYrYpPK0Vph6vpJOY/0z+xIhj/EXs5iL2q7W0f1TxxJSMWbhW"
            + "WlZto/JXIrC87pxkDIS5Us28nFQfsa97zU5Rs4nXYQxfhUpflU9R/VxTEbSocdkJRAD/L7IeXsodGdGKnNOaErmMn69UUY0jA3a2"
            + "Lh3p4NOB4yQ1luzhseqB8oCAgPw9Cfi3jA+HXJE7BeJoUEjB7DQjc7PETvNJtDAWseDvGjXimc22Wf55jWSdn8jzuxtxeIkPZFbE"
            + "NcP79zBPF6e6aVZlSbTigl3GRg9GA+qSB4SEqnL484zKrJOmluxKE4XoN/Pt+evVmESRBRIC1AgygGmYZutEYA4njbKyMJF50iHc"
            + "lyT3PM7Eg/C2pA3Lpes4OB34e4tzlGaYT5WqWAIrbA0hkwwcPCXS/h0eZ1IgVJ7Oe9k5yWX7wGimR670GeT2sajC2G9y4onMcuei"
            + "qW/0gJuKitKUz8nUnlY0G1o4+o1HHZ/65OhH3urjrZiUox6zJHhVpDFw63TwKhDPtJJoPEvYlVcbAGtheou1ESn2VATY2fmBkGaJ"
            + "lQnI0r1SmjSXmmsk695jNQ0hjdGPXNo42Gy3V6Z4FcqVqR1yYzNvulpp84tz2wboVEwJhc8HXRzWKtCwkHVLUz4AlNXjURVOF3Gy"
            + "g23remUy+6YjCYMGaoADZ8zpFDYGvItjGrCaiEpqrK0ZwI/kwiEc4mIgFNE1YwbYty4pQLMlFVirVWBj3WJhP5EG19Kg4sEEtvG8"
            + "W7YTp7fWTqDha+LiKmnpDy5U9mikbziR5/nb46RbbS419ugsu4HdPvpECRL/fXKI289Zfzn9laWSvyo/89r7s1eUkeqT3o2dL5gD"
            + "qmerfza8olBc7cTT4p5oD+0hmraYzjmnvCuS8z4AulF1b1XeMPlbNyxDCXiZXOBpW35On9NWfuYL+BtHlzVDRD/Y7Q7CLokUWTb0"
            + "I7PJnAYkdLkb/XvsG5MIyBG/l/ExrKMuZxTwYM/DA4CA8EC9YoCAgPA8FEBXiR+z04CAgM80gDmg3MY8m4zljeowyxqDF5uNgICA"
            + "4hksiPy2HNG8jxTmvea8hhD9zsIzyxyXuB+NagqgqBDmy7kBtk81b7WYkIIF6zAPapc4lnMRdoCAgOW82PlUXeDYnlbPzL2y6YpN"
            + "A1c7yGip98nOIQiJ/aEFemSJATz9Bf4Gqe6wXOOaPSa//jGEtbCRDvCg7IFJ8JfisM4vKeuUcn52gY8AY3mgxh42HpFzQo/KZApr"
            + "vvv/aOiQ6qddUHz7mm3kDL59pAJlAFkGhFtaGeFXMC8tx+f8/WfP3vCVE6YlzRseV6+nh0LXTVv+/j4qvNPGlrBpVG6jjFAablAw"
            + "pV/XQPbpK4rxA9g04V/TAYMzHzJg8p2hOV1/R84wVqI3uAtwsh6ptiRhnwpBSMv/CCvcqix4EGoP7dHNTlOWxUckgICA5Q837zTY"
            + "xLwCXVEHNCS8/BI1Vt7r5sYFwyuPWbQ7cfVcgYhqjWCCf71FT4LhJr3usIzYlNBSnNR9rqDQhG+C+m1jOANJ1ZpVkQFBjdOaCjFn"
            + "qF7N4k+EaEod3zHHwQzsznBZSDyRoSmeX97j7w7Lw22B5g2TWdV4hrOWTdifh+BWd45LnKF1fKN3hl68O1eqnS/v59DzU8pjG9ar"
            + "/Fbby4fm3eYgkCPzyr0+lu4F5cJQUTbp1nmtw394yIfrGzCki9MpQWKtFXt9dSo4r1TLzF/h0sEcjUtXqYB1FbYrWwLQZ6/BfvLv"
            + "GgYhE7S1MZcO1CXshnN/QSYZExonOKe1ZHreB9UIhUeuopm9lk8pnDjfmAvGkD5z/M/BQ8hjGGQZHGFjh8yTcdjnvkjyjObVQqW8"
            + "JypRVULrTsH92+tbPpXQ7fsso58hbUFdRGbORArgeUN7dZB5EJlzHcHikld9khzNE5MS3v0p7og+2uhNSxHQoKf1FoAycYga+PoH"
            + "SLDVOXgs9wkCclkxiNg+IJCz4qp3kSvmocaW22SinlO3llm47VcbdNYgI6VLtBrKRRmRB6H6b2qmHBautOEkwgOCQZZfhImHap1T"
            + "nfsR1m8Zr97uHsHWGlwioF2HVAUoRi7OUxA7aoCaCdVTFp7Mn/wS7gM0d7yTOzpdel4ODLH+zb7hr6geEejgJj93cCguDXgaL3yZ"
            + "S30uSOjqON/IOABgG9KxRuHBhX8M5qCX5m5pqkJM/v81AhsfZlgH+1RhiHmAgICAgICAgICAgICAgICAgICAgICAgID/2Q==";
    }
}
