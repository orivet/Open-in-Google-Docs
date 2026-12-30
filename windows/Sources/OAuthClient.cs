using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OpenInGoogleDocs
{
    // The app's OAuth client: client.json next to the app, or the tail of the exe itself.
    // The release build appends the tail, so nobody else needs Google Cloud.
    static class OAuthClient
    {
        static readonly byte[] Marker = Encoding.ASCII.GetBytes("OGD-OAUTH-CLIENT");
        static string FilePath => Path.Combine(App.Dir, "client.json");

        public static bool Exists => Load() != null;

        public static Dictionary<string, object> Load() =>
            Parse(ReadText(FilePath)) ?? Parse(Embedded());

        // Puts the key next to the app; if there is none, looks for the downloaded JSON in Downloads.
        public static void Adopt()
        {
            var embedded = Embedded();
            if (Parse(embedded) != null) { Save(embedded); return; } // an update may bring a new key
            if (Parse(ReadText(FilePath)) != null) return;

            var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!Directory.Exists(downloads)) return;
            var found = new DirectoryInfo(downloads).GetFiles("client_secret*.json")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => ReadText(f.FullName))
                .FirstOrDefault(text => Parse(text) != null);
            if (found != null) Save(found);
        }

        public static void Import(string path)
        {
            var text = ReadText(path);
            if (Parse(text) == null) throw new UserError("That's not the key. It should be the JSON of a Desktop app OAuth client.");
            Save(text);
        }

        static string Embedded()
        {
            var exe = File.ReadAllBytes(App.Exe);
            int marker = exe.Length - Marker.Length;
            if (!exe.Skip(marker).SequenceEqual(Marker)) return null;
            int length = BitConverter.ToInt32(exe, marker - 4);
            return Encoding.UTF8.GetString(exe, marker - 4 - length, length);
        }

        static void Save(string text)
        {
            Directory.CreateDirectory(App.Dir);
            File.WriteAllText(FilePath, text, new UTF8Encoding(false));
        }

        static string ReadText(string path)
        {
            try { return File.ReadAllText(path, Encoding.UTF8); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return null; }
        }

        static Dictionary<string, object> Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                var client = Json.Object(text).Obj("installed");
                return client.Str("client_id") == null ? null : client;
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException) { return null; }
        }
    }
}
