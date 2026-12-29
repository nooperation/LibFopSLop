using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// NH2: the notification well survives logins (LLPersistentNotificationStorage) and the startup toast
    /// (LLChannelManager::onLoginCompleted, llchannelmanager.cpp:100-155) says when notifications arrived while away.
    /// The UI thread owns the well; a change schedules one coalesced save that writes a serialized copy on the thread
    /// pool, so a burst of offline notices costs one file write.
    /// </summary>
    public sealed partial class MainViewModel
    {
        // The official saves on every channel change; one second of coalescing keeps login bursts to one write.
        private static readonly TimeSpan NotificationSaveDelay = TimeSpan.FromSeconds(1);

        // StartUpToastLifeTime (settings.xml:6024, default 5 s).
        private static readonly TimeSpan StartupToastLifetime = TimeSpan.FromSeconds(5);

        // Offline IMs, notices and payments arrive in the first seconds after login (RetrieveInstantMessages).
        private static readonly TimeSpan StartupToastDelay = TimeSpan.FromSeconds(5);

        private string? _notificationStorePath;
        private bool _notificationSaveScheduled;
        private bool _notificationStoreHooked;
        private Task _notificationSave = Task.CompletedTask;
        private int _startupToastGeneration;
        private bool _isStartupToastVisible;

        /// <summary>StartUpNotifications (strings.xml:2309).</summary>
        public const string StartupToastText = "New notifications arrived while you were away.";

        public bool IsStartupToastVisible
        {
            get => _isStartupToastVisible;
            private set => SetProperty(ref _isStartupToastVisible, value);
        }

        /// <summary>Stops saving until the next account's file is loaded (called before the login clears the well).</summary>
        private void SuspendNotificationStore()
        {
            _notificationStorePath = null;
            _startupToastGeneration++;
            IsStartupToastVisible = false;
            if (_notificationStoreHooked == false)
            {
                _notificationStoreHooked = true;
                Notifications.Changed += (_, _) => ScheduleNotificationSave();
            }
        }

        /// <summary>Restores the account's open notifications behind this session's, then arms the startup toast.</summary>
        private async Task LoadPersistentNotificationsAsync()
        {
            var path = Path.Combine(ViewerPaths.AccountDirectory(_settings.PathAccountName), NotificationHistoryStore.FileName);
            var generation = _startupToastGeneration;
            IReadOnlyList<NotificationHistoryEntry> restored = [];
            try
            {
                var json = await Task.Run(() => File.Exists(path) ? File.ReadAllText(path) : null).ConfigureAwait(true);
                if (json is not null)
                {
                    restored = NotificationHistoryStore.Deserialize(json);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("notification-store", "Open notifications unavailable.", new { error = exception.Message });
            }

            if (generation != _startupToastGeneration)
            {
                return;
            }

            Notifications.AddRestored(restored);
            _notificationStorePath = path;
            AddHeldViewerProblems();
            DiagnosticsHub.Record("notification-store", "Open notifications restored.", new { restored = restored.Count, path });
            // Rewrite once: rows that arrived during login were not saved while the store was suspended.
            ScheduleNotificationSave();
            _ = ShowStartupToastAsync(generation);
        }

        /// <summary>
        /// onLoginCompleted: when notifications that were not restored, or unread IMs, are waiting, a toast says so for
        /// StartUpToastLifeTime; clicking it opens the well (LLFloaterNotificationsTabbed::onStartUpToastClick).
        /// </summary>
        private async Task ShowStartupToastAsync(int generation)
        {
            await Task.Delay(StartupToastDelay).ConfigureAwait(true);
            if (generation != _startupToastGeneration || State != SessionState.Connected)
            {
                return;
            }

            var waiting = Notifications.AllNewestFirst().Count(entry => entry.IsRestored == false);
            var unread = Conversations.Count(conversation => conversation.HasUnread);
            DiagnosticsHub.Record("notification-store", "Startup toast check.", new { waiting, unread, shown = waiting + unread > 0 });
            if (waiting + unread == 0)
            {
                return;
            }

            await PresentStartupToastAsync(generation).ConfigureAwait(true);
        }

        /// <summary>Diagnostics: shows the startup toast now, for its normal lifetime.</summary>
        public Task ShowStartupToastNowAsync() => PresentStartupToastAsync(++_startupToastGeneration);

        private async Task PresentStartupToastAsync(int generation)
        {
            IsStartupToastVisible = true;
            Announcer.Announce(StartupToastText, AnnouncementPriority.Polite);
            await Task.Delay(StartupToastLifetime).ConfigureAwait(true);
            if (generation == _startupToastGeneration)
            {
                IsStartupToastVisible = false;
            }
        }

        /// <summary>The toast was clicked: hide it (the window opens the well).</summary>
        public void DismissStartupToast()
        {
            _startupToastGeneration++;
            IsStartupToastVisible = false;
        }

        private void ScheduleNotificationSave()
        {
            if (_notificationStorePath is null || _notificationSaveScheduled)
            {
                return;
            }

            _notificationSaveScheduled = true;
            DispatcherTimer.RunOnce(SaveNotificationsNow, NotificationSaveDelay);
        }

        /// <summary>
        /// Writes the notifications of the last moments and waits for the files still being written. Called when the window has
        /// closed; the process ends right after.
        /// </summary>
        internal void FinishSavesBeforeExit()
        {
            if (_notificationSaveScheduled)
            {
                SaveNotificationsNow();
            }

            // Neither task comes back to this thread, and neither throws for a file it cannot write
            Task.WaitAll([_notificationSave, _teleportHistorySave], TimeSpan.FromSeconds(3));
        }

        private void SaveNotificationsNow()
        {
            _notificationSaveScheduled = false;
            if (_notificationStorePath is not { } path)
            {
                return;
            }

            var json = NotificationHistoryStore.Serialize(Notifications.AllNewestFirst());
            var previous = _notificationSave;
            _notificationSave = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                try
                {
                    OwnFiles.Write(path, json);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    DiagnosticsHub.Record("notification-store", "Open notifications not saved.", new { error = exception.Message });
                }
            });
        }
    }
}
