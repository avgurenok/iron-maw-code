using Avgurenok.API;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Procedural world preview without Play Mode: the ProceduralWorldDirector inspector builds the world
/// from a seed via ProceduralWorldDirector.EditorBuildPreview, the same Build(seed) that Awake calls
/// in game, so preview and Play Mode cannot diverge in code.
/// Remaining risk (the world depends on more than the seed: train moved, settings changed)
/// is caught by the Fingerprint check: Play Mode logs a pass/fail for the seed viewed in preview.
///
/// The preview lives only in memory (DontSave) and is torn down before entering Play Mode,
/// on recompile and on scene close, so it never reaches the scene or git, and in Play Mode
/// the generator starts from scratch, as in a build.
/// </summary>
[CustomEditor(typeof(ProceduralWorldDirector))]
public class WorldPreviewEditor : Editor
{
    private const string SeedPrefKey = "IronMaw.WorldPreview.SeedInput";

    private const string LegPrefKey = "IronMaw.WorldPreview.Leg";

    private string _seedInput;
    private int _leg;

    private void OnEnable()
    {
        _seedInput = SessionState.GetString(SeedPrefKey, SeedGenerator.Format(SeedGenerator.GenerateRandomSeed()));
        _leg = SessionState.GetInt(LegPrefKey, 0);
    }

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        var director = (ProceduralWorldDirector)target;
        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField("Edit-Mode Preview", EditorStyles.boldLabel);

        if (Application.isPlaying)
        {
            EditorGUILayout.HelpBox($"Play Mode: seed {SeedGenerator.Format(director.Seed)}, fingerprint {director.Fingerprint:X16}.", MessageType.Info);
            return;
        }

        if (EditorUtility.IsPersistent(director))
        {
            EditorGUILayout.HelpBox("Open the scene to preview — prefab assets can't host generated tiles.", MessageType.None);
            return;
        }

        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUI.BeginChangeCheck();
            _seedInput = EditorGUILayout.TextField("Seed (hex)", _seedInput);
            if (EditorGUI.EndChangeCheck()) SessionState.SetString(SeedPrefKey, _seedInput);

            if (GUILayout.Button("🎲", GUILayout.Width(28)))
                SetSeedAndBuild(director, SeedGenerator.GenerateRandomSeed());
        }

        bool validSeed = SeedGenerator.TryParse(_seedInput.Trim(), out ulong seed);
        if (!validSeed) EditorGUILayout.HelpBox("Seed must be up to 16 hex digits.", MessageType.Warning);

        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUI.BeginChangeCheck();
            _leg = Mathf.Max(0, EditorGUILayout.IntField(new GUIContent("Leg", "Leg N = station N → station N+1. Earlier pieces are planned but not built."), _leg));
            if (EditorGUI.EndChangeCheck()) SessionState.SetInt(LegPrefKey, _leg);
            EditorGUILayout.LabelField($"S{_leg} → S{_leg + 1}", GUILayout.Width(90));
        }

        using (new EditorGUILayout.HorizontalScope())
        {
            using (new EditorGUI.DisabledScope(!validSeed))
                if (GUILayout.Button("Generate")) Build(director, seed, _leg);

            using (new EditorGUI.DisabledScope(!director.IsBuilt))
                if (GUILayout.Button("Clear")) WorldPreviewLifecycle.ClearAll();
        }

        using (new EditorGUILayout.HorizontalScope())
        {
            bool hasLast = WorldPreviewRegistry.TryGetLastPlaySeed(out ulong lastSeed);
            using (new EditorGUI.DisabledScope(!hasLast))
                if (GUILayout.Button(hasLast ? $"Last played: {SeedGenerator.Format(lastSeed)}" : "Last played: —"))
                    SetSeedAndBuild(director, lastSeed);

            using (new EditorGUI.DisabledScope(!validSeed))
                if (GUILayout.Button("Use in Play Mode")) SetPlayOverride(director, SeedGenerator.Format(seed));
        }

        string playOverride = director.EditorSeedOverrideHex;
        if (!string.IsNullOrWhiteSpace(playOverride))
        {
            EditorGUILayout.HelpBox($"Play Mode is forced to seed {playOverride} (Debug Seed Override, saved in the scene).", MessageType.Warning);
            if (GUILayout.Button("Clear Play Mode Override")) SetPlayOverride(director, string.Empty);
        }

        if (director.IsBuilt)
            EditorGUILayout.HelpBox(WorldPreviewTools.Describe(director), MessageType.Info);
    }

    private void SetSeedAndBuild(ProceduralWorldDirector director, ulong seed)
    {
        _seedInput = SeedGenerator.Format(seed);
        SessionState.SetString(SeedPrefKey, _seedInput);
        GUI.FocusControl(null);
        Build(director, seed, _leg);
    }

    private static void Build(ProceduralWorldDirector director, ulong seed, int leg)
        => WorldPreviewTools.Build(director, seed, leg);

    private static void SetPlayOverride(ProceduralWorldDirector director, string hex)
    {
        var so = new SerializedObject(director);
        so.FindProperty("_debugSeedOverrideHex").stringValue = hex;
        so.ApplyModifiedProperties();
    }
}

/// <summary>
/// Code/CLI entry for the edit-mode preview, e.g.
/// <c>unity command script eval "return WorldPreviewTools.PreviewLeg(\"1A2B3C\", 20);"</c>.
/// </summary>
public static class WorldPreviewTools
{
    /// <summary>Builds leg S(leg) → S(leg+1) of the seed in the open scene and frames it. Returns a summary.</summary>
    public static string PreviewLeg(string seedHex, int leg)
    {
        if (Application.isPlaying) return "Error: preview works in Edit Mode only.";
        if (!SeedGenerator.TryParse((seedHex ?? string.Empty).Trim(), out ulong seed)) return $"Error: bad seed '{seedHex}'.";
        ProceduralWorldDirector director = Object.FindAnyObjectByType<ProceduralWorldDirector>(FindObjectsInactive.Include);
        if (director == null) return "Error: no ProceduralWorldDirector in the open scenes.";
        Build(director, seed, leg);
        return Describe(director);
    }

    /// <summary>Same as PreviewLeg with a random seed.</summary>
    public static string PreviewLegRandomSeed(int leg) => PreviewLeg(SeedGenerator.Format(SeedGenerator.GenerateRandomSeed()), leg);

    public static void Build(ProceduralWorldDirector director, ulong seed, int leg)
    {
        WorldPreviewLifecycle.ClearAll();
        director.EditorBuildPreview(seed, leg);
        if (leg > 0 && director.Railroad != null && director.Railroad.EditorTryGetBuiltBounds(out Bounds bounds) && SceneView.lastActiveSceneView != null)
            SceneView.lastActiveSceneView.Frame(bounds, false);
        SceneView.RepaintAll();
    }

    public static string Describe(ProceduralWorldDirector director)
    {
        if (!director.IsBuilt) return "Not built.";
        RailroadGenerator railroad = director.Railroad;
        string chain = railroad != null && railroad.IsGenerated ? $"\n{railroad.EditorDescribeChain()}" : string.Empty;
        return $"Seed {SeedGenerator.Format(director.Seed)}, leg {railroad?.FirstLeg ?? 0}, fingerprint {director.Fingerprint:X16}{chain}";
    }
}

/// <summary>Tears down the preview anywhere it could leak into the scene or Play Mode.</summary>
[InitializeOnLoad]
public static class WorldPreviewLifecycle
{
    static WorldPreviewLifecycle()
    {
        EditorApplication.playModeStateChanged += state =>
        {
            if (state == PlayModeStateChange.ExitingEditMode) ClearAll();
        };
        AssemblyReloadEvents.beforeAssemblyReload += ClearAll;
        EditorSceneManager.sceneClosing += (_, _) => ClearAll();
    }

    public static void ClearAll()
    {
        if (Application.isPlaying) return;
        foreach (ProceduralWorldDirector director in Object.FindObjectsByType<ProceduralWorldDirector>(FindObjectsInactive.Include))
            if (director.IsBuilt) director.EditorClear();
    }
}
