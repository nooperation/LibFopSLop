using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The names over chats with one person. A message, and a chat kept from the last session, bring only the old account name
    /// ("name Resident"); what the lists of people show is asked for, with one request for all chats that open together.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const int ChatNameAttempts = 3;
        private static readonly TimeSpan s_chatNamesWait = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan s_chatNamesRetry = TimeSpan.FromSeconds(10);

        private readonly HashSet<Guid> _namedChats = [];
        private bool _isNamingChats;

        /// <summary>The names may be others now: a new session, or another way to write them.</summary>
        private void NameAllChats()
        {
            _namedChats.Clear();
            NameChatsSoon();
        }

        private void NameChatsSoon()
        {
            if (_isNamingChats == false && IsConnected)
            {
                _ = NameChatsAsync(_sessionLifetime.Token);
            }
        }

        private async Task NameChatsAsync(CancellationToken token)
        {
            _isNamingChats = true;
            try
            {
                await Task.Delay(s_chatNamesWait, token).ConfigureAwait(true);
                var failures = 0;
                while (UnnamedChats() is { Length: > 0 } ids)
                {
                    try
                    {
                        var names = await GetDisplayNamesAsync(ids, token).ConfigureAwait(true);
                        token.ThrowIfCancellationRequested();
                        _namedChats.UnionWith(ids);
                        foreach (var name in names.Values)
                        {
                            NameChat(name);
                        }
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        // The old names stay, and the next chat that opens asks again
                        DiagnosticsHub.Record("chat-names", "The names of chats did not come.", new { count = ids.Length, error = exception.Message });
                        if (++failures == ChatNameAttempts)
                        {
                            return;
                        }

                        await Task.Delay(s_chatNamesRetry, token).ConfigureAwait(true);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Signed out
            }
            finally
            {
                _isNamingChats = false;
            }
        }

        private Guid[] UnnamedChats() =>
        [
            .. Conversations
                .Where(chat => chat.Kind == ConversationKind.Direct && chat.TargetId != Guid.Empty && _namedChats.Contains(chat.TargetId) == false)
                .Select(static chat => chat.TargetId)
                .Distinct(),
        ];

        private void NameChat(AvatarDisplayName name)
        {
            foreach (var chat in Conversations)
            {
                if (chat.Kind != ConversationKind.Direct || chat.TargetId != name.AgentId)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(name.Username) == false)
                {
                    // The transcript keeps its file whatever the title becomes
                    chat.LogName ??= ChatLogNames.ForAccount(name.Username);
                }

                if (NameFrom(name) is { } title && chat.Title != title)
                {
                    chat.Title = title;
                    if (chat == SelectedConversation)
                    {
                        OnPropertyChanged(nameof(ConversationHeader));
                    }
                }
            }
        }

        /// <summary>Null where only the old name is wanted and it is not known.</summary>
        private string? NameFrom(AvatarDisplayName name)
        {
            var legacy = _session.Client is { } client && IsConnected ? client.Names.FindCachedAgentName(name.AgentId)?.FullName : null;
            return string.IsNullOrWhiteSpace(legacy) && (NameFormat == ViewerNameFormat.Legacy || string.IsNullOrWhiteSpace(name.Username))
                ? null
                : FormatResidentName(legacy ?? string.Empty, name.Username, name.DisplayName);
        }

        /// <summary>The name last heard of somebody who is neither a friend nor near, also in an earlier session.</summary>
        private string? RememberedNameOf(Guid agentId)
        {
            return agentId != Guid.Empty && IsConnected && _session.Client?.Names.FindLastDisplayName(agentId) is { } name ? NameFrom(name) : null;
        }
    }
}
