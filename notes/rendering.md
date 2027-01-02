> **This page has moved.** The current version is in dow-STC: [notes/game/rendering.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/notes/game/rendering.md). This copy is no longer updated.

# Dawn of War IV — Rendering, Materials & Custom Models

*How the game draws its units and buildings, and how to hide, fade, recolour or replace them in a mod.*

## TL;DR

- **To hide something, stop drawing it.** Use `renderer.forceRenderingOff = true`. Removing its texture only turns it white.
- **To make a unit see-through, use a transparent `HDRP/Lit` material.** We tested it in-game. Fading the unit's own shader the same way doesn't work.
- **Alpha clipping does nothing on `HDRP/Lit` here.** To cut holes, use a transparent material with a texture that has holes in it, or copy one of the game's own cutout materials.
- **Units change material when they change level of detail (LOD).** A material you set directly on a renderer gets replaced. The game has an override slot that survives this, but its own effects use the same slot.
- **`HDRP/Lit` works for custom models.** The Hexmark Destroyer, a custom unit, is drawn with it in-game. `HDRP/Unlit` is fine for solid, glowing parts, but it can't be made transparent here.
- **Models are pooled and reused.** Undo your changes when a unit disappears, or they may show up on another one.
- **Visual changes shouldn't desync multiplayer**, as long as they never touch the simulation. This is a conclusion from the code, not a test.

## 1. What draws what

The game runs on Unity 6000.3.23f1 with the High Definition Render Pipeline (HDRP).

| On screen | Drawn by | Where to look |
|---|---|---|
| Units, vehicles, buildings | Normal Unity renderers, managed by the game's LOD and Army Painter code | `ModelLODController`, `ModelLODMeshEntry` |
| Map props and clutter | Unity's Entities Graphics: there is no `Renderer` object to grab | `EntitiesGraphicsSystem`, `EntityRendererTogglerSystem` |
| Interface and portraits | Unity UI; PNG transparency works as usual | `Image`, `RawImage` |

Army-painted models can also be drawn through Entities Graphics (`EntityRuntimeModelSystem`). We haven't traced when the game does that. If a model has no renderer where you expect one, look there.

A renderer decides *whether* a mesh is drawn and *with which material*. Transparency belongs to the material and its shader.

## 2. Choosing an approach

| You want to | Use | Watch out for |
|---|---|---|
| Hide a whole mesh | [`forceRenderingOff`](#hide-a-mesh) | Hides the whole renderer, never just part of it |
| Hide part of a mesh, or cut holes | [A texture with holes](#cut-holes) | `SetAlphaClipping` has no effect on `HDRP/Lit` |
| Fade it or make a ghost | [A transparent material](#make-it-see-through) | Works on `HDRP/Lit`, not on the unit's own shader |
| Recolour or repaint a unit | [The override slot, or your own copy of its material](#3-changing-a-units-material) | LOD changes and the Army Painter |
| Show a different model | [A replacement mesh](#4-replacing-a-model) | Bones, bounds and pooling |

### Hide a mesh

```csharp
renderer.forceRenderingOff = true;
```

Prefer this to `renderer.enabled = false`, because the game's visibility and LOD code can switch `enabled` back on. If you do use `enabled`, set it again after `UpdateVisibility` runs.

Avoid `gameObject.SetActive(false)` on units and buildings. It also stops the animations, colliders and scripts underneath.

Two things can stay visible after you hide a building's meshes: its **decal projectors**, which also paint the ground colour onto your replacement, and its **particles**. Disable the projectors separately. Units have the same problem: hidden Necrons leave their green glow floating in the air.

**Map props** need `EntityRendererTogglerSystem`:

- `ToggleRenderersByMeshName` (`0x183903F50`) affects props whose mesh name contains your text.
- `ToggleAllRenderers` (`0x1839045C0`) affects all of them.

Call these instead of adding `DisableRendering` yourself: they also switch a second, enableable component.

### Removing a texture doesn't hide anything

Setting `_BaseColorMap` to `null` makes the shader use plain white, tinted by `_BaseColor`. The mesh stays solid. A Necron Warrior turns bright white, for example.

Be careful with glow. The emissive map limits *where* a model glows, so removing it can make the **whole model** glow. To turn glow off, set `_EmissiveColor` to black.

### Make it see-through

Put a transparent `HDRP/Lit` material on the unit, through [the override slot](#the-override-slot):

```csharp
using UnityEngine.Rendering.HighDefinition;

var mat = new Material(Shader.Find("HDRP/Lit"));
HDMaterial.SetSurfaceType(mat, true);        // true = transparent
mat.SetFloat("_TransparentZWrite", 1f);      // hide the parts behind; see below
HDMaterial.ValidateMaterial(mat);
mat.SetColor("_BaseColor", new Color(1f, 1f, 1f, 0.3f));   // 0.3 = opacity
```

The unit keeps its own colour texture, because the override slot copies it over. It doesn't look identical, though: anything that only the game's shader draws is lost, such as the glowing parts of a Necron weapon.

- **Without `_TransparentZWrite`**, you see the inside of the model through its skin, such as the far arm through the chest. Turning it on gives a cleaner ghost.
- **It never disappears completely.** At an opacity of 0.02, shiny highlights are still visible. To finish a fade-out, switch on `forceRenderingOff` at the end.
- **Particles stay as bright as before.**

**What doesn't work:**

| Tried on | Result |
|---|---|
| A copy of the unit's own material (`DoW/Models_Necrons`) | Not faded, and the model looks broken: you see its insides. The shader has no `_BaseColor` to set |
| `HDRP/Unlit` | Still solid at an opacity of 0.02 |

In both cases `SetSurfaceType` (`0x18514D480`) changes the material's settings as it should: queue 3000, blending on, the right keyword. **So the settings don't prove that it works; look at the screen.** The likely reason is that Unity leaves out shader variants that no shipped material uses.

### Cut holes

Alpha clipping is the usual way: each pixel is either drawn or skipped, depending on the texture's alpha. On `HDRP/Lit` and `HDRP/Unlit`, **it has no effect in this game**, even when every pixel should be skipped:

```csharp
HDMaterial.SetAlphaCutoff(mat, 0.5f);        // no effect in-game on HDRP/Lit
HDMaterial.SetAlphaClipping(mat, true);
HDMaterial.ValidateMaterial(mat);
```

Two things do work:

- **A transparent `HDRP/Lit` material.** Use the see-through code above with an opacity of `1`, and a `_BaseColorMap` whose alpha is 0 where you want a hole. This is the easiest for custom models. Shiny spots can still show faintly inside the holes. If you use the override slot, set the texture on the copy that `Override` returns, because the slot replaces `_BaseColorMap` with the unit's own.
- **A copy of one of the game's cutout materials.** Many `DoW/Environment` materials are cutouts, often with `_cutout` in their name. Copy a loaded one, then set `_Albedo` (colour) and `_Alpha` (holes). The holes are clean, but you lose the Army Painter colours.

Clipping also failed on a Necron Warrior's own material. A few Necron materials, such as the Void Dragon's, do ship with clipping turned on, so other units may differ. Copying the Void Dragon's material onto a Warrior didn't cut our holes either.

For thin things such as flags, also make the material double-sided, or they vanish from behind.

## 3. Changing a unit's material

### Why your material disappears

Each part of a unit has a `ModelLODMeshEntry`. When the LOD or paint scheme changes, its `Bind` method (`0x183845D10`) sets the mesh and material again. Anything you assigned to the renderer is lost. In our test, one zoom out was enough to lose it on all ten Warriors of a squad.

### The override slot

`ModelLODController` lets you set a material that `Bind` respects. In our test it survived zooming out and back in, and `Override(i, null)` brought the original look back:

```csharp
var lod = modelRoot.GetComponentInChildren<ModelLODController>();
for (int i = 0; i < lod.Count; i++)
{
    Material copy = lod.Override(i, myMaterial);   // edit this copy, not myMaterial
}

// Later: put the original materials back
for (int i = 0; i < lod.Count; i++)
    lod.Override(i, null);
```

`Override` (`0x1838463D0`) copies your material, adds the unit's painted textures, and returns the copy. A few rules:

- **The game uses this slot too.** `MaterialOverrideController` fills it when one of its effects starts and clears it when the effect ends, which removes yours. Check that your override is still there.
- **Paint carries over only if the names match.** The painted textures are assigned using the original shader's property names. A shader with different names ignores them.
- **Don't keep old copies.** Each new `Override` call destroys the previous one.
- **Clear it when the unit goes away.** Unbinding a model leaves the override in place, so a reused model could keep it.
- **It covers one material per renderer.** For a renderer with several, edit `sharedMaterials` instead.

### Or keep your own copy

[DoW4 ModKit](#sources) takes another route: it copies the unit's current material, edits the copy, and assigns it again after every `Bind`. This keeps the game's shader, handles several materials, and avoids the shared slot. The cost is that you must also notice when the Army Painter repaints the original, by watching the texture's `updateCount`.

### Which material property to use

| | Affects | Remember |
|---|---|---|
| `sharedMaterial` | Every object using that material | Easy to change far more than you meant to |
| `material` | This renderer only | Creates a copy that you must destroy |
| `MaterialPropertyBlock` | This renderer only, no copy | Slower in large numbers, because it opts out of HDRP's batching. Can't make an opaque material transparent |

## 4. Replacing a model

This is what we learned from the Hexmark Destroyer, a custom unit built on the Skorpekh Lord, and from ModKit.

### The basic recipe

1. Wait until the game shows the unit. A good place is after `VehicleVisualPuppet.UpdateVisibility` (`0x1807B3440`). Some infantry heroes count as vehicles here.
2. Add your own `SkinnedMeshRenderer` as a child of the model.
3. Hide the original body with `forceRenderingOff`.
4. Copy the original's shadow and rendering-layer settings.
5. Put everything back when the unit is hidden, reset, destroyed or reassigned.

The Hexmark uses a single skinned mesh with its own skeleton, an `HDRP/Lit` material, a colour texture and an emissive texture. It draws correctly in-game this way.

### How detailed to make the model

This is advice from narfman, author of [dow4-notes](https://github.com/narfman0/dow4-notes). The numbers are rules of thumb, not limits read from the game.

Two budgets matter: how many triangles the GPU draws per frame, and how much video memory the textures take. The more copies of a model are on screen, the fewer triangles each should have:

| Model | Triangles at full detail |
|---|---|
| Anything | Under 100k |
| Commander | About 50–75k |
| Units that appear in large numbers | Under 20k |
| Swarms, such as Tyranid Hormagaunts | About 10k |

- **Make simpler versions for when the model is small on screen.** These are its levels of detail (LODs), chosen by camera distance or by how much of the screen the model fills. 3 to 6 per model is usual, with more for commanders.
- **Halve the triangles at each level.** A "cutscene quality" model might have 100k at LOD0, 50k at LOD1, 25k at LOD2, and so on.
- **Avoid tiny triangles** (a finer point). Ones that shrink to almost nothing on screen are very expensive to draw for what they show.

The basic recipe above adds a single mesh, so it has no simpler versions unless you make them and switch between them yourself. For how the game limits and switches its own LODs, see the `LOD0CapEnabled` and `CullingRangeModifier` rows in [Engine and performance](performance.md).

### Problems to plan for

ModKit's code handles all of these:

- **The model disappears near the screen edge.** Its `localBounds` are too small. Start from the original's bounds and enlarge them to fit your mesh.
- **The bones aren't there.** Unity can strip a character's bone objects to save time. ModKit rebuilds them with `AnimatorUtility.DeoptimizeTransformHierarchy` and restores the optimised state afterwards.
- **A building keeps a ghost material after construction.** The game's effects also reach renderers you added. Restore your materials and clear the property block.
- **One bad mesh slows everything down.** Remember which ones failed. ModKit once retried about 100 times on a single squad, because every LOD change triggered another attempt.
- **Imported art looks washed out.** Textures from older games have lighting painted in. Darken the base colour and keep smoothness low.

### Turning the torso toward a target

The Hexmark's legs follow its movement while its upper body turns to face the enemy. Three things made that work:

- **Rotate after the animation has been applied**, or it overwrites you. We run right after the mod's own `LateUpdate`, which copies the leg and arm poses.
- **Rotate your own skeleton**, not the original unit's spine.
- **Flip one axis.** The simulation's `Y` is Unity's `-Z`. Missing this made the Hexmark face exactly the wrong way.

```csharp
float dx = enemy.X - self.X;
float dz = -(enemy.Y - self.Y);   // simulation Y is Unity -Z
```

## 5. Shaders and textures

### Finding a shader

`Shader.Find` can fail even when the game contains the shader, because many live inside asset bundles. Search the loaded ones as well:

```csharp
static Shader FindLoaded(string name)
{
    var s = Shader.Find(name);
    if (s && s.isSupported) return s;
    foreach (var c in Resources.FindObjectsOfTypeAll<Shader>())
        if (c && c.name == name && c.isSupported) return c;
    return null;
}
```

Use `HDRP/Lit` for most things. ModKit found `HDRP/Unlit` missing in-game. We did find it, and it works for solid, glowing parts such as hot gun barrels, but its transparent version doesn't work.

### Property names

Most Unity tutorials use names that HDRP doesn't. `HDRP/Lit` and `HDRP/Unlit` also differ from each other:

| Purpose | Older Unity | `HDRP/Lit` | `HDRP/Unlit` |
|---|---|---|---|
| Colour and opacity | `_Color` | `_BaseColor` | `_UnlitColor` |
| Main texture | `_MainTex` | `_BaseColorMap` | `_UnlitColorMap` |
| Glow | `_EmissionColor` | `_EmissiveColor` | `_EmissiveColor` |
| Clip threshold | `_Cutoff` | `_AlphaCutoff` | `_AlphaCutoff` |
| Surface details | `_BumpMap` | `_NormalMap` | none |
| Metal, shadowing, smoothness | separate maps | `_MaskMap` | none |

In `_MaskMap`, red is metallic, green is ambient occlusion, blue is the detail mask and alpha is smoothness.

The game's own shaders have other names again. `DoW/Models_Necrons` has `_BaseColorMap` but no `_BaseColor`, and `DoW/Environment` uses `_Albedo` and `_Alpha`. Buildings, for example, keep their paint colours in `_Color_Primary`, `_Color_Secondary` and `_Color_Tertiary`. Check before guessing:

```csharp
Log.LogInfo($"{mat.shader.name}, queue {mat.renderQueue}");
foreach (var name in mat.GetTexturePropertyNames())
    Log.LogInfo($"  {name} = {mat.GetTexture(name)?.name}");
```

### Loading a PNG

```csharp
bool linear = false;   // true for normal maps and mask maps
var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear);
ImageConversion.LoadImage(tex, File.ReadAllBytes(path), true);
mat.SetTexture("_BaseColorMap", tex);
```

- Colour textures use `linear = false`. Normal and mask maps hold data, not colour, so they need `true`.
- The last argument, `true`, frees the CPU copy. Pass `false` if you need to read the pixels later.
- Adding a map often requires a keyword: `_NORMALMAP`, `_MASKMAP` or `_EMISSIVE_COLOR_MAP`. On HDRP shaders, `HDMaterial.ValidateMaterial(mat)` normally sets these for you.

### Decals can crash the game

If you create a decal material, turn on instancing:

```csharp
decalMaterial.enableInstancing = true;
```

ModKit's notes describe what happens otherwise: an error on every frame, video memory filling up, then a crash.

## 6. Running without graphics

With `-nographics`, the game still tries to register meshes and paint units, and crashes. Those calls have to be skipped. See [Test bench](test-bench.md).

## Sources

- **The game's code**, for build `27447005`: the classes, methods and addresses named above.
- **Hexmark Destroyer**, a custom unit by another modder that we tuned and animated, for custom skinned models and torso turning.
- **DoW4 ModKit 0.5.0** (MIT licence), for its source code and the in-game problems its authors recorded there.
- **narfman** ([dow4-notes](https://github.com/narfman0/dow4-notes)), for the triangle budgets and LOD advice.
- **General Unity and HDRP knowledge**, for the parts that aren't specific to this game.

## Verification Log

- **Checked in the decompiled code**: both `ModelLODMeshEntry$$Bind` overloads (`0x183845D10`, `0x183845E20`), `ModelLODMeshEntry$$Override` (`0x183846020`), `ModelLODController$$Override` (`0x1838463D0`) and `Unbind` (`0x1838462E0`), `ModelRenderTexture$$Apply` (`0x183A6C510`), `MaterialOverrideController` (`OnEnable` `0x183845A40`, `OnDisable` `0x183845A50`), both `EntityRendererTogglerSystem` methods, and `HDMaterial` (`SetSurfaceType`, `ValidateMaterial`, `SetAlphaClipping`, `SetAlphaCutoff`).
- **Corrected**: an earlier draft said `SetSurfaceType` does nothing on Shader Graphs. Its table, `k_PlainShadersMaterialResetters`, has 19 entries, including the HDRP Lit and Unlit Shader Graph targets.
- **Seen in-game (Hexmark)**: a custom `SkinnedMeshRenderer` using `HDRP/Lit`, with the original body hidden, and the torso turning toward enemies.
- **Tested in-game on 2026-12-28**, build `27447005`, offline, through Proton on Linux, on one Necron Warrior squad and the Hexmark. Checked with screenshots and by reading back the materials:
  - See-through `HDRP/Lit`, on both units, with and without `_TransparentZWrite`.
  - The override slot from a mod: kept on 10 of 10 models after two LOD changes. A material set directly on the renderer: kept on 0 of 10.
  - No effect: `SetSurfaceType` on `DoW/Models_Necrons` and `HDRP/Unlit`; alpha clipping on `HDRP/Lit`, `HDRP/Unlit` and `DoW/Models_Necrons`.
  - Holes through a transparent `HDRP/Lit` material, and through a copy of a `DoW/Environment` cutout material. Both were set directly on the renderer, as was the `_TransparentZWrite` version; the override slot was tested without them.
  - `forceRenderingOff`, and removing `_BaseColorMap`.
- **Corrected by that test**: this note used to recommend alpha clipping for holes, and to apply the see-through code to any unit's material.
- **Inferred, not proven**: that missing shader variants are the reason for the failures. The material settings were right each time and only the picture was wrong.
- **Reported by ModKit, not reproduced by us**: the missing `HDRP/Unlit` (we found it loaded), the decal crash, the repeated mesh failures, and the ghost material left on buildings.
- **Advice from narfman, not measured by us**: the triangle budgets, the number of LODs and the halving rule. We haven't counted the triangles in the game's own models.
- **From general Unity knowledge, not checked in this game**: batching with property blocks, double-sided materials, and the `_MaskMap` channels. The emissive map warning too: removing the map didn't make the Hexmark glow all over.
- **Not tested**: other factions' shaders and buildings, overrides surviving on reused models, and any of this in multiplayer.
