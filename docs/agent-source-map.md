# Agent source map

Last checked against the working tree: 2026-12-16. Paths are repo-relative. This is the agent entry
point: a routing index, not a specification. All documentation lives in `docs/` except the root
`README.md` (library overview) and `THIRD_PARTY_NOTICES.md` (licences). Start here, then follow section 4.

## 1. Top-level projects and directories

| Path | Responsibility |
| --- | --- |
| `LibFopSLop.Protocol/` | `net11.0` class library: LLUDP packets and message codecs, LLSD codecs, login and capability HTTP services, media codecs, file transfer. No session or UI. |
| `LibFopSLop.Client/` | `net11.0` class library: `SecondLifeClient`, the one-session `ClientSession`, feature clients, observed scene/object state, events and the shared asset disk cache. |
| `LibFopSLop.Viewer/` | What every viewer app shares: scene, OpenGL `WorldViewport`, character, services, view models, controls, diagnostics server and offline fixture. No windows, no start-up, no desktop package. Its namespaces are `LibFopSLop.Avalonia.*`, from where it was split off (2026-12-28). References `LibFopSLop.Client`. |
| `LibFopSLop.Avalonia/` | FopSLop Viewer, the Avalonia 12 desktop app: `App`, `Program`, `MainWindow`, `Views/`, `Styles/`, and the services that need a window or a Windows package (`DesktopDiagnosticsServer`, `RetainedSwapChain`, `ScreenPrivacy`, `WindowPlacementKeeper`). |
| `LibFopSLop.Android/` | The phone app over `LibFopSLop.Viewer`; needs the Android workload, so it is not in `LibFopSLop.slnx`. See `docs/android-todo.md`. |
| `LibFopSLop.Avalonia.Tests/` | xUnit tests for viewer math, scene/geometry, picking, view models, services and shader source assembly. Has `InternalsVisibleTo` from the app. |
| `LibFopSLop.Tests/` | xUnit tests for protocol/client: `SimulatorFixture` (offline UDP simulator), `GridFixture` (login/HTTP test data), `SessionTests.<Feature>.cs`, codec/wire tests. |
| `LibFopSLop.LiveTests/` | Console live-grid checks, one `Features/<Name>Checks.cs` per `--feature`; asserts peer-observable outcomes using smoke accounts. |
| `LibFopSLop.Jpeg2000/` | In-tree C# port of the OpenJPEG decoder plus our encoder (lossless, and lossy to a size); byte-exact against `opj_decompress`. Upstream mapping: `docs/jpeg2000-upstream.md`. Tests in `LibFopSLop.Jpeg2000.Tests/`. |
| `LibFopSLop.WebRtc/` | In-tree WebRTC media stack for voice: SDP offer/answer, ICE/STUN, DTLS 1.2 server, SRTP/SRTCP, SCTP + DCEP data channel, tied together by `WebRtcVoiceTransport` (`docs/voice-todo.md`). Signaling caps are in `LibFopSLop.Client/ClientSession.Voice.cs` / `VoiceClient.cs`. |
| `LibFopSLop.Opus/` | In-tree C# port of libopus 1.6.1: decoder (CELT, SILK, hybrid, PLC, FEC; passes all official test vectors) and encoder (SILK/hybrid/CELT, analysis, FEC, DTX; bit exact with the reference). Steady state allocates nothing (`OpusScratch`). Upstream mapping and table generation: `docs/opus-upstream.md`. Tests in `LibFopSLop.Opus.Tests/`. |
| `LibFopSLop.Rlv/`, `LibFopSLop.Rlv.Tests/` | RestrainedLove (RLV) protocol engine with no client dependency (commands, restrictions, permissions, queries, chat rules) and its 639-test suite with an in-repo mock shim (`Mocking/Mock.cs`). The engine keeps its author's code style. See `docs/rlv.md`. |
| `LibFopSLop.Cli/` | Console smoke/CLI harness for library login, chat, groups, inventory and movement. |
| `tools/` | PowerShell launchers, diagnostics CLI, render regression/benchmarks and UI Automation smoke tests. |
| `docs/` | Agent docs (section 4), generated coverage ledgers, open todo lists, and `docs/archive/` (completed work logs and superseded audits). |
| `agent-temp/` | Gitignored scratch: captures, JSON probes, logs and render baselines. `session-state/` is likewise gitignored. Never put product source here. |

## 2. Where to look for X

Paths beginning `Controls/`, `World/`, `Character/`, `ViewModels/`, `Views/`, `Services/`, `Input/` or
`Shaders/` are under `LibFopSLop.Viewer/`, except `Views/`, which is under `LibFopSLop.Avalonia/` (but for
`LinkMarks.cs` and `LinkBadges.cs`).

| Looking for | Start at | Notes |
| --- | --- | --- |
| Renderer/viewport core | `LibFopSLop.Viewer/Controls/WorldViewport.cs` | `WorldViewport : GlSurfaceControl` (`GlSurfaceControl.cs`, `GlSurfaceResources.cs`, `LentPictures.cs`, `DirectTextureWriter.cs` (textures past ANGLE), `Services/ComCalls.cs`: context, framebuffer and the picture's way to the window; `Services/RetainedSwapChain.cs`); frame loop, GL setup, uploads, draw passes, world/sky/post shader source and framebuffer capture. |
| World view joined to its view model | `LibFopSLop.Viewer/Controls/WorldView.axaml(.cs)` | `WorldView : WorldViewport` with every binding and the wiring that needs only `MainViewModel`; the desktop window and the phone screen both show it. A new viewport setting is bound here. |
| Renderer feature partials | `LibFopSLop.Viewer/Controls/WorldViewport.*.cs` | One partial per feature; see the grouping below. |
| Scene model and fixture | `LibFopSLop.Viewer/World/WorldScene.cs`, `WorldSnapshotIndex.cs`, `WorldSceneFixture.cs` | `WorldScene` holds objects, terrain and avatars; the fixture builds a deterministic offline scene from env vars. |
| Prim/sculpt/mesh builders | `World/SecondLifeSceneGeometry.cs` | `WorldMeshBuilder`, `WorldGeometryFilter`, static cells, `BuildBatchSet`, terrain/prim staging. |
| Other geometry builders | `World/WorldVolumeMeshBuilder.cs`, `WorldAvatarMeshBuilder.cs`, `WorldAvatarOverlayBuilder.cs`, `WorldAvatarSkinning.cs`, `WorldAvatarProxyBuilder.cs`, `WorldAvatarLod.cs`, `WorldFoliageMeshBuilder.cs`, `WorldHudOverlayBuilder.cs`, `WorldVertexPacker.cs` | Prim volumes, skinned avatar bodies/overlays, proxies/impostors, foliage, HUD, packed vertices. |
| Caches and materials | `World/WorldStaticCellCache.cs`, `WorldTerrainGeometryCache.cs`, `WorldMaterials.cs`, `WorldTextureCompression.cs` | Static-cell reuse, terrain geometry, material conversion, texture compression. |
| Picking and culling | `World/WorldMeshPicker.cs`, `WorldFrustum.cs`, `WorldPickPriority.cs`, `WorldSelectionGeometry.cs` | Ray/region picking, frustum tests, pick priority, selection geometry extraction. |
| Character rig and animation | `LibFopSLop.Viewer/Character/` | Skeleton, wearable compositor, `.anm` parsing, constraints, head/eye/editing motion, avatar geometry builder. |
| Shaders | `Controls/WorldViewport.cs` (inline GLSL), `Controls/WorldViewport.Smaa.cs`, `Shaders/SMAA*.glsl`, `Shaders/smaa-*.bin` | World/skinning/sky/post sources are string literals in `WorldViewport.cs`; SMAA passes/tables are embedded resources. Post passes: `WorldViewport.Smaa.cs`, `WorldViewport.Cas.cs`, `WorldViewport.DepthOfField.cs`, `WorldViewport.AutoExposure.cs`, `WorldViewport.ProbeIrradiance.cs`. |
| Viewer view models | `LibFopSLop.Viewer/ViewModels/MainViewModel.cs` | Owns session, conversations and window state; feature partials carry world/render, chat, inventory, objects, map, roster, gestures, etc. |
| Render-state partials | `ViewModels/MainViewModel.RenderWorld.cs`, `MainViewModel.World.cs`, `MainViewModel.Interactions.cs`, `MainViewModel.ObjectEdit.cs`, `MainViewModel.ObjectEdit.Parts.cs` | `RenderWorld` feeds `WorldScene`/meshes and the fixture; `World` holds region/sim stats; the others hold input/object editing state. |
| Other view models | `ViewModels/PreferencesViewModel.cs`, `ObjectsViewModel.cs`, `InventoryViewModel.cs`, `MapViewModel.cs`, `ProfileViewModel.cs`, `GroupWindowViewModel.cs`, `InventorySaveViewModel.cs`, `ItemPropertiesViewModel.cs`, `ObjectContentsViewModel.cs` | Settings UI, windows and feature-specific state. Views are in `Views/*.axaml.cs`; shell is `MainWindow.axaml.cs` at the app root. Chat rows are drawn by `Views/ChatTranscriptView.axaml.cs`. |
| Diagnostics server | `LibFopSLop.Viewer/Services/DiagnosticsServer.cs` | `RouteAsync` holds the GET route table; `HandleInputAsync` holds `/input` action dispatch (early-return blocks plus a `switch (action)`). Actions that need a desktop window are in `LibFopSLop.Avalonia/Services/DesktopDiagnosticsServer*.cs` (`HandleWindowInputAsync`, `RunWindowActionAsync`). |
| Diagnostics plumbing | `Services/DiagnosticsHub.cs`, `Services/DiagnosticsTraceListener.cs` | Env enable/port/token/log, 4096-event ring, `Record(category, message, data)`; traces surface under `trace`. |
| Crash reports | `Services/CrashReporter.cs`, `Services/CrashReportScrubber.cs`, `ViewModels/MainViewModel.CrashReport.cs`, `Controls/WorldViewport.CrashReport.cs` | Always-on report on a fatal or dispatcher exception (`%LOCALAPPDATA%/LibFopSLop/viewer/crash-reports`, Help menu, `GET /crash`); breadcrumbs, activity and client-event rings, first-chance exception ring, scrubbing of names/ids/URLs. `docs/viewer.md` "Crash reports". |
| Diagnostics action helpers | `ViewModels/MainViewModel.ContextMenuDiagnostics.cs`, `tools/sl.ps1` | `contextMenu` snapshot; `sl.ps1` is the one-line `status`/`get`/`do`/`wait`/`events`/`shot` CLI. Endpoint and action catalogue: `docs/viewer.md`; the source of truth is `DiagnosticsServer.cs`. |
| Input | `LibFopSLop.Viewer/Input/WorldKeyboardBindings.cs`, `WorldCameraInput.cs`, `WorldFlycamInput.cs`, `MouselookPointer.cs`, `GestureKeyboard.cs`, `TouchGestures.cs`, `TouchStick.cs` | World key bindings, held camera/flycam flags, mouselook recentering, gesture key mapping; fingers on a phone (acted on in `Controls/WorldViewport.Touch.cs`). |
| Phone app | `LibFopSLop.Android/PhoneApp.cs`, `PhoneScreen.cs`, `HomeScreen.cs`, `ProfilePanel.cs`, `WorldLayer.cs`, `MappedLibraries.cs`, `PhoneStyle.cs`, `PhoneIcons.cs`, `CardStack.cs`, `PhoneQuestions.cs`, `SessionService.cs`, `PhoneClock.cs` | Start-up and what Android adds to the shared code; the one screen with its pages; the tabs of text only; who somebody is; the 3D view while it is open; libraries read where they lie; the looks everything is made of; questions and menus on a sheet; staying signed in behind other apps; repeated checks. No axaml. |
| Phone voice | `LibFopSLop.Android/PhoneVoice.cs`, `VoiceRoute.cs`, `AndroidAudioDevice.cs`, `VoicePanel.cs`, `VoiceBar.cs`, `MicrophoneButton.cs`, `LibFopSLop.Viewer/Audio/Voice/NearbyVoicePresence.cs` | When to be in voice, the permission and calls; loudspeaker, earpiece, headset and telephone calls; playing and recording; the page, the bar and the button. |
| Video/preferences settings | `Services/ViewerSettings.cs`, `ViewModels/PreferencesViewModel.cs`, `Views/PreferencesWindow.axaml.cs` | Persisted settings model (quality, draw distance, render scale, HDR, AA, DoF, CAS, tags, impostors, complexity) and its UI. Settings file: `%LOCALAPPDATA%\LibFopSLop\viewer\settings.json`. |
| Client session core | `LibFopSLop.Client/ClientSession.cs`, `LibFopSLop.Client/SecondLifeClient.cs`, `LibFopSLop.Viewer/Services/SlSessionService.cs` | Session state/handlers, public client surface, and the viewer's event-marshalling wrapper. |
| Client session features | `LibFopSLop.Client/ClientSession.<Feature>.cs`, `SecondLifeClient.<Area>.cs` | One partial per feature area (movement, objects, inventory, groups, appearance, teleport, environment, etc.). |
| Teleports and region changes | `ClientSession.RegionPromotion.cs`, `ClientSession.RemoteTeleport.cs`, `ClientSession.LocalTeleport.cs`, `ClientSession.NeighborRegions.cs`, `ClientSession.DepartedRegions.cs` | Handover to a new simulator, the gate that holds while a teleport is under way, child links, and regions left behind that keep their circuit and objects until their simulator lets go. |
| Feature clients | `LibFopSLop.Client/*Client.cs` | `ChatClient`, `GroupsClient`, `FriendsClient`, `ObjectsClient`, `InventoryClient`, `AppearanceClient`, `TeleportClient`, `ParcelClient`, `RegionsClient`, `MarketplaceClient`, etc. |
| Voice media and audio | `LibFopSLop.Client/Voice/VoiceSession.cs` (one connection per region's voice server), `VoiceMix.cs` (sums the per-connection streams), `VoicePlayback.cs`, `VoiceAudioDevice.cs`, `VoiceMicrophone.cs` (talk path: DSP + Opus + RTP), `VoiceCaptureProcessor.cs` (HPF, noise/residual-echo/key-click suppression, AGC, mute ramp, level), `VoiceEchoCanceller.cs` (frequency-domain adaptive echo canceller fed by `VoiceMix.EchoReference`), `VoiceTestFeed.cs` (mic stand-in); `LibFopSLop.Viewer/Audio/Voice/WasapiVoiceDevice.cs`, `ViewModels/MainViewModel.Voice.cs`, `MainViewModel.VoiceCalls.cs` (p2p/group calls); UI: `Views/VoiceVolumeWindow.axaml`, the Preferences Voice tab, `World/WorldVoiceVisualizer.cs` + `Controls/WorldViewport.VoiceDots.cs` (voice dot), Nearby row state in `RosterItemViewModels.cs` | Spatial session (provision/join/position/participants/retry, mute-list voice sync); jitter buffer + Opus decode pulled at 48 kHz; PTT/mic mute logic and capture lifecycle; device interface (null clock device); WASAPI backend; viewer lifecycle, Speak button/meter, per-speaker volume/mute, device switching and `voice` diagnostics; call mode (`VoiceSession.JoinCall`, multiagent channel from ChatSessionRequest "call" or a ChatterBoxInvitation `voice` block) and `voiceCall` diagnostics. World sounds (`Audio/WorldAudioEngine.cs`, `AudioMixer` at 48 kHz) and sound previews (`Audio/ClipPlaybackSource.cs`) render through the same `IVoiceAudioDevice`; NAudio remains only for Vorbis decoding and Media Foundation parcel streams. |
| Scripts in VS Code | `LibFopSLop.Viewer/EditorLink/` (`EditorLinkServer` protocol, `EditorLinkService` viewer side) | The official viewer's local web socket for Linden Lab's extension; listens only while something is shared |
| Sound files | `LibFopSLop.Client/Sounds/` (`WaveSound`, `VorbisEncoder` and its parts, `OggStreamWriter`); viewer `Services/SoundFiles.cs` | `.wav` to Ogg Vorbis for uploads. Decoding is the `NAudio.Vorbis` package (`Audio/AudioClip.cs`). |
| RLV | `LibFopSLop.Client/Rlv/RlvClient*.cs`, `RlvInventoryMapBuilder.cs`, `IRlvHost.cs`; viewer `ViewModels/MainViewModel.Rlv.cs` | `client.Rlv`: command pump, engine callbacks, enforcement checks called by the feature clients (`Demand*`), teleport/IM handling. Live check `--feature rlv`. Guide: `docs/rlv.md`. |
| Chat links / SLURLs | `LibFopSLop.Client/Links/` (`SlUrlMatcher`, `SlUrl`, `SlUri`, `SlKeyBindings`); viewer `ViewModels/MainViewModel.ChatLinks.cs`, `MainWindow.ChatLinks.cs`, `Views/LinkText.cs` (links in any TextBlock), `Views/RemotePlaceWindow.cs` | Official `LLUrlRegistry`/`LLSLURL`/`LLURI` ports: link detection, labels (incl. key bindings), styles, trusted/untrusted click dispatch, `menu_url_*` menus, mention sound and highlight. Tests `SlUrlMatcherTests`, `SlUrlTests`, `ChatLinkDispatchTests`; diagnostics `chatLinks`; live fixture `gui-peer-mention-im`. Guide: `docs/viewer.md`, "Chat links". |
| Link safety, address rules, text alerts | `LibFopSLop.Client/Links/LinkSafety.cs`; viewer `Services/UrlRules.cs`, `Services/GuardedMusicStream.cs`, `Services/MusicPlayer.cs`, `Services/ChatAlertMatcher.cs`, `MainWindow.UrlGuard.cs`, `ViewModels/MainViewModel.UrlRules.cs`, `Views/LinkBadges.cs`, `Views/LinkMarks.cs` (badge text, no controls), `Services/LookupRetry.cs` (link name retries), `UrlPermissionWindow`, `UrlRulesWindow`, `Services/DiagnosticsServer.UrlRules.cs` | Official and warning badges, hover with the true address, the question before any resident-supplied address is fetched, allow/block lists, parcel music relay, alert texts. Send every new fetch of a resident-supplied address through `MainWindow.UrlGuard.cs`. Tests `LinkSafetyTests`, `UrlRulesTests`, `GuardedMusicStreamTests`, `ChatAlertMatcherTests`; diagnostics `urlRules`, `parcelMusic`, `chatAlerts` |
| Mesh upload | `LibFopSLop.Client/Models/`, `ClientSession.ModelUploads.cs`, `ModelUploadViewModel.cs`, `ModelPreviewRenderer.cs`, `ModelTexturePreparation.cs` | File readers, simplifier, hulls, asset writer, quote and upload, window; live check `model-quote` (free) |
| Quality-of-life additions | `git grep -l` for `QuickSwitch`, `ChatLogSearch`, `ArrivalTracker`, `SettingsBackup`, `PersonLabel`, `HiddenObject`, `AnimationOverrid`, `EventReminders`, `SoundJournal`, `VolumeLevel`, `SavedAccount`, `IcyTitles`, `InventorySearch`, `Arithmetic`, `LandHolding`, `SavedCameraView`, `QuietGroups`, `FloodGuard`, `RosterFilter`, `GridStatus`, `WindowPlacementKeeper`, `GridClock`, `RecentPeople`, `ParcelAccess`, `MoneyLog`, `BalanceReconciler`, `RegionWatch`, `ParticleEditor`, `ChatTranslator`, `CameraControls`, `WorldHudPlacement`, `SelectionLineUp`, `PlayingAnimation`, `Blueprint`, `ScriptPreprocessor`, `AvatarPose`, `LocalModel`, `HiddenAvatarSet`, `CameraPath`, `CopySteps`, `FilmRecorder` in `LibFopSLop.Avalonia` | Quick switcher, attention, automatic answers, chat search, arrival alerts, labels, settings file, lasting derender; behaviour in `docs/viewer.md`, "Quality-of-life additions". |
| Client events | `LibFopSLop.Client/ClientEvents.cs`, `SceneEvents.cs`, `AppearanceEvents.cs`, `TerrainEvents.cs`, `EventSubscription.cs` | Event records and typed subscription plumbing. |
| Protocol wire messages | `LibFopSLop.Protocol/Wire/SimMessages.cs`, `SimMessages.<Area>.cs` | Message structs/codecs grouped by area; `SimMessages.Fields.cs`, `SimTextureEntry.cs`, `SimParticles.cs`, `SimExtraParams.cs`. |
| Packet layer | `LibFopSLop.Protocol/Wire/Packet.cs`, `PacketCodec.cs`, `MessageEncoding.cs`; `LibFopSLop.Protocol/Udp/ReliableCircuit.cs`, `DatagramHub.cs`, `SocksRelay.cs`, `SocketTransport.cs` | Encode/decode, zerocoding table, reliable circuit and transports. |
| HTTP/capabilities | `LibFopSLop.Protocol/Http/GridHttp.cs`, `GridHttp.<Area>.cs`, `GridLoginXml*.cs`, `RegionCapabilities.cs`, `SimulatorFeatures.cs` | Grid services, login XML, capability grants, per-region features. |
| LLSD/media codecs | `LibFopSLop.Protocol/LlsdXml.cs`, `LlsdBinary.cs`, `LlsdNotation.cs`, `LlsdZip.cs`, `Media/Jpeg2000Image.cs` | LLSD forms; `Jpeg2000Image` wraps the `LibFopSLop.Jpeg2000` decoder. |
| Library tests | `LibFopSLop.Tests/SimulatorFixture.cs`, `GridFixture.cs`, `SessionTests.<Feature>.cs`, `WireTests.cs`, `TestData/` | Offline simulator/HTTP fixtures; feature tests mirror the `ClientSession` partial names. |
| Viewer tests | `LibFopSLop.Avalonia.Tests/World*Tests.cs`, `WorldViewportShaderTests.cs`, `ViewerSettingsTests.cs` | Geometry/scene/picking/viewport behavior and settings. |
| Live tests | `LibFopSLop.LiveTests/Program.cs`, `Features/<Name>Checks.cs` | Register a new check in `Program.cs` as a `--feature <name>` case. Smoke accounts: `%LOCALAPPDATA%\LibFopSLop\smoke-test.json`. |
| Render regression/benchmarks | `tools/start-world-fixture.ps1`, `render-regression.ps1`, `render-view-benchmark.ps1`, `benchmark-world-fixture.ps1`, `benchmark-live.ps1`, `capture-ab.ps1`, `perf-ab.ps1` | Fixture launcher (default port 18766); baseline compare (`agent-temp/render-baseline/`); per-view timing JSON (`agent-temp/render-benchmark.json`); live benchmark; before/after pixel diff; interleaved A/B of two diagnostics states with drift-corrected verdicts (use it for any live performance claim; `sl.ps1 gpusplit` shows where the scene pass's GPU time goes, `Controls/WorldViewport.GpuSceneSplit.cs`). |
| Live viewer and UI | `tools/start-live-viewer.ps1`, `tools/sl.ps1`, `tools/ui-window.ps1`, `tools/gui-live-smoke.ps1` | Launch a logged-in viewer (port 18767); diagnostics CLI; UI Automation helpers; end-to-end UI smoke with focused `-Only*` checks. |
| TODO/coverage docs | Section 4 | Entry points for renderer, performance and protocol work. |

`WorldViewport` partials by area:
- Avatars/interaction: `Avatars`, `Grab`, `Selection`, `RectSelect`, `FaceSelection`, `Manipulator`, `PointAt`, `Motion`, `NameTags`, `ViewerEffects`, `Beam`.
- Overlays/beacons: `PropertyLines`, `ParcelOwners`, `BanLines`, `LightRadius`, `ProbeVolumes`, `ProbeIrradiance`, `DebugBeacons`, `CategoryHighlights`, `SkyBeacons`, `TransparentHighlight`, `Navigate`, `NavigateMarker`.
- Mesh assets: `World/SecondLifeAssetMeshDecoder.cs` (layout, skin, physics), `World/PreparedMesh.cs` (the form every level is decoded from and the disk keeps), `Services/MeshBlockDiskCache.cs`.
- Disk caches: `LibFopSLop.Client/PackStore.cs` (downloads, decoded textures, meshes, sculpt maps) and `OldCacheFiles.cs` (files of before 2026-12-27); the objects of a region: `ObjectCache.cs` and `ObjectCacheFile.cs` (the format).
- Worn things' transforms per tick: `World/AvatarAttachmentFrame.cs` (one avatar's, and the table of all kept from tick to tick), published by `WorldScene.PublishAvatarAttachmentTransforms`.
- Blended static faces: `TransparentOrder` (sorting, runs), `World/WorldTransparentSort.cs`, `World/WorldBlendLayerKeys.cs` (which textures can share a draw), vertex slots in `WorldMeshBuilder.PackLayerSlots`.
- Rendering/post: `Smaa`, `Cas`, `DepthOfField`, `AutoExposure`, `Impostors`, `Water`, `SkyStars`, `GpuSceneSplit` (scene pass GPU split and the sky drawn after the opaque geometry, `DrawLateSky`).
- Lite mode (non-official low-end path, `viewer.md` "Lite mode is not the official viewer" and "Ultra-lite mode"): `LiteMode`, `StillWorld`, `RestingCamera`, `CameraSweep` (diagnostics), `WorldLayer` (with `World/WorldLayerMath.cs`), `BetweenFrames` (every second frame from the one before), `NearDepth` (the search and filter of both warps), `FrameBurst` (diagnostics), `World/WorldAlphaCutout.cs` (ultra-lite alpha test), `MaterialTable` (joined draws, with `World/WorldMaterialTable.cs`), `World/WorldFarObjectSleep.cs` (what the detail scan passes over), with `World/WorldMeshClusterSimplifier.cs`, `World/WorldMeshSimplifyCache.cs` and `World/LiteDetailController.cs` (scene detail level for weak GPUs, fed from `WorldViewport.DynamicResolution.cs`) and `World/LiteLeafThinningGovernor.cs` (tree leaves thinned while the GPU is short); lite shading is the `uLiteShading` block of the world fragment shader in `WorldViewport.cs`, compiled alone through the `LiteShadingShift` bits of `GlProgramVariants.cs`, with the lite point light limit in `WorldViewport.LightSelection.cs` (`WorldLightKey.KeepBest`); bundle in `Services/GraphicsPresetStore.LiteValues`, switch in `MainViewModel.GraphicsPresets.cs` (`WorldLiteMode`). Thread priorities and window composition mode by processor count (every mode): `Services/FrameThreadPolicy.cs`, `Services/UiThreadPriority.cs`, `Controls/RenderThreadPriorityHook.cs`, `Program.ApplyCompositionOverride`.
- Load and thread measurement: `tools/frame-hitches.ps1` (every frame of a window, hitches by stage and per 15 s), `tools/thread-cpu.ps1` (CPU per OS thread by runtime thread name or start module), `tools/ab-cycles.py` (A/B of two settings by cycle counters), `tools/tracewalk` (`alloc`, `cpu`, `threads`, `stacks`, `gaps` over a `dotnet-trace` capture), `Services/RuntimeTuning.cs` (reads back the dynamic PGO setting for `/status` `runtime.jit`; the setting and its measurements are in `LibFopSLop.Avalonia.csproj`).
- GPU measurement helpers (see `viewer.md` "Measuring performance"): `Controls/WorldViewport.GpuSceneSplit.cs` (scene pass GPU time by draw class), `Controls/WorldViewport.GpuBallast.cs` (`gpuStress ballast=n`, a GPU-only load that keeps the GPU at full clock), `Controls/WorldViewport.VertexStageProbe.cs` with `DrawStaticOpaqueExperimentRedraw` in `WorldViewport.StaticArena.cs` (`opaqueStaticExperiment mode=4..8`, geometry-stage cost of a program), `tools/perf-ab.ps1` (interleaved A/B). Vertex stage variants of the world shader: `GlProgramVariantGroup.SpecializeVertex` (`PlainCoordinatesBit`); never declare a `flat` varying (ANGLE adds a geometry shader).

## 3. Naming and workflow conventions

- **Partial-class pattern.** Feature code is split into files named `<Type>.<Feature>.cs` that all declare
  the same `sealed partial class`. The unsuffixed file holds shared fields and invariants; suffixes name
  the feature. Examples: `WorldViewport.Water.cs`, `MainViewModel.ObjectEdit.Parts.cs`,
  `ClientSession.ObjectInventory.cs`, `SecondLifeClient.Groups.cs`, `GridHttp.ViewerAsset.cs`,
  `SimMessages.Objects.cs`. Add a new feature as a new partial rather than another service unless the
  concern is genuinely cross-cutting.
- **Client events.** A `case` in `MainViewModel.Events.cs` does nothing until `SlSessionService` also has `Subscribe<T>` for that event.
- **Time.** Use `TrueTime.UtcNow` / `TrueTime.Now` (or `TrueTime.Provider`), never `DateTime.Now` and the like: somebody may set the
  clock while the viewer runs. Only file times are compared with the computer's clock.
- **Diagnostics.** The server is opt-in and loopback-only. Enable with `LIBFOPSLOP_DIAGNOSTICS=1`,
  `LIBFOPSLOP_DIAGNOSTICS_PORT=<port>`, `LIBFOPSLOP_DIAGNOSTICS_TOKEN=...` or
  `LIBFOPSLOP_DIAGNOSTICS_LOG=<path>`. GET endpoints read state; `POST /input` with
  `{"action":"<verb>"}` drives the viewer. New actions belong in `DiagnosticsServer.HandleInputAsync`,
  or in `DesktopDiagnosticsServer` when they need a window.
  Emit observable records with `DiagnosticsHub.Record(category, message, data)` so
  `/events?category=<name>` can assert a result. Prefer `tools/sl.ps1 do ...` / `wait ...` for probes.
- **Offline fixture.** `LIBFOPSLOP_WORLD_FIXTURE=1` starts the synthetic scene. Variants:
  `..._DENSITY`, `..._UNIQUE_TEXTURES`, `..._AVATARS`, `..._PARTICLES`, `..._FOLIAGE`, `..._GRAB`,
  `..._MOVING`, `..._EDIT`. `tools/start-world-fixture.ps1` sets the fixture, an isolated
  `LIBFOPSLOP_VIEWER_TEST_SETTINGS` file and `LIBFOPSLOP_DIAGNOSTICS_PORT`.
- **Test auto-login.** `LIBFOPSLOP_VIEWER_TEST_USER`, `_DIGEST`, `_START`, plus optional `_SETTINGS`,
  `_THEME`, `_DISCONNECT`, `_NEIGHBOR_REGIONS`. These work in Debug, and in Release only when diagnostics are opted in (`ViewerTestHooks`); they are set on the child process by the
  smoke scripts; never print credentials or digests.
- **Other A/B/trace switches.** `LIBFOPSLOP_GPU_TIMING`, `_PROGRESSIVE_TEXTURES`, `_OCCLUSION`,
  `_TRACE_PACKETS`, `_TRACE_GENERIC`, `_TRACE_EQ`, `_TRACE_AVATAR_NV`, `_LEGACY_DUMP`, `_SOUND_FIXTURE`;
  cache overrides `_ASSET_CACHE_DIR`, `_OBJECT_CACHE_DIR`, `_MESH_BLOCK_CACHE_DIR`, `_SCULPT_MAP_CACHE_DIR`,
  `_DECODED_TEXTURE_CACHE_DIR`. Grep `LIBFOPSLOP_` for the full set.
- **agent-temp scratch.** `agent-temp/` is gitignored. Use `agent-temp/<short-task>/` per experiment for
  captures, JSON probe output, logs and throwaway console projects (for example `dxgiprobe/`,
  `gcprobe/`). `agent-temp/render-baseline/` and `agent-temp/render-current/` are the render-regression
  baseline/current dirs; `session-state/` holds local agent preference/state files. Do not add committed
  fixtures or product code there.
- **Test naming.** Library feature tests are `SessionTests.<Feature>.cs` against `SimulatorFixture`;
  viewer tests are `World*Tests.cs`; live checks are `Features/<Name>Checks.cs` registered in
  `LibFopSLop.LiveTests/Program.cs`. Assert server-observable outcomes, not just sends.
- **Style.** Follow `.editorconfig` and `.github/instruction/csharp.instructions.md`: Allman braces,
  braces on every block, explicit `== true` / `== false`, `var` for locals, guard clauses and blank-line
  separation of logical sections.

## 4. Docs

There is no `AGENTS.md` or `CLAUDE.md`; this file is the hub.

| Doc | Purpose |
| --- | --- |
| `README.md` (root) | Library overview: connect, events, feature clients, inventory/objects, errors and safety. |
| `docs/viewer.md` | Viewer guide for agents: deliberate divergences, build/run/settings, diagnostics endpoints and `/input` actions, fixture and regression tools, performance measuring pitfalls, renderer architecture. |
| `docs/protocol-notes.md` | Condensed protocol knowledge: wire layouts, official-source pointers, live-grid behaviour and deliberate limits, by topic. |
| `docs/parity-todo.md` | Open official-viewer rendering parity items. |
| `docs/renderer-todo.md` | Open renderer and performance work; add new performance findings here. |
| `docs/viewer-todos.md` | Open, blocked or recurring viewer UI work. |
| `docs/android-todo.md` | The phone app: how to build and run it, open steps. |
| `docs/jpeg2000-port-todo.md` | Open work on `LibFopSLop.Jpeg2000`. |
| `docs/voice-todo.md` | Open work on WebRTC voice (`LibFopSLop.WebRtc`, the Opus port, audio I/O, voice UI). |
| `docs/rlv.md` | RestrainedLove (RLV): layout, what the client enforces and where, chat rules, the `#RLV` inventory map, settled protocol facts, viewer behaviour, verification. |
| `docs/rlv-todo.md` | Open RLV work: engine differences from the reference RLVa implementation, missing commands, client and viewer gates, settings. |
| `docs/jpeg2000-upstream.md` | OpenJPEG pinned commit and file mapping; sync with `tools/openjpeg-upstream-diff.ps1`. |
| `docs/opus-upstream.md` | libopus release, build choices, file mapping, table generator (`tools/opus-tables.py`) and vector tests. |
| `docs/coverage-todos.md` | Generated remaining protocol/capability/live-test TODOs; do not hand-edit. |
| `docs/udp-message-coverage.md` | Generated LLUDP coverage matrix; edit `tools/Generate-UdpMessageCoverage.ps1` or `docs/coverage-deficiencies.json`, not the table. |
| `docs/coverage-deficiencies.json` | Machine-readable rows behind the generated coverage docs. |
| `THIRD_PARTY_NOTICES.md` (root) | Attribution, licences (OpenJPEG, SMAA, LGPL viewer assets) and trademark notice. |
| `docs/archive/todo/*.md` | Completed work logs (renderer, performance, viewer, appearance, parity, JPEG 2000, UI verification, RLV) with code locations, measurements, rejected approaches and live results. **Search before retrying an idea.** |
| `docs/archive/protocol-notes.md` | Full original protocol notes with every verification record and dated live run. |
| `docs/archive/design/` | Implemented design memos (avatar impostors, progressive textures). |
| `.github/instruction/csharp.instructions.md`, `.editorconfig` | C# style and formatting rules. |

## 5. Reference sources

- The official Second Life viewer at `D:\libs\viewer\indra` is the source of truth for behaviour, UI layout,
  wording and colours. `D:\libs\Aurora-Viewer` (a Rust/Vulkan re-implementation) is a secondary renderer and
  performance reference. Other open-source viewer forks are an alternate place to look for Second Life logic.
- These trees are read-only references: not dependencies, not built by this solution, and nothing is copied
  into the build except attributed data listed in `THIRD_PARTY_NOTICES.md`.
- Use LibFopSLop for all grid communication; never add LibreMetaverse/OpenMetaverse. Modify the library when
  it blocks you.
- Never put credentials or machine-specific secrets in repository files. Smoke-test credentials live in
  `%LOCALAPPDATA%\LibFopSLop\smoke-test.json`, outside the repo.
