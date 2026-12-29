using System.Numerics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Camera paths (<see cref="CameraPath"/>): the camera travels through places by itself.</summary>
    public sealed partial class MainViewModel
    {
        // The simulator sends little of what is farther from the avatar
        private const double FarthestPathPoint = 512;

        private bool _listensToCameraPath;

        /// <summary>Raised when a camera path starts or stops.</summary>
        public event EventHandler? CameraPathChanged;

        public bool IsOnCameraPath => RenderCamera.PathProgress is not null;

        public IReadOnlyList<SavedCameraPath> CameraPaths => _settings.CameraPaths;

        /// <summary>The present view as a place on a path, or null without a region.</summary>
        public CameraPathPoint? MeasureCameraPathPoint(CameraPathPoint? before)
        {
            if (_renderRegionHandle == 0)
            {
                return null;
            }

            var pose = RenderCamera.CapturePose();
            var forward = pose.Focus - pose.Eye;
            if (forward.LengthSquared() < 0.000001f)
            {
                return null;
            }

            forward = Vector3.Normalize(forward);
            var (x, y) = RegionDistance.GlobalFromRegion(_renderRegionHandle, pose.Eye);
            var point = new CameraPathPoint(
                x,
                y,
                pose.Eye.Z,
                Math.Atan2(forward.Y, forward.X),
                Math.Asin(Math.Clamp(forward.Z, -1f, 1f)),
                RenderCamera.CaptureFieldOfView(),
                CameraPathPoint.ShortestSeconds);
            return point with { Seconds = before is null ? 3 : point.SuggestSeconds(before) };
        }

        /// <summary>A place on the grid as a position in the present region.</summary>
        public Vector3 InPresentRegion(CameraPathPoint point)
        {
            var (x, y) = RegionDistance.GlobalFromRegion(_renderRegionHandle, Vector3.Zero);
            return new Vector3((float)(point.X - x), (float)(point.Y - y), (float)point.Z);
        }

        /// <summary>Sends the camera along the places; returns why not when it cannot.</summary>
        public string? StartCameraPath(IReadOnlyList<CameraPathPoint> points, bool isLoop)
        {
            if (points.Count == 0 || _renderRegionHandle == 0)
            {
                return "Add a view first.";
            }

            if (RenderCamera.RlvLimits != default)
            {
                return "A script restricts your camera now (RLV).";
            }

            if (AgentGlobalPosition() is { } agent && points.Any(point => Math.Max(Math.Abs(point.X - agent.X), Math.Abs(point.Y - agent.Y)) > FarthestPathPoint))
            {
                return "This path is too far away. Go to where it was made.";
            }

            if (IsMouselook)
            {
                SetMouselook(false);
            }

            if (_listensToCameraPath == false)
            {
                _listensToCameraPath = true;
                RenderCamera.PathEnded += () => Dispatcher.UIThread.Post(() => TellCameraPathStopped("end"));
            }

            var path = new CameraPath(points, isLoop);
            RenderCamera.StartPath(path, RegionDistance.GlobalFromRegion(_renderRegionHandle, Vector3.Zero));
            DiagnosticsHub.Record("camera-path", "Camera path started.", new { points = points.Count, path.IsLoop, path.Duration });
            CameraPathChanged?.Invoke(this, EventArgs.Empty);
            return null;
        }

        public void StopCameraPath()
        {
            if (IsOnCameraPath)
            {
                RenderCamera.StopPath();
                TellCameraPathStopped("stopped");
            }
        }

        /// <summary>Keeps a path under a name, in place of one with the same name.</summary>
        public SavedCameraPath SaveCameraPath(string name, IReadOnlyList<CameraPathPoint> points, bool isLoop)
        {
            var path = new SavedCameraPath(name.Trim(), RlvHidesLocation ? string.Empty : RegionName, isLoop, [.. points]);
            _settings.CameraPaths.RemoveAll(existing => string.Equals(existing.Name, path.Name, StringComparison.CurrentCultureIgnoreCase));
            _settings.CameraPaths.Add(path);
            _settings.CameraPaths.Sort(static (left, right) => string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase));
            _settings.Save();
            return path;
        }

        public void DeleteCameraPath(SavedCameraPath path)
        {
            _settings.CameraPaths.Remove(path);
            _settings.Save();
        }

        private void TellCameraPathStopped(string reason)
        {
            DiagnosticsHub.Record("camera-path", "Camera path stopped.", new { reason });
            CameraPathChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
