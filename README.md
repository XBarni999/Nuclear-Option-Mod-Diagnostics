# Mod Diagnostics for Nuclear Option

Mod Diagnostics is a standalone BepInEx 5 plugin for Nuclear Option 0.34.6. It groups repeated errors and measures time spent in monitored mod code during slow frames.

## Install

1. Close Nuclear Option.
2. Download the ZIP from [Releases](https://github.com/XBarni999/Nuclear-Option-Mod-Diagnostics/releases/latest) and extract it into your game directory. You can also copy the standalone `ModDiagnostics.dll` to `BepInEx/plugins`.
3. Start the game and press **F8** to open the window. Press **F9** to start an automatic mod scan.

## Screenshots

These screenshots show the v0.2.0 interface.

### Worst frame

The FPS tab breaks down the measured mod time on a selected frame.

![Worst frame showing measured time by mod](screenshots/worst-frame.png)

### Errors

The Errors tab groups log entries and shows the strength of the attribution evidence.

![Error list with performance warnings and attribution labels](screenshots/error-list.png)

## Measure a stutter

1. Load a mission and press **F9** or choose **Scan all mods**. One scan checks active BepInEx plugins in groups of up to three, recording up to six seconds per group with at most 12 hooks active. Keep playing while the groups cycle. Use **Record frames only** for a lightweight recording without Harmony timing patches.
2. Play through the stutter and wait for the completion notice. Open **F8 → FPS → Worst frames**. The breakdown shows measured mod time, the busiest method for each displayed mod on that frame, and the remaining time outside the hooks.
3. Use **Overall load** to sort by average load or **Slow rise**. Slow rise is a mod's average time on slow frames minus its average time on the other frames in the same recording. It needs both kinds of frames. Select a row to see its busiest method across the full recording. **Copy report** copies both views.

To measure mod code, select one plugin in **Mods** and choose **Profile this plugin**. The recorder installs at most 12 timing hooks, one at a time. It covers selected Unity callbacks by default. The optional `TargetedHarmonyHooks` setting also allows patch bodies registered to the selected plugin. A shared DLL can produce a shared assembly row. Nested timed calls are deducted from their measured parent. The time outside these hooks can include GPU waits, game code and unmeasured mods. The patch phase and teardown occur outside the recording. Pausing stops capture at the last completed frame and makes the report available. Patch cleanup resumes when gameplay resumes.

The scan ranks observed plugins by their peak time on one frame. Groups measure different gameplay moments. Use the ranking to choose what to retest in the same scenario. A mod with no observed eligible callback has no timing evidence in that run.

The recorder excludes intervals affected by loss of window focus and reports their count. It reports median, P95 and P99 frame times. The slow-frame threshold defaults to 80 ms and the recording duration defaults to 15 seconds of measured time. Set the threshold, duration and hotkeys in `BepInEx/config/ua.ncmod.moddiagnostics.cfg`. To compare two mod configurations, record the same part of the same mission.

## Inspect errors

The **Errors** tab groups warnings and errors from Unity and BepInEx after the plugin initializes. Search by mod, message or stack, then select an issue to see its full sample, first and last seen times, and attribution. **Copy details** copies the sample to the clipboard. **Reset errors** clears the session issue list and counters.

The **Mods** tab lists active BepInEx plugins with their version, plugin ID, assembly, DLL path and declared dependencies. Select **Search errors** to find evidence that mentions the selected plugin. Asset-only bundles can appear in error evidence even when they have no BepInEx plugin entry.

### How to read the evidence

- **Top mod frame** means the first relevant stack frame matches a loaded plugin assembly. A deeper plugin frame tells you that the plugin appears farther down the call chain. Either can be passing along an error that originated elsewhere.
- **Reported by** identifies the BepInEx logger's registered plugin. For example, Blueprinter can report a bundle failure caused by another package. An explicitly mentioned bundle name is shown alongside that evidence.
- **Harmony candidates on stack** lists owners of patches registered against methods found in the stack. Several patches can coexist, and a stack alone cannot tell which patch ran or caused the error.
- **Owner unknown** means the available message and stack provide too little evidence to assign a plugin. Slow frames alone also leave the owner unknown.

The window shows a representative stack for BepInEx exception messages that were coalesced by logger, exception type, and message. Pending events and issue history are bounded. If either fills up, the window reports dropped or evicted events.

## Build

```powershell
dotnet build ModDiagnostics.csproj -c Release -p:GameDir="C:\Games\Nuclear Option"
```

The output is `bin/Release/ModDiagnostics.dll`.
