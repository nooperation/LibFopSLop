using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Conservative screen-space bounds in view "tangent space" (x/z, y/z of a view-space point),
    /// used to decide whether two transparent items can be drawn out of depth order. An item that
    /// reaches the camera plane is unbounded and overlaps everything.
    /// </summary>
    public readonly record struct WorldScreenBounds(float MinX, float MaxX, float MinY, float MaxY)
    {
        public static WorldScreenBounds Unbounded { get; } = new(float.NegativeInfinity, float.PositiveInfinity, float.NegativeInfinity, float.PositiveInfinity);

        public static WorldScreenBounds Empty { get; } = new(float.PositiveInfinity, float.NegativeInfinity, float.PositiveInfinity, float.NegativeInfinity);

        public bool Overlaps(in WorldScreenBounds other)
        {
            return MinX <= other.MaxX && other.MinX <= MaxX && MinY <= other.MaxY && other.MinY <= MaxY;
        }

        public WorldScreenBounds Union(in WorldScreenBounds other)
        {
            return new WorldScreenBounds(
                MathF.Min(MinX, other.MinX),
                MathF.Max(MaxX, other.MaxX),
                MathF.Min(MinY, other.MinY),
                MathF.Max(MaxY, other.MaxY));
        }
    }

    /// <summary>Which LLDrawPoolAlpha water pool(s) draw an alpha group.</summary>
    public enum WorldWaterPool
    {
        /// <summary>Drawn before the water (and into the refraction copy).</summary>
        PreWater,
        /// <summary>Drawn after the water surface.</summary>
        PostWater,
        /// <summary>Straddles the plane: drawn in both pools, each clipped to its side.</summary>
        Both,
    }

    /// <summary>
    /// Sorting helpers for the transparent (alpha) pass, ported from the official alpha group/face
    /// ordering (LLSpatialPartition::calcDistance, LLDrawable::updateDistance, LLViewerPartGroup).
    /// </summary>
    public static class WorldTransparentSort
    {
        /// <summary>
        /// The official alpha face sort distance (<c>LLDrawable::updateDistance</c>,
        /// <c>lldrawable.cpp:905-919</c>): the view depth of the face centre moved a quarter of the face's
        /// full extent toward the camera along each axis, <c>dot(c - eye, at) - sum(0.5 * h_j * at_j^2)</c>
        /// with <paramref name="halfExtent"/> the half size of the face box. Larger is farther.
        /// </summary>
        public static float FaceSortDepth(Vector3 center, Vector3 halfExtent, Vector3 eye, Vector3 at)
        {
            var depth = Vector3.Dot(center - eye, at);
            var front = (halfExtent.X * at.X * at.X) + (halfExtent.Y * at.Y * at.Y) + (halfExtent.Z * at.Z * at.Z);
            return depth - (0.5f * front);
        }

        /// <summary>
        /// Projects a sphere given in view space (<paramref name="viewX"/> right, <paramref name="viewY"/>
        /// up, <paramref name="viewZ"/> forward) to conservative tangent-space bounds. The x/z range of a
        /// sphere only depends on its disk in the xz plane, so each axis is the pair of tangents from the
        /// eye to that disk; a sphere that reaches the camera plane is unbounded.
        /// </summary>
        public static WorldScreenBounds ProjectSphere(float viewX, float viewY, float viewZ, float radius)
        {
            if (TryProjectAxis(viewX, viewZ, radius, out var minX, out var maxX) == false
                || TryProjectAxis(viewY, viewZ, radius, out var minY, out var maxY) == false)
            {
                return WorldScreenBounds.Unbounded;
            }

            return new WorldScreenBounds(minX, maxX, minY, maxY);
        }

        private static bool TryProjectAxis(float lateral, float depth, float radius, out float minimum, out float maximum)
        {
            minimum = float.NegativeInfinity;
            maximum = float.PositiveInfinity;
            var distanceSquared = (lateral * lateral) + (depth * depth);
            var radiusSquared = radius * radius;
            if (depth <= 0f || distanceSquared <= radiusSquared * 1.0001f)
            {
                return false;
            }

            // tan(a +- b) with tan a = lateral / depth and tan b = r / sqrt(d^2 - r^2).
            var tanA = lateral / depth;
            var tanB = radius / MathF.Sqrt(distanceSquared - radiusSquared);
            var lowDenominator = 1f + (tanA * tanB);
            var highDenominator = 1f - (tanA * tanB);
            if (lowDenominator <= 1e-6f || highDenominator <= 1e-6f)
            {
                // A tangent reaches or passes 90 degrees: the disk is not entirely in front of the eye.
                return false;
            }

            minimum = (tanA - tanB) / lowDenominator;
            maximum = (tanA + tanB) / highDenominator;
            return true;
        }

        /// <summary>
        /// Projects a world-space sphere through the camera basis. <paramref name="right"/>,
        /// <paramref name="up"/> and <paramref name="forward"/> must be orthonormal; any rotation about
        /// the forward axis gives equally conservative overlap answers.
        /// </summary>
        public static WorldScreenBounds ProjectSphere(Vector3 center, float radius, Vector3 eye, Vector3 right, Vector3 up, Vector3 forward)
        {
            var relative = center - eye;
            return ProjectSphere(
                Vector3.Dot(relative, right),
                Vector3.Dot(relative, up),
                Vector3.Dot(relative, forward),
                radius);
        }

        /// <summary>
        /// The official water pool test (lldrawpoolalpha.cpp:584-603): a group whose bounds reach both
        /// sides of the plane is drawn in both pools; otherwise the far side of the plane (below it
        /// seen from above, above it seen from below) goes before the water.
        /// </summary>
        public static WorldWaterPool ClassifyWaterPool(float minimumHeight, float maximumHeight, float waterHeight, float eyeHeight)
        {
            var below = maximumHeight < waterHeight;
            var above = minimumHeight > waterHeight;
            if (below == false && above == false)
            {
                return WorldWaterPool.Both;
            }

            var underwaterEye = eyeHeight < waterHeight;
            return (underwaterEye ? above : below) ? WorldWaterPool.PreWater : WorldWaterPool.PostWater;
        }

        /// <summary>
        /// The waterClip sign for a pool: -1 keeps fragments below the plane, +1 above it
        /// (prepare_alpha_shader water_sign, flipped while the camera is under water).
        /// </summary>
        public static float WaterClipSign(bool preWater, float waterHeight, float eyeHeight)
        {
            var eyeAbove = eyeHeight >= waterHeight;
            return preWater == eyeAbove ? -1f : 1f;
        }

        /// <summary>Builds an orthonormal right/up pair for a normalized forward axis.</summary>
        public static void CreateBasis(Vector3 forward, out Vector3 right, out Vector3 up)
        {
            var reference = MathF.Abs(forward.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
            right = Vector3.Normalize(Vector3.Cross(forward, reference));
            up = Vector3.Cross(right, forward);
        }
    }

    /// <summary>
    /// Greedy draw-run builder for depth-sorted transparent items. Items are added far to near; an
    /// item joins the most recent run with the same state key unless a run drawn after that one
    /// overlaps it on screen (then drawing it early would put it under a farther item). Runs that
    /// share a key therefore merge whenever their order cannot be seen, which keeps the official
    /// per-face back-to-front result where it matters without one draw per face. Bounded: at most
    /// <see cref="MaximumLookback"/> runs are inspected per item, a run spans at most
    /// <see cref="MaximumDepthSpan"/> of depth (so its single sort key stays meaningful when it is
    /// interleaved with other transparent entries), and past <see cref="MaximumRuns"/> runs items join
    /// their key's latest run regardless of overlap and depth span.
    /// </summary>
    public sealed class WorldTransparentRunBuilder
    {
        private Run[] _runs = new Run[64];

        public int MaximumLookback { get; set; } = 24;

        public float MaximumDepthSpan { get; set; } = float.PositiveInfinity;

        public int MaximumRuns { get; set; } = 256;

        /// <summary>
        /// Depth slab inside which order between overlapping runs is ignored: an item may join an
        /// earlier run of its key across an overlapping run whose items are all within this distance
        /// of it (0 = strict order wherever items overlap on screen).
        /// </summary>
        public float OverlapTolerance { get; set; }

        public int RunCount { get; private set; }

        /// <summary>Items that joined an earlier run than the latest one (merges that skipped runs).</summary>
        public int PulledForward { get; private set; }

        /// <summary>Items added past <see cref="MaximumRuns"/> that joined a run without the overlap test.</summary>
        public int CappedJoins { get; private set; }

        public void Reset()
        {
            RunCount = 0;
            PulledForward = 0;
            CappedJoins = 0;
        }

        public ref readonly Run GetRun(int index)
        {
            return ref _runs[index];
        }

        /// <summary>Adds the next (nearer or equal) item and returns the run it is drawn in.</summary>
        public int Add(int key, in WorldScreenBounds bounds, float depth)
        {
            var count = RunCount;
            var capped = count >= MaximumRuns;
            var scanned = 0;
            for (var index = count - 1; index >= 0; index--)
            {
                ref var run = ref _runs[index];
                if (run.Key == key && (capped || run.FirstDepth - depth <= MaximumDepthSpan))
                {
                    run.Bounds = run.Bounds.Union(bounds);
                    run.Count++;
                    run.LastDepth = depth;
                    if (index != count - 1)
                    {
                        PulledForward++;
                    }

                    if (capped)
                    {
                        CappedJoins++;
                    }

                    return index;
                }

                if (capped == false)
                {
                    if ((run.Bounds.Overlaps(bounds) && run.FirstDepth - depth > OverlapTolerance)
                        || ++scanned >= MaximumLookback)
                    {
                        break;
                    }
                }
            }

            if (count == _runs.Length)
            {
                Array.Resize(ref _runs, count * 2);
            }

            _runs[count] = new Run
            {
                Key = key,
                Bounds = bounds,
                Count = 1,
                FirstDepth = depth,
                LastDepth = depth,
            };
            RunCount = count + 1;
            return count;
        }

        public struct Run
        {
            public int Key;
            public WorldScreenBounds Bounds;
            public int Count;
            /// <summary>Depth of the run's first (farthest) item: the run's sort key among other entries.</summary>
            public float FirstDepth;
            public float LastDepth;
        }
    }
}
