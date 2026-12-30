# Open in Google Docs

Double-click a Word, Excel or PowerPoint file on Windows or macOS, and a couple of seconds later it's open in Google Docs, Sheets or Slides. No need to open Google Drive first.

<img src="docs/main.png" width="360" alt="App window with the Google account, the Drive folder and recent uploads">

## Install

### Windows

1. Download `Open-in-Google-Docs-Setup.exe` from [Releases](../../releases/latest).
2. Run it and click **Install**. It doesn't need administrator rights.
3. Sign in to Google, then pick the app for your file types in the Windows settings that open.

The app isn't code-signed, so Windows may show a SmartScreen warning. Click **More info**, then **Run anyway**.

Requires Windows 10 or 11.

### macOS

1. Download `Open-in-Google-Docs.dmg` from [Releases](../../releases/latest) and open it.
2. Double-click the app. macOS refuses to open it because it isn't notarized by Apple: click **Done**.
3. Go to **System Settings → Privacy & Security**, scroll down to the message about the app and click **Open Anyway**. This is needed only once.
4. Click **Install**, sign in to Google, then click **Turn on** next to **Double-click** and confirm each file type.

Requires macOS 13 or later, on Apple silicon or Intel.

## How it works

<img src="docs/upload.png" width="400" alt="Upload window with a progress bar">

- The file goes to the `Open in Google Docs` folder on your Drive and becomes a Google spreadsheet, document or presentation.
- The original file on your computer doesn't change, and edits made in Google don't come back to it.
- A file that hasn't changed isn't uploaded twice: you get the document that's already there.
- To use another folder on your Drive, click **Change** in the app window.
- You can also drop files on the app window, its shortcut or its Dock icon, several at a time.
- If the connection drops, the upload picks up where it stopped.
- The app updates itself: when a new release is out, the app window offers to install it.

Formats: `xlsx`, `xls`, `ods`, `csv`, `docx`, `doc`, `odt`, `rtf`, `pptx`, `ppt`, `odp`.

## Google access

The app only sees Drive files it created itself and a folder you pick for it (the `drive.file` scope). It has no server: files go straight from your computer to Google. It also asks GitHub whether there is a newer release. See the [privacy policy](PRIVACY.md).

## Uninstall

- **Windows:** remove it in **Installed apps**. That also revokes its Google access.
- **macOS:** click **Sign out** in the app, then move it from Applications to the Trash.

Your documents stay on Drive.

## Build

```
dotnet build windows -c Release -o out   # Windows
macos/build.sh 1.0.0 out                 # macOS, needs the Xcode command line tools
```

A build of your own needs its own Google OAuth client of the Desktop app type; the app asks for the JSON on first run. Builds in Releases already include one.

GitHub Actions publishes a release for every `v*` tag, taking the client from the `OAUTH_CLIENT` secret.

---

[MIT License](LICENSE). Not affiliated with Google. The [Inter](https://rsms.me/inter/) font is licensed under the [OFL](fonts/OFL.txt).
