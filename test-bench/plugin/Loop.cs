// Menu -> job -> job -> ... -> end. With "live" the last battle stays open and plays what arrives in inbox/.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BepInEx.Unity.IL2CPP;
using KingArt.GameCore.ApplicationState;
using UnityEngine;

namespace TestBench;

/// <summary>What a job does once its battle is loaded.</summary>
internal interface IPlay
{
    /// <summary>Called every frame. True when it is over; then End says how.</summary>
    bool Step();
    object End { get; }
}

public class Loop : MonoBehaviour
{
    private enum Phase { Menu, Between, Loading, Playing, Waiting }
    private Phase _phase;
    private readonly Queue<Job> _jobs = new();
    private Job _job, _loaded;
    private IPlay _play;
    private Log _log;
    private Il2CppSystem.Threading.Tasks.Task _start;
    private IntPtr _old;
    private double _since, _space, _spaceUp, _menu = -1, _look, _load;
    private bool _low;
    private static double Now => Time.realtimeSinceStartupAsDouble;

    private void Awake() { foreach (var j in Plugin.Run.Runs) _jobs.Enqueue(j); }

    private void Update()
    {
        try
        {
            if (NoGraphics.On) Startup.Keep();
            switch (_phase)
            {
                case Phase.Menu: Menu(); break;
                case Phase.Between: Next(); break; // a frame of its own: a job that can't start must not take the next one with it
                case Phase.Loading: Loading(); break;
                case Phase.Playing: if (_play.Step()) Finish(_play.End); break;
                case Phase.Waiting: Inbox(); break;
            }
        }
        catch (Exception e)
        {
            Plugin.L.LogError(e);
            var cause = e; while (cause.InnerException != null) cause = cause.InnerException;
            if (_job == null) { File.WriteAllText(Path.Combine(Plugin.Dir, "fatal.txt"), e.ToString()); Quit(); return; }
            _loaded = null; // whatever state that battle is in, the next job gets a new one
            Finish(new { end = "error", error = cause.Message });
        }
    }

    private void Set(Phase p) { _phase = p; _since = Now; }

    private void Menu()
    {
        var state = Game.State();
        if (Plugin.Run.Lean) Lean.Start(state);
        // "Press any key"
        if (state == ApplicationState.IIS && (Plugin.Run.Lean || Now > 8) && Now >= _space) { _space = Now + (Plugin.Run.Lean ? 0.5 : 6); _spaceUp = Now + 0.2; Startup.Space(true); }
        if (_spaceUp > 0 && Now >= _spaceUp) { _spaceUp = 0; Startup.Space(false); }
        if (state != ApplicationState.MainMenu) { _menu = -1; return; }
        if (_menu < 0) _menu = Now;
        if (Now - _menu < (Plugin.Run.Lean ? 0.5 : 3)) return;
        if (!_low) { _low = true; if (NoGraphics.On) Startup.LowGraphics(); if (Plugin.Run.Catalog) Catalog.Write(); }
        Next();
    }

    private void Next()
    {
        if (_jobs.Count == 0) { if (Plugin.Run.Live) { Set(Phase.Waiting); Status("waiting"); } else Quit(); return; }
        _job = _jobs.Dequeue();
        Status("loading " + _job.Id); _since = Now; _load = 0;
        _log = new Log(_job);
        foreach (var id in _job.Reload ?? Array.Empty<string>())
        {
            if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(id, out var p) || p.Instance is not BasePlugin plugin) throw new Exception($"no plugin {id} to reload");
            if (!File.Exists(plugin.Config.ConfigFilePath)) throw new Exception($"{id} has no config file to read again");
            plugin.Config.Reload();
        }
        if (Plugin.Run.Live && _loaded != null && _job.Units != null && Same(_loaded, _job)) { _loaded = _job; _load = 0; Begin(); return; }
        if (Plugin.Run.Lean) Lean.Prepare();
        Shop.Closed = _job.Units != null;
        _old = Game.Pointer; Set(Phase.Loading); _start = Game.Start(_job); // from a running battle too: that takes seconds, the way through the menu longer
    }

    /// <summary>Can b be played in the battle that a left? Walls stay, so then it needs a new one.</summary>
    private static bool Same(Job a, Job b) => a.Map == b.Map && a.Units != null && a.Walls.Length == 0 && a.Slots.Zip(b.Slots).All(x => x.First.Faction == x.Second.Faction && x.First.Hero == x.Second.Hero);

    private void Loading()
    {
        if (_start.IsFaulted) throw new Exception("the start failed: " + _start.Exception?.ToString());
        if (Now - _since > 300) throw new Exception($"not loaded after 300 s (state {Game.State()})");
        if (Game.State() != ApplicationState.Ingame || Game.Pointer == _old || !Game.Ready()) return;
        _loaded = _job; _load = Math.Round(Now - _since, 1);
        Begin();
    }

    private void Begin()
    {
        if (_job.Checksums) Game.PrepareChecksums();
        _play = _job.Units != null ? new Scenario(_job, _log) : new Match(_job, _log);
        Set(Phase.Playing); Status("playing " + _job.Id);
    }

    private void Finish(object end)
    {
        var line = JsonSerializer.SerializeToNode(end, end.GetType(), Plugin.Json).AsObject();
        line["id"] = _job.Id; line["loadSeconds"] = _load; line["playSeconds"] = Math.Round(Now - _since, 1);
        _log?.Close();
        File.AppendAllText(Path.Combine(Plugin.Dir, "results.jsonl"), line.ToJsonString(Plugin.Json) + "\n");
        _job = null; _play = null; _log = null; Set(Phase.Between);
    }

    private void Inbox()
    {
        if (Now < _look) return;
        _look = Now + 0.25;
        if (File.Exists(Path.Combine(Plugin.Dir, "stop"))) { Quit(); return; }
        var box = Path.Combine(Plugin.Dir, "inbox"); Directory.CreateDirectory(box);
        foreach (var f in Directory.GetFiles(box, "*.json").OrderBy(x => x, StringComparer.Ordinal))
        {
            var run = JsonSerializer.Deserialize<RunFile>(File.ReadAllText(f), Plugin.Json); File.Delete(f);
            foreach (var j in run.Runs) _jobs.Enqueue(j);
        }
        if (_jobs.Count > 0) Next();
    }

    private static void Status(string s) { File.WriteAllText(Path.Combine(Plugin.Dir, "status.txt"), s); Plugin.L.LogInfo(s); }

    /// <summary>At once: everything is written by now, and the game would take ten seconds and more to put its interface away.</summary>
    private static void Quit() { Status("done"); System.Diagnostics.Process.GetCurrentProcess().Kill(); }
}

/// <summary>One line of JSON for everything that happens. "t" is the game time in seconds since the start.</summary>
internal class Log
{
    private readonly StreamWriter _w;
    public Log(Job j)
    {
        var dir = Path.Combine(Plugin.Dir, "log"); Directory.CreateDirectory(dir);
        _w = new StreamWriter(Path.Combine(dir, j.Id + ".jsonl"), false) { AutoFlush = true };
        Add(new { what = "job", job = j });
    }
    public void Add(object o) => _w.WriteLine(JsonSerializer.Serialize(o, o.GetType(), Plugin.Json));
    public void Close() => _w.Dispose();
}
