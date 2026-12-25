# Dawn of War IV — Faction AI Logic & Threat/Counter Evaluation

## TL;DR

- **Scalar Strength Only (Zero Armor/Counter Awareness)**: `SkirmishUnitStatus$$GetStrength` (`0x183644AF0`) collapses every unit into a single scalar: `GetUnitRating(entityId) * GetHealthRatio(entityId)`. While `GetUnitRating` (`0x183644EC0`) accurately incorporates completed upgrades and per-faction veterancy multipliers, neither `UtilityCalculator$$ComputeAttackUtilityCache` (`0x18364FC00`), `TacticalPlanner$$EffectiveStrengthFunction` (`0x1835B14F0`), `PurchaseLord$$CollectCompositionOptions` (`0x183673B50`), nor `AttackTargetDistribution$$TryGetRedistributedAttackTarget` (`0x1834DCC90`) evaluates armor classes, anti-vehicle vs. anti-infantry, or melee vs. ranged matchups.
- **Faction-Specific AI**:
  - **AdMech (`Faction.AdeptusMechanicus == 4`)**: `NoosphereNetworkAgent` (`0x1836659F0`) + `GamePhaseADM` (`0x183657820`) — reactively reconnects disconnected Noosphere nodes.
  - **Necrons (`Faction.Necron == 3`)**: `ResurrectionAgent` (`0x18366D2E0`, runs after `TryChooseBestAgent` in `PurchaseScheduler$$Execute` @ `0x183676060`, bypassing utility competition but still gated by `_nextPurchaseCooldown`) + `SteeleAgent` (`0x18366E740`, capped to **1 Stele under construction at a time**) + `GamePhaseNEC` (`0x183657AD0`).
  - **Space Marines (`Faction.SpaceMarine == 1`)**: `GamePhaseSPM` (`0x183657B70`) + `DropStratagemAgent` (`0x1836553A0`) + `DeployPlanner` (`0x18363AE20`) — drops/deploys onto active large-battle centroids.
  - **Orks (`Faction.Ork == 2`)**: No dedicated macro/Waaagh! agent; relies purely on `GamePhaseORK` (`0x183658ED0`), generic `PurchaseScheduler`, and `AutoAbilitySystem`.

---

## 1. Threat & Counter Evaluation (Why AI Doesn't Understand Counters)

### 1.1 Scalar Strength & Rating Formula (`SkirmishUnitStatus`)
- **`SkirmishUnitStatus$$GetStrength`** (`0x183644AF0`):
  - Returns `rating * GetHealthRatio(entityId)` (for armed structures, `rating` comes from structure simulation data `+0x28`).
- **`SkirmishUnitStatus$$GetUnitRating`** (`0x183644EC0`):
  - Starts from `UnitSimulationData.Rating` (or `+0x80` if `>= 0`).
  - Iterates completed entity upgrades (`UpgradeSystem$$TryGetEntityUpgrades`, status `== 2`): accumulates additive `RatingAdditive` (`+0x34`) and multiplicative `RatingMultiplier` (`+0x38`).
  - Queries `VeterancySystem` (`Battle + 0x88`): linearly interpolates `1.0 .. maxFactionVetMult` by `level / maxLevel` using per-faction constants (`+0x1C4` SpaceMarine, `+0x1C8` Ork, `+0x1CC` Necron, `+0x1D0` AdMech).
  - Final rating = `(int)(baseRating * totalMultiplier) + totalAdditive`.
- **`TerritoryControlSystem$$UpdateControl`** (`0x1836018B0`) feeds this scalar `strength` and `TryGetThreatRange` into `ControlGraph$$AddInfluence` (`0x183554FA0`) and `ControlGraph$$AddThreat` (`0x183555070`).
- **Implication**: A 500-rating anti-infantry squad and a 500-rating anti-tank squad are mathematically indistinguishable in `ControlGraph`, `TacticalPlanner`, and `UtilityCalculator`.

### 1.2 Combat Outcome & Target Scoring (`TacticalPlanner`, `UtilityCalculator`, `AttackTargetDistribution`)
- **`TacticalPlanner$$PredictEffectiveStrength`** (`0x1835B0D60`) & **`EffectiveStrengthFunction`** (`0x1835B14F0`): Takes only scalar strengths (`fighterStrengthAccu`, `fighterToDeathStrengthAccu`, `backupStrengthAccu`, `timedBackupStrengthAccu`, `targetStrength`).
- **`UtilityCalculator$$ComputeAttackUtilityCache`** (`0x18364FC00`): Populates `AttackUtilityCache` (`SpatialUtility` `+0x0`, `ThreatUtility` `+0x4`, `HealthUtility` `+0x8`, `UnitCombatStatus` `+0xC`: `Strength`, `IsInCombat`, `IsFightingSuicidal`, `TimeToArrival`) using only:
  1. `ComputeUnitCombatStatus` (`0x183650070`): distance, weapon range, line-of-sight (`HasAttackTargetInRangeAndLineOfSight`), `IsInCombat`, and `MakeSuicidal`.
  2. `GetSpatialUtility` (`0x183651300`): travel time.
  3. `GetThreatUtility` (`0x183652020`): local `ControlGraph` threat ratio.
  4. `GetAttackHealthUtility` (`0x183652850`): unit HP ratio.
- **`AttackTargetDistribution$$TryGetRedistributedAttackTarget`** (`0x1834DCC90`): Picks the closest target with `0` attackers (fallback: nearest target) — zero armor/weapon-counter or low-HP focus-fire logic.

---

## 2. Faction-Specific AI Logic

### 2.1 Adeptus Mechanicus (`Faction == 4`)
- **`NoosphereNetworkAgent$$Plan`** (`0x1836659F0`):
  - Guards on `*(int*)(Blackboard + 0x150) == 4`.
  - Collects owned Noosphere range providers (`FillOwnedNoosphereNetworkRangeProviders`), strips disconnected ones (`NoosphereNetworkSystem$$IsInNetwork`), runs `CollectDiconnectedPointProviders` (`0x1836661A0`), and scores relay placements via `GetConnectivityUtility` (`0x183667170`).
- **`GamePhaseADM$$GetBuildingUpgradeOptionUtility`** (`0x183657820`): Faction-specific building upgrade scorer.
- **Weakness**: Reactive — only bridges disconnected nodes rather than proactively pushing Noosphere coverage toward contested VPs/frontlines.

### 2.2 Necrons (`Faction == 3`)
- **`ResurrectionAgent$$Plan`** (`0x18366D2E0`) & **`SetResurrections`** (`0x18366D910`):
  - Scans recoverable unit identifiers, checks `CanProduceUnitToResurrect` (`0x18366DC90`), and queues resurrections directly in `PurchaseScheduler$$Execute` (`0x183676060`). This **bypasses `TryChooseBestAgent` utility competition**, though it is still gated by the top-of-method `_nextPurchaseCooldown > 0` early return.
- **`SteeleAgent$$SetAgentActiveStatus`** (`0x18366E740`) & **`GetOptionUtilityValue`** (`0x18366F260`):
  - Sets `_isActive = (_steelesInConstruction.Count == 0)` (`+0x80`), hard-capping Necron AI to **1 Stele under construction at a time**.
  - Scores placements via `GetOptionStabilityUtility` (`0x18366F6F0`), `GetOptionContributionUtility` (`0x18366F800`), `GetHqDistanceUtility` (`0x18366FA10`), `ControlGraph$$GetAge`, and `GetOptionThreatUtility`.
- **`GamePhaseNEC$$GetBuildingUpgradeOptionUtility`** (`0x183657AD0`): Pure time-to-afford Hill curve (`sqrt(1 / (1 + (t / t0)^p))`).
- **Weakness**: One-Stele-at-a-time cap plus `ControlGraph$$GetAge` and threat penalties keep Necron Dominion expansion slow and conservative.

### 2.3 Space Marines (`Faction == 1`)
- **`DropStratagemAgent$$SetReadyToExecute`** (`0x1836553A0`) & **`BombardmentStratagemAgent$$SetReadyToExecute`** (`0x183654760`):
  - Wait for `BattleObserver$$IsLargeAttackActive` (`0x18361C8E0`), run `Vectrics.Circle$$FindOptimalCircle` over attacker positions (fallback: attacker centroid), and legalize via `AsyncMeshCollisionModel$$Legalize`.
- **`DeployPlanner$$Plan`** (`0x18363AE20`) & **`TryFindSuitableBattle`** (`0x18363B370`): Deploys reservists only into active large battles where `!IsTargetRetreating`.
- **`GamePhaseSPM$$GetBuildingUpgradeOptionUtility`** (`0x183657B70`): Boosts utility (`+0x100`/`+0x104`) when an upgraded building unlocks planned/considered units (`CanUpgradedBuildingProduceUnit`).
- **Weakness**: Drops/reserves land on the existing engagement centroid rather than flanking enemy artillery/backlines, and never deploy proactively to capture unguarded points.

### 2.4 Orks (`Faction == 2`)
- **No Dedicated Macro/Waaagh! Agent**: Only `GamePhaseORK` (`0x183658ED0`–`0x183659010`) exists for phase transitions; Waaagh! abilities and Ork economy use generic `AutoAbilitySystem` and `PurchaseScheduler`.
- **Weakness**: With no melee-vs-ranged matchup awareness in `UtilityCalculator` and no coordinated Waaagh! charge trigger, Ork AI trickles melee mobs into ranged killzones and pops Waaagh! without massing.

---

## 3. Top 3 High-Leverage `ai-bench` Improvements Per Faction

| Faction | #1 Economy / Macro | #2 Tactical / Micro | #3 Faction Mechanic |
|---|---|---|---|
| **All (Core)** | Unthrottle `PurchaseScheduler$$ExecuteBestPurchase` (`0x183676DA0`, `+0x70 = 0..1`) | Replace `AttackTargetDistribution$$TryGetRedistributedAttackTarget` (`0x1834DCC90`) with low-HP/counter focus-fire | Add armor/weapon counter-weights in `PurchaseLord$$CollectCompositionOptions` (`0x183673B50`) |
| **Space Marines** | Prioritize early Squad/Tech upgrades in `GamePhaseSPM` (`0x183657B70`) | Target enemy backline/artillery in `DropStratagemAgent$$SetReadyToExecute` (`0x1836553A0`) | Allow `DeployPlanner$$TryFindSuitableBattle` (`0x18363B370`) to reinforce defensive/flank points |
| **Orks** | Weight higher squad count / mob mass before engaging (`CombatUnitAgent` @ `0x183661840`) | Synchronize melee engagement (`AttackAssignment$$TrySwitchToAttack` @ `0x183613020`) so mobs charge together | Gate Waaagh! auto-abilities (`AutoAbilitySystem` @ `0x18354D200`) on `IsLargeAttackActive` |
| **Necrons** | Allow concurrent Steles (`SteeleAgent$$SetAgentActiveStatus` @ `0x18366E740`) & relax threat penalty (`0x18366F260`) | Disable `FightToDeath` on high-tier Necron units (`0x183648550`) so they can retreat/reanimate | Prioritize high-value unit resurrections in `ResurrectionAgent$$Plan` (`0x18366D2E0`) |
| **AdMech** | Lower `NoosphereNetworkAgent` (`0x183667170`) urgency friction on forward relays | Keep ranged AdMech squads at max weapon range (kiting in `AttackAssignment$$Update` @ `0x183612410`) | Proactively extend Noosphere toward contested VPs, not just disconnected nodes |

---

## Verification Log (5-Loop Audit)
- **Loop 1 (VA/offset/formula audit)**: Fixed false claim that `ResurrectionAgent` bypasses `_nextPurchaseCooldown`: `PurchaseScheduler$$Execute` (`0x183676060`) returns early when `_nextPurchaseCooldown > 0`, so `ResurrectionAgent` only bypasses `TryChooseBestAgent` utility competition. Verified `Faction` enum IDs (`SpaceMarine=1, Ork=2, Necron=3, AdeptusMechanicus=4`).
- **Loop 2 (Callee depth)**: Decompiled `SkirmishUnitStatus$$GetUnitRating` (`0x183644EC0`), `SteeleAgent$$SetAgentActiveStatus` (`0x18366E740`), `GamePhaseNEC`/`GamePhaseSPM$$GetBuildingUpgradeOptionUtility` (`0x183657AD0`, `0x183657B70`), and `AttackTargetDistribution$$TryGetRedistributedAttackTarget` (`0x1834DCC90`). Discovered the exact upgrade + per-faction veterancy rating formula and Necron's 1-Stele-at-a-time cap.
- **Loop 3 (Shipped data cross-check)**: Verified `notes/game-config-values.md` faction `CombatParameters` and Very Hard income buffs (`+85%` Req/Pow for Adm/Ork/Spm vs `+75%` Dominion for Necrons).
- **Loop 4 (Adversarial falsification)**: Verified `AttackUtilityCache` (`dump.cs`) and `AttackTargetDistribution` (`0x1834DCC90`) contain zero armor-class or weapon-counter fields/branches, confirming the scalar-strength headline claim holds across both strategic and tactical execution layers.
- **Loop 5 (Polish & hygiene)**: Scrubbed personal paths, updated improvement table with exact `AttackTargetDistribution` and `SteeleAgent` hooks.
