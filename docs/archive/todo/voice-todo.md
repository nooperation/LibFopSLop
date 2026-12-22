> Completed voice work, moved here from `../../voice-todo.md` with its notes and measurements.

# Voice: completed items

## Signaling (2026-12-20)

- `VoiceClient` / `ClientSession.Voice.cs`: provision local (spatial) and multiagent channels, trickle candidates,
  completed marker, logout break. `SpatialChannel` follows `llvoicewebrtc.cpp:710-750`: no request when the
  region or parcel disallows voice, `parcel_local_id` only for a parcel with its own channel, otherwise estate.
- Live `voice-provision` (Dore): answer + `viewer_session` received, trickle and break 200. Sending
  `parcel_local_id` for a parcel with `PF_USE_ESTATE_VOICE_CHAN` gets 401 "Parcel Voice not enabled"; Ahern
  128/128 has parcel voice off.

## V1 ICE/STUN (2026-12-20)

- `StunMessage` (RFC 8489 codec, own CRC-32 in `Crc32.cs` instead of the System.IO.Hashing package) passes the
  RFC 5769 request/response vectors. `IceTransport`: UDP 60000-60100, host candidates, controlling checks with
  USE-CANDIDATE to the server's UDP candidate, answers peer checks, consent every ~4 s (30 s expiry), RFC 7983 demux.
- Live: Janus validated the first check in ~95 ms; mapped address = our public NAT address on the same port.

## V2 DTLS 1.2 server (2026-12-20)

- `DtlsTransport`: ECDHE-ECDSA-AES128-GCM-SHA256 on P-256, EMS, renegotiation_info, use_srtp
  (SRTP_AES128_CM_HMAC_SHA1_80), mandatory client certificate checked against the SDP fingerprint, reassembly of
  fragmented handshake messages, flight resend on peer retransmission, AES-GCM records with a 64-entry replay
  window, RFC 5705 `EXTRACTOR-dtls_srtp`. PRF passes the known TLS 1.2 SHA-256 vector.
- Live: handshake finished ~200 ms after ICE on the first attempt. Janus's ClientHello (OpenSSL-style) is recorded in
  `protocol-notes.md`, "WebRTC voice".
- Bug found live: DTLS delivered application data to SCTP under its own lock while the SCTP timer sends through
  DTLS under the SCTP lock (lock-order deadlock). Both layers now run callbacks after releasing their locks.

## V3 SRTP/SRTCP (2026-12-20)

- `SrtpContext`: AES-CM + HMAC-SHA1-80, kdr 0, per-SSRC ROC estimation and 64-packet replay window, SRTCP with the
  E bit and index. Passes RFC 3711 B.3 key derivation; round trips across a sequence wrap.
- Live `voice-listen` (Dore): 223 RTP packets of the server's mixed stream decrypted (0 rejected), 9 SRTCP.

## V4 SCTP + DCEP (2026-12-20)

- `SctpAssociation`: answers INIT (state cookie, Forward-TSN supported), COOKIE-ECHO, DATA/SACK with gap blocks,
  retransmission with exponential backoff, HEARTBEAT, FORWARD-TSN, SHUTDOWN/ABORT; DCEP OPEN/ACK both ways (odd
  stream ids, we are the DTLS server). `WebRtcVoiceTransport` ties ICE+DTLS+SRTP+SCTP together and opens "SLData".
- Live: the channel opens ~1.0 s after the provision POST. Server JSON seen: `{"<self>":{"V":"1.3.2-e060ca3"}}`,
  `{"<self>":{"m":false}}`, `{"<peer>":{"j":{"p":true},"p":73,"v":true,"m":false}}`, then `{"<peer>":{"p":NN}}`
  power updates while the peer sends audio. Opus silence frames (F8 FF FE) produce no RTP to listeners; noise frames
  do (server mixing, one SSRC, 200-400 byte stereo payloads).

## V5 Opus decoder port (2026-12-20)

- libopus 1.6.1 decoder ported into `LibFopSLop.Opus` (file map, build choices and table generation in
  `docs/opus-upstream.md`): range coder, CELT (energy, PVQ, bands with theta RDO, anti-collapse, post-filter, noise
  and pitch PLC), SILK (bit-exact fixed point: indices, shell pulses, NLSF, LTP/LPC synthesis, PLC, CNG, stereo
  MS->LR, IIR/FIR resampler, LBRR FEC) and hybrid with redundancy and mode transitions. Float build; soft clip for
  the int16 API.
- All 12 RFC 6716/8251 vectors pass in stereo and mono, scored like `run_vectors.sh` with a port of
  `opus_compare.c`. Every packet's final range matches the encoder's. The SILK port passed on its first run.
- The suite took 7m20s in Debug: the JIT skips optimisation and opus_compare is O(N^2) per frame. Fixes: frames
  compared in parallel, and `<Optimize>true</Optimize>` on the codec and its tests (the codec also runs in real
  time inside Debug viewer builds). The suite now takes ~50 s.
- `PacketLossConcealmentAndFecStayInStep` runs the loss paths (FEC from the next packet, PLC), which have no
  reference output.

## V6 Audio device layer (2026-12-20)

- `LibFopSLop.Client/Voice`: `IVoiceAudioDevice` / `IVoiceAudioSource` (48 kHz; stereo render pull, mono capture
  push), `NullVoiceAudioDevice` (20 ms pull clock), and `VoicePlayback`: an adaptive jitter buffer in front of
  `OpusDecoder`. It orders by extended RTP sequence, drops late and duplicate packets, recovers a missing packet
  from the next one's LBRR when `OpusDecoder.PacketHasLbrr` (port of `opus_packet_has_lbrr`) says it has one, and
  otherwise conceals. An empty buffer is concealed for 100 ms, then goes silent and re-buffers. Target delay is
  20 + 3 x RFC 3550 jitter, clamped to 40-200 ms; bursts beyond max(2 x target, target + 80) are trimmed. Volume,
  mute, level and peak are built in. 10 unit tests in `VoicePlaybackTests`.
- `LibFopSLop.Avalonia/Audio/Voice/WasapiVoiceDevice.cs`: WASAPI shared mode over `[ComImport]` interop (no
  packages): event driven, AUTOCONVERTPCM from 48 kHz float, 20 ms buffers, MMCSS "Pro Audio", communications
  role, endpoint listing with friendly names, reopen on the default endpoint after an error.
  `VoiceAudioDevices.CreateDefault()` returns the null device off Windows.
- Probe (`agent-temp/voice-device-probe`): render on "Speakers (Realtek(R) Audio)" consumed ~47.7k frames/s in
  ~10 ms pulls. Capture could not be observed (no capture endpoint on this machine, see V6b).
- Live `voice-listen` (Dore) now runs the received stream through `VoicePlayback`: 300/300 packets, 2 mixer gaps
  concealed, 6.1 s audible of 6 s sent, max RMS 0.70, jitter 4.6 ms, target 40 ms. The first run showed 190
  "losses" in 300 frames. They were mixer ticks skipped because the speaker bot was paced by `Task.Delay(20)`
  (~31 ms); see `protocol-notes.md`, "Mixed stream timing". `LIBFOPSLOP_VOICE_WAV=<path>` writes the decoded audio.

## V7 Spatial voice session, listen (2026-12-20)

- `LibFopSLop.Client/Voice/VoiceSession.cs`: ports the spatial parts of `LLVoiceWebRTCConnection` and
  `LLWebRTCVoiceClient`. A 100 ms loop (`UPDATE_THROTTLE_SECONDS`) does provision, trickle with the completed
  marker, connect, join `{"j":{"p":true}}` and a forced position. It sends `sp/sh/lp/lh` only when the avatar
  moved more than 10 cm or turned more than 2 degrees (`MINUSCULE_ANGLE_COS`), or the ear moved. The ear (camera)
  is tethered to 50 m of the avatar head (`enforceTether`). The session reconnects when the region or parcel
  channel changes, drops the transport when logged out, and retries failures after 0.5-1.5 s, growing by 0.5-1.5 s
  up to 10 s (`connectionStateMachine`, `llvoicewebrtc.cpp:3140-3380`). Data channel parsing follows
  `OnDataReceivedImpl` (`:3391-3600`): self `V` version; primary-only joins; `l` leave (never self); `p`
  level/128; `v` speaking; `m` moderator mute. Joins of speakers we muted or re-gained answer with the `m` and `ug`
  maps; `SetUserMute` and `SetUserVolume` (x200) send them at once. Breaks are sent on leave and stop. 4 unit
  tests (`VoiceSessionTests`).
- Viewer: `MainViewModel.Voice.cs`. One session per logged-in client while `EnableVoiceChat` is on (official
  default on), pulled by `VoiceAudioDevices.CreateDefault()`. Gain is mute x master x `AudioLevelVoice` (default
  0.5, linear like `setReceiveVolume`). `VoiceEarLocation` is 0 camera, 1 avatar, 2 mixed. The session is updated
  from the 50 ms audio timer, with decode and mixing on the WASAPI thread. `LIBFOPSLOP_NO_VOICE=1` turns it off.
  The diagnostics action `voice` was added, and state/join/speaking/leave transitions are recorded as `voice`
  events.
- Live `voice-session` (Dore, two bots): Up in 1.2 s, server `1.3.2-e060ca3`; NopBot joined at +1.1 s, speaking,
  quiet and left all seen; 300/300 packets, 6.08 s audible.
- Live viewer (badcoder in Dore, NopBot `gui-peer-voice`): the viewer joined in 1.4 s and played both 6 s noise
  bursts on "Speakers (Realtek(R) Audio)". Events: NopBot joined, speaking 3.0 s / quiet / speaking 3.2 s / quiet
  per burst (the server's VAD splits steady noise), then left 2.8 s after its break. A third resident already in
  Dore voice was listed on join.

## V8 Opus encoder port (2026-12-20)

- `LibFopSLop.Opus/OpusEncoder.cs` ports `opus_encoder.c` in full: mode/bandwidth/channel decisions, FEC and DTX,
  CBR/VBR/CVBR, SILK, hybrid and CELT with redundant transition frames, 2.5-120 ms frames (multi-frame packets via
  the repacketizer), `opus_encode` and `opus_encode_float`. SILK float encoder (`SilkEncoder*.cs`, `SilkNsq.cs`,
  `SilkPitchAnalysis.cs`), CELT encoder (`CeltEncoder.cs`, `CeltEnergy.Encoder.cs`) and the complexity >= 7 tonality
  analysis with its MLP (`TonalityAnalysis.cs`, generated `AnalysisTables.Data.cs`). File map and bit-exactness
  pitfalls in `opus-upstream.md`.
- Verified against libopus 1.6.1 compiled with MSVC (`/O2 /fp:precise /DFLOAT_APPROX`) by a packet-and-range
  comparison harness: 328/328 configurations identical (8-48 kHz, mono/stereo, all applications, complexity 0-10,
  forced and auto modes, 2.5-120 ms, CBR/VBR, FEC with loss, DTX, forced bandwidth/signal, float API).
- Bugs found by the harness: missing `!inWBmodeWithoutVariableLP` in the SWB/FB cap; VAD scratch 320 instead of
  1.25 x frame length (heap corruption); 120 ms needs a 6 x 20 ms input buffer; `HB_gain` halved although `SHR32`
  is a no-op in the float build (hybrid tail bytes differed while the range state matched).
- Allocations: CELT encode allocated ~10 KB per packet through static helpers (`quant_all_bands`, pitch search,
  `clt_compute_allocation`). These now use per-thread `OpusScratch` buffers and stackalloc. Steady state is 18-65 B
  per packet (complexity 9 stereo), which the new `SteadyStateEncodingDoesNotAllocate` test bounds at < 64 B per frame
  over three configurations. Speed: 48 kHz complexity 9 mono ~20x realtime offline, 1.5 ms per 20 ms frame live.
- Tests: `OpusEncoderTests` (20): reference SHA-256 digests for 7 configurations on an integer-only test signal,
  round trips through our decoder with matching final range and forced modes in the TOC, the allocation bound and
  argument checks. Full `dotnet test` passes (Avalonia 2505, Opus 49, protocol 1369, Jpeg2000 1051).
- Live `voice-listen` (Dore) now talks through the encoder (48 kHz mono VOIP, 32 kbit/s, complexity 9): a 330 Hz
  then 660 Hz tone with a 4 Hz swell. Sent 18 hybrid FB + 282 CELT FB packets; the listener decoded the server mix
  (301 packets, 1 mixer gap concealed, 5.98 s audible) with tone power ratios of 2.1e6 (first third) and 6.0e6 (last
  third). The check now fails unless both ratios exceed 4.

## V9 Talk (2026-12-20)

- `VoiceMicrophone` (Client/Voice): capture samples in any chunk size → `VoiceCaptureProcessor` in 10 ms blocks →
  Opus (48 kHz mono VOIP, 32 kbit/s, complexity 9, in-band FEC) → `VoiceSession` sends to the connection that is up
  (marker on the first packet of a spurt or connection). Allocation free per frame (unit-tested < 64 B); RTP send and
  SRTP protect now use preallocated buffers too (`SrtpContext.ProtectRtp(span, span)`).
- `VoiceCaptureProcessor`, an in-tree stand-in for the WebRTC APM configuration of `llwebrtc.cpp:353-374, 579-619`:
  80 Hz Butterworth high-pass; `VoiceNoiseSuppressor` (20 ms sqrt-Hann STFT, 10 ms hop, minimum-tracking noise,
  decision-directed Wiener gain, WebRTC suppression levels 6/12/18/21 dB; level 4 measured 20.7 dB on white noise);
  `VoiceGainControl` with AGC2 adaptive-digital limits (15 dB initial, 50 dB max, 6 dB/s, noise under -50 dBFS) and
  a -1 dBFS limiter; then a port of LLCustomProcessor (gain changes hold 30 ms and ramp 20 ms; energy is the int16
  RMS over 30 blocks; level = 0.18 + 0.005 x 20log10(energy), `llvoicewebrtc.cpp:91-100, 1362-1371`). Capture
  restarts keep the noise and gain state (the official APM persists); otherwise each PTT spurt would learn its first
  500 ms as noise.
- Viewer (`MainViewModel.Voice.cs`): `updateMicMuteLogic` (PTTCurrentlyEnabled default on, PushToTalkToggle default
  on, mic mute override, closed while voice is not up); with StopMicCaptureWhenMuted (default on) capture stops
  MUTE_FADE_DELAY_MS (500) after muting and restarts on unmute. Settings AudioLevelMic, VoiceNoiseSuppressionLevel,
  VoiceAutomaticGainControl, VoiceInputAudioDevice. Inputs: middle button (toggle_voice / mouselook voice_follow_key,
  `llviewerinput.cpp:907-930`, key_bindings.xml MMB) and the gamepad's Toggle speak, which had no consumer before.
  Diagnostics `voice` gained talk controls, `talk` (test tone/WAV through the real path via `VoiceTestFeed`) and a
  `microphone` block.
- Tests: `VoiceCaptureTests` (10): FFT round trip, high-pass, noise suppression, AGC and limiter, mute ramp timing,
  packetisation/markers/decode with odd chunk sizes, muted silence, capture-restart state, allocations.
- Live (Dore, viewer as badcoder, NopBot running `gui-peer-voice-hear`): `voice talk=` 5 s at 330 Hz, then 5 s at
  660 Hz. The viewer sent 250 packets per spurt (50/s; 0.71-0.75 ms encode per frame, ~40 kB for 10 s); NopBot
  decoded 501 RTP packets from the server mix (3 lost) and reported 330 Hz for six audible seconds, then 660 Hz for six.
  Repeated after the state-persistence fix with the same result; the AGC settled at 0 dB for the loud tone.
- Not observable here: real microphone capture (no capture endpoint on this machine, V6b). Echo cancellation and
  transient suppression are not ported (V13).

## V4b RTCP from our side (2026-12-20)

- `LibFopSLop.WebRtc/Rtcp.cs`: compound SR/RR + SDES CNAME writer (the CNAME is the offer's `a=ssrc ... cname:`),
  SR/RR parser, and `RtpReceiveStatistics` (RFC 3550 A.1/A.3/A.8: extended highest sequence across wraps,
  cumulative and interval loss, interarrival jitter; timestamp jumps over 1 s are not fed to the jitter).
- `WebRtcVoiceTransport` sends a report every 5 s randomised to 2.5-7.5 s (first after half that): an SR when we sent
  audio since the last report (NTP now, RTP timestamp extrapolated from the last packet, packet and octet counts),
  otherwise an RR, with one block per received SSRC carrying LSR/DLSR from the server's last SR. Incoming SRs are
  remembered; a block naming our SSRC becomes `RemoteReport` (loss, cumulative loss, jitter, RTT = A - LSR - DLSR).
- `VoiceSession` exposes `UplinkReport`/`DownlinkReport`, and the uplink loss sets the encoder's packet-loss
  percentage in 0/1/5/10/20 % buckets with hysteresis (`VoiceMicrophone.ApplyUplinkLoss`), so LBRR FEC turns on
  only when the server is actually losing our packets.
- Tests: `RtcpTests` (7): SR/RR/SDES layout and round trip, loss across a sequence wrap with interval reset, jitter,
  SRTCP protect/unprotect, the NTP round-trip arithmetic, loss buckets.
- Live `voice-listen` (Dore): the speaker sent 1 SR during 6 s of talk and received 6 RTCP packets; the server's RR on
  our stream reported 0 % loss, 8.85 ms jitter and an 83 ms round trip (so it parsed our SR). The listener's RR on the
  server mix carried the server's LSR, 1 lost packet (a skipped mixer tick) and 2.9 ms jitter.

## V4c Portable AES-GCM (2026-12-20)

- `LibFopSLop.WebRtc/AesGcmCipher.cs`: AES-128-GCM (96-bit nonce, 128-bit tag) on the platform `AesGcm` when
  `AesGcm.IsSupported`, otherwise SP 800-38D on AES-ECB (available on every runtime) with a branch-free bitwise GHASH
  and a fixed-time tag compare; a bad tag throws `AuthenticationTagMismatchException` like the platform class.
  `DtlsTransport` records use it; `LIBFOPSLOP_PORTABLE_GCM=1` forces the portable path, `NativeGcm` reports which.
- Tests: `AesGcmCipherTests` (5): the GCM paper's AES-128 test cases 2-4, 200 random records identical to the
  platform's ciphertext and tag, tamper and AAD-mismatch rejection.
- Live `voice-listen` (Dore) with `LIBFOPSLOP_PORTABLE_GCM=1`: handshake, data channel open in 1.0 s, 16 server
  messages decrypted, audio and RTCP (87 ms RTT) as usual.

## V10 Viewer UI (2026-12-21)

- Status bar: Speak button (commands.xml "speak": press/release go through `inputUserControlState`, so it toggles or
  holds per PushToTalkToggle; a keyboard activation toggles), own mic meter (`VoiceMicrophone.Level`, notified only on
  a change of 0.02 or more) and connection text. Hidden when EnableVoiceChat is off.
- Nearby: a speaker dot per row (grey in voice, green and brighter while speaking, red when muted by you); the accessible
  name gains "in voice" / "speaking" / "muted". Context menu: Voice volume… (`VoiceVolumeWindow`, floater_voice_volume:
  0-100 slider with 50 normal, disabled and 0 while muted, Mute voice disabled for Lindens) and Mute/Unmute voice.
- Per-speaker volume: official 0..1 scale sent as `ug` x200 (the session clamp was 0..2 by mistake), non-default values
  saved per resident (`VoiceSpeakerVolumes`, like volume_settings.xml) and re-sent on each session start.
- Voice mute goes through the mute list (`ChatClient.ToggleVoiceMuteAsync` = toggleMuteVoice; `IsVoiceMuted` =
  `isMuted(id, flagVoiceChat)`, reading only the list). `VoiceSession` applies list mutes on join and re-syncs the `m`
  map every 500 ms (onChangeDetailed). Two library fixes found on the way: `AddServerMuteAsync` added every entry to
  the local text filter, even ones with text allowed (sound-only or voice-only mutes hid chat); and the first toggle
  passed the stored flags instead of the channels to mute (it saved "everything but voice").
- Voice dot (LLVoiceVisualizer): the official `voice_meter_dot`/`voice_meter_rings` textures, 0.1 m dot 0.3 m above
  the tag anchor at 0.7 opacity, six waves triggered by amplitude, 0.4 s fade, x1.5 expansion pop, grey-green-red tint
  (10 pre-tinted ring textures). Rides the name-tag quad pass; no dot for yourself in mouselook; speech of residents on
  the mute list is not shown. `VoiceVisualizerEnabled` in Preferences.
- Preferences Voice tab: enable, voice volume + mute, mic volume (AudioLevelMic 0-200) with level meter, push to talk
  on/off and toggle, noise suppression Off..Max, hear voice from, mic and speaker device pickers (unplugged devices stay
  listed), AGC, voice dot. Device changes reopen the render/capture stream live.
- Allocation: participant polling uses `CopyParticipants` into a reused list (`VoiceParticipantState` is now a
  struct); Nearby/indicator sets are reused; the viewport copies indicators into its own dictionary per frame.
- Diagnostics: `/status.voice`, `/status.renderer.voiceDotsDrawn/voiceWavesDrawn`, `voice` `speakButton`,
  `toggleVoiceMute`, `visualizer`, participants `mutedByUs`/`volume`, `preferences` `voice` {...}.
- Live (Dore, NopBot talking via `gui-peer-voice` with `LIBFOPSLOP_PEER_TALK_BURSTS`): Nearby showed "Speaking", 2 dots
  and 4-5 waves drawn (capture shows green waves over NopBot). Mute voice: 308 -> 0 forwarded packets per 7 s, waves 0;
  unmute: 310. Block/unblock through `blockAvatar` reached voice via the sync (217 -> 0 -> 209). Speak button toggle and
  hold both drove ptt/mic open; window capture showed the accent "Speaking" button, meter and "Voice connected
  (estate)". Preferences: dot off -> 0 dots; gain 1.5 and NS 2 reached the processor; output device switch reopened
  playback on "Speakers (Realtek(R) Audio)". Speaker volume 25 saved one entry, reset to 50 removed it.
- Tests: `WorldVoiceVisualizerTests` (5), `VoiceMuteToggleMutesOnlyVoiceThenRemovesTheEntry`; the server-mute session
  test now mutes the text channel (a sounds-only mute no longer filters chat, matching `isMuted(id, flagTextChat)`).

## V10b Lip sync, voice-level gestures, AFK (2026-12-21)

- Lip sync (idleUpdateLipSync / lipSyncOohAah): `WorldLipSync` holds the settings.xml strings (Ooh
  `1247898743223344444443200000`, Aah `257998776531013446642343`, power transfers `0012345566778899` /
  `0000123456789`, 24 frames/s, digit x 0.11). The Ooh/Aah weights go to Lipsync_Ooh (71) / Lipsync_Aah (70) through
  the same head-morph rebuild as blinks (merged with blink and hand-pose weights; ~40 ms steps, rebuilt on a 0.1
  change, explicit zeros at rest). Only drawn classic bodies within the morph distance rebuild. LipSyncEnabled is in
  Preferences > Voice and the `voice` action.
- Self speaking is now the local meter above SPEAKING_AUDIO_LEVEL 0.30 (predUpdateOwnVolume,
  `llvoicewebrtc.cpp:2063-2075`) instead of the server's flag for us.
- While you speak: the gesticulation level (0.2..1.0 split at 0.2/0.4/0.6) fires `/voicelevel1-3` through the active
  gesture triggers when it changes, AFK is cleared and the 300 s away countdown restarts (`llvoavatar.cpp:3099-3140`).
- Live (Dore): a 5 s self test tone (level 0.53) gave gesticulation level 1, 40 lip rebuilds, peak weight 0.65; with
  `away enabled=true` the ANIM_AGENT_AWAY signal was on and a 3 s tone cleared it. NopBot's speech made no lip rebuilds
  because its classic head is hidden by a mesh body (the gate is correct). No `/voicelevel` gesture is active on the
  account, so the gesture firing itself was not observed (it uses the chat-trigger matcher).
- Tests: `LipSyncFollowsTheOfficialDigitStrings`, `GesticulationLevelsSplitTheAmplitudeRange`.

## V11 Crossings, neighbour regions, renegotiation, logout break (2026-12-21)

- `VoiceSession` holds one `Connection` per voice server (region handle, optional parcel id, its own
  `VoicePlayback`, transport, viewer_session, retry back-off). Estate voice wants the agent's region plus neighbours
  from `ClientSession.CollectVoiceRegions` (updateNeighboringRegions: 8 probes 100 m out, 256 m regions, seed up and
  `VoiceServerType` webrtc); a parcel channel wants only the agent's region with `parcel_local_id`. Changing session
  (estate <-> parcel, another parcel) closes everything; otherwise only out-of-range connections close.
- Each connection connects in the background, so one slow provision no longer stalls position updates. The agent's
  region joins with `p:true` and gets microphone packets and the uplink RTCP; on a crossing the join is re-sent with or
  without `p` (`PrimaryFlips`). Data (position, mute, gain) goes to every live connection; joiner replies go back on
  the reporting connection; participants carry their primary region (leave from a neighbour server is ignored,
  closing a connection drops its region's participants).
- `VoiceMix` sums the per-connection streams (copy-on-write list, `Vector<float>` add/scale, one gain), replacing the
  single `VoicePlayback` as `VoiceSession.Playback`.
- Region-targeted signalling: `ProvisionVoiceAsync` / `SendVoiceSignalingAsync` / `BreakVoiceConnectionAsync` take a
  region handle; a neighbour uses its child seed's grants (`VoiceClient.ProvisionRegionAsync`, `CollectRegions`).
- Renegotiation: no ICE consent reply for 15 s (`IceTransport.ConsentAgeMs`), a transport failure or the diagnostics
  `voice renegotiate=true` drops the connection with its break and provisions it again after the back-off.
- Sign out leaves voice first (bounded 3 s) so each server gets its break while capabilities are valid; voice is not
  restarted while signing out. New `logout` diagnostics action.
- Fixed on the way: `AvatarClient.Location` returned null-or-threw; it now returns null when no session is connected
  (a failed teleport logged the session out and `RefreshRenderWaterBodies` crashed the viewer).
- Live (Dore): at x=250 two connections up (Dore primary, Ahern 255232/256512), all four edges likewise open their
  neighbour. `renegotiate`: both down with `transport:diagnostics`, both back within 9 s (connects 2 -> 4). NopBot
  talking at Dore/244/128: Dore connection 204 RTP, Ahern 0, 2 participants (no duplicates). x=128 closes the Ahern
  connection, x=250 reopens it, primary kept. Sign out: `breaksSent` 2, last status 200.
- Not observed: an estate-to-estate primary flip (Ahern parcels disallow voice; other regions are off limits).
- Tests: `LeaveFromANeighbourServerKeepsTheParticipant`, `MixSumsStreamsAndAppliesGainOnce`.

## V12 Group and P2P calls (2026-12-21)

- Library: `ChatClient.RequestVoiceCallAsync` (ChatSessionRequest "call", returns `VoiceCallChannel`; 403 ->
  `ConferenceException("VoiceNotAllowed")`), `AcceptVoiceInvitationAsync`, `StartP2PVoiceAsync` now uses the
  agent-XOR-other session id (`LLIMMgr::computeSessionID`). ChatterBoxInvitation with a `voice` block raises
  `VoiceCallInvitationEvent` (P2P from `invitation_type` 2, channel when present); a p2p call from a voice-muted
  caller is declined in the library (`llimview.cpp:3705-3713`) and the event carries `AutoDeclined`.
- `VoiceSession` call mode: `JoinCall(channel, waitForPeer, hangUpWhenAlone)` replaces spatial voice with one pinned
  multiagent connection (always primary); `VoiceCallState` Connecting/Ringing/Connected/Ended; ends with `PeerLeft`
  on p2p when the other party leaves, or after 3 provision failures. `LeaveCall` returns to estate voice.
- Viewer: Nearby "Voice call", group window "Voice call", incoming-call bar (Answer/Decline), Hang up button,
  `/status.voice.call`, diagnostics `voiceCall` (start/startGroup/accept/decline/hangup). PTT turns on for p2p when
  PushToTalkToggle is set (`llvoicechannel.cpp`).
- Live (Dore, badcoder viewer + NopBot `gui-peer-voice-call`, `LIBFOPSLOP_PEER_CALL=answer|call`):
  - viewer -> NopBot: Connected ~1 s after answer, viewer 394 RTP, NopBot heard 330 Hz for 6 s; NopBot hang-up ->
    viewer `Ended PeerLeft`, back to Estate.
  - NopBot -> viewer: invite seen 10 s after calling (channel in the invite), Answered -> Connected in 1 s, viewer
    395 RTP / 250 mic packets, NopBot heard 660 Hz 5.06 s; viewer Hang up -> NopBot `OtherHungUp`.
  - Decline: invitation cleared; the caller only receives ChatterBoxSessionAgentListUpdates and keeps ringing.
  - Bad Coders group call: NopBot got an `invitation_type` 0 invite with the channel, joined `ad-hoc`, heard 550 Hz;
    the group call stays up after NopBot leaves (no hang-up-on-last-leave for groups).
- Bugs found on the way: the viewer never subscribed to `VoiceCallInvitationEvent` (SlSessionService subscribes per
  type); a stale by-id agent mute of NopBot (flags 0) silently auto-declined its calls (removed;
  `blockByName all:true` now lists the full mute list). `LIBFOPSLOP_TRACE_EQ` prints ChatterBoxInvitation bodies.
- Test: `VoiceCallInvitationsCarryTheChannelAndCallPostsReturnCredentials`.

## V13a World sounds on the voice device layer (2026-12-21)

- `AudioMixer` implements `IVoiceAudioSource` (span read, 48 kHz instead of 44.1 kHz; clips are already linearly
  resampled per voice, wind noise derives its filter period from the rate) and `WorldAudioEngine` takes a
  `Func<IVoiceAudioDevice>` (`VoiceAudioDevices.CreateDefault()`: WASAPI shared render on Windows, the pull-clock
  null device elsewhere, so non-Windows builds keep the mixer moving instead of failing on WaveOut). Sound previews
  (Sound window, gesture editor) decode through `AudioClip.Decode` and play with the new `ClipPlaybackSource`.
- Live (Dore): `audio` reports output open on "Speakers (Realtek(R) Audio)", ~48k frames mixed per second, a UI
  sound peak 0.2185 next to wind 0.0011-0.0016, with estate voice Up at the same time on its own stream;
  `soundPreview` of a 0.05 s UI sound: playing after start, finished after 0.078 s, not playing after.
- Tests: `ClipPlaybackResamplesToTheDeviceRateAndFinishesOnce`; `FinishedOneShotsAreRemovedAndLoopsWrap` now reads
  1024 frames (512 frames at 48 kHz cover only 4.7 loops of its 100-frame clip).

## V11b Crossing flip observed (2026-12-21)

- Miramare (254720/256512, west of Dore) allows estate voice; the user allowed two adjacent regions for this check.
- First crossing showed `connects` 4 -> 6: the new `VoiceSession.ConnectionLog` (also in the `voice` record as
  `connectionLog`) showed the region just left being removed because it was briefly absent from the neighbour set
  (`remove 254976/256512 (active 254720/256512, wanted 254720/256512)`) and re-added 0.6 s later. Fix: a live
  connection outside the wanted set is closed only after 5 s (`UnwantedGraceMs`); calls are exempt.
- After the fix, walking Miramare -> Dore -> Miramare -> Dore: `primaryFlips` 2 -> 4 -> 6 -> 8 (both connections flip
  each time), `connects` stayed 4, state Up throughout. Walking ~130 m into Miramare closed Dore after the grace.
- Hearing across the border: NopBot (`gui-peer-voice`) talking at Dore/10 reached the viewer at Miramare/242 on the
  non-primary Dore connection (598 RTP of 600 sent; 2 participants while talking, 1 after its leave). The reverse
  (`gui-peer-voice-hear`, a single Dore connection) heard nothing from the viewer talking in Miramare (300 mic
  packets sent to the Miramare primary): the server mixes a speaker only on its own region's server, so a listener
  needs its neighbour connection, as the official viewer keeps.

## V13b Echo cancellation and transient suppression (2026-12-21)

- `VoiceEchoCanceller` (in-tree, not an AEC3 port): partitioned-block frequency-domain NLMS (overlap-save, 1024-point
  FFT, 32 × 480-sample partitions = 320 ms of device latency plus room tail), MDF-style step control from a leakage
  regression (per 16 frequency bands), one partition's gradient constraint per block, a fixed 0.5 step until first
  convergence, and a divergence guard (pass the microphone when the output has 2× its energy and the estimate is
  significant; reset after 50 such blocks above -60 dBFS). The reference is what `VoiceMix` plays after gain
  (`EchoReference`), downmixed into a lock-free ring; the capture side takes 480 samples per block on a steady
  timeline, advances it by the wall-clock pause after a push-to-talk restart (`NoteCaptureRestart`), and corrects
  render/capture clock drift one sample at a time when the ~2 s backlog average moves 0.5 ms. Idle (reference silent
  longer than the filter) skips the transforms. The residual echo (band leakage × echo-estimate power) feeds the noise
  suppressor's Wiener gain (2× over-subtraction, -26 dB floor); the suppressor keeps its STFT path while noise
  suppression is off so echo can switch in without a timing jump. Order: high-pass, echo canceller, suppressor, AGC
  (the APM order, llwebrtc.cpp:361-374). Setting VoiceEchoCancellation (default on, llvoicewebrtc.cpp:542-545),
  Preferences > Voice "Echo cancellation".
- Transient suppression: the ADM's key_pressed flag (llwebrtc.cpp:72-98) becomes `NoteKeyPress` from a tunnel
  KeyDown class handler on every viewer window. Within 150 ms of a key press, a block where ≥60% of the 2-16 kHz bins
  jump 10 dB over their slow background is a click: it and the next block are clamped to 2× background from ~94 Hz up.
- Offline (`VoiceEchoCancellerTests`, synthetic speech-like far end through a 40 ms + 150 ms decaying room):
  ERLE after 6 s 33 dB; with the residual suppressor 47 dB; double talk keeps the near end 18.6 dB over the
  distortion and ERLE is 32.7 dB after it; 200 ppm render drift 21 dB linear (27 dB with the suppressor); Release
  cost 0.20 ms per 10 ms block with far-end audio, 0.10 ms idle. Tuning notes: a global leakage was dominated by low
  bands (50 ppm drift fell to 9 dB total; per band 23 dB); "bypass when error > microphone" let the whole echo through
  in ~half the double-talk blocks (cross term), fixed by the 2× rule (double talk 12 -> 19 dB); a step leakage floor of
  0.05 instead of the raw 0.005 raised ERLE after 6 s from 21.6 to 31 dB; an instantaneous-error step cost 3 dB ERLE
  for 0.5 dB of double talk and was dropped.
- Key clicks (`VoiceCaptureTests`): a 4 ms broadband click after a key press is reduced >15 dB; without a key press
  and for a voiced onset while typing nothing changes.
- Live (Dore): with the canceller on, NopBot heard the viewer's 550 Hz test tone for 6.06 s (far end silent, 0.65 ms/
  block before the idle path); with NopBot talking at the same time (`LIBFOPSLOP_PEER_HEAR_TALK=1`, 1500 packets) the
  viewer's canceller saw 1955 far-active blocks and NopBot still heard the 660 Hz tone for 12.14 s; no divergences,
  0.42 ms/block live. No acoustic echo path exists on this machine (no microphone), so cancellation itself is
  measured offline only (V13c).
- Calls from conversations: the chat header has a Voice call button for IMs (p2p), group chats and ad-hoc
  conferences (ChatSessionRequest "call" on the session id, the IM floater's call button). Live: from the Bad Coders
  group conversation the call went Connecting -> Connected.

## V14 Choppy voice while the world view renders (2026-12-21)

User report: voice turns robotic and choppy, worst while the world view renders. Measured in Dore (draw distance
256, quality 2) with NopBot sending 10 x 6 s bursts (3,000 packets) and the `voice` action's counters:

- **Cause: the output device starved during garbage collections.** The WASAPI render thread (Highest + MMCSS "Pro
  Audio") is managed, so every GC suspends it. Ephemeral pauses were 26-69 ms (13 in 60 s, server GC, 1.6-2.1 GB
  heap, 74% machine memory load), longer than the 20 ms device buffer. Baseline: 38 device starvations, 47 late
  wake-ups, one 157 ms fill, 93 concealed frames, 16 jitter-buffer underruns. `late` was 0 in every run: no packet
  reached the jitter buffer after its playout time, so the receive path was not the bottleneck.
- **Adaptive device queue.** The WASAPI buffer is 200 ms; render keeps a queue that starts at 40 ms, grows 20 ms per
  starvation up to 160 ms and shrinks 10 ms after 30 s without one (`WasapiVoiceDevice`). Capture uses the same
  200 ms buffer (it drains whatever arrived, no added latency). The echo canceller's 320 ms filter covers the queue.
- **In-order refill.** After a pause the receive backlog is still in the socket; a device topping up its whole queue
  at once concealed ahead of it. While 20 ms or more is queued the device pulls at most
  `IVoiceAudioSource.BufferedFrames`: in-order audio from the next expected packet (`VoicePlayback`), least over the
  streams (`VoiceMix`). A missing packet keeps its reordering slack until the device must pull.
- **Dedicated receive thread.** `IceTransport` reads on a Highest-priority thread with a blocking `ReceiveFrom`
  instead of the thread pool (`LIBFOPSLOP_VOICE_RECEIVE_POOL=1` restores the old loop). No measurable change in
  late packets (0 either way); it keeps voice receive off a pool that texture decodes and mesh builds can saturate.
- **Peer sender.** `gui-peer-voice` paced frames with `Task.Delay(1)` on the pool; on the same busy laptop it sent
  late and the server mix dropped ticks, which looked like loss on the viewer (2,876 of 3,000 received). It now
  paces on a Highest thread (`maxLateMs` per burst, 15-19 ms) and 2,968-2,983 arrive.
- Result (same scene, back to back): device starvations 38 -> 6 (queue settled at 130-150 ms), lost 41 -> 20,
  concealed 93 -> 82, underruns 16 -> 13. About 10 underruns and 50 concealed frames are the ten talk-spurt ends
  (an empty buffer conceals up to 100 ms as it fades), so the remaining excess is small.
- Diagnostics: `voice` action `device.renderStarvations`, `renderLateWakes`, `maxRenderFillMs`, `renderQueueMs`;
  `connections[].rtpGapsOver60Ms`, `maxRtpGapMs`, `dedicatedReceiveThread`; `/status` `runtime.gc.lastPauses`.
  Unit tests: `BufferedFramesCountsOnlyInOrderAudioWhilePlaying`, `MixReportsTheLeastBufferedStream`.
