using System;
using System.Collections.Generic;
using Assets.GameMenu.BehaviourScripts;
using Assets.InternalAssets.Prefabs.Core;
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

[BepInPlugin("simrail.vr.head-tracking", "SimRail VR Head Tracking", "0.5.1")]
public sealed class SimRailVrHeadTrackingPlugin : BasePlugin
{
    internal static ManualLogSource Logger = null!;
    internal static ConfigEntry<float> SmoothingSeconds = null!;
    internal static ConfigEntry<float> MenuPanelDistance = null!;

    public override void Load()
    {
        Logger = Log;
        SmoothingSeconds = Config.Bind("Tracking", "SmoothingSeconds", 0f,
            "Pose smoothing time in seconds, from 0 to 0.1. Zero uses the raw headset pose.");
        MenuPanelDistance = Config.Bind("Menu", "PanelDistanceMeters", 10f,
            "Distance to the main menu in meters, from 1 to 10.");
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
            if (_measuring)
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
        if (!Application.isFocused || mouse == null || !mouse.rightButton.isPressed)
        {
            ReleaseMouse();
            return;
        }

        if (!_mouseCaptured)
        {
            _previousCursorLock = Cursor.lockState;
            _previousCursorVisible = Cursor.visible;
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

    private static void LogUiSnapshot()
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
                $"hit={(hit == null ? "none" : hit.name)}, distance={CameraOnMouseRaycast.LastHitDistance:F3}.");
        }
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
