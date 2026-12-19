# RXShade

RXShade applies GPU filters to the Roblox window and displays the result in a click-through overlay.

Version 1.0.4 Beta | CortexDev | [MIT license](LICENSE)

It uses Windows Graphics Capture. It does not inject code into Roblox, read or write Roblox's memory, modify game files, or hook keyboard and mouse input.

## Requirements

- Windows x64 and a Direct3D 11-compatible GPU.
- A Windows edition supported by [.NET 10](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md). Windows 11 is recommended. The capture API needs build 19041 or later, but that does not make every Windows 10 edition supported.

The release includes the .NET runtime. You do not need to install it separately.

## Install and use

Run `RXShadeSetup.exe`. It installs for your Windows account without administrator rights. To remove it, use **Settings > Apps > Installed apps**.

For the portable version, run `RXShade.exe` directly. It extracts native libraries to your temporary folder at startup. If extraction fails, use the installer instead.

1. Open Roblox in Windowed or Borderless mode.
2. Open RXShade and choose the game from the **Roblox window** menu.
3. Click **Start**.
4. Choose a preset or turn on individual filters.

The overlay follows the game window and hides when you minimize Roblox or switch to another app. Turning every filter off pauses capture and hides the overlay. Settings are saved between runs.

## Filters

Turn a filter on to reveal its sliders. Values range from 0 to 100.

| Filter | What it changes |
| --- | --- |
| Sharpness | Sharpens detail with contrast-adaptive sharpening. |
| Anti-aliasing | Smooths jagged edges with FXAA. |
| Bloom | Spreads light around bright areas. |
| Reflections | Adds highlights, light streaks, and a mirrored band below a chosen horizon. |
| Depth blur | Softens the edges while keeping the center clearer. |
| Tone mapping | Adjusts exposure, shadows, highlights, local contrast, and vibrance. |
| Colour grade | Adjusts temperature, contrast, saturation, and vignette. |
| Colour fringing | Separates color channels near the screen edges. |
| Film grain | Adds animated monochrome grain. |

Reflections and depth blur are marked `APPROX` because the capture has no scene-depth data. RXShade cannot identify floors or measure the distance to objects. The `HDR` preset adjusts an SDR image; it does not add HDR output or recover clipped detail.

Presets: `Crisp`, `Vivid`, `Cinematic`, `Dreamy`, `Night`, `Mirror`, `Water`, and `HDR`. Selecting one replaces all filter values. A manual edit clears its selection. **Reset all** restores the defaults and turns every filter off.

### Adjusting reflections

`Mirror` uses a flat reflection. `Water` adds ripples and blur. Place **Horizon** where the floor begins, then adjust **Mirror strength** and **Reflection detail**. A misplaced horizon can mirror the floor back onto itself.

**Wet sheen** controls light streaks, **Surface gloss** controls small highlights, and **Ripple** adds movement. These controls do not change the game's materials or lighting.

## Recording with OBS

OBS Window Capture of Roblox does not include the separate RXShade overlay. Display Capture includes it, but also records the rest of that display.

## Troubleshooting

- **Roblox is missing from the menu:** open the menu again after the game starts.
- **The overlay is missing:** keep Roblox or RXShade active and make sure the game is not minimized.
- **The picture is black:** use Windowed or Borderless mode and restart capture. Protected content cannot be captured.
- **A yellow border appears:** this is Windows' capture indicator. Hiding it requires Windows 11 build 22000 or later and capture permission; it cannot be hidden on Windows 10.
- **FPS is low or capped:** check Roblox's frame-rate cap and the footer's delivered/rendered counters. RXShade cannot render frames the game does not produce.
- **The wrong GPU is listed:** RXShade uses the adapter driving the display. Check the monitor connections and the adapter list in the self-test.

Errors are logged to `%LOCALAPPDATA%\RXShade\error.log`. Saved settings are in `%LOCALAPPDATA%\RXShade\preferences.txt`.

## Build from source

Install the .NET 10 SDK for Windows x64. From the folder containing this README, run:

```powershell
.\build.ps1
```

This produces the portable `dist\RXShade.exe` and the folder build in `dist\app`. Keep native-library extraction enabled for the portable build. The folder build does not extract libraries at startup.

To build the installer, install Inno Setup 6 and run:

```powershell
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer\RXShade.iss
```

Adjust the compiler path if Inno Setup is installed elsewhere. The output is `dist\RXShadeSetup.exe`, packaged from `dist\app`.

Application code is in [src/RXShade](src/RXShade). Test harnesses are in [tests](tests).

## Tests

With Roblox running in a window:

```powershell
.\dist\RXShade.exe --selftest 3 --window "Roblox"
```

Keep Roblox focused during measurement. The test compares capture delivery with rendered frames and checks filter combinations, presets, and overlay presentation. Results marked with focus warnings are not valid performance measurements.

To check synthetic images without capturing the screen:

```powershell
.\dist\RXShade.exe --rendertest .\shots
```

This writes PNGs and reports for corridor, bright-UI, and outdoor scenes, including small frames, cropping, and resizing. Failed checks return a nonzero exit code.

For UI-state regressions without opening Roblox or loading saved preferences:

```powershell
dotnet run --project tests\ReleaseRegression\ReleaseRegression.csproj -c Release
```

See [CaptureSmoke](tests/CaptureSmoke/README.md) for the off-screen capture checks. Synthetic checks do not measure Roblox performance. There is no current in-game FPS benchmark for this release.

## Rendering

Capture and filtering share a D3D11 device. Frames stay in GPU memory, and rendering runs on a worker thread. Shaders compile at startup.

The game overlay uses a layered click-through window with a bitblt swap chain. The renderer also supports DirectComposition, which the synthetic harness tests separately.

Bloom combines a tight core with a broad halo at quarter resolution. Enabling every filter runs 18 pipeline passes before the final output blit; presets use fewer.