import SwiftUI

/// The app window: account, Drive folder, default apps, recent uploads.
@MainActor
final class MainModel: ObservableObject {
    enum Busy { case no, signIn, openFolder, chooseFolder, defaults, update }
    struct Note: Equatable { let text: String; let bad: Bool; let id = UUID() }

    @Published private(set) var state = Saved.load()
    @Published private(set) var signedIn = Google.signedIn
    @Published private(set) var hasKey = OAuthClient.exists
    @Published private(set) var defaults = DefaultApps.count
    @Published private(set) var busy = Busy.no
    @Published private(set) var note: Note? // about the account or folder
    @Published private(set) var updateNote: Note? // takes the place of "Check for updates"
    @Published private(set) var update: Release?
    @Published private(set) var checking = false
    @Published private(set) var downloaded = 0.0

    private var work: Task<Void, Never>?

    func reload() {
        state = Saved.load()
        signedIn = Google.signedIn
        hasKey = OAuthClient.exists
        defaults = DefaultApps.count
    }

    /// Starting one of these replaces the other.
    private func start(_ what: Busy, _ action: @escaping () async throws -> String?) {
        work?.cancel()
        busy = what
        note = nil
        work = Task {
            var note: Note?
            do { note = try await action().map { Note(text: $0, bad: false) } } catch { note = explain(error).map { Note(text: $0, bad: true) } }
            guard !Task.isCancelled else { return }
            busy = .no
            reload()
            say(note, in: \.note)
            if what == .signIn || what == .chooseFolder { NSApp.activate(ignoringOtherApps: true) } // back from the browser
        }
    }

    func cancel() {
        work?.cancel()
        busy = .no
    }

    /// Shows a message for a few seconds.
    private func say(_ note: Note?, in place: ReferenceWritableKeyPath<MainModel, Note?>) {
        self[keyPath: place] = note
        guard let note else { return }
        Task {
            try? await Task.sleep(nanoseconds: 6_000_000_000)
            if self[keyPath: place] == note { self[keyPath: place] = nil }
        }
    }

    func signIn() { start(.signIn) { try await Google().signIn(); return "Files now go to the Drive of \(Saved.load().email ?? "this account")" } }
    func signOut() { start(.no) { try await Google.signOut(); return nil } }
    func openFolder() { start(.openFolder) { App.open(try await Google().folderLink()); return nil } }
    func chooseFolder() { start(.chooseFolder) { try await Google().chooseFolder(); return "Files now go to \(Saved.load().folderName ?? "the folder")" } }
    func turnOn() { start(.defaults) { try await DefaultApps.turnOn(); return nil } }
    func turnOff() { start(.defaults) { try await DefaultApps.turnOff(); return nil } }

    func addKey() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.json]
        guard panel.runModal() == .OK, let file = panel.url else { return }
        do { try OAuthClient.add(file) } catch { say(explain(error).map { Note(text: $0, bad: true) }, in: \.note) }
        reload()
    }

    func chooseFiles() {
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = true
        panel.allowedContentTypes = FileKind.contentTypes
        if panel.runModal() == .OK { UploadQueue.shared.add(panel.urls) }
    }

    func checkForUpdates(quiet: Bool) {
        guard !checking else { return }
        checking = !quiet
        Task {
            do {
                update = try await Release.find() ?? update
                if !quiet, update == nil { say(Note(text: "You have the latest version", bad: false), in: \.updateNote) }
            } catch {
                if !quiet { say(explain(error).map { Note(text: $0, bad: true) }, in: \.updateNote) }
            }
            checking = false
        }
    }

    func installUpdate() {
        guard let update else { return }
        work?.cancel()
        busy = .update
        downloaded = 0
        work = Task {
            do {
                try await update.install { part in Task { @MainActor in self.downloaded = part } }
                Installer.relaunch(Bundle.main.bundleURL)
            } catch {
                guard !Task.isCancelled else { return }
                busy = .no
                say(explain(error).map { Note(text: $0, bad: true) }, in: \.updateNote)
            }
        }
    }
}

struct MainView: View {
    static let size = CGSize(width: 480, height: 628)
    @ObservedObject var model: MainModel
    @State private var dropping = false

    var body: some View {
        ZStack {
            Color.background
            if model.busy == .update, let update = model.update { updating(update) } else if dropping { drop } else { content }
        }
        .frame(width: Self.size.width, height: Self.size.height)
        .ignoresSafeArea()
        .onDrop(of: [.fileURL], isTargeted: $dropping) { items in
            for item in items {
                _ = item.loadObject(ofClass: URL.self) { file, _ in
                    if let file { Task { @MainActor in UploadQueue.shared.add([file]) } }
                }
            }
            return true
        }
    }

    private var content: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                Icon(name: "mark", size: 22)
                Text(App.name).style(14, .semibold, .bright)
                Text(App.version).style(13, .medium, .faint)
            }
            .frame(maxWidth: .infinity)
            .frame(height: 52)

            account
            folder
            doubleClick
            Text("Recent uploads").style(13, .semibold, .subtle).padding(.top, 14)
            recent.frame(height: 176, alignment: .top)

            ZStack { if let note = model.note { Text(note.text).style(13, .medium, note.bad ? .bad : .good).lineLimit(1) } }
                .frame(maxWidth: .infinity)
                .frame(height: 20)
            MainButton(title: "Choose files") { model.chooseFiles() }
            footer.frame(height: 32)
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 24)
    }

    @ViewBuilder private var account: some View {
        if model.busy == .signIn {
            Row("Waiting for your browser", "Pick an account and allow access") { button("Cancel") { model.cancel() } }
        } else if !model.hasKey {
            Row("No Google key", "Add client_secret….json from Google Cloud") { button("Add", .primary) { model.addKey() } }
        } else if !model.signedIn {
            Row("Not signed in", "Sign in to upload files") { button("Sign in", .primary) { model.signIn() } }
        } else {
            Row(model.state.userName ?? "Google", model.state.email ?? "") {
                button("Switch") { model.signIn() }
                button("Sign out") { model.signOut() }
            }
        }
    }

    @ViewBuilder private var folder: some View {
        if model.busy == .chooseFolder {
            Row("Waiting for your browser", "Pick a folder on your Drive") { button("Cancel") { model.cancel() } }
        } else {
            Row("Drive folder", model.state.folderName ?? App.name) {
                if model.signedIn {
                    button(model.busy == .openFolder ? "Opening…" : "Open") { model.openFolder() }
                    button("Change") { model.chooseFolder() }
                }
            }
        }
    }

    @ViewBuilder private var doubleClick: some View {
        let on = model.defaults == FileKind.main.count
        if model.busy == .defaults {
            Row("Double-click", "macOS asks about each file type") { button("Cancel") { model.cancel() } }
        } else {
            Row("Double-click", on ? "On for Word, Excel and PowerPoint" : model.defaults == 0 ? "Files open in another app" : "On for \(model.defaults) of \(FileKind.main.count) file types") {
                if on { button("Turn off") { model.turnOff() } } else { button("Turn on", model.signedIn ? .primary : .secondary) { model.turnOn() } }
            }
        }
    }

    private func button(_ title: String, _ look: LookStyle.Look = .secondary, action: @escaping () -> Void) -> some View {
        TextButton(title, look, action: action).frame(width: 84, height: 36)
    }

    @ViewBuilder private var recent: some View {
        if model.state.uploads.isEmpty {
            VStack(spacing: 4) {
                Text("Nothing here yet").style(14, .semibold, .soft)
                Text("Drop a file here or double-click it in Finder").style(13, .medium, .faint)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(RoundedRectangle(cornerRadius: 14, style: .continuous).fill(Color.card))
        } else {
            VStack(spacing: 2) {
                ForEach(model.state.uploads.prefix(4)) { upload in RecentRow(upload: upload) { App.open(Google.withAccount(upload.link, model.state)) } }
            }
            .padding(.horizontal, -8)
        }
    }

    private var footer: some View {
        HStack {
            TextButton("GitHub", .link) { App.open(App.page) }
            Spacer()
            if let note = model.updateNote {
                Text(note.text).style(13, .medium, note.bad ? .bad : .good).lineLimit(1)
            } else if model.checking {
                Text("Checking…").style(13, .semibold, .faint)
            } else if let update = model.update {
                TextButton("Update to \(update.version)", .secondary) { model.installUpdate() }.frame(width: 130)
            } else {
                TextButton("Check for updates", .link) { model.checkForUpdates(quiet: false) }
            }
        }
    }

    private func updating(_ update: Release) -> some View {
        VStack(spacing: 24) {
            Icon(name: "mark", size: 72)
            Text("Downloading \(update.version)").style(20, .bold, .bright)
            Bar(value: model.downloaded).frame(width: 336)
            TextButton("Cancel", .link) { model.cancel() }.frame(height: 32)
        }
    }

    private var drop: some View {
        VStack(spacing: 24) {
            Icon(name: "mark", size: 72)
            Text("Drop to upload").style(20, .bold, .bright)
        }
    }
}

/// A card with a title, a line of text and buttons on the right.
struct Row<Buttons: View>: View {
    let title: String, text: String
    let buttons: Buttons

    init(_ title: String, _ text: String, @ViewBuilder buttons: () -> Buttons) {
        self.title = title
        self.text = text
        self.buttons = buttons()
    }

    var body: some View {
        HStack(spacing: 8) {
            VStack(alignment: .leading, spacing: 3) {
                Text(title).style(14, .semibold, .bright)
                Text(text).style(13, .medium, .subtle)
            }
            .lineLimit(1)
            Spacer(minLength: 4)
            buttons
        }
        .padding(.leading, 16)
        .padding(.trailing, 12)
        .frame(height: 60)
        .background(RoundedRectangle(cornerRadius: 14, style: .continuous).fill(Color.card))
    }
}

private struct RecentRow: View {
    let upload: Upload
    let open: () -> Void
    @State private var hover = false

    var body: some View {
        Button(action: open) {
            HStack(spacing: 12) {
                Icon(name: FileKind.of(upload.name)?.icon ?? "doc", size: 24)
                Text(upload.name).style(14, .medium, .bright).lineLimit(1)
                Spacer()
                TimelineView(.periodic(from: .now, by: 30)) { _ in Text(ago(upload.time)).style(13, .medium, .faint) }
            }
            .padding(.horizontal, 8)
            .frame(height: 42)
            .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Color.white.opacity(hover ? 0.06 : 0)))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hover = $0 }
    }

    private func ago(_ time: Date) -> String {
        let minutes = Int(Date().timeIntervalSince(time) / 60)
        if minutes < 1 { return "just now" }
        if minutes < 60 { return "\(minutes) min ago" }
        if Calendar.current.isDateInYesterday(time) { return "yesterday" }
        let format = DateFormatter()
        format.locale = Locale(identifier: "en_US")
        format.dateFormat = Calendar.current.isDateInToday(time) ? "HH:mm" : "MMM d, yyyy"
        return format.string(from: time)
    }
}
