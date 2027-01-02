> **This page has moved.** The current version is in dow-STC: [notes/game/bepinex-and-il2cpp.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/notes/game/bepinex-and-il2cpp.md). This copy is no longer updated.

# Dawn of War IV — BepInEx, IL2CPP & Runtime Modding Traps

*How Doorstop, BepInEx 6, Cpp2IL and Il2CppInterop boot, patch and fail on Unity 6000.3.*

## TL;DR

- **Proton uses the Windows Doorstop proxy, not `run.sh`.** Put `winhttp.dll` beside `DawnOfWar4.exe` and set `WINEDLLOVERRIDES="winhttp=n,b"`. Avoid `dxgi.dll` under Proton (collides with DXVK/VKD3D-Proton), and keep `redirect_output_log = false` in headless runs so it does not overwrite `-logFile`.
- **Shared frameworks must be `[BepInPlugin]`s.** BepInEx 6 loads all plugins into one shared context: duplicate plugin GUIDs resolve by highest SemVer, but duplicate *non-plugin* DLLs resolve by simple name in OS directory order (non-alphabetical on ext4/Proton). Also, `[BepInDependency(guid, "1.2.0")]` is an **exact** match in v6 — use `">=1.2.0"` or `"^1.2.0"`.
- **Keep `[Logging] UnityLogListening = false`.** If Unity strips `Application` log-callback members, `SetupUnityLogging()` throws before `Instance.Execute()` and aborts the entire IL2CPP chainloader.
- **Unity `6000.3.23f1` uses IL2CPP metadata v39.** `LibCpp2IL` recovers native RVAs and field offsets, not IL bodies or inlined/stripped methods, and `BepInEx/interop/assembly-hash.txt` does **not** hash `global-metadata.dat`.
- **HarmonyX patches native RVAs, with sharp IL2CPP edges.** Short methods (`<14` bytes), MSVC `/OPT:ICF` folded methods, `<=8`-byte non-blittable structs, and shared reference-type generics (`__Canon`) can crash or hook unintended callers.
- **Mutating a struct-with-strings in an IL2CPP `List<T>` silently drops the edit.** `list[i]` returns a fresh boxed copy (`Il2CppSystem.ValueType` is a C# class); write back `list[i] = s`, and watch for missing GC write barriers on struct-with-reference copies.

---

## 1. Boot & Injection (`UnityDoorstop` v4.6.0)

*Reference: `NeighTools/UnityDoorstop` v4.6.0 (`1c3ece1f`).*

### 1.1 Proxy Chain & IL2CPP CoreCLR Bootstrap
- **Proxy DLL (`src/windows/proxy/proxy.h`, `proxylist.txt`):** Packaged as `winhttp.dll`, exporting symbols for `winhttp.dll`, `version.dll`, and `dxgi.dll` (PR `#103`). `load_proxy()` inspects its own filename, tries `<name>_alt.dll` in the game folder first (proxy chaining), then falls back to `System32\<name>.dll`.
- **IAT hooks & `il2cpp_init` (`src/windows/entrypoint.c`, `src/bootstrap.c`):** `DllEntry` forces CWD to the exe directory and IAT-hooks `kernel32.dll` imports in `UnityPlayer.dll` (`GetProcAddress`, `CloseHandle`, `GetCommandLineW/A`, `CreateFileW/A`). When Unity resolves `il2cpp_init`, Doorstop runs the real `il2cpp_init(domain_name)` first, then loads `coreclr.dll` (sibling `clrjit.dll`/`clrgc.dll` required), initializes `"Doorstop Domain"` with `APP_PATHS=<corlib_dir>;<target_assembly_dir>`, and invokes `Doorstop.Entrypoint.Start()`.

### 1.2 Config Precedence, CLI & Environment Variables
- **Precedence (`src/windows/config.c`):** built-in defaults (`enabled=false`) → `doorstop_config.ini` (in exe dir; `enabled` defaults `true` only if the INI exists) → CLI flags → `DOORSTOP_DISABLE` env var.
- **INI keys:** `[General]` `enabled`, `target_assembly`, `redirect_output_log`, `boot_config_override`, `ignore_disable_switch`; `[Il2Cpp]` `coreclr_path`, `corlib_dir`.
- **Windows CLI overrides (case-insensitive, space-separated):** `--doorstop-enabled`, `--doorstop-redirect-output-log`, `--doorstop-target-assembly`, `--doorstop-boot-config-override`, `--doorstop-clr-corlib-dir`, `--doorstop-clr-runtime-coreclr-path`. (`README.md` has the two `--doorstop-clr-*` descriptions swapped, but `config.c` maps them correctly; `ignore_disable_switch` has no Windows CLI flag.)
- **Environment variables:** Any non-empty `DOORSTOP_DISABLE` disables Doorstop unless `ignore_disable_switch = true`. `inject()` sets `DOORSTOP_DISABLE=TRUE` to stop child processes from re-injecting and exports `DOORSTOP_INITIALIZED`, `DOORSTOP_INVOKE_DLL_PATH`, `DOORSTOP_MANAGED_FOLDER_DIR`, `DOORSTOP_PROCESS_PATH`, and `DOORSTOP_DLL_SEARCH_DIRS` for BepInEx.

### 1.3 Linux / Proton & Headless (`test-bench`) Specifics
- **Proton uses Windows Doorstop:** `assets/nix/run.sh` (`LD_PRELOAD=libdoorstop.so`) explicitly aborts on `*PE32*` executables. For DoW IV under Proton, use Windows `winhttp.dll` + `doorstop_config.ini` with `WINEDLLOVERRIDES="winhttp=n,b" %command%`. Avoid `dxgi.dll` under Proton (collides with DXVK/VKD3D-Proton); `version.dll` (`version=n,b`) is the safe fallback.
- **Steam relaunch leak (`ignore_disable_switch`, PR `#109` / `97792e8a`):** Steam/self-restarts can leak `DOORSTOP_DISABLE` and `DOORSTOP_INITIALIZED` into the relaunched process. Setting `ignore_disable_switch = true` clears both in `DllEntry` and fixes skipped injection on relaunch.
- **Headless (`-batchmode -nographics`):** `il2cpp_init` still runs normally, and `close_handle_hook` prevents Unity from closing `STD_OUTPUT_HANDLE` (keeping redirected stdout pipes alive). Keep `redirect_output_log = false` (or `--doorstop-redirect-output-log false`): `redirect_output_log = true` appends `-logFile "<app_dir>\output_log.txt"` even if `-logFile` is already on the command line. Pass `--doorstop-enabled false` for clean vanilla A/B runs without moving files.

### 1.4 Clean Disable, Silent Release Builds & Pre-`LogOutput.log` Checklist
- **Clean disable:** Renaming `winhttp.dll` → `winhttp.dll.off` makes Windows/Wine load `System32\winhttp.dll` directly; zero Doorstop/CoreCLR code runs while `BepInEx/` and configs stay intact.
- **Silent release builds (`xmake.lua`, `src/util/logging.h`):** Release `winhttp.dll` compiles out all `LOG()`/`ASSERT*()` macros (`VERBOSE` is debug-only). Missing `doorstop_config.ini`, bad `coreclr_path`/`corlib_dir`, missing `clrjit.dll`, arch mismatch, or `coreclr_initialize` failures all fail silently with no log. Swap in a `VERBOSE` debug `winhttp.dll` to get `doorstop_<tick>.log`.
- **AV / UAC:** Unsigned `-nodefaultlib` DLLs with `kernel32.dll` IAT hooks trigger frequent antivirus quarantine; read-only `Program Files` folders silently drop preloader logs.
- **Troubleshooting before `BepInEx/LogOutput.log` exists:**
  1. Confirm x64 `winhttp.dll` sits beside `DawnOfWar4.exe` (not quarantined, not `.off`) and `.doorstop_version` is `4.6.0`.
  2. On Proton, verify `WINEDLLOVERRIDES="winhttp=n,b"`; run with `WINEDEBUG=+loaddll` (or `PROTON_LOG=1`) and grep `winhttp` and `coreclr`.
  3. Confirm `doorstop_config.ini` has `enabled = true` and valid `target_assembly`, `coreclr_path`, and `corlib_dir`.
  4. Set `ignore_disable_switch = true` if Steam relaunches the exe.
  5. Check `BepInEx/preloader_<timestamp>.log`; if absent, temporarily test with a `VERBOSE` Doorstop build.

---

## 2. Chainloader, Versioning & Bundled DLLs (`BepInEx` 6 IL2CPP)

*Reference: `BepInEx/BepInEx` `master` (`dbc82f05b8` → `54792c7c50`).*

### 2.1 Discovery, Version Precedence & Bundled Dependencies
- **Subfolder discovery & cache (`TypeLoader.FindPluginTypes`):** Recursively scans `BepInEx/plugins/**/*.dll` with Mono.Cecil without loading assemblies into the CLR, caching metadata + MD5 hashes to `BepInEx/cache/chainloader_typeloader.dat` (`[Caching] EnableAssemblyCache = true`).
- **Duplicate GUIDs (`BaseChainloader.ModifyLoadOrder`):** Groups by `Metadata.GUID`, sorts descending by SemVer, loads the highest version passing `[BepInProcess]`, and skips older copies.
- **`[BepInDependency]` v6 breaking change (`Contract/Attributes.cs`):** `[BepInDependency(guid, "1.2.0")]` is an **exact** SemVer match in BepInEx 6 (unlike `>=1.2.0` in v5) and is always treated as `HardDependency`. Use `">=1.2.0"` or `"^1.2.0"` for ranges. Both `HardDependency` and `SoftDependency` control topological load order (alphabetical tie-break; cycles throw).
- **Single shared context & non-plugin DLL trap (`UnityPreloaderRunner.LocalResolve`):** Plugins load via `Assembly.LoadFrom` into one shared `AppDomain`/ALC. Non-plugin dependency resolution matches **simple assembly name only** (ignoring version), returning the first already-loaded assembly or the first `<Name>.dll` found scanning `BepInEx/core` → `BepInEx/patchers` → `BepInEx/plugins` (recursive). Directory order on ext4/Proton is non-alphabetical (unlike NTFS), so two mods bundling different versions of a non-plugin DLL can resolve unpredictably. **Rule:** ship shared frameworks as a `[BepInPlugin]` (so GUID highest-version-wins applies), and ILRepack or internalize private dependencies.

### 2.2 IL2CPP Boot, Unity Base Libs & Interop Cache
- **Boot sequence (`DoorstopEntrypoint` → `Preloader.Run` → `IL2CPPChainloader`):** Detects Unity version from `globalgamemanagers`/`data.unity3d` (`UnityInfo`, not `Application.unityVersion`), runs `Il2CppInteropManager.Initialize()`, executes `BepInEx/patchers`, then detours `il2cpp_runtime_invoke` until `Internal_ActiveSceneChanged`. Once hit, it unhooks, runs `SetupUnityLogging()`, preloads `BepInEx/interop/*.dll` in parallel, and invokes `BasePlugin.Load()`.
- **Unity base libs (`UnityBaseLibrariesSource`):** Downloads `https://unity.bepinex.dev/libraries/6000.3.23.zip` on first launch. If `6000.3.23.zip` already exists in `BepInEx/unity-libs/`, it extracts locally without network access (useful for offline/airgapped setups).
- **Interop cache invalidation (`BepInEx/interop/assembly-hash.txt`):** `ComputeHash()` MD5-hashes `GameAssembly.dll`, `unity-libs/*.dll`, `DeobfuscationMap.csv.gz` (if present), `Il2CppInterop.Generator` version, and `Cpp2IL.Core` version. **`global-metadata.dat` is not hashed** — normal patches rebuild `GameAssembly.dll` and trigger regeneration (`UpdateInteropAssemblies = true`), but metadata-only changes require deleting `assembly-hash.txt` manually.
- **Export thunk following (PR `#1387`, `5b766a3b7f`):** On Unity 6000.3, `GameAssembly.dll`'s `il2cpp_runtime_invoke` export can be a `jmp rel32` (`0xE9`) or `jmp [rip+disp]` (`0xFF 0x25`) thunk with `int3` padding that crashes Dobby; `INativeDetour` now follows up to 8 export thunk hops before detouring. (PR `#1424` also appends stack traces to `LogType.Error`/`Exception` in `IL2CPPUnityLogSource`.)
- **`UnityLogListening = false`:** `SetupUnityLogging()` runs inside `OnInvokeMethod`'s `try` block *before* `Instance.Execute()`. If Unity stripping removes `Application.s_LogCallbackHandler`/`CallLogCallback`, the exception aborts the entire IL2CPP chainloader (zero plugins load). The DoW4 pack disables it in `BepInEx/config/BepInEx.cfg`.

### 2.3 Key `BepInEx.cfg` Settings for DoW IV & Headless Runs
| Key | Setting | Why |
|---|---|---|
| `[Logging] UnityLogListening` | `false` | Prevents stripped `Application` log callbacks from aborting chainloader |
| `[Logging.Console] Enabled` | `false` (or `--enable-console false`) | Avoids stray Wine/Windows console windows in headless/test-bench runs |
| `[IL2CPP] ScanMethodRefs` | `false` | Faster interop generation when xref scanning is unnecessary |
| `[IL2CPP] DumpDummyAssemblies` | `true` (debug only) | Writes Cpp2IL dummy DLLs to `BepInEx/dummy/` |
| `[Logging.Disk] InstantFlushing` | `true` (debug only) | Preserves final log lines before hard native crashes |
| `[Harmony.Logger] LogChannels` | `Warn, Error, Info` (or `All`) | Diagnoses failed detours and ambiguous matches |
| `[Detours] DetourProviderType` | `Funchook` (fallback) | Alternative backend if Dobby fails on a specific prologue |
| `[Caching] EnableAssemblyCache` | `false` (debug only) | Bypasses stale `chainloader_typeloader.dat` |

---

## 3. Metadata & Interop Generation (`Cpp2IL` / `LibCpp2IL`)

*Reference: `SamboyCoding/Cpp2IL` (`558ddd9864` → `ci.1772` `e57e5d5f1c` → `development` `5dceb92991`).*

### 3.1 IL2CPP Metadata Versions on Unity 6000.3
- **Unity `6000.3.23f1` uses metadata v39** (`LibCpp2IL/Metadata/Il2CppMetadata.cs`):
  - **v35 (`6000.3.0a2`):** drops `ElementTypeIndex` on `Il2CppTypeDefinition` (enums store their underlying primitive in `ParentIndex`; `libil2cpp` sets `System.Enum` at runtime) and drops string literal lengths.
  - **v38 (`6000.3.0a5`):** adds `moduleToken`, replaces header offset/size pairs with section headers, and introduces variable-width (8/16/32-bit) indices for `TypeDefinition`, `GenericContainer`, and `Il2CppType`.
  - **v39 (`6000.3.0b1`+):** makes `ParameterIndex` variable-width.
  - **Future engine bumps (`6000.5–6000.7`, v104–v112):** further variable-width indices, `Il2CppMetadataRegistration` layout changes (`v106.1`/`v107`), moving `methodSpecs`/`genericMethodTable`/`rgctx` into `global-metadata.dat` (`v108`), and dropping stored member tokens (`v112`).

### 3.2 What `LibCpp2IL` Recovers vs. Drops
BepInEx runs `LibCpp2IL` with **only** `AttributeInjectorProcessingLayer` (stub bodies, no IL/ISIL decompilation) to feed `Il2CppInteropGenerator`.
- **Recovered:** assemblies, types, inheritance/interfaces, vtables, fields + native byte offsets (`FieldOffsetAttribute`), methods/params/tokens + native RVAs/lengths (`AddressAttribute`), generic containers and concrete instantiations (`methodSpecs`/`genericMethodTable`), v29+ custom attributes, default values, string literals, and struct sizes/packing.
- **Unrecoverable:** original managed IL bodies, stripped types/methods, inlined C++ methods (no standalone RVA), local variable names, and uninstantiated generic methods.
- **Impact on `dump.cs`, Ghidra & Harmony:** `AddressAttribute` RVAs map directly into `GameAssembly.dll`, but MSVC COMDAT folding (`/OPT:ICF`) collapses identical native method bodies onto one RVA (patching one hooks all aliases), inlined helpers miss inlined call sites, and stripped/uninstantiated generics have no native target to detour.

### 3.3 `ci.1772` vs. Post-Dec-2026 Upstream Fixes & Diagnostics
- BepInEx `master` (`54792c7c50`, 2026-12-18) bumped `Cpp2IL.Core` to `2022.1.0-development.1772` (commit `e57e5d5f1c`, 2026-11-28), which **predates** three critical 2026-12-20 fixes on `development`:
  - **`26f58a89e2`:** Replaces the hard `< 0xC_0000` (786,432) cap on `methodSpecsCount` in `BinarySearcher.FindMetadataRegistrationPost24_5()` with a `binary.Reader.Length` bounds check. DoW IV has ~870k generic method specs and **fails metadata registration without this fix (or the DoW4 pack patch)**.
  - **`6a34c3cfe5`:** Handles stripped properties with neither getter nor setter (`RawPropertyType == null`) without crashing dummy generation.
  - **`aa09dc95ed` (PR `#637`):** Moves the v35+ enum `System.Enum` base-type fix into `TypeAnalysisContext.DefaultBaseType` so all analysis passes see accurate enum inheritance.
- **Diagnosing failures:** Inspect `[Cpp2IL]`/`[InteropManager]` in `BepInEx/LogOutput.log`, enable `DumpDummyAssemblies = true`, and delete `BepInEx/interop/assembly-hash.txt` to force regeneration. `MetadataRegistration not found (0x0)` on a large Unity 6 binary points first to the `0xC_0000` `methodSpecsCount` cap; `Could not resolve property type` points to `6a34c3cfe5`; `Magic number mismatch` points to encrypted metadata or an unsupported metadata version.

---

## 4. Patching, Marshalling & Class Injection (`Il2CppInterop`)

*Reference: `BepInEx/Il2CppInterop` (`v1.5.3` `dbda1cb353` → `v1.6.0` `d4535df084` → `master` `0d422e3339`).*

### 4.1 Unity 6000.3 Hook Fixes (`v1.5.3` → `v1.6.0` → `master`)
- **`#267` (`81a6f78c8b`, in `v1.6.0`):** Unity 6000.x `GameAssembly.dll` maps `PAGE_NOACCESS`/guard pages; linear signature scans threw fatal `AccessViolationException`. Fixed via `VirtualQuery` + temporary `PAGE_EXECUTE_READWRITE`.
- **`#291` (`f9d77c6569`, in `v1.6.0`):** On Unity 6000.3 (v39), `Field::GetDefaultFieldValue` is inlined into `Field::StaticGetValue`, causing the old xref fallback to hook `BlobReader` and crash with `Fatal error. Internal CLR error. (0x80131506)` right after `Chainloader startup complete`. Fixed with a Unity 6000.3 x64 signature and 2-target `targets[0]` rule.
- **`#266` & `#297` (in `v1.6.0`):** Fixes duplicate unstripped types (`Pass79UnstripTypes`) and upgrades to AsmResolver `6.0.1`.
- **`#301` (`06f1b3efdc`, post-`v1.6.0` on `master`):** Fixes an infinite loop in `MetadataCache_GetTypeInfoFromTypeDefinitionIndex_Hook` introduced by `#296` (breaks on self-referential jump targets and moves the relay loop inside `IsMetadataV29OrHigher`).

### 4.2 HarmonyX & Native Detour Pitfalls
`Il2CppDetourMethodPatcher` detours `originalNativeMethodInfo.MethodPointer` via Dobby/MonoMod and wraps it in a `Cdecl` trampoline (calling a patched IL2CPP method from managed code incurs **3 interop transitions**).
- **Short methods (`<14` bytes):** Methods shorter than an x64 absolute jump stub (or containing short relative jumps inside the overwritten prologue) crash or corrupt adjacent code when detoured. Inspect disassembly before patching.
- **MSVC `/OPT:ICF` (Identical Code Folding):** Trivial getters and identical methods share one native `MethodPointer` (over 100k folded methods in DoW IV). Patching one silently hooks every alias; patching two folded methods collides. Hook once and dispatch on instance type.
- **Value-type / struct ABI traps (`Il2CppDetourMethodPatcher.cs`):**
  - On Win64 x64, 1/2/4/8-byte structs pass/return **by value in registers**, not by pointer. `Il2CppDetourMethodPatcher` misclassifies 2-byte non-blittable struct returns as needing a hidden return buffer, returns a boxed pointer for `<=8`-byte non-blittable struct returns, passes `<=8`-byte non-blittable struct params directly to `il2cpp_value_box` as if they were pointers (crash/corruption), and leaves `ref`/`out` non-blittable structs unhandled.
  - Patching generated field-accessor properties throws; unstripped methods without `NativeMethodInfoPtr` silently patch managed IL only (never triggered from native callers).
- **Shared generics (`__Canon`):** Open generics cannot be patched. Multiple closed reference-type instantiations (`Method<Foo>`, `Method<Bar>`) share one native `MethodPointer`, distinguished only by the trailing `Il2CppMethodInfo*` (which HarmonyX does not expose). Patching `Method<Foo>` hooks all shared instantiations.
- **When to use `INativeDetour` directly:** Hot per-tick paths, methods with `<=8`-byte or `ref`/`out` non-blittable structs, or shared generics where you must inspect `Il2CppMethodInfo*`.

### 4.3 Managed-to-IL2CPP Struct, List & Pool Traps
- **Blittable vs. non-blittable structs (`Pass11ComputeTypeSpecifics.cs`):** Any struct containing a `string`, `object`, array, or ref field is generated as a C# **class** (`Il2CppSystem.ValueType : Il2CppObjectBase`), allocated boxed via `il2cpp_object_new`.
- **Why mutating structs-with-strings in `List<T>` / `Il2CppReferenceArray<T>` fails:**
  1. **Silent lost writes:** `List<T>._items` stores structs inline in IL2CPP memory. Reading `list[i]` calls `il2cpp_value_box`, returning a **fresh boxed copy** wrapped in a C# class. `list[i].Field = "x"` compiles without warning, mutates the temporary copy, and leaves the list unchanged. You must assign `list[i] = s` back.
  2. **Missing GC write barrier on writeback:** Storing a non-blittable struct into a field or `Il2CppReferenceArray<T>` (`Il2CppReferenceArray.cs:64-73`) executes raw `Unsafe.CopyBlock` from `il2cpp_object_unbox(value)` **without** calling `il2cpp_gc_wbarrier_set_field`. This interacts badly with structs containing managed `string` references inside IL2CPP lists (such as DoW IV's AI `CompositionItem` lists).
- **`Il2CppStructArray<T>.AsSpan()`:** Fast for `unmanaged` structs, but the span pointer is not pinned if the wrapper stops being rooted during GC.
- **`Il2CppObjectBase` & `Il2CppObjectPool`:** Every wrapper holds a strong, non-pinned IL2CPP `GCHandle` freed in its finalizer. `Il2CppObjectPool` caches `IntPtr → WeakReference<Il2CppObjectBase>`; re-wrapping a native pointer as a different type creates a second wrapper/handle. `TryCast<T>()` bypasses the pool. Check `.WasCollected` before touching `.Pointer` on objects owned by IL2CPP.

### 4.4 `ClassInjector` / `RegisterTypeInIl2Cpp` Limits
- **Inheritance & instantiation:** Registered types cannot be generic and must inherit from a non-sealed, non-value-type IL2CPP class. Never `new` an injected `MonoBehaviour`/`ScriptableObject` (use `AddComponent<T>()` / `CreateInstance<T>()`). Plain `Il2CppSystem.Object` subclasses instantiated from C# need both `T(IntPtr ptr) : base(ptr)` and `T() : base(ClassInjector.DerivedConstructorPointer<T>()) { ClassInjector.DerivedConstructorBody(this); }`.
- **Fields & methods:** Only `Il2CppValueField<T>`, `Il2CppReferenceField<T>`, and `Il2CppStringField` are exposed to IL2CPP (plain C# fields stay managed-only; reference/string field setters omit a GC write barrier). Methods using unsupported managed types (`System.Collections.Generic.List<T>`, `Action`, `object`) are skipped with a warning (suppress with `[HideFromIl2Cpp]`).
- **Interface injection:** Register via `[Il2CppImplements(typeof(I...))]` or `RegisterTypeOptions.Interfaces`. Methods match by name, arity, and genericness only. `obj.Cast<InterfaceType>()` fails on injected types — use `new InterfaceType(obj.Pointer)`.
- **Permanent cross-domain GC cycles:** Managed wrappers hold an IL2CPP `GCHandle`, and injected IL2CPP instances hold a managed `GCHandle` (`InjectedClassData`) freed only on IL2CPP finalization. Storing a reference to an injected object inside an IL2CPP collection owned by that same object creates a permanent leak across both GCs. Injected types also pin their trampoline delegates permanently and cannot be unloaded.

---

## 5. DoW IV BepInEx Pack Patches vs. Upstream Status

The existing DoW IV BepInEx Pack (`6.0.0-be.793`, build `7153`) applies two patch files by ToasterOven0714 on top of `Il2CppInterop @ dbda1cb353` (`v1.5.3`) and `Cpp2IL @ 558ddd9864` (`ci.1452`). Comparing them against upstream (verified 2026-12-30):

| DoW IV Pack Fix | What It Fixes on Build `27447005` (`6000.3.23f1`) | Upstream Status (2026-12-30) | Still Needed on BepInEx `master` (`54792c7c50`)? |
|---|---|---|---|
| `Il2CppInterop`: `Class_GetFieldDefaultValue_Hook.cs` PE `"il2cpp"` section guard + `TargetMethodNotFound` warning fallback | Prevents hooking generated `List<T>.Insert` in `"il2cpp"` section; skips gracefully if unfound | **Addressed differently in `v1.6.0`** (PR `#291` adds Unity 6000.3 signature + 2-target `targets[0]` rule) | Verify `#291` resolves cleanly on DoW IV; keep section guard as defense-in-depth if not |
| `Il2CppInterop`: `MetadataCache_GetTypeInfoFromTypeDefinitionIndex_Hook.cs` `.Distinct()` on `Image::GetType` jump targets | Deduplicates 4 targets `[GetIndex, GetTypeInfo, GetIndex, GetTypeInfo]` so the length-2 rule hooks `GetTypeInfo` instead of `GetIndex` (pointer truncation crash) | **Not directly upstreamed** (`#296` + `#301` fix ELF relay loops, not duplicate Windows jump targets) | **Test before dropping** on `v1.6.0` / `ci.1191`; include `#301` (`06f1b3efdc`) if upgrading past `v1.6.0` |
| `LibCpp2IL`: `BinarySearcher.cs` bump `mrWords[i] < 0xC_0000` → `0x40_0000` | DoW IV's ~870k generic `methodSpecs` exceed `0xC_0000` (786,432), causing `MetadataRegistration` detection to fail | **Fixed on `Cpp2IL` `development`** (`26f58a89e2`, 2026-12-20: validates `methodSpecsCount` against reader bounds), **NOT in `ci.1772`** (`e57e5d5f1c`, 2026-11-28) | **Yes** on BepInEx `master` (`ci.1772`), until BepInEx bumps `Cpp2IL.Core` past `2026-12-20` (`26f58a89e2` + `6a34c3cfe5`) |

---

## Sources & Verification Log

- **Upstream source audits (code-read, 2026-12-30):**
  - `NeighTools/UnityDoorstop` `v4.6.0` (`1c3ece1f`): `src/windows/{entrypoint.c,config.c,proxy/proxy.h}`, `src/bootstrap.c`, `assets/nix/run.sh`, `xmake.lua`, PRs `#103`, `#106`, `#109`.
  - `BepInEx/BepInEx` `master` (`dbc82f05b8` → `54792c7c50`): `BaseChainloader.cs`, `TypeLoader.cs`, `Contract/Attributes.cs`, `Utility.cs`, `UnityPreloadRunner.cs`, `Il2CppInteropManager.cs`, `IL2CPPChainloader.cs`, `INativeDetour.cs`, PRs `#1387`, `#1389`, `#1391`, `#1418`, `#1424`.
  - `SamboyCoding/Cpp2IL` (`558ddd9864` → `ci.1772` `e57e5d5f1c` → `development` `5dceb92991`): `Il2CppMetadata.cs`, `BinarySearcher.cs`, `AttributeInjectorProcessingLayer.cs`, commits `26f58a89e2`, `6a34c3cfe5`, `aa09dc95ed` (`#637`).
  - `BepInEx/Il2CppInterop` (`v1.5.3` `dbda1cb353` → `v1.6.0` `d4535df084` → `master` `0d422e3339`): `Class_GetFieldDefaultValue_Hook.cs`, `MetadataCache_GetTypeInfoFromTypeDefinitionIndex_Hook.cs`, `Il2CppDetourMethodPatcher.cs`, `Il2CppReferenceArray.cs`, `Il2CppObjectBase.cs`, `ClassInjector.cs`, PRs `#259`, `#266`, `#267`, `#290`, `#291`, `#296`, `#297`, `#301`.
- **Observed in Dawn of War IV (build `27447005`, Unity `6000.3.23f1`, Linux/Proton):**
  - `WINEDLLOVERRIDES="winhttp=n,b"`, `UnityLogListening = false`, headless Doorstop + `test-bench` operation, and ToasterOven0714's three pack patches working on build `7153` (`27447005`).
  - **Not yet tested in DoW IV:** upgrading the DoW4 pack to BepInEx `54792c7c50` (`Il2CppInterop 1.6.0-ci.1191` + post-`26f58a89e2` `Cpp2IL`), or running `Funchook` as an alternative detour provider.
