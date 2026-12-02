# Bannerlord error report from Better Exception Window

You are helping someone find out why Mount & Blade II: Bannerlord stopped with an error. Better Exception Window
(BEW), an error-report mod, caught the error and saved this folder on {{TIME}}.

## Files in this folder

- `REPORT.md`: start here. The error, BEW's analysis (module that threw, likely impact, interrupted campaign
  action or event, listeners that were skipped, Harmony patches on the stack, world integrity findings, save
  advice), the mods in load order, the last campaign events and the end of the game log.
- `stack.txt`: every exception in full (message, HResult, Data) and each frame with its IL offset, plus the
  source file and line when the mod ships a PDB. Frames of game methods patched with Harmony name the original method.
- `harmony.txt`: every Harmony patch on the methods in the stack: owner, kind, priority, patch method, module.
- `breadcrumbs.txt`: the last campaign events and actions before the error, newest first.
- `modlist.txt`: the active modules in load order with version and folder.
- `context.json`: BEW's analysis as JSON.
- `screenshot.jpg` (if present): the game screen when the error happened. Look at it when the error involves the
  interface or what was on screen.

## Where things are

- Game folder: `{{GAME_DIR}}` (game assemblies in `{{GAME_BIN}}`)
- Mod folders: see `modlist.txt`
- Saves: `{{SAVES_DIR}}`
- Game logs: `{{LOGS_DIR}}` (this session: `{{RGL_LOG}}`)

## Reading the evidence

- The innermost exception is where the error really happened; its frames go from the throw point outwards.
- `Type.Method_PatchN` is a game method rewritten by Harmony. Code from a transpiler runs inside the game method,
  so an error that seems to come from game code can come from the mod that owns the transpiler (see `harmony.txt`).
- An error inside a campaign event listener stops the remaining listeners of that event ("skipped listeners"):
  their part of the game logic did not happen.
- World integrity findings are possible broken states in the campaign; "in the last campaign events" means the
  object was touched just before the error, so this error probably left it broken.
- Mods' SubModule.xml and XML data can be read in their folders when the cause looks like bad data.

## Rules

- Read only: do not modify, move or delete anything in the game folder, the mod folders, the saves or the logs.
- Write anything you produce (notes, decompiled code) into this folder.
- Do not invent mod names, versions or links. If the evidence is not enough, say so and say what would settle it.

## What to answer

1. The most likely cause and the mod responsible, with the evidence (frames, patches, findings) and how sure you are.
2. What the player should do: update, disable or reorder a mod, or report it to the mod's author (and what to send).
3. Whether it is safe to keep playing or to save (see the save advice and the integrity findings in `REPORT.md`).
