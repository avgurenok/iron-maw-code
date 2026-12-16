using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using System.Linq;
using Avgurenok.Gameplay;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Builds the meat dog setup with one button. Idempotent, so the model can be re-exported and rebuilt.
///
///   1. Creature layer: the living dog's collider (the knife sees it, the A* graph doesn't; dogs don't block themselves).
///   2. MeatDog.controller: four states (Idle/Walk/Run/Graze) with no transitions; code switches the pose.
///   3. FrostAnomaly.prefab: the old zone from the HDRP archive (same script) + NetworkObject (the server spawns
///      it near the herd) + an ice disc on the ground so the zone reads from afar. Placeholder art.
///   4. MeatDogCorpse.prefab: a copy of WoodBoxBig (full HeldItemBase stack), script → MeatDogCorpse,
///      visual from MeatDog.fbx, bones as a local ragdoll (CorpseRagdoll), box collider on the root.
///   5. MeatDog.prefab: NetworkObject + NetworkTransform (position and heading), MeatDog, collider, frost.
///   6. RunSystems/Monsters: MeatDogDirector with prefab references.
/// All networked prefabs are registered in DefaultNetworkPrefabs.
/// </summary>
[NoAutoStaticsCleanup]
public static class MeatDogSetupBuilder
{
    private const string ModelPath = "Assets/_AlexAvgurenok/Models/MeatDog/MeatDog.fbx";
    private const string CleanMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/MeatDog/M_MeatDog_CLEAN.mat";
    private const string BloodMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/MeatDog/M_MeatDog_BLOOD.mat";
    private const string ControllerPath = "Assets/_AlexAvgurenok/Animations&Controllers/MeatDog/MeatDog.controller";
    private const string DogPath = "Assets/_AlexAvgurenok/Prefabs/Creatures/MeatDog.prefab";
    private const string CorpsePath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/MeatDogCorpse.prefab";
    private const string DonorPath = "Assets/_AlexAvgurenok/Prefabs/HeldItems/Remnants/WoodBoxBig.prefab";
    private const string AnomalyPath = "Assets/_AlexAvgurenok/Prefabs/Anomalies/FrostAnomaly.prefab";
    private const string IceMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/FrostAnomaly/M_FrostAnomalyGround.mat";
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";

    public const string CreatureLayerName = "Creature";

    // Body box in model space (mesh bounds: center (0, 0.42, 0.13), extents (0.22, 0.45, 0.49)).
    private static readonly Vector3 BodyCenter = new(0f, 0.42f, 0.12f);
    private static readonly Vector3 BodySize = new(0.42f, 0.84f, 0.95f);
    private const float CorpseMass = 25f;

    [MenuItem("IRON MAW/Creatures/Setup Meat Dogs")]
    private static void Menu() => Debug.Log(Build());

    public static string Build()
    {
        var log = new System.Text.StringBuilder();
        int layer = EnsureLayer(CreatureLayerName, log);
        AnimatorController controller = BuildController(log);
        GameObject anomaly = BuildAnomaly(log);
        GameObject corpse = BuildCorpse(log);
        GameObject dog = BuildDog(controller, corpse, layer, log);
        WireLocomotive(dog, anomaly, log);
        AssetDatabase.SaveAssets();
        return log.ToString();
    }

    private static int EnsureLayer(string name, System.Text.StringBuilder log)
    {
        int existing = LayerMask.NameToLayer(name);
        if (existing >= 0) return existing;

        var tagManager = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
        SerializedProperty layers = tagManager.FindProperty("layers");
        for (int i = 16; i < 32; i++)
        {
            SerializedProperty slot = layers.GetArrayElementAtIndex(i);
            if (!string.IsNullOrEmpty(slot.stringValue)) continue;
            slot.stringValue = name;
            tagManager.ApplyModifiedPropertiesWithoutUndo();
            log.Append($"layer {name}={i}; ");
            return i;
        }
        log.Append($"⚠️ no free layer for {name} — Default used; ");
        return 0;
    }

    private static AnimatorController BuildController(System.Text.StringBuilder log)
    {
        EnsureFolder(System.IO.Path.GetDirectoryName(ControllerPath).Replace('\\', '/'));
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath)
                         ?? AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);

        AnimatorStateMachine sm = controller.layers[0].stateMachine;
        foreach (ChildAnimatorState s in sm.states.ToArray()) sm.RemoveState(s.state);

        var clips = AssetDatabase.LoadAllAssetsAtPath(ModelPath).OfType<AnimationClip>()
            .Where(c => !c.name.StartsWith("__preview")).ToDictionary(c => c.name);

        AnimatorState idle = null;
        foreach (string name in new[] { "Idle", "Walk", "Run", "Graze" })
        {
            AnimatorState state = sm.AddState(name);
            if (clips.TryGetValue(name, out AnimationClip clip)) state.motion = clip;
            else log.Append($"⚠️ clip {name} missing in MeatDog.fbx; ");
            if (name == "Idle") idle = state;
        }
        sm.defaultState = idle;
        EditorUtility.SetDirty(controller);
        log.Append("controller built; ");
        return controller;
    }

    private static GameObject BuildAnomaly(System.Text.StringBuilder log)
    {
        if (AssetDatabase.LoadAssetAtPath<GameObject>(AnomalyPath) == null)
        {
            log.Append($"⚠️ {AnomalyPath} missing (copy from E:\\Projects\\Arhive\\IRON MAW_HDRP\\Assets\\Prefabs); ");
            return null;
        }

        Material ice = EnsureIceMaterial();
        GameObject root = PrefabUtility.LoadPrefabContents(AnomalyPath);
        try
        {
            if (root.GetComponent<NetworkObject>() == null) root.AddComponent<NetworkObject>();

            Transform disc = root.transform.Find("IceGround");
            if (disc == null)
            {
                disc = new GameObject("IceGround").transform;
                disc.SetParent(root.transform, false);
                disc.gameObject.AddComponent<MeshFilter>();
                disc.gameObject.AddComponent<MeshRenderer>();
            }
            var sphere = root.GetComponent<SphereCollider>();
            float diameter = sphere != null ? sphere.radius * 2f : 25f;
            disc.localPosition = new Vector3(0f, 0.03f, 0f);
            disc.localRotation = Quaternion.identity;
            disc.localScale = new Vector3(diameter, 0.01f, diameter);
            disc.GetComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Cylinder.fbx");
            var renderer = disc.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = ice;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            PrefabUtility.SaveAsPrefabAsset(root, AnomalyPath);
            log.Append("FrostAnomaly prefab (NetworkObject + ice disc); ");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }

        GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(AnomalyPath);
        RegisterNetworkPrefab(asset, log);
        return asset;
    }

    private static Material EnsureIceMaterial()
    {
        var ice = AssetDatabase.LoadAssetAtPath<Material>(IceMaterialPath);
        if (ice != null) return ice;

        EnsureFolder(System.IO.Path.GetDirectoryName(IceMaterialPath).Replace('\\', '/'));
        var clean = AssetDatabase.LoadAssetAtPath<Material>(CleanMaterialPath);
        ice = new Material(clean) { name = "M_FrostAnomalyGround" };
        if (ice.HasProperty("_BaseMap")) ice.SetTexture("_BaseMap", null);
        if (ice.HasProperty("_MainTex")) ice.SetTexture("_MainTex", null);
        Color pale = new(0.72f, 0.9f, 1f, 1f);
        if (ice.HasProperty("_BaseColor")) ice.SetColor("_BaseColor", pale);
        if (ice.HasProperty("_Color")) ice.SetColor("_Color", pale);
        AssetDatabase.CreateAsset(ice, IceMaterialPath);
        return ice;
    }

    private static GameObject BuildCorpse(System.Text.StringBuilder log)
    {
        if (AssetDatabase.LoadAssetAtPath<GameObject>(CorpsePath) == null)
        {
            AssetDatabase.CopyAsset(DonorPath, CorpsePath);
            log.Append("corpse prefab copied from WoodBoxBig; ");
        }

        var blood = AssetDatabase.LoadAssetAtPath<Material>(BloodMaterialPath);
        GameObject root = PrefabUtility.LoadPrefabContents(CorpsePath);
        try
        {
            root.name = "MeatDogCorpse";

            HeldItemBase donor = root.GetComponent<HeldItemBase>();
            var corpse = donor as MeatDogCorpse;
            if (corpse == null)
            {
                string json = EditorJsonUtility.ToJson(donor);
                Object.DestroyImmediate(donor, true);
                corpse = root.AddComponent<MeatDogCorpse>();
                EditorJsonUtility.FromJsonOverwrite(json, corpse);
            }

            foreach (Transform child in root.transform.Cast<Transform>().ToList())
                Object.DestroyImmediate(child.gameObject, true);
            foreach (Collider c in root.GetComponents<Collider>())
                Object.DestroyImmediate(c, true);

            var box = root.AddComponent<BoxCollider>();
            box.center = BodyCenter;
            box.size = BodySize;

            var rb = root.GetComponent<Rigidbody>();
            rb.mass = CorpseMass;
            rb.linearDamping = 0.2f;
            rb.angularDamping = 0.5f;

            var visual = new GameObject("Visual").transform;
            visual.SetParent(root.transform, false);
            var model = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath), visual);
            PrefabUtility.UnpackPrefabInstance(model, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            model.name = "Model";
            SetLayerRecursive(model, root.layer);

            Animator animator = model.GetComponentInChildren<Animator>(true);
            if (animator != null) Object.DestroyImmediate(animator, true);
            Rigidbody[] bones = BuildRagdoll(model.transform, out Rigidbody hips, log);

            Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
            foreach (SkinnedMeshRenderer smr in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                smr.updateWhenOffscreen = true; // physics moves the bones, so baked bounds are wrong

            var ragdoll = GetOrAdd<CorpseRagdoll>(root);
            var ragdollSo = new SerializedObject(ragdoll);
            ragdollSo.FindProperty("_item").objectReferenceValue = corpse;
            ragdollSo.FindProperty("_anchorBone").objectReferenceValue = hips;
            SetArray(ragdollSo.FindProperty("_bones"), bones);
            ragdollSo.ApplyModifiedPropertiesWithoutUndo();

            var tint = GetOrAdd<FrostTintView>(root);
            var tintSo = new SerializedObject(tint);
            tintSo.FindProperty("_modelRoot").objectReferenceValue = visual;
            tintSo.ApplyModifiedPropertiesWithoutUndo();

            var so = new SerializedObject(corpse);
            so.FindProperty("_itemSize").enumValueIndex = (int)ItemSize.Big;
            so.FindProperty("_visualRoot").objectReferenceValue = visual;
            so.FindProperty("_holdOffset").vector3Value = new Vector3(0f, -0.45f, 0.8f);
            so.FindProperty("_ragdoll").objectReferenceValue = ragdoll;
            so.FindProperty("_frostTint").objectReferenceValue = tint;
            so.FindProperty("_meatSpawnHeight").floatValue = 0.35f;
            so.FindProperty("_meatSpread").floatValue = 0.3f;
            so.FindProperty("_butcherPools").vector2IntValue = new Vector2Int(7, 10);
            so.FindProperty("_butcherPoolRadius").vector2Value = new Vector2(0.2f, 1.7f);
            so.FindProperty("_butcherPoolScale").floatValue = 2.2f;
            so.FindProperty("_bloodMaterial").objectReferenceValue = blood;
            SetArray(so.FindProperty("_bodyRenderers"), renderers.Cast<Object>().ToArray());
            so.ApplyModifiedPropertiesWithoutUndo();

            var clip = root.GetComponent<HeldItemClipDetector>();
            var clipSo = new SerializedObject(clip);
            SetArray(clipSo.FindProperty("_checkColliders"), new Object[] { box });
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

    private struct BoneSpec
    {
        public string Bone, Child, Parent;
        public float Mass, Radius, Swing, Twist;
        public BoneSpec(string bone, string child, string parent, float mass, float radius, float swing, float twist)
        { Bone = bone; Child = child; Parent = parent; Mass = mass; Radius = radius; Swing = swing; Twist = twist; }
    }

    // MeatDog.fbx skeleton (Generic): bones point along their +Y, leg length ~0.17 m.
    private static readonly BoneSpec[] Specs =
    {
        new("Hips", "Spine", null, 6f, 0.14f, 0f, 0f),
        new("Spine", "Chest", "Hips", 5f, 0.14f, 20f, 15f),
        new("Chest", "Neck", "Spine", 5f, 0.15f, 20f, 15f),
        new("Neck", "Head", "Chest", 1.5f, 0.07f, 35f, 25f),
        new("Head", null, "Neck", 2f, 0.1f, 30f, 25f),
        new("BackUpperLeg.L", "BackLowerLeg.L", "Hips", 1f, 0.06f, 45f, 20f),
        new("BackLowerLeg.L", null, "BackUpperLeg.L", 0.6f, 0.045f, 10f, 45f),
        new("BackUpperLeg.R", "BackLowerLeg.R", "Hips", 1f, 0.06f, 45f, 20f),
        new("BackLowerLeg.R", null, "BackUpperLeg.R", 0.6f, 0.045f, 10f, 45f),
        new("FrontUpperLeg.L", "FrontLowerLeg.L", "Chest", 1f, 0.06f, 45f, 20f),
        new("FrontLowerLeg.L", null, "FrontUpperLeg.L", 0.6f, 0.045f, 10f, 45f),
        new("FrontUpperLeg.R", "FrontLowerLeg.R", "Chest", 1f, 0.06f, 45f, 20f),
        new("FrontLowerLeg.R", null, "FrontUpperLeg.R", 0.6f, 0.045f, 10f, 45f),
    };

    private const float LeafBoneLength = 0.17f;

    private static Rigidbody[] BuildRagdoll(Transform model, out Rigidbody hips, System.Text.StringBuilder log)
    {
        var byName = model.GetComponentsInChildren<Transform>(true)
            .GroupBy(t => t.name).ToDictionary(g => g.Key, g => g.First());
        var bodies = new Dictionary<string, Rigidbody>();
        hips = null;

        foreach (BoneSpec spec in Specs)
        {
            if (!byName.TryGetValue(spec.Bone, out Transform bone))
            {
                log.Append($"⚠️ bone {spec.Bone} missing; ");
                continue;
            }

            var rb = bone.gameObject.AddComponent<Rigidbody>();
            rb.mass = spec.Mass;
            rb.linearDamping = 0.1f;
            rb.angularDamping = 2f;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            bodies[spec.Bone] = rb;

            float scale = Mathf.Max(0.0001f, bone.lossyScale.x);
            Vector3 tip = spec.Child != null && byName.TryGetValue(spec.Child, out Transform child)
                ? bone.InverseTransformPoint(child.position)
                : Vector3.up * (LeafBoneLength / scale);

            if (spec.Bone == "Head")
            {
                var sphere = bone.gameObject.AddComponent<SphereCollider>();
                sphere.radius = spec.Radius / scale;
                sphere.center = Vector3.up * (spec.Radius / scale);
            }
            else
            {
                int axis = MaxAxis(tip);
                var cap = bone.gameObject.AddComponent<CapsuleCollider>();
                cap.direction = axis;
                cap.radius = spec.Radius / scale;
                cap.height = Mathf.Abs(tip[axis]) + cap.radius * 2f;
                cap.center = tip * 0.5f;
            }
        }

        foreach (BoneSpec spec in Specs)
        {
            if (!bodies.TryGetValue(spec.Bone, out Rigidbody rb)) continue;
            if (spec.Parent == null)
            {
                // Pelvis is a kinematic anchor like the player corpse: no joint to the root and no interpolation.
                rb.isKinematic = true;
                rb.interpolation = RigidbodyInterpolation.None;
                hips = rb;
                continue;
            }
            if (!bodies.TryGetValue(spec.Parent, out Rigidbody parent)) continue;
            var joint = rb.gameObject.AddComponent<CharacterJoint>();
            joint.connectedBody = parent;
            joint.enableProjection = true;
            joint.lowTwistLimit = new SoftJointLimit { limit = -spec.Twist };
            joint.highTwistLimit = new SoftJointLimit { limit = spec.Twist };
            joint.swing1Limit = new SoftJointLimit { limit = spec.Swing };
            joint.swing2Limit = new SoftJointLimit { limit = spec.Swing };
        }

        return bodies.Values.ToArray();
    }

    private static GameObject BuildDog(AnimatorController controller, GameObject corpse, int layer, System.Text.StringBuilder log)
    {
        EnsureFolder(System.IO.Path.GetDirectoryName(DogPath).Replace('\\', '/'));
        bool exists = AssetDatabase.LoadAssetAtPath<GameObject>(DogPath) != null;
        GameObject root = exists ? PrefabUtility.LoadPrefabContents(DogPath) : new GameObject("MeatDog");
        try
        {
            root.name = "MeatDog";
            root.layer = layer;

            if (root.GetComponent<NetworkObject>() == null) root.AddComponent<NetworkObject>();

            var nt = GetOrAdd<NetworkTransform>(root);
            nt.SyncPositionX = nt.SyncPositionY = nt.SyncPositionZ = true;
            nt.SyncRotAngleX = false;
            nt.SyncRotAngleY = true;
            nt.SyncRotAngleZ = false;
            nt.SyncScaleX = nt.SyncScaleY = nt.SyncScaleZ = false;
            nt.UseHalfFloatPrecision = true;
            nt.Interpolate = true;
            nt.PositionThreshold = 0.02f;
            nt.RotAngleThreshold = 2f;

            var box = GetOrAdd<BoxCollider>(root);
            box.center = new Vector3(0f, 0.5f, 0.1f);
            box.size = new Vector3(0.42f, 0.7f, 0.95f);
            box.isTrigger = false;

            Transform modelT = root.transform.Find("Model");
            if (modelT == null)
            {
                var model = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath), root.transform);
                model.name = "Model";
                modelT = model.transform;
            }
            modelT.localPosition = Vector3.zero;
            modelT.localRotation = Quaternion.identity;

            Animator animator = GetOrAdd<Animator>(modelT.gameObject);
            animator.runtimeAnimatorController = controller;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            var tint = GetOrAdd<FrostTintView>(root);
            var tintSo = new SerializedObject(tint);
            tintSo.FindProperty("_modelRoot").objectReferenceValue = modelT;
            tintSo.FindProperty("_followSpeed").floatValue = 0.8f; // a dog freezes in seconds, not minutes
            tintSo.ApplyModifiedPropertiesWithoutUndo();

            var dog = GetOrAdd<MeatDog>(root);
            var so = new SerializedObject(dog);
            so.FindProperty("_corpsePrefab").objectReferenceValue = corpse.GetComponent<NetworkObject>();
            so.FindProperty("_animator").objectReferenceValue = animator;
            so.FindProperty("_bloodMaterial").objectReferenceValue = AssetDatabase.LoadAssetAtPath<Material>(BloodMaterialPath);
            so.FindProperty("_frostTint").objectReferenceValue = tint;
            so.FindProperty("_groundMask").intValue = LayerMask.GetMask("Default", "Railroad");
            SetArray(so.FindProperty("_bodyRenderers"), modelT.GetComponentsInChildren<Renderer>(true).Cast<Object>().ToArray());
            so.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, DogPath);
            log.Append("MeatDog prefab saved; ");
        }
        finally
        {
            if (exists) PrefabUtility.UnloadPrefabContents(root);
            else Object.DestroyImmediate(root);
        }

        GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(DogPath);
        RegisterNetworkPrefab(asset, log);
        return asset;
    }

    private static void WireLocomotive(GameObject dog, GameObject anomaly, System.Text.StringBuilder log)
    {
        RunSystemsBuilder.Edit(root =>
        {
            var director = GetOrAdd<MeatDogDirector>(RunSystemsBuilder.Area(root, RunSystemsBuilder.Monsters));
            var so = new SerializedObject(director);
            so.FindProperty("_dogPrefab").objectReferenceValue = dog.GetComponent<MeatDog>();
            SerializedProperty nav = so.FindProperty("_navigation");
            nav.FindPropertyRelative("GroundMask").intValue = LayerMask.GetMask("Default", "Railroad");
            nav.FindPropertyRelative("ObstacleMask").intValue = LayerMask.GetMask("Default");
            so.ApplyModifiedPropertiesWithoutUndo();
        });
        log.Append("RunSystems: MeatDogDirector wired; ");
    }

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

    private static int MaxAxis(Vector3 v)
    {
        Vector3 a = new(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
        return a.x >= a.y && a.x >= a.z ? 0 : a.y >= a.z ? 1 : 2;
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
