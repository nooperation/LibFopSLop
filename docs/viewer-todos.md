# FopSLop Viewer — open TODOs

Only open, blocked, or recurring work is listed here. The completed viewer implementation,
chat/objects, profile, and visual UX plans were removed from this folder; their history is in git.
Protocol and live-test coverage TODOs remain in the generated `coverage-todos.md`.

## Open / blocked

- [ ] Verify the exact reported notecard "~Furry~ Sim Info Feb 2019"
  (`3c75a4d6-bdf1-265b-fa88-7b35812f3c75`) once its asset or an account that owns it is accessible.
  The tolerant decoder and a session-level recovery test are in place, but the smoke account does
  not contain this asset.

## Recurring release checks

- [ ] Spot-check dark and high-contrast themes with a screen reader on each release.
- [ ] Trigger script dialogs and per-permission consent with an in-world scripted object; these
  paths have no automated live fixture yet.
