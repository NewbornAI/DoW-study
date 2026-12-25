# Dawn of War IV — Deep-Dive Performance Engineering Analysis

## TL;DR

- **Why low-end machines bog down:** Shipped `game_settings.xml` already enables `HealthBarChunkUpdate=True` and `CullOverheadUI=true`, but leaves **`UseTimeSlicingForUI=False`**, **`UseTimeslicingForModelInstanceVfx=false`**, **`UseLODForModelInstanceVfx=false`**, **`LimitAnimationBudget=false`**, and **`EnableCorpses=True`**. In addition, the main thread runs unthrottled per-frame loops in `DynamicOverheadInfoModule.OnTimedUpdate` (`0x180A1ACB0`), `HealthBarManager.OnUpdate` (`0x180E203E0`), `MiniMapModuleViewModel.Update` (`0x180AEFAF0`), `ProjectileSystem.NextTick` (`0x180937B20`), `CombatDirector.NextTick` (`0x1808808C0`), and corpse spawning (`0x1808230D0`, `0x1808DE530`).
- **Why high-end multi-core machines still drop FPS:** `Battle.ComputeTick` (`0x1830C0BC0`) runs on **one** dedicated `System.Threading.Thread` (`SimulationThreadRunner._thread` @ `0x30`, `Run` @ `0x18379B180`) at `TickRate = 16 Hz` and is dominated by **three `O(N^2)` / super-linear single-threaded bottlenecks** (all confirmed active in shipped `AvoidanceConfiguration` and `game_settings.xml`):
  1. `AvoidanceSolver.PrepareSpacingAdjustment` (`0x1830F8940`) — `O(N^2)` all-pairs distance + `sqrt` + `atan2` over local group+neighbor agents (`AdjustSpacing=True`, `MaxContacts=4`).
  2. `AvoidanceSolver.PrepareGapFinding` (`0x1830FA280`) — second `O(N^2)` all-pairs distance + `sqrt` loop (`MindTheGaps=True`, `LookAhead=6`).
  3. `CombatSystem.ProcessWeaponsTarget` (`0x183257280`) — nested single-threaded loop over every `DamageModel`, `SpatialSystem.FillEntityIdsInto` (`0x1835A8A00`) results, vision/relationship checks, and `WeaponModel`s.
  Plus `SpatialSystem.Plan` (`0x1835A6270`) rebuilds a managed `ViliWonka.KDTree` from scratch every tick and resolves queries serially (`0x1835A6760`).
- **Immediate Job sync points on the Main Thread:** `BattleView.Interpolate` (`0x1830DB040`, every render frame) calls `CameraCullingLODSystem.ExecuteQuery` (`0x180EDBB90`) and immediately calls `JobHandle.Complete()`; `CoDi_SpatialGrid2.SpatialGrid.BurstedUpdatePreparedActionsForCaching` (`0x180802C80`) schedules Burst jobs and immediately calls `JobHandle.CompleteAll()`.

---

## 1. Low-End Reduction (Lockstep-Safe Presentation & UI Cuts)

All knobs below live in `Configs.Configurations.GameConfiguration` or client-only View/UI classes and **never feed back into `Battle` simulation state**, making them 100% safe in multiplayer lockstep.

### 1.1 `GameConfiguration` Knobs, Shipped Defaults & What They Control
| Knob / Method | Offset / VA | Shipped (`game_settings.xml`) | Effect & Mechanism |
|---|---|---|---|
| `UseTimeSlicingForUI` | `0x2AF` | `False` | Checked by `ListBinding.get_ShouldUseTimeSlicing` (`0x183BDE9F0`) to spread `QueueSlicedFullRefreshTasks` / `QueueAddTasks` / `QueueRemoveTasks` across frames |
| `UseTimeslicingForModelInstanceVfx` | `0x2D5` | `false` | Routes `ModelInstanceVfxController.RequestVisualEffect` (`0x180EF2850`) through `ITimeSlicing` (`0x180EF0130`) instead of immediate `PlayVisualEffect` |
| `UseLODForModelInstanceVfx` | `0x2D6` | `false` | Enables `ModelInstanceVfxController.UpdateLOD` (`0x180EF0D30`) -> `UpdateEffectsVisibility` (`0x180EF0D40`) to despawn distant model VFX |
| `LimitAnimationBudget` / `AnimationMainThreadBudget` | `0x2B1` / `0x2B4` | `false` / `2.5f` | Caps main-thread animation time (initialized to `2.5f` in `GameConfiguration..ctor` @ `0x183935460`) |
| `LOD0CapEnabled` / `LOD0UnitCount` / `LOD0CacheSize` | `0x188` / `0x18C` / `0x190` | `True` / `3` / `16` | Caps simultaneous LOD0 units to `3` and cache size to `16` (`ModelLODFactory.get_LOD0CacheSize` @ `0x180EF5A50`); `ModelFactory.SettingAllowsLOD0` (`0x180EE2D50`) gates LOD0 by settings |
| `CullingRangeModifierLow/Med/High/Ultra` | `0x24C`–`0x258` | `0.8 / 1.0 / 1.25 / 1.5` | Scales `CullingRangeLOD0*`..`LOD5*` (`0x1FC`–`0x248`) passed to `FrustumLODCulling.Query` (`0x1838452C0`) |
| `EnableCorpses` | `0x4F` | `True` (`EnableCorpsePartEntities=False`) | Gates corpse/debris spawning in `ReactionVisualPuppet.SpawnCorpse` (`0x1808230D0`) and `SyncPuppet.TrySpawnCorpse` (`0x1808DE530`) |
| `VFXDisabled`, `MuzzleFlashVFXDisabled`, `ProjectileVFXDisabled`, `ImpactEffectVFXDisabled`, `DecalEffectVFXDisabled`, `SpawnCoDiEncounterDustDisabled`, `DisableCombatDirectorVFX_SFX`, `DisableExplosionVFX` | `0xD9`–`0xE3`, `0x4A`, `0x4C` | `False` | Disables non-gameplay particle/decal/dust spawning on `ProcessVfxSpawnerByEffectManagerSystem.OnUpdate` (`0x1806EBF90`) and `CombatDirector.NextTick` (`0x1808808C0`) |
| `HealthBarChunkUpdate` / `CullOverheadUI` / `ForceComputeChecksumAlwaysActive` | `0x45` / `0x2D4` / `0x103` | `True` / `true` / `False` | **Already optimal in shipped XML** |

### 1.2 Highest-Leverage Main-Thread View/UI Hotspots
1. **Overhead Healthbars (`DynamicOverheadInfoModule` & `HealthBarManager`):**
   - `DynamicOverheadInfoModule.OnTimedUpdate` (`0x180A1ACB0`) calls `RefreshEntities` (`0x180A1ADE0`, iterates all `EntityService.GetKnownEntities`) and `UpdateTransforms` (`0x180A1BD30`, loops all overhead ViewModels calling `HealthBarViewModel.UpdateTransform` / `VisibilityViewModel.Update`) every frame.
   - `HealthBarManager.OnUpdate` (`0x180E203E0`) refreshes camera/selection caches and iterates active healthbar timers every frame (then drains `_subs` at `+0x28`); `HealthBarViewModel.InternalUpdate` (`0x180A0D7C0`) polls `CombatSystemService.GetArmor` and formats strings (`System.Number.FormatSingle`) when armor changes.
   - **Safe Harmony Target:** Throttle `HealthBarManager.OnUpdate` (keeping `_subs.Receive()` drained on skipped frames), `DynamicOverheadInfoModule.RefreshEntities`, and `MiniMapModuleViewModel.Update` (`0x180AEFAF0`) to 15–30 Hz, or call `UIDebugCommandProvider.SetSimpleHealthbars(true)` (`0x1809C6CA0`).
2. **Projectiles, Corpses & CombatDirector VFX:**
   - `ProjectileSystem.NextTick` (`0x180937B20`) iterates all projectiles via `MultiTypeIndexedPool` on the main thread to spawn/remove visual puppets and culling spheres.
   - `CombatDirector.NextTick` (`0x1808808C0`) calls `CoDiVfxEncounter.SetupVfxSpawner` (`0x180897810`) per encounter contact. Disabling `SpawnCoDiEncounterDustDisabled` (`0xE3`) / `DisableCombatDirectorVFX_SFX` (`0x4A`) and `EnableCorpses` (`0x4F`) eliminates large amounts of main-thread GameObject/VFX churn.

---

## 2. High-End Multi-Core Machines: Anatomy of the Simulation Wall

### 2.1 Why Extra CPU Cores Sit Idle
- **Zero managed or `boot.config` core caps:** `Assembly-CSharp.dll` and `KingArt.*.dll` never call `JobsUtility.set_JobWorkerCount` (`0x1854EF590`), `ThreadPool.SetMaxThreads` (`0x183DBF090`), or `ParallelOptions.set_MaxDegreeOfParallelism` (`0x183DC9BB0`). `DawnOfWar4_Data/boot.config` only sets `gfx-threading-mode=6` (SplitJobs enum), `gfx-enable-gfx-jobs=1`, and `gc-max-time-slice=3`.
- **2-thread serialization:** `SimulationThreadRunner.Run` (`0x18379B180`) runs `Battle.ExecuteTick` (`0x1830C09C0`) -> `Battle.ComputeTick` (`0x1830C0BC0`) on a single `System.Threading.Thread`. When `ComputeTick` exceeds the tick interval (`62.5 ms` at `TickRate = 16`), `SimulationThreadRunner.CompleteOperation` (`0x18379B800`) stalls the Unity Main Thread on `_processDone` (`AutoResetEvent` @ `0x28`).

### 2.2 Hotspots Inside `Battle.ComputeTick` (`0x1830C0BC0`)
1. **`AvoidanceSolver` (`O(N^2)` All-Pairs per `NavGroupId` on 1 Thread):**
   - Called from `NavigationSystem.PlanSteering` (`0x1836F5BD0`) / `NavigationSystem.SolveSomething` (`0x1836EE240`) -> `NavigationSystem.ComputeAvoidance` (`0x1836F3380`).
   - `AvoidanceSolver.PrepareSpacingAdjustment` (`0x1830F8940`) runs a nested loop `for i = 0.._nextAgentId-1` / `for j = i+1.._nextAgentId-1`, computing `sqrt(dx^2 + dy^2)` and `atan2(dy, dx)` for every agent pair and calling `AddContact` (`0x1830F8DD0`, `MaxContacts = 4`).
   - `AvoidanceSolver.PrepareGapFinding` (`0x1830FA280`) runs a **second** `O(N^2)` nested loop `for i = 0.._nextAgentId-1` / `for j = 0.._nextAgentId-1`, computing `sqrt(dx^2 + dy^2)` to test `dist <= radius_i + lookAhead + radius_j` (`LookAhead = 6`).
   - Because `ComputeAvoidance` runs per `NavGroupId` over primary + nearby secondary agents + avoidance objects, large late-game melee/choke clumps (`50–150` local agents per group across dozens of groups) amplify `O(N^2)` cost per tick.
2. **`SpatialSystem.Plan` (`0x1835A6270`) & `ProcessSpatialQueries` (`0x1835A6760`):**
   - Clears and rebuilds a managed `DataStructures.ViliWonka.KDTree.KDTree` from scratch every tick (`AddPoint`, `CreateNode`, `MakeBounds`, `SplitNode` — reusing pre-allocated arrays), then executes all `SpatialQuery` objects serially via `ProcessSpatialQuery` (`0x1835A6910`).
3. **`CombatSystem.ProcessWeaponsTarget` (`0x183257280`):**
   - Single-threaded loop over every active `DamageModel`, calling `SpatialSystem.FillEntityIdsInto` (`0x1835A8A00`), iterating all returned entity IDs, checking `BattleSlotsVision.HasVision` and `BattleParticipantSystem.GetRelationship`, and looping over every `WeaponModel` (`CombatSystem.NextWeapon`) to call `WeaponModel.AddTarget`.
4. **Immediate Job Sync Points on Main Thread:**
   - `BattleView.Interpolate` (`0x1830DB040`, every render frame) schedules `CameraCullingLODSystem.ExecuteQuery` (`0x180EDBB90` -> `FrustumLODCulling.Query` @ `0x1838452C0`) and **immediately** calls `JobHandle.Complete()`.
   - `CoDi_SpatialGrid2.SpatialGrid.BurstedUpdatePreparedActionsForCaching` (`0x180802C80`) schedules `SpatialGridActionCaching` Burst jobs and **immediately** calls `JobHandle.CompleteAll()`.

### 2.3 What Can vs. Cannot Be Fixed via Modding
- **Structurally unfixable without source:** Splitting `Battle.ComputeTick` (`0x1830C0BC0`) into a true multi-threaded ECS pipeline (all systems mutate shared `Battle` state and `TypedIndexedPool`s without thread-safe command buffers).
- **Fixable via Harmony + `unsafe` raw pointers (Deterministic!):**
  - `AvoidanceSolver.PrepareSpacingAdjustment` (`0x1830F8940`) and `PrepareGapFinding` (`0x1830FA280`) operate on flat IL2CPP arrays (`Agent[] _agents` @ `0x20`, `Contact[] _contacts` @ `0x18`). Replacing the `O(N^2)` scan with a deterministic **2D uniform spatial hash grid** reduces `O(N^2)` to `O(N)` while preserving exact deterministic contact order when neighbor IDs are sorted ascending.
  - `CameraCullingLODSystem.ExecuteQuery` (`0x180EDBB90`): Must be kicked on **every render frame** (e.g., at the start of `ServiceGame.OnTimedUpdate` @ `0x180F671E0`, **NOT** in `BattleView.NextTick` which only runs at 16 Hz!) and completed in `BattleView.Interpolate` (`0x1830DB040`).

---

## 3. Ranked Engineering Proposals

### Tier 1: Zero-Code Config & Launch Tweaks
- **Launch args / `boot.config`:** `-job-worker-count <N>` (up to `JobWorkerMaximumCount`) for presentation jobs (`FrustumLODCulling`, `CoDi_SpatialGrid2`, VFX, Audio).
- **In-game settings:** Lower Shadows, Volumetric Fog, Model Quality (restricts LOD0 via `ModelFactory.SettingAllowsLOD0` @ `0x180EE2D50`).

### Tier 2: Lockstep-Safe BepInEx Performance Mod (Low-End + General FPS)
1. **Postfix `GameConfiguration.get_MainGameConfig()` (`0x1839342C0`)** (once per loaded config instance, *after* XML deserialization!) to apply a configurable preset:
   - `UseTimeSlicingForUI = true` (`0x2AF`), `UseTimeslicingForModelInstanceVfx = true` (`0x2D5`), `UseLODForModelInstanceVfx = true` (`0x2D6`).
   - `LimitAnimationBudget = true` (`0x2B1`), `AnimationMainThreadBudget = 1.25f` (`0x2B4`).
   - `LOD0UnitCount = 1` (`0x18C`), `EnableCorpses = false` (`0x4F`).
   - Optional "Mass Battle" toggles: `MuzzleFlashVFXDisabled` (`0xDA`), `DecalEffectVFXDisabled` (`0xE0`), `SpawnCoDiEncounterDustDisabled` (`0xE3`).
2. **Prefix throttle on UI ViewModels:**
   - Throttle `HealthBarManager.OnUpdate` (`0x180E203E0`, keeping `_subs.Receive()` active), `DynamicOverheadInfoModule.RefreshEntities` (`0x180A1ADE0`), and `MiniMapModuleViewModel.Update` (`0x180AEFAF0`) to 15–30 Hz.
   - **Risk:** Zero desync risk; purely visual/UI cadence reduction.

### Tier 3: High-End / Skirmish-Only Deep Optimization Prototype
1. **Prefix replacement of `AvoidanceSolver.PrepareSpacingAdjustment` (`0x1830F8940`) & `PrepareGapFinding` (`0x1830FA280`):**
   - Replace the `O(N^2)` double loops with a pre-allocated 2D uniform grid over raw `Agent*` / `Contact*` pointers (`arrayPtr + 0x20`).
   - **Risk:** Safe and high-impact in single-player/skirmish or when all MP peers run the identical mod.
2. **Early-kick `CameraCullingLODSystem.ExecuteQuery` (`0x180EDBB90`):**
   - Kick `ExecuteQuery()` at the start of `ServiceGame.OnTimedUpdate` (`0x180F671E0`, every render frame) and complete the cached `JobHandle` in `BattleView.Interpolate` (`0x1830DB040`).
   - **Risk:** Low (culling is purely visual).

---

## Verification Log (5-Loop Audit)
- **Loop 1 (VA/Offset Audit):** Re-verified all `GameConfiguration`, `AvoidanceSolver`, `Battle`, `BattleView`, and UI ViewModel VAs and offsets against `dump.cs` and Ghidra.
- **Loop 2 (Callee Depth):** Decompiled `NavigationSystem.ComputeAvoidance` (`0x1836F3380`), `NavigationSystem.SolveSomething` (`0x1836EE240`), `AvoidanceSolver.AddContact` (`0x1830F8DD0`), `AvoidanceSolver.AdjustSpacing` (`0x1830F9320`), `KDQuery.Radius` (`0x183C4F090`), `KDTree.Rebuild` (`0x183C4F970`), and `GameConfiguration.get_MainGameConfig` (`0x1839342C0`).
- **Loop 3 (Shipped Data Cross-Check):** Verified `game_settings.xml` (`HealthBarChunkUpdate=True`, `CullOverheadUI=true`, `EnableCorpsePartEntities=False`, `ForceComputeChecksumAlwaysActive=False`, while `UseTimeSlicingForUI=False`, `UseTimeslicingForModelInstanceVfx=false`, `UseLODForModelInstanceVfx=false`, `EnableCorpses=True`) and `config_dat/057EE2B4D497B26D01FD5E489DF29E9B` (`AvoidanceConfiguration`: `LookAhead=6`, `MaxContacts=4`, `AdjustSpacing=True`, `MindTheGaps=True`).
- **Loop 4 (Adversarial Falsification):** Caught and fixed TWO major design bugs from the initial pass:
  1. Postfixing `GameConfiguration..ctor` (`0x183935460`) would be overwritten by XML deserialization -> moved to Postfix `GameConfiguration.get_MainGameConfig()` (`0x1839342C0`).
  2. Early-kicking `CameraCullingLODSystem.ExecuteQuery()` in `BattleView.NextTick` (16 Hz) would break on non-tick render frames -> moved to per-frame `ServiceGame.OnTimedUpdate` (`0x180F671E0`).
- **Loop 5 (Polish):** Updated all tables, call graphs, and proposals with verified shipped defaults and corrected hook points.
