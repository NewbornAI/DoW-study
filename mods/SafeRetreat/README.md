# SafeRetreat (Prototype BepInEx IL2CPP Mod)

Fixes the Dawn of War IV retreat pathing bug where retreating units take a shortest-distance NavMesh path straight through an enemy army.

## How It Works
- Leaves safe retreats **100% untouched** (zero regression).
- On `UnitBehaviour.OrderRetreat(int, PathGroupId, bool)` (only when `OrderFeedback.DidAcceptOrder` is `true`), tracks the unit's retreat target. Scripted position retreats (`OrderRetreat(Vector2D, bool)`) are intentionally left untouched.
- After at least 1 simulation tick (avoiding stale pre-retreat `PathSampler` data), once `NavigationSystem` finishes computing the default shortest path, evaluates enemy threat along the path segments using `ThreatAwareRetreatTargetFinder.EvaluateThreat`.
- If threat exceeds `Tuning.ThreatThreshold`, queries `Battle.TerritoryControlSystem._control` (`ControlGraph` / `FastSafePathMap`, 15-unit cells) for up to 3 legalized safe-corridor intermediate waypoints (using `unit.NavMeshType`), routes the unit around enemy threat, and then seamlessly resumes the final retreat leg to the retreatable building.
- Falls back immediately to vanilla retreat if no safer corridor exists, if a waypoint stalls/times out, if the retreatable building is destroyed mid-retreat, or on any error. Pauses stall/timeout counters while the unit is `UnitStateType.Disabled` (knocked down).
- **Lockstep deterministic**: uses only `Battle.Instance.CurrentTick` and `BattleLib` simulation state (no wall-clock time or `System.Random`).

## Build
Set `DOW4_DIR` to your Dawn of War IV install directory (containing `BepInEx/core/` and `BepInEx/interop/`), or pass `-p:GameDir=...`:

```bash
DOW4_DIR="<GameDir>" dotnet build mods/SafeRetreat/SafeRetreat.csproj -c Release
```

Output DLL: `mods/SafeRetreat/bin/Release/net6.0/SafeRetreat.dll`

## Install & Test
1. Copy `SafeRetreat.dll` into `<GameDir>/BepInEx/plugins/`.
2. Launch a skirmish match, engage an enemy army between your squad and your HQ, and trigger **Retreat**.
3. Check `<GameDir>/BepInEx/LogOutput.log` for `[SafeRetreat]` lines showing whether the mod intervened (`routing via N safe waypoint(s)`) or skipped (`default retreat path safe`).
