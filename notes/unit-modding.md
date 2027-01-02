> **This page has moved.** The current version is in dow-STC: [notes/game/unit-modding.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/notes/game/unit-modding.md). This copy is no longer updated.

# Dawn of War IV — Modifying Units: Stats, Weapons, Abilities & Upgrades

*How to change what a unit can do, on a stock unit or on your own copy of one, and why some changes seem to do nothing.*

## TL;DR

- **Most stats have two values: a normal one and a skirmish one.** In skirmish, the second one wins. If your change does nothing, this is the first thing to check.
- **Damage multipliers against a type of target need a switch.** The weapon must have the `DamageEfficiency` flag, or its whole table is ignored.
- **A unit's type for damage is its `Tag`.** Most squads and several heroes are `Infantry`. Terminators, bikes and many heroes are `HeavyInfantry`. No unit uses the `LightInfantry`, `LightVehicle` or `HeavyVehicle` types.
- **Changes apply to units that spawn afterwards.** Units already on the field keep their old health, armor and weapon damage.
- **You can tune without restarting.** Change the numbers in a running battle, spawn a new unit and compare.
- **A new ability needs its own button and texts.** Without them it works, but players can't use it.
- **Removing an ability takes the right ID.** The obvious method for listing abilities returns wrong IDs from a mod. Another one works.
- **These changes affect the simulation.** In multiplayer, every player would need exactly the same ones.

The stat, damage and ability sections were tested in the game on stock units, and the one on new units with a small mod. The [verification log](#verification-log) says what was tested and what wasn't.

## 1. Where the numbers are

Each kind of data exists twice. The *authoring* object (`UnitData`) is what Unity loads, and the *simulation* object (`UnitData.SimulationData`) is what the battle reads. When the game loads, it copies the first into the second. **A mod that changes a running game should write to the simulation object.**

| To change | Object | Field |
|---|---|---|
| Armor, invulnerability save | `UnitData.SimulationData` | `_armor`, `_invulnerabilitySave` |
| Health of a vehicle, monster or most heroes | `UnitData.Vehicles[].Vehicle.SimulationData` | `_maxHealth` |
| Health of infantry, **per model** | `UnitData.Models[].Model.SimulationData` | `_maxHealth` |
| Speed of a vehicle | `UnitData.Vehicles[].Vehicle.SimulationData` | `MotionSpeed` |
| Damage, penetration, range | `WeaponData.WeaponSharedData.SimulationData` | `_damage`, `_armorPenetration`, `_maxRange` |
| How far a weapon can turn | `WeaponData.SimulationData` | `AimLeftAngle`, `AimRightAngle` |
| Cost and build time | `UnitBuildOptionSimulationData`, on the **building** that makes the unit | `_buildCost`, `_buildTime` |

Look a unit up by its ID, then find its weapons in the `UnitySystemData` lists of the unit, its vehicles and its models:

```csharp
AbstractScriptableData<UnitData>.TryGetData("unit_nec_immortal_gaussblaster_default", out var unit);

foreach (var m in unit.Models)
{
    var parts = m.Model.UnitySystemData;
    for (int i = 0; i < parts.Count; i++)
        if (parts[i]?.TryCast<WeaponData>() is { } weapon)
            Log.LogInfo($"{weapon.Name}: {weapon.WeaponSharedData.SimulationData.Damage}");
}
```

- **Weapon data can be shared.** If two units use the same `WeaponSharedData`, you change both. Give your unit its own copy if you don't want that.
- **A unit can have several versions of a weapon.** Immortals have one Gauss Blaster for standing still and a weaker one for moving. Change both.

## 2. Skirmish values win

Next to the normal fields, most of these objects have a set of skirmish values, `_skirmishOverrides`. In skirmish, the game looks there first and uses the normal field only if it finds nothing.

The Immortals' Gauss Blaster shows why this matters. Its `_damage` field says 450, but in skirmish it does 600. Setting `_damage` to anything else changes nothing.

**To be safe, set both:**

```csharp
sim._damage = 700f;
sim._skirmishOverrides?.SetFloatOverride("OVERRIDE_KEY_Damage", 700f);
```

| Key | Type | On |
|---|---|---|
| `OVERRIDE_KEY_Armor` | whole number | Unit |
| `OVERRIDE_KEY_InvulnerabilitySave` | decimal | Unit |
| `OVERRIDE_KEY_Health` | whole number | Vehicle or infantry model |
| `OVERRIDE_KEY_Damage`, `OVERRIDE_KEY_MaxRange` | decimal | Weapon |
| `OVERRIDE_KEY_DamageEfficiencies` | list of decimals | Weapon |
| `OVERRIDE_KEY_Duration` | decimal | Build option (time) |
| `OVERRIDE_KEY_ResourceCost` | costs | Build option |

- **Use the matching method**: `SetIntOverride`, `SetFloatOverride`, `SetFloatListOverride` or `SetResourceCostsOverride`. A whole number stored as a decimal won't be found.
- **To see the value really in use**, read the property without the underscore, such as `sim.Damage` or `sim.Armor`.
- **This is common.** Of 474 weapons, 124 have a skirmish damage value, and for 42 it differs from the normal one. Of 428 units, 128 have a skirmish armor value.

### Stored totals

Costs and damage multipliers are lists, and the game remembers the result of combining the normal and skirmish ones. Clear that memory after a change, or the old numbers stay:

```csharp
option._buildCost = newCost;
option._cachedCombinedBuildCost = null;
```

The other two are `_cachedCombinedDamageEfficiency` on weapons and `_cachedCombinedUpgradeCosts` on upgrades.

## 3. Damage

### Per minute or per attack

`DamagePerMinute` on the weapon says how to read `_damage`:

- **On** (286 of 474 weapons): damage per minute, for **each model**. The target loses a little health on every simulation tick, 16 times a second. The visible shots are only for show.
- **Off** (188 weapons): not per minute. These weapons deal their damage with each attack, and some get part of it from a projectile, a blast or another effect with numbers of its own.

Armor reduces the result: see [Combat and hidden bonuses](hidden-bonuses.md). For example, five Immortals at 600 each make 3,000 per minute. Against a Redemptor Dreadnought with 8 armor, we measured 2,520.

### What type is the target?

Every unit has one `Tag`, which decides which damage multiplier applies to it:

| Number | Tag | Used by |
|---|---|---|
| 0 | `None` | — |
| 1 | `LightInfantry` | No unit |
| 2 | `Infantry` | Most squads, including Intercessors, Skitarii, Ork Boyz, Immortals and Lychguard, and some heroes, such as the Chronomancer |
| 3 | `HeavyInfantry` | Terminators, Eradicators, Outriders, Meganobz, Squighog Boyz, Deffkoptas, Wraiths, and many heroes, such as the Skorpekh Lord and the Warboss |
| 4 | `LightVehicle` | No unit |
| 5 | `Vehicle` | Tanks, walkers and Dreadnoughts |
| 6 | `HeavyVehicle` | No unit |
| 7 | `Monster` | The Void Dragon |
| 8 | `Hero` | Only Lion El'Jonson |
| 9 | `Structure` | Buildings and drop pods |

- **Don't guess from the name or the body.** Bikes, cavalry and Deffkoptas are `HeavyInfantry`, and "hero" units almost never have the `Hero` tag.
- **You can change it.** The tag is in the unit's `CombatSimulationData`, one of the entries in `UnitData.SimulationData.SystemData`. A new tag applies to the next spawn.
- **To check a unit on the field**, use `Battle.CombatSystem.GetTag(unit.DamageModelId)`. Don't rely on `DetermineDamageModelTag()`: it calls the Skorpekh Lord a `Vehicle`, while the battle treats it as `HeavyInfantry`.

### Change a multiplier

`_damageEfficiency` is a list of ten multipliers, one for each tag. To halve a weapon's damage against vehicles:

```csharp
sim._damageEfficiency[(int)DamageModel.DamageModelTag.Vehicle] = 0.5f;
sim._cachedCombinedDamageEfficiency = null;
sim.Extensions |= WeaponExtensionType.DamageEfficiency;     // without this, nothing happens
```

**The last line is easy to miss.** A weapon is built from parts listed in `Extensions`, and the multipliers are one of them. Without the flag, the list still reads back with your numbers, but the battle never uses it:

| Immortals against a Redemptor Dreadnought | Damage per minute |
|---|---|
| Unchanged | 2,520 |
| Vehicle multiplier 0.5, no flag | 2,520 |
| Vehicle multiplier 0.5, with the flag | 1,260 |

Even the stock game has 11 weapons with multipliers but no flag.

If the weapon has a skirmish list (`OVERRIDE_KEY_DamageEfficiencies`, on 9 weapons), change that one too. Projectiles, blasts and explosions have separate multipliers of their own.

### Fire in every direction while moving

A unit normally has to stop or turn for some of its weapons. These settings remove that limit:

```csharp
sim.EnablingState |= CombatState.Standing | CombatState.Moving;   // may fire in both states
sim.MovingDamageReduction = false;                                // no penalty for moving
sim.CustomMovingModifiers = false;
sim.MovingDamageModifier = 1f;
sim.AttackConeAngle = 360f;
sim.RotateWhileShooting = true;
weapon.SimulationData.AimLeftAngle = 180f;
weapon.SimulationData.AimRightAngle = 180f;
```

`sim` is the shared weapon data, and the last two lines belong to this unit's own mount. If the weapon still turns too slowly, raise `sim.AimSpeed`.

- **Most weapons can already fire while moving.** Of 474, 419 have the `Moving` state. Check before you change it.
- **The model won't follow by itself.** Its aim poses cover the old arc, so the unit may shoot sideways while looking ahead. [Animation](animation.md#aiming-that-the-game-already-does) explains how to turn the torso.

## 4. Cost and build time

These are stored on the building that produces the unit, not on the unit:

```csharp
AbstractSimulationData<StructureSimulationData>.TryGetEntry("bdg_nec_production2_s1", out var building);
for (int i = 0; i < building.SystemData.Count; i++)
{
    var option = building.SystemData[i]?.TryCast<UnitBuildOptionSimulationData>();
    if (option == null || option.UnitIdentifier != "unit_nec_scarabs_standard_default") continue;

    option._buildCost = newCost;                 // a new ResourceCost array
    option._skirmishOverrides?.SetResourceCostsOverride("OVERRIDE_KEY_ResourceCost", newCost);
    option._cachedCombinedBuildCost = null;      // without this, the old price stays
}
```

If several buildings can make the unit, or a building has several stages, change each one.

## 5. Removing an ability

A copy of a unit keeps its abilities. This matters most when you turn a hero into a normal unit: removing its `HeroData` doesn't remove its hero abilities.

An ability can come from two places:

- **The unit's own data**, as an `AbilityLinkSimulationData` entry in `SystemData`. Remove the entry before the unit spawns.
- **Somewhere else, when the unit spawns.** The Skorpekh Lord's `abi_nec_general_hero_reinforcement_lord` is one: we found no entry for it in the unit's or the vehicle's `SystemData`, and it still appeared. Remove these from each unit after it spawns.

For the second case, list the unit's abilities, then get the real ID from the ability's *actor*:

```csharp
AbstractSimulationData<AbstractAbilitySimulationData>.TryGetEntry(abilityName, out var data);
var view  = ServiceLocator.GetService<KingArt.GameLib.Game>()?.BattleView;
var actor = view?.AbilitySystemActor?.GetAbilityActor(entityId, data.Type, abilityName);
if (actor != null)
    Battle.AbilitySystem.RemoveAbility(data.Type, actor.AbilityId);
```

- **Wait for the actor.** It appears shortly after the spawn, usually one frame later. Try again until it isn't `null`.
- **Don't use the IDs from `FillEntityAbilitiesInto`.** The names in its list are right, but from a mod every ID and type comes back as the same wrong number. `RemoveAbility` then returns `false` and nothing else tells you why.
- **It only affects that one unit.** The original hero keeps the ability.

## 6. Adding an upgrade

This part comes from one working mod, not from tests of our own on stock units.

1. **Copy an upgrade that players can already buy**, both its `UpgradeData` and `UpgradeSimulationData`. A new, empty one has too many missing pieces. Then replace its effects, name, icon and cost.
2. **Clear what the copy inherited**: give it a new, empty `SkirmishOverrideCollection`, and set `_cachedCombinedUpgradeCosts` to `null`. Otherwise it keeps the original's price.
3. **Add it to a slot of your unit**, in both `UpgradeSlotData` and `UpgradeSlotSimulationData`.
4. **Register it for each player, once the battle exists.** Players don't exist yet when a plugin loads, so an upgrade registered then is never offered. A Harmony prefix on `UpgradeSystem$$InitializeUpgradeSlots` (`0x18335AED0`) runs at the right time. Check with `TryGetUpgradeOption`, and register the upgrade if it's missing.

To give the upgrade to every new unit for free, also name it as pre-installed: `PreInstalledUpgradeData` on the first slot object, and `PreInstalledUpgradeIdentifier` on the second. It still has to be registered.

## 7. A new unit, and a button that calls it in

Tested as one mod: each commander gets an ability that calls in a unit of its own. All names below are from that mod.

### Copy the unit

Copy the `UnitData` with `UnityEngine.Object.Instantiate`, set a new `name` and `_identifier`, change it, then call `Register()`. Do the same, before the unit, for every part you want to change:

1. `WeaponSharedData` of each weapon
2. `ModelData` in `Models`, `VehicleData` in `Vehicles`
3. `UnitData`

A part you don't copy is still shared with the stock unit. With all of them copied, fights between the stock units were identical with and without the mod.

Wait until the game's data is there: a small `MonoBehaviour` that checks `UnitData.DataByName` in `Update` is enough.

### Copy an ability that spawns a unit

`abi_nec_skorpekhlduniq_spawn_skorpekh` works as a start for every faction. It is a `MultiStepAbilityData`: copy it like a unit, and look in `Steps[].Actions` for the `SpawnUnitActionConfigData`. Set your unit there (`UnitData`), and after `Register()` also in the simulation data (`SpawnUnitActionConfigSimulationData.UnitIdentifier`). Replace `ExecutionConditions` with an empty list, or you keep the original's.

Then give it to a unit, in both lists:

```csharp
unit.UnitySystemData.Add(new AbilityLinkData { Ability = ability });
unit.SimulationData.SystemData.Add(new AbilityLinkSimulationData { SimulationAbility = ability.GetSimulationData() });
```

### Give it a button

**An ability without a button works in the test bench and for other code, but a player can't use it.** The buttons are a separate list, in the unit's `UIEntityData`. Look for that in the `UnitySystemData` of the unit, or else of its vehicle:

```csharp
var order = new ExecuteAbilityOrder { Ability = ability, Icon = ability.Icon };
order.SimulationData = new ExecuteAbilityOrderSimulationData { SimulationAbilityData = ability.GetSimulationData() };
order.Register();
ui.GridElementsNew[slot].Orders.Add(order);      // a slot whose Orders are empty; create the list if it is null
```

On all commanders we looked at, slot 4 was free (they count from 0).

The copied ability keeps its original's picture, here a Necron one. For another faction, set a fitting `Icon` from one of its own abilities.

### Give it a name

The game builds the text keys from the ID, so register your texts under exactly these:

| For | Keys |
|---|---|
| A unit | `ID_name`, `ID_description`, `ID_role` |
| An ability | `tooltip_ID_title`, `tooltip_ID_content` |

A copy has a new ID, so it has no texts until you add them. The override fields (`LocaKeyNameOverride`, `ToolTipLocaKeyNameOverride`) replace only the `ID` part: the rest is still added around it. Leave them empty.

The texts are in `_baseTable` of the `LocalizationTextManager`, which is `_textManager` of the `LocalizationService`. Add a `LocalizedTextData` for each key. This covers the language in use at that moment; we didn't test changing it.

### Which commander a player has

The player picks the commander before the match, and the choice is in `BattleSlot.ChosenHeroIdentifiers`. An ability on the commander needs nothing more. To sell a unit from a building instead, add a build option ([section 4](#4-cost-and-build-time)); we haven't tested that.

## 8. Testing without restarting

A restart takes about two minutes, but almost everything here can be changed during a battle:

| Change | Applies to |
|---|---|
| Armor, health, tag | Units spawned afterwards |
| Weapon damage and multipliers | Units spawned afterwards |
| Firing arc, as shown by the aim animation | Units on the field too |
| Cost | At once, when the stored total is cleared |

**To measure a change properly:**

1. **Fight far from both bases.** Turrets join in, and they ruined our first measurements.
2. **Give the target far too much health**, with the `Health` key, so that it survives the whole test.
3. **Stop the enemy AI from interfering**, with `Battle.AiSystem.LateDisableAi(slot)` and `Battle.AiSystem.DisableUpdate(slot)`. Otherwise it may pull its units back.
4. **Order the attack** with `Battle.OrderSystem.AddAttackTargetOrder`.
5. **Compare health over time.** Read it with `Battle.CombatSystem.GetCurrentHealth`, and count time in ticks: `Battle.Instance.CurrentTick / 16f` is in seconds.
6. **Spawn a new attacker after each change.** The old one still has the old numbers.

Prefer a unit with only ranged weapons. Units that can also fight in close combat walk up to the target, and the numbers jump.

The [test bench](../test-bench) does steps 1, 3, 4 and 5 for you: it places the units, gives the orders and logs their health, many times faster than real time. It doesn't look at the interface: a unit or ability that passes there can still lack its button or its name.

## 9. When a change does nothing

| What you see | Likely cause |
|---|---|
| The field has your value, the unit doesn't | A skirmish value wins. See [section 2](#2-skirmish-values-win) |
| Health or armor unchanged on the field | The unit spawned before the change |
| A multiplier reads back right, but damage is the same | Missing `DamageEfficiency` flag, or the wrong tag |
| Price unchanged | Stored total not cleared, or another building sells the unit |
| Damage changes only while standing still | A second weapon entry is used for moving |
| `RemoveAbility` returns `false` | Wrong ID from `FillEntityAbilitiesInto` |
| Your upgrade is never offered | Registered before the battle existed |
| Another unit changed too | Shared weapon data |
| Your ability works in the test bench, but has no button | It isn't in `GridElementsNew`. See [section 7](#give-it-a-button) |
| A name shows as a key | The text is under another key. See [section 7](#give-it-a-name) |

## Sources

- **The game's code**, for build `27447005`: the classes, methods and addresses named here.
- **Hexmark Destroyer**, a custom unit by another modder that we tuned, for the upgrade section and for firing in every direction.
- **The game's own data**, read from a running skirmish: the counts of units and weapons, and the table of tags. The counts include unreleased, campaign and test variants.

## Verification Log

- **Checked in the decompiled code**: the lookups that prefer skirmish values, such as `UnitSimulationData$$get_Armor` (`0x1832C21C0`), `WeaponSharedSimulationData$$get_Damage` (`0x1832C66D0`) and `UnitBuildOptionSimulationData$$get_BuildCost` (`0x1832C6530`); the key names; the stored totals; `CombatSystem$$AddWeapon` (`0x1832618B0`) adding a part only if its flag is set; and `WeaponExtensionSystem_DamageEfficiency$$Attack` (`0x183522350`) choosing the multiplier by tag.
- **Tested in-game on 2026-12-28**, build `27447005`, offline skirmish, through Proton on Linux, with stock units:
  - Armor on a Triarch Stalker: changing the field alone did nothing, and changing the skirmish value worked on the next spawn. Its health has no skirmish value, so there the field alone worked, until we added one.
  - Weapon damage raised from 600 to 3,000 on Immortals: no change for the squad on the field, and exactly five times the damage for the next one.
  - The three rows of the multiplier table, each measured over at least six seconds.
  - The stored cost of Scarabs, before and after clearing it. We read the value back, but didn't buy a unit.
  - A Skorpekh Lord spawned with the tag changed to `Hero`.
  - Listing the Skorpekh Lord's abilities, looking for one in its data, and removing it with the actor's ID.
- **Tested in-game on 2027-01-02**, same build, offline, with a mod that gives commanders a unit to call in:
  - All 13 skirmish commanders of the four factions called in the new unit, with its changed health.
  - Two fights between the stock units it was copied from: the same checksums with and without the mod.
  - The button, on a Chaplain and a Skorpekh Lord: missing without the entry in `GridElementsNew`, there with it, and pressing it from code brought the unit.
  - The text keys, by looking them up in the game's table: the stock keys are found, and with an override the game asks for a key with the rest added around it. We didn't look at the result on screen.
  - An agent that had only a player's one-sentence idea, these notes and dow-STC's guides built such a mod again: units, buttons and texts passed the same checks.
- **Seen working in the Hexmark mod, not tested separately**: firing in every direction while moving, and the upgrade section.
- **Not tested**: another icon on a copied ability, selling a new unit from a building, build time, range and penetration changes, abilities removed from the unit's own data, weapons that aren't per minute, campaign, and multiplayer.
- **Corrected**: an earlier version said that all weapon damage is per minute, that only the save and the cost have skirmish values, and that Squighog Boyz aren't `HeavyInfantry`. It also left out the flag that multipliers need.
