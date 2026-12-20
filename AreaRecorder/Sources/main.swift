import AppKit

// Hidden developer commands, used to check the recorder without the UI:
//   AreaRecorder --mix <in.mp4> <out.mp4>          mix all audio tracks into one
//   AreaRecorder --selftest <none|mic|system|both> record 3 s of the main screen's centre
let args = CommandLine.arguments
if args.count >= 4, args[1] == "--mix" {
    let sem = DispatchSemaphore(value: 0)
    var code: Int32 = 0
    Task {
        do {
            try await AudioMixer.mix(input: URL(fileURLWithPath: args[2]), output: URL(fileURLWithPath: args[3]))
        } catch {
            FileHandle.standardError.write("mix failed: \(error)\n".data(using: .utf8)!)
            code = 1
        }
        sem.signal()
    }
    sem.wait()
    exit(code)
}

let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.accessory)
app.run()
