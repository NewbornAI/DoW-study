// Lets the game run with -nographics. Without a graphics device Unity's Entities Graphics package switches itself off, but
// the game's decal and unit-model systems still register their meshes and materials with it and crash on its missing
// renderer. Here the registrations are only written down: ids are handed out, nothing is drawn. Engine functions that crash
// without a device are made to return at once, in memory only, and only if the engine is the build they were found in.
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Unity.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace TestBench;

internal static class NoGraphics
{
    public static bool On;
    private static uint _next;
    private static readonly Dictionary<IntPtr, uint> Ids = new();
    private static readonly Dictionary<uint, UnityEngine.Object> Things = new();

    // UnityPlayer.dll 6000.3.23f1: offset, the bytes that must be there, what it is.
    private static readonly (int At, string Bytes, string What)[] Engine =
    {
        (0x491c80, "48 89 6c 24 18 57 48 83 ec 30 48 8b 2d 27 0e d5 01", "custom render texture update"),
    };

    private static void SkipEngineParts()
    {
        foreach (var e in Engine) Native.Change("UnityPlayer.dll", e.At, e.Bytes, "c3", e.What); // ret
    }

    public static void Install()
    {
        On = SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null;
        if (!On) return;
        var h = new Harmony("dow4.testbench.nographics");
        void P(string game, string ours) => h.Patch(AccessTools.Method(typeof(EntitiesGraphicsSystem), game), new HarmonyMethod(typeof(NoGraphics), ours));
        P(nameof(EntitiesGraphicsSystem.RegisterMesh), nameof(RegisterMesh)); P(nameof(EntitiesGraphicsSystem.RegisterMaterial), nameof(RegisterMaterial));
        P(nameof(EntitiesGraphicsSystem.UnregisterMesh), nameof(Skip)); P(nameof(EntitiesGraphicsSystem.UnregisterMaterial), nameof(Skip));
        P(nameof(EntitiesGraphicsSystem.GetMesh), nameof(GetMesh)); P(nameof(EntitiesGraphicsSystem.GetMaterial), nameof(GetMaterial));
        // Systems that only prepare what is drawn, and that use the missing renderer or fill the log with errors.
        void Off(Type t, string method) => h.Patch(AccessTools.Method(t, method), new HarmonyMethod(typeof(NoGraphics), nameof(Skip)));
        Off(typeof(KingArt.ECS.Systems.RegisterOriginalMaterialsSystem), "OnUpdate");
        Off(typeof(KingArt.ECS.Systems.EntityRendererTogglerSystem), "OnUpdate");
        Off(typeof(Assets.Code.Camera.CameraCulling.ExemptedCameraOccluderProcessMaterialSystem), "OnUpdate");
        Off(typeof(KingArt.Rendering.Decal.DecalSystem), "OnUpdate");
        Off(typeof(TheVegetationEngine.TVEGlobalVolume), "LateUpdate");
        // Buffers for compute shaders are refused without a device; a plain vertex buffer is not.
        h.Patch(AccessTools.Method(typeof(GraphicsBuffer), nameof(GraphicsBuffer.InternalInitialization)), new HarmonyMethod(typeof(NoGraphics), nameof(PlainBuffer)));
        // Unit colours are painted into textures on the graphics card; the units load without them.
        foreach (var m in typeof(KingArt.Dow.ArmyPainter.ArmyPainterModelBaker).GetMethods().Where(m => m.Name == "Bake")) h.Patch(m, new HarmonyMethod(typeof(NoGraphics), nameof(Skip)));
        // Without a device a compute shader has no programs, and asking for one throws; running one does nothing.
        h.Patch(AccessTools.Method(typeof(ComputeShader), nameof(ComputeShader.FindKernel)), new HarmonyMethod(typeof(NoGraphics), nameof(FindKernel)));
        SkipEngineParts();
        Plugin.L.LogInfo("No graphics device: rendering registrations are only written down.");
    }

    private static uint Id(UnityEngine.Object o)
    {
        if (o == null) return 0;
        if (!Ids.TryGetValue(o.Pointer, out var i)) { Ids[o.Pointer] = i = ++_next; Things[i] = o; }
        return i;
    }

    private static bool RegisterMesh(Mesh mesh, ref BatchMeshID __result) { __result = new BatchMeshID { value = Id(mesh) }; return false; }
    private static bool RegisterMaterial(Material material, ref BatchMaterialID __result) { __result = new BatchMaterialID { value = Id(material) }; return false; }
    private static bool GetMesh(BatchMeshID mesh, ref Mesh __result) { __result = Things.TryGetValue(mesh.value, out var o) ? o.TryCast<Mesh>() : null; return false; }
    private static bool GetMaterial(BatchMaterialID material, ref Material __result) { __result = Things.TryGetValue(material.value, out var o) ? o.TryCast<Material>() : null; return false; }
    private static bool FindKernel(ref int __result) { __result = 0; return false; }
    private static void PlainBuffer(ref GraphicsBuffer.Target target) => target = GraphicsBuffer.Target.Vertex;
    private static bool Skip() => false;
}
