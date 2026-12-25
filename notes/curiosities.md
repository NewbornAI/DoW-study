# Dawn of War IV — Non-Obvious Mechanics & Engine Curiosities

> Findings from static analysis (`data/dump.cs`) and Ghidra decompilation of `GameAssembly.dll` (`Assembly-CSharp.dll`, `KingArt.BattleLib.Public.dll`, `Dow4.CommandLine.dll`, `KingArt.GameConfig.Public.dll`).

## TL;DR

- **Multiple builders do not speed up construction**: `ConstructorSystem` (`0x1808566E0`, `0x1808562B0`) enforces a 1-to-1 `_structureToConstructor` (`+0x40`) assignment, and `StructureSystem$$SetPointsToAddNextTick` (`0x1807CBDC0`) keeps `max(PointsToAddNextTick, pointsPerTick)` rather than summing. (However, `AutoPointsPerTick` + a single builder's `PointsToAddNextTick` DO add together in `StructureSimState$$UpdatePhasePoints` `0x1807C7450`.)
- **No stacking external repair/heal on the same target**: `AidAbilitySubSystem$$StartExecution` (`0x18091A2B0`) aborts any external aid ability (`TargetType != AbilityTargetType.Self`, `0x28 != 2`) if `TargetIsAlreadyBeingAided` (`0x18091A5A0`) is true — applying to units, vehicles, **and** structures alike. Self-aid (`TargetType == Self`) can still run concurrently.
- **External repair/heal speed scales with the *repairing squad's* surviving models**: `AidAbilityBatchSystem$$ComputeAddedHealth` (`0x180915640`) multiplies external aid (`TargetType != Self`) by `casterMemberCount / casterMaxMemberCount` (using `OwnerEntityId` at `+0x6C`), not the target's member count.
- **Unit death refunds include Dominion and exclude Campaign/Scripted/Last Stand AI**: `ResourceSystem$$RefundUnit` (`0x183693440`) refunds `Requisition (0)`, `Power (1)`, and `Dominion (5)` based on `TryGetCheapestResourceCostInternal` × `UnitDeathCostRefundPercentage` × `(1 + RefundMultiplierValue)`, and skips AI unless `AIType == Skirmish` (`1`).
- **Upkeep has a per-second net-income floor**: `UpkeepIncomeModifier` (`0x183687620`, `0x183688060`, `0x183688240`) applies only to `Requisition (0)`, `Power (1)`, and `Dominion (5)`, clamping net income to `min(rawIncome, max(rawIncome - upkeep, minIncomeFloor))`.
- **Reveal-on-fire & FoW spotlights**: `DamageModel$$RevealUnit` (`0x18328B0E0`) uses dual `max(existing, currentTick + durationTicks)` timers (`+0xAC` / `+0xB0`) and propagates to `LinkedToDamageModel`; `BeaconSystem$$ProcessSpotlightRequest` (`0x1831620C0`) attaches a timed beacon with `alwaysRevealInvisible = false`, `alwaysRevealConcealed = false`, `revealOnlyAttached = true`.
- **Command-line flags & replay/debug hooks**: `Assets.Code.CommandLineArguments` (`0x1810DFC10`) exposes 17 flags (`Debug`, `AsyncDebug`, `DisableAsyncDetection`, `MaxUnacknowledgedTicks`, `ReviewMode`, `PresentationMode`, `MayEditRootSchemes`, etc.); `Battle$$ProcessCommand` (`0x1830C06C0`) records commands to `CommandHistory` when `GameConfiguration.RecordReplay` (`0x44`) is true.

---

## 1. Economy, Upkeep, Refunds & Capture Speed

### Upkeep Only Hits Requisition, Power, and Dominion — With a Hard Floor
- `ResourceType` (`KingArt.BattleLib.Resources.ResourceType`, `dump.cs` line 129701): `0 = Requisition`, `1 = Power`, `2 = Population`, `3 = Waaagh`, `4 = ResearchPoints`, `5 = Dominion`, `6 = CommandPoints`, `7 = VictoryPoints`.
- `UpkeepIncomeModifier$$Initialize` (`0x183687620`) loads per-minute limiters from `BattleSlotConfig` (`+0xF4` Req, `+0xF8` Pow, `+0xFC` Dom) and stores them per-tick in `_upkeepLimiter` (`+0x20`) via `configPerMin / (TickRate * 60.0f)`.
- `UpkeepIncomeModifier$$UpdateTick` (`0x183688240`) iterates active `BattleSlot`s with `EnableUnitUpkeep` (`BattleSlot + 0x59`), queries `ResourceSystem$$GetUpkeepMultiplier` (`0x18368F590`) for types `0`, `1`, and `5` only, and accumulates each unit's `UnitSimulationData.RequisitionUpkeep` (`0xAC`), `PowerUpkeep` (`0xB0`), and `DominionUpkeep` (`0xB4`).
- `UpkeepIncomeModifier$$Apply` (`0x183688060`) converts `_upkeepLimiter` back to per-second (`_upkeepLimiter * GameConfiguration.TickRate (0x3C)`) and computes `min(rawIncome, max(rawIncome - upkeep, minIncomeFloor))`, so upkeep never pushes net income below the floor and never increases income above raw income.

### Unit Death & Construction Cancellation Refunds
- **Unit death refunds (`ResourceSystem$$RefundUnit`, `0x183693440`)**:
  - Requires `BattleSlot.IsRefundingPartialCostOnUnitDeath` (`+0x48` != 0).
  - Checks `BattleParticipantSystem$$HasAIOperator` (`0x1831651A0`): if an AI operator is present and `AIType != 1` (`AIType.Skirmish`, `dump.cs` line 171197), it **returns early without refunding**. Campaign (`2`), Scripted (`3`), and LastStand (`4`) AI never get death refunds.
  - Skips units flagged in `_dontRefundUnitCostOnDeath` (`ResourceSystem + 0x58`, flag `1`).
  - Uses `ProductionSystem$$TryGetCheapestResourceCostInternal` (refunding against the **cheapest** production path).
  - Resource filter `((type - 1U) & 0xFFFFFFFB) == 0 || type == 0` passes **`Requisition (0)`**, **`Power (1)`**, and **`Dominion (5)`** (skipping Population, Waaagh, etc.), granting `baseCost * GameConfiguration.UnitDeathCostRefundPercentage (0x13C) * (1.0 + ScenarioModifiersConfig.RefundMultiplierValue (0x18))`.
- **Cancelled/removed construction refunds (`StructureSystem$$RefundConstructionCost`, `0x1807CA910`)**:
  - Iterates `StructureSimState.PaidResources` (`+0xC0`), skips `ResourceType.Population` (`2`), and grants `-amount * refundRatio`.
  - If `PaidResources` is empty (`Length == 0`), falls back to `ResourceSystem$$RefundUnit` (`0x183693440`).

### Capture Speed Multipliers & Ally Assist
- `Conquerable$$IncreaseProgress` (`0x183274F40`) and `DecreaseProgress` (`0x1832750A0`) advance/revert `ProgressTicks` (`+0x20`) by `conquerSpeed * GetConquerSpeedMultiplier(battleSlotId)` (`0x183275200`).
- `Conquerable$$GetConquerSpeedMultiplier` (`0x183275200`) checks `_givesVictoryPoints` (`+0x51`) and `_isResourcePoint` (`+0x50`):
  - Victory points: `1.0 + BattleSlot.ScenarioModifiers.VictoryPointConquerSpeedValue` (`+0x48`).
  - Resource points: `1.0 + BattleSlot.ScenarioModifiers.ResourcePointConquerSpeedValue` (`+0x4C`).
  - Other conquerables: `1.0`.
- `ConquerSystem$$<PlanConquering>g__Conquer|49_1` (`0x183273670`) only lets allies contribute to an in-progress capture if `Conquerable.CanAllyAssistInConquering` (`+0x2A`) is true; otherwise only `ProgressBattleSlotId` (`+0x24`) can advance it.

### Faction Economy Nuggets (Orks & AdMech)
- **Ork Waaagh income**: `OrkResourceBroker$$GetWaaaghIncomeModifier` (`0x1834B75D0`) returns `1.0 + BattleSlot.ScenarioModifiers.AllWaaaghIncomeValue` (`+0x6C`). UI tier bars in `WaaaghModuleViewModel$$SetAmount` (`0x180B4ABF0`) read 7 tier entries from `ResourceConfiguration.MainResourceConfig + 0x40` (shipped thresholds `0–5–10–18–28–40–55–70`).
- **AdMech Noosphere Network**: `NetworkAccumulator$$CalculateAccumulatedPoints` (`0x1836B6A70`) resets accumulated points (`+0x28`) to `0` and sums `pointProvider + 0x4C` across all connected `NetworkPointProvider`s in the network.

---

## 2. Construction, Repair & Reinforcement Quirks

### Multiple Builders Do Not Stack on the Same Structure
- `ConstructorSystem$$TryStartConstructing` (`0x1808566E0`) and `HasStructureConstructor` (`0x1808562B0`) maintain a 1-to-1 `_structureToConstructor` map (`+0x40`) so only one constructor can be assigned per structure.
- Even at the accumulation layer, `StructureSystem$$SetPointsToAddNextTick` (`0x1807CBDC0`) converts `pointsPerSecond` to per-tick (`pointsPerSecond / TickRate`) and **only keeps the maximum**:
  ```c
  if (state->PointsToAddNextTick < pointsPerTick) {
      state->PointsToAddNextTick = pointsPerTick;
  }
  ```
- `StructureSimState$$UpdatePhasePoints` (`0x1807C7450`) then subtracts `PointsToAddNextTick (0x7C) + AutoPointsPerTick (0x78)` from `RemainingPointsUntilNextPhase (0x74)` and resets `PointsToAddNextTick = 0`. Thus a self-building structure (`AutoPointsPerTick > 0`) **does** benefit from adding one builder, but a second builder adds 0%.

### External Aid/Repair Abilities Cannot Stack on the Same Target
- `AbstractAbilityState.TargetType` (`+0x28`, `KingArt.BattleLib.Abilities.AbilityTargetType`, `dump.cs` line 176132): `0 = Enemy`, `1 = Ally`, `2 = Self`, `3 = Free`, `4 = OwnBattleSlot`, `5 = AnyBattleSlot`.
- `AidAbilitySubSystem$$StartExecution` (`0x18091A2B0`) checks `TargetIsAlreadyBeingAided` (`0x18091A5A0`) whenever `TargetType != AbilityTargetType.Self` (`!= 2`) and `TargetEntityId >= 0` (`+0x70`).
- `TargetIsAlreadyBeingAided` scans active `AidAbilityState`s (`State == AbilityState.Executing`, `+0x30 == 2`) for another external (`TargetType != Self`) aid ability targeting the same `TargetEntityId` (`+0x70`). If found, the new ability aborts — blocking multi-repair on vehicles, units, **and** structures. Self-aid (`TargetType == Self`, e.g., self-reinforce/self-heal) bypasses this check and can run concurrently with an external healer/repairer.

### External Repair/Heal Scales With the Caster Squad's Surviving Models
- `AidAbilityBatchSystem$$ComputeAddedHealth` (`0x180915640`) computes `AidAmount * AmountMultiplier` (× `AidAmountCurveMultiplier` if `ChangeAidAmountByTime` at `+0x1AB` is set).
- For external aid (`TargetType != AbilityTargetType.Self`, `+0x28 != 2`), it looks up **`OwnerEntityId` (`+0x6C`, the repairing/healing squad)** via `UnitSystem$$GetMemberCount` and `GetMaxMemberCount` and scales added health by **`casterMemberCount / casterMaxMemberCount`**. A half-strength builder/medic squad repairs/heals at half speed. Self-aid (`TargetType == Self`) does not apply this scaling.
- `AidAbilityBatchSystem$$TryToPayResourcesForAidBatch` (`0x180915500`) computes cost via `AidAbilityState$$ComputeAidCostRatio` (`0x1833B1680`: `clamp(healthAmount / MaxHealth, 0, 1) * CostMultiplier * CostPercentageBaseValue`) and pays via `ResourceSystem$$TryPayResourcesPartially` (`0x1836926C0`), skipping `ResourceType.Population` (`2`).

---

## 3. Vision, Fog of War, Stealth & Reveal-on-Fire

### Dual Reveal Timers & Linked-Model Propagation
- `WeaponExtensionSystem_VisibilityRevealer$$Attacked` (`0x18352C320`) triggers when a weapon with `VisibilityRevealer` fires, calling `DamageModel$$RevealUnit` (`0x18328B0E0`), matching `CombatSystem$$RevealUnit` (`0x183245AB0`):
  - Maintains two independent tick-deadline fields on `DamageModel`: `+0xAC` (when `param_3 == 0`) and `+0xB0` (when `param_3 != 0`).
  - Both use `max(existingDeadline, Battle.CurrentTick + durationTicks)`, so shorter reveals never overwrite longer ones.
  - Loops through `DamageModel$$get_LinkedToDamageModel` (`+0xBC != -1`) so revealing a linked sub-entity/attachment reveals its linked `DamageModel` too.
- `DamageModel$$DetermineVisibilityStatUsage` (`0x183287310`) takes `max(self, linked)` for both visibility stats (`+0x90` and `+0x8C`) when `LinkedDamageModel` (`+0xB8 != -1`) is present.

### Attacker-in-Fog-of-War "Spotlight" Beacons
- `BeaconSystem$$RequestSpotlight` (`0x183161350`) packs `(attackerUnitEntityId, victimBattleSlotId)` into an `Int64` key (`PackIdForAttackerInFoW`, `0x1831622E0`) and stores `max(existingDuration, spotlightDuration)` in `_spotlightRequests` (`+0x28`).
- `BeaconSystem$$ProcessSpotlightRequest` (`0x1831620C0`) either extends the existing spotlight beacon's duration via `SetDuration` (`0x183161A50`) or spawns a new beacon via `SpawnBeacon` (`0x1831609E0`) with **`alwaysRevealInvisible = false`, `alwaysRevealConcealed = false`, `revealOnlyAttached = true`** at the attacker's spatial position and binds it to the attacker entity (`AttachBeacon` `0x183161450`). Thus FoW attacker spotlights reveal only the firing unit itself and do **not** pierce stealth/invisibility.

### Stealth & Vision Helpers
- `GameConfiguration` (`game_settings.xml`) sets `StealthUnitsVisualHitAccuracyModifier = 0.7` (`+0x60`) and `EnableChaseInFow = False` (`+0x99`).
- `BattleSlotsVision$$SetObjectVisionStatusInternal` (`0x183511CE0`) caches per-slot object visibility keyed by `Battle.CurrentTick` (`BattleSlotsVision + 0x14`) so redundant same-tick queries at equal or lower visibility level short-circuit immediately.

---

## 4. Retreat & Reserve Deployment

### Retreat Buffs & Speed Normalization
- `RetreatAbilitySubSystem$$StartRetreatToRetreatable` (`0x180932490`) sets `ForcedRetreat` if `RetreatAbilityState.ForcedRetreatTime > 0`, stops the current order, issues `BehaviourSystem.OrderRetreat`, and calls `Unit$$AddRetreatBuffs` (`0x18317B250`) when forced-retreating (or via `VehicleSystem$$AddRetreatBuffs` `0x1807A3A90` for vehicles).
- `Unit$$AddRetreatBuffs` (`0x18317B250`) applies a retreat buff (`+0x94..+0xA0`) if not already present and calls `UnitSystem$$AddRetreatSpeedBuff` (`0x1832A67A0`), which computes a relative speed modifier `(UnitSimulationData.RetreatSpeed / currentBaseSpeed) - 1.0` so retreating units hit their target `RetreatSpeed` (`+0x6C` in `UnitSimulationData`, `+0x78` on `Unit`) regardless of base speed.
- `RetreatAbilitySubSystem$$PlanRetreatToRetreatable` (`0x180932EE0`) checks `IsCloseEnoughForReinforce` (`0x1809339F0`) upon arrival to auto-trigger reinforcement if enabled.

### Reserve Deployment & Teleporter Exits
- `ReserveSystem$$TriggerDeployment` (`0x18322DB00`) computes deployment duration in ticks as `(int)(GameConfiguration.TickRate * deployDuration)` using `DeployableReservistModel + 0x34` (or `ReservableSimulationData + 0x28` fallback).
- If teleport-enabled (`+0x48 != 0`), picks the nearest exit via `ReserveTeleportationSystem$$GetClosestTeleportExitEntityId` (`0x183697620`) and dispatches a `UseAbilityAction` on the teleporter entity.
- Any other reservists sharing the same entrance structure (`GetReservistsWithSameEntranceStructure`, `0x18322C8B0`) are simultaneously put into deployment state in the same call.

---

## 5. Architecture, Lockstep, Replays & CLI Flags

### Lockstep Tick Rate & Command Recording
- Simulation tick rate is centralized in `GameConfiguration.TickRate` (`+0x3C`, shipped `16` ticks/sec).
- `Battle$$ProcessCommand` (`0x1830C06C0`) dispatches commands to registered executors and, if `GameConfiguration.RecordReplay` (`+0x44`, shipped `True`) is enabled, writes every command to `CommandHistory` (`KingArt.CommandStream.Control.CommandHistory$$Write`).
- `Battle$$ProcessCommand` supports replacing an operator mid-match (`_replaceOperatorId` at `+0x2E0`): once triggered (`+0x2E4`), it clears the replaced operator's command state and ignores further commands from that operator ID.

### Command-Line Flags (`Dow4.CommandLine.dll`)
`Assets.Code.CommandLineArguments$$.cctor` (`0x1810DFC10`, `dump.cs` line 939820+) parses 17 arguments via `ParseArgument` (`0x1810E0BD0`):
- **Debug / Sync**: `Debug`, `AsyncDebug`, `DisableAsyncDetection`, `MaxUnacknowledgedTicks`, `WriteFieldsForStringWriter`
- **Testing / QA**: `AutoTest`, `Benchmark`, `PerformanceCheck`, `MockAuth`, `TestJobProvider`
- **Mode / Tooling**: `PresentationMode`, `ReviewMode`, `MayEditRootSchemes`, `ShowSettingKeys`
- **Rendering / Assets**: `HighTextureResMode`, `LowTextureResMode`, `LightBakingMode`

---

## Verification Log (5-Loop Audit)
- **Loop 1 (VA/Offset/Enum Audit)**: Verified `AbstractAbilityState` (`+0x28 = AbilityTargetType`, where `2 = Self`), `Model.StateValue.State` (`+0xB0`), `AidTargetData.OnlyTargetRepairable` (`+0x10`), `ResourceSystem$$RefundUnit` (`0x183693440`) bitmask, and `BeaconSystem$$ProcessSpotlightRequest` (`0x1831620C0`) boolean arguments. **Fixed 4 errors**: (1) `RefundUnit` refunds `Dominion (5)` in addition to `Requisition (0)` and `Power (1)`; (2) `TargetType != 2` means `!= Self` (blocks stacking external aid on *all* targets including structures, not just non-structures); (3) `ComputeAddedHealth` scales by the **caster** squad's (`OwnerEntityId`, `+0x6C`) member ratio, not the target's; (4) FoW spotlights pass `(false, false, true)` (`revealOnlyAttached = true`, does **not** set `alwaysRevealConcealed = true`).
- **Loop 2 (Callee Depth)**: Decompiled `UpkeepIncomeModifier$$Initialize` (`0x183687620`) and `ConstructorSystem$$TryStartConstructing` (`0x1808566E0`) / `HasStructureConstructor` (`0x1808562B0`). Verified per-minute -> per-tick -> per-second unit conversions on `_upkeepLimiter` and confirmed 1-to-1 `_structureToConstructor` lock alongside `SetPointsToAddNextTick` `max()`.
- **Loop 3 (Shipped Data Cross-Check)**: Cross-checked `game_settings.xml` (`TickRate = 16`, `StealthUnitsVisualHitAccuracyModifier = 0.7`, `RecordReplay = True`) and `ResourceConfiguration` (`WaaaghThresholds` 0..70).
- **Loop 4 (Adversarial Falsification)**: Confirmed two important exceptions: (a) `AutoPointsPerTick` DOES add to a single builder's `PointsToAddNextTick` in `UpdatePhasePoints`; (b) `TargetType == Self` aid CAN run concurrently with one external aid ability on the same unit.
- **Loop 5 (Polish)**: Rewrote affected sections with exact corrected formulas, enum names, and offsets.
