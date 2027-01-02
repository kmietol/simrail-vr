using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Assets.GameMenu.BehaviourScripts;
using Assets.HUD.Scripts;
using Assets.InternalAssets.Prefabs.Core;
using Assets.Scripts.Cabin.InputSystemControllers;
using Assets.Scripts.Controllers;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using WasmInstance = SimrailWasmRuntime.Instance;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;
using UnityEngine.XR;

[BepInPlugin("simrail.vr.head-tracking", "SimRail VR Head Tracking", "0.14.2")]
public sealed class SimRailVrHeadTrackingPlugin : BasePlugin
{
    internal static ManualLogSource Logger = null!;
    internal static ConfigEntry<float> SmoothingSeconds = null!;
    internal static ConfigEntry<bool> LatePoseUpdate = null!;
    internal static ConfigEntry<float> LeanScale = null!;
    internal static ConfigEntry<float> MenuPanelDistance = null!;
    internal static ConfigEntry<float> MenuPanelScale = null!;
    internal static ConfigEntry<bool> MenuBlackBackground = null!;
    internal static ConfigEntry<bool> GameplayHudEnabled = null!;
    internal static ConfigEntry<float> GameplayHudDistance = null!;
    internal static ConfigEntry<float> GameplayHudScale = null!;
    internal static ConfigEntry<bool> CabHighlightEnabled = null!;
    internal static ConfigEntry<float> CabControlSensitivity = null!;
    internal static ConfigEntry<Key> InteractionModeKey = null!;
    internal static ConfigEntry<Key> RecenterKey = null!;
    internal static ConfigEntry<Key> LatePoseToggleKey = null!;
    internal static ConfigEntry<Key> MeasurementKey = null!;

    public override void Load()
    {
        Logger = Log;
        SmoothingSeconds = Config.Bind("Tracking", "SmoothingSeconds", 0f,
            "Pose smoothing time in seconds, from 0 to 0.1. Zero uses the raw headset pose.");
        LatePoseUpdate = Config.Bind("Tracking", "LatePoseUpdate", true,
            "Refresh the menu and gameplay camera pose just before rendering. Requires zero smoothing. Ctrl+LatePoseToggleKey toggles it for the session.");
        LeanScale = Config.Bind("Tracking", "LeanScale", 0.15f,
            "Scale of SimRail's seated cab lean, from 0 to 1. Zero disables virtual leaning.");
        MenuPanelDistance = Config.Bind("Menu", "PanelDistanceMeters", 10f,
            "Distance to the main menu in meters, from 1 to 10.");
        MenuPanelScale = Config.Bind("Menu", "PanelScale", 1f,
            "Main menu size multiplier, from 0.1 to 5. 1 uses the original size.");
        MenuBlackBackground = Config.Bind("Menu", "BlackBackground", true,
            "Use a black background behind the main menu.");
        GameplayHudEnabled = Config.Bind("GameplayHUD", "Enabled", true,
            "Display the gameplay HUD and its dialogs in the headset.");
        GameplayHudDistance = Config.Bind("GameplayHUD", "PanelDistanceMeters", 1f,
            "Distance to the gameplay HUD in meters, from 0.3 to 5.");
        GameplayHudScale = Config.Bind("GameplayHUD", "PanelScale", 1f,
            "Gameplay HUD size multiplier, from 0.1 to 5. 1 uses the original size.");
        CabHighlightEnabled = Config.Bind("Interaction", "CabHighlightEnabled", true,
            "Highlight cab controls selected by the active interaction mode.");
        CabControlSensitivity = Config.Bind("Interaction", "CabControlSensitivity", 0.5f,
            "Controller hand-motion sensitivity for drag-style cab controls, from 0.1 to 5. 1 uses the original sensitivity.");
        InteractionModeKey = Config.Bind("Controls", "InteractionModeKey", Key.F9,
            "Key to cycle reach, controller pointing, and mouse interaction. Use without Shift or Ctrl.");
        RecenterKey = Config.Bind("Controls", "RecenterKey", Key.F10,
            "Key to recenter the headset. Use without Ctrl.");
        LatePoseToggleKey = Config.Bind("Controls", "LatePoseToggleKey", Key.F10,
            "Key to toggle late pose update. Hold Ctrl.");
        MeasurementKey = Config.Bind("Controls", "MeasurementKey", Key.F9,
            "Key to start or stop the shake measurement. Hold Shift.");
        AddComponent<SimRailVrHeadTrackingBehaviour>();
        Log.LogInfo(
            $"Six-degree gameplay tracking loaded. {InteractionModeKey.Value} cycles interaction modes, {RecenterKey.Value} recenters the headset, Ctrl+{LatePoseToggleKey.Value} toggles late pose, and Shift+{MeasurementKey.Value} measures motion.");
    }
}

public sealed class SimRailVrHeadTrackingBehaviour : MonoBehaviour
{
    private enum InteractionMode { Reach, ControllerPointing, Mouse }

    private const float HandInteractionRadius = 0.08f;
    private const float HandMotionPixelsPerMeter = 1000f;
    private const float TurnDegreesPerSecond = 45f;
    private const float ControllerAimSmoothingSeconds = 0.06f;

    private sealed class ControllerPointerState
    {
        public readonly XRNode Node;
        public readonly string HandName;
        public PhysicsInteractionInput_Base? ControlTarget;
        public PhysicsInteractionInput_Base? PreviousControlTarget;
        public MouseHittableTrigger? TriggerTarget;
        public MouseHittableTrigger? PreviousTriggerTarget;
        public WasmScreen? TouchTarget;
        public WasmScreen? HeldTouchscreen;
        public Vector2 TouchPosition;
        public Vector2 HeldTouchPosition;
        public GameObject? PreviousTarget;
        public GameObject? Target => ControlTarget != null ? ControlTarget.gameObject :
            TriggerTarget != null ? TriggerTarget.gameObject : null;
        public Vector2 ScreenPosition;
        public readonly List<OutlineCustomPass> Outlines = new List<OutlineCustomPass>();
        public float NextOutlineRetry;
        public bool TriggerPressed;
        public bool TriggerPressedThisFrame;
        public bool MissingDeviceLogged;
        public bool MissingPoseLogged;
        public bool MissingTriggerLogged;
        public bool MissingStickLogged;
        public bool MissingStickButtonLogged;
        public bool MissingGripButtonLogged;
        public bool MissingPrimaryButtonLogged;
        public PhysicsInteractionInput_Base? HeldControl;
        public bool HeldIsContinuousButton;
        public Vector3 LocalPosition;
        public Vector3 MotionAnchor;
        public Vector3 GrabStartPosition;
        public Quaternion TrackingToWorld;
        public Quaternion GrabTrackingToControl;
        public Vector3 GrabHandLocal;
        public Vector2 WheelInputDirection;
        public float WheelRotationSign;
        public Quaternion GrabTrackingToView;
        public GameObject? Marker;
        public Material? MarkerMaterial;
        public bool TriggerNeedsRelease;
        public EventSystem? HudEventSystem;
        public PointerEventData? HudEventData;
        public GameObject? HudMarker;
        public bool HudCaptured;
        public bool HudConsumed;
        public GameObject? AimMarker;
        public LineRenderer? AimRay;
        public Material? AimRayMaterial;
        public bool HasAimPose;
        public Vector3 AimLocalPosition;
        public Quaternion AimLocalRotation;
        public Vector3 GrabWorldPosition;

        public ControllerPointerState(XRNode node, string handName)
        {
            Node = node;
            HandName = handName;
        }
    }

    private sealed class MenuCanvasSnapshot
    {
        public Canvas Canvas = null!;
        public Transform? Parent;
        public RenderMode RenderMode;
        public Camera? WorldCamera;
        public Vector3 LocalPosition;
        public Quaternion LocalRotation;
        public Vector3 LocalScale;
    }

    private sealed class HudCanvasSnapshot
    {
        public Canvas Canvas = null!;
        public RectTransform Rect = null!;
        public Camera Camera = null!;
        public Camera UiCamera = null!;
        public int OriginalCullingMask;
        public int AppliedCullingMask;
        public RenderMode RenderMode;
        public Camera? WorldCamera;
        public Vector3 LocalPosition;
        public Quaternion LocalRotation;
        public Vector3 LocalScale;
        public Vector2 AnchorMin;
        public Vector2 AnchorMax;
        public Vector2 SizeDelta;
        public Vector2 OriginalSize;
    }

    private sealed class OutlineCacheEntry
    {
        public readonly List<OutlineCustomPass> Outlines = new List<OutlineCustomPass>();
        public float RetryAt;
    }

    private readonly List<MenuCanvasSnapshot> _menuCanvases = new List<MenuCanvasSnapshot>();
    private readonly List<OutlineCustomPass> _enabledCabOutlines = new List<OutlineCustomPass>();
    private readonly HashSet<OutlineCustomPass> _desiredCabOutlines = new HashSet<OutlineCustomPass>();
    private readonly Dictionary<GameObject, OutlineCacheEntry> _outlineCache =
        new Dictionary<GameObject, OutlineCacheEntry>();
    private Il2CppArrayBase<CabinOutliner>? _cabOutliners;
    private float _nextOutlinerScan;
    private readonly Il2CppReferenceArray<Collider> _nearbyColliders = new Il2CppReferenceArray<Collider>(128);
    private readonly Dictionary<Collider, WasmScreen> _touchscreens = new Dictionary<Collider, WasmScreen>();
    private float _nextTouchscreenScan;
    private readonly Il2CppSystem.Collections.Generic.List<RaycastResult> _hudRaycastResults =
        new Il2CppSystem.Collections.Generic.List<RaycastResult>();
    private EventSystem? _mouseRaycastEventSystem;
    private PointerEventData? _mouseRaycastEventData;
    private readonly ControllerPointerState _leftController =
        new ControllerPointerState(XRNode.LeftHand, "left");
    private readonly ControllerPointerState _rightController =
        new ControllerPointerState(XRNode.RightHand, "right");
    private readonly ControllerPointerState _mouseAim =
        new ControllerPointerState(XRNode.CenterEye, "mouse");
    private InteractionMode _interactionMode = InteractionMode.Reach;
    private float _nextHighlightWarning;
    private bool _overlapCapacityLogged;
    private bool _markerShaderWarningLogged;
    private bool _rayShaderWarningLogged;
    private Camera? _camera;
    private Transform? _parent;
    private NaturalCameraMover? _leanMover;
    private Vector3 _leanOffset;
    private bool _invalidLeanLogged;
    private bool _invalidLeanScaleLogged;
    private bool _invalidCabControlSensitivityLogged;
    private bool _menuMode;
    private float _nextMenuScan;
    private Vector3 _menuOrigin;
    private Quaternion _menuRotation;
    private GameObject? _menuBackground;
    private Material? _menuBackgroundMaterial;
    private Material? _menuBackgroundSource;
    private bool _menuBackgroundUnsupportedLogged;
    private GameObject? _menuPointer;
    private Canvas? _pointerCanvas;
    private bool _menuCursorCaptured;
    private CursorLockMode _menuPreviousCursorLock;
    private bool _menuPreviousCursorVisible;
    private bool _missingMenuMouseLogged;
    private bool _invalidMenuScaleLogged;
    private bool _missingMenuControllerLogged;
    private bool _hasMenuControllerPose;
    private Vector3 _menuControllerPosition;
    private Quaternion _menuControllerRotation;
    private HudCanvasSnapshot? _hudCanvas;
    private float _nextHudScan;
    private bool _unsupportedHudLogged;
    private bool _invalidHudDistanceLogged;
    private bool _invalidHudScaleLogged;
    private bool _missingHudVisibilityLogged;
    private Sprite? _hudPointerSprite;
    private Texture2D? _hudPointerTexture;
    private Vector3 _basePosition;
    private Quaternion _baseRotation;
    private Vector3 _lastAppliedPosition;
    private Quaternion _lastAppliedRotation;
    private Vector3 _referencePosition;
    private Quaternion _referenceRotation;
    private Quaternion _referenceYaw;
    private Vector3 _filteredPosition;
    private Quaternion _filteredRotation;
    private bool _hasAppliedPose;
    private bool _latePoseActive;
    private bool _latePoseInvalidLogged;
    private int _framesWithoutLatePose;
    private bool _missingLatePoseLogged;
    private int _poseFrame = -1;
    private Vector3 _sampledPosition;
    private Quaternion _sampledRotation;
    private UnityEngine.Events.UnityAction? _beforeRenderCallback;
    private Keyboard? _controllerKeyboard;
    private Keyboard? _physicalKeyboard;
    private Il2CppSystem.Action? _afterInputUpdate;
    private int _controllerKeyMask = -1;
    private float _controllerTurn;
    private bool _invalidPoseLogged;
    private bool _mouseCaptured;
    private bool _modeButtonArmed;
    private bool _missingModeButtonLogged;
    private bool _mouseModeCursorCaptured;
    private CursorLockMode _mouseModePreviousLock;
    private bool _mouseModePreviousVisible;
    private CursorLockMode _previousCursorLock;
    private bool _previousCursorVisible;
    private bool _hasFreeCursorState;
    private CursorLockMode _freeCursorLock;
    private bool _freeCursorVisible;
    private bool _measuring;
    private bool _hasMeasurement;
    private float _measurementStart;
    private int _measurementFrames;
    private float _totalFrameTime;
    private float _maxFrameTime;
    private float _maxHeadAngle;
    private float _maxHeadDistance;
    private float _maxParentAngle;
    private float _maxParentDistance;
    private float _maxCameraOverwriteAngle;
    private float _maxCameraOverwriteDistance;
    private int _cameraOverwriteFrames;
    private int _movementKeyFrames;
    private int _interactionTimingFrames;
    private long _pointerTicksTotal;
    private long _pointerTicksMax;
    private long _highlightTicksTotal;
    private long _highlightTicksMax;
    private long _collectTicksTotal;
    private long _collectTicksMax;
    private long _applyTicksTotal;
    private long _applyTicksMax;
    private int _framesOver90HzBudget;
    private int _framesOver72HzBudget;
    private int _beforeRenderSamples;
    private int _beforeRenderInvalidPoses;
    private float _maxLatePoseAngle;
    private float _maxLatePoseDistance;
    private float _maxBeforeRenderOverwriteAngle;
    private float _maxBeforeRenderOverwriteDistance;
    private Vector3 _measurementHeadPosition;
    private Quaternion _measurementHeadRotation;
    private Vector3 _measurementParentPosition;
    private Quaternion _measurementParentRotation;

    public SimRailVrHeadTrackingBehaviour(IntPtr pointer) : base(pointer) { }

    public void OnEnable()
    {
        _afterInputUpdate = DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(RestorePhysicalKeyboard));
        InputSystem.add_onAfterUpdate(_afterInputUpdate);
        _latePoseActive = SimRailVrHeadTrackingPlugin.LatePoseUpdate.Value;
        if (_latePoseActive && SimRailVrHeadTrackingPlugin.SmoothingSeconds.Value > 0f)
        {
            _latePoseActive = false;
            SimRailVrHeadTrackingPlugin.Logger.LogWarning("Late pose update requires SmoothingSeconds = 0; using the normal update.");
        }
        _latePoseInvalidLogged = false;
        _framesWithoutLatePose = 0;
        _missingLatePoseLogged = false;
        _beforeRenderCallback = DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(new Action(BeforeRender));
        Application.add_onBeforeRender(_beforeRenderCallback);
    }

    public void Update()
    {
        if (_hudCanvas != null)
            EnsureHudCameraMask(_hudCanvas);
        UpdateControllerMovement();
    }

    public void LateUpdate()
    {
        var camera = Camera.main;
        var controller = MainCameraController.GetControllerInstance();
        if (camera == null || !camera.stereoEnabled)
        {
            _modeButtonArmed = false;
            ReleaseCamera();
            ReleaseMouse();
            return;
        }

        var position = InputTracking.GetLocalPosition(XRNode.CenterEye);
        var rotation = InputTracking.GetLocalRotation(XRNode.CenterEye);
        if (!IsValidPose(position, rotation))
        {
            _modeButtonArmed = false;
            if (!_invalidPoseLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("XR center-eye pose unavailable; head tracking is paused.");
                _invalidPoseLogged = true;
            }
            ReleaseMouse();
            ClearCabHighlight();
            return;
        }
        _invalidPoseLogged = false;

        var transform = camera.transform;
        var menuMode = controller == null;
        if (_camera != camera || _parent != transform.parent || _menuMode != menuMode)
        {
            ReleaseCamera();
            _camera = camera;
            _parent = transform.parent;
            _leanMover = menuMode ? null : camera.GetComponentInParent<NaturalCameraMover>();
            _menuMode = menuMode;
            _basePosition = transform.localPosition;
            _baseRotation = transform.localRotation;
            _menuOrigin = transform.position;
            _menuRotation = transform.rotation;
            _nextMenuScan = 0f;
            Recenter(position, rotation);
            SimRailVrHeadTrackingPlugin.Logger.LogInfo($"Tracking {(menuMode ? "menu" : "gameplay")} camera '{camera.name}'.");
        }
        if (_latePoseActive)
        {
            _framesWithoutLatePose++;
            if (_framesWithoutLatePose >= 120 && !_missingLatePoseLogged)
            {
                _missingLatePoseLogged = true;
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("No valid before-render pose received for 120 frames; using the normal pose while retrying.");
            }
        }

        var keyboard = Keyboard.current;
        var shiftPressed = keyboard != null &&
            (keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed);
        var ctrlPressed = keyboard != null &&
            (keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed);
        var controllerModePressed = PollInteractionModeButton(
            Application.isFocused && !menuMode && !InGameMenuBehaviour.IsAnyMenuOpened);
        if (Application.isFocused && keyboard != null &&
            WasPressed(keyboard, SimRailVrHeadTrackingPlugin.MeasurementKey.Value) && shiftPressed)
        {
            if (_measuring)
                EndMeasurement("stopped by measurement hotkey");
            else
                StartMeasurement();
        }
        if (Application.isFocused && !menuMode &&
            (controllerModePressed || (keyboard != null && !shiftPressed && !ctrlPressed &&
            WasPressed(keyboard, SimRailVrHeadTrackingPlugin.InteractionModeKey.Value))))
        {
            var mouse = Mouse.current;
            if (!InGameMenuBehaviour.IsAnyMenuOpened &&
                (mouse == null || (!mouse.leftButton.isPressed && !mouse.rightButton.isPressed)))
                CycleInteractionMode();
            else
                SimRailVrHeadTrackingPlugin.Logger.LogInfo("Release mouse buttons and close menus before switching interaction mode.");
        }
        if (Application.isFocused && keyboard != null &&
            WasPressed(keyboard, SimRailVrHeadTrackingPlugin.LatePoseToggleKey.Value) && ctrlPressed)
        {
            if (!_latePoseActive && SimRailVrHeadTrackingPlugin.SmoothingSeconds.Value > 0f)
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Late pose update requires SmoothingSeconds = 0.");
            else
            {
                if (_measuring)
                    EndMeasurement("late pose mode changed");
                _latePoseActive = !_latePoseActive;
                _latePoseInvalidLogged = false;
                _framesWithoutLatePose = 0;
                _missingLatePoseLogged = false;
                SimRailVrHeadTrackingPlugin.Logger.LogInfo($"Late pose update {(_latePoseActive ? "enabled" : "disabled")}.");
            }
            FilterPose(position, rotation);
        }
        else if (Application.isFocused && keyboard != null &&
            WasPressed(keyboard, SimRailVrHeadTrackingPlugin.RecenterKey.Value) && !ctrlPressed)
        {
            Recenter(position, rotation);
            SimRailVrHeadTrackingPlugin.Logger.LogInfo("Head tracking recentered.");
        }
        else
        {
            FilterPose(position, rotation);
        }

        if (_measuring)
            MeasureFrame(transform, position, rotation);

        if (menuMode)
        {
            ReleaseMouse();
            if (Time.unscaledTime >= _nextMenuScan)
            {
                _nextMenuScan = Time.unscaledTime + 1f;
                AnchorMenuCanvases(camera);
            }
        }
        else
        {
            UpdateMouse();
            if (Application.isFocused && !InGameMenuBehaviour.IsAnyMenuOpened &&
                controller != null && _controllerTurn != 0f)
                controller.Rotate(_controllerTurn * TurnDegreesPerSecond * Time.unscaledDeltaTime, 0f);
            if (!SimRailVrHeadTrackingPlugin.GameplayHudEnabled.Value)
            {
                if (_hudCanvas != null)
                    RestoreGameplayHud();
            }
            else if (Time.unscaledTime >= _nextHudScan)
            {
                _nextHudScan = Time.unscaledTime + 1f;
                FindGameplayHud(camera);
            }
        }
        UpdateLeanOffset();
        ApplyPose(transform, _filteredPosition, _filteredRotation);
        _sampledPosition = position;
        _sampledRotation = rotation;
        _poseFrame = Time.frameCount;
        if (menuMode)
        {
            UpdateMenuBackground(camera);
            UpdateMenuPointer(camera);
            UpdateControllerMenu(camera, _filteredPosition, _filteredRotation);
        }
        else
        {
            UpdateGameplayHud(camera);
            UpdateControllerInteractions(camera, _filteredPosition, _filteredRotation);
            UpdateMouseAimPointer(camera);
        }
    }

    private void ApplyPose(Transform transform, Vector3 position, Quaternion rotation)
    {
        var headOffset = Quaternion.Inverse(_referenceYaw) * (position - _referencePosition);
        var headRotation = Quaternion.Inverse(_referenceRotation) * rotation;
        _lastAppliedPosition = _basePosition + _leanOffset + _baseRotation * headOffset;
        _lastAppliedRotation = _baseRotation * headRotation;
        transform.localPosition = _lastAppliedPosition;
        transform.localRotation = _lastAppliedRotation;
        _hasAppliedPose = true;
    }

    private void UpdateLeanOffset()
    {
        _leanOffset = Vector3.zero;
        if (_menuMode || _parent == null || _leanMover == null || !_leanMover.isActiveAndEnabled ||
            _leanMover.LeanStateMachine == null || _leanMover.LeanStateMachine.sitPoint == null)
            return;

        var offset = _leanMover.LeanStateMachine.CurrentCameraOffset;
        if (!Finite(offset.x) || !Finite(offset.y) || !Finite(offset.z))
        {
            if (!_invalidLeanLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Native lean offset is invalid; skipping the offset.");
                _invalidLeanLogged = true;
            }
            return;
        }
        _invalidLeanLogged = false;
        var scale = SimRailVrHeadTrackingPlugin.LeanScale.Value;
        if (!Finite(scale))
        {
            if (!_invalidLeanScaleLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("LeanScale is invalid; virtual leaning is disabled.");
                _invalidLeanScaleLogged = true;
            }
            return;
        }
        _invalidLeanScaleLogged = false;
        _leanOffset = _parent.InverseTransformVector(_leanMover.transform.TransformVector(offset)) *
            Mathf.Clamp(scale, 0f, 1f);
    }

    public void OnDisable()
    {
        if (_afterInputUpdate != null)
        {
            InputSystem.remove_onAfterUpdate(_afterInputUpdate);
            _afterInputUpdate = null;
        }
        if (_beforeRenderCallback != null)
        {
            Application.remove_onBeforeRender(_beforeRenderCallback);
            _beforeRenderCallback = null;
        }
        ReleaseMouse();
        ReleaseCamera();
        if (_hudPointerSprite != null)
            UnityEngine.Object.Destroy(_hudPointerSprite);
        if (_hudPointerTexture != null)
            UnityEngine.Object.Destroy(_hudPointerTexture);
        _hudPointerSprite = null;
        _hudPointerTexture = null;
    }

    private void BeforeRender()
    {
        if (!_menuMode && _hudCanvas != null && _camera != null && Camera.main == _camera)
            EnsureHudCameraMask(_hudCanvas);
        if ((!_latePoseActive && !_measuring) || _invalidPoseLogged ||
            _camera == null || !_hasAppliedPose || _poseFrame != Time.frameCount ||
            Camera.main != _camera || !_camera.stereoEnabled || _camera.transform.parent != _parent)
            return;

        var position = InputTracking.GetLocalPosition(XRNode.CenterEye);
        var rotation = InputTracking.GetLocalRotation(XRNode.CenterEye);
        if (!IsValidPose(position, rotation))
        {
            if (_measuring)
                _beforeRenderInvalidPoses++;
            if (_latePoseActive && !_latePoseInvalidLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Before-render XR pose unavailable; retaining the normal camera pose.");
                _latePoseInvalidLogged = true;
            }
            return;
        }
        _latePoseInvalidLogged = false;
        if (_latePoseActive)
        {
            _framesWithoutLatePose = 0;
            if (_missingLatePoseLogged)
            {
                _missingLatePoseLogged = false;
                SimRailVrHeadTrackingPlugin.Logger.LogInfo("Before-render pose updates resumed.");
            }
        }
        var transform = _camera.transform;
        if (_measuring)
        {
            _beforeRenderSamples++;
            _maxLatePoseAngle = Mathf.Max(_maxLatePoseAngle, Quaternion.Angle(_sampledRotation, rotation));
            _maxLatePoseDistance = Mathf.Max(_maxLatePoseDistance, (position - _sampledPosition).magnitude);
            _maxBeforeRenderOverwriteAngle = Mathf.Max(_maxBeforeRenderOverwriteAngle,
                Quaternion.Angle(transform.localRotation, _lastAppliedRotation));
            _maxBeforeRenderOverwriteDistance = Mathf.Max(_maxBeforeRenderOverwriteDistance,
                (transform.localPosition - _lastAppliedPosition).magnitude);
        }
        if (_latePoseActive && SimRailVrHeadTrackingPlugin.SmoothingSeconds.Value <= 0f)
        {
            ApplyPose(transform, position, rotation);
            if (!_menuMode)
            {
                UpdateGameplayHud(_camera);
                UpdateMouseAimPointer(_camera);
            }
            var mouse = Mouse.current;
            var pointer = _menuPointer;
            if (_menuMode && Application.isFocused && mouse != null &&
                pointer != null && _pointerCanvas != null && _pointerCanvas.isActiveAndEnabled)
                PositionMenuPointer(_camera, _pointerCanvas, mouse, pointer);
        }
    }

    private void FilterPose(Vector3 position, Quaternion rotation)
    {
        var delta = Mathf.Max(Time.unscaledDeltaTime, 0f);
        var smoothing = Mathf.Clamp(SimRailVrHeadTrackingPlugin.SmoothingSeconds.Value, 0f, 0.1f);
        var alpha = smoothing <= 0f ? 1f : 1f - Mathf.Exp(-delta / smoothing);
        _filteredPosition = Vector3.Lerp(_filteredPosition, position, alpha);
        _filteredRotation = Quaternion.Slerp(_filteredRotation, rotation, alpha);
    }

    private void Recenter(Vector3 position, Quaternion rotation)
    {
        _referencePosition = position;
        _referenceRotation = rotation;
        _referenceYaw = Quaternion.Euler(0f, rotation.eulerAngles.y, 0f);
        _filteredPosition = position;
        _filteredRotation = rotation;
    }

    private void CycleInteractionMode()
    {
        ClearCabHighlight();
        DestroyAimMarker(_leftController);
        DestroyAimMarker(_rightController);
        DestroyAimMarker(_mouseAim);
        DestroyAimRay(_leftController);
        DestroyAimRay(_rightController);
        _leftController.HasAimPose = false;
        _rightController.HasAimPose = false;
        _leftController.TriggerNeedsRelease = true;
        _rightController.TriggerNeedsRelease = true;
        ReleaseMouse();
        ReleaseMouseModeCursor();
        _interactionMode = _interactionMode == InteractionMode.Reach
            ? InteractionMode.ControllerPointing
            : _interactionMode == InteractionMode.ControllerPointing ? InteractionMode.Mouse : InteractionMode.Reach;
        SimRailVrHeadTrackingPlugin.Logger.LogInfo($"Gameplay interaction mode: {_interactionMode}.");
    }

    private bool PollInteractionModeButton(bool active)
    {
        if (!active)
        {
            _modeButtonArmed = false;
            return false;
        }

        var device = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        if (!device.isValid)
        {
            _modeButtonArmed = false;
            return false;
        }
        if (!InputDevices.TryGetFeatureValue_bool(device.deviceId, "PrimaryButton", out bool pressed))
        {
            _modeButtonArmed = false;
            if (!_missingModeButtonLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("XR primary button unavailable for the right controller; use the interaction mode key.");
                _missingModeButtonLogged = true;
            }
            return false;
        }
        _missingModeButtonLogged = false;
        if (!pressed)
        {
            _modeButtonArmed = true;
            return false;
        }
        var wasArmed = _modeButtonArmed;
        _modeButtonArmed = false;
        return wasArmed;
    }

    private void UpdateMouse()
    {
        var mouse = Mouse.current;
        if (!Application.isFocused || mouse == null)
        {
            ReleaseMouse();
            ReleaseMouseModeCursor();
            _hasFreeCursorState = false;
            return;
        }
        if (!mouse.rightButton.isPressed)
        {
            ReleaseMouse();
            if (_interactionMode == InteractionMode.Mouse && !InGameMenuBehaviour.IsAnyMenuOpened)
            {
                if (!_mouseModeCursorCaptured)
                {
                    _mouseModePreviousLock = Cursor.lockState;
                    _mouseModePreviousVisible = Cursor.visible;
                    _mouseModeCursorCaptured = true;
                }
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            else
                ReleaseMouseModeCursor();
            _freeCursorLock = Cursor.lockState;
            _freeCursorVisible = Cursor.visible;
            _hasFreeCursorState = true;
            return;
        }

        if (!_mouseCaptured)
        {
            _previousCursorLock = _hasFreeCursorState ? _freeCursorLock : Cursor.lockState;
            _previousCursorVisible = _hasFreeCursorState ? _freeCursorVisible : Cursor.visible;
            _mouseCaptured = true;
        }
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    private void ReleaseMouse()
    {
        if (!_mouseCaptured)
            return;
        Cursor.lockState = _previousCursorLock;
        Cursor.visible = _previousCursorVisible;
        _mouseCaptured = false;
    }

    private void ReleaseMouseModeCursor()
    {
        if (!_mouseModeCursorCaptured)
            return;
        Cursor.lockState = _mouseModePreviousLock;
        Cursor.visible = _mouseModePreviousVisible;
        _mouseModeCursorCaptured = false;
    }

    private void ReleaseCamera()
    {
        if (_measuring)
            EndMeasurement("camera changed or tracking stopped");
        _modeButtonArmed = false;
        ReleaseMouse();
        ClearCabHighlight();
        _outlineCache.Clear();
        _touchscreens.Clear();
        _nextTouchscreenScan = 0f;
        _cabOutliners = null;
        _nextOutlinerScan = 0f;
        ReleaseControllerKeyboard();
        DestroyControllerMarker(_leftController);
        DestroyControllerMarker(_rightController);
        DestroyAimMarker(_leftController);
        DestroyAimMarker(_rightController);
        DestroyAimMarker(_mouseAim);
        DestroyAimRay(_leftController);
        DestroyAimRay(_rightController);
        _leftController.HasAimPose = false;
        _rightController.HasAimPose = false;
        ReleaseMouseModeCursor();
        RestoreMenuBackground();
        ReleaseMenuPointer();
        RestoreMenuCanvases();
        RestoreGameplayHud();
        if (_camera != null && _hasAppliedPose)
        {
            var transform = _camera.transform;
            if ((transform.localPosition - _lastAppliedPosition).sqrMagnitude < 0.000001f &&
                Quaternion.Angle(transform.localRotation, _lastAppliedRotation) < 0.01f)
            {
                transform.localPosition = _basePosition;
                transform.localRotation = _baseRotation;
            }
        }
        _camera = null;
        _parent = null;
        _leanMover = null;
        _leanOffset = Vector3.zero;
        _invalidLeanLogged = false;
        _invalidLeanScaleLogged = false;
        _hasAppliedPose = false;
        _poseFrame = -1;
        _framesWithoutLatePose = 0;
        _missingLatePoseLogged = false;
        _hasFreeCursorState = false;
        _hasMenuControllerPose = false;
        _mouseRaycastEventSystem = null;
        _mouseRaycastEventData = null;
    }

    private void UpdateControllerMovement()
    {
        if (!Application.isFocused || _camera == null || _menuMode || _invalidPoseLogged ||
            InGameMenuBehaviour.IsAnyMenuOpened)
        {
            ReleaseControllerKeyboard();
            return;
        }

        var mask = ControllerKeyMask(_leftController, true) | ControllerKeyMask(_rightController, false);
        if (_controllerKeyboard == null && mask == 0)
            return;
        if (_controllerKeyboard == null)
        {
            _physicalKeyboard = Keyboard.current;
            _controllerKeyboard = InputSystem.AddDevice<Keyboard>("SimRail VR controller keyboard");
            RestorePhysicalKeyboard();
            _controllerKeyMask = -1;
        }
        if (mask == _controllerKeyMask)
            return;

        QueueControllerKeyboardState(_controllerKeyboard, mask);
        _controllerKeyMask = mask;
    }

    private static unsafe void QueueControllerKeyboardState(Keyboard keyboard, int mask)
    {
        var state = new byte[KeyboardState.kSizeInBytes];
        SetControllerKey(state, Key.W, (mask & 1) != 0);
        SetControllerKey(state, Key.S, (mask & 2) != 0);
        SetControllerKey(state, Key.A, (mask & 4) != 0);
        SetControllerKey(state, Key.D, (mask & 8) != 0);
        SetControllerKey(state, Key.X, (mask & 16) != 0);
        SetControllerKey(state, Key.Space, (mask & 32) != 0);
        SetControllerKey(state, Key.LeftShift, (mask & 64) != 0);
        SetControllerKey(state, Key.E, (mask & 128) != 0);

        // IL2CPP's generated KeyboardState truncates its fixed buffer; write the full native state event instead.
        const int headerSize = 24;
        var size = headerSize + state.Length;
        if (size > ushort.MaxValue || keyboard.deviceId < 0 || keyboard.deviceId > ushort.MaxValue)
            throw new InvalidOperationException("Controller keyboard event has an unsupported size or device ID.");
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt32(memory, 0, StateEvent.Type);
            Marshal.WriteInt16(memory, 4, unchecked((short)size));
            Marshal.WriteInt16(memory, 6, unchecked((short)keyboard.deviceId));
            Marshal.WriteInt64(memory, 8, BitConverter.DoubleToInt64Bits(InputState.currentTime));
            Marshal.WriteInt32(memory, 16, 0);
            Marshal.WriteInt32(memory, 20, KeyboardState.Format.m_Code);
            Marshal.Copy(state, 0, IntPtr.Add(memory, headerSize), state.Length);
            InputSystem.QueueEvent(new InputEventPtr((InputEvent*)memory.ToPointer()));
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    private static void SetControllerKey(byte[] state, Key key, bool pressed)
    {
        if (pressed)
        {
            var bit = (int)key;
            state[bit / 8] |= (byte)(1 << (bit % 8));
        }
    }

    private int ControllerKeyMask(ControllerPointerState pointer, bool movement)
    {
        var device = InputDevices.GetDeviceAtXRNode(pointer.Node);
        if (!device.isValid)
        {
            if (!movement)
                _controllerTurn = 0f;
            return 0;
        }
        var mask = 0;
        if (InputDevices.TryGetFeatureValue_Vector2f(device.deviceId, "Primary2DAxis", out Vector2 stick))
        {
            pointer.MissingStickLogged = false;
            if (movement)
            {
                if (stick.y > 0.5f) mask |= 1;
                if (stick.y < -0.5f) mask |= 2;
                if (stick.x < -0.5f) mask |= 4;
                if (stick.x > 0.5f) mask |= 8;
            }
            else
                _controllerTurn = Finite(stick.x) && Mathf.Abs(stick.x) > 0.25f
                    ? Mathf.Clamp(stick.x, -1f, 1f) : 0f;
        }
        else if (!pointer.MissingStickLogged)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogWarning($"XR joystick unavailable for the {pointer.HandName} controller.");
            pointer.MissingStickLogged = true;
        }
        if (!movement && pointer.MissingStickLogged)
            _controllerTurn = 0f;
        if (InputDevices.TryGetFeatureValue_bool(device.deviceId, "GripButton", out bool gripPressed))
        {
            pointer.MissingGripButtonLogged = false;
            if (gripPressed) mask |= movement ? 64 : 16;
        }
        else if (!pointer.MissingGripButtonLogged)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogWarning($"XR grip button unavailable for the {pointer.HandName} controller.");
            pointer.MissingGripButtonLogged = true;
        }
        if (InputDevices.TryGetFeatureValue_bool(device.deviceId, "Primary2DAxisClick", out bool pressed))
        {
            pointer.MissingStickButtonLogged = false;
            if (pressed) mask |= 32;
        }
        else if (!pointer.MissingStickButtonLogged)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogWarning($"XR joystick press unavailable for the {pointer.HandName} controller.");
            pointer.MissingStickButtonLogged = true;
        }
        if (movement)
        {
            if (InputDevices.TryGetFeatureValue_bool(device.deviceId, "PrimaryButton", out bool primaryPressed))
            {
                pointer.MissingPrimaryButtonLogged = false;
                if (primaryPressed) mask |= 128;
            }
            else if (!pointer.MissingPrimaryButtonLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("XR primary button unavailable for the left controller; use the E key.");
                pointer.MissingPrimaryButtonLogged = true;
            }
        }
        return mask;
    }

    private void RestorePhysicalKeyboard()
    {
        if (_controllerKeyboard == null)
            return;
        var current = Keyboard.current;
        if (current != null && current != _controllerKeyboard)
            _physicalKeyboard = current;
        else if (_physicalKeyboard != null && _physicalKeyboard.added)
            _physicalKeyboard.MakeCurrent();
    }

    private void ReleaseControllerKeyboard()
    {
        _controllerTurn = 0f;
        if (_controllerKeyboard == null)
            return;
        InputSystem.RemoveDevice(_controllerKeyboard);
        _controllerKeyboard = null;
        _controllerKeyMask = -1;
        if (_physicalKeyboard != null && _physicalKeyboard.added)
            _physicalKeyboard.MakeCurrent();
        _physicalKeyboard = null;
    }

    private void UpdateControllerInteractions(Camera camera, Vector3 headPosition, Quaternion headRotation)
    {
        if (!Application.isFocused || _menuMode || Camera.main != camera ||
            InGameMenuBehaviour.IsAnyMenuOpened)
        {
            ClearCabHighlight();
            return;
        }

        if (_interactionMode == InteractionMode.Mouse)
        {
            UpdateMouseCabHighlight();
            return;
        }

        var raycaster = CameraOnMouseRaycast.Instance;
        if (raycaster != null && !CameraOnMouseRaycast.IsEnabled())
            raycaster = null;
        var pointerStart = _measuring ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        UpdateControllerPointer(_leftController, camera, headPosition, headRotation, raycaster);
        UpdateControllerPointer(_rightController, camera, headPosition, headRotation, raycaster);
        var pointerEnd = _measuring ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        UpdateControllerHoverStates();
        ProcessControllerActivation(_leftController, _rightController, headRotation);
        ProcessControllerActivation(_rightController, _leftController, headRotation);
        UpdateHeldControllerInputs();
        var highlightStart = _measuring ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        UpdateControllerHighlights();
        if (_measuring)
        {
            var highlightEnd = System.Diagnostics.Stopwatch.GetTimestamp();
            var pointerTicks = pointerEnd - pointerStart;
            var highlightTicks = highlightEnd - highlightStart;
            _interactionTimingFrames++;
            _pointerTicksTotal += pointerTicks;
            _highlightTicksTotal += highlightTicks;
            _pointerTicksMax = Math.Max(_pointerTicksMax, pointerTicks);
            _highlightTicksMax = Math.Max(_highlightTicksMax, highlightTicks);
        }
    }

    private void UpdateControllerPointer(
        ControllerPointerState pointer,
        Camera camera,
        Vector3 headPosition,
        Quaternion headRotation,
        CameraOnMouseRaycast? raycaster)
    {
        pointer.PreviousControlTarget = pointer.ControlTarget;
        pointer.PreviousTriggerTarget = pointer.TriggerTarget;
        pointer.PreviousTarget = pointer.Target;
        pointer.ControlTarget = null;
        pointer.TriggerTarget = null;
        pointer.TouchTarget = null;
        pointer.TriggerPressedThisFrame = false;
        pointer.HudConsumed = false;

        var device = InputDevices.GetDeviceAtXRNode(pointer.Node);
        if (!device.isValid)
        {
            ResetControllerHud(pointer);
            HideControllerMarker(pointer);
            HideAimMarker(pointer);
            HideAimRay(pointer);
            pointer.HasAimPose = false;
            pointer.TriggerNeedsRelease |= pointer.TriggerPressed;
            if (!pointer.MissingDeviceLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning(
                    $"No valid XR device found for the {pointer.HandName} controller.");
                pointer.MissingDeviceLogged = true;
            }
            return;
        }
        if (pointer.MissingDeviceLogged)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogInfo(
                $"XR device connected for the {pointer.HandName} controller.");
            pointer.MissingDeviceLogged = false;
        }

        // The generated InputFeatureUsage<T> wrappers can be collected in the IL2CPP domain.
        if (!InputDevices.TryGetFeatureValue_Vector3f(device.deviceId, "DevicePosition", out Vector3 localPosition) ||
            !InputDevices.TryGetFeatureValue_Quaternionf(device.deviceId, "DeviceRotation", out Quaternion localRotation) ||
            !IsValidControllerPose(localPosition, localRotation))
        {
            ResetControllerHud(pointer);
            HideControllerMarker(pointer);
            HideAimMarker(pointer);
            HideAimRay(pointer);
            pointer.HasAimPose = false;
            pointer.TriggerNeedsRelease |= pointer.TriggerPressed;
            if (!pointer.MissingPoseLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning(
                    $"XR pose unavailable for the {pointer.HandName} controller.");
                pointer.MissingPoseLogged = true;
            }
            return;
        }
        pointer.MissingPoseLogged = false;

        if (InputDevices.TryGetFeatureValue_bool(device.deviceId, "TriggerButton", out bool triggerPressed))
        {
            if (!triggerPressed)
                pointer.TriggerNeedsRelease = false;
            pointer.TriggerPressedThisFrame = triggerPressed && !pointer.TriggerNeedsRelease;
            pointer.MissingTriggerLogged = false;
        }
        else
        {
            ResetControllerHud(pointer);
            pointer.TriggerNeedsRelease |= pointer.TriggerPressed;
            if (!pointer.MissingTriggerLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning(
                    $"XR trigger input unavailable for the {pointer.HandName} controller; reaching still works.");
                pointer.MissingTriggerLogged = true;
            }
        }

        var aimPosition = localPosition;
        var aimRotation = localRotation;
        if (_interactionMode == InteractionMode.ControllerPointing)
        {
            if (!pointer.HasAimPose)
            {
                pointer.AimLocalPosition = localPosition;
                pointer.AimLocalRotation = localRotation;
                pointer.HasAimPose = true;
            }
            else
            {
                var alpha = 1f - Mathf.Exp(-Mathf.Max(Time.unscaledDeltaTime, 0f) / ControllerAimSmoothingSeconds);
                pointer.AimLocalPosition = Vector3.Lerp(pointer.AimLocalPosition, localPosition, alpha);
                pointer.AimLocalRotation = Quaternion.Slerp(pointer.AimLocalRotation, localRotation, alpha);
            }
            aimPosition = pointer.AimLocalPosition;
            aimRotation = pointer.AimLocalRotation;
        }
        var trackingToWorld = camera.transform.rotation * Quaternion.Inverse(headRotation);
        var origin = camera.transform.position + trackingToWorld * (aimPosition - headPosition);
        var direction = trackingToWorld * aimRotation * Vector3.forward;
        pointer.LocalPosition = localPosition;
        pointer.TrackingToWorld = trackingToWorld;
        pointer.GrabWorldPosition = origin;
        if (_interactionMode == InteractionMode.Reach)
            UpdateControllerMarker(pointer, camera, origin, trackingToWorld * localRotation);
        else
            HideControllerMarker(pointer);
        var cursorScreen = camera.WorldToScreenPoint(origin);
        pointer.ScreenPosition = new Vector2(cursorScreen.x, cursorScreen.y);

        if (pointer.HeldControl != null || pointer.HeldTouchscreen != null)
            ResetControllerHud(pointer);
        else if (UpdateControllerHud(pointer, origin, direction))
        {
            pointer.HudConsumed = true;
            if (_interactionMode == InteractionMode.ControllerPointing && _hudCanvas != null &&
                _hudCanvas.Rect != null &&
                new Plane(_hudCanvas.Rect.forward, _hudCanvas.Rect.position)
                    .Raycast(new Ray(origin, direction), out float uiDistance) && uiDistance > 0f)
            {
                HideControllerHudMarker(pointer);
                UpdateAimRay(pointer, camera, origin, origin + direction * uiDistance);
            }
            else
                HideAimRay(pointer);
            return;
        }

        if (raycaster == null)
        {
            HideAimRay(pointer);
            pointer.TriggerNeedsRelease |= pointer.TriggerPressed;
            pointer.TriggerPressedThisFrame = false;
            return;
        }

        if (pointer.HeldControl != null && pointer.TriggerPressedThisFrame)
        {
            if (pointer.HeldControl.isActiveAndEnabled)
            {
                pointer.ControlTarget = pointer.HeldControl;
                if (_interactionMode == InteractionMode.ControllerPointing)
                {
                    var heldPoint = pointer.HeldControl.transform.TransformPoint(pointer.GrabHandLocal);
                    UpdateAimRay(pointer, camera, origin, heldPoint);
                }
            }
            else
                pointer.TriggerPressedThisFrame = false;
            return;
        }

        if (_interactionMode == InteractionMode.ControllerPointing)
        {
            HideControllerHudMarker(pointer);
            var ray = new Ray(origin, direction);
            var hitPoint = ray.GetPoint(Mathf.Min(raycaster.MaxDistance, 2f));
            if (Physics.Raycast(ray, out RaycastHit hit, raycaster.MaxDistance,
                raycaster.HitMask.value, QueryTriggerInteraction.UseGlobal) && hit.collider != null)
            {
                hitPoint = hit.point;
                var touchscreen = FindTouchscreen(hit.collider);
                var control = touchscreen == null ? hit.collider.GetComponentInParent<PhysicsInteractionInput_Base>() : null;
                var trigger = control == null ? hit.collider.GetComponentInParent<MouseHittableTrigger>() : null;
                if (touchscreen != null)
                {
                    pointer.TouchTarget = touchscreen;
                    pointer.TouchPosition = hit.textureCoord;
                }
                else if (control != null && control.isActiveAndEnabled)
                    pointer.ControlTarget = control;
                else if (trigger != null && trigger.isActiveAndEnabled)
                    pointer.TriggerTarget = trigger;
            }
            pointer.GrabWorldPosition = hitPoint;
            var hitScreen = camera.WorldToScreenPoint(hitPoint);
            pointer.ScreenPosition = new Vector2(hitScreen.x, hitScreen.y);
            UpdateAimRay(pointer, camera, origin, hitPoint);
            return;
        }

        var count = Physics.OverlapSphereNonAlloc(origin, HandInteractionRadius, _nearbyColliders,
            raycaster.HitMask.value, QueryTriggerInteraction.Collide);
        if (count == _nearbyColliders.Length && !_overlapCapacityLogged)
        {
            _overlapCapacityLogged = true;
            SimRailVrHeadTrackingPlugin.Logger.LogWarning(
                "Controller proximity query reached its collider limit; some nearby controls may be missed.");
        }
        var closestDistance = HandInteractionRadius * HandInteractionRadius;
        var bestPriority = int.MaxValue;
        for (var i = 0; i < count; i++)
        {
            var collider = _nearbyColliders[i];
            if (collider == null || !collider.enabled)
                continue;
            var closest = collider.ClosestPoint(origin);
            var distance = (closest - origin).sqrMagnitude;
            if (distance > HandInteractionRadius * HandInteractionRadius)
                continue;
            var touchscreen = FindTouchscreen(collider);
            var control = touchscreen == null ? collider.GetComponentInParent<PhysicsInteractionInput_Base>() : null;
            var trigger = control == null ? collider.GetComponentInParent<MouseHittableTrigger>() : null;
            if (control != null && !control.isActiveAndEnabled)
                continue;
            if (touchscreen == null && control == null && (trigger == null || !trigger.isActiveAndEnabled))
                continue;
            // Large trigger volumes (such as the driver's seat) must not mask cab controls.
            var priority = control != null || touchscreen != null ? 0 : collider.bounds.size.sqrMagnitude > 0.25f ? 2 : 1;
            if (priority > bestPriority || (priority == bestPriority && distance > closestDistance))
                continue;
            var touchHit = new RaycastHit();
            if (touchscreen != null && !TryReachTouchscreen(collider, origin, closest, out touchHit))
                continue;
            var wasPreviousTarget = (control != null && control == pointer.PreviousControlTarget) ||
                (trigger != null && trigger == pointer.PreviousTriggerTarget);
            if (priority == bestPriority && pointer.Target != null &&
                distance >= closestDistance && !wasPreviousTarget)
                continue;

            bestPriority = priority;
            closestDistance = distance;
            pointer.ControlTarget = control;
            pointer.TriggerTarget = trigger;
            pointer.TouchTarget = touchscreen;
            if (touchscreen != null)
            {
                pointer.TriggerTarget = null;
                pointer.TouchPosition = touchHit.textureCoord;
            }
            var targetScreen = camera.WorldToScreenPoint(closest);
            pointer.ScreenPosition = new Vector2(targetScreen.x, targetScreen.y);
        }
    }

    private WasmScreen? FindTouchscreen(Collider collider)
    {
        if (Time.unscaledTime >= _nextTouchscreenScan)
        {
            _nextTouchscreenScan = Time.unscaledTime + 1f;
            _touchscreens.Clear();
            foreach (var screen in UnityEngine.Object.FindObjectsOfType<WasmScreen>())
                if (screen != null && screen.isActiveAndEnabled && screen.touchScreen != null)
                    _touchscreens[screen.touchScreen] = screen;
        }
        return _touchscreens.TryGetValue(collider, out var result) && result != null &&
            result.isActiveAndEnabled && result.dmiInstance != null ? result : null;
    }

    private static bool TryReachTouchscreen(Collider collider, Vector3 origin, Vector3 closest, out RaycastHit hit)
    {
        var direction = closest - origin;
        if (direction.sqrMagnitude > 0.00000001f)
            return collider.Raycast(new Ray(origin, direction.normalized), out hit, HandInteractionRadius + 0.01f);
        var normal = collider.transform.forward;
        return collider.Raycast(new Ray(origin + normal * HandInteractionRadius, -normal), out hit, HandInteractionRadius * 2f) ||
            collider.Raycast(new Ray(origin - normal * HandInteractionRadius, normal), out hit, HandInteractionRadius * 2f);
    }

    private void UpdateControllerMarker(
        ControllerPointerState pointer, Camera camera, Vector3 position, Quaternion rotation)
    {
        if (pointer.Marker == null)
        {
            var layer = 0;
            while (layer < 32 && (camera.cullingMask & (1 << layer)) == 0)
                layer++;
            if (layer == 32)
            {
                if (!_markerShaderWarningLogged)
                {
                    _markerShaderWarningLogged = true;
                    SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cannot display controller markers: camera has no visible layers.");
                }
                return;
            }

            var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            marker.name = $"SimRail VR {pointer.HandName} controller";
            marker.layer = layer;
            marker.transform.localScale = Vector3.one * 0.05f;
            var collider = marker.GetComponent<Collider>();
            if (collider != null)
                collider.enabled = false;

            var shader = Shader.Find("HDRP/Unlit");
            if (shader == null)
                shader = Shader.Find("Unlit/Color");
            if (shader != null)
            {
                pointer.MarkerMaterial = new Material(shader);
                var color = pointer.Node == XRNode.LeftHand
                    ? new Color(0.1f, 0.8f, 1f, 1f) : new Color(1f, 0.55f, 0.1f, 1f);
                if (pointer.MarkerMaterial.HasProperty("_UnlitColor"))
                    pointer.MarkerMaterial.SetColor("_UnlitColor", color);
                if (pointer.MarkerMaterial.HasProperty("_BaseColor"))
                    pointer.MarkerMaterial.SetColor("_BaseColor", color);
                if (pointer.MarkerMaterial.HasProperty("_Color"))
                    pointer.MarkerMaterial.SetColor("_Color", color);
                marker.GetComponent<Renderer>().sharedMaterial = pointer.MarkerMaterial;
            }
            else if (!_markerShaderWarningLogged)
            {
                _markerShaderWarningLogged = true;
                SimRailVrHeadTrackingPlugin.Logger.LogWarning(
                    "Controller marker shader unavailable; using Unity's default material.");
            }
            pointer.Marker = marker;
        }

        pointer.Marker.transform.SetPositionAndRotation(position, rotation);
        if (!pointer.Marker.activeSelf)
            pointer.Marker.SetActive(true);
    }

    private bool UpdateControllerHud(ControllerPointerState pointer, Vector3 origin, Vector3 direction)
    {
        var snapshot = _hudCanvas;
        var eventSystem = EventSystem.current;
        var mainHud = MainHUD.instance;
        if (snapshot == null || snapshot.Canvas == null || !snapshot.Canvas.isActiveAndEnabled ||
            snapshot.UiCamera == null || eventSystem == null || eventSystem.currentInputModule == null ||
            mainHud == null || !AreHudPointersVisible(mainHud))
        {
            ResetControllerHud(pointer);
            return false;
        }

        var eventData = EnsureControllerUiEventData(pointer, eventSystem);
        var rect = snapshot.Rect;
        var plane = new Plane(rect.forward, rect.position);
        var ray = new Ray(origin, direction);
        GameObject? target = null;
        var hit = new RaycastResult();
        if (plane.Raycast(ray, out float distance) && distance > 0f)
        {
            var worldPoint = ray.GetPoint(distance);
            var localPoint = rect.InverseTransformPoint(worldPoint);
            var screenPoint = snapshot.UiCamera.WorldToScreenPoint(worldPoint);
            var position = new Vector2(screenPoint.x, screenPoint.y);
            eventData.delta = position - eventData.position;
            eventData.position = position;
            if (rect.rect.Contains(new Vector2(localPoint.x, localPoint.y)))
            {
                UpdateControllerUiMarker(pointer, snapshot.Canvas, rect, localPoint,
                    Mathf.Max(1f, snapshot.OriginalSize.y / Mathf.Max(Screen.height, 1)), 2f);
                _hudRaycastResults.Clear();
                eventSystem.RaycastAll(eventData, _hudRaycastResults);
                for (var i = 0; i < _hudRaycastResults.Count; i++)
                {
                    var result = _hudRaycastResults[i];
                    var candidate = result.gameObject;
                    if (candidate == null || (candidate != snapshot.Canvas.gameObject &&
                        !candidate.transform.IsChildOf(rect)))
                        continue;
                    hit = result;
                    if (ExecuteEvents.GetEventHandler<IPointerClickHandler>(candidate) != null ||
                        ExecuteEvents.GetEventHandler<IPointerDownHandler>(candidate) != null ||
                        ExecuteEvents.GetEventHandler<IDragHandler>(candidate) != null)
                        target = candidate;
                    break;
                }
            }
            else
            {
                eventData.delta = Vector2.zero;
                HideControllerHudMarker(pointer);
            }
        }
        else
            HideControllerHudMarker(pointer);

        return ProcessControllerUiEvents(pointer, eventSystem, target, hit);
    }

    private static PointerEventData EnsureControllerUiEventData(ControllerPointerState pointer, EventSystem eventSystem)
    {
        if (pointer.HudEventSystem != eventSystem || pointer.HudEventData == null)
        {
            ResetControllerHud(pointer);
            pointer.HudEventSystem = eventSystem;
            pointer.HudEventData = new PointerEventData(eventSystem)
            {
                pointerId = pointer.Node == XRNode.LeftHand ? -101 : -102,
                button = PointerEventData.InputButton.Left
            };
        }
        return pointer.HudEventData!;
    }

    private static bool ProcessControllerUiEvents(
        ControllerPointerState pointer, EventSystem eventSystem, GameObject? target, RaycastResult hit)
    {
        var eventData = pointer.HudEventData!;
        eventData.pointerCurrentRaycast = hit;
        eventSystem.currentInputModule.HandlePointerExitAndEnter(eventData, target);
        var wasCaptured = pointer.HudCaptured;
        if (target != null && pointer.TriggerPressedThisFrame && !pointer.TriggerPressed)
        {
            eventData.eligibleForClick = true;
            eventData.pressPosition = eventData.position;
            eventData.pointerPressRaycast = hit;
            var press = ExecuteEvents.ExecuteHierarchy<IPointerDownHandler>(
                target, eventData, ExecuteEvents.pointerDownHandler);
            var click = ExecuteEvents.GetEventHandler<IPointerClickHandler>(target);
            eventData.pointerPress = press != null ? press : click;
            eventData.rawPointerPress = target;
            eventData.pointerClick = click;
            eventData.pointerDrag = ExecuteEvents.GetEventHandler<IDragHandler>(target);
            if (eventData.pointerDrag != null)
                ExecuteEvents.Execute<IInitializePotentialDragHandler>(
                    eventData.pointerDrag, eventData, ExecuteEvents.initializePotentialDrag);
            pointer.HudCaptured = true;
        }
        else if (pointer.HudCaptured && pointer.TriggerPressedThisFrame && eventData.pointerDrag != null)
        {
            var threshold = eventSystem.pixelDragThreshold;
            if (!eventData.dragging &&
                (eventData.position - eventData.pressPosition).sqrMagnitude >= threshold * threshold)
            {
                ExecuteEvents.Execute<IBeginDragHandler>(eventData.pointerDrag, eventData, ExecuteEvents.beginDragHandler);
                eventData.dragging = true;
                eventData.eligibleForClick = false;
            }
            if (eventData.dragging)
                ExecuteEvents.Execute<IDragHandler>(eventData.pointerDrag, eventData, ExecuteEvents.dragHandler);
        }
        else if (pointer.HudCaptured && !pointer.TriggerPressedThisFrame)
        {
            ReleaseControllerHudPress(pointer, target, true);
        }
        return wasCaptured || pointer.HudCaptured || target != null;
    }

    private void UpdateControllerUiMarker(
        ControllerPointerState pointer, Canvas canvas, RectTransform rect, Vector3 localPoint, float scale, float depth)
    {
        if (pointer.HudMarker == null || pointer.HudMarker.transform.parent != rect)
        {
            DestroyControllerHudMarker(pointer);
            EnsureHudPointerSprite();
            var marker = CreatePointerPart($"SimRail VR {pointer.HandName} HUD pointer", 20f, Color.black);
            marker.GetComponent<Image>().sprite = _hudPointerSprite;
            marker.transform.SetParent(rect, false);
            PutHudPointerInFront(marker, canvas);
            var color = pointer.Node == XRNode.LeftHand
                ? new Color(0.1f, 0.8f, 1f, 1f) : new Color(1f, 0.55f, 0.1f, 1f);
            var center = CreatePointerPart("Pointer center", 12f, color);
            center.GetComponent<Image>().sprite = _hudPointerSprite;
            center.transform.SetParent(marker.transform, false);
            pointer.HudMarker = marker;
        }
        var hudMarker = pointer.HudMarker!;
        hudMarker.transform.localScale = Vector3.one * scale;
        hudMarker.transform.localPosition = new Vector3(localPoint.x, localPoint.y, -depth);
        hudMarker.transform.SetAsLastSibling();
        hudMarker.SetActive(true);
    }

    private static Color ControllerPointerColor(ControllerPointerState pointer) =>
        pointer.Node == XRNode.LeftHand
            ? new Color(0.1f, 0.8f, 1f, 1f)
            : new Color(1f, 0.55f, 0.1f, 1f);

    private void UpdateMouseAimPointer(Camera camera)
    {
        var mouse = Mouse.current;
        if (_menuMode || _interactionMode != InteractionMode.Mouse || !Application.isFocused ||
            InGameMenuBehaviour.IsAnyMenuOpened || mouse == null || mouse.rightButton.isPressed ||
            Cursor.lockState == CursorLockMode.Locked || !Cursor.visible)
        {
            HideAimMarker(_mouseAim);
            return;
        }

        var position = mouse.position.ReadValue();
        var eventSystem = EventSystem.current;
        var snapshot = _hudCanvas;
        if (snapshot != null && snapshot.Canvas != null && snapshot.Canvas.isActiveAndEnabled &&
            eventSystem != null && eventSystem.currentInputModule != null)
        {
            if (_mouseRaycastEventSystem != eventSystem || _mouseRaycastEventData == null)
            {
                _mouseRaycastEventSystem = eventSystem;
                _mouseRaycastEventData = new PointerEventData(eventSystem);
            }
            _mouseRaycastEventData.position = position;
            _hudRaycastResults.Clear();
            eventSystem.RaycastAll(_mouseRaycastEventData, _hudRaycastResults);
            for (var i = 0; i < _hudRaycastResults.Count; i++)
            {
                var candidate = _hudRaycastResults[i].gameObject;
                if (candidate == null || (candidate != snapshot.Canvas.gameObject &&
                    !candidate.transform.IsChildOf(snapshot.Rect)))
                    continue;
                HideAimMarker(_mouseAim);
                return;
            }
        }

        if (_menuPointer != null && _pointerCanvas == snapshot?.Canvas)
            _menuPointer.SetActive(false);
        var ray = camera.ScreenPointToRay(position);
        var maxDistance = CameraOnMouseRaycast.Instance != null
            ? CameraOnMouseRaycast.Instance.MaxDistance : 0f;
        if (!Finite(maxDistance) || maxDistance <= 0f)
            maxDistance = 10f;
        Vector3 point;
        if (Physics.Raycast(ray, out RaycastHit hit, maxDistance,
            camera.cullingMask, QueryTriggerInteraction.Ignore) && hit.collider != null)
        {
            point = ray.GetPoint(Mathf.Max(hit.distance - 0.02f, camera.nearClipPlane + 0.1f));
        }
        else
        {
            var distance = SimRailVrHeadTrackingPlugin.GameplayHudDistance.Value;
            if (!Finite(distance) || distance <= 0f)
                distance = 1f;
            point = ray.GetPoint(Mathf.Max(distance, camera.nearClipPlane + 0.1f));
        }
        UpdateAimMarker(_mouseAim, camera, point, Color.white);
    }

    private void UpdateAimMarker(ControllerPointerState pointer, Camera camera, Vector3 hitPoint, Color color)
    {
        if (pointer.AimMarker == null)
        {
            var layer = _hudCanvas != null && _hudCanvas.Canvas != null
                ? _hudCanvas.Canvas.gameObject.layer : 0;
            if ((camera.cullingMask & (1 << layer)) == 0)
            {
                layer = 0;
                while (layer < 32 && (camera.cullingMask & (1 << layer)) == 0)
                    layer++;
                if (layer == 32)
                {
                    if (!_markerShaderWarningLogged)
                    {
                        SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cannot display an aiming cursor: camera has no visible layers.");
                        _markerShaderWarningLogged = true;
                    }
                    return;
                }
            }
            EnsureHudPointerSprite();
            var marker = CreatePointerPart($"SimRail VR {pointer.HandName} aiming pointer", 20f, Color.black);
            marker.layer = layer;
            marker.GetComponent<Image>().sprite = _hudPointerSprite;
            var canvas = marker.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            canvas.overrideSorting = true;
            if (_hudCanvas != null && _hudCanvas.Canvas != null)
                canvas.sortingLayerID = _hudCanvas.Canvas.sortingLayerID;
            canvas.sortingOrder = short.MaxValue;
            var center = CreatePointerPart("Pointer center", 12f, color);
            center.layer = layer;
            center.GetComponent<Image>().sprite = _hudPointerSprite;
            center.transform.SetParent(marker.transform, false);
            pointer.AimMarker = marker;
        }

        var toHit = hitPoint - camera.transform.position;
        var distance = toHit.magnitude;
        if (distance <= camera.nearClipPlane || !Finite(distance))
        {
            HideAimMarker(pointer);
            return;
        }
        var markerDistance = Mathf.Max(camera.nearClipPlane + 0.1f, distance);
        var markerTransform = pointer.AimMarker!.transform;
        markerTransform.position = camera.transform.position + toHit * (markerDistance / distance);
        markerTransform.rotation = camera.transform.rotation;
        markerTransform.localScale = Vector3.one * (markerDistance * 0.0005f);
        pointer.AimMarker.SetActive(true);
    }

    private void UpdateAimRay(ControllerPointerState pointer, Camera camera, Vector3 origin, Vector3 endpoint)
    {
        if (pointer.AimRay == null)
        {
            var shader = Shader.Find("HDRP/Unlit");
            if (shader == null)
                shader = Shader.Find("Unlit/Color");
            if (shader == null)
            {
                if (!_rayShaderWarningLogged)
                {
                    SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cannot display controller rays: no compatible unlit shader was found.");
                    _rayShaderWarningLogged = true;
                }
                return;
            }
            var layer = 0;
            while (layer < 32 && (camera.cullingMask & (1 << layer)) == 0)
                layer++;
            if (layer == 32)
            {
                if (!_rayShaderWarningLogged)
                {
                    SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cannot display controller rays: camera has no visible layers.");
                    _rayShaderWarningLogged = true;
                }
                return;
            }
            _rayShaderWarningLogged = false;
            var rayObject = new GameObject($"SimRail VR {pointer.HandName} controller ray");
            rayObject.layer = layer;
            var line = rayObject.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.positionCount = 2;
            line.startWidth = 0.003f;
            line.endWidth = 0.001f;
            var color = ControllerPointerColor(pointer);
            line.startColor = color;
            line.endColor = color;
            var material = new Material(shader);
            if (material.HasProperty("_UnlitColor"))
                material.SetColor("_UnlitColor", color);
            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color"))
                material.SetColor("_Color", color);
            line.sharedMaterial = material;
            pointer.AimRay = line;
            pointer.AimRayMaterial = material;
        }
        pointer.AimRay!.SetPosition(0, origin);
        pointer.AimRay.SetPosition(1, endpoint);
        pointer.AimRay.gameObject.SetActive(true);
    }

    private static void HideAimRay(ControllerPointerState pointer)
    {
        if (pointer.AimRay != null && pointer.AimRay.gameObject.activeSelf)
            pointer.AimRay.gameObject.SetActive(false);
    }

    private static void DestroyAimRay(ControllerPointerState pointer)
    {
        if (pointer.AimRay != null)
            UnityEngine.Object.Destroy(pointer.AimRay.gameObject);
        if (pointer.AimRayMaterial != null)
            UnityEngine.Object.Destroy(pointer.AimRayMaterial);
        pointer.AimRay = null;
        pointer.AimRayMaterial = null;
    }

    private static void HideAimMarker(ControllerPointerState pointer)
    {
        if (pointer.AimMarker != null && pointer.AimMarker.activeSelf)
            pointer.AimMarker.SetActive(false);
    }

    private static void DestroyAimMarker(ControllerPointerState pointer)
    {
        if (pointer.AimMarker != null)
            UnityEngine.Object.Destroy(pointer.AimMarker);
        pointer.AimMarker = null;
    }

    private static void HideControllerHudMarker(ControllerPointerState pointer)
    {
        if (pointer.HudMarker != null && pointer.HudMarker.activeSelf)
            pointer.HudMarker.SetActive(false);
    }

    private static void DestroyControllerHudMarker(ControllerPointerState pointer)
    {
        if (pointer.HudMarker != null)
            UnityEngine.Object.Destroy(pointer.HudMarker);
        pointer.HudMarker = null;
    }

    private static void ReleaseControllerHudPress(ControllerPointerState pointer, GameObject? target, bool allowClick)
    {
        var eventData = pointer.HudEventData;
        if (eventData == null)
            return;
        if (eventData.pointerPress != null)
            ExecuteEvents.Execute<IPointerUpHandler>(eventData.pointerPress, eventData, ExecuteEvents.pointerUpHandler);
        var click = target == null ? null : ExecuteEvents.GetEventHandler<IPointerClickHandler>(target);
        var tooltip = UniversalTooltip.instance;
        var tooltipClick = click != null && tooltip != null && tooltip.tooltip != null &&
            (click == tooltip.tooltip || click.transform.IsChildOf(tooltip.tooltip.transform));
        if (allowClick && eventData.eligibleForClick && eventData.pointerClick != null && eventData.pointerClick == click)
        {
            // The game waits for a mouse release before accepting tooltip actions; a completed trigger click is equivalent.
            if (tooltipClick)
                tooltip!.wasButtonReleased = true;
            ExecuteEvents.Execute<IPointerClickHandler>(click, eventData, ExecuteEvents.pointerClickHandler);
        }
        if (eventData.dragging && eventData.pointerDrag != null)
            ExecuteEvents.Execute<IEndDragHandler>(eventData.pointerDrag, eventData, ExecuteEvents.endDragHandler);
        eventData.pointerPress = null;
        eventData.rawPointerPress = null;
        eventData.pointerClick = null;
        eventData.pointerDrag = null;
        eventData.eligibleForClick = false;
        eventData.dragging = false;
        pointer.HudCaptured = false;
    }

    private static void ResetControllerHud(ControllerPointerState pointer)
    {
        if (pointer.HudCaptured)
        {
            ReleaseControllerHudPress(pointer, null, false);
            pointer.TriggerNeedsRelease |= pointer.TriggerPressed || pointer.TriggerPressedThisFrame;
        }
        if (pointer.HudEventData != null && pointer.HudEventSystem != null &&
            pointer.HudEventSystem.currentInputModule != null)
            pointer.HudEventSystem.currentInputModule.HandlePointerExitAndEnter(pointer.HudEventData, null);
        DestroyControllerHudMarker(pointer);
        pointer.HudEventData = null;
        pointer.HudEventSystem = null;
        pointer.HudCaptured = false;
        pointer.HudConsumed = false;
    }

    private static void HideControllerMarker(ControllerPointerState pointer)
    {
        if (pointer.Marker != null && pointer.Marker.activeSelf)
            pointer.Marker.SetActive(false);
    }

    private static void DestroyControllerMarker(ControllerPointerState pointer)
    {
        if (pointer.Marker != null)
            UnityEngine.Object.Destroy(pointer.Marker);
        if (pointer.MarkerMaterial != null)
            UnityEngine.Object.Destroy(pointer.MarkerMaterial);
        pointer.Marker = null;
        pointer.MarkerMaterial = null;
    }

    private void UpdateControllerHoverStates()
    {
        var previousLeftControl = _leftController.PreviousControlTarget;
        var previousRightControl = _rightController.PreviousControlTarget;
        var currentLeftControl = _leftController.ControlTarget;
        var currentRightControl = _rightController.ControlTarget;
        if (previousLeftControl != null && previousLeftControl != currentLeftControl &&
            previousLeftControl != currentRightControl)
            previousLeftControl.PointerLeftBtnArea();
        if (previousRightControl != null && previousRightControl != previousLeftControl &&
            previousRightControl != currentLeftControl && previousRightControl != currentRightControl)
            previousRightControl.PointerLeftBtnArea();
        if (currentLeftControl != null && currentLeftControl != previousLeftControl &&
            currentLeftControl != previousRightControl)
            currentLeftControl.PointerEnteredBtnArea(_leftController.ScreenPosition);
        if (currentRightControl != null && currentRightControl != currentLeftControl &&
            currentRightControl != previousLeftControl && currentRightControl != previousRightControl)
            currentRightControl.PointerEnteredBtnArea(_rightController.ScreenPosition);

        var previousLeftTrigger = _leftController.PreviousTriggerTarget;
        var previousRightTrigger = _rightController.PreviousTriggerTarget;
        var currentLeftTrigger = _leftController.TriggerTarget;
        var currentRightTrigger = _rightController.TriggerTarget;
        if (previousLeftTrigger != null && previousLeftTrigger != currentLeftTrigger &&
            previousLeftTrigger != currentRightTrigger)
            previousLeftTrigger.OnMouseTriggerLeft();
        if (previousRightTrigger != null && previousRightTrigger != previousLeftTrigger &&
            previousRightTrigger != currentLeftTrigger && previousRightTrigger != currentRightTrigger)
            previousRightTrigger.OnMouseTriggerLeft();
        if (currentLeftTrigger != null)
            currentLeftTrigger.OnMouseTriggerHit(_leftController.ScreenPosition);
        if (currentRightTrigger != null && currentRightTrigger != currentLeftTrigger)
            currentRightTrigger.OnMouseTriggerHit(_rightController.ScreenPosition);
    }

    private void ProcessControllerActivation(
        ControllerPointerState pointer, ControllerPointerState other, Quaternion headRotation)
    {
        if (pointer.HudConsumed)
        {
            pointer.TriggerPressed = pointer.TriggerPressedThisFrame;
            return;
        }
        if (pointer.HeldTouchscreen != null)
        {
            if (pointer.TriggerPressedThisFrame)
            {
                if (pointer.TouchTarget == pointer.HeldTouchscreen)
                {
                    pointer.HeldTouchPosition = pointer.TouchPosition;
                    SendTouchscreenInput(pointer.HeldTouchscreen, WasmInstance.InputEvent.Action.Move, pointer.HeldTouchPosition);
                }
            }
            else
            {
                SendTouchscreenInput(pointer.HeldTouchscreen, WasmInstance.InputEvent.Action.Release, pointer.HeldTouchPosition);
                pointer.HeldTouchscreen = null;
            }
            pointer.TriggerPressed = pointer.TriggerPressedThisFrame;
            return;
        }
        var control = pointer.ControlTarget;
        if (pointer.TriggerPressedThisFrame && !pointer.TriggerPressed)
        {
            if (pointer.TouchTarget != null)
            {
                if (other.HeldTouchscreen != pointer.TouchTarget)
                {
                    pointer.HeldTouchscreen = pointer.TouchTarget;
                    pointer.HeldTouchPosition = pointer.TouchPosition;
                    SendTouchscreenInput(pointer.HeldTouchscreen, WasmInstance.InputEvent.Action.Press, pointer.HeldTouchPosition);
                    SimRailVrHeadTrackingPlugin.Logger.LogInfo(
                        $"{pointer.HandName} controller touched '{pointer.HeldTouchscreen.name}' at {pointer.HeldTouchPosition}.");
                }
            }
            else if (control != null)
            {
                if (control.ConsumesHeldInput)
                {
                    if (other.HeldControl != control)
                    {
                        pointer.HeldControl = control;
                        pointer.HeldIsContinuousButton = control.TryCast<PhysicsInteractionButtonContinous>() != null;
                        pointer.MotionAnchor = pointer.LocalPosition;
                        pointer.GrabStartPosition = pointer.LocalPosition;
                        pointer.GrabTrackingToView = Quaternion.Inverse(headRotation);
                        pointer.GrabTrackingToControl = Quaternion.Inverse(control.transform.rotation) * pointer.TrackingToWorld;
                        var handLocal = control.transform.InverseTransformPoint(pointer.GrabWorldPosition);
                        pointer.GrabHandLocal = handLocal;
                        ConfigureWheelGrab(pointer, control);
                    }
                }
                else if (other.TriggerPressed && other.ControlTarget == control)
                {
                    SimRailVrHeadTrackingPlugin.Logger.LogDebug(
                        $"Skipping duplicate controller click on '{control.name}'.");
                }
                else
                {
                    control.Clicked();
                    SimRailVrHeadTrackingPlugin.Logger.LogInfo(
                        $"{pointer.HandName} controller activated '{control.name}'.");
                }
            }
            else if (pointer.TriggerTarget != null &&
                !(other.TriggerPressed && other.TriggerTarget == pointer.TriggerTarget))
            {
                pointer.TriggerTarget.Click();
                SimRailVrHeadTrackingPlugin.Logger.LogInfo(
                    $"{pointer.HandName} controller activated '{pointer.TriggerTarget.name}'.");
            }
        }

        if (!pointer.TriggerPressedThisFrame && pointer.TriggerPressed && pointer.HeldControl != null)
        {
            var heldControl = pointer.HeldControl;
            pointer.HeldControl = null;
            pointer.HeldIsContinuousButton = false;
            pointer.WheelRotationSign = 0f;
            if (other.HeldControl != heldControl)
                heldControl.Release();
        }

        pointer.TriggerPressed = pointer.TriggerPressedThisFrame;
    }

    private static void SendTouchscreenInput(WasmScreen screen, WasmInstance.InputEvent.Action action, Vector2 position)
    {
        if (screen == null || !screen.isActiveAndEnabled)
            return;
        if (screen.dmiInstance == null)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogWarning($"Cannot send {action} to touchscreen '{screen.name}': runtime unavailable.");
            return;
        }
        screen.dmiInstance.InjectInput(new WasmInstance.InputEvent
        {
            action = action,
            x = position.x,
            y = position.y
        }, true);
    }

    private void UpdateHeldControllerInputs()
    {
        UpdateHeldControllerInput(_leftController);
        if (_rightController.HeldControl != _leftController.HeldControl)
            UpdateHeldControllerInput(_rightController);
    }

    private void UpdateHeldControllerInput(ControllerPointerState pointer)
    {
        var control = pointer.HeldControl;
        if (control == null || !pointer.TriggerPressed)
            return;

        var movement = ControllerMotion.Consume(ref pointer.MotionAnchor, pointer.LocalPosition);
        if (movement.sqrMagnitude > 0f)
        {
            Vector2 input;
            if (pointer.WheelRotationSign != 0f)
            {
                var hand = pointer.GrabHandLocal +
                    pointer.GrabTrackingToControl * (pointer.LocalPosition - pointer.GrabStartPosition);
                var localMovement = pointer.GrabTrackingToControl * movement;
                var wheelMovement = ControllerMotion.WheelMovement(hand, localMovement, pointer.WheelRotationSign);
                input = pointer.WheelInputDirection * (wheelMovement * HandMotionPixelsPerMeter);
            }
            else
            {
                var viewMovement = pointer.GrabTrackingToView * movement;
                input = new Vector2(viewMovement.x, viewMovement.y + viewMovement.z) * HandMotionPixelsPerMeter;
            }
            if (!pointer.HeldIsContinuousButton)
            {
                var sensitivity = SimRailVrHeadTrackingPlugin.CabControlSensitivity.Value;
                if (!Finite(sensitivity))
                {
                    if (!_invalidCabControlSensitivityLogged)
                    {
                        SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cab control sensitivity is invalid; using 0.5.");
                        _invalidCabControlSensitivityLogged = true;
                    }
                    sensitivity = 0.5f;
                }
                else
                    _invalidCabControlSensitivityLogged = false;
                input *= Mathf.Clamp(sensitivity, 0.1f, 5f);
            }
            if (input.sqrMagnitude > 0f || pointer.HeldIsContinuousButton)
                control.Hold(input);
        }
        else if (pointer.HeldIsContinuousButton)
            control.Hold(Vector2.zero);
    }

    private static void ConfigureWheelGrab(ControllerPointerState pointer, PhysicsInteractionInput_Base control)
    {
        pointer.WheelRotationSign = 0f;
        var stepped = control.TryCast<PhysicsInteractionLeverStepped>();
        if (stepped == null || stepped.Positions == null || stepped.Positions.Length < 3 ||
            stepped.interactionDirection.sqrMagnitude < 0.000001f)
            return;

        var first = stepped.Positions[0];
        if (first == null)
            return;
        var previous = first;
        var totalRotation = Vector3.zero;
        for (var i = 1; i < stepped.Positions.Length; i++)
        {
            var next = stepped.Positions[i];
            if (next == null || (next.Position - first.Position).sqrMagnitude > 0.0001f)
                return;
            totalRotation += new Vector3(
                Mathf.DeltaAngle(previous.EulerAngles.x, next.EulerAngles.x),
                Mathf.DeltaAngle(previous.EulerAngles.y, next.EulerAngles.y),
                Mathf.DeltaAngle(previous.EulerAngles.z, next.EulerAngles.z));
            previous = next;
        }
        if (Mathf.Abs(totalRotation.y) < 180f ||
            Mathf.Abs(totalRotation.y) <= Mathf.Abs(totalRotation.x) + Mathf.Abs(totalRotation.z))
            return;

        pointer.WheelRotationSign = Mathf.Sign(totalRotation.y);
        pointer.WheelInputDirection = stepped.interactionDirection.normalized;
    }

    private void UpdateControllerHighlights()
    {
        var collectStart = _measuring ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        _desiredCabOutlines.Clear();
        if (SimRailVrHeadTrackingPlugin.CabHighlightEnabled.Value)
        {
            CollectControllerOutlines(_leftController, _desiredCabOutlines);
            CollectControllerOutlines(_rightController, _desiredCabOutlines);
        }
        var collectEnd = _measuring ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        ApplyCabHighlights(_desiredCabOutlines);
        if (_measuring)
        {
            var applyEnd = System.Diagnostics.Stopwatch.GetTimestamp();
            var collectTicks = collectEnd - collectStart;
            var applyTicks = applyEnd - collectEnd;
            _collectTicksTotal += collectTicks;
            _applyTicksTotal += applyTicks;
            _collectTicksMax = Math.Max(_collectTicksMax, collectTicks);
            _applyTicksMax = Math.Max(_applyTicksMax, applyTicks);
        }
    }

    private void UpdateMouseCabHighlight()
    {
        _mouseAim.PreviousTarget = _mouseAim.Target;
        var mouse = Mouse.current;
        if (SimRailVrHeadTrackingPlugin.CabHighlightEnabled.Value && mouse != null &&
            !mouse.rightButton.isPressed && CameraOnMouseRaycast.IsEnabled() &&
            CameraOnMouseRaycast.LastHitObject != null)
        {
            _mouseAim.ControlTarget = CameraOnMouseRaycast.m_LastPhysicsBtn;
            _mouseAim.TriggerTarget = _mouseAim.ControlTarget == null ? CameraOnMouseRaycast.m_LastHit : null;
        }
        else
        {
            _mouseAim.ControlTarget = null;
            _mouseAim.TriggerTarget = null;
        }
        _desiredCabOutlines.Clear();
        CollectControllerOutlines(_mouseAim, _desiredCabOutlines);
        ApplyCabHighlights(_desiredCabOutlines);
    }

    private void CollectControllerOutlines(
        ControllerPointerState pointer,
        HashSet<OutlineCustomPass> desiredOutlines)
    {
        var target = pointer.Target;
        if (target == null)
        {
            pointer.Outlines.Clear();
            pointer.NextOutlineRetry = 0f;
            return;
        }
        if (target != pointer.PreviousTarget ||
            (!HasActiveOutline(pointer.Outlines) && Time.unscaledTime >= pointer.NextOutlineRetry))
        {
            pointer.Outlines.Clear();
            if (!_outlineCache.TryGetValue(target, out var cached) ||
                (!HasActiveOutline(cached.Outlines) && Time.unscaledTime >= cached.RetryAt))
            {
                FindCabControlOutlines(pointer);
                cached = new OutlineCacheEntry { RetryAt = Time.unscaledTime + 1f };
                cached.Outlines.AddRange(pointer.Outlines);
                _outlineCache[target] = cached;
            }
            else
                pointer.Outlines.AddRange(cached.Outlines);
            pointer.NextOutlineRetry = Time.unscaledTime + 1f;
        }
        foreach (var outline in pointer.Outlines)
        {
            if (outline != null && outline.gameObject.activeInHierarchy)
                desiredOutlines.Add(outline);
        }
    }

    private static bool HasActiveOutline(List<OutlineCustomPass> outlines)
    {
        foreach (var outline in outlines)
        {
            if (outline != null && outline.gameObject.activeInHierarchy)
                return true;
        }
        return false;
    }

    private void FindCabControlOutlines(ControllerPointerState pointer)
    {
        var target = pointer.Target;
        if (target == null)
            return;

        if (pointer.ControlTarget != null)
        {
            if (_cabOutliners == null)
            {
                _cabOutliners = UnityEngine.Object.FindObjectsOfType<CabinOutliner>();
                _nextOutlinerScan = Time.unscaledTime + 1f;
            }
            var ownsTarget = false;
            foreach (var outliner in _cabOutliners)
            {
                if (outliner == null || !outliner.isActiveAndEnabled ||
                    !OwnsCabControl(outliner, target.transform))
                    continue;
                ownsTarget = true;
                var buttons = outliner.m_CabinButtonsOutline;
                if (buttons == null)
                    continue;

                for (var current = target.transform; current != null; current = current.parent)
                {
                    if (!buttons.ContainsKey(current.name))
                        continue;
                    var outlines = buttons[current.name];
                    if (outlines == null)
                        continue;
                    for (var i = 0; i < outlines.Count; i++)
                        AddOutline(pointer.Outlines, outlines[i]);
                    if (pointer.Outlines.Count > 0)
                        break;
                }
                if (!ownsTarget && Time.unscaledTime >= _nextOutlinerScan)
                {
                    _cabOutliners = null;
                    _nextOutlinerScan = Time.unscaledTime + 1f;
                }
                if (pointer.Outlines.Count > 0)
                    break;
            }

            if (pointer.Outlines.Count == 0)
            {
                foreach (var outline in target.GetComponentsInChildren<OutlineCustomPass>(true))
                    AddOutline(pointer.Outlines, outline);
            }
        }
        else if (pointer.TriggerTarget != null)
        {
            var tooltip = pointer.TriggerTarget.GetComponent<GeneralTooltipController>();
            if (tooltip != null && tooltip.outlinesCustomPass != null)
            {
                foreach (var outline in tooltip.outlinesCustomPass)
                    AddOutline(pointer.Outlines, outline);
            }
        }

        if (pointer.Outlines.Count == 0 && Time.unscaledTime >= _nextHighlightWarning)
        {
            _nextHighlightWarning = Time.unscaledTime + 5f;
            SimRailVrHeadTrackingPlugin.Logger.LogWarning(
                $"No active outline found for {pointer.HandName} controller target '{target.name}'.");
        }
    }

    private static void AddOutline(List<OutlineCustomPass> outlines, OutlineCustomPass? outline)
    {
        if (outline != null && outline.gameObject.activeInHierarchy && !outlines.Contains(outline))
            outlines.Add(outline);
    }

    private static bool OwnsCabControl(CabinOutliner outliner, Transform target)
    {
        if (target == outliner.transform || target.IsChildOf(outliner.transform))
            return true;
        var roots = outliner.m_CabineParent;
        if (roots == null)
            return false;
        for (var i = 0; i < roots.Count; i++)
        {
            var root = roots[i];
            if (root != null && (target == root.transform || target.IsChildOf(root.transform)))
                return true;
        }
        return false;
    }

    private void ClearCabHighlight()
    {
        ResetControllerHud(_leftController);
        ResetControllerHud(_rightController);
        HideControllerMarker(_leftController);
        HideControllerMarker(_rightController);
        HideAimMarker(_leftController);
        HideAimMarker(_rightController);
        HideAimMarker(_mouseAim);
        HideAimRay(_leftController);
        HideAimRay(_rightController);
        _leftController.HasAimPose = false;
        _rightController.HasAimPose = false;
        _mouseAim.ControlTarget = null;
        _mouseAim.TriggerTarget = null;
        _mouseAim.PreviousTarget = null;
        _mouseAim.Outlines.Clear();
        _mouseAim.NextOutlineRetry = 0f;
        _leftController.TriggerNeedsRelease |= _leftController.TriggerPressed;
        _rightController.TriggerNeedsRelease |= _rightController.TriggerPressed;
        _leftController.PreviousControlTarget = _leftController.ControlTarget;
        _leftController.PreviousTriggerTarget = _leftController.TriggerTarget;
        _leftController.PreviousTarget = _leftController.Target;
        _leftController.ControlTarget = null;
        _leftController.TriggerTarget = null;
        _leftController.TouchTarget = null;
        _leftController.TriggerPressedThisFrame = false;

        _rightController.PreviousControlTarget = _rightController.ControlTarget;
        _rightController.PreviousTriggerTarget = _rightController.TriggerTarget;
        _rightController.PreviousTarget = _rightController.Target;
        _rightController.ControlTarget = null;
        _rightController.TriggerTarget = null;
        _rightController.TouchTarget = null;
        _rightController.TriggerPressedThisFrame = false;

        UpdateControllerHoverStates();
        ProcessControllerActivation(_leftController, _rightController, _filteredRotation);
        ProcessControllerActivation(_rightController, _leftController, _filteredRotation);
        _desiredCabOutlines.Clear();
        ApplyCabHighlights(_desiredCabOutlines);
    }

    private void ApplyCabHighlights(HashSet<OutlineCustomPass> desiredOutlines)
    {
        for (var i = _enabledCabOutlines.Count - 1; i >= 0; i--)
        {
            var outline = _enabledCabOutlines[i];
            if (outline == null)
            {
                _enabledCabOutlines.RemoveAt(i);
                continue;
            }
            if (!desiredOutlines.Contains(outline))
            {
                outline.enabled = false;
                _enabledCabOutlines.RemoveAt(i);
            }
        }

        foreach (var outline in desiredOutlines)
        {
            if (outline == null || !outline.gameObject.activeInHierarchy)
                continue;
            if (outline.enabled)
                continue;
            outline.enabled = true;
            if (!_enabledCabOutlines.Contains(outline))
                _enabledCabOutlines.Add(outline);
        }
    }

    private void AnchorMenuCanvases(Camera camera)
    {
        var panelScale = GetPanelScale(SimRailVrHeadTrackingPlugin.MenuPanelScale.Value,
            "Main menu", ref _invalidMenuScaleLogged);
        var canvases = UnityEngine.Object.FindObjectsOfType<Canvas>();
        foreach (var canvas in canvases)
        {
            if (canvas == null || !canvas.isActiveAndEnabled || !canvas.isRootCanvas ||
                canvas.renderMode == RenderMode.WorldSpace || HasMenuCanvas(canvas))
                continue;

            var transform = canvas.transform;
            _menuCanvases.Add(new MenuCanvasSnapshot
            {
                Canvas = canvas,
                Parent = transform.parent,
                RenderMode = canvas.renderMode,
                WorldCamera = canvas.worldCamera,
                LocalPosition = transform.localPosition,
                LocalRotation = transform.localRotation,
                LocalScale = transform.localScale
            });
            transform.SetParent(null, true);
            transform.SetPositionAndRotation(
                _menuOrigin + _menuRotation * Vector3.forward *
                Mathf.Clamp(SimRailVrHeadTrackingPlugin.MenuPanelDistance.Value, 1f, 10f),
                _menuRotation);
            transform.localScale = Vector3.one * (0.001f * panelScale);
            canvas.worldCamera = camera;
            canvas.renderMode = RenderMode.WorldSpace;
            SimRailVrHeadTrackingPlugin.Logger.LogInfo($"Anchored menu canvas '{canvas.name}'.");
        }
    }

    private void FindGameplayHud(Camera camera)
    {
        if (_hudCanvas != null && _hudCanvas.Canvas != null)
            return;

        if (_hudCanvas != null)
            RestoreGameplayHud();
        foreach (var canvas in UnityEngine.Object.FindObjectsOfType<Canvas>())
        {
            if (canvas == null || !canvas.isRootCanvas || !canvas.isActiveAndEnabled ||
                canvas.name != "HUD" || canvas.renderMode == RenderMode.WorldSpace)
                continue;

            var rect = canvas.GetComponent<RectTransform>();
            var parent = canvas.transform.parent;
            var parentScale = parent == null ? Vector3.one : parent.lossyScale;
            var size = rect == null ? Vector2.zero : rect.rect.size;
            if (rect == null || size.x <= 0f || size.y <= 0f ||
                !Finite(size.x) || !Finite(size.y) ||
                !Finite(parentScale.x) || !Finite(parentScale.y) || !Finite(parentScale.z) ||
                parentScale.x <= 0f || Mathf.Abs(parentScale.x - parentScale.y) > 0.001f ||
                Mathf.Abs(parentScale.x - parentScale.z) > 0.001f)
            {
                if (!_unsupportedHudLogged)
                {
                    SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cannot display the gameplay HUD: unsupported canvas dimensions or parent scale.");
                    _unsupportedHudLogged = true;
                }
                return;
            }

            // Keep UI hit-testing aligned with the last rendered HUD when the game moves its camera.
            var cameraObject = new GameObject("SimRail VR HUD interaction camera");
            var uiCamera = cameraObject.AddComponent<Camera>();
            uiCamera.CopyFrom(camera);
            uiCamera.enabled = false;
            uiCamera.stereoTargetEye = StereoTargetEyeMask.None;
            uiCamera.transform.SetPositionAndRotation(camera.transform.position, camera.transform.rotation);
            _hudCanvas = new HudCanvasSnapshot
            {
                Canvas = canvas,
                Rect = rect,
                Camera = camera,
                UiCamera = uiCamera,
                OriginalCullingMask = camera.cullingMask,
                AppliedCullingMask = camera.cullingMask | (1 << canvas.gameObject.layer),
                RenderMode = canvas.renderMode,
                WorldCamera = canvas.worldCamera,
                LocalPosition = rect.localPosition,
                LocalRotation = rect.localRotation,
                LocalScale = rect.localScale,
                AnchorMin = rect.anchorMin,
                AnchorMax = rect.anchorMax,
                SizeDelta = rect.sizeDelta,
                OriginalSize = size
            };
            camera.cullingMask = _hudCanvas.AppliedCullingMask;
            canvas.worldCamera = uiCamera;
            canvas.renderMode = RenderMode.WorldSpace;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = size;
            SimRailVrHeadTrackingPlugin.Logger.LogInfo("Displaying the gameplay HUD in VR.");
            return;
        }
    }

    private void UpdateGameplayHud(Camera camera)
    {
        var snapshot = _hudCanvas;
        if (snapshot == null || snapshot.Canvas == null || !snapshot.Canvas.isActiveAndEnabled)
        {
            if (snapshot != null && snapshot.Canvas == null)
                RestoreGameplayHud();
            DestroyMenuPointer();
            return;
        }

        EnsureHudCameraMask(snapshot);
        var configuredDistance = SimRailVrHeadTrackingPlugin.GameplayHudDistance.Value;
        if (!Finite(configuredDistance))
        {
            if (!_invalidHudDistanceLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Gameplay HUD distance is invalid; using 1 meter.");
                _invalidHudDistanceLogged = true;
            }
            configuredDistance = 1f;
        }
        else
            _invalidHudDistanceLogged = false;
        var distance = Mathf.Max(Mathf.Clamp(configuredDistance, 0.3f, 5f), camera.nearClipPlane + 0.1f);
        var fieldOfView = camera.fieldOfView;
        if (!Finite(fieldOfView) || fieldOfView <= 0f || fieldOfView >= 180f)
        {
            if (!_unsupportedHudLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cannot display the gameplay HUD: invalid camera field of view.");
                _unsupportedHudLogged = true;
            }
            RestoreGameplayHud();
            return;
        }
        var rect = snapshot.Rect;
        var parent = rect.parent;
        var parentScale = parent == null ? 1f : parent.lossyScale.x;
        if (!Finite(parentScale) || parentScale <= 0f)
        {
            RestoreGameplayHud();
            if (!_unsupportedHudLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cannot display the gameplay HUD: invalid parent scale.");
                _unsupportedHudLogged = true;
            }
            return;
        }
        _unsupportedHudLogged = false;
        var panelScale = GetPanelScale(SimRailVrHeadTrackingPlugin.GameplayHudScale.Value,
            "Gameplay HUD", ref _invalidHudScaleLogged);
        var scale = 2f * distance * Mathf.Tan(fieldOfView * Mathf.Deg2Rad * 0.5f) * 0.6f /
            snapshot.OriginalSize.y * panelScale;
        rect.localScale = Vector3.one * (scale / parentScale);
        var head = camera.transform;
        rect.SetPositionAndRotation(
            head.position + head.rotation * (Vector3.forward * distance -
                new Vector3(rect.rect.center.x * scale, rect.rect.center.y * scale, 0f)),
            head.rotation);
        var uiCamera = snapshot.UiCamera;
        if (uiCamera == null)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cannot display the gameplay HUD: interaction camera was destroyed.");
            RestoreGameplayHud();
            return;
        }
        uiCamera.CopyFrom(camera);
        uiCamera.enabled = false;
        uiCamera.stereoTargetEye = StereoTargetEyeMask.None;
        uiCamera.transform.SetPositionAndRotation(head.position, head.rotation);

        var mouse = Mouse.current;
        var mainHud = MainHUD.instance;
        if (mainHud == null && !_missingHudVisibilityLogged)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cannot determine gameplay HUD visibility; hiding the VR pointer.");
            _missingHudVisibilityLogged = true;
        }
        else if (mainHud != null)
            _missingHudVisibilityLogged = false;
        if (!Application.isFocused || mouse == null || mouse.rightButton.isPressed ||
            !Cursor.visible || Cursor.lockState == CursorLockMode.Locked ||
            mainHud == null || (_interactionMode != InteractionMode.Mouse && !AreHudPointersVisible(mainHud)))
        {
            DestroyMenuPointer();
            return;
        }
        EnsureHudPointer(snapshot.Canvas);
        _menuPointer!.transform.localScale = Vector3.one *
            Mathf.Max(1f, snapshot.OriginalSize.y / Mathf.Max(Screen.height, 1));
        PositionMenuPointer(uiCamera, snapshot.Canvas, mouse, _menuPointer!);
    }

    private static float GetPanelScale(float value, string panel, ref bool invalidLogged)
    {
        if (!Finite(value))
        {
            if (!invalidLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning($"{panel} scale is invalid; using 1.");
                invalidLogged = true;
            }
            return 1f;
        }
        invalidLogged = false;
        return Mathf.Clamp(value, 0.1f, 5f);
    }

    private static void EnsureHudCameraMask(HudCanvasSnapshot snapshot)
    {
        if (snapshot.Camera == null || snapshot.Canvas == null)
            return;
        // SimRail can replace the mask each frame; retain its latest value for restoration.
        var current = snapshot.Camera.cullingMask;
        if (current != snapshot.AppliedCullingMask)
            snapshot.OriginalCullingMask = current;
        snapshot.AppliedCullingMask = snapshot.OriginalCullingMask | (1 << snapshot.Canvas.gameObject.layer);
        if (current != snapshot.AppliedCullingMask)
            snapshot.Camera.cullingMask = snapshot.AppliedCullingMask;
    }

    private static bool AreHudPointersVisible(MainHUD mainHud)
    {
        if (mainHud.HudVisible || ScenarioMessageBox.IsDisplayed)
            return true;
        var tooltip = UniversalTooltip.instance;
        if (tooltip != null && tooltip.tooltip != null && tooltip.tooltip.activeInHierarchy)
            return true;
        var dropdown = mainHud.m_DropdownMessageBox;
        var button = dropdown == null ? null : dropdown.ConfirmationButton;
        var graphic = button == null ? null : button.targetGraphic;
        return button != null && button.isActiveAndEnabled && button.IsInteractable() &&
            graphic != null && graphic.canvasRenderer.GetInheritedAlpha() > 0.001f;
    }

    private void RestoreGameplayHud()
    {
        var snapshot = _hudCanvas;
        _hudCanvas = null;
        _nextHudScan = 0f;
        if (snapshot == null)
            return;
        ResetControllerHud(_leftController);
        ResetControllerHud(_rightController);
        DestroyMenuPointer();
        if (snapshot.Camera != null && snapshot.OriginalCullingMask != snapshot.AppliedCullingMask)
        {
            if (snapshot.Camera.cullingMask == snapshot.AppliedCullingMask)
                snapshot.Camera.cullingMask = snapshot.OriginalCullingMask;
            else if (snapshot.Camera.cullingMask != snapshot.OriginalCullingMask)
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Camera culling mask changed while displaying the HUD; leaving it unchanged.");
        }
        if (snapshot.UiCamera != null)
            UnityEngine.Object.Destroy(snapshot.UiCamera.gameObject);
        if (snapshot.Canvas == null || snapshot.Rect == null)
            return;
        var rect = snapshot.Rect;
        rect.anchorMin = snapshot.AnchorMin;
        rect.anchorMax = snapshot.AnchorMax;
        rect.sizeDelta = snapshot.SizeDelta;
        rect.localPosition = snapshot.LocalPosition;
        rect.localRotation = snapshot.LocalRotation;
        rect.localScale = snapshot.LocalScale;
        snapshot.Canvas.worldCamera = snapshot.WorldCamera;
        snapshot.Canvas.renderMode = snapshot.RenderMode;
    }

    private void UpdateMenuBackground(Camera camera)
    {
        var source = RenderSettings.skybox;
        if (!SimRailVrHeadTrackingPlugin.MenuBlackBackground.Value || source == null)
        {
            RestoreMenuBackground();
            return;
        }
        if (_menuBackground != null && _menuBackgroundSource == source)
            return;
        RestoreMenuBackground();
        if (source.shader == null || source.shader.name != "Skybox/Cubemap" || !source.HasProperty("_Tint"))
        {
            if (!_menuBackgroundUnsupportedLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Menu skybox cannot be tinted black; leaving the background unchanged.");
                _menuBackgroundUnsupportedLogged = true;
            }
            return;
        }
        var mask = camera.cullingMask;
        var layer = 0;
        while (layer < 32 && (mask & (1 << layer)) == 0)
            layer++;
        if (layer == 32)
        {
            if (!_menuBackgroundUnsupportedLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Menu camera has no visible layers; leaving the background unchanged.");
                _menuBackgroundUnsupportedLogged = true;
            }
            return;
        }
        _menuBackgroundUnsupportedLogged = false;
        _menuBackgroundSource = source;
        _menuBackgroundMaterial = new Material(source);
        _menuBackgroundMaterial.SetColor("_Tint", Color.black);
        _menuBackgroundMaterial.renderQueue = 2999;
        _menuBackground = GameObject.CreatePrimitive(PrimitiveType.Cube);
        _menuBackground.name = "SimRail VR black menu background";
        _menuBackground.layer = layer;
        var collider = _menuBackground.GetComponent<BoxCollider>();
        if (collider != null)
            collider.enabled = false;
        _menuBackground.GetComponent<Renderer>().sharedMaterial = _menuBackgroundMaterial;
        var background = _menuBackground.transform;
        background.SetParent(camera.transform, false);
        background.localPosition = Vector3.zero;
        background.localRotation = Quaternion.identity;
        var halfSize = Mathf.Min(Mathf.Max(Mathf.Clamp(SimRailVrHeadTrackingPlugin.MenuPanelDistance.Value, 1f, 10f) * 2f, 20f),
            camera.farClipPlane * 0.5f);
        background.localScale = Vector3.one * (halfSize * 2f);
        SimRailVrHeadTrackingPlugin.Logger.LogInfo("Created black menu background.");
    }

    private void RestoreMenuBackground()
    {
        if (_menuBackground != null)
            UnityEngine.Object.Destroy(_menuBackground);
        if (_menuBackgroundMaterial != null)
            UnityEngine.Object.Destroy(_menuBackgroundMaterial);
        _menuBackground = null;
        _menuBackgroundMaterial = null;
        _menuBackgroundSource = null;
    }

    private bool HasMenuCanvas(Canvas canvas)
    {
        foreach (var snapshot in _menuCanvases)
        {
            if (snapshot.Canvas == canvas)
                return true;
        }
        return false;
    }

    private void RestoreMenuCanvases()
    {
        foreach (var snapshot in _menuCanvases)
        {
            var canvas = snapshot.Canvas;
            if (canvas == null)
                continue;
            var transform = canvas.transform;
            transform.SetParent(snapshot.Parent, false);
            transform.localPosition = snapshot.LocalPosition;
            transform.localRotation = snapshot.LocalRotation;
            transform.localScale = snapshot.LocalScale;
            canvas.worldCamera = snapshot.WorldCamera;
            canvas.renderMode = snapshot.RenderMode;
        }
        _menuCanvases.Clear();
    }

    private void UpdateControllerMenu(Camera camera, Vector3 headPosition, Quaternion headRotation)
    {
        var pointer = _rightController;
        var eventSystem = EventSystem.current;
        var device = InputDevices.GetDeviceAtXRNode(pointer.Node);
        if (!Application.isFocused || eventSystem == null || eventSystem.currentInputModule == null ||
            !device.isValid ||
            !InputDevices.TryGetFeatureValue_Vector3f(device.deviceId, "DevicePosition", out Vector3 position) ||
            !InputDevices.TryGetFeatureValue_Quaternionf(device.deviceId, "DeviceRotation", out Quaternion rotation) ||
            !IsValidControllerPose(position, rotation) ||
            !InputDevices.TryGetFeatureValue_bool(device.deviceId, "TriggerButton", out bool pressed))
        {
            ResetControllerHud(pointer);
            _hasMenuControllerPose = false;
            pointer.TriggerNeedsRelease |= pointer.TriggerPressed;
            pointer.TriggerPressed = false;
            pointer.TriggerPressedThisFrame = false;
            if (Application.isFocused && !_missingMenuControllerLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Right controller menu pointer unavailable: UI input or controller tracking is not ready.");
                _missingMenuControllerLogged = true;
            }
            return;
        }

        _missingMenuControllerLogged = false;
        if (!_hasMenuControllerPose)
        {
            _menuControllerPosition = position;
            _menuControllerRotation = rotation;
            _hasMenuControllerPose = true;
        }
        else
        {
            var alpha = 1f - Mathf.Exp(-Mathf.Max(Time.unscaledDeltaTime, 0f) / 0.06f);
            _menuControllerPosition = Vector3.Lerp(_menuControllerPosition, position, alpha);
            _menuControllerRotation = Quaternion.Slerp(_menuControllerRotation, rotation, alpha);
        }
        if (!pressed)
            pointer.TriggerNeedsRelease = false;
        pointer.TriggerPressedThisFrame = pressed && !pointer.TriggerNeedsRelease;
        var eventData = EnsureControllerUiEventData(pointer, eventSystem);
        var trackingToWorld = camera.transform.rotation * Quaternion.Inverse(headRotation);
        var origin = camera.transform.position + trackingToWorld * (_menuControllerPosition - headPosition);
        var ray = new Ray(origin, trackingToWorld * _menuControllerRotation * Vector3.forward);
        var previousPosition = eventData.position;
        var bestDistance = float.PositiveInfinity;
        var bestHit = new RaycastResult();
        GameObject? target = null;
        Canvas? markerCanvas = null;
        RectTransform? markerRect = null;
        var markerPoint = Vector3.zero;
        var bestPosition = previousPosition;

        foreach (var snapshot in _menuCanvases)
        {
            var canvas = snapshot.Canvas;
            if (canvas == null || !canvas.isActiveAndEnabled)
                continue;
            var rect = canvas.GetComponent<RectTransform>();
            if (rect == null || !new Plane(rect.forward, rect.position).Raycast(ray, out float distance) ||
                distance <= 0f || distance > bestDistance + 0.0001f)
                continue;
            var worldPoint = ray.GetPoint(distance);
            var localPoint = rect.InverseTransformPoint(worldPoint);
            if (!rect.rect.Contains(new Vector2(localPoint.x, localPoint.y)))
                continue;
            var screen = camera.WorldToScreenPoint(worldPoint);
            eventData.position = new Vector2(screen.x, screen.y);
            _hudRaycastResults.Clear();
            eventSystem.RaycastAll(eventData, _hudRaycastResults);
            for (var i = 0; i < _hudRaycastResults.Count; i++)
            {
                var result = _hudRaycastResults[i];
                var candidate = result.gameObject;
                if (candidate == null || (candidate != canvas.gameObject && !candidate.transform.IsChildOf(rect)))
                    continue;
                if (markerCanvas != null && Mathf.Abs(distance - bestDistance) <= 0.0001f &&
                    (SortingLayer.GetLayerValueFromID(result.sortingLayer) < SortingLayer.GetLayerValueFromID(bestHit.sortingLayer) ||
                    (result.sortingLayer == bestHit.sortingLayer && result.sortingOrder < bestHit.sortingOrder)))
                    break;
                bestDistance = distance;
                bestHit = result;
                target = ExecuteEvents.GetEventHandler<IPointerClickHandler>(candidate) != null ||
                    ExecuteEvents.GetEventHandler<IPointerDownHandler>(candidate) != null ||
                    ExecuteEvents.GetEventHandler<IDragHandler>(candidate) != null ? candidate : null;
                markerCanvas = canvas;
                markerRect = rect;
                markerPoint = localPoint;
                bestPosition = eventData.position;
                break;
            }
        }

        eventData.position = bestPosition;
        eventData.delta = bestPosition - previousPosition;
        if (markerCanvas != null && markerRect != null)
            UpdateControllerMenuMarker(pointer, camera, markerCanvas, markerRect.TransformPoint(markerPoint));
        else
            HideControllerHudMarker(pointer);
        ProcessControllerUiEvents(pointer, eventSystem, target, bestHit);
        pointer.TriggerPressed = pointer.TriggerPressedThisFrame;
    }

    private void UpdateControllerMenuMarker(
        ControllerPointerState pointer, Camera camera, Canvas menu, Vector3 hitPoint)
    {
        if (pointer.HudMarker == null || pointer.HudMarker.transform.parent != null)
        {
            DestroyControllerHudMarker(pointer);
            EnsureHudPointerSprite();
            var marker = CreatePointerPart("SimRail VR right menu pointer", 20f, Color.black);
            marker.layer = menu.gameObject.layer;
            marker.GetComponent<Image>().sprite = _hudPointerSprite;
            var canvas = marker.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            canvas.overrideSorting = true;
            canvas.sortingLayerID = menu.sortingLayerID;
            canvas.sortingOrder = short.MaxValue;
            var center = CreatePointerPart("Pointer center", 12f, new Color(1f, 0.55f, 0.1f, 1f));
            center.layer = marker.layer;
            center.GetComponent<Image>().sprite = _hudPointerSprite;
            center.transform.SetParent(marker.transform, false);
            pointer.HudMarker = marker;
        }

        var markerTransform = pointer.HudMarker!.transform;
        var toHit = hitPoint - camera.transform.position;
        var distance = toHit.magnitude;
        markerTransform.position = camera.transform.position + toHit * 0.9f;
        markerTransform.rotation = camera.transform.rotation;
        markerTransform.localScale = Vector3.one * (distance * 0.0005f);
        pointer.HudMarker.SetActive(true);
    }

    private void UpdateMenuPointer(Camera camera)
    {
        if (!Application.isFocused)
        {
            ReleaseMenuPointer();
            return;
        }

        Canvas? activeCanvas = null;
        foreach (var snapshot in _menuCanvases)
        {
            var candidate = snapshot.Canvas;
            if (candidate == null || !candidate.isActiveAndEnabled)
                continue;
            activeCanvas = candidate;
            if (candidate.name == "Main_Menu_Canvas")
                break;
        }
        if (activeCanvas == null)
            return;

        var mouse = Mouse.current;
        if (mouse == null)
        {
            if (!_missingMenuMouseLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("No mouse is available for the VR menu pointer.");
                _missingMenuMouseLogged = true;
            }
            return;
        }
        _missingMenuMouseLogged = false;
        if (!_menuCursorCaptured)
        {
            _menuPreviousCursorLock = Cursor.lockState;
            _menuPreviousCursorVisible = Cursor.visible;
            _menuCursorCaptured = true;
        }
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        if (_menuPointer == null || _pointerCanvas != activeCanvas)
        {
            DestroyMenuPointer();
            _pointerCanvas = activeCanvas;
            _menuPointer = CreatePointerPart("SimRail VR menu pointer", 40f, Color.black);
            _menuPointer.transform.SetParent(activeCanvas.transform, false);
            var center = CreatePointerPart("Pointer center", 24f, Color.white);
            center.transform.SetParent(_menuPointer.transform, false);
        }
        PositionMenuPointer(camera, activeCanvas, mouse, _menuPointer!);
    }

    private void EnsureHudPointer(Canvas activeCanvas)
    {
        if (_menuPointer != null && _pointerCanvas == activeCanvas)
            return;

        DestroyMenuPointer();
        EnsureHudPointerSprite();
        _pointerCanvas = activeCanvas;
        _menuPointer = CreatePointerPart("SimRail VR HUD pointer", 20f, Color.black);
        _menuPointer.GetComponent<Image>().sprite = _hudPointerSprite;
        _menuPointer.transform.SetParent(activeCanvas.transform, false);
        PutHudPointerInFront(_menuPointer, activeCanvas);
        var center = CreatePointerPart("Pointer center", 12f, Color.white);
        center.GetComponent<Image>().sprite = _hudPointerSprite;
        center.transform.SetParent(_menuPointer.transform, false);
    }

    private static void PutHudPointerInFront(GameObject pointer, Canvas hud)
    {
        var canvas = pointer.AddComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingLayerID = hud.sortingLayerID;
        canvas.sortingOrder = short.MaxValue;
    }

    private void EnsureHudPointerSprite()
    {
        if (_hudPointerSprite == null)
        {
            const int size = 32;
            _hudPointerTexture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            _hudPointerTexture.wrapMode = TextureWrapMode.Clamp;
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var dx = x + 0.5f - size * 0.5f;
                    var dy = y + 0.5f - size * 0.5f;
                    var alpha = Mathf.Clamp01(size * 0.5f - Mathf.Sqrt(dx * dx + dy * dy));
                    _hudPointerTexture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }
            _hudPointerTexture.Apply(false, true);
            _hudPointerSprite = Sprite.Create(_hudPointerTexture, new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f));
        }
    }

    private void PositionMenuPointer(Camera camera, Canvas activeCanvas, Mouse mouse, GameObject pointer)
    {
        var canvasRect = activeCanvas.GetComponent<RectTransform>();
        if (canvasRect == null)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogError("The menu canvas has no RectTransform; cannot position the VR pointer.");
            DestroyMenuPointer();
            return;
        }
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
            canvasRect, mouse.position.ReadValue(), camera, out Vector2 point))
        {
            pointer.transform.localPosition = new Vector3(point.x, point.y, -1f);
            pointer.transform.SetAsLastSibling();
            pointer.SetActive(true);
        }
        else
        {
            pointer.SetActive(false);
        }
    }

    private static GameObject CreatePointerPart(string name, float size, Color color)
    {
        var part = new GameObject(name, new Il2CppSystem.Type[]
        {
            Il2CppType.Of<RectTransform>(),
            Il2CppType.Of<CanvasRenderer>(),
            Il2CppType.Of<Image>()
        });
        var rect = part.GetComponent<RectTransform>();
        rect.sizeDelta = new Vector2(size, size);
        var image = part.GetComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return part;
    }

    private void DestroyMenuPointer()
    {
        if (_menuPointer != null)
            UnityEngine.Object.Destroy(_menuPointer);
        _menuPointer = null;
        _pointerCanvas = null;
    }

    private void ReleaseMenuPointer()
    {
        DestroyMenuPointer();
        if (!_menuCursorCaptured)
            return;
        Cursor.lockState = _menuPreviousCursorLock;
        Cursor.visible = _menuPreviousCursorVisible;
        _menuCursorCaptured = false;
    }

    private void StartMeasurement()
    {
        _measuring = true;
        _hasMeasurement = false;
        _measurementStart = Time.unscaledTime;
        _measurementFrames = 0;
        _totalFrameTime = 0f;
        _maxFrameTime = 0f;
        _maxHeadAngle = 0f;
        _maxHeadDistance = 0f;
        _maxParentAngle = 0f;
        _maxParentDistance = 0f;
        _maxCameraOverwriteAngle = 0f;
        _maxCameraOverwriteDistance = 0f;
        _cameraOverwriteFrames = 0;
        _movementKeyFrames = 0;
        _interactionTimingFrames = 0;
        _pointerTicksTotal = _pointerTicksMax = 0;
        _highlightTicksTotal = _highlightTicksMax = 0;
        _collectTicksTotal = _collectTicksMax = 0;
        _applyTicksTotal = _applyTicksMax = 0;
        _framesOver90HzBudget = 0;
        _framesOver72HzBudget = 0;
        _beforeRenderSamples = 0;
        _beforeRenderInvalidPoses = 0;
        _maxLatePoseAngle = 0f;
        _maxLatePoseDistance = 0f;
        _maxBeforeRenderOverwriteAngle = 0f;
        _maxBeforeRenderOverwriteDistance = 0f;
        SimRailVrHeadTrackingPlugin.Logger.LogInfo(
            $"Shake measurement started for 10 seconds; latePose={_latePoseActive}, " +
            $"eyeTexture={XRSettings.eyeTextureWidth}x{XRSettings.eyeTextureHeight}, " +
            $"eyeScale={XRSettings.eyeTextureResolutionScale:F2}, viewportScale={XRSettings.renderViewportScale:F2}.");
        LogUiSnapshot();
    }

    private void LogUiSnapshot()
    {
        var mouse = Mouse.current;
        var mousePosition = mouse == null ? "unavailable" : mouse.position.ReadValue().ToString();
        var eventSystem = EventSystem.current;
        SimRailVrHeadTrackingPlugin.Logger.LogInfo(
            $"UI snapshot: timeScale={Time.timeScale}, screen={Screen.width}x{Screen.height}, " +
            $"mouse={mousePosition}, cursorVisible={Cursor.visible}, cursorLock={Cursor.lockState}, " +
            $"eventSystem={(eventSystem == null ? "none" : eventSystem.name)}.");
        var gameMenu = InGameMenuBehaviour.Instance;
        if (gameMenu != null)
        {
            var menuCanvas = gameMenu.canvasRef;
            var root = menuCanvas == null ? null : menuCanvas.rootCanvas;
            SimRailVrHeadTrackingPlugin.Logger.LogInfo(
                $"UI gameMenu: open={InGameMenuBehaviour.IsAnyMenuOpened}, " +
                $"canvas={(menuCanvas == null ? "none" : menuCanvas.name)}, " +
                $"canvasActive={(menuCanvas != null && menuCanvas.isActiveAndEnabled)}, " +
                $"root={(root == null ? "none" : root.name)}, " +
                $"rootMode={(root == null ? "none" : root.renderMode.ToString())}.");
        }

        var cameraRaycaster = CameraOnMouseRaycast.Instance;
        if (cameraRaycaster != null)
        {
            var hit = CameraOnMouseRaycast.LastHitObject;
            SimRailVrHeadTrackingPlugin.Logger.LogInfo(
                $"UI cabRay: enabled={CameraOnMouseRaycast.IsEnabled()}, " +
                $"hit={(hit == null ? "none" : hit.name)}, distance={CameraOnMouseRaycast.LastHitDistance:F3}, " +
                $"physics={(CameraOnMouseRaycast.m_LastPhysicsBtn == null ? "none" : CameraOnMouseRaycast.m_LastPhysicsBtn.name)}, " +
                $"trigger={(CameraOnMouseRaycast.m_LastHit == null ? "none" : CameraOnMouseRaycast.m_LastHit.name)}.");
        }
        SimRailVrHeadTrackingPlugin.Logger.LogInfo(
            $"UI controllerAim: leftTarget={(_leftController.Target == null ? "none" : _leftController.Target.name)}, " +
            $"leftTrigger={_leftController.TriggerPressed}, " +
            $"rightTarget={(_rightController.Target == null ? "none" : _rightController.Target.name)}, " +
            $"rightTrigger={_rightController.TriggerPressed}, " +
            $"highlightEnabled={SimRailVrHeadTrackingPlugin.CabHighlightEnabled.Value}.");
        var canvases = UnityEngine.Object.FindObjectsOfType<Canvas>();
        foreach (var canvas in canvases)
        {
            if (canvas == null || !canvas.isRootCanvas || !canvas.isActiveAndEnabled ||
                canvas.renderMode == RenderMode.WorldSpace)
                continue;
            var rect = canvas.GetComponent<RectTransform>();
            var size = rect == null ? "none" : rect.rect.size.ToString();
            var parent = canvas.transform.parent;
            var worldCamera = canvas.worldCamera;
            var raycaster = canvas.GetComponent<GraphicRaycaster>();
            SimRailVrHeadTrackingPlugin.Logger.LogInfo(
                $"UI canvas='{canvas.name}' mode={canvas.renderMode} size={size} " +
                $"parent={(parent == null ? "none" : parent.name)} " +
                $"camera={(worldCamera == null ? "none" : worldCamera.name)} " +
                $"raycaster={(raycaster != null && raycaster.isActiveAndEnabled)} " +
                $"sortingOrder={canvas.sortingOrder}.");
        }
    }

    private void MeasureFrame(Transform transform, Vector3 position, Quaternion rotation)
    {
        var parentPosition = _parent != null ? _parent.position : Vector3.zero;
        var parentRotation = _parent != null ? _parent.rotation : Quaternion.identity;
        if (_hasMeasurement)
        {
            _measurementFrames++;
            var frameTime = Time.unscaledDeltaTime;
            var keyboard = Keyboard.current;
            if (Application.isFocused && keyboard != null &&
                (keyboard.wKey.isPressed || keyboard.sKey.isPressed || keyboard.aKey.isPressed || keyboard.dKey.isPressed))
                _movementKeyFrames++;
            _totalFrameTime += frameTime;
            _maxFrameTime = Mathf.Max(_maxFrameTime, frameTime);
            if (frameTime > 1f / 90f)
                _framesOver90HzBudget++;
            if (frameTime > 1f / 72f)
                _framesOver72HzBudget++;
            _maxHeadAngle = Mathf.Max(_maxHeadAngle, Quaternion.Angle(_measurementHeadRotation, rotation));
            _maxHeadDistance = Mathf.Max(_maxHeadDistance, (position - _measurementHeadPosition).magnitude);
            _maxParentAngle = Mathf.Max(_maxParentAngle, Quaternion.Angle(_measurementParentRotation, parentRotation));
            _maxParentDistance = Mathf.Max(_maxParentDistance, (parentPosition - _measurementParentPosition).magnitude);
            if (_hasAppliedPose)
            {
                var angle = Quaternion.Angle(transform.localRotation, _lastAppliedRotation);
                var distance = (transform.localPosition - _lastAppliedPosition).magnitude;
                _maxCameraOverwriteAngle = Mathf.Max(_maxCameraOverwriteAngle, angle);
                _maxCameraOverwriteDistance = Mathf.Max(_maxCameraOverwriteDistance, distance);
                if (angle > 0.1f || distance > 0.0005f)
                    _cameraOverwriteFrames++;
            }
        }
        _hasMeasurement = true;
        _measurementHeadPosition = position;
        _measurementHeadRotation = rotation;
        _measurementParentPosition = parentPosition;
        _measurementParentRotation = parentRotation;
        if (Time.unscaledTime - _measurementStart >= 10f)
            EndMeasurement("completed");
    }

    private void EndMeasurement(string reason)
    {
        _measuring = false;
        if (_measurementFrames == 0)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogWarning($"Shake measurement {reason}: not enough frames.");
            return;
        }
        SimRailVrHeadTrackingPlugin.Logger.LogInfo(
            $"Shake measurement {reason}: frames={_measurementFrames}, " +
            $"averageFrameMs={1000f * _totalFrameTime / _measurementFrames:F2}, maxFrameMs={1000f * _maxFrameTime:F2}, " +
            $"over90HzBudget={_framesOver90HzBudget}, over72HzBudget={_framesOver72HzBudget}, " +
            $"maxHeadStepDeg={_maxHeadAngle:F3}, maxHeadStepMm={1000f * _maxHeadDistance:F3}, " +
            $"maxParentStepDeg={_maxParentAngle:F3}, maxParentStepMm={1000f * _maxParentDistance:F3}, " +
            $"maxCameraOverwriteDeg={_maxCameraOverwriteAngle:F3}, maxCameraOverwriteMm={1000f * _maxCameraOverwriteDistance:F3}, " +
            $"cameraOverwriteFrames={_cameraOverwriteFrames}, movementKeyFrames={_movementKeyFrames}, beforeRenderSamples={_beforeRenderSamples}, " +
            $"beforeRenderInvalidPoses={_beforeRenderInvalidPoses}, maxLatePoseDeg={_maxLatePoseAngle:F3}, " +
            $"maxLatePoseMm={1000f * _maxLatePoseDistance:F3}, maxBeforeRenderOverwriteDeg={_maxBeforeRenderOverwriteAngle:F3}, " +
            $"maxBeforeRenderOverwriteMm={1000f * _maxBeforeRenderOverwriteDistance:F3}.");
        if (_interactionTimingFrames > 0)
        {
            var millisecondsPerTick = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            SimRailVrHeadTrackingPlugin.Logger.LogInfo(
                $"Interaction timing: mode={_interactionMode}, frames={_interactionTimingFrames}, " +
                $"pointerAvgMs={_pointerTicksTotal * millisecondsPerTick / _interactionTimingFrames:F3}, " +
                $"pointerMaxMs={_pointerTicksMax * millisecondsPerTick:F3}, " +
                $"highlightAvgMs={_highlightTicksTotal * millisecondsPerTick / _interactionTimingFrames:F3}, " +
                $"highlightMaxMs={_highlightTicksMax * millisecondsPerTick:F3}, " +
                $"collectAvgMs={_collectTicksTotal * millisecondsPerTick / _interactionTimingFrames:F3}, " +
                $"collectMaxMs={_collectTicksMax * millisecondsPerTick:F3}, " +
                $"applyAvgMs={_applyTicksTotal * millisecondsPerTick / _interactionTimingFrames:F3}, " +
                $"applyMaxMs={_applyTicksMax * millisecondsPerTick:F3}.");
        }
    }

    private static bool IsValidPose(Vector3 position, Quaternion rotation)
    {
        if (!Finite(position.x) || !Finite(position.y) || !Finite(position.z) ||
            !Finite(rotation.x) || !Finite(rotation.y) || !Finite(rotation.z) || !Finite(rotation.w))
            return false;
        var lengthSquared = rotation.x * rotation.x + rotation.y * rotation.y +
            rotation.z * rotation.z + rotation.w * rotation.w;
        if (lengthSquared < 0.5f || lengthSquared > 1.5f)
            return false;
        return position.sqrMagnitude > 0.00000001f ||
            Mathf.Abs(rotation.x) + Mathf.Abs(rotation.y) + Mathf.Abs(rotation.z) > 0.00001f;
    }

    private static bool IsValidControllerPose(Vector3 position, Quaternion rotation)
    {
        if (!Finite(position.x) || !Finite(position.y) || !Finite(position.z) ||
            !Finite(rotation.x) || !Finite(rotation.y) || !Finite(rotation.z) || !Finite(rotation.w))
            return false;
        var lengthSquared = rotation.x * rotation.x + rotation.y * rotation.y +
            rotation.z * rotation.z + rotation.w * rotation.w;
        return lengthSquared >= 0.5f && lengthSquared <= 1.5f;
    }

    private static bool WasPressed(Keyboard keyboard, Key key)
    {
        return key != Key.None && keyboard[key].wasPressedThisFrame;
    }

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
