#!/usr/bin/env bash

# Checks the macOS disk image <dmg> as a user would install it: copies the app out of it, and checks its signature, that its
# libraries load, that llama.cpp's server runs, and that the window starts and keeps running. Saves a picture of the screen in
# <screenshot>, to look at. It can't check whether macOS lets a downloaded copy run: nothing here is quarantined.
#
# Usage: mac-dmg-smoke-test.sh <dmg> <screenshot>

set -euo pipefail

dmg=$1
screenshot=$2

temp=$(mktemp -d)

hdiutil attach "$dmg" -nobrowse -readonly -mountpoint "$temp/mount"

[ "$(readlink "$temp/mount/Applications")" = "/Applications" ] || { echo "::error::No Applications shortcut"; exit 1; }

ditto "$temp/mount/ZorkML.app" "$temp/ZorkML.app"

hdiutil detach "$temp/mount" || echo "::warning::Couldn't detach the disk image"

app="$temp/ZorkML.app"
code="$app/Contents/MacOS"

codesign --verify --deep --strict --verbose=2 "$app"
find "$app" -type f -o -type l

cat > "$temp/load.c" <<'C'
#include <dlfcn.h>
#include <stdio.h>

int main(int count, char **paths)
{
    for (int i = 1; i < count; i++)
    {
        if (!dlopen(paths[i], RTLD_NOW))
        {
            printf("::error::%s\n", dlerror());
            return 1;
        }

        printf("Loads: %s\n", paths[i]);
    }

    return 0;
}
C

cc "$temp/load.c" -o "$temp/load"

# Finder starts apps in /
cd /

# (Whisper's find each other only as Whisper.net loads them)
"$temp/load" "$code/audiocpp/libaudiocpp.dylib" "$code/libaudiodecode-capi.dylib" "$code/nfd.dylib"
"$code/llama/llama-server" --version

HOME="$temp" "$code/ZorkML" > "$temp/output.txt" 2>&1 &
pid=$!

sleep 20

if ! kill -0 $pid 2> /dev/null; then
  status=0
  wait $pid || status=$?

  cat "$temp/output.txt"
  echo "::error::The window ended by itself (exit $status)"
  exit 1
fi

screencapture -x "$screenshot" || echo "::warning::Couldn't take a screenshot"

kill $pid
wait $pid 2> /dev/null || true

cat "$temp/output.txt"

# Running it must not have changed it
codesign --verify --deep --strict "$app"

echo "::notice::The window started and kept running"
