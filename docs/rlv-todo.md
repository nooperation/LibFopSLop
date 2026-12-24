# RLV open work

What exists is described in `docs/rlv.md`. Items here are open; move finished ones, with their notes, to
`docs/archive/todo/`.

Most items below come from a comparison (2026-12-23) of this implementation with the RLVa 2.4.2
implementation whose version string we report (`RestrainedLove viewer v3.4.3 (RLVa 2.4.2)`, `@versionnum`
`3040300`).
"The reference" in an item means that implementation; other open viewer forks are an alternate place to look
for Second Life logic. Scripts in the wild are written against the reference, so where the two disagree the
reference wins unless the item says the difference is deliberate. Found equal and not listed: version replies,
chat volume clamps, the 7-character `/` rule, `((OOC))`, emote truncation (20 characters or up to the first
full stop), `@redirchat`/`@rediremote`, the teleport-home rule, strict (`_sec`) and `@permissive` exception
semantics, `@getstatus`/`@getstatusall` filter and separator, `@getattach` (56 characters), `@getsitid`,
`@getgroup` (`none`), and the `legally`/`illegally` notify strings for seats and attachments.

Order of work: "Engine: wrong today" first (scripts already get wrong answers), then the
viewer gates, then the missing commands. Finished items are in `docs/archive/todo/rlv-todo.md`.

## Engine: wrong today (`LibFopSLop.Rlv`)

- **RE1 Naming.** `CanSitTp(out max)` and `CanTpLocal(out max)` return true when the restriction is set
  (the value is the limit), unlike the other `Can...` methods. Callers here follow that; renaming them would
  touch the engine's tests.

## Engine: missing commands

- **RE11 Restrictions the engine does not know** (a script that sends them gets no restriction and nothing in
  `@getstatus`): `@setcam` (exclusive camera control for the holder), `@setcam_avdist`,
  `@setcam_origindistmin`, `@setcam_origindistmax`, `@setcam_eyeoffset`, `@setcam_eyeoffsetscale`,
  `@setcam_focusoffset`, `@setoverlay`, `@setoverlay_touch`, `@setsphere`. Enforcement
  for each is listed under the viewer sections.
- **RE12 Force commands the engine does not know:** `@setcam_eyeoffset`, `@setcam_eyeoffsetscale`,
  `@setcam_focusoffset`, `@setcam_focus`, `@setcam_mode`, `@setoverlay_tween`, and the modifier form
  `@<behaviour>_<modifier>:<value>=force` (for example `@setoverlay_alpha:0.5=force`,
  `@setsphere_distmin:4=force`), which fails unless the same object already holds the base restriction.
- **RE15 Overlay and sphere effects.** `@setoverlay` (screen texture with `alpha`, `texture`, `tint`
  modifiers, `@setoverlay_touch` to block clicks through opaque texels, `@setoverlay_tween` to fade) and
  `@setsphere` (up to six spheres, modifiers `mode`, `origin`, `color`, `distmin`, `distmax`, `distextend`,
  `param`, `tween`, `valuemin`, `valuemax`; modes blend, blur, chromatic aberration, pixelate). Engine state
  first, rendering under RV17.

## Differences to decide (not bugs until decided)

- **RD1 `@touchhud:<uuid>=n`.** The RLV specification and this engine block that one HUD; the reference treats
  the option as an exception to a general `@touchhud=n`. Keep ours unless a script is found that relies on the
  other reading.
- **RD2 Negative reply channels.** The reference answers on positive channels only (and never on the debug
  channel); this engine also answers on negative ones, as the newer RLV specification allows. Keep.
- **RD4 `@interact` and touch.** The reference gates click actions (sit, pay, buy, open), selection and
  tooltips with `@interact` but not touching; this engine also refuses touches under it (HUDs exempt), as the
  RLVa documentation describes the restriction. Keep unless a script relies on touching under `@interact`.
- **RD5 `nostrip` folders and links.** The engine lets a link inside a `nostrip` folder be removed (its own
  tests pin this "link exception"); the reference tests the link's folder as well and keeps it. Decide which to
  follow; switching changes about 20 engine tests.
- **RD3 Names only we know.** `@camdraw*`, the explicit `*_sec` names, `@defaultwear`, `@denypermission`,
  `@getblacklist`, `@versionnumbl`, `@setrot` are from the RLV specification and absent from the reference.
  Keep.

## Client

- **RC10 Give to `#RLV`, the rest.** Object offers and the forbid setting work (archived). Still open: the
  same for a folder a resident offers (name starting `#RLV/~`, no leading quote).
- **RC13 Command intake, live.** Coded and unit-tested, not seen live: experience-attached temporary
  attachments are blocked (needs an experience that attaches; none is at hand), and the login command burst
  held apart from ordinary chat (needs a worn RLV attachment on a test account).
- **RC15 Sends the reference checks, live.** Coded and unit-tested, not seen live: a conference line is
  refused unless every other participant passes `@sendim` (`DemandSendConference`); no typing start under
  `@redirchat` (`ChatClient.SendTypingAsync`).
- **RC2 Folder wears.** `Appearance.ApplyFolderAsync(Add)` and `WearLibraryItemAsync` are not checked against
  the wear locks; `ApplyFolderAsync(Replace)` is refused outright when any worn item is locked instead of
  wearing around the locked items. Moving, pasting or deleting inventory inside a locked folder
  (`@attachthis`/`@detachthis` and the `all` forms) is refused by the reference and unchecked here.
- **RC5 Live coverage, the rest.** Folder `@attach`/`@detachall` are live (archived). Not yet run against the
  grid: `@accepttp` (needs a peer teleport offer to be taken).

## Viewer host (`RlvViewerHost` in `MainViewModel.Rlv.cs`)

- **RH1 Camera, the rest.** Avatar-distance and field-of-view limits, the mouselook rules, `@setcam_unlock`,
  `@setcam_fov` and the `@getcam_*` queries are done (archived). Still open:
  - origin-distance clamps (`@setcam_origindistmin/max`, unknown to the engine, RE11),
  - camera presets and offsets locked while eye or focus offsets are forced (RE11/RE12),
  - `@setcam_textures[:<uuid>]`: every world surface drawn with one texture (the query answers already),
  - `@setcam` held by one object gives that object exclusive use of the camera commands (RE11); the engine
    refuses `@setcam_fov` force under `@setcam_unlock` instead, which the reference does not (its tests assert
    that),
  - `@setcam_avdist`/`@camavdist`: avatars beyond the distance drawn as silhouettes (llvoavatar.cpp:4881),
  - `@camzoommin`/`@camzoommax` without a multiplier are refused by the engine; the reference takes 1.
- **RH2 Environment, the rest.** Debug settings, the sky values, `daytime` and the `@setenv` lock are done
  (archived). Still open: `@setenv_preset:<name>`, `@setenv_daycycle:<name>` (a settings item of that name
  from the inventory or the library, applied locally) and `@setenv_asset:<uuid>`; they fail today.

## Viewer display and input

- **RV1 `@shownames` everywhere.** Nearby chat senders are replaced, and names inside object chat, object IMs,
  system alerts and hover text are filtered (`RlvTextFilter`, archived). The reference covers about forty
  places: name tags, the nearby list and radar, minimap tips, hover tips and inspectors, profiles and picks,
  IM titles and toasts, the avatar picker, pay and give dialogs, look-at and point-at beacons, object owner
  and creator names in the build window, mentions, and names inside chat and system text (display and legacy
  names of everyone nearby are replaced in the text). Rules: `@shownames:<uuid>` is an exception; the user's
  own name always shows; a name stays visible where an IM session or profile for that avatar is already open;
  the replacement word is picked by a hash of the name so one avatar keeps one alias.
- **RV9 `@shownametags` and `@shownearby`.** Tags per avatar are coded: the viewport's `NameTagPermit`
  (`MainViewModel.WorldNameTagPermit`) asks `CanShowNameTags(id, distance from you)` for each tag, and your
  own tag stays. Live (2026-12-23) your own tag stayed and `/rlv` `nameTagsPerAvatar` followed the
  restrictions, but no other tag could be watched: a LiveTests peer is never drawn (`/avatars` tier `none`, so
  no tag even without RLV) and Ahern and Dore were empty. Still to see: a peer's tag hidden by
  `@shownametags`, shown under `@shownametags:<near>` or an exception. `@shownearby` hides the nearby list,
  radar and minimap dots and makes hover text and chat hide nearby names as well.
- **RV10 `@showloc` everywhere.** The title bar, status fields, region and parcel names inside object chat,
  object IMs, system alerts and hover text, the Nearby panel's neighbour list, and teleport history (not
  recorded) are covered (archived). Still open, as the reference hides the
  location in about twenty places: navigation and status bars, world map and minimap tips, landmarks and
  places, teleport history (not recorded while restricted), parcel and region windows, profiles' and picks'
  locations, teleport offers and notices, SLURLs in object chat, the abuse report, and region or parcel names
  inside system and object text (replaced when they match the current or neighbouring regions).
- **RV2 Remaining window gates.** The IM buttons and the Give entries are refused with a notice rather than
  shown disabled (the reference greys them); `@shownearby` does not yet reach the voice participant list.
- **RV12 Drop details.** Most of RV12 is done (archived). Still open: `@interact` refuses a Ctrl-drop of an
  object item into a non-HUD object's contents (dad3dRezObjectOnObject), which needs the item type at the
  insert call; the drop plan does not show wear-lock, `@rez` and seat refusals as a locked drop before the
  drop (they are refused when performed).
- **RV3 Touch feedback.** `@showhovertext*` and the location/name filtering of shown hover text are done
  (archived). Still open: a restricted touch still shows the touch cursor and fails on click.
- **RV6 Group chat and conferences, live.** Coded, not seen live in the viewer: a conference invitation's
  first line from a sender `@recvim` hides is censored (`HandleConferenceInvitation`), and the Do Not Disturb
  response is read-only in Preferences under `@sendim`. Lines in a group session already joined are not
  filtered, as in the reference (only the invitation is dropped, RC15).
- **RV14 Outfit and inventory UI.** Wear, add, take off and detach menu entries are disabled per item
  according to the locks (the client refuses today, the menus still offer); replacing an outfit wears around
  locked items (RC2); optional hiding of locked layers, locked attachments and the locked `#RLV` items (RS1);
  inventory windows are closed when `@showinv` arrives (RH5).
- **RV15 Teleport UI.** No cancel button on a teleport a script forced; the map, landmarks, teleport history
  and "teleport to" entries are disabled according to `@tploc`/`@tplm`/`@tplure`; double-click teleport and
  "go here" obey `@tplocal` (RE9) and `@sittp`.
- **RV16 Blocked-action feedback.** The reference tells the user why an action did nothing (a notice per
  kind of blocked action) and tells the sender of a blocked IM. We refuse silently in several viewer paths;
  add one notice helper and use it at every gate.
- **RV17 Overlay and sphere rendering** for RE15: a full-screen textured quad with tint and alpha drawn over
  the world and under the UI (optionally over HUDs), and the sphere post-process (blend, blur, chromatic
  aberration, pixelate) with distance falloff from the avatar or camera.
- **RV7 A restrictions window.** A list of the restrictions with their objects, and a console to type
  commands, as debugging aids. `GET /rlv` and `rlvCommand` cover agents today. The reference also has a
  debug mode that echoes each received command with its result (executed, failed, retained) into chat, a
  list of the active exceptions and modifiers, and a view of the locks; fold those in.
- **RV8 Window gate observation.** The inventory, map and edit gates were built but not observed through the
  UI (the diagnostics `key` action does not reach the menu accelerators); drive the menu items and confirm.

## Settings

- **RS1 User settings the reference exposes, the rest.** Done (archived): OOC chat, ellipsis, forbid
  give-to-`#RLV`, no setenv, shared wear, temporary attachments (`RlvSettings`, Preferences). Still open: show
  typing while chat is redirected; hide locked layers, attachments and inventory (default off, RV14); "touch
  this" restrictions swallow the click instead of passing it to what is behind; wear-replaces-unlocked; the
  add-instead-of-replace folder prefix (`+`, always on here); legacy folder naming; debug echo of commands (RV7). The login
  last-location rule follows the reference with no switch; experiences take no part in RLV until a maturity
  threshold setting exists (RC13).
