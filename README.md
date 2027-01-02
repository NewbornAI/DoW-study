# DoW-study

*Unofficial notes on how Dawn of War IV works under the hood, for modders and curious players.*

How does the retreat path get chosen? Does a second builder help? What does Very Hard actually give the AI? These notes answer questions like that by looking at the game's code and settings, and point modders to the exact classes and methods involved.

A few examples:

- **Point-blank shots never miss.** Within 2.5 times the target's size, accuracy is ignored. ([hidden bonuses](notes/hidden-bonuses.md))
- **Reinforcing a hurt squad is cheaper.** The new model arrives with the squad's average health, and you only pay for that share. ([map and economy](notes/map-and-economy.md))
- **High income is taxed.** Above 1,110 Requisition per minute, you keep only a third of anything extra. ([map and economy](notes/map-and-economy.md))
- **Losing more Necrons can speed up a resurrection.** If a matching unit dies while your Resurrection Galleries are busy, it's lost, but the ones in progress finish sooner. ([faction mechanics](notes/faction-mechanics.md))
- **Shift + Select All picks units across the whole map.** Without Shift, it only picks those on screen. ([controls](notes/controls.md))

## The notes

Every note opens with a short summary, so you can stop there or read on for the details.

**Playing the game**

| Note | What it covers |
|---|---|
| [Controls](notes/controls.md) | Selection, hotkeys, control groups, camera, and which orders can be queued with Shift |
| [Combat and hidden bonuses](notes/hidden-bonuses.md) | Armor, saves, accuracy, cover, melee, vision and stealth, and which mechanics don't exist |
| [Faction mechanics](notes/faction-mechanics.md) | Space Marines, Orks, Necrons and Adeptus Mechanicus |
| [Map and economy](notes/map-and-economy.md) | Capturing, victory points, income tax, upkeep, refunds, building, reinforcing and veterancy |

**How the game works inside**

| Note | What it covers |
|---|---|
| [Skirmish AI](notes/ai.md) | How it plans, what each difficulty changes, how each faction plays, and its weak spots |
| [Movement and retreat](notes/pathfinding.md) | Pathfinding, steering, formations, and why squads retreat through enemies |
| [Engine and performance](notes/performance.md) | Threads, what slows down big battles, performance settings, and launch flags |
| [Rendering, materials and custom models](notes/rendering.md) | Hiding, fading, recolouring and replacing models, triangle budgets, and the shader pitfalls to avoid |
| [Animation, rigging and custom skeletons](notes/animation.md) | How units are animated, adding poses on top, swapping clips, rigging your own model, and testing it quickly |
| [Modifying unit stats, weapons, abilities and upgrades](notes/unit-modding.md) | Where the numbers are, why some changes do nothing, damage multipliers, removing abilities, adding upgrades, and testing without restarts |
| [Multiplayer, lobbies and modding safety](notes/multiplayer-and-lobbies.md) | Lockstep checksums, lobby slot wiring, HQ elimination (SP vs MP), and post-match profile safety |
| [BepInEx, IL2CPP and runtime modding traps](notes/bepinex-and-il2cpp.md) | Doorstop, BepInEx 6 versioning, Unity 6000.3 metadata/interop, Harmony/IL2CPP pitfalls, and pack patches |
| [How the test bench works](notes/test-bench.md) | Running the game without graphics, scripting fights, saving memory and start time. For using it, see [the tool](test-bench) |
| [Game settings](notes/game-settings.md) | Shipped values for combat rules, controls, performance and income |

## The test bench

[`test-bench/`](test-bench) is a tool for trying things out in the real game. You describe a fight in a small file: which units, where, and what they should do. The bench plays it without a window in a second or so and writes down what happened. It also plays whole matches between AIs, and can keep the game open while you tune a mod.

It is for offline tests only, works with one build of the game, and has only been used on Linux. Its [README](test-bench/README.md) explains the setup and the caveats.

## Mod designs

Plans for mods based on the notes, kept in [`mod-designs/`](mod-designs). Feel free to pick one up.

| Design | Goal | Status |
|---|---|---|
| [Retreat fix](mod-designs/retreat.md) | Retreat around the enemy army, not through it | Local prototype, not released |
| [Better skirmish AI](mod-designs/ai.md) | An AI that counters, focuses fire and spends faster | Ideas only |
| [Performance mod](mod-designs/performance.md) | Smoother large battles | Design only |

## Coding with AI agents

[Our short guide](agentic-coding.md): how we work, useful skills, GitHub basics, and a setup your agent can walk you through.

## See also

- [narfman0/dow4-notes](https://github.com/narfman0/dow4-notes) — working notes from modding Dawn of War IV (engine facts, tooling fixes, custom/8-player maps, new factions).

## How far to trust this

- **It is tied to one game version.** The notes were made in December 2026 on `2026_12_delivery_patch2` (Steam build 27447005, Unity 6000.3.23f1). Patches change balance values and move every address like `0x183184580`. Class and method names tend to last longer.
- **It comes from reading code, not from playing.** Most findings have not been confirmed by in-game tests; the notes say where one has. If the game disagrees with a note, believe the game, and please open an issue.
- **Mod ideas are ideas.** Labels such as "safe" or "lockstep-safe" are conclusions from the code, not test results. Try changes in single-player first: anything that alters the simulation can desync a multiplayer match.

### Reading the notes

- `Class$$Method` (`0x18...`) is a method and its address in `GameAssembly.dll`.
- `+0x3C` is the position of a field inside an object.
- `dump.cs` is the class listing you can generate from your own copy of the game, as described below.

## Tools for reading the game's code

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

Pull requests go to the `dev` branch. New to GitHub? See [the steps](agentic-coding.md#github).

## AI disclosure

These notes and scripts were made with heavy use of AI tools: AI agents did much of the code reading, drafted the notes, and checked them again in several passes. Each note ends with a log of what was checked and corrected. Mistakes may remain.

## Legal

This is a free, unofficial fan project. It is not affiliated with or endorsed by PLAION, Deep Silver, KING Art or Games Workshop. Warhammer 40,000 and Dawn of War are trademarks of their respective owners, used here only to say which game the notes are about.

**What is here:** original notes, short factual references (names, addresses, individual settings) and original scripts. There are no game binaries, assets, class dumps or decompiled source files.

**Before you use the tools:** the game's [EULA](https://store.steampowered.com/eula/2272360_eula_0) allows mods under its own modding terms, but it also prohibits reverse engineering, decompiling and data mining. Some countries give you rights that a contract can't remove, but these are limited and vary. Check what applies to you. Nothing here is legal advice.

If you represent a rights holder and have a concern, please open an issue.

The [MIT license](LICENSE) covers this project's own text and code. It grants no rights to the game or to anything belonging to its owners.
