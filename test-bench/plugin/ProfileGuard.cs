// The end of a match writes XP, statistics and achievements to the player's profile. A test must never do that: the method that
// notices the end is skipped, and no job starts before the skip has been seen working. Reports to the game's telemetry are not sent either.
using Assets.Code.Gameplay;
using Assets.Code.Telemetry;
using HarmonyLib;

namespace TestBench;

internal static class ProfileGuard
{
    private static long _skipped;
    private static int _leaks;
    public static bool Working => _skipped > 0 && _leaks == 0;
    public static string State => $"skipped {_skipped} times, {_leaks} leaks";

    public static void Install()
    {
        var h = new Harmony("dow4.testbench.profileguard");
        void P(System.Type t, string method, string ours) => h.Patch(AccessTools.Method(t, method), new HarmonyMethod(typeof(ProfileGuard), ours));
        P(typeof(GameResultService), nameof(GameResultService.OnUpdate), nameof(Skip));
        P(typeof(GameResultService), nameof(GameResultService.UpdateStatistics), nameof(Leak));     // second line: nothing should get this far
        P(typeof(GameResultService), nameof(GameResultService.UpdateAchievements), nameof(Leak));
        P(typeof(TelemetrySenderService), nameof(TelemetrySenderService.SendEvent), nameof(Quiet));
    }

    private static bool Skip() { _skipped++; return false; }
    private static bool Quiet() => false;
    private static bool Leak() { _leaks++; Plugin.L.LogError("The game tried to write match results; blocked."); return false; }
}
