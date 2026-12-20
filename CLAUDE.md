# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project

**Area Recorder**: press a hotkey, drag a rectangle, pick a sound source on a small panel, record; the hotkey again stops and saves an MP4 to the Desktop. UI strings are in Russian. Published at github.com/suver7fps/area-recorder (public).

Two separate native apps on purpose (the user does not want a cross-platform codebase); keep their behaviour in sync:
- `AreaRecorder/`: macOS 15+, Swift/AppKit/ScreenCaptureKit, hotkey ⌘⇧6.
- `Windows/`: Windows 11 only, C# .NET 8 WinForms + Windows.Graphics.Capture, hotkey Ctrl+Shift+6, framework-dependent single-file exe.

User-chosen behaviour to preserve: hotkey only (no Dock icon, no menu-bar item — `LSUIElement`), one hotkey toggles start/stop, sound modes none / mic / system / both, MP4 only, cursor visible, save to Desktop.

## macOS: build & run

There is no Xcode project or SwiftPM package: `build.sh` calls `swiftc` directly (Swift 5 language mode, `-O`), builds arm64 and x86_64, `lipo`s them and ad-hoc signs the bundle.

```bash
AreaRecorder/build.sh                      # -> AreaRecorder/build/Area Recorder.app
open "AreaRecorder/build/Area Recorder.app"
```

The user runs the installed copy at `/Applications/Area Recorder.app`. After a rebuild, quit the running instance and copy it over: `pkill -f "Area Recorder.app/Contents/MacOS/AreaRecorder"; ditto "AreaRecorder/build/Area Recorder.app" "/Applications/Area Recorder.app"`.

Ad-hoc signing means each rebuild changes the code hash, so macOS may ask again for Screen Recording / Microphone permission.

## macOS: testing

No unit tests. Two hidden CLI modes in the binary are the way to check behaviour without the UI:

```bash
BIN="AreaRecorder/build/Area Recorder.app/Contents/MacOS/AreaRecorder"
"$BIN" --mix in.mp4 out.mp4      # AudioMixer only: merge all audio tracks into one
# Record 3 s of a 640x400 rect in the main screen's centre; mode = none|mic|system|both.
# Launch through `open` so the app (not the terminal) is the TCC-responsible process:
open -n -W --stdout log.txt --stderr log.txt "AreaRecorder/build/Area Recorder.app" --args --selftest system out.mp4
```

Check results with `ffprobe` (stream count/duration) and `ffmpeg -af volumedetect` (system audio is silent unless something plays, e.g. `afplay /System/Library/Sounds/Glass.aiff` during the test). The interactive hotkey → overlay → panel flow can only be tested by hand.

## macOS: architecture

- `AppDelegate.swift` owns a state machine (`idle → selecting → configuring → starting → recording → finishing`). The single hotkey's meaning depends on the state (start selection / cancel / start recording / stop). It also handles permissions, alerts, the saved-file notification and `--selftest`.
- `HotKey.swift` uses the Carbon `RegisterEventHotKey` API, which needs no Accessibility permission. ⌘⇧3/4/5 are taken by macOS screenshots, which is why ⌘⇧6 is used.
- `Overlays.swift`: `SelectionOverlay` puts one dimmed borderless window on every screen; the selection is limited to the screen where the drag started. `FrameWindow` draws the dashed (configuring) or red (recording) border *outside* the selected rect.
- `ControlPanel.swift`: the floating panel (sound choice + Record/Cancel/Quit, then timer + Stop), positioned below/above/inside the selection. Also defines `AudioMode`; the last mode is stored in `UserDefaults`.
- `Recorder.swift`: ScreenCaptureKit `SCStream` + `SCRecordingOutput` (H.264 MP4) writes to a temp file. Points to note:
  - AppKit rects (global, bottom-left origin) are converted to display-local, top-left `sourceRect`; pixel size is forced even.
  - The app's own windows are excluded via `SCContentFilter(excludingApplications:)`, so the frame and panel never appear in the video.
  - Mic uses `captureMicrophone`; system audio uses `capturesAudio`.
  - Stop = `removeRecordingOutput`, wait for the delegate's finish (10 s timeout), `stopCapture`, then move the file to the Desktop.
- `AudioMixer.swift`: in "both" mode SCK writes system audio and mic as **two separate audio tracks**, which most players don't play together. After recording, `AVAssetReaderAudioMixOutput` mixes them into one AAC track while video samples are copied without re-encoding.

## Windows

Build (works on this Mac too thanks to `EnableWindowsTargeting`; the SDK is at `~/.dotnet/dotnet`, not on PATH). The exe can only be run and tested on Windows, which is not available here:

```bash
cd Windows
~/.dotnet/dotnet build -c Release
~/.dotnet/dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

Architecture: it mirrors the macOS app. `AppController` (an `ApplicationContext`, no main form) runs the same state machine; `HotKey` uses `RegisterHotKey` on a message-only window. The app is Per-Monitor-V2 DPI aware, so all rectangles are physical pixels. Overlay and frame forms ignore `WM_DPICHANGED` so they keep exact monitor bounds.
- `Overlays.cs`: `SelectionForm` (one per monitor) shows a frozen screenshot, dimmed. `FrameWindow` is a click-through border.
- `ControlPanel.cs`: the floating panel. The panel and frame use `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` so they never appear in the video.
- `Recorder.cs`:
  - WGC captures the whole monitor (`CaptureInterop.cs` does the raw-vtable WinRT↔D3D11 interop via Vortice); each frame is cropped on the GPU into `lastFrame`.
  - Pushes are limited to 60 fps; a heartbeat repeats the last frame on a still screen, because WGC sends frames only on change.
  - A `MediaStreamSource` feeds `MediaTranscoder` (H.264 + AAC MP4) through deferred `SampleRequested` handlers reading from bounded queues. Timestamps are relative to a `Stopwatch` start.
  - Borderless capture is requested via `GraphicsCaptureAccess`.
- `AudioCapture.cs`: NAudio WASAPI loopback and/or mic go through a buffer, resample and stereo conversion, then `MixingSampleProvider`. A pump thread pulls real-time-paced 16-bit chunks with a 50 ms cushion. Silence is played through `WasapiOut` because loopback delivers nothing while nothing plays. Unlike macOS, mixing happens live, so there is no post-processing step.
- Settings (last sound mode, welcome shown) live in `%APPDATA%\AreaRecorder\settings.json`; the saved-file toast uses Microsoft.Toolkit.Uwp.Notifications.
