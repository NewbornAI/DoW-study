# DoW-study

*Unofficial notes on how Dawn of War IV works under the hood, for modders and curious players.*

How does the retreat path get chosen? Does a second builder help? What does Very Hard actually give the AI? These notes answer questions like that by looking at the game's code and settings, and point modders to the exact classes and methods involved.

A few examples:

- **A second builder adds nothing.** Only one builder counts per structure. ([curiosities](notes/curiosities.md))
- **Capturing with more squads isn't faster.** The game uses the fastest squad present and ignores the rest. ([map and economy](notes/map-and-economy-mechanics.md))
- **Armor and invulnerability saves don't stack.** Each hit uses whichever is better. ([hidden bonuses](notes/hidden-bonuses.md))
- **Hard AI gets no income bonus; Very Hard does.** Up to +85% Requisition and Power. ([config values](notes/game-config-values.md))
- **Shift + Select All picks units across the whole map.** Without Shift, it only picks those on screen. ([controls](notes/controls.md))

## The notes

Every note opens with a short summary, so you can stop there or read on for the details.

**Playing the game**

| Note | What it covers |
|---|---|
| [Controls](notes/controls.md) | Selection, hotkeys, control groups, camera, and which orders can be queued with Shift |
| [Combat math and hidden bonuses](notes/hidden-bonuses.md) | Armor, saves, accuracy, cover, melee, and which mechanics don't exist |
| [Faction mechanics](notes/faction-mechanics.md) | Space Marines, Orks, Necrons and Adeptus Mechanicus |
| [Map and economy](notes/map-and-economy-mechanics.md) | Capturing, victory points, reinforcing, veterancy, and income tax |
| [Curiosities](notes/curiosities.md) | Repairs, refunds, upkeep, vision, and other surprises |

**Skirmish AI**

| Note | What it covers |
|---|---|
| [How the AI works](notes/ai.md) | Planning, difficulty levels, and what it can see through fog of war |
| [AI by faction](notes/ai-factions-and-counters.md) | What each faction's AI does, and why it doesn't build counters |
| [Improving the AI](notes/ai-improvements.md) | Its weak spots, and where a mod could hook in |

**Engine and modding**

| Note | What it covers |
|---|---|
| [Pathfinding](notes/pathfinding.md) | Navigation, steering, avoidance and formations |
| [Retreat pathing](notes/retreat-pathing.md) | Why squads retreat through enemies, and a possible fix |
| [Performance overview](notes/performance.md) | What slows down late-game battles |
| [Performance deep dive](notes/performance-deep.md) | The specific bottlenecks, ranked |
| [Performance mod design](notes/perf-mod-design.md) | A design for a performance mod (not built) |
| [Config values](notes/game-config-values.md) | Selected game settings and AI difficulty values |

The retreat fix became a prototype mod with its own repository: [DoW4-SafeRetreat](https://github.com/NewbornAI/DoW4-SafeRetreat).

## How far to trust this

- **It is tied to one game version.** The notes were made in December 2026 on `2026_12_delivery_patch2` (Steam build 27447005, Unity 6000.3.23f1). Patches change balance values and move every address like `0x183184580`. Class and method names tend to last longer.
- **It comes from reading code, not from playing.** Most findings have not been confirmed by in-game tests. If the game disagrees with a note, believe the game, and please open an issue.
- **Mod ideas are ideas.** Labels such as "safe" or "lockstep-safe" are conclusions from the code, not test results. Try changes in single-player first: anything that alters the simulation can desync a multiplayer match.

### Reading the notes

- `Class$$Method` (`0x18...`) is a method and its address in `GameAssembly.dll`.
- `+0x3C` is the position of a field inside an object.
- `dump.cs` is the class listing you can generate from your own copy of the game, as described below.

## Tools

The scripts read your own installed copy of the game. Their output stays on your machine, in folders that git ignores. **Please don't commit or share it:** it is derived from the game. Read the [legal section](#legal) before you use them.

You need:

- Dawn of War IV with the [BepInEx Pack for Dawn of War 4](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2)
- The .NET 8 SDK and Python 3.10 or newer
- For decompiling only: Ghidra 12.2 or newer and JDK 21 or newer, unpacked in `tools/ghidra` and `tools/jdk` (or set `GHIDRA_HOME` and `JAVA_HOME`)

The scripts are written for Linux.

### 1. List the game's classes and methods

Point `DOW4_DIR` at the folder containing `DawnOfWar4.exe`. If you skip this, the default Steam path is used.

```bash
export DOW4_DIR="/path/to/DawnOfWar4"
```

```bash
./scripts/dump_metadata.sh
```

This creates `dump.cs`, `symbols.json` and `symbols.tsv` in `data/`.

### 2. Search them

This is enough for most modding questions, and doesn't need Ghidra.

```bash
./scripts/decompile.py search "OrderRetreat" --image BattleLib --sig
```

```bash
./scripts/decompile.py class SelectionManager
```

### 3. Look inside a method

First, import the game into a Ghidra project. This uses `DOW4_DIR` and the output from step 1, and you only do it once per game version:

```bash
mkdir -p ghidra_proj && JAVA_HOME="${JAVA_HOME:-$PWD/tools/jdk}" MAXMEM=4G "${GHIDRA_HOME:-tools/ghidra}/support/analyzeHeadless" ghidra_proj DoW4 -import "$DOW4_DIR/GameAssembly.dll" -noanalysis -scriptPath scripts/ghidra_scripts -postScript ImportIl2CppSymbols.java "$PWD/data/symbols.tsv"
```

Then decompile methods by address or name:

```bash
./scripts/decompile.py method 0x183184580
```

`./scripts/open_ghidra.sh` opens the same project in the Ghidra interface.

## Contributing

Corrections are very welcome, especially in-game tests that prove a note wrong. Say which game version you used. Describe findings in your own words, and don't add game files, dumps, generated interop assemblies or decompiled code.

## AI disclosure

These notes and scripts were made with heavy use of AI tools: AI agents did much of the code reading, drafted the notes, and checked them again in several passes. Each note ends with a log of what was checked and corrected. Mistakes may remain.

## Legal

This is a free, unofficial fan project. It is not affiliated with or endorsed by PLAION, Deep Silver, KING Art or Games Workshop. Warhammer 40,000 and Dawn of War are trademarks of their respective owners, used here only to say which game the notes are about.

**What is here:** original notes, short factual references (names, addresses, individual settings) and original scripts. There are no game binaries, assets, class dumps or decompiled source files.

**Before you use the tools:** the game's [EULA](https://store.steampowered.com/eula/2272360_eula_0) allows mods under its own modding terms, but it also prohibits reverse engineering, decompiling and data mining. Some countries give you rights that a contract can't remove, but these are limited and vary. Check what applies to you. Nothing here is legal advice.

If you represent a rights holder and have a concern, please open an issue.

The [MIT license](LICENSE) covers this project's own text and code. It grants no rights to the game or to anything belonging to its owners.
