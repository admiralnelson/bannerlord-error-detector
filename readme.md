# BetterExceptionWindow


Throws silenced unhandled errors to the user. This helped identification of XML/DLL error without use of debugger

demo: https://www.youtube.com/watch?v=uu9iEFRz3eY&feature=youtu.be


## Build / install / publish

Requires Visual Studio (MSBuild + "Desktop development with C++"), Bannerlord, and the Harmony + MCM workshop items.
Paths are in `Directory.Build.props` (override via env vars or a local `Directory.Build.user.props`).

```powershell
.\build.ps1                                        # build (Release) + install into the workshop content folder
.\build.ps1 -Task Build                            # build only -> _build\module\BetterExceptionWindow
.\build.ps1 -Task Publish -ChangeNotes "..."       # upload to Steam Workshop item 2875478172 (Steam must be running)
.\build.ps1 -Task All -ChangeNotes "..." -Yes      # build + install + publish, no prompt
```
