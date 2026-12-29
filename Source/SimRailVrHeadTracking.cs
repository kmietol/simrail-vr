using System;
using System.Collections.Generic;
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
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;

[BepInPlugin("simrail.vr.head-tracking", "SimRail VR Head Tracking", "0.12.6")]
public sealed class SimRailVrHeadTrackingPlugin : BasePlugin
{
    internal static ManualLogSource Logger = null!;
    internal static ConfigEntry<float> SmoothingSeconds = null!;
    internal static ConfigEntry<bool> LatePoseUpdate = null!;
    internal static ConfigEntry<float> LeanScale = null!;
    internal static ConfigEntry<float> MenuPanelDistance = null!;
    internal static ConfigEntry<bool> MenuBlackBackground = null!;
    internal static ConfigEntry<bool> GameplayHudEnabled = null!;
    internal static ConfigEntry<float> GameplayHudDistance = null!;
    internal static ConfigEntry<bool> CabHighlightEnabled = null!;
    internal static ConfigEntry<bool> HeadAimEnabled = null!;
    internal static ConfigEntry<float> AimAssistRadius = null!;
    internal static ConfigEntry<float> GazeHorizontalOffsetPercent = null!;
    internal static ConfigEntry<float> GazeVerticalOffsetPercent = null!;
    internal static ConfigEntry<Key> GazeAimKey = null!;
    internal static ConfigEntry<Key> RecenterKey = null!;
    internal static ConfigEntry<Key> LatePoseToggleKey = null!;
    internal static ConfigEntry<Key> MeasurementKey = null!;
    internal static bool HeadAimActive;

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
        GameplayHudEnabled = Config.Bind("GameplayHUD", "Enabled", true,
            "Display the gameplay HUD and its dialogs in the headset.");
        GameplayHudDistance = Config.Bind("GameplayHUD", "PanelDistanceMeters", 1.2f,
            "Distance to the gameplay HUD in meters, from 0.3 to 5.");
        CabHighlightEnabled = Config.Bind("Interaction", "CabHighlightEnabled", true,
            "Highlight the cab control selected by SimRail's mouse raycast.");
        HeadAimEnabled = Config.Bind("Interaction", "HeadAimEnabled", true,
            "Enable headset aiming when the plugin starts. Controls.GazeAimKey toggles it during gameplay.");
        AimAssistRadius = Config.Bind("Interaction", "AimAssistRadiusMeters", 0.035f,
            "Maximum distance in meters from the gaze ray to a nearby cab control. Zero disables aim assist.");
        GazeHorizontalOffsetPercent = Config.Bind("Interaction", "GazeHorizontalOffsetPercent", 0f,
            "Horizontal gaze offset as a percentage of the viewport width, from -10 to 10. Negative values aim left.");
        GazeVerticalOffsetPercent = Config.Bind("Interaction", "GazeVerticalOffsetPercent", 0f,
            "Vertical gaze offset as a percentage of the viewport height, from -10 to 10. Negative values aim lower.");
        GazeAimKey = Config.Bind("Controls", "GazeAimKey", Key.F9,
            "Key to toggle gaze aiming. Use without Shift or Ctrl.");
        RecenterKey = Config.Bind("Controls", "RecenterKey", Key.F10,
            "Key to recenter the headset. Use without Ctrl.");
        LatePoseToggleKey = Config.Bind("Controls", "LatePoseToggleKey", Key.F10,
            "Key to toggle late pose update. Hold Ctrl.");
        MeasurementKey = Config.Bind("Controls", "MeasurementKey", Key.F9,
            "Key to start or stop the shake measurement. Hold Shift.");
        HeadAimActive = HeadAimEnabled.Value;
        AddComponent<SimRailVrHeadTrackingBehaviour>();
        Log.LogInfo(
            $"Six-degree gameplay tracking loaded. {GazeAimKey.Value} toggles gaze aim, {RecenterKey.Value} recenters the headset, Ctrl+{LatePoseToggleKey.Value} toggles late pose, and Shift+{MeasurementKey.Value} measures motion.");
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
    private bool _invalidAimViewportLogged;
    private bool _invalidGazeOffsetLogged;
    private bool _aimHasDirection;
    private bool _aimWasLeftPressed;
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
    private HudCanvasSnapshot? _hudCanvas;
    private float _nextHudScan;
    private bool _unsupportedHudLogged;
    private bool _invalidHudDistanceLogged;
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

    public void Update()
    {
        var mouse = Mouse.current;
        if (_hudCanvas != null)
            EnsureHudCameraMask(_hudCanvas);
        if (!SimRailVrHeadTrackingPlugin.HeadAimActive || !Application.isFocused ||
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
        var viewport = _aimCamera.pixelRect;
        if (viewport.width <= 1f || viewport.height <= 1f)
        {
            if (!_invalidAimViewportLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cab aim has an invalid camera viewport; using the game's raycast.");
                _invalidAimViewportLogged = true;
            }
            RestoreRaycasterCamera();
            return;
        }
        _invalidAimViewportLogged = false;
        var horizontalOffset = SimRailVrHeadTrackingPlugin.GazeHorizontalOffsetPercent.Value;
        var verticalOffset = SimRailVrHeadTrackingPlugin.GazeVerticalOffsetPercent.Value;
        if (float.IsNaN(horizontalOffset) || float.IsNaN(verticalOffset))
        {
            if (!_invalidGazeOffsetLogged)
            {
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Gaze viewport offset is NaN; using the game's raycast.");
                _invalidGazeOffsetLogged = true;
            }
            RestoreRaycasterCamera();
            return;
        }
        _invalidGazeOffsetLogged = false;
        var physicalRay = _aimCamera.ScreenPointToRay(new Vector3(mousePosition.x, mousePosition.y, 0f));
        var center = viewport.center;
        var gazeX = center.x + viewport.width * Mathf.Clamp(horizontalOffset, -10f, 10f) / 100f;
        var gazeY = center.y + viewport.height * Mathf.Clamp(verticalOffset, -10f, 10f) / 100f;
        var gazeRay = _aimCamera.ScreenPointToRay(new Vector3(gazeX, gazeY, 0f));
        aimTransform.rotation = Quaternion.FromToRotation(physicalRay.direction, gazeRay.direction) * aimTransform.rotation;
        var directionReference = leftPressed && _parent != null ? _parent.rotation : headTransform.rotation;
        var headMoved = Quaternion.Angle(headTransform.rotation, _aimLastHeadRotation) > 0.2f ||
            (headTransform.position - _aimLastHeadPosition).sqrMagnitude > 0.000004f;
        if ((!leftPressed || mouse.leftButton.wasPressedThisFrame || !_aimHasDirection) &&
            (!_aimHasDirection || _aimWasLeftPressed || mouse.leftButton.wasPressedThisFrame ||
             headMoved || Time.unscaledTime >= _nextAimCheck))
        {
            _aimAssistTarget = "none";
            ApplyAimAssist(raycaster, mousePosition, _aimHasDirection);
            var selectedRay = _aimCamera.ScreenPointToRay(new Vector3(mousePosition.x, mousePosition.y, 0f));
            _aimLocalDirection = Quaternion.Inverse(directionReference) * selectedRay.direction;
            _aimHasDirection = true;
            _aimLastHeadRotation = headTransform.rotation;
            _aimLastHeadPosition = headTransform.position;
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

    private void ApplyAimAssist(CameraOnMouseRaycast raycaster, Vector2 mousePosition, bool keepSelection)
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
        var directCollider = hasDirectHit ? directHit.collider : null;
        var directControl = directCollider == null ? null :
            directCollider.GetComponentInParent<PhysicsInteractionInput_Base>();
        var directTrigger = directCollider == null ? null :
            directCollider.GetComponentInParent<MouseHittableTrigger>();
        var directTarget = directControl != null ? directControl.gameObject :
            directTrigger != null ? directTrigger.gameObject : null;
        var selectedTarget = keepSelection && _highlightTarget != null && _highlightOutlineCount > 0
            ? _highlightTarget : null;
        var selectedControl = CameraOnMouseRaycast.m_LastPhysicsBtn;
        var selectedTrigger = CameraOnMouseRaycast.m_LastHit;
        if (selectedTarget != null &&
            (selectedControl == null || selectedControl.gameObject != selectedTarget) &&
            (selectedTrigger == null || selectedTrigger.gameObject != selectedTarget))
            selectedTarget = null;
        if (directTarget != null && (selectedTarget == null || directTarget == selectedTarget))
            return;

        if (!_aimSphereCastLogged)
            SimRailVrHeadTrackingPlugin.Logger.LogInfo("Cab aim assist: checking nearby controls.");
        var holdRadius = selectedTarget == null ? radius : radius * 1.5f;
        var hits = Physics.SphereCastAll(ray, holdRadius, raycaster.MaxDistance, mask,
            QueryTriggerInteraction.UseGlobal);
        if (!_aimSphereCastLogged)
        {
            SimRailVrHeadTrackingPlugin.Logger.LogInfo("Cab aim assist: nearby-control query completed.");
            _aimSphereCastLogged = true;
        }
        var bestDistance = radius * radius;
        var bestPoint = Vector3.zero;
        GameObject? bestTarget = null;
        var heldDistance = holdRadius * holdRadius;
        var heldPoint = Vector3.zero;
        GameObject? heldTarget = null;
        foreach (var hit in hits)
        {
            var collider = hit.collider;
            if (collider == null)
                continue;
            var control = collider.GetComponentInParent<PhysicsInteractionInput_Base>();
            var trigger = selectedTarget == null ? null : collider.GetComponentInParent<MouseHittableTrigger>();
            var tooltip = collider.GetComponentInParent<GeneralTooltipController>();
            var tooltipOutlines = tooltip == null ? null : tooltip.outlinesCustomPass;
            var candidate = control != null && control.isActiveAndEnabled ? control.gameObject :
                tooltip != null && tooltip.isActiveAndEnabled && tooltipOutlines != null && tooltipOutlines.Length > 0
                    ? tooltip.gameObject : null;
            var matchesSelected = selectedTarget != null &&
                ((control != null && control.isActiveAndEnabled && control.gameObject == selectedTarget) ||
                 (trigger != null && trigger.isActiveAndEnabled && trigger.gameObject == selectedTarget));
            if (!matchesSelected && candidate == null)
                continue;
            var point = hit.point - hit.normal * 0.002f;
            var offset = point - ray.origin;
            var alongRay = Vector3.Dot(offset, ray.direction);
            if (alongRay <= 0f)
                continue;
            var distance = (offset - ray.direction * alongRay).sqrMagnitude;
            var improvesHeld = matchesSelected && distance < heldDistance;
            var improvesBest = directTarget == null && candidate != null && distance < bestDistance;
            if (!improvesHeld && !improvesBest)
                continue;
            var toPoint = point - _aimCamera.transform.position;
            if (toPoint.sqrMagnitude < 0.000001f ||
                !Physics.Raycast(_aimCamera.transform.position, toPoint.normalized, out RaycastHit verifiedHit,
                    raycaster.MaxDistance, mask, QueryTriggerInteraction.UseGlobal) ||
                verifiedHit.collider == null)
                continue;
            var verifiedControl = verifiedHit.collider.GetComponentInParent<PhysicsInteractionInput_Base>();
            var verifiedTrigger = verifiedHit.collider.GetComponentInParent<MouseHittableTrigger>();
            improvesHeld = improvesHeld &&
                ((verifiedControl != null && verifiedControl.gameObject == selectedTarget) ||
                 (verifiedTrigger != null && verifiedTrigger.gameObject == selectedTarget));
            improvesBest = improvesBest &&
                ((verifiedControl != null && verifiedControl.gameObject == candidate) ||
                 (verifiedTrigger != null && verifiedTrigger.gameObject == candidate));
            if (improvesHeld)
            {
                heldDistance = distance;
                heldPoint = point;
                heldTarget = selectedTarget;
            }
            if (improvesBest)
            {
                bestDistance = distance;
                bestPoint = point;
                bestTarget = candidate;
            }
        }
        if (heldTarget != null)
        {
            bestPoint = heldPoint;
        }
        else if (directTarget != null)
            return;
        if (heldTarget == null && bestTarget == null)
            return;

        var direction = (bestPoint - _aimCamera.transform.position).normalized;
        _aimCamera.transform.rotation = Quaternion.FromToRotation(ray.direction, direction) * _aimCamera.transform.rotation;
        _aimAssistTarget = heldTarget != null ? heldTarget.name + " (held)" : bestTarget!.name;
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
        _aimHasDirection = false;
        _aimWasLeftPressed = false;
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
        else if (Application.isFocused && keyboard != null &&
            WasPressed(keyboard, SimRailVrHeadTrackingPlugin.GazeAimKey.Value) &&
            !shiftPressed && !ctrlPressed)
        {
            var mouse = Mouse.current;
            if (!menuMode && mouse != null && !mouse.leftButton.isPressed && !mouse.rightButton.isPressed &&
                !InGameMenuBehaviour.IsAnyMenuOpened)
            {
                SimRailVrHeadTrackingPlugin.HeadAimActive = !SimRailVrHeadTrackingPlugin.HeadAimActive;
                RestoreRaycasterCamera();
                ClearCabHighlight();
                SimRailVrHeadTrackingPlugin.Logger.LogInfo(
                    $"Gaze aiming {(SimRailVrHeadTrackingPlugin.HeadAimActive ? "enabled" : "disabled")}.");
            }
            else
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Cannot toggle gaze aim in the current state.");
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
        }
        else
        {
            UpdateGameplayHud(camera);
            RefreshHeadAimPose(camera);
            UpdateCabHighlight();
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
                UpdateGameplayHud(_camera);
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
        ReleaseInteractionCamera();
        ClearCabHighlight();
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
    }

    private void UpdateCabHighlight()
    {
        var mouse = Mouse.current;
        if (!SimRailVrHeadTrackingPlugin.HeadAimActive || !SimRailVrHeadTrackingPlugin.CabHighlightEnabled.Value || !Application.isFocused ||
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
                $"No active outline found for selected cab object '{target.name}'; press Shift+{SimRailVrHeadTrackingPlugin.MeasurementKey.Value} for selection details.");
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
                SimRailVrHeadTrackingPlugin.Logger.LogWarning("Gameplay HUD distance is invalid; using 1.2 meters.");
                _invalidHudDistanceLogged = true;
            }
            configuredDistance = 1.2f;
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
        var scale = 2f * distance * Mathf.Tan(fieldOfView * Mathf.Deg2Rad * 0.5f) * 0.6f /
            snapshot.OriginalSize.y;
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
            mainHud == null || !AreHudPointersVisible(mainHud))
        {
            DestroyMenuPointer();
            return;
        }
        EnsureHudPointer(snapshot.Canvas);
        _menuPointer!.transform.localScale = Vector3.one *
            Mathf.Max(1f, snapshot.OriginalSize.y / Mathf.Max(Screen.height, 1));
        PositionMenuPointer(uiCamera, snapshot.Canvas, mouse, _menuPointer!);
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

        EnsurePointer(activeCanvas);
        PositionMenuPointer(camera, activeCanvas, mouse, _menuPointer!);
    }

    private void EnsurePointer(Canvas activeCanvas)
    {
        if (_menuPointer == null || _pointerCanvas != activeCanvas)
        {
            DestroyMenuPointer();
            _pointerCanvas = activeCanvas;
            _menuPointer = CreatePointerPart("SimRail VR menu pointer", 40f, Color.black);
            _menuPointer.transform.SetParent(activeCanvas.transform, false);
            var center = CreatePointerPart("Pointer center", 24f, Color.white);
            center.transform.SetParent(_menuPointer.transform, false);
        }
    }

    private void EnsureHudPointer(Canvas activeCanvas)
    {
        if (_menuPointer != null && _pointerCanvas == activeCanvas)
            return;

        DestroyMenuPointer();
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
        _pointerCanvas = activeCanvas;
        _menuPointer = CreatePointerPart("SimRail VR HUD pointer", 20f, Color.black);
        _menuPointer.GetComponent<Image>().sprite = _hudPointerSprite;
        _menuPointer.transform.SetParent(activeCanvas.transform, false);
        var pointerCanvas = _menuPointer.AddComponent<Canvas>();
        pointerCanvas.overrideSorting = true;
        pointerCanvas.sortingLayerID = activeCanvas.sortingLayerID;
        pointerCanvas.sortingOrder = short.MaxValue;
        var center = CreatePointerPart("Pointer center", 12f, Color.white);
        center.GetComponent<Image>().sprite = _hudPointerSprite;
        center.transform.SetParent(_menuPointer.transform, false);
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
            $"UI cabHighlight: target={(_highlightTarget == null ? "none" : _highlightTarget.name)}, " +
            $"source={_highlightSource}, outlines={_highlightOutlineCount}, " +
            $"pluginEnabled={_enabledCabOutlines.Count}.");
        SimRailVrHeadTrackingPlugin.Logger.LogInfo(
            $"UI cabAim: active={(_aimRaycaster != null && _aimCamera != null && _aimRaycaster.m_Camera == _aimCamera)}, " +
            $"assist={_aimAssistTarget}, enabled={SimRailVrHeadTrackingPlugin.HeadAimActive}, " +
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

    private static bool WasPressed(Keyboard keyboard, Key key)
    {
        return key != Key.None && keyboard[key].wasPressedThisFrame;
    }

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
