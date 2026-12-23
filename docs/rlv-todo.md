# RLV open work

What exists is described in `docs/rlv.md`. Items here are open; move finished ones, with their notes, to
`docs/archive/todo/`.

## Viewer host (`RlvViewerHost` in `MainViewModel.Rlv.cs`)

- **RH1 Camera.** `@setcam_*`, `@camunlock`, `@setcam_fov`, `@camdrawmin/max`, `@camdistmin/max` and the
  `@getcam_*` queries need `IRlvHost.CameraSettings` / `SetCameraFieldOfViewAsync` and limits applied in the
  camera code (`Permissions.GetCameraRestrictions()`). Until then the restrictions are tracked and reported by
  `@getstatus` but the camera is free, and the queries answer empty.
- **RH2 Environment and debug settings.** `@setenv_*`, `@getenv_*`, `@setdebug_*`, `@getdebug_*` need the host
  methods mapped to the environment editor and to the small set of debug settings RLV names. `@setenv` (the
  restriction) is not applied to the environment windows.
- **RH3 `@adjustheight`.** Map to hover height (`MainViewModel.HoverHeight.cs`).
- **RH4 `@setrot`.** The client turns the avatar; the viewer's own yaw state should follow it.

## Viewer display and input

- **RV1 `@shownames` everywhere.** Only nearby chat senders are replaced. Name tags, the nearby list, radar,
  profiles, IM titles, hover tips and names inside chat text still show real names.
- **RV2 Remaining window gates.** `@showminimap` and `@shownearby` (helpers exist in `RlvPermits`, no call
  site), `@viewnote`/`@viewscript`/`@viewtexture` for object contents and embedded notecard items (only the
  inventory window is gated), `@startim` (`RlvPermitsStartingConversation` has no call site), `@share`.
- **RV3 Hover text and touch feedback.** `@showhovertext*` (`Permissions.CanShowHoverText`) is not applied to
  llSetText rendering; a restricted touch still shows the touch cursor and fails on click.
- **RV4 Movement input.** `@jump`, `@alwaysrun`, `@temprun` are not applied to the keyboard paths;
  `@sendgesture` is not applied to gesture triggers; `@allowidle` is not applied to the away timer.
- **RV5 Script permission prompts.** `@acceptpermission` and `@denypermission`
  (`IsAutoAcceptPermissions`, `IsAutoDenyPermissions`) are not applied to the permission dialog.
- **RV6 Group chat and conferences.** Incoming group chat is not filtered by `@recvim`; conference sends are
  not checked.
- **RV7 A restrictions window.** A list of the restrictions with their objects, and a console to type
  commands, as debugging aids. `GET /rlv` and `rlvCommand` cover agents today.
- **RV8 Window gate observation.** The inventory, map and edit gates were built but not observed through the
  UI (the diagnostics `key` action does not reach the menu accelerators); drive the menu items and confirm.

## Client

- **RC1 `@notify` for clothing.** Seat and attachment changes are reported; wearing and removing clothing
  layers is not (`ReportItemWorn` / `ReportItemUnworn` are never called).
- **RC2 Folder wears.** `Appearance.ApplyFolderAsync(Add)` and `WearLibraryItemAsync` are not checked against
  the wear locks; `ApplyFolderAsync(Replace)` is refused outright when any worn item is locked instead of
  wearing around the locked items.
- **RC3 `@standtp`.** Standing up should return the avatar to where it last stood.
- **RC4 Long redirected chat** is cut to the channel limit instead of being split over several messages.
- **RC5 Live coverage.** Not yet run against the grid: `@attach*`/`@detach*` force commands on a shared
  folder (they change the account's outfit; use a scratch `#RLV` folder and restore), `@sit:<uuid>=force`,
  `@setgroup=force`, `@accepttp` (needs a peer offer to be taken), IM queries.

## Engine (`LibFopSLop.Rlv`)

- **RE1 Naming.** `CanSitTp(out max)` and `CanTpLocal(out max)` return true when the restriction is set
  (the value is the limit), unlike the other `Can...` methods. Callers here follow that; renaming them would
  touch the engine's tests.
- **RE2 Test gaps found by mutation.** No test fails when `@sitground=force` or `@unsit=force` stop calling
  their action; the tests only check the command's result.
