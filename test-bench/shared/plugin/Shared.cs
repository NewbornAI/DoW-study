// What a bench plugin needs whatever it plays: compiled into the plugin of each bench (../README.md). Nothing here knows a bench or its run file.
using BepInEx.Logging;

namespace Headless;

internal static class Shared
{
    /// <summary>The log of the plugin this is part of. Set it before anything else.</summary>
    public static ManualLogSource L;
}
