> **This page has moved.** The current version is in dow-STC: [mod-designs/ai.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/mod-designs/ai.md). This copy is no longer updated.

# Better Skirmish AI

*Places where a mod could make the AI play better, and what to change there.*

**Status:** ideas only, nothing is built. Method signatures were checked against the game's `KingArt.BattleLib.Public.dll`.

**Background:** [how the AI works](../notes/ai.md), especially its [weak spots](../notes/ai.md#6-weak-spots), and [multiplayer, lobbies and modding safety](../notes/multiplayer-and-lobbies.md).

## Summary

- The best hooks are in `KingArt.BattleLib.Public.dll`: `PurchaseScheduler`, `PurchaseLord`, `UtilityCalculator`, `TacticalPlanner`, `AttackTargetDistribution` and `AttackAssignment`.
- Each can be limited to one `BattleSlotId`, so a changed AI can play against the original in the same match.
- Changes stay deterministic if they only use simulation state and `Blackboard.Random` (`Vectrics.Core.SRandom` at `+0x168`).

## Hook Points

### Tier 1 — Data-Only Tweaks (Lockstep-Safe)
- **`DifficultySettings`** (`KingArt.BattleLib.AI.DifficultySettings` / `GamePhaseSimulationData + 0xF0`): Tune `CombatParameters` (`+0x10`) and `MaxOffensiveAttackTasks` (`+0x3C`); for Medium and below, zero `BlockedResourcesAmount` (`+0x30`) and enable `UseAutoReinforcement` (`+0x38`) / `UseAllAutoAbilities` (`+0x39`).
- **`UnitSettingsSimulationData`**: Set `FightToDeath = false` on high-value squads so `CombatRetreatTaskForce$$Validate` (`0x183648550`) allows retreating them.

### Tier 2 — Harmony Scorer & Economy Hooks (A/B Testable per `BattleSlotId`)
Verified signatures in `KingArt.BattleLib.Public.dll` (branch on `BattleSlotId` for `Bot A vs Bot B`):
1. **Unthrottle Purchasing**: Postfix `PurchaseScheduler.ExecuteBestPurchase(IPurchaseAgent agent)` (`0x183676DA0`) -> set `_nextPurchaseCooldown` (`+0x70`) to `1` or `0` instead of `10`.
2. **Reactive Counter-Building**: Postfix `PurchaseLord.CollectCompositionOptions(List<CompositionSet> compWhitelist, CompositionTier lastTier, CompositionTier maxTier, List<CompositionOption> result)` (`0x183673B50`) -> re-weight `result` using enemy unit armor/tag ratios from `UnitSystem`.
3. **Focus-Fire Instead of Spreading**: Prefix/Postfix `AttackTargetDistribution.TryGetRedistributedAttackTarget(int attackerEntityId, List<int> targetEntityIds, Dictionary<int, List<int>> distributedAttackersPerTarget, ref int newAttackTarget)` (`0x1834DCC90`) -> pick lowest-HP (or best armor-counter) target in range instead of `0`-attacker spread.
4. **Anti-Trickle-Feeding**:
   - Prefix `BranchAndBoundPlanFinder.Solve(List<ScoredAssignedPair>, List<ScoredAssignedPair>, ref float, int, bool, bool, long workBudget, long cliqueConstructionWorkBudget)` (`0x18362DF10`) -> increase `workBudget`.
   - Postfix `TacticalPlanner.PredictOutcome(float, float, float, float, AttackTask)` (`0x1835B1230`) or `UtilityCalculator.ComputeAttackUtility(AttackTask, List<int>, ref float, ref UtilityDebugInfo)` (`0x18364F130`) -> penalize low-outcome (`< 0.55`) attacks.
5. **Smarter Retreat**: Postfix `UtilityCalculator.ComputeUtility(CombatRetreatTask, CombatRetreatTaskForce, ref UtilityDebugInfo)` (`0x183650D80`) -> score by `max(unitUrgency)` instead of `mean(unitUrgency)`.

### Tier 3 — Custom Tactical & Micro Controllers
- Prefix/Postfix `SkirmishAIPlanner.Plan()` (`0x183581000`) or `AttackAssignment.Update(SkirmishAIPlanner)` (`0x183612410`) keyed by `_battleSlotId` (`+0x10`) to issue deterministic `ActionLauncher.Add(...)` orders (kiting, cover-snapping, focus-fire).

### Lockstep & Determinism Rules
- **Safe**: Logic inside `KingArt.BattleLib.Public.dll` reading only `BattleLib` simulation state and using `Blackboard.Random` (`Vectrics.Core.SRandom` at `+0x168`) is **100% deterministic and lockstep/replay-safe** when all peers run the same mod.
- **Unsafe (Will Desync)**: `UnityEngine.Time`, `System.DateTime`, `System.Random`, `UnityEngine.Random`, or issuing `BattleLib` orders from a UI/render thread.

### Lobby Wiring & Fair-Vision Hook Points
- **Simulation tick entry**: Hook `Battle$$ComputeTick` (`0x1830C0BC0`), not `BattleView$$NextTick` (`0x1830D9A80`). Query `BattleParticipantSystem` (`0x183164A10`–`0x183168DE0`) for active `BattleSlotId`s, teams, and human vs AI operators instead of assuming slots 1 and 2.
- **Per-team `ControlGraph` isolation**: Swap `Battle.Instance._territoryControlSystem` (`+0x1C0`) around planner calls that share terrain state and invoke `TerritoryControlSystem$$CreateSafePathMap` (`0x183606F90`) to isolate `_buildCoordinator` (`+0x168`), `_backToBaseCoordinator` (`+0x170`), and `_consolidateCoordinator` (`+0x178`).
- **Fair-vision filtering**: Filter structure/entity list queries by actual slot vision (`AlwaysVisibleInFogOfWar` excepted), clear `AttackTargetAction._allowChaseIntoFogOfWar` (`+0x30`) in `ActionLauncher$$Add(IAction)` (`0x1831A1010`), and block `ReserveUnitAgent$$CheatRelayPurchase` (`0x18366B780`) when testing no-cheat economics.
- **Clean route cache**: Reset static `FastSafePathMap._threatRevision` (`+0x28`) and `_conRevision` (`+0x30`) to `-1` in `FastSafePathMap$$Setup` (`0x18355B480`) so route maps never inherit another team's costs or stale obstacle connectivity.
- **Pre-install & reset**: Apply Harmony patches before match start (never mid-match) and reset per-match state whenever `Battle.Instance` changes.

## Priorities by Faction

| Faction | #1 Economy / Macro | #2 Tactical / Micro | #3 Faction Mechanic |
|---|---|---|---|
| **All (Core)** | Unthrottle `PurchaseScheduler$$ExecuteBestPurchase` (`0x183676DA0`, `+0x70 = 0..1`) | Replace `AttackTargetDistribution$$TryGetRedistributedAttackTarget` (`0x1834DCC90`) with low-HP/counter focus-fire | Add armor/weapon counter-weights in `PurchaseLord$$CollectCompositionOptions` (`0x183673B50`) |
| **Space Marines** | Prioritize early Squad/Tech upgrades in `GamePhaseSPM` (`0x183657B70`) | Target enemy backline/artillery in `DropStratagemAgent$$SetReadyToExecute` (`0x1836553A0`) | Allow `DeployPlanner$$TryFindSuitableBattle` (`0x18363B370`) to reinforce defensive/flank points |
| **Orks** | Weight higher squad count / mob mass before engaging (`CombatUnitAgent` @ `0x183661840`) | Synchronize melee engagement (`AttackAssignment$$TrySwitchToAttack` @ `0x183613020`) so mobs charge together | Gate Waaagh! auto-abilities (`AutoAbilitySystem` @ `0x18354D200`) on `IsLargeAttackActive` |
| **Necrons** | Allow concurrent Steles (`SteeleAgent$$SetAgentActiveStatus` @ `0x18366E740`) & relax threat penalty (`0x18366F260`) | Disable `FightToDeath` on high-tier Necron units (`0x183648550`) so they can retreat/reanimate | Prioritize high-value unit resurrections in `ResurrectionAgent$$Plan` (`0x18366D2E0`) |
| **AdMech** | Lower `NoosphereNetworkAgent` (`0x183667170`) urgency friction on forward relays | Keep ranged AdMech squads at max weapon range (kiting in `AttackAssignment$$Update` @ `0x183612410`) | Proactively extend Noosphere toward contested VPs, not just disconnected nodes |
