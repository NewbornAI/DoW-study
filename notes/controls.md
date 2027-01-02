> **This page has moved.** The current version is in dow-STC: [notes/game/controls.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/notes/game/controls.md). This copy is no longer updated.

# Dawn of War IV — Controls, Input, Selection & Command Pipeline

## TL;DR

- **Layered Input System**: `InputService` (`KingArt.Input.Internal.dll`) routes Unity `InputSystem` callbacks top-to-bottom across `GroupInfo` layer stacks (`InputService$$InputCallbackInternal` @ `0x183985010`). Propagation stops when a handler returns `true` or a layer sets `BlockBelow` (`0x29`) / `BlockAllInputBelow` (`0x2A`).
- **Compound Default Mode**: `BattleInput$$.ctor` (`0x180DFF4E0`) composes 16 concurrent `IInputMode`s into `_defaultInputMode` (`CompoundInputMode` @ `0x70`). Modal modes (attack-move, ability targeting, construction, rally point) replace `_currentInputMode` (`0x10`) and fall back to `_defaultInputMode` on cancel (`BattleInput$$SetInputMode` @ `0x180E00A30`, 100-iteration re-entrancy cap).
- **Hidden Selection Modifiers**:
  - **Select All**: `UnitSelectionInputMode$$SelectAll` (`0x180E1B290`) calls `SelectionManager$$SelectAll(onlyOnScreen: !_shiftActive)` (`0x180BEB0D0`). Default selects **on-screen only**; holding **Shift** selects **all units across the entire map**.
  - **Double-Click**: Selects all owned units of the same identifier **on-screen only** (`SelectAllOfIdentifier(entityId, onlyOnScreen: true)` @ `0x180BEA920`).
  - **Shift+Click & Ctrl+Click**: Both set `_modifySelectionActive` (`0xD0`), toggling clicked units in/out of selection (`SelectTopEntity` @ `0x180E1BCA0`).
- **Asymmetric Drag Thresholds**: Left-drag box-select (`UnitSelectionInputMode$$TryGetDragRectangle` @ `0x180E1B010`) checks **distance only** (`SelectionDragThresholdPixelsAt1080p = 80` px scaled by `Screen.height / 1080f`), whereas right-drag box-attack (`UnitAttackInputMode$$IsDrag` @ `0x180E14A70`) requires **both** distance > `80px` (at 1080p) **and** hold time >= `SelectionDragMinHoldSeconds = 0.1s`.
- **Upgrades Default to Batch**: Clicking an upgrade **without Shift** upgrades **all selected matching squads** (`UpgradeItemViewModel$$ApplyUpgradeToAllSelected` @ `0x180B2F570`); holding **Shift** (`_shiftHeld` @ `0x1B8`) restricts the upgrade to **1 unit** (`UpgradeItemViewModel$$Execute` @ `0x180B2F2C0`).
- **Control Groups & Camera Quirks**:
  - `Ctrl+<N>` overwrites group; `Shift+<N>` **appends** to group (`UnitSelectionGroupInputMode$$QuickSelectGroup` @ `0x180E191A0`); double-tap within `0.3s` focuses camera on the **first** entity in the group (`SelectionManager$$FocusCameraOnGroup` @ `0x180BE93C0`). Co-op selected entities (`_coopSelectedEntities` @ `0x108`) are filtered out.
  - Structure hotkeys (`HQ`, `Prod1–3`, `Research`) double-tap within `0.2s` to focus camera (`StructureSelectionHotkeyInputMode$$.ctor` @ `0x180E129B0`, `SelectNext` @ `0x180E12DE0`).
  - `RTSCameraInputMode$$Move` (`0x181226240`) suppresses `MoveLeft` (`0x89`) while `Control` (`0x91`) is held (to avoid camera drift on `Ctrl+A`), whereas `MoveRight`/`Up`/`Down` are not gated.
- **Lockstep Queueing & Missing RTS Staples**: `Battle.Request*` (`KingArt.BattleLib.Public.dll`) has **no** player Patrol or idle-unit cycle command (`MoveToPatrolBehaviour` @ `0x1830B2DD0` is AI/scripting-only). `RequestEnterStructure` (`0x1830BDCD0`) has no `isQueuedOrder` parameter, and `ExecuteAbilityOrder$$Execute` (`0x18073DBF0`) hardcodes `isQueuedOrder = false` for `AbilityType.Retreat (6)`.

---

## 1. Input Architecture & Layer Blocking

### `InputService` & `InputLayer` (`KingArt.Input.Internal.dll`)
- `InputService$$PushLayer` (`0x183984670`) stores `IInputLayer` instances inside per-group `GroupInfo` lists (`_layerGroups` @ `0x10`). Re-pushing a layer with an existing ID removes the old entry and appends the new one at the top.
- `InputService$$IsGroupCanInteract` (`0x183985460`) checks whether the target layer group is blocked by an active group above it (`GroupInfo + 0x20`).
- `InputService$$InputCallbackInternal` (`0x183985010`) walks layers in reverse push order (`Count - 1` down to `0`). Propagation halts when `InputLayer$$OnInputReceived` (`0x18397CAA0`) returns `true`, or when the layer has `BlockBelow` (`0x29`) or `BlockAllInputBelow` (`0x2A`) set.
- `InputLayer` (`0x18397B900`) fields: `Enabled` (`0x28`), `BlockBelow` (`0x29`), `BlockAllInputBelow` (`0x2A`), `AlwaysActive` (`0x2B`), `_onInputReceivedActionId` (`0x30`), `_toRemoveAction` (`0x38`), `_inputActions` (`0x40`), `_continuesInputActions` (`0x48`). Held continuous actions run each frame in `ExecuteContinuesInputActions` (`0x18397D470`).

### `BattleInput` & Mode Switching (`Assembly-CSharp.dll`)
- `KingArt.Input.InputModes.BattleInput$$.ctor` (`0x180DFF4E0`) creates four layers: `_gamePlayInputLayer` (`0x50`), `_battlefieldPointerLayer` (`0x58`), `_debugInputLayer` (`0x60`), and `_ingameSequenceInputLayer` (`0x68`).
- It instantiates `UnitAttackInputMode` (`0x88`), `UnitSelectionInputMode` (`0x90`), `RTSCameraInputMode` (`0x78`), and bundles 16 concurrent `IInputMode`s into `_defaultInputMode` (`CompoundInputMode` @ `0x70`).
- `BattleInput$$Activate` (`0x180E00890`) activates `_defaultInputMode` and binds `LeftMouseButton` and `QueueOrder` (`HandleQueueOrder` @ `0x180E00A20`, writing `_queueOrder` @ `0x80` if `!handled`).
- `BattleInput$$SetInputMode` (`0x180E00A30`) drains deactivation in a `do/while` loop (capped at `100` iterations), assigns `_currentInputMode` (`0x10`), and falls back to `_defaultInputMode` (`0x70`) when `inputMode == null && useDefaultFallback`.
- `BattleInput$$PushGameplayLayers` (`0x180E01140`) / `PopGameplayLayers` (`0x180E01190`) push/pop both `_gamePlayInputLayer` (`0x50`) and `_battlefieldPointerLayer` (`0x58`).

---

## 2. Selection, Box-Select, Double-Click & Sub-Selection

### Left-Click, Modifiers & Box-Select (`UnitSelectionInputMode`)
- **Modifier Handling**: `UnitSelectionInputMode$$Control` (`0x180E1A260`) writes `_controlActive` (`0xD2`), `Shift` (`0x180E1A290`) writes `_shiftActive` (`0xD1`), and both maintain `_modifySelectionActive` (`0xD0 = _controlActive || _shiftActive`).
- **Click Toggle**: `UnitSelectionInputMode$$<LeftMouseButton>g__SelectTopEntity|29_6` (`0x180E1BCA0`) checks `_modifySelectionActive` (`0xD0`):
  - If held and the clicked entity (`EntityType == 0`) is already selected, it calls `ISelectionManager.Deselect(entityId)` (vtable slot `0x0B`).
  - If held and not selected (and owned), it adds the unit via `SelectEntity(entityId, replaceSelection: false)`.
  - Thus **both `Shift+Click` and `Ctrl+Click`** toggle units in/out of the current selection.
- **Drag Box Threshold**: `UnitSelectionInputMode$$TryGetDragRectangle` (`0x180E1B010`) and `LeftMouseButton` (`0x180E1A300`) check `GameConfiguration.SelectionDragThresholdPixelsAt1080p` (`+0xF8`, shipped value **`80`** px), scaled by `Screen.height / 1080f`. Left-drag is suppressed if `UnitAttackInputMode.Dragging` (`+0xBD`) is `true`. Note: unlike drag-attack, left-drag does **not** check `SelectionDragMinHoldSeconds`.
- **Box Visualization**: `UnitSelectionInputMode$$Update` (`0x180E1ADA0`) positions `_selectionRectVisual` (`0xA0`) divided by `_canvas.scaleFactor` (`0xA8`).
- **Double-Click Select Same Type**: On pointer down, `LeftMouseButton` (`0x180E1A300`) sets `_waitForSecondClick` (`0xD8`) and `_firstClickEntity` (`0xDC`). `Update` (`0x180E1ADA0`) increments `_doubleClickTimer` (`0xD4`) by `Time.deltaTime` until `DOUBLE_CLICK_TIME`. A second click on the same owned `_firstClickEntity` calls `SelectionManager$$SelectAllOfIdentifier(entityId, onlyOnScreen: true)` (`0x180BEA920`) and sets `_doubleClickHandled` (`0xE0 = 1`) so pointer-up does not overwrite selection.
- **Select All (On-Screen vs Map-Wide)**: `UnitSelectionInputMode$$SelectAll` (`0x180E1B290`) calls `ISelectionManager.SelectAll(onlyOnScreen: !_shiftActive)` (`0x180BEB0D0`). Without `Shift`, only on-screen units are selected; with `Shift`, all units across the map are selected.
- **Sub-Selection Cycling**: `UnitSelectionInputMode$$CycleMainSelection` (`0x180E1A2C0`) calls `SelectionManager$$CycleMainSelection` (`0x180BE9EE0`), which prioritizes cycling through selected entities in `_quickGroupSelectUnits` (`0x130`), falling back to `SingleCycleMainSelection` (`0x180BE96D0`) when fewer than 2 entities are selected.

---

## 3. Command Dispatch, Queueing & Smart Orders

### Right-Click Context Resolution
- **Movement & Rally Points**: `UnitMovementInputMode$$RightMouseButton` (`0x180E17CF0`) aborts if a single selected unit has `UnitActor._isUncontrollable` (`+0x80`) set. If a structure is selected, it calls `Game$$SetRallyPoint` (`0x1839618C0`); for mobile units, it reads `BattleInput.QueueOrder` and calls `Game$$Move` (`0x18395FD50`), showing ground indicator type `3`.
- **Attack & Drag-Attack**: `UnitAttackInputMode$$HandlePointerButton` (`0x180E14300`) routes clicks to `AttackClickedEntity` (`0x180E14EF0`) and drags to `AttackHoveredEntities` (`0x180E15340`).
  - `UnitAttackInputMode$$IsDrag` (`0x180E14A70`) requires **both** hold time >= `GameConfiguration.SelectionDragMinHoldSeconds` (`+0xFC`, shipped **`0.1s`**) **and** drag distance > `SelectionDragThresholdPixelsAt1080p` (`+0xF8`, shipped **`80px`** at 1080p).
  - Drag-attack is skipped if `UnitSelectionInputMode._dragging` (`0x91`) is active or `FlyingAboveTarget` (`0x180E14E10`) is `true`.
  - `AttackHoveredEntities` constructs `AttackCommand` passing `GameConfiguration.EnableChaseInFow` (`+0x99`, shipped **`False`**).
- **Attack-Move**: `UnitAttackMoveInputMode$$LeftMouseButton` (`0x181227590`, `Dow4.Input.InputModes.Standalone.dll`) requires >= 1 selected entity, reads `QueueOrder`, enqueues `AttackMoveCommand` (`RequestAttackMove`), shows ground indicator type `3`, and exits attack-move mode.
- **Conquer / Capture**: `UnitConquerInputMode$$RightMouseButton` (`0x180E15E30`) enqueues `CaptureConquerableCommand` (`RequestCaptureConquerable` @ `0x1830BEA00`) with `isQueuedOrder`.
- **Revive**: `UnitReviveInputMode$$RightMouseButton` (`0x180E16390`) calls `Game$$Move` (`0x18395FD50`) with `isQueuedOrder`.
- **Garrison / Manable Structures**:
  - `UnitManableStructureInputMode$$RightMouseButton` (`0x180E17280`) dispatches `RequestManableStructureInteraction` (`0x1830BDD30`, supports `isQueuedOrder`).
  - `UnitEnterableStructureInputMode$$RightMouseButton` (`0x181228260`) checks ownership (`GetBattleSlotId == localSlot`) and `CanAnySelectedEntityEnterStructure` (`0x181227DE0`), then enqueues `EnterStructureCommand` (`RequestEnterStructure` @ `0x1830BDCD0` — **no `isQueuedOrder` support**).
- **Aid / Repair**: `AidTargetInputMode$$RightMouseButton` (`0x180DFE770`) resolves an aid ability via `TryGetAidAbility` (`0x180DFF070`) + `CanAid` (`0x180DFEBF0`) and calls `Game$$UseAbility` with `isQueuedOrder`.
- **Rally Point Mode**: `PlaceRallyPointInputMode$$ActivateInputMode` (`0x181224A00`) pushes a 2-mode `CompoundInputMode` pairing `PlaceRallyPointInputMode` with `RTSCameraInputMode`.
- **Reserve Deployment**: `DeployReserveInputMode$$DeployEntity` (`0x180E10480`) validates placement (`0xA8`/`0xA9`), converts preview Euler Y to radians, and enqueues `DeployReservistCommand` (`RequestDeployReservist` @ `0x1830BD9D0`).

### Entity Orders, Stances, Abilities, Auto-Cast & Upgrades
There are 7 `AbstractEntityOrder` subclasses (`Assets.Code.Data.EntityOrders.*`): `AttackMoveOrder` (`0x18073C240`), `CancelConstructionOrder` (`0x18073C480`), `DeployOrder` (`0x18073C6E0`), `ExecuteAbilityOrder` (`0x18073DBF0`), `HaltOrder` (`0x18073ECB0`), `PlaceRallyPointOrder` (`0x18073EDC0`), and `SelfDestructionOrder` (`0x18073EF50`).

- **Stances & Styles**: `CombatStance` (`Defensive = 0`, `Aggressive = 1`, `Stationary = 2`) and `CombatStyle` (`Ranged = 0`, `Melee = 1`, `None = 2`). `StanceModuleViewModel$$SwitchToNextStance` (`0x180634A90`) cycles `(index - 1 + len) % len` and sends `ChangeCombatStanceCommand` (`RequestChangeCombatStance` @ `0x1830BE550`).
- **Abilities, Retreat & Auto-Cast (`ExecuteAbilityOrder`)**:
  - `AbilityType` enum: `None (0)`, `Buff (1)`, `MultiStep (2)`, `TriggerWeapon (3)`, `Charge (4)`, `Aid (5)`, `Retreat (6)`.
  - `UnitSkillViewModel$$Execute` (`0x180B17FC0`) / `AlternativeExecute` (`0x180B17EF0`) forward to `ExecuteAbilityOrder$$Execute` (`0x18073DBF0`) / `AlternativeExecute` (`0x18073E230`).
  - **Multi-Select Aid/Retreat Bypass**: Even if the main-selected unit's ability is disabled, `ExecuteAbilityOrder$$Execute` allows `Aid (5)` and `Retreat (6)` when `CurrentlySelectedEntities.Count >= 2` and `AbilitySystemActor$$CheckIfAnyIsEnabled` returns `true`.
  - **Retreat Never Queues**: For `AbilityType.Retreat (6)`, `ExecuteAbilityOrder$$Execute` hardcodes `isQueuedOrder = false` before calling `Game$$UseAbility`.
  - **Auto-Cast**: `ExecuteAbilityOrder$$AlternativeExecute` (`0x18073E230`) checks for `AutoAbilityInfo` (`+0xC0 -> +0x10 != null`) and calls `Game$$ToggleAutoAbility` (`RequestToggleAutoAbility` @ `0x1830BE340`). `Aid (5)` can toggle auto-cast even when currently disabled if not blocked by slot `0x1E`.
- **Wargear / Upgrades (`UpgradeItemViewModel`)**:
  - `UpgradeItemViewModel$$Update` (`0x180B2DE80`) syncs `_shiftHeld` (`0x1B8`) from `BattleInput.QueueOrder` (`Shift`).
  - **Default (No Shift, `_shiftHeld == false`)**: `UpgradeItemViewModel$$Execute` (`0x180B2F2C0`) calls `ApplyUpgradeToAllSelected` (`0x180B2F570`), applying/replacing the upgrade on **every selected squad sharing the same identifier/base identifier**; tooltip shows combined multi-unit cost (`GetUpgradeCostToAllSelected`).
  - **With Shift (`_shiftHeld == true`)**: `Execute` calls `Game$$StartUpgrade` / `Game$$ReplaceUpgrade` on **only the single main-selected entity** (`_entityId` @ `0x144`), and the tooltip displays `1/1` single-unit cost.
  - `AbilityUpgradeSlotItemViewModel$$Execute` (`0x180B1BED0`) / `AlternativeExecute` (`0x180B1BC70`) mirror `UnitSkillViewModel` for upgrade-granted abilities.

---

## 4. Camera, Control Groups, Structures & Notifications

### Control Groups (`UnitSelectionGroupInputMode` & `SelectionManager`)
- `UnitSelectionGroupInputMode$$.ctor` (`0x180E18670`) initializes `doubleTapTime` (`0x98`) to **`0.3f` s** (`0x3E99999A`).
- `UnitSelectionGroupInputMode$$QuickSelectGroup` (`0x180E191A0`) extracts the group index via `_quickSelectRegex` (`0x88`):
  - `ControlHeld` (`0x91`): calls `CreateQuickSelectGroup(..., append: false)` (`0x180E18F90`) -> `SelectionManager$$AssignSelectedEntitiesToGroup` (`0x180BE8230`).
  - `ShiftHeld` (`0x90`): calls `CreateQuickSelectGroup(..., append: true)` (`0x180E18F90`), **appending** selected units to the group.
  - Unmodified: calls `SelectionManager$$SelectGroup` (`0x180BE9060`), which skips any entity present in `_coopSelectedEntities` (`0x108`).
  - **Double-Tap**: Pressing the same group within `0.3s` calls `SelectionManager$$FocusCameraOnGroup` (`0x180BE93C0`), focusing the camera (`RTSCamera$$FocusOnPosition`) on the **first** entity in that group.
- `UnitSelectionGroupInputMode$$FocusGroupQuickSelect` (`0x180E195F0`) directly invokes `FocusCameraOnGroup`.
- **Reserves**: `SelectionManager$$HandleEntityPlacedInReserveMessage` (`0x180BF3930`) and `HandleReserveDeployed` (`0x180BF3DC0`) hide/activate hero selection circle indicators.

### Structure Selection Hotkeys
- `StructureSelectionHotkeyInputMode$$.ctor` (`0x180E129B0`) sets `_doubleTapTime` (`0x94`) to **`0.2f` s** (`0x3E4CCCCD`).
- `Activate` (`0x180E12A30`) binds 5 actions: `SelectHq`, `SelectProd1`, `SelectProd2`, `SelectProd3`, `SelectResearch`.
- `SelectNext` (`0x180E12DE0`) cycles structures via `GroupStructureSelectionService$$GetGroupStructure` (`0x180BDCDB0`); double-tapping the same group within `0.2s` calls `RTSCamera$$FocusOnPosition` on `_lastSelectetId` (`0x9C`).

### Camera Controls (`RTSCameraInputMode`)
- `RTSCameraInputMode$$Move` (`0x181226240`) combines `_moveLeftActive` (`0x89`), `_moveRightActive` (`0x8A`), `_moveUpActive` (`0x8B`), `_moveDownActive` (`0x8C`) into `RTSCameraController.Move` (`0x20`). **Quirk**: `_moveLeftActive` is ignored when `_controlActive` (`0x91`) is `true` (preventing left-scroll on `Ctrl+A`), while right/up/down are not gated.
- `RTSCameraInputMode$$Zoom` (`0x1812263F0`) writes `RTSCameraController.Zoom` (`0x28`), ignoring mouse-wheel zoom while keyboard zoom (`_zoomInActive` `0x8F` or `_zoomOutActive` `0x90`) is held.
- `Pan` (`0x181226610`), `FreeLook` (`0x1812266B0`), `MouseRotate` (`0x181226770`), and `Reset` (`0x1812267D0`) write `RTSCameraController` fields `0x30`, `0x31`, `0x33`, and `0x34`. Static flags `DisableZoom`, `DisablePan`, and `DisableMove` globally mute each axis.

### Notifications & Absent Commands
- `IngameNotificationsViewModel$$FocusNextNotification` (`0x180B58FC0`) cycles notifications backward (`index - 1`, wrapping to `Count - 1`) and focuses the camera.
- **No Player Patrol / Idle-Unit Hotkey**: `KingArt.BattleLib.Battle$$Request*` (`0x1830BD860`–`0x1830C0660`) has no `RequestPatrol` and `Assembly-CSharp`/`Dow4.Input` contain no idle-unit cycling hotkey (`MoveToPatrolBehaviour` @ `0x1830B2DD0` is AI/scripting-only).

---

## 5. Lockstep Command Mapping & Queueing Matrix (`Battle.Request*`)

| Player Action | Input / UI Source | `Battle.Request*` (`KingArt.BattleLib.Public.dll`) | Shift-Queueable (`isQueuedOrder`)? |
|---|---|---|---|
| Box / Click / Group Select | `UnitSelectionInputMode`, `SelectionManager` | `RequestSelect` (`0x1830BDB50`) | N/A |
| Right-Click Move / Revive | `UnitMovementInputMode` (`0x180E17CF0`), `UnitReviveInputMode` (`0x180E16390`) | `RequestMove` (`0x1830BDC30`) | **Yes** |
| Right-Click / Box Attack | `UnitAttackInputMode$$AttackHoveredEntities` (`0x180E15340`) | `RequestAttack` (`0x1830BDDA0`, `0x1830BDEE0`) | **Yes** |
| Attack-Move | `UnitAttackMoveInputMode$$LeftMouseButton` (`0x181227590`) | `RequestAttackMove` (`0x1830BDF90`) | **Yes** |
| Capture Point | `UnitConquerInputMode$$RightMouseButton` (`0x180E15E30`) | `RequestCaptureConquerable` (`0x1830BEA00`) | **Yes** |
| Start / Continue Build | `ConstructionPlacementInputMode` | `RequestStartConstruction` (`0x1830BE7C0`), `RequestContinueConstruction` (`0x1830BE860`) | **Yes** |
| Man Emplacement | `UnitManableStructureInputMode$$RightMouseButton` (`0x180E17280`) | `RequestManableStructureInteraction` (`0x1830BDD30`) | **Yes** |
| Cast Ability / Aid | `ExecuteAbilityOrder$$Execute` (`0x18073DBF0`), `AidTargetInputMode` | `RequestUseAbility` (`0x1830BE010`–`0x1830BE230`) | **Yes** (except **Retreat**: hardcoded `false`) |
| Enter Structure / Bunker | `UnitEnterableStructureInputMode$$RightMouseButton` (`0x181228260`) | `RequestEnterStructure` (`0x1830BDCD0`) | **No** (no parameter) |
| Toggle Auto-Cast | `ExecuteAbilityOrder$$AlternativeExecute` (`0x18073E230`) | `RequestToggleAutoAbility` (`0x1830BE340`) | **No** |
| Halt / Stop | `HaltOrder$$Execute` (`0x18073ECB0`) | `RequestHalt` (`0x1830BE5B0`) | **No** |
| Change Stance / Style | `StanceModuleViewModel$$SwitchToNextStance` (`0x180634A90`) | `RequestChangeCombatStance` (`0x1830BE550`), `RequestChangeCombatStyle` (`0x1830BE4F0`) | **No** |
| Set Rally Point | `UnitMovementInputMode` / `PlaceRallyPointInputMode` | `RequestSetRallyPoint` (`0x1830BF9B0`, `0x1830BFA30`) | **No** |
| Deploy Reserve | `DeployReserveInputMode$$DeployEntity` (`0x180E10480`) | `RequestDeployReservist` (`0x1830BD9D0`) | **No** |
| Start / Replace / Remove Upgrade | `UpgradeItemViewModel$$Execute` (`0x180B2F2C0`) | `RequestStartUpgrade` (`0x1830BF190`), `RequestReplaceUpgrade` (`0x1830BF290`), `RequestRemoveUpgrade` (`0x1830BF210`) | **No** |

---

## Verification Log (5-Loop Audit)

- **Loop 1 (VA, Offset & Field Audit)**: Inspected `UnitAttackInputMode`, `UnitActor`, `InputLayer`, and `ISelectionManager` in `dump.cs`.
  - **Caught & Fixed**: `UnitSelectionInputMode$$SelectAll` (`0x180E1B290`) passes `onlyOnScreen = !_shiftActive` to `ISelectionManager.SelectAll(bool onlyOnScreen)` — previously misread as `clearSelection`.
  - **Caught & Fixed**: Named previously unnamed offsets: `UnitActor._isUncontrollable` (`0x80`), `UnitAttackInputMode.Dragging` (`0xBD`), `InputLayer.Enabled`/`BlockBelow`/`BlockAllInputBelow`/`AlwaysActive` (`0x28`–`0x2B`).
- **Loop 2 (Callee 2nd-Order Depth)**: Decompiled `UpgradeItemViewModel$$Update` (`0x180B2DE80`), `UnitSelectionInputMode$$Control`/`Shift`/`SelectTopEntity`/`ClickEntity` (`0x180E1A260`, `0x180E1A290`, `0x180E1BCA0`, `0x180E1BEF0`), `UnitAttackInputMode$$IsDrag` (`0x180E14A70`), and `.ctor`s for `UnitSelectionGroupInputMode` (`0x180E18670`) and `StructureSelectionHotkeyInputMode` (`0x180E129B0`).
  - **Caught & Fixed (Major Boolean Inversion)**: `UpgradeItemViewModel$$Execute` (`0x180B2F2C0`) batch-upgrades **all selected matching units by default (`_shiftHeld == false`)**, and holding **Shift (`_shiftHeld == true`)** restricts the upgrade to **1 unit** — previously inverted!
  - **Added**: Verified asymmetric drag-attack (`SelectionDragMinHoldSeconds` + `SelectionDragThresholdPixelsAt1080p`) vs left-drag (distance only), `Shift+Click` & `Ctrl+Click` both toggling selection, and exact double-tap windows (`0.3s` control groups, `0.2s` structure hotkeys).
- **Loop 3 (Shipped Data Cross-Check)**: Cross-checked against [game settings](game-settings.md): confirmed `SelectionDragThresholdPixelsAt1080p = 80`, `SelectionDragMinHoldSeconds = 0.1`, `EnableChaseInFow = False`, and verified `AbilityType`, `CombatStance`, and `CombatStyle` enums in `dump.cs`.
- **Loop 4 (Adversarial Falsification)**: Audited all 7 `AbstractEntityOrder` subclasses, all 80 `Battle.Request*` signatures, and `ExecuteAbilityOrder$$Execute` (`0x18073DBF0`) branches.
  - **Confirmed**: No player Patrol or idle-unit cycling hotkey exists anywhere in `Assembly-CSharp` / `Dow4.Input` / `Battle.Request*`.
  - **Discovered**: `RequestEnterStructure` (`0x1830BDCD0`) lacks `isQueuedOrder`, `AbilityType.Retreat (6)` hardcodes `isQueuedOrder = false`, and `Aid (5)` / `Retreat (6)` bypass main-selection disabled checks via `CheckIfAnyIsEnabled` during multi-select.
- **Loop 5 (Polish)**: Rewrote `notes/controls.md` with corrected TL;DR, full Shift-queueing matrix, exact field names/constants, and this verification log.
