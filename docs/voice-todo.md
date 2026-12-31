# Voice todo (WebRTC)

Goal: listen and talk in Second Life WebRTC voice with no third-party packages. Everything is ported in-tree, like
`LibFopSLop.Jpeg2000`. The core must stay cross-platform (desktop and, later, mobile); OS-specific code is only
allowed behind the audio device interface.

References (read-only):
- `D:\libs\viewer\indra\newview\llvoicewebrtc.cpp` and `indra\llwebrtc\llwebrtc.cpp` are the ground truth for
  signaling, the data-channel JSON and audio settings.
- `D:\libs\opus` holds the official libopus **1.6.1** release (Xiph.Org Foundation, BSD-3-Clause), from
  `https://downloads.xiph.org/releases/opus/opus-1.6.1.tar.gz`. Its SHA-256
  (`6ffcb593207be92584df15b32466ed64bbec99109f007c82205f0194572411a1`) matched Xiph's published `SHA256SUMS.txt`.
  Port from this tree; the port is tracked in `docs/opus-upstream.md` and listed in `THIRD_PARTY_NOTICES.md`.
- Protocol facts and the observed Janus answer are in `docs/protocol-notes.md`, "WebRTC voice".

Done (details and measurements in `archive/todo/voice-todo.md`): signaling, V1 ICE/STUN, V2 DTLS 1.2 server,
V3 SRTP/SRTCP, V4 SCTP + "SLData" data channel, all live verified in Dore with `voice-listen` (two bots; the server
forwards decrypted mixed Opus RTP and speaking/power JSON). V5 Opus decoder (libopus 1.6.1 port, all official
vectors pass bit exact). V6 audio layer: `IVoiceAudioDevice`, `VoicePlayback` jitter buffer, WASAPI render
(capture unverified, see V6b). V7 spatial session (`VoiceSession`; the viewer joins Dore voice, hears NopBot and
records its join/speaking/leave). V8 Opus encoder (bit exact with libopus 1.6.1 in 328 configurations; the
server mixes our encoder output live). V9 talk path (processing, PTT/mute logic, capture lifecycle; a viewer test
tone was heard by a peer). V4b RTCP SR/RR (the server reports an 83 ms round trip on our stream; its loss
drives the encoder's FEC). V4c portable AES-GCM for runtimes without `AesGcm` (checked live with
`LIBFOPSLOP_PORTABLE_GCM=1`). V10 viewer UI (Speak button and meter, Nearby speaker dots, per-speaker volume and
mute-list voice mute, the over-head voice dot, Preferences Voice tab with device pickers, `/status.voice`). V10b lip sync,
/voicelevel gestures and AFK clearing while speaking. V11 neighbour-region connections, renegotiation and the
logout break. V12 p2p and group calls (both directions, decline, hang-up, the muted-caller auto-decline). V13a
in-world sounds and sound previews on the voice device layer. V11b crossing flips observed (Dore/Miramare). V13b
echo cancellation and key-click transient suppression (offline measured; live with a real microphone pending, V13c).
Android backend (`AudioTrack`/`AudioRecord`, `LibFopSLop.Android/AndroidAudioDevice.cs`; `docs/android-todo.md`, Step 5). A device that
cancels echo or noise itself says so (`IVoiceAudioDevice.CancelsEcho`, `SuppressesNoise`) and ours is left out. A p2p call that nobody
answers ends by itself (45 s for the caller, 8 s for whoever answered too late), and the microphone closes when any call ends.

## Open

- **V14b GC pauses still reach 160 ms.** V14 (archived) made voice survive pauses up to about 150 ms with an adaptive
  device queue; six starvations remained in a 90 s test because one fill took 163 ms. Server GC ephemeral pauses
  were 26-69 ms (13 per minute). `DOTNET_gcServer=0` cut them to 5-10 ms (119 per minute) but one full blocking
  collection took 915 ms and total pause time rose from 1.2% to 5.4%, so it is not a fix as is. Try server GC
  with a gen0 budget cap (`GCgen0size`), find what promotes ~1.5 GB per gen2 cycle, and lower allocation (30 MB/s
  in Dore). This also removes render hitches.
- **V6b Capture endpoint check.** `WasapiVoiceDevice` capture is coded but unobserved: this machine has no capture
  endpoint (`ListInputs()` empty, default endpoint "Element not found"). On a machine with a microphone: open the mic
  (`voice ptt=true`), check `microphone.samplesCaptured` grows at 48k/s, `level` follows the voice and a peer hears it
  (`gui-peer-voice-hear` reports the talker's pitch). The rest of the talk path is verified with `voice talk=`.
  Core Audio and PulseAudio backends are later work.
- **V13c Hand test of echo cancellation and key clicks.** Needs a microphone and speakers (no headset): with someone
  talking, check they do not hear themselves; `voice` shows `microphone.echoCancellation.adapted` true and `erleDb`
  rising (15-30 dB is good), `divergences` 0. Type while talking: `transientsSuppressed` grows and the peer hears fewer
  clicks. Toggle Preferences > Voice > Echo cancellation to compare. If echo leaks right after each push-to-talk
  press, look at `resyncs` (each is a re-alignment the filter must re-learn). A real-input FFT would halve the
  0.2 ms/block cost (Release, far end active) if mobile needs it.
- **V13 Later.** NAudio is left only for Ogg Vorbis decoding (`AudioClip.Decode`,
  `SoundPreviewService.ReadInfo`) and Windows Media Foundation parcel music streams (MP3/AAC); dropping it needs
  in-tree Vorbis and MP3/AAC decoder ports.
