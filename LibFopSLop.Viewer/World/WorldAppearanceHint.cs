using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// One appearance-editor slider thumbnail (LLVisualParamHint, lltoolmorph.cpp:166-320): the self avatar posed with
    /// one visual param at <see cref="Weight"/>, seen from the param's hint camera around <see cref="TargetJoint"/>.
    /// The editor queues it, the animation tick fills in the overridden skeleton pose, and the renderer draws the self
    /// overlay with a palette built from that pose and reads the pixels back. The live avatar is never changed.
    /// </summary>
    public sealed class WorldAppearanceHintJob
    {
        public WorldAppearanceHintJob(int parameterId, float weight, string targetJoint, float cameraDistance, float cameraAngle, float cameraElevation)
        {
            ParameterId = parameterId;
            Weight = weight;
            TargetJoint = targetJoint;
            CameraDistance = cameraDistance;
            CameraAngle = cameraAngle;
            CameraElevation = cameraElevation;
        }

        public int ParameterId { get; }

        public float Weight { get; }

        /// <summary>The subpart's camera target joint (LLEditWearableDictionary mTargetJoint, mHead when unknown).</summary>
        public string TargetJoint { get; }

        public float CameraDistance { get; }

        /// <summary>Degrees around the avatar's up axis, the official +180 included.</summary>
        public float CameraAngle { get; }

        public float CameraElevation { get; }

        /// <summary>Completed by the renderer with the thumbnail, or with null when the self avatar cannot be drawn.</summary>
        public TaskCompletionSource<WorldAppearanceHintImage?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// For a param that morphs the classic body: the self body rebuilt off-thread with the override (bind pose, same
        /// LOD). The renderer swaps its positions and normals into the overlay's body range for the hint draw only.
        /// </summary>
        public WorldAvatarGeometry? MorphedBody { get; internal set; }

        /// <summary>
        /// For a param that a layer set reads: the recomposed region textures, each keyed by the texture id the self
        /// avatar currently draws for that region. The renderer binds them in place of those ids for the hint draw only.
        /// </summary>
        public IReadOnlyList<WorldAppearanceHintTexture>? Textures { get; internal set; }

        /// <summary>Set by the renderer: whether <see cref="MorphedBody"/> could be swapped in (diagnostics).</summary>
        public bool MorphApplied { get; internal set; }

        /// <summary>Set by the animation tick: the self avatar this pose belongs to.</summary>
        public Guid AvatarId { get; internal set; }

        /// <summary>Set by the animation tick: the avatar-local skeleton pose with the overridden weight.</summary>
        public SecondLifeSkeletonPose? Pose { get; internal set; }

        /// <summary>Set by the animation tick: the system body palette for <see cref="Pose"/>, when the body has one.</summary>
        public Matrix4x4[]? BodyPalette { get; internal set; }

        /// <summary>Set by the animation tick: avatar-local transforms of the worn rigid attachments and their children.</summary>
        public Dictionary<Guid, Matrix4x4>? AttachmentTransforms { get; internal set; }
    }

    /// <summary>A hint thumbnail: opaque RGBA rows, top row first.</summary>
    /// <summary>A recomposed region for one hint: RGBA8, top row first, drawn in place of <paramref name="TextureId"/>.</summary>
    public sealed record WorldAppearanceHintTexture(Guid TextureId, int Width, int Height, byte[] Rgba);

    public sealed record WorldAppearanceHintImage(int Width, int Height, byte[] Rgba);

    /// <summary>
    /// Hands hint jobs from the editor to the animation tick and then to the renderer, one at a time: a job waits in
    /// <see cref="Enqueue"/> order until the previous one has been drawn, so a section of sliders renders one hint per
    /// frame at most.
    /// </summary>
    public sealed class WorldAppearanceHintQueue
    {
        private readonly Queue<WorldAppearanceHintJob> _waiting = new();
        private readonly object _gate = new();
        private WorldAppearanceHintJob? _posed;

        /// <summary>Jobs waiting for a pose (diagnostics).</summary>
        public int WaitingCount
        {
            get
            {
                lock (_gate)
                {
                    return _waiting.Count;
                }
            }
        }

        /// <summary>True while a posed job waits for the renderer (diagnostics).</summary>
        public bool HasPosed => Volatile.Read(ref _posed) is not null;

        public void Enqueue(WorldAppearanceHintJob job)
        {
            ArgumentNullException.ThrowIfNull(job);
            lock (_gate)
            {
                _waiting.Enqueue(job);
            }
        }

        /// <summary>Animation tick: the next job to pose, unless one is already waiting for the renderer.</summary>
        public bool TryTakeForPose(out WorldAppearanceHintJob job)
        {
            lock (_gate)
            {
                while (_posed is null && _waiting.TryDequeue(out var next))
                {
                    if (next.Completion.Task.IsCompleted == false)
                    {
                        job = next;
                        return true;
                    }
                }
            }

            job = null!;
            return false;
        }

        /// <summary>Animation tick: the job is posed and ready to draw.</summary>
        public void PublishPosed(WorldAppearanceHintJob job)
        {
            ArgumentNullException.ThrowIfNull(job);
            lock (_gate)
            {
                _posed = job;
            }
        }

        /// <summary>Renderer: takes the posed job, if any.</summary>
        public WorldAppearanceHintJob? TakePosed()
        {
            if (Volatile.Read(ref _posed) is null)
            {
                return null;
            }

            lock (_gate)
            {
                var job = _posed;
                _posed = null;
                return job;
            }
        }

        /// <summary>Fails every queued job (logout, editor closed).</summary>
        public void Clear()
        {
            lock (_gate)
            {
                while (_waiting.TryDequeue(out var job))
                {
                    job.Completion.TrySetResult(null);
                }

                _posed?.Completion.TrySetResult(null);
                _posed = null;
            }
        }
    }
}
