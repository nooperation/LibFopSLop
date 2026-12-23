using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Rlv;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// RestrainedLove (RLV) in the viewer. The client library tracks the restrictions and refuses the restricted
    /// actions itself (<see cref="RlvClient.EnforceRestrictions"/>), so a blocked sit, teleport, touch or wear comes
    /// back as an error message like any other failed action. This part covers what is the viewer's own: turning it
    /// on, hiding the command lines, what the user may see (chat, names, location, windows), and diagnostics.
    /// The official viewer has no RLV; other open viewer forks are an alternate place to look for its behaviour.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const int RlvCommandLogLimit = 200;
        private const string RlvHiddenText = "(Hidden)";

        private static readonly string[] s_rlvAnonyms =
        [
            "Someone", "Somebody", "A resident", "Another resident", "A person nearby", "A stranger", "A visitor",
            "A passer-by", "An unnamed resident", "A figure", "A newcomer", "A bystander", "An onlooker", "A wanderer",
            "A traveller", "A guest",
        ];

        private readonly Queue<RlvCommandResult> _rlvCommandLog = new();
        private readonly Lock _rlvLogGate = new();
        private RlvClient? _rlv;
        private bool _rlvRefreshQueued;

        /// <summary>True while RLV is on for the connected session.</summary>
        public bool RlvActive => _rlv?.Enabled == true;

        /// <summary>A one-line summary of the restrictions in force, empty when there are none.</summary>
        public string RlvStatusText
        {
            get
            {
                if (_rlv is not { Enabled: true } rlv)
                {
                    return string.Empty;
                }

                var count = rlv.Restrictions.FindRestrictions().Count;
                return count == 0 ? string.Empty : $"RLV: {count} restriction{(count == 1 ? string.Empty : "s")}";
            }
        }

        /// <summary>Attaches RLV to a new session and turns it on when the preference says so.</summary>
        private void ConfigureRlv()
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            DetachRlv();
            var rlv = client.Rlv;
            _rlv = rlv;
            rlv.Host = new RlvViewerHost(this);
            rlv.CommandProcessed += OnRlvCommandProcessed;
            rlv.RestrictionChanged += OnRlvRestrictionChanged;
            rlv.ActionFailed += OnRlvActionFailed;
            rlv.Enabled = _settings.RlvEnabled;
            QueueRlvRefresh();
        }

        private void DetachRlv()
        {
            if (_rlv is not { } rlv)
            {
                return;
            }

            rlv.CommandProcessed -= OnRlvCommandProcessed;
            rlv.RestrictionChanged -= OnRlvRestrictionChanged;
            rlv.ActionFailed -= OnRlvActionFailed;
            rlv.Host = null;
            _rlv = null;
        }

        /// <summary>Follows the preference while connected. Turning RLV off drops every restriction.</summary>
        private void ApplyRlvPreference()
        {
            if (_rlv is { } rlv && rlv.Enabled != _settings.RlvEnabled)
            {
                rlv.Enabled = _settings.RlvEnabled;
                AddSystemMessage(_settings.RlvEnabled ? "RLV is on." : "RLV is off. All restrictions were removed.", ChatMessageKind.Notice);
                QueueRlvRefresh();
            }
        }

        private void OnRlvCommandProcessed(RlvCommandResult result)
        {
            lock (_rlvLogGate)
            {
                _rlvCommandLog.Enqueue(result);
                while (_rlvCommandLog.Count > RlvCommandLogLimit)
                {
                    _rlvCommandLog.Dequeue();
                }
            }

            DiagnosticsHub.Record("rlv", result.Succeeded ? "RLV command." : "RLV command failed.", new
            {
                command = result.Command,
                sender = result.SenderId,
                senderName = result.SenderName,
                succeeded = result.Succeeded,
                error = result.Error?.Message,
            });
        }

        private void OnRlvRestrictionChanged(RlvRestriction restriction, bool added)
        {
            QueueRlvRefresh();
        }

        private void OnRlvActionFailed(string action, Exception exception)
        {
            DiagnosticsHub.Record("rlv", "RLV action failed.", new { action, error = exception.Message, type = exception.GetType().Name });
        }

        /// <summary>Restrictions change on a pool thread, often many at once; one UI refresh covers them.</summary>
        private void QueueRlvRefresh()
        {
            lock (_rlvLogGate)
            {
                if (_rlvRefreshQueued == true)
                {
                    return;
                }

                _rlvRefreshQueued = true;
            }

            Dispatcher.UIThread.Post(() =>
            {
                lock (_rlvLogGate)
                {
                    _rlvRefreshQueued = false;
                }

                OnPropertyChanged(nameof(RlvActive));
                OnPropertyChanged(nameof(RlvStatusText));
                OnPropertyChanged(nameof(WorldShowNameTags));
                OnPropertyChanged(nameof(RegionSummary));
                OnPropertyChanged(nameof(WindowTitle));
                OnPropertyChanged(nameof(ParcelSummaryText));
            });
        }

        /// <summary>True when a nearby chat line is an RLV command that the client consumed and the transcript leaves out.</summary>
        private bool IsRlvCommandLine(NearbyChatEvent chat)
        {
            return _rlv?.IsCommand(chat) == true && _settings.RlvShowCommands == false;
        }

        /// <summary>A nearby chat line as the restrictions let the user read it.</summary>
        private string RlvFilterIncomingChat(NearbyChatEvent chat)
        {
            return _rlv is { } rlv ? rlv.FilterIncomingChat(chat) : chat.Text;
        }

        private string RlvFilterIncomingInstantMessage(string text, Guid senderId, string? groupName = null)
        {
            return _rlv is { } rlv ? rlv.FilterIncomingInstantMessage(text, senderId, groupName) : text;
        }

        /// <summary>
        /// The name to show for a resident: under <c>@shownames</c> a neutral stand-in, the same one for the same
        /// resident during a session, unless the restriction names them as an exception.
        /// </summary>
        public string RlvNameFor(Guid agentId, string name)
        {
            if (_rlv is not { Enabled: true } rlv || agentId == Guid.Empty || agentId == _selfId || rlv.Permissions.CanShowNames(agentId) == true)
            {
                return name;
            }

            var bytes = agentId.ToByteArray();
            var index = (bytes[0] | (bytes[1] << 8) | (bytes[2] << 16)) % s_rlvAnonyms.Length;
            return s_rlvAnonyms[index];
        }

        /// <summary>A region or parcel name, or "(Hidden)" under <c>@showloc</c>.</summary>
        public string RlvLocationText(string text)
        {
            return _rlv is { Enabled: true } rlv && rlv.Permissions.CanShowLoc() == false ? RlvHiddenText : text;
        }

        private bool RlvAllowsNameTags => _rlv is not { Enabled: true } rlv || rlv.Permissions.CanShowNameTags(null) == true;

        /// <summary>
        /// Whether a restriction lets the user open something. When it does not, the reason goes to the transcript
        /// and the caller does nothing.
        /// </summary>
        public bool RlvPermits(RlvViewerFeature feature)
        {
            if (_rlv is not { Enabled: true } rlv)
            {
                return true;
            }

            var permissions = rlv.Permissions;
            var (allowed, what) = feature switch
            {
                RlvViewerFeature.Inventory => (permissions.CanShowInv(), "open the inventory"),
                RlvViewerFeature.WorldMap => (permissions.CanShowWorldMap(), "open the world map"),
                RlvViewerFeature.MiniMap => (permissions.CanShowMiniMap(), "open the mini-map"),
                RlvViewerFeature.Notecard => (permissions.CanViewNote(), "open a notecard"),
                RlvViewerFeature.Script => (permissions.CanViewScript(), "open a script"),
                RlvViewerFeature.Texture => (permissions.CanViewTexture(), "open a texture"),
                RlvViewerFeature.NearbyList => (permissions.CanShowNearby(), "see who is nearby"),
                RlvViewerFeature.StartInstantMessage => (true, "start a conversation"),
                _ => (true, string.Empty),
            };
            if (allowed == false)
            {
                AddSystemMessage($"Unable to {what} due to RLV restrictions.", ChatMessageKind.Notice);
            }

            return allowed;
        }

        /// <summary>Whether the user may start a conversation with this resident (<c>@startim</c>, <c>@startimto</c>).</summary>
        public bool RlvPermitsStartingConversation(Guid agentId, bool alreadyOpen)
        {
            if (_rlv is not { Enabled: true } rlv || alreadyOpen == true || rlv.Permissions.CanStartIM(agentId) == true)
            {
                return true;
            }

            AddSystemMessage("Unable to start a conversation due to RLV restrictions.", ChatMessageKind.Notice);
            return false;
        }

        /// <summary>Whether the user may edit these objects; says why not in the transcript.</summary>
        public bool RlvPermitsEditing(IEnumerable<Guid> objectIds)
        {
            if (_rlv is not { Enabled: true } rlv || objectIds.All(rlv.CanEdit) == true)
            {
                return true;
            }

            AddSystemMessage("Unable to edit this object due to RLV restrictions.", ChatMessageKind.Notice);
            return false;
        }

        /// <summary>
        /// What the client does by itself with a teleport offer or request under the restrictions; the viewer then
        /// says so instead of prompting.
        /// </summary>
        private bool HandleRlvTeleportMessage(TeleportMessageEvent message)
        {
            if (_rlv is not { } rlv)
            {
                return false;
            }

            var name = RlvNameFor(message.SenderId, message.SenderName);
            var offer = message.Kind == TeleportMessageKind.Offer;
            switch (rlv.GetTeleportHandling(message))
            {
                case RlvTeleportHandling.Refused:
                {
                    AddSystemMessage(
                        offer
                            ? $"A teleport offer from {name} was refused due to RLV restrictions."
                            : $"A teleport request from {name} was refused due to RLV restrictions.",
                        ChatMessageKind.Notice);
                    return true;
                }
                case RlvTeleportHandling.Accepted:
                {
                    AddSystemMessage(
                        offer
                            ? $"Accepting a teleport offer from {name} (RLV)."
                            : $"Offering {name} a teleport in answer to their request (RLV).",
                        ChatMessageKind.Notice);
                    return true;
                }
                default:
                {
                    return false;
                }
            }
        }

        /// <summary>What a line of the user's nearby chat becomes under the restrictions, for the local echo.</summary>
        private string? RlvEchoForNearbyChat(string text, NearbyChatKind kind, int channel)
        {
            if (_rlv?.PreviewNearbyChat(text, kind, channel) is not { } preview)
            {
                return text;
            }

            return preview.Send == true ? preview.Text : null;
        }

        private (string? Text, NearbyChatKind Kind) RlvEchoForNearbyChat(string text, NearbyChatKind kind)
        {
            if (_rlv?.PreviewNearbyChat(text, kind) is not { } preview)
            {
                return (text, kind);
            }

            var sentKind = preview.Volume switch
            {
                RlvChatVolume.Whisper => NearbyChatKind.Whisper,
                RlvChatVolume.Shout => NearbyChatKind.Shout,
                _ => NearbyChatKind.Normal,
            };
            return (preview.Send == true ? preview.Text : null, sentKind);
        }

        /// <summary>Runs an RLV command line as if an object had sent it (diagnostics and tests).</summary>
        public async Task<bool> RunRlvCommandAsync(string command, Guid senderId, string senderName, CancellationToken token)
        {
            if (_rlv is not { Enabled: true } rlv)
            {
                throw new InvalidOperationException("RLV is off.");
            }

            return await rlv.ProcessCommandAsync(command, senderId, senderName, token).ConfigureAwait(false);
        }

        /// <summary>Turns RLV on or off for the session and remembers it, as the preference does.</summary>
        public void SetRlvEnabled(bool enabled)
        {
            _settings.RlvEnabled = enabled;
            _settings.Save();
            ApplyRlvPreference();
        }

        /// <summary>The state diagnostics reads: restrictions, what they allow, and the recent commands.</summary>
        public object RlvSnapshot()
        {
            RlvCommandResult[] log;
            lock (_rlvLogGate)
            {
                log = _rlvCommandLog.ToArray();
            }

            if (_rlv is not { } rlv)
            {
                return new { connected = false, enabled = false, preference = _settings.RlvEnabled };
            }

            var permissions = rlv.Permissions;
            return new
            {
                connected = true,
                enabled = rlv.Enabled,
                preference = _settings.RlvEnabled,
                enforce = rlv.EnforceRestrictions,
                version = RlvService.RLVVersion,
                status = RlvStatusText,
                restrictions = rlv.Restrictions.FindRestrictions()
                    .Select(restriction => new
                    {
                        behaviour = restriction.OriginalBehavior.ToString(),
                        sender = restriction.Sender,
                        senderName = restriction.SenderName,
                        args = restriction.Args.Select(arg => Convert.ToString(arg, System.Globalization.CultureInfo.InvariantCulture)).ToArray(),
                    })
                    .ToArray(),
                allows = new
                {
                    sendChat = permissions.CanSendChat(),
                    fly = permissions.CanFly(),
                    sit = permissions.CanSit(),
                    unsit = permissions.CanUnsit(),
                    teleportLocation = permissions.CanTpLoc(),
                    teleportLandmark = permissions.CanTpLm(),
                    showInventory = permissions.CanShowInv(),
                    showWorldMap = permissions.CanShowWorldMap(),
                    showMiniMap = permissions.CanShowMiniMap(),
                    showLocation = permissions.CanShowLoc(),
                    showNames = permissions.CanShowNames(null),
                    showNameTags = permissions.CanShowNameTags(null),
                    rez = permissions.CanRez(),
                    setGroup = permissions.CanSetGroup(),
                    heldInSeat = rlv.IsHeldInSeat,
                },
                shown = new
                {
                    region = RegionSummary,
                    nameTags = WorldShowNameTags,
                },
                commands = log
                    .TakeLast(50)
                    .Select(entry => new
                    {
                        time = entry.Time,
                        command = entry.Command,
                        sender = entry.SenderId,
                        senderName = entry.SenderName,
                        succeeded = entry.Succeeded,
                        error = entry.Error?.Message,
                    })
                    .ToArray(),
            };
        }

        /// <summary>
        /// What the viewer supplies to the RLV client: its own sit and stand flow, so the seat state and the status
        /// line follow a force command the way they follow the user's own clicks.
        /// </summary>
        private sealed class RlvViewerHost(MainViewModel owner) : IRlvHost
        {
            public bool? IsSitting => owner.IsSeated;

            public Task<bool> StandAsync(CancellationToken cancellationToken)
            {
                return RunOnUiAsync(owner.StandAsync);
            }

            public Task<bool> SitOnGroundAsync(CancellationToken cancellationToken)
            {
                return RunOnUiAsync(owner.SitGroundAsync);
            }

            public Task<bool> SitAsync(Guid objectId, CancellationToken cancellationToken)
            {
                return RunOnUiAsync(() => owner.SitOnObjectAsync(objectId, "the object"));
            }

            public void OutfitChanged(OutfitChangeResult result)
            {
                Dispatcher.UIThread.Post(() => owner.RlvOutfitChanged?.Invoke(owner, result));
            }

            private async Task<bool> RunOnUiAsync(Func<Task> action)
            {
                if (owner._rlv is not { } rlv)
                {
                    return false;
                }

                // The dispatcher does not carry the force-command scope across threads, so it is opened again there
                await Dispatcher.UIThread.InvokeAsync(() => rlv.RunAsForceCommandAsync(action));
                return true;
            }
        }

        /// <summary>Raised on the UI thread after a script changed the outfit, with the outfit as it now stands.</summary>
        public event EventHandler<OutfitChangeResult>? RlvOutfitChanged;
    }

    /// <summary>Things the viewer opens or shows that an RLV restriction can take away.</summary>
    public enum RlvViewerFeature
    {
        Inventory,
        WorldMap,
        MiniMap,
        Notecard,
        Script,
        Texture,
        NearbyList,
        StartInstantMessage,
    }
}
