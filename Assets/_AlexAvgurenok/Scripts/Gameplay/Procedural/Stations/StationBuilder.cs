using Avgurenok.API;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Per-frame time budget for streamed generation. Unlimited means synchronous build
    /// (scene start, editor preview): same code, no pauses.
    /// </summary>
    public sealed class StreamingBudget
    {
        private readonly Stopwatch _watch = new();
        private readonly double _milliseconds;

        public static StreamingBudget Unlimited => new(double.PositiveInfinity);

        public StreamingBudget(double milliseconds) => _milliseconds = milliseconds;

        public bool IsUnlimited => double.IsPositiveInfinity(_milliseconds);
        public bool Exhausted => !IsUnlimited && _watch.Elapsed.TotalMilliseconds >= _milliseconds;

        public void BeginFrame() => _watch.Restart();
    }

    /// <summary>
    /// Places a StationPlan in the world part by part (StationParts): kit modules, gates, spotlights, invisible barriers
    /// and the endless facade continuation of each shell line.
    /// </summary>
    public static class StationBuilder
    {
        // Barrier sits just behind the facade face (modules are thin shells, face at z ~ 0.5).
        private const float BarrierNear = 0.6f;
        private const float BarrierFar = 2.2f;
        // Tunnel mouth opening in the rear/front barrier; the tunnel (+/-3.8, top 8.1) is sealed by its own MeshCollider.
        private const float MouthHalfWidth = 4.0f;
        private const float MouthTop = 8.6f;
        private const float BarrierBottom = -4f;
        // Shell barriers run this far sideways, past the lake collider margin: nothing walks around a station.
        private const float EndlessHalfWidth = 20000f;
        private const string IceSuffix = "_Ice";

        private static readonly StationParts[] PartOrder = { StationParts.EntryShell, StationParts.Interior, StationParts.ExitShell };

        /// <summary>Build every part in parts (streamed; synchronous with an unlimited budget). The caller marks them built.</summary>
        public static IEnumerator BuildParts(StationKitSO kit, StationPlan plan, StationSite site, StationParts parts, StreamingBudget budget)
        {
            budget.BeginFrame();
            foreach (StationParts part in PartOrder)
            {
                if ((parts & part) == 0) continue;
                Transform root = site.PartRoot(part);

                for (int i = 0; i < plan.Items.Count; i++)
                {
                    StationPlacement item = plan.Items[i];
                    if (StationLayout.PartOf(item, plan) != part) continue;
                    if (IsUnseenRearFacade(item, plan)) continue;
                    StationModuleEntry module = IceVariant(kit, site, item) ?? kit.Get(item.Module);
                    if (module.Prefab == null) continue;

                    GameObject instance = Object.Instantiate(module.Prefab, root);
                    instance.name = $"{i:000}_{module.Name}";
                    instance.transform.SetLocalPositionAndRotation(item.Pose.Position, item.Pose.Rotation);
                    AddCulling(kit, instance);
                    if (IsFarTier(item, plan)) TagFarTier(instance);

                    if (item.Role == StationRole.Shop)
                    {
                        ShopCategory category = plan.ShopCategories.TryGetValue(i, out ShopCategory c) ? c : default;
                        foreach (IStationShopProp prop in instance.GetComponentsInChildren<IStationShopProp>(true))
                            prop.Bind(site, category);
                    }

                    if (item.Role == StationRole.Gate)
                    {
                        StationGate gate = instance.AddComponent<StationGate>();
                        gate.Setup(item.Gate, StationGate.DefaultTravelSeconds);
                        site.RegisterGate(gate);
                    }

                    if (budget.Exhausted) { yield return null; budget.BeginFrame(); }
                }

                // Static modules -> a few meshes per 64 m cell (draw calls); before lights, beacons and the extension.
                IEnumerator combine = StationMeshCombiner.CombinePart(root, budget);
                while (combine.MoveNext()) yield return combine.Current;

                if (part == StationParts.Interior)
                {
                    BuildLights(kit, plan, root);
                    BuildSideBarriers(plan, root);
                    continue;
                }

                bool rear = part == StationParts.EntryShell;
                BuildBeacons(kit, plan, root, rear);
                BuildShellBarrier(plan, root, rear);
                if (rear && plan.Kind == StationKind.Start) continue; // no rear facade to continue
                IEnumerator extension = BuildFacadeExtension(kit, plan, root, rear, budget);
                while (extension.MoveNext()) yield return extension.Current;
            }
        }

        /// <summary>
        /// The start station's rear facade (and its towers) faces nothing: the train starts inside and no leg lies behind.
        /// Never built; the barrier and the dead-end hall wall stay.
        /// </summary>
        private static bool IsUnseenRearFacade(StationPlacement item, StationPlan plan)
        {
            if (plan.Kind != StationKind.Start) return false;
            if (item.Role == StationRole.FacadeRear) return true;
            return item.Role == StationRole.Decor && item.Pose.Position.z < 0.5f
                && item.Module == StationLayout.FacadeTower(plan.Tiers);
        }

        /// <summary>
        /// Facade lines and the inclined towers on them: seen from the route up to the far tier radius
        /// (SphericalFarClip), so the 70-166 m walls never open onto the sky through the near-tier clip.
        /// Gates, tunnels and the interior stay near.
        /// </summary>
        private static bool IsFarTier(StationPlacement item, StationPlan plan)
            => item.Role is StationRole.FacadeRear or StationRole.FacadeFront
               || (item.Role == StationRole.Decor && item.Module == StationLayout.FacadeTower(plan.Tiers));

        /// <summary>
        /// Only the shader bit goes on the module renderers: plinths and towers keep their colliders on their own layer.
        /// StationMeshCombiner keeps bit carriers in meshes of their own and moves those into the FarTier layer.
        /// </summary>
        private static void TagFarTier(GameObject instance)
        {
            foreach (MeshRenderer r in instance.GetComponentsInChildren<MeshRenderer>(true))
                r.SetShaderUserValue(r.GetShaderUserValue() | SphericalFarClip.FarTierUserBit);
        }

        /// <summary>
        /// A module with an "_Ice" twin (the slanted towers) whose footprint is not all on land gets the twin: it reaches
        /// down into the frozen lake instead of hanging over it. Null = keep the planned module.
        /// </summary>
        private static StationModuleEntry IceVariant(StationKitSO kit, StationSite site, StationPlacement item)
        {
            if (!kit.TryGet(item.Module + IceSuffix, out StationModuleEntry ice) || ice.Prefab == null) return null;
            StationModuleEntry planned = kit.Get(item.Module);
            if (planned.Prefab == null) return null;

            Bounds bounds = default;
            bool any = false;
            foreach (MeshFilter mf in planned.Prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                Bounds b = mf.sharedMesh.bounds;
                if (!any) { bounds = b; any = true; }
                else bounds.Encapsulate(b);
            }
            if (!any) return null;

            Matrix4x4 toWorld = site.transform.localToWorldMatrix * Matrix4x4.TRS(item.Pose.Position, item.Pose.Rotation, Vector3.one);
            foreach (Vector2 k in new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 0.5f) })
            {
                var local = new Vector3(Mathf.Lerp(bounds.min.x, bounds.max.x, k.x), 0f, Mathf.Lerp(bounds.min.z, bounds.max.z, k.y));
                if (!site.IsLandAt(toWorld.MultiplyPoint3x4(local))) return ice;
            }
            return null;
        }

        private static void BuildBeacons(StationKitSO kit, StationPlan plan, Transform root, bool rear)
        {
            if (kit.BeaconPrefab == null) return;
            foreach ((StationPose pose, bool beaconRear) in plan.Beacons)
            {
                if (beaconRear != rear) continue;
                GameObject beacon = Object.Instantiate(kit.BeaconPrefab, root);
                beacon.name = kit.BeaconPrefab.name;
                beacon.transform.SetLocalPositionAndRotation(pose.Position, pose.Rotation);
            }
        }

        private static void BuildLights(StationKitSO kit, StationPlan plan, Transform root)
        {
            var lightsRoot = new GameObject("Lights").transform;
            lightsRoot.SetParent(root, false);

            // The scheme's lamp color replaces the kit's; the start station (seed 0) and schemes without one keep it.
            bool tinted = StationSite.TryResolveLook(kit, plan, out StationLook look) && look.HasLamp;

            for (int i = 0; i < plan.Lights.Count; i++)
            {
                (StationPose pose, StationLampKind kind) = plan.Lights[i];
                StationLampSettings lamp = kit.LampSettings(kind);
                if (tinted) lamp.Color = look.Lamp;
                AddSpot(kit, lightsRoot, $"Spot_{kind}_{i:00}", pose, lamp,
                    i < kit.ShadowedLights ? LightShadows.Hard : LightShadows.None);
            }

            // The altar beam lights the altar platform; it passes the trusses, so its shadow is a kit switch.
            for (int i = 0; i < plan.Beams.Count; i++)
            {
                StationLampSettings beam = kit.LampSettings(StationLampKind.Well);
                if (tinted) beam.Color = look.Lamp;
                AddSpot(kit, lightsRoot, $"Beam_{i:00}", plan.Beams[i], beam,
                    kit.ShadowedBeam ? LightShadows.Hard : LightShadows.None);
            }
        }

        /// <summary>Kit SpotLightPrefab (inactive: its volumetric cone reads the Light on enable) or a bare Light.</summary>
        private static void AddSpot(StationKitSO kit, Transform parent, string name, StationPose pose, StationLampSettings lamp,
            LightShadows shadows)
        {
            GameObject go = kit.SpotLightPrefab != null ? Object.Instantiate(kit.SpotLightPrefab, parent, false) : new GameObject();
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.SetLocalPositionAndRotation(pose.Position, Quaternion.Euler(90f, pose.Yaw, 0f));

            if (!go.TryGetComponent(out Light light)) light = go.AddComponent<Light>();
            light.type = LightType.Spot;
            light.color = lamp.Color;
            light.intensity = lamp.Intensity;
            light.range = lamp.Range;
            light.spotAngle = lamp.SpotAngle;
            light.innerSpotAngle = lamp.SpotAngle * lamp.InnerFraction;
            light.shadows = shadows;
            light.shadowStrength = kit.ShadowStrength;
#if UNITY_EDITOR
            light.lightmapBakeType = LightmapBakeType.Realtime; // editor-only API; built at runtime, so realtime anyway in players
#endif
            light.renderMode = LightRenderMode.Auto;
            go.SetActive(true);
        }

        /// <summary>
        /// Full-height invisible barrier behind a facade line, endless sideways, with the tunnel mouth left open
        /// (the gate seal closes it). Facades are thin shells, so a player could otherwise step onto an uncollided tier.
        /// </summary>
        private static void BuildShellBarrier(StationPlan plan, Transform root, bool rear)
        {
            var barriers = new GameObject("Barriers").transform;
            barriers.SetParent(root, false);
            float top = plan.FacadeHeight;
            if (rear) AddFacadeLine(barriers, "Rear", EndlessHalfWidth, top, BarrierNear, BarrierFar, mouth: plan.Kind == StationKind.Intermediate);
            else AddFacadeLine(barriers, "Front", EndlessHalfWidth, top, plan.Depth - BarrierFar, plan.Depth - BarrierNear, mouth: true);
        }

        /// <summary>Side walls of the block between the two facades: only someone inside the station can reach them.</summary>
        private static void BuildSideBarriers(StationPlan plan, Transform root)
        {
            var barriers = new GameObject("Barriers").transform;
            barriers.SetParent(root, false);
            float hw = plan.FacadeHalfWidth, top = plan.FacadeHeight, depth = plan.Depth;
            AddBox(barriers, "Side_L", new Vector3(-hw + BarrierNear, BarrierBottom, 0f), new Vector3(-hw + BarrierFar, top, depth));
            AddBox(barriers, "Side_R", new Vector3(hw - BarrierFar, BarrierBottom, 0f), new Vector3(hw - BarrierNear, top, depth));
        }

        /// <summary>
        /// Prototypes StationFacadeExtension instances along the line: one plain column (base, tiers, top) and its inclined
        /// tower, each merged into one mesh, plus the column's flat far slab (StationFacadeSlab). The base reaches 4 m
        /// below ground, so over the lake it stands in the ice. No colliders: the endless barrier blocks.
        /// </summary>
        private static IEnumerator BuildFacadeExtension(StationKitSO kit, StationPlan plan, Transform root, bool rear, StreamingBudget budget)
        {
            string ft = plan.Style.Facade;
            bool lean = ft == "Overhang";
            var line = new GameObject(rear ? "FacadeExtension_Rear" : "FacadeExtension_Front");
            line.transform.SetParent(root, false);
            line.transform.SetLocalPositionAndRotation(new Vector3(0f, 0f, rear ? 0f : plan.Depth), Quaternion.Euler(0f, rear ? 0f : 180f, 0f));
            StationFacadeExtension extension = line.AddComponent<StationFacadeExtension>();

            var column = new GameObject("Column").transform;
            column.SetParent(line.transform, false);
            var bands = new List<StationFacadeSlab.Band>
            {
                new(AddModule(kit, $"Facade{ft}_Base", column, 0f), StationLayout.Tier),
            };
            for (int t = 1; t <= plan.Tiers; t++)
                bands.Add(new(AddModule(kit, lean ? $"Facade{ft}_Tier{t}" : $"Facade{ft}_Tier", column, StationLayout.Tier * t), StationLayout.Tier * (t + 1)));
            bands.Add(new(AddModule(kit, $"Facade{ft}_Top" + (lean ? plan.Tiers.ToString() : string.Empty), column, StationLayout.Tier * (plan.Tiers + 1)), plan.FacadeHeight));

            // The tower stands on its own root (same frame): the extension draws it only on the slots that carry one.
            Transform tower = null;
            StationSocket? buttress = null;
            if (plan.Style.FacadeButtress > 0 && kit.TryGet($"Facade{ft}_Base", out StationModuleEntry baseModule))
                foreach (StationSocket s in baseModule.Sockets)
                    if (s.Tag == "Buttress") buttress = s;
            if (buttress is StationSocket b)
            {
                tower = new GameObject("Tower").transform;
                tower.SetParent(line.transform, false);
                // The _Ice twin: its shaft also reaches down through the lake, and on land it is simply buried.
                string towerModule = StationLayout.FacadeTower(plan.Tiers);
                AddModule(kit, kit.TryGet(towerModule + IceSuffix, out _) ? towerModule + IceSuffix : towerModule, tower, 0f)
                    ?.SetLocalPositionAndRotation(b.Position, Quaternion.Euler(0f, b.Yaw, 0f));
            }

            foreach (Collider collider in line.GetComponentsInChildren<Collider>(true))
                DestroyAny(collider);
            Mesh slab = StationFacadeSlab.Build(column, bands, out Material[] slabMaterials); // reads the kit meshes: before merging
            StationMeshCombiner.CombineNow(column);
            if (tower != null) StationMeshCombiner.CombineNow(tower);
            if (budget.Exhausted) { yield return null; budget.BeginFrame(); }

            extension.Setup(kit, column, tower, slab, slabMaterials, plan.FacadeSegmentsPerSide, plan.Style);
            // Prototypes only: their merged meshes stay alive (RuntimeMeshOwner) while the extension draws them.
            column.gameObject.SetActive(false);
            if (tower != null) tower.gameObject.SetActive(false);
        }

        private static Transform AddModule(StationKitSO kit, string moduleName, Transform column, float y)
        {
            if (!kit.TryGet(moduleName, out StationModuleEntry module) || module.Prefab == null) return null;
            GameObject instance = Object.Instantiate(module.Prefab, column);
            instance.name = moduleName;
            instance.transform.SetLocalPositionAndRotation(new Vector3(0f, y, 0f), Quaternion.identity);
            AddCulling(kit, instance);
            return instance.transform;
        }

        /// <summary>
        /// One-level LODGroup: small or distant modules drop out of culling and draw submission entirely.
        /// Prefabs with their own LODGroup keep it.
        /// </summary>
        private static void AddCulling(StationKitSO kit, GameObject instance)
        {
            if (kit.CullScreenHeight <= 0f || instance.GetComponentInChildren<LODGroup>(true) != null) return;
            Renderer[] renderers = instance.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) return;

            LODGroup group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(kit.CullScreenHeight, renderers) });
            group.RecalculateBounds();
        }

        private static void DestroyAny(Object target)
        {
            if (Application.isPlaying) Object.Destroy(target);
            else Object.DestroyImmediate(target);
        }

        private static void AddFacadeLine(Transform parent, string name, float hw, float top, float z0, float z1, bool mouth)
        {
            if (!mouth)
            {
                AddBox(parent, name, new Vector3(-hw, BarrierBottom, z0), new Vector3(hw, top, z1));
                return;
            }
            AddBox(parent, name + "_L", new Vector3(-hw, BarrierBottom, z0), new Vector3(-MouthHalfWidth, top, z1));
            AddBox(parent, name + "_R", new Vector3(MouthHalfWidth, BarrierBottom, z0), new Vector3(hw, top, z1));
            AddBox(parent, name + "_Lintel", new Vector3(-MouthHalfWidth, MouthTop, z0), new Vector3(MouthHalfWidth, top, z1));
        }

        private static void AddBox(Transform parent, string name, Vector3 min, Vector3 max)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            BoxCollider box = go.AddComponent<BoxCollider>();
            box.center = (min + max) * 0.5f;
            box.size = max - min;
        }
    }
}
