# DoW-study

Reverse-engineering study notes, prototype BepInEx IL2CPP mods, and reproducible metadata/decompilation tooling for **Warhammer 40,000: Dawn of War IV** (Unity `6000.3.23f1`, IL2CPP metadata `v39`).

> **Note on game assets & redistribution:** No game binaries, `GameAssembly.dll`, `global-metadata.dat`, generated `dump.cs` / `symbols.json`, Ghidra binaries, or JDKs are included in this repository (`data/`, `ghidra_proj/`, and `tools/` are gitignored). Everything here is clean-room documentation, mod source code, and tooling that runs against your own local Steam installation.

---

## Study Notes (`notes/`)

All technical claims in `notes/` cite exact IL2CPP class/method names, hex virtual addresses (VAs), struct field offsets, and shipped config values verified via `dump.cs` and Ghidra pseudo-C.

### Controls, Input & Selection
- [notes/controls.md](notes/controls.md) — Layered Unity `InputSystem` architecture (`InputService`/`InputLayer`), `BattleInput` 16-mode `CompoundInputMode`, box-select & drag-attack thresholds, Shift/Ctrl selection & upgrade modifiers, control groups, camera quirks, and full `Battle.Request*` Shift-queueing matrix.

### Pathfinding, Steering & Retreat
- [notes/pathfinding.md](notes/pathfinding.md) — Custom SpareKit NavMesh (30,000 explored-nodes/tick budget), `AvoidanceSolver`, `SteeringModelV1`–`V4`, melee fight obstacles (`SpartaSystem`), formations, and cover.
- [notes/retreat-pathing.md](notes/retreat-pathing.md) — Root-cause analysis of why retreating units path straight through enemy armies (`UnitBehaviour.OrderRetreat` / `Plan` / `ThreatAwareRetreatTargetFinder` vs `FastSafePathMap`) and safe Harmony fix design.

### Combat Math, Hidden Bonuses & Faction Mechanics
- [notes/hidden-bonuses.md](notes/hidden-bonuses.md) — Armor vs Invulnerability Save non-stacking, minimum damage floor, stat modifier stacking, moving-while-shooting, shooting into melee, execution multipliers, attachment damage split, and mechanics confirmed absent.
- [notes/faction-mechanics.md](notes/faction-mechanics.md) — Exact formulas and caps for Space Marines (Armour of Contempt, Command Points), Orks (Waaagh!), Necrons (Scarabified Realm / Dominion, Strategic Positions), and Adeptus Mechanicus (Noosphere Network, Heat vision).

### Economy, Map Control & Non-Obvious Mechanics
- [notes/map-and-economy-mechanics.md](notes/map-and-economy-mechanics.md) — Capture/decapture speed, Victory Point drain modes, reinforcement health/cost rules, veterancy/XP formulas, and resource income modifiers.
- [notes/curiosities.md](notes/curiosities.md) — Non-obvious mechanics (builder non-stacking, repair caps, death refunds, upkeep floor, reveal-on-fire timers, reserve cooldowns, CLI flags, lockstep tick rate).
- [notes/game-config-values.md](notes/game-config-values.md) — Shipped `GameConfiguration` (`main_game_settings`), Skirmish AI difficulty flags, hoarding caps, and Very Hard income cheats.

### Skirmish AI
- [notes/ai.md](notes/ai.md) — Strategic vs tactical AI architecture (`AISystem`, `SkirmishAIPlanner`, `ControlGraph`, `PurchaseScheduler`, `TacticalPlanner`), difficulty scaling, and FoW behavior.
- [notes/ai-factions-and-counters.md](notes/ai-factions-and-counters.md) — Per-faction AI agents (AdMech Noosphere, Necron Resurrection/Stele, Space Marine Drop Pods, Orks) and how unit strength / threat scoring works.
- [notes/ai-improvements.md](notes/ai-improvements.md) — Concrete economy/tactical weaknesses and lockstep-safe Harmony hook points for AI modding.

### Performance & Optimization
- [notes/performance.md](notes/performance.md) — Simulation & rendering bottleneck survey.
- [notes/performance-deep.md](notes/performance-deep.md) — Deep dive into `Battle.ComputeTick`, `AvoidanceSolver` $O(N^2)$ loops, UI/healthbar/overhead/minimap costs, and LOD/culling flags.
- [notes/perf-mod-design.md](notes/perf-mod-design.md) — BepInEx IL2CPP performance mod spec (`DoW4Perf`) covering both lockstep-safe presentation tweaks and an $O(N)$ spatial-grid `AvoidanceSolver` design.

---

## Prototype Mods (`mods/`)

- [mods/SafeRetreat/](mods/SafeRetreat/README.md) — Prototype BepInEx 6 IL2CPP mod implementing deterministic, non-regressing threat-aware intermediate waypoint routing for retreating squads.

---

## Reproducing the Tooling (`scripts/`)

### Prerequisites
1. A local **Dawn of War IV** install with **BepInEx 6 (Unity IL2CPP)** installed (`<GameDir>/BepInEx/core/LibCpp2IL.dll` handles DoW4's IL2CPP v39 metadata).
2. **.NET 8 SDK** (for `scripts/il2cpp-dump`) and **.NET 6 SDK** (or .NET 8 SDK targeting `net6.0` for BepInEx mods).
3. **Python 3.10+** (for `scripts/decompile.py`).
4. Optional, for on-demand pseudo-C decompilation: **Ghidra 12.2+** and **JDK 21/25** unpacked under `tools/ghidra/` and `tools/jdk/` (or pointed to via `GHIDRA_HOME` and `JAVA_HOME`).

### 1. Dump IL2CPP Metadata & Symbols
Point `DOW4_DIR` at your Dawn of War IV installation (defaults to `~/.local/share/Steam/steamapps/common/DawnOfWar4/DawnOfWar4`):

```bash
export DOW4_DIR="/path/to/DawnOfWar4"
./scripts/dump_metadata.sh
```

This generates `data/dump.cs`, `data/symbols.json`, and `data/symbols.tsv`.

### 2. Search Symbols & Inspect Classes (Instant, No Ghidra Needed)

```bash
# Search method symbols by regex
./scripts/decompile.py search "OrderRetreat" --image BattleLib --sig

# Inspect a class/struct/enum layout (field offsets + method VAs)
./scripts/decompile.py class SelectionManager
```

### 3. On-Demand Ghidra Decompilation
After importing `GameAssembly.dll` into `ghidra_proj/DoW4.gpr` and labeling symbols with `scripts/ghidra_scripts/ImportIl2CppSymbols.java`:

```bash
# Decompile one or more methods by hex VA (batch VAs in one call to amortize JVM startup)
./scripts/decompile.py method 0x183184580 0x1831858C0 --maxmem 2G

# Or open the interactive Ghidra GUI
./scripts/open_ghidra.sh
```

## Layout

- `notes/` — Verified reverse-engineering notes (tracked in git).
- `mods/` — Prototype BepInEx IL2CPP mods (tracked in git).
- `scripts/il2cpp-dump/` — C# metadata & symbol dumper using BepInEx's `LibCpp2IL.dll`.
- `scripts/ghidra_scripts/` — Ghidra scripts (`ImportIl2CppSymbols.java`, `DecompileByAddress.java`).
- `scripts/decompile.py`, `scripts/dump_metadata.sh`, `scripts/open_ghidra.sh` — CLI helpers.
- `data/`, `ghidra_proj/`, `tools/` — Gitignored local dumps, Ghidra project, and external toolchains.
