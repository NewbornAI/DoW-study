#!/usr/bin/env python3
"""Quick CLI for searching Dawn of War IV IL2CPP symbols and decompiling methods via Ghidra."""

import argparse
import os
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DATA_DIR = ROOT / "data"
SYMBOLS_TSV = DATA_DIR / "symbols.tsv"
DUMP_CS = DATA_DIR / "dump.cs"
GHIDRA_HOME = Path(os.environ.get("GHIDRA_HOME", str(ROOT / "tools" / "ghidra")))
GHIDRA_HEADLESS = GHIDRA_HOME / "support" / "analyzeHeadless"
GHIDRA_SCRIPTS = ROOT / "scripts" / "ghidra_scripts"
GHIDRA_PROJ = ROOT / "ghidra_proj"
JDK_HOME = Path(os.environ.get("JAVA_HOME", str(ROOT / "tools" / "jdk")))


def load_symbols(query: str, image: str | None = None, limit: int = 50):
    rx = re.compile(query, re.IGNORECASE)
    img_rx = re.compile(image, re.IGNORECASE) if image else None
    matches = []
    with open(SYMBOLS_TSV, "r", encoding="utf-8") as f:
        for line in f:
            parts = line.rstrip("\n").split("\t")
            if len(parts) < 4:
                continue
            va, name, img, sig = parts[0], parts[1], parts[2], parts[3]
            if img_rx and not img_rx.search(img):
                continue
            if rx.search(name) or rx.search(sig):
                matches.append((va, name, img, sig))
                if len(matches) >= limit:
                    break
    return matches


def cmd_search(args):
    matches = load_symbols(args.query, args.image, args.limit)
    for va, name, img, sig in matches:
        print(f"{va}  [{img}]  {name}")
        if args.sig:
            print(f"    {sig}")
    print(f"\n({len(matches)} match(es), limit={args.limit})", file=sys.stderr)


def cmd_class(args):
    pattern = re.compile(rf"\b(class|struct|enum|interface)\s+[^\s:{{]*{re.escape(args.name)}[^\s:{{]*")
    found = 0
    with open(DUMP_CS, "r", encoding="utf-8") as f:
        in_block = False
        for line in f:
            if not in_block:
                if pattern.search(line):
                    in_block = True
                    found += 1
                    sys.stdout.write(line)
            else:
                sys.stdout.write(line)
                if line.startswith("}"):
                    in_block = False
                    print()
                    if found >= args.limit:
                        break
    if found == 0:
        print(f"No type matching '{args.name}' found in {DUMP_CS}", file=sys.stderr)
        sys.exit(1)


def cmd_method(args):
    vas = []
    for target in args.targets:
        if re.fullmatch(r"0x[0-9a-fA-F]+", target):
            vas.append(target)
        else:
            matches = load_symbols(target, args.image, limit=args.max_matches)
            if not matches:
                print(f"No method matching '{target}'", file=sys.stderr)
                sys.exit(1)
            for va, name, img, sig in matches:
                print(f"// Resolved {target} -> {va} {name} [{img}]", file=sys.stderr)
                vas.append(va)

    env = os.environ.copy()
    env["JAVA_HOME"] = str(JDK_HOME)
    env["MAXMEM"] = args.maxmem

    cmd = [
        str(GHIDRA_HEADLESS),
        str(GHIDRA_PROJ),
        "DoW4",
        "-process", "GameAssembly.dll",
        "-noanalysis",
        "-readOnly",
        "-scriptPath", str(GHIDRA_SCRIPTS),
        "-postScript", "DecompileByAddress.java",
        *vas,
    ]
    proc = subprocess.run(cmd, env=env, capture_output=True, text=True)
    if proc.returncode != 0:
        sys.stderr.write(proc.stderr)
        sys.stderr.write(proc.stdout)
        sys.exit(proc.returncode)

    # Filter Ghidra headless log lines and print only DecompileByAddress output
    printing = False
    for line in proc.stdout.splitlines():
        if "INFO  DecompileByAddress.java>" in line:
            text = line.split("INFO  DecompileByAddress.java>", 1)[1]
            if text.startswith(" "):
                text = text[1:]
            print(text)
            printing = True
        elif printing and line.startswith("INFO  ") and "HeadlessAnalyzer" in line:
            printing = False
        elif printing and not re.match(r"^(INFO|WARN|ERROR)\s+", line):
            print(line)


def main():
    p = argparse.ArgumentParser(description="Dawn of War IV IL2CPP study helper")
    sub = p.add_subparsers(dest="cmd", required=True)

    ps = sub.add_parser("search", help="Search methods by regex")
    ps.add_argument("query")
    ps.add_argument("--image", help="Filter by assembly name regex (e.g. BattleLib)")
    ps.add_argument("--limit", type=int, default=50)
    ps.add_argument("--sig", action="store_true", help="Show full C# signature")
    ps.set_defaults(func=cmd_search)

    pc = sub.add_parser("class", help="Show class/struct fields & methods from dump.cs")
    pc.add_argument("name")
    pc.add_argument("--limit", type=int, default=3)
    pc.set_defaults(func=cmd_class)

    pm = sub.add_parser("method", help="Decompile one or more methods (by hex VA or regex)")
    pm.add_argument("targets", nargs="+", help="Hex VA (0x18...) or symbol regex")
    pm.add_argument("--image", help="Filter regex lookups by assembly name")
    pm.add_argument("--max-matches", type=int, default=3)
    pm.add_argument("--maxmem", default="4G")
    pm.set_defaults(func=cmd_method)

    args = p.parse_args()
    args.func(args)


if __name__ == "__main__":
    main()
