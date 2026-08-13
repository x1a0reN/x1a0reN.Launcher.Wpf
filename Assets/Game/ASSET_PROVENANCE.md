# Game asset provenance

All assets in this directory were extracted from the user's local ASWII installation. The original game files remain unchanged.

## Embedded launcher assets

- `ASWII.GameIcon.png`
  - Source: `C:\Users\x1a0reN\AppData\Local\ASWII\Data\ASWII.exe`
  - Source SHA-256: `FB9D8C5FB1C7042119167879274FF4AF58B517B92BB9349802CF7D94E9F08246`
  - Extraction: Windows icon resource, requested at 256 x 256.
- `ASWII.GameIcon.ico`
  - Derived from `ASWII.GameIcon.png`.
  - Contains 16, 20, 24, 32, 40, 48, 64, 128 and 256 pixel icon frames.
  - Embedded as both the executable icon and the WPF window/taskbar icon.
- `LoginBackground.jpg`
  - Source bundle: `ASWII_Data\DownLoad\4341A14A4014D68D2A6DD173E7CC4276`
  - Logical path: `Prefab/UI/Login.ui`
  - Source SHA-256: `66E655719128A3864832B71EC1E778C40B1F1223C0963C76290E938916B00C27`
  - Unity object: `Texture2D bg_lay`, 1600 x 900.
  - Conversion: RGB JPEG, quality 91, 4:4:4 chroma.
- `ASWII.GameLogo.png`
  - Source bundle: `ASWII_Data\DownLoad\5A6B6F4552935E78BFEC33462C3C2`
  - Logical path: `Texture/UI/skinD_loadingmap_level15.ui`
  - Source SHA-256: `370FEEA3CD2305CE5C5CE01917E6CD736C13E8DCC6743002808C6307B3AD64FB`
  - Unity object: `Texture2D skinD_loadingmap_level15`, 1024 x 768.
  - Conversion: cropped logo region with the dark loading-screen backdrop converted to transparency.

## Preserved source extraction

- `Source/Login.bg_lay.png` is the lossless extracted `Texture2D` used to produce the embedded JPEG.

## Generated loading runner sprites

The three `Runner.*.v2.png` files are generated derivative artwork, not direct game-file extractions.

- Generation date: 2026-07-23.
- Tool mode: built-in ImageGen.
- Primary design references:
  - `References/Class01.Purple.UserReference.png`: user-supplied assault-soldier screenshot crop.
  - `References/Class02.Heavy.UserReference.png`: user-supplied heavy-soldier screenshot crop.
  - `References/Class03.Cyan.UserReference.png`: user-supplied guard-soldier screenshot crop.
- Supporting reference: the user-supplied official three-character ensemble artwork.
- Prompt intent:
  - `Runner.Purple.v2.png`: masked purple-camouflage assault soldier with the original gray collar, utility gear and compact crescent scythe, running to the right.
  - `Runner.Cyan.v2.png`: short cyan-haired guard soldier with the original headset, black/cyan uniform, yellow sleeve rings and oversized gray gloves, running to the right.
  - `Runner.Heavy.v2.png`: blond heavy soldier with the original goggles, red/black chin guard, tan/orange armor and ammunition pouches, running to the right.
- All generations used a flat `#00FF00` chroma-key background with no floor or cast shadow.
- Transparency conversion used the installed ImageGen `remove_chroma_key.py` helper with border sampling, soft matte and despill.
- `Runners/Source/Runner.*.v2.Source.png` preserves the generated chroma-key originals.
- `Runners/Source/Runner.*.v2.Matte.png` preserves the full-resolution alpha-converted intermediates.
- Final embedded sprites are alpha PNGs normalized to 336 pixels high with transparent padding.

## Multi-frame running cycles

The launcher now embeds three independent 8-frame running cycles instead of animating the static `Runner.*.v2.png` images.

- Generation date: 2026-07-23.
- Tool mode: built-in ImageGen, one 4 x 2 sprite-sheet generation per class.
- Identity references: each approved `Runner.*.v2.Source.png` plus its corresponding user-supplied original-game character crop.
- Shared prompt constraints: exactly eight ordered run phases, one right-facing character per cell, fixed identity/costume/scale, coherent opposite arm-and-leg motion, flat `#00FF00` background, and no text, shadows or panel separators.
- Preserved generated sheets:
  - `Runners/Animated/Source/Runner.Purple.RunSheet.v1.Source.png`
  - `Runners/Animated/Source/Runner.Cyan.RunSheet.v1.Source.png`
  - `Runners/Animated/Source/Runner.Heavy.RunSheet.v1.Source.png`
- `*.Matte.png` files preserve the full-resolution chroma-key conversion.
- Final embedded frames use the pattern `Runners/Animated/<Class>/Runner.<Class>.Cycle.01.png` through `.08.png`.
- Frame extraction isolates each character as a connected component, preserves artwork that crosses a nominal sheet-cell boundary, normalizes paired half-cycle alignment, and writes a consistent 340 x 340 transparent canvas.
- At runtime, one class is randomly selected per process launch and only that class's eight frames are decoded and played.
