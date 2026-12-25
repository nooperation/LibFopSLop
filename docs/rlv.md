# RestrainedLove (RLV) support

RLV lets scripts in objects the user owns restrict and control the viewer. A script sends
`@behaviour[:option]=param` lines with `llOwnerSay`; the viewer applies them and answers queries on a chat
channel. The official viewer has no RLV, so there is no official source to cite. The protocol references are
the API page (`https://wiki.secondlife.com/wiki/LSL_Protocol/RestrainedLoveAPI`) and the published RLVa
command reference; other open viewer forks are an alternate place to look for Second Life logic, and `D:\libs\Aurora-Viewer\crates\aurora-viewer\src\world\rlva\` is a second
implementation to compare against. Open work is in `docs/rlv-todo.md`.

## Layout

| Path | What it is |
| --- | --- |
| `LibFopSLop.Rlv/` | The protocol engine, with no dependency on the client: parsing, restrictions, permissions, queries, force commands, blacklist, locked folders. It is the repository owner's own RLV library, moved here with its namespace changed to `LibFopSLop.Rlv`; its code style is kept as written. |
| `LibFopSLop.Rlv.Tests/` | That library's test suite (729 tests). `Mocking/Mock.cs` is a small in-repo stand-in for the mocking package the suite was written against, so no package was added. |
| `LibFopSLop.Client/Rlv/RlvClient.cs` | `client.Rlv`: reads owner-say and IM commands, runs the engine, expires restrictions of objects that are gone, sends `@notify` reports for seat, attachment and clothing-layer changes. |
| `LibFopSLop.Client/Rlv/RlvClient.Callbacks.cs` | The engine's callbacks on top of the feature clients: replies, teleport, sit, wear, detach, group, and the `#RLV` inventory map with its caches. |
| `LibFopSLop.Client/Rlv/RlvClient.Enforcement.cs` | The checks the feature clients call before a restricted action, and the public `Can...` helpers. |
| `LibFopSLop.Client/Rlv/RlvClient.Messages.cs` | Teleport offers and requests, hidden instant messages, incoming chat filtering. |
| `LibFopSLop.Client/Rlv/RlvClient.Groups.cs` | `@setgroup`: name matching, the once-a-minute throttle, and putting the active group back while `@setgroup` is held. |
| `LibFopSLop.Client/Rlv/RlvClient.Blocked.cs` | Experience-attached temporary attachments: blocked, cleared, and only removes and `@clear` accepted from them. |
| `LibFopSLop.Client/Rlv/RlvClient.ScriptPermissions.cs` | Script permission requests: attach and teleport removed when restricted, `@acceptpermission` and `@denypermission` answered without a dialog. |
| `LibFopSLop.Client/Rlv/RlvClient.RenameOnWear.cs` | Rename on wear: a newly worn `#RLV` item without a point in its name or folder gets ` (point)` or a `.(point)` folder; `RenameSharedItemsOnWear`, only while shared wear is off. |
| `LibFopSLop.Client/Rlv/RlvClient.Watchdog.cs` | Attachment lock watchdog: locked attachments remembered while worn, put back after an illegal detach, `/reattached legally` notify. |
| `LibFopSLop.Client/Rlv/RlvClient.StandTp.cs` | `@standtp`: where the avatar stood before a sit, and the forced teleport back on standing. |
| `LibFopSLop.Client/Rlv/RlvClient.ImQueries.cs` | Queries residents send by instant message: `@stopim`, `@list`, `@except` (with consent), `@version`, `@getblacklist`. |
| `LibFopSLop.Client/Rlv/RlvClient.Offers.cs` | Give to `#RLV`: object folder offers named `#RLV/~name` moved under `#RLV` once accepted. |
| `LibFopSLop.Client/Rlv/RlvInventoryMapBuilder.cs` | Builds the engine's `InventoryMap` from the `#RLV` tree, the Current Outfit Folder and the scene's attachments. |
| `LibFopSLop.Client/Rlv/IRlvHost.cs` | What only an application can supply (camera, environment and debug settings, its own sit/stand flow). |
| `LibFopSLop.Avalonia/ViewModels/MainViewModel.Rlv.cs` | The viewer's part: preference, hidden command lines, names, location, window gates, diagnostics. |
| `LibFopSLop.LiveTests/Features/RlvChecks.cs` | `--feature rlv`: a relay script drives the whole path in-world. |

## Using it from the library

```csharp
client.Rlv.Enabled = true;                       // off by default; turning it off drops every restriction
client.Rlv.RestrictionChanged += (restriction, added) => { };
client.Rlv.CommandProcessed += result => { };     // one per command of a script's message
var allowed = client.Rlv.Permissions.CanFly();    // every check the engine knows
```

- Commands are read from nearby chat of kind `Owner` from an object, starting with `@`. The session must be
  created with `receiveNearbyChat: true`. `client.Rlv.IsCommand(chat)` tells an application which lines to hide.
- A line of three characters or fewer is not a command. A message is lower-cased as a whole (options too, so
  folder paths, group names and setting names reach the callbacks in lower case and are matched
  case-insensitively) and split on `,`, empty parts skipped; each command is handled alone and reported
  through `CommandProcessed`. Commands of one message run in order, one message at a time.
- A command is filed under the root of the sender's linkset, so a command from a child prim of an attachment
  locks and clears with the attachment.
- Restrictions belong to one login and are dropped on a new session. When one of the agent's attachments is
  killed while the avatar stays in the region, its restrictions go a second later (unless it reappears or the
  avatar changed region meanwhile). Every 15 s the client also checks that the objects holding restrictions
  still exist: one that was seen in the scene loses its restrictions after two missed checks, one that was
  never seen after twenty. Counters reset on a region change. A vanished object is cleared as if it had sent
  `@clear`: listeners hear one `/clear`, not each restriction.
- Instant message queries (`RlvClient.ImQueries.cs`): an IM whose whole text is `@stopim`, `@version`,
  `@getblacklist`, `@list` or `@except` is answered and not shown (`IsInstantMessageQuery` tells the host) when
  `AnswerInstantMessageQueries` is set; `@stopim` from a resident `@startim` forbids is answered either way and
  ends the conversation (`IRlvHost.InstantMessageSessionEnded`). `@list` and `@except` are sent only after
  `IRlvHost.ConfirmRestrictionListAsync` agrees.
- Replies go out with `ChatClient.SendChannelReplyAsync`, shouted (100 m) as RLV viewers do: an empty reply
  is still sent (the script gets its listen event, verified live), and a long one is cut to 1023 bytes on a
  positive channel and 255 on a negative one, on a character boundary.

### Enforcement

While RLV is on and `EnforceRestrictions` is true (the default), the feature clients refuse what the
restrictions forbid. The check runs before anything is sent and throws `RlvRestrictedException`
(`Behaviour` names the restriction). Force commands from scripts run inside a scope where these checks do not
apply; a host that hands a force command to another thread wraps it in `RunAsForceCommandAsync`. The engine
decides beforehand, by the reference rule that only another object's restriction refuses a force command
(the issuer's own never does): `@unsit`, `@sitground`, `@tpto` and `@setgroup` follow it, and `@sit:<uuid>`
checks `@sit`, `@unsit` and `@standtp` from every object as the reference does. Force wear skips items the
wear locks forbid, whoever holds them (`RlvCommandProcessor.CanForceWear`): locked folders, layers and attach
points, and a replace that would take off something locked. A line's force wear and removal are sent together
when it ends, removals first; wearing an item that is still on cancels its queued removal (`BeginLine`/`EndLineAsync`
for hosts that pass a line one command at a time). Folder links in a shared folder fold their target's items in
for force wear and removal (`RlvSharedFolder.FoldedItems`), and a link whose target says "nostrip" is kept.
The camera restrictions reach the viewer's camera through `WorldCamera.SetRlvLimits` (distance and field-of-view
limits, the focus lock, scripted offsets) and mouselook follows `CameraRestrictions.CanMouselook`. The drawn effects
(`@setoverlay`, `@setsphere`) are state in `Service.Effects` (`RlvVisualEffects`), read by
`WorldViewport.RlvEffects.cs` every frame.
`@getdebug`/`@setdebug` follow the reference's short list (`RlvDebugSettings`); the viewer answers them and
applies `RenderResolutionDivisor`. `@setenv`/`@getenv` sky values map onto the personal sky
(`LibFopSLop.Avalonia/World/RlvSkyCommands.cs`), `preset`, `daycycle` and
`asset` load a settings item, and `@setenv` closes and locks the environment windows.
The user's settings (`RlvSettings`, on `RlvService.Settings`: OOC chat, ellipsis, forbid give-to-`#RLV`, no setenv,
shared wear, temporary attachments, hiding locked layers and attach points from scripts, typing while redirected,
clicks through `@touchthis` objects) default to the reference's values and are set from Preferences.
`@setgroup=force` changes the active group at most
once a minute (one more for the object holding `@setgroup`), and while `@setgroup` is held an active group that
changes anyway is put back (`RlvClient.Groups.cs`).

| Call | Restrictions applied |
| --- | --- |
| `Chat.SendNearbyAsync` | Not refused but rewritten by `RlvChatFilter` (below). |
| `Chat.SendDirectAsync`, `Groups.SendChatAsync` | `@sendim`, `@sendim_sec`, `@sendimto` (group chat by group name or `allgroups`). |
| `Movement.SetFlyingAsync(true)` | `@fly`. Stopping is always allowed. |
| `Movement.SetInputAsync`, `PulseAsync`, `JumpAsync` | `@jump`: the up control is dropped while not flying (not refused). |
| `Movement.SetRunningAsync` | Turning on: `@alwaysrun`, or `@temprun` for the `temporary` overload (tap-tap and analog runs). |
| `Gestures.PlayAsync` | `@sendgesture`. |
| `Movement.StandAsync` | `@unsit` while seated. |
| `Movement.SitOnGroundAsync` | `@sit`, and `@unsit` while seated. |
| `Movement.SitOnAsync` | `@sit`; `@unsit` or `@standtp` while seated; `@sittp` and `@fartouch` by distance to the object. |
| `Movement.TeleportWithinRegionAsync` | `@unsit` while seated; `@sittp` and `@tplocal` by 3D distance (1.5 m when no distance is given); 256 m or more on the ground plane counts as a location teleport (`@tploc`). |
| `Teleport.ToRegionAsync` | `@tploc`, or in the current region the rules of `Movement.TeleportWithinRegionAsync`; `@unsit` while seated. |
| `Teleport.ToLandmarkAsync` | `@tplm`; the teleport home (empty id) only when both `@tplm` and `@tploc` are set; `@unsit` while seated. |
| `Teleport.ToLureAsync` | `@tplure` with its exceptions, by the offer's sender; `@unsit` while seated. A godlike lure is never refused. |
| `Objects.RequestTouchAsync`, `BeginGrabAsync`, `DragAsync` | `@touchall`, `@touchworld`, `@touchthis`, `@touchme`, `@touchattach*`, `@touchhud`, `@fartouch`, `@interact`, by where the object is (world, own attachment, HUD, someone else's attachment). |
| `Objects.CreateAsync`, `RezInventoryAsync`, `RezFromNotecardAsync`, `RezTaskInventoryAsync` | `@rez`, `@interact`. |
| `Objects.AttachAsync` | `@addattach`. |
| `Objects.DetachAttachment*`, `DropAttachment*` | `@detach`, `@remattach`, locked folders, by the attachment's inventory item. |
| `Appearance.AddItem(s)Async`, `AttachItemAsync`, `ReplaceItemAsync` | `@addoutfit`, `@addattach` (the point asked for, else the one in the item's or its folder's name, else any free one), `@attachthis` and the other folder locks, `@unsharedwear`, `@sharedwear`; with replace also the locks that hold what would come off (a locked attachment on an unknown point is kept instead). |
| `Appearance.RemoveItem(s)Async`, `TakeOffFolderAsync`, `ApplyFolderAsync(Replace)` | `@remoutfit`, `@remattach`, `@detach`, `@detachthis` and the other folder locks, `@unsharedunwear`, `@sharedunwear`. |
| `Groups.ActivateAsync` | `@setgroup`. |
| `Objects.BuyAsync`, `Money.PayObjectAsync` | `@buy`. |
| `Money.GiveAsync` (to a resident) | `@pay`. |
| `Objects.DeleteAsync`, `DeRezAsync` (take, trash, return) | `Rlv.CanDeleteOrReturn`: the object must be editable; under `@edit`/`@rez` only objects the user does not own, modify or own by group; under `@unsit` not the seat. A copy (`TakeCopyAsync`, acquire) is only kept off the seat. |
| `Objects.SetTransformAsync`, `SetTransformsAsync`, `SetPartTransformAsync` | The seat under `@unsit`/`@sittp`. |
| `Objects.Insert*Async` (inventory into an object) | A locked worn attachment, and the seat under `@unsit`/`@sittp`. |
| `Inventory.OfferItemAsync`, `OfferFolderAsync` | `@share`, `@share_sec`, except to `@share:<uuid>` exceptions (`Rlv.CanShare`). |
| `Scripts.ReplyDialogAsync`, `SubmitTextAsync` | `@sendchat` when the dialog answers on channel 0 (the dialog is dismissed with no reply). |
| `Chat.SendConferenceMessageAsync` | `@sendim`, `@sendimto` for every other participant. |
| `Chat.SendTypingAsync(true)` | Not sent under `@redirchat`. |
| Group chat invitations | Not taken while `@recvim` blocks the group. |
| Do Not Disturb reply | Sent only to senders `@recvim` lets through. |
| `Scripts.AnswerPermissionsAsync` | Attach under a full `@addattach` lock and teleport under `@tploc` are never granted. |

What is a matter of display is left to the application, with `Permissions` and these helpers:
`FilterIncomingChat` (`@recvchat`, `@recvemote` and their variants, for avatars and for objects other than
the wearer's own attachments; owner-say and region-say-to text pass), `FilterIncomingInstantMessage`
(`@recvim`), `PreviewNearbyChat` (what a typed line becomes, for the local echo), `GetTeleportHandling`,
`CanEdit`, `CanTouch`, `CanSitOn`, `CanTeleportLocally`, `CanRemoveItemAsync`, `IsHeldInSeat`.

Teleport offers and requests are handled by the client itself: one the restrictions forbid (`@tplure`,
`@tprequest`, or `@unsit` while seated) is declined and its sender gets an automatic reply; one that
`@accepttp` or `@accepttprequest` covers is accepted (the offer is taken, the request is answered with an
offer). An instant message hidden by `@recvim` is answered with an automatic reply. The distance options
(`@recvim:<min>[;<max>]`, the same for `@sendim` and `@startim`) let through residents inside the range: the
largest minimum to the smallest maximum over every object, a resident out of view counting as infinitely far,
as the reference's modifiers combine. The client measures from the avatar when it is in view, otherwise from
the region's coarse map rows. `@shownametags:<distance>` shows tags closer than the smallest distance given
(`CanShowNameTags(id, distance)`; the viewer asks for each tag through the viewport's `NameTagPermit`).
Automatic replies use the do-not-disturb dialog so the other viewer does not answer them in turn. A notice the
grid adds under the sender's name (`NoticeId` set, such as the scripted-agent disclosure) is not answered. The
decline dialog sent for a refused offer did not reach a peer client live, so the automatic reply is what tells
the sender.

A folder an object offers under the name `#RLV/~name` (give to `#RLV`) still waits for the user's answer.
When it is accepted through `Inventory.RespondToOfferAsync`, the client sends it into `#RLV`, moves it to the
path the name gives and renames it to the last part, then notifies `accepted_in_rlv inv_offer <path>`; a
decline notifies `declined inv_offer <name>` (`RlvClient.Offers.cs`).

With RLV on, a login starts at the last location when the previous session ended with `@tploc` held or the
avatar held in its seat (and for an account seen for the first time, as in the reference), whatever start
location was asked for (`ViewerSettings.RlvLoginLastLocation`, `MainViewModel.RlvLoginStartLocation`).

### Chat rules (`RlvChatFilter`, `Service.Chat`)

- Volume: `@chatnormal` turns normal chat and shouts into whispers; `@chatshout` turns shouts into normal
  chat; `@chatwhisper` turns whispers into normal chat.
- `@sendchat`: public chat is replaced by `...`, except a line starting with `/` of at most seven characters,
  text wrapped in `((` `))`, and emotes. An emote (`/me ` or `/me'`) containing any of `"()*=^_?~`, ` -`, `- `
  or `''` is replaced by `...`; otherwise it is cut to 20 characters or at its first full stop, unless
  `@emote=add` lifts that. `@emote` is an exception: by itself it never blocks an emote.
- `@redirchat` / `@rediremote`: the line goes to the listed channels (those `@sendchannel` leaves open) and
  not to public chat. Chat that `@sendchat` would let through unchanged is not redirected.
- Other channels: `@sendchannel` with its exceptions, `@sendchannel_sec`, `@sendchannel_except`. The debug
  channel follows the public chat restrictions.
- Incoming: chat the user may not receive is shown as `...` (an emote as `/me ...`); `((text))` stays readable.

### The `#RLV` inventory map

`RlvInventoryMapBuilder.Build` takes the `#RLV` folder fetched with its descendants, the Current Outfit
Folder and the avatar's attachments from the scene. An item's id is the real item's id; a link inside `#RLV`
appears with its target's id and `IsLink`. Worn state comes from the outfit links (the low byte of a
wearable's flags is its type) and from the scene attachments (point and object id). Worn things outside
`#RLV` are "external items", including an attachment the outfit folder does not list yet. Caches: the tree
15 s, the outfit 2 s, the search for a missing `#RLV` folder at most once a minute;
`InvalidateInventory()` drops them.

## Protocol facts settled against the references

- `@getsitid` answers the null UUID (`00000000-0000-0000-0000-000000000000`) when not seated, never the text
  `NULL_KEY`, and names the seat's root.
- `@tpto:x/y/z=force` takes global grid coordinates; the four-part form `region/x/y/z` is region-local.
- `@setrot` turns to the direction `(sin a, cos a, 0)`, the angle in radians clockwise from north.
- `@clear=<filter>` and `@getstatus=<filter>` match the filter against `behaviour[:option]`, so
  `@clear=<uuid>` takes back the exceptions naming that key.
- `@notify` reports every add or remove a script sends, also one that failed or changed nothing, as
  `/behaviour[:option]=<param as sent>` (`=n`, `=add`, `=y`, `=rem`). The listener's filter is a
  case-insensitive substring test on `behaviour[:option]` only, so `@notify:<ch>;tploc=add` hears its own add.
  Restrictions taken back by `@clear` are not reported one by one; listeners hear `/clear` or
  `/clear:<filter>`.
- `@tpto:x/y/z=force`: under 256 m away on the ground plane it is a local teleport (`@sittp`, `@tplocal`,
  3D distance) and `@tploc` does not apply; further, it is a location teleport. The region form is placed with
  the region's corner from `IRlvQueryCallbacks.TryGetRegionOriginAsync` (the client asks the map) and follows the
  same rule; a region that cannot be found counts as a location teleport.
- `@adjustheight:<cm>=force` sets a plain hover offset; `@adjustheight:<pelvis to foot>;<factor>[;<m>]=force`
  sets `(given − the avatar's pelvis to foot) × factor + offset`, clamped to ±3 m, where the region allows hover
  offsets. The viewer measures pelvis to foot from the shaped skeleton; the library alone applies only the
  one-number form. A number that does not parse fails the command.
- Numbers in options are parsed and written with the invariant culture.
- Version strings: `RestrainedLove viewer v3.4.3 (RLVa 2.4.2)`; `@versionnum` answers the specification
  version `3040300` and `@versionnum:impl` the implementation `2040213` (until 2026-12-23 `@versionnum` gave
  the implementation number, which scripts comparing against 3xxxxxx read as an old viewer).
- `@getattachnames` and its relatives list points in attachment-id order with their avatar_lad.xml names; the
  `:<group>` option takes `head`, `torso`, `arms`, `legs` or `hud` (avatar_lad.xml groups 2, 6, 0/1/3/4, 5/7
  and 9; the reference's table still maps index 8, now the extra Bento points, to `hud`). An unknown group
  lists every point.

## Viewer

- Preferences > Chat: "Let scripts in my objects restrict and control the viewer (RLV)" (`RlvEnabled`, off
  by default) and "Show RLV command lines in nearby chat" (`RlvShowCommands`). Turning RLV off removes every
  restriction.
- "RLV restrictions…" (beside Debug settings) lists the restrictions, exceptions, locks and limits with the object
  behind each, and has a console that runs a command as if one of your objects had sent it.
- A blocked action says why in the transcript (`RlvClient.ActionBlocked`), once per few seconds for a repeated try.
  Wearing a folder leaves out what is forbidden and keeps on what is locked.
- Command lines are left out of nearby chat. The local echo shows what was sent (`...`, a shortened emote, the
  quieter volume) and nothing for redirected chat. `/me` lines are chat, not local commands.
- `@shownames`: residents appear under a neutral stand-in, stable per resident for the session, wherever the world
  names them (tags, Nearby, maps, tooltips, owners, chat). Friends list and conversations keep names, and so does
  someone who gets in touch unless they are nearby with no conversation open. Opening a hidden resident's profile
  or a new IM from the world is refused. `MainViewModel.RlvNames.cs` holds the rules: `DisplayNameFor` masks,
  `ResidentNameFor` does not, and nothing sent to the grid may use a stand-in (`UnhiddenName`).
- `@shownametags`: name tags are not drawn. `@showloc`: region, parcel and position read `(Hidden)`, map labels are
  gone, and About Land, Region details, a landmark here and a new pick are refused.
- `@showinv`, `@showworldmap`, `@viewnote`, `@viewscript`, `@viewtexture`, `@edit*`: the window does not open
  and a notice says why.
- `@showhovertext*`: floating text is filtered per prim (`WorldHoverTextFilter`). Under `@showloc`/`@shownames`,
  region, parcel and nearby residents' names inside object chat, object IMs, system alerts and shown hover text
  are replaced (`RlvTextFilter`, `MainViewModel.RlvFilterText`); teleport history is not recorded under `@showloc`. `@showself` leaves the own
  avatar and its worn objects undrawn, `@showselfhead` the head parts and head-point attachments.
- `@buy` disables the Buy and object Pay entries and drops Buy/Pay click actions (touch cursor instead); `@pay`
  disables Pay on residents; the pay window's message box is locked when the resident may not be sent an IM.
- `@startim` also covers conferences: everyone asked, at the start or later, must be allowed (`DemandStartConference`).
- `@startim`/`@startimto`: a new IM conversation is refused at the one place the viewer opens one (profile, lists,
  menus, `/im`); one already open can still be shown. `@shownearby` empties the nearby people list and says why,
  as does the `/who`-style summary; `@showminimap` hides the Nearby panel's local map. `@viewscript` covers
  scripts opened from an object's contents, `@viewtexture` textures embedded in notecards. `@share` refuses
  inventory dropped on a resident before it is sent.
- Force sits and stands go through the viewer's own sit/stand flow (`RlvViewerHost`), so the seat state and
  status line follow them; a script's outfit change refreshes the inventory window's worn state.
- Diagnostics: `GET /rlv` (state, restrictions, what they allow, the last 50 commands), `rlvEnable`
  (`enabled`), `rlvWindow`, `rlvCommand` (`command`, optional `sender`, `senderName`); events are in category `rlv`.

## Verification

- `dotnet test LibFopSLop.Rlv.Tests` (766) and `RlvClientTests` in `LibFopSLop.Tests` (47: inventory map,
  reply truncation, enforcement, chat preview, object chat filter, teleport handling, group matching and
  throttle, give-to-`#RLV` offer names, IM queries and the restriction list, auto-response, typing and dialog
  gates, blocked objects, script permissions, split redirected chat, reattach timing, movement, rename on wear).
- `dotnet run --project LibFopSLop.LiveTests -- --feature rlv --location "Sandbox Island/172/154/27"`: a
  script relays commands and echoes replies. It confirms the version replies, `@getstatus`, `@notify`,
  `@getinv`, `@getoutfit`, `@getattach` (with `@getoutfitnames` and `@getattachnames` agreeing with them),
  `@getheightoffset` (also after `@adjustheight:12=force`, the hover height then put back), `@versionnum:impl`, `@getcommand`, `@getsitid`, an empty reply reaching the script,
  `@sitground`, `@unsit`, `@tpto` (and the region form a few metres away, held by `@tplocal` and let through
  `@tploc` set by a second source), `@fly=force` and `@fly:false=force` (the simulator's fly animation starts
  and stops, with the relay's own `@fly=n` held), `@setgroup:<prefix>=force` and the active group put back
  while `@setgroup` is held, `@sit:<uuid>=force` onto the relay and `@standtp` bringing the avatar back on
  `@unsit=force` past `@tploc`, `@clear`, the 17-layer `@getoutfit` reply, a `@notify` listener hearing its
  own add and the `/unworn` and `/worn` notices for a clothing layer taken off and put back; a folder the
  script gives as `#RLV/~name` landing under `#RLV` once accepted (then purged); an IM from the nearby peer
  hidden under `@recvim:60` and let through under `@recvim:0;60`; the relay's take-controls and attach request
  granted with no dialog under `@acceptpermission` and its teleport request answered with nothing under
  `@tploc`; the peer's `@stopim` answered under `@startim` and its `@list` refused, then sent once the host
  agreed; with Do Not Disturb on, a blocked peer getting only the RLV reply; NopBot's group chat raising no
  invitation under `@recvim`, and one once lifted; that a peer hears `...` for restricted chat and the
  `((text))` exception; that redirected chat reaches only the script; that the script's own chat shows as
  `...` under `@recvchat` while its owner-say does not; that fly, teleport, touch, rez, group, IM, stand,
  wear, remove, detach, buy, pay and channel-0 dialog answers are refused (NopBot hears no dialog answer); and
  that a peer whose instant message is hidden, or whose teleport offer is refused, receives the automatic
  reply (one per message: the grid's own notice is not answered) while the restricted avatar stays where it
  is. The outfit checks refuse before sending, so the account's outfit is not changed. Last, the watchdog: a
  copy of the relay is taken into a fresh `#RLV/~rlvwear...` folder and worn (rename on wear gives it
  ` (tail tip)`) and linked into the outfit; `@detachall:<folder>=force` takes it off (link gone) and
  `@attach:<folder>=force` puts it back on the tail tip (linked again); an ObjectDetach and re-wear unlink and
  relink it; one line that detaches and re-attaches its folder leaves it on as the same object; moved into a
  folder outside `#RLV` and reached through an `#RLV/~rlvlink...` folder link, it is
  taken off and put back by force commands on the link's folder, and kept on once that folder says "nostrip".
  A gesture in a scratch `#RLV` folder is activated and deactivated by force commands on its folder. Locked by its own `@detach=n`, it then detaches itself and the client attaches it again; the copy
  and its folder are deleted at the end and no outfit link is left.
- Viewer, live in Ahern through `rlvCommand`: filtered echo, emote cut to 20 characters, shout sent as normal
  chat, teleport and stand refused with a message, `(Hidden)` region, name tags off, `@clear` restoring all;
  `@adjustheight` from the measured pelvis to foot; `@setrot` in third person and mouselook; flying, running and
  open windows ended by restrictions as they arrive.
