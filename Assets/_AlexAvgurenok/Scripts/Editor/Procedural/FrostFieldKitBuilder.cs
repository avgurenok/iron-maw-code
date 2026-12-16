using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avgurenok.Gameplay;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// IRON MAW/Railroad/Rebuild Frost Field Kit: the frost field zone prefab (FrostAnomaly.prefab without NetworkObject and
/// ice disc), a unit ice disc and ice spikes (Spikes.fbx meshes, frost ground material) for instanced scatter, and
/// FrostFieldKit.asset; wires the kit into RailroadGenerator (Game.unity open). Idempotent.
/// </summary>
public static class FrostFieldKitBuilder
{
    private const string Root = "Assets/_AlexAvgurenok/";
    private const string Out = Root + "Procedural/Frost/";
    private const string KitPath = Root + "Settings/Procedural/FrostFieldKit.asset";
    private const string ZonePath = Out + "Prefabs/FrostField.prefab";
    private const string DiscPath = Out + "Prefabs/FrostIceDisc.prefab";
    private const string AnomalySource = Root + "Prefabs/Anomalies/FrostAnomaly.prefab";
    private const string IceMaterial = Root + "Materials&Textures/FrostAnomaly/M_FrostAnomalyGround.mat";
    private const string SpikesFbx = Root + "Models/Landmarks/Spikes.fbx";
    private const string Items = Root + "Prefabs/HeldItems/";

    [MenuItem("IRON MAW/Railroad/Rebuild Frost Field Kit")]
    public static void Rebuild()
    {
        Directory.CreateDirectory(Out + "Prefabs");
        var ice = AssetDatabase.LoadAssetAtPath<Material>(IceMaterial);
        if (ice == null) { Debug.LogError($"[{nameof(FrostFieldKitBuilder)}] {IceMaterial} not found."); return; }
        // One material for ice and spikes, drawn instanced by ChunkScatterRenderer.
        if (!ice.enableInstancing) { ice.enableInstancing = true; EditorUtility.SetDirty(ice); }

        GameObject zone = BuildZone();
        if (zone == null) return;
        GameObject disc = BuildDisc(ice);
        var spikes = new List<LandmarkPiece>();
        foreach (Mesh mesh in AssetDatabase.LoadAllAssetsAtPath(SpikesFbx).OfType<Mesh>())
            if (!mesh.name.Contains("Shard")) spikes.Add(SpikePrefab(mesh, ice));
        if (spikes.Count == 0) Debug.LogWarning($"[{nameof(FrostFieldKitBuilder)}] No spike meshes in {SpikesFbx}.");

        var kit = AssetDatabase.LoadAssetAtPath<FrostFieldKitSO>(KitPath);
        if (kit == null)
        {
            kit = ScriptableObject.CreateInstance<FrostFieldKitSO>();
            AssetDatabase.CreateAsset(kit, KitPath);
        }
        kit.EditorSetPieces(zone, disc, spikes.ToArray(), new[]
        {
            Loot("Remnants/WoodBoxBig", 2f), Loot("Remnants/BrokenWheel", 2f), Loot("Remnants/Barrel", 1.5f),
            Loot("Remnants/Cement", 1f), Loot("Remnants/PaintCan", 1f), Loot("Fuel/CoalBig", 1.5f),
        });
        EditorUtility.SetDirty(kit);
        AssetDatabase.SaveAssets();
        WireGenerator(kit);
        Debug.Log($"[{nameof(FrostFieldKitBuilder)}] Frost field kit: zone, disc, {spikes.Count} ice spikes.", kit);
    }

    /// <summary>The scene-less zone: trigger + FrostAnomalyZone + ambient particles; ice is drawn by the scatter layer.</summary>
    private static GameObject BuildZone()
    {
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(AnomalySource);
        if (source == null) { Debug.LogError($"[{nameof(FrostFieldKitBuilder)}] {AnomalySource} not found."); return null; }
        GameObject root = Object.Instantiate(source);
        try
        {
            root.name = "FrostField";
            if (root.TryGetComponent(out NetworkObject net)) Object.DestroyImmediate(net);
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (r is MeshRenderer) { Object.DestroyImmediate(r.gameObject); continue; }
                // Rendering Layer "Everything" includes VF2's fog-volume bit: the fog pass then redraws the particles
                // into its buffer without scene depth and they glow through trees.
                r.renderingLayerMask &= ~VolumetricFogAndMist2.VolumetricFogManager.FOG_VOLUMES_RENDERING_LAYER;
            }
            if (!root.TryGetComponent(out FrostAnomalyZone _))
            {
                Debug.LogError($"[{nameof(FrostFieldKitBuilder)}] {AnomalySource} has no {nameof(FrostAnomalyZone)}.");
                return null;
            }
            return PrefabUtility.SaveAsPrefabAsset(root, ZonePath);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    private static GameObject BuildDisc(Material ice)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        try
        {
            go.name = "FrostIceDisc";
            Object.DestroyImmediate(go.GetComponent<Collider>()); // the zone is a trigger; the ice is walkable ground
            go.GetComponent<MeshRenderer>().sharedMaterial = ice;
            go.transform.localScale = new Vector3(1f, 0.5f, 1f); // Cylinder is 2 m tall: unit height
            return PrefabUtility.SaveAsPrefabAsset(go, DiscPath);
        }
        finally
        {
            Object.DestroyImmediate(go);
        }
    }

    private static LandmarkPiece SpikePrefab(Mesh mesh, Material ice)
    {
        var go = new GameObject("Ice" + mesh.name);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = ice;
        go.AddComponent<MeshCollider>().sharedMesh = mesh;
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(go, $"{Out}Prefabs/Ice{mesh.name}.prefab");
        Object.DestroyImmediate(go);
        return new LandmarkPiece { Prefab = prefab, Radius = 0.5f, Height = mesh.bounds.max.y };
    }

    private static LandmarkLootEntry Loot(string path, float weight)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Items + path + ".prefab");
        if (prefab == null) Debug.LogError($"[{nameof(FrostFieldKitBuilder)}] Missing item {path}.");
        return new LandmarkLootEntry { Prefab = prefab != null ? prefab.GetComponent<HeldItemBase>() : null, Weight = weight };
    }

    private static void WireGenerator(FrostFieldKitSO kit)
    {
        RailroadGenerator generator = Object.FindAnyObjectByType<RailroadGenerator>(FindObjectsInactive.Include);
        if (generator == null)
        {
            Debug.LogWarning($"[{nameof(FrostFieldKitBuilder)}] Game.unity is not open: RailroadGenerator not wired (open it and rerun).");
            return;
        }
        generator.EditorSetFrostFields(kit);
        EditorUtility.SetDirty(generator);
        EditorSceneManager.SaveScene(generator.gameObject.scene);
    }
}
