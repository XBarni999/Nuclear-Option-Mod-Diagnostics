# Mod Diagnostics for Nuclear Option

Mod Diagnostics is a standalone BepInEx 5 plugin for Nuclear Option 0.34.6. It groups repeated errors and measures time spent in monitored mod code during slow frames.

## Install

1. Close Nuclear Option.
2. Download the ZIP from [Releases](https://github.com/XBarni999/Nuclear-Option-Mod-Diagnostics/releases/latest) and extract it into your game directory. You can also copy the standalone `ModDiagnostics.dll` to `BepInEx/plugins`.
3. Start the game and press **F8** to open the window. Press **F9** to start a 15-second recording.

## Screenshots

### Worst frame

The FPS tab breaks down the measured mod time on a selected frame.

![Worst frame showing measured time by mod](screenshots/worst-frame.png)

### Errors

The Errors tab groups log entries and shows the strength of the attribution evidence.

![Error list with performance warnings and attribution labels](screenshots/error-list.png)

## Measure a stutter

1. Load a mission and press **F9**, or choose **Record 15 s** from the **FPS** tab. The window closes while the plugin prepares timing hooks and records.
2. Play through the stutter and open the window again with **F8**. **Worst frames** starts with the longest interval. It shows how much of that frame was spent in monitored mod code and how much was outside the hooks.
3. Use **Overall load** to compare each mod's average milliseconds per frame, peak contribution to one frame, and total time in slow frames. Select a row to see its heaviest measured method. **Copy report** copies both views.

The recorder times main-thread Unity callbacks declared in plugin assemblies and Harmony prefix, postfix and finalizer bodies that can be hooked and observed. Nested timed calls are deducted from their measured parent. Each report includes the number of hooks that actually ran and the number that could not be installed. Preparation and teardown occur outside the recording. The time outside the hooks can include GPU waits, native game work, unmapped callbacks, and inlined code. This prototype has no estimate of its own instrumentation overhead.

The slow-frame threshold defaults to 80 ms. To compare two mod configurations, record the same part of the same mission. The threshold and hotkeys are configurable in `BepInEx/config/ua.ncmod.moddiagnostics.cfg`.

## Inspect errors

The **Errors** tab groups warnings and errors from Unity and BepInEx after the plugin initializes. Use the arrow keys or click an issue to see the evidence. **Copy details** copies its sample to the clipboard, and **Reset errors** clears the session issue list and counters.

### How to read the evidence

- **Top mod frame** means the first relevant stack frame matches a loaded plugin assembly. A deeper plugin frame tells you that the plugin appears farther down the call chain. Either can be passing along an error that originated elsewhere.
- **Reported by** identifies the BepInEx logger's registered plugin. For example, Blueprinter can report a bundle failure caused by another package. An explicitly mentioned bundle name is shown alongside that evidence.
- **Harmony candidates on stack** lists owners of patches registered against methods found in the stack. Several patches can coexist, and a stack alone cannot tell which patch ran or caused the error.
- **Owner unknown** means the available message and stack provide too little evidence to assign a plugin. Slow frames alone also leave the owner unknown.

The window shows a representative stack for BepInEx exception messages that were coalesced by logger, exception type, and message. Pending events and issue history are bounded. If either fills up, the window reports dropped or evicted events.

## Build

Use the .NET SDK with the .NET Framework 4.7.2 targeting pack. Set `GameDir` to a Nuclear Option 0.34.6 installation that has BepInEx 5 installed.

```powershell
dotnet build ModDiagnostics.csproj -c Release -p:GameDir="C:\Games\Nuclear Option"
```

The output is `bin/Release/ModDiagnostics.dll`.
