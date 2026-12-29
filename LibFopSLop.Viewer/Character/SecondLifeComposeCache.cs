using System.Collections.Concurrent;
using System.Numerics;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// Per-region state that lets repeated previews of the same edit skip the unchanged layers (appearance editing).
    /// Every compositing step is a per-pixel affine map of (rgb, alpha): an "over" blend is S*a + x*(1-a), a replace is
    /// S + x*0, an alpha mask multiplies alpha. A region keeps the pixels from just below the edited layers and the
    /// layers above them collapsed into one map (an offset and a factor per pixel), so a slider step renders only the
    /// edited layers plus one pass over the collapsed map. Op inputs (colours, effective weights, texture references)
    /// are compared exactly before reuse. One instance per editing session.
    /// </summary>
    public sealed class SecondLifeComposeCache
    {
        internal readonly ConcurrentDictionary<string, SecondLifeComposeRegionCache> Regions = new(StringComparer.Ordinal);

        private long _hits;
        private long _seeds;
        private long _full;

        /// <summary>Region composes served from a snapshot and collapsed tail.</summary>
        public long Hits => Interlocked.Read(ref _hits);

        /// <summary>Region composes that built a snapshot and tail for a newly edited range.</summary>
        public long Seeds => Interlocked.Read(ref _seeds);

        /// <summary>Region composes that rendered every layer (first pass, or nothing changed).</summary>
        public long FullComposes => Interlocked.Read(ref _full);

        /// <summary>Drops every region's buffers (the editor closed).</summary>
        public void Clear() => Regions.Clear();

        internal void CountHit() => Interlocked.Increment(ref _hits);

        internal void CountSeed() => Interlocked.Increment(ref _seeds);

        internal void CountFull() => Interlocked.Increment(ref _full);
    }

    internal sealed class SecondLifeComposeRegionCache
    {
        public int Width;
        public int Height;

        /// <summary>The op inputs of the last compose; the ops that differ from them bound the next edited range.</summary>
        public SecondLifeComposeOpSignature[]? Last;

        /// <summary>The op inputs when the snapshot and tail were built.</summary>
        public SecondLifeComposeOpSignature[]? SeededInputs;

        /// <summary>Pixels before op <see cref="SnapshotStart"/>; -1 when nothing is seeded.</summary>
        public int SnapshotStart = -1;
        public float[]? Snapshot;

        /// <summary>Ops from <see cref="TailStart"/> up collapsed to x' = value + factor * x (4 values, 2 factors per pixel).</summary>
        public int TailStart;
        public float[]? TailValues;
        public float[]? TailFactors;

        public void Reset(int width, int height)
        {
            Width = width;
            Height = height;
            Last = null;
            SeededInputs = null;
            SnapshotStart = -1;
            Snapshot = null;
            TailValues = null;
            TailFactors = null;
        }

        /// <summary>Whether the ops below the snapshot and from the tail start up still have their seeded inputs.</summary>
        public bool CanReuse(SecondLifeComposeOpSignature[] current)
        {
            if (SnapshotStart < 0 || Snapshot is null || SeededInputs is not { } seeded || seeded.Length != current.Length)
            {
                return false;
            }

            for (var op = 0; op < SnapshotStart; op++)
            {
                if (seeded[op].Equals(current[op]) == false)
                {
                    return false;
                }
            }

            for (var op = TailStart; op < current.Length; op++)
            {
                if (seeded[op].Equals(current[op]) == false)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>The exact inputs of one compositing op: floats (colours, effective weights) and references (textures).</summary>
    internal sealed class SecondLifeComposeOpSignature : IEquatable<SecondLifeComposeOpSignature>
    {
        private readonly List<float> _values = new(8);
        private readonly List<object?> _references = new(2);

        public void Add(float value) => _values.Add(value);

        public void Add(Vector4 value)
        {
            _values.Add(value.X);
            _values.Add(value.Y);
            _values.Add(value.Z);
            _values.Add(value.W);
        }

        public void AddReference(object? value) => _references.Add(value);

        public bool Equals(SecondLifeComposeOpSignature? other)
        {
            if (other is null || other._values.Count != _values.Count || other._references.Count != _references.Count)
            {
                return false;
            }

            for (var index = 0; index < _values.Count; index++)
            {
                // Bitwise, so equal means the op reproduces the same pixels; a -0/+0 difference only costs a reseed.
                if (BitConverter.SingleToInt32Bits(_values[index]) != BitConverter.SingleToInt32Bits(other._values[index]))
                {
                    return false;
                }
            }

            for (var index = 0; index < _references.Count; index++)
            {
                if (ReferenceEquals(_references[index], other._references[index]) == false)
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object? obj) => Equals(obj as SecondLifeComposeOpSignature);

        public override int GetHashCode() => HashCode.Combine(_values.Count, _references.Count);
    }
}
