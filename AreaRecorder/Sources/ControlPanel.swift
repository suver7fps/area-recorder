import AppKit

enum AudioMode: Int, CaseIterable {
    case none, mic, system, both

    var title: String {
        switch self {
        case .none: return "Без звука"
        case .mic: return "Микрофон"
        case .system: return "Система"
        case .both: return "Оба"
        }
    }

    var usesMic: Bool { self == .mic || self == .both }
    var usesSystem: Bool { self == .system || self == .both }

    init?(argument: String) {
        switch argument {
        case "none": self = .none
        case "mic": self = .mic
        case "system": self = .system
        case "both": self = .both
        default: return nil
        }
    }
}

final class KeyPanel: NSPanel {
    override var canBecomeKey: Bool { true }
}

/// Small floating panel: sound choice + Record before recording, timer + Stop during it.
final class ControlPanel: NSObject {
    var onRecord: (() -> Void)?
    var onCancel: (() -> Void)?
    var onStop: (() -> Void)?
    var onQuit: (() -> Void)?

    private let panel: KeyPanel
    private let selection: NSRect
    private let screen: NSScreen
    private let segmented: NSSegmentedControl
    private var timeLabel: NSTextField?
    private var timer: Timer?
    private var startDate = Date()

    var selectedMode: AudioMode { AudioMode(rawValue: segmented.selectedSegment) ?? .none }

    init(mode: AudioMode, selection: NSRect, screen: NSScreen) {
        self.selection = selection
        self.screen = screen
        segmented = NSSegmentedControl(labels: AudioMode.allCases.map(\.title),
                                       trackingMode: .selectOne, target: nil, action: nil)
        segmented.selectedSegment = mode.rawValue
        panel = KeyPanel(contentRect: NSRect(x: 0, y: 0, width: 100, height: 40),
                         styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        super.init()
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.level = .screenSaver
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.hidesOnDeactivate = false
        panel.isMovableByWindowBackground = true
        panel.isReleasedWhenClosed = false
        buildConfigureContent()
    }

    // MARK: Content

    private func button(_ title: String, key: String, action: Selector) -> NSButton {
        let b = NSButton(title: title, target: self, action: action)
        b.bezelStyle = .rounded
        b.keyEquivalent = key
        return b
    }

    private func setContent(_ views: [NSView]) {
        let stack = NSStackView(views: views)
        stack.orientation = .horizontal
        stack.spacing = 10
        stack.edgeInsets = NSEdgeInsets(top: 10, left: 14, bottom: 10, right: 14)
        stack.alignment = .centerY

        let effect = NSVisualEffectView()
        effect.material = .hudWindow
        effect.blendingMode = .behindWindow
        effect.state = .active
        effect.wantsLayer = true
        effect.layer?.cornerRadius = 12
        effect.layer?.masksToBounds = true
        effect.appearance = NSAppearance(named: .vibrantDark)
        effect.addSubview(stack)
        stack.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([
            stack.leadingAnchor.constraint(equalTo: effect.leadingAnchor),
            stack.trailingAnchor.constraint(equalTo: effect.trailingAnchor),
            stack.topAnchor.constraint(equalTo: effect.topAnchor),
            stack.bottomAnchor.constraint(equalTo: effect.bottomAnchor),
        ])
        panel.contentView = effect
        let size = stack.fittingSize
        panel.setContentSize(size)
        position(size: size)
    }

    private func buildConfigureContent() {
        let label = NSTextField(labelWithString: "Звук:")
        label.textColor = .secondaryLabelColor
        let record = button("● Запись", key: "\r", action: #selector(recordTapped))
        let cancel = button("Отмена", key: "\u{1b}", action: #selector(cancelTapped))
        let quit = button("Выйти", key: "", action: #selector(quitTapped))
        quit.bezelStyle = .inline
        setContent([label, segmented, record, cancel, quit])
    }

    func switchToRecording() {
        let dot = NSTextField(labelWithString: "●")
        dot.textColor = .systemRed
        dot.font = .systemFont(ofSize: 14)
        let time = NSTextField(labelWithString: "00:00")
        time.font = .monospacedDigitSystemFont(ofSize: 14, weight: .medium)
        time.textColor = .white
        timeLabel = time
        let hint = NSTextField(labelWithString: "⌘⇧6")
        hint.textColor = .secondaryLabelColor
        let stop = button("Стоп", key: "", action: #selector(stopTapped))
        setContent([dot, time, stop, hint])
        startDate = Date()
        timer = Timer.scheduledTimer(withTimeInterval: 0.5, repeats: true) { [weak self] _ in
            guard let self else { return }
            let s = Int(Date().timeIntervalSince(self.startDate))
            self.timeLabel?.stringValue = s >= 3600
                ? String(format: "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60)
                : String(format: "%02d:%02d", s / 60, s % 60)
        }
    }

    /// Below the selection; above it if there is no room; inside it as a last resort.
    private func position(size: NSSize) {
        let vf = screen.visibleFrame
        var x = selection.midX - size.width / 2
        x = min(max(x, vf.minX + 8), vf.maxX - size.width - 8)
        var y = selection.minY - size.height - 14
        if y < vf.minY + 8 {
            y = selection.maxY + 14
            if y + size.height > vf.maxY - 8 { y = selection.minY + 14 }
        }
        panel.setFrameOrigin(NSPoint(x: x, y: y))
    }

    func show() {
        panel.makeKeyAndOrderFront(nil)
    }

    func close() {
        timer?.invalidate()
        timer = nil
        panel.orderOut(nil)
    }

    @objc private func recordTapped() { onRecord?() }
    @objc private func cancelTapped() { onCancel?() }
    @objc private func stopTapped() { onStop?() }
    @objc private func quitTapped() { onQuit?() }
}
