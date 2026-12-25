using System.Globalization;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using System.Numerics;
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
        private const long RlvBlockedNoticeMilliseconds = 5000;
        private const string RlvHiddenText = "(Hidden)";

        private static readonly string[] s_rlvAnonyms =
        [
            "Someone", "Somebody", "A resident", "Another resident", "A person nearby", "A stranger", "A visitor",
            "A passer-by", "An unnamed resident", "A figure", "A newcomer", "A bystander", "An onlooker", "A wanderer",
            "A traveller", "A guest",
        ];

        private readonly Queue<RlvCommandResult> _rlvCommandLog = new();
        private readonly Queue<(DateTimeOffset Time, int Channel, string Text)> _rlvReplyLog = new();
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
            AttachRlvEffects(rlv);
            rlv.Host = new RlvViewerHost(this);
            rlv.CommandProcessed += OnRlvCommandProcessed;
            rlv.ReplySent += OnRlvReplySent;
            rlv.RestrictionChanged += OnRlvRestrictionChanged;
            rlv.ActionFailed += OnRlvActionFailed;
            rlv.ActionBlocked += OnRlvActionBlocked;
            rlv.ScriptPermissionAnswered += OnRlvScriptPermissionAnswered;
            rlv.Enabled = _settings.RlvEnabled;
            rlv.AnswerInstantMessageQueries = _settings.RlvAnswerInstantMessageQueries;
            rlv.SplitRedirectedChat = _settings.RlvSplitRedirectedChat;
            rlv.RenameSharedItemsOnWear = _settings.RlvRenameSharedItemsOnWear;
            ApplyRlvSettings(rlv);
            QueueRlvRefresh();
        }

        private string? _rlvLoginAccount;

        /// <summary>
        /// The start location to log in with: the last location while RLV is on and the previous session held
        /// <c>@tploc</c> or kept the avatar in its seat (llstartup.cpp forces SIM_LOCATION_LAST under
        /// RLVaLoginLastLocation), otherwise what was asked for.
        /// </summary>
        private string RlvLoginStartLocation(string accountName, string requested)
        {
            _rlvLoginAccount = accountName.Trim().ToLowerInvariant();
            if (_settings.RlvEnabled == false
                || (_settings.RlvLoginLastLocation.TryGetValue(_rlvLoginAccount, out var forced) == true && forced == false)
                || string.Equals(requested, "last", StringComparison.OrdinalIgnoreCase) == true)
            {
                return requested;
            }

            DiagnosticsHub.Record("rlv", "RLV starts this login at the last location.", new { requested });
            return "last";
        }

        /// <summary>
        /// Remembers whether the next login must start at the last location: while connected with RLV on, it must
        /// when <c>@tploc</c> is held or the avatar is held in its seat (RlvSettings::updateLoginLastLocation, run
        /// at login, on sit and stand, and when those restrictions change). Logging out changes nothing.
        /// </summary>
        private void UpdateRlvLoginLastLocation()
        {
            if (State != SessionState.Connected || _rlvLoginAccount is not { } account || _rlv is not { Enabled: true } rlv)
            {
                return;
            }

            var held = rlv.Restrictions.GetRestrictionsByType(RlvRestrictionType.TpLoc).Count > 0 || rlv.IsHeldInSeat;
            if (_settings.RlvLoginLastLocation.TryGetValue(account, out var stored) == true && stored == held)
            {
                return;
            }

            _settings.RlvLoginLastLocation[account] = held;
            _settings.Save();
        }

        private void DetachRlv()
        {
            if (_rlv is not { } rlv)
            {
                return;
            }

            rlv.CommandProcessed -= OnRlvCommandProcessed;
            rlv.ReplySent -= OnRlvReplySent;
            rlv.RestrictionChanged -= OnRlvRestrictionChanged;
            rlv.ActionFailed -= OnRlvActionFailed;
            rlv.ActionBlocked -= OnRlvActionBlocked;
            rlv.ScriptPermissionAnswered -= OnRlvScriptPermissionAnswered;
            rlv.Host = null;
            _rlv = null;
            AttachRlvEffects(null);
            RefreshRlvEffects();
        }

        /// <summary>The user's RLV choices the engine reads (the reference's RestrainedLove and RLVa settings).</summary>
        private void ApplyRlvSettings(RlvClient rlv)
        {
            var settings = rlv.Service.Settings;
            settings.CanOoc = _settings.RlvAllowOocChat;
            settings.ShowEllipsis = _settings.RlvShowEllipsis;
            settings.SharedWear = _settings.RlvSharedWear;
            settings.ForbidGiveToRlv = _settings.RlvForbidGiveToRlv;
            settings.NoSetEnv = _settings.RlvNoSetEnv;
            settings.HideLockedLayers = _settings.RlvHideLockedLayers;
            settings.HideLockedAttachments = _settings.RlvHideLockedAttachments;
            settings.ShowRedirectedChatTyping = _settings.RlvShowRedirectedChatTyping;
            settings.TouchThisIgnoresClicks = _settings.RlvTouchThisIgnoresClicks;
            settings.TemporaryAttachments = _settings.RlvTemporaryAttachments;
        }

        /// <summary>Follows the preference while connected. Turning RLV off drops every restriction.</summary>
        private void ApplyRlvPreference()
        {
            if (_rlv is { } queries)
            {
                queries.AnswerInstantMessageQueries = _settings.RlvAnswerInstantMessageQueries;
                queries.SplitRedirectedChat = _settings.RlvSplitRedirectedChat;
                queries.RenameSharedItemsOnWear = _settings.RlvRenameSharedItemsOnWear;
                ApplyRlvSettings(queries);
                OnPropertyChanged(nameof(WorldClickPassThrough));
            }

            if (_rlv is { } rlv && rlv.Enabled != _settings.RlvEnabled)
            {
                rlv.Enabled = _settings.RlvEnabled;
                AddSystemMessage(_settings.RlvEnabled ? "RLV is on." : "RLV is off. All restrictions were removed.", ChatMessageKind.Notice);
                QueueRlvRefresh();
            }
        }

        private void OnRlvReplySent(int channel, string text)
        {
            lock (_rlvLogGate)
            {
                _rlvReplyLog.Enqueue((DateTimeOffset.Now, channel, text));
                while (_rlvReplyLog.Count > RlvCommandLogLimit)
                {
                    _rlvReplyLog.Dequeue();
                }
            }

            Dispatcher.UIThread.Post(() => RlvWindowModel?.ReplySent(channel, text));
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
            Dispatcher.UIThread.Post(() =>
            {
                RlvWindowModel?.CommandProcessed(result);
                if (_settings.RlvShowCommands)
                {
                    AddSystemMessage(
                        $"RLV {result.SenderName}: @{result.Command.TrimStart('@')} {(result.Succeeded ? "executed" : "failed")}.",
                        ChatMessageKind.Notice);
                }
            });
        }

        private readonly Dictionary<string, long> _rlvBlockedNotices = [];

        /// <summary>
        /// Says in the transcript why an action did nothing. Held keys and repeated clicks say it once per few seconds.
        /// </summary>
        private void OnRlvActionBlocked(string behaviour, string message)
        {
            DiagnosticsHub.Record("rlv", "RLV blocked an action.", new { behaviour, message });
            Dispatcher.UIThread.Post(() =>
            {
                var now = Environment.TickCount64;
                if (_rlvBlockedNotices.TryGetValue(message, out var last) && now - last < RlvBlockedNoticeMilliseconds)
                {
                    return;
                }

                _rlvBlockedNotices[message] = now;
                AddSystemMessage(message, ChatMessageKind.Notice);
            });
        }

        /// <summary>The model of the open RLV window, which follows the session's state.</summary>
        internal RlvWindowViewModel? RlvWindowModel { get; set; }

        internal RlvClient? RlvClientOrNull => _rlv;

        internal bool RlvPreferenceEnabled => _settings.RlvEnabled;

        /// <summary>The name behind an id in a restriction: a resident or an object in view; null when unknown.</summary>
        internal string? RlvNameOfId(Guid id)
        {
            var resident = DisplayNameFor(id, string.Empty);
            if (resident.Length > 0)
            {
                return resident;
            }

            return _session.Client?.Objects.TryGetObservedById(id, out var observed) == true ? observed?.Properties?.Name : null;
        }

        /// <summary>Everything linked in the current outfit, with its name.</summary>
        internal async Task<IReadOnlyList<(Guid ItemId, string Name)>> WornItemNamesAsync()
        {
            if (_session.Client is not { } client)
            {
                return [];
            }

            var outfit = await client.Appearance.FetchCurrentOutfitAsync(_sessionLifetime.Token).ConfigureAwait(true);
            return outfit.Links
                .Where(link => link.IsFolderLink == false)
                .Select(link => (link.TargetId, link.Item?.Name ?? link.TargetId.ToString()))
                .ToList();
        }

        private void OnRlvRestrictionChanged(RlvRestriction restriction, bool added)
        {
            QueueRlvRefresh();
        }

        /// <summary>
        /// A permission request RLV answered without a dialog. As in the reference, the user is told when the object
        /// belongs to someone else (llviewermessage.cpp rlv_notify).
        /// </summary>
        private void OnRlvScriptPermissionAnswered(RlvScriptPermissionAnswer answer)
        {
            DiagnosticsHub.Record("rlv", "RLV answered a script permission request.", new
            {
                objectId = answer.Request.ObjectId,
                requested = answer.Request.Requested.ToString(),
                granted = answer.Granted.ToString(),
                answer.OwnedByOthers,
            });
            if (answer.OwnedByOthers == false)
            {
                return;
            }

            var text = answer.Granted == ScriptPermissions.None
                ? $"RLV refused \"{answer.Request.ObjectName}\" owned by {answer.Request.OwnerName}: {DescribePermissions(answer.Request.Requested)}."
                : $"RLV granted \"{answer.Request.ObjectName}\" owned by {answer.Request.OwnerName}: {DescribePermissions(answer.Granted)}.";
            Dispatcher.UIThread.Post(() => AddSystemMessage(text, ChatMessageKind.Notice));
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

                UpdateRlvLoginLastLocation();
                OnPropertyChanged(nameof(RlvActive));
                OnPropertyChanged(nameof(RlvStatusText));
                OnPropertyChanged(nameof(WorldShowNameTags));
                OnPropertyChanged(nameof(WorldNameTagPermit));
                OnPropertyChanged(nameof(WorldClickPermit));
                OnPropertyChanged(nameof(WorldClickPassThrough));
                RegionTeleportCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(RlvAllowsTeleportToLocation));
                RefreshRlvHoverTextFilter();
                OnPropertyChanged(nameof(WorldHideSelf));
                OnPropertyChanged(nameof(WorldHideSelfHead));
                OnPropertyChanged(nameof(RlvAllowsBuying));
                OnPropertyChanged(nameof(RlvBlocksBuying));
                OnPropertyChanged(nameof(RlvAllowsGiving));
                RefreshRlvNearbyList();
                OnPropertyChanged(nameof(LocalMapVisible));
                OnPropertyChanged(nameof(NearbyRegionsSummary));
                // The reference switches these views off when the restriction arrives; lifting it does not bring them back
                ApplyRlvCameraLimits();
                RefreshRlvEffects();
                RlvWindowModel?.Refresh();
                InvalidateJellyScan();
                if (_rlv is { Enabled: true } current)
                {
                    _worldWireframe &= current.Permissions.CanViewWireframe();
                    _worldHighlightTransparent &= current.Permissions.CanViewTransparent();
                    ApplyRlvRestrictionArrivals(current);
                }

                RefreshMovementCommandStates();
                RefreshRlvNames();
                RefreshRlvLocation();
                _ = RefreshRlvOutfitLocksAsync();

                OnPropertyChanged(nameof(WorldWireframe));
                OnPropertyChanged(nameof(WorldHighlightTransparent));
                OnPropertyChanged(nameof(RegionSummary));
                OnPropertyChanged(nameof(WindowTitle));
                OnPropertyChanged(nameof(ParcelSummaryText));
            });
        }

        /// <summary>
        /// What the reference does the moment a restriction arrives rather than at the next user action
        /// (RlvBehaviourHandler toggles in rlvhandler.cpp): stop flying under <c>@fly</c>, drop the run under
        /// <c>@alwaysrun</c> or <c>@temprun</c>, and close what may no longer be open. Lifting the restriction brings
        /// nothing back.
        /// </summary>
        private void ApplyRlvRestrictionArrivals(RlvClient rlv)
        {
            var permissions = rlv.Permissions;
            if (IsFlying == true && permissions.CanFly() == false)
            {
                _ = SetFlyingAsync(false);
            }

            // Only the kind of run the restriction forbids is cancelled (RlvUIEnabler::onToggleMovement:
            // clearAlwaysRun under @alwaysrun, clearTempRun under @temprun)
            if (IsRunning == true && (_runIsTemporary == true ? permissions.CanTempRun() == false : permissions.CanAlwaysRun() == false))
            {
                _ = SetRunningAsync(false, _runIsTemporary);
            }

            var revoked = new List<RlvViewerFeature>();
            if (permissions.CanShowInv() == false)
            {
                revoked.Add(RlvViewerFeature.Inventory);
            }

            if (permissions.CanShowWorldMap() == false)
            {
                revoked.Add(RlvViewerFeature.WorldMap);
            }

            if (permissions.CanShowLoc() == false)
            {
                revoked.Add(RlvViewerFeature.LocationDetails);
            }

            // @edit with no object named: build mode ends and the beacons close (exceptions and @editobj leave it open)
            if (rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.Edit).Any(restriction => restriction.Args.Count == 0) == true)
            {
                revoked.Add(RlvViewerFeature.Build);
            }

            // @setenv: the environment windows close and stay shut (rlvhandler.cpp:2497)
            if (permissions.CanSetEnv() == false)
            {
                revoked.Add(RlvViewerFeature.Environment);
            }

            if (revoked.Count != 0)
            {
                RlvFeaturesRevoked?.Invoke(this, revoked);
            }
        }

        /// <summary>
        /// Raised on the UI thread when restrictions take away things that may be open; the window closes them.
        /// </summary>
        public event EventHandler<IReadOnlyList<RlvViewerFeature>>? RlvFeaturesRevoked;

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
            if (RlvHidesName(agentId) == false)
            {
                return name;
            }

            var bytes = agentId.ToByteArray();
            var index = (bytes[0] | (bytes[1] << 8) | (bytes[2] << 16)) % s_rlvAnonyms.Length;
            return s_rlvAnonyms[index];
        }

        /// <summary>
        /// Text as <c>@showloc</c> and <c>@shownames</c> let the user read it: the current and neighbouring region names
        /// and the parcel name become "(Hidden region)"/"(Hidden parcel)", and nearby residents' display and legacy
        /// names their stand-in (RlvUtil::filterLocation, RlvUtil::filterNames).
        /// </summary>
        public string RlvFilterText(string text, bool filterLocation = true, bool filterNames = true)
        {
            if (_rlv is not { Enabled: true } rlv || string.IsNullOrEmpty(text) == true)
            {
                return text;
            }

            var permissions = rlv.Permissions;
            if (filterLocation == true && permissions.CanShowLoc() == false)
            {
                text = RlvTextFilter.FilterLocation(text, RlvRegionNames(), ParcelName);
            }

            if (filterNames == true && permissions.CanShowNames(null) == false)
            {
                text = RlvTextFilter.FilterNames(text, RlvNameReplacements(permissions));
            }

            return text;
        }

        /// <summary>
        /// The <c>@showloc</c>/<c>@shownames</c> filter as a pure function over the names known now, with a key naming
        /// them; null when neither restriction holds. Hover text is drawn on the render thread, so it may not read the
        /// view model.
        /// </summary>
        private (Func<string, string>? Transform, string Key) RlvTextTransformSnapshot(RlvClient rlv)
        {
            var permissions = rlv.Permissions;
            var hideLocation = permissions.CanShowLoc() == false;
            var hideNames = permissions.CanShowNames(null) == false;
            if (hideLocation == false && hideNames == false)
            {
                return (null, string.Empty);
            }

            var regions = hideLocation ? RlvRegionNames() : [];
            var parcel = hideLocation ? ParcelName : null;
            var names = hideNames ? RlvNameReplacements(permissions) : [];
            var key = string.Join('|', regions) + "#" + parcel + "#"
                + string.Join('|', names.Select(name => name.DisplayName + "/" + name.LegacyName + "/" + name.Replacement));
            return (text =>
            {
                if (hideLocation == true)
                {
                    text = RlvTextFilter.FilterLocation(text, regions, parcel);
                }

                return hideNames == true ? RlvTextFilter.FilterNames(text, names) : text;
            }, key);
        }

        private List<string> RlvRegionNames()
        {
            var names = new List<string>();
            if (string.IsNullOrWhiteSpace(RegionName) == false)
            {
                names.Add(RegionName);
            }

            foreach (var handle in ConnectedNeighborHandles)
            {
                if (NeighborRegionName(handle) is { Length: > 0 } name)
                {
                    names.Add(name);
                }
            }

            return names;
        }

        private List<RlvNameReplacement> RlvNameReplacements(LibFopSLop.Rlv.RlvPermissionsService permissions)
        {
            var names = new List<RlvNameReplacement>();
            foreach (var avatar in NearbyAvatars)
            {
                if (avatar.AgentId == _selfId || permissions.CanShowNames(avatar.AgentId) == true || avatar.Name.Length == 0)
                {
                    continue;
                }

                var display = avatar.RawDisplayName.Length > 0 ? avatar.RawDisplayName : avatar.Name;
                names.Add(new RlvNameReplacement(display, avatar.Name, RlvNameFor(avatar.AgentId, avatar.Name)));
            }

            return names;
        }

        /// <summary>A region or parcel name, or "(Hidden)" under <c>@showloc</c>.</summary>
        public string RlvLocationText(string text)
        {
            return RlvHidesLocation ? RlvHiddenText : text;
        }

        /// <summary>Whether <c>@showloc</c> keeps from the user where the avatar is.</summary>
        public bool RlvHidesLocation => _rlv is { Enabled: true } rlv && rlv.Permissions.CanShowLoc() == false;

        private bool _rlvLocationWasHidden;

        /// <summary>Redraws what names the place when <c>@showloc</c> arrives or goes.</summary>
        private void RefreshRlvLocation()
        {
            var hidden = RlvHidesLocation;
            if (hidden == _rlvLocationWasHidden)
            {
                return;
            }

            _rlvLocationWasHidden = hidden;
            OnPropertyChanged(nameof(PositionText));
            OnPropertyChanged(nameof(MapLabels));
            OnPropertyChanged(nameof(RlvHidesLocation));
            foreach (var avatar in NearbyAvatars)
            {
                avatar.RefreshRegionName();
            }

            RaiseChatLinkLabelsChanged();
        }

        /// <summary>
        /// Whether the Do Not Disturb response may be edited: not under any <c>@sendim</c>, since the reply would carry
        /// new text to residents (the reference hides the setting, rlvhandler.cpp SENDIM toggle).
        /// </summary>
        public bool RlvAllowsDoNotDisturbResponseEdit => _rlv is not { Enabled: true } rlv
            || rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.SendIm).Count == 0;

        /// <summary>
        /// How long nobody touches the viewer before the avatar goes away: AFKTimeout (zero is never), or half an hour under
        /// <c>@allowidle</c> (llappviewer.cpp idle AFK check).
        /// </summary>
        public TimeSpan AwayTimeout => _rlv is { Enabled: true } rlv && rlv.Permissions.CanAllowIdle() == false
            ? TimeSpan.FromMinutes(30)
            : TimeSpan.FromSeconds(_settings.AwaySeconds);

        private bool RlvAllowsFlying => _rlv is not { Enabled: true } rlv || rlv.Permissions.CanFly() == true;

        private bool RlvAllowsAlwaysRun => _rlv is not { Enabled: true } rlv || rlv.Permissions.CanAlwaysRun() == true;

        /// <summary>Sitting on the ground counts as sitting (<c>@sit</c>).</summary>
        private bool RlvAllowsSitting => _rlv is not { Enabled: true } rlv || rlv.Permissions.CanSit() == true;

        /// <summary>The Stand button is disabled while <c>@unsit</c> holds the avatar in its seat (RlvActions::canStand).</summary>
        private bool RlvAllowsStanding => _rlv is not { Enabled: true } rlv || rlv.IsHeldInSeat == false;

        /// <summary>
        /// The Home button: teleporting home stays open unless both <c>@tplm</c> and <c>@tploc</c> are set, or
        /// <c>@unsit</c> holds the avatar seated (llagent.cpp teleportViaLandmark).
        /// </summary>
        private bool RlvAllowsTeleportHome => _rlv is not { Enabled: true } rlv
            || ((rlv.Permissions.CanTpLm() == true || rlv.Permissions.CanTpLoc() == true) && rlv.IsHeldInSeat == false);

        /// <summary>
        /// Runs a movement command from a key or a menu. Its button is greyed while RLV forbids it; a key has nothing to
        /// grey, so the transcript says why nothing happened.
        /// </summary>
        public void ExecuteOrExplain(AsyncRelayCommand command)
        {
            if (command.CanExecute(null))
            {
                command.Execute(null);
                return;
            }

            var (behaviour, what) = (command, RlvActive) switch
            {
                (_, false) => (string.Empty, string.Empty),
                _ when command == FlyCommand && IsFlying == false && RlvAllowsFlying == false => ("fly", "fly"),
                _ when command == SitGroundCommand && RlvAllowsSitting == false => ("sit", "sit down"),
                _ when command == StandCommand && RlvAllowsStanding == false => ("unsit", "stand up"),
                _ when command == SitStandCommand && IsSeated && RlvAllowsStanding == false => ("unsit", "stand up"),
                _ when command == HomeCommand && RlvAllowsTeleportHome == false => ("tploc", "teleport home"),
                _ => (string.Empty, string.Empty),
            };
            if (what.Length > 0)
            {
                OnRlvActionBlocked(behaviour, $"Unable to {what} due to RLV restrictions.");
            }
        }

        private bool RlvAllowsNameTags => _rlv is not { Enabled: true } rlv || rlv.Permissions.CanShowNameTags(null) == true;

        /// <summary>
        /// Under <c>@shownametags</c>, which avatars still show a tag: exceptions, and avatars closer than a
        /// <c>@shownametags:&lt;distance&gt;</c>. Null when nothing restricts tags.
        /// </summary>
        public Func<Guid, float, bool>? WorldNameTagPermit
        {
            get
            {
                if (RlvAllowsNameTags == true)
                {
                    return null;
                }

                // One instance that reads the live restrictions, so a binding refresh does not replace it
                _rlvNameTagPermit ??= (agentId, distance) => _rlv is not { Enabled: true } rlv || rlv.Permissions.CanShowNameTags(agentId, distance);
                return _rlvNameTagPermit;
            }
        }

        private Func<Guid, float, bool>? _rlvNameTagPermit;

        /// <summary>Which objects a click may touch, or sit on (true), for the hover cursor. Null without restrictions.</summary>
        public Func<Guid, bool, bool>? WorldClickPermit
        {
            get
            {
                if (_rlv is not { Enabled: true } rlv || rlv.Restrictions.FindRestrictions().Count == 0)
                {
                    return null;
                }

                _rlvClickPermit ??= (objectId, sits) =>
                    _rlv is not { } current || (sits ? current.CanSitOn(objectId) : current.CanTouch(objectId));
                return _rlvClickPermit;
            }
        }

        private Func<Guid, bool, bool>? _rlvClickPermit;

        /// <summary>Which objects clicks and the pointer pass through. Null while no object is blocked that way.</summary>
        public Func<Guid, bool>? WorldClickPassThrough
        {
            get
            {
                if (_rlv is not { Enabled: true } rlv || _settings.RlvTouchThisIgnoresClicks == false
                    || rlv.Restrictions.GetRestrictionsByType(RlvRestrictionType.TouchThis).Count == 0)
                {
                    return null;
                }

                _rlvClickPassThrough ??= objectId => _rlv?.PassesClicksThrough(objectId) == true;
                return _rlvClickPassThrough;
            }
        }

        private Func<Guid, bool>? _rlvClickPassThrough;

        /// <summary>The teleport box takes a region name or a map location, so <c>@tploc</c> and a held seat close it.</summary>
        public bool RlvAllowsTeleportToLocation => _rlv is not { Enabled: true } rlv
            || (rlv.Permissions.CanTpLoc() == true && rlv.IsHeldInSeat == false);

        /// <summary>Whether <c>@tplm</c> and the seat leave teleporting by a landmark open.</summary>
        public bool RlvAllowsTeleportToLandmark => _rlv is not { Enabled: true } rlv
            || (rlv.Permissions.CanTpLm() == true && rlv.IsHeldInSeat == false);

        /// <summary>Whether <c>@showinv</c> leaves the inventory open; asks without telling the user.</summary>
        public bool RlvAllowsInventory => _rlv is not { Enabled: true } rlv || rlv.Permissions.CanShowInv();

        private bool _rlvHidesNearby;

        /// <summary>RLV <c>@shownearby</c>: the nearby people list is emptied and says why (rlva_strings blocked_nearby).</summary>
        public bool RlvHidesNearby => _rlvHidesNearby;

        private void RefreshRlvNearbyList()
        {
            var hide = _rlv is { Enabled: true } rlv && rlv.Permissions.CanShowNearby() == false;
            if (hide == _rlvHidesNearby)
            {
                return;
            }

            _rlvHidesNearby = hide;
            OnPropertyChanged(nameof(RlvHidesNearby));
            RebuildNearbyFilteredCollections();
        }

        /// <summary>RLV <c>@showminimap</c>: the Nearby panel's local map is hidden (the reference closes the mini-map).</summary>
        public bool LocalMapVisible => _rlv is not { Enabled: true } rlv || rlv.Permissions.CanShowMiniMap();

        /// <summary>Whether <c>@buy</c> leaves buying and paying objects open (RlvActions::canBuyObject/canPayObject).</summary>
        public bool RlvAllowsBuying => _rlv is not { Enabled: true } rlv || rlv.Permissions.CanBuy();

        /// <summary>The inverse of <see cref="RlvAllowsBuying"/>, for the viewport's click-action cursor.</summary>
        public bool RlvBlocksBuying => RlvAllowsBuying == false;

        /// <summary>Whether <c>@pay</c> leaves paying residents open (RlvActions::canPayAvatar).</summary>
        public bool RlvAllowsPayingResidents => _rlv is not { Enabled: true } rlv || rlv.Permissions.CanPay();

        /// <summary>Whether the user may send this resident an instant message (<c>@sendim</c> family), silently.</summary>
        public bool RlvAllowsMessaging(Guid agentId) =>
            _rlv is not { Enabled: true } rlv || rlv.Permissions.CanSendIM(string.Empty, agentId);

        /// <summary>RLV <c>@showself</c>: the own avatar and its worn objects are not drawn.</summary>
        public bool WorldHideSelf => _rlv is { Enabled: true } rlv && rlv.Permissions.CanShowSelf() == false;

        /// <summary>RLV <c>@showselfhead</c>: the own head and what is worn on it are not drawn.</summary>
        public bool WorldHideSelfHead => _rlv is { Enabled: true } rlv && rlv.Permissions.CanShowSelfHead() == false;

        /// <summary>The floating texts RLV hides (<c>@showhovertext*</c>), or null when it hides none.</summary>
        public WorldHoverTextFilter? WorldHoverTextFilter
        {
            get => _worldHoverTextFilter;
            private set => SetProperty(ref _worldHoverTextFilter, value);
        }

        private WorldHoverTextFilter? _worldHoverTextFilter;

        private void RefreshRlvHoverTextFilter()
        {
            WorldHoverTextFilter? filter = null;
            if (_rlv is { Enabled: true } rlv)
            {
                var restrictions = rlv.Restrictions;
                var hiddenObjects = restrictions
                    .GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.ShowHoverText)
                    .Where(restriction => restriction.Args.Count == 1 && restriction.Args[0] is Guid)
                    .Select(restriction => (Guid)restriction.Args[0]);
                var (transform, textKey) = RlvTextTransformSnapshot(rlv);
                var candidate = new WorldHoverTextFilter(
                    restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.ShowHoverTextAll).Count != 0,
                    restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.ShowHoverTextWorld).Count != 0,
                    restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.ShowHoverTextHud).Count != 0,
                    hiddenObjects,
                    transform,
                    textKey);
                filter = candidate.IsEmpty ? null : candidate;
            }

            if (SameHoverTextFilter(_worldHoverTextFilter, filter) == false)
            {
                WorldHoverTextFilter = filter;
            }
        }

        private static bool SameHoverTextFilter(WorldHoverTextFilter? left, WorldHoverTextFilter? right)
        {
            if (left is null || right is null)
            {
                return left is null && right is null;
            }

            return left.HideAll == right.HideAll
                && string.Equals(left.TextKey, right.TextKey, StringComparison.Ordinal)
                && left.HideWorld == right.HideWorld
                && left.HideHud == right.HideHud
                && left.HiddenObjects.Count == right.HiddenObjects.Count
                && left.HiddenObjects.All(right.HiddenObjects.Contains);
        }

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
                RlvViewerFeature.Wireframe => (permissions.CanViewWireframe(), "turn on the wireframe view"),
                RlvViewerFeature.HighlightTransparent => (permissions.CanViewTransparent(), "highlight transparent objects"),
                RlvViewerFeature.Environment => (permissions.CanSetEnv(), "change the environment settings"),
                RlvViewerFeature.Mouselook => (permissions.GetCameraRestrictions().CanMouselook, "enter mouselook"),
                RlvViewerFeature.BuyObject => (permissions.CanBuy(), "buy or pay objects"),
                RlvViewerFeature.PayResident => (permissions.CanPay(), "pay residents"),
                RlvViewerFeature.LocationDetails => (permissions.CanShowLoc(), "see where you are"),
                _ => (true, string.Empty),
            };
            if (allowed == false)
            {
                AddSystemMessage($"Unable to {what} due to RLV restrictions.", ChatMessageKind.Notice);
            }

            return allowed;
        }

        /// <summary>
        /// Closes the conversation with a resident who ended it with <c>@stopim</c> while <c>@startim</c> forbids it,
        /// and says so in nearby chat (the reference's stopim_endsession_local notice).
        /// </summary>
        private void EndConversationForRlv(Guid agentId)
        {
            var conversation = Conversations.FirstOrDefault(item => item.Kind == ConversationKind.Direct && item.TargetId == agentId);
            var name = conversation?.Title ?? ResidentNameFor(agentId, string.Empty);
            CloseConversation(conversation);

            AddSystemMessage($"{name} has remotely closed the IM conversation with @stopim.", ChatMessageKind.Notice);
        }

        /// <summary>True when an instant message is an RLV query the client answers and eats, so it is not shown.</summary>
        private bool IsRlvInstantMessageQuery(InstantMessageReceivedEvent message)
        {
            return message.IsOffline == false && _rlv?.IsInstantMessageQuery(message.Text, message.SenderId) == true;
        }

        /// <summary>Whether the user may start a conversation with this resident (<c>@startim</c>, <c>@startimto</c>).</summary>
        public bool RlvPermitsStartingConversation(Guid agentId, bool alreadyOpen)
        {
            if (_rlv is not { Enabled: true } rlv || alreadyOpen == true || rlv.CanStartConversation(agentId) == true)
            {
                return true;
            }

            AddSystemMessage("Unable to start a conversation due to RLV restrictions.", ChatMessageKind.Notice);
            return false;
        }

        /// <summary>The RLV client while RLV is on, else null.</summary>
        internal RlvClient? ActiveRlv => _rlv is { Enabled: true } rlv ? rlv : null;

        /// <summary>
        /// Whether the user may open a conversation with this resident, silently: the menu entries and buttons are greyed
        /// by it, as the reference does. One that is already open can still be shown.
        /// </summary>
        public bool RlvAllowsConversation(Guid agentId) =>
            _rlv is not { Enabled: true } rlv || rlv.CanStartConversation(agentId) == true || HasDirectConversation(agentId);

        /// <summary>Whether <c>@share</c> leaves anyone the user may give inventory to (RlvActions::canGiveInventory()).</summary>
        public bool RlvAllowsGiving => _rlv is not { Enabled: true } rlv || rlv.Permissions.CanShareWithAnyone();

        /// <summary>Whether RLV lets these objects be deleted, taken or returned (rlvCanDeleteOrReturn), silently.</summary>
        public bool RlvAllowsDeleteOrReturn(IEnumerable<Guid> objectIds) =>
            _rlv is not { Enabled: true } rlv || objectIds.All(rlv.CanDeleteOrReturn);

        /// <summary>Whether RLV lets copies of these objects be taken (not the seat under <c>@unsit</c>), silently.</summary>
        public bool RlvAllowsTakeCopy(IEnumerable<Guid> objectIds) =>
            _rlv is not { Enabled: true } rlv || objectIds.All(rlv.CanTakeCopy);

        /// <summary>Whether the user may give inventory to this resident (<c>@share</c>); says why not in the transcript.</summary>
        public bool RlvPermitsGiving(Guid agentId)
        {
            if (_rlv is not { Enabled: true } rlv || rlv.CanShare(agentId) == true)
            {
                return true;
            }

            AddSystemMessage("Unable to give inventory due to RLV restrictions.", ChatMessageKind.Notice);
            return false;
        }

        /// <summary>Whether the user may edit these objects, silently: it greys the menu entries.</summary>
        public bool RlvAllowsEditing(IEnumerable<Guid> objectIds) =>
            _rlv is not { Enabled: true } rlv || objectIds.All(rlv.CanEdit) == true;

        /// <summary>Whether the user may edit these objects; says why not in the transcript.</summary>
        public bool RlvPermitsEditing(IEnumerable<Guid> objectIds)
        {
            if (RlvAllowsEditing(objectIds) == true)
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
            (DateTimeOffset Time, int Channel, string Text)[] replies;
            lock (_rlvLogGate)
            {
                log = _rlvCommandLog.ToArray();
                replies = _rlvReplyLog.ToArray();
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
                    nameTags = WorldShowNameTags && RlvAllowsNameTags,
                    nameTagsPerAvatar = WorldNameTagPermit is not null,
                    standButton = StandCommand.CanExecute(null),
                    sitStandButton = SitStandCommand.CanExecute(null),
                    homeButton = HomeCommand.CanExecute(null),
                    flyButton = FlyCommand.CanExecute(null),
                    runButton = RunCommand.CanExecute(null),
                    sitGroundButton = SitGroundCommand.CanExecute(null),
                    awayTimeoutSeconds = AwayTimeout.TotalSeconds,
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
                replies = replies
                    .TakeLast(20)
                    .Select(entry => new { time = entry.Time, channel = entry.Channel, text = entry.Text })
                    .ToArray(),
                renderResolutionDivisor = RlvRenderResolutionDivisor,
                hideSelf = WorldHideSelf,
                hideSelfHead = WorldHideSelfHead,
                hideNearby = RlvHidesNearby,
                nearbyListed = FilteredNearbyAvatars.Count,
                localMapVisible = LocalMapVisible,
                hoverText = WorldHoverTextFilter is { } hoverTextFilter
                    ? new { hoverTextFilter.HideAll, hoverTextFilter.HideWorld, hoverTextFilter.HideHud, hiddenObjects = hoverTextFilter.HiddenObjects }
                    : null,
                effects = RlvEffectsSnapshot(),
                camera = new
                {
                    eye = RenderCamera.CapturePose().Eye.ToString(),
                    focus = RenderCamera.CapturePose().Focus.ToString(),
                    offsets = new
                    {
                        eye = RenderCamera.RlvLimits.Offsets.Eye?.ToString(),
                        eyeScale = RenderCamera.RlvLimits.Offsets.EyeScale,
                        focus = RenderCamera.RlvLimits.Offsets.Focus?.ToString(),
                    },
                    limits = RenderCamera.RlvLimits,
                    fieldOfView = RenderCamera.CaptureFieldOfView(),
                    avatarDistance = IsMouselook ? 0f : RenderCamera.AvatarDistance(),
                    focusPoint = RenderCamera.FocusPoint?.ToString(),
                    mouselook = IsMouselook,
                },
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

            public Task<bool> SetFlyingAsync(bool flying, CancellationToken cancellationToken)
            {
                return RunOnUiAsync(() => owner.SetFlyingAsync(flying));
            }

            public async Task<bool> SetRotationAsync(float angleRadians, CancellationToken cancellationToken)
            {
                return await Dispatcher.UIThread.InvokeAsync(() => owner.ApplyRlvRotationAsync(angleRadians));
            }

            public Task<bool> AdjustHeightAsync(float distance, float factor, float delta, CancellationToken cancellationToken)
            {
                return Dispatcher.UIThread.InvokeAsync(() => owner.ApplyRlvAdjustHeight(distance, factor, delta)).GetTask();
            }

            public void OutfitChanged(OutfitChangeResult result)
            {
                Dispatcher.UIThread.Post(() => owner.RlvOutfitChanged?.Invoke(owner, result));
            }

            public async Task<bool> ConfirmRestrictionListAsync(Guid requester, string requesterName, string command, CancellationToken cancellationToken)
            {
                var name = owner.DisplayNameFor(requester, requesterName);
                var what = command == "@except" ? "the exceptions to your RLV restrictions" : "your RLV restrictions";
                return await Dispatcher.UIThread.InvokeAsync(async () =>
                    owner.ConfirmAsync is { } confirm
                    && await confirm("RLV restriction list", $"{name} asks to see {what} ({command}). Send them the list?"));
            }

            public bool TryGetEnvironmentSetting(string name, out string value)
            {
                var found = false;
                var answer = string.Empty;
                Dispatcher.UIThread.Invoke(() => found = owner.TryGetRlvEnvironmentSetting(name, out answer));
                value = answer;
                return found;
            }

            public async Task<bool> SetEnvironmentSettingAsync(string name, string value, CancellationToken cancellationToken)
            {
                return await Dispatcher.UIThread.InvokeAsync(() => name is "asset" or "preset" or "daycycle"
                    ? owner.ApplyRlvEnvironmentAssetAsync(name, value)
                    : Task.FromResult(owner.SetRlvEnvironmentSetting(name, value)));
            }

            public bool TryGetDebugSetting(string name, out string value)
            {
                var found = false;
                var answer = string.Empty;
                Dispatcher.UIThread.Invoke(() => found = owner.TryGetRlvDebugSetting(name, out answer));
                value = answer;
                return found;
            }

            public async Task<bool> SetDebugSettingAsync(string name, string value, CancellationToken cancellationToken)
            {
                return await Dispatcher.UIThread.InvokeAsync(() => owner.SetRlvDebugSetting(name, value));
            }

            public CameraSettings? CameraSettings => Dispatcher.UIThread.Invoke(owner.RlvCameraSettings);

            public async Task<bool> SetCameraFieldOfViewAsync(float fieldOfViewRadians, CancellationToken cancellationToken)
            {
                return await Dispatcher.UIThread.InvokeAsync(() => owner.SetRlvFieldOfView(fieldOfViewRadians));
            }

            public void CameraOffsetsChanged()
            {
                Dispatcher.UIThread.Post(owner.ApplyRlvCameraLimits);
            }

            public async Task<bool> SetCameraFocusAsync(
                Guid? target,
                Vector3? position,
                float? distance,
                Vector3? direction,
                CancellationToken cancellationToken)
            {
                return await Dispatcher.UIThread.InvokeAsync(() => owner.SetRlvCameraFocus(target, position, distance, direction));
            }

            public async Task<bool> SetCameraModeAsync(RlvCameraMode mode, CancellationToken cancellationToken)
            {
                return await Dispatcher.UIThread.InvokeAsync(() => owner.SetRlvCameraMode(mode));
            }

            public void InstantMessageSessionEnded(Guid agentId)
            {
                Dispatcher.UIThread.Post(() => owner.EndConversationForRlv(agentId));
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

        private int _rlvRenderResolutionDivisor = 1;

        /// <summary>
        /// <c>@setdebug_renderresolutiondivisor</c>: the world renders at 1/N resolution. Like the reference's change to
        /// that setting it is not saved; it lasts until the viewer closes or a script sets it back to 1.
        /// </summary>
        public int RlvRenderResolutionDivisor
        {
            get => _rlvRenderResolutionDivisor;
            private set => SetProperty(ref _rlvRenderResolutionDivisor, Math.Max(1, value));
        }

        /// <summary>Width over height of the world view, for <c>@getdebug_aspectratio</c>; set by the window each frame.</summary>
        public double WorldViewAspectRatio { get; set; } = 1.0;

        /// <summary>The debug settings scripts may read (the engine has already limited the names to the reference's list).</summary>
        private bool TryGetRlvDebugSetting(string name, out string value)
        {
            switch (name)
            {
                case "AvatarSex":
                    // LLVOAvatar::getSex: 1 is male
                    value = _selfId != Guid.Empty && IsAvatarFemaleForMotions(_selfId) == false ? "1" : "0";
                    return true;
                case "AspectRatio":
                    value = WorldViewAspectRatio.ToString("F3", CultureInfo.InvariantCulture);
                    return true;
                case "RenderResolutionDivisor":
                    value = RlvRenderResolutionDivisor.ToString(CultureInfo.InvariantCulture);
                    return true;
                case "WindLightUseAtmosShaders":
                    // Atmospheric shading is always on here
                    value = "1";
                    return true;
                default:
                    value = string.Empty;
                    return false;
            }
        }

        private bool SetRlvDebugSetting(string name, string value)
        {
            if (name == "RenderResolutionDivisor" && uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var divisor) == true)
            {
                // A zero divisor renders at full resolution, as in the official pipeline (only N > 1 divides)
                RlvRenderResolutionDivisor = (int)Math.Min(divisor, 64u);
                return true;
            }

            return false;
        }

        /// <summary>
        /// <c>@getenv_*</c>: the forced (personal) sky when there is one, else the sky showing now (the reference's
        /// getTargetSky without forcing). <c>daytime</c> answers -1 while the sky follows a day cycle and 2 while it is
        /// fixed, as the reference does.
        /// </summary>
        private bool TryGetRlvEnvironmentSetting(string name, out string value)
        {
            value = string.Empty;
            if (name == "daytime")
            {
                value = (_personalSky is null ? -1f : 2f).ToString("F6", CultureInfo.InvariantCulture);
                return true;
            }

            return CurrentRlvSkyFrame() is { } frame && RlvSkyCommands.TryGet(frame, name, out value) == true;
        }

        /// <summary>
        /// <c>@setenv_*=force</c>. A sky value edits the personal sky, captured from the sky showing now when there is
        /// none yet (getTargetSky(true)), so it holds across region changes until cleared. <c>daytime</c> fixes the sky
        /// at a point of the nearest day cycle (0 to 1), or with -1 returns to the shared environment.
        /// </summary>
        private bool SetRlvEnvironmentSetting(string name, string option)
        {
            if (name == "daytime")
            {
                return SetRlvDayTime(option);
            }

            if (RlvSkyCommands.IsSkyName(name) == false || BeginPersonalLighting() == false || _personalSky is not { } sky)
            {
                return false;
            }

            if (RlvSkyCommands.TrySet(sky, name, option, out var updated) == false)
            {
                return false;
            }

            _personalSky = updated;
            if (name.EndsWith("texture", StringComparison.Ordinal) == true)
            {
                // A new texture has to be fetched: the full apply queues it
                ApplyEnvironmentSelection(0);
            }
            else
            {
                RefreshLocalEnvironmentLive();
            }

            DiagnosticsHub.Record("rlv-setenv", "RLV environment setting.", new { name, option });
            return true;
        }

        /// <summary>
        /// <c>@setenv_asset:&lt;uuid&gt;</c>, and <c>preset</c> (a sky) and <c>daycycle</c> by asset id or by the name of a
        /// settings item in the Library or, failing that, in the user's own inventory.
        /// </summary>
        private async Task<bool> ApplyRlvEnvironmentAssetAsync(string kind, string option)
        {
            var name = option.Trim();
            var applied = false;
            if (Guid.TryParse(name, out var assetId))
            {
                applied = assetId != Guid.Empty && await LoadLocalEnvironmentAsync(Guid.Empty, assetId, "a script's environment").ConfigureAwait(true);
            }
            else if (kind != "asset" && name.Length > 0)
            {
                var wanted = kind == "preset" ? EnvironmentItemKind.Sky : EnvironmentItemKind.DayCycle;
                foreach (var source in new[] { InventorySource.Library, InventorySource.Personal })
                {
                    var item = InventoryCache.FindItems(source, candidate =>
                            MyEnvironmentsViewModel.IsSettingsItem(candidate)
                            && MyEnvironmentsViewModel.KindOf(candidate) == wanted
                            && string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase))
                        .FirstOrDefault();
                    if (item is not null)
                    {
                        applied = await LoadLocalEnvironmentAsync(item.Id, item.AssetId ?? Guid.Empty, item.Name).ConfigureAwait(true);
                        break;
                    }
                }
            }

            DiagnosticsHub.Record("rlv-setenv", "RLV environment setting.", new { name = kind, option, applied });
            return applied;
        }

        private bool SetRlvDayTime(string option)
        {
            if (RlvSkyCommands.TryParseFloats(option, 1, out var parsed) == false)
            {
                return false;
            }

            var position = parsed[0];
            if (position == -1f)
            {
                ResetPersonalLighting();
                DiagnosticsHub.Record("rlv-setenv", "RLV environment setting.", new { name = "daytime", option });
                return true;
            }

            // The nearest day cycle (local, then parcel, then region), its ground sky track at that point
            var day = _localDay ?? _parcelEnvironmentSettings ?? _regionEnvironmentSettings ?? _environmentSettings;
            if (position < 0f || position > 1f || day is null
                || WorldPersonalSky.Capture(day, DateTimeOffset.UtcNow, position, 0) is not { } sky)
            {
                return false;
            }

            _personalSky = sky;
            ApplyEnvironmentSelection(0);
            NotifyLocalEnvironmentChanged();
            DiagnosticsHub.Record("rlv-setenv", "RLV environment setting.", new { name = "daytime", option });
            return true;
        }

        /// <summary>
        /// Hands the camera restrictions to the render camera (distance and field-of-view limits, the focus lock) and
        /// leaves mouselook when it is no longer allowed (the @setcam_mouselook toggle and the minimum-distance
        /// modifier handlers in rlvhandler.cpp). Lifting RLV, or turning it off, clears the limits.
        /// </summary>
        private void ApplyRlvCameraLimits()
        {
            var limits = default(WorldCameraRlvLimits);
            var canMouselook = true;
            if (_rlv is { Enabled: true } rlv)
            {
                var camera = rlv.Permissions.GetCameraRestrictions();
                limits = new WorldCameraRlvLimits(camera.AvDistMin, camera.AvDistMax, camera.FieldOfViewMin, camera.FieldOfViewMax, camera.IsLocked)
                {
                    OriginDistanceMin = camera.OriginDistMin,
                    OriginDistanceMax = camera.OriginDistMax,
                    Offsets = camera.Offsets,
                };
                canMouselook = camera.CanMouselook;
            }

            if (RenderCamera.RlvLimits != limits)
            {
                RenderCamera.SetRlvLimits(limits);
                if (limits != default)
                {
                    StopCameraPath();
                }

                DiagnosticsHub.Record("rlv-camera", "RLV camera limits changed.", new
                {
                    distanceMin = limits.DistanceMin,
                    distanceMax = limits.DistanceMax,
                    fieldOfViewMin = limits.FieldOfViewMin,
                    fieldOfViewMax = limits.FieldOfViewMax,
                    focusLocked = limits.FocusLocked,
                    originDistanceMin = limits.OriginDistanceMin,
                    originDistanceMax = limits.OriginDistanceMax,
                    eyeOffset = limits.Offsets.Eye?.ToString(),
                    eyeOffsetScale = limits.Offsets.EyeScale,
                    focusOffset = limits.Offsets.Focus?.ToString(),
                });
            }

            if (IsMouselook && canMouselook == false)
            {
                SetMouselook(false);
            }
        }

        /// <summary>The camera's limits and angle for the <c>@getcam_*</c> queries.</summary>
        private CameraSettings RlvCameraSettings()
        {
            var limits = RenderCamera.RlvLimits;
            return new CameraSettings(
                limits.DistanceMin ?? 0f,
                limits.DistanceMax ?? float.MaxValue,
                limits.FieldOfViewMin ?? WorldCamera.MinimumFieldOfView,
                limits.FieldOfViewMax ?? WorldCamera.MaximumFieldOfView,
                0f,
                RenderCamera.FieldOfView)
            {
                AvatarDistance = IsMouselook ? 0f : RenderCamera.AvatarDistance(),
            };
        }

        /// <summary><c>@setcam_fov:&lt;radians&gt;=force</c>, held inside any field-of-view limits.</summary>
        private bool SetRlvFieldOfView(float radians)
        {
            if (float.IsFinite(radians) == false || radians <= 0f)
            {
                return false;
            }

            RenderCamera.FieldOfView = radians;
            DiagnosticsHub.Record("rlv-setcam-fov", "RLV camera field of view.", new { requested = radians, applied = RenderCamera.FieldOfView });
            return true;
        }

        /// <summary>True while an object holds <c>@setenv</c>: only scripts may change the environment.</summary>
        private bool RlvEnvironmentLocked => _rlv is { Enabled: true } rlv && rlv.Permissions.CanSetEnv() == false;

        private LibFopSLop.Protocol.LlsdXml.Map? CurrentRlvSkyFrame()
        {
            if (_personalSky is { } sky)
            {
                return sky;
            }

            var settings = _localDay ?? _parcelEnvironmentSettings ?? _regionEnvironmentSettings ?? _environmentSettings;
            return settings is null
                ? null
                : WorldPersonalSky.Capture(settings, DateTimeOffset.UtcNow, EffectiveForcedEnvironmentPosition, CurrentEnvironmentAltitude);
        }

        /// <summary>Raised on the UI thread after a script changed the outfit, with the outfit as it now stands.</summary>
        public event EventHandler<OutfitChangeResult>? RlvOutfitChanged;

        /// <summary>Raised on the UI thread after every change of what is worn, whoever made it, with the outfit as it now stands.</summary>
        public event EventHandler<InventoryContents>? CurrentOutfitChanged;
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
        Wireframe,
        HighlightTransparent,
        /// <summary>About Land and Region details (<c>@showloc</c>).</summary>
        LocationDetails,
        /// <summary>The build window and beacons (<c>@edit</c>).</summary>
        Build,
        /// <summary>Personal lighting, My Environments and the environment editors (<c>@setenv</c>).</summary>
        Environment,
        /// <summary>Mouselook (<c>@setcam_mouselook</c>, or a camera minimum distance above zero).</summary>
        Mouselook,
        /// <summary>Buying an object or paying one (<c>@buy</c>).</summary>
        BuyObject,
        /// <summary>Paying a resident (<c>@pay</c>).</summary>
        PayResident,
    }
}
