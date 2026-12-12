using System.Collections.ObjectModel;
using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private void OnClientEvent(object? sender, ClientEvent clientEvent)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                HandleClientEvent(clientEvent);
            }
            finally
            {
                var elapsed = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                Interlocked.Exchange(ref _lastClientEventMilliseconds, elapsed);
                Interlocked.Add(ref _clientEventMilliseconds, elapsed);
                Interlocked.Increment(ref _clientEventCount);
            }
        }

        private void HandleClientEvent(ClientEvent clientEvent)
        {
            switch (clientEvent)
            {
                case ConnectionEvent connection:
                    HandleConnectionStage(connection);
                    break;
                case ConnectionFailureEvent failure:
                    StatusDetail = $"Connection failed during {failure.Stage} ({failure.Code}).";
                    break;
                case AssetCacheDiagnosticEvent cache:
                    DiagnosticsHub.Record("asset-cache", "Persistent asset cache operation failed; downloads remain available.", new { cache.Operation, cache.Message });
                    break;
                case RegionEnteredEvent entered:
                    HandleRegionEntered(entered);
                    break;
                case OutfitInitializationEvent outfit:
                    DiagnosticsHub.Record("outfit", "Outfit initialization stage changed.", new
                    {
                        stage = outfit.Stage.ToString(),
                        cofVersion = outfit.CofVersion,
                        error = outfit.ErrorCode?.ToString(),
                        message = outfit.Message,
                    });
                    break;
                case NeighborRegionAnnouncedEvent announced:
                    HandleNeighborAnnounced(announced);
                    break;
                case NeighborRegionReadyEvent ready:
                    HandleNeighborReady(ready);
                    break;
                case NeighborRegionClosedEvent closed:
                    HandleNeighborClosed(closed);
                    break;
                case LogoutEvent logout:
                    HandleLogout(logout);
                    break;
                case SimulatorKickEvent kick:
                    _ = HandleForcedDisconnectAsync($"You were disconnected by the region: {kick.Reason}");
                    break;
                case FrozenStateChangedEvent frozen:
                    AddSystemMessage(frozen.Frozen ? "You have been frozen by the region." : "You are no longer frozen.", ChatMessageKind.Notice);
                    Announcer.Announce(frozen.Frozen ? "You have been frozen by the region." : "You are no longer frozen.", AnnouncementPriority.Assertive);
                    break;
                case AvatarChangedEvent avatarChanged:
                    HandleAvatarChanged(avatarChanged);
                    break;
                case AvatarAnimationStateEvent avatarAnimation:
                    HandleAvatarAnimationState(avatarAnimation);
                    break;
                case ObjectChangedEvent objectChanged:
                    HandleRenderObjectChanged(objectChanged);
                    break;
                case ObjectMaterialOverrideEvent materialOverride:
                    HandleRenderMaterialOverride(materialOverride);
                    break;
                case TerrainPatchReceivedEvent terrainPatch:
                    HandleTerrainPatch(terrainPatch);
                    break;
                case RegionWindReceivedEvent wind:
                    HandleRegionWind(wind);
                    break;
                case SimulatorFeaturesReceivedEvent:
                    if (_session.Client is { } featureClient)
                    {
                        RefreshTerrainMaterial(featureClient);
                    }
                    break;
                case AvatarPositionEvent:
                    RefreshRenderCamera();
                    break;
                case CoarseLocationsUpdatedEvent coarse:
                    HandleCoarseLocations(coarse);
                    break;
                case MuteListEntryUpdatedEvent muteUpdated:
                    HandleMuteListEntryUpdated(muteUpdated.Entry);
                    break;
                case MuteListEntryRemovedEvent:
                case MuteListDownloadedEvent:
                case MuteListCacheLoadedEvent:
                case MuteListClearedEvent:
                    // Blocked residents are hidden from the 3D view (official AOA_INVISIBLE).
                    RefreshHiddenAvatars();
                    break;
                case SceneClearedEvent:
                    // A region crossing can deliver this after the new region's avatar updates. The
                    // radar and renderer are reset by RegionEntered instead, so leave current rows
                    // intact here instead of blanking them during the handoff.
                    break;

                case NearbyChatEvent chat:
                    HandleNearbyChat(chat);
                    break;
                case NearbyChatTypingEvent typing:
                    HandleNearbyTyping(typing);
                    break;
                case InstantMessageReceivedEvent instant:
                    HandleInstantMessage(instant);
                    break;
                case InstantMessageTypingEvent typing:
                    HandleInstantMessageTyping(typing);
                    break;
                case GroupChatMessageEvent groupChat:
                    HandleGroupChat(groupChat);
                    break;
                case ConferenceMessageReceivedEvent conferenceMessage:
                    HandleConferenceMessage(conferenceMessage);
                    break;
                case SystemInstantMessageEvent system:
                    HandleSystemMessage(system.Text, system.SenderName, system.Dialog);
                    break;
                case InstantMessageNoticeEvent notice:
                    HandleSystemMessage(
                        string.IsNullOrWhiteSpace(notice.Url) ? notice.Text : $"{notice.Text} ({notice.Url})",
                        notice.SenderName,
                        notice.Dialog);
                    break;
                case ObjectInstantMessageEvent objectMessage:
                    HandleObjectMessage(objectMessage);
                    break;
                case DoNotDisturbMessageEvent doNotDisturb:
                    HandleDoNotDisturb(doNotDisturb);
                    break;
                case ChatDeliveryUnconfirmedEvent:
                    AddSystemMessage("The simulator did not confirm a recent chat delivery.", ChatMessageKind.Error);
                    break;
                case ChatSessionStartedEvent started:
                    HandleConferenceStarted(started);
                    break;
                case ConferenceInvitationAcceptedEvent accepted:
                    var acceptedConversation = FindConversationForSession(accepted.SessionId)
                        ?? GetOrCreateConferenceConversation(accepted.SessionId, null, select: false);
                    AddSystemMessage("You joined a conference.", ChatMessageKind.System);
                    _ = RefreshChatParticipantsAsync(accepted.SessionId, acceptedConversation);
                    break;
                case ConferenceInvitationEvent invitation:
                    HandleConferenceInvitation(invitation);
                    break;
                case ConferenceHistoryReceivedEvent history:
                    HandleChatHistory(history);
                    break;
                case ChatSessionParticipantsChangedEvent participants:
                    HandleChatParticipantsChanged(participants);
                    break;
                case ChatSessionForceClosedEvent closed:
                    HandleConferenceClosed(closed);
                    break;
                case ChatSessionEventFailedEvent failed:
                    AddSystemMessage($"Conference {failed.Event} failed: {failed.Error}", ChatMessageKind.Error);
                    break;

                case GroupNoticeEvent groupNotice:
                    HandleGroupNotice(groupNotice);
                    break;
                case GroupNoticePageEvent noticePage:
                    HandleGroupNoticePage(noticePage);
                    break;
                case RequestedGroupNoticeEvent requestedNotice:
                    GroupNoticeDetailReceived?.Invoke(this, requestedNotice.Notice);
                    break;
                case GroupInvitationEvent groupInvitation:
                    HandleGroupInvitation(groupInvitation);
                    break;
                case GroupMembershipEvent membership:
                    HandleGroupMembership(membership);
                    break;
                case GroupMembershipEndedEvent membershipEnded:
                    HandleGroupMembershipEnded(membershipEnded);
                    break;
                case ActiveGroupEvent activeGroup:
                    HandleActiveGroup(activeGroup);
                    break;

                case FriendshipOfferEvent friendshipOffer:
                    HandleFriendshipOffer(friendshipOffer);
                    break;
                case FriendshipAcceptedEvent friendshipAccepted:
                    HandleFriendshipAccepted(friendshipAccepted);
                    break;
                case FriendshipDeclinedEvent friendshipDeclined:
                    AddSystemMessage($"{friendshipDeclined.SenderName} declined your friendship offer.", ChatMessageKind.Notice);
                    Announcer.Announce($"{friendshipDeclined.SenderName} declined your friendship offer.", AnnouncementPriority.Polite);
                    break;
                case FriendshipTerminatedEvent friendshipEnded:
                    HandleFriendshipTerminated(friendshipEnded);
                    break;
                case FriendOnlineEvent online:
                    HandleFriendPresence(online.AgentIds, online: true);
                    break;
                case FriendOfflineEvent offline:
                    HandleFriendPresence(offline.AgentIds, online: false);
                    break;
                case FriendRightsChangedEvent rights:
                    HandleFriendRights(rights);
                    break;
                case FriendLocationEvent location:
                    HandleFriendLocation(location);
                    break;
                case FriendCoarseLocationEvent coarseLocation:
                    HandleFriendCoarseLocation(coarseLocation);
                    break;
                case CallingCardOfferedEvent cardOffer:
                    HandleCallingCardOffer(cardOffer);
                    break;
                case CallingCardResponseEvent cardResponse:
                    AddSystemMessage(cardResponse.Accepted ? "The calling card was accepted." : "The calling card was declined.", ChatMessageKind.Notice);
                    break;
                case InventoryOfferEvent inventoryOffer:
                    HandleInventoryOffer(inventoryOffer);
                    break;
                case InventoryOfferResponseEvent inventoryOfferResponse:
                    HandleInventoryOfferResponse(inventoryOfferResponse);
                    break;
                case InventoryOfferHandledEvent inventoryOfferHandled:
                    AddSystemMessage(
                        inventoryOfferHandled.Accepted ? "The inventory offer was accepted." : "The inventory offer was declined.",
                        ChatMessageKind.Notice);
                    break;

                case ScriptDialogRequestEvent dialog:
                    HandleScriptDialog(dialog);
                    break;
                case ScriptDialogRequestClosedEvent dialogClosed:
                    HandleScriptDialogClosed(dialogClosed);
                    break;
                case ScriptPermissionRequestEvent permission:
                    HandleScriptPermissionRequest(permission);
                    break;
                case ScriptPermissionRequestClosedEvent permissionClosed:
                    HandleScriptPermissionClosed(permissionClosed);
                    break;
                case ScriptControlsChangedEvent controls:
                    HandleScriptControls(controls);
                    break;
                case ScriptControlReleaseRequestedEvent:
                    AddSystemMessage("You released the controls taken by a script.", ChatMessageKind.System);
                    break;
                case ScriptPermissionRevocationRequestedEvent revocation:
                    HandleScriptPermissionRevocation(revocation);
                    break;
                case ScriptTeleportRequestedEvent scriptTeleport:
                    HandleScriptTeleport(scriptTeleport);
                    break;
                case LoadUrlRequestedEvent loadUrl:
                    HandleLoadUrl(loadUrl);
                    break;
                case UrlFloaterRequestedEvent floater:
                    HandleUrlFloater(floater);
                    break;
                case SimulatorAlertEvent alert:
                    HandleSimulatorAlert(alert);
                    break;
                case SimulatorErrorEvent error:
                    AddSystemMessage($"{error.System}: {error.Message} (code {error.Code}).", ChatMessageKind.Error);
                    Announcer.Announce($"{error.System}: {error.Message}", AnnouncementPriority.Assertive);
                    break;
                case FeatureDisabledEvent disabled:
                    AddSystemMessage($"The grid reported that a feature is disabled: {disabled.ErrorMessage}", ChatMessageKind.Notice);
                    break;

                case TeleportMessageEvent teleportMessage:
                    HandleTeleportMessage(teleportMessage);
                    break;
                case TeleportLureBlockedEvent blocked:
                    HandleTeleportLureBlocked(blocked);
                    break;
                case TeleportProgressEvent progress:
                    HandleTeleportProgress(progress);
                    break;
                case RemoteTeleportStartedEvent:
                    StatusDetail = "Teleport started.";
                    Announcer.Announce("Teleport started.", AnnouncementPriority.Polite);
                    break;
                case RemoteTeleportAcceptedEvent acceptedTeleport:
                    HandleRemoteTeleportAccepted(acceptedTeleport);
                    break;
                case RemoteTeleportCancelledEvent cancelledTeleport:
                    _nextRegionEntryIsTeleport = false;
                    StatusDetail = $"Teleport cancelled ({cancelledTeleport.Code}).";
                    Announcer.Announce("The teleport was cancelled.", AnnouncementPriority.Polite);
                    break;
                case LocalTeleportCompletedEvent local:
                    HandleLocalTeleportCompleted(local);
                    break;
                case LocalTeleportUnconfirmedEvent unconfirmed:
                    StatusDetail = $"Local teleport not confirmed ({unconfirmed.Code}).";
                    break;
                case RegionTransitionStartedEvent transition:
                    // Crossings are seamless and must not raise the teleport cover; a simulator
                    // teleport re-streams the whole scene and does.
                    _nextRegionEntryIsTeleport = transition.Kind.Contains("Teleport", StringComparison.OrdinalIgnoreCase);
                    StatusDetail = $"Entering a new region ({transition.Kind}).";
                    break;

                case MoneyBalanceUpdatedEvent money:
                    Balance = money.Balance.Amount;
                    break;
                case ObjectPayPriceEvent payPrice:
                    HandleObjectPayPrice(payPrice);
                    break;

                case ParcelPropertiesReceivedEvent parcel:
                    HandleParcelProperties(parcel);
                    break;
                case SimStatsReceivedEvent stats:
                    HandleSimStats(stats);
                    break;
                case WorldTimeReceivedEvent worldTime:
                    HandleWorldTime(worldTime);
                    break;
                case RegionEconomyEvent economy:
                    HandleRegionEconomy(economy);
                    break;

                case AgentNamesResolvedEvent names:
                    HandleResolvedAgentNames(names);
                    break;
                case GroupNamesResolvedEvent groupNames:
                    HandleResolvedGroupNames(groupNames);
                    break;
                case DisplayNameUpdatedEvent displayName:
                    HandleDisplayNameUpdated(displayName);
                    break;
                case DisplayNameRefreshedEvent refreshed:
                    HandleDisplayNameRefreshed(refreshed);
                    break;

                case InventoryFolderNotifiedEvent:
                case InventoryItemNotifiedEvent:
                case InventoryItemRemovedEvent:
                case InventoryItemsMovedEvent:
                case InventoryFoldersRemovedEvent:
                case InventoryAisDeltaEvent:
                    HandleInventoryNotification();
                    break;

                case AvatarAppearanceReceivedEvent avatarAppearance:
                    ApplyAvatarHoverHeight(avatarAppearance.AvatarId, avatarAppearance.Appearance.HoverHeight);
                    ApplyAvatarAppearance(
                        avatarAppearance.AvatarId,
                        avatarAppearance.Appearance.TextureEntry,
                        avatarAppearance.Appearance.VisualParameters);
                    break;
                case SelfAppearanceReceivedEvent selfAppearance:
                    // The self appearance can arrive while the session connect is still completing,
                    // before the view model has copied SelfId. Fall back to the client's agent id so
                    // the appearance is not cached under an empty id and lost.
                    var selfAppearanceId = _selfId;
                    if (selfAppearanceId == Guid.Empty && _session.Client is { } appearanceClient)
                    {
                        selfAppearanceId = appearanceClient.Avatar.Id;
                    }
                    if (selfAppearanceId == Guid.Empty)
                    {
                        selfAppearanceId = _session.SelfId;
                    }
                    DiagnosticsHub.Record("avatar-appearance", "Self appearance received.", new
                    {
                        avatarId = selfAppearanceId,
                        appearanceVersion = selfAppearance.Appearance.AppearanceVersion,
                        cofVersion = selfAppearance.Appearance.CofVersion,
                        textureEntryBytes = selfAppearance.Appearance.TextureEntry.Length,
                        visualParameterBytes = selfAppearance.Appearance.VisualParameters.Length,
                    });
                    var cofChanged = _selfCofVersion != selfAppearance.Appearance.CofVersion;
                    _selfCofVersion = selfAppearance.Appearance.CofVersion;
                    ApplyAvatarHoverHeight(selfAppearanceId, selfAppearance.Appearance.HoverHeight);
                    ApplyAvatarAppearance(
                        selfAppearanceId,
                        selfAppearance.Appearance.TextureEntry,
                        selfAppearance.Appearance.VisualParameters,
                        cofChanged);
                    StatusDetail = "Appearance applied.";
                    break;
                case HomeLocationUpdatedEvent home:
                    HandleHomeLocationUpdated(home);
                    break;
                case HoverHeightUpdatedEvent hover:
                    ApplySelfHoverPreference(hover.HoverHeight);
                    break;
            }
        }

        private void HandleConnectionStage(ConnectionEvent connection)
        {
            var text = connection.Stage switch
            {
                ConnectionStage.Authenticating => "Authenticating with the grid…",
                ConnectionStage.LoginAccepted => "Login accepted; requesting capabilities…",
                ConnectionStage.SeedGranted => "Capabilities granted; opening the simulator circuit…",
                ConnectionStage.CircuitEstablished => "Simulator circuit established.",
                ConnectionStage.RegionHandshakeReceived => "Region handshake received.",
                ConnectionStage.RegionHandshakeAcknowledged => "Region handshake acknowledged.",
                ConnectionStage.MovementRequested => "Confirming the initial position…",
                ConnectionStage.MovementConfirmed => "Position confirmed.",
                ConnectionStage.RegionEntered => "Region entered.",
                ConnectionStage.Disconnecting => "Signing out…",
                ConnectionStage.Closed => "Connection closed.",
                _ => connection.Stage.ToString(),
            };
            StatusDetail = text;
            if (State == SessionState.Connecting)
            {
                ConnectionStatus = "Connecting";
                Login.ReportStage(text);
            }

            if (connection.Stage == ConnectionStage.Closed && State == SessionState.Connected)
            {
                _ = HandleForcedDisconnectAsync("The connection to the region closed.");
            }
        }

        private void HandleRegionEntered(RegionEnteredEvent entered)
        {
            var previous = RegionName;
            RegionName = entered.Name;
            RenderScene.ClearPreservingSelfAvatar(_selfId);
            BeginRenderLoadTimeline();
            if (_nextRegionEntryIsTeleport == true)
            {
                _nextRegionEntryIsTeleport = false;
                BeginWorldSettling();
            }
            // Avatar appearance is keyed by the global avatar UUID and stays valid across region
            // crossings. Keeping it lets re-observed avatars rebuild immediately instead of
            // rendering as untextured proxies until the simulator resends their appearance.
            BeginPresenceSeeding();
            ForceParcelRefresh();
            if (State == SessionState.Connected)
            {
                AddSystemMessage($"Entered region {entered.Name}.", ChatMessageKind.System);
                if (previous != "No region" && previous != entered.Name)
                {
                    Announcer.Announce($"Entered region {entered.Name}.", AnnouncementPriority.Polite);
                }
            }
        }

        private void HandleLogout(LogoutEvent logout)
        {
            if (State == SessionState.Connecting || State == SessionState.Connected)
            {
                _ = HandleForcedDisconnectAsync(logout.Outcome switch
                {
                    LogoutOutcome.TimedOut => "The session ended without a logout confirmation.",
                    LogoutOutcome.TransportClosed => "The connection closed.",
                    _ => "You have been signed out.",
                });
            }
        }

        private async Task HandleForcedDisconnectAsync(string reason)
        {
            if (State is SessionState.Disconnected or SessionState.Disconnecting)
            {
                return;
            }

            State = SessionState.Disconnecting;
            ConnectionStatus = "Disconnected";
            AddSystemMessage(reason, ChatMessageKind.Error);
            Announcer.Announce(reason, AnnouncementPriority.Assertive);
            await _session.TeardownAsync().ConfigureAwait(true);
            EndSessionState(reason, preserveChat: true);
            DisconnectedNoticeRequested?.Invoke(this, reason);
        }

        private void HandleSystemMessage(string text, string sender, InstantDialog dialog)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            var kind = dialog switch
            {
                InstantDialog.DoNotDisturb or InstantDialog.MessageBox => ChatMessageKind.Notice,
                _ => ChatMessageKind.Server,
            };
            var senderName = string.IsNullOrWhiteSpace(sender) ? "Second Life" : sender.Trim();
            AddSystemMessage(text, kind, senderName);
            if (_settings.AnnounceSystemMessages == true)
            {
                Announcer.Announce(text, AnnouncementPriority.Polite);
            }
        }

        private void HandleObjectMessage(ObjectInstantMessageEvent message)
        {
            var objectId = message.ObjectId ?? Guid.Empty;
            var sender = message.ObjectName;
            var ownerId = message.OwnerId;
            if (_objectMap.TryGetValue(objectId, out var radarObject))
            {
                if (string.IsNullOrWhiteSpace(sender))
                {
                    sender = radarObject.Name;
                }

                if (ownerId == Guid.Empty)
                {
                    ownerId = radarObject.OwnerId;
                }
            }

            if (string.IsNullOrWhiteSpace(sender))
            {
                sender = "Unnamed object";
            }

            var kind = message.IsAlert ? ChatMessageKind.Error : ChatMessageKind.Notice;
            AddMessageTo(
                _nearbyConversation,
                sender,
                objectId,
                message.Text,
                kind,
                markUnread: true,
                isOwn: false,
                senderKind: ChatSenderKind.Object,
                ownerId: ownerId);
            if (_settings.AnnounceNotifications == true)
            {
                Announcer.Announce(
                    message.IsAlert
                        ? $"Object {sender} sent an alert: {message.Text}"
                        : $"Object {sender} sent a notice: {message.Text}",
                    message.IsAlert ? AnnouncementPriority.Assertive : AnnouncementPriority.Polite);
            }
        }

        private void HandleDoNotDisturb(DoNotDisturbMessageEvent message)
        {
            var conversation = GetOrCreateDirectConversation(message.SenderId, message.SenderName, select: false);
            AddMessageTo(conversation, message.SenderName, message.SenderId, message.Text, ChatMessageKind.Notice, markUnread: false, isOwn: false);
            if (_settings.AnnounceNotifications == true)
            {
                Announcer.Announce($"{message.SenderName} is away: {message.Text}", AnnouncementPriority.Polite);
            }
        }

        private void HandleConferenceStarted(ChatSessionStartedEvent started)
        {
            var conversation = FindConversationForSession(started.SessionId)
                ?? GetOrCreateConferenceConversation(started.SessionId, null, select: false);
            if (conversation.Kind == ConversationKind.Conference)
            {
                AddMessageTo(conversation, "System", Guid.Empty, "The conference session started.", ChatMessageKind.System, markUnread: false, isOwn: false);
            }
            else
            {
                _groupChatSessionIds[started.SessionId] = conversation.TargetId;
            }

            _ = RefreshChatParticipantsAsync(started.SessionId, conversation);
        }

        private void HandleConferenceClosed(ChatSessionForceClosedEvent closed)
        {
            var conversation = FindConversationForSession(closed.SessionId)
                ?? Conversations.FirstOrDefault(candidate => candidate.TargetId == closed.SessionId
                    && candidate.Kind is ConversationKind.Conference or ConversationKind.Group);
            if (conversation is not null)
            {
                conversation.SetParticipants([]);
                AddMessageTo(conversation, "System", Guid.Empty, $"The conference ended: {closed.Reason}", ChatMessageKind.System, markUnread: false, isOwn: false);
            }

            if (_settings.AnnounceNotifications == true)
            {
                Announcer.Announce($"A conference ended: {closed.Reason}", AnnouncementPriority.Polite);
            }
        }

        private void HandleParcelProperties(ParcelPropertiesReceivedEvent parcel)
        {
            if (parcel.Parcel.RequestResult != 0)
            {
                return;
            }

            ParcelName = string.IsNullOrWhiteSpace(parcel.Parcel.Name) ? "Unnamed parcel" : parcel.Parcel.Name;
            ParcelSummary = $"{parcel.Parcel.Area:N0} m²";
            CurrentParcel = parcel.Parcel;
            OnPropertyChanged(nameof(ParcelMusicText));
        }

        private void HandleHomeLocationUpdated(HomeLocationUpdatedEvent home)
        {
            StatusDetail = "Home location updated.";
        }
    }
}
