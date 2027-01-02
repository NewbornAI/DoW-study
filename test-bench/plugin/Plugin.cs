// Does nothing unless BepInEx/config/TestBench/run.json exists when the game starts. Then it plays the jobs in it, one after
// another, and writes log/<id>.jsonl for each and one line per job to results.jsonl.
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace TestBench;

[BepInPlugin("dow4.testbench", "Test Bench", "1.0.0")]
public class Plugin : BasePlugin
{
    internal static ManualLogSource L;
    internal static RunFile Run;
    internal static string Dir => Path.Combine(Paths.ConfigPath, "TestBench");
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public override void Load()
    {
        L = Shared.L = Log;
        var file = Path.Combine(Dir, "run.json");
        if (!File.Exists(file)) { L.LogInfo("No run.json: inert."); return; }
        try
        {
            Run = JsonSerializer.Deserialize<RunFile>(File.ReadAllText(file), Json);
            ProfileGuard.Install();
            NoGraphics.Install();
            Startup.SkipScreens();
            if (Run.Lean) Lean.Install(Run.Catalog || Run.Live ? null : Run.Runs.Select(x => x.Map));
            Shop.Install();
            Startup.AllowBackground();
            // The game repeats some errors thousands of times. Without a call stack for each, the log stays small.
            foreach (var t in new[] { LogType.Log, LogType.Warning, LogType.Error }) UnityEngine.Application.SetStackTraceLogType(t, StackTraceLogType.None);
            AddComponent<Loop>();
        }
        // The launcher waits for this file; a game that sits in its menu helps nobody.
        catch (Exception e) { File.WriteAllText(Path.Combine(Dir, "fatal.txt"), e.ToString()); L.LogError(e); System.Diagnostics.Process.GetCurrentProcess().Kill(); }
    }
}
