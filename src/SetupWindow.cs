using System;
using System.Drawing;
using System.Windows.Forms;

namespace OpenInGoogleDocs
{
    class SetupWindow : Window
    {
        enum Step { Ready, Installing, NeedKey, SignIn, Waiting, Defaults, Failed }

        Step step = Step.Ready;
        float stepTime, shown;
        double target;
        string status = "", error;
        readonly bool installed = App.IsInstalled, update;

        // update: started by the app itself, so it installs right away and brings the app back.
        public SetupWindow(bool update = false) : base(440, 460)
        {
            this.update = update;
            if (update) Shown += (_, __) => Install();
        }

        void Go(Step next) { step = next; stepTime = 0; }

        protected override bool Moving => step == Step.Installing || step == Step.Waiting || stepTime < 1;

        protected override void Animate(float dt)
        {
            stepTime += dt;
            shown += ((float)target - shown) * Math.Min(1, dt * 9);
        }

        void Install()
        {
            Go(Step.Installing);
            target = 0; shown = 0;
            Background(_ => Setup.Install((text, value) => Post(() => { status = text; target = value; })), problem =>
            {
                if (problem != null) { error = problem; Go(Step.Failed); return; }
                if (!update) { AfterInstall(); return; }
                App.Open(App.InstalledExe);
                Close();
            });
        }

        void AfterInstall()
        {
            if (!OAuthClient.Exists) Go(Step.NeedKey);
            else Go(Google.SignedIn ? Step.Defaults : Step.SignIn);
        }

        void PickKey()
        {
            using (var dialog = new OpenFileDialog { Filter = "Google key|*.json", Title = "Google Cloud key" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { OAuthClient.Import(dialog.FileName); error = null; AfterInstall(); }
                catch (UserError e) { error = e.Message; }
            }
        }

        void SignIn()
        {
            Go(Step.Waiting);
            error = null;
            Background(cancel => new Google(cancel).SignIn(), problem =>
            {
                error = problem;
                Go(problem == null ? Step.Defaults : Step.SignIn);
                Activate();
            });
        }

        void Finish(bool defaults)
        {
            if (defaults) App.OpenDefaultApps();
            Close();
        }

        protected override void Render(Canvas c)
        {
            const float x = 32, w = 376, button = 348;
            switch (step)
            {
                case Step.Ready:
                    c.Mark(184, 92, 72);
                    Heading(c, App.Name, "Open Word, Excel and PowerPoint files straight in Google Docs");
                    c.Button(installed ? "Update" : "Install", x, button, w, 48, Look.Primary, Install, enter: true);
                    break;

                case Step.Installing:
                    c.Mark(184, 92, 72, (float)Math.Sin(Clock * 5) * 3f);
                    Heading(c, installed ? "Updating" : "Installing", null);
                    c.Bar(x, 300, w, 6, shown, Clock);
                    c.Text(status, x, 318, 300, 13, Weight.Medium, Theme.Subtle);
                    c.Text((int)Math.Round(shown * 100) + "%", x, 318, w, 13, Weight.Medium, Theme.Subtle, Align.Right);
                    break;

                case Step.NeedKey:
                    c.Mark(184, 92, 72);
                    Heading(c, "Google key needed", error ?? "Choose the client_secret….json file you downloaded from Google Cloud", error != null);
                    c.Button("Choose file", x, button, w, 48, Look.Primary, PickKey, enter: true);
                    c.Button("Later", x, button + 56, w, 32, Look.Link, Close, 13);
                    break;

                case Step.SignIn:
                    c.Check(220, 128, 34, stepTime * 2.5f);
                    Heading(c, "Installed", error ?? "Now sign in to Google. Files will go to that account's Drive", error != null);
                    c.Button("Continue with Google", x, button, w, 48, Look.Primary, SignIn, enter: true);
                    c.Button("Later", x, button + 56, w, 32, Look.Link, () => Go(Step.Defaults), 13);
                    break;

                case Step.Waiting:
                    c.Spinner(220, 128, 26, Clock);
                    Heading(c, "Waiting for your browser", "Pick an account and allow access. The app only sees files it uploaded itself");
                    c.Button("Cancel", x, button, w, 48, Look.Secondary, () => { Work.Cancel(); Go(Step.SignIn); });
                    c.Button("Open the page again", x, button + 56, w, 32, Look.Link, SignIn, 13);
                    break;

                case Step.Defaults:
                    c.Check(220, 128, 34, stepTime * 2.5f);
                    if (Setup.DefaultCount() == FileKind.Main.Length)
                    {
                        Heading(c, "All set", "Double-click a Word, Excel or PowerPoint file and it opens in Google Docs");
                        c.Button("Finish", x, button, w, 48, Look.Primary, () => Finish(false), enter: true);
                        break;
                    }
                    Heading(c, "All set", "Windows leaves the last step to you: in the settings that open next, pick " + App.Name + " for your file types");
                    c.Button("Finish", x, button, w, 48, Look.Primary, () => Finish(true), enter: true);
                    c.Button("Keep my current default apps", x, button + 56, w, 32, Look.Link, () => Finish(false), 13);
                    break;

                case Step.Failed:
                    c.Cross(220, 128, 34, Theme.Red, Theme.Background);
                    Heading(c, "Something went wrong", error, true);
                    c.Button("Try again", x, button, w, 48, Look.Primary, Install, enter: true);
                    break;
            }
        }

        internal static void Heading(Canvas c, string title, string text, bool bad = false)
        {
            c.Text(title, 32, 190, 376, 24, Weight.Bold, Theme.Text, Align.Center);
            if (text != null) c.Text(text, 48, 234, 344, 14.5f, Weight.Medium, bad ? Theme.Red : Theme.Subtle, Align.Center, 4);
        }
    }

    class UninstallWindow : Window
    {
        enum Step { Ask, Working, Done, Failed }

        Step step = Step.Ask;
        float stepTime, shown;
        double target;
        string status = "", error;

        public UninstallWindow() : base(440, 460) { }

        protected override bool Moving => step == Step.Working || stepTime < 1;

        protected override void Animate(float dt)
        {
            stepTime += dt;
            shown += ((float)target - shown) * Math.Min(1, dt * 9);
        }

        void Uninstall()
        {
            step = Step.Working;
            target = 0; shown = 0;
            Background(_ => Setup.Uninstall((text, value) => Post(() => { status = text; target = value; })), problem =>
            {
                error = problem; stepTime = 0;
                step = problem == null ? Step.Done : Step.Failed;
            });
        }

        protected override void Render(Canvas c)
        {
            const float x = 32, w = 376, button = 348;
            switch (step)
            {
                case Step.Ask:
                    c.Mark(184, 92, 72);
                    SetupWindow.Heading(c, "Uninstall the app?", "Your uploaded documents stay on Google Drive");
                    c.Button("Uninstall", x, button, w, 48, Look.Primary, Uninstall);
                    c.Button("Cancel", x, button + 56, w, 32, Look.Link, Close, 13);
                    break;
                case Step.Working:
                    c.Mark(184, 92, 72);
                    SetupWindow.Heading(c, "Uninstalling", null);
                    c.Bar(x, 300, w, 6, shown, Clock);
                    c.Text(status, x, 318, w, 13, Weight.Medium, Theme.Subtle);
                    break;
                case Step.Done:
                    c.Check(220, 128, 34, stepTime * 2.5f);
                    SetupWindow.Heading(c, "Uninstalled", "Google access is revoked. Your documents are still on Drive");
                    c.Button("Close", x, button, w, 48, Look.Primary, Close, enter: true);
                    break;
                case Step.Failed:
                    c.Cross(220, 128, 34, Theme.Red, Theme.Background);
                    SetupWindow.Heading(c, "Something went wrong", error, true);
                    c.Button("Try again", x, button, w, 48, Look.Primary, Uninstall, enter: true);
                    break;
            }
        }
    }
}
