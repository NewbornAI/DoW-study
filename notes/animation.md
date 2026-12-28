# Dawn of War IV — Procedural Animation & Custom Rig Iteration

*How custom-rigged units animate in Dawn of War IV, how to add 360° torso twist and procedural weapon aiming on top of them, and how to iterate quickly offline and in-game.*

## TL;DR

- **Never mutate the donor skeleton.** Custom-rigged units copy poses from a hidden donor skeleton (`hip_JNT`, `spine_03_JNT`) each frame in `LateUpdate`. Mutating donor bones corrupts the source deltas; postfix the rig driver's `LateUpdate` and rotate only the custom rig's own bones.
- **BattleLib `Y` maps to Unity `-Z`.** Converting simulation `Vector2D(X, Y)` as `(X, 0, +Y)` flips aim angles by 180°. Use `(X, 0, -Y)`.
- **Track both units and structures.** If a torso-twist or barrel-aiming script only queries `Battle.UnitSystem`, kiting away from a building loses the target. Query `Battle.StructureSystem` too, and hold the last target briefly after the last shot so the torso does not turn away mid-burst.
- **Sync firing animations strictly to real shots.** Pairing a target-hold grace window with a fallback firing timer creates a self-sustaining loop that keeps firing phantom shots out of range.
- **Aim barrels in world space with `FromToRotation`.** Imported spine/arm bones rarely have world-aligned local axes, and fixed counter-rotations cancel out on wide rest poses. Use world `Vector3.up` / aim-right plus `Quaternion.FromToRotation(wrist → muzzle, targetDir)`.
- **Use `HDRP/Unlit` for opaque glowing parts (barrels, tracers).** Cloned `HDRP/Lit` unit materials often suppress `_EmissiveColor` via `_UseEmissiveIntensity` / `_EmissiveExposureWeight`.
- **Iterate offline in Blender, verify in-game against an unarmed building.** Offline EEVEE renders take seconds; in-game, `Game.SpawnStructure(..., StructurePhaseSpawnOption.LastPhase, ...)` plus `UnityEngine.ScreenCapture.CaptureScreenshot` gives clean, Alt-Tab-safe 60 fps clips.

---

## 1. Custom-rigged units and hook order

Custom models that replace a stock unit typically attach a sibling `SkinnedMeshRenderer` hierarchy under `VehicleVisualPuppet.Model.transform` alongside the hidden donor skeleton:

```text
<donor_base>(Clone)
├── hip_JNT / spine_03_JNT / L_leg_* / R_leg_*   (donor skeleton, driven by Unity Animator)
└── CustomRigRoot
    └── pelvis (legs attach here; follows donor hip_JNT)
        └── spine (upper torso + head + weapon arms attach here)
```

### Discovering live unit visuals
- Postfix `VehicleVisualPuppet.UpdateVisibility`:
  - Check `__instance.IsVisible` and `Battle.UnitSystem.TryGetUnitInfo(__instance.UnitEntityId, out _, out string unitId)`.
  - Store `__instance.UnitEntityId` on your tracked rig rather than matching by world position.
  - Read `Transform root = __instance.Model?.transform` and skip destruction VFX prefabs (names containing `"destruction"`), which also pass through `UpdateVisibility` on death.

### Hook ordering
- A separate `MonoBehaviour.LateUpdate()` can run before the custom rig copies donor poses for the frame, causing your bone rotations to be overwritten.
- Postfix the rig driver's `LateUpdate()` directly so procedural rotations always compose *after* leg locomotion and donor pose copying.

---

## 2. 360° torso twist while moving

To support 360° firing on the move without authoring new directional walk-and-shoot clips, rotate only the custom spine bone (above the legs, below the upper torso/weapons) around world `Vector3.up`:

1. **Enable 360° moving fire on the weapon** (see [unit-modding.md](unit-modding.md)): set `CombatState.Moving`, `AttackConeAngle = 360f`, and `AimLeftAngle = AimRightAngle = 180f`.
2. **Resolve the active target in Unity space:**
   - Read the unit's `BattleSlotId` and centroid `Vector2D` from `Battle.UnitSystem`.
   - Scan enemy units (`Battle.UnitSystem.GetAllUnitEntityIds`, filtering active units with `memberCount > 0` and `slot != selfSlot && (int)slot > 0`).
   - Scan enemy structures (`Battle.StructureSystem.GetStructuresEntityIds`, checking `IsStructure(id, out var sid)`, `GetBattleSlotId(sid)`, and `GetStructurePosition(sid)`).
   - Convert BattleLib offsets to Unity horizontal vectors using **`dz = -(targetPos.Y - selfPos.Y)`**.
   - Compute `desiredYaw = Vector3.SignedAngle(rootForwardFlat, targetDirFlat, Vector3.up)`, blend smoothly toward it, and apply:
     ```csharp
     spine.rotation = Quaternion.AngleAxis(currentYaw, Vector3.up) * spine.rotation;
     ```
3. **Hold aim briefly when leaving range:** Cache `LastTargetPos` while a target is in range, and hold it for a short grace window (~0.5–0.8 s) after the last real shot so the torso finishes the final burst before turning forward.

---

## 3. Procedural weapon-arm aiming and recoil

When animating individual weapon arms procedurally on top of a twisted torso:

### Pitfalls to avoid
- **Fixed counter-rotations:** If a model's rest pose angles arms outward, swinging the shoulder inward and applying equal opposite yaw across elbow/forearm/wrist produces `0°` net yaw — the barrel stays pointed sideways.
- **Bone-local axes:** Imported spine/arm bones often have rotated local `up`/`right` vectors. Always construct the sweep frame from world `Vector3.up` and `aimRight = Vector3.Cross(Vector3.up, aimForwardFlat).normalized`.
- **Heavy exponential smoothing on rapid fire:** At high fire rates, slow exponential damping averages fast extend/retract targets down near zero, making arms look static.
- **Fallback firing timers:** Never synthesize fallback shots when `enemyInRange` is true if `SpineTwist` also holds `enemyInRange` during a post-shot grace window — they keep each other alive indefinitely.

### Recommended pattern
1. **Strict 1:1 shot sync:** Record `fireTime[gun]` only when the weapon/rig's real shot counter advances.
2. **Phase-locked motion curve:** Drive extension/retraction from continuous `phase = Mathf.Clamp01((now - fireTime[gun]) / cycleDur)` using cosine easing (extended during recoil → smooth retract while cooling → smooth forward sweep before the next shot). This stays crisp and readable at any fire rate.
3. **Direct barrel alignment:** When an arm is extended (`aimWeight > 0`), measure `wrist.position → muzzle.position` and align it to `targetDir`, splitting the rotation between forearm (partial) and wrist (full remainder):
   ```csharp
   Quaternion qFore = Quaternion.FromToRotation(barrelDir0, targetDir);
   forearm.rotation = Quaternion.Slerp(Quaternion.identity, qFore, aimWeight * 0.35f) * forearm.rotation;

   Quaternion qWrist = Quaternion.FromToRotation(barrelDir1, targetDir);
   wrist.rotation = Quaternion.Slerp(Quaternion.identity, qWrist, aimWeight) * wrist.rotation;
   ```
   Apply recoil pitch around `aimRight` afterward.

---

## 4. Emissive barrel glow and tracer bolts in HDRP

- **Cloned `HDRP/Lit` materials often appear dark:** Unit materials commonly use `_UseEmissiveIntensity` and `_EmissiveExposureWeight` settings that suppress `_EmissiveColor` on newly spawned primitives.
- **Use `HDRP/Unlit` for opaque glowing parts:** Set `_UseEmissiveIntensity = 0` and `_EmissiveExposureWeight = 0`, and write HDR colors to `_UnlitColor` / `_BaseColor` / `_EmissiveColor`. Keep HDR gains restrained on weapon barrels so bloom does not wash out the torso, and slightly higher on thin pooled tracer capsules so shots read clearly at RTS camera distance. (See [rendering.md](rendering.md) for why `HDRP/Unlit` cannot be made transparent here.)

---

## 5. Fast iteration workflow (Blender + in-game 60 fps)

Because booting the game takes ~2 minutes, split animation work into two stages:

### Stage 1 — Offline iteration in Blender
1. Load the custom rig's mesh, UVs, skin weights, bone hierarchy, and diffuse/emissive textures into a `.blend` scene via headless Blender (`blender --background --python preview.py`).
2. Convert Unity coordinates `(X right, Y up, Z forward)` to Blender `(X right, Y forward, Z up)` and flip triangle winding `(a, c, b)`.
3. Keyframe the procedural bone math at 60 fps and render both a **front/3-quarter** camera and a **90° side-profile** camera with `BLENDER_EEVEE`. Profile views immediately expose reach depth, recoil overshoot, and misaligned barrels that front views hide.
4. Stitch frames into MP4 and contact sheets with `ffmpeg`:
   ```bash
   ffmpeg -y -framerate 60 -i frames_profile/f_%03d.png -c:v libx264 -pix_fmt yuv420p profile_60fps.mp4
   ffmpeg -y -framerate 60 -i frames_profile/f_%03d.png \
     -vf "select='not(mod(n,7))',scale=480:360,drawtext=text='f%{n}':x=10:y=10:fontsize=24:fontcolor=yellow:box=1:boxcolor=black@0.6,tile=4x4" \
     -frames:v 1 profile_sheet.png
   ```

### Stage 2 — Clean in-game verification
1. **Shoot an unarmed enemy building:** Spawn a finished structure via:
   ```csharp
   ServiceLocator.GetService<KingArt.GameLib.Game>()?.SpawnStructure(
       "bdg_adm_production1_s1", (BattleSlotId)2,
       StructurePhaseSpawnOption.LastPhase, targetPos, 0f);
   ```
   Unarmed production buildings have high HP and zero return-fire VFX clutter.
2. **Keep the building off the camera sightline:** Place the building to the side of the unit rather than behind it in screen space; otherwise the enemy-behind-occluder pass paints a red silhouette over the unit.
3. **Capture directly from Unity:** Zoom `RTSCamera.ZoomTarget` onto the unit and record consecutive frames in `Update()` with `UnityEngine.ScreenCapture.CaptureScreenshot(path)`. Unlike OS screen grabbers, `ScreenCapture` captures the game's render buffer directly even when the window is unfocused.
