> **This page has moved.** The current version is in dow-STC: [notes/game/performance.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/notes/game/performance.md). This copy is no longer updated.

# Dawn of War IV — Engine & Performance

*How the game splits its work across threads, what slows down big battles, and which settings affect it.*

## TL;DR

- **Extra CPU cores mostly sit idle.** The whole simulation runs on one thread and Unity's main thread waits for it, so two threads set the pace. There is no hidden "6-core cap": `gfx-threading-mode=6` in `boot.config` is a Unity graphics mode, not a core count.
- **Big battles slow the simulation** mainly through unit avoidance (compares every pair of units in a group, twice), target selection, and a spatial tree rebuilt from scratch every tick.
- **The main thread** is loaded by healthbars, the minimap, projectiles, corpses and effects, all updated without throttling.
- **Several optimizations exist but are switched off** in the shipped settings, including UI time slicing, distance culling for model effects, and the animation budget. Corpses are on.
- **The simulation can't simply be split across threads by a mod**, because its systems all change shared `Battle` state directly.

Apart from the tick times in [section 2](#2-simulation-bottlenecks-battlecomputetick--0x1830c0bc0), everything here comes from reading code, not from profiling. A mod plan based on it is in the [performance mod design](../mod-designs/performance.md).

---

## 1. Threads and Ticks

### 1.1 No Core Cap
- The managed assemblies (`Assembly-CSharp.dll`, `KingArt.*.dll`) never call `JobsUtility.SetJobQueueMaximumActiveThreadCount` (`0x1854EF570`), `ThreadPool.SetMaxThreads` (`0x183DBF090`) or `ParallelOptions.set_MaxDegreeOfParallelism` (`0x183DC9BB0`).
- Searching all non-`mscorlib` assemblies in `GameAssembly.dll` shows `JobsUtility.set_JobWorkerCount` (`0x1854EF590`) and `JobsUtility.get_JobWorkerMaximumCount` (`0x1854EF580`) are only referenced by the developer debug overlay `PerformanceDebugMode.DrawJobs` (`0x180712A40`), which exposes an ImGui slider from `0` to `JobWorkerMaximumCount`.
- `System.Threading.Tasks.Parallel..cctor` (`0x183DCACA0`) initializes default `ParallelOptions.MaxDegreeOfParallelism` to `-1` (`0xffffffff`).
- `System.Threading.ThreadPoolGlobals..cctor` (`0x183DBC350`) initializes the managed thread pool worker count from Win32 `GetSystemInfo`.
- Shipped `DawnOfWar4_Data/boot.config` contents:
  ```ini
  gfx-enable-gfx-jobs=1
  gfx-threading-mode=6
  wait-for-native-debugger=0
  hdr-display-enabled=0
  gc-max-time-slice=3
  ```
  `gfx-threading-mode=6` is Unity's graphics threading mode enum (`SplitJobs`), not a 6-core limit; `gc-max-time-slice=3` caps incremental GC to 3 ms/frame.

### 1.2 One Simulation Thread, One Main Thread
- **Dedicated Simulation Thread:** `KingArt.CommandStream.Playback.SimulationThreadRunner` (`.ctor` @ `0x18379AE30`, `Run` @ `0x18379B180`) spawns a single `System.Threading.Thread` (`_thread` at offset `0x30`), synchronized with the main thread via two `AutoResetEvent`s (`_tickRequested` @ `0x20`, `_processDone` @ `0x28`).
- **Main-Thread Sync Stall:** `PlaybackBuffer.UpdateLocal` (`0x183799210`) / `UpdateRemote` (`0x1837990C0`) and `SimulationThreadRunner.CompleteOperation` (`0x18379B800`) block the Unity Main Thread waiting on `_processDone` whenever the simulation thread takes longer than the tick budget (`1 / 16 s = 62.5 ms` at shipped `TickRate = 16`, tracked as `_simulationWait` in `PerformanceDebugMode` at offset `0xAF`).
- **What does use DOTS/Burst:** Presentation systems (`FrustumLODCulling`, `ProcessVfxSpawnerByEffectManagerSystem`, `DecalSystem`, `CopySourcesJob`, `CollectAudioSourcesJob`) and `CoDi_SpatialGrid2` caching—and even those frequently hit immediate main-thread `JobHandle.Complete()` / `CompleteAll()` sync points.

### 1.3 Lockstep, Command Recording and Replays
- Simulation tick rate is centralized in `GameConfiguration.TickRate` (`+0x3C`, shipped `16` ticks/sec).
- `Battle$$ProcessCommand` (`0x1830C06C0`) dispatches commands to registered executors and, if `GameConfiguration.RecordReplay` (`+0x44`, shipped `True`) is enabled, writes every command to `CommandHistory` (`KingArt.CommandStream.Control.CommandHistory$$Write`).
- `Battle$$ProcessCommand` supports replacing an operator mid-match (`_replaceOperatorId` at `+0x2E0`): once triggered (`+0x2E4`), it clears the replaced operator's command state and ignores further commands from that operator ID.

### 1.4 Command-Line Flags (`Dow4.CommandLine.dll`)
`Assets.Code.CommandLineArguments$$.cctor` (`0x1810DFC10`, `dump.cs` line 939820+) can parse 17 arguments via `ParseArgument` (`0x1810E0BD0`), **but only if the `CommandLineArguments` feature flag is on**. It first calls `FeatureFlagConfig.IsFlagEnabled` (`0x18392DC50`) with that name and returns without reading the command line when the answer is no. The flags come from `flags.bin` in the install folder, which is encrypted and signed, so whether the retail game turns this one on is unknown. Don't count on these arguments until `FeatureFlag.Enabled("CommandLineArguments")` (`0x18392D7E0`) has been seen to return `true` in a running game.
- **Debug / Sync**: `Debug`, `AsyncDebug`, `DisableAsyncDetection`, `MaxUnacknowledgedTicks`, `WriteFieldsForStringWriter`
- **Testing / QA**: `AutoTest`, `Benchmark`, `PerformanceCheck`, `MockAuth`, `TestJobProvider`
- **Mode / Tooling**: `PresentationMode`, `ReviewMode`, `MayEditRootSchemes`, `ShowSettingKeys`
- **Rendering / Assets**: `HighTextureResMode`, `LowTextureResMode`, `LightBakingMode`

---

## 2. Simulation Bottlenecks (`Battle.ComputeTick` @ `0x1830C0BC0`)

The lockstep simulation is **managed C#**, not Unity DOTS/Burst. While `KingArt.BattleLib.HypEcs.QueryExtensions.InternalForEachParallelAndComplete` (`0x1831413F0`) can fan out across `HypEcs.Table`s via `Parallel.ForWorker`, the heaviest per-tick systems in `Battle.ComputeTick` execute **sequentially on the single `SimulationThreadRunner` thread**.

**Measured tick times** (by [narfman0/dow4-notes](https://github.com/narfman0/dow4-notes), AI-only matches on one PC, not repeated here): median 8 ms and 95th percentile 9.5 ms on an 8-player map over 3 minutes; 9.9 ms and 13.9 ms over a full 6-player match. The budget is 62.5 ms per tick, so on that PC the simulation had plenty of room at normal speed. The list below is where the time should go according to the code, not proof that it causes slowdowns; slower CPUs and very large fights have not been measured.

1. **Per-Tick KDTree Rebuild & Serial Spatial Queries:**
   - `KingArt.BattleLib.Spatial.SpatialSystem.Plan` (`0x1835A6270`) resets and rebuilds a `DataStructures.ViliWonka.KDTree.KDTree` from scratch every tick (`AddPoint`, `CreateNode`, `MakeBounds`, `SplitNode`) across all spatial models. It reuses pre-allocated arrays (`+0x18`, `+0x30`), and `KDTree.Rebuild` (`0x183C4F970`) and `KDQuery.Radius` (`0x183C4F090`) reuse their buffers too, so garbage collection is not the problem; running on one thread is.
   - `SpatialSystem.ProcessSpatialQueries` (`0x1835A6760`) resolves all queued spatial queries sequentially via `ProcessSpatialQuery` (`0x1835A6910`).

2. **Target Acquisition & Weapon Evaluation (`CombatSystem`):**
   - `CombatSystem.PlanInteractions` (`0x183256DD0`) calls `CombatSystem.ProcessWeaponsTarget` (`0x183257280`), then iterates all interaction planners (`+0x2c8`) and all `WeaponModel`s (`+0x1e0`, calling `WeaponModel.FinalizeTargets`).
   - Inside `ProcessWeaponsTarget` (`0x183257280`), for every active `DamageModel`, it queries `SpatialSystem.FillEntityIdsInto` (`0x1835A8A00`), loops over every nearby entity ID, checks `BattleSlotsVision.HasVision` and `BattleParticipantSystem.GetRelationship`, and loops over all `WeaponModel`s on the unit (`CombatSystem.NextWeapon`) calling `WeaponModel.AddTarget`.

3. **Vision / Fog of War Simulation Loops:**
   - `CombatSystem.PlanAwareInteractions` (`0x183246F10`) calls `CombatSystem.ProcessVision` (`0x1832471A0`), and `CombatSystem.ProcessBattleSlotVisions` (`0x183259540`) runs nested single-threaded loops over `WeaponModel`s, `BattleSlot`s, and target `DamageModel`s.

4. **Navigation, Steering & `O(N^2)` Local Avoidance:**
   - `NavigationSystem.UpdatePaths` (`0x1836E6210`), `SpartaSystem.UpdateFightObstacles` (`0x1830EEEF0`), `NavigationSystem.PlanSteering` (`0x1836F5BD0`), `NavigationSystem.SolveSomething` (`0x1836EE240`), and `NavigationSystem.IntegrateSteering` (`0x1836F6900`) all execute sequentially in `ComputeTick`.
   - `NavigationSystem.ComputeAvoidance` (`0x1836F3380`) runs once per `NavGroupId` and compares every pair of agents twice. Both passes are enabled in the shipped `AvoidanceConfiguration` (`AdjustSpacing=True`, `MindTheGaps=True`, `MaxContacts=4`, `LookAhead=6`):
     - `AvoidanceSolver.PrepareSpacingAdjustment` (`0x1830F8940`): `sqrt` and `atan2` for each pair `j > i`, then `AddContact` (`0x1830F8DD0`).
     - `AvoidanceSolver.PrepareGapFinding` (`0x1830FA280`): `sqrt` for each pair, testing `dist <= radius_i + lookAhead + radius_j`.
     - The cost grows fastest in big melees and choke points, where a group plus its neighbors and avoidance objects can reach an estimated `50–150` agents.
   - `CoDi_SpatialGrid2.SpatialGrid.UpdateGrid` (`0x180804D50`) uses Burst-compiled static kernels (`GetOccupationValue$BurstManaged` @ `0x18094DDD0`, `EnterActionIntoGrid$BurstManaged` @ `0x18094E090`), and `BurstedUpdatePreparedActionsForCaching` (`0x180802C80`) schedules `SpatialGridActionCaching` jobs, **but immediately blocks on `JobHandle.CompleteAll`** in the same call.

5. **Checksum Overhead:**
   - `Battle.ExecuteTick` (`0x1830C09C0`) runs `Battle.ComputeChecksum` (`0x1830C6FA0`) in multiplayer or whenever `GameConfiguration.ForceComputeChecksumAlwaysActive` (offset `0x103`, shipped `False` in `game_settings.xml`) is enabled.

---

## 3. Main-Thread Bottlenecks

On the Unity Main Thread, `BattleView.NextTick` (`0x1830D9A80`, 16 Hz), `BattleView.NextTickBattleSystems` (`0x1830DA160`), `BattleView.NextTickSystemActors` (`0x1830DD7C0`), and `BattleView.Interpolate` (`0x1830DB040`, every render frame) synchronize simulation state to Unity GameObjects, VFX, and UI:

- **Immediate `JobHandle.Complete()` Sync Point:** `BattleView.Interpolate` (`0x1830DB040`) invokes `ICameraCullingSystem.ExecuteQuery()` (`CameraCullingLODSystem.ExecuteQuery` @ `0x180EDBB90` -> `FrustumLODCulling.Query` @ `0x1838452C0`, batch size `64`) and **immediately calls `JobHandle.Complete()`** on the main thread before updating `PuppetSystem`, `ReactionSystem`, `AbilitySystem`, `HeroSystem`, `CombatDirector`, `VehicleSystem`, etc.
- **Per-Unit / Per-Projectile Main-Thread Loops:**
  - `ProjectileSystem.NextTick` (`0x180937B20`) iterates all active projectiles via `MultiTypeIndexedPool` and creates/updates/removes visual puppets and culling spheres on the main thread.
  - `ComponentBasedEntitiesSystem.NextTick` (`0x180EA9970`) processes entity creation/destruction and visual resets on the main thread.
  - `CombatDirector.NextTick` (`0x1808808C0`) updates encounter VFX spawners (`CoDiVfxEncounter.SetupVfxSpawner` @ `0x180897810`) on the main thread.
- **Corpses**: `ReactionVisualPuppet.SpawnCorpse` (`0x1808230D0`) and `SyncPuppet.TrySpawnCorpse` (`0x1808DE530`) add objects that stay for the rest of the battle.
- **Overhead UI & Minimap:**
  - `DynamicOverheadInfoModule.OnTimedUpdate` (`0x180A1ACB0`) calls `RefreshEntities` (`0x180A1ADE0`, loops over all `EntityService.GetKnownEntities`) and `UpdateTransforms` (`0x180A1BD30`, loops over all overhead view models) every frame.
  - `HealthBarManager.OnUpdate` (`0x180E203E0`) refreshes camera/selection caches and iterates healthbar timers on the main thread every frame. `HealthBarViewModel.InternalUpdate` (`0x180A0D7C0`) also polls `CombatSystemService.GetArmor` and formats strings when armor changes.
  - `MiniMapModuleViewModel.Update` (`0x180AEFAF0`) updates minimap indicator collections on the main thread every frame.

---

## 4. Settings That Affect Performance

All of these are in `Configs.Configurations.GameConfiguration` and only affect what the player sees, not the simulation.

| Setting | Offset | Shipped | What it does |
|---|---|---|---|
| `UseTimeSlicingForUI` | `0x2AF` | `False` | Lets `ListBinding.get_ShouldUseTimeSlicing` (`0x183BDE9F0`) spread `QueueSlicedFullRefreshTasks` / `QueueAddTasks` / `QueueRemoveTasks` across frames |
| `UseTimeslicingForModelInstanceVfx` | `0x2D5` | `false` | Routes `ModelInstanceVfxController.RequestVisualEffect` (`0x180EF2850`) through `ITimeSlicing` (`0x180EF0130`) instead of playing effects immediately |
| `UseLODForModelInstanceVfx` | `0x2D6` | `false` | `ModelInstanceVfxController.UpdateLOD` (`0x180EF0D30`) -> `UpdateEffectsVisibility` (`0x180EF0D40`) removes distant model effects |
| `LimitAnimationBudget` / `AnimationMainThreadBudget` | `0x2B1` / `0x2B4` | `false` (default) / `2.5f` | Caps main-thread animation time per frame (the `2.5f` is set in `GameConfiguration..ctor` @ `0x183935460`) |
| `LOD0CapEnabled` / `LOD0UnitCount` / `LOD0CacheSize` | `0x188` / `0x18C` / `0x190` | `True` / `3` / `16` | Limits how many units use the most detailed model (`ModelLODFactory.get_LOD0CacheSize` @ `0x180EF5A50`). `ModelFactory.SettingAllowsLOD0` (`0x180EE2D50`) also ties LOD0 to the graphics settings |
| `CullingRangeModifierLow/Med/High/Ultra` | `0x24C`–`0x258` | `0.8 / 1.0 / 1.25 / 1.5` | Scales `CullingRangeLOD0*`..`LOD5*` (`0x1FC`–`0x248`) passed to `FrustumLODCulling.Query` (`0x1838452C0`). Lower values switch to cheaper models sooner |
| `EnableCorpses` | `0x4F` | `True` | Allows corpses and debris in `ReactionVisualPuppet.SpawnCorpse` (`0x1808230D0`) and `SyncPuppet.TrySpawnCorpse` (`0x1808DE530`) |
| `VFXDisabled`, `MuzzleFlashVFXDisabled` (`0xDA`), `ProjectileVFXDisabled` (`0xDB`), `ImpactEffectVFXDisabled` (`0xDF`), `DecalEffectVFXDisabled` (`0xE0`), `SpawnCoDiEncounterDustDisabled` (`0xE3`), `DisableCombatDirectorVFX_SFX` (`0x4A`), `DisableExplosionVFX` (`0x4C`) | `0xD9`–`0xE3`, `0x4A`, `0x4C` | `False` | Setting one to `true` skips that effect in `ProcessVfxSpawnerByEffectManagerSystem.OnUpdate` (`0x1806EBF90`) or `CombatDirector.NextTick` (`0x1808808C0`) |
| `HealthBarChunkUpdate` / `CullOverheadUI` / `EnableCorpsePartEntities` / `ForceComputeChecksumAlwaysActive` | `0x45` / `0x2D4` / `0x4E` / `0x103` | `True` / `true` / `False` / `False` | Already at their fastest values |

Two other levers need no mod:
- **`-job-worker-count <N>`** (or `job-worker-count=<N>` in `boot.config`) changes the number of Unity job workers, up to `JobWorkerMaximumCount`. It can help presentation jobs (`FrustumLODCulling`, `DecalSystem`, `CollectAudioSourcesJob`, `ProcessVfxSpawnerByEffectManagerSystem`, `CoDi_SpatialGrid2` caching). It **does not** speed up `Battle.ComputeTick`.
- **In-game settings**: lower Shadows, Volumetric Fog and Model Quality (which restricts LOD0).

> **Multiplayer:** never change `Battle.ComputeTick`, `CombatSystem`, `SpatialSystem`, `NavigationSystem`, `TickRate` (`0x3C`) or `MaxWorkUnitsPerCoDiFloodSearch`. They are part of the simulation, and players will desync.

---

## Verification Log
- **Core-cap rumor**: searched the managed assemblies and `boot.config`. No cap was found.
- **Followed into called methods**: the second half of `Battle.ComputeTick`, `NavigationSystem.SolveSomething` and `ComputeAvoidance`, `AvoidanceSolver.AddContact` and `AdjustSpacing` (`0x1830F9320`), the KD-tree rebuild and query, and `GameConfiguration.get_MainGameConfig` (`0x1839342C0`).
- **Corrected after a review by [narfman0/dow4-notes](https://github.com/narfman0/dow4-notes)**: the command-line arguments sit behind a feature flag (confirmed in the disassembly of `CommandLineArguments..cctor`), and measured tick times were added.
- **Checked against shipped files**: `game_settings.xml`, `boot.config`, and `AvoidanceConfiguration` (`config_dat/057EE2B4D497B26D01FD5E489DF29E9B`).
