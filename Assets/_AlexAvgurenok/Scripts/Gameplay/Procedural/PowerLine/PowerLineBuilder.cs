using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Builds the power line of one leg under the leg's root: pylons from PowerLineLayout, then the wires, facade anchor ->
    /// pylons -> facade anchor. Each span is cut into ~ChunkLength chunks (all wires of a chunk in one mesh = one draw call)
    /// with a LODGroup of three meshes, like the rail chunks of RailTileBaker.
    /// A pylon slot that is not on land (IsLandAt) is dropped; its two spans merge into one longer span.
    /// </summary>
    public static class PowerLineBuilder
    {
        public const string RootName = "PowerLine";

        /// <param name="parent">Leg root; its local space is route space (RailroadGenerator legs sit at the route origin).</param>
        /// <param name="isLandAt">World-space land test, null = everything is land.</param>
        public static IEnumerator BuildLeg(PowerLineKitSO kit, Transform parent,
                                           IReadOnlyList<RailRouteLayout.Placement> placements, Func<Vector2Int, Vector3> cellCenter,
                                           float tileSize, Vector3 startAnchor, Vector3 endAnchor,
                                           Func<Vector3, bool> isLandAt, StreamingBudget budget)
        {
            PowerLineSettings s = kit.Settings;
            var slots = new List<Vector3>();
            PowerLineLayout.LegPylons(placements, cellCenter, tileSize, s.LateralOffset, slots);

            var pylons = new List<Vector3>(slots.Count);
            foreach (Vector3 p in slots)
                if (isLandAt == null || isLandAt(parent.TransformPoint(p))) pylons.Add(p);
            if (pylons.Count < slots.Count)
                Debug.Log($"[{nameof(PowerLineBuilder)}] {parent.name}: {slots.Count - pylons.Count} pylon slot(s) off land, skipped.", parent);

            // No land for any pylon (the narrow tutorial causeway): no line at all, not one sagging facade-to-facade span.
            if (pylons.Count == 0 && slots.Count > 0) yield break;

            var yaws = new List<float>(pylons.Count);
            PowerLineLayout.Yaws(pylons, startAnchor, endAnchor, yaws);

            var root = new GameObject(RootName).transform;
            root.SetParent(parent, false);
            var owner = root.gameObject.AddComponent<PowerLineMeshes>();

            budget.BeginFrame();
            for (int i = 0; i < pylons.Count; i++)
            {
                GameObject pylon = UnityEngine.Object.Instantiate(kit.Pylon, root);
                pylon.name = $"Pylon_{i:00}";
                pylon.transform.SetLocalPositionAndRotation(pylons[i], Quaternion.Euler(0f, yaws[i], 0f));
                if (budget.Exhausted) { yield return null; budget.BeginFrame(); }
            }

            // Frames: anchors face +Z (stations stand on Forward rows), pylons face their bisector.
            int frames = pylons.Count + 2;
            Vector3 FramePosition(int f) => f == 0 ? startAnchor : f == frames - 1 ? endAnchor : pylons[f - 1];
            Quaternion FrameRotation(int f) => f == 0 || f == frames - 1 ? Quaternion.identity : Quaternion.Euler(0f, yaws[f - 1], 0f);

            PowerLineLodSettings lod = kit.Lod;
            var curves = new PowerLineWires.Curve[kit.Sockets.Length];
            var mesh = new MeshData();
            for (int f = 0; f < frames - 1; f++)
            {
                Vector3 pa = FramePosition(f), pb = FramePosition(f + 1);
                Quaternion ra = FrameRotation(f), rb = FrameRotation(f + 1);
                for (int w = 0; w < curves.Length; w++)
                {
                    PowerLineSocket socket = kit.Sockets[w];
                    curves[w] = new PowerLineWires.Curve(pa + ra * socket.Position, pb + rb * socket.Position,
                                                         socket.Earth ? s.SagEarth : s.SagPhase);
                }

                float span = Vector2.Distance(new Vector2(pa.x, pa.z), new Vector2(pb.x, pb.z));
                int chunks = Mathf.Max(1, Mathf.RoundToInt(span / Mathf.Max(1f, lod.ChunkLength)));
                int[] segments =
                {
                    Mathf.Max(1, Mathf.CeilToInt((float)s.Segments / chunks)),
                    Mathf.Max(1, Mathf.CeilToInt((float)lod.SegmentsLod1 / chunks)),
                    Mathf.Max(1, Mathf.CeilToInt((float)lod.SegmentsLod2 / chunks)),
                };
                for (int c = 0; c < chunks; c++)
                {
                    double t0 = (double)c / chunks, t1 = (double)(c + 1) / chunks;
                    Vector3 origin = Vector3.zero;
                    foreach (PowerLineWires.Curve curve in curves) origin += curve.Evaluate((t0 + t1) * 0.5);
                    origin /= curves.Length;

                    var chunk = new GameObject($"Wires_{f:00}_{c}");
                    chunk.transform.SetParent(root, false);
                    chunk.transform.localPosition = origin;
                    var levels = new Renderer[3][];
                    for (int l = 0; l < 3; l++)
                    {
                        mesh.Clear();
                        for (int w = 0; w < curves.Length; w++)
                            PowerLineWires.AppendWire(curves[w], t0, t1, segments[l],
                                                      kit.Sockets[w].Earth ? s.RadiusEarth : s.RadiusPhase, origin,
                                                      mesh.Vertices, mesh.Normals, mesh.Uvs, mesh.Triangles);
                        levels[l] = new[] { SpawnRenderer(kit, chunk.transform, owner, $"LOD{l}", $"{chunk.name}_LOD{l}", mesh) };
                    }
                    SetupLodGroup(chunk, lod, levels, lod.WireLod0, lod.WireLod1, lod.WireLod2);
                }
                if (budget.Exhausted) { yield return null; budget.BeginFrame(); }
            }
        }

        /// <summary>
        /// LOD0/1/2 by distance (see PowerLineLodSettings), culled past the last, no cross-fade (PSX pops anyway).
        /// Also used by the kit builder for the pylon prefab.
        /// </summary>
        public static void SetupLodGroup(GameObject go, PowerLineLodSettings lod, IReadOnlyList<Renderer[]> levels,
                                         float d0, float d1, float d2)
        {
            LODGroup group = go.GetComponent<LODGroup>();
            if (group == null) group = go.AddComponent<LODGroup>();
            group.fadeMode = LODFadeMode.None;
            group.SetLODs(new[] { new LOD(0.5f, levels[0]), new LOD(0.2f, levels[1]), new LOD(0.1f, levels[2]) });
            group.RecalculateBounds();
            LOD[] lods = group.GetLODs();
            lods[0].screenRelativeTransitionHeight = lod.ScreenHeightAt(group.size, d0);
            lods[1].screenRelativeTransitionHeight = lod.ScreenHeightAt(group.size, d1);
            lods[2].screenRelativeTransitionHeight = lod.ScreenHeightAt(group.size, d2);
            group.SetLODs(lods);
        }

        private sealed class MeshData
        {
            public readonly List<Vector3> Vertices = new();
            public readonly List<Vector3> Normals = new();
            public readonly List<Vector2> Uvs = new();
            public readonly List<int> Triangles = new();

            public void Clear()
            {
                Vertices.Clear(); Normals.Clear(); Uvs.Clear(); Triangles.Clear();
            }
        }

        private static Renderer SpawnRenderer(PowerLineKitSO kit, Transform parent, PowerLineMeshes owner, string objectName,
                                              string meshName, MeshData data)
        {
            var mesh = new Mesh { name = meshName };
            if (data.Vertices.Count > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(data.Vertices);
            mesh.SetNormals(data.Normals);
            mesh.SetUVs(0, data.Uvs);
            mesh.SetTriangles(data.Triangles, 0);
            mesh.RecalculateBounds();
            owner.Add(mesh);

            var go = new GameObject(objectName);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = kit.WireMaterial;
            renderer.shadowCastingMode = kit.WireShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return renderer;
        }
    }
}
