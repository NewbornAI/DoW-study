> **This page has moved.** The current version is in dow-STC: [notes/game/animation.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/notes/game/animation.md). This copy is no longer updated.

# Dawn of War IV — Animation, Rigging & Custom Skeletons

*How the game animates its units and buildings, and how to change a pose, swap a clip, or bring in your own rigged model.*

## TL;DR

- **Find out what drives your unit first.** Vehicles, walkers, monsters and some heroes use a normal Unity Animator controller. Ordinary infantry doesn't: its Animator has no controller, and the game mixes the clips itself.
- **The smallest change is a pose on top.** Let the game animate the unit, then rotate a few bones in `LateUpdate`. This is enough for turning a torso, aiming a gun or adding recoil.
- **Restore the skeleton first.** On many units the bones you can see are only copies. Turning them changes nothing on screen until you call one Unity function.
- **To replace a clip on a vehicle**, use an `AnimatorOverrideController`. For infantry, change the unit's animation set before its first model is created.
- **A custom model can use the game's skeleton or its own.** Using the game's gives you every stock animation for free. Your own allows any body shape, but you have to move the bones.
- **Changing clips can change gameplay.** The lengths of infantry knockdown and stumble clips are fed into the simulation. Poses added on top are visual only.
- **Tune motion in Blender, then check it in the game.** Restarting the game for every small change is far too slow.

The main techniques were tested in the game, on stock vehicles and infantry as well as one custom unit. The [verification log](#verification-log) says what was tested and what only comes from reading the code.

## 1. What animates what

| On screen | Animated by | Where to look |
|---|---|---|
| Vehicles, walkers, monsters, some heroes | A Unity Animator controller, fed with parameters | `VehicleVisualPuppet`, `VehicleData` |
| Infantry | Clips mixed in code through a Unity playable graph | `VisualPuppetController`, `ModelData.Animations` |
| Buildings | Animator controllers and Unity timelines | `StructureAnimationController` |
| Units doing something special: sync kills, some abilities, building, repairing | Single clips, played directly | `WrappedAnimator.Play` (`0x180DCFF50`) |
| Feet on uneven ground | Final IK, an inverse kinematics library, on models set up for it | `GrounderIK`, `WalkerIKFootHandler` |

"Vehicle" is the game's word for anything that isn't squad infantry. The Skorpekh Lord, a hero on legs, is one.

A "puppet" is the visible side of a unit. The simulation decides where the unit is and what it attacks, and the puppet only shows it. Puppets are pooled, so one model object can serve several units in turn.

### Look inside a model

Names of bones, clips and parameters differ from model to model. List them before you write anything else:

```csharp
foreach (var a in modelRoot.GetComponentsInChildren<Animator>(true))
{
    var ctrl = a.runtimeAnimatorController;
    Log.LogInfo($"{a.name}: controller={(ctrl ? ctrl.name : "none")}, bones exposed={a.hasTransformHierarchy}");
    if (!ctrl) continue;
    foreach (var p in a.parameters) Log.LogInfo($"  parameter {p.name} ({p.type})");
    foreach (var c in ctrl.animationClips) Log.LogInfo($"  clip {c.name}, {c.length:F2} s");
}
foreach (var t in modelRoot.GetComponentsInChildren<Transform>(true))
    Log.LogInfo($"  bone {t.name}, parent {t.parent?.name}");
```

- `controller=none` on infantry is normal.
- **`bones exposed=False` means Unity has stripped the skeleton** to save time. This is common: the Skorpekh Lord and all the infantry we looked at are stripped, while the Redemptor Dreadnought isn't.
- **A stripped model still lists a few bones**, such as muzzles and the upper spine, all placed directly under the model. Don't be fooled: they are copies that follow the animation. If you rotate one, it reports the new angle, but the model on screen doesn't move.
- [Restoring the bones](#if-the-bones-are-missing) takes one call. Afterwards the full skeleton is there, with its real parents: 92 bones on the Skorpekh Lord, 74 on an Immortal.

## 2. Choosing an approach

| You want to | Use | Watch out for |
|---|---|---|
| Turn, aim, lean, add recoil | [A pose on top](#3-adding-a-pose-on-top) | Must run after the game's animation |
| Replace one clip on a vehicle | [An override controller](#vehicles) | The game has an override of its own |
| Replace infantry clips | [The unit's animation set](#infantry) | Already created models, and the simulation |
| New body, same movements | [Your mesh on the game's skeleton](#a-your-mesh-on-the-games-skeleton) | Bone names, bind poses |
| New body shape, extra arms or legs | [Your own skeleton](#b-your-own-skeleton) | You must move every bone |
| Only change the look | Nothing from this note | See [Rendering](rendering.md) |

## 3. Adding a pose on top

The game works out the unit's pose, then you adjust it before it's drawn. The original walk, idle and attack animations keep working underneath. This works on vehicles and infantry alike, once the model's [bones are restored](#if-the-bones-are-missing).

### Find the units

```csharp
[HarmonyPatch(typeof(VehicleVisualPuppet), nameof(VehicleVisualPuppet.UpdateVisibility))]
static class FindUnits
{
    static void Postfix(VehicleVisualPuppet __instance)
    {
        if (!__instance.IsVisible) return;
        Transform root = __instance.Model?.transform;
        if (root == null) return;
        if (!Battle.UnitSystem.TryGetUnitInfo(__instance.UnitEntityId, out _, out string unitId)) return;
        // If unitId is yours, remember root and UnitEntityId.
    }
}
```

- For infantry, the matching class is `RunAndGunVisualPuppet`, and its model is in `_model`. Each soldier has a puppet of their own, so one unit ID gives you several models.
- **Remember the unit's ID**, not its position. Matching by position fails as soon as two units stand close together.
- **Skip wrecks.** When a vehicle dies, a destruction model goes through the same method. Its name contains `destruction`.
- **Expect reuse.** The same `root` can come back later with a different unit.

### Run at the right moment

Unity applies animation after `Update` and before `LateUpdate`. A rotation set in `Update` is therefore overwritten in the same frame, so use `LateUpdate`:

```csharp
public class PoseLayer : MonoBehaviour
{
    public PoseLayer(IntPtr ptr) : base(ptr) { }

    void LateUpdate()
    {
        // rotate bones here
    }
}
```

Register the class once with `ClassInjector.RegisterTypeInIl2Cpp<PoseLayer>()` before you add it to an object.

If another script also moves the bones in `LateUpdate`, such as a custom rig or the foot IK, you can't rely on which one runs first. Add a Harmony postfix to that script's method instead, so that yours always runs after it.

### Rotate, don't replace

Multiply your rotation with the one already there:

```csharp
bone.rotation = Quaternion.AngleAxis(yaw, Vector3.up) * bone.rotation;
```

- **Use world axes**, such as `Vector3.up` and the unit's own right-hand direction. A bone's local axes depend on how the artist built the rig and are often tilted.
- **Start from a fresh pose every frame.** This line adds to the current rotation. If nothing has rewritten the bone since the last frame, the rotation piles up and the bone spins. On your own skeleton, copy the rest pose first. On the game's, stop when the unit isn't visible, because Unity may stop animating it.
- **Rotate the highest bone that does the job.** Everything below it follows. For a torso turn, that is the lowest spine bone above the legs.

### Turn a torso toward a target

```csharp
Vector3 toTarget = targetPosition - root.position;
toTarget.y = 0f;
float wantedYaw = Vector3.SignedAngle(root.forward, toTarget, Vector3.up);
yaw = Mathf.MoveTowardsAngle(yaw, wantedYaw, degreesPerSecond * Time.deltaTime);
torso.rotation = Quaternion.AngleAxis(yaw, Vector3.up) * torso.rotation;
```

Keep one `yaw` per unit. When there is no target, set `wantedYaw` to 0 so the torso turns back smoothly.

**Positions from the simulation need one axis flipped.** Simulation `Y` is Unity `-Z`. If your unit faces exactly the wrong way, this is why:

```csharp
Vector3 world = new Vector3(sim.X, height, -sim.Y);
```

If you search for the target yourself, look through both `Battle.UnitSystem` and `Battle.StructureSystem`. Buildings aren't units.

### Point a gun at a target

Don't try to work out the angles of each joint by hand. Measure where the barrel points now, and rotate by the difference:

```csharp
Vector3 barrel = (muzzle.position - wrist.position).normalized;
Vector3 wanted = (targetPosition - muzzle.position).normalized;
Quaternion turn = Quaternion.FromToRotation(barrel, wanted);
wrist.rotation = Quaternion.Slerp(Quaternion.identity, turn, weight) * wrist.rotation;
```

A `weight` of 1 aims exactly, and lower values blend with the original pose. To make the arm look less stiff, let the forearm take part of the turn, then measure again and let the wrist do the rest:

```csharp
Quaternion part = Quaternion.FromToRotation(BarrelDirection(), WantedDirection());
forearm.rotation = Quaternion.Slerp(Quaternion.identity, part, weight * 0.35f) * forearm.rotation;

Quaternion rest = Quaternion.FromToRotation(BarrelDirection(), WantedDirection());   // measured again
wrist.rotation = Quaternion.Slerp(Quaternion.identity, rest, weight) * wrist.rotation;
```

Add recoil last. Turn it around the aim's own right-hand side, `Vector3.Cross(Vector3.up, aimDirection).normalized`, so that the gun always kicks up and back, whichever way the unit faces.

### Follow the real shots

An attack animation should start when the weapon fires, not on a timer of your own. The game starts its own attack animations in these two methods, which are good places for a postfix:

| Unit | Method |
|---|---|
| Vehicles | `AnimatorVisualWeaponAnimationModule$$StartAttack` (`0x180BA1F30`) |
| Infantry | `CombatLayerVisualWeaponAnimationModule$$StartAttack` (`0x180BA30D0`) |

They are in `Code.Gameplay.Weapons.Modules`. How often they run depends on the weapon, so count the calls for yours first. Infantry get a call for each soldier. A Dreadnought's gatling cannon got 16 a second, one for each simulation tick. The muzzles themselves are the `EffectBones` listed in the unit's `WeaponData`.

**What you see firing isn't always what does the damage.** Many weapons have their damage set per minute, and take a little health on every simulation tick, 16 times a second. Their shots are only for show, so don't use them to time gameplay. See [Unit modding](unit-modding.md#3-damage).

- **Keep aiming briefly after the last shot.** Otherwise the unit turns away while its final shots are still leaving.
- **Never let that delay trigger more shots.** A fallback timer that fires "while aiming" keeps the aim alive, which keeps the timer alive, and the unit shoots forever.
- **Match the smoothing to the fire rate.** Heavy smoothing on a fast weapon averages the movement away, and the arms look frozen. Work out the pose from the time since the last shot instead: kick, return, rest.

### Aiming that the game already does

Before writing your own aiming, check whether the model has it. Each weapon in `WeaponData` can name an `AimBone` and a set of Animator parameters (`AnimCtrl`):

| Field | Meaning |
|---|---|
| `AimH`, `AimV` | Horizontal and vertical aim. The horizontal value is the current angle compared with the weapon's limit on that side |
| `Shoot` | Trigger, set when an attack starts |
| `Shooting` | On/off, set while attacking |
| `Aiming`, `Turning`, `Charging`, `CoolingDown` | Other weapon states |

**Widening a weapon's firing arc also changes its aim animation.** The limits are `AimLeftAngle` and `AimRightAngle`. Double them, and `AimH` halves for the same target. On a Triarch Stalker it dropped from 0.22 to 0.11 when we went from 85° to 170°, at once and without a new spawn. The model then turns only half as far as it should, and it won't have poses for the new angles. A wider arc usually needs a torso turn as well.

That is only the visual side. Whether a unit may fire while moving, or at all angles, is decided by its simulation data (`EnablingState`, `AttackConeAngle` and the same aim limits). Changing those changes gameplay: see [Unit modding](unit-modding.md#fire-in-every-direction-while-moving).

## 4. Replacing clips

A clip is tied to a skeleton by the names and paths of its bones, unless both use Unity's humanoid format. A clip made for one unit generally won't work on another with a different skeleton.

You can't build an `AnimationClip` from a plain file at runtime the way you can load a PNG. Make it in the Unity editor, put it in an AssetBundle built with the game's Unity version (6000.3.23f1), and load that. We haven't tried this in the game.

### Vehicles

```csharp
var animator = puppet.Animator;
var custom = new AnimatorOverrideController(animator.runtimeAnimatorController);
custom["original clip name"] = myClip;
animator.runtimeAnimatorController = custom;
```

This keeps the controller's logic and swaps only the clip. We gave a Skorpekh Lord its running clip as an idle this way, and it stuck.

- **The game does the same thing.** `VehicleVisualPuppet$$ChangeAnimatorController` (`0x1807B7A10`) switches to the override in `VehicleData.AnimationConfig` and back, for example after an upgrade. That replaces yours, so apply it again afterwards.
- **It didn't restart the animation** in our test, because the override was built on the controller already in use. Assigning an unrelated controller normally does.
- **Put the original back** when the unit goes away, because the model is reused.

You can also drive the parameters that the controller already has. These are the names that `VehicleVisualPuppet` looks for. A controller usually has only some of them:

| Parameters | Meaning |
|---|---|
| `speed`, `speed_current`, `desired_speed`, `is_stopping` | Movement |
| `move_X`, `move_Y`, `centrifugal` | Direction of movement, and leaning in turns |
| `turn`, `turn_current`, `turnDegree` | Turning |
| `charge`, `retreating`, `hostile`, `hostility`, `shotAt` | Situation |
| `hit`, `hit_X`, `hit_Y` | Being hit, and from where |
| `deploy_state` | Deploying |
| `sync_action`, `codi_active`, `codi_steering`, `codi_steering_exiting` | Sync kills and close-combat choreography (the "combat director") |
| `random`, `random_constant` | Variation between models |

`UpdateAnimationController` (`0x1807B6720`) writes many of these as the unit updates, so a value you set yourself may not last. Add a postfix there if you need to change one.

### Infantry

`VisualPuppetController$$Init` (`0x18081A840`) removes the Animator's controller and builds its own mix of clips. As a result:

- `SetTrigger`, `SetFloat` and override controllers have nothing to act on, since there is no controller to receive them.
- The clips come from the unit's `ModelData.Animations`: `Movement`, `Combat`, `Standing` and `Reactions`. Some units have a second set for another combat style.
- Aiming blends nine poses: left, forward and right, each with a level, an up and a down version. Attacks play on the upper body through a mask (`UpperBodyMask`), while the legs keep walking.

The sets don't hold clips directly. They hold addresses (`AssetReferenceAnimationClip`), which `AnimationClipCache` turns into clips. The simplest swap points an entry at another clip that the unit already has:

```csharp
foreach (var m in unitData.Models)
{
    var set = m.Model.Animations;
    set.Standing.Idles.DefaultIdle = set.Movement.Run.Animation;
    set.Standing.Idles.CombatIdle  = set.Movement.Run.Animation;
}
```

The mix is built **once per model**, when the model is first set up, so timing matters. We made this change in the middle of a battle, on Immortals:

| Squad | Result |
|---|---|
| Already on the field | Kept its old idle |
| Spawned afterwards, with new models | Ran on the spot, as intended |
| Spawned after another squad was removed, reusing its models | Kept the old idle |

Make the change before the battle loads, and every model gets it. Units can also have several idles: the same change barely showed on Deathmarks, so check which clip your unit really plays. For a clip of your own, you would have to return it from the `AnimationClipCache` lookup, which we haven't tried.

### When a clip changes the simulation

`ModelData$$ModifySimulationData` (`0x181170220`) reads the lengths of the knockdown and stumble clips and passes them to the simulation, as the time a model spends in the air, landing and recovering.

So a longer stumble clip isn't only a visual change: the model really does recover later. In multiplayer, players with different clips would probably desync. Keep the original length for these clips, or use them in single-player only.

### Buildings

Construction, production and upgrades play timelines. The Animators also get parameters: `health`, `construction_stage`, `producing`, `production_finished`, `researching`, `upgrading`, `ability_active` and `conquer`. An override controller should work as it does for vehicles, but we haven't tested it.

## 5. Rigging a custom model

A skinned mesh needs four things: vertices, bones, **weights** (which bones move each vertex, up to four here) and **bind poses** (where each bone was when the mesh was attached to it).

First, choose whose bones to use.

### A. Your mesh on the game's skeleton

Best for new armour, a new body or a similar creature. The stock animations move your mesh with no extra code. We tested this with a simple mesh, a box on each bone, on a Dreadnought and on a squad of Deathmarks.

1. [Restore the bones](#if-the-bones-are-missing) if they are stripped. Until then, the `bones` array of the original renderer is empty.
2. Get the skeleton's bone names, parents and rest positions, using the listing in [section 1](#look-inside-a-model).
3. In Blender, fit your mesh to that skeleton in its rest pose, and paint the weights.
4. Export vertices, weights, bone names and bind poses.
5. In the game, find each bone **by name** and build the `bones` array in the same order as your bind poses.

Names can appear twice in one model. If one does, compare the full path from the Animator down.

### B. Your own skeleton

Needed when the body has a different shape, such as extra arms. Create one `GameObject` per bone and move them yourself in `LateUpdate`.

You rarely need to animate everything by hand. **Keep the original model, hide its mesh and let it go on animating**, then copy what you can use:

```text
original model
├── its own skeleton          still animated by the game, mesh hidden
└── your rig
    └── pelvis                copies the original hip and legs
        └── torso             your own movement
            └── arms, head    your own movement
```

- **Copy the change, not the pose.** Two skeletons rarely rest in the same position. Take how far the original bone has moved from its rest pose, and apply that to yours.
- **Never rotate the original's bones to move yours.** They are your input, and the change comes back distorted. Adjust your own bones after copying.
- **Give the legs and the torso separate branches.** Otherwise you can't turn one without the other.
- **Hide the original with `forceRenderingOff`**, not `SetActive(false)`, which stops its animation too.

### Build the mesh

```csharp
var mesh = new Mesh();
if (vertices.Length > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
mesh.vertices = vertices;
mesh.normals = normals;
mesh.uv = uvs;
mesh.triangles = triangles;
mesh.boneWeights = weights;        // each vertex's weights must add up to 1
mesh.bindposes = bindposes;        // same order as bones
mesh.RecalculateBounds();
mesh.RecalculateTangents();

var go = new GameObject("MyModel");
go.transform.SetParent(original.transform, false);
var smr = go.AddComponent<SkinnedMeshRenderer>();
smr.sharedMesh = mesh;
smr.bones = bones;
smr.rootBone = original.rootBone;
smr.localBounds = original.localBounds;   // enlarge if your model is bigger
smr.sharedMaterial = material;
original.forceRenderingOff = true;
```

`original` is the unit's own `SkinnedMeshRenderer`. With your own skeleton, set `rootBone` to one of your bones, and choose bounds to match.

If you don't have bind poses, compute them while the bones are in their **rest pose**, before anything has animated them:

```csharp
for (int i = 0; i < bones.Length; i++)
    bindposes[i] = bones[i].worldToLocalMatrix * meshRoot.localToWorldMatrix;
```

Materials, LOD changes, shadows and pooling are covered in [Replacing a model](rendering.md#4-replacing-a-model).

### From Blender to Unity

- **Swap the axes.** Blender's up is Z and Unity's is Y: `(x, y, z)` becomes `(x, z, y)`, both ways.
- **Flip the triangles.** That swap mirrors the model, so change each triangle `(a, b, c)` to `(a, c, b)`. If your model looks inside out, this is the usual cause.
- **Convert rotations and bind poses too**, not only positions.
- **Limit weights to four bones per vertex** and normalise them.

### If the bones are missing

When `hasTransformHierarchy` is `false`, Unity can put the bones back. Call this once for each model, before you look for bones:

```csharp
AnimatorUtility.DeoptimizeTransformHierarchy(animator.gameObject);
```

The animation carries on as before. It costs some performance, so do it only for the units you change. Undo it with `OptimizeTransformHierarchy` when you're done, and list the bones that were exposed before, such as weapon attachment points. Both calls can move those objects to a different parent, so save their parents first. DoW4 ModKit handles all of this.

### Common problems

| What you see | Likely cause |
|---|---|
| Mesh explodes or stretches to the ground | Bones and bind poses in a different order, or weights that don't add up to 1 |
| Mesh is twisted, but in one piece | Bind poses taken from an animated pose |
| Model is inside out | Triangles not flipped |
| Model never moves | Bones stripped, or `bones` pointing at the wrong objects |
| A bone spins faster and faster | Rotation added every frame without a fresh pose |
| Pose has no effect, but the bone reports the new angle | Stripped skeleton: you turned a copy |
| Pose has no effect at all | Applied before the animation, or on a skeleton whose mesh is hidden |
| Faces exactly the wrong way | Simulation `Y` not flipped |
| Model disappears near the screen edge | Bounds too small |

## 6. Testing without wasting hours

### Tune in Blender first

A restart takes about two minutes, while a Blender preview takes seconds. Load your mesh and skeleton, apply the same bone math as your plugin, and render a short clip.

- **Look from the side as well as the front.** A gun that points slightly off target looks fine from the front.
- **Render at 60 fps.** Recoil lasts only a few frames, and lower rates hide it.

### Then check it in the game

- **Give the unit an unarmed enemy building to shoot at.** It survives for a long time and doesn't shoot back, so nothing covers your model. `SpawnStructure` can place a finished one:

  ```csharp
  ServiceLocator.GetService<KingArt.GameLib.Game>()?.SpawnStructure(
      "bdg_adm_production1_s1", (BattleSlotId)2,
      StructurePhaseSpawnOption.LastPhase, position, 0f);
  ```

- **Place it beside the unit, not in front of or behind it.** The game draws a red outline over units that overlap on screen.
- **Record from inside the game** with `ScreenCapture.CaptureScreenshot(path)`, once per frame. It works even when the window is covered.
- **Put the frames on one sheet** to compare them side by side:

  ```bash
  ffmpeg -framerate 60 -i frame_%03d.png -vf "drawtext=text='%{n}':x=10:y=10:fontsize=48:fontcolor=yellow:box=1:boxcolor=black@0.6,select='not(mod(n,6))',scale=480:-1,tile=4x4" -frames:v 1 sheet.png
  ```

  The yellow number is the frame, which makes it easy to say when something goes wrong.

- **Test more than standing still:** walking away while shooting, losing the target, going out of range, dying, and two of the same unit side by side.

## 7. Worked example: the Hexmark Destroyer

This unit has six guns and three legs. It is a custom model by another modder, built on the game's Skorpekh Lord, and it came with no animation clips. We added a turning torso and a firing animation, using only the techniques above.

| Problem | What solved it |
|---|---|
| No stock unit has this body | Its own skeleton of 57 bones, with pelvis, legs and basic arm movement copied from the hidden Skorpekh Lord |
| It should walk one way and shoot another | Turn only the bone above the legs, up to 540° per second |
| The first attempt turned the original's spine | That spine was the input for the copy. Turning the custom torso after the copy fixed it |
| The torso faced backwards | Simulation `Y` is Unity `-Z` |
| The guns pointed outward while firing | The hand-made joint angles cancelled each other out. Measuring from wrist to muzzle fixed it |
| The arms looked frozen in the game | Too much smoothing for 5 shots per second. A curve based on the time since each gun's last shot fixed it |
| It turned away from buildings when walking off | The target search covered only units |
| The last shots went the wrong way | Keep the last target for 0.8 seconds after the final shot |
| It kept firing out of range | A fallback timer and that 0.8 seconds kept each other alive. The timer was removed |

The six arms take turns. Over one full cycle, each spends about 14% extended and firing, 38% pulling back, 18% resting and 30% reaching forward again. The shoulder swings from 24° back to 46° forward.

Each barrel also glows and cools down. A copied `HDRP/Lit` material stayed dark between shots, so the glow uses `HDRP/Unlit`, which works well for solid, bright parts. What made it light up was setting `_UseEmissiveIntensity` and `_EmissiveExposureWeight` to 0, then writing a bright HDR colour to `_UnlitColor` and `_EmissiveColor`. Keep barrels modest, or the bloom washes out the torso. Thin tracers can be brighter. This material can't be made transparent here: see [Rendering](rendering.md#make-it-see-through).

## Sources

- **The game's code**, for build `27447005`: the classes, methods, addresses and parameter names above.
- **Hexmark Destroyer**: the model and base mod are by another modder. The torso turning, firing animation and test setup are ours.
- **DoW4 ModKit 0.5.0** (MIT licence), for how it handles skinned infantry and stripped bones.
- **General Unity knowledge**, for the parts that aren't specific to this game.

## Verification Log

- **Checked in the decompiled code**: `VisualPuppetController$$Init` clearing the controller and building the graph once; `ChangeAnimatorController` switching both ways; `UpdateAnimationController`; the parameter names, read from the game's own text table; `AimH` being divided by the aim limits (`UpdateAnimatorAimParameters`, `0x180BAA8E0`); `Shoot` and `Shooting` being set in `StartAttack`; and clip lengths going into `ModifySimulationData`.
- **Seen in-game on 2026-12-28**, on the Hexmark only: a custom skeleton following a hidden original, a torso turn after `LateUpdate`, aiming from wrist to muzzle, the axis flip, the unarmed building and recording from inside the game. Checked in 60 fps captures, and by playing.
- **Tested in-game on 2026-12-28 on stock units**, build `27447005`, offline, through Proton on Linux. Checked with screenshots and by reading values back:
  - The model listing, on Necron Warriors, Immortals, Deathmarks, a Skorpekh Lord and a Redemptor Dreadnought. Infantry had no controller.
  - A 70° torso turn on the Skorpekh Lord. With stripped bones, the bone reported the turn and the model didn't move. After `DeoptimizeTransformHierarchy`, it did. The same method worked on Deathmarks.
  - An override controller on the Skorpekh Lord, and the infantry idle swap in the table above, measured by how far the legs moved: under 1° for the old idle, 68° for the new one.
  - The mesh-building code, on a Dreadnought and on Deathmarks with restored bones.
  - Both `StartAttack` hooks, and `AimH` with 85° and 170° arcs.
- **From ModKit's code, not tested by us**: putting the stripped skeleton back afterwards, and attachment points changing parent.
- **Inferred, not tested**: the risk of a desync from changed clip lengths.
- **From general Unity knowledge, not checked in this game**: AssetBundle clips, humanoid clips, an unrelated controller restarting the animation, and the table of common problems, apart from the wrong facing and the poses with no effect.
- **Not tested**: a pose set in `Update` on a stock unit, buildings, foot IK, and multiplayer.
- **Corrected**: the first version of this note described only the Hexmark's animation. A later one said a stripped bone simply isn't there, and that assigning an override controller restarts the animation.
