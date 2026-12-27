using System.Globalization;
using System.Numerics;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia;

/// <summary>
/// Links in the chat transcript: hit testing, hover, context menus and the click action. A click runs
/// <c>LLUrlAction::clickAction</c> (llui/llurlaction.cpp:155-170): an email link composes a message, anything the SLURL
/// parser accepts goes through <c>LLURLDispatcher::dispatchFromTextEditor</c> as an untrusted, clicked link
/// (llurldispatcher.cpp:470-488), and the rest opens as a web page.
/// </summary>
public partial class MainWindow : ILinkHost
{
    // LLCommandHandler UNTRUSTED_BLOCK commands: only the viewer's own (trusted) text may run them
    // (llcommandhandler.cpp:115-122).
    private static readonly HashSet<string> BlockedChatLinkCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "add_folder", "balance", "location_login", "object", "remove_folder", "wear_folder",
    };

    // LLFloaterOpenHandler::canHandleUntrusted's list for clicked links (llviewerfloaterreg.cpp:204-232).
    private static readonly HashSet<string> BlockedClickedFloaters = new(StringComparer.Ordinal)
    {
        "camera_presets", "delete_pref_preset", "forget_username", "gltf_asset_editor", "god_tools", "group_picker",
        "hud", "incoming_call", "linkreplace", "message_critical", "message_tos", "save_pref_preset",
        "save_camera_preset", "region_restarting", "outfit_snapshot", "upload_anim_bvh", "upload_anim_anim",
        "upload_image", "upload_model", "upload_script", "upload_sound", "bulk_upload", "legacy_search",
    };

    ISlUrlNameSource? ILinkHost.LinkNames => _viewModel?.ChatLinkNames;

    Guid ILinkHost.LinkSelfId => _viewModel?.SelfId ?? Guid.Empty;

    /// <summary>Forwards <see cref="MainViewModel.ChatLinkLabelsChanged"/> to link text in any window.</summary>
    public event EventHandler? LinkLabelsChanged;

    Task<string> ILinkHost.OpenLinkAsync(SlUrlMatch match, string label, LinkSafetyReport safety, bool trusted) => OpenChatLinkAsync(match, label, safety, trusted);

    ContextMenu ILinkHost.BuildLinkMenu(SlUrlMatch match, string label, LinkSafetyReport safety, bool trusted) => BuildChatLinkMenu(match, label, safety, trusted);

    // Diagnostics answer for the teleport question (null shows the dialog).
    private bool? _chatLinkAutoConfirm;

    /// <summary>The diagnostics <c>chatLinks open</c>: clicks the first link in the text.</summary>
    internal async Task<string> OpenChatLinkTextAsync(string text, bool? confirm, bool trusted = false)
    {
        var match = SlUrlMatcher.FindAll(text, trusted).FirstOrDefault(candidate => candidate.IsLink == true);
        if (match is null)
        {
            return "no link";
        }

        _chatLinkAutoConfirm = confirm;
        try
        {
            var label = SlUrlMatcher.ResolveLabel(match, _viewModel?.ChatLinkNames);
            return await OpenChatLinkAsync(match, label, LinkSafety.Check(match, label, text), trusted);
        }
        finally
        {
            _chatLinkAutoConfirm = null;
        }
    }

    /// <summary>
    /// A link from a web browser (LLAppViewer::handleURL). Before the sign-in a place becomes the place to start at, once;
    /// anything else needs the sign-in first.
    /// </summary>
    internal async Task<string> OpenOutsideLinkAsync(string link)
    {
        if (_viewModel is not { } viewModel || OutsideLinks.IsLink(link) == false)
        {
            return "refused";
        }

        BringToFront();
        string result;
        if (viewModel.IsConnected)
        {
            result = await OpenChatLinkTextAsync(link, confirm: null);
        }
        else if (SlUrl.Parse(link) is { Type: SlUrlType.Location } place && viewModel.ShowLogin)
        {
            viewModel.Login.StartOnceAt(place.LocationString);
            viewModel.Announcer.Announce($"You will start at {place.LocationString} when you sign in.", AnnouncementPriority.Assertive);
            result = "start location";
        }
        else
        {
            viewModel.Announcer.Announce("Sign in first, then open the link again.", AnnouncementPriority.Assertive);
            result = "not signed in";
        }

        DiagnosticsHub.Record("outside-link", "Link from another program.", new { link, result });
        return result;
    }

    /// <summary>The diagnostics <c>chatLinks menu</c>: the headers of the first link's context menu.</summary>
    /// <param name="text">The text with the link.</param>
    /// <param name="pick">The beginning of the entry to click, or empty.</param>
    internal IReadOnlyList<string> DescribeChatLinkMenu(string text, string pick = "")
    {
        var match = GridTimes.AddTo(SlUrlMatcher.FindAll(text), text, TrueTime.Now).FirstOrDefault(candidate => candidate.IsLink == true);
        if (match is null)
        {
            return [];
        }

        var label = SlUrlMatcher.ResolveLabel(match, _viewModel?.ChatLinkNames);
        var items = BuildChatLinkMenu(match, label, LinkSafety.Check(match, label, text)).Items.OfType<MenuItem>().ToArray();
        if (pick.Length > 0 && items.FirstOrDefault(item => item.IsEnabled && item.Header?.ToString()?.StartsWith(pick, StringComparison.Ordinal) == true) is { } picked)
        {
            picked.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        }

        return items
            .Select(item => $"{item.Header}{(item.IsEnabled ? string.Empty : " (off)")}")
            .ToArray();
    }

    private async Task<bool> ConfirmChatLinkTeleportAsync(string regionName)
    {
        if (_chatLinkAutoConfirm is { } answer)
        {
            return answer;
        }

        return await ShowConfirmAsync("Teleport", $"Are you sure you want to teleport to {regionName}?");
    }

    /// <summary>
    /// Opens a link the way a click on it does. <paramref name="trusted"/> is the text widget's
    /// <c>trusted_content</c> (LLUrlAction::clickAction, llurlaction.cpp:96-106).
    /// </summary>
    internal async Task<string> OpenChatLinkAsync(SlUrlMatch match, string label, LinkSafetyReport safety, bool trusted = false)
    {
        if (_viewModel is not { } viewModel)
        {
            return "no session";
        }

        DiagnosticsHub.Record("chat-link", "Chat link clicked.", new { kind = match.Kind.ToString(), url = match.Url, label, trusted });
        try
        {
            if (match.Kind == SlUrlKind.Email)
            {
                await LaunchExternalAsync(match.Url);
                return "email";
            }

            var slurl = SlUrl.Parse(match.Url);
            switch (slurl.Type)
            {
                case SlUrlType.Empty:
                    // SL-20422: [secondlife:/// label] does nothing (llurldispatcher.cpp:137-140).
                    return "empty";
                case SlUrlType.Location:
                    await RemotePlaceWindow.ShowLocationAsync(viewModel, this, slurl.Region, slurl.Position);
                    return "place";
                case SlUrlType.App:
                    return await DispatchChatLinkCommandAsync(viewModel, match, slurl, label, trusted);
                case SlUrlType.HomeLocation:
                case SlUrlType.LastLocation:
                    viewModel.NotifyChatLinkUnsupported(match.Url);
                    return "unsupported";
                default:
                    if (safety.IsWeb == true)
                    {
                        return await OpenClickedPageAsync(match.Url, $"You clicked a link shown as \"{Plain(label + match.Query)}\".", safety);
                    }

                    viewModel.NotifyChatLinkUnsupported(match.Url);
                    return "unsupported";
            }
        }
        catch (Exception exception)
        {
            DiagnosticsHub.Record("chat-link", "Chat link failed.", new { url = match.Url, error = ErrorText.Describe(exception) });
            viewModel.Announcer.Announce($"The link could not be opened: {exception.Message}", AnnouncementPriority.Assertive);
            return "error";
        }
    }

    /// <summary>
    /// The app commands, after LLCommandHandlerRegistry::dispatch's untrusted checks (llcommandhandler.cpp:100-170):
    /// a click from untrusted text allows THROTTLE and CLICK_ONLY commands whose handler accepts it and refuses BLOCK
    /// ones with the blocked-SLurl notice; trusted text runs everything.
    /// </summary>
    private async Task<string> DispatchChatLinkCommandAsync(MainViewModel viewModel, SlUrlMatch match, SlUrl slurl, string label, bool trusted)
    {
        var command = slurl.AppCommand.ToLowerInvariant();
        var path = slurl.AppPath;
        if (trusted == false && BlockedChatLinkCommands.Contains(command) == true)
        {
            viewModel.NotifyChatLinkBlocked(match.Url);
            return "blocked";
        }

        string Part(int index) => index < path.Count ? SlUri.Unescape(path[index]) : string.Empty;
        Guid IdAt(int index) => Guid.TryParse(Part(index), out var id) == true ? id : Guid.Empty;
        var name = label;
        switch (command)
        {
            case "agent":
                return await DispatchAgentLinkAsync(viewModel, match, IdAt(0), path.Count > 1 ? path[1] : string.Empty, name, trusted, path.Count > 2 ? path[2] : string.Empty);
            case "group":
                return DispatchGroupLink(viewModel, match, Part(0), IdAt(0), Part(1).ToLowerInvariant(), name);
            case "teleport":
                return await ConfirmLinkTeleportAsync(viewModel, path, slurl);
            case "region":
                if (path.Count == 0)
                {
                    break;
                }

                // LLRegionHandler re-dispatches as a location (llurldispatcher.cpp:396-428).
                var region = SlUrl.Parse("secondlife://" + string.Join("/", path));
                if (region.Type != SlUrlType.Location)
                {
                    break;
                }

                await RemotePlaceWindow.ShowLocationAsync(viewModel, this, region.Region, region.Position);
                return "place";
            case "worldmap":
                return await ShowLinkOnMapAsync(viewModel, path, label);
            case "parcel":
                if (IdAt(0) == Guid.Empty || Part(1).Equals("about", StringComparison.OrdinalIgnoreCase) == false)
                {
                    break;
                }

                await RemotePlaceWindow.ShowParcelAsync(viewModel, this, IdAt(0), label);
                return "parcel";
            case "objectim":
                if (IdAt(0) == Guid.Empty)
                {
                    break;
                }

                ShowRemoteObjectInspector(viewModel, IdAt(0), slurl.AppQueryMap);
                return "objectim";
            case "inventory":
                return await DispatchInventoryLinkAsync(viewModel, Part(0), IdAt(0), Part(1).ToLowerInvariant());
            case "experience":
                if (IdAt(0) == Guid.Empty || Part(1).Equals("profile", StringComparison.OrdinalIgnoreCase) == false)
                {
                    break;
                }

                viewModel.RequestExperienceProfile(IdAt(0));
                return "experience";
            case "chat":
                if (path.Count >= 2 && await viewModel.SayFromChatLinkAsync(Part(0), path[1]) == true)
                {
                    return "chat";
                }

                break;
            case "search":
                return DispatchSearchLink(viewModel, Part(0), Part(1));
            case "classified":
                // LLClassifiedHandler (llpanelprofileclassifieds.cpp:76-163)
                if (IdAt(0) != Guid.Empty && Part(1) == "about")
                {
                    await ClassifiedWindow.ShowAsync(viewModel, this, IdAt(0), fromSearch: false);
                    return "classified";
                }

                if (path.Count == 1 && Part(0) == "create")
                {
                    ShowProfile(viewModel, viewModel.SelfId, viewModel.SelfName).ShowClassifieds();
                    return "classified";
                }

                break;
            case "pick":
                // LLPickHandler (llpanelprofilepicks.cpp:62-140); picks are kept in the user's own profile
                if (path.Count == 1 && Part(0) == "create")
                {
                    await viewModel.AddPickAsync(viewModel.PickPlaceHere());
                    return "pick";
                }

                break;
            case "event":
                return await DispatchEventLinkAsync(viewModel, match, Part(0), Part(1), Part(2));
            case "openfloater":
                if (trusted == false && path.Count == 1 && BlockedClickedFloaters.Contains(path[0]) == true)
                {
                    viewModel.NotifyChatLinkBlocked(match.Url);
                    return "blocked";
                }

                return DispatchOpenFloaterLink(viewModel, Part(0));
            case "balance":
                // LLBalanceHandler (llstatusbar.cpp): secondlife:///app/balance/request asks for the L$ balance.
                if (path.Count == 1 && path[0] == "request")
                {
                    await viewModel.RefreshBalanceFromServerAsync();
                    return "balance";
                }

                break;
            case "wear_folder":
            case "add_folder":
            case "remove_folder":
                return await DispatchOutfitFolderLinkAsync(viewModel, command, slurl.AppQueryMap);
            case "object":
                return await DispatchObjectLinkAsync(viewModel, match, path, IdAt(0));
            case "location_login":
                // LLLoginLocationAutoHandler only acts at the login screen; once signed in it does nothing.
                return "ignored";
            case "appearance":
                OpenAppearanceEditor(null);
                return "appearance";
            case "help":
                return await OpenClickedPageAsync(HelpUrl(path.Count >= 1 ? path[0] : string.Empty), "You clicked a help link.") == "web" ? "help" : "blocked";
            case "voicecallavatar":
                if (IdAt(0) == Guid.Empty)
                {
                    break;
                }

                await viewModel.StartVoiceCallAsync(IdAt(0), viewModel.ChatLinkNames.FindAgentName(IdAt(0), SlUrlLabelLookup.Agent) ?? IdAt(0).ToString("D"));
                return "voice";
            case "sharewithavatar":
            case "maptrackavatar":
            case "profile":
                if (IdAt(0) == Guid.Empty)
                {
                    break;
                }

                var agentName = viewModel.ChatLinkNames.FindAgentName(IdAt(0), SlUrlLabelLookup.Agent) ?? IdAt(0).ToString("D");
                if (command == "sharewithavatar")
                {
                    viewModel.OpenDirectMessage(IdAt(0), agentName);
                    return "share";
                }

                viewModel.RequestResidentProfile(IdAt(0), agentName);
                return "profile";
            case "keybinding":
            case "gamecontroller":
                viewModel.ShowPreferencesCommand.Execute(null);
                return "preferences";
        }

        viewModel.NotifyChatLinkUnsupported(match.Url);
        return "unsupported";
    }

    // LLAgentHandler (llpanelprofile.cpp:340-497). canHandleUntrusted refuses mute, unmute, block and unblock from
    // untrusted text because they change the block list without asking; verbs match case-sensitively.
    private async Task<string> DispatchAgentLinkAsync(MainViewModel viewModel, SlUrlMatch match, Guid agentId, string verb, string label, bool trusted, string blockName)
    {
        if (trusted == false && verb is "mute" or "unmute" or "block" or "unblock")
        {
            viewModel.NotifyChatLinkBlocked(match.Url);
            return "blocked";
        }

        if (agentId == Guid.Empty)
        {
            viewModel.NotifyChatLinkUnsupported(match.Url);
            return "unsupported";
        }

        var name = viewModel.ChatLinkNames.FindAgentName(agentId, SlUrlLabelLookup.Agent) ?? StripAgentVerbLabel(label);
        switch (verb)
        {
            case "about":
            case "mention":
            case "inspect":
                viewModel.RequestResidentProfile(agentId, name);
                return "profile";
            case "im":
                viewModel.OpenDirectMessage(agentId, name);
                return "im";
            case "pay":
                viewModel.RequestPayAsync(agentId, name);
                return "pay";
            case "offerteleport":
                await RequestPrompts.OfferTeleportAsync(viewModel, this, agentId, name);
                return "offerteleport";
            case "requestfriend":
                await RequestPrompts.OfferFriendshipAsync(viewModel, this, agentId, name);
                return "requestfriend";
            case "removefriend":
                await viewModel.RemoveFriendAsync(agentId, name);
                return "removefriend";
            case "reportAbuse":
                await ShowAbuseReportAsync(agentId, name);
                return "reportabuse";
            case "mute":
                // LLAvatarActions::toggleBlock only when not blocked yet, so a repeat click does not unblock.
                if (viewModel.Client?.Chat.IsMuted(agentId) != true)
                {
                    await viewModel.BlockResidentAsync(agentId, name, confirm: false);
                }

                return "mute";
            case "unmute":
                if (viewModel.Client?.Chat.IsMuted(agentId) == true)
                {
                    await viewModel.UnblockByLinkAsync(agentId, name);
                }

                return "unmute";
            case "block":
                // Adds an object-type mute with the name the link carries (path part 3), then shows the block list.
                if (blockName.Length > 0)
                {
                    await viewModel.MuteObjectAsync(agentId, SlUri.Unescape(blockName));
                    OnMutesRequested(this, EventArgs.Empty);
                }

                return "block";
            case "unblock":
                // Removes the object-type mute by the name as written, without unescaping it (llpanelprofile.cpp:470-479).
                if (blockName.Length > 0)
                {
                    await viewModel.UnmuteObjectAsync(agentId, blockName);
                }

                return "unblock";
            default:
                viewModel.NotifyChatLinkUnsupported(match.Url);
                return "unsupported";
        }
    }

    private static string StripAgentVerbLabel(string label)
    {
        foreach (var prefix in new[] { "Mute ", "Unmute ", "IM ", "Pay ", "Offer Teleport to ", "Friend Request ", "Friend Removal ", "@" })
        {
            if (label.StartsWith(prefix, StringComparison.Ordinal) == true)
            {
                return label[prefix.Length..];
            }
        }

        return label;
    }

    // LLGroupHandler (llgroupactions.cpp:82-145): "create" opens group creation, "list/show" the groups list,
    // <id>/about and <id>/inspect the group; a null id does nothing.
    private string DispatchGroupLink(MainViewModel viewModel, SlUrlMatch match, string first, Guid groupId, string verb, string label)
    {
        if (first == "create")
        {
            viewModel.RequestCreateGroup();
            return "group";
        }

        if (first == "list" && verb == "show")
        {
            ShowViewerPanels(1);
            return "groups";
        }

        if (Guid.TryParse(first, out _) == false || (verb != "about" && verb != "inspect"))
        {
            viewModel.NotifyChatLinkUnsupported(match.Url);
            return "unsupported";
        }

        if (groupId == Guid.Empty)
        {
            return "group-null";
        }

        viewModel.RequestGroupInfo(groupId, viewModel.ChatLinkNames.FindGroupName(groupId) ?? label);
        return "group";
    }

    // LLViewerHelpUtil::buildHelpURL (llviewerhelputil.cpp:42-67) with the default HelpURLFormat
    // (settings.xml:3547-3557); the topic defaults to LLViewerHelp::defaultTopic.
    internal static string HelpUrl(string topic)
    {
        var helpTopic = topic.Length == 0 ? "this_is_fallbacktopic" : SlUri.Unescape(topic);
        return "https://viewer-help.secondlife.com/en/"
            + Uri.EscapeDataString(ViewerIdentity.Channel) + "/"
            + Uri.EscapeDataString(ViewerIdentity.Version) + "/"
            + SlUri.Escape(helpTopic, "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._");
    }

    // wear_category / LLRemoveFolderHandler (llappearancemgr.cpp:4836-4930): folder_name looks in the Library,
    // folder_id in the inventory; wear_folder replaces the outfit, add_folder adds, remove_folder takes it off.
    private async Task<string> DispatchOutfitFolderLinkAsync(MainViewModel viewModel, string command, IReadOnlyDictionary<string, string> query)
    {
        if (viewModel.Client is not { } client)
        {
            return "no session";
        }

        var folderId = Guid.Empty;
        if (command != "remove_folder" && query.TryGetValue("folder_name", out var folderName) == true)
        {
            folderId = viewModel.FindLibraryFolderByName(folderName);
        }

        if (folderId == Guid.Empty && query.TryGetValue("folder_id", out var folderText) == true)
        {
            _ = Guid.TryParse(folderText, out folderId);
        }

        if (folderId == Guid.Empty)
        {
            return "no folder";
        }

        if (command == "remove_folder")
        {
            await client.Appearance.TakeOffFolderAsync(folderId, viewModel.SessionToken);
            return "remove_folder";
        }

        await client.Appearance.ApplyFolderAsync(folderId, command == "add_folder" ? OutfitFolderMode.Add : OutfitFolderMode.Replace, viewModel.SessionToken);
        return command;
    }

    // LLObjectHandler (llchatitemscontainerctrl.cpp:56-127): inspect, zoomin (or the map when the object is not
    // here), block/unblock with the name the link carries, reportAbuse.
    private async Task<string> DispatchObjectLinkAsync(MainViewModel viewModel, SlUrlMatch match, IReadOnlyList<string> path, Guid objectId)
    {
        if (path.Count < 2 || objectId == Guid.Empty)
        {
            viewModel.NotifyChatLinkUnsupported(match.Url);
            return "unsupported";
        }

        string Part(int index) => index < path.Count ? SlUri.Unescape(path[index]) : string.Empty;
        switch (path[1])
        {
            case "inspect":
                viewModel.RequestObjectProperties(objectId, string.Empty);
                return "object-inspect";
            case "zoomin":
                if (viewModel.RenderScene.TryGetObject(objectId, out var worldObject) && worldObject is not null)
                {
                    FrameInWorld(objectId, worldObject.Position);
                    return "object-zoom";
                }

                if (path.Count > 2)
                {
                    // The official fallback passes the object id as the region name (params[0]), so the map opens
                    // and its region search finds nothing; this keeps that outcome: the map, without a track.
                    viewModel.ShowMapCommand.Execute(null);
                }

                return "object-map";
            case "block":
                if (path.Count > 2)
                {
                    await viewModel.MuteObjectAsync(objectId, Part(2));
                    OnMutesRequested(this, EventArgs.Empty);
                }

                return "object-block";
            case "unblock":
                // The official handler removes the mute by the name as written, without unescaping it.
                if (path.Count > 2)
                {
                    await viewModel.UnmuteObjectAsync(objectId, path[2]);
                }

                return "object-unblock";
            case "reportAbuse":
                await ShowAbuseReportAsync(objectId, string.Empty, isObject: true);
                return "object-report";
            default:
                viewModel.NotifyChatLinkUnsupported(match.Url);
                return "unsupported";
        }
    }

    // LLTeleportHandler (llurldispatcher.cpp:286-334): always asks first ("TeleportViaSLAPP"); the wiki's default
    // position when the link has none is the region centre on the ground.
    private async Task<string> ConfirmLinkTeleportAsync(MainViewModel viewModel, IReadOnlyList<string> path, SlUrl slurl)
    {
        if (path.Count < 1)
        {
            viewModel.NotifyChatLinkUnsupported(slurl.AppCommand);
            return "unsupported";
        }

        var regionName = SlUri.Unescape(path[0]);
        var position = ReadLinkPosition(path);
        var confirmed = await ConfirmChatLinkTeleportAsync(regionName);
        DiagnosticsHub.Record("chat-link", "Teleport link answered.", new { regionName, confirmed });
        if (confirmed == false)
        {
            return "teleport-cancelled";
        }

        await viewModel.TeleportToRegionPointAsync(regionName, position.X, position.Y, position.Z);
        return "teleport";
    }

    // LLWorldMapHandler (llfloaterworldmap.cpp:120-160): tracks the location on the map, default 128,128,0.
    private async Task<string> ShowLinkOnMapAsync(MainViewModel viewModel, IReadOnlyList<string> path, string label)
    {
        if (path.Count < 1 || viewModel.RlvPermits(RlvViewerFeature.WorldMap) == false)
        {
            return "map-refused";
        }

        var regionName = SlUri.Unescape(path[0]);
        var target = await viewModel.ResolveChatLinkLocationAsync(regionName, ReadLinkPosition(path), label);
        if (target is null)
        {
            return "map-missing";
        }

        viewModel.RequestMapFocus(target);
        return "map";
    }

    private static Vector3 ReadLinkPosition(IReadOnlyList<string> path)
    {
        float Read(int index, float fallback) =>
            index < path.Count && float.TryParse(SlUri.Unescape(path[index]), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) == true
                ? value
                : fallback;
        return new Vector3(Read(1, 128f), Read(2, 128f), Read(3, 0f));
    }

    // LLInventoryHandler (llinventorybridge.cpp / llinventorypanel.cpp): "show" opens inventory, "<id>/select" selects
    // the item.
    private async Task<string> DispatchInventoryLinkAsync(MainViewModel viewModel, string first, Guid itemId, string verb)
    {
        OnInventoryRequested(this, EventArgs.Empty);
        if (first.Equals("show", StringComparison.OrdinalIgnoreCase) == true || itemId == Guid.Empty)
        {
            return "inventory";
        }

        if (verb == "select" && _inventoryWindow?.ViewModel is { } inventory)
        {
            await inventory.ShowItemByIdAsync(itemId);
            return "inventory-select";
        }

        return "inventory";
    }

    // LLEventHandler (lleventnotifier.cpp:41-91): secondlife:///app/event/<number>/details, and .../notify/enable or disable.
    private async Task<string> DispatchEventLinkAsync(MainViewModel viewModel, SlUrlMatch match, string number, string verb, string choice)
    {
        if (uint.TryParse(number, out var eventId) == false || eventId == 0 || verb is not ("details" or "notify") || (verb == "notify" && choice.Length == 0))
        {
            viewModel.NotifyChatLinkUnsupported(match.Url);
            return "unsupported";
        }

        OnSearchRequested(this, EventArgs.Empty);
        if (_searchWindow?.DataContext is not SearchViewModel search)
        {
            return "ignored";
        }

        await search.ShowEventAsync(eventId);
        if (verb == "notify" && search.ShowReminderAction && viewModel.EventReminders.Contains(eventId) != (choice == "enable"))
        {
            await search.ToggleReminderAsync();
        }

        return "event";
    }

    // LLSearchHandler (llfloatersearch.cpp): secondlife:///app/search/<category>/<term>.
    private string DispatchSearchLink(MainViewModel viewModel, string category, string term)
    {
        var searchCategory = category.ToLowerInvariant() switch
        {
            "groups" => SearchCategory.Groups,
            "places" or "destinations" => SearchCategory.Places,
            "events" => SearchCategory.Events,
            "classifieds" => SearchCategory.Classifieds,
            _ => SearchCategory.People,
        };
        OnSearchRequested(this, EventArgs.Empty);
        _searchWindow?.StartSearch(searchCategory, term);
        return "search";
    }

    // LLFloaterOpenHandler (llfloaterreg.cpp via llviewerfloaterreg.cpp): the floaters this viewer has a window for.
    private string DispatchOpenFloaterLink(MainViewModel viewModel, string floater)
    {
        switch (floater.ToLowerInvariant())
        {
            case "inventory":
                OnInventoryRequested(this, EventArgs.Empty);
                return "floater";
            case "search":
                OnSearchRequested(this, EventArgs.Empty);
                return "floater";
            case "world_map":
            case "worldmap":
                OnMapRequested(this, EventArgs.Empty);
                return "floater";
            case "preferences":
                viewModel.ShowPreferencesCommand.Execute(null);
                return "floater";
            case "appearance":
                OpenAppearanceEditor(null);
                return "floater";
            default:
                viewModel.NotifyChatLinkUnsupported("secondlife:///app/openfloater/" + floater);
                return "unsupported";
        }
    }

    /// <summary>
    /// The remote object inspector (LLInspectRemoteObject, llinspectremoteobject.cpp:95-175): name, owner, location, and
    /// Map / Block / Close.
    /// </summary>
    private void ShowRemoteObjectInspector(MainViewModel viewModel, Guid objectId, IReadOnlyDictionary<string, string> query)
    {
        var name = query.GetValueOrDefault("name") ?? string.Empty;
        _ = Guid.TryParse(query.GetValueOrDefault("owner"), out var ownerId);
        var groupOwned = query.GetValueOrDefault("groupowned") is "true" or "1";
        var location = query.GetValueOrDefault("slurl") ?? string.Empty;
        var ownerName = ownerId == Guid.Empty
            ? "Unknown"
            : (groupOwned == true
                ? viewModel.ChatLinkNames.FindGroupName(ownerId)
                : viewModel.ChatLinkNames.FindAgentName(ownerId, SlUrlLabelLookup.Agent)) ?? ownerId.ToString("D");

        var stack = new StackPanel { Spacing = 8, Margin = new global::Avalonia.Thickness(14) };
        stack.Children.Add(new SelectableTextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        var window = new Window
        {
            Title = $"Object — {name}",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = stack,
        };

        var ownerButton = new Button { Content = $"Owner: {ownerName}", IsEnabled = ownerId != Guid.Empty };
        ownerButton.Click += (_, _) =>
        {
            if (groupOwned == true)
            {
                viewModel.RequestGroupInfo(ownerId, ownerName);
            }
            else
            {
                viewModel.RequestResidentProfile(ownerId, ownerName);
            }
        };
        stack.Children.Add(ownerButton);

        var place = SlUrl.Parse("secondlife://" + location);
        var hasLocation = location.Length > 0 && place.Type == SlUrlType.Location;
        var placeLabel = hasLocation == true ? place.LocationString : "Location unknown";
        var teleportButton = new Button { Content = $"Teleport to {placeLabel}", IsEnabled = hasLocation };
        teleportButton.Click += async (_, _) =>
        {
            window.Close();
            await ConfirmLinkTeleportAsync(
                viewModel,
                [SlUri.Escape(place.Region, string.Empty), place.Position.X.ToString(CultureInfo.InvariantCulture), place.Position.Y.ToString(CultureInfo.InvariantCulture), place.Position.Z.ToString(CultureInfo.InvariantCulture)],
                place);
        };
        stack.Children.Add(teleportButton);

        var buttons = new StackPanel { Orientation = global::Avalonia.Layout.Orientation.Horizontal, Spacing = 8, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right };
        var mapButton = new Button { Content = "Map", IsEnabled = hasLocation };
        mapButton.Click += async (_, _) =>
        {
            window.Close();
            var target = await viewModel.ResolveChatLinkLocationAsync(place.Region, place.Position, name);
            if (target is not null)
            {
                viewModel.RequestMapFocus(target);
            }
        };
        var blockButton = new Button { Content = "Block", IsEnabled = viewModel.Client?.Chat.IsMuted(objectId) == false };
        blockButton.Click += async (_, _) =>
        {
            window.Close();
            await viewModel.MuteObjectAsync(objectId, name);
        };
        var closeButton = new Button { Content = "Close", IsCancel = true, IsDefault = true };
        closeButton.Click += (_, _) => window.Close();
        buttons.Children.Add(mapButton);
        buttons.Children.Add(blockButton);
        buttons.Children.Add(closeButton);
        stack.Children.Add(buttons);
        DiagnosticsHub.Record("chat-link", "Remote object inspector shown.", new { objectId, name, ownerId, groupOwned, location });
        window.Show(this);
    }

    /// <summary>The per-kind link menus (menu_url_*.xml, handlers in llui/llurlaction.cpp).</summary>
    internal ContextMenu BuildChatLinkMenu(SlUrlMatch match, string label, LinkSafetyReport safety, bool trusted = false)
    {
        var menu = new ContextMenu();
        void AddGridTime(GridTimeMatch time)
        {
            var now = TrueTime.Now;
            var use24Hours = _viewModel?.Settings.Use24HourClock == true;
            menu.Items.Add(new MenuItem { Header = time.Describe(now, use24Hours), IsEnabled = false });
            foreach (var (header, minutes) in new[] { ("Remind me ten minutes before", 10), ("Remind me at that time", 0) })
            {
                var due = time.From.AddMinutes(-minutes);
                Add(header, () => SetReminderAsync(due), time.IsDayKnown && due > now);
            }

            Add("Copy in my time", () => CopyTextAsync(time.OwnTime(use24Hours)));

            Task SetReminderAsync(DateTimeOffset due)
            {
                _viewModel?.RemindOf(due, time.Line);
                return Task.CompletedTask;
            }
        }

        void Add(string header, Func<Task> action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += async (_, _) => await action();
            menu.Items.Add(item);
        }

        if (match is GridTimeMatch time)
        {
            AddGridTime(time);
            return menu;
        }

        Task Open() => OpenChatLinkAsync(match, label, safety, trusted);
        Task CopyUrl() => CopyTextAsync(match.Url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) == true ? match.Url[7..] : match.Url);
        Task CopyLabel() => CopyTextAsync(label);
        var slurl = SlUrl.Parse(match.Url);
        var verb = match.Verb.ToLowerInvariant();
        switch (match.Kind)
        {
            case SlUrlKind.Http:
            case SlUrlKind.HttpLabel:
            case SlUrlKind.IPv6:
            case SlUrlKind.InvalidSlurl:
                Add("Open Web Page", Open);
                Add("Copy URL to clipboard", CopyUrl);
                break;
            case SlUrlKind.Email:
                Add("Compose Email in an External client", Open);
                Add("Copy Email to clipboard", CopyLabel);
                break;
            case SlUrlKind.Agent:
            case SlUrlKind.AgentMention:
                Add("View Profile", () =>
                {
                    _viewModel?.RequestResidentProfile(match.Id, StripAgentVerbLabel(label));
                    return Task.CompletedTask;
                });
                Add("Send IM...", () =>
                {
                    _viewModel?.OpenDirectMessage(match.Id, StripAgentVerbLabel(label));
                    return Task.CompletedTask;
                }, _viewModel?.RlvAllowsConversation(match.Id) != false);
                if (_viewModel is { } owner)
                {
                    Add("Add Friend...", () => RequestPrompts.OfferFriendshipAsync(owner, this, match.Id, StripAgentVerbLabel(label)));
                    Add("Remove Friend...", () => owner.RemoveFriendAsync(match.Id, StripAgentVerbLabel(label)));
                    Add("Report Abuse", () => ShowAbuseReportAsync(match.Id, StripAgentVerbLabel(label)));
                }

                Add("Copy Name to clipboard", () => CopyTextAsync(StripAgentVerbLabel(label)));
                Add("Copy SLurl to clipboard", CopyUrl);
                break;
            case SlUrlKind.Group:
                Add("Show Group Information", Open);
                Add("Copy Group to clipboard", CopyLabel);
                Add("Copy SLurl to clipboard", CopyUrl);
                break;
            case SlUrlKind.Slurl:
            case SlUrlKind.Place:
            case SlUrlKind.Region:
                Add("Show Place Information", Open);
                Add("Show on Map", () => ShowLocationOnMapAsync(slurl, label));
                Add("Teleport to Location", () => TeleportToLinkLocationAsync(slurl));
                Add("Copy SLurl to clipboard", CopyUrl);
                break;
            case SlUrlKind.Teleport:
                Add("Teleport to this Location", Open);
                Add("Show on Map", () => ShowLocationOnMapAsync(TeleportLinkLocation(slurl), label));
                Add("Copy SLurl to clipboard", CopyUrl);
                break;
            case SlUrlKind.WorldMap:
                Add("Show on Map", Open);
                Add("Teleport to Location", () => TeleportToLinkLocationAsync(TeleportLinkLocation(slurl)));
                Add("Copy SLurl to clipboard", CopyUrl);
                break;
            case SlUrlKind.ObjectIm:
                var objectLocation = SlUrl.Parse("secondlife://" + (slurl.AppQueryMap.GetValueOrDefault("slurl") ?? string.Empty));
                Add("Object Profile...", Open);
                if (_viewModel is { } objectOwner)
                {
                    Add("Block...", () => objectOwner.MuteObjectAsync(match.Id, label));
                    if (Guid.TryParse(slurl.AppQueryMap.GetValueOrDefault("owner"), out var blockedOwner) && blockedOwner != objectOwner.SelfId
                        && slurl.AppQueryMap.GetValueOrDefault("groupowned") is not ("true" or "1"))
                    {
                        Add("Block Owner...", async () => await objectOwner.BlockResidentAsync(blockedOwner, await objectOwner.OwnerNameAsync(blockedOwner, label)));
                    }

                    Add("Report Abuse...", () => ShowAbuseReportAsync(match.Id, label, isObject: true));
                }

                if (objectLocation.Type == SlUrlType.Location)
                {
                    Add("Show on Map", () => ShowLocationOnMapAsync(objectLocation, label));
                    Add("Teleport to Object Location", () => TeleportToLinkLocationAsync(objectLocation));
                }

                Add("Copy Object Name to clipboard", CopyLabel);
                Add("Copy SLurl to clipboard", CopyUrl);
                break;
            case SlUrlKind.Inventory:
                Add("Show Inventory Item", Open);
                Add("Copy Name to clipboard", CopyLabel);
                Add("Copy SLurl to clipboard", CopyUrl);
                break;
            case SlUrlKind.Parcel:
                Add("Show Parcel Information", Open);
                Add("Copy SLurl to clipboard", CopyUrl);
                break;
            case SlUrlKind.ExperienceProfile:
                Add("Copy SLurl to clipboard", CopyUrl);
                break;
            default:
                Add("Run This Command", Open);
                Add("Copy SLurl to clipboard", CopyUrl);
                break;
        }

        DiagnosticsHub.Record("chat-link", "Chat link menu opened.", new { kind = match.Kind.ToString(), verb, items = menu.Items.Count });
        return menu;
    }

    private static SlUrl TeleportLinkLocation(SlUrl app)
    {
        if (app.AppPath.Count < 1)
        {
            return app;
        }

        var position = ReadLinkPosition(app.AppPath);
        return SlUrl.Parse(string.Create(
            CultureInfo.InvariantCulture,
            $"secondlife://{app.AppPath[0]}/{position.X}/{position.Y}/{position.Z}"));
    }

    private async Task ShowLocationOnMapAsync(SlUrl location, string label)
    {
        if (_viewModel is not { } viewModel || location.Type != SlUrlType.Location)
        {
            return;
        }

        var target = await viewModel.ResolveChatLinkLocationAsync(location.Region, location.Position, label);
        if (target is not null)
        {
            viewModel.RequestMapFocus(target);
        }
    }

    // Url.Teleport (LLUrlAction::teleportToLocation, llurlaction.cpp:118-130) runs the teleport app link, which asks first.
    private async Task TeleportToLinkLocationAsync(SlUrl location)
    {
        if (_viewModel is not { } viewModel || location.Type != SlUrlType.Location)
        {
            return;
        }

        var confirmed = await ConfirmChatLinkTeleportAsync(location.Region);
        if (confirmed == true)
        {
            await viewModel.TeleportToRegionPointAsync(location.Region, location.Position.X, location.Position.Y, location.Position.Z);
        }
    }

    private async Task LaunchExternalAsync(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) == false)
        {
            return;
        }

        var launcher = TopLevel.GetTopLevel(this)?.Launcher;
        if (launcher is not null)
        {
            await launcher.LaunchUriAsync(uri);
        }
    }

    private Task CopyTextAsync(string text) => CopyToClipboardAsync(text, "Copied to the clipboard.");

    private void OnChatLinkLabelsChanged(object? sender, EventArgs e) => LinkLabelsChanged?.Invoke(this, EventArgs.Empty);
}
