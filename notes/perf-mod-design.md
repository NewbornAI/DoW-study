# Dawn of War IV — `DoW4Perf` BepInEx IL2CPP Mod Design Spec

## TL;DR

- **Il2CppInterop feasibility confirmed:** All 24 target symbols across `KingArt.GameConfig.Public.dll` (10/10), `Assembly-CSharp.dll` (8/8), and `KingArt.BattleLib.Public.dll` (6/6) were verified directly inside `<GameDir>/BepInEx/interop/`.
- **Tier 1 (Lockstep-Safe Presentation & UI):**
  - **CRITICAL FIX from audit:** Hook `[HarmonyPostfix]` on `GameConfiguration.get_MainGameConfig()` (`0x1839342C0`) — **NOT** `GameConfiguration..ctor` (`0x183935460`), because XML deserialization from `game_settings.xml` runs *after* `.ctor` and would overwrite `.ctor` Postfix mutations.
  - Throttle `HealthBarManager.OnUpdate` (`0x180E203E0`, keeping `_subs.Receive()` drained), `DynamicOverheadInfoModule.RefreshEntities` (`0x180A1ADE0`), and `MiniMapModuleViewModel.Update` (`0x180AEFAF0`) cleanly with non-generic Harmony Prefixes.
  - Early-kick `CameraCullingLODSystem.ExecuteQuery` (`0x180EDBB90`) on **every render frame** in `ServiceGame.OnTimedUpdate` (`0x180F671E0`), **NOT** `BattleView.NextTick` (which only runs at `TickRate = 16 Hz`).
- **Tier 2 (`AvoidanceSolver` `O(N^2) -> O(N)`):** Both `PrepareSpacingAdjustment` (`0x1830F8940`) and `PrepareGapFinding` (`0x1830FA280`) are confirmed **active** in shipped `AvoidanceConfiguration` (`AdjustSpacing=True`, `MindTheGaps=True`, `MaxContacts=4`, `LookAhead=6`). Their flat IL2CPP arrays (`Agent[]` @ `0x20`, `40` bytes/elem; `Contact[]` @ `0x18`, `12` bytes/elem) have been verified byte-for-byte against Ghidra offsets so `unsafe` raw pointers (`arrayPtr + 0x20`) bypass all Il2CppInterop marshaling overhead.

---

## 1. Lockstep-Safe Presentation & UI Tier (MP + SP + Low-End)

### 1.1 `Configs.Configurations.GameConfiguration` (`KingArt.GameConfig.Public.dll`)
Verified in `BepInEx/interop/KingArt.GameConfig.Public.dll` (`get_MainGameConfig` and all setters present). Hook `[HarmonyPostfix]` on `GameConfiguration.get_MainGameConfig()` (`0x1839342C0`), guarded by a static `GameConfiguration _lastPatched` reference check so it runs once per loaded config *after* `game_settings.xml` deserialization:

| Property / Setter | Offset | Shipped (`game_settings.xml`) | Recommended Preset | Notes |
|---|---|---|---|---|
| `UseTimeSlicingForUI` | `0x2AF` | `False` | `true` | Enables `ListBinding.get_ShouldUseTimeSlicing` (`0x183BDE9F0`) |
| `UseTimeslicingForModelInstanceVfx` | `0x2D5` | `false` | `true` | Routes `ModelInstanceVfxController.RequestVisualEffect` (`0x180EF2850`) via `ITimeSlicing` |
| `UseLODForModelInstanceVfx` | `0x2D6` | `false` | `true` | Enables `ModelInstanceVfxController.UpdateLOD` (`0x180EF0D30`) |
| `LimitAnimationBudget` | `0x2B1` | `false` (default) | `true` | Enables main-thread animation budget cap |
| `AnimationMainThreadBudget` | `0x2B4` | `2.5f` | `1.25f` | Caps ms spent on main-thread animation per frame |
| `LOD0UnitCount` | `0x18C` | `3` | `1` or `2` | Reduces simultaneous high-poly LOD0 units (`LOD0CapEnabled` already `True`) |
| `EnableCorpses` | `0x4F` | `True` | `false` | Skips `ReactionVisualPuppet.SpawnCorpse` (`0x1808230D0`) & `SyncPuppet.TrySpawnCorpse` (`0x1808DE530`) |
| `MuzzleFlashVFXDisabled` / `DecalEffectVFXDisabled` / `SpawnCoDiEncounterDustDisabled` | `0xDA`, `0xE0`, `0xE3` | `False` | `true` (Low-end / Mass-Battle mode) | Cuts main-thread VFX/decal spawning |
| *(Already optimal in shipped XML)* | `0x45`, `0x2D4`, `0x4E`, `0x103` | `HealthBarChunkUpdate=True`, `CullOverheadUI=true`, `EnableCorpsePartEntities=False`, `ForceComputeChecksumAlwaysActive=False` | Leave as-is | No override needed |

### 1.2 Clean Harmony UI/View Hooks (`Assembly-CSharp.dll`)
All methods below are concrete, non-generic instance methods verified in `BepInEx/interop/Assembly-CSharp.dll`:

1. **`KingArt.Health.HealthBarManager.OnUpdate(UpdateInfo)` (`0x180E203E0`):**
   - **Hook:** `[HarmonyPrefix]` with a frame-skip or `Time.unscaledTime` accumulator (20–30 Hz).
   - **Critical caveat:** On skipped frames, still call `__instance._subs?.Receive()` (field `+0x28`) so healthbar spawn/remove `MessageStream` events do not back up across frames.
2. **`KingArt.UI.ViewModels.DynamicOverheadInfoModule.RefreshEntities()` (`0x180A1ADE0`):**
   - **Hook:** `[HarmonyPrefix]` throttled to ~10–15 Hz. `UpdateTransforms` (`0x180A1BD30`) remains at full rate (or 30 Hz) so bars track camera smoothly.
3. **`KingArt.UI.DataBindingItems.InGameHud.MiniMapModuleViewModel.Update(UpdateInfo)` (`0x180AEFAF0`):**
   - **Hook:** `[HarmonyPrefix]` throttled to 15–20 Hz. Purely visual; zero gameplay impact.
4. **`Assets.Code.Application.DebugCommands.UIDebugCommandProvider.SetSimpleHealthbars(bool)` (`0x1809C6CA0`):**
   - Can be invoked once on battle start to enable simplified healthbars.

### 1.3 Early-Kick `CameraCullingLODSystem.ExecuteQuery` (`0x180EDBB90`)
- `BattleView.Interpolate` (`0x1830DB040`) runs **every render frame (60–144+ Hz)** and calls `ICameraCullingSystem.ExecuteQuery()` immediately followed by `JobHandle.Complete()`.
- **Correct Hook:** Kick `ExecuteQuery()` in a `[HarmonyPrefix]` on `KingArt.Application.ServiceGame.OnTimedUpdate(UpdateInfo)` (`0x180F671E0`, which runs every render frame before `BattleView.Interpolate`), cache the `JobHandle`, and return that cached handle when `BattleView.Interpolate` calls `ExecuteQuery()`. (**Do NOT** kick in `BattleView.NextTick`, which only runs at `TickRate = 16 Hz`.)

---

## 2. High-End Simulation Tier: `AvoidanceSolver` `O(N^2) -> O(N)`

### 2.1 Call Context & Exact Ghidra-Verified Memory Layout
`NavigationSystem.ComputeAvoidance(NavGroupId)` (`0x1836F3380`, called from `NavigationSystem.SolveSomething` @ `0x1836EE240`) runs **per `NavGroupId`**:
1. Calls `AvoidanceSolver.Prepare(maxAgents, maxContacts, maxConstraints)` (`0x1830F8520`), using shipped `AvoidanceConfiguration` (`config_dat/057EE2B4D497B26D01FD5E489DF29E9B`): `MaxContacts = 4`, `LookAhead = 6`, `AdjustSpacing = True`, `MindTheGaps = True`.
2. Adds primary group agents, secondary nearby agents, and avoidance objects via `AddAgent` (`0x1830F8710`).
3. Calls `PrepareSpacingAdjustment(maxContacts)` (`0x1830F8940`) -> `AdjustSpacing` (`0x1830F9320`).
4. Resets `Agent.ContactCount = 0` on all agents (`agent + 0x18`), clears `_contacts`, then calls `PrepareGapFinding(lookAhead)` (`0x1830FA280`) -> `FindTheGaps` (`0x1830FA6C0`).

**Byte-for-Byte Verified IL2CPP Layout (`KingArt.BattleLib.Public.dll`):**
- `AvoidanceSolver` fields:
  - `+0x10`: `int _maxContacts`
  - `+0x18`: `Contact[] _contacts` (`Il2CppArray*`: length at `+0x18`, data at `+0x20`)
  - `+0x20`: `Agent[] _agents` (`Il2CppArray*`: length at `+0x18`, data at `+0x20`)
  - `+0x28`: `int _nextAgentId` (active agent count `N`)
- `AvoidanceSolver.Agent` (`40` bytes = `0x28`, verified against Ghidra offsets in `0x1830F8940`, `0x1830FA280`, `0x1830F8DD0`):
  - `+0x00`: `float posX`, `+0x04`: `float posY` (`Vectrics.Vector2D _position` — Ghidra: `lVar16 + 0x20 + lVar13`, `lVar16 + 0x24 + lVar13`)
  - `+0x08`: `float velX`, `+0x0C`: `float velY` (`Vectrics.Vector2D _velocity` — Ghidra: `Agent__get_Velocity(lVar13 + 0x20 + idx * 0x28)`)
  - `+0x10`: `float Radius` (Ghidra: `lVar15 + 0x30 + lVar14`)
  - `+0x14`: `int Flags` (`AgentFlags`, bit `0` = `IsPrimary`, non-primary check `(Flags & 1) == 0` — Ghidra: `lVar16 + 0x34 + lVar13`)
  - `+0x18`: `int ContactCount` (Ghidra: `lVar2 + 0x38 + idx * 0x28`)
  - `+0x1C`: `int Priority` (`AvoidancePrio`)
  - `+0x20`: `byte AdjustSpacing` (Ghidra: `lVar16 + 0x40 + lVar13`)
  - `+0x21`: `byte MindTheGaps` (Ghidra: `lVar15 + 0x41 + lVar14`)
  - `+0x24`: `int State` (`DebugState`, 2-byte padding at `+0x22..0x23`)
- `AvoidanceSolver.Contact` (`12` bytes = `0x0C`, verified in `AddContact` @ `0x1830F8DD0`):
  - `+0x00`: `int To` (Ghidra: `lVar11 + 0x20 + idx * 0x0c`)
  - `+0x04`: `float Distance` (Ghidra: `lVar11 + 0x24 + idx * 0x0c`)
  - `+0x08`: `float Angle` (radians from `atan2(dy, dx)` — Ghidra: `lVar11 + 0x28 + idx * 0x0c`)

### 2.2 Bypassing Il2CppInterop Overhead with `unsafe` Pointers
```csharp
[StructLayout(LayoutKind.Explicit, Size = 0x28)]
struct AgentRaw {
    [FieldOffset(0x00)] public float PosX;
    [FieldOffset(0x04)] public float PosY;
    [FieldOffset(0x08)] public float VelX;
    [FieldOffset(0x0C)] public float VelY;
    [FieldOffset(0x10)] public float Radius;
    [FieldOffset(0x14)] public int Flags;
    [FieldOffset(0x18)] public int ContactCount;
    [FieldOffset(0x1C)] public int Priority;
    [FieldOffset(0x20)] public byte AdjustSpacing;
    [FieldOffset(0x21)] public byte MindTheGaps;
}

[StructLayout(LayoutKind.Explicit, Size = 0x0C)]
struct ContactRaw {
    [FieldOffset(0x00)] public int To;
    [FieldOffset(0x04)] public float Distance;
    [FieldOffset(0x08)] public float Angle;
}

IntPtr solverPtr = solver.Pointer;
int maxContacts  = *(int*)((byte*)solverPtr + 0x10);
IntPtr contactsArr = *(IntPtr*)((byte*)solverPtr + 0x18);
IntPtr agentsArr   = *(IntPtr*)((byte*)solverPtr + 0x20);
int n              = *(int*)((byte*)solverPtr + 0x28);

AgentRaw* agents     = (AgentRaw*)((byte*)agentsArr + 0x20);
ContactRaw* contacts = (ContactRaw*)((byte*)contactsArr + 0x20);
```
This gives native C-speed direct memory access with zero GC allocations and zero Il2CppInterop per-element marshaling.

### 2.3 Exact Algorithm & Determinism Constraints
1. **`PrepareGapFinding(float lookAhead)` (`0x1830FA280`):**
   - **Exact cutoff:** Only pairs `(i, j)` where `dist <= agents[i].Radius + lookAhead + agents[j].Radius`, `(agents[i].MindTheGaps != 0 || (agents[i].Flags & 1) == 0)`, `(agents[j].MindTheGaps != 0 || (agents[j].Flags & 1) == 0)`, and `(agents[i].Flags & 1) != (agents[j].Flags & 1)` are added.
   - **Grid replacement:** Build a reusable 2D uniform spatial hash grid (`cellSize = maxRadius * 2f + lookAhead`, `~8m` at shipped `LookAhead = 6`). For each moving agent `i`, query only the `3x3` neighborhood cells, **sort candidate `j` ascending**, and insert into `contacts[i * maxContacts ..]` sorted by `Angle` (`+0x08`), evicting the largest `Distance` when `ContactCount == maxContacts` (matching `AddContact` @ `0x1830F8DD0`).
   - **Determinism:** 100% bit-exact with vanilla when `j` is visited in ascending order.

2. **`PrepareSpacingAdjustment(int maxContacts)` (`0x1830F8940`):**
   - **Subtlety:** Vanilla `PrepareSpacingAdjustment` has **no distance cutoff**—it tests all `j > i` where both agents satisfy `(AdjustSpacing != 0 || (Flags & 1) == 0)` and `dot(vel_i, vel_j) >= 0`, keeping the `maxContacts` (`4`) closest via `AddContact` (`0x1830F8DD0`).
   - **Grid optimization:** For `N <= maxContacts`, run the fast `unsafe` pointer loop directly. For `N > maxContacts`, use expanding-ring uniform grid search around agent `i` until `maxContacts` closest candidates are found and `ringMinDist >= currentMaxContactDist`.
   - **Lockstep note:** Safe in single-player/skirmish; in multiplayer, all peers must run the identical mod.

---

## 3. Low-Hanging Fruit in `SpatialSystem.Plan` & `ProjectileSystem`
- **`SpatialSystem.Plan` (`0x1835A6270`) / `KDTree.Rebuild` (`0x183C4F970`):** Already reuses pre-allocated internal arrays (`+0x18`, `+0x30`), so it does not allocate per tick unless entity count grows. `KDQuery.Radius` (`0x183C4F090`) also reuses its internal queue/heap. Not a GC hotspot; bottleneck is purely single-threaded execution in `CombatSystem.ProcessWeaponsTarget` (`0x183257280`).
- **`ProjectileSystem.NextTick` (`0x180937B20`):** Spawns/removes visual puppets and culling spheres on the main thread; disabling `ProjectileVFXDisabled` (`0xDB` on `GameConfiguration`) is the cleanest config cut for massive battles.

---

## Verification Log (5-Loop Audit)
- **Loop 1 (VA/Offset Audit):** Verified `AvoidanceSolver.Agent` (`0x28`) and `Contact` (`0x0C`) byte-by-byte against Ghidra memory accesses in `PrepareSpacingAdjustment` (`0x1830F8940`), `PrepareGapFinding` (`0x1830FA280`), and `AddContact` (`0x1830F8DD0`), plus `Il2CppArray` `+0x20` data offset.
- **Loop 2 (Callee Depth):** Decompiled `GameConfiguration.get_MainGameConfig` (`0x1839342C0`), `NavigationSystem.SolveSomething` (`0x1836EE240`), `NavigationSystem.ComputeAvoidance` (`0x1836F3380`), `KDTree.Rebuild` (`0x183C4F970`), and `KDQuery.Radius` (`0x183C4F090`).
- **Loop 3 (Shipped Data Cross-Check):** Verified shipped `game_settings.xml` and `AvoidanceConfiguration` (`config_dat/057EE2B4D497B26D01FD5E489DF29E9B`: `LookAhead=6`, `MaxContacts=4`, `AdjustSpacing=True`, `MindTheGaps=True`).
- **Loop 4 (Adversarial Falsification & Interop Check):**
  - Verified all 24 proposed symbols directly in `BepInEx/interop/` (`KingArt.GameConfig.Public.dll` 10/10, `Assembly-CSharp.dll` 8/8, `KingArt.BattleLib.Public.dll` 6/6).
  - Caught and fixed the `GameConfiguration..ctor` Postfix bug (overwritten by XML deserialization -> moved to `GameConfiguration.get_MainGameConfig()` Postfix).
  - Caught and fixed the `BattleView.NextTick` early-kick frequency bug (16 Hz vs 60–144+ Hz render frames -> moved to `ServiceGame.OnTimedUpdate` @ `0x180F671E0`).
- **Loop 5 (Polish):** Updated `perf-mod-design.md` with explicit `[StructLayout]` C# definitions, shipped defaults, and corrected Harmony seams.
