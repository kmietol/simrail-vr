# SimRail VR Head Tracking

**Plugin version 0.14.2**

An experimental BepInEx plugin that adds six-degree-of-freedom (6DoF)
head tracking and VR interaction features to SimRail's existing
stereoscopic VR view.

> **Tested setup:** Windows, SimRail (Unity 2023.1.8f1), Meta Quest 3,
> Virtual Desktop with VDXR, and BepInEx `6.0.0-be.793`.
>
> This project is experimental. Other game, BepInEx, headset, and XR
> runtime versions have not been verified.

## Overview

SimRail can render a stereoscopic VR image through its existing Unity XR
Oculus integration, but that setup does not provide working head
tracking in the tested configuration. This plugin supplies the missing
tracking: it reads the Unity XR centre-eye pose and applies both head
rotation and translation to the active stereo camera.

The plugin does not install or activate VR rendering by itself. The
game's XR integration and Oculus XR native libraries provide the
stereoscopic view; the plugin adds head tracking and VR interaction on
top.

The gameplay camera remains attached to its game-controlled parent. This
preserves camera movement caused by the cab, train, and game logic while
adding the headset's 6DoF pose.

### Features

-   6DoF headset tracking: head rotation and positional movement.
-   Optional before-render pose refresh to reduce tracking latency.
-   World-space main menu, usable with the mouse or right-controller
    pointer.
-   Head-fixed gameplay HUD and dialogs.
-   Three gameplay interaction modes: controller reach, controller
    pointing, and mouse.
-   Controller movement, turning, running, crouching, jumping, and
    seated cab leaning.
-   Recenter and diagnostic measurement hotkeys.

## Quick start

The following is a short path for the tested setup. Read
[Requirements](#requirements) and [Installation](#installation) before
replacing any runtime files.

1.  Close SimRail.
2.  Download this repository using **Code → Download ZIP**, then extract
    it.
3.  Install [BepInEx 6.0.0-be.793 for Windows x64 Unity
    IL2CPP](https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip)
    into the SimRail game folder, next to the game executable.
4.  Start SimRail once, then close it. This generates BepInEx files,
    including the `BepInEx\interop` assemblies.
5.  Install the [Unity XR Oculus native
    libraries](#unity-xr-oculus-libraries).
6.  Follow the compatibility checks and backup procedure in
    [Installation](#installation). The included patched runtime is
    specific to the tested BepInEx and SimRail builds.
7.  Copy the repository's `BepInEx` folder into the game folder, merging
    directories and replacing the runtime as described in
    [Installation](#installation).
8.  Start Virtual Desktop, then launch SimRail from it. Set the VR
    resolution in Virtual Desktop.

BepInEx writes plugin-loading information to `BepInEx\LogOutput.log`.

## Requirements

### Runtime requirements

-   Windows and a 64-bit IL2CPP build of SimRail.
-   SimRail's existing VR rendering integration.
-   BepInEx for Windows x64 Unity IL2CPP. The tested build is
    `6.0.0-be.793`:
    -   [BepInEx bleeding-edge
        builds](https://builds.bepinex.dev/projects/bepinex_be), direct download: [BepInEx
        6.0.0-be.793](https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip)
-   Unity XR Oculus 4.0.0 native libraries in `SimRail_Data\Plugins`.
    See [Unity XR Oculus native libraries](#unity-xr-oculus-libraries).
-   At least one successful game launch with BepInEx, so that its
    generated `BepInEx\interop` assemblies exist.

### Tested environment

| Component      | Tested version or setup                            |
|----------------|----------------------------------------------------|
| Game engine    | Unity 2023.1.8f1                                   |
| BepInEx        | `6.0.0-be.793`                                     |
| XR integration | Unity XR Oculus 4.0.0                              |
| Headset        | Meta Quest 3                                       |
| PC VR runtime  | Virtual Desktop with VDXR                          |
| GPU            | Nvidia RTX 3070                                    |
| VR resolution  | Virtual Desktop Medium, 2112 × 2304 pixels per eye |

Other game, BepInEx, and XR runtime versions have not been verified. The
plugin has not been tested with other BepInEx plugins running
simultaneously.

### Build requirements

To build the plugin from source, you need:

-   The .NET 6 SDK.
-   The BepInEx core and generated interop assemblies from your SimRail
    installation.

Game assemblies are not included in this repository.

To rebuild the scenario-loading crash workaround, you also need the
installed BepInEx core assemblies and the .NET 6 SDK.

## Installation

> **Important:** The included `Il2CppInterop.Runtime.dll` is a patched
> BepInEx runtime that prevents game crashes. It is intended only for BepInEx `6.0.0-be.793` and
> the specific SimRail build identified by the SHA-256 checks below. Do
> not install it on another game or BepInEx version.

### 1. Install BepInEx

1.  Close SimRail.
2.  Download the tested [BepInEx 6.0.0-be.793 Windows x64 Unity IL2CPP
    build](https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip).
3.  Extract its contents into the SimRail root folder, next to the game
    executable.
4.  Start SimRail once, then close it. This creates BepInEx's files and
    folders, including the generated `BepInEx\interop` assemblies.

### 2. Install the Unity XR Oculus native libraries

Follow [Unity XR Oculus native libraries](#unity-xr-oculus-libraries)
and copy the three required files into `SimRail_Data\Plugins`.

### 3. Verify compatibility before installing the patched runtime

The included runtime must only be used with the exact BepInEx and
SimRail builds for which it was prepared.

Open PowerShell and run the following. Change `$GameDir` if SimRail is
installed elsewhere:

``` powershell
$GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\SimRail'
$runtime = Join-Path $GameDir 'BepInEx\core\Il2CppInterop.Runtime.dll'
$game = Join-Path $GameDir 'GameAssembly.dll'

if ((Get-FileHash -LiteralPath $runtime -Algorithm SHA256).Hash -ne '65AB051A681C2C1E52DF7596FF738BE401AAE72CFF882FF18241CF54A3EA38A4') {
    throw 'Unsupported BepInEx runtime; do not install the patched DLL.'
}

if ((Get-FileHash -LiteralPath $game -Algorithm SHA256).Hash -ne 'B9F477B6D3395CDAAD6E0B1573A1434D599DB65652C85E6967DBFE62C066F870') {
    throw 'Unsupported SimRail build; do not install the patched DLL.'
}
```

If either check fails, stop. Do not copy the patched runtime.

### 4. Back up the original runtime and install the plugin

1.  Back up `BepInEx\core\Il2CppInterop.Runtime.dll` in the same folder
    as:

    `Il2CppInterop.Runtime.dll.simrail-original.bak`

    Do not overwrite an existing backup.

2.  Copy the repository's `BepInEx` folder into the SimRail root folder.

3.  Merge the folders when prompted and allow the repository's patched
    `Il2CppInterop.Runtime.dll` to replace the original.

This installs the plugin, its configuration, and the patched runtime.
The Unity XR Oculus native libraries are not included and must be
installed separately.

See [Scenario-loading crash
workaround](#scenario-loading-crash-workaround) for why the runtime is
patched and how to restore the original.

### 5. Launch the game

1.  Start Virtual Desktop.
2.  Launch SimRail from Virtual Desktop.
3.  Adjust the VR resolution in Virtual Desktop.

SteamVR may also work, but it performed worse in the tested setup. Check
`BepInEx\LogOutput.log` if the plugin does not load.

## Unity XR Oculus native libraries

The tested setup used the Unity XR Oculus 4.0.0 package supplied with
Unity 2023.1.8f1.

1.  Download Unity Editor
    [2023.1.8f1](https://unity.com/releases/editor/whats-new/2023.1.8f1#installs).

2.  Locate the package in the Unity Package Manager cache:

    ``` text
    C:\Program Files\Unity 2023.1.8f1\Editor\Data\Resources\PackageManager\Editor\com.unity.xr.oculus-4.0.0.tgz
    ```

3.  Extract the `.tgz` archive to a temporary directory.

4.  Copy the following files from `package\Runtime\x64` into SimRail's
    `SimRail_Data\Plugins` directory:

    -   `OculusXRPlugin.dll`
    -   `OVRPlugin.dll`
    -   `AudioPluginOculusSpatializer.dll`

Together with SimRail's existing XR integration, these libraries provide
stereoscopic VR rendering. This BepInEx plugin adds head tracking and
interaction features to that view.

## Controls

### Headset and camera

| Input                | Action |
|----------------------|--------|
| **F10**              | Recenter the headset pose. Look forward in a comfortable position before pressing it. |
| **Ctrl+F10**         | Toggle the before-render pose update in the main menu and gameplay. Requires `Tracking.SmoothingSeconds = 0`; enabled by default. |
| **Right-mouse drag** | Rotate the game camera using SimRail's own camera controls. Sensitivity is configured in SimRail. |

### Gameplay interaction modes

Press **F9** or **right-controller A** to cycle through the following
modes:

1.  **Controller reach** --- the default mode. Move either controller
    within 8 cm of a cab control to highlight it. Press the trigger for
    buttons; hold the trigger and move your hand to operate levers and
    other drag-style controls. Release the trigger to let go.
2.  **Controller pointing** --- point at a control from a distance using
    the blue left-controller ray or orange right-controller ray. Use the
    trigger and hand movement as in reach mode.
3.  **Mouse** --- use the white cursor and SimRail's mouse controls to
    select and operate cab controls. Controller cab and HUD interaction
    is disabled until you switch modes again. Joystick movement remains
    available.

Release the mouse buttons before switching modes.

For supported in-cab ETCS touchscreens, reach or point at the desired
screen position and press the trigger.

`Interaction.CabControlSensitivity` controls how much hand movement is
required for drag-style cab controls. The default value, `0.5`, halves
the original sensitivity. It does not affect buttons or HUD pointers.

### Menus and gameplay HUD

| Input                  | Action |
|------------------------|--------|
| **Right controller**   | In the main menu, point at a menu item and press the trigger. The mouse remains available. |
| **Controller pointer** | Point at a gameplay HUD dialog and press the trigger. Hold and move the pointer to drag UI controls. |
| **Mouse**              | Interact with gameplay HUD dialogs when the game displays the cursor. |
| **G**                  | Toggle SimRail's HUD. VR pointers remain available for visible dialogs. |

The main menu is displayed in world space. The gameplay HUD and its
dialogs are head-fixed.

### Movement and cab controls

| Input                     | Action |
|---------------------------|--------|
| **Left joystick**         | Move while standing or lean while seated, using the game's W/A/S/D controls. |
| **Right joystick**        | Smoothly turn left or right. |
| **Left grip**             | Run. |
| **Right grip**            | Crouch. |
| **Press either joystick** | Jump. |
| **Left controller X**     | Sit down or stand up from the driver's seat (SimRail's E key). |
| **W/A/S/D**               | Use SimRail's seated cab-lean controls. The plugin applies the game's lean offset, scaled for VR, in addition to headset movement. |

### Diagnostics

Press **Shift+F9** to start a 10-second shake measurement and log an
active UI snapshot. Press it again to stop the measurement early. The
game window must be focused.

The measurement records:

-   Frame-time and motion statistics.
-   The number of frames with W/A/S/D pressed.
-   Eye texture dimensions and scales.
-   Active screen-space canvas names.
-   Mouse position and current controller targets.
-   Controller targeting and highlighting timings during controller
    interaction.

It does **not** record individual headset poses. Review
`BepInEx\LogOutput.log` before sharing it.

## Configuration

After the first run, edit:

``` text
BepInEx\config\simrail.vr.head-tracking.cfg
```

Restart the game to apply changes reliably.

### Tracking

| Setting | Default | Range | Description |
|---------|---------|-------|-------------|
| `Tracking.SmoothingSeconds` | `0` | `0`--`0.1` seconds | Pose filter time. Zero uses the raw pose. Higher values reduce responsiveness and can increase perceived lag. |
| `Tracking.LatePoseUpdate` | `true` | `true` / `false` | Refresh the menu and gameplay pose just before rendering. Requires zero smoothing. Ctrl+`Controls.LatePoseToggleKey` toggles it for the current session. |
| `Tracking.LeanScale` | `0.15` | `0`--`1` | Scale SimRail's seated lean offset for VR. Zero disables virtual leaning; one uses the full native offset. |

### Main menu

| Setting | Default | Range | Description |
|---------|---------|-------|-------------|
| `Menu.PanelDistanceMeters` | `10` | `1`--`10` m | Distance to the world-space main-menu panels. |
| `Menu.PanelScale` | `1` | `0.1`--`5` | Main-menu size multiplier. |
| `Menu.BlackBackground` | `true` | `true` / `false` | Use a black background behind the main menu when the game's cubemap shader supports it. |

### Gameplay HUD

| Setting | Default | Range | Description |
|---------|---------|-------|-------------|
| `GameplayHUD.Enabled` | `true` | `true` / `false` | Display the gameplay HUD and its dialogs in the headset. |
| `GameplayHUD.PanelDistanceMeters` | `1` | `0.3`--`5` m | Distance to the head-fixed gameplay HUD. The panel is also kept beyond the camera's near clipping plane. |
| `GameplayHUD.PanelScale` | `1` | `0.1`--`5` | Gameplay HUD and dialog size multiplier. |

### Interaction

| Setting | Default | Range | Description |
|---------|---------|-------|-------------|
| `Interaction.CabHighlightEnabled` | `true` | `true` / `false` | Highlight cab controls selected by the active interaction mode. |
| `Interaction.CabControlSensitivity` | `0.5` | `0.1`--`5` | Hand-motion sensitivity for drag-style cab controls. `1` restores the original sensitivity. Does not affect buttons or HUD pointers. |

### Keyboard shortcuts

| Setting | Default | Range | Description |
|---------|---------|-------|-------------|
| `Controls.InteractionModeKey` | `F9` | Keyboard key or `None` | Cycle the three gameplay interaction modes. Use without Shift or Ctrl. |
| `Controls.RecenterKey` | `F10` | Keyboard key or `None` | Recenter the headset. Use without Ctrl. |
| `Controls.LatePoseToggleKey` | `F10` | Keyboard key or `None` | Hold Ctrl and press this key to toggle the before-render pose update. |
| `Controls.MeasurementKey` | `F9` | Keyboard key or `None` | Hold Shift and press this key to start or stop the shake measurement. |

Values outside the listed ranges are clamped. Existing configuration
values are preserved when the plugin is updated.

For both menu and HUD panels, a scale of `1` keeps the original size,
`0.5` halves the width and height, and `2` doubles them. Adjust panel
scale and distance independently to find a comfortable view.

## VR resolution

Set VR resolution in Virtual Desktop, not in SimRail's settings.

The tested setup used **Medium (2112 × 2304 pixels per eye)** on an Acer
laptop with an Nvidia RTX 3070 graphics card.

## Build from source

The plugin source is in `Source`, and the project file is:

``` text
Source\SimRailVrHeadTracking.csproj
```

The plugin and its diagnostic functionality are compiled into a single
DLL.

### Build

The project defaults to this game directory for its references:

``` text
C:\Program Files (x86)\Steam\steamapps\common\SimRail
```

From the repository root, build with the .NET 6 SDK:

``` powershell
dotnet build .\Source\SimRailVrHeadTracking.csproj -c Release
```

For a different installation directory, pass `GameDir`:

``` powershell
dotnet build .\Source\SimRailVrHeadTracking.csproj -c Release "-p:GameDir=D:\SteamLibrary\steamapps\common\SimRail"
```

If a local SDK is available in `dotnet-sdk`, use
`.\dotnet-sdk\dotnet.exe` instead of `dotnet`. The SDK is a local tool
and is not part of the repository.

### Install a locally built DLL

The build output is:

``` text
Source\bin\Release\net6.0\SimRailVrHeadTracking.dll
```

After editing the source:

1.  Rebuild the project.
2.  Copy the resulting DLL into the game's `BepInEx\plugins` directory.
3.  If distributing the updated version, update the included
    `BepInEx\plugins\SimRailVrHeadTracking.dll` as well.
4.  Restart SimRail.

When changing the plugin version, update all three locations:

-   The `BepInPlugin` attribute.
-   The configuration template header.
-   The version shown at the top of this README.

### Source layout and implementation notes

-   `LateUpdate` reads and applies the headset pose.
-   The experimental before-render callback resamples the unsmoothed
    menu and gameplay pose and repositions the menu pointer.
-   Main-menu canvas and pointer handling are in the same source file.
-   Configuration is bound in `Load()`.
-   Measurement logging helpers are near the end of the source file.
-   The project references the generated interop DLLs from the installed
    game; they are not shipped in the repository.

## Scenario-loading crash workaround

### Why the runtime is patched

On the tested setup, some scenarios crashed in Il2CppInterop's
`Class_GetFieldDefaultValue_Hook`. Its signature scan selected an
unrelated game function.

The workaround changes that hook to use Il2CppInterop's existing
cross-reference traversal instead. This modifies the shared BepInEx
runtime, not the VR plugin, and may affect other plugins. A scenario
that previously crashed loaded successfully after applying the
workaround.

The patched runtime is included in `BepInEx\core`. It is only for
BepInEx `6.0.0-be.793` and the specific SimRail build identified by the
[installation compatibility
checks](#3-verify-compatibility-before-installing-the-patched-runtime).
Restore the original runtime before updating SimRail or BepInEx.

### License and source

The project's own source code is licensed under the [GNU General Public
License v3](./LICENSE.txt). Modified versions and derivative works must
also be distributed under the GPLv3 and include the corresponding source
code.

The included runtime is a modified version of [Il2CppInterop at commit
`dbda1cb`](https://github.com/BepInEx/Il2CppInterop/tree/dbda1cb353b0f4253345dc45136d170b9e50a5a0),
licensed under the [GNU LGPL
v3](./BepInEx/core/Il2CppInterop.LICENSE.txt).

The modification and build project are in
[`Tools\InteropFix`](./Tools/InteropFix). The tool:

-   Checks both input files by SHA-256.
-   Verifies that cross-reference traversal finds the expected function.
-   Rejects unverified versions.

### Rebuild and apply the workaround

Instead of using the included patched DLL, you can rebuild it from the
repository root.

Close SimRail first. This requires the installed game's BepInEx core
assemblies and the .NET 6 SDK. Change `$GameDir` if necessary.

``` powershell
$ErrorActionPreference = 'Stop'
$GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\SimRail'
if (Get-Process -Name SimRail -ErrorAction SilentlyContinue) {
    throw 'Close SimRail first.'
}

$core = Join-Path $GameDir 'BepInEx\core'
$runtime = Join-Path $core 'Il2CppInterop.Runtime.dll'
$backup = Join-Path $core 'Il2CppInterop.Runtime.dll.simrail-original.bak'
$patched = Join-Path $env:TEMP 'SimRail-Il2CppInterop.Runtime.patched.dll'

if (Test-Path -LiteralPath $patched) {
    throw 'The patch output already exists; choose a different path.'
}

dotnet build .\Tools\InteropFix\InteropFix.csproj -c Release "-p:GameDir=$GameDir"
if ($LASTEXITCODE -ne 0) {
    throw 'InteropFix build failed.'
}

if (-not (Test-Path -LiteralPath $backup)) {
    Copy-Item -LiteralPath $runtime -Destination $backup
}

dotnet .\Tools\InteropFix\bin\Release\net6.0\InteropFix.dll $backup (Join-Path $GameDir 'GameAssembly.dll') $patched
if ($LASTEXITCODE -ne 0) {
    throw 'InteropFix failed; the installed runtime was not changed.'
}

Copy-Item -LiteralPath $patched -Destination $runtime -Force
```

An existing backup is never overwritten. The tool checks the backup's
hash before using it.

### Restore the original runtime

To undo the workaround, close SimRail and copy the backup over the
patched runtime:

``` powershell
Copy-Item -LiteralPath $backup -Destination $runtime -Force
```

If you are using a new PowerShell session, define `$GameDir`, `$core`,
`$backup`, and `$runtime` first, as shown in the rebuild instructions.
Keep the backup until it is no longer needed.

## Known limitations

-   Controller input for in-cab ETCS touchscreens has not been tested on
    every train.
-   Pause and settings overlays are not visible in the headset. Use the
    desktop view for these.
-   Controller interaction depends on the XR runtime exposing both
    controller poses, joystick input, and trigger input to Unity.
-   Controller markers and grab movement are experimental. Not every cab
    control has been tested.
-   Cab-control highlighting depends on SimRail's existing outline
    components.
-   Some cockpit judder remains. Low frame rates were observed during
    testing, but the precise cause has not been confirmed.
-   The Il2CppInterop workaround has only been tested with one game and
    runtime build. Other versions may still crash.
-   The plugin has not been tested alongside other BepInEx plugins.

## Project status and contribution

This is a work in progress, created using GitHub Copilot Fusion. The
initial implementation took around four days and cost about \$10
(approximately 42 zł). Manual testing took most of the time.

This is the main version of the plugin, combining controller and mouse
interaction. Other branches contain separate-control versions that were
used for testing and are no longer maintained. All future updates will
be made here.

This project's own source code is licensed under the [GNU GPL
v3](./LICENSE.txt). Commercial use is permitted under the GPL.

The included Il2CppInterop runtime is separately licensed. See
[Scenario-loading crash workaround](#scenario-loading-crash-workaround)
and the license file at `BepInEx/core/Il2CppInterop.LICENSE.txt`.
