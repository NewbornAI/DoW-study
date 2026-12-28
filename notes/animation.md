# Dawn of War IV — Procedural Animation & Custom Rig Iteration

*How custom-rigged units animate in Dawn of War IV, how to layer 360° torso twist and procedural firing animations on top of them, and how to iterate quickly offline and in-game.*

## TL;DR

- **Never mutate the donor skeleton.** Custom-rigged units typically copy bone poses from a hidden donor skeleton (`hip_JNT`, `spine_03_JNT`) every frame in `LateUpdate`. Modifying the donor bone corrupts the source deltas; instead, postfix the rig driver's `LateUpdate` and rotate only the custom rig's own bones.
- **BattleLib `Y` maps to Unity `-Z`.** Converting simulation `Vector2D(X, Y)` to Unity world space as `(X, 0, +Y)` flips aim angles by 180°. Use `(X, 0, -Y)`.
- **Track both units and structures.** If a torso-twist or barrel-aiming script only queries `Battle.UnitSystem`, kiting away from a building loses the target and sends shots in the walking direction. Query `Battle.StructureSystem` as well, and hold the last target for ~0.8 s after the last shot so the torso never turns away mid-burst.
- **Sync strictly to real shots.** Never combine a target-hold grace window with a fallback firing timer — they form a feedback loop that keeps firing phantom shots after leaving range.
- **Use world-up and aim-right axes + `FromToRotation` for barrels.** Bone-local `up`/`right` on spine/arm joints are rarely aligned with world space, and fixed counter-rotations cancel out to 0° net yaw. Aim barrels directly with `Quaternion.FromToRotation(wrist → muzzle, targetDir)` and drive reach/retract from a continuous phase-locked cosine curve rather than heavy smoothing (which averages rapid fire into static arms).
- **Use `HDRP/Unlit` for opaque glowing parts (coils, tracers).** Cloned `HDRP/Lit` unit materials often suppress `_EmissiveColor` via `_UseEmissiveIntensity` / `_EmissiveExposureWeight`.
- **Iterate in Blender first, verify in-game at 60 fps against an unarmed building.** Offline EEVEE renders take seconds; in-game, `Game.SpawnStructure(..., StructurePhaseSpawnOption.LastPhase, ...)` plus `UnityEngine.ScreenCapture.CaptureScreenshot` gives clean, Alt-Tab-safe 60 fps clips with zero return-fire clutter.

---

## 1. Custom-rigged units and hook order

Custom models that replace a stock unit (for example, a custom Necron Destroyer cloned from a Skorpekh Lord) attach a sibling `SkinnedMeshRenderer` hierarchy under `VehicleVisualPuppet.Model.transform` alongside the hidden donor skeleton:

```text
<donor_base>(Clone)
├── hip_JNT / spine_03_JNT / L_leg_* / R_leg_*   (donor skeleton, driven by Unity Animator)
└── CustomRigRoot
    └── pelvis (legs attach here; follows donor hip_JNT)
        └── spine (upper torso + head + weapon arms attach here)
```

### Reliable visual discovery
- Hook `VehicleVisualPuppet.UpdateVisibility` (postfix) to discover live unit visuals:
  - Check `__instance.IsVisible` and `Battle.UnitSystem.TryGetUnitInfo(__instance.UnitEntityId, out _, out string unitId)`.
  - Store `__instance.UnitEntityId` directly rather than matching by world position.
  - Grab `Transform root = __instance.Model?.transform` and filter out destruction VFX prefabs (names containing `"destruction"`), which also pass through `UpdateVisibility` when a unit dies.

### Why hook order matters
- If a custom rig drives its bones from the donor skeleton in a `LateUpdate()` method, running a separate `MonoBehaviour.LateUpdate()` races against it and may be overwritten on the same frame.
- Postfix the rig driver's `LateUpdate()` directly so procedural bone rotations always compose cleanly *after* the leg walk cycle and donor pose copy have finished for that frame.

---

## 2. 360° Torso Twist While Moving

To let a unit fire in 360° while moving without re-animating every walk-and-shoot direction, rotate only the custom spine bone (the joint above the legs and below the torso/arms) around world `Vector3.up`:

1. **Weapon data (simulation side):**
   - Enable moving fire: `wsim.EnablingState |= CombatState.Standing | CombatState.Moving`.
   - Open the firing arc: `mountSim.AimLeftAngle = 180f`, `mountSim.AimRightAngle = 180f`, `wsim.AttackConeAngle = 360f`, `wsim.RotateWhileShooting = true`, `wsim.AimSpeed = Math.Max(wsim.AimSpeed, 720f)`.
2. **Target lookup (visual side):**
   - Query the unit's `BattleSlotId` and centroid `Vector2D` from `Battle.UnitSystem`.
   - Scan enemy units (`Battle.UnitSystem.GetAllUnitEntityIds`, filtering active units with `memberCount > 0` and `slot != selfSlot && (int)slot > 0`).
   - Scan enemy structures (`Battle.StructureSystem.GetStructuresEntityIds`, checking `IsStructure(id, out var sid)`, `GetBattleSlotId(sid)`, and `GetStructurePosition(sid)`).
   - Convert BattleLib deltas to Unity horizontal vectors with **`dz = -(targetPos.Y - selfPos.Y)`**.
   - Compute `desiredYaw = Vector3.SignedAngle(rootForwardFlat, targetDirFlat, Vector3.up)`, advance `currentYaw = Mathf.MoveTowardsAngle(currentYaw, desiredYaw, 540f * dt)`, and apply:
     ```csharp
     spine.rotation = Quaternion.AngleAxis(currentYaw, Vector3.up) * spine.rotation;
     ```
3. **Out-of-range grace hold:**
   - Cache `LastTargetPos` whenever a target is in range.
   - If the unit walks out of range while finishing a burst, keep `targetWorldPos = LastTargetPos` for `~0.8 s` after the last real shot before blending `desiredYaw` back to `0°`.

---

## 3. Procedural Multi-Arm Firing Animation

When driving individual weapon arms procedurally on top of the twisted torso:

### Common pitfalls (verified in-game)
- **Zero-net-yaw counter-rotations:** If the rest pose spreads arms outward (e.g. 45–60° to the sides), swinging the shoulder inward by `30°` and counter-rotating the elbow/forearm/wrist by `+30°` cancels to `0°` net yaw — the barrel never points at the target.
- **Bone-local axes:** Using `torso.up` and `torso.right` on an imported Maya/Unity spine bone rotates arms along tilted local axes instead of horizontal sweep and vertical recoil. Always build the frame from world `Vector3.up` and `aimRight = Vector3.Cross(Vector3.up, aimForwardFlat).normalized`.
- **Over-damped smoothing at high fire rates:** At ~5 shots/sec (`0.20 s` per shot), an exponential filter like `1 - exp(-6 * dt)` averages rapid extend/retract steps down to near-zero, making the arms look static.

### Pattern that works
1. **Strict 1:1 shot sync:** Trigger each gun's `fireTime[i] = now` only when the rig/weapon's real shot cursor advances (no fallback timer).
2. **Phase-locked cosine curve:** Compute `phase = Mathf.Clamp01((now - fireTime[i]) / cycleDur)` across the full N-gun cycle:
   - `0.00..0.14`: extended (`+1.0`) with sine recoil kick.
   - `0.14..0.52`: cosine-eased retraction (`+1.0 → -1.0`) while cooling.
   - `0.52..0.70`: held retracted (`-1.0`) cooling down.
   - `0.70..1.00`: cosine-eased forward sweep (`-1.0 → +1.0`) preparing for the next shot.
3. **Exact barrel alignment:** For the active/preparing arm (`aimWeight > 0`), measure the actual world vector from `wrist.position` to `muzzle.position` and align it to `targetDir`:
   ```csharp
   Quaternion qFore = Quaternion.FromToRotation(barrelDir0, targetDir);
   forearm.rotation = Quaternion.Slerp(Quaternion.identity, qFore, aimWeight * 0.35f) * forearm.rotation;

   Quaternion qWrist = Quaternion.FromToRotation(barrelDir1, targetDir);
   wrist.rotation = Quaternion.Slerp(Quaternion.identity, qWrist, aimWeight) * wrist.rotation;
   ```
   Apply vertical recoil pitch (`Quaternion.AngleAxis(-recoil * 18f, aimRight)`) afterward.

---

## 4. Per-Gun Emissive Cooldown & Tracer Bolts in HDRP

- **Why `HDRP/Lit` clones stay dark:** Cloning a unit's `HDRP/Lit` material inherits `_UseEmissiveIntensity` and `_EmissiveExposureWeight` settings that can clamp or suppress `_EmissiveColor` on newly created primitives.
- **Reliable opaque glow:** Use `Shader.Find("HDRP/Unlit")` with `_UseEmissiveIntensity = 0`, `_EmissiveExposureWeight = 0`, and write HDR RGB values to `_UnlitColor` / `_BaseColor` / `_EmissiveColor`. (As noted in [rendering.md](rendering.md), avoid `HDRP/Unlit` if you need alpha transparency, but it is ideal for opaque emissive coils and tracer bolts.)
- **Calibration (tested in-game):**
  - Barrel heat/cooldown glow: `hdrGain = Mathf.Lerp(0.45f, 2.1f, heat) + flash * 2.4f` gives a readable emerald cooldown without white bloom washing out the torso.
  - Energy tracer bolts: a pooled thin capsule (`0.032 m` radius × `1.65 m` length, `hdr ≈ 3.2`, ~48 m/s) spawned at `muzzle.position` on each real shot matches native Necron gauss visuals cleanly.

---

## 5. Reproducing & Iterating Quickly

Restarting Dawn of War IV takes ~2 minutes per build, which is too slow for tuning joint angles and timing. A two-stage loop works much better:

### Stage 1 — Offline 60 fps iteration in Blender
1. Export the custom rig's mesh (`vertices`, `uvs`, `triangles`, 4-bone `indices`/`weights`, bone rest positions/parents) plus its diffuse and emissive textures into a `.blend` scene via a headless Blender Python script (`blender --background --python preview.py`).
2. Convert Unity coordinates `(X right, Y up, Z forward)` to Blender `(X right, Y forward, Z up)` and flip triangle winding `(a, c, b)`.
3. Keyframe the exact procedural bone math at 60 fps and render both a **front/3-quarter** camera and a **90° side-profile** camera with `BLENDER_EEVEE`. Profile shots expose forward reach, recoil overshoot, and rest-pose barrel misalignment that front-on views hide.
4. Stitch frames into MP4 + contact sheets with `ffmpeg`:
   ```bash
   ffmpeg -y -framerate 60 -i frames_profile/f_%03d.png -c:v libx264 -pix_fmt yuv420p profile_60fps.mp4
   ffmpeg -y -framerate 60 -i frames_profile/f_%03d.png \
     -vf "select='not(mod(n,7))',scale=480:360,drawtext=text='f%{n}':x=10:y=10:fontsize=24:fontcolor=yellow:box=1:boxcolor=black@0.6,tile=4x4" \
     -frames:v 1 profile_sheet.png
   ```

### Stage 2 — Clean in-game 60 fps verification
1. **Use an unarmed enemy building as the target:** Spawn a finished structure via:
   ```csharp
   ServiceLocator.GetService<KingArt.GameLib.Game>()?.SpawnStructure(
       "bdg_adm_production1_s1", (BattleSlotId)2,
       StructurePhaseSpawnOption.LastPhase, targetPos, 0f);
   ```
   An unarmed building has high HP and produces zero return-fire explosions or plasma flashes.
2. **Avoid the red occlusion silhouette:** Place the building off to the side of the unit (perpendicular to the camera sightline) rather than directly behind the unit in screen space; otherwise the game's enemy-behind-occluder pass paints a bright red silhouette over the unit's arms.
3. **Zoom and capture directly from Unity:**
   - Focus `RTSCamera` on the unit and lower `ZoomTarget` (e.g. `0.16–0.22`).
   - Record consecutive frames at 30–60 fps from `Update()` using `UnityEngine.ScreenCapture.CaptureScreenshot(path)`. Unlike desktop screen grabbers (`x11grab`), Unity's `ScreenCapture` grabs the game's render buffer directly even when the window is unfocused.
   - Stitch the PNG sequence into an MP4 and 4×4 contact sheet with `ffmpeg` to inspect firing cadence, barrel alignment, recoil, and out-of-range transitions frame by frame.
