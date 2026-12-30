using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Assets.Scripts;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using UnityEngine;
using UnityEngine.UI;

namespace SP2AC5Tunnel
{
    // Detailed bottom-left green tunnel minimap. Shown only while the local
    // player is inside the tunnel (aircraft or on foot), fading in/out.
    // The main view is a zoomed slice of the real tunnel plan-view map
    // (assets/tunnel_minimap.png, north/+z at the top, real S-bends, twin
    // lanes and wide halls), shifted so ~2.5 km ahead of the player is shown.
    // A thin strip on the right shows the whole tunnel with the player's z.
    // The bottom line reports the largest upcoming bend within 2.5 km using
    // the dense 20 m centerline in Ac5TunnelMapData.
    internal sealed class Ac5TunnelMinimap : MonoBehaviour
    {
        private static float FadeSeconds { get { return Ac5Params.F("Minimap", "FadeSeconds", 0.45f); } }
        private static float AheadMeters { get { return Ac5Params.F("Minimap", "AheadMeters", 2500f); } }
        private static float BehindMeters { get { return Ac5Params.F("Minimap", "BehindMeters", 600f); } }
        private const string MapResourceFile = "tunnel_minimap.png";
        // Matches the on-screen main panel at 1080p (120*s x 244*s) so the
        // view is effectively 1:1 at s=1 and scales uniformly otherwise.
        private static int ViewWidth { get { return Ac5Params.I("Minimap", "ViewWidth", 184); } }
        private static int ViewHeight { get { return Ac5Params.I("Minimap", "ViewHeight", 184); } }
        private static float ViewUpdateSeconds { get { return Ac5Params.F("Minimap", "ViewUpdateSeconds", 0.1f); } }
        private static bool AutoZoomEnabled { get { return Ac5Params.B("Minimap", "AutoZoom", true); } }
        private static float AutoZoomMargin { get { return Ac5Params.F("Minimap", "AutoZoomMargin", 0.10f); } }
        private static float SelectedBlinkSeconds { get { return Ac5Params.F("Minimap", "SelectedBlinkSeconds", 1.8f); } }

        private static Texture2D _white;
        private static Texture2D _arrow;
        private static Texture2D _paperPlane;
        private static Texture2D _map;
        private static Color32[] _mapPixels;
        private static int _mapPixelW;
        private static int _mapPixelH;
        private static Texture2D _viewTex;
        private static bool _mapTried;
        private static GUIStyle _hintStyle;
        private static int _hintFontSize;

        private float _alpha;
        private Vector3 _localPos;
        private float _headingDeg;
        private float _travelDir = -1f;
        private bool _hasPos;
        private string _turnText = string.Empty;
        private Color32[] _viewPixels;
        private float _nextViewAt;
        private float _nextHintAt;
        private float _viewMsSum;
        private int _viewCalls;
        private float _nextPerfAt;

        // 0.13.31: GPU (UGUI) minimap. The pre-rendered north-up map texture
        // is shown in a masked square viewport; the RawImage is scaled and
        // rotated by the heading so the GPU does all sampling. No per-pixel
        // CPU resampling.
        private bool _uiTried;
        private bool _useGpu;
        private GameObject _canvasGo;
        private Canvas _canvas;
        private CanvasGroup _canvasGroup;
        private RectTransform _panelRt;
        private RectTransform _viewportRt;
        private RectTransform _mapRt;
        private RectTransform _playerRt;
        private RectTransform _northRt;
        private RectTransform _hintRt;
        private RawImage _mapImage;
        private RawImage _playerImage;
        private RawImage _northImage;
        private Image _bgImage;
        private Image[] _borderImages;
        private Text _hintText;
        private Image _overviewBg;
        private RectTransform _overviewRt;
        private RawImage _overviewImage;
        private RectTransform _overviewMarkerRt;
        private RawImage _overviewMarker;
        private bool _playerLocked;
        private bool _themeInit;
        private bool _themeLocked;
        private bool _hasSelectedTarget;
        private Vector3 _selectedTargetLocal;
        private const int MaxMapIcons = 48;
        private const int MaxMapMissiles = 48;
        private struct MapIconData
        {
            public Vector3 Local;
            public float HeadingDeg;
            public bool Ground;
            public bool Selected;
        }
        private struct MapMissileData
        {
            public Vector3 Local;
            public Vector3 Dir;
        }
        private readonly List<MapIconData> _mapIcons = new List<MapIconData>(MaxMapIcons);
        private readonly List<MapMissileData> _mapMissileData = new List<MapMissileData>(MaxMapMissiles);
        private RawImage[] _iconPool;
        private RectTransform[] _iconPoolRt;
        private RawImage[] _missilePool;
        private RectTransform[] _missilePoolRt;

        private void Update()
        {
            try
            {
                EnsureMapTexture();
                EnsureTextures();
                if (_map != null)
                    EnsureUi();
                bool inside = false;
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene != null && scene.LocalPlayer != null)
                {
                    inside = Ac5EnvironmentFix.InsideTunnel(scene);
                    if (inside)
                    {
                        FlightScenePlayer p = scene.LocalPlayer;
                        Vector3 global = p.GlobalPosition;
                        _localPos = Ac5TunnelPlugin.ArenaLocalPoint(global);
                        Vector3 worldFwd = Vector3.forward;
                        if (p.Aircraft != null)
                        {
                            // 0.13.33: AircraftScript.transform is the craft root
                            // and in flight its forward stays near the world N/S
                            // axis. The game itself uses MainCockpit.transform.forward
                            // for pitch/heading, so use that for the minimap too.
                            worldFwd = p.Aircraft.transform.forward;
                            try
                            {
                                if (p.Aircraft.MainCockpit != null)
                                    worldFwd = p.Aircraft.MainCockpit.transform.forward;
                            }
                            catch { }
                        }
                        else if (p.Avatar != null)
                            worldFwd = p.Avatar.transform.forward;
                        Vector3 ahead = Ac5TunnelPlugin.ArenaLocalPoint(global + worldFwd * 10f);
                        Vector3 d = ahead - _localPos;
                        _headingDeg = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
                        if (Mathf.Abs(d.z) > 0.05f)
                            _travelDir = d.z < 0f ? -1f : 1f;
                        _hasPos = true;
                        RefreshSelectedTarget(scene);
                        if (Time.unscaledTime >= _nextHintAt)
                        {
                            _nextHintAt = Time.unscaledTime + 0.2f;
                            _turnText = BuildTurnHint();
                        }
                    }
                }
                if (!inside)
                    _hasSelectedTarget = false;
                // 0.13.35: the local player's own targeting warning state is
                // exactly what drives the stock WARNING / LOCKED HUD (our
                // enemy missiles feed TargetingSystem.Alert). Locked -> red map.
                bool incomingLock = false;
                try
                {
                    if (scene != null && scene.LocalPlayer != null)
                    {
                        var ac = scene.LocalPlayer.Aircraft;
                        if (ac != null && ac.TargetingSystem != null &&
                            ac.TargetingSystem.CurrentWarningState == TargetingSystem.WarningState.Locked)
                            incomingLock = true;
                    }
                }
                catch { }
                _playerLocked = incomingLock;
                if (!_useGpu && inside && _hasPos && _mapPixels != null)
                {
                    float viewNow = Time.unscaledTime;
                    if (_viewTex == null || viewNow >= _nextViewAt)
                    {
                        _nextViewAt = viewNow + ViewUpdateSeconds;
                        RenderViewTexture();
                    }
                }
                if (Time.unscaledTime >= _nextPerfAt)
                {
                    _nextPerfAt = Time.unscaledTime + 5f;
                    if (_viewCalls > 0 && Ac5Params.B("Diagnostics", "PerfLog", true))
                        Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] minimap view perf: avg=" +
                            (_viewMsSum / _viewCalls).ToString("0.000") + "ms calls=" + _viewCalls +
                            " total=" + _viewMsSum.ToString("0.0") + "ms");
                    _viewMsSum = 0f; _viewCalls = 0;
                }
                float dt = Time.unscaledDeltaTime;
                if (dt < 0f)
                    dt = 0f;
                _alpha = Mathf.MoveTowards(_alpha, inside ? 1f : 0f, dt / FadeSeconds);
                if (_useGpu)
                {
                    float s = Mathf.Clamp(Screen.height / 1080f, 0.8f, 2.2f);
                    UpdateUi(s);
                }
            }
            catch { }
        }

        private void OnDestroy()
        {
            if (_canvasGo != null)
            {
                try { UnityEngine.Object.Destroy(_canvasGo); } catch { }
                _canvasGo = null;
            }
        }

        private void EnsureUi()
        {
            if (_uiTried)
                return;
            _uiTried = true;
            try
            {
                if (_map == null)
                    return;
                _canvasGo = new GameObject("AC5 Tunnel Minimap", typeof(RectTransform));
                _canvasGo.hideFlags = HideFlags.HideAndDontSave;
                _canvas = _canvasGo.AddComponent<Canvas>();
                _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                _canvas.sortingOrder = 32760;
                _canvasGroup = _canvasGo.AddComponent<CanvasGroup>();
                _canvasGroup.interactable = false;
                _canvasGroup.blocksRaycasts = false;
                CanvasScaler scaler = _canvasGo.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
                scaler.scaleFactor = 1f;

                GameObject panelGo = new GameObject("Panel", typeof(RectTransform));
                panelGo.transform.SetParent(_canvasGo.transform, false);
                _panelRt = panelGo.GetComponent<RectTransform>();
                _panelRt.anchorMin = _panelRt.anchorMax = new Vector2(0f, 0f);
                _panelRt.pivot = new Vector2(0f, 0f);
                _bgImage = panelGo.AddComponent<Image>();
                _bgImage.color = new Color(0.01f, 0.05f, 0.02f, 0.62f);
                _bgImage.raycastTarget = false;

                GameObject viewportGo = new GameObject("Viewport", typeof(RectTransform));
                viewportGo.transform.SetParent(panelGo.transform, false);
                _viewportRt = viewportGo.GetComponent<RectTransform>();
                _viewportRt.anchorMin = _viewportRt.anchorMax = new Vector2(0f, 0f);
                _viewportRt.pivot = new Vector2(0f, 0f);
                // 0.13.32: RectMask2D clips the rotated map deterministically;
                // the stencil Mask with a nearly transparent mask image hid the
                // whole viewport (empty green square).
                RectMask2D rectMask = viewportGo.AddComponent<RectMask2D>();

                GameObject mapGo = new GameObject("Map", typeof(RectTransform));
                mapGo.transform.SetParent(viewportGo.transform, false);
                _mapRt = mapGo.GetComponent<RectTransform>();
                _mapImage = mapGo.AddComponent<RawImage>();
                _mapImage.texture = _map;
                _mapImage.color = Color.white;
                _mapImage.raycastTarget = false;

                GameObject playerGo = new GameObject("Player", typeof(RectTransform));
                playerGo.transform.SetParent(viewportGo.transform, false);
                _playerRt = playerGo.GetComponent<RectTransform>();
                _playerRt.anchorMin = _playerRt.anchorMax = new Vector2(0.5f, 0f);
                _playerRt.pivot = new Vector2(0.5f, 0.5f);
                _playerRt.anchoredPosition = Vector2.zero;
                _playerImage = playerGo.AddComponent<RawImage>();
                _playerImage.texture = _paperPlane;
                _playerImage.color = Color.white;
                _playerImage.raycastTarget = false;

                GameObject northGo = new GameObject("North", typeof(RectTransform));
                northGo.transform.SetParent(viewportGo.transform, false);
                _northRt = northGo.GetComponent<RectTransform>();
                _northRt.anchorMin = _northRt.anchorMax = new Vector2(1f, 1f);
                _northRt.pivot = new Vector2(0.5f, 0.5f);
                _northImage = northGo.AddComponent<RawImage>();
                _northImage.texture = _arrow;
                _northImage.color = new Color(0.62f, 1f, 0.72f, 0.9f);
                _northImage.raycastTarget = false;

                // 0.13.83: pooled unit icons and missile lines, all clipped by
                // the viewport's RectMask2D. The icon pool uses the paper-plane
                // texture for aircraft and the 1x1 white texture for ground
                // units (square dots); the missile pool uses the white texture
                // as a short oriented line.
                _iconPool = new RawImage[MaxMapIcons];
                _iconPoolRt = new RectTransform[MaxMapIcons];
                for (int i = 0; i < MaxMapIcons; i++)
                {
                    GameObject iconGo = new GameObject("MapIcon" + i, typeof(RectTransform));
                    iconGo.transform.SetParent(viewportGo.transform, false);
                    RectTransform rt = iconGo.GetComponent<RectTransform>();
                    rt.anchorMin = rt.anchorMax = Vector2.zero;
                    rt.pivot = new Vector2(0.5f, 0.5f);
                    RawImage ri = iconGo.AddComponent<RawImage>();
                    ri.texture = _paperPlane;
                    ri.color = Color.white;
                    ri.raycastTarget = false;
                    iconGo.SetActive(false);
                    _iconPool[i] = ri;
                    _iconPoolRt[i] = rt;
                }
                _missilePool = new RawImage[MaxMapMissiles];
                _missilePoolRt = new RectTransform[MaxMapMissiles];
                for (int i = 0; i < MaxMapMissiles; i++)
                {
                    GameObject missileGo = new GameObject("MapMissile" + i, typeof(RectTransform));
                    missileGo.transform.SetParent(viewportGo.transform, false);
                    RectTransform rt = missileGo.GetComponent<RectTransform>();
                    rt.anchorMin = rt.anchorMax = Vector2.zero;
                    rt.pivot = new Vector2(0.5f, 0.5f);
                    RawImage ri = missileGo.AddComponent<RawImage>();
                    ri.texture = _white;
                    ri.color = Color.white;
                    ri.raycastTarget = false;
                    missileGo.SetActive(false);
                    _missilePool[i] = ri;
                    _missilePoolRt[i] = rt;
                }

                // 0.13.34: full-tunnel preview (kept as an inset on the right
                // side of the square; rotated only 0/180 by the N/S travel
                // direction).
                GameObject ovBgGo = new GameObject("OverviewBg", typeof(RectTransform));
                ovBgGo.transform.SetParent(panelGo.transform, false);
                _overviewBg = ovBgGo.AddComponent<Image>();
                _overviewBg.color = new Color(0f, 0.03f, 0.015f, 0.62f);
                _overviewBg.raycastTarget = false;
                RectTransform ovBgRt = ovBgGo.GetComponent<RectTransform>();
                ovBgRt.anchorMin = ovBgRt.anchorMax = new Vector2(0f, 0f);
                ovBgRt.pivot = new Vector2(0f, 0f);

                GameObject ovGo = new GameObject("Overview", typeof(RectTransform));
                ovGo.transform.SetParent(panelGo.transform, false);
                _overviewRt = ovGo.GetComponent<RectTransform>();
                _overviewRt.anchorMin = _overviewRt.anchorMax = new Vector2(0f, 0f);
                // 0.13.35: rotate the preview around its CENTRE so the 180 deg
                // flip keeps it inside the strip (pivot 0,0 moved it off-screen
                // and only the unrotated player marker remained visible).
                _overviewRt.pivot = new Vector2(0.5f, 0.5f);
                _overviewImage = ovGo.AddComponent<RawImage>();
                _overviewImage.texture = _map;
                _overviewImage.color = new Color(1f, 1f, 1f, 0.85f);
                _overviewImage.raycastTarget = false;

                GameObject ovMarkerGo = new GameObject("OverviewMarker", typeof(RectTransform));
                ovMarkerGo.transform.SetParent(panelGo.transform, false);
                _overviewMarkerRt = ovMarkerGo.GetComponent<RectTransform>();
                _overviewMarkerRt.anchorMin = _overviewMarkerRt.anchorMax = new Vector2(0f, 0f);
                _overviewMarkerRt.pivot = new Vector2(0f, 0.5f);
                _overviewMarker = ovMarkerGo.AddComponent<RawImage>();
                _overviewMarker.texture = _white;
                _overviewMarker.color = new Color(0.8f, 1f, 0.85f, 0.95f);
                _overviewMarker.raycastTarget = false;

                GameObject hintGo = new GameObject("Hint", typeof(RectTransform));
                hintGo.transform.SetParent(panelGo.transform, false);
                _hintRt = hintGo.GetComponent<RectTransform>();
                _hintRt.anchorMin = _hintRt.anchorMax = new Vector2(0f, 0f);
                _hintRt.pivot = new Vector2(0f, 0f);
                _hintText = hintGo.AddComponent<Text>();
                try
                {
                    Font font = Font.CreateDynamicFontFromOSFont(
                        new string[] { "Microsoft YaHei", "SimHei", "Arial" }, 16);
                    if (font != null)
                        _hintText.font = font;
                }
                catch { }
                _hintText.color = new Color(0.62f, 1f, 0.72f, 1f);
                _hintText.alignment = TextAnchor.MiddleLeft;
                _hintText.horizontalOverflow = HorizontalWrapMode.Overflow;
                _hintText.verticalOverflow = VerticalWrapMode.Overflow;
                _hintText.raycastTarget = false;
                _hintText.supportRichText = false;

                _borderImages = new Image[4];
                for (int i = 0; i < 4; i++)
                {
                    GameObject b = new GameObject("Border" + i, typeof(RectTransform));
                    b.transform.SetParent(panelGo.transform, false);
                    RectTransform rt = b.GetComponent<RectTransform>();
                    rt.anchorMin = rt.anchorMax = new Vector2(0f, 0f);
                    rt.pivot = new Vector2(0f, 0f);
                    Image img = b.AddComponent<Image>();
                    img.color = new Color(0.42f, 1f, 0.55f, 0.95f);
                    img.raycastTarget = false;
                    _borderImages[i] = img;
                }
                _canvasGo.SetActive(false);
                _useGpu = true;
            }
            catch (Exception e)
            {
                _useGpu = false;
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] minimap UI init failed: " + e.Message);
            }
        }

        private void ApplyTheme(bool locked)
        {
            if (_themeInit && _themeLocked == locked)
                return;
            _themeInit = true;
            _themeLocked = locked;
            Color border = locked ? new Color(1f, 0.35f, 0.35f, 0.95f)
                : new Color(0.42f, 1f, 0.55f, 0.95f);
            _bgImage.color = locked ? new Color(0.08f, 0.015f, 0.015f, 0.62f)
                : new Color(0.01f, 0.05f, 0.02f, 0.62f);
            _overviewBg.color = locked ? new Color(0.06f, 0.01f, 0.01f, 0.62f)
                : new Color(0f, 0.03f, 0.015f, 0.62f);
            _mapImage.color = locked ? new Color(1f, 0.4f, 0.4f, 1f) : Color.white;
            _overviewImage.color = locked ? new Color(1f, 0.4f, 0.4f, 0.85f)
                : new Color(1f, 1f, 1f, 0.85f);
            _playerImage.color = locked ? new Color(1f, 0.5f, 0.45f, 1f)
                : Color.white;
            _northImage.color = locked ? new Color(1f, 0.5f, 0.45f, 0.9f)
                : new Color(0.62f, 1f, 0.72f, 0.9f);
            _overviewMarker.color = locked ? new Color(1f, 0.55f, 0.5f, 0.95f)
                : new Color(0.8f, 1f, 0.85f, 0.95f);
            _hintText.color = locked ? new Color(1f, 0.55f, 0.5f, 1f)
                : new Color(0.62f, 1f, 0.72f, 1f);
            if (_borderImages != null)
            {
                for (int i = 0; i < _borderImages.Length; i++)
                    if (_borderImages[i] != null)
                        _borderImages[i].color = border;
            }
        }

        private void UpdateUi(float s)
        {
            if (!_useGpu || _canvasGo == null)
                return;
            try
            {
                float panelSize = Ac5Params.F("Minimap", "PanelSize", 280f) * s;
                float margin = Ac5Params.F("Minimap", "PanelMargin", 18f) * s;
                float bottomMargin = Ac5Params.F("Minimap", "BottomMargin", 120f) * s;
                float pad = Ac5Params.F("Minimap", "PanelPad", 8f) * s;
                float hintH = Ac5Params.F("Minimap", "HintHeight", 20f) * s;
                float main = panelSize - pad * 2f;

                _panelRt.anchoredPosition = new Vector2(margin, bottomMargin);
                _panelRt.sizeDelta = new Vector2(panelSize, panelSize);
                _viewportRt.anchoredPosition = new Vector2(pad, pad);
                _viewportRt.sizeDelta = new Vector2(main, main);

                float bt = 2f * s;
                if (_borderImages != null && _borderImages.Length == 4)
                {
                    SetRect(_borderImages[0].rectTransform, new Vector2(0f, panelSize - bt), new Vector2(panelSize, bt));
                    SetRect(_borderImages[1].rectTransform, new Vector2(0f, 0f), new Vector2(panelSize, bt));
                    SetRect(_borderImages[2].rectTransform, new Vector2(0f, 0f), new Vector2(bt, panelSize));
                    SetRect(_borderImages[3].rectTransform, new Vector2(panelSize - bt, 0f), new Vector2(bt, panelSize));
                }

                float rangeX = Ac5TunnelMapData.MaxX - Ac5TunnelMapData.MinX;
                float rangeZ = Ac5TunnelMapData.MaxZ - Ac5TunnelMapData.MinZ;
                // 0.13.83: auto zoom. The view is a square in heading-up
                // coordinates, centered on the midpoint between the player and
                // the selected target, and half-span is expanded until both
                // are inside (with a margin). Target behind -> f < 0 -> the
                // view pans so the player moves up and the target is visible
                // below. With no selected target the original 2500/600 layout
                // (player 19% from the bottom) is unchanged.
                float ahead = AheadMeters;
                float behind = BehindMeters;
                float halfSpan = Mathf.Max(1f, ahead + behind) * 0.5f;
                float centerR = 0f;
                float centerF = (ahead - behind) * 0.5f;
                float headingRad = _headingDeg * Mathf.Deg2Rad;
                float cosH = Mathf.Cos(headingRad);
                float sinH = Mathf.Sin(headingRad);
                if (AutoZoomEnabled && _hasSelectedTarget)
                {
                    float sx = _selectedTargetLocal.x - _localPos.x;
                    float sz = _selectedTargetLocal.z - _localPos.z;
                    float targetRight = sx * cosH - sz * sinH;
                    float targetForward = sx * sinH + sz * cosH;
                    float zoomMargin = Mathf.Clamp(AutoZoomMargin, 0f, 0.35f);
                    float neededHalf = Mathf.Max(Mathf.Abs(targetRight), Mathf.Abs(targetForward)) /
                        Mathf.Max(0.2f, 2f * (1f - zoomMargin));
                    halfSpan = Mathf.Max(halfSpan, neededHalf);
                    centerR = targetRight * 0.5f;
                    centerF = targetForward * 0.5f;
                }
                float k = main / Mathf.Max(1f, 2f * halfSpan);
                _mapRt.sizeDelta = new Vector2(rangeX * k, rangeZ * k);
                float u = rangeX > 0f ? (_localPos.x - Ac5TunnelMapData.MinX) / rangeX : 0.5f;
                float v = rangeZ > 0f ? (_localPos.z - Ac5TunnelMapData.MinZ) / rangeZ : 0.5f;
                // 0.13.34: keep the map edge glued to the player cursor when
                // the player is just outside the map bounds (at the tunnel
                // ends) instead of leaving the cursor below empty space.
                u = Mathf.Clamp01(u);
                v = Mathf.Clamp01(v);
                float anchorX = 0.5f - centerR / Mathf.Max(1f, 2f * halfSpan);
                float anchorY = 0.5f - centerF / Mathf.Max(1f, 2f * halfSpan);
                _mapRt.anchorMin = _mapRt.anchorMax = new Vector2(anchorX, anchorY);
                _mapRt.pivot = new Vector2(u, v);
                _mapRt.anchoredPosition = Vector2.zero;
                _mapRt.localRotation = Quaternion.Euler(0f, 0f, _headingDeg);

                float ps = 15f * s;
                _playerRt.anchorMin = _playerRt.anchorMax = new Vector2(anchorX, anchorY);
                _playerRt.anchoredPosition = Vector2.zero;
                _playerRt.sizeDelta = new Vector2(ps, ps);

                CollectMapEntities();
                UpdateMapIcons(s, main, k, anchorX, anchorY, cosH, sinH);

                float ns = 10f * s;
                _northRt.sizeDelta = new Vector2(ns, ns);
                _northRt.anchoredPosition = new Vector2(-11f * s, -12f * s);
                _northRt.localRotation = Quaternion.Euler(0f, 0f, _headingDeg);

                // 0.13.34: full map preview on the right edge of the square,
                // flipped 180 when travelling south so the direction of travel
                // is always up in the preview.
                float ovW = Ac5Params.F("Minimap", "OverviewWidth", 24f) * s;
                float ovPad = 2f * s;
                float ovX = pad + main - ovW - ovPad;
                float ovY = pad + ovPad;
                float ovH = main - ovPad * 2f;
                RectTransform ovBgRt = _overviewBg.rectTransform;
                ovBgRt.anchoredPosition = new Vector2(ovX - ovPad, ovY - ovPad);
                ovBgRt.sizeDelta = new Vector2(ovW + ovPad * 2f, ovH + ovPad * 2f);
                _overviewRt.anchoredPosition = new Vector2(ovX + ovW * 0.5f, ovY + ovH * 0.5f);
                _overviewRt.sizeDelta = new Vector2(ovW, ovH);
                _overviewRt.localRotation = Quaternion.Euler(0f, 0f, _travelDir < 0f ? 180f : 0f);
                float markerFrac = _travelDir < 0f ? 1f - v : v;
                _overviewMarkerRt.anchoredPosition = new Vector2(ovX, ovY + markerFrac * ovH);
                _overviewMarkerRt.sizeDelta = new Vector2(ovW, 2f * s);

                int hfs = Mathf.Max(9, Mathf.RoundToInt(Ac5Params.F("Minimap", "HintFontSize", 10f) * s));
                if (_hintText.fontSize != hfs)
                    _hintText.fontSize = hfs;
                _hintRt.anchoredPosition = new Vector2(pad, pad);
                _hintRt.sizeDelta = new Vector2(main, hintH);
                string t = _turnText ?? string.Empty;
                if (_hintText.text != t)
                    _hintText.text = t;

                ApplyTheme(_playerLocked);
                _canvasGroup.alpha = _alpha;
                bool show = _alpha > 0.001f;
                if (_canvasGo.activeSelf != show)
                    _canvasGo.SetActive(show);
            }
            catch { }
        }

        private void RefreshSelectedTarget(FlightSceneScript scene)
        {
            _hasSelectedTarget = false;
            try
            {
                if (scene == null || scene.LocalPlayer == null)
                    return;
                var ac = scene.LocalPlayer.Aircraft;
                if (ac == null || ac.TargetingSystem == null)
                    return;
                TrackedTarget tt = ac.TargetingSystem.CurrentTrackedTarget;
                if (tt == null || !tt.Selected || tt.Target == null || tt.Target.IsDead)
                    return;
                Vector3 absolute = Utility.ConvertFloatingOriginToAbsolutePosition(tt.Target.Position);
                _selectedTargetLocal = Ac5TunnelPlugin.ArenaLocalPoint(absolute);
                _hasSelectedTarget = true;
            }
            catch { }
        }

        private void CollectMapEntities()
        {
            _mapIcons.Clear();
            _mapMissileData.Clear();
            try
            {
                Ac5AAGunSystem sys = Ac5AAGunSystem.Instance;
                if (sys != null)
                {
                    int count = sys.MinimapUnitCount;
                    for (int i = 0; i < count && _mapIcons.Count < MaxMapIcons; i++)
                    {
                        Vector3 pos;
                        bool isPlane;
                        Vector3 fwd;
                        if (!sys.TryGetMinimapUnit(i, out pos, out isPlane, out fwd))
                            continue;
                        MapIconData d = new MapIconData();
                        d.Local = pos;
                        d.Ground = !isPlane;
                        d.HeadingDeg = isPlane ? Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg : 0f;
                        d.Selected = false;
                        _mapIcons.Add(d);
                    }
                    int missiles = sys.MinimapMissileCount;
                    for (int i = 0; i < missiles && _mapMissileData.Count < MaxMapMissiles; i++)
                    {
                        Vector3 pos;
                        Vector3 dir;
                        if (!sys.TryGetMinimapMissile(i, out pos, out dir))
                            continue;
                        MapMissileData m = new MapMissileData();
                        m.Local = pos;
                        m.Dir = dir;
                        _mapMissileData.Add(m);
                    }
                }
            }
            catch { }

            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene != null && scene.AllPlayers != null)
                {
                    FlightScenePlayer local = scene.LocalPlayer;
                    for (int i = 0; i < scene.AllPlayers.Count && _mapIcons.Count < MaxMapIcons; i++)
                    {
                        FlightScenePlayer p = scene.AllPlayers[i];
                        if (p == null || ReferenceEquals(p, local))
                            continue;
                        var ac = p.Aircraft;
                        if (ac == null)
                            continue;
                        Vector3 global = p.GlobalPosition;
                        Vector3 localPos = Ac5TunnelPlugin.ArenaLocalPoint(global);
                        Vector3 worldFwd = ac.transform.forward;
                        try
                        {
                            if (ac.MainCockpit != null)
                                worldFwd = ac.MainCockpit.transform.forward;
                        }
                        catch { }
                        Vector3 ahead = Ac5TunnelPlugin.ArenaLocalPoint(global + worldFwd * 10f);
                        Vector3 dir = ahead - localPos;
                        MapIconData d = new MapIconData();
                        d.Local = localPos;
                        d.Ground = false;
                        d.HeadingDeg = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
                        d.Selected = false;
                        _mapIcons.Add(d);
                    }
                }
            }
            catch { }

            // Mark the icon nearest to the selected target as blinking. The
            // selected target can be an enemy unit or another player's craft.
            try
            {
                if (_hasSelectedTarget && _mapIcons.Count > 0)
                {
                    int best = -1;
                    float bestSq = 60f * 60f;
                    for (int i = 0; i < _mapIcons.Count; i++)
                    {
                        MapIconData d = _mapIcons[i];
                        float dx = d.Local.x - _selectedTargetLocal.x;
                        float dz = d.Local.z - _selectedTargetLocal.z;
                        float sq = dx * dx + dz * dz;
                        if (sq < bestSq)
                        {
                            bestSq = sq;
                            best = i;
                        }
                    }
                    if (best >= 0)
                    {
                        MapIconData d = _mapIcons[best];
                        d.Selected = true;
                        _mapIcons[best] = d;
                    }
                }
            }
            catch { }
        }

        private void UpdateMapIcons(float s, float main, float k, float anchorX, float anchorY, float cosH, float sinH)
        {
            int usedIcons = 0;
            int usedMissiles = 0;
            try
            {
                float period = Mathf.Max(0.2f, SelectedBlinkSeconds);
                float phase = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime / period * Mathf.PI * 2f);
                float blinkAlpha = Mathf.Lerp(0.25f, 1f, phase);
                Color baseColor = _playerLocked ? new Color(1f, 0.5f, 0.45f, 1f) : Color.white;
                float ox = anchorX * main;
                float oy = anchorY * main;
                float planeSize = 15f * s;
                float groundSize = 6.5f * s;
                float missileLength = 12f * s;
                float missileWidth = Mathf.Max(1.4f, 2f * s);

                for (int i = 0; i < _mapIcons.Count && usedIcons < _iconPool.Length; i++)
                {
                    MapIconData d = _mapIcons[i];
                    float dx = d.Local.x - _localPos.x;
                    float dz = d.Local.z - _localPos.z;
                    float r = dx * cosH - dz * sinH;
                    float f = dx * sinH + dz * cosH;
                    float cx = ox + r * k;
                    float cy = oy + f * k;
                    float size = d.Ground ? groundSize : planeSize;
                    if (cx < -size || cx > main + size || cy < -size || cy > main + size)
                        continue;
                    RawImage img = _iconPool[usedIcons];
                    RectTransform rt = _iconPoolRt[usedIcons];
                    usedIcons++;
                    if (img == null || rt == null)
                        continue;
                    if (!img.gameObject.activeSelf)
                        img.gameObject.SetActive(true);
                    img.texture = d.Ground ? _white : _paperPlane;
                    Color c = baseColor;
                    c.a = d.Selected ? blinkAlpha : 1f;
                    img.color = c;
                    rt.anchoredPosition = new Vector2(cx, cy);
                    rt.sizeDelta = new Vector2(size, size);
                    rt.localRotation = d.Ground ? Quaternion.identity
                        : Quaternion.Euler(0f, 0f, _headingDeg - d.HeadingDeg);
                }

                for (int i = 0; i < _mapMissileData.Count && usedMissiles < _missilePool.Length; i++)
                {
                    MapMissileData m = _mapMissileData[i];
                    float dx = m.Local.x - _localPos.x;
                    float dz = m.Local.z - _localPos.z;
                    float r = dx * cosH - dz * sinH;
                    float f = dx * sinH + dz * cosH;
                    float cx = ox + r * k;
                    float cy = oy + f * k;
                    if (cx < -missileLength || cx > main + missileLength ||
                        cy < -missileLength || cy > main + missileLength)
                        continue;
                    RawImage img = _missilePool[usedMissiles];
                    RectTransform rt = _missilePoolRt[usedMissiles];
                    usedMissiles++;
                    if (img == null || rt == null)
                        continue;
                    if (!img.gameObject.activeSelf)
                        img.gameObject.SetActive(true);
                    Color c = baseColor;
                    c.a = 0.92f;
                    img.color = c;
                    rt.anchoredPosition = new Vector2(cx, cy);
                    rt.sizeDelta = new Vector2(missileWidth, missileLength);
                    float heading = Mathf.Atan2(m.Dir.x, m.Dir.z) * Mathf.Rad2Deg;
                    rt.localRotation = Quaternion.Euler(0f, 0f, _headingDeg - heading);
                }
            }
            catch { }

            for (int i = usedIcons; _iconPool != null && i < _iconPool.Length; i++)
            {
                RawImage img = _iconPool[i];
                if (img != null && img.gameObject.activeSelf)
                    img.gameObject.SetActive(false);
            }
            for (int i = usedMissiles; _missilePool != null && i < _missilePool.Length; i++)
            {
                RawImage img = _missilePool[i];
                if (img != null && img.gameObject.activeSelf)
                    img.gameObject.SetActive(false);
            }
        }

        private static void SetRect(RectTransform rt, Vector2 pos, Vector2 size)
        {
            if (rt == null)
                return;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
        }

        private static bool CenterXAt(float z, out float x)
        {
            x = 0f;
            float[][] c = Ac5TunnelMapData.Centerline;
            int n = c != null ? c.Length : 0;
            if (n == 0)
                return false;
            if (z <= c[0][0])
            {
                if (z < c[0][0] - 1f)
                    return false;
                x = c[0][1];
                return true;
            }
            if (z >= c[n - 1][0])
            {
                if (z > c[n - 1][0] + 1f)
                    return false;
                x = c[n - 1][1];
                return true;
            }
            int lo = 0, hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (c[mid][0] <= z)
                    lo = mid;
                else
                    hi = mid;
            }
            float z0 = c[lo][0], z1 = c[hi][0];
            float t = z1 > z0 ? (z - z0) / (z1 - z0) : 0f;
            x = Mathf.Lerp(c[lo][1], c[hi][1], t);
            return true;
        }

        private static bool HeadingAt(float z, float dir, out float angle)
        {
            angle = 0f;
            float xa, xb;
            float d = 80f * dir;
            if (!CenterXAt(z, out xa) || !CenterXAt(z + d, out xb))
                return false;
            angle = Mathf.Atan2(xb - xa, d) * Mathf.Rad2Deg;
            return true;
        }

        private string BuildTurnHint()
        {
            float dir = _travelDir;
            float h0;
            if (!HeadingAt(_localPos.z, dir, out h0))
                return string.Empty;
            float maxAbs = 0f;
            float maxDeg = 0f;
            float maxDist = 0f;
            int steps = (int)(AheadMeters / 20f);
            for (int i = 1; i <= steps; i++)
            {
                float dist = i * 20f;
                float z = _localPos.z + dir * dist;
                float hi;
                if (!HeadingAt(z, dir, out hi))
                    break;
                float delta = Mathf.DeltaAngle(h0, hi);
                float a = Mathf.Abs(delta);
                if (a > maxAbs)
                {
                    maxAbs = a;
                    maxDeg = delta;
                    maxDist = dist;
                }
            }
            if (maxAbs < 3f)
                return "前方直行";
            return "前方 " + (maxDist / 1000f).ToString("0.0") + "km " +
                (maxDeg > 0f ? "右转 " : "左转 ") + Mathf.RoundToInt(maxAbs) + "°";
        }

        private static void EnsureTextures()
        {
            if (_white == null)
            {
                _white = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _white.SetPixel(0, 0, Color.white);
                _white.Apply();
                _white.hideFlags = HideFlags.HideAndDontSave;
            }
            if (_arrow == null)
            {
                _arrow = new Texture2D(16, 16, TextureFormat.RGBA32, false);
                Color[] px = new Color[16 * 16];
                for (int i = 0; i < px.Length; i++)
                    px[i] = new Color(1f, 1f, 1f, 0f);
                for (int y = 0; y < 16; y++)
                {
                    for (int x = 0; x < 16; x++)
                    {
                        float fx = x + 0.5f;
                        // Texture y=0 is the bottom row: draw the apex at the
                        // top so GUI.DrawTexture shows an upward arrow.
                        float fy = y + 0.5f;
                        bool fill = false;
                        if (fy >= 4.0f && fy <= 14.5f)
                        {
                            float half = (14.5f - fy) * 0.55f + 1.0f;
                            if (Mathf.Abs(fx - 8f) <= half)
                                fill = true;
                        }
                        else if (fy >= 1.0f && fy < 4.0f)
                        {
                            if (Mathf.Abs(fx - 8f) <= 2.0f)
                                fill = true;
                        }
                        if (fill)
                            px[y * 16 + x] = Color.white;
                    }
                }
                _arrow.SetPixels(px);
                _arrow.Apply();
                _arrow.hideFlags = HideFlags.HideAndDontSave;
            }
            if (_paperPlane == null)
            {
                // White paper-plane / dart icon, pointing up. Two filled
                // triangles with a V notch at the tail, 4x4 supersampled for
                // smooth edges at minimap size.
                const int size = 32;
                Color[] px = new Color[size * size];
                for (int i = 0; i < px.Length; i++)
                    px[i] = new Color(1f, 1f, 1f, 0f);
                Vector2 nose = new Vector2(16f, 29f);
                Vector2 leftTip = new Vector2(3.5f, 3.5f);
                Vector2 notch = new Vector2(16f, 11.5f);
                Vector2 rightTip = new Vector2(28.5f, 3.5f);
                const int ss = 4;
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        int hits = 0;
                        for (int sy = 0; sy < ss; sy++)
                        {
                            for (int sx = 0; sx < ss; sx++)
                            {
                                Vector2 p = new Vector2(x + (sx + 0.5f) / ss, y + (sy + 0.5f) / ss);
                                if (PointInTriangle(p, nose, leftTip, notch) ||
                                    PointInTriangle(p, nose, rightTip, notch))
                                    hits++;
                            }
                        }
                        if (hits > 0)
                        {
                            float alpha = hits / (float)(ss * ss);
                            px[y * size + x] = new Color(1f, 1f, 1f, alpha);
                        }
                    }
                }
                Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
                tex.SetPixels(px);
                tex.Apply();
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                tex.hideFlags = HideFlags.HideAndDontSave;
                _paperPlane = tex;
            }
        }

        private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);
            float d2 = (p.x - c.x) * (b.y - c.y) - (b.x - c.x) * (p.y - c.y);
            float d3 = (p.x - a.x) * (c.y - a.y) - (c.x - a.x) * (p.y - a.y);
            bool hasNeg = d1 < 0f || d2 < 0f || d3 < 0f;
            bool hasPos = d1 > 0f || d2 > 0f || d3 > 0f;
            return !(hasNeg && hasPos);
        }

        private static void EnsureMapTexture()
        {
            if (_mapTried)
                return;
            _mapTried = true;
            try
            {
                // 0.13.26: the minimap image is part of the resource package.
                byte[] bytes = File.ReadAllBytes(
                    Ac5TunnelPlugin.ResourcePath(MapResourceFile));
                // 0.13.31: mipmaps for the GPU raw-image downscale.
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                if (!tex.LoadImage(bytes, false))
                    return;
                try { tex.Apply(true, false); } catch { }
                tex.filterMode = FilterMode.Bilinear;
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.hideFlags = HideFlags.HideAndDontSave;
                _map = tex;
                _mapPixelW = tex.width;
                _mapPixelH = tex.height;
                _mapPixels = tex.GetPixels32();
            }
            catch { }
        }

        // Render the heading-up local view (ahead 2500 m / behind 600 m) into
        // a small texture on the CPU: each view pixel is inverse-rotated into
        // the north-up map texture. This completely avoids IMGUI group/matrix
        // clipping problems (the old GUI.BeginGroup + RotateAroundPivot draw
        // could leak outside the panel and show only part of the map).
        private void RenderViewTexture()
        {
            try
            {
                float __t0 = Time.realtimeSinceStartup;
                if (_mapPixels == null || _mapPixelW <= 0 || _mapPixelH <= 0)
                    return;
                if (_viewTex == null)
                {
                    _viewTex = new Texture2D(ViewWidth, ViewHeight, TextureFormat.RGBA32, false);
                    _viewTex.filterMode = FilterMode.Bilinear;
                    _viewTex.wrapMode = TextureWrapMode.Clamp;
                    _viewTex.hideFlags = HideFlags.HideAndDontSave;
                }
                if (_viewPixels == null || _viewPixels.Length != ViewWidth * ViewHeight)
                    _viewPixels = new Color32[ViewWidth * ViewHeight];

                float hRad = _headingDeg * Mathf.Deg2Rad;
                float cs = Mathf.Cos(hRad);
                float sn = Mathf.Sin(hRad);
                float scale = ViewHeight / (AheadMeters + BehindMeters); // view px per metre
                float pivotX = ViewWidth * 0.5f;
                // Row index measured from the BOTTOM of the texture, so the
                // behind distance is the part below the player: 600 m of the
                // 3100 m view (~19%), leaving ~81% of the height for the road
                // ahead (2500 m). (The OnGUI arrow uses top-down coordinates
                // and therefore Ahead/(Ahead+Behind) instead.)
                float pivotY = ViewHeight * (BehindMeters / (AheadMeters + BehindMeters));
                float rangeX = Ac5TunnelMapData.MaxX - Ac5TunnelMapData.MinX;
                float rangeZ = Ac5TunnelMapData.MaxZ - Ac5TunnelMapData.MinZ;
                float invScale = 1f / scale;
                float srcXPerMeter = (_mapPixelW - 1) / rangeX;
                float srcYPerMeter = (_mapPixelH - 1) / rangeZ;
                float localX = _localPos.x;
                float localZ = _localPos.z;
                Color32 clear = new Color32(0, 0, 0, 0);
                int srcW = _mapPixelW;
                int srcH = _mapPixelH;

                for (int j = 0; j < ViewHeight; j++)
                {
                    // Texture row 0 is the BOTTOM of the texture (Unity's
                    // pixel origin), so larger j is further up on screen and
                    // therefore further ahead of the player.
                    float sy = j + 0.5f - pivotY;
                    int rowBase = j * ViewWidth;
                    for (int i = 0; i < ViewWidth; i++)
                    {
                        float sx = i + 0.5f - pivotX;
                        // View +x is the player's right, view +y is the
                        // player's forward (heading _headingDeg from +z).
                        float worldX = localX + (cs * sx + sn * sy) * invScale;
                        float worldZ = localZ + (-sn * sx + cs * sy) * invScale;
                        float u = (worldX - Ac5TunnelMapData.MinX) * srcXPerMeter;
                        // _mapPixels row 0 is the map bottom (south = MinZ).
                        float v = (worldZ - Ac5TunnelMapData.MinZ) * srcYPerMeter;
                        if (u < 0f || v < 0f || u >= srcW - 1 || v >= srcH - 1)
                        {
                            _viewPixels[rowBase + i] = clear;
                            continue;
                        }
                        int x0 = (int)u;
                        int y0 = (int)v;
                        float tx = u - x0;
                        float ty = v - y0;
                        int p00 = y0 * srcW + x0;
                        Color32 c00 = _mapPixels[p00];
                        Color32 c10 = _mapPixels[p00 + 1];
                        Color32 c01 = _mapPixels[p00 + srcW];
                        Color32 c11 = _mapPixels[p00 + srcW + 1];
                        float w00 = (1f - tx) * (1f - ty);
                        float w10 = tx * (1f - ty);
                        float w01 = (1f - tx) * ty;
                        float w11 = tx * ty;
                        Color32 oc = new Color32();
                        oc.r = (byte)(c00.r * w00 + c10.r * w10 + c01.r * w01 + c11.r * w11);
                        oc.g = (byte)(c00.g * w00 + c10.g * w10 + c01.g * w01 + c11.g * w11);
                        oc.b = (byte)(c00.b * w00 + c10.b * w10 + c01.b * w01 + c11.b * w11);
                        oc.a = (byte)(c00.a * w00 + c10.a * w10 + c01.a * w01 + c11.a * w11);
                        _viewPixels[rowBase + i] = oc;
                    }
                }
                _viewTex.SetPixels32(_viewPixels);
                _viewTex.Apply(false);
                _viewMsSum += (Time.realtimeSinceStartup - __t0) * 1000f;
                _viewCalls++;
            }
            catch { }
        }

        private static void EnsureStyles()
        {
            if (_hintStyle == null)
            {
                _hintStyle = new GUIStyle(GUI.skin.label);
                _hintStyle.alignment = TextAnchor.MiddleLeft;
                _hintStyle.fontStyle = FontStyle.Normal;
                _hintStyle.wordWrap = false;
                _hintStyle.normal.textColor = new Color(0.62f, 1f, 0.72f, 1f);
            }
        }

        private static void Fill(Rect r, Color c)
        {
            GUI.color = c;
            GUI.DrawTexture(r, _white);
        }

        // Fallback when the embedded map texture is missing: the old simple
        // straight corridor band.
        private static void DrawFallback(float x, float y, float w, float h, float a, Color green)
        {
            float bl = x + w * 0.30f;
            float br = x + w * 0.70f;
            Fill(new Rect(bl, y, br - bl, h), new Color(green.r, green.g, green.b, 0.12f * a));
            float lw = 1.5f;
            Fill(new Rect(bl - lw * 0.5f, y, lw, h), new Color(green.r, green.g, green.b, 0.55f * a));
            Fill(new Rect(br - lw * 0.5f, y, lw, h), new Color(green.r, green.g, green.b, 0.55f * a));
        }

        private void OnGUI()
        {
            if (_alpha <= 0.001f)
                return;
            if (_useGpu)
                return;
            if (Event.current == null || Event.current.type != EventType.Repaint)
                return;
            Matrix4x4 oldMatrix = GUI.matrix;
            Color oldColor = GUI.color;
            try
            {
                EnsureTextures();
                EnsureMapTexture();
                EnsureStyles();
                float s = Mathf.Clamp(Screen.height / 1080f, 0.8f, 2.2f);
                // 0.13.27: square minimap (was 150x280 portrait).
                // 0.13.28: user wants it back at the BOTTOM-LEFT, just raised
                // enough to clear the two fire buttons (BottomMargin).
                float panelSize = Ac5Params.F("Minimap", "PanelSize", 280f) * s;
                float margin = Ac5Params.F("Minimap", "PanelMargin", 18f) * s;
                float bottomMargin = Ac5Params.F("Minimap", "BottomMargin", 120f) * s;
                float x = margin;
                float y = Screen.height - panelSize - bottomMargin;
                float a = _alpha;
                Color green = new Color(0.42f, 1f, 0.55f, 1f);

                Fill(new Rect(x, y, panelSize, panelSize), new Color(0.01f, 0.05f, 0.02f, 0.62f * a));

                float pad = Ac5Params.F("Minimap", "PanelPad", 8f) * s;
                float hintH = Ac5Params.F("Minimap", "HintHeight", 20f) * s;
                float mainX = x + pad;
                float mainY = y + pad;
                float mainW = panelSize - pad * 2f;
                float mainH = panelSize - pad * 2f;

                // Heading-up local view is pre-rendered on the CPU into
                // _viewTex (see RenderViewTexture), so here it is just a plain
                // DrawTexture: no IMGUI groups, rotation or clipping needed.
                // The player sits at the fixed pivot with forward up.
                float pivotX = mainW * 0.5f;
                float pivotY = mainH * (AheadMeters / (AheadMeters + BehindMeters));

                if (_map != null && _viewTex != null)
                {
                    GUI.color = new Color(1f, 1f, 1f, a);
                    GUI.DrawTexture(new Rect(mainX, mainY, mainW, mainH), _viewTex);
                }
                else
                {
                    DrawFallback(mainX, mainY, mainW, mainH, a, green);
                }
                if (_map != null && _hasPos)
                {
                    // small north compass arrow (rotates with the map)
                    float cpx = mainX + mainW - 11f * s;
                    float cpy = mainY + 12f * s;
                    float csize = 10f * s;
                    GUI.matrix = oldMatrix;
                    GUIUtility.RotateAroundPivot(-_headingDeg, new Vector2(cpx, cpy));
                    GUI.color = new Color(0.62f, 1f, 0.72f, 0.9f * a);
                    GUI.DrawTexture(new Rect(cpx - csize * 0.5f, cpy - csize * 0.5f, csize, csize), _arrow);
                    GUI.matrix = oldMatrix;
                }

                if (_hasPos)
                {
                    // fixed player arrow pointing up (heading-up map)
                    float px = mainX + pivotX;
                    float py = mainY + pivotY;
                    float size = 13f * s;
                    GUI.matrix = oldMatrix;
                    GUI.color = new Color(0.75f, 1f, 0.8f, a);
                    GUI.DrawTexture(new Rect(px - size * 0.5f, py - size * 0.5f, size, size), _arrow);
                    GUI.matrix = oldMatrix;
                }

                float bt = 2f * s;
                Color bc = new Color(green.r, green.g, green.b, 0.95f * a);
                Fill(new Rect(x, y, panelSize, bt), bc);
                Fill(new Rect(x, y + panelSize - bt, panelSize, bt), bc);
                Fill(new Rect(x, y, bt, panelSize), bc);
                Fill(new Rect(x + panelSize - bt, y, bt, panelSize), bc);

                if (!string.IsNullOrEmpty(_turnText))
                {
                    int hfs = Mathf.Max(9, Mathf.RoundToInt(Ac5Params.F("Minimap", "HintFontSize", 10f) * s));
                    if (_hintFontSize != hfs)
                    {
                        _hintFontSize = hfs;
                        _hintStyle.fontSize = hfs;
                    }
                    GUI.color = new Color(1f, 1f, 1f, a);
                    GUI.Label(new Rect(mainX, y + panelSize - pad - hintH, mainW, hintH),
                        _turnText, _hintStyle);
                }
            }
            catch { }
            finally
            {
                GUI.matrix = oldMatrix;
                GUI.color = oldColor;
            }
        }
    }
}
