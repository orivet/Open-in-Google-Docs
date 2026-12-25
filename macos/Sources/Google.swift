import CryptoKit
import Foundation

struct Progress {
    enum Stage { case connecting, waitingForBrowser, uploading, converting }
    var stage = Stage.connecting
    var sent: Int64 = 0
    var total: Int64 = 0
}

struct GoogleError: Error {
    let status: Int
    let body: String

    var message: String {
        if body.contains("storageQuotaExceeded") { return "Your Google Drive is full." }
        if body.contains("accessNotConfigured") || body.contains("SERVICE_DISABLED") { return "The Drive API is turned off in the Google Cloud project." }
        if body.contains("invalid_client") { return "Google doesn't accept the key yet. A new key takes a few minutes to start working." }
        if status == 413 || body.contains("uploadTooLarge") { return "The file is too large for Google Docs." }
        if status >= 500 { return "Google isn't responding right now. Try again." }
        let root = (try? JSONSerialization.jsonObject(with: Data(body.utf8))) as? [String: Any]
        let detail = (root?["error"] as? [String: Any])?["message"] as? String
            ?? root?["error_description"] as? String ?? root?["error"] as? String ?? "error \(status)"
        return "Google refused: " + detail.trimmingCharacters(in: CharacterSet(charactersIn: ".")) + "."
    }
}

/// Google sign-in and Drive uploads.
final class Google {
    private static let folderMime = "application/vnd.google-apps.folder"
    private static let scope = "https://www.googleapis.com/auth/drive.file" // only files created by this app or picked for it
    private static let api = App.hook("OGD_API") ?? "https://www.googleapis.com"

    // An ad-hoc signed app would lose its Keychain items with every update, so the token is a file only this user can read.
    private static var tokenFile: URL { App.folder.appendingPathComponent("token") }

    private static let session: URLSession = {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 120
        configuration.timeoutIntervalForResource = 24 * 3600
        return URLSession(configuration: configuration)
    }()

    private let report: (Progress) -> Void
    private var accessToken = ""

    init(report: @escaping (Progress) -> Void = { _ in }) { self.report = report }

    static var signedIn: Bool { FileManager.default.fileExists(atPath: tokenFile.path) }

    // MARK: Upload

    /// Uploads the file, converts it and returns the link to the document.
    func upload(_ file: URL) async throws -> String {
        guard let kind = FileKind.of(file.lastPathComponent) else { throw UserError("Google Docs can't open this type of file.") }
        guard let info = try? FileManager.default.attributesOfItem(atPath: file.path) else { throw UserError("File not found.") }
        let stamp = "\(info[.size] ?? 0)|\((info[.modificationDate] as? Date)?.timeIntervalSince1970 ?? 0)"

        try await connect()
        let state = Saved.load()

        // The same unchanged file is already on Drive: open that document.
        if let known = state.uploads.first(where: { $0.path == file.path && $0.stamp == stamp }), try await alive(known.id) != nil {
            return Google.withAccount(known.link, state)
        }

        let folder = try await ensureFolder()
        let name = try await freeName(file.deletingPathExtension().lastPathComponent, in: folder)
        let created = try await send(file, mime: kind.extensions[file.pathExtension.lowercased()]!,
                                     meta: ["name": name, "mimeType": kind.googleMime, "parents": [folder]])
        guard let id = created["id"] as? String, let link = created["webViewLink"] as? String else { throw UserError("Google didn't return a link to the document.") }

        // The account may have changed while the file was on its way.
        let saved = try Saved.update { now in
            if now.email == state.email {
                now.remember(Upload(path: file.path, stamp: stamp, id: id, name: file.lastPathComponent, link: link, time: Date()))
            }
        }
        return Google.withAccount(link, saved)
    }

    private func send(_ file: URL, mime: String, meta: [String: Any]) async throws -> [String: Any] {
        guard let data = try? Data(contentsOf: file, options: .mappedIfSafe) else { throw UserError("The file can't be read. You may not have access to it.") }
        let total = Int64(data.count)

        var start = request("POST", "/upload/drive/v3/files", ["uploadType": "resumable", "supportsAllDrives": "true", "fields": "id,webViewLink"])
        start.setValue(mime, forHTTPHeaderField: "X-Upload-Content-Type")
        start.setValue(String(total), forHTTPHeaderField: "X-Upload-Content-Length")
        let (_, response) = try await json(start, body: meta)
        guard let address = response.value(forHTTPHeaderField: "Location"), let session = URL(string: address) else { throw UserError("Google didn't start the upload. Try again.") }

        // A dropped connection doesn't restart the upload: Google remembers how much it has received.
        var offset: Int64 = 0
        for attempt in 1...6 {
            do {
                if let done = try await sendRest(data, from: offset, to: session, mime: mime) { return done }
            } catch let error where isTransient(error) {
                App.log(error)
            }
            try await Task.sleep(nanoseconds: UInt64(min(attempt * attempt, 10)) * 1_000_000_000)
            do {
                let (received, done) = try await self.received(session, total: total)
                if let done { return done }
                offset = received
            } catch let error where isTransient(error) {}
        }
        throw UserError("The connection to Google keeps dropping. Try again.")
    }

    /// Sends the file from the offset to the end. nil means Google expects more.
    private func sendRest(_ data: Data, from offset: Int64, to session: URL, mime: String) async throws -> [String: Any]? {
        let total = Int64(data.count)
        var put = URLRequest(url: session)
        put.httpMethod = "PUT"
        put.setValue(mime, forHTTPHeaderField: "Content-Type")
        if offset > 0 { put.setValue("bytes \(offset)-\(total - 1)/\(total)", forHTTPHeaderField: "Content-Range") }

        report(Progress(stage: .uploading, sent: offset, total: total))
        let watcher = UploadWatcher { [report] sent in
            let all = offset + sent
            report(Progress(stage: all >= total ? .converting : .uploading, sent: all, total: total))
        }
        let (body, response) = try await Google.session.upload(for: put, from: offset == 0 ? data : data.subdata(in: Int(offset)..<data.count), delegate: watcher)
        return try finish(body, response)
    }

    private func received(_ session: URL, total: Int64) async throws -> (Int64, [String: Any]?) {
        var ask = URLRequest(url: session)
        ask.httpMethod = "PUT"
        ask.setValue("bytes */\(total)", forHTTPHeaderField: "Content-Range")
        let (body, response) = try await Google.session.upload(for: ask, from: Data(), delegate: UploadWatcher())
        if let done = try finish(body, response) { return (total, done) }
        let range = (response as? HTTPURLResponse)?.value(forHTTPHeaderField: "Range") // bytes=0-12345
        return (range?.split(separator: "-").last.flatMap { Int64($0) }.map { $0 + 1 } ?? 0, nil)
    }

    private func finish(_ body: Data, _ response: URLResponse) throws -> [String: Any]? {
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        if status == 308 { return nil } // for uploads 308 means "send the rest", not a redirect
        guard (200..<300).contains(status) else { throw GoogleError(status: status, body: String(decoding: body, as: UTF8.self)) }
        return try JSONSerialization.jsonObject(with: body) as? [String: Any]
    }

    private func isTransient(_ error: Error) -> Bool {
        if let error = error as? URLError { return error.code != .cancelled }
        if let error = error as? GoogleError { return error.status == 429 || error.status >= 500 }
        return false
    }

    // MARK: Folder

    private func ensureFolder() async throws -> String {
        if let id = Saved.load().folder, let folder = try await alive(id) {
            try Saved.update { $0.folderName = folder["name"] as? String }
            return id
        }
        // The folder may already exist: from another computer or an earlier install.
        var id = try await find("mimeType = '\(Google.folderMime)' and name = '\(App.name)' and trashed = false")
        if id == nil {
            // Without parents Google puts the folder in the root of My Drive.
            let create = request("POST", "/drive/v3/files", ["fields": "id"])
            id = try await json(create, body: ["name": App.name, "mimeType": Google.folderMime]).0["id"] as? String
        }
        guard let id else { throw UserError("Google didn't create the folder. Try again.") }
        try Saved.update { $0.folder = id; $0.folderName = App.name }
        return id
    }

    /// Google's own file picker. A folder picked there becomes available to the app; the rest of Drive stays hidden.
    func chooseFolder() async throws {
        let answer = try await authorize(["prompt": "consent", "trigger_onepick": "true", "allow_folder_selection": "true",
                                          "mimetypes": Google.folderMime, "login_hint": Saved.load().email ?? ""])
        guard let picked = answer["picked_file_ids"]?.split(separator: ",").first else { throw UserError("No folder was chosen.") }
        guard let folder = try await alive(String(picked)), folder["mimeType"] as? String == Google.folderMime else { throw UserError("That's not a folder. Choose a folder.") }
        try Saved.update { $0.folder = folder["id"] as? String; $0.folderName = folder["name"] as? String }
    }

    func folderLink() async throws -> String {
        try await connect()
        let id = try await ensureFolder()
        return Google.withAccount("https://drive.google.com/drive/folders/" + id, Saved.load())
    }

    private func freeName(_ name: String, in folder: String) async throws -> String {
        var candidate = name
        var number = 2
        while try await find("name = '\(escape(candidate))' and '\(folder)' in parents and trashed = false") != nil {
            candidate = "\(name) (\(number))"
            number += 1
        }
        return candidate
    }

    private func escape(_ value: String) -> String { value.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "'", with: "\\'") }

    private func find(_ query: String) async throws -> String? {
        let found = try await json(request("GET", "/drive/v3/files", ["pageSize": "1", "supportsAllDrives": "true", "includeItemsFromAllDrives": "true", "fields": "files(id)", "q": query])).0
        return (found["files"] as? [[String: Any]])?.first?["id"] as? String
    }

    /// The file's details, or nil if it was deleted or moved to the trash.
    private func alive(_ id: String) async throws -> [String: Any]? {
        do {
            let file = try await json(request("GET", "/drive/v3/files/" + id, ["supportsAllDrives": "true", "fields": "id,name,mimeType,trashed"])).0
            return file["trashed"] as? Bool == true ? nil : file
        } catch let error as GoogleError where error.status == 404 { return nil }
    }

    /// Makes a browser with several accounts open the document under the right one.
    static func withAccount(_ link: String, _ state: Saved) -> String {
        guard let email = state.email else { return link }
        return link + (link.contains("?") ? "&" : "?") + "authuser=" + encode(email)
    }

    // MARK: Sign-in

    private func connect() async throws {
        guard accessToken.isEmpty else { return }
        report(Progress())
        if let refresh = try? String(contentsOf: Google.tokenFile, encoding: .utf8) {
            do {
                accessToken = try await token(["grant_type": "refresh_token", "refresh_token": refresh])["access_token"] as? String ?? ""
                return
            } catch let error as GoogleError where error.body.contains("invalid_grant") || error.body.contains("unauthorized_client") {
                // Access was revoked or belongs to another client: sign in again.
            }
        }
        try await signIn()
    }

    func signIn() async throws { _ = try await authorize(["prompt": "consent select_account"]) }

    /// Opens a Google page in the browser and waits for its answer. Every such trip ends in a new token.
    private func authorize(_ options: [String: String]) async throws -> [String: String] {
        guard let client = OAuthClient.load(), let clientId = client["client_id"] as? String else { throw UserError("The Google key is missing. Open the app and add it.") }
        report(Progress(stage: .waitingForBrowser))
        let verifier = random(), expected = random()
        let challenge = base64Url(Data(SHA256.hash(data: Data(verifier.utf8))))
        let listener = try Loopback()

        var query = ["client_id": clientId, "redirect_uri": listener.address, "response_type": "code", "scope": Google.scope,
                     "code_challenge": challenge, "code_challenge_method": "S256", "state": expected, "access_type": "offline"]
        query.merge(options) { $1 }
        App.open("https://accounts.google.com/o/oauth2/v2/auth?" + Google.form(query))
        let answer = try await listener.answer(state: expected)

        report(Progress())
        let token = try await self.token(["grant_type": "authorization_code", "code": answer["code"] ?? "", "redirect_uri": listener.address, "code_verifier": verifier])
        accessToken = token["access_token"] as? String ?? ""
        let user = try await json(request("GET", "/drive/v3/about", ["fields": "user(displayName,emailAddress)"])).0["user"] as? [String: Any]
        guard let refresh = token["refresh_token"] as? String else { throw UserError("Google didn't grant lasting access. Sign in again.") }
        try Google.saveToken(refresh)

        try Saved.update { state in
            let email = user?["emailAddress"] as? String
            if state.email != email { state = Saved(previousApps: state.previousApps) } // another account has its own folder and history
            state.email = email
            state.userName = user?["displayName"] as? String
        }
        return answer
    }

    static func signOut() async throws {
        let refresh = try? String(contentsOf: tokenFile, encoding: .utf8)
        try? FileManager.default.removeItem(at: tokenFile)
        try Saved.update { $0 = Saved(previousApps: $0.previousApps) }
        guard let refresh else { return }
        // Offline the app stays listed in the Google account, but the token is gone from here.
        let address = App.hook("OGD_API").map { $0 + "/revoke" } ?? "https://oauth2.googleapis.com/revoke"
        var revoke = post(address, ["token": refresh])
        revoke.timeoutInterval = 5
        _ = try? await session.data(for: revoke)
    }

    private static func saveToken(_ value: String) throws {
        try FileManager.default.createDirectory(at: App.folder, withIntermediateDirectories: true)
        try? FileManager.default.removeItem(at: tokenFile)
        guard FileManager.default.createFile(atPath: tokenFile.path, contents: Data(value.utf8), attributes: [.posixPermissions: 0o600]) else { throw UserError("Can't save the sign-in on this Mac.") }
    }

    private func token(_ fields: [String: String]) async throws -> [String: Any] {
        guard let client = OAuthClient.load() else { throw UserError("The Google key is missing. Open the app and add it.") }
        var fields = fields
        fields["client_id"] = client["client_id"] as? String
        fields["client_secret"] = client["client_secret"] as? String
        return try await json(Google.post(client["token_uri"] as? String ?? "https://oauth2.googleapis.com/token", fields)).0
    }

    // MARK: HTTP

    private func request(_ method: String, _ path: String, _ query: [String: String]) -> URLRequest {
        var request = URLRequest(url: URL(string: Google.api + path + "?" + Google.form(query))!)
        request.httpMethod = method
        request.setValue("Bearer " + accessToken, forHTTPHeaderField: "Authorization")
        return request
    }

    private static func post(_ address: String, _ fields: [String: String]) -> URLRequest {
        var request = URLRequest(url: URL(string: address)!)
        request.httpMethod = "POST"
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        request.httpBody = Data(form(fields).utf8)
        return request
    }

    private func json(_ request: URLRequest, body: [String: Any]? = nil) async throws -> ([String: Any], HTTPURLResponse) {
        var request = request
        if let body {
            request.setValue("application/json; charset=UTF-8", forHTTPHeaderField: "Content-Type")
            request.httpBody = try JSONSerialization.data(withJSONObject: body)
        }
        let (data, response) = try await Google.session.data(for: request)
        let http = response as! HTTPURLResponse
        guard (200..<300).contains(http.statusCode) else { throw GoogleError(status: http.statusCode, body: String(decoding: data, as: UTF8.self)) }
        return ((try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:], http)
    }

    private static func form(_ fields: [String: String]) -> String { fields.map { $0.key + "=" + encode($0.value) }.joined(separator: "&") }

    private static func encode(_ value: String) -> String {
        value.addingPercentEncoding(withAllowedCharacters: CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~"))!
    }

    private func random() -> String { base64Url(Data((0..<32).map { _ in UInt8.random(in: 0...255) })) }

    private func base64Url(_ data: Data) -> String {
        data.base64EncodedString().replacingOccurrences(of: "+", with: "-").replacingOccurrences(of: "/", with: "_").replacingOccurrences(of: "=", with: "")
    }
}

/// Reports how much of the body has been sent and keeps 308 answers from being followed.
private final class UploadWatcher: NSObject, URLSessionTaskDelegate {
    private let sent: (Int64) -> Void
    init(_ sent: @escaping (Int64) -> Void = { _ in }) { self.sent = sent }

    func urlSession(_ session: URLSession, task: URLSessionTask, didSendBodyData bytesSent: Int64, totalBytesSent: Int64, totalBytesExpectedToSend: Int64) {
        sent(totalBytesSent)
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest) async -> URLRequest? { nil }
}
