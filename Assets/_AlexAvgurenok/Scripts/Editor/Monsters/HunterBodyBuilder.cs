using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Dresses the Hunter in the player body. Idempotent: rebuild after replacing forgotten52.fbx
/// or editing Body in Player.prefab.
///
///   1. M_Hunter_Body / _Boots / _Face materials: copies of the player slot materials on the hunter textures
///      (T_Body/T_Boots_MONSTER_HUNTER, grayscale face). The face UV is offset to an empty atlas cell for a smooth mask.
///   2. Hunter.prefab: the old Body is removed and Body from Player.prefab is copied with its skeleton,
///      Animator and Forgotten controller, minus gameplay components (network, frost, damage).
///      Hair is pure black (M_Hunter_Hair). Respirator, torn cloaks and bandage are disabled.
///   3. TrailHunterBody on Body (6-8 fps stop-motion, long bones, arms forward on lunge).
/// </summary>
public static class HunterBodyBuilder
{
    private const string HunterPath = "Assets/_AlexAvgurenok/Prefabs/Monsters/Hunter.prefab";
    private const string PlayerPath = "Assets/_AlexAvgurenok/Prefabs/Player.prefab";
    private const string MaterialDir = "Assets/_AlexAvgurenok/Materials&Textures/PLAYER_(forgotten)/";
    private const string TextureDir = MaterialDir + "Textures/";

    private static readonly string[] HiddenParts = { "Respirator", "Coat_NoArmL", "Coat_torn", "Bandage_L" };

    [MenuItem("IRON MAW/Monsters/Build Hunter Body")]
    private static void Menu() => Debug.Log(Build());

    public static string Build()
    {
        var log = new System.Text.StringBuilder();

        Material body = CopyMaterial("M_Forgotten_Body", "M_Hunter_Body", "T_Body_MONSTER_HUNTER.png", Vector2.zero);
        // Face atlas is 4x4; frames 0/1 are eyes, the rest is blank skin. Frame 5 = smooth mask.
        Material face = CopyMaterial("M_Forgotten_Face", "M_Hunter_Face",
            "T_Face_BaseColor_WithoutColor.png", new Vector2(0.25f, -0.25f));

        Material hair = CopyMaterial("M_Forgotten_Hair", "M_Hunter_Hair", null, Vector2.zero, Color.black);
        // The boots have their own texture and slot on Legs (v56).
        Material boots = CopyMaterial("M_Forgotten_Boots", "M_Hunter_Boots", "T_Boots_MONSTER_HUNTER.png", Vector2.zero);

        GameObject player = PrefabUtility.LoadPrefabContents(PlayerPath);
        GameObject hunter = PrefabUtility.LoadPrefabContents(HunterPath);
        try
        {
            Transform old = hunter.transform.Find("Body");
            if (old != null) Object.DestroyImmediate(old.gameObject);

            GameObject copy = Object.Instantiate(player.transform.Find("Body").gameObject, hunter.transform, false);
            copy.name = "Body";
            copy.transform.localPosition = Vector3.zero;
            copy.transform.localRotation = Quaternion.identity;

            // Strip all gameplay components; they may depend on each other, so take several passes.
            for (int pass = 0; pass < 4; pass++)
                foreach (MonoBehaviour mb in copy.GetComponentsInChildren<MonoBehaviour>(true))
                    if (mb != null) Object.DestroyImmediate(mb);

            foreach (Transform t in copy.GetComponentsInChildren<Transform>(true))
                t.gameObject.layer = hunter.layer;

            foreach (Renderer r in copy.GetComponentsInChildren<Renderer>(true))
            {
                bool hidden = System.Array.IndexOf(HiddenParts, r.name) >= 0;
                r.enabled = !hidden;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                Material[] slots = r.sharedMaterials;
                for (int i = 0; i < slots.Length; i++)
                    slots[i] = r.name switch
                    {
                        "Face" => face,
                        "Hair" => hair,
                        _ => slots[i] != null && slots[i].name.StartsWith("M_Forgotten_Boots") ? boots : body,
                    };
                r.sharedMaterials = slots;
                if (r is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = false;
            }

            Animator animator = copy.GetComponent<Animator>();
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate; // we call Update ourselves

            var view = copy.AddComponent<TrailHunterBody>();
            var so = new SerializedObject(view);
            so.FindProperty("_animator").objectReferenceValue = animator;
            so.FindProperty("_hunter").objectReferenceValue = hunter.GetComponent<TrailHunter>();
            so.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(hunter, HunterPath);
            log.AppendLine($"Hunter.prefab: Body from Player.prefab, {copy.GetComponentsInChildren<Renderer>(true).Length} meshes, TrailHunterBody.");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(hunter);
            PrefabUtility.UnloadPrefabContents(player);
        }

        AssetDatabase.SaveAssets();
        return log.ToString();
    }

    private static Material CopyMaterial(string source, string target, string texture, Vector2 offset, Color? tint = null)
    {
        string path = MaterialDir + target + ".mat";
        var src = AssetDatabase.LoadAssetAtPath<Material>(MaterialDir + source + ".mat");
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(src);
            AssetDatabase.CreateAsset(mat, path);
        }
        else mat.CopyPropertiesFromMaterial(src);

        // No texture = solid tint color (black hair with no texture highlights).
        var tex = texture != null ? AssetDatabase.LoadAssetAtPath<Texture2D>(TextureDir + texture) : null;
        foreach (string prop in new[] { "_BaseMap", "_MainTex" })
        {
            if (!mat.HasProperty(prop)) continue;
            mat.SetTexture(prop, tex);
            mat.SetTextureOffset(prop, offset);
        }
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint ?? Color.white);
        foreach (string prop in new[] { "_Smoothness", "_Metallic" })
            if (tint.HasValue && mat.HasProperty(prop)) mat.SetFloat(prop, 0f);
        // Drawn after Volumetric Fog 2 so the hunter reads through the haze (FogPierceRendererFeature).
        FogPierceSetupBuilder.Apply(mat);
        EditorUtility.SetDirty(mat);
        return mat;
    }
}
