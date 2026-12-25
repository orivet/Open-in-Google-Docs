using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace OpenInGoogleDocs
{
    // The app window: account, Drive folder, default apps, recent uploads.
    class MainWindow : Window
    {
        const float X = 24, W = 432;
        State state;
        bool signedIn, hasKey, waiting, opening, dropping, checking, updating;
        Release update;
        Progress download = new Progress();
        float downloaded;
        int defaults;
        string notice;
        bool noticeBad;
        float noticeUntil;

        public MainWindow() : base(480, 620)
        {
            Reload();
            AllowDrop = true;
            // Uploads and Windows settings change in other windows.
            Activated += (_, __) => Reload();
            Shown += (_, __) => { Release.CleanUp(); CheckForUpdates(quiet: true); };
        }

        void Reload()
        {
            state = State.Load();
            signedIn = Google.SignedIn;
            hasKey = OAuthClient.Exists;
            defaults = Setup.DefaultCount();
        }

        void Notify(string text, bool bad = false) { notice = text; noticeBad = bad; noticeUntil = Clock + 6; }

        void CheckForUpdates(bool quiet)
        {
            if (checking) return;
            checking = !quiet;
            Release found = null;
            Aside(() => found = Release.Find(), problem =>
            {
                checking = false;
                update = found ?? update;
                if (quiet) return;
                if (problem != null) Notify(problem, true);
                else if (update == null) Notify("You have the latest version, " + App.Version);
            });
        }

        void InstallUpdate()
        {
            updating = true;
            downloaded = 0;
            download = new Progress();
            Background(cancel => update.Install(cancel, p => Post(() => download = p)), problem =>
            {
                updating = false;
                if (problem == null) Close(); else Notify(problem, true);
            });
        }

        protected override void Animate(float dt)
        {
            float value = download.Total > 0 ? (float)download.Sent / download.Total : 0;
            downloaded += (value - downloaded) * Math.Min(1, dt * 10);
        }

        void SignIn()
        {
            waiting = true;
            Background(cancel => new Google(cancel).SignIn(), problem =>
            {
                waiting = false;
                Reload();
                if (problem != null) Notify(problem, true); else Notify("Files now go to the Drive of " + state.Email);
                Activate();
            });
        }

        void SignOut() => Background(_ => Google.SignOut(), problem => { Reload(); if (problem != null) Notify(problem, true); });

        void OpenFolder()
        {
            if (opening) return;
            opening = true;
            Background(cancel => App.Open(new Google(cancel).FolderLink()), problem =>
            {
                opening = false;
                Reload();
                if (problem != null) Notify(problem, true);
            });
        }

        void PickKey()
        {
            using (var dialog = new OpenFileDialog { Filter = "Google key|*.json", Title = "Google Cloud key" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { OAuthClient.Import(dialog.FileName); Reload(); }
                catch (UserError e) { Notify(e.Message, true); }
            }
        }

        void PickFiles()
        {
            using (var dialog = new OpenFileDialog { Filter = FileKind.DialogFilter, Multiselect = true, Title = "Files to open in Google Docs" })
                if (dialog.ShowDialog(this) == DialogResult.OK) Send(dialog.FileNames);
        }

        // Uploads run in the small corner window, the same one that takes files from Explorer.
        static void Send(IEnumerable<string> files) => Process.Start(App.Exe, string.Join(" ", files.Select(f => "\"" + f + "\"")));

        void Share()
        {
            using (var dialog = new SaveFileDialog
            {
                FileName = App.Name + " Setup.exe", Filter = "Installer|*.exe", Title = "Save the installer",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { OAuthClient.WriteShareable(dialog.FileName); Notify("The installer is ready. Your Google sign-in isn't in it"); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Notify("Can't save the file: " + e.Message, true); }
            }
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            dropping = e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effect = dropping ? DragDropEffects.Copy : DragDropEffects.None;
        }
        protected override void OnDragLeave(EventArgs e) { base.OnDragLeave(e); dropping = false; }
        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            dropping = false;
            Send((string[])e.Data.GetData(DataFormats.FileDrop));
        }

        protected override void Render(Canvas c)
        {
            c.Mark(X, 13, 22);
            c.Text(App.Name, X + 32, 14, 260, 14, Weight.SemiBold, Theme.Text);
            c.Text(App.Version, X + 40 + c.Width(App.Name, 14, Weight.SemiBold), 14.7f, 80, 13, Weight.Medium, Theme.Faint);

            Account(c, 60);
            Row(c, 144, "Drive folder", "My Drive / " + App.Name, opening ? "Opening…" : "Open", signedIn ? OpenFolder : (Action)null);
            Row(c, 212, "Double-click", DefaultsText(), "Set up", App.OpenDefaultApps);
            Recent(c, 296);

            c.Button("Choose files", X, 514, W, 48, Look.Primary, PickFiles, enter: true);
            if (notice != null && Clock < noticeUntil)
                c.Text(notice, X, 578, W, 13, Weight.Medium, noticeBad ? Theme.Red : Theme.Green, Align.Center);
            else
            {
                float share = c.Width("Share this app", 13, Weight.SemiBold), exit = c.Width("Sign out", 13, Weight.SemiBold);
                if (hasKey) c.Button("Share this app", X - 8, 572, share + 16, 32, Look.Link, Share, 13);
                if (update != null) c.Button("Update to " + update.Version, 175, 572, 130, 32, Look.Secondary, InstallUpdate, 13);
                else if (checking) c.Text("Checking…", X, 578, W, 13, Weight.SemiBold, Theme.Faint, Align.Center);
                else c.Button("Check for updates", 170, 572, 140, 32, Look.Link, () => CheckForUpdates(quiet: false), 13);
                if (signedIn) c.Button("Sign out", X + W - exit - 8, 572, exit + 16, 32, Look.Link, SignOut, 13);
            }
            if (updating) Updating(c);
            else if (dropping) Drop(c);
        }

        string DefaultsText() =>
            defaults == 0 ? "Files open in another app" :
            defaults == FileKind.Main.Length ? "On for Word, Excel and PowerPoint" :
            $"On for {defaults} of {FileKind.Main.Length} file types";

        void Account(Canvas c, float y)
        {
            c.Box(X, y, W, 76, 18, Theme.Card);
            var name = signedIn ? state.UserName ?? state.Email ?? "Google" : waiting ? "Waiting for your browser" : hasKey ? "Not signed in" : "No Google key";
            var text = signedIn && !waiting ? state.Email : waiting ? "Pick an account and allow access" : hasKey ? "Sign in to upload files" : "Add client_secret….json from Google Cloud";
            if (waiting) c.Spinner(X + 38, y + 38, 15, Clock);
            else
            {
                c.Circle(X + 38, y + 38, 22, signedIn ? Theme.Text : Theme.Muted);
                c.Text(signedIn ? name.Substring(0, 1).ToUpper() : "?", X + 16, y + 25, 44, 18, Weight.Bold, signedIn ? Theme.Background : Theme.Subtle, Align.Center);
            }
            c.Text(name, X + 74, y + 17, 230, 15, Weight.SemiBold, Theme.Text);
            c.Text(text, X + 74, y + 39, 230, 13, Weight.Medium, Theme.Subtle);
            if (waiting) c.Button("Cancel", X + W - 112, y + 20, 96, 36, Look.Secondary, () => { Work.Cancel(); waiting = false; }, 13);
            else if (!hasKey) c.Button("Add", X + W - 112, y + 20, 96, 36, Look.Primary, PickKey, 13);
            else c.Button(signedIn ? "Switch" : "Sign in", X + W - 112, y + 20, 96, 36, signedIn ? Look.Secondary : Look.Primary, SignIn, 13);
        }

        void Row(Canvas c, float y, string title, string text, string action, Action click)
        {
            c.Box(X, y, W, 60, 14, Theme.Card);
            c.Text(title, X + 16, y + 10, 290, 14, Weight.SemiBold, Theme.Text);
            c.Text(text, X + 16, y + 31, 290, 13, Weight.Medium, Theme.Subtle);
            if (click != null) c.Button(action, X + W - 112, y + 12, 96, 36, Look.Secondary, click, 13);
        }

        void Recent(Canvas c, float y)
        {
            c.Text("Recent uploads", X, y, W, 13, Weight.SemiBold, Theme.Subtle);
            var items = state.Uploads.Take(4).ToList();
            if (items.Count == 0)
            {
                c.Box(X, y + 28, W, 164, 14, Theme.Card);
                c.Text("Nothing here yet", X, y + 86, W, 14, Weight.SemiBold, Theme.Soft, Align.Center);
                c.Text("Drop a file here or double-click it in Explorer", X, y + 108, W, 13, Weight.Medium, Theme.Faint, Align.Center);
                return;
            }
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                float top = y + 26 + i * 44;
                float hover = c.Area("recent" + item.Id, X - 8, top, W + 16, 42, () => App.Open(Google.WithAccount(item.Link, state)));
                c.Box(X - 8, top, W + 16, 42, 10, Color.FromArgb((int)(15 * hover), Color.White));
                c.FileIcon(FileKind.For(item.Name), X, top + 9, 24);
                c.Text(item.Name, X + 36, top + 11, 290, 14, Weight.Medium, Theme.Text);
                c.Text(Ago(item.Time), X + W - 100, top + 11, 100, 13, Weight.Medium, Theme.Faint, Align.Right);
            }
        }

        static string Ago(DateTime time)
        {
            var local = time.ToLocalTime();
            var minutes = (DateTime.Now - local).TotalMinutes;
            if (minutes < 1) return "just now";
            if (minutes < 60) return (int)minutes + " min ago";
            if (local.Date == DateTime.Today) return local.ToString("HH:mm");
            if (local.Date == DateTime.Today.AddDays(-1)) return "yesterday";
            return local.ToString("MMM d, yyyy");
        }

        void Updating(Canvas c)
        {
            c.Cover(480, 620);
            c.Mark(204, 200, 72, (float)Math.Sin(Clock * 5) * 1.5f);
            c.Text("Downloading " + update.Version, X, 294, W, 20, Weight.Bold, Theme.Text, Align.Center);
            c.Bar(X + 48, 346, W - 96, 6, download.Total > 0 ? downloaded : -1, Clock);
            c.Button("Cancel", 190, 372, 100, 32, Look.Link, () => { Work.Cancel(); updating = false; }, 13);
        }

        void Drop(Canvas c)
        {
            c.Cover(480, 620);
            c.Mark(204, 240, 72, (float)Math.Sin(Clock * 5) * 3f);
            c.Text("Drop to upload", X, 334, W, 20, Weight.Bold, Theme.Text, Align.Center);
        }
    }
}
