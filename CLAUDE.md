# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project

`AreaRecorder/` is **Area Recorder**, a native macOS (15+) screen recorder: press ⌘⇧6, drag a rectangle, pick a sound source on a small panel, record; ⌘⇧6 again stops and saves an MP4 to the Desktop. UI strings are in Russian. A separate native Windows version is planned but not started (the user wants two non-cross-platform apps, not one shared codebase).

User-chosen behaviour to preserve: hotkey only (no Dock icon, no menu-bar item — `LSUIElement`), one hotkey toggles start/stop, sound modes none / mic / system / both, MP4 only, cursor visible, save to Desktop.

## Build & run

There is no Xcode project or SwiftPM package: `build.sh` calls `swiftc` directly (Swift 5 language mode, `-O`), builds arm64 and x86_64, `lipo`s them and ad-hoc signs the bundle.

```bash
AreaRecorder/build.sh                      # -> AreaRecorder/build/Area Recorder.app
open "AreaRecorder/build/Area Recorder.app"
```

The user runs the installed copy at `/Applications/Area Recorder.app`. After a rebuild, quit the running instance and copy it over: `pkill -f "Area Recorder.app/Contents/MacOS/AreaRecorder"; ditto "AreaRecorder/build/Area Recorder.app" "/Applications/Area Recorder.app"`.

Ad-hoc signing means each rebuild changes the code hash, so macOS may ask again for Screen Recording / Microphone permission.

## Testing

No unit tests. Two hidden CLI modes in the binary are the way to check behaviour without the UI:

```bash
BIN="AreaRecorder/build/Area Recorder.app/Contents/MacOS/AreaRecorder"
"$BIN" --mix in.mp4 out.mp4      # AudioMixer only: merge all audio tracks into one
# Record 3 s of a 640x400 rect in the main screen's centre; mode = none|mic|system|both.
# Launch through `open` so the app (not the terminal) is the TCC-responsible process:
open -n -W --stdout log.txt --stderr log.txt "AreaRecorder/build/Area Recorder.app" --args --selftest system out.mp4
```

Check results with `ffprobe` (stream count/duration) and `ffmpeg -af volumedetect` (system audio is silent unless something plays, e.g. `afplay /System/Library/Sounds/Glass.aiff` during the test). The interactive hotkey → overlay → panel flow can only be tested by hand.

## Architecture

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
