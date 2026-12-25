namespace LibFopSLop.Client
{
    /// <summary>
    /// The order of the parts of linked objects, which decides their link numbers. No message carries it. Measured with
    /// llGetLinkKey: a simulator numbers the prims of an object it creates (rezzed, duplicated) by rising local id in link
    /// order, but linking keeps the local ids of the parts. New parts come first then, in the order they were given and
    /// each followed by its own parts, and the older ones after them. So what this session links is remembered.
    /// </summary>
    internal sealed class LinkOrder
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, Guid[]> _childrenByRoot = [];

        /// <summary>Puts the children of a root, given by rising local id, in link order.</summary>
        public Guid[] Sort(Guid rootId, IReadOnlyList<Guid> children)
        {
            Guid[]? known;
            lock (_gate)
            {
                _childrenByRoot.TryGetValue(rootId, out known);
            }

            if (known is null)
            {
                return [.. children];
            }

            var present = children.ToHashSet();
            // Someone else linked what is not known here, and new parts come first
            return [.. children.Except(known), .. known.Where(present.Contains)];
        }

        /// <summary>Roots were linked to the first one. <paramref name="childrenBefore"/> are the sorted children each had.</summary>
        public void Linked(IReadOnlyList<Guid> roots, IReadOnlyList<Guid[]> childrenBefore)
        {
            var order = new List<Guid>();
            for (var index = 1; index < roots.Count; index++)
            {
                order.Add(roots[index]);
                order.AddRange(childrenBefore[index]);
            }

            order.AddRange(childrenBefore[0]);
            lock (_gate)
            {
                foreach (var root in roots)
                {
                    _childrenByRoot.Remove(root);
                }

                _childrenByRoot[roots[0]] = [.. order];
            }
        }

        /// <summary>A root left its object: the next part is the root of what is still linked.</summary>
        public void RootUnlinked(Guid rootId, IReadOnlyList<Guid> remaining)
        {
            lock (_gate)
            {
                _childrenByRoot.Remove(rootId);
                if (remaining.Count > 1)
                {
                    _childrenByRoot[remaining[0]] = [.. remaining.Skip(1)];
                }
            }
        }
    }
}
