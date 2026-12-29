using System;
using System.Collections.Generic;
using Assets.GameMenu.BehaviourScripts;
using Assets.InternalAssets.Prefabs.Core;
using Assets.Scripts.Cabin.InputSystemControllers;
using Assets.Scripts.Controllers;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;

[BepInPlugin("simrail.vr.head-tracking", "SimRail VR Head Tracking", "0.13.1")]
public sealed class SimRailVrHeadTrackingPlugin : BasePlugin
{
    internal static ManualLogSource Logger = null!;
    internal static ConfigEntry<float> SmoothingSeconds = null!;
    internal static ConfigEntry<bool> LatePoseUpdate = null!;
    internal static ConfigEntry<float> LeanScale = null!;
    internal static ConfigEntry<float> MenuPanelDistance = null!;
    internal static ConfigEntry<bool> MenuBlackBackground = null!;
    internal static ConfigEntry<bool> CabHighlightEnabled = null!;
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
        MenuBlackBackground = Config.Bind("Menu", "BlackBackground", true,
            "Use a black background behind the main menu.");
        CabHighlightEnabled = Config.Bind("Interaction", "CabHighlightEnabled", true,
            "Highlight cab controls within reach of either VR controller.");
        RecenterKey = Config.Bind("Controls", "RecenterKey", Key.F10,
            "Key to recenter the headset. Use without Ctrl.");
        LatePoseToggleKey = Config.Bind("Controls", "LatePoseToggleKey", Key.F10,
            "Key to toggle late pose update. Hold Ctrl.");
        MeasurementKey = Config.Bind("Controls", "MeasurementKey", Key.F9,
            "Key to start or stop the shake measurement. Hold Shift.");
        AddComponent<SimRailVrHeadTrackingBehaviour>();
        Log.LogInfo(
            $"Six-degree gameplay tracking loaded. Reach for cab controls and use controller triggers to interact, {RecenterKey.Value} recenters the headset, Ctrl+{LatePoseToggleKey.Value} toggles late pose, and Shift+{MeasurementKey.Value} measures motion.");
    }
}

public sealed class SimRailVrHeadTrackingBehaviour : MonoBehaviour
{
    private const float HandInteractionRadius = 0.08f;
    private const float HandMotionPixelsPerMeter = 1000f;

    private sealed class ControllerPointerState
    {
        public readonly XRNode Node;
        public readonly string HandName;
        public PhysicsInteractionInput_Base? ControlTarget;
        public PhysicsInteractionInput_Base? PreviousControlTarget;
        public MouseHittableTrigger? TriggerTarget;
        public MouseHittableTrigger? PreviousTriggerTarget;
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

    private readonly List<MenuCanvasSnapshot> _menuCanvases = new List<MenuCanvasSnapshot>();
    private readonly List<OutlineCustomPass> _enabledCabOutlines = new List<OutlineCustomPass>();
    private readonly HashSet<OutlineCustomPass> _desiredCabOutlines = new HashSet<OutlineCustomPass>();
    private readonly Il2CppReferenceArray<Collider> _nearbyColliders = new Il2CppReferenceArray<Collider>(128);
    private readonly ControllerPointerState _leftController =
        new ControllerPointerState(XRNode.LeftHand, "left");
    private readonly ControllerPointerState _rightController =
        new ControllerPointerState(XRNode.RightHand, "right");
    private float _nextHighlightWarning;
    private bool _overlapCapacityLogged;
    private bool _markerShaderWarningLogged;
    private Camera? _camera;
    private Transform? _parent;
    private NaturalCameraMover? _leanMover;
    private Vector3 _leanOffset;
    private bool _invalidLeanLogged;
    private bool _invalidLeanScaleLogged;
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
    private bool _invalidPoseLogged;
    private bool _mouseCaptured;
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

    public void LateUpdate()
    {
        var camera = Camera.main;
        var controller = MainCameraController.GetControllerInstance();
        if (camera == null || !camera.stereoEnabled)
        {
            ReleaseCamera();
            ReleaseMouse();
            return;
        }

        var position = InputTracking.GetLocalPosition(XRNode.CenterEye);
        var rotation = InputTracking.GetLocalRotation(XRNode.CenterEye);
        if (!IsValidPose(position, rotation))
        {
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
        if (Application.isFocused && keyboard != null &&
            WasPressed(keyboard, SimRailVrHeadTrackingPlugin.MeasurementKey.Value) && shiftPressed)
        {
            if (_measuring)
                EndMeasurement("stopped by measurement hotkey");
            else
                StartMeasurement();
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
        }
        else
        {
            UpdateControllerInteractions(camera, _filteredPosition, _filteredRotation);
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
        if (_beforeRenderCallback != null)
        {
            Application.remove_onBeforeRender(_beforeRenderCallback);
            _beforeRenderCallback = null;
        }
        ReleaseMouse();
        ReleaseCamera();
    }

    private void BeforeRender()
    {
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

    private void UpdateMouse()
    {
        var mouse = Mouse.current;
        if (!Application.isFocused || mouse == null)
        {
            ReleaseMouse();
            _hasFreeCursorState = false;
            return;
        }
        if (!mouse.rightButton.isPressed)
        {
            ReleaseMouse();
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

    private void ReleaseCamera()
    {
        if (_measuring)
            EndMeasurement("camera changed or tracking stopped");
        ClearCabHighlight();
        DestroyControllerMarker(_leftController);
        DestroyControllerMarker(_rightController);
        RestoreMenuBackground();
        ReleaseMenuPointer();
        RestoreMenuCanvases();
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
    }

    private void UpdateControllerInteractions(Camera camera, Vector3 headPosition, Quaternion headRotation)
    {
        if (!Application.isFocused || _menuMode || Camera.main != camera ||
            InGameMenuBehaviour.IsAnyMenuOpened)
        {
            ClearCabHighlight();
            return;
        }

        var raycaster = CameraOnMouseRaycast.Instance;
        if (raycaster != null && !CameraOnMouseRaycast.IsEnabled())
            raycaster = null;
        UpdateControllerPointer(_leftController, camera, headPosition, headRotation, raycaster);
        UpdateControllerPointer(_rightController, camera, headPosition, headRotation, raycaster);
        UpdateControllerHoverStates();
        ProcessControllerActivation(_leftController, _rightController, headRotation);
        ProcessControllerActivation(_rightController, _leftController, headRotation);
        UpdateHeldControllerInputs();
        UpdateControllerHighlights();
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
        pointer.TriggerPressedThisFrame = false;

        var device = InputDevices.GetDeviceAtXRNode(pointer.Node);
        if (!device.isValid)
        {
            HideControllerMarker(pointer);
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
            HideControllerMarker(pointer);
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
            pointer.TriggerNeedsRelease |= pointer.TriggerPressed;
            if (!pointer.MissingTriggerLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning(
                    $"XR trigger input unavailable for the {pointer.HandName} controller; reaching still works.");
                pointer.MissingTriggerLogged = true;
            }
        }

        var trackingToWorld = camera.transform.rotation * Quaternion.Inverse(headRotation);
        var origin = camera.transform.position + trackingToWorld * (localPosition - headPosition);
        pointer.LocalPosition = localPosition;
        pointer.TrackingToWorld = trackingToWorld;
        UpdateControllerMarker(pointer, camera, origin, trackingToWorld * localRotation);
        var cursorScreen = camera.WorldToScreenPoint(origin);
        pointer.ScreenPosition = new Vector2(cursorScreen.x, cursorScreen.y);

        if (raycaster == null)
        {
            pointer.TriggerNeedsRelease |= pointer.TriggerPressed;
            pointer.TriggerPressedThisFrame = false;
            return;
        }

        if (pointer.HeldControl != null && pointer.TriggerPressedThisFrame)
        {
            if (pointer.HeldControl.isActiveAndEnabled)
                pointer.ControlTarget = pointer.HeldControl;
            else
                pointer.TriggerPressedThisFrame = false;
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
            var control = collider.GetComponentInParent<PhysicsInteractionInput_Base>();
            var trigger = control == null ? collider.GetComponentInParent<MouseHittableTrigger>() : null;
            if (control != null && !control.isActiveAndEnabled)
                continue;
            if (control == null && (trigger == null || !trigger.isActiveAndEnabled))
                continue;
            // Large trigger volumes (such as the driver's seat) must not mask cab controls.
            var priority = control != null ? 0 : collider.bounds.size.sqrMagnitude > 0.25f ? 2 : 1;
            if (priority > bestPriority || (priority == bestPriority && distance > closestDistance))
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
            var targetScreen = camera.WorldToScreenPoint(closest);
            pointer.ScreenPosition = new Vector2(targetScreen.x, targetScreen.y);
        }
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
        var control = pointer.ControlTarget;
        if (pointer.TriggerPressedThisFrame && !pointer.TriggerPressed)
        {
            if (control != null)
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
                        var handLocal = pointer.Marker != null
                            ? control.transform.InverseTransformPoint(pointer.Marker.transform.position)
                            : Vector3.zero;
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

    private void UpdateHeldControllerInputs()
    {
        UpdateHeldControllerInput(_leftController);
        if (_rightController.HeldControl != _leftController.HeldControl)
            UpdateHeldControllerInput(_rightController);
    }

    private static void UpdateHeldControllerInput(ControllerPointerState pointer)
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
        _desiredCabOutlines.Clear();
        if (SimRailVrHeadTrackingPlugin.CabHighlightEnabled.Value)
        {
            CollectControllerOutlines(_leftController, _desiredCabOutlines);
            CollectControllerOutlines(_rightController, _desiredCabOutlines);
        }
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
            (pointer.Outlines.Count == 0 && Time.unscaledTime >= pointer.NextOutlineRetry))
        {
            pointer.Outlines.Clear();
            FindCabControlOutlines(pointer);
            pointer.NextOutlineRetry = Time.unscaledTime + 1f;
        }
        foreach (var outline in pointer.Outlines)
        {
            if (outline != null && outline.gameObject.activeInHierarchy)
                desiredOutlines.Add(outline);
        }
    }

    private void FindCabControlOutlines(ControllerPointerState pointer)
    {
        var target = pointer.Target;
        if (target == null)
            return;

        if (pointer.ControlTarget != null)
        {
            foreach (var outliner in UnityEngine.Object.FindObjectsOfType<CabinOutliner>())
            {
                if (outliner == null || !outliner.isActiveAndEnabled ||
                    !OwnsCabControl(outliner, target.transform))
                    continue;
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
        HideControllerMarker(_leftController);
        HideControllerMarker(_rightController);
        _leftController.TriggerNeedsRelease |= _leftController.TriggerPressed;
        _rightController.TriggerNeedsRelease |= _rightController.TriggerPressed;
        _leftController.PreviousControlTarget = _leftController.ControlTarget;
        _leftController.PreviousTriggerTarget = _leftController.TriggerTarget;
        _leftController.PreviousTarget = _leftController.Target;
        _leftController.ControlTarget = null;
        _leftController.TriggerTarget = null;
        _leftController.TriggerPressedThisFrame = false;

        _rightController.PreviousControlTarget = _rightController.ControlTarget;
        _rightController.PreviousTriggerTarget = _rightController.TriggerTarget;
        _rightController.PreviousTarget = _rightController.Target;
        _rightController.ControlTarget = null;
        _rightController.TriggerTarget = null;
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
            transform.localScale = Vector3.one * 0.001f;
            canvas.worldCamera = camera;
            canvas.renderMode = RenderMode.WorldSpace;
            SimRailVrHeadTrackingPlugin.Logger.LogInfo($"Anchored menu canvas '{canvas.name}'.");
        }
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
