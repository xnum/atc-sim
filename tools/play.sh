#!/bin/bash
# 文字試玩（README「文字試玩」）：tools/play.sh --session <存檔> new light 1、tools/play.sh --session <存檔> "CAL101 A030" "wait 30"
# 程式改過才重新編譯，其餘直接執行。
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
dll="$root/src/Play/bin/Release/net11.0/atc-play.dll"
if [[ ! -f "$dll" ]] || [[ -n "$(find "$root/src/Sim" "$root/src/Play" "$root/data" \( -name '*.cs' -o -name '*.json' -o -name '*.md' -o -name '*.csproj' \) -newer "$dll" -not -path '*/bin/*' -not -path '*/obj/*' -print -quit)" ]]; then
  dotnet build -c Release "$root/src/Play/Play.csproj" >/dev/null || { echo "編譯失敗：dotnet build -c Release src/Play/Play.csproj 看原因" >&2; exit 1; }
fi
exec dotnet "$dll" "$@"
