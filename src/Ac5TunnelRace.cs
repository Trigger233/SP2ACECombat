using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using Assets.Scripts;
using Assets.Scripts.Multiplayer;
using Assets.Scripts.Multiplayer.ActivityFramework;
using Assets.Scripts.Multiplayer.ActivityFramework.Activities.Races;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace SP2AC5Tunnel
{
    // Registers a stock "Air Races" activity for the AC5 tunnel. The game's
    // activity list is built from NetworkedActivityManager's registered XML;
    // every race uses the stock prefab "Races/RaceActivity". Its course
    // normally comes from a stock Resources prefab (checked points in the
    // stock world), so for our activity we replace CreateCourse with a
    // procedural course whose checkpoints run along the SU-47 tunnel
    // centerline (arena-local -> world using the fortress root transform).
    internal static class Ac5TunnelRaceActivity
    {
        internal const string ActivityId = "Ac5TunnelRace";

        private static float CheckpointTriggerRadius { get { return Ac5Params.F("Race", "CheckpointTriggerRadius", 70f); } }
        private static float RingRadius { get { return Ac5Params.F("Race", "RingRadius", 52f); } }
        private static float RingTubeRadius { get { return Ac5Params.F("Race", "RingTubeRadius", 1.3f); } }
        private static float RestartSpeed { get { return Ac5Params.F("Race", "RestartSpeed", 250f); } }
        private static float _nextWaitLogAt;

        // The stock activity data format. <Data> is inline (no resourceId) so
        // NetworkedActivityData loads it straight from this XML. Position and
        // rotation on <Data> place the activity object; StartLocations are
        // absolute world coordinates like the game's own start locations.
        //
        // 2026-12-30:
        //  - ItemRace setting: a stock activity setting toggle ("道具赛模式")
        //    shown on the activity selection page (SelectActivityDialogScript
        //    builds its settings section from Data.Settings). The host's
        //    choice is serialized with the activity data and replicated to all
        //    clients; Ac5Catchup only runs when it is on.
        //  - Start locations: instead of one start location with a 15 m spread
        //    (players spawned wing-to-wing and could collide) there are 13
        //    locations 100 m apart laterally (x = 100000 +- 100..600), same z,
        //    same speed/altitude, so every player in a normal lobby gets a
        //    well-separated slot and equal distance to the tunnel mouth.
        private static string BuildActivityXml()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<Activity id='Ac5TunnelRace' displayName='AC5 隧道竞速' shortDescription='Aerial Race' ");
            sb.Append("description='从城市侧（北口）起飞，钻完整条 AC5 隧道飞到南口，沿途依次穿过检查点（两条车道都有）。1 圈，按用时排名。选中本活动后可在下方设置里开启「道具赛模式」（开启后启用后追补偿：落后减阻、领跑加阻）。' ");
            sb.Append("prefab='Races/RaceActivity' category='Air Races' icon='IconRaceAir'>");
            sb.Append("<Settings>");
            bool itemRaceDefault = Ac5Params.B("Race", "ItemRaceDefault", false);
            sb.Append("<Setting id='ItemRace' displayName='道具赛模式' type='Bool' value='" + (itemRaceDefault ? "true" : "false") + "' menuVisibility='Visible' lobbyVisibility='Visible' />");
            sb.Append("</Settings>");
            int[] starTiers = Ac5Params.Ints("Race", "StarTiers", new int[] { 390, 270, 240 });
            StringBuilder tierSb = new StringBuilder();
            for (int ti = 0; ti < starTiers.Length; ti++)
            {
                if (ti > 0) tierSb.Append(",");
                tierSb.Append(starTiers[ti].ToString(CultureInfo.InvariantCulture));
            }
            sb.Append("<ScoreTiers sortMode='Reversed' displayType='Time' displayFormat='{0}' tiers='" + tierSb.ToString() + "' />");
            // 2026-12-30: the arena moved to a new, far-away placement; the
            // race start must follow it instead of hardcoding 100000,1308,-140500.
            Vector3 raceStart = Ac5TunnelPlugin.NorthStartWorldPosition();
            string sx = raceStart.x.ToString("F1", CultureInfo.InvariantCulture);
            string sy = raceStart.y.ToString("F1", CultureInfo.InvariantCulture);
            string sz = raceStart.z.ToString("F1", CultureInfo.InvariantCulture);
            sb.Append("<Data position='" + sx + "," + sy + "," + sz + "' rotation='0,0,0'>");
            sb.Append("<StartLocations teamId='Team1'>");
            float[] offsets = Ac5Params.Floats("Starts", "LateralOffsets",
                new float[] { 0f, 100f, -100f, 200f, -200f, 300f, -300f, 400f, -400f, 500f, -500f, 600f, -600f });
            float startSpeed = Ac5Params.F("Starts", "InitialSpeed", 250f);
            float maxDistribution = Ac5Params.F("Race", "MaxDistributionAmount", 15f);

            for (int i = 0; i < offsets.Length; i++)
            {
                float x = raceStart.x + offsets[i];
                sb.Append("<Location position='");
                sb.Append(x.ToString("F1", CultureInfo.InvariantCulture));
                string spd = startSpeed.ToString("F1", CultureInfo.InvariantCulture);
                sb.Append("," + sy + "," + sz + "' rotation='0,0,0' startOnGround='false' initialSpeed='" + spd + "' initialVelocity='0,0," + spd + "' initialThrottle='1' maxDistributionAmount='" + maxDistribution.ToString("F1", CultureInfo.InvariantCulture) + "' />");
            }
            sb.Append("</StartLocations>");
            sb.Append("<Race prefab='Air/Bannock/BannockRun' />");
            sb.Append("</Data></Activity>");
            return sb.ToString();
        }

        internal static void InstallHarmony(Harmony harmony)
        {
            try
            {
                MethodInfo init = AccessTools.Method(typeof(NetworkedActivityManager), "Initialize");
                MethodInfo post = typeof(Ac5TunnelRaceActivity).GetMethod(
                    "ManagerInitializePostfix", BindingFlags.Static | BindingFlags.NonPublic);
                if (init != null && post != null)
                {
                    harmony.Patch(init, postfix: new HarmonyMethod(post));
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] patched NetworkedActivityManager.Initialize for tunnel race registration");
                }
                else
                {
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] NetworkedActivityManager.Initialize or postfix not found");
                }

                MethodInfo createCourse = AccessTools.Method(typeof(RaceActivityScript), "CreateCourse");
                MethodInfo prefix = typeof(Ac5TunnelRaceActivity).GetMethod(
                    "CreateCoursePrefix", BindingFlags.Static | BindingFlags.NonPublic);
                if (createCourse != null && prefix != null)
                {
                    harmony.Patch(createCourse, prefix: new HarmonyMethod(prefix));
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] patched RaceActivityScript.CreateCourse for tunnel race");
                }
                else
                {
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] RaceActivityScript.CreateCourse or prefix not found");
                }

                // 2026-12-30: keep ~90 s after the first finisher for the rest
                // of the field to finish. The stock code computes
                // num2 = max(30, winnerTime * _maxTimeAfterFirstWinner) from
                // the XML ratio. Just before the server checkpoint RPC logic
                // runs we set that ratio to 90 / timer, so the wait becomes
                // 90 s regardless of the winner's finish time.
                MethodInfo passed = null;
                MethodInfo[] methods = typeof(RaceActivityScript).GetMethods(
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                for (int i = 0; i < methods.Length; i++)
                {
                    if (methods[i].Name.StartsWith("RpcLogic___PlayerPassedCheckpointServer", StringComparison.Ordinal))
                    {
                        passed = methods[i];
                        break;
                    }
                }
                MethodInfo waitPrefix = typeof(Ac5TunnelRaceActivity).GetMethod(
                    "PassedCheckpointPrefix", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo bonusPostfix = typeof(Ac5RaceKillBonus).GetMethod(
                    "PassedCheckpointPostfix", BindingFlags.Static | BindingFlags.NonPublic);
                if (passed != null && waitPrefix != null)
                {
                    if (bonusPostfix != null)
                        harmony.Patch(passed, prefix: new HarmonyMethod(waitPrefix),
                            postfix: new HarmonyMethod(bonusPostfix));
                    else
                        harmony.Patch(passed, prefix: new HarmonyMethod(waitPrefix));
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] patched race finish wait (90s after first finisher) + kill time bonus postfix");
                }
                else
                {
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] race finish wait patch target not found");
                }

                // 2026-12-30: kill time bonus. The stock kill ServerRpc logic
                // (server) is the point where the killer's player id is known;
                // record the elapsed-time-scaled bonus there. It is applied to
                // the killer's Final time in PassedCheckpointPostfix above.
                MethodInfo killed = null;
                MethodInfo[] allMethods = typeof(NetworkAircraftScript).GetMethods(
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                for (int i = 0; i < allMethods.Length; i++)
                {
                    if (allMethods[i].Name.StartsWith("RpcLogic___OnAircraftKilledServer", StringComparison.Ordinal))
                    {
                        killed = allMethods[i];
                        break;
                    }
                }
                MethodInfo killPrefix = typeof(Ac5RaceKillBonus).GetMethod(
                    "OnAircraftKilledServerPrefix", BindingFlags.Static | BindingFlags.NonPublic);
                if (killed != null && killPrefix != null)
                {
                    harmony.Patch(killed, prefix: new HarmonyMethod(killPrefix));
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] patched OnAircraftKilledServer for kill time bonus");
                }
                else
                {
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] kill time bonus patch target not found");
                }
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] race harmony patch failed: " + e);
            }
        }

        // Runs on the server before the stock checkpoint ServerRpc logic.
        // Sets the "time after first winner" ratio so that the computed wait
        // is ~90 s: num2 = max(30, finishTime * ratio), ratio = 90 / timer.
        private static void PassedCheckpointPrefix(RaceActivityScript __instance)
        {
            try
            {
                if (__instance == null || __instance.Data == null || __instance.Data.Id != ActivityId)
                    return;
                float timer = 0f;
                FieldInfo timerField = AccessTools.Field(typeof(NetworkedActivityScript), "_timerValueServer");
                if (timerField != null)
                {
                    object value = timerField.GetValue(__instance);
                    if (value is float)
                        timer = (float)value;
                }
                if (timer < 1f)
                    timer = 1f;
                FieldInfo ratioField = AccessTools.Field(typeof(RaceActivityScript), "_maxTimeAfterFirstWinner");
                if (ratioField == null)
                    return;
                float finishWait = Ac5Params.F("Race", "FinishWaitSeconds", 90f);
                float ratio = finishWait / timer;
                ratioField.SetValue(__instance, ratio);
                if (Time.unscaledTime >= _nextWaitLogAt)
                {
                    _nextWaitLogAt = Time.unscaledTime + 10f;
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] race finish wait target " + finishWait.ToString("F0") + "s (ratio=" +
                        ratio.ToString("F4") + ", timer=" + timer.ToString("F1") + "s)");
                }
            }
            catch { }
        }

        private static void ManagerInitializePostfix(NetworkedActivityManager __instance)
        {
            TryRegister(__instance);
        }

        internal static void TryRegisterFromGame()
        {
            try
            {
                Assets.Scripts.Game game = Assets.Scripts.Game.Instance;
                if (game == null || game.NetworkedActivityManager == null)
                    return;
                TryRegister(game.NetworkedActivityManager);
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] race registration failed: " + e.Message);
            }
        }

        private static void TryRegister(NetworkedActivityManager manager)
        {
            if (manager == null)
                return;
            try
            {
                if (manager.GetRegisteredActivity(ActivityId) != null)
                    return;
                XElement wrapper = new XElement("NetworkedActivities", XElement.Parse(BuildActivityXml()));
                manager.LoadActivitiesFromXml(wrapper);
                if (manager.GetRegisteredActivity(ActivityId) != null)
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] registered stock race activity id=" + ActivityId);
                else
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] race activity was not registered: " + ActivityId);
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] race registration failed: " + e);
            }
        }

        private static bool CreateCoursePrefix(RaceActivityScript __instance)
        {
            try
            {
                NetworkedActivityData data = __instance != null ? __instance.Data : null;
                if (data == null || data.Id != ActivityId)
                    return true;
                BuildCourse(__instance);
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogError("[AC5Tunnel] tunnel race course creation failed: " + e);
            }
            return false;
        }

        private static void BuildCourse(RaceActivityScript race)
        {
            Transform arena = Ac5AAGunSystem.ArenaRootTransform;
            if (arena == null)
            {
                GameObject found = GameObject.Find("AC5 Sudentor Fortress (Cochran addon)");
                if (found != null)
                    arena = found.transform;
            }
            Quaternion arenaRot = arena != null ? arena.rotation : Quaternion.Euler(0f, 180f, 0f);

            float[][] stations = Ac5RaceStationData.Stations;
            if (stations == null || stations.Length < 2)
                throw new InvalidOperationException("tunnel race station data is empty");

            GameObject courseGo = new GameObject("AC5 Tunnel Race Course");
            courseGo.layer = 20;
            courseGo.transform.SetParent(race.transform, false);
            courseGo.transform.localPosition = Vector3.zero;
            courseGo.transform.localRotation = Quaternion.identity;
            RaceCourseScript course = courseGo.AddComponent<RaceCourseScript>();

            GameObject pointsGo = new GameObject("Points");
            pointsGo.transform.SetParent(courseGo.transform, false);
            pointsGo.transform.localPosition = Vector3.zero;
            pointsGo.transform.localRotation = Quaternion.identity;

            GameObject checkpointTemplate = BuildCheckpointTemplate();
            checkpointTemplate.transform.SetParent(courseGo.transform, false);

            Vector3[] gateOffsets = new Vector3[stations.Length];
            bool[] gateDual = new bool[stations.Length];
            for (int k = 0; k < stations.Length; k++)
            {
                float[] st = stations[k];
                Vector3 localPos = new Vector3(st[0], st[1], st[2]);
                Vector3 dirLocal = new Vector3(st[4], st[5], st[6]);
                Vector3 worldDir = (arenaRot * dirLocal).normalized;
                Vector3 worldPos = LocalToWorld(arena, localPos);
                Quaternion worldRot = Quaternion.LookRotation(worldDir, Vector3.up);
                // st[3] is the mirror-lane centre X, or NaN for single-lane
                // stations. A mirror lane is the exact same cross-section
                // shifted/reflected in X, so it shares the station's y and z.
                if (st[3] == st[3])
                {
                    Vector3 mirrorLocal = new Vector3(st[3], st[1], st[2]);
                    Vector3 mirrorWorld = LocalToWorld(arena, mirrorLocal);
                    gateOffsets[k] = Quaternion.Inverse(worldRot) * (mirrorWorld - worldPos);
                    gateDual[k] = true;
                }

                GameObject item = new GameObject("AC5 Race Point " + (k + 1));
                item.layer = 20;
                item.transform.SetParent(pointsGo.transform, false);
                item.transform.position = worldPos;
                item.transform.rotation = worldRot;
                item.transform.localScale = Vector3.one;

                Vector3 rlocal = new Vector3(st[7], st[8], st[9]);
                Vector3 rdirLocal = new Vector3(st[10], st[11], st[12]);
                Vector3 restartPos = LocalToWorld(arena, rlocal);
                Quaternion restartRot = Quaternion.LookRotation((arenaRot * rdirLocal).normalized, Vector3.up);
                GameObject restartGo = new GameObject("Restart");
                restartGo.transform.SetParent(item.transform, false);
                restartGo.transform.position = restartPos;
                restartGo.transform.rotation = restartRot;

                RaceCheckpointDataScript cd = item.AddComponent<RaceCheckpointDataScript>();
                SetField(cd, typeof(RaceCheckpointDataScript), "_restartPosition", restartGo.transform);
            }

            SetField(course, typeof(RaceCourseScript), "_pointsParent", pointsGo.transform);
            SetField(course, typeof(RaceCourseScript), "_checkpointPrefab", checkpointTemplate);
            SetField(course, typeof(RaceCourseScript), "_checkpointRestartSpeed", RestartSpeed);
            SetField(race, typeof(RaceActivityScript), "_course", course);
            course.InitializeRace(race);

            // Dual-lane stations: the stock checkpoint prefab only carries one
            // ring/trigger. Add a second ring and a second trigger collider at
            // the mirror lane so racing in either lane triggers the same
            // checkpoint number (keeping one linear checkpoint order).
            List<RaceCheckpointScript> cps = GetCheckpoints(course);
            for (int k = 0; k < stations.Length && k < cps.Count; k++)
            {
                if (!gateDual[k] || cps[k] == null)
                    continue;
                MeshFilter mf = cps[k].GetComponent<MeshFilter>();
                if (mf != null)
                    mf.sharedMesh = BuildGateMesh(gateOffsets[k]);
                SphereCollider extra = cps[k].gameObject.AddComponent<SphereCollider>();
                extra.isTrigger = true;
                extra.radius = CheckpointTriggerRadius;
                extra.center = gateOffsets[k];
            }

            // 2026-12-30: disable the huge trigger SphereColliders (they are
            // on layer 20 = TerrainLayer and Physics.queriesHitTriggers is
            // true, so the target-occlusion raycast treated the 70 m
            // checkpoint spheres as terrain and blocking missile locks) and
            // detect checkpoint passes by distance instead, calling the stock
            // RaceCourseScript.OnCheckpointHitByLocalPlayer for the local
            // aircraft. The Next/SecondNext checkpoint state rule is preserved.
            for (int k = 0; k < cps.Count; k++)
            {
                if (cps[k] == null)
                    continue;
                SphereCollider[] scs = cps[k].GetComponents<SphereCollider>();
                for (int s = 0; s < scs.Length; s++)
                {
                    if (scs[s] != null)
                        scs[s].enabled = false;
                }
            }
            Ac5RaceCheckpointDetector detector = courseGo.AddComponent<Ac5RaceCheckpointDetector>();
            detector.Setup(course, cps.ToArray(), gateOffsets, gateDual);
            Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] race checkpoints: trigger colliders disabled; distance-based detection active");

            // The template was only needed while RaceCourseScript cloned the
            // checkpoint prefab inside InitializeRace; hide it afterwards.
            checkpointTemplate.SetActive(false);
            int dualCount = 0;
            for (int k = 0; k < stations.Length; k++)
                if (stations[k][3] == stations[k][3])
                    dualCount++;
            Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] tunnel race course built: checkpoints=" + stations.Length + " direction=city-to-south dual=" + dualCount);
        }

        private static List<RaceCheckpointScript> GetCheckpoints(RaceCourseScript course)
        {
            FieldInfo f = AccessTools.Field(typeof(RaceCourseScript), "_checkpoints");
            if (f == null)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] missing field RaceCourseScript._checkpoints");
                return new List<RaceCheckpointScript>();
            }
            List<RaceCheckpointScript> list = f.GetValue(course) as List<RaceCheckpointScript>;
            return list ?? new List<RaceCheckpointScript>();
        }

        private static Vector3 LocalToWorld(Transform arena, Vector3 local)
        {
            if (arena != null)
                return arena.TransformPoint(local);
            Vector3 offset = new Vector3(91215f, -12f, -114500f);
            return offset + Quaternion.Euler(0f, 180f, 0f) * local;
        }


        private static GameObject BuildCheckpointTemplate()
        {
            GameObject go = new GameObject("AC5 Race Checkpoint Prefab");
            go.layer = 20;
            SphereCollider sc = go.AddComponent<SphereCollider>();
            sc.isTrigger = true;
            sc.radius = CheckpointTriggerRadius;

            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = BuildGateMesh(Vector3.zero);
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;

            Material next = MakeCheckpointMaterial(new Color(0.2f, 1f, 0.3f, 1f));
            Material inactive = MakeCheckpointMaterial(new Color(0.35f, 0.35f, 0.4f, 1f));
            Material passed = MakeCheckpointMaterial(new Color(0.1f, 0.5f, 0.2f, 1f));
            Material skipped = MakeCheckpointMaterial(new Color(1f, 0.22f, 0.2f, 1f));
            mr.sharedMaterial = next;

            RaceCheckpointScript rcs = go.AddComponent<RaceCheckpointScript>();
            SetField(rcs, typeof(RaceCheckpointScript), "_meshRenderer", mr);
            SetField(rcs, typeof(RaceCheckpointScript), "_materialNext", next);
            SetField(rcs, typeof(RaceCheckpointScript), "_materialInactive", inactive);
            SetField(rcs, typeof(RaceCheckpointScript), "_materialPassed", passed);
            SetField(rcs, typeof(RaceCheckpointScript), "_materialSkipped", skipped);
            SetField(rcs, typeof(RaceCheckpointScript), "_materialArrows", next);
            SetField(rcs, typeof(RaceCheckpointScript), "_materialNoArrows", next);
            return go;
        }

        private static Material MakeCheckpointMaterial(Color color)
        {
            Shader sh = Shader.Find("Unlit/Texture");
            if (sh == null)
                sh = Shader.Find("Legacy Shaders/Unlit/Texture");
            if (sh == null)
                sh = Shader.Find("Sprites/Default");
            if (sh == null)
                sh = Shader.Find("UI/Default");
            Material m = new Material(sh);
            Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            Color[] px = new Color[4];
            px[0] = color; px[1] = color; px[2] = color; px[3] = color;
            tex.SetPixels(px);
            tex.Apply();
            m.mainTexture = tex;
            try { m.color = color; } catch { }
            return m;
        }

        // A torus lying in the XY plane (axis +Z) at the station origin, plus
        // an optional second identical ring at the mirror-lane offset. The
        // mesh is single-submesh so RaceCheckpointScript's state materials
        // colour both rings together.
        private static Mesh BuildGateMesh(Vector3 secondRingOffset)
        {
            List<Vector3> verts = new List<Vector3>();
            List<Vector2> uvs = new List<Vector2>();
            List<int> tris = new List<int>();
            AppendRing(verts, uvs, tris, Vector3.zero);
            if (secondRingOffset.sqrMagnitude > 1f)
                AppendRing(verts, uvs, tris, secondRingOffset);
            Mesh mesh = new Mesh();
            mesh.name = "AC5 Race Gate Ring";
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0, false);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void AppendRing(List<Vector3> verts, List<Vector2> uvs, List<int> tris, Vector3 offset)
        {
            int segMajor = 48;
            int segMinor = 6;
            int cols = segMinor + 1;
            int rows = segMajor + 1;
            int start = verts.Count;
            for (int i = 0; i < rows; i++)
            {
                float a = Mathf.PI * 2f * i / segMajor;
                float ca = Mathf.Cos(a);
                float sa = Mathf.Sin(a);
                for (int j = 0; j < cols; j++)
                {
                    float b = Mathf.PI * 2f * j / segMinor;
                    float r = RingRadius + RingTubeRadius * Mathf.Cos(b);
                    verts.Add(new Vector3(r * ca, r * sa, RingTubeRadius * Mathf.Sin(b)) + offset);
                    uvs.Add(new Vector2(0.5f, 0.5f));
                }
            }
            for (int i = 0; i < segMajor; i++)
            {
                for (int j = 0; j < segMinor; j++)
                {
                    int v00 = start + i * cols + j;
                    int v10 = start + (i + 1) * cols + j;
                    int v01 = start + i * cols + (j + 1);
                    int v11 = start + (i + 1) * cols + (j + 1);
                    tris.Add(v00); tris.Add(v10); tris.Add(v11);
                    tris.Add(v00); tris.Add(v11); tris.Add(v01);
                }
            }
        }

        private static void SetField(object target, Type type, string name, object value)
        {
            FieldInfo f = AccessTools.Field(type, name);
            if (f == null)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] missing field " + type.Name + "." + name);
                return;
            }
            f.SetValue(target, value);
        }
    }
}
