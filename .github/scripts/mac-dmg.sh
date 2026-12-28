#!/usr/bin/env bash

# Makes the macOS disk image from the assembled package in <dir>: ZorkML.app, and a shortcut to Applications to drag it to.
# The programs and libraries are in Contents/MacOS, laid out as in <dir>, as they look for each other there. Everything there
# has to be signed code, so other files are in Contents/Resources, with a link where they're looked for.
#
# The app is signed ad hoc: that seals it, so that macOS doesn't call the download damaged, but isn't a Developer ID, so macOS
# still asks the user to approve it the first time.
#
# Usage: mac-dmg.sh <dir> <version> <dmg>

set -euo pipefail

dir=$1
version=$2
dmg=$3

root=$(mktemp -d)
app="$root/ZorkML.app"
code="$app/Contents/MacOS"
resources="$app/Contents/Resources"

mkdir -p "$code" "$resources"

cp -R "$dir/." "$code/"

# What's only for reading
cp ZorkML.UILayout/Icon.icns "$resources/"
mv "$code/LICENSE" "$code/THIRD-PARTY-NOTICES.txt" "$code/README.txt" "$code/licenses" "$resources/"

mkdir -p "$resources/licenses/llama.cpp"
mv "$code"/llama/LICENSE* "$resources/licenses/llama.cpp/"

# What the programs need, but isn't code
while IFS= read -r -d '' file; do
  if file -b "$file" | grep -q 'Mach-O'; then continue; fi

  name=${file#"$code"/}
  up=$(dirname "$name" | sed -e 's:^\.$::' -e 's:[^/][^/]*:..:g')

  echo "In Resources: $name"

  mkdir -p "$resources/$(dirname "$name")"
  mv "$file" "$resources/$name"
  ln -s "${up:+$up/}../Resources/$name" "$file"
  [ -e "$file" ] || { echo "::error::Broken link for $name"; exit 1; }
done < <(find "$code" -type f -print0)

# macOS 15 is the oldest that Whisper.net's libraries are for
cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>CFBundleIdentifier</key>
	<string>org.nostatic.zorkml</string>
	<key>CFBundleName</key>
	<string>ZorkML</string>
	<key>CFBundleDisplayName</key>
	<string>ZorkML</string>
	<key>CFBundleExecutable</key>
	<string>ZorkML</string>
	<key>CFBundleIconFile</key>
	<string>Icon</string>
	<key>CFBundlePackageType</key>
	<string>APPL</string>
	<key>CFBundleInfoDictionaryVersion</key>
	<string>6.0</string>
	<key>CFBundleShortVersionString</key>
	<string>${version%%-*}</string>
	<key>CFBundleVersion</key>
	<string>${version%%-*}</string>
	<key>LSMinimumSystemVersion</key>
	<string>15.0</string>
	<key>LSApplicationCategoryType</key>
	<string>public.app-category.adventure-games</string>
	<key>NSHighResolutionCapable</key>
	<true/>
	<key>NSMicrophoneUsageDescription</key>
	<string>ZorkML listens to what you say when you turn on the microphone, to play by voice.</string>
	<key>NSDocumentsFolderUsageDescription</key>
	<string>ZorkML keeps your games, transcripts and downloaded models in a ZorkML folder in Documents.</string>
</dict>
</plist>
PLIST

plutil -lint "$app/Contents/Info.plist"

# From the inside out: what the app holds, then the app itself (with its main program)
while IFS= read -r -d '' file; do
  [ "$file" != "$code/ZorkML" ] || continue

  codesign --verify "$file" 2> /dev/null || codesign --force --sign - "$file"
done < <(find "$code" -type f -print0)

codesign --force --sign - "$app"
codesign --verify --deep --strict --verbose=2 "$app"

ln -s /Applications "$root/Applications"

# hdiutil sometimes fails with "Resource busy" on build servers: try again
for attempt in 1 2 3 4 5; do
  if hdiutil create -volname "ZorkML" -srcfolder "$root" -fs HFS+ -format UDZO -ov "$dmg"; then
    ls -l "$dmg"
    exit 0
  fi

  echo "hdiutil failed (attempt $attempt)"
  sleep 5
done

echo "::error::Couldn't make $dmg"
exit 1
