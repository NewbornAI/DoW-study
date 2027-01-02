> **This page has moved.** The current version is in dow-STC: [notes/game/game-settings.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/notes/game/game-settings.md). This copy is no longer updated.

# Dawn of War IV: Game Settings

*Selected values from the game's own configuration: combat rules, controls, performance and income.*

## TL;DR

- **The simulation runs at 16 ticks per second.**
- **Each point of armor that isn't penetrated removes 8% of the damage**, up to 10 armor. At least 10% of the damage always gets through.
- **You start with 400 Requisition and 10 Power.** The population limit is 200, or 180 in 6-slot multiplayer.
- **Extra income is taxed in brackets**, up to 66% on Requisition and 50% on Power. Base income is exempt.

Sections 1 to 3 are `GameConfiguration` (`game_settings.xml`, `id="main_game_settings"`). AI difficulty values are in [Skirmish AI](ai.md#2-difficulty-scaling--cheats).

---

## 1. Simulation, Economy & Combat Rules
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

## 2. Controls, Selection & Engagement Ranges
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

## 3. Performance, LOD, VFX, Corpses & Threading Flags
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

## 4. Resources and Income
From `ResourceConfiguration` (`config_dat/`, `id="main_resource_settings"`). How they are applied is in [Map and economy](map-and-economy.md).

- **Defaults**: `Requisition = 400` (`RequisitionBaseIncome = 5.167/s`), `Power = 10` (`PowerBaseIncome = 0.25/s`), `Waaagh = 10`, `Dominion = 20` (`DominionBaseIncome = 100`, `DominionMinIncome = 0.41`, `DominionMaxIncomeValue = 1.0`), `PopulationLimit = 200` (MP: 2–4 slots = `200`, 6 slots = `180`).
- **Requisition Marginal Tax Brackets** (excludes base income): `0–5/s: 0%`, `5–8.333/s: 10%`, `8.333–13.333/s: 33%`, `13.333+/s: 66%`.
- **Power Marginal Tax Brackets** (excludes base income): `0–1.5/s: 0%`, `1.5–1.75/s: 10%`, `1.75–2.0/s: 30%`, `2.0+/s: 50%`.
- **Ork Waaagh Letter Thresholds**: `W: 0–5`, `A: 5–10`, `A: 10–18`, `A: 18–28`, `G: 28–40`, `H: 40–55`, `!: 55–70`.
- **Command Point Rewards**: `+0.06` CP per `1000` recurring damage (`Nec`/`Adm`), plus per-action grants (e.g., `Reinforcing`: SPM `0.018`, AdMech `0.012`, Necron `0.0006`; `KillingEnemyUnit`: SPM `0.03`, Necron/AdMech `0.042`).

---

## Verification Log

- `GameConfiguration` values were read from the shipped `game_settings.xml` and checked against `dump.cs` offsets.
- `ResourceConfiguration` values were read from `config_dat/`. The tax brackets match `BattleSlotResourceTaxHandler$$CalculateTaxes` (`0x183683560`).
