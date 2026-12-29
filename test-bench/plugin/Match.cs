// Two AIs of the game against each other, from the headquarters to the end.
using System;
using System.Linq;
using KingArt.BattleLib;
using KingArt.BattleLib.Resources;

namespace TestBench;

internal class Match : IPlay
{
    private readonly Job _j;
    private readonly Log _log;
    private double _next;
    public object End { get; private set; }
    public Match(Job j, Log log) { _j = j; _log = log; Shop.Closed = false; }

    public bool Step()
    {
        // The state is written at the same ticks in every match, or two matches could not be compared.
        var until = (int)Math.Round(_next * Game.Second);
        var over = Pace.Advance(_j, until);
        if (!over && Game.Tick < until) return false;
        Game.Settle();
        var t = Game.Tick / (double)Game.Second;
        double[] Purse(ResourceType r) => Game.Slots.Select(s => Math.Round((double)Battle.ResourceSystem.GetResource(s, r), 1)).ToArray();
        _log.Add(new { t = Math.Round(t, 2), what = "state", units = Game.Slots.Select(s => Game.Units(s).Count), structures = Game.Slots.Select(s => Game.Structures(s).Count),
            army = new[] { Game.Army(0), Game.Army(1) }, requisition = Purse(ResourceType.Requisition), power = Purse(ResourceType.Power), dominion = Purse(ResourceType.Dominion),
            sums = _j.Checksums ? Game.Checksums() : null });
        while (_next <= t + 1e-6) _next += _j.Log;
        if (!over && t < _j.Seconds) return false;
        // A skirmish is lost with the headquarters.
        var stands = Game.Slots.Select(s => Game.Headquarters(s).Count > 0).ToArray();
        End = new { end = over ? "finished" : "time", winner = !over || stands[0] == stands[1] ? 0 : stands[0] ? 1 : 2, seconds = Math.Round(t, 2) };
        return true;
    }
}

internal static class Pace
{
    private static int _tick;
    private static double _since;
    private static object _for;

    /// <summary>Towards that tick at the job's speed.</summary>
    public static bool Advance(Job j, int until)
    {
        var now = UnityEngine.Time.realtimeSinceStartupAsDouble;
        if (!ReferenceEquals(_for, j)) { _for = j; _tick = Game.Tick; _since = now; }
        if (j.Speed == 1) return Game.View().GameFinished; // the game's own frames do it
        if (j.Speed > 1) until = Math.Min(until, _tick + (int)((now - _since) * j.Speed * Game.Second));
        return Game.Advance(Plugin.Run.FrameMs, until);
    }
}
