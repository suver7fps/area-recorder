import AppKit

// MARK: - Selection overlay (one dimmed window per screen)

final class OverlayWindow: NSWindow {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
}

final class SelectionView: NSView {
    var onSelect: ((NSRect) -> Void)?
    var onCancel: (() -> Void)?
    private var start: NSPoint?
    private var current: NSPoint?

    override var acceptsFirstResponder: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func resetCursorRects() { addCursorRect(bounds, cursor: .crosshair) }

    private var selection: NSRect? {
        guard let s = start, let c = current else { return nil }
        return NSRect(x: min(s.x, c.x), y: min(s.y, c.y),
                      width: abs(s.x - c.x), height: abs(s.y - c.y)).intersection(bounds)
    }

    private func clamp(_ p: NSPoint) -> NSPoint {
        NSPoint(x: min(max(p.x, bounds.minX), bounds.maxX), y: min(max(p.y, bounds.minY), bounds.maxY))
    }

    override func draw(_ dirtyRect: NSRect) {
        NSColor.black.withAlphaComponent(0.35).setFill()
        bounds.fill()
        guard let sel = selection, sel.width > 0, sel.height > 0 else {
            drawHint()
            return
        }
        NSColor.clear.setFill()
        sel.fill(using: .copy)
        NSColor.white.setStroke()
        let border = NSBezierPath(rect: sel.insetBy(dx: -0.5, dy: -0.5))
        border.lineWidth = 1
        border.stroke()

        let scale = window?.backingScaleFactor ?? 2
        let text = "\(Int(sel.width * scale)) × \(Int(sel.height * scale))" as NSString
        let attrs: [NSAttributedString.Key: Any] = [
            .font: NSFont.monospacedDigitSystemFont(ofSize: 12, weight: .medium),
            .foregroundColor: NSColor.white,
        ]
        let size = text.size(withAttributes: attrs)
        var origin = NSPoint(x: sel.minX, y: sel.minY - size.height - 8)
        if origin.y < bounds.minY + 2 { origin.y = sel.minY + 6 }
        let bg = NSRect(x: origin.x, y: origin.y, width: size.width + 10, height: size.height + 4)
        NSColor.black.withAlphaComponent(0.7).setFill()
        NSBezierPath(roundedRect: bg, xRadius: 4, yRadius: 4).fill()
        text.draw(at: NSPoint(x: origin.x + 5, y: origin.y + 2), withAttributes: attrs)
    }

    private func drawHint() {
        let text = "Выделите область мышкой  ·  Esc — отмена" as NSString
        let attrs: [NSAttributedString.Key: Any] = [
            .font: NSFont.systemFont(ofSize: 15, weight: .medium),
            .foregroundColor: NSColor.white,
        ]
        let size = text.size(withAttributes: attrs)
        let bg = NSRect(x: bounds.midX - size.width / 2 - 14, y: bounds.midY - size.height / 2 - 8,
                        width: size.width + 28, height: size.height + 16)
        NSColor.black.withAlphaComponent(0.6).setFill()
        NSBezierPath(roundedRect: bg, xRadius: 8, yRadius: 8).fill()
        text.draw(at: NSPoint(x: bg.minX + 14, y: bg.minY + 8), withAttributes: attrs)
    }

    override func mouseDown(with event: NSEvent) {
        start = clamp(convert(event.locationInWindow, from: nil))
        current = start
        needsDisplay = true
    }

    override func mouseDragged(with event: NSEvent) {
        current = clamp(convert(event.locationInWindow, from: nil))
        needsDisplay = true
    }

    override func mouseUp(with event: NSEvent) {
        current = clamp(convert(event.locationInWindow, from: nil))
        if let sel = selection, sel.width >= 8, sel.height >= 8 {
            onSelect?(sel)
        } else {
            start = nil
            current = nil
            needsDisplay = true
        }
    }

    override func keyDown(with event: NSEvent) {
        if event.keyCode == 53 { onCancel?() } else { super.keyDown(with: event) }
    }

    override func rightMouseDown(with event: NSEvent) { onCancel?() }
}

final class SelectionOverlay {
    private var windows: [OverlayWindow] = []

    init(onSelect: @escaping (NSRect, NSScreen) -> Void, onCancel: @escaping () -> Void) {
        for screen in NSScreen.screens {
            let w = OverlayWindow(contentRect: screen.frame, styleMask: .borderless,
                                  backing: .buffered, defer: false)
            w.setFrame(screen.frame, display: false)
            w.isOpaque = false
            w.backgroundColor = .clear
            w.hasShadow = false
            w.level = .screenSaver
            w.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
            w.isReleasedWhenClosed = false
            let view = SelectionView(frame: NSRect(origin: .zero, size: screen.frame.size))
            view.onSelect = { local in
                let global = NSRect(x: screen.frame.minX + local.minX, y: screen.frame.minY + local.minY,
                                    width: local.width, height: local.height)
                onSelect(global, screen)
            }
            view.onCancel = onCancel
            w.contentView = view
            windows.append(w)
        }
    }

    func show() {
        let mouse = NSEvent.mouseLocation
        for w in windows {
            w.orderFrontRegardless()
            if w.frame.contains(mouse) {
                w.makeKeyAndOrderFront(nil)
                w.makeFirstResponder(w.contentView)
            }
        }
        if !windows.contains(where: { $0.isKeyWindow }), let first = windows.first {
            first.makeKeyAndOrderFront(nil)
            first.makeFirstResponder(first.contentView)
        }
    }

    func close() {
        windows.forEach { $0.orderOut(nil) }
        windows.removeAll()
    }
}

// MARK: - Frame drawn just outside the selected area

final class FrameView: NSView {
    var recording = false { didSet { needsDisplay = true } }

    override func draw(_ dirtyRect: NSRect) {
        let path = NSBezierPath(rect: bounds.insetBy(dx: 1.5, dy: 1.5))
        path.lineWidth = 3
        if recording {
            NSColor.systemRed.setStroke()
        } else {
            NSColor.white.setStroke()
            path.setLineDash([8, 5], count: 2, phase: 0)
        }
        path.stroke()
    }
}

final class FrameWindow {
    private let window: NSWindow
    private let view: FrameView

    init(rect: NSRect) {
        let frame = rect.insetBy(dx: -3, dy: -3)
        window = NSWindow(contentRect: frame, styleMask: .borderless, backing: .buffered, defer: false)
        window.setFrame(frame, display: false)
        window.isOpaque = false
        window.backgroundColor = .clear
        window.hasShadow = false
        window.ignoresMouseEvents = true
        window.level = .screenSaver
        window.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        window.isReleasedWhenClosed = false
        view = FrameView(frame: NSRect(origin: .zero, size: frame.size))
        window.contentView = view
    }

    func show() { window.orderFrontRegardless() }
    func setRecording(_ on: Bool) { view.recording = on }
    func close() { window.orderOut(nil) }
}
