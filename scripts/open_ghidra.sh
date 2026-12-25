#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
export JAVA_HOME="${JAVA_HOME:-$ROOT/tools/jdk}"
export MAXMEM="${MAXMEM:-6G}"
GHIDRA_HOME="${GHIDRA_HOME:-$ROOT/tools/ghidra}"
exec "$GHIDRA_HOME/ghidraRun" "$ROOT/ghidra_proj/DoW4.gpr" "$@"
