> **This page has moved.** The current version is in dow-STC: [notes/game/test-bench.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/notes/game/test-bench.md). This copy is no longer updated.

# Dawn of War IV: How the Test Bench Works

*What is behind the [test bench](../test-bench), a tool that plays scripted fights and AI matches in the real game without a window. For anyone who wants to change it or build their own.*

**To use the tool, read its [README](../test-bench/README.md) instead.** It covers setup, the file format and the caveats.

## TL;DR

- **Protect the player profile first.** Otherwise every test match counts toward XP, statistics and achievements.
- **The game runs without graphics** once a plugin skips the drawing code that crashes without a graphics card.
- **The speed comes from calling the game's own update method in a loop**, not from the in-game speed setting.
- **A scripted fight is a normal skirmish that has been emptied.** Units and orders then go in through the game's own actions.
- **Leaving out what nobody sees** saves memory and start time, but doesn't make matches faster.
- **The game's own checksums can prove that two runs are the same.**

Everything here is for offline skirmishes on build `27447005`.

---

## 1. Protect the Profile

*Source: [`ProfileGuard.cs`](../test-bench/shared/plugin/ProfileGuard.cs)*

If you build your own, do this before anything else. `GameResultService$$OnUpdate` (`0x180775160`) notices the end of a match and writes the results.

- Skip `OnUpdate` with a Harmony prefix. The victory screen then never appears, so the plugin has to detect the end of the match itself (section 3). To test what happens on that screen, leave `OnUpdate` alone and block only the writes below.
- As a second line of defense, also block `UpdateStatistics` (`0x180775C70`) and `UpdateAchievements` (`0x180777880`), and log an error if either is ever reached.
- The bench also stops reports to the game's telemetry: `TelemetrySenderService$$SendEvent` (`0x180690C80`).
- Refuse to start a match until the first patch has been seen working.

More on this service: [Multiplayer, lobbies and modding safety](multiplayer-and-lobbies.md#4-match-results--profile-safety-gameresultservice).

## 2. Run Without Graphics

*Source: [`NoGraphics.cs`](../test-bench/shared/plugin/NoGraphics.cs)*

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

### Interface mods

The interface still runs without graphics: the command card, selection, menus, text and clicks all work, so most of an interface mod can be tested this way. Three things differ:

- **There is no keyboard and no mouse.** `Keyboard.current` and `Mouse.current` are `null`, so a mod that reads keys seems to do nothing. Add both with `InputSystem.AddDevice`. The bench doesn't do this yet.
- **Move the new mouse to the middle of the screen at once.** It starts at 0,0, a corner, and the game scrolls the camera there as if a player pushed the pointer against the edge.
- **The screen size can't be chosen.** It was 1434 x 754 on a 1920 x 1080 desktop, and `Screen.SetResolution`, the `-screen-width` and `-screen-height` options, the saved window size and resizing the window all changed nothing. Calculate positions from `Screen.width` and `Screen.height`.

Screenshots are useless in this mode, and layout at a given resolution needs graphics.

## 3. Start, Speed Up and End a Match

*Source: [`Game.cs`](../test-bench/plugin/Game.cs), [`Match.cs`](../test-bench/plugin/Match.cs)*

**Start.** From the main menu, take the map's `ScenarioConfig`, fill a `BattleSetup` with `InitFromBattleSlotsConfig` (`0x183334E90`), set the faction, hero, `AIType.Skirmish` and difficulty of each slot, and call `LoadingManager$$StartSingleplayerScenario` (`0x180F59F40`) with a seed. Its lighting argument must be an empty `Nullable` object: passing `null` crashes.

**Speed up.** Each frame, call `LocalCommandHandler$$Update` (`0x183968980`) repeatedly with a step of 1/16 second, one simulation tick, until about 200 ms have passed. This, not the in-game speed setting, is where the speed comes from. **Don't put a Harmony patch on that method:** it crashes the game.

**Read the state safely.** The game computes the next tick ahead on its own thread. Reading units or resources during that time mixes values from two ticks. Wait for the simulation thread to finish first, and always sample on the same tick numbers if you want to compare matches.

**End.** Check `BattleView.GameFinished` after each step, then see who still has a headquarters. Also set a time limit, since some AI matches never finish. If the game crashes or hangs, the bench starts it again and gives up on a job after the second failure.

## 4. Build a Fight

*Source: [`Scenario.cs`](../test-bench/plugin/Scenario.cs)*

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
| Capture | `CaptureConquerableAction` (`0x1831BEB20`) |
| Retreat or use an ability | `UseAbilityAction` (`0x183214F20`), with `AbilityType.Retreat` for a retreat |

These actions do what they are told without asking whether a player could. So the bench checks for itself that an ability is ready, that a target can be captured, and that a place can be walked on (`NavigationSystem$$IsLegalPosition`, `0x1836E59A0`).

**Make it repeatable**

- Give the seed to every random number generator the battle has, not only to the battle itself. Combat, abilities, reactions and avoidance each have their own.
- **Start every fight at the same point of the game's rhythm.** The game does some things only every second or every few ticks. The bench always starts at a multiple of ten seconds.
- **Load a new battle for each fight** if it has to be exact. Entity numbers, wrecks and the tick count carry over from one fight to the next. Loading takes about four seconds. The bench does this in `run`. In live mode, it reuses the battle when it can, to save time.

## 5. Leave Out What Nobody Sees

*Source: [`Lean.cs`](../test-bench/shared/plugin/Lean.cs), [`Startup.cs`](../test-bench/shared/plugin/Startup.cs), [`Native.cs`](../test-bench/shared/plugin/Native.cs)*

Without a window, much of the game's work is wasted, so the bench leaves it out. `run --full` turns this off. In our tests, this saved about 2 GB of memory per game and about half a minute of start time. Match speed stayed the same.

**Memory**

- **The interface keeps a stock of widgets.** They were more than half of all objects in the scene: 204,000 at the start of a match, and 76,000 without them. `InstancePool$$PreloadInstances` (`0x183B9F400`) builds the stock. With a count of zero, widgets are still made when needed.
- **`GameConfiguration` has switches for the rest:** 19 of them start with `PRELOAD_`, and others turn off effects, decals, corpses and outlines. Set them on `GameConfiguration.MainGameConfig` before each match.
- We left alone the switches that the simulation might read: `DisableCombatDirector`, `ProjectilesDisabled`, `EnableCoDiVehicleSteering` and `SgModelsCanAppplyForcesInCodi` (spelled like that).

**Start time**

The bench always skips the first two, also with graphics and with `--full`.

| Step | Takes | Shortcut |
|---|---|---|
| Studio logos | 12 s | Call `SplashScreenViewModel$$GoTOIISScreen` (`0x1805DBD70`) |
| Warning about flashing lights | 10 s | Its timer is a constant in the code. **Writing to that field crashes the game**, so the check in `IISViewModel$$OnUpdate` (`0x1805B06E0`) has to be patched |
| Reading every map and mission | 7 s | Return only the maps you need from `BattleSerializationUtil$$GetAllScenarioConfigNames` (`0x183347460`) |
| Flight to the planet | 2 s | Return a finished task from `ShowLaunchSequenceTask$$Run` (`0x1809C7460`) |

Closing the game normally takes another 10 to 19 seconds. Once the results are saved, the bench ends the process instead.

**Long sessions.** A game that plays match after match keeps growing: in one long run of AI matches it passed 11 GB after an hour. Restart it between matches once it gets too big for your PC.

**Speed.** The game also times many parts of every tick for a developer overlay (`Analytics.PerformanceTracker`). Turning that off looked promising, but whole matches were not measurably faster.

## 6. Results You Can Trust

- **Use the seed.** The same mod, map, factions, AIs and seed give the same match. Repeating a seed therefore adds no new information. In a small fight, a new seed may not either: two of three seeds gave exactly the same duel. Change the places too.
- **Compare only matches from the same mod version.** Even a change that should not matter can send the same seed down a different path.
- **Compare checksums, not only results.** Set `"checksums": true` in the file, play it twice with `run --all-systems`, and use `./bench.py compare`. If the runs differ, it says from when and in which system. The game can sum up its state for multiplayer: `Battle$$ChecksumSystems` (`0x1830C71C0`) with a `DetailedFletcher32Checksum`, which gives one number per system. As shipped it covers four systems. Switches in `AsyncHuntingConfiguration` raise that to 51; look for names starting with `Checksum_` and also `Chechsum_`. Use the same switches on both sides, because the number for `SpatialSystem` changes when all are on.
- **Swap the sides.** In a scenario, the ground differs from side to side. In a match, on the game's own 2-player maps, one start is often closer to more building plots.

---

## Verification Log

Tested on build `27447005`, on one PC with Linux and Proton.

- **Repeatable.** Six scenarios and a three-minute match were played in separate starts of the game. All were identical in all 51 checksum systems at every line of the log. So were runs with and without the savings from section 5.
- **Tried in the game:** every order in section 4, walls, buildings, upgrades, grenades, a side led by the AI, the live mode, and mistakes in a file. A mistake only stops its own job.
- **One match was played to its end:** an 11-minute win in 62 seconds, plus loading.
- **Interface without graphics:** the 104 in-game tests of a hotkey mod, about 50 matches in two games. 102 passed at least once; the other two need a 1920 x 1080 screen. One timing test failed once in three runs.
- **Not tested:** Windows, and a visible window (graphics were tested with `-batchmode` alone).
- **Measured while developing it:** the savings and step times in section 5, and the crashes from patching `LocalCommandHandler$$Update`, passing a `null` lighting argument and writing to the warning's timer. The savings were also compared over 8 ten-minute matches with all four factions, identical in 51 systems.

**Addresses** were checked against `symbols.tsv`. Multiplayer and maps with more than two players were not tested.
