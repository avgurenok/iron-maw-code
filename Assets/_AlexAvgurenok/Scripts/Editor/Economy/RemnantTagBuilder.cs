using System.Collections.Generic;
using System.Linq;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

/// <summary>
/// IRON MAW/Economy/Attach Remnant Tags (idempotent): the price tag material and prefab, then one tag on every prefab in
/// Prefabs/HeldItems/Remnants. A prefab that already has a tag keeps its (maybe hand-tuned) placement;
/// "Re-place Remnant Tags" recomputes all. Bulky items (bounds >= BigItemVolume) get a double-size tag. Placement: the twine end sits on the mesh surface at ~70 % height on the side
/// facing the shorter horizontal extent; the card sticks out with a slight droop, so both printed faces stay visible.
/// Model source: E:\Programs\3d\Models\RemnantTag\remnant_tag.py (the card runs along local -X, up = +Y).
/// </summary>
public static class RemnantTagBuilder
{
    private const string RemnantsFolder = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Remnants";
    private const string ModelPath = "Assets/_AlexAvgurenok/Models/RemnantTag/RemnantTag.fbx";
    private const string MaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/RemnantTag/M_RemnantTag.mat";
    private const string MaterialDonorPath = "Assets/_AlexAvgurenok/Materials&Textures/Trash/M_Trash_Boot.mat";
    private const string TagPrefabPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/RemnantTag.prefab";
    private const string TagName = "RemnantTag";

    private const float DroopDegrees = 15f;
    // Bulky Remnants (barrel, wheel, big crate) get a double-size tag so it doesn't read as a speck on them.
    private const float BigItemVolume = 0.75f; // m^3 of the render bounds
    private const float BigTagScale = 2f;
    private const float Embed = 0.005f;
    private static readonly float[] HeightFractions = { 0.7f, 0.55f, 0.85f, 0.4f };

    [MenuItem("IRON MAW/Economy/Attach Remnant Tags")]
    public static void Attach() => Run(replace: false);

    [MenuItem("IRON MAW/Economy/Re-place Remnant Tags")]
    public static void Replace() => Run(replace: true);

    private static void Run(bool replace)
    {
        ConfigureModelImporter();
        Material material = EnsureMaterial();
        GameObject tagPrefab = EnsureTagPrefab(material);

        int placed = 0;
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { RemnantsFolder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            GameObject root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                if (!root.TryGetComponent(out Remnant _))
                {
                    Debug.LogWarning($"[{nameof(RemnantTagBuilder)}] {path} has no Remnant, skipped.");
                    continue;
                }
                Transform existing = root.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == TagName);
                if (existing != null && !replace) continue;
                if (existing != null) Object.DestroyImmediate(existing.gameObject);

                var tag = (GameObject)PrefabUtility.InstantiatePrefab(tagPrefab, root.transform);
                tag.name = TagName;
                if (!Place(root, tag.transform))
                {
                    Debug.LogError($"[{nameof(RemnantTagBuilder)}] No surface found for the tag on {path}.");
                    continue;
                }
                PrefabUtility.SaveAsPrefabAsset(root, path);
                placed++;
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }
        AssetDatabase.SaveAssets();
        Debug.Log($"[{nameof(RemnantTagBuilder)}] Tags placed on {placed} Remnant prefab(s).");
    }

    private static void ConfigureModelImporter()
    {
        if (AssetImporter.GetAtPath(ModelPath) is not ModelImporter importer)
        {
            Debug.LogError($"[{nameof(RemnantTagBuilder)}] Model missing: {ModelPath}. Run remnant_tag.py in Blender.");
            return;
        }
        bool dirty = importer.materialImportMode != ModelImporterMaterialImportMode.None
                  || importer.importAnimation || importer.importCameras || importer.importLights;
        if (!dirty) return;
        importer.materialImportMode = ModelImporterMaterialImportMode.None;
        importer.importAnimation = false;
        importer.importCameras = false;
        importer.importLights = false;
        importer.SaveAndReimport();
    }

    private static Material EnsureMaterial()
    {
        var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
        if (material == null)
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(MaterialPath)!);
            AssetDatabase.CopyAsset(MaterialDonorPath, MaterialPath);
            material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
        }
        // Plain card: the per-value print is the Base Map (set at runtime), the twine is brown vertex color.
        material.SetTexture("_BaseMap", null);
        material.SetColor("_BaseColor", Color.white);
        material.SetFloat("_UseVertexColor", 1f);
        material.EnableKeyword("_VERTEXCOLOR_ON");
        material.SetFloat("_UseNormalMap", 0f);
        material.DisableKeyword("_NORMALMAP");
        material.SetTexture("_BumpMap", null);
        material.SetFloat("_SnowEnabled", 0f);
        material.DisableKeyword("_PSX_SNOW");
        material.SetFloat("_EmissionEnabled", 0f);
        material.DisableKeyword("_EMISSION");
        material.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Back);
        EditorUtility.SetDirty(material);
        return material;
    }

    private static GameObject EnsureTagPrefab(Material material)
    {
        var mesh = AssetDatabase.LoadAllAssetsAtPath(ModelPath).OfType<Mesh>().FirstOrDefault();
        bool exists = AssetDatabase.LoadAssetAtPath<GameObject>(TagPrefabPath) != null;
        GameObject root = exists ? PrefabUtility.LoadPrefabContents(TagPrefabPath) : new GameObject(TagName);
        try
        {
            if (!root.TryGetComponent(out MeshFilter filter)) filter = root.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            if (!root.TryGetComponent(out MeshRenderer renderer)) renderer = root.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            if (!root.TryGetComponent(out RemnantPriceTag tag)) tag = root.AddComponent<RemnantPriceTag>();
            var so = new SerializedObject(tag);
            so.FindProperty("_renderer").objectReferenceValue = renderer;
            so.FindProperty("_template").objectReferenceValue = material;
            so.ApplyModifiedPropertiesWithoutUndo();
            return PrefabUtility.SaveAsPrefabAsset(root, TagPrefabPath);
        }
        finally
        {
            if (exists) PrefabUtility.UnloadPrefabContents(root);
            else Object.DestroyImmediate(root);
        }
    }

    private static bool Place(GameObject root, Transform tag)
    {
        var filters = root.GetComponentsInChildren<MeshFilter>(true)
            .Where(f => f.sharedMesh != null && !f.transform.IsChildOf(tag)).ToArray();
        if (filters.Length == 0) return false;

        Bounds bounds = filters[0].GetComponent<Renderer>().bounds;
        foreach (MeshFilter f in filters) bounds.Encapsulate(f.GetComponent<Renderer>().bounds);

        // Hang the card off the long side: it sticks out along the shorter horizontal extent.
        Vector3 right = Vector3.ProjectOnPlane(root.transform.right, Vector3.up).normalized;
        Vector3 forward = Vector3.ProjectOnPlane(root.transform.forward, Vector3.up).normalized;
        Vector3 d = bounds.size.x <= bounds.size.z ? right : forward;
        float reach = bounds.extents.magnitude + 1f;

        foreach (float fraction in HeightFractions)
        {
            Vector3 origin = new Vector3(bounds.center.x, bounds.min.y + bounds.size.y * fraction, bounds.center.z) + d * reach;
            if (!RaycastMeshes(filters, new Ray(origin, -d), out Vector3 point, out Vector3 normal)) continue;
            if (Vector3.Dot(normal, d) < 0.3f) continue;

            Vector3 outward = Quaternion.AngleAxis(DroopDegrees, Vector3.Cross(d, Vector3.up)) * d;
            Vector3 up = Vector3.ProjectOnPlane(Vector3.up, outward).normalized;
            // The card runs along local -X, so local +X = -outward; forward = right x up in Unity's frame.
            tag.SetPositionAndRotation(point - d * Embed, Quaternion.LookRotation(Vector3.Cross(-outward, up), up));
            Vector3 s = root.transform.lossyScale;
            float size = bounds.size.x * bounds.size.y * bounds.size.z >= BigItemVolume ? BigTagScale : 1f;
            tag.localScale = new Vector3(size / s.x, size / s.y, size / s.z);
            tag.gameObject.layer = filters[0].gameObject.layer;
            return true;
        }
        return false;
    }

    private static bool RaycastMeshes(IEnumerable<MeshFilter> filters, Ray ray, out Vector3 point, out Vector3 normal)
    {
        float best = float.MaxValue;
        point = normal = default;
        foreach (MeshFilter filter in filters)
        {
            Mesh mesh = filter.sharedMesh;
            Matrix4x4 m = filter.transform.localToWorldMatrix;
            Vector3[] v = mesh.vertices;
            int[] tris = mesh.triangles;
            for (int i = 0; i < tris.Length; i += 3)
            {
                Vector3 a = m.MultiplyPoint3x4(v[tris[i]]), b = m.MultiplyPoint3x4(v[tris[i + 1]]), c = m.MultiplyPoint3x4(v[tris[i + 2]]);
                if (!Intersect(ray, a, b, c, out float t) || t >= best) continue;
                best = t;
                point = ray.GetPoint(t);
                normal = Vector3.Cross(b - a, c - a).normalized;
                if (Vector3.Dot(normal, ray.direction) > 0f) normal = -normal; // two-sided: face the ray
            }
        }
        return best < float.MaxValue;
    }

    // Moller-Trumbore, two-sided.
    private static bool Intersect(Ray ray, Vector3 a, Vector3 b, Vector3 c, out float t)
    {
        t = 0f;
        Vector3 e1 = b - a, e2 = c - a;
        Vector3 p = Vector3.Cross(ray.direction, e2);
        float det = Vector3.Dot(e1, p);
        if (Mathf.Abs(det) < 1e-9f) return false;
        float inv = 1f / det;
        Vector3 s = ray.origin - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0f || u > 1f) return false;
        Vector3 q = Vector3.Cross(s, e1);
        float w = Vector3.Dot(ray.direction, q) * inv;
        if (w < 0f || u + w > 1f) return false;
        t = Vector3.Dot(e2, q) * inv;
        return t > 0f;
    }
}
