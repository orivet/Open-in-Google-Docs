import SwiftUI

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private var window: NSWindow?
    private var panel: NSPanel?
    private var model: MainModel?
    private var closing: Task<Void, Never>?

    func applicationWillFinishLaunching(_ notification: Notification) {
        Font.registerInter()
        NSApp.appearance = NSAppearance(named: .darkAqua)
        NSApp.mainMenu = menu()
        UploadQueue.shared.onChange = { [weak self] in self?.showUploads() }
    }

    /// Double-clicked files only bring up the small panel. The window opens when the app itself is started.
    func applicationDidFinishLaunching(_ notification: Notification) {
        let normal = notification.userInfo?[NSApplication.launchIsDefaultUserInfoKey] as? Bool ?? true
        if normal, UploadQueue.shared.isEmpty { showWindow() }
    }

    func application(_ application: NSApplication, open files: [URL]) { UploadQueue.shared.add(files.filter(\.isFileURL)) }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows: Bool) -> Bool {
        showWindow()
        return false
    }

    func applicationDidBecomeActive(_ notification: Notification) { model?.reload() }

    // MARK: Window

    private func showWindow() {
        if window == nil {
            let view: NSView, size: CGSize
            if Installer.isInstalled {
                let model = MainModel()
                self.model = model
                model.checkForUpdates(quiet: true)
                (view, size) = (host(MainView(model: model)), MainView.size)
            } else {
                (view, size) = (host(InstallView()), InstallView.size)
            }
            let window = NSWindow(contentRect: .zero, styleMask: [.titled, .closable, .miniaturizable, .fullSizeContentView], backing: .buffered, defer: false)
            window.title = App.name
            window.titleVisibility = .hidden
            window.titlebarAppearsTransparent = true
            window.titlebarSeparatorStyle = .none
            window.toolbar = NSToolbar() // a taller title bar, with its buttons in line with the app name
            window.toolbarStyle = .unified
            window.backgroundColor = NSColor(Color.background)
            window.isMovableByWindowBackground = true
            window.isReleasedWhenClosed = false
            window.contentView = view
            window.setFrame(NSRect(origin: .zero, size: size), display: false)
            window.delegate = self
            window.center()
            self.window = window
        }
        NSApp.setActivationPolicy(.regular)
        window?.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    /// The window has a fixed size, so its content doesn't get to add the height of the title bar.
    private func host(_ view: some View) -> NSView {
        let host = NSHostingView(rootView: view)
        host.sizingOptions = []
        return host
    }

    func windowWillClose(_ notification: Notification) {
        window = nil
        model = nil
        NSApp.setActivationPolicy(.accessory)
        quitIfIdle()
    }

    // MARK: Uploads

    private func showUploads() {
        closing?.cancel()
        let queue = UploadQueue.shared
        if queue.isEmpty {
            model?.reload()
            // "Done" stays for a moment; a dismissed list of failures goes at once.
            let delay: UInt64 = queue.started > 0 && !dismissed ? 1_600_000_000 : 0
            closing = Task {
                try? await Task.sleep(nanoseconds: delay)
                guard !Task.isCancelled else { return }
                panel?.close()
                panel = nil
                quitIfIdle()
            }
            if delay == 0 { return }
        }
        dismissed = !queue.failures.isEmpty && queue.current == nil
        if panel == nil {
            let panel = NSPanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
            panel.level = .floating
            panel.isOpaque = false
            panel.backgroundColor = .clear
            panel.hasShadow = true
            panel.hidesOnDeactivate = false
            panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
            panel.isReleasedWhenClosed = false
            panel.contentView = NSHostingView(rootView: UploadView(queue: queue))
            self.panel = panel
        }
        // The new content is laid out on the next turn of the run loop.
        DispatchQueue.main.async { [weak self] in self?.placePanel() }
    }

    private var dismissed = false

    private func placePanel() {
        guard let panel, let size = panel.contentView?.fittingSize, let area = NSScreen.main?.visibleFrame else { return }
        panel.setFrame(NSRect(x: area.maxX - size.width - 16, y: area.maxY - size.height - 16, width: size.width, height: size.height), display: true)
        panel.orderFrontRegardless()
        panel.invalidateShadow()
    }

    private func quitIfIdle() {
        if window == nil, UploadQueue.shared.isEmpty { NSApp.terminate(nil) }
    }

    // MARK: Menu

    private func menu() -> NSMenu {
        func item(_ title: String, _ action: Selector?, _ key: String = "", target: AnyObject? = nil) -> NSMenuItem {
            let item = NSMenuItem(title: title, action: action, keyEquivalent: key)
            item.target = target
            return item
        }
        func submenu(_ title: String, _ items: [NSMenuItem]) -> NSMenuItem {
            let menu = NSMenu(title: title), holder = NSMenuItem()
            items.forEach(menu.addItem)
            holder.submenu = menu
            return holder
        }
        let bar = NSMenu()
        bar.addItem(submenu(App.name, [
            item("About \(App.name)", #selector(NSApplication.orderFrontStandardAboutPanel(_:))),
            item("Check for Updates…", #selector(checkForUpdates), target: self),
            .separator(),
            item("Hide \(App.name)", #selector(NSApplication.hide(_:)), "h"),
            item("Quit \(App.name)", #selector(NSApplication.terminate(_:)), "q")
        ]))
        bar.addItem(submenu("File", [
            item("Choose Files…", #selector(chooseFiles), "o", target: self),
            item("Close Window", #selector(NSWindow.performClose(_:)), "w")
        ]))
        bar.addItem(submenu("Window", [item("Minimize", #selector(NSWindow.performMiniaturize(_:)), "m")]))
        return bar
    }

    @objc private func checkForUpdates() { model?.checkForUpdates(quiet: false) }
    @objc private func chooseFiles() { model?.chooseFiles() }
}

let delegate = MainActor.assumeIsolated { AppDelegate() }
NSApplication.shared.delegate = delegate
NSApplication.shared.run()
