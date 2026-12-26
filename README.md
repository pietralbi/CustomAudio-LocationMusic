# CustomAudio, now with locations music

This is a fork of the original [CustomAudio](https://www.nexusmods.com/valheim/mods/90) mod by aedenthorn.
It allows the substitution of location music, which was previously not implemented (as location music was added in a later game update).

## Important change from the original CustomAudio
The mod first loads audio tracks found in the `BepInEx/plugins/CustomAudio` folder (as in the original mod).  
Afterwards it looks for the folder `CustomAudio` in any of the `BepInEx/plugins/<modauthor>-<modname>/` folders, and loads it.   
Packages are read in ordinal path order after the root folder. The last matching file or playlist wins. A playlist folder containing only a .txt file links to the playlist named by that filename.

In this way, CustomAudio is fully compatible with r2modman's package structure, and no action from the user (such as copying the `CustomAudio` folder to the `plugins/` folder) is required.

## How to change location music

Each location uses a single track. Place a replacement audio file in `CustomAudio/Music` with the same base filename as the original clip.

As of 0.218.19, these are the names of the location music tracks:

Ashland - Fortress  
Ashlands - Ruins 1  
Ashlands - Ruins 2  
Ashlands - Ruins 3  
Black Forest - Greydwarf Camp  
Black Forest - Haldor  
Black Forest - Smouldering Tomb  
LocationReveal  
Meadows - Hildir  
Meadows - Village & Farm  
Mistlands - Dvergr Excavation Site  
Mistlands - Dvergr Tower  
Mountain Cave Sanctum  
Mountains - Abandoned cottages  
Mountains - Howling cavern  
Plains - Fuling Camp  
Plains - Sealed Tower  
Plains - Stone Henges  

LocationReveal is the burial chamber discover track in the black forest. All other names are self explanatory.

For everything else, refer to the original CustomAudio readme.  
For an example, check out my [Elderscrollian themed soundtrack](https://thunderstore.io/c/valheim/p/aruberuto/Elderscrollian_themed_soundtrack/) package.

## Building for Valheim 1.0.32

Use Visual Studio with the .NET desktop workload. Install BepInEx 5 and publicize the Valheim, utils and guiutils assemblies in valheim_Data/Managed/publicized_assemblies. Restore NuGet packages and build the solution in Release. Pass GamePath and BepInExPath as MSBuild properties if the default Steam and r2modman paths differ. Copy the resulting plugin DLL into BepInEx/plugins.

## Loading options

Edit the General section of BepInEx/config/aedenthorn.CustomAudio.cfg and restart Valheim.

- LocationVol defaults to 1.0, preserving the original location volume. Existing settings are retained. If your config still has the old default of 5.0, set it to 1.0 to remove the boost.
- StreamMusic defaults to true. Turning it off decodes tracks into memory and can substantially increase startup time and memory use.
- AsyncLoading defaults to false. Set it to true to try the experimental loader. It prioritizes menu music and uses up to four concurrent requests. If a replacement is still loading, the game can play its original clip until a safe transition. Set AsyncLoading back to false to restore synchronous loading.

The BepInEx log reports catalog and initialization times, request counts and failures, and the first observed custom music playback. For a visible log window, enable Logging.Console in the active profile's BepInEx.cfg.

### Valheim 1.0.32 test results

Five warm launches per build used the same local 71-track, 240 MiB soundtrack. Median plugin initialization fell from 0.53 to 0.09 seconds. The game's fast-load completion marker moved from 11.37 to 11.13 seconds. This marker is a proxy for startup, not a measure of menu responsiveness. Median sampled peak working set was 2,604 MiB on the release and 2,610 MiB on the experimental build.

All 71 requests succeeded on each experimental run. Advancing custom playback was observed in three of five runs within the test window. The other two runs had no playback confirmation. The synchronous default remains in place pending in-world playback checks.
