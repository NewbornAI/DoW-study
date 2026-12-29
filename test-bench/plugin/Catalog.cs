// The names to use in a scenario, as this build of the game (and the mods in it) has them.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using KingArt.BattleLib.Util;
using KingArt.Data;

namespace TestBench;

internal static class Catalog
{
    public static void Write()
    {
        var all = new SortedDictionary<string, string[]>();
        void Add(string what, Func<IEnumerable<string>> names)
        {
            try { all[what] = names().Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray(); }
            catch (Exception e) { Plugin.L.LogWarning($"Catalog, {what}: {e.Message}"); }
        }
        Add("units", () => Keys(UnitData.DataByName));
        Add("structures", () => Keys(StructureData.DataByName));
        Add("maps", () => { var l = BattleSerializationUtil.GetAllScenarioConfigNames(); var r = new List<string>(); for (var i = 0; i < l.Count; i++) r.Add(Path.GetFileNameWithoutExtension(l[i])); return r; });
        File.WriteAllText(Path.Combine(Plugin.Dir, "catalog.json"), JsonSerializer.Serialize(all, Plugin.Json));
    }

    private static IEnumerable<string> Keys<T>(Il2CppSystem.Collections.Generic.Dictionary<string, T> d) { var r = new List<string>(); foreach (var x in d) r.Add(x.Key); return r; }
}
