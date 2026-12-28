#!/usr/bin/env bash

# Copies the licenses and notices that come as files of their own into <out>, a folder per component. THIRD-PARTY-NOTICES.txt
# has the rest, and lists these too. Fails if one isn't there.
#
# Usage: licenses.sh <rid> <out>

set -euo pipefail

rid=$1
out=$2

# <folder> <files...>
copy()
{
  mkdir -p "$out/$1"
  cp "${@:2}" "$out/$1/"
}

# The folder of a NuGet package, in the version that was restored
package()
{
  local version

  version=$(sed -n "s:^ *\"$1/\([^\"]*\)\".*:\1:p" ZorkML.UILayout/obj/project.assets.json | head -1 | tr -d '\r')
  [ -n "$version" ] || { echo "::error::$1 isn't among the packages" >&2; return 1; }

  echo "$HOME/.nuget/packages/$(echo "$1/$version" | tr '[:upper:]' '[:lower:]')"
}

copy UILayout Dependencies/UILayout/LICENSE Dependencies/UILayout/THIRD-PARTY-NOTICES.txt

for name in AudioIOSharp AudioDsp AudioDecode; do
  dir=$(package $name)
  copy $name "$dir/LICENSE" "$dir/THIRD-PARTY-NOTICES.txt"
done

dir=$(package JackSharpCore)
copy JackSharpCore "$dir/LICENSE"

# .NET 10's newest ("dotnet", as ".NET" would be hidden on Linux)
dir=$(ls -d "$HOME/.nuget/packages/microsoft.netcore.app.runtime.$rid"/10.*/ | sort -V | tail -1)
copy dotnet "${dir}LICENSE.TXT" "${dir}THIRD-PARTY-NOTICES.TXT"

# espeak-ng is under the GPL, and built into audio.cpp's library: with its source, and what the build changes in it. audio.cpp's
# build collects them.
espeak=Dependencies/audiocpp-build/work/bin/licenses/espeak-ng
copy espeak-ng "$espeak"/*

[ -f "$out/espeak-ng/COPYING" ] && compgen -G "$out/espeak-ng/*.tar.gz" > /dev/null ||
  { echo "::error::espeak-ng's license or source isn't there"; exit 1; }

ls -R "$out"
