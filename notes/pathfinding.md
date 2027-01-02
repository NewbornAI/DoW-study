> **This page has moved.** The current version is in dow-STC: [notes/game/pathfinding.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/notes/game/pathfinding.md). This copy is no longer updated.

# Dawn of War IV — Movement, Pathfinding & Retreat

*How units find paths, avoid each other, hold formation, and why they retreat through enemies.*

## TL;DR

- **Global pathfinding** does **not** use Unity NavMesh; it runs on a custom 2D constrained-triangulation mesh (**SpareKit**, internal coordinate scale **`10.0f`**) with three layers (`Flying`, `Ground`, `Environment`), a **30,000 explored-nodes-per-tick** budget (`MAX_SEARCHNODES_PER_TICK`), a **`3.0f`** dynamic repath distance (`PathJob.RepathDistance`), and an on-the-fly **PathDetourSolver** for dynamic obstacles.
- **Local avoidance & steering** run at `TickRate = 16` Hz (`game_settings.xml`) via a deterministic lockstep solver (`AvoidanceSolver`) with contact-stress spacing, gap-finding (`ResolveOneContact` / `ResolveTwoContacts`), wall-sliding line constraints, and **four distinct steering models** (`SteeringModelV1`–`V4`) ranging from simple turn-and-go to strafe-capable (`V3`) and drift-capable (`V4`) physics.
- **Melee tie-ups (`SpartaSystem`)** dynamically bake active melee clusters into **fight obstacles** (`FightObstacleMargin = 1.0f`) on the navmesh so unengaged units route around melee clumps.
- **Formations & cover**: Group moves compute a target disc from member radii, rotate the formation to face the approach vector, raycast-legalize slots, and assign manable-structure cover points closest to the enemy. Slowdowns stack multiplicatively; retreat speed is applied as a stat buff `(RetreatSpeed / baseSpeed) - 1`. No CoH/DoW2-style suppression/pinned movement penalty exists in `KingArt.BattleLib.Public.dll` or `Assembly-CSharp.dll`.
- **Retreating units run straight into enemies** because the game only uses threat to choose *which building* to retreat to. The route itself is the plain shortest path, the same as a normal move order. During a forced retreat, the player can't correct it either. (Section 4)

---

## 1. Global Pathfinding

### 1.1 NavMesh Representation & Layers
- **Engine**: `KingArt.BattleLib.Navigation.NavigationSystem` wraps `AsyncMeshEnvironment` and `AsyncMeshCollisionModel`, backed by `SpareKit.Mesh.ShapeConstraintMesh`, `SpareKit.Regions.MeshCopyRegions`, and `SpareKit.Search.ISearchInstance` (`AsyncMeshCollisionModel` class layout).
- **Three `NavMeshType` layers** (`KingArt.BattleLib.Navigation.NavMeshType` enum):
  - `Flying = 0`
  - `Ground = 1`
  - `Environment = 2`
- **Coordinate Scaling & Clearance**: `AsyncMeshCollisionModel$$FindPath` (`0x1836CC920`) scales input `Vector2D` coordinates by `SCALE = 10.0f` (`_UNK_1881a8ff0`, verified from `GameAssembly.dll` `.rdata`) before querying `SpareKit` and divides output `PathNode` positions back by `10.0f`. `AsyncMeshCollisionModel$$.cctor` (`0x1836D2F20`) initializes `EnableArbitraryClearance = false` and `FightObstacleMargin = 1.0f` (`0x3f800000`).
- **Goal Legalization**: In `AsyncMeshCollisionModel$$FindPath` (`0x1836CC920`), when `hasTargetEntity == false`, start and goal are legalized together via `BaseRegions.LegalizePairTowards`; when `hasTargetEntity == true`, the start is legalized first and the goal is legalized within the start's connected region (`_regions`).

### 1.2 Tick Budget, Caching & Repathing
- **30,000 Node/Tick Budget**: `NavigationSystem$$EvaluatePendingPathRequests` (`0x1836E7D20`) processes pending `RequestGroup`s and `PathJob`s. After each `EvaluatePendingPathRequest`, it checks `30000 < _exploredNodesCounter` (`AsyncMeshCollisionModel + 0x60`); if exceeded, evaluation stops for the tick and resumes from `NavigationSystem._nextRequestId` (`+0x10`) on the next tick. `AsyncMeshCollisionModel$$DelayEvaluation` (`0x1836CC770`) enforces `maxSearchnodesPerTick < _exploredNodesCounter`.
- **Repath Trigger (`3.0f`)**: `PathJob$$Update` (`0x1830E4810`) and `NavigationSystem$$UpdatePathRequests` (`0x1836E8E40`) keep a resolved path (`State == 1`) cached until either the target moves outside `PathJob.get_RepathDistance` (`0x1830E4540`, `_DAT_1881a89fc = 3.0f`, checked via `Vector2D.WithinRange`) or `IPathRequest` signals a dirty/repath flag, resetting `State = 0`.

### 1.3 Obstacles & Dynamic Detours
- **Static & Destructible Obstacles**: `BattlefieldObstacles$$Setup` (`0x1836C55E0`) registers battlefield obstacles via `Obstacle$$Setup` (`0x1836C6C20`).
- **Local Path Detours**: `NavigationSystem$$UpdatePaths` (`0x1836E6210`) ticks `PathSampler.Update`, checks `PathSampler.IsOutdated` on active detours, and calls `NavigationSystem$$EvaluatePathDetours` (`0x1836EB510`).
  - `EvaluatePathDetours` configures `SpareKit.Search.PathDetourSolver` on `NavMeshType.Ground` (`1`) using `AvoidanceConfiguration` fields: `DetourStartDistance` (`+0x7c`), `DetourEndDistance` (`+0x80`), and `MaxDetourPathLength` (`+0x84`).
  - `AsyncMeshCollisionModel$$FindDetourPath` (`0x1836CCE40`) and `ReevaluateDetour` (`0x1836CD450`) compute local detours around virtual/extruded obstacles; if blocked, `PathDetourState` enters waiting state (`3`, `StartWaitingState`) until clear.

---

## 2. Local Avoidance, Steering & Melee Tie-Ups

### 2.1 Steering Tick & Dynamic Priority Boost
- `NavigationSystem$$UpdateSteering` (`0x1836F5D20`) skips entities delayed by `DelaySystem.IsDelayed`. Otherwise, it queries `PathSampler.TryGetPathInfos` for `SteeringState.MotionDir` (`+0x4c`) and `DistanceToGoal` (`+0x60`).
- **Moving Priority Boost**: If `SteeringState.MotionSpeed == 0.0f` (`+0xbc`), `MotionSpeedScale` (`+0x64`) is zeroed. If `MotionSpeedScale > 0` and `Priority < 6` (`+0xac`), avoidance priority is **incremented by `+1`** (capped at `6`) so moving units push past idle units.

### 2.2 `AvoidanceSolver` (Spacing, Gap-Finding & Wall Sliding)
- `NavigationSystem$$ComputeAvoidance` (`0x1836F3380`) populates `AvoidanceSolver` (`0x1830F8520`+) with agents and line constraints:
  - **Spacing Repulsion**: `AvoidanceSolver$$AdjustSpacing` (`0x1830F9320`) separates overlapping agents up to `AvoidanceConfiguration.MaxRepulsion` (`+0x28`), gated by `AdjustSpacing` (`+0x49`).
  - **Gap Finding**: When `MindTheGaps` (`+0x4a`) is enabled, `AvoidanceSolver$$FindTheGaps` (`0x1830FA6C0`) runs `ResolveOneContact` (`0x1830FA7B0` — uses `Aligment` and `StepAround` to slip past a single blocker) or `ResolveTwoContacts` (`0x1830FAD30`).
  - **Wall/Obstacle Line Constraints**: `AvoidanceSolver$$ApplyLineConstraints` (`0x1830FC050`) intersects agent velocity segments against `LineSegment2D` navmesh constraints and blends velocity along the edge via `CgMath.LerpDirection` so units slide along walls instead of clipping.

### 2.3 Four Steering Models (`SteeringModelV1`–`V4`)
`NavigationSystem$$IntegrateSteering` (`0x1836F6900`) steps at `dt = 1.0f / MainGameConfig.TickRate` (`+0x3c`; shipped `TickRate = 16` -> `dt = 0.0625s`) and delegates to `SteeringState.SteeringModel` (`+0x80`):
- **`SteeringModelV1$$AdvanceSpatialState` (`0x1830F5CB0`)**: Turn rate = `min(MaxRotationSpeed, |deltaAngle| * ProportionalTurnSpeed + FlatTurnSpeed)`. Forward speed = `dot(motionDir, facing) * MotionSpeed * MotionSpeedScale`, clamped by braking distance `sqrt(2 * DistanceToGoal * Deceleration)`.
- **`SteeringModelV2$$AdvanceSpatialState` (`0x1830F6260`)**: Adds angular acceleration (`TurnAcceleration`, `TurnDeceleration`, `ProportionalTurnAcceleration`) and a cubic Hermite smoothstep `(3.0f - 2*t)*t²` (`_UNK_1881a89fc = 3.0f`) speed reduction between `V0Angle` (`+0x20`) and `VmaxAngle` (`+0x24`) on sharp turns. Within `MotionSpeed` of `MoveTarget`, blends direction toward `MoveTarget` facing.
- **`SteeringModelV3$$AdvanceSpatialState` (`0x1830F69D0`)**: Tracks `ReferencePosition` (`+0x38`); when within `MotionSpeed` of `MoveTarget`, can strafe/adjust velocity directly (`AdjustVelocity` + `AdjustRotation`) without facing the target first. Scales speed by `MotionSpeedScale * SlowdownSpeedScale` (`+0x64 * +0x68`).
- **`SteeringModelV4$$AdvanceSpatialState` (`0x1830F7530`)**: Adds `Drift` (`SteeringConfigV4 + 0x34`), blending `facing * Drift + motionDir` and normalizing before computing `DeltaAngle`.
- **Goal Snapping / Sliding**: In `IntegrateSteering` (`0x1836F6900`), `Steering$$ShouldSlideToGoal` (`0x1830F5890`) checks `(TransientFlags & 2) != 0` and `distance(pos, SlideTarget) <= SlideStartDistance` (`+0x94`); if true, `Steering$$SlideToGoal` (`0x1830F5940`) translates and rotates the entity directly onto `SlideTarget` (`+0x98`).

### 2.4 Melee Tie-Ups & Fight Obstacles (`SpartaSystem`)
- `SpartaSystem$$UpdateMeleeBindings` (`0x1830F1610`) manages melee engagement clusters (`_meleeBoundBy`, `_meleeBinding`, `_almostMeleeBinding`, `_rejectedMeleeBindings`), checking slot capacity via `HasEnoughSpaceForMeleeBinding` (`0x1830F0D80`) and move-order exemptions via `<UpdateMeleeBindings>g__CheckForMoveOrderExcemption|37_2` (`0x1830F47E0`, which only exempts `UnitOrderType.Move == 1`).
- `SpartaSystem$$UpdateFightObstacles` (`0x1830EEEF0`) generates `SpareKit.Shape` fight obstacles (`CreateMultiPointFightShape` / `CreateSimpleFightShape`) around active melee clusters so other units path around ongoing melee fights.

---

## 3. Formations, Cover & Speed Modifiers

### 3.1 Group Move Target Distribution
- `MoveTargetDistribution$$OrderGroupPath` (`0x1836DE270`) calls `DistributionSolver$$GetMoveTargets` (`0x1836D8FE0`), which sums `(entityRadius + UnitCircleDistributionMargin)²` across group members to compute formation radius, legalizes the group centroid (`NavigationSystem.LegalizePair`), and distributes target positions.
- `MoveTargetDistributor$$Distribute` (`0x1836DE640`) computes the group centroid, rotates slots to align with the move vector (`MoveTargetDistributor$$Rotate`), and calls `MoveTargetDistributor$$OptimizeMoveTargets` (`0x1836DED60`), which raycasts slots against the ground navmesh (`AsyncMeshCollisionModel$$Raycast`) to keep them legal. (`Hungarian` at `0x1830AC770`–`0x1830AD610` is also present in `BattleLib`.)

### 3.2 Cover-Seeking & Cover Destruction
- `Assets.Code.Gameplay.ManableStructureState$$GetCoverPointToEnemy` (`0x1807800B0`) scans unoccupied cover slots (`+0x48` occupancy array), transforms each to world space (`ManableStructureSystem.GetStructurePointInWorldSpace`), picks the slot with minimum squared distance to the enemy position (or returns `100` if `param_3 != 0`), and marks it occupied.
- `UnitSystem$$HandleCoverDestroyed` (`0x183297CB0`) cancels the occupying unit's order (`UnitBehaviour.StopCurrentOrder`) unless the unit is uncontrollable (`+0x68`) or in a forced retreat (`+0x38`).

### 3.3 Movement Speed Modifiers
- **Speed Scale**: `NavigationSystem$$SetSpeedScale` (`0x1836F5900`) writes `SteeringState.MotionSpeedScale` (`+0x64`) (ignored when `ControlState == 2`).
- **Slowdowns (Multiplicative)**: `NavigationSystem$$AddSlowdown` (`0x1836F59D0`) multiplies `SlowdownSpeedScale` (`+0x68`) by `(1.0f - amount)`, clamped to `[0, 1]`.
- **Retreat Speed Buff**: `Unit$$AddRetreatBuffs` (`0x18317B250`) applies a retreat buff (`+0x94..+0xA0`) if none is present, then calls `UnitSystem$$AddRetreatSpeedBuff` (`0x1832A67A0`). That adds a relative modifier of `(RetreatSpeed / currentBaseSpeed) - 1.0`, so every retreating unit moves at its own `RetreatSpeed` (`+0x6C` in `UnitSimulationData`, `+0x78` on `Unit`) whatever its normal speed. Vehicles use `VehicleSystem$$AddRetreatBuffs` (`0x1807A3A90`).
- **Suppression**: No CoH/DoW2-style suppression/pinned movement penalty exists in `KingArt.BattleLib.Public.dll` or `Assembly-CSharp.dll` (verified by symbol search across both assemblies and `KingArt.BattleLib.Entities.Unit` layout).

---

## 4. Retreat

### 4.1 What Triggers a Retreat
- **Player / Ability**: `UseAbilityAction$$StartRetreatAbility` (`0x183216660`) activates the retreat ability on selected units, dispatching to `Assets.Code.Gameplay.Abilities.RetreatAbilitySubSystem$$StartRetreatToRetreatable` (`0x180932490`) or `StartRetreatToPosition` (`0x180932170`, used for scripted/campaign position retreats via `UnitBehaviour$$OrderRetreat(Vector2D, bool)` @ `0x1831845F0`).
- **AI**: `RetreatTask$$Update` (`0x18364C660`) and `CombatRetreatTask$$Update` (`0x18364B680`) enqueue `RetreatAction`, executed by `RetreatActionSystem$$Update` (`0x1835FADC0`).
- **Scripting / Debug**: `GroupRetreatAction$$Execute` (`0x1831CF5B0`), `RetreatBehaviourScriptingAction$$Execute` (`0x1830D1D70`), `ReplaceOperatorAction$$RetreatAllUnits` (`0x1831F1260`).

### 4.2 Choosing Where to Go (`RetreatAbilitySubSystem` -> `RetreatSystem`)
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
6. Once resolved (`iVar7 == 1`), `StartRetreatToRetreatable` calls `RetreatSystem$$TryGetRetreatPosition` (`0x18367AE70` -> `Retreatable.TryGetRetreatPointFor`), stops the unit's current order, calls `UnitBehaviour$$OrderRetreat` (`0x183184580`), and applies the retreat buffs (section 3.3).

### 4.3 Choosing the Route
- `UnitBehaviour$$OrderRetreat` (`0x183184580`) returns `OrderFeedback` (`DidAcceptOrder == false` if uncontrollable `+0x68` or already in a forced retreat `+0x38`). When accepted, it calls `SetMoveTarget(targetEntityId, groupId)` (`0x183183D00`, which immediately calls `UnitSystem$$StartUnitPath` unless `CurrentState == Disabled (6)`), sets `ActiveOrder = UnitOrderType.Retreat` (`6`), `ForcedRetreat = isForcedRetreat` (`+0x38`), and clears the attack target (`ResetAttackTarget`).
- **Identical to Move**: In `UnitBehaviour$$Plan` (`0x1831858C0`), `if (CurrentState == 6) return;` (Disabled), and `case 6:` (`Retreat`) falls through to the exact same handler as `case 1:` (`Move`):
  - Calls `UnitBehaviour$$DoMove(this, -1, true)` (`0x183187EC0`).
  - `DoMove` calls `UnitSystem$$StartUnitPath(unitId, _moveTargetEntityId, -1)` (`0x1832A1EA0`) -> `PathSampler$$Start(sampler, targetEntityId, unit.NavMeshType, pathGroupId)`.
  - `NavigationSystem$$EvaluatePendingPathRequests` (`0x1836E7D20`) -> `AsyncMeshCollisionModel$$FindPath` (`0x1836CC920`) computes a **pure shortest-distance path** on `unit.NavMeshType`.
- **No `ControlGraph` / `FastSafePathMap` usage**: `ControlGraph` (`Battle.TerritoryControlSystem._control`, `15.0f` cell size from `_UNK_1881a9068`) provides `FloodSafePathMap` (`0x18355A1F0`, flooding outward from `seedPosition`) and `GetSafePath` (`0x18355A5D0` -> `FastSafePathMap$$Backtrack` @ `0x18355C700`, returning nodes ordered from `startPosition` to `seedPosition`), but **Retreat never queries it**.
- **Forced Retreat Lockout & Expiry**: `RetreatAbilitySubSystem$$PlanRetreatToRetreatable` (`0x180932EE0`) ticks `ForcedRetreatTime` (`+0x114`) at `1.0f / TickRate` (`TickRate = 16`). If `TryGetRetreatPosition` returns `false` (retreatable destroyed), it calls `RetreatSystem.Stop` and resets ability state to `1` to re-target. Once `ForcedRetreatTime` elapses, it calls `StopCurrentOrder`, re-issues `OrderRetreat(..., isForcedRetreat: false)`, and calls `Unit.ClearRetreatBuffs()`.
- **Reinforcing on arrival**: `PlanRetreatToRetreatable` (`0x180932EE0`) checks `IsCloseEnoughForReinforce` (`0x1809339F0`) and starts reinforcing automatically if that is enabled.

### 4.4 Avoidance and Melee Tie-Ups During Retreat
- **No Melee Exemption for Retreat**: `SpartaSystem$$<UpdateMeleeBindings>g__CheckForMoveOrderExcemption|37_2` (`0x1830F47E0`) checks `if (activeOrder != 1) return false;` — it only exempts `UnitOrderType.Move` (`1`), not `Retreat` (`6`), though `OrderRetreat` clears the unit's attack target.
- **Fight Obstacles & Detours**: `SpartaSystem$$UpdateFightObstacles` (`0x1830EEEF0`) creates `SpareKit.Shape` obstacles around active melee clusters, and `NavigationSystem$$EvaluatePathDetours` (`0x1836EB510`) detours around local obstacles within `AvoidanceConfiguration.DetourStartDistance` (`+0x7c`), but **not** around ranged firing lines or unengaged enemy squads.
- **Moving Priority Boost**: `NavigationSystem$$UpdateSteering` (`0x1836F5D20`) boosts moving agents' avoidance priority by `+1` (up to `6`), helping retreating units push through friendly/idle units, not around enemy formations.

### 4.5 Why Units Retreat Through Enemies
1. **Shortest-path NavMesh ignores enemy threat**: Even with `EnableThreatAwareRetreat = true` (confirmed shipped default in `game_settings.xml`), `ThreatAwareRetreatTargetFinder` only uses threat to *rank candidate buildings*. If there is only one HQ/retreatable (or all retreatables lie behind the enemy), the chosen building is still behind the enemy, and `DoMove` -> `StartUnitPath` requests a **plain shortest path straight through the enemy army**.
2. **No safe-corridor routing**: `RetreatSystem` and `UnitBehaviour` never consult `ControlGraph` / `FastSafePathMap` (`0x18355A1F0` / `0x18355A5D0`) to find a flanking/safe route around enemy threat.
3. **Forced Retreat prevents manual steering**: While `ForcedRetreat == true` (`+0x38`), the player cannot redirect a squad around an enemy army blocking the direct path.
4. **High-priority HQ bypasses distance/direction filters**: `IsValidRetreatTarget` (`0x18367E720`) always returns `true` for `IsRetreatableHighestPriority` structures regardless of enemy position.
5. **Detour solver is purely geometric**: `EvaluatePathDetours` (`0x1836EB510`) only avoids physical colliders and `SpartaSystem` melee clumps within `DetourStartDistance`, never ranged enemy armies.

The [retreat fix design](../mod-designs/retreat.md) builds on this section.

---

## Verification Log
- **Constants** read directly from `GameAssembly.dll`: `AsyncMeshCollisionModel.SCALE = 10.0f` (`_UNK_1881a8ff0`), `PathJob.RepathDistance = 3.0f` (`_DAT_1881a89fc`), the steering smoothstep constant `3.0f` (`_UNK_1881a89fc`), `FightObstacleMargin = 1.0f`, melee threat radius `30.0f` (`_UNK_1881a9130`), and `ControlGraph` cell size `15.0f` (`_UNK_1881a9068`).
- **Followed into called methods**: both `UnitBehaviour$$SetMoveTarget` overloads (`0x183183A50`, `0x183183D00`), `StopCurrentOrder` (`0x183185410`), the melee move-order exemption (`0x1830F47E0`), `ControlGraph$$FloodSafePathMap` and `GetSafePath`, `RetreatSystem$$TryGetRetreatPosition` (`0x18367AE70`), and the full `ScoreRetreatOption` formula (`0x18367F420`).
- **Checked against shipped settings**: `TickRate = 16`, `EnableThreatAwareRetreat = true`, `RetreatReactionForceThreshold = 15.0` ([game settings](game-settings.md)).
- **Tried to disprove**: searching both assemblies for `Suppression|Pinned` found nothing.
