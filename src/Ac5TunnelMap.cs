using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Environment;
using Assets.Scripts.Flight;
using Assets.Scripts.Settings;
using UnityEngine;
using UnityEngine.Rendering;

namespace SP2AC5Tunnel
{
    // Builds the AC5 M27a Sudentor geometry as a normal scene object. Placement
    // (offset, yaw, scale) is applied by the plugin so the same geometry can be
    // added next to Cochran Airport in the stock SP2 world.
    internal static class Ac5TunnelMap
    {
        public static float SouthX { get { return Ac5Params.F("ArenaLocal", "SouthX", -8785f); } }
        public static float SouthY { get { return Ac5Params.F("ArenaLocal", "SouthY", 1190f); } }
        public static float SouthZ { get { return Ac5Params.F("ArenaLocal", "SouthZ", -54500f); } }
        // Safe north-side teleport point: above the city ground, clear of its
        // low buildings, about 1 km outside the north tunnel exit.
        public static float NorthY { get { return Ac5Params.F("ArenaLocal", "NorthY", 1320f); } }
        public static float NorthZ { get { return Ac5Params.F("ArenaLocal", "NorthZ", 26000f); } }
        // The longest uniform straight run: centerline x=-8595.5, floor y=254,
        // z -32256..-8192. These two points sit just inside its ends, clear of
        // the portal/gate props at the exact boundaries.
        public static float StraightX { get { return Ac5Params.F("ArenaLocal", "StraightX", -8595.5f); } }
        public static float StraightY { get { return Ac5Params.F("ArenaLocal", "StraightY", 254.5f); } }
        public static float StraightSouthZ { get { return Ac5Params.F("ArenaLocal", "StraightSouthZ", -31500f); } }
        public static float StraightNorthZ { get { return Ac5Params.F("ArenaLocal", "StraightNorthZ", -9000f); } }
        // Interior width of the tunnel at both portals (source local X).
        private static float TunnelInteriorMinX { get { return Ac5Params.F("Tunnel", "TunnelInteriorMinX", -8849f); } }
        private static float TunnelInteriorMaxX { get { return Ac5Params.F("Tunnel", "TunnelInteriorMaxX", -8721f); } }
        public static GameObject BuildFortressRoot(out int submeshTotal, out int terrainTriangles)
        {
            TunnelPack pack = Ac5TunnelPlugin.Pack;
            if (pack == null)
                throw new InvalidOperationException("AC5 fortress pack is not loaded");

            Shader shader = FindShader();
            if (shader == null)
                throw new InvalidOperationException("no usable unlit shader found");

            GameObject root = new GameObject("AC5 Sudentor Fortress (Cochran addon)");
            root.layer = 20;
            root.transform.position = Vector3.zero;
            root.transform.rotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;

            Material[] objectMaterials = CreateMaterials(shader, pack.Textures, TextureWrapMode.Repeat, "obj");
            // Objects keep the baked-lighting look of the AC5 textures (unlit),
            // but the arena ground must react to day/night: use URP's lit
            // shader so the grass darkens at night instead of glowing neon green.
            Shader litShader = FindLitShader();
            Shader groundShader = litShader != null ? litShader : shader;
            Material groundMaterial = CreateArenaGroundMaterial(groundShader);
            // Original AC5 ground atlas for the city plateau (north of the
            // tunnel): the city looks wrong on the bright high-res grass.
            Material landAtlasMaterial = null;
            if (pack.LandTextures != null && pack.LandTextures.Length > 0)
                landAtlasMaterial = CreateLandAtlasMaterial(groundShader, pack.LandTextures[0]);

            submeshTotal = 0;
            for (int c = 0; c < pack.Chunks.Length; c++)
            {
                TunnelChunk chunk = pack.Chunks[c];
                Mesh mesh = new Mesh();
                mesh.name = "AC5 Object Chunk " + c;
                mesh.indexFormat = IndexFormat.UInt32;

                List<Vector3> positions = new List<Vector3>();
                List<Vector2> uvs = new List<Vector2>();
                int[] bases = new int[chunk.Submeshes.Length];
                int[][] shifted = new int[chunk.Submeshes.Length][];
                for (int s = 0; s < chunk.Submeshes.Length; s++)
                {
                    TunnelSubmesh sub = chunk.Submeshes[s];
                    bases[s] = positions.Count;
                    positions.AddRange(sub.Positions);
                    uvs.AddRange(sub.Uvs);
                    // Source tunnel/city shells are single-sided: from the
                    // outside of the tunnel vault (e.g. looking down through the
                    // terrain slot at the south portal) the roof was back-face
                    // culled and the tunnel interior showed through. Add the
                    // reversed winding for every triangle so all static
                    // structures are visible from both sides.
                    int[] src = sub.Indices;
                    int[] idx = new int[src.Length * 2];
                    for (int k = 0; k < src.Length; k += 3)
                    {
                        int ia = src[k] + bases[s];
                        int ib = src[k + 1] + bases[s];
                        int ic = src[k + 2] + bases[s];
                        int o = (k / 3) * 6;
                        idx[o] = ia; idx[o + 1] = ib; idx[o + 2] = ic;
                        idx[o + 3] = ia; idx[o + 4] = ic; idx[o + 5] = ib;
                    }
                    shifted[s] = idx;
                    submeshTotal++;
                }
                mesh.SetVertices(positions);
                mesh.SetUVs(0, uvs);
                mesh.subMeshCount = chunk.Submeshes.Length;
                for (int s = 0; s < chunk.Submeshes.Length; s++)
                    mesh.SetTriangles(shifted[s], s, false);
                mesh.RecalculateBounds();

                GameObject go = new GameObject("AC5 Object Chunk " + c);
                go.layer = 20;
                go.transform.SetParent(root.transform, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;

                MeshFilter mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = mesh;
                MeshRenderer mr = go.AddComponent<MeshRenderer>();
                Material[] mats = new Material[chunk.Submeshes.Length];
                for (int s = 0; s < chunk.Submeshes.Length; s++)
                    mats[s] = objectMaterials[chunk.Submeshes[s].TextureIndex];
                mr.sharedMaterials = mats;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                mr.lightProbeUsage = LightProbeUsage.Off;
                mr.reflectionProbeUsage = ReflectionProbeUsage.Off;

                MeshCollider mc = go.AddComponent<MeshCollider>();
                mc.sharedMesh = mesh;
                mc.convex = false;
            }

            int normalTestTriangles = 0;
            if (litShader != null)
                normalTestTriangles = Ac5TunnelNormalTest.Build(root.transform, pack, litShader, objectMaterials);
            int wallNormalTestTriangles = 0;
            if (litShader != null)
                wallNormalTestTriangles = Ac5TunnelWallNormalTest.Build(root.transform, pack, litShader, objectMaterials);
            int volumetricShafts = Ac5TunnelVolumetricTest.Build(root.transform);
            int lampVolumetricCount = Ac5TunnelLampVolumetricTest.Build(root.transform);

            terrainTriangles = 0;
            for (int t = 0; t < pack.TerrainChunks.Length; t++)
                terrainTriangles += BuildTerrainChunk(root, pack.TerrainChunks[t], groundMaterial, landAtlasMaterial);
            BuildNorthHallFloor(root, objectMaterials);

            int doorsBuilt = 0;
            Ac5DoorController doorController = null;
            if (pack.Doors != null && pack.Doors.Length > 0)
            {
                doorController = root.AddComponent<Ac5DoorController>();
                for (int d = 0; d < pack.Doors.Length; d++)
                {
                    TunnelDoor door = pack.Doors[d];
                    Mesh doorMesh = new Mesh();
                    doorMesh.name = "AC5 Door " + d;
                    doorMesh.indexFormat = IndexFormat.UInt32;
                    doorMesh.SetVertices(door.Positions);
                    doorMesh.SetUVs(0, door.Uvs);
                    doorMesh.subMeshCount = 1;
                    // Door leaves are thin single-sided panels in the source
                    // data. Duplicate each triangle wound the other way so they
                    // are visible from both sides of the tunnel.
                    List<int> doubled = new List<int>(door.Indices.Length * 2);
                    for (int ti = 0; ti + 2 < door.Indices.Length; ti += 3)
                    {
                        int a = door.Indices[ti];
                        int b = door.Indices[ti + 1];
                        int c = door.Indices[ti + 2];
                        doubled.Add(a); doubled.Add(b); doubled.Add(c);
                        doubled.Add(a); doubled.Add(c); doubled.Add(b);
                    }
                    doorMesh.SetTriangles(doubled, 0, false);
                    doorMesh.RecalculateBounds();

                    GameObject go = new GameObject("AC5 Door " + d);
                    go.layer = 20;
                    go.transform.SetParent(root.transform, false);
                    go.transform.localPosition = Vector3.zero;
                    MeshFilter mf = go.AddComponent<MeshFilter>();
                    mf.sharedMesh = doorMesh;
                    MeshRenderer mr = go.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = objectMaterials[door.TextureIndex];
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                    mr.lightProbeUsage = LightProbeUsage.Off;
                    mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    MeshCollider mc = go.AddComponent<MeshCollider>();
                    mc.sharedMesh = doorMesh;
                    mc.convex = false;

                    doorController.AddDoor(go.transform, door, mr);
                    doorsBuilt++;
                }
            }

            int aaGunsBuilt = 0;
            int enemyPlanesBuilt = 0;
            Ac5AAGunSystem aaSystem = null;
            if (pack.AAGuns != null && pack.AAGuns.Length > 0 && pack.AAGuns[0] != null)
            {
                TunnelAAGun gun = pack.AAGuns[0];
                Material[] gunMats = CreateMaterials(shader, new TunnelTexture[] { gun.Texture }, TextureWrapMode.Repeat, "aa");
                Material gunMat = gunMats[0];
                Mesh gunMesh = new Mesh();
                gunMesh.name = "AC5 AA Gun Mesh";
                gunMesh.indexFormat = IndexFormat.UInt32;
                gunMesh.SetVertices(gun.Positions);
                gunMesh.SetUVs(0, gun.Uvs);
                gunMesh.subMeshCount = 1;
                List<int> gunIdx = new List<int>(gun.Indices.Length * 2);
                for (int ti = 0; ti + 2 < gun.Indices.Length; ti += 3)
                {
                    int a = gun.Indices[ti];
                    int b = gun.Indices[ti + 1];
                    int c = gun.Indices[ti + 2];
                    gunIdx.Add(a); gunIdx.Add(b); gunIdx.Add(c);
                    gunIdx.Add(a); gunIdx.Add(c); gunIdx.Add(b);
                }
                gunMesh.SetTriangles(gunIdx, 0, false);
                gunMesh.RecalculateBounds();

                aaSystem = root.AddComponent<Ac5AAGunSystem>();
                // SAM launcher mesh (same 12 placements; the gun system
                // randomly picks SAM or AA gun on every spawn/respawn).
                if (pack.SAM != null)
                {
                    Material[] samMats = CreateMaterials(
                        shader, new TunnelTexture[] { pack.SAM.Texture }, TextureWrapMode.Repeat, "sam");
                    Mesh samMesh = new Mesh();
                    samMesh.name = "AC5 SAM Mesh";
                    samMesh.indexFormat = IndexFormat.UInt32;
                    samMesh.SetVertices(pack.SAM.Positions);
                    samMesh.SetUVs(0, pack.SAM.Uvs);
                    samMesh.subMeshCount = 1;
                    List<int> samIdx = new List<int>(pack.SAM.Indices.Length * 2);
                    for (int ti = 0; ti + 2 < pack.SAM.Indices.Length; ti += 3)
                    {
                        int a = pack.SAM.Indices[ti];
                        int b = pack.SAM.Indices[ti + 1];
                        int c = pack.SAM.Indices[ti + 2];
                        samIdx.Add(a); samIdx.Add(b); samIdx.Add(c);
                        samIdx.Add(a); samIdx.Add(c); samIdx.Add(b);
                    }
                    samMesh.SetTriangles(samIdx, 0, false);
                    samMesh.RecalculateBounds();
                    aaSystem.SetSamVisual(samMesh, samMats[0]);
                }
                for (int gi = 0; gi < gun.Instances.Length; gi++)
                {
                    GameObject go = new GameObject("AC5 AA Gun " + gi);
                    go.layer = 20;
                    go.transform.SetParent(root.transform, false);
                    go.transform.localPosition = gun.Instances[gi];
                    go.transform.localRotation = Quaternion.Euler(0f, -90f, 0f);
                    MeshFilter mf = go.AddComponent<MeshFilter>();
                    mf.sharedMesh = gunMesh;
                    MeshRenderer mr = go.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = gunMat;
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                    mr.lightProbeUsage = LightProbeUsage.Off;
                    mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    MeshCollider mc = go.AddComponent<MeshCollider>();
                    mc.sharedMesh = gunMesh;
                    mc.convex = false;
                    go.AddComponent<Ac5AAGunHitbox>();
                    aaSystem.AddGun(gi, go, mr, mc, gun.Instances[gi]);
                    aaGunsBuilt++;
                }
            }

            // AC5 SU-47 enemy aircraft flying a fixed track inside the long
            // straight tunnel. They reuse the AA gun system (targeting, firing,
            // network damage/kill sync); any hit destroys them, respawn 30 s.
            if (pack.EnemyPlane != null)
            {
                if (aaSystem == null)
                    aaSystem = root.AddComponent<Ac5AAGunSystem>();
                TunnelEnemyPlane plane = pack.EnemyPlane;
                Material[] planeMats = CreateEnemyPlaneMaterials(plane, shader);
                Mesh planeMesh = new Mesh();
                planeMesh.name = "AC7 F-22A Mesh";
                planeMesh.indexFormat = IndexFormat.UInt32;
                planeMesh.SetVertices(plane.Positions);
                planeMesh.SetUVs(0, plane.Uvs);
                planeMesh.subMeshCount = 1;
                List<int> planeIdx = new List<int>(plane.Indices.Length * 2);
                for (int ti = 0; ti + 2 < plane.Indices.Length; ti += 3)
                {
                    int a = plane.Indices[ti];
                    int b = plane.Indices[ti + 1];
                    int c = plane.Indices[ti + 2];
                    planeIdx.Add(a); planeIdx.Add(b); planeIdx.Add(c);
                    planeIdx.Add(a); planeIdx.Add(c); planeIdx.Add(b);
                }
                planeMesh.SetTriangles(planeIdx, 0, false);
                planeMesh.RecalculateBounds();
                enemyPlanesBuilt = Ac5EnemyAircraft.Create(root, aaSystem, planeMesh, planeMats);
                // 0.13.87: green F-22A ghost using the same F-22A mesh, with
                // no collider and a fully separate transparent material.
                Ac5Ghost ghost = root.AddComponent<Ac5Ghost>();
                ghost.Setup(planeMesh, plane);
            }

            int missileVisuals = 0;
            if (pack.Missile != null && aaSystem != null)
            {
                TunnelMissile msl = pack.Missile;
                Material[] mslMats = CreateMaterials(shader, new TunnelTexture[] { msl.Texture }, TextureWrapMode.Clamp, "mssl");
                Mesh mslMesh = new Mesh();
                mslMesh.name = "AC5 SU-47 Missile Mesh";
                mslMesh.indexFormat = IndexFormat.UInt32;
                mslMesh.SetVertices(msl.Positions);
                mslMesh.SetUVs(0, msl.Uvs);
                mslMesh.subMeshCount = 1;
                List<int> mslIdx = new List<int>(msl.Indices.Length * 2);
                for (int ti = 0; ti + 2 < msl.Indices.Length; ti += 3)
                {
                    int a = msl.Indices[ti];
                    int b = msl.Indices[ti + 1];
                    int c = msl.Indices[ti + 2];
                    mslIdx.Add(a); mslIdx.Add(b); mslIdx.Add(c);
                    mslIdx.Add(a); mslIdx.Add(c); mslIdx.Add(b);
                }
                mslMesh.SetTriangles(mslIdx, 0, false);
                mslMesh.RecalculateBounds();
                aaSystem.SetMissileVisual(mslMesh, mslMats[0]);
                missileVisuals = 1;
            }

            // AC5 Arkbird (White Bird) BOSS. First version: body only, hidden
            // until the host spawns it manually from Gravy. Its own system
            // handles spawning, network state, health and the death animation.
            int bossPartsBuilt = 0;
            int bossVertsBuilt = 0;
            if (pack.Boss != null && pack.Boss.Parts != null && pack.Boss.Parts.Length > 0)
            {
                GameObject bossRoot = new GameObject("AC5 Arkbird BOSS");
                bossRoot.layer = 20;
                bossRoot.transform.SetParent(root.transform, false);
                for (int bi = 0; bi < pack.Boss.Parts.Length; bi++)
                {
                    TunnelBossPart part = pack.Boss.Parts[bi];
                    if (part == null || part.Texture == null || part.Positions == null ||
                        part.Uvs == null || part.Indices == null || part.Indices.Length < 3)
                        continue;
                    Material[] mats = CreateMaterials(shader, new TunnelTexture[] { part.Texture },
                        TextureWrapMode.Clamp, "arkbird");
                    Mesh bossMesh = new Mesh();
                    bossMesh.name = "AC5 Arkbird Mesh " + bi;
                    bossMesh.indexFormat = IndexFormat.UInt32;
                    bossMesh.SetVertices(part.Positions);
                    bossMesh.SetUVs(0, part.Uvs);
                    bossMesh.subMeshCount = 1;
                    List<int> bossIdx = new List<int>(part.Indices.Length * 2);
                    for (int ti = 0; ti + 2 < part.Indices.Length; ti += 3)
                    {
                        int a = part.Indices[ti];
                        int b = part.Indices[ti + 1];
                        int c = part.Indices[ti + 2];
                        bossIdx.Add(a); bossIdx.Add(b); bossIdx.Add(c);
                        bossIdx.Add(a); bossIdx.Add(c); bossIdx.Add(b);
                    }
                    bossMesh.SetTriangles(bossIdx, 0, false);
                    bossMesh.RecalculateBounds();
                    GameObject partGo = new GameObject("AC5 Arkbird Part " + bi);
                    partGo.layer = 20;
                    partGo.transform.SetParent(bossRoot.transform, false);
                    partGo.transform.localPosition = part.Offset;
                    MeshFilter mf = partGo.AddComponent<MeshFilter>();
                    mf.sharedMesh = bossMesh;
                    MeshRenderer mr = partGo.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = mats[0];
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                    mr.lightProbeUsage = LightProbeUsage.Off;
                    mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    MeshCollider mc = partGo.AddComponent<MeshCollider>();
                    mc.sharedMesh = bossMesh;
                    mc.convex = false;
                    bossPartsBuilt++;
                    bossVertsBuilt += part.Positions.Length;
                }
                if (bossPartsBuilt > 0)
                {
                    Ac5ArkbirdHitbox bossHitbox = bossRoot.AddComponent<Ac5ArkbirdHitbox>();
                    Ac5ArkbirdBossSystem bossSystem = root.AddComponent<Ac5ArkbirdBossSystem>();
                    bossSystem.Setup(bossRoot, bossHitbox);
                }
                else
                {
                    UnityEngine.Object.Destroy(bossRoot);
                }
            }

            if (aaSystem != null && Ac5TunnelPlugin.UnitsEnabled != null && !Ac5TunnelPlugin.UnitsEnabled.Value)
                aaSystem.SetUnitsEnabled(false);

            root.AddComponent<Ac5TunnelProbe>();
            root.AddComponent<Ac5Catchup>();
            root.AddComponent<Ac5RaceTeams>();
            // 2026-12-30: user asked to stop the multiplayer version-compat
            // presence handshake (perceived as causing lag). The component is
            // no longer attached, so it registers no broadcasts and sends
            // nothing; the class is kept in Ac5MultiplayerCompat.cs for
            // reference / possible re-enable.
            if (Ac5TunnelPlugin.ClearSky.Value)
                root.AddComponent<Ac5EnvironmentFix>();
            // 0.13.56: first-person HUD view for tunnel flying (Ace-Combat style).
            root.AddComponent<Ac5HudView>();
            root.AddComponent<Ac5TunnelMusic>();
            root.AddComponent<Ac5TunnelMinimap>();
            root.AddComponent<Ac5FlightRecorder>();
            root.AddComponent<Ac5CameraCollisionFix>();
            Ac5TunnelPlugin.Log.LogInfo(
                "[AC5Tunnel] fortress geometry built: objectChunks=" + pack.Chunks.Length +
                " submeshes=" + submeshTotal +
                " objectVertices=" + pack.TotalVertices +
                " objectTriangles=" + pack.TotalTriangles +
                " terrainChunks=" + pack.TerrainChunks.Length +
                " terrainTriangles=" + terrainTriangles +
                " objectTextures=" + pack.Textures.Length +
                " doors=" + doorsBuilt +
                " aaGuns=" + aaGunsBuilt +
                " enemyPlanes=" + enemyPlanesBuilt +
                " missileMesh=" + missileVisuals +
                " bossParts=" + bossPartsBuilt +
                " bossVerts=" + bossVertsBuilt +
                " ground=arena-procedural" +
                " normalTestTriangles=" + normalTestTriangles +
                " wallNormalTestTriangles=" + wallNormalTestTriangles +
                " volumetricShafts=" + volumetricShafts +
                " lampVolumetricCount=" + lampVolumetricCount +
                " shader=" + shader.name +
                " groundShader=" + groundMaterial.shader.name);
            return root;
        }

        private static Material[] CreateMaterials(
            Shader shader, TunnelTexture[] sources, TextureWrapMode wrapMode, string tag)
        {
            Material[] result = new Material[sources.Length];
            for (int i = 0; i < sources.Length; i++)
            {
                TunnelTexture src = sources[i];
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                tex.name = "AC5 " + src.Name;
                tex.LoadImage(src.Png);
                tex.wrapMode = wrapMode;
                tex.filterMode = FilterMode.Trilinear;
                tex.anisoLevel = 8;
                tex.Apply(true, false);

                Material mat = new Material(shader);
                mat.name = "AC5 " + tag + " " + src.Name;
                mat.mainTexture = tex;
                mat.color = Color.white;
                result[i] = mat;
            }
            return result;
        }

        // 0.13.42: AC7 F-22A enemy planes use URP/Lit so the raw AC7 diffuse
        // maps get real scene lighting and the shared AC7 normal map (00_N)
        // adds surface detail. The old AC5 SU-47 textures were pre-lit; the
        // AC7 D maps are albedo and looked flat under the unlit tunnel
        // shader. [EnemyPlane] Lit=false falls back to the old unlit path.
        private static Material[] CreateEnemyPlaneMaterials(
            TunnelEnemyPlane plane, Shader unlit)
        {
            Shader lit = FindLitShader();
            if (lit == null || !Ac5Params.B("EnemyPlane", "Lit", true))
                return CreateMaterials(unlit, plane.Textures, TextureWrapMode.Clamp, "f22a");
            float metallic = Ac5Params.F("EnemyPlane", "Metallic", 0.25f);
            float smoothness = Ac5Params.F("EnemyPlane", "Smoothness", 0.35f);
            float bump = Ac5Params.F("EnemyPlane", "BumpScale", 1.0f);
            Texture2D normal = null;
            try
            {
                if (plane.Normal != null)
                {
                    normal = new Texture2D(2, 2, TextureFormat.RGBA32, true, true);
                    normal.name = "AC7 F-22A Normal";
                    if (normal.LoadImage(plane.Normal.Png, true))
                    {
                        normal.wrapMode = TextureWrapMode.Clamp;
                        normal.filterMode = FilterMode.Trilinear;
                        normal.anisoLevel = 8;
                        normal.Apply(true, false);
                    }
                    else
                    {
                        normal = null;
                    }
                }
            }
            catch { normal = null; }
            Material[] result = new Material[plane.Textures.Length];
            for (int i = 0; i < plane.Textures.Length; i++)
            {
                TunnelTexture src = plane.Textures[i];
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                tex.name = "AC5 f22a " + src.Name;
                tex.LoadImage(src.Png);
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Trilinear;
                tex.anisoLevel = 8;
                tex.Apply(true, false);
                Material mat = new Material(lit);
                mat.name = "AC7 F-22A " + src.Name;
                mat.SetTexture("_BaseMap", tex);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", smoothness);
                mat.mainTexture = tex;
                mat.color = Color.white;
                if (normal != null && mat.HasProperty("_BumpMap"))
                {
                    mat.SetTexture("_BumpMap", normal);
                    if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", bump);
                    mat.EnableKeyword("_NORMALMAP");
                }
                if (mat.HasProperty("_SpecularHighlights")) mat.SetFloat("_SpecularHighlights", 1f);
                if (mat.HasProperty("_EnvironmentReflections")) mat.SetFloat("_EnvironmentReflections", 0.3f);
                result[i] = mat;
            }
            return result;
        }

        private static int TerrainSubdiv { get { return Ac5Params.I("Terrain", "TerrainSubdiv", 4); } }
        private static float TerrainUVTile { get { return Ac5Params.F("Terrain", "TerrainUVTile", 2048f); } }

        private static int BuildTerrainChunk(
            GameObject root, TunnelTerrainChunk tc, Material groundMaterial, Material landAtlasMaterial)
        {
            const int side = 33;
            const float cell = 256f;
            float uvTile = TerrainUVTile;
            float x0 = -65536f + tc.Px * 8192f;
            float z0 = -65536f + tc.Py * 8192f;
            // City chunks (z >= 24576, i.e. Py >= 11) use the original AC5
            // ground tiles; everything south of them keeps the grass ground.
            bool cityAtlas = landAtlasMaterial != null && tc.Py >= 11;

            List<Vector3> positions = new List<Vector3>(side * side);
            List<Vector2> uvs = new List<Vector2>(side * side);
            for (int hy = 0; hy < side; hy++)
            {
                for (int hx = 0; hx < side; hx++)
                {
                    int i = hy * side + hx;
                    float x = x0 + hx * cell;
                    float z = z0 + hy * cell;
                    positions.Add(new Vector3(x, tc.Heights[i] * 20f, z));
                    uvs.Add(new Vector2(x / uvTile, z / uvTile));
                }
            }

            List<int> indices = new List<int>(32 * 32 * 6);
            int triangles = 0;
            for (int hy = 0; hy < 32; hy++)
            {
                for (int hx = 0; hx < 32; hx++)
                {
                    if (IsTunnelOpeningCell(tc.Px * 32 + hx, tc.Py * 32 + hy))
                    {
                        // Cut only the tunnel-wide slot in these cells. Previously
                        // the whole 256 m terrain cell was removed; from outside
                        // that left a huge rectangular sky hole above the portal.
                        // Rebuild the rest of the cell at source heights so the
                        // hill closes around the narrow tunnel opening.
                        triangles += AddPortalFiller(
                            positions, uvs, indices, tc, hx, hy, x0, z0, cell, uvTile);
                        continue;
                    }
                    int i00 = hy * side + hx;
                    int i10 = i00 + 1;
                    int i01 = i00 + side;
                    int i11 = i01 + 1;
                    indices.Add(i00); indices.Add(i01); indices.Add(i10);
                    indices.Add(i10); indices.Add(i01); indices.Add(i11);
                    triangles += 2;
                }
            }

            Mesh colliderMesh = new Mesh();
            colliderMesh.name = "AC5 Terrain Collider " + tc.Px + "_" + tc.Py;
            colliderMesh.indexFormat = IndexFormat.UInt32;
            colliderMesh.SetVertices(positions);
            colliderMesh.SetUVs(0, uvs);
            colliderMesh.subMeshCount = 1;
            colliderMesh.SetTriangles(indices, 0, false);
            colliderMesh.RecalculateBounds();
            Mesh visualMesh = BuildVisualTerrainMesh(tc, x0, z0, cell, uvTile, cityAtlas);

            GameObject go = new GameObject("AC5 Terrain " + tc.Px + "_" + tc.Py);
            go.layer = 20;
            go.transform.SetParent(root.transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = visualMesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = cityAtlas ? landAtlasMaterial : groundMaterial;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            MeshCollider mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = colliderMesh;
            mc.convex = false;
            return visualMesh.triangles.Length / 3;
        }

        // Visual terrain: 4x subdivided (64 m) Catmull-Rom heights + smooth
        // normals. The collision mesh above keeps the original 256 m grid so
        // physics/load cost is unchanged.
        private static Mesh BuildVisualTerrainMesh(
            TunnelTerrainChunk tc, float x0, float z0, float cell, float uvTile, bool cityAtlas)
        {
            const int side = 33;
            int sub = TerrainSubdiv;
            int dside = 32 * sub + 1;
            float fineCell = cell / sub;
            float[] heights = new float[side * side];
            for (int i = 0; i < heights.Length; i++)
                heights[i] = tc.Heights[i] * 20f;

            float[][] rowX = new float[side][];
            int gx, gy;
            for (int r = 0; r < side; r++)
            {
                rowX[r] = new float[dside];
                for (gx = 0; gx < dside; gx++)
                {
                    float sxPos = gx / (float)sub;
                    int ix = Mathf.Min(Mathf.FloorToInt(sxPos), 31);
                    float t = sxPos - ix;
                    float p0 = heights[r * side + Mathf.Max(0, ix - 1)];
                    float p1 = heights[r * side + ix];
                    float p2 = heights[r * side + Mathf.Min(32, ix + 1)];
                    float p3 = heights[r * side + Mathf.Min(32, ix + 2)];
                    rowX[r][gx] = CatmullRom(p0, p1, p2, p3, t);
                }
            }

            List<Vector3> positions = new List<Vector3>(dside * dside);
            List<Vector2> uvs = new List<Vector2>(dside * dside);
            for (gy = 0; gy < dside; gy++)
            {
                float szPos = gy / (float)sub;
                int iz = Mathf.Min(Mathf.FloorToInt(szPos), 31);
                float t = szPos - iz;
                int i0 = Mathf.Max(0, iz - 1);
                int i1 = iz;
                int i2 = Mathf.Min(32, iz + 1);
                int i3 = Mathf.Min(32, iz + 2);
                float z = z0 + gy * fineCell;
                for (gx = 0; gx < dside; gx++)
                {
                    float y = CatmullRom(rowX[i0][gx], rowX[i1][gx], rowX[i2][gx], rowX[i3][gx], t);
                    float x = x0 + gx * fineCell;
                    positions.Add(new Vector3(x, y, z));
                    if (cityAtlas)
                        uvs.Add(TerrainAtlasUV(tc, x0, z0, x, z));
                    else
                        uvs.Add(new Vector2(x / uvTile, z / uvTile));
                }
            }

            List<int> indices = new List<int>(32 * 32 * sub * sub * 6);
            for (int sy = 0; sy < 32; sy++)
            {
                for (int sx = 0; sx < 32; sx++)
                {
                    if (IsTunnelOpeningCell(tc.Px * 32 + sx, tc.Py * 32 + sy))
                    {
                        AddPortalFiller(positions, uvs, indices, tc, sx, sy, x0, z0, cell, uvTile);
                        continue;
                    }
                    for (int vy = 0; vy < sub; vy++)
                    {
                        for (int vx = 0; vx < sub; vx++)
                        {
                            int gx0 = sx * sub + vx;
                            int gy0 = sy * sub + vy;
                            int i00 = gy0 * dside + gx0;
                            int i10 = i00 + 1;
                            int i01 = i00 + dside;
                            int i11 = i01 + 1;
                            indices.Add(i00); indices.Add(i01); indices.Add(i10);
                            indices.Add(i10); indices.Add(i01); indices.Add(i11);
                        }
                    }
                }
            }

            Mesh mesh = new Mesh();
            mesh.name = "AC5 Terrain Visual " + tc.Px + "_" + tc.Py;
            mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(positions);
            mesh.SetUVs(0, uvs);
            mesh.subMeshCount = 1;
            mesh.SetTriangles(indices, 0, false);
            mesh.RecalculateBounds();
            mesh.RecalculateNormals();
            return mesh;
        }

        // Original AC5 ground atlas (land000, 1024x1024): 15x15 tiles of 64 px
        // with 4 px padding (68 px pitch, first tile at 3,3). Each terrain tile
        // covers 512 m (2x2 source height cells). Used for the city chunks so
        // the city sits on the original AC5 ground instead of bright grass.
        private static Vector2 TerrainAtlasUV(TunnelTerrainChunk tc, float x0, float z0, float x, float z)
        {
            float tx = (x - x0) / 512f;
            float tz = (z - z0) / 512f;
            int col = Mathf.Clamp(Mathf.FloorToInt(tx), 0, 15);
            int row = Mathf.Clamp(Mathf.FloorToInt(tz), 0, 15);
            int tile = tc.Tiles[(row * 16 + col) * 2];
            float fx = Mathf.Clamp01(tx - col);
            float fz = Mathf.Clamp01(tz - row);
            int ac = tile % 15;
            int ar = tile / 15;
            float u0 = (3f + ac * 68f) / 1024f;
            float vTop = 1f - (3f + ar * 68f) / 1024f;
            const float size = 64f / 1024f;
            return new Vector2(u0 + fx * size, vTop - fz * size);
        }

        private static float CatmullRom(float p0, float p1, float p2, float p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * ((2f * p1) + (-p0 + p2) * t +
                (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
                (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        private static int AddPortalFiller(
            List<Vector3> positions, List<Vector2> uvs, List<int> indices,
            TunnelTerrainChunk tc, int hx, int hy, float x0, float z0,
            float cell, float uvTile)
        {
            const int side = 33;
            const int subdiv = 16;
            float sub = cell / subdiv;
            int i00 = hy * side + hx;
            float h00 = tc.Heights[i00] * 20f;
            float h10 = tc.Heights[i00 + 1] * 20f;
            float h01 = tc.Heights[i00 + side] * 20f;
            float h11 = tc.Heights[i00 + side + 1] * 20f;
            float cellX = x0 + hx * cell;
            float cellZ = z0 + hy * cell;
            int added = 0;
            // Height of the lowered "trench" terrain used instead of leaving a
            // hole in the hillside at the tunnel slots. It is below every portal
            // floor (portal floors are 1087..1120), so it never blocks the tube
            // but also never lets sky show through the ground.
            const float cutHeight = 1040f;
            for (int sz = 0; sz < subdiv; sz++)
            {
                for (int sx = 0; sx < subdiv; sx++)
                {
                    float centerX = cellX + (sx + 0.5f) * sub;
                    float centerZ = cellZ + (sz + 0.5f) * sub;
                    bool slotX = centerX >= TunnelInteriorMinX && centerX <= TunnelInteriorMaxX;
                    // North: keep the existing slot cut through the north hall
                    // cell. South: only the terrain under the portal hood
                    // (z -51200..-50629, objects 332/331) would cut through the
                    // tunnel interior, so only that part is lowered. Behind the
                    // hood (z > -50629) the source hillside is restored and
                    // covers the tunnel vault again, sealing the old open pit.
                    // End the slot a little inside the hood (z -50656) so the
                    // restored hillside overlaps the hood's rear edge instead of
                    // leaving a thin sky slit between hood top and terrain.
                    bool cut = slotX && (cellZ > 0f || centerZ <= -50656f);
                    float u0 = sx / (float)subdiv;
                    float u1 = (sx + 1) / (float)subdiv;
                    float v0 = sz / (float)subdiv;
                    float v1 = (sz + 1) / (float)subdiv;
                    int b = positions.Count;
                    if (cut)
                    {
                        // Keep the whole cut flat at y=1040. (A previous attempt
                        // ramped the last row up to the restored hillside; that
                        // ramp crossed the tunnel bore and blocked the mouth.)
                        AddFlatFillerVertex(positions, uvs, cellX, cellZ, cell, uvTile, u0, v0, cutHeight);
                        AddFlatFillerVertex(positions, uvs, cellX, cellZ, cell, uvTile, u1, v0, cutHeight);
                        AddFlatFillerVertex(positions, uvs, cellX, cellZ, cell, uvTile, u0, v1, cutHeight);
                        AddFlatFillerVertex(positions, uvs, cellX, cellZ, cell, uvTile, u1, v1, cutHeight);
                    }
                    else
                    {
                        AddFillerVertex(positions, uvs, cellX, cellZ, cell, uvTile, u0, v0, h00, h10, h01, h11);
                        AddFillerVertex(positions, uvs, cellX, cellZ, cell, uvTile, u1, v0, h00, h10, h01, h11);
                        AddFillerVertex(positions, uvs, cellX, cellZ, cell, uvTile, u0, v1, h00, h10, h01, h11);
                        AddFillerVertex(positions, uvs, cellX, cellZ, cell, uvTile, u1, v1, h00, h10, h01, h11);
                    }
                    indices.Add(b); indices.Add(b + 2); indices.Add(b + 1);
                    indices.Add(b + 1); indices.Add(b + 2); indices.Add(b + 3);
                    added += 2;
                }
            }
            if (cellZ < 0f)
            {
                // Seal the sides/front of the south cut cavity with vertical
                // skirts from the lowered strip (1040) up to the source terrain;
                // otherwise the groove under the hillside edge can be entered
                // sideways / from under the facade.
                const float xl = -8848f;
                const float xr = -8720f;
                const float zb = -51200f;
                const float ze = -50656f;
                float zs = Mathf.Max(cellZ, zb);
                float zEnd = Mathf.Min(cellZ + cell, ze);
                if (zEnd > zs + 0.1f)
                {
                    float uL = (xl - cellX) / cell;
                    float uR = (xr - cellX) / cell;
                    int steps = Mathf.Max(1, Mathf.RoundToInt((zEnd - zs) / 16f));
                    float dz = (zEnd - zs) / steps;
                    for (int k = 0; k < steps; k++)
                    {
                        float zA = zs + k * dz;
                        float zB = zA + dz;
                        float vA = (zA - cellZ) / cell;
                        float vB = (zB - cellZ) / cell;
                        float hla = FillerHeightAt(uL, vA, h00, h10, h01, h11);
                        float hlb = FillerHeightAt(uL, vB, h00, h10, h01, h11);
                        float hra = FillerHeightAt(uR, vA, h00, h10, h01, h11);
                        float hrb = FillerHeightAt(uR, vB, h00, h10, h01, h11);
                        AddVerticalQuadX(positions, uvs, indices, xl, zA, zB, hla, hlb, cutHeight, uvTile);
                        AddVerticalQuadX(positions, uvs, indices, xr, zA, zB, hra, hrb, cutHeight, uvTile);
                        added += 8;
                    }
                }
                if (cellZ <= zb + 0.5f)
                {
                    for (int k = 0; k < 8; k++)
                    {
                        float xA = xl + k * 16f;
                        float xB = xA + 16f;
                        float uA = (xA - cellX) / cell;
                        float uB = (xB - cellX) / cell;
                        float ha = FillerHeightAt(uA, 0f, h00, h10, h01, h11);
                        float hb = FillerHeightAt(uB, 0f, h00, h10, h01, h11);
                        AddVerticalQuadZ(positions, uvs, indices, zb, xA, xB, ha, hb, cutHeight, uvTile);
                        added += 4;
                    }
                }
                // Rear seam: connect the hood roof top (1248.7 -> 1249) to the
                // restored hillside at z=-50656, only above the tunnel roof so
                // the bore stays passable.
                if (cellZ <= ze + 0.5f && cellZ + cell > ze + 0.5f)
                {
                    float vB = (ze - cellZ) / cell;
                    for (int k = 0; k < 8; k++)
                    {
                        float xA = xl + k * 16f;
                        float xB = xA + 16f;
                        float uA = (xA - cellX) / cell;
                        float uB = (xB - cellX) / cell;
                        float ha = FillerHeightAt(uA, vB, h00, h10, h01, h11);
                        float hb = FillerHeightAt(uB, vB, h00, h10, h01, h11);
                        AddVerticalQuadZ(positions, uvs, indices, ze, xA, xB, ha, hb, 1249f, uvTile);
                        added += 4;
                    }
                }
            }
            return added;
        }

        private static void AddVerticalQuadX(
            List<Vector3> positions, List<Vector2> uvs, List<int> indices,
            float x, float z0, float z1, float h0, float h1, float bottom, float uvTile)
        {
            int b = positions.Count;
            positions.Add(new Vector3(x, bottom, z0));
            positions.Add(new Vector3(x, bottom, z1));
            positions.Add(new Vector3(x, h0, z0));
            positions.Add(new Vector3(x, h1, z1));
            for (int i = 0; i < 4; i++)
            {
                Vector3 p = positions[b + i];
                uvs.Add(new Vector2(p.x / uvTile, p.z / uvTile));
            }
            indices.Add(b); indices.Add(b + 1); indices.Add(b + 2);
            indices.Add(b + 1); indices.Add(b + 3); indices.Add(b + 2);
            indices.Add(b); indices.Add(b + 2); indices.Add(b + 1);
            indices.Add(b + 1); indices.Add(b + 2); indices.Add(b + 3);
        }

        private static void AddVerticalQuadZ(
            List<Vector3> positions, List<Vector2> uvs, List<int> indices,
            float z, float x0, float x1, float h0, float h1, float bottom, float uvTile)
        {
            int b = positions.Count;
            positions.Add(new Vector3(x0, bottom, z));
            positions.Add(new Vector3(x1, bottom, z));
            positions.Add(new Vector3(x0, h0, z));
            positions.Add(new Vector3(x1, h1, z));
            for (int i = 0; i < 4; i++)
            {
                Vector3 p = positions[b + i];
                uvs.Add(new Vector2(p.x / uvTile, p.z / uvTile));
            }
            indices.Add(b); indices.Add(b + 1); indices.Add(b + 2);
            indices.Add(b + 1); indices.Add(b + 3); indices.Add(b + 2);
            indices.Add(b); indices.Add(b + 2); indices.Add(b + 1);
            indices.Add(b + 1); indices.Add(b + 2); indices.Add(b + 3);
        }

        private static void AddFlatFillerVertex(
            List<Vector3> positions, List<Vector2> uvs,
            float cellX, float cellZ, float cell, float uvTile,
            float u, float v, float height)
        {
            float x = cellX + u * cell;
            float z = cellZ + v * cell;
            positions.Add(new Vector3(x, height, z));
            uvs.Add(new Vector2(x / uvTile, z / uvTile));
        }

        private static void AddFillerVertex(
            List<Vector3> positions, List<Vector2> uvs,
            float cellX, float cellZ, float cell, float uvTile,
            float u, float v, float h00, float h10, float h01, float h11)
        {
            float h = FillerHeightAt(u, v, h00, h10, h01, h11);
            float x = cellX + u * cell;
            float z = cellZ + v * cell;
            positions.Add(new Vector3(x, h, z));
            uvs.Add(new Vector2(x / uvTile, z / uvTile));
        }

        private static float FillerHeightAt(float u, float v, float h00, float h10, float h01, float h11)
        {
            return Mathf.Lerp(
                Mathf.Lerp(h00, h10, u),
                Mathf.Lerp(h01, h11, u),
                v);
        }

        private static bool IsTunnelOpeningCell(int ix, int iy)
        {
            // South portal: z -51200..-50432. North exit: z 23296..23552.
            if (ix != 221)
                return false;
            // North: the roofed approach hall in front of the exit
            // (z 23552..24064, object298) still has flat source terrain
            // (y = 1120, the tunnel floor level) in front of the tunnel
            // floor, so the outer 512 m of the hall floor showed grass
            // instead of the floor. Cut those rows with the same portal
            // trench logic as the exit row; BuildNorthHallFloor restores
            // the source floor quad that the pack's coplanar filter dropped.
            return (iy >= 56 && iy <= 58) || (iy >= 347 && iy <= 349);
        }

        // The pack builder drops faces that lie exactly on the source terrain
        // (to avoid z-fighting). The north portal hall floor (object298,
        // material07/tex007, z 23552..24064, y = 1120) was dropped that way,
        // so after the terrain slot was cut the floor would show a hole.
        // Rebuild that one source quad here (same corners and UVs, tex007) so
        // the tunnel floor runs all the way to the entrance, with collision.
        private static void BuildNorthHallFloor(GameObject root, Material[] objectMaterials)
        {
            TunnelPack pack = Ac5TunnelPlugin.Pack;
            if (pack == null || objectMaterials == null || objectMaterials.Length == 0)
                return;
            int matIndex = -1;
            for (int i = 0; i < pack.Textures.Length && i < objectMaterials.Length; i++)
            {
                if (pack.Textures[i].Name == "tex007")
                {
                    matIndex = i;
                    break;
                }
            }
            if (matIndex < 0)
                return;

            Mesh mesh = new Mesh();
            mesh.name = "AC5 North Hall Floor";
            mesh.SetVertices(new List<Vector3>
            {
                new Vector3(-8830.32f, 1120f, 24064f),
                new Vector3(-8739.81f, 1120f, 24064f),
                new Vector3(-8739.81f, 1120f, 23552f),
                new Vector3(-8830.32f, 1120f, 23552f)
            });
            mesh.SetUVs(0, new List<Vector2>
            {
                new Vector2(0.751322f, 1f),
                new Vector2(1.001320f, 1f),
                new Vector2(1.001320f, -0.5f),
                new Vector2(0.751321f, -0.5f)
            });
            // Both windings: the object shader is single-sided Unlit/Texture.
            mesh.SetTriangles(new int[] { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 }, 0, false);
            mesh.RecalculateBounds();
            mesh.RecalculateNormals();

            GameObject go = new GameObject("AC5 North Hall Floor");
            go.layer = 20;
            go.transform.SetParent(root.transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = objectMaterials[matIndex];
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            MeshCollider mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;
            mc.convex = false;
        }

        private static Material CreateLandAtlasMaterial(Shader shader, TunnelTexture src)
        {
            Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            tex.name = "AC5 " + src.Name;
            tex.LoadImage(src.Png);
            // The original PS2 land atlas is stored very dark (used tiles
            // average ~0.05) compared with our grass ground (~0.25), which
            // made the city ground look black. Lift it with a gamma curve
            // (sqrt) so the city reads as ground instead of a black hole.
            try
            {
                Color32[] px = tex.GetPixels32();
                for (int i = 0; i < px.Length; i++)
                {
                    Color32 c = px[i];
                    px[i] = new Color32(
                        (byte)Mathf.Min(255, (int)(Mathf.Sqrt(c.r / 255f) * 255f + 0.5f)),
                        (byte)Mathf.Min(255, (int)(Mathf.Sqrt(c.g / 255f) * 255f + 0.5f)),
                        (byte)Mathf.Min(255, (int)(Mathf.Sqrt(c.b / 255f) * 255f + 0.5f)),
                        c.a);
                }
                tex.SetPixels32(px);
                tex.Apply(true, false);
            }
            catch { }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Material mat = new Material(shader);
            mat.name = "AC5 Original Land Atlas";
            mat.mainTexture = tex;
            mat.color = Color.white;
            if (mat.HasProperty("_BaseMap"))
                mat.SetTexture("_BaseMap", tex);
            if (mat.HasProperty("_BaseColor"))
                mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_Metallic"))
                mat.SetFloat("_Metallic", 0f);
            if (mat.HasProperty("_Smoothness"))
                mat.SetFloat("_Smoothness", 0f);
            if (mat.HasProperty("_Glossiness"))
                mat.SetFloat("_Glossiness", 0f);
            if (mat.HasProperty("_SpecularHighlights"))
                mat.SetFloat("_SpecularHighlights", 0f);
            if (mat.HasProperty("_EnvironmentReflections"))
                mat.SetFloat("_EnvironmentReflections", 0f);
            return mat;
        }

        private static Material CreateArenaGroundMaterial(Shader shader)
        {
            Texture2D tex = LoadResourceTexture("ground_albedo.png", false);
            Texture2D normal = LoadResourceTexture("ground_normal.png", true);
            if (tex == null)
                tex = CreateProceduralGroundTexture();
            tex.name = "AC5 Arena Ground";
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = 8;
            if (normal != null)
            {
                normal.name = "AC5 Arena Ground Normal";
                normal.wrapMode = TextureWrapMode.Repeat;
                normal.filterMode = FilterMode.Trilinear;
                normal.anisoLevel = 8;
            }

            Material mat = new Material(shader);
            mat.name = "AC5 Arena Ground";
            mat.mainTexture = tex;
            mat.color = Color.white;
            if (mat.HasProperty("_BaseMap"))
                mat.SetTexture("_BaseMap", tex);
            if (mat.HasProperty("_BaseColor"))
                mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_Metallic"))
                mat.SetFloat("_Metallic", 0f);
            if (mat.HasProperty("_Smoothness"))
                mat.SetFloat("_Smoothness", 0f);
            if (mat.HasProperty("_Glossiness"))
                mat.SetFloat("_Glossiness", 0f);
            if (mat.HasProperty("_SpecularHighlights"))
                mat.SetFloat("_SpecularHighlights", 0f);
            if (mat.HasProperty("_EnvironmentReflections"))
                mat.SetFloat("_EnvironmentReflections", 0f);
            if (normal != null && mat.HasProperty("_BumpMap"))
            {
                mat.SetTexture("_BumpMap", normal);
                if (mat.HasProperty("_BumpScale"))
                    mat.SetFloat("_BumpScale", 0.8f);
                mat.EnableKeyword("_NORMALMAP");
            }
            return mat;
        }

        // 0.13.26: ground textures are loaded from the external resource
        // package (<plugin dir>\resources\ground_albedo.png etc.).
        private static Texture2D LoadResourceTexture(string fileName, bool linear)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(Ac5TunnelPlugin.ResourcePath(fileName));
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear);
                if (!tex.LoadImage(bytes, true))
                    return null;
                return tex;
            }
            catch
            {
                return null;
            }
        }

        private static Texture2D CreateProceduralGroundTexture()
        {
            const int size = 256;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
            Color32[] pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;
                    float v = (y + 0.5f) / size;
                    float broad = TileNoise(u, v, 4, 101);
                    float mid = TileNoise(u, v, 9, 211);
                    float fine = TileNoise(u, v, 23, 307);
                    float n = broad * 0.55f + mid * 0.30f + fine * 0.15f;
                    float t = Mathf.SmoothStep(0f, 1f, n);
                    Color c = Color.Lerp(new Color(0.17f, 0.23f, 0.11f), new Color(0.36f, 0.42f, 0.23f), t);
                    float dry = Mathf.SmoothStep(0.55f, 0.78f, TileNoise(u, v, 6, 409));
                    c = Color.Lerp(c, new Color(0.39f, 0.35f, 0.24f), dry * 0.28f);
                    float shade = 0.92f + 0.16f * fine;
                    pixels[y * size + x] = new Color(
                        Mathf.Clamp01(c.r * shade), Mathf.Clamp01(c.g * shade),
                        Mathf.Clamp01(c.b * shade), 1f);
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(true, false);
            return tex;
        }

        private static Shader FindLitShader()
        {
            string[] names = { "Universal Render Pipeline/Lit", "Universal Render Pipeline/Simple Lit" };
            for (int i = 0; i < names.Length; i++)
            {
                Shader shader = Shader.Find(names[i]);
                if (shader != null)
                    return shader;
            }
            return null;
        }

        private static float TileNoise(float u, float v, int period, int seed)
        {
            float x = u * period;
            float y = v * period;
            int x0 = Mathf.FloorToInt(x);
            int y0 = Mathf.FloorToInt(y);
            float fx = x - x0;
            float fy = y - y0;
            fx = fx * fx * (3f - 2f * fx);
            fy = fy * fy * (3f - 2f * fy);
            int xa = ((x0 % period) + period) % period;
            int ya = ((y0 % period) + period) % period;
            int xb = (xa + 1) % period;
            int yb = (ya + 1) % period;
            float a00 = Hash01(xa, ya, seed);
            float a10 = Hash01(xb, ya, seed);
            float a01 = Hash01(xa, yb, seed);
            float a11 = Hash01(xb, yb, seed);
            return Mathf.Lerp(
                Mathf.Lerp(a00, a10, fx),
                Mathf.Lerp(a01, a11, fx),
                fy);
        }

        private static float Hash01(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
                h = (h ^ (h >> 13)) * 1274126177u;
                h = h ^ (h >> 16);
                return (h & 0xFFFFFFu) / 16777215f;
            }
        }

        private static Shader FindShader()
        {
            string[] names = { "Unlit/Texture", "Legacy Shaders/Unlit/Texture", "Sprites/Default", "UI/Default" };
            for (int i = 0; i < names.Length; i++)
            {
                Shader shader = Shader.Find(names[i]);
                if (shader != null)
                    return shader;
            }
            return null;
        }
    }

    // Moves the original tunnel door leaves on the local player's approach.
    // Mode 0 (remaining dual-lane high-low-bar leaves) close only when exactly
    // one fast aircraft is within Mode0GroupRadius (200 m) of the gate (a
    // group of two or more keeps the gate open); mode 1 (standalone automatic
    // doors + the single-lane leaves incl. the south/north end gates) rest
    // closed and open on approach (any player or enemy aircraft).
    internal sealed class Ac5DoorController : MonoBehaviour
    {
        private sealed class DoorRuntime
        {
            public Transform Transform;
            public MeshRenderer Renderer;
            public TunnelDoor Data;
            public float OpenFac;   // 0 = closed (blocking tube), 1 = lifted open
            public bool Engaged;
        }

        private readonly List<DoorRuntime> _doors = new List<DoorRuntime>();
        private readonly List<Vector3> _triggerPointsFast = new List<Vector3>();
        private readonly List<float> _triggerSpeedsFast = new List<float>();
        private readonly List<Vector3> _triggerPointsAny = new List<Vector3>();
        private readonly List<Vector3> _triggerPointsAircraft = new List<Vector3>();
        private readonly List<Vector3> _triggerPointsEnemy = new List<Vector3>();
        private bool _networkControlled;
        private bool _warned;
        private int _lastSourceSignature = -1;
        // 0.13.93: Mode0EnterDistance/Mode0ExitDistance are upper caps for the
        // speed-scaled thresholds. Mode0EnterSeconds/Mode0ExitSeconds give the
        // time-to-gate lead and trailing release used for each target speed.
        private static float Mode0EnterDistance { get { return Ac5Params.F("Doors", "Mode0EnterDistance", 120f); } }
        private static float Mode0ExitDistance { get { return Ac5Params.F("Doors", "Mode0ExitDistance", 200f); } }
        private static float Mode0GroupRadius { get { return Ac5Params.F("Doors", "Mode0GroupRadius", 200f); } }
        private static float Mode0EnemyOpenDistance { get { return Ac5Params.F("Doors", "Mode0EnemyOpenDistance", 2500f); } }
        private static float Mode1EnterDistance { get { return Ac5Params.F("Doors", "Mode1EnterDistance", 1200f); } }
        private static float Mode1ExitDistance { get { return Ac5Params.F("Doors", "Mode1ExitDistance", 1600f); } }
        // 0.13.93: mode-0 start/stop distances are time-based so a slow aircraft
        // does not trigger the gate while it is still far from the doorway.
        // The old fixed distances remain as maximum caps.
        private static float Mode0EnterSeconds { get { return Ac5Params.F("Doors", "Mode0EnterSeconds", 0.5f); } }
        private static float Mode0ExitSeconds { get { return Ac5Params.F("Doors", "Mode0ExitSeconds", 0.8f); } }

        internal void AddDoor(Transform t, TunnelDoor data, MeshRenderer renderer)
        {
            DoorRuntime d = new DoorRuntime();
            d.Transform = t;
            d.Renderer = renderer;
            d.Data = data;
            d.OpenFac = data.Mode == 1 ? 0f : 1f;
            d.Engaged = false;
            t.localPosition = new Vector3(data.ClosedOffsetX, d.OpenFac * data.OpenLiftY, 0f);
            _doors.Add(d);
        }

        // Host-authoritative sync: On non-server clients the door logic is
        // disabled and OpenFac comes from the host's Ac5SyncMsg (20 Hz).
        internal void SetNetworkControlled(bool value)
        {
            _networkControlled = value;
        }

        internal void CollectOpenFactor(List<float> data)
        {
            for (int i = 0; i < _doors.Count; i++)
                data.Add(_doors[i].OpenFac);
        }

        internal void ApplyOpenFactor(float[] data)
        {
            if (data == null)
                return;
            int n = Mathf.Min(_doors.Count, data.Length);
            for (int i = 0; i < n; i++)
            {
                DoorRuntime d = _doors[i];
                d.OpenFac = Mathf.Clamp01(data[i]);
                Vector3 local = d.Transform.localPosition;
                float wantX = d.Data.ClosedOffsetX;
                float wantY = d.OpenFac * d.Data.OpenLiftY;
                if (!Mathf.Approximately(local.x, wantX) || !Mathf.Approximately(local.y, wantY))
                {
                    local.x = wantX;
                    local.y = wantY;
                    d.Transform.localPosition = local;
                }
            }
        }

        // Tunnel interior volume in arena-local (m27a source) coordinates: the
        // tube with its lateral shifts plus the wider gate halls and portal
        // structures. Anything outside this box (city, open sky above the
        // mountain, offshore approach) must not affect doors.
        private static bool IsInsideTunnel(Vector3 local)
        {
            if (local.z < -51200f || local.z > 23560f)
                return false;
            if (local.x < -9900f || local.x > -7800f)
                return false;
            if (local.y < 200f || local.y > 1300f)
                return false;
            return true;
        }

        private void Update()
        {
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null)
                    return;
                if (_networkControlled)
                    return;

                // Multiplayer sync: every client evaluates the same replicated
                // players. Two source sets are built, all restricted to players
                // inside the tunnel volume:
                //   fastAircraft  (speed > 60 m/s)  -> close-on-approach mode 0
                //   anyAircraft + on-foot avatars   -> open-on-approach mode 1
                // So walking players can still open ordinary automatic doors,
                // but only fast aircraft can make the high-low-bar gates close.
                // Mode 0 uses the nearest fast aircraft's tunnel speed to scale
                // its enter/exit distances. It also counts every aircraft
                // within Mode0GroupRadius of the gate: two or more nearby
                // (including slow propellers) keep the gate open so nobody is
                // trapped in the doorway.
                // All positions are floating-origin scene coordinates, the same
                // space as transform.TransformPoint below.
                _triggerPointsFast.Clear();
                _triggerSpeedsFast.Clear();
                _triggerPointsAny.Clear();
                _triggerPointsAircraft.Clear();
                int fastCount = 0;
                int slowAircraftCount = 0;
                int outsideCount = 0;
                int onFootCount = 0;
                IReadOnlyList<FlightScenePlayer> players = scene.AllPlayers;
                int playerCount = players != null ? players.Count : 0;
                for (int pi = 0; pi < playerCount; pi++)
                {
                    FlightScenePlayer player = players[pi];
                    if (player == null || player.NetworkPlayer == null || player.NetworkPlayer.IsNPC)
                        continue;
                    Assets.Scripts.Craft.AircraftScript ac = player.Aircraft;
                    if (ac != null && ac.gameObject != null && ac.gameObject.activeInHierarchy && !ac.CriticallyDamaged)
                    {
                        Vector3 localPos = transform.InverseTransformPoint(ac.Position);
                        if (!IsInsideTunnel(localPos))
                        {
                            outsideCount++;
                        }
                        else
                        {
                            _triggerPointsAny.Add(ac.Position);
                            _triggerPointsAircraft.Add(ac.Position);
                            Vector3 localVelocity = transform.InverseTransformDirection(ac.Velocity);
                            if (ac.Velocity.magnitude > 60f)
                            {
                                _triggerPointsFast.Add(ac.Position);
                                _triggerSpeedsFast.Add(Mathf.Abs(localVelocity.z));
                                fastCount++;
                            }
                            else
                            {
                                slowAircraftCount++;
                            }
                        }
                    }
                    try
                    {
                        if (player.AvatarActive && player.Avatar != null && player.Avatar.activeInHierarchy)
                        {
                            Vector3 avatarWorld = player.Avatar.transform.position;
                            if (IsInsideTunnel(transform.InverseTransformPoint(avatarWorld)))
                            {
                                _triggerPointsAny.Add(avatarWorld);
                                onFootCount++;
                            }
                        }
                    }
                    catch { }
                }
                // Enemy SU-47s open doors for themselves: they count for the
                // mode-1 "open on approach" set, and force mode-0 doors open
                // while near (they never trigger the mode-0 closing logic).
                _triggerPointsEnemy.Clear();
                Ac5EnemyAircraft.CollectActivePositions(_triggerPointsEnemy);
                int enemyCount = _triggerPointsEnemy.Count;
                int signature = playerCount * 10000000 + fastCount * 100000 +
                                slowAircraftCount * 1000 + outsideCount * 10 + onFootCount +
                                enemyCount * 100000000;
                if (signature != _lastSourceSignature)
                {
                    _lastSourceSignature = signature;
                    Ac5TunnelPlugin.Log.LogInfo(
                        "[AC5Tunnel] door trigger sources: players=" + playerCount +
                        " fastAircraft=" + fastCount + " slowAircraft=" + slowAircraftCount +
                        " outsideTunnel=" + outsideCount + " onFootInside=" + onFootCount +
                        " enemyAircraft=" + enemyCount +
                        " (mode0 enter/exit scale with tunnel speed; any 2 aircraft within " +
                        Mode0GroupRadius.ToString("F0") + "m keep it open)");
                }

                float dt = Time.deltaTime;
                for (int i = 0; i < _doors.Count; i++)
                {
                    DoorRuntime d = _doors[i];
                    Vector3 center = transform.TransformPoint(d.Data.TriggerCenter);
                    float distance = float.MaxValue;
                    int nearAircraft = 0;
                    int nearestFastIndex = -1;
                    List<Vector3> pts = d.Data.Mode == 0 ? _triggerPointsFast : _triggerPointsAny;
                    for (int p = 0; p < pts.Count; p++)
                    {
                        float dd = Vector3.Distance(pts[p], center);
                        if (dd < distance)
                        {
                            distance = dd;
                            if (d.Data.Mode == 0)
                                nearestFastIndex = p;
                        }
                    }
                    if (d.Data.Mode == 0)
                    {
                        for (int p = 0; p < _triggerPointsAircraft.Count; p++)
                        {
                            if (Vector3.Distance(_triggerPointsAircraft[p], center) <= Mode0GroupRadius)
                                nearAircraft++;
                        }
                    }
                    float enemyDistance = float.MaxValue;
                    for (int p = 0; p < _triggerPointsEnemy.Count; p++)
                        enemyDistance = Mathf.Min(enemyDistance, Vector3.Distance(_triggerPointsEnemy[p], center));
                    if (d.Data.Mode == 1)
                        distance = Mathf.Min(distance, enemyDistance);
                    float targetSpeed = 0f;
                    if (d.Data.Mode == 0 && nearestFastIndex >= 0 && nearestFastIndex < _triggerSpeedsFast.Count)
                        targetSpeed = _triggerSpeedsFast[nearestFastIndex];
                    float enter;
                    float exit;
                    if (d.Data.Mode == 0)
                    {
                        // Time-to-gate lead and trailing hysteresis. At 250 m/s
                        // this is still 120 m / 200 m (the old fixed values);
                        // at 70 m/s it is 35 m / 56 m instead of 120 m / 200 m.
                        enter = Mathf.Min(Mode0EnterDistance, Mathf.Max(0f, targetSpeed * Mode0EnterSeconds));
                        exit = Mathf.Min(Mode0ExitDistance, Mathf.Max(enter + 15f, targetSpeed * Mode0ExitSeconds));
                    }
                    else
                    {
                        enter = Mode1EnterDistance;
                        exit = Mode1ExitDistance;
                    }
                    bool engaged = d.Engaged;
                    if (d.Data.Mode == 0 && nearAircraft >= 2)
                    {
                        // Any group of aircraft (including slow propellers) at the
                        // gate: stay open so a trailing slow aircraft is never
                        // caught by a gate triggered by a faster aircraft.
                        engaged = false;
                    }
                    else if (distance <= enter)
                        engaged = true;
                    else if (distance >= exit)
                        engaged = false;
                    if (d.Data.Mode == 0 && enemyDistance <= Mode0EnemyOpenDistance)
                        engaged = false;
                    if (engaged != d.Engaged)
                    {
                        d.Engaged = engaged;
                        bool opening = d.Data.Mode == 0 ? !engaged : engaged;
                        string mode0Detail = d.Data.Mode == 0
                            ? ", targetSpeed=" + targetSpeed.ToString("F0") + "m/s, enter=" +
                              enter.ToString("F0") + "m, exit=" + exit.ToString("F0") + "m"
                            : string.Empty;
                        Ac5TunnelPlugin.Log.LogInfo(
                            "[AC5Tunnel] door " + i + (opening ? " opens" : " closes") +
                            " on approach (distance=" + distance.ToString("F0") + "m" + mode0Detail +
                            ", triggerZ=" +
                            d.Data.TriggerCenter.z.ToString("F0") + ")");
                    }
                    bool closed = d.Data.Mode == 0 ? d.Engaged : !d.Engaged;
                    float target = closed ? 0f : 1f;
                    // Vertical travel is ~112 m (vs 163.8 m lateral before), so
                    // mode 0 uses 14 m/s to keep the same ~8 s closing timing.
                    // Close-on-approach gates (mode 0) are a bit quicker now:
                    // 14 -> 24 m/s (full 112 m travel in ~4.7 s instead of 8 s).
                    float speed = d.Data.Mode == 0 ? Ac5Params.F("Doors", "Mode0CloseSpeed", 24f) : Ac5Params.F("Doors", "Mode1CloseSpeed", 30f);
                    float lift = d.Data.OpenLiftY > 0.001f ? d.Data.OpenLiftY : 1f;
                    d.OpenFac = Mathf.MoveTowards(d.OpenFac, target, speed / lift * dt);
                    Vector3 local = d.Transform.localPosition;
                    float wantX = d.Data.ClosedOffsetX;
                    float wantY = d.OpenFac * d.Data.OpenLiftY;
                    if (!Mathf.Approximately(local.x, wantX) || !Mathf.Approximately(local.y, wantY))
                    {
                        local.x = wantX;
                        local.y = wantY;
                        d.Transform.localPosition = local;
                    }
                }
            }
            catch (Exception e)
            {
                if (!_warned)
                {
                    _warned = true;
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] door update failed: " + e.Message);
                }
            }
        }
    }

    // Local-only clear air for the AC5 terrain: SP2's volumetric clouds/fog
    // otherwise cover the dark Unlit land in a flat white veil. Fog densities
    // and cloud layer visibility are overridden on the live Enviro object only;
    // the saved global weather/time preferences are deliberately left alone.
    // 0.13.55: run after the game's GlobalReflectionProbeScript (default order)
    // so our reflection-fade intensity writes are not overwritten every frame.
    [DefaultExecutionOrder(10000)]
    internal sealed class Ac5EnvironmentFix : MonoBehaviour
    {
        private static FieldInfo _fogOverrideField;
        private static FieldInfo _clearFogField;
        private static FieldInfo _blendPresetField;
        private static FieldInfo _enviroManagerField;
        private static MethodInfo _blendFogMethod;
        private static MethodInfo _blendCloudsMethod;
        private static MethodInfo _blendFlatCloudsMethod;
        private bool _logged;
        private bool _warned;
        private int _lastHaze = -1;
        private bool _overridden;
        private bool _hasSavedFog;
        private bool _savedFog;
        private FogMode _savedFogMode;
        private Color _savedFogColor;
        private float _savedFogStart;
        private float _savedFogEnd;
        private bool _fogSnapshot;
        private float[] _fogSnapshotValues;
        private bool[] _cloudBoolSnapshot;
        private float[] _cloudFloatSnapshot;
        private bool _savedLightningStorm;
        private bool _savedUseFlatClouds;
        private bool _savedUseCirrusClouds;
        private bool _flatModuleSnapshot;
        private float[] _flatCloudSnapshot;
        private bool _volumetricSnapshot;
        private bool _savedSettingsVolumetric;
        private bool _savedDefaultQualityVolumetric;
        private bool[] _savedQualityVolumetric;
        private bool _volumetricHidden;
        private bool _lastTunnelInside;
        private Light _tunnelSun;
        private Color _savedSunColor;
        private AmbientMode _savedAmbientMode;
        private Color _savedAmbientLightOriginal;
        private float _savedAmbientIntensity;
        private SphericalHarmonicsL2 _savedAmbientProbe;
        private float _savedReflectionIntensity;
        // 0.13.54: low-quality ("Static" craft reflections) players get a warm
        // synthetic tunnel cubemap swapped into the global reflection probe
        // while inside the tunnel (no realtime probe, no extra rendering cost).
        private sealed class StaticProbeBackup
        {
            public ReflectionProbe Probe;
            public ReflectionProbeMode Mode;
            public Texture Baked;
            public float BaseIntensity;
        }
        private StaticProbeBackup[] _staticProbeBackups;
        private Cubemap[] _tunnelReflectionCubes = new Cubemap[3];
        private bool _staticReflectionSwapped;
        private bool _staticReflectionLogged;
        private float _staticReflectionBlend;
        private int _staticReflectionRegion = -1;
        private const int StaticReflectionRegionPassage = 0;
        private const int StaticReflectionRegionHall = 1;
        private const int StaticReflectionRegionStraight = 2;
        // Wide shared rooms: five gate halls plus the two wide entry blocks of
        // the long straight gallery. Keep in sync with the hall/race ranges in
        // tools/build_arena_assets.py (hall_walls, race_skip).
        private static readonly float[][] StaticReflectionHallRanges = new float[][]
        {
            new float[] { -47104f, -46080f },
            new float[] { -39424f, -38400f },
            new float[] { -33792f, -32256f },
            new float[] { -8192f, -6656f },
            new float[] { 1536f, 2560f },
            new float[] { 12800f, 13824f },
            new float[] { 17920f, 18944f },
        };
        private const float StaticReflectionStraightSouthZ = -32256f;
        private const float StaticReflectionStraightNorthZ = -8192f;
        private Color _tunnelBaseAmbient;
        private bool _ambientOverridden;
        private float _lightTintAlpha;
        private bool _tunnelTintLogged;
        private bool _tunnelTintFullLogged;
        private static float TunnelTintFadeSeconds { get { return Ac5Params.F("Environment", "TunnelTintFadeSeconds", 0.35f); } }
        private static readonly Color TunnelWarmTint = new Color(1.0f, 0.80f, 0.45f, 1f);
        private static readonly RaycastHit[] _tunnelCeilHits = new RaycastHit[8];
        private static readonly string[] FlatCloudFields =
        {
            "cirrusCloudsAlpha", "cirrusCloudsCoverage", "cirrusCloudsColorPower",
            "flatCloudsCoverage", "flatCloudsDensity", "flatCloudsLightIntensity",
            "flatCloudsAmbientIntensity", "flatCloudsAbsorbtion"
        };

        private void LateUpdate()
        {
            int range = Ac5TunnelPlugin.AtmosphereRange != null ? Ac5TunnelPlugin.AtmosphereRange.Value : 0;
            int haze = Ac5TunnelPlugin.HazeStrength != null ? Ac5TunnelPlugin.HazeStrength.Value : 0;
            bool knownDistance = false;
            float distance = -1f;
            try
            {
                FlightSceneScript pscene = FlightSceneScript.Instance;
                if (pscene != null && pscene.LocalPlayer != null)
                {
                    // GlobalPosition covers the aircraft and, when it is null after
                    // a crash/bailout, the on-foot character (FramePosition falls
                    // back to the avatar). Checking only the aircraft used to make
                    // the distance "unknown", which kept the arena fog override
                    // active everywhere and cut off terrain far from the arena.
                    distance = Ac5TunnelPlugin.DistanceToArena(pscene.LocalPlayer.GlobalPosition);
                    knownDistance = true;
                }
            }
            catch { }
            bool tunnelTintInside = false;
            try
            {
                tunnelTintInside = InsideTunnel(FlightSceneScript.Instance);
            }
            catch { }
            UpdateTunnelLighting(tunnelTintInside);
            UpdateStaticReflectionEnvironment(tunnelTintInside);
            bool near = !knownDistance || range <= 0 || distance <= range;
            if (!near)
            {
                if (_overridden)
                {
                    if (_hasSavedFog)
                    {
                        RenderSettings.fog = _savedFog;
                        RenderSettings.fogMode = _savedFogMode;
                        RenderSettings.fogColor = _savedFogColor;
                        RenderSettings.fogStartDistance = _savedFogStart;
                        RenderSettings.fogEndDistance = _savedFogEnd;
                        _hasSavedFog = false;
                    }
                    RestoreEnviroOverrides();
                    SnapWeatherFromScene();
                    _overridden = false;
                    _volumetricHidden = false;
                    _logged = false;
                    Ac5TunnelPlugin.Log.LogInfo(
                        "[AC5Tunnel] arena atmosphere released: distance=" + distance.ToString("F0") +
                        "m > range=" + range + "m; stopped overriding, SP2 stock weather/fog is back in control");
                }
                return;
            }
            if (!_overridden)
            {
                _savedFog = RenderSettings.fog;
                _savedFogMode = RenderSettings.fogMode;
                _savedFogColor = RenderSettings.fogColor;
                _savedFogStart = RenderSettings.fogStartDistance;
                _savedFogEnd = RenderSettings.fogEndDistance;
                _hasSavedFog = true;
                _overridden = true;
            }
            if (haze > 0)
            {
                float t = Mathf.Clamp01(haze / 100f);
                RenderSettings.fog = true;
                RenderSettings.fogMode = FogMode.Linear;
                RenderSettings.fogColor = new Color(0.58f, 0.69f, 0.80f, 1f);
                RenderSettings.fogStartDistance = Mathf.Lerp(2500f, 300f, t);
                RenderSettings.fogEndDistance = Mathf.Lerp(35000f, 4000f, t);
            }
            else
            {
                RenderSettings.fog = false;
            }
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null)
                    return;
                VolumetricEnvironment env = scene.Environment as VolumetricEnvironment;
                if (env == null)
                    return;
                if (_fogOverrideField == null)
                {
                    Type type = typeof(VolumetricEnvironment);
                    BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    _fogOverrideField = type.GetField("_fogOverride", flags);
                    _clearFogField = type.GetField("_clearFog", flags);
                    _blendPresetField = type.GetField("_blendPreset", flags);
                }
                if (_blendPresetField == null)
                    return;
                object blend = _blendPresetField.GetValue(env);
                if (blend == null)
                    return;
                if (!_fogSnapshot)
                    CaptureEnviroOverrides(env, blend);

                if (_fogOverrideField != null)
                    ZeroFog(_fogOverrideField.GetValue(env));
                if (_clearFogField != null)
                    ZeroFog(_clearFogField.GetValue(env));
                ZeroFog(GetField(blend, "fogOverride"));
                // Stormy weather also drives flat/cirrus clouds and lightning;
                // hide those too so no leftover cloud layer or lightning flash
                // can show inside the arena's clear atmosphere.
                object flatOverride = GetField(blend, "flatCloudsOverride");
                if (flatOverride != null)
                {
                    for (int i = 0; i < FlatCloudFields.Length; i++)
                        SetFloat(flatOverride, FlatCloudFields[i], 0f);
                }
                object lightning = GetField(blend, "lightningOverride");
                if (lightning != null)
                    SetBool(lightning, "lightningStorm", false);
                object flatSettings = GetFlatCloudSettings(env);
                if (flatSettings != null)
                {
                    SetBool(flatSettings, "useFlatClouds", false);
                    SetBool(flatSettings, "useCirrusClouds", false);
                }
                // Volumetric clouds: Enviro's cloud raymarch pass is not
                // depth-occluded by the tunnel shell here, so while the
                // aircraft is inside the tunnel the clouds drew over the
                // walls. Hide the volumetric pass only while inside the
                // tunnel; in the open sky around the arena the volumetric
                // clouds render normally again.
                bool insideTunnel = tunnelTintInside;
                // The Enviro volumetric-cloud pass still composites over the
                // arena geometry (tunnel, city, hills) here, so hide it while
                // the player is inside the tunnel or anywhere inside the arena
                // footprint box. The open sky outside the arena keeps its
                // volumetric clouds.
                bool hideVol = insideTunnel || (knownDistance && distance <= 0.5f);
                if (hideVol)
                {
                    object clouds = GetField(blend, "cloudsOverride");
                    if (clouds != null)
                    {
                        SetBool(clouds, "showLayer1", false);
                        SetBool(clouds, "showLayer2", false);
                        SetFloat(clouds, "coverageLayer1", 0f);
                        SetFloat(clouds, "coverageLayer2", 0f);
                        SetFloat(clouds, "densityLayer1", 0f);
                        SetFloat(clouds, "densityLayer2", 0f);
                    }
                    HideVolumetricClouds(env);
                    _volumetricHidden = true;
                }
                else if (_volumetricHidden)
                {
                    RestoreCloudOverride(blend);
                    RestoreVolumetricCloudSwitches(env);
                    _volumetricHidden = false;
                }
                if (hideVol != _lastTunnelInside)
                {
                    _lastTunnelInside = hideVol;
                    Ac5TunnelPlugin.Log.LogInfo(hideVol
                        ? "[AC5Tunnel] volumetric clouds hidden (tunnel / arena footprint, local visual only)"
                        : "[AC5Tunnel] volumetric clouds restored (outside arena footprint)");
                }
                // Enviro normally lerps its live fog/cloud modules toward the
                // weather override targets over fogTransitionSpeed /
                // cloudsTransitionSpeed seconds, which made the arena fog take
                // a few seconds to vanish/appear after crossing the range
                // boundary. Snap the live modules to the targets right now so
                // the switch is immediate (both entering and leaving).
                SnapLiveWeather(env);
                if (!_logged || _lastHaze != haze)
                {
                    _logged = true;
                    _lastHaze = haze;
                    Ac5TunnelPlugin.Log.LogInfo(
                        "[AC5Tunnel] arena atmosphere active: haze=" + haze + "/100 fog=" +
                        (haze > 0 ? "linear " + RenderSettings.fogStartDistance.ToString("F0") + ".." +
                            RenderSettings.fogEndDistance.ToString("F0") + " m" : "off") +
                        " range=" + range + "m" +
                        (knownDistance ? " distance=" + distance.ToString("F0") + "m" : " (no aircraft)") +
                        ", stock heavy clouds/fog hidden (local visual only, not saved)");
                }
            }
            catch (Exception e)
            {
                if (!_warned)
                {
                    _warned = true;
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] clear-air fix waiting: " + e.Message);
                }
            }
        }

        // Tunnel lighting: while the local player is inside the tunnel
        // (aircraft or on foot) warm the directional sun light and the ambient
        // light so the aircraft body is lit yellow, as if by tunnel lamps.
        // No screen-space filter is drawn: the HUD and the tunnel meshes
        // (mostly Unlit) are not tinted. Original light colours are saved once
        // and restored when leaving the tunnel / when this component disables.
        private void UpdateTunnelLighting(bool insideTunnel)
        {
            try
            {
                int strength = Ac5TunnelPlugin.TunnelTint != null ? Ac5TunnelPlugin.TunnelTint.Value : 75;
                float target = (insideTunnel && strength > 0) ? 1f : 0f;
                float dt = Time.unscaledDeltaTime;
                if (dt < 0f)
                    dt = 0f;
                _lightTintAlpha = Mathf.MoveTowards(_lightTintAlpha, target, dt / TunnelTintFadeSeconds);
                if (_lightTintAlpha <= 0.001f)
                {
                    _lightTintAlpha = 0f;
                    if (_ambientOverridden)
                        RestoreTunnelLighting();
                    return;
                }
                if (!_ambientOverridden)
                    CaptureTunnelLighting();
                float k = Mathf.Clamp01(strength / 100f) * _lightTintAlpha;
                float g = Mathf.Lerp(1f, TunnelWarmTint.g, k);
                float b = Mathf.Lerp(1f, TunnelWarmTint.b, k);
                // 0.13.49: Enviro's lighting module rewrites ambientMode and
                // ambientIntensity from its own settings every Update. The old
                // one-time switch to Flat was lost, so ambientLight was ignored
                // (Skybox/Trilight mode) and lit aircraft kept the blue sky
                // ambient while only the sun was warm ("我的飞机看起来偏蓝").
                // Reassert Flat ambient + a warm SH probe in LateUpdate so the
                // final lighting state before rendering is ours.
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientIntensity = 1f;
                if (_tunnelSun != null)
                {
                    Color sc = _savedSunColor;
                    _tunnelSun.color = new Color(sc.r, sc.g * g, sc.b * b, sc.a);
                }
                Color ac = _tunnelBaseAmbient;
                Color warmAmbient = new Color(ac.r, ac.g * g, ac.b * b, 1f);
                RenderSettings.ambientLight = warmAmbient;
                SphericalHarmonicsL2 warmProbe = new SphericalHarmonicsL2();
                warmProbe.AddAmbientLight(warmAmbient);
                RenderSettings.ambientProbe = warmProbe;
                // Skybox reflections are still blue inside the tunnel; scale
                // them down (1 = unchanged, 0 = none) so glossy surfaces do not
                // pick up the blue daylight sky.
                float reflectionScale = Mathf.Clamp01(Ac5Params.F("Environment", "TunnelReflection", 0.2f));
                RenderSettings.reflectionIntensity = Mathf.Lerp(
                    _savedReflectionIntensity, _savedReflectionIntensity * reflectionScale, k);
                if (!_tunnelTintLogged)
                {
                    _tunnelTintLogged = true;
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] tunnel lighting tint active: strength=" + strength +
                        " ambientMode=" + RenderSettings.ambientMode +
                        " baseAmbient=(" + ac.r.ToString("F2") + "," + ac.g.ToString("F2") + "," + ac.b.ToString("F2") + ")" +
                        " warmAmbient=(" + warmAmbient.r.ToString("F2") + "," + warmAmbient.g.ToString("F2") + "," + warmAmbient.b.ToString("F2") + ")" +
                        " sun=" + (_tunnelSun != null ? _tunnelSun.color.ToString() : "none") +
                        " reflectionIntensity=" + RenderSettings.reflectionIntensity.ToString("F2"));
                }
                if (!_tunnelTintFullLogged && _lightTintAlpha >= 0.99f)
                {
                    _tunnelTintFullLogged = true;
                    LogTunnelTintDiag(warmAmbient, g, b);
                }
            }
            catch { }
        }

        // 0.13.50 diagnostics: log the final lighting/tint state and the local
        // player's aircraft materials once per tunnel entry (to tell a blue
        // sky ambient / reflection / material issue apart).
        private void LogTunnelTintDiag(Color warmAmbient, float g, float b)
        {
            try
            {
                Color probeUp = RenderSettings.ambientLight;
                try
                {
                    SphericalHarmonicsL2 pr = RenderSettings.ambientProbe;
                    Color[] r = new Color[1];
                    pr.Evaluate(new Vector3[] { Vector3.up }, r);
                    probeUp = r[0];
                }
                catch { }
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] tunnel tint full: ambientMode=" + RenderSettings.ambientMode +
                    " ambientLight=" + RenderSettings.ambientLight.ToString("F3") +
                    " ambientProbeUp=" + probeUp.ToString("F3") +
                    " baseAmbient=" + _tunnelBaseAmbient.ToString("F3") +
                    " warmAmbient=" + warmAmbient.ToString("F3") +
                    " g/b=" + g.ToString("F2") + "/" + b.ToString("F2") +
                    " sun=" + (_tunnelSun != null ? _tunnelSun.color.ToString("F3") + " x" + _tunnelSun.intensity.ToString("F2") : "none") +
                    " reflectionIntensity=" + RenderSettings.reflectionIntensity.ToString("F2") +
                    " defaultReflectionMode=" + RenderSettings.defaultReflectionMode);
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene != null && scene.LocalPlayer != null && scene.LocalPlayer.Aircraft != null)
                {
                    AircraftScript ac = scene.LocalPlayer.Aircraft;
                    string craftName = ac.Aircraft != null ? ac.Aircraft.Name : "?";
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] player aircraft: name=" + ac.name + " craft=" + craftName);
                    MeshRenderer[] rs = ac.GetComponentsInChildren<MeshRenderer>(true);
                    System.Collections.Generic.HashSet<string> seen = new System.Collections.Generic.HashSet<string>();
                    for (int i = 0; i < rs.Length && seen.Count < 48; i++)
                    {
                        MeshRenderer r = rs[i];
                        if (r == null)
                            continue;
                        Material[] mats = r.sharedMaterials;
                        for (int m = 0; m < mats.Length && seen.Count < 48; m++)
                        {
                            Material mat = mats[m];
                            if (mat == null)
                                continue;
                            string shader = mat.shader != null ? mat.shader.name : "?";
                            if (!seen.Add(shader + "|" + mat.name))
                                continue;
                            string s = "[AC5Tunnel]   mat '" + mat.name + "' shader=" + shader;
                            if (mat.HasProperty("_BaseColor")) s += " base=" + mat.GetColor("_BaseColor").ToString("F2");
                            if (mat.HasProperty("_Color")) s += " color=" + mat.GetColor("_Color").ToString("F2");
                            if (mat.HasProperty("_Metallic")) s += " metal=" + mat.GetFloat("_Metallic").ToString("F2");
                            if (mat.HasProperty("_Smoothness")) s += " smooth=" + mat.GetFloat("_Smoothness").ToString("F2");
                            if (mat.HasProperty("_Glossiness")) s += " gloss=" + mat.GetFloat("_Glossiness").ToString("F2");
                            if (mat.HasProperty("_EmissionColor")) s += " emission=" + mat.GetColor("_EmissionColor").ToString("F2");
                            if (mat.HasProperty("_EnvironmentReflections")) s += " envRefl=" + mat.GetFloat("_EnvironmentReflections").ToString("F2");
                            if (mat.HasProperty("_SpecularHighlights")) s += " spec=" + mat.GetFloat("_SpecularHighlights").ToString("F2");
                            Ac5TunnelPlugin.Log.LogInfo(s);
                            if (seen.Count == 1 && mat.shader != null)
                            {
                                // 0.13.51: dump the part shader's properties and
                                // keywords once (the stock part shaders are not
                                // URP/Lit, so the usual property names do not apply).
                                Shader sh = mat.shader;
                                int pc = sh.GetPropertyCount();
                                string props = "[AC5Tunnel]   shader props for '" + sh.name + "' count=" + pc + " keywords=" +
                                    string.Join(" ", mat.shaderKeywords) + ":";
                                for (int pi = 0; pi < pc && pi < 32; pi++)
                                {
                                    string pn = sh.GetPropertyName(pi);
                                    try
                                    {
                                        ShaderPropertyType pt = sh.GetPropertyType(pi);
                                        if (pt == ShaderPropertyType.Color)
                                            props += " " + pn + "=" + mat.GetColor(pn).ToString("F2");
                                        else if (pt == ShaderPropertyType.Float || pt == ShaderPropertyType.Range)
                                            props += " " + pn + "=" + mat.GetFloat(pn).ToString("F2");
                                        else if (pt == ShaderPropertyType.Vector)
                                            props += " " + pn + "=" + mat.GetVector(pn).ToString("F2");
                                        else if (pt == ShaderPropertyType.Texture)
                                        {
                                            Texture2D tex = mat.GetTexture(pn) as Texture2D;
                                            props += " " + pn + "=" + (tex != null ? (tex.name + "(" + tex.width + "x" + tex.height + ")") : "null");
                                        }
                                        else
                                            props += " " + pn + "=?";
                                    }
                                    catch { }
                                }
                                Ac5TunnelPlugin.Log.LogInfo(props);
                            }
                        }
                    }
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] player renderers=" + rs.Length + " distinctMaterials=" + seen.Count);
                }
                ReflectionProbe[] probes = UnityEngine.Object.FindObjectsByType<ReflectionProbe>(FindObjectsSortMode.None);
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] reflection probes=" + (probes != null ? probes.Length : 0));
                if (probes != null)
                {
                    for (int i = 0; i < probes.Length && i < 6; i++)
                    {
                        ReflectionProbe p = probes[i];
                        if (p == null) continue;
                        Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel]   probe " + i + ": name=" + p.name +
                            " mode=" + p.mode + " intensity=" + p.intensity.ToString("F2") +
                            " importance=" + p.importance + " enabled=" + p.enabled + " active=" + p.gameObject.activeInHierarchy +
                            " parent=" + (p.transform.parent != null ? p.transform.parent.name : "-") +
                            " size=" + p.size.ToString("F1") + " pos=" + p.transform.position.ToString("F1"));
                    }
                }
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] tint diag failed: " + e.Message);
            }
        }

        private static CraftQualitySettings.CraftReflectionsQuality CurrentCraftReflections()
        {
            try
            {
                if (Assets.Scripts.Game.Instance != null && Assets.Scripts.Game.Instance.Settings != null &&
                    Assets.Scripts.Game.Instance.Settings.Quality != null && Assets.Scripts.Game.Instance.Settings.Quality.Craft != null &&
                    Assets.Scripts.Game.Instance.Settings.Quality.Craft.Reflections != null)
                    return Assets.Scripts.Game.Instance.Settings.Quality.Craft.Reflections.Value;
            }
            catch { }
            return CraftQualitySettings.CraftReflectionsQuality.Static;
        }

        // 0.13.54: low-quality ("Static" craft reflections) players. The game's
        // Static mode never refreshes the reflection, so inside the tunnel the
        // reflective craft parts keep using the stale (blue outdoor) global
        // reflection image. Instead of enabling the per-craft realtime probe
        // (0.13.53, which costs a realtime cubemap render every frame), swap
        // the global probe's custom cubemap for a static, warm "tunnel-like"
        // cubemap while inside the tunnel and restore the original image on
        // exit. No realtime probe, no extra rendering cost. Realtime-mode
        // players are untouched (the game's own per-craft probe reflects the
        // tunnel); None-mode players have no reflections to fix.
        private void UpdateStaticReflectionEnvironment(bool insideTunnel)
        {
            try
            {
                CraftQualitySettings.CraftReflectionsQuality mode = CurrentCraftReflections();
                bool allowed = Ac5Params.B("Environment", "TunnelStaticReflections", true);
                bool want = insideTunnel && allowed && mode == CraftQualitySettings.CraftReflectionsQuality.Static;
                int wantRegion = want ? CurrentStaticReflectionRegion() : -1;
                // 0.13.81: the tunnel is not one lighting environment. Use a
                // separate static cubemap for normal passages, wide gate/
                // junction halls and the long straight gallery. Crossing a
                // region boundary fades the old image out to the swap point
                // (probe intensity 0), swaps cubes, then fades the new image
                // in. Entry/exit still fades against the original outdoor
                // image over 2 x TunnelReflectionFade.
                float half = Mathf.Max(0.05f, Ac5Params.F("Environment", "TunnelReflectionFade", 0.4f));
                float regionHalf = Mathf.Max(0.05f, Ac5Params.F("Environment", "TunnelRegionFade", 0.6f));
                float dt = Mathf.Min(Time.deltaTime, 0.05f);
                float u = _staticReflectionBlend;
                if (want)
                {
                    if (_staticReflectionSwapped && _staticReflectionRegion != wantRegion)
                    {
                        if (u > 0.5f)
                        {
                            u = Mathf.Max(0.5f, u - dt / (2f * regionHalf));
                        }
                        else
                        {
                            ApplyStaticReflectionCube(wantRegion);
                            u = Mathf.Min(1f, u + dt / (2f * regionHalf));
                        }
                    }
                    else
                    {
                        u = Mathf.Min(1f, u + dt / (2f * half));
                    }
                }
                else if (dt > 0f)
                {
                    u = Mathf.Max(0f, u - dt / (2f * half));
                }
                _staticReflectionBlend = u;
                if (u <= 0.0001f)
                {
                    if (_staticReflectionSwapped || _staticProbeBackups != null)
                        RestoreStaticReflectionEnvironment();
                    _staticReflectionBlend = 0f;
                    return;
                }
                if (_staticProbeBackups == null)
                    CaptureStaticReflectionProbes();
                if (_staticProbeBackups == null)
                    return;
                if (want && u >= 0.5f)
                {
                    if (!_staticReflectionSwapped || _staticReflectionRegion != wantRegion)
                        ApplyStaticReflectionCube(wantRegion);
                    if (_staticReflectionSwapped && !_staticReflectionLogged)
                    {
                        _staticReflectionLogged = true;
                        Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] static reflections: fading " +
                            _staticProbeBackups.Length + " global reflection probe(s) to the " +
                            StaticReflectionRegionName(wantRegion) + " cubemap (no realtime probe, fade " +
                            (2f * half).ToString("F2") + "s)");
                    }
                }
                else if (_staticReflectionSwapped && !want && u < 0.5f)
                {
                    RestoreStaticReflectionTextures();
                }
                float factor = u <= 0.5f
                    ? Mathf.SmoothStep(0f, 1f, 1f - 2f * u)
                    : Mathf.SmoothStep(0f, 1f, 2f * u - 1f);
                if (factor < 0.999f)
                {
                    for (int i = 0; i < _staticProbeBackups.Length; i++)
                    {
                        StaticProbeBackup b = _staticProbeBackups[i];
                        if (b != null && b.Probe != null)
                            b.Probe.intensity = b.BaseIntensity * factor;
                    }
                }
            }
            catch { }
        }

        private static int CurrentStaticReflectionRegion()
        {
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                FlightScenePlayer player = scene != null ? scene.LocalPlayer : null;
                if (player == null)
                    return StaticReflectionRegionPassage;
                Vector3 local = Ac5TunnelPlugin.ArenaLocalPoint(player.GlobalPosition);
                for (int i = 0; i < StaticReflectionHallRanges.Length; i++)
                {
                    float[] r = StaticReflectionHallRanges[i];
                    if (local.z >= r[0] && local.z <= r[1])
                        return StaticReflectionRegionHall;
                }
                if (local.z >= StaticReflectionStraightSouthZ && local.z <= StaticReflectionStraightNorthZ)
                    return StaticReflectionRegionStraight;
            }
            catch { }
            return StaticReflectionRegionPassage;
        }

        private static string StaticReflectionRegionName(int region)
        {
            if (region == StaticReflectionRegionHall)
                return "wide hall";
            if (region == StaticReflectionRegionStraight)
                return "long straight";
            return "passage";
        }

        private void ApplyStaticReflectionCube(int region)
        {
            try
            {
                if (region < 0 || region >= _tunnelReflectionCubes.Length)
                    region = StaticReflectionRegionPassage;
                if (_tunnelReflectionCubes[region] == null)
                    _tunnelReflectionCubes[region] = CreateTunnelReflectionCube(region);
                Cubemap cube = _tunnelReflectionCubes[region];
                if (cube == null || _staticProbeBackups == null)
                    return;
                bool changed = _staticReflectionSwapped && _staticReflectionRegion >= 0 &&
                    _staticReflectionRegion != region;
                for (int i = 0; i < _staticProbeBackups.Length; i++)
                {
                    StaticProbeBackup b = _staticProbeBackups[i];
                    if (b == null || b.Probe == null)
                        continue;
                    b.Probe.mode = ReflectionProbeMode.Custom;
                    b.Probe.customBakedTexture = cube;
                }
                _staticReflectionSwapped = true;
                _staticReflectionRegion = region;
                if (changed && _staticReflectionLogged)
                {
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] static reflections: region -> " +
                        StaticReflectionRegionName(region));
                }
            }
            catch { }
        }

        private void CaptureStaticReflectionProbes()
        {
            try
            {
                ReflectionProbe[] probes = UnityEngine.Object.FindObjectsByType<ReflectionProbe>(FindObjectsSortMode.None);
                List<StaticProbeBackup> list = new List<StaticProbeBackup>();
                for (int i = 0; probes != null && i < probes.Length; i++)
                {
                    ReflectionProbe p = probes[i];
                    if (p == null || !p.enabled || !p.gameObject.activeInHierarchy)
                        continue;
                    // Never touch the per-craft realtime probe.
                    if (p.GetComponent<CraftReflectionProbe>() != null)
                        continue;
                    StaticProbeBackup b = new StaticProbeBackup();
                    b.Probe = p;
                    b.Mode = p.mode;
                    b.Baked = p.customBakedTexture;
                    b.BaseIntensity = p.intensity;
                    list.Add(b);
                }
                _staticProbeBackups = list.ToArray();
            }
            catch { _staticProbeBackups = null; }
        }

        private void RestoreStaticReflectionTextures()
        {
            try
            {
                if (_staticProbeBackups != null)
                {
                    for (int i = 0; i < _staticProbeBackups.Length; i++)
                    {
                        StaticProbeBackup b = _staticProbeBackups[i];
                        if (b == null || b.Probe == null)
                            continue;
                        b.Probe.customBakedTexture = b.Baked;
                        b.Probe.mode = b.Mode;
                        b.Probe.intensity = b.BaseIntensity;
                    }
                }
            }
            catch { }
            _staticReflectionSwapped = false;
            _staticReflectionRegion = -1;
            if (_staticReflectionLogged)
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] static reflections: swapped back to the original global reflection image (fade)");
            _staticReflectionLogged = false;
        }

        private void RestoreStaticReflectionEnvironment()
        {
            if (_staticReflectionSwapped || _staticProbeBackups != null)
                RestoreStaticReflectionTextures();
            _staticProbeBackups = null;
            _staticReflectionBlend = 0f;
            _staticReflectionLogged = false;
            _staticReflectionRegion = -1;
        }

        // Static, low-frequency environment image per tunnel region: dark
        // floor, walls and a brighter ceiling with soft bright bands along the
        // tunnel axis (the tunnel lamps). Stored in linear HDR (RGBAHalf) since
        // reflection probes are HDR; 32 px + mips is plenty for rough paints.
        private static Cubemap CreateTunnelReflectionCube(int region)
        {
            try
            {
                const int size = 32;
                Cubemap cube = new Cubemap(size, TextureFormat.RGBAHalf, true, true);
                Color top;
                Color bottom;
                Color side;
                Color lamp;
                float sideMix;
                float axisMix;
                if (region == StaticReflectionRegionHall)
                {
                    // Wide gate/junction halls: taller and more open, so the
                    // light is dimmer and less saturated (cooler concrete)
                    // than in the narrow passages.
                    top = new Color(0.26f, 0.24f, 0.20f, 1f);
                    bottom = new Color(0.019f, 0.018f, 0.015f, 1f);
                    side = new Color(0.16f, 0.15f, 0.13f, 1f);
                    lamp = new Color(0.34f, 0.32f, 0.27f, 1f);
                    sideMix = 0.30f;
                    axisMix = 0.35f;
                    cube.name = "AC5 Static Reflection Wide Hall";
                }
                else if (region == StaticReflectionRegionStraight)
                {
                    // Long straight gallery: a continuous bright row of warm
                    // lamps along the axis, so the strongest directional band.
                    top = new Color(0.54f, 0.43f, 0.25f, 1f);
                    bottom = new Color(0.034f, 0.029f, 0.020f, 1f);
                    side = new Color(0.31f, 0.25f, 0.15f, 1f);
                    lamp = new Color(0.76f, 0.58f, 0.30f, 1f);
                    sideMix = 0.35f;
                    axisMix = 0.68f;
                    cube.name = "AC5 Static Reflection Long Straight";
                }
                else
                {
                    // Normal passages: darker, more saturated warm tunnel.
                    top = new Color(0.37f, 0.29f, 0.17f, 1f);
                    bottom = new Color(0.026f, 0.021f, 0.015f, 1f);
                    side = new Color(0.23f, 0.18f, 0.11f, 1f);
                    lamp = new Color(0.51f, 0.38f, 0.20f, 1f);
                    sideMix = 0.35f;
                    axisMix = 0.55f;
                    cube.name = "AC5 Static Reflection Passage";
                }
                cube.wrapMode = TextureWrapMode.Clamp;
                cube.filterMode = FilterMode.Trilinear;
                for (int face = 0; face < 6; face++)
                {
                    Color[] px = new Color[size * size];
                    for (int y = 0; y < size; y++)
                    {
                        for (int x = 0; x < size; x++)
                        {
                            float u = (x + 0.5f) / size * 2f - 1f;
                            float v = (y + 0.5f) / size * 2f - 1f;
                            float dx, dy, dz;
                            switch ((CubemapFace)face)
                            {
                                case CubemapFace.PositiveX: dx = 1f; dy = -v; dz = -u; break;
                                case CubemapFace.NegativeX: dx = -1f; dy = -v; dz = u; break;
                                case CubemapFace.PositiveY: dx = u; dy = 1f; dz = v; break;
                                case CubemapFace.NegativeY: dx = u; dy = -1f; dz = -v; break;
                                case CubemapFace.PositiveZ: dx = u; dy = -v; dz = 1f; break;
                                default: dx = -u; dy = -v; dz = -1f; break;
                            }
                            float len = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
                            if (len > 0.0001f) { dx /= len; dy /= len; dz /= len; }
                            float t = Mathf.SmoothStep(0f, 1f, dy * 0.5f + 0.5f);
                            Color c = Color.Lerp(bottom, top, t);
                            float horiz = 1f - Mathf.Abs(dy);
                            c = Color.Lerp(c, side, horiz * sideMix);
                            float axis = Mathf.Pow(Mathf.Abs(dz), 6f) * horiz;
                            c = Color.Lerp(c, lamp, axis * axisMix);
                            c.a = 1f;
                            px[y * size + x] = c;
                        }
                    }
                    cube.SetPixels(px, (CubemapFace)face);
                }
                cube.Apply(true, false);
                return cube;
            }
            catch
            {
                return null;
            }
        }

        private void CaptureTunnelLighting()
        {
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                VolumetricEnvironment env = scene != null ? scene.Environment as VolumetricEnvironment : null;
                if (env != null)
                    _tunnelSun = env.Light;
                if (_tunnelSun == null)
                    _tunnelSun = RenderSettings.sun;
                if (_tunnelSun != null)
                    _savedSunColor = _tunnelSun.color;

                _savedAmbientMode = RenderSettings.ambientMode;
                _savedAmbientLightOriginal = RenderSettings.ambientLight;
                _savedAmbientIntensity = RenderSettings.ambientIntensity;
                _savedAmbientProbe = RenderSettings.ambientProbe;
                _savedReflectionIntensity = RenderSettings.reflectionIntensity;

                // Skybox/Trilight modes ignore ambientLight; resolve an
                // approximate base colour once so switching to Flat keeps the
                // overall ambient brightness while we warm the channels.
                Color baseAmbient = _savedAmbientLightOriginal;
                if (_savedAmbientMode == AmbientMode.Skybox)
                {
                    try
                    {
                        SphericalHarmonicsL2 probe = RenderSettings.ambientProbe;
                        Color[] result = new Color[1];
                        probe.Evaluate(new Vector3[1] { Vector3.up }, result);
                        baseAmbient = result[0];
                    }
                    catch { }
                }
                else if (_savedAmbientMode == AmbientMode.Trilight)
                {
                    baseAmbient = RenderSettings.ambientSkyColor * 0.5f
                        + RenderSettings.ambientEquatorColor * 0.35f
                        + RenderSettings.ambientGroundColor * 0.15f;
                }
                if (baseAmbient.r + baseAmbient.g + baseAmbient.b < 0.003f)
                    baseAmbient = new Color(0.35f, 0.35f, 0.35f, 1f);
                _tunnelBaseAmbient = new Color(baseAmbient.r, baseAmbient.g, baseAmbient.b, 1f);

                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientIntensity = 1f;
                _ambientOverridden = true;
            }
            catch { }
        }

        private void RestoreTunnelLighting()
        {
            try
            {
                if (_tunnelSun != null)
                    _tunnelSun.color = _savedSunColor;
                RenderSettings.ambientMode = _savedAmbientMode;
                RenderSettings.ambientLight = _savedAmbientLightOriginal;
                RenderSettings.ambientIntensity = _savedAmbientIntensity;
                RenderSettings.ambientProbe = _savedAmbientProbe;
                RenderSettings.reflectionIntensity = _savedReflectionIntensity;
            }
            catch { }
            _tunnelSun = null;
            _ambientOverridden = false;
            _tunnelTintFullLogged = false;
            if (_tunnelTintLogged)
            {
                _tunnelTintLogged = false;
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] tunnel lighting tint restored");
            }
        }

        private void OnDisable()
        {
            _lightTintAlpha = 0f;
            if (_ambientOverridden)
                RestoreTunnelLighting();
            RestoreStaticReflectionEnvironment();
        }

        private void SnapWeatherFromScene()
        {
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null)
                    return;
                VolumetricEnvironment env = scene.Environment as VolumetricEnvironment;
                if (env == null)
                    return;
                SnapLiveWeather(env);
            }
            catch { }
        }

        private static void SnapLiveWeather(VolumetricEnvironment env)
        {
            try
            {
                if (_enviroManagerField == null)
                    _enviroManagerField = typeof(VolumetricEnvironment).GetField(
                        "_enviroManager",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                object enviro = _enviroManagerField != null ? _enviroManagerField.GetValue(env) : null;
                if (enviro == null)
                    return;
                object weather = GetField(enviro, "Weather");
                if (weather == null)
                    return;
                Type type = weather.GetType();
                if (_blendFogMethod == null || _blendCloudsMethod == null || _blendFlatCloudsMethod == null)
                {
                    BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    _blendFogMethod = type.GetMethod("BlendFogOverride", flags);
                    _blendCloudsMethod = type.GetMethod("BlendVolumetricCloudsOverride", flags);
                    _blendFlatCloudsMethod = type.GetMethod("BlendFlatCloudsOverride", flags);
                }
                object[] args = new object[] { 1f };
                if (_blendFogMethod != null)
                    _blendFogMethod.Invoke(weather, args);
                if (_blendCloudsMethod != null)
                    _blendCloudsMethod.Invoke(weather, args);
                if (_blendFlatCloudsMethod != null)
                    _blendFlatCloudsMethod.Invoke(weather, args);
            }
            catch { }
        }

        private void CaptureEnviroOverrides(VolumetricEnvironment env, object blend)
        {
            string[] fogFields = { "fogDensity", "fogDensity2", "scattering", "extinction", "unityFogDensity" };
            object[] fogs = new object[3];
            if (_fogOverrideField != null)
                fogs[0] = _fogOverrideField.GetValue(env);
            if (_clearFogField != null)
                fogs[1] = _clearFogField.GetValue(env);
            fogs[2] = GetField(blend, "fogOverride");
            float[] fogValues = new float[fogs.Length * fogFields.Length];
            int k = 0;
            for (int i = 0; i < fogs.Length; i++)
                for (int f = 0; f < fogFields.Length; f++)
                    fogValues[k++] = GetFloat(fogs[i], fogFields[f]);
            _fogSnapshotValues = fogValues;

            object clouds = GetField(blend, "cloudsOverride");
            _cloudBoolSnapshot = new bool[2];
            _cloudFloatSnapshot = new float[4];
            _cloudBoolSnapshot[0] = GetBool(clouds, "showLayer1");
            _cloudBoolSnapshot[1] = GetBool(clouds, "showLayer2");
            _cloudFloatSnapshot[0] = GetFloat(clouds, "coverageLayer1");
            _cloudFloatSnapshot[1] = GetFloat(clouds, "coverageLayer2");
            _cloudFloatSnapshot[2] = GetFloat(clouds, "densityLayer1");
            _cloudFloatSnapshot[3] = GetFloat(clouds, "densityLayer2");
            object flatOverride = GetField(blend, "flatCloudsOverride");
            _flatCloudSnapshot = new float[FlatCloudFields.Length];
            for (int i = 0; i < FlatCloudFields.Length; i++)
                _flatCloudSnapshot[i] = GetFloat(flatOverride, FlatCloudFields[i]);
            object lightning = GetField(blend, "lightningOverride");
            _savedLightningStorm = GetBool(lightning, "lightningStorm");
            object flatSettings = GetFlatCloudSettings(env);
            _flatModuleSnapshot = flatSettings != null;
            if (flatSettings != null)
            {
                _savedUseFlatClouds = GetBool(flatSettings, "useFlatClouds");
                _savedUseCirrusClouds = GetBool(flatSettings, "useCirrusClouds");
            }
            CaptureVolumetricCloudSwitches(env);
            _fogSnapshot = true;
        }

        // Snapshot the Enviro quality flags that gate the URP volumetric cloud
        // render pass (EnviroQuality.volumetricCloudsOverride.volumetricClouds
        // for the default + every quality, plus the module's settingsQuality).
        private void CaptureVolumetricCloudSwitches(VolumetricEnvironment env)
        {
            _volumetricSnapshot = false;
            _savedQualityVolumetric = null;
            try
            {
                object enviro = GetEnviroManager(env);
                if (enviro == null)
                    return;
                object vc = GetField(enviro, "VolumetricClouds");
                if (vc != null)
                {
                    object sq = GetField(vc, "settingsQuality");
                    if (sq != null)
                    {
                        _savedSettingsVolumetric = GetBool(sq, "volumetricClouds");
                        _volumetricSnapshot = true;
                    }
                }
                object qualityModule = GetField(enviro, "Quality");
                if (qualityModule != null)
                {
                    object settings = GetField(qualityModule, "Settings");
                    if (settings != null)
                    {
                        object defOverride = GetField(GetField(settings, "defaultQuality"), "volumetricCloudsOverride");
                        if (defOverride != null)
                        {
                            _savedDefaultQualityVolumetric = GetBool(defOverride, "volumetricClouds");
                            _volumetricSnapshot = true;
                        }
                        System.Collections.IList list = GetField(settings, "Qualities") as System.Collections.IList;
                        if (list != null)
                        {
                            _savedQualityVolumetric = new bool[list.Count];
                            for (int i = 0; i < list.Count; i++)
                            {
                                object ov = GetField(list[i], "volumetricCloudsOverride");
                                _savedQualityVolumetric[i] = GetBool(ov, "volumetricClouds");
                            }
                        }
                    }
                }
            }
            catch { }
        }

        // The clear-air overrides zero the weather cloud coverage/density, but
        // the Enviro URP pass still runs its volumetric-cloud raymarch while the
        // quality flag is on, and in the arena (100 km from the origin, inside
        // the tunnel) that pass showed clouds through the tunnel shell. Turn the
        // volumetric cloud pass off entirely while inside the arena range; the
        // pass is skipped and Enviro sets its _EnviroClouds global to black.
        private void HideVolumetricClouds(VolumetricEnvironment env)
        {
            try
            {
                object enviro = GetEnviroManager(env);
                if (enviro == null)
                    return;
                object vc = GetField(enviro, "VolumetricClouds");
                if (vc != null)
                {
                    object sq = GetField(vc, "settingsQuality");
                    if (sq != null)
                        SetBool(sq, "volumetricClouds", false);
                }
                object qualityModule = GetField(enviro, "Quality");
                if (qualityModule != null)
                {
                    object settings = GetField(qualityModule, "Settings");
                    if (settings != null)
                    {
                        object defOverride = GetField(GetField(settings, "defaultQuality"), "volumetricCloudsOverride");
                        if (defOverride != null)
                            SetBool(defOverride, "volumetricClouds", false);
                        System.Collections.IList list = GetField(settings, "Qualities") as System.Collections.IList;
                        if (list != null)
                        {
                            for (int i = 0; i < list.Count; i++)
                            {
                                object ov = GetField(list[i], "volumetricCloudsOverride");
                                SetBool(ov, "volumetricClouds", false);
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private void RestoreEnviroOverrides()
        {
            if (!_fogSnapshot)
                return;
            _fogSnapshot = false;
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null)
                    return;
                VolumetricEnvironment env = scene.Environment as VolumetricEnvironment;
                if (env == null)
                    return;
                if (_fogOverrideField == null)
                    return;
                object blend = _blendPresetField != null ? _blendPresetField.GetValue(env) : null;
                if (blend == null)
                    return;
                string[] fogFields = { "fogDensity", "fogDensity2", "scattering", "extinction", "unityFogDensity" };
                object[] fogs = new object[3];
                fogs[0] = _fogOverrideField.GetValue(env);
                fogs[1] = _clearFogField != null ? _clearFogField.GetValue(env) : null;
                fogs[2] = GetField(blend, "fogOverride");
                int k = 0;
                for (int i = 0; i < fogs.Length; i++)
                    for (int f = 0; f < fogFields.Length; f++)
                        SetFloat(fogs[i], fogFields[f], _fogSnapshotValues[k++]);
                RestoreCloudOverride(blend);
                object flatOverride = GetField(blend, "flatCloudsOverride");
                if (flatOverride != null && _flatCloudSnapshot != null)
                {
                    for (int i = 0; i < FlatCloudFields.Length; i++)
                        SetFloat(flatOverride, FlatCloudFields[i], _flatCloudSnapshot[i]);
                }
                object lightning = GetField(blend, "lightningOverride");
                if (lightning != null)
                    SetBool(lightning, "lightningStorm", _savedLightningStorm);
                if (_flatModuleSnapshot)
                {
                    object flatSettings = GetFlatCloudSettings(env);
                    if (flatSettings != null)
                    {
                        SetBool(flatSettings, "useFlatClouds", _savedUseFlatClouds);
                        SetBool(flatSettings, "useCirrusClouds", _savedUseCirrusClouds);
                    }
                }
                RestoreVolumetricCloudSwitches(env);
            }
            catch { }
        }

        private void RestoreCloudOverride(object blend)
        {
            if (blend == null || _cloudBoolSnapshot == null || _cloudFloatSnapshot == null)
                return;
            object clouds = GetField(blend, "cloudsOverride");
            if (clouds == null)
                return;
            SetBool(clouds, "showLayer1", _cloudBoolSnapshot[0]);
            SetBool(clouds, "showLayer2", _cloudBoolSnapshot[1]);
            SetFloat(clouds, "coverageLayer1", _cloudFloatSnapshot[0]);
            SetFloat(clouds, "coverageLayer2", _cloudFloatSnapshot[1]);
            SetFloat(clouds, "densityLayer1", _cloudFloatSnapshot[2]);
            SetFloat(clouds, "densityLayer2", _cloudFloatSnapshot[3]);
        }

        private void RestoreVolumetricCloudSwitches(VolumetricEnvironment env)
        {
            if (!_volumetricSnapshot)
                return;
            try
            {
                object enviro = GetEnviroManager(env);
                if (enviro == null)
                    return;
                object vc = GetField(enviro, "VolumetricClouds");
                if (vc != null)
                {
                    object sq = GetField(vc, "settingsQuality");
                    if (sq != null)
                        SetBool(sq, "volumetricClouds", _savedSettingsVolumetric);
                }
                object qualityModule = GetField(enviro, "Quality");
                if (qualityModule != null)
                {
                    object settings = GetField(qualityModule, "Settings");
                    if (settings != null)
                    {
                        object defOverride = GetField(GetField(settings, "defaultQuality"), "volumetricCloudsOverride");
                        if (defOverride != null)
                            SetBool(defOverride, "volumetricClouds", _savedDefaultQualityVolumetric);
                        System.Collections.IList list = GetField(settings, "Qualities") as System.Collections.IList;
                        if (list != null && _savedQualityVolumetric != null)
                        {
                            for (int i = 0; i < list.Count && i < _savedQualityVolumetric.Length; i++)
                            {
                                object ov = GetField(list[i], "volumetricCloudsOverride");
                                SetBool(ov, "volumetricClouds", _savedQualityVolumetric[i]);
                            }
                        }
                    }
                }
            }
            catch { }
        }

        // "Inside the tunnel": arena-local x/z inside the tunnel corridor shell
        // and some solid geometry (terrain, vault or portal roof) above the
        // aircraft. The upward ray keeps aircraft flying over the hill outside.
        internal static bool InsideTunnel(FlightSceneScript scene)
        {
            try
            {
                FlightScenePlayer player = scene != null ? scene.LocalPlayer : null;
                if (player == null)
                    return false;
                // Include the player character/avatar: once the aircraft is
                // destroyed Aircraft is null, but the player is still in the
                // tunnel and the volumetric clouds must stay hidden for them.
                Vector3 local = Ac5TunnelPlugin.ArenaLocalPoint(player.GlobalPosition);
                if (local.x < -9100f || local.x > -8420f)
                    return false;
                if (local.z < -51400f || local.z > 24250f)
                    return false;
                Vector3 origin = player.FramePosition;
                int count = Physics.RaycastNonAlloc(
                    origin, Vector3.up, _tunnelCeilHits, 2500f, ~0, QueryTriggerInteraction.Ignore);
                if (count <= 0)
                    return false;
                Transform acRoot = player.Aircraft != null ? player.Aircraft.transform : null;
                Transform avatarRoot = player.Avatar != null ? player.Avatar.transform : null;
                for (int i = 0; i < count; i++)
                {
                    Collider c = _tunnelCeilHits[i].collider;
                    if (c == null)
                        continue;
                    Transform t = c.transform;
                    if (acRoot != null && (t == acRoot || t.IsChildOf(acRoot)))
                        continue;
                    if (avatarRoot != null && (t == avatarRoot || t.IsChildOf(avatarRoot)))
                        continue;
                    return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static object GetEnviroManager(VolumetricEnvironment env)
        {
            if (_enviroManagerField == null)
                _enviroManagerField = typeof(VolumetricEnvironment).GetField(
                    "_enviroManager",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            return _enviroManagerField != null ? _enviroManagerField.GetValue(env) : null;
        }

        private static object GetFlatCloudSettings(VolumetricEnvironment env)
        {
            try
            {
                object enviro = GetEnviroManager(env);
                if (enviro == null)
                    return null;
                object flatModule = GetField(enviro, "FlatClouds");
                if (flatModule == null)
                    return null;
                return GetField(flatModule, "settings");
            }
            catch
            {
                return null;
            }
        }

        private static object GetField(object target, string name)
        {
            if (target == null) return null;
            Type type = target.GetType();
            while (type != null)
            {
                FieldInfo field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public);
                if (field != null)
                    return field.GetValue(target);
                type = type.BaseType;
            }
            return null;
        }

        private static void ZeroFog(object fog)
        {
            if (fog == null) return;
            SetFloat(fog, "fogDensity", 0f);
            SetFloat(fog, "fogDensity2", 0f);
            SetFloat(fog, "scattering", 0f);
            SetFloat(fog, "extinction", 0f);
            SetFloat(fog, "unityFogDensity", 0f);
        }

        private static void SetBool(object target, string name, bool value)
        {
            if (target == null) return;
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public);
            if (field != null && field.FieldType == typeof(bool))
                field.SetValue(target, value);
        }

        private static void SetFloat(object target, string name, float value)
        {
            if (target == null) return;
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public);
            if (field != null && field.FieldType == typeof(float))
                field.SetValue(target, value);
        }

        private static float GetFloat(object target, string name)
        {
            if (target == null) return 0f;
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public);
            if (field == null || field.FieldType != typeof(float))
                return 0f;
            return (float)field.GetValue(target);
        }

        private static bool GetBool(object target, string name)
        {
            if (target == null) return false;
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public);
            if (field == null || field.FieldType != typeof(bool))
                return false;
            return (bool)field.GetValue(target);
        }
    }

    // Temporary flight diagnostics: the first few seconds after spawning show
    // where the player's aircraft actually is.
    internal sealed class Ac5TunnelProbe : MonoBehaviour
    {
        private float _nextLogAt = 2f;
        private int _logged;

        private void Update()
        {
            if (_logged >= 4 || Time.unscaledTime < _nextLogAt)
                return;
            _nextLogAt = Time.unscaledTime + 2f;
            _logged++;
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || scene.LocalPlayer == null)
                {
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] probe: no LocalPlayer yet");
                    return;
                }
                Assets.Scripts.Craft.AircraftScript ac = scene.LocalPlayer.Aircraft;
                if (ac == null)
                {
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] probe: local player has no aircraft (on foot)");
                    return;
                }
                Vector3 p = ac.GlobalPosition;
                Ac5TunnelPlugin.Log.LogInfo(
                    "[AC5Tunnel] probe: global=" + p.x.ToString("F1") + "," + p.y.ToString("F1") + "," + p.z.ToString("F1") +
                    " local=" + ac.Position.ToString("F1") +
                    " speed=" + ac.Velocity.magnitude.ToString("F1") +
                    " damaged=" + ac.CriticallyDamaged);
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] probe failed: " + e.Message);
            }
        }
    }
}
