#!/usr/bin/env bash

# Puts what goes in ZorkML's package for <rid> (win-x64, linux-x64 or osx-arm64) in <out>: the window, as a single program with
# .NET in it, the native parts, README.txt and the licenses. Fails if a native part isn't there: ZorkML builds without them.
#
# Usage: publish.sh <rid> <out>

set -euo pipefail

rid=$1
out=$2

scripts=$(cd "$(dirname "$0")" && pwd)

mkdir -p "$out"

dotnet publish ZorkML.UILayout/ZorkML.UILayout.csproj -c Release -r "$rid" -p:NativePlatform="$rid" -p:DebugType=None -o "$out"

case $rid in
  win-*) exe=.exe; prefix=; library=dll; whisper=$rid ;;
  osx-*) exe=; prefix=lib; library=dylib; whisper=macos-${rid#osx-} ;;
  *)     exe=; prefix=lib; library=so; whisper=$rid ;;
esac

mv "$out/ZorkML.UILayout$exe" "$out/ZorkML$exe"
rm -f "$out/ZLR.VM.xml"

# Whisper's, for a Mac's graphics card
[[ $rid == osx-* ]] || rm -f "$out/ggml-metal.metal"

missing=0

need()
{
  compgen -G "$out/$1" > /dev/null || { echo "::error::Missing in the package: $1"; missing=1; }
}

need "ZorkML$exe"
need "llama/llama-server$exe"
need "audiocpp/${prefix}audiocpp.$library*"
need "espeak-ng-data.bin"
need "runtimes/$whisper/${prefix}whisper.$library"
need "${prefix}audiodecode-capi.$library"
need "${prefix}audiodsp-capi.$library"
need "nfd.$library"

(( missing == 0 )) || exit 1

[ -n "$exe" ] || chmod +x "$out/ZorkML" "$out/llama/llama-server"

cp LICENSE THIRD-PARTY-NOTICES.txt dist/README.txt "$out/"
bash "$scripts/licenses.sh" "$rid" "$out/licenses"
