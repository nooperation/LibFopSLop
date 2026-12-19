namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The single-folder view's root and history, as in LLInventorySingleFolderPanel (llinventorypanel.cpp:2692-2746):
    /// changing the root pushes the old one on the back stack, back and forward move the current root between the two
    /// stacks, and a stack is only usable when its top differs from the current root. Changing the root does not clear
    /// the forward stack, matching the official panel.
    /// </summary>
    public sealed class InventoryFolderNavigation
    {
        private readonly List<Guid> _backward = [];
        private readonly List<Guid> _forward = [];

        public Guid Current { get; private set; }

        public IReadOnlyList<Guid> Backward => _backward;

        public IReadOnlyList<Guid> Forward => _forward;

        public bool CanGoBack => _backward.Count > 0 && _backward[^1] != Current;

        public bool CanGoForward => _forward.Count > 0 && _forward[^1] != Current;

        /// <summary>changeFolderRoot: returns false when the root is already <paramref name="folderId"/>.</summary>
        public bool ChangeRoot(Guid folderId)
        {
            if (Current == folderId)
            {
                return false;
            }

            if (Current != Guid.Empty)
            {
                _backward.Add(Current);
            }

            Current = folderId;
            return true;
        }

        /// <summary>onBackwardFolder.</summary>
        public bool GoBack()
        {
            if (CanGoBack == false)
            {
                return false;
            }

            _forward.Add(Current);
            Current = _backward[^1];
            _backward.RemoveAt(_backward.Count - 1);
            return true;
        }

        /// <summary>onForwardFolder.</summary>
        public bool GoForward()
        {
            if (CanGoForward == false)
            {
                return false;
            }

            _backward.Add(Current);
            Current = _forward[^1];
            _forward.RemoveAt(_forward.Count - 1);
            return true;
        }

        /// <summary>clearNavigationHistory.</summary>
        public void ClearHistory()
        {
            _backward.Clear();
            _forward.Clear();
        }

        /// <summary>Drops a folder that no longer exists from both stacks (a purge or a move out of reach).</summary>
        public void Forget(Guid folderId)
        {
            _backward.RemoveAll(id => id == folderId);
            _forward.RemoveAll(id => id == folderId);
        }
    }
}
