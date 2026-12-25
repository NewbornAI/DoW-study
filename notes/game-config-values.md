# Dawn of War IV — Shipped Config & AI Tuning Values

> Extracted read-only from shipped game data assets (`game_settings.xml`, `config.dat` `ResourceConfiguration`, and Addressables bundles under `<GameDir>/Addressables/Base/`).

## TL;DR

- **`GameConfiguration` (`main_game_settings`)**: `TickRate = 16`, `AIUpdateTickCount = 4`, `MinimumIncomingDamageRatio = 0.1`, `DamageReductionPerArmor = 0.08`, `UnitDeathCostRefundPercentage = 0.5`, `ConstructionSiteRemovedRefundPercentage = 0.5`, `MinMemberHealthFractionAfterReinforce = 0.001`, `EnableReinforceEverywhere = True`, `EnableThreatAwareRetreat = true`, `SelectionDragThresholdPixelsAt1080p = 80`, `SelectionDragMinHoldSeconds = 0.1`.
- **`ResourceConfiguration` (`main_resource_settings`)**: Starting Req `400` (`5.167/s` base), Power `10` (`0.25/s` base), Pop cap `200` (`180` in 6-slot MP), **marginal progressive income tax** up to **66%** on Requisition (`>13.333/s` non-base) and **50%** on Power (`>2.0/s` non-base), Waaagh cap `70`.
- **Skirmish AI Difficulty (`GamePhaseDifficultySettings`)**:
  - **Very Easy / Easy**: `MakeSuicidal = 1`, `UseAutoReinforcement = 0`, `UseAllAutoAbilities = 0`, `MaxOffensiveAttackTasks = 0` (VE) / `1` (E), plus large `HoardResourcesAmount` caps that block spending.
  - **Medium**: `MakeSuicidal = 0`, `UseAutoReinforcement = 0`, `UseAllAutoAbilities = 1`, `MaxOffensiveAttackTasks = 1`, moderate `HoardResourcesAmount`.
  - **Hard**: `MakeSuicidal = 0`, `UseAutoReinforcement = 1`, `UseAllAutoAbilities = 1`, `MaxOffensiveAttackTasks = -1` (unlimited), `HoardResourcesAmount = []`, **no** resource buffs.
  - **Very Hard**: Same tactical flags as Hard, **plus** `IncomeBuffComponentData` cheats: **+50%** in `UltraEarlyGame` (`_start`), then **+85%** Requisition & Power (`Adm`/`Ork`/`Spm`) or **+75%** Dominion (`Necron`) from `EarlyGame` through `EndGame`.

---

## 1. `GameConfiguration` (`game_settings.xml`, `id="main_game_settings"`)

### Simulation, Economy & Combat Rules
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

### Controls, Selection & Engagement Ranges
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

### Performance, LOD, VFX, Corpses & Threading Flags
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

---

## 2. `ResourceConfiguration` (`config_dat/`, `id="main_resource_settings"`)

- **Defaults**: `Requisition = 400` (`RequisitionBaseIncome = 5.167/s`), `Power = 10` (`PowerBaseIncome = 0.25/s`), `Waaagh = 10`, `Dominion = 20` (`DominionBaseIncome = 100`, `DominionMinIncome = 0.41`, `DominionMaxIncomeValue = 1.0`), `PopulationLimit = 200` (MP: 2–4 slots = `200`, 6 slots = `180`).
- **Requisition Marginal Tax Brackets** (excludes base income): `0–5/s: 0%`, `5–8.333/s: 10%`, `8.333–13.333/s: 33%`, `13.333+/s: 66%`.
- **Power Marginal Tax Brackets** (excludes base income): `0–1.5/s: 0%`, `1.5–1.75/s: 10%`, `1.75–2.0/s: 30%`, `2.0+/s: 50%`.
- **Ork Waaagh Letter Thresholds**: `W: 0–5`, `A: 5–10`, `A: 10–18`, `A: 18–28`, `G: 28–40`, `H: 40–55`, `!: 55–70`.
- **Command Point Rewards**: `+0.06` CP per `1000` recurring damage (`Nec`/`Adm`), plus per-action grants (e.g., `Reinforcing`: SPM `0.018`, AdMech `0.012`, Necron `0.0006`; `KillingEnemyUnit`: SPM `0.03`, Necron/AdMech `0.042`).

---

## 3. Skirmish AI Difficulty & Combat Parameters (`e240065bcb5c30b1c5a2c13f429ee677.bundle`)

### Tactical Flags & Hoarding (`GamePhaseDifficultySettings`, `diff_<faction>_<01..07>_default`)
Across all 4 factions (`adm`, `nec`, `ork`, `spm`) and all 7 phases (`01_ultraearly` .. `07_end`):

| Difficulty | `MaxOffensiveAttackTasks` | `UseAutoReinforcement` | `UseAllAutoAbilities` | `MakeSuicidal` | `HoardResourcesAmount` (`0=Req, 1=Pow, 5=Dom`) | `BuffsIdentifier` |
|---|---|---|---|---|---|---|
| **VE** | `0` | `0` | `0` | `1` | Adm `0:600..6000, 1:120..260`; Spm `0:600..5200, 1:200..400`; Ork `0:800..5600, 1:140..300`; Nec `5:125..950` | None |
| **E** | `1` | `0` | `0` | `1` | Adm `0:300..3000, 1:60..150`; Spm `0:300..2600, 1:100..300`; Ork `0:400..2800, 1:70..150`; Nec `5:80..900` | None |
| **M** | `1` | `0` | `1` | `0` | Adm `0:150..1500, 1:30..75`; Spm `0:150..1300, 1:50..150`; Ork `0:200..1400, 1:30..75`; Nec `5:40..525` | None |
| **H** | `-1` | `1` | `1` | `0` | `[]` (none) | None |
| **VH** | `-1` | `1` | `1` | `0` | `[]` (none) | `buffs_<faction>_veryhard_start` (01) / `buffs_<faction>_veryhard` (02–07) |

### `CombatParameters` (`CombatAdvantage`, `MaxCombatAdvantageFactor`, `HillFunctionSteepness`, `InCombatHillFunctionSteepness`)
| Faction | VE | E | M | H | VH |
|---|---|---|---|---|---|
| **Adm** | `1.40, 1.10, 5.0, 3.0` | `1.00–1.10, 1.10, 5.0, 3.0` | `1.20, 1.00, 5.0, 2.0` | `1.20, 1.00, 7.0, 4.0` | `1.20, 1.00, 7.0, 6.0` |
| **Nec** | `1.20, 1.10, 5.0, 2.5` | `0.55, 1.10, 5.0, 2.5` | `1.00–1.10, 1.10, 5.0, 2.0` | `1.00–1.10, 1.40, 5.0, 4.0` | `1.00–1.10, 1.40, 5.0, 6.0` |
| **Ork** | `1.20, 1.00–1.05, 9.0, 7.0` | `0.90–1.00, 1.00–1.05, 9.0, 7.0` | `0.90–1.00, 1.00, 9.0, 2.0` | `0.90–1.00, 1.00–1.05, 9.0, 4.0` | `0.90–1.00, 1.00–1.05, 9.0, 4.0` |
| **Spm** | `1.40, 1.80–2.00, 7.0, 4.0` | `1.00–1.20, 1.80–2.00, 7.0, 4.0` | `1.20, 1.80, 7.0, 4.0` | `1.20, 1.80, 7.0, 6.0–8.0` | `1.20, 1.80, 7.0, 6.0` |

### `GameSituationSetupDefault` (`e240065bcb5c30b1c5a2c13f429ee677.bundle`)
- **BaseAttackDetection**: `MaxThreatRatio = 1.1`, `MinThreatRatio = 0.7`, `DefenseCombatAdvantage = 0.0`.
- **EarlyBaseDefense**: `MaxEarlyGamePhaseIndex = 2`, `CriticalTargetUtility = 2.0`, `DefenseCombatAdvantage = 1.0`.
- **RedAlertBaseDefense**: `MainDefenseUtility = 2.0`, `SecondaryDefenseUtility = 1.0`, `CounterAttackUtility = 0.8`, `InCombatHillFunctionSteepness = 1.1`, `AttackUtility = 1.0`, `AllowConsolidate = 0`, `HealthRatioZeroValue = -2.0`, `HealthRatioMaxValue = -1.0`.
- **ActiveBaseAttack**: `MinArmyRating = 30`, `MinArmyCount = 5`, `StartCombatAdvantage = 1.5`, `StopCombatAdvantage = 1.0`, `StartFocusHqCombatAdvantage = 2.0`, `StopFocusHqCombatAdvantage = 1.334`, `BaseTargetUtility = 4.0`, `MaxCombatAdvantageFactor = 1.0`.

---

## 4. Difficulty Buffs & Auto-Ability Delays

### Skirmish AI Very Hard Income Buffs (`BuffConfigurations/SkirmishAI/*.asset`)
- **Adm / Ork / Spm** (`321cafda...`, `b815e78b...`, `6eb970b2...`):
  - `*_veryhard_start`: `IncomeBuffComponentData` `RelativeModifier = +0.50` on `Requisition (0)` and `Power (1)`.
  - `*_veryhard`: `IncomeBuffComponentData` `RelativeModifier = +0.85` on `Requisition (0)` and `Power (1)`.
- **Necron** (`3487c12c...`):
  - `buffs_necron_veryhard_start`: `IncomeBuffComponentData` `RelativeModifier = +0.50` on `Dominion (5)`.
  - `buffs_necron_veryhard`: `IncomeBuffComponentData` `RelativeModifier = +0.75` on `Dominion (5)`.

### Player Difficulty Buffs (`5de6a6d121a7e45ec663d0eda8464f9f.bundle`)
- `buff_player_difficulty_easy`: Incoming damage `-0.25` (`-25%`), Resource production `+0.25` (`+25%`) on Req/Pow/Dom.
- `buff_player_difficulty_story`: Incoming damage `-0.50` (`-50%`), Resource production `+0.50` (`+50%`) on Req/Pow/Dom.
- `buff_skirmish`: `CommandPointsGrantMultiplier` `RelativeModifier = +0.60`.

### Auto-Ability Delays & Tokens (`1a4c33844698ce8a9be65862141a62a4.bundle`)
- `skirmish_delay_config`: `MaxDelay` by `AbilityTag`: tag `12` (`20s`), tag `3` (`10s`), tag `8` (`10s`), tags `1,2` (`20s`), tags `4,5` (`30s`), tag `6` (`60s`). (`campaign_delay_config` raises tag `12` to `50s`, tag `3` to `20s`, tag `8` to `30s`.)
- `skirmish_token_config`: `TokenCooldown` by `TokenType`: `1` (`5s`), `2..4` (`30s`), `5` (`30s`, `TokenCount=2`), `7` (`0s`), `6` (`60s`).
- `auto_ability_difficulty_config`: `GameDifficulty` `-1`/`-2` disable all auto-ability tags (`Disabled=1`), `0` uses defaults, `1`/`2` zero out `MaxDelayMultiplier` and `ReinforceTokenCooldownMultiplier` for tags `3, 8, 12`.

---

## Verification Log (5-Loop Audit)
- **Loops 1–2**: Re-verified all `GameConfiguration` XML values against `dump.cs` offsets and confirmed all 28 `diff_*` `GamePhaseDifficultySettings` objects in `e240065bcb5c30b1c5a2c13f429ee677.bundle`.
- **Loop 3 (Shipped Data Addition)**: Located and extracted `ResourceConfiguration` (`id="main_resource_settings"`) from `config_dat/`, adding exact starting resources, base incomes, MP 6-slot pop cap (`180`), progressive Requisition/Power tax brackets, Waaagh letter thresholds (`0..70`), and Command Point rewards.
- **Loops 4–5**: Cross-checked `ResourceConfiguration` tax brackets against decompiled `BattleSlotResourceTaxHandler$$CalculateTaxes` (`0x183683560`) and confirmed marginal bracket calculation.
