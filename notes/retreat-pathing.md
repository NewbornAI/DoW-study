# Dawn of War IV — Retreat Pathing Deep Dive & Fix Design

> **TL;DR**
> - **Why retreating units run straight into enemies**: In shipped `game_settings.xml`, `EnableThreatAwareRetreat` (`GameConfiguration + 0x101`) is already `true` (`notes/game-config-values.md`). However, `ThreatAwareRetreatTargetFinder` (`0x183680500`) only scores **which retreatable building** to pick using the **plain shortest NavMesh path** to each candidate (`score = max(1, C - endpointThreat) / (sqrt(dist) + C + sqrt(segmentThreat))`). Once a target building is chosen (or if only the HQ exists), `UnitBehaviour$$Plan` (`0x1831858C0`) routes `UnitOrderType.Retreat` (`6`) through the exact same `DoMove` -> `UnitSystem$$StartUnitPath` pipeline as a normal `Move` order — a **pure shortest-distance `SpareKit` NavMesh query** that **never consults `ControlGraph` or `FastSafePathMap`** (`15.0f` cell grid).
> - **Forced retreat locks out player correction**: During `ForcedRetreatTime`, `UnitBehaviour.ForcedRetreat` (`+0x38`) blocks new orders (`OrderRetreat` / `StopCurrentOrder`), trapping the squad on the suicidal shortest path.
> - **Safe, non-regressing fix (prototyped in [DoW4-SafeRetreat](https://github.com/NewbornAI/DoW4-SafeRetreat))**: Only intervenes when `ThreatAwareRetreatTargetFinder.EvaluateThreat` (`0x18367FAD0`) detects enemy threat along the default shortest retreat path; otherwise leaves vanilla retreat untouched. When threat is detected, builds up to 3 legalized safe-corridor waypoints from `ControlGraph` / `FastSafePathMap` (`0x18355A1F0` / `0x18355A5D0`), falling back immediately to vanilla if no safer corridor exists or if the retreatable is destroyed.

---

## 1. Full Retreat Pipeline (Traced End-to-End)

### 1.1 Triggers & Order Creation
- **Player / Ability**: `UseAbilityAction$$StartRetreatAbility` (`0x183216660`) activates the retreat ability on selected units, dispatching to `Assets.Code.Gameplay.Abilities.RetreatAbilitySubSystem$$StartRetreatToRetreatable` (`0x180932490`) or `StartRetreatToPosition` (`0x180932170`, used for scripted/campaign position retreats via `UnitBehaviour$$OrderRetreat(Vector2D, bool)` @ `0x1831845F0`).
- **AI**: `RetreatTask$$Update` (`0x18364C660`) and `CombatRetreatTask$$Update` (`0x18364B680`) enqueue `RetreatAction`, executed by `RetreatActionSystem$$Update` (`0x1835FADC0`).
- **Scripting / Debug**: `GroupRetreatAction$$Execute` (`0x1831CF5B0`), `RetreatBehaviourScriptingAction$$Execute` (`0x1830D1D70`), `ReplaceOperatorAction$$RetreatAllUnits` (`0x1831F1260`).

### 1.2 Destination Selection (`RetreatAbilitySubSystem` -> `RetreatSystem`)
1. `RetreatAbilitySubSystem$$StartRetreatToRetreatable` (`0x180932490`) reads `ForcedRetreatTime` (`> 0` sets `param_2 + 0x120 = true`) and calls `RetreatSystem$$SearchRetreatTarget` (`0x18367A8E0`).
2. `RetreatSystem$$SearchRetreatTarget` (`0x18367A8E0`) selects the finder based on `GameConfiguration.<EnableThreatAwareRetreat>k__BackingField` (`MainGameConfig + 0x101`, shipped default = `true`):
   - `false` -> `RetreatSystem._retreatTargetFinder` (`+0x10`, `RetreatTargetFinder`)
   - `true` -> `RetreatSystem._threatAwareRetreatTargetFinder` (`+0x18`, `ThreatAwareRetreatTargetFinder`)
3. While path queries are pending (`iVar7 == 3`), `StartRetreatToRetreatable` sets `UnitBehaviour.ActiveOrder = UnitOrderType.RetreatPending` (`7`).
4. **Target Filtering** (`RetreatTargetFinder$$GetValidRetreatTargets` @ `0x18367DED0`, `IsValidRetreatTarget` @ `0x18367E720`):
   - Filters `RetreatSystem._retreatables` (`+0x30`) by matching `BattleSlotId` and `HasValidGameplayTag`.
   - `IsRetreatableHighestPriority` (e.g., HQ) immediately returns `true`, bypassing `minRetreatDistance` and `hpDirThreshold` checks.
5. **Target Scoring**:
   - `RetreatTargetFinder$$TryToFindBestRetreatPosition` (`0x18367E3D0`) does **not** evaluate enemy threat.
   - `ThreatAwareRetreatTargetFinder$$TryToFindBestRetreatPosition` (`0x183680500`) creates a `NavigationSystem$$TryCreatePathRequest` to **every** valid retreatable. Once finished, `TryToGetBestRetreatPositionFor` (`0x183680260`) calls `ScoreRetreatOption` (`0x18367F420`):
     - Calls `NavigationSystem.FillPathSegments` to get the `LineSegment2D` list of the **shortest NavMesh path**.
     - Sums `segmentThreat = sum(EvaluateThreat(segment, battleSlotId))` (`0x18367FAD0`), which loops over all enemy units (`Battle + 0x78`, diplomacy `== 8`), clips each path segment against each enemy's threat circle (`RangedCombatRange`, or **`30.0f`** from `_UNK_1881a9130` for melee units), and weights by unit `Rating`.
     - Computes `endpointThreat = EvaluateThreat(pathTarget, battleSlotId)` (`0x18367FE80`) and scores:
       `score = max(1.0f, C - endpointThreat) / (sqrt(distanceToGoal) + C + sqrt(segmentThreat))` (where `C = _UNK_1881a9200`).
6. Once resolved (`iVar7 == 1`), `StartRetreatToRetreatable` calls `RetreatSystem$$TryGetRetreatPosition` (`0x18367AE70` -> `Retreatable.TryGetRetreatPointFor`), stops the unit's current order, calls `UnitBehaviour$$OrderRetreat` (`0x183184580`), and applies `Unit$$AddRetreatBuffs` (`0x18317B250`) -> `UnitSystem$$AddRetreatSpeedBuff` (`0x1832A67A0`).

### 1.3 Path Calculation & Movement Execution
- `UnitBehaviour$$OrderRetreat` (`0x183184580`) returns `OrderFeedback` (`DidAcceptOrder == false` if uncontrollable `+0x68` or already in a forced retreat `+0x38`). When accepted, it calls `SetMoveTarget(targetEntityId, groupId)` (`0x183183D00`, which immediately calls `UnitSystem$$StartUnitPath` unless `CurrentState == Disabled (6)`), sets `ActiveOrder = UnitOrderType.Retreat` (`6`), `ForcedRetreat = isForcedRetreat` (`+0x38`), and clears the attack target (`ResetAttackTarget`).
- **Identical to Move**: In `UnitBehaviour$$Plan` (`0x1831858C0`), `if (CurrentState == 6) return;` (Disabled), and `case 6:` (`Retreat`) falls through to the exact same handler as `case 1:` (`Move`):
  - Calls `UnitBehaviour$$DoMove(this, -1, true)` (`0x183187EC0`).
  - `DoMove` calls `UnitSystem$$StartUnitPath(unitId, _moveTargetEntityId, -1)` (`0x1832A1EA0`) -> `PathSampler$$Start(sampler, targetEntityId, unit.NavMeshType, pathGroupId)`.
  - `NavigationSystem$$EvaluatePendingPathRequests` (`0x1836E7D20`) -> `AsyncMeshCollisionModel$$FindPath` (`0x1836CC920`) computes a **pure shortest-distance path** on `unit.NavMeshType`.
- **No `ControlGraph` / `FastSafePathMap` usage**: `ControlGraph` (`Battle.TerritoryControlSystem._control`, `15.0f` cell size from `_UNK_1881a9068`) provides `FloodSafePathMap` (`0x18355A1F0`, flooding outward from `seedPosition`) and `GetSafePath` (`0x18355A5D0` -> `FastSafePathMap$$Backtrack` @ `0x18355C700`, returning nodes ordered from `startPosition` to `seedPosition`), but **Retreat never queries it**.
- **Forced Retreat Lockout & Expiry**: `RetreatAbilitySubSystem$$PlanRetreatToRetreatable` (`0x180932EE0`) ticks `ForcedRetreatTime` (`+0x114`) at `1.0f / TickRate` (`TickRate = 16`). If `TryGetRetreatPosition` returns `false` (retreatable destroyed), it calls `RetreatSystem.Stop` and resets ability state to `1` to re-target. Once `ForcedRetreatTime` elapses, it calls `StopCurrentOrder`, re-issues `OrderRetreat(..., isForcedRetreat: false)`, and calls `Unit.ClearRetreatBuffs()`.

### 1.4 Avoidance, Detours & Melee Tie-Up During Retreat
- **No Melee Exemption for Retreat**: `SpartaSystem$$<UpdateMeleeBindings>g__CheckForMoveOrderExcemption|37_2` (`0x1830F47E0`) checks `if (activeOrder != 1) return false;` — it only exempts `UnitOrderType.Move` (`1`), not `Retreat` (`6`), though `OrderRetreat` clears the unit's attack target.
- **Fight Obstacles & Detours**: `SpartaSystem$$UpdateFightObstacles` (`0x1830EEEF0`) creates `SpareKit.Shape` obstacles around active melee clusters, and `NavigationSystem$$EvaluatePathDetours` (`0x1836EB510`) detours around local obstacles within `AvoidanceConfiguration.DetourStartDistance` (`+0x7c`), but **not** around ranged firing lines or unengaged enemy squads.
- **Moving Priority Boost**: `NavigationSystem$$UpdateSteering` (`0x1836F5D20`) boosts moving agents' avoidance priority by `+1` (up to `6`), helping retreating units push through friendly/idle units, not around enemy formations.

---

## 2. Root-Cause Diagnosis

1. **Shortest-path NavMesh ignores enemy threat**: Even with `EnableThreatAwareRetreat = true` (confirmed shipped default in `game_settings.xml`), `ThreatAwareRetreatTargetFinder` only uses threat to *rank candidate buildings*. If there is only one HQ/retreatable (or all retreatables lie behind the enemy), the chosen building is still behind the enemy, and `DoMove` -> `StartUnitPath` requests a **plain shortest path straight through the enemy army**.
2. **No safe-corridor routing**: `RetreatSystem` and `UnitBehaviour` never consult `ControlGraph` / `FastSafePathMap` (`0x18355A1F0` / `0x18355A5D0`) to find a flanking/safe route around enemy threat.
3. **Forced Retreat prevents manual steering**: While `ForcedRetreat == true` (`+0x38`), the player cannot redirect a squad around an enemy army blocking the direct path.
4. **High-priority HQ bypasses distance/direction filters**: `IsValidRetreatTarget` (`0x18367E720`) always returns `true` for `IsRetreatableHighestPriority` structures regardless of enemy position.
5. **Detour solver is purely geometric**: `EvaluatePathDetours` (`0x1836EB510`) only avoids physical colliders and `SpartaSystem` melee clumps within `DetourStartDistance`, never ranged enemy armies.

---

## 3. Safe, Non-Regressing Fix Design (Prototype: DoW4-SafeRetreat)

### Design Principle
**Avoid regressions**: Only intervene when the default shortest retreat path *actually crosses significant enemy threat*. When the direct path to the retreatable is safe (which covers normal retreats), execute vanilla behavior untouched.

### Deterministic Algorithm & Harmony Hooks
Implemented in [`SafeRetreatEngine.cs`](https://github.com/NewbornAI/DoW4-SafeRetreat/blob/main/SafeRetreatEngine.cs):
1. **`UnitBehaviour.OrderRetreat(int, PathGroupId, bool)` Postfix**:
   - Checks `OrderFeedback.DidAcceptOrder` (ignoring rejected orders during forced retreat) and records `FinalTargetEntityId`, `FinalGroupId`, and `StartTick = Battle.Instance.CurrentTick`.
   - Leaves `OrderRetreat(Vector2D, bool)` (`0x1831845F0`, scripted/campaign position retreats) unpatched.
2. **`UnitBehaviour.Plan()` Prefix** (only when `ActiveOrder == UnitOrderType.Retreat` and `CurrentState != UnitStateType.Disabled`):
   - **PendingPathCheck**: Waits until `Battle.Instance.CurrentTick > StartTick` (never reads a stale pre-retreat `PathSampler`) and `NavigationSystem.IsFinished(unit.PathId)`. Reads segments via `FillPathSegments(unit.PathId, _pathSegments)` and sums `ThreatAwareRetreatTargetFinder.EvaluateThreat(seg, slotId)`.
   - **If `threat <= ThreatThreshold`**: Marks `VanillaSafe` and does nothing.
   - **If `threat > ThreatThreshold`**: Verifies `ControlGraph.TryGetTeamIndex(slotId, out team)`, runs `FloodSafePathMap(mapId, targetPos, slotId)` + `GetSafePath(mapId, startPos, _safeNodes)` (always releasing `mapId` in `finally`), and samples up to 3 low-threat waypoints (`>= 18.0f` apart, legalized on `unit.NavMeshType` and non-void). Calls `UnitBehaviour.SetMoveTarget(wp, dir)` (`0x183183A50`), which preserves `ActiveOrder == Retreat (6)` while setting `_moveTargetEntityId = -1`.
   - **RoutingToWaypoint**: Verifies `RetreatSystem.TryGetRetreatPosition` is still valid (if the HQ was destroyed mid-retreat, releases the override so `RetreatAbilitySubSystem` re-targets). Advances waypoints within `5.0f` arrival radius, with deterministic `CurrentTick` timeout/stall fallbacks that call `SetMoveTarget(FinalTargetEntityId, FinalGroupId)` (`0x183183D00`) to complete the retreat cleanly.
3. **`UnitBehaviour.StopCurrentOrder` Postfix**: Cleans up route state on cancel/completion.
4. **Multiplayer / Lockstep Note**: Uses only `Battle.Instance.CurrentTick` and deterministic `BattleLib` state (`Battle.Instance.Pointer` battle-change reset).

---

## Verification Log (5-Loop Audit)
- **Loop 1 (VA / Formula / Constant Audit)**: Extracted exact `GameAssembly.dll` constants (`MeleeThreatRad = 30.0f` @ `_UNK_1881a9130`, `ControlGraph` `CellSize = 15.0f` @ `_UNK_1881a9068`) and read the full `ThreatAwareRetreatTargetFinder$$ScoreRetreatOption` (`0x18367F420`) scoring formula (`max(1, C - endpointThreat) / (sqrt(dist) + C + sqrt(segmentThreat))`).
- **Loop 2 (Callee Depth)**: Decompiled `UnitBehaviour$$SetMoveTarget` (`0x183183A50`, `0x183183D00`), `UnitBehaviour$$StopCurrentOrder` (`0x183185410`), `ControlGraph$$FloodSafePathMap` (`0x18355A1F0`), `ControlGraph$$GetSafePath` (`0x18355A5D0`), `RetreatSystem$$TryGetRetreatPosition` (`0x18367AE70`), and `ThreatAwareRetreatTargetFinder$$EvaluateThreat(Vector2D, BattleSlotId)` (`0x18367FE80`). Confirmed `_safeNodes` backtrack order (`start -> target`) and that `FloodSafePathMap` indexes `_battleSlotIdToTeamIndex` directly (requiring `TryGetTeamIndex` guard).
- **Loop 3 (Shipped Data Cross-Check)**: Confirmed `EnableThreatAwareRetreat = true`, `TickRate = 16`, and `RetreatReactionForceThreshold = 15.0` in `notes/game-config-values.md` (`game_settings.xml`).
- **Loop 4 (Adversarial Edge Cases & Bug Fixes in `SafeRetreatEngine.cs`)**: Caught and fixed 6 edge cases: (1) check `OrderFeedback.DidAcceptOrder` so rejected orders during forced retreat don't clobber active routes; (2) skip stall/timeout ticking while `CurrentState == UnitStateType.Disabled`; (3) wait `CurrentTick > StartTick` before inspecting `unit.PathId` to avoid stale pre-retreat paths; (4) guard `FloodSafePathMap` with `ControlGraph.TryGetTeamIndex`; (5) legalize waypoints on `unit.NavMeshType` (not hardcoded `Ground`) and skip `IsVoid`/`IsInf`; (6) support up to 3 spaced waypoints (`18.0f` step) + mid-retreat HQ-destruction check (`TryGetRetreatPosition`).
- **Loop 5 (Polish & Build)**: Parameterized `SafeRetreat.csproj` via `DOW4_DIR` / `GameDir` and verified clean Release build (`0 warnings, 0 errors`).
