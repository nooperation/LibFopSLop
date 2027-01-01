using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What the world map is tracking (LLTracker's three modes).</summary>
    public enum WorldTrackingKind
    {
        Location,
        Landmark,
        Avatar,
    }

    /// <summary>A tracked destination in global metres; <see cref="AvatarId"/> is set for an avatar.</summary>
    public sealed record WorldTrackingTarget(WorldTrackingKind Kind, string Name, double GlobalX, double GlobalY, double GlobalZ, Guid AvatarId);

    /// <summary>The beacon the viewport draws: the target in the render frame's Second Life coordinates, and its label.</summary>
    public sealed record WorldTrackerBeaconState(Vector3 Position, string Label);

    /// <summary>
    /// The world map's tracker (TB1, <c>LLTracker</c>, lltracker.cpp): a map point, a landmark or a friend. Each world
    /// tick resolves the target into the render frame for the viewport's beacon, and stops tracking within
    /// <c>DESTINATION_REACHED_RADIUS</c> (3 m) of the agent, measured with the official z attenuation (location 0.5,
    /// landmark 1, avatar 0; <c>render3D</c>, :169-299). A landmark that starts within 12 m
    /// (<c>DESTINATION_UNVISITED_RADIUS</c>) is "reached" and only stops after the agent has walked away and come back
    /// (:223-239, :884-893). A friend stops being tracked when they go offline or stop sharing their map location
    /// (:275-297).
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const double TrackerReachedRadius = 3.0;    // DESTINATION_REACHED_RADIUS (:65)
        private const double TrackerUnvisitedRadius = 12.0; // DESTINATION_UNVISITED_RADIUS (:70)

        private WorldTrackingTarget? _trackedTarget;
        private bool _trackedLandmarkReached;
        private WorldTrackerBeaconState? _worldTrackerBeacon;

        /// <summary>Raised when tracking starts or stops (the map's Stop tracking control follows it).</summary>
        public event EventHandler? TrackingChanged;

        public WorldTrackingTarget? TrackedTarget => _trackedTarget;

        public bool IsTracking => _trackedTarget is not null;

        /// <summary>The beacon the viewport draws, or null (nothing tracked, RenderTrackerBeacon off, or not connected).</summary>
        public WorldTrackerBeaconState? WorldTrackerBeacon
        {
            get => _worldTrackerBeacon;
            private set => SetProperty(ref _worldTrackerBeacon, value);
        }

        /// <summary>Official RenderTrackerBeacon (default on).</summary>
        public bool RenderTrackerBeacon
        {
            get => _settings.RenderTrackerBeacon;
            set
            {
                if (_settings.RenderTrackerBeacon == value)
                {
                    return;
                }

                _settings.RenderTrackerBeacon = value;
                _settings.Save();
                OnPropertyChanged();
                UpdateTracking();
            }
        }

        public void TrackLocation(double globalX, double globalY, double globalZ, string name) =>
            StartTracking(new WorldTrackingTarget(WorldTrackingKind.Location, name, globalX, globalY, globalZ, Guid.Empty));

        public void TrackLandmark(LandmarkTarget target)
        {
            ArgumentNullException.ThrowIfNull(target);
            StartTracking(new WorldTrackingTarget(
                WorldTrackingKind.Landmark,
                target.Name,
                (target.GridX * 256.0) + target.LocalX,
                (target.GridY * 256.0) + target.LocalY,
                target.LocalZ,
                Guid.Empty));
        }

        public void TrackAvatar(Guid avatarId, string name, double globalX, double globalY, double globalZ) =>
            StartTracking(new WorldTrackingTarget(WorldTrackingKind.Avatar, name, globalX, globalY, globalZ, avatarId));

        public void StopTracking(string reason = "stopped")
        {
            if (_trackedTarget is not { } target)
            {
                return;
            }

            _trackedTarget = null;
            WorldTrackerBeacon = null;
            if (target.Kind == WorldTrackingKind.Avatar && _session.Client is { } client)
            {
                _ = StopFriendTrackingAsync(client);
            }

            DiagnosticsHub.Record("tracker", $"Stopped tracking {target.Name} ({reason}).", new { target.Kind, target.Name, reason });
            OnPropertyChanged(nameof(TrackedTarget));
            OnPropertyChanged(nameof(IsTracking));
            TrackingChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Ends what <see cref="LocateFriendAsync"/> began, for a friend who is not shown after all.</summary>
        public void StopFollowing(Guid friendId)
        {
            if (friendId != Guid.Empty && _trackedTarget?.AvatarId != friendId && IsConnected && _session.Client is { } client && client.Friends.TrackedFriend == friendId)
            {
                _ = StopFriendTrackingAsync(client);
            }
        }

        /// <summary>Distance from the agent with the official per-kind z attenuation (getDistanceToDestination).</summary>
        public static double TrackingDistance(WorldTrackingTarget target, double agentX, double agentY, double agentZ)
        {
            var attenuation = target.Kind switch
            {
                WorldTrackingKind.Location => 0.5,
                WorldTrackingKind.Landmark => 1.0,
                _ => 0.0,
            };
            var dx = target.GlobalX - agentX;
            var dy = target.GlobalY - agentY;
            var dz = (target.GlobalZ - agentZ) * attenuation;
            return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        }

        private void StartTracking(WorldTrackingTarget target)
        {
            if (_trackedTarget is { Kind: WorldTrackingKind.Avatar } previous && previous.AvatarId != target.AvatarId
                && _session.Client is { } client)
            {
                _ = StopFriendTrackingAsync(client);
            }

            _trackedTarget = target;
            _trackedLandmarkReached = target.Kind == WorldTrackingKind.Landmark
                && AgentGlobalPosition() is { } agent
                && TrackingDistance(target, agent.X, agent.Y, agent.Z) < TrackerUnvisitedRadius;
            DiagnosticsHub.Record("tracker", $"Tracking {target.Name}.", target);
            OnPropertyChanged(nameof(TrackedTarget));
            OnPropertyChanged(nameof(IsTracking));
            TrackingChanged?.Invoke(this, EventArgs.Empty);
            UpdateTracking();
        }

        /// <summary>Per world tick (and on every tracking change): reached checks and the beacon's render-frame position.</summary>
        private void UpdateTracking()
        {
            if (_trackedTarget is not { } target || _session.Client is not { } client || client.Avatar.Location is not { } location)
            {
                WorldTrackerBeacon = null;
                return;
            }

            if (target.Kind == WorldTrackingKind.Avatar)
            {
                if (_friendMap.TryGetValue(target.AvatarId, out var friend) == false || friend.Online == false || (friend.RightsFrom & 2) == 0)
                {
                    StopTracking("friend unavailable");
                    return;
                }

                // FindAgent/TrackAgent report x/y only; the height comes from the avatar once it is in view.
                if (friend.GlobalLocation is { } global && (global.X != target.GlobalX || global.Y != target.GlobalY))
                {
                    target = target with { GlobalX = global.X, GlobalY = global.Y };
                    _trackedTarget = target;
                }
            }

            var agentX = location.GlobalX;
            var agentY = location.GlobalY;
            var agentZ = location.GlobalZ;
            var distance = TrackingDistance(target, agentX, agentY, agentZ);
            if (target.Kind == WorldTrackingKind.Landmark && _trackedLandmarkReached)
            {
                if (distance > TrackerUnvisitedRadius)
                {
                    _trackedLandmarkReached = false;
                }
            }
            else if (distance < TrackerReachedRadius)
            {
                StopTracking("reached");
                return;
            }

            if (_settings.RenderTrackerBeacon == false)
            {
                WorldTrackerBeacon = null;
                return;
            }

            var frame = RenderFrameRegion(location.RegionHandle);
            var originX = (double)(frame >> 32);
            var originY = (double)(frame & 0xFFFF_FFFF);
            var position = new Vector3((float)(target.GlobalX - originX), (float)(target.GlobalY - originY), (float)target.GlobalZ);
            if (target.Kind == WorldTrackingKind.Avatar && RenderScene.TryGetObject(target.AvatarId, out var seen) && seen is not null)
            {
                // A friend in view: the avatar's own position (LLAvatarTracker::getGlobalPos prefers the object).
                position = seen.Position;
            }
            else if (target.Kind == WorldTrackingKind.Location)
            {
                // Keep a location at least 1.5 m above the land (drawHUDArrow, :158); unknown land counts as 0.
                var land = RenderScene.TryGetLandHeight(position.X, position.Y, out var height) ? height : 0f;
                position.Z = Math.Max(position.Z, land + 1.5f);
            }

            var beacon = WorldTrackerBeacon;
            if (beacon is null || beacon.Position != position || beacon.Label != target.Name)
            {
                WorldTrackerBeacon = new WorldTrackerBeaconState(position, target.Name);
            }
        }

        private (double X, double Y, double Z)? AgentGlobalPosition() =>
            _session.Client?.Avatar.Location is { } location ? (location.GlobalX, location.GlobalY, location.GlobalZ) : null;

        private static async Task StopFriendTrackingAsync(LibFopSLop.Client.SecondLifeClient client)
        {
            try
            {
                await client.Friends.UntrackAsync().ConfigureAwait(true);
            }
            catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or LibFopSLop.Protocol.Http.GridException)
            {
                DiagnosticsHub.Record("tracker", "Could not stop friend tracking.", new { error.Message });
            }
        }
    }
}
