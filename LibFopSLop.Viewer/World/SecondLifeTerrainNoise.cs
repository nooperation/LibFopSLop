using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The noise the official viewer uses for terrain composition (newview/noise.cpp and noise.h): classic 2D Perlin
    /// gradient noise over a 256-entry permutation and gradient table filled by <c>rand()</c> after <c>srand(42)</c>.
    /// Windows builds use the MSVC CRT generator, reproduced here so the detail-texture layout matches that viewer.
    /// </summary>
    public static class SecondLifeTerrainNoise
    {
        private const int B = 0x100;
        private const float NF32 = 4096f;
        private static readonly int[] s_permutation = new int[B + B + 2];
        private static readonly float[] s_gradients = new float[(B + B + 2) * 2];

        static SecondLifeTerrainNoise()
        {
            // noise.h init(): per entry, one g1, two g2 and three g3 values are drawn in that order (g1/g3 are
            // unused by noise2 but advance the generator), then the permutation is shuffled.
            var seed = 42u;
            int Rand()
            {
                seed = unchecked((seed * 214013u) + 2531011u);
                return (int)((seed >> 16) & 0x7FFF);
            }

            int i;
            for (i = 0; i < B; i++)
            {
                s_permutation[i] = i;
                _ = Rand();
                var x = (float)((Rand() % (B + B)) - B) / B;
                var y = (float)((Rand() % (B + B)) - B) / B;
                var scale = 1f / MathF.Sqrt((x * x) + (y * y));
                s_gradients[i * 2] = x * scale;
                s_gradients[(i * 2) + 1] = y * scale;
                _ = Rand();
                _ = Rand();
                _ = Rand();
            }

            while (--i != 0)
            {
                var swap = s_permutation[i];
                var j = Rand() % B;
                s_permutation[i] = s_permutation[j];
                s_permutation[j] = swap;
            }

            for (i = 0; i < B + 2; i++)
            {
                s_permutation[B + i] = s_permutation[i];
                s_gradients[(B + i) * 2] = s_gradients[i * 2];
                s_gradients[((B + i) * 2) + 1] = s_gradients[(i * 2) + 1];
            }
        }

        /// <summary>noise.cpp <c>noise2</c>: roughly -0.7..0.7, period 256 lattice units.</summary>
        public static float Noise2(float x, float y)
        {
            Setup(x, out var bx0, out var bx1, out var rx0, out var rx1);
            Setup(y, out var by0, out var by1, out var ry0, out var ry1);
            var i = s_permutation[bx0];
            var j = s_permutation[bx1];
            var b00 = s_permutation[i + by0];
            var b10 = s_permutation[j + by0];
            var b01 = s_permutation[i + by1];
            var b11 = s_permutation[j + by1];
            var sx = rx0 * rx0 * (3f - (2f * rx0));
            var sy = ry0 * ry0 * (3f - (2f * ry0));
            var u = (rx0 * s_gradients[b00 * 2]) + (ry0 * s_gradients[(b00 * 2) + 1]);
            var v = (rx1 * s_gradients[b10 * 2]) + (ry0 * s_gradients[(b10 * 2) + 1]);
            var a = u + (sx * (v - u));
            u = (rx0 * s_gradients[b01 * 2]) + (ry1 * s_gradients[(b01 * 2) + 1]);
            v = (rx1 * s_gradients[b11 * 2]) + (ry1 * s_gradients[(b11 * 2) + 1]);
            var b = u + (sx * (v - u));
            return a + (sy * (b - a));
        }

        /// <summary>noise.h <c>turbulence2</c>: octaves from <paramref name="frequency"/> down to 1, each weighted 1/f.</summary>
        public static float Turbulence2(float x, float y, float frequency)
        {
            var total = 0f;
            for (; frequency >= 1f; frequency *= 0.5f)
            {
                total += Noise2(frequency * x, frequency * y) / frequency;
            }

            return total;
        }

        // noise.h fast_setup: the lattice index wraps through a byte.
        private static void Setup(float value, out int b0, out int b1, out float r0, out float r1)
        {
            r1 = value + NF32;
            var truncated = (int)r1;
            var low = (byte)truncated;
            b0 = low;
            b1 = (byte)(low + 1);
            r0 = r1 - truncated;
            r1 = r0 - 1f;
        }
    }

    /// <summary>One region's composition inputs: its global origin, its offset in the scene frame and its height bands.</summary>
    /// <param name="Starts">TerrainStartHeight 00, 01, 10, 11 (wire order; the first digit is the east axis).</param>
    /// <param name="Ranges">TerrainHeightRange in the same order.</param>
    public readonly record struct WorldTerrainCompositionRegion(
        double GlobalX,
        double GlobalY,
        int FrameX,
        int FrameY,
        Vector4 Starts,
        Vector4 Ranges);

    /// <summary>
    /// What a terrain patch needs to compute the official per-vertex composition (texture layer, 0..3) and ramp noise
    /// (alpha-ramp row): its own region, the east/north/north-east neighbours for its far edge
    /// (LLViewerRegion::getCompositionXY), and the agent region's detail-texture phase (LLDrawPoolTerrain texgen).
    /// </summary>
    public readonly record struct WorldTerrainComposition(
        WorldTerrainCompositionRegion Region,
        WorldTerrainCompositionRegion? East,
        WorldTerrainCompositionRegion? North,
        WorldTerrainCompositionRegion? NorthEast,
        Vector2 DetailOffset)
    {
        private const int RegionWidth = WorldTerrainCoordinates.RegionSize;
        // llvlcomposition.cpp generateHeights.
        private const float CompositionXyScaleInverse = 1f / 4.9215f;
        private const float LowFrequencyScale = 0.2222222222f;
        private const float SlopeSquared = 1.5f * 1.5f;
        private const float NoiseMagnitude = 2f;
        private const float AssetCount = 4f;
        // llsurfacepatch.cpp eval: the alpha-ramp row noise.
        private const float RampXyScaleInverse = (1f / (4.9215f * 7f)) * 0.2222222222f;

        /// <summary>A region with the given bands at the scene origin (fixtures and tests).</summary>
        public static WorldTerrainComposition ForRegion(Vector4 starts, Vector4 ranges)
        {
            return new WorldTerrainComposition(new WorldTerrainCompositionRegion(0, 0, 0, 0, starts, ranges), null, null, null, Vector2.Zero);
        }

        /// <summary>
        /// The per-vertex evaluator for a patch build: binds the cached noise fields of this region and its neighbours
        /// once, so each vertex costs table reads and the band arithmetic instead of four Perlin evaluations.
        /// </summary>
        public WorldTerrainCompositionSampler Prepare()
        {
            return new WorldTerrainCompositionSampler(this);
        }

        /// <summary>
        /// LLViewerRegion::getCompositionXY at a scene-frame grid point inside or on the far edge of this region
        /// (one-off form of <see cref="WorldTerrainCompositionSampler.CompositionAt"/>).
        /// </summary>
        public float CompositionAt<TSampler>(int sceneX, int sceneY, float vertexHeight, ref TSampler height)
            where TSampler : ITerrainHeightSampler, allows ref struct
        {
            return Prepare().CompositionAt(sceneX, sceneY, vertexHeight, ref height);
        }

        /// <summary>LLSurfacePatch::eval texcoord1.y (one-off form of <see cref="WorldTerrainCompositionSampler.RampNoiseAt"/>).</summary>
        public float RampNoiseAt(int sceneX, int sceneY)
        {
            return Prepare().RampNoiseAt(sceneX, sceneY);
        }

        internal static float Twiddle(double globalX, double globalY)
        {
            var noiseX = (float)globalX * CompositionXyScaleInverse;
            var noiseY = (float)globalY * CompositionXyScaleInverse;
            var twiddle = SecondLifeTerrainNoise.Noise2(noiseX * LowFrequencyScale, noiseY * LowFrequencyScale) * 6.5f;
            twiddle += SecondLifeTerrainNoise.Turbulence2(noiseX, noiseY, 2f) * SlopeSquared;
            return twiddle * NoiseMagnitude;
        }

        internal static float RampNoise(double globalX, double globalY)
        {
            var x = (float)globalX * RampXyScaleInverse % 256f;
            var y = (float)globalY * RampXyScaleInverse % 256f;
            return Math.Clamp((SecondLifeTerrainNoise.Noise2(x, y) * 0.75f) + 0.5f, 0f, 1f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float Value(in WorldTerrainCompositionRegion region, float[] twiddle, int x, int y, float height)
        {
            var xFraction = x * (1f / RegionWidth);
            var yFraction = y * (1f / RegionWidth);
            var start = Bilinear(region.Starts, xFraction, yFraction);
            var range = Bilinear(region.Ranges, xFraction, yFraction);
            var scaled = (height + twiddle[(y * RegionWidth) + x] - start) * AssetCount / MathF.Max(range, 0.001f);
            return Math.Clamp(scaled, 0f, 3f);
        }

        // llvlcomposition.cpp bilinear(v00, v01, v10, v11): the third value (index 2, "10") weighs x * (1 - y).
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Bilinear(Vector4 corners, float x, float y)
        {
            var inverseX = 1f - x;
            var inverseY = 1f - y;
            return (inverseX * inverseY * corners.X)
                + (x * inverseY * corners.Z)
                + (inverseX * y * corners.Y)
                + (x * y * corners.W);
        }
    }

    /// <summary>
    /// <see cref="WorldTerrainComposition"/> bound to its regions' noise fields (<see cref="WorldTerrainNoiseField"/>).
    /// </summary>
    public readonly struct WorldTerrainCompositionSampler
    {
        private const int RegionWidth = WorldTerrainCoordinates.RegionSize;
        private readonly WorldTerrainComposition _composition;
        private readonly WorldTerrainNoiseField _region;
        private readonly WorldTerrainNoiseField? _east;
        private readonly WorldTerrainNoiseField? _north;
        private readonly WorldTerrainNoiseField? _northEast;

        internal WorldTerrainCompositionSampler(WorldTerrainComposition composition)
        {
            _composition = composition;
            _region = WorldTerrainNoiseField.For(composition.Region.GlobalX, composition.Region.GlobalY);
            _east = composition.East is { } east ? WorldTerrainNoiseField.For(east.GlobalX, east.GlobalY) : null;
            _north = composition.North is { } north ? WorldTerrainNoiseField.For(north.GlobalX, north.GlobalY) : null;
            _northEast = composition.NorthEast is { } northEast ? WorldTerrainNoiseField.For(northEast.GlobalX, northEast.GlobalY) : null;
        }

        /// <summary>
        /// LLViewerRegion::getCompositionXY at a scene-frame grid point inside or on the far edge of this region.
        /// <paramref name="height"/> samples the terrain height at a scene-frame grid point (only read on the far edge).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float CompositionAt<TSampler>(int sceneX, int sceneY, float vertexHeight, ref TSampler height)
            where TSampler : ITerrainHeightSampler, allows ref struct
        {
            var region = _composition.Region;
            var x = sceneX - region.FrameX;
            var y = sceneY - region.FrameY;
            if ((uint)x < RegionWidth && (uint)y < RegionWidth)
            {
                return WorldTerrainComposition.Value(region, _region.Twiddle, x, y, vertexHeight);
            }

            return EdgeComposition(sceneX, sceneY, x, y, vertexHeight, ref height);
        }

        /// <summary>LLSurfacePatch::eval texcoord1.y: the alpha-ramp row from global grid coordinates.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float RampNoiseAt(int sceneX, int sceneY)
        {
            var region = _composition.Region;
            var x = sceneX - region.FrameX;
            var y = sceneY - region.FrameY;
            return (uint)x <= RegionWidth && (uint)y <= RegionWidth
                ? _region.Ramp[(y * (RegionWidth + 1)) + x]
                : WorldTerrainComposition.RampNoise(region.GlobalX + x, region.GlobalY + y);
        }

        private float EdgeComposition<TSampler>(int sceneX, int sceneY, int x, int y, float vertexHeight, ref TSampler height)
            where TSampler : ITerrainHeightSampler, allows ref struct
        {
            var region = _composition.Region;
            var ourX = Math.Clamp(x, 0, RegionWidth - 1);
            var ourY = Math.Clamp(y, 0, RegionWidth - 1);
            if (x < RegionWidth && y < RegionWidth)
            {
                // Before the region's origin (never built; kept total for callers) clamps like getValueScaled.
                return WorldTerrainComposition.Value(region, _region.Twiddle, ourX, ourY, vertexHeight);
            }

            var ours = WorldTerrainComposition.Value(
                region,
                _region.Twiddle,
                ourX,
                ourY,
                height.Sample(region.FrameX + ourX, region.FrameY + ourY));
            var (adjacent, field) = x >= RegionWidth
                ? (y >= RegionWidth ? (_composition.NorthEast, _northEast) : (_composition.East, _east))
                : (_composition.North, _north);
            if (adjacent is not { } neighbour || field is null)
            {
                // getValueScaled clamps to the last column/row.
                return ours;
            }

            var neighbourX = Math.Clamp(sceneX - neighbour.FrameX, 0, RegionWidth - 1);
            var neighbourY = Math.Clamp(sceneY - neighbour.FrameY, 0, RegionWidth - 1);
            // Different simulators need not share composition values; keep the neighbour's fraction but move it
            // within one layer of ours.
            var adjacentValue = WorldTerrainComposition.Value(neighbour, field.Twiddle, neighbourX, neighbourY, vertexHeight);
            while (MathF.Abs(ours - adjacentValue) >= 1f)
            {
                adjacentValue += ours > adjacentValue ? 1f : -1f;
            }

            return adjacentValue;
        }
    }

    /// <summary>
    /// A region's height-independent composition noise, filled once per global origin and shared by every patch build:
    /// the twiddle (llvlcomposition.cpp generateHeights) at its 256x256 grid and the ramp noise (llsurfacepatch.cpp eval)
    /// at its 257x257 vertex grid. Bounded: the cache is dropped wholesale past <see cref="MaximumCachedRegions"/>.
    /// </summary>
    public sealed class WorldTerrainNoiseField
    {
        private const int RegionWidth = WorldTerrainCoordinates.RegionSize;
        private const int MaximumCachedRegions = 32;
        private static readonly ConcurrentDictionary<(double X, double Y), Lazy<WorldTerrainNoiseField>> s_cache = new();

        private WorldTerrainNoiseField(double globalX, double globalY)
        {
            Twiddle = new float[RegionWidth * RegionWidth];
            Ramp = new float[(RegionWidth + 1) * (RegionWidth + 1)];
            for (var y = 0; y <= RegionWidth; y++)
            {
                for (var x = 0; x <= RegionWidth; x++)
                {
                    if (x < RegionWidth && y < RegionWidth)
                    {
                        Twiddle[(y * RegionWidth) + x] = WorldTerrainComposition.Twiddle(globalX + x, globalY + y);
                    }

                    Ramp[(y * (RegionWidth + 1)) + x] = WorldTerrainComposition.RampNoise(globalX + x, globalY + y);
                }
            }
        }

        /// <summary>Lets go of every region's field (half a megabyte each). The next build of a patch fills its own again.</summary>
        public static void Forget() => s_cache.Clear();

        internal float[] Twiddle { get; }

        internal float[] Ramp { get; }

        public static WorldTerrainNoiseField For(double globalX, double globalY)
        {
            if (s_cache.TryGetValue((globalX, globalY), out var cached) == true)
            {
                return cached.Value;
            }

            if (s_cache.Count >= MaximumCachedRegions)
            {
                s_cache.Clear();
            }

            return s_cache.GetOrAdd(
                (globalX, globalY),
                static key => new Lazy<WorldTerrainNoiseField>(() => new WorldTerrainNoiseField(key.X, key.Y))).Value;
        }
    }

    /// <summary>
    /// Resolves <see cref="WorldTerrainComposition"/> per region for one static build. Patches sit in the scene (agent
    /// region) frame, neighbours one region width away, so a region's frame is its patch position rounded down to the
    /// region grid and its global origin comes from its handle (south-west corner in global metres, X high / Y low).
    /// </summary>
    public sealed class WorldTerrainCompositionResolver
    {
        private const int RegionWidth = WorldTerrainCoordinates.RegionSize;
        // RenderTerrainScale (settings.xml default 12 m per detail-texture repeat).
        private const double DetailRepeatMetres = 12.0;
        private readonly WorldSceneSnapshot _scene;
        private readonly Dictionary<(int X, int Y), ulong> _regionsByFrame = [];
        private readonly Dictionary<ulong, WorldTerrainComposition> _byRegion = [];
        private Vector2? _detailOffset;

        public WorldTerrainCompositionResolver(WorldSceneSnapshot scene)
        {
            ArgumentNullException.ThrowIfNull(scene);
            _scene = scene;
            foreach (var patch in scene.Terrain)
            {
                _regionsByFrame.TryAdd(FrameOf(patch), patch.RegionHandle);
            }
        }

        public WorldTerrainComposition For(WorldTerrainPatch patch)
        {
            ArgumentNullException.ThrowIfNull(patch);
            if (_byRegion.TryGetValue(patch.RegionHandle, out var cached) == true)
            {
                return cached;
            }

            var frame = FrameOf(patch);
            var region = RegionAt(frame, patch.RegionHandle);
            if (_detailOffset is null)
            {
                // lldrawpoolterrain.cpp: offset = fmod(agent region origin, repeat) / repeat; the agent region's global
                // origin is any region's origin minus its frame offset.
                var agentX = region.GlobalX - region.FrameX;
                var agentY = region.GlobalY - region.FrameY;
                _detailOffset = new Vector2(
                    (float)(PositiveRemainder(agentX, DetailRepeatMetres) / DetailRepeatMetres),
                    (float)(PositiveRemainder(agentY, DetailRepeatMetres) / DetailRepeatMetres));
            }

            var composition = new WorldTerrainComposition(
                region,
                Neighbour(frame.X + RegionWidth, frame.Y),
                Neighbour(frame.X, frame.Y + RegionWidth),
                Neighbour(frame.X + RegionWidth, frame.Y + RegionWidth),
                _detailOffset.Value);
            _byRegion[patch.RegionHandle] = composition;
            return composition;
        }

        private WorldTerrainCompositionRegion? Neighbour(int frameX, int frameY)
        {
            return _regionsByFrame.TryGetValue((frameX, frameY), out var handle) == true
                ? RegionAt((frameX, frameY), handle)
                : null;
        }

        private WorldTerrainCompositionRegion RegionAt((int X, int Y) frame, ulong handle)
        {
            var material = _scene.TerrainMaterials.TryGetValue(handle, out var regionMaterial) == true
                ? regionMaterial
                : _scene.TerrainMaterial;
            // A handle of 0 (fixtures) puts the scene frame at the global origin.
            var globalX = handle == 0 ? frame.X : (double)(handle >> 32);
            var globalY = handle == 0 ? frame.Y : (double)(handle & 0xFFFFFFFFu);
            return new WorldTerrainCompositionRegion(
                globalX,
                globalY,
                frame.X,
                frame.Y,
                // settings.xml TerrainColorStartHeight / TerrainColorHeightRange seed LLVLComposition's bands.
                Corners(material.HeightStarts, 20f),
                Corners(material.HeightRanges, 60f));
        }

        private static (int X, int Y) FrameOf(WorldTerrainPatch patch)
        {
            return (
                (int)Math.Floor(patch.PatchX * patch.Size / (double)RegionWidth) * RegionWidth,
                (int)Math.Floor(patch.PatchY * patch.Size / (double)RegionWidth) * RegionWidth);
        }

        private static Vector4 Corners(IReadOnlyList<float> values, float fallback)
        {
            return new Vector4(
                values.Count > 0 ? values[0] : fallback,
                values.Count > 1 ? values[1] : fallback,
                values.Count > 2 ? values[2] : fallback,
                values.Count > 3 ? values[3] : fallback);
        }

        private static double PositiveRemainder(double value, double divisor)
        {
            var remainder = value % divisor;
            return remainder < 0 ? remainder + divisor : remainder;
        }
    }

    /// <summary>Terrain height at a scene-frame grid point (the mesh builder's patch sampler).</summary>
    public interface ITerrainHeightSampler
    {
        float Sample(int sceneX, int sceneY);
    }
}
