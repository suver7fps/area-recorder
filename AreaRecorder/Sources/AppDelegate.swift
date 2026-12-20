import AppKit
import AVFoundation
import Carbon
import UserNotifications

final class AppDelegate: NSObject, NSApplicationDelegate, UNUserNotificationCenterDelegate {
    private enum State { case idle, selecting, configuring, starting, recording, finishing }

    private var state = State.idle
    private var hotKey: HotKey?
    private var overlay: SelectionOverlay?
    private var frameWindow: FrameWindow?
    private var panel: ControlPanel?
    private var recorder: Recorder?
    private var selection: (rect: NSRect, screen: NSScreen)?

    private var audioMode: AudioMode {
        get { AudioMode(rawValue: UserDefaults.standard.integer(forKey: "audioMode")) ?? .none }
        set { UserDefaults.standard.set(newValue.rawValue, forKey: "audioMode") }
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        let args = CommandLine.arguments
        if args.count >= 4, args[1] == "--selftest", let mode = AudioMode(argument: args[2]) {
            runSelfTest(mode: mode, output: URL(fileURLWithPath: args[3]))
            return
        }

        hotKey = HotKey(keyCode: kVK_ANSI_6, modifiers: cmdKey | shiftKey) { [weak self] in
            self?.hotKeyPressed()
        }
        if hotKey?.isRegistered != true {
            alert("Сочетание ⌘⇧6 занято",
                  "Другое приложение уже использует ⌘⇧6. Освободите его и перезапустите Area Recorder.")
        }

        UNUserNotificationCenter.current().delegate = self
        UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound]) { _, _ in }

        if !CGPreflightScreenCaptureAccess() {
            CGRequestScreenCaptureAccess()
        }

        if !UserDefaults.standard.bool(forKey: "welcomeShown") {
            UserDefaults.standard.set(true, forKey: "welcomeShown")
            alert("Area Recorder запущен",
                  """
                  Нажмите ⌘⇧6 и выделите область мышкой.
                  В появившейся панели выберите звук и нажмите «Запись» (или Enter, или ещё раз ⌘⇧6).
                  Остановить запись — снова ⌘⇧6. Видео сохранится на рабочий стол.

                  Значка в Dock и в строке меню нет. Выйти — кнопка «Выйти» в панели.
                  """)
        }
    }

    // MARK: Flow

    private func hotKeyPressed() {
        switch state {
        case .idle: beginSelection()
        case .selecting: cancelAll()
        case .configuring: startRecording()
        case .recording: stopRecording()
        case .starting, .finishing: break
        }
    }

    private func beginSelection() {
        guard CGPreflightScreenCaptureAccess() else {
            showScreenPermissionAlert()
            return
        }
        state = .selecting
        NSApp.activate(ignoringOtherApps: true)
        overlay = SelectionOverlay(
            onSelect: { [weak self] rect, screen in self?.didSelect(rect, on: screen) },
            onCancel: { [weak self] in self?.cancelAll() })
        overlay?.show()
    }

    private func didSelect(_ rect: NSRect, on screen: NSScreen) {
        overlay?.close()
        overlay = nil
        selection = (rect, screen)
        state = .configuring

        let frame = FrameWindow(rect: rect)
        frame.show()
        frameWindow = frame

        let p = ControlPanel(mode: audioMode, selection: rect, screen: screen)
        p.onRecord = { [weak self] in self?.startRecording() }
        p.onCancel = { [weak self] in self?.cancelAll() }
        p.onStop = { [weak self] in self?.stopRecording() }
        p.onQuit = { NSApp.terminate(nil) }
        p.show()
        panel = p
    }

    private func startRecording() {
        guard state == .configuring, let sel = selection else { return }
        let mode = panel?.selectedMode ?? audioMode
        audioMode = mode
        state = .starting

        Task { @MainActor in
            if mode.usesMic, !(await Self.ensureMicAccess()) {
                state = .configuring
                alert("Нет доступа к микрофону",
                      "Разрешите Area Recorder доступ к микрофону в Системных настройках → Конфиденциальность и безопасность → Микрофон.")
                return
            }
            let rec = Recorder()
            rec.onUnexpectedStop = { [weak self] in self?.stopRecording() }
            do {
                try await rec.start(rect: sel.rect, screen: sel.screen, audio: mode)
                recorder = rec
                state = .recording
                frameWindow?.setRecording(true)
                panel?.switchToRecording()
            } catch {
                cancelAll()
                alert("Не удалось начать запись", error.localizedDescription)
            }
        }
    }

    private func stopRecording() {
        guard state == .recording, let rec = recorder else { return }
        state = .finishing
        panel?.close()
        panel = nil
        frameWindow?.close()
        frameWindow = nil

        Task { @MainActor in
            do {
                let url = try await rec.stop()
                notifySaved(url)
            } catch {
                alert("Не удалось сохранить запись", error.localizedDescription)
            }
            recorder = nil
            selection = nil
            state = .idle
        }
    }

    private func cancelAll() {
        overlay?.close()
        overlay = nil
        panel?.close()
        panel = nil
        frameWindow?.close()
        frameWindow = nil
        selection = nil
        state = .idle
    }

    // MARK: Permissions & messages

    private static func ensureMicAccess() async -> Bool {
        switch AVCaptureDevice.authorizationStatus(for: .audio) {
        case .authorized: return true
        case .notDetermined: return await AVCaptureDevice.requestAccess(for: .audio)
        default: return false
        }
    }

    private func showScreenPermissionAlert() {
        NSApp.activate(ignoringOtherApps: true)
        let a = NSAlert()
        a.messageText = "Нужно разрешение на запись экрана"
        a.informativeText = "Включите Area Recorder в Системных настройках → Конфиденциальность и безопасность → Запись экрана и системного аудио, затем перезапустите приложение."
        a.addButton(withTitle: "Открыть настройки")
        a.addButton(withTitle: "Отмена")
        if a.runModal() == .alertFirstButtonReturn,
           let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture") {
            NSWorkspace.shared.open(url)
        }
    }

    private func alert(_ title: String, _ text: String) {
        NSApp.activate(ignoringOtherApps: true)
        let a = NSAlert()
        a.messageText = title
        a.informativeText = text
        a.runModal()
    }

    private func notifySaved(_ url: URL) {
        let content = UNMutableNotificationContent()
        content.title = "Запись сохранена"
        content.body = url.lastPathComponent
        content.userInfo = ["path": url.path]
        let req = UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil)
        UNUserNotificationCenter.current().add(req)
    }

    func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification,
                                withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void) {
        completionHandler([.banner, .sound])
    }

    func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse,
                                withCompletionHandler completionHandler: @escaping () -> Void) {
        if let path = response.notification.request.content.userInfo["path"] as? String {
            NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: path)])
        }
        completionHandler()
    }

    // MARK: Self-test (developer use)

    private func runSelfTest(mode: AudioMode, output: URL) {
        guard let screen = NSScreen.main else { exit(2) }
        let f = screen.frame
        let rect = NSRect(x: f.midX - 320, y: f.midY - 200, width: 640, height: 400)
        Task { @MainActor in
            let rec = Recorder()
            do {
                try await rec.start(rect: rect, screen: screen, audio: mode)
                try await Task.sleep(nanoseconds: 3_000_000_000)
                let url = try await rec.stop(to: output)
                print("saved \(url.path)")
                exit(0)
            } catch {
                FileHandle.standardError.write("selftest failed: \(error)\n".data(using: .utf8)!)
                exit(1)
            }
        }
    }
}
