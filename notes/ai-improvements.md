# Dawn of War IV — Skirmish AI Weaknesses & Bot-Arena Improvement Guide

## TL;DR

- **Economy & Build Order**: `PurchaseScheduler$$ExecuteBestPurchase` (`0x183676DA0`) sets `_nextPurchaseCooldown = 10` (`+0x70`), which decrements once per `SkirmishAIPlanner$$Plan` call — staggered across `plannerCount` ticks in `AISystem$$Plan` (`0x18355E7D0`), throttling the AI to **1 purchase every `10 * plannerCount` ticks** (`1.25s` in 1v1, `2.5s` in 2v2 at `TickRate = 16`). Meanwhile, `PurchaseLord$$TryChooseNextUnit` (`0x183672920`) uses static `GamePhase` `CompositionSet` weights with **zero enemy counter-building**. (On Hard/Very Hard, `BlockedResourcesAmount` is already empty in shipped data — see `notes/game-config-values.md`.)
- **Tactical & Combat**: `BranchAndBoundPlanFinder$$Search` (`0x18362F240`) and `CombatTaskForceBuilder$$WithinExhaustiveSearchLimit` (`0x183632D10`) truncate to heuristic/budget-capped search in large battles (trickle-feeding); `AttackTargetDistribution$$TryGetRedistributedAttackTarget` (`0x1834DCC90`) actively **spreads fire** across unengaged targets instead of focus-firing; `AttackAssignment$$Update` (`0x183612410`) has no kiting or cover-seeking; and `CombatRetreatTaskForce$$Validate` (`0x183648550`) permanently blocks `UnitFightsToDeath` units from retreating.
- **Best Bot-Arena Hook Points**: Harmony hooks inside `KingArt.BattleLib.Public.dll` keyed by `BattleSlotId` (`PurchaseScheduler`, `PurchaseLord`, `UtilityCalculator`, `TacticalPlanner`, `AttackTargetDistribution`, `AttackAssignment`) allow deterministic, lockstep-safe A/B testing (`Bot A vs Bot B`) as long as they use `BattleLib` state and `Blackboard.Random` (`Vectrics.Core.SRandom` at `+0x168`).

---

## 1. Strategic & Economy Flaws

### 1.1 `10 * plannerCount`-Tick Global Purchase Throttle
- **Evidence**:
  - `PurchaseScheduler$$ExecuteBestPurchase` (`0x183676DA0`) sets `*(int*)(this + 0x70) = 10` (`_nextPurchaseCooldown`).
  - `PurchaseScheduler$$Execute` (`0x183676060`) decrements `_nextPurchaseCooldown` by 1 and returns early (also gating `ResurrectionAgent$$SetResurrections`!).
  - `AISystem$$Plan` (`0x18355E7D0`) only invokes `planner.Plan()` when `Battle.CurrentTick % plannerCount == i`.
- **Impact**: At `TickRate = 16`, the AI can execute at most **1 purchase every 20 ticks (`1.25s`) in 1v1**, **40 ticks (`2.5s`) in 2v2**, or **80 ticks (`5.0s`) in 4v4**, regardless of banked resources or idle production buildings.

### 1.2 Zero Reactive Counter-Building
- **Evidence**:
  - `CombatUnitAgent$$ChooseNextSpawn` (`0x183660CE0`) -> `GetFilteredWhitelist` (`0x183660E50`) filters `GamePhase.UnitWhitelist` only by `AbstractUnitAgent$$CanProduceUnit`.
  - `PurchaseLord$$TryChooseNextUnit` (`0x183672920`) -> `CollectCompositionOptions` (`0x183673B50`) -> `ChooseCompositionRandomly` (`0x1836744C0`, using `Blackboard.Random` at `+0x168`) chooses compositions purely from static `GamePhase` weights and tier guaranteed-pick counters.
- **Impact**: The AI never inspects enemy armor classes or unit types (e.g., massed vehicles vs. infantry) to bias production toward counters.

### 1.3 Artificial Resource Floating (`BlockedResourcesAmount` — Medium & Below)
- **Evidence**: `PurchaseScheduler$$CanPayResources` (`0x1836777C0`) -> `ApplyBlockedResources` (`0x183677950`) adds `DifficultySettings.BlockedResourcesAmount` (`+0x30`) to every cost check.
- **Shipped Data Note** (`notes/game-config-values.md`): Active on `VeryEasy`, `Easy`, and `Medium` (`HoardResourcesAmount`), but already `[]` (empty) on `Hard` and `VeryHard`.

### 1.4 Rigid Phase-Gated Tech & Upgrade Progression
- **Evidence**: `GamePhaseSimulationData` (`0x18360C8F0`) hard-defines `UnitWhitelist` (`+0x58`), `MaxCompositionTier` (`+0x68`), `DesiredProductionStructures` (`+0x88`), `DesiredBuildingUpgrades` (`+0x98`), and `RequiredUnitUpgrades` (`+0xA8`), updated only on phase transitions in `Blackboard$$SetGamePhase` (`0x183629E30`).
- **Impact**: `ResearchAgent$$Plan` (`0x183669F00`), `BuildingUpgradeAgent$$Plan` (`0x18365F850`), and `UnitUpgradeAgent$$Plan` (`0x183670190`) cannot dynamically pivot outside the current `GamePhase` whitelist.

---

## 2. Tactical & Combat Flaws

### 2.1 Trickle-Feeding & Search Budget Truncation
- **Evidence**:
  - `CombatTaskForceBuilder$$WithinExhaustiveSearchLimit` (`0x183632D10`) switches from `BuildExhaustive` (`0x183632D80`) to `BuildTactical` (`0x183632F50`) / `BuildStrategic` (`0x183633140`) when unit/task combinations exceed the limit.
  - `BuildTactical` caps search depth (`+0x34` / `+0x3C`), and `TrySelectCoreTeam` (`0x183633470`) greedily adds units until `PredictOutcome` (`0x1835B1230`) reaches threshold (`+0x54`) or marginal utility drops below `1.0`.
  - `BranchAndBoundPlanFinder$$Search` (`0x18362F240`) aborts early (`Stats + 0x28 = 1`) once `_workBudget` (`+0x58`) is hit after finding any complete plan (`_hasCompletePlan` at `+0x60`).
- **Impact**: In large mid/late-game battles, search truncates early and sends under-strength task forces piecemeal into entrenched enemies.

### 2.2 Anti-Focus-Fire Target Distribution & No Squad Micro
- **Evidence**:
  - `AttackAssignment$$Update` (`0x183612410`) dispatches `AttackTargetAction` (`0x1831BD220`) -> `AttackTargetOrder$$Init` (`0x1834F0EC0`), which calls `AttackTargetDistribution$$DistributeAttackTargets` (`0x1834DA3E0`) and `TryGetRedistributedAttackTarget` (`0x1834DCC90`).
  - `TryGetRedistributedAttackTarget` (`0x1834DCC90`) explicitly picks the **closest enemy with `0` attackers first**, falling back to nearest enemy by squared distance — with **zero HP, armor, or damage-type check**.
  - `AttackAssignment` has no kiting or directional cover-seeking logic (unlike Campaign's `TacticalBehaviourSystem` @ `0x1835FBC30`).
- **Impact**: AI spreads fire across healthy squads instead of eliminating low-HP squads to reduce incoming DPS, and fails to kite melee threats with ranged units.

### 2.3 Flawed Retreat Averaging & `UnitFightsToDeath` Blind Spot
- **Evidence**:
  - `UtilityCalculator$$ComputeUtility(CombatRetreatTask)` (`0x183650D80`) computes per-unit threat-adjusted Time-to-Death `_health[i] / ((normalizedThreat + 1.0) * _incomingDamage[i])` (`CombatRetreatTaskForce` `+0x48` / `+0x40`), clamps to `[0, 1]`, and **averages** across the task force.
  - `CombatRetreatTaskForce$$Validate` (`0x183648550`) removes any unit where `Blackboard$$UnitFightsToDeath` (`0x183628800`) is true.
  - `UtilityCalculator$$ComputeUtility(RetreatTask)` (`0x183650AE0`) only evaluates single-unit task forces (`Count == 1`, `IncomingDamage > 0` at `+0x38`, valid retreat ability at `+0x2C != -1`).
- **Impact**: In multi-unit groups, one focused-down squad's low TTD is diluted by healthy squadmates' high TTD, delaying retreat; `FightToDeath` units are never retreated even under lethal fire.

### 2.4 Staggered `AISystem` Latency & Soft-FoW Blindness
- **Evidence**:
  - `AISystem$$Prepare` (`0x18355E650`) and `AISystem$$Plan` (`0x18355E7D0`) both stagger by `tick % plannerCount == i`.
  - `AttackClusterSolver$$IsKnown` (`0x18361AE90`) only marks enemy clusters as offensive targets if `ControlGraph$$GetInfluence > 0`, `IsCloseToKnownZone`, or `IsCloseToDrop`.
  - `AttackTargetOverseer$$SetEnemyStructureUtilities` (`0x18361B680`) hard-biases listening posts regardless of FoW.

---

## 3. Modding & Bot-Arena Hook Points (BepInEx / Harmony)

### 3.1 Tier 1 — Data-Only Tweaks (Lockstep-Safe)
- **`DifficultySettings`** (`KingArt.BattleLib.AI.DifficultySettings` / `GamePhaseSimulationData + 0xF0`): Tune `CombatParameters` (`+0x10`) and `MaxOffensiveAttackTasks` (`+0x3C`); for Medium and below, zero `BlockedResourcesAmount` (`+0x30`) and enable `UseAutoReinforcement` (`+0x38`) / `UseAllAutoAbilities` (`+0x39`).
- **`UnitSettingsSimulationData`**: Set `FightToDeath = false` on high-value squads so `CombatRetreatTaskForce$$Validate` (`0x183648550`) allows retreating them.

### 3.2 Tier 2 — Harmony Scorer & Economy Hooks (A/B Testable per `BattleSlotId`)
Verified signatures in `KingArt.BattleLib.Public.dll` (branch on `BattleSlotId` for `Bot A vs Bot B`):
1. **Unthrottle Purchasing**: Postfix `PurchaseScheduler.ExecuteBestPurchase(IPurchaseAgent agent)` (`0x183676DA0`) -> set `_nextPurchaseCooldown` (`+0x70`) to `1` or `0` instead of `10`.
2. **Reactive Counter-Building**: Postfix `PurchaseLord.CollectCompositionOptions(List<CompositionSet> compWhitelist, CompositionTier lastTier, CompositionTier maxTier, List<CompositionOption> result)` (`0x183673B50`) -> re-weight `result` using enemy unit armor/tag ratios from `UnitSystem`.
3. **Focus-Fire Instead of Spreading**: Prefix/Postfix `AttackTargetDistribution.TryGetRedistributedAttackTarget(int attackerEntityId, List<int> targetEntityIds, Dictionary<int, List<int>> distributedAttackersPerTarget, ref int newAttackTarget)` (`0x1834DCC90`) -> pick lowest-HP (or best armor-counter) target in range instead of `0`-attacker spread.
4. **Anti-Trickle-Feeding**:
   - Prefix `BranchAndBoundPlanFinder.Solve(List<ScoredAssignedPair>, List<ScoredAssignedPair>, ref float, int, bool, bool, long workBudget, long cliqueConstructionWorkBudget)` (`0x18362DF10`) -> increase `workBudget`.
   - Postfix `TacticalPlanner.PredictOutcome(float, float, float, float, AttackTask)` (`0x1835B1230`) or `UtilityCalculator.ComputeAttackUtility(AttackTask, List<int>, ref float, ref UtilityDebugInfo)` (`0x18364F130`) -> penalize low-outcome (`< 0.55`) attacks.
5. **Smarter Retreat**: Postfix `UtilityCalculator.ComputeUtility(CombatRetreatTask, CombatRetreatTaskForce, ref UtilityDebugInfo)` (`0x183650D80`) -> score by `max(unitUrgency)` instead of `mean(unitUrgency)`.

### 3.3 Tier 3 — Custom Tactical & Micro Controllers
- Prefix/Postfix `SkirmishAIPlanner.Plan()` (`0x183581000`) or `AttackAssignment.Update(SkirmishAIPlanner)` (`0x183612410`) keyed by `_battleSlotId` (`+0x10`) to issue deterministic `ActionLauncher.Add(...)` orders (kiting, cover-snapping, focus-fire).

### 3.4 Lockstep & Determinism Rules
- **Safe**: Logic inside `KingArt.BattleLib.Public.dll` reading only `BattleLib` simulation state and using `Blackboard.Random` (`Vectrics.Core.SRandom` at `+0x168`) is **100% deterministic and lockstep/replay-safe** when all peers run the same mod.
- **Unsafe (Will Desync)**: `UnityEngine.Time`, `System.DateTime`, `System.Random`, `UnityEngine.Random`, or issuing `BattleLib` orders from a UI/render thread.

---

## Verification Log (5-Loop Audit)
- **Loop 1 (VA/offset/formula audit)**: Corrected `_nextPurchaseCooldown = 10` from "10 ticks" to **`10 * plannerCount` ticks** (`AISystem$$Plan` staggers `Plan()` across `plannerCount` slots), and fixed the inverted `CombatRetreatTask` TTD formula (`_health / ((threat + 1) * _incomingDamage)`).
- **Loop 2 (Callee depth)**: Followed `AttackAssignment$$Update` -> `AttackTargetAction$$Execute` (`0x1831BDB50`) -> `AttackTargetOrder$$Init` (`0x1834F0EC0`) -> `AttackTargetDistribution$$TryGetRedistributedAttackTarget` (`0x1834DCC90`), uncovering the explicit anti-focus-fire spreading logic and adding it as a Tier-2 Harmony hook.
- **Loop 3 (Shipped data cross-check)**: Cross-checked `notes/game-config-values.md` and clarified that `BlockedResourcesAmount` (`HoardResourcesAmount`) is already `[]` and auto-ability delays for tags `3, 8, 12` are already `0` on Hard/Very Hard.
- **Loop 4 (Adversarial falsification)**: Verified `PurchaseLord$$CollectCompositionOptions` (`0x183673B50`) and `ChooseCompositionRandomly` (`0x1836744C0`) contain zero enemy-counter logic and use deterministic `Blackboard.Random` (`+0x168`).
- **Loop 5 (Polish & hygiene)**: Added exact Harmony method signatures from `dump.cs` and scrubbed all personal paths.
