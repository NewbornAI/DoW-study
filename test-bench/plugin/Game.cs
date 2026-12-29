// The game from outside: start a battle, run its simulation, read its state.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Configs.Configurations;
using KingArt.Application;
using KingArt.BattleLib;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Config.OperatorConfigs;
using KingArt.BattleLib.Entities.Control;
using KingArt.BattleLib.Factions;
using KingArt.GameCore;
using KingArt.GameCore.ApplicationState;
using KingArt.GameLib.Control;
using KingArt.Serialization;
using PlaybackPolicy = KingArt.CommandStream.Playback.AbstractPlaybackPolicy;

namespace TestBench;

internal static class Game
{
    public const int Second = 16; // ticks
    public static readonly BattleSlotId[] Slots = { (BattleSlotId)1, (BattleSlotId)2 };

    public static ApplicationState? State() { try { return ServiceLocator.GetService<IApplicationStateHandler>()?.CurrentState; } catch { return null; } }
    private static KingArt.GameLib.Game Service() { try { return ServiceLocator.GetService<KingArt.GameLib.Game>(); } catch { return null; } }
    public static BattleView View() { try { return Service()?.BattleView; } catch { return null; } }
    public static Battle B => Battle.Instance;
    public static IntPtr Pointer => Battle.Instance?.Pointer ?? IntPtr.Zero;
    public static int Tick => Battle.Instance.CurrentTick;

    // ---------- start ----------

    public static Il2CppSystem.Threading.Tasks.Task Start(Job j)
    {
        if (!ProfileGuard.Working) throw new Exception($"the profile guard is not working ({ProfileGuard.State}): refusing to play");
        if (!ServiceLocator.GetService<IConfigService>().TryGetScenarioConfig(j.Map, out var map, true) || map == null) throw new Exception($"no map {j.Map}");
        var setup = new BattleSetup();
        setup.InitFromBattleSlotsConfig(map.BattleSlotsConfig);
        setup.GameDifficulty = GameDifficulty.Normal; // what the skirmish lobby passes
        setup.ScenarioModes = ScenarioModes.Skirmish;
        var found = 0;
        for (var i = 0; i < setup.Slots.Count; i++)
        {
            var s = setup.Slots[i]; var id = (int)s.BattleSlotId;
            if (id != 1 && id != 2) continue;
            found++;
            var want = j.Slots[id - 1]; var f = Enum.Parse<Faction>(want.Faction, true);
            s.ChosenFaction = f;
            s.AIType = AIType.Skirmish; // in a scenario too: only a slot with an AI is sure to get its headquarters. Scenario.cs takes the AI away
            s.AIDifficulty = Enum.Parse<AIDifficulty>(want.Ai ?? "Hard", true);
            var hero = want.Hero; var heroes = map.FactionsAvailableHeroes;
            if (string.IsNullOrEmpty(hero) && heroes != null && heroes.ContainsKey(f) && heroes[f].Count > 0) hero = heroes[f][0];
            var list = new Il2CppSystem.Collections.Generic.List<string>();
            if (!string.IsNullOrEmpty(hero)) list.Add(hero);
            s.ChosenHeroIdentifiers = list;
        }
        if (found != 2) throw new Exception($"map {j.Map} has {found} of the slots 1 and 2");
        var loading = ServiceLocator.GetService<ILoadingManager>();
        var method = typeof(ILoadingManager).GetMethod(nameof(ILoadingManager.StartSingleplayerScenario));
        var noLighting = Activator.CreateInstance(method.GetParameters()[3].ParameterType); // an empty Nullable is an object here; null would crash
        return (Il2CppSystem.Threading.Tasks.Task)method.Invoke(loading, new object[] { j.Map, setup, GameDifficulty.Normal, noLighting, 0, false, true, j.Seed });
    }

    public static bool Ready()
    {
        try { return Battle.Instance != null && View() is { SystemActorsReady: true } && Slots.All(s => Units(s).Count > 0 && Headquarters(s).Count > 0); }
        catch { return false; }
    }

    // ---------- time ----------

    /// <summary>Runs the simulation to this tick, or until the time for this frame is up. True when the match is over.
    /// The game's own handler does it; a Harmony patch on that method crashes the game, calling it is fine.</summary>
    public static bool Advance(double ms, int until)
    {
        var h = Service()?.CommandHandler?.TryCast<LocalCommandHandler>() ?? throw new Exception("no local command handler");
        var view = View(); var w = Stopwatch.StartNew();
        // Close to the tick asked for: one tick at a time, and no way out before it is reached, or the game's own frame could step over it.
        while (Tick < until && (w.Elapsed.TotalMilliseconds < ms || until - Tick <= 32))
        {
            if (view.GameFinished) return true;
            if (w.Elapsed.TotalSeconds > 60) throw new Exception($"no progress at tick {Tick}");
            h.Update(1f / Second, true);
            if (until - Tick <= 32) Settle();
        }
        return view.GameFinished;
    }

    /// <summary>The game computes the next tick ahead on a thread of its own. Waits until that is done: until the next update nothing moves then,
    /// and everything read belongs to one tick.</summary>
    public static void Settle()
    {
        var run = Service()?.CommandHandler?.TryCast<LocalCommandHandler>()?._playbackPolicy?.TryCast<PlaybackPolicy>()?._threadRunner ?? throw new Exception("no simulation thread");
        var w = Stopwatch.StartNew();
        while (run._currentInput != null && run._currentOutput == null && run._simulationException == null)
        {
            if (w.Elapsed.TotalSeconds > 60) throw new Exception($"tick {Tick} takes over a minute");
            System.Threading.Thread.Sleep(0);
        }
        if (run._simulationException != null) throw new Exception("the simulation failed: " + run._simulationException.ToString());
    }

    // ---------- state (after Settle) ----------

    private static List<int> List(Action<Il2CppSystem.Collections.Generic.List<int>> fill)
    {
        var l = new Il2CppSystem.Collections.Generic.List<int>(); fill(l);
        var r = new List<int>(l.Count); for (var i = 0; i < l.Count; i++) r.Add(l[i]);
        return r;
    }

    public static List<int> Units(BattleSlotId s) => List(l => Battle.UnitSystem.GetBattleSlotUnitsEntityIds(s, l));
    public static List<int> Structures() => List(l => Battle.StructureSystem.GetStructuresEntityIds(l));
    public static List<int> Structures(BattleSlotId s) => List(l => Battle.StructureSystem.GetBattleSlotStructuresEntityIds(s, l));
    public static List<int> Headquarters(BattleSlotId s) => List(l => Battle.StructureSystem.GetHqEntitiesOfBattleSlot(s, l));
    public static string Kind(int e) => Battle.ConfigDataProviderSystem.TryGetDataIdentifier(e, out var n) ? n : "?";
    public static bool Alive(int e, out DamageModelId m) => Battle.CombatSystem.TryGetDamageModelId(e, out m) && !Battle.CombatSystem.IsDead(m, UnitAttachmentTargeting.Both);
    public static double Army(int slot) { var l = View().StatisticSystemActor.GetArmyScore(Slots[slot]); return l == null || l.Count == 0 ? 0 : Math.Round(l[l.Count - 1].y, 1); }

    private static DetailedFletcher32Checksum _sum;

    public static void PrepareChecksums()
    {
        _sum = null;
        if (!Plugin.Run.AllSystems) return;
        // As shipped the game sums up four systems (entities, positions, resources, outcome). It has switches for about fifty; some are misspelt.
        foreach (var x in typeof(AsyncHuntingConfiguration).GetProperties().Where(x => x.CanWrite && x.PropertyType == typeof(bool) && (x.Name.StartsWith("Checksum_") || x.Name.StartsWith("Chechsum_"))))
            x.SetValue(AsyncHuntingConfiguration.Config, true);
    }

    /// <summary>The state in one number per system, the way the game compares it in multiplayer.</summary>
    public static SortedDictionary<string, uint> Checksums()
    {
        _sum ??= new DetailedFletcher32Checksum(false);
        _sum.NextTick(Tick);
        B.ChecksumSystems(_sum.Cast<ISavegameWriter>());
        var r = new SortedDictionary<string, uint>(StringComparer.Ordinal);
        foreach (var x in _sum._current.Checksums) r[x.Key] = x.Value;
        return r;
    }
}
