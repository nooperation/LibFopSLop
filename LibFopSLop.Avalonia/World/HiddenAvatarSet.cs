using System.Collections;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Who is drawn in the world besides yourself and the residents you blocked.</summary>
    public enum ShownPeople
    {
        Everybody,
        Friends,
        Nobody,
    }

    /// <summary>
    /// The residents that are not drawn: those on the block list, and with <see cref="ShownPeople.Friends"/> or
    /// <see cref="ShownPeople.Nobody"/> everybody else too, also those who arrive later. Read by the build threads, so never changed.
    /// </summary>
    public sealed class HiddenAvatarSet : IReadOnlySet<Guid>, IEquatable<HiddenAvatarSet>
    {
        private readonly HashSet<Guid> _blocked;
        private readonly HashSet<Guid> _friends;
        private readonly Guid _selfId;

        public HiddenAvatarSet(IEnumerable<Guid> blocked, ShownPeople shown, IEnumerable<Guid> friends, Guid selfId)
        {
            _blocked = [.. blocked];
            Shown = shown;
            _friends = shown == ShownPeople.Friends ? [.. friends] : [];
            _selfId = shown == ShownPeople.Everybody ? Guid.Empty : selfId;
        }

        public static HiddenAvatarSet Empty { get; } = new([], ShownPeople.Everybody, [], Guid.Empty);

        public ShownPeople Shown { get; }

        public IReadOnlySet<Guid> Blocked => _blocked;

        /// <summary>Above zero when somebody may be hidden; who they all are is not known.</summary>
        public int Count => _blocked.Count + (Shown == ShownPeople.Everybody ? 0 : 1);

        public bool Contains(Guid item) => _blocked.Contains(item) || Shown switch
        {
            ShownPeople.Friends => item != _selfId && _friends.Contains(item) == false,
            ShownPeople.Nobody => item != _selfId,
            _ => false,
        };

        public bool Equals(HiddenAvatarSet? other) => other is not null && Shown == other.Shown && _selfId == other._selfId
            && _blocked.SetEquals(other._blocked) && _friends.SetEquals(other._friends);

        public override bool Equals(object? obj) => Equals(obj as HiddenAvatarSet);

        public override int GetHashCode() => HashCode.Combine(Shown, _blocked.Count, _friends.Count);

        /// <summary>The blocked residents only.</summary>
        public IEnumerator<Guid> GetEnumerator() => _blocked.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public bool IsProperSubsetOf(IEnumerable<Guid> other) => throw new NotSupportedException();

        public bool IsProperSupersetOf(IEnumerable<Guid> other) => throw new NotSupportedException();

        public bool IsSubsetOf(IEnumerable<Guid> other) => throw new NotSupportedException();

        public bool IsSupersetOf(IEnumerable<Guid> other) => throw new NotSupportedException();

        public bool Overlaps(IEnumerable<Guid> other) => throw new NotSupportedException();

        public bool SetEquals(IEnumerable<Guid> other) => throw new NotSupportedException();
    }
}
