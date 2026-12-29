using System.Numerics;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Where the things one avatar wears were at its last pose, in the region and in the avatar.</summary>
    internal sealed class AvatarAttachmentFrame
    {
        private static long s_versions;
        private long _keysOf = -1;
        private (ulong World, ulong Local) _keys;

        public Dictionary<Guid, Matrix4x4> Transforms { get; private set; } = [];

        public Dictionary<Guid, Matrix4x4> LocalTransforms { get; private set; } = [];

        /// <summary>The worn objects (the records themselves) the children were composed from.</summary>
        public List<WorldSceneObject> Worn { get; } = [];

        /// <summary>The list of worn objects <see cref="Worn"/> was last compared with, or -1.</summary>
        public long ForestCapture { get; private set; } = -1;

        /// <summary>Different for every content of every frame.</summary>
        public long Version { get; private set; } = Interlocked.Increment(ref s_versions);

        /// <summary>Empties the frame for a new pose.</summary>
        public void Restart()
        {
            Transforms.Clear();
            LocalTransforms.Clear();
            Changed();
        }

        /// <summary>Takes the roots' transforms from the given dictionaries, which get the frame's former ones.</summary>
        public void ExchangeRoots(ref Dictionary<Guid, Matrix4x4> transforms, ref Dictionary<Guid, Matrix4x4> localTransforms)
        {
            (transforms, Transforms) = (Transforms, transforms);
            (localTransforms, LocalTransforms) = (LocalTransforms, localTransforms);
            Changed();
        }

        /// <summary>Places the linked children below the attachment roots that are already in the frame.</summary>
        public void ComposeChildren(List<WorldSceneObject> worn, IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId, long forestCapture)
        {
            WorldAttachmentTransforms.ResolveChildren(worn, objectsByLocalId, Transforms, LocalTransforms);
            Changed();
            if (IsComposedFrom(worn, forestCapture) == false)
            {
                Worn.Clear();
                Worn.AddRange(worn);
                ForestCapture = forestCapture;
            }
        }

        /// <summary>True when the frame was composed from these very records; at once for a list already compared with.</summary>
        public bool IsComposedFrom(List<WorldSceneObject> worn, long forestCapture)
        {
            if (ForestCapture == forestCapture)
            {
                return true;
            }

            if (Worn.Count != worn.Count)
            {
                return false;
            }

            for (var index = 0; index < worn.Count; index++)
            {
                if (ReferenceEquals(Worn[index], worn[index]) == false)
                {
                    return false;
                }
            }

            ForestCapture = forestCapture;
            return true;
        }

        /// <summary>The same for the same set of objects, whatever their order and transforms.</summary>
        public (ulong World, ulong Local) Keys
        {
            get
            {
                if (_keysOf != Version)
                {
                    _keys = (KeysOf(Transforms), KeysOf(LocalTransforms));
                    _keysOf = Version;
                }

                return _keys;
            }
        }

        private void Changed() => Version = Interlocked.Increment(ref s_versions);

        private static ulong KeysOf(Dictionary<Guid, Matrix4x4> transforms)
        {
            var sum = (ulong)transforms.Count;
            foreach (var id in transforms.Keys)
            {
                var halves = MemoryMarshal.Cast<Guid, ulong>(new ReadOnlySpan<Guid>(in id));
                var mixed = (halves[0] ^ System.Numerics.BitOperations.RotateLeft(halves[1], 29)) * 0x9E3779B97F4A7C15UL;
                sum += mixed ^ (mixed >> 32);
            }

            return sum;
        }
    }

    /// <summary>
    /// The transforms of what all avatars wear in one dictionary, kept from tick to tick: an avatar whose frame is the one
    /// already in it costs nothing. In a crowd two or three of sixty avatars get a new pose in a tick, and copying the others
    /// again was half of the animation thread's time. Two take turns, one being read while the other is brought up to date.
    /// </summary>
    internal sealed class AvatarTransformTable(bool local)
    {
        private readonly Dictionary<Guid, (long Version, ulong Keys)> _avatars = [];
        private int _count;

        public Dictionary<Guid, Matrix4x4> Transforms { get; } = [];

        /// <summary>Makes the table hold exactly these frames; returns how many of them had to be copied.</summary>
        public int Update(List<(Guid AvatarId, AvatarAttachmentFrame Frame)> frames, bool everything = false)
        {
            if (everything || CanPatch(frames) == false)
            {
                Transforms.Clear();
                _avatars.Clear();
            }

            var copied = 0;
            foreach (var (avatarId, frame) in frames)
            {
                ref var known = ref CollectionsMarshal.GetValueRefOrAddDefault(_avatars, avatarId, out _);
                if (known.Version == frame.Version)
                {
                    continue;
                }

                known = (frame.Version, KeysOf(frame));
                copied++;
                foreach (var pair in local ? frame.LocalTransforms : frame.Transforms)
                {
                    Transforms[pair.Key] = pair.Value;
                }
            }

            _count = Transforms.Count;
            return copied;
        }

        /// <summary>
        /// False when an object would have to leave the table: other avatars, or one that wears other things. Also when the
        /// scene, which holds the table while it is read, took something out of it.
        /// </summary>
        private bool CanPatch(List<(Guid AvatarId, AvatarAttachmentFrame Frame)> frames)
        {
            if (Transforms.Count != _count || frames.Count != _avatars.Count)
            {
                return false;
            }

            foreach (var (avatarId, frame) in frames)
            {
                if (_avatars.TryGetValue(avatarId, out var known) == false
                    || (known.Version != frame.Version && known.Keys != KeysOf(frame)))
                {
                    return false;
                }
            }

            return true;
        }

        private ulong KeysOf(AvatarAttachmentFrame frame) => local ? frame.Keys.Local : frame.Keys.World;
    }
}
