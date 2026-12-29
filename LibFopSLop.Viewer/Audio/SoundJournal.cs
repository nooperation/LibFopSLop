using System.Numerics;

namespace LibFopSLop.Avalonia.Audio
{
    /// <summary>A sound the user wants to hear quieter or not at all, with where it was first heard, since sounds have no names.</summary>
    /// <param name="Percent">How loud it still is; 0 is silent.</param>
    public sealed record SilencedSound(Guid Id, string Source, int Percent = 0);

    /// <summary>What was heard around the user: one entry for each sound of each source, the newest <see cref="Capacity"/> of them.</summary>
    public sealed class SoundJournal
    {
        public const int Capacity = 200;

        private readonly Dictionary<(Guid Source, Guid Sound), Entry> _entries = [];

        public int Count => _entries.Count;

        /// <summary>The sources in the order they were first heard, the latest first, so a list does not jump about.</summary>
        public IReadOnlyList<Entry> Entries => [.. _entries.Values.OrderByDescending(static entry => entry.Order)];

        private long _order;

        public Entry Hear(Guid sourceId, Guid soundId, Guid ownerId, ulong regionHandle, Vector3 position, bool loops, DateTimeOffset now)
        {
            if (_entries.TryGetValue((sourceId, soundId), out var entry) == false)
            {
                if (_entries.Count >= Capacity)
                {
                    var oldest = _entries.Values.MinBy(static candidate => candidate.LastHeard)!;
                    _entries.Remove((oldest.SourceId, oldest.SoundId));
                }

                entry = new Entry(sourceId, soundId, ++_order);
                _entries.Add((sourceId, soundId), entry);
            }

            entry.OwnerId = ownerId;
            entry.RegionHandle = regionHandle;
            entry.Position = position;
            entry.Loops = loops;
            entry.LastHeard = now;
            entry.Times++;
            return entry;
        }

        public void Clear()
        {
            _entries.Clear();
        }

        public sealed class Entry(Guid sourceId, Guid soundId, long order)
        {
            /// <summary>The object, or the avatar for a gesture.</summary>
            public Guid SourceId { get; } = sourceId;

            public Guid SoundId { get; } = soundId;

            public long Order { get; } = order;

            public Guid OwnerId { get; set; }

            public ulong RegionHandle { get; set; }

            /// <summary>In its region, where it was last heard.</summary>
            public Vector3 Position { get; set; }

            public bool Loops { get; set; }

            public DateTimeOffset LastHeard { get; set; }

            public int Times { get; set; }

            /// <summary>The source is an avatar: a gesture, or a sound of the viewer it is worn in.</summary>
            public bool IsAvatar => SourceId == OwnerId;
        }
    }
}
