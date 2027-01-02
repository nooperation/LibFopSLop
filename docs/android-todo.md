# Phone app todo (Android)

Goal: a phone app with its own touch interface over the renderer, scene, services and view models of the desktop
viewer. Avalonia on the phone too (user decision 2026-12-28: `Avalonia.Android` may be used, same version as the rest).

Status: `[ ]` open, `[x]` done and verified (say how), `[~]` partly done (say what is left).

## What is needed to build and run

- Building: the .NET Android workload, a JDK and the Android SDK (platform 37). All three came with Visual Studio on the
  development computer. `dotnet build LibFopSLop.Android -c Release`; the package is
  `LibFopSLop.Android/bin/Release/net11.0-android/org.libfopslop.viewer-Signed.apk` (49 MB).
- Running: a 64-bit phone with Android 10 or newer, OpenGL ES 3 and USB debugging on. `tools/start-phone.ps1`
  builds, installs, forwards the diagnostics port and starts the offline scene; then `tools/sl.ps1 status -Port 18768`.
- `-p:PhoneTest=true` makes the build take `LIBFOPSLOP_*` settings from whoever starts it (what the environment is on a
  computer). Any app on that phone could then drive the viewer through it: for tests only, never hand it out.
- Emulator: `tools/start-phone.ps1 -Emulator` (x86-64 build, `-p:ForEmulator=true`) with one already running. On
  the development computer the SDK for it is in `D:\android-sdk` and the virtual phone `fopslop` (Pixel 6, Android 16) in
  `D:\android-avd`. Do not set `ANDROID_HOME` to that SDK for the script: the build would look there too, and it has no
  build tools. The emulator draws with the computer's graphics chip through a translator: good for shader errors, layout,
  turning and leaving the app; its speed, heat and memory say nothing about a phone.

## Step 1: shared project

- [x] **PH1 `LibFopSLop.Viewer`.** Split off from `LibFopSLop.Avalonia` 2026-12-28; namespaces unchanged. Render
  regression before and after: the same six results, the default view byte for byte; all suites pass; `/status` has the
  same fields. Signed in on both apps 2026-12-28.
- [x] **PH2 Diagnostics server without windows.** `DiagnosticsServer` is shared; the 97 actions that need a desktop window
  are in `DesktopDiagnosticsServer`. Sixteen actions tried in the running fixture, among them moved, kept and unknown ones.
- [x] **PH3 `WorldView`.** The 87 bindings and the wiring that needs only the view model, once for both apps.

## Step 2: test scene on a phone

- [~] **PH4 `LibFopSLop.Android`.** One screen with the world view and the reason when it cannot be drawn; ultra-lite on at
  the first start. Runs in the emulator and on a Pixel 7 Pro (Android 17, Mali-G710, 12 GB; 2026-12-28).
- [~] **PH5 First run.** Emulator, 2026-12-28: the fixture draws upright and sideways like the desktop's, in ultra-lite,
  lite and quality 0-3 without shader errors; with `-Avatars 8` too. Home stops the drawing, coming back resumes it, Back
  and reopening makes a new view over the same view model. Mended on the way:
  - Shader sources went to the driver with their length in characters; off Windows they are handed over as UTF-8, so a
    middle dot in a comment cut the end off the world shader. Now up to the end mark, and `ShaderSourcesAreAscii` keeps them ASCII.
  - The sky's `noise2` clashes with GLSL's own on stricter compilers: `valueNoise`.
  - The first start set the lite flags without the settings that belong to them.
  - About one picture in ten was shown before it was finished, without the HUD that is drawn last (5 of 60 screenshots
    sideways with `-Avatars 8`; none of 60 since): `CopiedPictures.Show` waits for the graphics chip off Windows.
  - The view went on drawing about 27 frames a second behind the home screen: `WorldView.IsHeld`.

  Pixel 7 Pro, signed in in Dore and Ahern: no shader errors, 4.4 s to the first screen, 1.2 s for the first link. Walking,
  turning, sideways, map search and teleport, People, chat, script question, 45 s behind the home screen, a message as a
  notification. Mended there:
  - Mali takes `mediump` at its word (desktop chips and ANGLE do not): bands in the sky, no ripples on water. All fragment
    shaders are `highp` now, at no measurable cost (13.1 and 13.4 ms).
  - It reports every GPU time as disturbed: after 30 frames in a row the flag is ignored (`DisjointRunIgnored`), else the
    resolution was never adapted.
  - Dark ground fell into 4x4 tiles: the ETC2 encoder lacked the planar mode. `LIBFOPSLOP_ETC2=0` leaves textures
    uncompressed for comparison.
  - The cloud of a loading avatar took 50 ms of GPU time: a quarter of its puffs in ultra-lite (`CloudShare`). It also
    stayed until the number of avatars changed, on the desktop too (`WorldScene.AvatarCloudChanges`).
  - Voices went to the earpiece: `USAGE_VOICE_COMMUNICATION`. Now `USAGE_GAME`, like the other sounds.

  Left: other makers' chips. The
  GLSL ES 1.00 fallback of the world shader does not compile there (`min` of two integers); it matters only without
  OpenGL ES 3, which the app needs anyway. Glow is stretched upright, as in the official viewer, whose glow picture is
  always 512 square (`newview/pipeline.cpp:1319`); it is off in lite mode.
- [~] **PH6 Measure.** Pixel 7 Pro in Dore, ten minutes, a step and a turn about every 25 s: 30 pictures a second (the cap of the first
  start) at full resolution, GPU 10-18 ms, skin 31-33 degrees, battery 28.6, on the charger. Ahern: the same, GPU 16 ms.
  - Memory was 2.3 GB, 1.4 GB of it managed with 0.5 GB alive; now 1.3-1.5 GB. `MemoryBudgetOptions.Phone`: 15% of the memory
    (0.8-2 GB), and a compaction after 256 MB of growth, between two touches. It stops the app for 240 ms, twice in the ten minutes;
    a non-aggressive one takes as long.
  - `dumpsys thermalservice` first lists a stored temperature: read "Current temperatures from HAL".
  - Left: a crowd, a busy city, a phone with 4-6 GB, off the charger. 30 MB of shadow, spot, mirror and water targets are
    made but unused in ultra-lite; 240 MB of the 441 MB the system counts as graphics are not our textures or buffers. What
    the wait in `CopiedPictures.Show` costs the UI thread; a fence with the picture shown one frame later is the alternative.
- [x] **PH7 Compiled ahead of time.** ReadyToRun with `TrimMode` partial: only what comes with .NET is trimmed, so settings,
  caches and bindings keep their reflection. Pixel 7 Pro, time in the JIT until signed in: 23.4 s before, 11.6 s now. One
  composite image needs 5.7 s, but its 123 MB are copied into memory whole: off.
- [x] **PH22 Program code once in memory instead of three times.** A library in Android's common store is copied by the loader
  (99 MB), again by the runtime (80 MB), and the store itself is mapped (95 MB). `MappedLibrary` in the project file packs
  a library as `lib<name>.dll.so`, which the installer unpacks; `MappedLibraries` has the runtime open it there, and only the pages in use are
  read, which the system can drop again. Text only in Dore: 587 to 449 MB. Since PH71 also for the base of
  Avalonia; not possible for what the runtime itself starts with, `Mono.Android` and the core library.
  - The rest of the store is compressed again (smaller mapping, one copy): 384 MB with the next point. Three more groups of libraries: 366 MB.
  - **The emulator cannot judge this, nor the time to start.** .NET 11 throws all precompiled code away on an x64 processor without
    AVX2, without a word, whatever instruction set it was compiled for; the emulator's has none, so 55,000 methods are compiled at each
    start (15-20 s of processor time, 58 MB of code and type data). Found with `/status` `jit` and the runtime's events
    (`0x2000000010`: no entry point found for any method); the same on the desktop with `DOTNET_EnableAVX2=0`. ARM phones keep
    the precompiled code; what a real phone still compiles is in PH35. `DOTNET_ReadyToRunLogFile` only tells whether an image was accepted.
  - The settings, inventory cache and notification files are read by code the compiler writes (`OwnFileTypes`) instead of 1,200
    methods made at each start: reading and writing the settings 250 to 160 ms and 3 MB less on the desktop. `DynamicCodeSupport=false` for the
    whole app is no way: the bridge to Java needs dynamic methods, it crashes at the start.
  - A changed MSBuild property alone does not rebuild the package: delete `obj/Release` before comparing builds.
  - `HardwareAccelerated = false` for the activity: Avalonia has a surface of its own, and the empty window behind it kept
    a renderer and buffers of 30 MB.
  - How it was found: `perfetto` with `android.heapprofd` for native memory (needs `<profileable android:shell="true" />` in
    the manifest for that build) and `/nativememory`, whose `maps` tells what each mapping of the process takes.

## Step 3: a usable client

Checked in the emulator on 2026-12-28 with badcoder in Dore and Ahern and NopBot on the desktop as the other person,
unless it says otherwise.

- [x] **PH20 Text only, the way the app starts.** `HomeScreen` with the tabs Chats, People, Places, 3D world and You (a rail at the
  side when wide). "3D world" opens the view as a page (`WorldLayer`); the arrow, Back or "Leave the 3D world" throws it away.
  Settings > "Open the app in the 3D world" starts there (`ViewerSettings.StartsInWorld`). Pixel 7 Pro, 2026-12-29: all tabs, map,
  settings, the blocked list, chat with the keyboard, sideways, teleports between Dore and Ahern, entering and leaving repeatedly.
  - `MainViewModel.IsTextOnly`: no scene, textures, clothes, world sounds or animation; the simulator is asked for 32 m. The
    session still knows the objects, and the scene is made from them and the kept land when the view opens.
  - Total PSS in Dore, screen on: 366-386 MB before the 3D world was opened, 1170 MB in it, 513 MB 20 s after leaving and 484 MB
    after 95 s (before PH22: 595-660, 1270-1430, about 980 and 705 MB). Of the 366 MB 84 are program code the system can drop, 74 the
    graphics of the interface, 48 the managed heap.
  - What the view needs for a moment is given back by compactions 8, 72 and 80 s after leaving (`MemoryBudget.CompactAfter`): the
    array pools let go of what was unused for a minute, but only during a collection. No view stays alive (`/memory`
    `aux.worldViews` 0 after each of three visits).
  - The view was gone, but not the scene it had shown: 311 MB of managed heap 100 s after leaving Ahern against 126 before entering.
    Its owners, each enough to keep every mesh: the last job of the threads that build static cells (a local variable of
    a waiting thread), the last capture of `WorldScene` and the indexes over it (`WorldSnapshotIndex`), the last animation tick
    (`ForgetAnimatedScene`), and `WorldFarObjectSleep`, which only lite mode fills, so the desktop did not show it. Now 123 MB;
    total PSS 100 s after leaving 555 MB (697 before, both with the diagnostics build). In Dore after Ahern the 3D world takes 1250 MB
    after a minute, 1140 when it is the first place.
  - Emulator, 100 s after signing in in Dore (2026-12-29, x64, diagnostics build): 278 MB, then 268 with small pictures in the rows
    (`TextureImageService.RowDimension`, 9.6 to 1.2 MB) and 258 without sounds (interface sounds are fetched when played, those of
    the world not at all; they come with the 3D world). 323 MB 95 s after leaving it. Of the 258: managed heap 36 MB, native 36.
    What is left there is small: inventory 4 MB, known objects 4 MB (once as such, once for the disk cache), the shapes of the
    avatar 3 MB, the font 4 MB.
  - Leaving the screen in text only compacts too (20-45 ms each, `CompactTextOnlyMemory`): 315 to 307 MB after opening folders, notecards and
    pictures. The heap holds 51 MB and has 70-90 committed soon after it is used again; the runtime sizes that by the
    processor's cache, which the emulator has from the PC, so it is to be looked at on a phone.
  - A screen reader's tree (`uiautomator dump`) keeps the last view alive until the next one; no fault of the app's scene.
  - Mended on the way: the land received while signing in was thrown away at the end of it (80 of 256 patches left).
  - The setting that starts in the 3D world, the unread count on the tab and in the list, and the notification for a message
    that came behind the home screen were seen too. Left: tapping that notification; that the screen goes off by itself in a
    normal build.
- [x] **PH21 Blocked list.** Settings > Blocked, one row for each name. Blocking a worn object's question now lasts: it is blocked by
  name too, because its id is new at each sign-in. Unblocking itself is untried.
- [x] **PH8 Sign-in screen.** `SignInPanel`; signs in, signs out back to the form, shows why it failed and the next attempt
  with "Stop trying". User decision 2026-12-28: phone clients are allowed by the policy and the app keeps the desktop's
  viewer name. Multi-factor and terms questions have a card (`PhoneQuestions`) that no test account can bring up.
- [x] **PH9 Nearby chat and messages.** `ChatList` and `ChatPanel`; a message typed on the on-screen keyboard reached NopBot, NopBot's came
  in with the count on the Chat button. The box stays above the keyboard and the list at its end.
- [~] **PH10 Touch.** `Input/TouchGestures.cs` tells the gestures apart (tests), `WorldViewport.Touch.cs` acts on them: one
  finger turns (the scenery follows it), two zoom, a tap touches, two taps walk there, holding opens `WorldMenu`. Stick, Jump
  (hold to fly), Down, Stand up in `WorldControls`. Untried: the two-finger zoom, which adb
  cannot do, and a tap on an object with a script. HUD attachments
  are drawn under the clock of the phone.
- [x] **PH11 Teleport and map.** Offers as a card, a region typed in Places, and `MapPanel` over the desktop's `MapViewModel`
  and `MapTileView`: finding Ahern by name, the zoom buttons, dragging, a tap that chooses, and Teleport all worked.
  It says "Tap a place on the map to go there" until one is chosen, an area that did not come is no toast any more, and closing it
  ends the tracking, whose arrow in the 3D world nothing on the phone could take away.
  Two fingers zoom around the place between them (`MapTileView.Touch.cs`, `PinchSteps`, tested without fingers only).
- [x] **PH18 Slow arrival.** The sky alone was the shared wait for a region to settle (`MainViewModel.BeginWorldSettling`),
  which the desktop hides behind a cover and the phone did not. `ArrivalCover` tells the region and the number of objects,
  with "Show it now"; the wait ends after 10 s at most there (`LongestWorldSettling`, 25 s on the desktop). Dore to Ahern:
  cover at once, the world drawn in the picture taken about 10 s after the tap. "Show it now" itself was not pressed.
- [~] **PH19 Interface as phone apps have it.** Seen in the emulator: icons (`PhoneIcons`, drawn for this app) and an app icon;
  menus and questions on a sheet from the lower edge that a tap beside it or Back closes, questions only when answered or
  with Back; a script's buttons three to a row, the first ones lowest (`lltoastnotifypanel.cpp:201`); a list of chats, bubbles
  with days and links; People with pictures, distance, groups and search; a settings page; outcomes shown for a moment
  (`PhoneToast`); sideways; text at 1.3 times the size; signing out asks first. The shake on holding cannot be felt there. Left:
  - Once, right after turning the phone upright, holding a finger brought no menu; seven tries after that all did.
- [x] **PH40 Places of one's own.** Before, a favourite could be used on the phone but not made, and one tap on any row teleported at once.
  The first row under Places is now where one is: "Save to favorites", or the one it is saved as (`PlaceText.IsSame`, within 10 m, tests), so
  that no twins come about. Every place opens the same card with "Teleport", "Show on the map" and "Copy a link" (`PlacePages`,
  `LinkedPlace.Url`), also places found, visited and landmarks among one's things; a favourite has "Rename" and "Remove" too
  (`RenameFavoritePlaceAsync`, `RemoveFavoritePlaceAsync`; a link in the folder goes, its landmark stays), and tells its region, for many
  parcels are called alike. Home asks first and can be set to where one is.
  - Seen on the phone: saving, renaming (button and Enter), the map, Dore to Ahern by "Visited last" and back by the favourite, removing.
  - Left: copying a link (it would replace what the user of the phone has copied), setting home, a favourite that is a link.
- [x] **PH44 A chat reads like a chat.** Seen on the Pixel 7 Pro on 2026-12-30.
  - What was said nearby before signing in comes from the log as the lines the desktop shows, "[1:18 AM] Name (user): words", and
    the phone showed them so, grey and one under the other, while everything new was in bubbles. `LoggedChatLine` (tests) reads who
    said what from such a line, and `ChatPanel.Line` gives it the bubble, the name once for lines that follow each other, the own
    ones on the right. An emote, a line of the viewer and one where a link reaches into the name stay as written.
  - The time stood on a line of its own under every message, which made a one-word answer two lines high. `FootedText` puts it on
    the last line of the words where that line leaves room, else under them: 17 messages on the screen where 9 were.
  - Not seen: a whisper or shout from the log ("Name whispers" over the bubble; tests only), large text.
- [x] **PH45 Saying something without leaving the world.** Seen on the Pixel 7 Pro on 2026-12-30.
  - The chat button of the 3D world opened the list of chats: two taps to say a word nearby, and the world covered meanwhile.
    It now puts a line to write in over the world, in place of the stick and the buttons, with the keyboard
    (`WorldControls.Write`, on the shared `WorldChatText`/`SendWorldChatAsync`). The last lines stand right above it, the line
    stays open after a send, and Back or putting the keyboard away gives the stick back. "All chats", with the number of
    unread ones, is the button left of the line.
  - Seen: the line and keyboard, a line sent (the viewer's own `/pos`, which says nothing to anybody) shown above the line and
    the box emptied, Back, a message from NopBot counted on "All chats", the list opened from there and Back to the world.
    On its side the same: the line sits on the keyboard, which does not take the whole screen, the sent line stands above
    it, and one Back gives the stick back.
  - "Leave the 3D world" in the world's menu had the picture of the chat button; it has the arrow of the button that does it.
  - Not seen: a real line said nearby from this line (no chatting near people), the keyboard's own key to put it away as a
    step of its own, and the button while the connection is away: it then opens the list of chats as
    before, as nothing can be said (found in review; without it the button did nothing until the connection was back).
- [x] **PH43 Messages told as phone apps tell them.** Seen on the Pixel 7 Pro on 2026-12-30, the other test account writing.
  - Behind other apps a chat's notification has its last lines with who said them (`Notification.MessagingStyle`, six at most), "Reply"
    with a box to type in, and "Mark as read" (`PhoneNotifications`, `NotificationAnswers`). A reply goes out through
    `MainViewModel.SendLineAsync` without choosing the chat, so what is open or half written in the app stays; the notification then
    shows the reply too, without a second sound. A reply that cannot be sent comes back as "Your reply was not sent" with its text.
    The status bar has the app's cube (`ic_stat.xml`) instead of Android's bubble for text messages.
    Somebody's own notification shade is not ours to open: seen through `dumpsys notification` (style, three lines, both buttons)
    and the action `app` with `notificationReply`, `notificationRead`, `notificationLines`, which hand `NotificationAnswers` the same
    intent Android would. The reply arrived at the other account; reading emptied the count and took the notification away.
  - The same by hand in the emulator's shade: "Reply", a typed line and Send arrived at the other account and stood in the
    notification under "You"; "Mark as read" took it away; after swiping it away the next message began with one line; a tap opened
    the chat. Signed out the notification keeps its lines and loses both buttons (`Show` again when `IsConnected` changes); before
    that, a reply typed then came back as "Your reply was not sent", which is still what a reply does that fails.
    Not tried: the buttons coming back when the app signs in again by itself.
  - In front, a message for another chat than the one being read is a banner at the top for 5 s (`MessageBanner`): a tap opens the
    chat, a push upwards sends it away. Before, only the number on the Chats tab told of it, and inside another chat nothing did.
    Not over the 3D world, where the line itself is shown. Seen on a tab, inside another chat, not inside its own chat, the tap,
    the push upwards (gone within 2 s) and its going by itself.
    As on the desktop it is messages of one person and lines that name the user, not all that is said in a group.
  - A script's question: its own buttons fill the row when they are one or two (a lone "OK" was a third wide), and the app's two ways
    out are rows with a picture under a line, "Ignore" and "Block this object" (`CardChoice.IsApart`). They were "Ignore (viewer)" and
    "Block this object (viewer)" so that no button of the script could pass for them; now the look tells them apart.
  - A blocked thing that is worn asked at every sign-in all the same: its question comes before the simulator has sent the list of
    what is blocked. The library holds such questions back until then (protocol-notes.md, "Mute list"). Seen: the question of the
    blocked tail at the first sign-in of the day, none at the two after the change. "Ignore" on a question whose object was blocked
    meanwhile said "The operation failed: script dialog muted."; it closes without a word now (`DropScriptDialogAsync`).
- [x] **PH50 The regions next door after text only and back.** Leaving the 3D world closes the neighbours and forgets their objects
  (`MainViewModel.NeighborRegionLimit`). Opened again soon after, the neighbours stayed empty with no water height, and Dore stayed
  empty also for an avatar that went there meanwhile: 22 objects in the emulator, its own attachments, where the desktop viewer saw
  5,755. Their simulators take it that the client still has everything. Fixed in the library (docs/protocol-notes.md, "The same holds
  for a neighbour's circuit"). Live check `neighbours-reopened`: Dore 6,177 objects, the other neighbours 400-1,100 after 25 s and 2,100-2,900
  after 50 s, still rising; before 2 to 230 and staying there. Checked with the library only, not again on a phone.
- [x] **PH49 Text only after the 3D world in a busy place.** In Ahern with many people around (Pixel 7 Pro, Graphics "Full", 64 m,
  2026-12-30): text only 370-380 MB total PSS, the 3D world for 90 s 2.2-2.5 GB (see PH46), and 150 s after leaving it text only
  stayed at 757 MB with 310 MB of managed heap. Heap dumps from the phone (`agent-temp/android/heap6.sh`):
  - The closed 3D view was still there with 300 MB: `PhoneScreen`'s automation peer listed the peer of the `WorldLayer`. A peer
    keeps the list of its children until it is asked for it again, and nobody asks about a parent whose child just went. Peers exist
    once anything has read the screen: TalkBack, another accessibility service, or the test tools here (`c`, `names`); without one
    nothing was kept. `PhoneStyle.ForgetGone` asks again wherever the app takes something off the screen (the 3D world, pages,
    tabs, sheets, the screen remade for light or dark). After: 83 MB of managed heap, 593 MB total PSS.
  - Of the heap that was left, 84 MB were empty: four font tables (130-260 KB each) of a font first needed while the 3D world was
    open. Avalonia pins a table for the text shaper for as long as the font lives, the pinned array lies wherever the large-object
    heap had room at that moment, and the collector keeps the whole block before it. No collection moves them (three forced
    compacting ones: 115 to 108 MB). `DOTNET_GCRegionSize=100000` (`Environment.txt`, 1 MB blocks, 8 MB for large arrays) bounds
    what one such array can hold: the large-object heap after the same run is 38 MB with 7 empty, the collector has 98 MB instead
    of 179, total PSS 530 MB. With the 3D world open the collector's stops were no longer (1.7 % of the time against 1.8 %, as
    many collections); one run each.
  - Not done: what else stays after the 3D world, about 40 MB of live heap against text only that never opened it (materials by
    face content 4 MB, animations 4 MB, unfinished picture decodes 3 MB, a 4 MB scratch array of the avatar overlay), 33 MB of
    native heap and 24 MB of graphics memory.
- [x] **PH48 Narrow screens and large text.** Tried in the emulator at 320 dp wide with text at 1.3 times
  (`adb shell wm density 540`, `settings put system font_scale 1.3`; `wm density reset` and 1.0 put it back; 360 dp is density 480),
  signed in: sign-in, the five tabs, a chat, You, Settings, Outfits, Your things, the 3D world with its menu and writing line.
  The tabs, the chat and the world's controls fit as they were. Changed:
  - What a row says about itself was cut off there ("Which ones, in the settings o..."): it now runs to two lines, three with large
    text (`PhoneStyle.Row`).
  - "Start at" on the sign-in screen had its place beside the title, and a long one left "Star..." of the title: the place
    stands under it (`PhoneStyle.AboutOf`).
  - Names of places (favourites, visited last, search results) and the choices of a sheet run to two lines; cut off, a place lost
    its region.
  - On the Pixel 7 Pro (411 dp, text at 1.0) these screens look as before, but for "Start at".
  - Left as it is: names in the list of chats are one line. Not tried: 320 dp sideways.
- [x] **PH47 Light and dark with the phone.** The app was dark only. It now follows the phone's own setting, with a choice in Settings
  ("Light or dark": as the phone is set, light, dark; `ViewerSettings.PhoneLook`). Seen on the Pixel 7 Pro on 2026-12-30 with the choice in
  Settings, and on the emulator with the system's own switch (`adb shell cmd uimode night yes`; not to be used on a person's phone).
  - `PhoneStyle.Look` holds the colours of the pages (`PhoneLook`: page, card, raised, ink, quiet, name, trouble, own). Everything that is
    made keeps the colours it was made with, so a change makes the screen again (`PhoneApp.FollowLook`), as PH42 does; the tab, an open
    chat with what was being written, and the 3D world come back, another open page does not. From Settings the settings open again.
  - What lies over the 3D world is dark in both looks (`PhoneStyle.Dark`, and a `ThemeVariantScope` for what the theme draws): the
    world is not a page. Sheets and questions over it follow the look.
  - Android's clock and battery are dark on a light page and light over the world. Avalonia sets them by the app's theme alone and
    keeps its insets manager internal, so `PhoneScreen.ShowBars` sets its `SystemBarTheme` by name.
  - The window before the first frame takes the phone's setting (`values/colors.xml`, `values-night/colors.xml`), not the choice in
    Settings: a short flash of the other ground when the two differ.
  - A circle with an initial takes its letter's colour from its ground (`PhoneStyle.On`). Light contrasts on the page: ink 15:1, quiet 6:1, names
    and links 6.3:1, trouble 6:1; none under 5:1 on any of the four grounds.
  - Not seen in light: a toast over the 3D world (a light pill among dark buttons), the map of a busy region, the code question at sign-in.
- [x] **PH42 The screen made anew.** Android makes the activity again when the size of the text or the language changes; the view model lives on.
  To cause it without touching the phone's settings: `adb shell cmd locale set-app-locales org.libfopslop.viewer --locales de-DE`, and
  `--locales ""` back. Seen on the phone, signed in: a question or offer that was open comes back or counts as unanswered, the 3D world
  opens again, an old notification does not open its chat again, confirmations work.
  - A closed activity stays in memory (its Java side does) and kept its screen and the 3D view: `MainActivity.OnDestroy` empties `Content`.
    Six times anew in text only: 332 MB PSS before and after. The shells of the old windows remain, held by Avalonia's insets manager.
  - Back on the first page puts the app behind the others (`MoveTaskToBack`), as Android does since version 12; before, each time ended the
    activity and coming back made a new one.
  - Also seen there: a card with boxes to tick shown again after another card; "Give to ..." and the map after a page had covered them; closing
    one chat with another open beside it; stopping the music while it connects. An address with something wrong about it is asked about
    (`PhoneScreen.OpenPage`), "Do not open" being the marked choice.
  - Left: music after a call, sound after Android's audio server restarts, the code question at sign-in while the screen is made anew,
    blocking a worn object from its permission question (unit test only).
- [x] **PH41 Text only after a trip.** Dore to Ahern and back left about 27 MB more managed heap in text only (42 to 69 MB after the
  compaction; 414 MB total PSS), and 2-4 MB for each further trip.
  - Most of it was the object cache (2026-12-30, `tools/heapwalk` on the desktop, the same trips): of 47,900 `WorldObjectSnapshot`
    32,600 were held by `ObjectDiskCache`, which keeps every row of a region's file while the region is connected, and gives the
    session a copy of the ones a simulator names. At 32 m it names few. `ObjectDiskCache.KeepsIndexOnly`, set by `IsTextOnly`: a
    row that is in the file and was not asked for in 60 s keeps local id and CRC only (docs/viewer.md, "Object cache"); three tests.
    Desktop, live bytes at start / after one trip / after two: 75.0 / 98.6 / 100.2 MB before, 72.5 / 86.1 / 87.5 MB now, with
    13,500 snapshots instead of 47,000 and no row lost in eight re-reads of a file.
    Pixel 7 Pro: managed heap 33 MB after signing in (42 before) and 56 MB after the trip (69 before); the 3D world opened after it
    showed the buildings and trees of Dore.
  - The rest of the trip's 22 MB was the region left, which stayed connected as a neighbour with all its objects. Text only now
    runs without neighbours (`MainViewModel.NeighborRegionLimit`: 0 in text only, the setting with the 3D world; at 32 m no
    simulator names one after signing in anyway). A teleport next door then goes the way of a far one, and the old region is let
    go of after its 100 s. `ClientSession.SetMaximumNeighborRegions` forgets the objects of the neighbours it closes and keeps
    their addresses, and a limit raised from 0 also brings back the region a teleport left (tests). The people nearby are
    those of the own region in text only.
    Pixel 7 Pro, Dore to Ahern and back: 34 MB managed heap before, 47 in Ahern, 41 half a minute after coming back, 37 after two
    minutes (56-60 before this change). Opening the 3D world brought the three regions around Dore, closing it left one region
    and five objects; opened in Ahern after a trip in text only it had Dore as a neighbour again.
  - After the 3D world (both regions, then text only): 117 MB of managed heap stayed, where signing in gives 34. A heap dump from
    the phone named it: the buffers of the texture decoder's own pool, which nothing ever empties (24 MB), the 32 newest meshes
    of the geometry service (18 MB, own body and clothes), the table of shared surface materials (6 MB), terrain noise, prim
    templates and two emptied tables that kept their size. All are let go of with the scene now (`DropSceneForTextOnly`,
    `TextureImageService.KeepsDecodeBuffers`): 69 MB after the same use, 71 after the 3D world a third time, and the view drew
    as before. What is left over the 34 is spread thin: the region's objects, which the 3D world needs, and what worker threads
    keep for their next job (decoder state 3.5 MB, vertex lists 2.7 MB).
- [ ] **PH46 The 3D world's own memory.** With the 3D world open in Dore, alone, total PSS is 1.46 GB after four minutes
  (2026-12-30, Pixel 7 Pro, diagnostics build): graphics 516 MB, managed heap 439 MB (`dumpsys meminfo` counts it as ".so mmap"),
  native heap 127 MB. 1.17-1.25 GB was measured for PH22. Two heap dumps from the phone with the view open
  (`agent-temp/android/heap4.sh`, read with `gcread`):
  - 70 s in, still loading: 582 MB live. 76 MB of it the decoder's sample pool, 47 MB the pool of split-avatar pieces (36 rents,
    no hit yet), 43 MB work-unit scratch, 46 MB in `ArrayPool<byte>.Shared`, 21 MB decoded built-in avatar pictures
    (`SecondLifeTgaImage`), 20 MB decode buffers. The pools that have an idle trim were empty in the second dump.
  - 240 s in, settled: 417 MB live. The own avatar (a mesh body) is most of it: its vertices twice in `WorldMesh` (parts 43 MB,
    packed 22 MB, tags and groups 9 MB), the avatar overlay twice (`WorldMesh` and `WorldAvatarOverlayBuffers`, 30 MB each
    with indices and skin), and 60 MB of build scratch (`OverlayBuild` in the unit pool, 4 sets, and the per-filter pools): the
    own avatar is built again about twice a minute while nothing moves (`avatarBuilds` 7 to 9 in a minute, 18 MB allocated
    each), which keeps the scratch's 30 s demand window open. Further 32 MB are two 16 MB upload buffers of `PrepareMesh`
    parked in `ArrayPool<byte>.Shared`, which lets go only in a full collection a minute after their last use.
  - Done: the decode buffers (22 MB when settled) are dropped after 15 s without a decode, as the sample pool is
    (`TextureImageService.TrimDecodeBuffersIfIdle`). One run with it, four minutes in Dore: 330 MB of managed heap and
    1.39 GB total PSS (439 MB and 1.46 GB before; the difference is more than these buffers, so partly chance).
  - These numbers are with Graphics "Full" and a view distance of 64 m, as the phone was set. The rebuilds of the own avatar come
    about every 30 s with `lastAvatarReason` "structure": the avatar's revision changes, probably a scripted attachment.
  - Done: the rebuilds of the own avatar were its eyelids. A blink swaps the system head's geometry, and with it the whole
    piece of the overlay, attachments included; from behind, where the camera follows, no eyelid is seen. They are skipped
    there now (`MainViewModel.IsFaceTowards`, docs/renderer-todo.md AR9; other avatars seen from behind gain the same). Pixel 7
    Pro in Dore, two minutes standing: 0 builds (7 to 9 a minute before); four minutes in, 343 MB of managed heap and 1.20 GB
    total PSS, graphics 499 MB. A heap dump at 240 s (`world3`): 210 MB live, half of the 417 MB before: the build scratch and
    its pools have emptied.
  - Done: the arrays of the overlay before the current one were kept for the next build to write into, 13 MB of vertices plus
    skin and indices for this avatar, also when no build came. They go after 30 s without one
    (`WorldViewport.RetiredOverlayIdleSeconds`, own and other avatars). Seen in a heap dump of the desktop viewer in Dore, 100 s
    standing: one copy of the vertices left, and the avatar builds and draws again when the camera turns to its face.
  - 2026-12-31, "Light", four minutes in: 1.05 GB total PSS, 179 MB of live managed heap (100 MB of holes beside it). Graphics
    344-440 MB, of which 50 are the windows, 46 the interface, and 114-150 our textures, targets and buffers
    (`/nativememory`, `glBuffers`). The other 200 MB or so are the driver's: 90 with the first picture, all of it within a
    minute, back after leaving; the same with shadows off and in "Light", "Lightest" and "Full".
  - "Lightest" takes more than "Light": our own 232-256 MB against 114, as it draws at full resolution (targets of 10 instead of 2.5 MB,
    53 MB of layers of the still world, larger textures).
  - To look into: whether the
    unpacked parts are needed once the packed vertices exist; what the driver keeps its 200 MB for (not the number of
    programs, about 20; nor the size of the shader: the same with the variants of PH58).
  - Done: the maps of sun and lamp shadows and of mirrors (25 MB, 94 on Ultra) take their memory when they are first drawn and
    give it back without effects (`WorldViewport.TargetStorage.cs`, `/status` `renderer.qualityResources.storage`). "Light"
    draws none of them. Pixel 7 Pro, Dore, 2-3 minutes in, "GL mtrack" of `dumpsys meminfo`: 299 and 298 MB before, 256 and 258
    with it; our own count 113 and 87.5 MB. The offline scene still matches its reference pictures.
  - Done: texture pages on phones start at a quarter of the size and grow by half of what there is instead of doubling
    (`WorldTextureArrayAllocator.SmallPages`): 137 textures in 28 pages of 22 MB (6.5 empty) instead of 19 of 39 MB (23 empty).
    Two alternating rounds in Dore, "Light": "GL mtrack" 230-232 against 256 MB, 9 to 10 instead of 6 page bindings a frame,
    3.4 and 3.5 against 3.3 ms of render thread a frame (within the spread of the earlier rounds).
  - Done: packed vertices go through a pool of their own that is dropped 30 s after the last build (`MeshUploadBuffers`) instead of
    staying in `ArrayPool<byte>.Shared`. With both, total PSS after 150 s is 845 and 848 MB against 882 (one round; 907 in an
    earlier one).
  - Seen: going to "Full" and back to "Light" leaves the driver with 395-415 MB, while our own textures and buffers are back to 142.
    It keeps what it once took until the view closes.
  - Found on the way, both apps: after walking or riding into an adjacent region the objects of regions now out of reach were never
    forgotten (`SceneTracker` did, `ObjectController` did not). `ObjectController.RetainRegions`; unit test, not measured on the grid.
- [x] **PH58 Shader variants on the phone.** Every pixel ran the whole world shader, as the variants needed ANGLE's
  GL_CHROMIUM_bind_uniform_location. With GLES 3.1 the uniforms now get their places in the source
  (`GlProgramVariantGroup.NumberUniforms`, `layout(location = n) uniform`). Pixel 7 Pro, Dore, same view, no failed programs, same picture:

  | | whole shader | variants |
  |---|---|---|
  | "Light" | 25-26 ms a frame, GPU at 280-300 MHz | 20-21 ms, 215-220 MHz |
  | "Full" | 71 ms, 760 MHz | 40 ms, 660 MHz |

  (Mean of `cur_freq` of the Mali device over 20 s; `shaderVariants enabled=false` in the same build gives the old numbers.) Memory is as
  before. The driver has no KHR_parallel_shader_compile, and drawing is on the UI thread, so the first time ever each program would have stopped
  the app: `GlProgramBuilder` makes them one by one on a thread with a shared context. Longest gap between two frames after a first
  opening, without and with it: "Light" 300-370 and 210 ms, "Full" 750-790 and 190-320 ms. Tried on this one phone only; a
  driver that cannot do either goes the old way.
- [x] **PH59 The world's picture without a copy, and even frames.** The framework copied each finished picture (1080x2340) into a new texture,
  and the UI thread waited for the graphics chip on every frame (`glFinish`), as nothing else kept half a picture off the window.
  `SharedPictures`: the window's context shares its objects with ours and draws our textures themselves; fences keep the two apart, and
  at most one picture is under way while the next is prepared. Pixel 7 Pro in Dore, without a frame limit, copied and shared: "Light" 21 and 11 ms
  a frame (the GPU then at 600 instead of 215 MHz), "Full" 39 and 29 ms. At the default limit of 30: "Full" 26 and 30 frames a second, "Light" and
  "Lightest" the same GPU clock and processor time within what two runs differ. Memory as before. Tried: turning (24 times, nothing leaks), Home and
  back, leaving and opening, the fall-back (`pictures fail=true`). `renderer.pictureRoute` is "shared", "copied" or "lent" (Windows).
  - At a limit of 30 the frames took 22 and 45 ms in turn. A frame asked for after a wait takes longer to come than one asked for right after
    another, and the wait was shortened by the mean of both. Now only those after a wait count (`_isRequestedAfterWait`), and a frame up to a tenth of the
    interval early is on time (`FramePacer`): 33.3 ms with a spread of 1.5; 45 and 60 likewise. On the desktop 0.3-0.7.
- [x] **PH88 Fewer stops of the collector.** At a limit of 30 a fifth of the late frames fell on a collection. Two changes:
  - The youngest generation holds 64 MB (`DOTNET_GCgen0size=4000000`, hexadecimal, in `Environment.txt`). About 9 MB a second are allocated in a crowd.
  - `MemoryBudget` compacted the heap each minute in a crowd ("growth", 240-375 ms), and a minute later it was as large as before. The interval now doubles, up
    to 5 minutes, while it grows back at once; a closed view sets it back, and the critical level compacts as before.

  Pixel 7 Pro in Ahern, turning, limit 30, per 30 s (means of rounds of 30 s, 2027-01-01, in this order):

  | | late starts | with a collection | collections | pictures shown unevenly | gaps over 40 ms |
  |---|---|---|---|---|---|
  | before, 10 rounds | 61 | 13 | 34 | 13% | 71 |
  | 64 MB, 6 rounds | 40 | 1 | 1 | 7% | 42 |
  | before again, 6 rounds | 59 | 9 | 26 | 11% | 62 |
  | 64 MB and the interval, 7 rounds | 40 | 1 | 2 | 6% | 40 |

  Power with 64 MB 1.42 W, without 1.48 W. The process was 1.6 GB and 1.5 GB in size.
  - An earlier try of the same 64 MB was judged without a frame limit, and there it does not show: most late frames have too much work.
  - Left: 40 late starts in 30 s. They wait rather than work (34 ms idle, 27 in a normal frame).
  - Each build compiled everything ahead anew, because `link.flag` is written after the target that compared with it. With the trimmer's semaphore a build
    without changes in the code takes under a minute with the sign-in, not 6 to 10.
- [x] **PH87 Pictures shown evenly.** At a limit of 30 nearly every late frame had its work done in 8 ms and then waited: of 92 only one had too much to do.
  The window is drawn with a refresh of the screen, and a frame that just misses one slips by all of it. `PictureTimes` tells Android when each picture is to
  appear (`EGL_ANDROID_presentation_time`); `PresentationPacer` (tests) takes times as far apart as the limit says, on refreshes of the screen, half a frame later
  than possible, so that the next slip is not seen. Pixel 7 Pro in Ahern, turning, 2027-01-01, pictures that came a refresh or more too early or too late,
  off and on in turn:

  | limit | off | on |
  |---|---|---|
  | 30, five rounds | 22-29% | 11-19% |
  | 30, later, fewer people about, two rounds | 15% | 9-13% |
  | 60, three rounds | 9-11% | 7-11% |

  The frames drawn stay as many (31 a second), power 1.51 and 1.56 W within the spread. Pictures come later by about a refresh of the screen: reckoned, not
  measured. Nothing changes without a limit.
  - **Left: the long gaps are as many as before** (82 and 78 in 30 s at a limit of 30). There a frame did come too late: 17 of 46 late starts fell on a stop of the
    collector, others on the thread getting a processor late.
  - Left: what moves is still drawn for the moment its frame began, which is uneven. About one window in eight shows the same picture of the world again.
  - To measure: `dumpsys SurfaceFlinger --latency` on the app's `SurfaceView ... (BLAST)` has the wanted time, the time on the screen and when the chip was done for
    each picture. Set the limit in the app's settings: the action `frameCap` leaves the screen at 120 refreshes, which looks far worse.
  - Tried without a gain: asking for a frame in the middle between two refreshes. The toolkit calls back at once, not with a refresh.
  - Needed: when the chip will be done with the frame. Without it 138 of 477 pictures were ready only as Android needed them, and slipped.
- [x] **PH86 Some reserve for what comes into view.** Turning in Ahern, every look past the crowd began with a few frames of 30-45 ms, then the same view took
  13. Android was told the whole time a frame may take and lowered the clock rates until one only just fitted: with the particles left out the other frames
  became longer, 17 ms instead of 15. `FrameHints` now names two thirds of that time. Pixel 7 Pro, "Light", 2027-01-01, late frames in 30 s (over 40 ms at
  the limit of 30, over 33 without one) and the power of the whole phone; three rounds in turn, means:

  | Ahern | all of the time | two thirds | half |
  |---|---|---|---|
  | limit 30, turning | 88, 1.60 W | 61, 1.72 W | 41, 1.81 W |
  | limit 30, standing | 34, 1.52 W | 12, 1.65 W | 10, 1.74 W |
  | no limit, turning | 42, 2.12 W | 30, 2.44 W | |

  Half only while the camera turns would be the next step. For comparisons: action `app` with `frameHints` and the share as the value.
  - Tried without a gain, do not repeat: telling Android of more work ahead when the triangles in view jump (`APerformanceHint_notifyWorkloadIncrease`, Android
    16, accepted each time: 59 late frames with, 63 without, four rounds); a young generation of 64 MB (`DOTNET_GCgen0size`, hexadecimal: 7 collections in 30 s
    instead of 60 and less than half the stops, but no fewer late frames).
  - The dynamic resolution changed its scale about 50 times in 36 s there. Without a limit it is no better than all pixels: 35 and 31 late frames, 14.1 and 13.8 ms
    (three rounds). With it off lite mode draws at 0.75, not at all pixels: set `renderScale scale=1` too, or two sizes are compared. 44% fewer pixels: 25 late
    frames, so pixels are not what makes most of them late. Left open.
  - Left: a third of the late frames go away without particles. The white cloud beside the camera still takes 3 ms of the chip; its light and fog, worked
    out for each pixel though they hardly differ across a puff, are at most 1 ms of that (`liteMode shading=2`). `MemoryBudget` stops the app
    for 230-300 ms about once a minute there ("growth"): PH88.
- [x] **PH85 The 3D world opens at once.** "3D world" from text only hid the world for about 3.5 s although all 5,588 objects of Dore were there after 0.6 s:
  - The cover (PH18) waited for 1.5 s without a new object and looked once a second. It looks every 100 ms now (`WorldSettling`), and where the objects
    come from what the app knows already it goes as soon as their geometry can be drawn (`WorldScene.ShownStaticRevision`).
  - The first build began with the first objects, and the one with all of them had to keep a second's distance from it. Under the cover a
    build waits for the objects to pause for 0.2 s (or as long as the last build took), one second at most.
  - Trees and grass were grey cards for 4 s more: a texture waited for the detail scan to size it, and was asked for by a job that runs once a second.
    The end of each scan asks for them now, and plant textures are not held back at all.
  - Pixel 7 Pro, "Light", 2027-01-01, same textures in the cache: covered 0.6-1.8 s, and the first picture after it has everything, with its textures.
    Arriving by teleport: Dore 3 s, Ahern the 10 s allowed (it goes on sending). The desktop shares all of it; only its tests were run.
  - Looked at and left: 440 methods of `WorldViewport` are compiled when the 3D world first opens, as the phone refuses the code compiled ahead (see
    PH35). That is 200 ms on the main thread, once. It comes from Avalonia's `Visual`, which holds `RenderOptions` and nullable sizes: nothing derived from it
    has a layout crossgen takes for fixed, with any of its switches. Only a renderer that is no control would help (`AvaloniaObject` and `StyledElement` are fine).
- [x] **PH84 Clouds of loading avatars.** Where several people arrive at once, as in Ahern, their white clouds cost more than all else: 180 puffs each,
  every one drawn over those behind it, 12-15 times the whole picture from 3.5 m away. `WorldParticleCover` measures how many times over the particles
  cover the picture, and above three times (`ParticleCoverLimit`, phones only) the sources that cover most draw fewer, each as solid as those it stands for. It
  goes for all particles, such as fog, except beams, ribbons and unusual blending. Pixel 7 Pro, "Light", three clouds in view, 2027-01-01, off and on
  in turn: 17.7-18.1 and 14.9-15.3 ms without a limit, the chip at 707-756 and 414-416 MHz; at a limit of 30 graphics 434 and 158 mW (medians of three).
  Side by side the cloud is a little smaller and as white. 6 layers leave 17 ms; 1.5 look thin. For comparisons: action `particleView` with `cover` (0: no
  limit), `/status` `renderer.frameLoop.particleCover`. A view full of other particles was not looked at.
- [x] **PH83 Android told what a frame takes.** Android sets the clock rates by the load, and the thread that prepares a frame and the graphics chip
  take turns waiting for each other, so neither looks busy: in "Full" without a limit the thread wandered over the little cores (8-9 ms a frame instead of
  3) and the chip stayed at 650 of 848 MHz, and in "Light" the picture was made coarser for it. `FrameHints` opens a performance hint session (Android 12;
  processor and graphics apart from 15 on) and reports each frame of the world against the time the limit leaves, 60 a second without one. Pixel 7 Pro,
  2027-01-01, hints off and on in turn:

  | view | off | on |
  |---|---|---|
  | "Full", Dore, no limit | 24.0-24.7 ms | 16.5-16.6 ms |
  | "Full", Dore, limit 45 | 24.0-24.4 | 22.6-22.8 |
  | "Full", Dore, limit 30 | 33.3 | 33.3 |
  | "Light", Ahern with clouds of loading avatars, no limit | 24.8-26.4 | 17.6-20.8 |

  Power at a limit of 30 is the same (three rounds); without one "Full" takes 3.4 W instead of 2.1.
  - It only works with the real time of the graphics chip: told the processor's 3-8 ms alone, Android took the frame for easy and did nothing. The time
    is measured in every mode now, not only for the dynamic resolution. Where the driver cannot tell it, all stays as it was.
  - To look at it: `dumpsys performance_hint`, `effective uclamp.min` in `/proc/<pid>/task/<tid>/sched` (2 without, 600-720 with), and the action `app`
    with `frameHints` on|off. `tools/sl.ps1` drops a value of 0, so a switch that took 0 for off was never off.
- [x] **PH61 The screen refreshes no more often than the world needs.** At a limit of 30 the Pixel's screen went on at 120 Hz. With the
  world in view the window now asks for the lowest rate the phone has that is a whole multiple of the limit (`FramePacer.LowestRefreshRate`,
  tests; `MainActivity.LimitRefreshRate`); without a limit, on pages and in text only Android decides as before. Milliwatts of the
  phone's own meters, Pixel 7 Pro in Dore, "Light", limit 30, three alternating rounds within 3% of each other: display 298 at 120 Hz and
  239 at 60, the rest (mostly `S6M_LLDO1`) 387 and 335; frames as even as before (33.4 ms). All meters together, two readings each, 2026-12-31:
  about 920 at a limit of 30, 1,140 at 60, 1,700-2,000 without a limit, so the setting says what each costs. Not tried: a phone with 90 Hz.
- [x] **PH62 Time of day.** Night in the world is hard to see on a phone. Settings, 3D world, "Time of day" has what the desktop has under
  World, Environment (`ChooseEnvironment`): as it is there, sunrise, midday, sunset, midnight. Midday seen in Dore at its night.
- [x] **PH63 Your own profile, and notes about others.** Both could only be read on the phone. "About" and "Real life" of the own profile and
  "Your notes" on others' have a pen; the sheet says who can read it, stays until the grid has the text (`ProfileViewModel.SaveTextAsync`
  reads it back) and tells there what went wrong; left by Back it keeps what was typed until the page is closed. Seen on the Pixel 7 Pro,
  2026-12-31: a draft after Back, two lines saved, a note on the other test account there again after closing the page, and emptied. Not
  seen: a refused text.
- [x] **PH64 Places visited and names on the map.** "Visited last" said the region twice where the parcel is called like it, and began with
  the place one is at. Now the parcel, and under it region and day (`PlaceText.ParcelOf`, tests), without the place one is at. On the map a
  name pushed back from the edge lay on the dot it names (`MapTileView`, on the desktop too); it goes to the other side now.
- [x] **PH65 Picks and links in profiles.** Seen on the Pixel 7 Pro on 2026-12-31. A profile lists the picks (the first five, then "Show all");
  one opens a page with its picture, text, "Teleport", "Show on the map" and "Copy a link" (`PickPanel`). Picks are kept for years:
  when the map says that the region does not exist the page says so and offers no teleport. Places and web addresses in
  "About", "Real life" and the text of a group are rows below it (`LinkedText.AddPart`); before, they could not be tapped. The groups
  show their pictures. "In Second Life since" has the month and the age.
- [x] **PH82 Writing notes.** "+" in Your things opens `NotePanel` for a new notecard: the name may be left empty, the first line with words serves then. The
  pencil on a notecard one may change opens the same page; things embedded in it stay as tokens in the text. What is not saved lies on the disk a second
  after the typing pauses (`NoteWriter`, tests; the same place as the editor on the desktop uses), and is offered again. Back asks when there is something
  to lose. A notecard that was made but did not get its text is not made twice by the next try.
  Seen on the Pixel on 2027-01-01: a note written, the app stopped before saving, the text there again, saved, opened, changed, a change thrown away.
  Not seen: saving a notecard with things in it, one of many pages, and a save that fails.
- [x] **PH81 Finding chats and what was said.** The magnifier on Chats opens `ChatSearchPanel`. With nothing typed it lists earlier chats that are closed
  (from the log of conversations; groups only while one is a member, no conferences). Typed words find chats by name, and from two letters on the newest
  100 messages in all saved chats, without regard to capitals and accents (`SavedMessages`, tests; read beside the screen's thread after a pause in
  typing). A tap on a message opens its day (`SavedChatPanel`: to read only, at that line, with buttons to the days before and after, and one into the
  chat). Lines of the viewer itself are not found. Message lists no longer give a screen reader the small buttons of the scroll bar (`PageList`).
  Seen on the Pixel on 2027-01-01: NopBot's chat closed, listed, found by name and by words, a day opened at the line, the next day, the chat opened
  again. Nearby chat was found too. Not seen: a group chat found, more than 100 messages, a folder with years of chats.
- [x] **PH80 Choosing people.** `PeoplePickPanel` is the phone's page for the shared `ResidentPickerViewModel`: friends online, who was written with or met,
  who is near, friends offline, and a search in all of Second Life. Where one person is wanted a tap is the answer; where several can be, rows have check
  marks and a button below says what comes of it. It is behind "+" in Chats (before, that led to the People tab, where a second menu had to be gone
  through), "Start a chat with more people"/"Add people" in the menu of a chat, and "Give to somebody" in the menu of an item
  (`MainViewModel.GiveToSomebodyAsync`). Also on the desktop: people with a chat are offered, somebody found by a search and chosen stays in the list
  (test), and a chat with several people is called after them (`ConferenceTitle`, tests). Seen on the Pixel on 2027-01-01: NopBot found, chosen and the
  chat opened; a notecard given from its menu, which NopBot received; the menu and the list of people of a conference that the diagnostics started with
  NopBot alone. Not seen: a chat started with several people or joined by more, which takes a third account.
- [x] **PH79 Newest things, folders, emptying the Trash.** "Newest things" on top of "Your things" lists the last 200 that came in, from all folders
  but the Trash, with the folder each lies in (`OwnThings.Newest`, tests): what somebody gave is found without knowing where it went. Folders
  somebody made, and outfits, have the menu of PH78 (`MainViewModel.OwnFolders.cs`). Before one goes to the Trash a question says how much is in it and
  which outfits need it (`FoldersLinkingInto`, tests); one with something worn, a gesture in use or a protected folder in it is refused. "Empty the
  Trash" stands first there and asks with the amount. Seen on the Pixel on 2027-01-01: an old test outfit put back, renamed, thrown away and deleted;
  the folder of a gesture in use refused; the questions about a folder that outfits need and about emptying, both cancelled. Not seen: the Trash
  really emptied from the phone (the same call as on the desktop), a protected folder. Left: several items at once.
- [x] **PH78 Order among one's things.** Items could be opened on the phone but not renamed or thrown away. Three dots beside each one in "Your things"
  (`ItemPages.ShowMenu`, `MainViewModel.OwnItems.cs`): "Open", "Rename" where the rights allow it (`OwnThings.CanRename`, tests) and "Move to the
  Trash". That can be undone, so it asks only when outfits or other links lead to the item (`FoldersLinkingTo`, tests); what is worn or in a protected
  folder is refused. The Trash stands with the first folders, what went there last on top; there the menu has "Put it back" (to where
  it was if it went there since the sign-in, else to the folder for its kind, `RestoreFolderType`) and "Delete it for good", which asks. A link, as in an outfit, has no menu: it stands for something elsewhere. A
  gesture opened here can be played and a calling card leads to the profile; both said they need a computer. Seen on the Pixel on 2027-01-01: a notecard
  renamed twice, thrown away, put back to its kind's folder and to where it was, and deleted; a worn watch refused; the card of a gesture, a
  calling card. Not seen: the question about links, a protected folder, throwing a gesture away. The rest is PH79.
- [x] **PH77 Gestures in and out of use, and questions with verbs.** The three dots beside a gesture (`GesturesPanel`) open a menu: what it does, its
  chat word, "Play", and "Use it" or "Stop using it" (`ToggleGesturesAsync`, as on the desktop). The grid takes up to ten seconds, so the row says "One
  moment…" until then, and only one change is made at a time. Names have two lines: many differ only at their end. A question's button says what it does
  ("Leave", "Block", "Delete") beside "Cancel" in place of "Yes" and "No" (`QuestionVerb`, the first word of the title, tests). Seen on the Pixel on
  2027-01-01: one gesture out of use and back, one that took the place of another with the same word, "Leave Bad Coders?" cancelled. Not seen: the message
  for a second change during the first, and the other questions.
- [x] **PH76 Names of chats.** A chat with somebody who is neither a friend nor near was called "nopbot Resident": a message, and a chat kept
  from the last session, bring only the old account name. Now it has the name the lists of people show (`MainViewModel.ChatTitles.cs`): at
  once the one last heard of, also in an earlier session, then what the grid says, with one request for all chats that open together. The
  same name stands in banners, notifications, payments and calls (`ResidentNameFor`). Who never chose a display name is no longer called
  "name (name)" (`ViewerNameFormatter`, as `getCompleteName`, llavatarname.cpp:174). The desktop has all of it. Seen on the Pixel 7 Pro on
  2027-01-01: the list right after signing in, a message that came in, and the same transcript before and after a restart.
- [~] **PH75 List of payments, groups with a fee.** "Payments" under "You" (`PaymentsPanel`): the balance, what came in and went out in 30
  days, and each payment by day with the newest first, from the same `money_log.jsonl` as on the desktop (`MoneyLogRow` is shared). A tap
  tells more and opens the menu of the person, or the group. Who is neither a friend nor near is listed by the name the lists of
  people use, no longer "nopbot Resident"; that goes for the owner of an object too (`ShownNameAsync`). An invitation to a group that costs L$
  can be accepted, here and on the desktop: a question names the fee and what is left; "No" brings the invitation back, and the
  library sends nothing unless the sum agreed to is the one in the invitation (test). Questions that follow from a tap now come before
  other cards that wait. Seen on the Pixel 7 Pro on 2027-01-01: L$1 paid to the other test account and L$1 received from it, twice,
  both in the list and in the balance, the list again after a restart; the question about a fee with an invitation made up for it
  (`sampleInvitation`), answered with "No". Text only, signed in for 100 s, without the list open: 323 MB. Left: nobody has paid a fee to join a group yet.
- [~] **PH74 Paying and buying.** Requests to pay or buy led nowhere on the phone. "Pay" is in the menu of a person, and in that of an object in
  the 3D world that takes money; "Buy for L$..." or "Get it for free" in that of one that is for sale (`PhonePayments`). The sheet shows the
  balance, up to four amounts to tap, a box with the number keyboard and a message for a person; for an object its own prices, what is
  sold, by whom and what is inside. What one cannot afford is grey. Money goes only after a question that names the sum, who gets it and
  what is left, whatever the desktop's limit (`PayConfirmAbove`) says. An object held with a finger is asked for its name and price first,
  for up to 0.6 s. Found on the way, on the desktop too: something free was bought at the price it had by then, unasked (now the region
  refuses); "Bought" was said of refused sales; the price was read from the part pointed at and not from the whole object; a refusal
  was followed after 20 s by "object buy timeout". Seen on the Pixel 7 Pro on 2026-12-31 with a box of the other test account: its prices, a free copy
  that arrived, a price raised while the question was open (refused, nothing paid). Paying a person: see PH75.
  Left: a real payment to an object, a purchase that costs something, what RLV forbids.
- [x] **PH73 Finding words in a chat.** "Find in this chat" stands in the menu behind the title of every chat that is not empty; the title of nearby chat can be
  tapped for it now, and has "Who is near you" too. The title becomes the box, only the lines with the words stay, with the place marked
  (`TextFind`, tests: capitals and accents do not matter; what is searched is what stands on the screen, not the spoken line with its time and
  "says", which the desktop's filter goes by). Under them stands how many were found and since which day, and where the grid keeps more
  "Look further back", which reads up to five pages of 100 until something comes. A tap on a line goes to it in the whole chat and marks it for
  a moment; Back leaves the search first. Seen on the Pixel 7 Pro on 2026-12-31 in the chat with the other test account. Not seen: a search in a
  group chat with messages, and a line found in a translation.
- [x] **PH72 What friends may do, where they are, and ending a friendship.** None of it could be done on the phone. A friend's profile has
  "As your friend, they may" with three switches (see when you are online, see where you are, edit your objects; the last asks first, and
  without the first the second is off and grey). The menu of a friend who is online and allows it has "Show on the map": the map opens at
  once, says "Looking for ..." and then the region's name, and stops following when it is left. Shared with the desktop
  (`MainViewModel.LocateFriendAsync`): a friend who is not followed is looked for anew instead of shown where they were the last time, and
  the region has its name instead of its numbers. "Remove friend" in the menu asks first. The map on the phone keeps to RLV's
  `@showworldmap`, as on the desktop. Seen on the Pixel 7 Pro with the other test account on 2026-12-31: the online and the map right given and
  taken arrived there, the account was found in another region, and the friendship ended on both sides. Not seen: the right to edit objects
  given (its question was answered with No), and a map forbidden by RLV.
- [x] **PH71 The base of Avalonia once in memory.** Of 359 MB in text only (Pixel 7 Pro, Dore, 100 s after signing in) the managed heap is
  33. 30 MB were `.bss`, where Android's loader unpacks the libraries of the common store, and 24 the copies the runtime makes of them
  (`/nativememory` `maps`). PH22 left there what is needed before the first line of the app: Android asks for the class of the app, and that is
  one of Avalonia's. `StartupHook` now attaches `MappedLibraries` at the end of the runtime's own start (`DOTNET_STARTUP_HOOKS` in
  `Environment.txt`, `StartupHookSupport`; hot reload uses the same), so 15 more libraries, 5 of them Avalonia's, are read from files.
  335 MB, one screen buffer of 10 MB fewer by chance; memory that the system cannot drop: 23 MB less. The start takes 0.90 s, 0.915 before
  (12 each, in turn). The 3D world, settings and map open as before.
  - The hook may not ask Android for anything: `Application.Context` needs the class that is being looked for. The folder comes from `/proc/self/maps`.
  - Tried: `AndroidSkipCompression` for the core library and `Mono.Android`. The loader then copies them to the native heap: nothing gained.
  - Left: 18 MB of `.bss` and 14 of copies for those, 42 of compiled code and type data, 40-50 of screen buffers (Android keeps 4 or 5), 32 of the
    graphics driver and Skia, 39 of native heap.
- [x] **PH70 Gestures.** There was no way to play one on the phone. "Gestures" under "You" and in the menu of the 3D world lists them
  (`GesturesPanel`), those in use first with their chat word and what they do (`GestureSummary`, tests), above all what they say aloud. A tap
  plays or stops; in the world the page closes, so that one sees it. What one not in use does is not known, so it asks first. Seen on
  the Pixel in Dore on 2026-12-31 with "wave", from text only and in the world. Found on the way, on the desktop too: a gesture's line for an object
  (`/934 ...`) was said aloud with its number (`GestureClient`, test `GestureChatForAnObjectGoesToItsChannel`); played on the phone,
  nothing of it came in nearby chat. Not tried: saying yes to one not in use. Not there: taking one out of use, editing.
- [x] **PH69 The list of chats, and places to discover.** The second line of a chat was often something the viewer wrote ("You are signed in as").
  Now it is what somebody said last, with "You:" for own words (`ChatPreview`, tests); "Nearby" says how many people are near until
  somebody speaks there. "Destination Guide" under "Places" opens secondlife.com/destinations in the browser. Its pages link to
  `maps.secondlife.com`, whose page has a button into the app (see PH66). The row was seen, but not tapped on the phone, as it leaves the app.
  Text only, signed in, 2026-12-31: 355-374 MB; 428 MB after leaving the world.
- [x] **PH68 Taking pictures.** "Take a picture" is the first row of the menu in the 3D world. The view is drawn once more, as many dots as the
  screen has, without names, HUD and buttons (`WorldViewport.CaptureSnapshotAsync`), and shown on a page (`PhotoPanel`) with "Save" and
  "Share"; left without either, it is gone. Saved ones go to `Pictures/FopSLop Viewer` through `MediaStore`, shared ones through a
  `FileProvider` that reaches one folder of the cache (`SharedFiles`); neither needs a permission. Taken on the Pixel in Dore, upright, 1080x2340,
  and looked at turned sideways; saving and Android's share sheet were tried in the emulator only, to keep test pictures out of a real gallery.
  Not there: uploading it to Second Life, which costs L$.
- [x] **PH67 Own picks, and a place in a message.** Seen on the Pixel on 2026-12-31. The own profile has "Recommend this place", which starts with
  the name and text of the land; an own pick can be edited, moved to where one is and deleted (`PickWriter`, `PickPanel`). Tried with two
  picks in Dore, both deleted again. The plus beside the message box ("Share") puts a link to where one is into the box, or gives a
  thing; nearby chat has none, as everybody there knows the place. "User not online - message will be stored" was shown as said by the
  person, counted as unread and could be answered by the automatic answer; it is a line of Second Life now, also on the desktop.
- [x] **PH66 Second Life links from other apps.** `secondlife://` and `x-grid-location-info://` links open the app (intent filters of
  `MainActivity`, `PhoneScreen.OpenLink`, `LinkTarget` with tests). As on the desktop the link is not trusted: a place is shown with
  "Teleport", a person or a group by their page, whatever else the link asks for. Signed out, a place becomes "Start at" for once, a
  person or a group is shown after signing in. Tried with `am start` signed in, signed out and with the app closed.
  Links to `maps.secondlife.com` are declared too, but from Android 12 on the browser keeps them unless the user allows the app under
  "Open by default" in Android's settings, as the site does not name this app; the web page itself has a `secondlife://` button.
- [x] **PH60 No finer than the eye sees.** The world is drawn with at most two pixels for each point of the layout
  (`WorldViewport.MaximumPixelsPerPoint`, Android only): 823x1783 instead of 1080x2340 on a Pixel 7 Pro; names, HUD and buttons keep all pixels, a
  snapshot too. Side by side at true size hardly a difference, also in "Light" without edge smoothing. Milliwatts of the phone's own meters,
  30 frames a second, Dore, medians of 4 alternating rounds:

  | view | graphics | memory |
  |---|---|---|
  | "Full", standing | 1,083 > 643 | 345 > 270 |
  | "Light", standing | 192 > 142 | 186 > 168 |
  | "Light", turning | 209 > 164 | 189 > 192 |

  "Full" without a frame limit: 32 > 25 ms a frame.
  - Where the power goes in "Light" at 30: processor 110 mW, graphics and memory about 190 each, screen 290. So work saved on the processor saves
    little battery. Its profile (`simpleperf`, below) is flat besides: 32% of a core for the interface thread, 22% for the one that composes the window.
  - In "Full" at all pixels: ambient occlusion 135 mW of graphics and 30 of memory, bloom 65, tone mapping 25. In "Light", drawn whole each frame:
    drawing the sky last saves 35, refraction in water costs 12 and 10.
  - Tried without a gain, do not repeat: `glInvalidateFramebuffer` before every full-screen pass, copy and at the end of the frame (graphics the same,
    memory at most 2% less), and `BitmapCache` on the buttons over the world, which helps on the desktop.
- [x] **PH39 Text only gives back what using it took.** Folders and one large picture took the app from 365 to 408 MB (total PSS, Pixel 7
  Pro in Dore), and 200 s later it was still there: decoding leaves 25 MB in the array pools, and every tidying of `MemoryBudget`
  waits for the hundreds of MB of the 3D world. `SmallHeapGrowthBytes` (10 MB, set by `IsTextOnly`; test): 20 s after the last touch
  the heap is compacted, and again when the pools have let go; under a finger it waits. The same use now: 389 at its height, 373 after
  45 s; managed heap 66 to 42 MB. The stop is 140-160 ms.
  - The interface may keep 16 MB of graphics memory instead of Skia's 28 (`PhoneApplication`); the map is as smooth. Graphics driver after
    the same use 32 MB, 37 before.
  - After the 3D world: 432 MB after 100 s, 442 after 200 with some use between.
  - Not possible: the empty window behind Avalonia's surface has two pictures as large as the screen (20 MB, seen in `dumpsys
    gfxinfo`, not in PSS). `Window.TakeSurface` takes them away, but Android measures where a window can be touched by what was drawn
    in it: the app looked right and answered to nothing.
  - What is left of the 360: program code 80-120 (the system can drop it), window pictures 40-50, driver 30, native 45, the runtime's code
    memory 43, managed heap 37-42.
- [x] **PH38 Pictures looked at closer.** Two fingers, a double tap (2.5 times, and back) and dragging in `PicturePanel` (`ZoomPicture`,
  `FingerZoom` with tests): up to 8 times, what is under the fingers stays there, no edge is pulled into the view. More than 1024 pixels
  are loaded only when somebody comes closer. The round picture of a profile or a group opens it too.
  - Rows that cannot be tapped are dimmed; the theme's grey field made them stand out. Those that can be given come first in the search.
  - "13 years 0 months" in a profile is "13 years" (`AccountAge`, on the desktop as well).
  - Left: the pinch by hand (`adb` has one finger), a picture larger than 1024.
- [x] **PH37 Finding anything you have.** The search at the top of "Your things" goes through all folders, by name and description and in
  any order of the words, when something is chosen to give away too: folders first (three, then "Show more folders"), then the things with
  the folder each lies in, named so before only described so, newest first. Nothing from the Trash (`OwnThings.FindItems`, tests). It
  looks through the copy of the inventory that is read at sign-in in text only as well, so it asks the grid nothing.
  - A folder that has not changed opens from that copy at once instead of being fetched each time, and going back returns to the
    same place in the list.
  - That copy was the largest thing in the memory of somebody with much: 50,000 invented items held 170 MB after signing in, now 23 MB
    (295 MB allocated, now 53; measured on the computer). The file was read as one text, for which the runtime borrows three
    times its size and keeps it for minutes, and every item was there twice, for the file and for the search. The desktop gains the same.
  - Left: a really large inventory on the phone.
- [x] **PH36 The music of a place.** "Play the music here" under Places and in the menu of the 3D world, while the place has any; then "Stop the
  music" with the song's name. It never starts by itself: the address is asked about first, with "always" and "never" for the site, and each
  further site it leads to as well. `MusicPlayer` (shared; it was in the desktop's window) does the asking, the reconnecting and the fading over an
  `IMusicOutput`; `PhoneMusic` does what Android expects: controls on the lock screen, the buttons of headphones, quiet during a call.
  - Music goes on behind other apps and with the screen off (`MusicGoesOnBehind`), and ends with signing out.
  - Android's `MediaPlayer` is not used: a live station that sends no faster than it is heard made it pause every few seconds ("buffer
    low, pausing"), and AAC never began. `AndroidMusicOutput` cuts the stream into frames (`MusicFrames`, tests) for `MediaCodec` and
    fills an `AudioTrack` some seconds ahead, then sleeps. MP3 and AAC only; anything else is refused with a sentence.
  - Processor behind other apps, Pixel 7 Pro: 9-10% without music. With it 31% frame by frame, 20% with sleeping, 12-14% with
    eight frames handed over at once: each call to the decoder wakes a thread.
  - Heard of by numbers only (a station on the computer at the cable, MP3 with song names and AAC): playing within a second, 85 s
    without a gap, going on after the station broke off, a redirect refused, pause and play by key, stop at signing out.
    On the desktop's fixture: playing, breaking off, the music key, refusing.
  - Left: listening to it; a real place with music; a call, another app's music and pulled-out headphones; the user's own stations.
- [x] **PH35 Less battery in text only, and less compiled at each start.** All numbers from a Pixel 7 Pro in Dore, at the cable.
  - Signed in and left alone, processor time of one minute: 11.6 s (19%) before, 6.2 s (10%) now; behind other apps 12.8 s (21%)
    and 5.8 s (10%). The main thread alone: 6.2 to 0.9 s.
  - The largest part was an endless progress bar on the hidden sign-in form: an invisible one goes on moving and wakes the
    main thread for each picture. Every such bar is made with `PhoneStyle.WorkingBar`, which stops it.
  - `MainViewModel.SetTimerPace`: in text only the timers for sound, animation, detail and moving objects run slowly; the 3D world
    puts them back. The sound thread looks for something to play every 50 ms while it is silent. Seen: 3D at full pace after
    text only, slow again afterwards; a message to the app in the background was a notification 0.7 s after it was sent.
  - What is left are short jobs of the runtime's worker threads. The network is quiet: five requests a minute.
  - Methods compiled in the first minute with signing in: 20,100 before, 16,100 with `--inputbubble` (libraries compiled as one
    unit, allowed since they only ever ship together). A start without an account: 6,160 to 4,860 methods, first picture after 0.94 s
    instead of 1.07 s, package 50 to 52.5 MB, memory the same.
  - `--compilebubblegenerics` as well: 900 methods and 0.73 s, but a package of 80 MB and 90 MB more memory in text only. Not taken.
  - With the bubble all libraries must be compiled in the same build. After a small change the build compiled only some, and
    the app ended at its start with "MVID mismatch"; the target `CompileAllAheadTogether` throws the old ones away.
  - Code that reads a field more than 4 KB into an object cannot be precompiled if the class holds a struct of another library.
    One such struct in `MainViewModel` cost 405 methods at each start, one in `ClientSession` 34: both are in a `StrongBox` now, and
    `LargeClassLayoutTests` watches the two classes. `WorldViewport` has the same trouble through its base class: left so, see PH85.
- [x] **PH34 Giving and wearing single things.** The menu of a person has "Give something" (`GivePickedItemsAsync`, `ThingsPanel` with a
  `ThingChoice`): one picks from one's things, what may not be given is grey, and the view model asks once more and warns of what cannot
  be copied. The card of a garment, body part or object says "Wear it" (added to what is worn; a body part takes the place of the other)
  or "Take it off". The first page of "Your things" finds folders at any depth by name; the names are known without asking the grid.
  Seen in the emulator: a notecard offered to the other test account and received there, a bow and gloves put on and taken off.
  - Text only 100 s after signing in with all of PH30-PH34: 269 MB (258 and 268 before).
  - Left: a thing that cannot be copied, giving several at once.
- [x] **PH33 Outfits.** `OutfitsPanel` (under You and in the menu of the 3D world) on the desktop's `OutfitsViewModel`: wear a saved outfit, add it,
  take off what is in it, favourites, save what is worn under a new name, remove, undo the last change of this session. `WornPanel` lists
  what is worn by kind (`WornThings`, tests) and takes single things off; the body is only shown. The grid does the changing, so it
  works in text only. An outfit without anything in it is not worn any more, on the desktop too: it would have taken everything off.
  Pictures of outfits are held only while the page is seen. Seen in the emulator: hat off and undone, another avatar and back,
  saved and removed. Left: an outfit with a picture, a refusal by RLV.
- [x] **PH32 Notices of groups.** Before, a notice was one line in nearby chat and its text could not be read. Now a row "Notices" stands in the
  list of chats by the time of the newest one, with the number not read (`NotificationHistoryEntry.IsUnread`, kept over a restart), and
  leads to `ReceivedNoticesPanel`; the page of a group has `OlderNoticesPanel` with what the grid keeps (`ReadGroupNoticesAsync`).
  `NoticePanel` shows the text with places and addresses as rows (`LinkedText`, shared with notecards) and takes the item without
  asking a second time. In text only the line in nearby chat is left out.
  - Android tells of a notice without a sound, not for quiet groups. The channel is of default importance: of low importance Android 16
    bundles it with "Signed in", and a tap on the bundle opens the app only.
  - The grid may name the sender of an older notice by the id alone; `PassNoticeOnAsync` looks the name up, on the desktop too.
  - The main buttons had the colour of the phone's wallpaper; the app sets its own blue (`SystemAccentColor*` in `PhoneApp`).
  - Seen in the emulator with the notices of the test group and with made-up ones (`hearNotice`). Left: a real new notice, a group that hides its
    notices, switching notices off for one group.
- [x] **PH31 Your things.** `ThingsPanel` (under You, and in the menu of the 3D world): the inventory one folder at a time, notecards,
  landmarks and pictures first, newest items first, 60 rows at once, a filter in folders with more than 12 items (`OwnThings`, tests).
  `ItemPages` opens them: `NotecardPanel` with the places, addresses and embedded things as rows below the text, a card with Teleport and map
  for a landmark, `PicturePanel` (1024 pixels at most). Offers of these types say "Accept and open", and the line in the chat
  afterwards opens it again; such lines showed the bare address before. Seen in the emulator with a notecard of the other test account.
  - Left: taking what lies in a notecard; an
    offer from an object (its item comes after the answer).
- [x] **PH30 People and groups lead to each other.** The groups in a profile open the group's page (the first five, then "Show all"), the
  partner their profile (no test account has one: unseen); "You" shows the own profile picture (`MainViewModel.SelfPicture`).
- [x] **PH27 Chats as phone apps have them.** Seen on the phone with the other test account:
  - Group chats and conferences have a line under the title (how many are here, whether it is quiet). Tapping the title and
    holding the chat in the list open the same menu (`ChatMenus`): who is here (`ChatPeoplePanel`), quiet for an hour, 8 hours
    or until changed, keep at the top, leave. Leaving from inside closes the page, else the next line would go to nearby chat.
  - Earlier messages load when the first line comes in sight (100 at a time); the button is for chats too short to scroll. The
    list guesses its height while scrolling, so "the size did not change" is no test for a finger's scroll there.
  - Links are shown by name (`MessageParts`, `LinkedPlace`): places, people, groups; web addresses stay whole. The sheet of a
    message offers the teleport, the map at that place, and the profile, named by what the address says and not by the link's label.
  - The chats are there again after the next sign-in (`ReopenChats`, always on here), at most 40 of them.
  - Not seen: the line "A moderator turned your text chat off" (the other account may not moderate), a group with many people,
    links to groups.
- [x] **PH28 Signing in with few taps.** With saved accounts the screen begins with them: one tap signs in, or asks for the password
  when it is not kept; "More" types it again or forgets the account; "Another account" opens the form, and Back leaves it. A kept
  password the grid refuses (reason "key") leads to the form, with a short text instead of the grid's half screen. A shown password
  is hidden again for the next one, and a kept one is never put where it could be shown. Questions the user opened (region, code)
  begin with the keyboard, and its corner key presses their main button; a script's text box does not take the keyboard by itself.
  Seen in the emulator. The code question at sign-in is untried: no test account has one.
- [x] **PH29 Finding people and places.** One search box each on People and Places, with a cross to empty it; Back leaves the search
  before the page (`IGoesBack`). Typing filters what is known already; the search in all of Second Life runs only when asked for,
  by the key of the keyboard or a row.
  - People: residents by name (`SearchResidentsForPickerAsync`), then the usual person menu. Offline friends are one tap away.
  - Places: regions by the beginning of their name and the places directory together (`FindPlacesAsync`, `FoundPlace`); one that
    is not answered does not spoil the other. A tap tells what the place is, then Teleport or the map. `Region/X/Y/Z` and links are
    understood too. Deliberate divergence: adult places are left out until a row at the end of the list is tapped, and that row is
    only there for accounts that chose to see them; the official viewer goes by the account's choice alone.
  - Groups: found together with the people (general ones only, as `FindGroupsAsync` asks for them), five of each until "Show all".
    `GroupPanel` tells members, charter, founder and price, and joins, opens the chat or leaves; also from the menu of a group chat.
    Joining goes through `MainViewModel.JoinGroupAsync` for the desktop too: a refusal was told as "Joined" there before.
  - Left: seeing a join and a refusal happen (tried up to the question only: the test accounts join no groups of others), leaving
    from the page, and events.
- [x] **PH23 List and chat side by side.** In text only from 700 wide on (`PhoneScreen.TwoPanesWidth`), a phone on its side for
  example: the list is 300 wide next to the tabs, with the open chat marked. While typing, the chat has the whole width. Seen on
  the phone, with turning back and forth and the keyboard.
- [x] **PH24 Profiles.** `ProfilePanel` over the desktop's `ProfileViewModel`: picture, about, age, partner, real life, own notes
  and groups, to read only. From the menu of a person, a message in nearby or group chat, and "Your profile" under You. Seen on the
  phone for oneself and for the other test account, opened from their chat. Not seen: partner, real life, notes, and the way in
  from People, the world and a single message. Two things it brought up:
  - A page over a chat selected nearby chat, and Back showed that instead of the chat: what is typed next would have gone to
    everybody around. `ChatPanel.Covered` keeps the chat; seen fixed.
  - Second Life says "not online" of everybody who does not share it. Profiles said "Offline" of them, on the desktop too; now it
    is said only of friends who share it (`ProfileViewModel.OnlineStatusOf`).
- [~] **PH16 Cards.** Seen on the phone, sent by the other test account: friendship (also one sent while signed out), teleport
  offer and request, a notecard, a conference (joined, talked in, left), and the teleport strip. Declined, not accepted, except
  the conference. Script permissions (local, action
  `hearQuestion` with `permissions`): one is a plain Allow or Deny, several are ticked at first except taking money, and Allow with
  nothing ticked says so. Accepted from the card: a notecard, a teleport offer. Left: group
  invitation, accepting a friendship from its card.
- [x] **PH25 Requests can wait.** "Not now" or Back puts a request aside (`PhoneCard.CanWait`, `CardStack.Aside`); a row on top of the
  chats leads back to it, and it counts in the badge. "See their profile first" does the same and opens the profile. They are
  forgotten when signed out. With the app out of sight, requests of residents are told by Android in a channel of their own
  ("Requests and offers"), objects' offers and everything under Do not disturb are not. Under
  Do not disturb they go to that row at once (`CardStack.HoldsBack`), as the official viewer keeps them back; seen, with the reply
  the sender gets.
- [x] **PH26 Changes while out of sight.** Without a surface Avalonia 12.2.1 gives the window a size of one pixel: it measures for that,
  arranges for the whole screen, and does not measure again when the surface is back. A message that came meanwhile left every
  `DockPanel` with its docked parts at size 0, so rows lay across each other, and a request had only its shade. `PhoneScreen`
  measures with its last real size (`MeasureOverride`). Seen before and after, with messages, requests, the 3D world and
  the phone turned meanwhile.

## Step 4: phone services

- [~] **PH12 Sound.** `AndroidAudioDevice` through `VoiceAudioDevices.Factory`: the message sound opened a stream and it paused
  itself after 3 s of silence. Nobody has listened to it. World sounds stop behind
  other apps (`MuteWhenMinimized`, on at the first start). Parcel music is PH36, voice Step 5.
- [x] **PH13 Saved passwords.** `CredentialProtector.Vault` with an AES-GCM key in the Android key store
  (`KeyStoreCredentials`). A text was read back after a restart and a damaged one refused. Kept through the form, the app
  stopped and started, and signed in with it by one tap (emulator; kept on the Pixel too). The smoke accounts are known by digest
  only: `tools/start-phone.ps1 -SignIn -Setting LIBFOPSLOP_VIEWER_TEST_FORM=1` puts it into the form, for test builds
  (`ViewerTestHooks.FindFormCredential`); starts after that need the same setting, or the grid gets a wrong password.
- [~] **PH14 Background, changing networks, notifications.**
  - Android freezes the app seconds after it leaves the screen, and Second Life then signs it out; `SessionService` (a
    foreground service, type `specialUse`) holds it while signed in: still connected after 2 minutes with the screen off and 4
    behind the home screen.
    Google Play asks for a reason for that type, should the app ever go there.
  - After 3 minutes out of sight the textures go: 930-980 MB in front, 640-730 MB then. The world was whole again about
    12 s after coming back. Android sends no memory warnings to an app with such a service, hence the timer.
  - No network: a warning after about 12 s, the session goes on when it is back within 100 s, else it signs in again by
    itself. Both tried by switching the emulator's network off.
  - Notifications for messages open their chat; "Sign out" in the permanent one signs out.
  - Wi-Fi to mobile data and back (emulator, `svc wifi disable|enable`): noticed after 13 s, signed in again after 22 s, both ways.
    Back to Wi-Fi took 100 s and more before, with everything said in between lost (protocol-notes.md, change of address).
    In text only the open chat and what is being written stay, with "Signing in again…" and "Stop" at the top (`StatusStrips` over
    the pages too) and Send greyed; the sign-in screen comes only when it is given up. The 3D world comes back as the 3D world, with a dark page
    and the same line in between.
  - Swiping the app away signs out: disconnected after 1.5 s, the service ends then, Android freezes the app 10 s later; opened
    again it shows the sign-in screen (emulator).
  - Left: the change of networks on a real phone.
- [~] **PH15 Spoken announcements.** `PhoneApp.Speak` hands them to TalkBack. The emulator has no TalkBack: unheard. What a
  screen reader is given was read with `uiautomator dump` for the tabs, a chat, settings, a profile, the world and its menu: every
  button there has a name, a row with a switch is one stop (`PhoneStyle.Switch`), nothing under an open sheet can be reached
  (`CoverablePanel`), and scroll bars and the slider's track are no stops (`PageScroller`, `PlainSlider`); Android ignores
  `AccessibilityView.Raw`. Left: listening to it with TalkBack turned on.
- [x] **PH17 What the desktop's main window did on the side.** The warning about a silent simulator, going away after the
  chosen time and the camera's angle and size for scripts never ran on the phone. Now `PhoneClock`, over `AwayWatch` and
  `CameraReporter`, which the desktop uses too. Seen on the phone: warning and camera report. On the desktop:
  camera report and going away and back. Going away on the phone is untried.

## Step 5: voice

What is shared with the desktop (`VoiceSession`, the talk path, calls) is in `docs/voice-todo.md`; here is what a phone adds.
`PhoneVoice` decides, `NearbyVoicePresence` says when to take part, `VoiceRoute` talks to Android's sound system.

- [x] **PH51 Hearing.** Voice through `AndroidAudioDevice`; underruns of the stream count as `renderStarvations`. Heard from the
  avatar in text only, where the camera stands still. Pixel 7 Pro in Dore, the other test account talking, text only: 7 underruns
  and no late packet in 5,612 packets, also behind the home screen; 3% was lost on the way. In the 3D world 1 underrun in a minute.
  Text only took 350-396 MB with voice, 368 MB without.
- [~] **PH52 Microphone.** `AudioRecord` (source `VoiceCommunication`) with Android's own echo and noise removal, and ours left out where
  Android has it. Android's question comes at the first tap on the microphone or the first call; refused, one can still listen;
  refused for good, a card leads to the settings. A microphone that does not open is switched off and says why. Held down the
  button talks for as long; losing the finger or the app closes it. Allowed, refused and captured on the emulator; on the Pixel
  only test tones were sent (330 and 660 Hz arrived, the second from behind the home screen). Left: a real microphone, by ear.
- [~] **PH53 Route.** Only who talks or calls takes Android's mode for calls (`VoiceRoute`); who only listens leaves other apps' sound alone.
  Loudspeaker first, a headset as soon as there is one, the earpiece by choice, which darkens the screen at the ear. A telephone call
  silences both ways and it goes on after (emulator, `gsm call`). Earpiece chosen in a call on the Pixel: Android's route and the
  proximity lock followed, and both were gone after the call. Left: headsets by wire and Bluetooth, and a real telephone call.
- [x] **PH54 When to be in voice.** By itself in the 3D world (a setting), until 30 s after the app is left; by a tap in text only, or by
  talking, and then until "Leave voice", behind other apps too. Calls need no nearby voice (`VoiceSession.IsNearbyWanted`).
- [x] **PH55 Controls.** Voice bar on every page while in voice, microphone among the buttons of the world (only where there is
  voice), Voice page (who is in it, level, where it is heard), "Call" in chats and in the menu of a person, each voice's volume and
  mute, settings. Both looks, large text, upright and sideways on the emulator. One voice's slider and mute on the Pixel: silent at the
  left end, twice as loud at the right, normal in the middle, and mute and back. One pull of the slider wrote the settings 85 times; now
  once, when it rests. A group's call with the other test account on the Pixel, tones heard both ways.
- [x] **PH56 Behind other apps.** The service takes the type `microphone` while in voice; its notification has the microphone, "Hang up" or
  "Leave voice". A call rings as a notification with Answer and Decline (Answer opens the app: Android gives the microphone only
  to one that is seen), and counts as missed after 30 s. One's own call ends after 45 s without an answer.
- [~] **PH57 Checks.** Calls both ways, declined, missed and unanswered with the other test account (emulator); a call taken on the Pixel.
  Processor on the Pixel, text only, percent of one (small) core: 6-11 not in voice or in voice while nobody talks, 22-25 while
  somebody talks, in front and behind. 7-8 of it is the Opus decoder (1.5 ms for 20 ms of voice on a small core, 0.11 ms on a big one),
  spread evenly over its functions. Unpacking a packet took 35 us, 31 of them for a new cipher each time; kept, it takes 5. In a profile
  of the decoder half the samples land on `Memmove`: that is where the profiler can stop a thread, not where the time goes. The runtime's
  own profiler cannot be switched on from the start of the phone app (`DOTNET_EnableEventPipe`): coreclr crashes.
  Left: the battery itself, over an hour away from the cable, and everything that needs ears.

## Testing on a phone

- `tools/start-phone.ps1` for the one at the cable, `-SignIn`, `-Setting NAME=VALUE` for `LIBFOPSLOP_*` settings. It stops the
  app first: Android reopens an app after an update without them.
- On somebody's own phone: only this app, and a screenshot only while it is in front. Afterwards sign out, stop it, and
  install the normal build over the test build.
- What it costs the battery: `python tools/phone-power.py --serial S` reads the energy meters of a Pixel. Alternate two settings several times: just after
  a change other things run for a while.
- Processor time by thread and library, also native: `adb shell simpleperf record --app org.libfopslop.viewer -e cpu-clock:u --duration 15 -o
  /data/local/tmp/fop.data`, then `simpleperf report -i ... --sort comm,dso`. Only PhoneTest builds allow it (`AndroidManifest.PhoneTest.xml`). The runtime's
  own sampler (`dotnet-trace`) counts waiting threads as busy.
- `adb shell` may not write to the touch screen, so two fingers need a person: pinch, two-finger turn, and the haptics.

## Testing on the emulator

- `tools/start-phone.ps1 -Emulator -SignIn` signs in with the smoke account, `-ScreenOnly` stops at the form.
- With a phone plugged in as well, give adb `-s emulator-5554`.
- Two quick taps: `adb shell "cmd input tap X Y; cmd input tap X Y"`; two adb calls are too slow.
- The on-screen keyboard hides while the computer's works: `adb shell settings put secure show_ime_with_hard_keyboard 1`.
- Behind other apps and without the service the app is frozen, and a request to its diagnostics port hangs: use `curl -m`.
- Diagnostics events of the app: `phone-card` (sheet shown, choices), `phone-toast`, `phone-notification`, `phone-banner`, `phone-voice`
  (the answer about the microphone), `voice-route` (where voices are heard, telephone calls).
- The notification shade: `adb shell cmd statusbar expand-notifications` (`collapse`), then `uiautomator dump` for where "Reply" is.
  A build for the phone and one for the emulator do not share `obj/Release`: delete it in between.
- Large text: `adb shell settings put system font_scale 1.3` (1.0 puts it back); the activity starts anew. A narrow screen:
  `adb shell wm density 540` (320 dp wide; `wm density reset` puts it back). Emulator only.
- `tools/start-phone.ps1 -Emulator` without `-SignIn` opens the test scene, which counts as signed in: Back on a tab puts the app
  behind the others, so a script that presses Back once too often loses its pictures.
- Voice: the other account with the live checks `gui-peer-voice`, `gui-peer-voice-hear` and `gui-peer-voice-call` (`docs/viewer.md`) in Dore.
  A telephone call: `adb emu gsm call 5551234`, `gsm accept`, `gsm cancel`. On somebody's own phone talk with `voice talk=`, a test tone, and
  leave Android's question about the microphone to them.
