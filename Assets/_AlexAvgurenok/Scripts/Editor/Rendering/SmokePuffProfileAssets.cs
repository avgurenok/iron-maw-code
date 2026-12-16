using Avgurenok.Gameplay;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

/// <summary>
/// The shared smoke profiles (Settings/Smoke): created with their first-look defaults only when missing, never
/// overwritten (they are tuning). Used by the cigarette builder and the leg condition setup (breath).
/// </summary>
[NoAutoStaticsCleanup]
public static class SmokePuffProfileAssets
{
    public const string Folder = "Assets/_AlexAvgurenok/Settings/Smoke";
    public const string CigarettePath = Folder + "/SmokePuff_Cigarette.asset";
    public const string BreathPath = Folder + "/SmokePuff_Breath.asset";
    private const string SmokeMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/Cigarettes/Mat_CigaretteSmoke.mat";

    /// <summary>The cigarette's look as it was tuned on the prefab (2026-11-20).</summary>
    public static SmokePuffProfileSO EnsureCigarette(Material material = null) =>
        Ensure(CigarettePath, p => p.EditorSetup(material != null ? material : LoadMaterial(), new Vector2(0.0025f, 0.0045f), 9f,
            new Color(0.42f, 0.42f, 0.44f, 0.85f), new Color(0.58f, 0.58f, 0.6f, 0.85f), -0.035f, 2.2f,
            140, new Vector2(0.9f, 2.4f), 26f, new Vector2(3.5f, 6f), 2f, 1500));

    /// <summary>Frosty breath: a short, pale, quickly fading puff (hard frost leg condition).</summary>
    public static SmokePuffProfileSO EnsureBreath() =>
        Ensure(BreathPath, p => p.EditorSetup(LoadMaterial(), new Vector2(0.003f, 0.005f), 6f,
            new Color(0.82f, 0.86f, 0.9f, 0.55f), new Color(0.92f, 0.95f, 0.98f, 0.55f), -0.015f, 3.2f,
            34, new Vector2(0.45f, 1.0f), 16f, new Vector2(1.1f, 1.9f), 1.6f, 300));

    private static Material LoadMaterial() => AssetDatabase.LoadAssetAtPath<Material>(SmokeMaterialPath);

    private static SmokePuffProfileSO Ensure(string path, System.Action<SmokePuffProfileSO> defaults)
    {
        var profile = AssetDatabase.LoadAssetAtPath<SmokePuffProfileSO>(path);
        if (profile != null) return profile;
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/_AlexAvgurenok/Settings", "Smoke");
        profile = ScriptableObject.CreateInstance<SmokePuffProfileSO>();
        defaults(profile);
        AssetDatabase.CreateAsset(profile, path);
        EditorUtility.SetDirty(profile);
        AssetDatabase.SaveAssets();
        Debug.Log($"[{nameof(SmokePuffProfileAssets)}] Created {path}.");
        return profile;
    }
}
