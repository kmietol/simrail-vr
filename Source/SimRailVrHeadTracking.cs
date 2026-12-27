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
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;

[BepInPlugin("simrail.vr.head-tracking", "SimRail VR Head Tracking", "0.9.0")]
public sealed class SimRailVrHeadTrackingPlugin : BasePlugin
{
    internal static ManualLogSource Logger = null!;
    internal static ConfigEntry<float> SmoothingSeconds = null!;
    internal static ConfigEntry<float> MenuPanelDistance = null!;
    internal static ConfigEntry<bool> CabHighlightEnabled = null!;
    internal static ConfigEntry<bool> HeadAimEnabled = null!;
    internal static ConfigEntry<float> AimAssistRadius = null!;
    internal static ConfigEntry<float> CabMouseSensitivity = null!;

    public override void Load()
    {
        Logger = Log;
        SmoothingSeconds = Config.Bind("Tracking", "SmoothingSeconds", 0f,
            "Pose smoothing time in seconds, from 0 to 0.1. Zero uses the raw headset pose.");
        MenuPanelDistance = Config.Bind("Menu", "PanelDistanceMeters", 10f,
            "Distance to the main menu in meters, from 1 to 10.");
        CabHighlightEnabled = Config.Bind("Interaction", "CabHighlightEnabled", true,
            "Highlight the cab control selected by SimRail's mouse raycast.");
        HeadAimEnabled = Config.Bind("Interaction", "HeadAimEnabled", true,
            "Aim cab interactions with the headset and use the mouse for small adjustments.");
        AimAssistRadius = Config.Bind("Interaction", "AimAssistRadiusMeters", 0.025f,
            "Maximum distance in meters from the mouse ray to a nearby cab control. Zero disables aim assist.");
        CabMouseSensitivity = Config.Bind("Interaction", "CabMouseSensitivity", 0.25f,
            "Cab aiming speed relative to the system mouse, from 0.05 to 2.0.");
        AddComponent<SimRailVrHeadTrackingBehaviour>();
        Log.LogInfo("Six-degree gameplay tracking loaded. F10 recenters, F9 measures shake, and right mouse rotates the view.");
    }
}

public sealed class SimRailVrHeadTrackingBehaviour : MonoBehaviour
{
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
    private Camera? _aimCamera;
    private Camera? _nativeRayCamera;
    private CameraOnMouseRaycast? _aimRaycaster;
    private bool _unsupportedAimCameraLogged;
    private bool _aimSetupLogged;
    private string _aimAssistTarget = "none";
    private bool _aimDirectRayLogged;
    private bool _aimSphereCastLogged;
    private bool _aimSelectionLogged;
    private bool _invalidAimRadiusLogged;
    private bool _invalidMouseSensitivityLogged;
    private bool _invalidAimViewportLogged;
    private bool _aimHasMousePosition;
    private bool _aimHasVirtualPosition;
    private bool _aimHasDirection;
    private bool _aimWasLeftPressed;
    private bool _aimWarpPending;
    private Vector2 _aimMousePosition;
    private Vector2 _aimRawMousePosition;
    private Vector2 _aimVirtualPosition;
    private Vector3 _aimLocalDirection;
    private Vector3 _aimLastHeadPosition;
    private Quaternion _aimLastHeadRotation;
    private float _nextAimCheck;
    private GameObject? _highlightTarget;
    private string _highlightSource = "none";
    private int _highlightOutlineCount;
    private float _nextHighlightRetry;
    private float _nextHighlightWarning;
    private Camera? _camera;
    private Transform? _parent;
    private bool _menuMode;
    private float _nextMenuScan;
    private Vector3 _menuOrigin;
    private Quaternion _menuRotation;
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
    private Vector3 _measurementHeadPosition;
    private Quaternion _measurementHeadRotation;
    private Vector3 _measurementParentPosition;
    private Quaternion _measurementParentRotation;

    public SimRailVrHeadTrackingBehaviour(IntPtr pointer) : base(pointer) { }

    public void Update()
    {
        var mouse = Mouse.current;
        if (!SimRailVrHeadTrackingPlugin.HeadAimEnabled.Value || !Application.isFocused ||
            _camera == null || _menuMode || _invalidPoseLogged || Camera.main != _camera ||
            _camera.transform.parent != _parent || MainCameraController.GetControllerInstance() == null ||
            mouse == null || mouse.rightButton.isPressed || Cursor.lockState == CursorLockMode.Locked ||
            InGameMenuBehaviour.IsAnyMenuOpened)
        {
            RestoreRaycasterCamera();
            return;
        }

        var raycaster = CameraOnMouseRaycast.Instance;
        if (raycaster == null || !CameraOnMouseRaycast.IsEnabled())
        {
            RestoreRaycasterCamera();
            return;
        }
        if (_aimRaycaster != raycaster)
        {
            if (_aimRaycaster != null)
                RestoreRaycasterCamera();
            _aimRaycaster = raycaster;
        }
        var currentCamera = raycaster.m_Camera;
        if (_aimCamera == null || currentCamera != _aimCamera)
        {
            _nativeRayCamera = currentCamera;
            if (currentCamera != _camera)
            {
                if (!_unsupportedAimCameraLogged)
                {
                    SimRailVrHeadTrackingPlugin.Logger.LogWarning(
                        "Head aim is paused because the game's raycaster is using a different camera.");
                    _unsupportedAimCameraLogged = true;
                }
                return;
            }
        }
        _unsupportedAimCameraLogged = false;
        if (_aimCamera == null)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogInfo("Cab aim: creating interaction camera.");
            var aimObject = new GameObject("SimRail VR interaction camera");
            _aimCamera = aimObject.AddComponent<Camera>();
            _aimCamera.enabled = false;
            SimRailVrHeadTrackingPlugin.Logger.LogInfo("Cab aim: interaction camera created.");
        }

        if (!_aimSetupLogged)
            SimRailVrHeadTrackingPlugin.Logger.LogInfo("Cab aim: configuring interaction camera.");
        _aimCamera.CopyFrom(_camera);
        _aimCamera.enabled = false;
        _aimCamera.stereoTargetEye = StereoTargetEyeMask.None;
        var aimTransform = _aimCamera.transform;
        var headTransform = _camera.transform;
        aimTransform.SetPositionAndRotation(headTransform.position, headTransform.rotation);
        var mousePosition = mouse.position.ReadValue();
        var leftPressed = mouse.leftButton.isPressed;
        if (!UpdateVirtualAimPosition(mouse, mousePosition))
        {
            RestoreRaycasterCamera();
            return;
        }
        var physicalRay = _aimCamera.ScreenPointToRay(new Vector3(mousePosition.x, mousePosition.y, 0f));
        var virtualRay = _aimCamera.ScreenPointToRay(new Vector3(_aimVirtualPosition.x, _aimVirtualPosition.y, 0f));
        aimTransform.rotation = Quaternion.FromToRotation(physicalRay.direction, virtualRay.direction) * aimTransform.rotation;
        var directionReference = leftPressed && _parent != null ? _parent.rotation : headTransform.rotation;
        var headMoved = Quaternion.Angle(headTransform.rotation, _aimLastHeadRotation) > 0.2f ||
            (headTransform.position - _aimLastHeadPosition).sqrMagnitude > 0.000004f;
        if ((!leftPressed || mouse.leftButton.wasPressedThisFrame || !_aimHasDirection) &&
            (!_aimHasMousePosition || _aimWasLeftPressed || mouse.leftButton.wasPressedThisFrame ||
             (_aimVirtualPosition - _aimMousePosition).sqrMagnitude > 0.01f ||
             headMoved || Time.unscaledTime >= _nextAimCheck))
        {
            _aimAssistTarget = "none";
            ApplyAimAssist(raycaster, mousePosition);
            var selectedRay = _aimCamera.ScreenPointToRay(new Vector3(mousePosition.x, mousePosition.y, 0f));
            _aimLocalDirection = Quaternion.Inverse(directionReference) * selectedRay.direction;
            _aimHasDirection = true;
            _aimMousePosition = _aimVirtualPosition;
            _aimLastHeadRotation = headTransform.rotation;
            _aimLastHeadPosition = headTransform.position;
            _aimHasMousePosition = true;
            _nextAimCheck = Time.unscaledTime + 0.1f;
        }
        else
        {
            var currentRay = _aimCamera.ScreenPointToRay(new Vector3(mousePosition.x, mousePosition.y, 0f));
            aimTransform.rotation = Quaternion.FromToRotation(currentRay.direction, directionReference * _aimLocalDirection) *
                aimTransform.rotation;
        }
        _aimWasLeftPressed = leftPressed;
        raycaster.m_Camera = _aimCamera;
        if (!_aimSetupLogged)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogInfo("Cab aim: interaction camera assigned.");
            _aimSetupLogged = true;
        }
    }

    private bool UpdateVirtualAimPosition(Mouse mouse, Vector2 mousePosition)
    {
        var viewport = _aimCamera!.pixelRect;
        if (viewport.width <= 1f || viewport.height <= 1f)
        {
            if (!_invalidAimViewportLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cab aim has an invalid camera viewport; using the game's raycast.");
                _invalidAimViewportLogged = true;
            }
            return false;
        }
        _invalidAimViewportLogged = false;
        var configuredSensitivity = SimRailVrHeadTrackingPlugin.CabMouseSensitivity.Value;
        if (float.IsNaN(configuredSensitivity))
        {
            if (!_invalidMouseSensitivityLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cab mouse sensitivity is NaN; using the game's raycast.");
                _invalidMouseSensitivityLogged = true;
            }
            return false;
        }
        _invalidMouseSensitivityLogged = false;
        var sensitivity = Mathf.Clamp(configuredSensitivity, 0.05f, 2f);
        if (!_aimHasVirtualPosition)
        {
            _aimVirtualPosition = viewport.center;
            _aimHasVirtualPosition = true;
        }
        else if (!_aimWarpPending && (!mouse.leftButton.isPressed || mouse.leftButton.wasPressedThisFrame))
        {
            _aimVirtualPosition += (mousePosition - _aimRawMousePosition) * sensitivity;
        }
        _aimWarpPending = false;
        _aimRawMousePosition = mousePosition;
        var center = viewport.center;
        _aimVirtualPosition = new Vector2(
            Mathf.Clamp(_aimVirtualPosition.x, center.x - viewport.width * 0.15f, center.x + viewport.width * 0.15f),
            Mathf.Clamp(_aimVirtualPosition.y, center.y - viewport.height * 0.15f, center.y + viewport.height * 0.15f));

        var margin = Mathf.Clamp(Mathf.Min(viewport.width, viewport.height) * 0.02f, 4f, 20f);
        if (!mouse.leftButton.isPressed && !_aimWasLeftPressed && !mouse.rightButton.isPressed &&
            !mouse.middleButton.isPressed && !mouse.forwardButton.isPressed && !mouse.backButton.isPressed &&
            viewport.Contains(mousePosition) &&
            (mousePosition.x <= viewport.xMin + margin || mousePosition.x >= viewport.xMax - margin ||
             mousePosition.y <= viewport.yMin + margin || mousePosition.y >= viewport.yMax - margin))
        {
            mouse.WarpCursorPosition(viewport.center);
            _aimWarpPending = true;
        }
        return true;
    }

    private void RefreshHeadAimPose(Camera camera)
    {
        var mouse = Mouse.current;
        if (_aimRaycaster == null || _aimCamera == null || !_aimHasDirection || mouse == null ||
            _aimRaycaster.m_Camera != _aimCamera)
            return;

        var head = camera.transform;
        var aimTransform = _aimCamera.transform;
        aimTransform.SetPositionAndRotation(head.position, head.rotation);
        var mousePosition = mouse.position.ReadValue();
        var ray = _aimCamera.ScreenPointToRay(new Vector3(mousePosition.x, mousePosition.y, 0f));
        var reference = _aimWasLeftPressed && _parent != null ? _parent.rotation : head.rotation;
        aimTransform.rotation = Quaternion.FromToRotation(ray.direction, reference * _aimLocalDirection) *
            aimTransform.rotation;
    }

    private void ApplyAimAssist(CameraOnMouseRaycast raycaster, Vector2 mousePosition)
    {
        var configuredRadius = SimRailVrHeadTrackingPlugin.AimAssistRadius.Value;
        if (float.IsNaN(configuredRadius))
        {
            if (!_invalidAimRadiusLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Aim assist radius is NaN; aim assistance is disabled.");
                _invalidAimRadiusLogged = true;
            }
            return;
        }
        _invalidAimRadiusLogged = false;
        var radius = Mathf.Clamp(configuredRadius, 0f, 0.1f);
        if (radius <= 0f || _aimCamera == null || _aimCamera.orthographic || raycaster.MaxDistance <= 0f)
            return;

        var ray = _aimCamera.ScreenPointToRay(new Vector3(mousePosition.x, mousePosition.y, 0f));
        var mask = raycaster.HitMask.value;
        if (!_aimDirectRayLogged)
            SimRailVrHeadTrackingPlugin.Logger.LogInfo("Cab aim assist: checking direct ray.");
        var hasDirectHit = Physics.Raycast(ray, out RaycastHit directHit, raycaster.MaxDistance, mask,
            QueryTriggerInteraction.UseGlobal);
        if (!_aimDirectRayLogged)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogInfo("Cab aim assist: direct ray completed.");
            _aimDirectRayLogged = true;
        }
        if (hasDirectHit && directHit.collider != null &&
            directHit.collider.GetComponentInParent<PhysicsInteractionInput_Base>() != null)
            return;

        if (!_aimSphereCastLogged)
            SimRailVrHeadTrackingPlugin.Logger.LogInfo("Cab aim assist: checking nearby controls.");
        var hits = Physics.SphereCastAll(ray, radius, raycaster.MaxDistance, mask,
            QueryTriggerInteraction.UseGlobal);
        if (!_aimSphereCastLogged)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogInfo("Cab aim assist: nearby-control query completed.");
            _aimSphereCastLogged = true;
        }
        var bestDistance = radius * radius;
        var bestPoint = Vector3.zero;
        PhysicsInteractionInput_Base? bestControl = null;
        foreach (var hit in hits)
        {
            var collider = hit.collider;
            if (collider == null)
                continue;
            var control = collider.GetComponentInParent<PhysicsInteractionInput_Base>();
            if (control == null || !control.isActiveAndEnabled)
                continue;
            var point = hit.point - hit.normal * 0.002f;
            var offset = point - ray.origin;
            var alongRay = Vector3.Dot(offset, ray.direction);
            if (alongRay <= 0f)
                continue;
            var distance = (offset - ray.direction * alongRay).sqrMagnitude;
            if (distance >= bestDistance)
                continue;
            var toPoint = point - _aimCamera.transform.position;
            if (toPoint.sqrMagnitude < 0.000001f ||
                !Physics.Raycast(_aimCamera.transform.position, toPoint.normalized, out RaycastHit verifiedHit,
                    raycaster.MaxDistance, mask, QueryTriggerInteraction.UseGlobal) ||
                verifiedHit.collider == null ||
                verifiedHit.collider.GetComponentInParent<PhysicsInteractionInput_Base>() != control)
                continue;
            bestDistance = distance;
            bestPoint = point;
            bestControl = control;
        }
        if (bestControl == null)
            return;

        var direction = (bestPoint - _aimCamera.transform.position).normalized;
        _aimCamera.transform.rotation = Quaternion.FromToRotation(ray.direction, direction) * _aimCamera.transform.rotation;
        _aimAssistTarget = bestControl.name;
        if (!_aimSelectionLogged)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogInfo("Cab aim assist: selected a nearby control.");
            _aimSelectionLogged = true;
        }
    }

    private void RestoreRaycasterCamera()
    {
        if (_aimRaycaster != null && _aimCamera != null && _aimRaycaster.m_Camera == _aimCamera)
            _aimRaycaster.m_Camera = _nativeRayCamera;
        _aimRaycaster = null;
        _nativeRayCamera = null;
        _aimAssistTarget = "none";
        _aimHasMousePosition = false;
        _aimHasVirtualPosition = false;
        _aimHasDirection = false;
        _aimWasLeftPressed = false;
        _aimWarpPending = false;
    }

    private void ReleaseInteractionCamera()
    {
        RestoreRaycasterCamera();
        if (_aimCamera != null)
            UnityEngine.Object.Destroy(_aimCamera.gameObject);
        _aimCamera = null;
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
            RestoreRaycasterCamera();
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
            _menuMode = menuMode;
            _basePosition = transform.localPosition;
            _baseRotation = transform.localRotation;
            _menuOrigin = transform.position;
            _menuRotation = transform.rotation;
            _nextMenuScan = 0f;
            Recenter(position, rotation);
            SimRailVrHeadTrackingPlugin.Logger.LogInfo($"Tracking {(menuMode ? "menu" : "gameplay")} camera '{camera.name}'.");
        }

        var keyboard = Keyboard.current;
        if (Application.isFocused && keyboard != null && keyboard.f9Key.wasPressedThisFrame)
        {
            if (keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed)
                RecenterCabAim();
            else if (_measuring)
                EndMeasurement("stopped by F9");
            else
                StartMeasurement();
        }
        if (Application.isFocused && keyboard != null && keyboard.f10Key.wasPressedThisFrame)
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
        ApplyPose(transform);
        if (menuMode)
            UpdateMenuPointer(camera);
        else
        {
            RefreshHeadAimPose(camera);
            UpdateCabHighlight();
        }
    }

    private void ApplyPose(Transform transform)
    {
        var headOffset = Quaternion.Inverse(_referenceYaw) * (_filteredPosition - _referencePosition);
        var headRotation = Quaternion.Inverse(_referenceRotation) * _filteredRotation;
        _lastAppliedPosition = _basePosition + _baseRotation * headOffset;
        _lastAppliedRotation = _baseRotation * headRotation;
        transform.localPosition = _lastAppliedPosition;
        transform.localRotation = _lastAppliedRotation;
        _hasAppliedPose = true;
    }

    public void OnDisable()
    {
        ReleaseMouse();
        ReleaseCamera();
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

    private void RecenterCabAim()
    {
        var mouse = Mouse.current;
        if (_menuMode || _camera == null || !SimRailVrHeadTrackingPlugin.HeadAimEnabled.Value ||
            mouse == null || mouse.leftButton.isPressed || mouse.rightButton.isPressed ||
            mouse.middleButton.isPressed || mouse.forwardButton.isPressed || mouse.backButton.isPressed ||
            InGameMenuBehaviour.IsAnyMenuOpened || CameraOnMouseRaycast.Instance == null ||
            !CameraOnMouseRaycast.IsEnabled())
        {
            SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cab aim could not be recentered in the current state.");
            return;
        }
        var viewport = _camera.pixelRect;
        if (viewport.width <= 1f || viewport.height <= 1f)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cab aim could not be recentered because the camera viewport is invalid.");
            return;
        }

        ReleaseMouse();
        Cursor.lockState = CursorLockMode.None;
        _freeCursorLock = Cursor.lockState;
        _freeCursorVisible = Cursor.visible;
        _hasFreeCursorState = true;
        _aimVirtualPosition = viewport.center;
        _aimRawMousePosition = mouse.position.ReadValue();
        _aimHasVirtualPosition = true;
        _aimHasMousePosition = false;
        _aimHasDirection = false;
        _aimWasLeftPressed = false;
        mouse.WarpCursorPosition(viewport.center);
        _aimWarpPending = true;
        SimRailVrHeadTrackingPlugin.Logger.LogInfo("Cab aim recentered.");
    }

    private void ReleaseCamera()
    {
        if (_measuring)
            EndMeasurement("camera changed or tracking stopped");
        ReleaseInteractionCamera();
        ClearCabHighlight();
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
        _hasAppliedPose = false;
        _hasFreeCursorState = false;
    }

    private void UpdateCabHighlight()
    {
        var mouse = Mouse.current;
        if (!SimRailVrHeadTrackingPlugin.CabHighlightEnabled.Value || !Application.isFocused ||
            mouse == null || mouse.rightButton.isPressed || InGameMenuBehaviour.IsAnyMenuOpened ||
            CameraOnMouseRaycast.Instance == null || !CameraOnMouseRaycast.IsEnabled() ||
            CameraOnMouseRaycast.LastHitObject == null)
        {
            ClearCabHighlight();
            return;
        }

        var physicsControl = CameraOnMouseRaycast.m_LastPhysicsBtn;
        var trigger = CameraOnMouseRaycast.m_LastHit;
        var target = physicsControl != null ? physicsControl.gameObject :
            trigger != null ? trigger.gameObject : null;
        if (target == null)
        {
            ClearCabHighlight();
            return;
        }
        if (_highlightTarget == target && (_highlightOutlineCount > 0 || Time.unscaledTime < _nextHighlightRetry))
            return;

        ClearCabHighlight();
        _highlightTarget = target;
        _nextHighlightRetry = Time.unscaledTime + 1f;

        if (physicsControl != null)
            FindCabControlOutlines(target);
        else if (trigger != null)
        {
            var tooltip = trigger.GetComponent<GeneralTooltipController>();
            if (tooltip != null && tooltip.outlinesCustomPass != null)
            {
                _highlightSource = "tooltip";
                foreach (var outline in tooltip.outlinesCustomPass)
                    EnableCabOutline(outline);
            }
        }

        if (_highlightOutlineCount == 0 && Time.unscaledTime >= _nextHighlightWarning)
        {
            _nextHighlightWarning = Time.unscaledTime + 5f;
            SimRailVrHeadTrackingPlugin.Logger.LogWarning(
                $"No active outline found for selected cab object '{target.name}'; press F9 for selection details.");
        }
    }

    private void FindCabControlOutlines(GameObject target)
    {
        foreach (var outliner in UnityEngine.Object.FindObjectsOfType<CabinOutliner>())
        {
            if (outliner == null || !outliner.isActiveAndEnabled || !OwnsCabControl(outliner, target.transform))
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
                _highlightSource = "cab outliner";
                for (var i = 0; i < outlines.Count; i++)
                    EnableCabOutline(outlines[i]);
                if (_highlightOutlineCount > 0)
                    return;
            }
        }

        _highlightSource = "control children";
        foreach (var outline in target.GetComponentsInChildren<OutlineCustomPass>(true))
            EnableCabOutline(outline);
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

    private void EnableCabOutline(OutlineCustomPass outline)
    {
        if (outline == null || !outline.gameObject.activeInHierarchy)
            return;
        _highlightOutlineCount++;
        if (outline.enabled)
            return;
        outline.enabled = true;
        _enabledCabOutlines.Add(outline);
    }

    private void ClearCabHighlight()
    {
        foreach (var outline in _enabledCabOutlines)
        {
            if (outline != null)
                outline.enabled = false;
        }
        _enabledCabOutlines.Clear();
        _highlightTarget = null;
        _highlightSource = "none";
        _highlightOutlineCount = 0;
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
            _menuPointer.transform.localPosition = new Vector3(point.x, point.y, -1f);
            _menuPointer.transform.SetAsLastSibling();
            _menuPointer.SetActive(true);
        }
        else
        {
            _menuPointer.SetActive(false);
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
        SimRailVrHeadTrackingPlugin.Logger.LogInfo("Shake measurement started for 10 seconds; hold your head still.");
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
            $"UI cabHighlight: target={(_highlightTarget == null ? "none" : _highlightTarget.name)}, " +
            $"source={_highlightSource}, outlines={_highlightOutlineCount}, " +
            $"pluginEnabled={_enabledCabOutlines.Count}.");
        SimRailVrHeadTrackingPlugin.Logger.LogInfo(
            $"UI cabAim: active={(_aimRaycaster != null && _aimCamera != null && _aimRaycaster.m_Camera == _aimCamera)}, " +
            $"assist={_aimAssistTarget}, virtualMouse={_aimVirtualPosition}, " +
            $"sensitivity={SimRailVrHeadTrackingPlugin.CabMouseSensitivity.Value:F2}, " +
            $"configuredRadius={SimRailVrHeadTrackingPlugin.AimAssistRadius.Value:F3}m.");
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
            _totalFrameTime += frameTime;
            _maxFrameTime = Mathf.Max(_maxFrameTime, frameTime);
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
            $"maxHeadStepDeg={_maxHeadAngle:F3}, maxHeadStepMm={1000f * _maxHeadDistance:F3}, " +
            $"maxParentStepDeg={_maxParentAngle:F3}, maxParentStepMm={1000f * _maxParentDistance:F3}, " +
            $"maxCameraOverwriteDeg={_maxCameraOverwriteAngle:F3}, maxCameraOverwriteMm={1000f * _maxCameraOverwriteDistance:F3}, " +
            $"cameraOverwriteFrames={_cameraOverwriteFrames}.");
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

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
