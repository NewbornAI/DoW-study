# Dawn of War IV: Test Bench

*How to run AI matches and hand-made fights without a window, many times faster than real time, for testing mods and AI changes. With the tool to do it.*

## TL;DR

- **The tool is here, with source: [`test-bench/`](../test-bench).** You write a small JSON file, it plays it and logs what happened. This note explains how it works inside.
- **You can build any fight.** Units of any faction can be placed anywhere, for free, and given orders by a script. A 30-second duel takes about a second to play.
- **The game can run without graphics**, with Unity's `-batchmode -nographics`, once a plugin skips the drawing code that crashes without a graphics card.
- **Matches ran at about 11 to 17 times real speed** on one desktop PC. A 20-minute match takes about two minutes.
- **The speed comes from calling the game's own update method in a loop**, not from the in-game speed setting.
- **Protect the player profile first.** Otherwise every test match counts toward XP, statistics and achievements.
- **Each running game needs 7 to 10 GB of RAM and practically no VRAM** (about 2 MB). Leaving out what nobody sees saves about 2 GB and half of the start time, but doesn't make matches faster.

This is for offline skirmishes only. Unlike most notes here, it describes a setup that has been used for well over a thousand matches, on build `27447005` under Linux and Proton. Windows has not been tried. The published tool is a new, smaller version of that setup: the [verification log](#verification-log) says which results come from which.

---

## 1. Protect the Profile

Do this before anything else. `GameResultService$$OnUpdate` (`0x180775160`) notices the end of a match and writes the results.

- Skip `OnUpdate` with a Harmony prefix. The victory screen then never appears, so the plugin has to detect the end of the match itself (section 3).
- As a second line of defense, also block `UpdateStatistics` (`0x180775C70`) and `UpdateAchievements` (`0x180777880`), and log an error if either is ever reached.
- Refuse to start a match until the first patch has been seen working.

More on this service: [Multiplayer, lobbies and modding safety](multiplayer-and-lobbies.md#4-match-results--profile-safety-gameresultservice).

## 2. Run Without Graphics

Start the game with `-batchmode -nographics`. Without a graphics device, several systems still try to register or prepare things to draw, and crash or flood the log. Apply these patches only when `SystemInfo.graphicsDeviceType` is `Null`:

| What | Methods | Do this |
|---|---|---|
| Mesh and material registration | `EntitiesGraphicsSystem$$RegisterMesh` (`0x184B61BC0`), `RegisterMaterial` (`0x184B61AD0`), `GetMesh` (`0x184B61EF0`), `GetMaterial` (`0x184B61F40`) | Hand out your own IDs and remember which object each one belongs to |
| Removing them | `UnregisterMesh` (`0x184B61DD0`), `UnregisterMaterial` (`0x184B61CB0`) | Skip |
| Drawing preparation | `OnUpdate` of `RegisterOriginalMaterialsSystem` (`0x1839067A0`), `DecalSystem` (`0x183A61350`), `EntityRendererTogglerSystem` and `ExemptedCameraOccluderProcessMaterialSystem`; `TVEGlobalVolume$$LateUpdate` (`0x180FD4C70`) | Skip |
| Unit colors | Both `ArmyPainterModelBaker$$Bake` overloads (`0x183849600`, `0x183849660`) | Skip |
| Graphics buffers | `GraphicsBuffer$$InternalInitialization` (`0x185518C00`) | Change the target to a plain vertex buffer; compute buffers are refused |
| Compute shaders | `ComputeShader$$FindKernel` (`0x185551000`) | Return `0` instead of throwing |

One crash is inside Unity itself: the native custom render texture update in `UnityPlayer.dll` also has to return immediately. Patch it in memory only, and check the bytes at that place first, because its position changes with every engine version.

**Does it change the match?** In a small comparison (two matches each for Space Marines, Adeptus Mechanicus and Orks, at 5 and 10 minutes), the results matched runs with graphics apart from tiny resource differences. Necrons were not compared, and neither were the game's state checksums.

## 3. Start, Speed Up and End a Match

**Start.** From the main menu, take the map's `ScenarioConfig`, fill a `BattleSetup` with `InitFromBattleSlotsConfig` (`0x183334E90`), set the faction, hero, `AIType.Skirmish` and difficulty of each slot, and call `LoadingManager$$StartSingleplayerScenario` (`0x180F59F40`) with a seed. Its lighting argument must be an empty `Nullable` object: passing `null` crashes.

**Speed up.** Each frame, call `LocalCommandHandler$$Update` (`0x183968980`) repeatedly with a step of 1/16 second, one simulation tick, until about 200 ms have passed. **Don't put a Harmony patch on that method:** it crashes the game.

**Read the state safely.** The game computes the next tick ahead on its own thread. Reading units or resources during that time mixes values from two ticks. Wait for the simulation thread to finish first, and always sample on the same tick numbers if you want to compare matches.

**End.** Check `BattleView.GameFinished` after each step, then see who still has a headquarters. Also set a time limit, since some AI matches never finish. A match that errors or hangs is worth replaying once before you look for a cause.

Average speed over whole matches between unmodified AIs, without graphics, on an Intel Core i5-14600KF, sometimes with two games running at once:

| Match length (game time) | Matches | Median speed | Slowest tenth |
|---|---|---|---|
| 5–10 minutes | 80 | 16.5x | below 13.3x |
| 10–20 minutes | 33 | 12.7x | below 9.2x |
| Over 20 minutes | 51 | 11.3x | below 6.6x |

## 4. Build Your Own Fight

A scenario starts like any skirmish. Then the bench clears the map and places what the file asks for. All of it uses the game's own actions, added to the battle's list between two ticks (wait for the simulation thread first, as in section 3).

**Clear the map**

1. Take both AIs out. `AISystem$$LateDisableAi` (`0x18355E390`) leaves the planner in the list, so remove it from `_planners` yourself. Do this first, or the AIs keep planning for units that are gone.
2. Remove all units with `Battle$$ClearEntitiesForBattleSlot` (`0x1830BBF50`), and all buildings except the headquarters with `RemoveStructureAction` (`0x1831D8F90`).
3. Cancel production. The AIs order their first squad in the very first tick, and it would walk into your fight later.
4. **Keep both headquarters**, because losing them ends a skirmish. Make them invulnerable with `CombatSystem$$SetInvulnerable` (`0x183243590`).
5. Stop income with `ResourceSystem$$ToggleGatherResourcesForBattleSlot` (`0x183694540`). That is not enough on its own: an AI gets refunds for dead squads and spends them. So also block the `Execute` methods of the actions that buy things.

**Place and command**

| To | Use |
|---|---|
| Place a unit | `SpawnUnitAction` (`0x183203F30`), with facing in radians and a share of its health |
| Place a finished building | `SpawnStructureAction` (`0x1832030F0`) |
| Block an area | `AddScriptingObstacleAction`. Its corners must be convex and in the game's own order of rotation. **It doesn't work at once:** two ticks later units could still stand there, so create it before the units |
| Show everything to a side | `SpawnBeaconAction` (`0x18350A580`) with a large radius |
| Give an upgrade | `UpgradeSystem$$StartInstantUpgrade` (`0x183359AF0`). `TryGetAvailableUpgradeOptions` (`0x1833589C0`) lists what a unit can take |
| Give a side to the AI | `AISystem$$LateEnableAi` (`0x18355DF80`) |
| Move, attack-move, attack, stop | `MoveToAction` (`0x1831D3840`), `AttackMoveToAction` (`0x1831BC910`), `AttackTargetAction` (`0x1831BD220`), `HaltAction` (`0x1831CFFA0`) |
| Retreat or use an ability | `UseAbilityAction` (`0x183214F20`), with `AbilityType.Retreat` for a retreat |

These actions do what they are told without asking whether a player could. Check yourself that an ability is ready, that a target can be captured, and that a place can be walked on (`NavigationSystem$$IsLegalPosition`, `0x1836E59A0`).

**Make it repeatable**

- Give the seed to every random number generator the battle has, not only to the battle itself. Combat, abilities, reactions and avoidance each have their own.
- **Start every fight at the same point of the game's rhythm.** The game does some things only every second or every few ticks. The bench always starts at a multiple of ten seconds.
- **Load a new battle for each fight** if it has to be exact. Entity numbers, wrecks and the tick count carry over from one fight to the next. Loading takes about four seconds.

## 5. Leave Out What Nobody Sees

Without a window, much of the game's work is wasted. Leaving it out changed three things on our machine:

| | As shipped | Without the extras |
|---|---|---|
| Memory after each of 7 ten-minute matches | 6.7 to 8.4 GB | 4.8 to 6.2 GB |
| Launch to first match | about 64 s | about 33 s |
| Match speed | 14.8x | 14.8x |

**Memory**

- **The interface keeps a stock of widgets.** They were more than half of all objects in the scene: 204,000 at the start of a match, and 76,000 without them. `InstancePool$$PreloadInstances` (`0x183B9F400`) builds the stock. With a count of zero, widgets are still made when needed.
- **`GameConfiguration` has switches for the rest:** 19 of them start with `PRELOAD_`, and others turn off effects, decals, corpses and outlines. Set them on `GameConfiguration.MainGameConfig` before each match.
- We left alone the switches that the simulation might read: `DisableCombatDirector`, `ProjectilesDisabled`, `EnableCoDiVehicleSteering` and `SgModelsCanAppplyForcesInCodi` (spelled like that).

**Start time**

| Step | Takes | Shortcut |
|---|---|---|
| Studio logos | 12 s | Call `SplashScreenViewModel$$GoTOIISScreen` (`0x1805DBD70`) |
| Warning about flashing lights | 10 s | Its timer is a constant in the code. **Writing to that field crashes the game**, so the check in `IISViewModel$$OnUpdate` (`0x1805B06E0`) has to be patched |
| Reading every map and mission | 7 s | Return only the maps you need from `BattleSerializationUtil$$GetAllScenarioConfigNames` (`0x183347460`) |
| Flight to the planet | 2 s | Return a finished task from `ShowLaunchSequenceTask$$Run` (`0x1809C7460`) |

Closing the game normally takes another 10 to 19 seconds. Once the results are saved, the bench ends the process instead.

**Speed.** The game also times many parts of every tick for a developer overlay (`Analytics.PerformanceTracker`). Turning that off looked promising, but whole matches were not measurably faster.

## 6. Several Games at Once

- **Give each game its own copy.** Link the large game files and copy only `BepInEx` and `doorstop_config.ini`. Hard-link the program files instead of using symbolic links, because programs find their folder from their own path. Under Proton, each copy also needs its own prefix.
- **RAM per game:** about 7 to 8 GB in 10-minute matches, up to about 10 GB in 40-minute ones. It grows from match to match, so restart the game now and then. With the savings from section 5, it was about 5 to 6 GB in 10-minute matches. Several games at once have not been tried with those savings, and the published tool runs one game at a time.
- **VRAM per game:** practically none without graphics. `nvidia-smi` showed about 2 MB per copy, used by Wine rather than the game.
- **Start them one after another.** Loading is the heaviest part.
- **Play many matches per launch.** Reaching the first match takes the better part of a minute; loading the next one takes a few seconds.

## 7. Getting Results You Can Trust

- **Use the seed.** The same mod, map, factions, AIs and seed gave the same match in all 16 pairs checked. Repeating a seed therefore adds no new information. In a small fight, a new seed may not either: two of three seeds gave exactly the same duel. Change the places too.
- **Compare only matches from the same mod version.** Even a change that should not matter can send the same seed down a different path.
- **Compare checksums, not only results.** The game can sum up its state for multiplayer: `Battle$$ChecksumSystems` (`0x1830C71C0`) with a `DetailedFletcher32Checksum`, which gives one number per system. As shipped it covers four systems. Switches in `AsyncHuntingConfiguration` raise that to 51; look for names starting with `Checksum_` and also `Chechsum_`. Use the same switches on both sides, because the number for `SpatialSystem` changes when all are on.
- **Swap the starting positions.** On the game's own 2-player maps, one start is often closer to more building plots. In one set of Hard mirror matches, slot 2 won 14 of 17.
- **Don't judge by an early lead.** At 10 minutes, the side with the larger army went on to win only 62% of the time.

---

## Verification Log

**The published tool** (build `27447005`, Linux and Proton, one desktop PC):

- **Repeatable.** Six scenarios and a three-minute match were played in separate starts of the game. All were identical in all 51 checksum systems at every line of the log. So were runs with and without the savings from section 5.
- **Tried in the game:** every order in the table, walls, buildings, upgrades, grenades, a side led by the AI, the live mode, and mistakes in a file. A mistake only stops its own job.
- **One match was played to its end:** an 11-minute win in 62 seconds, plus loading.
- **Not tested:** Windows, and a visible window (graphics were tested with `-batchmode` alone).

**The older setup it was taken from:**

- **From running it:** match speeds, memory use, start times, the graphics comparison, and the crashes from patching `LocalCommandHandler$$Update`, passing a `null` lighting argument and writing to the warning's timer.
- **The savings from section 5** were compared over 8 ten-minute matches with all four factions, one game at a time. All were identical in 51 systems. Memory is from the first 7 of them. Longer matches were not compared.

**Addresses** were checked against `symbols.tsv`. Multiplayer and maps with more than two players were not tested.
