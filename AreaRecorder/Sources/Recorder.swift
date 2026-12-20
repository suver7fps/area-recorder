import AppKit
import AVFoundation
import ScreenCaptureKit

enum RecorderError: LocalizedError {
    case displayNotFound
    case notRecording
    case noFile

    var errorDescription: String? {
        switch self {
        case .displayNotFound: return "Не удалось найти экран для записи."
        case .notRecording: return "Запись не идёт."
        case .noFile: return "Файл записи не был создан."
        }
    }
}

/// Records one rectangle of one display to MP4 with ScreenCaptureKit.
final class Recorder: NSObject, SCStreamDelegate, SCRecordingOutputDelegate {
    var onUnexpectedStop: (() -> Void)?

    private var stream: SCStream?
    private var output: SCRecordingOutput?
    private var tempURL: URL?
    private var mode: AudioMode = .none
    private var stopping = false

    private let lock = NSLock()
    private var finished = false
    private var finishError: Error?
    private var finishCont: CheckedContinuation<Void, Error>?

    func start(rect: NSRect, screen: NSScreen, audio: AudioMode) async throws {
        mode = audio
        let key = NSDeviceDescriptionKey("NSScreenNumber")
        guard let displayID = screen.deviceDescription[key] as? CGDirectDisplayID else {
            throw RecorderError.displayNotFound
        }
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        guard let display = content.displays.first(where: { $0.displayID == displayID }) else {
            throw RecorderError.displayNotFound
        }
        // Our own windows (frame, panel) never get into the video.
        let pid = ProcessInfo.processInfo.processIdentifier
        let mine = content.applications.filter { $0.processID == pid }
        let filter = SCContentFilter(display: display, excludingApplications: mine, exceptingWindows: [])

        // AppKit: bottom-left origin, global. ScreenCaptureKit: top-left origin, per display.
        let f = screen.frame
        let scale = screen.backingScaleFactor
        var src = CGRect(x: rect.minX - f.minX, y: f.maxY - rect.maxY,
                         width: rect.width, height: rect.height).integral
        src = src.intersection(CGRect(origin: .zero, size: f.size))
        var pw = Int((src.width * scale).rounded()); pw -= pw % 2
        var ph = Int((src.height * scale).rounded()); ph -= ph % 2
        pw = max(pw, 16); ph = max(ph, 16)
        src.size = CGSize(width: CGFloat(pw) / scale, height: CGFloat(ph) / scale)

        let cfg = SCStreamConfiguration()
        cfg.sourceRect = src
        cfg.width = pw
        cfg.height = ph
        cfg.showsCursor = true
        cfg.minimumFrameInterval = CMTime(value: 1, timescale: 60)
        cfg.queueDepth = 6
        cfg.capturesAudio = audio.usesSystem
        cfg.excludesCurrentProcessAudio = true
        cfg.sampleRate = 48_000
        cfg.channelCount = 2
        if audio.usesMic {
            cfg.captureMicrophone = true
            cfg.microphoneCaptureDeviceID = AVCaptureDevice.default(for: .audio)?.uniqueID
        }

        let url = FileManager.default.temporaryDirectory
            .appendingPathComponent("arearecorder-\(UUID().uuidString).mp4")
        tempURL = url

        let stream = SCStream(filter: filter, configuration: cfg, delegate: self)
        let oc = SCRecordingOutputConfiguration()
        oc.outputURL = url
        oc.outputFileType = .mp4
        oc.videoCodecType = .h264
        let out = SCRecordingOutput(configuration: oc, delegate: self)
        try stream.addRecordingOutput(out)
        try await stream.startCapture()
        self.stream = stream
        self.output = out
    }

    /// Stops, finalizes the file and puts it on the Desktop. Returns the final URL.
    func stop(to destination: URL? = nil) async throws -> URL {
        guard let stream, let output, let tempURL else { throw RecorderError.notRecording }
        stopping = true
        try? stream.removeRecordingOutput(output)
        do {
            try await waitForFinish(timeout: 10)
        } catch {
            if !FileManager.default.fileExists(atPath: tempURL.path) { throw error }
        }
        try? await stream.stopCapture()
        self.stream = nil
        self.output = nil

        guard FileManager.default.fileExists(atPath: tempURL.path) else { throw RecorderError.noFile }
        let dest = destination ?? Self.destinationURL()
        if mode == .both {
            // System sound and microphone come as two audio tracks: mix them into one.
            try await AudioMixer.mix(input: tempURL, output: dest)
            try? FileManager.default.removeItem(at: tempURL)
        } else {
            try FileManager.default.moveItem(at: tempURL, to: dest)
        }
        return dest
    }

    static func destinationURL() -> URL {
        let desktop = FileManager.default.urls(for: .desktopDirectory, in: .userDomainMask)[0]
        let df = DateFormatter()
        df.locale = Locale(identifier: "ru_RU")
        df.dateFormat = "yyyy-MM-dd 'в' HH.mm.ss"
        let base = "Запись экрана \(df.string(from: Date()))"
        var url = desktop.appendingPathComponent("\(base).mp4")
        var n = 2
        while FileManager.default.fileExists(atPath: url.path) {
            url = desktop.appendingPathComponent("\(base) (\(n)).mp4")
            n += 1
        }
        return url
    }

    // MARK: Completion

    private func waitForFinish(timeout: TimeInterval) async throws {
        try await withCheckedThrowingContinuation { (cont: CheckedContinuation<Void, Error>) in
            lock.lock()
            if finished {
                let err = finishError
                lock.unlock()
                if let err { cont.resume(throwing: err) } else { cont.resume() }
                return
            }
            finishCont = cont
            lock.unlock()
            DispatchQueue.global().asyncAfter(deadline: .now() + timeout) { [weak self] in
                self?.complete(nil)
            }
        }
    }

    private func complete(_ error: Error?) {
        lock.lock()
        guard !finished else { lock.unlock(); return }
        finished = true
        finishError = error
        let cont = finishCont
        finishCont = nil
        lock.unlock()
        if let cont {
            if let error { cont.resume(throwing: error) } else { cont.resume() }
        }
    }

    // MARK: Delegates

    func recordingOutputDidFinishRecording(_ recordingOutput: SCRecordingOutput) {
        complete(nil)
    }

    func recordingOutput(_ recordingOutput: SCRecordingOutput, didFailWithError error: Error) {
        complete(error)
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        complete(error)
        if !stopping {
            DispatchQueue.main.async { [weak self] in self?.onUnexpectedStop?() }
        }
    }
}
