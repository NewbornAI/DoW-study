#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
GAME_DIR="${1:-${DOW4_DIR:-$HOME/.local/share/Steam/steamapps/common/DawnOfWar4/DawnOfWar4}}"
DOTNET="${DOTNET:-$(command -v dotnet || echo "$HOME/.dotnet/dotnet")}"

"$DOTNET" run --project "$ROOT/scripts/il2cpp-dump/il2cpp-dump.csproj" -c Release -p:DOW4_DIR="$GAME_DIR" -- "$GAME_DIR" "$ROOT/data"

python3 - "$ROOT/data/symbols.json" "$ROOT/data/symbols.tsv" << 'EOF'
import json, sys
with open(sys.argv[1], encoding="utf-8") as f:
    d = json.load(f)
with open(sys.argv[2], "w", encoding="utf-8") as out:
    for m in d["methods"]:
        out.write(f"{m['va']}\t{m['name']}\t{m['image']}\t{m['sig']}\n")
print(f"Wrote {len(d['methods'])} symbols to {sys.argv[2]}")
EOF
