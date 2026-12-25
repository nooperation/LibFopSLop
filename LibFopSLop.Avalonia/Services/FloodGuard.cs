using System;
using System.Collections.Generic;

namespace LibFopSLop.Avalonia.Services
{
    public enum FloodKind
    {
        /// <summary>Lines objects say or send, counted per owner.</summary>
        ObjectChat,

        /// <summary>Instant messages of one resident.</summary>
        Message,

        /// <summary>What opens a window: dialogs, permission questions, web pages, offers, invitations.</summary>
        Request,
    }

    /// <summary>
    /// Finds out when one person, or the objects of one person, send more than anyone could want to read. From then on
    /// their messages are to be hidden until they send far less. The limits are well above lists, vendors and quick
    /// talkers; the official viewer has such a limit only for items (<c>OFFER_THROTTLE_MAX_COUNT</c>, five in ten seconds,
    /// llviewermessage.cpp).
    /// </summary>
    public sealed class FloodGuard
    {
        private readonly Dictionary<(Guid Source, FloodKind Kind), Track> _tracks = [];

        public enum Verdict
        {
            Show,

            /// <summary>Hide it, and say that hiding has begun.</summary>
            HideFirst,
            Hide,
        }

        public readonly record struct Ended(Guid Source, FloodKind Kind, string Name, int Hidden);

        public static (int Count, TimeSpan Time) LimitOf(FloodKind kind) => kind switch
        {
            FloodKind.ObjectChat => (30, TimeSpan.FromSeconds(5)),
            FloodKind.Message => (12, TimeSpan.FromSeconds(5)),
            _ => (5, TimeSpan.FromSeconds(10)),
        };

        public Verdict Check(DateTimeOffset now, Guid source, string name, FloodKind kind)
        {
            if (source == Guid.Empty)
            {
                return Verdict.Show;
            }

            var (count, time) = LimitOf(kind);
            if (_tracks.TryGetValue((source, kind), out var track) == false)
            {
                track = new Track();
                _tracks.Add((source, kind), track);
            }

            track.Name = name;
            track.Forget(now - time);
            track.Times.Enqueue(now);
            if (track.Times.Count > count * 2)
            {
                // Enough to know; a heavy flood does not fill the memory
                track.Times.Dequeue();
            }

            if (track.IsHiding)
            {
                track.Hidden++;
                return Verdict.Hide;
            }

            if (track.Times.Count <= count)
            {
                return Verdict.Show;
            }

            track.IsHiding = true;
            track.Hidden = 1;
            return Verdict.HideFirst;
        }

        /// <summary>The floods that are over: less than half of the limit is left. Called about once a second.</summary>
        public IReadOnlyList<Ended> TakeEnded(DateTimeOffset now)
        {
            if (_tracks.Count == 0)
            {
                return [];
            }

            List<Ended>? ended = null;
            List<(Guid, FloodKind)>? idle = null;
            foreach (var (key, track) in _tracks)
            {
                var (count, time) = LimitOf(key.Kind);
                track.Forget(now - time);
                if (track.IsHiding && track.Times.Count < count / 2)
                {
                    (ended ??= []).Add(new Ended(key.Source, key.Kind, track.Name, track.Hidden));
                    track.IsHiding = false;
                }

                if (track.IsHiding == false && track.Times.Count == 0)
                {
                    (idle ??= []).Add(key);
                }
            }

            foreach (var key in idle ?? [])
            {
                _tracks.Remove(key);
            }

            return ended ?? [];
        }

        public void Reset() => _tracks.Clear();

        private sealed class Track
        {
            public Queue<DateTimeOffset> Times { get; } = new();

            public string Name { get; set; } = string.Empty;

            public bool IsHiding { get; set; }

            public int Hidden { get; set; }

            public void Forget(DateTimeOffset before)
            {
                while (Times.TryPeek(out var oldest) && oldest <= before)
                {
                    Times.Dequeue();
                }
            }
        }
    }
}
