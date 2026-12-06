# Silksong Trail Minimap

A BepInEx 5 mod for Hollow Knight: Silksong that shows a circular, player-centered minimap without requiring the compass. It uses a combined map of all unlocked regions. The trail transitions from dashed copper through aqua to warm white near the latest position. Newer strokes cover older strokes locally at crossings. The route also appears on the quick map and inventory map.

The minimap follows the native health HUD's slide-in and slide-out signal with a circular iris animation. It draws just behind the health masks so menus can cover it. It displays native map icons, placed markers, and icons from CollectionPin when installed. In the BepInEx config, the Minimap section has independent opacity settings from 0 to 1. `Opacity` controls the map and frame (default 0.5), `TrailOpacity` controls the route (default 1), and `PlayerMarkerOpacity` controls the centered player marker (default 1). The config also controls size, zoom, and trail lifetime.

## Performance log

The quick map, inventory detail map and overview capture their visible trail points on the main thread and bake the route texture in the background. The inventory zoom animation fades the detail and overview materials independently, reusing each layer's texture.

During play, `[Diagnostics] PerformanceLogging` (default `true`) writes a `[TrailPerf]` summary to `BepInEx/LogOutput.log` every five seconds. Each summary includes frame intervals, trail point range, HUD redraws and cache hits, native map redraws, and process-wide generation-0 collections. `slowestFrameMs` gives main-thread timings from the same interval as `frameMaxMs`. `stageMaxMs` gives each stage's independent peak. The update, mesh, and drawing timings include their child stages and can overlap. The HUD bakes one route snapshot at a time while the last texture follows the player. `workerCurveMaxMs` and `workerRasterMaxMs` measure HUD background work. `nativeWorkerCurveMaxMs` and `nativeWorkerRasterMaxMs` measure the quick and inventory maps' background work. Texture upload measures CPU time in the Unity API.

## Build and install

Set `SILKSONG_GAME_ROOT` to your game installation with BepInEx 5 installed, then run `dotnet build -c Release` from this repository. Copy `bin/Release/netstandard2.1/SilksongTrailMinimap.dll` into the game's `BepInEx/plugins` directory.
