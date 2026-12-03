# BEW in-game tests

After WarbandDateTime's harness (`D:\Reverse Engineer\WarbandDateTime\docs\TESTING.md`), in VB like the rest of BEW.

```powershell
# build + install BEW, build the test module, one unattended launch, results, clean up
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Invoke-BewTest.ps1
# only some tests, without building
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Invoke-BewTest.ps1 -Tests engine_caches -SkipBuild
# show the plan only
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Invoke-BewTest.ps1 -DryRun
```

Before a run: close Bannerlord, start Steam (Harmony and BEW are workshop modules). The game takes the screen.

**What the script touches:** BEW's install folder (`build.ps1 -Task Install`), `<game>\Modules\BewTests` (created and
removed; a junction there is refused), and `engine_config.txt` (`safely_exited = 1`, backed up and restored). Results
go to `out\test-runs\<yyyyMMdd-HHmmss>\`: `job.txt`, `results.jsonl`, `done.txt` (`PASS`/`FAIL`) and the launch's
`rgl_log`. Exit code 0 = pass, 1 = failures, 2 = incomplete (crash, timeout), 3 = build failure.

**The test module** (`tests/BewTests`, net472) does nothing unless `BEW_TEST_JOB` names a job file. It waits for the main
menu (`OnInitialState`), runs one step per application tick, writes JSON lines (also into rgl_log with the prefix
`[BewTests]`), a done marker, and quits.

| Test | Checks |
|---|---|
| `engine_caches` | At the main menu: every cached `SkinVoiceManager.VoiceType` index (Yell, Victory, Charge, Grunt, Pain, Death, Drown) and two `ActionIndexCache` indices equal what the engine answers now, and are valid. A mod (or BEW) whose Harmony patch makes the JIT run those static constructors before the game data is loaded leaves them wrong for the session. |
| `facegen_voice` | New sandbox campaign, intro video skipped, culture picked, character creation up to the face generator, then the voice button (`IFaceGeneratorHandler.MakeVoice`) 12 times. With broken voice indices the game closes with an access violation: no done marker, the script reports INCOMPLETE. |

## Regressions these tests cover

- **v10.0.0, voice types:** the `Mission.OnTick` finalizer was installed by `PatchAll` in `OnSubModuleLoad`. `Mission.OnTick`
  reads `VoiceType.Drown`; `VoiceType` is beforefieldinit, so JIT-compiling the patched method ran its static constructor
  before `voice_definitions.xml` was loaded. Character creation's voice button crashed the game and war cries were
  silent. Fixed by installing that patch in `OnBeforeInitialModuleScreenSetAsRoot` (`Patches.InstallLatePatches`).
- **v10 development, poses:** the same mechanism through `ActionIndexCache` when the breadcrumb hooks on `Agent` were
  installed in `OnSubModuleLoad` (characters in bind pose).

Rule for new patches: a patch on a game method that touches TaleWorlds statics filled from the engine goes into
`InstallLatePatches`, not into a `HarmonyPatch` attribute class picked up by `PatchAll`.
