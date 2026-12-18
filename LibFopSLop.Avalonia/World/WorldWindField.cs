using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The region wind lattice (LLWind): a 16x16 grid of horizontal velocities covering the region, bilinearly
    /// sampled and scaled by the viewer's WIND_SCALE_HACK.
    /// </summary>
    public sealed class WorldWindField
    {
        private const int GridSize = 16;
        private const float WindScaleHack = 2f;
        private const float RegionWidth = 256f;

        private readonly float[] _velocityX;
        private readonly float[] _velocityY;

        public WorldWindField(float[] velocityX, float[] velocityY)
        {
            ArgumentNullException.ThrowIfNull(velocityX);
            ArgumentNullException.ThrowIfNull(velocityY);
            if (velocityX.Length != GridSize * GridSize || velocityY.Length != GridSize * GridSize)
            {
                throw new ArgumentException("Wind lattices must contain 16x16 samples.");
            }

            _velocityX = velocityX;
            _velocityY = velocityY;
        }

        /// <summary>LLWind::init fills both components with 0.5 until the simulator sends a wind layer.</summary>
        public static WorldWindField Default { get; } = new(Filled(0.5f), Filled(0.5f));

        /// <summary>The same velocity everywhere in the region (diagnostics and fixture tests).</summary>
        public static WorldWindField Uniform(float velocityX, float velocityY) => new(Filled(velocityX), Filled(velocityY));

        /// <summary>LLWind::getVelocity for a position relative to the region's south-west corner.</summary>
        public Vector3 VelocityAt(Vector3 regionPosition)
        {
            var x = Wrap(regionPosition.X);
            var y = Wrap(regionPosition.Y);
            var gridX = x * GridSize / RegionWidth;
            var gridY = y * GridSize / RegionWidth;
            var i = (int)MathF.Floor(gridX);
            var j = (int)MathF.Floor(gridY);
            var k = i + j * GridSize;
            var dx = gridX - i;
            var dy = gridY - j;
            float velocityX;
            float velocityY;
            if (i < GridSize - 1 && j < GridSize - 1)
            {
                velocityX = _velocityX[k] * (1 - dx) * (1 - dy)
                    + _velocityX[k + 1] * dx * (1 - dy)
                    + _velocityX[k + GridSize] * dy * (1 - dx)
                    + _velocityX[k + GridSize + 1] * dx * dy;
                velocityY = _velocityY[k] * (1 - dx) * (1 - dy)
                    + _velocityY[k + 1] * dx * (1 - dy)
                    + _velocityY[k + GridSize] * dy * (1 - dx)
                    + _velocityY[k + GridSize + 1] * dx * dy;
            }
            else
            {
                velocityX = _velocityX[k];
                velocityY = _velocityY[k];
            }

            return new Vector3(velocityX, velocityY, 0) * WindScaleHack;
        }

        private static float Wrap(float value)
        {
            if (value < 0 || float.IsFinite(value) == false)
            {
                return 0;
            }

            return value >= RegionWidth ? value % RegionWidth : value;
        }

        private static float[] Filled(float value)
        {
            var values = new float[GridSize * GridSize];
            Array.Fill(values, value);
            return values;
        }
    }
}
