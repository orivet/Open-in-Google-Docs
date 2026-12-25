"""Stands in for Google and for the releases page while the apps are tested.

    python3 mock_google.py [folder with latest.json and installers]

GET /opts?rate=<bytes per second>&cut=<drop the connection after so many bytes>&convert=<seconds> changes its behaviour.
"""
import hashlib, itertools, json, os, re, socketserver, sys, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, unquote, urlparse

FOLDER = "application/vnd.google-apps.folder"
BASE = "http://127.0.0.1:8099"
releases = sys.argv[1] if len(sys.argv) > 1 else None
files = {"P1": {"id": "P1", "name": "Work documents", "mimeType": FOLDER, "trashed": False},
         "P2": {"id": "P2", "name": "note.txt", "mimeType": "text/plain", "trashed": False}}
sessions, ids, opts = {}, itertools.count(1), {"rate": 0, "cut": 0, "convert": 0}


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *_): pass

    def answer(self, code, value=None, headers={}):
        body = value if isinstance(value, bytes) else b"" if value is None else json.dumps(value).encode()
        self.send_response(code)
        for name, text in headers.items(): self.send_header(name, text)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def upload(self, path, size):
        session, part = sessions[path], self.headers.get("Content-Range") or ""
        if part.startswith("bytes */"):
            if session["got"] >= session["total"]: return self.answer(200, session["meta"])
            return self.answer(308, headers={"Range": f"bytes=0-{session['got'] - 1}"} if session["got"] else {})
        while size:
            data = self.rfile.read(min(65536, size))
            size -= len(data); session["got"] += len(data); session["sha"].update(data)
            if opts["rate"]: time.sleep(len(data) / opts["rate"])
            if opts["cut"] and session["got"] >= opts["cut"]:
                opts["cut"] = 0
                print("  cut at", session["got"], flush=True)
                self.close_connection = True
                return self.connection.close()
        time.sleep(opts["convert"])
        files[session["meta"]["id"]] = session["meta"]
        print("  sha1", session["sha"].hexdigest(), session["meta"]["name"], flush=True)
        self.answer(200, session["meta"])

    def handle_any(self):
        size, url = int(self.headers.get("Content-Length") or 0), urlparse(self.path)
        path, query = url.path, {k: v[0] for k, v in parse_qs(url.query).items()}
        print(self.command, unquote(self.path), size, self.headers.get("Content-Range") or "", flush=True)
        if path.startswith("/session/"): return self.upload(path, size)
        body = self.rfile.read(size)

        if path == "/opts":
            opts.update({k: float(v) for k, v in query.items()})
            return self.answer(200, opts)
        if releases and path.startswith(("/latest/", "/download/")):
            file = os.path.join(releases, os.path.basename(path))
            return self.answer(200, open(file, "rb").read()) if os.path.exists(file) else self.answer(404)
        if path == "/token":
            form = {k: v[0] for k, v in parse_qs(body.decode()).items()}
            if form["grant_type"] == "refresh_token" and form["refresh_token"] != "R1": return self.answer(400, {"error": "invalid_grant"})
            return self.answer(200, {"access_token": "A1", "refresh_token": "R1"})
        if path == "/revoke": return self.answer(200, {})
        if self.headers.get("Authorization") != "Bearer A1": return self.answer(401, {"error": "auth"})
        if path == "/drive/v3/about": return self.answer(200, {"user": {"emailAddress": "alex@example.com", "displayName": "Alex Morgan"}})
        if self.command == "POST":
            meta, id = json.loads(body), f"f{next(ids)}"
            print("  meta", json.dumps(meta, ensure_ascii=False), flush=True)
            if "QUOTA" in meta["name"]: return self.answer(403, {"error": {"message": "full", "errors": [{"reason": "storageQuotaExceeded"}]}})
            meta.update(id=id, trashed=False, webViewLink=f"https://docs.google.com/x/d/{id}/edit?usp=drivesdk")
            if path.startswith("/upload"):
                sessions[f"/session/{id}"] = {"meta": meta, "got": 0, "total": int(self.headers["X-Upload-Content-Length"]), "sha": hashlib.sha1()}
                return self.answer(200, headers={"Location": f"{BASE}/session/{id}"})
            files[id] = meta
            return self.answer(200, {"id": id})
        if path == "/drive/v3/files":
            name = re.search(r"name = '((?:[^'\\]|\\.)*)'", query["q"]).group(1).replace("\\'", "'")
            parent = re.search(r"'(\w+)' in parents", query["q"])
            found = [f for f in files.values() if f["name"] == name and not f["trashed"] and (not parent or parent.group(1) in f.get("parents", []))]
            return self.answer(200, {"files": [{"id": f["id"]} for f in found[:1]]})
        file = files.get(path.rsplit("/", 1)[1])
        return self.answer(200, file) if file else self.answer(404, {"error": {"message": "not found"}})

    do_GET = do_POST = do_PUT = handle_any


class Server(ThreadingHTTPServer):
    def server_bind(self):
        socketserver.TCPServer.server_bind(self)  # without the DNS lookup of the standard one: on a Mac it can take a minute
        self.server_name, self.server_port = self.server_address


Server(("127.0.0.1", 8099), Handler).serve_forever()
