using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // 0.13.87: local-only green F-22A ghost.
    //   Mode 1: stays LeadMeters ahead of the player along the fastest
    //           completed recorded path (progress by nearest point on the
    //           recorded path + lead distance).
    //   Mode 2: real-time replay of the fastest completed record; starts when
    //           the player enters the tunnel and restarts on every entry.
    // Visual only: no collider, no scripts on the ghost; nothing is written.
    internal sealed class Ac5Ghost : MonoBehaviour
    {
        private struct Sample
        {
            public float T;
            public Vector3 P;
            public Quaternion Q;
            public float Dist;
        }

        private sealed class TrackData
        {
            public Sample[] Samples;
            public float Duration;
            public float TotalDistance;
            public string Path;
        }

        private sealed class VortexTrail
        {
            public LineRenderer Line;
            public Vector3 TipLocal;
            public List<Vector3> Points = new List<Vector3>(128);
            public List<float> Times = new List<float>(128);
        }

        private Mesh _mesh;
        private TunnelEnemyPlane _plane;
        private Material _material;
        private Texture2D _ghostTex;
        private GameObject _ghostGo;
        private MeshRenderer _renderer;
        private TrackData _track;
        private float _alpha;
        private bool _wasInside;
        private float _entryTime;
        private int _lastMode = -1;
        private string _lastTrackLog = string.Empty;
        private Vector3 _lastPos;
        private Quaternion _lastRot = Quaternion.identity;
        private bool _hasLastPos;
        private Material _vortexMat;
        private VortexTrail _vortexLeft;
        private VortexTrail _vortexRight;
        private bool _vortexBuilt;
        private float _vortexSeconds = 0.7f;
        private float _vortexWidth = 0.6f;

        internal void Setup(Mesh mesh, TunnelEnemyPlane plane)
        {
            _mesh = mesh;
            _plane = plane;
            BuildGhost();
        }

        private void BuildGhost()
        {
            if (_ghostGo != null || _mesh == null)
                return;
            try
            {
                Shader sh = Shader.Find("Sprites/Default");
                if (sh == null)
                    sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
                if (sh == null)
                    sh = Shader.Find("Unlit/Transparent");
                if (sh == null)
                    sh = Shader.Find("Unlit/Texture");
                if (sh == null)
                {
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] ghost: no transparent shader found");
                    return;
                }
                _material = new Material(sh);
                _material.name = "AC5 Ghost Green F-22A";
                _ghostTex = CreateGhostTexture();
                _material.mainTexture = _ghostTex;
                if (_material.HasProperty("_BaseMap"))
                    _material.SetTexture("_BaseMap", _ghostTex);
                if (_material.HasProperty("_BaseColor"))
                    _material.SetColor("_BaseColor", Color.white);
                _material.color = new Color(1f, 1f, 1f, 0f);
                _material.renderQueue = 3000;

                _ghostGo = new GameObject("AC5 Ghost F-22A");
                _ghostGo.layer = 0;
                _ghostGo.transform.SetParent(transform, false);
                _ghostGo.transform.localPosition = Vector3.zero;
                _ghostGo.transform.localRotation = Quaternion.identity;
                _ghostGo.transform.localScale = Vector3.one;
                MeshFilter mf = _ghostGo.AddComponent<MeshFilter>();
                mf.sharedMesh = _mesh;
                _renderer = _ghostGo.AddComponent<MeshRenderer>();
                _renderer.sharedMaterial = _material;
                _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _renderer.receiveShadows = false;
                _renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                _renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                SetupVortex(sh);
                _ghostGo.SetActive(false);
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] ghost: green F-22A visual created (shader=" +
                    sh.name + ", no collider)");
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] ghost: visual creation failed: " + e.Message);
            }
        }

        private Texture2D CreateGhostTexture()
        {
            // Use the first AC7 F-22A diffuse map as a luminance source and
            // repaint it in bright green so the ghost has real F-22 panel
            // detail instead of a flat silhouette. Fall back to 1x1 green.
            try
            {
                if (_plane != null && _plane.Textures != null && _plane.Textures.Length > 0 &&
                    _plane.Textures[0] != null && _plane.Textures[0].Png != null)
                {
                    Texture2D src = new Texture2D(2, 2, TextureFormat.RGBA32, true, false);
                    if (src.LoadImage(_plane.Textures[0].Png, false))
                    {
                        Color[] px = src.GetPixels();
                        Color green = new Color(0.26f, 1.0f, 0.42f, 1f);
                        for (int i = 0; i < px.Length; i++)
                        {
                            float luma = px[i].r * 0.30f + px[i].g * 0.59f + px[i].b * 0.11f;
                            float k = 0.42f + 0.58f * Mathf.Clamp01(luma * 1.6f);
                            px[i] = new Color(green.r * k, green.g * k, green.b * k, 1f);
                        }
                        src.SetPixels(px);
                        src.Apply(true, false);
                        src.wrapMode = TextureWrapMode.Clamp;
                        src.filterMode = FilterMode.Trilinear;
                        src.anisoLevel = 4;
                        src.name = "AC5 Ghost Green F-22A";
                        return src;
                    }
                    UnityEngine.Object.Destroy(src);
                }
            }
            catch { }
            Texture2D t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            t.SetPixel(0, 0, new Color(0.30f, 1f, 0.45f, 1f));
            t.Apply();
            t.wrapMode = TextureWrapMode.Clamp;
            return t;
        }

        // 0.13.89: thin wingtip vortex trails from the main wing tips of the
        // green F-22A. The tips are found from the mesh: the widest +/-X
        // vertices (main wings are the widest part of the F-22 model).
        private void SetupVortex(Shader sh)
        {
            try
            {
                if (_mesh == null || _ghostGo == null)
                    return;
                bool enabled = Ac5TunnelPlugin.GhostVortexLines == null ||
                    Ac5TunnelPlugin.GhostVortexLines.Value;
                if (!enabled)
                    return;
                Vector3[] verts = _mesh.vertices;
                if (verts == null || verts.Length == 0)
                    return;
                float maxAbs = 0f;
                for (int i = 0; i < verts.Length; i++)
                {
                    float ax = Mathf.Abs(verts[i].x);
                    if (ax > maxAbs)
                        maxAbs = ax;
                }
                if (maxAbs < 0.001f)
                    return;
                float threshold = maxAbs * 0.97f;
                Vector3 sumL = Vector3.zero, sumR = Vector3.zero;
                int nL = 0, nR = 0;
                for (int i = 0; i < verts.Length; i++)
                {
                    if (verts[i].x >= threshold)
                    {
                        sumR += verts[i];
                        nR++;
                    }
                    else if (verts[i].x <= -threshold)
                    {
                        sumL += verts[i];
                        nL++;
                    }
                }
                Vector3 tipL, tipR;
                if (nL > 0 && nR > 0)
                {
                    tipL = sumL / nL;
                    tipR = sumR / nR;
                }
                else
                {
                    Bounds b = _mesh.bounds;
                    tipL = new Vector3(-b.extents.x * 0.98f, b.center.y, b.center.z);
                    tipR = new Vector3(b.extents.x * 0.98f, b.center.y, b.center.z);
                }
                _vortexMat = new Material(sh);
                _vortexMat.name = "AC5 Ghost Wingtip Vortex";
                _vortexMat.mainTexture = Texture2D.whiteTexture;
                _vortexMat.color = new Color(0.82f, 1f, 0.88f, 0f);
                if (_vortexMat.HasProperty("_BaseColor"))
                    _vortexMat.SetColor("_BaseColor", new Color(0.82f, 1f, 0.88f, 0f));
                _vortexMat.renderQueue = 3000;
                _vortexSeconds = Ac5TunnelPlugin.GhostVortexSeconds != null
                    ? Mathf.Clamp(Ac5TunnelPlugin.GhostVortexSeconds.Value, 0.1f, 5f) : 0.7f;
                _vortexWidth = Ac5TunnelPlugin.GhostVortexWidth != null
                    ? Mathf.Clamp(Ac5TunnelPlugin.GhostVortexWidth.Value, 0.05f, 3f) : 0.6f;
                _vortexLeft = CreateVortexTrail("Vortex L", tipL);
                _vortexRight = CreateVortexTrail("Vortex R", tipR);
                _vortexBuilt = _vortexLeft != null && _vortexRight != null;
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] ghost: wingtip vortices L=" +
                    tipL.ToString("F2") + " R=" + tipR.ToString("F2") +
                    " (verts=" + verts.Length + ")");
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] ghost: vortex setup failed: " + e.Message);
            }
        }

        // 0.13.91: arena-local LineRenderer trail (not a world-space
        // TrailRenderer). Points are kept in the tunnel root's local space so
        // a floating-origin shift moves the whole vortex with the arena; the
        // head is recomputed every LateUpdate at the render-time wingtip.
        private VortexTrail CreateVortexTrail(string name, Vector3 tipLocal)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            LineRenderer line = go.AddComponent<LineRenderer>();
            line.sharedMaterial = _vortexMat;
            line.useWorldSpace = false;
            line.alignment = LineAlignment.View;
            line.textureMode = LineTextureMode.Stretch;
            line.widthMultiplier = _vortexWidth;
            line.widthCurve = new AnimationCurve(
                new Keyframe(0f, 0.10f), new Keyframe(0.55f, 0.6f), new Keyframe(1f, 1f));
            line.numCapVertices = 2;
            line.numCornerVertices = 2;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            line.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            line.positionCount = 0;
            line.enabled = false;
            Gradient g = new Gradient();
            g.SetKeys(
                new GradientColorKey[]
                {
                    new GradientColorKey(Color.white, 0f),
                    new GradientColorKey(Color.white, 1f)
                },
                new GradientAlphaKey[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(0.35f, 0.35f),
                    new GradientAlphaKey(0.75f, 0.75f),
                    new GradientAlphaKey(0.80f, 1f)
                });
            line.colorGradient = g;
            VortexTrail t = new VortexTrail();
            t.Line = line;
            t.TipLocal = tipLocal;
            return t;
        }

        private void ClearVortex()
        {
            ClearVortexTrail(_vortexLeft);
            ClearVortexTrail(_vortexRight);
        }

        private static void ClearVortexTrail(VortexTrail t)
        {
            if (t == null)
                return;
            t.Points.Clear();
            t.Times.Clear();
            if (t.Line != null)
            {
                t.Line.positionCount = 0;
                t.Line.enabled = false;
            }
        }

        private void UpdateVortexTrails(float now)
        {
            if (!_vortexBuilt || _ghostGo == null)
                return;
            Vector3 localPos = _ghostGo.transform.localPosition;
            Quaternion localRot = _ghostGo.transform.localRotation;
            UpdateVortexTrail(_vortexLeft, localPos, localRot, now);
            UpdateVortexTrail(_vortexRight, localPos, localRot, now);
        }

        private void UpdateVortexTrail(VortexTrail t, Vector3 ghostPos, Quaternion ghostRot, float now)
        {
            if (t == null || t.Line == null)
                return;
            Vector3 tip = ghostPos + ghostRot * t.TipLocal;
            if (t.Points.Count > 0)
            {
                Vector3 prev = t.Points[t.Points.Count - 1];
                if ((tip - prev).sqrMagnitude > 400f * 400f)
                {
                    t.Points.Clear();
                    t.Times.Clear();
                }
            }
            t.Points.Add(tip);
            t.Times.Add(now);
            int cut = 0;
            while (cut < t.Times.Count && now - t.Times[cut] > _vortexSeconds)
                cut++;
            if (cut > 0)
            {
                t.Points.RemoveRange(0, cut);
                t.Times.RemoveRange(0, cut);
            }
            int maxPoints = 256;
            if (t.Points.Count > maxPoints)
            {
                int remove = t.Points.Count - maxPoints;
                t.Points.RemoveRange(0, remove);
                t.Times.RemoveRange(0, remove);
            }
            if (t.Points.Count < 2)
            {
                t.Line.positionCount = 0;
                t.Line.enabled = false;
                return;
            }
            t.Line.positionCount = t.Points.Count;
            t.Line.SetPositions(t.Points.ToArray());
            if (!t.Line.enabled)
                t.Line.enabled = true;
        }

        private void LateUpdate()
        {
            if (_ghostGo == null)
                return;
            try
            {
                int mode = Ac5TunnelPlugin.GhostMode != null
                    ? Mathf.Clamp(Ac5TunnelPlugin.GhostMode.Value, 0, 2) : 2;
                if (mode != _lastMode)
                {
                    _lastMode = mode;
                    _track = null;
                    _wasInside = false;
                    _alpha = 0f;
                    _hasLastPos = false;
                    ClearVortex();
                }
                FlightSceneScript scene = FlightSceneScript.Instance;
                FlightScenePlayer player = scene != null ? scene.LocalPlayer : null;
                AircraftScript ac = player != null ? player.Aircraft : null;
                bool inside = false;
                try
                {
                    inside = ac != null && Ac5EnvironmentFix.InsideTunnel(scene);
                }
                catch { }
                bool want = inside && ac != null && mode != 0;
                if (want && !_wasInside)
                {
                    _entryTime = Time.time;
                    int direction = PlayerTunnelDirection(ac);
                    _track = FindFastestTrack(direction);
                    ClearVortex();
                }
                _wasInside = want;

                float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
                float fade = Ac5TunnelPlugin.GhostFadeSeconds != null
                    ? Mathf.Max(0.01f, Ac5TunnelPlugin.GhostFadeSeconds.Value) : 0.6f;
                float targetAlpha = 0f;
                bool hasPos = false;
                Vector3 pos = Vector3.zero;
                Quaternion rot = Quaternion.identity;

                if (want && _track != null && _track.Samples != null && _track.Samples.Length > 0)
                {
                    if (mode == 1)
                    {
                        Vector3 playerLocal;
                        try
                        {
                            // 0.13.90: physics positions update at fixed ticks;
                            // extrapolate the visible player position to the
                            // current render time so the lead ghost does not
                            // step at the 50 Hz physics rate on 100+ FPS
                            // rendering.
                            float renderDt = Mathf.Clamp(Time.time - Time.fixedTime, 0f, Time.fixedDeltaTime);
                            Vector3 worldPos = ac.Position + ac.Velocity * renderDt;
                            Vector3 absolutePos = Utility.ConvertFloatingOriginToAbsolutePosition(worldPos);
                            playerLocal = Ac5TunnelPlugin.ArenaLocalPoint(absolutePos);
                        }
                        catch
                        {
                            playerLocal = Ac5TunnelPlugin.ArenaLocalPoint(player.GlobalPosition);
                        }
                        float lead = Ac5TunnelPlugin.GhostLeadMeters != null
                            ? Mathf.Max(0f, Ac5TunnelPlugin.GhostLeadMeters.Value) : 100f;
                        Sample s = SampleAheadOf(_track, playerLocal, lead);
                        pos = s.P;
                        rot = s.Q;
                        hasPos = true;
                        targetAlpha = 1f;
                    }
                    else
                    {
                        float elapsed = Time.time - _entryTime;
                        if (elapsed >= 0f && elapsed <= _track.Duration)
                        {
                            Sample s = SampleAtTime(_track.Samples, elapsed);
                            pos = s.P;
                            rot = s.Q;
                            hasPos = true;
                            targetAlpha = 1f;
                        }
                    }
                }
                if (hasPos)
                {
                    _lastPos = pos;
                    _lastRot = rot;
                    _hasLastPos = true;
                }
                _alpha = Mathf.MoveTowards(_alpha, targetAlpha, dt / fade);
                // Keep drawing the last pose while the alpha fades out (on
                // leaving the tunnel or after the timed ghost finishes).
                if (_alpha <= 0.001f || (!hasPos && !_hasLastPos))
                {
                    if (_ghostGo.activeSelf)
                        _ghostGo.SetActive(false);
                    ClearVortex();
                    return;
                }
                if (!_ghostGo.activeSelf)
                {
                    _ghostGo.SetActive(true);
                    ClearVortex();
                }
                _ghostGo.transform.localPosition = hasPos ? pos : _lastPos;
                _ghostGo.transform.localRotation = hasPos ? rot : _lastRot;
                if (hasPos)
                    UpdateVortexTrails(Time.time);
                float opacity = Ac5TunnelPlugin.GhostOpacity != null
                    ? Mathf.Clamp01(Ac5TunnelPlugin.GhostOpacity.Value) : 0.55f;
                Color c = new Color(1f, 1f, 1f, _alpha * opacity);
                if (_material != null)
                {
                    if (_material.HasProperty("_Color"))
                        _material.SetColor("_Color", c);
                    if (_material.HasProperty("_BaseColor"))
                        _material.SetColor("_BaseColor", c);
                }
                if (_vortexMat != null)
                {
                    Color vc = new Color(0.82f, 1f, 0.88f, _alpha * opacity * 0.9f);
                    if (_vortexMat.HasProperty("_Color"))
                        _vortexMat.SetColor("_Color", vc);
                    if (_vortexMat.HasProperty("_BaseColor"))
                        _vortexMat.SetColor("_BaseColor", vc);
                    _vortexMat.color = vc;
                }
            }
            catch { }
        }

        private static int PlayerTunnelDirection(AircraftScript ac)
        {
            try
            {
                Transform tr = ac.MainCockpit != null ? ac.MainCockpit.transform : ac.transform;
                Quaternion localRot = Ac5TunnelPlugin.ArenaLocalRotation(tr.rotation);
                Vector3 f = localRot * Vector3.forward;
                if (Mathf.Abs(f.z) >= 0.05f)
                    return f.z >= 0f ? 1 : -1;
                Vector3 v = Ac5TunnelPlugin.ArenaLocalRotation(Quaternion.identity) * ac.Velocity;
                if (Mathf.Abs(v.z) >= 0.05f)
                    return v.z >= 0f ? 1 : -1;
            }
            catch { }
            return -1;
        }

        private static string DirectionName(int direction)
        {
            return direction >= 0 ? "northbound" : "southbound";
        }

        private TrackData FindFastestTrack(int direction)
        {
            try
            {
                string tracksDir = Path.Combine(Ac5TunnelPlugin.PluginDirectory, "tracks");
                if (!Directory.Exists(tracksDir))
                {
                    LogTrack("no tracks directory yet");
                    return null;
                }
                string[] files = Directory.GetFiles(tracksDir, "*.csv");
                TrackData best = null;
                for (int i = 0; i < files.Length; i++)
                {
                    TrackData d = LoadTrack(files[i]);
                    if (d == null || d.Samples == null || d.Samples.Length < 2)
                        continue;
                    float z0 = d.Samples[0].P.z;
                    float z1 = d.Samples[d.Samples.Length - 1].P.z;
                    bool complete = (z0 >= 22000f && z1 <= -49500f) ||
                        (z0 <= -49500f && z1 >= 22000f);
                    if (!complete)
                        continue;
                    int trackDirection = z1 >= z0 ? 1 : -1;
                    if (trackDirection != direction)
                        continue;
                    if (best == null || d.Duration < best.Duration)
                        best = d;
                }
                if (best == null)
                {
                    LogTrack("no completed " + DirectionName(direction) + " track found");
                    return null;
                }
                LogTrack("fastest complete " + DirectionName(direction) + " " +
                    Path.GetFileName(best.Path) +
                    " duration=" + best.Duration.ToString("F2", CultureInfo.InvariantCulture) +
                    "s samples=" + best.Samples.Length);
                return best;
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] ghost: loading tracks failed: " + e.Message);
                return null;
            }
        }

        private void LogTrack(string message)
        {
            if (message == _lastTrackLog)
                return;
            _lastTrackLog = message;
            Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] ghost: " + message);
        }

        private TrackData LoadTrack(string path)
        {
            try
            {
                List<Sample> list = new List<Sample>(4096);
                using (StreamReader reader = new StreamReader(path))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.Length == 0 || line[0] == '#')
                            continue;
                        if (line.StartsWith("time,", StringComparison.Ordinal))
                            continue;
                        string[] parts = line.Split(',');
                        if (parts.Length < 8)
                            continue;
                        float t, x, y, z, qx, qy, qz, qw;
                        if (!float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out t)) continue;
                        if (!float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out x)) continue;
                        if (!float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out y)) continue;
                        if (!float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out z)) continue;
                        if (!float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out qx)) continue;
                        if (!float.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out qy)) continue;
                        if (!float.TryParse(parts[6], NumberStyles.Float, CultureInfo.InvariantCulture, out qz)) continue;
                        if (!float.TryParse(parts[7], NumberStyles.Float, CultureInfo.InvariantCulture, out qw)) continue;
                        Sample s = new Sample();
                        s.T = t;
                        s.P = new Vector3(x, y, z);
                        s.Q = new Quaternion(qx, qy, qz, qw);
                        list.Add(s);
                    }
                }
                if (list.Count < 2)
                    return null;
                SmoothTrack(list);
                float dist = 0f;
                for (int i = 0; i < list.Count; i++)
                {
                    if (i > 0)
                        dist += Vector3.Distance(list[i].P, list[i - 1].P);
                    Sample s = list[i];
                    s.Dist = dist;
                    list[i] = s;
                }
                TrackData d = new TrackData();
                d.Samples = list.ToArray();
                d.Duration = d.Samples[d.Samples.Length - 1].T;
                d.TotalDistance = dist;
                d.Path = path;
                return d;
            }
            catch
            {
                return null;
            }
        }

        private static Sample SampleAheadOf(TrackData track, Vector3 playerLocal, float leadMeters)
        {
            Sample[] s = track.Samples;
            float bestSq = float.MaxValue;
            float bestDist = 0f;
            for (int i = 0; i < s.Length - 1; i++)
            {
                float ax = s[i].P.x;
                float az = s[i].P.z;
                float vx = s[i + 1].P.x - ax;
                float vz = s[i + 1].P.z - az;
                float wx = playerLocal.x - ax;
                float wz = playerLocal.z - az;
                float len2 = vx * vx + vz * vz;
                float t = len2 > 0.000001f ? Mathf.Clamp01((wx * vx + wz * vz) / len2) : 0f;
                float px = ax + vx * t;
                float pz = az + vz * t;
                float dx = px - playerLocal.x;
                float dz = pz - playerLocal.z;
                float sq = dx * dx + dz * dz;
                if (sq < bestSq)
                {
                    bestSq = sq;
                    // Continuous arc-length progress: project onto the
                    // segment instead of jumping to the nearest sample. This
                    // removes the 20/40 Hz stepping of mode 1.
                    bestDist = s[i].Dist + (s[i + 1].Dist - s[i].Dist) * t;
                }
            }
            float targetDist = bestDist + leadMeters;
            if (targetDist > track.TotalDistance)
                targetDist = track.TotalDistance;
            return SampleAtDistance(s, targetDist);
        }

        private static Sample SampleAtDistance(Sample[] s, float dist)
        {
            int last = s.Length - 1;
            if (dist <= s[0].Dist)
                return s[0];
            if (dist >= s[last].Dist)
                return s[last];
            int lo = 0, hi = last;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (s[mid].Dist <= dist)
                    lo = mid;
                else
                    hi = mid;
            }
            float span = s[hi].Dist - s[lo].Dist;
            float u = span > 0.0001f ? (dist - s[lo].Dist) / span : 0f;
            Sample r = s[lo];
            r.T = Mathf.Lerp(s[lo].T, s[hi].T, u);
            r.P = HermitePosition(s, lo, hi, u, false);
            r.Q = Quaternion.Slerp(s[lo].Q, s[hi].Q, u);
            r.Dist = dist;
            return r;
        }

        private static Sample SampleAtTime(Sample[] s, float t)
        {
            int last = s.Length - 1;
            if (t <= s[0].T)
                return s[0];
            if (t >= s[last].T)
                return s[last];
            int lo = 0, hi = last;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (s[mid].T <= t)
                    lo = mid;
                else
                    hi = mid;
            }
            float span = s[hi].T - s[lo].T;
            float u = span > 0.0001f ? (t - s[lo].T) / span : 0f;
            Sample r = s[lo];
            r.T = t;
            r.P = HermitePosition(s, lo, hi, u, true);
            r.Q = Quaternion.Slerp(s[lo].Q, s[hi].Q, u);
            return r;
        }

        // Two passes of a 9-tap Gaussian kernel remove the high-frequency
        // cockpit/position jitter in the old recordings without changing the
        // timing. Positions use a plain weighted average; quaternions are
        // sign-aligned, weighted and renormalised.
        private static void SmoothTrack(List<Sample> list)
        {
            int n = list.Count;
            if (n < 17)
                return;
            for (int pass = 0; pass < 2; pass++)
            {
                Sample[] src = list.ToArray();
                for (int i = 4; i < n - 4; i++)
                {
                    Sample s = list[i];
                    s.P = (src[i - 4].P + src[i - 3].P * 8f + src[i - 2].P * 28f +
                        src[i - 1].P * 56f + src[i].P * 70f + src[i + 1].P * 56f +
                        src[i + 2].P * 28f + src[i + 3].P * 8f + src[i + 4].P) / 256f;
                    Quaternion r = src[i].Q;
                    Quaternion q0 = AlignQuat(src[i - 4].Q, r);
                    Quaternion q1 = AlignQuat(src[i - 3].Q, r);
                    Quaternion q2 = AlignQuat(src[i - 2].Q, r);
                    Quaternion q3 = AlignQuat(src[i - 1].Q, r);
                    Quaternion q4 = AlignQuat(src[i + 1].Q, r);
                    Quaternion q5 = AlignQuat(src[i + 2].Q, r);
                    Quaternion q6 = AlignQuat(src[i + 3].Q, r);
                    Quaternion q7 = AlignQuat(src[i + 4].Q, r);
                    float x = q0.x + q1.x * 8f + q2.x * 28f + q3.x * 56f +
                        r.x * 70f + q4.x * 56f + q5.x * 28f + q6.x * 8f + q7.x;
                    float y = q0.y + q1.y * 8f + q2.y * 28f + q3.y * 56f +
                        r.y * 70f + q4.y * 56f + q5.y * 28f + q6.y * 8f + q7.y;
                    float z = q0.z + q1.z * 8f + q2.z * 28f + q3.z * 56f +
                        r.z * 70f + q4.z * 56f + q5.z * 28f + q6.z * 8f + q7.z;
                    float w = q0.w + q1.w * 8f + q2.w * 28f + q3.w * 56f +
                        r.w * 70f + q4.w * 56f + q5.w * 28f + q6.w * 8f + q7.w;
                    float m = Mathf.Sqrt(x * x + y * y + z * z + w * w);
                    if (m > 0.00001f)
                        s.Q = new Quaternion(x / m, y / m, z / m, w / m);
                    list[i] = s;
                }
            }
        }

        private static Quaternion AlignQuat(Quaternion q, Quaternion reference)
        {
            if (Quaternion.Dot(q, reference) < 0f)
                return new Quaternion(-q.x, -q.y, -q.z, -q.w);
            return q;
        }

        // Cubic Hermite position interpolation (time-aware tangents) so the
        // ghost's velocity is continuous across 20 Hz sample boundaries.
        private static Vector3 HermitePosition(Sample[] s, int lo, int hi, float u, bool byTime)
        {
            Vector3 p0 = s[lo].P;
            Vector3 p1 = s[hi].P;
            float span = byTime ? (s[hi].T - s[lo].T) : (s[hi].Dist - s[lo].Dist);
            if (span < 0.00001f)
                return p0;
            Vector3 m0 = p1 - p0;
            Vector3 m1 = p1 - p0;
            if (lo > 0)
            {
                float d = byTime ? (s[hi].T - s[lo - 1].T) : (s[hi].Dist - s[lo - 1].Dist);
                if (d > 0.00001f)
                    m0 = (p1 - s[lo - 1].P) * (span / d);
            }
            if (hi < s.Length - 1)
            {
                float d = byTime ? (s[hi + 1].T - s[lo].T) : (s[hi + 1].Dist - s[lo].Dist);
                if (d > 0.00001f)
                    m1 = (s[hi + 1].P - p0) * (span / d);
            }
            float u2 = u * u;
            float u3 = u2 * u;
            return p0 * (2f * u3 - 3f * u2 + 1f) +
                m0 * (u3 - 2f * u2 + u) +
                p1 * (-2f * u3 + 3f * u2) +
                m1 * (u3 - u2);
        }
    }
}
