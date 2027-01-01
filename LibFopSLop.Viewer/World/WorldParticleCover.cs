using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>How the picture is seen, to tell how much of it a particle covers. All in render space.</summary>
    public readonly record struct WorldParticleView(Vector3 Position, Vector3 Right, Vector3 Up, Vector3 Forward, float TangentX, float TangentY)
    {
        private const float Nearest = 0.1f;

        public static WorldParticleView Create(Vector3 position, Vector3 forward, float verticalFieldOfView, float aspectRatio)
        {
            WorldTransparentSort.CreateBasis(forward, out var right, out var up);
            var tangent = MathF.Tan(verticalFieldOfView * 0.5f);
            return new WorldParticleView(position, right, up, forward, tangent * aspectRatio, tangent);
        }

        /// <summary>The share of the picture under a particle that faces the camera: 1 when it hides all of it.</summary>
        public float CoveredShare(Vector3 centre, Vector2 size)
        {
            var offset = centre - Position;
            var depth = MathF.Max(Nearest, Vector3.Dot(offset, Forward));
            return Overlap(Vector3.Dot(offset, Right), size.X, depth * TangentX) * Overlap(Vector3.Dot(offset, Up), size.Y, depth * TangentY);
        }

        private static float Overlap(float centre, float size, float halfPicture)
        {
            var low = MathF.Max(centre - (size * 0.5f), -halfPicture);
            var high = MathF.Min(centre + (size * 0.5f), halfPicture);
            return halfPicture > 0f ? MathF.Max(0f, high - low) / (2f * halfPicture) : 0f;
        }
    }

    /// <summary>
    /// Keeps particles that lie on top of each other from costing more than the rest of the world. Each large one is drawn over all behind
    /// it: on a phone the 180 puffs around each of three loading avatars took two thirds of the graphics chip's work. Where the particles of
    /// the view cover it more often than <see cref="Limit"/> times, the sources that cover most draw fewer, each as solid as those it stands for.
    /// </summary>
    internal sealed class WorldParticleCover
    {
        private const byte BlendOne = 0;
        private const byte BlendSourceAlpha = 7;
        private const byte BlendOneMinusSourceAlpha = 9;
        private const float GoldenRatio = 0.618034f;
        // A source of a few large particles keeps them all
        private const float FewestKept = 6f;
        // Particles fade out of the picture over this part of those kept, as the share changes with the view
        private const float FadingPart = 0.2f;
        private const float AdaptionPerPicture = 0.25f;

        private readonly List<Source> _sources = [];
        private readonly List<float> _wanted = [];
        private WorldParticleView _view;
        private int _picture;

        /// <summary>How many times over the picture may be covered; infinite for no limit.</summary>
        public float Limit { get; set; } = float.PositiveInfinity;

        /// <summary>How many times over all particles would have covered the last picture.</summary>
        public float Wanted { get; private set; }

        /// <summary>How many times over they did.</summary>
        public float Drawn { get; private set; }

        /// <summary>What is known about one source of particles. Each of its particles points to it.</summary>
        internal sealed class Source
        {
            private float _lastRank;

            public int Picture { get; set; }

            public float Covered { get; set; }

            public int Count { get; set; }

            /// <summary>The share of its particles that is drawn.</summary>
            public float Kept { get; set; } = 1f;

            public bool IsMeasured { get; set; }

            /// <summary>A place between 0 and 1 for each new particle, such that any share of them is spread evenly over the source.</summary>
            public float NextRank()
            {
                _lastRank += GoldenRatio;
                _lastRank -= MathF.Floor(_lastRank);
                return _lastRank;
            }
        }

        /// <summary>Begins a picture. What each source may draw in it follows from what it covered in the last one.</summary>
        public void Begin(WorldParticleView view)
        {
            _view = view;
            _picture++;
            _wanted.Clear();
            var wanted = 0f;
            foreach (var source in _sources)
            {
                wanted += source.Covered;
                _wanted.Add(source.Covered);
            }

            Wanted = wanted;
            Drawn = 0f;
            var share = float.IsFinite(Limit) ? WorldParticleSimulator.FindFairShare(_wanted, Limit) : float.PositiveInfinity;
            foreach (var source in _sources)
            {
                var kept = source.Covered > share ? MathF.Min(1f, MathF.Max(share / source.Covered, FewestKept / source.Count)) : 1f;
                source.Kept = source.IsMeasured ? source.Kept + ((kept - source.Kept) * AdaptionPerPicture) : kept;
                source.IsMeasured = true;
                if (source.Kept > 0.99f)
                {
                    source.Kept = 1f;
                }
            }

            _sources.Clear();
        }

        /// <summary>Counts a particle. False when it is left out; else its colour and glow stand for those that are.</summary>
        public bool Add(Source source, float rank, byte blendSource, byte blendDestination, Vector3 position, Vector2 size, ref Vector4 color, ref float glow)
        {
            if (source.Picture != _picture)
            {
                source.Picture = _picture;
                source.Covered = 0f;
                source.Count = 0;
                _sources.Add(source);
            }

            var covered = _view.CoveredShare(position, size);
            source.Count++;
            var isAdded = blendSource == BlendSourceAlpha && blendDestination == BlendOne;
            if (isAdded == false && (blendSource != BlendSourceAlpha || blendDestination != BlendOneMinusSourceAlpha))
            {
                // No telling what fewer of them would look like
                Drawn += covered;
                return true;
            }

            source.Covered += covered;
            var kept = source.Kept;
            if (kept >= 1f)
            {
                Drawn += covered;
                return true;
            }

            if (rank >= kept)
            {
                return false;
            }

            Drawn += covered;
            var presence = MathF.Min(1f, (kept - rank) / (kept * FadingPart));
            var standsFor = 1f / kept;
            var alpha = Math.Clamp(color.W, 0f, 1f);
            color.W = presence * (isAdded ? MathF.Min(1f, alpha * standsFor) : 1f - MathF.Pow(1f - alpha, standsFor));
            glow = presence * MathF.Min(1f, glow * standsFor);
            return true;
        }
    }
}
