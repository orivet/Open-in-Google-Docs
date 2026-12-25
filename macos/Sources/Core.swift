import AppKit
import UniformTypeIdentifiers

enum App {
    static let name = "Open in Google Docs"
    static let id = "OpenInGoogleDocs"
    static let page = "https://github.com/orivet/Open-in-Google-Docs"
    static let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.0.0"

    /// Account, history, token and error log.
    static let folder: URL = {
        if let test = hook("OGD_HOME") { return URL(fileURLWithPath: test) }
        return FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent(id)
    }()

    /// Overrides for the tests. Release builds ignore them.
    static func hook(_ name: String) -> String? {
        #if TEST
        return ProcessInfo.processInfo.environment[name]
        #else
        return nil
        #endif
    }

    static func open(_ link: String) {
        if let log = hook("OGD_OPENLOG") {
            let old = (try? String(contentsOfFile: log, encoding: .utf8)) ?? ""
            try? (old + link + "\n").write(toFile: log, atomically: true, encoding: .utf8)
        } else if let url = URL(string: link) {
            NSWorkspace.shared.open(url)
        }
    }

    static func log(_ error: Error) {
        let line = "\(ISO8601DateFormatter().string(from: Date())) \(error)\n"
        let file = folder.appendingPathComponent("errors.log")
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        if let handle = try? FileHandle(forWritingTo: file) {
            handle.seekToEndOfFile()
            handle.write(Data(line.utf8))
            try? handle.close()
        } else {
            try? Data(line.utf8).write(to: file)
        }
    }
}

/// An error whose message can be shown to the user as is.
struct UserError: Error {
    let message: String
    init(_ message: String) { self.message = message }
}

/// Turns any error into a sentence for the user. nil means the user cancelled.
func explain(_ error: Error) -> String? {
    if error is CancellationError || (error as? URLError)?.code == .cancelled { return nil }
    App.log(error)
    switch error {
    case let error as UserError: return error.message
    case let error as GoogleError: return error.message
    case is URLError: return "Can't reach Google. Check your internet connection."
    default: return "Something went wrong: \(error.localizedDescription)"
    }
}

struct FileKind {
    let icon: String
    let googleMime: String
    let extensions: [String: String] // extension: MIME type

    static let all: [FileKind] = [
        FileKind(icon: "sheet", googleMime: "application/vnd.google-apps.spreadsheet", extensions: [
            "xlsx": "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "xls": "application/vnd.ms-excel",
            "ods": "application/vnd.oasis.opendocument.spreadsheet",
            "csv": "text/csv"
        ]),
        FileKind(icon: "doc", googleMime: "application/vnd.google-apps.document", extensions: [
            "docx": "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            "doc": "application/msword",
            "odt": "application/vnd.oasis.opendocument.text",
            "rtf": "application/rtf"
        ]),
        FileKind(icon: "slides", googleMime: "application/vnd.google-apps.presentation", extensions: [
            "pptx": "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            "ppt": "application/vnd.ms-powerpoint",
            "odp": "application/vnd.oasis.opendocument.presentation"
        ])
    ]

    /// The types that the "Double-click" row turns on.
    static let main = ["xlsx", "xls", "docx", "doc", "pptx", "ppt"]

    static func of(_ file: String) -> FileKind? {
        let ext = (file as NSString).pathExtension.lowercased()
        return all.first { $0.extensions[ext] != nil }
    }

    static var contentTypes: [UTType] { all.flatMap(\.extensions.keys).compactMap { UTType(filenameExtension: $0) } }
}

struct Upload: Codable, Identifiable {
    var path, stamp, id, name, link: String
    var time: Date
}

/// Account, folder and upload history. The token is stored separately, see Google.
struct Saved: Codable {
    var email: String?
    var userName: String?
    var folder: String?
    var folderName: String?
    var uploads: [Upload] = []
    var previousApps: [String: String] = [:] // extension: the app that opened it before this one

    private static let lock = NSLock()
    private static var file: URL { App.folder.appendingPathComponent("state.json") }

    static func load() -> Saved {
        guard let data = try? Data(contentsOf: file), let state = try? JSONDecoder().decode(Saved.self, from: data) else { return Saved() }
        return state
    }

    /// Reads, changes and writes in one go: an upload and the app window may both have something to save.
    @discardableResult
    static func update(_ change: (inout Saved) -> Void) throws -> Saved {
        lock.lock()
        defer { lock.unlock() }
        var state = load()
        change(&state)
        try FileManager.default.createDirectory(at: App.folder, withIntermediateDirectories: true)
        try JSONEncoder().encode(state).write(to: file, options: .atomic)
        return state
    }

    mutating func remember(_ upload: Upload) {
        uploads.removeAll { $0.path == upload.path }
        uploads.insert(upload, at: 0)
        if uploads.count > 500 { uploads.removeLast(uploads.count - 500) }
    }
}

/// The app's OAuth client. Release builds carry it in the bundle; a build of your own asks for the JSON.
enum OAuthClient {
    static var exists: Bool { load() != nil }
    private static var file: URL { App.folder.appendingPathComponent("client.json") }

    static func load() -> [String: Any]? {
        let places = [Bundle.main.url(forResource: "client", withExtension: "json"), file].compactMap { $0 }
        return places.lazy.compactMap { try? Data(contentsOf: $0) }.compactMap(parse).first
    }

    static func add(_ source: URL) throws {
        let data = try Data(contentsOf: source)
        guard parse(data) != nil else { throw UserError("That's not the key. It should be the JSON of a Desktop app OAuth client.") }
        try FileManager.default.createDirectory(at: App.folder, withIntermediateDirectories: true)
        try data.write(to: file, options: .atomic)
    }

    private static func parse(_ data: Data) -> [String: Any]? {
        let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
        guard let client = root?["installed"] as? [String: Any], client["client_id"] is String else { return nil }
        return client
    }
}
