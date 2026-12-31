using System.Collections.Generic;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // 0.13.101: H5 wall-only normal experiment. The AC5 wall texture is
    // pre-lit, so the lit material keeps it as an emission base (original
    // color/brightness preserved) and only adds a low-intensity neutral
    // directional light for normal-map relief. The floor test is separate and
    // can be disabled independently.
    internal static class Ac5TunnelWallNormalTest
    {
        private sealed class Batch
        {
            internal readonly List<Vector3> Positions = new List<Vector3>();
            internal readonly List<Vector3> Normals = new List<Vector3>();
            internal readonly List<Vector2> Uvs = new List<Vector2>();
            internal readonly List<int> Indices = new List<int>();
        }

        internal static int Build(Transform root, TunnelPack pack, Shader lit, Material[] objectMaterials)
        {
            if (root == null || pack == null || lit == null || objectMaterials == null)
                return 0;
            if (!Ac5Params.B("WallNormalTest", "Enabled", false))
                return 0;

            float minZ = Ac5Params.F("WallNormalTest", "MinZ", 17920f);
            float maxZ = Ac5Params.F("WallNormalTest", "MaxZ", 18944f);
            float lightMarginZ = Ac5Params.F("WallNormalTest", "LightZoneMargin", 1500f);
            float verticalMaxNormalY = Ac5Params.F("WallNormalTest", "VerticalMaxNormalY", 0.5f);
            float offset = Ac5Params.F("WallNormalTest", "OffsetMeters", 0.35f);
            float normalStrength = Ac5Params.F("WallNormalTest", "NormalStrength", 6f);
            float bumpScale = Ac5Params.F("WallNormalTest", "BumpScale", 1.6f);
            float emission = Mathf.Clamp01(Ac5Params.F("WallNormalTest", "Emission", 0.52f));
            float baseColor = Mathf.Clamp01(Ac5Params.F("WallNormalTest", "BaseColor", 0.55f));
            float smoothness = Mathf.Clamp01(Ac5Params.F("WallNormalTest", "Smoothness", 0.05f));
            float metallic = Mathf.Clamp01(Ac5Params.F("WallNormalTest", "Metallic", 0f));
            float lightIntensity = Ac5Params.F("WallNormalTest", "LightIntensity", 0.85f);
            float lightPitch = Ac5Params.F("WallNormalTest", "LightPitch", 25f);
            float lightYaw = Ac5Params.F("WallNormalTest", "LightYaw", 25f);
            float lightR = Mathf.Clamp01(Ac5Params.F("WallNormalTest", "LightColorR", 1f));
            float lightG = Mathf.Clamp01(Ac5Params.F("WallNormalTest", "LightColorG", 0.94f));
            float lightB = Mathf.Clamp01(Ac5Params.F("WallNormalTest", "LightColorB", 0.86f));

            Dictionary<int, Batch> batches = new Dictionary<int, Batch>();
            int selectedTriangles = 0;
            for (int c = 0; c < pack.Chunks.Length; c++)
            {
                TunnelChunk chunk = pack.Chunks[c];
                for (int s = 0; s < chunk.Submeshes.Length; s++)
                {
                    TunnelSubmesh sub = chunk.Submeshes[s];
                    int[] idx = sub.Indices;
                    for (int k = 0; k + 2 < idx.Length; k += 3)
                    {
                        int ia = idx[k];
                        int ib = idx[k + 1];
                        int ic = idx[k + 2];
                        Vector3 a = sub.Positions[ia];
                        Vector3 b = sub.Positions[ib];
                        Vector3 c3 = sub.Positions[ic];
                        float centerZ = (a.z + b.z + c3.z) / 3f;
                        if (centerZ < minZ || centerZ > maxZ)
                            continue;
                        Vector3 n = Vector3.Cross(b - a, c3 - a);
                        if (n.sqrMagnitude < 1e-8f)
                            continue;
                        n.Normalize();
                        if (Mathf.Abs(n.y) > verticalMaxNormalY)
                            continue;
                        Batch batch;
                        if (!batches.TryGetValue(chunk.Submeshes[s].TextureIndex, out batch))
                        {
                            batch = new Batch();
                            batches.Add(chunk.Submeshes[s].TextureIndex, batch);
                        }
                        AddTriangle(batch, a, b, c3, sub.Uvs[ia], sub.Uvs[ib], sub.Uvs[ic], n, offset);
                        AddTriangle(batch, a, c3, b, sub.Uvs[ia], sub.Uvs[ic], sub.Uvs[ib], -n, offset);
                        selectedTriangles++;
                    }
                }
            }

            int builtMaterials = 0;
            int overlayTriangles = 0;
            foreach (KeyValuePair<int, Batch> kv in batches)
            {
                int texIndex = kv.Key;
                Batch batch = kv.Value;
                if (texIndex < 0 || texIndex >= objectMaterials.Length)
                    continue;
                Material baseMaterial = objectMaterials[texIndex];
                Texture2D baseTex = baseMaterial != null ? baseMaterial.mainTexture as Texture2D : null;
                if (baseTex == null)
                    continue;

                Mesh mesh = new Mesh();
                mesh.name = "AC5 Wall Normal Test " + texIndex;
                mesh.SetVertices(batch.Positions);
                mesh.SetUVs(0, batch.Uvs);
                mesh.SetNormals(batch.Normals);
                mesh.SetTriangles(batch.Indices, 0, false);
                mesh.RecalculateBounds();
                mesh.RecalculateTangents();

                GameObject go = new GameObject("AC5 Wall Normal Test " + texIndex);
                go.layer = 20;
                go.transform.SetParent(root, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer renderer = go.AddComponent<MeshRenderer>();
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;

                Texture2D normal = Ac5TunnelNormalTest.CreateNormalMap(baseTex, normalStrength);
                Material mat = new Material(lit);
                mat.name = "AC5 Wall Normal Test Material " + texIndex;
                mat.mainTexture = baseTex;
                mat.color = Color.white;
                if (mat.HasProperty("_BaseMap"))
                    mat.SetTexture("_BaseMap", baseTex);
                if (mat.HasProperty("_BaseColor"))
                    mat.SetColor("_BaseColor", new Color(baseColor, baseColor, baseColor, 1f));
                if (mat.HasProperty("_EmissionMap"))
                {
                    mat.SetTexture("_EmissionMap", baseTex);
                    mat.SetColor("_EmissionColor", new Color(emission, emission, emission, 1f));
                    mat.EnableKeyword("_EMISSION");
                }
                if (mat.HasProperty("_Metallic"))
                    mat.SetFloat("_Metallic", metallic);
                if (mat.HasProperty("_Smoothness"))
                    mat.SetFloat("_Smoothness", smoothness);
                if (mat.HasProperty("_Glossiness"))
                    mat.SetFloat("_Glossiness", smoothness);
                if (mat.HasProperty("_BumpMap") && normal != null)
                {
                    mat.SetTexture("_BumpMap", normal);
                    mat.SetFloat("_BumpScale", bumpScale);
                    mat.EnableKeyword("_NORMALMAP");
                }
                renderer.sharedMaterial = mat;
                builtMaterials++;
                overlayTriangles += batch.Indices.Count / 3;
            }

            if (overlayTriangles > 0)
            {
                GameObject lightGo = new GameObject("AC5 Wall Normal Test Light");
                lightGo.layer = 20;
                lightGo.transform.SetParent(root, false);
                lightGo.transform.localPosition = Vector3.zero;
                lightGo.transform.localRotation = Quaternion.Euler(lightPitch, lightYaw, 0f);
                Light light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.color = new Color(lightR, lightG, lightB, 1f);
                light.intensity = lightIntensity;
                light.shadows = LightShadows.None;
                light.cullingMask = 1 << 20;
                light.enabled = false;
                Ac5TunnelNormalTestLight toggler = lightGo.AddComponent<Ac5TunnelNormalTestLight>();
                toggler.Initialize(light, minZ, maxZ, lightMarginZ);
            }

            Ac5TunnelPlugin.Log.LogInfo(
                "[AC5Tunnel] wall normal test: zoneZ=" + minZ.ToString("F0") + ".." + maxZ.ToString("F0") +
                " selectedTris=" + selectedTriangles +
                " overlayTris=" + overlayTriangles +
                " materials=" + builtMaterials +
                " emission=" + emission.ToString("F2") +
                " baseColor=" + baseColor.ToString("F2") +
                " normalStrength=" + normalStrength.ToString("F2") +
                " bumpScale=" + bumpScale.ToString("F2") +
                " light=" + lightIntensity.ToString("F2"));
            return overlayTriangles;
        }

        private static void AddTriangle(
            Batch batch, Vector3 a, Vector3 b, Vector3 c,
            Vector2 ua, Vector2 ub, Vector2 uc, Vector3 normal, float offset)
        {
            int baseIndex = batch.Positions.Count;
            batch.Positions.Add(a + normal * offset);
            batch.Positions.Add(b + normal * offset);
            batch.Positions.Add(c + normal * offset);
            batch.Normals.Add(normal);
            batch.Normals.Add(normal);
            batch.Normals.Add(normal);
            batch.Uvs.Add(ua);
            batch.Uvs.Add(ub);
            batch.Uvs.Add(uc);
            batch.Indices.Add(baseIndex);
            batch.Indices.Add(baseIndex + 1);
            batch.Indices.Add(baseIndex + 2);
        }
    }
}
