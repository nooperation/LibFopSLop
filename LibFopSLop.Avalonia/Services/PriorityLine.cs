namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// A few places, and a line before them in which whoever matters most at that moment goes next: the priority is read when a place
    /// gets free, not when the wait begins. Lower goes first, then who came first.
    /// </summary>
    public sealed class PriorityLine(int places)
    {
        private readonly Lock _gate = new();
        private readonly List<(Func<int> Priority, TaskCompletionSource Turn)> _waiting = [];
        private int _free = places;

        public int Waiting
        {
            get
            {
                lock (_gate)
                {
                    return _waiting.Count;
                }
            }
        }

        /// <summary>Every wait that ended needs one <see cref="Leave"/>.</summary>
        public Task EnterAsync(Func<int> priority)
        {
            lock (_gate)
            {
                if (_free > 0)
                {
                    _free--;
                    return Task.CompletedTask;
                }

                var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiting.Add((priority, turn));
                return turn.Task;
            }
        }

        public void Leave()
        {
            TaskCompletionSource turn;
            lock (_gate)
            {
                if (_waiting.Count == 0)
                {
                    _free++;
                    return;
                }

                var next = 0;
                var best = int.MaxValue;
                for (var index = 0; index < _waiting.Count; index++)
                {
                    var priority = _waiting[index].Priority();
                    if (priority < best)
                    {
                        best = priority;
                        next = index;
                    }
                }

                turn = _waiting[next].Turn;
                _waiting.RemoveAt(next);
            }

            turn.SetResult();
        }
    }
}
