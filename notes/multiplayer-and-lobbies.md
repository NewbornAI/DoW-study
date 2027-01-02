> **This page has moved.** The current version is in dow-STC: [notes/game/multiplayer-and-lobbies.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/notes/game/multiplayer-and-lobbies.md). This copy is no longer updated.

# Dawn of War IV — Multiplayer, Lobbies & Modding Safety

*How lockstep verification, multiplayer lobby slots, team elimination, and post-match result handling work under the hood.*

## TL;DR

- **Every peer simulates everything.** `Battle$$ExecuteTick` (`0x1830C09C0`) computes checksums (`Battle$$ComputeChecksum` @ `0x1830C6FA0`, `Battle$$ChecksumSystems` @ `0x1830C71C0`) that include `AISystem$$Serialize` (`0x18355FA60`). Disabling AI on one client desyncs immediately unless `ChecksumSystems` is patched on both peers.
- **Simulation ticks live on `Battle`, not `BattleView`.** `Battle$$ComputeTick` (`0x1830C0BC0`) is the simulation-thread entry point; `NextTick` (`0x1830D9A80`) is on `KingArt.BattleLib.BattleView` on the main thread.
- **Lobbies bind humans and AI to 1-indexed `BattleSlotId`s** through `GameSetupService`, `LobbyClient$$AddAi`, and `MultiplayerGameSetupUtil$$SetupBattleSlots`, queried in-battle through `BattleParticipantSystem`.
- **`AllHQsRequireDestruction` behaves differently in single-player vs multiplayer.** When `!Battle._isMultiplayerGame`, losing a human-operated slot's HQ eliminates the entire team even if `AllHQsRequireDestruction` is `true`.
- **Match results and profile writes share `GameResultService$$OnUpdate`.** Skipping `OnUpdate` hides the Victory/Defeat screen; skipping only `UpdateStatistics` and `UpdateAchievements` protects the profile while preserving post-match UI.

For AI internals and shared-cache caveats see [Skirmish AI](ai.md); for thread layout and replay recording see [Engine and performance](performance.md).

---

## 1. Lockstep, Checksums & Command Ownership

### 1.1 Tick Entry Points & State Verification
- **`Battle$$ExecuteTick`** (`0x1830C09C0`) runs **`Battle$$ComputeTick`** (`0x1830C0BC0`) on the simulation thread, then runs **`Battle$$ComputeChecksum`** (`0x1830C6FA0`) in multiplayer (or when `ForceComputeChecksumAlwaysActive` is set; see [Engine and performance](performance.md#2-simulation-bottlenecks-battlecomputetick--0x1830c0bc0)).
- **`Battle$$ComputeTick`** (`0x1830C0BC0`) is the correct hook for per-tick simulation logic. `KingArt.BattleLib.BattleView$$NextTick` (`0x1830D9A80`) runs on the Unity main thread for presentation only.
- **`Battle$$ChecksumSystems`** (`0x1830C71C0`) serializes each deterministic system into the checksum writer, including **`AISystem$$Serialize`** (`0x18355FA60`).
- **`KingArt.Networking.SessionStateVerification`** (`Record` @ `0x183A386E0`, `GetTickStatus` @ `0x183A39250`, `TryGetChecksum` @ `0x183A393E0`) stores per-player, per-tick checksums parsed from network messages (`MessageFactory$$TryParseChecksumPayload` @ `0x183A37030`).

### 1.2 Why Host-Only AI Forwarding Is Fragile
Because `Battle$$ChecksumSystems` (`0x1830C71C0`) hashes `AISystem` state every tick, running custom AI only on the host and suppressing `SkirmishAIPlanner` on remote clients causes an immediate checksum mismatch unless `ChecksumSystems` is also modified on every peer. Furthermore, `ActionLauncher$$Add` (`0x1831A1010`, overload `0x1831A1140`) queues actions directly inside the local simulation rather than going through the network transport (`KingArt.Networking.Client$$Request` @ `0x183A32710`, `KingArt.Networking.Session.GameSession$$Request` @ `0x183A3C3F0`). The reliable lockstep path for multiplayer AI mods is therefore running the **exact same deterministic mod** on every peer.

### 1.3 Related Command & Surrender Entry Points
- **`KingArt.BattleLib.Control.SelectCommandExecutor$$Execute`** (`0x1831A7B00`): dispatches selection commands.
- **`KingArt.BattleLib.Control.Actions.RemovePlayerFromBattleAction$$Execute`** (`0x1831D7D10`): removes a player slot from an active battle.
- **`KingArt.BattleLib.Multiplayer.MultiplayerSystem$$HasSurrendered`** (`0x1830FE480`): checks surrender state per `TeamId`.

---

## 2. Lobbies & `BattleParticipantSystem`

### 2.1 Lobby-to-Battle Setup Flow
In multiplayer lobbies, slot assignment and AI population pass through:
- **`Assets.Code.GameSetupService$$OnAddAIMessage`** (`0x180CF9C20`) and **`AddMultiplayerAiAsync`** (`0x180CFA2E0`), which forward lobby AI requests through **`KingArt.KaosClient.Public.Clients.LobbyClient$$AddAi`** (`0x1839C7270`).
- **`Assets.Code.GameSetupService$$GetStartingPositionLetter`** (`0x180CFC470`) and **`Assets.Code.GameSetup.GameSetupConfig$$AssignAutoSlotsRandomly`** (`0x1806E0760`), which map lobby slots to starting positions (randomizing auto slots before launch).
- **`Code.GameSetup.Multiplayer.MultiplayerGameSetupUtil$$SetupBattleSlots`** (`0x180BAFEA0`), which populates `BattleSetup` slots from `PublicLobbyUser[]` and `ScenarioConfig`.
- **`KingArt.Application.ServiceGame$$SetupClientAsync`** (`0x180F641D0`), which initializes the client session before entering battle.

### 2.2 Reading Slot Metadata In-Battle
Once a battle starts, **`KingArt.BattleLib.Factions.BattleParticipantSystem`** (`Battle._battleParticipantSystem`, `+0x50`) is the authoritative source for slot roles, teams, and AI settings:

| Method | Address | Purpose |
|---|---|---|
| `AddControllableEntities` | `0x183168DE0` | Assigns controllable entities to an `Operator` |
| `TryGetBattleSlotAiDifficulty` | `0x183164A10` | Retrieves `AIDifficulty` for a `BattleSlotId` |
| `GetAIType` | `0x183164C10` | Returns the AI type assigned to a slot |
| `HasHumanOperator` | `0x1831652F0` | Whether a `BattleSlotId` has a human operator |
| `IsAlly` | `0x183166B00` | Team alliance check |
| `IsEnemy` | `0x183166D10` | Team hostility check |
| `IsBattleSlotRemoved` | `0x183167AF0` | Whether a slot has already been eliminated or removed |

Mods that support arbitrary lobby layouts (1v1, 2v2, 3v3, uneven teams) should query `BattleParticipantSystem` for active slots and team relationships instead of hard-coding slots 1 and 2.

---

## 3. Team Elimination (`AllHQsRequireDestruction`: SP vs MP)

- **`KingArt.BattleLib.BattlePlan.SkirmishScriptingOutcome$$EvaluateStructures`** (`0x183416E00`): one outcome instance exists per team. Before its first evaluation, it reads **`AllHQsRequireDestruction`** (`+0x50` on `ScenarioModifiersConfig`) once from **slot 1**.
- **Map defaults vary.** In shipped 4-player maps, `Iceland_RuinedForest_mp_4p_01` defaults `AllHQsRequireDestruction` to `true`, whereas `Iceland_FrozenTombs_mp_4p_01` defaults it to `false` (meaning the first lost HQ eliminates the team unless the host or mod overrides it).
- **Single-player vs multiplayer divergence:**
  - In **multiplayer** (`Battle._isMultiplayerGame` at `+0x2DD`, `Battle.get_IsMultiplayerGame` is `true`), `AllHQsRequireDestruction = true` eliminates each slot individually when its last HQ falls, and the team loses only when its last slot is out.
  - In **single-player** (`!_isMultiplayerGame`), `EvaluateStructures` checks `HasHumanOperator` (`0x1831652F0`) and eliminates the **entire team** as soon as a human-operated slot loses its HQ, even when `AllHQsRequireDestruction` is `true`.

Local multi-slot simulations that mimic multiplayer behavior must therefore account for this branch (otherwise a single human slot falling ends the match for allied slots too).

---

## 4. Match Results & Profile Safety (`GameResultService`)

**`Assets.Code.Gameplay.GameResultService`** runs the post-match pipeline:
1. **`OnUpdate`** (`0x180775160`) polls **`IsGameFinished`** (`0x180775520`).
2. When finished, it calls **`HandleGameFinished`** (`0x1807757B0`), which triggers:
   - **`UpdateStatistics`** (`0x180775C70`) — updates local player statistics.
   - **`UpdateAchievements`** (`0x180777880`) — progresses local achievements.
   - **`SubmitGameResult`** (`0x180777B30`) -> **`GameResultClient$$SubmitGameresult`** (`0x1839BD7E0`) — submits results to the backend service.
   - **`ShowMatchResult`** (`0x180778C20`) — displays the Victory/Defeat summary UI.
   - **`NavigateToResult`** (`0x180775980`) — transitions back out of battle to the result/lobby flow.

**Practical rule for mods:**
- Suppressing `OnUpdate` suppresses the Victory/Defeat screen and normal lobby return.
- Suppressing only `UpdateStatistics` and `UpdateAchievements` keeps player profiles and achievements clean while leaving the post-match screen and navigation working normally.
- For automated tests, block `SubmitGameResult` too, as a precaution. It returns a `Task`, so return a completed one instead of `null`. In an offline skirmish ended by surrender, the game went to write statistics and achievements but did not call it.

---

## 5. Deterministic Multi-Match Modding Rules

- **Install hooks before entering a match.** Apply Harmony patches during plugin initialization (or before `Battle$$ComputeTick` begins), not dynamically mid-match, so every peer executes the exact same patch set from tick 0.
- **Scope mutable state per battle.** Store caches and counters per `BattleSlotId` / match and clear them whenever `Battle.Instance` changes, so consecutive matches in the same game process remain deterministic.
- **Stay inside simulation inputs.** Never read wall-clock time (`UnityEngine.Time`, `System.DateTime`), unseeded RNG (`System.Random`, `UnityEngine.Random`), or issue `BattleLib` orders from main/UI threads. See [Lockstep & Determinism Rules](../mod-designs/ai.md#lockstep--determinism-rules).
- **Watch static AI caches.** `FastSafePathMap$$Setup` (`0x18355B480`) shares static `BaseCost` and `Neighbours` arrays across route maps without checking the owning team; see [Skirmish AI](ai.md#13-spatial--threat-representation-controlgraph--territorycontrolsystem).

---

## Verification Log
- **Addresses and signatures checked against `symbols.tsv` and `dump.cs`** (build `27447005`): `Battle` (`ExecuteTick`, `ComputeTick`, `ComputeChecksum`, `ChecksumSystems`, `_isMultiplayerGame` `+0x2DD`, `_battleParticipantSystem` `+0x50`), `KingArt.BattleLib.BattleView$$NextTick` (`0x1830D9A80`), `AISystem$$Serialize`, `SessionStateVerification` (`Record`, `GetTickStatus`, `TryGetChecksum`), `MessageFactory$$TryParseChecksumPayload`, `Client$$Request`, `GameSession$$Request`, `SelectCommandExecutor$$Execute`, `RemovePlayerFromBattleAction$$Execute`, `MultiplayerSystem$$HasSurrendered`, `GameSetupService`, `GameSetupConfig$$AssignAutoSlotsRandomly`, `MultiplayerGameSetupUtil$$SetupBattleSlots`, `LobbyClient$$AddAi`, `ServiceGame$$SetupClientAsync`, `BattleParticipantSystem` slot/team methods, `SkirmishScriptingOutcome$$EvaluateStructures`, and `GameResultService` methods plus `GameResultClient$$SubmitGameresult`.
- **Map defaults (`Iceland_RuinedForest_mp_4p_01` vs `Iceland_FrozenTombs_mp_4p_01`) and SP/MP `EvaluateStructures` behavior** were observed directly during custom multi-slot skirmish testing on build `27447005`; `dump.cs` alone confirms the `AllHQsRequireDestruction` (`+0x50`) field and `HasHumanOperator` / `_isMultiplayerGame` flags.
- **Blocking the writes** was tried in one offline skirmish ended by surrender: one call each to `UpdateStatistics` and `UpdateAchievements` was blocked, none to `SubmitGameResult` was seen, and the end sequence and result screen still appeared.
- **Not yet tested in a live multi-PC match**: peer-to-peer behavior above reflects code analysis and local multi-slot runs only.
