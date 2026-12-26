# Character Customizer

A mod for **Get To Work** (BepInEx 5) that lets you recolour your character, hide parts of it, or replace the parts or the whole character with your own 3D models, in the same menu style as GTW Speedrun Tools and the Practice Mod.

Only how your character looks changes. Physics, controls, timing and saves are left alone, and other players don't see your outfit.

## Install

- With the [GTW Mod Manager](https://github.com/Dullfin/gtw-mod-manager): find Character Customizer under Browse community mods and install it.
- By hand: install BepInEx 5 (x64) into the game folder, then put `Character Customizer.dll` from the zip in the [latest release](https://github.com/Dullfin/gtw-character-customizer/releases/latest) in `Get To Work\BepInEx\plugins`.

Press **F3** in game to open the menu. The key can be changed in the Binds tab.

## Features

- **Outfits:** make as many as you like and switch between them from the menu or with a key. An outfit can be copied, renamed, and exported to a single `.outfit` file with its images and models inside, for others to import.
- **Colours:** skin, hair, eyes, glasses and lenses, each piece of clothing, the pads, both pairs of skates and their wheels.
  - The game's shading and fabric detail stay visible under the new colour.
  - Each part can also be matte, glossy or metal, and can glow.
- **Skin image:** save the character's texture as an image, draw on it in any paint program, and wear it. Saving the image again updates the character while the game runs.
- **Models:** use your own model for the whole character, the head, a hat, glasses, something on the back, the skates, the hand skates, the elbow pads or the knee pads.
  - Every part can be hidden instead.
  - Models are sized and placed for you. Sliders change the size, position and angle.
  - Glasses can be shown in every level, not only in the ones that have them.
- **Look around:** while the menu is open, drag outside it (or use the right stick) to turn around the character, and use the wheel to come closer.
- **Menu:** works with a controller, can be docked to either side or float, and can pause the game while it's open. With GTW Speedrun Tools installed, it matches the look chosen there.

## Models

Put files in `BepInEx/config/GTWCharacterCustomizer/models/`, in subfolders if you like.

| Format | Notes |
| --- | --- |
| `.glb`, `.gltf` | Best choice. Blender exports it (File > Export > glTF 2.0). |
| `.vrm` | Avatars, for example from VRoid Studio. |
| `.obj` | With its `.mtl` and images next to it. |

- **A character with a skeleton** moves the way the game's does. Skeletons from VRM, Mixamo, Unreal and Blender's Rigify are recognised by their bone names. "Fit to the skates" stretches the arms and legs so hands and feet stay where the game's are.
- **A model without a skeleton** used as the whole character is shown as one stiff piece, in place of you and your gear.
- A model for one of a pair (skates, pads) is mirrored for the other side.
- Not supported: compressed files (Draco, meshopt, WebP), animations in the file, face expressions, and hair or cloth that swings.
- Only use models you have the right to use, and check their licence before sharing an exported outfit.

## Files

Everything is in `BepInEx/config/GTWCharacterCustomizer/`:

- `settings.json` holds settings and binds.
- `outfits.json` holds your outfits. The previous save is kept as `outfits.json.bak`.
- `skins/` holds skin images (`.png`, `.jpg`).
- `models/` holds models.
- `exports/` holds exported `.outfit` files, and is where files to import go.

The mod contains none of the game's art. It reads the character from your own copy of the game.

## Building

```
dotnet build -c Release
```

The build references the game's DLLs. They are found in the default Steam folder, or in `GTW_GAME_DIR` if that is set. The build copies the plugin into `BepInEx/plugins`. Pass `-p:DeployToGame=false` to skip the copy.
