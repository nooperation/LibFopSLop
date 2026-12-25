# RLV todo: finished items

Items finished from `docs/rlv-todo.md`, with what was done and how it was checked. "The reference" is the RLVa
2.4.2 implementation whose version string we report; other open viewer forks are an alternate place to look
for Second Life logic.

## 2026-12-23

- **RE3 `@getoutfit` is one layer short.** The reply now has 17 characters, `universal` last
  (`RlvGetRequestHandler.ProcessGetOutfit`). Layer names already parsed `universal`. Live:
  `00000000011111000`.
- **RE4 Force commands checked against the wrong holders.** `RlvPermissionsService` gained issuer-exempt
  checks (`CanUnsit(sender)`, `CanSitGround(sender)`, `CanTpLoc(sender)`, `CanSetGroup(sender)`,
  `CanTeleportLocally(distance, sender)`, `IsRestricted`, `IsRestrictedBy`). `@unsit=force` does nothing and
  succeeds when not seated, and is refused only by another object's `@unsit`. `@sitground=force` is refused by
  another object's `@sit`, or its `@unsit` while seated; the client stands up first when seated on an object.
  `@sit:<uuid>=force` checks `@sit`, `@unsit` and `@standtp` from every object (the reference does too), no
  longer `@interact`, and a null UUID is a ground sit. `@tpto` asks the new
  `IRlvQueryCallbacks.TryGetGlobalPositionAsync` (default: unknown): under 256 m on the ground plane it is a
  local teleport (`@sittp`, `@tplocal`, 3D) and `@tploc` does not apply; otherwise, and for the region form,
  another object's `@tploc` refuses it; `@unsit` from another object refuses it only while seated.
  `@setgroup=force` is refused by another object's `@setgroup`. Left open: force wear (RE5) and the seat
  position for `@standtp` (RC3). Tests: 20 new or rewritten cases in `TpToCommandTests`, `UnsitCommandTests`,
  `SitGroundCommandTests`, `SitCommandTests`, `SetGroupCommandTests`. Live `--feature rlv`: `@sitground`,
  `@unsit`, `@tpto` still observed.
- **RE6 Notifications that should not be sent.** `RlvRestrictionManager.NotifyCommand` sends
  `/behaviour[:option]=<param as sent>` for every add or remove a script sends (failed or duplicate included),
  with the filter tested case-insensitively on `behaviour[:option]`. `@clear` removes silently and sends only
  `/clear[:filter]`; a vanished object's restrictions go silently and listeners hear one `/clear` per object
  (the reference runs an internal `@clear` from the object). `RlvService.SendNotification` matches its filter
  case-insensitively on the text after `/`. Live: a `@notify:<ch>;tploc` listener hears its own add.
- **RE9 `@tplocal` default.** 1.5 m without a distance, measured in 3D; 256 m or more on the ground plane is a
  location teleport (engine `@tpto` and the client's `TeleportWithinRegionAsync` check). Distance limits for
  `@tplocal`, `@sittp`, `@fartouch` now take the smallest distance given, a bare restriction meaning the
  default only when no other gives one (before, a bare one forced the default).
- **RE10 Whole command lowercased.** `RlvService.ProcessMessage` lowercases the line, ignores lines of three
  characters or fewer and skips empty parts. Folder paths, region names (`MapClient.GetRegionAsync`) and group
  names already matched case-insensitively; the `@recvim:<group>` style option comparison was made so.
  `@setdebug_*`/`@setenv_*` names and values now reach the host in lower case (no host implements them yet;
  RH2).
- **RE2 Test gaps found by mutation.** `@sitground=force` and `@unsit=force` tests now verify the action call.
- **RC6 Replies are said, not shouted.** `ChatClient.SendChannelReplyAsync` shouts, as the reference's
  `RlvUtil::sendChatReply` does (`CHAT_TYPE_SHOUT`) for replies, notifications and redirected chat.
- **RC8 Restrictions of a detached attachment.** `RlvClient.PumpDetachesAsync` watches
  `WorldObjectChangedEvent` removals of the agent's own attachments in the current region and clears their
  restrictions a second later unless the object reappears or the region changed (a border crossing can kill
  attachments in the region being left). Commands are filed under the sender's linkset root
  (`ResolveCommandSender`), so a child prim's `@detach=n` locks the attachment it belongs to. Not handled: an
  attachment dropped to the ground keeps its restrictions in the reference (only the `@detach` lock goes);
  here they are cleared.
- **RC13 (part) Command intake.** Owner-say lines of three characters or fewer are not read as commands.
- **RE7 Restrictions one object may hold at a time.** `@setdebug` and `@setenv` adds are refused while any
  object holds them (`RlvRestrictionManager.IsSingleHolderRestriction`); `@setcam` joins the list when the
  engine learns it (RE11). Test: `SingleHolderRestriction_SecondObjectIsRefused`.
- **RE8 Touch rule.** `RlvPermissionsService.CanTouch` follows the reference: `@touchme` from the touched
  linkset (commands are filed under the linkset root, RC8) overrides every other touch restriction;
  `@touchall` skips HUDs; `@fartouch` applies to rezzed objects and other avatars' attachments only, with the
  1.5 m default when no distance is given (a bare `@fartouch=n` used to throw on the first touch: `Max()` of
  no values); `@touchattach:<uuid>` is an exception naming an attachment or its wearer;
  `@touchattachother:<wearer>` blocks that wearer's attachments; `@interact` no longer reaches HUDs. Kept on
  purpose: `@touchhud:<uuid>=n` blocks that HUD (RD1) and `@interact` still refuses touches (RD4). Tests:
  `TouchRulesTests`, `InteractRestrictionTests`.
- **RE5 (part) Force wear honours the wear locks.** `RlvCommandProcessor.CanForceWear`, for every issuer as in
  the reference: an item in a locked folder (`@attachthis`, `@attachallthis`, `@sharedwear`), of a locked
  layer (`@addoutfit`) or for a locked attach point (`@addattach`) is skipped; a replace is skipped when it
  would take off a locked item (`@remoutfit`, `@remattach`, `@detach`, folder locks), while an add is still
  allowed; a second clothing item of one layer in the same command is added, and body parts always replace.
  The engine learns an unworn item's layer from the new `RlvInventoryItem.WearableType`, which the client's
  map builder fills from the inventory flags. Tests: `ForceWearLockTests`.
- **RC9 (part) `@setgroup` client rules.** `RlvClient.Groups.cs`: group and role names match by
  case-insensitive prefix with an exact match winning, else the last partial; one change per minute, plus one
  for the object holding `@setgroup`; while `@setgroup` is held an outside change of active group is put back
  (to none when the user has left the remembered group). Tests:
  `SetGroupMatchesNamesByPrefixWithExactMatchesWinning`,
  `SetGroupChangesAreThrottledWithOneExtraForTheHolder`. Live observation is still open (RC9).
- **RC14 Incoming chat from objects.** `RlvClient.FilterIncomingChat` now filters objects under `@recvchat`
  and `@recvemote` as the reference does, except the wearer's own attachments and HUDs, and never owner-say or
  region-say-to text (an unseen object counts as not the wearer's). Live: the rlv check has the relay script
  `llSay` a line under `@recvchat=n`; the client shows it as `...` while the script's owner-say stays readable
  (2026-12-23, Sandbox Island). Test: `RecvChatFiltersObjectsButNotOwnerSayOrRegionSayTo`.
- **RE13 (part) Queries.** `@getattachnames`, `@getaddattachnames`, `@getremattachnames` (optional group),
  `@getoutfitnames`, `@getaddoutfitnames`, `@getremoutfitnames` (`RlvGetRequestHandler.ProcessGetAttachNames`
  and `ProcessGetOutfitNames`: occupied, attachable or force-detachable points, and worn, wearable or
  force-removable layers, never body parts), `@getheightoffset` (hover offset × 100, two decimals; new query
  callback `TryGetHeightOffsetAsync`, the client answers from the session's hover height) and
  `@versionnum:impl`. `@versionnum` itself was wrong: it answered the implementation number `2040213` instead
  of the specification version `3040300`. Live (2026-12-23): outfit and attach names agree with `@getoutfit`
  and `@getattach`, height offset `0.00`, version numbers as above. Tests: `NamesQueryTests`,
  `VersionQueryTests`.
- **RE12 (part) `@fly` and attachment-group force commands.** `@fly[:true|false]=force` (also `1`/`0`):
  starting is refused when another object holds `@fly`, stopping never is; new action callback
  `SetFlyingAsync`, host hook `IRlvHost.SetFlyingAsync` (the viewer runs it through its fly button path, so
  `IsFlying` and the parcel fly check follow). `@remattach:<head|torso|arms|legs|hud>=force` (and `@detach:`)
  detaches every point of the group. Live (2026-12-23): `@fly=force` under the relay's own `@fly=n` makes the
  simulator report the fly animation and `@fly:false=force` ends it. Tests: `FlyCommandTests`,
  `RemAttach_ByGroup`.
- **RE13 (part) `@getcommand`.** `@getcommand[:<part>[;<any|add|force|reply>[;<separator>]]]` lists the
  restriction, force and reply names containing `<part>` (sorted, each once; default separator `;`), with the
  `setdebug_`/`getdebug_`/`setenv_`/`getenv_` families expanded to the settings the engine knows. A comma
  cannot be the separator (it splits the line into commands, as in the reference). Tests:
  `NamesQueryTests.GetCommand*`.
- **RC1 `@notify` for clothing.** The client's change notifier reads the worn layers again whenever the outfit
  version in the simulator's self appearance message moves, and reports each item taken off or put on
  (`ReportItemUnworn` / `ReportItemWorn`: `/unworn legally alpha`, `/worn legally alpha`). Live (2026-12-23):
  the rlv check takes badcoder's alpha layer off and adds it straight back under `@notify:<ch>;worn`; the relay
  hears both notices and the outfit ends as it started.
- **RC10 (part) Give to `#RLV` from objects.** `RlvClient.Offers.cs`: an object's folder offer whose text
  reads `'#RLV/~name...'  ( slurl )` (two to four path parts, the `~` right after `#RLV/`) is remembered; when
  the user accepts it, `Inventory.RespondToOfferAsync` sends it into `#RLV` instead of the chosen folder, then
  the client waits for the delivered folder (named `#RLV/~name`), makes the path's folders, moves it there,
  renames it to the last part and sends `accepted_in_rlv inv_offer <path under #RLV>`; a decline sends
  `declined inv_offer <offered name>`. The reference does not accept these offers by itself (the todo said it
  did): the user still answers. Live (2026-12-23): the relay script gives `#RLV/~<marker>`, badcoder accepts,
  the listener hears `/accepted_in_rlv inv_offer ~<marker>`, the folder is under `#RLV`, then purged. Test:
  `GiveToRlvOffersAreRecognisedByName`.
- **RE14 Distance options.** `@recvim`, `@sendim` and `@startim` take `<min>[;<max>]` (non-negative, at most
  two): the command is a restriction that lets through a resident inside the range, the largest minimum to
  the smallest maximum over all objects, out of view counting as infinitely far (the reference's modifiers,
  `RlvBehaviourRecvSendStartIMHandler` and `rlvCheckAvatarIMDistance`). `@shownametags:<distance>` is a
  restriction showing tags closer than the smallest distance (none: no tag), and `@shownametags:<uuid>` stays
  an exception. The client's `GetAvatarDistance` uses the avatar object or the coarse map row. Live
  (2026-12-23): the nearby peer's IM gets the automatic reply under `@recvim:60` and none under
  `@recvim:0;60`. Tests: `ImDistanceRestrictionTests` (11). Viewer tags per avatar remain under RV9.
- **RC16 Teleport edge cases.** Landmark, home (both `@tplm` and `@tploc` needed) and seated teleports were
  already refused by `DemandTeleportToLandmark`/`DemandLeaveSeatForTeleport`, and no teleport can start
  before login. New: the next login is forced to the last location while `@tploc` is held or the avatar is
  held in its seat (`ViewerSettings.RlvLoginLastLocation` per account, updated while connected with RLV on
  at login, on sit and stand and on restriction changes; an account with no entry is forced, the reference's
  default; RlvSettings::updateLoginLastLocation, llstartup.cpp). Live (2026-12-23): the flag followed
  `@tploc` (true, then false when lifted; `@unsit` while standing stays false), and after a logout in Dore a
  login asking for Ahern arrived in Dore.
- **RE11 (part) `@buy`, `@pay`, `@viewtransparent`, `@viewwireframe`, `@showself`, `@showselfhead`.** Known to
  the engine (no option; `CanBuy`, `CanPay`, `CanViewTransparent`, `CanViewWireframe`, `CanShowSelf`,
  `CanShowSelfHead`). The client refuses `Objects.BuyAsync` and `Money.PayObjectAsync` under `@buy` and
  `Money.GiveAsync` under `@pay` (RlvActions::canBuyObject/canPayObject/canPayAvatar; giving to a group is
  not covered by either). The viewer switches Wireframe and Highlight Transparent off when their restriction
  arrives, refuses turning them on with a transcript notice, and does not turn them back on when it lifts.
  Live (2026-12-23): `@buy` refused paying the relay object and `@pay` a payment (badcoder's own targets);
  in the viewer both views went off under the restrictions, stayed off when asked and after `@clear`, and
  turned on again by hand. Tests: `BuyPayViewRestrictionTests` (10).
- **RC12 IM queries.** `RlvClient.ImQueries.cs` (RlvHandler::processIMQuery): an online IM whose whole text
  is a query is answered and eaten (not shown, not refused under `@recvim`). `@stopim` from a resident that
  `@startim` forbids is always answered (auto-response "*** Session has been ended for the other party",
  host `InstantMessageSessionEnded` closes the tab with a notice); with `AnswerInstantMessageQueries` (viewer
  preference "Answer RLV queries other residents send by instant message", off by default; the reference's
  RLVaEnableIMQuery defaults on) `@stopim` otherwise answers "not under a @startim restriction", `@version`
  and `@getblacklist` go to the engine, and `@list`/`@except` ask the host (`ConfirmRestrictionListAsync`,
  the viewer's confirm dialog) and send the reference's list format (version, then each object's name and
  `  -> command` lines, behaviours or exceptions only, the `@except` hint after `@list`) as IMs split at line
  breaks, past the user's own `@sendim`; a refusal answers the reference's "mind your own business" text.
  Live (2026-12-23): NopBot's `@stopim` under `@startim=n` got the ended reply and the host saw the session
  end; `@list` was refused, then arrived as a list once the host agreed. Tests:
  `InstantMessageQueriesAreRecognisedAsTheReferenceDoes`,
  `RestrictionListIsFormattedPerObjectWithExceptionsApart`, `LongListsAreSplitAtLineBreaks`.
- **RC15 (part) Dialog answers on channel 0.** `Scripts.ReplyDialogAsync` and `SubmitTextAsync` dismiss the
  dialog without a reply and throw `RlvRestrictedException("sendchat")` when the dialog's channel is 0 and
  `@sendchat` is held (llviewermessage.cpp script dialog callback; other channels are not checked, as in the
  reference). Live (2026-12-23): the relay script's channel-0 dialog answered under `@sendchat=n` was refused
  and NopBot heard nothing in 6 s; after `@sendchat=y` NopBot heard the button text from badcoder. Test:
  `DialogAnswersOnChannelZeroAreBlockedBySendChat`.
- **RC13 Command intake.** Chat that arrives before the region is ready is already held by the session and
  delivered in order once it is (`ClientSession._startupChat`, after the mute list), so commands are never run
  before login has finished; owner-say lines starting with `@` are now held apart from ordinary chat, up to
  512, instead of sharing the 32-line limit (the reference keeps every retained command; rlvhandler.cpp
  processCommand). Version queries are not answered ahead of the rest: the hold lasts until the region is
  ready, seconds at most. Blocked objects (`RlvClient.Blocked.cs`, RlvHandler::onExperienceEvent,
  onExperienceAttach, getAttachmentResourcesCoro): an `ExperienceEvent` with permission 4 (attach) adds an
  unresolved entry by object name, since experiences may not take part in RLV until the user sets a maturity
  threshold (RS1; the reference's default is none); the region's attachment list is read up to five times
  and the first temporary attachment (attachment item id equal to its own id) or not-yet-seen object of that
  name is blocked and sent `@clear`. A blocked object's commands fail except removes and `@clear`; the entry
  goes when the attachment detaches, after five minutes unresolved, or on a relog. Test:
  `BlockedObjectsMayOnlyRemoveAndClear`.
- **RC17 and RV5 Script permission requests.** `RlvClient.ScriptPermissions.cs` (llviewermessage.cpp
  process_script_question, RlvUtil::filterScriptQuestions): `BlockedScriptPermissions` removes attach when no
  attachment point may take a new attachment and teleport under `@tploc`, and `Scripts.AnswerPermissionsAsync`
  never grants them. `AutomaticScriptPermissionAnswer`: under `@acceptpermission` take-controls needs no
  dialog, nor attach from the wearer's own object that is not worn; a request with nothing left to ask and no
  experience is answered by the client's pump with what RLV allows. `@denypermission` (in the RLV
  specification, not in the reference) refuses attach and take-controls the same way. The viewer shows no
  dialog for a request RLV answers, shows only the allowed bits otherwise, and posts a notice when the object
  belongs to someone else (`rlv_notify`). Live (2026-12-23): the relay script's request for take-controls and
  attach (36) was granted with no dialog under `@acceptpermission`; its teleport request (4096) under `@tploc`
  came back as 0. Test: `ScriptPermissionRequestsAreFilteredAndAnsweredAsTheReferenceDoes`.
- **RC15 (part) Group chat invitations under `@recvim`.** `ClientSession.SessionInvitationPermitted`
  (`RlvClient.PermitsSessionInvitation`): a ChatterBoxInvitation whose session is a group the agent belongs
  to is dropped before it is recorded or published while `@recvim` blocks the group (llimview.cpp conference
  invitation, RLVa block); a later line, once lifted, is taken as usual. Live (2026-12-23): NopBot's Bad
  Coders group chat under badcoder's `@recvim=n` raised no invitation in 12 s; after `@recvim=y` its next line
  arrived as the invitation.
- **RC15 (part) Do Not Disturb replies under `@recvim`.** `ClientSession.AutoResponsePermitted`
  (`RlvClient.PermitsAutoResponse`, llimview.cpp autoresponse gate): the do-not-disturb reply goes only to
  senders `@recvim` lets through, and a blocked sender's conversation is not marked as answered. Live
  (2026-12-23): with Do Not Disturb on and `@recvim=n`, NopBot got only the RLV "not reading instant
  messages" reply (nothing else in 6 s); after `@recvim=y` its next IM got the Do Not Disturb text. Test:
  `AutoResponsesAndTypingFollowRecvImAndRedirChat`.
- **RC4 Long redirected chat.** `RlvClient.SplitRedirectedChat` (RLVaSplitRedirectChat, off by default as in
  the reference; viewer preference "Split long redirected chat over several messages"): a redirected line too
  long for one message goes out in parts split at the last space that fits, or cut at the byte limit
  (`ChatClient.SplitUtf8`, llstring.cpp utf8str_split; RlvUtil::sendChatReplySplit). Live (2026-12-23): a
  1,140-byte line under `@redirchat` reached the relay script in two messages, the second ending with the
  line's last word. Test: `RedirectedChatSplitsAtSpacesWithinTheByteLimit`.
- **RC3 `@standtp`.** `RlvClient.StandTp.cs` (llviewermenu.cpp handle_object_sit, rlvhandler.cpp @sit force
  and onSitOrStand, RlvUtil::forceTp): a sit on an object while `@standtp` is held and the avatar stands
  records its region and position (`DemandSitOn`, which both the user's sits and `@sit:<uuid>=force` pass);
  the once-a-second maintenance sees the stand and teleports back there as a forced action, so `@tploc` and
  `@tplocal` do not stop it. The recorded place is forgotten on every stand (the reference keeps it until a
  teleport uses it, so a stand without `@standtp` could leave a stale place for a later one). Live
  (2026-12-23): under `@standtp=n,tploc=n`, `@sit:<relay>=force` seated badcoder on the relay (`@getsitid`
  named it) from 9 m away, and `@unsit=force` brought it back to within 1.5 m of where it stood. The relay
  script now sets a sit target: without one the simulator never confirmed a sit on the small box. A sit
  shorter than the one-second check was missed (one run in four); the simulator's sit confirmation
  (`AvatarSeatedEvent`) now marks the recorded place as sat on, and two runs after the fix passed.
- **RC9 `@setgroup` live check.** Live (2026-12-23): `@setgroup:<name less its last three letters>=force`
  activated Bad Coders for badcoder (prefix match); with `@setgroup=n` held, the client's own unenforced
  activation of no group (standing in for a change from outside) was seen as an `ActiveGroupEvent` for none
  and put back to Bad Coders; the original active group was restored after the check. The library reports no
  active group as a null `ActiveGroup`, not an empty id.
- **RC7 Attachment lock watchdog.** `RlvClient.Watchdog.cs` (rlvlocks.cpp RlvAttachmentLockWatchdog onDetach,
  onAttach, onTimer). While outfit restrictions exist, the maintenance tick remembers which worn attachments a
  lock holds (recomputed only when the worn set or the restrictions change, so the outfit is not refetched
  every second). A locked one that disappears while the avatar stays in the region (confirmed after a second)
  is queued; the client asks for it again on its point as a forced action 15 s after the detach, then every
  30 s, and sends `/reattached legally <point>` when it is worn again. Divergences: the reference retries for
  as long as the item is in the inventory, this stops after five attempts, and a request that fails drops the
  item at once (the reference drops an item that left the inventory). An item arriving on an add-locked point
  is not taken off: the reference only does that for wears the user started, which this client refuses before
  sending. The `detached illegally` notify still comes from the existing detach report. An object attached
  from the ground cannot be put back: its item id only exists while it is worn, and the detach names no new
  item (no folder held it afterwards). Live (2026-12-23, two runs): a relay copy worn from inventory, locked by
  its own `@detach=n`, detached itself with `llDetachFromAvatar`; the watchdog put it back on the tail tip and
  the copy was taken off and deleted. Test: `LockedAttachmentsArePutBackAfterFifteenSecondsThenEveryThirty`.
  `LockedAttachmentIds` and `PendingReattachItemIds` expose the watchdog's state; the live step waits for the
  lock to be noted (a fixed 2.5 s wait missed it once).
- **RE17 `@tpto` to a region name nearby.** New optional `IRlvQueryCallbacks.TryGetRegionOriginAsync`; the
  client answers from `Map.GetRegionAsync`. With the corner known, the region form goes through the same check
  as global coordinates (under 256 m on the ground plane: `@sittp`/`@tplocal`, not `@tploc`), as the reference
  does after resolving the region; unknown regions stay location teleports. Options reach the engine
  lowercased, so the name is looked up without regard to case. Live (2026-12-23, two runs): with `@tploc=n`
  and `@tplocal:2=n` from a second source, `@tpto:<this region>/x+5/y/z` left badcoder in place; after
  `@tplocal:2=y` it moved the 5 m with `@tploc` still held. Test: `TpTo_RegionNearby_FollowsTheLocalRules`.
- **RE16 and RH3 `@adjustheight`.** The engine parsed it wrongly: one number was taken as a pelvis-to-foot
  distance with factor 1, and numbers that did not parse fell back to defaults. Now as the reference
  (RlvCommandOptionAdjustHeight and the force handler): one number is an offset in centimetres, passed to the
  host as `(0, 0, n / 100)`; two or three are `distance;factor[;offset m]`, all of which must parse; more fails.
  The viewer host (`MainViewModel.ApplyRlvAdjustHeight`) sets the hover height to `(distance − pelvis to foot)
  × factor + offset`, clamped to MIN_HOVER_Z/MAX_HOVER_Z (±3 m, llvoavatar.cpp:128-129), and refuses where the
  region does not allow hover offsets (the reference returns RLV_RET_FAILED_DISABLED). Pelvis to foot comes
  from the own avatar's shaped skeleton pose as LLAvatarAppearance::computeBodySize does
  (llavatarappearance.cpp:528-531). Without a viewer the client sets only the one-number form, through
  `Agent.SetHoverHeightAsync`. Live (2026-12-23): in the library check, `@adjustheight:12=force` set the hover
  height to 0.12 m, `@getheightoffset` answered `12.00`, and `@adjustheight:1.1;x=force` changed nothing. In
  the viewer in Ahern, `@adjustheight:1.2;0.5;0.05=force` measured a pelvis to foot of 0.977 m and sent 0.161 m
  (the simulator accepted the preference), then `@adjustheight:0=force` sent 0. Both checks put the account's
  hover height (0) back. Tests: `AdjustHeight_OneNumberIsCentimetres`,
  `AdjustHeight_NumbersThatDoNotParseFail`.
- **RH4 `@setrot` in the viewer.** `RlvViewerHost.SetRotationAsync` → `MainViewModel.ApplyRlvRotationAsync`
  (rlvextensions.cpp setrot: heading `pi/2 − angle`, resetAxes with the camera following). Third person turns
  the avatar through `Movement.TurnTowardAsync`; the camera's orbit is left alone, as the reference keeps the
  camera offset in the avatar's frame. In mouselook the view's own yaw is set to the new heading and pushed,
  since the next look update would otherwise turn the avatar back. Live (2026-12-23, Ahern): `@setrot:1.5708`
  turned the avatar east (heading 1, 0); in mouselook `@setrot:3.1416` faced south and stayed south after a
  mouselook look step (`rlv-setrot` events).
- **RH5 State changes when a restriction arrives (part).** `MainViewModel.ApplyRlvRestrictionArrivals`, run on
  every restriction refresh: flying stops under `@fly`, the run is dropped under `@alwaysrun` or `@temprun`,
  and `RlvFeaturesRevoked` makes the main window close the inventory (`@showinv`), the world map
  (`@showworldmap`), About Land and Region details (`@showloc`), and the build window and beacons (`@edit`
  with no object named). Lifting a restriction brings nothing back. Live (2026-12-23, Ahern): flying and
  running with the inventory, Region details and Beacons windows open, one line
  `@showinv=n,showloc=n,edit=n,fly=n,alwaysrun=n` left the avatar walking, not running, and closed all three
  windows (`Windows closed by an RLV restriction.`).
- **RH5 Stand and Home buttons.** `StandCommand` and `SitStandCommand` (while seated) are disabled while
  `@unsit` holds the avatar seated (RlvActions::canStand); `HomeCommand` while both `@tplm` and `@tploc` are set
  or the avatar is held seated (llagent.cpp teleportViaLandmark: home stays open under only one of the two). The
  client already refused both actions; the buttons now show it, refreshed on every restriction change and seat
  change. The RLV diagnostics state carries `standButton`, `sitStandButton` and `homeButton`. Live (2026-12-23,
  Ahern): Home stayed enabled under `@tplm` alone, greyed with `@tploc` added and came back when `@tplm` was
  lifted; `@unsit=n,sitground=force` greyed Stand, Sit/Stand and Home, and `@unsit=y` enabled them again.
- **RC11 Rename on wear.** `RlvClient.RenameOnWear.cs` ports RlvRenameOnWearObserver::doneIdle
  (rlvinventory.cpp): once a second the client looks for attachments that newly appeared (what is worn at login
  or arrives in the 10 s after a region change counts as already worn). A worn `#RLV` item (not a link) whose
  name and folder name carry no point is renamed: a modifiable one gets ` (point)` appended, the name cut to 63
  characters; a no-modify one is put in a `.(point)` folder (its parent is renamed when it is a "New Folder"
  below the first level holding only this object, otherwise a new folder is made in the parent; nothing happens
  straight under `#RLV` or in `.(nostrip)`). `RlvClient.RenameSharedItemsOnWear` (on by default, like the
  reference's RLVaSharedInvAutoRename) and a viewer Preferences check box control it.
  - Found on the way: the `#RLV` tree never held items below its first level. The server's depth fetch nests
    each category's contents in its own `_embedded` map, and `InventoryAis.ReadContents` read only the top one,
    so every folder-wear, `@getinv`-by-item and lock lookup missed nested items. It now walks every level
    (`RecursiveAisFolderContentsReadEachCategorysOwnEmbeddedLevel`). The `@notify` change notifier also reads
    the tree again once when a newly worn item is missing from a tree more than 2 s old.
  Live (2026-12-23): the library check takes the relay copy into a fresh `#RLV/~rlvwear...` folder and wears it
  on the tail tip; the item was renamed `LibFopSLop live <id> (tail tip)` and the watchdog then put the renamed
  item back. The item and folder were deleted afterwards. Test: `WornSharedItemsAreRenamedAsTheReferenceDoes`.
- **RC5 Folder force commands, live.** `@detachall:<folder>=force` and `@attach:<folder>=force` on a scratch
  `#RLV` folder. Two library faults found and fixed on the way:
  - An object worn from inventory had no Current Outfit Folder link (the simulator does not make one; the viewer
    does). Force detach removes items through a COF edit, so it did nothing to such an object; the object would
    also not come back at the next login. `ClientSession.AttachmentLinks.cs` now links an object the library
    attached once it arrives (`LinkAttachmentWhenWorn`, after `AttachInventoryObjectAsync`) and unlinks it once it
    has gone after `DetachAttachmentIntoInventoryAsync`, `DetachAttachmentsAsync` (ObjectDetach) or a replacing
    attach on its point. This applies to the viewer's Wear and Attach too.
  - The RLV removal callback detaches worn objects with DetachAttachmentIntoInv (LLVOAvatarSelf
    ::detachAttachmentIntoInventory) and edits the outfit only for clothing, body parts and gestures, so an object
    worn before its link existed still comes off.
  - `InventoryMap.TryGetFolderFromPath`'s trailing `/` retry kept only the last character; it now drops it
    (the main lookup already handled a trailing `/`, so this only mattered in edge cases).
  Live (2026-12-23, Sandbox Island): wearing the relay copy linked it in the outfit; `@detachall:~rlvwear...`
  took it off and the link went; `@attach:~rlvwear...` put it back on the tail tip (from its renamed
  ` (tail tip)`) and linked it again; an ObjectDetach unlinked it and a re-wear linked it again. Cleanup left no
  link, item or folder behind.
- **RE5 part: folder links in force wear.** A folder link inside a shared folder folds its target folder's items
  into the folder holding the link, for force wear and force removal only (rlvhelper.cpp
  RlvWearableItemCollector::onCollectItem): `RlvSharedFolder.FoldedItems`/`AddFoldedItem` in the engine, read by
  the attach and detach collectors; `@getinv`, `@getinvworn` and the folder locks do not see them. The client
  reads up to 32 link targets outside `#RLV` (direct contents, depth 0) with the tree and skips saved outfit
  folders (FT_OUTFIT 47); targets inside the tree fold from the tree. Folded items are marked as links, so the
  holding folder's name (`nostrip`, a point) is not applied to them; their own name's point is. One level of
  indirection only, as in the reference.
  - Found on the way: the outfit link tasks added for RC5 raced a quick re-attach or detach (an unlink that
    finished after the object was worn again took it off). Both link edits now check inside the outfit edit
    whether the object is worn before writing.
  Live (2026-12-23, Sandbox Island): the worn relay copy was moved into a new folder under Objects and
  `#RLV/~rlvlink...` given a folder link to it; `@detachall:~rlvlink...=force` took it off and
  `@attach:~rlvlink...=force` put it back on the tail tip. Tests: `AttachAndDetachForce_FollowFolderLinks`,
  `FolderLinksFoldTheirTargetsItemsForForceWear`.
- **RE5 part: gestures in force wear.** The engine already asked for a folder's inactive gestures on wear and
  active ones on removal, but the client sent them through the batch outfit add (which refuses gestures) and an
  outfit edit (which cannot reach a gesture the login listed). The callbacks now use
  `Appearance.SetGestureActiveAsync` per gesture, load an activated one into `Gestures.Active` at once
  (`LoadActivatedAsync`) and take a deactivated one out (new `GestureClient.ForgetActive`).
  Live (2026-12-23): a gesture created in `#RLV/~rlvgest...` was activated by `@attach:<folder>=force` (outfit
  link and active set) and deactivated by `@detachall:<folder>=force`; gesture and folder deleted after.
- **RE5 part: `nostrip` on a link's target.** `RlvInventoryItem.TargetNoStrip` (set by the client) keeps a link
  whose target's name or a folder holding the target says "nostrip", climbing past folded `.(point)` folders
  (rlvhelper.cpp RlvForceWear::isStrippable). Folder names come from the login skeleton, the `#RLV` tree and the
  linked folders read with it. The link's own folder is RD5 and unchanged. Live: with "nostrip" added to the
  linked folder outside `#RLV`, `@detachall` on the `#RLV` folder holding the link left the relay copy worn.
  Tests: `LinkTargetsCountNostripInTheirOwnNameAndFolders`, `DetachAllForce_LinkWithNostripTargetIsKept`.
- **Code review fixes** (2026-12-24).
  - Reattach watchdog: the lock is read again when a locked attachment's removal is seen, before its own
    restrictions are dropped, so `llOwnerSay("@clear"); llDetachFromAvatar();` is not put back by the
    once-a-second snapshot.
  - Current Outfit Folder: every removal of an own root attachment (a kill, or a re-parent off the avatar, which
    is what a drop is) unlinks it after 5 s in the same region (LLVOAvatarSelf::detachObject ->
    unregisterAttachment, llvoavatarself.cpp:1272), not only this client's detach requests. Outfit edits now leave
    out links whose item is gone (404) instead of failing, so the rewrite drops them (llappearancemgr.cpp:2731,
    :3249). Live (Sandbox Island): a worn test cube's link went within 8 s of a drop, twice; a broken link left
    by the first, pre-fix drop had blocked every outfit edit with a 404 and was purged by the next edit.
  - `@alwaysrun`/`@temprun`: only the kind of run the restriction forbids is cancelled
    (RlvUIEnabler::onToggleMovement).
  - `@acceptpermission`: ownership comes from the object's own OwnedByYou flag (permYouOwner) and "worn" is any
    attachment (isAttachment), not ObjectProperties, which is only fetched on selection.
  - `@denypermission`: attach and take-controls are in `BlockedScriptPermissions`, so the dialog for the rest of a
    request cannot grant them (test in `ScriptPermissionRequestsAreFilteredAndAnsweredAsTheReferenceDoes`).
  - `@list`/`@except`: the confirmation runs beside the IM pump (one open prompt per sender, refused after two
    minutes), so `@recvim` refusals and `@stopim` keep being answered meanwhile.
  - Rename-on-wear: the watch set is changed only under the client gate (the relog reset runs on another loop).
- **RV10/RV1/RV3 part: location and name text filters** (2026-12-24). `LibFopSLop.Rlv/RlvTextFilter`
  ports RlvUtil::filterLocation (the current and neighbouring region names and the agent's parcel name become
  "(Hidden region)"/"(Hidden parcel)") and RlvUtil::filterNames (nearby residents' display and legacy names
  become their stand-in; the legacy name first when it contains the display name; names of two characters or
  fewer kept), whole-word and case-insensitive. The viewer's `RlvFilterText` applies it to nearby chat lines
  that are not a resident's own (objects, system), object sender names (names only), object IMs, simulator
  alerts, and shown hover text (a snapshot transform on `WorldHoverTextFilter`, cached per text, refreshed with
  the nearby list, because hover text is drawn on the render thread). Under `@showloc` the Nearby panel no
  longer lists neighbouring regions and arrivals are not added to teleport history (LLTeleportHistoryStorage::
  addItem). Live (Ahern, text set with `setHoverText`): "Welcome to Ahern" read "Welcome to (Hidden region)"
  under `@showloc`, and "Hi NexusTopographer" showed the resident's stand-in under `@shownames`. Tests:
  `RlvTextFilterTests`.
- **RV12 part: edit, delete and seat rules** (2026-12-24). Already in place and confirmed: `@edit` exceptions and
  `@editobj` match the linkset root, edit is not subject to `@fartouch`, a locked attachment cannot be dropped,
  `@rez`/`@interact` refuse rezzing from inventory and creating, and wearing by drag goes through the wear locks.
  New in the client: `Rlv.CanDeleteOrReturn` (rlvCanDeleteOrReturn: editable; under `@edit`/`@rez` not owned,
  modifiable or group-owned; under `@unsit` not the seat) gates `Objects.DeleteAsync` and `DeRezAsync` to take,
  trash and return; `Rlv.CanTakeCopy` keeps the seat from being copied under `@unsit` (handle_take_copy);
  `SetTransformAsync`/`SetTransformsAsync`/`SetPartTransformAsync` refuse the seat under `@unsit`/`@sittp`
  (LLSelectMgr move/modify flags); the `Insert*Async` calls refuse a locked worn attachment and the held seat
  (willObjectAcceptInventory). The object menu greys Take, Take copy, Delete and Return the same way. Live
  (Sandbox Island, own test cube, deleted after): `@rez=n` greyed Take and Delete with Take copy left on, and the
  delete call was refused; seated with `@unsit=n`, Take, Take copy and Delete were greyed and moving the cube was
  refused. Test: `RlvClientTests.DeleteTakeAndReturnNeedAnEditableObject`.
- **RV2 part: window gates** (2026-12-24). `@startim`/`@startimto` gate `OpenDirectMessage` and `/im`, the only
  places a direct conversation is opened by the user (RlvActions::canStartIM; an open conversation is still
  shown). `@shownearby` empties the nearby people list with the reference's blocked_nearby text and answers the
  nearby summary the same way; `@showminimap` hides the Nearby panel's local map. `@viewscript` now covers
  scripts in object contents and `@viewtexture` textures embedded in notecards (the only other editor and
  preview entry points). `@share`: the client refuses `Inventory.OfferItemAsync`/`OfferFolderAsync` unless the
  recipient is an exception (RlvActions::canGiveInventory), and a drop onto a resident is refused before it is
  sent. Live (Ahern): `@shownearby` + `@showminimap` turned the list from 12 people to none with the notice and
  hid the map (window capture); `@startim=n,startim:<B>=add` refused a conversation with A and opened one with
  B; `@share=n` refused an offer to a stranger and let it through for a `@share:<uuid>` exception.
  `/rlv` `hideNearby`, `nearbyListed`, `localMapVisible`; diagnostics action `openIm`. Test:
  `RlvClientTests.ShareRefusesGivingInventoryExceptToExceptions`.
- **RV11 done: money UI** (2026-12-24). `@buy` (RlvActions::canBuyObject/canPayObject) disables the object menu's
  Buy and Pay entries; a Buy or Pay click action is treated as no action (lltoolpie.cpp fnRlvCheck), so the
  menu's primary entry falls back to Touch and the hover cursor to the touch hand or the arrow
  (`WorldViewport.BuyClickActionsBlocked`); `@pay` (canPayAvatar) disables the avatar menu's Pay. Every pay and
  buy request (menus, profile, roster, group, friends, `/pay`) is refused with the RLV notice before a window
  opens, the way the reference filters the buy_object/pay_object/pay_resident floaters (rlvhandler.cpp
  RLV_BHVR_BUY/PAY toggles). The pay window's message box is disabled for a resident the user may not IM
  (llfloaterpay.cpp payment_message, canSendIM). Live (Ahern): `@pay=n` turned the avatar menu's Pay disabled
  and invoking it was refused, `@buy=n` left it enabled, and `/pay 1 <object>` under `@buy` answered "Unable to
  buy or pay objects due to RLV restrictions." No object that takes money was in view, so the object menu is
  covered by `WorldObjectContextMenuTests` (`RlvBuy…`, `RlvPay…`) and the cursor by `WorldViewportHoverCursorTests`.
- **RV3 part: `@showhovertext*`** (2026-12-24). `WorldHoverTextFilter` (taken once per restriction change, set
  lookups per frame) follows RlvActions::canShowHoverText: `@showhovertextall` hides every floating text,
  `@showhovertextworld` those not on a HUD (worn attachments included), `@showhovertexthud` those on HUDs,
  `@showhovertext:<uuid>` that one prim's (per prim, not per linkset). Applied in the world, HUD and HUD-only
  text passes; `/rlv` `hoverText`. Live (Ahern, text injected with `setHoverText` on a prim 2.6 m away): the
  text showed, `@showhovertextworld` and then `@showhovertext:<that prim>` each hid it, lifting brought it back.
  Tests: `WorldHoverTextFilterTests`.
- **RV13 done: `@showself` and `@showselfhead`** (2026-12-24). `@showself` leaves the own avatar and everything
  it wears (HUDs excepted) out of the self overlay and the dynamic mesh, the path first person uses
  (LLAgent::needsRenderAvatar); the own tag keeps its last measured height instead of jumping to the fixed
  guess, and stays shown as in the official viewer (llvoavatar.cpp:3580). `@showselfhead` hides the classic head,
  eyes, eyelashes and hair (needsRenderHead) and every linkset worn on a head-group point (skull, mouth, chin,
  ears, eyeballs, nose: avatar_lad.xml group 2, RLV_ATTACHGROUP_HEAD), in the overlay and in the dynamic mesh
  (`excludeWornHeadOnly`). Live (Ahern): `@showself` removed the own avatar and the tag stayed put; this outfit
  shows no change under `@showselfhead` because its head belongs to a rigged linkset worn at Avatar Center,
  which the reference leaves visible too. `/rlv` `hideSelf`, `hideSelfHead`. Tests: overlay
  `HideSelfHeadDropsTheSelfHeadPartsAndHeadAttachments`, `HeadAttachmentsAreTheHeadGroupPointsThroughTheLinkset`.
- **RH1 part: camera limits** (2026-12-23).
  - Engine: `@setcam_mouselook` is a known restriction; `CameraRestrictions` adds `MouselookBlocked`,
    `CanMouselook` (RlvActions::canChangeToMouselook: no `@setcam_mouselook` and no minimum distance above zero)
    and `FieldOfViewMin/Max`, which fold the legacy `@camzoommin/max:<m>` in as 60 degrees / m
    (RlvBehaviourCamZoomMinMaxHandler). New queries `@getcam_avdist` (from `CameraSettings.AvatarDistance`) and
    `@getcam_textures` (the forced texture, IMG_DEFAULT when none was named, empty when none). The `@getcam_*`
    numbers are sent with three decimals like the reference's `%.3f`.
  - Viewer (`WorldCamera.SetRlvLimits`, `WorldCameraRlvLimits`): the eye is held within the distance limits of
    the head (avatar position + 0.7 m) in third person, sit and follow views, applied to the target pose
    (LLAgentCamera::clampCameraPosition); zooming further past a limit is refused so the stored zoom does not run
    away (allowFocusOffsetChange). The field of view stays inside its limits on every path (menu zoom, reset,
    flycam at capture) and the user's own angle comes back when the last limit goes (RlvBehaviourSetCamFovHandler).
    `@setcam_unlock` resets the view when it arrives (handle_reset_view) and focusing, framing, panning and
    scripted poses away from the avatar are refused while it holds. Mouselook is refused with the RLV notice and
    left when `@setcam_mouselook` or a minimum distance arrives; the viewport follows the view model's mouselook
    state. Host: `CameraSettings` (limits, angle, eye distance) and `SetCameraFieldOfViewAsync`.
  - `/rlv` has `camera` (`limits`, `fieldOfView`, `avatarDistance`, `focusPoint`, `mouselook`); events
    `rlv-camera`, `rlv-setcam-fov`.
  Live (2026-12-23, viewer in Ahern): free camera 3.178 m; `@setcam_avdistmax:1.5` pulled it to 1.500 (capture
  close behind the head), `@setcam_avdistmin:8` pushed it to 8.000 (capture from far up), lifting both gave
  3.177; mouselook was refused under the minimum with the notice; `@setcam_mouselook=n` took the camera out of
  mouselook and refused re-entry; `@setcam_fovmax:0.5` narrowed the view to 0.5, `@setcam_fov:1.5=force` stayed
  at 0.5, lifting the limit restored 1.047; `@getcam_textures` answered empty, then IMG_DEFAULT under
  `@setcam_textures`; `@setcam_unlock=n` dropped an Alt-focus point and refused a new one, `=y` allowed it again.
  Tests: `WorldCameraRlvLimitsTests` (7), engine camera tests (766 total).
- **RH5 done: the last state change.** Leaving mouselook when a camera minimum distance arrives came with RH1;
  the viewer has no minimap window to close.
- **RH2 part: debug settings, the sky, `daytime` and the `@setenv` lock** (2026-12-23).
  - Engine (`RlvDebugSettings`): only the reference's list (rlvextensions.cpp:37) is read or set. `AvatarSex`
    read/write pseudo (a set value is kept by the engine for the session and read back, a boolean as
    LLStringUtil::convertToBOOL takes it), `AspectRatio` read, `RenderResolutionDivisor` read/write (unsigned
    whole number), `WindLightUseAtmosShaders` and the two RLV flags read. Other names answer empty and
    `@setdebug` of them fails; before, any name went to the host and `@setdebug` always succeeded. The host gets
    the setting's own spelling (`RenderResolutionDivisor`), not the lowercased command.
  - Viewer: `AvatarSex` from the own shape (male parameter above 0.5), `AspectRatio` from the world view
    (`%.3f`), `WindLightUseAtmosShaders` 1. `RenderResolutionDivisor` is a new unsaved viewport divisor applied on
    top of the resolution scale while smaller than the window (pipeline.cpp:868); the UI stays sharp.
  - Sky (`LibFopSLop.Avalonia/World/RlvSkyCommands.cs`): every registerSkyFn and registerLegacySkyFn name of
    rlvenvironment.cpp, in the floaters' units (ambient and sunlight /3, blue /2, density /0.001, glow size and
    focus), angles in radians with the reference's azimuth/elevation conventions, legacy component suffixes
    (r/x, g/y, b/d, i for intensity), `stof`/`sscanf`-style option parsing, `%f` replies. A set edits the personal
    sky, captured from the sky showing when there is none (getTargetSky(true)); a get reads it, else the sky
    showing. `daytime` 0..1 fixes the sky at that point of the nearest day cycle's ground track, -1 returns to
    the shared environment; `@getenv_daytime` answers -1 or 2 as the reference does.
  - `@setenv` lock: personal lighting, My Environments and the environment editor close and refuse to open
    (with the reference's "Unable to ... due to RLV restrictions" notice), "Apply Only To Myself" is refused,
    and the switch to the shared environment after a teleport does not clear a forced sky.
  - `@setenv_*`/`@setdebug_*` force refused while another object holds the lock (in the RS1 entry).
  - Also: `RlvClient.ReplySent` (channel, text) and `/rlv` `replies` (last 20) so agents can read query answers
    without a listening object.
  Live (2026-12-23, viewer in Ahern): `@getdebug_*` answered AvatarSex 0, AspectRatio 1.090 for a 930x853 view,
  divisor 1, shaders 1, an unknown name empty; divisor 8 blurred the world (UI sharp) and back to 1;
  `@setdebug_renderresolutiondivisor:x` failed. `@getenv_daytime` -1, then `@setenv_daytime:0.5` gave a noon
  sky and 2; ambient 1/0/0 with haze 4 turned the scene red and read back; `@setenv=n` closed My Environments,
  reopening it and personal lighting was refused with the notice; `@setenv=y,setenv_daytime:-1` brought the
  shared night sky back. Tests: `RlvSkyCommandsTests` (13), engine debug tests (757 total).
- **RS1 part: the user settings scripts depend on** (`LibFopSLop.Rlv/RlvSettings.cs`, `RlvService.Settings`,
  set by the viewer from Preferences, RLV section). Defaults are the reference's settings.xml values.
  - Allow OOC (on): under `@sendchat`/`@recvchat` a `((line))` passes; off, it is filtered like any line
    (rlvhandler.cpp:1288).
  - Show ellipsis (on): off, a blocked line is dropped instead of becoming "..." / "/me ..." on send and receive
    (rlvhandler.cpp:1295, llviewermessage.cpp:3041). `FilterIncoming` returns empty and the viewer leaves the line out.
  - Forbid give to `#RLV` (off): on, an offered `#RLV/~` folder goes where any offer goes and the object hears
    `accepted_in_inv inv_offer <name>` (llviewermessage.cpp:2283). `@getdebug_restrainedloveforbidgivetorlv`
    answers it.
  - No setenv (off): on, `@setenv=n` is refused (the reference marks the behaviour blocked, rlvhelper.cpp:359);
    `@getdebug_restrainedlovenosetenv` answers it. Before, `@getdebug` answered "1" for it whatever the user chose.
  - Shared wear (on): off, force wear skips objects whose own and folder name carry no attach point
    (rlvinventory.cpp:823). Rename on wear runs only while shared wear is off (rlvinventory.cpp:406), as in the
    reference, so with the defaults nothing is renamed; the Preferences check box for it is enabled only then.
  - Temporary attachments (on): off, owner-say commands from the avatar's temporary attachments (attachment item
    id equal to the object id) are ignored (llviewermessage.cpp:3179).
  - Also fixed: `@setenv_*=force` and `@setdebug_*=force` were carried out while another object held `@setenv` or
    `@setdebug`; they are refused now unless the holder is the issuer (rlvactions.cpp:402, rlvextensions.cpp:89).
  Tests: `RlvSettingsTests` (6). Live (2026-12-23, Sandbox Island): with ellipsis and OOC off two lines under
  `@sendchat` never reached the peer and an OOC line arrived as "..."; with no setenv on, `@getdebug` answered 1
  through the relay and `@setenv=n` left the user unrestricted; with shared wear off the worn copy was renamed
  " (tail tip)". Full check passed, nothing left behind.
- **RE5 part: one line's force wear and removal together.** The engine now collects a line's force attach,
  detach and outfit removal and sends them when the line ends, removals first (the reference's RlvForceWear and
  its done()). A later command cancels an earlier one for the same item, and wearing a folder whose item is still
  worn but queued for removal cancels the removal (rlvhelper.cpp addAttachment), so
  `@remattach=force,attach:x=force` leaves x's worn items on instead of taking them off. `RlvService.ProcessMessage`
  opens the batch; a host that feeds a line one command at a time (the client, for its per-command results)
  opens it around the line with `BeginLine`/`EndLineAsync`. The batch is an `AsyncLocal` taken before the first
  await so the caller's flow does not keep it.
  - Also: the outfit link task decides inside the outfit edit (after any unlink in progress) instead of skipping
    when it saw a link the unlink was about to remove, and both link edits retry twice when the folder changed
    under them. One live run had failed on that race.
  Live (2026-12-23): `@detachall:<folder>=force,attach:<folder>=force` in one line left the worn relay copy on
  as the same object; two full live runs passed afterwards. Tests: `RemAttachThenAttach_InOneLine_KeepsTheFoldersWornItems`,
  `AttachThenDetach_InOneLine_DetachOnlyTakesWhatIsWorn`.
- **RV4 Movement input.** In the library, so every input path follows it:
  - `@jump`: `Movement.SetInputAsync`/`PulseAsync`/`JumpAsync` drop the up control while not flying
    (llagent.cpp LLAgent::moveUp); flying up is unaffected. `ClientSession.IsAgentFlying` reads the movement
    controller's flight mode.
  - `@alwaysrun` and `@temprun`: `Movement.SetRunningAsync(running, temporary)` refuses turning on always-run or
    the temporary run respectively (LLAgent::setAlwaysRun/setTempRun; the simulator has one flag for both). The
    viewer's tap-tap-and-hold run and analog stick run pass `temporary: true`.
  - `@sendgesture`: `Gestures.PlayAsync` refuses (LLGestureMgr::playGesture), which covers keys, chat triggers,
    voice gestures and the inventory's Play.
  - Viewer: the Fly toggle is disabled under `@fly` unless flying (so it can still land), Run under
    `@alwaysrun` unless running (llmoveview.cpp MM_RUN), Sit on ground under `@sit`; the away timeout is half
    an hour under `@allowidle` (llappviewer.cpp) instead of AFKTimeout's 300 s.
  - Not applicable: the reference's away-sit (a fork-only AvatarSitOnAway setting) and standing on a movement
    key (this viewer's movement keys drive the sitting camera while seated).
  Live (2026-12-23): in the library check under `@jump=n` a jump left badcoder at the same height (rise 0 m);
  after `@jump=y` the same jump rose 4 m; always-run was refused under `@alwaysrun` (badcoder has no active
  gesture, so the gesture refusal is covered by the unit test). In the viewer in Ahern,
  `@fly=n,alwaysrun=n,sit=n,allowidle=n` disabled Fly, Run and Sit on ground and set the away timeout to
  1800 s; `@clear` restored them and 300 s. Test: `MovementRestrictionsFollowTheReference`.
- **RE11, RE12, RE15, RV17, RH1 Scripted camera, overlay and spheres (2026-12-24).**
  - Engine: `@setcam` (one holder; only its camera restrictions count, `CameraRestrictions.ExclusiveHolder`),
    `@setcam_avdist`, `@setcam_origindistmin/max`, `@setcam_eyeoffset`, `@setcam_eyeoffsetscale`,
    `@setcam_focusoffset` as restrictions and `=force`, `@setcam_focus`, `@setcam_mode`, `@setcam_fov=force`
    without an angle, zoom limits without a multiplier (1). `@setoverlay`, `@setoverlay_touch`, `@setsphere`
    (six at most) with their `_<modifier>=force` commands and `@setoverlay_tween` live in `RlvVisualEffects`
    (`Service.Effects`): immutable snapshots, linear tweens, a `Changed` event.
  - `@setcam_fov=force` stays refused under `@setcam_unlock` as well (the engine's tests); the reference refuses
    it only while another object holds `@setcam`.
  - Viewer: `WorldCameraRlvLimits` carries the origin limits and offsets (a scripted view resets to the avatar
    when it starts and ends, the view preset is locked meanwhile). `WorldViewport.RlvEffects.cs` draws the
    spheres as passes over the finished image from the scene depth, and the overlay after them, both under the
    HUD. An active sphere forces the scene target, so it also works on Low quality. With none active the cost is
    one property read a frame.
  - `@setcam_textures` replaces the base texture at bind time (not on avatars, their skinned attachments, water
    or foliage) and stops the static layer merge while it is on. The plain image is made locally: it is the
    viewer's default image and not a grid asset.
  - Avatars beyond `@setcam_avdist` are black dolls through the jelly path, rescanned twice a second; their
    attachments are hidden, which the reference draws.
  Live in Dore: captures of blend, blur, aberration and pixelate; the overlay's tint, tween and touch block (no
  context menu while held); offsets, scale, focus on NopBot's head, mouselook and reset read back from `/rlv`;
  NopBot as a silhouette and back. Not seen live: variable blur, and two objects contending for `@setcam` (unit
  tests only). Tests: `VisualEffectTests`, `WorldCameraRlvLimitsTests`.
- **RV7, RV9, RV16 Restrictions window, tags, notices (2026-12-24).**
  - Me > RLV restrictions (`RlvWindow`, `RlvWindowViewModel`): restrictions, exceptions, locks and limits with the
    object behind each, "Copy list", and a console that runs a line as if the user's own avatar had sent it and
    shows every command with its result and answers. "Show RLV command lines" also echoes each result into chat.
  - `RlvClient.ActionBlocked` fires for every refusal; the viewer writes it to the transcript at most once per five
    seconds per text (`OnRlvActionBlocked`), and `ReportError` no longer repeats it. Greyed buttons stay silent;
    their keys and menu entries go through `ExecuteOrExplain`. Asking (`CanSitOn`) never announces.
  Live: window captures with five restrictions and an exception naming NopBot; `getstatus`, a restriction and an
  unknown command in the console; refused sit and fly recorded; NopBot's tag hidden under `@shownametags` and
  `@shownametags:3`, shown with an exception, your own always shown.
- **RH2 `@setenv_preset`, `@setenv_daycycle`, `@setenv_asset` (2026-12-24).** By asset id or by the name of a
  settings item of that kind, Library first. Live: Midnight, Sunset and the Default day cycle, an unknown name
  refused, back to shared with `@setenv_daytime:-1`.
- **RC2, RC10 Folder wears, folder locks and residents' folders (2026-12-24).**
  - Wearing a folder is filtered inside the outfit edit (`FilterOutfit`): held items stay, forbidden ones are left
    out, and it is refused only when nothing could change. A Library item is refused before it is copied.
  - `RlvClient.FolderLocks.cs`: moving, copying, linking, trashing and renaming follow canMoveFolder,
    canMoveItem and canRenameFolder. A lock "starts" at a folder that has a lock its parent has not.
  - A resident's folder offer could not be answered at all: the folder id was looked up as an item. It is now moved
    to the chosen folder or Trash and read back; one named `#RLV/~name` goes under `#RLV` (no script is told).
  Live: `--feature inventory-folder-offers`. Tests: `RlvFolderLockTests`.
- **RV3, RH3 (2026-12-24).** The hand cursor is not shown over an object whose click RLV refuses
  (`WorldViewport.ClickPermit`; live on a HUD button: arrow under `@touchhud`, hand after `@clear`, and hand under
  `@touchall`, which leaves HUDs alone). `@setenv_*`/`@setdebug_*` report failure when the viewer cannot apply them.
- **RV1, RV10 Names and places across the viewer (2026-12-24).** `MainViewModel.RlvNames.cs`.
  - In the world a resident `@shownames` hides shows only the stand-in: name tags (without title, label or friend
    colour), Nearby list (no picture, no friend mark, not findable by name), maps, tooltips, menus, "Copy name",
    chat links, owners in the objects list, Properties, Edit, Script info, About Land and the bump list. A creator
    is hidden when also the owner or nearby.
  - People who get in touch (`RlvContactName`) are hidden only when nearby with no conversation open. The friends
    list and conversations always show names. A profile or new IM opened from the world is refused with a notice;
    one opened from friends, groups, search or the log is not (`isKnown`).
  - The block list on the grid gets the real name (`UnhiddenName`), never the stand-in.
  - `@showloc`: position, header, `/pos` and `/region`, map labels, the current and neighbouring regions in the
    map's list, regions in the Nearby list, teleport offers, script teleports, restart warnings and parcel links.
    About Land, Region details, a landmark here and a new pick are refused.
  Live in Ahern with 16 residents: tags, list, both maps, objects list, header, chat links, refused profile,
  region details and landmark, an exception by id, and names and places back after `@clear`. That run found map
  labels staying "(Hidden region)" after the lift; fixed afterwards.
- **RV14 Menu entries follow the outfit locks (2026-12-24).** `RlvOutfitLocks` (client) answers per item, layer and
  attachment point; the menus and the client's own refusals read the same answer.
  - Greyed: wear, add, attach (per point), take off and detach, in the inventory window, the avatar menu and object
    menus. "All clothes", "Detach All" and a detach point leave locked items on and say so.
  Live: clothing entries gone under `@remoutfit=n`, detach entries under `@remattach=n`, a locked sword shown as
  "Detach From Yourself (disabled)", Detach All kept it. Tests: `RlvFolderLockTests`, `WorldObjectContextMenuTests`.
- **RV2 rest and RV12 rest: greyed entries and locked drops (2026-12-24).**
  - "IM" is greyed under `@startim`/`@startimto` in the avatar, resident, group member, friend, calling card and chat link
    menus and on the profile button (`MainViewModel.RlvAllowsConversation`); a conversation that is open can still be shown.
  - "Offer…" is greyed under `@share` unless there is an exception (`CanShareWithAnyone`). It also reported "sent" for an
    offer that was refused or named nobody; now it says so.
  - A drag over the world is refused before the drop, not after it (`InventoryViewModel.RlvAllowsWorldDrop`): `@rez`,
    `@share`, wear locks, `@edit` for textures and materials, the held seat, a locked attachment, and objects into the
    contents of anything but a HUD under `@interact`.
  - `@shownearby` and voice: the viewer's only list of nearby speakers is the nearby people list, which is emptied.
  - Live (Ahern, plans only, nothing sent): all of `@startim`, `@share`, `@rez`, `@addattach` greyed, exceptions for one
    resident lifted, all back after `@clear`. Not seen live: the held seat, locked attachment and `@interact` cases.
- **RV14 and RS1, the rest (2026-12-24).** Four settings, all off by default as in the reference, under Preferences > Chat:
  - `RlvHideLockedLayers` / `RlvHideLockedAttachments`: these answer *scripts*, not the user: `@getoutfit` and `@getattach`
    report a layer or point as empty when nothing on it can be taken off. Body parts always count, and so do locks only the
    asking object holds (rlvhandler.cpp:3616, 3924). Folder locks of other objects count too; the reference leaves them out.
    Its third setting, hide locked inventory, is read by nothing there, so there is nothing to port.
  - `RlvShowRedirectedChatTyping`; `RlvTouchThisIgnoresClicks` (clicks pass through an object `@touchthis:<uuid>` names,
    rlvactions.cpp:677; `RlvClient.PassesClicksThrough`, `WorldViewport.ClickPassThrough`).
  - Live (Dore): with everything locked by another object the replies went from `...11111000` to `...11110000` and to all
    zeros, the holder still got the full answer; a pick on a blocked object landed on the ground behind it. Typing: test only.
- **"Wear" took locked items off (2026-12-24).** Only the new item was checked, not what it replaced: another shirt, or skin,
  replaced a locked one, and a locked attachment was knocked off until the watchdog put it back 15 s later. Now
  (`RlvOutfitLocks.CanReplace`, `DemandWearAsync(replace)`):
  - clothing over a locked layer: "Wear" is greyed and refused, "Add" works; a locked body part refuses both, also from the
    Library; new clothing a script or the editor makes is not put on over a lock;
  - an object on a point with something locked: it is added, and once it has arrived the unlocked ones there come off
    (`ReplaceUnlockedAsync`; `RLVaWearReplaceUnlocked`, on by default there, rlvlocks.cpp:618-648). The region picks the
    point, so it is not known before. The same for "Wear" on an object in the world (not seen live).
  - Live: A (locked) and B on the left shoulder, C worn: A and C stayed, B came off.
- **Wearing objects under `@addattach` (2026-12-24).** An object whose name gives no attach point could be worn although every
  point was locked, and one named "Hat (skull)" although the skull was. Both are refused now, for the user and for force
  commands (`CanAttachObject`, rlvlocks.h:426-436). Test: `RlvFolderLockTests.MenusLearnWhatTheLocksForbid`; live as above.
- **RV15 Teleports (2026-12-24).**
  - A teleport a script forced has no Cancel and `Teleport.CancelAsync` refuses it (`TeleportClient.IsForced`).
  - The Teleport buttons of the map and the teleport history follow `@tploc`, "Teleport to landmark" follows `@tplm`.
  - The landmark action sent a location teleport, so `@tplm` did not stop it and `@tploc` did. It now sends
    `TeleportLandmarkRequest`. Live: greyed under `@tplm`; under `@tploc` it moved the avatar from Dore 60,60 to
    200,128.
  - A place in the region the agent is in is a local teleport: `@sittp` and `@tplocal` decide, not `@tploc`. Live.
- **RC5, RC15, RV6, RV8 and the buttons of RV15 seen live (2026-12-24)**, badcoder in the viewer against NopBot
  (`gui-peer-console`):
  - `@accepttp=add`: NopBot's offer moved the avatar from Ahern to Dore without a prompt.
  - Conference: under `@sendim=n` a line was refused and never reached the peer; with `@sendim:<peer>=add` it went out.
    Under `@recvim=n` the invitation's first line read "(This message is hidden by an RLV restriction.)".
  - `@redirchat:77=add`: the peer saw no typing; it did before.
  - `@shownames=n`: a friendship offer came from "A guest" in the window, the transcript and the notification.
  - `@showinv`, `@showworldmap`: the open window closed, the button said why it stayed shut, `@clear` let it open again.
  - `@tploc`: the Teleport buttons of the map and the history are grey. **Fixed**: the history's followed the restriction only
    when another row was picked; a place in the current region stays available (a local teleport).
  - **Fixed**: "Edit" and "Edit item" in the menus stayed enabled under `@edit` and only refused on click; grey now, as in
    the reference.
  - Preferences say why the Do Not Disturb text can't be changed under `@sendim`.
  - Starting a conference, and inviting into one, needs `@startim` for everyone asked (`DemandStartConference`). The
    reference checks only the start; an invitation would get around it.
  - `@tpto=force` from Ahern to Dore: the strip showed no Cancel; a teleport of the user's own did.
