using System.Globalization;
using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>LLIMModel::LLIMSession::SType values as the official conversation.log stores them.</summary>
    public enum ConversationLogType
    {
        Direct = 0,
        Group = 1,
        AdHoc = 2,
    }

    /// <summary>One row of the conversation log (LLConversation, llconversationlog.h:42-110).</summary>
    public sealed record ConversationLogEntry(
        long Time,
        ConversationLogType Type,
        bool HasOfflineMessages,
        string Name,
        Guid ParticipantId,
        Guid SessionId,
        string HistoryFileName)
    {
        public DateTimeOffset LocalTime => DateTimeOffset.FromUnixTimeSeconds(Time).ToLocalTime();
    }

    /// <summary>
    /// CL2: the list of past conversations (LLConversationLog, llconversationlog.cpp). One row per IM, group or
    /// conference session, created when the session first logs a message and advanced on every later one; written
    /// to "conversation.log" beside the transcripts in the official line format, so a file copied from the official
    /// viewer reads back. Non-direct rows older than 30 days are purged on load (CHUI-325); direct rows are kept.
    /// Writes are debounced and done off the UI thread: a busy group chat changes the row on every line.
    /// </summary>
    public sealed class ConversationLog
    {
        public const string FileName = "conversation.log";

        /// <summary>CONVERSATION_LIFETIME (llconversationlog.cpp:37).</summary>
        public const int LifetimeDays = 30;

        private readonly object _gate = new();
        private readonly List<ConversationLogEntry> _entries = [];
        private long _revision;

        public long Revision => Interlocked.Read(ref _revision);

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _entries.Count;
                }
            }
        }

        /// <summary>The P2P IM session id: LLIMMgr::computeSessionID, agent id XOR the other participant.</summary>
        public static Guid DirectSessionId(Guid agentId, Guid otherId)
        {
            if (agentId == otherId)
            {
                return otherId;
            }

            Span<byte> left = stackalloc byte[16];
            Span<byte> right = stackalloc byte[16];
            agentId.TryWriteBytes(left);
            otherId.TryWriteBytes(right);
            for (var index = 0; index < 16; index++)
            {
                left[index] ^= right[index];
            }

            return new Guid(left);
        }

        /// <summary>LLConversationLog::saveToFile's line (llconversationlog.cpp:588-598).</summary>
        public static string FormatLine(ConversationLogEntry entry)
        {
            var adHoc = entry.Type == ConversationLogType.AdHoc;
            var name = adHoc ? entry.Name : Uri.EscapeDataString(entry.Name);
            var history = adHoc ? entry.HistoryFileName : Uri.EscapeDataString(entry.HistoryFileName);
            return string.Create(CultureInfo.InvariantCulture,
                $"[{entry.Time}] {(int)entry.Type} 0 {(entry.HasOfflineMessages ? 1 : 0)} {name}| {entry.ParticipantId:D} {entry.SessionId:D} {history}|");
        }

        /// <summary>LLConversationLog::loadFromFile's sscanf "[%lld] %d %d %d %[^|]| %s %s %[^|]|".</summary>
        public static bool TryParseLine(string line, out ConversationLogEntry entry)
        {
            entry = null!;
            var span = line.AsSpan().TrimEnd("\r\n");
            if (span.Length < 4 || span[0] != '[')
            {
                return false;
            }

            var close = span.IndexOf(']');
            if (close < 0 || long.TryParse(span[1..close], NumberStyles.Integer, CultureInfo.InvariantCulture, out var time) == false)
            {
                return false;
            }

            var rest = span[(close + 1)..].TrimStart();
            if (TryTakeInt(ref rest, out var type) == false
                || TryTakeInt(ref rest, out _) == false
                || TryTakeInt(ref rest, out var offline) == false)
            {
                return false;
            }

            var nameEnd = rest.IndexOf('|');
            if (nameEnd < 0)
            {
                return false;
            }

            var name = rest[..nameEnd].ToString();
            rest = rest[(nameEnd + 1)..].TrimStart();
            if (TryTakeToken(ref rest, out var participant) == false
                || TryTakeToken(ref rest, out var session) == false
                || Guid.TryParse(participant, out var participantId) == false
                || Guid.TryParse(session, out var sessionId) == false)
            {
                return false;
            }

            var historyEnd = rest.IndexOf('|');
            var history = (historyEnd < 0 ? rest : rest[..historyEnd]).ToString();
            var conversationType = (ConversationLogType)type;
            if (conversationType != ConversationLogType.AdHoc)
            {
                name = Uri.UnescapeDataString(name);
                history = Uri.UnescapeDataString(history);
            }

            entry = new ConversationLogEntry(time, conversationType, offline != 0, name, participantId, sessionId, history);
            return true;
        }

        private static bool TryTakeInt(ref ReadOnlySpan<char> rest, out int value)
        {
            value = 0;
            return TryTakeToken(ref rest, out var token)
                && int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryTakeToken(ref ReadOnlySpan<char> rest, out ReadOnlySpan<char> token)
        {
            rest = rest.TrimStart();
            var end = rest.IndexOf(' ');
            if (end <= 0)
            {
                token = default;
                return false;
            }

            token = rest[..end];
            rest = rest[(end + 1)..];
            return true;
        }

        /// <summary>Replaces the rows with the file's; returns true when stale rows were purged (rewrite the file).</summary>
        public bool Load(IEnumerable<string> lines, long nowUnix)
        {
            var purged = false;
            lock (_gate)
            {
                _entries.Clear();
                foreach (var line in lines)
                {
                    if (TryParseLine(line, out var entry) == false)
                    {
                        continue;
                    }

                    if (entry.Type != ConversationLogType.Direct && IsOlderThan(entry.Time, nowUnix, LifetimeDays))
                    {
                        purged = true;
                        continue;
                    }

                    _entries.Add(entry);
                }

                Interlocked.Increment(ref _revision);
            }

            return purged;
        }

        /// <summary>LLConversation::isOlderThan: age in whole days greater than the lifetime.</summary>
        public static bool IsOlderThan(long time, long nowUnix, int days)
        {
            return (nowUnix - time) / 86400 > days;
        }

        /// <summary>
        /// LLConversationLog::logConversation: creates the session's row or advances its time (and updates the name
        /// when it was resolved since). Returns true when anything changed.
        /// </summary>
        public bool Touch(ConversationLogType type, Guid sessionId, Guid participantId, string name, string historyFileName, long nowUnix, bool hasOfflineMessages = false)
        {
            lock (_gate)
            {
                for (var index = 0; index < _entries.Count; index++)
                {
                    var existing = _entries[index];
                    if (existing.SessionId != sessionId)
                    {
                        continue;
                    }

                    var updated = existing with
                    {
                        Time = Math.Max(existing.Time, nowUnix),
                        Name = string.IsNullOrWhiteSpace(name) ? existing.Name : name,
                        HistoryFileName = string.IsNullOrWhiteSpace(historyFileName) ? existing.HistoryFileName : historyFileName,
                        HasOfflineMessages = existing.HasOfflineMessages || hasOfflineMessages,
                    };
                    if (updated == existing)
                    {
                        return false;
                    }

                    _entries[index] = updated;
                    Interlocked.Increment(ref _revision);
                    return true;
                }

                _entries.Add(new ConversationLogEntry(nowUnix, type, hasOfflineMessages, name, participantId, sessionId, historyFileName));
                Interlocked.Increment(ref _revision);
                return true;
            }
        }

        /// <summary>LLConversation::onIMFloaterShown: opening the conversation clears the unread-offline mark.</summary>
        public bool ClearOfflineMessages(Guid sessionId)
        {
            lock (_gate)
            {
                var index = _entries.FindIndex(entry => entry.SessionId == sessionId);
                if (index < 0 || _entries[index].HasOfflineMessages == false)
                {
                    return false;
                }

                _entries[index] = _entries[index] with { HasOfflineMessages = false };
                Interlocked.Increment(ref _revision);
                return true;
            }
        }

        public bool Remove(Guid sessionId)
        {
            lock (_gate)
            {
                if (_entries.RemoveAll(entry => entry.SessionId == sessionId) == 0)
                {
                    return false;
                }

                Interlocked.Increment(ref _revision);
                return true;
            }
        }

        /// <summary>Removes the rows <paramref name="isGone"/> names; false when there was none.</summary>
        public bool RemoveWhere(Predicate<ConversationLogEntry> isGone)
        {
            lock (_gate)
            {
                if (_entries.RemoveAll(isGone) == 0)
                {
                    return false;
                }

                Interlocked.Increment(ref _revision);
                return true;
            }
        }

        /// <summary>The same in a file no signed-in account has open.</summary>
        public static void RemoveFromFile(string path, Predicate<ConversationLogEntry> isGone)
        {
            if (File.Exists(path) == false)
            {
                return;
            }

            var log = new ConversationLog();
            log.Load(File.ReadLines(path), TrueTime.UtcNow.ToUnixTimeSeconds());
            if (log.RemoveWhere(isGone))
            {
                OwnFiles.Replace(path, log.Serialize());
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _entries.Clear();
                Interlocked.Increment(ref _revision);
            }
        }

        /// <summary>Rows newest first (the floater's default sort by date).</summary>
        public List<ConversationLogEntry> Snapshot()
        {
            lock (_gate)
            {
                var rows = new List<ConversationLogEntry>(_entries);
                rows.Sort(static (left, right) => right.Time.CompareTo(left.Time));
                return rows;
            }
        }

        /// <summary>The file text in insertion order, as saveToFile writes it.</summary>
        public string Serialize()
        {
            lock (_gate)
            {
                var builder = new StringBuilder(_entries.Count * 128);
                foreach (var entry in _entries)
                {
                    builder.Append(FormatLine(entry)).Append('\n');
                }

                return builder.ToString();
            }
        }
    }
}
