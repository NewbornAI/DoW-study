// Getting the game ready with nobody at the keyboard: background running, silence, minimum graphics (in memory only:
// ISettingsService.Apply would write the settings file), no logos and no warning, and Space on the "press any key" screen.
using System;
using Assets.Code.UI.com.kingart.dow.ui.ViewModels;
using HarmonyLib;
using KingArt.Application;
using KingArt.GameCore;
using KingArt.GameSettings.Public;
using KingArt.Settings;
using Unity.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace Headless;

internal static class Startup
{
    private static readonly string[] Quality = { "quality_preset", "texture_quality", "model_quality", "model_preview_quality", "environment_quality",
        "light_quality", "shadow_quality", "vfx_quality", "dynamic_objects_quality", "postprocessing_quality" };
    private static bool _low;

    private static SplashScreenViewModel _logos;
    private static void Logos(SplashScreenViewModel __instance) => _logos = __instance;

    /// <summary>In every mode, also with graphics and with --full: nothing of a match depends on these screens.</summary>
    public static void SkipScreens()
    {
        Native.Change("GameAssembly.dll", 0x5b0706, "76 0b 33 d2", "90 90", "IISViewModel.OnUpdate"); // the warning about flashing lights: gone at once, not after ten seconds
        new Harmony("dow4.headless.startup").Patch(AccessTools.Method(typeof(SplashScreenViewModel), nameof(SplashScreenViewModel.Prepare)), postfix: new HarmonyMethod(typeof(Startup), nameof(Logos)));
    }

    /// <summary>Every frame until the menu: on from the makers' logos as soon as they are there.</summary>
    public static void PassLogos() { if (_logos != null) { var x = _logos; _logos = null; x.GoTOIISScreen(); } }

    public static void AllowBackground()
    {
        UnityEngine.Application.runInBackground = true;
        try { InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus; }
        catch (Exception e) { Shared.L.LogWarning("Background input: " + e.Message); }
    }

    public static void LowGraphics()
    {
        _low = true;
        var ss = ServiceLocator.GetService<ISettingsService>();
        foreach (var k in Quality)
            try { var s = ss.GetSetting(k); if (s != null) s.Value = "low"; } catch (Exception e) { Shared.L.LogWarning($"{k}: {e.Message}"); }
        var g = ServiceLocator.GetService<GraphicSettingsManager>();
        foreach (var a in new Action[] { () => g.ApplyTextureQualitySetting(), () => g.ApplyLightQualitySettings(), () => g.ApplyShadowQualitySettings(),
                     () => g.ApplyEnvironmentQualitySettings(), () => g.ApplyPostProcessingQualitySettings() })
            try { a(); } catch (Exception e) { Shared.L.LogWarning("Graphics: " + e.Message); }
    }

    /// <summary>Every frame: the game sets its own values again on some events.</summary>
    public static void Keep(int mipLimit = 3, float? textureBudgetMb = null)
    {
        if (AudioListener.volume != 0f) AudioListener.volume = 0f;
        if (!_low) return;
        if (QualitySettings.vSyncCount != 0) QualitySettings.vSyncCount = 0;
        if (UnityEngine.Application.targetFrameRate != -1) UnityEngine.Application.targetFrameRate = -1;
        if (QualitySettings.globalTextureMipmapLimit != mipLimit) QualitySettings.globalTextureMipmapLimit = mipLimit;
        if (textureBudgetMb is { } mb && QualitySettings.streamingMipmapsMemoryBudget != mb) QualitySettings.streamingMipmapsMemoryBudget = mb;
    }

    /// <summary>Before the game closes by itself: drop the unsaved settings.</summary>
    public static void Undo()
    {
        _low = false;
        try { ServiceLocator.GetService<ISettingsService>()?.Discard(); } catch { }
    }

    /// <summary>With a window: the camera to where the scenario is. The picture's z is the simulation's -y.</summary>
    public static void LookAt(float x, float y)
    {
        try { UnityEngine.Object.FindObjectOfType<KingArt.Cameras.RTS.RTSCamera>()?.FocusOnPosition(new Vector3(x, 0, -y), true); }
        catch (Exception e) { Shared.L.LogWarning("Camera: " + e.Message); }
    }

    public static unsafe void Space(bool down)
    {
        var kb = Keyboard.current;
        if (kb == null) return;
        var buffer = StateEvent.From(kb, out var ptr, Allocator.Temp);
        try
        {
            var state = (byte*)ptr.m_EventPtr + 24; // InputEvent (20 bytes) + FourCC stateFormat
            var k = (int)Key.Space;
            if (down) state[k / 8] |= (byte)(1 << (k % 8)); else state[k / 8] &= (byte)~(1 << (k % 8));
            InputSystem.QueueEvent(ptr);
        }
        finally { buffer.Dispose(); }
    }
}
