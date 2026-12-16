using System.Linq;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Cab "distance to the station" panel: 10 progress lamps and 4 arrows, each a separate mesh sharing the model
/// material IM_Distance_Lamps. Builds four state materials next to it (off / green / red / dim green, all copies of
/// the model material so they keep its unlit PSX setup) and wires StationDistancePanel on Rig_DistancePanel next to them.
/// </summary>
public static partial class LocomotiveRigBuilder
{
    private const string DistanceLampsMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/_LOCOMOTIVE_Cowcatcher/IM_Distance_Lamps.mat";
    private const string DistanceMaterialFolder = "Assets/_AlexAvgurenok/Materials&Textures/_LOCOMOTIVE_Cowcatcher";
    private const string DistanceLampPrefix = InteriorPath + "/Interior_Distance_Lamp";
    private const string DistanceArrowPrefix = InteriorPath + "/Interior_Distance_Arrow";

    private static readonly Color DistanceOff = new(0.13f, 0.14f, 0.13f);
    private static readonly Color DistanceGreen = new(0.25f, 1f, 0.2f);
    private static readonly Color DistanceRed = new(1f, 0.12f, 0.08f);
    private static readonly Color DistanceDimGreen = new(0.32f, 0.44f, 0.30f);

    /// <summary>Generated holder of StationDistancePanel beside the lamp meshes (created if missing).</summary>
    internal static Transform DistancePanelHost(GameObject root)
    {
        Transform interior = root.transform.Find(InteriorPath);
        if (interior == null) return null;
        Transform host = interior.Find(GeneratedPrefix + "DistancePanel");
        if (host != null) return host;
        host = new GameObject(GeneratedPrefix + "DistancePanel").transform;
        host.SetParent(interior, false);
        return host;
    }

    private static void BuildDistancePanel(GameObject root)
    {
        Renderer[] lamps = FindOrdered(root, DistanceLampPrefix);
        Renderer[] arrows = FindOrdered(root, DistanceArrowPrefix);

        Material off = EnsureDistanceMaterial("IM_Distance_Off", DistanceOff);
        Material green = EnsureDistanceMaterial("IM_Distance_Green", DistanceGreen);
        Material red = EnsureDistanceMaterial("IM_Distance_Red", DistanceRed);
        Material dim = EnsureDistanceMaterial("IM_Distance_DimGreen", DistanceDimGreen);

        // Editor/prefab look = inactive panel; at runtime the component drives everything.
        foreach (Renderer r in lamps.Concat(arrows)) r.sharedMaterial = off;

        StationDistancePanel panel = GetOrAdd<StationDistancePanel>(DistancePanelHost(root).gameObject);
        panel.EditorSetup(lamps, arrows, off, green, red, dim);
        EditorUtility.SetDirty(panel);
    }

    /// <summary>Lamps/arrows named prefix, prefix.001, ... ordered by root-space Z: rear to front (left to right on the wall).</summary>
    private static Renderer[] FindOrdered(GameObject root, string pathPrefix)
    {
        string parentPath = pathPrefix.Substring(0, pathPrefix.LastIndexOf('/'));
        string baseName = pathPrefix.Substring(pathPrefix.LastIndexOf('/') + 1);
        Transform parent = Require(root, parentPath);

        Renderer[] found = parent.Cast<Transform>()
            .Where(t => t.name == baseName || t.name.StartsWith(baseName + "."))
            .Select(t => t.GetComponent<Renderer>())
            .Where(r => r != null)
            .OrderBy(r => root.transform.InverseTransformPoint(r.bounds.center).z)
            .ToArray();

        if (found.Length == 0)
            throw new System.InvalidOperationException($"[LocomotiveRigBuilder] No renderers named '{baseName}*' under {parentPath}.");
        return found;
    }

    private static Material EnsureDistanceMaterial(string name, Color color)
    {
        string path = $"{DistanceMaterialFolder}/{name}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            var source = AssetDatabase.LoadAssetAtPath<Material>(DistanceLampsMaterialPath)
                ?? throw new System.InvalidOperationException($"[LocomotiveRigBuilder] No material at {DistanceLampsMaterialPath}.");
            material = new Material(source) { name = name };
            AssetDatabase.CreateAsset(material, path);
        }

        material.SetColor("_BaseColor", color);
        material.SetColor("_Color", color);
        EditorUtility.SetDirty(material);
        return material;
    }
}
