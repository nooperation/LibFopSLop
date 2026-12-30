using Avalonia;

namespace LibFopSLop.Avalonia.Input
{
    /// <summary>What the fingers did since the last report, in the coordinates they were given in.</summary>
    /// <param name="Fingers">0 when there is nothing to do.</param>
    /// <param name="Spread">How much further apart two fingers are now; 1 when not at all.</param>
    internal readonly record struct TouchMotion(int Fingers, Vector Delta, double Spread);

    /// <summary>
    /// Tells taps, holds, drags and pinches apart. A finger on the world means nothing until it is lifted, moved or held:
    /// a press that acted at once, as that of a mouse does, would touch whatever a drag happens to begin on.
    /// </summary>
    internal sealed class TouchGestures
    {
        /// <summary>A finger that moves less than this still taps.</summary>
        public const double Slop = 10;

        public static readonly TimeSpan HoldTime = TimeSpan.FromMilliseconds(500);

        // Two at most; more fingers are not looked at
        private readonly List<(int Id, Point Position)> _fingers = [];
        private bool _mayBeTap;
        private bool _isSpent;

        /// <summary>Whether a single finger lies still: a tap when it is lifted, a hold when it stays.</summary>
        public bool MayBeTap => _mayBeTap;

        public bool HasFingers => _fingers.Count > 0;

        /// <summary>The place between two fingers, or that of the only one.</summary>
        public Point Centre => _fingers.Count switch
        {
            0 => default,
            1 => _fingers[0].Position,
            _ => Pair().Centre,
        };

        public void Press(int id, Point position)
        {
            if (_fingers.Count == 2 || Find(id) >= 0)
            {
                return;
            }

            _fingers.Add((id, position));
            _mayBeTap = _fingers.Count == 1;
        }

        public TouchMotion Move(int id, Point position)
        {
            var index = Find(id);
            if (index < 0 || _isSpent)
            {
                return default;
            }

            if (_mayBeTap)
            {
                if (Distance(_fingers[0].Position, position) <= Slop)
                {
                    return default;
                }

                // Begins here and not where the finger came down, or the view would jump by the slop
                _mayBeTap = false;
                _fingers[0] = (id, position);
                return default;
            }

            if (_fingers.Count == 1)
            {
                var delta = position - _fingers[0].Position;
                _fingers[0] = (id, position);
                return new TouchMotion(1, delta, 1);
            }

            var (centre, distance) = Pair();
            _fingers[index] = (id, position);
            var (newCentre, newDistance) = Pair();
            return new TouchMotion(2, newCentre - centre, distance > 1 && newDistance > 1 ? newDistance / distance : 1);
        }

        /// <summary>Where the tap was, when lifting this finger made one.</summary>
        public Point? Release(int id)
        {
            var index = Find(id);
            if (index < 0)
            {
                return null;
            }

            var tap = _mayBeTap ? _fingers[index].Position : (Point?)null;
            Forget(index);
            return tap;
        }

        /// <summary>The finger was taken away by something else: no tap.</summary>
        public void Cancel(int id)
        {
            if (Find(id) is >= 0 and var index)
            {
                Forget(index);
            }
        }

        /// <summary>The time for a hold is over: where it was, or null when the finger moved meanwhile. The finger does nothing more.</summary>
        public Point? Hold()
        {
            if (_mayBeTap == false)
            {
                return null;
            }

            _mayBeTap = false;
            _isSpent = true;
            return _fingers[0].Position;
        }

        private void Forget(int index)
        {
            _fingers.RemoveAt(index);
            _mayBeTap = false;
            _isSpent &= _fingers.Count > 0;
        }

        private int Find(int id) => _fingers.FindIndex(finger => finger.Id == id);

        private (Point Centre, double Distance) Pair()
        {
            var (a, b) = (_fingers[0].Position, _fingers[1].Position);
            return (new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2), Distance(a, b));
        }

        private static double Distance(Point a, Point b) => new Vector(a.X - b.X, a.Y - b.Y).Length;
    }
}
