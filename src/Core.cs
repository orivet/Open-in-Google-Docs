using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace OpenInGoogleDocs
{
    static class App
    {
        public const string Name = "Open in Google Docs";
        public const string Id = "OpenInGoogleDocs";
        public const string Page = "https://github.com/orivet/Open-in-Google-Docs";
        public static readonly string Version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

        public static readonly string Exe = System.Reflection.Assembly.GetEntryAssembly().Location;
        static readonly string LocalData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static readonly string Dir = Hook("OGD_HOME") ?? Path.Combine(LocalData, Id);
        public static readonly string InstalledExe = Path.Combine(Dir, Id + ".exe");
        public static readonly string OldDir = Path.Combine(LocalData, "ToGoogle"); // the first, PowerShell-based version

        public static bool IsInstalled => File.Exists(InstalledExe);
        public static bool RunsInstalled => string.Equals(Exe, InstalledExe, StringComparison.OrdinalIgnoreCase);

        public static string Hook(string name)
        {
#if TEST
            return Environment.GetEnvironmentVariable(name);
#else
            return null;
#endif
        }

        public static void Open(string target)
        {
            var log = Hook("OGD_OPENLOG");
            if (log != null) { File.AppendAllText(log, target + "\n"); return; }
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }

        public static void OpenDefaultApps() => Open("ms-settings:defaultapps?registeredAppUser=" + Id);
    }

    class FileKind
    {
        public string ProgId, Title, Icon, GoogleMime;
        public Dictionary<string, string> Extensions;

        const string Oox = "application/vnd.openxmlformats-officedocument.";
        const string Odf = "application/vnd.oasis.opendocument.";
        const string Google = "application/vnd.google-apps.";

        public static readonly FileKind[] All =
        {
            new FileKind
            {
                ProgId = App.Id + ".Sheet", Title = "Spreadsheet", Icon = "sheet.ico", GoogleMime = Google + "spreadsheet",
                Extensions = new Dictionary<string, string>
                {
                    [".xlsx"] = Oox + "spreadsheetml.sheet", [".xls"] = "application/vnd.ms-excel",
                    [".ods"] = Odf + "spreadsheet", [".csv"] = "text/csv"
                }
            },
            new FileKind
            {
                ProgId = App.Id + ".Doc", Title = "Document", Icon = "doc.ico", GoogleMime = Google + "document",
                Extensions = new Dictionary<string, string>
                {
                    [".docx"] = Oox + "wordprocessingml.document", [".doc"] = "application/msword",
                    [".odt"] = Odf + "text", [".rtf"] = "application/rtf"
                }
            },
            new FileKind
            {
                ProgId = App.Id + ".Slides", Title = "Presentation", Icon = "slides.ico", GoogleMime = Google + "presentation",
                Extensions = new Dictionary<string, string>
                {
                    [".pptx"] = Oox + "presentationml.presentation", [".ppt"] = "application/vnd.ms-powerpoint",
                    [".odp"] = Odf + "presentation"
                }
            }
        };

        // Types counted in the "Double-click" row.
        public static readonly string[] Main = { ".xlsx", ".xls", ".docx", ".doc", ".pptx", ".ppt" };

        public static FileKind For(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            return All.FirstOrDefault(k => k.Extensions.ContainsKey(ext));
        }

        public static string DialogFilter =>
            "Documents|" + string.Join(";", All.SelectMany(k => k.Extensions.Keys).Select(e => "*" + e));
    }

    // An error whose message can be shown to the user as is.
    class UserError : Exception { public UserError(string message, Exception inner = null) : base(message, inner) { } }

    static class Json
    {
        static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        public static string Write(object value) => Serializer.Serialize(value);
        public static T Read<T>(string text) => Serializer.Deserialize<T>(text);
        public static Dictionary<string, object> Object(string text) => Read<Dictionary<string, object>>(text);
        public static string Str(this Dictionary<string, object> map, string key) =>
            map != null && map.TryGetValue(key, out var value) ? value as string : null;
        public static Dictionary<string, object> Obj(this Dictionary<string, object> map, string key) =>
            map != null && map.TryGetValue(key, out var value) ? value as Dictionary<string, object> : null;
    }

    class Upload
    {
        public string Path { get; set; }
        public string Stamp { get; set; }
        public string Id { get; set; }
        public string Name { get; set; }
        public string Link { get; set; }
        public DateTime Time { get; set; }
    }

    // Account and upload history. The token is stored separately, see Google.
    class State
    {
        public string Email { get; set; }
        public string UserName { get; set; }
        public string Folder { get; set; }
        public string FolderName { get; set; }
        public List<Upload> Uploads { get; set; } = new List<Upload>();

        static string FilePath => System.IO.Path.Combine(App.Dir, "state.json");

        public static State Load()
        {
            try { return Json.Read<State>(File.ReadAllText(FilePath, Encoding.UTF8)) ?? new State(); }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException) { return new State(); }
        }

        public void Save()
        {
            Directory.CreateDirectory(App.Dir);
            File.WriteAllText(FilePath, Json.Write(this), new UTF8Encoding(false));
        }

        public void Remember(Upload upload)
        {
            Uploads.RemoveAll(u => string.Equals(u.Path, upload.Path, StringComparison.OrdinalIgnoreCase));
            Uploads.Insert(0, upload);
            if (Uploads.Count > 500) Uploads.RemoveRange(500, Uploads.Count - 500);
        }
    }
}
