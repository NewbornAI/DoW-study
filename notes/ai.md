# Dawn of War IV — AI Architecture & Mechanics

## TL;DR

- **Two-tier planner + utility/search hybrid**: `AISystem` (`KingArt.BattleLib.AI.AISystem`) staggers both `Prepare(tick)` (`0x18355E650`) and `Plan()` (`0x18355E7D0`) across AI slots (`tick % plannerCount == i`). `SkirmishAIPlanner` (`KingArt.BattleLib.AI.SkirmishAIPlanner`) combines a `Blackboard`, `ControlGraph` influence/threat grid, `PurchaseScheduler` utility agents, `TacticalPlanner` (Hill-function combat predictor), and `BranchAndBoundPlanFinder` / `ExhaustivePlanFinder`. (A separate HypECS `TacticalBehaviourSystem` @ `0x1835FBC30` with 49 `*ConsiderationSystem`s serves Campaign/BattlePlan scripted behaviors.)
- **Map & Fog of War**: `TerritoryControlSystem$$UpdateControl` (`0x1836018B0`), `StrategicAreaHandler$$FindThreats` (`0x183646AF0`), and `AttackTargetOverseer$$SetEnemyStructureUtilities` (`0x18361B680`) read all units/structures with **no Fog of War check**. However, `AttackClusterSolver$$IsKnown` (`0x18361AE90`) gates offensive attack clustering using a soft heuristic (positive AI influence, frontline distance, or dropzone proximity) rather than querying `FogOfWarSystem`.
- **Difficulty scaling**: Driven by per-`GamePhase` `DifficultySettings` (`KingArt.BattleLib.AI.DifficultySettings`), `AutoAbilitySystem$$ApplySkirmishDifficulty` (`0x183548810`), and `Battle$$ApplyGameDifficultyBuffs` (`0x1830C7DB0`). Shipped configs (`notes/game-config-values.md`) show Hard has zero income cheats and empty `BlockedResourcesAmount`, while Very Hard gets **+50%** income in `UltraEarly` and **+85%** Req/Power (**+75%** Dominion for Necrons) from `Early` onward.

---

## 1. AI Architecture

### 1.1 Top-Level Tick & Staggering
- **`Battle$$ComputeTick`** (`0x1830C0BC0`): Runs `AISystem$$Prepare(tick)`, `TacticalBehaviourSystem$$UpdateTick` (`0x1835FF120`), `TerritoryControlSystem$$Plan` (`0x183601710`, when `skirmishAICount > 0`), `AISystem$$Plan`, and `AISystem$$FinalizeTick` (`0x18355EFD0`) every simulation tick (`TickRate = 16`).
- **`KingArt.BattleLib.AI.AISystem`** (accessed via `Battle$$get_AiSystem` @ `0x1830B83E0`):
  - Holds `_planners` (`Dictionary<BattleSlotId, IAIPlanner>` at `+0x20`), `_coordinator` (`SkirmishAICoordinator` at `+0x28`), and `_poiBlackboard` (`PointOfInterestBlackboard` at `+0x30`).
  - **`AISystem$$Prepare`** (`0x18355E650`): Staggers preparation across active planners: `if (tick % plannerCount == i) planner.Prepare()`.
  - **`AISystem$$Plan`** (`0x18355E7D0`): Calls `Receive()` and `Update()` on every planner every tick, then staggers `Plan()` so only one planner runs `Plan()` per tick: `if (Battle.CurrentTick % plannerCount == i) planner.Plan()`.
  - **`SkirmishAICoordinator`** (`0x18357D3D0`–`0x18357D7A0`): Stores `_plannedTasksPerBattleSlotId` (`+0x10`) so allied AI planners coordinate captures (`IsOrderedToBeConqueredByAlly` @ `0x183588AF0`, `AllyPlansConquerTask` @ `0x183588DB0`).

### 1.2 `SkirmishAIPlanner` Pipeline
- **`SkirmishAIPlanner$$Prepare`** (`0x183580E20`): Clears temporary lists and prepares active assignments.
- **`SkirmishAIPlanner$$Plan`** (`0x183581000`): Executes the decision pipeline in order:
  1. `Blackboard$$Plan` (`0x183628FD0`) — updates army counts/ratings, base state, game phase/situation (`UpdateGameSituation` @ `0x18362A520`: `EarlyBaseDefense`, `RedAlertBaseDefense`, `ActiveBaseAttack`), contested points.
  2. `TacticalPlanner$$Plan` (`0x1835B1DD0`) — evaluates active `AttackAssignment`s.
  3. `StrategicAreaHandler$$FindStrategicTargets` (`0x1836461D0`) & `FindThreats` (`0x183646AF0`) — scores resource/capture points and nearby enemy threats.
  4. `PurchaseScheduler$$RegisterExecutedPurchases` (`0x1836768D0`), `PlanAgents` (`0x183676360`), `Execute` (`0x183676060`) — economy & build order.
  5. `DeployPlanner$$ChooseDeployAction` (`0x18363AFD0`) — deploys reserve units into active battles.
  6. `AttackTargetOverseer$$SetEnemyStructureUtilities` (`0x18361B680`) — scores enemy listening posts/structures.
  7. `SetupBuildingCluster` (`0x1835855B0`), `SetupThreatCluster` (`0x1835858E0`), `AttackClusterSolver$$Solve` (`0x183619E80`) — clusters enemy forces into attack targets.
  8. Task updates: `UpdateConquerTasks` (`0x183587D20`), `UpdateBuildTasks` (`0x183588670`), `UpdateBackToBaseTasks` (`0x183588840`), `UpdateConsolidateTasks` (`0x183586D20`), `UpdateCombatRetreatTasks` (`0x1835869D0`), `UpdateRetreatTasks` (`0x183586680`), `UpdateAttackTasks` (`0x183586100`), `UpdateScoutTasks` (`0x183587070`).
  9. `CombatTaskForceBuilder$$Build` (`0x183632A30`) & `SkirmishAIPlanner$$SolvePlan` (`0x18358CED0`): Generates candidate `(Task, TaskForce)` pairs, prunes (`ScoreThresholdPruner` @ `0x18360F4E0`, `TopKSubsetsPruner` @ `0x183610680`), and solves via `BranchAndBoundPlanFinder$$Solve` (`0x18362DED0`) or `ExhaustivePlanFinder$$Solve` (`0x18363C060`).
- **`SkirmishAIPlanner$$ApplyPlan`** (`0x1835846E0`) & **`Update`** (`0x1835852C0`): Commits the winning `Plan` and ticks `Blackboard$$Update` (`0x1836292A0`), `ConstructionScheduler`, and `PurchaseScheduler$$UpdateAgents`.

### 1.3 Spatial & Threat Representation (`ControlGraph` & `TerritoryControlSystem`)
- **`KingArt.BattleLib.AI.ControlGraph`** (`0x183553F10`–`0x18355A9B0`): Grid storing per-team influence, threat (weighted by weapon range), presence, combat heat, heat history, frontline distance, and `FastSafePathMap` (`0x18355B480`) for threat-aware routing (`GetSafePath` @ `0x18355A5D0`).
- **`TerritoryControlSystem$$UpdateControl`** (`0x1836018B0`): Updates `ControlGraph` from all units (`Battle + 0x78` -> `+0x38`) and armed structures (`Battle + 0x230` with `CombatSystem$$HasWeapon`), calling `ControlGraph$$AddInfluence` (`0x183554FA0`) and `ControlGraph$$AddThreat` (`0x183555070`).

### 1.4 Economy & Build Orders (`PurchaseScheduler` & `GamePhase`)
- **Phases**: `GamePhaseType` (`UltraEarly`, `Early`, `EarlyMid`, `Mid`, `LateMid`, `Late`, `End`) backed by `GamePhaseSimulationData` (`0x18360C8F0`), defining army count/rating targets, income/noosphere targets, unit whitelists, `CompositionSet`s, `MaxCompositionTier`, production structures, fortifications, and upgrade whitelists.
- **Utility-based purchasing**: `PurchaseScheduler$$TryChooseBestAgent` (`0x183676B10`) polls its `IPurchaseAgent`s (`NoosphereNetworkAgent`, `CombatUnitAgent`, `ResearchAgent`, `ResourceUpgradeAgent`, `SteeleAgent`, `BuildingUpgradeAgent`, `UnitUpgradeAgent`, `ReinforceAgent`, `HeroAgent`, `FortificationAgent`, `ReserveUnitAgent`, etc.) and executes the highest-utility agent, then sets `_nextPurchaseCooldown = 10` (`+0x70`, decremented once per `Plan()` cycle = `10 * plannerCount` ticks).
- **`CombatUnitAgent$$ComputeUtilityValue`** (`0x183661840`): Combines `TotalResourcesSpentSinceLastPurchase`, army count/rating deficit against `GamePhase` minimums, and `GetUrgencyValue` (`0x183661700`).

---

## 2. Difficulty Scaling & Cheats

`AIDifficulty` (`KingArt.BattleLib.Config.OperatorConfigs.AIDifficulty`): `VeryEasy` (0), `Easy` (1), `Medium` (2), `Hard` (3), `VeryHard` (4).

### 2.1 Per-Phase `DifficultySettings` (`KingArt.BattleLib.AI.DifficultySettings`)
`GamePhaseSimulationData.DifficultySettings` (`+0xF0`) maps `AIDifficulty` to `DifficultySettings` (`0x18360C7A0`):

| Field | Offset | Accessor / Hook | Effect (with shipped values from `notes/game-config-values.md`) |
|---|---|---|---|
| `CombatParameters` | `+0x10` | `GamePhase$$GetCombatParameters` (`0x183656090`) | `CombatAdvantage`, `MaxCombatAdvantageFactor`, `HillFunctionSteepness`, `InCombatHillFunctionSteepness`. |
| `ResourceUpgradeSpentResources*` / `SatisfactionWeight` | `+0x20`–`+0x28` | `GamePhase$$GetResourceUpgrade*` (`0x183656BA0`–`0x183656EA0`) | Controls eagerness to upgrade resource points. |
| `BlockedResourcesAmount` | `+0x30` | `GamePhase$$GetBlockedResources` (`0x183656200`) | `PurchaseScheduler$$CanPayResources` (`0x1836777C0`) -> `ApplyBlockedResources` (`0x183677950`) inflates item costs by `BlockedResourcesAmount` (`HoardResourcesAmount`). Active on VE/E/M; empty `[]` on H/VH. |
| `UseAutoReinforcement` | `+0x38` | `GamePhase$$UseAutoReinforce` (`0x183656370`) | Toggled in `Blackboard$$InitializeNewGamePhase` (`0x18362A0E0`) via ability tag `8` on `Battle + 0x1F8`. `0` on VE/E/M; `1` on H/VH. |
| `UseAllAutoAbilities` | `+0x39` | `GamePhase$$UseAllAutoAbilities` (`0x1836564E0`) | Toggled in `Blackboard$$InitializeNewGamePhase` (`0x18362A0E0`) for tags `!= 0 && != 8`. `0` on VE/E; `1` on M/H/VH. |
| `MakeSuicidal` | `+0x3A` | `GamePhase$$MakeSuicidal` (`0x183656650`) | Read in `UtilityCalculator$$ComputeUnitCombatStatus` (`0x183650070`) to set `UnitCombatStatus.IsFightingSuicidal` (`+0x5`). `1` on VE/E; `0` on M/H/VH. |
| `MaxOffensiveAttackTasks` | `+0x3C` | `GamePhase$$GetMaxOffensiveAttackTasks` (`0x1836567C0`) | Passed into `SolvePlan` (`0x18358CED0`): `0` (VE), `1` (E/M), `-1` unlimited (H/VH). |
| `BuffsIdentifier` | `+0x40` | `GamePhase$$GetBuffs` (`0x183656930`) | Swapped in `Blackboard$$InitializeNewGamePhase` (`0x18362A0E0`) via `BuffSystem` (`Battle + 0x208`, handles in `_appliedBuffs` `+0x1F8`). None on VE–H; VH gets `+50%` income (`UltraEarly`) then `+85%` Req/Pow or `+75%` Dominion (`Early`–`End`). |

### 2.2 Auto-Ability Cooldowns & Reaction Delays
- **`AutoAbilitySystem$$GetDifficultyForGameAiDifficulty`** (`0x183549100`): Maps `AIDifficulty` `0..4` to `-2, -1, 0, 1, 2`.
- **`AutoAbilitySystem$$ApplySkirmishDifficulty`** (`0x183548810`): Scales token cooldowns (`AlterAllEntityTokenCooldowns`) and per-tag delay distance/max delay (`AlterBattleSlotDelayDistance` `+0x14`, `AlterBattleSlotDelayMaxDelay` `+0x18`). In shipped data, VE/E disable auto-ability tags, M uses defaults, and H/VH zero out `MaxDelayMultiplier` and `ReinforceTokenCooldownMultiplier` for tags `3, 8, 12`.

### 2.3 Human Player Difficulty Buffs
- **`Battle$$ApplyGameDifficultyBuffs`** (`0x1830C7DB0`) & **`GetGameDifficultyPlayerBuffIdentifier`** (`0x1830C8470`): Checks `Battle.GameDifficulty` (`*(Battle + 0x2E8) + 0x10`). Only for `-2` (`Story`: `-50%` damage taken, `+50%` income) and `-1` (`Easy`: `-25%` damage taken, `+25%` income) does it buff human-operated slots (`GetHumanOperatedBattleSlots`). For `Normal`/`Hard`/`Insane` (`0, 1, 2`), it returns without buffing players.

---

## 3. Target Selection, Retreats, Captures & Threat Reaction

### 3.1 Combat Outcome Prediction & Attack Execution
- **`TacticalPlanner$$PredictEffectiveStrength`** (`0x1835B0D60`) & **`PredictOutcome`** (`0x1835B1230`):
  - Evaluates `fighterStrengthAccu`, `fighterToDeathStrengthAccu`, `backupStrengthAccu`, `timedBackupStrengthAccu`, and `targetStrength` using `EffectiveStrengthFunction` (`0x1835B14F0`).
  - `PredictOutcome` returns `min(1.0, effectiveStrength / (fighterStrengthAccu + backupStrengthAccu))` — notably excluding `fighterToDeathStrengthAccu` from the denominator (and `PredictOutcomeInCombat` @ `0x1835B12B0` divides by `fighterStrength` only, excluding `suicidalFighterStrength`).
- **`UtilityCalculator$$ComputeAttackUtility`** (`0x18364F130`): Multiplies `behaviourWeight * targetBaseUtility * sum(unitContributions) * predictedOutcome`.
- **`AttackAssignment$$Update`** (`0x183612410`): Dispatches `AttackTargetAction` (`0x1831BD220`) -> `AttackTargetAction$$Execute` (`0x1831BDB50`) -> `AttackTargetOrder$$Init` (`0x1834F0EC0`), which delegates per-squad targeting to `AttackTargetDistribution` (`0x1834DA3E0`, `0x1834DCC90`).

### 3.2 Retreats (`CombatRetreatTask` vs `RetreatTask`)
- **Combat Retreat (`UtilityCalculator$$ComputeUtility(CombatRetreatTask)` @ `0x183650D80`)**:
  - For each unit in `CombatRetreatTaskForce` (`_incomingDamage` at `+0x40`, `_health` at `+0x48`), queries `TerritoryControlSystem$$TryGetThreatRatio` (`0x1836069A0`) and computes **threat-adjusted Time-to-Death (TTD)**: `_health[i] / ((normalizedThreat + 1.0) * _incomingDamage[i])`, normalized between global thresholds (`+0x130`..`+0x134`), clamped to `[0, 1]`, averaged across the task force, and scaled by `BehaviourUtility` and task-force strength.
  - **`CombatRetreatTaskForce$$Validate`** (`0x183648550`) removes any unit where `Blackboard$$UnitFightsToDeath` (`0x183628800`) is true.
- **Single-Unit Retreat (`UtilityCalculator$$ComputeUtility(RetreatTask)` @ `0x183650AE0`)**:
  - Requires `Count == 1`, `IncomingDamage > 0` (`RetreatTaskForce + 0x38`), and a valid retreat ability (`RetreatTask + 0x2C != -1`).
  - Takes `max(ttdUrgency, healthRatioUrgency)`, where `ttdUrgency` evaluates `CombinedHealth / ((threatUtility + 1.0) * IncomingDamage)` (`+0x3C` / `((threat + 1.0) * +0x38)`) and `healthRatioUrgency` uses `TerritoryControlSystem$$GetHealthRatio` (`0x1836066D0`).
- Both look up the unit's retreat ability (`tag = 6`) via `CombatRetreatTask$$Update` (`0x18364B680`) and `RetreatTask$$Update` (`0x18364C660`).

### 3.3 Capturing Points & Threat Reaction
- **Point Capture**: `SkirmishAIPlanner$$UpdateConquerTasks` (`0x183587D20`) creates/confirms `ConquerTask`s for uncaptured/contested resource & capture points, skipping ally-claimed points (`IsOrderedToBeConqueredByAlly` @ `0x183588AF0`). `ConquerAssignment$$Start` (`0x183617E30`) / `Update` (`0x183617F70`) routes squads along `SafePath`.
- **Threat Reaction & Base Defense**: `BaseAttackDetector$$DetectBaseThreat` (`0x18361BF40`) checks `ControlGraph$$GetMaxThreatRatio` around `_hqPosition`; `StrategicAreaHandler$$FindThreats` (`0x183646AF0`) posts defensive targets (`Blackboard$$PostDefensiveTarget`).
- **Reserves**: `DeployPlanner$$Plan` (`0x18363AE20`) & `TryFindSuitableBattle` (`0x18363B370`) require `BattleObserver$$IsLargeAttackActive` (`0x18361C8E0`) and `!IsTargetRetreating`.

---

## 4. Concrete Quirks & Exploitable Behaviors

1. **Asymmetric "Soft FoW" vs. Omniscient Defense/Economy**:
   - `TerritoryControlSystem$$UpdateControl` (`0x1836018B0`), `StrategicAreaHandler$$FindThreats` (`0x183646AF0`), and `AttackTargetOverseer$$SetEnemyStructureUtilities` (`0x18361B680`) have **no FoW checks**.
   - Offensive clustering in `AttackClusterSolver$$IsKnown` (`0x18361AE90`) uses a soft heuristic (`ControlGraph$$GetInfluence > 0`, `IsCloseToKnownZone`, or `IsCloseToDrop`).
2. **Staggered `Prepare` & `Plan` Ticks**:
   - Both `AISystem$$Prepare` (`0x18355E650`) and `AISystem$$Plan` (`0x18355E7D0`) stagger across `plannerCount` (`tick % plannerCount == i`), multiplying cooldowns like `_nextPurchaseCooldown = 10` by `plannerCount`.
3. **Anti-Focus-Fire Target Spreading**:
   - `AttackTargetDistribution$$TryGetRedistributedAttackTarget` (`0x1834DCC90`) explicitly prefers the closest enemy with `0` current attackers before falling back to nearest enemy — actively spreading damage instead of finishing low-HP squads.
4. **Listening Post Priority Bias**:
   - `AttackTargetOverseer$$SetEnemyStructureUtilities` (`0x18361B680`) assigns a fixed utility (`+0x1C0`) to all enemy listening posts regardless of FoW.
5. **Unretreatable "Fight to Death" Units**:
   - `CombatRetreatTaskForce$$Validate` (`0x183648550`) strips `UnitSettings.FightToDeath` units (`0x183628800`), preventing them from ever being assigned to `CombatRetreatTask`.

---

## Verification Log (5-Loop Audit)
- **Loop 1 (VA/offset/formula audit)**: Caught and fixed **two major formula errors** from the initial pass: (1) `CombatRetreatTask` (`0x183650D80`) and `RetreatTask` (`0x183650AE0`) compute threat-adjusted Time-to-Death `Health / ((threat + 1) * IncomingDamage)` (confirmed via `CombatRetreatTaskForce` `+0x40`/`+0x48` and `RetreatTaskForce` `+0x38`/`+0x3C` in `dump.cs`), NOT `IncomingDamage / Health` or `noDamageTime`; (2) `TacticalPlanner$$PredictOutcome` (`0x1835B1230`) divides by `fighterStrengthAccu + backupStrengthAccu` (excluding `fighterToDeathStrengthAccu`), NOT `fighterStrength + targetStrength`.
- **Loop 2 (Callee depth)**: Decompiled `Battle$$ComputeTick` (`0x1830C0BC0`), `AISystem$$Plan` (`0x18355E7D0`), `TacticalPlanner$$PredictOutcomeInCombat` (`0x1835B12B0`), `AttackTargetAction$$Execute` (`0x1831BDB50`), and `AttackTargetDistribution$$TryGetRedistributedAttackTarget` (`0x1834DCC90`). Confirmed `AISystem$$Plan` staggers `Plan()` across `plannerCount` ticks, and discovered `AttackTargetDistribution`'s anti-focus-fire spreading.
- **Loop 3 (Shipped data cross-check)**: Cross-checked against `notes/game-config-values.md` (`TickRate = 16`, `BlockedResourcesAmount = []` on Hard/VH, VH `+50%/+85%/+75%` income buffs, Story/Easy player buffs, `auto_ability_difficulty_config` zeroed delays on H/VH).
- **Loop 4 (Adversarial falsification)**: Checked all 49 `*ConsiderationSystem`s in `KingArt.BattleLib.AI` and confirmed `TacticalBehaviourSystem` (`0x1835FBC30`) is separate from `SkirmishAIPlanner`'s `AttackTargetAction -> AttackTargetOrder -> AttackTargetDistribution` path.
- **Loop 5 (Polish & hygiene)**: Scrubbed personal paths, verified all VAs/offsets, and integrated exact findings.
