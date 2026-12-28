using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Per-frame local light selection. The mesh build keeps every light near the build camera as a
    /// candidate (up to RenderLocalLightCount 256); each frame the render thread ranks them by the
    /// official calc_light_dist priority, drops lights with no colour or whose influence box is off
    /// screen, and fades lights in and out of the eight point slots and two projector slots over
    /// LIGHT_FADE_TIME (pipeline.cpp calcNearbyLights / setupHWLights). Every pass of the frame (probe,
    /// mirror and water captures, the main pass) uploads the same selection.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const int FramePointLightSlots = 8;
        private const int FrameSpotLightSlots = 2;

        private readonly WorldLocalLightSelector<WorldPointLight> _pointLightSelector = new(FramePointLightSlots, sortByPriority: true);
        // Projectors keep stable slots: each slot owns a spot shadow atlas tile.
        private readonly WorldLocalLightSelector<WorldSpotLight> _spotLightSelector = new(FrameSpotLightSlots, sortByPriority: false);
        private WorldLightKey[] _pointLightKeys = [];
        private WorldLightKey[] _spotLightKeys = [];
        private readonly List<WorldPointLight> _framePointLights = new(FramePointLightSlots);
        private readonly List<WorldSpotLight> _frameSpotLights = new(FrameSpotLightSlots);
        private int _framePointLightCandidates;
        private int _frameSpotLightCandidates;

        // The lights of the static mesh, then those of the objects drawn apart
        private readonly List<WorldPointLight> _pointLightCandidates = [];
        private readonly List<WorldSpotLight> _spotLightCandidates = [];
        private volatile WorldMesh? _lightCandidatesMesh;
        private volatile IReadOnlySet<Guid>? _hiddenObjectsForLights;
        private (long Revision, long TransformVersion) _lightCandidatesVersion;
        private long _lightCandidatesTimestamp;
        private const double ApartLightSeconds = 0.05;

        private void GatherLightCandidates()
        {
            var scene = Scene;
            var mesh = _activeMesh;
            var captured = scene?.CaptureVersion() ?? default;
            var version = (captured.Revision, captured.ObjectTransformVersion);
            if (ReferenceEquals(mesh, _lightCandidatesMesh)
                && (version == _lightCandidatesVersion || Stopwatch.GetElapsedTime(_lightCandidatesTimestamp).TotalSeconds < ApartLightSeconds))
            {
                return;
            }

            _lightCandidatesMesh = mesh;
            _lightCandidatesVersion = version;
            _lightCandidatesTimestamp = Stopwatch.GetTimestamp();
            _pointLightCandidates.Clear();
            _spotLightCandidates.Clear();
            if (mesh is null)
            {
                return;
            }

            _pointLightCandidates.AddRange(mesh.Lights);
            _spotLightCandidates.AddRange(mesh.SpotLights);
            scene?.CaptureApartLights(_pointLightCandidates, _spotLightCandidates, _hiddenObjectsForLights);
        }

        private void SelectFrameLights(Vector3 renderCameraPosition, WorldFrustum frustum, float drawDistance, float frameDeltaSeconds)
        {
            GatherLightCandidates();
            var points = _pointLightCandidates;
            var spots = _spotLightCandidates;
            var instant = _timeFrozen;

            if (_pointLightKeys.Length < points.Count)
            {
                _pointLightKeys = new WorldLightKey[Math.Max(points.Count, 16)];
            }
            var pointCandidates = 0;
            var attachedLights = _renderAttachedLights;
            for (var index = 0; index < points.Count; index++)
            {
                var light = points[index];
                // RenderAttachedLights off: a negative priority excludes the light, which then fades out of its slot.
                var priority = attachedLights == false && light.IsAttachment
                    ? -1f
                    : WorldLocalLightSelector<WorldPointLight>.LightPriority(
                        renderCameraPosition, light.Position, light.Radius, light.Color, light.IsMoving, drawDistance, frustum);
                _pointLightKeys[index] = new WorldLightKey(LightSelectionId(light.ObjectId, light.Position), priority);
                pointCandidates += priority >= 0f ? 1 : 0;
            }
            // Lite mode: every pixel pays for every selected light, so only the best few stay wanted; the rest fade
            // out of their slots like any light that lost its place.
            var pointLimit = EffectiveLitePointLights;
            if (pointCandidates > pointLimit)
            {
                WorldLightKey.KeepBest(_pointLightKeys.AsSpan(0, points.Count), pointLimit);
            }

            _pointLightSelector.Update(points, _pointLightKeys.AsSpan(0, points.Count), frameDeltaSeconds, instant);
            _framePointLightCandidates = pointCandidates;

            if (_spotLightKeys.Length < spots.Count)
            {
                _spotLightKeys = new WorldLightKey[Math.Max(spots.Count, 4)];
            }
            var spotCandidates = 0;
            for (var index = 0; index < spots.Count; index++)
            {
                var light = spots[index];
                var priority = attachedLights == false && light.IsAttachment
                    ? -1f
                    : WorldLocalLightSelector<WorldSpotLight>.LightPriority(
                        renderCameraPosition, light.Position, light.Radius, light.Color, light.IsMoving, drawDistance, frustum);
                _spotLightKeys[index] = new WorldLightKey(LightSelectionId(light.ObjectId, light.Position), priority);
                spotCandidates += priority >= 0f ? 1 : 0;
            }
            _spotLightSelector.Update(spots, _spotLightKeys.AsSpan(0, spots.Count), frameDeltaSeconds, instant);
            _frameSpotLightCandidates = spotCandidates;

            _framePointLights.Clear();
            for (var index = 0; index < _pointLightSelector.Count; index++)
            {
                var light = _pointLightSelector.LightAt(index);
                var visibility = _pointLightSelector.VisibilityAt(index);
                _framePointLights.Add(visibility >= 1f ? light : light with { Color = light.Color * visibility });
            }

            _frameSpotLights.Clear();
            for (var index = 0; index < _spotLightSelector.Count; index++)
            {
                var light = _spotLightSelector.LightAt(index);
                var visibility = _spotLightSelector.VisibilityAt(index);
                _frameSpotLights.Add(visibility >= 1f ? light : light with { Color = light.Color * visibility });
            }
        }

        /// <summary>Selection key: the source object, or (for id-less lights) one derived from the position.</summary>
        private static Guid LightSelectionId(Guid objectId, Vector3 position)
        {
            if (objectId != Guid.Empty)
            {
                return objectId;
            }

            var x = BitConverter.SingleToInt32Bits(position.X);
            var y = BitConverter.SingleToInt32Bits(position.Y);
            var z = BitConverter.SingleToInt32Bits(position.Z);
            return new Guid(x, (short)y, (short)(y >> 16), (byte)z, (byte)(z >> 8), (byte)(z >> 16), (byte)(z >> 24), 0x4C, 0x49, 0x47, 0x54);
        }

        private object DescribeFrameLightSelection()
        {
            return new
            {
                pointCandidates = _pointLightCandidates.Count,
                pointEligible = _framePointLightCandidates,
                spotCandidates = _spotLightCandidates.Count,
                spotEligible = _frameSpotLightCandidates,
                points = Enumerable.Range(0, _pointLightSelector.Count).Select(index => new
                {
                    id = _pointLightSelector.IdAt(index).ToString("D"),
                    position = RegionCoordinates(_pointLightSelector.LightAt(index).Position),
                    priority = _pointLightSelector.PriorityAt(index),
                    visibility = _pointLightSelector.VisibilityAt(index),
                    wanted = _pointLightSelector.IsWantedAt(index),
                }).ToArray(),
                spots = Enumerable.Range(0, _spotLightSelector.Count).Select(index => new
                {
                    id = _spotLightSelector.IdAt(index).ToString("D"),
                    position = RegionCoordinates(_spotLightSelector.LightAt(index).Position),
                    priority = _spotLightSelector.PriorityAt(index),
                    visibility = _spotLightSelector.VisibilityAt(index),
                    wanted = _spotLightSelector.IsWantedAt(index),
                }).ToArray(),
            };
        }
    }
}
