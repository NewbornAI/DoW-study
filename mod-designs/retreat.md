> **This page has moved.** The current version is in dow-STC: [mod-designs/retreat.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/mod-designs/retreat.md). This copy is no longer updated.

# Retreat Fix

*Make retreating squads go around the enemy army instead of through it.*

**Status:** local prototype, not released. It builds, but there is no recorded in-game test.

**Background:** [how retreat works, and why it fails](../notes/pathfinding.md#4-retreat).

## Principle

**Avoid regressions**: Only intervene when the default shortest retreat path *actually crosses significant enemy threat*. When the direct path to the retreatable is safe (which covers normal retreats), execute vanilla behavior untouched.

If no safer corridor exists, or the building is destroyed on the way, the mod falls back to the normal retreat.

## Algorithm and Harmony Hooks

How the prototype does it:
1. **`UnitBehaviour.OrderRetreat(int, PathGroupId, bool)` Postfix**:
   - Checks `OrderFeedback.DidAcceptOrder` (ignoring rejected orders during forced retreat) and records `FinalTargetEntityId`, `FinalGroupId`, and `StartTick = Battle.Instance.CurrentTick`.
   - Leaves `OrderRetreat(Vector2D, bool)` (`0x1831845F0`, scripted/campaign position retreats) unpatched.
2. **`UnitBehaviour.Plan()` Prefix** (only when `ActiveOrder == UnitOrderType.Retreat` and `CurrentState != UnitStateType.Disabled`):
   - **PendingPathCheck**: Waits until `Battle.Instance.CurrentTick > StartTick` (never reads a stale pre-retreat `PathSampler`) and `NavigationSystem.IsFinished(unit.PathId)`. Reads segments via `FillPathSegments(unit.PathId, _pathSegments)` and sums `ThreatAwareRetreatTargetFinder.EvaluateThreat(seg, slotId)`.
   - **If `threat <= ThreatThreshold`**: Marks `VanillaSafe` and does nothing.
   - **If `threat > ThreatThreshold`**: Verifies `ControlGraph.TryGetTeamIndex(slotId, out team)`, runs `FloodSafePathMap(mapId, targetPos, slotId)` + `GetSafePath(mapId, startPos, _safeNodes)` (always releasing `mapId` in `finally`), and samples up to 3 low-threat waypoints (`>= 18.0f` apart, legalized on `unit.NavMeshType` and non-void). Calls `UnitBehaviour.SetMoveTarget(wp, dir)` (`0x183183A50`), which preserves `ActiveOrder == Retreat (6)` while setting `_moveTargetEntityId = -1`.
   - **RoutingToWaypoint**: Verifies `RetreatSystem.TryGetRetreatPosition` is still valid (if the HQ was destroyed mid-retreat, releases the override so `RetreatAbilitySubSystem` re-targets). Advances waypoints within `5.0f` arrival radius, with deterministic `CurrentTick` timeout/stall fallbacks that call `SetMoveTarget(FinalTargetEntityId, FinalGroupId)` (`0x183183D00`) to complete the retreat cleanly.
3. **`UnitBehaviour.StopCurrentOrder` Postfix**: Cleans up route state on cancel/completion.
4. **Multiplayer / Lockstep Note**: Uses only `Battle.Instance.CurrentTick` and deterministic `BattleLib` state (`Battle.Instance.Pointer` battle-change reset).

## Edge Cases Found in Review

1. Check `OrderFeedback.DidAcceptOrder`, so an order rejected during a forced retreat doesn't overwrite an active route.
2. Don't count stalls or timeouts while `CurrentState == UnitStateType.Disabled` (knocked down).
3. Wait until `CurrentTick > StartTick` before reading `unit.PathId`, or the path may be the one from before the retreat.
4. Call `ControlGraph.TryGetTeamIndex` before `FloodSafePathMap`, which indexes `_battleSlotIdToTeamIndex` directly.
5. Legalize waypoints on `unit.NavMeshType` rather than assuming `Ground`, and skip `IsVoid` / `IsInf` results.
6. Space waypoints at least `18.0f` apart, and check mid-retreat that the target building still exists (`TryGetRetreatPosition`).

`GetSafePath` returns nodes in order from the unit to the target.
