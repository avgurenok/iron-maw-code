using System.Collections.Generic;
using System.IO;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Builds the player (Forgotten) Animator Controller entirely from code so the graph can be rebuilt
/// in one click after swapping clips. Idempotent: copies Synty clips (originals untouched), configures
/// the Mixamo clip imports, builds the upper-body mask, and rebuilds Forgotten.controller on the same GUID
/// so prefab references survive. Blend tree speeds come from PlayerLocomotionClips (shared with runtime).
/// </summary>
public static class ForgottenAnimatorBuilder
{
    private const string Root = "Assets/_AlexAvgurenok/Animations&Controllers/forgotten";
    private const string SyntyCopyFolder = Root + "/Synty";
    private const string SyntySource = "Assets/Synty/AnimationBaseLocomotion/Animations/Polygon/Masculine/";
    private const string ControllerPath = Root + "/Forgotten.controller";
    private const string RigModelPath = "Assets/_AlexAvgurenok/Models/PLAYER_(forgotten)/forgotten52.fbx";
    private const string UpperBodyMaskPath = Root + "/Forgotten_UpperBody.mask";

    private const string CarryingFbx = Root + "/Carrying.fbx";
    private const string ClimbFbx = Root + "/Climbing Ladder.fbx";
    private const string ThrowFbx = Root + "/Throw.fbx";

    // Ring order: F, FR, R, BR, B, BL, L, FL, matching PlayerLocomotionClips.
    private static readonly string[] RingSuffixes =
        { "FwdStrafeF", "FwdStrafeFR", "FwdStrafeR", "BckStrafeBR", "BckStrafeB", "BckStrafeBL", "FwdStrafeL", "FwdStrafeFL" };

    private static readonly Vector2[] RingDirections =
    {
        new(0f, 1f), new(0.7071f, 0.7071f), new(1f, 0f), new(0.7071f, -0.7071f),
        new(0f, -1f), new(-0.7071f, -0.7071f), new(-1f, 0f), new(-0.7071f, 0.7071f),
    };

    [MenuItem("IRON MAW/Animation/Build Forgotten Animator")]
    public static void Build()
    {
        Dictionary<string, string> copied = CopySyntyClips();
        ConfigureMixamoClip(CarryingFbx, "Carrying", loop: true);
        // The Mixamo ladder root is raised ~0.8 m and turned 180°, so bake height from feet and orientation/XZ from the body.
        ConfigureMixamoClip(ClimbFbx, "ClimbLadder", loop: true, heightFromFeet: true, orientByBody: true);
        ConfigureMixamoClip(ThrowFbx, "Throw", loop: false);
        AvatarMask upperBody = BuildUpperBodyMask();
        BuildController(copied, upperBody);

        AssetDatabase.SaveAssets();
        Debug.Log($"[ForgottenAnimatorBuilder] Built {ControllerPath}");
    }

    private static IEnumerable<string> SyntyFiles()
    {
        yield return "Idle/A_Idle_Standing_Masc";
        yield return "Idle/A_Idle_Crouching_Masc";
        foreach (string s in RingSuffixes)
        {
            yield return $"Locomotion/Walk/A_Walk_{s}_Masc";
            yield return $"Locomotion/Run/A_Run_{s}_Masc";
            yield return $"Locomotion/Crouch/A_Crouch_{s}_Masc";
        }
        yield return "Locomotion/Sprint/A_Sprint_F_Masc";
        yield return "InAir/A_Jump_Idle_Masc";    // also contains A_Land_Idle_Masc
        yield return "InAir/A_Jump_Running_Masc";
        yield return "InAir/A_InAir_FallShort_Masc";
        yield return "InAir/A_Land_IdleSoft_Masc";
    }

    /// <returns>File name without extension -> path of the copy.</returns>
    private static Dictionary<string, string> CopySyntyClips()
    {
        EnsureFolder(SyntyCopyFolder);
        var result = new Dictionary<string, string>();

        foreach (string relative in SyntyFiles())
        {
            string source = SyntySource + relative + ".fbx";
            string fileName = Path.GetFileName(relative);
            string destination = $"{SyntyCopyFolder}/{fileName}.fbx";

            if (AssetDatabase.LoadMainAssetAtPath(destination) == null && !AssetDatabase.CopyAsset(source, destination))
            {
                Debug.LogError($"[ForgottenAnimatorBuilder] Failed to copy {source}");
                continue;
            }

            var importer = (ModelImporter)AssetImporter.GetAtPath(destination);
            if (importer.animationCompression != ModelImporterAnimationCompression.Optimal)
            {
                // 12 FPS stepping doesn't need key precision, but web memory matters.
                importer.animationCompression = ModelImporterAnimationCompression.Optimal;
                importer.SaveAndReimport();
            }

            result[fileName] = destination;
        }

        return result;
    }

    private static void ConfigureMixamoClip(string path, string clipName, bool loop,
        bool heightFromFeet = false, bool orientByBody = false)
    {
        var importer = (ModelImporter)AssetImporter.GetAtPath(path);
        ModelImporterClipAnimation[] clips = importer.clipAnimations.Length > 0
            ? importer.clipAnimations
            : importer.defaultClipAnimations;

        ModelImporterClipAnimation clip = clips[0];
        clip.name = clipName;
        clip.loopTime = loop;
        clip.loopPose = loop;
        // In-place: bake all root motion into the pose; the CharacterController moves the body.
        clip.lockRootRotation = true;
        clip.keepOriginalOrientation = !orientByBody;
        clip.lockRootHeightY = true;
        clip.keepOriginalPositionY = !heightFromFeet;
        clip.heightFromFeet = heightFromFeet;
        clip.lockRootPositionXZ = true;
        clip.keepOriginalPositionXZ = !orientByBody;

        importer.clipAnimations = new[] { clip };
        importer.animationCompression = ModelImporterAnimationCompression.Optimal;
        importer.SaveAndReimport();
    }

    private static AnimationClip LoadClip(string path, string clipName)
    {
        foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
            if (asset is AnimationClip clip && clip.name == clipName)
                return clip;

        Debug.LogError($"[ForgottenAnimatorBuilder] Clip '{clipName}' not found in {path}");
        return null;
    }

    /// <summary>
    /// Synty clips plant the left foot at different normalized times (walk F 0.69, run F 0.92, walk B 0.87...), so a
    /// blend of two of them tangled the legs, and no single phase meant "foot down". Each moving child gets a cycle
    /// offset that puts its left-foot plant at normalized 0 (right plant near 0.5): the gait phase the first-person
    /// clone reports (FirstPersonBody.TryGetGaitCycles) drives the head bob and footstep sounds.
    /// </summary>
    private static void AlignFootPlants(params BlendTree[] trees)
    {
        GameObject rig = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(RigModelPath));
        try
        {
            Animator animator = rig.GetComponent<Animator>();
            if (animator == null) animator = rig.AddComponent<Animator>();
            if (animator.avatar == null)
                foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(RigModelPath))
                    if (o is Avatar avatar) animator.avatar = avatar;
            Transform leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);

            foreach (BlendTree tree in trees)
            {
                ChildMotion[] children = tree.children;
                for (int i = 0; i < children.Length; i++)
                {
                    if (children[i].motion is not AnimationClip clip || clip.name.Contains("Idle")) continue;
                    children[i].cycleOffset = LeftFootPlant(clip, rig, leftFoot);
                }
                tree.children = children;
            }
        }
        finally { Object.DestroyImmediate(rig); }
    }

    /// <summary>Normalized time at which the left foot first drops within 2 cm of its lowest height in the clip.</summary>
    private static float LeftFootPlant(AnimationClip clip, GameObject rig, Transform foot)
    {
        const int samples = 200;
        var heights = new float[samples];
        float min = float.MaxValue;
        for (int i = 0; i < samples; i++)
        {
            clip.SampleAnimation(rig, clip.length * i / samples);
            heights[i] = foot.position.y;
            min = Mathf.Min(min, heights[i]);
        }
        float threshold = min + 0.02f;
        for (int i = 0; i < samples; i++)
            if (heights[i] <= threshold && heights[(i + samples - 1) % samples] > threshold) return (float)i / samples;

        Debug.LogError($"[ForgottenAnimatorBuilder] {clip.name}: no left-foot plant found, cycle offset 0.");
        return 0f;
    }

    private static AnimationClip Synty(Dictionary<string, string> copied, string file, string clipName = null) =>
        copied.TryGetValue(file, out string path) ? LoadClip(path, clipName ?? file) : null;

    private static AvatarMask BuildUpperBodyMask()
    {
        var mask = AssetDatabase.LoadAssetAtPath<AvatarMask>(UpperBodyMaskPath);
        if (mask == null)
        {
            mask = new AvatarMask();
            AssetDatabase.CreateAsset(mask, UpperBodyMaskPath);
        }

        for (var part = AvatarMaskBodyPart.Root; part < AvatarMaskBodyPart.LastBodyPart; part++)
        {
            bool upper = part is AvatarMaskBodyPart.Body or AvatarMaskBodyPart.Head
                or AvatarMaskBodyPart.LeftArm or AvatarMaskBodyPart.RightArm
                or AvatarMaskBodyPart.LeftFingers or AvatarMaskBodyPart.RightFingers
                or AvatarMaskBodyPart.LeftHandIK or AvatarMaskBodyPart.RightHandIK
                // Foot IK is only driven on the first-person clone (FirstPersonBody pins its feet while it is lowered).
                or AvatarMaskBodyPart.LeftFootIK or AvatarMaskBodyPart.RightFootIK;
            mask.SetHumanoidBodyPartActive(part, upper);
        }

        EditorUtility.SetDirty(mask);
        return mask;
    }

    private static void BuildController(Dictionary<string, string> c, AvatarMask upperBody)
    {
        AnimatorController controller = LoadOrCreateEmptyController();

        AddParameter(controller, "VelX", AnimatorControllerParameterType.Float);
        AddParameter(controller, "VelZ", AnimatorControllerParameterType.Float);
        AddParameter(controller, "Speed", AnimatorControllerParameterType.Float);
        AddParameter(controller, "LocoSpeed", AnimatorControllerParameterType.Float, defaultFloat: 1f);
        AddParameter(controller, "ClimbSpeed", AnimatorControllerParameterType.Float);
        AddParameter(controller, "Crouch", AnimatorControllerParameterType.Bool);
        AddParameter(controller, "Grounded", AnimatorControllerParameterType.Bool, defaultBool: true);
        AddParameter(controller, "Climbing", AnimatorControllerParameterType.Bool);
        AddParameter(controller, "Carry", AnimatorControllerParameterType.Bool);
        AddParameter(controller, "Jump", AnimatorControllerParameterType.Trigger);
        AddParameter(controller, "Throw", AnimatorControllerParameterType.Trigger);

        BuildBaseLayer(controller, c);
        BuildUpperBodyLayer(controller, upperBody);

        EditorUtility.SetDirty(controller);
    }

    private static AnimatorController LoadOrCreateEmptyController()
    {
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        if (controller == null)
        {
            controller = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
        }

        // Clear all sub-assets but keep the asset itself (and its GUID).
        foreach (Object sub in AssetDatabase.LoadAllAssetsAtPath(ControllerPath))
            if (sub != controller) Object.DestroyImmediate(sub, true);

        controller.layers = new AnimatorControllerLayer[0];
        controller.parameters = new AnimatorControllerParameter[0];
        return controller;
    }

    private static void AddParameter(AnimatorController controller, string name, AnimatorControllerParameterType type,
        float defaultFloat = 0f, bool defaultBool = false)
    {
        controller.AddParameter(new AnimatorControllerParameter
        {
            name = name,
            type = type,
            defaultFloat = defaultFloat,
            defaultBool = defaultBool,
        });
    }

    private static AnimatorStateMachine AddLayer(AnimatorController controller, string name, AvatarMask mask, bool ikPass)
    {
        var stateMachine = new AnimatorStateMachine { name = name, hideFlags = HideFlags.HideInHierarchy };
        AssetDatabase.AddObjectToAsset(stateMachine, controller);

        controller.AddLayer(new AnimatorControllerLayer
        {
            name = name,
            stateMachine = stateMachine,
            avatarMask = mask,
            defaultWeight = 1f,
            blendingMode = AnimatorLayerBlendingMode.Override,
            iKPass = ikPass,
        });
        return stateMachine;
    }

    private static BlendTree NewTree(AnimatorController controller, string name)
    {
        var tree = new BlendTree { name = name, hideFlags = HideFlags.HideInHierarchy };
        AssetDatabase.AddObjectToAsset(tree, controller);
        return tree;
    }

    private static void BuildBaseLayer(AnimatorController controller, Dictionary<string, string> c)
    {
        AnimatorStateMachine sm = AddLayer(controller, "Base", null, ikPass: false);

        // Stand: idle + walk ring + jog ring + forward sprint.
        BlendTree stand = NewTree(controller, "Stand");
        stand.blendType = BlendTreeType.FreeformDirectional2D;
        stand.blendParameter = "VelX";
        stand.blendParameterY = "VelZ";
        stand.AddChild(Synty(c, "A_Idle_Standing_Masc"), Vector2.zero);
        for (int i = 0; i < RingSuffixes.Length; i++)
            stand.AddChild(Synty(c, $"A_Walk_{RingSuffixes[i]}_Masc"), RingDirections[i] * PlayerLocomotionClips.WalkSpeed);
        for (int i = 0; i < RingSuffixes.Length; i++)
            stand.AddChild(Synty(c, $"A_Run_{RingSuffixes[i]}_Masc"), RingDirections[i] * PlayerLocomotionClips.JogSpeed);
        stand.AddChild(Synty(c, "A_Sprint_F_Masc"), new Vector2(0f, PlayerLocomotionClips.SprintSpeed));

        BlendTree crouch = NewTree(controller, "Crouch");
        crouch.blendType = BlendTreeType.FreeformDirectional2D;
        crouch.blendParameter = "VelX";
        crouch.blendParameterY = "VelZ";
        crouch.AddChild(Synty(c, "A_Idle_Crouching_Masc"), Vector2.zero);
        for (int i = 0; i < RingSuffixes.Length; i++)
            crouch.AddChild(Synty(c, $"A_Crouch_{RingSuffixes[i]}_Masc"), RingDirections[i] * PlayerLocomotionClips.CrouchSpeed);

        AlignFootPlants(stand, crouch);

        // Jump takeoff: standing or running.
        BlendTree jump = NewTree(controller, "Jump");
        jump.blendType = BlendTreeType.Simple1D;
        jump.blendParameter = "Speed";
        jump.useAutomaticThresholds = false;
        jump.AddChild(Synty(c, "A_Jump_Idle_Masc"), 0f);
        jump.AddChild(Synty(c, "A_Jump_Running_Masc"), PlayerLocomotionClips.JogSpeed);

        AnimatorState standState = sm.AddState("Stand", new Vector3(300f, 100f));
        standState.motion = stand;
        standState.speedParameterActive = true;
        standState.speedParameter = "LocoSpeed";

        AnimatorState crouchState = sm.AddState("Crouch", new Vector3(300f, 250f));
        crouchState.motion = crouch;
        crouchState.speedParameterActive = true;
        crouchState.speedParameter = "LocoSpeed";

        AnimatorState jumpState = sm.AddState("Jump", new Vector3(600f, 0f));
        jumpState.motion = jump;

        AnimatorState fallState = sm.AddState("Fall", new Vector3(850f, 100f));
        fallState.motion = Synty(c, "A_InAir_FallShort_Masc");

        AnimatorState landState = sm.AddState("Land", new Vector3(600f, 200f));
        landState.motion = Synty(c, "A_Land_IdleSoft_Masc");

        AnimatorState climbState = sm.AddState("Climb", new Vector3(600f, 400f));
        climbState.motion = LoadClip(ClimbFbx, "ClimbLadder");
        climbState.speedParameterActive = true;
        climbState.speedParameter = "ClimbSpeed";

        sm.defaultState = standState;

        // Transition order matters: the first matching one wins.
        AnimatorStateTransition toClimb = sm.AddAnyStateTransition(climbState);
        toClimb.canTransitionToSelf = false;
        Setup(toClimb, 0.15f, null, (AnimatorConditionMode.If, 0f, "Climbing"));

        Setup(climbState.AddTransition(fallState), 0.15f, null,
            (AnimatorConditionMode.IfNot, 0f, "Climbing"), (AnimatorConditionMode.IfNot, 0f, "Grounded"));
        Setup(climbState.AddTransition(standState), 0.2f, null, (AnimatorConditionMode.IfNot, 0f, "Climbing"));

        Setup(standState.AddTransition(jumpState), 0.05f, null, (AnimatorConditionMode.If, 0f, "Jump"));
        Setup(standState.AddTransition(fallState), 0.2f, null, (AnimatorConditionMode.IfNot, 0f, "Grounded"));
        Setup(standState.AddTransition(crouchState), 0.2f, null, (AnimatorConditionMode.If, 0f, "Crouch"));

        Setup(crouchState.AddTransition(fallState), 0.2f, null, (AnimatorConditionMode.IfNot, 0f, "Grounded"));
        Setup(crouchState.AddTransition(standState), 0.2f, null, (AnimatorConditionMode.IfNot, 0f, "Crouch"));

        // Short hop onto a ledge: landed before the clip finished.
        Setup(jumpState.AddTransition(landState), 0.1f, 0.5f,
            (AnimatorConditionMode.If, 0f, "Grounded"), (AnimatorConditionMode.Less, 1f, "Speed"));
        Setup(jumpState.AddTransition(standState), 0.15f, 0.5f,
            (AnimatorConditionMode.If, 0f, "Grounded"), (AnimatorConditionMode.Greater, 1f, "Speed"));
        Setup(jumpState.AddTransition(fallState), 0.1f, 0.95f);

        Setup(fallState.AddTransition(crouchState), 0.1f, null,
            (AnimatorConditionMode.If, 0f, "Grounded"), (AnimatorConditionMode.If, 0f, "Crouch"));
        Setup(fallState.AddTransition(landState), 0.05f, null,
            (AnimatorConditionMode.If, 0f, "Grounded"), (AnimatorConditionMode.Less, 1f, "Speed"));
        Setup(fallState.AddTransition(standState), 0.15f, null,
            (AnimatorConditionMode.If, 0f, "Grounded"), (AnimatorConditionMode.Greater, 1f, "Speed"));

        Setup(landState.AddTransition(crouchState), 0.15f, null, (AnimatorConditionMode.If, 0f, "Crouch"));
        Setup(landState.AddTransition(standState), 0.15f, null, (AnimatorConditionMode.Greater, 1f, "Speed"));
        Setup(landState.AddTransition(standState), 0.15f, 0.85f);
    }

    private static void BuildUpperBodyLayer(AnimatorController controller, AvatarMask upperBody)
    {
        // IK Pass on the last layer so IK applies to the final pose (see PlayerBodyAnimator).
        AnimatorStateMachine sm = AddLayer(controller, "UpperBody", upperBody, ikPass: true);

        AnimatorState empty = sm.AddState("Empty", new Vector3(300f, 100f)); // no motion = transparent layer
        AnimatorState carry = sm.AddState("Carry", new Vector3(300f, 250f));
        carry.motion = LoadClip(CarryingFbx, "Carrying");
        AnimatorState throwState = sm.AddState("Throw", new Vector3(600f, 100f));
        throwState.motion = LoadClip(ThrowFbx, "Throw");
        sm.defaultState = empty;

        AnimatorStateTransition toThrow = sm.AddAnyStateTransition(throwState);
        toThrow.canTransitionToSelf = false;
        Setup(toThrow, 0.05f, null, (AnimatorConditionMode.If, 0f, "Throw"));
        Setup(throwState.AddTransition(empty), 0.2f, 0.85f);

        Setup(empty.AddTransition(carry), 0.2f, null, (AnimatorConditionMode.If, 0f, "Carry"));
        Setup(carry.AddTransition(empty), 0.2f, null, (AnimatorConditionMode.IfNot, 0f, "Carry"));
    }

    private static void Setup(AnimatorStateTransition transition, float duration, float? exitTime,
        params (AnimatorConditionMode mode, float threshold, string parameter)[] conditions)
    {
        transition.duration = duration;
        transition.hasFixedDuration = true;
        transition.hasExitTime = exitTime.HasValue;
        transition.exitTime = exitTime ?? 0f;
        foreach ((AnimatorConditionMode mode, float threshold, string parameter) in conditions)
            transition.AddCondition(mode, threshold, parameter);
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }
}
