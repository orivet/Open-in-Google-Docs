#!/bin/bash
# Builds the macOS app and its disk image.
#
#   macos/build.sh <version> <output folder> [client.json]
#
# With client.json the app carries the OAuth client and doesn't ask for it.
# ARCHS picks the processors, both by default.
# TEST=1 makes a build that takes its Google and GitHub addresses from the environment.
set -euo pipefail
version=$1 out=$2 client=${3:-}
root=$(cd "$(dirname "$0")/.." && pwd)

rm -rf "$out"; mkdir -p "$out"; out=$(cd "$out" && pwd)
app="$out/Open in Google Docs.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
archs=${ARCHS:-arm64 x86_64}
for arch in $archs; do
  swiftc -O -swift-version 5 ${TEST:+-D TEST} -target "$arch-apple-macos13.0" "$root"/macos/Sources/*.swift -o "$out/$arch"
done
(cd "$out" && lipo -create $archs -output "$app/Contents/MacOS/OpenInGoogleDocs" && rm $archs)

sed "s/VERSION/$version/" "$root/macos/Info.plist" > "$app/Contents/Info.plist"
cp "$root"/macos/Resources/*.icns "$root"/fonts/*.ttf "$root/fonts/OFL.txt" "$root/LICENSE" "$app/Contents/Resources/"
[ -z "$client" ] || cp "$client" "$app/Contents/Resources/client.json"

# Ad-hoc signature: Apple silicon doesn't run unsigned code. It names no developer, so Gatekeeper still asks the user.
codesign --force --sign - "$app"
codesign --verify --strict "$app"

image=$(mktemp -d)
cp -R "$app" "$image/"
ln -s /Applications "$image/Applications"
hdiutil create -quiet -volname "Open in Google Docs" -srcfolder "$image" -format UDZO -ov "$out/Open-in-Google-Docs.dmg"
rm -rf "$image"
