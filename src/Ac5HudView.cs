using System;
using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Cameras;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Input;
using Assets.Scripts.Input.Events;
using Jundroo.Common.Math;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // 0.13.58: first-person "HUD view" camera registered in SP2's own camera
    // list (CameraManagerScript.AddCamera), selectable globally with the game's
    // normal camera-switch control. The HUD overlay was removed for now (user
    // request): this is only the clean forward camera just ahead of the nose.
    // The game rebuilds _cameraControllers in ReinitializeCameras (clearing the
    // list) when the player enters the aircraft / changes craft, which removed
    // our controller; Ac5HudView therefore checks the private list every frame
    // and re-adds the controller whenever it is missing.
    internal sealed class Ac5HudCameraController : CameraController
    {
        private AircraftScript _craft;
        private float _forwardExtent = 10f;
        private bool _extentValid;
        private bool _loggedSelected;
        private float _lookYaw;          // degrees, positive looks right
        private float _lookPitchDown;    // degrees, positive looks down (local X)
        private float _fovBase = 72f;
        private float _fovTarget = 72f;
        private float _fovCurrent = 72f;
        private float _fovVelocity;
        private bool _fovInit;
        private bool _dragging;

        public Ac5HudCameraController(CameraManagerScript manager)
            : base(manager)
        {
            Name = "AC5 HUD View";
            IsActive = true;
        }

        public override void OnSelected()
        {
            base.OnSelected();
            _extentValid = false;
            _loggedSelected = false;
            _lookYaw = 0f;
            _lookPitchDown = 0f;
            _fovVelocity = 0f;
            _fovInit = false;
            _dragging = false;
        }

        public override void OnDeselected()
        {
            base.OnDeselected();
            _loggedSelected = false;
        }

        public override bool IsRecenterAvailable
        {
            get
            {
                return _dragging ||
                    Mathf.Abs(_lookYaw) > 0.01f ||
                    Mathf.Abs(_lookPitchDown) > 0.01f ||
                    (_fovInit && Mathf.Abs(_fovTarget - _fovBase) > 0.01f);
            }
        }

        // 0.13.68: same left-button drag mapping as SP2's native interactive
        // cameras (InteractiveCameraController.HandleInput), but applied as a
        // first-person head turn: the camera stays just ahead of the nose and
        // looks around instead of orbiting away from the aircraft.
        public override void HandleInput(InputEvent e)
        {
            if (!IsSelected || e == null)
                return;
            if (e.InputButton == InputButton.Primary)
            {
                _dragging = e.InputState != InputState.End;
                try
                {
                    float dpi = 96f;
                    try
                    {
                        if (Assets.Scripts.Game.Instance != null && Assets.Scripts.Game.Instance.Device != null)
                            dpi = Mathf.Max(1f, Assets.Scripts.Game.Instance.Device.Dpi);
                    }
                    catch { }
                    Vector2 delta = e.DeltaPosition / dpi * 80f;
                    // Native interactive cameras use 0.4 degrees per axis
                    // unit and invert screen Y for pitch.
                    _lookYaw += delta.x * 0.4f;
                    _lookPitchDown -= delta.y * 0.4f;
                    _lookYaw = Mathf.Repeat(_lookYaw + 180f, 360f) - 180f;
                    _lookPitchDown = Mathf.Clamp(_lookPitchDown, -80f, 80f);
                }
                catch { }
            }
        }

        public override void HandleScroll(MouseScrollEvent e)
        {
            if (!IsSelected || e == null || e.Delta == 0f)
                return;
            if (!_fovInit)
            {
                _fovBase = Ac5TunnelPlugin.HudViewFov != null ? Ac5TunnelPlugin.HudViewFov.Value : 72f;
                _fovTarget = _fovBase;
                _fovCurrent = _fovBase;
                _fovInit = true;
            }
            // Scroll up (positive Delta) zooms in by lowering the FOV.
            // 0.13.71: the initial FOV is the widest allowed; wheel only zooms in.
            _fovTarget = Mathf.Clamp(_fovTarget - e.Delta * 5f, 20f, _fovBase);
        }

        public override void RecenterView()
        {
            base.RecenterView();
            _lookYaw = 0f;
            _lookPitchDown = 0f;
            _dragging = false;
            if (_fovInit)
                _fovTarget = _fovBase;
        }

        // 0.13.59: allow the game's own aiming HUD in this view. The
        // CameraController base returns false for both, which is why the
        // native nose reticle and the missile seeker ring were hidden while
        // AC5 HUD View was selected. Cockpit/FirstPerson cameras allow both
        // unconditionally; this forward camera behaves the same way. The
        // game still decides when each element is meaningful (gun active /
        // weapon has a target) and positions it with the current main camera.
        public override bool AllowGunReticle(Transform targetingTransform)
        {
            // 0.13.71: hide the stock gun centre reticle when the AC5 W mark is shown.
            return Ac5TunnelPlugin.HudViewShowWhiskey == null || !Ac5TunnelPlugin.HudViewShowWhiskey.Value;
        }

        public override bool AllowMissileLocking(Transform targetingTransform)
        {
            return true;
        }

        public override void Update(int frameCount)
        {
            if (!IsSelected || CameraTransform == null)
                return;
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                AircraftScript ac = (scene != null && scene.LocalPlayer != null) ? scene.LocalPlayer.Aircraft : null;
                if (ac == null)
                {
                    // On foot / between aircraft: leave the camera and let the
                    // camera manager show the normal view again.
                    if (CameraManager != null)
                        CameraManager.SwitchToDefaultCamera();
                    return;
                }
                if (!_loggedSelected)
                {
                    _loggedSelected = true;
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] HUD camera selected (craft=" +
                        (ac.Aircraft != null ? ac.Aircraft.Name : ac.name) + ", fov=" +
                        (Ac5TunnelPlugin.HudViewFov != null ? Ac5TunnelPlugin.HudViewFov.Value.ToString("F0") : "?") + ")");
                }
                if (!ReferenceEquals(ac, _craft))
                {
                    _craft = ac;
                    _extentValid = false;
                    _lookYaw = 0f;
                    _lookPitchDown = 0f;
                }
                if (!_extentValid)
                {
                    _forwardExtent = ComputeForwardExtent(ac);
                    _extentValid = true;
                }
                float baseFov = Ac5TunnelPlugin.HudViewFov != null ? Ac5TunnelPlugin.HudViewFov.Value : 72f;
                if (!_fovInit || Mathf.Abs(baseFov - _fovBase) > 0.01f)
                {
                    _fovBase = baseFov;
                    if (!_fovInit)
                    {
                        _fovTarget = baseFov;
                        _fovCurrent = baseFov;
                        _fovInit = true;
                    }
                    else
                    {
                        _fovTarget = baseFov;
                    }
                }
                _fovTarget = Mathf.Clamp(_fovTarget, 20f, _fovBase);
                _fovCurrent = Mathf.Clamp(_fovCurrent, 20f, _fovBase);
                // Smooth like the stock zoom; the wheel changes the target FOV.
                _fovCurrent = Mathf.SmoothDamp(_fovCurrent, _fovTarget, ref _fovVelocity, 0.07f,
                    float.PositiveInfinity, Time.unscaledDeltaTime);
                float clearance = Ac5TunnelPlugin.HudViewForwardClearance != null ? Ac5TunnelPlugin.HudViewForwardClearance.Value : 0.8f;
                float upOffset = Ac5TunnelPlugin.HudViewUpOffset != null ? Ac5TunnelPlugin.HudViewUpOffset.Value : 1.0f;
                Quaternion baseRot = Quaternion.Euler(ac.Rotation);
                Vector3 forward = baseRot * Vector3.forward;
                Vector3 pos = ac.Position + forward * (_forwardExtent + clearance) + (baseRot * Vector3.up) * upOffset;
                Quaternion lookRot = baseRot * Quaternion.Euler(_lookPitchDown, _lookYaw, 0f);
                CameraTransform.SetPositionAndRotation(pos, lookRot);
                CameraManager.SetCameraFov(Mathf.Clamp(_fovCurrent, 20f, _fovBase));
            }
            catch { }
        }

        // Maximum forward reach of the local aircraft's mesh renderers from its
        // position along the nose direction; the camera sits just beyond it so
        // the model cannot obstruct the forward view.
        private static float ComputeForwardExtent(AircraftScript ac)
        {
            float result = 10f;
            try
            {
                Quaternion rot = Quaternion.Euler(ac.Rotation);
                Vector3 fwd = rot * Vector3.forward;
                Vector3 basePos = ac.Position;
                MeshRenderer[] rs = ac.GetComponentsInChildren<MeshRenderer>(true);
                float best = 0f;
                for (int i = 0; i < rs.Length; i++)
                {
                    MeshRenderer r = rs[i];
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy)
                        continue;
                    Bounds b = r.bounds;
                    Vector3 c = b.center;
                    Vector3 e = b.extents;
                    for (int k = 0; k < 8; k++)
                    {
                        Vector3 p = c + new Vector3(
                            (k & 1) == 0 ? -e.x : e.x,
                            (k & 2) == 0 ? -e.y : e.y,
                            (k & 4) == 0 ? -e.z : e.z);
                        float d = Vector3.Dot(p - basePos, fwd);
                        if (d > best)
                            best = d;
                    }
                }
                if (best > 0.5f && best < 200f)
                    result = best;
            }
            catch { }
            return result;
        }
    }

    // Keeps the HUD camera in the current flight scene's camera list.
    internal sealed class Ac5HudView : MonoBehaviour
    {
        private CameraManagerScript _manager;
        private Ac5HudCameraController _controller;
        private FieldInfo _cameraListField;
        private bool _hudErrorLogged;

        // Sampled from the AC5 reference HUD: pure bright green, not mint.
        private static readonly Color HudGreen = new Color(0.38f, 0.97f, 0.36f, 0.96f);
        private static readonly Color HudRed = new Color(1f, 0.35f, 0.35f, 0.96f);
        private static Color HudColor = HudGreen;
        private static GUIStyle _headingLabelStyle;
        private static GUIStyle _headingNumberStyle;
        private static GUIStyle _gaugeTickRightStyle;
        private static GUIStyle _gaugeTickLeftStyle;
        private static GUIStyle _gaugeValueRightStyle;
        private static GUIStyle _gaugeValueLeftStyle;
        private static GUIStyle _weaponLabelStyle;
        private static GUIStyle _weaponValueRightStyle;
        private static GUIStyle _weaponSwitchStyle;
        private static AircraftScript _weaponSwitchAircraft;
        private static string _lastWeaponName = string.Empty;
        private static bool _weaponBaselineSet;
        private static string _weaponSwitchText = string.Empty;
        private static float _weaponSwitchStartedAt = -999f;
        private static Font _militaryFont;
        private static bool _militaryFontTried;
        private static Texture2D _velocityTexture;
        private static Texture2D _whiskeyTexture;
        private static Texture2D _hudLineTexture;
        private static FieldInfo _initialWingAreaField;
        private static FieldInfo _currentWingAreaField;
        private static FieldInfo _initialNonWeaponPartField;
        private static FieldInfo _newJetEngineCommonField;
        private static FieldInfo _oldJetAfterburnerPercentField;
        private static bool _jetEngineFieldsResolved;
        private static bool _wingFieldsResolved;
        private static int _headingLabelPx;
        private static int _headingNumberPx;
        private static int _gaugeTickPx;
        private static int _weaponLabelPx;
        private static int _weaponSwitchPx;
        private static readonly float[] HeadingAngles = { 0f, 45f, 90f, 135f, 180f, 225f, 270f, 315f };
        private static readonly string[] HeadingNames = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

        private void Update()
        {
            try
            {
                CameraManagerScript mgr = CameraManagerScript.Instance;
                if (mgr == null && FlightSceneScript.Instance != null)
                    mgr = FlightSceneScript.Instance.CameraScript;
                if (mgr == null)
                    return;
                if (_cameraListField == null)
                    _cameraListField = typeof(CameraManagerScript).GetField("_cameraControllers", BindingFlags.Instance | BindingFlags.NonPublic);
                if (!ReferenceEquals(mgr, _manager) || _controller == null)
                {
                    _manager = mgr;
                    _controller = new Ac5HudCameraController(mgr);
                    mgr.AddCamera(_controller);
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] HUD camera registered in the game's camera list ('" +
                        _controller.Name + "'); switch to it with the game's camera-switch control");
                }
                else if (_cameraListField != null)
                {
                    // The game clears and rebuilds _cameraControllers in
                    // ReinitializeCameras (entering the aircraft / changing
                    // craft), which drops controllers added before that. Put
                    // ours back whenever it is missing.
                    List<CameraController> list = _cameraListField.GetValue(mgr) as List<CameraController>;
                    if (list != null && !list.Contains(_controller))
                    {
                        mgr.AddCamera(_controller);
                        Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] HUD camera re-added after the game's camera list rebuild ('" +
                            _controller.Name + "')");
                    }
                }
                bool enabled = Ac5TunnelPlugin.HudViewEnabled == null || Ac5TunnelPlugin.HudViewEnabled.Value;
                _controller.IsActive = enabled;
            }
            catch { }
        }

        // 0.13.60: first HUD element from the AC5 reference, the heading tape.
        // Only drawn while our own camera view is selected. The tape shows
        // +/-30 degrees around the current heading: a label every 45 degrees
        // and a dot every 10 degrees, with the current three-digit heading in
        // a box underneath. It uses the arena-local frame (same as the tunnel
        // minimap and turn hints), so the numbers agree with the track map.
        private void OnGUI()
        {
            if (Event.current == null || Event.current.type != EventType.Repaint)
                return;
            if (_controller == null || !_controller.IsSelected)
                return;
            if (Ac5TunnelPlugin.HudViewEnabled != null && !Ac5TunnelPlugin.HudViewEnabled.Value)
                return;
            bool showHeading = Ac5TunnelPlugin.HudViewShowHeading == null || Ac5TunnelPlugin.HudViewShowHeading.Value;
            bool showGauges = Ac5TunnelPlugin.HudViewShowSpeedAlt == null || Ac5TunnelPlugin.HudViewShowSpeedAlt.Value;
            bool showVelocity = Ac5TunnelPlugin.HudViewShowVelocityVector == null || Ac5TunnelPlugin.HudViewShowVelocityVector.Value;
            bool showPitch = Ac5TunnelPlugin.HudViewShowPitchLadder == null || Ac5TunnelPlugin.HudViewShowPitchLadder.Value;
            bool showWeapons = Ac5TunnelPlugin.HudViewShowWeapons == null || Ac5TunnelPlugin.HudViewShowWeapons.Value;
            bool showWhiskey = Ac5TunnelPlugin.HudViewShowWhiskey == null || Ac5TunnelPlugin.HudViewShowWhiskey.Value;
            if (!showHeading && !showGauges && !showVelocity && !showPitch && !showWeapons && !showWhiskey)
                return;

            Color oldColor = GUI.color;
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                AircraftScript ac = (scene != null && scene.LocalPlayer != null) ? scene.LocalPlayer.Aircraft : null;
                if (ac == null)
                    return;
                float s = Mathf.Clamp(Screen.height / 1080f, 0.8f, 2.2f);
                EnsureHeadingStyles(s);
                HudColor = IsPlayerLocked(ac) ? HudRed : HudGreen;
                ApplyHudTextColor(HudColor);
                if (showPitch)
                    DrawPitchLadder(ac, s, HudColor);
                if (showHeading)
                {
                    Vector3 worldForward = ac.transform.forward;
                    try
                    {
                        if (ac.MainCockpit != null)
                            worldForward = ac.MainCockpit.transform.forward;
                    }
                    catch { }
                    if (worldForward.sqrMagnitude >= 0.0001f)
                        DrawHeadingTape(HeadingDegrees(worldForward), s);
                }
                if (showGauges)
                    DrawSpeedAltitudeGauges(ac, s);
                if (showWeapons)
                    DrawWeaponPanel(ac, s);
                if (showWhiskey)
                    DrawWhiskeyMark(s);
                if (showVelocity)
                    DrawVelocityVector(ac, s);
                UpdateWeaponSwitchPrompt(ac, s);
            }
            catch (Exception ex)
            {
                if (!_hudErrorLogged)
                {
                    _hudErrorLogged = true;
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] HUD draw failed: " + ex.Message);
                }
            }
            finally
            {
                GUI.color = oldColor;
            }
        }

        // 0.13.86: AC5-style weapon-change prompt at the bottom centre
        // ("WEAPON:AIM-9X"). Triggered only when the selected weapon changes
        // after the HUD has seen an initial weapon; fades out over the last
        // 0.35 s of its lifetime. Colour follows the HUD (green / lock red).
        private static void UpdateWeaponSwitchPrompt(AircraftScript ac, float s)
        {
            if (ac == null)
                return;
            try
            {
                if (!ReferenceEquals(ac, _weaponSwitchAircraft))
                {
                    _weaponSwitchAircraft = ac;
                    _weaponBaselineSet = false;
                    _lastWeaponName = string.Empty;
                    _weaponSwitchText = string.Empty;
                }
                WeaponSystem selected = null;
                TargetingSystem targeting = ac.TargetingSystem;
                if (targeting != null)
                    selected = targeting.SelectedWeaponSystem;
                string name = string.Empty;
                if (selected != null)
                {
                    if (selected is GunWeaponSystem || selected is CannonWeaponSystem)
                    {
                        name = "GUN";
                    }
                    else
                    {
                        try { name = selected.WeaponPartName; } catch { }
                        if (string.IsNullOrEmpty(name))
                            name = "WEAPON";
                    }
                }
                if (!_weaponBaselineSet)
                {
                    if (name.Length > 0)
                    {
                        _weaponBaselineSet = true;
                        _lastWeaponName = name;
                    }
                }
                else if (!string.Equals(name, _lastWeaponName, StringComparison.Ordinal))
                {
                    _lastWeaponName = name;
                    if (name.Length > 0)
                    {
                        _weaponSwitchText = "WEAPON:" + name;
                        _weaponSwitchStartedAt = Time.unscaledTime;
                    }
                    else
                    {
                        _weaponSwitchText = string.Empty;
                    }
                }
                if (_weaponSwitchStyle == null || string.IsNullOrEmpty(_weaponSwitchText))
                    return;
                float duration = Ac5TunnelPlugin.HudViewWeaponSwitchSeconds != null
                    ? Ac5TunnelPlugin.HudViewWeaponSwitchSeconds.Value : 1.8f;
                if (duration <= 0f)
                    return;
                float elapsed = Time.unscaledTime - _weaponSwitchStartedAt;
                if (elapsed < 0f || elapsed >= duration)
                    return;
                float alpha = Mathf.Clamp01((duration - elapsed) / 0.35f);
                Color oldColor = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, alpha);
                GUI.Label(new Rect(0f, Screen.height * 0.86f - 32f * s, Screen.width, 64f * s),
                    _weaponSwitchText, _weaponSwitchStyle);
                GUI.color = oldColor;
            }
            catch { }
        }

        // Arena-local heading: 0 = north (+Z in the tunnel map), 90 = east.
        // The arena itself is yawed 180 degrees, so the world yaw cannot be
        // used directly.
        private static float HeadingDegrees(Vector3 worldForward)
        {
            Quaternion inverseArena = Quaternion.Inverse(Quaternion.Euler(0f, Ac5TunnelPlugin.FixedYaw, 0f));
            Vector3 local = inverseArena * worldForward;
            if (local.x * local.x + local.z * local.z < 0.000001f)
                return 0f;
            float heading = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
            if (heading < 0f)
                heading += 360f;
            return heading;
        }

        private static float HeadingDelta(float candidate, float current)
        {
            float d = (candidate - current) % 360f;
            if (d > 180f)
                d -= 360f;
            else if (d < -180f)
                d += 360f;
            return d;
        }

        private static void DrawHeadingTape(float heading, float s)
        {
            const float halfWindow = 30f;
            float cx = Screen.width * 0.5f;
            float labelY = Screen.height * 0.155f;
            float boxCenterY = Screen.height * 0.205f;
            // 0.13.71: slightly wider tick spacing and thicker strokes.
            float pxPerDegree = 2.75f * s;
            float dotSize = Mathf.Max(2f, 3.9f * s);
            float line = Mathf.Max(1f, Mathf.Round(1.6f * s));
            float labelWidth = 100f * s;
            float labelHeight = 32f * s;
            float boxW = 66f * s;
            float boxH = 42f * s;

            // Dots every 10 degrees; labels replace the dots at 45-degree
            // compass points.
            for (int deg = 0; deg < 360; deg += 10)
            {
                if (deg % 45 == 0)
                    continue;
                float delta = HeadingDelta(deg, heading);
                if (delta < -halfWindow || delta > halfWindow)
                    continue;
                float x = cx + delta * pxPerDegree;
                FillRect(new Rect(x - dotSize * 0.5f, labelY - dotSize * 0.5f, dotSize, dotSize), HudColor);
            }

            for (int i = 0; i < HeadingAngles.Length; i++)
            {
                float delta = HeadingDelta(HeadingAngles[i], heading);
                if (delta < -halfWindow || delta > halfWindow)
                    continue;
                float x = cx + delta * pxPerDegree;
                GUI.Label(new Rect(x - labelWidth * 0.5f, labelY - labelHeight * 0.5f, labelWidth, labelHeight),
                    HeadingNames[i], _headingLabelStyle);
            }

            Rect box = new Rect(cx - boxW * 0.5f, boxCenterY - boxH * 0.5f, boxW, boxH);
            // User 2026-12-30: the heading box itself has no background; only
            // the green outline and the number are drawn.
            StrokeRect(box, line, HudColor);
            int shown = Mathf.RoundToInt(heading) % 360;
            if (shown < 0)
                shown += 360;
            GUI.Label(box, shown.ToString("000"), _headingNumberStyle);
        }

        // 0.13.66: incoming missile lock (the same state that drives the
        // game's WARNING / LOCKED text and the red tunnel minimap).
        private static bool IsPlayerLocked(AircraftScript ac)
        {
            try
            {
                TargetingSystem targeting = ac != null ? ac.TargetingSystem : null;
                return targeting != null && targeting.CurrentWarningState == TargetingSystem.WarningState.Locked;
            }
            catch
            {
                return false;
            }
        }

        private static void ApplyHudTextColor(Color color)
        {
            if (_headingLabelStyle != null)
                _headingLabelStyle.normal.textColor = color;
            if (_headingNumberStyle != null)
                _headingNumberStyle.normal.textColor = color;
            if (_gaugeTickRightStyle != null)
                _gaugeTickRightStyle.normal.textColor = color;
            if (_gaugeTickLeftStyle != null)
                _gaugeTickLeftStyle.normal.textColor = color;
            if (_gaugeValueRightStyle != null)
                _gaugeValueRightStyle.normal.textColor = color;
            if (_gaugeValueLeftStyle != null)
                _gaugeValueLeftStyle.normal.textColor = color;
            if (_weaponLabelStyle != null)
                _weaponLabelStyle.normal.textColor = color;
            if (_weaponValueRightStyle != null)
                _weaponValueRightStyle.normal.textColor = color;
            if (_weaponSwitchStyle != null)
                _weaponSwitchStyle.normal.textColor = color;
        }

        // AC5 pitch ladder: brackets every 5 degrees. Positive pitch is a
        // solid bracket, negative pitch is dotted (manual: negative angles
        // are displayed by dotted lines), and 0 degrees is a dashed horizon.
        // Numbers are absolute values placed outside the brackets; the
        // bracket legs point toward the horizon. Projection uses the real
        // camera FOV and world level, so the ladder rolls and moves with the
        // aircraft instead of being painted at fixed screen positions.
        private static void DrawPitchLadder(AircraftScript ac, float s, Color color)
        {
            if (ac == null)
                return;
            // HUD frame = aircraft attitude at the configured baseline FOV,
            // independent of free-look yaw/pitch and zoom FOV. This keeps the
            // ladder complete and stable while the camera looks around.
            Quaternion hudRot = Quaternion.Euler(ac.Rotation);
            float hudFov = Ac5TunnelPlugin.HudViewFov != null ? Ac5TunnelPlugin.HudViewFov.Value : 72f;
            hudFov = Mathf.Clamp(hudFov, 35f, 110f);
            Vector3 horizonForward = hudRot * Vector3.forward;
            horizonForward.y = 0f;
            if (horizonForward.sqrMagnitude < 0.01f)
                return;
            horizonForward.Normalize();
            Vector3 horizonRight = Vector3.Cross(Vector3.up, horizonForward).normalized;
            float line = Mathf.Max(1f, 1.65f * s);
            // Slightly enlarge pitch-ladder spacing without touching the
            // aircraft-fixed HUD frame logic.
            float ladderFov = hudFov * 0.93f;
            float inner = 110f * s;
            float outer = 132f * s;
            float labelDist = 168f * s;
            float leg = 18f * s;
            // 0.13.68: clip the whole ladder to the central AC5 HUD frame.
            // Culling by a rung's centre was not enough when banked: the
            // rotated brackets and labels still spilled over the gauges,
            // minimap and stock HUD.
            float clipHalfWidth = Mathf.Max(60f * s, 0.28f * Screen.height - 10f * s);
            float clipHalfHeight = 250f * s;
            Rect clip = new Rect(Screen.width * 0.5f - clipHalfWidth, Screen.height * 0.5f - clipHalfHeight,
                clipHalfWidth * 2f, clipHalfHeight * 2f);
            GUI.BeginGroup(clip);
            try
            {
            for (int pitch = -45; pitch <= 45; pitch += 5)
            {
                float rad = pitch * Mathf.Deg2Rad;
                Vector3 centerDir = horizonForward * Mathf.Cos(rad) + Vector3.up * Mathf.Sin(rad);
                Vector2 centerScreen;
                if (!ProjectHudDirection(centerDir, hudRot, ladderFov, out centerScreen))
                    continue;
                if (centerScreen.x < clip.x - 300f * s || centerScreen.x > clip.xMax + 300f * s ||
                    centerScreen.y < clip.y - 200f * s || centerScreen.y > clip.yMax + 200f * s)
                    continue;
                Vector2 center = centerScreen - new Vector2(clip.x, clip.y);

                Vector3 rightDir = (centerDir + horizonRight * 0.02f).normalized;
                Vector2 rightPoint;
                if (!ProjectHudDirection(rightDir, hudRot, ladderFov, out rightPoint))
                    continue;
                Vector2 u = rightPoint - centerScreen;
                if (u.sqrMagnitude < 0.0001f)
                    continue;
                u.Normalize();

                Vector2 toward = Vector2.zero;
                if (pitch != 0)
                {
                    Vector3 towardDir = (centerDir + (pitch > 0 ? -Vector3.up : Vector3.up) * 0.03f).normalized;
                    Vector2 towardPoint;
                    if (!ProjectHudDirection(towardDir, hudRot, ladderFov, out towardPoint))
                        continue;
                    toward = towardPoint - centerScreen;
                    if (toward.sqrMagnitude < 0.0001f)
                        continue;
                    toward.Normalize();
                }

                Vector2 innerLeft = center - u * inner;
                Vector2 outerLeft = center - u * outer;
                Vector2 innerRight = center + u * inner;
                Vector2 outerRight = center + u * outer;

                if (pitch == 0)
                {
                    DrawDashedHudLine(outerLeft, innerLeft, line, color, 8f * s, 5f * s);
                    DrawDashedHudLine(innerRight, outerRight, line, color, 8f * s, 5f * s);
                }
                else if (pitch < 0)
                {
                    float dotLength = 2.6f * s;
                    float dotGap = 3.2f * s;
                    DrawDashedHudLine(outerLeft, innerLeft, line, color, dotLength, dotGap);
                    DrawDashedHudLine(innerRight, outerRight, line, color, dotLength, dotGap);
                    DrawDashedHudLine(outerLeft, outerLeft + toward * leg, line, color, dotLength, dotGap);
                    DrawDashedHudLine(outerRight, outerRight + toward * leg, line, color, dotLength, dotGap);
                }
                else
                {
                    DrawHudLine(outerLeft, innerLeft, line, color);
                    DrawHudLine(innerRight, outerRight, line, color);
                    DrawHudLine(outerLeft, outerLeft + toward * leg, line, color);
                    DrawHudLine(outerRight, outerRight + toward * leg, line, color);
                }

                string label = Mathf.Abs(pitch).ToString();
                Vector2 labelLeft = center - u * labelDist;
                Vector2 labelRight = center + u * labelDist;
                float labelW = 64f * s;
                float labelH = 36f * s;
                GUI.Label(new Rect(labelLeft.x - labelW * 0.5f, labelLeft.y - labelH * 0.5f, labelW, labelH),
                    label, _headingLabelStyle);
                GUI.Label(new Rect(labelRight.x - labelW * 0.5f, labelRight.y - labelH * 0.5f, labelW, labelH),
                    label, _headingLabelStyle);
            }
            }
            finally
            {
                GUI.EndGroup();
            }
        }

        // Manual pinhole projection for the AC5 overlay. Unlike
        // Camera.WorldToScreenPoint this stays tied to the supplied HUD
        // orientation/FOV, so free-looking and zooming the real camera do not
        // stretch, shift or break the overlay.
        private static bool ProjectHudDirection(Vector3 worldDirection, Quaternion hudRotation,
            float verticalFovDegrees, out Vector2 point)
        {
            point = Vector2.zero;
            if (worldDirection.sqrMagnitude < 0.000001f || verticalFovDegrees <= 0.1f)
                return false;
            Vector3 local = Quaternion.Inverse(hudRotation) * worldDirection.normalized;
            if (local.z <= 0.01f)
                return false;
            float focal = (Screen.height * 0.5f) / Mathf.Tan(verticalFovDegrees * Mathf.Deg2Rad * 0.5f);
            point = new Vector2(Screen.width * 0.5f + local.x / local.z * focal,
                Screen.height * 0.5f - local.y / local.z * focal);
            return true;
        }

        private static void EnsureHudLineTexture()
        {
            if (_hudLineTexture != null)
                return;
            const int width = 8;
            const int height = 32;
            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            texture.name = "AC5HudLine";
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            texture.hideFlags = HideFlags.HideAndDontSave;
            Color[] pixels = new Color[width * height];
            for (int py = 0; py < height; py++)
            {
                float t = Mathf.Abs((py + 0.5f) / height - 0.5f);
                float alpha = Mathf.Clamp01((0.35f - t) / 0.10f);
                Color pixel = new Color(1f, 1f, 1f, alpha);
                for (int px = 0; px < width; px++)
                    pixels[py * width + px] = pixel;
            }
            texture.SetPixels(pixels);
            texture.Apply(false, true);
            _hudLineTexture = texture;
        }

        private static void DrawHudLine(Vector2 a, Vector2 b, float thickness, Color color)
        {
            EnsureHudLineTexture();
            float dx = b.x - a.x;
            float dy = b.y - a.y;
            float length = Mathf.Sqrt(dx * dx + dy * dy);
            if (length < 0.01f)
                return;
            Matrix4x4 oldMatrix = GUI.matrix;
            Color oldColor = GUI.color;
            try
            {
                GUIUtility.RotateAroundPivot(Mathf.Atan2(dy, dx) * Mathf.Rad2Deg, a);
                GUI.color = color;
                // The texture is a soft-edged white stripe; drawing it 2x the
                // desired thickness leaves transparent padding for AA and
                // keeps the solid core equal to 'thickness'.
                GUI.DrawTexture(new Rect(a.x, a.y - thickness, length, thickness * 2f),
                    _hudLineTexture, ScaleMode.StretchToFill, true);
            }
            finally
            {
                GUI.matrix = oldMatrix;
                GUI.color = oldColor;
            }
        }

        private static void DrawDashedHudLine(Vector2 a, Vector2 b, float thickness, Color color, float dash, float gap)
        {
            float dx = b.x - a.x;
            float dy = b.y - a.y;
            float length = Mathf.Sqrt(dx * dx + dy * dy);
            if (length < 0.01f)
                return;
            float dirX = dx / length;
            float dirY = dy / length;
            for (float t = 0f; t < length; t += dash + gap)
            {
                float segment = Mathf.Min(dash, length - t);
                if (segment <= 0.01f)
                    break;
                Vector2 start = new Vector2(a.x + dirX * t, a.y + dirY * t);
                Vector2 end = new Vector2(a.x + dirX * (t + segment), a.y + dirY * (t + segment));
                DrawHudLine(start, end, thickness, color);
            }
        }

        // 0.13.71: simplified AC5 weapon panel at lower right. GUN = gun and
        // cannon ammo, MSSL = air-to-air missiles, XAGM = air-to-ground
        // missiles/bombs/rockets, DMG = structural damage percent (wing area
        // lost; critically damaged = 100%). Labels are boxed like the
        // reference; three dots sit before the right-aligned number.
        private static void DrawWeaponPanel(AircraftScript ac, float s)
        {
            bool hasGun = false;
            bool gunSelected = false;
            WeaponSystem selected = null;
            List<string> weaponNames = new List<string>();
            List<long> weaponAmmo = new List<long>();
            List<bool> weaponInf = new List<bool>();
            int flrUses = 0;
            try
            {
                TargetingSystem targeting = ac != null ? ac.TargetingSystem : null;
                if (targeting != null)
                {
                    selected = targeting.SelectedWeaponSystem;
                    gunSelected = selected is GunWeaponSystem || selected is CannonWeaponSystem;
                    foreach (WeaponSystem ws in targeting.WeaponSystems)
                    {
                        if (ws == null)
                            continue;
                        bool infinite;
                        long ammo = WeaponSystemAmmo(ws, out infinite);
                        if (ws is GunWeaponSystem || ws is CannonWeaponSystem)
                        {
                            hasGun = true;
                            continue;
                        }
                        // 0.13.72: non-gun weapons are listed by their actual
                        // names, merged when two systems share a name.
                        string name = string.IsNullOrEmpty(ws.WeaponPartName) ? "WPN" : ws.WeaponPartName;
                        int existing = -1;
                        for (int k = 0; k < weaponNames.Count; k++)
                        {
                            if (string.Equals(weaponNames[k], name, StringComparison.OrdinalIgnoreCase))
                            { existing = k; break; }
                        }
                        if (existing < 0)
                        {
                            weaponNames.Add(name);
                            weaponAmmo.Add(0);
                            weaponInf.Add(false);
                            existing = weaponNames.Count - 1;
                        }
                        if (infinite) weaponInf[existing] = true; else weaponAmmo[existing] += ammo;
                    }
                }
                if (ac != null)
                {
                    // Every press dispenses from all armed dispensers at once,
                    // so the number of remaining releases is the largest
                    // remaining count among them, not their sum.
                    CounterMeasureDispenserScript[] dispensers =
                        ac.GetComponentsInChildren<CounterMeasureDispenserScript>(true);
                    for (int i = 0; i < dispensers.Length; i++)
                    {
                        CounterMeasureDispenserScript dispenser = dispensers[i];
                        if (dispenser == null || !dispenser.gameObject.activeInHierarchy || !dispenser.IsArmed)
                            continue;
                        if (dispenser.Ammo > flrUses)
                            flrUses = dispenser.Ammo;
                    }
                }
            }
            catch { }
            float damagePercent = StructuralDamagePercent(ac);
            List<string> labels = new List<string>();
            List<string> values = new List<string>();
            List<bool> boxedRows = new List<bool>();
            labels.Add("GUN");
            if (!hasGun)
                values.Add("0");
            else if (!gunSelected)
                values.Add("---");
            else
            {
                // 0.13.76: only the currently selected gun/cannon system. The
                // old sum mixed a 300-round cannon with the separate machine
                // gun's 200 rounds and displayed 500.
                bool selectedInf;
                long selectedAmmo = WeaponSystemAmmo(selected, out selectedInf);
                values.Add(selectedInf ? "INF" : selectedAmmo.ToString());
            }
            // 0.13.78: only the selected weapon gets a box; unselected weapons
            // (including an unselected GUN row) are text only. DMG/FLR below
            // are status rows, not weapons, and keep their boxes.
            boxedRows.Add(gunSelected);
            // 0.13.76: non-gun weapons always stay in the list, even while a
            // cannon is selected.
            string selectedWeaponName = (!gunSelected && selected != null)
                ? (string.IsNullOrEmpty(selected.WeaponPartName) ? "WPN" : selected.WeaponPartName)
                : null;
            for (int i = 0; i < weaponNames.Count; i++)
            {
                labels.Add(weaponNames[i]);
                values.Add(weaponInf[i] ? "INF" : weaponAmmo[i].ToString());
                boxedRows.Add(selectedWeaponName != null &&
                    string.Equals(weaponNames[i], selectedWeaponName, StringComparison.OrdinalIgnoreCase));
            }
            labels.Add("DMG");
            values.Add(Mathf.RoundToInt(damagePercent) + "%");
            boxedRows.Add(true);
            labels.Add("FLR");
            values.Add(flrUses.ToString());
            boxedRows.Add(true);

            float maxLabelWidth = 0f;
            for (int i = 0; i < labels.Count; i++)
            {
                float width = _weaponLabelStyle.CalcSize(new GUIContent(labels[i])).x;
                if (width > maxLabelWidth)
                    maxLabelWidth = width;
            }
            float rowH = 36f * s;
            float labelH = 31f * s;
            float boxW = Mathf.Max(86f * s, Mathf.Ceil(maxLabelWidth * 1.12f + 26f * s));
            float gap = 10f * s;
            float dotsArea = 34f * s;
            float valueArea = 92f * s;
            float right = Screen.width - 230f * s;
            float left = right - (boxW + gap + dotsArea + valueArea);
            float top = Screen.height * 0.635f;
            float stroke = Mathf.Max(1f, Mathf.Round(1.6f * s));
            float dot = Mathf.Max(2f, 3f * s);
            for (int i = 0; i < labels.Count; i++)
            {
                float y = top + i * rowH;
                Rect box = new Rect(left, y, boxW, labelH);
                if (boxedRows[i])
                    StrokeRect(box, stroke, HudColor);
                GUI.Label(box, labels[i], _weaponLabelStyle);
                float dotsX = left + boxW + gap;
                float dotsY = y + labelH * 0.5f;
                for (int j = 0; j < 3; j++)
                    FillRect(new Rect(dotsX + j * 9f * s, dotsY - dot * 0.5f, dot, dot), HudColor);
                float valueX = dotsX + dotsArea;
                GUI.Label(new Rect(valueX, y - 4f * s, Mathf.Max(10f, right - valueX), labelH + 8f * s),
                    values[i], _weaponValueRightStyle);
            }

        }

        // Count all connected weapons' remaining ammo, regardless of the
        // current activation-group/armed state. (WeaponSystem.Ammo only sums
        // IsActive weapons, which can make an available missile read 0.)
        private static long WeaponSystemAmmo(WeaponSystem ws, out bool infinite)
        {
            infinite = false;
            if (ws == null)
                return 0L;
            long total = 0L;
            try
            {
                foreach (WeaponPart weapon in ws.Weapons)
                {
                    if (weapon == null || weapon.Part == null || !weapon.Part.ConnectedToMainCockpit)
                        continue;
                    int ammo = 0;
                    try { ammo = weapon.Weapon.CurrentAmmo; } catch { }
                    // Standard GunScript hard-codes TotalAmmo to int.MaxValue
                    // and never uses it up, while GunData.AmmoCount still holds
                    // the configured shell count (F-22A: 10,000,000). Show that
                    // configured count instead of INF.
                    GunScript gun = weapon.Weapon as GunScript;
                    if (gun != null && gun.Gun != null)
                    {
                        ammo = gun.Gun.AmmoCount;
                    }
                    // Other weapon types use int.MaxValue/negative as a real
                    // infinite sentinel.
                    if (ammo < 0 || ammo == int.MaxValue)
                    {
                        infinite = true;
                        return 0L;
                    }
                    total += ammo;
                }
            }
            catch { }
            return total;
        }

        // 0.13.71: AC5 Whiskey mark, the fixed screen-centre W that shows the
        // aircraft's nose reference. Upright, like IGN/manual's "small W in
        // the centre"; the tilt is read against the horizon-referenced ladder.
        private static void DrawWhiskeyMark(float s)
        {
            EnsureWhiskeyTexture();
            float cx = Screen.width * 0.5f;
            float cy = Screen.height * 0.5f;
            Color oldColor = GUI.color;
            try
            {
                GUI.color = HudColor;
                GUI.DrawTexture(new Rect(cx - 20f * s, cy - 14f * s, 40f * s, 28f * s),
                    _whiskeyTexture, ScaleMode.StretchToFill, true);
            }
            finally
            {
                GUI.color = oldColor;
            }
        }

        private static void EnsureWhiskeyTexture()
        {
            if (_whiskeyTexture != null)
                return;
            const int width = 320;
            const int height = 224;
            const float worldWidth = 40f;
            const float worldHeight = 28f;
            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, true);
            texture.name = "AC5WhiskeyMark";
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Trilinear;
            texture.hideFlags = HideFlags.HideAndDontSave;
            Color[] pixels = new Color[width * height];
            float pixelSize = worldWidth / width;
            for (int py = 0; py < height; py++)
            {
                // Texture row 0 is the bottom row; map it to +Y (down in GUI).
                float y = (0.5f - (py + 0.5f) / height) * worldHeight;
                for (int px = 0; px < width; px++)
                {
                    float x = ((px + 0.5f) / width - 0.5f) * worldWidth;
                    float distance = WhiskeySdf(x, y);
                    pixels[py * width + px] = new Color(1f, 1f, 1f, Mathf.Clamp01(distance / pixelSize + 0.5f));
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(true, true);
            _whiskeyTexture = texture;
        }

        private static float WhiskeySdf(float x, float y)
        {
            float d1 = SegmentDistance(x, y, -11f, -6f, -5.5f, 6f);
            float d2 = SegmentDistance(x, y, -5.5f, 6f, 0f, -2.5f);
            float d3 = SegmentDistance(x, y, 0f, -2.5f, 5.5f, 6f);
            float d4 = SegmentDistance(x, y, 5.5f, 6f, 11f, -6f);
            float distance = Mathf.Min(Mathf.Min(d1, d2), Mathf.Min(d3, d4));
            return 1.55f - distance;
        }

        private static float SegmentDistance(float px, float py, float ax, float ay, float bx, float by)
        {
            float vx = bx - ax;
            float vy = by - ay;
            float wx = px - ax;
            float wy = py - ay;
            float lengthSquared = vx * vx + vy * vy;
            float t = lengthSquared > 0.000001f ? Mathf.Clamp01((wx * vx + wy * vy) / lengthSquared) : 0f;
            float dx = px - (ax + vx * t);
            float dy = py - (ay + vy * t);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        private static float StructuralDamagePercent(AircraftScript ac)
        {
            if (ac == null)
                return 0f;
            try
            {
                if (ac.CriticallyDamaged)
                    return 100f;
                if (!_wingFieldsResolved)
                {
                    _wingFieldsResolved = true;
                    _initialWingAreaField = typeof(AircraftScript).GetField("_initialWingSurfaceArea", BindingFlags.Instance | BindingFlags.NonPublic);
                    _currentWingAreaField = typeof(AircraftScript).GetField("_currentWingSurfaceArea", BindingFlags.Instance | BindingFlags.NonPublic);
                    _initialNonWeaponPartField = typeof(AircraftScript).GetField("_initialNonWeaponPartCount", BindingFlags.Instance | BindingFlags.NonPublic);
                }
                // SimplePlanes declares the aircraft destroyed when either the
                // surviving-part ratio or the wing-area ratio falls below
                // CriticalDamageThreshold (0.7 by default). Map that exact
                // criterion onto 0..100% so 100% means the game's kill state.
                float partRatio = 1f;
                if (_initialNonWeaponPartField != null)
                {
                    int initialParts = (int)_initialNonWeaponPartField.GetValue(ac);
                    if (initialParts > 0)
                        partRatio = (float)ac.Parts.Count / initialParts;
                }
                float wingRatio = 1f;
                if (_initialWingAreaField != null && _currentWingAreaField != null)
                {
                    float initialArea = (float)_initialWingAreaField.GetValue(ac);
                    float currentArea = (float)_currentWingAreaField.GetValue(ac);
                    if (initialArea > 0.001f)
                        wingRatio = currentArea / initialArea;
                }
                // 0.13.74: also count damage to parts that are still attached
                // (health lost but not yet destroyed/detached). Sum remaining
                // health over the currently connected parts.
                float totalMaxHealth = 0f;
                float totalHealth = 0f;
                for (int i = 0; i < ac.Parts.Count; i++)
                {
                    var part = ac.Parts[i];
                    if (part == null || part.PartScript == null)
                        continue;
                    float maxHealth = part.PartScript.MaxHealth;
                    if (maxHealth <= 0f)
                        continue;
                    totalMaxHealth += maxHealth;
                    totalHealth += Mathf.Clamp(maxHealth - part.PartScript.PartDamage, 0f, maxHealth);
                }
                float healthRatio = totalMaxHealth > 0.001f ? Mathf.Clamp01(totalHealth / totalMaxHealth) : 1f;
                float worstRatio = Mathf.Clamp01(Mathf.Min(partRatio, wingRatio));
                float threshold = Mathf.Clamp(ac.CriticalDamageThreshold, 0.01f, 0.99f);
                float structureDamage = (1f - worstRatio) / Mathf.Max(0.01f, 1f - threshold);
                float healthDamage = 1f - healthRatio;
                return Mathf.Clamp01(structureDamage + healthDamage) * 100f;
            }
            catch
            {
                return 0f;
            }
        }

        // 0.13.62: AC5-style airspeed and altitude scales, one on each side of
        // the centre area. Each has a tall frame line, short ticks every 10
        // units, a label every 100 units (labels too close to the current
        // value are skipped), the current value at the centre mark and the
        // SPEED / ALT box above it. Units follow the player's game unit
        // system unless UnitSystem explicitly overrides it.
        private static void DrawSpeedAltitudeGauges(AircraftScript ac, float s)
        {
            float speedMps = 0f;
            float altitudeMeters = 0f;
            try
            {
                speedMps = ac.GetSpeed(AircraftScript.SpeedType.IAS);
            }
            catch { }
            try
            {
                altitudeMeters = ac.AltitudeAgl;
            }
            catch { }
            if (float.IsNaN(speedMps) || float.IsInfinity(speedMps) || speedMps < 0f)
                speedMps = 0f;
            if (float.IsNaN(altitudeMeters) || float.IsInfinity(altitudeMeters) || altitudeMeters < 0f)
                altitudeMeters = 0f;

            float speedFactor = 3.6f;
            float distanceFactor = 1f;
            int unitMode = Ac5TunnelPlugin.HudViewUnitSystem != null ? Ac5TunnelPlugin.HudViewUnitSystem.Value : 0;
            if (unitMode == 1)
            {
                speedFactor = 3.6f;
                distanceFactor = 1f;
            }
            else if (unitMode == 2)
            {
                speedFactor = 2.23694f;
                distanceFactor = 3.28084f;
            }
            else if (unitMode == 3)
            {
                speedFactor = 1.943844f;
                distanceFactor = 3.28084f;
            }
            else
            {
                try
                {
                    // 0 = the player's current SP2 unit system (metric,
                    // imperial or nautical). Same factors the game uses.
                    speedFactor = Units.CurrentUnitSystem.Units[UnitType.Speed].Factor;
                    distanceFactor = Units.CurrentUnitSystem.Units[UnitType.ShortDistance].Factor;
                }
                catch
                {
                    speedFactor = 3.6f;
                    distanceFactor = 1f;
                }
            }
            if (speedFactor <= 0f)
                speedFactor = 3.6f;
            if (distanceFactor <= 0f)
                distanceFactor = 1f;

            float speed = speedMps * speedFactor;
            float altitude = altitudeMeters * distanceFactor;
            float cx = Screen.width * 0.5f;
            float cy = Screen.height * 0.5f;
            float offset = 0.28f * Screen.height;
            DrawGauge(true, speed, cx - offset, cy, s);
            DrawGauge(false, altitude, cx + offset, cy, s);

            // 0.13.79: the throttle bar sits just to the right of the SPEED
            // frame and grows UP from the bottom of the frame with throttle.
            // For jet aircraft the value comes from the engine's smoothed
            // EngineThrottle (not the raw throttle-lever input).
            float throttle;
            bool afterburner;
            JetEngineThrottleState(ac, out throttle, out afterburner);
            float frameHalf = 250f * s;
            float throttleX = cx - offset + 12f * s;
            float throttleBaseY = cy + frameHalf;
            float throttleLength = Mathf.Max(2f * s, throttle * frameHalf * 2f);
            float throttleThickness = Mathf.Max(1f, Mathf.Round(2.2f * s));
            FillRect(new Rect(throttleX - throttleThickness * 0.5f,
                throttleBaseY - throttleLength, throttleThickness, throttleLength), HudColor);
            if (afterburner)
            {
                float abW = 50f * s;
                float abH = 26f * s;
                Rect abBox = new Rect(throttleX + 12f * s,
                    cy - frameHalf - abH - 2f * s, abW, abH);
                StrokeRect(abBox, Mathf.Max(1f, Mathf.Round(1.6f * s)), HudColor);
                GUI.Label(abBox, "A/B", _weaponLabelStyle);
            }
        }

        // Jet engine throttle/afterburner state. Uses the smoothed engine
        // throttle from the jet engine scripts; falls back to the raw lever
        // input only when the aircraft has no jet engine at all.
        private static void JetEngineThrottleState(AircraftScript ac, out float throttle, out bool afterburner)
        {
            throttle = 0f;
            afterburner = false;
            bool hasJet = false;
            try
            {
                if (!_jetEngineFieldsResolved)
                {
                    _jetEngineFieldsResolved = true;
                    _newJetEngineCommonField = typeof(Assets.Scripts.Craft.Parts.Modifiers.Propulsion.Jet.JetEngineScript)
                        .GetField("_engineCommon", BindingFlags.Instance | BindingFlags.NonPublic);
                    _oldJetAfterburnerPercentField = typeof(Assets.Scripts.Craft.Parts.Modifiers.JetEngineAfterburningScript)
                        .GetField("_afterBurnerPercent", BindingFlags.Instance | BindingFlags.NonPublic);
                }
                if (ac != null && ac.Engines != null)
                {
                    for (int i = 0; i < ac.Engines.Count; i++)
                    {
                        Assets.Scripts.Craft.Parts.Modifiers.ICraftEngine engine = ac.Engines[i];
                        if (engine == null || engine.EngineType != Assets.Scripts.Craft.Parts.Modifiers.CraftEngineType.Jet)
                            continue;
                        float engineThrottle = 0f;
                        bool engineAfterburner = false;
                        try
                        {
                            var newJet = engine as Assets.Scripts.Craft.Parts.Modifiers.Propulsion.Jet.JetEngineScript;
                            if (newJet != null)
                            {
                                if (_newJetEngineCommonField != null)
                                {
                                    object common = _newJetEngineCommonField.GetValue(newJet);
                                    if (common != null)
                                    {
                                        PropertyInfo p = common.GetType().GetProperty("EngineThrottle",
                                            BindingFlags.Instance | BindingFlags.Public);
                                        if (p != null)
                                            engineThrottle = (float)p.GetValue(common, null);
                                    }
                                }
                                if (newJet.Data != null && newJet.Data.HasAfterburner &&
                                    newJet.Data.MathParams != null && newJet.Data.MathParams.Inputs != null &&
                                    newJet.Data.MathParams.Inputs.ThrottleAfterburner > 0.001)
                                    engineAfterburner = true;
                            }
                            else
                            {
                                var oldJet = engine as Assets.Scripts.Craft.Parts.Modifiers.EngineScript;
                                if (oldJet != null)
                                    engineThrottle = oldJet.EngineThrottle;
                                var oldAb = engine as Assets.Scripts.Craft.Parts.Modifiers.JetEngineAfterburningScript;
                                if (oldAb != null && _oldJetAfterburnerPercentField != null)
                                {
                                    object pct = _oldJetAfterburnerPercentField.GetValue(oldAb);
                                    if (pct is float && (float)pct > 0.001f)
                                        engineAfterburner = true;
                                }
                            }
                        }
                        catch { }
                        if (float.IsNaN(engineThrottle) || float.IsInfinity(engineThrottle))
                            engineThrottle = 0f;
                        engineThrottle = Mathf.Clamp01(engineThrottle);
                        hasJet = true;
                        if (engineThrottle > throttle)
                            throttle = engineThrottle;
                        if (engineAfterburner)
                            afterburner = true;
                    }
                }
            }
            catch { }
            if (!hasJet)
            {
                try
                {
                    if (ac != null && ac.Controls != null)
                        throttle = Mathf.Clamp01(ac.Controls.Throttle);
                }
                catch { }
            }
        }

        private static void DrawGauge(bool speedSide, float value, float frameX, float centerY, float s)
        {
            float line = Mathf.Max(1f, Mathf.Round(2.3f * s));
            float thinLine = Mathf.Max(1f, Mathf.Round(1.4f * s));
            float unitPx = 1.35f * s;
            float visibleUnits = 125f;
            float frameHalf = 250f * s;
            float minorLen = 30f * s;
            float majorLen = 40f * s;

            // The tall vertical frame line; ticks grow toward the centre.
            FillRect(new Rect(frameX - line * 0.5f, centerY - frameHalf, line, frameHalf * 2f), HudColor);

            float firstTick = Mathf.Floor((value - visibleUnits) / 10f) * 10f;
            float lastTick = value + visibleUnits;
            for (float tickValue = firstTick; tickValue <= lastTick + 0.001f; tickValue += 10f)
            {
                if (tickValue < value - visibleUnits - 0.001f)
                    continue;
                float y = centerY + (value - tickValue) * unitPx;
                bool major = Mathf.Abs(Mathf.Repeat(tickValue, 50f)) < 0.01f;
                float len = major ? majorLen : minorLen;
                if (speedSide)
                    FillRect(new Rect(frameX - len, y - thinLine * 0.5f, len, thinLine), HudColor);
                else
                    FillRect(new Rect(frameX, y - thinLine * 0.5f, len, thinLine), HudColor);
            }

            // Horizontal mark at the current value.
            FillRect(new Rect(frameX - 48f * s, centerY - line * 0.5f, 96f * s, line), HudColor);

            // Scale labels every 100 units. Skip labels within 40 units of
            // the pointer, like the reference layout (e.g. SPEED 282 shows
            // 400/200 but not 300).
            float firstLabel = Mathf.Ceil((value - visibleUnits) / 100f) * 100f;
            for (float labelValue = firstLabel; labelValue <= value + visibleUnits + 0.001f; labelValue += 100f)
            {
                if (Mathf.Abs(labelValue - value) < 40f)
                    continue;
                float y = centerY - (labelValue - value) * unitPx;
                string text = Mathf.RoundToInt(labelValue).ToString();
                if (speedSide)
                    GUI.Label(new Rect(frameX - 180f * s, y - 16f * s, 105f * s, 32f * s), text, _gaugeTickRightStyle);
                else
                    GUI.Label(new Rect(frameX + 65f * s, y - 16f * s, 80f * s, 32f * s), text, _gaugeTickLeftStyle);
            }

            string current = Mathf.RoundToInt(value).ToString();
            float boxW = 113f * s;
            float boxH = 34f * s;
            if (speedSide)
            {
                GUI.Label(new Rect(frameX - 260f * s, centerY - 27f * s, 185f * s, 54f * s), current + ">", _gaugeValueRightStyle);
                Rect box = new Rect(frameX - 90f * s - boxW, centerY - 48f * s - boxH * 0.5f, boxW, boxH);
                StrokeRect(box, Mathf.Max(1f, Mathf.Round(1.6f * s)), HudColor);
                GUI.Label(box, "SPEED", _headingLabelStyle);
            }
            else
            {
                GUI.Label(new Rect(frameX + 45f * s, centerY - 27f * s, 185f * s, 54f * s), "<" + current, _gaugeValueLeftStyle);
                Rect box = new Rect(frameX + 85f * s, centerY - 48f * s - boxH * 0.5f, boxW, boxH);
                StrokeRect(box, Mathf.Max(1f, Mathf.Round(1.6f * s)), HudColor);
                GUI.Label(box, "ALT", _headingLabelStyle);
            }
        }

        // 0.13.63: AC5 velocity vector = a circle with a horizontal wing on
        // each side and a short vertical stem above it. It marks the actual
        // flight path (the velocity direction), so at high angle of attack it
        // separates from the fixed nose / whiskey mark. The central W mark is
        // a different AC5 symbol and is intentionally not drawn here.
        private static void DrawVelocityVector(AircraftScript ac, float s)
        {
            Camera cam = Camera.main;
            if (cam == null || ac == null)
                return;
            Vector3 velocity = ac.Velocity;
            if (velocity.sqrMagnitude < 25f)
                return;
            Vector3 direction = velocity.normalized;
            // 0.13.70: user clarified the velocity vector must stay tied to the
            // actual world velocity point, even while free-looking or zooming.
            // So project it through the REAL camera (unlike the fixed-frame
            // pitch ladder); drag/zoom moves it around the screen accordingly.
            Vector3 projected = cam.WorldToScreenPoint(cam.transform.position + direction * 1000f);
            if (projected.z <= 0.01f)
                return;

            float x = projected.x;
            float y = Screen.height - projected.y;
            float margin = 28f * s;
            if (x < margin || x > Screen.width - margin || y < margin || y > Screen.height - margin)
                return;

            // 0.13.64: IMGUI texture/line drawing has no scene MSAA, so the
            // old rotated 3px rectangles showed obvious stair steps. Draw the
            // whole symbol as one high-resolution, analytically anti-aliased
            // texture instead (mipmaps + trilinear, stretched smoothly).
            EnsureVelocityTexture();
            Color oldColor = GUI.color;
            try
            {
                GUI.color = HudColor;
                // 0.13.66: user asked for a slightly smaller velocity vector.
                const float vectorScale = 0.8f;
                GUI.DrawTexture(new Rect(x - 40f * s * vectorScale, y - 32f * s * vectorScale,
                        80f * s * vectorScale, 64f * s * vectorScale),
                    _velocityTexture, ScaleMode.StretchToFill, true);
            }
            finally
            {
                GUI.color = oldColor;
            }
        }

        private static void EnsureVelocityTexture()
        {
            if (_velocityTexture != null)
                return;
            const int width = 512;
            const int height = 410;
            const float worldWidth = 80f;
            const float worldHeight = 64f;
            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, true);
            texture.name = "AC5VelocityVector";
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Trilinear;
            texture.hideFlags = HideFlags.HideAndDontSave;
            Color[] pixels = new Color[width * height];
            float pixelSize = worldWidth / width;
            for (int py = 0; py < height; py++)
            {
                // Texture row 0 is the BOTTOM row. Map it to +Y (down in
                // GUI space) so the top stem stays above the ring when the
                // texture is drawn upright.
                float y = (0.5f - (py + 0.5f) / height) * worldHeight;
                for (int px = 0; px < width; px++)
                {
                    float x = ((px + 0.5f) / width - 0.5f) * worldWidth;
                    float distance = VelocityVectorSdf(x, y);
                    float alpha = Mathf.Clamp01(distance / pixelSize + 0.5f);
                    pixels[py * width + px] = new Color(1f, 1f, 1f, alpha);
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(true, true);
            _velocityTexture = texture;
        }

        // Signed distance to the union of the ring, two horizontal wings and
        // the short top stem; positive values are inside the stroke.
        private static float VelocityVectorSdf(float x, float y)
        {
            const float radius = 14f;
            const float halfThickness = 1.25f;
            float ring = halfThickness - Mathf.Abs(Mathf.Sqrt(x * x + y * y) - radius);
            float wingLeft = BoxInside(x, y, -36f, -radius * 0.9f, -halfThickness, halfThickness);
            float wingRight = BoxInside(x, y, radius * 0.9f, 36f, -halfThickness, halfThickness);
            float stem = BoxInside(x, y, -halfThickness, halfThickness, -radius - 14f, -13f);
            return Mathf.Max(ring, Mathf.Max(wingLeft, Mathf.Max(wingRight, stem)));
        }

        private static float BoxInside(float x, float y, float xMin, float xMax, float yMin, float yMax)
        {
            float centerX = (xMin + xMax) * 0.5f;
            float centerY = (yMin + yMax) * 0.5f;
            float halfX = (xMax - xMin) * 0.5f;
            float halfY = (yMax - yMin) * 0.5f;
            float qx = Mathf.Abs(x - centerX) - halfX;
            float qy = Mathf.Abs(y - centerY) - halfY;
            float outsideX = Mathf.Max(qx, 0f);
            float outsideY = Mathf.Max(qy, 0f);
            float outside = Mathf.Sqrt(outsideX * outsideX + outsideY * outsideY);
            float inside = Mathf.Min(Mathf.Max(qx, qy), 0f);
            return -(outside + inside);
        }

        private static void EnsureHeadingStyles(float s)
        {
            int labelPx = Mathf.Max(10, Mathf.RoundToInt(22f * s));
            int numberPx = Mathf.Max(12, Mathf.RoundToInt(27f * s));
            int tickPx = Mathf.Max(8, Mathf.RoundToInt(16f * s));
            int weaponPx = Mathf.Max(9, Mathf.RoundToInt(19f * s));
            int switchPx = Mathf.Max(14, Mathf.RoundToInt(38f * s));
            if (_headingLabelStyle != null && _headingNumberStyle != null &&
                _gaugeTickRightStyle != null && _gaugeTickLeftStyle != null &&
                _gaugeValueRightStyle != null && _gaugeValueLeftStyle != null &&
                _weaponLabelStyle != null && _weaponValueRightStyle != null &&
                _weaponSwitchStyle != null &&
                _headingLabelPx == labelPx && _headingNumberPx == numberPx &&
                _gaugeTickPx == tickPx && _weaponLabelPx == weaponPx &&
                _weaponSwitchPx == switchPx)
                return;

            bool militaryUsed = false;
            Font labelFont = null;
            Font numberFont = null;
            Font tickFont = null;
            Font weaponFont = null;
            try
            {
                Font military = LoadMilitaryFont();
                if (military != null)
                {
                    // 0.13.84: use the game's own "Military" label font
                    // (Fonts/Parts/PS_Jefferies/Jefferies SDF, whose label
                    // option in SP2 is called "Military") for all HUD text.
                    labelFont = military;
                    numberFont = military;
                    tickFont = military;
                    weaponFont = military;
                    militaryUsed = true;
                }
                else
                {
                    string[] names = { "Bahnschrift", "Consolas", "Arial" };
                    labelFont = Font.CreateDynamicFontFromOSFont(names, labelPx);
                    numberFont = Font.CreateDynamicFontFromOSFont(names, numberPx);
                    tickFont = Font.CreateDynamicFontFromOSFont(names, tickPx);
                    weaponFont = Font.CreateDynamicFontFromOSFont(names, weaponPx);
                }
            }
            catch { }
            if (labelFont == null)
                labelFont = GUI.skin.label.font;
            if (numberFont == null)
                numberFont = GUI.skin.label.font;
            if (tickFont == null)
                tickFont = GUI.skin.label.font;
            if (weaponFont == null)
                weaponFont = GUI.skin.label.font;

            _headingLabelStyle = new GUIStyle(GUI.skin.label);
            _headingLabelStyle.font = labelFont;
            _headingLabelStyle.fontSize = labelPx;
            _headingLabelStyle.fontStyle = militaryUsed ? FontStyle.Normal : FontStyle.Bold;
            _headingLabelStyle.alignment = TextAnchor.MiddleCenter;
            _headingLabelStyle.wordWrap = false;
            _headingLabelStyle.clipping = TextClipping.Overflow;
            _headingLabelStyle.richText = false;
            _headingLabelStyle.normal.textColor = HudGreen;

            _headingNumberStyle = new GUIStyle(_headingLabelStyle);
            _headingNumberStyle.font = numberFont;
            _headingNumberStyle.fontSize = numberPx;
            _headingNumberStyle.normal.textColor = HudGreen;

            _gaugeTickRightStyle = new GUIStyle(_headingLabelStyle);
            _gaugeTickRightStyle.font = tickFont;
            _gaugeTickRightStyle.fontSize = tickPx;
            _gaugeTickRightStyle.alignment = TextAnchor.MiddleRight;
            _gaugeTickLeftStyle = new GUIStyle(_gaugeTickRightStyle);
            _gaugeTickLeftStyle.alignment = TextAnchor.MiddleLeft;

            _gaugeValueRightStyle = new GUIStyle(_headingNumberStyle);
            _gaugeValueRightStyle.alignment = TextAnchor.MiddleRight;
            _gaugeValueLeftStyle = new GUIStyle(_gaugeValueRightStyle);
            _gaugeValueLeftStyle.alignment = TextAnchor.MiddleLeft;

            // Slightly smaller label font for the dynamic weapon-name rows so
            // long names such as "AIM-9X BLOCK II" fit inside their boxes.
            _weaponLabelStyle = new GUIStyle(_headingLabelStyle);
            _weaponLabelStyle.font = weaponFont;
            _weaponLabelStyle.fontSize = weaponPx;
            _weaponLabelStyle.normal.textColor = HudGreen;
            _weaponValueRightStyle = new GUIStyle(_weaponLabelStyle);
            _weaponValueRightStyle.alignment = TextAnchor.MiddleRight;

            // 0.13.86: big centred bottom prompt when the selected weapon
            // changes ("WEAPON:AIM-9X"). Uses the same HUD/Military font.
            _weaponSwitchStyle = new GUIStyle(_headingLabelStyle);
            _weaponSwitchStyle.fontSize = switchPx;
            _weaponSwitchStyle.alignment = TextAnchor.MiddleCenter;
            _weaponSwitchStyle.wordWrap = false;
            _weaponSwitchStyle.clipping = TextClipping.Overflow;
            _weaponSwitchStyle.normal.textColor = HudGreen;

            _headingLabelPx = labelPx;
            _headingNumberPx = numberPx;
            _gaugeTickPx = tickPx;
            _weaponLabelPx = weaponPx;
            _weaponSwitchPx = switchPx;
        }

        private static Font LoadMilitaryFont()
        {
            if (_militaryFontTried)
                return _militaryFont;
            _militaryFontTried = true;
            try
            {
                // 0.13.85: the legacy Font asset is directly exposed in the
                // Resources map (globalgamemanagers: Fonts/Parts/PS_Jefferies/
                // Jefferies -> a Font, while the SDF TMP asset has a null
                // sourceFontFile in the built player). Prefer this one.
                Font legacyFont = Resources.Load<Font>("Fonts/Parts/PS_Jefferies/Jefferies");
                if (legacyFont != null)
                {
                    _militaryFont = legacyFont;
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] HUD font: Military/Jefferies (" +
                        _militaryFont.name + ", dynamic=" + _militaryFont.dynamic + ")");
                    return _militaryFont;
                }
                Type tmpType = Type.GetType("TMPro.TMP_FontAsset, Unity.TextMeshPro");
                if (tmpType == null)
                {
                    Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
                    for (int i = 0; i < assemblies.Length; i++)
                    {
                        tmpType = assemblies[i].GetType("TMPro.TMP_FontAsset", false);
                        if (tmpType != null)
                            break;
                    }
                }
                if (tmpType == null)
                {
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] HUD font: TMP_FontAsset type not found; using OS fallback");
                    return null;
                }
                UnityEngine.Object asset = Resources.Load("Fonts/Parts/PS_Jefferies/Jefferies SDF", tmpType);
                if (asset == null)
                {
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] HUD font: Military/Jefferies SDF asset not found; using OS fallback");
                    return null;
                }
                PropertyInfo sourceProperty = tmpType.GetProperty("sourceFontFile",
                    BindingFlags.Instance | BindingFlags.Public);
                if (sourceProperty != null)
                    _militaryFont = sourceProperty.GetValue(asset, null) as Font;
                if (_militaryFont == null)
                {
                    FieldInfo sourceField = tmpType.GetField("m_SourceFontFile",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    if (sourceField != null)
                        _militaryFont = sourceField.GetValue(asset) as Font;
                }
                if (_militaryFont != null)
                {
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] HUD font: Military/Jefferies (" +
                        _militaryFont.name + ", dynamic=" + _militaryFont.dynamic + ")");
                }
                else
                {
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] HUD font: Military/Jefferies asset has no source font; using OS fallback");
                }
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] HUD font load failed: " + e.Message + "; using OS fallback");
                _militaryFont = null;
            }
            return _militaryFont;
        }

        private static void FillRect(Rect r, Color color)
        {
            Color old = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = old;
        }

        private static void StrokeRect(Rect r, float t, Color color)
        {
            FillRect(new Rect(r.x, r.y, r.width, t), color);
            FillRect(new Rect(r.x, r.yMax - t, r.width, t), color);
            FillRect(new Rect(r.x, r.y + t, t, r.height - t * 2f), color);
            FillRect(new Rect(r.xMax - t, r.y + t, t, r.height - t * 2f), color);
        }
    }
}
