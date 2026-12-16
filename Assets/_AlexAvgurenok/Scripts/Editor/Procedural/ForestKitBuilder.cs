using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avgurenok.Editor;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

/// <summary>
/// IRON MAW/Railroad/Rebuild Forest Kit: fills ForestKitSO piece lists from the Winter_pack prefabs by name pattern and
/// measures each prefab (footprint radius, height). Zones, strangeness and density stay as hand-edited.
/// The pieces point at atlas variants of the Winter_pack prefabs (ForestAtlasBuilder: a few shared materials instead of ~43);
/// prefabs that do not fit the atlas stay as they are. Idempotent; *_DO_NOT_USE prefabs are never taken.
/// </summary>
[NoAutoStaticsCleanup]
public static class ForestKitBuilder
{
    private const string PackFolder = "Assets/_AlexAvgurenok/Winter_pack/Prefabs";
    private const string KitPath = "Assets/_AlexAvgurenok/Settings/Procedural/ForestKit.asset";
    private const string Excluded = "DO_NOT_USE";

    // Piece -> prefab file name pattern (A = spruce, B = tall spruce, C = birch-like broadleaf).
    private static readonly (ForestPiece piece, string pattern)[] Patterns =
    {
        (ForestPiece.Spruce, @"^Tree_A_0[1-4]$"),
        (ForestPiece.YoungSpruce, @"^Tree_A_0[5-6]$"),
        (ForestPiece.TallSpruce, @"^Tree_B_\d\d(_Roots)?$"),
        (ForestPiece.Birch, @"^Tree_C_0[1-5]$"),
        (ForestPiece.YoungBirch, @"^Tree_C_0[6-7]$"),
        (ForestPiece.Bush, @"^Bush_A_0[1-5]$"),          // no colliders: never stops a hook near the track
        (ForestPiece.BushTall, @"^Bush_A_0[6-7]$"),
        (ForestPiece.Grass, @"^Grass_[ABC]_Group_\d\d$"),
        (ForestPiece.Rock, @"^Rock_(01|11|12|Group_01)$"),
        (ForestPiece.Pebble, @"^Rock_18$"),
        (ForestPiece.Log, @"^Log_\d\d$"),
        (ForestPiece.Root, @"^Root_\d\d$"),
        (ForestPiece.Stump, @"^Stump_\d\d$"),
        (ForestPiece.SnowFence, @"^Fence_B_\d\d$"),
        (ForestPiece.Fence, @"^Fence_[AC]_\d\d$"),
        (ForestPiece.Planks, @"^Plank_Group_[ABC]_\d\d$"),
        (ForestPiece.Debris, @"^Debris_0[1-4]$"),
        (ForestPiece.Mountain, @"^Mountain_\d\d$"),
    };

    [MenuItem("IRON MAW/Railroad/Rebuild Forest Kit")]
    public static void Rebuild()
    {
        List<GameObject> prefabs = AssetDatabase.FindAssets("t:Prefab", new[] { PackFolder })
            .Select(AssetDatabase.GUIDToAssetPath)
            .Where(p => !p.Contains(Excluded))
            .OrderBy(p => p, System.StringComparer.Ordinal)
            .Select(AssetDatabase.LoadAssetAtPath<GameObject>)
            .Where(go => go != null)
            .ToList();

        Dictionary<GameObject, GameObject> atlas = ForestAtlasBuilder.Build(prefabs.Where(go => Patterns.Any(p => Regex.IsMatch(go.name, p.pattern))).ToList());
        var sets = new List<ForestPieceSet>();
        foreach ((ForestPiece piece, string pattern) in Patterns)
        {
            var regex = new Regex(pattern);
            ForestPrefab[] matched = prefabs.Where(go => regex.IsMatch(go.name)).Select(go => Measure(atlas.GetValueOrDefault(go, go))).ToArray();
            if (matched.Length == 0) Debug.LogError($"[{nameof(ForestKitBuilder)}] No prefab matches {piece} ({pattern}) in {PackFolder}.");
            sets.Add(new ForestPieceSet { Piece = piece, Prefabs = matched });
        }

        var kit = AssetDatabase.LoadAssetAtPath<ForestKitSO>(KitPath);
        if (kit == null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(KitPath)!);
            kit = ScriptableObject.CreateInstance<ForestKitSO>();
            AssetDatabase.CreateAsset(kit, KitPath);
        }
        kit.EditorSetPieces(sets.ToArray());
        EditorUtility.SetDirty(kit);
        EnableInstancing(sets.SelectMany(set => set.Prefabs).Select(fp => fp.Prefab));
        AssetDatabase.SaveAssets();
        Debug.Log($"[{nameof(ForestKitBuilder)}] 🌲 Forest kit rebuilt: {sets.Sum(s => s.Prefabs.Length)} prefabs in {sets.Count} pieces → {KitPath}", kit);
    }

    /// <summary>The forest draws through ChunkScatterRenderer (RenderMeshInstanced): its materials need GPU instancing.</summary>
    public static void EnableInstancing(IEnumerable<GameObject> prefabs)
    {
        int changed = 0;
        foreach (GameObject prefab in prefabs)
        {
            if (prefab == null) continue;
            foreach (Renderer r in prefab.GetComponentsInChildren<Renderer>(true))
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null || m.enableInstancing) continue;
                m.enableInstancing = true;
                EditorUtility.SetDirty(m);
                changed++;
            }
        }
        if (changed > 0) Debug.Log($"[{nameof(ForestKitBuilder)}] GPU instancing enabled on {changed} forest materials.");
    }

    private static ForestPrefab Measure(GameObject prefab)
    {
        var bounds = new Bounds(prefab.transform.position, Vector3.zero);
        foreach (MeshRenderer r in prefab.GetComponentsInChildren<MeshRenderer>(true)) bounds.Encapsulate(r.bounds);
        return new ForestPrefab
        {
            Prefab = prefab,
            Radius = Mathf.Max(bounds.extents.x, bounds.extents.z),
            Height = bounds.size.y,
        };
    }
}
