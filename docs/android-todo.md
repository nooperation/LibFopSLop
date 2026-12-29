# Phone app todo (Android)

Goal: a phone app with its own touch interface over the renderer, scene, services and view models of the desktop
viewer. Avalonia on the phone too (user decision 2026-12-28: `Avalonia.Android` may be used, same version as the rest).

Status: `[ ]` open, `[x]` done and verified (say how), `[~]` partly done (say what is left).

## What is needed to build and run

- Building: the .NET Android workload, a JDK and the Android SDK (platform 37). All three came with Visual Studio on the
  development computer. `dotnet build LibFopSLop.Android -c Release`; the package is
  `LibFopSLop.Android/bin/Release/net11.0-android/org.libfopslop.viewer-Signed.apk` (56 MB, untrimmed).
- Running: a 64-bit phone with Android 10 or newer, OpenGL ES 3 and USB debugging on. `tools/start-phone-fixture.ps1`
  builds, installs, forwards the diagnostics port and starts the offline scene; then `tools/sl.ps1 status -Port 18768`.
- `-p:PhoneTest=true` makes the build take `LIBFOPSLOP_*` settings from whoever starts it (what the environment is on a
  computer). Any app on that phone could then drive the viewer through it: for tests only, never hand it out.
- An emulator is not set up. It draws with the computer's graphics chip, so it could check layout but not speed.

## Step 1: shared project

- [x] **PH1 `LibFopSLop.Viewer`.** Split off from `LibFopSLop.Avalonia` 2026-12-28; namespaces unchanged. Render
  regression before and after: the same six results, the default view byte for byte; all suites pass; `/status` has the
  same fields. Not checked: a signed-in session.
- [x] **PH2 Diagnostics server without windows.** `DiagnosticsServer` is shared; the 97 actions that need a desktop window
  are in `DesktopDiagnosticsServer`. Sixteen actions tried in the running fixture, among them moved, kept and unknown ones.
- [x] **PH3 `WorldView`.** The 87 bindings and the wiring that needs only the view model, once for both apps.

## Step 2: test scene on a phone

- [~] **PH4 `LibFopSLop.Android`.** One screen with the world view and the reason when it cannot be drawn; ultra-lite on at
  the first start. Builds (arm64). **Never run: no phone yet.**
- [ ] **PH5 First run.** Watch for: `GlSurfaceControl` on Avalonia's EGL context (pictures go the copied way,
  `CopiedPictures`), shader compile errors of a phone's driver, extensions that so far came from ANGLE, ETC2 textures
  (`World/WorldEtc2Encoder.cs`, only its arithmetic is tested), start-up time.
- [ ] **PH6 Measure.** Frame time, memory and heat over ten minutes, with the fixture and with `-Avatars`. Memory is the
  biggest risk: the desktop viewer has taken over 4 GB in busy cities and Android ends apps far below that. Limits for
  `MemoryBudget` and the texture budget come from this.
- [ ] **PH7 Compiled ahead of time.** ReadyToRun is off because it needs trimming (warning XA0119), so the first minute runs
  in the JIT. Trimming needs the reflection of settings, caches and bindings gone through first.

## Step 3: a usable client

- [ ] **PH8 Sign-in screen.** Read Linden Lab's third-party viewer policy again first; a channel name of its own.
- [ ] **PH9 Nearby chat and messages.** With the on-screen keyboard.
- [ ] **PH10 Touch.** Walking, turning, camera, tap for objects. `ObjectGrabEnded`, context menus and navigation requests of
  `WorldView` are wired in the desktop's `MainWindow` only.
- [ ] **PH11 Teleport and map.**

## Step 4: phone services

- [ ] **PH12 Sound.** `IVoiceAudioDevice` is WASAPI or silent; needs an Android device for output and microphone. Parcel
  music and film use Media Foundation (`SoundPreviewService`, `FilmWriter`).
- [ ] **PH13 Saved passwords.** `CredentialProtector` is Windows only; the Android key store.
- [ ] **PH14 Background, changing networks, notifications.** `PhoneApp.SetInFront` only stops the drawing so far.
- [ ] **PH15 Spoken announcements.** `AnnouncementService` is silent off Windows; TalkBack through Avalonia is unchecked.
