# LibFopSLop: agent instructions

This project is developed entirely by AI agents. The user sets direction; you do the work and commit it.
Everything below is a standing decision by the user unless marked otherwise.

## Start here

- `docs/agent-source-map.md`: where code lives, conventions, and a table of every doc. Read it first.
- `docs/viewer.md`: viewer rules and deliberate divergences, diagnostics endpoints/actions, fixture,
  performance-measurement pitfalls, renderer architecture.
- `docs/protocol-notes.md`: wire layouts, official-source pointers and live-grid behaviour by topic.
- Open work: `docs/renderer-todo.md`, `docs/parity-todo.md`, `docs/viewer-todos.md`,
  `docs/jpeg2000-port-todo.md`, `docs/voice-todo.md`, generated `docs/coverage-todos.md`.
- History: `docs/archive/` (completed todo logs with measurements and rejected approaches). Grep it before
  retrying an idea or reporting a gap as new.

## Hard rules

- Use LibFopSLop for all Second Life communication. Never add LibreMetaverse/OpenMetaverse; extend the
  library when it blocks you. You have full control of the codebase, including large rewrites; there are
  no external users.
- No new NuGet packages or software installs without asking. Microsoft-published tools are allowed
  (check the publisher).
- Never write credentials into the repo. Smoke accounts live DPAPI-protected in
  `%LOCALAPPDATA%\LibFopSLop\smoke-test.json`; `tools/start-live-viewer.ps1` uses them without printing.
- Do not name third-party viewer forks in files you write. Say "other open viewer forks are an alternate
  place to look for Second Life logic" instead.
- Commit finished work yourself, unsigned (`git commit --no-gpg-sign`), with a proper commit message. Before every
  commit, review the diff (code review) and fix what it finds; build and tests must pass. Never push, and never
  rewrite commits that are already there.
- Do not spawn subagents or workflows unless the user asks in that turn. Create no loops or cron jobs.
- Live grid testing only in Ahern or Dore; rezzing and running scripts in Sandbox Island (clean up after,
  no parcel edit rights there). Never touch land, money, estates or groups beyond what a check explicitly
  needs (Bad Coders group with badcoder and nopbot only). The ~270 L$ on the account may be spent on uploads.
- Very low priority, only when the user asks: gamepad (JS4), 3D mice (JS3), media on faces (no embedded
  browser), spell check (no third-party libraries).
- Stop only processes you started, by PID.
- Scratch files go in `agent-temp/<task>/` (gitignored), never product folders.
- Preserve each file's encoding, BOM and line endings (many `.ps1` and some `.md` files are BOM + CRLF).
  Prefer the Edit tool or Python with `newline=''`; GNU `sed -i` here can strip CRs.

## Ground truth and parity

- Official viewer source `D:\libs\viewer\indra` is the source of truth (read-only); `D:\libs\Aurora-Viewer`
  is a secondary renderer/performance reference. Cite `file:line` from them in notes and todos.
- The viewer renders like a game: performance matters. Measure before and after (`docs/viewer.md`,
  "Measuring performance"); laptop throttling swings live numbers 3-4x, so compare back to back or on the
  fixture.

## Build and verify

```powershell
dotnet build LibFopSLop.slnx
dotnet test LibFopSLop.slnx                      # offline suites (protocol/client, viewer, Jpeg2000)
dotnet run --project LibFopSLop.LiveTests -- --feature <name>   # live check, see Program.cs for names
tools/start-world-fixture.ps1                    # offline scene on diagnostics port 18766
tools/render-regression.ps1 -BaseUrl http://127.0.0.1:18766
tools/start-live-viewer.ps1 -Start 'Ahern/128/128/30' -WaitConnected   # live viewer, port 18767
tools/sl.ps1 status | do <action> | wait ... | events | shot <file>
```

- A feature is done when it is observed working: a peer-observed or readback outcome for protocol work, a
  capture or diagnostics value for viewer work. An ACK or HTTP 200 is not proof.
- Fixture renders nothing until `tools/sl.ps1 do selectWorld`.
- New diagnostics actions: add to `DiagnosticsServer.HandleInputAsync`, record results with
  `DiagnosticsHub.Record`, and list them in `docs/viewer.md`.

## Keeping the docs useful

- Finished todo items move, with their notes and measurements, to the matching `docs/archive/todo/*.md`;
  active todo files hold only open items. New performance findings go in `docs/renderer-todo.md`.
- New protocol facts go in the right topic of `docs/protocol-notes.md`, as condensed facts with source
  references, not test narratives.
- Never hand-edit `docs/coverage-todos.md` or `docs/udp-message-coverage.md`; regenerate with
  `tools/Generate-UdpMessageCoverage.ps1` from `docs/coverage-deficiencies.json`.
- All docs live in `docs/`; only `README.md` and `THIRD_PARTY_NOTICES.md` stay at the root. Record any
  newly copied third-party code or data in `THIRD_PARTY_NOTICES.md`.
