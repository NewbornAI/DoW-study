> **This page has moved.** The current version is in dow-STC: [test-bench/README.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/test-bench/README.md). This copy is no longer updated.

# Test Bench for Dawn of War IV

*Set up a fight, give orders, and get a log of what happened. Or let two AIs play whole matches. Without a window and faster than real time, or live while you tune a mod.*

One tool, one file format:

- **Scenarios:** place any units and buildings, for either side, anywhere on a map. Give them orders at set times. Read what happened tick by tick.
- **Matches:** ordinary skirmishes between two of the game's AIs.
- **Headless:** no window and no graphics card needed. A 30-second duel takes about a second, plus four to load its battle.
- **Live:** the game stays open and plays each file you send it, so you can change a mod's settings and try again without a restart.
- **Repeatable:** the same file gives the same result, and `compare` can check that with the game's own checksums.

How it works inside, and what we learned building it: [the Test Bench note](../notes/test-bench.md).

## Before you start

- **Offline only.** Everything here changes the simulation. The tool uses a private copy of the game, so your own installation stays as it is. Don't put the plugin in the game you play with.
- **It works with one build of the game:** Steam build `27447005`. A few shortcuts change the game's code in memory. If the bytes are not the expected ones, the plugin refuses to start.
- **Linux only so far.** The launcher starts the game through Proton. The plugin itself doesn't depend on Linux, but nobody has tried it on Windows ([by hand](#by-hand)).
- **Read the game's [EULA](https://store.steampowered.com/eula/2272360_eula_0)** and the [legal section](../README.md#legal) first.

You need Steam running, the game with the [BepInEx Pack](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2) (started once, so that `BepInEx/interop` exists), the .NET 8 SDK, Python 3.10 or newer, and about 8 GB of free memory (12 GB with graphics). `setup` measures what a game takes on your PC.

## First run

```bash
./bench.py setup
```

This takes a minute or two and gets the bench ready for your PC:

1. It finds Steam, the game (also in a library on another disk), Proton, its runtime and the .NET SDK.
2. It builds the plugin and makes the private copy in `~/.cache/dow4-test-bench`. The big files are links, so it takes about 1 GB.
3. It plays one short fight and measures how much memory the game takes.

If something is missing, it says what. Run it again after every game update. To measure a game with graphics too, add `--graphics`: this opens the game.

What it found is in `~/.cache/dow4-test-bench/machine.json`. If it chose wrong, change it there, and `setup` keeps your choice:

| Field | Meaning |
|---|---|
| `steam`, `game`, `proton`, `runtime`, `dotnet` | Where things are. `game` is the folder with `DawnOfWar4.exe` |
| `needGb` | Memory for one game: `lean` (the normal run), `full` (`--full`) and `graphics`. Measured again by `setup`, except `full` |
| `reserveGb` | Memory that stays free for everything else |

```bash
./bench.py run scenarios/duel.json
```

The results and logs are in a new folder in `runs/`. To read the logs:

```bash
./bench.py show runs/FOLDER duel-1
```

## A scenario

```json
{
  "id": "duel",
  "map": "HiveCity_HighStratum_mp_2p_01",
  "origin": [2, 34],
  "seconds": 90,
  "units": [
    {"name": "immortals", "unit": "unit_nec_immortal_gaussblaster_default", "slot": 1, "at": [0, 8]},
    {"name": "boyz", "unit": "unit_ork_choppaboy_choppa_default", "slot": 2, "at": [0, -8], "count": 3}
  ],
  "orders": [
    {"at": 0, "who": "boyz", "do": "attack", "target": "immortals"},
    {"at": 5, "who": "boyz2", "do": "move", "to": [20, 0]},
    {"at": 0, "when": "immortals", "below": 0.5, "who": "immortals", "do": "retreat"}
  ]
}
```

Before it starts, the bench empties the map: no bases, no income, no other units. Only the two headquarters stay, and nothing can damage them.

To find names, search the game's own list:

```bash
./bench.py catalog immortal
```

More examples: [`duel`](scenarios/duel.json), [`kite`](scenarios/kite.json), [`outpost`](scenarios/outpost.json) (a building, a wall, an AI, upgrades and grenades) and [`matches`](scenarios/matches.json).

### Every field

For the whole job:

| Field | Meaning | If left out |
|---|---|---|
| `id` | Its name, also of the log file | `job1`, `job2`... |
| `map` | A map with two starting places | *needed* |
| `seed`, `seeds` | Random numbers: one seed, or a list to play it once with each | `1` |
| `seconds` | Game time after which it ends | 120, matches 1200 |
| `log` | Game seconds between two lines of state | 1, matches 10 |
| `slots` | For each side `faction`, `ai` and `hero` | taken from the units, no AI |
| `origin` | Point on the map that all places are counted from, in metres | `[0, 0]` |
| `units` | Who is there. Without it, the job is an ordinary match | |
| `structures` | Finished buildings: `name`, `structure`, `slot`, `at` | none |
| `walls` | Lists of corners `[x, y]`, convex. Nobody walks or sees through | none |
| `orders` | Who does what, and when | none |
| `reveal` | Both sides see everything | `true` |
| `until` | `wiped`: ends when a side has no units left. `time`: always plays all its seconds | `wiped` |
| `checksums` | The game's checksums with every line of state | `false` |
| `speed` | 1 is normal speed, 4 is four times that, 0 is as fast as possible | 0, in a window 1 |
| `reload` | IDs of plugins that should read their config file again first | none |

For a unit:

| Field | Meaning | If left out |
|---|---|---|
| `unit`, `slot`, `at` | What, for which side (1 or 2), and where | *needed* |
| `name` | What orders and the log call it | `u1`, `u2`... |
| `count`, `spacing` | Several side by side. `boyz` with `count` 3 becomes `boyz1` to `boyz3`; `boyz` still means all of them | 1, 6 m |
| `facing` | Degrees, 0 along x | towards the enemy |
| `health` | Share of full health, above 0 and up to 1 | 1 |
| `upgrades` | Given at the start, for free. The log lists which ones each unit can take | none |

For an order:

| Field | Meaning |
|---|---|
| `who` | A name, a group, `slot1` or `slot2`, or a list of these |
| `do` | `move`, `attack-move`, `attack`, `stop`, `retreat`, `capture`, `ability` |
| `to` | A place |
| `target` | Names, as in `who` |
| `ability` | Its ID. The log lists the abilities of each unit |
| `at` | Seconds after the start |
| `every` | Give it again every so many seconds |
| `when`, `below` | Wait until somebody in `when` has less than this share of its health |
| `queue` | `true`: after the orders they already have, like Shift |

If you set `"ai": "Hard"` for a side, the game's AI commands its units. It can't buy anything.

A file can hold several jobs in `runs`. Everything next to `runs` applies to all of them, as in [`kite`](scenarios/kite.json).

## The log

Each job writes one `.jsonl` file: one JSON object per line, with the game time `t` in seconds and `what` happened.

| `what` | Contains |
|---|---|
| `placed` | The unit as it stands there: health, armor, models, abilities, upgrades it has and could take |
| `state` | For every unit: place, health, models, damage taken so far, current order, whether it is fighting |
| `order`, `refused` | An order that was given, or why it wasn't |
| `models` | A squad lost or regained a model |
| `appeared` | A unit that was not in the file, such as a summoned one |
| `owner` | A building or point changed sides; 0 is nobody |
| `died` | The unit, and where |

`results.jsonl` has one line per job: who won, how it ended, and what is left. `skippedTicks` should be 0. In a window it can be higher when the game runs below 16 frames per second.

## Testing a mod

Give the plugin to `run` or `live`. It can be a DLL, a folder or a `.cfg` file, and you can use `--mod` several times:

```bash
./bench.py run scenarios/duel.json --mod path/to/MyMod.dll --mod path/to/my.mod.cfg
```

To tune numbers without restarting, open the game once:

```bash
./bench.py live scenarios/duel.json --mod path/to/MyMod.dll
```

Then change the config file in `~/.cache/dow4-test-bench/game/DawnOfWar4/BepInEx/config`, and send a scenario that has `"reload": ["my.mod.id"]`:

```bash
./bench.py send scenarios/duel.json
```

Your mod has to react to BepInEx's `SettingChanged` event. Many changes only apply to units that appear afterwards, which is no problem here: every scenario places new ones. `./bench.py stop` closes the game. The first start with graphics took about two minutes here. If you only need numbers, use `live --headless`: it starts in well under a minute, and each file you send then plays at once.

## From Python

```python
import json, bench

duel = json.load(open('scenarios/duel.json'))
jobs = [{**duel, 'id': f'range{d}', 'units': [{**duel['units'][0], 'at': [0, d]}, duel['units'][1]]} for d in (5, 10, 15)]
for r in bench.play(jobs):
    print(r['id'], r['winner'], r['seconds'], r['log'])
```

`bench.play` checks the jobs, starts the game, and returns one result for each, in the same order. If the game crashes or hangs, it is started again.

## Is it the same?

Play a file twice with `"checksums": true`, then compare:

```bash
./bench.py run --all-systems FILE.json
```

```bash
./bench.py compare runs/FIRST runs/SECOND
```

If they differ, it says from which second and in which system. Use this after changing anything that shouldn't affect the simulation.

## Caveats

- **A scenario is not a match.** No economy, no reinforcements from a base, and usually no fog. It tells you who wins that fight, not whether a unit is worth its cost.
- **Another seed is not always another fight.** In the `duel` example, seeds 1 and 2 give exactly the same result. Change places or distances too.
- **Swap the sides.** Units of slot 1 get the lower numbers, and the ground differs from side to side. Play important fights both ways.
- **Units start fighting as soon as they see each other**, with or without orders. Place them out of range if that matters.
- **Places are your job.** The bench refuses a place where nobody can stand, but it doesn't check whether there is cover or a cliff in between. `[2, 34]` on `HiveCity_HighStratum_mp_2p_01` is open ground.
- **Orders skip some of the checks a click goes through.** An order is refused when an ability isn't ready or the target can't be captured. Range, cost and line of sight are left to the game.
- **Only maps with two players.**
- **One game at a time.** The launcher refuses to start a second one.
- **Mods that read the keyboard or mouse do nothing without graphics**, because the game then has neither. [How to add them](../notes/test-bench.md#interface-mods).
- **Memory.** Linux often freezes when memory runs out, instead of closing something. So a game only starts when there is enough for it and for `reserveGb`. If less than half of `reserveGb` is left while it plays, the bench closes it. If that game had finished at least one job, a fresh one plays the rest; otherwise the bench stops and says so. On our PC a game took 4.9 GB in a normal run and 8.9 GB with graphics, and it grows from match to match.
- **Keep private copies of the game out of folders you open in a code editor.** Wine puts a link to your whole disk in them (`dosdevices/z:`). An extension that searches through links, such as Python for VS Code, then never finishes and fills the memory. The default place is fine. If you moved it with `DOW4_BENCH_HOME`, add `"files.exclude": {"**/dosdevices": true}` to the editor's settings.
- **Steam from Flatpak or Snap is untested.**
- **A visible window is untested.** `live` and `--window` have run with graphics, but only without showing the window.

## By hand

`bench.py` does three things you can also do yourself, for example on Windows (untested):

1. Put `TestBench.dll` in `BepInEx/plugins` of a **copy** of the game.
2. Write `BepInEx/config/TestBench/run.json`. `bench.py` turns the friendly format into the plugin's own ([`Spec.cs`](plugin/Spec.cs)), so take `jobs.json` from one of your runs and wrap it: `{"lean": true, "runs": [...]}`.
3. Start `DawnOfWar4.exe -batchmode -nographics`. The results are in the same folder.

Without `run.json`, the plugin does nothing.

## What is in the plugin

| File | Does |
|---|---|
| [`Scenario.cs`](plugin/Scenario.cs) | Empties the field, places units, gives orders, writes the log |
| [`Match.cs`](plugin/Match.cs) | AI matches |
| [`Game.cs`](plugin/Game.cs) | Starts a battle, runs the simulation, reads its state and checksums |
| [`Loop.cs`](plugin/Loop.cs) | One job after the other, and the inbox of `live` |
| [`shared/`](shared) | Running the game at all: private copies, no graphics, less memory, a faster start, no results for your profile. Made to be used by other benches too |

[MIT license](../LICENSE), like the rest of this repository. It contains no game files.
