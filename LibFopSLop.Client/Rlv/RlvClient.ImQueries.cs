using System.Text;
using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    public sealed partial class RlvClient
    {
        // The reference's rlva_strings.xml texts
        internal const string StopImEndedText = "*** Session has been ended for the other party";
        internal const string StopImNoSessionText = "*** The other party is not under a @startim restriction";
        internal const string ListDeniedText = "*** The other party respectfully requests you mind your own business (bunnies made me do it!)";
        internal const string ListSuffixText = "(Use @except to see the list of active exceptions)";

        /// <summary>A @list/@except confirmation left unanswered this long is refused.</summary>
        internal static readonly TimeSpan ListConfirmTimeout = TimeSpan.FromMinutes(2);

        /// <summary>Senders whose @list/@except confirmation is open; a second query from them is dropped meanwhile.</summary>
        private readonly HashSet<Guid> _pendingListConfirmations = [];

        /// <summary>
        /// Whether an online instant message is a query this client answers and eats, so the host should not show it
        /// (RlvHandler::processIMQuery). <c>@stopim</c> is answered whenever <c>@startim</c> forbids the sender;
        /// otherwise it, <c>@version</c>, <c>@getblacklist</c>, <c>@list</c> and <c>@except</c> are answered only with
        /// <see cref="AnswerInstantMessageQueries"/> on.
        /// </summary>
        public bool IsInstantMessageQuery(string text, Guid senderId)
        {
            ArgumentNullException.ThrowIfNull(text);
            if (Enabled == false || text.Length <= 3 || text[0] != '@')
            {
                return false;
            }

            if (string.Equals(text, "@stopim", StringComparison.Ordinal) == true
                && Permissions.CanStartIM(senderId, GetAvatarDistance(senderId)) == false)
            {
                return true;
            }

            return AnswerInstantMessageQueries == true
                && text is "@stopim" or "@version" or "@getblacklist" or "@list" or "@except";
        }

        /// <summary>Answers an instant message query; <see cref="IsInstantMessageQuery"/> said it is one.</summary>
        private async Task AnswerInstantMessageQueryAsync(InstantMessageReceivedEvent message, CancellationToken token)
        {
            if (_client.GetActiveSessionOrNull() is not { } session)
            {
                return;
            }

            switch (message.Text)
            {
                case "@stopim":
                    if (Permissions.CanStartIM(message.SenderId, GetAvatarDistance(message.SenderId)) == false)
                    {
                        await session.SendAutoResponseAsync(message.SenderId, StopImEndedText, token).ConfigureAwait(false);
                        Host?.InstantMessageSessionEnded(message.SenderId);
                    }
                    else
                    {
                        await session.SendAutoResponseAsync(message.SenderId, StopImNoSessionText, token).ConfigureAwait(false);
                    }

                    return;

                case "@list":
                case "@except":
                    // The confirmation waits for the user: it runs beside the pump, which keeps refusing and answering
                    // other messages meanwhile
                    lock (_gate)
                    {
                        if (_pendingListConfirmations.Add(message.SenderId) == false)
                        {
                            return;
                        }
                    }

                    _ = AnswerRestrictionListAsync(session, message, token);
                    return;

                default:
                    await Service.ProcessInstantMessage(message.Text, message.SenderId, token).ConfigureAwait(false);
                    return;
            }
        }

        private async Task AnswerRestrictionListAsync(ClientSession session, InstantMessageReceivedEvent message, CancellationToken token)
        {
            try
            {
                var agreed = false;
                if (Host is { } host)
                {
                    try
                    {
                        agreed = await host.ConfirmRestrictionListAsync(message.SenderId, message.SenderName, message.Text, token)
                            .WaitAsync(ListConfirmTimeout, token).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                    }
                }

                if (agreed == false)
                {
                    await session.SendAutoResponseAsync(message.SenderId, ListDeniedText, token).ConfigureAwait(false);
                    return;
                }

                var list = FormatRestrictionList(Restrictions.FindRestrictions(), message.Text == "@except");
                if (message.Text == "@list")
                {
                    list += "\n" + ListSuffixText;
                }

                // Sent as the reference sends it (RlvUtil::sendIMMessage): past the user's own @sendim
                foreach (var part in SplitForInstantMessage(list, 1023))
                {
                    await RunForcedAsync(() => _client.Chat.SendDirectAsync(message.SenderId, part, token)).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                ActionFailed?.Invoke("im", exception);
            }
            finally
            {
                lock (_gate)
                {
                    _pendingListConfirmations.Remove(message.SenderId);
                }
            }
        }

        /// <summary>
        /// The restriction list as the reference's behaviours floater formats it: the version, then each object's
        /// name and its commands; <paramref name="exceptionsOnly"/> picks the exceptions, otherwise they are left out.
        /// </summary>
        internal static string FormatRestrictionList(IEnumerable<RlvRestriction> restrictions, bool exceptionsOnly)
        {
            var text = new StringBuilder(RlvService.RLVVersion).Append('\n');
            foreach (var holder in restrictions.GroupBy(restriction => restriction.Sender))
            {
                var shown = holder.Where(restriction => restriction.IsException == exceptionsOnly).ToList();
                if (shown.Count == 0)
                {
                    continue;
                }

                text.Append('\n').Append(holder.First().SenderName).Append(":\n");
                foreach (var restriction in shown)
                {
                    text.Append("  -> ").Append(restriction.ToCommandString()).Append('\n');
                }
            }

            return text.ToString();
        }

        /// <summary>Splits text into instant messages of at most <paramref name="maximumBytes"/> UTF-8 bytes, at line breaks where it can.</summary>
        internal static IEnumerable<string> SplitForInstantMessage(string text, int maximumBytes)
        {
            var current = new StringBuilder();
            foreach (var line in text.Split('\n'))
            {
                var candidate = current.Length == 0 ? line : current + "\n" + line;
                if (Encoding.UTF8.GetByteCount(candidate) <= maximumBytes)
                {
                    current.Clear().Append(candidate);
                    continue;
                }

                if (current.Length != 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }

                var rest = line;
                while (Encoding.UTF8.GetByteCount(rest) > maximumBytes)
                {
                    var piece = ChatClient.TruncateUtf8(rest, maximumBytes);
                    yield return piece;
                    rest = rest[piece.Length..];
                }

                current.Append(rest);
            }

            if (current.Length != 0)
            {
                yield return current.ToString();
            }
        }
    }
}
