# LibFopSLop

LibFopSLop is a headless Second Life client for text chat in the initial region. The existing `LibFopSLop.slnx` contains `Protocol` (LLUDP and HTTP), `Client` (session and chat API), `Cli` (terminal UI), and `Tests`. All projects target `net11.0` using the installed .NET SDK 11.0.100. The libraries do not need the official viewer or its template at runtime.

## Build and run

From the solution directory:

```powershell
dotnet build .\LibFopSLop.slnx
dotnet test .\LibFopSLop.slnx
dotnet run --project LibFopSLop.Cli
```

`dotnet test` runs the offline xUnit suite. It uses synthetic packets, fake HTTP and UDP transports, and simulated time for timeout tests. It does not read credentials, use the viewer checkout, or contact the live grid.

Enter a Second Life username (`Resident` is implied for a one-part name) and a password at the hidden prompt. Choose `last`, `home`, or a start location like `Region Name/128/128/25`. Once `RegionEntered` appears, ordinary lines are sent as nearby chat. Use `/quit` or Ctrl+C to log out. A `PeerConfirmed` outcome means a validated simulator reply was received; `TimedOut` means the socket closed locally without it.

## Headless API

Use `await using var client = new SecondLifeClient();`. Consume `ReadEventsAsync()` on one independent task, then call `ConnectAsync(username, password, start, token)`. `ConnectAsync` completes only after the initial simulator's circuit ACK, region handshake reply ACK, and a matching movement confirmation. Do not send before completion. `SendNearbyChatAsync(text, token)` queues channel-zero normal speech in the reliable local circuit. It does **not** confirm that a datagram reached the peer or that anyone saw the message. A `ChatDeliveryUnconfirmedEvent` indicates local retries expired without an ACK.

The event stream is single-consumer and drops the oldest buffered event under sustained backlog rather than slowing protocol traffic. The same client can start another connection after the old one finishes closing. `DisconnectAsync()` returns a `LogoutOutcome`; canceling its wait does not cancel the bounded logout attempt. Canceling startup initiates best-effort cleanup. Disposal also logs out if possible and ends the event stream.

Only the official production grid and legacy Second Life agent/password credentials are supported. MFA, terms/critical-message confirmation, and login continuations that require a different endpoint or method are not implemented. A challenge is not a successful login. See [protocol notes](docs/protocol-notes.md) for the stage definitions and limitations.

## Opt-in live smoke test (Windows)

Create `%LOCALAPPDATA%\LibFopSLop\smoke-test.json` yourself, outside the repository. For example, open the file in an editor using PowerShell:

```powershell
$folder = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'LibFopSLop'
New-Item -ItemType Directory -Force -Path $folder | Out-Null
notepad (Join-Path $folder 'smoke-test.json')
```

Save this shape with your own values; do not put the values on the command line or in source control:

```json
{
  "username": "USERNAME",
  "password": "PASSWORD"
}
```

Run manually, never from CI:

```powershell
dotnet run --project LibFopSLop.Cli -- --live-smoke-test
```

This mode uses the official login URI with no endpoint override or HTTP proxy, reports sanitized milestones, and returns nonzero on a failed required stage or unconfirmed logout. It sends no chat and does not verify chat. The session has a startup deadline of 55 seconds and a bounded six-second logout attempt, including best-effort cleanup on failure.

## Manual chat check

1. Run the interactive CLI and wait for `RegionEntered`. Use a second account/viewer (or ask another person nearby), not the same account.
2. Send a nearby message from the second viewer and verify the CLI shows its sender and text. Reply from the CLI and confirm that the other viewer displays it.
3. Leave the CLI idle for a few minutes, repeat both directions, then use `/quit`. Expect `Logout: PeerConfirmed`.

No live grid run has been performed for this implementation. If startup stalls after `LoginAccepted`, collect the last sanitized stage and failure code; see the diagnostic steps in the protocol notes. Do not share credentials, capability URLs, raw login traffic, or packet dumps.