using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace OpenInGoogleDocs
{
    // Finds newer releases on GitHub and installs them. An update is the ordinary installer.
    class Release
    {
        // latest.json is attached to every release. The GitHub API would do too, but it allows
        // only 60 requests an hour per IP address, and people behind a VPN share that.
        static readonly string Releases = App.Hook("OGD_UPDATES") ?? "https://github.com/orivet/Open-in-Google-Docs/releases";
        static readonly string Installer = Path.Combine(Path.GetTempPath(), App.Id + "-update.exe");

        public string Version;
        string sha256;

        // null when this version is the newest.
        public static Release Find()
        {
            Dictionary<string, object> latest;
            using (var response = Get(Releases + "/latest/download/latest.json", default(CancellationToken)))
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                latest = Json.Object(reader.ReadToEnd());

            var version = latest.Str("version");
            return System.Version.Parse(version) > System.Version.Parse(App.Version)
                ? new Release { Version = version, sha256 = latest.Str("sha256") } : null;
        }

        // Downloads the installer, checks it and starts it. The caller then closes the app.
        public void Install(CancellationToken cancel, Action<Progress> report)
        {
            using (var response = Get($"{Releases}/download/v{Version}/Open-in-Google-Docs-Setup.exe", cancel))
            using (cancel.Register(response.Close))
            using (var body = response.GetResponseStream())
            using (var file = File.Create(Installer))
            {
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = body.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    file.Write(buffer, 0, read);
                    report(new Progress { Stage = Stage.Uploading, Sent = file.Length, Total = response.ContentLength });
                }
            }
            if (Hash(Installer) != sha256)
            {
                File.Delete(Installer);
                throw new UserError("The update didn't download correctly. Try again.");
            }
            cancel.ThrowIfCancellationRequested();
            Process.Start(Installer, "--update");
        }

        // Leftovers of the previous update. A file still in use goes next time.
        public static void CleanUp()
        {
            var old = Directory.Exists(App.Dir) ? Directory.GetFiles(App.Dir, "*.old") : new string[0];
            foreach (var path in old.Concat(new[] { Installer }))
                try { File.Delete(path); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        static string Hash(string path)
        {
            using (var sha = SHA256.Create())
            using (var file = File.OpenRead(path))
                return string.Concat(sha.ComputeHash(file).Select(b => b.ToString("x2")));
        }

        static HttpWebResponse Get(string address, CancellationToken cancel)
        {
            var request = (HttpWebRequest)WebRequest.Create(address);
            request.UserAgent = App.Id + "/" + App.Version; // GitHub refuses requests without one
            request.Timeout = request.ReadWriteTimeout = 30 * 1000;
            using (cancel.Register(request.Abort))
                try { return (HttpWebResponse)request.GetResponse(); }
                catch (WebException e)
                {
                    cancel.ThrowIfCancellationRequested();
                    throw new UserError(e.Response == null
                        ? "Can't reach GitHub. Check your internet connection."
                        : "GitHub isn't responding right now. Try again later.", e);
                }
        }
    }
}
