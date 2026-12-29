// What a run file (run.json) can say. A job without "units" is a match between two AIs; with "units" it is a scenario.
// bench.py checks the file before the game starts; README.md explains every field.
using System.Collections.Generic;

namespace TestBench;

public class RunFile
{
    /// <summary>Leave out what nobody sees (Lean.cs). Only without a window.</summary>
    public bool Lean { get; set; }
    /// <summary>After the jobs: stay in the battle and play what arrives in inbox/.</summary>
    public bool Live { get; set; }
    /// <summary>Let the game sum up about fifty of its systems instead of four, for jobs with "checksums".</summary>
    public bool AllSystems { get; set; }
    /// <summary>Write the names of all units, structures, abilities, upgrades and maps to catalog.json.</summary>
    public bool Catalog { get; set; }
    /// <summary>Milliseconds of simulation for each frame of the game.</summary>
    public double FrameMs { get; set; } = 200;
    public List<Job> Runs { get; set; } = new();
}

public class Job
{
    public string Id { get; set; }
    public string Map { get; set; }
    public int Seed { get; set; } = 1;
    /// <summary>Battle slot 1, then battle slot 2.</summary>
    public Slot[] Slots { get; set; }
    /// <summary>Game time after which it ends undecided.</summary>
    public double Seconds { get; set; } = 1200;
    /// <summary>Game time between two lines of state in the log.</summary>
    public double Log { get; set; } = 10;
    /// <summary>The game's own checksums with every line of state.</summary>
    public bool Checksums { get; set; }
    /// <summary>0: as fast as it goes. 1: normal speed. n: n times normal speed.</summary>
    public double Speed { get; set; }
    /// <summary>GUIDs of plugins whose config file is read again first, to try new numbers without a restart.</summary>
    public string[] Reload { get; set; }

    // Only for scenarios
    public List<UnitSpec> Units { get; set; }
    public List<StructureSpec> Structures { get; set; } = new();
    /// <summary>Corners x, y, x, y, ... of each wall, convex. Units don't walk or see through.</summary>
    public float[][] Walls { get; set; } = System.Array.Empty<float[]>();
    public List<OrderSpec> Orders { get; set; } = new();
    /// <summary>Both sides see the whole field. Off: the fog of war is as in a match.</summary>
    public bool Reveal { get; set; } = true;
    /// <summary>"wiped": over when one side has nobody left. "time": plays all its seconds.</summary>
    public string Until { get; set; } = "wiped";
}

public class Slot
{
    public string Faction { get; set; }
    /// <summary>Difficulty of the game's AI. In a scenario null: nobody commands this side but "orders".</summary>
    public string Ai { get; set; }
    public string Hero { get; set; }
}

public class UnitSpec
{
    public string Name { get; set; }
    /// <summary>A second name that several units can share.</summary>
    public string Group { get; set; }
    public string Unit { get; set; }
    public int Slot { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    /// <summary>Degrees.</summary>
    public float Facing { get; set; }
    public float Health { get; set; } = 1;
    public string[] Upgrades { get; set; }
}

public class StructureSpec
{
    public string Name { get; set; }
    public string Structure { get; set; }
    public int Slot { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
}

public class OrderSpec
{
    /// <summary>Seconds after the start.</summary>
    public double At { get; set; }
    /// <summary>Given again every so many seconds. 0: once.</summary>
    public double Every { get; set; }
    /// <summary>Only once somebody named here has less than this share of its health.</summary>
    public string[] When { get; set; }
    public double Below { get; set; } = 1;
    /// <summary>Names of units, groups, or slot1 / slot2.</summary>
    public string[] Who { get; set; }
    /// <summary>move, attack-move, attack, stop, retreat, capture, ability.</summary>
    public string Do { get; set; }
    public string[] Target { get; set; }
    public float? X { get; set; }
    public float? Y { get; set; }
    public string Ability { get; set; }
    /// <summary>After the orders they have, like Shift.</summary>
    public bool Queue { get; set; }
}
