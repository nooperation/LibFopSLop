namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Tells when the object that steers the camera is gone for good. A vehicle can be missing for a moment at a border, so
    /// the camera stays as it is for a while (FOLLOW_CAM_PARAM_LOSS_GRACE_PERIOD, llagentcamera.cpp:85,1345-1362). An object
    /// that was never in the scene does not count as gone: scripts of an experience may steer the camera from out of view.
    /// </summary>
    public sealed class FollowCameraSourceWatch
    {
        public static readonly TimeSpan Grace = TimeSpan.FromSeconds(3);

        private Guid _source;
        private bool _wasThere;
        private TimeSpan? _missingSince;

        /// <summary>The object is out of the scene and its time is running.</summary>
        public bool IsMissing => _missingSince is not null;

        /// <summary>One look at the scene. True once, when the source has been gone for longer than <see cref="Grace"/>.</summary>
        public bool IsGone(Guid source, bool isThere, TimeSpan now)
        {
            if (source != _source)
            {
                Reset();
                _source = source;
            }

            if (isThere)
            {
                _wasThere = true;
                _missingSince = null;
                return false;
            }

            if (_wasThere == false)
            {
                return false;
            }

            _missingSince ??= now;
            if (now - _missingSince < Grace)
            {
                return false;
            }

            Reset();
            return true;
        }

        /// <summary>Forgets the object: another source, a teleport, or another session.</summary>
        public void Reset()
        {
            _source = Guid.Empty;
            _wasThere = false;
            _missingSince = null;
        }
    }
}
