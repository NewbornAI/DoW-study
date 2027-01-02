> **This page has moved.** The current version is in dow-STC: [notes/game/map-and-economy.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/notes/game/map-and-economy.md). This copy is no longer updated.

# Dawn of War IV — Map Control, Economy, Building & Veterancy

> Decompiled from `KingArt.BattleLib.Public.dll` and `Assembly-CSharp.dll` (`GameAssembly.dll`), cross-checked against shipped `config_dat/` and Addressables bundles.

## TL;DR

- **Capture speed does NOT stack across multiple squads or scale with squad size**: `ConquerSystem$$<PlanConquering>g__CanContinueConquering|49_3` (`0x183273BB0`) takes **`max(Conqueror.ConquerSpeed)`** (`0x183275BA0`, a flat `StatsSystem` stat per squad). Contested points pause; if `IsConqueringPausedDuringCombat` (`+0x28`) is set, any enemy in the same encounter within `ConquerRange` (`+0x18`) pauses capture.
- **Victory Point drain (`DominationModeSystem`, `0x18314E1D0`)** supports 3 modes: `0 = PerConqueredFlag`, `1 = OnlyWhenMajorityHeld` (strictly highest flag count, ties drain nothing), and `2 = AdvantageEscalation` (`lead = teamFlags - minTeamFlags` indexes into `AdvantageEscalationConfig` tiers).
- **Reinforce & Repair (`AidAbilityBatchSystem`, `0x180915050`, `0x180915640`)**: Reviving a missing squad member targets `min(segmentMax - currentHP, max(minTargetHP, AverageMemberHealth))` using `MinMemberHealthFractionAfterReinforce` (`0.001`). External repair/heal (`TargetType != AbilityTargetType.Self`) cannot stack on the same target and scales by the **caster squad's** `memberCount / maxMemberCount`, pausing if any caster model is in `TumbleReaction (3)` or `StumbleReaction (4)`.
- **A second builder adds nothing**: only one builder can work on a structure, and only the largest contribution counts. A structure that also builds itself does benefit from its one builder.
- **Refunds**: where refunds are enabled, losing a unit returns half its cost in Requisition, Power and Dominion. Campaign, scripted and Last Stand AIs get nothing back.
- **Upkeep can't push income below a floor**, and only applies to Requisition, Power and Dominion.
- **XP & Veterancy (`VeterancySystem`, `0x183499B40`, `0x183499EE0`, `0x183497A10`)**: XP is driven solely by **`DamageMetrics._outgoing.AppliedDamagePerTick`** (`+0x28`), split equally (`sum / count`) between attached leaders and host squads. `RequiredExperiencePerLevel` is **incremental** (deducted on level-up, max 1 level/tick); shipped skirmish units have 10 levels granting **`+10% MaxHealth` per level** (up to `+100%`).
- **Hidden Economic Diminishing Returns (`BattleSlotResourceTaxHandler$$CalculateTaxes`, `0x183683560`)**: Non-base Requisition and Power income face **true marginal progressive tax brackets** — up to **66% tax** on Requisition above `13.333/s` and **50% tax** on Power above `2.0/s`!

---

## 1. Capture Points & Victory Points

### Capture & Decapture Speed Formula
- **Range & Contest Check (`ConquerSystem$$<PlanConquering>g__CanContinueConquering|49_3`, `0x183273BB0`)**:
  - Scans `Conquerable.ConquerorIds` (`+0x38`).
  - If `Conquerable.IsConqueringPausedDuringCombat` (`+0x28`) is true, checks `EncounterSystem.IsEntityInEncounter` and `FillEnemyEntityIdsInSameEncounter`: if any enemy in the same combat encounter is within `ConquerRange` (`+0x18`), capturing **pauses** (returns `0`).
  - If conquerors belong to non-allied `BattleSlotId`s (`BattleParticipantSystem._relationships` `+0x40`, bit 3 == 0), capturing **halts** (contested, returns `0`).
  - Computes capture speed as **`max(Conqueror.get_ConquerSpeed())`** (`0x183275BA0`) across all present conquerors. `Conqueror.get_ConquerSpeed` reads a flat `StatsSystem` stat via `Conqueror.StatsHandle` (`+0x14`) — **neither multiple squads nor larger squad member counts stack capture speed**.
- **Progress Step (`Conquerable$$IncreaseProgress`, `0x183274F40` & `DecreaseProgress`, `0x1832750A0`)**:
  - Advances/reverts `ProgressTicks` (`+0x20`, clamped to `[0, ConquerTimeInTicks (+0x1C)]`) by:
    $$\Delta\text{Progress} = \text{conquerSpeed} \times \text{GetConquerSpeedMultiplier}(\text{battleSlotId})$$
  - `Conquerable$$GetConquerSpeedMultiplier` (`0x183275200`):
    - `_givesVictoryPoints` (`+0x51`): `1.0 + BattleSlot.ScenarioModifiers.VictoryPointConquerSpeedValue` (`+0x48`).
    - `_isResourcePoint` (`+0x50`): `1.0 + BattleSlot.ScenarioModifiers.ResourcePointConquerSpeedValue` (`+0x4C`).
    - Otherwise: `1.0`.
  - When `IsOrderRequiredForConquering` (`+0x29`) is false and `ConquerorIds.Count == 0`, `PlanConquering` (`0x183272710`) automatically decaptures if `ProgressBattleSlotId == 0` (`Undo` at `1.0` speed) or auto-completes if owned by a player.
  - Allies can only assist an in-progress capture if `Conquerable.CanAllyAssistInConquering` (`+0x2A`) is true (`<PlanConquering>g__Conquer|49_1`, `0x183273670`).

### Victory Point Drain (`DominationModeSystem`, `0x18314E1D0`)
`DominationModeSystem$$UpdateTick` (`0x18314E1D0`) evaluates `EvaluateVictoryPoints` (`0x181CA4100`) if `WinCondition == 1`, then dispatches on `DominationGameModeData.GatheringMethod` (`+0x18`, `FlagpoleGatheringMethod`):
1. **`0` — `PerConqueredFlag` (`UpdatePerConqueredFlag`, `0x18314E970`)**: Every `GameConfiguration.TickRate` (`16` ticks = 1s), ticks VP once per held flagpole for each non-blacklisted slot (or teammates if `ValueType != GlobalVariableValue (2)`).
2. **`1` — `OnlyWhenMajorityHeld` (`UpdateMajorityHeld`, `0x18314ECF0`)**: Calls `UpdateTeamFlagCounts` (`0x18314E3D0`). Finds the team with strictly highest flag count (`-100` on any tie -> no drain). Every `TickRate` ticks (`1s`), ticks VP once for each slot on the majority team.
3. **`2` — `AdvantageEscalation` (`UpdateAdvantageEscalation`, `0x18314F060`)**: Finds `minFlags` among active teams. For each team with `teamFlags != minFlags`, every `TickRate` ticks (`1s`) computes `lead = teamFlags - minFlags` and looks up the tier in `AdvantageEscalationConfig` (`+0x40`), multiplying by `DominationModeSystem._baseAmount` (`+0x58`) if `tierType == 1`.

---

## 2. Reinforcement Cost, Timing, Lockouts & Health Math

### Lockouts (`AidAbilitySubSystem$$IsAidingAllowed`, `0x18091CB20`)
- Requires `AidAbilityState.SpeedMultiplier > 0` (`+0x114`) and `GetCurrentAidParameters` amount `> 0`.
- Evaluates `AidAbilityState.PauseAidConditions` (`+0x178`): if any condition triggers (respecting `Inverse` at `+0x18`), sets `PausedTime = PauseTimerCooldown` (`+0x180 = +0x184`) and blocks aiding. While `PausedTime > 0`, decrements by `1.0 / TickRate` per tick and returns `0`.
- If `AidTargetData.OnlyTargetRepairable` (`+0x150 -> +0x10`) is true (repair abilities), iterates all models of the **repairing squad (`OwnerEntityId`, `+0x6C`)**: if any model's `StateValue.State` (`Model + 0xB0`, `ModelState`) is `TumbleReaction (3)` or `StumbleReaction (4)`, repairing is blocked (`return 0`).
- **One external aid ability per target**: `AidAbilitySubSystem$$StartExecution` (`0x18091A2B0`) calls `TargetIsAlreadyBeingAided` (`0x18091A5A0`) for any external aid (`TargetType != AbilityTargetType.Self`, `+0x28 != 2`); a second external repair/heal on the same target (unit, vehicle, or structure) aborts. The check looks for another `AidAbilityState` with `State == AbilityState.Executing` (`+0x30 == 2`) and the same `TargetEntityId` (`+0x70`). Self-aid (`TargetType == Self`) can run concurrently.
  - `AbilityTargetType`: `0 = Enemy`, `1 = Ally`, `2 = Self`, `3 = Free`, `4 = OwnBattleSlot`, `5 = AnyBattleSlot`.

### Batch Progress, Cost & Mid-Fight Reinforce Health (`AidAbilityBatchSystem`)
- **Batch duration (`UpdateProgress`, `0x180913F10`)**:
  $$\text{ticksPerBatch} = \text{int}\!\left(\frac{\text{batchDuration} / \text{SpeedMultiplier}}{1.0 / \text{TickRate}}\right)$$
  In spawn mode (`IsInSpawnMode` `+0x1A0`, `!ReinforcementStyleHealing` `+0x1B0`), `batchDuration` is `AidAbilityState.get_SpawnInterval()` (`0x1833B1A30`).
- **Caster-squad scaling (`ComputeAddedHealth`, `0x180915640`)**:
  - Starts with `AmountMultiplier * delta` (× `AidAmountCurveMultiplier` if `ChangeAidAmountByTime` `+0x1AB`).
  - For external aid (`TargetType != AbilityTargetType.Self`, `+0x28 != 2`), multiplies by **`casterMemberCount / casterMaxMemberCount`** (via `OwnerEntityId` at `+0x6C`). Self-aid does not scale down with casualties. A half-strength builder or medic squad works at half speed.
- **Paying**: `TryToPayResourcesForAidBatch` (`0x180915500`) pays the cost of each batch.
- **Reinforce health & cost (`TryGetReviveAidAmount`, `0x180915050` & `TryToPayForMemberInUnit`, `0x180914DF0`)**:
  - Reads the next missing member's `MemberHealthSegments` (`segmentMin`, `segmentMax`):
    - `minTargetHP = max(0, segmentMin + clamp(MinMemberHealthFractionAfterReinforce, 0, 1) * (segmentMax - segmentMin) - currentHP)` (shipped `MinMemberHealthFractionAfterReinforce = 0.001` at `GameConfiguration + 0x138`).
    - `desiredHP = min(segmentMax - currentHP, max(minTargetHP, GetAverageMemberHealth()))`.
  - **Mid-fight effect**: Reinforcing a healthy squad spawns a full-HP model; reinforcing a beat-up squad spawns a model at the squad's current `AverageMemberHealth` (floored by `0.001` of the member segment), and costs proportionally less via `ComputeAidCostRatio` (`0x1833B1680`: `clamp(healthAmount / MaxHealth, 0, 1) * CostMultiplier * CostPercentageBaseValue`, skipping `ResourceType.Population = 2` in `TryPayResourcesPartially` `0x1836926C0`). Thus reinforcing mid-fight always adds a firing model without wasting resources on overheal.

---

## 3. Veterancy & XP Mechanics

### XP Gain Formula (`VeterancySystem`, `0x183499B40`, `0x183499EE0`, `0x183499F90`)
- `VeterancySystem$$Update` (`0x183499B40`) -> `AddExperienceFromOutgoingDamage` (`0x183499EE0`) runs every tick and grants XP **solely** from `TryGetApplicableDamageForExperience` (`0x183499F90`), which reads **`DamageMetrics._outgoing.AppliedDamagePerTick`** (`DamageMetrics + 0x24 + 0x4 = +0x28`) — **not** kills, assists, or incoming damage.
- **Attachment XP Split (`0x183499F90`)**: Collects `entityIds = [entityId]` plus any attached unit (`IsAnotherUnitAttached` / `IsUnitAttachedToAnotherUnit`), sums their `AppliedDamagePerTick`, and **divides by `entityIds.Count`**. An attached hero and its host squad split combined outgoing-damage XP **50/50**.
- **Formula**:
  $$\Delta\text{XP} = \text{avgOutgoingDamagePerTick} \times \text{DamageToExperienceMultiplier}\ (+0\text{x}28) \times \text{StatsSystem\_XpGainMultiplier}$$
- **Incremental thresholds & no XP loss**: `VeterancyModel$$CheckLevelUp` (`0x183497A10`) checks `AccumulatedExperience (+0x30) >= RequiredExperiencePerLevel[CurrentLevel] (+0x30 array)`, then increments `CurrentLevel (+0x34)` and **subtracts** `requiredXP` from `AccumulatedExperience` (at most 1 level-up per tick; overflow carries over). `AddExperience` (`0x183499680`) never deducts XP on death/retreat.

### Shipped Skirmish Veterancy Data
- Inspected `vet_adm_skiranger_skirmish` (`b8df92d8...bundle`) and `vet_ork_shootaboy_skirmish` (`dde29e84...bundle`):
  - `DamageToExperienceMultiplier = 1.0` (1 outgoing damage = 1 XP).
  - **10 levels** (`vet_adm_skiranger_skirmish`: `1500` XP/level in `_simulationData`; `vet_ork_shootaboy_skirmish`: `[400, 600, 900, 1350, 700, 700, 700, 700, 700, 700]` in `_simulationData`).
  - `LevelBuffs` (`+0x38`, applied by `VeterancyModel$$UpdateBuffs` `0x183497B40`): **`MaxHealthBuffComponentData` `+10%` relative per level (`+0.1` .. `+1.0`, i.e., up to `+100%` Max HP at level 10)**.
- **Campaign enemy starting veterancy** (`GetEnemyVeterancyFromGameDifficulty`, `0x18349AA00`): Story, Easy and Normal (`-2`, `-1`, `0`) start at `0`; Hard (`1`) uses `GameDifficultyHardEnemyVeterancy` (`0x28C`, shipped `3`); Insane (`2`) uses `GameDifficultyInsaneEnemyVeterancy` (`0x290`, shipped `7`).

---

## 4. Resource Nodes, Generators & Progressive Income Tax

- **Per-entity income (`BattleSlotResourceIncomeHandler$$RepopulateIncomeMap`, `0x183681600`)**: Uses `HypEcs.Query<ResourceProduction, ModifiableStat, BattleSlotComponent>` (`+0x28`) to sum every producer's `ModifiableStat` into `_unmodifiedIncomeMap` (`+0x10`), `_modifiedIncomeMap` (`+0x18`), and `_sharedIncomeMap` (`+0x20`).
- **Marginal Progressive Tax (`BattleSlotResourceTaxHandler$$CalculateTaxes`, `0x183683560`)**:
  - Computes `taxableIncome = totalIncome - baseIncome` (so base income `5.167/s` Req and `0.25/s` Power is always tax-free).
  - Applies marginal brackets: for each bracket where `taxableIncome > Min`, adds `(min(taxableIncome, Max) - Min) * TaxPercentage`:
    - **Requisition** (`ResourceConfiguration`): `0–5/s: 0%`, `5–8.333/s: 10%`, `8.333–13.333/s: 33%`, `13.333+/s: 66%`.
    - **Power** (`ResourceConfiguration`): `0–1.5/s: 0%`, `1.5–1.75/s: 10%`, `1.75–2.0/s: 30%`, `2.0+/s: 50%`.
- **Team Sharing**: `SharingIncomeModifier$$CalculatedSharedIncomes` (`0x183685DA0`) splits shared income across allied `BattleSlot`s on the same `TeamId`.

### Upkeep and Its Income Floor
- `ResourceType` (`KingArt.BattleLib.Resources.ResourceType`, `dump.cs` line 129701): `0 = Requisition`, `1 = Power`, `2 = Population`, `3 = Waaagh`, `4 = ResearchPoints`, `5 = Dominion`, `6 = CommandPoints`, `7 = VictoryPoints`.
- `UpkeepIncomeModifier$$Initialize` (`0x183687620`) loads per-minute limiters from `BattleSlotConfig` (`+0xF4` Req, `+0xF8` Pow, `+0xFC` Dom) and stores them per-tick in `_upkeepLimiter` (`+0x20`) via `configPerMin / (TickRate * 60.0f)`.
- `UpkeepIncomeModifier$$UpdateTick` (`0x183688240`) iterates active `BattleSlot`s with `EnableUnitUpkeep` (`BattleSlot + 0x59`), queries `ResourceSystem$$GetUpkeepMultiplier` (`0x18368F590`) for types `0`, `1`, and `5` only, and accumulates each unit's `UnitSimulationData.RequisitionUpkeep` (`0xAC`), `PowerUpkeep` (`0xB0`), and `DominionUpkeep` (`0xB4`).
- `UpkeepIncomeModifier$$Apply` (`0x183688060`) converts `_upkeepLimiter` back to per-second (`_upkeepLimiter * GameConfiguration.TickRate (0x3C)`) and computes `min(rawIncome, max(rawIncome - upkeep, minIncomeFloor))`, so upkeep never pushes net income below the floor and never increases income above raw income.

### Refunds
- **Unit death refunds (`ResourceSystem$$RefundUnit`, `0x183693440`)**:
  - Requires `BattleSlot.IsRefundingPartialCostOnUnitDeath` (`+0x48` != 0).
  - Checks `BattleParticipantSystem$$HasAIOperator` (`0x1831651A0`): if an AI operator is present and `AIType != 1` (`AIType.Skirmish`, `dump.cs` line 171197), it **returns early without refunding**. Campaign (`2`), Scripted (`3`), and LastStand (`4`) AI never get death refunds.
  - Skips units flagged in `_dontRefundUnitCostOnDeath` (`ResourceSystem + 0x58`, flag `1`).
  - Uses `ProductionSystem$$TryGetCheapestResourceCostInternal` (refunding against the **cheapest** production path).
  - Resource filter `((type - 1U) & 0xFFFFFFFB) == 0 || type == 0` passes **`Requisition (0)`**, **`Power (1)`**, and **`Dominion (5)`** (skipping Population, Waaagh, etc.), granting `baseCost * GameConfiguration.UnitDeathCostRefundPercentage (0x13C) * (1.0 + ScenarioModifiersConfig.RefundMultiplierValue (0x18))`.
- **Cancelled/removed construction refunds (`StructureSystem$$RefundConstructionCost`, `0x1807CA910`)**:
  - Iterates `StructureSimState.PaidResources` (`+0xC0`), skips `ResourceType.Population` (`2`), and grants `-amount * refundRatio`.
  - If `PaidResources` is empty (`Length == 0`), falls back to `ResourceSystem$$RefundUnit` (`0x183693440`).

---

## 5. Construction and Reserves

### Only One Builder per Structure
- `ConstructorSystem$$TryStartConstructing` (`0x1808566E0`) and `HasStructureConstructor` (`0x1808562B0`) maintain a 1-to-1 `_structureToConstructor` map (`+0x40`) so only one constructor can be assigned per structure.
- Even at the accumulation layer, `StructureSystem$$SetPointsToAddNextTick` (`0x1807CBDC0`) converts `pointsPerSecond` to per-tick (`pointsPerSecond / TickRate`) and **only keeps the maximum**: a new contribution replaces the stored `PointsToAddNextTick` when it is larger, and is dropped otherwise.
- `StructureSimState$$UpdatePhasePoints` (`0x1807C7450`) then subtracts `PointsToAddNextTick (0x7C) + AutoPointsPerTick (0x78)` from `RemainingPointsUntilNextPhase (0x74)` and resets `PointsToAddNextTick = 0`. Thus a self-building structure (`AutoPointsPerTick > 0`) **does** benefit from adding one builder, but a second builder adds 0%.

### Deploying Reserves
- `ReserveSystem$$TriggerDeployment` (`0x18322DB00`) computes deployment duration in ticks as `(int)(GameConfiguration.TickRate * deployDuration)` using `DeployableReservistModel + 0x34` (or `ReservableSimulationData + 0x28` fallback).
- If teleport-enabled (`+0x48 != 0`), picks the nearest exit via `ReserveTeleportationSystem$$GetClosestTeleportExitEntityId` (`0x183697620`) and dispatches a `UseAbilityAction` on the teleporter entity.
- Any other reservists sharing the same entrance structure (`GetReservistsWithSameEntranceStructure`, `0x18322C8B0`) are simultaneously put into deployment state in the same call.

---

## Verification Log (5-Loop Audit)
- **Loop 1 (VA/Offset/Enum Audit)**: Verified `AbilityTargetType` (`2 = Self`), `ModelState` (`3 = TumbleReaction`, `4 = StumbleReaction`), `AidTargetData.OnlyTargetRepairable` (`+0x10`), `DamageContainer` (`+0x4 = AppliedDamagePerTick`), and `FlagpoleGatheringMethod`. **Fixed 3 errors**: (1) `IsAidingAllowed` checks `OnlyTargetRepairable` + caster `TumbleReaction`/`StumbleReaction` (not `CheckMemberStates`); (2) `TargetIsAlreadyBeingAided` blocks stacking external (`!= Self`) aid on *all* targets including structures; (3) `ComputeAddedHealth` scales by **caster** (`OwnerEntityId`, `+0x6C`) member ratio, not target.
- **Loop 2 (Callee Depth)**: Decompiled `Conqueror$$get_ConquerSpeed` (`0x183275BA0`), `Conquerable$$DecreaseProgress` (`0x1832750A0`), `VeterancySystem$$Update` (`0x183499B40`), `VeterancyModel$$CheckLevelUp` (`0x183497A10`), and `BattleSlotResourceTaxHandler$$CalculateTaxes` (`0x183683560`). Confirmed flat `ConquerSpeed` stat, incremental XP deduction (max 1 level/tick), and true marginal tax bracket math.
- **Loop 3 (Shipped Data Cross-Check)**: Inspected `ResourceConfiguration` (`config_dat/`) and shipped skirmish veterancy assets (`vet_adm_skiranger_skirmish`, `vet_ork_shootaboy_skirmish`), extracting exact progressive tax brackets (`0/10/33/66%` Req, `0/10/30/50%` Pow), `DamageToExperienceMultiplier = 1.0`, and `+10%..+100% MaxHealth` veterancy buffs.
- **Loop 4 (Adversarial Falsification)**: Verified `VeterancySystem$$Update` has no other XP source besides outgoing damage (though `AddExperience` exists for scripting/crusades), and confirmed `BattleSlotResourceTaxHandler` excludes base income and uses marginal (never flat) brackets.
- **Refunds, upkeep and construction**: corrected the refund filter in `RefundUnit` (`0x183693440`), which includes Dominion; confirmed the per-minute, per-tick and per-second conversions of `_upkeepLimiter`, and the one-to-one builder assignment. `AutoPointsPerTick` does add to a single builder's work.
