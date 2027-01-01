using LibFopSLop.Avalonia.Audio;
using System.Collections.ObjectModel;
using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>Said when a teleport begins; a small screen shows its progress instead.</summary>
        public const string TeleportStartedText = "Teleport started.";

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
            NoteCrashReportEvent(clientEvent);
            if (HoldForSignIn(clientEvent))
            {
                return;
            }

            _editorLink?.Observe(clientEvent);
            switch (clientEvent)
            {
                case ConnectionEvent connection:
                    HandleConnectionStage(connection);
                    break;
                case ConnectionFailureEvent failure:
                    _lossReason = failure.Code == "NetworkAddressChanged" ? NetworkChangedText : null;
                    StatusDetail = $"Connection failed during {failure.Stage} ({failure.Code}).";
                    DiagnosticsHub.Record("connection", "Connection failed.", new { stage = failure.Stage.ToString(), failure.Code, failure.HttpStatus, socket = failure.SocketError?.ToString(), failure.Circuit });
                    break;
                case OfflineMessageReceivedEvent { Message: var stored }:
                    // How the grid stores each kind of message, never what it says
                    DiagnosticsHub.Record("offline-message", "Message from while signed out.", new
                    {
                        dialog = ((InstantDialog)stored.Dialog).ToString(),
                        stored.FromAgentId,
                        stored.FromGroup,
                        stored.Offline,
                        transactionId = stored.TransactionId,
                        assetId = stored.AssetId,
                        bucketLength = stored.BinaryBucket.Length,
                        bucket = stored.Dialog == (int)InstantDialog.Direct ? string.Empty : Convert.ToHexString(stored.BinaryBucket.Span[..Math.Min(64, stored.BinaryBucket.Length)]),
                        hasMetadata = stored.Metadata is not null,
                    });
                    break;
                case CapabilitiesGrantedEvent granted:
                    RecordCapabilities("Capabilities granted.", granted.Names);
                    break;
                case CapabilitiesRefreshedEvent refreshed:
                    RecordCapabilities("Capabilities refreshed.", refreshed.Names);
                    break;
                case CapabilityRefreshFailedEvent refreshFailed:
                    DiagnosticsHub.Record("connection", "Capability request failed.", new { refreshFailed.Code, refreshFailed.HttpStatus, refreshFailed.NextAttempt });
                    if (State == SessionState.Connecting && refreshFailed.NextAttempt > 0)
                    {
                        // LoginRetrySeedCapGrant
                        StatusDetail = $"The region did not answer; asking for its capabilities again, attempt {refreshFailed.NextAttempt}…";
                        Login.ReportStage(StatusDetail);
                    }

                    break;
                case AssetCacheDiagnosticEvent cache:
                    DiagnosticsHub.Record("asset-cache", "Persistent asset cache operation failed; downloads remain available.", new { cache.Operation, cache.Message });
                    break;
                case RegionEnteredEvent entered:
                    HideTeleportStrip();
                    HandleRegionEntered(entered);
                    break;
                case ParcelOverlayUpdatedEvent parcelOverlay:
                    HandleParcelOverlayUpdated(parcelOverlay);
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
                case NeighborSimulatorFeaturesReceivedEvent neighbourFeatures:
                    // AI-first observability: each region advertises its own feature set, and the viewer uses
                    // it for per-object decisions (physics shape types) across a border.
                    DiagnosticsHub.Record("neighbor", "Child region simulator features received.", new
                    {
                        regionHandle = neighbourFeatures.RegionHandle,
                        avatarHoverHeight = neighbourFeatures.Features.AvatarHoverHeightEnabled,
                        pbrTerrain = neighbourFeatures.Features.PbrTerrainEnabled,
                        gltf = neighbourFeatures.Features.GltfEnabled,
                        physicsShapeTypes = neighbourFeatures.Features.PhysicsShapeTypes,
                        maxMaterialsPerTransaction = neighbourFeatures.Features.MaxMaterialsPerTransaction,
                    });
                    break;
                case NeighborSimulatorFeaturesUnavailableEvent neighbourFeaturesUnavailable:
                    DiagnosticsHub.Record("neighbor", "Child region simulator features unavailable.", new
                    {
                        regionHandle = neighbourFeaturesUnavailable.RegionHandle,
                        code = neighbourFeaturesUnavailable.Code,
                    });
                    break;
                case NeighborEnvironmentReceivedEvent neighbourEnvironment:
                    // Each region's ExtEnvironment document can differ. The renderer keeps the child
                    // document on the neighbour link so a crossing can start its sky/water blend from
                    // the destination region's own document instead of waiting for the agent capsule.
                    DiagnosticsHub.Record("neighbor", "Child region environment received.", new
                    {
                        regionHandle = neighbourEnvironment.RegionHandle,
                        name = neighbourEnvironment.Settings.Name,
                        isDefault = neighbourEnvironment.Settings.IsDefault,
                        dayLength = neighbourEnvironment.Settings.DayLength,
                        dayOffset = neighbourEnvironment.Settings.DayOffset,
                        tracks = neighbourEnvironment.Settings.Tracks.Count,
                        dayAssetId = neighbourEnvironment.Settings.DayAssetId,
                    });
                    break;
                case NeighborEnvironmentUnavailableEvent neighbourEnvironmentUnavailable:
                    DiagnosticsHub.Record("neighbor", "Child region environment unavailable.", new
                    {
                        regionHandle = neighbourEnvironmentUnavailable.RegionHandle,
                        code = neighbourEnvironmentUnavailable.Code,
                    });
                    break;
                case EnvironmentPushReceivedEvent environmentPush:
                    HandleEnvironmentPush(environmentPush);
                    break;
                case ExperiencePermissionChangedEvent experiencePermission:
                    HandleExperiencePermissionChanged(experiencePermission);
                    break;
                case CurrentOutfitChangedEvent outfitChanged:
                    CurrentOutfitChanged?.Invoke(this, outfitChanged.CurrentOutfit);
                    break;
                case LogoutEvent logout:
                    HandleLogout(logout);
                    break;
                case SimulatorKickEvent kick:
                    _ = HandleForcedDisconnectAsync($"You were disconnected by the region: {kick.Reason}", isLost: false);
                    break;
                case FrozenStateChangedEvent frozen:
                    AddSystemMessage(frozen.Frozen ? "You have been frozen by the region." : "You are no longer frozen.", ChatMessageKind.Notice);
                    Announcer.Announce(frozen.Frozen ? "You have been frozen by the region." : "You are no longer frozen.", AnnouncementPriority.Assertive);
                    break;
                case AvatarChangedEvent avatarChanged:
                    HandleAvatarChanged(avatarChanged);
                    break;
                case AvatarAnimationStateEvent avatarAnimation:
                    ObserveTypingAnimation(avatarAnimation.State);
                    HandleAvatarAnimationState(avatarAnimation);
                    ObserveOwnAnimations(avatarAnimation.State);
                    break;
                case OwnAnimationEndedEvent ended:
                    _animationOverrider.Ended(ended.AnimationId);
                    DiagnosticsHub.Record("animation", "An own animation ran out and was stopped.", new { ended.AnimationId, seconds = ended.Length.TotalSeconds });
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
                case MuteListAutoRemovedEvent unblocked:
                    _ = TellAutomaticUnblockAsync(unblocked);
                    break;
                case GestureLoadFailedEvent gestureFailed:
                    DiagnosticsHub.Record("gestures", "A gesture could not be loaded.", gestureFailed);
                    if (gestureFailed.IsPassing == false || _tellsPassingGestureTroubles)
                    {
                        NoteGestureLoadFailed(gestureFailed.ItemId);
                    }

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

                case ViewerEffectReceivedEvent effect:
                    HandleViewerEffect(effect);
                    break;

                case ObjectAnimationSignaledEvent objectAnimation:
                    // Animesh/control-avatar animation state. Playback feeds GET /animesh and the
                    // viewport's per-object skin palettes.
                    HandleObjectAnimationSignal(objectAnimation.State);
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
                case ChatDeliveryUnconfirmedEvent unconfirmed:
                    NoteUndelivered(unconfirmed);
                    break;
                case ChatSessionStartedEvent started:
                    HandleConferenceStarted(started);
                    break;
                case ConferenceInvitationAcceptedEvent accepted:
                    if (IsClosedQuietSession(accepted.SessionId))
                    {
                        break;
                    }

                    var acceptedConversation = FindConversationForSession(accepted.SessionId)
                        ?? GetOrCreateConferenceConversation(accepted.SessionId, null, select: false);
                    AddSystemMessage("You joined a conference.", ChatMessageKind.System);
                    _ = RefreshChatParticipantsAsync(accepted.SessionId, acceptedConversation);
                    break;
                case ConferenceInvitationEvent invitation:
                    HandleConferenceInvitation(invitation);
                    break;
                case VoiceCallInvitationEvent voiceInvitation:
                    HandleVoiceCallInvitation(voiceInvitation);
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
                    _ = PassNoticeOnAsync(requestedNotice.Notice);
                    break;
                case GroupInvitationEvent groupInvitation:
                    HandleGroupInvitation(groupInvitation);
                    break;
                case GroupMembershipEvent membership:
                    HandleGroupMembership(membership);
                    break;
                case SimulatorEvent { Message: { } queued }:
                    // Other bodies can hold capability addresses, which are secrets
                    if (queued.Name.Contains("Group", StringComparison.Ordinal))
                    {
                        DiagnosticsHub.Record("event-queue", queued.Name, new { body = LibFopSLop.Protocol.LlsdXml.Write(queued.Body) });
                    }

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
                case InventoryOfferHandledEvent answered when _answeredInventoryOffers.Remove(answered.TransactionId):
                    // Said where it was answered, with the item's name and folder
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
                case RemoteTeleportStartedEvent when IsTeleportCalledOff:
                    break;
                case RemoteTeleportStartedEvent startedTeleport:
                    ShowTeleportStage(DescribeTeleportStage("sending_dest"), startedTeleport.TeleportFlags);
                    // process_teleport_start / teleportCore: UISndTeleportOut as the teleport begins.
                    PlayUiSoundEvent(SoundIds.UiTeleportOut, "teleport");
                    StatusDetail = TeleportStartedText;
                    Announcer.Announce(TeleportStartedText, AnnouncementPriority.Polite);
                    break;
                case RemoteTeleportAcceptedEvent acceptedTeleport:
                    HandleRemoteTeleportAccepted(acceptedTeleport);
                    break;
                case TeleportRatingRefusedEvent refusedRating:
                    _ = HandleTeleportRatingRefusedAsync(refusedRating);
                    break;
                case TeleportRegionFullEvent full:
                    OfferTeleportRetry(full);
                    break;
                case RemoteTeleportCancelledEvent cancelledTeleport:
                    HandleRemoteTeleportCancelled(cancelledTeleport);
                    break;
                case LocalTeleportCompletedEvent local:
                    HideTeleportStrip();
                    // teleportCore plays UISndTeleportOut for local teleports too; they complete almost at once.
                    PlayUiSoundEvent(SoundIds.UiTeleportOut, "localTeleport");
                    HandleLocalTeleportCompleted(local);
                    break;
                case LocalTeleportUnconfirmedEvent unconfirmed:
                    HideTeleportStrip();
                    StatusDetail = $"Local teleport not confirmed ({unconfirmed.Code}).";
                    break;
                case RegionTransitionStartedEvent transition:
                    // Crossings are seamless and must not raise the teleport cover; a simulator
                    // teleport re-streams the whole scene and does. Collision walls describe the
                    // region being left, so they go with it.
                    RenderBanLines = null;
                    _nextRegionEntryIsTeleport = transition.Kind.Contains("Teleport", StringComparison.OrdinalIgnoreCase);
                    if (_nextRegionEntryIsTeleport && _lastSeenLocation is { } left)
                    {
                        RememberTeleportOrigin(left.RegionHandle, left.Position);
                    }

                    StatusDetail = $"Entering a new region ({transition.Kind}).";
                    break;

                case MoneyBalanceUpdatedEvent money:
                {
                    var previousBalance = Balance;
                    Balance = money.Balance.Amount;
                    PlayBalanceChangeSound(previousBalance, money.Balance.Amount);
                    if (money.Balance.Transaction is { } transaction)
                    {
                        NotePayment(money.Balance, transaction);
                        _ = NotifyPaymentAsync(money.Balance, transaction);
                    }

                    break;
                }
                case SimHealthEvent health:
                    HandleSimHealth(health);
                    break;
                case ObjectPayPriceEvent:
                    // An answer that came after its pay window was closed
                    break;

                case ParcelPropertiesReceivedEvent parcel:
                    HandleParcelProperties(parcel);
                    break;
                case ParcelObjectOwnersReceivedEvent owners:
                    ParcelObjectOwnersReceived?.Invoke(this, owners);
                    break;
                case ObjectsOutlinedEvent outlined:
                    OutlineObjects(outlined.Replace ? outlined.ObjectIds : [.. _outlinedObjects, .. outlined.ObjectIds]);
                    break;
                case ParcelCollisionReceivedEvent collision:
                    HandleParcelCollision(collision);
                    break;
                case SimStatsReceivedEvent stats:
                    HandleSimStats(stats);
                    break;
                case ExperienceLogReceivedEvent experienceLog:
                    HandleExperienceLog(experienceLog);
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
                case InventoryItemRefreshedEvent:
                case InventoryItemRemovedEvent:
                case InventoryItemsMovedEvent:
                case InventoryFoldersRemovedEvent:
                case InventoryObjectsRemovedEvent:
                case InventoryAisDeltaEvent:
                case InventoryFolderListChangedEvent:
                    NoteInventoryChange(clientEvent);
                    if (clientEvent is InventoryItemNotifiedEvent arrived)
                    {
                        NoteAcceptedArrival(arrived);
                        NoteObjectArrival(arrived);
                    }

                    break;

                case AvatarAppearanceReceivedEvent avatarAppearance:
                    ApplyAvatarHoverHeight(avatarAppearance.AvatarId, avatarAppearance.Appearance.HoverHeight);
                    RecordAvatarSimAttachments(avatarAppearance.AvatarId, avatarAppearance.Appearance.Attachments);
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
                case CollisionAlertEvent collisionAlert:
                    HandleCollisionAlert(collisionAlert);
                    break;
                case CameraFollowPropertiesEvent or CameraFollowActiveEvent or CameraFollowClearedEvent:
                    RefreshScriptedFollowCamera();
                    break;
                case AvatarSitResponseEvent sitResponse:
                    HandleSitCameraResponse(sitResponse);
                    LastSitResponse = new
                    {
                        objectId = sitResponse.ObjectId,
                        autoPilot = sitResponse.AutoPilot,
                        position = new[] { sitResponse.Position.X, sitResponse.Position.Y, sitResponse.Position.Z },
                        rotation = new[] { sitResponse.Rotation.X, sitResponse.Rotation.Y, sitResponse.Rotation.Z, sitResponse.Rotation.W },
                        forceMouselook = sitResponse.ForceMouselook,
                        cameraEye = new[] { sitResponse.CameraEye.X, sitResponse.CameraEye.Y, sitResponse.CameraEye.Z },
                        cameraAt = new[] { sitResponse.CameraAt.X, sitResponse.CameraAt.Y, sitResponse.CameraAt.Z },
                    };
                    DiagnosticsHub.Record("seating", "Sit response.", LastSitResponse);
                    break;
                case SoundTriggeredEvent soundTrigger:
                    HandleSoundTrigger(soundTrigger.Sound);
                    break;
                case AttachedSoundEvent attachedSound:
                    HandleAttachedSound(attachedSound);
                    break;
                case AttachedSoundGainChangedEvent attachedGain:
                    HandleAttachedSoundGain(attachedGain);
                    break;
                case SoundPreloadRequestedEvent preload:
                    HandleSoundPreload(preload);
                    break;
                case HoverHeightUpdatedEvent hover:
                    ApplySelfHoverPreference(hover.HoverHeight);
                    OnSelfHoverPreferenceChanged();
                    break;
            }
        }

        private static void RecordCapabilities(string message, IReadOnlyList<string> names)
        {
            DiagnosticsHub.Record("connection", message, new { count = names.Count, missing = RegionCapabilities.ViewerSeedNames.Except(names, StringComparer.Ordinal).ToArray() });
        }

        private void HandleConnectionStage(ConnectionEvent connection)
        {
            DiagnosticsHub.Record("connection", "Connection stage.", new { stage = connection.Stage.ToString() });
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

            // A WASD press made in the first moments after login can reach the session before the
            // movement controller accepts input. The key stays physically held, so its auto-repeat is
            // suppressed and the hold was never sent again; re-send it once movement is ready instead
            // of requiring the resident to release the key (or jump) first.
            if (connection.Stage is ConnectionStage.MovementConfirmed or ConnectionStage.RegionEntered)
            {
                ReapplyHeldMovementControls();
            }
        }

        // The handle whose frame the render scene is currently expressed in. Walking across a border
        // re-bases the scene by the 256 m delta instead of clearing it; see HandleRegionEntered.
        private ulong _renderRegionHandle;

        /// <summary>
        /// The region whose frame <see cref="RenderScene"/> uses. <see cref="HandleRegionEntered"/> switches it together
        /// with TranslateAll, on the UI thread like every render handler and the camera refresh. The library's current
        /// region changes as soon as a crossing starts, so converting against it placed the new region's updates (and
        /// the camera) 256 m off until RegionEntered arrived; a camera-driven static build then culled almost everything.
        /// </summary>
        internal ulong RenderFrameRegion(ulong fallback) => _renderRegionHandle != 0 ? _renderRegionHandle : fallback;

        /// <summary>The scene offset of a region-local position in <paramref name="regionHandle"/>; false when not streamed.</summary>
        internal bool TryGetRenderOffset(ulong regionHandle, ulong fallback, out Vector3 offset)
        {
            var frame = RenderFrameRegion(fallback);
            if (regionHandle == 0 || regionHandle == frame)
            {
                offset = Vector3.Zero;
                return true;
            }

            return WorldTerrainCoordinates.TryGetSceneOffset(frame, regionHandle, out offset);
        }

        /// <summary>Puts back what the session already knew of the new surroundings when the scene was cleared.</summary>
        private int RestoreKnownRegions()
        {
            var objects = _session.RequeueObservedObjects();
            foreach (var neighbor in _neighborWaterHeights.Keys.ToArray())
            {
                RefreshNeighborTerrainMaterial(neighbor);
            }

            DiagnosticsHub.Record("region", "Known objects queued for the new scene.", new { objects, neighbors = _neighborWaterHeights.Count });
            return objects;
        }

        private void HandleRegionEntered(RegionEnteredEvent entered)
        {
            var previous = RegionName;
            RegionName = entered.Name;
            SetAgentRegionFlags(entered.Flags);
            RefreshDoNotDisturbAfterArrival();
            NoteSimulatorVersion();
            if (HasReadFavoritePlaces == false)
            {
                _ = RefreshFavoritePlacesAsync();
            }

            var previousRegionHandle = _renderRegionHandle;
            EndRegionRestartOnRegionChange(entered.RegionHandle);
            if (previousRegionHandle == 0 || _nextRegionEntryIsTeleport)
            {
                // LLTeleportHistory records the login location and teleport arrivals, not walking crossings.
                BeginTeleportHistoryArrival(entered.RegionHandle, entered.Name);
                if (previousRegionHandle != 0)
                {
                    // Signing in tells them when it has read them
                    TellNotesAboutRegion(entered.Name);
                }
            }
            if (previousRegionHandle != entered.RegionHandle)
            {
                // Its places are counted from the region that is left
                StopCameraPath();
                lock (_avatarStateLock)
                {
                    // The frame switches with the scene shift under the same lock the animation tick reads it in.
                    _renderRegionHandle = entered.RegionHandle;
                    // Any pending animation tick captured the old scene frame; skip it and let the
                    // next pump re-capture from the shifted/replaced scene.
                    _avatarSessionEpoch++;
                    if (previousRegionHandle != 0
                        && WorldTerrainCoordinates.TryGetSceneOffset(
                            entered.RegionHandle,
                            previousRegionHandle,
                            out var regionShift))
                    {
                        // The streamed world already contains the destination region through its child agent;
                        // shift it into the new region's frame so the crossing is seamless. Clearing here left
                        // an empty-looking border until the simulator re-streamed terrain and objects, which it
                        // does not do for data a child agent already received.
                        RenderScene.TranslateAll(regionShift);
                        // The camera was placed in the old frame by this frame's FrameUpdating; a render before
                        // the next one would look at the shifted scene from 256 m away for a frame.
                        RefreshRenderCamera();
                        // Published avatar poses are in the old frame too, and the epoch bump discards the queued
                        // tick: pose once now so avatars are not culled 256 m away until the next 30 Hz tick.
                        RunAvatarAnimationTickInlineLocked();
                    }
                    else
                    {
                        RenderScene.ClearPreservingSelfAvatar(_selfId);
                        // Before anything of the new place is asked for; the retry sweep sees to the own avatar's.
                        _worldGeometryAssets.DropWaiting();
                        ForgetFarAvatars();
                        // The cleared regions' objects are gone, so their scene ids can be reused.
                        _sceneLocalIds.RetainRegions(static _ => false);
                        if (previousRegionHandle != 0)
                        {
                            MemoryBudget.Shared.NoteRegionReleased();
                        }

                        // Client-side derender ids belong to the replaced region's object set.
                        ClearDerenderedObjects();
                        // A non-adjacent entry discards the old patches, so their region materials go too. Adjacent
                        // crossings keep both: the streamed patches stay and their regions' materials remain valid.
                        _terrainMaterialsByRegion.Clear();
                        RenderScene.SetTerrainMaterials(_terrainMaterialsByRegion);
                        // The simulator does not resend terrain to a returning agent, and destination patches may
                        // have streamed before this entry: place what the cache holds for the new frame.
                        RestoreCachedTerrain();
                        // So may objects and neighbours have: a region the agent left moments ago comes back complete.
                        RestoreKnownRegions();
                    }
                }
            }

            if (previousRegionHandle != entered.RegionHandle)
            {
                // The overlay belongs to one region; use the destination's cached snapshot when its
                // chunks arrived while it was a child region, otherwise wait for the new chunks.
                ResetRenderParcelOverlay();
                RefreshRenderParcelOverlay(entered.RegionHandle);
            }

            if (previousRegionHandle != 0 && previousRegionHandle != entered.RegionHandle)
            {
                // Viewer effects are short-lived positions in the old region's frame; the new region
                // supplies its own spirals and beams once its circuit is confirmed.
                ViewerEffects.Clear();
            }

            // The environment belongs to the region (LLEnvironment::onRegionChange requests the new
            // region's document): a walk blends it over TRANSITION_DEFAULT (5 s), a teleport over
            // TRANSITION_FAST (1 s). The destination region's child ExtEnvironment document is usually
            // already loaded, so the blend can start with the crossing instead of a round trip.
            _nextEnvironmentTransitionDuration = _nextRegionEntryIsTeleport == true ? 1.0 : 5.0;
            if (_session.Client is { } environmentClient)
            {
                RefreshRenderEnvironmentRegion(environmentClient, entered.RegionHandle);
            }

            // The scene frame moved to the new region; re-place every connected region's water body.
            RefreshRenderWaterBodies();
            // Animesh playback is keyed by object UUID, so it survives the region change: a worn animesh keeps
            // playing, and a departed region's objects simply stop getting palettes (UpdateAnimeshPalettes skips
            // objects not in the scene). Only seed states that arrived before this view model subscribed. This
            // used to clear every playback and reseed, but at login the reseed ran before the session counted as
            // connected, threw, and dropped a worn animesh's signal for good.
            lock (_avatarStateLock)
            {
                SeedObjectAnimations();
            }
            BeginRenderLoadTimeline();
            if (_nextRegionEntryIsTeleport == true)
            {
                SwitchToSharedEnvironmentAfterTeleport();
                // Worn objects may take longer than the grace period to arrive in the new region
                _followSourceWatch.Reset();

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

        private const string NetworkChangedText = "Second Life no longer recognises this connection, so the session ended. That happens when the network changes: another Wi-Fi, a VPN, or a new address from your provider.";

        // Why the session is ending, when that is known better than the outcome of the logout
        private string? _lossReason;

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

        /// <param name="reason">What the user reads.</param>
        /// <param name="isLost">False when the grid ended the session on purpose, such as a sign-in from elsewhere.</param>
        private async Task HandleForcedDisconnectAsync(string reason, bool isLost = true)
        {
            if (State is SessionState.Disconnected or SessionState.Disconnecting)
            {
                return;
            }

            reason = isLost ? _lossReason ?? reason : reason;
            State = SessionState.Disconnecting;
            ConnectionStatus = "Disconnected";
            AddSystemMessage(reason, ChatMessageKind.Error);
            Announcer.Announce(reason, AnnouncementPriority.Assertive);
            await _session.TeardownAsync().ConfigureAwait(true);
            EndSessionState(reason, preserveChat: true);
            if (isLost && ReconnectAutomatically && CanReconnect)
            {
                _ = KeepReconnectingAsync(_lossReason is null ? "The connection was lost." : "Your network changed.");
                return;
            }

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
            Notifications.Add(new NotificationHistoryEntry(
                NotificationHistoryTab.System,
                "SystemMessage",
                senderName,
                text,
                string.Empty,
                TrueTime.UtcNow));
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

            // @showloc/@shownames: an object's IM shows in nearby chat and is filtered like object chat
            // (llimprocessing.cpp IM_FROM_TASK, then LLNearbyChatHandler::processChat)
            sender = RlvFilterText(sender, filterLocation: false);
            if (RlvFilterText(message.Text) is var shownText && ReferenceEquals(shownText, message.Text) == false)
            {
                message = message with { Text = shownText };
            }

            if ((message.IsAlert == false && IsHiddenChat(message.Text, sender, fromObject: true))
                || IsFlood(FloodKind.ObjectChat, ownerId == Guid.Empty ? objectId : ownerId, sender))
            {
                return;
            }

            var kind = message.IsAlert ? ChatMessageKind.Error : ChatMessageKind.Notice;
            var line = AddMessageTo(
                _nearbyConversation,
                sender,
                objectId,
                message.Text,
                kind,
                markUnread: true,
                isOwn: false,
                senderKind: ChatSenderKind.Object,
                ownerId: ownerId);
            if (_settings.AnnounceNotifications == true && _nearbyConversation.HidesLine(line) == false)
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
            if (IsClosedQuietSession(started.SessionId))
            {
                return;
            }

            var conversation = FindConversationForSession(started.SessionId)
                ?? GetOrCreateConferenceConversation(started.SessionId, null, select: false);
            if (conversation.Kind == ConversationKind.Conference)
            {
                AddMessageTo(conversation, "System", Guid.Empty, "The chat has started.", ChatMessageKind.System, markUnread: false, isOwn: false);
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

        private IReadOnlyList<Guid> _outlinedObjects = [];

        /// <summary>A page of who has objects on a parcel.</summary>
        internal event EventHandler<ParcelObjectOwnersReceivedEvent>? ParcelObjectOwnersReceived;

        /// <summary>The objects to outline because the land window asked for them; empty for none.</summary>
        internal event EventHandler<IReadOnlyList<Guid>>? ObjectOutlinesChanged;

        internal void OutlineObjects(IReadOnlyList<Guid> objectIds)
        {
            if (objectIds.Count == 0 && _outlinedObjects.Count == 0)
            {
                return;
            }

            _outlinedObjects = objectIds;
            ObjectOutlinesChanged?.Invoke(this, objectIds);
            DiagnosticsHub.Record("land", "Objects outlined.", new { count = objectIds.Count });
        }

        private void HandleParcelProperties(ParcelPropertiesReceivedEvent parcel)
        {
            if (parcel.Parcel.RequestResult != 0)
            {
                return;
            }

            // Neighbour child circuits now dispatch their EventQueueGet ParcelProperties too. Those describe
            // land across the border, so only the agent region's parcel may replace the current-parcel view
            // (About Land, parcel music, HUD).
            if (parcel.RegionHandle != 0
                && _session.Client?.Avatar.Location is { } location
                && parcel.RegionHandle != location.RegionHandle)
            {
                return;
            }

            // Another parcel that was looked at, in About Land for example, is not the one the user is on
            if (parcel.Parcel.SequenceId == ParcelSelection.SequenceId
                && _session.Client?.Avatar.Location is { } here
                && parcel.Parcel.ContainsPosition(here.Position) == false)
            {
                return;
            }

            ParcelName = string.IsNullOrWhiteSpace(parcel.Parcel.Name) ? "Unnamed parcel" : parcel.Parcel.Name;
            ParcelSummary = $"{parcel.Parcel.Area:N0} m²";
            CurrentParcel = parcel.Parcel;
            NoteParcelEntered(parcel.RegionHandle != 0 ? parcel.RegionHandle : _session.Client?.Avatar.Location?.RegionHandle ?? 0, parcel.Parcel);
            OnParcelChangedForTeleportHistory(parcel.RegionHandle != 0
                ? parcel.RegionHandle
                : _session.Client?.Avatar.Location?.RegionHandle ?? 0);
            OnPropertyChanged(nameof(ParcelMusicText));
            if (_session.Client is { } parcelClient)
            {
                // A parcel may define its own environment; the viewer selects it over the region's
                // and blends on the parcel change like a region crossing (LLEnvironment::onParcelChange).
                RefreshRenderParcelEnvironment(parcelClient, parcel.Parcel.LocalId);
            }
        }

        /// <summary>
        /// A collision parcel reply carries the sim's 64x64 blocked-cell bitmap. LLViewerParcelMgr
        /// turns it into boundary segments and draws them for ten seconds; the renderer does the
        /// same, placed at the colliding region's scene offset so a neighbour-region crossing works.
        /// </summary>
        private void HandleParcelCollision(ParcelCollisionReceivedEvent collision)
        {
            var parcel = collision.Parcel;
            var agentHandle = RenderFrameRegion(_session.Client?.Avatar.Location?.RegionHandle ?? 0);
            var origin = Vector3.Zero;
            if (collision.RegionHandle != 0 && agentHandle != 0)
            {
                if (WorldTerrainCoordinates.TryGetSceneOffset(agentHandle, collision.RegionHandle, out var offset) == false)
                {
                    // A region outside the eight children we stream cannot be placed in the scene.
                    return;
                }

                origin = offset;
            }

            var banned = parcel.SequenceId == ParcelCollisionSequenceIds.Banned;
            var usePassList = parcel.SequenceId == ParcelCollisionSequenceIds.NotOnList
                && parcel.UsesPassList;
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            _latestCollisionBanLines = new WorldParcelBanLines(parcel.Bitmap, origin, banned, usePassList, now);
            var shown = WorldParcelBanLines.OnCollisionReply(WorldBanLinesMode, RenderBanLines, _latestCollisionBanLines, now);
            if (ReferenceEquals(shown, RenderBanLines) == false)
            {
                RenderBanLines = shown;
            }

            DiagnosticsHub.Record("parcel", "Parcel collision walls received.", new
            {
                regionHandle = collision.RegionHandle.ToString("X16"),
                localId = parcel.LocalId,
                sequenceId = parcel.SequenceId,
                banned,
                usePassList,
                origin = new[] { origin.X, origin.Y, origin.Z },
                bitmapBytes = parcel.Bitmap.Length,
                mode = WorldBanLinesMode.ToString(),
                shown = shown is not null,
            });
        }

        // The last collision reply's walls; On collision shows them when the simulator refuses entry.
        private WorldParcelBanLines? _latestCollisionBanLines;

        private void ShowBanLinesForRefusedEntry()
        {
            var shown = WorldParcelBanLines.OnEntryRefused(
                WorldBanLinesMode,
                RenderBanLines,
                _latestCollisionBanLines,
                System.Diagnostics.Stopwatch.GetTimestamp());
            if (ReferenceEquals(shown, RenderBanLines))
            {
                return;
            }

            RenderBanLines = shown;
            DiagnosticsHub.Record("parcel", "Ban lines shown for refused entry.", new { mode = WorldBanLinesMode.ToString() });
        }

        /// <summary>
        /// Sets or clears the ban-line render state for diagnostics (`banLines` input action). The
        /// bitmap is placed at the agent region's origin; passing null clears.
        /// </summary>
        public void InjectBanLines(byte[]? bitmap, bool banned = false, bool usePassList = false)
        {
            if (bitmap is null)
            {
                RenderBanLines = null;
                return;
            }

            RenderBanLines = new WorldParcelBanLines(
                bitmap,
                Vector3.Zero,
                banned,
                usePassList,
                System.Diagnostics.Stopwatch.GetTimestamp());
        }

        private void HandleHomeLocationUpdated(HomeLocationUpdatedEvent home)
        {
            StatusDetail = "Home location updated.";
        }
    }
}
