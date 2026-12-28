using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Which objects the once-a-second detail scan can pass over. An object out of range by 100 m cannot come into
    /// range before the camera has travelled 100 m, so it is left alone until then, without a look at the object
    /// itself: in a region of 15,000 objects of which lite mode draws a tenth, reading them all was the scan.
    /// <para>
    /// An object is known by its instance: whatever changes one (a move, a new shape or texture) makes a new instance,
    /// and that is awake. The parts of an object that moved keep theirs, so they wake with their parent. UI thread only.
    /// </para>
    /// </summary>
    internal sealed class WorldFarObjectSleep
    {
        /// <summary>A sleeping object is looked at again after this many passes at the latest, and at most twice as many.</summary>
        internal const int MaximumPasses = 16;

        // How far to look for an object after others left the list before it
        private const int ResyncSteps = 64;

        private readonly record struct Slot(WorldSceneObject WorldObject, uint ParentLocalId, double WakeAt, int WakePass);

        private List<Slot> _known = [];
        private List<Slot> _next = [];
        private HashSet<uint> _changed = [];
        private HashSet<uint> _changedBefore = [];
        private int _cursor;
        private int _pass;
        private long _generation = -1;
        private float _range = float.NaN;
        private Vector3 _camera;
        private double _travelled;

        /// <summary>Objects passed over in the last or current pass.</summary>
        public int Sleeping { get; private set; }

        /// <summary>Forgets everything, so that nothing sleeps in the next pass.</summary>
        public void Clear()
        {
            _known.Clear();
            _next.Clear();
            _changed.Clear();
            _changedBefore.Clear();
            _cursor = 0;
            _generation = -1;
            Sleeping = 0;
        }

        /// <summary>Starts a pass over the objects of a scene, seen from <paramref name="camera"/>.</summary>
        public void Begin(long generation, float range, Vector3 camera)
        {
            if (generation != _generation || range != _range)
            {
                Clear();
                _generation = generation;
                _range = range;
            }
            else
            {
                (_known, _next) = (_next, _known);
                (_changedBefore, _changed) = (_changed, _changedBefore);
                _travelled += Vector3.Distance(camera, _camera);
            }

            _next.Clear();
            _changed.Clear();
            _camera = camera;
            _cursor = 0;
            _pass++;
            Sleeping = 0;
        }

        /// <summary>Whether the pass can go on to the next object. Every object of the list is asked for once, in order.</summary>
        public bool IsAsleep(WorldSceneObject worldObject)
        {
            if (TryFind(worldObject, out var slot) == false)
            {
                // New, or changed. Its parts did not get a new instance
                _changed.Add(worldObject.LocalId);
                return false;
            }

            if (slot.WakePass <= _pass
                || _travelled >= slot.WakeAt
                || (slot.ParentLocalId != 0 && (_changed.Contains(slot.ParentLocalId) || _changedBefore.Contains(slot.ParentLocalId))))
            {
                return false;
            }

            _next.Add(slot);
            Sleeping++;
            return true;
        }

        /// <summary>
        /// Records an object that was looked at. <paramref name="beyond"/> is how far out of range it is; an object that
        /// must be looked at in every pass has none.
        /// </summary>
        public void Record(WorldSceneObject worldObject, float beyond)
        {
            var sleeps = float.IsFinite(beyond) && beyond > 0;
            // Spread by id, or all that fell asleep in the first pass would wake in the same one
            var wakePass = sleeps ? _pass + MaximumPasses + (int)(worldObject.LocalId % MaximumPasses) : 0;
            _next.Add(new Slot(worldObject, worldObject.ParentLocalId, sleeps ? _travelled + beyond : 0, wakePass));
        }

        // The list keeps its order, but an object that left it moves all later ones forward
        private bool TryFind(WorldSceneObject worldObject, out Slot slot)
        {
            var end = Math.Min(_known.Count, _cursor + ResyncSteps);
            for (var index = _cursor; index < end; index++)
            {
                if (ReferenceEquals(_known[index].WorldObject, worldObject))
                {
                    slot = _known[index];
                    _cursor = index + 1;
                    return true;
                }
            }

            slot = default;
            // A changed object is still at its place, under its old instance
            if (_cursor < _known.Count && _known[_cursor].WorldObject.Id == worldObject.Id)
            {
                _cursor++;
            }

            return false;
        }
    }
}
