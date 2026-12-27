using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Which questions for permissions have a window. Those of one's own objects always do; of other people's objects one at a time,
    /// so that a place full of asking objects does not cover the screen.
    /// </summary>
    internal sealed class ScriptQuestionQueue
    {
        private readonly HashSet<Guid> _shown = [];
        private readonly List<ScriptPermissionRequest> _waiting = [];

        public int WaitingCount => _waiting.Count;

        /// <returns>Whether the question gets its window now.</returns>
        public bool Add(ScriptPermissionRequest request, bool isOwn)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (isOwn)
            {
                return true;
            }

            if (_shown.Count == 0)
            {
                _shown.Add(request.Id);
                return true;
            }

            _waiting.Add(request);
            return false;
        }

        /// <summary>The question was answered, ran out or was dropped.</summary>
        public void Remove(Guid requestId)
        {
            _shown.Remove(requestId);
            _waiting.RemoveAll(request => request.Id == requestId);
        }

        /// <summary>
        /// The next question to show, when no other is: the newest, as that is the likeliest to come from what one just touched.
        /// </summary>
        public ScriptPermissionRequest? TakeNext()
        {
            if (_shown.Count > 0 || _waiting.Count == 0)
            {
                return null;
            }

            var next = _waiting[^1];
            _waiting.RemoveAt(_waiting.Count - 1);
            _shown.Add(next.Id);
            return next;
        }

        /// <summary>Takes out all that wait, to show or to answer them.</summary>
        public IReadOnlyList<ScriptPermissionRequest> TakeAll(bool toShow)
        {
            ScriptPermissionRequest[] all = [.. _waiting];
            _waiting.Clear();
            if (toShow)
            {
                _shown.UnionWith(all.Select(static request => request.Id));
            }

            return all;
        }
    }
}
