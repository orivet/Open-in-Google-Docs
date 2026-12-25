#!/bin/bash
# Installs the app on a real Mac, signs in, uploads, updates and checks the results. Google and GitHub are mocked.
#
#   tests/macos.sh <folder for screenshots>
set -uo pipefail
shots=$1; mkdir -p "$shots"; shots=$(cd "$shots" && pwd)
root=$(cd "$(dirname "$0")/.." && pwd)
work=$(mktemp -d)
name="Open in Google Docs" installed="/Applications/Open in Google Docs.app" failed=0
export OGD_HOME="$work/home" OGD_API=http://127.0.0.1:8099 OGD_OPENLOG="$work/open.log" OGD_UPDATES=http://127.0.0.1:8099

check() { if eval "$2"; then echo "ok   $1"; else echo "FAILED: $1"; shot "failed-$((++failed))"; fi; }
shot() { screencapture -x "$shots/$1.png" 2>/dev/null || true; }
running() { pgrep -x OpenInGoogleDocs >/dev/null; }
wait_for() { for _ in $(seq 60); do eval "$1" && return 0; sleep 0.25; done; return 1; }
# Lists the buttons of the app, or presses one: elements <name>
elements() { osascript - "$name" "${1:-}" 2>&1 <<'A'
on run {app_name, wanted}
  set found to ""
  tell application "System Events" to tell process app_name
    repeat with w in (get windows)
      set all_ to entire contents of w
      repeat with e in all_
        set r to ""
        try
          set r to (role of e) as text
        end try
        if r is "AXButton" then
          try
            set id_ to (value of attribute "AXIdentifier" of e) as text
            if id_ is wanted then
              perform action "AXPress" of e
              return "pressed"
            end if
            set found to found & id_ & linefeed
          end try
        end if
      end repeat
    end repeat
  end tell
  return found
end run
A
}
buttons() { elements; }
press() { for _ in 1 2 3 4 5 6; do result=$(elements "$1"); [ "$result" = pressed ] && return; sleep 1; done; echo "no button '$1'; there are: $result"; }
# Agrees to the questions macOS asks about each file type.
confirm() { osascript 2>&1 <<'A'
repeat 10 times
  delay 1.5
  tell application "System Events"
    if exists process "CoreServicesUIAgent" then tell process "CoreServicesUIAgent"
      repeat with w in (get windows)
        set all_ to entire contents of w
        repeat with e in all_
          try
            if role of e is "AXButton" and name of e starts with "Use" then
              perform action "AXPress" of e
              exit repeat
            end if
          end try
        end repeat
      end repeat
    end tell
  end tell
end repeat
A
}
report() { echo "--- errors.log"; tail -20 "$OGD_HOME/errors.log"; echo "--- mock"; tail -40 "$work/mock.log"; ls ~/Library/Logs/DiagnosticReports 2>/dev/null; }
# Plays the browser: answers the address the app has just opened.
browser() { python3 - "$OGD_OPENLOG" "$1" <<'P'
import sys, urllib.request
from urllib.parse import parse_qs, urlparse
query = parse_qs(urlparse(open(sys.argv[1]).read().split()[-1]).query)
urllib.request.urlopen(query["redirect_uri"][0] + "/?state=" + query["state"][0] + sys.argv[2]).read()
P
}
version() { defaults read "$installed/Contents/Info" CFBundleShortVersionString 2>/dev/null; }
state() { python3 -c "import json;print(json.load(open('$OGD_HOME/state.json')).get('$1'))"; }

# --- builds: the one to install and a newer one to update to ---
export TEST=1 ARCHS=$(uname -m)
"$root/macos/build.sh" 1.0.0 "$work/old" && "$root/macos/build.sh" 9.9.9 "$work/new" || exit 1
mkdir -p "$OGD_HOME" "$work/files"
echo '{"installed":{"client_id":"cid","client_secret":"sec","token_uri":"http://127.0.0.1:8099/token"}}' > "$OGD_HOME/client.json"
echo "{\"version\":\"9.9.9\",\"sha256\":\"windows\",\"macos\":{\"sha256\":\"$(shasum -a 256 "$work/new/Open-in-Google-Docs.dmg" | cut -c1-64)\"}}" > "$work/new/latest.json"
python3 "$root/tests/mock_google.py" "$work/new" > "$work/mock.log" 2>&1 & mock=$!
trap 'kill $mock; pkill -x OpenInGoogleDocs' EXIT
wait_for 'curl -s "$OGD_API/opts" >/dev/null' || { echo "the mock server didn't start"; exit 1; }
for v in OGD_HOME OGD_API OGD_OPENLOG OGD_UPDATES; do launchctl setenv $v "${!v}"; done

# --- install ---
# As downloaded with a browser and allowed by the user in System Settings.
xattr -rw com.apple.quarantine "01c1;$(printf %x "$(date +%s)");Safari;$(uuidgen)" "$work/old/$name.app"
open "$work/old/$name.app"; wait_for running; sleep 3; shot 1-install
press Install; wait_for '[ -d "$installed" ]'; sleep 5; shot 2-main
check "macOS won't ask about the installed copy" '! xattr -r "$installed" | grep -q quarantine'
check "installed into Applications" '[ -d "$installed" ] && pgrep -f "^$installed" >/dev/null'
[ $failed = 0 ] || { buttons; report; exit 1; }

# --- sign in ---
press "Sign in"; wait_for '[ -s "$OGD_OPENLOG" ]'; sleep 1; shot 3-signing-in
browser "&code=c"; sleep 2
check "signed in" '[ "$(state email)" = alex@example.com ]'
check "only the user can read the token" '[ "$(stat -f %Lp "$OGD_HOME/token")" = 600 ]'

# --- double-click ---
press "Turn on"; sleep 2; shot 4-turning-on; confirm; sleep 1; shot 4-turned-on
check "opens Word, Excel and PowerPoint files" 'buttons | grep -q "Turn off"'
osascript -e "tell application \"$name\" to quit"; wait_for '! running'

# --- upload, started by the files alone ---
head -c 6000000 /dev/urandom > "$work/files/November report.xlsx"; for f in "Contract.docx" "Pitch deck.pptx" "QUOTA.xls" "It's 1+1 & more.csv"; do echo "$f" > "$work/files/$f"; done
curl -s "$OGD_API/opts?rate=2000000&convert=1" >/dev/null; : > "$OGD_OPENLOG"
open "$work/files/November report.xlsx"; wait_for running; sleep 2.5; shot 5-uploading
wait_for 'grep -q docs.google.com "$OGD_OPENLOG"'; sleep 0.6; shot 6-done
check "the document opened" 'grep -q "docs.google.com.*authuser=alex%40example.com" "$OGD_OPENLOG"'
check "the file arrived whole" 'grep -q "sha1 $(shasum "$work/files/November report.xlsx" | cut -c1-40)" "$work/mock.log"'
check "the app quit by itself" 'wait_for "! running"'

curl -s "$OGD_API/opts?rate=0&convert=0" >/dev/null; before=$(grep -c "  meta" "$work/mock.log")
open "$work/files/November report.xlsx"; wait_for '[ $(grep -c docs.google.com "$OGD_OPENLOG") = 2 ]'; wait_for '! running'
check "an unchanged file isn't uploaded twice" '[ $(grep -c "  meta" "$work/mock.log") = $before ]'

mkdir "$work/files/copy"; cp "$work/files/November report.xlsx" "$work/files/copy/"; curl -s "$OGD_API/opts?cut=3000000" >/dev/null
open "$work/files/copy/November report.xlsx"; wait_for 'grep -q "sha1.*November report (2)" "$work/mock.log"'
check "a dropped connection resumes, a second file gets its own name" 'grep -q "Range\|bytes [0-9]*-5999999/6000000" "$work/mock.log" && [ $(grep -c "sha1 $(shasum "$work/files/November report.xlsx" | cut -c1-40)" "$work/mock.log") = 2 ]'
wait_for '! running'

open "$work/files/Contract.docx" "$work/files/Pitch deck.pptx" "$work/files/QUOTA.xls" "$work/files/It's 1+1 & more.csv" -a "$name"; sleep 6; shot 7-failed
check "several files at once" 'grep -q "\"Contract\"" "$work/mock.log" && grep -q "\"Pitch deck\"" "$work/mock.log" && grep -qF "\"It'"'"'s 1+1 & more\"" "$work/mock.log"'
check "a failed upload stays on screen" 'running'
press Close; check "closing the list quits the app" 'wait_for "! running"'

# --- folder ---
open -a "$name"; wait_for running; sleep 4; shot 8-main
press Change; sleep 2; shot 9-choosing-folder; browser "&code=c&picked_file_ids=P2"; sleep 2; shot 10-not-a-folder
check "a file isn't accepted as a folder" '[ "$(state folderName)" = "$name" ]'
press Change; sleep 2; browser "&code=c&picked_file_ids=P1"; sleep 2
check "the folder changed" '[ "$(state folderName)" = "Work documents" ]'
echo x > "$work/files/Plan.docx"; open -a "$name" "$work/files/Plan.docx"; sleep 4; shot 11-main-after-upload
check "files go to the new folder" 'grep "\"Plan\"" "$work/mock.log" | grep -q P1'

# --- an open window rests ---
pid=$(pgrep -x OpenInGoogleDocs); cpu() { ps -o time= -p "$pid" | awk -F: '{print ($1*60+$2)*1000}'; }
sleep 4; a=$(cpu); sleep 10; b=$(cpu)
check "an open window rests: $(echo "$b - $a" | bc) ms of CPU in 10 s" '[ "$(echo "$b - $a < 200" | bc)" = 1 ]'

# --- update ---
press "Update to 9.9.9"; sleep 0.5; shot 12-updating; wait_for 'version | grep -q 9.9.9'; sleep 5; shot 13-updated
check "updated" '[ "$(version)" = 9.9.9 ]'
check "the new version is open and still signed in" 'running && buttons | grep -q "Sign out"'
check "the updated app is intact" 'codesign --verify --strict "$installed"'

press "Turn off"; confirm; shot 14-turned-off
check "files went back to another app" 'buttons | grep -q "Turn on"'
press "Sign out"; sleep 2
check "signed out" '[ ! -e "$OGD_HOME/token" ] && grep -q /revoke "$work/mock.log"'

[ $failed = 0 ] || report
exit $failed
