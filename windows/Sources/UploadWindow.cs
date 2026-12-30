using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace OpenInGoogleDocs
{
    // The corner window: a queue of files with progress. One for all launches.
    class UploadWindow : Window
    {
        const float FullWidth = 400, X = 20, W = 360;

        class Failure { public string Path, Reason; }

        readonly Queue<string> queue = new Queue<string>();
        readonly List<Failure> failures = new List<Failure>();
        string current;
        int started, total;
        Progress progress = new Progress();
        float shown, speed, doneAt = -1;
        long lastSent;
        float lastTime;

        UploadWindow(IEnumerable<string> files) : base(FullWidth, 116, toast: true) { Add(files); }

        // ---------- single instance ----------

        public static void Open(string[] args) => SingleInstance.Run(args.Select(Path.GetFullPath).ToArray(), (files, listen) =>
        {
            var window = new UploadWindow(files);
            listen(window.Take);
            Application.Run(window);
        });

        // Files from later launches. false: this window is closing, let them open a new one.
        bool Take(string[] files)
        {
            bool taken = false;
            try
            {
                Invoke((Action)(() =>
                {
                    if (closing) return;
                    taken = true;
                    Add(files);
                    if (started > 0 && current == null) Next(); // before the first start OnShown picks up the queue
                }));
            }
            catch (InvalidOperationException) { } // the window isn't created yet or is already closed
            return taken;
        }

        bool closing;
        protected override void OnFormClosing(FormClosingEventArgs e) { base.OnFormClosing(e); closing = true; }

        // ---------- queue ----------

        void Add(IEnumerable<string> files)
        {
            foreach (var file in files) { queue.Enqueue(file); total++; }
            doneAt = -1;
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); Next(); }

        void Next()
        {
            if (queue.Count == 0)
            {
                current = null;
                doneAt = Clock;
                if (failures.Count > 0) SetHeight(108 + Math.Min(failures.Count, 3) * 52 + (failures.Count > 3 ? 30 : 0));
                return;
            }
            SetHeight(116);
            current = queue.Dequeue();
            started++;
            progress = new Progress();
            shown = speed = 0; lastSent = 0; lastTime = Clock;
            var path = current;
            string link = null;
            Background(cancel => link = new Google(cancel, p => Post(() => progress = p)).UploadFile(path), problem =>
            {
                if (problem == null) App.Open(link);
                else failures.Add(new Failure { Path = path, Reason = problem });
                Next();
            });
        }

        void Retry()
        {
            var again = failures.Select(f => f.Path).ToList();
            failures.Clear();
            started = total = 0;
            Add(again);
            Next();
        }

        void Skip()
        {
            Work?.Cancel();
            if (queue.Count == 0 && failures.Count == 0) Close();
            else Next();
        }

        protected override bool Moving => current != null || failures.Count == 0;

        protected override void Animate(float dt)
        {
            float value = progress.Total > 0 ? (float)progress.Sent / progress.Total : 0;
            shown += (value - shown) * Math.Min(1, dt * 10);
            if (progress.Stage == Stage.Uploading && Clock - lastTime > 0.4f)
            {
                float now = (progress.Sent - lastSent) / (Clock - lastTime);
                speed = speed == 0 ? now : speed * 0.6f + now * 0.4f;
                lastSent = progress.Sent; lastTime = Clock;
            }
            if (doneAt >= 0 && failures.Count == 0 && Clock - doneAt > 1.6f) Close();
        }

        // ---------- view ----------

        protected override void Render(Canvas c)
        {
            if (current != null) Working(c);
            else if (failures.Count > 0) Failed(c);
            else
            {
                c.Check(X + 20, 58, 20, (Clock - doneAt) * 2.5f);
                c.Text(total > 1 ? $"{total} files done" : "Done", X + 56, 35, 280, 15, Weight.SemiBold, Theme.Text);
                c.Text("Opening in your browser", X + 56, 58, 280, 13, Weight.Medium, Theme.Subtle);
            }
        }

        void Working(Canvas c)
        {
            c.FileIcon(FileKind.For(current), X, 19, 32);
            c.Text(Path.GetFileName(current), X + 44, 16, W - 80, 14.5f, Weight.SemiBold, Theme.Text);
            c.Text(Title(), X + 44, 37, W - 80, 13, Weight.Medium, Theme.Subtle);
            Dismiss(c, Skip);

            bool measured = progress.Stage == Stage.Uploading;
            c.Bar(X, 68, W, 6, measured ? shown : -1, Clock);
            c.Text(Detail(), X, 82, W, 12.5f, Weight.Medium, Theme.Faint);
            if (measured) c.Text((int)Math.Round(shown * 100) + "%", X, 82, W, 12.5f, Weight.SemiBold, Theme.Soft, Align.Right);
        }

        string Title()
        {
            var many = total > 1 ? $"{started} of {total} · " : "";
            switch (progress.Stage)
            {
                case Stage.WaitingForSignIn: return "Sign in to Google in your browser";
                case Stage.Uploading: return many + "Uploading to Drive";
                case Stage.Converting: return many + "Google is converting";
                default: return many + "Connecting";
            }
        }

        string Detail()
        {
            if (progress.Stage == Stage.WaitingForSignIn) return "The upload continues once you're signed in";
            if (progress.Stage == Stage.Converting) return Bytes(progress.Total) + " uploaded";
            if (progress.Stage != Stage.Uploading) return "";
            var text = Bytes(progress.Sent) + " of " + Bytes(progress.Total);
            if (speed > 0) text += " · " + Bytes((long)speed) + "/s";
            float left = speed > 0 ? (progress.Total - progress.Sent) / speed : 0;
            return left > 3 ? text + " · " + (left < 60 ? (int)left + " s" : (int)Math.Ceiling(left / 60) + " min") + " left" : text;
        }

        static string Bytes(long bytes) =>
            bytes < 1024 * 1024 ? Math.Max(1, bytes / 1024) + " KB" : (bytes / 1048576.0).ToString(bytes < 104857600 ? "0.0" : "0") + " MB";

        void Failed(Canvas c)
        {
            c.Text(total == 1 ? "Upload failed" : $"{failures.Count} of {total} uploads failed", X, 16, W - 40, 15, Weight.SemiBold, Theme.Text);
            Dismiss(c, Close);
            float y = 48;
            foreach (var failure in failures.Take(3))
            {
                c.FileIcon(FileKind.For(failure.Path), X, y + 3, 28);
                c.Text(Path.GetFileName(failure.Path), X + 40, y, W - 40, 13.5f, Weight.SemiBold, Theme.Soft);
                c.Text(failure.Reason, X + 40, y + 20, W - 40, 12.5f, Weight.Medium, Theme.Red);
                y += 52;
            }
            if (failures.Count > 3) { c.Text($"and {failures.Count - 3} more", X + 40, y, W, 12.5f, Weight.Medium, Theme.Faint); y += 30; }
            c.Button("Try again", X, y, 176, 40, Look.Primary, Retry, 14);
            c.Button("Close", X + 184, y, 176, 40, Look.Secondary, Close, 14);
        }

        void Dismiss(Canvas c, Action click)
        {
            float x = FullWidth - 44, h = c.Area("dismiss", x, 12, 32, 32, click);
            c.Box(x, 12, 32, 32, 10, Color.FromArgb((int)(24 * h), Color.White));
            var color = Theme.Mix(Theme.Subtle, Theme.Text, h);
            c.Line(color, 1.6f, (x + 11.5f, 23.5f), (x + 20.5f, 32.5f));
            c.Line(color, 1.6f, (x + 20.5f, 23.5f), (x + 11.5f, 32.5f));
        }
    }
}
