using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace SafeRetreat;

[BepInPlugin(Guid, "Safe Retreat", Version)]
public class Plugin : BasePlugin
{
    public const string Guid = "dow4.saferetreat";
    public const string Version = "0.1.0";

    internal static ManualLogSource L;
    internal static ConfigEntry<bool> ModEnabled;
    internal static ConfigEntry<bool> DebugLog;
    internal static ConfigEntry<float> ThreatThreshold;
    private static Harmony _harmony;

    public override void Load()
    {
        L = Log;
        ModEnabled = Config.Bind("General", "Enabled", true,
            "Enable threat-aware intermediate waypoint routing during Retreat.");
        DebugLog = Config.Bind("Debug", "LogDecisions", true,
            "Log throttled retreat routing decisions (triggered vs skipped) to BepInEx/LogOutput.log.");
        ThreatThreshold = Config.Bind("Tuning", "ThreatThreshold", 0.01f,
            "Minimum enemy path threat required before intervening with a safe-corridor waypoint.");

        _harmony = new Harmony(Guid);
        _harmony.PatchAll(typeof(Plugin).Assembly);

        L.LogInfo($"Safe Retreat {Version} loaded (Enabled={ModEnabled.Value}, ThreatThreshold={ThreatThreshold.Value:F2}).");
    }

    internal static void Dbg(string msg)
    {
        if (DebugLog.Value)
            L.LogInfo($"[SafeRetreat] {msg}");
    }
}
