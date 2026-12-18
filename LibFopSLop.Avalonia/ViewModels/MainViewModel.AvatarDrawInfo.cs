using System.Diagnostics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private static readonly WorldAvatarDrawInfoSet s_noAvatarDrawInfo =
            new(new Dictionary<Guid, WorldAvatarDrawInfo>(), 0, 0);

        private bool _showAvatarDrawInfo;
        private WorldAvatarDrawInfoSet _avatarDrawInfo = s_noAvatarDrawInfo;
        private (long Revision, long TextureRevision, long GeometryVersion, int Limit, double Area) _avatarDrawInfoKey = (-1, -1, -1, -1, -1);
        private long _avatarDrawInfoScanTimestamp;

        /// <summary>
        /// Develop > Avatar > Show avatar draw info (RENDER_DEBUG_AVATAR_DRAW_INFO, session-only like the official
        /// debug mask). While on, <see cref="AvatarDrawInfo"/> is rescanned at most once a second when the scene
        /// changed; while off nothing is computed.
        /// </summary>
        /// <summary>
        /// Camera view preset index (Rear, Front, Side; the official camera floater's preset list). Persisted; a change
        /// resets the orbit and zoom.
        /// </summary>
        public int CameraPresetIndex
        {
            get => (int)RenderCamera.Preset;
            set
            {
                var preset = (WorldCameraPreset)Math.Clamp(value, 0, 2);
                if (RenderCamera.Preset == preset)
                {
                    return;
                }

                RenderCamera.Preset = preset;
                _settings.CameraPreset = (int)preset;
                _settings.Save();
                OnPropertyChanged();
                DiagnosticsHub.Record("camera", "Camera preset changed.", new { preset = preset.ToString() });
            }
        }

        public bool ShowAvatarDrawInfo
        {
            get => _showAvatarDrawInfo;
            set
            {
                if (_showAvatarDrawInfo == value)
                {
                    return;
                }

                _showAvatarDrawInfo = value;
                _avatarDrawInfoKey = (-1, -1, -1, -1, -1);
                _avatarDrawInfoScanTimestamp = 0;
                OnPropertyChanged();
                if (value)
                {
                    RefreshAvatarDrawInfo();
                }
                else
                {
                    AvatarDrawInfo = s_noAvatarDrawInfo;
                }
            }
        }

        /// <summary>Per remote avatar render-cost figures for the draw-info text; empty while the toggle is off.</summary>
        public WorldAvatarDrawInfoSet AvatarDrawInfo
        {
            get => _avatarDrawInfo;
            private set
            {
                if (ReferenceEquals(_avatarDrawInfo, value))
                {
                    return;
                }

                _avatarDrawInfo = value;
                OnPropertyChanged();
            }
        }

        /// <summary>Called from the world timer; a no-op unless the toggle is on and the scene changed.</summary>
        internal void RefreshAvatarDrawInfo()
        {
            if (_showAvatarDrawInfo == false)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (_avatarDrawInfoScanTimestamp != 0 && Stopwatch.GetElapsedTime(_avatarDrawInfoScanTimestamp, now).TotalSeconds < 1.0)
            {
                return;
            }

            var version = RenderScene.CaptureVersion();
            var limit = Math.Max(0, WorldAvatarMaxComplexity);
            var area = WorldAvatarMaxAttachmentArea;
            var key = (version.Revision, version.TextureRevision, version.AvatarGeometryVersion, limit, area);
            if (key == _avatarDrawInfoKey)
            {
                return;
            }

            _avatarDrawInfoKey = key;
            _avatarDrawInfoScanTimestamp = now;
            var snapshot = RenderScene.Capture(includeAttachmentState: false);
            var wornByAvatar = WorldAvatarComplexityEstimator.CollectWornByAvatar(snapshot);
            var selfId = SelfId;
            var info = new Dictionary<Guid, WorldAvatarDrawInfo>();
            foreach (var avatar in snapshot.Objects)
            {
                if (avatar.Shape != WorldPrimitiveShape.Avatar || avatar.Id == selfId)
                {
                    continue;
                }

                wornByAvatar.TryGetValue(avatar.Id, out var worn);
                worn ??= s_noWornObjects;
                var estimate = WorldAvatarComplexityEstimator.Estimate(worn, snapshot.Textures);
                info[avatar.Id] = new WorldAvatarDrawInfo(
                    estimate.Total,
                    estimate.VisibleTriangles,
                    WorldAvatarComplexityEstimator.AttachmentSurfaceArea(worn));
            }

            AvatarDrawInfo = new WorldAvatarDrawInfoSet(info, (uint)limit, (float)area);
        }
    }
}
