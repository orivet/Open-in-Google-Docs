using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace OpenInGoogleDocs
{
    static class Program
    {
        // One exe does it all: installer, app window, uploader and uninstaller.
        [STAThread]
        static void Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            ServicePointManager.Expect100Continue = false;
            Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
            Application.EnableVisualStyles();

            if (args.FirstOrDefault() == "--uninstall") Uninstall();
            else if (args.FirstOrDefault() == "--update") Application.Run(new SetupWindow(update: true));
            else if (args.Length > 0) UploadWindow.Open(args);
            else if (App.RunsInstalled) Application.Run(new MainWindow());
            else Application.Run(new SetupWindow());
        }

        static void Uninstall()
        {
            // The app can't delete its own folder, so a copy in the temp folder takes over.
            if (App.RunsInstalled)
            {
                var copy = Path.Combine(Path.GetTempPath(), App.Id + "-uninstall.exe");
                File.Copy(App.Exe, copy, true);
                Process.Start(copy, "--uninstall");
                return;
            }
            Application.Run(new UninstallWindow());
        }
    }
}
