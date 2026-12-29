using System.Globalization;
using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Labels and actions for links in chat (<c>LLUrlRegistry</c>/<c>LLUrlAction</c> and the command handlers): the names
    /// agent, group, experience and parcel links show, fetched once and announced through
    /// <see cref="ChatLinkLabelsChanged"/> so the transcript can redraw, and the actions that need no window.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private readonly ChatLinkNameSource _chatLinkNames;
        private bool _chatLinkBlockedNotified;

        /// <summary>Raised when a name a link label was waiting for has arrived.</summary>
        public event EventHandler? ChatLinkLabelsChanged;

        /// <summary>The names link labels read; null answers mean "not known yet", and the name is fetched.</summary>
        public ISlUrlNameSource ChatLinkNames => _chatLinkNames;

        /// <summary>The links in a chat line, with the label each shows now.</summary>
        public IReadOnlyList<(SlUrlMatch Match, string Label, LinkSafetyReport Safety)> DescribeChatLinks(string text)
        {
            return GridTimes.AddTo(SlUrlMatcher.FindAll(text), text, TrueTime.Now)
                .Select(match =>
                {
                    var label = SlUrlMatcher.ResolveLabel(match, _chatLinkNames);
                    return (match, label, LinkSafety.Check(match, label, text));
                })
                .ToArray();
        }

        /// <summary>
        /// A SLurl command that the official viewer refuses from chat (<c>UNTRUSTED_BLOCK</c>, or the agent verbs that change the
        /// block list): shown once per session (<c>LLCommandHandlerRegistry::notifySlurlBlocked</c>, llcommandhandler.cpp:183-196).
        /// </summary>
        public void NotifyChatLinkBlocked(string url)
        {
            DiagnosticsHub.Record("chat-link", "Blocked SLurl command from chat.", new { url });
            if (_chatLinkBlockedNotified == true)
            {
                return;
            }

            _chatLinkBlockedNotified = true;
            const string text = "A SLurl was received from an untrusted browser and has been blocked for your security.";
            AddSystemMessage(text, ChatMessageKind.Notice);
            Announcer.Announce(text, AnnouncementPriority.Polite);
        }

        /// <summary>An app SLurl no handler took (UnsupportedCommandSLURL, llurldispatcher.cpp:193-198).</summary>
        public void NotifyChatLinkUnsupported(string url)
        {
            DiagnosticsHub.Record("chat-link", "Unsupported SLurl.", new { url });
            const string text = "The SLurl you clicked on is not supported.";
            AddSystemMessage(text, ChatMessageKind.Notice);
            Announcer.Announce(text, AnnouncementPriority.Polite);
        }

        /// <summary>
        /// <c>secondlife:///app/chat/&lt;channel&gt;/&lt;text&gt;</c>: says the unescaped text on a channel above 0 and below
        /// DEBUG_CHANNEL (LLChatCommandHandler, llfloaterimnearbychat.cpp:997-1036). False for any other channel.
        /// </summary>
        public async Task<bool> SayFromChatLinkAsync(string channelText, string escapedMessage)
        {
            if (int.TryParse(channelText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var channel) == false
                || channel <= 0
                || channel >= int.MaxValue)
            {
                return false;
            }

            var client = _session.Client;
            if (client is null)
            {
                return true;
            }

            var message = SlUri.Unescape(escapedMessage);
            try
            {
                await client.Chat.SendNearbyAsync(message, NearbyChatKind.Normal, channel, _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("chat-link", "Chat link said on a channel.", new { channel, message });
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }

            return true;
        }

        /// <summary>Looks a region up by name and builds the map/teleport target for a position in it.</summary>
        public async Task<LandmarkTarget?> ResolveChatLinkLocationAsync(string regionName, Vector3 position, string label)
        {
            var client = _session.Client;
            if (client is null || string.IsNullOrWhiteSpace(regionName) == true)
            {
                return null;
            }

            try
            {
                var region = await client.Map.GetRegionAsync(regionName, _sessionLifetime.Token).ConfigureAwait(true);
                var handle = RegionsClient.HandleFromGlobal(region.X * 256.0, region.Y * 256.0);
                return new LandmarkTarget(label, region.Name, handle, (int)region.X, (int)region.Y, position.X, position.Y, position.Z)
                {
                    MarkerLabel = label,
                };
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("chat-link", "Region lookup failed.", new { regionName, error = ErrorText.Describe(exception) });
                var text = $"Could not find the region {regionName}.";
                AddSystemMessage(text, ChatMessageKind.Error);
                Announcer.Announce(text, AnnouncementPriority.Assertive);
                return null;
            }
        }

        /// <summary>
        /// <c>findDescendentCategoryIDByName</c> under the Library root (llappearancemgr.cpp:4840-4846), for
        /// wear_folder/add_folder links that name a Library outfit.
        /// </summary>
        public Guid FindLibraryFolderByName(string name)
        {
            try
            {
                var library = _session.Client?.Inventory.GetSkeleton(InventorySource.Library);
                return library?.Folders.FirstOrDefault(folder => folder.Id != library.RootId && string.Equals(folder.Name, name, StringComparison.Ordinal))?.Id
                    ?? Guid.Empty;
            }
            catch (InvalidOperationException)
            {
                return Guid.Empty;
            }
        }

        /// <summary><c>getAvatarAncestor() == gAgentAvatarp</c>: the object is worn by (or is a HUD on) our avatar.</summary>
        public bool IsOwnAttachment(Guid objectId)
        {
            return objectId != Guid.Empty && RenderScene.HasAvatarAncestor(objectId, _session.SelfId) == true;
        }

        /// <summary>Removes a block for a trusted unmute/unblock link (LLMuteList::remove).</summary>
        public async Task UnblockByLinkAsync(Guid id, string name)
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            try
            {
                await client.Chat.RemoveServerMuteAsync(id, name, _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Unblocked {name}.", ChatMessageKind.Notice);
                Announcer.Announce($"Unblocked {name}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        // LLViewerInput::getMode (llviewerinput.cpp): mouselook, then sitting, else third person.
        private string CurrentKeyboardMode => IsMouselook == true ? "first_person" : IsSeated == true ? "sitting" : "third_person";

        private void RaiseChatLinkLabelsChanged()
        {
            ChatLinkLabelsChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// The name cache behind link labels. Lookups run on the UI thread; a miss queues one batched fetch and the labels
        /// redraw when it returns, the way the official entries call their observers back.
        /// </summary>
        private sealed class ChatLinkNameSource : ISlUrlNameSource
        {
            private readonly MainViewModel _owner;
            private readonly Dictionary<Guid, (string Legacy, string? Username, string? Display)> _agents = [];
            private readonly Dictionary<Guid, string> _groups = [];
            private readonly Dictionary<Guid, string> _experiences = [];
            private readonly Dictionary<Guid, string> _parcels = [];
            private readonly LookupRetry _requestedAgents = new();
            private readonly LookupRetry _requestedGroups = new();
            private readonly LookupRetry _requestedExperiences = new();
            private readonly HashSet<Guid> _requestedParcels = [];
            private readonly HashSet<Guid> _pendingAgents = [];
            private readonly HashSet<Guid> _pendingGroups = [];
            private bool _flushQueued;

            public ChatLinkNameSource(MainViewModel owner)
            {
                _owner = owner;
            }

            public string KeyboardMode => _owner.CurrentKeyboardMode;

            public string? FindAgentName(Guid agentId, SlUrlLabelLookup form)
            {
                // Under @shownames a resident's link shows the same stand-in as the rest of the viewer.
                var hidden = _owner.RlvNameFor(agentId, string.Empty);
                if (hidden.Length > 0)
                {
                    return hidden;
                }

                if (_agents.TryGetValue(agentId, out var name) == false)
                {
                    RequestAgent(agentId);
                    return null;
                }

                var legacy = name.Legacy;
                var username = string.IsNullOrWhiteSpace(name.Username) == false
                    ? name.Username!
                    : ViewerNameFormatter.UsernameFromLegacy(legacy.EndsWith(" Resident", StringComparison.Ordinal) == true ? legacy[..^9] : legacy);
                var display = string.IsNullOrWhiteSpace(name.Display) == false ? name.Display! : legacy;
                return form switch
                {
                    SlUrlLabelLookup.AgentLegacyName => legacy,
                    SlUrlLabelLookup.AgentUserName => username,
                    SlUrlLabelLookup.AgentDisplayName => display,

                    // LLAvatarName::getCompleteName(true, true): a default display name shows alone.
                    SlUrlLabelLookup.AgentCompleteName => string.Equals(display, legacy, StringComparison.Ordinal) == true
                        || string.IsNullOrWhiteSpace(name.Username) == true
                            ? display
                            : $"{display} ({username})",
                    _ => _owner.FormatResidentName(legacy, name.Username, name.Display),
                };
            }

            public string? FindGroupName(Guid groupId)
            {
                if (_groups.TryGetValue(groupId, out var name) == true)
                {
                    return name;
                }

                if (_owner._groupMap.TryGetValue(groupId, out var group) == true && string.IsNullOrWhiteSpace(group.Name) == false)
                {
                    return group.Name;
                }

                var cached = _owner._session.Client?.Names.FindCachedGroupName(groupId);
                if (cached is not null && cached.Name.Length > 0)
                {
                    _groups[groupId] = cached.Name;
                    return cached.Name;
                }

                if (_requestedGroups.TryBegin(groupId, Now) == true)
                {
                    _pendingGroups.Add(groupId);
                    QueueFlush();
                }

                return null;
            }

            public string? FindExperienceName(Guid experienceId)
            {
                if (_experiences.TryGetValue(experienceId, out var name) == true)
                {
                    return name;
                }

                if (_requestedExperiences.TryBegin(experienceId, Now) == true)
                {
                    _ = FetchExperienceAsync(experienceId);
                }

                return null;
            }

            public string? FindParcelLabel(Guid parcelId)
            {
                if (_parcels.TryGetValue(parcelId, out var label) == true)
                {
                    return _owner.RlvFilterText(label, filterNames: false);
                }

                if (_requestedParcels.Add(parcelId) == true)
                {
                    _ = FetchParcelAsync(parcelId);
                }

                return null;
            }

            public void Clear()
            {
                _agents.Clear();
                _groups.Clear();
                _experiences.Clear();
                _parcels.Clear();
                _requestedAgents.Clear();
                _requestedGroups.Clear();
                _requestedExperiences.Clear();
                _requestedParcels.Clear();
                _pendingAgents.Clear();
                _pendingGroups.Clear();
            }

            private static TimeSpan Now => TimeSpan.FromMilliseconds(Environment.TickCount64);

            // Lets ids that got no name be asked for again, by redrawing the labels after a while.
            private void RetryLater(LookupRetry requests, IEnumerable<Guid> ids)
            {
                TimeSpan? redraw = null;
                foreach (var id in ids)
                {
                    if (requests.Fail(id, Now) is { } delay && (redraw is null || delay > redraw))
                    {
                        redraw = delay;
                    }
                }

                if (redraw is { } wait)
                {
                    global::Avalonia.Threading.DispatcherTimer.RunOnce(_owner.RaiseChatLinkLabelsChanged, wait + TimeSpan.FromMilliseconds(100));
                }
            }

            private void RequestAgent(Guid agentId)
            {
                if (agentId == Guid.Empty || _requestedAgents.TryBegin(agentId, Now) == false)
                {
                    return;
                }

                _pendingAgents.Add(agentId);
                QueueFlush();
            }

            private void QueueFlush()
            {
                if (_flushQueued == true)
                {
                    return;
                }

                _flushQueued = true;
                global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    _flushQueued = false;
                    _ = FlushAsync();
                }, global::Avalonia.Threading.DispatcherPriority.Background);
            }

            private async Task FlushAsync()
            {
                var client = _owner._session.Client;
                var agents = _pendingAgents.ToArray();
                var groups = _pendingGroups.ToArray();
                _pendingAgents.Clear();
                _pendingGroups.Clear();
                if (client is null)
                {
                    RetryLater(_requestedAgents, agents);
                    RetryLater(_requestedGroups, groups);
                    return;
                }

                var token = _owner._sessionLifetime.Token;
                var changed = false;
                if (agents.Length > 0)
                {
                    IReadOnlyDictionary<Guid, AvatarDisplayName> displayNames = new Dictionary<Guid, AvatarDisplayName>();
                    try
                    {
                        displayNames = await _owner.GetDisplayNamesAsync(agents, token).ConfigureAwait(true);
                    }
                    catch (Exception exception) when (IsFailure(exception, token) == true)
                    {
                        // Legacy names still label the link when the display-name service is unavailable.
                    }

                    try
                    {
                        foreach (var name in await client.Names.ResolveAgentNamesAsync(agents, token).ConfigureAwait(true))
                        {
                            if (string.IsNullOrWhiteSpace(name.FullName) == true)
                            {
                                continue;
                            }

                            var display = displayNames.GetValueOrDefault(name.AgentId);
                            _agents[name.AgentId] = (name.FullName, display?.Username, display?.DisplayName);
                            changed = true;
                        }
                    }
                    catch (Exception exception) when (IsFailure(exception, token) == true)
                    {
                        DiagnosticsHub.Record("chat-link", "Link name lookup failed.", new { count = agents.Length, error = ErrorText.Describe(exception) });
                    }

                    RetryLater(_requestedAgents, agents.Where(id => _agents.ContainsKey(id) == false));
                }

                if (groups.Length > 0)
                {
                    try
                    {
                        foreach (var name in await client.Names.ResolveGroupNamesAsync(groups, token).ConfigureAwait(true))
                        {
                            _groups[name.GroupId] = name.Name;
                            changed = true;
                        }
                    }
                    catch (Exception exception) when (IsFailure(exception, token) == true)
                    {
                        DiagnosticsHub.Record("chat-link", "Link group lookup failed.", new { count = groups.Length, error = ErrorText.Describe(exception) });
                    }

                    RetryLater(_requestedGroups, groups.Where(id => _groups.ContainsKey(id) == false));
                }

                if (changed == true)
                {
                    _owner.RaiseChatLinkLabelsChanged();
                }
            }

            // A request that ran out of time also reports itself as cancelled; only the end of the session is not a failure.
            private static bool IsFailure(Exception exception, CancellationToken session)
            {
                return exception is not OperationCanceledException || session.IsCancellationRequested == false;
            }

            private async Task FetchExperienceAsync(Guid experienceId)
            {
                if (_owner._session.Client is not { } client)
                {
                    RetryLater(_requestedExperiences, [experienceId]);
                    return;
                }

                var token = _owner._sessionLifetime.Token;
                try
                {
                    var rows = await client.Experiences.GetManyAsync([experienceId], token).ConfigureAwait(true);
                    _experiences[experienceId] = rows.FirstOrDefault(row => row.PublicId == experienceId)?.Name ?? string.Empty;
                    _owner.RaiseChatLinkLabelsChanged();
                }
                catch (Exception exception) when (IsFailure(exception, token) == true)
                {
                    RetryLater(_requestedExperiences, [experienceId]);
                    DiagnosticsHub.Record("chat-link", "Link experience lookup failed.", new { experienceId, error = ErrorText.Describe(exception) });
                }
            }

            // LLUrlEntryParcel::processParcelInfo (llurlentry.cpp:1152-1184): the parcel name, or "Region (x, y, z)" when
            // the parcel has none; an empty answer reads "error".
            private async Task FetchParcelAsync(Guid parcelId)
            {
                if (_owner._session.Client is not { } client)
                {
                    return;
                }

                try
                {
                    var info = await client.Parcels.RequestParcelInfoAsync(parcelId, _owner._sessionLifetime.Token).ConfigureAwait(true);
                    var label = info.Name;
                    if (label.Length == 0 && info.SimName.Length > 0)
                    {
                        var x = (int)MathF.Round(info.GlobalPosition.X) % 256;
                        var y = (int)MathF.Round(info.GlobalPosition.Y) % 256;
                        var z = (int)MathF.Round(info.GlobalPosition.Z);
                        label = string.Create(CultureInfo.InvariantCulture, $"{info.SimName} ({x}, {y}, {z})");
                    }

                    _parcels[parcelId] = label;
                    _owner.RaiseChatLinkLabelsChanged();
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _parcels[parcelId] = string.Empty;
                    _owner.RaiseChatLinkLabelsChanged();
                    DiagnosticsHub.Record("chat-link", "Link parcel lookup failed.", new { parcelId, error = ErrorText.Describe(exception) });
                }
            }
        }
    }
}
