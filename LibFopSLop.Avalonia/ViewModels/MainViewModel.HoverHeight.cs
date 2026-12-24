using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Hover height (<c>LLFloaterHoverHeight</c>, llfloaterhoverheight.cpp:42-125): a -3..3 m offset
    /// (<c>MIN_HOVER_Z</c>/<c>MAX_HOVER_Z</c>, llvoavatar.cpp:128-129) previewed on the local avatar while it changes
    /// and sent through AgentPreferences once it settles (the official sends on slider release or text commit).
    /// Editing needs the region's <c>AvatarHoverHeightEnabled</c> simulator feature (<c>updateEditEnabled</c>).
    /// </summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan HoverHeightCommitDelay = TimeSpan.FromMilliseconds(400);
        private DispatcherTimer? _hoverHeightCommitTimer;
        private bool _canEditHoverHeight;

        /// <summary>The self hover offset in metres; setting it previews locally and schedules the preference send.</summary>
        public double HoverHeight
        {
            get => _selfHoverHeight;
            set
            {
                var clamped = Math.Clamp((float)value, -3f, 3f);
                if (clamped == _selfHoverHeight)
                {
                    return;
                }

                ApplySelfHoverPreference(clamped);
                OnPropertyChanged();
                if (_hoverHeightCommitTimer is null)
                {
                    _hoverHeightCommitTimer = new DispatcherTimer { Interval = HoverHeightCommitDelay };
                    _hoverHeightCommitTimer.Tick += (_, _) =>
                    {
                        _hoverHeightCommitTimer!.Stop();
                        _ = CommitHoverHeightAsync(_selfHoverHeight);
                    };
                }

                _hoverHeightCommitTimer.Stop();
                _hoverHeightCommitTimer.Start();
            }
        }

        /// <summary>True when the agent region allows hover offsets.</summary>
        public bool CanEditHoverHeight
        {
            get => _canEditHoverHeight;
            private set => SetProperty(ref _canEditHoverHeight, value);
        }

        /// <summary>Called by the world timer; one dictionary read, raises only on change.</summary>
        private void RefreshHoverHeightAvailability()
        {
            var enabled = false;
            if (_session.Client is { } client)
            {
                try
                {
                    enabled = client.Avatar.Location is { } location
                        && client.Regions.GetSimulatorFeatures(location.RegionHandle)?.AvatarHoverHeightEnabled == true;
                }
                catch (InvalidOperationException)
                {
                }
            }

            CanEditHoverHeight = enabled;
        }

        private void OnSelfHoverPreferenceChanged()
        {
            OnPropertyChanged(nameof(HoverHeight));
        }

        private static readonly int[] s_pelvisToFootJoints =
        [
            Character.SecondLifeAvatarGeometryBuilder.Skeleton.IndexOf("mPelvis"),
            Character.SecondLifeAvatarGeometryBuilder.Skeleton.IndexOf("mHipLeft"),
            Character.SecondLifeAvatarGeometryBuilder.Skeleton.IndexOf("mKneeLeft"),
            Character.SecondLifeAvatarGeometryBuilder.Skeleton.IndexOf("mAnkleLeft"),
            Character.SecondLifeAvatarGeometryBuilder.Skeleton.IndexOf("mFootLeft"),
        ];

        /// <summary>
        /// The own avatar's pelvis to foot distance from its shaped skeleton (LLAvatarAppearance::computeBodySize,
        /// llavatarappearance.cpp:528-531), or null before it has been posed.
        /// </summary>
        internal float? SelfPelvisToFoot()
        {
            lock (_avatarStateLock)
            {
                if (_selfId == Guid.Empty || _avatarSkeletonPoses.TryGetValue(_selfId, out var pose) == false)
                {
                    return null;
                }

                var positions = pose.LocalPositions;
                var scales = pose.LocalScales;
                if (s_pelvisToFootJoints.Any(index => index < 0 || index >= positions.Length || index >= scales.Length) == true)
                {
                    return null;
                }

                var (pelvis, hip, knee, ankle, foot) = (s_pelvisToFootJoints[0], s_pelvisToFootJoints[1], s_pelvisToFootJoints[2], s_pelvisToFootJoints[3], s_pelvisToFootJoints[4]);
                return (positions[hip].Z * scales[pelvis].Z)
                    - (positions[knee].Z * scales[hip].Z)
                    - (positions[ankle].Z * scales[knee].Z)
                    - (positions[foot].Z * scales[ankle].Z);
            }
        }

        /// <summary>
        /// <c>@adjustheight</c> (the reference sets AvatarHoverOffsetZ to (distance - pelvis to foot) * factor + delta,
        /// clamped to the hover range, and fails where the region does not allow hover offsets).
        /// </summary>
        internal bool ApplyRlvAdjustHeight(float distance, float factor, float delta)
        {
            if (CanEditHoverHeight == false)
            {
                return false;
            }

            var pelvisToFoot = 0f;
            if (factor != 0)
            {
                if (SelfPelvisToFoot() is not { } measured)
                {
                    return false;
                }

                pelvisToFoot = measured;
            }

            var height = ((distance - pelvisToFoot) * factor) + delta;
            if (float.IsFinite(height) == false)
            {
                return false;
            }

            HoverHeight = Math.Clamp(height, -3f, 3f);
            DiagnosticsHub.Record("rlv-adjustheight", "Hover height set by @adjustheight.", new { distance, factor, delta, pelvisToFoot, height = HoverHeight });
            return true;
        }

        private async Task CommitHoverHeightAsync(float height)
        {
            if (_session.Client is not { } client || CanEditHoverHeight == false)
            {
                return;
            }

            try
            {
                await client.Agent.SetHoverHeightAsync(height, _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("hover-height", "Hover height sent.", new { height });
            }
            catch (Exception error) when (error is not OperationCanceledException || _sessionLifetime.IsCancellationRequested == false)
            {
                StatusDetail = $"Hover height not saved: {ErrorText.Describe(error)}";
                DiagnosticsHub.Record("hover-height", "Hover height failed.", new { height, error = error.GetType().Name, error.Message });
            }
        }
    }
}
