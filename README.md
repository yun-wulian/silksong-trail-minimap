# Silksong Trail Minimap

A BepInEx 5 mod for Hollow Knight: Silksong that shows a gameplay minimap without requiring the compass. It uses the game's map art and shows recent movement as an outlined line with direction arrows. The route also appears on the quick map and inventory map.

The minimap follows the gameplay HUD and hides during shops and other menus. The BepInEx config controls its size, opacity, zoom, and trail lifetime.

## Build and install

Set `SILKSONG_GAME_ROOT` to your game installation with BepInEx 5 installed, then run `dotnet build -c Release` from this repository. Copy `bin/Release/netstandard2.1/SilksongTrailMinimap.dll` into the game's `BepInEx/plugins` directory.
