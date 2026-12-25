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

        // What the app is waiting for. Starting one of these replaces the other.
        enum Busy { No, SignIn, OpenFolder, ChooseFolder, Update }

        State state;
        Busy busy;
        bool signedIn, hasKey, dropping, checking;
        int defaults;
        Release update;
        Progress download = new Progress();
        float downloaded;
        Note note, updateNote; // note is about the account or folder, updateNote takes the place of "Check for updates"

        class Note { public string Text; public bool Bad; public float Until; }

        public MainWindow() : base(480, 620)
        {
            Reload();
            AllowDrop = true;
            // Uploads and Windows settings change in other windows.
            Activated += (_, __) => { Reload(); Wake(); };
            Shown += (_, __) => { Release.CleanUp(); CheckForUpdates(quiet: true); };
        }

        void Reload()
        {
            state = State.Load();
            signedIn = Google.SignedIn;
            hasKey = OAuthClient.Exists;
            defaults = Setup.DefaultCount();
        }

        Note Say(string text, bool bad = false) => new Note { Text = text, Bad = bad, Until = Clock + 6 };
        bool Shows(Note n) => n != null && Clock < n.Until;

        void Do(Busy what, Action<Google> work, Func<string> success = null)
        {
            busy = what;
            note = null;
            Background(cancel => work(new Google(cancel)), problem =>
            {
                busy = Busy.No;
                Reload();
                if (problem != null) note = Say(problem, true);
                else if (success != null) note = Say(success());
                if (what != Busy.OpenFolder) Activate(); // back from the browser
            });
        }

        void Cancel() { Work.Cancel(); busy = Busy.No; }

        void SignIn() => Do(Busy.SignIn, google => google.SignIn(), () => "Files now go to the Drive of " + state.Email);
        void SignOut() => Do(Busy.No, _ => Google.SignOut());
        void OpenFolder() => Do(Busy.OpenFolder, google => App.Open(google.FolderLink()));
        void ChooseFolder() => Do(Busy.ChooseFolder, google => google.ChooseFolder(), () => "Files now go to " + state.FolderName);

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
                if (problem != null) updateNote = Say(problem, true);
                else if (update == null) updateNote = Say("You have the latest version");
            });
        }

        void InstallUpdate()
        {
            busy = Busy.Update;
            downloaded = 0;
            download = new Progress();
            Background(cancel => update.Install(cancel, p => Post(() => download = p)), problem =>
            {
                busy = Busy.No;
                if (problem == null) Close(); else updateNote = Say(problem, true);
            });
        }

        protected override bool Moving => busy == Busy.Update || dropping;

        protected override void Animate(float dt)
        {
            float value = download.Total > 0 ? (float)download.Sent / download.Total : 0;
            downloaded += (value - downloaded) * Math.Min(1, dt * 10);
        }

        void PickKey()
        {
            using (var dialog = new OpenFileDialog { Filter = "Google key|*.json", Title = "Google Cloud key" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { OAuthClient.Import(dialog.FileName); Reload(); }
                catch (UserError e) { note = Say(e.Message, true); }
            }
        }

        void PickFiles()
        {
            using (var dialog = new OpenFileDialog { Filter = FileKind.DialogFilter, Multiselect = true, Title = "Files to open in Google Docs" })
                if (dialog.ShowDialog(this) == DialogResult.OK) Send(dialog.FileNames);
        }

        // Uploads run in the small corner window, the same one that takes files from Explorer.
        static void Send(IEnumerable<string> files) => Process.Start(App.Exe, string.Join(" ", files.Select(f => "\"" + f + "\"")));

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            dropping = e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effect = dropping ? DragDropEffects.Copy : DragDropEffects.None;
            Wake();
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
            c.Text(App.Name, X + 32, 13.85f, 260, 14, Weight.SemiBold, Theme.Text);
            c.Text(App.Version, X + 40 + c.Width(App.Name, 14, Weight.SemiBold), 13.85f + 0.725f, 80, 13, Weight.Medium, Theme.Faint);

            Account(c, 56);
            Folder(c, 124);
            Row(c, 192, "Double-click", DefaultsText(), ("Set up", Look.Secondary, App.OpenDefaultApps));
            Recent(c, 274);

            if (Shows(note)) c.Text(note.Text, X, 484, W, 13, Weight.Medium, note.Bad ? Theme.Red : Theme.Green, Align.Center);
            c.Button("Choose files", X, 512, W, 48, Look.Primary, PickFiles, enter: true);
            Footer(c, 572);

            if (busy == Busy.Update) Updating(c);
            else if (dropping) Drop(c);
        }

        void Account(Canvas c, float y)
        {
            if (busy == Busy.SignIn) Row(c, y, "Waiting for your browser", "Pick an account and allow access", ("Cancel", Look.Secondary, Cancel));
            else if (!hasKey) Row(c, y, "No Google key", "Add client_secret….json from Google Cloud", ("Add", Look.Primary, PickKey));
            else if (!signedIn) Row(c, y, "Not signed in", "Sign in to upload files", ("Sign in", Look.Primary, SignIn));
            else Row(c, y, state.UserName ?? "Google", state.Email, ("Switch", Look.Secondary, SignIn), ("Sign out", Look.Secondary, SignOut));
        }

        void Folder(Canvas c, float y)
        {
            if (busy == Busy.ChooseFolder) Row(c, y, "Waiting for your browser", "Pick a folder on your Drive", ("Cancel", Look.Secondary, Cancel));
            else if (!signedIn) Row(c, y, "Drive folder", App.Name);
            else Row(c, y, "Drive folder", state.FolderName ?? App.Name,
                (busy == Busy.OpenFolder ? "Opening…" : "Open", Look.Secondary, OpenFolder), ("Change", Look.Secondary, ChooseFolder));
        }

        string DefaultsText() =>
            defaults == 0 ? "Files open in another app" :
            defaults == FileKind.Main.Length ? "On for Word, Excel and PowerPoint" :
            $"On for {defaults} of {FileKind.Main.Length} file types";

        // A card with a title, a line of text and buttons on the right.
        void Row(Canvas c, float y, string title, string text, params (string label, Look look, Action click)[] buttons)
        {
            const float height = 60, button = 84, gap = 8, side = 12;
            c.Box(X, y, W, height, 14, Theme.Card);
            float left = X + W - side + gap - buttons.Length * (button + gap);
            for (int i = 0; i < buttons.Length; i++)
                c.Button(buttons[i].label, left + i * (button + gap), y + side, button, height - 2 * side, buttons[i].look, buttons[i].click, 13);

            float width = left - 12 - (X + 16);
            c.Text(title, X + 16, y + 10.5f, width, 14, Weight.SemiBold, Theme.Text);
            c.Text(text, X + 16, y + 30.5f, width, 13, Weight.Medium, Theme.Subtle);
        }

        void Footer(Canvas c, float y)
        {
            Link(c, "GitHub", X, y, () => App.Open(App.Page));
            const float right = X + W;
            if (Shows(updateNote)) c.Text(updateNote.Text, X + 70, y + 6.6f, W - 70, 13, Weight.Medium, updateNote.Bad ? Theme.Red : Theme.Green, Align.Right);
            else if (checking) c.Text("Checking…", X + 70, y + 6.6f, W - 70, 13, Weight.SemiBold, Theme.Faint, Align.Right);
            else if (update != null) c.Button("Update to " + update.Version, right - 130, y, 130, 32, Look.Secondary, InstallUpdate, 13);
            else Link(c, "Check for updates", right - c.Width("Check for updates", 13, Weight.SemiBold), y, () => CheckForUpdates(quiet: false));
        }

        // x is where the text starts; the clickable area is a little wider.
        static void Link(Canvas c, string text, float x, float y, Action click) =>
            c.Button(text, x - 8, y, c.Width(text, 13, Weight.SemiBold) + 16, 32, Look.Link, click, 13);

        void Recent(Canvas c, float y)
        {
            c.Text("Recent uploads", X, y, W, 13, Weight.SemiBold, Theme.Subtle);
            var items = state.Uploads.Take(4).ToList();
            if (items.Count == 0)
            {
                c.Box(X, y + 28, W, 172, 14, Theme.Card);
                c.Text("Nothing here yet", X, y + 92, W, 14, Weight.SemiBold, Theme.Soft, Align.Center);
                c.Text("Drop a file here or double-click it in Explorer", X, y + 114, W, 13, Weight.Medium, Theme.Faint, Align.Center);
                return;
            }
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                float top = y + 26 + i * 44;
                float hover = c.Area("recent" + item.Id, X - 8, top, W + 16, 42, () => App.Open(Google.WithAccount(item.Link, state)));
                c.Box(X - 8, top, W + 16, 42, 10, Color.FromArgb((int)(15 * hover), Color.White));
                c.FileIcon(FileKind.For(item.Name), X, top + 9, 24);
                c.Text(item.Name, X + 36, top + 10.85f, 290, 14, Weight.Medium, Theme.Text);
                c.Text(Ago(item.Time), X + W - 100, top + 11.6f, 100, 13, Weight.Medium, Theme.Faint, Align.Right);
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
            c.Button("Cancel", 190, 372, 100, 32, Look.Link, Cancel, 13);
        }

        void Drop(Canvas c)
        {
            c.Cover(480, 620);
            c.Mark(204, 240, 72, (float)Math.Sin(Clock * 5) * 3f);
            c.Text("Drop to upload", X, 334, W, 20, Weight.Bold, Theme.Text, Align.Center);
        }
    }
}
