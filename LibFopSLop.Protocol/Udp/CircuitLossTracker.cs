namespace LibFopSLop.Protocol.Udp
{
    /// <summary>
    /// Inbound packet-loss accounting as <c>LLCircuitData::checkPacketInID</c> does it (llcircuit.cpp:716-830): a
    /// sequence gap marks the skipped ids "potentially lost", a late arrival recovers one, and ids still missing after
    /// min(5 s, averaged ping × 16) count as lost (<c>LL_LOST_TIMEOUT_FACTOR</c>, <c>LL_MAX_LOST_TIMEOUT</c>,
    /// message.h:196-197; expiry runs with each ping, llcircuit.cpp:1049-1075). Not thread-safe; the circuit owns it.
    /// </summary>
    public sealed class CircuitLossTracker
    {
        private const uint SequenceMask = 0x00FF_FFFF;
        private const uint HalfRange = 0x0080_0000;
        // Bounds one gap walk so a corrupt or wrapped id cannot mark millions of ids.
        private const int MaximumGap = 1024;
        private static readonly TimeSpan s_maximumLostTimeout = TimeSpan.FromSeconds(5);
        private const double LostTimeoutFactor = 16;

        private readonly Dictionary<uint, TimeSpan> _potentiallyLost = [];
        private uint _expected;

        public long PacketsIn { get; private set; }

        public long PacketsLost { get; private set; }

        /// <summary>Ids currently waiting to arrive late or be counted lost.</summary>
        public int PotentiallyLost => _potentiallyLost.Count;

        /// <summary>Records one decoded inbound packet; <paramref name="resent"/> is the RESENT flag.</summary>
        public void Observe(uint sequence, bool resent, TimeSpan now)
        {
            sequence &= SequenceMask;
            if (PacketsIn++ == 0)
            {
                _expected = (sequence + 1) & SequenceMask;
                return;
            }

            if (sequence == _expected)
            {
                _expected = (_expected + 1) & SequenceMask;
                return;
            }

            if (_potentiallyLost.Remove(sequence) || resent)
            {
                // A late arrival, or a reliable resend (the official does not "freak out" over those).
                return;
            }

            var ahead = (sequence - _expected) & SequenceMask;
            if (ahead >= HalfRange)
            {
                // Older than expected and not awaited: a duplicate or very late packet.
                return;
            }

            var walk = (int)Math.Min(ahead, MaximumGap);
            for (var offset = 0; offset < walk; offset++)
            {
                _potentiallyLost.TryAdd((_expected + (uint)offset) & SequenceMask, now);
            }

            _expected = (sequence + 1) & SequenceMask;
        }

        /// <summary>Counts ids older than the lost timeout as lost.</summary>
        public void Expire(TimeSpan now, TimeSpan averagedPing)
        {
            if (_potentiallyLost.Count == 0)
            {
                return;
            }

            var timeout = TimeSpan.FromTicks(Math.Min(s_maximumLostTimeout.Ticks, (long)(averagedPing.Ticks * LostTimeoutFactor)));
            List<uint>? expired = null;
            foreach (var (sequence, markedAt) in _potentiallyLost)
            {
                if (now - markedAt > timeout)
                {
                    (expired ??= []).Add(sequence);
                }
            }

            if (expired is null)
            {
                return;
            }

            foreach (var sequence in expired)
            {
                _potentiallyLost.Remove(sequence);
            }

            PacketsLost += expired.Count;
        }
    }
}
