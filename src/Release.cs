using System;
using System.Collections;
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
    // Finds newer releases on GitHub and installs them. A release asset is the ordinary installer.
    class Release
    {
        const string Asset = "Open-in-Google-Docs-Setup.exe";
        static readonly string Latest = App.Hook("OGD_UPDATES") ?? "https://api.github.com/repos/orivet/Open-in-Google-Docs/releases/latest";
        static readonly string Installer = Path.Combine(Path.GetTempPath(), App.Id + "-update.exe");

        public string Version;
        string url, sha256;

        // null when this version is the newest.
        public static Release Find()
        {
            Dictionary<string, object> latestRelease;
            using (var response = Get(Latest, default(CancellationToken)))
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                latestRelease = Json.Object(reader.ReadToEnd());

            var version = latestRelease.Str("tag_name")?.TrimStart('v');
            if (!System.Version.TryParse(version, out var latest) || latest <= System.Version.Parse(App.Version)) return null;
            var asset = ((ArrayList)latestRelease["assets"]).Cast<Dictionary<string, object>>().FirstOrDefault(a => a.Str("name") == Asset);
            if (asset == null) return null; // the release is still being built
            return new Release { Version = version, url = asset.Str("browser_download_url"), sha256 = asset.Str("digest") };
        }

        // Downloads the installer, checks it and starts it. The caller then closes the app.
        public void Install(CancellationToken cancel, Action<Progress> report)
        {
            using (var response = Get(url, cancel))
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
            if ("sha256:" + Hash(Installer) != sha256)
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
