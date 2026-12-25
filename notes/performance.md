# Dawn of War IV — Late-Game Performance & Threading Analysis

## TL;DR

- **No hardcoded 6-core cap in game code or `boot.config`:**
  - Managed assemblies (`Assembly-CSharp.dll`, `KingArt.*.dll`) contain **zero** calls to `JobsUtility.set_JobWorkerCount` (`0x1854EF590`), `JobsUtility.SetJobQueueMaximumActiveThreadCount` (`0x1854EF570`), `ThreadPool.SetMaxThreads` (`0x183DBF090`), or `ParallelOptions.set_MaxDegreeOfParallelism` (`0x183DC9BB0`). `Parallel..cctor` (`0x183DCACA0`) sets `MaxDegreeOfParallelism = -1` (unbounded), and `ThreadPoolGlobals..cctor` (`0x183DBC350`) queries `GetSystemInfo` for logical processor count.
  - Shipped `DawnOfWar4_Data/boot.config` contains `gfx-threading-mode=6` (Unity's native enum for Split Jobs graphics threading—**not** a 6-core CPU cap), `gfx-enable-gfx-jobs=1`, and `gc-max-time-slice=3`, with no `job-worker-count` cap. This likely fueled the "6-core cap" rumor alongside ~6 active threads in Task Manager.
- **Why high-core CPUs still bottleneck:** The engine is gated by **two single-threaded serial pipelines**:
  1. **One Simulation Thread** (`SimulationThreadRunner._thread` @ `0x30`, `Run` @ `0x18379B180`) running `Battle.ComputeTick` (`0x1830C0BC0`) sequentially at `TickRate = 16 Hz` in managed C# (not Unity DOTS/Burst).
  2. **One Unity Main Thread** blocking on `SimulationThreadRunner.CompleteOperation` (`0x18379B800`), then running all `BattleView` sync, UI, healthbars, minimap, VFX spawners, and rendering.
- **What actually uses DOTS/Burst:** Presentation systems (`FrustumLODCulling`, `ProcessVfxSpawnerByEffectManagerSystem`, `DecalSystem`, `CopySourcesJob`, `CollectAudioSourcesJob`) and `CoDi_SpatialGrid2` caching—and even those frequently hit immediate main-thread `JobHandle.Complete()` / `CompleteAll()` sync points.
- **Lockstep-safe fixes:** Launch flags (`-job-worker-count`) only help presentation jobs, not `Battle.ComputeTick`. Real FPS gains without multiplayer desyncs come from enabling client-side `GameConfiguration` presentation knobs that are **off in shipped `game_settings.xml`** (`UseTimeSlicingForUI`, `UseTimeslicingForModelInstanceVfx`, `UseLODForModelInstanceVfx`, `LimitAnimationBudget`/`AnimationMainThreadBudget`, `EnableCorpses = false`, `LOD0UnitCount`) and Harmony throttling of `HealthBarManager.OnUpdate` / `DynamicOverheadInfoModule.RefreshEntities` / `MiniMapModuleViewModel.Update`.

---

## 1. Threading & Core Count Caps

### 1.1 Managed Worker / Thread Pool Configuration & `boot.config`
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

### 1.2 The 2-Thread Architecture (1 Sim Thread + 1 Main Thread)
- **Dedicated Simulation Thread:** `KingArt.CommandStream.Playback.SimulationThreadRunner` (`.ctor` @ `0x18379AE30`, `Run` @ `0x18379B180`) spawns a single `System.Threading.Thread` (`_thread` at offset `0x30`), synchronized with the main thread via two `AutoResetEvent`s (`_tickRequested` @ `0x20`, `_processDone` @ `0x28`).
- **Main-Thread Sync Stall:** `PlaybackBuffer.UpdateLocal` (`0x183799210`) / `UpdateRemote` (`0x1837990C0`) and `SimulationThreadRunner.CompleteOperation` (`0x18379B800`) block the Unity Main Thread waiting on `_processDone` whenever the simulation thread takes longer than the tick budget (`1 / 16 s = 62.5 ms` at shipped `TickRate = 16`, tracked as `_simulationWait` in `PerformanceDebugMode` at offset `0xAF`).

---

## 2. Simulation Bottlenecks (`Battle.ComputeTick` @ `0x1830C0BC0`)

The lockstep simulation is **managed C#**, not Unity DOTS/Burst. While `KingArt.BattleLib.HypEcs.QueryExtensions.InternalForEachParallelAndComplete` (`0x1831413F0`) can fan out across `HypEcs.Table`s via `Parallel.ForWorker`, the heaviest per-tick systems in `Battle.ComputeTick` execute **sequentially on the single `SimulationThreadRunner` thread**:

1. **Per-Tick KDTree Rebuild & Serial Spatial Queries:**
   - `KingArt.BattleLib.Spatial.SpatialSystem.Plan` (`0x1835A6270`) resets and rebuilds a `DataStructures.ViliWonka.KDTree.KDTree` from scratch every tick (`AddPoint`, `CreateNode`, `MakeBounds`, `SplitNode`) across all spatial models (reusing pre-allocated arrays, so low GC overhead, but single-threaded).
   - `SpatialSystem.ProcessSpatialQueries` (`0x1835A6760`) resolves all queued spatial queries sequentially via `ProcessSpatialQuery` (`0x1835A6910`).

2. **Target Acquisition & Weapon Evaluation (`CombatSystem`):**
   - `CombatSystem.PlanInteractions` (`0x183256DD0`) calls `CombatSystem.ProcessWeaponsTarget` (`0x183257280`), then iterates all interaction planners (`+0x2c8`) and all `WeaponModel`s (`+0x1e0`, calling `WeaponModel.FinalizeTargets`).
   - Inside `ProcessWeaponsTarget` (`0x183257280`), for every active `DamageModel`, it queries `SpatialSystem.FillEntityIdsInto` (`0x1835A8A00`), loops over every nearby entity ID, checks `BattleSlotsVision.HasVision` and `BattleParticipantSystem.GetRelationship`, and loops over all `WeaponModel`s on the unit (`CombatSystem.NextWeapon`) calling `WeaponModel.AddTarget`.

3. **Vision / Fog of War Simulation Loops:**
   - `CombatSystem.PlanAwareInteractions` (`0x183246F10`) calls `CombatSystem.ProcessVision` (`0x1832471A0`), and `CombatSystem.ProcessBattleSlotVisions` (`0x183259540`) runs nested single-threaded loops over `WeaponModel`s, `BattleSlot`s, and target `DamageModel`s.

4. **Navigation, Steering & `O(N^2)` Local Avoidance:**
   - `NavigationSystem.UpdatePaths` (`0x1836E6210`), `SpartaSystem.UpdateFightObstacles` (`0x1830EEEF0`), `NavigationSystem.PlanSteering` (`0x1836F5BD0`), `NavigationSystem.SolveSomething` (`0x1836EE240`), and `NavigationSystem.IntegrateSteering` (`0x1836F6900`) all execute sequentially in `ComputeTick`.
   - `NavigationSystem.ComputeAvoidance` (`0x1836F3380`) invokes two `O(N^2)` all-pairs `sqrt` loops (`AvoidanceSolver.PrepareSpacingAdjustment` @ `0x1830F8940` and `PrepareGapFinding` @ `0x1830FA280`), both enabled in shipped `AvoidanceConfiguration` (`AdjustSpacing=True`, `MindTheGaps=True`, `MaxContacts=4`, `LookAhead=6`).
   - `CoDi_SpatialGrid2.SpatialGrid.UpdateGrid` (`0x180804D50`) uses Burst-compiled static kernels (`GetOccupationValue$BurstManaged` @ `0x18094DDD0`, `EnterActionIntoGrid$BurstManaged` @ `0x18094E090`), and `BurstedUpdatePreparedActionsForCaching` (`0x180802C80`) schedules `SpatialGridActionCaching` jobs, **but immediately blocks on `JobHandle.CompleteAll`** in the same call.

5. **Checksum Overhead:**
   - `Battle.ExecuteTick` (`0x1830C09C0`) runs `Battle.ComputeChecksum` (`0x1830C6FA0`) in multiplayer or whenever `GameConfiguration.ForceComputeChecksumAlwaysActive` (offset `0x103`, shipped `False` in `game_settings.xml`) is enabled.

---

## 3. View, Sync & Main-Thread Bottlenecks

On the Unity Main Thread, `BattleView.NextTick` (`0x1830D9A80`, 16 Hz), `BattleView.NextTickBattleSystems` (`0x1830DA160`), `BattleView.NextTickSystemActors` (`0x1830DD7C0`), and `BattleView.Interpolate` (`0x1830DB040`, every render frame) synchronize simulation state to Unity GameObjects, VFX, and UI:

- **Immediate `JobHandle.Complete()` Sync Point:** `BattleView.Interpolate` (`0x1830DB040`) invokes `ICameraCullingSystem.ExecuteQuery()` (`CameraCullingLODSystem.ExecuteQuery` @ `0x180EDBB90` -> `FrustumLODCulling.Query` @ `0x1838452C0`, batch size `64`) and **immediately calls `JobHandle.Complete()`** on the main thread before updating `PuppetSystem`, `ReactionSystem`, `AbilitySystem`, `HeroSystem`, `CombatDirector`, `VehicleSystem`, etc.
- **Per-Unit / Per-Projectile Main-Thread Loops:**
  - `ProjectileSystem.NextTick` (`0x180937B20`) iterates all active projectiles via `MultiTypeIndexedPool` and creates/updates/removes visual puppets and culling spheres on the main thread.
  - `ComponentBasedEntitiesSystem.NextTick` (`0x180EA9970`) processes entity creation/destruction and visual resets on the main thread.
  - `CombatDirector.NextTick` (`0x1808808C0`) updates encounter VFX spawners (`CoDiVfxEncounter.SetupVfxSpawner` @ `0x180897810`) on the main thread.
- **Overhead UI & Minimap:**
  - `DynamicOverheadInfoModule.OnTimedUpdate` (`0x180A1ACB0`) calls `RefreshEntities` (`0x180A1ADE0`) and `UpdateTransforms` (`0x180A1BD30`) every frame.
  - `HealthBarManager.OnUpdate` (`0x180E203E0`) refreshes camera/selection caches and iterates healthbar timers on the main thread every frame.
  - `MiniMapModuleViewModel.Update` (`0x180AEFAF0`) updates minimap indicator collections on the main thread every frame.

---

## 4. Actionable Fixes & Workarounds (Lockstep-Safe)

> **Multiplayer Lockstep Warning:** Never modify `Battle.ComputeTick`, `CombatSystem`, `SpatialSystem`, `NavigationSystem`, `GameConfiguration.TickRate` (`0x3C`), or `MaxWorkUnitsPerCoDiFloodSearch` in multiplayer—these are part of deterministic simulation and will cause checksum desyncs.

### 4.1 Launch Arguments / `boot.config`
- `-job-worker-count <N>` (or `job-worker-count=<N>` in `boot.config`): Adjusts Unity's native Job System worker threads (clamped to `JobWorkerMaximumCount`). Helps presentation jobs (`FrustumLODCulling`, `ProcessVfxSpawnerByEffectManagerSystem`, `DecalSystem`, `CollectAudioSourcesJob`, `CoDi_SpatialGrid2` caching), **but does not speed up `Battle.ComputeTick`**.

### 4.2 Safe Client-Side `GameConfiguration` Tweaks (Verified Against Shipped `game_settings.xml`)
All fields below live in `Configs.Configurations.GameConfiguration` and affect **only client presentation**. Note which ones are **actually off/high in shipped `game_settings.xml`**:

| Field | Offset | Shipped (`game_settings.xml`) | Recommended Value / Effect |
|---|---|---|---|
| `UseTimeSlicingForUI` | `0x2AF` | `False` | `true` — enables `ListBinding` time-slicing (`0x183BDE9F0`) |
| `UseTimeslicingForModelInstanceVfx` | `0x2D5` | `false` | `true` — routes `ModelInstanceVfxController.RequestVisualEffect` (`0x180EF2850`) via `ITimeSlicing` |
| `UseLODForModelInstanceVfx` | `0x2D6` | `false` | `true` — enables LOD culling for model VFX (`0x180EF0D30`) |
| `LimitAnimationBudget` / `AnimationMainThreadBudget` | `0x2B1` / `0x2B4` | `false` (default) / `2.5f` | `true` / `1.0f`–`1.5f` — caps main-thread animation time |
| `LOD0UnitCount` | `0x18C` | `3` (`LOD0CapEnabled=True`) | `1`–`2` — reduces simultaneous LOD0 units |
| `CullingRangeModifierLow/Med/High/Ultra` | `0x24C`–`0x258` | `0.8 / 1.0 / 1.25 / 1.5` | Lower multipliers to push units to cheaper LODs sooner |
| `EnableCorpses` | `0x4F` | `True` (`EnableCorpsePartEntities` already `False`) | `false` — eliminates persistent late-game corpse entities |
| `MuzzleFlashVFXDisabled` / `ProjectileVFXDisabled` / `ImpactEffectVFXDisabled` / `DecalEffectVFXDisabled` / `SpawnCoDiEncounterDustDisabled` / `DisableCombatDirectorVFX_SFX` / `DisableExplosionVFX` | `0xDA`, `0xDB`, `0xDF`, `0xE0`, `0xE3`, `0x4A`, `0x4C` | `False` | `true` in massive battles to cut main-thread VFX spawner & GPU load |
| *(Already optimal in shipped XML)* | `0x45`, `0x2D4`, `0x4E`, `0x103` | `HealthBarChunkUpdate=True`, `CullOverheadUI=true`, `EnableCorpsePartEntities=False`, `ForceComputeChecksumAlwaysActive=False` | No change needed |

### 4.3 Safe BepInEx Harmony Patch Ideas
1. **Postfix `GameConfiguration.get_MainGameConfig()` (`0x1839342C0`):** Apply presentation flags once *after* `game_settings.xml` deserialization (do **not** Postfix `GameConfiguration..ctor`, which XML loading overwrites).
2. **Throttle UI ViewModel `Update` loops:** Prefix-throttle `HealthBarManager.OnUpdate` (`0x180E203E0`, keeping `_subs.Receive()` drained), `DynamicOverheadInfoModule.RefreshEntities` (`0x180A1ADE0`), and `MiniMapModuleViewModel.Update` (`0x180AEFAF0`) to 15–30 Hz.
3. **Simple Healthbars:** Call `UIDebugCommandProvider.SetSimpleHealthbars(true)` (`0x1809C6CA0`).

---

## Verification Log (5-Loop Audit)
- **Loop 1 (VA/Offset Audit):** Re-verified all VAs and field offsets across `Battle`, `BattleView`, `SimulationThreadRunner`, `GameConfiguration`, `SpatialSystem`, `CombatSystem`, `AvoidanceSolver`, and UI ViewModels against `dump.cs` and Ghidra.
- **Loop 2 (Callee Depth):** Inspected the second half of `Battle.ComputeTick` (`0x1830C0BC0`) previously truncated by `head -n 120`, adding `NavigationSystem.PlanSteering` (`0x1836F5BD0`), `SolveSomething` (`0x1836EE240`), and `IntegrateSteering` (`0x1836F6900`). Decompiled `GameConfiguration.get_MainGameConfig` (`0x1839342C0`) to trace XML lazy-loading.
- **Loop 3 (Shipped Data Cross-Check):** Checked `DawnOfWar4_Data/boot.config` (discovered `gfx-threading-mode=6` and `gc-max-time-slice=3`), `game_settings.xml` (caught that `HealthBarChunkUpdate`, `CullOverheadUI`, `EnableCorpsePartEntities`, and `ForceComputeChecksumAlwaysActive` are already at their optimal values in shipped XML), and `config_dat/057EE2B4D497B26D01FD5E489DF29E9B` (`AvoidanceConfiguration`: `MaxContacts=4`, `LookAhead=6`, `AdjustSpacing=True`, `MindTheGaps=True`).
- **Loop 4 (Adversarial Falsification):** Caught and fixed the `GameConfiguration..ctor` Harmony Postfix bug (overwritten by XML deserialization -> moved to `get_MainGameConfig` Postfix) and confirmed no managed or `boot.config` 6-core cap exists.
- **Loop 5 (Polish):** Updated all tables and recommendations to reflect shipped defaults vs. genuinely actionable overrides.
