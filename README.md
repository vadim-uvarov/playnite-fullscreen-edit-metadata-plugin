# Fullscreen Edit Metadata (Playnite extension)

Adds **Edit game metadata...** to Playnite fullscreen mode (game menu → Extensions).
It opens Playnite's desktop "Edit Game Details" dialog, styled with your desktop theme,
so you can download metadata for a game from fullscreen.

Built for Playnite 10.67 (x86, .NET Framework 4.6.2).

## Layout

- `src/FullscreenEditMetadataPlugin.cs`: the plugin. It may reference only Playnite.SDK,
  because Playnite refuses plugins that reference its internal assemblies.
- `src/*.cs` (everything else): `FullscreenEditMetadata.Host.dll`, which uses Playnite's
  internals. The plugin loads it by reflection.
- `bin/`: the built extension (committed, so any commit can be installed as is).

## Build and install

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

Close Playnite before installing (it locks the DLLs), then start it again.
To uninstall, delete `%APPDATA%\Playnite\Extensions\FullscreenEditMetadata`.
