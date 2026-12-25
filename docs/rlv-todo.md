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

## Differences to decide (not bugs until decided)

- **RD1 `@touchhud:<uuid>=n`.** The RLV specification and this engine block that one HUD; the reference treats
  the option as an exception to a general `@touchhud=n`. Keep ours unless a script is found that relies on the
  other reading.
- **RD6 Silhouette distance.** With several `@setcam_avdist`/`@camavdist` in force the smallest distance counts
  here (the specification, and the engine's tests); the reference takes the largest. Keep.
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

- **RC13 Command intake, live.** Coded and unit-tested, not seen live: experience-attached temporary
  attachments are blocked (needs an experience that attaches; none is at hand), and the login command burst
  held apart from ordinary chat (needs a worn RLV attachment on a test account).

## Viewer display and input

- **RV1/RV10 rest.** Names and places are hidden across the viewer (archived). Not covered: places in the
  picks of a profile and in the abuse report, and look-at beacons. Not seen live: group invitations and script
  permission owners from a hidden resident who is nearby (a friendship offer is), and the region restart window.

## Settings

- **RS1 User settings the reference exposes, the rest.** Done (archived) except two that are always on here, as in the
  reference's defaults: the add-instead-of-replace folder prefix (`+`) and legacy folder naming. Add switches only if
  someone asks. The login
  last-location rule follows the reference with no switch; experiences take no part in RLV until a maturity
  threshold setting exists (RC13).
