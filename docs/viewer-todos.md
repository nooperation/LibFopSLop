# FopSLop Viewer — open TODOs

Only open, blocked, or recurring work is listed here. Completed work is removed rather than kept as
history; use git history for the implementation record. Protocol and live-test coverage TODOs remain
in the generated `coverage-todos.md`.

## Open verification

- [ ] Live-verify profile image upload from the UI with an oversized image. The resize/encoding path
      is unit-tested, including oversized JPEG 2000 input.
- [ ] Live-verify Library wear, attach, and rez shortcuts on a peer-visible test item. Library item
      and folder copy is implemented, and copying a single Library item was verified live.
- [ ] Live-verify landmark teleport and the stale-region failure path. Opening a Library landmark on
      the map with its marker was verified live.
- [ ] Live-verify the gesture editor's local Preview sound button end to end in the UI. The sound
      download path is live-checked through the public sound CDN, and the BadCoder "Beep" gesture
      exposes a sound step, but the button itself is not smoke-driven.
- [ ] Verify a second login reuses cached personal and Library folder versions and fetches no contents.
      The first-login cache file is smoke-checked, but the delta-skip path has no live assertion.
- [ ] Verify the exact reported notecard "~Furry~ Sim Info Feb 2019"
      (`3c75a4d6-bdf1-265b-fa88-7b35812f3c75`) once its asset or an account that owns it is accessible.
      The tolerant decoder and a session-level recovery test are in place, but the smoke account does
      not contain this asset.

## Recurring release checks

- [ ] Spot-check dark and high-contrast themes with a screen reader on each release.
- [ ] Trigger script dialogs and per-permission consent with an in-world scripted object; these
      paths have no automated live fixture yet.
