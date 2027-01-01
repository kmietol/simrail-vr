# SimRail VR Head Tracking

**Unified interaction plugin version: 0.14.2**

## Quick Start

The tested setup is Windows, a Meta Quest 3, Virtual Desktop with VDXR, and
SimRail. This is experimental and may not work with other versions.

### Install

1. Close SimRail. Download this repository using **Code → Download ZIP** and
   extract it.
2. Download [BepInEx 6.0.0-be.793 for Windows x64 Unity IL2CPP](https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip).
   Extract it into the SimRail game folder, next to the game executable.
3. Start SimRail once, then close it. This creates the BepInEx files.
4. Install the [Oculus XR libraries](#oculus-xr-libraries) from the Unity
   package into `SimRail_Data\Plugins`.
5. **Before copying the plugin**, follow the compatibility checks in
   [Installation](#installation). The included patched runtime only works
   with the specified BepInEx and SimRail builds. Back up the original
   runtime and any existing plugin config.
6. Copy the extracted repository's `BepInEx` folder into the SimRail game
   folder, merging folders and replacing the runtime as described in
   [Installation](#installation).
7. Start Virtual Desktop, then launch SimRail from it. Set VR resolution in
   Virtual Desktop.

### Controls

- **F9** or **right controller A:** switch between reaching with controllers,
  pointing with controllers, and mouse control. Reach mode is the default.
- **Controllers:** reach for or point at a control and press the trigger. Hold
  the trigger and move your hand to operate levers.
- **Left stick:** move or lean. **Right stick:** turn. Press either stick to jump.
- **Left grip:** run. **Right grip:** crouch. **Left controller X:** sit down or
  stand up from the driver's seat.
- **Main menu:** use the mouse or point and press the right trigger.
  **Dialogs:** use the mouse, or either controller in a controller mode.
- **F10:** recenter the headset. **G:** show or hide the HUD. Hold the right
  mouse button and move the mouse to turn the camera.

See [Controls](#controls) and [Configuration](#configuration) for more options.
ETCS input and pause/settings overlays do not currently work in VR.

An experimental, single-DLL BepInEx plugin that adds six-degree-of-freedom
head tracking to SimRail's stereoscopic VR view. In the tested setup, the
Unity XR Oculus libraries provide that 3D view, while this plugin adds the
missing head tracking. It reads the Unity XR center-eye pose and applies head
rotation and translation to the active stereo camera. The gameplay camera
still follows its game-controlled parent, for example when the cab moves or
turns.

The main menu is placed in world space and supports the mouse or right
controller pointer. Right-mouse drag uses SimRail's own camera controls; the plugin does
not add a second mouse rotation. In gameplay, F9 cycles between direct
controller reach, pointing with either controller, and mouse interaction.
The selected cab control can be highlighted in each mode.
The gameplay HUD, including door choices and scenario dialogs, is head-fixed.
Point a controller at a dialog and use its trigger, or use the mouse. HUD
clarity can vary with SimRail's display settings and UI assets.

## Project status

This plugin is a work in progress, created using GitHub Copilot Fusion.
It took around four days and cost about $10 (around 42 zł); testing took most
of the time. This branch combines controller and mouse interaction; the
original `main` and controller branches remain separate.

Feel free to use and modify this project's own code however you like :)
The included Il2CppInterop runtime is separately licensed; see the
[scenario-loading crash workaround](#scenario-loading-crash-workaround).

## Requirements

- Windows, a 64-bit IL2CPP version of SimRail, and its existing VR rendering
  setup. This version was developed against Unity 2023.1.8f1 and tested with
  a Meta Quest 3, Virtual Desktop, VDXR, and the game's Oculus XR plugin.
- BepInEx for 64-bit Unity IL2CPP installed in the game directory. The tested
  build was `6.0.0-be.793`. Get the Windows x64 Unity IL2CPP build from the
  [official BepInEx bleeding-edge builds](https://builds.bepinex.dev/projects/bepinex_be)
  and select that version. [Direct download link](https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip).
- Unity XR Oculus 4.0.0 native libraries in the game's `SimRail_Data\Plugins`
  directory. See [Oculus XR libraries](#oculus-xr-libraries).
- The game must have been started with BepInEx at least once so its
  `BepInEx\interop` assemblies are generated.
- To build the source: the .NET 6 SDK and the BepInEx core and interop
  assemblies from that game installation. Game assemblies are not included
  in this repository.
- To rebuild the included scenario-loading crash workaround: the .NET 6 SDK
  and the installed BepInEx core assemblies.

Other game, BepInEx, and XR runtime versions have not been verified.
The plugin has not been tested with other BepInEx plugins running simultaneously.

## Oculus XR libraries

The tested setup used the Unity XR Oculus 4.0.0 package supplied with Unity
2023.1.8f1. Download that exact editor version from the
[Unity 2023.1.8f1 release page](https://unity.com/releases/editor/whats-new/2023.1.8f1#installs),
then use its Package Manager cache:

```text
C:\Program Files\Unity 2023.1.8f1\Editor\Data\Resources\PackageManager\Editor\com.unity.xr.oculus-4.0.0.tgz
```

Extract the archive to a temporary directory, then copy these files from
`package\Runtime\x64` into SimRail's `SimRail_Data\Plugins` directory:

- `OculusXRPlugin.dll`
- `OVRPlugin.dll`
- `AudioPluginOculusSpatializer.dll`

Together with SimRail's
existing XR integration, they provide stereoscopic VR rendering; the BepInEx
plugin adds head tracking to that view.

## Installation

1. Close SimRail.
2. Download the tested BepInEx `6.0.0-be.793` Windows x64 Unity IL2CPP build
   from the [BepInEx-Unity.IL2CPP Windows x64 build](https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip)
   page. Extract its contents into the game's root folder, next to the game
   executable.
3. Run SimRail once normally, then close it. This first run creates BepInEx's
   files and folders, including the generated `BepInEx\interop` assemblies.
4. The included patched runtime is **only for BepInEx `6.0.0-be.793` and the
   specific tested SimRail build**. Before copying it, check the installed
   files in PowerShell, changing `$GameDir` if necessary:

   ```powershell
   $GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\SimRail'
   $runtime = Join-Path $GameDir 'BepInEx\core\Il2CppInterop.Runtime.dll'
   $game = Join-Path $GameDir 'GameAssembly.dll'
   if ((Get-FileHash -LiteralPath $runtime -Algorithm SHA256).Hash -ne '65AB051A681C2C1E52DF7596FF738BE401AAE72CFF882FF18241CF54A3EA38A4') { throw 'Unsupported BepInEx runtime; do not install the patched DLL.' }
   if ((Get-FileHash -LiteralPath $game -Algorithm SHA256).Hash -ne 'B9F477B6D3395CDAAD6E0B1573A1434D599DB65652C85E6967DBFE62C066F870') { throw 'Unsupported SimRail build; do not install the patched DLL.' }
   ```

5. Back up the game's `BepInEx\core\Il2CppInterop.Runtime.dll` as
   `Il2CppInterop.Runtime.dll.simrail-original.bak` in the same folder; do not
   overwrite an existing backup. Copy this repository's `BepInEx` folder into
   the game root, merging the folders and replacing the original runtime DLL.
   This also installs the plugin and its config. The Unity XR Oculus files are
   not included; install them as described above. For details and how to undo
   the runtime change, see [scenario-loading crash workaround](#scenario-loading-crash-workaround).
6. Start Virtual Desktop and launch SimRail from it. SteamVR may also work,
   but it lagged in the tested setup. BepInEx logs plugin loading to
   `BepInEx\LogOutput.log`.

The plugin does not install or activate VR rendering by itself.

## Controls

- **F10** (`Controls.RecenterKey` by default): recenter the headset pose. Look forward in
  a comfortable position before pressing it.
- **Ctrl+F10** (`Controls.LatePoseToggleKey` by default): toggle the before-render
  pose update in the main menu and gameplay.
  It requires `Tracking.SmoothingSeconds = 0` and is enabled by default.
- **F9** (`Controls.InteractionModeKey` by default) or **right controller A**: cycle gameplay interaction
  from controller reach to controller pointing to mouse, then back to reach.
  Reach mode is selected at startup. Release the mouse buttons before switching.
- **Left/right controller:** reach to within 8 cm of a cab control to highlight
  it. Press the trigger for buttons; hold the trigger and move your hand for
  levers and other drag-style controls. Release the trigger to let go.
  Adjust `Interaction.CabControlSensitivity` to change how much hand movement
  is needed; the default `0.5` halves the original sensitivity.
- **Controller pointing:** point at a control from a distance using the blue
  left or orange right ray. Use the trigger and hand motion as in reach mode.
- **Mouse mode:** use the white cursor and SimRail's mouse controls to select
  and operate cab controls. Controller cab and HUD interaction is disabled
  until the next mode switch; joystick movement remains available.
- **Controller pointer:** point at the gameplay HUD and press the trigger to
  interact with dialogs. Hold and move the pointer to drag UI controls.
- **Right controller in the main menu:** point at the menu and press the trigger
  to interact. The mouse remains available.
- **Left joystick:** move while standing or lean while seated, using the game's
  W/A/S/D controls. **Right joystick:** smoothly turn left or right.
  Hold the left grip to run, press either joystick to jump, and use the
  right grip to crouch.
- **Left controller X:** use SimRail's E key to sit down or stand up.
- **Mouse:** interact with gameplay HUD dialogs when the game shows the cursor.
- **G:** toggle SimRail's HUD; VR pointers remain available for visible dialogs.
- **Right mouse drag:** rotate the game camera. Mouse sensitivity is configured
  in SimRail, not in this plugin.
- **W/A/S/D:** use SimRail's seated cab-lean controls. The plugin applies the
  game's lean offset, scaled for VR, in addition to headset movement.
- **Shift+F9** (`Controls.MeasurementKey` by default): start a 10-second shake measurement
  and log an active UI snapshot. Press it again to stop early. The game window
  must be focused.

The measurement hotkey records frame-time and motion statistics, the number
of frames with W/A/S/D pressed, eye texture dimensions and scales, active
screen-space canvas names, mouse position, and the current controller targets.
During controller interaction it also records targeting and highlighting
timings. It does not record individual headset poses. Review
`BepInEx\LogOutput.log` before sharing it.

## Configuration

After the first run, edit
`BepInEx\config\simrail.vr.head-tracking.cfg` in the game directory. Restart
the game to apply changes reliably.

| Section | Setting | Default | Effective range | Description |
| --- | --- | --- | --- | --- |
| `Tracking` | `SmoothingSeconds` | `0` | `0` to `0.1` seconds | Pose filter time. Zero uses the raw pose; larger values reduce responsiveness and can increase perceived lag. |
| `Tracking` | `LatePoseUpdate` | `true` | `true` or `false` | Refresh the menu and gameplay pose just before rendering; requires zero smoothing. Ctrl+`Controls.LatePoseToggleKey` toggles it for the current session. |
| `Tracking` | `LeanScale` | `0.15` | `0` to `1` | Scale SimRail's seated lean offset for VR. Zero disables virtual leaning; one uses the full native offset. |
| `Menu` | `PanelDistanceMeters` | `10` | `1` to `10` meters | Distance to the world-space main-menu panels. |
| `Menu` | `PanelScale` | `1` | `0.1` to `5` | Main-menu size multiplier. |
| `Menu` | `BlackBackground` | `true` | `true` or `false` | Use a black background behind the main menu when the game's cubemap shader supports it. |
| `GameplayHUD` | `Enabled` | `true` | `true` or `false` | Display the gameplay HUD and its dialogs in the headset. |
| `GameplayHUD` | `PanelDistanceMeters` | `1` | `0.3` to `5` meters | Distance to the head-fixed gameplay HUD; also kept beyond the camera's near clipping plane. |
| `GameplayHUD` | `PanelScale` | `1` | `0.1` to `5` | Gameplay HUD and dialog size multiplier. |
| `Interaction` | `CabHighlightEnabled` | `true` | `true` or `false` | Highlight cab controls selected by the active interaction mode. |
| `Interaction` | `CabControlSensitivity` | `0.5` | `0.1` to `5` | Hand-motion sensitivity for drag-style cab controls; `1` restores the original sensitivity. Does not affect buttons or HUD pointers. |
| `Controls` | `InteractionModeKey` | `F9` | Keyboard key or `None` | Cycle the three gameplay interaction modes; use without Shift or Ctrl. |
| `Controls` | `RecenterKey` | `F10` | Keyboard key or `None` | Key to recenter the headset; use without Ctrl. |
| `Controls` | `LatePoseToggleKey` | `F10` | Keyboard key or `None` | Hold Ctrl and press this key to toggle late pose update. |
| `Controls` | `MeasurementKey` | `F9` | Keyboard key or `None` | Hold Shift and press this key to start or stop the shake measurement. |

Values outside these ranges are clamped. Existing configuration values are
preserved when the plugin is updated.
For either panel, `1` keeps the original size; `0.5` halves its width and
height so more fits in view, while `2` doubles them. Adjust scale and distance
independently to find a comfortable view.

## VR resolution

VR resolution is set in Virtual Desktop, not in the game's settings. In the tested setup,
resolution was set to `Medium` (2112 x 2304 pixels per eye) in Virtual Desktop on an Acer laptop with an Nvidia RTX 3070 graphics card.

## Build and modify

The plugin source is in `Source`, and the project is
`Source\SimRailVrHeadTracking.csproj`. Both the plugin and its diagnostic
functionality are compiled into one DLL.

The project defaults to
`C:\Program Files (x86)\Steam\steamapps\common\SimRail` for game references.
From the repository root in PowerShell, build with an installed .NET 6 SDK:

```powershell
dotnet build .\Source\SimRailVrHeadTracking.csproj -c Release
```

For a different game location, pass its path as one argument:

```powershell
dotnet build .\Source\SimRailVrHeadTracking.csproj -c Release "-p:GameDir=D:\SteamLibrary\steamapps\common\SimRail"
```

If a local SDK is present in `dotnet-sdk`, use
`.\dotnet-sdk\dotnet.exe` in place of `dotnet`. That SDK is a local tool,
not part of the repository. The build output is
`Source\bin\Release\net6.0\SimRailVrHeadTracking.dll`. After editing the
source, rebuild and copy that DLL to the game's `BepInEx\plugins` directory.
Update the included `BepInEx\plugins\SimRailVrHeadTracking.dll` too when
distributing a new version. Restart SimRail after installing the DLL.
When changing the plugin version, update the `BepInPlugin` attribute, the
configuration template header, and the version above.

`LateUpdate` reads and applies the headset pose. When enabled, the experimental
before-render callback resamples the unsmoothed menu and gameplay pose, and
repositions the menu pointer. Main-menu canvas and pointer handling is in the
same source file. Configuration is bound in `Load()`;
the measurement logging helpers are near the end of the file. The project references
the installed game's generated interop DLLs rather than shipping them.

## Scenario-loading crash workaround

On the tested setup, some scenarios crashed in Il2CppInterop's
`Class_GetFieldDefaultValue_Hook`: its signature scan selected an unrelated
game function. The workaround changes that hook to use Il2CppInterop's
existing cross-reference traversal instead. This changes the shared BepInEx
runtime, not the VR plugin, and may affect other plugins. A scenario that
previously crashed loaded successfully with the workaround.

The patched DLL is included in `BepInEx\core` and is only for BepInEx
`6.0.0-be.793` and the specific tested SimRail build identified by the
installation checks above. Restore the original runtime before updating SimRail
or BepInEx.

The included runtime is a modified version of
[Il2CppInterop at commit `dbda1cb`](https://github.com/BepInEx/Il2CppInterop/tree/dbda1cb353b0f4253345dc45136d170b9e50a5a0),
licensed under the [GNU LGPL v3](./BepInEx/core/Il2CppInterop.LICENSE.txt).
Its modification and build project are in [Tools\InteropFix](./Tools/InteropFix).
The tool checks both input files by SHA-256 and verifies that the traversal
finds the expected function; it rejects unverified versions.

To rebuild and apply the workaround instead of using the included DLL, close
SimRail and run the following from the repository root in PowerShell. Change
`$GameDir` if needed. This requires the installed game's BepInEx core
assemblies and the .NET 6 SDK.

```powershell
$ErrorActionPreference = 'Stop'
$GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\SimRail'
if (Get-Process -Name SimRail -ErrorAction SilentlyContinue) { throw 'Close SimRail first.' }
$core = Join-Path $GameDir 'BepInEx\core'
$runtime = Join-Path $core 'Il2CppInterop.Runtime.dll'
$backup = Join-Path $core 'Il2CppInterop.Runtime.dll.simrail-original.bak'
$patched = Join-Path $env:TEMP 'SimRail-Il2CppInterop.Runtime.patched.dll'
if (Test-Path -LiteralPath $patched) { throw 'The patch output already exists; choose a different path.' }
dotnet build .\Tools\InteropFix\InteropFix.csproj -c Release "-p:GameDir=$GameDir"
if ($LASTEXITCODE -ne 0) { throw 'InteropFix build failed.' }
if (-not (Test-Path -LiteralPath $backup)) { Copy-Item -LiteralPath $runtime -Destination $backup }
dotnet .\Tools\InteropFix\bin\Release\net6.0\InteropFix.dll $backup (Join-Path $GameDir 'GameAssembly.dll') $patched
if ($LASTEXITCODE -ne 0) { throw 'InteropFix failed; the installed runtime was not changed.' }
Copy-Item -LiteralPath $patched -Destination $runtime -Force
```

An existing backup is never overwritten; the tool checks its hash before use.
To undo the workaround, close SimRail and copy the backup over
`BepInEx\core\Il2CppInterop.Runtime.dll`:

```powershell
Copy-Item -LiteralPath $backup -Destination $runtime -Force
```

If running this in a new PowerShell session, set `$GameDir`, `$core`, `$backup`,
and `$runtime` as shown above first. Keep the backup until it is no longer needed.

## Known limitations

- ETCS input does not work in VR.
- Pause/settings overlays are not visible in the headset.
  Use the desktop view for them.
- Controller interaction depends on the XR runtime exposing both controller
  poses, joystick, and trigger inputs to Unity. The markers and grab movement are
  experimental; not every cab control has been tested. Highlighting depends
  on SimRail's existing outline components.
- Some cockpit judder remains. Low frame rates were observed during testing,
  but the precise cause is not confirmed.
- The Il2CppInterop workaround has been tested with one game and runtime build;
  other versions may still crash. Stop using the plugin if the view is
  uncomfortable or moves unexpectedly.
