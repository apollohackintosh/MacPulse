// MacPulse – a live system dashboard that sits on the desktop like a widget.
// © 2026 AI Minds Lab

import AppKit
import Combine
import ServiceManagement
import SwiftUI

/// Borderless panel that the user can drag anywhere on the desktop.
final class PulsePanel: NSPanel {
    private var dragStart: NSPoint?
    private var originAtDragStart = NSPoint.zero

    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }

    override func sendEvent(_ event: NSEvent) {
        switch event.type {
        case .leftMouseDown:
            dragStart = NSEvent.mouseLocation
            originAtDragStart = frame.origin
        case .leftMouseDragged:
            if let start = dragStart {
                let now = NSEvent.mouseLocation
                setFrameOrigin(NSPoint(x: originAtDragStart.x + now.x - start.x,
                                       y: originAtDragStart.y + now.y - start.y))
            }
        case .leftMouseUp:
            dragStart = nil
            saveFrame(usingName: AppDelegate.frameName)
        default:
            break
        }
        super.sendEvent(event)
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    static let frameName = "MacPulseDashboard"
    private let floatKey = "floatAboveWindows"
    private let hiddenKey = "dashboardHidden"

    private let monitor = Monitor()
    private var panel: PulsePanel!
    private var hosting: NSHostingView<DashboardView>!
    private var statusItem: NSStatusItem!
    private var cancellables = Set<AnyCancellable>()

    private var showItem: NSMenuItem!
    private var floatItem: NSMenuItem!
    private var blendItem: NSMenuItem!
    private var loginItem: NSMenuItem!
    private let loginConfiguredKey = "loginItemConfigured"

    func applicationDidFinishLaunching(_ notification: Notification) {
        // One copy at a time (e.g. opened from Applications while the login item already started it).
        let bundleID = Bundle.main.bundleIdentifier ?? "com.aimindslab.macpulse"
        if NSRunningApplication.runningApplications(withBundleIdentifier: bundleID)
            .contains(where: { $0.processIdentifier != ProcessInfo.processInfo.processIdentifier }) {
            NSApp.terminate(nil)
            return
        }
        registerLoginItemOnFirstRun()
        buildPanel()
        buildStatusItem()

        monitor.$snapshot
            .receive(on: RunLoop.main)
            .sink { [weak self] snapshot in
                MainActor.assumeIsolated { self?.update(with: snapshot) }
            }
            .store(in: &cancellables)

        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification,
                                               object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.keepOnScreen() }
        }
    }

    // MARK: Dashboard window

    private func buildPanel() {
        hosting = NSHostingView(rootView: DashboardView(monitor: monitor))
        let size = hosting.fittingSize

        panel = PulsePanel(contentRect: NSRect(origin: .zero, size: size),
                           styleMask: [.borderless, .nonactivatingPanel],
                           backing: .buffered, defer: false)
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = !UserDefaults.standard.bool(forKey: blendKey)
        panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false
        panel.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle, .fullScreenNone]
        panel.contentView = hosting
        applyLevel()

        if !panel.setFrameUsingName(Self.frameName) {
            placeTopRight()
        }
        panel.setFrameAutosaveName(Self.frameName)
        keepOnScreen()

        if !UserDefaults.standard.bool(forKey: hiddenKey) {
            panel.orderFrontRegardless()
        }
    }

    private func applyLevel() {
        if UserDefaults.standard.bool(forKey: floatKey) {
            panel.level = .floating
        } else {
            // Sit on the desktop, just above the icons, below normal windows.
            panel.level = NSWindow.Level(rawValue: Int(CGWindowLevelForKey(.desktopIconWindow)) + 1)
        }
    }

    private func placeTopRight() {
        guard let screen = NSScreen.main ?? NSScreen.screens.first else { return }
        let visible = screen.visibleFrame
        let size = panel.frame.size
        panel.setFrameOrigin(NSPoint(x: visible.maxX - size.width - 20, y: visible.maxY - size.height - 20))
    }

    private func keepOnScreen() {
        let frame = panel.frame
        let onScreen = NSScreen.screens.contains { $0.visibleFrame.intersects(frame.insetBy(dx: 40, dy: 40)) }
        if !onScreen { placeTopRight() }
    }

    /// Grow or shrink the panel to fit the dashboard, keeping its top edge in place.
    private func resizeToFit() {
        let size = hosting.fittingSize
        var frame = panel.frame
        guard abs(size.height - frame.height) > 0.5 || abs(size.width - frame.width) > 0.5 else { return }
        frame.origin.y += frame.height - size.height
        frame.size = size
        panel.setFrame(frame, display: true)
    }

    // MARK: Menu bar

    private func buildStatusItem() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        if let button = statusItem.button {
            button.image = NSImage(systemSymbolName: "gauge.with.dots.needle.33percent",
                                   accessibilityDescription: "MacPulse")
            button.imagePosition = .imageLeading
            button.font = NSFont.monospacedDigitSystemFont(ofSize: 11, weight: .medium)
        }

        let menu = NSMenu()
        showItem = NSMenuItem(title: "Show Dashboard", action: #selector(toggleDashboard), keyEquivalent: "")
        showItem.target = self
        menu.addItem(showItem)

        floatItem = NSMenuItem(title: "Keep Above Other Windows", action: #selector(toggleFloat), keyEquivalent: "")
        floatItem.target = self
        menu.addItem(floatItem)

        blendItem = NSMenuItem(title: "Blend with Desktop", action: #selector(toggleBlend), keyEquivalent: "")
        blendItem.target = self
        menu.addItem(blendItem)

        let reset = NSMenuItem(title: "Move to Top Right", action: #selector(resetPosition), keyEquivalent: "")
        reset.target = self
        menu.addItem(reset)

        menu.addItem(.separator())
        let activity = NSMenuItem(title: "Open Activity Monitor", action: #selector(openActivityMonitor), keyEquivalent: "")
        activity.target = self
        menu.addItem(activity)

        loginItem = NSMenuItem(title: "Open at Login", action: #selector(toggleLoginItem), keyEquivalent: "")
        loginItem.target = self
        menu.addItem(loginItem)

        menu.addItem(.separator())
        let quit = NSMenuItem(title: "Quit MacPulse", action: #selector(quit), keyEquivalent: "q")
        quit.target = self
        menu.addItem(quit)

        statusItem.menu = menu
        refreshMenuState()
    }

    private func refreshMenuState() {
        showItem.state = panel.isVisible ? .on : .off
        floatItem.state = UserDefaults.standard.bool(forKey: floatKey) ? .on : .off
        blendItem.state = UserDefaults.standard.bool(forKey: blendKey) ? .on : .off
        loginItem.state = SMAppService.mainApp.status == .enabled ? .on : .off
    }

    // MARK: Open at login

    /// The first time the app runs from an Applications folder it adds itself as a login item,
    /// so a drag-and-drop install needs no further steps. After that the menu item is the user's choice.
    private func registerLoginItemOnFirstRun() {
        guard !UserDefaults.standard.bool(forKey: loginConfiguredKey) else { return }
        let path = Bundle.main.bundlePath
        let inApplications = path.hasPrefix("/Applications/")
            || path.hasPrefix(NSHomeDirectory() + "/Applications/")
        guard inApplications else { return }   // not from the DMG or a download folder
        do {
            try SMAppService.mainApp.register()
            UserDefaults.standard.set(true, forKey: loginConfiguredKey)
        } catch {
            NSLog("MacPulse: couldn't add login item: \(error.localizedDescription)")
        }
    }

    @objc private func toggleLoginItem() {
        let service = SMAppService.mainApp
        do {
            if service.status == .enabled {
                try service.unregister()
            } else {
                try service.register()
            }
            UserDefaults.standard.set(true, forKey: loginConfiguredKey)
        } catch {
            NSLog("MacPulse: login item change failed: \(error.localizedDescription)")
        }
        refreshMenuState()
    }

    private func update(with s: Snapshot) {
        resizeToFit()
        let temp = s.cpuTemp.map { " \(Int($0.rounded()))°" } ?? ""
        statusItem.button?.title = " \(Int(s.cpuTotal.rounded()))%" + temp
    }

    @objc private func toggleDashboard() {
        if panel.isVisible {
            panel.orderOut(nil)
            UserDefaults.standard.set(true, forKey: hiddenKey)
        } else {
            panel.orderFrontRegardless()
            UserDefaults.standard.set(false, forKey: hiddenKey)
        }
        refreshMenuState()
    }

    @objc private func toggleFloat() {
        let value = !UserDefaults.standard.bool(forKey: floatKey)
        UserDefaults.standard.set(value, forKey: floatKey)
        applyLevel()
        panel.orderFrontRegardless()
        refreshMenuState()
    }

    /// Switch between the frosted panel and a see-through look that blends into the wallpaper.
    @objc private func toggleBlend() {
        let value = !UserDefaults.standard.bool(forKey: blendKey)
        UserDefaults.standard.set(value, forKey: blendKey)
        panel.hasShadow = !value
        panel.invalidateShadow()
        refreshMenuState()
    }

    @objc private func resetPosition() {
        placeTopRight()
        panel.saveFrame(usingName: Self.frameName)
        panel.orderFrontRegardless()
        UserDefaults.standard.set(false, forKey: hiddenKey)
        refreshMenuState()
    }

    @objc private func openActivityMonitor() {
        let url = URL(fileURLWithPath: "/System/Applications/Utilities/Activity Monitor.app")
        NSWorkspace.shared.openApplication(at: url, configuration: NSWorkspace.OpenConfiguration(), completionHandler: nil)
    }

    @objc private func quit() {
        NSApp.terminate(nil)
    }
}

@main
enum MacPulseMain {
    @MainActor
    static func main() {
        let app = NSApplication.shared
        let delegate = AppDelegate()
        app.delegate = delegate
        app.setActivationPolicy(.accessory)
        withExtendedLifetime(delegate) {
            app.run()
        }
    }
}
