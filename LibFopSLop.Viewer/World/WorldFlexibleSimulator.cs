using System.Collections.Concurrent;
using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Path-param shape inputs for a flexible chain: taper scales and twist angles in radians.</summary>
    internal readonly record struct WorldFlexibleShape(Vector2 BeginScale, Vector2 EndScale, float BeginTwist, float EndTwist);

    /// <summary>One rendered path point in prim-local meters (unscaled), as LLVolumeImplFlexible writes LLDynamicPath.</summary>
    internal readonly record struct WorldFlexiblePathPoint(Vector3 Position, Quaternion Rotation, Vector2 Scale, float TextureT);

    /// <summary>Per-build inputs for simulating flexible prims: the shared simulator, camera, wind and clock.</summary>
    internal sealed record WorldFlexibleFrame(WorldFlexibleSimulator Simulator, Vector3 CameraPosition, WorldWindField Wind, float TimeSeconds);

    /// <summary>
    /// Stateful flexible-prim section simulation (LLVolumeImplFlexible). Each object keeps a chain of up to eight
    /// sections anchored at the base of the prim that responds to gravity, wind, user force, tension and air
    /// friction; the chain is then cubic-interpolated to the camera-dependent render resolution.
    /// </summary>
    public sealed class WorldFlexibleSimulator
    {
        internal const int MaximumPathPoints = (1 << MaximumSections) + 1;

        private const int MaximumSections = 3;
        private const float MaximumInternalTension = 0.99f;
        private const float MaximumFrameSeconds = 0.2f;
        private const float SubstepSeconds = 1f / 30f;
        private const float StaleSeconds = 5f;

        // LLVolumeImplFlexible::doIdleUpdate scheduling (llflexibleobject.cpp:46-47, 345-415): 60 virtual flexi frames
        // a second, RenderFlexTimeFactor 1, and no updates at or under 256 px of pixel area.
        private const float SecondsPerFlexiFrame = 1f / 60f;
        private const float UpdateFactor = 1f;
        private const float MinimumUpdatePixelArea = 256f;
        internal const int MaximumUpdatePeriod = 32;

        private static readonly WorldWindField s_calm = WorldWindField.Uniform(0f, 0f);

        private float _pixelsPerRadian;
        private float _screenPixelArea;
        private long _scheduledUpdates;
        private long _skippedUpdates;
        private long _frozenUpdates;

        private readonly ConcurrentDictionary<Guid, FlexibleState> _states = new();
        private readonly Lock _pruneGate = new();
        private float _lastPruneTime;

        public int Count => _states.Count;

        /// <summary>No wind: flexible objects hang still, but still follow what they are attached to.</summary>
        public bool IsCalm { get; set; }

        /// <summary>Updates that stepped the simulation since the last <see cref="ResetCounters"/>.</summary>
        public long ScheduledUpdates => Interlocked.Read(ref _scheduledUpdates);

        /// <summary>Requests that reused the last path because the object's update period had not elapsed.</summary>
        public long SkippedUpdates => Interlocked.Read(ref _skippedUpdates);

        /// <summary>Requests that reused the last path because the object covers 256 px or less.</summary>
        public long FrozenUpdates => Interlocked.Read(ref _frozenUpdates);

        public void ResetCounters()
        {
            Interlocked.Exchange(ref _scheduledUpdates, 0);
            Interlocked.Exchange(ref _skippedUpdates, 0);
            Interlocked.Exchange(ref _frozenUpdates, 0);
        }

        /// <summary>
        /// The main view's pixels per radian (LLDrawable::sCurPixelAngle) and window pixel area
        /// (LLViewerCamera::getScreenPixelArea), published by the viewport each frame. While either is 0 every
        /// request steps the simulation (tests and headless builds).
        /// </summary>
        public void SetViewport(float pixelsPerRadian, float screenPixelArea)
        {
            Volatile.Write(ref _pixelsPerRadian, pixelsPerRadian);
            Volatile.Write(ref _screenPixelArea, screenPixelArea);
        }

        /// <summary>LLFace::calcPixelArea for the object's box: the circle around its half size, from its near side.</summary>
        internal static float PixelArea(Vector3 scale, float cameraDistance, float pixelsPerRadian)
        {
            var halfSize = (scale * 0.5f).Length();
            var distance = MathF.Max(cameraDistance - halfSize, 0.001f);
            var radius = MathF.Atan(halfSize / distance) * pixelsPerRadian;
            return radius * radius * 3.14159f;
        }

        /// <summary>doIdleUpdate's update period in virtual flexi frames (1..32).</summary>
        internal static int UpdatePeriod(float screenPixelArea, float pixelArea)
        {
            var ratio = screenPixelArea * 0.01f / (pixelArea * (UpdateFactor + 1f));
            return ratio >= 31f ? MaximumUpdatePeriod : ratio > 0f ? (int)ratio + 1 : 1;
        }

        /// <summary>
        /// doIdleUpdate's decision for one object at a virtual frame: due on its staggered frame, when it missed one,
        /// or after a clock reset; <paramref name="lastFrame"/> is moved back by the stagger delay like mLastFrameNum.
        /// </summary>
        internal static bool IsUpdateDue(long virtualFrame, uint staggerId, int period, ref long lastFrame)
        {
            var delay = (virtualFrame + staggerId) % period;
            if ((delay == 0 && lastFrame < virtualFrame)
                || lastFrame + period < virtualFrame
                || lastFrame > virtualFrame)
            {
                lastFrame = virtualFrame - delay;
                return true;
            }

            return false;
        }

        public void Clear()
        {
            _states.Clear();
        }

        /// <summary>
        /// Whether <see cref="Simulate"/> would step this object now, without changing any state: the cheap test a
        /// caller holding the previous geometry makes before building the path. True when the object is unknown, its
        /// scale changed or no viewport is published (Simulate then always steps).
        /// </summary>
        internal bool IsStepDue(Guid objectId, Vector3 scale, float cameraDistance, float timeSeconds, uint staggerId)
        {
            if (_states.TryGetValue(objectId, out var state) == false)
            {
                return true;
            }

            var pixelsPerRadian = Volatile.Read(ref _pixelsPerRadian);
            var screenPixelArea = Volatile.Read(ref _screenPixelArea);
            lock (state)
            {
                if (state.PathCount == 0 || state.Scale != scale || pixelsPerRadian <= 0f || screenPixelArea <= 0f)
                {
                    return true;
                }

                var area = PixelArea(scale, cameraDistance, pixelsPerRadian);
                if (area <= MinimumUpdatePixelArea)
                {
                    return false;
                }

                var lastFrame = state.LastFlexiFrame;
                return IsUpdateDue((long)(timeSeconds / SecondsPerFlexiFrame), staggerId, UpdatePeriod(screenPixelArea, area), ref lastFrame);
            }
        }

        internal int Simulate(
            Guid objectId,
            WorldFlexibleParameters attributes,
            WorldFlexibleShape shape,
            Vector3 framePosition,
            Quaternion frameRotation,
            Vector3 scale,
            float cameraDistance,
            WorldWindField wind,
            float timeSeconds,
            Span<WorldFlexiblePathPoint> destination,
            uint staggerId = 0)
            => Simulate(objectId, attributes, shape, framePosition, frameRotation, scale, cameraDistance, wind, timeSeconds, destination, staggerId, out _);

        /// <summary>
        /// Steps the object's simulation when its doIdleUpdate period is due and writes its path. <paramref name="stepped"/>
        /// is false when the cached path was reused (not due, or under 256 px), so a caller holding geometry built from
        /// the previous path can skip re-tessellation.
        /// </summary>
        internal int Simulate(
            Guid objectId,
            WorldFlexibleParameters attributes,
            WorldFlexibleShape shape,
            Vector3 framePosition,
            Quaternion frameRotation,
            Vector3 scale,
            float cameraDistance,
            WorldWindField wind,
            float timeSeconds,
            Span<WorldFlexiblePathPoint> destination,
            uint staggerId,
            out bool stepped)
        {
            stepped = false;
            ArgumentNullException.ThrowIfNull(attributes);
            ArgumentNullException.ThrowIfNull(wind);
            wind = IsCalm ? s_calm : wind;
            PruneStale(timeSeconds);
            var state = _states.GetOrAdd(objectId, _ => new FlexibleState(timeSeconds));
            lock (state)
            {
                state.LastUsedTime = timeSeconds;
                var pixelsPerRadian = Volatile.Read(ref _pixelsPerRadian);
                var screenPixelArea = Volatile.Read(ref _screenPixelArea);
                if (state.PathCount > 0
                    && state.Shape == shape
                    && state.Scale == scale
                    && pixelsPerRadian > 0f
                    && screenPixelArea > 0f)
                {
                    // A skipped object keeps its last frame-local shape and so follows its frame rigidly, like an
                    // official drawable that was not marked for rebuild.
                    var area = PixelArea(scale, cameraDistance, pixelsPerRadian);
                    var lastFrame = state.LastFlexiFrame;
                    if (area <= MinimumUpdatePixelArea)
                    {
                        Interlocked.Increment(ref _frozenUpdates);
                        return CopyCachedPath(state, destination);
                    }

                    var virtualFrame = (long)(timeSeconds / SecondsPerFlexiFrame);
                    if (IsUpdateDue(virtualFrame, staggerId, UpdatePeriod(screenPixelArea, area), ref lastFrame) == false)
                    {
                        Interlocked.Increment(ref _skippedUpdates);
                        return CopyCachedPath(state, destination);
                    }

                    state.LastFlexiFrame = lastFrame;
                }
                else
                {
                    state.LastFlexiFrame = (long)(timeSeconds / SecondsPerFlexiFrame);
                }

                Interlocked.Increment(ref _scheduledUpdates);
                stepped = true;
                frameRotation = Quaternion.Normalize(frameRotation);
                UpdateRenderResolution(state, attributes, shape, framePosition, frameRotation, scale, cameraDistance);
                var elapsed = Math.Clamp(timeSeconds - state.LastStepTime, 0, MaximumFrameSeconds);
                state.LastStepTime = timeSeconds;

                // The viewer steps once per rendered frame; stepping at that rate keeps the tension and
                // friction response close to a normally running viewer even when geometry is rebuilt less often.
                var steps = Math.Max(1, (int)MathF.Ceiling(elapsed / SubstepSeconds));
                var stepSeconds = elapsed / steps;
                for (var step = 0; step < steps; step++)
                {
                    Step(state, attributes, framePosition, frameRotation, scale, wind, stepSeconds);
                }

                var count = CreatePath(state, framePosition, frameRotation, scale, destination);
                destination[..count].CopyTo(state.Path);
                state.PathCount = count;
                return count;
            }
        }

        private static int CopyCachedPath(FlexibleState state, Span<WorldFlexiblePathPoint> destination)
        {
            state.Path.AsSpan(0, state.PathCount).CopyTo(destination);
            return state.PathCount;
        }

        private void PruneStale(float timeSeconds)
        {
            lock (_pruneGate)
            {
                if (timeSeconds - _lastPruneTime < StaleSeconds)
                {
                    return;
                }

                _lastPruneTime = timeSeconds;
            }

            foreach (var pair in _states)
            {
                if (timeSeconds - pair.Value.LastUsedTime > StaleSeconds || pair.Value.LastUsedTime > timeSeconds)
                {
                    _states.TryRemove(pair.Key, out _);
                }
            }
        }

        /// <summary>LLVolumeImplFlexible::updateRenderRes.</summary>
        private static void UpdateRenderResolution(
            FlexibleState state,
            WorldFlexibleParameters attributes,
            WorldFlexibleShape shape,
            Vector3 framePosition,
            Quaternion frameRotation,
            Vector3 scale,
            float cameraDistance)
        {
            var simulateLod = Math.Clamp(attributes.SimulateLod, 0, MaximumSections);
            var apparentAngle = cameraDistance > 0.0001f ? scale.Z / cameraDistance : float.MaxValue;
            var renderResolution = 12f * apparentAngle;
            var render = renderResolution > MaximumSections
                ? MaximumSections
                : renderResolution > 0 ? (int)renderResolution : 0;
            render = Math.Clamp(render, Math.Max(0, simulateLod - 1), MaximumSections);
            state.RenderResolution = render;
            var simulate = Math.Min(simulateLod, render);
            if (state.Initialized == false || state.SimulateResolution != simulate || state.Shape != shape || state.Scale != scale)
            {
                state.SimulateResolution = simulate;
                state.Shape = shape;
                state.Scale = scale;
                SetAttributesOfAllSections(state, framePosition, frameRotation, scale);
                state.Initialized = true;
            }
        }

        /// <summary>LLVolumeImplFlexible::setAttributesOfAllSections.</summary>
        private static void SetAttributesOfAllSections(FlexibleState state, Vector3 framePosition, Quaternion frameRotation, Vector3 scale)
        {
            var shape = state.Shape;
            var sections = state.Sections;
            var direction = Vector3.Transform(Vector3.UnitZ, frameRotation);
            sections[0].Position = framePosition - direction * (scale.Z / 2);
            sections[0].Direction = direction;
            sections[0].DerivativePosition = direction;
            sections[0].Scale = new Vector2(scale.X * shape.BeginScale.X, scale.Y * shape.BeginScale.Y);
            sections[0].Velocity = Vector3.Zero;
            sections[0].AxisRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, shape.BeginTwist);

            RemapSections(sections, state.InitializedResolution, sections, state.SimulateResolution, scale.Z);
            state.InitializedResolution = state.SimulateResolution;

            var count = 1 << state.SimulateResolution;
            for (var index = 1; index <= count; index++)
            {
                var t = index / (float)count;
                sections[index].AxisRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, float.Lerp(shape.BeginTwist, shape.EndTwist, t));
                sections[index].Scale = new Vector2(
                    scale.X * float.Lerp(shape.BeginScale.X, shape.EndScale.X, t),
                    scale.Y * float.Lerp(shape.BeginScale.Y, shape.EndScale.Y, t));
            }
        }

        /// <summary>LLVolumeImplFlexible::doFlexibleUpdate's simulation half.</summary>
        private static void Step(
            FlexibleState state,
            WorldFlexibleParameters attributes,
            Vector3 framePosition,
            Quaternion frameRotation,
            Vector3 scale,
            WorldWindField wind,
            float seconds)
        {
            var sections = state.Sections;
            var count = 1 << state.SimulateResolution;
            var parentSegmentRotation = frameRotation;
            var anchorDirection = Vector3.Transform(Vector3.UnitZ, frameRotation);
            var sectionLength = scale.Z / count;
            if (sectionLength <= 0 || float.IsFinite(sectionLength) == false)
            {
                return;
            }

            var inverseSectionLength = 1f / sectionLength;
            sections[0].Position = framePosition - anchorDirection * (scale.Z / 2);
            sections[0].Direction = anchorDirection;
            sections[0].Rotation = frameRotation;

            var tensionFactor = attributes.Tension * 0.1f * (1 - MathF.Pow(0.85f, seconds * 30));
            tensionFactor = MathF.Min(tensionFactor, MaximumInternalTension);
            var friction = MathF.Max(1, MathF.Pow(10, (attributes.AirFriction * 2 + 1) * seconds));
            var momentum = 1 / friction;
            var windFactor = attributes.WindSensitivity * 0.1f * sectionLength * seconds;
            var maximumAngle = MathF.Atan(sectionLength * 2);
            var forceFactor = sectionLength * seconds;

            for (var index = 1; index <= count; index++)
            {
                var lastPosition = sections[index].Position;
                sections[index].Position.Z -= attributes.Gravity * forceFactor;
                if (attributes.WindSensitivity > 0.001f)
                {
                    sections[index].Position += wind.VelocityAt(sections[index].Position) * windFactor;
                }

                sections[index].Position += attributes.UserForce * forceFactor;

                var parentPosition = sections[index - 1].Position;
                var parentDirection = sections[index - 1].Direction;
                var parentSectionVector = index == 1 ? sections[0].Direction : sections[index - 2].Direction;
                var difference = parentSectionVector * sectionLength - (sections[index].Position - parentPosition);
                sections[index].Position += difference * tensionFactor;
                sections[index].Position += sections[index].Velocity * momentum;

                var offset = sections[index].Position - parentPosition;
                var direction = offset.LengthSquared() > 1e-12f ? Vector3.Normalize(offset) : parentDirection;
                var deltaRotation = ShortestArc(parentDirection, direction);
                GetAngleAxis(deltaRotation, out var angle, out var axis);
                if (angle > maximumAngle)
                {
                    deltaRotation = Quaternion.CreateFromAxisAngle(axis, maximumAngle);
                }

                var segmentRotation = Quaternion.Concatenate(parentSegmentRotation, deltaRotation);
                parentSegmentRotation = segmentRotation;
                sections[index].Direction = Vector3.Transform(parentDirection, deltaRotation);
                sections[index].Position = parentPosition + sections[index].Direction * sectionLength;
                sections[index].Rotation = segmentRotation;
                if (index > 1)
                {
                    // Half of the bend propagates back to the parent section's orientation.
                    var halfDelta = Quaternion.CreateFromAxisAngle(axis, angle / 2);
                    sections[index - 1].Rotation = Quaternion.Concatenate(sections[index - 1].Rotation, halfDelta);
                }

                var velocity = sections[index].Position - lastPosition;
                sections[index].Velocity = velocity.LengthSquared() > 1 ? Vector3.Normalize(velocity) : velocity;
            }

            sections[0].DerivativePosition = (sections[1].Position - sections[0].Position) * inverseSectionLength;
            for (var index = 1; index < count; index++)
            {
                var a = (sections[index - 1].Position - sections[index].Position + sections[index + 1].Position - sections[index].Position)
                    * 0.5f * inverseSectionLength * inverseSectionLength;
                var b = (sections[index + 1].Position - sections[index].Position - a * (sectionLength * sectionLength)) * inverseSectionLength;
                sections[index].DerivativePosition = b;
            }

            sections[count].DerivativePosition = (sections[count].Position - sections[count - 1].Position) * inverseSectionLength;
        }

        /// <summary>The path-point half of doFlexibleUpdate: remap to render resolution and move into prim space.</summary>
        private static int CreatePath(
            FlexibleState state,
            Vector3 framePosition,
            Quaternion frameRotation,
            Vector3 scale,
            Span<WorldFlexiblePathPoint> destination)
        {
            var renderCount = 1 << state.RenderResolution;
            Span<Section> rendered = stackalloc Section[MaximumPathPoints];
            RemapSections(state.Sections, state.SimulateResolution, rendered, state.RenderResolution, scale.Z);
            var inverseFrame = Quaternion.Inverse(frameRotation);
            for (var index = 0; index <= renderCount; index++)
            {
                var section = rendered[index];
                var position = Vector3.Transform(section.Position - framePosition, inverseFrame);
                var rotation = Quaternion.Concatenate(Quaternion.Concatenate(section.AxisRotation, section.Rotation), inverseFrame);
                destination[index] = new WorldFlexiblePathPoint(position, Quaternion.Normalize(rotation), section.Scale, index / (float)renderCount);
            }

            return renderCount + 1;
        }

        /// <summary>LLVolumeImplFlexible::remapSections; a source resolution of -1 generates a straight chain.</summary>
        private static void RemapSections(Section[] source, int sourceResolution, Span<Section> destination, int destinationResolution, float length)
        {
            var outputCount = 1 << destinationResolution;
            if (sourceResolution == -1)
            {
                var sectionLength = length / outputCount;
                destination[0] = source[0];
                for (var index = 0; index < outputCount; index++)
                {
                    destination[index + 1] = destination[index];
                    destination[index + 1].Position += destination[index].Direction * sectionLength;
                    destination[index + 1].Velocity = Vector3.Zero;
                }
            }
            else if (sourceResolution > destinationResolution)
            {
                var stride = 1 << (sourceResolution - destinationResolution);
                for (var index = 0; index < outputCount; index++)
                {
                    destination[index + 1] = source[(index + 1) * stride];
                }

                destination[0] = source[0];
            }
            else if (sourceResolution < destinationResolution)
            {
                // Only clone when destination aliases the source (in-place resolution change);
                // the settle path writes into a separate scratch buffer.
                var copy = source.AsSpan().Overlaps(destination)
                    ? source.AsSpan().ToArray()
                    : null;
                var sourceSpan = copy is null ? source.AsSpan() : copy.AsSpan();
                var shift = destinationResolution - sourceResolution;
                var steps = 1 << shift;
                var sourceSectionLength = length / (1 << sourceResolution);
                for (var index = outputCount - steps; index >= 0; index -= steps)
                {
                    var last = sourceSpan[index >> shift];
                    var next = sourceSpan[(index >> shift) + 1];

                    // Cubic Hermite position: At^3 + Bt^2 + Ct + D.
                    var d = last.Position;
                    var c = last.DerivativePosition * sourceSectionLength;
                    var y = next.DerivativePosition * sourceSectionLength - c;
                    var x = next.Position - d - c;
                    var a = y - 2 * x;
                    var b = x - a;
                    for (var step = 1; step < steps; step++)
                    {
                        var t = step / (float)steps;
                        ref var target = ref destination[index + step];
                        target.Scale = Vector2.Lerp(last.Scale, next.Scale, t);
                        target.AxisRotation = Quaternion.Slerp(last.AxisRotation, next.AxisRotation, t);
                        target.Position = t * t * (t * a + b) + t * c + d;
                        target.Rotation = Quaternion.Slerp(last.Rotation, next.Rotation, t);
                        target.Velocity = Vector3.Lerp(last.Velocity, next.Velocity, t);
                        target.Direction = Vector3.Lerp(last.Direction, next.Direction, t);
                        target.DerivativePosition = Vector3.Lerp(last.DerivativePosition, next.DerivativePosition, t);
                    }

                    destination[index + steps] = next;
                }

                destination[0] = sourceSpan[0];
            }
            else
            {
                source.AsSpan(0, outputCount + 1).CopyTo(destination);
            }
        }

        /// <summary>LLQuaternion::shortestArc: the smallest rotation taking one unit direction onto another.</summary>
        private static Quaternion ShortestArc(Vector3 from, Vector3 to)
        {
            var dot = Vector3.Dot(from, to);
            if (dot >= 0.999999f)
            {
                return Quaternion.Identity;
            }

            if (dot <= -0.999999f)
            {
                var orthogonal = MathF.Abs(from.X) < 0.9f ? Vector3.Cross(from, Vector3.UnitX) : Vector3.Cross(from, Vector3.UnitY);
                return Quaternion.CreateFromAxisAngle(Vector3.Normalize(orthogonal), MathF.PI);
            }

            var cross = Vector3.Cross(from, to);
            return Quaternion.Normalize(new Quaternion(cross, 1 + dot));
        }

        /// <summary>LLQuaternion::getAngleAxis: an angle in [0, pi] with the axis flipped for negative w.</summary>
        private static void GetAngleAxis(Quaternion rotation, out float angle, out Vector3 axis)
        {
            var vector = new Vector3(rotation.X, rotation.Y, rotation.Z);
            var length = vector.Length();
            if (length <= 1e-6f)
            {
                angle = 0;
                axis = Vector3.UnitZ;
                return;
            }

            var w = rotation.W;
            var inverse = 1 / length;
            if (w < 0)
            {
                w = -w;
                inverse = -inverse;
            }

            angle = 2 * MathF.Atan2(length, w);
            axis = vector * inverse;
        }

        private struct Section
        {
            public Vector3 Position;
            public Vector3 Direction;
            public Vector3 DerivativePosition;
            public Vector3 Velocity;
            public Vector2 Scale;
            public Quaternion AxisRotation;
            public Quaternion Rotation;
        }

        private sealed class FlexibleState(float createdTime)
        {
            public Section[] Sections { get; } = CreateSections();
            public bool Initialized { get; set; }
            public int InitializedResolution { get; set; } = -1;
            public int SimulateResolution { get; set; }
            public int RenderResolution { get; set; }
            public WorldFlexibleShape Shape { get; set; }
            public Vector3 Scale { get; set; }
            public float LastStepTime { get; set; } = createdTime;
            public float LastUsedTime { get; set; } = createdTime;
            /// <summary>The last frame-local path, reused while the object is not due (mLastFrameNum schedule).</summary>
            public WorldFlexiblePathPoint[] Path { get; } = new WorldFlexiblePathPoint[MaximumPathPoints];
            public int PathCount { get; set; }
            public long LastFlexiFrame { get; set; }

            private static Section[] CreateSections()
            {
                var sections = new Section[(1 << MaximumSections) + 1];
                for (var index = 0; index < sections.Length; index++)
                {
                    sections[index].AxisRotation = Quaternion.Identity;
                    sections[index].Rotation = Quaternion.Identity;
                }

                return sections;
            }
        }
    }
}
