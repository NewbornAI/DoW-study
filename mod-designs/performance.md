> **This page has moved.** The current version is in dow-STC: [mod-designs/performance.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/mod-designs/performance.md). This copy is no longer updated.

# Performance Mod (`DoW4Perf`)

*A BepInEx mod that turns on unused optimizations, throttles the UI, and optionally speeds up unit avoidance.*

**Status:** design only, nothing is built or measured. All 24 methods and properties it needs were found in the generated `BepInEx/interop` assemblies.

**Background:** [what slows the game down](../notes/performance.md).

## Summary

| Tier | What | Multiplayer |
|---|---|---|
| 1 | Settings, UI throttling and earlier culling | Shouldn't desync: it only changes presentation |
| 2 | Faster `AvoidanceSolver` | Changes the simulation: single-player, or every player must run the same mod |

Splitting `Battle.ComputeTick` across threads is out of reach for a mod: its systems change shared `Battle` state and `TypedIndexedPool`s without any thread-safe command buffer.

## Tier 1: Presentation

### 1.1 Settings Preset
**Don't patch anything for this.** Call `GameConfiguration.MainGameConfig` once from the mod, after the game has loaded its settings (for example when the main menu first appears), and write the values to the object it returns. The getter keeps that object in a static field and hands the same one to every caller. Not tested yet: whether anything replaces the object later; reading a value back at battle start would show it.

**Don't** hook `get_MainGameConfig()` (`0x1839342C0`) itself: 986 places in 709 methods call it, including code that runs every tick, and each call would go through the mod. **Don't** hook `GameConfiguration..ctor` (`0x183935460`): `game_settings.xml` is loaded after it and would overwrite the changes.

| Setting | Shipped | Suggested |
|---|---|---|
| `UseTimeSlicingForUI` | `False` | `true` |
| `UseTimeslicingForModelInstanceVfx` | `false` | `true` |
| `UseLODForModelInstanceVfx` | `false` | `true` |
| `LimitAnimationBudget` | `false` | `true` |
| `AnimationMainThreadBudget` | `2.5f` | `1.25f` (range `1.0f`–`1.5f`) |
| `LOD0UnitCount` | `3` | `1` or `2` |
| `EnableCorpses` | `True` | `false` |
| `CullingRangeModifier*` | `0.8 / 1.0 / 1.25 / 1.5` | Lower, to taste |

Optional "mass battle" mode: set `MuzzleFlashVFXDisabled`, `DecalEffectVFXDisabled` and `SpawnCoDiEncounterDustDisabled` to `true`. `ProjectileVFXDisabled` is the simplest cut for very large battles, since `ProjectileSystem.NextTick` (`0x180937B20`) creates and removes projectile visuals on the main thread.

Offsets and effects are listed in the [performance note](../notes/performance.md#4-settings-that-affect-performance).

### 1.2 UI Throttling (`Assembly-CSharp.dll`)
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

### 1.3 Start Culling Earlier: `CameraCullingLODSystem.ExecuteQuery` (`0x180EDBB90`)
- `BattleView.Interpolate` (`0x1830DB040`) runs **every render frame (60–144+ Hz)** and calls `ICameraCullingSystem.ExecuteQuery()` immediately followed by `JobHandle.Complete()`.
- **Correct Hook:** Kick `ExecuteQuery()` in a `[HarmonyPrefix]` on `KingArt.Application.ServiceGame.OnTimedUpdate(UpdateInfo)` (`0x180F671E0`, which runs every render frame before `BattleView.Interpolate`), cache the `JobHandle`, and return that cached handle when `BattleView.Interpolate` calls `ExecuteQuery()`. (**Do NOT** kick in `BattleView.NextTick`, which only runs at `TickRate = 16 Hz`.)

## Tier 2: `AvoidanceSolver`, From All Pairs to a Grid

**Measure before building this.** The only [tick times measured so far](../notes/performance.md#2-simulation-bottlenecks-battlecomputetick--0x1830c0bc0) are far below the 62.5 ms budget, so Tier 1 probably matters more.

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

## Design Mistakes Caught in Review

- Hooking the `GameConfiguration` constructor: the XML would overwrite the changes.
- Hooking `get_MainGameConfig`: it is called constantly, and [narfman0/dow4-notes](https://github.com/narfman0/dow4-notes) reports that patching this kind of getter crashed the game.
- Starting the culling query in `BattleView.NextTick`: it runs at 16 Hz, not every frame, so frames between ticks would break.
