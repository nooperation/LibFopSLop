using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A chat with a resident that the grid remembers, also one held on another computer.</summary>
    public sealed record GridConversation(Guid ResidentId, string Name, DateTimeOffset LastMessage);

    /// <summary>
    /// The instant messages the grid keeps (<c>llchatservicehistory.cpp</c>). The official viewer copies all of them to the disk after
    /// the sign-in; here a page is read when somebody asks for it.
    /// </summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Most pages of 100 messages read to save one chat.</summary>
        private const int MostSavedPages = 500;

        private readonly Dictionary<Guid, string> _gridChatNames = [];

        /// <summary>Reads the 100 messages before the first one shown. Tells how many were added.</summary>
        public async Task<int> LoadOlderMessagesAsync(ConversationViewModel conversation)
        {
            if (conversation.Kind != ConversationKind.Direct || conversation.HasOlder == false || conversation.IsLoadingOlder || _session.Client is not { } client)
            {
                return 0;
            }

            conversation.IsLoadingOlder = true;
            try
            {
                var page = await client.Chat.GetPersistentHistoryAsync(conversation.TargetId, conversation.OlderCursor, _sessionLifetime.Token).ConfigureAwait(true);
                conversation.NoteOlder(page.NextCursor ?? conversation.OlderCursor, page.MayHaveOlder);
                var added = conversation.InsertOlder([.. page.Messages.Reverse().Select(entry => CreatePersistentHistoryMessage(conversation, entry))]);
                DiagnosticsHub.Record("chat-history", "Older messages shown.", new { page = page.Messages.Count, added, conversation.HasOlder });
                Announcer.Announce(added == 0 ? "There are no older messages." : $"{added} older messages.", AnnouncementPriority.Polite);
                return added;
            }
            catch (OperationCanceledException) when (_sessionLifetime.IsCancellationRequested)
            {
                return 0;
            }
            catch (Exception exception)
            {
                AddLocalInfo(conversation, $"The older messages could not be read. {ErrorText.Describe(exception)}");
                return 0;
            }
            finally
            {
                conversation.IsLoadingOlder = false;
            }
        }

        /// <summary>The chats with residents the grid remembers, with their names.</summary>
        public async Task<IReadOnlyList<GridConversation>> ReadGridConversationsAsync(CancellationToken token)
        {
            if (_session.Client is not { } client)
            {
                return [];
            }

            var rows = (await client.Chat.GetPersistentConversationsAsync(token).ConfigureAwait(true))
                .Where(static row => row.ConversationType == "direct" && row.LastMessageTime is not null)
                .ToList();
            var unknown = rows.Select(static row => row.OtherParticipantId).Where(id => _gridChatNames.ContainsKey(id) == false).ToList();
            foreach (var batch in unknown.Chunk(100))
            {
                try
                {
                    foreach (var (id, name) in await ResolveResidentNamesAsync(batch, token).ConfigureAwait(true))
                    {
                        _gridChatNames[id] = name;
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    DiagnosticsHub.Record("chat-history", "Names of the grid's chats not read.", new { error = exception.Message });
                }
            }

            DiagnosticsHub.Record("chat-history", "Chats the grid remembers read.", new { rows = rows.Count, named = rows.Count(row => _gridChatNames.ContainsKey(row.OtherParticipantId)) });
            return [.. rows.Select(row => new GridConversation(
                row.OtherParticipantId,
                _gridChatNames.GetValueOrDefault(row.OtherParticipantId, "Unknown resident"),
                row.LastMessageTime!.Value))];
        }

        /// <summary>
        /// The messages the grid keeps with a resident, oldest first, as lines of a chat log; at most <paramref name="pages"/> pages
        /// of 100. <paramref name="progress"/> is told how many were read.
        /// </summary>
        public async Task<IReadOnlyList<(DateTime Time, string Text)>> ReadGridTranscriptAsync(Guid residentId, int pages, IProgress<int>? progress, CancellationToken token)
        {
            if (_session.Client is not { } client)
            {
                return [];
            }

            var newestFirst = new List<PersistentChatMessage>();
            string? cursor = null;
            for (var number = 0; number < pages; number++)
            {
                var page = await client.Chat.GetPersistentHistoryAsync(residentId, cursor, token).ConfigureAwait(true);
                newestFirst.AddRange(page.Messages);
                progress?.Report(newestFirst.Count);
                if (page.MayHaveOlder == false)
                {
                    break;
                }

                cursor = page.NextCursor;
            }

            newestFirst.Reverse();
            return [.. newestFirst.Select(static message => (
                (GridHttp.TimeOfMessageId(message.MessageId) ?? DateTimeOffset.UnixEpoch).LocalDateTime,
                message.Text.StartsWith("/me", StringComparison.Ordinal) && message.Text.Length > 3 && message.Text[3] is ' ' or '\''
                    ? message.FromName + message.Text[3..]
                    : $"{message.FromName}: {message.Text}"))];
        }

        /// <summary>Writes everything the grid keeps of a chat to a text file. Tells how many messages.</summary>
        public async Task<int> SaveGridTranscriptAsync(Guid residentId, string path, IProgress<int>? progress, CancellationToken token)
        {
            var lines = await ReadGridTranscriptAsync(residentId, MostSavedPages, progress, token).ConfigureAwait(true);
            await File.WriteAllLinesAsync(path, lines.Select(static line => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"[{line.Time:yyyy-MM-dd HH:mm:ss}] {line.Text}")), token).ConfigureAwait(true);
            DiagnosticsHub.Record("chat-history", "Chat saved from the grid.", new { lines = lines.Count });
            return lines.Count;
        }
    }
}
