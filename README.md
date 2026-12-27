# SimRail VR Head Tracking

An experimental, single-DLL BepInEx plugin that adds six-degree-of-freedom
head tracking to SimRail's existing stereoscopic VR view. It reads the Unity
XR center-eye pose and applies head rotation and translation to the active
stereo camera. The gameplay camera still follows its game-controlled parent,
for example when the cab moves or turns.

The main menu is placed in world space with a visible mouse pointer in the
headset. Right-mouse drag uses SimRail's own camera controls; the plugin does
not add a second mouse rotation. In gameplay, the plugin experimentally
highlights cab controls selected by SimRail's mouse raycast instead of drawing
an in-headset cursor. Aim with the headset and use the mouse for small adjustments
within the center of the view. Optional aim assistance steers that ray toward
nearby controls; SimRail handles the actual interaction. Cab mouse sensitivity
is adjustable independently of right-mouse look. The
desktop cursor may recenter near the window edge during cab aiming so the
slower virtual cursor can still reach the whole view. It is not recentered
while a mouse button is held.

## Requirements

- Windows, a 64-bit IL2CPP version of SimRail, and its existing VR rendering
  setup. This version was developed against Unity 2023.1.8f1 and tested with
  a Meta Quest 3, Virtual Desktop, VDXR, and the game's Oculus XR plugin.
- BepInEx 6 for Unity IL2CPP installed in the game directory. See the
  [BepInEx documentation](https://docs.bepinex.dev/) for installation.
- The game must have been started with BepInEx at least once so its
  `BepInEx\interop` assemblies are generated.
- To build the source: the .NET 6 SDK and the BepInEx core and interop
  assemblies from that game installation. Game assemblies are not included
  in this repository.

Other game, BepInEx, and XR runtime versions have not been verified.

## Installation

1. Exit SimRail.
2. Obtain `SimRailVrHeadTracking.dll` from a build of this project and copy
   **only that DLL** to the game's `BepInEx\plugins` directory. A local
   prebuilt copy, if present, is in `Plugins\HeadTrackingBuild`.
3. Remove or disable the old `SimRailVrDiagnostics.dll`,
   `SimRailVrMouseLookFix.dll`, and `SimRailVrProbe.dll` plugins, including
   copies in plugin subdirectories. Keep any backups outside `BepInEx\plugins`.
4. Start the VR runtime and SimRail. BepInEx logs plugin loading to
   `BepInEx\LogOutput.log`.

The plugin does not install or activate VR rendering by itself.

## Controls

- **F10:** recenter the headset pose. Look forward in a comfortable position
  before pressing it.
- **Ctrl+F9:** recenter the cab aim if you lose the selected point. Release
  the mouse buttons first; the aim returns to the center of your view.
- **Right mouse drag:** rotate the game camera. Mouse sensitivity is configured
  in SimRail, not in this plugin.
- **F9:** start a 10-second shake measurement and log an active UI snapshot.
  Press F9 again to stop the measurement early. The game window must be focused.

F9 records frame-time and motion statistics, active screen-space canvas names,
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
| `Menu` | `PanelDistanceMeters` | `10` | `1` to `10` meters | Distance to the world-space main-menu panels. |
| `Interaction` | `CabHighlightEnabled` | `true` | `true` or `false` | Experimentally highlight the control selected by the game's mouse raycast. |
| `Interaction` | `HeadAimEnabled` | `true` | `true` or `false` | Aim using the headset and small mouse adjustments. Disable to restore the game's normal raycast camera and turn off aim assistance. |
| `Interaction` | `AimAssistRadiusMeters` | `0.025` | `0` to `0.1` meters | Maximum distance from the mouse ray to a nearby control; zero disables assistance. Requires head aim. |
| `Interaction` | `CabMouseSensitivity` | `0.25` | `0.05` to `2` | Cab mouse aiming speed relative to the system mouse. Requires head aim; right-mouse look is unaffected. |

Values outside these ranges are clamped. Existing configuration values are
preserved when the plugin is updated.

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
`Source\bin\Release\net6.0\SimRailVrHeadTracking.dll`; install only the DLL
as described above. Rebuild and restart SimRail after editing the source.

`LateUpdate` reads and applies the headset pose. Main-menu canvas and pointer
handling is in the same source file. Configuration is bound in `Load()`;
the F9 logging helpers are near the end of the file. The project references
the installed game's generated interop DLLs rather than shipping them.

## Known limitations

- Gameplay HUD and pause/settings overlays are not visible in the headset.
  Use the desktop view for them. There is intentionally no in-game headset
  cursor for cab controls.
- Cab highlighting depends on SimRail's own mouse selection and existing
  outline components. Not every control has been tested. Aim assistance is
  experimental and may behave differently for closely spaced controls.
- Some cockpit judder remains. Low frame rates were observed during testing,
  but the precise cause is not confirmed.
- An intermittent Il2CppInterop access violation was observed and remains
  unresolved. Stop using the plugin if the view is uncomfortable or moves
  unexpectedly.
