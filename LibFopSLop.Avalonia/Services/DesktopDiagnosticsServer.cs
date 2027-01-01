using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Runtime;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;
using SkiaSharp;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// The diagnostics server of the desktop viewer: the shared one plus the actions that open, read or drive a window
    /// of the desktop.
    /// </summary>
    public sealed partial class DesktopDiagnosticsServer : DiagnosticsServer
    {
        private LibFopSLop.Avalonia.Views.EditorWindow? _notecardEmbedWindow;
        private LibFopSLop.Avalonia.Views.EditorWindow? _scriptEditorWindow;
        private Guid? _favoriteProbeId;
        private string? _lastOfferChoice;
        private Guid? _multiProbeFolderId;
        private readonly List<Guid> _multiProbeIds = [];
        private readonly List<Guid> _notecardEmbedCopies = [];
        private Guid? _notecardEmbedProbeFolder;
        private Guid? _scriptProbeId;
        private ItemThumbnailViewModel? _thumbnailModel;
        private Guid? _thumbnailProbeId;

        private DesktopDiagnosticsServer(
            MainViewModel viewModel,
            Func<WorldViewport?> viewportAccessor,
            Action<string> selectCenterTab,
            TcpListener listener)
            : base(viewModel, viewportAccessor, selectCenterTab, listener)
        {
        }

        public static new DesktopDiagnosticsServer? StartFromEnvironment(
            MainViewModel viewModel,
            Func<WorldViewport?> viewportAccessor,
            Action<string> selectCenterTab)
        {
            return ListenFromEnvironment() is { } listener
                ? new DesktopDiagnosticsServer(viewModel, viewportAccessor, selectCenterTab, listener)
                : null;
        }

        /// <summary>The actions with an answer of their own.</summary>
        internal override async Task<HttpResponse?> HandleWindowInputAsync(string action, JsonElement root, CancellationToken token)
        {
            if (string.Equals(action, "chatLinks", StringComparison.Ordinal) == true)
            {
                // Chat links: {text?} describes the links found in text; {rows?} reports the selected conversation's
                // links; {open?} (text or url) clicks the first link in it, {confirm?} answering a teleport question
                // (true teleports, false cancels; absent shows the dialog); {menu?} lists the context menu headers;
                // {trusted?} clicks as trusted text (default false, like chat); {windows?} lists the links shown by
                // link text in every open window; {hover?} shows the hover of the last transcript link whose address holds
                // that text ("" ends it); {mentionSound?} sets PlaySoundChatMention for the session. The result
                // lists each conversation's unread and unread-mention state and the UI sound count.
                var linkText = ReadString(root, "text", string.Empty);
                var linkMentionSound = ReadOptionalFlag(root, "mentionSound");
                var linkTrusted = ReadOptionalFlag(root, "trusted") ?? false;
                var linkWindows = ReadOptionalFlag(root, "windows") ?? false;
                var linkOpen = ReadString(root, "open", string.Empty);
                var linkMenu = ReadString(root, "menu", string.Empty);
                var linkRows = root.TryGetProperty("rows", out var linkRowsProperty) && linkRowsProperty.TryGetInt32(out var linkRowsValue) ? linkRowsValue : 20;
                var linkConfirm = ReadOptionalFlag(root, "confirm");
                var linkResult = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var main = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    if (linkMentionSound is { } mentionSound)
                    {
                        _viewModel.Settings.PlaySoundChatMention = mentionSound;
                    }

                    object? described = linkText.Length == 0
                        ? null
                        : _viewModel.DescribeChatLinks(linkText).Select(entry => new
                        {
                            kind = entry.Match.Kind.ToString(),
                            start = entry.Match.Start,
                            length = entry.Match.Length,
                            url = entry.Match.Url,
                            label = entry.Label,
                            query = entry.Match.Query,
                            tooltip = entry.Match.Tooltip,
                            isLink = entry.Match.IsLink,
                            underline = entry.Match.Underline.ToString(),
                            id = entry.Match.Id,
                            official = entry.Safety.IsOfficial,
                            warnings = entry.Safety.Warnings.ToString(),
                            badge = LibFopSLop.Avalonia.Views.LinkMarks.For(entry.Safety).Trim('\u2060', '\u00A0'),
                            hover = LibFopSLop.Avalonia.Views.LinkBadges.DescribeHover(entry.Match, entry.Safety),
                        }).ToArray();
                    string? opened = null;
                    if (linkOpen.Length > 0)
                    {
                        opened = await main.OpenChatLinkTextAsync(linkOpen, linkConfirm, linkTrusted);
                    }

                    var menuHeaders = linkMenu.Length > 0 ? main.DescribeChatLinkMenu(linkMenu, ReadString(root, "pick", string.Empty)) : null;
                    bool? hovering = root.TryGetProperty("hover", out _) == true ? main.Transcript.HoverTranscriptLink(ReadString(root, "hover", string.Empty)) : null;
                    var windows = linkWindows == true ? LibFopSLop.Avalonia.Views.LinkText.DescribeOpenWindows() : null;
                    return new
                    {
                        described,
                        opened,
                        trusted = linkTrusted,
                        keyboardMode = _viewModel.ChatLinkNames.KeyboardMode,
                        menu = menuHeaders,
                        hovering,
                        windows,
                        mentionSound = _viewModel.Settings.PlaySoundChatMention,
                        uiSoundsPlayed = _viewModel.UiSoundsPlayed,
                        conversations = _viewModel.Conversations.Select(conversation => new
                        {
                            title = conversation.Title,
                            kind = conversation.Kind.ToString(),
                            unread = conversation.UnreadCount,
                            unreadMention = conversation.HasUnreadMention,
                        }).ToArray(),
                        transcript = main.Transcript.DescribeTranscriptLinks(linkRows),
                    };
                });
                return JsonResponse(200, new { ok = true, action = "chatLinks", result = linkResult });
            }

            if (action == "sampleQuestion")
            {
                return JsonResponse(200, new { ok = true, action, result = await Dispatcher.UIThread.InvokeAsync(() => ShowSampleQuestion(root)) });
            }

            if (string.Equals(action, "urlRules", StringComparison.Ordinal) == true)
            {
                // Address rules and questions (UF1): {add?: text, allow?, use?: Music|WebLink|RequestedPage} adds a rule as
                // typed in the rules window; {remove?: pattern}; {evaluate?: url, use?} asks the lists; {answer?: Allow|
                // AllowDomain|AllowAddress|Block|BlockDomain|BlockAddress, stopAsking?} presses a button of the open question;
                // {auto?: choice or "off"} answers every later question by itself; {browser?: false} records pages instead of
                // opening them; {confirmLinks?} sets ConfirmWebLinks; {request?: url, message?, object?} acts out an
                // llLoadURL; {window?} opens the rules window. Reports the rules, the open question and ConfirmWebLinks.
                var rulesResult = await Dispatcher.UIThread.InvokeAsync(() => RunUrlRules(root));
                return JsonResponse(200, new { ok = true, action = "urlRules", result = rulesResult });
            }

            if (string.Equals(action, "parcelMusic", StringComparison.Ordinal) == true)
            {
                // Parcel music (UF2): {play?: true for the current parcel's stream, or a url} goes through the address
                // question; {stop?}; {station?: name in My stations}; {key?: PlayPause|Stop|Next|Previous} acts as the
                // keyboard's music key; {breakOff?: true} ends the station's connection. Does not wait for the question:
                // poll the reported state, source and byte count.
                var musicResult = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var main = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    var music = main.Music ?? throw new InvalidOperationException("Nothing plays music yet.");
                    if (ReadOptionalFlag(root, "stop") == true)
                    {
                        music.Stop();
                    }

                    if (root.TryGetProperty("play", out var playProperty) == true)
                    {
                        var playUrl = playProperty.ValueKind == JsonValueKind.String ? playProperty.GetString() : _viewModel.CurrentParcel?.MusicUrl;
                        _ = music.PlayParcelAsync(playUrl);
                    }

                    if (ReadString(root, "station", string.Empty) is { Length: > 0 } stationName)
                    {
                        _ = music.PlayStationAsync(_viewModel.MusicStations.FirstOrDefault(station => station.Name == stationName)
                            ?? throw new InvalidOperationException("There is no station of that name."));
                    }

                    if (Enum.TryParse<MediaKey>(ReadString(root, "key", string.Empty), ignoreCase: true, out var musicKey) == true)
                    {
                        main.OnMediaKey(musicKey);
                    }

                    if (ReadFlag(root, "breakOff") == true)
                    {
                        music.BreakOff();
                    }

                    return main.DescribeParcelMusic();
                });
                return JsonResponse(200, new { ok = true, action = "parcelMusic", result = musicResult });
            }

            if (string.Equals(action, "chatAlerts", StringComparison.Ordinal) == true)
            {
                // Chat text alerts (TA1): {texts?: [..], sound?, highlight?} change them for the session; {sample?: text}
                // adds an incoming nearby line on this computer only. Reports the settings, the UI sound count and the
                // highlighted parts of the transcript.
                var alertsResult = await Dispatcher.UIThread.InvokeAsync(() => RunChatAlerts(root));
                return JsonResponse(200, new { ok = true, action = "chatAlerts", result = alertsResult });
            }

            if (string.Equals(action, "rlvWindow", StringComparison.Ordinal) == true)
            {
                // Opens the RLV restrictions window; the window action (type RlvWindow) reads and drives it.
                var rlvWindowOpen = await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.ShowRlvWindow() is not null);
                DiagnosticsHub.Record("rlv", "RLV window opened by diagnostics.", new { open = rlvWindowOpen });
                return JsonResponse(200, new { ok = rlvWindowOpen, action = "rlvWindow" });
            }

            if (action == "dataFolder")
            {
                // dataFolder {prepare?: true}: where this run keeps its files; prepare does what File, Keep everything beside the program does after its question.
                var prepared = ReadFlag(root, "prepare")
                    ? await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.PreparePortable())
                    : null;
                return JsonResponse(200, new { ok = prepared != false, action, PortableData.Root, PortableData.IsOn, PortableData.IsPrepared, PortableData.NotCopied });
            }

            if (action is "personLabel" or "settingsFile")
            {
                // personLabel {id, name?, color? "#RRGGBB"}: the user's own label for a resident; both empty removes it.
                // settingsFile {path, load?: true}: File, Save settings to a file / Load settings from a file.
                var done = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (action == "personLabel")
                    {
                        _viewModel.SetPersonLabel(Guid.Parse(ReadString(root, "id")), ReadString(root, "name", string.Empty), ReadString(root, "color", string.Empty));
                        return true;
                    }

                    return GetUiTopLevel() is MainWindow main
                        && (ReadFlag(root, "load") ? main.ImportSettings(ReadString(root, "path")) : main.ExportSettings(ReadString(root, "path")));
                });
                DiagnosticsHub.Record("window", "Settings file or label changed by diagnostics.", new { action, done });
                return JsonResponse(200, new { ok = done, action });
            }

            if (action == "modelUpload")
            {
                // modelUpload {path?, medium?, low?, lowest?, physics?}: opens File, Upload mesh model, loads the file, then
                // the files for its levels and physics shape, and waits for the result. The window
                // action (type ModelUploadWindow) sets the options and presses the buttons.
                var path = ReadString(root, "path", string.Empty);
                var state = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if ((GetUiTopLevel() as MainWindow)?.ShowModelUploadWindow()?.ViewModel is not { } upload)
                    {
                        return null;
                    }

                    if (path.Length > 0)
                    {
                        await upload.LoadAsync(path).ConfigureAwait(true);
                    }

                    foreach (var (key, level) in new[] { ("medium", upload.MediumFile), ("low", upload.LowFile), ("lowest", upload.LowestFile), ("physics", upload.PhysicsFile) })
                    {
                        if (ReadString(root, key, string.Empty) is { Length: > 0 } file)
                        {
                            await upload.LoadLevelAsync(level, file).ConfigureAwait(true);
                        }
                    }

                    return upload.Describe();
                });
                DiagnosticsHub.Record("upload", "Model upload window opened by diagnostics.", new { path, state });
                return JsonResponse(200, new { ok = state is not null, action, state });
            }

            if (string.Equals(action, "volumeLevels", StringComparison.Ordinal) == true)
            {
                // The status bar's volume levels: {open?, shot? path, level? label, percent?, muted?}.
                var levels = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ReadFlag(root, "open"))
                    {
                        var popup = (GetUiTopLevel() as MainWindow)?.OpenVolumeLevels();
                        if (popup is not null && ReadString(root, "shot", string.Empty) is { Length: > 0 } levelsShot)
                        {
                            popup.UpdateLayout();
                            SaveWindowPicture(popup, levelsShot);
                        }
                    }

                    var wanted = ReadString(root, "level", string.Empty);
                    if (_viewModel.VolumeLevels.FirstOrDefault(level => level.Label == wanted) is { } chosen)
                    {
                        if (TryReadNumber(root, "percent", out var levelPercent))
                        {
                            chosen.Percent = levelPercent;
                        }

                        if (root.TryGetProperty("muted", out _))
                        {
                            chosen.IsMuted = ReadFlag(root, "muted");
                        }
                    }

                    return _viewModel.VolumeLevels.Select(static level => new { level.Label, level.Percent, level.IsMuted }).ToArray();
                });
                return JsonResponse(200, new { ok = true, action, levels });
            }

            if (string.Equals(action, "gridStatus", StringComparison.Ordinal) == true)
            {
                // Opens Grid status; the grid-status event reports what the status page said.
                await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.ShowGridStatus());
                return JsonResponse(200, new { ok = true, action });
            }

            if (string.Equals(action, "recentPeople", StringComparison.Ordinal) == true)
            {
                // Who spoke or was written to: {open?}.
                var recent = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ReadFlag(root, "open"))
                    {
                        (GetUiTopLevel() as MainWindow)?.ShowRecentPeople();
                    }

                    return _viewModel.ListRecentPeople();
                });
                return JsonResponse(200, new { ok = true, action, people = recent });
            }

            if (string.Equals(action, "blueprint", StringComparison.Ordinal) == true)
            {
                // Saved objects: {save: path, ids: [root...]} | {open: path} shows the window | {build: path, x, y, z} builds it there.
                try
                {
                    if (ReadString(root, "save", string.Empty) is { Length: > 0 } savePath)
                    {
                        var ids = root.TryGetProperty("ids", out var idList) ? idList.EnumerateArray().Select(static id => id.GetGuid()).ToArray() : [];
                        var capture = await Dispatcher.UIThread.InvokeAsync(() => _viewModel.CaptureObjectsAsync(ids));
                        await File.WriteAllTextAsync(savePath, capture.Blueprint.Write()).ConfigureAwait(false);
                        return JsonResponse(200, new { ok = true, action, message = MainViewModel.DescribeCapture(capture, savePath) });
                    }

                    if (ReadString(root, "open", string.Empty) is { Length: > 0 } openPath)
                    {
                        var shown = await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.ShowBuildFromFile(openPath) == true);
                        return JsonResponse(200, new { ok = shown, action });
                    }

                    var blueprint = LibFopSLop.Client.Blueprints.ObjectBlueprint.Read(await File.ReadAllTextAsync(ReadString(root, "build", string.Empty)).ConfigureAwait(false));
                    var place = new Vector3(
                        TryReadNumber(root, "x", out var placeX) ? (float)placeX : 128,
                        TryReadNumber(root, "y", out var placeY) ? (float)placeY : 128,
                        TryReadNumber(root, "z", out var placeZ) ? (float)placeZ : 25);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var roots = await Dispatcher.UIThread.InvokeAsync(() => _viewModel.BuildObjectsAsync(blueprint, place));
                    return JsonResponse(200, new { ok = true, action, roots, milliseconds = clock.ElapsedMilliseconds });
                }
                catch (Exception exception) when (exception is not HttpRequestException)
                {
                    return JsonResponse(200, new { ok = false, action, error = ErrorText.Describe(exception) });
                }
            }

            if (string.Equals(action, "quickActions", StringComparison.Ordinal) == true)
            {
                // {sitAgain:true} {touchAgain:true} {inventoryList: path} {onBattery: true|false, until the next look} {idleSeconds: pretend} {touch:true} and the state they leave.
                var listPath = ReadString(root, "inventoryList", string.Empty);
                var quick = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (ReadOptionalFlag(root, "onBattery") is { } onBattery)
                    {
                        _viewModel.SetOnBattery(onBattery);
                    }

                    if (TryReadNumber(root, "dataUsedGigabytes", out var pretendedData))
                    {
                        _viewModel.CheckDataLimit((long)(pretendedData * DataLimit.Gigabyte));
                    }

                    if (ReadFlag(root, "randomOutfit"))
                    {
                        await _viewModel.WearRandomOutfitAsync();
                    }

                    if (ReadOptionalFlag(root, "inBackground") is { } inBackground)
                    {
                        _viewModel.SetInBackground(inBackground);
                    }

                    if (GetUiTopLevel() is MainWindow watched)
                    {
                        watched.WatchesForeground = ReadOptionalFlag(root, "watchForeground") ?? watched.WatchesForeground;
                    }

                    if (TryReadNumber(root, "idleSeconds", out var idleSeconds))
                    {
                        IdleClock.Pretend(TimeSpan.FromSeconds(idleSeconds));
                        (GetUiTopLevel() as MainWindow)?.CheckAway();
                    }

                    if (ReadFlag(root, "touch"))
                    {
                        IdleClock.Touch();
                    }

                    if (ReadFlag(root, "sitNearest"))
                    {
                        await _viewModel.SitOnNearestSeatAsync();
                    }

                    if (ReadString(root, "groupTagHere", string.Empty) is { Length: > 0 } tagGroup && Guid.TryParse(tagGroup, out var tagGroupId))
                    {
                        _viewModel.SetGroupTagHere(tagGroupId, _viewModel.Groups.FirstOrDefault(group => group.GroupId == tagGroupId)?.Name ?? string.Empty, ReadFlag(root, "wholeRegion"));
                    }

                    if (ReadFlag(root, "sitAgain"))
                    {
                        await _viewModel.SitAgainAsync();
                    }

                    if (ReadFlag(root, "touchAgain"))
                    {
                        await _viewModel.TouchAgainAsync();
                    }

                    var friendsPath = ReadString(root, "friendList", string.Empty);
                    var savedFriends = friendsPath.Length > 0 && GetUiTopLevel() is MainWindow shell ? await shell.SaveFriendListAsync(friendsPath) : null;
                    var chatPath = ReadString(root, "chat", string.Empty);
                    var savedChat = chatPath.Length > 0 && GetUiTopLevel() is MainWindow chatWindow && _viewModel.SelectedConversation is { } chat ? await chatWindow.SaveChatAsync(chat, chatPath) : null;
                    _viewModel.HoldsStill = ReadOptionalFlag(root, "holdStill") ?? _viewModel.HoldsStill;
                    var list = listPath.Length > 0 && GetUiTopLevel() is MainWindow main ? await main.SaveInventoryListAsync(listPath) : null;
                    return new
                    {
                        location = _viewModel.DescribeMyLocation(),
                        _viewModel.IsSeated,
                        _viewModel.HoldsStill,
                        savedFriends,
                        savedChat,
                        _viewModel.IsOnBattery,
                        _viewModel.IsInBackground,
                        _viewModel.IsAway,
                        idle = Math.Round(IdleClock.Idle.TotalSeconds),
                        awayAfter = _viewModel.AwayTimeout.TotalSeconds,
                        viewAngle = _viewportAccessor()?.FieldOfViewDegrees,
                        frameRateCap = _viewportAccessor()?.MaximumFrameRate,
                        listItems = list?.Items,
                        listUnread = list?.UnreadFolders,
                    };
                });
                return JsonResponse(200, new { ok = true, action = "quickActions", state = quick });
            }

            if (string.Equals(action, "mapMenu", StringComparison.Ordinal) == true)
            {
                // The menu of a point of the open world map {regionX, regionY} in regions, 1000.5 being the middle of column 1000, and the
                // words the pointer shows there. {pick: entry} picks from it.
                var mapMenu = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var windows = (global::Avalonia.Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows;
                    if (windows?.OfType<Views.MapWindow>().FirstOrDefault() is not { } map
                        || TryReadNumber(root, "regionX", out var mapX) == false || TryReadNumber(root, "regionY", out var mapY) == false)
                    {
                        return null;
                    }

                    var hover = map.WorldMap.HoverTextRequested?.Invoke(mapX, mapY, null);
                    var entries = map.BuildPointMenu(mapX, mapY).Items.OfType<global::Avalonia.Controls.MenuItem>().ToArray();
                    var names = entries.Select(static entry => (((entry.Header as global::Avalonia.Controls.TextBlock)?.Text) ?? string.Empty) + (entry.IsEnabled ? string.Empty : " (disabled)")).ToArray();
                    if (ReadString(root, "pick", string.Empty) is { Length: > 0 } wanted && Array.IndexOf(names, wanted) is >= 0 and var index)
                    {
                        Views.InventoryWindow.InvokeMenuItem(entries[index]);
                    }

                    return new { hover, entries = names };
                });
                return JsonResponse(200, new { ok = mapMenu is not null, action = "mapMenu", mapMenu });
            }

            if (string.Equals(action, "automatic", StringComparison.Ordinal) == true)
            {
                // Acts out what the viewer waits for: {clock: "22:05"} for Do Not Disturb by the clock, {scripts: n} for the scripts of the
                // region, {awayMinutes: n} for signing out. The preferences decide what happens then. {blockAgent: id, name, blockHours: n}
                // blocks someone for a while and {blocksAfterHours: n} ends the blocks that are over n hours from now. {themeClock: "22:05"}
                // lets the theme follow that time, "now" the clock again.
                var automatic = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (ReadString(root, "clock", string.Empty) is { Length: > 0 } clock)
                    {
                        _viewModel.FollowQuietHours(TimeOnly.Parse(clock, CultureInfo.InvariantCulture));
                    }

                    if (TryReadNumber(root, "scripts", out var scripts) && _viewModel.Client?.Diagnostics.LastSimStats is { } lastStats)
                    {
                        _viewModel.NoteScriptCount(lastStats with { Stats = new Dictionary<uint, float> { [ScriptCountWatch.StatId] = (float)scripts } });
                    }

                    if (TryReadNumber(root, "awayMinutes", out var awayMinutes))
                    {
                        (GetUiTopLevel() as MainWindow)?.PretendAwayFor(TimeSpan.FromMinutes(awayMinutes));
                    }

                    if (ReadString(root, "themeClock", string.Empty) is { Length: > 0 } themeClock && GetUiTopLevel() is MainWindow themed)
                    {
                        var pretended = themeClock == "now" ? (TimeOnly?)null : TimeOnly.Parse(themeClock, CultureInfo.InvariantCulture);
                        ViewerThemeManager.Clock = () => pretended ?? TimeOnly.FromDateTime(TrueTime.Now.LocalDateTime);
                        App.FollowThemeClock(_viewModel.Settings, themed);
                    }

                    if (TryReadNumber(root, "blockHours", out var blockHours))
                    {
                        await _viewModel.BlockResidentForAsync(Guid.Parse(ReadString(root, "blockAgent")), ReadString(root, "name", "Someone"), TimeSpan.FromHours(blockHours));
                    }

                    if (TryReadNumber(root, "blocksAfterHours", out var hoursLater))
                    {
                        await _viewModel.EndTimedBlocksAsync(TrueTime.Now.AddHours(hoursLater));
                    }

                    await Task.Delay(500);
                    return new
                    {
                        _viewModel.IsDoNotDisturb,
                        holdsDoNotDisturb = _viewModel.QuietHours.IsHolding,
                        timers = _viewModel.Timers,
                        groupTagPlaces = _viewModel.GroupTagPlaces,
                        groupTagHere = _viewModel.GroupTagPlaceHere is { } tagPlace ? $"{tagPlace.Parcel}, {tagPlace.Region}" : null,
                        activeGroup = _viewModel.Groups.FirstOrDefault(static group => group.IsActive)?.Name,
                        placeSettings = _viewModel.PlaceSettings.Select(static place => place.ToString()),
                        placeValues = PlaceSettings.Describe(Enum.GetValues<PlaceSetting>().Select(setting => KeyValuePair.Create(setting, _viewModel.GetPlaceSetting(setting)))),
                        lent = _viewModel.PlaceLoans.Select(static loan => $"{loan.Key} {loan.Value.Before:0} > {loan.Value.Lent:0}"),
                        _viewModel.IsAway,
                        _viewModel.IsConnected,
                        signOutAfterMinutes = _viewModel.SignOutAfterAway.TotalMinutes,
                        keepsAwake = (GetUiTopLevel() as MainWindow)?.KeepsComputerAwake,
                        notes = _viewModel.NoteCount,
                    };
                });
                return JsonResponse(200, new { ok = true, action = "automatic", state = automatic });
            }

            if (string.Equals(action, "picture", StringComparison.Ordinal) == true)
            {
                // The picture viewer that is open: what it shows. {savePath: file} writes the picture where a person would be asked for a
                // file, if the viewer offers that.
                var picture = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var windows = (global::Avalonia.Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows;
                    var viewer = windows?.OfType<Views.ImageViewerWindow>().LastOrDefault();
                    var maySave = viewer?.SaveButton.IsVisible == true;
                    if (maySave && ReadString(root, "savePath", string.Empty) is { Length: > 0 } savePath)
                    {
                        using var file = File.Create(savePath);
                        viewer!.SavePicture(file);
                    }

                    return new
                    {
                        open = viewer is not null,
                        maySave,
                        zoom = viewer?.ShownZoom,
                        size = viewer is null ? null : new[] { viewer.ShownSize.Width, viewer.ShownSize.Height },
                        offset = viewer is null ? null : new[] { viewer.PictureScroll.Offset.X, viewer.PictureScroll.Offset.Y },
                    };
                });
                return JsonResponse(200, new { ok = picture.open, action = "picture", picture });
            }

            if (string.Equals(action, "chatWindow", StringComparison.Ordinal) == true)
            {
                // Opens the chat with a resident or group {id} (none: Nearby) in its own window. "window" {type: ChatWindow} does the rest.
                // `look` tells how see-through it is; {active:false} gives the main window the focus first.
                var windowChatId = root.TryGetProperty("id", out _) ? Guid.Parse(ReadString(root, "id")) : Guid.Empty;
                var opened = await Dispatcher.UIThread.InvokeAsync(() =>
                    _viewModel.Conversations.FirstOrDefault(conversation => conversation.TargetId == windowChatId) is { } chat
                        ? (GetUiTopLevel() as MainWindow)?.OpenChatWindow(chat)
                        : null);
                if (opened is not null && ReadOptionalFlag(root, "active") == false)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.Activate());
                    await Task.Delay(300);
                }

                var look = opened is null ? null : await Dispatcher.UIThread.InvokeAsync(opened.DescribeLook);
                return JsonResponse(200, new { ok = opened is not null, action = "chatWindow", look });
            }

            if (string.Equals(action, "animationFile", StringComparison.Ordinal) == true)
            {
                // Opens an animation file {path} like File > Upload an animation; go on with `window` and AnimationFileWindow.
                var animationPath = ReadString(root, "path");
                var refused = await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.ShowAnimationFileAsync(animationPath) ?? Task.FromResult<string?>("No window."));
                return JsonResponse(200, new { ok = refused is null, action = "animationFile", refused });
            }

            if (string.Equals(action, "film", StringComparison.Ordinal) == true)
            {
                // Filming the world view: {start?, stop?: waits for the file}. Without either it reports how the film goes.
                var filmed = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var main = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    var problem = ReadOptionalFlag(root, "start") == true ? main.StartFilm() : null;
                    return ReadOptionalFlag(root, "stop") == true ? await main.StopFilmAsync() : main.DescribeFilm(problem);
                });
                return JsonResponse(200, new { ok = true, action = "film", result = filmed });
            }

            if (string.Equals(action, "tryModel", StringComparison.Ordinal) == true)
            {
                // A model file on an object: {id, name?, path?} opens the window and shows the file; go on with `window` and LocalModelWindow.
                if (Guid.TryParse(ReadString(root, "id"), out var modelObject) == false)
                {
                    throw new HttpRequestException(400, "tryModel needs an object id.");
                }

                var modelPath = ReadString(root, "path", string.Empty);
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var modelWindow = (GetUiTopLevel() as MainWindow)?.ShowLocalModels(modelObject, ReadString(root, "name", "Object"));
                    if (modelWindow is not null && modelPath.Length > 0)
                    {
                        await modelWindow.OpenAsync(modelPath).ConfigureAwait(true);
                    }
                });
                return JsonResponse(200, new { ok = true, action = "tryModel", uses = await Dispatcher.UIThread.InvokeAsync(() => _viewModel.LocalModels.Select(static use => use.ToString()).ToArray()) });
            }

            if (string.Equals(action, "materialFile", StringComparison.Ordinal) == true)
            {
                // Opens a glTF file {path} like File > Upload materials; go on with `window` and MaterialFileWindow.
                var materialPath = ReadString(root, "path");
                var refused = await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.ShowMaterialFileAsync(materialPath) ?? Task.FromResult<string?>("No window."));
                return JsonResponse(200, new { ok = refused is null, action = "materialFile", refused });
            }

            if (string.Equals(action, "inventoryWindows", StringComparison.Ordinal) == true)
            {
                // The open inventory windows: {another?: true} opens one more; {drop: item id, to: folder id, from?: 0, on?: 1}
                // drags a row of window `from` onto a folder in window `on`; {watch?: folder id} lists that folder in each.
                var windowsReply = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var main = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    if (ReadFlag(root, "another"))
                    {
                        main.OpenAnotherInventoryWindow();
                        await Task.Delay(1500);
                    }

                    var windows = main.InventoryWindows;
                    if (Guid.TryParse(ReadString(root, "drop", string.Empty), out var dragged) && Guid.TryParse(ReadString(root, "to", string.Empty), out var toFolder))
                    {
                        var from = windows[TryReadNumber(root, "from", out var fromIndex) ? (int)fromIndex : 0].ViewModel!;
                        var on = windows[TryReadNumber(root, "on", out var onIndex) ? (int)onIndex : 1];
                        await from.RevealForDiagnosticsAsync(dragged, isFolder: ReadFlag(root, "folder"));
                        from.SelectForDiagnostics([dragged]);
                        var target = from.FindFolderById(toFolder) ?? throw new HttpRequestException(400, "No such folder.");
                        await on.DropFromAsync(from, from.SelectionTargets(), target);
                        await Task.Delay(2500);
                    }

                    if (Guid.TryParse(ReadString(root, "watch", string.Empty), out var watched) == false)
                    {
                        watched = Guid.Empty;
                    }

                    return windows.Select(window => new
                    {
                        title = window.Title,
                        position = window.Position.ToString(),
                        status = window.ViewModel?.Status,
                        error = window.ViewModel?.ErrorMessage,
                        selected = window.ViewModel?.SelectedNode?.Name,
                        filter = window.ViewModel?.FilterText,
                        watched = window.ViewModel?.FindFolderById(watched) is { } row
                            ? new { row.Name, row.IsLoaded, folders = row.Subfolders.Select(static node => node.Name).ToArray(), items = row.ItemNodes.Select(static node => node.Name).ToArray() }
                            : null,
                    }).ToArray();
                });
                return JsonResponse(200, new { ok = true, action = "inventoryWindows", windows = windowsReply });
            }

            if (string.Equals(action, "clock", StringComparison.Ordinal) == true)
            {
                // {shift: seconds}: the clock of this computer seems to be off by that much; {set: true}: Windows says that somebody set it
                if (TryReadNumber(root, "shift", out var clockShift))
                {
                    TrueTime.PretendedShift = TimeSpan.FromSeconds(clockShift);
                }

                if (ReadFlag(root, "set") && GetUiTopLevel() is MainWindow clockMain)
                {
                    await Dispatcher.UIThread.InvokeAsync(clockMain.OnClockSet);
                }

                return JsonResponse(200, new { ok = true, action = "clock", viewer = TrueTime.UtcNow, computer = TrueTime.ComputerUtcNow, gridTime = _viewModel.GridTime });
            }

            if (string.Equals(action, "capsLock", StringComparison.Ordinal) == true)
            {
                // {on}: pretends Caps Lock for the sign-in form; without `on` the real key counts again
                CapsLock.Pretended = root.TryGetProperty("on", out _) ? ReadFlag(root, "on") : null;
                var capsText = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var form = (GetUiTopLevel() as MainWindow)?.GetVisualDescendants().OfType<Views.LoginView>().FirstOrDefault();
                    form?.ShowCapsLock();
                    return form?.FindControl<TextBlock>("CapsLockText")?.IsVisible;
                });
                return JsonResponse(200, new { ok = true, action = "capsLock", on = CapsLock.IsOn, shown = capsText });
            }

            if (string.Equals(action, "muteFile", StringComparison.Ordinal) == true)
            {
                // In the open Mute list window, past the system's file dialog: {save: path} or {add: path}. Adding asks first,
                // in a ConfirmWindow; go on with `window`.
                var saveMutes = ReadString(root, "save", string.Empty);
                var addMutes = ReadString(root, "add", string.Empty);
                var told = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if ((GetUiTopLevel() as MainWindow)?.OwnedWindows.OfType<Views.MutesWindow>().FirstOrDefault()?.DataContext is not MutesViewModel mutes || _viewModel.Client is not { } muteClient)
                    {
                        return false;
                    }

                    if (saveMutes.Length > 0)
                    {
                        await mutes.SaveToAsync(muteClient, saveMutes);
                    }
                    else if (addMutes.Length > 0)
                    {
                        _ = mutes.AddFromFileAsync(addMutes);
                    }

                    return true;
                });
                return JsonResponse(told ? 200 : 409, new { ok = told, action = "muteFile" });
            }

            if (string.Equals(action, "uploadFile", StringComparison.Ordinal) == true)
            {
                // Chooses a file in the open "Upload asset" window, past the system's file dialog: {path}. Uploads nothing.
                var uploadPath = ReadString(root, "path");
                var chosen = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var upload = (GetUiTopLevel() as MainWindow)?.OwnedWindows.OfType<Views.UploadWindow>().FirstOrDefault()?.DataContext as UploadViewModel;
                    if (upload is not null)
                    {
                        upload.FilePath = uploadPath;
                    }

                    return upload is null ? null : new { upload.KindIndex, upload.Name, upload.FormatHelp, upload.EstimatedCost };
                });
                return JsonResponse(chosen is null ? 409 : 200, new { ok = chosen is not null, action = "uploadFile", chosen });
            }

            if (string.Equals(action, "dropFiles", StringComparison.Ordinal) == true)
            {
                // Drops files on the main window at a point, by the toolkit's own route: {paths: [...], x, y}
                var dropPaths = root.GetProperty("paths").EnumerateArray().Select(static entry => entry.GetString() ?? string.Empty).ToArray();
                var dropPoint = new Point(ReadNumber(root, "x"), ReadNumber(root, "y"));
                var dropEffects = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var window = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not open.");
                    var transfer = new DataTransfer();
                    foreach (var path in dropPaths)
                    {
                        global::Avalonia.Platform.Storage.IStorageItem? item = Directory.Exists(path)
                            ? await window.StorageProvider.TryGetFolderFromPathAsync(new Uri(path))
                            : await window.StorageProvider.TryGetFileFromPathAsync(new Uri(path));
                        transfer.Add(DataTransferItem.CreateFile(item ?? throw new FileNotFoundException(path)));
                    }

                    return DragProbe.Send(window, dropPoint, transfer, KeyModifiers.None, drop: true);
                });
                return JsonResponse(200, new { ok = true, action = "dropFiles", effects = dropEffects.ToString() });
            }

            if (string.Equals(action, "regionWatch", StringComparison.Ordinal) == true)
            {
                // Watched regions: {open?, add?, remove?, check?, actOut?: "offline"|"online" with name}. Acting out changes nothing on the grid.
                var problem = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (ReadFlag(root, "open"))
                    {
                        (GetUiTopLevel() as MainWindow)?.ShowRegionWatch();
                    }

                    if (ReadString(root, "remove", string.Empty) is { Length: > 0 } removed)
                    {
                        _viewModel.StopWatchingRegion(removed);
                    }

                    var result = ReadString(root, "add", string.Empty) is { Length: > 0 } added ? await _viewModel.WatchRegionAsync(added).ConfigureAwait(true) : null;
                    if (ReadFlag(root, "check"))
                    {
                        await _viewModel.CheckWatchedRegionsAsync().ConfigureAwait(true);
                    }

                    if (ReadString(root, "actOut", string.Empty) is { Length: > 0 } acted
                        && _viewModel.RegionWatch.Regions.FirstOrDefault(region => region.Name == ReadString(root, "name", string.Empty)) is { Region: { } known } watched)
                    {
                        _viewModel.ReportWatchedRegion(watched.Name, known with { Access = acted == "offline" ? RegionWatch.AccessDown : (byte)13 });
                    }

                    return result;
                });
                var regions = await Dispatcher.UIThread.InvokeAsync(() =>
                    _viewModel.RegionWatch.Regions.Select(static region => new { region.Name, state = region.State.ToString(), region.Since, access = region.Region?.Access }).ToArray());
                return JsonResponse(200, new { ok = problem is null, action, problem, regions });
            }

            if (string.Equals(action, "playingAnimations", StringComparison.Ordinal) == true)
            {
                // What plays on the own avatar and who started it: {open?}.
                var playing = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ReadFlag(root, "open"))
                    {
                        (GetUiTopLevel() as MainWindow)?.ShowPlayingAnimations();
                    }

                    return _viewModel.ListPlayingAnimations();
                });
                return JsonResponse(200, new { ok = true, action, playing });
            }

            if (string.Equals(action, "gestureList", StringComparison.Ordinal) == true)
            {
                // The Gestures window: {open?} shows it, {play|toggle|trash: item id} do what its buttons do, {rename: id, name}, {create: name}.
                var outcome = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (ReadFlag(root, "open"))
                    {
                        (GetUiTopLevel() as MainWindow)?.ShowGestures();
                    }

                    if (Guid.TryParse(ReadString(root, "play", string.Empty), out var played))
                    {
                        return await _viewModel.PlayOrStopGestureAsync(played, "gesture").ConfigureAwait(true);
                    }

                    if (Guid.TryParse(ReadString(root, "toggle", string.Empty), out var toggled))
                    {
                        return await _viewModel.ToggleGesturesAsync([toggled]).ConfigureAwait(true);
                    }

                    if (Guid.TryParse(ReadString(root, "trash", string.Empty), out var trashed))
                    {
                        return await _viewModel.TrashGesturesAsync([trashed]).ConfigureAwait(true);
                    }

                    if (Guid.TryParse(ReadString(root, "rename", string.Empty), out var renamed))
                    {
                        await _viewModel.RenameGestureAsync(renamed, ReadString(root, "name", string.Empty)).ConfigureAwait(true);
                        return "Renamed.";
                    }

                    return ReadString(root, "create", string.Empty) is { Length: > 0 } created
                        ? (await _viewModel.CreateGestureAsync(created).ConfigureAwait(true))?.Id.ToString()
                        : null;
                });
                var gestures = await Dispatcher.UIThread.InvokeAsync(() => _viewModel.ListGestureItems()
                    .Select(item =>
                    {
                        var row = new GestureRow(item.Id);
                        _viewModel.UpdateGestureRow(row, item);
                        return new { row.ItemId, row.Name, row.Trigger, key = row.KeyText, active = row.IsActive, playing = row.IsPlaying };
                    })
                    .ToArray());
                return JsonResponse(200, new { ok = true, action, result = outcome, gestures });
            }

            if (string.Equals(action, "objectSearch", StringComparison.Ordinal) == true)
            {
                // The Find objects window: {text?, in?: ObjectSearchText, sort?: ObjectSearchSort, descending?, look?: id, save?: path, limit?}.
                // Its other fields are set with the window action.
                var search = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if ((GetUiTopLevel() as MainWindow)?.ShowObjectsWindow() is not { Search: { } model } window)
                    {
                        throw new HttpRequestException(409, "The window did not open.");
                    }

                    if (Enum.TryParse<ObjectSearchText>(ReadString(root, "in", string.Empty), ignoreCase: true, out var textIn))
                    {
                        model.SelectedTextIn = model.TextOptions.First(option => option.Value == textIn);
                    }

                    if (root.TryGetProperty("text", out _))
                    {
                        model.FilterText = ReadString(root, "text", string.Empty);
                    }

                    if (Enum.TryParse<ObjectSearchSort>(ReadString(root, "sort", string.Empty), ignoreCase: true, out var sort)
                        && (model.Sort != sort || model.IsDescending != ReadFlag(root, "descending")))
                    {
                        do
                        {
                            model.SortBy(sort);
                        }
                        while (model.IsDescending != ReadFlag(root, "descending"));
                    }

                    if (Guid.TryParse(ReadString(root, "look", string.Empty), out var looked)
                        && model.Matching.FirstOrDefault(found => found.Id == looked) is { Position: { } place })
                    {
                        _viewModel.ZoomToObject(looked, place);
                    }

                    await model.Refreshed.ConfigureAwait(true);
                    if (ReadString(root, "save", string.Empty) is { Length: > 0 } path)
                    {
                        window.SaveList(path);
                    }

                    var limit = TryReadNumber(root, "limit", out var number) ? (int)number : 20;
                    return new
                    {
                        model.Status,
                        refreshMs = model.RefreshMilliseconds.Last,
                        longestRefreshMs = model.RefreshMilliseconds.Longest,
                        summary = model.CountSummary,
                        matching = model.Matching.Count,
                        known = model.Matching.Count(static found => found.IsKnown),
                        rows = model.Objects.Take(limit).Select(static row => new
                        {
                            row.Found.Id,
                            row.Name,
                            row.Description,
                            row.Distance,
                            row.Price,
                            row.LandImpact,
                            row.Parts,
                            row.Person,
                            row.Found.IsWorn,
                            row.Found.IsPart,
                        }).ToArray(),
                    };
                });
                return JsonResponse(200, new { ok = true, action, search });
            }

            if (string.Equals(action, "moneyLog", StringComparison.Ordinal) == true)
            {
                // The L$ paid and received: {open?}.
                var payments = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ReadFlag(root, "open"))
                    {
                        (GetUiTopLevel() as MainWindow)?.ShowMoneyLog();
                    }

                    return _viewModel.FindPayments(null, null).Take(50).ToArray();
                });
                return JsonResponse(200, new { ok = true, action, payments });
            }

            if (string.Equals(action, "protectFolder", StringComparison.Ordinal) == true)
            {
                // Protects the folder selected in the inventory window: {protect?}. Returns what may still be done with the selection.
                var protection = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if ((GetUiTopLevel() as MainWindow)?.InventoryWindowInstance?.ViewModel is not { SelectedNode: { } node } inventory)
                    {
                        return new { ok = false, action, name = string.Empty, isProtected = false, kept = false, canTrash = false, canCut = false, canUngroup = false };
                    }

                    if (ReadOptionalFlag(root, "protect") is { } protect)
                    {
                        inventory.SetFolderProtected(node, protect);
                    }

                    return new
                    {
                        ok = true,
                        action,
                        name = node.Name,
                        isProtected = node.IsProtected,
                        kept = InventoryViewModel.IsKeptInPlace(node),
                        canTrash = inventory.TrashSelectedCommand.CanExecute(null),
                        canCut = inventory.CutClipboardCommand.CanExecute(null),
                        canUngroup = InventoryViewModel.CanUngroupFolder(node),
                    };
                });
                return JsonResponse(200, protection);
            }

            if (string.Equals(action, "landHoldings", StringComparison.Ordinal) == true)
            {
                // Opens My land; the land-holdings event reports what the grid answered.
                var landOpen = await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.ShowLandHoldings() is not null);
                return JsonResponse(200, new { ok = landOpen, action });
            }

            if (string.Equals(action, "nearbySounds", StringComparison.Ordinal) == true)
            {
                // What was heard: {open?, silence? sound id, hear? sound id, volume? sound id with percent, forget?}.
                var heard = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ReadFlag(root, "open"))
                    {
                        (GetUiTopLevel() as MainWindow)?.ShowNearbySounds();
                    }

                    if (ReadFlag(root, "forget"))
                    {
                        _viewModel.ForgetHeardSounds();
                    }

                    if (Guid.TryParse(ReadString(root, "silence", string.Empty), out var silence))
                    {
                        _viewModel.SilenceSound(silence, "diagnostics", silence: true);
                    }

                    if (Guid.TryParse(ReadString(root, "hear", string.Empty), out var hear))
                    {
                        _viewModel.SilenceSound(hear, string.Empty, silence: false);
                    }

                    if (Guid.TryParse(ReadString(root, "volume", string.Empty), out var turned) && TryReadNumber(root, "percent", out var percent))
                    {
                        _viewModel.SetSoundPercent(turned, "diagnostics", (int)percent);
                    }

                    return _viewModel.HeardSounds.Select(entry =>
                    {
                        var row = new NearbySoundRow(entry);
                        _viewModel.DescribeHeardSound(row);
                        return new { entry.SourceId, entry.SoundId, entry.OwnerId, entry.Loops, entry.Times, row.Name, row.Detail, row.IsPlaying, row.IsSilenced, percent = _viewModel.SoundPercent(entry.SoundId) };
                    }).ToArray();
                });
                return JsonResponse(200, new { ok = true, action, heard });
            }

            if (string.Equals(action, "transcriptWheel", StringComparison.Ordinal) == true)
            {
                // The mouse wheel over the transcript: {delta, ctrl}. Ctrl changes the chat text size.
                var delta = TryReadNumber(root, "delta", out var wheelDelta) ? wheelDelta : 0;
                var sizes = await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.WheelOverTranscript(delta, ReadFlag(root, "ctrl")));
                return JsonResponse(200, new { ok = sizes is not null, action, sizes });
            }

            if (string.Equals(action, "messageMenu", StringComparison.Ordinal) == true)
            {
                // The right-click menu of the last message with a text in the open chat: {text, choose?: entry}; or {text, click: a word of the line}.
                if (ReadString(root, "click", string.Empty) is { Length: > 0 } word)
                {
                    var isUsed = await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.ClickWordInChat(ReadString(root, "text", string.Empty), word) == true);
                    return JsonResponse(200, new { ok = isUsed, action, click = word });
                }

                var entries = await Dispatcher.UIThread.InvokeAsync(() =>
                    (GetUiTopLevel() as MainWindow)?.UseMessageMenu(ReadString(root, "text", string.Empty), ReadString(root, "choose", string.Empty)));
                return JsonResponse(200, new { ok = entries is { Count: > 0 }, action, entries });
            }

            if (string.Equals(action, "scriptLayout", StringComparison.Ordinal) == true)
            {
                // Compares the coloured layout of the open script, made with the kept lines, with one made anew.
                var layoutDifferences = await Dispatcher.UIThread.InvokeAsync(() =>
                    ((GetUiTopLevel() as Window)?.OwnedWindows.OfType<LibFopSLop.Avalonia.Views.EditorWindow>().LastOrDefault()?.SyntaxPresenter
                        ?? throw new HttpRequestException(400, "No script is open.")).CompareWithFreshLayout());
                return JsonResponse(200, new { ok = true, action, differences = layoutDifferences });
            }

            if (string.Equals(action, "personMenu", StringComparison.Ordinal) == true)
            {
                // The menu of a person: {id, name?, invoke?: label of the entry to choose, "Submenu/Entry" in a submenu}.
                if (Guid.TryParse(ReadString(root, "id", string.Empty), out var menuPerson) == false)
                {
                    throw new HttpRequestException(400, "personMenu needs the id of a resident.");
                }

                var menuInvoke = ReadString(root, "invoke", string.Empty);
                var menuName = ReadString(root, "name", string.Empty);
                var menuEntries = await Dispatcher.UIThread.InvokeAsync(() => GetUiTopLevel() is MainWindow main
                    ? LibFopSLop.Avalonia.Views.ResidentMenu.Describe(
                        LibFopSLop.Avalonia.Views.ResidentMenu.Build(_viewModel, main, menuPerson, menuName.Length > 0 ? menuName : _viewModel.DisplayNameFor(menuPerson, "Resident")),
                        menuInvoke)
                    : []);
                return JsonResponse(200, new
                {
                    ok = menuEntries.Count > 0 && (menuInvoke.Length == 0 || menuEntries.Any(entry => entry.IsEnabled && entry.Label == menuInvoke)),
                    action,
                    entries = menuEntries.Select(static entry => new { entry.Label, entry.IsEnabled }).ToArray(),
                });
            }

            if (string.Equals(action, "personCard", StringComparison.Ordinal) == true)
            {
                // The card of a resident on a row of the main window: {id, open? = true}. Ask twice: the profile comes later.
                var cardOf = Guid.TryParse(ReadString(root, "id", string.Empty), out var cardId) ? cardId : Guid.Empty;
                var openCard = root.TryGetProperty("open", out _) == false || ReadFlag(root, "open");
                var cardText = await Dispatcher.UIThread.InvokeAsync(() => GetUiTopLevel() is { } top ? LibFopSLop.Avalonia.Views.PersonCardTip.OpenOnRow(top, cardOf, openCard) : null);
                return JsonResponse(200, new { ok = cardText is not null, action, text = cardText });
            }

            if (string.Equals(action, "transcript", StringComparison.Ordinal) == true)
            {
                // Where the open chat of the main window is scrolled to: {to?: offset, -1 for the end;
                // point?: text to press at, clicks? = 1, dragTo?: text;
                // sender?: rests the pointer on the name of the last line with a text, empty leaves it}.
                double? scrollTo = TryReadNumber(root, "to", out var transcriptOffset) ? transcriptOffset : null;
                var scrolled = await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.Transcript.ScrollState(scrollTo));
                bool? pointed = root.TryGetProperty("point", out _)
                    ? await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.Transcript.Point(
                        ReadString(root, "point", string.Empty), TryReadNumber(root, "clicks", out var clicks) ? (int)clicks : 1, ReadString(root, "dragTo", string.Empty)))
                    : null;
                bool? onSender = root.TryGetProperty("sender", out _)
                    ? await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.Transcript.HoverSender(ReadString(root, "sender", string.Empty)))
                    : null;
                var cardOpen = await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.Transcript.IsCardOpen);
                return JsonResponse(200, new { ok = scrolled is not null, action, scrolled, pointed, onSender, cardOpen });
            }

            if (string.Equals(action, "animationOverrider", StringComparison.Ordinal) == true)
            {
                var overrider = await Dispatcher.UIThread.InvokeAsync(() => RunAnimationOverriderAsync(root, token));
                DiagnosticsHub.Record("animation-overrider", "Animation overrider state.", overrider);
                return JsonResponse(200, new { ok = true, action, overrider });
            }

            if (string.Equals(action, "savedChats", StringComparison.Ordinal) == true)
            {
                // What is saved of chats: {target? (person or group; empty is nearby), save? (bool), open? (the window), days? (keep them so long)}
                var chats = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var target = Guid.TryParse(ReadString(root, "target", string.Empty), out var id) ? id : Guid.Empty;
                    var chat = _viewModel.Conversations.FirstOrDefault(conversation => target == Guid.Empty ? conversation.IsNearby : conversation.TargetId == target);
                    if (chat is not null && root.TryGetProperty("save", out var save))
                    {
                        _viewModel.SetChatSaved(chat, save.ValueKind == JsonValueKind.True);
                    }

                    if (root.TryGetProperty("days", out var days) && days.TryGetInt32(out var keep))
                    {
                        _viewModel.Settings.KeepChatsDays = Math.Max(0, keep);
                        _viewModel.Settings.Save();
                    }

                    if (ReadFlag(root, "open"))
                    {
                        (GetUiTopLevel() as MainWindow)?.ShowSavedChats();
                    }

                    return new
                    {
                        chat = chat?.Title,
                        saved = chat is not null && _viewModel.IsChatSaved(chat),
                        _viewModel.Settings.KeepChatsDays,
                        notSaved = _viewModel.Settings.UnsavedChats.Count,
                        conversations = _viewModel.ConversationLog.Count,
                    };
                });
                return JsonResponse(200, new { ok = true, action, chats });
            }

            if (action is "quickSwitch" or "chatLogSearch")
            {
                // Opens the quick switcher or the saved-chat search; the window action reads and drives it.
                // quickSwitch {go: "text"} types the text and opens the first match, as Enter does.
                var go = ReadString(root, "go", string.Empty);
                var opened = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (GetUiTopLevel() is not MainWindow main)
                    {
                        return false;
                    }

                    if (action == "chatLogSearch")
                    {
                        return main.ShowChatLogSearch() is not null;
                    }

                    var switcher = main.ShowQuickSwitch();
                    if (go.Length > 0 && switcher?.DataContext is ViewModels.QuickSwitchViewModel switchModel)
                    {
                        switchModel.Query = go;
                        switcher.OpenSelected();
                    }

                    return switcher is not null;
                });
                DiagnosticsHub.Record("window", "Window opened by diagnostics.", new { action, opened });
                return JsonResponse(200, new { ok = opened, action });
            }

            if (string.Equals(action, "localMap", StringComparison.Ordinal) == true)
            {
                // The Nearby map: {cameraAtTop?, objects?, parcels?, physical?, scripted?, ranges?} set its choices, {person?} takes the menu of that avatar's
                // dot. Reports the layers, the view cone, the rotation and the menu.
                var mapResult = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var main = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    _viewModel.LocalMapCameraAtTop = ReadOptionalFlag(root, "cameraAtTop") ?? _viewModel.LocalMapCameraAtTop;
                    _viewModel.LocalMapShowsObjects = ReadOptionalFlag(root, "objects") ?? _viewModel.LocalMapShowsObjects;
                    _viewModel.LocalMapMarksPhysical = ReadOptionalFlag(root, "physical") ?? _viewModel.LocalMapMarksPhysical;
                    _viewModel.LocalMapMarksScripted = ReadOptionalFlag(root, "scripted") ?? _viewModel.LocalMapMarksScripted;
                    _viewModel.LocalMapShowsParcels = ReadOptionalFlag(root, "parcels") ?? _viewModel.LocalMapShowsParcels;
                    _viewModel.LocalMapShowsRanges = ReadOptionalFlag(root, "ranges") ?? _viewModel.LocalMapShowsRanges;
                    var started = System.Diagnostics.Stopwatch.GetTimestamp();
                    await _viewModel.RefreshLocalMapLayersAsync();
                    var refreshMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    var person = ReadString(root, "person", string.Empty);
                    return new { refreshMs, map = main.DescribeLocalMap(person.Length == 0 ? null : person) };
                });
                return JsonResponse(200, new { ok = true, action = "localMap", result = mapResult });
            }

            if (string.Equals(action, "window", StringComparison.Ordinal) == true)
            {
                return JsonResponse(200, await Dispatcher.UIThread.InvokeAsync(() => DriveWindowAsync(root)));
            }

            if (string.Equals(action, "contextMenu", StringComparison.Ordinal) == true)
            {
                // Resolve the object menu without opening the UI: {id}. Verifies entry order, labels
                // and predicates for agents (the `context-menu` event only covers real right-clicks).
                // selection:true feeds the viewport's current multi-selection into the menu so the
                // combined/separate take variants are testable.
                // avatar:<uuid> builds the avatar menus instead (self or other), and with attachment:<uuid> the
                // attachment menus (menu_attachment_self.xml / menu_attachment_other.xml).
                Guid.TryParse(ReadString(root, "avatar", string.Empty), out var contextAvatarId);
                Guid.TryParse(ReadString(root, "attachment", string.Empty), out var contextAttachmentId);
                Guid contextMenuId = contextAvatarId;
                if (contextAvatarId == Guid.Empty && Guid.TryParse(ReadString(root, "id", string.Empty), out contextMenuId) == false)
                {
                    throw new HttpRequestException(400, "contextMenu needs an object id GUID (or avatar).");
                }

                var useContextSelection = root.TryGetProperty("selection", out var selectionProperty)
                    && selectionProperty.ValueKind == JsonValueKind.True;
                var contextItems = await Dispatcher.UIThread.InvokeAsync(
                    () => contextAvatarId != Guid.Empty
                        ? _viewModel.BuildAvatarContextMenu(contextAvatarId, contextAttachmentId)
                        : _viewModel.BuildObjectContextMenu(
                            contextMenuId,
                            useContextSelection ? _viewportAccessor()?.SelectedRootIds : null));
                if (contextItems.Count == 0)
                {
                    throw new HttpRequestException(404, "No observed object or avatar matched that id.");
                }

                // invoke:"Label" runs that leaf, searched depth-first, through the click handler (object menus run without a
                // clicked surface, so Touch and Build are not meaningful there).
                var contextInvoke = ReadString(root, "invoke", string.Empty);
                string? contextInvoked = null;
                if (contextInvoke.Length > 0)
                {
                    static WorldContextMenuItem? FindLeaf(IReadOnlyList<WorldContextMenuItem> items, string label)
                    {
                        foreach (var item in items)
                        {
                            if (item.Children is { Count: > 0 } children)
                            {
                                if (FindLeaf(children, label) is { } nested)
                                {
                                    return nested;
                                }
                            }
                            else if (string.Equals(item.Label, label, StringComparison.Ordinal))
                            {
                                return item;
                            }
                        }

                        return null;
                    }

                    var leaf = FindLeaf(contextItems, contextInvoke)
                        ?? throw new HttpRequestException(404, $"No menu entry is labelled '{contextInvoke}'.");
                    if (leaf.IsEnabled == false)
                    {
                        throw new HttpRequestException(409, $"'{contextInvoke}' is disabled.");
                    }

                    // autoConfirm answers the next yes/no prompt with yes; choice:0|1|-1 answers the next three-button
                    // prompt (Freeze/Unfreeze, Eject/Eject and Ban). Both are one-shot because the actions run in the
                    // background after this returns.
                    var autoConfirm = ReadFlag(root, "autoConfirm");
                    var contextChoice = root.TryGetProperty("choice", out var choiceProperty) && choiceProperty.TryGetInt32(out var choiceValue)
                        ? choiceValue
                        : (int?)null;
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (autoConfirm)
                        {
                            var savedConfirm = _viewModel.ConfirmAsync;
                            _viewModel.ConfirmAsync = (_, _) =>
                            {
                                _viewModel.ConfirmAsync = savedConfirm;
                                return Task.FromResult(true);
                            };
                        }

                        if (contextChoice is { } answer)
                        {
                            var savedChoose = _viewModel.ChooseAsync;
                            _viewModel.ChooseAsync = (_, _, _, _) =>
                            {
                                _viewModel.ChooseAsync = savedChoose;
                                return Task.FromResult(answer);
                            };
                        }

                        var invokeMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                        if (contextAvatarId != Guid.Empty)
                        {
                            invokeMain.InvokeAvatarMenuEntryForDiagnostics(contextAvatarId, contextAttachmentId, leaf);
                        }
                        else
                        {
                            // point/camera "<x, y, z>" act as the clicked surface and the eye; onLand:true as the ground there
                            invokeMain.InvokeObjectMenuEntryForDiagnostics(
                                contextMenuId,
                                leaf,
                                World.ObjectTransformFields.TryParseVector(ReadString(root, "point", string.Empty), out var clickedPoint) ? clickedPoint : null,
                                World.ObjectTransformFields.TryParseVector(ReadString(root, "camera", string.Empty), out var clickedFrom) ? clickedFrom : null,
                                ReadFlag(root, "onLand"),
                                useContextSelection ? _viewportAccessor()?.SelectedRootIds : null);
                        }
                    });
                    contextInvoked = leaf.Action.ToString();
                }

                // Nested entries (Put on > Attach > Head) are flattened depth-first, so an agent can
                // assert on the leaves and their attachment points.
                static object[] Flatten(IReadOnlyList<WorldContextMenuItem> items)
                {
                    var flat = new List<object>(items.Count);
                    foreach (var item in items)
                    {
                        if (item.Action == WorldContextMenuAction.Separator)
                        {
                            continue;
                        }

                        flat.Add(new
                        {
                            action = item.Action.ToString(),
                            item.Label,
                            item.IsEnabled,
                            item.IsChecked,
                            attachPoint = item.AttachPoint?.ToString(),
                            primitive = item.Primitive?.ToString(),
                            targetId = item.TargetId == Guid.Empty ? (Guid?)null : item.TargetId,
                            item.Tag,
                        });
                        if (item.Children is { Count: > 0 } children)
                        {
                            flat.AddRange(Flatten(children));
                        }
                    }

                    return [.. flat];
                }

                return JsonResponse(200, new
                {
                    ok = true,
                    action = "contextMenu",
                    id = contextMenuId,
                    invoked = contextInvoked,
                    items = Flatten(contextItems),
                });
            }

            if (string.Equals(action, "framePriority", StringComparison.Ordinal) == true)
            {
                // Perf A/B: the one-or-two-processor thread priorities (Services/FrameThreadPolicy.cs). `low` true
                // runs the UI and composition threads below normal and background work at the lowest priority.
                if (root.TryGetProperty("low", out _) == true)
                {
                    FrameThreadPolicy.SetFewProcessors(ReadFlag(root, "low"));
                }

                return JsonResponse(200, new
                {
                    ok = true,
                    action = "framePriority",
                    low = FrameThreadPolicy.FewProcessors,
                    processors = Environment.ProcessorCount,
                    uiThread = UiThreadPriority.Current.ToString(),
                    renderThread = FrameThreadPolicy.AppliedRenderThreadPriority?.ToString(),
                    composition = FrameThreadPolicy.Composition,
                    windowPresent = OperatingSystem.IsWindows()
                        ? new
                        {
                            state = RetainedSwapChain.State,
                            direct = RetainedSwapChain.Direct,
                            frames = RetainedSwapChain.Frames,
                            wholeFrames = RetainedSwapChain.WholeFrames,
                            pictures = _viewportAccessor()?.PictureRoute,
                        }
                        : null,
                });
            }

            return null;
        }

        /// <summary>The actions answered with the state of the world view. On the interface thread; false for an unknown one.</summary>
        internal override async Task<bool> RunWindowActionAsync(string action, JsonElement root, WorldViewport? viewport)
        {
            switch (action)
            {
                case "worldRest":
                    // Loading for the 3D view stops 30 s after it went out of sight; enabled=false keeps it going, to compare.
                    // keepSeconds: how long the hidden view keeps its graphics memory (300).
                    if (GetUiTopLevel() is MainWindow restWindow)
                    {
                        if (TryReadNumber(root, "keepSeconds", out var keepSeconds))
                        {
                            restWindow.WorldViewKept = TimeSpan.FromSeconds(Math.Clamp(keepSeconds, 0, 86_400));
                        }

                        DiagnosticsHub.Record("world-view", "The 3D view in the window.", restWindow.WorldViewDiagnostics);
                    }

                    if (root.TryGetProperty("enabled", out var worldRestProperty) == true)
                    {
                        _viewModel.MayWorldRest = worldRestProperty.ValueKind == JsonValueKind.True;
                    }

                    DiagnosticsHub.Record("world-rest", "Loading for the 3D view.", _viewModel.WorldRestDiagnostics);
                    break;
                case "autoReplace":
                {
                    // AR1: `enabled` sets the preference; `open` shows the settings window; `add` {list, keyword,
                    // replacement} edits the open window's copy and `save` commits it; records lists and enabled.
                    if (root.TryGetProperty("enabled", out var autoReplaceEnabled))
                    {
                        _viewModel.AutoReplaceEnabled = autoReplaceEnabled.ValueKind == JsonValueKind.True;
                    }

                    if (ReadFlag(root, "open"))
                    {
                        _viewModel.ShowAutoReplaceCommand.Execute(null);
                    }

                    var autoReplaceWindow = (GetUiTopLevel() as MainWindow)?.OpenAutoReplaceWindow;
                    if (root.TryGetProperty("keyword", out _))
                    {
                        var working = autoReplaceWindow?.Working
                            ?? throw new InvalidOperationException("Open the auto-replace window first.");
                        var listName = root.TryGetProperty("list", out _) ? ReadString(root, "list") : "Diagnostics";
                        var list = working.Lists.FirstOrDefault(candidate => candidate.Name == listName);
                        if (list is null)
                        {
                            list = new AutoReplaceList(listName);
                            working.Lists.Insert(0, list);
                        }

                        if (root.TryGetProperty("replacement", out _))
                        {
                            list.Replacements[ReadString(root, "keyword")] = ReadString(root, "replacement");
                        }
                        else
                        {
                            list.Replacements.Remove(ReadString(root, "keyword"));
                        }
                    }

                    if (root.TryGetProperty("removeList", out _) && autoReplaceWindow is not null)
                    {
                        var removeName = ReadString(root, "removeList");
                        autoReplaceWindow.Working.Lists.RemoveAll(candidate => candidate.Name == removeName);
                    }

                    if (ReadFlag(root, "save") && autoReplaceWindow is not null)
                    {
                        autoReplaceWindow.Commit();
                        autoReplaceWindow.Close();
                    }

                    DiagnosticsHub.Record("auto-replace", "Auto-replace state.", new
                    {
                        enabled = _viewModel.AutoReplaceEnabled,
                        windowOpen = (GetUiTopLevel() as MainWindow)?.OpenAutoReplaceWindow is not null,
                        lists = _viewModel.AutoReplace.Lists.Select(list => new { list.Name, entries = list.Replacements.Count }).ToArray(),
                    });
                    break;
                }
                case "experiences":
                {
                    // XP1: `open` shows the window, `tab` selects a tab, `search` runs a name search (page `page`),
                    // `profile` opens an experience profile and `preference` (Allow/Block/Forget) applies to it;
                    // records the lists, search results, open profiles and the event log size.
                    var xpMain = GetUiTopLevel() as MainWindow;
                    if (ReadFlag(root, "open"))
                    {
                        _viewModel.ShowExperiencesCommand.Execute(null);
                    }

                    var xpWindow = xpMain?.OpenExperiencesWindow;
                    if (root.TryGetProperty("tab", out var xpTab) && xpTab.GetString() is { } xpTabName)
                    {
                        xpWindow?.SelectTab(xpTabName);
                    }

                    if (ReadFlag(root, "refresh") && xpWindow?.ViewModel is { } xpRefresh)
                    {
                        await xpRefresh.RefreshAsync();
                    }

                    if (root.TryGetProperty("search", out var xpSearch) && xpSearch.GetString() is { Length: > 0 } xpQuery && xpWindow?.ViewModel is { } xpModel)
                    {
                        xpModel.SearchText = xpQuery;
                        await xpModel.SearchAsync(root.TryGetProperty("page", out var xpPage) && xpPage.TryGetInt32(out var xpPageNumber) ? xpPageNumber : 0);
                    }

                    Guid xpProfileId = Guid.Empty;
                    if (root.TryGetProperty("profile", out var xpProfile) && Guid.TryParse(xpProfile.GetString(), out xpProfileId))
                    {
                        _viewModel.RequestExperienceProfile(xpProfileId);
                        if (xpMain?.OpenExperienceProfileWindows.TryGetValue(xpProfileId, out var xpProfileWindow) == true && xpProfileWindow.ViewModel is { } xpProfileModel)
                        {
                            await xpProfileModel.LoadAsync();
                            if (root.TryGetProperty("preference", out var xpPreference) && xpPreference.GetString() is { } xpPreferenceName)
                            {
                                var xpCommand = xpPreferenceName.ToLowerInvariant() switch
                                {
                                    "allow" => xpProfileModel.AllowCommand,
                                    "block" => xpProfileModel.BlockCommand,
                                    "forget" => xpProfileModel.ForgetCommand,
                                    _ => null,
                                };
                                if (xpCommand?.CanExecute(null) == true)
                                {
                                    xpCommand.Execute(null);
                                    for (var xpWait = 0; xpWait < 100 && xpCommand.IsRunning; xpWait++)
                                    {
                                        await Task.Delay(100);
                                    }
                                }
                            }
                        }
                    }

                    var xpLists = xpWindow?.ViewModel;
                    DiagnosticsHub.Record("experiences", "Experiences state.", new
                    {
                        open = xpWindow is not null,
                        status = xpLists?.Status,
                        canPurchase = xpLists?.CanPurchase,
                        allowed = xpLists?.Allowed.Select(item => new { item.Id, item.Name }).ToArray(),
                        blocked = xpLists?.Blocked.Select(item => new { item.Id, item.Name }).ToArray(),
                        admin = xpLists?.Admin.Count,
                        contributor = xpLists?.Contributor.Count,
                        owned = xpLists?.Owned.Count,
                        searchPage = xpLists?.SearchPage,
                        search = xpLists?.SearchResults.Select(item => new { item.Id, item.Name, item.Maturity }).ToArray(),
                        events = _viewModel.ExperienceEvents.Select(entry => entry.Summary).Take(20).ToArray(),
                        profiles = xpMain?.OpenExperienceProfileWindows.Values.Select(window => window.ViewModel).Where(model => model is not null).Select(model => new
                        {
                            model!.ExperienceId,
                            model.Name,
                            model.OwnerName,
                            model.GroupName,
                            model.Maturity,
                            model.Scope,
                            model.Flags,
                            model.Location,
                            model.Marketplace,
                            model.Preference,
                            model.Status,
                            logo = model.LogoId,
                        }).ToArray(),
                    });
                    break;
                }
                case "primMedia":
                {
                    // MP1: `read` {id} lists each face's home URL (null = no media); `set` {id, face (-1 = every face), url} gives faces media (LLMediaEntry defaults) and
                    // `remove` {id, face} clears it, both through the whole-array UPDATE with readback; `find` {id}
                    // scans a 16x10 grid of viewport points with the real click pick and returns the first point
                    // (viewport px for `press`) and face on the object; `click` {id, face} focuses directly;
                    // `clear:true` drops the focus. Records `prim-media-state` with the focused face and URL.
                    object? mediaResult = null;
                    if (root.TryGetProperty("set", out var mediaSet) && mediaSet.ValueKind == JsonValueKind.Object
                        && Guid.TryParse(ReadString(mediaSet, "id", string.Empty), out var mediaSetId))
                    {
                        var setFace = TryReadNumber(mediaSet, "face", out var setFaceValue) ? (int)setFaceValue : 0;
                        var outcome = await _viewModel.ApplyObjectMediaFaceAsync(mediaSetId, setFace, MainViewModel.NewMediaEntry(ReadString(mediaSet, "url", "https://secondlife.com/")));
                        mediaResult = new { set = outcome.Success, outcome.Error, version = outcome.Media?.Version, faces = outcome.Media?.Faces.Count(face => face.HasMedia) };
                    }

                    if (root.TryGetProperty("remove", out var mediaRemove) && mediaRemove.ValueKind == JsonValueKind.Object
                        && Guid.TryParse(ReadString(mediaRemove, "id", string.Empty), out var mediaRemoveId))
                    {
                        var removeFace = TryReadNumber(mediaRemove, "face", out var removeFaceValue) ? (int)removeFaceValue : 0;
                        var outcome = await _viewModel.ApplyObjectMediaFaceAsync(mediaRemoveId, removeFace, ObjectMediaEntry.None);
                        mediaResult = new { removed = outcome.Success, outcome.Error, faces = outcome.Media?.Faces.Count(face => face.HasMedia) };
                    }

                    if (root.TryGetProperty("read", out var mediaRead) && mediaRead.ValueKind == JsonValueKind.Object
                        && Guid.TryParse(ReadString(mediaRead, "id", string.Empty), out var mediaReadId))
                    {
                        var media = await _viewModel.LoadObjectMediaAsync(mediaReadId);
                        mediaResult = new
                        {
                            version = media?.Version,
                            faces = media?.Faces.Select(face => face.HasMedia ? face.HomeUrl : null).ToArray(),
                        };
                    }

                    if (root.TryGetProperty("find", out var mediaFind) && mediaFind.ValueKind == JsonValueKind.Object
                        && Guid.TryParse(ReadString(mediaFind, "id", string.Empty), out var mediaFindId)
                        && (GetUiTopLevel() as MainWindow)?.Viewport is { } mediaViewport)
                    {
                        var width = mediaViewport.Bounds.Width;
                        var height = mediaViewport.Bounds.Height;
                        object? found = null;
                        for (var row = 1; row < 10 && found is null; row++)
                        {
                            for (var column = 1; column < 16 && found is null; column++)
                            {
                                var x = width * column / 16.0;
                                var y = height * row / 10.0;
                                var pick = mediaViewport.DescribePickAt(x, y);
                                if (pick.Hit && pick.ObjectId == mediaFindId)
                                {
                                    found = new { x = Math.Round(x), y = Math.Round(y), face = pick.FaceIndex };
                                }
                            }
                        }

                        mediaResult = new { found };
                    }

                    if (root.TryGetProperty("click", out var mediaClick) && mediaClick.ValueKind == JsonValueKind.Object
                        && Guid.TryParse(ReadString(mediaClick, "id", string.Empty), out var mediaClickId))
                    {
                        var clickFace = TryReadNumber(mediaClick, "face", out var clickFaceValue) ? (int)clickFaceValue : 0;
                        mediaResult = new { consumed = _viewModel.HandleMediaFaceClick(mediaClickId, clickFace) };
                    }

                    if (ReadFlag(root, "clear"))
                    {
                        _viewModel.ClearMediaFocus();
                    }

                    if (TryReadNumber(root, "waitSeconds", out var mediaWait) && mediaWait > 0)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(Math.Min(mediaWait, 30)));
                    }

                    var focused = _viewModel.FocusedMedia;
                    DiagnosticsHub.Record("prim-media-state", "Media focus state.", new
                    {
                        result = mediaResult,
                        focused = focused is null ? null : new { focused.ObjectId, focused.Face, focused.Url, focused.Text, hasEntry = focused.Entry is not null },
                        mediaOnAPrimUI = _viewModel.MediaOnAPrimUI,
                    });
                    break;
                }
                case "tracker":
                {
                    // TB1: `local` {x, y, z} tracks a point in the agent's region, `map` {regionX, regionY} clicks the
                    // world map coordinates (region units), `friend` (name) tracks a friend sharing their map location,
                    // `stop:true` stops; `beacon:false/true` sets RenderTrackerBeacon. Waits a frame, then records
                    // `tracker-state` with the target, the beacon in render-frame coordinates, and the viewport's
                    // drawn distance and arrow (centre in pixels with y up, angle in degrees).
                    if (root.TryGetProperty("beacon", out var trackerBeacon) && trackerBeacon.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        _viewModel.RenderTrackerBeacon = trackerBeacon.GetBoolean();
                    }

                    if (root.TryGetProperty("local", out var trackerLocal) && trackerLocal.ValueKind == JsonValueKind.Object
                        && _viewModel.Client?.Avatar.Location is { } trackerAgent
                        && TryReadNumber(trackerLocal, "x", out var trackerX) && TryReadNumber(trackerLocal, "y", out var trackerY))
                    {
                        var trackerZ = TryReadNumber(trackerLocal, "z", out var parsedZ) ? parsedZ : trackerAgent.Position.Z;
                        var originX = trackerAgent.GlobalX - trackerAgent.Position.X;
                        var originY = trackerAgent.GlobalY - trackerAgent.Position.Y;
                        _viewModel.TrackLocation(originX + trackerX, originY + trackerY, trackerZ, ReadString(root, "name", "Tracker probe"));
                    }

                    // `ahead` (metres): a point that far along the camera's horizontal view direction, at the eye height.
                    if (TryReadNumber(root, "ahead", out var trackerAhead)
                        && (GetUiTopLevel() as MainWindow)?.Viewport?.Camera?.CapturePose() is { } trackerPose
                        && _viewModel.Client?.Avatar.Location is { } aheadAgent)
                    {
                        var look = trackerPose.Focus - trackerPose.Eye;
                        look.Z = 0;
                        look = look.LengthSquared() > 1e-6f ? System.Numerics.Vector3.Normalize(look) : System.Numerics.Vector3.UnitX;
                        var point = trackerPose.Eye + (look * (float)trackerAhead);
                        _viewModel.TrackLocation(
                            aheadAgent.GlobalX - aheadAgent.Position.X + point.X,
                            aheadAgent.GlobalY - aheadAgent.Position.Y + point.Y,
                            point.Z,
                            ReadString(root, "name", "Tracker probe"));
                    }

                    if (root.TryGetProperty("map", out var trackerMap) && trackerMap.ValueKind == JsonValueKind.Object
                        && TryReadNumber(trackerMap, "regionX", out var mapX) && TryReadNumber(trackerMap, "regionY", out var mapY))
                    {
                        var mapModel = new MapViewModel(_viewModel);
                        try
                        {
                            mapModel.SelectMapPoint(mapX, mapY);
                        }
                        finally
                        {
                            mapModel.Dispose();
                        }
                    }

                    var trackerFriend = ReadString(root, "friend", string.Empty);
                    if (trackerFriend.Length > 0
                        && _viewModel.Friends.FirstOrDefault(friend => friend.Name.Contains(trackerFriend, StringComparison.OrdinalIgnoreCase)) is { } trackedFriend)
                    {
                        await _viewModel.FindResidentOnMapAsync(trackedFriend.AgentId, trackedFriend.Name);
                    }

                    if (ReadFlag(root, "stop"))
                    {
                        _viewModel.StopTracking("diagnostics");
                    }

                    await Task.Delay(250);
                    var trackerViewport = (GetUiTopLevel() as MainWindow)?.Viewport;
                    var trackerSnapshot = trackerViewport?.TrackerBeaconSnapshot;
                    var trackerTarget = _viewModel.TrackedTarget;
                    var trackerBeaconState = _viewModel.WorldTrackerBeacon;
                    DiagnosticsHub.Record("tracker-state", "Tracker state.", new
                    {
                        tracking = trackerTarget is not null,
                        kind = trackerTarget?.Kind.ToString(),
                        name = trackerTarget?.Name,
                        global = trackerTarget is null ? null : FormattableString.Invariant($"{trackerTarget.GlobalX:0.0}, {trackerTarget.GlobalY:0.0}, {trackerTarget.GlobalZ:0.0}"),
                        renderBeacon = _viewModel.RenderTrackerBeacon,
                        beacon = trackerBeaconState is null ? null : FormattableString.Invariant($"{trackerBeaconState.Position.X:0.0}, {trackerBeaconState.Position.Y:0.0}, {trackerBeaconState.Position.Z:0.0}"),
                        drawn = trackerSnapshot?.Drawn,
                        distance = trackerSnapshot is { } drawnSnapshot && float.IsFinite(drawnSnapshot.Distance) ? Math.Round(drawnSnapshot.Distance, 1) : (double?)null,
                        arrowVisible = trackerSnapshot?.ArrowVisible,
                        arrowCenter = trackerSnapshot is { } arrowSnapshot ? FormattableString.Invariant($"{arrowSnapshot.ArrowCenter.X:0}, {arrowSnapshot.ArrowCenter.Y:0}") : null,
                        arrowAngle = trackerSnapshot is { } angleSnapshot ? Math.Round(angleSnapshot.ArrowAngleDegrees, 1) : (double?)null,
                        agent = _viewModel.Client?.Avatar.Location is { } trackerSelf ? FormattableString.Invariant($"{trackerSelf.Position.X:0.0}, {trackerSelf.Position.Y:0.0}, {trackerSelf.Position.Z:0.0}") : null,
                    });
                    break;
                }
                case "graphicsPresets":
                {
                    // GP1: `save`, `load` or `delete` (a preset name), applied in that order; records
                    // `graphics-preset-state` with the names, the active preset and the covered settings' values.
                    var presetModel = _viewModel;
                    if (presetModel is not null)
                    {
                        var presetSave = ReadString(root, "save", string.Empty);
                        if (presetSave.Length > 0)
                        {
                            presetModel.SaveGraphicsPreset(presetSave);
                        }

                        var presetLoad = ReadString(root, "load", string.Empty);
                        if (presetLoad.Length > 0)
                        {
                            presetModel.LoadGraphicsPreset(presetLoad);
                        }

                        var presetDelete = ReadString(root, "delete", string.Empty);
                        if (presetDelete.Length > 0)
                        {
                            presetModel.DeleteGraphicsPreset(presetDelete);
                        }
                    }

                    DiagnosticsHub.Record("graphics-preset-state", "Graphics presets state.", presetModel is null ? null : new
                    {
                        names = presetModel.GraphicsPresets.Names(),
                        active = presetModel.ActiveGraphicsPreset,
                        stored = presetModel.Settings.GraphicsPresetActive,
                        viewportDrawDistance = (GetUiTopLevel() as MainWindow)?.Viewport?.DrawDistance,
                        viewportQuality = (GetUiTopLevel() as MainWindow)?.Viewport?.QualityLevel,
                        values = GraphicsPresetStore.SettingNames.ToDictionary(
                            name => name,
                            name => typeof(ViewerSettings).GetProperty(name)!.GetValue(presetModel.Settings)),
                    });
                    break;
                }
                case "debugSettings":
                {
                    // DS1: opens the Debug settings editor; `filter`, `changedOnly`, `select` (name), then `value`
                    // (text, parsed for the type) or `reset:true` act on the selection; `close:true` closes.
                    // Records `debug-settings-state` with totals, the changed names, the selection and status.
                    var debugMain = GetUiTopLevel() as MainWindow;
                    if (ReadFlag(root, "close"))
                    {
                        debugMain?.OpenDebugSettingsWindow?.Close();
                        DiagnosticsHub.Record("debug-settings-state", "Debug settings closed.", new { open = false });
                        break;
                    }

                    var debugModel = (debugMain?.OpenDebugSettingsWindow ?? debugMain?.ShowDebugSettings())?.Settings;
                    if (debugModel is not null)
                    {
                        if (root.TryGetProperty("filter", out var debugFilter))
                        {
                            debugModel.Filter = debugFilter.GetString() ?? string.Empty;
                        }

                        if (root.TryGetProperty("changedOnly", out var debugChanged) && debugChanged.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            debugModel.ChangedOnly = debugChanged.GetBoolean();
                        }

                        var debugSelect = ReadString(root, "select", string.Empty);
                        if (debugSelect.Length > 0)
                        {
                            debugModel.SelectByName(debugSelect);
                        }

                        if (root.TryGetProperty("value", out var debugValue))
                        {
                            debugModel.CommitEdit(debugValue.ValueKind == JsonValueKind.String ? debugValue.GetString() : debugValue.GetRawText());
                        }

                        if (ReadFlag(root, "reset"))
                        {
                            debugModel.ResetSelected();
                        }
                    }

                    DiagnosticsHub.Record("debug-settings-state", "Debug settings state.", new
                    {
                        open = debugMain?.OpenDebugSettingsWindow is not null,
                        values = debugModel?.Snapshot(),
                    });
                    break;
                }
                case "windowSize":
                {
                    // WS1: `size` ("1280 x 720") or `width`/`height` sets the main window's client area in device
                    // pixels (clamped to the window minimum); `open:true` shows the Set Window Size dialog; records
                    // `window-size` with the target, the client and 3D viewport sizes after the resize settles.
                    var sizeMain = GetUiTopLevel() as MainWindow;
                    var sizeText = ReadString(root, "size", string.Empty);
                    var sizeWidth = root.TryGetProperty("width", out var sizeWidthElement) && sizeWidthElement.TryGetInt32(out var parsedSizeWidth) ? parsedSizeWidth : 0;
                    var sizeHeight = root.TryGetProperty("height", out var sizeHeightElement) && sizeHeightElement.TryGetInt32(out var parsedSizeHeight) ? parsedSizeHeight : 0;
                    var sizeValid = sizeText.Length > 0
                        ? WindowSizePresets.TryParse(sizeText, out sizeWidth, out sizeHeight)
                        : sizeWidth > 0 && sizeHeight > 0;
                    var sizeBefore = sizeMain?.ClientPixelSize;
                    (int Width, int Height)? sizeTarget = null;
                    if (sizeMain is not null && sizeValid)
                    {
                        sizeTarget = sizeMain.SetClientPixelSize(sizeWidth, sizeHeight);
                        // The OS resizes asynchronously; wait for the client area (and a frame) to settle.
                        var sizeDeadline = DateTime.UtcNow.AddSeconds(3);
                        while (sizeMain.ClientPixelSize != sizeTarget.Value && DateTime.UtcNow < sizeDeadline)
                        {
                            await Task.Delay(50);
                        }

                        await Task.Delay(250);
                    }

                    if (sizeMain is not null && ReadFlag(root, "open"))
                    {
                        new Views.WindowSizeWindow(sizeMain).Show(sizeMain);
                    }

                    var sizeProjection = sizeMain?.Viewport?.ReadProjection();
                    DiagnosticsHub.Record("window-size", "Window size.", new
                    {
                        requested = sizeValid ? new { width = sizeWidth, height = sizeHeight } : null,
                        target = sizeTarget is { } targetSize ? new { targetSize.Width, targetSize.Height } : null,
                        clamped = sizeTarget is { } clampedSize && (clampedSize.Width != sizeWidth || clampedSize.Height != sizeHeight),
                        before = sizeBefore is { } before ? new { before.Width, before.Height } : null,
                        client = sizeMain?.ClientPixelSize is { } client ? new { client.Width, client.Height } : null,
                        scaling = sizeMain?.RenderScaling,
                        state = sizeMain?.WindowState.ToString(),
                        viewport = sizeProjection is { } projection ? new { projection.Width, projection.Height } : null,
                    });
                    break;
                }
                case "displayName":
                {
                    // DN1: opens the Change display name window and waits for the name lookup. `name`/`confirm`
                    // (confirm defaults to name) fill the boxes, `reset:true` presses Reset, `save:true` presses
                    // Save and waits for the grid (records `display-name` from the window), `close:true` closes it.
                    // Records `display-name-window` with the current name, lockout and status.
                    if (GetUiTopLevel() is not MainWindow nameOwner)
                    {
                        throw new InvalidOperationException("The main window is not available.");
                    }

                    var nameWindow = nameOwner.OwnedWindows.OfType<Views.DisplayNameWindow>().FirstOrDefault();
                    if (ReadFlag(root, "close"))
                    {
                        nameWindow?.Close();
                        DiagnosticsHub.Record("display-name-window", "Display name window closed.", new { open = false });
                        break;
                    }

                    nameWindow ??= nameOwner.ShowDisplayNameWindow()
                        ?? throw new InvalidOperationException("Not connected.");
                    await nameWindow.NameLoaded.WaitAsync(TimeSpan.FromSeconds(30));
                    if (root.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String)
                    {
                        var typed = nameElement.GetString() ?? string.Empty;
                        nameWindow.SetNames(typed, ReadString(root, "confirm", typed));
                    }

                    if (ReadFlag(root, "reset"))
                    {
                        nameWindow.ResetToUsername();
                    }

                    LibFopSLop.Client.DisplayNameChangeResult? nameResult = null;
                    if (ReadFlag(root, "save"))
                    {
                        nameResult = await nameWindow.SaveAsync().WaitAsync(TimeSpan.FromSeconds(60));
                    }

                    DiagnosticsHub.Record("display-name-window", "Display name window.", new
                    {
                        open = true,
                        current = nameWindow.Current?.DisplayName,
                        username = nameWindow.Current?.Username,
                        nextUpdate = nameWindow.Current?.NextUpdate,
                        lockedOut = nameWindow.IsLockedOut,
                        outcome = nameResult?.Outcome.ToString(),
                        status = nameWindow.Status,
                    });
                    break;
                }
                case "regionDetails":
                {
                    // RI1: opens (or refreshes) the read-only Region details window, `tab` selects Region/Debug/
                    // Terrain/Combat/Covenant, `close:true` closes; records `region-details-state` with every read-out.
                    var detailsMain = GetUiTopLevel() as MainWindow;
                    if (ReadFlag(root, "close"))
                    {
                        detailsMain?.OpenRegionDetailsWindow?.Close();
                    }
                    else
                    {
                        var detailsWindow = detailsMain?.OpenRegionDetailsWindow ?? detailsMain?.ShowRegionDetails();
                        if (detailsWindow?.Details is { } details)
                        {
                            await details.RefreshAsync();
                        }

                        var detailsTab = ReadString(root, "tab", string.Empty);
                        if (detailsTab.Length > 0)
                        {
                            detailsWindow?.SelectTab(detailsTab);
                        }
                    }

                    DiagnosticsHub.Record("region-details-state", "Region details state.", new
                    {
                        open = detailsMain?.OpenRegionDetailsWindow is not null,
                        values = detailsMain?.OpenRegionDetailsWindow?.Details?.Snapshot(),
                    });
                    break;
                }
                case "objectWeights":
                {
                    // OW1: `ids` (root ids) or `id` opens/points Object Weights at them, `refresh:true` re-reads,
                    // `close:true` closes; records the displayed values plus the raw render info and selection cost.
                    var weightsMain = GetUiTopLevel() as MainWindow;
                    var weightIds = new List<Guid>();
                    if (root.TryGetProperty("ids", out var weightIdArray) && weightIdArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var entry in weightIdArray.EnumerateArray())
                        {
                            if (Guid.TryParse(entry.GetString(), out var weightId))
                            {
                                weightIds.Add(weightId);
                            }
                        }
                    }
                    else if (Guid.TryParse(ReadString(root, "id", string.Empty), out var weightSingle))
                    {
                        weightIds.Add(weightSingle);
                    }

                    if (weightIds.Count > 0)
                    {
                        weightsMain?.ShowObjectWeights(weightIds);
                    }

                    var weightsModel = weightsMain?.OpenObjectWeightsWindow?.Weights;
                    if (weightsModel is not null && (weightIds.Count > 0 || ReadFlag(root, "refresh")))
                    {
                        await weightsModel.RefreshAsync();
                    }

                    if (ReadFlag(root, "close"))
                    {
                        weightsMain?.OpenObjectWeightsWindow?.Close();
                    }

                    DiagnosticsHub.Record("object-weights-state", "Object weights state.", new
                    {
                        open = weightsMain?.OpenObjectWeightsWindow is not null,
                        values = weightsModel?.Snapshot(),
                        render = weightsModel?.RenderInfo,
                        cost = weightsModel?.Cost,
                    });
                    break;
                }
                case "myEnvironments":
                {
                    // EV1: `open`/`close` the My Environments window; `days`/`skies`/`water` booleans and `filter` text set
                    // its filters; `select` (name) picks a row and `apply:true` applies it only to yourself; `item` (inventory
                    // item id, personal or library) applies that item without the window; `useShared:true` clears the local
                    // environment. Records the rows, the selection and the active local environment.
                    var envMain = GetUiTopLevel() as MainWindow;
                    if (ReadFlag(root, "open"))
                    {
                        _viewModel.ShowMyEnvironmentsCommand.Execute(null);
                    }

                    var envModel = envMain?.OpenMyEnvironmentsWindow?.Environments;
                    if (envModel is not null)
                    {
                        if (root.TryGetProperty("days", out var envDays) && envDays.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            envModel.ShowDays = envDays.GetBoolean();
                        }

                        if (root.TryGetProperty("skies", out var envSkies) && envSkies.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            envModel.ShowSkies = envSkies.GetBoolean();
                        }

                        if (root.TryGetProperty("water", out var envWater) && envWater.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            envModel.ShowWater = envWater.GetBoolean();
                        }

                        if (root.TryGetProperty("filter", out var envFilter) && envFilter.GetString() is { } envFilterText)
                        {
                            envModel.FilterText = envFilterText;
                        }

                        if (root.TryGetProperty("select", out var envSelect) && envSelect.GetString() is { } envSelectName)
                        {
                            envModel.SelectByName(envSelectName);
                        }

                        if (ReadFlag(root, "apply"))
                        {
                            await envModel.ApplySelectedAsync();
                        }
                    }

                    bool? envItemApplied = null;
                    if (root.TryGetProperty("item", out var envItem) && Guid.TryParse(envItem.GetString(), out var envItemId))
                    {
                        envItemApplied = false;
                        if (_viewModel.InventoryCache.TryGetItem(InventorySource.Personal, envItemId, out var envPersonal))
                        {
                            envItemApplied = await _viewModel.ApplyLocalEnvironmentAsync(envPersonal, InventorySource.Personal);
                        }
                        else if (_viewModel.InventoryCache.TryGetItem(InventorySource.Library, envItemId, out var envLibrary))
                        {
                            envItemApplied = await _viewModel.ApplyLocalEnvironmentAsync(envLibrary, InventorySource.Library);
                        }
                    }

                    if (ReadFlag(root, "useShared"))
                    {
                        _viewModel.ResetPersonalLighting();
                    }

                    if (ReadFlag(root, "close"))
                    {
                        envMain?.OpenMyEnvironmentsWindow?.Close();
                        envModel = null;
                    }

                    DiagnosticsHub.Record("my-environments", "My Environments state.", new
                    {
                        open = envModel is not null,
                        total = envModel?.TotalCount,
                        shown = envModel?.Items.Count,
                        rows = envModel?.Items.Take(40).Select(row => new { row.Name, row.KindText, row.SourceText, id = row.Item.Id }).ToArray(),
                        selected = envModel?.Selected?.Name,
                        status = envModel?.Status,
                        activeText = envModel?.ActiveText,
                        itemApplied = envItemApplied,
                        localActive = _viewModel.LocalEnvironmentActive,
                        localName = _viewModel.LocalEnvironmentName,
                        source = _viewModel.ActiveEnvironmentSource,
                    });
                    break;
                }
                case "statistics":
                {
                    // SS1: `open` shows the Statistics window, `close` closes it; records the window's current values.
                    var statsMain = GetUiTopLevel() as MainWindow;
                    if (ReadFlag(root, "open"))
                    {
                        _viewModel.ShowStatisticsCommand.Execute(null);
                    }

                    if (ReadFlag(root, "close"))
                    {
                        statsMain?.OpenStatisticsWindow?.Close();
                    }

                    var statsWindow = statsMain?.OpenStatisticsWindow;
                    DiagnosticsHub.Record("statistics", "Statistics window state.", new
                    {
                        open = statsWindow is not null,
                        feeding = viewport?.FrameStatistics is not null,
                        dataUsed = DataUse.Current is { } used ? new { session = used.Session, today = used.Today, month = used.ThisMonth } : null,
                        values = statsWindow?.CurrentValues.Select(row => new { section = row.Section, label = row.Label, text = row.Text }).ToArray(),
                    });
                    break;
                }
                case "dayCycleEditor":
                {
                    // EV3: `open:true` opens the day cycle editor on the day item named `item` (personal first, then
                    // library) or on a copy of the shared day, and waits for it to load. Then, in order: `name`,
                    // `track` (0 water, 1 ground, 2-4 skies), `time` (0..1), `clone` (source track), `clear:true`,
                    // `add:true`, `move` {from, to, copy}, `remove:true`, `tab`, `values` (field id -> value on the
                    // keyframe under the time slider), `textures`, `skip` "back"/"forward", `play:true` / `stop:true`,
                    // `apply:true`, `save:true`, `saveAs` (new name, no prompt), `close:true`. Records
                    // `day-cycle-editor-state` with the editor snapshot and the renderer's resolved lighting.
                    var dayMain = GetUiTopLevel() as MainWindow;
                    if (ReadFlag(root, "open") && dayMain is not null)
                    {
                        var dayItemName = ReadString(root, "item", string.Empty);
                        InventoryItem? dayItem = null;
                        var daySource = InventorySource.Personal;
                        if (dayItemName.Length > 0)
                        {
                            foreach (var candidateSource in new[] { InventorySource.Personal, InventorySource.Library })
                            {
                                dayItem = _viewModel.InventoryCache.FindItems(candidateSource, item => MyEnvironmentsViewModel.IsSettingsItem(item)
                                    && string.Equals(item.Name, dayItemName, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
                                if (dayItem is not null)
                                {
                                    daySource = candidateSource;
                                    break;
                                }
                            }
                        }

                        dayMain.ShowDayCycleEditor(dayItem, daySource);
                        var dayDeadline = DateTime.UtcNow.AddSeconds(20);
                        while (DateTime.UtcNow < dayDeadline && dayMain.OpenDayCycleEditorWindow?.Editor is { IsActive: false } loading
                            && loading.Status.StartsWith("Could not", StringComparison.Ordinal) == false && loading.Status.Contains("is not a", StringComparison.Ordinal) == false
                            && loading.Status.StartsWith("No environment", StringComparison.Ordinal) == false)
                        {
                            await Task.Delay(100);
                        }
                    }

                    var day = dayMain?.OpenDayCycleEditorWindow?.Editor;
                    double dayEditMs = 0;
                    if (day is not null)
                    {
                        if (root.TryGetProperty("name", out var dayName) && dayName.GetString() is { } dayNameText)
                        {
                            day.Name = dayNameText;
                        }

                        if (TryReadNumber(root, "track", out var dayTrack))
                        {
                            day.SelectTrack((int)dayTrack);
                        }

                        if (TryReadNumber(root, "time", out var dayTime))
                        {
                            day.StopPlay();
                            day.SelectFrame((float)dayTime);
                        }

                        if (TryReadNumber(root, "clone", out var dayClone))
                        {
                            day.CloneTrackFrom((int)dayClone);
                        }

                        if (ReadFlag(root, "clear"))
                        {
                            day.ClearTrack();
                        }

                        if (ReadFlag(root, "add"))
                        {
                            day.AddFrame();
                        }

                        if (root.TryGetProperty("move", out var dayMove) && dayMove.ValueKind == JsonValueKind.Object
                            && TryReadNumber(dayMove, "from", out var dayFrom) && TryReadNumber(dayMove, "to", out var dayTo))
                        {
                            day.MoveKeyframe((float)dayFrom, (float)dayTo, ReadFlag(dayMove, "copy"));
                        }

                        if (ReadFlag(root, "remove"))
                        {
                            day.DeleteFrame();
                        }

                        var dayTab = ReadString(root, "tab", string.Empty);
                        if (dayTab.Length > 0)
                        {
                            dayMain!.OpenDayCycleEditorWindow!.SelectTab(dayTab);
                        }

                        if (root.TryGetProperty("values", out var dayValues) && dayValues.ValueKind == JsonValueKind.Object)
                        {
                            var dayWatch = System.Diagnostics.Stopwatch.StartNew();
                            foreach (var property in dayValues.EnumerateObject())
                            {
                                if (property.Value.TryGetDouble(out var fieldValue))
                                {
                                    day.SetValue(property.Name, fieldValue);
                                }
                            }

                            dayEditMs = dayWatch.Elapsed.TotalMilliseconds;
                        }

                        if (root.TryGetProperty("textures", out var dayTextures) && dayTextures.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var property in dayTextures.EnumerateObject())
                            {
                                day.SetTexture(property.Name, property.Value.GetString() ?? string.Empty);
                            }
                        }

                        var daySkip = ReadString(root, "skip", string.Empty);
                        if (daySkip.Length > 0)
                        {
                            day.Skip(forward: string.Equals(daySkip, "forward", StringComparison.OrdinalIgnoreCase));
                        }

                        if (ReadFlag(root, "play") && day.IsPlaying == false)
                        {
                            day.TogglePlay();
                        }

                        if (ReadFlag(root, "stop"))
                        {
                            day.StopPlay();
                        }

                        if (ReadFlag(root, "apply"))
                        {
                            day.ApplyLocal();
                        }

                        if (ReadFlag(root, "save"))
                        {
                            await day.SaveAsync(saveAs: false);
                        }

                        var daySaveAs = ReadString(root, "saveAs", string.Empty);
                        if (daySaveAs.Length > 0)
                        {
                            var dayPrompt = day.PromptNameAsync;
                            day.PromptNameAsync = _ => Task.FromResult<string?>(daySaveAs);
                            try
                            {
                                await day.SaveAsync(saveAs: true);
                            }
                            finally
                            {
                                day.PromptNameAsync = dayPrompt;
                            }
                        }
                    }

                    var daySnapshot = day?.Snapshot();
                    if (ReadFlag(root, "close"))
                    {
                        CloseWithoutAsking(dayMain?.OpenDayCycleEditorWindow);
                    }

                    var dayLighting = _viewModel.RenderEnvironmentLighting;
                    DiagnosticsHub.Record("day-cycle-editor-state", "Day cycle editor state.", new
                    {
                        open = dayMain?.OpenDayCycleEditorWindow is not null,
                        editMs = Math.Round(dayEditMs, 3),
                        editor = daySnapshot,
                        localActive = _viewModel.LocalEnvironmentActive,
                        localName = _viewModel.LocalEnvironmentName,
                        source = _viewModel.ActiveEnvironmentSource,
                        lighting = dayLighting is null ? null : new
                        {
                            sunDirection = FormattableString.Invariant($"{dayLighting.SunDirection.X:0.###}, {dayLighting.SunDirection.Y:0.###}, {dayLighting.SunDirection.Z:0.###}"),
                            cloudShadow = dayLighting.CloudShadow,
                            cloudVariance = dayLighting.CloudVariance,
                            moonBrightness = dayLighting.MoonBrightness,
                            waterFogDensity = dayLighting.WaterFogDensity,
                        },
                    });
                    break;
                }
                case "environmentEditor":
                {
                    // EV2: `open` "sky"/"water" opens the fixed editor, on the settings item named `item` (personal
                    // first, then library) or a copy of what is showing; waits for it to load. `name` renames,
                    // `tab` selects a tab, `values` is a map of field id -> value, `textures` a map of key -> UUID,
                    // then `save:true`, `saveAs` (new item name, no prompt), `apply:true` (Apply only to myself),
                    // `close:true`. Records `environment-editor-state` with the editor snapshot and the renderer's
                    // resolved lighting values for the edited fields.
                    var editorMain = GetUiTopLevel() as MainWindow;
                    var editorOpen = ReadString(root, "open", string.Empty);
                    if (editorOpen.Length > 0 && editorMain is not null)
                    {
                        var editorKind = string.Equals(editorOpen, "water", StringComparison.OrdinalIgnoreCase) ? SettingsEditorKind.Water : SettingsEditorKind.Sky;
                        var editorItemName = ReadString(root, "item", string.Empty);
                        InventoryItem? editorItem = null;
                        var editorSource = InventorySource.Personal;
                        if (editorItemName.Length > 0)
                        {
                            foreach (var candidateSource in new[] { InventorySource.Personal, InventorySource.Library })
                            {
                                editorItem = _viewModel.InventoryCache.FindItems(candidateSource, item => MyEnvironmentsViewModel.IsSettingsItem(item)
                                    && string.Equals(item.Name, editorItemName, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
                                if (editorItem is not null)
                                {
                                    editorSource = candidateSource;
                                    break;
                                }
                            }
                        }

                        editorMain.ShowEnvironmentEditor(editorKind, editorItem, editorSource);
                        var editorDeadline = DateTime.UtcNow.AddSeconds(20);
                        while (DateTime.UtcNow < editorDeadline && editorMain.OpenEnvironmentEditorWindow?.Editor is { IsActive: false } loading
                            && loading.Status.StartsWith("Could not", StringComparison.Ordinal) == false && loading.Status.Contains("is not a", StringComparison.Ordinal) == false)
                        {
                            await Task.Delay(100);
                        }
                    }

                    var editor = editorMain?.OpenEnvironmentEditorWindow?.Editor;
                    double editorEditMs = 0;
                    if (editor is not null)
                    {
                        if (root.TryGetProperty("name", out var editorName) && editorName.GetString() is { } editorNameText)
                        {
                            editor.Name = editorNameText;
                        }

                        var editorTab = ReadString(root, "tab", string.Empty);
                        if (editorTab.Length > 0)
                        {
                            editorMain!.OpenEnvironmentEditorWindow!.SelectTab(editorTab);
                        }

                        if (root.TryGetProperty("values", out var editorValues) && editorValues.ValueKind == JsonValueKind.Object)
                        {
                            var editorWatch = System.Diagnostics.Stopwatch.StartNew();
                            foreach (var property in editorValues.EnumerateObject())
                            {
                                if (property.Value.TryGetDouble(out var fieldValue))
                                {
                                    editor.SetValue(property.Name, fieldValue);
                                }
                            }

                            editorEditMs = editorWatch.Elapsed.TotalMilliseconds;
                        }

                        if (root.TryGetProperty("textures", out var editorTextures) && editorTextures.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var property in editorTextures.EnumerateObject())
                            {
                                editor.SetTexture(property.Name, property.Value.GetString() ?? string.Empty);
                            }
                        }

                        if (ReadFlag(root, "apply"))
                        {
                            editor.ApplyLocal();
                        }

                        if (ReadFlag(root, "save"))
                        {
                            await editor.SaveAsync(saveAs: false);
                        }

                        var editorSaveAs = ReadString(root, "saveAs", string.Empty);
                        if (editorSaveAs.Length > 0)
                        {
                            var editorPrompt = editor.PromptNameAsync;
                            editor.PromptNameAsync = _ => Task.FromResult<string?>(editorSaveAs);
                            try
                            {
                                await editor.SaveAsync(saveAs: true);
                            }
                            finally
                            {
                                editor.PromptNameAsync = editorPrompt;
                            }
                        }
                    }

                    var editorSnapshot = editor?.Snapshot();
                    if (ReadFlag(root, "close"))
                    {
                        CloseWithoutAsking(editorMain?.OpenEnvironmentEditorWindow);
                    }

                    var editorLighting = _viewModel.RenderEnvironmentLighting;
                    static string V3(System.Numerics.Vector3 value) => FormattableString.Invariant($"{value.X:0.####}, {value.Y:0.####}, {value.Z:0.####}");
                    static string V2(System.Numerics.Vector2 value) => FormattableString.Invariant($"{value.X:0.####}, {value.Y:0.####}");
                    DiagnosticsHub.Record("environment-editor-state", "Environment editor state.", new
                    {
                        open = editorMain?.OpenEnvironmentEditorWindow is not null,
                        editMs = Math.Round(editorEditMs, 3),
                        editor = editorSnapshot,
                        localActive = _viewModel.LocalEnvironmentActive,
                        localName = _viewModel.LocalEnvironmentName,
                        source = _viewModel.ActiveEnvironmentSource,
                        lighting = editorLighting is null ? null : new
                        {
                            cloudShadow = editorLighting.CloudShadow,
                            cloudVariance = editorLighting.CloudVariance,
                            cloudScale = editorLighting.CloudScale,
                            cloudScroll = V2(editorLighting.CloudScrollRate),
                            cloudTexture = editorLighting.CloudTextureId,
                            moonBrightness = editorLighting.MoonBrightness,
                            moonScale = editorLighting.MoonScale,
                            waterColor = V3(editorLighting.WaterColor),
                            waterFogDensity = editorLighting.WaterFogDensity,
                            waterFresnelScale = editorLighting.WaterFresnelScale,
                            wave1 = V2(editorLighting.WaterWave1Direction),
                            waterNormal = editorLighting.WaterNormalTextureId,
                        },
                    });
                    break;
                }
                case "taskbar":
                {
                    // `enabled` as Preferences sets it; `press` (Sound, DoNotDisturb, Music) sends the window message of a
                    // button under the preview; `progress` a number, below 0 for none;
                    // `pictures` a folder for the drawn icons, `size` their side. Records what the button shows.
                    if (TopLevelAccessor?.Invoke() is MainWindow { TaskbarButton: { } taskbar } taskbarMain)
                    {
                        if (root.TryGetProperty("enabled", out _))
                        {
                            _viewModel.SetShowsTaskbarState(ReadFlag(root, "enabled"));
                        }

                        if (root.TryGetProperty("progress", out var progress))
                        {
                            _viewModel.LongWorkProgress = progress.GetDouble() is >= 0 and var done ? done : null;
                        }

                        if (ReadString(root, "pictures", string.Empty) is { Length: > 0 } pictures)
                        {
                            TaskbarButton.Save(pictures, root.TryGetProperty("size", out var side) ? side.GetInt32() : 16);
                        }

                        if (root.TryGetProperty("press", out var press) && Enum.TryParse<TaskbarAction>(press.GetString(), out var pressed))
                        {
                            taskbarMain.SendTaskbarPress(pressed);
                        }

                        DiagnosticsHub.Record("taskbar", "Taskbar button.", new
                        {
                            taskbar.IsStarted,
                            taskbar.HasButtons,
                            taskbar.Problem,
                            _viewModel.IsWindowActive,
                            isInFront = ForegroundWindow.Is(taskbarMain),
                            chats = _viewModel.Conversations.Select(static chat => new { chat.Title, chat.IsSelected, chat.UnreadCount, chat.MissedCount }).ToArray(),
                            taskbar.Shown,
                            buttons = Enum.GetValues<TaskbarAction>().Select(action => taskbar.Shown.Describe(action)).Select(static button => new { button.Tip, button.IsEnabled, button.IsShown }).ToArray(),
                        });
                    }

                    break;
                }
                case "messagePopups":
                {
                    // `enabled` as Preferences sets it. Records the small windows with messages.
                    if (TopLevelAccessor?.Invoke() is MainWindow popupMain)
                    {
                        if (root.TryGetProperty("enabled", out _))
                        {
                            _viewModel.Settings.ShowMessagePopups = ReadFlag(root, "enabled");
                        }

                        DiagnosticsHub.Record("message-popup", "Open now.", new
                        {
                            _viewModel.Settings.ShowMessagePopups,
                            screen = popupMain.Screens.Primary?.WorkingArea.ToString(),
                            popups = popupMain.MessagePopups.Select(static popup => new
                            {
                                popup.Conversation?.Title,
                                lines = popup.ShownLines.Select(static line => line.MessageText).ToArray(),
                                popup.IsVisible,
                                isInFront = ForegroundWindow.Is(popup),
                                popup.HasReply,
                                place = popup.Position.ToString(),
                                size = popup.Bounds.Size.ToString(),
                            }).ToArray(),
                        });
                    }

                    break;
                }
                case "taskbarMenu":
                {
                    // `enabled` as Preferences sets it; `accounts` (names) saves made-up accounts for a test. Records what the menu has.
                    if (TopLevelAccessor?.Invoke() is MainWindow menuMain)
                    {
                        if (root.TryGetProperty("accounts", out var menuAccounts)
                            && Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_SETTINGS") is { Length: > 0 })
                        {
                            _viewModel.Settings.SavedAccounts = [.. menuAccounts.EnumerateArray()
                                .Select(static name => new SavedAccount(name.GetString() ?? string.Empty, CredentialProtector.Protect("made up")))];
                            _viewModel.Login.RefreshSavedAccounts();
                        }

                        if (root.TryGetProperty("enabled", out _))
                        {
                            _viewModel.Settings.ShowAccountsInTaskbarMenu = ReadFlag(root, "enabled");
                        }

                        var menuStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                        menuMain.RefreshTaskbarMenu();
                        DiagnosticsHub.Record("taskbar", "Menu now.", new
                        {
                            accounts = menuMain.TaskbarMenuAccounts,
                            isAccountMarked = menuMain.IsAccountMarked,
                            milliseconds = Math.Round(System.Diagnostics.Stopwatch.GetElapsedTime(menuStarted).TotalMilliseconds, 1),
                        });
                    }

                    break;
                }
                case "notificationArea":
                {
                    // `enabled` sets the preference; `minimize` minimises the window; `restore` clicks the icon.
                    if (TopLevelAccessor?.Invoke() is MainWindow trayMain)
                    {
                        if (root.TryGetProperty("enabled", out _))
                        {
                            _viewModel.MinimizesToNotificationArea = ReadFlag(root, "enabled");
                        }

                        if (ReadFlag(root, "minimize"))
                        {
                            trayMain.WindowState = WindowState.Minimized;
                        }

                        if (ReadFlag(root, "restore"))
                        {
                            trayMain.RestoreFromNotificationArea();
                        }

                        DiagnosticsHub.Record("notification-area", "Notification area state.", new
                        {
                            trayMain.IsInNotificationArea,
                            trayMain.NotificationAreaText,
                            state = trayMain.WindowState.ToString(),
                            owned = trayMain.OwnedWindows.Count,
                        });
                    }

                    break;
                }
                case "particleEditor":
                {
                    // Opens the particle editor on `object`, or with `close` closes it; the `window` action (type
                    // ParticleEditorWindow) does the rest. Records what the region reports for the object and the script.
                    var particleObject = Guid.Parse(ReadString(root, "object", string.Empty));
                    var particleWindow = (GetUiTopLevel() as MainWindow)?.ShowParticleEditor(particleObject, ReadString(root, "name", "Object"));
                    if (ReadFlag(root, "close"))
                    {
                        particleWindow?.Close();
                    }

                    var reported = _viewModel.GetParticles(particleObject);
                    DiagnosticsHub.Record("particle-editor", "Particle editor state.", new
                    {
                        script = particleWindow?.Editor?.Script,
                        reportedScript = reported is null ? null : ParticleScript.Write(reported, reported.TargetId == Guid.Empty ? ParticleTarget.None : ParticleTarget.Id),
                        reported?.SourceFlags,
                        particleFlags = reported?.Particle.Flags,
                    });
                    break;
                }
                case "windowPresent":
                    // A/B: `direct` draws the changed part straight into the window's buffer (RetainedSwapChain),
                    // `lend` draws the window from the world's picture without a copy (LentPictures)
                    // `fail` lets the next lent picture fail, after which the copies are used
                    if (ReadOptionalFlag(root, "fail") is { } fail)
                    {
                        LentPictures.FailNext = fail;
                    }

                    if (ReadOptionalFlag(root, "lend") is { } lend)
                    {
                        GlSurfaceControl.LendsPictures = lend;
                    }

                    if (OperatingSystem.IsWindows() && ReadOptionalFlag(root, "direct") is { } direct)
                    {
                        RetainedSwapChain.Direct = direct;
                    }

                    break;
                case "overlayCache":
                {
                    // The controls over the world keep a finished picture of themselves. `enabled`; reports how many do.
                    var cacheOverlays = ReadFlag(root, "enabled");
                    var cachedOverlays = await Dispatcher.UIThread.InvokeAsync(() => (GetUiTopLevel() as MainWindow)?.SetOverlayCache(cacheOverlays) ?? 0);
                    DiagnosticsHub.Record("overlay-cache", "Controls over the world.", new { enabled = cacheOverlays, controls = cachedOverlays });
                    break;
                }
                case "doNotDisturb":
                {
                    // DD1: Avatar > Do Not Disturb. `enabled` sets it (omitted toggles); `offer:true` raises a sample
                    // offer toast, which is held while Do Not Disturb is on and shown again when it ends.
                    await Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        if (root.TryGetProperty("enabled", out var dndEnabled))
                        {
                            await _viewModel.SetDoNotDisturbAsync(dndEnabled.ValueKind == JsonValueKind.True);
                        }
                        else if (root.TryGetProperty("offer", out _) == false)
                        {
                            await _viewModel.ToggleDoNotDisturbAsync();
                        }

                        var dndMain = GetUiTopLevel() as MainWindow;
                        if (ReadFlag(root, "offer") && dndMain is not null)
                        {
                            var sample = new PendingOffer("UserGiveItem", "Inventory offer", "Diagnostics offers you an item",
                                "A sample offer for the Do Not Disturb check.", string.Empty, _ => Task.CompletedTask);
                            dndMain.ShowOfferToast(sample);
                        }

                        bool? libraryState = null;
                        try
                        {
                            libraryState = _viewModel.Client?.Agent.IsDoNotDisturb;
                        }
                        catch (InvalidOperationException)
                        {
                        }

                        DiagnosticsHub.Record("do-not-disturb", "Do Not Disturb state.", new
                        {
                            enabled = _viewModel.IsDoNotDisturb,
                            library = libraryState,
                            response = _viewModel.DoNotDisturbResponse,
                            heldToasts = dndMain?.HeldOfferToastCount ?? -1,
                            openToasts = dndMain?.OfferToasts.Count ?? -1,
                            systemRows = _viewModel.Notifications.System.Count,
                        });
                    });
                    break;
                }
                case "bulkUpload":
                    // File > Upload > Multiple files / Folder without the pickers: `files` (paths) or `folder`
                    // opens the confirmation; `scale1024` toggles the 1024 px checkbox; `prepare:true` encodes every
                    // texture and sound without uploading and decodes it back; `close:true` closes. `upload:true` presses
                    // Upload and spends the shown L$.
                    {
                        var bulkMain = GetUiTopLevel() as MainWindow
                            ?? throw new InvalidOperationException("The main window is not available.");
                        if (root.TryGetProperty("files", out var bulkFiles) && bulkFiles.ValueKind == JsonValueKind.Array)
                        {
                            bulkMain.ShowBulkUploadWindow(bulkFiles.EnumerateArray().Select(file => file.GetString() ?? string.Empty).ToArray(), null);
                        }
                        else if (root.TryGetProperty("folder", out var bulkFolder) && bulkFolder.GetString() is { Length: > 0 } folderPath)
                        {
                            var collected = await Task.Run(() => BulkUploadPlanner.CollectFilesRecursive(folderPath)).ConfigureAwait(true);
                            bulkMain.ShowBulkUploadWindow(collected, folderPath);
                        }

                        var bulk = bulkMain.BulkUploadWindowInstance?.ViewModel;
                        if (bulk is not null && ReadOptionalFlag(root, "scale1024") is { } scale1024)
                        {
                            bulk.ScaleTo1024 = scale1024;
                        }

                        if (bulk is not null)
                        {
                            await bulk.Planned;
                        }

                        object? prepared = null;
                        object? preparedSounds = null;
                        if (bulk is not null && ReadOptionalFlag(root, "prepare") == true)
                        {
                            var plan = bulk.Plan;
                            prepared = await Task.Run(() => plan.Entries.Where(entry => entry.Kind == BulkUploadKind.Texture).Select(entry =>
                            {
                                var started = Stopwatch.GetTimestamp();
                                var codestream = BulkUploadPlanner.PrepareTexture(File.ReadAllBytes(entry.Path), entry.TargetWidth, entry.TargetHeight);
                                var encodeMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                                var decoded = LocalImageDecoder.DecodeOriginal(codestream);
                                return new
                                {
                                    entry.AssetName,
                                    bytes = codestream.Length,
                                    encodeMs = Math.Round(encodeMs, 1),
                                    decodedWidth = decoded?.Width,
                                    decodedHeight = decoded?.Height,
                                };
                            }).ToArray()).ConfigureAwait(true);
                        }

                        if (bulk is not null && ReadOptionalFlag(root, "prepare") == true)
                        {
                            var plan = bulk.Plan;
                            preparedSounds = await Task.Run(() => plan.Entries.Where(entry => entry.Kind == BulkUploadKind.Sound).Select(entry =>
                            {
                                var started = Stopwatch.GetTimestamp();
                                var sound = SoundFiles.Prepare(File.ReadAllBytes(entry.Path));
                                var encodeMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                                return new
                                {
                                    entry.AssetName,
                                    bytes = sound.Length,
                                    encodeMs = Math.Round(encodeMs, 1),
                                    seconds = SoundPreviewService.ReadInfo(sound).Duration.TotalSeconds,
                                };
                            }).ToArray()).ConfigureAwait(true);
                        }

                        if (bulk is not null && ReadOptionalFlag(root, "upload") == true)
                        {
                            // Runs in the background; read `status`/`uploaded` with later calls.
                            bulk.UploadCommand.Execute(null);
                        }

                        if (ReadOptionalFlag(root, "close") == true)
                        {
                            bulkMain.BulkUploadWindowInstance?.Close();
                        }

                        DiagnosticsHub.Record("bulk-upload", "Bulk upload state.", new
                        {
                            open = bulkMain.BulkUploadWindowInstance is not null,
                            count = bulk?.CountText,
                            cost = bulk?.CostText,
                            largeOptions = bulk?.ShowLargeTextureOptions,
                            scale1024 = bulk?.ScaleTo1024,
                            notice = bulk?.Notice,
                            folder = bulk?.FolderText,
                            status = bulk?.Status,
                            uploaded = bulk?.Uploaded,
                            failed = bulk?.Failed,
                            failures = bulk?.Failures,
                            charged = bulk?.Charged,
                            entries = bulk?.Plan.Entries.Select(entry => new
                            {
                                file = Path.GetFileName(entry.Path),
                                kind = entry.Kind.ToString(),
                                entry.AssetName,
                                source = new[] { entry.SourceWidth, entry.SourceHeight },
                                target = new[] { entry.TargetWidth, entry.TargetHeight },
                                items = entry.ItemCount,
                                entry.Cost,
                                entry.Large,
                            }).ToArray(),
                            prepared,
                            preparedSounds,
                        });
                    }

                    break;
                case "inventoryMenu":
                {
                    // Inventory context menu (round 18): id selects that personal item (folder:true for a folder) and
                    // items:[ids] selects a set of items and folders; the inventory-menu event lists every header ("Parent/Child" for submenus,
                    // " (disabled)" when greyed). invoke:"Header" runs that entry as a click would, autoConfirm answers its
                    // confirmation with yes, promptText answers its text prompt, and the action waits up to 90 s for an
                    // async command to finish. savePath replaces the file picker (a file for Save as…, a folder for
                    // Save selected as…). fromFolderWindow builds the menu a separate folder window shows.
                    var menuFromFolderWindow = ReadFlag(root, "fromFolderWindow");
                    var menuMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    if (menuMain.InventoryWindowInstance is null)
                    {
                        menuMain.OpenInventoryWindow();
                    }

                    var menuWindow = menuMain.InventoryWindowInstance ?? throw new InvalidOperationException("The inventory window did not open.");
                    var menuInventory = menuWindow.ViewModel ?? throw new InvalidOperationException("The inventory is not loaded.");
                    if (Guid.TryParse(ReadString(root, "id", string.Empty), out var menuTargetId))
                    {
                        if (await menuInventory.RevealForDiagnosticsAsync(menuTargetId, ReadFlag(root, "folder")).ConfigureAwait(true) == false)
                        {
                            throw new InvalidOperationException($"Inventory row {menuTargetId:D} was not found.");
                        }

                        var revealed = menuInventory.SelectedNode;
                        menuInventory.SelectedNodes.Clear();
                        if (revealed is not null)
                        {
                            menuInventory.SelectedNodes.Add(revealed);
                            menuInventory.SelectedNode = revealed;
                        }
                    }
                    else if (root.TryGetProperty("items", out var menuItems) && menuItems.ValueKind == JsonValueKind.Array)
                    {
                        menuInventory.SelectForDiagnostics(menuItems.EnumerateArray().Select(value => Guid.Parse(value.GetString()!)).ToArray());
                    }

                    string? menuInvoked = null;
                    if (ReadString(root, "invoke", string.Empty) is { Length: > 0 } menuPath)
                    {
                        var menuEntry = Views.InventoryWindow.FindMenuItem(menuWindow.BuildMenuForDiagnostics(menuFromFolderWindow), menuPath)
                            ?? throw new InvalidOperationException($"The inventory menu has no '{menuPath}' entry for this selection.");
                        if (menuEntry.IsEnabled == false)
                        {
                            throw new InvalidOperationException($"The inventory menu entry '{menuPath}' is disabled.");
                        }

                        var savedMenuConfirm = _viewModel.ConfirmAsync;
                        if (ReadFlag(root, "autoConfirm"))
                        {
                            _viewModel.ConfirmAsync = (_, _) => Task.FromResult(true);
                        }

                        var savedMenuPrompt = menuInventory.PromptTextAsync;
                        if (root.TryGetProperty("promptText", out var menuPromptText) && menuPromptText.ValueKind == JsonValueKind.String)
                        {
                            var answer = menuPromptText.GetString();
                            menuInventory.PromptTextAsync = (_, _, _) => Task.FromResult(answer);
                            menuWindow.DiagnosticPromptText = answer;
                        }

                        menuWindow.DiagnosticSavePath = ReadString(root, "savePath", string.Empty) is { Length: > 0 } menuSavePath ? menuSavePath : null;
                        try
                        {
                            Views.InventoryWindow.InvokeMenuItem(menuEntry);
                            await Task.Delay(50).ConfigureAwait(true);
                            var menuDeadline = DateTime.UtcNow.AddSeconds(90);
                            while (menuEntry.Command is AsyncRelayCommand { IsRunning: true } && DateTime.UtcNow < menuDeadline)
                            {
                                await Task.Delay(100).ConfigureAwait(true);
                            }
                        }
                        finally
                        {
                            _viewModel.ConfirmAsync = savedMenuConfirm;
                            menuInventory.PromptTextAsync = savedMenuPrompt;
                            menuWindow.DiagnosticSavePath = null;
                            menuWindow.DiagnosticPromptText = null;
                        }

                        menuInvoked = menuPath;
                    }

                    var menuSelected = menuInventory.SelectedNode;
                    DiagnosticsHub.Record("inventory-menu", "Inventory context menu.", new
                    {
                        invoked = menuInvoked,
                        status = menuInventory.Status,
                        selected = menuSelected?.Name,
                        selectedId = menuSelected?.TargetId,
                        selectedParentId = menuSelected?.ParentId,
                        selectedCount = menuInventory.SelectedSet.Count,
                        outfitList = menuInventory.LastOutfitListText,
                        worn = menuInventory.CurrentOutfit.Select(entry => entry.Name).ToArray(),
                        wornAttachment = menuSelected is null ? null : menuInventory.FindWornAttachment(menuSelected) is { } menuAttachment
                            ? new { id = menuAttachment.Id, flags = menuAttachment.Flags.ToString() }
                            : null,
                        headers = Views.InventoryWindow.MenuHeaders(menuWindow.BuildMenuForDiagnostics(menuFromFolderWindow)),
                    });
                    break;
                }
                case "openLibrary":
                {
                    // Opens the first Library item of assetType (21 gesture, 1 sound, 20 animation, …) from a folder whose name
                    // contains folder: items that can be looked at and not changed. Records an open-library event.
                    var libraryClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                    var libraryWindow = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    var libraryType = (int)ReadNumber(root, "assetType");
                    var libraryFolderName = ReadString(root, "folder", string.Empty);
                    var library = libraryClient.Inventory.GetSkeleton(InventorySource.Library) ?? throw new InvalidOperationException("No Library skeleton.");
                    InventoryItem? libraryItem = null;
                    foreach (var libraryFolder in library.Folders.Where(folder => folder.Name.Contains(libraryFolderName, StringComparison.OrdinalIgnoreCase)).Take(40))
                    {
                        var libraryContents = await libraryClient.Inventory.FetchFolderAsync(libraryFolder.Id, InventorySource.Library, _viewModel.SessionToken).ConfigureAwait(true);
                        libraryItem = libraryContents.Items.FirstOrDefault(item => item.AssetType == libraryType);
                        if (libraryItem is not null)
                        {
                            break;
                        }
                    }

                    if (libraryItem is null)
                    {
                        throw new InvalidOperationException("The Library has no such item in the folders looked at.");
                    }

                    await Views.InventoryItemOpener.OpenAsync(
                        libraryWindow,
                        _viewModel,
                        new InventoryItemOpenRequest(libraryItem.Id, libraryItem.Name, InventorySource.Library, libraryItem.AssetId, libraryItem.AssetType, libraryItem.InventoryType)).ConfigureAwait(true);
                    DiagnosticsHub.Record("open-library", "Library item opened.", new { libraryItem.Id, libraryItem.Name });
                    break;
                }
                case "gamepad":
                {
                    // Gamepad (JS1): injects a controller sample for durationMs (default 1000) through the real
                    // translation path. lx/ly/rx/ry in [-1, 1] with +y = stick pushed up; lt/rt in [0, 1]; buttons is a
                    // comma list of south,east,west,north,select,start,leftStick,rightStick,leftShoulder,rightShoulder,
                    // dpadUp,dpadDown,dpadLeft,dpadRight. release:true ends an injection. Records a gamepad event.
                    if (GetUiTopLevel() is not MainWindow padWindow)
                    {
                        throw new InvalidOperationException("The main window is not available.");
                    }

                    static short Stick(JsonElement element, string name, bool flip) =>
                        TryReadNumber(element, name, out var value)
                            ? (short)Math.Clamp(Math.Round((flip ? -value : value) * 32767), -32767, 32767)
                            : (short)0;
                    static short Trigger(JsonElement element, string name) =>
                        TryReadNumber(element, name, out var value) ? (short)Math.Clamp(Math.Round(value * 32767), 0, 32767) : (short)0;
                    var padButtons = GamepadButtons.None;
                    foreach (var name in ReadString(root, "buttons", string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        padButtons |= Enum.TryParse<GamepadButtons>(name, ignoreCase: true, out var parsed)
                            ? parsed
                            : throw new ArgumentException($"Unknown gamepad button '{name}'.");
                    }

                    var padDuration = TryReadNumber(root, "durationMs", out var padMs) ? padMs : 1000;
                    padWindow.InjectGamepad(
                        new GamepadSample(Stick(root, "lx", false), Stick(root, "ly", true), Stick(root, "rx", false), Stick(root, "ry", true), Trigger(root, "lt"), Trigger(root, "rt"), padButtons),
                        TimeSpan.FromMilliseconds(ReadFlag(root, "release") ? 0 : Math.Clamp(padDuration, 0, 60000)));
                    DiagnosticsHub.Record("gamepad", "Gamepad state.", padWindow.GamepadDiagnostics);
                    break;
                }
                case "gameControlBindings":
                {
                    // JS4 preferences: {settings:{...GameControlSettings JSON...}} replaces the saved Game Control
                    // preferences (camelCase, official action labels and AXIS_*/BUTTON_* names), {reset:true} restores
                    // the defaults, save:true also writes settings.json. Records gamepad-bindings with the compiled
                    // per-mode tables the next poll uses.
                    if (GetUiTopLevel() is not MainWindow bindingsWindow)
                    {
                        throw new InvalidOperationException("The main window is not available.");
                    }

                    if (ReadFlag(root, "reset"))
                    {
                        _viewModel.Settings.GameControl = new GameControlSettings();
                    }
                    else if (root.TryGetProperty("settings", out var bindingSettings) && bindingSettings.ValueKind == JsonValueKind.Object)
                    {
                        _viewModel.Settings.GameControl = bindingSettings.Deserialize<GameControlSettings>(ViewerSettings.SerializerOptions)
                            ?? throw new HttpRequestException(400, "gameControlBindings settings did not parse.");
                    }

                    if (ReadFlag(root, "save"))
                    {
                        _viewModel.Settings.Save();
                    }

                    DiagnosticsHub.Record("gamepad-bindings", "Game Control bindings.", bindingsWindow.GamepadDiagnostics);
                    break;
                }
                case "appearanceEditor":
                {
                    // AP1 appearance editor. open:true opens it ({type} selects the first worn wearable of that
                    // wearable type, {item} a worn item id); {param, value} sets one slider's weight on the selected
                    // wearable (live preview); save:true / saveAs:true (with {name}) / revert:true run the buttons;
                    // close:true closes it. Records appearance-editor with the worn list, the selection, its sections,
                    // pending edits, the last preview pass timings and {param}'s current weight.
                    if (GetUiTopLevel() is not MainWindow appearanceOwner)
                    {
                        throw new InvalidOperationException("The main window is not available.");
                    }

                    if (ReadFlag(root, "close"))
                    {
                        CloseWithoutAsking(appearanceOwner.AppearanceEditor);
                        DiagnosticsHub.Record("appearance-editor", "Appearance editor closed.", new { open = false });
                        break;
                    }

                    var editorWindow = appearanceOwner.AppearanceEditor;
                    if (ReadFlag(root, "open") || editorWindow is null)
                    {
                        int? openType = TryReadNumber(root, "type", out var typeNumber) ? (int)typeNumber : null;
                        editorWindow = appearanceOwner.OpenAppearanceEditor(openType);
                    }

                    var editor = editorWindow?.ViewModel ?? throw new InvalidOperationException("The appearance editor is not available.");
                    if (ReadFlag(root, "open") == false && TryReadNumber(root, "type", out var selectType))
                    {
                        editor.SelectType((int)selectType);
                    }

                    if (root.TryGetProperty("item", out var itemElement) && Guid.TryParse(itemElement.GetString(), out var editItem))
                    {
                        editor.SelectItem(editItem);
                    }

                    var paramSet = (bool?)null;
                    var paramId = TryReadNumber(root, "param", out var paramNumber) ? (int)paramNumber : (int?)null;
                    if (paramId is { } setId && TryReadNumber(root, "value", out var paramValue))
                    {
                        paramSet = editor.SetParam(setId, (float)paramValue);
                    }

                    if (root.TryGetProperty("name", out var nameElement) && nameElement.GetString() is { } editName)
                    {
                        editor.Name = editName;
                    }

                    // loadNumbers / saveNumbers: a path, as the buttons do after their file picker.
                    if (ReadString(root, "loadNumbers", string.Empty) is { Length: > 0 } loadNumbers)
                    {
                        await editorWindow.LoadNumbersAsync(loadNumbers).ConfigureAwait(true);
                    }

                    if (ReadString(root, "saveNumbers", string.Empty) is { Length: > 0 } saveNumbers)
                    {
                        await editorWindow.SaveNumbersAsync(saveNumbers).ConfigureAwait(true);
                    }

                    // color: "#RRGGBB" goes through the colour section's swatch hex box; male: true|false the shape sex.
                    if (root.TryGetProperty("color", out var colorElement) && colorElement.GetString() is { } colorHex
                        && editor.Sections.FirstOrDefault(section => section.IsColor) is { } colorSection)
                    {
                        colorSection.Hex = colorHex;
                    }

                    // slot + texture (UUID, "default", "none") sets a texture picker; slot + invisible toggles an alpha slot.
                    var textureSet = (bool?)null;
                    if (TryReadNumber(root, "slot", out var slotNumber))
                    {
                        var slot = (int)slotNumber;
                        if (root.TryGetProperty("texture", out var textureElement) && textureElement.GetString() is { } textureText)
                        {
                            var row = editor.Textures.FirstOrDefault(entry => entry.Slot == slot);
                            textureSet = textureText switch
                            {
                                "default" => row is not null && editor.SetTexture(slot, row.Picker.DefaultTexture),
                                "none" => editor.SetTexture(slot, Guid.Empty),
                                _ => Guid.TryParse(textureText, out var textureId) && editor.SetTexture(slot, textureId),
                            };
                        }

                        if (root.TryGetProperty("invisible", out var invisibleElement)
                            && invisibleElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            textureSet = editor.SetAlphaInvisible(slot, invisibleElement.GetBoolean());
                        }
                    }

                    if (root.TryGetProperty("male", out var maleElement)
                        && maleElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        editor.IsMale = maleElement.GetBoolean();
                    }

                    // create: a wearable type number; creates, wears and selects a new default wearable (async: read
                    // Status on a later call).
                    if (TryReadNumber(root, "create", out var createType))
                    {
                        _ = editor.CreateAsync((int)createType);
                    }

                    if (ReadFlag(root, "takeOff"))
                    {
                        _ = editor.TakeOffAsync();
                    }

                    // pickColor: an edit group whose colour section opens the colour picker; pickerHex / pickerHsl [h,s,l in 0..1] /
                    // pickerPalette (index) / pickerApplyNow drive it; pickerOk / pickerCancel close it.
                    if (root.TryGetProperty("pickColor", out var pickColorElement) && pickColorElement.GetString() is { Length: > 0 } pickGroup
                        && editor.Sections.FirstOrDefault(section => section.EditGroup == pickGroup && section.IsColor) is { } pickSection)
                    {
                        _ = editorWindow.OpenColorPickerAsync(pickSection);
                    }

                    if (editorWindow.ActiveColorPicker is { } activePicker)
                    {
                        var pickerModel = activePicker.ViewModel;
                        if (root.TryGetProperty("pickerApplyNow", out var applyNowElement) && applyNowElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            pickerModel.ApplyImmediately = applyNowElement.GetBoolean();
                        }

                        if (root.TryGetProperty("pickerHex", out var pickerHexElement) && pickerHexElement.GetString() is { } pickerHex)
                        {
                            pickerModel.Hex = pickerHex;
                        }

                        if (root.TryGetProperty("pickerHsl", out var hslElement) && hslElement.ValueKind == JsonValueKind.Array && hslElement.GetArrayLength() == 3)
                        {
                            pickerModel.SetHsl(hslElement[0].GetSingle(), hslElement[1].GetSingle(), hslElement[2].GetSingle());
                        }

                        if (TryReadNumber(root, "pickerPalette", out var paletteIndex))
                        {
                            pickerModel.SelectPalette((int)paletteIndex);
                        }

                        if (root.TryGetProperty("pickerPipette", out var pipetteElement) && pipetteElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            pickerModel.IsPipetteActive = pipetteElement.GetBoolean();
                        }

                        if (ReadFlag(root, "pickerOk"))
                        {
                            activePicker.Close(true);
                        }
                        else if (ReadFlag(root, "pickerCancel"))
                        {
                            activePicker.Close(false);
                        }
                    }

                    // texturePipette: a picker slot whose texture the next world click replaces (the row's "From world").
                    if (TryReadNumber(root, "texturePipette", out var pipetteSlot)
                        && editor.Textures.FirstOrDefault(row => row.Slot == (int)pipetteSlot) is { } pipetteRow)
                    {
                        _viewModel.BeginPipette(material =>
                        {
                            if (material is not null && material.TextureId != Guid.Empty)
                            {
                                pipetteRow.Set(material.TextureId);
                            }
                        });
                    }

                    // section: an edit group (shape_nose, skin_bodydetail, ...) to expand, which moves the customize camera.
                    if (root.TryGetProperty("section", out var sectionElement) && sectionElement.GetString() is { Length: > 0 } sectionGroup)
                    {
                        if (editor.Sections.FirstOrDefault(section => section.EditGroup == sectionGroup) is { } expand)
                        {
                            expand.IsExpanded = true;
                        }
                    }

                    if (ReadFlag(root, "revert"))
                    {
                        editor.RevertCommand.Execute(null);
                    }
                    else if (ReadFlag(root, "saveAs"))
                    {
                        editor.SaveAsCommand.Execute(null);
                    }
                    else if (ReadFlag(root, "save"))
                    {
                        editor.SaveCommand.Execute(null);
                    }

                    // hint: {param, weight, file} renders one slider thumbnail for the selected wearable now and
                    // writes it as PNG; hintStep: {param, max} clicks that row's less/more hint (a tenth of the range).
                    object? hintResult = null;
                    if (TryReadNumber(root, "hint", out var hintNumber) && editor.SelectedWearable?.Worn is { } hintWorn)
                    {
                        var hintId = (int)hintNumber;
                        var hintSection = editor.Sections.FirstOrDefault(section => section.Params.Any(row => row.Id == hintId));
                        var hintWeight = TryReadNumber(root, "weight", out var hintWeightValue) ? (float)hintWeightValue : 0f;
                        var hintStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                        var hintImage = await _viewModel.RenderParamHintImageAsync(
                            hintWorn.Type,
                            hintWorn.ItemId,
                            hintSection?.EditGroup,
                            hintId,
                            hintWeight,
                            CancellationToken.None,
                            root.TryGetProperty("hintJoint", out var hintJoint) ? hintJoint.GetString() : null);
                        string? hintPath = null;
                        if (hintImage is not null && root.TryGetProperty("file", out var hintFile) && hintFile.GetString() is { Length: > 0 } hintFileName)
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(hintFileName))!);
                            File.WriteAllBytes(hintFileName, PngEncoder.EncodeRgbaTopDown(hintImage.Width, hintImage.Height, hintImage.Rgba));
                            hintPath = hintFileName;
                            if (ReadFlag(root, "hintTextures") && _viewModel.LastAppearanceHintTextures is { } hintTextures)
                            {
                                // The texture hint's recomposed regions beside the thumbnail: <file>.region<N>.png.
                                for (var regionIndex = 0; regionIndex < hintTextures.Count; regionIndex++)
                                {
                                    var region = hintTextures[regionIndex];
                                    File.WriteAllBytes(
                                        Path.ChangeExtension(hintFileName, $".region{regionIndex}.png"),
                                        PngEncoder.EncodeRgbaTopDown(region.Width, region.Height, region.Rgba));
                                }
                            }
                        }

                        hintResult = new
                        {
                            param = hintId,
                            weight = hintWeight,
                            section = hintSection?.EditGroup,
                            rendered = hintImage is not null,
                            file = hintPath,
                            milliseconds = Math.Round(System.Diagnostics.Stopwatch.GetElapsedTime(hintStarted).TotalMilliseconds, 1),
                        };
                    }

                    if (TryReadNumber(root, "hintStep", out var hintStepNumber))
                    {
                        editor.Sections.SelectMany(section => section.Params).FirstOrDefault(row => row.Id == (int)hintStepNumber)
                            ?.StepTowardHint(ReadFlag(root, "max"));
                    }

                    // dump: a directory; writes each region the last preview composed as <region>.png (top-down RGBA).
                    string[]? dumped = null;
                    if (root.TryGetProperty("dump", out var dumpElement) && dumpElement.GetString() is { Length: > 0 } dumpDirectory)
                    {
                        Directory.CreateDirectory(dumpDirectory);
                        dumped = _viewModel.LastAppearanceComposition.Select(region =>
                        {
                            var path = Path.Combine(dumpDirectory, region.BodyRegion + ".png");
                            File.WriteAllBytes(path, PngEncoder.EncodeRgbaTopDown(region.Width, region.Height, region.Rgba));
                            return path;
                        }).ToArray();
                    }

                    var selectedWorn = editor.SelectedWearable?.Worn;
                    var edited = selectedWorn is null ? null : editor.EditedWearable(selectedWorn.ItemId);
                    var customizeViewport = _viewportAccessor();
                    var customize = customizeViewport?.LastCustomizeCamera;
                    var cameraPose = customizeViewport?.Camera?.CapturePose();
                    DiagnosticsHub.Record("appearance-editor", "Appearance editor state.", new
                    {
                        open = true,
                        wearables = editor.Wearables.Select(entry => new
                        {
                            itemId = entry.Worn.ItemId,
                            linkId = entry.Worn.LinkId,
                            type = entry.Worn.Type,
                            name = entry.Worn.Item.Name,
                            assetId = entry.Worn.Item.AssetId,
                            entry.Worn.CanModify,
                            entry.Worn.CanCopy,
                            parameters = entry.Worn.Wearable.Parameters.Count,
                        }).ToArray(),
                        selected = selectedWorn?.ItemId,
                        editor.Name,
                        sections = editor.Sections.Select(section => new { section.EditGroup, section.Title, section.IsExpanded, section.IsColor, count = section.Params.Count, hex = section.IsColor ? section.Hex : null }).ToArray(),
                        colorPicker = editorWindow.ActiveColorPicker?.ViewModel is { } pickerState
                            ? new { hex = pickerState.Hex, hue = pickerState.HueValue, saturation = pickerState.SaturationValue, luminance = pickerState.LuminanceValue, applyNow = pickerState.ApplyImmediately, changed = pickerState.IsChanged, pipette = pickerState.IsPipetteActive }
                            : null,
                        pipetteArmed = customizeViewport?.IsPipetteArmed,
                        customizeCamera = customize is { } customizeShot ? new { eye = Vector3Array(customizeShot.Eye), focus = Vector3Array(customizeShot.Focus) } : null,
                        cameraEye = cameraPose is { } customizeEyePose ? Vector3Array(customizeEyePose.Eye) : null,
                        cameraFocus = cameraPose is { } customizeFocusPose ? Vector3Array(customizeFocusPose.Focus) : null,
                        editor.IsShape,
                        editor.IsMale,
                        textures = editor.Textures.Select(row => new { row.Slot, row.Label, id = row.TextureId, row.Description, row.IsLocal, thumbnail = row.Thumbnail is { } swatch ? $"{swatch.PixelSize.Width}x{swatch.PixelSize.Height}" : null }).ToArray(),
                        textureSet,
                        editor.HasLocalTexture,
                        dumped,
                        editor.IsDirty,
                        editor.CanSave,
                        editor.CanSaveAs,
                        editor.PendingEditCount,
                        editor.IsBusy,
                        editor.Status,
                        paramSet,
                        param = paramId,
                        paramWeight = paramId is { } readId && edited is not null && edited.Parameters.TryGetValue(readId, out var weight) ? weight : (float?)null,
                        preview = _viewModel.LastAppearancePreview,
                        hint = hintResult,
                        hintPasses = editor.HintPasses,
                        hintsPosed = _viewModel.AppearanceHintsPosed,
                        hintTickVisits = _viewModel.AppearanceHintTickVisits,
                        hintQueue = new { waiting = _viewModel.RenderScene.AppearanceHints.WaitingCount, posed = _viewModel.RenderScene.AppearanceHints.HasPosed },
                        hintsRendered = customizeViewport?.AppearanceHintStats.Rendered,
                        lastHintMs = customizeViewport is { } hintViewport ? Math.Round(hintViewport.AppearanceHintStats.LastMilliseconds, 2) : (double?)null,
                        lastHintMapMs = customizeViewport is { } mapViewport ? Math.Round(mapViewport.AppearanceHintStats.LastMapMilliseconds, 3) : (double?)null,
                        lastHintReadbackFrames = customizeViewport?.LastAppearanceHintReadbackFrames,
                        hintMorphsApplied = customizeViewport?.AppearanceHintMorphsApplied,
                        hintBufferCopies = customizeViewport?.AppearanceHintBufferCopies,
                        hintTexturesUploaded = customizeViewport?.AppearanceHintTexturesUploaded,
                        hintTextureBinds = customizeViewport?.AppearanceHintTextureBinds,
                        hintOverrideBatches = customizeViewport?.LastAppearanceHintOverrideBatches,
                        hintBody = customizeViewport is { } bodyViewport
                            ? new
                            {
                                vertices = bodyViewport.LastAppearanceHintBody.Vertices,
                                slots = Enumerable.Range(0, 64).Where(slot => (bodyViewport.LastAppearanceHintBody.Slots & (1UL << slot)) != 0).ToArray(),
                            }
                            : null,
                        hintMaps = customizeViewport is { } mapStatsViewport
                            ? new { mapStatsViewport.AppearanceHintMapStats.Maps, mapStatsViewport.AppearanceHintMapStats.Slow, max = Math.Round(mapStatsViewport.AppearanceHintMapStats.MaxMilliseconds, 2) }
                            : null,
                        hintRows = editor.Sections.Where(section => section.IsExpanded).SelectMany(section => section.Params)
                            .Where(row => row.HasHints)
                            .Select(row => new { row.Id, row.Label, min = row.HintMin is not null, max = row.HintMax is not null })
                            .ToArray(),
                        composeCache = new { hits = _viewModel.AppearanceComposeCacheCounters.Hits, seeds = _viewModel.AppearanceComposeCacheCounters.Seeds, full = _viewModel.AppearanceComposeCacheCounters.Full },
                    });
                    break;
                }
                case "preferences":
                {
                    // Opens Preferences (non-modal, owned by the main window) on {tab} (header text, default the first
                    // tab); {mode} picks the Game control page's mode; close:true closes it; save:true applies it
                    // like Save. Records a preferences event with the open state.
                    if (GetUiTopLevel() is not MainWindow prefsOwner)
                    {
                        throw new InvalidOperationException("The main window is not available.");
                    }

                    var existing = prefsOwner.OwnedWindows.OfType<LibFopSLop.Avalonia.Views.PreferencesWindow>().FirstOrDefault();
                    if (ReadFlag(root, "close"))
                    {
                        existing?.Close(false);
                        DiagnosticsHub.Record("preferences", "Preferences closed.", new { open = false });
                        break;
                    }

                    if (ReadFlag(root, "save"))
                    {
                        var saved = existing?.SaveForDiagnostics() == true;
                        existing?.Close(true);
                        DiagnosticsHub.Record("preferences", "Preferences saved.", new { open = false, saved });
                        break;
                    }

                    if (existing is null)
                    {
                        existing = new LibFopSLop.Avalonia.Views.PreferencesWindow(_viewModel);
                        existing.Show(prefsOwner);
                    }

                    var tabName = ReadString(root, "tab", string.Empty);
                    var tabSelected = tabName.Length == 0 || existing.SelectTab(tabName);
                    if (TryReadNumber(root, "mode", out var prefsMode) && existing.ViewModel is { } prefsModel)
                    {
                        prefsModel.GameControl.SelectedModeIndex = (int)prefsMode;
                    }

                    if (ReadFlag(root, "dataOutput"))
                    {
                        existing.ShowDataOutput();
                    }

                    // PR1: {hideOnline, showInSearch} edit the Privacy page before a later save:true.
                    // TA1/LS4: {alertTexts} (one per line) and {confirmLinks} edit the Chat and Privacy pages.
                    var privacyModel = existing.ViewModel;
                    if (privacyModel is not null)
                    {
                        if (root.TryGetProperty("alertTexts", out _) == true)
                        {
                            privacyModel.ChatAlertText = ReadString(root, "alertTexts", string.Empty);
                        }

                        privacyModel.ConfirmWebLinks = ReadOptionalFlag(root, "confirmLinks") ?? privacyModel.ConfirmWebLinks;
                        if (root.TryGetProperty("hideOnline", out var hideOnlineElement) && hideOnlineElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            privacyModel.HideOnlineStatus = hideOnlineElement.GetBoolean();
                        }

                        if (root.TryGetProperty("showInSearch", out var showInSearchElement) && showInSearchElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            privacyModel.ShowInSearch = showInSearchElement.GetBoolean();
                        }
                    }

                    // V10: {voice:{visualizer, noiseSuppression, micVolume, voiceVolume, pttToggle, pttEnabled, agc, earLocation, input, output}}
                    // edits the Voice page before a later save:true.
                    if (privacyModel is not null && root.TryGetProperty("voice", out var voicePrefs) && voicePrefs.ValueKind == JsonValueKind.Object)
                    {
                        if (voicePrefs.TryGetProperty("visualizer", out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) privacyModel.VoiceVisualizerEnabled = v.GetBoolean();
                        if (voicePrefs.TryGetProperty("pttToggle", out v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) privacyModel.PushToTalkToggle = v.GetBoolean();
                        if (voicePrefs.TryGetProperty("pttEnabled", out v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) privacyModel.PttEnabled = v.GetBoolean();
                        if (voicePrefs.TryGetProperty("agc", out v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) privacyModel.VoiceAutomaticGainControl = v.GetBoolean();
                        if (voicePrefs.TryGetProperty("echoCancellation", out v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) privacyModel.VoiceEchoCancellation = v.GetBoolean();
                        if (TryReadNumber(voicePrefs, "noiseSuppression", out var ns)) privacyModel.NoiseSuppressionIndex = (int)ns;
                        if (TryReadNumber(voicePrefs, "micVolume", out var mv)) privacyModel.MicVolume = mv;
                        if (TryReadNumber(voicePrefs, "voiceVolume", out var vv)) privacyModel.VoiceVolume = vv;
                        if (TryReadNumber(voicePrefs, "earLocation", out var el)) privacyModel.VoiceEarLocationIndex = (int)el;
                        if (TryReadNumber(voicePrefs, "output", out var outIndex)) privacyModel.VoiceOutputIndex = (int)outIndex;
                        if (TryReadNumber(voicePrefs, "input", out var inIndex)) privacyModel.VoiceInputIndex = (int)inIndex;
                    }

                    existing.Activate();
                    DiagnosticsHub.Record("preferences", "Preferences open.", new
                    {
                        open = true,
                        tab = tabName,
                        tabSelected,
                        voice = privacyModel is null ? null : new
                        {
                            enabled = privacyModel.EnableVoiceChat,
                            volume = privacyModel.VoiceVolume,
                            micVolume = privacyModel.MicVolume,
                            noiseSuppression = privacyModel.NoiseSuppressionIndex,
                            pttEnabled = privacyModel.PttEnabled,
                            pttToggle = privacyModel.PushToTalkToggle,
                            agc = privacyModel.VoiceAutomaticGainControl,
                            echoCancellation = privacyModel.VoiceEchoCancellation,
                            visualizer = privacyModel.VoiceVisualizerEnabled,
                            earLocation = privacyModel.VoiceEarLocationIndex,
                            inputDevices = privacyModel.VoiceInputDevices,
                            outputDevices = privacyModel.VoiceOutputDevices,
                            input = privacyModel.VoiceInputIndex,
                            output = privacyModel.VoiceOutputIndex,
                        },
                        privacy = privacyModel is null ? null : new
                        {
                            hideOnline = privacyModel.HideOnlineStatus,
                            canEditOnline = privacyModel.CanEditOnlineStatus,
                            showInSearch = privacyModel.ShowInSearch,
                            canEditSearch = privacyModel.CanEditShowInSearch,
                            status = privacyModel.PrivacyStatus,
                            lookAt = privacyModel.LookAtHints,
                            limitLookAt = privacyModel.LimitLookAtTarget,
                            selectionHints = privacyModel.SelectionHints,
                        },
                    });
                    break;
                }
                case "gameControl":
                {
                    // JS4: read-only GameControlData snapshot (region gate, send count, last state, resend period);
                    // send:true|false sets the GameControlToServer preference. Records a game-control event.
                    if (GetUiTopLevel() is not MainWindow gameControlWindow || _viewModel.Client is not { } gameControlClient)
                    {
                        throw new InvalidOperationException("Not connected.");
                    }

                    if (root.TryGetProperty("send", out var sendElement)
                        && (sendElement.ValueKind == JsonValueKind.True || sendElement.ValueKind == JsonValueKind.False))
                    {
                        gameControlClient.GameControl.SendEnabled = sendElement.GetBoolean();
                    }

                    DiagnosticsHub.Record("game-control", "GameControlData state.", gameControlWindow.GameControlDiagnostics());
                    break;
                }
                case "emojiComplete":
                {
                    // Emoji autocomplete (EP2): target chat|world; text replaces the box text with the caret at the
                    // end (typing a ':code' opens the list); key down|up|left|right|home|end|pageup|pagedown|enter|escape
                    // drives the open list. Records the list state as an emoji-complete event.
                    if (GetUiTopLevel() is not MainWindow completeWindow)
                    {
                        throw new InvalidOperationException("The main window is not available.");
                    }

                    var world = ReadString(root, "target", "chat") == "world";
                    if (world)
                    {
                        _viewModel.WorldChatOpen = true;
                    }

                    var completion = world ? completeWindow.WorldChatEmojiCompletion : completeWindow.ComposerEmojiCompletion;
                    var completeBox = completeWindow.FindControl<TextBox>(world ? "WorldChatComposer" : "Composer")
                        ?? throw new InvalidOperationException("The chat box is not available.");
                    if (root.TryGetProperty("text", out _))
                    {
                        completeBox.Focus();
                        var completeText = ReadString(root, "text", string.Empty);
                        completeBox.Text = completeText;
                        completeBox.CaretIndex = completeText.Length;
                        completion.Refresh();
                    }

                    var completeKey = ReadString(root, "key", string.Empty);
                    var keyHandled = completeKey.Length > 0 && Enum.TryParse<Key>(completeKey, ignoreCase: true, out var parsedKey)
                        && completion.HandleKey(parsedKey == Key.Return ? Key.Enter : parsedKey);
                    DiagnosticsHub.Record("emoji-complete", "Emoji completion state.", new
                    {
                        target = completion.Name,
                        open = completion.IsOpen,
                        count = completion.Count,
                        selected = completion.Selected,
                        first = completion.Peek(5),
                        key = completeKey,
                        keyHandled,
                        text = completeBox.Text,
                        caret = completeBox.CaretIndex,
                    });
                    break;
                }
                case "worldDrop":
                {
                    // IN5: drops inventory rows on the world view as a real drag would. items (ids) or folder (id) pick
                    // the rows; x/y (viewport point) picks the target, or objectId (+face) / land [x,y,z] name it
                    // directly; ctrl/shift/alt are the drag modifiers; planOnly reports without dropping.
                    var dropMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    var dropInventory = dropMain.InventoryWindowInstance?.ViewModel ?? throw new InvalidOperationException("The inventory is not loaded.");
                    var dropViewport = _viewportAccessor() ?? throw new InvalidOperationException("The world view is not available.");
                    if (root.TryGetProperty("items", out var dropItems) && dropItems.ValueKind == JsonValueKind.Array)
                    {
                        var ids = dropItems.EnumerateArray().Select(value => Guid.Parse(value.GetString()!)).ToArray();
                        foreach (var id in ids)
                        {
                            await dropInventory.RevealForDiagnosticsAsync(id, isFolder: false).ConfigureAwait(true);
                        }

                        dropInventory.SelectForDiagnostics(ids);
                    }
                    else if (ReadString(root, "folder", string.Empty) is { Length: > 0 } dropFolder)
                    {
                        await dropInventory.SelectFolderForDiagnosticsAsync(Guid.Parse(dropFolder)).ConfigureAwait(true);
                    }

                    var dropRows = dropInventory.SelectionTargets();
                    var dropModifiers = new WorldDropModifiers(ReadFlag(root, "ctrl"), ReadFlag(root, "shift"), ReadFlag(root, "alt"));
                    WorldViewport.WorldInventoryDragPick? dropPick;
                    var dropEye = dropViewport.Camera?.CapturePose().Eye ?? Vector3.Zero;
                    if (ReadString(root, "objectId", string.Empty) is { Length: > 0 } dropObjectText)
                    {
                        var dropObjectId = Guid.Parse(dropObjectText);
                        var dropAt = _viewModel.RenderScene.TryGetRenderTransform(dropObjectId, out var dropTransform) ? dropTransform.Translation : Vector3.Zero;
                        dropPick = new WorldViewport.WorldInventoryDragPick(dropObjectId, root.TryGetProperty("face", out var dropFace) && dropFace.ValueKind == JsonValueKind.Number ? dropFace.GetInt32() : 0, false, false, dropAt, dropEye, KeyModifiers.None);
                    }
                    else if (root.TryGetProperty("land", out var dropLand) && dropLand.ValueKind == JsonValueKind.Array)
                    {
                        var values = dropLand.EnumerateArray().Select(value => value.GetSingle()).ToArray();
                        dropPick = new WorldViewport.WorldInventoryDragPick(Guid.Empty, -1, false, true, new Vector3(values[0], values[1], values[2]), dropEye, KeyModifiers.None);
                    }
                    else
                    {
                        dropPick = dropViewport.PickForInventoryDrop(new Point(ReadNumber(root, "x"), ReadNumber(root, "y")), KeyModifiers.None);
                    }

                    var dropTarget = dropPick is { } pickValue
                        ? dropInventory.ResolveWorldDropTarget(pickValue.ObjectId, pickValue.Face, pickValue.IsHud, pickValue.IsLand)
                        : WorldDropTarget.None;
                    var dropPlan = dropInventory.PlanWorldDrop(dropRows, dropTarget, dropModifiers);
                    if (ReadFlag(root, "planOnly") == false && dropPlan.CanDrop && dropPick is { } performed)
                    {
                        await dropInventory.DropOnWorldAsync(dropRows, dropTarget, performed.Hit, performed.Camera, dropModifiers).ConfigureAwait(true);
                    }

                    DiagnosticsHub.Record("world-drop", "Inventory drop on the world view.", new
                    {
                        pick = dropPick is { } shown ? new { objectId = shown.ObjectId, face = shown.Face, hud = shown.IsHud, land = shown.IsLand, hit = new[] { shown.Hit.X, shown.Hit.Y, shown.Hit.Z }, camera = new[] { shown.Camera.X, shown.Camera.Y, shown.Camera.Z } } : null,
                        target = new { kind = dropTarget.Kind.ToString(), avatarId = dropTarget.AvatarId, hitId = dropTarget.Object?.HitId, rootId = dropTarget.Object?.RootId, face = dropTarget.Object?.Face, canModify = dropTarget.Object?.CanModify, youOwn = dropTarget.Object?.YouOwn, attachment = dropTarget.Object?.IsAttachment },
                        acceptance = dropPlan.Acceptance.ToString(),
                        canDrop = dropPlan.CanDrop,
                        heldByRlv = dropPlan.HeldByRlv,
                        steps = dropPlan.Steps.Select(step => new { id = step.Row.Id, name = step.Row.Name, action = step.Action.ToString(), acceptance = step.Acceptance.ToString() }).ToArray(),
                        status = dropInventory.Status,
                        error = dropInventory.ErrorMessage,
                    });
                    break;
                }
                case "panelDrop":
                {
                    // Drags inventory rows over a window as the mouse would: items (ids) or folder (id) pick the rows; window
                    // (type name, default MainWindow) and person (a name in a list or chat) or control (its name) or x/y
                    // give the point; drop:true lets go. Reports the answer of the window. A gift then asks first.
                    // contents (names) drags those items out of the open contents window instead.
                    var panelMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    var panelInventory = panelMain.InventoryWindowInstance?.ViewModel ?? throw new InvalidOperationException("The inventory is not loaded.");
                    if (root.TryGetProperty("items", out var panelItems) && panelItems.ValueKind == JsonValueKind.Array)
                    {
                        var ids = panelItems.EnumerateArray().Select(value => Guid.Parse(value.GetString()!)).ToArray();
                        foreach (var id in ids)
                        {
                            await panelInventory.RevealForDiagnosticsAsync(id, isFolder: false).ConfigureAwait(true);
                        }

                        panelInventory.SelectForDiagnostics(ids);
                    }
                    else if (ReadString(root, "folder", string.Empty) is { Length: > 0 } panelFolder)
                    {
                        await panelInventory.SelectFolderForDiagnosticsAsync(Guid.Parse(panelFolder)).ConfigureAwait(true);
                    }

                    var panelType = ReadString(root, "window", nameof(MainWindow));
                    var panelWindow = (Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows
                        .LastOrDefault(open => open.GetType().Name == panelType) ?? throw new InvalidOperationException($"No {panelType} is open.");
                    Point panelPoint;
                    if (ReadString(root, "person", ReadString(root, "control", string.Empty)) is { Length: > 0 } panelName)
                    {
                        var panelControl = panelWindow.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.IsEffectivelyVisible
                            && (control.Name == panelName || AutomationProperties.GetName(control)?.Contains(panelName, StringComparison.OrdinalIgnoreCase) == true
                                || (control is TextBlock { Text: { } shownText } && shownText.Contains(panelName, StringComparison.OrdinalIgnoreCase))))
                            ?? throw new InvalidOperationException($"{panelName} is not shown in {panelType}.");
                        panelPoint = panelControl.TranslatePoint(new Point(Math.Min(8, panelControl.Bounds.Width / 2), panelControl.Bounds.Height / 2), panelWindow) ?? default;
                    }
                    else
                    {
                        panelPoint = new Point(ReadNumber(root, "x"), ReadNumber(root, "y"));
                    }

                    if (root.TryGetProperty("contents", out var contentNames) && contentNames.ValueKind == JsonValueKind.Array)
                    {
                        var names = contentNames.EnumerateArray().Select(value => value.GetString() ?? string.Empty).ToArray();
                        var contentsWindow = (Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows
                            .OfType<Views.ObjectContentsWindow>().LastOrDefault() ?? throw new InvalidOperationException("No contents window is open.");
                        contentsWindow.DragForDiagnostics(names, () =>
                        {
                            var answer = DragProbe.Send(panelWindow, panelPoint, new DataTransfer(), KeyModifiers.None, ReadFlag(root, "drop"));
                            DiagnosticsHub.Record("panel-drop", "Object contents drag over a window.", new
                            {
                                window = panelType,
                                point = panelPoint.ToString(),
                                items = Views.ObjectContentsWindow.ActiveDrag?.Items.Select(static item => item.Name).ToArray(),
                                answer = answer.ToString(),
                                dropped = ReadFlag(root, "drop"),
                            });
                        });
                        break;
                    }

                    panelInventory.ActiveDragRows = panelInventory.SelectionTargets();
                    try
                    {
                        var panelAnswer = DragProbe.Send(panelWindow, panelPoint, new DataTransfer(), KeyModifiers.None, ReadFlag(root, "drop"));
                        DiagnosticsHub.Record("panel-drop", "Inventory drag over a window.", new
                        {
                            window = panelType,
                            point = panelPoint.ToString(),
                            rows = panelInventory.ActiveDragRows.Select(static row => row.Name).ToArray(),
                            answer = panelAnswer.ToString(),
                            dropped = ReadFlag(root, "drop"),
                        });
                    }
                    finally
                    {
                        panelInventory.ActiveDragRows = null;
                    }

                    break;
                }
                case "inventoryMulti":
                {
                    // Inventory multi-selection (IN2): createProbes n makes n throwaway notecards in Notecards; select:true
                    // puts every probe in the tree's selection set; favorite true|false runs Add to / Remove from Favorites on
                    // the set; thumbnailFile (local image) opens the change-thumbnail model on the set's thumbnail targets and
                    // uploads once; readBack:true fetches each probe's thumbnail and favourite flag; purge:true purges them.
                    var multiMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    if (multiMain.InventoryWindowInstance is null)
                    {
                        multiMain.OpenInventoryWindow();
                    }

                    var multiInventory = multiMain.InventoryWindowInstance?.ViewModel ?? throw new InvalidOperationException("The inventory is not loaded.");
                    var multiClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                    if (root.TryGetProperty("createProbes", out var probeCount) && probeCount.ValueKind == JsonValueKind.Number)
                    {
                        for (var index = 0; index < Math.Clamp(probeCount.GetInt32(), 1, 10); index++)
                        {
                            var created = await multiInventory.CreateFavoriteProbeAsync().ConfigureAwait(true)
                                ?? throw new InvalidOperationException("Could not create a probe notecard.");
                            _multiProbeIds.Add(created.TargetId);
                            await Task.Delay(1100).ConfigureAwait(true);
                        }
                    }

                    if (ReadFlag(root, "createProbeFolder"))
                    {
                        _multiProbeFolderId = await multiInventory.CreateDropProbeFolderAsync().ConfigureAwait(true)
                            ?? throw new InvalidOperationException("Could not create a drop probe folder.");
                    }

                    if (root.TryGetProperty("filter", out var multiFilter) && multiFilter.ValueKind == JsonValueKind.String)
                    {
                        multiInventory.FilterText = multiFilter.GetString() ?? string.Empty;
                        await Task.Delay(300).ConfigureAwait(true);
                    }

                    if (ReadFlag(root, "selectProbeFolder") && _multiProbeFolderId is { } selectFolderId)
                    {
                        await multiInventory.SelectFolderForDiagnosticsAsync(selectFolderId).ConfigureAwait(true);
                    }

                    var candidates = new List<object>();
                    if (root.TryGetProperty("findClothing", out var clothingCount) && clothingCount.ValueKind == JsonValueKind.Number)
                    {
                        // Unworn personal clothing from the Clothing folder tree, for set Wear/Add/Take off checks.
                        var clothingFolder = multiClient.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 5)
                            ?? throw new InvalidOperationException("No Clothing folder.");
                        var contents = await multiClient.Inventory.FetchFolderAsync(clothingFolder.Id, InventorySource.Personal, 4, _viewModel.SessionToken).ConfigureAwait(true);
                        var worn = multiInventory.CurrentOutfit.Select(entry => entry.ItemId).ToHashSet();
                        foreach (var item in contents.Items.Where(item => item.AssetType == 5 && worn.Contains(item.Id) == false).Take(Math.Clamp(clothingCount.GetInt32(), 1, 6)))
                        {
                            candidates.Add(new { id = item.Id, name = item.Name, layer = item.Flags & 0xff });
                        }
                    }

                    if (root.TryGetProperty("selectItems", out var selectItems) && selectItems.ValueKind == JsonValueKind.Array)
                    {
                        var ids = selectItems.EnumerateArray().Select(value => Guid.Parse(value.GetString()!)).ToArray();
                        foreach (var id in ids)
                        {
                            await multiInventory.RevealForDiagnosticsAsync(id, isFolder: false).ConfigureAwait(true);
                        }

                        multiInventory.SelectForDiagnostics(ids);
                    }

                    if (ReadFlag(root, "select"))
                    {
                        multiInventory.SelectForDiagnostics(_multiProbeIds);
                    }

                    if (ReadString(root, "pasteFolder", string.Empty) is { Length: > 0 } pasteFolder)
                    {
                        // Selects a folder by id ("probe" = the drop probe folder) so command:"paste" in the same call lands there.
                        await multiInventory.SelectFolderForDiagnosticsAsync(pasteFolder == "probe"
                            ? _multiProbeFolderId ?? throw new InvalidOperationException("No probe folder.")
                            : Guid.Parse(pasteFolder)).ConfigureAwait(true);
                    }

                    var multiCommandName = ReadString(root, "command", string.Empty);
                    var multiCommand = multiCommandName switch
                    {
                        "wear" => multiInventory.WearSelectedCommand,
                        "add" => multiInventory.AddSelectedCommand,
                        "takeOff" => multiInventory.TakeOffSelectedCommand,
                        "copy" or "cut" => null,
                        "trash" => multiInventory.TrashSelectedCommand,
                        "purgeSelected" => multiInventory.PurgeSelectedCommand,
                        "paste" => multiInventory.PasteCommand,
                        "" => null,
                        var other => throw new InvalidOperationException($"Unknown inventoryMulti command '{other}'."),
                    };
                    if (multiCommandName == "copy")
                    {
                        multiInventory.CopyClipboardCommand.Execute(null);
                    }
                    else if (multiCommandName == "cut")
                    {
                        multiInventory.CutClipboardCommand.Execute(null);
                    }

                    if (multiCommand is not null)
                    {
                        if (multiCommand.CanExecute(null) == false)
                        {
                            throw new InvalidOperationException($"inventoryMulti command '{multiCommandName}' is not available for this selection.");
                        }

                        // autoConfirm answers the command's confirmation dialog (Move to Trash, Purge) with yes.
                        var savedConfirm = _viewModel.ConfirmAsync;
                        if (ReadFlag(root, "autoConfirm"))
                        {
                            _viewModel.ConfirmAsync = (_, _) => Task.FromResult(true);
                        }

                        try
                        {
                            multiCommand.Execute(null);
                            var commandDeadline = DateTime.UtcNow.AddSeconds(90);
                            while (multiCommand.IsRunning && DateTime.UtcNow < commandDeadline)
                            {
                                await Task.Delay(100).ConfigureAwait(true);
                            }
                        }
                        finally
                        {
                            _viewModel.ConfirmAsync = savedConfirm;
                        }
                    }


                    bool? multiDropEffect = null;
                    var multiDropTried = false;
                    if (ReadString(root, "dropInto", string.Empty) is { Length: > 0 } dropInto)
                    {
                        // IN5: drop the selection set on a folder id, or "cof" for the Current Outfit folder (wears).
                        multiDropTried = true;
                        multiDropEffect = await multiInventory.DropSelectionForDiagnosticsAsync(
                            dropInto == "cof" ? null : Guid.Parse(dropInto)).ConfigureAwait(true);
                        await Task.Delay(3000).ConfigureAwait(true);
                    }

                    if (root.TryGetProperty("favorite", out var multiFavorite) && multiFavorite.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        (multiFavorite.ValueKind == JsonValueKind.True ? multiInventory.AddFavoriteCommand : multiInventory.RemoveFavoriteCommand).Execute(null);

                        await Task.Delay(4000).ConfigureAwait(true);
                    }

                    bool? multiThumbnailResult = null;
                    int multiThumbnailTargets = 0;
                    if (root.TryGetProperty("thumbnailFile", out _))
                    {
                        var thumbnailNodes = multiInventory.ThumbnailTargets();
                        multiThumbnailTargets = thumbnailNodes.Count;
                        var multiModel = new ItemThumbnailViewModel(_viewModel, thumbnailNodes
                            .Select(node => new ThumbnailTarget(node.Id, node.IsFolder, node.Name, node.Item?.ThumbnailId))
                            .ToArray());
                        multiThumbnailResult = await multiModel.UploadFileAsync(ReadString(root, "thumbnailFile")).ConfigureAwait(true);
                    }

                    var readBacks = new List<object>();
                    if (ReadFlag(root, "readBack"))
                    {
                        foreach (var probeId in _multiProbeIds)
                        {
                            var details = await multiClient.Inventory.FetchItemDetailsAsync(probeId).ConfigureAwait(true);
                            readBacks.Add(new { id = probeId, thumbnail = details.ThumbnailId, favorite = details.Item.Favorite });
                        }
                    }

                    var rowBounds = new List<object>();
                    if (ReadFlag(root, "rowBounds") && multiMain.InventoryWindowInstance is { } boundsWindow)
                    {
                        // Screen points (physical pixels) of the probe rows and the probe folder row headers, for real-mouse drags.
                        var tree = boundsWindow.FindControl<TreeView>("InventoryTree");
                        foreach (var item in tree?.GetVisualDescendants().OfType<TreeViewItem>() ?? [])
                        {
                            if (item.DataContext is not InventoryTreeNodeViewModel node || item.IsEffectivelyVisible == false
                                || (_multiProbeIds.Contains(node.TargetId) == false && node.Id != _multiProbeFolderId))
                            {
                                continue;
                            }

                            var header = item.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name == "PART_Header") ?? (Control)item;
                            var point = header.PointToScreen(new Point(Math.Min(120, header.Bounds.Width / 2), header.Bounds.Height / 2));
                            rowBounds.Add(new { id = node.IsFolder ? node.Id : node.TargetId, folder = node.IsFolder, node.Name, x = point.X, y = point.Y });
                        }
                    }

                    var parentReadBacks = new List<object>();
                    if (ReadFlag(root, "parentReadBack"))
                    {
                        foreach (var probeId in _multiProbeIds)
                        {
                            var details = await multiClient.Inventory.FetchItemDetailsAsync(probeId).ConfigureAwait(true);
                            parentReadBacks.Add(new { id = probeId, parent = details.Item.ParentId });
                        }

                        if (_multiProbeFolderId is { } readFolderId)
                        {
                            var folderContents = await multiClient.Inventory.FetchFolderAsync(readFolderId, InventorySource.Personal, _viewModel.SessionToken).ConfigureAwait(true);
                            parentReadBacks.Add(new { id = readFolderId, parent = folderContents.Folder.ParentId, items = folderContents.Items.Count });
                        }
                    }

                    var multiSet = multiInventory.SelectedSet;
                    DiagnosticsHub.Record("inventory-multi", "Inventory multi-selection state.", new
                    {
                        dropTried = multiDropTried,
                        dropEffect = multiDropEffect,
                        probes = _multiProbeIds.ToArray(),
                        selected = multiSet.Count,
                        summary = multiInventory.SelectedSummary,
                        multiple = multiInventory.HasMultipleSelection,
                        favorites = multiSet.Count(node => node.IsFavorite),
                        canAdd = multiInventory.AddFavoriteCommand.CanExecute(null),
                        canRemove = multiInventory.RemoveFavoriteCommand.CanExecute(null),
                        trashTargets = multiInventory.TrashTargets().Count,
                        takeOffTargets = multiInventory.TakeOffTargets().Count,
                        canWear = multiInventory.WearSelectedCommand.CanExecute(null),
                        clipboard = multiInventory.ClipboardText,
                        status = multiInventory.Status,
                        worn = multiInventory.CurrentOutfit.Select(entry => entry.ItemId).ToArray(),
                        candidates,
                        probeFolder = _multiProbeFolderId,
                        trashId = multiClient.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 14)?.Id,
                        rowBounds,
                        parentReadBacks,
                        canPurge = multiInventory.PurgeSelectedCommand.CanExecute(null),
                        thumbnailTargets = multiThumbnailTargets,
                        multiThumbnailResult,
                        readBacks,
                    });
                    if (ReadFlag(root, "purge"))
                    {
                        multiInventory.SelectedNodes.Clear();
                        foreach (var probeId in _multiProbeIds)
                        {
                            await TrashInventoryItemAsync(multiClient, probeId, purge: true).ConfigureAwait(true);
                        }

                        _multiProbeIds.Clear();
                    }

                    if (ReadFlag(root, "purgeNamedProbes"))
                    {
                        // Pasted copies of probes get new ids: purge every Notecards item carrying the probe name.
                        var notecards = multiClient.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 7)
                            ?? throw new InvalidOperationException("No Notecards folder.");
                        var contents = await multiClient.Inventory.FetchFolderAsync(notecards.Id, InventorySource.Personal, _viewModel.SessionToken).ConfigureAwait(true);
                        var purged = 0;
                        foreach (var item in contents.Items.Where(item => item.Name.StartsWith("LibFopSLop favorite probe", StringComparison.Ordinal)))
                        {
                            await TrashInventoryItemAsync(multiClient, item.Id, purge: true).ConfigureAwait(true);
                            purged++;
                        }

                        // Drop-probe folders (IN4) left by an interrupted run: Trash, then purge with their contents.
                        var trashFolderId = multiClient.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 14)?.Id
                            ?? throw new InvalidOperationException("No Trash folder.");
                        var purgedFolders = 0;
                        foreach (var probeFolder in contents.Folders.Where(folder => folder.Name.StartsWith("LibFopSLop drop probe", StringComparison.Ordinal)))
                        {
                            await multiClient.Inventory.MoveFolderAsync(probeFolder.Id, trashFolderId, stamp: true, _viewModel.SessionToken).ConfigureAwait(true);
                            for (var attempt = 0; ; attempt++)
                            {
                                try
                                {
                                    await multiClient.Inventory.DeleteTrashedFolderAsync(probeFolder.Id, _viewModel.SessionToken).ConfigureAwait(true);
                                    break;
                                }
                                catch (InvalidOperationException) when (attempt < 10)
                                {
                                    // The UDP move lands a moment after it is sent.
                                    await Task.Delay(500).ConfigureAwait(true);
                                }
                            }

                            purgedFolders++;
                        }

                        if (_multiProbeFolderId is { } goneId)
                        {
                            try
                            {
                                await multiClient.Inventory.FetchFolderAsync(goneId, InventorySource.Personal, _viewModel.SessionToken).ConfigureAwait(true);
                            }
                            catch (Exception)
                            {
                                _multiProbeFolderId = null;
                            }
                        }

                        DiagnosticsHub.Record("inventory-multi-purge", "Purged named inventory probes.", new { purged, purgedFolders, probeFolderGone = _multiProbeFolderId is null });
                    }

                    break;
                }
                case "notifications":
                {
                    // Notification well (NH1): open/close the window; tab 0-3 selects System, Transactions,
                    // Invitations or Group; inject "system"|"payment"|"invitation"|"notice" adds a sample row through
                    // the same list (payment uses the official wording with amount/type/received); expand/remove take
                    // a row index on the current tab; deleteAll / collapseAll act on the current tab.
                    var history = _viewModel.Notifications;
                    var notificationsMain = GetUiTopLevel() as MainWindow;
                    if (ReadFlag(root, "open"))
                    {
                        notificationsMain?.OpenNotifications();
                    }

                    if (ReadFlag(root, "startupToast"))
                    {
                        _ = _viewModel.ShowStartupToastNowAsync();
                    }

                    if (root.TryGetProperty("tab", out var tabValue) && tabValue.ValueKind == JsonValueKind.Number)
                    {
                        history.SelectedTabIndex = tabValue.GetInt32();
                    }

                    if (root.TryGetProperty("inject", out var injectValue) && injectValue.ValueKind == JsonValueKind.String)
                    {
                        var now = DateTimeOffset.UtcNow;
                        var sampleGroup = Guid.Parse("6f9b2c1e-0d7a-4e8b-9a51-2c3d4e5f6a7b");
                        switch (injectValue.GetString())
                        {
                            case "system":
                                history.Add(new NotificationHistoryEntry(NotificationHistoryTab.System, "SystemMessageTip", "Second Life",
                                    root.TryGetProperty("message", out var systemText) ? systemText.GetString() ?? string.Empty : "Diagnostics system notification.",
                                    string.Empty, now, isCaution: ReadFlag(root, "caution")));
                                break;
                            case "payment":
                            {
                                var received = ReadFlag(root, "received");
                                var party = Guid.Parse("11111111-2222-3333-4444-555555555555");
                                var amount = root.TryGetProperty("amount", out var amountValue) && amountValue.ValueKind == JsonValueKind.Number ? amountValue.GetInt32() : 10;
                                var type = root.TryGetProperty("type", out var typeValue) && typeValue.ValueKind == JsonValueKind.Number ? typeValue.GetInt32() : 5001;
                                var transaction = new MoneyTransaction(type, received ? party : _viewModel.SelfId, false, received ? _viewModel.SelfId : party, false, amount,
                                    root.TryGetProperty("description", out var descriptionValue) ? descriptionValue.GetString() ?? string.Empty : "Payment");
                                var payment = NotificationHistoryViewModel.DescribePayment(transaction, ReadFlag(root, "failed") == false, _viewModel.SelfId, "Diagnostics Resident", false)
                                    ?? throw new InvalidOperationException("Not a payment.");
                                history.Add(new NotificationHistoryEntry(NotificationHistoryTab.Transactions, payment.NotificationName,
                                    received ? "Payment received" : "Payment sent", payment.Message, "Diagnostics Resident", now)
                                {
                                    PartyId = payment.PartyId,
                                });
                                break;
                            }
                            case "invitation":
                                history.Add(new NotificationHistoryEntry(NotificationHistoryTab.GroupInvitations, "JoinGroup", "Diagnostics group",
                                    "Come and join the diagnostics group.", "Diagnostics Resident", now)
                                {
                                    Invitation = new GroupInvitationEvent(sampleGroup, Guid.NewGuid(), Guid.Empty, "Diagnostics Resident", "Come and join the diagnostics group.",
                                        root.TryGetProperty("fee", out var feeValue) && feeValue.ValueKind == JsonValueKind.Number ? feeValue.GetInt32() : 0),
                                    GroupId = sampleGroup,
                                    GroupName = "Diagnostics group",
                                });
                                break;
                            case "notice":
                                history.Add(new NotificationHistoryEntry(NotificationHistoryTab.GroupNotices, "GroupNotice", "Diagnostics notice",
                                    "A group notice body that is long enough to wrap onto a second line when the row is collapsed, so expanding it shows the rest of the text.",
                                    "Diagnostics Resident, Diagnostics group", now)
                                {
                                    Notice = new GroupNoticeEvent(sampleGroup, "Diagnostics Resident", "Diagnostics notice", "Body", ReadFlag(root, "attachment"))
                                    {
                                        AttachmentTransactionId = ReadFlag(root, "attachment") ? Guid.NewGuid() : Guid.Empty,
                                        AttachmentName = "Sample notecard",
                                    },
                                    GroupId = sampleGroup,
                                    GroupName = "Diagnostics group",
                                });
                                break;
                            case "offer":
                            {
                                // A sample offer toast (NH2): the choice made later lands in lastOfferChoice.
                                var sampleOffer = new PendingOffer("UserGiveItem", "Inventory offer", "Diagnostics Resident offers you an item",
                                    ReadString(root, "message", "Diagnostics sample offer."), "Asset type 7.", choice =>
                                    {
                                        _lastOfferChoice = choice.ToString();
                                        return Task.CompletedTask;
                                    })
                                {
                                    AcceptLabel = "Accept into inventory",
                                    ShowBlock = ReadFlag(root, "block"),
                                };
                                _lastOfferChoice = null;
                                notificationsMain?.ShowOfferToast(sampleOffer);
                                break;
                            }
                            default:
                                throw new InvalidOperationException("inject must be system, payment, invitation, notice or offer.");
                        }
                    }

                    var currentList = history.ListFor((NotificationHistoryTab)history.SelectedTabIndex);
                    if (root.TryGetProperty("expand", out var expandValue) && expandValue.ValueKind == JsonValueKind.Number
                        && expandValue.GetInt32() is var expandIndex && expandIndex >= 0 && expandIndex < currentList.Count)
                    {
                        history.ToggleCommand.Execute(currentList[expandIndex]);
                    }

                    if (root.TryGetProperty("remove", out var removeValue) && removeValue.ValueKind == JsonValueKind.Number
                        && removeValue.GetInt32() is var removeIndex && removeIndex >= 0 && removeIndex < currentList.Count)
                    {
                        history.Remove(currentList[removeIndex]);
                    }

                    if (ReadFlag(root, "collapseAll"))
                    {
                        history.CollapseAllOnCurrentTab();
                    }

                    // toastClose: index of an open offer toast to close unanswered; toastAnswer + choice answers one;
                    // offerAnswer + choice answers a stored offer row on the current tab.
                    static OfferChoice ReadChoice(JsonElement element) => Enum.Parse<OfferChoice>(ReadString(element, "choice", "Accept"), ignoreCase: true);
                    var toasts = notificationsMain?.OfferToasts ?? [];
                    if (root.TryGetProperty("toastClose", out var toastCloseValue) && toastCloseValue.ValueKind == JsonValueKind.Number
                        && toastCloseValue.GetInt32() is var toastCloseIndex && toastCloseIndex >= 0 && toastCloseIndex < toasts.Count)
                    {
                        toasts[toastCloseIndex].Close();
                    }

                    if (root.TryGetProperty("toastAnswer", out var toastAnswerValue) && toastAnswerValue.ValueKind == JsonValueKind.Number
                        && toastAnswerValue.GetInt32() is var toastAnswerIndex && toastAnswerIndex >= 0 && toastAnswerIndex < toasts.Count
                        && toasts[toastAnswerIndex].Offer is { } toastOffer)
                    {
                        await toastOffer.RespondAsync(ReadChoice(root)).ConfigureAwait(true);
                    }

                    if (root.TryGetProperty("offerAnswer", out var offerAnswerValue) && offerAnswerValue.ValueKind == JsonValueKind.Number
                        && offerAnswerValue.GetInt32() is var offerAnswerIndex && offerAnswerIndex >= 0 && offerAnswerIndex < currentList.Count
                        && currentList[offerAnswerIndex].Offer is { } rowOffer)
                    {
                        await rowOffer.RespondAsync(ReadChoice(root)).ConfigureAwait(true);
                    }

                    await Task.Delay(100).ConfigureAwait(true);

                    if (ReadFlag(root, "deleteAll"))
                    {
                        history.DeleteAllOnCurrentTab();
                    }

                    if (ReadFlag(root, "close"))
                    {
                        notificationsMain?.NotificationsWindowInstance?.Close();
                    }

                    static object Rows(IEnumerable<NotificationHistoryEntry> entries) => entries
                        .Select(entry => new { entry.NotificationName, entry.Title, entry.Message, entry.Sender, entry.IsExpanded, entry.IsCaution, entry.CanJoin, entry.HasAttachment, entry.IsOffer })
                        .ToArray();
                    DiagnosticsHub.Record("notifications", "Notification well state.", new
                    {
                        history.SelectedTabIndex,
                        titles = new[] { history.SystemTitle, history.TransactionsTitle, history.GroupInvitationsTitle, history.GroupNoticesTitle },
                        history.MenuTitle,
                        open = notificationsMain?.NotificationsWindowInstance is not null,
                        system = Rows(history.System),
                        transactions = Rows(history.Transactions),
                        invitations = Rows(history.GroupInvitations),
                        notices = Rows(history.GroupNotices),
                        toasts = (notificationsMain?.OfferToasts ?? []).Select(toast => new { toast.Title, heading = toast.Offer?.Heading, answered = toast.Offer?.IsAnswered }).ToArray(),
                        lastOfferChoice = _lastOfferChoice,
                        startupToast = _viewModel.IsStartupToastVisible,
                    });
                    break;
                }
                case "inventoryFolderView":
                {
                    // Single-folder inventory (IS2). See docs/viewer.md for the fields.
                    var folderMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    if (ReadFlag(root, "open") || folderMain.InventoryWindowInstance is null)
                    {
                        folderMain.OpenInventoryWindow();
                    }

                    var folderWindow = folderMain.InventoryWindowInstance ?? throw new InvalidOperationException("The inventory window did not open.");
                    var folderInventory = folderWindow.ViewModel ?? throw new InvalidOperationException("The inventory is not loaded.");
                    var folderSettings = new InventorySettingsViewModel(_viewModel, folderInventory);
                    if (root.TryGetProperty("multi", out var multiValue) && multiValue.ValueKind == JsonValueKind.Number)
                    {
                        folderSettings.MultiFolderDoubleClickIndex = multiValue.GetInt32();
                    }

                    if (root.TryGetProperty("single", out var singleValue) && singleValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        folderSettings.SingleFolderDoubleClickIndex = singleValue.ValueKind == JsonValueKind.True ? 1 : 0;
                    }

                    if (root.TryGetProperty("findOriginalWindow", out var findValue) && findValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        folderSettings.FindOriginalIndex = findValue.ValueKind == JsonValueKind.True ? 1 : 0;
                    }

                    if (root.TryGetProperty("item", out _))
                    {
                        await folderInventory.RevealForDiagnosticsAsync(Guid.Parse(ReadString(root, "item")), ReadFlag(root, "folder")).ConfigureAwait(true);
                    }

                    var wantMode = ReadString(root, "mode", string.Empty);
                    if (ReadFlag(root, "toggle")
                        || (wantMode == "single" && folderInventory.IsSingleFolderMode == false)
                        || (wantMode == "multi" && folderInventory.IsSingleFolderMode))
                    {
                        folderWindow.ToggleViewMode();
                    }

                    // window: index into the open folder windows; otherwise the main window's single-folder view.
                    var windowIndex = root.TryGetProperty("window", out var windowValue) && windowValue.ValueKind == JsonValueKind.Number ? windowValue.GetInt32() : -1;
                    var targetPanel = windowIndex >= 0 && windowIndex < folderWindow.FolderWindows.Count
                        ? folderWindow.FolderWindows[windowIndex].FolderPanel
                        : folderWindow.MainFolderView;
                    var targetView = targetPanel.DataContext as InventoryFolderViewModel;
                    var folderSettle = System.Diagnostics.Stopwatch.StartNew();
                    // viewMode: list | gallery | combination (IS3).
                    if (targetView is not null && ReadString(root, "viewMode", string.Empty) is { Length: > 0 } viewModeName
                        && Enum.TryParse<InventoryFolderViewMode>(viewModeName, ignoreCase: true, out var viewMode))
                    {
                        targetView.ViewMode = viewMode;
                    }

                    if (root.TryGetProperty("navigate", out _) && targetView is not null
                        && folderInventory.FindFolderById(Guid.Parse(ReadString(root, "navigate"))) is { } navigateFolder)
                    {
                        targetView.Navigate(navigateFolder);
                    }

                    if (targetView is not null)
                    {
                        if (ReadFlag(root, "back"))
                        {
                            targetView.GoBack();
                        }

                        if (ReadFlag(root, "forward"))
                        {
                            targetView.GoForward();
                        }

                        if (ReadFlag(root, "up"))
                        {
                            targetView.GoUp();
                        }
                    }

                    if (root.TryGetProperty("selectRow", out _) && targetView?.Folder is { } selectFolder
                        && await folderInventory.FindRowAsync(selectFolder, Guid.Parse(ReadString(root, "selectRow"))).ConfigureAwait(true) is { } selectRow)
                    {
                        targetPanel.SelectRow(selectRow);
                    }

                    // selectName: the first row of the shown folder with this name (the gallery scrolls a tile into view).
                    if (ReadString(root, "selectName", string.Empty) is { Length: > 0 } selectName && targetView is not null)
                    {
                        targetView.FlushRowChanges();
                        if (targetView.Rows.FirstOrDefault(row => string.Equals(row.Name, selectName, StringComparison.Ordinal)) is { } namedRow)
                        {
                            targetPanel.SelectRow(namedRow);
                            // openName-style activation: a folder opens in this view (or as the double-click setting says).
                            if (ReadFlag(root, "activate"))
                            {
                                await folderWindow.ActivateFolderRowAsync(targetView, namedRow).ConfigureAwait(true);
                            }
                        }
                    }

                    if (root.TryGetProperty("doubleClick", out _))
                    {
                        var clickId = Guid.Parse(ReadString(root, "doubleClick"));
                        if (folderInventory.IsSingleFolderMode || windowIndex >= 0)
                        {
                            if (targetView?.Folder is { } clickFolder
                                && await folderInventory.FindRowAsync(clickFolder, clickId).ConfigureAwait(true) is { } clickRow)
                            {
                                targetPanel.SelectRow(clickRow);
                                await folderWindow.ActivateFolderRowAsync(targetView, clickRow).ConfigureAwait(true);
                            }
                        }
                        else if (folderInventory.FindFolderById(clickId) is { } treeFolder
                                 && folderInventory.HandleFolderDoubleClick(treeFolder, view: null) == false)
                        {
                            treeFolder.IsExpanded = !treeFolder.IsExpanded;
                        }
                    }

                    if (root.TryGetProperty("openWindow", out _)
                        && folderInventory.FindFolderById(Guid.Parse(ReadString(root, "openWindow"))) is { } windowFolder)
                    {
                        folderInventory.RequestFolderWindow(windowFolder, Guid.Empty);
                    }

                    if (ReadFlag(root, "findOriginal") && folderInventory.SelectedNode is { IsLink: true } linkRow)
                    {
                        await folderInventory.FindOriginalAsync(linkRow).ConfigureAwait(true);
                    }

                    if (ReadFlag(root, "closeWindows"))
                    {
                        foreach (var openFolderWindow in folderWindow.FolderWindows.ToArray())
                        {
                            openFolderWindow.Close();
                        }
                    }

                    // uiSettleMs: the requested change through layout and the next render pass (container realization cost).
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    var folderSettleMs = folderSettle.Elapsed.TotalMilliseconds;

                    // Let a folder load and a requested window open before reporting.
                    await Task.Delay(ReadFlag(root, "noWait") ? 0 : 400).ConfigureAwait(true);
                    static object? DescribeFolderView(InventoryFolderViewModel? view, LibFopSLop.Avalonia.Views.InventoryFolderPanel panel) => view is null ? null : new
                    {
                        viewMode = view.ViewMode.ToString(),
                        view.ShowsList,
                        view.ShowsGallery,
                        listRows = view.ListRows.Count,
                        tiles = view.GalleryTiles.Count,
                        tileNames = view.GalleryTiles.Take(40).Select(tile => tile.Node.Name).ToArray(),
                        tilesOnScreen = view.GalleryTiles.Count(tile => tile.IsOnScreen),
                        thumbnailsShown = view.GalleryTiles.Count(tile => tile.Thumbnail is not null),
                        thumbnailLoads = view.GalleryTiles.Sum(tile => tile.Loads),
                        galleryColumns = view.GalleryColumns,
                        galleryRows = view.GalleryRows.Count,
                        selectedTiles = panel.SelectedTiles.Select(tile => tile.Node.Name).ToArray(),
                        folderId = view.FolderId,
                        title = view.Title,
                        path = view.PathText,
                        loaded = view.Folder?.IsLoaded,
                        rows = view.Rows.Count,
                        visibleRows = view.Rows.Count(row => row.IsVisible),
                        names = view.Rows.Take(40).Select(row => row.Name).ToArray(),
                        selected = panel.SelectedRow?.Name,
                        view.CanGoBack,
                        view.CanGoForward,
                        view.CanGoUp,
                        backward = view.Navigation.Backward,
                        forward = view.Navigation.Forward,
                    };

                    var folderSelected = folderInventory.SelectedNode;
                    DiagnosticsHub.Record("inventory-folder-view", "Inventory folder view.", new
                    {
                        singleFolderMode = folderInventory.IsSingleFolderMode,
                        uiSettleMs = Math.Round(folderSettleMs, 2),
                        main = DescribeFolderView(folderWindow.MainFolderView.DataContext as InventoryFolderViewModel, folderWindow.MainFolderView),
                        windows = folderWindow.FolderWindows.Select(window => DescribeFolderView(window.View, window.FolderPanel)).ToArray(),
                        selected = folderSelected is null ? null : new { folderSelected.Name, id = folderSelected.IsFolder ? folderSelected.Id : folderSelected.TargetId, folderSelected.IsFolder, expanded = folderSelected.IsExpanded },
                        selectedCount = folderInventory.SelectedSet.Count,
                        settings = new { folderSettings.MultiFolderDoubleClickIndex, folderSettings.SingleFolderDoubleClickIndex, folderSettings.FindOriginalIndex },
                        status = folderInventory.Status,
                    });
                    break;
                }
                case "inventorySearch":
                {
                    // The inventory window's Search tab (QL19): {text?, kind?, age?, order?, trash?, favorites?} set the fields,
                    // {deep?: text|landmarks} starts a search that reads the items, deep:report only reports,
                    // {reveal?: row} selects one in the folder tree. Reports the status line and the first rows.
                    var searchMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    searchMain.OpenInventoryWindow();
                    var searchWindow = searchMain.InventoryWindowInstance ?? throw new InvalidOperationException("The inventory window did not open.");
                    var searchInventory = searchWindow.ViewModel ?? throw new InvalidOperationException("The inventory is not loaded.");
                    searchWindow.ShowSearch();
                    searchInventory.SearchText = ReadString(root, "text", searchInventory.SearchText);
                    searchInventory.SearchKindIndex = root.TryGetProperty("kind", out var searchKind) ? searchKind.GetInt32() : searchInventory.SearchKindIndex;
                    searchInventory.SearchAgeIndex = root.TryGetProperty("age", out var searchAge) ? searchAge.GetInt32() : searchInventory.SearchAgeIndex;
                    searchInventory.SearchOrderIndex = root.TryGetProperty("order", out var searchOrder) ? searchOrder.GetInt32() : searchInventory.SearchOrderIndex;
                    searchInventory.SearchFieldIndex = root.TryGetProperty("field", out var searchField) ? searchField.GetInt32() : searchInventory.SearchFieldIndex;
                    searchInventory.SearchRightsIndex = root.TryGetProperty("rights", out var searchRights) ? searchRights.GetInt32() : searchInventory.SearchRightsIndex;
                    searchInventory.SearchOriginIndex = root.TryGetProperty("origin", out var searchOrigin) ? searchOrigin.GetInt32() : searchInventory.SearchOriginIndex;
                    if (ReadString(root, "save", string.Empty) is { Length: > 0 } saveSearch)
                    {
                        searchInventory.SaveSearch(saveSearch);
                    }

                    if (ReadString(root, "forget", string.Empty) is { Length: > 0 } forgetSearch)
                    {
                        searchInventory.DeleteSearch(forgetSearch);
                    }

                    if (ReadString(root, "use", string.Empty) is { Length: > 0 } useSearch)
                    {
                        searchInventory.UseSearch(searchInventory.SavedSearches.First(saved => saved.Name == useSearch));
                    }

                    searchInventory.SearchesTrash = ReadOptionalFlag(root, "trash") ?? searchInventory.SearchesTrash;
                    searchInventory.SearchesFavorites = ReadOptionalFlag(root, "favorites") ?? searchInventory.SearchesFavorites;
                    var searchClock = System.Diagnostics.Stopwatch.StartNew();
                    switch (ReadString(root, "deep", string.Empty))
                    {
                        case "":
                            searchInventory.RunSearch();
                            break;
                        case "text":
                            _ = searchInventory.SearchInsideAsync();
                            break;
                        case "landmarks":
                            _ = searchInventory.FindDeadLandmarksAsync();
                            break;
                        case "links":
                            _ = searchInventory.FindBrokenLinksAsync();
                            break;
                        case "folders":
                            _ = searchInventory.FindEmptyFoldersAsync();
                            break;
                        case "copies":
                            searchInventory.FindCopies();
                            break;
                        // "report": the rows as they are
                    }

                    var searchTime = searchClock.Elapsed.TotalMilliseconds;
                    string? searchSelected = null;
                    if (root.TryGetProperty("reveal", out var searchReveal))
                    {
                        searchInventory.SelectedSearchRow = searchInventory.SearchRows[searchReveal.GetInt32()];
                        searchSelected = await searchInventory.SelectSearchRowAsync(searchInventory.SelectedSearchRow).ConfigureAwait(true)
                            ? searchInventory.SelectedNode?.Name
                            : "not found";
                    }

                    DiagnosticsHub.Record("inventory-search", "Inventory search.", new
                    {
                        status = searchInventory.SearchStatus,
                        text = searchInventory.SearchText,
                        field = searchInventory.SearchFieldIndex,
                        rights = searchInventory.SearchRightsIndex,
                        saved = searchInventory.SavedSearches.Select(static saved => saved.Name),
                        milliseconds = Math.Round(searchTime, 1),
                        selected = searchSelected,
                        rows = searchInventory.SearchRows.Take(20).Select(row => new { row.Name, id = row.IsFolder ? row.Id : row.TargetId, isFolder = row.IsFolder, row.Description, note = row.SearchNote, folder = row.FolderPathText, created = row.CreatedText, row.KindText, row.IsWorn }),
                    });
                    break;
                }
                case "inventoryFavorite":
                {
                    // Inventory favourites (IS1): open:true opens the inventory; createProbe:true makes a throwaway
                    // notecard in the Notecards folder and selects it; item (id, folder:true for a folder) selects a
                    // row; favorite true|false runs Add to / Remove from Favorites on the selected row; collapse:true
                    // collapses its folder (for the hollow star); useStar/hollowStar/colorText booleans and
                    // attachBehavior 0|1 set Inventory settings; openSettings:true opens that window; purge:true
                    // trashes and purges the probe notecard.
                    var favoriteMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    if (ReadFlag(root, "open") || favoriteMain.InventoryWindowInstance is null)
                    {
                        favoriteMain.OpenInventoryWindow();
                    }

                    var favoriteWindow = favoriteMain.InventoryWindowInstance ?? throw new InvalidOperationException("The inventory window did not open.");
                    var favoriteInventory = favoriteWindow.ViewModel ?? throw new InvalidOperationException("The inventory is not loaded.");
                    if (ReadFlag(root, "createProbe"))
                    {
                        var favoriteProbe = await favoriteInventory.CreateFavoriteProbeAsync().ConfigureAwait(true)
                            ?? throw new InvalidOperationException("Could not create the probe notecard.");
                        _favoriteProbeId = favoriteProbe.TargetId;
                    }

                    if (root.TryGetProperty("item", out _))
                    {
                        await favoriteInventory.RevealForDiagnosticsAsync(Guid.Parse(ReadString(root, "item")), ReadFlag(root, "folder")).ConfigureAwait(true);
                    }

                    var settingsModel = new InventorySettingsViewModel(_viewModel, favoriteInventory);
                    if (root.TryGetProperty("useStar", out var useStar) && useStar.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        settingsModel.FavoritesUseStar = useStar.ValueKind == JsonValueKind.True;
                    }

                    if (root.TryGetProperty("hollowStar", out var hollowStar) && hollowStar.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        settingsModel.FavoritesUseHollowStar = hollowStar.ValueKind == JsonValueKind.True;
                    }

                    if (root.TryGetProperty("colorText", out var colorText) && colorText.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        settingsModel.FavoritesColorText = colorText.ValueKind == JsonValueKind.True;
                    }

                    if (root.TryGetProperty("attachBehavior", out var attachBehavior) && attachBehavior.ValueKind == JsonValueKind.Number)
                    {
                        settingsModel.AttachmentBehaviorIndex = attachBehavior.GetInt32();
                    }

                    if (ReadFlag(root, "openSettings"))
                    {
                        favoriteWindow.OpenSettingsWindow();
                    }

                    bool? favoriteResult = null;
                    if (root.TryGetProperty("favorite", out var favoriteValue)
                        && favoriteValue.ValueKind is JsonValueKind.True or JsonValueKind.False
                        && favoriteInventory.SelectedNode is { } favoriteTarget)
                    {
                        favoriteResult = await favoriteInventory.SetFavoriteAsync(favoriteTarget, favoriteValue.ValueKind == JsonValueKind.True).ConfigureAwait(true);
                    }

                    var selected = favoriteInventory.SelectedNode;
                    if (ReadFlag(root, "collapse") && selected?.ParentFolder is { } collapseFolder)
                    {
                        collapseFolder.IsExpanded = false;
                    }

                    var parentFolder = selected?.ParentFolder;
                    var purgeProbe = ReadFlag(root, "purge") ? _favoriteProbeId : null;
                    DiagnosticsHub.Record("inventory-favorite-state", "Inventory favourite state.", new
                    {
                        favoriteResult,
                        selected = selected is null ? null : new
                        {
                            id = selected.IsFolder ? selected.Id : selected.TargetId,
                            name = selected.Name,
                            isFavorite = selected.IsFavorite,
                            mark = selected.FavoriteMark,
                            highlighted = selected.IsFavoriteHighlighted,
                            canAdd = InventoryViewModel.CanSetFavorite(selected, true),
                            canRemove = InventoryViewModel.CanSetFavorite(selected, false),
                        },
                        parent = parentFolder is null ? null : new
                        {
                            id = parentFolder.Id,
                            name = parentFolder.Name,
                            hasFavorites = parentFolder.HasFavorites,
                            expanded = parentFolder.IsExpanded,
                            mark = parentFolder.FavoriteMark,
                        },
                        settings = new
                        {
                            settingsModel.FavoritesUseStar,
                            settingsModel.FavoritesUseHollowStar,
                            settingsModel.FavoritesColorText,
                            settingsModel.AttachmentBehaviorIndex,
                        },
                        settingsOpen = favoriteWindow.SettingsWindow is not null,
                        purged = purgeProbe,
                    });
                    if (purgeProbe is { } favoritePurgeId)
                    {
                        _favoriteProbeId = null;
                        var favoriteClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                        await TrashInventoryItemAsync(favoriteClient, favoritePurgeId, purge: true).ConfigureAwait(true);
                    }

                    break;
                }
                case "buildGrid":
                {
                    // Build grid (BG1): resolution, drawSize, opacity (numbers), subUnit (bool) and mode
                    // (world|local|reference) set the saved grid options; useSelection:true runs Use selection for
                    // grid (Shift+G); openOptions/closeOptions show or close Grid Options. Drive a drag with
                    // `manipulator` + `press`/`move`/`release` and read the frame, snap regime and guides here.
                    var gridWindow = GetUiTopLevel() as MainWindow;
                    if (root.TryGetProperty("resolution", out var gridResolution) && gridResolution.ValueKind == JsonValueKind.Number)
                    {
                        _viewModel.GridResolution = gridResolution.GetSingle();
                    }

                    if (root.TryGetProperty("drawSize", out var gridDrawSize) && gridDrawSize.ValueKind == JsonValueKind.Number)
                    {
                        _viewModel.GridDrawSize = gridDrawSize.GetSingle();
                    }

                    if (root.TryGetProperty("opacity", out var gridOpacity) && gridOpacity.ValueKind == JsonValueKind.Number)
                    {
                        _viewModel.GridOpacity = gridOpacity.GetSingle();
                    }

                    if (root.TryGetProperty("subUnit", out var gridSubUnit) && gridSubUnit.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        _viewModel.GridSubUnit = gridSubUnit.ValueKind == JsonValueKind.True;
                    }

                    if (root.TryGetProperty("stretchTextures", out var stretchTextures) && stretchTextures.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        _viewModel.StretchTextures = stretchTextures.ValueKind == JsonValueKind.True;
                    }

                    if (root.TryGetProperty("bothSides", out var bothSides) && bothSides.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        _viewModel.StretchBothSides = bothSides.ValueKind == JsonValueKind.True;
                    }

                    if (root.TryGetProperty("mode", out _))
                    {
                        _viewModel.GridModeIndex = ReadString(root, "mode").ToLowerInvariant() switch
                        {
                            "local" => 1,
                            "reference" or "ref" => 2,
                            _ => 0,
                        };
                    }

                    bool? usedSelection = null;
                    if (ReadFlag(root, "useSelection"))
                    {
                        usedSelection = gridWindow?.UseSelectionForGrid() ?? false;
                    }

                    if (ReadFlag(root, "openOptions"))
                    {
                        gridWindow?.OpenGridOptions();
                    }

                    if (ReadFlag(root, "closeOptions"))
                    {
                        gridWindow?.GridOptions?.Close();
                    }

                    var gridViewport = _viewportAccessor() ?? throw new InvalidOperationException("The 3D viewport is not available.");
                    DiagnosticsHub.Record("build-grid", "Build grid state.", new
                    {
                        usedSelection,
                        optionsOpen = gridWindow?.GridOptions is not null,
                        grid = gridViewport.DescribeBuildGrid(),
                    });
                    break;
                }
                case "scriptEditor":
                {
                    // Script editor (SE1). See docs/viewer.md for the fields.
                    var scriptClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                    var scriptMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    if (ReadFlag(root, "purgeStaleProbes"))
                    {
                        // Probe scripts a failed run left in the inventory root (named "LibFopSLop script probe HHmmss").
                        var staleRoot = scriptClient.Inventory.GetSkeleton()?.RootId ?? throw new InvalidOperationException("No inventory skeleton.");
                        var staleContents = await scriptClient.Inventory.FetchFolderAsync(staleRoot).ConfigureAwait(true);
                        var stale = staleContents.Items.Where(entry => entry.Name.StartsWith("LibFopSLop script probe ", StringComparison.Ordinal) && entry.Id != _scriptProbeId).ToArray();
                        foreach (var staleItem in stale)
                        {
                            await TrashInventoryItemAsync(scriptClient, staleItem.Id, purge: true).ConfigureAwait(true);
                        }

                        DiagnosticsHub.Record("script-editor-probes", "Stale script probes purged.", new { purged = stale.Select(entry => new { entry.Id, entry.Name }).ToArray() });
                    }

                    if (ReadFlag(root, "createProbe"))
                    {
                        var skeleton = scriptClient.Inventory.GetSkeleton() ?? throw new InvalidOperationException("No inventory skeleton.");
                        var stamp = DateTimeOffset.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                        var scriptProbe = await scriptClient.Inventory.CreateScriptAsync(skeleton.RootId, $"LibFopSLop script probe {stamp}").ConfigureAwait(true);
                        _scriptProbeId = scriptProbe.Id;
                        _scriptEditorWindow?.CloseWithoutAsking(discardDraft: true);
                        _scriptEditorWindow = new LibFopSLop.Avalonia.Views.EditorWindow(_viewModel, scriptProbe.Id, scriptProbe.Name, EditorKind.Script, InventorySource.Personal);
                        _scriptEditorWindow.Show(scriptMain);
                        await Task.Delay(2500).ConfigureAwait(true);
                    }

                    if (root.TryGetProperty("item", out _))
                    {
                        _scriptEditorWindow?.CloseWithoutAsking(discardDraft: true);
                        var scriptItem = Guid.Parse(ReadString(root, "item"));
                        _scriptEditorWindow = new LibFopSLop.Avalonia.Views.EditorWindow(_viewModel, scriptItem, ReadString(root, "name", scriptItem.ToString()), EditorKind.Script, InventorySource.Personal);
                        _scriptEditorWindow.Show(scriptMain);
                        await Task.Delay(2500).ConfigureAwait(true);
                    }

                    // object (id): in-object editing (SE2). createObjectScript:true adds a running script to it first; the
                    // script row is then opened through the real contents window (objectItem picks a row by item id).
                    if (root.TryGetProperty("object", out _))
                    {
                        var liveObjectId = Guid.Parse(ReadString(root, "object"));
                        if (ReadFlag(root, "createObjectScript"))
                        {
                            await scriptClient.Objects.CreateScriptAsync(liveObjectId, "LibFopSLop live script", enabled: true).ConfigureAwait(true);
                            await Task.Delay(1000).ConfigureAwait(true);
                        }

                        var contents = new LibFopSLop.Avalonia.Views.ObjectContentsWindow(_viewModel, liveObjectId, ReadString(root, "objectName", "Object"));
                        contents.Show(scriptMain);
                        var contentsModel = (ObjectContentsViewModel)contents.DataContext!;
                        await contentsModel.LoadAsync().ConfigureAwait(true);
                        var wantItem = root.TryGetProperty("objectItem", out _) ? Guid.Parse(ReadString(root, "objectItem")) : Guid.Empty;
                        var row = contentsModel.Items.FirstOrDefault(entry => entry.IsScript && (wantItem == Guid.Empty || entry.ItemId == wantItem))
                            ?? throw new InvalidOperationException("The object has no script row.");
                        contentsModel.SelectedItem = row;
                        _scriptEditorWindow?.CloseWithoutAsking(discardDraft: true);
                        _scriptEditorWindow = contents.OpenScript(row);
                        contents.Close();
                        await Task.Delay(3000).ConfigureAwait(true);
                    }

                    var editorWindow = _scriptEditorWindow ?? throw new InvalidOperationException("Open a script first (item or createProbe).");
                    var editorView = editorWindow.ViewModel ?? throw new InvalidOperationException("The editor has no model.");
                    if (root.TryGetProperty("text", out var scriptText) && scriptText.ValueKind == JsonValueKind.String)
                    {
                        editorView.Text = scriptText.GetString() ?? string.Empty;
                    }

                    if (root.TryGetProperty("target", out var targetValue) && targetValue.ValueKind == JsonValueKind.String
                        && editorView.CompileTargets.FirstOrDefault(entry => entry.Value == targetValue.GetString()) is { } compileTarget)
                    {
                        editorView.CompileTarget = compileTarget;
                    }

                    if (root.TryGetProperty("running", out var runningValue) && runningValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        editorView.IsRunning = runningValue.ValueKind == JsonValueKind.True;
                        await Task.Delay(2000).ConfigureAwait(true);
                    }

                    if (ReadFlag(root, "reset") && editorView.ResetCommand.CanExecute(null))
                    {
                        editorView.ResetCommand.Execute(null);
                        await Task.Delay(1000).ConfigureAwait(true);
                    }

                    if (root.TryGetProperty("caseInsensitive", out var caseValue) && caseValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        editorView.CaseInsensitive = caseValue.ValueKind == JsonValueKind.True;
                    }

                    if (root.TryGetProperty("search", out var searchValue) && searchValue.ValueKind == JsonValueKind.String)
                    {
                        editorWindow.OpenSearch();
                        editorView.SearchText = searchValue.GetString() ?? string.Empty;
                    }

                    if (root.TryGetProperty("replace", out var replaceValue) && replaceValue.ValueKind == JsonValueKind.String)
                    {
                        editorView.ReplaceText = replaceValue.GetString() ?? string.Empty;
                    }

                    bool? searchFound = null;
                    bool? replacedOne = null;
                    int? replacedCount = null;
                    var findCount = root.TryGetProperty("find", out var findValue) && findValue.ValueKind == JsonValueKind.Number ? findValue.GetInt32() : 0;
                    for (var findIndex = 0; findIndex < findCount; findIndex++)
                    {
                        searchFound = editorWindow.SearchNext();
                    }

                    if (ReadFlag(root, "replaceNext"))
                    {
                        replacedOne = editorWindow.ReplaceNext();
                    }

                    if (ReadFlag(root, "replaceAll"))
                    {
                        replacedCount = editorWindow.ReplaceAll();
                    }

                    if (root.TryGetProperty("gotoLine", out var gotoValue) && gotoValue.ValueKind == JsonValueKind.Number)
                    {
                        editorView.GotoLineText = gotoValue.GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture);
                        editorWindow.GoToLine(closeWhenMoved: true);
                    }

                    if (root.TryGetProperty("selectError", out var errorIndex) && errorIndex.ValueKind == JsonValueKind.Number)
                    {
                        editorWindow.SelectErrorForDiagnostics(errorIndex.GetInt32());
                    }

                    if (root.TryGetProperty("caret", out var caretValue) && caretValue.ValueKind == JsonValueKind.Number)
                    {
                        editorWindow.TextEditor.Focus();
                        editorWindow.TextEditor.ClearSelection();
                        editorWindow.TextEditor.CaretIndex = caretValue.GetInt32();
                    }

                    if (root.TryGetProperty("insert", out var insertValue) && insertValue.ValueKind == JsonValueKind.String)
                    {
                        editorWindow.InsertAtCursor(insertValue.GetString() ?? string.Empty);
                    }

                    // keys: input steps played on the text box like a keyboard ("type:abc", "Enter", "Ctrl+D", "Shift+Tab").
                    if (root.TryGetProperty("keys", out var keysValue) && keysValue.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var step in keysValue.EnumerateArray())
                        {
                            editorWindow.SimulateInput(step.GetString() ?? string.Empty);
                            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
                        }
                    }

                    if (root.TryGetProperty("command", out var commandValue) && commandValue.ValueKind == JsonValueKind.String)
                    {
                        editorWindow.RunCodeCommand(commandValue.GetString() ?? string.Empty);
                    }

                    if (root.TryGetProperty("paste", out var pasteValue) && pasteValue.ValueKind == JsonValueKind.String)
                    {
                        editorWindow.TextEditor.Focus();
                        editorWindow.PasteText(pasteValue.GetString() ?? string.Empty);
                    }

                    bool? renamed = null;
                    if (root.TryGetProperty("renameTo", out var renameValue) && renameValue.ValueKind == JsonValueKind.String)
                    {
                        var renameOffset = TryReadNumber(root, "renameAt", out var renameAtValue) ? (int)renameAtValue : editorWindow.TextEditor.CaretIndex;
                        renamed = editorWindow.RenameAt(renameOffset, renameValue.GetString() ?? string.Empty);
                    }

                    var previousCount = root.TryGetProperty("findPrevious", out var previousValue) && previousValue.ValueKind == JsonValueKind.Number ? previousValue.GetInt32() : 0;
                    for (var previousIndex = 0; previousIndex < previousCount; previousIndex++)
                    {
                        searchFound = editorWindow.SearchPrevious();
                    }

                    // template (title): File > New from template; restoreDraft / discardDraft: the kept-changes bar;
                    // writeDraft: writes the draft now instead of after the two-second pause.
                    bool? templateApplied = null;
                    if (root.TryGetProperty("template", out var templateValue) && templateValue.ValueKind == JsonValueKind.String)
                    {
                        var templateName = templateValue.GetString();
                        templateApplied = LibFopSLop.Avalonia.Scripting.ScriptSnippets.Templates
                            .FirstOrDefault(entry => entry.Title == templateName && entry.Luau == editorView.IsLuauLanguage) is { } template
                            && editorWindow.ApplyTemplate(template);
                    }

                    // external: File > Open in another program, with the command from the settings.
                    // inCode: File > Edit in Visual Studio Code, without starting it.
                    bool? openedExternally = ReadFlag(root, "external") ? editorWindow.OpenExternally()
                        : ReadFlag(root, "inCode") ? await editorWindow.OpenInCodeAsync(launch: false) : null;

                    if (ReadFlag(root, "restoreDraft"))
                    {
                        editorWindow.RestoreDraftForDiagnostics();
                    }

                    if (ReadFlag(root, "discardDraft"))
                    {
                        editorView.DiscardDraft();
                    }

                    if (ReadFlag(root, "writeDraft"))
                    {
                        editorWindow.WriteDraftForDiagnostics();
                    }

                    bool? hoverShown = null;
                    if (root.TryGetProperty("problemHoverAt", out var problemHoverValue) && problemHoverValue.ValueKind == JsonValueKind.Number)
                    {
                        hoverShown = editorWindow.ShowProblemHover(problemHoverValue.GetInt32());
                    }

                    if (root.TryGetProperty("hoverAt", out var editorHoverValue) && editorHoverValue.ValueKind == JsonValueKind.Number)
                    {
                        hoverShown = editorWindow.HoverAt(editorHoverValue.GetInt32());
                    }

                    if (ReadFlag(root, "save") && editorView.SaveCommand.CanExecute(null))
                    {
                        editorView.SaveCommand.Execute(null);
                        var saveDeadline = DateTime.UtcNow.AddSeconds(30);
                        await Task.Delay(50).ConfigureAwait(true);
                        while (editorView.SaveCommand.IsRunning && DateTime.UtcNow < saveDeadline)
                        {
                            await Task.Delay(100).ConfigureAwait(true);
                        }

                        await Task.Delay(300).ConfigureAwait(true);
                    }

                    // tryClose: the window's own close (Save changes? prompt when unsaved), answered with Cancel.
                    object? closeAttempt = null;
                    if (ReadFlag(root, "tryClose"))
                    {
                        closeAttempt = await editorWindow.TryCloseForDiagnosticsAsync().ConfigureAwait(true);
                    }

                    await Task.Delay(150).ConfigureAwait(true);
                    editorWindow.FlushLiveChecks();
                    var editorBox = editorWindow.TextEditor;
                    var caretLine = ScriptEditorText.LineColumnOf(editorBox.Text ?? string.Empty, editorBox.CaretIndex);
                    var probeToDelete = ReadFlag(root, "purge") ? _scriptProbeId : null;
                    DiagnosticsHub.Record("script-editor", "Script editor state.", new
                    {
                        itemId = editorView.ItemId,
                        objectId = editorView.Live?.ObjectId,
                        title = editorView.WindowTitle,
                        live = editorView.IsLive,
                        running = editorView.IsRunning,
                        compileTarget = editorView.CompileTarget.Value,
                        compileTargets = editorView.CompileTargets.Select(entry => entry.Value).ToArray(),
                        status = editorView.Status,
                        error = editorView.ErrorMessage,
                        compileStatus = editorView.CompileStatus,
                        errors = editorView.Errors.Select(row => new { row.Text, row.Line, row.Column, row.Help }).ToArray(),
                        dirty = editorView.IsDirty,
                        pendingDraft = editorView.HasPendingDraft,
                        pendingDraftNote = editorView.PendingDraftNote,
                        helpUrl = editorWindow.HelpUrlForCaret(),
                        openedExternally,
                        externalFile = editorWindow.ExternalFilePath,
                        templateApplied,
                        closeAttempt,
                        selectedError = editorWindow.SelectedErrorIndex,
                        cursorText = editorView.CursorText,
                        caret = editorBox.CaretIndex,
                        caretLine = caretLine.Line,
                        caretColumn = caretLine.Column,
                        selectionStart = Math.Min(editorBox.SelectionStart, editorBox.SelectionEnd),
                        selectionLength = Math.Abs(editorBox.SelectionEnd - editorBox.SelectionStart),
                        searchFound,
                        replacedOne,
                        replacedCount,
                        searchOpen = editorView.IsSearchOpen,
                        gotoOpen = editorView.IsGotoOpen,
                        caseInsensitive = editorView.CaseInsensitive,
                        textLength = editorView.Text.Length,
                        text = editorView.Text.Length <= 2000 ? editorView.Text : null,
                        keywords = editorView.Keywords is { } editorKeywords
                            ? new { luau = editorKeywords.IsLuau, origin = editorView.KeywordOrigin.ToString(), count = editorKeywords.Count, insertCount = editorKeywords.InsertList.Count }
                            : null,
                        keywordHelp = editorView.KeywordHelp,
                        highlightSpans = editorWindow.SyntaxPresenter?.Spans
                            .Where(span => span.Start + span.Length <= editorView.Text.Length)
                            .Take(40)
                            .Select(span => new { span.Start, span.Length, color = span.Color.ToString(), text = editorView.Text.Substring(span.Start, Math.Min(span.Length, 40)) })
                            .ToArray(),
                        highlightSpanCount = editorWindow.SyntaxPresenter?.Spans.Count,
                        hoverShown,
                        renamed,
                        assist = editorWindow.CodeAssistState(),
                        purged = probeToDelete,
                    });
                    if (ReadFlag(root, "closeKeepDraft"))
                    {
                        // As if the viewer shut down with the text unsaved: the draft stays for the next open.
                        editorWindow.CloseWithoutAsking();
                        _scriptEditorWindow = null;
                    }
                    else if (ReadFlag(root, "close") || probeToDelete is not null)
                    {
                        editorWindow.CloseWithoutAsking(discardDraft: true);
                        _scriptEditorWindow = null;
                    }

                    if (probeToDelete is { } scriptPurgeId)
                    {
                        _scriptProbeId = null;
                        await TrashInventoryItemAsync(scriptClient, scriptPurgeId, purge: true).ConfigureAwait(true);
                    }

                    break;
                }
                case "notecardEmbedded":
                {
                    // Embedded notecard items (NE1). See docs/viewer.md for the fields.
                    var embedClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                    var embedMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                    Guid? openItem = root.TryGetProperty("item", out _) ? Guid.Parse(ReadString(root, "item")) : null;
                    var openName = ReadString(root, "name", "Notecard");
                    if (ReadFlag(root, "createProbe"))
                    {
                        // A folder with a landmark (here), a small notecard and a carrier notecard embedding both.
                        var skeleton = embedClient.Inventory.GetSkeleton() ?? throw new InvalidOperationException("No inventory skeleton.");
                        var stamp = DateTimeOffset.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                        var folder = await embedClient.Inventory.CreateFolderAsync(skeleton.RootId, $"LibFopSLop embed probe {stamp}").ConfigureAwait(true);
                        _notecardEmbedProbeFolder = folder.Id;
                        var agent = embedClient.Avatar.Id;
                        var landmark = await embedClient.Inventory.CreateItemAsync(folder.Id, "LibFopSLop embedded landmark", "NE1 probe", 3, 3).ConfigureAwait(true);
                        var inner = await embedClient.Inventory.CreateNotecardAsync(folder.Id, "LibFopSLop embedded notecard", "NE1 probe").ConfigureAwait(true);
                        await embedClient.Inventory.SaveNotecardAsync(inner.Id, "Embedded notecard body.\n").ConfigureAwait(true);
                        var landmarkAsset = (await embedClient.Inventory.FetchItemDetailsAsync(landmark.Id).ConfigureAwait(true)).AssetId ?? Guid.Empty;
                        var innerAsset = (await embedClient.Inventory.FetchItemDetailsAsync(inner.Id).ConfigureAwait(true)).AssetId ?? Guid.Empty;
                        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        var embeddedLandmark = LibFopSLop.Protocol.NotecardCodec.CreateEmbeddedItem(0, landmark.Id, folder.Id, landmarkAsset, "landmark", "landmark",
                            landmark.Name, landmark.Description ?? string.Empty, agent, agent, 0x7FFFFFFF, 0x7FFFFFFF, 0x7FFFFFFF, creationDate: now);
                        var embeddedNotecard = LibFopSLop.Protocol.NotecardCodec.CreateEmbeddedItem(1, inner.Id, folder.Id, innerAsset, "notecard", "notecard",
                            inner.Name, inner.Description ?? string.Empty, agent, agent, 0x7FFFFFFF, 0x7FFFFFFF, 0x7FFFFFFF, creationDate: now);
                        var carrier = await embedClient.Inventory.CreateNotecardAsync(folder.Id, $"LibFopSLop embed carrier {stamp}", "NE1 probe").ConfigureAwait(true);
                        var carrierText = $"Landing point: {embeddedLandmark.Character}\nRules: {embeddedNotecard.Character}\n";
                        await embedClient.Inventory.SaveNotecardAssetAsync(carrier.Id,
                            LibFopSLop.Protocol.NotecardCodec.Encode(carrierText, [embeddedLandmark, embeddedNotecard])).ConfigureAwait(true);
                        openItem = carrier.Id;
                        openName = carrier.Name;
                    }

                    if (openItem is { } notecardId)
                    {
                        _notecardEmbedWindow?.Close();
                        _notecardEmbedWindow = new LibFopSLop.Avalonia.Views.EditorWindow(_viewModel, notecardId, openName, EditorKind.Notecard, InventorySource.Personal);
                        _notecardEmbedWindow.Show(embedMain);
                        var loadDeadline = DateTime.UtcNow.AddSeconds(30);
                        await Task.Delay(300).ConfigureAwait(true);
                        while ((_notecardEmbedWindow.ViewModel?.IsBusy ?? false) && DateTime.UtcNow < loadDeadline)
                        {
                            await Task.Delay(100).ConfigureAwait(true);
                        }
                    }

                    var embedWindow = _notecardEmbedWindow ?? throw new InvalidOperationException("Open a notecard first (item or createProbe).");
                    var embedView = embedWindow.ViewModel ?? throw new InvalidOperationException("The editor has no model.");
                    if (root.TryGetProperty("appendText", out var appendValue) && appendValue.ValueKind == JsonValueKind.String)
                    {
                        embedView.Text += appendValue.GetString();
                    }

                    if (root.TryGetProperty("keys", out var embedKeys) && embedKeys.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var step in embedKeys.EnumerateArray())
                        {
                            embedWindow.SimulateInput(step.GetString() ?? string.Empty);
                            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
                        }

                        await Task.Delay(1500).ConfigureAwait(true);
                    }

                    Guid? copiedItem = null;
                    if (root.TryGetProperty("copy", out var copyIndex) && copyIndex.ValueKind == JsonValueKind.Number)
                    {
                        copiedItem = await embedView.CopyEmbeddedItemAsync(embedView.EmbeddedItems[copyIndex.GetInt32()]).ConfigureAwait(true);
                    }

                    if (root.TryGetProperty("open", out var openIndex) && openIndex.ValueKind == JsonValueKind.Number)
                    {
                        // The copy dialog answers Copy; the copy's result is read from the notecard-embedded events.
                        var savedEmbedConfirm = _viewModel.ConfirmAsync;
                        _viewModel.ConfirmAsync = (_, _) => Task.FromResult(true);
                        try
                        {
                            await embedWindow.OpenEmbeddedAsync(embedView.EmbeddedItems[openIndex.GetInt32()]).ConfigureAwait(true);
                        }
                        finally
                        {
                            _viewModel.ConfirmAsync = savedEmbedConfirm;
                        }

                        await Task.Delay(1500).ConfigureAwait(true);
                    }

                    if (ReadFlag(root, "save") && embedView.SaveCommand.CanExecute(null))
                    {
                        embedView.SaveCommand.Execute(null);
                        var saveDeadline = DateTime.UtcNow.AddSeconds(30);
                        await Task.Delay(50).ConfigureAwait(true);
                        while (embedView.SaveCommand.IsRunning && DateTime.UtcNow < saveDeadline)
                        {
                            await Task.Delay(100).ConfigureAwait(true);
                        }
                    }

                    if (copiedItem is { } copiedId)
                    {
                        _notecardEmbedCopies.Add(copiedId);
                    }

                    if (root.TryGetProperty("trackCopy", out _))
                    {
                        _notecardEmbedCopies.Add(Guid.Parse(ReadString(root, "trackCopy")));
                    }

                    var rows = embedView.EmbeddedItems.Select((row, index) => new
                    {
                        index,
                        row.Name,
                        row.TypeLabel,
                        row.Item.AssetType,
                        row.Item.CharIndex,
                        row.Item.ItemId,
                        row.Item.AssetId,
                        open = row.OpenAction.ToString(),
                    }).ToArray();
                    var stored = NotecardEmbeddedText.ToStored(embedView.Text, embedView.EmbeddedItems);
                    var cleaned = new List<Guid>();
                    if (ReadFlag(root, "cleanup"))
                    {
                        embedWindow.Close();
                        _notecardEmbedWindow = null;
                        foreach (var copy in _notecardEmbedCopies)
                        {
                            await TrashInventoryItemAsync(embedClient, copy, purge: true).ConfigureAwait(true);
                            cleaned.Add(copy);
                        }

                        _notecardEmbedCopies.Clear();
                        if (_notecardEmbedProbeFolder is { } probeFolder
                            && embedClient.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 14)?.Id is { } trash)
                        {
                            await embedClient.Inventory.MoveFolderAsync(probeFolder, trash, stamp: false).ConfigureAwait(true);
                            cleaned.Add(probeFolder);
                            _notecardEmbedProbeFolder = null;
                        }
                    }

                    DiagnosticsHub.Record("notecard-embedded", "Notecard embedded-item state.", new
                    {
                        action = "state",
                        notecard = embedView.ItemId,
                        status = embedView.Status,
                        error = embedView.ErrorMessage,
                        canSave = embedView.CanSave,
                        rows,
                        text = embedView.Text.Length <= 2000 ? embedView.Text : null,
                        storedEmbeddedChars = stored.EnumerateRunes().Count(rune => rune.Value >= LibFopSLop.Protocol.NotecardCodec.FirstEmbeddedChar),
                        copiedItem,
                        probeFolder = _notecardEmbedProbeFolder,
                        cleaned,
                    });
                    break;
                }
                case "itemThumbnail":
                {
                    // Change item thumbnail (TH1b): createProbe:true makes a root-folder notecard to work on; item (id,
                    // folder:true for a folder) selects the target; file (local image path), texture (asset id), paste
                    // (clipboard text), snapshot:true (256 x 256 view capture, TH1c) and remove:true run the floater's actions
                    // and wait for them; readBack:true fetches
                    // the item's thumbnail from the grid; purge:true trashes and purges the probe notecard.
                    var thumbClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                    if (ReadFlag(root, "createProbe"))
                    {
                        var skeleton = thumbClient.Inventory.GetSkeleton() ?? throw new InvalidOperationException("No inventory skeleton.");
                        var stamp = DateTimeOffset.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                        var probeItem = await thumbClient.Inventory.CreateNotecardAsync(skeleton.RootId, $"LibFopSLop thumbnail probe {stamp}").ConfigureAwait(true);
                        _thumbnailProbeId = probeItem.Id;
                        _thumbnailModel = new ItemThumbnailViewModel(_viewModel, probeItem.Id, isFolder: false, probeItem.Name, null);
                    }

                    if (root.TryGetProperty("item", out _))
                    {
                        var thumbTarget = Guid.Parse(ReadString(root, "item"));
                        var isFolder = ReadFlag(root, "folder");
                        var current = isFolder
                            ? thumbClient.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.Id == thumbTarget)?.ThumbnailId
                            : (await thumbClient.Inventory.FetchItemDetailsAsync(thumbTarget).ConfigureAwait(true)).ThumbnailId;
                        _thumbnailModel = new ItemThumbnailViewModel(_viewModel, thumbTarget, isFolder, thumbTarget.ToString(), current);
                    }

                    var thumbModel = _thumbnailModel ?? throw new InvalidOperationException("Select an item first (item or createProbe).");
                    bool? actionResult = null;
                    if (root.TryGetProperty("file", out _))
                    {
                        actionResult = await thumbModel.UploadFileAsync(ReadString(root, "file")).ConfigureAwait(true);
                    }
                    else if (root.TryGetProperty("texture", out _))
                    {
                        actionResult = await thumbModel.UseTextureAsync(Guid.Parse(ReadString(root, "texture"))).ConfigureAwait(true);
                    }
                    else if (root.TryGetProperty("paste", out _))
                    {
                        actionResult = await thumbModel.PasteAsync(ReadString(root, "paste")).ConfigureAwait(true);
                    }
                    else if (ReadFlag(root, "remove"))
                    {
                        actionResult = await thumbModel.RemoveAsync().ConfigureAwait(true);
                    }
                    else if (ReadFlag(root, "snapshot"))
                    {
                        // LLFloaterSimpleSnapshot through the real window: capture 256 x 256, then Save.
                        var thumbMain = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
                        var snapshotWindow = new LibFopSLop.Avalonia.Views.ThumbnailSnapshotWindow(() => thumbMain.Viewport, thumbModel);
                        snapshotWindow.Show(thumbMain);
                        actionResult = await snapshotWindow.CaptureAsync().ConfigureAwait(true) && await snapshotWindow.SaveAsync().ConfigureAwait(true);
                        if (snapshotWindow.IsVisible)
                        {
                            snapshotWindow.Close();
                        }
                    }

                    Guid? readBack = null;
                    if (ReadFlag(root, "readBack") && thumbModel.IsFolder == false)
                    {
                        readBack = (await thumbClient.Inventory.FetchItemDetailsAsync(thumbModel.ObjectId).ConfigureAwait(true)).ThumbnailId;
                    }

                    int? previewSize = thumbModel.Preview?.PixelSize.Width;
                    var probeToPurge = ReadFlag(root, "purge") ? _thumbnailProbeId : null;
                    DiagnosticsHub.Record("item-thumbnail", "Item thumbnail state.", new
                    {
                        objectId = thumbModel.ObjectId,
                        thumbnail = thumbModel.ThumbnailId,
                        readBack,
                        actionResult,
                        status = thumbModel.Status,
                        previewSize,
                        purged = probeToPurge,
                    });
                    if (probeToPurge is { } purgeId)
                    {
                        _thumbnailProbeId = null;
                        _thumbnailModel = null;
                        await TrashInventoryItemAsync(thumbClient, purgeId, purge: true).ConfigureAwait(true);
                    }

                    break;
                }
                case "defaultPermissions":
                {
                    // Default permissions (DP1): open:true opens the window; set {Category:{nextOwnerCopy,nextOwnerModify,
                    // nextOwnerTransfer,shareWithGroup,everyoneCopy}} edits the open window's rows (or a detached copy);
                    // reset:true restores the official defaults; ok:true applies (saves, sends Objects); probe:true creates,
                    // reads back and purges a notecard made the way the inventory's New Notecard makes it.
                    var permissionsWindow = GetUiTopLevel() as MainWindow;
                    if (ReadFlag(root, "open"))
                    {
                        _viewModel.RequestDefaultPermissions();
                    }

                    var permissionsModel = permissionsWindow?.DefaultPermissions?.ViewModel ?? new DefaultPermissionsViewModel(_viewModel);
                    if (ReadFlag(root, "reset"))
                    {
                        foreach (var row in permissionsModel.Rows)
                        {
                            var official = LibFopSLop.Client.PermissionDefaults.Official(row.Category);
                            row.NextOwnerCopy = row.IsSettings || official.NextOwnerCopy;
                            row.NextOwnerModify = official.NextOwnerModify;
                            row.NextOwnerTransfer = official.NextOwnerTransfer;
                            row.ShareWithGroup = official.ShareWithGroup;
                            row.EveryoneCopy = official.EveryoneCopy;
                        }
                    }

                    if (root.TryGetProperty("set", out var permissionsSet) && permissionsSet.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var entry in permissionsSet.EnumerateObject())
                        {
                            if (Enum.TryParse<LibFopSLop.Client.PermissionDefaultsCategory>(entry.Name, ignoreCase: true, out var category) == false)
                            {
                                throw new ArgumentException($"Unknown permission category '{entry.Name}'.");
                            }

                            var row = permissionsModel.Row(category);
                            bool? Flag(string name) => entry.Value.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
                            row.NextOwnerCopy = Flag("nextOwnerCopy") ?? row.NextOwnerCopy;
                            row.NextOwnerModify = Flag("nextOwnerModify") ?? row.NextOwnerModify;
                            row.NextOwnerTransfer = Flag("nextOwnerTransfer") ?? row.NextOwnerTransfer;
                            row.ShareWithGroup = Flag("shareWithGroup") ?? row.ShareWithGroup;
                            row.EveryoneCopy = Flag("everyoneCopy") ?? row.EveryoneCopy;
                        }
                    }

                    if (ReadFlag(root, "ok"))
                    {
                        if (permissionsWindow?.DefaultPermissions is { } openPermissions)
                        {
                            openPermissions.Accept();
                        }
                        else
                        {
                            permissionsModel.Apply();
                        }
                    }

                    if (ReadFlag(root, "probe"))
                    {
                        var probeClient = _viewModel.Client ?? throw new InvalidOperationException("Not connected.");
                        _ = DefaultPermissionsProbeAsync(probeClient);
                    }

                    DiagnosticsHub.Record("default-permissions", "Default permissions state.", new
                    {
                        windowOpen = permissionsWindow?.DefaultPermissions is not null,
                        rows = Enum.GetValues<LibFopSLop.Client.PermissionDefaultsCategory>().Select(category =>
                        {
                            var saved = _viewModel.GetPermissionDefaults(category);
                            var edited = permissionsModel.Row(category).ToDefaults();
                            return new
                            {
                                category = category.ToString(),
                                nextOwner = saved.NextOwnerMask,
                                group = saved.GroupMask,
                                everyone = saved.EveryoneMask,
                                editedNextOwner = edited.NextOwnerMask,
                                editedGroup = edited.GroupMask,
                                editedEveryone = edited.EveryoneMask,
                            };
                        }).ToArray(),
                    });
                    break;
                }
                case "gestureComplete":
                {
                    // Gesture trigger autocomplete: target chat|world; text replaces the box text (a '/prefix' opens the
                    // list); key up|down|tab|enter|escape drives it (enter fills in the trigger but does not send here).
                    // mentions:true looks at the people list that an "@" opens instead.
                    if (GetUiTopLevel() is not MainWindow gestureWindow)
                    {
                        throw new InvalidOperationException("The main window is not available.");
                    }

                    var gestureWorld = ReadString(root, "target", "chat") == "world";
                    if (gestureWorld)
                    {
                        _viewModel.WorldChatOpen = true;
                    }

                    LibFopSLop.Avalonia.Views.CompletionListController gestureCompletion = (ReadFlag(root, "mentions"), gestureWorld) switch
                    {
                        (true, true) => gestureWindow.WorldChatMentionCompletion,
                        (true, false) => gestureWindow.ComposerMentionCompletion,
                        (false, true) => gestureWindow.WorldChatGestureCompletion,
                        _ => gestureWindow.ComposerGestureCompletion,
                    };
                    var gestureBox = gestureWindow.FindControl<TextBox>(gestureWorld ? "WorldChatComposer" : "Composer")
                        ?? throw new InvalidOperationException("The chat box is not available.");
                    if (root.TryGetProperty("text", out _))
                    {
                        gestureBox.Focus();
                        var gestureText = ReadString(root, "text", string.Empty);
                        gestureBox.Text = gestureText;
                        gestureBox.CaretIndex = gestureText.Length;
                        gestureCompletion.Refresh();
                    }

                    var gestureKey = ReadString(root, "key", string.Empty);
                    var wasOpen = gestureCompletion.IsOpen;
                    var gestureKeyHandled = gestureKey.Length > 0 && Enum.TryParse<Key>(gestureKey, ignoreCase: true, out var parsedGestureKey)
                        && gestureCompletion.HandleKey(parsedGestureKey == Key.Return ? Key.Enter : parsedGestureKey);
                    DiagnosticsHub.Record("gesture-complete", "Gesture completion state.", new
                    {
                        target = gestureCompletion.Name,
                        open = gestureCompletion.IsOpen,
                        wasOpen,
                        count = gestureCompletion.Count,
                        total = gestureCompletion.Total,
                        selected = gestureCompletion.Selected,
                        first = gestureCompletion.Peek(5),
                        key = gestureKey,
                        keyHandled = gestureKeyHandled,
                        text = gestureBox.Text,
                        active = _viewModel.ActiveGesturesForCompletion?.Count,
                    });
                    break;
                }
                case "emojiPicker":
                    // Emoji picker (EP1): target chat|world opens it for that composer; search sets the filter;
                    // pick:"first" inserts the first result (keepOpen leaves it open, as Shift does); close.
                    if (GetUiTopLevel() is not MainWindow emojiWindow)
                    {
                        throw new InvalidOperationException("The main window is not available.");
                    }

                    if (root.TryGetProperty("target", out _))
                    {
                        _viewModel.RequestEmojiPicker(ReadString(root, "target", "chat"));
                    }

                    if (emojiWindow.EmojiPicker is { } emojiPicker)
                    {
                        if (root.TryGetProperty("search", out _))
                        {
                            emojiPicker.SetSearch(ReadString(root, "search", string.Empty));
                        }

                        var emojiFilter = emojiPicker.FilterPattern;
                        var emojiResults = emojiPicker.ResultCount;
                        var emojiFirst = emojiPicker.FirstResult;
                        if (ReadString(root, "pick", string.Empty) == "first" && emojiFirst is not null)
                        {
                            emojiPicker.Pick(emojiFirst, ReadFlag(root, "keepOpen"));
                        }

                        if (ReadFlag(root, "close"))
                        {
                            emojiWindow.EmojiPicker?.Close();
                        }

                        DiagnosticsHub.Record("emoji-picker", "Emoji picker state.", new
                        {
                            open = emojiWindow.EmojiPicker is not null,
                            filter = emojiFilter,
                            first = emojiFirst?.Name,
                            recent = _viewModel.EmojiUsage.Recent.Count,
                            frequent = _viewModel.EmojiUsage.Frequent.Count,
                            chatText = _viewModel.InputText,
                            worldText = _viewModel.WorldChatText,
                        });
                    }

                    break;
                case "visitors":
                {
                    // {open, save: path}. Records visitors with those of every region.
                    if (GetUiTopLevel() is MainWindow visitorsMain)
                    {
                        if (ReadFlag(root, "open"))
                        {
                            visitorsMain.ShowVisitors();
                        }

                        if (ReadString(root, "save", string.Empty) is { Length: > 0 } visitorsFile)
                        {
                            visitorsMain.OwnedWindows.OfType<Views.VisitorsWindow>().FirstOrDefault()?.Save(visitorsFile);
                        }
                    }

                    var visitors = _viewModel.ListVisitors();
                    DiagnosticsHub.Record("visitors", "Visitors.", new { count = visitors.Count, here = visitors.Count(static visitor => visitor.IsHere), rows = visitors.Take(20).Select(static visitor => VisitorLog.Describe(visitor, true, true)).ToArray() });
                    break;
                }
                case "screenPrivacy":
                {
                    // {mode: Off | OtherWindows | AllWindows}. Records screen-privacy with what the system says of each open window.
                    if (Application.Current?.ApplicationLifetime is not global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime privacyDesktop)
                    {
                        throw new InvalidOperationException("There are no windows.");
                    }

                    if (Enum.TryParse<ScreenPrivacyMode>(ReadString(root, "mode", string.Empty), out var privacyMode))
                    {
                        _viewModel.Settings.ScreenPrivacy = privacyMode;
                        ScreenPrivacy.SetMode(privacyMode, privacyDesktop.Windows);
                    }

                    DiagnosticsHub.Record("screen-privacy", "Screen privacy.", new
                    {
                        mode = ScreenPrivacy.Mode.ToString(),
                        windows = privacyDesktop.Windows.Select(static window => new { type = window.GetType().Name, hidden = ScreenPrivacy.IsHidden(window), x = window.Position.X, y = window.Position.Y, handle = window.TryGetPlatformHandle()?.Handle.ToInt64() }).ToArray(),
                    });
                    break;
                }
                case "lagHistory":
                {
                    // {open, range: 0 to 2, choose: index of a shown sample or -1, save: path, close}. Records lag-history with the text and the last sample.
                    if (GetUiTopLevel() is not MainWindow lagMain)
                    {
                        throw new InvalidOperationException("The main window is not available.");
                    }

                    if (ReadFlag(root, "open"))
                    {
                        lagMain.ShowLagHistory();
                    }

                    var lagWindow = lagMain.OpenLagHistoryWindow;
                    if (TryReadNumber(root, "choose", out var lagIndex))
                    {
                        lagWindow?.Choose((int)lagIndex);
                    }

                    if (ReadString(root, "save", string.Empty) is { Length: > 0 } lagFile)
                    {
                        lagWindow?.Save(lagFile);
                    }

                    DiagnosticsHub.Record("lag-history", "Lag history.", new
                    {
                        samples = _viewModel.LagHistory.Samples.Count,
                        shown = lagWindow?.ShownSamples,
                        text = lagWindow?.StatusLine,
                        last = _viewModel.LagHistory.Samples.Count > 0 ? LagHistory.ToCsv([_viewModel.LagHistory.Samples.Last()]) : null,
                    });
                    if (ReadFlag(root, "close"))
                    {
                        lagWindow?.Close();
                    }

                    break;
                }
                case "colorVision":
                {
                    // {mode: None, HelpRed, HelpGreen, HelpBlue, ShowWithoutRed, ShowWithoutGreen or ShowWithoutBlue, strength: 0 to 100}
                    _viewModel.ColorVisionMode = Enum.Parse<Models.ColorVisionMode>(ReadString(root, "mode", "None"), ignoreCase: true);
                    if (TryReadNumber(root, "strength", out var visionStrength))
                    {
                        _viewModel.ColorVisionStrength = (int)visionStrength;
                    }

                    await Task.Delay(200).ConfigureAwait(true);
                    var visionCost = (GetUiTopLevel() as MainWindow)?.ColorVisionCost ?? default;
                    DiagnosticsHub.Record("color-vision", _viewModel.ColorVisionMode.ToString(), new { strength = _viewModel.ColorVisionStrength, runs = visionCost.Runs, milliseconds = visionCost.Milliseconds });
                    break;
                }
                default:
                    return false;
            }

            return true;
        }
    }
}
