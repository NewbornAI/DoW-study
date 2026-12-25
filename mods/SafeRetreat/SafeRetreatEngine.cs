using System;
using System.Collections.Generic;
using HarmonyLib;
using KingArt.BattleLib;
using KingArt.BattleLib.AI;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Entities.Control;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Navigation;
using KingArt.BattleLib.Retreat;
using KingArt.BattleLib.Spatial;
using Vectrics;

namespace SafeRetreat;

internal enum RetreatPhase
{
    PendingPathCheck,
    VanillaSafe,
    RoutingToWaypoint,
    FinalLeg,
    VanillaFallback
}

internal sealed class RetreatRouteState
{
    public int FinalTargetEntityId;
    public PathGroupId FinalGroupId;
    public readonly List<Vector2D> Waypoints = new(3);
    public int WaypointIndex;
    public RetreatPhase Phase;
    public int StartTick;
    public int WaypointSetTick;
    public float BestDistSq;
    public int StallTicks;

    public Vector2D CurrentWaypoint => Waypoints[WaypointIndex];
}

internal static class SafeRetreatEngine
{
    private const int MaxWaypoints = 3;
    private const float WaypointArrivalRadius = 5.0f;
    private const float MinWaypointDistFromStart = 8.0f;
    private const float MinWaypointStep = 18.0f;       // > 1 ControlGraph cell (15.0f)
    private const float MinTargetDistFromWaypoint = 8.0f;
    private const int MaxWaypointTicks = 16 * 10;      // ~10 seconds per waypoint at 16 Hz
    private const int MaxStallTicks = 16 * 3;          // ~3 seconds without progress

    private static IntPtr _battlePtr;
    private static readonly Dictionary<int, RetreatRouteState> _routes = new();

    // Reusable IL2CPP buffers to avoid per-tick allocations inside lockstep simulation.
    private static readonly Il2CppSystem.Collections.Generic.List<LineSegment2D> _pathSegments = new();
    private static readonly Il2CppSystem.Collections.Generic.List<SafePathNode> _safeNodes = new();

    internal static void CheckNewBattle()
    {
        var b = Battle.Instance;
        var ptr = b == null ? IntPtr.Zero : b.Pointer;
        if (ptr == _battlePtr) return;
        _battlePtr = ptr;
        _routes.Clear();
    }

    internal static void OnOrderRetreat(UnitBehaviour behaviour, int targetEntityId, PathGroupId groupId, OrderFeedback feedback)
    {
        try
        {
            CheckNewBattle();
            if (!Plugin.ModEnabled.Value || behaviour == null || !feedback.DidAcceptOrder || targetEntityId < 0)
                return;

            if (behaviour.ActiveOrder != UnitOrderType.Retreat)
                return;

            int entityId = behaviour.EntityId;
            int tick = Battle.Instance != null ? Battle.Instance.CurrentTick : 0;

            _routes[entityId] = new RetreatRouteState
            {
                FinalTargetEntityId = targetEntityId,
                FinalGroupId = groupId,
                Phase = RetreatPhase.PendingPathCheck,
                StartTick = tick,
                BestDistSq = float.MaxValue,
                StallTicks = 0
            };
        }
        catch (Exception e)
        {
            Plugin.Dbg($"OnOrderRetreat error (falling back to vanilla): {e.Message}");
        }
    }

    internal static void OnPlanTick(UnitBehaviour behaviour)
    {
        try
        {
            CheckNewBattle();
            if (!Plugin.ModEnabled.Value || behaviour == null)
                return;

            // Mirror UnitBehaviour.Plan(): do not advance or stall-count while disabled/knocked down.
            if (behaviour.CurrentState == UnitStateType.Disabled)
                return;

            int entityId = behaviour.EntityId;
            if (!_routes.TryGetValue(entityId, out var state))
                return;

            if (behaviour.ActiveOrder != UnitOrderType.Retreat)
            {
                _routes.Remove(entityId);
                return;
            }

            if (state.Phase == RetreatPhase.VanillaSafe ||
                state.Phase == RetreatPhase.FinalLeg ||
                state.Phase == RetreatPhase.VanillaFallback)
            {
                return;
            }

            var battle = Battle.Instance;
            if (battle == null) return;

            var nav = Battle.NavigationSystem;
            var unitSys = Battle.UnitSystem;
            var spatial = Battle.SpatialSystem;
            if (nav == null || unitSys == null || spatial == null)
            {
                state.Phase = RetreatPhase.VanillaFallback;
                return;
            }

            if (!unitSys.TryGetUnit(entityId, out Unit unit) || unit == null)
            {
                _routes.Remove(entityId);
                return;
            }

            if (state.Phase == RetreatPhase.PendingPathCheck)
            {
                HandlePendingPathCheck(behaviour, unit, state, battle, nav, spatial);
            }
            else if (state.Phase == RetreatPhase.RoutingToWaypoint)
            {
                HandleRoutingToWaypoint(behaviour, state, battle, spatial);
            }
        }
        catch (Exception e)
        {
            // Never freeze or break retreat on unexpected IL2CPP / state errors.
            if (behaviour != null && _routes.TryGetValue(behaviour.EntityId, out var st))
            {
                if (st.Phase == RetreatPhase.RoutingToWaypoint)
                {
                    try { behaviour.SetMoveTarget(st.FinalTargetEntityId, st.FinalGroupId); } catch { }
                }
                st.Phase = RetreatPhase.VanillaFallback;
            }
            Plugin.Dbg($"OnPlanTick error (falling back to vanilla): {e.Message}");
        }
    }

    internal static void OnStopOrder(UnitBehaviour behaviour)
    {
        try
        {
            if (behaviour != null)
                _routes.Remove(behaviour.EntityId);
        }
        catch { }
    }

    private static void HandlePendingPathCheck(
        UnitBehaviour behaviour,
        Unit unit,
        RetreatRouteState state,
        Battle battle,
        NavigationSystem nav,
        SpatialSystem spatial)
    {
        // Wait at least one simulation tick after OrderRetreat so we never inspect a stale pre-retreat PathSampler.
        if (battle.CurrentTick <= state.StartTick)
            return;

        if (!nav.HasPathRequest(unit.PathId) || !nav.IsFinished(unit.PathId))
            return;

        _pathSegments.Clear();
        nav.FillPathSegments(unit.PathId, _pathSegments);

        if (_pathSegments.Count == 0)
        {
            state.Phase = RetreatPhase.VanillaSafe;
            return;
        }

        float pathThreat = ComputePathThreat(_pathSegments, unit.BattleSlotId);
        if (pathThreat <= Plugin.ThreatThreshold.Value)
        {
            state.Phase = RetreatPhase.VanillaSafe;
            Plugin.Dbg($"unit={behaviour.EntityId} tick={battle.CurrentTick}: default retreat path safe (threat={pathThreat:F2}), keeping vanilla.");
            return;
        }

        if (!spatial.TryGetPosition(behaviour.EntityId, out var startPos) ||
            !spatial.TryGetPosition(state.FinalTargetEntityId, out var targetPos))
        {
            state.Phase = RetreatPhase.VanillaFallback;
            return;
        }

        state.Waypoints.Clear();
        if (!TryBuildSafeWaypoints(startPos, targetPos, unit.BattleSlotId, unit.NavMeshType, nav, state.Waypoints) ||
            state.Waypoints.Count == 0)
        {
            state.Phase = RetreatPhase.VanillaFallback;
            Plugin.Dbg($"unit={behaviour.EntityId} tick={battle.CurrentTick}: path threatened ({pathThreat:F2}) but no safer corridor found; using vanilla.");
            return;
        }

        state.WaypointIndex = 0;
        if (IssueWaypointMove(behaviour, startPos, state, battle.CurrentTick))
        {
            state.Phase = RetreatPhase.RoutingToWaypoint;
            var first = state.CurrentWaypoint;
            Plugin.Dbg($"unit={behaviour.EntityId} tick={battle.CurrentTick}: threatened ({pathThreat:F2}) -> routing via {state.Waypoints.Count} safe waypoint(s), first=({first.X:F1}, {first.Y:F1}) before target {state.FinalTargetEntityId}.");
        }
        else
        {
            state.Phase = RetreatPhase.VanillaFallback;
        }
    }

    private static bool IssueWaypointMove(UnitBehaviour behaviour, Vector2D fromPos, RetreatRouteState state, int tick)
    {
        var wp = state.CurrentWaypoint;
        var dir = new Vector2D(wp.X - fromPos.X, wp.Y - fromPos.Y);
        float lenSq = dir.X * dir.X + dir.Y * dir.Y;
        dir = lenSq > 0.0001f ? dir.Sized(1f) : new Vector2D(1f, 0f);

        if (!behaviour.SetMoveTarget(wp, dir))
            return false;

        state.WaypointSetTick = tick;
        state.BestDistSq = float.MaxValue;
        state.StallTicks = 0;
        return true;
    }

    private static void HandleRoutingToWaypoint(
        UnitBehaviour behaviour,
        RetreatRouteState state,
        Battle battle,
        SpatialSystem spatial)
    {
        // If the retreatable building was destroyed mid-retreat, drop our override so RetreatAbilitySubSystem re-targets cleanly.
        var retreatSys = Battle.RetreatSystem;
        if (retreatSys == null || !retreatSys.TryGetRetreatPosition(behaviour.EntityId, state.FinalTargetEntityId, out _))
        {
            _routes.Remove(behaviour.EntityId);
            Plugin.Dbg($"unit={behaviour.EntityId} tick={battle.CurrentTick}: retreatable {state.FinalTargetEntityId} no longer valid; releasing route override.");
            return;
        }

        if (!spatial.TryGetPosition(behaviour.EntityId, out var pos))
        {
            ResumeFinalLeg(behaviour, state, battle.CurrentTick, "position unavailable");
            return;
        }

        var wp = state.CurrentWaypoint;
        float dx = wp.X - pos.X;
        float dy = wp.Y - pos.Y;
        float distSq = dx * dx + dy * dy;

        if (distSq <= WaypointArrivalRadius * WaypointArrivalRadius)
        {
            if (state.WaypointIndex + 1 < state.Waypoints.Count)
            {
                state.WaypointIndex++;
                if (IssueWaypointMove(behaviour, pos, state, battle.CurrentTick))
                    return;
            }
            ResumeFinalLeg(behaviour, state, battle.CurrentTick, "reached safe waypoint(s)");
            return;
        }

        int elapsed = battle.CurrentTick - state.WaypointSetTick;
        if (elapsed >= MaxWaypointTicks)
        {
            ResumeFinalLeg(behaviour, state, battle.CurrentTick, "waypoint timeout");
            return;
        }

        if (distSq + 0.05f < state.BestDistSq)
        {
            state.BestDistSq = distSq;
            state.StallTicks = 0;
        }
        else
        {
            state.StallTicks++;
            if (state.StallTicks >= MaxStallTicks)
            {
                ResumeFinalLeg(behaviour, state, battle.CurrentTick, "waypoint stall");
            }
        }
    }

    private static void ResumeFinalLeg(UnitBehaviour behaviour, RetreatRouteState state, int tick, string reason)
    {
        state.Phase = RetreatPhase.FinalLeg;
        behaviour.SetMoveTarget(state.FinalTargetEntityId, state.FinalGroupId);
        Plugin.Dbg($"unit={behaviour.EntityId} tick={tick}: resuming final retreat leg to {state.FinalTargetEntityId} ({reason}).");
    }

    private static float ComputePathThreat(
        Il2CppSystem.Collections.Generic.List<LineSegment2D> segments,
        BattleSlotId slotId)
    {
        var retreatSys = Battle.RetreatSystem;
        ThreatAwareRetreatTargetFinder finder = null;
        if (retreatSys != null && retreatSys._threatAwareRetreatTargetFinder != null)
            finder = retreatSys._threatAwareRetreatTargetFinder.TryCast<ThreatAwareRetreatTargetFinder>();

        float total = 0f;
        if (finder != null)
        {
            for (int i = 0; i < segments.Count; i++)
                total += finder.EvaluateThreat(segments[i], slotId);
            return total;
        }

        // Deterministic fallback if ThreatAwareRetreatTargetFinder cast is unavailable.
        var tcs = Battle.TerritoryControlSystem;
        var graph = tcs?._control;
        if (graph == null || !graph.TryGetTeamIndex(slotId, out int team))
            return 0f;

        for (int i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            var mid = new Vector2D((seg.Start.X + seg.End.X) * 0.5f, (seg.Start.Y + seg.End.Y) * 0.5f);
            if (graph.GetThreat(mid, team, out _, out float enemyT))
                total += enemyT;
        }
        return total;
    }

    private static bool TryBuildSafeWaypoints(
        Vector2D startPos,
        Vector2D targetPos,
        BattleSlotId slotId,
        NavMeshType navMeshType,
        NavigationSystem nav,
        List<Vector2D> outWaypoints)
    {
        var tcs = Battle.TerritoryControlSystem;
        var graph = tcs?._control;
        if (graph == null || !graph.TryGetTeamIndex(slotId, out int team))
            return false;

        SafePathMapId mapId = default;
        bool hasMap = false;
        try
        {
            mapId = graph.GetSafePathMap();
            hasMap = true;
            graph.FloodSafePathMap(mapId, targetPos, slotId);

            _safeNodes.Clear();
            // Backtrack order: _safeNodes[0] is near startPos, _safeNodes[Count-1] is near targetPos (15.0f cell spacing).
            if (!graph.GetSafePath(mapId, startPos, _safeNodes) || _safeNodes.Count < 2)
                return false;

            float minStartSq = MinWaypointDistFromStart * MinWaypointDistFromStart;
            float minStepSq = MinWaypointStep * MinWaypointStep;
            float minTargetSq = MinTargetDistFromWaypoint * MinTargetDistFromWaypoint;
            var lastAccepted = startPos;

            for (int i = 0; i < _safeNodes.Count && outWaypoints.Count < MaxWaypoints; i++)
            {
                var p = _safeNodes[i].Position;
                float dsx = p.X - startPos.X;
                float dsy = p.Y - startPos.Y;
                if (dsx * dsx + dsy * dsy < minStartSq) continue;

                float dtx = p.X - targetPos.X;
                float dty = p.Y - targetPos.Y;
                if (dtx * dtx + dty * dty < minTargetSq) break;

                float dlx = p.X - lastAccepted.X;
                float dly = p.Y - lastAccepted.Y;
                if (dlx * dlx + dly * dly < minStepSq) continue;

                if (graph.GetThreat(p, team, out _, out float enemyT) && enemyT > Plugin.ThreatThreshold.Value)
                    continue;

                var legal = nav.LegalizePosition(p, navMeshType);
                if (legal.IsVoid || legal.IsInf)
                    continue;

                outWaypoints.Add(legal);
                lastAccepted = legal;
            }

            return outWaypoints.Count > 0;
        }
        finally
        {
            if (hasMap)
            {
                try { graph.ReleaseSafePathMap(mapId); } catch { }
            }
        }
    }
}

[HarmonyPatch]
internal static class RetreatPatches
{
    [HarmonyPatch(typeof(UnitBehaviour), nameof(UnitBehaviour.OrderRetreat),
        new[] { typeof(int), typeof(PathGroupId), typeof(bool) })]
    [HarmonyPostfix]
    private static void PostfixOrderRetreat(
        UnitBehaviour __instance,
        int targetEntityId,
        PathGroupId groupId,
        OrderFeedback __result)
    {
        SafeRetreatEngine.OnOrderRetreat(__instance, targetEntityId, groupId, __result);
    }

    [HarmonyPatch(typeof(UnitBehaviour), nameof(UnitBehaviour.Plan))]
    [HarmonyPrefix]
    private static void PrefixPlan(UnitBehaviour __instance)
    {
        SafeRetreatEngine.OnPlanTick(__instance);
    }

    [HarmonyPatch(typeof(UnitBehaviour), nameof(UnitBehaviour.StopCurrentOrder))]
    [HarmonyPostfix]
    private static void PostfixStopCurrentOrder(UnitBehaviour __instance)
    {
        SafeRetreatEngine.OnStopOrder(__instance);
    }
}
