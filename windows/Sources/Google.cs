using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace OpenInGoogleDocs
{
    enum Stage { Connecting, WaitingForSignIn, Uploading, Converting }

    class Progress
    {
        public Stage Stage;
        public long Sent, Total;
    }

    // Google sign-in and Drive uploads. Every method blocks; call them from a background thread.
    class Google
    {
        const string FolderName = App.Name;
        const string FolderMime = "application/vnd.google-apps.folder";
        const string Scope = "https://www.googleapis.com/auth/drive.file"; // only files created by this app
        static readonly string Api = App.Hook("OGD_API") ?? "https://www.googleapis.com";
        static string TokenPath => Path.Combine(App.Dir, "token.bin");

        readonly CancellationToken cancel;
        readonly Action<Progress> report;
        string accessToken;

        public Google(CancellationToken cancel, Action<Progress> report = null)
        {
            this.cancel = cancel;
            this.report = report ?? (_ => { });
        }

        public static bool SignedIn => File.Exists(TokenPath);

        // ---------- upload ----------

        public string UploadFile(string path)
        {
            path = Path.GetFullPath(path);
            var kind = FileKind.For(path) ?? throw new UserError("Google Docs can't open this type of file.");
            var info = new FileInfo(path);
            if (!info.Exists) throw new UserError("File not found.");
            var stamp = info.Length + "|" + info.LastWriteTimeUtc.Ticks;

            Connect();
            var state = State.Load();

            // The same unchanged file is already on Drive: open that document.
            var known = state.Uploads.FirstOrDefault(u =>
                u.Stamp == stamp && string.Equals(u.Path, path, StringComparison.OrdinalIgnoreCase));
            if (known != null && Alive(known.Id) != null) return WithAccount(known.Link, state);

            var folder = EnsureFolder(state);
            var name = FreeName(Path.GetFileNameWithoutExtension(path), folder);
            var created = Send(path, kind.Extensions[info.Extension.ToLowerInvariant()], new Dictionary<string, object>
            {
                ["name"] = name, ["mimeType"] = kind.GoogleMime, ["parents"] = new[] { folder }
            });

            // The upload may have taken minutes: keep an account or a folder changed meanwhile.
            var now = State.Load();
            if (now.Email == state.Email)
            {
                now.Remember(new Upload
                {
                    Path = path, Stamp = stamp, Id = created.Str("id"), Name = info.Name,
                    Link = created.Str("webViewLink"), Time = DateTime.UtcNow
                });
                now.Save();
            }
            return WithAccount(created.Str("webViewLink"), state);
        }

        Dictionary<string, object> Send(string path, string mime, Dictionary<string, object> meta)
        {
            // ReadWrite: the file may be open in another program.
            using (var file = OpenShared(path))
            {
                var start = Request("POST", Api + "/upload/drive/v3/files?uploadType=resumable&supportsAllDrives=true&fields=id,webViewLink");
                start.Headers["X-Upload-Content-Type"] = mime;
                start.Headers["X-Upload-Content-Length"] = file.Length.ToString();
                WriteJson(start, meta);
                string session;
                using (var response = Respond(start)) session = response.Headers["Location"];

                // A dropped connection doesn't restart the upload: Google remembers how much it has received.
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        var done = SendRest(file, session, mime);
                        if (done != null) return done;
                    }
                    catch (Exception e) when (attempt < 6 && !cancel.IsCancellationRequested && IsTransient(e)) { }
                    if (attempt >= 6) throw new UserError("The connection to Google keeps dropping. Try again.");
                    if (cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(Math.Min(attempt * attempt, 10))))
                        throw new OperationCanceledException();

                    try
                    {
                        long received = Received(session, file.Length, out var finished);
                        if (finished != null) return finished;
                        file.Position = received;
                    }
                    catch (Exception e) when (!cancel.IsCancellationRequested && IsTransient(e)) { }
                }
            }
        }

        // Sends the file from the current position to the end. null means Google expects more.
        Dictionary<string, object> SendRest(FileStream file, string session, string mime)
        {
            long offset = file.Position, total = file.Length;
            var put = Request("PUT", session);
            put.ContentType = mime;
            put.ContentLength = total - offset;
            put.AllowWriteStreamBuffering = false;
            if (offset > 0) put.Headers["Content-Range"] = $"bytes {offset}-{total - 1}/{total}";

            Report(Stage.Uploading, offset, total);
            var buffer = new byte[64 * 1024];
            using (cancel.Register(put.Abort))
            using (var body = put.GetRequestStream())
            {
                int read;
                while ((read = file.Read(buffer, 0, buffer.Length)) > 0)
                {
                    body.Write(buffer, 0, read);
                    Report(Stage.Uploading, file.Position, total);
                }
            }
            Report(Stage.Converting, total, total);
            using (var response = Respond(put, 308))
                return (int)response.StatusCode == 308 ? null : ReadJson(response);
        }

        long Received(string session, long total, out Dictionary<string, object> finished)
        {
            var ask = Request("PUT", session);
            ask.ContentLength = 0;
            ask.Headers["Content-Range"] = "bytes */" + total;
            using (var response = Respond(ask, 308))
            {
                finished = (int)response.StatusCode == 308 ? null : ReadJson(response);
                var range = response.Headers["Range"]; // bytes=0-12345
                return range == null ? 0 : long.Parse(range.Substring(range.LastIndexOf('-') + 1)) + 1;
            }
        }

        static FileStream OpenShared(string path)
        {
            try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new UserError("The file is locked by another program or you don't have access to it.", e);
            }
        }

        // ---------- folder ----------

        string EnsureFolder(State state)
        {
            var current = state.Folder == null ? null : Alive(state.Folder);
            if (current != null)
            {
                state.FolderName = current.Str("name");
                return state.Folder;
            }

            // The folder may already exist: from another computer or an earlier install.
            var id = Find($"mimeType = '{FolderMime}' and name = '{FolderName}' and trashed = false");
            if (id == null)
            {
                var create = Request("POST", Api + "/drive/v3/files?fields=id");
                // Without parents Google puts the folder in the root of My Drive.
                WriteJson(create, new Dictionary<string, object> { ["name"] = FolderName, ["mimeType"] = FolderMime });
                id = ReadJson(create).Str("id");
            }
            state.Folder = id;
            state.FolderName = FolderName;
            state.Save();
            return id;
        }

        // Google's own file picker. A folder picked there becomes available to the app; the rest of Drive stays hidden.
        public void ChooseFolder()
        {
            var answer = Authorize(("prompt", "consent"), ("trigger_onepick", "true"), ("allow_folder_selection", "true"),
                ("mimetypes", FolderMime), ("login_hint", State.Load().Email ?? ""));
            if (!answer.TryGetValue("picked_file_ids", out var picked) || picked == "") throw new UserError("No folder was chosen.");
            var folder = Alive(picked.Split(',')[0]);
            if (folder?.Str("mimeType") != FolderMime) throw new UserError("That's not a folder. Choose a folder.");

            var state = State.Load();
            state.Folder = folder.Str("id");
            state.FolderName = folder.Str("name");
            state.Save();
        }

        public string FolderLink()
        {
            Connect();
            var state = State.Load();
            return WithAccount("https://drive.google.com/drive/folders/" + EnsureFolder(state), state);
        }

        string FreeName(string name, string folder)
        {
            var candidate = name;
            for (int n = 2; Find($"name = '{Escape(candidate)}' and '{folder}' in parents and trashed = false") != null; n++)
                candidate = $"{name} ({n})";
            return candidate;
        }

        string Find(string query)
        {
            var found = ReadJson(Request("GET", Api + "/drive/v3/files?pageSize=1&supportsAllDrives=true&includeItemsFromAllDrives=true&fields=files(id)&q=" + Uri.EscapeDataString(query)));
            var files = found["files"] as System.Collections.ArrayList;
            return files == null || files.Count == 0 ? null : ((Dictionary<string, object>)files[0]).Str("id");
        }

        static string Escape(string value) => value.Replace("\\", "\\\\").Replace("'", "\\'");

        // The file's details, or null if it was deleted or moved to the trash.
        Dictionary<string, object> Alive(string id)
        {
            try
            {
                var file = ReadJson(Request("GET", Api + "/drive/v3/files/" + id + "?supportsAllDrives=true&fields=id,name,mimeType,trashed"));
                return Equals(file["trashed"], true) ? null : file;
            }
            catch (GoogleError e) when (e.Status == 404) { return null; }
        }

        // Makes a browser with several accounts open the document under the right one.
        public static string WithAccount(string link, State state) =>
            state.Email == null ? link : link + (link.Contains("?") ? "&" : "?") + "authuser=" + Uri.EscapeDataString(state.Email);

        // ---------- sign-in ----------

        void Connect()
        {
            if (accessToken != null) return;
            Report(Stage.Connecting);
            var refresh = LoadToken();
            if (refresh != null)
            {
                try
                {
                    accessToken = Token(("grant_type", "refresh_token"), ("refresh_token", refresh)).Str("access_token");
                    return;
                }
                // Access was revoked or belongs to another client: sign in again.
                catch (GoogleError e) when (e.Body.Contains("invalid_grant") || e.Body.Contains("unauthorized_client")) { }
            }
            SignIn();
        }

        public void SignIn() => Authorize(("prompt", "consent select_account"));

        // Opens a Google page in the browser and waits for its answer. Every such trip ends in a new token.
        Dictionary<string, string> Authorize(params (string, string)[] options)
        {
            var client = OAuthClient.Load() ?? throw new UserError("The Google key is missing. Open the app and add it.");
            Report(Stage.WaitingForSignIn);
            string verifier = Random(), expected = Random(), challenge;
            using (var sha = SHA256.Create()) challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));

            Dictionary<string, string> answer;
            Dictionary<string, object> token;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var redirect = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
                App.Open("https://accounts.google.com/o/oauth2/v2/auth?" + Form(new[]
                {
                    ("client_id", client.Str("client_id")), ("redirect_uri", redirect), ("response_type", "code"),
                    ("scope", Scope), ("code_challenge", challenge), ("code_challenge_method", "S256"),
                    ("state", expected), ("access_type", "offline")
                }.Concat(options).ToArray()));
                answer = WaitForAnswer(listener, expected);
                Report(Stage.Connecting);
                token = Token(("grant_type", "authorization_code"), ("code", answer["code"]),
                    ("redirect_uri", redirect), ("code_verifier", verifier));
            }
            finally { listener.Stop(); }

            accessToken = token.Str("access_token");
            var user = ReadJson(Request("GET", Api + "/drive/v3/about?fields=user(displayName,emailAddress)")).Obj("user");
            SaveToken(token.Str("refresh_token") ?? throw new UserError("Google didn't grant lasting access. Sign in again."));

            // Another account has its own folder and history.
            var state = State.Load();
            if (state.Email != user.Str("emailAddress")) state = new State();
            state.Email = user.Str("emailAddress");
            state.UserName = user.Str("displayName");
            state.Save();
            return answer;
        }

        public static void SignOut()
        {
            var refresh = LoadToken();
            File.Delete(TokenPath);
            var state = State.Load();
            state.Email = state.UserName = null;
            state.Folder = state.FolderName = null;
            state.Uploads.Clear();
            state.Save();
            if (refresh == null) return;
            try
            {
                var revoke = Post(App.Hook("OGD_API") != null ? Api + "/revoke" : "https://oauth2.googleapis.com/revoke", ("token", refresh));
                revoke.Timeout = 5000;
                revoke.GetResponse().Dispose();
            }
            catch (WebException) { } // offline: the app stays listed in the Google account, but the token is gone from here
        }

        Dictionary<string, string> WaitForAnswer(TcpListener listener, string expected)
        {
            for (var deadline = DateTime.UtcNow.AddMinutes(10); DateTime.UtcNow < deadline;)
            {
                cancel.ThrowIfCancellationRequested();
                if (!listener.Pending()) { Thread.Sleep(100); continue; }
                using (var tcp = listener.AcceptTcpClient())
                {
                    tcp.ReceiveTimeout = 2000;
                    var stream = tcp.GetStream();
                    string line;
                    try { line = new StreamReader(stream, Encoding.ASCII).ReadLine() ?? ""; }
                    catch (IOException) { continue; } // the browser opened a spare connection

                    var query = Query(line);
                    if (!query.TryGetValue("state", out var state) || state != expected) { Page(stream, false); continue; }
                    bool ok = query.ContainsKey("code");
                    Page(stream, ok);
                    return ok ? query : throw new UserError("Cancelled in the browser.");
                }
            }
            throw new UserError("Timed out waiting for the browser.");
        }

        static void Page(Stream stream, bool ok)
        {
            var body = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>" + App.Name + @"</title><style>
body{margin:0;height:100vh;display:grid;place-items:center;background:#17181b;color:#f5f6f8;font:14.5px Inter,'Segoe UI',sans-serif}
main{background:#202226;border-radius:18px;padding:40px 56px;text-align:center}h1{font-size:20px;margin:0 0 8px}p{margin:0;color:#8f949e}</style><main><h1>"
                + (ok ? "Done" : "Google didn't finish") + "</h1><p>"
                + (ok ? "You can close this tab." : "Go back to the app and try again.") + "</p></main>");
            var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: "
                + body.Length + "\r\nConnection: close\r\n\r\n");
            try { stream.Write(head, 0, head.Length); stream.Write(body, 0, body.Length); }
            catch (IOException) { }
        }

        // The token is encrypted with DPAPI: only this Windows user can read it.
        static string LoadToken()
        {
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenPath), null, DataProtectionScope.CurrentUser)); }
            catch (Exception e) when (e is IOException || e is CryptographicException) { return null; }
        }

        static void SaveToken(string value)
        {
            Directory.CreateDirectory(App.Dir);
            File.WriteAllBytes(TokenPath, ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
        }

        Dictionary<string, object> Token(params (string, string)[] fields)
        {
            var client = OAuthClient.Load() ?? throw new UserError("The Google key is missing. Open the app and add it.");
            return ReadJson(Post(client.Str("token_uri") ?? "https://oauth2.googleapis.com/token", fields
                .Concat(new[] { ("client_id", client.Str("client_id")), ("client_secret", client.Str("client_secret") ?? "") }).ToArray()));
        }

        // ---------- HTTP ----------

        void Report(Stage stage, long sent = 0, long total = 0)
        {
            cancel.ThrowIfCancellationRequested();
            report(new Progress { Stage = stage, Sent = sent, Total = total });
        }

        HttpWebRequest Request(string method, string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            request.AllowAutoRedirect = false; // for uploads 308 means "send the rest", not a redirect
            request.Headers["Authorization"] = "Bearer " + accessToken;
            request.Timeout = request.ReadWriteTimeout = 5 * 60 * 1000;
            return request;
        }

        static HttpWebRequest Post(string url, params (string, string)[] fields)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.Timeout = 60 * 1000;
            request.ContentType = "application/x-www-form-urlencoded";
            WriteBody(request, Encoding.ASCII.GetBytes(Form(fields)));
            return request;
        }

        static void WriteJson(HttpWebRequest request, object value)
        {
            request.ContentType = "application/json; charset=UTF-8";
            WriteBody(request, Encoding.UTF8.GetBytes(Json.Write(value)));
        }

        static void WriteBody(HttpWebRequest request, byte[] body)
        {
            try { using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length); }
            catch (WebException e) { throw GoogleError.From(e); }
        }

        HttpWebResponse Respond(HttpWebRequest request, int alsoOk = 0)
        {
            using (cancel.Register(request.Abort))
            {
                try { return (HttpWebResponse)request.GetResponse(); }
                catch (WebException e)
                {
                    if (e.Response is HttpWebResponse response && (int)response.StatusCode == alsoOk) return response;
                    cancel.ThrowIfCancellationRequested();
                    throw GoogleError.From(e);
                }
            }
        }

        Dictionary<string, object> ReadJson(HttpWebRequest request)
        {
            using (var response = Respond(request)) return ReadJson(response);
        }

        static Dictionary<string, object> ReadJson(HttpWebResponse response)
        {
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8)) return Json.Object(reader.ReadToEnd());
        }

        static bool IsTransient(Exception e) =>
            e is IOException || e is WebException || e is GoogleError g && (g.Status == 0 || g.Status == 429 || g.Status >= 500);

        static string Form(params (string key, string value)[] fields) =>
            string.Join("&", fields.Select(f => f.key + "=" + Uri.EscapeDataString(f.value)));

        static Dictionary<string, string> Query(string requestLine)
        {
            var result = new Dictionary<string, string>();
            var target = requestLine.Split(' ').ElementAtOrDefault(1) ?? "";
            foreach (var part in target.Substring(target.IndexOf('?') + 1).Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0) result[part.Substring(0, eq)] = Uri.UnescapeDataString(part.Substring(eq + 1));
            }
            return result;
        }

        static string Random()
        {
            var bytes = new byte[32];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return Base64Url(bytes);
        }

        static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    class GoogleError : UserError
    {
        public int Status;
        public string Body = "";

        GoogleError(string message, Exception inner) : base(message, inner) { }

        public static GoogleError From(WebException e)
        {
            var response = e.Response as HttpWebResponse;
            if (response == null) return new GoogleError("Can't reach Google. Check your internet connection.", e);
            string body;
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8)) body = reader.ReadToEnd();
            return new GoogleError(Explain((int)response.StatusCode, body), e) { Status = (int)response.StatusCode, Body = body };
        }

        static string Explain(int status, string body)
        {
            if (body.Contains("storageQuotaExceeded")) return "Your Google Drive is full.";
            if (body.Contains("accessNotConfigured") || body.Contains("SERVICE_DISABLED")) return "The Drive API is turned off in the Google Cloud project.";
            if (body.Contains("invalid_client")) return "Google doesn't accept the key yet. A new key takes a few minutes to start working.";
            if (status == 413 || body.Contains("uploadTooLarge")) return "The file is too large for Google Docs.";
            if (status >= 500) return "Google isn't responding right now. Try again.";
            string detail = null;
            try
            {
                var root = Json.Object(body);
                detail = root.Obj("error").Str("message") ?? root.Str("error_description") ?? root.Str("error");
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException) { }
            return "Google refused: " + (detail ?? "error " + status).TrimEnd('.') + ".";
        }
    }
}
