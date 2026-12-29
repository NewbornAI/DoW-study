// Changes the game's machine code, in memory only, and only where exactly the expected bytes stand: after an update of the game it refuses.
using System;
using System.Linq;
using System.Runtime.InteropServices;

namespace TestBench;

internal static class Native
{
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32")] private static extern bool VirtualProtect(IntPtr at, IntPtr size, uint protect, out uint old);

    private static byte[] Hex(string s) => s.Split(' ').Select(x => Convert.ToByte(x, 16)).ToArray();

    public static void Change(string module, int at, string have, string want, string what)
    {
        var p = GetModuleHandleW(module) + at; var expected = Hex(have); var now = new byte[expected.Length]; var b = Hex(want);
        Marshal.Copy(p, now, 0, now.Length);
        if (!now.SequenceEqual(expected)) throw new Exception($"another build of {module}: {what} is not at {at:x}");
        if (!VirtualProtect(p, (IntPtr)b.Length, 0x40, out var old)) throw new Exception("could not change " + what);
        Marshal.Copy(b, 0, p, b.Length);
        VirtualProtect(p, (IntPtr)b.Length, old, out _);
    }
}
