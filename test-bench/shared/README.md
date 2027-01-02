> **This page has moved.** The current version is in dow-STC: [test-bench/shared/README.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/test-bench/shared/README.md). This copy is no longer updated.

# Shared by every bench

*Starts Dawn of War IV in a private copy, without graphics, with less memory, and without touching your profile. What is played there is up to the bench that uses it.*

The test bench uses it, and so can any other tool that runs the game by itself. The files know nothing about the bench they are in.

| File | Does |
|---|---|
| [`game.py`](game.py) | Finds Steam, the game and Proton. Makes private copies, starts and ends them, builds a plugin, and closes a game before the PC runs out of memory |
| [`NoGraphics.cs`](plugin/NoGraphics.cs) | Keeps the game from crashing without a graphics device |
| [`Lean.cs`](plugin/Lean.cs) | Leaves out what nobody sees: about 2 GB less memory |
| [`Startup.cs`](plugin/Startup.cs) | No logos, no warning, Space on "press any key", silence, lowest graphics |
| [`ProfileGuard.cs`](plugin/ProfileGuard.cs) | Keeps tests out of your XP, statistics and achievements |
| [`Native.cs`](plugin/Native.cs) | Changes the game's machine code in memory, only where the expected bytes stand |

How it works inside: [the Test Bench note](../../notes/test-bench.md).

## Use it in your own bench

1. **Pin a version.** Add this repository as a submodule. Its later changes then can't alter your results until you move the pin.

   ```bash
   git submodule add https://github.com/NewbornAI/DoW-study.git
   ```

2. **Compile the C# files into your plugin.** In the `.csproj`:

   ```xml
   <ItemGroup>
     <Compile Include="../DoW-study/test-bench/shared/plugin/*.cs" LinkBase="shared" />
     <Using Include="Headless" />
   </ItemGroup>
   ```

3. **Call them from your plugin.** In `Load`, in this order: set `Shared.L` to your log, then `ProfileGuard.Install()`, `NoGraphics.Install()`, `Startup.SkipScreens()`, `Lean.Install(maps)` and `Startup.AllowBackground()`. Until the menu, call `Lean.Start(state)` and `Startup.PassLogos()` in every frame. Before each match, call `Lean.Prepare()`, and don't start one unless `ProfileGuard.Working` is true. [`Plugin.cs`](../plugin/Plugin.cs) and [`Loop.cs`](../plugin/Loop.cs) show all of it.

4. **Start the game from Python.**

   ```python
   import sys; sys.path.insert(0, 'DoW-study/test-bench/shared')
   import game

   copy = game.Copy('instances/1'); copy.make()
   game.enough('lean')                                   # a Mistake when there isn't enough memory
   notes = copy.bepinex / 'config/memory.json'
   g = copy.start(['-batchmode', '-nographics'], notes)  # your plugin goes into copy.bepinex / 'plugins' before this
   g.wait(); print(game.seen(notes))                     # the most it held; "low" if it was closed for lack of memory
   ```

Several copies can run side by side, each in its own folder. All benches on a PC share one `~/.cache/dow4-test-bench/machine.json`, so `./bench.py setup` in the test bench is enough for all of them.
