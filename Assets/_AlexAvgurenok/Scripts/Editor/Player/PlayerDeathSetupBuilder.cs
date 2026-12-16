using System.Collections.Generic;
using System.Linq;
using Avgurenok.Gameplay;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds player death in one click. Idempotent: re-export the model and rebuild.
///
///   1. PlayerCorpse.prefab: copy of WoodBoxBig (full HeldItemBase stack: network, sleep, train, pickup),
///      script swapped to PlayerCorpse, visual is the Forgotten model in the Dead look, bones are a local
///      ragdoll (CorpseRagdoll), capsule on the root. Registered in DefaultNetworkPrefabs.
///   2. Player.prefab: PlayerHealth on the [Status] object (next to VoidExposureState), reference in
///      PlayerComponentsContainer, PlayerBodyDamageView next to ForgottenAppearance.
/// </summary>
public static class PlayerDeathSetupBuilder
{
    private const string PlayerPath = "Assets/_AlexAvgurenok/Prefabs/Player.prefab";
    private const string DonorPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Remnants/WoodBoxBig.prefab";
    private const string CorpsePath = "Assets/_AlexAvgurenok/Prefabs/Corpses/PlayerCorpse.prefab";
    private const string ModelPath = "Assets/_AlexAvgurenok/Models/PLAYER_(forgotten)/forgotten52.fbx";
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";

    private const float CorpseMass = 40f;

    [MenuItem("IRON MAW/Player/Setup Death And Corpse")]
    private static void Menu() => Debug.Log(Build());

    public static string Build()
    {
        var log = new System.Text.StringBuilder();
        GameObject corpse = BuildCorpse(log);
        WirePlayer(corpse, log);
        AssetDatabase.SaveAssets();
        return log.ToString();
    }

    // ─── Corpse ───────────────────────────────────────────────────────────────

    private static GameObject BuildCorpse(System.Text.StringBuilder log)
    {
        if (AssetDatabase.LoadAssetAtPath<GameObject>(CorpsePath) == null)
        {
            AssetDatabase.CopyAsset(DonorPath, CorpsePath);
            log.Append("corpse prefab copied from WoodBoxBig; ");
        }

        GameObject playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPath);
        ForgottenAppearance playerLook = playerPrefab.GetComponentInChildren<ForgottenAppearance>(true);

        GameObject root = PrefabUtility.LoadPrefabContents(CorpsePath);
        try
        {
            root.name = "PlayerCorpse";

            // Donor script -> PlayerCorpse; all HeldItemBase fields carry over by name.
            HeldItemBase donor = root.GetComponent<HeldItemBase>();
            var corpse = donor as PlayerCorpse;
            if (corpse == null)
            {
                string json = EditorJsonUtility.ToJson(donor);
                Object.DestroyImmediate(donor, true);
                corpse = root.AddComponent<PlayerCorpse>();
                EditorJsonUtility.FromJsonOverwrite(json, corpse);
            }

            // Remove the old box visual and colliders.
            foreach (Transform child in root.transform.Cast<Transform>().ToList())
                Object.DestroyImmediate(child.gameObject, true);
            foreach (Collider c in root.GetComponents<Collider>())
                Object.DestroyImmediate(c, true);

            var capsule = root.AddComponent<CapsuleCollider>();
            capsule.direction = 2; // lies along Z
            capsule.radius = 0.22f;
            capsule.height = 1.7f;
            capsule.center = new Vector3(0f, 0.22f, 0f);

            var rb = root.GetComponent<Rigidbody>();
            rb.mass = CorpseMass;
            rb.linearDamping = 0.2f;
            rb.angularDamping = 0.5f;

            var visual = new GameObject("Visual").transform;
            visual.SetParent(root.transform, false);

            var modelAsset = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            var model = (GameObject)PrefabUtility.InstantiatePrefab(modelAsset, visual);
            PrefabUtility.UnpackPrefabInstance(model, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            // Face up along the capsule: feet at +Z, head toward -Z, so the pelvis lands at the capsule center.
            model.transform.localPosition = new Vector3(0f, 0.12f, 0.85f);
            model.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
            SetLayerRecursive(model, root.layer);

            ForgottenAppearance look = CopyAppearance(playerLook, model, log);

            Animator animator = model.GetComponentInChildren<Animator>(true);
            Rigidbody[] bones = BuildRagdoll(animator, log);
            Rigidbody hips = animator != null && animator.isHuman
                ? animator.GetBoneTransform(HumanBodyBones.Hips).GetComponent<Rigidbody>() : null;
            if (animator != null) Object.DestroyImmediate(animator, true);

            foreach (SkinnedMeshRenderer smr in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                smr.updateWhenOffscreen = true; // physics moves the bones, so baked bounds are wrong

            var ragdoll = root.GetComponent<CorpseRagdoll>() ?? root.AddComponent<CorpseRagdoll>();
            var ragdollSo = new SerializedObject(ragdoll);
            ragdollSo.FindProperty("_item").objectReferenceValue = corpse;
            ragdollSo.FindProperty("_anchorBone").objectReferenceValue = hips;
            SetArray(ragdollSo.FindProperty("_bones"), bones);
            ragdollSo.ApplyModifiedPropertiesWithoutUndo();

            var corpseSo = new SerializedObject(corpse);
            corpseSo.FindProperty("_itemSize").enumValueIndex = (int)ItemSize.Big;
            corpseSo.FindProperty("_visualRoot").objectReferenceValue = visual;
            corpseSo.FindProperty("_appearance").objectReferenceValue = look;
            corpseSo.FindProperty("_holdOffset").vector3Value = new Vector3(0.05f, -0.55f, 0.75f);
            corpseSo.ApplyModifiedPropertiesWithoutUndo();

            var clip = root.GetComponent<HeldItemClipDetector>();
            var clipSo = new SerializedObject(clip);
            SetArray(clipSo.FindProperty("_checkColliders"), new Object[] { capsule });
            clipSo.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, CorpsePath);
            log.Append($"corpse prefab saved ({bones.Length} ragdoll bones); ");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }

        GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(CorpsePath);
        RegisterNetworkPrefab(asset, log);
        return asset;
    }

    /// <summary>Dead look (= NoArm look): same materials and mesh variants as the living player, by path.</summary>
    private static ForgottenAppearance CopyAppearance(ForgottenAppearance source, GameObject model, System.Text.StringBuilder log)
    {
        var target = model.GetComponent<ForgottenAppearance>() ?? model.AddComponent<ForgottenAppearance>();
        if (source == null)
        {
            log.Append("⚠️ no ForgottenAppearance on Player — corpse look left empty; ");
            return target;
        }

        var src = new SerializedObject(source);
        var dst = new SerializedObject(target);
        dst.FindProperty("_state").enumValueIndex = (int)ForgottenDamageState.Dead;
        foreach (string slot in new[] { "_catalog", "_bodyMaterial", "_bootsMaterial", "_faceMaterial", "_coatPierceMaterial" })
            dst.FindProperty(slot).objectReferenceValue = src.FindProperty(slot).objectReferenceValue;
        RemapRenderers(src.FindProperty("_variantRenderers"), dst.FindProperty("_variantRenderers"), source.transform, model.transform);
        RemapRenderers(src.FindProperty("_coatRenderers"), dst.FindProperty("_coatRenderers"), source.transform, model.transform);

        SerializedProperty srcLooks = src.FindProperty("_looks");
        SerializedProperty dstLooks = dst.FindProperty("_looks");
        dstLooks.arraySize = srcLooks.arraySize;
        for (int i = 0; i < srcLooks.arraySize; i++)
        {
            SerializedProperty s = srcLooks.GetArrayElementAtIndex(i);
            SerializedProperty d = dstLooks.GetArrayElementAtIndex(i);
            d.FindPropertyRelative("State").enumValueIndex = s.FindPropertyRelative("State").enumValueIndex;
            RemapRenderers(s.FindPropertyRelative("Visible"), d.FindPropertyRelative("Visible"), source.transform, model.transform);
        }
        dst.ApplyModifiedPropertiesWithoutUndo();
        return target;
    }

    private static void RemapRenderers(SerializedProperty src, SerializedProperty dst, Transform srcRoot, Transform dstRoot)
    {
        var mapped = new List<Object>();
        for (int i = 0; i < src.arraySize; i++)
        {
            var r = src.GetArrayElementAtIndex(i).objectReferenceValue as Renderer;
            if (r == null) continue;
            Transform t = dstRoot.Find(AnimationUtility.CalculateTransformPath(r.transform, srcRoot));
            if (t != null && t.TryGetComponent(out Renderer found)) mapped.Add(found);
        }
        SetArray(dst, mapped.ToArray());
    }

    // ─── Ragdoll ──────────────────────────────────────────────────────────────

    private struct BoneSpec
    {
        public HumanBodyBones Bone, Child, Parent;
        public float Mass;
        public float Radius;
        public BoneSpec(HumanBodyBones bone, HumanBodyBones child, HumanBodyBones parent, float mass, float radius)
        { Bone = bone; Child = child; Parent = parent; Mass = mass; Radius = radius; }
    }

    private static readonly BoneSpec[] Specs =
    {
        new(HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.LastBone, 4f, 0.13f),
        new(HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Hips, 3f, 0.13f),
        new(HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Spine, 3f, 0.15f),
        new(HumanBodyBones.Head, HumanBodyBones.LastBone, HumanBodyBones.Chest, 2f, 0.11f),
        new(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.Chest, 1f, 0.05f),
        new(HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, HumanBodyBones.LeftUpperArm, 0.8f, 0.045f),
        new(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.Chest, 1f, 0.05f),
        new(HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, HumanBodyBones.RightUpperArm, 0.8f, 0.045f),
        new(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.Hips, 2f, 0.07f),
        new(HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.LeftUpperLeg, 1.5f, 0.055f),
        new(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.Hips, 2f, 0.07f),
        new(HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, HumanBodyBones.RightUpperLeg, 1.5f, 0.055f),
    };

    private static Rigidbody[] BuildRagdoll(Animator animator, System.Text.StringBuilder log)
    {
        if (animator == null || !animator.isHuman)
        {
            log.Append("⚠️ model has no humanoid Animator — no ragdoll; ");
            return new Rigidbody[0];
        }

        var bodies = new Dictionary<HumanBodyBones, Rigidbody>();
        foreach (BoneSpec spec in Specs)
        {
            Transform bone = animator.GetBoneTransform(spec.Bone);
            if (bone == null) continue;

            var rb = bone.gameObject.AddComponent<Rigidbody>();
            rb.mass = spec.Mass;
            rb.linearDamping = 0.1f;
            rb.angularDamping = 2f;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
            bodies[spec.Bone] = rb;

            Transform child = spec.Child != HumanBodyBones.LastBone ? animator.GetBoneTransform(spec.Child) : null;
            if (child == null)
            {
                var sphere = bone.gameObject.AddComponent<SphereCollider>();
                sphere.radius = spec.Radius / Mathf.Max(0.0001f, bone.lossyScale.x);
                sphere.center = bone.InverseTransformPoint(bone.position + bone.up * spec.Radius);
            }
            else
            {
                Vector3 local = bone.InverseTransformPoint(child.position);
                int axis = MaxAxis(local);
                var cap = bone.gameObject.AddComponent<CapsuleCollider>();
                float scale = Mathf.Max(0.0001f, bone.lossyScale.x);
                cap.direction = axis;
                cap.radius = spec.Radius / scale;
                cap.height = Mathf.Abs(local[axis]) + cap.radius * 2f;
                cap.center = local * 0.5f;
            }
        }

        foreach (BoneSpec spec in Specs)
        {
            if (!bodies.TryGetValue(spec.Bone, out Rigidbody rb)) continue;

            if (spec.Parent == HumanBodyBones.LastBone)
            {
                // Pelvis is a kinematic anchor parented to the root with NO joint to it: limbs hang from it,
                // but no force reaches the root, so the capsule settles, sleeps and sticks to the train like any item.
                rb.isKinematic = true;
                // No interpolation: an interpolated kinematic body writes its own transform from physics and stops
                // following its parent, leaving the pelvis at the death spot while the corpse rode the train.
                rb.interpolation = RigidbodyInterpolation.None;
                continue;
            }

            if (!bodies.TryGetValue(spec.Parent, out Rigidbody parent)) continue;
            var joint = rb.gameObject.AddComponent<CharacterJoint>();
            joint.connectedBody = parent;
            joint.enableProjection = true;
            bool knee = spec.Bone is HumanBodyBones.LeftLowerLeg or HumanBodyBones.RightLowerLeg;
            bool elbow = spec.Bone is HumanBodyBones.LeftLowerArm or HumanBodyBones.RightLowerArm;
            joint.lowTwistLimit = new SoftJointLimit { limit = knee || elbow ? -90f : -30f };
            joint.highTwistLimit = new SoftJointLimit { limit = knee || elbow ? 0f : 30f };
            joint.swing1Limit = new SoftJointLimit { limit = knee || elbow ? 5f : 40f };
            joint.swing2Limit = new SoftJointLimit { limit = knee || elbow ? 5f : 30f };
        }

        return bodies.Values.ToArray();
    }

    private static int MaxAxis(Vector3 v)
    {
        Vector3 a = new(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
        return a.x >= a.y && a.x >= a.z ? 0 : a.y >= a.z ? 1 : 2;
    }

    // ─── Player ───────────────────────────────────────────────────────────────

    private static void WirePlayer(GameObject corpsePrefab, System.Text.StringBuilder log)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PlayerPath);
        try
        {
            var container = root.GetComponent<PlayerComponentsContainer>();
            GameObject status = root.GetComponentInChildren<VoidExposureState>(true).gameObject;
            var health = status.GetComponent<PlayerHealth>() ?? status.AddComponent<PlayerHealth>();

            var healthSo = new SerializedObject(health);
            healthSo.FindProperty("_corpsePrefab").objectReferenceValue = corpsePrefab.GetComponent<NetworkObject>();
            healthSo.ApplyModifiedPropertiesWithoutUndo();

            var containerSo = new SerializedObject(container);
            containerSo.FindProperty("_health").objectReferenceValue = health;
            containerSo.ApplyModifiedPropertiesWithoutUndo();

            var look = root.GetComponentInChildren<ForgottenAppearance>(true);
            if (look != null)
            {
                var view = look.GetComponent<PlayerBodyDamageView>() ?? look.gameObject.AddComponent<PlayerBodyDamageView>();
                var viewSo = new SerializedObject(view);
                viewSo.FindProperty("_health").objectReferenceValue = health;
                viewSo.FindProperty("_appearance").objectReferenceValue = look;
                viewSo.FindProperty("_modelRoot").objectReferenceValue = look.transform;
                viewSo.ApplyModifiedPropertiesWithoutUndo();
            }
            else log.Append("⚠️ no ForgottenAppearance on Player — body damage view skipped; ");

            PrefabUtility.SaveAsPrefabAsset(root, PlayerPath);
            log.Append("Player wired (PlayerHealth, container, body damage view); ");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    private static void RegisterNetworkPrefab(GameObject prefab, System.Text.StringBuilder log)
    {
        var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(NetworkPrefabsPath);
        if (list == null || prefab == null) return;
        if (list.PrefabList.Any(p => p.Prefab == prefab)) return;

        list.Add(new NetworkPrefab { Prefab = prefab });
        EditorUtility.SetDirty(list);
        log.Append("registered in DefaultNetworkPrefabs; ");
    }

    private static void SetArray(SerializedProperty array, Object[] values)
    {
        array.arraySize = values.Length;
        for (int i = 0; i < values.Length; i++)
            array.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
    }

    private static void SetLayerRecursive(GameObject go, int layer)
    {
        go.layer = layer;
        foreach (Transform child in go.transform) SetLayerRecursive(child.gameObject, layer);
    }
}
