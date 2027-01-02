# SimRail VR Head Tracking

[![Latest plugin version](https://img.shields.io/github/v/tag/kmietol/simrail-vr?label=plugin%20version)](https://github.com/kmietol/simrail-vr/tags)

An experimental, single-DLL BepInEx plugin that adds six-degree-of-freedom
head tracking to SimRail's stereoscopic VR view. In the tested setup, the
Unity XR Oculus libraries provide that 3D view, while this plugin adds the
missing head tracking. It reads the Unity XR center-eye pose and applies head
rotation and translation to the active stereo camera. The gameplay camera
still follows its game-controlled parent, for example when the cab moves or
turns.

The main menu is placed in world space with a visible mouse pointer in the
headset. Right-mouse drag uses SimRail's own camera controls; the plugin does
not add a second mouse rotation. In gameplay, aim with your headset near the
center of your view. Selected cab controls are highlighted;
optional aim assistance steers selection toward nearby controls. Mouse movement
does not affect gaze aim, but SimRail still handles mouse clicks and dragging.
The gameplay HUD, including door choices and scenario dialogs, is displayed
in front of the headset; use the mouse pointer to interact with it. Its
clarity can vary with SimRail's display settings and UI assets.

This project's own source code is licensed under the [GNU GPL
v3](./LICENSE.txt). Commercial use is permitted under the GPL.
The included Il2CppInterop runtime is separately licensed; see the
[scenario-loading crash workaround](#scenario-loading-crash-workaround).

## Project status

This plugin is a work in progress, created entirely using GitHub Copilot Fusion.
It took around four days and cost about $10 (around 42 zł); testing took most
of the time.

There are currently two separate branches:

- `main`: headset aiming and mouse interaction. This is comfortable in
  restricted spaces and makes distant controls easier to reach.
- `feature/quest-controller-aiming`: VR controller support.

The branches may be merged in the future. The main menu is currently controlled
only by mouse, and ETCS input does not work in VR yet.

### TODO

- Add movement using VR controller joysticks.
- Add headset aiming and mouse interaction to the controller version, toggled
  with F9, then merge the two branches to keep only one plugin with all features.
- Add support for ETCS input in VR.
- Add VR controller interaction to the main menu.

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

The tested game also has `UnitySubsystemsManifest.json` from the package's
`package\Runtime` directory in
`SimRail_Data\UnitySubsystems\OculusXRPlugin`. If the manifest is missing,
place it there as well. Back up existing files before replacing them. These
Unity files are not included in this repository. Together with SimRail's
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
- **F9** (`Controls.GazeAimKey` by default): toggle gaze aiming and cab highlighting on or
  off during gameplay. When off, SimRail's normal mouse selection is restored.
- **Right mouse drag:** rotate the game camera. Mouse sensitivity is configured
  in SimRail, not in this plugin.
- **Mouse:** interact with gameplay HUD dialogs when the game shows the cursor.
- **G:** toggle SimRail's HUD; the VR pointer remains available for visible dialogs.
- **W/A/S/D:** use SimRail's seated cab-lean controls. The plugin applies the
  game's lean offset, scaled for VR, in addition to headset movement.
- **Shift+F9** (`Controls.MeasurementKey` by default): start a 10-second shake measurement
  and log an active UI snapshot. Press it again to stop early. The game window
  must be focused.

The measurement hotkey records frame-time and motion statistics, the number
of frames with W/A/S/D pressed, eye texture dimensions and scales, active
screen-space canvas names, mouse position, the currently hovered cab object,
and highlight and aim information when available. It does not record
individual headset poses. Review `BepInEx\LogOutput.log` before sharing it.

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
| `Menu` | `BlackBackground` | `true` | `true` or `false` | Use a black background behind the main menu when the game's cubemap shader supports it. |
| `GameplayHUD` | `Enabled` | `true` | `true` or `false` | Display the gameplay HUD and its dialogs in the headset. |
| `GameplayHUD` | `PanelDistanceMeters` | `1.2` | `0.3` to `5` meters | Distance to the head-fixed gameplay HUD; also kept beyond the camera's near clipping plane. |
| `Interaction` | `CabHighlightEnabled` | `true` | `true` or `false` | Experimentally highlight the control selected by the game's mouse raycast. |
| `Interaction` | `HeadAimEnabled` | `true` | `true` or `false` | Whether gaze aiming starts enabled; `Controls.GazeAimKey` toggles it for the current session. |
| `Interaction` | `AimAssistRadiusMeters` | `0.035` | `0` to `0.1` meters | Maximum distance from the gaze ray to a nearby control; zero disables assistance. Requires head aim. |
| `Interaction` | `GazeHorizontalOffsetPercent` | `0` | `-10` to `10` percent of viewport width | Horizontal offset from view center. Negative values aim left; positive values aim right. |
| `Interaction` | `GazeVerticalOffsetPercent` | `0` | `-10` to `10` percent of viewport height | Vertical offset from view center. Negative values aim lower; positive values aim higher. |
| `Controls` | `GazeAimKey` | `F9` | Keyboard key or `None` | Key to toggle gaze aiming; use without Shift or Ctrl. |
| `Controls` | `RecenterKey` | `F10` | Keyboard key or `None` | Key to recenter the headset; use without Ctrl. |
| `Controls` | `LatePoseToggleKey` | `F10` | Keyboard key or `None` | Hold Ctrl and press this key to toggle late pose update. |
| `Controls` | `MeasurementKey` | `F9` | Keyboard key or `None` | Hold Shift and press this key to start or stop the shake measurement. |

Values outside these ranges are clamped. Existing configuration values are
preserved when the plugin is updated.

## VR resolution

VR resolution is set in Virtual Desktop, not in the game's settings. In the tested setup,
resolution was set to `Medium` (2112 x 2304 pixels per eye) in Virtual Desktop on an Acer laptop with an Nvidia RTX 3070 graphics card.

## Build and modify

The plugin source is `Source\SimRailVrHeadTracking.cs`; the project is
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
When releasing a new version, update the `BepInPlugin` attribute and the
configuration template header, rebuild the included DLL, and commit those
changes. Tag that commit with the matching version and push the tag to GitHub,
for example:

```powershell
git tag v1.2.3
git push origin v1.2.3
```

The version badge at the top of this README displays the latest GitHub tag.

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
- Cab highlighting depends on SimRail's own mouse selection and existing
  outline components. Not every control has been tested. Aim assistance is
  experimental and may behave differently for closely spaced controls. A small
  hold zone helps keep a highlighted control selected during small head movements.
  Nearby-control snapping covers physics-driven controls and tooltip controls
  with outlines.
- Some cockpit judder remains. Low frame rates were observed during testing,
  but the precise cause is not confirmed.
- The Il2CppInterop workaround has been tested with one game and runtime build;
  other versions may still crash. Stop using the plugin if the view is
  uncomfortable or moves unexpectedly.
