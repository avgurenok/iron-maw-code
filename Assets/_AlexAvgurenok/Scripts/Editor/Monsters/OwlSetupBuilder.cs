using System.Collections.Generic;
using System.Linq;
using Avgurenok.Gameplay;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Builds the owl with one button. Idempotent: rerun after every re-export of Owl.fbx.
///
///   1. Owl.controller: one state per clip, no transitions (OwlVisual crossfades by code).
///   2. Measures the model: the hands at the contact frame of DiveStrike/SkimStrike (the grab point the strike aims),
///      the face axis of the Head bone, and the lying pose of the corpse.
///   3. Owl.prefab: root = NetworkObject + NetworkTransform (full pose) + OwlMonster; child Visual = OwlVisual +
///      knife capsule (Creature layer); grandchild Model = Owl.fbx + Animator.
///   4. OwlCorpse.prefab: NetworkObject + OwlCorpse + box collider of the lying body; Model tips face down.
///   5. Both registered in DefaultNetworkPrefabs; RunSystems/Monsters gets OwlDirector with the prefab.
/// </summary>
public static class OwlSetupBuilder
{
    private const string ModelPath = "Assets/_AlexAvgurenok/Models/Owl/Owl.fbx";
    private const string ControllerPath = "Assets/_AlexAvgurenok/Animations&Controllers/Owl/Owl.controller";
    private const string OwlPath = "Assets/_AlexAvgurenok/Prefabs/Monsters/Owl.prefab";
    private const string CorpsePath = "Assets/_AlexAvgurenok/Prefabs/Monsters/OwlCorpse.prefab";
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";
    private const float ContactSeconds = 0.5f;

    private static readonly string[] Clips =
    {
        "Glide", "GlideBankL", "GlideBankR", "Flap", "Hover", "DiveEnter", "DiveLoop", "DiveStrike",
        "SkimEnter", "SkimLoop", "SkimStrike", "PullUp", "Feint", "Hit", "Death",
    };

    private static readonly string[] LookBones = { "Neck1", "Neck2", "Head" };

    [MenuItem("IRON MAW/Monsters/Setup Owl")]
    private static void Menu() => Debug.Log(Build());

    public static string Build()
    {
        var log = new System.Text.StringBuilder();
        int layer = LayerMask.NameToLayer("Creature");
        if (layer < 0)
        {
            log.Append("⚠️ Creature layer missing (run IRON MAW/Creatures/Setup Meat Dogs first); Default used; ");
            layer = 0;
        }

        AnimatorController controller = BuildController(log);
        Measure(out Vector3 diveGrab, out Vector3 skimGrab, out Vector3 headForward, log);
        GameObject corpse = BuildCorpse(controller, layer, log);
        GameObject owl = BuildOwl(controller, corpse, layer, diveGrab, skimGrab, headForward, log);
        WireLocomotive(owl, log);
        AssetDatabase.SaveAssets();
        return log.ToString();
    }

    private static Dictionary<string, AnimationClip> LoadClips() =>
        AssetDatabase.LoadAllAssetsAtPath(ModelPath).OfType<AnimationClip>()
            .Where(c => !c.name.StartsWith("__preview")).ToDictionary(c => c.name);

    private static AnimatorController BuildController(System.Text.StringBuilder log)
    {
        EnsureFolder(System.IO.Path.GetDirectoryName(ControllerPath).Replace('\\', '/'));
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath)
                         ?? AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);

        AnimatorStateMachine sm = controller.layers[0].stateMachine;
        foreach (ChildAnimatorState s in sm.states.ToArray()) sm.RemoveState(s.state);

        Dictionary<string, AnimationClip> clips = LoadClips();
        AnimatorState glide = null;
        foreach (string name in Clips)
        {
            AnimatorState state = sm.AddState(name);
            if (clips.TryGetValue(name, out AnimationClip clip)) state.motion = clip;
            else log.Append($"⚠️ clip {name} missing in Owl.fbx; ");
            if (name == "Glide") glide = state;
        }
        sm.defaultState = glide;
        EditorUtility.SetDirty(controller);
        log.Append($"controller: {Clips.Length} states; ");
        return controller;
    }

    private static void Measure(out Vector3 diveGrab, out Vector3 skimGrab, out Vector3 headForward, System.Text.StringBuilder log)
    {
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        var go = (GameObject)Object.Instantiate(asset);
        try
        {
            go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            Dictionary<string, Transform> bones = Bones(go.transform);
            Dictionary<string, AnimationClip> clips = LoadClips();

            headForward = bones.TryGetValue("Head", out Transform head)
                ? (Quaternion.Inverse(head.rotation) * Vector3.forward).normalized
                : new Vector3(0f, 0.994f, -0.105f);

            diveGrab = HandsAt(go, bones, clips, "DiveStrike", new Vector3(0f, 1.66f, 1.37f));
            skimGrab = HandsAt(go, bones, clips, "SkimStrike", new Vector3(0f, 1.12f, 1.40f));
            log.Append($"grab dive {diveGrab:F2} skim {skimGrab:F2}, head fwd {headForward:F3}; ");
        }
        finally
        {
            Object.DestroyImmediate(go);
        }
    }

    private static Vector3 HandsAt(GameObject go, Dictionary<string, Transform> bones, Dictionary<string, AnimationClip> clips,
        string clipName, Vector3 fallback)
    {
        if (!clips.TryGetValue(clipName, out AnimationClip clip)) return fallback;
        if (!bones.TryGetValue("LeftHand", out Transform left) || !bones.TryGetValue("RightHand", out Transform right)) return fallback;
        clip.SampleAnimation(go, ContactSeconds);
        return go.transform.InverseTransformPoint((left.position + right.position) * 0.5f);
    }

    private static GameObject BuildOwl(AnimatorController controller, GameObject corpse, int layer,
        Vector3 diveGrab, Vector3 skimGrab, Vector3 headForward, System.Text.StringBuilder log)
    {
        EnsureFolder(System.IO.Path.GetDirectoryName(OwlPath).Replace('\\', '/'));
        bool exists = AssetDatabase.LoadAssetAtPath<GameObject>(OwlPath) != null;
        GameObject root = exists ? PrefabUtility.LoadPrefabContents(OwlPath) : new GameObject("Owl");
        try
        {
            root.name = "Owl";
            if (root.GetComponent<NetworkObject>() == null) root.AddComponent<NetworkObject>();

            var nt = GetOrAdd<NetworkTransform>(root);
            nt.SyncPositionX = nt.SyncPositionY = nt.SyncPositionZ = true;
            nt.SyncRotAngleX = nt.SyncRotAngleY = nt.SyncRotAngleZ = true;
            nt.SyncScaleX = nt.SyncScaleY = nt.SyncScaleZ = false;
            nt.UseHalfFloatPrecision = false;
            nt.Interpolate = true;
            nt.PositionThreshold = 0.03f;
            nt.RotAngleThreshold = 1f;

            Transform visualT = root.transform.Find("Visual");
            if (visualT == null)
            {
                visualT = new GameObject("Visual").transform;
                visualT.SetParent(root.transform, false);
            }
            visualT.localPosition = Vector3.zero;
            visualT.localRotation = Quaternion.identity;
            visualT.gameObject.layer = layer;

            Transform modelT = EnsureModel(visualT);
            Animator animator = SetupAnimator(modelT, controller);

            var capsule = GetOrAdd<CapsuleCollider>(visualT.gameObject);
            capsule.direction = 1;
            capsule.center = new Vector3(0f, 1.9f, 0.5f);
            capsule.radius = 1.1f;
            capsule.height = 3.8f;
            capsule.isTrigger = false;
            capsule.enabled = true; // always on: harpoon hits count in flight, the knife is gated by OwlMonster.IsVulnerable
            capsule.excludeLayers = LayerMask.GetMask("DefaultPlayer", "WorldItem"); // a target for rays, never a wall for bodies

            var visual = GetOrAdd<OwlVisual>(visualT.gameObject);
            var owl = GetOrAdd<OwlMonster>(root);
            Dictionary<string, Transform> bones = Bones(modelT);

            var vso = new SerializedObject(visual);
            vso.FindProperty("_owl").objectReferenceValue = owl;
            vso.FindProperty("_animator").objectReferenceValue = animator;
            vso.FindProperty("_bodyCollider").objectReferenceValue = capsule;
            vso.FindProperty("_visibilityProbe").objectReferenceValue = modelT.GetComponentInChildren<Renderer>(true);
            vso.FindProperty("_headForwardLocal").vector3Value = headForward;
            SetArray(vso.FindProperty("_lookBones"), LookBones.Select(n => bones.TryGetValue(n, out Transform t) ? t : null).Cast<Object>().ToArray());
            vso.ApplyModifiedPropertiesWithoutUndo();

            var so = new SerializedObject(owl);
            so.FindProperty("_visual").objectReferenceValue = visual;
            so.FindProperty("_corpsePrefab").objectReferenceValue = corpse.GetComponent<NetworkObject>();
            so.FindProperty("_diveGrabOffset").vector3Value = diveGrab;
            so.FindProperty("_skimGrabOffset").vector3Value = skimGrab;
            so.FindProperty("_groundMask").intValue = LayerMask.GetMask("Default", "Railroad");
            so.FindProperty("_coverMask").intValue = LayerMask.GetMask("Default", "Train", "Railroad", "POI");
            so.FindProperty("_hitsToKill").intValue = 3; // the prefab value overrides the code default
            so.ApplyModifiedPropertiesWithoutUndo();

            if (LookBones.Any(n => !bones.ContainsKey(n))) log.Append("⚠️ neck bones missing: head look disabled; ");
            PrefabUtility.SaveAsPrefabAsset(root, OwlPath);
            log.Append("Owl prefab saved; ");
        }
        finally
        {
            if (exists) PrefabUtility.UnloadPrefabContents(root);
            else Object.DestroyImmediate(root);
        }

        GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(OwlPath);
        RegisterNetworkPrefab(asset, log);
        return asset;
    }

    private static GameObject BuildCorpse(AnimatorController controller, int layer, System.Text.StringBuilder log)
    {
        EnsureFolder(System.IO.Path.GetDirectoryName(CorpsePath).Replace('\\', '/'));
        bool exists = AssetDatabase.LoadAssetAtPath<GameObject>(CorpsePath) != null;
        GameObject root = exists ? PrefabUtility.LoadPrefabContents(CorpsePath) : new GameObject("OwlCorpse");
        try
        {
            root.name = "OwlCorpse";
            root.layer = layer;
            if (root.GetComponent<NetworkObject>() == null) root.AddComponent<NetworkObject>();

            Transform modelT = EnsureModel(root.transform);
            Animator animator = SetupAnimator(modelT, controller);

            const float pitch = 90f;
            MeasureLying(pitch, out Vector3 lyingOffset, out Bounds lying, out float deathLength);

            var box = GetOrAdd<BoxCollider>(root);
            box.center = lying.center;
            box.size = Vector3.Max(lying.size, Vector3.one * 0.5f);
            box.isTrigger = false;

            var corpse = GetOrAdd<OwlCorpse>(root);
            var so = new SerializedObject(corpse);
            so.FindProperty("_animator").objectReferenceValue = animator;
            so.FindProperty("_model").objectReferenceValue = modelT;
            so.FindProperty("_lyingOffset").vector3Value = lyingOffset;
            so.FindProperty("_lyingPitch").floatValue = pitch;
            if (deathLength > 0f) so.FindProperty("_deathClipSeconds").floatValue = deathLength;
            so.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, CorpsePath);
            log.Append($"OwlCorpse prefab saved (lying box {box.size:F1}); ");
        }
        finally
        {
            if (exists) PrefabUtility.UnloadPrefabContents(root);
            else Object.DestroyImmediate(root);
        }

        GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(CorpsePath);
        RegisterNetworkPrefab(asset, log);
        return asset;
    }

    /// <summary>
    /// Lying pose on a temp instance (sampling the prefab itself would save the bones posed): last frame of Death,
    /// tipped by <paramref name="pitch"/>, lifted so the lowest vertex rests on the root plane.
    /// </summary>
    private static void MeasureLying(float pitch, out Vector3 offset, out Bounds bounds, out float deathLength)
    {
        offset = Vector3.zero;
        bounds = new Bounds(Vector3.up, Vector3.one * 2f);
        deathLength = 0f;
        if (!LoadClips().TryGetValue("Death", out AnimationClip death)) return;

        var root = new GameObject("OwlLyingProbe");
        var model = (GameObject)Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath), root.transform);
        try
        {
            model.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
            death.SampleAnimation(model, death.length);
            bounds = BakedBounds(root.transform, model.transform);
            offset = new Vector3(0f, -bounds.min.y, 0f);
            bounds.center += offset;
            deathLength = death.length;
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    private static Transform EnsureModel(Transform parent)
    {
        Transform modelT = parent.Find("Model");
        if (modelT == null)
        {
            var model = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath), parent);
            model.name = "Model";
            modelT = model.transform;
        }
        modelT.localPosition = Vector3.zero;
        modelT.localRotation = Quaternion.identity;
        foreach (Collider c in modelT.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c, true);
        return modelT;
    }

    private static Animator SetupAnimator(Transform modelT, AnimatorController controller)
    {
        Animator animator = GetOrAdd<Animator>(modelT.gameObject);
        animator.runtimeAnimatorController = controller;
        animator.applyRootMotion = false;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        foreach (SkinnedMeshRenderer smr in modelT.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            smr.updateWhenOffscreen = true; // a 10 m wingspan leaves the bind bounds in every dive
        return animator;
    }

    private static Bounds BakedBounds(Transform space, Transform modelT)
    {
        var bounds = new Bounds();
        bool any = false;
        var mesh = new Mesh();
        foreach (SkinnedMeshRenderer smr in modelT.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            smr.BakeMesh(mesh, true);
            foreach (Vector3 v in mesh.vertices)
            {
                Vector3 p = space.InverseTransformPoint(smr.transform.TransformPoint(v));
                if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                else bounds.Encapsulate(p);
            }
        }
        Object.DestroyImmediate(mesh);
        return bounds;
    }

    private static void WireLocomotive(GameObject owl, System.Text.StringBuilder log)
    {
        RunSystemsBuilder.Edit(root =>
        {
            var director = GetOrAdd<OwlDirector>(RunSystemsBuilder.Area(root, RunSystemsBuilder.Monsters));
            var so = new SerializedObject(director);
            so.FindProperty("_owlPrefab").objectReferenceValue = owl.GetComponent<OwlMonster>();
            so.ApplyModifiedPropertiesWithoutUndo();
        });
        log.Append("RunSystems: OwlDirector wired; ");
    }

    private static Dictionary<string, Transform> Bones(Transform root) =>
        root.GetComponentsInChildren<Transform>(true).GroupBy(t => t.name).ToDictionary(g => g.Key, g => g.First());

    private static void RegisterNetworkPrefab(GameObject prefab, System.Text.StringBuilder log)
    {
        var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(NetworkPrefabsPath);
        if (list == null || prefab == null) return;
        if (list.PrefabList.Any(p => p.Prefab == prefab)) return;
        list.Add(new NetworkPrefab { Prefab = prefab });
        EditorUtility.SetDirty(list);
        log.Append($"{prefab.name} registered in DefaultNetworkPrefabs; ");
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(path));
    }

    private static T GetOrAdd<T>(GameObject go) where T : Component
        => go.TryGetComponent(out T existing) ? existing : go.AddComponent<T>();

    private static void SetArray(SerializedProperty array, Object[] values)
    {
        array.arraySize = values.Length;
        for (int i = 0; i < values.Length; i++)
            array.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
    }
}
