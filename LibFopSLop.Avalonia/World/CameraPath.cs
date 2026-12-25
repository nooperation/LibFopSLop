namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// A place on a camera path: where the camera is on the grid in metres, where it looks in radians, how wide in radians, and
    /// how many seconds it takes to get here from the place before.
    /// </summary>
    public sealed record CameraPathPoint(double X, double Y, double Z, double Yaw, double Pitch, double FieldOfView, double Seconds)
    {
        public const double ShortestSeconds = 0.5;
        public const double LongestSeconds = 600;

        /// <summary>False for what a damaged settings file could hold.</summary>
        public bool IsUsable()
        {
            return double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z) && double.IsFinite(Yaw) && double.IsFinite(Pitch)
                && FieldOfView is > 0 and < Math.PI
                && Seconds is >= ShortestSeconds and <= LongestSeconds;
        }

        /// <summary>A calm time for the way from another place: 3 m/s, or 40 degrees a second where the camera mostly turns.</summary>
        public double SuggestSeconds(CameraPathPoint from)
        {
            const double MetresPerSecond = 3;
            const double RadiansPerSecond = 40 * Math.PI / 180;
            var distance = Math.Sqrt(Square(X - from.X) + Square(Y - from.Y) + Square(Z - from.Z));
            var turn = Math.Max(Math.Abs(Math.IEEERemainder(Yaw - from.Yaw, Math.Tau)), Math.Abs(Pitch - from.Pitch));
            return Math.Clamp(Math.Round(Math.Max(distance / MetresPerSecond, turn / RadiansPerSecond) * 2) / 2, 1, 60);
        }

        private static double Square(double value) => value * value;
    }

    /// <summary>
    /// Moves a camera smoothly through places (a Catmull-Rom curve over time). It starts and ends gently, unless it goes round and
    /// round. A single place is held without end.
    /// </summary>
    public sealed class CameraPath
    {
        private const int Channels = 6;

        private readonly CameraPathPoint[] _points;
        private readonly double[] _times;
        private readonly double[][] _changes;
        private readonly double[][] _slopes;

        public CameraPath(IReadOnlyList<CameraPathPoint> points, bool isLoop)
        {
            ArgumentOutOfRangeException.ThrowIfZero(points.Count);
            _points = [.. points];
            IsLoop = isLoop && _points.Length > 1;
            var parts = IsLoop ? _points.Length : _points.Length - 1;
            _times = new double[parts];
            _changes = new double[parts][];
            for (var part = 0; part < parts; part++)
            {
                var from = _points[part];
                var to = _points[(part + 1) % _points.Length];
                _times[part] = Math.Clamp(to.Seconds, CameraPathPoint.ShortestSeconds, CameraPathPoint.LongestSeconds);
                Duration += _times[part];
                // The shorter way round for the direction
                _changes[part] =
                [
                    to.X - from.X, to.Y - from.Y, to.Z - from.Z,
                    Math.IEEERemainder(to.Yaw - from.Yaw, Math.Tau), to.Pitch - from.Pitch, to.FieldOfView - from.FieldOfView,
                ];
            }

            _slopes = [.. Enumerable.Range(0, _points.Length).Select(SlopeAt)];
        }

        public bool IsLoop { get; }

        /// <summary>Seconds for the whole path, or for one round.</summary>
        public double Duration { get; }

        public bool IsOver(double seconds) => IsLoop == false && _points.Length > 1 && seconds >= Duration;

        /// <summary>Where the camera is after so many seconds.</summary>
        public CameraPathPoint At(double seconds)
        {
            if (_times.Length == 0)
            {
                return _points[0];
            }

            var left = IsLoop ? seconds % Duration : Math.Min(seconds, Duration);
            left = Math.Max(left, 0);
            var part = 0;
            while (part < _times.Length - 1 && left > _times[part])
            {
                left -= _times[part];
                part++;
            }

            var time = _times[part];
            var t = Math.Clamp(left / time, 0, 1);
            var start = Values(_points[part]);
            var before = _slopes[part];
            var after = _slopes[(part + 1) % _points.Length];
            var values = new double[Channels];
            for (var channel = 0; channel < Channels; channel++)
            {
                // Cubic Hermite
                values[channel] = start[channel]
                    + _changes[part][channel] * t * t * (3 - 2 * t)
                    + before[channel] * time * t * (1 - t) * (1 - t)
                    - after[channel] * time * t * t * (1 - t);
            }

            const double SteepestPitch = 89 * Math.PI / 180;
            return new CameraPathPoint(
                values[0],
                values[1],
                values[2],
                Math.IEEERemainder(values[3], Math.Tau),
                Math.Clamp(values[4], -SteepestPitch, SteepestPitch),
                Math.Clamp(values[5], WorldCamera.MinimumFieldOfView, WorldCamera.MaximumFieldOfView),
                seconds);
        }

        private static double[] Values(CameraPathPoint point) => [point.X, point.Y, point.Z, point.Yaw, point.Pitch, point.FieldOfView];

        /// <summary>How fast each value changes at a place; nothing at the ends, and nothing for what stands still before or after.</summary>
        private double[] SlopeAt(int index)
        {
            var slopes = new double[Channels];
            if (IsLoop == false && (index == 0 || index == _points.Length - 1))
            {
                return slopes;
            }

            var before = (index + _times.Length - 1) % _times.Length;
            var after = index % _times.Length;
            Fill(0, 3);
            Fill(3, 2);
            Fill(5, 1);
            return slopes;

            void Fill(int first, int count)
            {
                const double Still = 0.0001;
                var range = Enumerable.Range(first, count);
                if (range.All(channel => Math.Abs(_changes[before][channel]) < Still) || range.All(channel => Math.Abs(_changes[after][channel]) < Still))
                {
                    return;
                }

                foreach (var channel in range)
                {
                    slopes[channel] = ((_changes[before][channel] / _times[before] * _times[after]) + (_changes[after][channel] / _times[after] * _times[before]))
                        / (_times[before] + _times[after]);
                }
            }
        }
    }
}
