import SwiftUI
import AppKit

/// AppKit windows for settings, logs, and restoring the main window from a URL or incoming call.
/// SwiftUI `Window` scenes need Ventura, so on the macOS 12 baseline these are plain AppKit windows
/// hosting SwiftUI content. One instance per kind; re-opening brings the existing window forward.
@MainActor
final class AuxiliaryWindows {
    private var settings: NSWindow?
    private var logs: NSWindow?
    private var reopenedMain: NSWindow?
    private var closeObservers: [ObjectIdentifier: NSObjectProtocol] = [:]

    func showSettings(state: AppState) {
        if let settings {
            settings.makeKeyAndOrderFront(nil)
            return
        }
        let window = makeWindow(
            title: "Settings",
            contentSize: NSSize(width: 980, height: 680),
            minSize: NSSize(width: 860, height: 600),
            resizable: true,
            autosaveName: "CallspireSettings"
        ) {
            SettingsView()
                .environmentObject(state)
                .unifiedWindowChrome(lightsCenter: MacTheme.sidebarLightsCenter)
        } onClose: { [weak self] in
            self?.settings = nil
        }
        settings = window
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
    }

    func showLogs(state: AppState) {
        if let logs {
            logs.makeKeyAndOrderFront(nil)
            return
        }
        let window = makeWindow(
            title: "Logs",
            contentSize: NSSize(width: 860, height: 520),
            minSize: NSSize(width: 640, height: 400),
            resizable: true,
            autosaveName: "CallspireLogs"
        ) {
            LogView()
                .environmentObject(state)
                .unifiedWindowChrome(lightsCenter: MacTheme.singlePanelLightsCenter)
        } onClose: { [weak self] in
            self?.logs = nil
        }
        logs = window
        window.makeKeyAndOrderFront(nil)
    }

    func showMain(state: AppState) {
        NSApp.activate(ignoringOtherApps: true)
        if let main = state.mainWindow, main.contentView != nil {
            if main.isMiniaturized { main.deminiaturize(nil) }
            main.makeKeyAndOrderFront(nil)
            return
        }
        let window = makeWindow(
            title: "Callspire",
            contentSize: NSSize(width: 1120, height: 720),
            minSize: NSSize(width: 900, height: 600),
            resizable: true,
            autosaveName: "CallspireMain"
        ) {
            MainView()
                .environmentObject(state)
                .unifiedWindowChrome(lightsCenter: MacTheme.mainLightsCenter)
        } onClose: { [weak self] in
            self?.reopenedMain = nil
        }
        reopenedMain = window
        state.attachMainWindow(window)
        window.makeKeyAndOrderFront(nil)
    }

    private func makeWindow<Content: View>(
        title: String,
        contentSize: NSSize,
        minSize: NSSize?,
        resizable: Bool,
        autosaveName: String?,
        @ViewBuilder content: () -> Content,
        onClose: @escaping @MainActor () -> Void
    ) -> NSWindow {
        var style: NSWindow.StyleMask = [.titled, .closable, .miniaturizable, .fullSizeContentView]
        if resizable { style.insert(.resizable) }
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: contentSize), styleMask: style, backing: .buffered, defer: false)
        window.title = title
        window.isReleasedWhenClosed = false
        if let minSize { window.contentMinSize = minSize }
        let root = content()
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        let hosting = NSHostingView(rootView: root)
        hosting.frame = NSRect(origin: .zero, size: contentSize)
        hosting.autoresizingMask = [.width, .height]
        window.contentView = hosting
        CallspireWindowConfigurator.apply(to: window)
        window.center()
        if let autosaveName {
            // Restores the last frame when one was saved; otherwise the centred frame stays.
            _ = window.setFrameUsingName(autosaveName)
            _ = window.setFrameAutosaveName(autosaveName)
        }
        let token = NotificationCenter.default.addObserver(forName: NSWindow.willCloseNotification, object: window, queue: .main) { [weak self, weak window] _ in
            Task { @MainActor in
                guard let self, let window else { return }
                if let token = self.closeObservers.removeValue(forKey: ObjectIdentifier(window)) {
                    NotificationCenter.default.removeObserver(token)
                }
                // Drop the SwiftUI tree so `onDisappear` / `task` cancellation run like a closed scene.
                window.contentView = nil
                onClose()
            }
        }
        closeObservers[ObjectIdentifier(window)] = token
        return window
    }
}
