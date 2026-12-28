# Dawn of War IV — Modifying Unit Stats, Abilities & Upgrades

*How to tune unit health, armor, invulnerability saves, weapon damage tables, recruitment costs, inherited hero abilities, and wargear upgrades in a mod — and the runtime pitfalls to watch out for.*

## TL;DR

- **Skirmish mode overrides base fields.** Setting `sim._invulnerabilitySave = 0f` or `opt._buildCost` alone does nothing if `_skirmishOverrides` contains a skirmish value; update the matching entry in `_skirmishOverrides._floatOverrides` / `_resourceCostsOverrides` and clear cached totals.
- **Regular infantry use `DamageModelTag.Infantry` (2), not `LightInfantry` (1).** Always set efficiency on both indices and clear `_cachedCombinedDamageEfficiency = null`.
- **Cloning a hero leaves hero abilities behind.** Dropping `HeroData` does not remove `abi_nec_general_hero_reinforcement_lord` (which heals ~8% HP every 5 s in combat). Strip it via `BattleView.AbilitySystemActor.GetAbilityActor(...)` + `Battle.AbilitySystem.RemoveAbility(...)` once the actor syncs (1 frame after spawn).
- **Avoid `FillEntityAbilitiesInto` for `AbilityId` / `AbilityType`.** Under IL2CPP, its `ValueTuple` struct fields marshal as garbage values and `RemoveAbility` silently returns `false`.
- **Bind custom wargear upgrades right before `UpgradeSystem.InitializeUpgradeSlots`.** Startup hooks run before player battle slots exist; binding in a prefix ensures `UpgradeSystem` sees the option for both purchasable and pre-installed (`PreInstalledUpgradeIdentifier`) upgrades.
- **Zero-restart balance tuning works live.** Re-applying `UnitData` / `WeaponData` changes before spawning new units takes effect immediately, and stepping `LocalCommandHandler.Update(1f / 16f, true)` runs arena duels at 10–15× speed.

---

## 1. Unit stats & the `_skirmishOverrides` trap

Unit stats are split across two simulation objects on a `UnitData` asset:

| Stat | Where it lives | Notes |
|---|---|---|
| Armor, Invulnerability Save, Ranged Combat Range | `unit.SimulationData` (`UnitSimulationData`) | `_armor`, `_invulnerabilitySave`, `_rangedCombatRange` |
| Max Health, Movement Speed | `unit.Vehicles[0].Vehicle.SimulationData` | `_maxHealth`, `MotionSpeed` |
| Recruitment Cost & Time | `UnitBuildOptionSimulationData` on the producer building (`bdg_*_production*`) | `_buildCost`, `_buildTime`, `_cachedCombinedBuildCost` |

### Why edits to base fields can silently fail in skirmish
In skirmish mode, getters such as `UnitSimulationData.InvulnerabilitySave` and `UnitBuildOptionSimulationData.BuildCost` consult `_skirmishOverrides` first:

- **Invulnerability save:** Zero both the base field and any matching skirmish float override:
  ```csharp
  sim._invulnerabilitySave = 0f;
  var floats = sim._skirmishOverrides?._floatOverrides;
  if (floats != null)
  {
      foreach (var key in floats.Keys.ToList())
          if (key != null && key.Contains("Invulnerability", StringComparison.OrdinalIgnoreCase))
              floats[key] = 0f;
  }
  ```
- **Recruitment cost:** Replace `_buildCost`, update `_skirmishOverrides._resourceCostsOverrides["OVERRIDE_KEY_ResourceCost"]` if present, and clear `_cachedCombinedBuildCost = null` so the UI and resource broker recompute the new price.

---

## 2. Weapon DPS, AP, `DamageModelTag` & 360° moving fire

Weapon stats live on `WeaponData` components inside `vehicle.UnitySystemData` (`w.WeaponSharedData` and `w.WeaponSharedData.SimulationData`, plus per-mount arcs on `w.SimulationData`):

- **Damage is DPM (damage per minute):** `3000f` = 50 base DPS, `6000f` = 100 base DPS. Write both `shared.Damage` and `wsim._damage` (and likewise `shared.ArmorPenetration` / `wsim._armorPenetration`).
- **Exact `DamageModel.DamageModelTag` enum (indices `0..9`):**
  ```text
  0=None, 1=LightInfantry, 2=Infantry, 3=HeavyInfantry,
  4=LightVehicle, 5=Vehicle, 6=HeavyVehicle,
  7=Monster, 8=Hero, 9=Structure
  ```
- **Infantry vs LightInfantry pitfall:** Most light infantry squads (e.g. Skitarii Vanguards, Intercessors) carry **`2=Infantry`** rather than `1=LightInfantry`. If you lower base DPS and set a `×2.0` bonus only on `LightInfantry`, those squads take half the intended damage. Set both `LightInfantry` and `Infantry`, then set `wsim._cachedCombinedDamageEfficiency = null`.
- **Cavalry / Bikes vs Heavy Infantry:** Units like Ork Squighog Riders (`Type_Bike`, `Type_Cavalry`, Armor 2) are not tagged `HeavyInfantry`. Using a lower base DPS (e.g. 50) with `×2.0` vs `LightInfantry`/`Infantry`, `×1.0` vs `HeavyInfantry`/default (cavalry), and `×0.5` vs `Vehicle`/`Structure` cleanly separates anti-infantry weapons from anti-cavalry/anti-heavy roles.
- **360° fire on the move:**
  ```csharp
  wsim.EnablingState |= CombatState.Standing | CombatState.Moving;
  wsim.MovingDamageReduction = false;
  wsim.CustomMovingModifiers = false;
  wsim.MovingDamageModifier = 1f;
  mountSim.AimLeftAngle = 180f;
  mountSim.AimRightAngle = 180f;
  wsim.AttackConeAngle = 360f;
  wsim.RotateWhileShooting = true;
  wsim.AimSpeed = Math.Max(wsim.AimSpeed, 720f);
  ```

---

## 3. Stripping inherited hero abilities

When a non-hero unit is cloned from a hero template (such as Necron Skorpekh Lord `unit_nec_skorpekhlduniq_default`), dropping `HeroData` alone does **not** remove hero abilities such as `abi_nec_general_hero_reinforcement_lord` (which auto-casts in combat to heal ~8% max HP every 5 seconds).

### The IL2CPP `ValueTuple` pitfall
`Battle.AbilitySystem.FillEntityAbilitiesInto(entityId, list)` returns `Il2CppSystem.ValueTuple<string, AbilityId, AbilityType, AbstractAbilityState>`. The ability identifier string (`Item1`) reads cleanly, but the struct fields (`AbilityId`, `AbilityType`) can marshal as corrupted integers under IL2CPP, causing `Battle.AbilitySystem.RemoveAbility(type, id)` to silently return `false`.

### Working runtime strip pattern
1. Queue the newly spawned `entityId` (for example from a postfix on `UpgradeSystem.InitializeUpgradeSlots`).
2. On subsequent `Update()` frames (typically succeeds 1 frame after spawn once `BattleView` syncs the entity's actors):
   ```csharp
   AbstractSimulationData<AbstractAbilitySimulationData>.TryGetEntry(
       "abi_nec_general_hero_reinforcement_lord", out var simData);
   var abType = simData != null ? simData.Type : AbilityType.Aid;

   var bv = ServiceLocator.GetService<KingArt.GameLib.Game>()?.BattleView;
   var actor = bv?.AbilitySystemActor?.GetAbilityActor(entityId, abType, "abi_nec_general_hero_reinforcement_lord");
   if (actor != null)
   {
       bool removed = Battle.AbilitySystem.RemoveAbility(abType, actor.AbilityId);
       // true -> ability is removed from simulation and command card
   }
   ```
This works in both skirmishes and custom arena tests without modifying the shared donor hero ability.

---

## 4. Custom wargear upgrades (purchasable or pre-installed)

1. **Clone a working donor upgrade:** Clone an existing purchasable faction `UpgradeData` + `UpgradeSimulationData` (e.g. a Destroyer wargear upgrade) so slot eligibility, cost arrays, and UI hooks are valid, then swap its effects (such as `ConcealedRangeBuffComponentData` / `InvisibleRangeBuffComponentData`) and resource cost.
2. **Bind per-slot right before `UpgradeSystem.InitializeUpgradeSlots`:** Startup hooks execute before player `BattleSlotId`s exist, leaving `TryGetAvailableUpgradeOptions` empty (`0` options). Prefixing `UpgradeSystem.InitializeUpgradeSlots` and registering the upgrade option for `battleSlotId` when `!__instance.TryGetUpgradeOption(battleSlotId, upgradeId, out _)` ensures it is always available on spawn.
3. **Pre-installed (baked-in) wargear:** To make the upgrade active from spawn without a manual purchase, set both:
   - `UpgradeSlotData.PreInstalledUpgradeData = uiUpgrade`
   - `UpgradeSlotSimulationData.PreInstalledUpgradeIdentifier = upgradeId`

---

## 5. Fast zero-restart balance testing

- **Live retuning:** Mutating `UnitData` / `WeaponSharedData` / `WeaponSharedSimulationData` (and clearing `_cachedCombinedDamageEfficiency = null`) applies immediately to the next spawned unit — no game restart needed between stat iterations.
- **Stop enemy squads from retreating:** Disable the opponent's AI controller (`Battle.AiSystem.LateDisableAi(slot)` and `Battle.AiSystem.DisableUpdate(slot)`) and periodically refresh `Battle.OrderSystem.AddAttackTargetOrder(...)` so squads fight to completion instead of running out of range.
- **Run duels at 10–15× speed:** Call `LocalCommandHandler.Update(1f / 16f, true)` N times per frame during combat (see [automated-matches.md](automated-matches.md)) and measure elapsed fight time from `(Battle.Instance.CurrentTick - startTick) / 16f` so logs stay identical to 1× real time.
