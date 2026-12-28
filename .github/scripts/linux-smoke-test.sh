#!/usr/bin/env bash

# Checks the Linux package in <dir>: that its libraries find all they need, and need no newer glibc than the floor; that
# llama.cpp's server runs; and that the window starts, on a virtual screen, and keeps running.
#
# Usage: linux-smoke-test.sh <dir>

set -euo pipefail

dir=$(cd "$1" && pwd)

# Ubuntu 24.04's. A newer runner or library would raise it, which should be a decision and not an accident.
floor=2.39
failed=0
count=0

while IFS= read -r -d '' file; do
  cmp -s -n 4 "$file" <(printf '\177ELF') || continue

  count=$((count + 1))
  name=${file#"$dir"/}

  glibc=$( (objdump -T "$file" 2> /dev/null || true) | (grep -o 'GLIBC_[0-9][0-9.]*' || true) | sed 's/GLIBC_//' | sort -uV | tail -1)

  if [ "$(printf '%s\n' "${glibc:-0}" $floor | sort -V | tail -1)" != "$floor" ]; then
    echo "::error::$name needs glibc $glibc (> $floor)"
    failed=1
  fi

  # Whisper.net loads its libraries one after the other, which ldd doesn't know. Those have a number at the end of their names.
  missing=$(ldd "$file" 2>&1 | grep 'not found' | grep -v 'whisper\.so' || true)

  if [ -n "$missing" ]; then
    echo "::error::$name: $missing"
    failed=1
  fi

  echo "$name: glibc >= ${glibc:-none}"
done < <(find "$dir" -type f -print0 | sort -z)

(( count )) || { echo "::error::No native files"; exit 1; }
(( failed == 0 )) || exit 1

"$dir/llama/llama-server" --version

# With settings and documents of its own
home=$(mktemp -d)

set +e

HOME=$home XDG_CONFIG_HOME=$home/.config LIBGL_ALWAYS_SOFTWARE=1 \
  timeout --kill-after=5 20 xvfb-run -a -s "-screen 0 1280x1024x24" "$dir/ZorkML" > "$home/output.txt" 2>&1
status=$?

set -e

cat "$home/output.txt"

# timeout's own, for a program it had to stop
if (( status != 124 && status != 137 )); then
  echo "::error::The window ended by itself (exit $status)"
  exit 1
fi

echo "::notice::The window started and kept running"
