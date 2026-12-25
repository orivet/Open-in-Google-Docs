import Foundation

/// A one-page web server on this computer only. Google sends the browser here with the answer.
final class Loopback {
    private let server: Int32
    let address: String

    init() throws {
        let socket = Darwin.socket(AF_INET, SOCK_STREAM, 0)
        var local = sockaddr_in()
        local.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        local.sin_family = sa_family_t(AF_INET)
        local.sin_addr.s_addr = inet_addr("127.0.0.1")
        var size = socklen_t(MemoryLayout<sockaddr_in>.size)
        let ready = withUnsafeMutablePointer(to: &local) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                bind(socket, $0, size) == 0 && listen(socket, 8) == 0 && getsockname(socket, $0, &size) == 0
            }
        }
        server = socket
        address = "http://127.0.0.1:\(UInt16(bigEndian: local.sin_port))"
        guard ready else { throw UserError("Can't wait for the browser: this Mac refused a local connection.") } // deinit closes the socket
    }

    deinit { close(server) }

    /// The parameters of the first request that carries the right state.
    func answer(state: String) async throws -> [String: String] {
        let deadline = Date().addingTimeInterval(600)
        while Date() < deadline {
            try Task.checkCancellation()
            var waiting = pollfd(fd: server, events: Int16(POLLIN), revents: 0)
            guard poll(&waiting, 1, 0) > 0 else {
                try await Task.sleep(nanoseconds: 100_000_000)
                continue
            }
            let client = accept(server, nil, nil)
            guard client >= 0 else { continue }
            defer { close(client) }
            var patience = timeval(tv_sec: 2, tv_usec: 0), on: Int32 = 1
            setsockopt(client, SOL_SOCKET, SO_RCVTIMEO, &patience, socklen_t(MemoryLayout<timeval>.size))
            setsockopt(client, SOL_SOCKET, SO_NOSIGPIPE, &on, 4)

            guard let query = readQuery(client) else { continue } // the browser opened a spare connection
            guard query["state"] == state else { reply(client, ok: false); continue }
            let ok = query["code"] != nil
            reply(client, ok: ok)
            if ok { return query }
            throw UserError("Cancelled in the browser.")
        }
        throw UserError("Timed out waiting for the browser.")
    }

    private func readQuery(_ client: Int32) -> [String: String]? {
        var head = Data(), buffer = [UInt8](repeating: 0, count: 4096)
        while !head.contains(10), head.count < 65536 {
            let count = recv(client, &buffer, buffer.count, 0)
            guard count > 0 else { return nil }
            head.append(contentsOf: buffer[0..<count])
        }
        let line = String(decoding: head.prefix { $0 != 10 }, as: UTF8.self).split(separator: " ")
        guard line.count > 1, let url = URLComponents(string: String(line[1])) else { return nil }
        return Dictionary((url.queryItems ?? []).map { ($0.name, $0.value ?? "") }) { $1 }
    }

    private func reply(_ client: Int32, ok: Bool) {
        let body = """
        <!doctype html><meta charset=utf-8><title>\(App.name)</title><style>
        body{margin:0;height:100vh;display:grid;place-items:center;background:#17181b;color:#f5f6f8;font:14.5px Inter,system-ui,sans-serif}
        main{background:#202226;border-radius:18px;padding:40px 56px;text-align:center}h1{font-size:20px;margin:0 0 8px}p{margin:0;color:#8f949e}</style><main><h1>\
        \(ok ? "Done" : "Google didn't finish")</h1><p>\(ok ? "You can close this tab." : "Go back to the app and try again.")</p></main>
        """
        let answer = Data("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: \(body.utf8.count)\r\nConnection: close\r\n\r\n\(body)".utf8)
        _ = answer.withUnsafeBytes { send(client, $0.baseAddress, answer.count, 0) }
        shutdown(client, SHUT_WR)
    }
}
