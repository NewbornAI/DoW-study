// A scenario: named units at given places, orders at given times, and a log of what happens. No bases, no income, no purchases.
//   Clear   the match the battle was loaded with is taken off the field: AIs, units, buildings, points, income. The two headquarters stay, for a
//           skirmish is lost with them (and squads retreat to them); nothing can hurt them.
//   Place   random numbers get the job's seed, units and buildings appear. Always at a tick that is a multiple of ten seconds, because the game does
//           some things only every so many ticks, and a fight that begins elsewhere in that rhythm is another fight.
//   Play    tick by tick: give orders, compare every unit with the tick before, write down what changed.
// Everything is done between two ticks, by the game's own actions: the ones a player's click ends in.
using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Code.Gameplay;
using Assets.Code.Gameplay.Abilities;
using Assets.Code.Gameplay.CombatDirector;
using Assets.Code.Gameplay.Construction;
using KingArt.BattleLib;
using KingArt.BattleLib.Abilities;
using KingArt.BattleLib.AI;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Config.OperatorConfigs;
using KingArt.BattleLib.Construction.Actions;
using KingArt.BattleLib.Control;
using KingArt.BattleLib.Control.Actions;
using KingArt.BattleLib.Control.Commands;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Messages.Public;
using KingArt.BattleLib.Navigation;
using KingArt.BattleLib.Production;
using KingArt.BattleLib.Public.Control.Actions;
using KingArt.BattleLib.Public.Upgrades.Actions;
using KingArt.BattleLib.Research.Actions;
using KingArt.BattleLib.Resources;
using KingArt.BattleLib.Spatial;
using KingArt.BattleLib.Systems;
using KingArt.Data;
using Vectrics;

namespace TestBench;

/// <summary>In a scenario nobody buys anything. An empty purse is not enough: the game refunds part of a dead squad, and an AI builds with that.</summary>
internal static class Shop
{
    public static bool Closed;

    public static void Install()
    {
        var h = new HarmonyLib.Harmony("dow4.testbench.shop");
        foreach (var t in new[] { typeof(StartProductionAction), typeof(StartReserveProductionAction), typeof(PlaceConstructionSiteAction), typeof(StartUpgradeAction),
            typeof(ReplaceUpgradeAction), typeof(StartResearchAction), typeof(TriggerStratagemAction) })
            h.Patch(HarmonyLib.AccessTools.Method(t, "Execute") ?? throw new Exception(t.Name + ".Execute not found"), new HarmonyLib.HarmonyMethod(typeof(Shop), nameof(Open)));
    }

    private static bool Open() => !Closed;
}

internal class Scenario : IPlay
{
    private enum Stage { Clear, Appear, Play }
    private const int Beat = 10 * Game.Second, Pause = 3 * Game.Second, Patience = 30 * Game.Second, FirstWall = 990100;

    /// <summary>One unit or building, and what is known of it.</summary>
    private class Thing
    {
        public string Name, Group, Kind; public int Slot, E; public bool Building, Placed, Dead;
        public double Health, Max, Taken, Healed, X, Y; public int Models;
        public UnitSpec Spec;
    }

    private readonly Job _j;
    private readonly Log _log;
    private readonly List<Thing> _things = new();
    private readonly Dictionary<int, Thing> _byEntity = new();
    private readonly double[] _due;        // per order: when next
    private readonly string[] _refused;    // per order: the last reason, to say it once
    private int _wall = FirstWall;
    private Stage _stage;
    private int _since = -1, _until, _begun, _last, _late;
    private double _nextState;
    public object End { get; private set; }

    public Scenario(Job j, Log log) { _j = j; _log = log; _due = j.Orders.Select(o => o.At).ToArray(); _refused = new string[j.Orders.Count]; Shop.Closed = true; }

    private static Battle B => Battle.Instance;
    private static int Tick => Game.Tick;
    private double T => Math.Round((Tick - _begun) / (double)Game.Second, 3);
    private static void Do<A>(A a) where A : Il2CppSystem.Object => B._actions.Add(a.Cast<IAction>());

    public bool Step()
    {
        // As many parts as fit in a frame. Speed 1 and up: one look, the clock decides.
        var w = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            if (_stage == Stage.Play ? Pace.Advance(_j, _until) : Game.Advance(Plugin.Run.FrameMs, _until)) throw new Exception("the game ended the battle by itself");
            if (Tick < _until) return false;
            Game.Settle();
            switch (_stage)
            {
                case Stage.Clear: Clear(); break;
                case Stage.Appear: Appeared(); if (Look()) return true; break; // the first look in the same tick: between two frames the game goes on by itself
                case Stage.Play: if (Look()) return true; break;
            }
        }
        while (w.Elapsed.TotalMilliseconds < Plugin.Run.FrameMs && (_stage != Stage.Play || _j.Speed == 0));
        return false;
    }

    // ---------- the empty field ----------

    private void Clear()
    {
        if (_since < 0) { _since = Tick; Empty(); }
        else foreach (var s in Game.Slots) if (Game.Units(s).Count > 0) RemoveUnits(s);
        var left = Game.Slots.Sum(s => Game.Units(s).Count) + RemoveStructures() + StopProduction();
        if (left > 0 && Tick - _since > Patience) throw new Exception($"{left} units, buildings or productions of the old match are still there after {Patience / Game.Second} s");
        if (left == 0 && Tick - _since >= Pause && Tick % Beat == 0) { Place(); _stage = Stage.Appear; _begun = Tick; _until = Tick + 2; return; }
        _until = Tick - _since < Game.Second ? Tick + 1 : (Tick / 8 + 1) * 8;
    }

    private void Empty()
    {
        // The AIs first: they would go on planning for squads that are gone. LateDisableAi leaves the planner in the list, so it is taken out here.
        foreach (var s in Game.Slots.Reverse()) if (B._aiSystem._planners.Remove(s)) B._aiSystem._skirmishAICount--;
        foreach (var s in Game.Slots)
        {
            RemoveUnits(s);
            Battle.ResourceSystem.ToggleGatherResourcesForBattleSlot(s, false); Battle.ResourceSystem.ToggleStratagemsForBattleSlot(s, false);
            foreach (var e in Game.Headquarters(s)) if (Battle.CombatSystem.TryGetDamageModelId(e, out var m)) Battle.CombatSystem.SetInvulnerable(m, true);
        }
        foreach (var w in _j.Walls) Wall(w); // now, not with the units: the game needs a moment until nobody walks there
    }

    private static void RemoveUnits(BattleSlotId s) => B.ClearEntitiesForBattleSlot(EntityType.Unit, EntityRemovalType.Remove, s);

    private static int RemoveStructures()
    {
        var n = 0;
        foreach (var e in Game.Structures()) if (!Battle.StructureSystem.IsHeadquarters(e)) { Do(new RemoveStructureAction(e, EntityRemovalType.Remove, null, OriginType.Logic, false)); n++; }
        return n;
    }

    /// <summary>The AIs order their first squad in the very first tick. It would come out in the middle of the scenario.</summary>
    private static int StopProduction()
    {
        var n = 0; var reserve = new Il2CppSystem.Collections.Generic.List<ProductionProgressId>();
        foreach (var e in Game.Structures())
        {
            if (!Battle.ProductionSystem.IsProductionProvider(e, out var maker)) continue;
            var l = Battle.ProductionSystem.GetAvailableProductionProgresses(maker).GetEnumerator(); var step = l.Cast<Il2CppSystem.Collections.IEnumerator>();
            while (step.MoveNext()) { Do(new CancelProductionAction(new CancelProductionCommand(l.Current))); n++; }
        }
        foreach (var s in Game.Slots) Battle.ReserveProductionSystem.FillReserveUnitsInProduction(s, reserve);
        for (var i = 0; i < reserve.Count; i++) { Do(new CancelReserveProductionAction(new CancelReserveProductionCommand(reserve[i]))); n++; }
        return n;
    }

    // ---------- the start ----------

    private void Place()
    {
        foreach (var s in Game.Slots) { Broke(s); B.RequestResetSystemCooldowns(s); }
        B._RandomSeed_k__BackingField = _j.Seed;
        var n = (uint)_j.Seed;
        foreach (var r in new[] { B._random, B._combatSystem._random, B._tacticalBehaviourSystem._random, B._puppetVariantSystem._random, AbilitySystem._randomCooldown,
            CombatDirector.RandomAction, ReactionSystem.RandomReaction, RunAndGunSystem.RandomDeathForce, ConstructorSystem.RandomDeathForceGenerator }) r.Reseed(n * 7919 + 1, n * 104729 + 42);
        B._navigationSystem._avoidance._nextRandom = 0; // units that make room for each other take the next number of a fixed list
        var map = new TerritoryControlSystem(); map.LazyInit(); B._territoryControlSystem = map; // the AIs' map of threats, which fades only slowly

        // The two sides in turns, so that neither has all the lower numbers: the game goes through units by number.
        var sides = new[] { 1, 2 }.Select(s => _j.Units.Where(u => u.Slot == s).ToList()).ToArray();
        for (var i = 0; i < sides.Max(x => x.Count); i++) foreach (var side in sides)
        {
            if (i >= side.Count) continue;
            var u = side[i];
            if (!UnitData.DataByName.ContainsKey(u.Unit)) throw new Exception($"no unit {u.Unit} (./bench.py catalog lists them)");
            Legal(u.Name, u.X, u.Y);
            var a = new SpawnUnitAction(new SpawnUnitCommand(u.Unit, Game.Slots[u.Slot - 1], -1, new Vector2D(u.X, u.Y), u.Facing * MathF.PI / 180, 1, EntitySpawnedSource.Scripting, u.Health));
            Battle.ResourceSystem.AddDontRefundUnitCostOnDeath(a.EntityId);
            Do(a); Know(new Thing { Name = u.Name, Group = u.Group, Slot = u.Slot, Kind = u.Unit, E = a.EntityId, Placed = true, Spec = u });
        }
        foreach (var b in _j.Structures)
        {
            if (!StructureData.DataByName.ContainsKey(b.Structure)) throw new Exception($"no structure {b.Structure} (./bench.py catalog lists them)");
            var e = Battle.EntitySystem.NextEntityId(-1);
            Do(new SpawnStructureAction(e, b.Structure, Game.Slots[b.Slot - 1], new Vector2D(b.X, b.Y), 0, StructurePhaseSpawnOption.FinishedStructure, true, 0, true, OriginType.Logic, false, -1, EntitySpawnedSource.Scripting));
            Know(new Thing { Name = b.Name, Slot = b.Slot, Kind = b.Structure, E = e, Placed = true, Building = true });
        }
        if (_j.Reveal) foreach (var s in Game.Slots)
            Do(new SpawnBeaconAction(new Vector2D(_j.Units.Average(u => u.X), _j.Units.Average(u => u.Y)), 150, (float)_j.Seconds + 5, s, false, false));
        if (!NoGraphics.On) Startup.LookAt(_j.Units.Average(u => u.X), _j.Units.Average(u => u.Y));
        for (var s = 0; s < 2; s++) if (_j.Slots[s].Ai is { } ai) B._aiSystem.LateEnableAi(Game.Slots[s], Enum.Parse<AIDifficulty>(ai, true));
    }

    private void Know(Thing t) { _things.Add(t); _byEntity[t.E] = t; }
    private static void Broke(BattleSlotId s)
    {
        foreach (var r in new[] { ResourceType.Requisition, ResourceType.Power, ResourceType.Dominion })
            if (Battle.ResourceSystem.GetResource(s, r) > 0) Battle.ResourceSystem.SetResource(s, r, ResourceChangeReason.Scripting, 0);
    }
    private static void Legal(string who, float x, float y) { if (!B._navigationSystem.IsLegalPosition(new Vector2D(x, y), NavMeshType.Ground)) throw new Exception($"{who}: nobody can stand at {x}, {y}"); }

    private void Wall(float[] w)
    {
        var v = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector2D>(w.Length / 2);
        // The game wants the corners in one sense of rotation: that of its own rectangles.
        var own = KingArt.BattleLib.Util.BattlePlanUtil.CalculateVerticesOfRect(new Vector2D(0, 0), new Vector2D(1, 1), 0).SelectMany(c => new[] { (float)c.X, (float)c.Y }).ToArray();
        var same = Math.Sign(Area(w)) == Math.Sign(Area(own));
        for (var i = 0; i < v.Length; i++) { var k = same ? i : v.Length - 1 - i; v[i] = new Vector2D(w[2 * k], w[2 * k + 1]); }
        Do(new AddScriptingObstacleAction(_wall++, v, SpatialSystem.LineOfSightHeight.High, KingArt.BattleLib.BattlePlan.ScriptingObstacleType.Navigation));
    }
    private static double Area(float[] c) { double a = 0; for (var i = 0; i < c.Length; i += 2) { var j = (i + 2) % c.Length; a += c[i] * c[j + 1] - c[j] * c[i + 1]; } return a; }

    /// <summary>Two ticks later. Is it what was asked for?</summary>
    private void Appeared()
    {
        foreach (var w in _j.Walls)
        {
            float x = 0, y = 0; for (var i = 0; i < w.Length; i += 2) { x += w[i] * 2 / w.Length; y += w[i + 1] * 2 / w.Length; }
            if (B._navigationSystem.IsLegalPosition(new Vector2D(x, y), NavMeshType.Ground)) throw new Exception($"the wall around {x:0}, {y:0} stops nobody: are its corners convex?");
        }
        foreach (var t in _things)
        {
            if (!Game.Alive(t.E, out var m) || !Battle.BattleParticipantSystem.TryGetBattleSlotId(t.E, out var owner) || (int)owner != t.Slot) throw new Exception($"{t.Name}: {t.Kind} did not appear");
            Read(t, m);
            var offer = new Il2CppSystem.Collections.Generic.List<KingArt.BattleLib.Upgrades.UpgradeOptionModel>(); var offered = new List<KingArt.BattleLib.Upgrades.UpgradeOptionModel>();
            if (!t.Building) { Battle.UpgradeSystem.TryGetAvailableUpgradeOptions(Game.Slots[t.Slot - 1], t.E, offer); for (var i = 0; i < offer.Count; i++) offered.Add(offer[i]); }
            var got = new List<string>(); var no = new List<string>();
            foreach (var x in t.Spec?.Upgrades ?? Array.Empty<string>())
                (Battle.UpgradeSystem.TryGetUpgradeOption(Game.Slots[t.Slot - 1], x, out var o) && o != null && Battle.UpgradeSystem.StartInstantUpgrade(Game.Slots[t.Slot - 1], t.E, x) ? got : no).Add(x);
            _log.Add(new { t = T, what = "placed", name = t.Name, slot = t.Slot, kind = t.Kind, entity = t.E, x = t.X, y = t.Y, health = t.Health, max = t.Max, models = t.Models,
                armor = Math.Round((double)Battle.CombatSystem.GetArmor(m), 1), abilities = t.Building ? null : Abilities(t.E).Select(a => a.name), upgrades = got.Count > 0 ? got : null, refused = no.Count > 0 ? no : null, upgradesOffered = offered.Select(x => x.Identifier) });
        }
        _stage = Stage.Play; _last = Tick; _nextState = 0;
    }

    // ---------- the play ----------

    private void Read(Thing t, DamageModelId m)
    {
        t.Health = Math.Round((double)Battle.CombatSystem.GetCurrentHealth(m, UnitAttachmentTargeting.Both), 2); t.Max = Math.Round((double)Battle.CombatSystem.GetMaxHealth(m, UnitAttachmentTargeting.Both), 2);
        if (Battle.SpatialSystem.TryGetPosition(t.E, out var p)) { t.X = Math.Round((float)p.X, 2); t.Y = Math.Round((float)p.Y, 2); }
        if (!t.Building && Battle.UnitSystem.TryGetUnitId(t.E, out var id)) t.Models = Battle.UnitSystem.GetMemberCount(id, 0);
    }

    /// <summary>One tick. True when it is over.</summary>
    private bool Look()
    {
        if (Tick - _last > 1) _late += Tick - _last - 1;
        _last = Tick;
        foreach (var s in Game.Slots)
        {
            Broke(s);
            foreach (var e in Game.Units(s)) if (!_byEntity.ContainsKey(e))
            {
                // Summoned, resurrected, dropped off
                var x = new Thing { Name = $"extra{_things.Count(q => !q.Placed) + 1}", Slot = (int)s, Kind = Game.Kind(e), E = e };
                if (!Game.Alive(e, out var m)) continue;
                Read(x, m); Know(x); _log.Add(new { t = T, what = "appeared", name = x.Name, slot = x.Slot, kind = x.Kind, x = x.X, y = x.Y, health = x.Health });
            }
        }
        foreach (var x in _things)
        {
            if (x.Dead) continue;
            var health = x.Health; var models = x.Models;
            if (!Game.Alive(x.E, out var m)) { x.Taken += health; x.Health = 0; x.Models = 0; x.Dead = true; _log.Add(new { t = T, what = "died", name = x.Name, slot = x.Slot, x = x.X, y = x.Y }); continue; }
            Read(x, m);
            if (x.Health < health) x.Taken += health - x.Health; else x.Healed += x.Health - health;
            if (x.Building && Battle.BattleParticipantSystem.TryGetBattleSlotId(x.E, out var owner) && (int)owner != x.Slot)
            {
                _log.Add(new { t = T, what = "owner", name = x.Name, from = x.Slot, to = (int)owner }); // 0 and below: nobody
                x.Slot = (int)owner;
            }
            if (x.Models != models) _log.Add(new { t = T, what = "models", name = x.Name, from = models, to = x.Models });
        }
        for (var i = 0; i < _j.Orders.Count; i++) Order(i);

        var alive = new[] { 1, 2 }.Select(s => _things.Count(x => x.Slot == s && !x.Dead && !x.Building)).ToArray();
        var wiped = _j.Until == "wiped" && new[] { 1, 2 }.Any(s => alive[s - 1] == 0 && _j.Units.Any(u => u.Slot == s)); var over = wiped || T >= _j.Seconds;
        if (over || T >= _nextState)
        {
            while (_nextState <= T) _nextState += _j.Log;
            _log.Add(new { t = T, what = "state", units = _things.Where(x => !x.Dead).ToDictionary(x => x.Name, x => new { x = x.X, y = x.Y, health = x.Health, models = x.Models, taken = Math.Round(x.Taken, 1),
                order = x.Building || !Battle.BehaviourSystem.Exists(x.E) ? null : Battle.BehaviourSystem.GetActiveOrder(x.E).ToString(),
                fighting = !x.Building && Battle.CombatSystem.IsInCombat(x.E, WeaponIterationMode.IncludeMembers, CombatInteractionType.Combat) }), sums = _j.Checksums ? Game.Checksums() : null });
        }
        _until = Tick + 1;
        if (!over) return false;
        End = new { end = wiped ? "wiped" : "time", winner = alive[0] > 0 == alive[1] > 0 ? 0 : alive[0] > 0 ? 1 : 2, seconds = T, skippedTicks = _late,
            units = _things.ToDictionary(x => x.Name, x => new { slot = x.Slot, kind = x.Kind, health = x.Health, max = x.Max, models = x.Models, taken = Math.Round(x.Taken, 1), healed = Math.Round(x.Healed, 1) }) };
        return true;
    }

    private List<Thing> Named(string[] names) => _things.Where(x => !x.Dead && names.Any(n => n == x.Name || n == x.Group || n == "slot" + x.Slot)).ToList();

    private void Order(int i)
    {
        var o = _j.Orders[i];
        if (T < _due[i]) return;
        if (o.When != null && !_things.Any(x => x.Health < o.Below * x.Max && o.When.Any(n => n == x.Name || n == x.Group || n == "slot" + x.Slot))) return;
        _due[i] = o.Every > 0 ? T + o.Every : double.MaxValue;
        var who = Named(o.Who).Where(x => !x.Building).ToList(); var at = o.Target == null ? new List<Thing>() : Named(o.Target);
        var why = who.Count == 0 ? "nobody left to do it" : o.Target != null && at.Count == 0 ? "no target left" : Give(o, who, at);
        // An order that repeats is written down once, and again when its fate changes.
        if (o.Every > 0 && (why ?? "") == _refused[i]) return;
        _refused[i] = why ?? "";
        _log.Add(new { t = T, what = why == null ? "order" : "refused", order = i, @do = o.Do, who = who.Select(x => x.Name), target = o.Target, o.X, o.Y, o.Ability, why });
    }

    private static Il2CppSystem.Collections.Generic.List<int> List(IEnumerable<Thing> l) { var r = new Il2CppSystem.Collections.Generic.List<int>(); foreach (var x in l) r.Add(x.E); return r; }

    /// <summary>These actions check nothing: what a player could not do is refused here, or it would happen.</summary>
    private static string Give(OrderSpec o, List<Thing> who, List<Thing> at)
    {
        var none = new Vector2D(0, 0); var to = o.X is { } px && o.Y is { } py ? new Vector2D(px, py) : at.Count > 0 ? new Vector2D((float)at[0].X, (float)at[0].Y) : none;
        switch (o.Do)
        {
            case "move": var move = new MoveToAction(List(who), to, none, -1); move._isQueued = o.Queue; Do(move); return null;
            case "attack-move": Do(new AttackMoveToAction(List(who), to, o.Queue)); return null;
            case "attack": Do(new AttackTargetAction(List(who), List(at), false, false, o.Queue, new Il2CppSystem.Collections.Generic.List<int>())); return null;
            case "stop": Do(new HaltAction(List(who))); return null;
            case "retreat": Do(new UseAbilityAction(List(who), AbilityType.Retreat, AbilityId.Invalid, -1, none, none, null, false, false, false, o.Queue, -1)); return null;
            case "capture":
                if (at.Count == 0 || !Battle.ConquerSystem.IsConquerable(at[0].E)) return "the target can't be captured";
                Do(new CaptureConquerableAction(List(who), at[0].E, o.Queue)); return null;
            case "ability":
                string why = null;
                foreach (var x in who)
                {
                    var a = Abilities(x.E).FirstOrDefault(q => q.name == o.Ability);
                    if (a.name == null) { why = $"{x.Name} has no ability {o.Ability}"; continue; }
                    if (!B._abilitySystem.CheckAbilityReadyForUse(a.type, a.id) || B._abilitySystem.IsAbilityBlocked(a.id, a.state) || !a.state.ExecutionConditionsValid) { why = $"{o.Ability} of {x.Name} is not ready"; continue; }
                    var self = a.state.TargetType == AbilityTargetType.Self; var free = a.state.TargetType == AbilityTargetType.Free;
                    if (!self && !free && at.Count == 0) { why = $"{o.Ability} needs a target"; continue; }
                    var dx = (float)to.X - x.X; var dy = (float)to.Y - x.Y; var far = Math.Sqrt(dx * dx + dy * dy);
                    Do(new UseAbilityAction(List(new[] { x }), a.type, a.id, self || free ? -1 : at[0].E, self ? none : to, self || far < 0.01 ? none : new Vector2D((float)(dx / far), (float)(dy / far)), a.name, false, false, false, o.Queue, -1));
                }
                return why;
            default: return "unknown order " + o.Do;
        }
    }

    /// <summary>Those with a button that is unlocked. The retreat has its own order.</summary>
    private static List<(string name, AbilityType type, AbilityId id, AbstractAbilityState state)> Abilities(int e)
    {
        var r = new List<(string, AbilityType, AbilityId, AbstractAbilityState)>(); var ids = new Il2CppSystem.Collections.Generic.List<AbilityId>();
        foreach (var type in new[] { AbilityType.Buff, AbilityType.MultiStep, AbilityType.TriggerWeapon, AbilityType.Charge, AbilityType.Aid })
        {
            ids.Clear();
            if (!B._abilitySystem.HasAbility(type, e, ids)) continue;
            for (var i = 0; i < ids.Count; i++)
                if (B._abilitySystem.TryGetAbility(type, ids[i], out var s) && s.Enabled && s.Execution == AbilityExecution.Active) r.Add((s.Identifier, type, ids[i], s));
        }
        return r;
    }
}
