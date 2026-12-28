# Dawn of War IV — Skirmish AI

*How the AI plans, what each difficulty changes, how each faction plays, and where it is weak. Section 7 lists other shipped game settings.*

## TL;DR

- **How it plans**: each AI has a strategic planner (`SkirmishAIPlanner`) with a `Blackboard`, a threat and influence map (`ControlGraph`), purchasing agents (`PurchaseScheduler`), a combat predictor (`TacticalPlanner`), and a search for the best set of tasks (`BranchAndBoundPlanFinder` / `ExhaustivePlanFinder`). AI players take turns: one plans per tick. A separate `TacticalBehaviourSystem` (`0x1835FBC30`, 49 `*ConsiderationSystem`s) runs scripted campaign behavior.
- **What it sees**: threat, defense and structure scoring ignore fog of war. Attack planning uses a softer rule based on influence and nearby zones, not real vision.
- **Difficulty**: Hard has no income bonus. Very Hard gets **+50%** income at the very start, then **+85%** Requisition and Power (**+75%** Dominion for Necrons).
- **It doesn't understand counters**: every unit is reduced to one strength number, `rating * health`. Armor type, anti-tank versus anti-infantry, and melee versus ranged are never considered, in fights or in production.
- **It spreads its fire** across targets nobody is attacking yet, instead of finishing weak squads.
- **Faction logic is uneven**: AdMech, Necrons and Space Marines have dedicated agents. Orks have none, not even for Waaagh!.

Ideas for improving it are in the [AI mod design](../mod-designs/ai.md). For multiplayer lockstep, lobbies, and post-match hooks see [Multiplayer, lobbies and modding safety](multiplayer-and-lobbies.md).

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
- **Shared-cache bug in `FastSafePathMap$$Setup`** (`0x18355B480`): `BaseCost` (`static +0x10`) and `Neighbours` (`static +0x18`) are shared statically across all `FastSafePathMap` instances and guarded only by static `_threatRevision` (`+0x28`) and `_conRevision` (`+0x30`), plus the caller map's `TeamIndex` (`+0x10`). It never checks which team actually built the static `BaseCost` buffer. Because an AI's `Prepare()` runs before that tick's threat map update, it can reuse the previous AI's costs (avoiding its own army instead of the enemy's) or stamp stale `Neighbours` as current after buildings alter the mesh. Giving one side its own `ControlGraph` / map pool alone changes both sides' routes.

### 1.4 Economy & Build Orders (`PurchaseScheduler` & `GamePhase`)
- **Phases**: `GamePhaseType` (`UltraEarly`, `Early`, `EarlyMid`, `Mid`, `LateMid`, `Late`, `End`) backed by `GamePhaseSimulationData` (`0x18360C8F0`), defining army count/rating targets, income/noosphere targets, unit whitelists, `CompositionSet`s, `MaxCompositionTier`, production structures, fortifications, and upgrade whitelists.
- **Utility-based purchasing**: `PurchaseScheduler$$TryChooseBestAgent` (`0x183676B10`) polls its `IPurchaseAgent`s (`NoosphereNetworkAgent`, `CombatUnitAgent`, `ResearchAgent`, `ResourceUpgradeAgent`, `SteeleAgent`, `BuildingUpgradeAgent`, `UnitUpgradeAgent`, `ReinforceAgent`, `HeroAgent`, `FortificationAgent`, `ReserveUnitAgent`, etc.) and executes the highest-utility agent, then sets `_nextPurchaseCooldown = 10` (`+0x70`, decremented once per `Plan()` cycle = `10 * plannerCount` ticks).
- **`CombatUnitAgent$$ComputeUtilityValue`** (`0x183661840`): Combines `TotalResourcesSpentSinceLastPurchase`, army count/rating deficit against `GamePhase` minimums, and `GetUrgencyValue` (`0x183661700`).

---

## 2. Difficulty Scaling & Cheats

`AIDifficulty` (`KingArt.BattleLib.Config.OperatorConfigs.AIDifficulty`): `VeryEasy` (0), `Easy` (1), `Medium` (2), `Hard` (3), `VeryHard` (4).

### 2.1 Per-Phase `DifficultySettings` (`KingArt.BattleLib.AI.DifficultySettings`)
`GamePhaseSimulationData.DifficultySettings` (`+0xF0`) maps `AIDifficulty` to `DifficultySettings` (`0x18360C7A0`):

| Field | Offset | Accessor / Hook | Effect (shipped values in sections 2.4 to 2.6) |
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

Shipped values (`1a4c33844698ce8a9be65862141a62a4.bundle`):

- `skirmish_delay_config`: `MaxDelay` by `AbilityTag`: tag `12` (`20s`), tag `3` (`10s`), tag `8` (`10s`), tags `1,2` (`20s`), tags `4,5` (`30s`), tag `6` (`60s`). (`campaign_delay_config` raises tag `12` to `50s`, tag `3` to `20s`, tag `8` to `30s`.)
- `skirmish_token_config`: `TokenCooldown` by `TokenType`: `1` (`5s`), `2..4` (`30s`), `5` (`30s`, `TokenCount=2`), `7` (`0s`), `6` (`60s`).
- `auto_ability_difficulty_config`: `GameDifficulty` `-1`/`-2` disable all auto-ability tags (`Disabled=1`), `0` uses defaults, `1`/`2` zero out `MaxDelayMultiplier` and `ReinforceTokenCooldownMultiplier` for tags `3, 8, 12`.

### 2.3 Human Player Difficulty Buffs
- **`Battle$$ApplyGameDifficultyBuffs`** (`0x1830C7DB0`) & **`GetGameDifficultyPlayerBuffIdentifier`** (`0x1830C8470`): Checks `Battle.GameDifficulty` (`*(Battle + 0x2E8) + 0x10`). Only for `-2` (`Story`: `-50%` damage taken, `+50%` income) and `-1` (`Easy`: `-25%` damage taken, `+25%` income) does it buff human-operated slots (`GetHumanOperatedBattleSlots`). For `Normal`/`Hard`/`Insane` (`0, 1, 2`), it returns without buffing players.
- The shipped buffs are `buff_player_difficulty_story` and `buff_player_difficulty_easy` (`5de6a6d121a7e45ec663d0eda8464f9f.bundle`); the income part covers Requisition, Power and Dominion. The same bundle holds `buff_skirmish`, with `CommandPointsGrantMultiplier` `RelativeModifier = +0.60`.

### 2.4 Shipped Difficulty Flags and Hoarding
These are the `GamePhaseDifficultySettings` objects, named `diff_<faction>_<01..07>_default`, in `e240065bcb5c30b1c5a2c13f429ee677.bundle`. VE to VH are Very Easy to Very Hard; Adm, Nec, Ork and Spm are Adeptus Mechanicus, Necrons, Orks and Space Marines.

Across all 4 factions (`adm`, `nec`, `ork`, `spm`) and all 7 phases (`01_ultraearly` .. `07_end`):

| Difficulty | `MaxOffensiveAttackTasks` | `UseAutoReinforcement` | `UseAllAutoAbilities` | `MakeSuicidal` | `HoardResourcesAmount` (`0=Req, 1=Pow, 5=Dom`) | `BuffsIdentifier` |
|---|---|---|---|---|---|---|
| **VE** | `0` | `0` | `0` | `1` | Adm `0:600..6000, 1:120..260`; Spm `0:600..5200, 1:200..400`; Ork `0:800..5600, 1:140..300`; Nec `5:125..950` | None |
| **E** | `1` | `0` | `0` | `1` | Adm `0:300..3000, 1:60..150`; Spm `0:300..2600, 1:100..300`; Ork `0:400..2800, 1:70..150`; Nec `5:80..900` | None |
| **M** | `1` | `0` | `1` | `0` | Adm `0:150..1500, 1:30..75`; Spm `0:150..1300, 1:50..150`; Ork `0:200..1400, 1:30..75`; Nec `5:40..525` | None |
| **H** | `-1` | `1` | `1` | `0` | `[]` (none) | None |
| **VH** | `-1` | `1` | `1` | `0` | `[]` (none) | `buffs_<faction>_veryhard_start` (01) / `buffs_<faction>_veryhard` (02–07) |

The Very Hard income buffs (`BuffConfigurations/SkirmishAI/*.asset`):

- **Adm / Ork / Spm** (`321cafda...`, `b815e78b...`, `6eb970b2...`):
  - `*_veryhard_start`: `IncomeBuffComponentData` `RelativeModifier = +0.50` on `Requisition (0)` and `Power (1)`.
  - `*_veryhard`: `IncomeBuffComponentData` `RelativeModifier = +0.85` on `Requisition (0)` and `Power (1)`.
- **Necron** (`3487c12c...`):
  - `buffs_necron_veryhard_start`: `IncomeBuffComponentData` `RelativeModifier = +0.50` on `Dominion (5)`.
  - `buffs_necron_veryhard`: `IncomeBuffComponentData` `RelativeModifier = +0.75` on `Dominion (5)`.

### 2.5 Shipped Combat Parameters
Each cell lists `CombatAdvantage`, `MaxCombatAdvantageFactor`, `HillFunctionSteepness`, `InCombatHillFunctionSteepness`.

| Faction | VE | E | M | H | VH |
|---|---|---|---|---|---|
| **Adm** | `1.40, 1.10, 5.0, 3.0` | `1.00–1.10, 1.10, 5.0, 3.0` | `1.20, 1.00, 5.0, 2.0` | `1.20, 1.00, 7.0, 4.0` | `1.20, 1.00, 7.0, 6.0` |
| **Nec** | `1.20, 1.10, 5.0, 2.5` | `0.55, 1.10, 5.0, 2.5` | `1.00–1.10, 1.10, 5.0, 2.0` | `1.00–1.10, 1.40, 5.0, 4.0` | `1.00–1.10, 1.40, 5.0, 6.0` |
| **Ork** | `1.20, 1.00–1.05, 9.0, 7.0` | `0.90–1.00, 1.00–1.05, 9.0, 7.0` | `0.90–1.00, 1.00, 9.0, 2.0` | `0.90–1.00, 1.00–1.05, 9.0, 4.0` | `0.90–1.00, 1.00–1.05, 9.0, 4.0` |
| **Spm** | `1.40, 1.80–2.00, 7.0, 4.0` | `1.00–1.20, 1.80–2.00, 7.0, 4.0` | `1.20, 1.80, 7.0, 4.0` | `1.20, 1.80, 7.0, 6.0–8.0` | `1.20, 1.80, 7.0, 6.0` |

### 2.6 Shipped Base Attack and Defense Thresholds
From `GameSituationSetupDefault`, in the same bundle as 2.4:

- **BaseAttackDetection**: `MaxThreatRatio = 1.1`, `MinThreatRatio = 0.7`, `DefenseCombatAdvantage = 0.0`.
- **EarlyBaseDefense**: `MaxEarlyGamePhaseIndex = 2`, `CriticalTargetUtility = 2.0`, `DefenseCombatAdvantage = 1.0`.
- **RedAlertBaseDefense**: `MainDefenseUtility = 2.0`, `SecondaryDefenseUtility = 1.0`, `CounterAttackUtility = 0.8`, `InCombatHillFunctionSteepness = 1.1`, `AttackUtility = 1.0`, `AllowConsolidate = 0`, `HealthRatioZeroValue = -2.0`, `HealthRatioMaxValue = -1.0`.
- **ActiveBaseAttack**: `MinArmyRating = 30`, `MinArmyCount = 5`, `StartCombatAdvantage = 1.5`, `StopCombatAdvantage = 1.0`, `StartFocusHqCombatAdvantage = 2.0`, `StopFocusHqCombatAdvantage = 1.334`, `BaseTargetUtility = 4.0`, `MaxCombatAdvantageFactor = 1.0`.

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

## 4. How It Measures Strength

### 4.1 Strength & Rating Formula (`SkirmishUnitStatus`)
- **`SkirmishUnitStatus$$GetStrength`** (`0x183644AF0`):
  - Returns `rating * GetHealthRatio(entityId)` (for armed structures, `rating` comes from structure simulation data `+0x28`).
- **`SkirmishUnitStatus$$GetUnitRating`** (`0x183644EC0`):
  - Starts from `UnitSimulationData.Rating` (or `+0x80` if `>= 0`).
  - Iterates completed entity upgrades (`UpgradeSystem$$TryGetEntityUpgrades`, status `== 2`): accumulates additive `RatingAdditive` (`+0x34`) and multiplicative `RatingMultiplier` (`+0x38`).
  - Queries `VeterancySystem` (`Battle + 0x88`): linearly interpolates `1.0 .. maxFactionVetMult` by `level / maxLevel` using per-faction constants (`+0x1C4` SpaceMarine, `+0x1C8` Ork, `+0x1CC` Necron, `+0x1D0` AdMech).
  - Final rating = `(int)(baseRating * totalMultiplier) + totalAdditive`.
- **`TerritoryControlSystem$$UpdateControl`** (`0x1836018B0`) feeds this scalar `strength` and `TryGetThreatRange` into `ControlGraph$$AddInfluence` (`0x183554FA0`) and `ControlGraph$$AddThreat` (`0x183555070`).
- **Implication**: A 500-rating anti-infantry squad and a 500-rating anti-tank squad are mathematically indistinguishable in `ControlGraph`, `TacticalPlanner`, and `UtilityCalculator`.

### 4.2 What Target Scoring Looks At
- **`TacticalPlanner$$PredictEffectiveStrength`** (`0x1835B0D60`) & **`EffectiveStrengthFunction`** (`0x1835B14F0`): Takes only scalar strengths (`fighterStrengthAccu`, `fighterToDeathStrengthAccu`, `backupStrengthAccu`, `timedBackupStrengthAccu`, `targetStrength`).
- **`UtilityCalculator$$ComputeAttackUtilityCache`** (`0x18364FC00`): Populates `AttackUtilityCache` (`SpatialUtility` `+0x0`, `ThreatUtility` `+0x4`, `HealthUtility` `+0x8`, `UnitCombatStatus` `+0xC`: `Strength`, `IsInCombat`, `IsFightingSuicidal`, `TimeToArrival`) using only:
  1. `ComputeUnitCombatStatus` (`0x183650070`): distance, weapon range, line-of-sight (`HasAttackTargetInRangeAndLineOfSight`), `IsInCombat`, and `MakeSuicidal`.
  2. `GetSpatialUtility` (`0x183651300`): travel time.
  3. `GetThreatUtility` (`0x183652020`): local `ControlGraph` threat ratio.
  4. `GetAttackHealthUtility` (`0x183652850`): unit HP ratio.
- **`AttackTargetDistribution$$TryGetRedistributedAttackTarget`** (`0x1834DCC90`): Picks the closest target with `0` attackers (fallback: nearest target) — zero armor/weapon-counter or low-HP focus-fire logic.
- `PurchaseLord$$CollectCompositionOptions` (`0x183673B50`) ignores matchups in the same way when choosing what to build (section 6.2).

---

## 5. Faction Logic

### 5.1 Adeptus Mechanicus (`Faction == 4`)
- **`NoosphereNetworkAgent$$Plan`** (`0x1836659F0`):
  - Guards on `*(int*)(Blackboard + 0x150) == 4`.
  - Collects owned Noosphere range providers (`FillOwnedNoosphereNetworkRangeProviders`), strips disconnected ones (`NoosphereNetworkSystem$$IsInNetwork`), runs `CollectDiconnectedPointProviders` (`0x1836661A0`), and scores relay placements via `GetConnectivityUtility` (`0x183667170`).
- **`GamePhaseADM$$GetBuildingUpgradeOptionUtility`** (`0x183657820`): Faction-specific building upgrade scorer.
- **Weakness**: Reactive — only bridges disconnected nodes rather than proactively pushing Noosphere coverage toward contested VPs/frontlines.

### 5.2 Necrons (`Faction == 3`)
- **`ResurrectionAgent$$Plan`** (`0x18366D2E0`) & **`SetResurrections`** (`0x18366D910`):
  - Scans recoverable unit identifiers, checks `CanProduceUnitToResurrect` (`0x18366DC90`), and queues resurrections directly in `PurchaseScheduler$$Execute` (`0x183676060`). This **bypasses `TryChooseBestAgent` utility competition**, though it is still gated by the top-of-method `_nextPurchaseCooldown > 0` early return.
- **`SteeleAgent$$SetAgentActiveStatus`** (`0x18366E740`) & **`GetOptionUtilityValue`** (`0x18366F260`):
  - Sets `_isActive = (_steelesInConstruction.Count == 0)` (`+0x80`), hard-capping Necron AI to **1 Stele under construction at a time**.
  - Scores placements via `GetOptionStabilityUtility` (`0x18366F6F0`), `GetOptionContributionUtility` (`0x18366F800`), `GetHqDistanceUtility` (`0x18366FA10`), `ControlGraph$$GetAge`, and `GetOptionThreatUtility`.
- **`GamePhaseNEC$$GetBuildingUpgradeOptionUtility`** (`0x183657AD0`): Pure time-to-afford Hill curve (`sqrt(1 / (1 + (t / t0)^p))`).
- **Weakness**: One-Stele-at-a-time cap plus `ControlGraph$$GetAge` and threat penalties keep Necron Dominion expansion slow and conservative.

### 5.3 Space Marines (`Faction == 1`)
- **`DropStratagemAgent$$SetReadyToExecute`** (`0x1836553A0`) & **`BombardmentStratagemAgent$$SetReadyToExecute`** (`0x183654760`):
  - Wait for `BattleObserver$$IsLargeAttackActive` (`0x18361C8E0`), run `Vectrics.Circle$$FindOptimalCircle` over attacker positions (fallback: attacker centroid), and legalize via `AsyncMeshCollisionModel$$Legalize`.
- **`DeployPlanner$$Plan`** (`0x18363AE20`) & **`TryFindSuitableBattle`** (`0x18363B370`): Deploys reservists only into active large battles where `!IsTargetRetreating`.
- **`GamePhaseSPM$$GetBuildingUpgradeOptionUtility`** (`0x183657B70`): Boosts utility (`+0x100`/`+0x104`) when an upgraded building unlocks planned/considered units (`CanUpgradedBuildingProduceUnit`).
- **Weakness**: Drops/reserves land on the existing engagement centroid rather than flanking enemy artillery/backlines, and never deploy proactively to capture unguarded points.

### 5.4 Orks (`Faction == 2`)
- **No Dedicated Macro/Waaagh! Agent**: Only `GamePhaseORK` (`0x183658ED0`–`0x183659010`) exists for phase transitions; Waaagh! abilities and Ork economy use generic `AutoAbilitySystem` and `PurchaseScheduler`.
- **Weakness**: With no melee-vs-ranged matchup awareness in `UtilityCalculator` and no coordinated Waaagh! charge trigger, Ork AI trickles melee mobs into ranged killzones and pops Waaagh! without massing.

---

## 6. Weak Spots

### 6.1 One Purchase Every `10 * plannerCount` Ticks
- **Evidence**:
  - `PurchaseScheduler$$ExecuteBestPurchase` (`0x183676DA0`) sets `*(int*)(this + 0x70) = 10` (`_nextPurchaseCooldown`).
  - `PurchaseScheduler$$Execute` (`0x183676060`) decrements `_nextPurchaseCooldown` by 1 and returns early (also gating `ResurrectionAgent$$SetResurrections`!).
  - `AISystem$$Plan` (`0x18355E7D0`) only invokes `planner.Plan()` when `Battle.CurrentTick % plannerCount == i`.
- **Impact**: At `TickRate = 16`, each AI can make at most one purchase every **20 ticks (`1.25s`) with 2 AI players**, **40 ticks (`2.5s`) with 4**, or **80 ticks (`5.0s`) with 8**, regardless of banked resources or idle production buildings.

### 6.2 No Counter-Building
- **Evidence**:
  - `CombatUnitAgent$$ChooseNextSpawn` (`0x183660CE0`) -> `GetFilteredWhitelist` (`0x183660E50`) filters `GamePhase.UnitWhitelist` only by `AbstractUnitAgent$$CanProduceUnit`.
  - `PurchaseLord$$TryChooseNextUnit` (`0x183672920`) -> `CollectCompositionOptions` (`0x183673B50`) -> `ChooseCompositionRandomly` (`0x1836744C0`, using `Blackboard.Random` at `+0x168`) chooses compositions purely from static `GamePhase` weights and tier guaranteed-pick counters.
- **Impact**: The AI never inspects enemy armor classes or unit types (e.g., massed vehicles vs. infantry) to bias production toward counters.

### 6.3 Money Held Back on Medium and Below
- `PurchaseScheduler$$CanPayResources` (`0x1836777C0`) -> `ApplyBlockedResources` (`0x183677950`) adds `BlockedResourcesAmount` to every cost check, so easier AIs sit on unspent resources (section 2.1). It is empty on Hard and Very Hard.
- **Seen in matches**: medians 7 minutes into 31 AI-only 1v1 skirmishes on build `27447005`, Hard against Medium with the same faction on both sides, on four of the game's own maps (7–8 matches per faction):

  | Faction | Units, Medium / Hard | Unspent Requisition, Medium / Hard |
  |---|---|---|
  | Space Marines | 3 / 7 | 842 / 73 |
  | Orks | 6 / 11.5 | 682 / 63 |
  | Adeptus Mechanicus | 4 / 9 | 703 / 82 |
  | Necrons | 6.5 / 9 | not comparable: they barely use Requisition |

- **Space Marines look the most passive** because they also have the lowest early targets: [narfman0/dow4-notes](https://github.com/narfman0/dow4-notes) read a `DesiredArmyCount` of 2 / 2 / 3 for their first three phases, against 4 or more for the others. In its runs a Medium Space Marine AI stayed at two squads even without the map's income penalty, while a Very Hard one expanded and built 7 units in 7 minutes. Test AI changes on Hard or above, or this hides the result.

### 6.4 Tech Locked to Game Phases
- **Evidence**: `GamePhaseSimulationData` (`0x18360C8F0`) hard-defines `UnitWhitelist` (`+0x58`), `MaxCompositionTier` (`+0x68`), `DesiredProductionStructures` (`+0x88`), `DesiredBuildingUpgrades` (`+0x98`), and `RequiredUnitUpgrades` (`+0xA8`), updated only on phase transitions in `Blackboard$$SetGamePhase` (`0x183629E30`).
- **Impact**: `ResearchAgent$$Plan` (`0x183669F00`), `BuildingUpgradeAgent$$Plan` (`0x18365F850`), and `UnitUpgradeAgent$$Plan` (`0x183670190`) cannot dynamically pivot outside the current `GamePhase` whitelist.

### 6.5 Trickling Into Fights
- **Evidence**:
  - `CombatTaskForceBuilder$$WithinExhaustiveSearchLimit` (`0x183632D10`) switches from `BuildExhaustive` (`0x183632D80`) to `BuildTactical` (`0x183632F50`) / `BuildStrategic` (`0x183633140`) when unit/task combinations exceed the limit.
  - `BuildTactical` caps search depth (`+0x34` / `+0x3C`), and `TrySelectCoreTeam` (`0x183633470`) greedily adds units until `PredictOutcome` (`0x1835B1230`) reaches threshold (`+0x54`) or marginal utility drops below `1.0`.
  - `BranchAndBoundPlanFinder$$Search` (`0x18362F240`) aborts early (`Stats + 0x28 = 1`) once `_workBudget` (`+0x58`) is hit after finding any complete plan (`_hasCompletePlan` at `+0x60`).
- **Impact**: In large mid/late-game battles, search truncates early and sends under-strength task forces piecemeal into entrenched enemies.

### 6.6 Spread Fire and No Micro
- **Evidence**:
  - `AttackAssignment$$Update` (`0x183612410`) dispatches `AttackTargetAction` (`0x1831BD220`) -> `AttackTargetOrder$$Init` (`0x1834F0EC0`), which calls `AttackTargetDistribution$$DistributeAttackTargets` (`0x1834DA3E0`) and `TryGetRedistributedAttackTarget` (`0x1834DCC90`).
  - `TryGetRedistributedAttackTarget` (`0x1834DCC90`) explicitly picks the **closest enemy with `0` attackers first**, falling back to nearest enemy by squared distance — with **zero HP, armor, or damage-type check**.
  - `AttackAssignment` has no kiting or directional cover-seeking logic (unlike Campaign's `TacticalBehaviourSystem` @ `0x1835FBC30`).
- **Impact**: AI spreads fire across healthy squads instead of eliminating low-HP squads to reduce incoming DPS, and fails to kite melee threats with ranged units.

### 6.7 Late Retreats
- **Evidence**:
  - `UtilityCalculator$$ComputeUtility(CombatRetreatTask)` (`0x183650D80`) computes per-unit threat-adjusted Time-to-Death `_health[i] / ((normalizedThreat + 1.0) * _incomingDamage[i])` (`CombatRetreatTaskForce` `+0x48` / `+0x40`), clamps to `[0, 1]`, and **averages** across the task force.
  - `CombatRetreatTaskForce$$Validate` (`0x183648550`) removes any unit where `Blackboard$$UnitFightsToDeath` (`0x183628800`) is true.
  - `UtilityCalculator$$ComputeUtility(RetreatTask)` (`0x183650AE0`) only evaluates single-unit task forces (`Count == 1`, `IncomingDamage > 0` at `+0x38`, valid retreat ability at `+0x2C != -1`).
- **Impact**: In multi-unit groups, one focused-down squad's low TTD is diluted by healthy squadmates' high TTD, delaying retreat; `FightToDeath` units are never retreated even under lethal fire.

### 6.8 Uneven Fog-of-War Rules
- `TerritoryControlSystem$$UpdateControl` (`0x1836018B0`), `StrategicAreaHandler$$FindThreats` (`0x183646AF0`) and `AttackTargetOverseer$$SetEnemyStructureUtilities` (`0x18361B680`) have **no fog-of-war checks**: defense and economy planning see everything.
- Attacks are more limited: `AttackClusterSolver$$IsKnown` (`0x18361AE90`) only accepts enemy clusters where `ControlGraph$$GetInfluence > 0`, `IsCloseToKnownZone`, or `IsCloseToDrop`.
- `SetEnemyStructureUtilities` also gives every enemy listening post a fixed utility (`+0x1C0`), seen or not.

### 6.9 Fog-of-War Chases and Reserve Relay Refunds
- **`AttackTargetAction._allowChaseIntoFogOfWar`** (`+0x30`, 6-arg constructor `0x1831BD220`, executed by `AttackTargetAction$$Execute` @ `0x1831BDB50`): AI attack orders can pass `allowChaseIntoFogOfWar = true`, allowing squads to keep chasing targets after losing vision.
- **`ReserveUnitAgent$$CheatRelayPurchase`** (`0x18366B780`): When purchasing a unit via reserve relay, the AI requires the full reserve price beforehand, then `CheatRelayPurchase` refunds the difference between the reserve cost and normal production cost.

### 6.10 Second-HQ Blind Spot
- **`ActiveBaseAttackSituation$$UpdateEnemyBases`** (`0x18363DE90`): Excludes any enemy `BattleSlotId` for which the planner knows two or more HQs, causing the AI to ignore that slot's base as an `ActiveBaseAttack` target.

### 6.11 `0/0 = NaN` in Resource Upgrade Utility
- **`ResourceUpgradeAgent$$GetOptionUtilityValue`** (`0x18366C730`): Evaluates a Hill curve `1 / (1 + (timeToAfford / halvingTime)^flatness)`. Shipped settings leave `halvingTime == 0` for Necrons in the first three game phases (all resources) and Orks in the first two (Power). Whenever `timeToAfford == 0` (affordable immediately), the division produces `0 / 0 = NaN`, so the upgrade is never selected while immediately affordable and is only picked while still unaffordable.

---

## 7. Other Shipped Settings

General game settings, not specific to the AI. The other notes refer to these values. Sections 7.1 to 7.3 are `GameConfiguration` (`game_settings.xml`, `id="main_game_settings"`).

### 7.1 Simulation, Economy & Combat Rules
| Setting | Value | Notes |
|---|---|---|
| `TickRate` | `16` | Simulation ticks/sec |
| `AIUpdateTickCount` | `4` | AI update interval in ticks |
| `AsyncTickProcessing` | `True` | |
| `RecordReplay` | `True` | |
| `MinimumIncomingDamageRatio` | `0.1` | 10% damage floor |
| `DamageReductionPerArmor` | `0.08` | Additive relative DR per unpenetrated armor |
| `MaxArmor` | `10` | |
| `ArmorOfContemptPerKill` | `200` | |
| `InvulnerabilitySaveVisualCooldown` | `5.0` | |
| `MeleeSpecialistMeleeDamageTakenMultiplier` | `0.7` | |
| `ShootIntoMeleeFightMultiplier` | `0.7` | |
| `InfantryStandingAttackConeAngle` | `360` | |
| `InfantryMovingDamageModifier` | `0.7` | |
| `InfantryMovingVisualAccuracyModifier` | `0.7` | |
| `StealthUnitsVisualHitAccuracyModifier` | `0.7` | |
| `AttachmentDamageSplitBiasThresholdFactor` | `1.2` | Hero vs attached unit HP ratio threshold |
| `BiasedAttachmentDamageSplit` | `0.9` | Replaces normal `0.666` split |
| `UnitDeathCostRefundPercentage` | `0.5` | |
| `ConstructionSiteRemovedRefundPercentage` | `0.5` | |
| `MinMemberHealthFractionAfterReinforce` | `0.001` | |
| `EnableReinforceEverywhere` | `True` | |
| `EnableThreatAwareRetreat` | `true` | |
| `RetreatReactionForceThreshold` | `15.0` | |
| `UnitDelayScale` | `1.0` | |
| `EnableAutoAbilities` | `True` | |
| `EnableChaseInFow` | `False` | |
| `EnableNoosphereVisionSystem` | `True` | `UnitBaseRadiusWeight=0.8`, `HeatPointRadius=18.0`, `HeatDelayMaxDistance=50.0` |
| `SpawnLordRatingMultiplier` | `1.0` | Easy `0.7`, Medium `1.0`, Hard `1.3`, VeryHard `1.5` |
| `GameDifficultyHardEnemyVeterancy` | `3` | |
| `GameDifficultyInsaneEnemyVeterancy` | `7` | |

### 7.2 Controls, Selection & Engagement Ranges
| Setting | Value |
|---|---|
| `SelectionDragThresholdPixelsAt1080p` | `80` |
| `SelectionDragMinHoldSeconds` | `0.1` |
| `PickingThreshold` | `2.3` |
| `SelectionCircleAdditionalGlobalIncrease` | `-0.4` |
| `QuickSaveInputDelay` / `QuickLoadInputDelay` | `2` / `10` |
| `UnitDefensiveMeleeEngagementRange` / `DisengagementRange` | `20` / `30` |
| `UnitDefensiveMeleeEngagementRange_MeleeOnly` / `DisengagementRange` | `50` / `60` |
| `UnitDefensiveRangedEngagementRange` / `DisengagementRange` | `20` / `30` |
| `UnitDefensiveUnprovokedEngagementRange` | `16` |
| `UnitAttackMoveEngagementRange` / `AidRange` | `30` / `60` |

### 7.3 Performance, LOD, VFX, Corpses & Threading Flags
| Setting | Value |
|---|---|
| `CullingEnabled` | `True` |
| `FrustumCullingRangeMin` | `15` |
| `CullOverheadUI` | `true` |
| `UseTimeSlicingForUI` | `False` |
| `UseTimeslicingForModelInstanceVfx` | `false` |
| `UseLODForModelInstanceVfx` | `false` |
| `EnableCorpses` / `EnableCorpsePartEntities` | `True` / `False` |
| `EnableSimpleDestructibles` / `EnableTargetableDestructibles` | `True` / `True` |
| `AnimatedECSObjects` / `SpawnECSEffects` / `SpawnECSLights` | `True` / `True` / `True` |
| `LoadECSBackgroundSubScenes` | `True` |
| `LOD0CapEnabled` / `LOD0UnitCount` / `LOD0CacheSize` / `LOD0ForceOn` | `True` / `3` / `16` / `False` |
| `LOD0SequentialProcessing` / `LOD0LimitBakePerFrame` | `False` / `0` |
| `CullingRangeLOD0` (`Tiny..Huge`) | `20, 25, 32, 35, 40` |
| `CullingRangeLOD3` (`Tiny..Huge`) | `40, 50, 60, 70, 80` |
| `CullingRangeLOD4` (`Tiny..Huge`) | `110, 120, 130, 140, 150` |
| `CullingRangeLOD5` (`Tiny..Huge`) | `230, 260, 310, 360, 400` |
| `CullingRangeModifier` (`Low/Med/High/Ultra`) | `0.8 / 1.0 / 1.25 / 1.5` |
| `DecaVFXInstanceLimit` | `[0, 128, 1024, 4096, 16384]` |
| `DynamicDecalVFXDisabled` / `StaticDecalVFXDisabled` | `False` / `False` |
| `DisableExplosionVFX` / `VFXDisabled` / `ProjectilesDisabled` | `False` / `False` / `False` |
| `LimitAnimationBudget` | (not overridden in XML; `0` / default) |
| `CheckUnitLimit` / `Warning` / `Error` | `True` / `150` / `200` |
| `MaxWorkUnitsPerCoDiFloodSearch` | `2560000` |
| `SimulationThreadDelayMs` / `VisualizationThreadDelayMs` | `0` / `0` |
| `MultiplayerPlaybackSpeedSlowdownThreshold` / `RecoverThreshold` | `0.2` / `0.9` |
| `UnloadUnusedAssets` | `True` |
| `UnityQualityLevelOverride` | `Medium` |

### 7.4 Resources and Income
From `ResourceConfiguration` (`config_dat/`, `id="main_resource_settings"`). How they are applied is in [Map and economy](map-and-economy.md).

- **Defaults**: `Requisition = 400` (`RequisitionBaseIncome = 5.167/s`), `Power = 10` (`PowerBaseIncome = 0.25/s`), `Waaagh = 10`, `Dominion = 20` (`DominionBaseIncome = 100`, `DominionMinIncome = 0.41`, `DominionMaxIncomeValue = 1.0`), `PopulationLimit = 200` (MP: 2–4 slots = `200`, 6 slots = `180`).
- **Requisition Marginal Tax Brackets** (excludes base income): `0–5/s: 0%`, `5–8.333/s: 10%`, `8.333–13.333/s: 33%`, `13.333+/s: 66%`.
- **Power Marginal Tax Brackets** (excludes base income): `0–1.5/s: 0%`, `1.5–1.75/s: 10%`, `1.75–2.0/s: 30%`, `2.0+/s: 50%`.
- **Ork Waaagh Letter Thresholds**: `W: 0–5`, `A: 5–10`, `A: 10–18`, `A: 18–28`, `G: 28–40`, `H: 40–55`, `!: 55–70`.
- **Command Point Rewards**: `+0.06` CP per `1000` recurring damage (`Nec`/`Adm`), plus per-action grants (e.g., `Reinforcing`: SPM `0.018`, AdMech `0.012`, Necron `0.0006`; `KillingEnemyUnit`: SPM `0.03`, Necron/AdMech `0.042`).

---

## Verification Log
- **Formulas corrected**: both retreat tasks use threat-adjusted time-to-death, `Health / ((threat + 1) * IncomingDamage)`, not `IncomingDamage / Health`. `PredictOutcome` divides by `fighterStrengthAccu + backupStrengthAccu`, not `fighterStrength + targetStrength`. The purchase cooldown is `10 * plannerCount` ticks, not 10.
- **Claim corrected**: `ResurrectionAgent` skips the utility competition but still waits for `_nextPurchaseCooldown`.
- **Followed into called methods**: `Battle$$ComputeTick` (`0x1830C0BC0`), `PredictOutcomeInCombat` (`0x1835B12B0`), the attack chain down to `TryGetRedistributedAttackTarget` (`0x1834DCC90`), `GetUnitRating` (`0x183644EC0`), and the Necron and Space Marine building scorers (`0x183657AD0`, `0x183657B70`).
- **Checked against shipped settings**: difficulty flags, income bonuses, player buffs and auto-ability delays (section 2).
- **Shipped values**: `GameConfiguration` values were checked against `dump.cs` offsets, all 28 `diff_*` objects were read, and the tax brackets match `BattleSlotResourceTaxHandler$$CalculateTaxes` (`0x183683560`).
- **Tried to disprove**: `AttackUtilityCache` and `AttackTargetDistribution` contain no armor or weapon-counter fields, `CollectCompositionOptions` and `ChooseCompositionRandomly` (`0x1836744C0`) contain no enemy-counter logic, and none of the 49 consideration systems feed the skirmish planner.
- **Faction IDs**: `SpaceMarine = 1`, `Ork = 2`, `Necron = 3`, `AdeptusMechanicus = 4`.
- **Added checks (build `27447005`)**: verified class fields and VAs in `symbols.tsv` / `dump.cs` for `FastSafePathMap$$Setup` (`0x18355B480`: static `BaseCost`, `Neighbours`, `_threatRevision`, `_conRevision`), `AttackTargetAction` (`_allowChaseIntoFogOfWar` `+0x30`, `.ctor` `0x1831BD220`, `Execute` `0x1831BDB50`), `ReserveUnitAgent$$CheatRelayPurchase` (`0x18366B780`), `ActiveBaseAttackSituation$$UpdateEnemyBases` (`0x18363DE90`), and `ResourceUpgradeAgent$$GetOptionUtilityValue` (`0x18366C730`). The `halvingTime == 0` phase values for Necrons/Orks and the two-HQ skip behavior were observed in code analysis and skirmish testing.
