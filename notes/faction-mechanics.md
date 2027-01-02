> **This page has moved.** The current version is in dow-STC: [notes/game/faction-mechanics.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/notes/game/faction-mechanics.md). This copy is no longer updated.

# Dawn of War IV — Faction-Specific Mechanics

*Decompiled from `GameAssembly.dll` (`KingArt.BattleLib.Public.dll`, `Assembly-CSharp.dll`, `KingArt.GameConfig.Public.dll`) and cross-checked against shipped `game_settings.xml` (see [game settings](game-settings.md)).*

## TL;DR
- **Space Marines**: **Armour of Contempt** is an absorb shield (`DoDamageToArmour`) charged on kills (`MaybeGainAttackerArmourOfContempt` @ `0x183246D70`, base **`200`** per kill × `ArmorOfContemptMultiplierPerKill`), split **50/50** with attached leaders while overflowing excess capacity between squad and leader (`AddArmourOfContempt` @ `0x183245130`). Command Points (`type 6`) are generated via `SpmCommandPointDamageThresholdModel` (`SpaceMarineResourceBroker$$Plan` @ `0x1834B8F80`).
- **Orks**: **Waaagh!** (`type 3`) is generated from **damage thresholds** (`OrkResourceBroker$$Plan` @ `0x1834B7F60`), **veterancy level-ups** (`OnVeterancyLevelGained` @ `0x1834B78B0`), and scaled by `1.0 + BattleSlot.WaaaghIncomeModifier` (`GetWaaaghIncomeModifier` @ `0x1834B75D0`).
- **Necrons**:
  - **Scarabified Realm** (`ScarabifiedRealmSystem` @ `0x1834AE5F0`) computes union circle coverage (`4×4` raster cells) normalized by `teamSize`, feeding a piecewise-linear **Dominion** (`type 5`) curve (`DominionIncomeCurve$$EvaluateCoverage` @ `0x1834B2100`) and syncing allied Necron slots (`HandleScarabsCoverageChanged` @ `0x1834B6800`).
  - **Strategic Positions** convert Requisition income into Production Time reduction and Power income into Production Cost reduction (`NecronStrategicPositionsBonusSystem$$UpdateBonuses` @ `0x1836C45B0`).
  - **Reanimation / Restoration Production** (`RestorationProductionSystem` @ `0x183233710`): when Necron units (`faction == 3`) are killed (`removalType == 0`), matching Resurrection Galleries (`Restorer` in code) bring them back for free; if all slots are full, the unit is lost, but **Overrestoration** (`TriggerOverrestorationReduction` @ `0x183233D60`) directly accelerates all active restoration timers!
- **Adeptus Mechanicus**: **Noosphere Network** (`NoosphereNetwork$$BuildNetwork` @ `0x1836B9740`) sums connected `NetworkPointProvider`s into `NetworkAccumulator` levels that buff all networked entities (`UpdateBuffs` @ `0x1836BA2E0`), grants Command Points per connected node on every resource tick (`AdeptusMechanicusResourceBroker$$OnResourceTickExecuted` @ `0x1834B3F60`), and tracks enemy `HeatSource`s in Fog of War (`NoosphereVisionHeatData$$Update` @ `0x1836B2D80`).

---

## 1. Space Marines

### 1.1 Armour of Contempt (Kill-Charge, Leader Split & Overflow)
- **Kill Trigger** (`CombatSystem$$MaybeGainAttackerArmourOfContempt(EntityRemovalType removalType, int attackerEntityId)` @ `0x183246D70`):
  - Triggers only when `removalType == 0` (`Killed`) and the attacker's `DamageModel` has both `_hasArmourOfContempt` (`+0x1C`) and `GainArmourOfContemptPerKill` (`+0x30`) enabled.
  - Amount granted: `GameConfiguration.ArmorOfContemptPerKill (+0x7C, shipped 200.0) * DamageModel.ArmorOfContemptMultiplierPerKill (+0x2C)`.
  - *(Note: `DamageModel.ArmorOfContemptMultiplierPerModelKill` is a separate cached field at `+0x28`, populated by `CacheArmorOfContemptStats$$Execute` @ `0x1832835B0`.)*
- **Attached Leader 50/50 Split & Overflow** (`CombatSystem$$AddArmourOfContempt` @ `0x183245130`, `AddArmourOfContemptSingle` @ `0x183245660`):
  - If the unit has a `LinkedDamageModelId` (`+0xB8 != -1`) that also has AoC (`+0x1C`), the gained AoC is split **50/50** (`_UNK_1881a839c = 0.5f`), capped at each entity's `MaxArmourOfContempt - CurrentArmourOfContempt`.
  - Any leftover AoC that would exceed one entity's `MaxArmourOfContempt` **overflows** to the other entity (`fVar14 = param_3 - fVar13`), clamped to `[0, MaxArmourOfContempt]` in `AddArmourOfContemptSingle` (`0x183245660`), which emits `ArmourOfContemptChargedMessage`.
- **Absorb Order & Spillover** (`DamageModel$$DoDamageToArmour` @ `0x18328A490`, `InternalApplyDamage` @ `0x183288540`):
  - AoC absorbs damage 1:1 **after** Armor / Invulnerability Save / Resistance multipliers. If one entity's AoC breaks while the linked entity still has `remainingAoC > 0`, remaining damage spills into the surviving AoC pool.

### 1.2 Command Points & Dropzone / Drop Pods
- **Damage-Threshold Command Points** (`SpaceMarineResourceBroker$$Plan` @ `0x1834B8F80`):
  - Evaluates `SpmCommandPointDamageThresholdModel` entries (`totalDamage - lastTriggerDamage >= threshold (+0x10)`), granting resource `type 6` (Command Points, reason `10`). In Skirmish, `buff_skirmish` applies `CommandPointsGrantMultiplier` `RelativeModifier = +0.60` (`+60%` CP).
- **Dropzone System** (`DropzoneDrop` @ `0x183198D10`–`0x183199850`):
  - `DropzoneDrop` manages timed drop announcements (`AnnounceDrop` @ `0x183198D50`), beacon spawning (`SpawnBeacon` @ `0x183199650`), and entity spawning (`Spawn` @ `0x183199850`), with `AutoQueueNextDrop` (`+0x49`) and `DropzoneModeSystem` (`0x18319A620`).

---

## 2. Orks

### 2.1 Waaagh! Generation & Scaling
- **Income Multiplier** (`OrkResourceBroker$$GetWaaaghIncomeModifier` @ `0x1834B75D0`):
  - Returns `1.0 + BattleSlot.ScenarioModifiers.AllWaaaghIncomeValue` (`+0x88 -> +0x6C`).
- **Waaagh! Meter**: the UI (`WaaaghModuleViewModel$$SetAmount` @ `0x180B4ABF0`) reads 7 tiers from `MainResourceConfig + 0x40`; the shipped thresholds are `0–5–10–18–28–40–55–70`.
- **Damage Threshold Rewards** (`OrkResourceBroker$$Plan` @ `0x1834B7F60`):
  - Evaluates `WaaaghDamageThresholdModel` entries against `_totalWaaaghDamage` (`+0x28`), granting Waaagh! (`resource type 3`, reason `10`) when thresholds are crossed.
- **Veterancy Level-Up Rewards** (`OrkResourceBroker$$OnVeterancyLevelGained` @ `0x1834B78B0`):
  - On `VeterancyLevelUpMessage`, checks unit tags/components and grants Waaagh! (`resource type 3`, reason `0xb`) for matching `_additionalWaaaghRewards` (`+0x30`).
- **Waaagh! Overcharge / Overload**:
  - Tracked via `WaaaghOvercharge` (`0x183191680`) and `WaaaghOverloadMarker` (`0x1831FBEB0`) ECS components.

---

## 3. Necrons

### 3.1 Scarabified Realm & Dominion Income
- **Circle Union & Team-Size Normalization** (`ScarabifiedRealmSystem$$SolveRealmArea` @ `0x1834AE5F0`, `CalculateRealmContributions` @ `0x1834AE990`, `GetScarabsCoverage` @ `0x1834AF430`):
  - Uses `CircleClusterSolver` per team (`_scarabifiedCirclesPerTeam`, `_stampOutCirclePerTeam` for enemy stamp-outs) to rasterize scarabified area in **`4×4` world-unit cells** (`_UNK_1881a8d4c = 4.0`, `area = cells * 16.0`).
  - Coverage fraction is normalized by battlefield area AND **team size**: `(scarabsArea / _battleFieldArea) / teamSize`.
- **Piecewise-Linear Dominion Curve** (`DominionIncomeCurve$$EvaluateCoverage` @ `0x1834B2100`):
  ```text
  baseRatio = (+0x10) / maxIncome
  if coverage < threshold (+0x8):
      mult = ((1.0 - baseRatio) / threshold) * coverage + baseRatio
  else:
      mult = (1.0 - threshold * slope (+0xC)) + coverage * slope
  ```
- **Base Income & Allied Sync** (`NecronResourceBroker$$GetDominionBaseIncome` @ `0x1834B68F0`, `HandleScarabsCoverageChanged` @ `0x1834B6800`):
  - Base Dominion income is `MainResourceConfig.DominionConfig (+0x28)->(+0x24) / 60.0` (`_DAT_1881a91b0 = 60.0`).
  - When coverage changes, `HandleScarabsCoverageChanged` updates Dominion income for the player **and all allied Necron battle slots**.

### 3.2 Strategic Positions Bonus (Income → Production Cost/Time)
- `NecronStrategicPositionsBonusSystem$$UpdateBonuses` (`0x1836C45B0`) & `NecronStrategicPositionsSimulationData$$ComputeBonus` (`0x1836C54D0`):
  - Converts **Requisition income** into a **Production Time** reduction buff (`PRODUCTION_TIME_BY_REQUISITION_BONUS_BUFF`) and **Power income** into a **Production Cost** reduction buff (`PRODUCTION_COST_BY_POWER_BONUS_BUFF`):
  ```text
  if income * 60.0 >= threshold (+0x20):
      bonus = min(cap (+0x2C), (1.0 / step (+0x24)) * perStep (+0x28) * (income * 60.0 - threshold))
  ```
  - Applied as negative relative modifiers (`-bonus`) to production stats.

### 3.3 Reanimation / Restoration Production & Overrestoration Speedup
- `KingArt.BattleLib.Production.RestorationProductionSystem$$OnUnitRemoved` (`0x183233710`), `StartRestoration` (`0x183233AE0`), `TriggerOverrestorationReduction` (`0x183233D60`):
  - Triggers strictly when `removalType == 0` (`Killed`) AND `GetFaction(battleSlotId) == 3` (`Necrons`).
  - A `Restorer` is the building players know as the **Resurrection Gallery**. Only the loss of a whole unit counts, not single models.
  - Checks all of the player's `Restorer` buildings whose `SelectedUnitToRestore` (`+0x38`) matches the killed unit type:
    - If a `Restorer` has a free slot (`HasFreeProductionSlots`), it starts restoring that unit (`StartRestoration` @ `0x183233AE0`). If several do, the one closest to where the unit died takes it.
    - **Overrestoration** (`TriggerOverrestorationReduction` @ `0x183233D60`): When excess Necron units die with no free restoration slots, the system sums `UnitsInProduction` (`+0x34`) across the active restorers (`totalInProd`), computes `reductionTicks = (int)((overrestorationReductionTime / totalInProd) * TickRate)`, and **directly adds `reductionTicks` to `ProductionProgressModel.ElapsedTicks` (`+0x58`)** (capped at completion) for every active restoration in progress. The dead unit itself is not queued. The in-game Rapid Reanimation upgrade increases this bonus; its value in seconds was not extracted.

---

## 4. Adeptus Mechanicus

### 4.1 Noosphere Network & Buffs
- **Network Graph & Points** (`NoosphereNetwork$$BuildNetwork` @ `0x1836B9740`, `BuildNetworkRecursively` @ `0x1836B98D0`, `NetworkAccumulator$$CalculateAccumulatedPoints` @ `0x1836B6A70`, `UpdateLevel` @ `0x1836B6BD0`):
  - Recursively traverses overlapping `NetworkRangeProvider`s to build the connected graph.
  - `NetworkAccumulator` sums `NetworkPointProvider.Points` (`+0x4C`) into `CurrentPoints` (`+0x28`) and compares against `RequiredPointsPerLevel` (`+0x20`) to set `CurrentLevel` (`+0x2C`) and `HighestLevelAchieved` (`+0x30`).
  - `NoosphereNetwork$$UpdateBuffs` (`0x1836BA2E0`) applies `NoosphereNetworkBuff`s to all entities inside the connected network.

### 4.2 Command Point Generation
- **Per-Node Resource Tick** (`AdeptusMechanicusResourceBroker$$OnResourceTickExecuted` @ `0x1834B3F60`):
  - Counts all active Noosphere network nodes owned by the player (`iVar10`) and grants Command Points (`resource type 6`, reason `0`) equal to `nodeCount * rewardPerNode` on every resource tick.
- **Damage Thresholds** (`AdeptusMechanicusResourceBroker$$Plan` @ `0x1834B47A0`):
  - Evaluates `AdmCommandPointDamageThresholdModel` entries to grant Command Points (`type 6`, reason `10`).

### 4.3 Noosphere Vision (FoW Heat Tracking)
- `NoosphereVisionHeatData$$Update` (`0x1836B2D80`):
  - Enabled in shipped config (`EnableNoosphereVisionSystem = True`, `UnitBaseRadiusWeight = 0.8`, `HeatPointRadius = 18.0`, `HeatDelayMaxDistance = 50.0`).
  - Tracks enemy `NoosphereVisionHeatSource`s inside any `NoosphereVisionRangeProvider` (`IsInRange` @ `0x1836B4520`), even when hidden in Fog of War, moving `HeatPoint`s toward targets with intensity scaled by `GetRelativeDistanceToRangeBorders` (`0x1836B4590`).

---

## Verification Log (5-Loop Audit)
- **Loop 1 (VA, offset & PE constant audit)**: **Caught & fixed an offset mislabeling bug** in `CombatSystem$$MaybeGainAttackerArmourOfContempt` (`0x183246D70`): `+0x2C` is `DamageModel.ArmorOfContemptMultiplierPerKill` (not `ArmorOfContemptMultiplierPerModelKill`, which is `+0x28`). Extracted exact PE float constants from `GameAssembly.dll`: `_UNK_1881a839c = 0.5` (50/50 AoC leader split), `_UNK_1881a8d4c = 4.0` (`4×4` Scarabified Realm raster cell size), and `_DAT_1881a91b0 = 60.0` (per-minute conversion in Dominion & Strategic Positions).
- **Loop 2 (2nd-order callees)**: Decompiled `CombatSystem$$AddArmourOfContemptSingle` (`0x183245660`), `CacheArmorOfContemptStats$$Execute` (`0x1832835B0`), and `DominionIncomeCurve$$EvaluateCoverage` (`0x1834B2100`).
- **Loop 3 (Shipped data cross-check)**: Cross-checked `ArmorOfContemptPerKill = 200`, `EnableNoosphereVisionSystem = True` (`HeatPointRadius = 18.0`, `HeatDelayMaxDistance = 50.0`), and `buff_skirmish` (`CommandPointsGrantMultiplier +0.60`) against `game_settings.xml` and [game settings](game-settings.md).
- **Loop 4 (Adversarial falsification & missing mechanics)**: Realized the initial pass had missed Necron Reanimation/Resurrection — located `KingArt.BattleLib.Production.RestorationProductionSystem` and decompiled `OnUnitRemoved` (`0x183233710`) and `TriggerOverrestorationReduction` (`0x183233D60`), uncovering the hidden **Overrestoration** timer-acceleration mechanic when Necron squads die with full restoration slots.
- **Loop 5 (Polish)**: Updated all formulas and VAs.
