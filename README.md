# Fullscreen Edit Metadata (Playnite extension)

Adds **Edit game metadata...** to Playnite fullscreen mode (game menu → Extensions).
It opens Playnite's desktop "Edit Game Details" dialog, styled with your desktop theme,
so you can download metadata for a game from fullscreen. It also adds a full-screen viewer for
game screenshots (see below).

Built for Playnite 10.67 (x86, .NET Framework 4.6.2). It uses some of Playnite's internal code,
so a future Playnite version may break it.

## Install

1. Download the `.pext` file from the [latest release](../../releases/latest).
2. Open it with Playnite: double-click it, or, if Windows doesn't know the file type, run
   `"%LOCALAPPDATA%\Playnite\Playnite.FullscreenApp.exe" --installext "<path to the .pext>"`.
3. Confirm the install prompt and let Playnite restart.

The screenshot viewer needs the Screenshot Utilities add-on and a theme that shows its screenshots,
such as [Default + Screenshots](https://github.com/vadim-uvarov/playnite-default-screenshots-fullscreen-theme).

## Controller

The editor and every window it opens (game search, image choice, menus, pickers) work with a gamepad.
An orange outline shows where you are; it hides when you use the mouse.

| Button | Action |
|---|---|
| D-pad / left stick | Move between fields, buttons and list items |
| A | Press a button, tick a checkbox, open a dropdown or picker and choose an item, edit text with the on-screen keyboard. In the game search and image choice dialogs, A picks the item and confirms. |
| B | Close the open dropdown, picker or menu; otherwise cancel the window |
| LB / RB | Previous / next tab |
| LT / RT | Scroll a page up / down |
| Right stick | Scroll |
| X | Download Metadata... |
| Y | Edit the search text (game search dialogs) |
| Start | Save / OK |
| Back | Cancel |

A and B follow Playnite's confirm/cancel setting. Dialogs that belong to fullscreen Playnite itself
(on-screen keyboard, "save changes?" prompt) use fullscreen's own controller handling.

How it works: fullscreen Playnite raises every controller press as a WPF key event with `Key.None`
(which desktop controls ignore) and also sends fake arrow-key messages for directions. In the editor's
windows, `ControllerNavigator` swallows the fake arrow keys (they'd change dropdown values) and turns
the controller events into focus movement and actions.

## Full-screen screenshots

In game details, press **A** on a screenshot thumbnail (Screenshot Utilities strip) to view it full screen.

| Input | Action |
|---|---|
| D-pad / left stick Left/Right, LB/RB, LT/RT | Previous / next screenshot (wraps around) |
| A, B, Back | Close; the strip stays on the screenshot you were viewing |
| Keyboard | Left/Right, Page Up/Down, Home/End; Esc or Enter closes |
| Mouse | Double-click a thumbnail to open; wheel switches; click the left/right edge to switch, elsewhere to close |

Any list item whose data has a `DisplayPath` property counts as a thumbnail, so it works with any
theme that shows Screenshot Utilities' screenshots. Neighbouring screenshots are preloaded in the background.

## Testing

`build.ps1 -Dev` builds a test version with `DevInput`: it accepts simulated controller buttons
(`A`, `DPadDown`, ..., `state`) on the local named pipe `FullscreenEditMetadata.Dev` from startup,
and feeds them through Playnite's own controller code. Don't ship the `-Dev` build.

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
To uninstall, delete `%APPDATA%\Playnite\Extensions\FullscreenEditMetadata_4f3c2a7e`.

## License

MIT, see [LICENSE](LICENSE). Playnite is not included; the extension builds against the Playnite
assemblies of your installation.
