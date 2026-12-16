using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// IRON MAW/Railroad/Rebuild Landmark Kit: spike prefabs from Models/Landmarks/Spikes.fbx, the pyramid landmark (colliders,
/// sun shelter + interior fog boxes, floor loot points), the Carrier wreck (static snowed copy of the locomotive hull,
/// unlit by the train bake), the queue light, and LandmarkKit.asset; wires the kit into RailroadGenerator (Game.unity open)
/// and LandmarkLootSpawner onto Locomotive.prefab. Idempotent.
/// </summary>
public static class LandmarkKitBuilder
{
    private const string Root = "Assets/_AlexAvgurenok/";
    private const string Out = Root + "Procedural/Landmarks/";
    private const string KitPath = Root + "Settings/Procedural/LandmarkKit.asset";
    private const string SpikesFbx = Root + "Models/Landmarks/Spikes.fbx";
    private const string ConcreteMat = Root + "Materials&Textures/Buildings/Mat_Buildings_Snow.mat";
    private const string PyramidSource = Root + "Prefabs/Buildings/Building_pyramid.prefab";
    private const string BeaconPath = Root + "Prefabs/Buildings/BeaconMast.prefab";
    private const string LocomotivePath = Root + "Prefabs/Locomotive.prefab";
    private const string Modules = Root + "Procedural/Stations/Modules/";
    private const string Items = Root + "Prefabs/HeldItems/";
    private const string WreckMats = Root + "Materials&Textures/Landmarks/Wreck/";
    private const string StakeLog = Root + "Winter_pack/Prefabs/Props/Log_02.prefab";
    private const string PaperMat = Root + "Materials&Textures/Paper/M_PaperSheet.mat";
    private const string StakePaperMat = Root + "Materials&Textures/Landmarks/Mat_TrailStakePaper.mat";

    // Pyramid interior (measured in Blender): a square turned 45 deg, half diagonal 7.295 - 0.3635 * y, floor at 0.28.
    private const float PyramidDiagAt0 = 7.295f, PyramidDiagSlope = 0.3635f, PyramidFloor = 0.28f;
    private static readonly Vector3 ProbeSpot = new(50000f, 0f, 50000f);

    [MenuItem("IRON MAW/Railroad/Rebuild Landmark Kit")]
    public static void Rebuild()
    {
        Directory.CreateDirectory(Out + "Prefabs");
        Directory.CreateDirectory(Out + "Meshes");
        Directory.CreateDirectory(WreckMats);

        var concrete = AssetDatabase.LoadAssetAtPath<Material>(ConcreteMat);
        if (concrete == null) concrete = FindMaterial("Mat_Buildings_Snow");
        if (concrete == null) { Debug.LogError($"[{nameof(LandmarkKitBuilder)}] Mat_Buildings_Snow not found."); return; }
        if (!concrete.enableInstancing) { concrete.enableInstancing = true; EditorUtility.SetDirty(concrete); }

        List<LandmarkPiece> spikes = new(), shards = new();
        foreach (Mesh mesh in AssetDatabase.LoadAllAssetsAtPath(SpikesFbx).OfType<Mesh>())
        {
            LandmarkPiece piece = SpikePrefab(mesh, concrete);
            (mesh.name.Contains("Shard") ? shards : spikes).Add(piece);
        }
        if (spikes.Count == 0) { Debug.LogError($"[{nameof(LandmarkKitBuilder)}] No meshes in {SpikesFbx}."); return; }
        spikes.Sort((a, b) => b.Height.CompareTo(a.Height));

        GameObject pyramid = BuildPyramid();
        GameObject wreck = BuildWreck(concrete, out float wreckRadius);
        GameObject light = BuildQueueLight();

        var kit = AssetDatabase.LoadAssetAtPath<LandmarkKitSO>(KitPath);
        if (kit == null)
        {
            kit = ScriptableObject.CreateInstance<LandmarkKitSO>();
            AssetDatabase.CreateAsset(kit, KitPath);
        }
        kit.EditorSetPieces(
            spikes.ToArray(), shards.ToArray(), pyramid, wreck, Item("Fuel/Meat"),
            Module("Decor_QueueBarrier"), Module("Decor_BenchRow"),
            new[] { Module("Decor_Loudspeakers"), Module("Decor_TVStack"), Module("Decor_Loudspeakers") },
            Module("Decor_Signal"), light, AssetDatabase.LoadAssetAtPath<GameObject>(BeaconPath),
            new[] { Item("PaperSheet") },
            new[] { Module("Decor_Signal"), Module("Decor_BenchRow"), Module("Decor_Loudspeakers"), Module("Decor_TVStack"),
                    Module("Decor_BufferStop"), Module("Decor_QueueBarrier") },
            Remnants(),
            new[] { Loot("Fuel/CoalSmall", 1f), Loot("Fuel/CoalBig", 0.4f) },
            System.Array.Empty<HeldItemBase>()); // no trail bait: the trail itself is the reward
        SerializedObject so = new(kit);
        so.FindProperty("_wreckRadius").floatValue = wreckRadius;
        so.FindProperty("_pyramidRadius").floatValue = 11.5f; // outer square corners + columns
        so.FindProperty("_trailStake").objectReferenceValue = BuildTrailStake();
        so.FindProperty("_trailFlashlight").objectReferenceValue = Item("Instruments/Flashlight");
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(kit);
        AssetDatabase.SaveAssets();

        WireGenerator(kit);
        Debug.Log($"[{nameof(LandmarkKitBuilder)}] Landmark kit rebuilt: {spikes.Count} spikes, {shards.Count} shards, pyramid, wreck (r {wreckRadius:F1}) -> {KitPath}", kit);
    }

    private static LandmarkPiece SpikePrefab(Mesh mesh, Material material)
    {
        var go = new GameObject(mesh.name);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = material;
        go.AddComponent<MeshCollider>().sharedMesh = mesh;
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(go, $"{Out}Prefabs/{mesh.name}.prefab");
        Object.DestroyImmediate(go);

        // Footprint = the trunk at the ground (branches start higher up and do not count).
        float radius = 0.3f;
        foreach (Vector3 v in mesh.vertices)
            if (v.y < 1f) radius = Mathf.Max(radius, new Vector2(v.x, v.z).magnitude);
        return new LandmarkPiece { Prefab = prefab, Radius = radius, Height = mesh.bounds.max.y };
    }

    /// <summary>Trash trail stake: a thin Winter pack log stuck upright with two signal-orange sheets glued on (+Z face).</summary>
    private static GameObject BuildTrailStake()
    {
        const float Height = 2.6f, Sink = 0.35f;
        var log = AssetDatabase.LoadAssetAtPath<GameObject>(StakeLog);
        MeshFilter source = log != null ? log.GetComponentsInChildren<MeshFilter>().Where(f => f.sharedMesh != null)
            .OrderByDescending(f => f.sharedMesh.vertexCount).FirstOrDefault() : null;
        if (source == null) { Debug.LogError($"[{nameof(LandmarkKitBuilder)}] Stake log mesh missing: {StakeLog}"); return null; }

        var paper = AssetDatabase.LoadAssetAtPath<Material>(StakePaperMat);
        if (paper == null)
        {
            paper = new Material(AssetDatabase.LoadAssetAtPath<Material>(PaperMat));
            AssetDatabase.CreateAsset(paper, StakePaperMat);
        }
        paper.SetColor("_BaseColor", (Color)PaperSheetArt.TrailPaperColor);
        paper.enableInstancing = true;
        EditorUtility.SetDirty(paper);

        var root = new GameObject("TrailStake");
        Mesh mesh = source.sharedMesh;
        Bounds mb = mesh.bounds; // long axis X
        float s = (Height + Sink) / mb.size.x;
        var pole = new GameObject("Pole");
        pole.transform.SetParent(root.transform, false);
        pole.transform.localRotation = Quaternion.Euler(0f, 0f, 90f); // mesh +X -> up
        pole.transform.localScale = Vector3.one * s;
        pole.transform.localPosition = new Vector3(mb.center.y * s, -Sink - mb.min.x * s, -mb.center.z * s);
        pole.AddComponent<MeshFilter>().sharedMesh = mesh;
        pole.AddComponent<MeshRenderer>().sharedMaterials = source.GetComponent<MeshRenderer>().sharedMaterials;

        float front = Mathf.Max(mb.size.y, mb.size.z) * s * 0.5f + 0.01f;
        Mesh quad = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
        Mesh cylinder = Resources.GetBuiltinResource<Mesh>("Cylinder.fbx");
        Material steel = AssetDatabase.LoadAssetAtPath<Material>(Root + "Materials&Textures/rustyMetalSheet/Mat_rustyMetalSheet.mat");
        float[] heights = { Height - 0.45f, Height - 1.05f };
        var sheets = new Transform[heights.Length];
        var prints = new MeshRenderer[heights.Length];
        var nails = new Transform[heights.Length];
        for (int i = 0; i < heights.Length; i++)
        {
            // Sheet pivot sits on the pole face; the print quad faces +Z (outward), the plain back faces the pole.
            sheets[i] = new GameObject($"Sheet{i}").transform;
            sheets[i].SetParent(root.transform, false);
            sheets[i].localPosition = new Vector3(0f, heights[i], front);
            prints[i] = Part("Print", sheets[i], quad, paper, new Vector3(0f, 0f, 0.003f), Quaternion.Euler(0f, 180f, 0f), new Vector3(0.3f, 0.42f, 1f));
            Part("Back", sheets[i], quad, paper, new Vector3(0f, 0f, 0.002f), Quaternion.identity, new Vector3(0.3f, 0.42f, 1f));

            // Big nail: head outside the sheet, shaft into the log (cylinder axis Y -> Z via the shaft rotation).
            nails[i] = new GameObject("Nail").transform;
            nails[i].SetParent(sheets[i], false);
            nails[i].localPosition = new Vector3(0f, 0.15f, 0.006f);
            Part("Head", nails[i], cylinder, steel, Vector3.zero, Quaternion.Euler(90f, 0f, 0f), new Vector3(0.035f, 0.003f, 0.035f));
            Part("Shaft", nails[i], cylinder, steel, new Vector3(0f, 0f, -0.05f), Quaternion.Euler(90f, 0f, 0f), new Vector3(0.012f, 0.05f, 0.012f));
        }

        var stake = root.AddComponent<TrailStake>();
        var stakeSo = new SerializedObject(stake);
        stakeSo.FindProperty("_font").objectReferenceValue =
            AssetDatabase.LoadAssetAtPath<GameObject>(Items + "PaperSheet.prefab").GetComponent<PaperSheet>().Font;
        SetArray(stakeSo.FindProperty("_sheets"), sheets);
        SetArray(stakeSo.FindProperty("_prints"), prints);
        SetArray(stakeSo.FindProperty("_nails"), nails);
        stakeSo.ApplyModifiedPropertiesWithoutUndo();

        var capsule = root.AddComponent<CapsuleCollider>();
        capsule.radius = Mathf.Max(0.08f, front);
        capsule.height = Height;
        capsule.center = new Vector3(0f, Height * 0.5f, 0f);

        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, $"{Out}Prefabs/TrailStake.prefab");
        Object.DestroyImmediate(root);
        return prefab;
    }

    private static MeshRenderer Part(string name, Transform parent, Mesh mesh, Material material, Vector3 position, Quaternion rotation, Vector3 scale)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.SetLocalPositionAndRotation(position, rotation);
        go.transform.localScale = scale;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = ShadowCastingMode.Off;
        return r;
    }

    private static void SetArray(SerializedProperty array, Object[] values)
    {
        array.arraySize = values.Length;
        for (int i = 0; i < values.Length; i++) array.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
    }

    private static GameObject BuildPyramid()
    {
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(PyramidSource);
        var root = new GameObject("Landmark_Pyramid");
        var building = (GameObject)PrefabUtility.InstantiatePrefab(source, root.transform);
        foreach (MeshFilter mf in building.GetComponentsInChildren<MeshFilter>())
            if (mf.sharedMesh != null && mf.name != "Spire") mf.gameObject.AddComponent<MeshCollider>().sharedMesh = mf.sharedMesh;

        Transform doorway = building.GetComponentsInChildren<Transform>().FirstOrDefault(t => t.name == "Doorway");
        var door = new GameObject(LandmarkNames.Door).transform;
        door.SetParent(root.transform, false);
        door.localPosition = doorway != null ? doorway.position : Vector3.forward * 8f;

        // Interior frame: the room is a square turned 45 degrees.
        var interior = new GameObject("Interior").transform;
        interior.SetParent(root.transform, false);
        interior.localRotation = Quaternion.Euler(0f, 45f, 0f);

        // Sun: 1.5 m bands, each box as wide as the room at its top (the walls lean in); the margin covers the band below.
        var boxes = new List<(string, Vector3, Vector3)>();
        for (float y = 0f; y < 10.4f; y += 1.5f) boxes.Add(($"Band{y:F1}", new Vector3(0f, y + 0.75f, 0f), Square(y + 1.5f, 1.5f)));
        boxes.Add(("Top", new Vector3(0f, 12f, 0f), Square(13.5f, 3f)));
        var shelter = interior.gameObject.AddComponent<SunShelter>();
        // Walls are 0.32 m: inset + margin keep the outer skin (plus the shader's 0.3 m probe) past margin+fade,
        // while margin still covers the 0.385 m lean gap at each band's bottom.
        SetBoxes(new SerializedObject(shelter), "_boxes", boxes, ("_margin", 0.45f));

        var fog = interior.gameObject.AddComponent<InteriorLightVolumes>();
        SetBoxes(new SerializedObject(fog), "_volumes",
            new List<(string, Vector3, Vector3)> { ("Low", new Vector3(0f, 2.5f, 0f), Square(5f, 5f)), ("High", new Vector3(0f, 8f, 0f), Square(11f, 6f)) },
            ("_margin", 0.05f));
        SerializedObject fogSo = new(fog);
        fogSo.FindProperty("_ownRoot").objectReferenceValue = root.transform;
        fogSo.ApplyModifiedPropertiesWithoutUndo();

        // Loot: a grid over the floor, kept only where a ray down lands on the floor itself (never in a wall).
        var points = new GameObject("LootPoints").transform;
        points.SetParent(interior, false);
        // Probe far from the open scene's own colliders (the train sits at the origin).
        root.transform.position = ProbeSpot;
        Physics.SyncTransforms();
        int kept = 0;
        float half = (PyramidDiagAt0 - PyramidDiagSlope * 1f) / Mathf.Sqrt(2f) - 1.1f;
        for (float x = -half; x <= half + 0.01f; x += 1.3f)
        for (float z = -half; z <= half + 0.01f; z += 1.3f)
        {
            Vector3 top = interior.TransformPoint(new Vector3(x, 2f, z));
            if (!Physics.Raycast(top, Vector3.down, out RaycastHit hit, 3f) || hit.point.y > PyramidFloor + 0.3f) continue;
            if (Physics.CheckSphere(hit.point + Vector3.up * 0.7f, 0.45f)) continue; // a column or wall
            var p = new GameObject($"Loot_{kept++:00}").transform;
            p.SetParent(points, true);
            p.position = hit.point;
            p.gameObject.AddComponent<LandmarkLootPoint>();
        }
        root.transform.position = Vector3.zero;
        if (kept == 0) Debug.LogError($"[{nameof(LandmarkKitBuilder)}] Pyramid: no floor loot points (floor colliders missing?).");

        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, Out + "Prefabs/Landmark_Pyramid.prefab");
        Object.DestroyImmediate(root);
        Debug.Log($"[{nameof(LandmarkKitBuilder)}] Pyramid: {kept} floor loot points.");
        return prefab;
    }

    // Box size in the interior frame: as wide as the room at height top, given height.
    private static Vector3 Square(float top, float height)
    {
        const float inset = 0.05f; // per side, from the inner wall face
        float side = (PyramidDiagAt0 - PyramidDiagSlope * top) * Mathf.Sqrt(2f) - 2f * inset;
        return new Vector3(side, height, side);
    }

    private static void SetBoxes(SerializedObject so, string field, List<(string Name, Vector3 Center, Vector3 Size)> boxes, (string, float) margin)
    {
        SerializedProperty list = so.FindProperty(field);
        list.arraySize = boxes.Count;
        for (int i = 0; i < boxes.Count; i++)
        {
            SerializedProperty e = list.GetArrayElementAtIndex(i);
            e.FindPropertyRelative("Name").stringValue = boxes[i].Name;
            e.FindPropertyRelative("Center").vector3Value = boxes[i].Center;
            e.FindPropertyRelative("Size").vector3Value = boxes[i].Size;
        }
        so.FindProperty(margin.Item1).floatValue = margin.Item2;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    /// <summary>The locomotive's outer hull and running gear in one static mesh, upside down, half sunk, snowed over.</summary>
    private static GameObject BuildWreck(Material snowTemplate, out float radius)
    {
        var loco = AssetDatabase.LoadAssetAtPath<GameObject>(LocomotivePath);
        Transform body = loco.transform.Find("Cowcatcher");
        Matrix4x4 toRoot = loco.transform.worldToLocalMatrix;
        var dark = new List<CombineInstance>();
        var steel = new List<CombineInstance>();
        foreach (MeshRenderer r in body.GetComponentsInChildren<MeshRenderer>(true))
        {
            string path = AnimationUtility.CalculateTransformPath(r.transform, body);
            if (path.Contains("Interior_Group") || !r.enabled) continue;
            var mf = r.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) continue;
            List<CombineInstance> target = IsRunningGear(path) ? dark : steel;
            Material[] mats = r.sharedMaterials;
            for (int s = 0; s < mf.sharedMesh.subMeshCount && s < mats.Length; s++)
            {
                if (mats[s] == null) continue;
                target.Add(new CombineInstance { mesh = mf.sharedMesh, subMeshIndex = s, transform = toRoot * r.transform.localToWorldMatrix });
            }
        }

        Texture baseMap = snowTemplate.GetTexture("_BaseMap");
        Material darkMat = WreckMaterial("W_WreckDark", new Color(0.13f, 0.13f, 0.14f), baseMap, snowTemplate);
        Material steelMat = WreckMaterial("W_WreckSteel", new Color(0.42f, 0.45f, 0.48f), baseMap, snowTemplate);
        if (dark.Count == 0 || steel.Count == 0)
            Debug.LogWarning($"[{nameof(LandmarkKitBuilder)}] Wreck: {dark.Count} running-gear and {steel.Count} hull pieces found; check the locomotive hierarchy names.");

        var parts = new List<CombineInstance>();
        var materials = new List<Material>();
        foreach ((List<CombineInstance> list, Material material) in new[] { (dark, darkMat), (steel, steelMat) })
        {
            if (list.Count == 0) continue;
            var merged = new Mesh { indexFormat = IndexFormat.UInt32 };
            merged.CombineMeshes(list.ToArray(), true, true);
            parts.Add(new CombineInstance { mesh = merged, transform = Matrix4x4.identity });
            materials.Add(material);
        }
        var mesh = new Mesh { name = "CarrierWreck", indexFormat = IndexFormat.UInt32 };
        mesh.CombineMeshes(parts.ToArray(), false, true);
        mesh.RecalculateBounds();
        // Keep the locomotive's exact vertex layout and NO mesh compression: the wreck's vertex bytes repeat
        // Cowcatcher.fbx, so Brotli packs them almost for free. Measured web .data.br 2026-12-09 (vs this layout):
        // High mesh compression without color/uv1 +102 KB, Float16 normals without color/uv1 +41 KB, Float32 without
        // color/uv1 +27 KB, although every variant is smaller uncompressed.
        Avgurenok.Editor.MeshVertexSlim.Apply(mesh, materials, halfFormats: false);
        foreach (CombineInstance p in parts) Object.DestroyImmediate(p.mesh);
        string meshPath = Out + "Meshes/CarrierWreck.asset";
        var existing = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
        if (existing != null) { EditorUtility.CopySerialized(mesh, existing); Object.DestroyImmediate(mesh); mesh = existing; }
        else AssetDatabase.CreateAsset(mesh, meshPath);
        MeshUtility.SetMeshCompression(mesh, ModelImporterMeshCompression.Off);
        EditorUtility.SetDirty(mesh);

        var root = new GameObject("Landmark_CarrierWreck");
        var hull = new GameObject("Hull").transform;
        hull.SetParent(root.transform, false);
        // Upside down, rolled a little past flat and nose down: it came off at speed.
        hull.localRotation = Quaternion.Euler(-4f, 0f, 168f);
        hull.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
        hull.gameObject.AddComponent<MeshRenderer>().sharedMaterials = materials.ToArray();
        hull.gameObject.AddComponent<MeshCollider>().sharedMesh = mesh;

        Bounds b = GeometryUtility.CalculateBounds(mesh.vertices, hull.localToWorldMatrix);
        hull.localPosition = new Vector3(-b.center.x, -b.min.y - 0.7f, -b.center.z); // sunk 0.7 m into the snow
        radius = new Vector2(b.extents.x, b.extents.z).magnitude;

        // Loot: spilled on the ground around it, never under the hull, plus a few spots inside the hull (the upturned
        // cab is a cavity a Contributor can climb into). Total stays 36, so the spawner's size factor is unchanged.
        var points = new GameObject("LootPoints").transform;
        points.SetParent(root.transform, false);
        List<Vector3> inside = WreckInsideSpots(root, hull.GetComponent<MeshCollider>(), 4);
        for (int i = 0; i < inside.Count; i++)
        {
            var p = new GameObject($"Inside_{i:00}").transform;
            p.SetParent(points, false);
            p.localPosition = inside[i];
            p.gameObject.AddComponent<LandmarkLootPoint>().EditorSetInside(true);
        }
        var rng = new System.Random(7);
        for (int i = 0; i < 36 - inside.Count; i++)
        {
            float a = (float)(rng.NextDouble() * Mathf.PI * 2.0), off = 1.3f + (float)rng.NextDouble() * 4f;
            var p = new GameObject($"Loot_{i:00}").transform;
            p.SetParent(points, false);
            p.localPosition = new Vector3(Mathf.Cos(a) * (b.extents.x + off), 0f, Mathf.Sin(a) * (b.extents.z + off));
            p.gameObject.AddComponent<LandmarkLootPoint>();
        }

        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, Out + "Prefabs/Landmark_CarrierWreck.prefab");
        Object.DestroyImmediate(root);
        return prefab;
    }

    /// <summary>
    /// Ground spots under the upturned hull with a roof (>= 1.5 m) and hull walls on both sides within 3 m: the cab cavity.
    /// Measured at the probe spot with back faces on (the hull is a single shell). Root-local, at most <paramref name="max"/>,
    /// at least 1 m apart.
    /// </summary>
    private static List<Vector3> WreckInsideSpots(GameObject root, MeshCollider hull, int max)
    {
        var spots = new List<Vector3>();
        Vector3 home = root.transform.position;
        bool backfaces = Physics.queriesHitBackfaces;
        try
        {
            root.transform.position = ProbeSpot;
            Physics.SyncTransforms();
            Physics.queriesHitBackfaces = true;
            Bounds b = hull.bounds;
            var candidates = new List<Vector3>();
            for (float z = b.min.z; z <= b.max.z; z += 0.5f)
                for (float x = b.min.x; x <= b.max.x; x += 0.5f)
                {
                    Vector3 ground = new(x, ProbeSpot.y + 0.05f, z);
                    Vector3 chest = ground + Vector3.up * 0.5f;
                    if (!hull.Raycast(new Ray(ground, Vector3.up), out RaycastHit roof, 12f) || roof.distance < 1.5f) continue;
                    if (!hull.Raycast(new Ray(chest, Vector3.left), out _, 3f) || !hull.Raycast(new Ray(chest, Vector3.right), out _, 3f)) continue;
                    if (Physics.CheckSphere(ground + Vector3.up * 0.4f, 0.3f)) continue;
                    candidates.Add(ground - ProbeSpot);
                }
            // Deterministic pick: middle of the cavity first.
            Vector3 mid = Vector3.zero;
            foreach (Vector3 c in candidates) mid += c;
            if (candidates.Count > 0) mid /= candidates.Count;
            candidates.Sort((a, c) => (a - mid).sqrMagnitude.CompareTo((c - mid).sqrMagnitude));
            foreach (Vector3 c in candidates)
            {
                if (spots.Count >= max) break;
                bool far = true;
                foreach (Vector3 s in spots) far &= (s - c).sqrMagnitude >= 1f;
                if (far) spots.Add(new Vector3(c.x, 0f, c.z));
            }
        }
        finally
        {
            Physics.queriesHitBackfaces = backfaces;
            root.transform.position = home;
            Physics.SyncTransforms();
        }
        if (spots.Count == 0) Debug.LogWarning($"[{nameof(LandmarkKitBuilder)}] Wreck: no cavity under the hull found; no inside loot spots.");
        return spots;
    }

    // Underbody and running gear: bogies, frames, wheelsets, the porch underside.
    private static bool IsRunningGear(string path)
    {
        foreach (string part in path.Split('/'))
            if (part.StartsWith("Bogie", System.StringComparison.OrdinalIgnoreCase) || part == "Porch_Under"
                || part.IndexOf("Frame", System.StringComparison.OrdinalIgnoreCase) >= 0
                || part.IndexOf("Wheelset", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        return false;
    }

    /// <summary>Plain (non-atlas) PSX Lit material with snow on upward faces; state copied from a known-good snow material.</summary>
    private static Material WreckMaterial(string name, Color color, Texture baseMap, Material template)
    {
        Shader shader = Shader.Find("IRON MAW/PSX Lit");
        if (shader == null) { Debug.LogError($"[{nameof(LandmarkKitBuilder)}] Shader 'IRON MAW/PSX Lit' not found."); return null; }
        string path = $"{WreckMats}{name}.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(shader);
            AssetDatabase.CreateAsset(mat, path);
        }
        mat.shader = shader;
        mat.CopyPropertiesFromMaterial(template);
        mat.name = name;
        mat.SetTexture("_BaseMap", baseMap);
        mat.SetTextureScale("_BaseMap", Vector2.one);
        mat.SetColor("_BaseColor", color);
        mat.SetFloat("_UseVertexColor", 0f);
        mat.DisableKeyword("_VERTEXCOLOR_ON");
        mat.SetFloat("_AtlasEnabled", 0f);
        mat.SetFloat("_AtlasUV2", 0f);
        mat.DisableKeyword("_PSX_ATLAS");
        mat.DisableKeyword("_PSX_ATLAS_UV2");
        // A dead machine: no glowing lamps.
        mat.SetFloat("_EmissionEnabled", 0f);
        mat.SetColor("_EmissionColor", Color.black);
        mat.DisableKeyword("_EMISSION");
        mat.SetFloat("_SnowEnabled", 1f);
        mat.EnableKeyword("_PSX_SNOW");
        mat.SetFloat("_SnowAmount", 1f);
        mat.SetFloat("_SnowBreakup", 0.25f);
        mat.enableInstancing = true;
        EditorUtility.SetDirty(mat);
        return mat;
    }

    private static GameObject BuildQueueLight()
    {
        var go = new GameObject("Landmark_QueueLight");
        var light = go.AddComponent<Light>();
        light.type = LightType.Point;
        light.range = 14f;
        light.intensity = 6f;
        light.color = new Color(0.894f, 0.941f, 0.839f); // station fluorescent #E4F0D6
        light.shadows = LightShadows.None;
        light.lightmapBakeType = LightmapBakeType.Realtime;
        var response = go.AddComponent<FogLightResponse>();
        SerializedObject so = new(response);
        so.FindProperty("_volumetric").boolValue = true;
        so.FindProperty("_fogMultiplier").floatValue = 3f;
        so.FindProperty("_fogShadows").boolValue = false;
        so.ApplyModifiedPropertiesWithoutUndo();
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(go, Out + "Prefabs/Landmark_QueueLight.prefab");
        Object.DestroyImmediate(go);
        return prefab;
    }

    private static LandmarkLootEntry[] Remnants() =>
        AssetDatabase.FindAssets("t:Prefab", new[] { Items + "Remnants" })
            .Select(AssetDatabase.GUIDToAssetPath)
            .Select(AssetDatabase.LoadAssetAtPath<GameObject>)
            .Where(g => g != null && g.GetComponent<HeldItemBase>() != null)
            .Select(g => new LandmarkLootEntry { Prefab = g.GetComponent<HeldItemBase>(), Weight = g.name == "WoodBoxBig" ? 0.5f : 1f })
            .ToArray();

    private static LandmarkLootEntry Loot(string path, float weight) => new() { Prefab = Item(path), Weight = weight };

    private static HeldItemBase Item(string path)
    {
        var go = AssetDatabase.LoadAssetAtPath<GameObject>(Items + path + ".prefab");
        if (go == null) Debug.LogError($"[{nameof(LandmarkKitBuilder)}] Item prefab missing: {path}");
        return go != null ? go.GetComponent<HeldItemBase>() : null;
    }

    private static LandmarkPiece Module(string name)
    {
        var go = AssetDatabase.LoadAssetAtPath<GameObject>(Modules + name + ".prefab");
        if (go == null) { Debug.LogError($"[{nameof(LandmarkKitBuilder)}] Station module missing: {name}"); return default; }
        var b = new Bounds();
        bool any = false;
        foreach (MeshFilter mf in go.GetComponentsInChildren<MeshFilter>())
        {
            if (mf.sharedMesh == null) continue;
            Bounds wb = GeometryUtility.CalculateBounds(mf.sharedMesh.vertices, go.transform.worldToLocalMatrix * mf.transform.localToWorldMatrix);
            if (!any) { b = wb; any = true; } else b.Encapsulate(wb);
        }
        return new LandmarkPiece { Prefab = go, Radius = Mathf.Max(b.extents.x, b.extents.z), Height = b.max.y };
    }

    private static Material FindMaterial(string name) =>
        AssetDatabase.FindAssets($"{name} t:Material").Select(AssetDatabase.GUIDToAssetPath)
            .Select(AssetDatabase.LoadAssetAtPath<Material>).FirstOrDefault(m => m != null && m.name == name);

    private static void WireGenerator(LandmarkKitSO kit)
    {
        RailroadGenerator generator = Object.FindAnyObjectByType<RailroadGenerator>(FindObjectsInactive.Include);
        if (generator == null)
        {
            Debug.LogWarning($"[{nameof(LandmarkKitBuilder)}] Game.unity is not open: RailroadGenerator not wired (open it and rerun).");
            return;
        }
        generator.EditorSetLandmarks(kit);
        if (!generator.TryGetComponent(out LandmarkLootSpawner _)) generator.gameObject.AddComponent<LandmarkLootSpawner>();
        EditorUtility.SetDirty(generator);
        EditorSceneManager.SaveScene(generator.gameObject.scene);
    }
}
