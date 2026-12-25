using System.Diagnostics;
using System.Globalization;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>When friends were last online, kept in the account's folder.</summary>
    public sealed partial class MainViewModel
    {
        // What a crash can lose
        private static readonly TimeSpan s_lastSeenInterval = TimeSpan.FromMinutes(5);
        private readonly LastSeenLog _lastSeen = new();
        private string? _lastSeenPath;
        private long _lastSeenNotedAt;
        private Task _lastSeenWrite = Task.CompletedTask;

        /// <summary>"today at 14:05", or nothing when this viewer never saw the friend online.</summary>
        internal string LastSeenText(Guid agentId)
        {
            return _lastSeen.Find(agentId) is { } when
                ? LastSeenLog.Describe(when.LocalDateTime, DateTime.Now, CultureInfo.CurrentCulture)
                : string.Empty;
        }

        private async Task LoadLastSeenAsync()
        {
            var path = Path.Combine(ViewerPaths.AccountDirectory(_settings.PathAccountName), LastSeenLog.FileName);
            await _lastSeenWrite.ConfigureAwait(true);
            try
            {
                var json = await Task.Run(() => File.Exists(path) ? File.ReadAllText(path) : "{}").ConfigureAwait(true);
                if (_lastSeen.Read(json) == false)
                {
                    DiagnosticsHub.Record("last-seen", "The file is damaged and starts anew.", new { path = LastSeenLog.FileName });
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Nothing is written either, since that would lose what is there
                DiagnosticsHub.Record("last-seen", "The file could not be read.", new { error = exception.Message });
                return;
            }

            _lastSeenPath = path;
            foreach (var friend in Friends)
            {
                friend.RefreshStatus();
            }
        }

        private void TickLastSeen()
        {
            if (_lastSeenPath is not null && (_lastSeenNotedAt == 0 || Stopwatch.GetElapsedTime(_lastSeenNotedAt) >= s_lastSeenInterval))
            {
                NoteOnlineFriends();
            }
        }

        private void NoteOnlineFriends()
        {
            _lastSeenNotedAt = Stopwatch.GetTimestamp();
            var online = Friends.Where(static friend => friend.Online).Select(static friend => friend.AgentId).ToArray();
            if (online.Length > 0)
            {
                NoteLastSeen(online);
            }
        }

        private void NoteLastSeen(IReadOnlyList<Guid> agentIds)
        {
            var now = DateTimeOffset.Now;
            foreach (var id in agentIds)
            {
                _lastSeen.Note(id, now);
            }

            if (_lastSeenPath is not { } path)
            {
                return;
            }

            var json = _lastSeen.Write();
            _lastSeenWrite = _lastSeenWrite.ContinueWith(
                _ =>
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        File.WriteAllText(path + ".new", json);
                        File.Move(path + ".new", path, overwrite: true);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        DiagnosticsHub.Record("last-seen", "The file could not be saved.", new { error = exception.Message });
                    }
                },
                TaskScheduler.Default);
        }

        private void ForgetLastSeen()
        {
            NoteOnlineFriends();
            _lastSeenPath = null;
            _lastSeenNotedAt = 0;
            _lastSeen.Clear();
        }
    }
}
