# Dawn of War IV — Adding & Modifying Units (Stats, Abilities & Upgrades)

*How to modify unit health, armor, invulnerability saves, weapon damage tables, recruitment costs, inherited hero abilities, and wargear upgrades — and the runtime pitfalls modders hit when adding or cloning units.*

## TL;DR

- **Skirmish mode overrides base fields.** Editing `_invulnerabilitySave` or `_buildCost` alone does nothing if `_skirmishOverrides` defines a skirmish value; update the matching entry in `_skirmishOverrides._floatOverrides` / `_resourceCostsOverrides` and clear cached totals.
- **Standard infantry use `DamageModelTag.Infantry` (2), not `LightInfantry` (1).** Set efficiency on both indices and clear `_cachedCombinedDamageEfficiency = null`.
- **Cloning a hero leaves hero abilities behind.** Dropping `HeroData` does not remove hero-only abilities (such as `abi_nec_general_hero_reinforcement_lord`). Strip them at runtime via `BattleView.AbilitySystemActor.GetAbilityActor(...)` + `Battle.AbilitySystem.RemoveAbility(...)` once the actor syncs (1 frame after spawn).
- **Do not trust `FillEntityAbilitiesInto` struct fields under IL2CPP.** Its `ValueTuple` marshals `AbilityId` and `AbilityType` as corrupted integers, causing `RemoveAbility` to silently return `false`.
- **Bind custom wargear right before `UpgradeSystem.InitializeUpgradeSlots`.** Startup hooks run before player `BattleSlotId`s exist; prefixing `InitializeUpgradeSlots` works for both purchasable and pre-installed (`PreInstalledUpgradeIdentifier`) upgrades.
- **Balance testing needs zero restarts.** Mutating `UnitData` / `WeaponData` applies to the next spawned unit immediately, and stepping `LocalCommandHandler.Update(1f / 16f, true)` runs arena fights at 10–15× speed.

---

## 1. Unit stats & the `_skirmishOverrides` trap

When adding a cloned unit or rebalancing an existing one, stats live across three objects:

| Stat | Where it lives | Fields |
|---|---|---|
| Armor, Invulnerability Save, Ranged Range | `unit.SimulationData` (`UnitSimulationData`) | `_armor`, `_invulnerabilitySave`, `_rangedCombatRange` |
| Max Health, Movement Speed | `unit.Vehicles[0].Vehicle.SimulationData` | `_maxHealth`, `MotionSpeed` |
| Recruitment Cost & Time | `UnitBuildOptionSimulationData` on the producer building (`bdg_*_production*`) | `_buildCost`, `_buildTime`, `_cachedCombinedBuildCost` |

### Updating skirmish overrides
In skirmish mode, getters such as `UnitSimulationData.InvulnerabilitySave` and `UnitBuildOptionSimulationData.BuildCost` read `_skirmishOverrides` before falling back to the base field:

- **Float overrides (e.g. removing an inherited invulnerability save):**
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
- **Resource cost overrides (changing recruitment cost on a producer building):** Replace `opt._buildCost`, update `opt._skirmishOverrides._resourceCostsOverrides["OVERRIDE_KEY_ResourceCost"]` when present, and set `opt._cachedCombinedBuildCost = null` so both the UI and resource broker recompute the price.

---

## 2. Weapons, `DamageModelTag` & 360° moving fire

Weapons are `WeaponData` components inside `vehicle.UnitySystemData` (`w.WeaponSharedData`, `w.WeaponSharedData.SimulationData`, and per-mount arc limits on `w.SimulationData`):

- **Damage is DPM (damage per minute):** Write both `shared.Damage` and `wsim._damage` (likewise `shared.ArmorPenetration` / `wsim._armorPenetration` and `MaxRange` / `CombatRangeOverride`).
- **`DamageModel.DamageModelTag` enum (indices `0..9`):**
  ```text
  0=None, 1=LightInfantry, 2=Infantry, 3=HeavyInfantry,
  4=LightVehicle, 5=Vehicle, 6=HeavyVehicle,
  7=Monster, 8=Hero, 9=Structure
  ```
- **Common tagging pitfalls:**
  - Regular infantry squads (e.g. Skitarii Vanguards, Intercessors) use **`2=Infantry`**, not `1=LightInfantry`. Apply anti-infantry multipliers to both `1` and `2`, and always clear `wsim._cachedCombinedDamageEfficiency = null`.
  - Fast cavalry/bike squads (e.g. Ork Squighog Riders, tagged `Type_Bike` / `Type_Cavalry`) are not `HeavyInfantry`. To make a unit strong against infantry but weak against cavalry and heavy infantry, lower base DPM and use a `> 1.0` multiplier on `LightInfantry` + `Infantry` while leaving the default at `1.0`.
- **Enabling 360° firing on the move:**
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

## 3. Removing inherited abilities on cloned units

When cloning a hero unit into a standard recruit, dropping `HeroData` does not remove hero-specific abilities (for example, `abi_nec_general_hero_reinforcement_lord`, which heals in combat every few seconds).

### Why `FillEntityAbilitiesInto` fails for removal
`Battle.AbilitySystem.FillEntityAbilitiesInto(entityId, list)` returns `Il2CppSystem.ValueTuple<string, AbilityId, AbilityType, AbstractAbilityState>`. While `Item1` (the identifier string) reads correctly, the struct fields (`AbilityId`, `AbilityType`) marshal as corrupted integers under IL2CPP, so `Battle.AbilitySystem.RemoveAbility(type, id)` silently returns `false`.

### Working runtime strip pattern
1. Queue newly spawned `entityId`s (e.g. from a postfix on `UpgradeSystem.InitializeUpgradeSlots`).
2. Poll in `Update()` until `BattleView.AbilitySystemActor` has synced the entity's actors (usually 1 frame after spawn):
   ```csharp
   AbstractSimulationData<AbstractAbilitySimulationData>.TryGetEntry(abilityId, out var simData);
   var abType = simData != null ? simData.Type : AbilityType.Aid;

   var bv = ServiceLocator.GetService<KingArt.GameLib.Game>()?.BattleView;
   var actor = bv?.AbilitySystemActor?.GetAbilityActor(entityId, abType, abilityId);
   if (actor != null)
       Battle.AbilitySystem.RemoveAbility(abType, actor.AbilityId);
   ```
This removes the ability from both the simulation and the command card without altering the donor hero's shared ability data.

---

## 4. Adding purchasable or pre-installed wargear upgrades

1. **Clone a real purchasable faction upgrade:** Cloning an existing `UpgradeData` + `UpgradeSimulationData` gives valid slot eligibility, cost structures, and UI metadata; then replace its effects and cost.
2. **Bind per-slot right before `UpgradeSystem.InitializeUpgradeSlots`:** Registering an upgrade during plugin load runs before player `BattleSlotId`s exist, leaving `TryGetAvailableUpgradeOptions` empty at spawn. Prefix `UpgradeSystem.InitializeUpgradeSlots` and register the upgrade option for `battleSlotId` whenever `!__instance.TryGetUpgradeOption(battleSlotId, upgradeId, out _)`.
3. **Pre-installed (baked-in) wargear:** To grant the upgrade automatically at spawn, set both:
   - `UpgradeSlotData.PreInstalledUpgradeData = uiUpgrade`
   - `UpgradeSlotSimulationData.PreInstalledUpgradeIdentifier = upgradeId`

---

## 5. Fast zero-restart balance iteration

- **Live retuning:** Updating `UnitData` / `WeaponSharedData` / `WeaponSharedSimulationData` (and clearing cached efficiency/cost fields) takes effect immediately on the next spawned unit — no game restart needed.
- **Prevent AI retreat in duel tests:** Call `Battle.AiSystem.LateDisableAi(slot)` and `Battle.AiSystem.DisableUpdate(slot)` on the opposing slot, and periodically refresh `Battle.OrderSystem.AddAttackTargetOrder(...)` so squads fight to completion.
- **10–15× arena speed:** Step `LocalCommandHandler.Update(1f / 16f, true)` multiple times per frame during a duel (see [automated-matches.md](automated-matches.md)) and compute elapsed time from `(Battle.Instance.CurrentTick - startTick) / 16f`.
