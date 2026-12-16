using UnityEditor;
using UnityEngine;

/// <summary>
/// Rig/BoardingZone trigger boxes. They are feet volumes: a player rides while the root (feet) is inside, and
/// TrainPassenger drops them the frame the feet leave. So bottoms sit above what a player on the ground can reach
/// (feet = ground + 1.65 at the top of a jump, ground ~ rail top 0), and only the two step kinds reach lower, each fitted to its
/// step's footprint (the step itself keeps ground players 0.3 m away).
/// </summary>
public static partial class LocomotiveRigBuilder
{
    // Root-local min/max. Walkable tops: floor/porch 2.08, pilot nose 2.00, coupler 1.89, buffer beam 1.88,
    // porch steps 1.00 (x 2.20..2.85, z -9.95..-8.70), side door step 0.92 (x -3.25..-2.55, z -7.25..-5.15).
    // Station platform (left of the train): top 1.2, coping at x -3.6, so its jumps reach ~2.9.
    private static readonly (string Name, Vector3 Min, Vector3 Max)[] BoardingVolumes =
    {
        // Hull, roof, porch, coupler, buffer beam, pilot nose; 25 m over the roof so thrown items stay attached.
        // Ends reach 1 m past the coupler and the nose: the height alone keeps ground players out there.
        // Bottom: riders' feet on the coupler/beam rest at ~1.93; a jump lifts feet 1.65 m (measured), and trackside
        // ground is ~-0.2, so ground jumps peak at ~1.5 (1.7 even on ground level with the rail top).
        ("Volume", new Vector3(-2.95f, 1.80f, -12.0f), new Vector3(2.95f, 31f, 10.0f)),
        // Standing on the porch wing rails (top 3.08, x +-3.15, feet ~3.13); above platform jumps (~2.9).
        ("Volume_WingRail_L", new Vector3(-3.50f, 3.00f, -8.85f), new Vector3(-2.95f, 31f, -7.25f)),
        ("Volume_WingRail_R", new Vector3(2.95f, 3.00f, -8.85f), new Vector3(3.50f, 31f, -7.25f)),
        // Outer edge 0.1 m past the step: a platform player can't overhang its coping that far.
        ("Volume_DoorStep_L", new Vector3(-3.35f, 0.80f, -7.45f), new Vector3(-2.50f, 2.20f, -4.95f)),
        ("Volume_PorchStep_L", new Vector3(-2.95f, 0.85f, -10.15f), new Vector3(-2.10f, 2.00f, -8.50f)),
        ("Volume_PorchStep_R", new Vector3(2.10f, 0.85f, -10.15f), new Vector3(2.95f, 2.00f, -8.50f)),
    };

    [MenuItem("IRON MAW/Train/Conform Boarding Zone")]
    public static void ConformBoardingZoneOnly()
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            if (!ConformBoardingZone(Require(root, RigName))) return;
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
        AssetDatabase.SaveAssets();
        Debug.Log("[LocomotiveRigBuilder] Conformed Rig/BoardingZone volumes.");
    }

    /// <summary>
    /// Fits Rig/BoardingZone's trigger boxes to BoardingVolumes in place: existing children keep their objects (and
    /// file ids), missing ones are added, stray trigger children are removed. Touches nothing else in the rig.
    /// </summary>
    private static bool ConformBoardingZone(Transform rig)
    {
        Transform zone = rig.Find("BoardingZone");
        if (zone == null || zone.GetComponent<TrainBoardingZone>() == null)
        {
            Debug.LogError("[LocomotiveRigBuilder] Rig/BoardingZone with TrainBoardingZone not found; boarding volumes not conformed.");
            return false;
        }

        var keep = new System.Collections.Generic.HashSet<string>();
        foreach ((string name, Vector3 min, Vector3 max) in BoardingVolumes)
        {
            keep.Add(name);
            Transform child = zone.Find(name);
            if (child == null)
            {
                child = NewChild(zone, name);
                child.gameObject.layer = zone.gameObject.layer;
            }
            child.localPosition = Vector3.zero;
            child.localRotation = Quaternion.identity;
            child.localScale = Vector3.one;

            if (!child.TryGetComponent(out BoxCollider box)) box = child.gameObject.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.center = (min + max) * 0.5f;
            box.size = max - min;
        }

        for (int i = zone.childCount - 1; i >= 0; i--)
        {
            Transform child = zone.GetChild(i);
            if (!keep.Contains(child.name) && child.TryGetComponent(out Collider col) && col.isTrigger)
                Object.DestroyImmediate(child.gameObject);
        }
        return true;
    }
}
