// Leaves out what nobody sees. The game has switches of its own for most of what it only shows (GameConfiguration): they are set
// here by name, in memory only, before each job. Whether a match stays the same is not assumed: play it with and without --full
// and with "checksums", then ./bench.py compare the two runs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Assets.Code.Application.ApplicationSequenceTasks;
using Assets.Code.UI.com.kingart.dow.ui.ViewModels;
using BepInEx;
using Configs.Configurations;
using HarmonyLib;
using KingArt.Application;
using KingArt.BattleLib.Util;
using KingArt.GameCore.ApplicationState;
using UnityEngine;

namespace TestBench;

internal static class Lean
{
    private static bool _said;

    // Left alone because the simulation may listen to them: DisableCombatDirector, ProjectilesDisabled, EnableCoDiVehicleSteering, SgModelsCanAppplyForcesInCodi.
    private const string Off = "PRELOAD_SPEAKERPORTRAITS PRELOAD_ENDSCREEN_PORTRAITS PRELOAD_MODELDATA PRELOAD_MODEL_VFX PRELOAD_VEHICLEDATA PRELOAD_VEHICLE_VFX PRELOAD_STRUCTURES "
        + "PRELOAD_STRUCTURE_VFX PRELOAD_WEAPONS PRELOAD_UNITCARDS PRELOAD_PROJECTILES PRELOAD_DEPLOYDATA PRELOAD_ENVIRONMENT_VFX PRELOAD_SELECTIONCCIRCLES PRELOAD_GROUNDINDICATORS "
        + "PRELOAD_INGAMENOTIFICATIONS PRELOAD_FALLBACK PRELOAD_AUDIO PRELOAD_SHOUTS EnableCorpses EnableCorpsePartEntities DrawUnitOutlines DrawUnitCircles AnimatedPortrait "
        + "SpawnECSEffects SpawnECSLights LoadECSBackgroundSubScenes EnableArmyPainterScenePreloading MinimapInfluenceAreasEnabled";
    private const string On = "UseMaxLOD3ForMeshes UseMaxLOD3ForTextures VFXDisabled MuzzleFlashVFXDisabled ProjectileVFXDisabled ChargingEffectVFXDisabled CoolingDownEffectVFXDisabled "
        + "MeleeEffectVFXDisabled ImpactEffectVFXDisabled DecalEffectVFXDisabled VisualEffectVFXDisabled SpawnCoDiEncounterDustDisabled DynamicDecalVFXDisabled StaticDecalVFXDisabled "
        + "DisableStealthVisualization DisableArmorOfContemptVisualization DisableExplosionVFX DisableCombatDirectorVFX_SFX DisableGroundIndicators";

    /// <summary>The game times some hundred parts of every tick for a developers' overlay that nobody opens: about a twentieth of the simulation's time.</summary>
    public static void Install()
    {
        const string game = "GameAssembly.dll", nothing = "31 c0 0f 1f 00"; // instead of the call that reads the clock: 0
        Native.Change(game, 0x3080738, "e8 b3 34 3e fd", nothing, "PerformanceTracker.Push");
        Native.Change(game, 0x3080750, "40 53 48 83 ec 40 0f 29 74 24 30", "c3", "PerformanceTracker.Pop");
        Native.Change(game, 0x30805f0, "e8 fb 35 3e fd", nothing, "ScopedPerformanceTracker");
        Native.Change(game, 0x3080600, "40 53 48 83 ec 40 0f 29 74 24 30", "c3", "ScopedPerformanceTracker.Dispose");
        // The interface builds its widgets in stock, over 100,000 objects in a match: none in stock (the count to build becomes 0), made when asked for.
        Native.Change(game, 0x3b9f436, "44 8b d2 4c 8b c9", "45 31 d2", "InstancePool.PreloadInstances");
        Native.Change(game, 0xbd4050, "48 89 5c 24 08 48 89 74 24 18", "c3", "NoosphereNetworkVisualOverlay.Update"); // draws only, and without effects it fails in every frame
        Native.Change(game, 0x5b0706, "76 0b 33 d2", "90 90", "IISViewModel.OnUpdate"); // the warning about flashing lights: gone at once, not after ten seconds
        var h = new Harmony("dow4.testbench.lean");
        h.Patch(AccessTools.Method(typeof(SplashScreenViewModel), nameof(SplashScreenViewModel.Prepare)), postfix: new HarmonyMethod(typeof(Lean), nameof(Splash)));
        h.Patch(AccessTools.Method(typeof(ShowLaunchSequenceTask), nameof(ShowLaunchSequenceTask.Run)), new HarmonyMethod(typeof(Lean), nameof(NoFlight)));
        h.Patch(AccessTools.Method(typeof(BattleSerializationUtil), nameof(BattleSerializationUtil.GetAllScenarioConfigNames)), postfix: new HarmonyMethod(typeof(Lean), nameof(OurMaps)));
        Plugin.L.LogInfo("Lean: the game's own time keeping and the stock of widgets are off.");
    }

    private static SplashScreenViewModel _splash;
    private static void Splash(SplashScreenViewModel __instance) => _splash = __instance;
    /// <summary>The flight to the planet before a first match.</summary>
    private static bool NoFlight(ref Il2CppSystem.Threading.Tasks.Task __result) { __result = Il2CppSystem.Threading.Tasks.Task.CompletedTask; return false; }

    /// <summary>The start reads the files of every map and mission of the game: seven seconds. Of ours only, and of those that our own maps are made from.</summary>
    private static void OurMaps(Il2CppSystem.Collections.Generic.List<string> __result)
    {
        var want = new HashSet<string>(Plugin.Run.Runs.Select(x => x.Map));
        var made = Path.Combine(Paths.BepInExRootPath, "DoW4MapLoader", "maps");
        if (Directory.Exists(made)) foreach (var f in Directory.GetFiles(made, "*.dow4map")) { using var d = JsonDocument.Parse(File.ReadAllText(f)); want.Add(d.RootElement.GetProperty("base").GetString()); }
        if (Plugin.Run.Catalog || Plugin.Run.Live) return;
        var all = __result.Count; var keep = new List<string>();
        for (var i = 0; i < all; i++) if (want.Contains(Path.GetFileNameWithoutExtension(__result[i]))) keep.Add(__result[i]);
        if (keep.Count == 0) { Plugin.L.LogWarning($"Lean: none of our maps among the game's {all}, all stay"); return; }
        __result.Clear(); foreach (var x in keep) __result.Add(x);
        Plugin.L.LogInfo($"Lean: {keep.Count} of {all} maps: {string.Join(", ", keep)}");
    }

    private static string _state;
    private static int _frame;
    private static double _at;

    /// <summary>Every frame until the first match: no limit on the frames (the start does a step or so in each)</summary>
    public static void Start(ApplicationState? state)
    {
        var now = state?.ToString() ?? "nothing yet";
        if (QualitySettings.vSyncCount != 0) QualitySettings.vSyncCount = 0;
        if (UnityEngine.Application.targetFrameRate != -1) { Plugin.L.LogInfo($"Lean: {UnityEngine.Application.targetFrameRate} frames a second was the limit"); UnityEngine.Application.targetFrameRate = -1; }
        var t = Time.realtimeSinceStartupAsDouble;
        if (_splash != null) { var x = _splash; _splash = null; x.GoTOIISScreen(); } // the makers' logos
        if (_state == now) return;
        Plugin.L.LogInfo($"Start: {now} at {t:0.0}s, {Time.frameCount - _frame} frames in {t - _at:0.0}s before it");
        _state = now; _frame = Time.frameCount; _at = t;
    }

    /// <summary>Ends the game at once: everything is written by now, and the game would take ten seconds and more to put its interface away (once it crashed there).</summary>
    public static void End() => System.Diagnostics.Process.GetCurrentProcess().Kill();

    /// <summary>Before a match is loaded; the game may have read its settings again since the last one.</summary>
    public static void Prepare()
    {
        var want = Off.Split(' ').ToDictionary(x => x, _ => false); foreach (var x in On.Split(' ')) want[x] = true;
        var g = GameConfiguration.MainGameConfig ?? throw new Exception("lean: the game has no configuration yet");
        var was = new List<string>();
        foreach (var (name, value) in want.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var p = typeof(GameConfiguration).GetProperty(name);
            if (p == null || p.PropertyType != typeof(bool) || !p.CanWrite) throw new Exception("lean: the game has no switch " + name);
            was.Add($"{name}: {p.GetValue(g)} -> {value}");
            p.SetValue(g, value);
            if ((bool)p.GetValue(g) != value) throw new Exception($"lean: {name} does not stay {value}");
        }
        if (!_said) { _said = true; Plugin.L.LogInfo("Lean: " + string.Join(", ", was)); }
    }
}
