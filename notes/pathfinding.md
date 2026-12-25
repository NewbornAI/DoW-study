# Dawn of War IV — Pathfinding, Steering, Movement & Formations

> **TL;DR**
> - **Global pathfinding** does **not** use Unity NavMesh; it runs on a custom 2D constrained-triangulation mesh (**SpareKit**, internal coordinate scale **`10.0f`**) with three layers (`Flying`, `Ground`, `Environment`), a **30,000 explored-nodes-per-tick** budget (`MAX_SEARCHNODES_PER_TICK`), a **`3.0f`** dynamic repath distance (`PathJob.RepathDistance`), and an on-the-fly **PathDetourSolver** for dynamic obstacles.
> - **Local avoidance & steering** run at `TickRate = 16` Hz (`game_settings.xml`) via a deterministic lockstep solver (`AvoidanceSolver`) with contact-stress spacing, gap-finding (`ResolveOneContact` / `ResolveTwoContacts`), wall-sliding line constraints, and **four distinct steering models** (`SteeringModelV1`–`V4`) ranging from simple turn-and-go to strafe-capable (`V3`) and drift-capable (`V4`) physics.
> - **Melee tie-ups (`SpartaSystem`)** dynamically bake active melee clusters into **fight obstacles** (`FightObstacleMargin = 1.0f`) on the navmesh so unengaged units route around melee clumps.
> - **Formations & cover**: Group moves compute a target disc from member radii, rotate the formation to face the approach vector, raycast-legalize slots, and assign manable-structure cover points closest to the enemy. Slowdowns stack multiplicatively; retreat speed is applied as a stat buff `(RetreatSpeed / baseSpeed) - 1`. No CoH/DoW2-style suppression/pinned movement penalty exists in `KingArt.BattleLib.Public.dll` or `Assembly-CSharp.dll`.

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
- **Retreat Speed Buff**: `UnitSystem$$AddRetreatSpeedBuff` (`0x1832A67A0`) applies a stat modifier of `(Unit.RetreatSpeed / baseMotionSpeed) - 1.0f` (`Unit + 0x78`).
- **Suppression**: No CoH/DoW2-style suppression/pinned movement penalty exists in `KingArt.BattleLib.Public.dll` or `Assembly-CSharp.dll` (verified by symbol search across both assemblies and `KingArt.BattleLib.Entities.Unit` layout).

---

## Verification Log (5-Loop Audit)
- **Loop 1 (VA / Constant Audit)**: Extracted exact IEEE-754 float constants directly from `GameAssembly.dll` `.rdata`: confirmed `AsyncMeshCollisionModel.SCALE = 10.0f` (`_UNK_1881a8ff0`), `PathJob.RepathDistance = 3.0f` (`_DAT_1881a89fc`), `SteeringModelV2/V3/V4` smoothstep constant `3.0f` (`_UNK_1881a89fc`), and `FightObstacleMargin = 1.0f` (`0x3f800000`).
- **Loop 2 (Callee Depth)**: Traced `UnitBehaviour$$SetMoveTarget` (`0x183183A50` / `0x183183D00`), `UnitBehaviour$$StopCurrentOrder` (`0x183185410`), and `SpartaSystem$$<UpdateMeleeBindings>g__CheckForMoveOrderExcemption|37_2` (`0x1830F47E0`).
- **Loop 3 (Shipped Data Cross-Check)**: Verified `TickRate = 16` (`dt = 0.0625s`) and `RetreatReactionForceThreshold = 15.0` against `notes/game-config-values.md` (`game_settings.xml`).
- **Loop 4 (Adversarial Falsification)**: Searched `Assembly-CSharp.dll` in addition to `KingArt.BattleLib.Public.dll` for `Suppression|Pinned` (0 matches), confirming no hidden UI/gameplay-side suppression speed penalty.
- **Loop 5 (Polish)**: Scrubbed all personal paths and added exact constant values inline.
