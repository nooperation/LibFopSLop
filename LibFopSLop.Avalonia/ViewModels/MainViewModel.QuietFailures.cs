using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Things the client does or fails to do on its own, which the official viewer tells about.</summary>
    public sealed partial class MainViewModel
    {
        private readonly HashSet<Guid> _failedGestures = [];
        private DispatcherTimer? _failedGestureTimer;

        /// <summary>AutoUnmuteByIM, AutoUnmuteByMoney and AutoUnmuteByInventory (notifications.xml:8848-8868).</summary>
        private async Task TellAutomaticUnblockAsync(MuteListAutoRemovedEvent unblocked)
        {
            var name = unblocked.Name;
            try
            {
                var names = await ResolveResidentNamesAsync([unblocked.AgentId], SessionToken).ConfigureAwait(true);
                name = names.GetValueOrDefault(unblocked.AgentId, name);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            name = RlvNameFor(unblocked.AgentId, name.Length == 0 ? "A blocked resident" : name);
            var text = AutomaticUnblockText(name, unblocked.Reason);
            AddSystemMessage(text, ChatMessageKind.Notice);
            Notifications.Add(new NotificationHistoryEntry(NotificationHistoryTab.System, "AutoUnmute", "Unblocked", text, string.Empty, DateTimeOffset.UtcNow));
            DiagnosticsHub.Record("blocks", "Unblocked automatically.", new { agent = unblocked.AgentId, reason = unblocked.Reason.ToString(), text });
        }

        internal static string AutomaticUnblockText(string name, MuteAutoRemoval reason) => reason switch
        {
            MuteAutoRemoval.Money => $"{name} is no longer blocked, because you paid them.",
            MuteAutoRemoval.Inventory => $"{name} is no longer blocked, because you gave them something.",
            _ => $"{name} is no longer blocked, because you sent them a message.",
        };

        /// <summary>Tells about broken gestures in one message; they come one by one while the active ones load (lldelayedgestureerror.cpp).</summary>
        private void NoteGestureLoadFailed(Guid itemId)
        {
            if (itemId == Guid.Empty || _failedGestures.Add(itemId) == false)
            {
                return;
            }

            _failedGestureTimer ??= CreateFailedGestureTimer();
            _failedGestureTimer.Stop();
            _failedGestureTimer.Start();
        }

        private DispatcherTimer CreateFailedGestureTimer()
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var names = _failedGestures.Select(id => InventoryCache.TryGetItem(id, out var item) ? item.Name : string.Empty).ToArray();
                _failedGestures.Clear();
                if (IsConnected == false || names.Length == 0)
                {
                    return;
                }

                var text = FailedGesturesText(names);
                AddSystemMessage(text, ChatMessageKind.Notice);
                DiagnosticsHub.Record("gestures", "Gestures could not be loaded.", new { count = names.Length, text });
            };
            return timer;
        }

        internal static string FailedGesturesText(IReadOnlyList<string> names)
        {
            const int Named = 5;
            var known = names.Where(static name => name.Length > 0).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            var count = names.Count == 1 ? "A gesture you made active could not be loaded" : $"{names.Count} gestures you made active could not be loaded";
            if (known.Length == 0)
            {
                return $"{count}.";
            }

            var rest = names.Count - Math.Min(known.Length, Named);
            return $"{count}: {string.Join(", ", known.Take(Named))}{(rest > 0 ? $" and {rest} more" : string.Empty)}.";
        }
    }
}
