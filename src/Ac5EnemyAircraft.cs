using System.Collections.Generic;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // Moves an enemy aircraft along a closed track (arena-local coordinates).
    // Not physically simulated: constant speed along waypoints, facing travel.
    internal sealed class Ac5EnemyPlaneMover : MonoBehaviour
    {
        private Vector3[] _points;
        private float[] _cum;
        private float _total;
        private float _speed;
        private float _startDistance;
        private float _distance;
        private bool _stopped;
        // 0.13.45: cached segment for the dense track. The old linear search
        // from index 0 was fine for ~170 points but would scan ~64k points on
        // every frame and every one of the 12 planes.
        private int _segIndex;
        // 0.13.47: visual-only banking. The mesh lives on a child transform;
        // the root keeps facing the travel direction so the MeshCollider and
        // gameplay stay untouched. Roll is applied only while the aircraft is
        // visible in a camera (Renderer.isVisible), i.e. off-screen planes
        // stay wings-level.
        private Transform _visual;
        private MeshRenderer _visualRenderer;
        private float _bank;
        // 0.13.48: lane change on the long straight gallery (alternating
        // centre divider walls, open 512 m cells). _laneShift is an arena-local
        // X offset from the normal track: 0 = east lane, -LaneSeparation = west
        // lane. The host picks the target lane (Ac5AAGunSystem); clients follow
        // the host's shift from the unit state message.
        private float _laneShift;
        private float _laneTarget;
        private float _remoteLaneShift;
        private bool _hasRemoteLane;
        private float _prevLaneShift;

        private static bool BankEnabled { get { return Ac5Params.B("Enemies", "BankEnabled", true); } }
        private static float BankMax { get { return Ac5Params.F("Enemies", "BankMax", 40f); } }
        private static float BankGain { get { return Ac5Params.F("Enemies", "BankGain", 1.8f); } }
        private static float BankLookAhead { get { return Ac5Params.F("Enemies", "BankLookAhead", 0.3f); } }
        private static float BankSmooth { get { return Ac5Params.F("Enemies", "BankSmooth", 0.35f); } }
        private static bool LaneChangeEnabled { get { return Ac5Params.B("Enemies", "LaneChangeEnabled", true); } }
        private static float LaneSeparation { get { return Ac5Params.F("Enemies", "LaneSeparation", 219.3f); } }
        private static float LaneChangeSeconds { get { return Ac5Params.F("Enemies", "LaneChangeSeconds", 1.6f); } }
        private static float LaneWindowMargin { get { return Ac5Params.F("Enemies", "LaneWindowMargin", 60f); } }
        private static float LaneBankGain { get { return Ac5Params.F("Enemies", "LaneBankGain", 0.2f); } }
        private const float StraightMinZ = -32256f;
        private const float StraightMaxZ = -8192f;
        private const float StraightCell = 512f;
        // From this z north (the last open cell of the gallery and beyond) the
        // lane target is always east, so every plane is back in the normal lane
        // before the straight ends and no plane can be left in the west lane.
        private const float StraightHomeZ = -9216f;

        internal void SetVisual(MeshRenderer visual)
        {
            _visualRenderer = visual;
            _visual = visual != null ? visual.transform : null;
            _bank = 0f;
        }

        internal void Setup(Vector3[] points, float speed, float startFraction)
        {
            _points = points;
            _speed = speed;
            int n = points.Length;
            _cum = new float[n + 1];
            _cum[0] = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector3 a = points[i];
                Vector3 b = points[(i + 1) % n];
                _cum[i + 1] = _cum[i] + Vector3.Distance(a, b);
            }
            _total = _cum[n];
            _startDistance = Mathf.Clamp01(startFraction) * _total;
            _distance = _startDistance;
            _segIndex = 0;
            _laneShift = 0f;
            _prevLaneShift = 0f;
            _laneTarget = 0f;
            _hasRemoteLane = false;
            Apply();
        }

        internal void ResetToStart()
        {
            _stopped = false;
            _distance = _startDistance;
            _bank = 0f;
            _laneShift = 0f;
            _prevLaneShift = 0f;
            _laneTarget = 0f;
            _hasRemoteLane = false;
            Apply();
        }

        internal void Stop()
        {
            _stopped = true;
            _bank = 0f;
            if (_visual != null)
                _visual.localRotation = Quaternion.identity;
        }

        internal float Distance
        {
            get { return _distance; }
        }

        internal bool IsStopped
        {
            get { return _stopped; }
        }

        internal float LaneShift
        {
            get { return _laneShift; }
        }

        internal float LaneTarget
        {
            get { return _laneTarget; }
        }

        // Host -> mover: desired lane offset (0 east, negative west).
        internal void SetLaneTarget(float shift)
        {
            _laneTarget = shift;
        }

        // Client -> mover: host's current lane offset from the unit state.
        internal void SetRemoteLaneShift(float shift)
        {
            if (Ac5AAGunSystem.IsAuthorityNow())
                return;
            _remoteLaneShift = shift;
            _hasRemoteLane = true;
        }

        // Host-authoritative track position: clients snap to the host's
        // distance and keep advancing at the same 200 m/s between snapshots.
        internal void SetDistance(float d)
        {
            if (_points == null || _total <= 0.0001f)
                return;
            _distance = Mathf.Repeat(d, _total);
            Apply();
        }

        private void Update()
        {
            if (_stopped || _points == null || _total <= 0.0001f)
                return;
            _distance += _speed * Time.deltaTime;
            if (_distance >= _total)
                _distance = Mathf.Repeat(_distance, _total);
            UpdateLane(Time.deltaTime);
            Apply();
        }

        private void UpdateLane(float dt)
        {
            if (dt <= 0f)
                return;
            float sep = Mathf.Abs(LaneSeparation);
            float rate = LaneChangeSeconds > 0.05f
                ? sep / LaneChangeSeconds
                : 1000f;
            if (Ac5AAGunSystem.IsAuthorityNow())
            {
                if (!LaneChangeEnabled)
                    _laneTarget = 0f;
                _laneTarget = Mathf.Clamp(_laneTarget, -sep, 0f);
                if (Mathf.Abs(_laneTarget - _laneShift) < 0.01f)
                {
                    _laneShift = _laneTarget;
                    return;
                }
                float needed = Mathf.Abs(_laneTarget - _laneShift) / rate * Mathf.Max(1f, _speed) + 8f;
                float winStart, winEnd, dirSign;
                if (!LaneWindowAt(out winStart, out winEnd, out dirSign))
                    return;
                float z = transform.localPosition.z;
                float remaining = dirSign >= 0f ? winEnd - z : z - winStart;
                if (remaining < needed)
                    return;
                _laneShift = Mathf.MoveTowards(_laneShift, _laneTarget, rate * dt);
            }
            else if (_hasRemoteLane)
            {
                _laneShift = Mathf.MoveTowards(_laneShift, _remoteLaneShift, rate * dt);
            }
        }

        // Is the plane currently inside an open 512 m lane-change window with
        // the divider wall absent? Even cells (0 = south end of the gallery)
        // carry the wall, odd cells are open.
        private bool LaneWindowAt(out float windowStart, out float windowEnd, out float dirSign)
        {
            windowStart = 0f;
            windowEnd = 0f;
            dirSign = 0f;
            if (_points == null || _segIndex < 0 || _segIndex >= _points.Length - 1)
                return false;
            Vector3 t = _points[_segIndex + 1] - _points[_segIndex];
            dirSign = t.z >= 0f ? 1f : -1f;
            float z = transform.localPosition.z;
            if (z <= StraightMinZ || z >= StraightMaxZ)
                return false;
            int cell = Mathf.FloorToInt((z - StraightMinZ) / StraightCell);
            if ((cell & 1) == 0)
                return false;
            float cellStart = StraightMinZ + cell * StraightCell;
            float margin = Mathf.Clamp(LaneWindowMargin, 10f, 200f);
            windowStart = cellStart + margin;
            windowEnd = cellStart + StraightCell - margin;
            return z >= windowStart && z <= windowEnd;
        }

        private void Apply()
        {
            if (_points == null || _points.Length < 2)
                return;
            int n = _points.Length;
            float d = _distance;
            int i = Mathf.Clamp(_segIndex, 0, n - 2);
            if (d < _cum[i])
                i = 0;
            while (i < n - 1 && d > _cum[i + 1])
                i++;
            _segIndex = i;
            Vector3 a = _points[i];
            Vector3 b = _points[(i + 1) % n];
            float segLen = _cum[i + 1] - _cum[i];
            float t = segLen > 0.0001f ? (d - _cum[i]) / segLen : 0f;
            Vector3 pos = Vector3.Lerp(a, b, t);
            Vector3 dir = b - a;
            float appliedLane = 0f;
            if (Mathf.Abs(_laneShift) > 0.0001f && pos.z > StraightMinZ && pos.z < StraightMaxZ)
            {
                // The gallery's long axis is exactly +Z, so the lane change is
                // a pure X offset (same shift for the outbound +22 m and return
                // -22 m lanes: east lane -8595.5 -> west lane -8814.8).
                pos.x += _laneShift;
                appliedLane = _laneShift;
            }
            transform.localPosition = pos;
            if (dir.sqrMagnitude > 0.0001f)
                transform.localRotation = Quaternion.LookRotation(dir.normalized, Vector3.up);

            if (_visual != null)
            {
                float target = 0f;
                bool visible = BankEnabled && _visualRenderer != null && _visualRenderer.isVisible;
                if (visible)
                {
                    // Roll into the turn: heading rate from the track +/-
                    // BankLookAhead seconds around the current point (smooth,
                    // frame-rate independent), negative because a left turn
                    // (decreasing yaw) needs a positive Z roll (right wing up).
                    float yawRate = PathYawRate(n);
                    float dt = Mathf.Min(Time.deltaTime, 0.05f);
                    // Roll into a lane change too: lateral velocity relative to
                    // the plane's right side (+x for northbound, -x southbound).
                    float lateralBank = 0f;
                    if (dt > 0f && LaneBankGain != 0f)
                    {
                        float shiftVel = (appliedLane - _prevLaneShift) / dt;
                        float rightSign = dir.z >= 0f ? 1f : -1f;
                        lateralBank = -shiftVel * rightSign * LaneBankGain;
                    }
                    target = Mathf.Clamp(-yawRate * BankGain + lateralBank, -BankMax, BankMax);
                    _bank = dt > 0f
                        ? Mathf.Lerp(_bank, target, 1f - Mathf.Exp(-dt / Mathf.Max(0.01f, BankSmooth)))
                        : target;
                }
                else
                {
                    _bank = 0f;
                }
                _visual.localRotation = Quaternion.Euler(0f, 0f, _bank);
            }
            _prevLaneShift = appliedLane;
        }

        // Heading rate (deg/s) of the track around the current distance,
        // measured between the points look seconds ahead and behind.
        private float PathYawRate(int n)
        {
            float look = Mathf.Max(10f, _speed * Mathf.Max(0.05f, BankLookAhead));
            Vector3 d0 = DirectionAt(_distance - look, n);
            Vector3 d1 = DirectionAt(_distance + look, n);
            float h0 = Mathf.Atan2(d0.x, d0.z) * Mathf.Rad2Deg;
            float h1 = Mathf.Atan2(d1.x, d1.z) * Mathf.Rad2Deg;
            float seconds = 2f * look / Mathf.Max(1f, _speed);
            return Mathf.DeltaAngle(h0, h1) / Mathf.Max(0.0001f, seconds);
        }

        private Vector3 DirectionAt(float distance, int n)
        {
            float d = Mathf.Repeat(distance, _total);
            int lo = 0;
            int hi = n - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (_cum[mid] <= d)
                    lo = mid;
                else
                    hi = mid - 1;
            }
            Vector3 dir = _points[(lo + 1) % n] - _points[lo];
            return dir.sqrMagnitude > 0.0001f ? dir.normalized : Vector3.forward;
        }
    }

    internal static class Ac5EnemyAircraft
    {
        // "大幅增加敌机": the old 3 SU-47s become 12, still evenly spaced.
        internal static int PlaneCount { get { return Ac5Params.I("Enemies", "PlaneCount", 12); } }
        internal static float Speed { get { return Ac5Params.F("Enemies", "Speed", 200f); } }
        // Plane centre height above the tunnel floor (airframe half height ~2.9 m).
        private static float TrackClearance { get { return Ac5Params.F("Enemies", "TrackClearance", 26f); } }
        // Two-way loop: outbound / return lanes are offset +/- this much from
        // the original-lane centreline (fits even the 128 m tubes and doorways).
        private static float LateralOffset { get { return Ac5Params.F("Enemies", "LateralOffset", 22f); } }

        // The loop runs between the north side of H1 (south turnaround hall) and
        // the south side of H5 (north turnaround hall). Both halls are ~424 m
        // wide, so the U-turn is a real 120 m-radius semicircle instead of the
        // old 22 m-radius flip: the lanes gently spread out inside the hall,
        // sweep around the circle and merge back into their tunnel lanes.
        private static float StartZ { get { return Ac5Params.F("Enemies", "StartZ", -46080f); } }
        private static float EndZ { get { return Ac5Params.F("Enemies", "EndZ", 17920f); } }
        private static float TurnCenterX { get { return Ac5Params.F("Enemies", "TurnCenterX", -8635f); } }
        private static float TurnRadius { get { return Ac5Params.F("Enemies", "TurnRadius", 120f); } }
        private static float TurnRun { get { return Ac5Params.F("Enemies", "TurnRun", 300f); } }
        private static int TurnSteps { get { return Ac5Params.I("Enemies", "TurnSteps", 10); } }
        private static int ArcSegs { get { return Ac5Params.I("Enemies", "ArcSegs", 16); } }
        // 0.13.44: spacing of the dense, smoothed enemy flight path (m).
        private static float TrackStep { get { return Ac5Params.F("Enemies", "TrackStep", 2f); } }

        private static readonly List<Transform> _planes = new List<Transform>();

        // Active (alive) enemy aircraft world positions, for door triggers.
        internal static void CollectActivePositions(List<Vector3> list)
        {
            for (int i = 0; i < _planes.Count; i++)
            {
                Transform t = _planes[i];
                if (t == null || !t.gameObject.activeInHierarchy)
                    continue;
                list.Add(t.position);
            }
        }

        // Tunnel floor height under a given Z. 0.13.46: use the dense 20 m
        // centerline's real floor samples (the old sparse shell-piece nodes
        // under-estimated sloped ramps; used by the shot-down crash animation).
        internal static float FloorAt(float z)
        {
            float[][] nodes = Ac5TunnelMapData.Centerline;
            if (nodes.Length == 0)
                return 0f;
            if (z <= nodes[0][0])
                return nodes[0][2];
            int last = nodes.Length - 1;
            if (z >= nodes[last][0])
                return nodes[last][2];
            int lo = 0;
            int hi = last;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) / 2;
                if (nodes[mid][0] <= z)
                    lo = mid;
                else
                    hi = mid;
            }
            float t = Mathf.InverseLerp(nodes[lo][0], nodes[hi][0], z);
            return Mathf.Lerp(nodes[lo][2], nodes[hi][2], t);
        }

        private static float Smooth(float t)
        {
            return t * t * (3f - 2f * t);
        }

        // Smooth lateral shift while continuing straight along Z (tangent stays
        // along Z at both ends, so it joins the lane and the arc seamlessly).
        private static void AddSpread(List<Vector3> pts, Vector3 from, Vector3 to)
        {
            for (int k = 1; k < TurnSteps; k++)
            {
                float t = k / (float)TurnSteps;
                float s = Smooth(t);
                pts.Add(new Vector3(Mathf.Lerp(from.x, to.x, s), from.y, Mathf.Lerp(from.z, to.z, t)));
            }
        }

        internal static Vector3[] BuildTrack()
        {
            // 0.13.44: the old track used the 167 sparse Ac5EnemyTrackData
            // nodes as straight segments, which cut through tunnel walls in
            // bends. Use the dense 20 m minimap centerline instead, run a cubic
            // Hermite (smoothstep) pass to TrackStep (2 m) and only then add
            // the +/-LateralOffset lanes. This also makes the F-22A nose swing
            // smoothly through every bend.
            float[][] src = Ac5TunnelMapData.Centerline;
            List<float[]> cl = new List<float[]>();
            for (int i = 0; i < src.Length; i++)
            {
                if (src[i][0] < StartZ - 0.01f || src[i][0] > EndZ + 0.01f)
                    continue;
                cl.Add(src[i]);
            }
            if (cl.Count < 2)
                return new Vector3[0];
            int cn = cl.Count;
            float[] slope = new float[cn];
            for (int i = 0; i < cn; i++)
            {
                int ia = Mathf.Max(0, i - 1);
                int ib = Mathf.Min(cn - 1, i + 1);
                float dz = cl[ib][0] - cl[ia][0];
                slope[i] = dz > 0.0001f ? (cl[ib][1] - cl[ia][1]) / dz : 0f;
            }
            float step = Mathf.Max(0.5f, TrackStep);
            int count = Mathf.Max(2, Mathf.CeilToInt((EndZ - StartZ) / step) + 1);
            List<Vector3> c = new List<Vector3>(count);
            int ci = 0;
            for (int k = 0; k < count; k++)
            {
                float z = k == count - 1
                    ? EndZ
                    : Mathf.Min(EndZ, StartZ + k * step);
                while (ci < cn - 2 && z > cl[ci + 1][0])
                    ci++;
                int i1 = Mathf.Min(cn - 1, ci + 1);
                float z0 = cl[ci][0];
                float z1 = cl[i1][0];
                float h = z1 - z0;
                float u = h > 0.0001f ? Mathf.Clamp01((z - z0) / h) : 0f;
                float u2 = u * u;
                float u3 = u2 * u;
                float h00 = 2f * u3 - 3f * u2 + 1f;
                float h10 = u3 - 2f * u2 + u;
                float h01 = -2f * u3 + 3f * u2;
                float h11 = u3 - u2;
                float x = h00 * cl[ci][1] + h10 * h * slope[ci]
                    + h01 * cl[i1][1] + h11 * h * slope[i1];
                // 0.13.46: y from the dense real floor samples. The old
                // FloorAt (sparse nodes) was up to ~30 m too low on descending
                // ramps, so the F-22As flew under the tunnel floor.
                float fy = cl[ci][2] + (cl[i1][2] - cl[ci][2]) * u;
                c.Add(new Vector3(x, fy + TrackClearance, z));
            }
            int m = c.Count;
            Vector3[] nrm = new Vector3[m];
            for (int i = 0; i < m; i++)
            {
                Vector3 a = c[Mathf.Max(0, i - 1)];
                Vector3 b = c[Mathf.Min(m - 1, i + 1)];
                Vector3 t = b - a;
                t.y = 0f;
                if (t.sqrMagnitude < 0.0001f)
                    t = Vector3.forward;
                t.Normalize();
                nrm[i] = new Vector3(t.z, 0f, -t.x);   // right of travel (northbound)
            }

            List<Vector3> pts = new List<Vector3>();
            // Outbound main lane (south -> north) on the right-hand offset.
            for (int i = 0; i < m; i++)
                pts.Add(c[i] + nrm[i] * LateralOffset);

            // ---------- North turnaround inside H5 (floor 971.9) ----------
            Vector3 outEnd = c[m - 1] + nrm[m - 1] * LateralOffset;
            float northCz = EndZ + TurnRun;                 // 18220
            Vector3 eastN = new Vector3(TurnCenterX + TurnRadius, outEnd.y, northCz);
            Vector3 westN = new Vector3(TurnCenterX - TurnRadius, outEnd.y, northCz);
            AddSpread(pts, outEnd, eastN);
            for (int k = 0; k <= ArcSegs; k++)
            {
                float a = Mathf.PI * k / ArcSegs;
                pts.Add(new Vector3(TurnCenterX + TurnRadius * Mathf.Cos(a), outEnd.y,
                                    northCz + TurnRadius * Mathf.Sin(a)));
            }
            Vector3 retEnd = c[m - 1] - nrm[m - 1] * LateralOffset;
            AddSpread(pts, westN, retEnd);

            // Return main lane (north -> south) on the left-hand offset.
            for (int i = m - 1; i >= 0; i--)
                pts.Add(c[i] - nrm[i] * LateralOffset);

            // ---------- South turnaround inside H1 (floor 789.4) ----------
            Vector3 retStart = c[0] - nrm[0] * LateralOffset;
            float southCz = StartZ - TurnRun;               // -46380
            Vector3 westS = new Vector3(TurnCenterX - TurnRadius, retStart.y, southCz);
            Vector3 eastS = new Vector3(TurnCenterX + TurnRadius, retStart.y, southCz);
            AddSpread(pts, retStart, westS);
            for (int k = 0; k <= ArcSegs; k++)
            {
                float a = Mathf.PI * k / ArcSegs;
                pts.Add(new Vector3(TurnCenterX - TurnRadius * Mathf.Cos(a), retStart.y,
                                    southCz - TurnRadius * Mathf.Sin(a)));
            }
            Vector3 outStart = c[0] + nrm[0] * LateralOffset;
            AddSpread(pts, eastS, outStart);
            return pts.ToArray();
        }

        internal static int Create(GameObject root, Ac5AAGunSystem aaSystem, Mesh mesh, Material[] materials)
        {
            Vector3[] track = BuildTrack();
            _planes.Clear();
            int built = 0;
            for (int i = 0; i < PlaneCount; i++)
            {
                GameObject go = new GameObject("AC5 Enemy F-22A " + i);
                go.layer = 20;
                go.transform.SetParent(root.transform, false);
                go.transform.localPosition = track[0];
                go.transform.localRotation = Quaternion.identity;
                // 0.13.47: mesh + renderer on a child so the bank roll is
                // visual only; the root still carries the MeshCollider.
                GameObject vis = new GameObject("AC5 Enemy F-22A " + i + " Mesh");
                vis.layer = 20;
                vis.transform.SetParent(go.transform, false);
                vis.transform.localPosition = Vector3.zero;
                vis.transform.localRotation = Quaternion.identity;
                MeshFilter mf = vis.AddComponent<MeshFilter>();
                mf.sharedMesh = mesh;
                MeshRenderer mr = vis.AddComponent<MeshRenderer>();
                // Random livery per aircraft (o / q / b paint schemes).
                mr.sharedMaterial = materials[UnityEngine.Random.Range(0, materials.Length)];
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                MeshCollider mc = go.AddComponent<MeshCollider>();
                mc.sharedMesh = mesh;
                mc.convex = false;
                Ac5EnemyPlaneMover mover = go.AddComponent<Ac5EnemyPlaneMover>();
                mover.SetVisual(mr);
                mover.Setup(track, Speed, (i + 0.5f) / PlaneCount);
                aaSystem.AddEnemyPlane(go, mr, mc, mover);
                _planes.Add(go.transform);
                built++;
            }
            return built;
        }
    }
}
