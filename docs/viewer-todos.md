# FopSLop Viewer — open TODOs

Only open, blocked, or recurring work is listed here. Completed work is removed rather than kept as
history; use git history for the implementation record. Protocol and live-test coverage TODOs remain
in the generated `coverage-todos.md`.

## Open verification

- [ ] Live-verify the stale-landmark failure path with a landmark whose region no longer exists.
      Building such a landmark needs a controlled landmark asset; normal landmark teleport through
      the inventory context menu was verified live on 2026-12-03, including a cross-region arrival.
- [ ] Verify the exact reported notecard "~Furry~ Sim Info Feb 2019"
      (`3c75a4d6-bdf1-265b-fa88-7b35812f3c75`) once its asset or an account that owns it is accessible.
      The `notecard-recovery` live probe was added and currently reports
      `ReportedNotecardUnavailable` (the grid returns an unsuccessful HTTP status for the item id from
      the smoke account). The tolerant decoder and a session-level recovery test are in place.
## Known capability gaps

- Group voice calls are not implemented; the Groups menu lists Voice call for parity and announces
  that group chat remains available.
- The group Land & L$ section cannot enumerate every group-owned parcel across the grid with the
  services LibFopSLop exposes. It shows the group account and the group parcel in the current
  region.
- Parcel music playback uses Media Foundation on Windows. Streams in formats Media Foundation does
  not support report a playback error; no audio is sent into the region.

## Recurring release checks

- [ ] Spot-check dark and high-contrast themes with a screen reader on each release.
- [ ] Run the live `script-dialogs` and `script-permissions` features on each release. They create
      and clean up real scripted objects in Sandbox Island and passed on 2026-12-03. The GUI
      script-dialog and text-box checks also passed against a real fixture on 2026-12-03.
