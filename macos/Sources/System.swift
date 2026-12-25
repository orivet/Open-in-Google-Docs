import AppKit
import CryptoKit
import UniformTypeIdentifiers

/// Which app opens Word, Excel and PowerPoint files on double-click.
enum DefaultApps {
    private static let types = FileKind.main.compactMap { ext in UTType(filenameExtension: ext).map { (ext, $0) } }

    private static func opensHere(_ type: UTType) -> Bool {
        NSWorkspace.shared.urlForApplication(toOpen: type).flatMap(Bundle.init(url:))?.bundleIdentifier == Bundle.main.bundleIdentifier
    }

    static var count: Int { types.filter { opensHere($0.1) }.count }

    /// macOS asks the user about every type. A type they keep as it was isn't an error.
    static func turnOn() async throws {
        for (ext, type) in types where !opensHere(type) {
            try Task.checkCancellation()
            if let previous = NSWorkspace.shared.urlForApplication(toOpen: type) {
                try Saved.update { $0.previousApps[ext] = previous.path }
            }
            await hand(type, to: Bundle.main.bundleURL)
        }
    }

    /// Gives the files back to the app that opened them before, or to any other that can.
    static func turnOff() async throws {
        let previous = Saved.load().previousApps
        var left: [String] = []
        for (ext, type) in types where opensHere(type) {
            try Task.checkCancellation()
            let others = NSWorkspace.shared.urlsForApplications(toOpen: type).filter { Bundle(url: $0)?.bundleIdentifier != Bundle.main.bundleIdentifier }
            if let app = others.first(where: { $0.path == previous[ext] }) ?? others.first { await hand(type, to: app) } else { left.append(ext) }
        }
        if !left.isEmpty { throw UserError("No other app on this Mac opens \(left.joined(separator: ", "))") }
    }

    private static func hand(_ type: UTType, to app: URL) async {
        do { try await NSWorkspace.shared.setDefaultApplication(at: app, toOpen: type) } catch { App.log(error) }
    }
}

/// Puts the app into the Applications folder and starts it from there.
enum Installer {
    private static let places: [URL] = {
        if let test = App.hook("OGD_APPLICATIONS") { return [URL(fileURLWithPath: test)] }
        return [URL(fileURLWithPath: "/Applications"), FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Applications")]
    }()

    static var isInstalled: Bool { places.contains { Bundle.main.bundlePath.hasPrefix($0.path + "/") } }

    static var installedCopy: URL? { places.map { $0.appendingPathComponent(App.name + ".app") }.first { FileManager.default.fileExists(atPath: $0.path) } }

    static func install() async throws -> URL {
        for other in NSRunningApplication.runningApplications(withBundleIdentifier: Bundle.main.bundleIdentifier ?? "") where other != .current {
            other.terminate()
        }
        // Without administrator rights the app goes to the user's own Applications folder.
        let folder = places.first { FileManager.default.isWritableFile(atPath: $0.path) } ?? places.last!
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let target = installedCopy ?? folder.appendingPathComponent(App.name + ".app")
        try replace(target, with: Bundle.main.bundleURL)
        return target
    }

    /// Copies next to the target first, so a failed copy never leaves a broken app behind.
    static func replace(_ target: URL, with source: URL) throws {
        let files = FileManager.default
        let fresh = target.deletingLastPathComponent().appendingPathComponent(".\(App.id)-\(UUID().uuidString).app")
        do {
            try files.copyItem(at: source, to: fresh)
            // The user has already allowed this app to run; the "downloaded from the internet" mark stays with the download.
            try run("/usr/bin/xattr", "-dr", "com.apple.quarantine", fresh.path)
            if files.fileExists(atPath: target.path) {
                _ = try files.replaceItemAt(target, withItemAt: fresh)
            } else {
                try files.moveItem(at: fresh, to: target)
            }
        } catch {
            try? files.removeItem(at: fresh)
            App.log(error)
            throw UserError("Can't write to \(target.deletingLastPathComponent().path).")
        }
        LSRegisterURL(target as CFURL, true)
    }

    /// Starts the app once this process has quit: macOS runs one copy of an app at a time.
    @MainActor
    static func relaunch(_ app: URL) {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/sh")
        process.arguments = ["-c", "while kill -0 \"$1\" 2>/dev/null; do sleep 0.1; done; open \"$2\"", "sh", String(getpid()), app.path]
        try? process.run()
        NSApp.terminate(nil)
    }

    @discardableResult
    static func run(_ tool: String, _ arguments: String...) throws -> String {
        let process = Process(), output = Pipe()
        process.executableURL = URL(fileURLWithPath: tool)
        process.arguments = arguments
        process.standardOutput = output
        process.standardError = output
        try process.run()
        let text = String(decoding: output.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
        process.waitUntilExit()
        guard process.terminationStatus == 0 else { throw UserError("\((tool as NSString).lastPathComponent) failed: \(text)") }
        return text
    }
}

/// Finds newer releases on GitHub and installs them.
struct Release {
    private static let releases = App.hook("OGD_UPDATES") ?? App.page + "/releases"

    let version: String
    private let sha256: String

    /// nil when this version is the newest. latest.json is attached to every release.
    static func find() async throws -> Release? {
        let data = try await get("/latest/download/latest.json")
        guard let latest = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any], let version = latest["version"] as? String,
              let sha256 = (latest["macos"] as? [String: Any])?["sha256"] as? String,
              version.compare(App.version, options: .numeric) == .orderedDescending else { return nil }
        return Release(version: version, sha256: sha256)
    }

    /// Downloads the disk image, checks it and replaces this app with the new one.
    func install(report: @escaping (Double) -> Void) async throws {
        let image = FileManager.default.temporaryDirectory.appendingPathComponent("\(App.id)-\(version).dmg")
        let mount = FileManager.default.temporaryDirectory.appendingPathComponent("\(App.id)-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: image) }

        let data = try await Release.get("/download/v\(version)/Open-in-Google-Docs.dmg", report: report)
        guard SHA256.hash(data: data).map({ String(format: "%02x", $0) }).joined() == sha256 else { throw UserError("The update didn't download correctly. Try again.") }
        try data.write(to: image)

        try Installer.run("/usr/bin/hdiutil", "attach", image.path, "-nobrowse", "-readonly", "-mountpoint", mount.path)
        defer { _ = try? Installer.run("/usr/bin/hdiutil", "detach", mount.path, "-force") }
        try Task.checkCancellation()
        try Installer.replace(Bundle.main.bundleURL, with: mount.appendingPathComponent(App.name + ".app"))
    }

    private static func get(_ path: String, report: ((Double) -> Void)? = nil) async throws -> Data {
        do {
            var request = URLRequest(url: URL(string: releases + path)!)
            request.cachePolicy = .reloadIgnoringLocalCacheData
            let (bytes, response) = try await URLSession.shared.bytes(for: request)
            guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw UserError("GitHub isn't responding right now. Try again later.") }
            var data = Data()
            for try await byte in bytes {
                data.append(byte)
                if data.count % 65536 == 0, response.expectedContentLength > 0 { report?(Double(data.count) / Double(response.expectedContentLength)) }
            }
            return data
        } catch let error as URLError where error.code != .cancelled {
            App.log(error)
            throw UserError("Can't reach GitHub. Check your internet connection.")
        }
    }
}
