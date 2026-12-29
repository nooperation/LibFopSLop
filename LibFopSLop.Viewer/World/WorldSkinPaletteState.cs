using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The CPU copy of one skinned overlay's palette texture. Slots are refreshed whenever a new animation tick arrives;
    /// avatar roots are refreshed every rendered frame. Remote roots are dead-reckoned from their last simulator update and
    /// damped like the local avatar (LLViewerObject::interpolateLinearMotion and LLDrawable::updateXform), and every root's
    /// rotation eases toward its target with the same 0.06 s damping instead of snapping on each terse update.
    /// </summary>
    public sealed class WorldSkinPaletteState
    {
        private const float RotationHalfLifeSeconds = 0.06f;

        private readonly Dictionary<Guid, RootPresenter> _presenters = [];
        private float[] _data = [];
        private Vector3[] _rootPositions = [];
        private long _frameVersion = -1;

        public WorldSkinLayout? Layout { get; private set; }

        public float[] Data => _data;

        /// <summary>True when slot matrices changed since the last full upload.</summary>
        public bool SlotsDirty { get; private set; }

        /// <summary>
        /// Bumped whenever <see cref="Data"/> may have changed (attach or frame advance). CPU consumers such as the
        /// pick-path skin resolve cache their output by it, so several picks in one rendered frame skin once.
        /// </summary>
        public long Version { get; private set; }

        /// <summary>Starts presenting a newly uploaded overlay; presenters of avatars that are still present carry over.</summary>
        public void Attach(WorldSkinLayout? layout)
        {
            Version++;
            Layout = layout;
            _frameVersion = -1;
            SlotsDirty = true;
            if (layout is null)
            {
                _data = [];
                _rootPositions = [];
                _presenters.Clear();
                return;
            }

            var floatCount = WorldSkinPalette.FloatCountFor(layout.MatrixCount);
            if (_data.Length < floatCount)
            {
                _data = new float[floatCount];
            }

            WorldSkinPalette.WriteFallbackPalette(_data, layout);
            if (_rootPositions.Length != layout.RootFallbacks.Count)
            {
                _rootPositions = new Vector3[layout.RootFallbacks.Count];
            }

            for (var index = 0; index < layout.RootFallbacks.Count; index++)
            {
                _rootPositions[index] = SecondLifeCoordinates.ToRenderPosition(layout.RootFallbacks[index].Position);
            }

            if (_presenters.Count > 0)
            {
                _stalePresenters.Clear();
                foreach (var id in _presenters.Keys)
                {
                    if (ContainsRoot(layout.Roots, id) == false)
                    {
                        _stalePresenters.Add(id);
                    }
                }

                for (var index = 0; index < _stalePresenters.Count; index++)
                {
                    _presenters.Remove(_stalePresenters[index]);
                }
            }
        }

        private readonly List<Guid> _stalePresenters = [];

        private static bool ContainsRoot(IReadOnlyList<Guid> roots, Guid id)
        {
            for (var index = 0; index < roots.Count; index++)
            {
                if (roots[index] == id)
                {
                    return true;
                }
            }

            return false;
        }

        public void MarkUploaded()
        {
            SlotsDirty = false;
        }

        /// <summary>
        /// Fills this palette as an off-screen variant of <paramref name="source"/>: the same layout and presented roots,
        /// with slot matrices from <paramref name="frame"/> (appearance hints draw the self overlay with an overridden
        /// skeleton). The next upload sends every row.
        /// </summary>
        public void PresentVariant(WorldSkinPaletteState source, WorldAvatarSkinFrame frame)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(frame);
            if (source.Layout is not { } layout)
            {
                return;
            }

            if (ReferenceEquals(Layout, layout) == false)
            {
                Attach(layout);
            }

            Version++;
            var rootFloats = layout.Roots.Count * WorldSkinPalette.FloatsPerMatrix;
            source._data.AsSpan(0, Math.Min(rootFloats, Math.Min(source._data.Length, _data.Length))).CopyTo(_data);
            WorldSkinPalette.WriteSlots(_data, layout, frame);
            SlotsDirty = true;
        }

        /// <summary>The root's presented position in render space, used for culling and sorting skinned batches.</summary>
        public Vector3 GetRootRenderPosition(int rootIndex)
        {
            return rootIndex >= 0 && rootIndex < _rootPositions.Length ? _rootPositions[rootIndex] : Vector3.Zero;
        }

        /// <summary>The root matrix currently in the palette (Second Life region space).</summary>
        public Matrix4x4 GetRootMatrix(int rootIndex)
        {
            return WorldSkinPalette.Read(_data, rootIndex);
        }

        /// <summary>
        /// The presented root matrix for one avatar, in Second Life region space. The dynamic prim mesh
        /// uses it to place worn flexible/glTF-animated attachments with the same dead-reckoned and
        /// damped root the skinned body uses, instead of the last raw simulator transform.
        /// </summary>
        public bool TryGetRootMatrix(Guid avatarId, out Matrix4x4 matrix)
        {
            if (avatarId != Guid.Empty && Layout is { } layout)
            {
                for (var index = 0; index < layout.Roots.Count; index++)
                {
                    if (layout.Roots[index] == avatarId)
                    {
                        matrix = WorldSkinPalette.Read(_data, index);
                        return true;
                    }
                }
            }

            matrix = Matrix4x4.Identity;
            return false;
        }

        /// <summary>
        /// Advances one rendered frame. <paramref name="selfPose"/> is the local avatar's presented pose, which already
        /// includes its own prediction; the other roots are predicted here.
        /// </summary>
        public void Advance(WorldAvatarSkinFrame frame, Guid selfId, WorldRigidPose? selfPose, long timestamp, double frameSeconds)
        {
            ArgumentNullException.ThrowIfNull(frame);
            if (Layout is not { } layout)
            {
                return;
            }

            Version++;
            if (frame.Version != _frameVersion)
            {
                _frameVersion = frame.Version;
                WorldSkinPalette.WriteSlots(_data, layout, frame);
                SlotsDirty = true;
            }

            var interpolant = Math.Clamp(1f - MathF.Pow(2f, -(float)Math.Max(0, frameSeconds) / RotationHalfLifeSeconds), 0f, 1f);
            for (var index = 0; index < layout.Roots.Count; index++)
            {
                var id = layout.Roots[index];
                if (id == Guid.Empty)
                {
                    continue;
                }

                var root = frame.Roots.TryGetValue(id, out var current) == true ? current : layout.RootFallbacks[index];
                if (_presenters.TryGetValue(id, out var presenter) == false)
                {
                    presenter = new RootPresenter();
                    _presenters[id] = presenter;
                }

                Vector3 position;
                Quaternion targetRotation;
                if (id == selfId && selfPose is { } pose)
                {
                    position = pose.Position;
                    targetRotation = pose.Rotation;
                    presenter.Motion.Reset();
                }
                else if (root.Parented == true || root.MotionTimestamp == 0)
                {
                    position = root.Position;
                    targetRotation = root.Rotation;
                    presenter.Motion.Reset();
                }
                else
                {
                    var since = Math.Max(0, (timestamp - root.MotionTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency);
                    var sample = new WorldMotionSample(0, root.Position, root.Velocity, root.Acceleration, 1f, since, since, root.MotionTimestamp);
                    position = presenter.Motion.Advance(sample, frameSeconds, 0f);
                    targetRotation = root.Rotation;
                }

                targetRotation = Quaternion.Normalize(targetRotation);
                if (presenter.HasRotation == false || root.Parented == true)
                {
                    presenter.Rotation = targetRotation;
                    presenter.HasRotation = true;
                }
                else
                {
                    presenter.Rotation = Quaternion.Normalize(Quaternion.Slerp(presenter.Rotation, targetRotation, interpolant));
                }

                WorldSkinPalette.Write(_data, index, WorldAvatarRoot.CreateMatrix(position, presenter.Rotation, root.Scale));
                _rootPositions[index] = SecondLifeCoordinates.ToRenderPosition(position);
            }
        }

        private sealed class RootPresenter
        {
            public WorldSelfAvatarMotion Motion { get; } = new();

            public Quaternion Rotation { get; set; } = Quaternion.Identity;

            public bool HasRotation { get; set; }
        }
    }
}
