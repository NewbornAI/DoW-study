> **This page has moved.** The current version is in dow-STC: [notes/game/hidden-bonuses.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/notes/game/hidden-bonuses.md). This copy is no longer updated.

# Dawn of War IV — Combat Math, Vision & Hidden Bonuses

*Decompiled from `GameAssembly.dll` (`KingArt.BattleLib.Public.dll`, `Assembly-CSharp.dll`, `KingArt.GameConfig.Public.dll`) and cross-checked against shipped `game_settings.xml` (see [game settings](game-settings.md)).*

## TL;DR
- **Armor vs. Invulnerability Saves do NOT stack**: `DamageModel$$ApplyArmorAndInvulnerabilitySave` (`0x183289D90`) takes the **better** (lower damage) of Armor reduction OR Invulnerability Save, never both. With shipped `DamageReductionPerArmor = 0.08` and `MaxArmor = 10`, Armor caps at **80% DR** (`0.2x` damage).
- **DPS vs. Signature Invuln Saves**: DPS weapons (`DamageFlags = 1`) treat Invuln Saves as a **deterministic flat % damage reduction**, while Signature weapons and AoE direct hits (`DamageFlags = 2`) roll **all-or-nothing RNG evasion** (`ConsiderInvulnerabilitySave` @ `0x183289EA0`, `HandleDPSWeapon` @ `0x18352B0D0`, `HandleSignatureWeapon` @ `0x18352ADB0`).
- **Minimum Damage Floor**: Even max armor cannot reduce incoming damage below `GameConfiguration.MinimumIncomingDamageRatio` (`+0x264`, shipped **`0.1`** = 10% floor), unless an Invulnerability Save completely negates the hit (`DamageModel$$ApplyDamageMultipliers` @ `0x1832896C0`).
- **Accuracy & Point-Blank Auto-Hit**: `CombatSystem$$CanHitTarget(float targetSize, float distance, float accuracy)` (`0x183247B80`) skips the accuracy roll whenever `distance < 2.5 * targetSize` (**100% guaranteed hit**), and scales miss checks linearly as `clamp(distance / (25.0 * targetSize), 0, 1)`.
- **Stat Stacking Formula**: `RelativeModifier` + `VolatileRelativeModifier` stack **additively**, while `MultiplicativeModifier` + `VolatileMultiplicativeModifier` stack **multiplicatively**, with sign-flip clamping to `0` (`FinalizeValueWithVolatileModifierBurst$$Execute` @ `0x1815789E0`).
- **Hidden Combat Modifiers**: Shooting into a melee fight applies `ShootIntoMeleeFightMultiplier` (`0.7` = -30% DPS), moving-while-shooting applies `InfantryMovingDamageModifier` (`0.7`), melee specialists take `MeleeSpecialistMeleeDamageTakenMultiplier` (`0.7`) in melee, retreating applies `RetreatDamageModifier`, low-HP targets trigger `ExecutionDamageMultiplier`, and missed Signature shots on single entities have a **50%** chance to stray-hit a nearby target (`HandleMissedAttack` @ `0x18352A470`).
- **Cover & Garrison Damage Split**: `DamageModel$$ApplyHitDamage` (`0x183287530`) splits damage between structure and unit via `ManableStructureSystem$$GetDamageSplit` (`0x180834290`, fallback **`0.5 / 0.5`**) and scales the unit's share by `CoverEffectivenessMultiplier`.
- **Firing can give you away**: some weapons reveal the shooter for a time, and an attacker hidden in fog of war gets a small "spotlight". It reveals only that unit, and does not pierce stealth.
- **Confirmed Absent in Simulation**: No directional rear-armor/flanking, no high-ground/elevation bonuses, no morale/suppression system, and no random critical hits exist in `BattleLib` or `Assembly-CSharp`.

---

## 1. Damage Pipeline & Armor Math

### 1.1 Armor Reduction Formula
`KingArt.BattleLib.ArmorCalculation$$CalculateDamageMultiplierFromArmor(float armorPen, float armor)` (`0x1830E0740`) and `DamageModel$$ApplyArmorAndInvulnerabilitySave` (`0x183289D90`):
```text
effectiveArmor = max(0, Armor - max(0, ArmorPenetration))
reductionRate  = clamp(MainGameConfig.DamageReductionPerArmor (+0x278, shipped 0.08), 0, 1)
armorReduction = clamp(effectiveArmor * reductionRate, 0, 1)
armorMult      = 1.0 - armorReduction
```
- Armor penetration (`Weapon_SimpleDamage`, `CombatAreaOfEffect`, `DamageOverTimeModel`) subtracts flatly from target `DamageModel.Armor` (`+0x40`), clamped at `0`. Excess penetration above `Armor` grants **no bonus damage**.
- With shipped `MaxArmor = 10` (`+0x78`) and `DamageReductionPerArmor = 0.08` (`+0x278`), 10 unpenetrated Armor gives **80% DR** (`armorMult = 0.20`).

### 1.2 Invulnerability Save (RNG Evasion vs. Flat Reduction)
`KingArt.BattleLib.Combat.DamageModel$$ConsiderInvulnerabilitySave` (`0x183289EA0`):
```text
totalSave     = clamp(BaseInvulnerabilitySave + EcsInvulnSaveMod, 0, 1)
effectiveSave = (1.0 - clamp(InvulnSavePenetration, 0, 1)) * totalSave
```
- **Signature Weapons & AoE Direct Hits** (`DamageFlags.InvulnerabilitySaveAsDamageEvasionChance` = `2`, `HandleSignatureWeapon` @ `0x18352ADB0`, `ApplyAreaEffectDirectHitDamage` @ `0x18324C780`): rolls `CombatSystem.GetRandom(0, 1.0) < effectiveSave`. If true, damage becomes **`0.0`**.
- **DPS Weapons & Splash** (`DamageFlags.InvulnerabilitySaveAsDamageReduction` = `1`, `HandleDPSWeapon` @ `0x18352B0D0`, `ApplyAreaEffectSplashDamage` @ `0x18324CBF0` passing flags `9 = 1 | 8`): no RNG roll; converts the save into a deterministic multiplier `1.0 - effectiveSave`.
- **Non-stacking rule** (`DamageModel$$ApplyArmorAndInvulnerabilitySave` @ `0x183289D90`, `DamageModel$$ApplyDamageMultipliers` @ `0x1832896C0`):
  - If `armorMult <= invulnMult`, Armor is used.
  - Otherwise, Invulnerability Save is used (`invulnerabilitySaveActivated = true`). They **never multiply together**.

### 1.3 Damage Type Resistances & Melee Specialists
`KingArt.BattleLib.Combat.DamageModel$$ApplyDamageTypeResistance` (`0x183289B00`):
- **Melee (`DamageType` flag `2`)**: If `DamageModel.IsMeleeSpecialist` (`+0x48`) is true, incoming melee damage is multiplied by `GameConfiguration.MeleeSpecialistMeleeDamageTakenMultiplier` (`+0x27C`, shipped **`0.7`** = -30% melee damage taken), then multiplied by the entity's ECS melee-damage-taken stat.
- **Ranged (`DamageType` flag `1`)**: Multiplied by `DamageModel.get_RangedDamageTakenMultiplier()` (`0x1832862D0`).
- **Area of Effect (`DamageType` flag `4` + `DamageFlags.AoESplashDamage` = `8`)**: Multiplied by the entity's ECS AoE-damage-taken stat.

### 1.4 Full Incoming Multiplier Order, Shielding & Minimum Damage Floor
`KingArt.BattleLib.Combat.DamageModel$$ApplyHitDamage` (`0x183287530`) → `InternalApplyDamage` (`0x183288540`) → `ApplyDamageMultipliers` (`0x1832896C0`):
1. **Ranged Shielding** (`DamageModel$$ProcessDamageShielding` @ `0x183289050`): Intercepts **Ranged** attacks only (`HasAFlag(damageCause.Type, 1)` = `WeaponRanged`) unless `DamageFlags.NotShieldable` (`0x10`) is set. Melee attacks bypass `ShieldedArea` completely. Redirects damage to the shield's `DamageModel` with `damageFlags | 0x10` to prevent recursion.
2. **Cover / Garrison Split** (`DamageModel$$ShouldSplitDamageWithManableStructure` @ `0x183287420` → `ManableStructureSystem$$GetDamageSplit` @ `0x180834290`):
   - Cover mode `0` (unprotected): `(structure = 0.0, unit = 1.0)`.
   - Cover mode `1` (partial/garrison split): uses per-weapon/AoE `(GarrisonStructureDamageFraction, GarrisonedUnitDamageFraction)` (`0x1832C67F0`/`0x1832C6880`, `0x1832BE050`/`0x1832BE0E0`), falling back to `FallbackGarrisonStructureDamageFraction` (`+0x170`, shipped **`0.5`**) and `FallbackGarrisonedUnitDamageFraction` (`+0x174`, shipped **`0.5`**).
   - Cover mode `2` (full cover): `(structure = GarrisonStructureDamageFraction, unit = 0.0)` — unit takes **0%** damage.
   - The unit's share is further multiplied by its `CoverEffectivenessMultiplier` ECS stat, clamped to `[0.0, max(1.0, unitFraction)]` (`ApplyHitDamage` @ `0x183287530`).
3. `ApplyDamageTypeResistance` (`0x183289B00`)
4. `ApplyArmorAndInvulnerabilitySave` (`0x183289D90`, best of Armor or Invuln Save)
5. ECS `IncomingDamageMultiplier` (e.g., `ConcealedIncomingDamageModifier` applied by `DamageModel$$GiveConcealedBuff` @ `0x18328B200`)
6. **Minimum Damage Floor**: If `!invulnerabilitySaveActivated`, multiplier is clamped to `>= GameConfiguration.MinimumIncomingDamageRatio` (`+0x264`, shipped **`0.1`**).
7. ECS `FinalIncomingDamageMultiplier`
8. **Armour of Contempt** (`DamageModel$$DoDamageToArmour` @ `0x18328A490`): If `_hasArmourOfContempt` (`+0x1C`), absorbs post-multiplier damage 1:1 from the unit's AoC pool before health is reduced.

### 1.5 Attached Unit Damage Split (Anti-Snipe Bias)
`KingArt.BattleLib.Combat.DamageModel$$InternalApplyDamage` (`0x183288540`) and `DetermineDamageSplit` (`0x183288E60`):
- When a Hero/unit has a `LinkedDamageModelId` (`+0xB8`), incoming damage is split: `split * damage` goes to `LinkedDamageModelId` and `(1 - split) * damage` goes to `this`, **before** each applies its own `ApplyDamageMultipliers` and `DoDamageToArmour`.
- **Default split**: `0.66667` (`_UNK_1881a8424` in `get_AttachDamageSplit` @ `0x18328A670`, i.e., 2/3 to the attached unit, 1/3 to the hero).
- **Hidden anti-snipe bias**: If `linked.HealthRatio > max(1.0, AttachmentDamageSplitBiasThresholdFactor (+0x270, shipped 1.2)) * self.HealthRatio`, the split switches to `BiasedAttachmentDamageSplit` (`+0x274`, shipped **`0.9`** — redirecting 90% of damage to the healthier attached squad).
- **Armour of Contempt spillover**: If one entity's AoC breaks while the linked entity still has `remainingAoC > 0`, leftover damage spills into the surviving AoC pool (`InternalApplyDamage` @ `0x183288540`).

---

## 2. Accuracy, Hit/Miss, Splash & Stray Shots

- **Model Size & Accuracy Stat** (`WeaponExtensionSystem_HitChance$$TryToAttack` @ `0x183522FE0`):
  - Multiplies a target-size lookup on `victim.Size` (`DamageModel + 0x84`) by the weapon's `AccuracyMultiplier` ECS stat.
- **Distance & Size-Based Auto-Hit Formula** (`CombatSystem$$CanHitTarget(float targetSize, float distance, float accuracy)` @ `0x183247B80`, `0x183247BB0`):
  ```text
  maxDist         = targetSize * 5.0          // _DAT_1881a8db8 = 5.0
  scaledDist      = clamp(distance / 5.0, 0, maxDist)
  missCheckChance = scaledDist / maxDist      // = clamp(distance / (25.0 * targetSize), 0, 1)
  if (missCheckChance < 0.1)                  // _DAT_1881a81a8 = 0.1
      missCheckChance = 0.0                   // Guaranteed hit when distance < 2.5 * targetSize!
  if (rng1 <= missCheckChance)
      return rng2 <= accuracy
  return true                                 // Auto-hit without rolling accuracy
  ```
  - Effective hit probability is `P(hit) = 1.0 - missCheckChance * (1.0 - accuracy)`. At `distance < 2.5 * targetSize`, shots **never miss**.
- **Missed Signature Shot Stray Hits** (`WeaponExtensionSystem_SimpleDamage$$HandleMissedAttack` @ `0x18352A470`):
  - On a missed **Signature** weapon shot (`*(param_3 + 10) == 0`) against a single-entity target (`_memberCount <= 0`), there is a **`50%` chance** (`_UNK_1881a839c = 0.5f`) to call `TryFindAlternativeTarget` and deal full hit damage to a nearby target instead. Multi-model squads (`_memberCount > 0`) and DPS weapons do not trigger stray hits.
- **Splash Damage (No Distance Falloff)** (`CombatSystem$$CollectSplashDamage` @ `0x18324D3A0`, `ApplyAreaEffectSplashDamage` @ `0x18324CBF0`):
  - For multi-model squads, splash deals full `SplashDamage * mult` to **every living squad member inside the AoE** (excluding the direct-hit member `param_4`), with **no radial distance falloff**.
  - For non-squad entities (`DamageModelTag` `0` or `9`), splash is applied once (`memberId = -1`).

---

## 3. Positional, Movement, & Conditional Combat Modifiers

- **Shooting Into Melee Penalty** (`WeaponExtensionSystem_SimpleDamage$$HandleDPSWeapon` @ `0x18352B0D0`):
  - If a ranged weapon (`WeaponType` flag `2`) attacks a target that is `SpartaSystem.IsMeleeBound` (`0x1830F0960`) or in melee, damage is multiplied by `GameConfiguration.ShootIntoMeleeFightMultiplier` (`+0x114`, shipped **`0.7`** = -30% DPS).
- **Moving-While-Shooting** (`WeaponExtensionSystem_SimpleDamage$$Attack` @ `0x183529CD0`, `GameConfiguration` `+0x58`, `+0x5C`):
  - If the attacker is flagged as moving in `CombatSystem + 0x58` (bit `2`), damage is multiplied by the weapon's moving damage multiplier (configured via `InfantryMovingDamageModifier` `+0x58`, shipped **`0.7`**; visual accuracy uses `InfantryMovingVisualAccuracyModifier` `+0x5C`, shipped **`0.7`**).
- **Retreat Damage & Speed Modifiers** (`WeaponExtensionSystem_SimpleDamage$$Attack` @ `0x183529CD0`):
  - If `BehaviourSystem.GetActiveOrder(attacker) == 6` (Retreat), weapon damage is multiplied by its `RetreatDamageModifier` ECS stat.
  - Retreating units receive a speed buff `relativeMod = (RetreatSpeed / baseSpeed) - 1.0` (`UnitSystem$$AddRetreatSpeedBuff` @ `0x1832A67A0`).
- **Execution Damage Bonus** (`WeaponExtensionSystem_SimpleDamage$$CalculateExecutionDamageModifier` @ `0x18352ABF0`):
  - When `victim.CurrentHealth <= victim.MaxHealth * ExecutionDamageThresholdModifier`, damage is multiplied by `ExecutionDamageMultiplier`.
- **Charge Melee Range Ramp** (`Unit$$<UpdateStats>g__UpdateMeleeRangeWhileCharging|189_0` @ `0x18317E210`):
  - Charging ramps a unit's melee range from `0` up to `ChargeMeleeRangeIncrease` (`+0x144`, shipped **`4.0`**) over `ChargeMeleeIncreaseTimeIn` (`+0x148`, shipped **`1.0s`**), and decays over `ChargeMeleeIncreaseTimeOut` (`+0x14C`, shipped **`3.0s`**) when not charging (plus `IncreasedMeleeRangeTest` `+0x140`).
- **Target-Tag Damage Efficiency** (`WeaponExtensionSystem_DamageEfficiency$$Attack` @ `0x183522350`, `OutgoingDamageCalculation$$TryGetDamageMultiplier` @ `0x1830E1670`):
  - Weapon damage is multiplied by both the weapon's per-`DamageModelTag` (`+0xB4`, 0..9) efficiency array and any ECS tag-specific damage multiplier stat.
- **Cover Arc** (`CoverDefense` @ `0x1831358C0`):
  - Cover directional protection uses `CoverDefense.DirectionInDegree` (`+0x0`) and `ArcInDegree` (`+0x4`, initialized to **`220.0°`** in `CoverDefense$$CreateDefense`).
- **Stealth / Concealed**:
  - Concealed units receive `STEALTH_INCOMING_DAMAGE_MULTIPLIER_BUFF_IDENTIFIER` (`DamageModel$$GiveConcealedBuff` @ `0x18328B200`) and visual hit accuracy uses `GameConfiguration.StealthUnitsVisualHitAccuracyModifier` (`+0x60`, shipped **`0.7`**).

---

## 4. Buffs, DoTs, & Stat Stacking Rules

### 4.1 Exact Stat Stacking Formula
`KingArt.BattleLib.Public.Stats.Systems.FinalizeValueWithVolatileModifierBurst$$Execute` (`0x1815789E0`) with stat layout from `AccuracyMultiplier`:
```text
Value = (BaseValue + AbsoluteModifier + VolatileAbsoluteModifier)
      * (1.0 + RelativeModifier + VolatileRelativeModifier)
      * (1.0 + MultiplicativeModifier)
      * (1.0 + VolatileMultiplicativeModifier)
```
- **Sign-flip guard**: If `Value` has the opposite sign of `BaseValue`, `Value` is clamped to `0.0`.
- **Bounds**: Clamped to `[minValue, maxValue]` per stat system.
- **Takeaway**: `RelativeModifier`s stack **additively** with each other; `MultiplicativeModifier`s stack **multiplicatively** with `RelativeModifier`s and with `VolatileMultiplicativeModifier`.

### 4.2 Weapon Buffs & Damage Over Time (Refresh vs. Stack)
- **Weapon Buffs** (`WeaponExtensionSystem_BuffActivator$$UpdateBuff` @ `0x1835208A0`, `Attack` @ `0x18351FD90`):
  - Missed attacks (`WeaponModel.State & 0x100 != 0`) **never** apply buff/debuff procs.
  - Re-applying a buff with the same identifier **refreshes its duration** rather than stacking a second instance.
- **Damage Over Time** (`CombatSystem$$AddDamageOverTime` @ `0x18324EC40`):
  - Keyed by `(damageModelId, sourceKey)` in `CombatSystem + 0x70`. Re-applying the same DoT source **overwrites/refreshes** `DamageOverTimeModel` (`DPS / TickRate`, duration ticks, start tick); different DoT sources stack independently.
  - `DamageModel.Invulnerable` (`+0x32`) blocks DoT application.

---

## 5. Vision, Stealth & Reveal-on-Fire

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
- Units don't chase targets into fog of war (`EnableChaseInFow = False`, `+0x99`). Stealth's combat modifiers are in section 3.
- `BattleSlotsVision$$SetObjectVisionStatusInternal` (`0x183511CE0`) caches per-slot object visibility keyed by `Battle.CurrentTick` (`BattleSlotsVision + 0x14`) so redundant same-tick queries at equal or lower visibility level short-circuit immediately.

---

## 6. Mechanics Confirmed Absent Across All Assemblies
Symbol searches across `KingArt.BattleLib.Public.dll`, `Assembly-CSharp.dll`, and `KingArt.GameConfig.Public.dll` found **no** combat math for:
- **Directional / Flanking / Rear Armor** (aside from `CoverDefense`'s 220° directional cover arc).
- **High Ground / Elevation** damage or accuracy modifiers.
- **Morale / Suppression** systems (no `Suppression`, `Morale`, `Pin`, or `Stagger` combat systems exist; `StatusEffectType` contains only ability/DoT/buff states).
- **Random Critical Hits** (replaced by deterministic `ExecutionDamageMultiplier` below HP thresholds).

---

## Verification Log (5-Loop Audit)
- **Loop 1 (VA, offset & PE constant audit)**: Extracted exact IEEE-754 floats directly from `GameAssembly.dll` (`_UNK_1881a8580 = 1.0`, `_UNK_1881a839c = 0.5`, `_UNK_1881a8424 = 0.66667`, `_DAT_1881a8db8 = 5.0`, `_DAT_1881a81a8 = 0.1`, `_DAT_1881a9120 = 4294967295.0`). **Caught & fixed a major bug** in `CombatSystem$$CanHitTarget` (`0x183247B80`): `param_2` is **`targetSize`** (verified in `dump.cs`), NOT weapon range — revealing the exact `distance < 2.5 * targetSize` guaranteed auto-hit threshold!
- **Loop 2 (2nd-order callees)**: Decompiled `DamageModel$$ApplyHitDamage` (`0x183287530`), `ShouldSplitDamageWithManableStructure` (`0x183287420`), `ManableStructureSystem$$GetDamageSplit` (`0x180834290`), `ProcessDamageShielding` (`0x183289050`), `CollectSplashDamage` (`0x18324D3A0`), and `SimpleDamage$$GetDpsPerInteraction` (`0x1832B7430`). Uncovered the full cover/garrison damage-split pipeline (modes 0/1/2 + `CoverEffectivenessMultiplier`), confirmed `ShieldedArea` only blocks ranged hits, and confirmed splash deals full damage per member in radius with no radial falloff.
- **Loop 3 (Shipped data cross-check)**: Cross-checked all `GameConfiguration` offsets against shipped `game_settings.xml` ([game settings](game-settings.md)): verified `DamageReductionPerArmor = 0.08`, `MaxArmor = 10`, `MinimumIncomingDamageRatio = 0.1`, `MeleeSpecialistMeleeDamageTakenMultiplier = 0.7`, `ShootIntoMeleeFightMultiplier = 0.7`, `InfantryMovingDamageModifier = 0.7`, `ChargeMeleeRangeIncrease = 4` (`1s` in / `3s` out), `FallbackGarrison* = 0.5/0.5`, `AttachmentDamageSplitBiasThresholdFactor = 1.2`, `BiasedAttachmentDamageSplit = 0.9`.
- **Loop 4 (Adversarial falsification)**: Searched all assemblies (`Assembly-CSharp.dll`, `KingArt.BattleLib.Public.dll`, `KingArt.GameConfig.Public.dll`) for `Pin|Stagger|Fear|Morale|Suppress|HighGround|Elevation|HeightBonus|RearArmor|Backstab|Flank|CritChance|CriticalHit`. Confirmed zero combat implementations (only UI/map/AI/audio hits).
- **Vision**: verified the boolean arguments of `BeaconSystem$$ProcessSpotlightRequest` (`0x1831620C0`): spotlights use `revealOnlyAttached = true` and do not reveal concealed units.
