# BetterExceptionWindow


Throws silenced unhandled errors to the user. This helped identification of XML/DLL error without use of debugger

demo: https://www.youtube.com/watch?v=uu9iEFRz3eY&feature=youtu.be


## Ask an AI about an error

The error window's troubleshoot section has two ways to get help from an AI. BEW never sends anything anywhere.

- **Ask an AI about this error**: copies a question with the error's context to the clipboard. Paste it into the
  AI chat of your choice (ChatGPT, Claude, Gemini, ...), optionally with the screenshot.
- **Ask an AI agent on your machine**: saves a folder with the full report and instructions for the agent
  (`AGENTS.md` / `CLAUDE.md`) in `Documents\Mount and Blade II Bannerlord\BEW\ai`, and copies a request to paste
  into your agent (Claude Code, Zed, Cursor, ...).

The instructions tell the agent to only read the game, mod and save folders, but that rule only holds as long
as the agent follows it, and mod files or logs could contain text meant to mislead it. Run your agent in a mode
that asks for your permission before it edits files or runs commands, and read what it wants to do before you
allow it.


## Build / install / publish

Requires Visual Studio (MSBuild + "Desktop development with C++"), Bannerlord, and the Harmony + MCM workshop items.
Paths are in `Directory.Build.props` (override via env vars or a local `Directory.Build.user.props`).

```powershell
.\build.ps1                                        # build (Release) + install into the workshop content folder
.\build.ps1 -Task Build                            # build only -> _build\module\BetterExceptionWindow
.\build.ps1 -Task Publish -ChangeNotes "..."       # upload to Steam Workshop item 2875478172 (Steam must be running)
.\build.ps1 -Task All -ChangeNotes "..." -Yes      # build + install + publish, no prompt
```


## Credits

- Icons: [Modern XP icons](https://iconarchive.com/show/modern-xp-icons-by-dtafalonso.html) by Dtaf Alonso.
- Russian localisation: sweddd (Nexus Mods).
- Turkish localisation: Mattdown (Nexus Mods).
- Crash solutions in `solutions.json` partly based on the [BannerlordModding.LT crash list](https://docs.bannerlordmodding.lt/modding/crashes).
