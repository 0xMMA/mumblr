#!/usr/bin/env bash
# Makes the pictures and clips in docs/assets again, after the window has changed.
#
#   tools/demo/record.sh           # play the recorded answer back
#   tools/demo/record.sh sample    # ask Claude for a new one first: one call, on your subscription
#
# The window is the real one, drawn without a display. Played are the microphone, ElevenLabs and Claude, whose
# answer in sample/ is what /prompt really returned for sample/dictation.txt. The frame around the window and
# the terminal beside it are drawn. Needs Linux or WSL, the .NET SDK, python3 with venv, and the DejaVu fonts.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

if [ "${1:-}" = sample ]; then
  dotnet run -c Release --project "$here" -- sample "$here/sample"
fi

venv="$here/obj/venv"
if ! "$venv/bin/python" -c 'import PIL' 2>/dev/null; then
  python3 -m venv --clear "$venv"
  "$venv/bin/pip" install --quiet pillow==13.0.0
fi

dotnet run -c Release --project "$here" -- pictures "$here/sample" "$work"
"$venv/bin/python" "$here/encode.py" "$work" "$here/../../docs/assets"
echo "Look at docs/assets before you commit."
