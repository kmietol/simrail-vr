# SimRail VR Head Tracking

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

## Requirements

- Windows, a 64-bit IL2CPP version of SimRail, and its existing VR rendering
  setup. This version was developed against Unity 2023.1.8f1 and tested with
  a Meta Quest 3, Virtual Desktop, VDXR, and the game's Oculus XR plugin.
- BepInEx for 64-bit Unity IL2CPP installed in the game directory. The tested
  build was `6.0.0-be.793` (commit `dbc82f05b8ea34833de5b6a723eb60dd8398e0b1`).
  See the [BepInEx documentation](https://docs.bepinex.dev/) for installation.
- Unity XR Oculus 4.0.0 native libraries in the game's `SimRail_Data\Plugins`
  directory. See [Oculus XR libraries](#oculus-xr-libraries).
- The game must have been started with BepInEx at least once so its
  `BepInEx\interop` assemblies are generated.
- To build the source: the .NET 6 SDK and the BepInEx core and interop
  assemblies from that game installation. Game assemblies are not included
  in this repository.

Other game, BepInEx, and XR runtime versions have not been verified.
The plugin has not been tested with other BepInEx plugins running simultaneously.

## Oculus XR libraries

The tested setup used the Unity XR Oculus 4.0.0 package supplied with Unity
2023.1.8f1:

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

1. Exit SimRail.
2. Copy the contents of this repository's `BepInEx` folder into the game's
   `BepInEx` folder, preserving the `plugins` and `config` subfolders. The
   included configuration contains the current settings; back up or keep an
   existing configuration if you do not want it overwritten.
3. Start the VR runtime and SimRail. BepInEx logs plugin loading to
   `BepInEx\LogOutput.log`.

The plugin does not install or activate VR rendering by itself.

## Controls

- **F10:** recenter the headset pose. Look forward in a comfortable position
  before pressing it.
- **Ctrl+F10:** toggle the before-render pose update in gameplay.
  It requires `Tracking.SmoothingSeconds = 0` and is enabled by default.
- **F9:** toggle gaze aiming and cab highlighting on or
  off during gameplay. When off, SimRail's normal mouse selection is restored.
- **Right mouse drag:** rotate the game camera. Mouse sensitivity is configured
  in SimRail, not in this plugin.
- **W/A/S/D:** use SimRail's seated cab-lean controls. The plugin applies the
  game's lean offset, scaled for VR, in addition to headset movement.
- **Shift+F9:** start a 10-second shake measurement and log an active UI
  snapshot. Press Shift+F9 again to stop it early. The game window must be focused.

Shift+F9 records frame-time and motion statistics, the number of frames with
W/A/S/D pressed, eye texture dimensions and scales, active screen-space canvas names,
mouse position, the currently hovered cab object, and highlight and aim
information when available. It does not record individual headset poses. Review
`BepInEx\LogOutput.log` before sharing it.

## Configuration

After the first run, edit
`BepInEx\config\simrail.vr.head-tracking.cfg` in the game directory. Restart
the game to apply changes reliably.

| Section | Setting | Default | Effective range | Description |
| --- | --- | --- | --- | --- |
| `Tracking` | `SmoothingSeconds` | `0` | `0` to `0.1` seconds | Pose filter time. Zero uses the raw pose; larger values reduce responsiveness and can increase perceived lag. |
| `Tracking` | `LatePoseUpdate` | `true` | `true` or `false` | Refresh the gameplay pose just before rendering; requires zero smoothing. Ctrl+F10 toggles it for the current session. |
| `Tracking` | `LeanScale` | `0.15` | `0` to `1` | Scale SimRail's seated lean offset for VR. Zero disables virtual leaning; one uses the full native offset. |
| `Menu` | `PanelDistanceMeters` | `10` | `1` to `10` meters | Distance to the world-space main-menu panels. |
| `Menu` | `BlackBackground` | `true` | `true` or `false` | Use a black background behind the main menu when the game's cubemap shader supports it. |
| `Interaction` | `CabHighlightEnabled` | `true` | `true` or `false` | Experimentally highlight the control selected by the game's mouse raycast. |
| `Interaction` | `HeadAimEnabled` | `true` | `true` or `false` | Whether gaze aiming starts enabled; F9 toggles it for the current session. |
| `Interaction` | `AimAssistRadiusMeters` | `0.035` | `0` to `0.1` meters | Maximum distance from the gaze ray to a nearby control; zero disables assistance. Requires head aim. |
| `Interaction` | `GazeVerticalOffsetPercent` | `-3` | `-10` to `10` | Vertical offset from view center, as a percentage of viewport height. Negative values aim lower. |

Values outside these ranges are clamped. Existing configuration values are
preserved when the plugin is updated.

## VR resolution

The game has no separate VR resolution setting. In testing, changing its
resolution affected the desktop view but did not visibly change the headset
image; anti-aliasing and other effects did. The VR resolution appears fixed
from the in-game settings, but whether it is hardcoded is not confirmed.
The plugin does not currently offer a VR resolution setting.

The tested Quest 3 setup reported eye textures of 2112 x 2304 pixels per eye.
This is an observation, not a guaranteed resolution for other setups or the
headset's final displayed resolution.

## Comparing judder

In the same stationary cab, with the game window focused, press Shift+F9 and
move your head gently for 10 seconds. Press Ctrl+F10 to switch modes, then
repeat Shift+F9 with similar head movements. Ctrl+F10 switches between the
original and experimental behavior; F10 recenters. Stop the test if it is
uncomfortable. Check the BepInEx log for
the measurement results, whether late pose was enabled, and whether
`beforeRenderSamples` is nonzero. If before-render poses are temporarily
unavailable, the plugin uses the normal pose and keeps retrying.

The frame-budget counts compare Unity frame time against 90 Hz and 72 Hz
budgets; they are not compositor dropped-frame counts. Use Virtual Desktop's
performance overlay to compare game FPS, streaming latency and dropped frames
at the headset's actual refresh rate. Compare identical graphics and Virtual
Desktop settings, then try changing anti-aliasing or other effects. The game's
desktop resolution setting may not change VR resolution; the logged eye
texture dimensions help check that. Eye texture dimensions alone do not prove
the headset's final rendered or displayed resolution.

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

`LateUpdate` reads and applies the headset pose. When enabled, the experimental
before-render callback resamples the unsmoothed gameplay pose. Main-menu canvas and pointer
handling is in the same source file. Configuration is bound in `Load()`;
the Shift+F9 logging helpers are near the end of the file. The project references
the installed game's generated interop DLLs rather than shipping them.

## Known limitations

- Gameplay HUD and pause/settings overlays are not visible in the headset.
  Use the desktop view for them.
- Cab highlighting depends on SimRail's own mouse selection and existing
  outline components. Not every control has been tested. Aim assistance is
  experimental and may behave differently for closely spaced controls. A small
  hold zone helps keep a highlighted control selected during small head movements.
  Nearby-control snapping covers physics-driven controls and tooltip controls
  with outlines.
- Some cockpit judder remains. Low frame rates were observed during testing,
  but the precise cause is not confirmed.
- An intermittent Il2CppInterop access violation was observed and remains
  unresolved. Stop using the plugin if the view is uncomfortable or moves
  unexpectedly.
