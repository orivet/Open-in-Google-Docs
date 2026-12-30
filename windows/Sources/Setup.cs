using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace OpenInGoogleDocs
{
    // Installs for the current user only; no administrator rights needed.
    static class Setup
    {
        const string Classes = @"Software\Classes\";
        const string Registered = @"Software\RegisteredApplications";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + App.Id;
        const string AppKey = @"Software\" + App.Id;
        const string FileExts = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\";

        static string Shortcut(Environment.SpecialFolder folder) =>
            Path.Combine(Environment.GetFolderPath(folder), App.Name + ".lnk");

        public static void Install(Action<string, double> report)
        {
            var steps = new (string text, Action run)[]
            {
                ("Removing the old version", RemoveOldVersion),
                ("Copying the app", CopyProgram),
                ("Preparing icons", WriteIcons),
                ("Registering file types", RegisterFileTypes),
                ("Creating shortcuts", CreateShortcuts),
                ("Finishing up", RegisterUninstall)
            };
            Run(steps, report);
        }

        public static void Uninstall(Action<string, double> report)
        {
            Run(new (string, Action)[]
            {
                ("Signing out of Google", Google.SignOut),
                ("Unregistering file types", UnregisterFileTypes),
                ("Removing shortcuts", () =>
                {
                    File.Delete(Shortcut(Environment.SpecialFolder.DesktopDirectory));
                    File.Delete(Shortcut(Environment.SpecialFolder.Programs));
                }),
                ("Removing the app", () =>
                {
                    Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
                    DeleteDirectory(App.Dir);
                })
            }, report);
        }

        static void Run((string text, Action run)[] steps, Action<string, double> report)
        {
            for (int i = 0; i < steps.Length; i++)
            {
                report(steps[i].text, (double)i / steps.Length);
                var clock = Stopwatch.StartNew();
                steps[i].run();
                // Leaves time to read the step name.
                Thread.Sleep((int)Math.Max(0, 220 - clock.ElapsedMilliseconds));
            }
            report("Finish", 1);
        }

        // ---------- install ----------

        static void CopyProgram()
        {
            Directory.CreateDirectory(App.Dir);
            OAuthClient.Adopt();
            if (App.RunsInstalled) return;

            // A running exe can't be overwritten, but it can be renamed.
            var old = App.InstalledExe + ".old";
            try { File.Delete(old); } catch (UnauthorizedAccessException) { old = App.InstalledExe + "." + DateTime.Now.Ticks + ".old"; }
            if (File.Exists(App.InstalledExe)) File.Move(App.InstalledExe, old);
            File.Copy(App.Exe, App.InstalledExe);
            // The "downloaded from the internet" mark belongs to the installer, not to the installed app.
            DeleteFile(App.InstalledExe + ":Zone.Identifier");
            try { File.Delete(old); } catch (UnauthorizedAccessException) { }
        }

        static void WriteIcons()
        {
            foreach (var kind in FileKind.All)
                using (var icon = Assembly.GetExecutingAssembly().GetManifestResourceStream(kind.Icon))
                using (var file = File.Create(Path.Combine(App.Dir, kind.Icon)))
                    icon.CopyTo(file);
        }

        static void RegisterFileTypes()
        {
            var capabilities = AppKey + @"\Capabilities";
            Set(capabilities, "ApplicationName", App.Name);
            Set(capabilities, "ApplicationDescription", "Uploads the file to Google Drive and opens it in Google Docs");
            Set(capabilities, "ApplicationIcon", App.InstalledExe + ",0");
            foreach (var kind in FileKind.All)
            {
                Set(Classes + kind.ProgId, "", kind.Title);
                Set(Classes + kind.ProgId + @"\DefaultIcon", "", Path.Combine(App.Dir, kind.Icon));
                Set(Classes + kind.ProgId + @"\shell\open", "FriendlyAppName", App.Name);
                Set(Classes + kind.ProgId + @"\shell\open\command", "", $"\"{App.InstalledExe}\" \"%1\"");
                foreach (var ext in kind.Extensions.Keys)
                {
                    Set(capabilities + @"\FileAssociations", ext, kind.ProgId);
                    Set(Classes + ext + @"\OpenWithProgids", kind.ProgId, "");
                    // Windows protects the user's choice, but a type nobody handles can be taken right away.
                    if (FileKind.Main.Contains(ext) && IsFree(ext)) Set(Classes + ext, "", kind.ProgId);
                }
            }
            Set(Registered, App.Id, capabilities);
            NotifyShell();
        }

        static bool IsFree(string ext)
        {
            if (UserChoice(ext) != null) return false;
            using (var key = Registry.ClassesRoot.OpenSubKey(ext))
            {
                var handler = key?.GetValue("") as string;
                if (string.IsNullOrEmpty(handler)) return true;
                using (var command = Registry.ClassesRoot.OpenSubKey(handler + @"\shell\open\command")) return command == null;
            }
        }

        static void CreateShortcuts()
        {
            CreateShortcut(Shortcut(Environment.SpecialFolder.DesktopDirectory));
            CreateShortcut(Shortcut(Environment.SpecialFolder.Programs));
        }

        static void CreateShortcut(string path)
        {
#if TEST
            File.WriteAllText(path, App.InstalledExe);
#else
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            // WScript.Shell breaks non-ANSI paths, so the shortcut is created in the app folder and then copied.
            var temp = Path.Combine(App.Dir, "shortcut.lnk");
            var link = shell.CreateShortcut(temp);
            link.TargetPath = App.InstalledExe;
            link.WorkingDirectory = App.Dir;
            link.Save();
            File.Copy(temp, path, true);
            File.Delete(temp);
#endif
        }

        static void RegisterUninstall()
        {
            Set(UninstallKey, "DisplayName", App.Name);
            Set(UninstallKey, "DisplayVersion", App.Version);
            Set(UninstallKey, "Publisher", "orivet");
            Set(UninstallKey, "DisplayIcon", App.InstalledExe);
            Set(UninstallKey, "InstallLocation", App.Dir);
            Set(UninstallKey, "UninstallString", $"\"{App.InstalledExe}\" --uninstall");
            Set(UninstallKey, "InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            Set(UninstallKey, "EstimatedSize", (int)(new FileInfo(App.InstalledExe).Length / 1024));
            Set(UninstallKey, "NoModify", 1);
            Set(UninstallKey, "NoRepair", 1);
        }

        // ---------- first version (install-togoogle.ps1) ----------

        static void RemoveOldVersion()
        {
            // The key and sign-in are not carried over: the first version used another Google Cloud project.
            DeleteDirectory(App.OldDir);
            foreach (var kind in FileKind.All)
            {
                var old = kind.ProgId.Replace(App.Id, "ToGoogle");
                Registry.CurrentUser.DeleteSubKeyTree(Classes + old, false);
                foreach (var ext in kind.Extensions.Keys) Unset(Classes + ext + @"\OpenWithProgids", old);
            }
            Unset(Registered, "ToGoogle");
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\ToGoogle", false);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey.Replace(App.Id, "ToGoogle"), false);
            File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "To Google.lnk"));
        }

        // ---------- uninstall ----------

        static void UnregisterFileTypes()
        {
            foreach (var kind in FileKind.All)
            {
                foreach (var ext in kind.Extensions.Keys)
                {
                    Unset(Classes + ext + @"\OpenWithProgids", kind.ProgId);
                    if (Get(Classes + ext, "") == kind.ProgId) Unset(Classes + ext, "");
                }
                Registry.CurrentUser.DeleteSubKeyTree(Classes + kind.ProgId, false);
            }
            Unset(Registered, App.Id);
            Registry.CurrentUser.DeleteSubKeyTree(AppKey, false);
            NotifyShell();
        }

        static void DeleteDirectory(string path)
        {
            // An app that is closing holds its exe for a moment longer.
            for (int attempt = 0; Directory.Exists(path); attempt++)
            {
                try { Directory.Delete(path, true); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    if (attempt == 10) throw new UserError("Can't delete " + path + ": the app is still open.", e);
                    Thread.Sleep(300);
                }
            }
        }

        // ---------- status ----------

        // How many of the main file types open with this app on double-click.
        public static int DefaultCount() => FileKind.Main.Count(ext => Handler(ext) == FileKind.For("x" + ext).ProgId);

        // The ProgId Windows will actually use for the extension.
        static string Handler(string ext)
        {
            try
            {
                var buffer = new System.Text.StringBuilder(260);
                uint length = 260;
                return AssocQueryString(0, 20, ext, null, buffer, ref length) == 0 ? buffer.ToString() : null; // ASSOCSTR_PROGID
            }
            catch (DllNotFoundException) { return Get(Classes + ext, ""); }
        }

        static string UserChoice(string ext) => Get(FileExts + ext + @"\UserChoice", "ProgId");

        // ---------- registry ----------

        static void Set(string key, string name, object value)
        {
            using (var opened = Registry.CurrentUser.CreateSubKey(key)) opened.SetValue(name, value);
        }

        static string Get(string key, string name)
        {
            using (var opened = Registry.CurrentUser.OpenSubKey(key)) return opened?.GetValue(name) as string;
        }

        static void Unset(string key, string name)
        {
            using (var opened = Registry.CurrentUser.OpenSubKey(key, true)) opened?.DeleteValue(name, false);
        }

        static void NotifyShell()
        {
            try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } // SHCNE_ASSOCCHANGED
            catch (DllNotFoundException) { }
        }

        static void DeleteFile(string path)
        {
            try { DeleteFileW(path); }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException) { }
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int AssocQueryString(int flags, int what, string assoc, string extra, System.Text.StringBuilder result, ref uint length);
        [DllImport("shell32.dll")] static extern void SHChangeNotify(int id, uint flags, IntPtr a, IntPtr b);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool DeleteFileW(string path);
    }
}
