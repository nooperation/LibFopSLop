# FopSLop Viewer: agent guide

Condensed working knowledge for `LibFopSLop.Avalonia` and the `LibFopSLop.Viewer` it shares with the phone app (Avalonia 12 desktop viewer on LibFopSLop; OpenGL
World tab through ANGLE/D3D11 on Windows). Where code lives: `docs/agent-source-map.md`. Completed work
history with measurements: `docs/archive/todo/`. Open work: `docs/renderer-todo.md`, `docs/parity-todo.md`,
`docs/viewer-todos.md`.

## Rules that are decisions, not accidents

Keep these unless the user changes them.

- **Parity source.** Behaviour follows the official viewer (`D:\libs\viewer\indra`, read-only; secondary:
  `D:\libs\Aurora-Viewer`; other open viewer forks are an alternate area to look for Second Life logic).
  Use LibFopSLop only for grid communication; extend the library instead of working around it.
- **Dialog parity.** A new or changed dialog offers every option the official dialog offers; ours may add
  hierarchy, larger targets, keyboard flow and text alternatives. If the library blocks an option, extend
  the library rather than dropping it (About Land, Group Info, item/object properties follow this).
- **Accessibility is first-class.** Every control has a UIA name and help text; chat, IMs, notifications
  and system messages go to polite/assertive UIA live regions and optional SAPI self-voicing; the
  transcript is one selectable text surface; permission-granting buttons start off, closing a permission
  dialog denies, destructive confirmations focus **No**; image elements have accessible names; maps are
  visual companions whose actions are also reachable from lists and fields.
- **Deliberate divergences from the official viewer:**
  - A plain left click is touch/grab only. Typed click actions (Sit/Pay/Buy/Open/Zoom) are offered from the
    right-click menu instead, so a click never sits, pays or buys by accident. A disabled click action
    swallows the click.
  - Pointer pitch is inverted in mouselook, flycam and drag-orbit (by request); yaw and dolly are not.
  - The World tab's nearby-chat bar is hidden until Enter; a send or Escape folds it away.
  - Middle-drag pan is a non-official convenience. The middle button is also the official voice control
    (toggle_voice; held in mouselook as voice_follow_key), but the toggle fires on a release without drag instead
    of on press, so panning does not toggle the mic.
  - Voice talks a mono 32 kbit/s Opus stream (the official upmixes the mono mic to stereo at libwebrtc's 64 kbit/s
    default). Microphone processing is an in-tree equivalent of the WebRTC APM (high-pass, STFT noise suppression
    with WebRTC's level table, AGC2-style gain, limiter) without echo cancellation or transient suppression.
  - Voice UI is the viewer's own layout: a status-bar Speak button with a mic meter and connection text (the official
    has a toolbar Speak button), a speaker dot on Nearby rows, a small per-speaker volume window from the Nearby
    menu (floater_voice_volume's slider and Mute voice), and a Voice tab in Preferences that holds the official voice
    panel and device settings together (no separate tuning-mode mic test; the meter moves while the mic is open).
    Voice muting is the official mute-list flag, so (as in the official, `isInMuteList` with flags 0) a voice-muted
    resident is also hidden like a blocked one.
  - Appearance editor: user colour-palette slots store on right-click (the official drags the swatch onto the
    palette); slider-hint composites are 256² at most.
  - Single-folder inventory: the list/gallery/combination mode is a combo box in the navigation bar (the official
    puts it in the gear menu); gallery tiles sort by name because items carry no creation date.
  - The Experience log is kept for the session only (the official saves 7 days to disk); it has no "notify on new
    event" option yet.
  - Notecard editor: each embedded item shows in the text as a token, `⟦Landmark: Name⟧`, and is listed under the
    text with Open and Copy to inventory (the official draws an inline icon and name and opens on click). An intact
    token saves back as its embedded character; a broken one is plain text. Opening a landmark shows its place
    without copying it into Landmarks (the official copies it unless an owned landmark points there); Copy to
    inventory does that. Embedded materials ask to copy instead of opening the material editor.
  - Script editor: Search / Replace and Go to line are bars docked in the editor, not separate floaters. Keyword help
    is a line under the text with the keyword file's tooltip for the keyword at the cursor; the official live help
    opens the keyword's wiki page in a browser. A malformed SLua `--[x` colours as a line comment (the official pass
    skips it). Selected text keeps its syntax colours.
    Beyond LLScriptEdCore, scripts get code-editor conveniences (rules in `Scripting/ScriptCodeAssist.cs`, keys in
    `Views/EditorWindow.CodeAssist.cs`, listed in the Code menu):
    - Enter keeps the indentation, adds a level after `{ ( [` (Luau: `then`/`do`/`function`/`else`/`repeat`) and
      after a brace-less LSL `if`/`while`/`for` header, splits `{|}`, and adds the missing `}` / `end`. `}` and a
      Luau `end` / `else` / `until` dedent as they are typed.
    - Brackets and quotes pair, wrap a selection and are stepped over; Backspace removes an empty pair or one
      four-space indentation step. Tab and Shift+Tab indent and outdent lines.
    - Line commands: Ctrl+/ toggles comments, Ctrl+D duplicates, Alt+Up/Down moves, Ctrl+Shift+K deletes,
      Ctrl+L selects, Ctrl+Enter inserts a line. Home is smart, Ctrl+M jumps to the matching bracket.
    - Assistance: a completion list (keywords plus the script's own functions, variables and states; an LSL event
      inside a state becomes a whole handler; `(` commits a function), parameter info with the current argument in
      bold, hover help, F12 or Ctrl+click go to definition, F2 rename (every use in code as one Undo step;
      built-in names refused) and a Jump to list. Multi-line pastes are re-indented for where they land.
    - Decorations: current-line tint, bracket-pair boxes, highlights on other uses of the word, Search / Replace
      matches tinted while the bar is open (Shift+F3 finds backwards), orange squiggles for bracket problems found
      after a pause in typing, and compiler-error
      squiggles with gutter markers. Compiler messages follow their code as lines are added or removed and clear when
      their line is edited; picking one in the list jumps to where its code is now. Line numbers count from 0 for LSL
      and from 1 for Luau, like the status bar.
    - Zoom with Ctrl+wheel or Ctrl+= / Ctrl+- / Ctrl+0; the size is kept in the viewer settings for every editor.
    - Beginner help (`Scripting/ScriptErrorHelp.cs`, `ScriptSnippets.cs`, `ScriptFormatter.cs`): each compiler
      message gets a plain-language explanation in the list and on hover over its squiggle. A quick fix (bar under
      the list, Ctrl+.) offers the closest known name for "Name not defined" (case first, then small typos) and the
      missing `;` for a "Syntax error" right after an unterminated line. F1 opens the wiki page of the word at the
      caret (build_script_help_url, llpreviewscript.cpp:111-126). File ▸ New from template has starter scripts;
      snippets (`if`, `for`, `while`, `default`, `state`, ...) expand with Tab at the start of a line or from Code ▸
      Insert snippet; Ctrl+Shift+F formats the document (indentation from braces / Luau blocks).
    - Unsaved changes: a dot in the title, and Save / Don't Save / Cancel on close and a confirmation on Revert
      (LLScriptEdCore::canClose, llpreviewscript.cpp:961-1007). The text is also kept on disk two seconds after
      typing stops (`Services/ScriptDraftStore.cs`, `<account>/script-drafts/`); opening the item again after a crash
      or shutdown offers Restore / Discard. Saving or Don't Save removes the draft.
    All edits go through the text box's own input path, so Undo takes them back. Notecards keep only
    indentation-preserving Enter, smart Home and zoom.
  - Parcel property icons are text chips ("No fly", "Damage 100%"), and a click writes the explanation into nearby
    chat as a notice instead of a notification toast.
  - An object is entered in, or taken out of, the Current Outfit Folder some seconds after it arrives or leaves;
    `CurrentOutfitChangedEvent` then refreshes what the inventory shows as worn.
  - Detach all removes every object link in the Current Outfit Folder (the official removes the item ids of the
    attached objects, leaving links to objects that failed to attach); attached objects with no link are detached
    directly, as the official does. Ban line modes, Pause clouds and Show HUD attachments live in the World view
    panel (and the Avatar menu for the HUD check) rather than the World menu. Select elements sits in the World menu
    and Save back to object contents in the object context menu, because there is no Build menu. The Build > Options
    selection filters are checkboxes in the View panel's build section. Select By Surrounding tests the prim's
    bounding-box corners rather than each vertex, so rounded prims need a slightly larger rectangle.
  - Look-at: a cursor counts as still after 0.1 s without a move (the official reads the frame's mouse velocity),
    auto-listen skips a chatter that is not in view (the official would look toward the region origin), and the
    priority-0 Conversation row is not sent.
  - Sit on an object in a neighbouring region walks into that region first (a simulator refuses a sit from a child
    agent), then sends the sit; the official viewer leaves the walk to the user.
  - Terrain LOD seams are closed by placing the finer patch's in-between edge vertices on the coarser neighbour's
    edge (`StitchTerrainEdges`) instead of the official separate stitch strip; the result is the same watertight
    edge (`LIBFOPSLOP_TERRAIN_STITCH=0` turns it off).
  - The region-restart camera shake uses a fixed 1/60 s pan step, so its amplitude does not grow at low frame
    rates (the official pan keys move 5 m/s divided by the current FPS).
  - Default sky clouds use the authored `cloud_id`/procedural smoothstep; the official `cloudsF.glsl`
    density model is `cloudModel` mode 1 (A/B only). The authored sky palette is the default; the full
    per-pixel atmosphere is the `atmosphereGradient` A/B.
  - Off by default (as upstream or by choice): HDR tone mapping, CAS, depth of field, SSR. FXAA is the
    default AA; SMAA is selectable; MSAA is not upstream.
  - A local sky or water applied from inventory leaves the other half live (the shared or local day keeps
    animating it); the official freezes the current water or sky into the local layer
    (`LLEnvironment::setEnvironment`, llenvironment.cpp:1142-1240). The status line names the last item applied.
  - Performance structure, not visible behaviour: rigged-mesh LODs switch with a 10% distance band
    (upstream swaps resident LODs with none; ours refetches and re-uploads; one value per avatar, and the own
    avatar keeps the highest LOD while the camera is within 24 m, then follows the same curve), and a worn unrigged prim that
    scripts change four times within 10 s (colour, glow, cut, particles, light) draws from the dynamic prim mesh
    for the rest of its life (`VolatileAttachment`) instead of the owner's baked overlay.
- **Known limits:** echo cancellation was never heard with a real microphone (`voice-todo.md` V13c); lip sync moves only the classic head
  (as in the official, mesh heads animate through their own scripts);
  the MFA and terms questions at sign-in are not proven live (LG1). Profile pictures are resized to ≤256 px
  power-of-two and encoded losslessly in-tree. File > Upload multiple files / folder also encodes PNG, JPEG, BMP
  and TGA images, losslessly, at the official bulk sizes; no chat history from before connect;
  group administration covers everyday membership, notices and chat; passive URLs/objects never open
  without confirmation.

- **Never-drawn faces on other avatars are not built.** Faces with alpha 0 and no glow, or the transparent
  default texture without glow, are in no official render pool; remote avatar overlays leave them out, so they are
  also not pickable on other avatars. Your own avatar keeps them (editing, Highlight Transparent).
- **Mesh triangle order follows the vertex cache, not the asset.** Faces are reordered when decoded, as the
  official `LLVolumeFace::cacheOptimize` does; the order is not guaranteed to equal the official one, which only
  matters for self-overlapping blend faces.
- **Avatar complexity limit defaults to unlimited.** The official feature table sets `RenderAvatarMaxComplexity`
  between 35,000 and 350,000 by GPU class; here `WorldAvatarMaxComplexity` is 0 until the user sets it (open
  item AR13 in `renderer-todo.md`).
- **Frame thread priorities depend on the processor count** (`Services/FrameThreadPolicy.cs`; every mode, not an
  official behaviour). With three or more processors the UI thread, which renders the world, runs above normal
  and everything else at normal. With one or two it is the other way round: the UI thread, Avalonia's composition
  thread (reached through the one-pixel `Controls/RenderThreadPriorityHook` in the main window, whose custom draw
  operation runs there) and the avatar animation tick run below normal, and decode, mesh-build and helper threads
  at the lowest priority. The UI thread and the composition thread hand each frame to each other through ANGLE
  and Direct3D and busy-wait for it; on two processors the pair occupied both, and the driver thread that would
  end either wait only ran when a quantum expired: 9-14 FPS with both threads at 90% of a processor, on the
  fixture and live, at any frame cap or UI priority. Below normal, the driver's threads preempt them: 57-60 FPS at
  15-20% each. Process priority class makes no difference. `LIBFOPSLOP_FRAME_PRIORITY=low|default` and the
  `framePriority` action override the choice; `DOTNET_PROCESSOR_COUNT=2` plus a two-processor affinity reproduces
  the case on a larger machine. Budgeted background jobs (`WorldWorkBudget`: texture and mesh decode, the
  vertex-cache reorder, static cell builds) are also *paced* there, because one lowest-priority thread computing
  without a break still costs frames (settled London City 57-60 FPS, 53 with one such thread, 35 with two) and
  yielding does not help. The jobs call `WorldWorkBudget.Checkpoint()` between pieces of work (per object,
  per mesh face, per 1,024 reordered triangles, per JPEG2000 code block) and stop there until the frame has
  slack: the UI thread's idle job opens a window that ends 2 ms before the next frame is due (`NoteFrameStart`,
  `NoteFrameIdle`; a job that waited 33 ms runs a burst anyway). Two such threads then leave 58 FPS at 57% of
  their unpaced throughput. `LIBFOPSLOP_WORK_PACING=off|sleep|frame[,burstMs[,restMs]]` or `workBudget pacing=`
  selects the mode (`sleep`: burst, then `Thread.Sleep`, which is 15.6 ms on Windows and gives half the
  throughput of `frame`); `renderer.workBudget.pacing` reports `mode`, `active`, `framePeriodMs`, `windows`,
  `windowMsAverage`, `rests`, `restedMs` and `timeouts`. `renderer.workBudget.origins` lists the budget's
  requests by the code line that made them (`origin` as file:line, `waiting`, `granted`, `canceled`,
  `waitMsAverage`, `waitMsLongest`, `heldMs`: how long its jobs had a slot): it says what a backlog consists of without a profiler. Work a load does
  before it queues for the budget runs at that background priority too, unpaced
  (`WorldWorkBudget.EnterBackground(paced: false)` around the synchronous start of a texture or geometry load,
  which for a cached asset is every file open and read, and around sound decodes): pool threads at normal
  priority run above the UI thread on these machines, and `tools/thread-states.ps1` shows them as
  `.NET TP Worker p8` against `p6` for background work. Raising the render callback's priority above the
  workers was tried twice and gained nothing. The same machines start, on Windows, with the low-latency DXGI swap chain as the
  window composition mode (`FrameThreadPolicy.SelectComposition`, applied in `Program.ApplyCompositionOverride`
  with the framework's own modes behind it as fallback, since the swap chain needs Direct3D feature level 11_3):
  live lite Bonifacio on two processors ran 52-58 FPS with 13-32 hitches per timing sample through the default
  compositor path and 58-60 FPS with 0-4 through the swap chain, in both run orders; with eight processors the
  two measure the same while the frame fits one refresh, and the framework's default stays. A session that starts
  with lite mode saved on takes the swap chain too (`FrameThreadPolicy.SavedLiteMode`; the mode is fixed when the
  window is created, so switching lite mode on applies it at the next start): through the default compositor
  path a frame waits for the GPU before the next one starts, so a GPU-bound frame over one refresh takes two and
  the GPU idles (fixture under `gpuStress ballast=14`: GPU busy 65-69% of the time, 31.5-50.1 FPS; live lite
  Bonifacio 83-88%), while the swap chain lets frames queue (97% and 42.8-58.8 FPS; live 96%). `dcomp` measures
  like the default, `redirection` like the swap chain but with worse pacing. `LIBFOPSLOP_COMPOSITION=default`
  opts out; `framePriority` reports the requested mode as `composition`.
- **The picture's way to the window** (every mode, Windows): the framework copied the finished world picture twice, into a new texture each frame and
  through a layer as large as the window. `WorldViewport` now derives from our own `Controls/GlSurfaceControl.cs`, which follows the life cycle of the framework's
  `OpenGlControlBase`, and `Controls/LentPictures.cs` lets the window's thread draw from our shared texture itself; a texture goes back when a newer picture
  has come, the Direct3D keyed mutex (always key 0) guards each use. In the low-latency composition mode `Services/RetainedSwapChain.cs`
  gives the window a swap chain whose buffers keep their pictures, so that only what changed is drawn, straight into them. Either falls back to the framework's own way when it
  fails or on other systems (`CopiedPictures`). Both build on framework contracts that may change with any version (`AvaloniaAccessUnstablePrivateApis`): check these
  files when the Avalonia version changes. `LIBFOPSLOP_PRESENT=copy` starts with the framework's way; the `windowPresent` action switches while running.
- **Joined draws** (lite and ultra-lite; `WorldViewport.MaterialTable.cs`, `World/WorldMaterialTable.cs`): the opaque static surfaces that share a texture
  array page and a way of shading go out in one draw, whatever object they are from. Every vertex of a static cell carries its cell and the number of its
  material (`WorldVertexPacker.MaterialCodeByteOffset`); the vertex stage reads texture layer, placement and tint from a table texture on the skin palettes' unit
  (`uMergeLayerMode` 3, a shader variant of its own: `GlProgramVariantGroup.MaterialTableMode`). The index list is gathered anew for each draw list from the cells'
  own. Still by themselves: surfaces without an array page, with a texture animation, an emissive map or another coordinate set, cells left from before a region crossing, and all in the diagnostic views.
  `liteMode joined=false` or `LIBFOPSLOP_JOINED_DRAWS=0` for a comparison; `renderer.meshBuilds.staticArena.joined`.
- **Ultra-lite mode** (`ViewerSettings.WorldUltraLite`; View menu, Preferences > World, the sign-in form) is lite mode and more, for old
  computers. Turning it on turns lite mode on; turning it off goes back to lite mode; turning lite mode off ends both. It adds:
  - *The world layer* (`WorldViewport.WorldLayer.cs`, arithmetic in `World/WorldLayerMath.cs`) instead of the still world: the opaque static
    world is drawn into a picture with depth, a quarter per frame, 7% larger than the window on each side, from where the camera is expected
    to be when the picture is shown. Every frame warps the last finished picture to its own camera by the depth, so the camera moves at
    the full frame rate. Avatars, moving and see-through things, sky and water are drawn live on top. A camera jump (3 m, or about 21 degrees)
    draws the world whole at once. What an edge uncovers is filled with its neighbourhood until the next picture, a few frames later.
    A slowly moving camera keeps a picture until it is 6 cm or 0.04 radians from the picture's own camera, and the next one is spread over
    up to 12 frames (`WorldLayerMath.PlanPicture`); a camera that comes to rest gets a picture of its own (`liteMode layerKeep=false` for a comparison).
  - *Frames in between* (`WorldViewport.BetweenFrames.cs`): while the camera moves only every second frame draws the world. The one between shows the last whole frame
    as the camera sees it now, by its depth (the world layer's search); the own avatar moves by its own movement inside a cylinder around it, and what
    a turn uncovers at an edge comes from the world layer. The world layer's slices are drawn in these frames, so that both kinds cost about the same
    (`AdvanceWorldLayerBetween`; a whole frame draws one only after a camera cut or when the static cells changed). Name tags, the HUD and uploads go on in every frame; other avatars, particles, flexible objects and animations
    change at half the rate. Whole frames only: at rest, more than 0.35 m or 0.06 rad from the last whole frame, seated on something that moves, with
    anti-aliasing, HDR, depth of field, wireframe or RLV spheres, for snapshots, films and captures, and while the scene settles.
  - *The search of both warps* (`WorldViewport.NearDepth.cs`): where in the picture is the surface seen here now. It starts from the horizon and from the nearest depth around
    (a small map made of each picture), and from two distances between once the camera has gone 5 cm; of the places that fit, the nearest wins. A Catmull-Rom filter, and mostly the nearest
    pixel at edges, keeps the detail: a plain mean made every second frame softer, which flickers in leaves. The map also tells how wide the gaps beside
    close things get (`WorldLayerMath.MetresFor`): the camera goes 4 to 60 cm on one picture, and beyond that the world is drawn whole.
  - *Finer mesh where it is small* (`SecondLifeAssetMeshDecoder.FinerLodWhereSmall`): where the official rule picks a mesh's medium or low level and a finer one is at most 8 KB (2 KB for the low level)
    in the asset, that one is loaded. Creators' coarser levels of railings and lattices are often torn. Not for skinned mesh or the lowest level. `LIBFOPSLOP_FINER_MESH_BYTES` (0 off),
    `loadTimeline.geometryFinerLoads`. The object's level stays the official one.
  - At rest a view that is cheap to draw gets its resolution and detail back; the first lowering after a rest shorter than 5 s goes straight to the levels before it (`WorldViewport.RestingCamera.cs`).
  - *Cut-out textures* (`World/WorldAlphaCutout.cs`): a texture that is nearly all solid or clear (at most 25% of the texels between 0.2 and 0.8, at least 15% above)
    is alpha-tested where the official rule (`WorldPixelAlpha.IsAlphaMask`) blends it: leaves, fences, lettering, window frames. Such faces join the opaque world and so the world layer.
    Panes, gradients and faces with an alpha of their own stay blended. Measured on the pixels, or on the alpha halves of BC3 and EAC blocks when the cache has no pixels.
    `liteMode alphaCutout=true|false`, `LIBFOPSLOP_ALPHA_CUTOUT=0` at start, `renderer.liteMode.cutsOutAlpha`; `transparentOrder.staticKeys` rows have `nearlyMask`.
  - Avatar budgets of 60,000 triangles and 60 draws, a clustering cell of 2.5 pixels, a small-object cull of 4 pixels, and a draw distance
    of 48 m (`GraphicsPresetStore.UltraLiteValues`).
  - *The skyline* (`World/WorldSkyline.cs`): opaque objects with a radius of 5 m or more are drawn up to 256 m, everything else ends at the draw
    distance. They are in the ordinary static cells, in the detail their distance gives them; the far plane moves out with them. Their textures
    come after all others and at 128 px. The build measures it from the middle of the camera's 48 m cube, so its far edge moves seldom. Goes when the detail level falls below 0.7 and returns at 0.95; not in reflections and probes. `liteMode skyline=<metres>` (0 = off),
    `LIBFOPSLOP_SKYLINE=<metres>` at start, `renderer.liteMode.skylineDistance`; `/cells?far=1` counts the known objects by distance, kind and size.
  - *Particles*: 1,024 at most (`UltraLiteParticleLimit`, `liteMode particles=`). The official throttle leaves out the same part of every source; here every
    source may keep the same number (`WorldParticleSimulator.SharesFairly`, `renderer.frameLoop.particleShare`), so small effects stay whole.
  - *The detail level while the camera stands*: a slow frame counts only as the tenth in a row (`SlowRestingFramesJudged`), a single one is a hitch.
  - *Half the frames while the camera stands* (`WorldViewport.RestingCamera.cs`): 30 a second after a second without a camera movement
    (`RestingFrameRate`), as avatars are posed 30 times a second anyway. A camera movement, a mouse button, the wheel or a key in
    the view bring the full rate back with the next frame. Not while a film is recorded. The dynamic resolution does not judge resting frames.
- **Lite mode is not the official viewer.** View > Lite mode, also in Preferences, World (`ViewerSettings.WorldLiteMode`, off by default) is a
  mode for weak computers and small screens that trades detail for frame rate with ordinary game techniques and
  does not follow the official renderer. Nothing below runs while it is off. Turning it on stores the current
  graphics settings in `WorldLiteRestore`, applies `GraphicsPresetStore.LiteValues` (Low tier, 64 m draw distance,
  render scale 0.75 with the frame-time-driven dynamic resolution on (which governs the scale), tonemap/AA/DoF/SSR
  off, impostors on, attachment lights off) and switches the viewport's lite path on (`WorldViewport.LiteMode`,
  `WorldViewport.LiteMode.cs`); turning it off puts the stored settings back, replacing any graphics change made
  while it was on. The lite path:
  - *The still world* (`WorldViewport.StillWorld.cs`): while the camera stands, the opaque static world (colour and depth) is copied
    once and put back in later frames; only what moves is drawn on top. The copy is renewed when the cells change, after 0.1 s for
    lights and textures, 0.5 s for daylight, and every second. Pixel for pixel the same picture. `liteMode stillWorld=true|false`,
    `renderer.liteMode.stillWorld`.
  - *Slower background passes*: the pass over all objects for mesh detail and texture demand waits 3 s while the camera stands and the
    number of objects hardly changes (`CanDelayLodScan`), and the animation tick looks for changed attachments every third time
    (`WorldScene.TryRefreshForestAvatars`).
  - *Clustered attachments* (`WorldMeshClusterSimplifier`, called from `WorldAvatarOverlayBuilder.SimplifyAttachment`
    at fragment build): vertex clustering of each worn attachment to a cell of 1.5 rendered pixels at the avatar's
    distance, in tiers of 4 mm x 1.5^(tier-1) up to 12 cm (nearest tier, held within 0.2 tier so a standing avatar
    does not rebuild). Clustering is per connected component and never merges across materials, normal octants
    or an eighth of a texture repeat (so layered clothing and texture seams survive); a component that would lose
    over 30% of its area retries with finer cells and a component inside one cell becomes a box or tetrahedron.
    Rigged meshes measure the cell in bind-space units (slot fallback determinant). Flexible and animated
    attachments are not clustered. Results are cached by exact input (`WorldMeshSimplifyCache`, two generations
    of 250,000 output vertices), because a fragment is rebuilt whole when any part changes.
  - *Contribution cull*: an attachment whose largest extent is under one cell is left out of the fragment.
  - *Avatar budgets*: in-view remote avatars, largest on screen first, stay full detail while they fit 200,000
    triangles and 160 draw batches a frame (the first always fits; a card needs 1.25x room to come back). The rest,
    and avatars out of view, are impostor cards (`LiteFullAvatars`).
  - *Depth cards*: a lite card has its own 16-bit depth texture, baked with near/far planes fitted to the avatar,
    and is drawn by a separate program that writes `gl_FragDepth` from it, so a card is occluded by and occludes
    the scene per pixel instead of as a flat quad. The bake keeps transmittance in alpha (clear alpha 1, blended
    surfaces multiply it down) and the card is drawn premultiplied, so blended hair and clothing keep their
    opacity. Cards re-bake every `clamp(0.03 / angular size, 0.2, 1.5)` s, most overdue first, one a frame.
  - *Small-object cull*: the scene pass drops batches under 3 px of projected radius (official 1.6 px).
  - *Card pose throttle*: an avatar drawn as a card is posed on one animation tick in eight
    (`LiteCardAnimationStride`; the viewport publishes the card set through `WorldScene.CardAvatars`), since its
    card re-bakes at most five times a second.
  - *No cosmetic body morphs* (`MainViewModel.LiteAvatarMorphs` false): avatar physics (the spring-driven chest,
    belly and seat morphs), eye blinks, lip-sync morphs and hand-pose fades are not simulated or applied, for
    peers and for the own avatar. Each of them re-tessellates the body and rebuilds the avatar's whole overlay
    fragment, attachments included. Bodies keep relaxed hands and open eyes.
  - *Stretched rebuild cadences* (`WorldViewport.LiteCadenceScale`, 2.5): the animated self and remote overlay
    cadences, the remote overlay's minimum rebuild interval (0.75 s floor) and the flexible mesh rebuild interval
    are multiplied, so flexible prims and colour-animated attachments move in coarser steps. Animesh is posed at
    half its usual 15 Hz (`LiteAnimeshCadence`). The dynamic mesh (flexible prims, moving prims, proxy bodies of
    far avatars) is rebuilt at most twice a second however often the scene changes
    (`SelectDynamicRebuildFloor`: 0.2 s times the scale, against 0.1 s outside lite), so proxy bodies move in
    half-second steps. A static change that belongs to a stream of changes (first seen before the usual wait
    after the previous build had passed, `IsStaticChurn`) waits 2.5 times that wait; a change after a quiet
    spell, such as a door opened in a still room, builds at once as in every mode. Camera-triggered rebuilds
    are not stretched.
  - *A narrow build ring* (`WorldViewport.StaticBuildMargin`, `DefaultLiteStaticBuildMargin` 16 m against 48 m):
    static geometry is built 16 m beyond the draw distance and the build re-centres after 12 m of camera
    travel (`SelectStaticRebuildTravel`). Everything built loads its textures, and at the 64 m lite draw
    distance the 48 m ring made the built area three times the drawn one. `LIBFOPSLOP_LITE_BUILD_MARGIN=<metres>`
    overrides it for an A/B; `renderer.liteMode.staticBuildMargin` reports the ring in use.
  - *Remote avatars are built 8 m beyond the draw distance* (`SelectAvatarDrawDistance`, `LiteAvatarMargin`)
    instead of 32 m: cards are not culled by distance, so the nearest avatars out to 96 m were built, posed and
    baked while the world stops at 64 m, and the rest out to 96 m got dolls that the distance cull dropped.
  - *A coarse proxy doll* (`WorldAvatarMeshBuilder.Add(coarse:)`): 10 ellipsoids with 297 vertices and 384
    triangles against 14 with 882 and 1,344 (no neck, no hands, fewer segments), same height and centre.
  - *Flexible prims refresh 20 times a second* (`LiteFlexiblePatchSeconds`, `IsFlexiblePatchDue`) instead of on
    every frame: each refresh re-sends the whole dynamic vertex buffer.
  - *Worn flexible, script-animated and glTF-animated attachments are built only for avatars drawn with their
    own geometry* (`LiteWornDynamicAvatars`: the self avatar and the built avatars that are not cards;
    `renderer.liteMode.wornDynamicAvatars`). Cards are baked from the avatar arena and dolls carry nothing, so
    the dynamic attachments of those avatars were built, refreshed and uploaded without being drawn.
  - *A world texture is uploaded when a drawn batch uses it* (`LiteVisibleUploads`, `PrepareHeldTextureUploads`):
    textures that only static or dynamic world geometry uses and that no batch submitted in the last one to
    two seconds asks for wait in a held queue; they are promoted ahead of the upload queue once a drawn batch
    uses them, and otherwise trickle in one per frame while nothing else waits and the last frame took at most
    20 ms. Turning the camera can therefore show a surface without its texture for a moment. Avatar, HUD,
    environment and data textures load as in every mode. `LIBFOPSLOP_LITE_VISIBLE_UPLOADS=0` or `liteMode
    visibleUploads=false` turns it off; `renderer.liteMode.visibleUploads` (`waiting`, `held`, `promoted`,
    `trickled`, `parked`) and `renderer.textureCache.heldUploads` report it. While `MemoryBudget` reports pressure a held
    texture lets go of its pixels after 30 s (10 s when critical, `HeldPayloadSeconds`) and is read back from the disk
    cache when a batch draws with it.
  - *Geometry loads when its object is in range* (`MainViewModel.LiteDeferGeometry`, `ShouldDeferLiteGeometry`,
    `IsBeyondLiteGeometryRange`): outside lite the mesh or sculpt asset of every object of the region and its
    neighbours is fetched and decoded when the object arrives, and a mesh again at every LOD step the moving
    camera causes, drawn or not. In lite a world object (no avatar, attachment or HUD in its parent chain) whose
    nearest point is further than the draw distance plus 32 m (`LiteGeometryMargin`, twice the static build
    margin) is only noted; the LOD and demand scan loads it when it comes into range and asks for no LOD change
    outside it. Geometry stays once loaded. `scene.meshObjectsWithoutGeometry` is therefore large in lite (7,500
    after a city login). `LIBFOPSLOP_LITE_DEFER_GEOMETRY=0` or `liteMode deferGeometry=false` turns it off and
    queues what was held, as leaving lite does; `loadTimeline.geometryLiteDeferred`, `geometryLiteActivated`,
    `geometryLiteWaiting` and `geometryLiteScanSkips` report it.
  - *Far objects sleep in the detail scan* (`WorldFarObjectSleep`): what the region placed out of that range is not looked
    at again until the camera has travelled as far as the object is out of range, the object or its parent changed, or
    16 to 31 passes went by; its textures ask for nothing meanwhile. `liteMode farSleep=false` turns it off,
    `loadTimeline.geometryLiteSleeping` counts them.
  - *Average colours* (`WorldViewport.TextureColors.cs`, `TextureColors`): a surface whose texture is on the way has the texture's average
    colour, where the official viewer shows grey. The colour is learned from the first 1 KB of the file and kept on disk (`texture-colors` beside
    the decoded textures). `liteMode colors=false` or `LIBFOPSLOP_TEXTURE_COLORS=0` shows grey; `renderer.liteMode.textureColors`. Code that needs a
    surface's base texture or its array page asks `TryGetBaseTexture`, not `_gpuTextures`, or draws and sort keys disagree.
  - *Coarse first* (`WorldTextureAssetService.CoarseFirst`): textures wanted at 512 px or more, and skins, come at 128 px first while a region is
    entered or 32 loads wait. Fetched files wait for their decode in the order of their importance (`PriorityLine`).
  - *See-through surfaces close behind each other may swap* (`LiteBlendTolerance`, a tenth of their distance), so that
    more of them share a draw: half the draws of an ultra-lite frame were single see-through faces.
  - *A texture uploads at 256 px unless its surface is near* (`LiteDemandUploads`, `SelectLiteUploadCap`):
    the decoded-texture cache answers a load of any size with the tier-cap decode (512 px at Low) when it has
    one, so on a warm cache nearly every texture arrived and was uploaded at 512 px whatever its demand bucket
    (and `textureScale` changed nothing there): of 2,654 textures in a settled city view 12 were in the two
    nearest buckets, and 512 px layers held over half of the texture memory. In lite a texture whose demand
    bucket is 2 or more is uploaded from the mip level that makes it 256 px (not HUD, environment or data
    textures), and so is one the scan has not sized yet if only world geometry uses it (an avatar bake has no
    bucket and keeps its size). A resident texture is never shrunk for this (no rewrite when the camera turns
    away); one whose surface comes near is uploaded again from the cache within a second (the once-a-second
    refill sweep, `NeedsTextureUpload`). No decode is involved either way.
    What is uploaded at 256 px is also read at that size (`WorldTextureAssetService.FittingReads`, `LIBFOPSLOP_FITTING_READS=0`): the decoded cache
    keeps an entry of its own for a size it once cut out of a larger one, and an entry read only for uploads loses its uncompressed pixels.
    `LIBFOPSLOP_LITE_DEMAND_UPLOADS=0` or `liteMode demandUploads=false` turns it off;
    `renderer.liteMode.demandUploads` reports `reduced` (uploads held to 256 px) and `raised` (uploads that
    replaced a smaller resident copy). `/textures?limit=6000` (`gpuWidth` against `demandBucket`) shows what a
    texture-size change really did.
  - *Array pages end their mip chains at 8 px* (`LiteMipTailSide`, `LimitMipTail`): a 128 px page has 5 levels
    instead of 8, a 512 px page 7 instead of 10, so a layer write is three driver calls shorter and a seasoning
    pass (next item) likewise; the levels under 8 px do not show at lite's draw distance. No drop in the
    write average was measured for it. `LIBFOPSLOP_LITE_MIP_TAIL=<px>` or `liteMode mipTail=<px>` (0: whole
    chains, for pages created afterwards); `textureCache.textureArrays.liteMipTailSide`.
  - *Textures are written past ANGLE* (`DirectTextureWriter`; every mode, Windows with ANGLE over Direct3D 11 only, other systems
    keep OpenGL's way): ANGLE makes a staging texture for every mip level written; `UpdateSubresource` on the texture behind
    an array page costs 0.03-0.1 ms instead of 1.2-2.4. Which texture that is, a one-pixel draw tells (it binds the page, and the
    device context says what was bound). It leans on ANGLE's and Avalonia's insides, so it writes and reads back a test
    picture at start and stays off if anything is not as expected; a page it cannot find is written the old way. Nothing is
    seasoned while it works. `LIBFOPSLOP_DIRECT_TEXTURES=0` or `liteMode directTextures=false`;
    `textureCache.textureArrays.direct` (`state`, `on`, `writes`, `pages`, `lastFailure`).
  - *Maps that lite's shading does not read are not loaded* (`WorldScene.AreSurfaceMapsUnread`, `LiteSurfaceMaps`): normal,
    specular, roughness and occlusion maps of the world; terrain, water and the HUD keep theirs. Turning lite off asks for them.
    `LIBFOPSLOP_LITE_MAPS=1` or `liteMode surfaceMaps=true` keeps them.
  - *Array layers can be seasoned in idle frames* (off since 2026-12-27: it cost more than it saved, archive "Ultra-lite: the
    processor"; `LayerSeasoning`, `SeasonTextureArrayLayers`; only on ANGLE
    over Direct3D 11): ANGLE keeps the CPU-side copy of a layer's image only once it has had to fetch it back
    from the GPU twice, so the first write of a layer costs about 1.4 ms, the second and third 4-7 ms (each
    blocks until the GPU returns the level) and every later one 0.3-0.6 ms (`textureWriteBench`; a 4x4 block
    counts as a write, a zero-area one does not). Uploads therefore take layers in the order written three
    times or more, never written, freed (`ChooseTextureArrayPage`), and with it on, while no upload waits, a frame's slack
    (60% of what is left to 15 ms, at most 3 ms; none after a frame over 20 ms or while the world settles)
    goes to one-block writes: a block of zeros into every level of a free layer, then, when the free ones are
    done, each in-use layer's own first blocks (16 bytes a level kept at upload), which leaves the texture as
    it is and makes the layer cheap for whatever replaces it. Each shape keeps as many seasoned free layers
    ready as it has had uploads (32 to 384); seasoning stops at a quarter of the texture budget (the copies
    stay in system memory: 84 MB for 1,943 layers) and skips layers over 200 kB. `LIBFOPSLOP_LAYER_SEASONING=0|1`
    or `liteMode layerSeasoning=true|false|lite`; `textureCache.textureArrays.seasoning`,
    `writesByEarlierWrites` and the allocator's `seasonedLayers`, `seasonedBytes`, `readySeasonedLayers`.
  - *Textures load when a mesh uses them* (`MainViewModel.LiteDeferTextures`, `WorldScene.DeferTextureUntilReferenced`):
    outside lite every object update queues all six texture slots of every face, drawn or not. In lite a face
    texture's first load waits until the renderer's active set lists it, that is until a mesh that uses it has
    been built and uploaded; `SetActiveTextureIds` then queues it through the reload requests. Loaded at once as
    before: the own avatar's attachments, anything within 24 m of the eye at the update, particle and light
    textures, terrain and bakes. Leaving lite mode queues everything still waiting. A surface therefore shows
    its plain colour for a moment the first time its cell is built, where it used to be pre-loaded at low
    resolution while still out of range. A legacy material's normal and specular maps wait the same way
    (`QueueLegacyMaterialMap`): materials resolve for every object in the region within seconds, and
    queueing both maps of each at once kept the decoders busy (about 130 decodes every 30 s) long after the drawn
    scene had settled. Ids that are not fetched by id (standard bump codes, alpha ramps, the default avatar
    image) are never deferred.
  - *First decode at the demand size* (`MainViewModel.LiteDemandDecode`, `LiteFirstDecodePriority`): a deferred
    texture starts its load at the demand bucket the scan has for it (`WorldTextureAssetService.GetAsync`
    `demandPriority`), not at priority 0. With deferral the queue is short, so nearly every load found a free
    slot at once and decoded at the tier cap (512 px at Low) whatever size its surface had on screen. Off-screen
    textures of built meshes start at 256 px rather than 128, so a camera turn shows something usable before the
    upgrade. A texture the scan has not sized yet waits for it, up to 5 s (`textureLiteDemandHeld`), and only then
    starts at the cap (`textureLiteDemandUnknown`). Fewer resident pixels (17-36%), about twice the upgrade
    decodes; no decode time saving was shown.
  - *Half the texels per pixel* (`MainViewModel.LiteTextureDemandScale`, default 0.5): the projected size a
    demand bucket is chosen from is halved, so a surface gets 1.1-4.3 texels per rendered pixel across its
    diameter instead of 2.2-8.7, and the object-level estimate a texture has before its first draw is put in
    rendered pixels like the drawn size (`WorldViewport.TextureDemandFocalScale`). Same scene, 1 against 0.5:
    on-screen textures asking for 512 px 147 > 116, demanded pixels -13%; cold-cache captures look the same.
  - *Scene detail for a weak GPU* (`World/LiteDetailController.cs`, `WorldViewport.LiteDetailOverride`): a level
    from 1 (everything lite normally draws) to 0. The dynamic resolution only reaches the pixel half of a
    frame's GPU cost; once the render scale is at its floor and the smoothed GPU time is still over budget, or
    the render callback itself is over 90% of the frame, the level steps down by 0.125 every 0.5 s, and it
    comes back one step every 2 s after GPU time has stayed under 70% of the budget and the callback under 55%
    of the frame. It runs only while the dynamic resolution setting is on (it reads that controller's
    measurements). A level scales three things, none of which rebuilds a mesh: the avatar triangle and draw
    budgets (x0.25 at 0, so more avatars are cards), the main view's draw distance (x0.5 at 0) and the main
    view's small-object cull (16 px of projected radius at 0). Impostor bakes and the other secondary passes
    keep their own culls. Weak-GPU simulation (`gpuStress repeat=5`), automatic against pinned at 1, back to
    back: 49-58 FPS against 37-53.
  - *Leaf thinning when the GPU is short* (`World/LiteLeafThinningGovernor.cs`,
    `WorldFoliageMeshBuilder.SelectLeafThinning`): tree leaves are alpha-masked card sets stacked many layers
    deep, a quarter to a third of the scene pass's GPU time in a Linden-built park (`sl.ps1 gpusplit`:
    `StaticMasked` + `MaskedDepth`). Lite keeps every leaf while the GPU keeps up. Once the render scale has been
    below its maximum, or the detail level below 1, for 3 s, every dense tree keeps one leaf set in two, three
    or four by its size on screen (the sets that stay keep their official size and place), which re-tessellates
    the trees once. Trees with fewer than 48 leaf sets (`LeafThinningMinimumSets`: potted plants, saplings)
    keep all of them at this stage, because their sets do not overlap enough to hide the gaps; they are thinned
    too once the detail level is below 0.7, and get their leaves back at 0.875. Everything comes back after
    20 s without pressure and with the smoothed GPU time under 75% of the budget (40 s on the absence of
    pressure alone when the GPU has no timer queries), so the level does not flip-flop. Like the detail level
    it needs the dynamic resolution setting. Bonifacio under `gpuStress repeat=5`, against full leaves, three
    interleaved rounds: first stage masked colour -19%, masked depth -29% (tree triangles 158.9k > 127.1k);
    every tree masked colour -40%, masked depth -53%, scene pass GPU -11.6%, FPS +6% (117.1k).
  - *Lite shading* (`uLiteShading`, `WorldViewport.LiteShading`, the block after the alpha test in the world
    fragment shader): prims, avatars and terrain are lit by the sun, the ambient term, the local lights
    (diffuse only, projectors as plain cones) and the haze, on the vertex normal, with x^2 and sqrt standing in
    for the sRGB transfer functions. It has no highlights, environment reflections, normal or specular maps
    and no shadows or probes (lite mode has those off anyway); a shiny or metallic face shows its base colour
    instead of a dim sky reflection. Water keeps the official shader. The level is a shader variant constant
    (`GlProgramVariantGroup.LiteShadingShift`), so a lite program contains this path alone, and the key bits of
    inputs it never reads (mirror, probes, SSR, normal/specular/occlusion maps) are fixed so draws that differ
    only in them share a program. Captures against the official shading at the same render scale: mean
    difference 4-7 of 765 by day, 8-11 at night, the visible changes on shiny surfaces. Lite also wants at
    most 4 local point lights a frame (`LitePointLights`; 2 below half scene detail; the official 8 in other
    modes): every pixel pays for every selected light. Bonifacio crowd view under `gpuStress repeat=5`, old
    lite shading with 8 lights against the new defaults, three interleaved rounds: scene pass GPU 30.5 > 20.4 ms
    (-31%), static opaque -35%, masked -46%, terrain -44%, avatars -27%, blend -43%, GPU busy -26%, FPS
    16.8 > 24.3 (+34-36%).
  Three things found on the way apply in every mode: impostor card windows are sized from CPU-skinned samples of
  the posed geometry (`TrySampleCardBounds`) and centred on the body rather than the avatar root; fragment height
  ranges place rigged vertices by their slot's fallback matrix (`AvatarFragment.PlacedHeight`), since a rigged
  mesh's bind origin is usually at the feet; and a frame without a scene target clears a stale HDR flag (a
  run-time switch to Low at full resolution with tonemap off used to draw linear colour unencoded, far too dark).

## Chat links

Text is scanned for links the way `LLUrlRegistry::findUrl` does (llui/llurlregistry.cpp:229-322): every entry's
pattern runs, the earliest start wins and ties go to the entry registered first; trailing `.`/`,` and unpaired `)`/`]`
are trimmed, and a match right after `@` stops the scan. The library port is `LibFopSLop.Client/Links`
(`SlUrlMatcher`, `SlUrl` for `LLSLURL`, `SlUri` for `LLURI`, `SlKeyBindings` for keybinding labels);
`ChatMessage.Links` caches the matches per transcript row. Rendering follows `LLTextBase::appendTextImpl`
(lltextbase.cpp:2410-2505): the label in `ViewerChatLink` (HTMLLinkColor), a web link's port/path/query in
`ViewerChatLinkQuery` (grey), agent `/about` and `/inspect` links underlined only under the pointer, mentions in
`ViewerChatMention` on `ViewerChatSelfMentionBackground` (you) or `ViewerChatMentionBackground` (others), name links
(`/completename`, `/displayname`, ...) and `<nolink>` as plain text. Labels that need a name (agents, groups,
experiences, parcels) read "Loading..." (parcels: the URL) until `MainViewModel.ChatLinkNames` fetches it, then the
text redraws. Hover shows the entry's tooltip (strings.xml:272-304); right-click opens the matching `menu_url_*.xml`
items. Keybinding links show "<control label>: <keys>" for the current input mode (first person in mouselook,
sitting when seated, else third person; `?mode=` overrides), from the official default bindings
(`LLUrlEntryKeybinding::getLabel`, llurlentry.cpp:1685-1703); their pattern ends in `$`, so like the official viewer
only a link at the end of a line gets the key label. Game-controller links show the keyboard binding plus
" (Key Binding)", else "Unbound Control: <name>" (no controller device, llurlentry.cpp:1803-1840).

**Surfaces and trust.** Every text widget has the official `trusted_content` flag; a click runs
`LLUrlAction::clickAction(url, trusted)`. The transcript uses its own control; every other surface uses the
`Views/LinkText` attached behaviour (`LinkText.Text`, `LinkText.Trusted`, hosted by `MainWindow` as `ILinkHost`).
Untrusted: chat transcripts, a resident's profile description, first life text and pick descriptions, group charters,
About Land and place descriptions, experience descriptions, expanded notification-well rows, and the object web-page
request toast (`LoadWebPage`) and every offer toast. Trusted: alerts. Script dialogs and text boxes are trusted only when the
object is attached to your own avatar (`LLToastPanel::isNotificationContentTrusted`, lltoastpanel.cpp:53-81); their
object name is `<nolink>`. Not scanned, as in the official viewer: notecards, covenants, group notice bodies, event
text and chat bubbles. Your own editable profile text stays an editable box. Deliberate divergence: the official
viewer trusts offers (`isNotificationContentTrusted`), but their text is what a resident typed, and one click on a
`wear_folder` link there would replace the outfit.

**Clicks.** Email composes in the system mail client; a location (`secondlife://Region/x/y/z`, maps addresses) opens
the place panel with Teleport and Show on Map (SLURLTeleportDirectly is off by default). App commands follow
`LLCommandHandlerRegistry::dispatch` (llcommandhandler.cpp:100-170). From untrusted text, the UNTRUSTED_BLOCK commands
(`balance`, `wear_folder`, `add_folder`, `remove_folder`, `object`, `location_login`), the agent
`mute`/`unmute`/`block`/`unblock` verbs and the `openfloater` names on the official clicked-link list
(llviewerfloaterreg.cpp:204-232; uploads, god tools, ToS and similar) show the blocked-SLurl notice once per session.
Trusted text runs them: `balance/request` asks for the balance; `wear_folder`/`add_folder` wear or add a Library
folder by `folder_name` or an inventory folder by `folder_id`, `remove_folder` takes one off; `object/<id>/inspect`,
`zoomin` (frames the object, or opens the map when it is not here, like the official fallback that passes the object
id as the region name), `block/<name>` (object mute, then the block list), `unblock/<name>` (name as written) and
`reportAbuse`; agent `mute` blocks only when not blocked, `unmute` only when blocked, agent `block`/`unblock/<name>`
add or remove an object-type mute; `location_login` does nothing after login. `teleport` always asks "Are you sure you
want to teleport to ...?"; `help/<topic>` opens `https://viewer-help.secondlife.com/en/LibFopSLop/<version>/<topic>`
(HelpURLFormat, settings.xml:3547-3557, topic escaped by `LLViewerHelpUtil::helpURLEncode`, default
`this_is_fallbacktopic`); `group/list/show` opens the groups list; unknown commands and verbs (including agent
`/displayname` and other name verbs) say "The SLurl you clicked on is not supported.", and anything else that parses
as a web address opens in the browser. Deliberate divergences: a `teleport` link without coordinates goes to 128,128,0
(the wiki's default), not the 0,0,0 the official handler reads from missing tokens (llurldispatcher.cpp:313-319); agent
`inspect` and `object/<id>/inspect` open the profile and object properties windows (no mini inspectors here).

**Link safety.** `LinkSafety` (`LibFopSLop.Client/Links/LinkSafety.cs`) checks every link's real host. A green
"✓ SL" badge marks Linden Lab sites (secondlife.com, lindenlab.com, tilia-inc.com, secondlifegrid.net,
secondlife.io, slurl.com and hosts under them); the official viewer draws its `Hand` icon there (llurlentry.cpp:516-576,
lltextbase.cpp:2458). An amber "⚠" marks a link whose text names another site (`[https://badsite.com google.org]`), a name
before an `@` in the host part, letters that imitate others, a host that imitates Second Life, a local-network address,
hidden characters, and addresses on a simulator (`*.agni.secondlife.io`, any non-default port): a resident's script
answers those (`llRequestURL`), so they are never official. Badge colours are fixed and the badge is not part of the
text, so a sender can only type something similar without the colour; copying leaves badges out. The official parser
itself refuses `[url label]` when the label holds ".com" or "www." and shows the raw address with the rest of the
brackets (`isWikiLinkCorrect`, llurlentry.cpp:186-243); other endings still mask, and both forms get the warning. The
hover shows the true address at 22 px with the host in bold and the warning above it.

**Hostile text.** Anyone in range can send any text, and it is scanned and drawn on the UI thread. One text gets 200 ms
of scanning in all (`SlUrlMatcher.ScanBudget`); links found by then are kept. Each pattern searches again only after its
last match has been passed, not after every link. `LinkSafety` replaces noncharacters and lone surrogates before
normalizing, which would throw on them. A failed name lookup is asked again after 10 s, 30 s and 2 minutes, then at most
every 10 minutes (`LookupRetry`).

**Address questions and rules.** Fetching an address tells its owner the resident's internet address, so nothing a
resident, object or parcel supplies is fetched without a saved rule or an answer (`MainWindow.UrlGuard.cs`, `Services/UrlPermission.cs`, `Services/MusicPlayer.cs`,
`UrlPermissionWindow`). The answers are allow or block, each for this time, for the domain or for the exact address.
"Always allow" covers the exact host and hosts under it, for that one use (music, clicked links, pages objects ask for);
"Always block" covers the owner's whole domain, for every use. An exact address counts before a domain, a longer domain
before a shorter one, and block wins a tie. Rules are listed under Preferences > Privacy > Web address rules.
Clicked links ask unless "Ask before opening web links" (`ConfirmWebLinks`) is off; a link with a warning asks even
then. `llLoadURL` and region pages always ask unless a rule decides; a blocked one is ignored silently, and an
allowed one still asks when it comes within 10 s of the last. The object's message is plain text in that dialog, so a
real Second Life link in it cannot lend its badge to the address. Fixed hosts (map tiles, texture CDN) are not gated.

**Parcel music.** `GuardedMusicStream` makes every connection itself and hands the audio to Media Foundation over a
random loopback address, because Media Foundation follows redirects and playlists unasked and opens file and
network-share paths. Only http/https is accepted; each redirect or playlist entry on a new host is a new question
before anything is sent there; HLS and non-audio replies are refused; `ICY 200 OK` servers work. Connecting is off the
UI thread with a 15 s limit, and a block rule added while a stream plays stops it.

**Text alerts.** Preferences > Chat > Text alerts holds one word or phrase per line. Each is found anywhere in the
message text, ignoring case, also inside words; matches are drawn on `ViewerChatAlertBackground` (colour under Chat
colors) and an incoming line plays the chosen sound, at most once per 700 ms. Your own lines, history and sender names do
not sound, and Do Not Disturb keeps the highlight but not the sound.

**Mentions.** A message that mentions you (`LLUrlRegistry::containsAgentMention`) highlights its conversation row
in the mention colour until you open it (`flashConversationItemWidget(..., contains_mention)`, MentionFlashBgColor).
With Preferences > Sound "Play a sound when chat mentions me" (PlaySoundChatMention, off by default) it plays
UISndChatMention unless the sender is an object or Do Not Disturb is on, and the new-conversation chime is skipped for
that message (llimview.cpp:202-286, 3385-3392). Remaining link gaps are in `docs/viewer-todos.md` (UL1).

## Quality-of-life additions

Few of these are in the official viewer. They change nothing for other people except the automatic answers.

- **Quick switcher** (Ctrl+K, `QuickSwitchViewModel`, `QuickMatch`): menu commands come from the main menu itself, so a new
  menu item is found without further work. A name `@shownames` hides cannot be found. Commands are also found by the words of
  other programs (`CommandWords`: "busy", "derender", "radar"; add some for a new entry), the settings over the world view by
  their names, and the last row looks for the typed text in Preferences. Going to a setting never changes it.
- **Automatic answers** (Preferences > Privacy, `MainViewModel.AutoAnswers.cs`): only for residents known not to be
  friends, so nothing is answered before the friends list arrives. Items from objects and group notices are always asked
  about. The answer goes out as IM_DO_NOT_DISTURB_AUTO_RESPONSE, once per resident and login, not during Do Not Disturb.
- **Arrival alerts** (Preferences > Chat, `ArrivalTracker`): 20 m to enter and 24 m to leave, silent for 15 s after a
  region change, and silent under `@shownearby`.
- **Private labels** (profile window, `PersonLabel`): always shown with the account name. A conversation's `Title` stays
  unlabelled because it names the saved transcript; `ShownTitle` carries the label.
- **Favourite places** (World menu and quick switcher, `MainViewModel.FavoritePlaces.cs`): the landmarks of the Favorites
  folder, which the official viewer shows as a bar. Read on arrival and whenever the menu opens. By name; the order of the
  official bar is in a file of that viewer.
- **Animation overrider** (Avatar menu, `LibFopSLop.Client/Animations/AnimationOverrider.cs`,
  `MainViewModel.AnimationOverrides.cs`): the user's own stands, walks and sits without a scripted attachment, seen by
  everyone. The engine compares what should play with what does on every signalled state and once a second; it holds no
  state of the simulator's. Sets are in `animation_overrides.json` in the account's folder. They can be read from an
  overrider notecard (`[ Walking ]name|name`, animations next to it) or from the `#AO` folder in which other open viewer
  forks keep theirs; that folder is only read. A worn overrider that uses `llSetAnimationOverride` hides the built-in
  animation, so ours does not play, and the window says so.
- **Event reminders** (Search > Events, `EventReminders`, `MainViewModel.EventReminders.cs`): kept by the grid. A notice five
  minutes ahead with Teleport, then the reminder is gone. An event that began over an hour before signing in is dropped
  without a notice, where the official viewer still shows it.
- **Content ratings** (Preferences > Privacy): saved to the account; Search asks for the ratings chosen there.
- **Saved accounts** (sign-in form, `SavedAccount`): every account that signed in with "Remember account name" on, each with
  its own encrypted password when that is kept. "Forget" removes one. Never in an exported settings file.
- **Song title** beside the music buttons (`IcyTitles`): the relay asks the station for titles and takes them out of the
  sound. The official viewer shows none. The text comes from the station, so it is shown plain.
- **Inventory search** (Inventory > Search, `InventorySearch`): name, description or folder, by type and age ("Since I
  signed in", "Last week"…), newest or by name; "Show in folder" finds the row in the tree. Trash is left out unless
  "Also in Trash" is ticked. The ages need `created_at`, so cache files older than schema 3 are read from the grid again once.
- **Back** (World > Teleport back, `/back`): to where the last teleport started, across regions too. Other commands of the
  chat box: `/height metres`, `/dd metres` or `auto`, `/calc`. None of them reaches the chat.
- **My land** (World menu, `LandHoldingsWindow`): parcels, allowance and what is given to groups.
- **Saved camera views** (View options > camera): "Save this view…" keeps the camera's place relative to the avatar.
- **Quiet group chat** (groups list, group window or the chat's menu; `ViewerSettings.QuietGroups`): the group opens no
  conversation and makes no sound or count. It is still joined, because the grid invites only once: left alone, the group
  would stay silent after being switched back on.
- **Floods** (Preferences > Privacy, on by default, `FloodGuard`, `MainViewModel.FloodGuard.cs`): over 30 lines in 5 s from
  one person's objects, 12 instant messages in 5 s, or 5 requests in 10 s (dialogs, permission questions, pages, items,
  teleports) are hidden until less than half of that comes. Nearby chat says when it starts and how much was hidden. Hidden
  items can still be answered in Notifications. The user's own objects are never held back. The official viewer only has the
  limit for items (`OFFER_THROTTLE_MAX_COUNT`).
- **Grid status** (Help menu, and beside a sign-in error, `GridStatus`): the status page's feed in a window, read only while
  that is opened or refreshed.
- **Filter boxes** over the friends and groups lists (`RosterFilter`).
- **Sent lines** come back with Ctrl+Up and Ctrl+Down in both chat boxes (`SentLines`, one list per conversation,
  `llchatentry.cpp:132-240`). What was being typed returns at the end. Not saved.
- **Windows open where they were** (`WindowPlacementKeeper`, `ViewerSettings.WindowPlacements` by class name): size and place
  for every window that can be resized, without code in the window. Modal ones keep only the size, and so does a second window
  of the same kind. A place whose title bar no screen shows is dropped. The main window also remembers being maximised
  (`MainWindow.Placement.cs`). Not part of a settings backup.
- **Second Life time** in the status bar (`GridClock`), with the date and the local time as its hint.
- **Order of Nearby people:** nearest, name, newest or who spoke last (`NearbySort`).
- **Recent people** (World menu, `RecentPeople`, `RecentPeopleWindow`): who spoke, or was written to, since signing in. Not
  saved, as in the official viewer. Also in the resident picker and the quick switcher.
- **Who may enter a parcel** (About Land > Access, `AboutLandViewModel.Access.cs`, `ParcelAccess`): the rules are saved with
  the other settings, the lists change at once. The grid takes a whole list each time, so it is read again just before; if
  someone shown is missing from it, nothing is sent.
- **Payments** (World menu, `MoneyLog`, `MoneyLogWindow`): L$ paid and received, in `money_log.jsonl` in the account's folder.
  The grid reports no transaction for some charges, uploads among them, only the new balance; `BalanceReconciler` lists such a
  change after 5 s without a payment that explains it. A right-click on the balance hides it (`HidesBalance`, `ObscureBalanceInStatusBar`); windows for
  paying and buying still show it. The phone lists the same under "You", "Payments".
- **Protected folders** (inventory folder menu, `InventoryViewModel.Protection.cs`): the folder, its contents and the folders
  around it cannot be moved or deleted. Only this viewer knows of it. Replacing inventory links and saving an outfit are not
  stopped.
- **Hidden chat** (Preferences, Chat, `MainViewModel.ChatFilter.cs`): lines holding a listed text are neither shown nor logged;
  objects only, unless that is switched off. Instant messages from people and object alerts always show.
- **Objects in a file** (object menu, "Save to a file…"; File menu, "Build objects from a file…"; `BlueprintsClient` and
  `ObjectBlueprint` in the library, `MainWindow.Blueprints.cs`, `BlueprintWindow`): writes whole linksets as JSON and builds
  them again in front of the avatar.
  - Only what this account made and owns, every part of it, with full permissions. Anything else is refused as a whole.
  - Kept: shape, sculpt, flexible path, light, probe, material, faces, Blinn-Phong and PBR materials, physics shape, phantom,
    click action, names, next-owner rights. Not kept: scripts and other contents, media, hover text, changes on top of a PBR
    material, sale and group settings. Mesh is refused: only an upload can make it.
  - The id of a texture or material stays only when it comes with every viewer, is in the Library or is in the inventory with
    full permissions. Otherwise the face becomes blank and the notice counts it. The file names no person and no place.
  - Building takes 2 to 3.5 s a part, because each step is read back. Cancelling or a failure moves what was built to the Trash.
- **Region watch** (World menu, `RegionWatch`, `RegionWatchWindow`): up to 20 regions, asked about once a minute while signed
  in. A notice, a sound (not in Do Not Disturb) and the taskbar say when one goes offline or comes back. The map calls a
  region that is down access 254. No answer changes nothing, and neither does the first answer after signing in.
- **Snap to grid, Line up** in the object window (`SelectionLineUp`, `MainViewModel.LineUp.cs`): snap moves each object's X and
  Y to the build grid, as the official Snap Object XY to Grid does. Line up works on two or more whole objects, by the upright
  box around each (its parts included): low sides, centres, high sides, even gaps, or side by side.
- **Playing animations** (Avatar menu, `PlayingAnimationsWindow`): what plays on your avatar, which object started it, and Stop.
  A script can start it again. Built-in animations have names; an uploaded one shows the start of its UUID.
- **Searches that read the items** (inventory window, Search tab; `InventoryViewModel.DeepSearch.cs`): the words inside
  scripts and notecards, with the first line that has them (texts are kept in memory for the session, `ItemTextCache`; scripts
  without copy and modify count as unreadable), and landmarks whose region is gone. Only an explicit empty answer from the map
  counts as gone and may go to Trash together; no answer, or a region that is down, is only noted.
- **A chat in its own window** (right-click a chat, or View menu; `ChatWindow`, `MainWindow.ChatWindows.cs`), Nearby too. It has
  no owner, so it stays when the main window is minimised, and can stay above other programs (`ChatWindowsOnTop`, for all
  of them). The chat stays in the main list; an unsent line moves with it. Questions about a link open over it. The rows are
  drawn by `ChatTranscriptView`, which the main window uses as well; `MainViewModel.SendLineAsync` sends for any chat.
- **Sit where I last sat** (Avatar menu, `LastSeat`): also after signing in again, only in the region of the seat.
- **Sit on the nearest seat** (Avatar menu, `/sit nearest`; `NearestSeat`, `find_nearby_seat` in `llviewermenu.cpp`): within 10 m (officially two
  heights of the avatar), something that is sat on with a click or has its own sit word. A seat somebody is on comes last, the user's own too, so
  a second time takes the next one. `quickActions` `sitNearest`; event `nearest-seat`.
- **Settings by place** (World menu; `PlaceSettings`, `PlaceLoan`, `MainViewModel.PlaceSettings.cs`): draw distance, five volumes and who is drawn, for a region or a parcel of it, for all accounts.
  On leaving, the usual values come back (`ViewerSettings.PlaceLoans`, also after a sign-out or crash); a value the user changed meanwhile stays. Event `place-settings`; `automatic` returns `placeSettings`, `placeValues` and `lent`.
- **Group tags by place** (Avatar menu; right-click a group, "Wear this tag by itself"; `GroupTagPlace`, `GroupTagLoan`, `MainViewModel.GroupTags.cs`):
  a parcel goes before its region, and goes by name. On leaving, the tag from before comes back, unless the user chose another meanwhile; it is
  kept over a sign-out. While RLV hides the place none can be added. `quickActions` `groupTagHere` (a group id, all zeros for no tag) with
  `wholeRegion`; `automatic` shows `groupTagPlaces`, `groupTagHere` and `activeGroup`. Event `group-tag`.
- **When the computer goes to sleep** (`SleepWatch`, `MainViewModel.Sleep.cs`): the viewer signs out first, for which Windows waits up to 1.5 s, and signs in again after waking if
  "sign in again by itself" is on; otherwise the usual notice offers it. The official viewer quits. To test, send `WM_POWERBROADCAST` (0x218, 4 for sleep, 0x12 for waking) to the
  main window of your own viewer, not to all windows. Event `sleep`.
- **Sound device** (Preferences, Sound; `SoundOutputAudioDevice`, `SoundOutput`): for sounds and music; voice keeps its own. Without a choice both follow the default of Windows at
  once when it changes: voice the one for calls, sounds the ordinary one. A chosen device that is not connected is replaced by the default one until it is back. `audio` with
  `defaultChanged` acts as if Windows had said so; its state has `outputName` and `outputMoves`.
- **Blocked people in the conversation log** are left out until "Also people you have blocked" is checked (`ShowBlockedConvHistory`).
- **Timers** (`/timer 10 tea`, `1h30`, `45s`, `21:30`; `TimerReminder`, `MainViewModel.Timers.cs`): a notice with "5 more minutes", a sound and the
  taskbar, in Do Not Disturb too (without the taskbar). They run on while the viewer is closed, and are then told late. `automatic` shows `timers`; event `timer`.
- **Sleep timer** (World menu, `/sleeptimer 45`, `1h30 out`, `23:30`; `SleepTimer`, `MainViewModel.SleepTimer.cs`): the music gets quieter over the last minute and stops; with "out", or
  "Sign out too" ticked, the viewer signs out as well. A notice a minute before offers 30 more minutes and closes by itself. Lasts until the viewer closes. Event `sleep-timer`.
- **Copy a link to this place** (World menu); refused under `@showloc`.
- **Frames on battery power** (Preferences > World, `PowerSource`): a second, lower cap for the 3D view. Looked at every 10 s.
- **Inventory list in a file** (File menu, `InventoryListFile`): one CSV line for each item. A field that begins like a formula
  gets an apostrophe, because names come from strangers; the group member list does the same (`CsvText`).
- **Mentions** (`Mentions`, `MentionCompletionController`, `MainViewModel.Mentions.cs`): "@" in any chat box lists the people of
  that chat, in Nearby the closest first; Tab, Enter or a click fills in the name. The box holds "@Name" and the official
  `secondlife:///app/agent/ID/mention` goes out. The official viewer puts the address into the box. A name typed by hand
  stays text. It shares `CompletionListController` with the gesture list.
- **Long lines** (`ChatParts`): what is over 1,023 bytes goes out in up to five messages, cut between words. The official viewer
  cuts the rest off; ours refused the line.
- **Picks:** "Add to my picks…" on a place or landmark, "Add this place to my picks…" in the World menu, "Move pick here…" in the
  profile (`MainViewModel.Picks.cs`). A pick's position is in metres of the whole grid; `PickPlace.InRegion` gives the region's.
- **Classified ads:** a Classifieds tab in the profile (`ProfileClassifiedsViewModel`), and `ClassifiedWindow` for search results and
  `app/classified/ID/about` links. Publishing asks for a price and confirms it; when the grid does not confirm a new ad, the text
  warns against paying twice. The grid sends 0 as the day an ad ends, so no such day is shown.
- **Pictures of picks and ads** (`PictureChooser`): chosen from the inventory or taken away. A new pick starts with the parcel's.
- **Moving and writing** (Preferences > Viewing): camera distance, letter keys that start a chat line, arrow keys that move the avatar
  while the world view's chat box has the focus, the typing animation and the hands that move with speech (`PlayChatAnim`, `ChatClient.AnimatesSpeech`).
  Space never starts a line; in the official viewer it does.
  The camera distance does not change a view the user saved.
- **Object window, Features and Texture** (`ObjectEditWindow.Features.cs`, `MainViewModel.ObjectFeatures.cs`, `PartClipboard`): projector,
  softness and force of a flexible part, physics, reflection probe, animated mesh, and copy and paste of light, features and faces.
  Different from the official viewer: pasting a texture also clears the normal and shine maps when the source had none; the
  media page is not pasted; pasted features never change Physical, and Phantom only through a flexible path; a texture the user
  may not copy stays behind unless it goes to the same part; a paste goes to every selected object. The copies end with the viewer.
- **Mute list** (`MutesViewModel`): save to a file and add from one (`MuteListFile`, the format of the official `cached_mute`; five entries a second), filter, sort, profile, and text, voice, particles and object sounds one by one. Clearing the
  last box unmutes. "Particles" really stops them here; the official viewer stores that choice and then ignores it. The avatar of a
  resident on the list is not drawn whatever is chosen, as in the official viewer.
- **Find objects** (`ObjectsWindow`, `Services/ObjectSearch.cs`, `ViewModels/ObjectsViewModel.cs`): searches everything the region
  has sent by name, description, owner, group, creator or last owner, with filters (distance, owner, price, scripted, seats and so
  on), sorting by column, beacons and a CSV list. Names come from selecting and deselecting in blocks (`ObjectsClient.RequestPropertiesAsync`),
  so a crowded region takes a while. Collecting, filtering and sorting run off the UI thread; at most 1000 rows are shown.
- **Second Life links from other programs** (`Services/OutsideLinks.cs`, `MainWindow.OpenOutsideLinkAsync`): `--url <link>` or a
  bare link on the command line. A viewer that already runs gets the link over a named pipe of the same user and the new process
  ends; the official viewer uses WM_COPYDATA. Only places and app commands are taken, and they are handled like links in
  chat, never as trusted. Before the sign-in a place becomes the start location for that one sign-in. Preferences, Privacy makes
  this the Windows link program for the user's account (`HKCU\Software\Classes`) and restores the former one when switched off.
- **360° pictures** (`Services/PanoramaComposer.cs`, `WorldViewport.CapturePanoramaAsync`, `llfloater360capture.cpp`): two sizes of the
  Snapshot window. Six square views are rendered in one callback, put together off the UI thread, and a JPEG gets the GPano
  metadata that photo sites look for. Interface and HUD are never in it.
- **Leave out avatars** in the Snapshot window (`360CaptureHideAvatars`, here for flat pictures too): avatars, what they wear, their name
  tags and their sun shadows. Four frames are drawn first because shadow maps are kept between frames. Animated objects stay.
- **Camera controls** (View menu, `CameraControlsWindow`, `llfloatercamera.cpp`): turn, move and zoom with buttons that work while held, for
  touchpads and for people who cannot hold Alt and drag; a click or Enter is a small step.
- **Size of worn HUDs** (Preferences, Viewing; `WorldHudPlacement.cs`), 50 to 200 %. Deliberate difference: `HUDScaleFactor` scales around the
  middle of the screen, which pushes large HUDs over the edge and pulls small ones off it. Here the HUDs of one attachment point
  scale together, around the edge that one of them is close to. While a HUD is selected all have their real size.
- **Chat translation** (Preferences, Chat; `ChatTranslator`, `MainViewModel.Translation.cs`; `lltranslate.cpp`): Google, Azure or DeepL with the
  user's own key, which is stored protected. A line is translated from its menu, or by itself for people nearby and in groups, and if
  wanted for instant messages and objects. Off by default. Deliberate differences: the line is shown at once and its translation
  added later; links are sent by their label, so no ids or queries leave; translated text never becomes a link; certificates
  are checked and redirects refused because requests hold the key; after a failure translating by itself rests for a minute instead of
  marking every line. The chat log keeps the original only.
- **Pay window** (`PayWindow`, `Services/PayChoices.cs`; `llfloaterpay.cpp`): asks an object for the prices that its script set with
  `llSetPayPrice` (up to four buttons, an amount to type unless hidden) and who owns it; L$1, 5, 10 and 20 for a resident. Payments over
  L$200 are confirmed, the limit is in Preferences, Privacy (`PayConfirmAbove`). `openPay` opens the window and pays nothing.
  A purchase sends the type and the price that were agreed to, read from the root of the object (`ReadSaleAsync`).
- **Text floating over objects** (Preferences, Viewing): `FloatingTextDistance`, 8 m as in `llhudtext.cpp:97`, fading over 4 m more.
- **Flying again** (`FlyAgain` in `MainViewModel.Movement.cs`, `FlyingAtExit`): who was flying when signing out or losing the connection flies again after
  signing in at the last location, at once and also where taking off is not allowed. Not at home or elsewhere; the official viewer does it there too.
- **Unlinking** takes the whole object apart, or with Edit linked only the selected parts (`UnlinkLinksetAsync`, `UnlinkAsync`), and asks from six prims on
  (`MayUnlinkAsync`, `MinObjectsForUnlinkConfirm`).
- **Seats** (`MainViewModel.Seats.cs`, both off by default): `SitWhenAway` sits on the ground while away unless already sitting or flying;
  `RevokeAnimationsOnStand` sends RevokePermissions to other people's furniture on standing up. The grid keeps that permission otherwise.
- **Holding back strangers** (Preferences, Privacy; `MainViewModel.Strangers.cs`; `VoiceCallsFriendsOnly`, `llimprocessing.cpp:597`,
  `llimview.cpp:3307`): instant messages, calls, conferences and teleport requests of people who are not friends. Deliberate differences:
  messages are kept until sign-out and shown when a chat with the sender is opened, an open chat lets its person through, and
  one line for each person is written to nearby chat instead of a chat of its own. Group chat, Lindens and objects are not held.
- **No land plants** (Preferences, World; Rendering Types Tree and Grass): `WorldHidePlants`, part of graphics presets.
- **Creating a group** (`CreateGroupWindow`, `GroupCreationForm`): People and world, Groups, "Create a group…", or
  `secondlife:///app/group/create`. Checks the group limit, the balance, the name and the charter, then asks with the fee
  (`ViewerBenefits.CreateGroupCost`). The grid's answer goes to `/events` category `group`.
- **Managing a group** (group window; `GroupWindowViewModel.Info/Roles/Bans/Payments.cs`, `GroupRoleEditor.cs`, `GroupPowerCatalog.cs`):
  - General: charter, picture, search, rating, enrollment and fee (`llpanelgroupgeneral.cpp`, `apply`), and the user's own title. Saving reads the
    group back and reports when it did not take the change.
  - Roles: new, copy, change, delete (`llpanelgrouproles.cpp:2190-2790`; at most 10 with Everyone, `roles_constants.h:31`). The ban ability also gives and
    locks eject and remove-from-role. Assign to any role and change abilities ask first. Deliberate difference: a role is saved with its
    own button, and closing the window with unsaved changes asks.
  - Ban list: at most 500, 100 at once; banning a member also ejects them, here and from group chat.
  - Land & L$: income and payments by week, up to eight weeks back.
- **Ejected from a group:** the group leaves the list at once. The official viewer keeps it until the next sign-in.
- **Group of an object** (object window and properties window, `ObjectGroupPanel`; `llpanelpermissions.cpp:518,810-830`): the owner sets any of
  their groups or none, on every selected object, and can deed a single one. Why Deed is off is in its tooltip.
- **Traffic** (About Land, General): the parcel's dwell.
- **Language for scripts** (Preferences, Privacy; `MainViewModel.ScriptLanguage.cs`, `llagentlanguage.cpp:56`): shared by default, as in the official
  viewer.
- **View angle and size** (`MainWindow.CameraReport.cs`): scripts with camera permission get the real values. Deliberate difference: looked at four times a
  second instead of sending each step of a zoom.
- **Touch again** (Avatar menu, Alt+Shift+T; `MainViewModel.LastTouch.cs`): the last touched object, at the same spot. Not in the official viewer.
- **Quiet a group for a while** (menus of a group and its chat; `PausedGroups`): an hour or 8 hours, then the chat comes back by itself.
- **Sums in number fields** (object window; `World/NumberExpression.cs`, `ObjectEditWindow.Numbers.cs`; official `llcalcparser.h:80-168`): `2*3`,
  `PX+0.5`, `=SX/4`, worked out on Enter, on leaving the field and before anything is applied. Same names and rules as the official fields: a minus
  sign binds tighter than `^`, `^` goes left to right, angles in degrees except `ATAN2`. Unlike there, 1/0 is refused.
- **Texture tab units** (`World/SurfaceFields.cs`): offset -1 to 1, rotation in degrees, glow 0 to 1, transparency in percent, and planar repeats shown
  doubled (`llpanelface.cpp:1508`). Repeats per metre work on one face or every face, each from its own sides (`llselectmgr.cpp:3076`).
- **Visual Studio Code** (contents window and script editor > File, "Edit in Visual Studio Code"; `EditorLink/`; official `llscripteditorws.cpp`, `llpublishedobjectmgr.cpp`): Linden Lab's VS Code
  extension connects to the viewer by a web socket on this computer (`EditorLinkPort`, 9020; Preferences > Appearance). Protocol: `docs/protocol-notes.md`, "Script editor server".
  - `EditorLinkServer`/`EditorLinkConnection`/`EditorLinkUpgrade`/`EditorLinkChallenge` know only the protocol and call `IEditorLinkHost`; `EditorLinkService` is the viewer's side, on the UI thread;
    `EditorLinkRuntime` puts run-time errors together; `EditorLinkLauncher` opens the `vscode://` address through the scheme VS Code registered.
  - Differences on purpose: it listens only while an object or a script is shared, never outside the loopback addresses; a program reaches shared objects only (`object.request` cannot choose one, nor can
    commands); a foreign `Host` name is refused as well as any `Origin`; a save keeps the script's experience and the earlier text; a notecard with items inside is not overwritten; unsaved text in an open
    editor window stays; RLV limits on viewing scripts and notecards and on editing apply; LSL goes through our preprocessor when that is on.
  - An object script that may be changed is shared with its object; any other script lies in a file (`sl_script_NAME_ID.lsl`) that the extension subscribes to, and saving there saves the script.
  - Diagnostics: `editorLink` (`id`, `share`, `unshare`, `contents` opens the contents window; answers with port, programs and what is shared), `scriptEditor` with `inCode:true` (shares without starting
    VS Code), events `editor-link`.
- **Scripts in another program** (script editor, File; `ExternalEditor.cs`, `WatchedScriptFile.cs`, `EditorWindow.External.cs`; official
  `llexternaleditor.cpp`, `llpreviewscript.cpp:1155-1260`): the command is in Preferences, Appearance (`%s` is the file; empty lets Windows choose). The
  file is in `%TEMP%\LibFopSLop-scripts` and goes when the editor closes. Saving there saves and compiles the script; the compiler's messages are in
  `<file>.log`. Script names come from other people, so only plain characters of them reach the file name.
- **Lists of friends** (Friends panel; `PeopleLists.cs`, `MainViewModel.PeopleLists.cs`): own lists beside "All friends" and "Online now", kept on this
  computer. Right-click friends to put them on one. Not in the official viewer.
- **Notecards**: Ctrl+S saves (`llpreviewnotecard.cpp:168`); Ctrl+F, F3 and Replace work as in scripts and leave the names of embedded items alone.
- **Normal and shine maps** (Object window, Texture tab; `ObjectEditWindow.Maps.cs`, `MainViewModel.FaceMaps.cs`, rules in `Models/FaceMaps.cs`): map,
  scale, offset, rotation, shine colour, glossiness, environment, transparency mode and mask cutoff, for one face or every face. The material is
  taken away when the face needs none (`LLSelectedTEMaterial::edit`, `llpanelface.h:430`), and a map clears the older bump or shine. Each face keeps
  the alpha mode its own picture allows. Apply waits until the region shows the result. Unsent map edits survive "Apply face". The texture and colour
  buttons only fill the fields.
- **Inventory Search** follows the inventory: folders that arrived or changed while they were not open are read for the search
  (`InventoryViewModel.Search.cs`, `ReadForSearchAsync`), and the rows change with it, without a jump to the top when they are the same. Folders whose
  name fits are listed first. Records `inventory-search` ("Folders read for a search.").
- **Directory search** takes pages of 100 ("More results"); the row after a page only says that there are more. A person is never called offline: the grid
  leaves that flag empty. The map's region list counts people from the agent items, own avatar added, and says nothing when it was told nothing.
- **Give to…** (inventory menu, also for folders and up to ten rows; `InventoryViewModel.Give.cs`): people are picked from friends, nearby, recent or
  the grid's search, then one question names what goes to whom. An item that cannot be copied leaves the inventory: the question says so and only one
  person can get it (`InventoryGifts`, library parameter `giveAway`). An open chat with that person notes the gift. "Mute resident…" and "Add friend"
  use the same picker. Records `inventory-gift`.
- **Typed names** (`/im`, `/pay`, `/profile`, `/addfriend`; `Services/ResidentNameMatch.cs`) must fit an account name, or a display name only one of the
  found people has. Never fall back to the first search hit: it is a stranger. `/im name text` works for accounts without a last name, but only for a friend or an open chat: the second word can be a mistyped last name.
- **One window for each item** (`Views/OpenItemWindows.cs`): opening an item again brings its window forward. Use it for every new item window.
- **Dropping inventory items** (`MainWindow.InventoryDrop.cs`): on a direct chat, a person in a list or a profile gives them (asks first; at most ten);
  on the Content tab or the contents window puts them into the object (scripts start running); on a texture field fills it. Other places refuse. RLV
  and permission rules are those of a drop on the world.
- **Lines in a chat** (`Models/ChatDividers.cs`, setting `ShowChatDividers`): the date where another day begins, and "New messages" above the first one
  that came while the chat was not open or the window not in front (`ConversationViewModel.FirstUnseen`). It goes when you write or open another chat.
- **Undo change of outfit** (Avatar menu; `AppearanceClient.UndoOutfitChangeAsync`): up to ten changes of this session. Links changed by attachments that
  come and go within 30 s of a change belong to it. Things gone or in the Trash are named; RLV locks hold.
- **Data used** (Statistics window; `Services/DataUse.cs`): since the start, today, this month, from the runtime's `System.Net.Sockets` counters. Kept by
  day in `data-use.json` for 62 days; several viewers add to the same file. Requests to the diagnostics server count too.
- **Friends told about**: the List button of the Friends panel can limit "come online or go offline" to one list (`FriendNoticeList`).
- A successful payment of L$0 without a reason is not shown (the grid books giving an item as one); the official viewer has no such check.
- **Line up faces** (Object window, Texture tab; `World/PlanarAlign.cs`, `MainViewModel.PlanarAlign.cs`; `LLFace::calcAlignedPlanarTE`, `llface.cpp:968`):
  continues the texture of the shown face, and its normal and shine map, over every other flat planar face of the whole object that looks the same
  way. The official button takes the selected faces instead. PBR materials are left alone.
- **Reload textures** (object menu; `ReloadObjectTexturesAsync`): drops the textures of the whole object from memory and from both disk caches (decoded
  pictures, downloaded assets: `SecondLifeClient.ForgetAssetsAsync`) and downloads them again. Reload Avatar still uses the disk caches.
- **Inventory search** also looks at the maker's name or the id, and at the own permissions (`InventoryViewModel.SearchFilters.cs`). Names of makers are asked
  for in batches of 90 on the first such search. "Saved searches" keeps words and choices by name (`InventorySearches`).
- **Quick switcher and the inventory** (`MainWindow.QuickSwitchInventory.cs`): from two letters on, up to eight matches after the rest. An outfit is
  worn, a landmark teleports, anything else is shown in its folder. Nothing in Trash; hidden while RLV `@showinv` holds.
- **Mark all as read** (View menu, menu of a chat).
- **Outfit changes** reach an open inventory window whoever made them: every edit publishes `CurrentOutfitChangedEvent`.
- **Emotes** (`Models/Emote.cs`, `ChatMessage.IsEmote`): "/me waves" reads "Alex waves" in the transcript, saved logs, spoken text, bubbles and translations
  (`llchathistory.cpp:1390`, `llviewermessage.cpp:2469`). `ChatMessage.Text` keeps the line as sent, `MessageText` is what is shown. Emotes and whispers
  lean, shouts are bold (`llchathistory.cpp:1405-1418`). Objects keep the "(object)" mark, unlike the official viewer.
- **New objects** (World menu; `NewObjectDefaults`, `NewObjectsWindow`): size, material, blank texture and flags of objects made with Build. Size and
  material go out with `ObjectAdd`; texture and flags follow. As they come they are the official values.
- **Distance in name tags** (Preferences, World; `ShowNameTagDistance`, off): whole metres from the avatar, in the status line of the tag.
- **Recent songs** (World menu, or a click on the song title; `SongHistory`): the last 200 titles since the viewer started, in memory only.
- **Open the chats of the last session again** (Preferences, off; `MainViewModel.OpenChats.cs`): instant messages and group chats, 40 for each account,
  noted as they open and close. Turning it off deletes the notes. They are left out of the settings backup.
- **Pathfinding** (World > Pathfinding > Objects or Characters; `PathfindingWindow`, `PathfindingViewModel`, `PathfindingRules`): a list to filter and
  sort, with owner, use and walkability to change, look at, teleport, return, delete and beacons. "Rebuild the map" shows only while the region allows it
  and its map is out of date; it concerns everybody in the region.
- **Refused for the content rating** (`MainViewModel.ContentRating.cs`): says which rating the region has and offers to allow it, after a teleport also to
  go there at once. No offer when the account may not see that rating.
- **Region alerts** (`RegionAlertText`): the `ALERT:`/`NOTIFY:` names become words, a leading "/" goes, and what the official viewer hides is not shown.
- **Unblocked by itself** (`MainViewModel.QuietFailures.cs`): writing to, paying or giving something to somebody blocked ends the block, as officially, and
  the chat says so. Gestures that could not be loaded are named together in one line.
- **Animation files** (File > Upload an animation; `AnimationFileWindow`, `AnimationFileViewModel`, `Character/BvhReader.cs`, `Character/AnimationFile.cs`): a `.bvh`
  or `.anim` file, its priority, loop, eases, hands and face, a try on the own avatar that nobody else sees (changes show at once), a copy as `.anim`, and the
  upload with its price. "Leave out my other animations while trying" (on) hides what worn things and seats play meanwhile, here only; a held weapon would cover
  the try otherwise. Ours, not official: `.anim` files, the try on the own avatar instead of a dummy, joints an avatar lacks are left out and named.
- **Faces** (`SecondLifeExpression`, `MainViewModel.Expressions.cs`): the 19 `ANIM_AGENT_EXPRESS_*` ids and an animation's `emote_name` move the system head for
  2.8 s (llemote.h:38-40). They are built in, so no asset is asked for. Heads worn as mesh have their own animations and show nothing.
- **Upload asset** takes PNG, JPEG, BMP and TGA too, fitted to powers of two as in the bulk upload; the file's ending chooses the type.
- **Paste in Upload asset** (`ClipboardPicture`): the picture or the copied file on the clipboard, with the button or Ctrl+V. A picture whose pixels all have
  alpha 0 is taken as opaque. It lies in a temporary folder until the window closes. Not official.
- **Materials in bulk upload** (`SurfaceUploader`, shared with the materials window): the materials of `.gltf` and `.glb` files, in `Materials` and `Textures`
  folders beside the others when a folder is uploaded (`upload_gltf_files_to_subfolders`). Shared textures are paid for once, over all files. The files are checked
  off the UI thread. Files that fail are named with the reason and can be tried again; what was paid for is kept. Not official: the retry, the shared textures.
- **Accepted items** (`MainViewModel.InventoryOffers.cs`) go to the folder of their type (`llimprocessing.cpp:776,941`), and a line in nearby chat links to them.
  "Accept and open" shows notecards, landmarks, textures, sounds, animations and scripts. Items from objects and notices arrive after the answer; they are matched
  by folder, type and name for 30 s. Preferences, Privacy: accept notecards, landmarks and pictures without asking (`AutoAcceptNewInventory`; off), and open
  them right away (`ShowNewInventory`; on in the official viewer, off here), at most five in ten seconds.
- **Detail of selected meshes** (World view options; `MainViewModel.SelectionDetail.cs`): the official "Selection level of detail" (`DebugSelectionLODs`), for this
  session. Meshes only; the official applies it to prims and sculpts too.
- **Names between sessions** (`NameCache` in the client, `names.json` in the viewer's folder, one file for all accounts): names of residents and groups count for a
  week, as in `LLCacheName::importFile`. The last known display name is shown for friends at sign-in until the grid has answered. Written at sign-out and on closing.
- **Sounds from `.wav`** (`SoundFiles`; `LibFopSLop.Client/Sounds/`): upload asset, bulk upload and dropped files turn them into Ogg Vorbis with an encoder in the
  tree. Upload asset shows the length and size or the fault at once, and "Listen" plays what will be uploaded. Ours, not official: other sample rates than 44.1 kHz,
  24 and 32 bits, float samples, more than two channels. Sounds over 30 s are refused, as in the official viewer; the result is always mono, as there.
- **A material of the inventory** (Open; `MaterialItemWindow`, `MaterialItemViewModel`; `LLMaterialEditor` with an item): colours are shown in sRGB and stored linear; only textures that may be copied and passed on can be picked
  (`llmaterialeditor.cpp:561`); saving is free and makes a new asset, so objects that have the material keep the earlier one. Save as copies the item first, which keeps its permissions. Event `material-item`; driven with the `window` action.
- **Materials from a file** (File > Upload materials; `MaterialFileWindow`, `MaterialFileViewModel`, `SurfaceTexturePreparation`, `ImportedSurfaces` in the
  client): the materials of a `.gltf` or `.glb` file with their pictures, values and price; the ticked ones become inventory items. Occlusion goes into the red
  of the metal and roughness texture, as in `LLTinyGLTFHelper::initFetchedTextures`; "both sides" starts off as in `loadMaterial`. Unlike the official
  importer, a texture that several materials share is uploaded and paid for once, and another try after an error does not pay again. Only pictures in the
  file's own folder are read. Repeats set in the file are left out, as an item cannot hold them.
- **More inventory windows** ("Another window" in the inventory; `MainWindow.OpenAnotherInventoryWindow`): each has its own open folders, filter and
  selection. The window that the dragged rows belong to does the move, among its own rows; the others follow through `InventoryFoldersChanged`.
- **Fixed port** (Preferences > Network; `ConnectionPort`): for strict firewalls. If it is taken, the next free one of 13000-13050 is used and the chat says so.
- **Age of accounts** (`MainViewModel.AccountAge.cs`, `AccountAge`): the nearby list shows it behind the distance, from the profile it loads for the picture
  anyway. Preferences > Chat can name accounts younger than 3 to 90 days in nearby chat, once each and not friends; that and the order "Account age" read one
  profile after the other, a quarter of a second apart. Nothing is shown for people whose name RLV hides.
- **Camera while editing** (Preferences > Viewing): `EditCameraMovement` (off, as in the official viewer) takes the camera to an object when its edit window opens
  and back when it closes, only from the usual view behind the avatar; `AppearanceCameraMovement` (on) is the switch for the camera of the appearance editor.
- **Simulator version** (Preferences > Chat, off): a line in nearby chat when the region entered runs another version than the last one.
- **Files dropped on the main window** (`MainWindow.FileDrop.cs`, `DroppedFiles`) open in the window the File menu has for them; glTF asks "model or materials".
  The drop itself uploads nothing.
- **Item with a group notice** (group window, "Write a notice"; `GroupWindowViewModel.NoticeItem.cs`): chosen from the inventory or dragged onto the
  form. Only one's own items that may be copied and given away, and that are not worn (`llgiveinventory.cpp:149-180`). Sending asks first and names the item.
- **Search in the item picker** (`InventoryItemPickerWindow`): two letters or more search the whole inventory except the Trash and show each item's folder.
  Every window that lets one choose an item has it.
- **Do Not Disturb** also declines voice calls, says so in the chat with the caller and sends them the usual answer (`llimview.cpp:3734-3765`), and drops
  what other people's objects write (`llimprocessing.cpp:1012-1018`). One's own objects still get through.
- **What arrives during the sign-in** (`MainViewModel.SignInEvents.cs`): messages, offers and invitations wait until the account's logs and notification list are
  set up, and are handled then. Event `sign-in` "Handling what arrived during the sign-in." with their kinds.
- **Save on this computer** (menu of an own inventory folder; `InventorySaveViewModel`, `Services/InventoryFileRules.cs`): scripts, notecards, textures (PNG),
  landmarks (links to the map) and self-made sounds and animations, with the folders below, into a new folder. Nothing is overwritten. The rights are those for
  opening the item; textures need full permissions as for Save As. What was refused or failed is in `not saved.csv` with the reason. RLV view locks count.
- **Before a region restarts** (Preferences, Viewing, both off by default; `MainViewModel.RestartEscape.cs`): goes home a minute before, and back to the same place
  once the map shows the region again (first look 90 s after the restart, then every minute, for 45 minutes). Leaving home calls the way back off. The
  restart window has "Go home now" and "Stay here".
- **Buy window** (`BuyWindow`, `Services/BuyRules.cs`; `llfloaterbuy.cpp`, `llfloaterbuycontents.cpp`): what is sold, by whom, the permissions one gets, the contents,
  the price and one's balance. Cancel is the default button. Contents of other people's objects come through `ObjectsClient.GetVisibleInventoryAsync`.
- **Translate what I wrote** (文A beside the message box, shown when a translation service is set up; `Services/DraftTranslation.cs`,
  `MainViewModel.DraftTranslation.cs`): puts the translation in the box, and only the user sends it. The language last found in that chat comes
  first in the list, then the one used last. "/me", links and mentions stay as they are; lines for scripts and gestures are not translated;
  "Put back what I wrote" undoes it. Nothing is replaced when the text or the chat changed meanwhile. The chat bar of the world view has the same button.
- **Distance between two objects** (Edit object, when exactly two are selected; `Services/ObjectDistance.cs`): centre to centre and on each axis, also
  across a region border. Not for worn objects.
- **Unsent messages** (Preferences, Chat, off; `ChatDraftList`, `MainViewModel.Drafts.cs`): what was typed in nearby chat, instant messages and groups is
  written to the settings two seconds after the typing pauses, 40 for each account, and is in the box again when that chat opens. Stored unprotected.
  Turning it off deletes them, and they stay out of the settings backup.
- **Hold still** (Avatar menu; `MainViewModel.HoldStill.cs`): the pose of the appearance editor (`ANIM_AGENT_CUSTOMIZE`, priority 5) to fit attachments.
  The avatar turns towards the camera, and others see it. "Stop animating me" and signing out end it.
- **Friends in a file** (File menu; `FriendListFile`): CSV with the rights both ways and the user's own lists.
- **Before deleting or taking objects** (`ObjectRemovalWarning`): the question names what is locked, cannot be copied (deleting only) or is not
  yours. Unlike the official viewer, it is asked every time. Locking needs ownership alone, since a locked object cannot be modified.
- **Links to what goes to Trash** (`LinkedItemWarning`): the question counts the links to it and names their folders, as far as those folders were read.
- **Contents of an object** (Content tab, "Open contents window"; `ObjectContentsWindow`, `ObjectContentsViewModel`, rules in
  `Services/ObjectContentsRules.cs`): new script, new Lua script (only where the region allows Lua), new notecard, add from inventory, open, play,
  rename, properties (description, next owner, group, everyone; only what changed is sent), copy to inventory, delete. "Copy all" makes a folder with
  the object's name. An item that cannot be copied is moved, after a question; a delete asks too, as there is no Trash for it. An item that is open
  already comes forward. Notecards inside objects can be read and saved (`EditorViewModel`), and so can gestures, materials, sky, water and day cycles; sounds, animations and textures open too. A window that
  can show an item of an object takes an `ObjectItemTarget`, which knows the rights and tells the contents window of a save. Records `object-contents` events.
- **Scripts that ask for permissions** (`MainWindow.ScriptQuestions.cs`, `ScriptQuestionQueue`): one's own objects get a window each, those of others one at a time with "Show all" and "Deny all". Records `script-question`.
- **PBR tab**: a material can be given to a face that has none, "Blank" gives the empty material, "Remove" takes it away, "Every face" does it for all.
  Each waits up to 5 s until the region shows it.
- **Objects on land** (About Land, Objects; `AboutLandViewModel.Objects.cs`, `llfloaterland.cpp:1126-1870`): how much the region and the land hold, objects of
  the owner, the group and others, who has how many, and the minutes after which objects of others go back. With the rights for it: Show outlines
  objects (`ObjectsOutlinedEvent`), Return asks first, and the return time can be set. Without them the region names no owners, and the tab says so.
- **Order of clothing layers** (inventory, Current Outfit; `InventoryViewModel.Layers.cs`, `LLAppearanceMgr::moveWearable`): several pieces of one kind say
  which layer they are; "Move outwards" and "Move towards the skin" change it. The list runs as the official outfit editor's, clothing from the
  outside in.
- **About** (Help; `AboutWindow`, `SupportInfo`): version, region, simulator, connection, computer and settings, with "Copy for support", and the page about
  the region's simulator version. The text names neither account nor avatar; under `@showloc` it leaves the place out.
- **Land of a group** (group window, Land & L$; `GroupWindowViewModel.Land.cs`): every parcel with Teleport and Show on map, and whether the members give
  enough land. Records `group`.
- **Titles of chats with one person** (`MainViewModel.ChatTitles.cs`): the name last heard of, then the one the grid tells, asked once a session
  with one request for all open chats; the transcript keeps its file.
- **Chat log files** (`ChatLogNames`): a person's chat is saved under the account name, whichever name is shown (`llimview.cpp:1533-1549`). View transcript
  reads all days, with a heading for each, and finds older files that carry the shown name.
- **Experience of a script** (script editor, scripts in objects; `EditorViewModel.Experience.cs`, `llpreviewscript.cpp:491-532,1469-1607`): the editor reads
  which experience the script has, offers those the user contributes to, and sends the chosen one with the save. While the region has not said which one
  it is, a save asks again and fails rather than taking the experience away.
- **Kept messages** (right-click a chat message, "Keep this message"; View, Kept messages; `KeptMessages.cs`): up to 1,000 per account in
  `kept_messages.json`, with search, copy and remove. Records `kept-messages`.
- **Colours and textures of the sky and water** (personal lighting, fixed environment, day cycle; `EnvironmentFieldPanel`): each colour is one swatch with the
  colour picker, each texture has "Pick…". Personal lighting also has the cloud and the water image (`llfloaterenvironmentadjust.cpp:116-124`); the
  water stays the shared one until its image is changed. Beside each slider is a box for an exact number.
- **Keyboard shortcuts** (F1; `ViewerShortcuts`): the keys for walking, camera, view and building as well, under headings, with a search box. A new key goes
  into this list.
- **Copies on a surface** (`MainViewModel.PlaceCopies.cs`; the create tool's "Copy Selection", `lltoolplacer.cpp:445-500`): right-click an own object,
  "Remember for copies"; then right-click the ground or an object, Build, "Copy of …". On an object it can also be turned like that object. A right-click
  selects what it hits, so the object to copy has to be remembered first. Records `object-copies`.
- **Take, copy, delete, put back** (`MainViewModel.TakingObjects.cs`, `ObjectArrivalWatch.cs`, `MainViewModel.PutBack.cs`): asks only with a reason (deleting several always), tells which item came
  and into which folder, and Build > "Put back …" (also World menu) undoes the last ten in this region. Records `object-removal`. In diagnostics use `contextMenu` with `invoke`, `selection` and `autoConfirm`.
- **Lost items** (`MainViewModel.LostItems.cs`): 20 s after signing in, items in no folder go to Lost And Found, with a message. Records `inventory`.
- **Dragging out of an object** (`ObjectContentsWindow.Drag.cs`): items of the contents window can be dropped on a folder of the inventory, with the rules of
  `InventoryViewModel.TakesFromObject`.
- **Rows of lists** need a text a screen reader can read: `AccessibleName` with the `roster` or `condensed` class, a name in the list's own style, or a
  `ToString` of the row. `SpokenRowTests` checks every list.
- **Color of a list of friends** (Friends panel, "List…"; `PeopleLists.ColorsOfPeople`, `MainViewModel.ColorFor`): on name tags, both maps, Nearby, chat and the
  friends list. The color of a private label goes before it; on several lists the first by name decides. The maps show private label colors too.
- **Renaming several items** (inventory, several rows selected, right-click > "Rename them…", or F2; `BulkRename`, `BulkRenameWindow`): a new name for all (`#` counts, as for parts), words replaced,
  words before and after, with the result shown first. Rows are counted in the order the folder shows them. Calling cards, links, system folders and items without modify rights keep their names, here
  and in the single "Rename…" (`LLItemBridge::isItemRenameable`). Event `inventory-rename`.
- **Tidy up** (Inventory, Search; `InventoryViewModel.Tidy.cs`, `InventoryCopies`): items that are there more than once, links whose original is gone or in Trash, and
  landmarks of regions that are gone. The grid names no content for objects and scripts, so those "look alike" only. Several rows can be chosen and
  moved to Trash with Delete; worn ones stay.
- **Size of notecards and scripts** (`ItemTextSize`): shown from three quarters of the limit on (65,536 and 262,144 bytes); a longer text is not sent.
- **Script preprocessor** (script editor, Preprocessor; `Scripting/ScriptPreprocessor.cs`, `ScriptExtensions.cs`, `MainViewModel.ScriptPreprocessor.cs`): `#include`
  of a script or notecard in the inventory or a file in the chosen folder (never outside it), `#define` with arguments, `#if` and its family, `#error`,
  `#pragma once`, `__LINE__` and the like, `switch`, lists written with brackets, and unused functions and globals left out. A script that uses none of this is
  stored as it is. Otherwise the source is kept in a comment above the result, in the form other viewers' preprocessors read. Errors point at the line of the source
  or name the included script. A script without a default state is taken as one for `#include`. Recompiling an object's scripts fetches the includes again; when
  that fails the script in the object is left alone.
- **Pose an avatar** (Avatar menu; `AvatarPoses.cs`, `MainViewModel.AvatarPoses.cs`, `PoseWindow`): holds you or somebody near in a pose, on your screen only: ready
  poses, every joint about three lines, one side or both, a height (sitting, lying), own poses in `poses.json`. Closing the window lets go. Hold still is the one that others see.
- **Animations from poses** (Pose an avatar > Make an animation…; `PoseAnimation.cs`, `AnimationMakerWindow`): one pose, or several with a time to get there and a time to stay, with or without
  the way back to the first. The result opens in the animation window to try, save as .anim or upload. "Only the joints I turned" leaves the others to whatever else plays. Trying lets go of a held pose, which
  would hide it. Priority 4. Event `animation-file` ("Made of poses.").
- **Who was here** (`VisitorLog.cs`, `VisitorsWindow`; next to Recent people): everybody who was in the user's regions since signing in: since when, how long, how many visits (away for more than two minutes is
  another one), the shortest distance. Counts only while the user is there. In memory only, up to 5000; a table (CSV) on request. Nothing is collected while RLV hides who is nearby. Diagnostics: `visitors`
  (`open`, `save`); event `visitors`.
- **Windows left out of screenshots and shared screens** (`ScreenPrivacy.cs`; Preferences, below "Keep the computer awake"): none, all but the main window, or all, by SetWindowDisplayAffinity, Windows only. Menus go
  with their window. The viewer's own snapshots and films read the picture before and are not affected. Diagnostics: `screenPrivacy` (`mode`); event `screen-privacy` with what the system says of each window.
- **Landmarks: Move to favourite places / Move to Landmarks** (llpanellandmarks.cpp:867) in the inventory menu.
- **Lag history** (`LagHistory.cs`, `LagHistoryChart.cs`; View > How the viewer runs): a sample every five seconds while signed in, for two hours, in memory only: own frames, answer time, packets lost since the
  sample before, the region's frames. Four charts on one time line with the lag meter's limits, the worst moments in words, and a table (CSV). Frames are left out while another window is in front, when fewer are
  drawn on purpose. Diagnostics: `lagHistory` (`open`, `choose`, `save`, `close`); event `lag-history`.
- **Nearby chat without objects** (`ConversationViewModel.Senders.cs`; the find panel, Ctrl+F, or the menu of Nearby): everyone, people or objects; remembered. Hidden lines are kept and logged, but do not count as
  unread, show over the world, sound or get read aloud; an alert text is still found in them. A line read back from a log is told by the "(object)" the viewer wrote there.
- **Parcel on entering** (Preferences > Accessibility, off at first): one line in nearby chat, read aloud, for each parcel the user gets to; silent while RLV hides the place. Event `land`. A reply about a parcel
  the user only looked at no longer replaces the current one. Diagnostics: `lookAtParcel` (`x`, `y`).
- **Colours for colour-blindness** (`ColorVision.cs`, `WorldViewport.ColorVision.cs`; Preferences > World, "Colours of the world"): the last pass over the finished World view, HUDs and name tags included. Three
  settings move what an eye without red, green or blue loses into what it still tells apart, three show what such an eye sees (for builders); a slider sets how much. Without a mode there is no pass and no
  texture. Snapshots and films keep the true colours; the windows and the maps are not changed. Diagnostics: `colorVision` (`mode`, `strength`); event `color-vision` with the cost on the render thread.
- **Grid coordinates on the world map** (llworldmapview.cpp:541): a layer that writes them under the names of the regions, off at first.
- **Closing read messages**: the menu of the chat list closes every instant message that is read, has nothing typed, is not pinned and has no window of its own. Diagnostics: `closeReadMessages`.
- **Speed and mirror for animations** (`AnimationFile.Change`): the animation window plays a file at 10 to 1000 percent and swaps left and right (joint names, constraint volumes, hand poses 4-9; the X and Z
  parts of turns and the Y part of places change their sign). Both start from the original file each time, so going back loses nothing.
- **Slider numbers as a file** (`WearableNumbersFile.cs`, appearance editor): saves the numbers of the chosen wearable in the form of the official "Appearance to XML" and loads them from such a file, of which
  only the numbers of that wearable's type count. They are unsaved changes until Save. Saving to a file needs copy and modify permission. Textures stay out. Diagnostics: `appearanceEditor` with `saveNumbers` or
  `loadNumbers` (a path); event `appearance-numbers`.
- **Participants of a group chat** (`ConversationViewModel.Participants.cs`): a search by name, and "Last speakers first" for every chat (`ShowsSpeakersFirst`). Only lines since signing in count.
- **Notes on inventory items** (`ItemNotes.cs`, `MainViewModel.ItemNotes.cs`): "My note" in an item's properties, kept in the account's `item-notes.json` on this computer. The inventory search looks at it
  along with name and description, and shows it under the item. Event `item-notes`.
- **Facing a direction** (Avatar menu, `/face north` or `/face 135`; `CompassHeading.cs`) and **dice** (`/roll 2d6+1`; `Dice.cs`): the dice are said as an emote in the
  open conversation.
- **Lines for pictures** (View menu; `PictureGuides.cs`): thirds, golden ratio, diagonals, centre, or the part a square or 4:5 picture takes. Not in the snapshot.
- **Try a model** (File, or "Try a model file…" on an own object or worn item; `LocalModels.cs`, `MainViewModel.LocalModels.cs`): a model file in the place of an
  object, on this screen only, before it is uploaded. The scene gets a mesh id of its own (`LocalMeshRegistry`), the grid hears nothing. All parts together or one
  part, the size of the file or of the object, always in full detail. Rigged files bend with whoever wears the object. A saved file is read again within two seconds.
- **People in the world view** (View menu; `HiddenAvatarSet.cs`): everybody, only friends, or nobody but you, until you sign out. Everybody stays in the nearby list.
- **Typing in the name tag**, when chat bubbles are off (they show it themselves).
- **More chat commands:** `/map Region/X/Y/Z` or a friend, `/offer name` (a teleport to you), `/key name` or UUID.
- **Camera path** (View menu; `CameraPath.cs`, `CameraPathWindow`): the camera travels smoothly through views you add, once or round and round, each with its own time.
  Paths can be kept (settings `CameraPaths`, places in grid metres). Escape in the world view, mouselook, another region or an RLV camera limit ends it; not started
  from more than 512 m away. `/status` has `camera.path`, event `camera-path`.
- **Accept teleport offers at once** from the people on one of your friend lists (the "List…" menu in Friends). Not in Do Not Disturb, nor where a higher maturity
  preference is needed.
- **Close (( for me** (Preferences, Chat; off): `((back soon` is sent as `((back soon))`, also `[[`.
- **Parcel music fades** in, and to a new volume, instead of jumping.
- **Film** (File menu; `FilmRecorder.cs`, `FilmWriter.cs`, `WorldViewport.Film.cs`, `MainWindow.Film.cs`): records the world view to an MP4 file in the user's videos
  (or a chosen folder), 30 or 60 pictures a second, with or without name tags and HUDs, and with the sounds of the world. Voices and parcel music are not in it. The red
  button in the world view ends it; closing the viewer completes the file. Camera path has "Film it". The encoders are Windows' own (Media Foundation, through NAudio),
  on a thread of their own; when they cannot keep up, pictures are left out. Reading a picture back costs the render thread about 0.7 ms (930 x 852, slowest 5 ms).
  The sink writer blocks a stream that runs ahead of the other: while the view is hidden the last picture is repeated. Action `film` (`start`, `stop`), event `film`.
- **Parts of an object** ("Object details…", `ObjectInspectWindow`): every part with its link number; "Edit part" opens the editor for the selected ones with "Edit linked parts"
  on, "Rename…" names several at once (`PartNames`: `#` counts, `##` with zeros), "Copy list" gives numbers and names for a script. Link numbers come from
  `ObjectsClient.SortByLink`, which also orders "Select next part" and objects saved to a file. They can be wrong for what others linked since the object was rezzed.
- **Copies in a ring** (Edit object, "Make … copies"; `CopySteps`): each copy can be turned by an angle more than the one before it and stands further along where that one
  faces; "Ring" fills in the angle that closes the circle, a distance upwards makes a spiral stair. Several objects turn around their middle.
- **Replace in whole object** (Edit object, Texture): the texture in the box takes the place of the one the loaded face has, on every part of the selected objects.
- **Order of the selection:** `SelectedRootIds` has the last selected object first, as the official viewer does (`llselectmgr.cpp:7977-7982`); linking makes it the root.
- **Reopen a closed chat** (View menu, Ctrl+Shift+T; `MainViewModel.ClosedChats.cs`): the last ten chats with a resident or a group that the user closed, with their lines, in
  memory only and for the same account. Not conferences, and not what RLV closed. A chat that a new message opened again is taken off.
- **Moderators in group chat:** "(moderator)" behind the name of a line, for whom the grid names one when the line comes (`ConversationViewModel.IsModerator`). Not in the
  log or in copied lines, and not in emotes.
- **Marks on the Nearby map** (its menu; `LocalMapLayer`): what moves by physics in red, however small, and large or own objects with scripts in orange. Off at first.
- **Time-lapse film** (File, Film…, "Speed"; `FilmOptions.Lapse`): a picture every 1 to 60 seconds, played at the film's rate, without sound.
- **Notes** (View, Notes…, or `/note text`; `NoteList`, `MainViewModel.Notes.cs`, `NotesWindow`): free ones and ones about a place, with teleport and map, in `notes.json` of
  the account. Typing is kept after a second. Signing in or teleporting to a region with notes says so in nearby chat; walking over a border does not, nor does anything under `@showloc`.
- **Notes on the world map** (layer "My notes", on; `MapViewModel.Notes.cs`): a pencil for every note about a place, under the dots of people. Pointing at it reads the note, its menu opens it or
  teleports there, and "Write a note about this place…" is in the menu of any point. Notes hold the name of the region only, since regions move, so the map asks the grid for each name once a session
  (event `notes`, `found` and `missing`). Nothing of this under `@showloc`.
- **By itself** (Preferences, all off at first; `MainViewModel.Automatic.cs`, `MainWindow.Away.cs`): Do Not Disturb between two times of this computer's day (`QuietHours` acts
  only where the time begins and ends, so a change by hand stays); signing out after being away for 15 minutes to 4 hours, with the chats kept and a notice that can sign in
  again, not while filming; a line in nearby chat when the running scripts of the region change by a set number (`ScriptCountWatch`, simulator statistic 15).
- **Picture viewer** (`ImageViewerWindow.Zoom.cs`, sums in `PictureZoom`): wheel, buttons, `+ - 0 1` and a double click zoom, dragging moves; 100% is one pixel of the screen.
  The proportions are `LLPreviewTexture::populateRatioList` (llpreviewtexture.cpp:105-134). "Behind it" shows transparency on checks, white or black, or ignores it.
  Save as and Copy picture only for textures the owner has every permission of (`canSaveAs`, llpreviewtexture.cpp:298); they give the picture as it was uploaded.
- **New scripts begin with** (script editor, File; `NewScriptText`, `MainViewModel.NewScripts.cs`): the text in the editor, for LSL and Lua each, in new scripts of the
  inventory and of an object's contents. `%name%`, `%me%` and `%date%` are filled in; the preprocessor runs as at a save.
- **Recent searches** (directory search, Recent): the last 15 with their category (`RecentSearches`), in `settings.json`; the menu can empty the list.
- **Awake** (Preferences, Chat, off at first; `ComputerAwake`): Windows does not go to sleep by itself during a session, and never while filming. The screen may go dark.
- **Directory search choices** (`SearchViewModel.Choices.cs`, `SearchChoices`): the category of places (panel_dir_places.xml:44-56), events and ads (the lists the grid sends at
  sign-in), the ratings to include (llpaneldirplaces.cpp:121-143; never more than the content rating in Preferences), and the order of the rows, which is sorted here. Enter or a
  double click opens a row and never teleports; the menu of a row has teleport, map, name and link. "Details" of a place is the place window with its picture.
- **Quote** (menu of a chat line; `ChatQuote`): puts `> Name: text` above what is typed, only the selected part if something in the line is selected, at most 200 characters.
- **World, Environment** (menu_viewer.xml:940-1007; `ChooseEnvironment`): the shared environment, sunrise, midday, sunset and midnight with the official shortcuts (they work in the
  world view), own environments, personal lighting and still clouds. `@setenv=n` locks these and the box in the world view. Experiences are in the Avatar menu, performance, lag
  meter and statistics under View, How the viewer runs.
- **Heavy objects** (View, How the viewer runs; `HeavyObjects`, `HeavyObjectsWindow`): objects by the graphics memory of their textures, by what nothing else shows (what hiding
  can free) or by triangles within the draw distance, with Look at and Hide. Event `heavy-objects` has the totals. A hidden object asks for no textures or meshes any more
  (`AdvanceRenderObjectLodScan`), and the idle sweep frees its textures after 90 s.
- **See-through chat windows** (`ChatWindow.ShowSolidity`, `ChatWindowSolidity`): the backgrounds fade while the window is not in use, the text never. The action `chatWindow`
  reports it in `look` (`active:false` gives the main window the focus first).
- **Favourites to wear** (Avatar menu; `MainViewModel.FavoriteWear.cs`): clothes, body parts and attachments with a star, worn or taken off with one click. Clothes and
  attachments are added to what is on; a body part takes the place of the one worn.
- **New chat lines over the world view** (Preferences, Viewing; `WorldChatLineList`, `MainViewModel.WorldChatLines.cs`; `llfloaterimnearbychathandler.cpp:240-261`, lifetime 23 s,
  fading 3 s): the last eight lines at the lower left, clicks go through. Nothing, nearby chat, with instant messages (usual) or with groups. Not during Do Not Disturb, for a chat
  in its own window, for comings and goings, or for residents while chat bubbles are on. `/chat` lists them in `overWorld`.
- **Answer from the world view** (Alt+R; `MainViewModel.WorldReply.cs`): the chat bar writes to whoever sent the latest instant message. The recipient is fixed when the bar opens
  and named in it. An unsent answer stays in that chat's box and an unsent nearby line stays in the bar; neither goes to the other. `/reply` answers the same person.
- **Recent script menus** (Avatar menu; `RecentScriptMenus`, `ScriptsClient.ReopenDialogAsync`): the last twelve different menus and text boxes of this sign-in, to open again.
  The answer goes to the region the object is in now. Prompts of scripts stay open for half an hour (the official viewer has no limit); the 65th pushes out the oldest.
- **Font** (Preferences, Appearance; `InterfaceFonts`): any font of the computer that has letters, for the interface and the chat; not for scripts, name tags and the map.
- **Own keys** (Help, Change keys…; also in the F1 list; `KeysWindow`, `Input/KeyMap.cs`, `KeyActions.cs`, `MainWindow.OwnKeys.cs`; the official Preferences, Controls): another key for
  walking, the camera, windows and building, and a key for any entry of the main menu. One button gives Z Q S D for French keyboards. The setting `Keys` holds only what was changed.
  A changed key is raised again as the usual one, so nothing else knows of it; a taken key leaves its former action without one, and a usual key given up does nothing. The window's
  own `KeyBindings` run before every other handler, so a changed one gets no gesture and is run from the translation. In a text box, and outside the World tab, only keys with Ctrl or
  Alt and the function keys are translated (AltGr arrives as Ctrl+Alt and counts as writing). Arrows, Page Up, Page Down, Home, Escape and Ctrl+C/V/X/A stay. Event `own-key`.
  A new shortcut belongs in `KeyActions.All` too.
- **The menu of a person** (`ResidentMenuRules`, `ResidentMenu`, `MainViewModel.ResidentMenu.cs`) is one and the same in chat, participants, nearby people, friends, the chat list (as a submenu) and all windows with people: new entries go into the
  rules, not into a list's own menu. It follows the state: add or remove a friend, block or unblock, no teleports to a friend who is offline, the map for a friend who shares it, freeze and eject where the land allows it. The menu of an avatar in the world has its own
  list (`WorldObjectContextMenu`). What turns the camera to something goes through `MainWindow.FrameInWorld`, as the world view has no camera before it is first shown.
- **The menu of a group** (`GroupMenuRules`, `GroupMenu`, `MainViewModel.GroupMenu.cs`) is likewise the same in the groups list, the chat list (as a submenu), profiles, search results and the conversation log.
- **What they wear** (menu of a person in the world or in the nearby list; `WornListWindow`, `MainViewModel.WornList.cs`): the objects a resident in view wears, where, and who made
  each. Clothing layers and HUDs of others are not sent. Event `worn-list`.
- **The transcript** (`Controls/ChatLines.cs`, used by `ChatTranscriptView`): one text layout per message, and only what is in view, with a screen more each way, is drawn. A message
  costs its own layout however long the chat is (one text block for all cost 190 ms of the UI thread per message at 590 messages, now about 10 ms with the request). Positions are a line and an
  offset in it (`ChatPlace`). Backgrounds are drawn before the selection and the text after it. For screen readers its name is the text of the last 200 messages.
- **Stretching** (`WorldViewport.Manipulator.cs`, `MainViewModel.TextureFit.cs`, `TextureFit`): "Stretch both sides" (ScaleUniform) holds the middle of the selection; "Stretch textures" (ScaleStretchTextures, on
  by default) changes the repeats of planar faces when on and of all others when off, for drags, the editor's Apply and every part of a linkset. Divergence: normal and specular maps keep their own repeats and are
  multiplied, where the official viewer sets them to those of the picture. `buildGrid` takes `stretchTextures` and `bothSides`. Event `texture-fit`.
- **World map** (`MapViewModel.Places.cs`, `MapWindow.Places.cs`): Find lists every region whose name begins so, and takes addresses; friends who are online and share their place; a landmark from the
  inventory; Show selection; Copy the address; Home; "Places I have been" (`MapShowVisited`, from the teleport history); how far and which way a point is (`MapDirection`); a menu and words under the
  pointer. What the status says about a chosen place outlasts the regions loaded around it. `mapMenu` {`regionX`, `regionY`, `pick`} gives the menu and the words of a point. Events `map-search`,
  `map-address`.
- **Snapshot to disk** (File menu, Ctrl+`; `SnapshotFiles`, `MainWindow.SnapshotToDisk.cs`): saves at once with the last choices of the snapshot window, which are kept (`Snapshot*` settings), in
  `Pictures/LibFopSLop` or a folder chosen in that window. The official one plays its animation and sound for everybody around (llviewerwindow.cpp:5251); here only the resident hears it. Event `snapshot`.
- **Find a setting** in Preferences (`PreferenceSearch`, `PreferencesWindow.Search.cs`): the entries are read from the pages themselves, so a new setting needs no list. An explanation in a `muted` text
  belongs to the control above it. Event `preference-search`.
- **Another theme at night** (`ViewerSettings.ThemeAt`, `App.FollowThemeClock`): ask `ViewerThemeManager.ThemeNow`, not `Settings.Theme`, for the theme in use. `automatic` with `themeClock` acts out a time.
  Event `theme`.
- **Keys in menus** are written by `MenuKeyText` through a style, in the names of `KeyChord`.
- **Earlier versions** of scripts and notecards (`TextVersionStore`, `TextComparison`, `TextVersionsWindow`; File menu of the script editor, a button for notecards): each save here keeps the text, and the one it
  replaced, in `text-versions` under the account folder (30 for each item, 500 items). Notecards with items inside are left out, since their text points to the items. Event `text-versions`.
- **Block for a while** (`TimedBlock`, `MainViewModel.TimedBlocks.cs`): an hour, a day or a week. The grid knows only lasting blocks; the viewer removes them when they are over, at the next sign-in at the latest,
  so another viewer shows them as lasting. `automatic` with `blockAgent`, `name`, `blockHours`, and `blocksAfterHours` to end those over by then. Event `timed-block`.
- **Shortcut to an account** (`StartArguments`, `AccountShortcut`): `--account "First Last"` signs in to a saved account, `--place` says where. Both are ignored on a line with a link, which a web page
  could have written. The sign-in page makes a desktop shortcut; `LIBFOPSLOP_VIEWER_TEST_DESKTOP` sends it elsewhere in tests. Events `start-arguments`, `shortcut`.
- **Accounts in the taskbar button's menu** (Preferences, off at first; `TaskbarMenu`, `MainWindow.Accounts.cs`): each saved account with a password is a line "Sign in as ..." that starts a viewer with
  `--account`. Windows keeps the menu, so it works while no viewer runs. A viewer with test settings writes it for the application `LibFopSLop.Test` instead. `taskbarMenu` (`enabled`, `accounts`).
- **One window for each account** (`SignedInAccount`): a viewer started with `--account` for an account that is signed in in another one brings that window to the front and ends, since a second
  sign-in would end the first session. A named event of the Windows session marks the account, with a hash for a name. The
  sign-in form says so first and signs in on the second press.
- **Side panels** (View menu; `MainWindow.SidePanels.cs`, `MainViewModel.SidePanels.cs`): each side of the main window can be hidden, and its width is remembered (at most 40 percent of the window). The
  "⋯" button chooses the buttons under the list of chats; settings keep only what differs from usual (`SideButtons`). A new button needs a row there and one in `MainWindow.axaml` with the same `Tag`.
  Events `side-panels`, `side-buttons`.
- **What came in while away** (`AwaySummary`, `MainViewModel.AwaySummary.cs`; Preferences, Privacy): one line in nearby chat on coming back. Lines of objects, quiet groups and own lines do not count.
  Event `away-summary`; try it with `away`, `hearChat` and `chatModeration` `say`.
- **Lists and views as text**: "Copy" at Nearby people (tabs between the columns; what RLV hides stays hidden), and "Copy all"/"Paste" in the camera path window (`CameraPathText`, places on the grid, one view a line).
- **Compare folders** (menu of a folder, or of two chosen ones; `FolderComparison`, `InventoryViewModel.Compare.cs`, `FolderCompareWindow`): what only one has, same name with other content, and what both have,
  with everything below; links count as what they lead to. Objects and scripts only look the same, as in `InventoryCopies`. Event `folder-compare`.
- **Empty folders** (Search tab, Tidy up; `inventorySearch` `deep:folders`): the topmost ones, each asked about at the grid before it is listed. Folders like `#RLV` at the top of the inventory are left out.
- **Outfit by chance** ("Surprise me" in Outfits, one of the shown; Avatar menu, a favourite if there are any): never an empty folder, which would undress. `quickActions` `randomOutfit`.
- **Saving data** (Preferences > Network; `SaveDataChoice`, `ConnectionCost`, `MainViewModel.SaveData.cs`, `WorldTextureAssetService.SavesData`): when Windows calls the connection metered (`INetworkCostManager`, asked every
  30 s), when the monthly limit is used up, or always. World textures come one step coarser and only their beginning is fetched, never the whole asset; HUDs stay sharp, and avatar bakes, meshes and sounds are not changed. What is
  loaded stays, and what is soft is fetched again when it ends. Event `save-data`; `saveData` (`choice`, `metered` pretends until null).
- **Data limit** (Preferences, Network; `DataLimit`, `MainViewModel.DataLimit.cs`): a line at 80 and at 100 percent, once each in a month. `quickActions` `dataUsedGigabytes` pretends an amount. Event `data-limit`.
- **Frame cap** (`WorldViewport.FrameCap.cs`, `FramePacer`): capped frames follow fixed times, so one that waits for the display does not push back the rest. While a capped frame waits, every other
  request for a frame (finished meshes, settings, the 250 ms watch) is left out; `frameLoop.framesLeftOut` counts them. `RequestNextFrameRendering` of the viewport hides the framework's; inside the
  frame loop call `base.`. The rate is the lowest of the user's cap, the battery's, `BackgroundFrameRate` (Preferences, 5 by default, official about 20: `llappviewer.cpp:1655`) while no window of the viewer
  is in front, and 5 while the main window is minimised. A film keeps its own rate. Viewers with diagnostics do not follow the focus, so measurements need no window in front; `quickActions` takes
  `watchForeground` (follow it) and `inBackground` (pretend). Event `foreground`.
- **My stations** (World menu, "♪" in the toolbar; `MainViewModel.Stations.cs`, `StationsWindow`): the user's own music addresses, played through the same guard as parcel music. A server of the same registered domain is followed without the
  question (`MusicStation.IsSameSite`), unless it goes from https to http; block rules still count.
- **Music that breaks off** (`Services/MusicPlayer.cs`): a station whose connection ends, or that sends nothing for 20 seconds, is tried again after 2, 5, 15, 30 and 60 seconds; a minute of music starts the
  count anew. Nothing is asked again for the same address, but block rules and new servers count as before. A file (an answer with a length) just ends.
- **Music keys** (`Services/MediaKeys.cs`, Preferences, Sound; on): play and pause, stop, next and previous (around My stations). Taken with `RegisterHotKey`, so they work behind other
  windows and reach the viewer alone, but only while its music plays or was paused with them.
- **Taskbar button** (Windows; Preferences, on; `Services/TaskbarButton.cs`, `MainWindow.Taskbar.cs`): the number of unread messages, "9+" above nine; under the preview all sound, Do Not Disturb and
  the music; the progress of a bulk upload (`MainViewModel.LongWorkProgress`). Counted are unread messages and those that came into the open chat while another window was in front
  (`ConversationViewModel.MissedCount`); nearby chat only when it mentions the user. Windows sends `TaskbarButtonCreated` when it (re)makes the button, and everything is set again then.
- **Messages in the corner of the screen** (Preferences, off at first because others may see the screen; `MainWindow.MessagePopups.cs`, `MessagePopupWindow`): instant messages, mentions and alert texts
  while another program is in front, with a box to answer and a button that opens the chat. One window per chat with its last three messages, up to three windows, 12 seconds; longer under the pointer
  and with an answer begun, which moves to the chat's own box when the viewer comes to the front. Never takes the keyboard. Not in Do Not Disturb, over a full-screen program or in a presentation
  (`SHQueryUserNotificationState`).
- **In front or not:** use `ForegroundWindow.Is(window)` and `IsOfThisProgram()`. Avalonia's `IsActive` is also true for a window that opened behind another program.
- **Last seen online** (`LastSeenLog`, `friends_seen.json` in the account's folder): when this viewer last saw a friend online; in the friends list and on the person card. The grid does not tell.
- **Notices of all groups** (Avatar menu, and the Groups panel; `AllNoticesViewModel`, `GroupNoticeBook`): one list, newest first, since the last sign-out, a day, a week or all.
  Asks for each group's list 0.3 s apart when it opens and on "Read again"; a text only when its notice is chosen. Groups that do not answer in 10 s are counted. Event `all-notices`.
- **Several groups at once** (`MainViewModel.SeveralGroups.cs`): notices, quiet chat, place in the profile and leaving for the selected groups. Event `groups`.
- **What is this ID?** (View menu, or an ID typed into the quick switcher; `MainViewModel.IdLookup.cs`, `IdLookupWindow`): looks in the inventory (item, folder, asset), at the objects around (the
  object, or those that use the texture, sound or shape), then asks the grid for a resident, a group and the first 64 bytes as each of ten asset types. The simulator does not
  answer at all for the name of nobody, so names get 5 seconds. RLV rules for names, inventory and textures apply. Event `id-lookup`.
- **Less motion** (View menu; `WorldViewport.LessMotion.cs`): `_sceneryTimeSeconds` is the clock of moving textures, water, sky and stars and stands still; no particles, no `llTargetOmega` spin,
  no cloud scroll, no wind in flexible objects. What travels, avatars, beams and markers go on with `_shaderTimeSeconds`. `lessMotion` (`enabled`); `frameLoop` has both clocks.
- **Text of scripts and notecards** (`SyntaxTextPresenter`, `SyntaxTextSource`): the presenter makes its layout anew for every move of the caret and about five times for a typed character. Its
  own text source finds a colour span by halving, and the shaped lines are kept in a `TextRunCache`, thrown away from the first line on that has another character or colour. With the
  framework's source and without the cache a character typed into a script of 64,000 took 800 ms, now under 25. `scriptLayout` compares the layout with one made anew.
- **Repeated lines of objects** (Preferences, Chat; `ChatMessage.TryJoin`): what an object says twice or more in a row on one day is one line with "(×3)" and the last time. Lines said in turn count too, from the third time on, when no more than 12 lines and 30 s apart and nobody else spoke between; the lines over the world count what they still show. The same sentence (24 characters or more) from several objects of one owner counts together, except one's own objects. The saved log has every
  line. Not for residents, not across the "New messages" mark, not while objects are translated.
- **Reading further up in a chat** (`ChatTranscriptView.Follow.cs`, `LinesBelow`; `llchathistory.cpp:1340-1375`): the transcript follows new lines only while its end is in view. Else it stays,
  also when the oldest lines go, and a button names how many came and from whom. Another button leads up to the "New messages" line when that is above the view. What you write goes to the end.
- **Instant messages the grid keeps** (`MainViewModel.GridHistory.cs`, `ConversationViewModel.Older.cs`; `llchatservicehistory.cpp`): "Show older messages" at the top of a chat with a resident
  reads the 100 messages before it, and the lines being read stay in place; a transcript may then hold up to 10,000. The Conversation log also lists the chats only the grid knows, from another
  computer for example ("from the grid"; these cannot be removed), and "Save from the grid…" writes a whole chat to a file. Deliberate difference: the official viewer copies every chat to the disk
  after the sign-in; here nothing is read before somebody asks.
- **Closing a conference** leaves it, after a question (ConfirmLeaveAdhoc), from the menu, the chat list and `/close`. A closed conference used to stay joined.
- **A friend's right to edit** (`ObjectController.RefreshObjectsOfAsync`): the chat says when a friend gives or takes it, and what may be done with their objects changes without a new sign-in.
- **Card of a person** (Preferences, Chat; `PersonCardTip`, `MainViewModel.PersonCards.cs`; the official `llinspectavatar.cpp`): the pointer resting on a name in the chat, a row of the chats, nearby people,
  friends or participants shows picture, age with the rez day, friend, distance, your lists, the beginning of the profile and your note. `views:PersonCardTip.AgentId` puts it on any row.
  Profiles are kept ten minutes. Not for names RLV hides.
- **Outfits** (Avatar menu, and "My Outfits" on yourself; `OutfitsWindow`, `OutfitsViewModel`): the saved outfits with picture, favourites first, and which
  one is worn. Wear, add, take off, save over the worn one or as new, rename, favourite, picture, show in inventory, delete (to Trash; the clothes stay).
  Closed by RLV `@showinv` like the inventory.
- **The inventory window follows outside changes** (`InventoryChanges`, `MainViewModel.Inventory.cs`, `InventoryViewModel.Follow.cs`): things given, taken,
  returned or deleted, outfits saved and folders renamed elsewhere show up within about a second. Changes are gathered for 0.7 s, then only the folders
  concerned are read again; rows that did not change stay the same objects (`CollectionSync`), so selection and scroll position hold. With the window
  closed, the cached folders are marked outdated and read when they are next opened.
- **Search age "Since I last signed out"** (inventory search): counts from the last time this account was signed in on this computer (`LastSignedOut`);
  without one, from this sign-in.
- **Undo and redo while building** act on the chosen parts alone while "Edit linked parts" is on.
- **Several copies** (Object window, Object tab; `MakeCopiesAsync`): up to 100, each a step further than the last. The next is asked for when the
  last has arrived, so a full parcel ends the row and the status says how many were made.
- **On this parcel** in Find objects: by the parcel bitmap, and follows the user to the next parcel.
- **Particles** (Preferences, World; `RenderMaxPartCount`): none, or up to 256 to 8192; part of graphics presets. With none, sources are kept but
  nothing is simulated or drawn.
- **Particles** (object menu, own objects; `ParticleScript.cs` in the library, `ParticleEditorViewModel.cs`, `MainViewModel.ParticlePreview.cs`):
  sets every `llParticleSystem` value with a preview that only this viewer shows, starts from templates, and writes a script named
  "Particle effect" into the object. It replaces only a script that starts with its own header. End particles runs an empty
  system once, since particles outlive the script, and then removes the script.
- **SOCKS 5 proxy** (Preferences, Network; `SocksRelay.cs`, `NetworkProxy.cs`, `llproxy.cpp`): the simulator traffic goes through the proxy from the
  next sign-in, and web requests too unless switched off. That is a deliberate difference: `HttpProxyType` is None by default.
  A proxy that fails stops the sign-in; the viewer never connects directly instead. Voice always goes directly, and links open
  in the web browser with its own settings. The proxy settings stay out of the settings file.
- **Snapshot window, timer**: "In 10 seconds" counts down on its button and then takes the picture.
- **Snapshot window, To inventory… and Email…** (`SnapshotSharing`, `MainViewModel.SnapshotSharing.cs`): a texture in the official sizes, squeezed or cut to shape, at the grid's price; an email through `SendPostcard`, whose address is neither saved nor written to
  diagnostics. Both leave the place out, or refuse the email, while RLV `@showloc` hides it.
- **How textures are compressed for upload** (`BulkUploadPlanner.EncodeTexture`): an eighth of their size as the official viewer does; without loss up to 128 × 128, for normal maps, and where that needs no more room.
- **Snapshot window**: a changed size or checkbox takes a new picture; Save and Copy use the one that is shown.
- **Start places** (`Services/StartPlaces.cs`, `llpanellogin.cpp:343`): Choose… on the sign-in form offers last, home, the favourite
  landmarks of the typed account and the last eight regions of its teleport history. The favourites are resolved 15 s after
  the sign-in into `start_places.json` in the account's folder, only for a remembered account; Forget deletes the file.
- **Unsaved changes** (`Views/UnsavedChanges.cs`): the gesture, fixed environment, day cycle and appearance editors and the group window
  (also for a notice that is not sent) ask before they close. Closing the viewer does not ask. The other environment editor does not open while the first one keeps its changes.
- **Nearby map layers** (`Services/LocalMapLayer.cs`, `MainViewModel.LocalMapLayers.cs`, `MainWindow.LocalMap.cs`, `MapTileView`): objects
  over 7.5 m and all of yours, parcel borders, the view cone, and a menu (north or camera at top, layers, tracking, the avatar
  under the pointer), after `LLNetMap`. Painted off the UI thread every 2 s, one 256 px image per connected region, and only while the map is on
  screen. Deliberate difference: north is at the top by default; the official `MiniMapRotate` is on.
- **Gestures window** (Ctrl+G, Avatar menu; `MainViewModel.GestureList.cs`, `GesturesWindow`): play, stop, activate, make, rename,
  delete. The editor sets the shortcut key, has the built-in animations by name and plays steps that are not saved yet. A gesture
  counts as playing until its animations end.
- **Only favourites** in the inventory search lists what has a star. Folders count once the folder around them was read.
- **Voices in a group call** (participants' menu, for a moderator who is in the call, `MainViewModel.VoiceModeration.cs`): stop or
  allow one person or everyone. "Everyone" includes the moderator. Whoever is stopped is told, and Speak lets go.
- **Away from keyboard** follows the official idle check: after the chosen time (2, 5, 10, 30 minutes or never) without a key,
  click, wheel, mouse movement, controller input or speech in any window (`IdleClock`), also with the viewer in front. Input
  ends it, but not in the first six seconds. Avatar > Away from keyboard sets it at once.
- **Preferences > Viewing** (`PreferencesViewModel.Viewing.cs`, `MainViewModel.Viewing.cs`): friends' names coloured, usernames,
  own tag and group titles in name tags; view angle (kept, also when Ctrl+8/9/0 changed it, but not under an RLV limit);
  mouselook speed, inverted mouse, own body in mouselook (the eye is then 0.18 m before the neck); holding Jump takes off.
- **Space on disk** (same page, `DiskSpace`): one limit for downloads and decoded textures, 9 GB as usual, shared 5:4. Textures
  are trimmed at once, downloads from the next sign-in. Measure lists every file, which took minutes with a full cache in
  `du`; it never runs by itself. Both leave 4 GB of the disk free (`DiskRoom`, asked at every look through the folder; at least
  128 MB each stay): `LIBFOPSLOP_LEAST_FREE_DISK_MB` pretends another reserve, event `disk-cache`. The shader programs
  (`GlProgramBinaryCache.Trim`, 3 minutes after the first is asked for) keep to 128 MB and 60 days without use. Test deletion only with `LIBFOPSLOP_ASSET_CACHE_DIR`, `LIBFOPSLOP_DECODED_TEXTURE_CACHE_DIR`
  and `LIBFOPSLOP_MESH_BLOCK_CACHE_DIR` set, or it empties the user's cache.
- **Sounds for messages** (Preferences > Sound, `MessageSounds`): the official PlaySound* settings for nine kinds of message, offer
  and call; one a second at most.
- **Pinned chats** (right-click a chat): below Nearby, per account, opened again at every sign-in, also after closing them.
- **A full region** (`MainViewModel.TeleportRetry.cs`): after "region is full" a strip offers "Keep trying": the same teleport every
  30 s for half an hour, until it works, fails for another reason, is stopped, or the user teleports elsewhere. The library
  repeats it (`TeleportClient.TryAgainAsync`, with the RLV check each time); one a script forced is not repeated.
- **Turn to someone** (Nearby and avatar menus "Turn towards"; Avatar menu, "Turn to the nearest person").
- **Restart everyone's animations** (Avatar menu): looping ones start at the same moment, on this screen only.
- **Delete Scripts…** (object menu, Scripts; all selected objects): asks first, as nothing goes to the Trash.
- **Select only copyable / locked objects**, next to the official selection filters.
- **Copy all / Paste all** in the object window: position, rotation and size as text.
- **Moderating a group chat:** "Stop text chat" / "Allow text chat" in the participants' menu, for whom the grid calls a
  moderator. The one who is muted sees a line and a disabled chat box (`ConversationViewModel.IsSilenced`).
- **An incoming group chat stays in the background.** It used to select itself, so the next line typed went to the group.
- **Text size** (Preferences > Appearance, `UiScale`, 0 = "As in Windows", `TextSizes`): all windows, menus and hints. In a window file a text size is
  always `{DynamicResource TextNN}`, never a number (`TextSizesTests`); text made in code uses `InSize(n)`. Fixed widths, heights and columns are
  written for 100 %: `RoomForText` enlarges them, `WindowPlacementKeeper` the windows, as far as the screen goes. Round pictures and colour fields keep
  their size. The side panels of the main window widen up to 30 % of it and scroll when too little height is left (`RoomyScroller`).
- **Live regions** (`AnnouncementService`, `LiveLines`): a text stays for 500 ms, and what arrives meanwhile follows as one text. Set nothing else in those
  two lines of the status bar, or a screen reader misses messages. A new status line needs `LiveSetting="Polite"`.
  Use `Text`, not runs, and no progress that counts up. `LiveRegions` makes the lines known to Windows, which Avalonia does only for what a client has read:
  a test client must not walk through the window before it listens. While the focus stays in a text box, `SayAside.Say` tells the chosen row, and
  `services:SayAside.FoundIn` how much a filter found.
- **Tabs** change with Ctrl+Page Down and Ctrl+Page Up in every window (`NextTab`). A button that needs a chosen row is disabled without one.
- **Announcements** are said in the window in use (`WindowVoice`), and not at all when one of its live lines has just got the same text. Give `Announce` the very
  text of the status line, or it is heard twice; and put a text in one live line of a window only. A window says the live lines it opens with, two at most. Write answers with `line.Show(text)`, which tells the same answer again after another press; what a clock refreshes keeps `line.Text =`. Settings that somebody may see and not change get `views:Facts.CanChange`, not `IsEnabled`, with `FactCheckBox`, `FactComboBox` and `FactRadioButton`; an id of a texture or material goes into its box with `AssetIds.Show`, never as `.Text`, and is read with `AssetIds.TryRead`; in a view model that is `AssetIdField`, and for an item `ShownAssetId.Text`; a value beside a label is a `FactText` with a name like "Position: 0, 0, 0" (other texts ignore the name).
- **Windows nobody here asked for** (`Interruption`): open them with `Interruption.Show`, and choose their first control with `BeginAt`, not in `Opened`:
  they must not take the keyboard from who is writing or walking. Before one that stops all else, wait for `UntilFreeAsync`.
- **Headings** come from the classes `heading` and `sectionTitle` (2) and `subheading` (3); the title of a window is set to 1 by hand.
- **Colours that go together** (`ReadableColors`, `ViewerThemeManager`): on `ViewerAccent` and `ViewerSuccessForeground` use `ViewerOnAccent` and
  `ViewerOnSuccess`, never white (`ReadableColorsTests`). Selected and unread rows, edges of fields, the own name and alert words are moved until they
  reach 4.5 to 1 (edges 3 to 1), whatever the user's palette says. A tile with a white letter comes from `ReadableColors.Tile` or `InitialBrushes`.
- **Reading chat with the keyboard** (`ChatTranscriptView.Reading.cs`): Tab stops at a frame (`SpokenFrame`) on the newest message, or once on the
  first new one; Up, Down, Page Up, Page Down, Home and End move it, Enter opens the menu of the message with its links first, Ctrl+C copies it. Two
  frames take turns, as a screen reader always reads a focus that moves, but not always a name that changes. `SpokenMessage` has the words: links by
  their names, suspicious ones with a warning. New lines do not scroll the message away that is read.
- **Links in a text** (`LinkText`): a text with links is a stop for Tab (not in the row of a list), Enter opens a menu with them.
- **Painted texts** (maps, graphs) take their size from `TextSizes.Painted`. Counts in sentences come from `Counted.Of`.
- **A title with buttons beside it** goes in a `TitleRowPanel`: with large text the buttons move below the title.
- **Lists that act on a double-click** set `services:EnterOpensRow.On="True"`. A KeyDown handler on a list never
  gets Enter, Space or the arrow keys, which rows and lists take first; `AddHandler(…, RoutingStrategies.Tunnel)` does. "Close" is never the default button where
  something can be typed.
- **First letters** go to a row in every list and tree (`TypeToFind`, `TypeAhead`), by what a screen reader says for it. A row whose `AccessibleName`
  begins with something else than its name has a `FindText`.
- **The focus** stays where it was when rows are removed or buttons disabled (`KeepPlace`). After a removal choose the next row with `ChooseNear`,
  unless choosing does something. Find the row of an event with `FindAncestorOfType<…>(includeSelf: true)`: with the keyboard the row is the source.
- **Questions** go over `DialogOwner`, the window in use: the focus goes back to the owner.
- **Questions are heard**: give the text to the control the window begins at with `SpokenQuestion.Explain`.
- **Names** for screen readers have the words that are shown in them, more may follow. Without `AutomationProperties.Name` the label is read.
- **Tab** goes through a `DockPanel` as it is read (`DockTabOrder`). Write the children of a `Grid` in the order of its rows and columns.
- **Number boxes** get their name, help and limits for the inner text box from `NumberBoxNames`; `AutomationProperties.Name` with the unit is enough.
- **Escape** closes every window but the main one and a chat window (`EscapeCloses`). A window that needs the key itself marks it handled.
- **Chat text size** (Preferences > Appearance, or Ctrl and the wheel over a transcript): the transcript and both chat boxes.
- **Nearby sounds** (View menu, `SoundJournal`, `MainViewModel.NearbySounds.cs`): what was heard, whose it is and how far
  away. "Silence this sound" goes by the sound, on this computer only, and stops a playing loop. Sound ids are not shown.
  The volume box turns one sound down to 75, 50, 25 or 10 percent instead (`SilencedSound.Percent`, 0 = silent; `WorldAudioEngine.SoundLevels`), which also lowers its claim to a channel.
- **Volume levels** (status bar, "Levels"): `panel_volume_pulldown.xml` without media, which this viewer does not play.
- **Times in Second Life time** (`Services/GridTimes.cs`; Preferences > Chat, on by default): "8pm SLT", "20:00-22:00 SLT" or "noon PST" in chat,
  notices and profiles is a link. Pointing at it tells the reader's own time, a click offers reminders (they are `/timer` timers) and copying.
  The day comes from the line, or else the text ("Saturday", "tomorrow", "28 Dec"), seen from when it was written (`LinkText.WrittenAt`). Several
  days, "27/12" or a text of unknown age: only the clock time, no reminder. "8 SLT" stays text. The library's link finder is unchanged; the match is a
  `GridTimeMatch` without an address. Notices in the group window have links now too.
- **Reconnecting** (`MainViewModel.Reconnect.cs`): after a lost connection "Reconnect" signs in again and keeps the
  transcript. With Preferences > Chat "Sign in again by itself" (off by default) it tries ten times, after 5 s to 5 min.
  Never by itself after signing out, after the grid ended the session, or when the grid's answer needs the user (wrong
  password, new terms). The credential is kept in memory only.
- **Questions at sign-in** (`SignInDialogue`, `SignInQuestionWindow`): authenticator code, new terms, critical message.
  The terms open in the web browser. "Remember this computer" keeps the grid's proof with Windows Data Protection, per
  account and only while the account is remembered. An automatic reconnect never asks; it stops and says why.
- **Far avatars in a crowd** (`MainViewModel.FarAvatars.cs`): the 24 nearest other avatars are drawn with what they wear, the rest as stand-in figures. Beyond the
  nearest 32 (kept until 40) nothing worn is loaded: no shapes, materials, textures or bakes. Particles and lights are. The order is
  looked at twice a second; an avatar that comes nearer is loaded then. Shapes load nearest first.
- **The 3D view out of sight** (Chat tab in front, or the window minimised; `MainWindow.WorldView.cs`, `MainViewModel.WorldRest.cs`):
  - The view lies in the panel `PART_KeptView` of the center tab control's template, not in its tab, because a tab control takes a hidden tab out of the window and the OpenGL context goes with it.
    Hidden, it keeps its context and draws nothing (`WorldViewport.IsHeld`) for 5 minutes; then it is taken out and its graphics memory is free. It is put in when the World tab is first opened.
  - Once it is out of the window and nothing was loaded for it for 5 minutes, the decoded textures go too (`MainViewModel.FreeUnseenWorldMemory`, `WorldScene.ReleaseUnseenTextures`), with the decoder's
    buffers, and a compaction gives the space back (`MemoryBudget.CollectSoon`). Avatar bakes and terrain materials stay. When the view is back the renderer asks for each texture it draws, and it comes from the
    disk cache. Measured in Ahern: 2.1 GB before, 0.9 GB after, the plaza complete 4 s after the World tab was opened.
  - 30 s after it went out of sight, or after arriving in another region with the chat in front, loading for it rests: `WorldTextureAssetService` and `WorldGeometryAssetService` start nothing queued
    (`SetPaused`), new objects wait in a set, and the demand scan, the texture repair and the avatar poses stop. Objects, sounds, voice, the map and the people list go on. When the view is back, what waited
    is asked for nearest first, 8 ms in each 100.
  - Diagnostics: action `worldRest` (`enabled` false keeps loading, to compare; `keepSeconds`) records `world-rest` and `world-view`; `/status` has it as `timers.worldRest`. A texture asked for
    with `GET /texture` waits too while it rests.
- **Text only** (`MainViewModel.TextOnly.cs`, the phone's start, not a setting of the desktop): there is no scene at all. Action `textOnly` (`value`) switches it, recorded as `text-only`;
  leaving it makes the scene from the objects the session knows. `/memory` `aux.worldViews` counts the 3D views alive. `MemoryBudget.CompactAfter` plans compactions, whatever they gain. Measurements: `docs/android-todo.md`, PH20.
- **Notification area** (Preferences > Chat, off by default, Windows, `MainWindow.NotificationArea.cs`): a minimised viewer
  is an icon there, with a dot while something is unread. The window is hidden with `ShowWindow`: `Window.Hide` would
  close the windows it owns.
- **Chats of another viewer** (`ChatLogImport`, `ChatLogImportWindow`; from "Search saved chat" and Preferences, Chat): copies the text files
  the official viewer, or one made from it, keeps for an account (found under the roaming folder, or where `InstantMessageLogPath` says;
  any other folder can be chosen) into our files, one a day in local time; theirs are in Second Life time. The rows of its
  `conversation.log` come along. A second run adds only what is new. Files are written by the one log writer, which may have them open.
  Event `chat-import`; driven with the `window` action.
- **Reading saved chats** (View > Read saved chats, and on the sign-in form; `ChatLogLibrary`, `SavedChatsWindow`): by person and by day, with all names a chat was saved under as one entry (`ChatLogNames.Key`).
  Before signing in only accounts remembered on this computer are offered; the search uses the same folder then. At most 20,000 lines of a day. Event `saved-chats`; driven with the `window` action.
- **Deleting saved chats** (the same window, Delete: a day, a chat, everything; `ChatLogService.DeleteAsync`; official `delete_transcripts`, `lllogchat.cpp:865`): files go through the log writer, which may have them open;
  what the menu asks about is listed anew first. Deleted chats leave `conversation.log` too. Preferences > Chat "Keep saved chats" deletes older days at sign-in (`KeepChatsDays`, only files named as the log names them).
  A chat's right-click menu has "Do not save this chat on this computer" (`UnsavedChats`, by account; nearby chat, people and groups), which holds for held-back messages of strangers as well. Neither setting is in the
  settings file for other computers. `savedChats` (`target`, `save`, `days`, `open`).
- **Saved chat search** (`ChatLogSearch`), **hidden objects** (`HiddenObject`, View > Hidden objects) and the **settings
  file** (`SettingsBackup`; account, password, window size, devices and folders are never written or read, nor what could do harm in a file from somebody else: the external editor, the translation service and its key, web address rules).

## RLV (RestrainedLove)

The official viewer has none; this is a deliberate addition, off by default (Preferences > Chat). The client
library enforces the restrictions (`docs/rlv.md` has the table), so a blocked action surfaces as an error line
in the transcript. The viewer adds: command lines hidden from nearby chat (`RlvShowCommands` shows them), the
local echo showing what was really sent, `/me` lines sent as chat instead of being read as a local command,
neutral names in nearby chat under `@shownames`, no name tags under `@shownametags`, `(Hidden)` region and
parcel names under `@showloc`, and refused inventory, world map, notecard, script, texture and edit windows.
Open parts are in `docs/rlv-todo.md`.

## Build, run, settings

```powershell
dotnet build LibFopSLop.Avalonia/LibFopSLop.Avalonia.csproj
dotnet run --project LibFopSLop.Avalonia/LibFopSLop.Avalonia.csproj
```

- .NET 11 SDK; Windows 10+ is primary (SAPI self-voicing, DXGI VRAM query, Win32 cursor recentering).
- Settings: `%LOCALAPPDATA%\LibFopSLop\viewer\settings.json` (camelCase; loader also accepts PascalCase). Two viewers may use it at once: a save
  writes only what this viewer changed into the file as it is then (`SettingsMerge`, `FileTurn`); each sees the other's changes after its next start.
  A new list of records needs its naming fields in `SettingsMerge.EntryNames` (a test says so). Event `settings` lists what was kept of the other.
  Try it live with `tools/start-live-viewer.ps1 -SharedSettings <file>` for both; `-SecondClientIndex` instead holds a second account for `signInAs`.
  `LIBFOPSLOP_VIEWER_TEST_SETTINGS=<path>` swaps in a throwaway file (deleted on exit).
- **Portable** (File > "Keep everything beside the program…"; `PortableData`): when a folder `LibFopSLop-data` lies beside the program, all of the above, the downloads and the mute list are kept in it
  instead of in `%LOCALAPPDATA%\LibFopSLop`. The menu entry makes the folder with a mark in it; the next start copies settings, chats and lists there (not what can be fetched again) and removes the mark.
  Moving or renaming the folder ends it. Use `PortableData.Root`, never `LocalApplicationData`, for anything new the viewer keeps. Diagnostics: `dataFolder` (`prepare`).
- Remembered passwords use DPAPI. Chat logs: `%LOCALAPPDATA%\LibFopSLop\viewer\<account>\logs`.
- Auto-login (Debug builds, or Release with diagnostics opted in; `ViewerTestHooks`): `LIBFOPSLOP_VIEWER_TEST_USER`, `_DIGEST` (base64 of the 16-byte legacy MD5
  digest, fed through `LoginCredential.FromDigest`; typing it into the login form double-hashes it and the
  grid answers `LoginRejected`), `_START`, plus `_SETTINGS`, `_THEME`, `_DISCONNECT`, `_NEIGHBOR_REGIONS`.
  Smoke accounts live DPAPI-protected in `%LOCALAPPDATA%\LibFopSLop\smoke-test.json`; never print or commit
  credentials or digests. `tools/start-live-viewer.ps1 -Start 'Ahern/128/128/30' -WaitConnected`
  launches a live viewer on diagnostics port 18767 and prints its pid (`-ClientIndex 1` for the peer
  account, `-SettingsJson` to preload preferences, `-LogOutput` for stdout/stderr in `agent-temp/`).
- Live testing happens in Ahern or Dore. Stop only processes you started, by PID.
- **Reading aloud** (`SelfVoicing`; View > Read messages aloud, or Preferences) says announcements with a voice of Windows. `SpokenText` makes them
  fit to hear: "link to example.com" for an address, no drawings made of signs, at most 400 characters, and no time of day. `SpeechQueue` keeps
  about 20 s of talk waiting at the usual speed; older lines are left out, and the voice says how many. Urgent ones go first and are never left out. Ctrl+Shift+M
  (View > Stop talking) silences it until the next message. Screen readers get the full text as before. Diagnostics: `readAloud` (`on` true|false, `stop:true`;
  answers with `isSpeaking`, `waiting`, `leftOut` and the `last` text).
- HUD-only World view (`WorldHudOnly`; Preferences > World > World view, View > HUD-only world view, or "3D world: Chat only" on the sign-in form) is for
  text-client use on weak machines and can be chosen before the World tab is ever opened. The tab (header "HUD")
  draws only the worn HUDs, their llSetText and HUD selection handles on the tab colour, capped at 30 fps.
  World, avatar and flexible mesh builds never start, there is no world camera (clicks pick HUDs only), and
  `QueueRenderAssets` skips geometry, textures and bakes for every object outside a HUD linkset; the demand scan,
  worn-geometry retry and avatar animation tick skip them too. Objects still stream into the scene. Turning it
  off queues the skipped assets; turning it on with the tab open re-attaches the viewport so its GL context
  (every world mesh and texture) is freed. Live in Dore (5.8k objects, 2026-12-19): from login 23 decoded
  textures instead of ~1500, 14 GPU textures (0.5 MB) instead of ~1100 (150-250 MB), 0.3 ms render, ~15% of
  one core and 0.7 GB working set against ~52% and 1.6 GB for the full world. In Ahern
  (14.5k objects, 2026-12-26, the Chat tab in front all the time): 0.82 GB against 2.09 GB, 15 s of processor time against 23 s in the
  first 45 s, then 3 to 4% of a core in both. A draw distance of 32 m saves nothing more: the region sends the same objects.

- **Files with what belongs to the user** go through `OwnFiles` (`Write`, `Append`, `Replace`): written beside the old file, flushed to the disk (about 3 ms) and put in its place, so a full disk or a power cut leaves no half file.
  What cannot be written with `Write` or `Append` is kept and tried again every 15 s, chat log lines too (`ChatLogWriter`, up to 16 million characters). A full disk is told at once, any other reason after 15 s, and once more when
  everything is saved; closing the viewer asks first (`MainViewModel.Saving.cs`). Use it for every new file of that kind. The caches just go without.

## Crash reports

Always on (no diagnostics port needed). `Services/CrashReporter.cs` writes a plain-text report made to be pasted
whole into a bug report or an assistant session; `Services/CrashReportScrubber.cs` cleans it.

- **Where:** `%LOCALAPPDATA%\LibFopSLop\viewer\crash-reports\crash-<UTC time>-<kind>.txt`, newest 20 kept,
  typically 250-400 lines. Help > Copy last crash report puts the newest on the clipboard, Help > Save a diagnostic
  report now writes and copies one without a failure (for a hang or a glitch), Help > Open crash reports folder.
  `GET /crash` returns `{directory, path, reports, text}`.
- **Kinds:** `fatal` (unhandled exception, the process ended; the next start says so in the status bar),
  `ui-thread` (an exception reached the dispatcher: a frame callback, an event handler; the viewer **keeps
  running** and the status bar says a report was saved) and `manual`. A repeat of a survived fault (same type and
  throw site) is counted in the breadcrumbs instead of written again; the fourth dispatcher exception within a
  minute, or `LIBFOPSLOP_CRASH_FATAL=1`, ends the process as before. Out of memory, stack overflow, access
  violation and type-load failures are never survived.
- **Contents:** summary (kind, time since start, thread, version with commit, runtime, OS), the exception chain
  with stacks (source paths from the project folder down), then sections `Session` (state, ready/closing flags,
  region and grid coordinates, neighbour links, region changes and time since the last, agent position, circuit
  health, look-at target), `Renderer` (graphics adapter, quality, lite mode, frame pacing), `Settings` (every
  switch and number that differs from a fresh install; text settings are left out whole), `Breadcrumbs` (session
  state, region transitions, Trace warnings, earlier reports), `Viewer activity` (every `DiagnosticsHub.Record`,
  also with the port off; message text only for the categories listed in `DiagnosticsHub.s_breadcrumbMessages`,
  whose wording is fixed, the category name alone for the rest), `Client events` (type names only, one line per
  type every 2 s with the count that followed, plus totals), `Earlier exceptions` (first chance, one entry per
  type and message shape with a count and the first stack; most are handled, and they show what else failed
  around the fault), `Unobserved task exceptions` and `System` (processors, memory, GC, thread pool, culture,
  `LIBFOPSLOP_` variables with switch-like values only).
- **Never in a report:** avatar or account name and agent id (registered with `CrashReporter.RegisterSensitive` at
  sign-in and when the display name arrives), the home directory, OS user and machine names, URL paths and
  queries (capability URLs are secrets; the host stays), IPv4 addresses, e-mail addresses, any UUID (numbered per
  report, `<uuid-3>`, so the same one still reads as the same), chat, IM, notecard, inventory or object names.
  Region names and positions are kept: a crossing fault cannot be reproduced without them.
- **Adding information:** `CrashReporter.Breadcrumb(category, text)` for a state change worth knowing before a
  fault (rare events only: the ring holds 256; anything that repeats while a region loads belongs in
  `DiagnosticsHub.Record`), `CrashReporter.AddSection(title, provider)` for a block read when the report is written.
  A provider runs on a helper thread while the failing thread waits (2 s for all sections), possibly with the UI
  thread dead: plain field reads, no styled properties, no locks the UI thread may hold, no user text. Never pass
  names or other user text to either; the scrubber only knows the identifiers it was given.
- **Checking it:** `crashTest kind=ui|frame|task|fatal` raises a test exception (`frame` throws once from the
  viewport's frame callback, the path a per-frame update takes; `fatal` ends the process), `crashReport` writes a
  manual report. `LibFopSLop.Avalonia.Tests/CrashReporterTests.cs` covers the scrubber and the report text.
- A report after a session is also the quickest list of what misbehaved quietly: the 2026-12-22 one from a few
  Ahern/Dore crossings showed the unretried seed request and the dropped material requests (protocol notes,
  "Region crossing: what waits for the new region").

## Diagnostics server

Opt-in and loopback-only (`127.0.0.1`); normal clients never open it.

- Enable: `LIBFOPSLOP_DIAGNOSTICS=1` (default port 46290, or give a port number),
  `LIBFOPSLOP_DIAGNOSTICS_PORT=<port>`, `LIBFOPSLOP_DIAGNOSTICS_TOKEN=...` (then `?token=`, `X-Diagnostics-Token`
  or bearer), `LIBFOPSLOP_DIAGNOSTICS_LOG=<file>` (appends JSON events).
- Source of truth: `Services/DiagnosticsServer.cs` — `RouteAsync` holds the GET routes, `HandleInputAsync`
  the `POST /input {"action":...}` dispatch (early-return blocks, then `switch (action)`). Read the handler
  for exact parameters. Unhandled route failures answer HTTP 500 `{error, type, code, httpStatus, detail, stack}`:
  `code`/`detail` come from `GridException` (code, server message) or `ObjectException` (code, detail), `stack`
  is the top `LibFopSLop.*` frames, which name the failing step of a chained action.
- `tools/sl.ps1` is the CLI: `status [dot.path]`, `get <endpoint> [path]`, `do <action> key=value ...`
  (values auto-typed; raw `{json}`/`[json]` allowed), `key key=W down=true`, `wait <path> <op> <value>`,
  `watch <path>`, `events [-Category x] [-Count n] [-Follow]`, `perf [-Seconds n] [-GpuTiming]`, `doctor`,
  `shot <file>`. Default port 18767 (live); `-Port 18766` for the fixture. Exit codes: 0 ok, 1 wait
  timeout/doctor failure, 2 request/usage error.

### GET endpoints

| Endpoint | What it answers |
| --- | --- |
| `/status` (`/`, `/health`) | Everything: `session.attachments` and `session.hudAttachments` (what is worn: `objectId`, `itemId`, `point`), `renderer.*` (frameTiming, stages, stagesAverage, gpuStages(Average), frameLoop, meshBuilds, drawStats, textureCache, loadTimeline, dynamicResolution, qualityResources), `runtime.window`, `timers`, `scene`, `camera`, movement, animations, objectCache. |
| `/events` (`/logs`) | Event ring (`?after=&category=&count=`). Categories include `trace` (Trace warnings/GL problems), `frame-hitch`, `pointer`, `context-menu`, `neighbor`, `environment`, `gesture`, `region` (entries, known objects queued again after a return), `connection` (login and circuit stages, capabilities granted, refreshed or refused with the missing names, why a connection failed), `inventory` (failed operations with their code and origin), `teleport`, `manipulator`, `asset-cache`, `avatar-texture`, `renderer`. |
| `/world`, `/objects`, `/object?id=\|localId=` | Scene summary; region object list (`owned=1`, `worn=1`, `observed=1`; observed rows also filter `click=Sit` and `near=x,y,z,r` (region-local, neighbours included) and report `clickAction`/`regionHandle`); one object's full wire + scene state (volume params, TextureEntry faces, glTF overrides, composed `faceMaterials`, skin). |
| `/nearby` | The Nearby list before its filter: id, name, distance, region handle, position; `coarse` rows have no full avatar update (beyond the draw distance or in a neighbouring region). |
| `/avatars` | `totals.pendingSeats` counts seated avatars hidden until their seat streams in. Render tier per avatar (`self/full/impostor/proxy/none`), `clouded`, `jelly`, `hidden`, `renderMode`, hover/`renderRoot`; `card` is the avatar's impostor card window (`centerOffset`, `halfExtent`, `bodyOffset`, lite `depth` planes, `forced`, body-joint height range); `worn=1` lists worn objects with composed face slots; `complexity=1` adds ARC-style costs and surface area. |
| `/animations`, `/animation?id=`, `/pose`, `/skeleton?id=`, `/overrides`, `/lookat`, `/animesh`, `/gestures` | Signaled vs played animation sets (`walkAdjust`: LLWalkAdjustMotion active/`walkSpeed`/`adjustedSpeed`; `idle`: procedural motion `flags`, `pixelArea`, `flyRoll`, `targetingDegrees`, torso/chest priorities claimed; `stand`: LLKeyframeStandMotion `standId`/`frame`/`solved`, per-foot `leftDrop`/`rightDrop` below the keyframe ankle, scene-frame `footPlane`; `fall`: standup `easeIn`/`tiltDegrees`), `.anm` header/constraints, blended sample, composed skeleton, joint overrides, LOOK_AT rows (`/lookat`: `sent` is the type our own effect carries now, rows carry `offset`), animesh states (per object: worn/owner, skin, `animated`/`paletteJoints`, signalled, loaded, loading and `missingAnimations`, `hasPlayback`, `paletteUpdates`, `riggedMembers` (linkset prims skinned by the control avatar), `constraintTranslation`/`constraintScale` (getNewConstraintFixups), `skinnedBounds` in control-skeleton space, and a worn root's `attachmentWorldPosition`; `paletteUpdates` stays 0 until `selectWorld` starts the animation tick), active gestures. |
| `/nativememory?top=` | Process commit attribution without external tools: committed private/mapped/image bytes, GC committed, Win32 heaps (`HeapSummary`), the remaining VirtualAlloc commit (on integrated GPUs mostly D3D resources), size buckets, the largest allocations, and a GL buffer census (`glBuffers`: every live buffer object sized on the render thread, `largest` with the field that holds it, `staticArenaSettling`/`remoteArenaSettling`, and `textures`: textures and render targets by what they are for; null when no frame renders within 5 s: `selectWorld` first). `/nativememory?blocks=1&top=` instead lists the blocks of the largest Win32 heap by size with the start of one of each; it stops the program for a moment. On Linux and Android `maps` instead: the memory of each mapping from `/proc/self/smaps`, by name and the largest. |
| `/batches`, `/cells`, `/frames?count=`, `/lights`, `/textures`, `/materials?feature=`, `/material?id=`, `/pbr?object=` | Built draw batches (`sort`, `kind`, `limit` up to 1024, `avatar=<id>` for one remote avatar's batches in draw order; `kind=terrain` keeps the terrain batches, whose rows add `terrainTextures` with each layer id's state `empty` (draws the fallback checker), `pending` (grey placeholder), `bound` or `arrayed`, and `terrainPbr`); static cell storage (`/cells?census=1`: triangles of the tessellated static objects by geometry kind and LOD instead; `/cells?stale=1`: what built cells hold that the scene no longer has, `stale`, and still objects within the draw distance that no built cell holds, `missing`; flexible ones are drawn elsewhere); per-frame timeline with every CPU stage; light/probe/shadow selection; texture residency and demand buckets (from the last completed LOD/demand pass; filters `preview=1`, `resident=1`, `bucket=N`, `inactive=1` for textures no active mesh draws, `users=1` adds up to three objects/faces using each returned texture; `totals` splits held scene bytes into GPU-resident, not-resident-but-drawn and not-resident-undrawn, the last by demand bucket); region-wide material discovery (pbr, normal, bump, blend, mask, exclusion, ...); raw glTF; per-face PBR base + override (`codec=1` gives the merged document). |
| `/pick?x=&y=`, `/hover`, `/hudpick`, `/hudmesh`, `/camera`, `/ui?name=\|id=`, `/chat` | Pick without selecting (per-mesh candidates, `pickStats`; x/y are viewport DIPs); tooltip target; HUD picks/mesh; camera state; Avalonia visual tree with bounds/text/focus (main window and its owned tool windows); open conversations and drafts. |
| `/rlv` | RLV state: `enabled`, `preference`, `restrictions` (behaviour, sender, args), `allows` (what the restrictions leave open, `heldInSeat`), `shown` (region text, `nameTags` all shown, `nameTagsPerAvatar` when RLV filters tags one by one), the last 50 `commands`, the last 20 `replies` sent on script channels (`channel`, `text`: query answers and notifications) `renderResolutionDivisor` (`@setdebug_renderresolutiondivisor`) `camera` (RLV `limits`, `fieldOfView`, `avatarDistance`, `focusPoint`, `mouselook`), `hideSelf`/`hideSelfHead` (`@showself`, `@showselfhead`), `hideNearby`/`nearbyListed`/`localMapVisible` (`@shownearby`, `@showminimap`) and `hoverText` (the `@showhovertext*` filter, null when none). |
| `/screenshot`, `/texture?id=`, `/sculptmap?localId=`, `/impostor?id=` | PNG framebuffer (physical pixels); decoded texture (loaded again through the texture service when the scene has released its pixels after the GPU upload); sculpt position map; one-avatar 256² impostor bake (`&card=1` returns the avatar's current card texture instead; a lite depth card's colour is premultiplied and its alpha is the transmittance). |
| `/snapshot?width=&height=&ui=&hud=&avatars=0&format=&quality=&panorama=` | File > Snapshot path: one offscreen frame at the given size (default window, max 7680 a side or the GL texture limit; GPU out-of-memory is an error), interface/HUD left out unless `ui=1`/`hud=1`, returned as png, jpeg or bmp; `panorama=<width>` (64-8192) returns a 360° picture instead; `snapshot` events carry `renderMs`/`encodeMs`. |
| `/environment`, `/parcel`, `/pathfinding`, `/inventory`, `/objectinventory?id=`, `/offers`, `/scriptprompts`, `/avatarxml`, `/effects` | Active EEP document and resolved sky (`?position=`); current parcel and `canBuild`; pathfinding rows; inventory folders; task inventory with `canOpen` and each item's base/owner/group/everyone/next-owner masks; pending offers; pending script dialogs/permissions; appearance XML dump; ViewerEffect rows. |
| `/memory`, `/allocations?seconds=&top=`, `/config` | Heap/working set; sampled allocation types/threads over a window; server config. |
| `/crash` | The newest crash report's text, its path and the names of the reports kept ("Crash reports" above). |

### Input actions (`POST /input`)

Toggles take `{"enabled":bool}` and report their state under `/status.renderer.*`; omitted fields keep
their value. Main groups:

- **Navigation/UI:** `selectWorld`, `selectChat`, `activateWindow`, `key` (offers the key to the `KeyBindings` first, then raises a real Avalonia key event, like the keyboard;
  `sourceId`/`sourceName` retarget), `window` (any open window: `type` (class name) and/or `title` pick the newest match,
  `menuShot` draws the open menu to a file; `set` `{control: value}` fills text boxes, checks, sliders and lists (`[0, 2]` chooses rows of a list by number), `click` a control or a list of them (a menu with entries opens or closes; `Button > Entry` picks from the menu a button opens), `hold` a button for `holdMs` with the space bar, `keyIn` a control (or `focused`, where the focus is) with `key` (a chord such as `Enter`) presses it there, with `letters` types them one by one and with `leave:true` takes the focus away, `scrollTo` a control, `clipboard` sets
  the system clipboard first, `waitMs`, `shot` (path) draws the window to a PNG even when covered, `close:true`; the reply lists
  the open windows and the target's named controls with label, value, enabled and shown, and for list rows `spoken`, what a screen reader hears, narrowed by `filter`), `uiFocus`, `composer`, `worldChat`, `openPay` (`id`, `name`, `resident`), `sampleInvitation` (`fee`; a group invitation nobody sent, to see the question: accepting or declining it is sent to the grid), `sendChat`, `say` (both speak in public nearby chat and are refused while other people are in the region, unless `public:true`; `conversationSend` with `target` sends an instant message), `hitTest`,
  `gamepad` (`lx`/`ly`/`rx`/`ry` in [-1, 1] with +y pushed up, `lt`/`rt` in [0, 1], `buttons` comma list, `durationMs`, `release`; injects through the real translation in the current mode (avatar, mouselook, cursor or flycam); the `gamepad` event carries mode, held controls, turn rates, mouse buttons, zoom/scroll amplitudes and the compiled `bindings` per mode; needs a connected session; simulated clicks only fire while the viewer is foreground), `gameControl` (read-only GameControlData snapshot: `regionEnabled` from the GameControlEnabled feature, `sent`, `nextPacket`, mode, canonical and semantic axes/buttons, `resendMs`; `send:true|false` sets the GameControlToServer preference; `game-control` events; the `gamepad` event also carries it), `gameControlBindings` (`settings` object in the GameControlSettings JSON shape with official action labels and `AXIS_*`/`BUTTON_*` names replaces the Game control preferences, `reset:true` restores defaults, `save:true` writes settings.json; `gamepad-bindings` events with the compiled tables), `preferences` (opens Preferences non-modally on `tab` (header text); `mode` picks the Game control page's mode index; `dataOutput:true` expands Data sent to scripts; `hideOnline`/`showInSearch` edit the Privacy page; `save:true` applies and closes, `close:true` closes; `preferences` events carry the Privacy page values, and `privacy` events the account reads and saves), `appearanceEditor` (`open:true` opens Edit Appearance, `type` selects the first worn wearable of that wearable type, `item` a worn item id; `param` + `value` sets one slider weight on the selected wearable with live preview; `name` sets the name box; `color` `#RRGGBB` sets the colour section's swatch; `male` true|false sets a shape's sex; `slot` + `texture` (UUID, `default`, `none`) sets a texture picker, `slot` + `invisible` true|false the alpha checkbox; `dump` (directory) writes each region the last preview composed as `<region>.png`; `create` (wearable type) creates, wears and selects a new default wearable; `section` (edit group, e.g. `shape_nose`) expands that section and moves the customize camera (the record carries `customizeCamera`, `cameraEye`, `cameraFocus` and each section's `EditGroup`/`IsExpanded`); `takeOff:true` removes the selected clothing from the outfit; `pickColor` (edit group of a colour section) opens the colour picker, then `pickerHex`, `pickerHsl` `[h,s,l]` in 0..1, `pickerPalette` (index 0-63), `pickerApplyNow` true|false, `pickerPipette` true|false (arms the world pick; follow with `press`/`release` on a prim), `pickerOk:true`/`pickerCancel:true` drive it; `texturePipette` (slot) makes the next world click set that slot's texture; `pipetteArmed` and "Pipette pick." events report the pick (the record carries `colorPicker` hex/HSL/applyNow/changed); `type` without `open` reselects; `save:true`, `saveAs:true` and `revert:true` press the buttons (saves finish asynchronously, so read `Status` on a later call); `close:true` closes and ends editing, which rebakes after a save; `hint` (param id) + `weight` (+ `file` PNG path; `hintTextures` true also writes a texture hint's recomposed regions as `<file>.region<N>.png`; `hintJoint` aims the camera at another joint) renders that slider thumbnail now and reports `hint` (rendered, milliseconds); `hintStep` (param id) + `max` true|false clicks a less/more hint; `appearance-editor` events carry the worn list with permissions and asset ids, the sections, dirty/pending state, `paramWeight` for `param`, the last `preview` pass timings, `composeCache` hits/seeds/full counters, and the hint state: `hintRows` (open-section rows with hints and whether each end has rendered), `hintPasses`, `hintsPosed`, `hintTickVisits`, `hintQueue` (waiting, posed), `hintsRendered`, `lastHintMs`, `lastHintMapMs`, `lastHintReadbackFrames`, `hintMaps` (maps, over 2 ms, slowest), `hintMorphsApplied`, `hintBufferCopies`, `hintBody` (last morph hint's overlay body vertices and material slots), `hintTexturesUploaded`, `hintTextureBinds` and `hintOverrideBatches`), `localTexture` (`add` file path, `remove` world/tracking id, `check` runs one heartbeat, `probe:true` self-cleaning live check; `local-texture`/`local-texture-probe` events), `emojiComplete` (`target` chat|world, `text` sets the box with the caret at the end, `key` down/up/left/right/home/end/pageup/pagedown/enter/escape; `emoji-complete` events), `inventoryMulti` (inventory multi-selection: `createProbes` n makes throwaway notecards in Notecards; `select:true` makes them the tree's selection set; `findClothing` n lists unworn Clothing-folder items as `candidates`; `selectItems` [ids] reveals and selects those items; `createProbeFolder:true` makes a plain drop-probe folder in Notecards; `filter` sets the tree filter; `selectProbeFolder:true` selects that folder; `rowBounds:true` reports screen points (physical pixels) of the probe and probe-folder rows for real-mouse drags (`agent-temp`-style SetCursorPos/mouse_event helpers); `pasteFolder` id or `probe` selects a paste destination before the command; `dropInto` (folder id or `cof`) drops the selection set on that folder through the drag rules (COF drops wear; the record adds `dropTried`/`dropEffect`); `command` wear|add|takeOff|copy|cut|paste|trash|purgeSelected runs that set command and waits for it (`autoConfirm:true` answers its confirmation with yes); `parentReadBack:true` reports each probe's parent and the probe folder's parent and item count; `purgeNamedProbes:true` purges every Notecards item named like a probe (pasted copies) and trashes then purges leftover drop-probe folders; `favorite` true|false runs the set favourite command; `thumbnailFile` uploads one thumbnail for the set's targets; `readBack:true` reports each probe's thumbnail and favourite; `purge:true` purges the probes; `inventory-multi` events carry the set size, summary, command availability and target counts), `openLibrary` (opens the first Library item of `assetType` from a folder whose name contains `folder`: something to read that may not be changed; `open-library` event), `inventoryMenu` (inventory context menu: `id` selects a personal item, `folder:true` for a folder, or `items` [ids] selects a set; `invoke` (header, "Parent/Child" for a submenu entry) runs that entry as a click would and waits up to 90 s for its command, `autoConfirm:true` answering any confirmation, `promptText` any name prompt and `savePath` the texture save picker (a file for Save as…, a folder for Save selected as…), `fromFolderWindow:true` builds the menu a separate single-folder window shows (adds Show in Main Panel); `inventory-menu` events carry every header (" (disabled)" when greyed), the invoked entry, the inventory status, the selected row with its id and parent, the worn names, the last Copy outfit list text and `wornAttachment` (the worn root found for the row, with its object flags); item actions record `inventory-item-action` and Play Locally records `local-animation` started/stopped/finished), `notifications` (`open`/`close` the notification well; `tab` 0-3 selects System, Transactions, Invitations or Group; `inject` `system` (`message`, `caution`), `payment` (`received`, `amount`, `type`, `description`, `failed`; official wording), `invitation` (`fee`) or `notice` (`attachment`) adds a sample row, `offer` (`block`, `message`) opens a sample offer toast whose answer lands in `lastOfferChoice`; `expand`/`remove` take a row index on the current tab; `deleteAll`/`collapseAll`; `toastClose` (index) closes an open offer toast unanswered (it moves to the System list), `toastAnswer` (index) and `offerAnswer` (row index on the current tab) answer with `choice` accept|decline|block; `startupToast:true` shows the startup toast; `notifications` events carry the tab titles, menu title, every row (`IsOffer` marks waiting offers), the open `toasts` and `startupToast`; real payments record `notification-payment`; `notification-store` events report the restore count, the file path and the startup toast check), `inventoryFolderView` (single-folder inventory: `open:true` opens the inventory; `multi` 0-2, `single` and `findOriginalWindow` booleans set the three folder settings; `item` (id, `folder:true`) selects a tree row; `mode` single|multi or `toggle:true` press the view-mode button; `window` (index) targets an open single-folder window, otherwise the main window's single-folder view; `navigate` (folder id), `back`, `forward`, `up` move it; `selectRow` (row id) selects a row in it; `doubleClick` (row id) double-clicks a row with the current settings (a folder id in the tree when the main window is multi-folder); `openWindow` (folder id) opens or focuses a window; `findOriginal:true` runs Find original on the selected link; `closeWindows:true`; `viewMode` list|gallery|combination sets the target view's mode; `selectName` selects the first row of the shown folder with that name (a gallery tile when it is one, scrolled into view), `activate:true` then opens it; waits 400 ms unless `noWait`; `inventory-folder-view` events carry the mode, `uiSettleMs` (the request through layout and the next render), each view's folder/path/rows/first 40 names/selection/back-forward stacks, its `viewMode`, `ShowsList`/`ShowsGallery`, `listRows`, `tiles`, `tileNames`, `tilesOnScreen` (tiles in realized rows), `thumbnailsShown`, `thumbnailLoads`, `galleryColumns`, `galleryRows` and `selectedTiles`, the shared selection and the settings), `inventoryFavorite` (`open:true` opens the inventory; `createProbe:true` makes a throwaway notecard in Notecards and selects it; `item` (id, `folder:true`) selects a row; `favorite` true|false runs Add to / Remove from Favorites on the selection; `collapse:true` collapses its folder; `useStar`/`hollowStar`/`colorText` booleans and `attachBehavior` 0|1 set Inventory settings; `openSettings:true` opens that window; `purge:true` trashes and purges the probe; `inventory-favorite-state` events carry the row's favourite/mark/highlight, add/remove availability and the parent's `hasFavorites`/mark; `inventory-favorite` events record each change), `buildGrid` (`resolution`, `drawSize`, `opacity` numbers, `subUnit` bool and `mode` world|local|reference set the saved grid options; `useSelection:true` runs Use selection for grid; `openOptions`/`closeOptions` show or close Grid Options; drive a drag with `manipulator` (`snap:true`, `forceDrag:true`) and `press`/`move`/`release` on the projected axes, then read the `build-grid` event: frame origin/rotation/scale, reference box, drag axis/plane/delta, pivot, `snapInRegime`, `snapSubdivisions`, ruler offset axis/metres, manipulator vertex count and ruler labels; rotate drags add `rotateSnapRegime`, `rotateDegrees`, `ringRadiusMeters`, `rotateEdgeOn` and `rotateSnapPlane` (edge-on rings: 1 the +axis snap plane, 2 the -axis plane) (press a ring sample from `manipulator` `Rings`, which can coincide where rings cross, and move past twice the ring radius to snap; labels carry the compass ticks); stretch drags add `stretchSnapRegime` (0 free, 1/2 corner rows, 3 face), `stretchSnappedMeters` (distance from the scale centre), `stretchUnits` and `stretchOffsetMeters` (the off-line distance that starts snapping); a worn-attachment anchor adds `anchorAttachmentFrame` (its attachment point's posed position/rotation, which is also the World-mode grid frame) and every record carries `gridOrigin`; a HUD selection edits in the HUD camera: `manipulator` reports `Hud`, `HudZoom`/`HudTargetZoom` and `GridScale` (the World grid is capped at 0.5), its projected axes, rings, corners and faces are HUD screen points, and `wheel` zooms the HUD (0.1-1, reset when the selection stops being HUD) instead of the camera), `scriptEditor` (script editor: `createProbe:true` creates a root-folder script and opens it, `caret` n moves the caret (focusing the text), `insert` text inserts at the caret as the Insert list does; the record adds `keywords` (luau, origin Region|Bundled, count), `keywordHelp`, `highlightSpanCount` and the first 40 `highlightSpans`; `item` (+`name`) opens a personal script, `object` (+`objectName`, `objectItem`) opens a script inside an object through the contents window (`createObjectScript:true` adds a script first); `target` (mono/lsl2/...) picks the compile target, `running` (bool) toggles Running and `reset:true` resets a script inside an object; `text` sets the text; `search`/`replace` fill the Search / Replace bar (opening it), `caseInsensitive` sets the box, `find` n runs Search n times, `replaceNext:true` runs Replace, `replaceAll:true` Replace All; `gotoLine` n runs Go to line with Enter; `selectError` (index, -1 clears) selects an error row; `save:true` saves and waits for the compile; `close:true` closes; `purge:true` closes and purges the probe; `purgeStaleProbes:true` purges probe scripts an earlier run left in the inventory root (`script-editor-probes` event); `keys` (array) plays input steps on the text box like a keyboard (`"type:abc"` raises one TextInput per character, otherwise a chord such as `"Enter"`, `"Ctrl+D"`, `"Shift+Tab"`, `"Alt+Up"`, `"Ctrl+/"`); `command` runs a code command by name (complete, signature, definition, bracket, comment, indent, outdent, duplicate, deleteLine, moveUp, moveDown, selectLine, lineBelow, lineAbove, zoomIn, zoomOut, zoomReset); `hoverAt` n shows the hover help for the name at offset n (`hoverShown`); `paste` text pastes with the re-indent rules; `renameTo` (+`renameAt` offset, default the caret) renames a name (`renamed`); `findPrevious` n runs Shift+F3 n times; `template` title applies a starter script (`templateApplied`); `external:true` opens the script in the program from the settings (`openedExternally`, `externalFile`; event `external-editor`), `writeDraft` writes the draft now, `closeKeepDraft` closes keeping it (as a crash would), `restoreDraft` / `discardDraft` answer the kept-changes bar; `problemHoverAt` n shows the error / bracket hover; `tryClose` closes like the title bar and answers the Save changes? prompt with Cancel (`closeAttempt`: prompted, title, stillOpen); the record adds `dirty`, `pendingDraft`, `helpUrl` (what F1 opens) and each error's `Help`, and `assist` adds `quickFix`, `templates`, `snippets`; `close` / `purge` never prompt; the record's `assist` carries the code-assist state (language, completion open/items/selected/detail, signature text with the current argument in [brackets], hover text, bracket pair, word occurrences, error squiggle ranges, warning (bracket problem) offsets, search match offsets, gutter error/warning lines, rename box open, gutter visibility/width/lines/caret line, font size, outline); `script-editor` events carry status, `objectId`, `title`, `live`, `running`, `compileTarget`/`compileTargets`, `errors` (text, 0-based line/column), `selectedError`, `compileStatus`, `cursorText`, caret line/column, selection, the search results and the text up to 2000 characters), `notecardEmbedded` (embedded notecard items: `createProbe:true` makes a probe folder with a landmark, a notecard and a carrier notecard embedding both, and opens the carrier; `item` (+`name`) opens a personal notecard; `appendText` appends to the editor text; `keys` plays keys such as `Ctrl+S`; `copy` (row index) copies that item into its type's default folder and waits for it in AIS; `open` (row index) opens it as the editor would, answering the copy dialog with Copy; `save:true` saves and waits; `trackCopy` (item id) adds an item to the cleanup list; `cleanup:true` closes the editor, purges tracked copies and trashes the probe folder; `notecard-embedded` events record each open/copy and a `state` row with status, rows (name, type, char index, item/asset ids, open action), the display text and `storedEmbeddedChars`), `remoteParcel` (`region` name + `x`,`y`,`z`, optional `regionId`: RemoteParcelRequest then ParcelInfoRequest; `remote-parcel` events carry the handle, parcel id and name, or the error), `itemThumbnail` (`createProbe:true` makes a root-folder notecard to work on; `item` (id, `folder:true` for folders) selects a target; `file` (local image path), `texture` (asset id), `paste` (clipboard text), `snapshot:true` (256 x 256 view capture through the snapshot window) and `remove:true` run the change-thumbnail actions and wait; `readBack:true` fetches the item's thumbnail from the grid; `purge:true` trashes and purges the probe; `item-thumbnail` events), `defaultPermissions` (`open:true` opens World > Set default permissions; `set` `{Category:{nextOwnerCopy,nextOwnerModify,nextOwnerTransfer,shareWithGroup,everyoneCopy}}` edits the open window's rows; `reset:true` restores the official defaults; `ok:true` saves and sends the Objects row to AgentPreferences; `probe:true` creates a root-folder notecard with the Notecards row, reads its masks back and purges it (`default-permissions-probe` event with `passed`); `default-permissions` events list saved and edited masks per category), `gestureComplete` (`target` chat|world, `text` sets the whole line (a '/prefix' lists matching active gesture triggers), `key` up/down/tab/enter/escape (enter fills in the trigger but does not send; inject a real Enter with `key` + `sourceId:"Composer"` to send); `gesture-complete` events with open/count/total/first/text), `emojiPicker` (`target` chat|world opens the picker for that composer, `search`, `pick:"first"`, `keepOpen`,
  `close`; `emoji-picker` events carry the filter, match/row/tab counts, usage counts and both composer texts).
- **Chat links:** `chatLinks` (`text` describes the links found in that text with their current labels, query,
  tooltip, underline and id; `rows` (default 20) reports the selected conversation's links and `renderedLinks`;
  `open` (text or URL) clicks its first link and returns the action taken (`place`, `teleport`,
  `teleport-cancelled`, `map`, `profile`, `blocked`, `unsupported`, `web`, `balance`, `help`, ...), with `confirm`
  true|false answering the teleport question and `trusted:true` clicking as trusted text (default untrusted, like
  chat); `menu` lists the first link's context-menu headers and `pick` clicks the entry that begins so; `windows:true` lists every `LinkText` block in the open
  windows (window, trust, text start, links); `hover` (part of an address, "" ends it) opens the hover of the last
  transcript link with that address and reports `hovering`; described links carry `official`, `warnings`, `badge` and
  `hover`; `mentionSound` true|false sets PlaySoundChatMention for the session. The
  result also carries `keyboardMode`, `uiSoundsPlayed` and each conversation's `unread` and `unreadMention`). Events:
  category `chat-link`; mention sounds record `audio` "UI sound." with reason `chatMention`.
- **Loaded for nothing:** `idleTextures` (`examples`) answers `census`: textures asked for that no built mesh uses, by likeliest user; `shapeless` (objects without
  their shape, by wearer, with what became of the request); `dressed` (per near avatar its textures and how many are missing); `particles` (nearest
  emitters and whether their picture is loaded).
- **Trash:** `trash` answers what Trash holds, folders within it included, as far as it was read (`limit`: warn from this many on instead of 5,000,
  0 = the usual; `check`: look now instead of five seconds after the last change). The warning records `inventory`.
- **Events, sounds, chat size:** `eventReminders` (`test` name with `inSeconds` adds one here only), `nearbySounds` (`volume` sound id with `percent`, `open`,
  `silence` or `hear` sound id, `forget`), `volumeLevels` (`open`, `shot` path once open, `level` label with `percent` or
  `muted`), `transcriptWheel` (`delta`, `ctrl`), `transcript` (`to` an offset, -1 the end; `point` a text with `clicks` or `dragTo`; `sender` rests on the name of a line;
  returns offset, what is below, layouts made, selection), `personCard` (`id`, `open`; the card on a row, ask twice), `personMenu` (`id`, `name`, `invoke: "Entry"` or `"Submenu/Entry"`; the entries of a person's menu),
  `uiStalls` (`watch`, `atLeastMs`, `clear`, `note`; times in which the UI thread answered nothing, with GC and JIT in them), `scriptLayout`,
  `messageMenu` (`text`, `choose`: the right-click menu of the last message with that text; or `click`: a word of the drawn line, such as `Send`). Events: `event-reminder`, `nearby-sound`.
- **Accounts, inventory search, land, quiet groups:** `loginForm` (`account` index, `forget:true`; names only, never a
  password), `inventorySearch` (`text`, `kind`, `age`, `order` by index, `trash`, `reveal` row,
  `deep` `text`, `landmarks`, `links`, `copies` or `report`; `inventory-search` event with
  the rows and milliseconds), `landHoldings` (`land-holdings` event), `groupQuiet` (`group`, `quiet`, `seconds` for a while; returns the setting, the
  selected chat and every chat with its unread count).
- **Chat without sending:** `hearChat` (`text`, `kind` normal/whisper/shout, `id`, `name`, `object`) acts out nearby chat on this computer only. `hearQuestion` (`object`, `owner`, `count` up to 20, `permissions` as names with commas between) does it for objects that ask for
  permissions; use the fixture, as the grid knows nothing of them and an answer fails there.
  `hearNotice` (`group` = its id, `subject`, `text`, `name` = the sender) does it for a group notice. `nameTags`
  takes `distance`. Event: `open-chats`.
- **What only the app around the viewer can do:** `app` (`name`, `value`) calls `DiagnosticsServer.AppAction`. The phone app has
  `notificationLines` (what the notification of a chat shows), `notificationReply` and `notificationRead`, with `value` = the chat's
  id and, after a space, the text: they give the app the intent Android sends when a notification is answered.
  `frameHints` with `value` on or off: whether Android is told what frames take, or a number for the share of a frame's time it is told (PH86); it answers with `targetShare`, `reports`, `target` and `hasSession`. `pictureTimes` with `value` on or off: whether Android is told when to show each picture (PH87); it answers with the screen's `refreshMs`, `late` pictures and `slackMs`. Events
  `phone-notification`, `phone-banner`, `phone-voice`, `voice-route`.
- **Inventory events:** `inventory-follow` (folders `changed`, `read`, and `listChanges` rows added, moved, renamed or removed), `outfits` (each action of the
  Outfits window). `window` picks from its More menu with `More for the selected outfit > _Rename…`.
- **Region alerts and ratings:** `regionAlert` (`message`, `name`, `parameters`, `modal`) makes up an alert on this computer. `contentRating` reads the
  preference, and with `set` (Pg, Mature, Adult) saves it on the grid: put it back. A refused `teleportRegion(ByName)` answers with `alertId` and
  `alertParameters`. Events: `content-rating`, `alert` (those not shown), `blocks` (unblocked by itself), `gestures` (not loaded).
- **Animation files, faces, uploads:** `animationFile` (`path`; opens the window, `refused` has the reason if not), `expression` (`name` such as `express_smile`,
  optional `id` of an avatar; here only; `builds` counts heads built with a face), `selectionDetail` (optional `index` 0 by distance, 1 high to 4 lowest; reply `meshes` with level and triangles of the selected ones), `nameCache` (optional `id`; how many names are known, and when that one was heard), `uploadFile` (`path`; chooses it in the open "Upload asset" window, uploads
  nothing). Events: `animation-file`, `avatar-expression`.
- **Materials, mute file, inventory windows:** `materialFile` (`path`; opens the window, `refused` has the reason if not), `clock` (`shift` in seconds: the clock of this computer seems off by that; `set`: as if Windows said that it was set), `changeAddress` (`reopen`: the regions hear from another port, `look`: this computer finds that it has another address), `circuitHealth`, `signInTrouble` (what the next sign-ins meet, nothing of a failed one is sent: `kind` NoSuchAddress, Stranger, Date, Silence, Unavailable or Page; `internet` NoNetwork, NoInternet, Internet or Unknown; `blockUdp`; what is left out is as usual, so call it without anything to end it), `diskFull` (`seconds`, at most 3600, 0 ends it: this viewer's writes fail as on a full disk; without `seconds` it only lists what is not saved), `networkOutage` (`seconds`, at most 600, 0 ends it: this viewer alone loses its network, packets and new web requests fail as without Wi-Fi; `connection-silence` events tell when the strip came and went), `packetLoss` (`percent`, 0 to 90: this viewer alone loses that part of its packets at random, each way; web requests are not concerned; answers `dropped` and the circuit's `health`; `LIBFOPSLOP_PACKET_LOSS_PERCENT` sets it from the start, for sign-in), `signInAs` (`second`, `start`: after `logout`, signs in the first or the second test account of `tools/start-live-viewer.ps1 -SecondClientIndex`, to test a change of accounts in one run; an `account` event tells how many chats were closed), `webFaults` (`percent`, 0 to 100, `only`: a capability name, `reset`: that part of the web requests fails without being sent, by turns with 503 and with a broken connection; signing in is left alone; answers the requests and failures by capability, `retries` and `recovered`; `LIBFOPSLOP_WEB_FAULT_PERCENT` sets it from the start, and names are known only for regions entered while it is above 0), `capsLock` (`on`: pretends the key for the hint in the sign-in form, without `on` the real one counts; answers `shown`), `muteFile` (`save` or `add`: path, in the
  open Mute list window; adding asks in a `ConfirmWindow`), `inventoryWindows` (`another`; `drop` item, `to` folder, `from`, `on`: window numbers; `watch`: a
  folder to list in each). Events: `material-file`, `mutes`, `inventory-follow`.
- **Ages, dropped files:** `accountAge` (lists the ages known; `id` with `since`, a date, makes one up on this computer), `dropFiles` (`paths`, `x`, `y` in the main
  window; takes the toolkit's own route). Events: `account-age`, `simulator-version`, `edit-camera`, `file-drop`.
- **Messages from while signed out:** event category `offline-message` (dialog, `FromGroup`, transaction and asset ids, bucket as hex; never the text).
  For a test the other account has to sign out properly (`window` `type=MainWindow` `close=true`) and be gone for a minute: after a killed process the grid
  counts it as online and the message is lost.
- **Saving inventory, buying, restarts:** `inventoryMenu` with `invoke` "Save on this computer…" and `savePath` opens the window, whose button then saves there (event
  `inventory-save`); `openBuy` (`id`, `name`) opens the buy window and buys nothing (event `buy`); `regionRestart` also starts the way home (event `region-restart`).
- **Small commands, more:** `quickActions` takes `holdStill` (true or false), `friendList` (a path) and `chat` (a path, for "Save this chat…"); events `hold-still`, `friend-list` and `drafts`.
- **Another region:** `teleport` stays within the region; `teleportHistory` with `region`, `x`, `y`, `z` goes to any region.
- **Tooltips and menus of buttons:** `window` lists a control's `tip`, lines that announce themselves (errors) and the selected row by its accessible name; `click` with "Button > Entry" needs a button that owns its menu (the access key mark `_` may be left out).
- **Expanders:** `window` `click` on one opens or closes it.
- **Textures, search, chats:** `reloadTextures` (`id`; event `texture-reload`), `markAllRead`, `inventorySearch` takes `field` (0 name, 1 maker, 2 id),
  `rights` (0-5) and `save`/`use`/`forget` (a name). Event: `quick-switch`. Menu entries with a command are reported and
  clicked by what the command allows now, whether or not their menu was ever opened.
- **Dragging over windows:** `panelDrop` (`items`, `folder`, or `contents`: names of items in the open contents window; `window` type, `person`/`control`/`x`,`y`; `drop`) sends a drag through Avalonia's own drag
  device (`DragProbe`), so routing is the real one. Events: `panel-drop`, `outfit-undo`, `data-use`. `statistics` also reports `dataUsed`; `rosterFilter`
  takes `tell` (list name, empty for all).
- **Floods, filters, grid status:** `flood` (`kind` ObjectChat or Request, `count` (one Request is a dialog with twelve buttons), optional `owner`, `object` and `text`; made-up chat
  or dialogs on this computer only, returns the lines shown; never test this with real messages), `rosterFilter` (`friends`, `groups` texts, `show` a list,
  `putOn`/`takeOff` a list with `id`, `rename` with `to`, `delete`; returns the names shown and the lists), `gridStatus` (opens the window),
  `sampleQuestion` (`kind` pay, payObject, code, terms, disconnected or permission, `dialog`; opens that question with made-up contents, the answer goes nowhere). Events: `flood`, `friend-presence`, `grid-status`.
- **Objects in a file:** `blueprint` (`save` path with `ids`; `open` path shows the window; `build` path with `x`, `y`, `z`
  builds there and returns the roots). Event: `blueprint`. Delete the objects afterwards.
- **Full region, turning, animations in step:** `teleportRetry` (`actOut` a region name makes up the refusal; `start:true` with
  `seconds` really repeats the last teleport asked for; `stop:true`), `turnToward` (`id` or `heading` in degrees, else the nearest person), `tryModel` (`id`, `name`, `path`; then `window` with `LocalModelWindow`; event `local-model`),
  `syncAnimations`. Events: `teleport-retry`, `turn-toward`, `avatar-animation`.
- **Chat windows, small commands:** `chatWindow` (`id`, none for Nearby; then `window` with type `ChatWindow`), `quickActions`
  (`sitAgain`, `touchAgain`, `inventoryList` path, `onBattery` pretends until the next look, `idleSeconds` pretends nobody touched the viewer,
  `touch`; returns location, seated, away, idle time, view angle, frame cap).
  Events: `chat-window`, `power-source`, `inventory-list`, `disk-cache`, `camera-report`, `script-language`.
- **Pinned chats, deep inventory search:** `pinChat` (`id` of an open chat, `pinned:false` unpins; returns the list in order).
  Events: `pinned-chat`, `inventory-deep-search`, `inventory-copies`, `landmark-check`.
- **Region watch, playing animations:** `regionWatch` (`open:true`, `add`, `remove`, `check:true`; `actOut` `offline` or `online`
  with `name` pretends an answer from the map), `playingAnimations` (`open:true`; returns the list). Events: `region-watch`,
  `playing-animations`, `object-line-up`.
- **Payments, hidden chat, protected folders:** `moneyLog` (`open:true`; returns the newest 50), `chatFilter` (`texts`, `objectsOnly`; returns how many lines were hidden), `protectFolder` (`protect`; the folder selected in the inventory window, and what may be done with it); events `money-log`, `chat-filter`, `inventory-protection`.
- **Recent people, land access:** `recentPeople` (`open:true`; returns the list), `land-access` event after a list was changed.
- **Pictures and context menus:** `picture` reports the open picture viewer (`zoom`, `size`, `offset`, `maySave`; `savePath` saves). `window` lists the entries of the context
  menu a click opened as `menu`; `menu: <control>` opens the right-click menu of a control, with `menuRow: <number>` that of a row of a list; `pick: "Parent/Child"` chooses one (with the `_` of its access key). `/object` has `hoverText`. Event: `new-script`.
- **What the viewer does by itself:** `automatic` (`clock` "22:05", `scripts` a number, `awayMinutes`; acts them out, the preferences decide). Events: `quiet-hours`, `script-count`,
  `away`, `notes`.
- **Group moderation, window places:** `chatModeration` (`group`, `open:true` to open the chat, or `agent`, `mute`, or `agent`, `name`, `say`: a made-up line on this computer only, which also goes to its chat log;
  `chat-moderation` event), `composer` takes `conversation` (a target id, 404 when not open), `window` takes `place`
  `[x,y,width,height]` and `state` and reports both; `/chat` lists `participants` and `isSilenced`.
  `chatModeration` with `voice:true` stops and `voice:false` allows `agent`'s voice in the group's call, or everyone's without
  `agent`; `gestureComplete` with `mentions:true` drives the "@" list; `inventorySearch` takes `favorites`. Events: `mention`, `pick`, `classified`.
  `gestureList` (`open:true`; `play`, `toggle` or `trash` an item id; `rename` an id with `name`; `create` a name) returns `result` and
  `gestures` with key, trigger, active and playing. Events: `mutes`, `object-clipboard`, `object-edit-action`.
  `objectSearch` (`text`, `in`, `sort`, `descending`, `limit`; `look` an object id; `save` a CSV path) returns the status, refresh times
  and rows of the Find objects window. `localMap` (`cameraAtTop`, `objects`, `parcels`, `physical`, `scripted`, `ranges` for the chat range rings; `person` takes that avatar's menu) returns the
  layers, view cone, rotation, refresh time and menu. Events: `object-search`, `local-map`, `outside-link`.
- **Animation overrider:** `animationOverrider` (`open:true`; `enabled`; `newSet`, `deleteSet` names; `state` with `add`
  asset id and `name`, `seconds`; `sits`; `move` steps; `importFolder` set name; `notecard` item id with `folder`, or
  `probeNotecard` text with `folder`, which makes a notecard, imports it and trashes it). Returns the sets, the state, the
  started ids, the signalled animations with their states and what an import could not use.
- **Address rules, music, text alerts:** `urlRules` (`add` pattern with `allow` and `use` Music|WebLink|RequestedPage;
  `remove` pattern; `evaluate` url with `use`; `answer` Allow|AllowDomain|AllowAddress|Block|BlockDomain|BlockAddress with
  `stopAsking` presses a button of the open question; `auto` answers later questions with that choice until "off";
  `browser:false` records pages instead of opening them; `confirmLinks` true|false; `request` url with `object` and
  `message` acts out an llLoadURL; `window:true` opens the rules window; returns the rules and the open `question`),
  `parcelMusic` (`play` true or an address, `stop`, `station` name, `key` PlayPause|Stop|Next|Previous, `breakOff:true` ends the station's connection; returns `state`, `playing`, `source`, `contentType`, `title`, `bytes`, `retries`, `isFile`, the held `keys`; on the phone without `station` and `key`, and with `parcelUrl`, which acts as if the parcel had this music),
  `translation` (`text` adds a made-up nearby line on this computer, `ask:true` translates the last line of the selected chat; point the Azure address at a loopback server to test without a real service), `chatAlerts` (`texts`, `sound`, `highlight` for the session, `sample` adds an incoming nearby line on this computer
  only; returns the settings, `uiSoundsPlayed` and the `highlighted` text). `preferences` also takes `alertTexts` (one
  per line) and `confirmLinks`. Events: `url-rule`, `web-page`, `parcel-music`, `chat-alert`.
- **RLV:** `rlvWindow` (opens the restrictions window; then `window` with `type:RlvWindow`), `rlvEnable` (`enabled`; also saves the preference), `rlvCommand` (`command`, optional `sender`
  object id and `senderName`; runs the line as if an owned object had sent it and returns the `/rlv` state;
  restrictions from a sender that is not in the scene expire after about five minutes; the state's `shown` block
  carries `standButton`, `sitStandButton`, `homeButton`, `flyButton`, `runButton`, `sitGroundButton` and
  `awayTimeoutSeconds`). Events: category `rlv` (including windows closed by
  a restriction), `rlv-setrot`, `rlv-adjustheight`, `rlv-setenv` (name, option), `rlv-camera` (camera limits changed), `rlv-setcam-fov` (requested, applied).
- **Uploads:** `bulkUpload` (`files` (paths) or `folder` opens the bulk confirmation without the pickers;
  `scale1024` true|false toggles "Scale textures to a maximum of 1024px" (BulkUpload2KTextures); `prepare:true`
  encodes every texture and sound without uploading and decodes it back (`prepared`: bytes, `encodeMs`, decoded size; `preparedSounds`: bytes, `encodeMs`, `seconds`);
  `close:true`; `upload:true` presses Upload and spends the L$ shown. `bulk-upload` events carry the count and cost
  texts, `largeOptions`, the notice, the folder text, each entry's kind, name, source and target size, cost and
  `Large`, and after an upload `status`/`uploaded`/`failed`/`failures`/`charged`; `upload` events record "Bulk upload
  planned."/"finished." and failed items).
  `modelUpload` (`path`?, and `medium`, `low`, `lowest`, `physics` for own files) opens File, Upload mesh model, loads the
  files and answers with triangles per level, size, rights, price, `files` in use, `bones`, `notes` and textures; the `window` action (type `ModelUploadWindow`) sets the options and presses the buttons.
  `QuoteButton` is free; `UploadButton` asks and then spends the L$ shown. `upload` events "Model priced."/"Model
  uploaded."/"Model upload failed.". The preview is drawn on the processor (`ModelPreviewRenderer`) and only when
  something changes; pictures are shown at 512 or less, with parts under half opacity left out.
- **Outfit:** `takeOff` (`clothing` a wearable type name such as `shirt` takes off the top layer of that type; `all`
  removes every clothing link in one rewrite; `take-off` events list the item ids and outfit version), `detachAll`
  (Avatar > Take off > Detach all), `doNotDisturb` (`enabled` sets Do Not Disturb, omitted toggles; `offer:true` raises a
  sample offer toast, held while it is on; `do-not-disturb` events carry `enabled`, the library state, `response`,
  `heldToasts`, `openToasts` and `systemRows`), `overlayCache` (`enabled`: the small controls over the world keep a finished picture of themselves,
  `MainWindow.OverlayCache.cs`, on in every mode; for comparisons), `uiControls` (`visible` true|false: Avatar > Hide all controls without
  the confirmation; `ui-controls` events carry `visible`, `tabStripFound` and `hiddenWindows`), `inventoryLink` (`items` [ids]; `folder` an ordinary folder id creates item links
  there, `cof` (default) adds the items to the Current Outfit Folder one link at a time, so worn objects are only
  re-linked: restores an outfit after a `detachAll` check; `inventory` events).
- **Pointer/camera:** `press`/`move`/`release`/`wheel` (with `modifiers`, `clickCount:2`), `rectSelect`,
  `orbit`, `zoom`, `resetCamera` (the `/status` camera block also shows `transitioning`, `flycamOrbitFocus`, `rollDegrees`, `unrolling`, `flycamSpeedFactor` and `flycamAllowRoll`), `focusCamera`, `cameraPose`, `look`, `mouselookLook` (`deltaX`/`deltaY` screen pixels, +y down, through the real mouselook path; reports `pitchBeforeDegrees`/`pitchAfterDegrees`), `zoomObject`, `fieldOfView`,
  `mouselook`, `pickAvatar`, `doubleClickAction`, `navigateMarker`.
- **Objects/editing:** `select`, `edit`, `transform`, `manipulator`, `linkedParts`, `faceMode`, `faceSelect`,
  `contextMenu` (`id` an object, or `avatar` with optional `attachment` for the avatar/attachment menus; `invoke`
  "Label" runs that leaf through the click handler (`point` and `camera` `"<x, y, z>"` are the clicked surface and the eye, `onLand:true` acts as the ground there, `selection:true` hands the selected objects on), `autoConfirm` and `choice` 0|1|-1 answer the next
  prompt once; items carry `targetId`/`Tag`; `world-menu` events), `selectNextPart` (`mode` next | previous | includeNext | includePrevious: World > Select elements;
  needs a selection with `linkedParts` or `faceMode` on; the reply's `selection` carries `stepped`, the selected
  ids and faces; `select-next-part` events), `selectionFilters` (`ownedOnly`, `movableOnly`, `copyableOnly`, `lockedOnly`, `invisible`,
  `reflectionProbes`, `surround` booleans, omitted ones unchanged: the Build > Options filters; `selection-filters`
  events and the `/status.renderer.selectionFilters` block; a refused build click records "Selection filter refused
  the clicked object." in `pointer`; `/pick` is raw and ignores the filters, so check with `press`/`release` and
  `rectSelect` in build mode), `scripts` (`id`, `op` reset | start | stop | delete | mono | lsl | lsl-luau | luau: one Tools > Scripts
  queue over the clicked linkset; the reply adds `queue` {title, done, messages} with the progress floater's lines;
  `script-queue` events), `derender` (`id` or `localId`, `always` to keep it hidden, or `clear`), `quickSwitch` (`go` "text"
  opens the first match), `chatLogSearch`, `personLabel` (`id`, `name`, `color`), `dataFolder` (`prepare`), `settingsFile` (`path`, `load`; events
  `arrival`, `auto-answer`, `attention`, `person-label`), `touchObject`, `touchHud`, `createObject` (`script` is the name of a script to put in it, `scriptSource` its text), `buildPrimitive`,
  `setObjectPermission`, `setObjectSale`, `shapeParams`, `pbrOverride`, `objectMotion`, `objectState`,
  `objectFlags`, `textureEntry`, `showObjectProperties`, `openObjects`, `objectTransform` (`id`, `position`
  [x,y,z] and/or `rotation` [x,y,z,w]: exact stored root values through `SetTransformsAsync`, needing only move
  rights; a worn attachment root takes its attachment-relative offset (within 3.5 m) and rotation; unlike
  `transform` it sends no scale, so it can restore a worn object after a manipulator check), `objectLifecycle` (`id`,
  `op` attach (`point` AttachmentPoint name, default Chest) | detach (into inventory; it also leaves the outfit) | drop | delete (to Trash, no confirmation) | link (`child` becomes a part of `id`) | take (into
  Objects; reports the new `itemId`) | wear (`id` is an inventory item, attached from inventory; use it after `take`
  when the test needs running scripts, because an object worn straight from Sandbox Cordova's no-script ground keeps
  its scripts suspended): wears a `createObject` test object and cleans it up in a sandbox;
  `particleEditor` (`object` id, `name`, `close`: opens the particle editor for an object, then use `window`);
  `object-lifecycle` events), `worldDrop` (IN5: `items` ids or `folder` id become the drag rows; the target is a
  viewport point `x`/`y` picked like a real drag, or `objectId` (+`face`) or `land` [x,y,z]; `ctrl`/`shift`/`alt`
  modifiers; `planOnly` reports without dropping; `world-drop` events carry the pick, resolved target, acceptance,
  `heldByRlv`, per-row actions, status and error).
- **Movement/teleport:** `walk`, `turn`, `playAnimation` (`id`, `playing`; signals a self animation such as a
  built-in gun aim through AgentAnimation), `stopWalking`, `stand`, `sitGround`, `sitOn` (`id`, optional `x`/`y`/`z` prim-frame offset, `settleMs`, `read` to report without sitting; returns the client position, seat-local pose, parent, parent world position, rendered root and last sit response; `seating` events), `walkTo` (`x`,`y`,`z` client autopilot), `sculpt` (`id` plus `make:true`, or `texture`+`type`, or `kind`: Sculpted base type, sculpt entry or preset; records a `sculpt` event with readback and built map size), `teleport`, `teleportLocal`,
  `teleportRegion`, `teleportRegionByName`, `hoverHeight` (`height`; `ui: true` drives the View panel slider:
  local preview, then one AgentPreferences send 400 ms after the last change; records `hover-height` events),
  `away`.
- **Social/prompts:** `scriptDialog`, `scriptPermission`, `friendOffer`/`friendRespond`/`friendRemove`/`friendRights` (`agent`, `mask`: 1 online, 2 map, 4 edit objects),
  `inventoryMove` (`item`, `folder`), `inventoryOffer`/`inventoryRespond`/`inventoryTrash` (`item` or `folder` UUID, `purge`; answers when it is done, 2-4 s for a purge, or with the error; an item records `inventory-trash`), `openIm` (`agent`, optional `name`: opens or shows a direct conversation as the IM buttons do; reply `opened`), `callingCardOffer` (`agent`: sends OfferCallingCard; `calling-card` event), `conferenceStart` (`agents` UUID list), `conversationSend` (`target` conversation UUID + `text`: selects that open conversation and sends through the composer; `conversation-send` event), `bulkPermissions` (`object` UUID with optional `typeMask`,
  `nextModify`/`nextCopy`/`nextTransfer`, `everyoneCopy`, `groupShare`; or `probe:true`, a self-cleaning two-pass check on
  a Library object worn on a HUD point; `bulk-permissions`/`bulk-permissions-probe` events), `linkReplace` (`source`/`target` item UUIDs, `scan`; or
  `probe:true` for a self-cleaning server-readback check; `link-replace`/`link-replace-probe` events),
  `teleportOffer`/`teleportRespond`, `blockAvatar`,
  `groups` (lists the agent's groups; `leave` a group UUID leaves it through Groups > Leave with the prompt answered yes; `info` a group UUID opens its window;
  `groups` event; event-queue messages about groups are recorded as `event-queue`, others are not since they can hold capability addresses), `gesture`, `gestureKey`, `gestureRefresh`, `playAnimation`/`stopAnimation`/`stopAllAnimations`.
- **Avatars:** `impostors`, `avatarComplexity`, `avatarSurfaceArea`, `avatarComplexityMode`,
  `avatarRenderMode`, `jellyColorize`, `avatarCloud`, `avatarDebug` (filters incl. `uvChecker`; `keepHiddenFaces`
  true keeps never-drawn faces in remote avatar builds for A/B, count in `meshBuilds.remoteAvatarHiddenFaces`; every
  flag the call omits resets to false),
  `avatarBlendMerge` (`enabled`, default on, AR2: hidden rigged alpha sections order last and adjacent same-material
  rigged alpha groups draw as one batch; also `LIBFOPSLOP_AVATAR_BLEND_MERGE=0`),
  `avatarAnimation`, `avatarParallel` (`enabled=`; `reuse=false` groups worn objects and copies every avatar's transforms anew on every tick, `bakes=false` decodes skins in lite mode as large as otherwise), `constraintsEnabled`, `attachmentBones`, `physicsTest`, `lookAt`,
  `pointAt`, `resetSkeleton`, `reloadAvatar`, `dumpAvatarXml`, `remoteAvatarArena` (`enabled`, `repackFraction` default
  0.5, `gpuCopy`, `contentReuse` (AR9, default on: a rebuilt avatar whose packed bytes and batch triangles are
  unchanged keeps its resident ranges; `contentReusedSegments`, `contentComparedVertices`, `contentEqualVertices`); `/status` `renderer.meshBuilds.remoteAvatarArena` has `repackCauses` (noStorage, nothingReused,
  overFraction, noVertexSpace, noIndexSpace), `segmentKeyMisses`/`segmentCountMismatches`/`segmentMaterialMismatches` and
  `topUploadedAvatars` (uploads, uncached, MB per avatar); `scene` stats `TopAvatarBumps` name the avatars whose
  fragment is invalidated most and the last field/object that did it), `avatarLod` (`enabled`; false
  pins every system body to full-detail meshes. `/status` `scene.lod` reports the bucket histogram (index 0 = full
  detail), `builtBuckets`, `changes`, `pending` rebuilds, the crowd count, `pixelsPerRadian` and
  `bodyTriangles`/`bodyVertices` over all built system bodies), `idleMotions` (`enabled`; false stops the torso
  body noise on every avatar, the self chest breathe and fly banking; `stand` separately toggles stand foot
  planting, either field may be omitted).
- **Render A/B toggles:** `bloom`, `tonemap`, `cas`, `antiAliasing`, `antiAliasingDebug`, `dof`, `ssr`,
  `ssao`, `ssaoDebug`, `debugView` (1 normals, 2 unlit albedo, 3 plain albedo), `materialChannels`,
  `materialDebug`, `legacyBump`, `pointShadows`, `spotShadows`, `directionalShadows`, `shadowTaps`,
  `shadowCascades`, `shadowDebug`, `defaultProbe`, `probeIrradiance`, `probeLightScale` (high-ambiance irradiance light scale A/B),
  `flexiblePatch` (`enabled`: per-flexie refresh between dynamic builds; optional `uploadMode` `orphan` (default),
  `union` or `range`; status `renderer.meshBuilds.flexiblePatch`: patches, refreshes, upload calls/bytes, not-due,
  mismatches, busy skips, `coversAnimation` (timed rebuild slowed to 2 s), split ms; `ring` 1-4 sets how many
  buffer sets flexible uploads rotate through, default 3, status `bufferRing`/`bufferRotations`; `dynamicVertices`
  and `proxyVertices` are what the dynamic buffer holds, `patchVertices`/`wornPatchVertices` the part a refresh
  changes, `skippedCadence` the frames lite's 20 Hz refresh skipped),
  `recaptureProbes`, `water*`
  (refraction, shoreline, blur, fog, fresnel, reflection, exclusion and their debug views), `atmosFog`,
  `atmosphereGradient`, `atmosphereOverrides`, `cloudModel`, `sunTextureOverride`,
  `environmentTextureBlend` (`cloud`, `sun`, `star`, `water`: ids to blend into, `blend` 0 to 1; without `blend` it ends), `environmentPosition`,
  `environmentPush`, `experiencePermission`, `transparentOrder` (`faceSort`, `particleInterleave`, `glowSuppression`,
  `glowScreenCull`, `sceneGlow`, `resortDistance`, `resortAngle`, `sceneGlowAfterWaterMask`: on water-mask frames
  run opaque glow after the mask copy instead of the separate glow mask pass; `sceneGlowWaterFrames`,
  `sceneGlowWaterPreSuppressions`; `layerMerge` (true: blended static faces whose textures lie in one array page share
  draws), `tolerance` (share of the distance within which overlapping blended faces may be drawn in either order; -1: 0.1
  in lite mode, 0 otherwise)), `staticDrawSort`, `wind` (`x`, `y` m/s:
  uniform agent-region wind; a live simulator wind layer overwrites it), `shadowCadence` (`frames` 1–8: directional
  cascade capture cadence, default 3), `shadowNearFlexible` (`enabled`: near-tile refresh that follows loose
  flexible prims, G6), `shadowMultiDraw` (`enabled`: opaque static shadow casters as
  coalesced arena multi-draws, E3), `shadowAvatarRuns` (`enabled`: merge adjacent opaque remote-avatar
  shadow casters of one palette into one draw; `shadowDrawStats.avatarRunMerges`), `shadowFinerCascade` (`enabled`:
  directional casters inside a finer cascade's single-sample zone skip the coarser cascade;
  `shadowCascades.skippedFinerCascade`), `shadowAvatarSmallCull` (`enabled`: sub-texel
  remote-avatar shadow casters skipped, `shadowDrawStats.skippedSmallAvatar`), `glStateTrace` (`enabled`: main-pass
  GL state trace, see "One-frame flicker"), `shadowStaticRefill` (`ms`: minimum time between applying bounded static caster
  changes to the cached shadow tiles, default 2000, 0 = every capture; `staticCache.refillIntervalMs`/`deferredApplies`/
  `pendingBounds`), `staticMultiDraw`, `staticLayerMerge` (`enabled`: draw-side switch for layer-merged static
  draws; `meshBuilds.staticArena.layerMerge`, `lastLayerMergedDraws`/`lastLayerMergedMembers`), `staticCellPatch`
  (`enabled`: rebuilt arena cells write only the vertex blocks that differ from their GPU copy, plus indices;
  `staticArena.cellPatch`, `cellPatches`, `cellPatchVertexBytes`, `cellPatchSkippedBytes`), `verifyStaticArena`
  (next frame, reads every arena cell back with `glMapBufferRange` and compares vertices and indices with the CPU
  copy; forces a GPU sync; `staticArena.verify` and the event log), `textureWriteBench` (next frame, times
  synthetic BC1 chains of 1024/256/64 a side: array first write, rewrite, level 0 alone, tail levels, plain 2D
  first write and rewrite, the fourth to seventh write of a layer (`arrayLaterRewritesMs`), passes of one-block
  writes over every level (`blockWritePassesMs`, `blockWriteErrors`), the same past ANGLE (`directResolveMs`, `directWritesMs`, `directFinishesMs`) and a whole write after them
  (`arrayWriteAfterBlockPassesMs`), glFinish after each; stalls the frame; `textureCache.textureArrays.writeBench`; the
  same object also carries `freshWrites`/`freshWriteMsAverage` and `reusedWrites`/`reusedWriteMsAverage` for real
  uploads into never-written versus freed layers, and `plainCensus`: resident textures outside the array pages by
  reason, with bytes and the largest shapes; with `LIBFOPSLOP_PLAIN_DRAW_CENSUS=1`, `plainCensus.drawnReasons` also
  weights them by material draws that bound a plain 2D base since the previous status request, with each key's
  most-drawn texture),
  `dynamicOpaqueSort`, `opaqueOrder` (`mode` 0 state sort, 1 strict front-to-back), `depthPrepass` (`enabled`; static
  opaque depth pre-pass; `masked` its alpha-masked part alone), `crashReport` (writes a `manual` crash report; `GET /crash` reads it), `crashTest` (`kind` `ui`, `frame`, `task`
  or `fatal`: raises a test exception for the crash reporter, `fatal` ends the process), `lateSky` (`enabled`; false draws the sky first
  over the whole target instead of after the opaque geometry, `renderer.lateSky`), `gpuSceneSplit` (`enabled`, `every` = sample one
  frame in that many, default 4; GPU and render-thread time of the main scene pass by draw class in
  `renderer.gpuSceneSplit`, see "Measuring performance"), `opaqueStaticExperiment` (`mode` 1 redraw, 2 depth-rejected redraw, 3 skip the static
  opaque list: overdraw bounds; 4-8 a depth-rejected colour-masked redraw of the opaque arena batches timed as the `StaticDepth` part, with the bound colour program (4), the depth-only program (5) or a vertex stage probe program (6-8), see "Measuring performance"), `pictures` (`lend` false: the world's picture is copied for the window, on phones and the desktop; `fail` true: the next lent one fails; `renderer.pictureRoute`), `shaderVariants` (`enabled`, `sticky`, `valueCompare`, and for the next 3D view opened on a phone `builder` and `cache`: false compiles between frames, or everything anew; the group snapshot counts `uniformSets`/`uniformSetsUnchanged`, `uniformCalls`/`uniformCallsSkipped`, `replayCalls`/`replaySkipped` and lists `uniformCallsByName`), `whiteMaps` (`enabled`; false binds
  opaque-white base/specular/emissive/occlusion maps like any texture instead of leaving them unbound), `textureStorage`, `shadowStaticCache`,
  `uiThreadPriority` (`priority`: lowest, belowNormal, normal, aboveNormal, highest), `framePriority` (`low` true/false switches the one-or-two-processor thread priorities of `Services/FrameThreadPolicy.cs` at run time; without `low` it only reports `low`, `processors`, `uiThread`, the priority last applied to Avalonia's composition thread, `renderThread`, and the window composition mode requested at start-up, `composition`, and `windowPresent`: `state`, `frames` and `wholeFrames` of our swap chain, `pictures` lent or copied), `windowPresent` (`direct` true/false: our swap chain's changed parts or the framework's layer; `lend` true/false: the window drawn from the world's picture or from a copy; `fail:true` lets the next lent picture fail, after which copies are used until the graphics context is made anew), `hudOnly` (`enabled` switches the saved HUD-only World view; records `hud-only` with the mode, deferred object counts and texture demand; `/status.renderer.meshBuilds.hudOnly`), `hud` (sets Show HUD attachments, the same check as
  Alt+Shift+H; `/status.renderer` reports `cloudsPaused` and the accumulated `cloudScrollDelta`), `hoverText` (`enabled`, or `rest` alone),
  `voice` (spatial voice: optional `enabled` (EnableVoiceChat, saved), `volume` 0-100 (AudioLevelVoice), `mute`
  (MuteVoice), `earLocation` 0-2, `muteUser`/`unmuteUser` agent id (session-only), `toggleVoiceMute` {id, name} (the
  mute list's voice flag, as the Nearby menu does), `userVolume` {id, volume 0-100, 50 = normal, saved per resident},
  `visualizer` (VoiceVisualizerEnabled), `lipSync` (LipSyncEnabled), `renegotiate` (drops every connection as an ICE
  failure would; each sends its break and is provisioned again); talking: `speakButton` press/release/click (the Speak button), `ptt`
  (speak state), `pushToTalk` (PTTCurrentlyEnabled), `pttToggle` (PushToTalkToggle), `micMuted`, `micGain` 0-200
  (AudioLevelMic), `noiseSuppression` 0-4, `agc`, `echoCancellation` (VoiceEchoCancellation), and `talk` {seconds, frequency, amplitude, wav} which talks a test
  tone (4 Hz swell) or a 16-bit WAV through the real talk path instead of the capture device, with the speak state on
  for its duration; records state, channel, server version, connects/failures/last error, position updates,
  `primaryFlips`, `connections` (one per voice server: region, parcel id, primary, up, RTP and data-channel counts,
  last error, `rtpGapsOver60Ms`, `maxRtpGapMs` since the last call, `dedicatedReceiveThread`), `connectionLog` (the last 16 add/remove/drop/connect-failed/session decisions with their reason),
  listener, device (output/input, playing/capturing, `renderStarvations` (wake-ups that found the device buffer
  empty: audible glitches), `renderLateWakes`, `maxRenderFillMs` since the last call, `renderQueueMs` (adaptive
  output queue, 40-160 ms)), `microphone` (open, level, energy, adaptive gain, captured
  samples, frames/bytes encoded, encode ms, `processMsAverage` per 10 ms block, packets sent, `echoCancellation`
  {enabled, farEndActive, adapted, erleDb, leakage, blocks, farActiveBlocks, resyncs, divergences, bypassed},
  `transientsSuppressed`), playback stats, participants (with `mutedByUs` and
  `volume`) and `ui` (the `/status.voice` block); state changes, joins,
  speaking/quiet flips, leaves, speak-state changes and microphone open/close are also recorded as `voice` events.
  `/status.voice` reports what the UI shows: state/channel, status text, Speak label, ptt, mic open/level, visualizer,
  participant, connection, primary-flip and dot-indicator counts, `call` (state, peer, session, channel, end reason,
  status text, pending invitation), devices, saved speaker volumes, lip sync (`lipSyncBuilds` head rebuilds with
  lip weights, `lipSyncPeak`; like blinks they are only built while the camera is not behind the head, so turn the
  camera to the face before counting them), the self `gesticulationLevel` (-1..2) and the Nearby rows in voice (speaking, muted);
  `/status.renderer` has `voiceDotsDrawn`/`voiceWavesDrawn`. `preferences` accepts `voice` {visualizer,
  noiseSuppression, micVolume, voiceVolume, pttToggle, pttEnabled, agc, earLocation, input, output} before `save:true`
  and records the Voice page (device lists included). Live UI check: viewer in Dore, NopBot talking with
  `LIBFOPSLOP_PEER_TALK_BURSTS=30 LibFopSLop.LiveTests --feature gui-peer-voice --location Dore/128/128/30`.
  Live talk check: viewer in Dore, `LibFopSLop.LiveTests --feature gui-peer-voice-hear --location Dore/128/128/30`
  (NopBot listens 40 s and reports the dominant pitch per audible second), then `voice talk={"seconds":5,"frequency":330}`),
  `voiceCall` (V12 calls: `op` `start` {id, name} places a p2p call, `startGroup` {id, name} joins a group's call, `conversation`
  (optional `id` = a conversation's target id, default the selected one) is the chat header's Voice call button (p2p,
  group or conference),
  `accept`/`decline` answer the pending invitation, `hangup`; records `Voice call.` with the call block),
  `logout` (the Sign out command, awaited: voice is left first and records `Voice left.` with `breaksSent` and
  `lastBreakStatus`, then the logout runs),
  `sound-trigger` events (collision sounds and the agent's own SoundTriggers, played or with a `dropped` reason),
  `soundPreview` (`id` sound asset: plays it through the Sound window's local preview on the shared device layer and
  waits; records `sound-preview` with duration, playing/finished flags and elapsed time),
  `audio` (in-world audio engine state: output open/name/error, triggered/dropped counts, the output peak since the
  previous call, mixer voices, clip cache, `updateMicroseconds` (last and max audio update on the 50 ms audio timer)
  and each source's sound/category/gain/distance/priority/channel and `clip` (seconds, channels, sample rate,
  frames, peak);
  `play` with a sound id plays it at `position` [x,y,z] (scene) or 3 m ahead of the listener, `ui` as a UI sound;
  `ignoreParcel` true/false hears emitters in sound-local parcels for checks; sources also report mute reason,
  cutoff radius and position, plus the agent parcel's sound-local state; `footsteps`/`typingSounds` count avatar
  sounds played, `uiSounds` counts UI sounds (each records a "UI sound." event with its reason), and `wind` reports
  the wind noise fade, target and current gain, centre frequency and pan; `master`/`music` (0-100) and `mute`
  drive the status bar's master volume, music level and mute all, reported under `levels` with the music
  stream gain and mixer master),
  `typeText` (`text`, optional `sourceId`/`sourceName` (default `MessageComposer`) and `clear`; one real
  TextInput event per character, so the TextBox and its bubble handlers such as auto-replace run; records
  `type-text` with the resulting text and caret),
  `autoReplace` (`enabled` sets the preference, `open` shows the lists window, `keyword` with `replacement` adds
  to (without, removes from) the window's `list` (default "Diagnostics"), `removeList`, `save` commits; records
  `auto-replace` with the enabled flag and list sizes),
  `lagMeter` (`open` shows the lag meter; records the client/network/server rows with the frame time and the
  circuit's ping/loss counters as a `lag-meter` event),
  `experiences` (`open` shows the Experiences window, `tab` selects a tab by header, `refresh` re-reads the lists,
  `search` runs a name search at `page`, `profile` opens an experience profile and `preference` `Allow`/`Block`/`Forget`
  applies to it; records the lists, search results, open profiles and the newest event-log rows),
  `statistics` (`open` shows the Statistics window, `close` closes it; records a `statistics` event with `open`,
  `feeding` (the viewport is feeding frame statistics) and every row's formatted value, collapsed sections included),
  `personalLighting` (`open` shows the window, which captures; `begin` captures without it; `values` maps
  `WorldPersonalSky.Fields` ids such as `sun_elevation`, `ambient.0`, `glow_size` to values and reports their total
  `editMs`; `reset` clears the whole local environment (personal sky and applied items); records
  `personal-lighting` events with every field value),
  `environmentEditor` (EV2: `open` "sky"/"water" opens the fixed editor on the settings item named `item` (personal
  first, then library) or on a copy of what is showing, and waits for it to load; then `name`, `tab`, `values` (field
  id -> value, ids from `WorldSettingsEditorFields`), `textures` (key -> UUID), `apply:true` (Apply Only To Myself),
  `save:true`, `saveAs` (new item name, no prompt), `close:true` in that order; records `environment-editor-state`
  with the editor snapshot (values, textures, item, Save/Save As gates, status), `editMs`, the local environment
  name/source and the renderer's resolved lighting for the edited fields; saves record `environment-edit` with the
  server's `createdFlags`),
  `dayCycleEditor` (EV3: `open:true` opens the day cycle editor on the day item named `item` (personal first, then
  library) or on a copy of the shared day and waits for it to load; then, in order, `name`, `track` (0 water,
  1 ground, 2-4 altitude skies), `time` (0..1, snaps to a keyframe within 0.02501), `clone` (source track),
  `clear:true`, `add:true`, `move` {`from`, `to`, `copy`}, `remove:true`, `tab`, `values` / `textures` (the keyframe
  under the time slider), `skip` "back"/"forward", `play:true` / `stop:true`, `apply:true`, `save:true`, `saveAs`,
  `close:true`; records `day-cycle-editor-state` with the editor snapshot (every track's keyframe positions, time
  and label, selected keyframe, edit gates, clone sources, item, values), `editMs`, the local environment and the
  renderer's resolved lighting),
  `scriptedCamera` (FC1/SC1 scripted and sit cameras: `inject` `[[type, value], ...]` replaces the follow-camera
  parameters as if a source sent those SetFollowCamProperties rows (wire `CameraPropertyType` ids; `source` is the object they belong to), `clear:true`
  drops them, `sitCamera` `{id, eye:[x,y,z], at:[x,y,z]}` sets a sit camera as an AvatarSitResponse would,
  `waitSeconds` waits; records `scripted-camera` with `following`, `followDistance` (after wheel zoom), `source`, `sourceMissing` (its 3 s are running), the
  parameters, the sit-camera spec and whether it applies, `forceMouselook`, `seated`, and the eye/focus;
  `follow-camera` events record each parameter change from the grid),
  `releaseKeys` (RK1 World > Release keys: reports whether a script holds a control and whether the menu item is enabled; `send:true` runs it when enabled and `waitSeconds` waits for the release; records `release-keys` with `heldBefore`/`heldAfter`/`enabledAfter`; `script-controls` events record each ScriptControlChange and the send), `primMedia` (MP1 media on a prim without a browser: `set` `{id, face, url}` gives a face (face -1 every face) media with the official entry defaults and `remove` `{id, face}` clears it, both as the whole-array UPDATE with undefined faces and a readback; `read` `{id}` lists each face's home URL (null = no media) and the media version; `find` `{id}` scans the viewport with the real click pick and returns a viewport point and face on the object for `press`/`release`; `click` `{id, face}` focuses directly; `clear:true` drops the focus; `waitSeconds`; records `prim-media-state` with the focused object/face/URL/strip text; `prim-media` events record focus, entry loads and updates), `renderInfo` (AR1: `scan:true` forces the AvatarRenderInfo scan (every region GETs, due ones POST), `notifyRegion`
  {reporting, overLimit} and `notifyAgent` {complexity, rezzed, cof} feed the complexity notifier directly,
  `waitSeconds` waits before recording `render-info-state` (agent complexity, notifier counts, the showing notice,
  per-region report sizes and errors, reported-complexity count, and `hud` totals with the showing HUD warning); the
  accountant records `avatar-render-info` per GET/POST, notices record `agent-complexity`, and HUD warnings and the
  rigged-mesh-on-HUD alert record `hud-complexity`. Lower a HUD limit with `debugSettings` to force a warning),
  `tracker` (TB1: `local` {x, y, z} tracks a point in the agent's region, `ahead` (m) a point that far along the
  camera's horizontal view, `map` {regionX, regionY} clicks the world map, `friend` (name) finds and tracks a friend,
  `stop:true` stops, `beacon` true/false sets RenderTrackerBeacon; records `tracker-state` with the target, the beacon
  in render-frame coordinates, the drawn camera distance and the arrow centre (px, y up) and angle; tracking changes
  record `tracker` events, including "Stopped tracking … (reached)"),
  `graphicsPresets` (GP1: `save`, `load` or `delete` a named preset, in that order; records `graphics-preset-state`
  with the names (Default first), the active preset (empty once a covered setting differs), the stored
  PresetGraphicActive name, the viewport's live draw distance and quality, and every covered setting's value; each
  operation also records `graphics-preset`; the View > Graphics presets submenu can be driven through Windows UI
  Automation, see `agent-temp/gp1/*.ps1` patterns),
  `debugSettings` (DS1: opens the Debug settings editor; `filter`, `changedOnly`, `select` (name), then `value`
  (parsed for the setting's type) or `reset:true` act on the selection; `close:true` closes; records
  `debug-settings-state` with totals, shown rows, changed names, the selection (type, value, default, comment) and
  the status; each write also records `debug-settings`; live runs use an isolated settings file rewritten at every
  start, so read persistence from `%TEMP%\fopslop-live-settings-<port>.json` within the run),
  `windowSize` (WS1: `size` ("1280 x 720") or `width`/`height` sets the main window's client area in device pixels,
  clamped to the window minimum; `open:true` shows the Set Window Size dialog; records `window-size` with the
  request, `target`, `clamped`, the before/after client size, scaling, window state and the 3D viewport size once
  the resize settles),
  `displayName` (DN1: opens the Change display name window and waits for the own-name lookup; `name`/`confirm`
  (confirm defaults to name) fill the boxes, `reset:true` presses Reset, `save:true` presses Save and waits for
  the grid, `close:true` closes it; records `display-name-window` with the current name, username, `nextUpdate`,
  `lockedOut`, outcome and status; each save also records `display-name` with the kind (Invalid/Change/Reset),
  outcome, reply status and reason. A real save changes the account's name for a week),
  `blockByName` (BN1: `name` adds a by-name object mute through the Mutes window's rules (empty, duplicate and
  1000-entry limit refused); `remove:true` removes it; `check:true` only reports; `open:true` opens the Mute list;
  `verify:true` asks for the server list if this session has not yet; records `block-by-name` with the result,
  refusal text, matching list rows and the list total; relogin with the `.cached_mute` file moved aside to read
  the simulator's own copy),
  `regionDetails` (RI1: opens the read-only Region details window, or refreshes the open one (refreshes coalesce);
  `tab` selects Region/Debug/Terrain/Combat/Covenant; `close:true` closes; records `region-details-state` with every
  read-out: name, type, version, estate id, grid position, flag booleans, agent limit, bonus, maturity, water and
  terrain limits, `terrainTextures` with swatch state, `ElevationRanges`, estate, owner id, covenant length and
  clauses),
  `objectWeights` (OW1: `ids` (root ids) or `id` opens Object Weights on them, or points the open window at them, and
  refreshes; `refresh:true` re-reads; `close:true` closes; records `object-weights-state` with the displayed `values`,
  the raw `render` info (roots, parts, LOD or -1, triangles shown, pixel area, per-LOD triangles, display weight,
  `MeshLodsPartial`) and the ResourceCostSelected `cost`; each refresh also records `object-weights`),
  `myEnvironments` (EV1: `open`/`close` the My Environments window; `days`/`skies`/`water` booleans and `filter`
  text set its filters; `select` (name) picks a row and `apply:true` applies it only to yourself; `item` (personal or
  library inventory item id) applies that item without the window; `useShared:true` clears the local environment;
  records `my-environments` events with the total/shown rows, the first 40 rows, the selection, `localActive`,
  `localName` and the active `source`; applies record `local-environment` events; read the result through
  `/environment`, whose `current` block also carries `waterFogColor` and `WaterFogDensity`),
  `renderExceptions` (`open` shows Avatar display exceptions; `search` runs the Add someone resident search; `set`
  takes a resident id with `mode` never/always/default; records the override rows as `render-exceptions` events),
  `scriptInfo` (`open` shows Script info; `load` runs the Parcel and My avatar loaders and records header lines and
  up to 8 rows each as a `script-info` event),
  `bumps` (`open` shows Bumps, pushes and hits; `inject` takes a resident id with optional `type` 1-5 and
  `magnitude` and feeds a synthetic MeanCollisionAlert through the normal path; records the rows as `bumps` events),
  `landmark` (`create` makes a landmark for the agent's position; `teleport` takes an inventory item id and teleports
  with its asset; records `landmark` events),
  `teleportHistory` (`open` shows the window; `region` with `x`, `y`, `z` teleports there; `teleport` takes a row
  index and uses the history teleport; records the rows as a `teleport-history` event with title, region, date,
  global position and SLurl),
  `favoritePlaces` (`add` makes a landmark here in the Favorites folder; `teleport` takes a place's name; records a
  `favorite-places` event with the places),
  `reconnect` (`lose` acts as if the connection was lost, `automatic` sets the preference, `now` and `stop` press the
  buttons of the bar; records `reconnect` events),
  `signInQuestion` (`kind` MfaRequired, TermsRequired or CriticalMessageRequired, `message`: shows the window without
  signing in; the answer is a `sign-in` event with the length of the code, never the code),
  `notificationArea` (`enabled` sets the preference, `minimize`, `restore`; records `notification-area` events),
  `messagePopups` (`enabled` sets the preference; records a `message-popup` event with the open windows, "Shown." and "Not shown." with the reason come by themselves),
  `taskbar` (`enabled`, `press` Sound, DoNotDisturb or Music, `progress` 0 to 1 or below 0 for none, `pictures` a folder for the drawn icons with `size`; records a `taskbar` event with what is shown),
  `cancelTeleport` (presses Cancel on the teleport strip; records a `teleport` event. The strip's own "Teleport stage."
  events carry the stage, the simulator's flags, the text shown and `canCancel`),
  `objectInspect` (`ids`: root object ids; opens Object details and records the loaded rows as an
  `object-inspect` event), `cameraPreset` (`preset` 0 Rear, 1 Front, 2 Side, 3 and up the saved views; `save` name, `delete:true`; records the pose as a `camera` event, which lags one frame
  of camera smoothing), `regionRestart` (`seconds`, optional `name`: show the countdown, shake and UISndRestart as a
  RegionRestartSeconds alert would; `cancel`: close it; records `region-restart` events), `conversationLog`
  (`grid` records the chats the grid remembers; `saveFrom`, a resident, with `path` writes one to a file)
  (`logging` sets LogChat, `open` shows the window, `save` writes now; records the rows as a
  `conversation-log` event), `avatarDrawInfo` (`enabled`; Develop avatar draw info text over remote avatars; `/status`
  `renderer.avatarDrawInfo` `{enabled, avatars, drawnLines, maxComplexity}`),
  `chatBubbles` (`enabled` A/B of the pass; optional `setting` flips the persisted UseChatBubbles preference, official
  default off; `/status` `renderer.useChatBubbles`/`chatBubbles`), `chatBubble`, `setHoverText` (`object`, `text`; replaces
  one scene object's llSetText until its next update, e.g. on the fixture HUD prims), `debugChat` (`object`, `text`, optional `name`, `owner`: one chat-type-6 message through
  the nearby-chat path, owned by the agent or the fixture's self avatar by default; `/status` `renderer.scriptDebug`
  lists Script Debug tabs, live icons and the DIP rectangles drawn last frame, `script-debug` events record each
  drop/route), `nameTagDepth`, `particles`, `spawnEffect`, `freezeTime`, `renderScale` (`scale` 0.5 to 1; `pixelsPerPoint`: the limit on dense screens, 2 on phones, 0 for none), `workBudget` (`capacity`, `lowPriority`, `pacing` off|sleep|frame with `burst` and `rest` in ms),
  `dynamicResolution`, `frameCap`, `renderPump`, `jpeg2000Decoder`.
- **Overlays:** `beacon`, `showBeacons`, `beaconCategories`, `skyBeacons`, `banLines` (`displayMode` 0 hide, 1 on
  collision, 2 on proximity sets ShowBanLines and returns; otherwise injects walls), `propertyLines`,
  `parcelOwners`, `parcelOverlay`, `hiddenSelection`, `highlightTransparent`, `lightRadius`,
  `probeVolumes`, `selectionOutlines`, `selectionBeam`, `hoverTips`, `performanceOverlay`, `wireframe` (`enabled`;
  Ctrl+Shift+R: main-view scene batches drawn through mirrored GL_LINES index twins over a grey clear, sky and
  occlusion off; impostor cards and particles stay filled; twins exist only while on, reported in `/status`
  renderer `wireframeBuffers`/`wireframeLineBytes`), `attachedLights`/`attachedParticles` (`enabled`; Advanced
  Rendering Attached Lights/Particles; `/status` `renderer.attachedEffects`), `particleView` (`cover`: how many times over particles may cover the picture, 0 for no limit, 3 on phones; `enabled`: particles outside the view
  are left out of the frame, on; `renderer.frameLoop.particlesOutsideView`), `nameTags` (`near` alone: avatars too far away for a tag are not measured, on; `mode` 0 Off, 1 On, 2 Show
  briefly; `/status` renderer `nameTagMode`/`nameTagsDrawn`/`briefNameTagTimers`), `physicsShapes` (`enabled`; Develop physics shapes view: nearby
  prims' physics representations coloured by object cost; shape types, costs and mesh decompositions are fetched
  only while on; `/status` renderer `physicsShape*` counts, `physics-shapes` events per rebuild and per failed
  request), `perfTune` (World > Performance, all fields optional: `enabled` (AutoTuneFPS), `targetFps`,
  `strategy` 0 avatars/1 both/2 scene, `lock`, `minDrawDistance`/`targetDrawDistance`, `impostorByDistance`/
  `impostorDistance`, `maxRenderTimeMs` (RenderAvatarMaxART, 0 unlimited), `profiling`, `drawDistance`, `open`;
  `/status` `renderer.autoTune` has the tuner state, avatar totals, profile counters,
  `smallAvatarBatchesCulled` (main-view avatar batches dropped by the pixel cull using their own size) and the 12
  slowest avatars with a per-frame breakdown (`mainMs`, `shadowMs`, `gpuWaitMs` (single draws over 2 ms, not
  counted), `opaqueDraws`, `blendDraws`, `otherDraws`, `shadowDraws`, `triangles`, `shadowTriangles`,
  `textureChanges`, `distance`, `meshBatches`, `meshBlendBatches`, `meshTriangles`; avatar timing runs while the
  Performance window is open, auto-tune is on or a render-time cap is set; `/frames` has `avatarMs` and
  `avatarShadowMs`), and `perfTune` events log every change the tuner makes).
- **Measurement/maintenance:** `loseGraphics` (makes this viewer alone believe that the graphics device was removed; `window=true` for the drawing of the
  windows too, `away=<seconds>` without a new one for that long; `renderer.graphicsLosses` counts), `resetPerformance`, `benchmark`, `gpuStress` (`repeat` 1-16: weak-GPU simulation,
  the sky and the main scene pass drawn that many times a frame; `ballast` 0-512: that many GPU-only full-screen draws into a private target before each frame; a field left out is reset; see "Measuring performance"), `gpuTiming`, `samplerBenchmark`,
  `invalidateStaticCells`, `settleArenas` (`now`; `enabled`; `staged`: write arenas through a small buffer), `staticArenaUploads`, `staticAssemblyPool` (`enabled`: reuse of replaced cell arrays, `meshBuilds.staticAssembly`), `collectGarbage`, `traceProbe`,
  `cpuStress` (`threads` 0-16 synthetic compute threads at `priority` lowest..highest, `duty` percent, `yield`
  ms between `Thread.Yield` calls, `paced` true: they stop at `WorldWorkBudget.Checkpoint` like budgeted jobs;
  without `threads` it reports the state with `unitsPerSecond`, the work done, in thousands of loop rounds:
  the dose-response tool for "what does background work of this kind cost the frame", `Services/CpuStress.cs`).
- **Camera sweep:** `cameraSweep` (`turn` degrees and `speed` metres a second, `period` seconds one way) moves the camera evenly to and fro,
  set anew in every frame, for measurements of a moving camera; without turn and speed it stops.
- **Frame burst:** `frameBurst` (`folder`, `frames` up to 60, 24; `rate` 60) writes every frame shown, one after the other, as `00w.png` (whole) or `01b.png` (in between). A screenshot asks for
  a whole frame and so can show neither. A running sweep starts anew and goes on by 1 / `rate` s a frame, so two bursts show the same places: compare with one taken with `worldLayer=false between=false`.
- **Ultra-lite:** `liteMode ultra=true|false` (the persisted mode), `worldLayer=` (holds only the world layer on or off), `layerSlices=`
  (1-16, 4), `layerMargin=` (0-0.25, 0.07), `layerKeep=` (true), `layerFrozen=` (no new pictures, to compare the warp with the real thing), `between=true|false` (frames in between), `betweenLayer=true|false` (the world layer's slices in them or in the whole frames), `betweenHeld=true` (every frame from the last whole one, to compare), `nearSearch=` and `sharpWarp=` (true; the parts of the warps' search), `restingFps=` (30, 0 off), `farSleep=` (true);
  `renderer.liteMode.worldLayer` and `renderer.liteMode.betweenFrames` (`frames`, and `reason`: why the last frame was a whole one); `worldLayer.metres` how far the camera may go on one picture; `renderer.liteMode.nearSearch`.
- **Lite mode:** `liteMode` with `enabled` (the whole persisted mode: graphics bundle plus lite path; off restores
  the stored settings), `renderPath` (only the viewport's lite path, at unchanged graphics settings, for A/B),
  `avatarPixels` (clustering cell in rendered pixels, 0 off, default 1.5), `avatarTriangles` / `avatarDraws`
  (full-detail avatar budgets, 0 no limit, defaults 200000 / 160; 1 / 1 turns all but one avatar into cards),
  `pixelCull` (smallest drawn batch radius in pixels, 0 the tier's own), `depthCards` (false: flat cards),
  `cardPoseThrottle` (false: cards are posed every tick), `visibleUploads` (false: world textures upload in arrival
  order as outside lite), `mipTail` (side in pixels of the last mip level of new array pages, 0 whole chains),
  `layerSeasoning` (true/false/lite: idle-frame seasoning of array layers), `directTextures` (false: textures are written through
  OpenGL), `surfaceMaps` (true: maps that lite does not read are loaded all the same), `demandUploads` (false: textures
  upload at the size they arrive in), `deferGeometry` (false: geometry of out-of-range objects loads on arrival), `avatarMorphs` (true: physics, blink, lip and hand
  morphs run as usual), `cadence` (rebuild cadence multiplier, 1-8, default 2.5), `deferTextures` (false: textures
  load on every object update as outside lite, and everything waiting is queued; start-up A/B
  `LIBFOPSLOP_LITE_DEFER_TEXTURES=0`), `demandDecode` (false: a deferred texture's first decode is at the tier
  cap again; start-up A/B `LIBFOPSLOP_LITE_DEMAND_DECODE=0`; textures wanted at 512 px or more come
  at 128 px first while a region is entered or 32 loads wait, and skins of avatars as well: `LIBFOPSLOP_COARSE_FIRST=0`), `textureScale` (0.125-1 factor on the projected
  size texture demand is chosen from, default 0.5, 1 = the usual buckets; start-up
  `LIBFOPSLOP_LITE_TEXTURE_SCALE`), `detail` (0-1 pins the scene detail level, negative returns it to the
  controller), `leafThinning` (-2, the default, lets the governor decide; -1 never thins, 0 always thins the leaf card
  sets of dense trees by the tree's size on screen, 8 those of every tree, 1-3 keep one set in two, three or
  four, 7 draws bare trees as a cost bound; a change re-tessellates the trees), `shading` (1, the default, the
  lite shading path; 0 the official shading; 2 texel and face colour only and 3 lite without fog, both cost
  bounds), `pointLights` (most local point lights wanted a frame, default 4), `flatFaces` (experiment, default
  0: 1 builds flat-faced prims without the official profile split in lite mode, 2 in every mode; it changes how
  coplanar prims resolve, see the renderer archive's ninth lite round) with `flatFaceSize` (longest prim side
  in metres it applies to, default 64),
  `resetStats`. `/status` `renderer.liteMode` has the switches (`cardPoseThrottle`, `cadenceScale`, `cardAvatars`
  = size of the published card set), `staticBuildMargin`, `wornDynamicAvatars` (avatars whose worn dynamic attachments
  are built, -1 outside lite), `fullAvatars`, `culledAttachments`, `detail` (the level in use),
  `detailOverride`, `detailReason` (`full`, `gpu-over-budget`, `cpu-over-budget`, `lowering`, `at-minimum`,
  `holding`, `recovering`, `headroom`), `detailAdjustments`, `leafThinning` (the setting), `leafThinningActive`
  (the level the trees are built with: -1 none, 0 dense trees, 8 every tree), `leafThinningChanges` (times the governor switched), `shading`, `pointLights`, `flatFaces`, `flatFacesActive` and `flatFaceMaximumSize`,
  `avatarCellPerMeter`, `simplifyCache` (hits, misses, entries) and `simplify` (triangles/vertices in and out,
  ranges simplified/unchanged, components kept/proxied, cumulative worker `milliseconds`). `timers` has
  `animationTickTotalMs` (cumulative wall time of the avatar animation tick), `animationCardSkipped` (ticks a
  carded avatar was not posed) and `animationLiteMorphSkips` (avatar ticks that skipped the physics simulation).

## Tools and fixture

- **Offline fixture:** `tools/start-world-fixture.ps1 -Port N` (default 18766; isolated `{}` settings).
  Switches/env: `-Avatars N` (`LIBFOPSLOP_WORLD_FIXTURE_AVATARS`, crowd arc 10–45 m; nearest wears a
  flexi), `_DENSITY` (N×N prim pairs, ≤128), `_PARTICLES`, `-Foliage`, `-Grab` (green/orange/red prims 300–302
  for ActiveCenter/NonPhysical/Locked), `-Alpha N` (glass pane stacks), `_MOVING`, `_EDIT`, `_UNIQUE_TEXTURES`.
  The fixture starts on the Chat tab and renders nothing until `selectWorld` (+ `activateWindow`).
  Blinks are held open so captures stay deterministic.
- **Render regression needs a fresh fixture.** Static cells keep the prim tessellation of the camera they were
  built from, and the run leaves the camera at its last view. Anything that rebuilds the static mesh afterwards (a
  quality 2 > 0 > 2 round trip, lite mode on and off) re-tessellates from there (2,841 > 2,781 static triangles)
  and the next run fails `reflection` and `beam`. Restart the fixture before comparing.
- **Render regression:** `tools/render-regression.ps1 -BaseUrl http://127.0.0.1:18766` captures six views
  (`default`, `water`, `mask`, `hud`, `reflection`, `beam`) with a frozen clock, particles off and a forced
  probe recapture, and compares with `agent-temp/render-baseline/`. `-UpdateBaseline` only after looking at
  the images; `-QualityLevel` (default 2) is part of the baseline; `<view>-alt.png` is an optional second
  accepted baseline.
- **Benchmarks:** `render-view-benchmark.ps1` (per-view pacing, `-Compare`, `-GpuTiming`),
  `benchmark-world-fixture.ps1`, `benchmark-live.ps1` (one JSON object; `-ColdObjectCache`, `-ColdDiskCache`,
  `-Location`), `interaction-benchmark.ps1`, `frame-hitches.ps1` (hitches of a load, see "Load smoothness"),
  `thread-cpu.ps1` (CPU by named OS thread), `ab-cycles.py` (two settings by processor time, resolves some 10 ms a second), `thread-states.ps1` (scheduler state of the UI thread while
  frames are late: running, ready or waiting, and who held the processors), `capture-ab.ps1` (before/after pixel diff around an action), `perf-ab.ps1`
  (interleaved A/B of two diagnostics states with drift-corrected differences and a verdict per metric; see
  "Measuring performance").
- **Window/UI helpers:** `tools/ui-window.ps1 list|read|invoke|capture|window` (list a process's windows, dump a
  dialog's controls or select a tab, invoke a control by automation name, desktop screenshot, one window by
  handle at physical size even behind other windows) for Avalonia UI
  the diagnostics server does not expose; `tools/image-diff.ps1` compares two existing PNGs.
- **GUI smoke:** `tools/gui-live-smoke.ps1` drives the real window through UI Automation with two smoke
  accounts; focused `-Only*` checks (ScriptDialog, InventoryCreate, PickTeleport, GroupLeave, GroupInfo,
  GroupModeration, GroupNotice, AboutLand, Map, LibraryActions, LandmarkTeleport, StaleLandmark, ProfileLeave,
  ProfileImage, Disconnect, GroupChat, Presence, PictureInfo). Fixtures live in `LibFopSLop.LiveTests`
  (`gui-script-fixture`, `gui-group-notice-fixture`, `gui-debug-chat-fixture`, `gui-peer-walk`, `gui-peer-away`,
  `gui-peer-pointat`, `gui-peer-reset`, `gui-peer-effects`). `gui-peer-console --target <viewer agent>` takes commands on standard input
  (`im`, `typing`, `lure`, `request`, `friend`, `rights <mask>`, `buddy`, `offer`, `conference`, `confsay`, `confaccept`, `confleave`, `quit`; `shop` puts up
  a box that takes money and is for sale for L$0, `price <L$>` changes that, `close` or `quit` deletes it: Sandbox Island only; `pay <text>` pays the
  viewer L$1) and prints
  what NopBot receives. `gui-peer-effects` prints every BEAM/POINT/SPHERE/SPIRAL
  row it receives for 150 s and passes once a SPHERE arrives; the GUI records each sent effect as a `viewer-effect`
  event. `gui-debug-chat-fixture` rezzes a self-deleting DEBUG_CHANNEL talker and so
  needs build-enabled land (Ahern and Dore are protected). `gui-peer-bump-maps` (second account) rezzes seventeen
  white cubes with legacy bump codes 1-17 for 300 s, then deletes them; run it in Sandbox Island. `gui-peer-sit-targets` rezzes three
  `llSitTarget` seats (plain, rotated with an offset target, linkset child) for 420 s; `gui-peer-sit-targets-cleanup`
  deletes seats and scripts a failed run left. If incoming checks fail, check the first account has not muted the second.

## Measuring performance

- Reset, run 5–10 s, read: `do resetPerformance` → `/status.renderer.frameTiming` (600-frame p50/p95),
  `stagesAverage` (check `stageSamples`), `runtime.window` (alloc/s, GC), `/frames?count=240`, `frame-hitch`
  events. `benchmark` does it in one call; `sl.ps1 perf` too.
- The development laptop (Intel Iris Xe) throttles: live numbers swing 3–4x with `% Processor Performance`.
  Compare builds back to back or on the fixture.
- A window that is not in front draws at the full rate under diagnostics; a minimised one at 5 FPS for 30 s, then not at all.
- Never measure pacing with `gpuTiming` on: ANGLE blocks on query reads (render 2.2 → 7.7 ms, 30 FPS lock).
  Use `gpuStagesAverage` over a reset window for GPU A/Bs. It also changes buffer behaviour: the flexible-upload
  stall (AR10b) did not happen with it on.
- GPU load without queries: GPU busy ms per frame = the process's 3D engine utilisation (the `GPU Engine`
  performance counter, `engtype_3D`, summed over the viewer's PID) x the frame interval. CPU-side timers and even
  `gpuStagesAverage` can mirror CPU submission time when the GPU is not the limiter; this product does not. Hide a
  class of geometry (`avatarDebug hideClassic hideWorn`) and read it again to get that class's GPU cost.
- Weak-GPU simulation: at 60 FPS with head-room the laptop GPU clocks down and neither stage queries nor
  utilisation say what a change costs. `gpuStress repeat=n` draws the sky and the main scene pass n times (depth
  cleared between; blended surfaces composite n times, so the picture is wrong) until the frame is past one
  refresh; then FPS and busy ms (utilisation x interval) follow the scene pass. Turn dynamic resolution off
  first (`dynamicResolution enabled=false source=gpu`), hold the load 20 s before reading (the first readings
  under a new load are 30-40% slow), and alternate baseline and variant several times: the live baseline swung
  24-37 ms within minutes at repeat 5, so effects under ~20% are not resolvable live by hand; use
  `tools/perf-ab.ps1` (below). `debugView` 2/3 are not a shading-cost bound (their variants keep every path;
  re-measured with the scene split, mode 3 made every part of the pass 4-10% slower, the depth pre-pass included).
  The reason: a uniform test around an early `return` is flattened by ANGLE's HLSL when implicit-derivative
  samples follow it, so the whole shader still runs. A shading experiment only bounds anything when its switch
  is a shader variant constant (`GlProgramVariants.cs`: a key bit, then `constants[...]` in `SpecializeFragment`),
  as `liteMode shading=2|3` are.
- **GPU ballast** (`gpuStress ballast=n`, `Controls/WorldViewport.GpuBallast.cs`): the better weak-GPU stand-in.
  n full-screen draws of an arithmetic loop into a private 1024 x 1024 target before the frame's own work:
  about 1.6 ms of GPU a draw on Iris Xe and almost no CPU, so the GPU runs at full clock and the frame stays
  GPU-bound even in lite, where `repeat=5` makes the render callback the limit. Lite Bonifacio crowd view:
  ballast 4 gives 57.8 FPS, 8 gives 43, 16 gives 27, 32 gives 18.5; pick n for 30-45 FPS. The picture is
  unchanged. Under ballast the render callback's CPU ms (6-19) is the thread blocked on the GPU, not work, the
  scene split's parts are per frame (no division) and comparable between runs, and FPS still swings with the
  package throttle, so compare split parts or use `perf-ab.ps1 -Ballast 8`. `renderer.gpuSceneSplit.ballastDraws`.
- **Geometry-stage cost of a program** (`opaqueStaticExperiment mode=4..8`, under ballast with the scene split
  on): the opaque arena batches are drawn once more, depth-rejected and colour-masked, so nothing is shaded or
  written, and that redraw is timed as the `StaticDepth` part (experiment modes run without the depth
  pre-pass). Mode 5 uses the depth-only pre-pass program (the floor), mode 4 the colour program, modes 6-8
  probe programs (`Controls/WorldViewport.VertexStageProbe.cs`: four outputs, two outputs, the world shader's
  nine with a `flat` one). Mode 4 over mode 5 was 3.0 while the world shader had a flat varying and is 1.0 now.
- **Scene pass GPU split** (`gpuSceneSplit`, `tools/sl.ps1 gpusplit`, `Controls/WorldViewport.GpuSceneSplit.cs`):
  what the main scene pass spends its GPU time on, from one run instead of hiding one class at a time. On a
  sampled frame every draw is classed (`Other`, `StaticDepth`, `MaskedDepth`, `StaticOpaque`, `StaticMasked`,
  `Terrain`, `DynamicOpaque`, `OwnAvatar`, `RemoteAvatars`, `Cards`, `Blend`, `AvatarBlend`, `Water`,
  `Particles`, `Sky` for the late sky) and each run of one class gets its own timer query; `renderer.gpuSceneSplit.parts` has mean
  `milliseconds` per sampled frame, `share`, `cpuMilliseconds` (the render thread's time between the same switch
  points) and `segments` (runs a frame), since the last `resetPerformance`. Things to know:
  - A sampled frame has no stage queries and no dynamic resolution sample (one timer target), and its query calls
    cost render-thread time under ANGLE: about 0.3 ms a switch, ~10 ms for the ~30 switches of a lite Bonifacio
    frame (`queryCpuMilliseconds`; `cpuMilliseconds` excludes it). Never read FPS or pacing with it on at
    `every=1`; the default samples one frame in four.
  - Under `gpuStress` a part is drawn `stressRepeat` times, so divide by it (`gpusplit` prints the per-pass
    figure). Without stress at 60 FPS the GPU clocks down and milliseconds stretch; the shares still hold.
  - A part's GPU time includes any wait for the render thread inside it. A part with far more GPU than CPU time
    is real GPU work; one with about as much CPU as GPU time (avatar draws on a throttled processor) may be
    submission. Under stress the CPU column shows where the driver blocks the thread, not what the draws cost.
  - With lite shading in, `gpuStress repeat=5` makes the lite frame CPU-bound in the render callback (31-33 ms
    of a 42 ms frame in the Bonifacio crowd view), so its GPU figures include waiting. Ask pixel-against-geometry
    questions unstressed with the dynamic resolution pinned off: `perf-ab.ps1 -A 'renderScale scale=1'
    -B 'renderScale scale=0.5' -Split` (the action clamps to 0.5-1). That reading: a quarter of the pixels takes
    23% off the lite scene pass and 14% off static opaque; the rest is geometry.
  - First reading, lite Bonifacio crowd view, per pass at full clock: static opaque 1.6 ms (35%), static masked
    1.1 + 0.25 ms depth (29%: tree leaves), remote avatars 0.7 ms (14%), blend 0.23 + avatar blend 0.21 ms,
    terrain 0.16-0.2 ms, static depth 0.2 ms, water 0.16 ms, cards 0.04 ms.
- **Interleaved A/B** (`tools/perf-ab.ps1 -A '<action>' -B '<action>' [-Stress n] [-Split] [-Rounds 3]
  [-Seconds 6] [-Settle 3]`): alternates two diagnostics states (A B A B ... A), measures each window the same
  way (FPS, interval, render CPU, process CPU, GPU busy ms, CPU clock, triangles, draws, allocation, and with
  `-Split` every scene part's GPU and CPU ms) and compares each B window with the mean of the A windows on
  either side, which cancels linear thermal drift. Per metric it prints the median difference, each round's
  difference, the largest movement of the baseline itself (`drift %`) and a verdict: `resolved` (every round
  the same way and more than the baseline moved), `same sign`, or `noise`. `-Stress n` holds `gpuStress`, turns
  the dynamic resolution off for the run and warms up 20 s; `-Ballast n` does the same with `gpuStress ballast=n`
  and is the one to use for GPU questions (8 in lite Bonifacio). Use `-Settle 8` or more when the switch rebuilds
  meshes. A falling `cpu clock %` column is the package throttling. Treat a lone `resolved` on a noisy metric
  (allocation, process CPU) with three rounds as chance.
- Crowds are GPU geometry-bound on this laptop: about 6 ns of GPU time per submitted avatar triangle before any
  skinning or shading, so `autoTune.remoteTrianglesPerFrame` (triangles per frame by pass: opaque, blend, glow,
  reflection, probe, exclusion, shadow) predicts avatar cost better than draw counts or resolution.
  `autoTune.drawClasses` splits main-pass draws by what changed before them (uniforms only, texture, variant,
  variant and texture) with microseconds per draw, and `autoTune.drawUniformWrites` buckets the uniforms-only
  draws by uniform writes.
- 33 ms frames with a cheap CPU render usually mean the GPU cost is over one refresh (check the counter below), less often the compositor
  (`animationFrameIntervalMilliseconds` > 20); `renderPump` is only a manual probe; `frameCap` 57/58 makes it
  worse.
- **No `flat` varyings, and no unread vertex outputs.** OpenGL takes a flat varying from a triangle's last
  vertex and Direct3D from its first, so ANGLE's Direct3D 11 back end adds a geometry shader to any program that
  declares one, for every draw. One `flat out float` in the world shader made the geometry stages of every world
  draw cost three times as much (lite scene pass 4.0 > 2.85 ms, remote avatars -55%; archive, "Lite mode, tenth
  round"). Give all three vertices of a triangle the same value and use a smooth varying
  (`ShaderVariantTests.WorldShadersDeclareNoFlatVarying`). Attributes read and varyings written for nobody also
  cost: the world vertex stage is specialised per variant (`GlProgramVariantGroup.SpecializeVertex`: no skin
  palette for unskinned draws, no extra texture coordinate sets or particle branch when every map reads set 0
  (key bit 28, render mode 0), no layer lookup without an array page). A new vertex input or output of the world
  shader belongs behind such a bit; check with `opaqueStaticExperiment mode=4` against `5`.
- ANGLE cost model: a texture-binding change costs ~10–16 µs inside the next draw vs ~2–4 µs for uniforms only,
  and each active sampler adds ≈0.35–0.9 µs per texture-changing draw. Drive down `drawStats.textureBindCalls`
  and active samplers: `renderer.frameLoop.shaderVariants.group` lists each variant's active samplers, draws,
  and program switches per pass (`switchesByPass`; its `keyBits` count, per variant-key bit, the switches where
  that bit differed, `renderMode`, and `uber` for switches to or from the whole program or its stand-in). A sampler is only dropped
  when its reference folds away completely (a lone constant `if` or a preprocessor block; `CONST && uniform` keeps it).
- `/frames` splits every frame into stages; `otherMs` is the render time no timed stage covers (its parts:
  `preMs` frame start to the sky stage, `setupMs` camera/light setup, `overlayMs` the post-scene overlay block
  including `glowMaskMs`), `probeMs` and `mirrorMs` the reflection-probe and mirror/water-reflection captures.
  `shadowMs` includes `spotShadowMs`; `shadowTiles` counts directional tiles captured that frame and
  `shadowFills` those that redrew their static layer (`frameLoop.shadowCascades.staticCache` has the lifetime
  fill/restore costs, draw counts and invalidation sources).
  `frame` is the rendered-frame number (the `screenshot` event records the same number for its pixels),
  `kindBatches` the main-view draws per category (static, self avatar, remote avatars, dynamic/flexible,
  transparent) and `kindTriangles` the first four's triangles; `eye` (render space) and `frameOrigin` (the scene's
  cumulative region-crossing translation) show whether a frame's camera and static cells agree across a crossing
  (`meshBuilds.staticCellRebases` and `rebasedStaticCellsRetired` count the cells re-based and later retired);
  `occludedCells`, `cellReplacements`,
  `textureUploads` and `textureEvictions` count those events in the frame. `meshUploadSplitMs` splits `meshUploadMs`
  into static builds/cell installs, self avatar, remote avatars (with the arena frame advance and idle texture
  eviction), flexible, skin palettes, alpha-mode refresh and HUD; `meshBuilds.hud` has the HUD rescan totals
  (`scans`, `rebuilds`, `captureMs`, `signatureMs`, `buildMs`, scene-lock `captureLockWaitMs`/`captureLockHoldMs`).
  `meshBuilds.flexibleSchedule` counts flexible simulator requests since login under the official `doIdleUpdate`
  schedule: `stepped`, `skipped` (update period not reached, last path reused) and `frozen` (256 px or less).
  `/status` `renderer.frameLoop` totals since start: `flexibleUploadSplitMs` (buffer writes, texture-id
  collection, missing-texture enqueue), `textureRefill` (`sweeps`, `arrivalChecks`, `activeIdRebuilds`),
  `alphaRefresh` (`full`/`arrivals` walks, `pendingSkips`, `versionMs`, `collectMs`, `fullWalkMs`,
  `pendingWalkMs`, `arrivalWalkMs`) and `textureUploadSplitMs` (idle trim, bias update, refill sweeps, arrival
  refills, upload loop, active-id rebuilds) and `staticStageSplitMs` (static build apply, whole-mesh streaming,
  cell uploads, buffer release) with `staticStageApplies`, and `staticApplySplitMs` (particle sync, selection
  prune, texture ids, texture enqueue, cell cleanup).
  `frame - ceil(render / refresh)` is the real non-render time; the rest of the interval is vsync wait.
- One-frame flicker: take screenshots in a loop (`/screenshot.png`, ~4/s), diff consecutive images (the
  `RenderRegressionDiff` helper in `tools/render-regression.ps1`) and keep images that differ from both
  neighbours. Map them to frames with `/events?category=screenshot` (`frame`) and read those frames in `/frames`.
  If the draw counts match the neighbours, run the `glStateTrace` action: it records the real GL state
  (blend, depth, cull, colour mask, program, framebuffer) at the start of the main static pass and before
  each alpha list, under `renderer.frameLoop.glStateTrace` with the frames each distinct state was seen on.
- CPU profile of the UI thread: `dotnet-trace collect -p <pid> --profile dotnet-sampled-thread-time --duration
  00:00:00:20`, then `dotnet-trace convert --format speedscope <file>.nettrace` and sum sample weights per
  stack for the UI thread (the thread with the most samples). Native ANGLE time is charged to the managed
  caller (for example `DrawBatch` self time is mostly `glDrawElements`). `--profile cpu-sampling` is Linux-only.
- `renderScale 0.5` barely changing FPS means CPU-submission/upload bound, not raster bound.
- Crowd/streaming performance is measured in **London City (128,128,25)**: ~60 avatars, 7,500+ objects
  (`teleportRegionByName {name, positionX, positionY, positionZ}`; a refusal answers 409 with the
  simulator's reason in `detail`/`alertId`, `no_host` for a region that is offline, and the same in the
  `input` event. A login to an offline region lands somewhere else: check `session.region` before measuring). A fresh arrival keeps streaming for
  minutes; compare the same seconds-after-arrival window. Check `% Processor Performance` first.
- Environment switches for A/B: `LIBFOPSLOP_KEEP_TEXTURE_PAYLOADS=1` (keep CPU texture payloads after upload),
  `LIBFOPSLOP_IDLE_TEXTURE_SECONDS` (idle GPU texture eviction, 0 off), `LIBFOPSLOP_AUX_PASS_SHARE=1` (no
  probe/spot-shadow duty cycle), `LIBFOPSLOP_WORK_PRIORITY=low` (background jobs below normal priority),
  `LIBFOPSLOP_SHADER_VARIANTS=0` (whole shader only, the stand-in until it is compiled), `LIBFOPSLOP_SHADER_COMPILES=n` (programs compiling at once), `LIBFOPSLOP_SHADER_BUILDER=0` (phones: compile between frames, not on the builder's thread), `LIBFOPSLOP_SHADER_VARIANT_POLICY=sticky`,
  `LIBFOPSLOP_UNIFORM_VALUE_COMPARE=off` (every uniform set bumps its version and replays on a variant switch),
  `LIBFOPSLOP_MESH_VERTEX_CACHE=0` (mesh faces keep asset triangle order), `LIBFOPSLOP_AVATAR_HIDDEN_FACES=keep`
  (never-drawn faces stay in remote avatar builds), `LIBFOPSLOP_RIGGED_GLOW=immediate` (rigged glow redrawn per
  face), `LIBFOPSLOP_FLEXIBLE_BUFFER_RING=1..4` (flexible upload buffer sets),
  `LIBFOPSLOP_STATIC_MULTI_DRAW=0`, `LIBFOPSLOP_TEXTURE_STORAGE=1` (immutable compressed storage),
  `LIBFOPSLOP_TERRAIN_STITCH=0` (no terrain LOD edge stitching; the seams show at a distance),
  `LIBFOPSLOP_STATIC_LAYER_MERGE=0` (no layer-merge groups or vertex slots), `LIBFOPSLOP_STATIC_CELL_PATCH=0`
  (whole-cell uploads), `LIBFOPSLOP_TEXTURE_ARRAY_COMPACTION=0` (no texture-array page drains;
  `textureCache.textureArrays.allocator` `drainsStarted`/`drainsCompleted`/`drainsAbandoned`/`drainReclaimedBytes`,
  per-shape `pageUse`), `LIBFOPSLOP_GPU_TEXTURE_MB=<n>` (fixed GPU texture budget for budget, bias and compaction
  tests; `textureCache.gpuTextureBiasHeldForDrain` counts bias steps held while a drain runs), `LIBFOPSLOP_STATIC_TINT_BAKE=0` (static
  face tints stay on the material instead of the vertex colour), `LIBFOPSLOP_MERGE_CENSUS=1`
  (allocates about 60 MB/s by itself, so no frame times or allocation figures with it on;
  `meshBuilds.drawStats.mergeCensus`: opaque arena draws and how many would remain if same-page batches that
  differ only in base texture and tint merged; `memberRunDraws`/`groupPages`/`groupShapes`/`groups` count layer-merge
  runs, distinct (group, page), (group, texture shape) and groups; `gapOtherShape`/`gapSameShape`/`gapUnarrayed`/
  `gapOther` say why runs broke at an index gap: a member of another texture shape, the same shape in another page,
  a texture without an array layer, or the bridge's distance limit),
  `DOTNET_gcServer=0` (workstation GC; the viewer runs server GC). `/status.runtime` has the GC counts and
  `pauseTimePercent`, `processId`, `processors` and `jit` (methods compiled, compile time on all threads, IL bytes,
  `tieredPgo`). `DOTNET_TieredPGO=1` (dynamic PGO, off in the project file: it doubled the JIT's CPU during a load
  and the hitches with it, for no measurable gain once warm; `renderer-todo` archive, lite eleventh round). `LIBFOPSLOP_UI_PRIORITY` (render thread priority: lowest, belowNormal, normal, aboveNormal, highest; default aboveNormal, belowNormal with one or two processors),
  `LIBFOPSLOP_FRAME_PRIORITY=low|default` (forces or disables the one-or-two-processor thread priorities, see "Frame thread priorities" below),
  `LIBFOPSLOP_SHADOW_STATIC_CACHE=0`, `LIBFOPSLOP_NORMAL_BYTES3=1`, `LIBFOPSLOP_VOICE_RECEIVE_POOL=1` (voice
  receive on the thread pool instead of its own thread), `LIBFOPSLOP_MESH_BUFFERS_DYNAMIC=1` (avatar,
  flexible, HUD and sorted-transparent buffers back to DYNAMIC_DRAW, which ANGLE streams on every draw), `LIBFOPSLOP_REMOTE_OVERLAY_PARTS=0` (merge the
  remote overlay's vertices into one array again instead of referencing the cached avatar fragments;
  `activeRemoteAvatarParted` in `meshBuilds` says which is active), `LIBFOPSLOP_SECONDARY_PASS_CULL=0` (probe,
  mirror and water-reflection passes cull small batches against the window height instead of their own
  64–512 px target), `LIBFOPSLOP_REMOTE_CONTENT_REUSE=0` (re-upload
  a rebuilt remote avatar even when its bytes did not change), `LIBFOPSLOP_REMOTE_DIRECT_SOURCES=0` (copy cached fragments' packed bytes into one
  mesh-sized staging array before the remote upload instead of writing each avatar from its fragment;
  `meshBuilds.remoteAvatarArena.packBufferBytes` shows the retained staging array),
  `LIBFOPSLOP_DEPTH_PREPASS=0` (no static opaque depth pre-pass; `meshBuilds.staticArena.lastDepthPrepassRanges`),
  `LIBFOPSLOP_MASKED_DEPTH_PREPASS=0` (no depth pre-pass for alpha-masked static batches; they are drawn one by
  one with the shadow program at their cutoff plus 0.02, so depth is only laid where the colour pass keeps the
  fragment; `meshBuilds.staticArena.lastMaskedDepthPrepassBatches`), `LIBFOPSLOP_GPU_SCENE_SPLIT=1` (scene pass
  GPU split on from start-up), `LIBFOPSLOP_LITE_SHADING=0` (lite mode keeps the official shading),
  `LIBFOPSLOP_CRASH_FATAL=1` (an exception that reaches the dispatcher ends the process instead of being reported and survived),
  `LIBFOPSLOP_LATE_SKY=0` (sky drawn first over the whole target), `LIBFOPSLOP_LITE_BUILD_MARGIN=<metres>` (lite mode's
  static build ring beyond the draw distance, default 16), `LIBFOPSLOP_FLAT_MERGE_LAYER=1` (the world
  shader's merge-layer varying `flat` again, which gives every world draw ANGLE's geometry shader: only for
  measuring what that cost), `LIBFOPSLOP_LITE_FLAT_FACES=1` (the flat
  faces experiment on in lite mode),
  `LIBFOPSLOP_SHADOW_MULTIDRAW=0` (per-cell opaque shadow caster runs instead of arena multi-draws),
  `LIBFOPSLOP_SHADOW_STATIC_REFILL_MS` (static shadow tile refill pacing, default 2000),
  `LIBFOPSLOP_SHADOW_AVATAR_SMALL_CULL=0` (draw sub-texel remote-avatar shadow casters),
  `LIBFOPSLOP_ARENA_SETTLING=0` and `LIBFOPSLOP_STAGED_ARENA_WRITES=0` (arenas keep their size and second copy; every write takes the whole arena),
  `LIBFOPSLOP_STATIC_ARENA_VERTICES=<n>` (initial static arena vertex capacity, A/B for arena write cost),
  `LIBFOPSLOP_IDLE_TEXTURE_SECONDS=<s>` (seconds an undrawn texture keeps its held payload, default 20, 0 keeps
  them; `/memory` `scene.idleInactiveEvicted`/`idleInactiveBytesEvicted`/`inactiveEvictedReactivated`, and
  `orphanedChainsReleased`/`orphanedChainBytesReleased` for the chains of records the memory trim, the store limit or a newer version
  removed, `idleInactiveChainsReleased`/`idleInactiveChainBytesReleased` for the compressed chains the eviction drops in
  place for every holder, `LIBFOPSLOP_EVICTED_TEXTURE_CHAINS=keep` to leave them; the JPEG2000 sample
  pool also drops after 15 s without a decode, `scene.decoderPoolIdleTrims`),
  `LIBFOPSLOP_SCENE_GLOW=0` (glow suppression as a separate redraw pass instead of in the alpha blend;
  `meshBuilds.drawStats.transparentOrder.sceneGlowLastFrame`; `sceneGlowPlannedFrames`/`sceneGlowWaterFallbackFrames`
  count main-view frames that planned in-pass glow and those that kept the separate pass because the water-exclusion
  mask borrowed the scene alpha),
  `LIBFOPSLOP_PRESENT=copy` (the framework's copies of the world picture on its way to the window),
  `LIBFOPSLOP_COMPOSITION=lowlatency|dcomp|winui|redirection|swapchain|default` (Win32 composition mode; unset
  is `lowlatency` with one or two processors or with lite mode saved on, and Avalonia's default otherwise; `Program.ApplyCompositionOverride`). Cached avatar fragments
  settled for 5 s keep only their packed GPU bytes plus a 12-byte tag per vertex: `/status` memory
  `avatarFragmentsCompacted` and `avatarFragmentCompactedBytes`. AR9 fragment-cache counters (`/memory` render
  block): `avatarFragmentsRefreshed` (material-only changes that re-resolved group materials on the cached geometry)
  and `avatarFragmentRefreshRefused` (`settings`, `body`, `wornList`, `prim`, `faces`); `avatarFragmentArrayReuseHits`/
  `Misses` and `avatarFragmentsHot` (avatars rebuilt again within 20 s keep unpacked arrays for reuse);
  `avatarFragmentStoredFirst`/`StoredAfterPrune`, `avatarFragmentPrunedExpired`/`PrunedBudget` and
  `avatarFragmentClearsEpoch`/`ClearsFilters` (whole-cache clears; an epoch clear rebuilds the crowd). `/status`
  `renderer.meshBuilds`: `remoteAvatarPackedAdopted`/`Differed`/`AdoptedBytes` (a rebuilt fragment whose packed bytes
  equal its predecessor's keeps that array) and, under `remoteAvatarArena`, `chunkFragmentRents`/`RentHits`/
  `PooledBytes` (pooled chunk arrays of split avatars), `overlayStageMilliseconds` (cumulative build time: `setup`,
  `units`, `append`, `toMesh`, and `prepare` for packing/content hashing) and `overlayStageAllocatedBytes` (overlay-build allocation by
  stage: `setup`, `units`, `append`, `toMesh` on the building thread; `unitSetup`, `unitBody`, `unitAttachments`,
  `unitCapture` on every thread, self-avatar builds included).
- Live heap by type: `dotnet run -c Release --project tools/heapwalk -- <pid> 3 <top> --types` lists every live
  type by bytes and count (start here, then ask for owner chains of the types that matter).
- Heap ownership: `dotnet run -c Release --project tools/heapwalk -- <pid> [depth] [top] [types...]` attaches
  ClrMD (Microsoft.Diagnostics.Runtime) to a live viewer, marks live objects from the GC roots and sums each
  array type by its owner chain; `dotnet-gcdump report` only gives per-type totals. The viewer is suspended
  during the walk (about 20 s for 2 M objects). It is not part of `LibFopSLop.slnx`. `--without=<type part>` leaves out what only such
  objects hold: `--without=Controls.WorldView --without=GpuStaticCell` shows what would outlive the 3D view.
- Heap of the phone: build with `-p:PhoneTest=true -p:DiagnosticAddress=127.0.0.1 -p:DiagnosticPort=9000
  -p:DiagnosticSuspend=false -p:DiagnosticListenMode=connect`, `adb reverse tcp:9000 tcp:9001`, run Microsoft's
  `dotnet-dsrouter server-server -ipcs <name> -tcps 127.0.0.1:9001` before the app starts, then `dotnet-gcdump collect
  --diagnostic-port <name>,connect -o x.gcdump`. Its report has only totals by type; the file has the references too
  (`Graphs.MemoryGraph` in the tool's own `dotnet-gcdump.dll`).
- Allocation and CPU stacks: capture with `dotnet-trace collect -p <pid> --providers
  'Microsoft-DotNETCore-SampleProfiler,Microsoft-Windows-DotNETRuntime:0x1:5' --duration 00:00:00:15 -o x.nettrace`
  (GC allocation ticks with stacks plus CPU samples), then `dotnet run -c Release --project tools/tracewalk --
  alloc|cpu x.nettrace [top] [frameFilter]` (`alloc` ends with the large-object share by type and owner:
  the large-object heap is only collected with gen2, so what allocates there sets how often that runs). It
  charges each allocation or sample to the innermost LibFopSLop frames, so pooled-list growth and the thread pool's anonymous workers show who caused them (`/allocations`
  only knows types and named threads). CPU samples include idle waits (`LowLevelLifoSemaphore.Block`,
  `WaitForMultipleObjects`); read the LibFopSLop inclusive list. A filter of the form `"!A|B"` keeps only stacks
  with no frame containing A or B and no idle leaf (`cpu x.nettrace 40 "!WorldWorkBudgetCore|Program.Main"` is the
  work that runs outside the budget and off the UI thread). `tracewalk -- gc x.nettrace` lists every stop of the
  managed threads with the time to bring them to a safe point, the time stopped and the collection it was for,
  then what started each collection (`AllocSmall`, `AllocLarge`: a background gen2 collection started by
  `AllocLarge` is the large-object heap filling), how long background collections ran, and the bytes promoted
  at each one. `tracewalk -- gcphases x.nettrace` (trace level 5) splits the stops by server-collector phase
  (mark by root kind, plan, relocate, compact). `tracewalk -- survive x.nettrace [top]` (providers
  `Microsoft-Windows-DotNETRuntime:0x400001:5`) follows sampled allocations through the collector's move and
  survival events and lists what is copied out of gen0 and gen1 by type and owner; `tracewalk -- events
  x.nettrace` counts events by name. The stop is not proportional to promoted bytes (archive, fifteenth lite
  round): do not judge a change by promoted bytes alone.
  Samples are wall time, taken at safe points, and each sample suspends the runtime: a thread returning from
  a system call waits for the suspension to end and the wait is charged to the calling method, so code that
  makes many short system calls (file opens: 63% of pool samples for 1.1 s of real time) looks several times
  heavier than it is. Time such code with a stopwatch counter (`loadTimeline.cacheFileOpens`). A cheap method that contains a safe point (a call in a tight
  loop, such as `WorldWorkBudget.Checkpoint`) collects the samples of the code around it, and the profiler's
  own thread shows up as CPU in `thread-cpu`. Nothing else may use the machine during a timed session: a
  second agent searching the repository turned a 10-14 s hitch total into 36.6 s at lower process CPU. Counts
  (uploads, decodes, `workBudget.origins`) stay usable then; times do not. `tracewalk -- threads x.nettrace [top]` lists
  each OS thread with its outermost LibFopSLop frame and most frequent leaves: join the thread ids with per-thread
  CPU time (`(Get-Process -Id <pid>).Threads`, id and `TotalProcessorTime` before and after) to see which
  threads really burn CPU; a busy thread with no managed samples is native (driver, ANGLE, GC), and
  `tools/thread-cpu.ps1 [-Seconds n]` names those: CPU per OS thread with the runtime's thread descriptions
  (".NET Tiered JIT", ".NET Server GC", ".NET TP Worker") or the module an unnamed thread started in
  (`[igd10um64xe.DLL]` is the Intel driver). To compare two settings do not use its windows: the clock swings by a third
  within seconds. `python tools/ab-cycles.py "liteMode joined=false" "liteMode joined=true"` switches every second or two in
  random order and reads cycle counters: mean difference with its standard error for the process, UI, compositor and driver
  threads. A stage timer alone does not show what a change costs the other threads. `tracewalk -- stacks x.nettrace [top] [method] [threadId]` prints
  full stacks (14 frames) for a method or thread, which is how to find who holds a lock another thread waits
  for. `tracewalk -- gaps x.nettrace [top] [marker=OnOpenGlRender] [minMs=50]` lists what the UI thread was in
  during stretches without the render callback, with runtime suspensions by reason and GC counts when the
  capture adds `Microsoft-Windows-DotNETRuntime:0x1:4`; use 100 ms or more (samples are about 6 ms apart) and
  distrust weights right after an unsampled stretch. On one or two processors the sample profiler itself
  distorts timing (10,412 suspensions, 13.4 s of a 40 s trace): take who-blocks-whom from a trace and
  durations from untraced runs. Uses
  Microsoft.Diagnostics.Tracing.TraceEvent; not part of `LibFopSLop.slnx`.
- Churn counters (`/status`): `meshBuilds.remoteAvatarBuildReasons` and `lastRemoteAvatarReason` (what triggered
  each remote overlay rebuild); `scene.updates.AvatarGeometryUpdateFields` (worn-object updates that invalidated
  their owner's fragment, by first changed field) with `LastAvatarGeometryUpdateDetail` (the sub-values of the
  last change per field); `drawStats.textureBindCallsByUnit` (binds per sampler unit; unit 0 is base colour);
  `textureCache.uploadFailures` (textures whose GL upload raised an error, with their shape);
  `textureCache.gpuTextureBias` with `gpuTextureBiasIncreases`/`Decreases`, `gpuTexturesOverCapDetail` (active textures
  still above their bias cap: unresolved, payload released, present, RGBA-only, queued, deferred) and
  `gpuTextureResolutionReductions` (the last-resort global halving);
  `loadTimeline.jpeg2000DecodesBySize` (decodes and their milliseconds by the size asked for, skins apart) and
  `loadTimeline.coarseStarts` (textures and skins that came coarse first), `loadTimeline.objectAdds` (object rows the library reported as new since login; a region whose circuit restarted
  resends every object, so a crossing shows up here as a burst), `loadTimeline.textureRepeatedLoads` (assets read from the disk cache or decoded more than once),
  `loadTimeline.textureLoadTrace` (first load of each world texture from request to first GPU upload, last 4,096
  arrivals, p50/p90/mean ms per stage, split into `network` and `cache` loads: `queue` waiting for a download slot,
  `probe` disk-cache reads before the fetch or the whole cache load, `fetch`, `decodeWait`, `decode`, `handoff` to
  the scene, `referenced` until a drawn mesh queues it for upload, `upload` queue to GPU, `total`),
  `textureCacheLaneStarts`/`textureCacheLaneNetworkFetches` (loads routed to the disk-cache lane because the decoded
  cache index lists the asset, and lane loads that missed and went back to the network queue),
  `textureDiskCacheIndexedAssets`, `textureDiskCacheReads` (`hits`, `notFound`, `skipped` by the per-dimension index,
  `rejected`, `slimRejected`, `failed`, `indexReady`; `fromLarger` = served from the smaller levels of an entry stored larger) and `textureLowerCacheHits` (first loads served from a smaller
  cached decode and refined later), `textureDownloadWindow`/`textureActiveDownloads` (adaptive network fetch window,
  4-32, and fetches in flight; a slot is released when its fetch completes) and `textureAwaitingDecode` (fetched
  codestreams waiting for or in a decode; new fetches wait above 48). `LIBFOPSLOP_TEXTURE_FETCH_SLOTS=legacy` holds
  slots through the decode with a 4-16 window (the behaviour before 2026-12-17, for A/B runs).
  `LIBFOPSLOP_DECODED_TEXTURE_CACHE_MB` sets the decoded texture cache size (default
  4096); `LIBFOPSLOP_DECODED_TEXTURE_CACHE_DIR` and `LIBFOPSLOP_ASSET_CACHE_DIR` point the caches elsewhere (a fresh
  directory gives a cold-cache run),
  `textureInactiveLoadsSkipped` and `textureInactiveReactivated` (object updates that skipped a texture evicted
  while undrawn, and those reloaded once drawn); `textureLiteDeferred`, `textureLiteDeferredActivated` and
  `textureLiteDeferredWaiting` (lite mode: distinct textures whose first load was held back, those a built mesh
  then referenced, and those still waiting); `textureLiteDemandStarts` and `textureLiteDemandUnknown` (deferred
  loads started at their demand bucket, and those the demand scan had not sized within 5 s, which start at the
  cap), `textureLiteDemandHeld` and `textureLiteDemandWaiting` (loads that waited for the scan, and those
  waiting now), `textureLiteDemandScale`;
  `textureLoadSources` (texture load requests by the path that queued them: `facePrioritized`, `face`,
  `particleLight`, `legacyMaps`, `terrain`, `repair`, `reload`; a counter that keeps climbing after the scene
  has settled names the requester; in lite `reload` is mostly first loads, which arrive through the reload
  requests once a built mesh uses the texture, and `particleLight` counts object updates, not loads);
  `renderer.textureCache.activeTextureSources` (which built meshes keep textures active and so loaded:
  `staticCells`, `remoteAvatars`, `selfAvatar`, `flexible`, `hud`, `environment`; the sets overlap);
  `renderer.meshBuilds.buildRing` (last static build: `objects` inside the build ring, `beyond` it, and
  `reachOnly`, those kept only because their size reaches into it) and `renderer.meshBuilds.buildTimeMs`
  (worker wall time spent in each mesh builder since start: `staticCells`, `dynamic`, `remoteAvatars`,
  `selfAvatar`; read it twice and divide the difference by the time between for the share of a processor the
  rebuild cadences cost, 42-45% in London City on two processors before the twelfth lite round and about 15%
  after); `renderer.meshBuilds.dynamicCensus` (objects and vertices of the last dynamic build by the reason the
  object is in it: `flexible`, `moving`, `animesh`, `wornAnimated`); `timers.animationStageTotalMs` (`prep`,
  `avatars`, `publish` summed since start: read twice for the animation tick's share of a processor and its
  split), `timers.animationPosedAvatars` and `timers.animationAttachmentChildRefreshes` (avatars posed, and
  avatars whose attachment children were recomposed because their worn list changed between poses),
  `timers.animationAttachmentFramesCopied` (avatars whose worn things' transforms were written into the published table)
  and `timers.animationWornListChanges` (ticks on which some worn object's record had changed);
  `renderer.textureCache.textureArrays` `freshWriteMs`/`reusedWriteMs` (array-layer write time into layers never
  written and into layers another texture left; a reused layer costs several times more),
  `freshFirstLevelMs`/`reusedFirstLevelMs` (the first mip level's call within them) and `slowWrites` (writes of
  16 ms or more by kind: `count`, `ms`, `slowestCallMs` = the single slowest mip-level call of each summed,
  `slowestCallWasFirstLevel`, `longestMs` and `gcPauseMs`, the garbage-collection pause time that fell inside
  them: next to nothing), `writesByEarlierWrites` (layer writes by how often the layer had been written before,
  0 to 3 or more: `count`, `ms`, `msAverage`, `slow`, `slowMs`), `shapeWrites` (the same counts per page shape as
  "first/second/third/seasoned", with the seasoned reserve the shape is due, `readyTarget`; the allocator's
  `shapes` rows carry `seasoned`, `readySeasoned` and `drainingPages`) and `seasoning` (`active`, `frames`, `calls`,
  `msPerCallAverage`, `firstCallMsAverage`/`laterCallMsAverage`, `slowCalls`, `passes`, `inUsePasses`,
  `layersSeasoned`, `byteLimit`); `loadTimeline.materialCacheEntries` and `textureDemandEntries` (caches by object id; no more than the scene
  has objects); `loadTimeline.materialDecodes`, `materialCacheHits` and `materialSharedHits` (texture entries decoded
  to face materials; answered by the object's own cached decode; answered by equal entry bytes decoded for
  another object or an earlier arrival); `loadTimeline.assetRetries` (failed shapes, materials and the own outfit: `waiting`, `issued`, `recovered`, `kinds`), `loadTimeline.legacyMaterialRequests` (`loaded`, `unknown`, `failed`, `requests`, `refusals`), `loadTimeline.geometryLoads`, `geometryRepeatLoads` and
  `geometryLiveReuses` (geometry loads
  started; those of an asset and LOD loaded before that had left the 256-entry session cache; requests answered
  with an evicted mesh an object still used, or with the mesh of another level made of the same block,
  `WorldGeometryAssetService._evicted`), `renderer.meshBuilds.staticTessellationReasons` (why static objects were
  tessellated: `newCell`, `newInCell`, `mesh`, `firstMesh`, `detail`, `tree`, `materials`, `transform`, `duplicates`,
  `other`), `staticCellMissReasons` (why a build could not take a cell over as it was: `first` no entry, also after
  everything was marked as changed; `distance`; `scene` something in it changed; `reach` other objects in range),
  `restyledObjects` (objects whose look a script changed four times within 45 s: drawn from the dynamic mesh since,
  `WorldSceneObject.IsRestyled`) and `apartObjectUpdates` (changes of those, of moving prims and of flexible prims that spared a static build),
  `staticObjectsTessellated`, `staticObjectMsTotal` and `staticAssemblyMsTotal` (what that and putting the
  cells together has cost the workers since the start), `meshLodRaises` and
  `meshLodDrops` (LOD changes the scan asked for, counted at every scan pass until the load lands),
  `cacheFileOpens` (`CacheFileOpenStats`: opens of asset, mesh block and decoded texture cache files of the layout before the packs with
  their milliseconds, those of 8 ms or more, those made at normal thread priority or above, and the split by
  cache; a file's first open since the system started is checked by the on-access scanner inside the call,
  about 3 ms against 0.1 ms afterwards, so compare runs only after the same files were opened before),
  `geometryWaitingWorn` and `geometryWaitingWorld` (shapes waiting for a download slot), `meshHeaderBlocks` (LOD and skin blocks that came with
  the header's 4 KB), `farAvatars` (`dressed` avatars whose worn things are loaded or null for all, `waitingAvatars` and `waitingObjects` too far
  for it, `wakes`), `surfacesWaitedForShape` (times a mesh's textures and materials were held back because its shape was not here yet),
  `meshBlocksPrepared` (mesh levels and skins unpacked from the asset's own form; the others came from the disk as `PreparedMesh`); `renderer.textureCache.uploadParts` (the upload stage by part: `select`,
  `makeRoom`, `arrayWrite`, `plainCompressedWrite`, `uncompressedWrite`, `afterWrite`, each with `ms`, `slow`
  and `slowMs` for parts of 16 ms or more); `renderer.frameLoop.shaderVariants.group.compiled` (variants
  compiled since start; each also records a "Shader variant compiled." event with its time); `drawStats.transparentOrder.staticKeys` (the materials of the static blended draws: faces,
  triangles, the reason each is blended - `faceAlpha`, `glow`, `materialBlend`, `materialGate`,
  `textureMissing`, `maskButBlended`, `textureSoftAlpha` - the texture id, its share of soft-alpha texels and
  mean alpha); `scene.updates.VolatileAttachmentsMarked` and
  `DynamicWornUpdates` (worn prims moved to the dynamic mesh, and the changes that then refreshed only it). `timers.animationStatesDeferred` counts UI-thread work on avatar animation state (animation sets, look-at effects, animation asset results, name-tag flushes) parked because the animation worker held `_avatarStateLock` for its tick; the pump applies it once the worker is idle. `LIBFOPSLOP_BIND_CENSUS=1` adds `drawStats.baseTextureCensus`:
  the distinct base-colour textures of the last main pass grouped by upload shape (format, width × height).
- Base-colour textures that upload compressed with power-of-two sides of 4–1024 texels live in
  `GL_TEXTURE_2D_ARRAY` pages (one shape per page: format, width, height, mip count). Square 128–1024 shapes start
  with a 4 MB page doubling to 64 MB (16 MB in the lite modes); other shapes start at 1 MB / 32 layers and double; on phones all start at a quarter and a further page is half as large as
  those there are (`SmallPages`); layers are capped by
  `GL_MAX_ARRAY_TEXTURE_LAYERS` (2048 on D3D11). The world and
  shadow programs sample them on unit 5 through `sampleBaseTexture`; `uMaterialFlags.x` (shadow `uTextureFlags.x`)
  is 0 untextured, 1 plain 2D, 2 + layer arrayed, and the shader variants fold that test into a constant (key bit
  25) so each variant keeps one base sampler. Data textures, environment images and ids any pass samples as plain
  2D (terrain layers, emissive maps, particles, projectors) stay 2D; a 2D-only bind that still meets an arrayed
  texture demotes it to 2D for the session. A page counts its full size against the GPU budget when created.
  `renderer.textureCache.textureArrays` in `/status` reports pages, layers, unused bytes, uploads, `pageCreateMs`, `layerWriteMsAverage`, demotions and
  page binds (`drawStats.textureBindCallsByUnit[5]`; `opaqueTextureBindCallsByUnit` is the main pass's share
  before its blend list; `textureChangeDraws` / `textureChangeDrawsWithoutBase` count material draws that
  changed any binding, the unit ANGLE pays per draw); `LIBFOPSLOP_TEXTURE_ARRAYS=0` turns the arrays off for an
  A/B. GLSL ES 1.00 / 1.20 fallbacks never use them. `drawStats.materialUniformCalls`/`materialUniformSkips` count
  material glUniform calls issued and skipped as redundant since the last main pass began, and
  `materialUniformCallsBySlot` splits the issued calls by uniform (merge-layer slots summed as `MergeLayers`).
- `tools/start-live-viewer.ps1` and `tools/start-world-fixture.ps1` launch the **Release** build: rebuild with
  `dotnet build LibFopSLop.slnx -c Release` before a live or fixture check, or it measures stale code.
  `start-live-viewer.ps1 -ExePath <exe>` starts another build instead (a published one, for example).
- Static cell occlusion culling (`occludedStaticCells`) follows the official `earlyFail`
  (`llvieweroctree.cpp:1058`): a cell whose proxy cube, grown by 0.6 m, contains the camera is never culled or
  queried, a replaced cell drops its old result, and reflection, probe and mirror renders never use the
  main-camera results.
- Random slow draws with an idle GPU (`\GPU Engine(pid_*engtype_3D)\Utilization Percentage` low) mean the
  render thread is not running: check `\Processor(_Total)\% Processor Time` (contention) and
  `\Memory\Pages Input/sec` with free RAM (paging) before blaming ANGLE. `shadowDrawStats.slowDraws` and the
  "Slow shadow draw." events count them in the shadow passes.
- GPU-bound check that works under vsync: GPU ms per frame ≈ `\GPU Engine(pid_<pid>_*engtype_3D)\Utilization Percentage` × frame
  interval. Uniform branches in the world fragment shader do not skip work under ANGLE/D3D11; the shader
  variants (archive performance-todo section 12, A1) compile unused paths out, so feature toggles only change
  GPU cost when they change the variant key.
- `start-world-fixture.ps1`, `start-live-viewer.ps1` and `benchmark-world-fixture.ps1` launch the Release build
  (`-Configuration Debug` to override); rebuild Release before measuring. A running viewer locks its exe, so
  stop it before building.
- **A viewer left alone** tidies its heap (`MemoryBudget.TidyWhileQuiet`): after 2 minutes without input a background
  collection, 15 s later a compaction (0.3-0.7 s) if the large object heap holds 128 MB of free space, and again every
  10 minutes, up to an hour apart when it is not worth it. Not while someone talks in voice or a film is made. Every
  diagnostics `/input` counts as input. `/memory` `memoryBudget.quietRounds`, `quietIntervalSeconds`, `lastCompaction`.
  30 s after a region that is not next to the new one was left, a background collection runs (`releaseCollections`), and the next quiet
  moment gets a round again. A quiet round also compacts when the collector keeps 512 MB it does not use, or 128 MB when that is
  as much as the heap itself.
- **Caches that empty themselves** (`ITrimmableCache.TidyIdle`, every 10 s, without any pressure): the JPEG2000 decoder's buffers after 15 s,
  and the decoded textures of the own clothing (about 38 MB) one minute after they were last used; the appearance editor holds them while it
  is open and loads them again. `/memory` `scene.ownClothingReleases`, `ownClothingBytesReleased`. Decoded sounds over 256 KB (3 s) that no
  source holds go after 2 minutes, under pressure after 10 s; their files stay in the disk cache. Action `audio`: `clips.bytesReleased`.
- Memory: `/memory` for the budget and cache sizes (`meshAssets` counts each shared mesh, sculpt map and
  interned face material once: `uniqueMeshes`/`meshBytes`, `uniqueSculptMaps`/`sculptBytes`,
  `uniqueMaterials`/`estimatedMaterialBytes`), `dotnet-gcdump collect -p <pid>` + `dotnet-gcdump report`
  for a type census (first column is one object's size; multiply by the count), `/allocations?seconds=&top=`
  for allocation rate by type. `LIBFOPSLOP_MEMORY_BUDGET_MB=<n>` fixes the budget (the default is 40% of
  physical memory, at least 2 GB; on a phone 15%, 0.8-2 GB, with a compaction after 256 MB of growth, at most once a minute, up to 5 minutes while it grows back at once (`growthIntervalSeconds`), `MemoryBudgetOptions.Phone`); a value below the process floor shows the behaviour of a small machine. A
  trim at Elevated that releases under 1% of the budget doubles the interval of the next one (10 s up to 5 min,
  `elevatedTrimIntervalSeconds`), unless the process grew by 2% of the budget: a small machine stays Elevated for good. A
  compaction that leaves the level Critical doubles the compaction interval (30 s up to 5 min) however much it
  recovered, and a Critical trim only drops scene textures held undrawn for 6 s
  (`WorldScene.CriticalTrimGraceSeconds`).
- Weak-machine simulation: `DOTNET_PROCESSOR_COUNT=<n>` at start plus a process affinity of n processors (set
  after start; `agent-temp/lowend/restart.ps1 -Cores n`, `cores.ps1` for the fixture) and the memory budget
  override. `tracewalk -- threads` joined with per-thread CPU from `(Get-Process).Threads` shows which threads
  spin; `tools/thread-cpu.ps1` does the join for native threads.
- A window that hangs: `uiStalls` says when and how long, then `dotnet-trace collect -p <pid>`, `dotnet-trace convert --format Speedscope`
  and `tools/ui-thread-profile.py <file>` say what the UI thread did. Frame timings do not show this: the world is drawn on.
- Load smoothness: `tools/frame-hitches.ps1 [-Seconds 60] [-FromNow] [-ThreadCpu] [-Json file]` records every frame of a
  window from `/frames` and prints frames, FPS over the time they span, hitches (interval over 33 ms) with
  their summed time, what each hitch is charged to, and frames/hitches/hitch time per 15 s. A timeline row's
  interval is the previous frame's render callback plus the gap before its own, so a hitch is charged to the
  largest stage of the previous row or, when the gap is larger, to the gap's largest part: `gapPresentMs` (the
  toolkit finishing the previous frame: context restore, hand-over to the compositor), `gapBusyMs` (other
  UI-thread work until its queue was empty) or `gapIdleMs` (the UI thread idle until the frame was requested);
  the hitch time is also summed by those parts and the garbage-collection pause time inside the hitches is
  given (`/frames` `gcPause`, part of whichever stage it fell in). Until the thirteenth lite round the tool
  compared the interval with the row's own render time and reported a slow frame as "outsideRender" of the
  next one; numbers under that label in older notes are mostly render time. Start it right after `selectWorld` for a cold start
  (the first poll brings up to 240 earlier frames; `-FromNow` drops them, which a window in the middle of a
  session needs). `tools/thread-states.ps1 [-Seconds 15]` says what the UI thread did in the late frames:
  running, ready (no processor) or waiting, with the other threads' processor time by name and priority (the
  priority is read at sample time, so the split of pool time between priorities is unreliable for short jobs); compare interleaved runs, a single pair moves by
  several seconds with the thermal state. A mean frame rate does not show this: 52 FPS over 95 s was 14 s of
  stalls with one of 3.1 s. A load is only comparable with another at the same decoded-texture-cache state: the
  first visit to London City ran 28.9 FPS with 58.8 s of hitches, the next start of the same build 53 FPS with
  13.7 s, because its 7,000 textures no longer needed a download and a JPEG2000 decode. For a before/after,
  build the committed tree elsewhere (`git worktree add --detach <dir> HEAD`, `dotnet build` there) and
  alternate the two with `tools/start-live-viewer.ps1 -ExePath`. Check `renderer.autoTune.drawDistance` before
  reading a lite number: a `perfTune drawDistance=...` left in a start script overrides the 64 m the lite preset
  applies (the twelfth lite round measured at 128 m that way). A settled scene and a load say nothing about
  movement: London City at the frame cap on two processors falls to 24-30 FPS while the camera crosses ground
  whose textures are not resident, so move the camera (`cameraPose` in steps) along a street not visited in
  that session when streaming cost is the question.
- Pitfalls: the status-line FPS is a 600-frame mean; `drawStats` covers the last main-view pass only;
  `renderer.stages` is the last frame, `stagesAverage` the window; shadow stats describe the last capture.

## Renderer architecture (facts worth knowing before changing it)

- **Pipeline:** forward GLSL ES 3.00 uber-shader (inline sources in `WorldViewport.cs`), offscreen scene target
  (RGBA16F when HDR), opaque → sky → pre-water alpha → water copy/surface → post-water alpha (particles interleaved
  far-to-near with face runs) → glow → post (bloom, tone map, CAS, DoF, FXAA/SMAA, SSAO multiply). The main
  shader is at the ES 3.0 16-sampler limit; new samplers need a measured reason (`samplerBenchmark`).
- **The sky is drawn after the opaque geometry** (`DrawLateSky`, `Controls/WorldViewport.GpuSceneSplit.cs`), on
  the far plane with the depth test on and depth writes off, so only pixels nothing covers run the sky shader;
  the stars follow in the same state. It used to be the frame's first draw over the whole target. Everything
  that blends over the sky (impostor cards, glow, water mask and refraction copy, transparency) comes after it;
  anything new that reads the colour buffer in the opaque phase must too. Water reflection and probe captures
  still draw their sky first. Same image (fixture captures identical); with no sky on screen GPU busy -14% in
  lite Bonifacio under `gpuStress repeat=5`. `lateSky enabled=false` is the old order.
- **Terrain composition is per vertex.** `BuildTerrainPatch` writes UV1 = (composition 0..3, alpha-ramp row) from
  the official Perlin noise (`AV/World/SecondLifeTerrainNoise.cs`, the MSVC `rand()` table) on global grid
  coordinates, the region's bands and the neighbour edge rule; UV0 adds the agent region's detail phase
  (`fmod(origin, 12) / 12`). The shader only interpolates, so bands are not uniforms and regions with the same
  detail assets share a terrain batch. Height-independent noise is cached per region origin
  (`WorldTerrainNoiseField`); null handshake detail ids resolve to the official default textures.
- **System avatar bodies use the official mesh LODs.** `SecondLifeAvatarLod` turns the avatar's on-screen area
  (`calcPixelArea` + `updateJointLODs` crowd/self scaling) into one of six buckets; the geometry builder draws each
  part's finest LOD the bucket reaches, as an index list over the morphed base vertices, compacted. A bucket change
  is a full CPU body rebuild here (official only switches index ranges), so buckets have a 1.25x hysteresis band and
  at most 8 LOD rebuilds start per avatar tick.
- **Program binary cache** (`GlProgramBinaryCache`) speeds start-up; shader-compile fallbacks surface as
  `trace` events.
- **First start** (new installation, graphics driver or shader): nothing waits for the whole world shader, which takes the D3D compiler 10-40 s.
  The program a session starts with is a stand-in with lite shading alone (`GlProgramVariantGroup.CreateStandInFragment`, about 0.5 s). A draw whose variant is still to
  come uses a ready one that draws the same picture (`CanServe`), or else the stand-in: until then water is plain and there are no bumps or probes. Half as many
  programs as there are processors compile at once, 1-4 (`LIBFOPSLOP_SHADER_COMPILES`), those first that end the stand-in for most draws. The whole program is compiled last,
  and only when 60 frames wanted it; never in lite mode. Reflection probes captured with the stand-in are captured again. The locations of the uniforms are numbered in
  the source order (`AssignLocations`), so every uniform must be a plain one: no array, no block. Needs `GL_CHROMIUM_bind_uniform_location`; without it the whole program is waited for as before.
  Look at `shaderVariants.group`: `pending`, `withoutSubstitute`, `standInDraws`, `wholeProgram`. `LIBFOPSLOP_SHADER_CACHE=0` makes every start a first one.
- **Opaque-white maps are not bound.** Uploads of at most 256x256 whose texels all decode to (255, 255, 255, 255)
  (`WorldGpuTexture.OpaqueWhite`; the blank IMG_WHITE `5748decc-...` is the common case, often set as both diffuse
  and specular map) are left unbound as a prim base, specular/ORM, emissive or occlusion map, since the shader's
  "no map" value is that same 1.0. A white normal map is not flat, so it still binds. Untextured draws keep the bound
  variant's base-array choice (`uMaterialFlags.x` is read only behind `x > 0.5`). The official viewer binds them;
  the image is the same (`whiteMaps` capture A/B within the control's noise), with fewer texture changes and
  program switches.
- **Static geometry:** 32 m cells in a 24 x 24 grid that covers the agent's region and one neighbouring region on
  each side (`WorldScene.StaticCellIndex`, `StaticCellMargin`; further positions share the outer ring), so a
  neighbour's objects are culled per cell like the region's own (`/cells?census=1` lists tessellated triangles
  by geometry kind, and under `prims` static prim objects and triangles by path curve, profile and the cuts that change tessellation). Cells are assembled from per-object cached fragments (44-byte packed vertices + 4-byte
  pick tags, no `WorldVertex` array retained); cells share one arena VBO/IBO/VAO; opaque draws are texture-sorted
  across cells; legacy texture transforms are baked into UV0 (authored ST in UV1 for picking). The static
  revision advances only for content the static mesh consumes; builds are completion-anchored (3× last build,
  1–10 s; ≥1 s builds hold off 20 s while content still streams). Cell reuse uses a 25% camera-distance band, and only while the same objects of the cell are inside the build ring (their ids are summed into the cell's cache serial): a cell rebuilds from its per-object cache when an object comes into range, and is dropped when none is left.
- **Region crossings translate the scene, not reload it.** `WorldScene.TranslateAll` shifts roots and terrain into
  the new region's frame and sums the shift in `FrameOrigin`. Static cells built before it are re-based on the GPU
  (`RebaseStaticCell`: bounds, batch centres, `WorldDrawBatch.RenderShift` as `uModel`) and drawn beside the new
  frame's cells until that build has uploaded, then retired together. Render-frame conversions use the scene's frame
  region (`RenderFrameRegion`), which switches with the shift, never the library's current region, which switches
  earlier at promotion. Objects and avatars keep their scene local id across a region change
  (`WorldSceneLocalIds.MapPreferring`) so worn and linked children stay attached until the new region resends them.
- **Terrain strides are per patch** (1/2/4 m by distance); a patch next to a coarser one places its in-between edge
  vertices on the coarser edge (`StitchTerrainEdges`, keyed into the terrain cache by `TerrainEdgeSteps`).
- **Dynamic geometry:** flexible prims (`LLFlexibleObject` simulation, region wind), moving/animesh objects,
  self/remote avatar overlays (per-avatar GPU arena; repack on change because incremental `BufferSubData`
  stalls ANGLE), HUD (rebuilt ≤4×/s, signature-checked). Mesh upload packing runs on workers.
- **Avatars:** official skeleton/LAD/LLM assets; visual params in wire order; client-side wearable compositor for
  self; Bakes-on-Mesh sentinels resolve to baked/composited faces (never downloaded); LLPhysicsMotion; .anm
  priority blending, hand poses, blinks, constraint solver, head/eye/editing motions. Tiers
  (`World/WorldAvatarOverlayBuilder.cs`, `Controls/WorldViewport.Impostors.cs`): 12 full-detail remote
  avatars (`RenderAvatarMaxNonImpostors`); ranks 13–24 are forced impostor cards (256² bakes of their real
  overlay, ±2-rank hysteresis). The build keeps the 24 nearest; the render-time rank is the official one
  (avatars in view first, then pixel area, `llvoavatar.cpp:10830`), and `/status`
  `renderer.meshBuilds.impostors.fullOutOfView`/`forcedInView` count the leftovers; distant full avatars may also be carded (preferred-card limit); jelly dolls are
  always cards; past the 24 built avatars, merged proxies. Card bakes are duty-capped to ~5% of wall time (the next
  bake waits 20× the last bake's duration) and skip avatars without uploaded batches. Loading cloud until shape + head/upper/lower
  bakes decode (60 s cap). Bakes decode at 512 (remote), 1024 for self and the 3 nearest within 8 m (released
  beyond 16 m); in lite mode 256, and 512 for self and those 3, from the first 64 or 256 KB of the file. Rigged attachments never draw through an identity palette (rest-pose fallback). Avatars are
  picked by their 26 collision volumes, never by rigged meshes.
- **Textures:** in-tree JPEG2000 (`LibFopSLop.Jpeg2000`) decodes at the discard level for the demand cap (1024
  px, 512 on Low); BC1/BC3 compressed on workers and uploaded compressed when S3TC exists; RGBA dropped after
  compression (1-bit pick mask kept). Opaque means alpha ≥ 254. GPU budget per tier (512 MiB/1/2 GiB) with
  eviction then resolution reduction. Pending textures render mid-grey. Progressive HTTP Range previews
  (8/32/64 KB prefixes) for demand-capped textures, refined later; a code-block the file breaks off in keeps what earlier
  layers brought, unlike OpenJPEG (`J2kDecoder.DropsCutBlocks`) (`LIBFOPSLOP_PROGRESSIVE_TEXTURES=0` off).
- **Transparency:** official alpha rules (blend faces without alpha draw opaque; 1-bit alpha → alpha-mask pass;
  faces under 8 px dropped); static blend faces re-sorted far-to-near per face into material runs; rigged alpha is
  a depth-writing pre-pass ordered by avatar then attachment point; hair/skirt use LLViewerJoint's 3-pass/2-pass
  sequence by pixel area.
- **Lighting:** EEP day cycle (region/parcel/experience-push layers, altitude tracks, 5 s / 1 s transitions);
  8 point lights + 2 projectors chosen per batch by the official priority; directional cascades (4 on High/Ultra,
  2 below) with hardware-compared PCF; spot/point shadow atlases cached until a caster moves; reflection probes
  (two nearest cubes blended, radiance mips, irradiance in the top mips) plus a camera-following default probe;
  SSAO darkens ambient only; legacy emboss bump with a footprint-aware step; standard bump maps 3–17.
- **Water:** official 3-wave ripples or authored normal map, `waterF.glsl` Fresnel, half-res refraction copy with
  distortion and shoreline fade, invisiprim exclusion mask, planar reflection (High/Ultra, 512², ≤ every 8th
  frame), underwater fog model, pre/post-water alpha split.
- **Motion:** self and moving prims are dead-reckoned per frame (`interpolateLinearMotion`, 2–3 s phase-out;
  angular velocity spins indefinitely) without bumping the static revision.
- **ANGLE/Intel gotchas:** allocate RGBA16F with `GL_HALF_FLOAT` even for null data (else 0x8CD6 incomplete);
  `glGenerateMipmap` on RGBA16F is rejected; duplicate cross-stage uniforms with different precision fail to
  link (pass via varyings).
- **Animation tick** (30 Hz) only runs while the World tab is selected.

- **A lost graphics device** (driver update or crash, change of card, remote desktop; `WorldViewport.GraphicsLoss.cs`): Avalonia offers a new context at once and the scene is uploaded to it again. If there is none, the view
  asks five more times (3 to 48 s apart), then shows "3D unavailable" with **Try again**. More than five losses in ten minutes end the attempts too. GPU handles added to the viewport must be cleared in `ReleaseGraphics` or
  `ResetOpenGlHandles`; check with `loseGraphics` and a picture before and after.
- **Fixed reflection probes are taken again** when the scene around them changed (`ProbeRounds.cs`): after a pause of 2 s in the uploads, at least 10 s apart, or once a minute without a pause
  (`meshBuilds.auxiliaryPasses.probeRounds`). The official viewer does it round robin without end (`llreflectionmapmanager.cpp:332-516`). Not with a frozen clock.

## Caches and networking

- The caches of downloads, decoded textures, meshes and sculpt maps are `PackStore`s (`LibFopSLop.Client/PackStore.cs`): a few files of up to 64 MB (`*.pack`) that are only appended to, held open, with an index in
  memory. **Do not add a cache with a file per entry**: a write cost 2.7 ms (temporary file, rename, virus scanner), an append costs 0.05. The oldest file is dropped as a
  whole at the limit; entries in use are appended again before. Files of the older layout beside them (`*.asset`, `*.rgba`, `*.meshblocks`, `*.sculptmap`) are moved in
  when read (`OldCacheFiles`). A new kind of entry gets a new `PackKey.Kind`; the numbers in use must not change.
- Asset disk cache: `%LOCALAPPDATA%\LibFopSLop\assets\v1` for textures, bakes, meshes, glTF,
  animations, sounds. Decoded-texture cache `decoded-textures-v1` (4 of every 9 GB of the limit in the preferences; `textureDiskCacheReads` has its size, limit,
  files of the old layout left and last failure). Upload-only
  loads write slim `LFTEX005` entries (BC chain, alpha-mask verdict, 1-bit pick mask, no RGBA; ~5× smaller);
  pixel loads write `LFTEX004` entries with the RGBA base level, and a pixel reader treats a v5 entry as a miss.
  World texture loads and avatar bakes are upload-only (`GetAsync` / `GetAvatarBakedAsync` with
  `pixelsRequired: false`): a compressed result the context can upload carries no RGBA, only the alpha-mask
  verdict and pick mask (v4 cache reads leave the pixels in a pooled buffer; decodes drop them after the
  cache write). Terrain PBR ids and other callers (standard bump sources, wearables,
  diagnostics) keep pixels; a pixel caller that meets an upload-only entry reloads it
  (`/status` `texturePixelReloads`). Object cache: `viewer/object-cache/v1` (a binary file per
  region, `LibFopSLop.Client/ObjectCacheFile.cs`, keyed by local id + CRC, with persisted material overrides; a field added to `WorldObjectSnapshot` has to be
  added there, with a new magic); `ObjectUpdateCached` hits restore objects
  without a simulator request; files are cleaned when read and regions left behind leave memory (archive,
  "Object cache clean-up"). A region's file is read outside the cache's lock (`ObjectDiskCache.EnsureLoaded`):
  stores and removals never wait for a read, lookups and that region's flush do. Keep it so: the session thread
  stores while holding the object lock the UI thread needs, so a read under the cache lock froze the window for
  as long as a neighbour's file took to parse (3 s on two processors). In text only (`ObjectDiskCache.KeepsIndexOnly`) a row that
  is in the file and was not asked for in 60 s keeps local id and CRC and gives up its object; the file is read again when a
  simulator names such a row (`Fill`) and before the region is written, which then waits 1 to 5 minutes for more changes.
  `/status` `objectCache.rowsWithObjects` counts the rows that hold their object, `filesReadAgain` the reads for rows that did
  not, and `rowsLost` what such a read no longer found. Overrides: `LIBFOPSLOP_ASSET_CACHE_DIR`, `_OBJECT_CACHE_DIR`,
  `_MESH_BLOCK_CACHE_DIR` (finished sculpt maps go into a folder in it), `_SCULPT_MAP_CACHE_DIR`, `_DECODED_TEXTURE_CACHE_DIR`.
- HTTP: 32 connections per server (HTTP/2 preferred), texture/mesh download windows adapt 4–16 / 4–24.
  Regions without ViewerAsset fall back to the public asset CDN by UUID.
- Login object updates are coalesced on a 40 ms timer (8 ms budget; 24 ms while the settling cover shows).
  The first AgentUpdate carries the real draw distance.
