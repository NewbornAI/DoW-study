# Dawn of War IV: Fast Automated Matches

*How to run AI-against-AI skirmishes without a window, many times faster than real time, for testing mods and AI changes.*

## TL;DR

- **The game can run without graphics**, with Unity's `-batchmode -nographics`, once a plugin skips the drawing code that crashes without a graphics card.
- **Matches ran at about 11 to 17 times real speed** on one desktop PC. A 20-minute match takes about two minutes.
- **The speed comes from calling the game's own update method in a loop**, not from the in-game speed setting.
- **Protect the player profile first.** Otherwise every test match counts toward XP, statistics and achievements.
- **Each running game needs 7 to 10 GB of RAM and practically no VRAM** (about 2 MB).

This is for offline skirmishes only. Unlike most notes here, it describes a setup that has been used for well over a thousand matches, on build `27447005` under Linux and Proton. Windows has not been tried. The plugin itself is not published.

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

## 4. Several Games at Once

- **Give each game its own copy.** Link the large game files and copy only `BepInEx` and `doorstop_config.ini`. Hard-link the program files instead of using symbolic links, because programs find their folder from their own path. Under Proton, each copy also needs its own prefix.
- **RAM per game:** about 7 to 8 GB in 10-minute matches, up to about 10 GB in 40-minute ones. It grows from match to match, so restart the game now and then.
- **VRAM per game:** practically none without graphics. `nvidia-smi` showed about 2 MB per copy, used by Wine rather than the game.
- **Start them one after another.** Loading is the heaviest part.
- **Play many matches per launch.** Reaching the first match takes the better part of a minute; loading the next one takes a few seconds.

## 5. Getting Results You Can Trust

- **Use the seed.** The same mod, map, factions, AIs and seed gave the same match in all 16 pairs checked. Repeating a seed therefore adds no new information.
- **Compare only matches from the same mod version.** Even a change that should not matter can send the same seed down a different path.
- **Swap the starting positions.** On the game's own 2-player maps, one start is often closer to more building plots. In one set of Hard mirror matches, slot 2 won 14 of 17.
- **Don't judge by an early lead.** At 10 minutes, the side with the larger army went on to win only 62% of the time.

---

## Verification Log

- **From running it**: speeds, memory use, repeatability, the graphics comparison, and the crashes from patching `LocalCommandHandler$$Update` and passing a `null` lighting argument.
- **Addresses** checked against `symbols.tsv` for build `27447005`.
- **Not tested**: Windows, multiplayer, and maps with more than two players.
