using System;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>A picture the renderer uploads by itself, outside the world texture cache. Rows run top-down.</summary>
    public sealed record WorldEffectImage(Guid Id, int Width, int Height, byte[] Rgba)
    {
        // LLImageGL's pick mask counts a texel as solid above this alpha
        private const byte SolidAlpha = 32;

        /// <summary>Whether the texel is solid at a point of the picture; 0,0 is the top left, 1,1 the bottom right.</summary>
        public bool IsSolidAt(double x, double y)
        {
            if (Width <= 0 || Height <= 0 || x < 0 || y < 0 || x > 1 || y > 1)
            {
                return false;
            }

            var column = Math.Min((int)(x * Width), Width - 1);
            var row = Math.Min((int)(y * Height), Height - 1);
            var offset = (row * Width + column) * 4 + 3;
            return offset < Rgba.Length && Rgba[offset] > SolidAlpha;
        }
    }
}
