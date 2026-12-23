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
| `LibFopSLop.Rlv.Tests/` | That library's test suite (639 tests). `Mocking/Mock.cs` is a small in-repo stand-in for the mocking package the suite was written against, so no package was added. |
| `LibFopSLop.Client/Rlv/RlvClient.cs` | `client.Rlv`: reads owner-say and IM commands, runs the engine, expires restrictions of objects that are gone, sends `@notify` reports for seat and attachment changes. |
| `LibFopSLop.Client/Rlv/RlvClient.Callbacks.cs` | The engine's callbacks on top of the feature clients: replies, teleport, sit, wear, detach, group, and the `#RLV` inventory map with its caches. |
| `LibFopSLop.Client/Rlv/RlvClient.Enforcement.cs` | The checks the feature clients call before a restricted action, and the public `Can...` helpers. |
| `LibFopSLop.Client/Rlv/RlvClient.Messages.cs` | Teleport offers and requests, hidden instant messages, incoming chat filtering. |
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
- A message is lower-cased and split on `,`; each command is handled alone and reported through
  `CommandProcessed`. Commands of one message run in order, one message at a time.
- Restrictions belong to one login and are dropped on a new session. Every 15 s the client checks that the
  objects holding restrictions still exist: one that was seen in the scene loses its restrictions after two
  missed checks, one that was never seen after twenty. Counters reset on a region change.
- `@version`, `@versionnew`, `@versionnum`, `@getblacklist` sent as an instant message are answered only when
  `AnswerInstantMessageQueries` is set.
- Replies go out with `ChatClient.SendChannelReplyAsync`: an empty reply is still sent (the script gets its
  listen event, verified live), and a long one is cut to 1023 bytes on a positive channel and 255 on a negative
  one, on a character boundary.

### Enforcement

While RLV is on and `EnforceRestrictions` is true (the default), the feature clients refuse what the
restrictions forbid. The check runs before anything is sent and throws `RlvRestrictedException`
(`Behaviour` names the restriction). Force commands from scripts run inside a scope where these checks do not
apply; a host that hands a force command to another thread wraps it in `RunAsForceCommandAsync`.

| Call | Restrictions applied |
| --- | --- |
| `Chat.SendNearbyAsync` | Not refused but rewritten by `RlvChatFilter` (below). |
| `Chat.SendDirectAsync`, `Groups.SendChatAsync` | `@sendim`, `@sendim_sec`, `@sendimto` (group chat by group name or `allgroups`). |
| `Movement.SetFlyingAsync(true)` | `@fly`. Stopping is always allowed. |
| `Movement.StandAsync` | `@unsit` while seated. |
| `Movement.SitOnGroundAsync` | `@sit`, and `@unsit` while seated. |
| `Movement.SitOnAsync` | `@sit`; `@unsit` or `@standtp` while seated; `@sittp` and `@fartouch` by distance to the object. |
| `Movement.TeleportWithinRegionAsync` | `@unsit` while seated; `@sittp` and `@tplocal` by distance. |
| `Teleport.ToRegionAsync` | `@tploc`; `@unsit` while seated. |
| `Teleport.ToLandmarkAsync` | `@tplm`; the teleport home (empty id) only when both `@tplm` and `@tploc` are set; `@unsit` while seated. |
| `Teleport.ToLureAsync` | `@tplure` with its exceptions, by the offer's sender; `@unsit` while seated. A godlike lure is never refused. |
| `Objects.RequestTouchAsync`, `BeginGrabAsync`, `DragAsync` | `@touchall`, `@touchworld`, `@touchthis`, `@touchme`, `@touchattach*`, `@touchhud`, `@fartouch`, `@interact`, by where the object is (world, own attachment, HUD, someone else's attachment). |
| `Objects.CreateAsync`, `RezInventoryAsync`, `RezFromNotecardAsync`, `RezTaskInventoryAsync` | `@rez`, `@interact`. |
| `Objects.AttachAsync` | `@addattach`. |
| `Objects.DetachAttachment*`, `DropAttachment*` | `@detach`, `@remattach`, locked folders, by the attachment's inventory item. |
| `Appearance.AddItem(s)Async`, `AttachItemAsync`, `ReplaceItemAsync` | `@addoutfit`, `@addattach`, `@attachthis` and the other folder locks, `@unsharedwear`, `@sharedwear`. |
| `Appearance.RemoveItem(s)Async`, `TakeOffFolderAsync`, `ApplyFolderAsync(Replace)` | `@remoutfit`, `@remattach`, `@detach`, `@detachthis` and the other folder locks, `@unsharedunwear`, `@sharedunwear`. |
| `Groups.ActivateAsync` | `@setgroup`. |

What is a matter of display is left to the application, with `Permissions` and these helpers:
`FilterIncomingChat` (`@recvchat`, `@recvemote` and their variants), `FilterIncomingInstantMessage`
(`@recvim`), `PreviewNearbyChat` (what a typed line becomes, for the local echo), `GetTeleportHandling`,
`CanEdit`, `CanTouch`, `CanSitOn`, `CanTeleportLocally`, `CanRemoveItemAsync`, `IsHeldInSeat`.

Teleport offers and requests are handled by the client itself: one the restrictions forbid (`@tplure`,
`@tprequest`, or `@unsit` while seated) is declined and its sender gets an automatic reply; one that
`@accepttp` or `@accepttprequest` covers is accepted (the offer is taken, the request is answered with an
offer). An instant message hidden by `@recvim` is answered with an automatic reply. Automatic replies use the
do-not-disturb dialog so the other viewer does not answer them in turn. A notice the grid adds under the
sender's name (`NoticeId` set, such as the scripted-agent disclosure) is not answered. The decline dialog sent
for a refused offer did not reach a peer client live, so the automatic reply is what tells the sender.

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
- Numbers in options are parsed and written with the invariant culture.
- Version strings: `RestrainedLove viewer v3.4.3 (RLVa 2.4.2)`, number `2040213`.

## Viewer

- Preferences > Chat: "Let scripts in my objects restrict and control the viewer (RLV)" (`RlvEnabled`, off
  by default) and "Show RLV command lines in nearby chat" (`RlvShowCommands`). Turning RLV off removes every
  restriction.
- A blocked action shows the exception's message in the transcript, like any failed action.
- Command lines are left out of nearby chat. The local echo shows what was sent (`...`, a shortened emote, the
  quieter volume) and nothing for redirected chat. `/me` lines are chat, not local commands.
- `@shownames`: residents in nearby chat appear under a neutral stand-in, stable per resident for the
  session. `@shownametags`: name tags are not drawn. `@showloc`: the region and parcel names read `(Hidden)`.
  `@showinv`, `@showworldmap`, `@viewnote`, `@viewscript`, `@viewtexture`, `@edit*`: the window does not open
  and a notice says why.
- Force sits and stands go through the viewer's own sit/stand flow (`RlvViewerHost`), so the seat state and
  status line follow them; a script's outfit change refreshes the inventory window's worn state.
- Diagnostics: `GET /rlv` (state, restrictions, what they allow, the last 50 commands), `rlvEnable`
  (`enabled`), `rlvCommand` (`command`, optional `sender`, `senderName`); events are in category `rlv`.

## Verification

- `dotnet test LibFopSLop.Rlv.Tests` (639) and `RlvClientTests` in `LibFopSLop.Tests` (19: inventory map,
  reply truncation, enforcement, chat preview, teleport handling).
- `dotnet run --project LibFopSLop.LiveTests -- --feature rlv --location "Sandbox Island/172/154/27"`:
  a script relays commands and echoes replies. It confirms the version replies, `@getstatus`, `@notify`,
  `@getinv`, `@getoutfit`, `@getattach`, `@getsitid`, an empty reply reaching the script, `@sitground`,
  `@unsit`, `@tpto`, `@clear`; that a peer hears `...` for restricted chat and the `((text))` exception; that
  redirected chat reaches only the script; that fly, teleport, touch, rez, group, IM, stand, wear, remove and
  detach calls are refused; and that a peer whose instant message is hidden, or whose teleport offer is
  refused, receives the automatic reply (one per message: the grid's own notice is not answered) while the
  restricted avatar stays where it is. The outfit checks refuse before sending, so the account's outfit is
  not changed.
- Viewer, live in Ahern through `rlvCommand`: filtered echo, emote cut to 20 characters, shout sent as normal
  chat, teleport and stand refused with a message, `(Hidden)` region, name tags off, `@clear` restoring all.
