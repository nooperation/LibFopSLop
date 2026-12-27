using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Appearance editor slider thumbnails (LLVisualParamHint). The official sets the param on the live avatar, renders an
    /// impostor and restores it within one frame; here the animation tick builds a second skeleton pose with the param
    /// overridden and the renderer draws the self overlay with it off screen, so the visible avatar never changes.
    /// </summary>
    public sealed partial class MainViewModel
    {
        /// <summary>
        /// A hint that has not drawn by then (no self avatar, minimized window) gives up. Generous: a section's hints are
        /// queued together and drawn one per 30 Hz animation tick.
        /// </summary>
        private static readonly TimeSpan AppearanceHintTimeout = TimeSpan.FromSeconds(10);

        /// <summary>Hint bodies and composites build one at a time so a section's hints do not fan out across the pool.</summary>
        private readonly SemaphoreSlim _appearanceHintBodyGate = new(1, 1);

        /// <summary>
        /// Hint composites are this size at most: the hint renders at 256² and shows at 96 px, and a full-size compose and
        /// upload per hint (512², up to three regions for a skin param) would cost several times as much.
        /// </summary>
        private const int AppearanceHintComposeDimension = 256;

        /// <summary>The official hint zeroes both blinks (lltoolmorph.cpp:183-184): Blink_Left 58, Blink_Right 59.</summary>
        private static readonly IReadOnlyDictionary<int, float> s_hintOpenEyes = new Dictionary<int, float> { [58] = 0f, [59] = 0f };

        /// <summary>The last texture hint's recomposed regions (diagnostics write them out).</summary>
        public IReadOnlyList<WorldAppearanceHintTexture>? LastAppearanceHintTextures { get; private set; }

        private int _appearanceHintsPosed;
        private int _appearanceHintTickVisits;

        /// <summary>Animation ticks that reached the self avatar's hint check (diagnostics).</summary>
        public int AppearanceHintTickVisits => Volatile.Read(ref _appearanceHintTickVisits);

        /// <summary>Hints the animation tick has posed this session (diagnostics).</summary>
        public int AppearanceHintsPosed => Volatile.Read(ref _appearanceHintsPosed);

        /// <inheritdoc />
        public async Task<Bitmap?> RenderParamHintAsync(int type, Guid itemId, string? editGroup, int parameterId, float weight, CancellationToken cancellationToken)
        {
            var image = await RenderParamHintImageAsync(type, itemId, editGroup, parameterId, weight, cancellationToken).ConfigureAwait(true);
            return image is null ? null : ToBitmap(image);
        }

        /// <summary>Queues one hint and waits for its pixels (diagnostics read them without a bitmap).</summary>
        public async Task<WorldAppearanceHintImage?> RenderParamHintImageAsync(
            int type,
            Guid itemId,
            string? editGroup,
            int parameterId,
            float weight,
            CancellationToken cancellationToken,
            string? jointOverride = null)
        {
            if (SecondLifeAvatarGeometryBuilder.Definition.ParametersById.TryGetValue(parameterId, out var parameter) == false
                || parameter.Editor is not { } editor)
            {
                return null;
            }

            // The subpart's target joint, mHead when the dictionary has none (llpaneleditwearable.cpp:1267-1271).
            // Diagnostics may aim the camera at another joint to see a change the param's own camera does not frame.
            var joint = jointOverride
                ?? (SecondLifeWearableEditing.CameraFor(type, editGroup)?.Joint is { Length: > 0 } name ? name : "mHead");
            var job = new WorldAppearanceHintJob(
                parameterId,
                Math.Clamp(weight, parameter.MinWeight, parameter.MaxWeight),
                joint,
                editor.CameraDistance,
                editor.CameraAngle,
                editor.CameraElevation);
            var definition = SecondLifeAvatarGeometryBuilder.Definition;
            if (definition.AffectsMorph(parameterId))
            {
                job.MorphedBody = await BuildHintBodyAsync(parameterId, job.Weight, cancellationToken).ConfigureAwait(true);
                if (cancellationToken.IsCancellationRequested)
                {
                    return null;
                }
            }

            if (SecondLifeWearableEditing.AffectsTextures(definition, parameterId))
            {
                job.Textures = await ComposeHintTexturesAsync(itemId, parameterId, job.Weight, cancellationToken).ConfigureAwait(true);
                if (cancellationToken.IsCancellationRequested)
                {
                    return null;
                }
            }

            RenderScene.AppearanceHints.Enqueue(job);
            using var registration = cancellationToken.Register(() => job.Completion.TrySetResult(null));
            var finished = await Task.WhenAny(job.Completion.Task, Task.Delay(AppearanceHintTimeout, CancellationToken.None)).ConfigureAwait(true);
            if (finished != job.Completion.Task)
            {
                job.Completion.TrySetResult(null);
            }

            return await job.Completion.Task.ConfigureAwait(true);
        }

        /// <summary>
        /// The self body rebuilt with one param overridden before the driver pass and the blinks open, from the same
        /// appearance, wearable weights and LOD options the live body uses. Null without a self body or on failure.
        /// </summary>
        private async Task<WorldAvatarGeometry?> BuildHintBodyAsync(int parameterId, float weight, CancellationToken cancellationToken)
        {
            byte[] parameters;
            SecondLifeAvatarGeometryOptions options;
            Dictionary<int, float> weights;
            lock (_avatarStateLock)
            {
                if (ResolveSelfAppearanceKey() is not { } selfKey
                    || _avatarAppearanceParameters.TryGetValue(selfKey, out var appearance) == false
                    || _avatarAppearanceOptions.TryGetValue(selfKey, out var appearanceOptions) == false
                    || _avatarAppearanceGeometry.ContainsKey(selfKey) == false)
                {
                    return null;
                }

                parameters = appearance;
                options = appearanceOptions;
                weights = _avatarWearableWeights.TryGetValue(selfKey, out var worn)
                    ? new Dictionary<int, float>(worn)
                    : new Dictionary<int, float>(1);
            }

            weights[parameterId] = weight;
            try
            {
                await _appearanceHintBodyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }

            try
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return null;
                }

                return await Task.Run(
                    () => SecondLifeAvatarGeometryBuilder.BuildDefault(parameters, options, animationSample: null, s_hintOpenEyes, weights),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
            {
                DiagnosticsHub.Record("appearance-hint", "A slider hint body could not be built.", new
                {
                    parameterId,
                    error = exception.GetType().Name,
                    exception.Message,
                });
                return null;
            }
            finally
            {
                _appearanceHintBodyGate.Release();
            }
        }

        /// <summary>
        /// The regions a texture param reads, recomposed with the param on the edited wearable, each keyed by the texture
        /// the self avatar draws for that region now (its local composite or server bake; Bakes-on-Mesh faces resolve to
        /// the same ids). Null without a self avatar or when nothing composed.
        /// </summary>
        private async Task<IReadOnlyList<WorldAppearanceHintTexture>?> ComposeHintTexturesAsync(
            Guid itemId,
            int parameterId,
            float weight,
            CancellationToken cancellationToken)
        {
            var edits = _appearanceEdits;
            try
            {
                await _appearanceHintBodyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }

            IReadOnlyList<SecondLifeComposedTexture>? composed;
            try
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return null;
                }

                if (_session.Client is { } client)
                {
                    await _selfWearables.EnsureWornTexturesAsync(client, cancellationToken).ConfigureAwait(false);
                }

                if (_selfWearables.HasWornTextures == false)
                {
                    return null;
                }

                composed = await Task.Run(
                    () => _selfWearables.ComposeHint(edits, itemId, parameterId, weight, AppearanceHintComposeDimension),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception exception) when (exception is LibFopSLop.Protocol.Http.GridException or IOException or InvalidDataException or ArgumentException or InvalidOperationException)
            {
                DiagnosticsHub.Record("appearance-hint", "A slider hint texture could not be composed.", new
                {
                    parameterId,
                    error = exception.GetType().Name,
                    exception.Message,
                });
                return null;
            }
            finally
            {
                _appearanceHintBodyGate.Release();
            }

            if (composed is not { Count: > 0 })
            {
                return null;
            }

            lock (_avatarStateLock)
            {
                if (ResolveSelfAppearanceKey() is not { } selfKey
                    || RenderScene.TryGetObject(selfKey, out var self) == false
                    || self is null)
                {
                    return null;
                }

                var textures = new List<WorldAppearanceHintTexture>(composed.Count);
                foreach (var region in composed)
                {
                    if (_selfCompositionTextureFaces.TryGetValue(region.BodyRegion, out var face)
                        && face < self.FaceMaterials.Count
                        && self.FaceMaterials[face].TextureId is var drawn
                        && drawn != Guid.Empty)
                    {
                        textures.Add(new WorldAppearanceHintTexture(drawn, region.Width, region.Height, region.Rgba));
                    }
                }

                LastAppearanceHintTextures = textures;
                return textures.Count == 0 ? null : textures;
            }
        }

        private static Bitmap ToBitmap(WorldAppearanceHintImage image)
        {
            var bitmap = new WriteableBitmap(new PixelSize(image.Width, image.Height), new global::Avalonia.Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
            using var buffer = bitmap.Lock();
            var rowBytes = image.Width * 4;
            for (var row = 0; row < image.Height; row++)
            {
                System.Runtime.InteropServices.Marshal.Copy(image.Rgba, row * rowBytes, buffer.Address + row * buffer.RowBytes, rowBytes);
            }

            return bitmap;
        }

        /// <summary>
        /// Animation tick: poses one hint for the self avatar from this tick's animation sample with the param overridden
        /// before the driver pass, like setVisualParamWeight on the wearable and the avatar (lltoolmorph.cpp:180-181), and
        /// collects the worn attachments' transforms on that skeleton.
        /// </summary>
        private void PoseAppearanceHint(
            WorldAppearanceHintJob job,
            WorldSceneObject avatar,
            byte[] parameters,
            SecondLifeAnimationSample? blended,
            IReadOnlyDictionary<int, float>? wearableWeights,
            SecondLifeJointOverrides jointOverrides,
            IReadOnlyList<WorldSceneObject> objects,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            IReadOnlyList<WorldSceneObject> worn)
        {
            try
            {
                var weights = wearableWeights is null
                    ? new Dictionary<int, float>(1)
                    : new Dictionary<int, float>(wearableWeights);
                weights[job.ParameterId] = job.Weight;
                var pose = SecondLifeAvatarGeometryBuilder.BuildPoseDefault(
                    parameters,
                    blended,
                    weightOverrides: null,
                    baseWeightOverrides: weights,
                    jointOverrides: jointOverrides);
                var body = _avatarAppearanceGeometry.TryGetValue(avatar.Id, out var geometry) && geometry.Palette is { } recipe
                    ? SecondLifeAvatarGeometryBuilder.EvaluatePalette(recipe, pose)
                    : null;
                var transforms = new Dictionary<Guid, Matrix4x4>();
                var localTransforms = new Dictionary<Guid, Matrix4x4>();
                CollectAttachmentTransforms(objectsByLocalId, avatar, pose, jointOverrides, transforms, localTransforms, worn);
                ResolveAttachmentChildren(objects, objectsByLocalId, transforms, localTransforms);
                job.AvatarId = avatar.Id;
                job.Pose = pose;
                job.BodyPalette = body;
                job.AttachmentTransforms = localTransforms;
                Interlocked.Increment(ref _appearanceHintsPosed);
                RenderScene.AppearanceHints.PublishPosed(job);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or IndexOutOfRangeException or KeyNotFoundException)
            {
                job.Completion.TrySetResult(null);
                DiagnosticsHub.Record("appearance-hint", "A slider hint could not be posed.", new
                {
                    job.ParameterId,
                    error = exception.GetType().Name,
                    exception.Message,
                });
                Debug.WriteLine($"Appearance hint {job.ParameterId}: {exception.Message}");
            }
        }
    }
}
