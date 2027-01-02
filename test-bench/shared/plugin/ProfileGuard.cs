// The end of a match writes XP, statistics and achievements to the player's profile. A test must never do that: the method that
// notices the end is skipped, and no job starts before the skip has been seen working. Reports to the game's telemetry are not sent either.
using System;
using System.Linq;
using Assets.Code.Gameplay;
using Assets.Code.Telemetry;
using Assets.Code.UserProfile;
using HarmonyLib;
using KingArt.GameCore;

namespace Headless;

internal static class ProfileGuard
{
    public static long Skipped;
    public static int Leaks;
    public static bool Working => Skipped > 0 && Leaks == 0;
    public static string State => $"skipped {Skipped} times, {Leaks} leaks";

    public static void Install()
    {
        var h = new Harmony("dow4.headless.profileguard");
        void P(Type t, string method, string ours) => h.Patch(AccessTools.Method(t, method), new HarmonyMethod(typeof(ProfileGuard), ours));
        P(typeof(GameResultService), nameof(GameResultService.OnUpdate), nameof(Skip));
        P(typeof(GameResultService), nameof(GameResultService.UpdateStatistics), nameof(Leak));     // second line: nothing should get this far
        P(typeof(GameResultService), nameof(GameResultService.UpdateAchievements), nameof(Leak));
        P(typeof(TelemetrySenderService), nameof(TelemetrySenderService.SendEvent), nameof(Quiet));
    }

    /// <summary>The counters a finished match would raise, read from the player's profile.</summary>
    public static string Counters()
    {
        try
        {
            var u = ServiceLocator.GetService<IUserProfileManager>();
            return string.Join(" ", new[] { "MatchesWon", "UnitsKilled", "UnitsProduced", "RestoredUnits", "DropPodsDeployedCount", "MissionFinished" }.Select(n => $"{n}={u.GetIntValue(n)}"))
                + $" achievements={u.GetCompletedAchievements()?.Count}";
        }
        catch (Exception e) { return "unreadable: " + e.Message; }
    }

    private static bool Skip() { Skipped++; return false; }
    private static bool Quiet() => false;
    private static bool Leak() { Leaks++; Shared.L.LogError("The game tried to write match results; blocked."); return false; }
}
