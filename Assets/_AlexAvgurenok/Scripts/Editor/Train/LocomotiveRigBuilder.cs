using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using System.Linq;
using Avgurenok.API;
using Avgurenok.Gameplay;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds the train's gameplay rig onto the Locomotive prefab entirely from code, taking tuning
/// from the trimmed LocomotiveRigParts donor, so every model iteration is rebuilt with one click.
/// Idempotent: a rerun strips everything generated and rebuilds it. Builds root systems, the
/// boarding zone, floor surfaces, primitive colliders (all MeshColliders are removed), ladder,
/// furnace, lever, horn, printer (LocomotiveRigBuilder.Printer.cs), the cloned audio orchestra, interior
/// lighting and the crew cage.
/// All dimensions are in prefab-root space (meters), measured by raycasts on the Cowcatcher mesh;
/// if the model changes, fix the constants and rebuild.
/// DO NOT rebuild casually: it resets hand-tuned values. Ask the user before every run.
/// </summary>
[NoAutoStaticsCleanup]
public static partial class LocomotiveRigBuilder
{
    private const string PrefabPath = "Assets/_AlexAvgurenok/Prefabs/Locomotive.prefab";
    private const string DonorPath = "Assets/_AlexAvgurenok/Scripts/Editor/Train/RigParts/LocomotiveRigParts.prefab";
    private const string NetworkPrefabsPath = "Assets/DefaultNetworkPrefabs.asset";

    private const string RigName = "Rig";
    // Prefix for objects the builder puts INSIDE the model (where a collider must move with the mesh).
    private const string GeneratedPrefix = "Rig_";

    private const string ModelRoot = "Cowcatcher/Body_Pivot";
    private const string MawGrilleMountPath = ModelRoot + "/Interior_Group/Interior_MawGrille_Mount";
    private const string MawGlowPath = ModelRoot + "/Interior_Group/Interior_MawGlow";
    private const string LeverHandlePath = ModelRoot + "/Interior_Group/Interior_SpeedLever_Mount/Interior_SpeedLever_Handle";
    private const string HornCordPath = ModelRoot + "/Interior_Group/Interior_HornCord";
    private const string RoofLadderMeshPath = ModelRoot + "/Porch_Group/Porch_RoofLadder";

    private const string InteriorPath = ModelRoot + "/Interior_Group";
    private const string SpeedometerPath = InteriorPath + "/Interior_Speedometer_Mount";
    private const string ThermometerPath = InteriorPath + "/Interior_Thermometer_Mount";
    private const string OdometerMountPath = InteriorPath + "/Interior_Odometer_Mount";
    private const string TimerMountPath = InteriorPath + "/Interior_Timer_Mount";
    private const string TimerMeshPath = TimerMountPath + "/Interior_Timer";
    private const string TimerScreenMaterial = "IM_Dark";
    private const string TimerFontPath = "Assets/_AlexAvgurenok/Settings/UI/PaperFont.asset";
    private const string TimerCrtMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/_station/M_AltarCRT.mat"; // shared with the altar rate CRT

    // The timer screen is the largest flat IM_Dark face, recessed ~9 cm behind a brass bezel.
    // The face floats TimerCanvasLift in front (4 mm z-fought under PSX vertex snapping); the outline
    // bleeds into the recess walls and must exceed their spread at Lift height (~0.8 cm).
    private const float LocomotiveScatterAnchorRadius = 40f;
    private const float TimerCanvasLift = 0.02f;
    private const float TimerOutlineBleed = 0.015f;
    private const float TimerCanvasPixelsWide = 111f; // canvas "pixels" across the screen width

    // Gauge sweep is +-90 deg from vertical (model pose = midpoint); the tip stays inside the dark dial up to ~92 deg.
    private const float NeedleSweep = 90f;

    // Model geometry (meters, root space).
    private const float Floor = 2.08f;          // floor everywhere: Belly, passage, cab, porch
    private const float Ceiling = 5.18f;        // interior ceiling
    private const float RoofTop = 6.0f;         // roof ridge, |x| <= 1
    private const float InnerWall = 1.97f;      // inner face of the side walls
    private const float ShroudOuter = 2.58f;    // outer face of the shroud
    private const float ShroudTop = 3.06f;      // shroud ledge
    private const float HullRear = -7.70f;      // rear wall, outer face
    private const float RearWallInner = -7.30f; // rear wall, Belly-side face
    // Wall COLLIDER faces measured on Body_Hull (2026-12-03): blood decals sit on colliders, so a collider behind
    // the visible wall buries them (was 13 mm on the sides, 50 mm at the rear). The hull side is vertical up to
    // ~4.3 m (Belly 1.957, cab 2.00), so side boxes go up to WallColliderTop, above the old 3.85 where the
    // shoulder slabs stood 14 cm behind it. Cab: own side boxes, front wall 7.85, chamfered front corners.
    private const float WallColliderFace = 1.957f;
    private const float CabWallColliderFace = 2.00f;
    private const float WallColliderTop = 4.35f;
    private const float RearWallColliderFace = -7.25f;
    private const float CabFrontColliderFace = 7.85f;
    private const float CabUpperPad = 0.10f;
    private const float CabFrontInner = 7.90f;
    private const float HullFront = 8.55f;
    private const float FurnaceFace = 0.64f;    // Belly front wall with the maw
    private const float PassageStart = 1.20f;   // nook before the passage to the cab
    private const float CabRearInner = 3.27f;
    private const float PassageLeft = 0.738f, PassageRight = 1.753f, PassageTop = 4.26f;
    private const float SideDoorRear = -6.92f, SideDoorFront = -5.58f, SideDoorTop = 4.07f;
    private const float RearDoorHalfWidth = 0.70f, RearDoorTop = 4.18f;

    // Furnace maw on the Belly front wall (rectangle around the lens).
    private const float MawLeft = -1.75f, MawRight = 0.25f, MawBottom = 2.80f, MawTop = 4.75f;
    private const float MawBack = 2.12f; // behind the Interior_MawGlow plane (z 2.08)

    [MenuItem("IRON MAW/Train/Rebuild Locomotive Rig")]
    public static void Build()
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        GameObject donor = PrefabUtility.LoadPrefabContents(DonorPath);
        var map = new Dictionary<Object, Object>();

        try
        {
            Strip(root);

            BuildRootSystems(root, donor, map);

            Transform rig = NewChild(root.transform, RigName);
            rig.gameObject.AddComponent<AudioMotionFrameVolume>();
            SetFields(rig.GetComponent<AudioMotionFrameVolume>(),
                ("_localCenter", new Vector3(0f, 3.3f, -0.75f)),
                ("_localSize", new Vector3(5.2f, 6.6f, 20.0f)),
                ("_padding", new Vector3(0.5f, 1.0f, 1.0f)));

            BuildBoardingZone(rig, donor);
            BuildSurfaceZones(rig);
            BuildColliders(NewChild(rig, "Colliders"));
            BuildAudio(rig, donor, map);
            BuildFurnace(root, rig, donor, map);
            BuildChimneySmoke(root);
            BuildLever(root, donor, map);
            BuildHorn(root, rig, donor, map);
            BuildPrinter(root, rig);
            BuildStickSurface(root);
            BuildRoofLadder(root, rig, donor);
            BuildInstruments(root);
            BuildInteriorLighting(root, rig);
            BuildCrewCageAndStations(root, rig);

            RemapDonorReferences(root, donor, map);
            PruneUnusedAudio(root, rig.Find("Audio"));
            if (!TidyAudio(root, rig.Find("Audio"))) return;
            SetLayerRecursive(rig.gameObject, LayerMask.NameToLayer("Train"));
            root.layer = LayerMask.NameToLayer("Train");
            SetLayerRecursive(rig.Find(CrewCageName).gameObject, LayerMask.NameToLayer("Ignore Raycast"));

            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(donor);
            PrefabUtility.UnloadPrefabContents(root);
        }

        RegisterNetworkPrefab();
        AssetDatabase.SaveAssets();
        Debug.Log($"[LocomotiveRigBuilder] Rebuilt {PrefabPath}");
    }

    private static void Strip(GameObject root)
    {
        Transform oldRig = root.transform.Find(RigName);
        if (oldRig != null) Object.DestroyImmediate(oldRig.gameObject);

        foreach (Transform t in root.GetComponentsInChildren<Transform>(true).ToArray())
        {
            if (t == null) continue;
            if (t.name.StartsWith(GeneratedPrefix)) { Object.DestroyImmediate(t.gameObject); continue; }

            StripInstruments(t);

            // Interactables first — they [RequireComponent(Collider)].
            DestroyAll<FurnaceInteractable>(t);
            DestroyAll<FurnaceGlowController>(t);
            DestroyAll<ThrottleLever>(t);
            DestroyAll<TrainHornInteractable>(t);
            DestroyAll<Collider>(t); // the model has no colliders of its own, only ours and MeshColliders
        }
    }

    private static void DestroyAll<T>(Transform t) where T : Component
    {
        foreach (T c in t.GetComponents<T>()) Object.DestroyImmediate(c);
    }

    private static void BuildRootSystems(GameObject root, GameObject donor, Dictionary<Object, Object> map)
    {
        map[donor] = root;
        map[donor.transform] = root.transform;

        // Flags only: the prefab has its own GlobalObjectIdHash, which must not be copied.
        NetworkObject networkObject = GetOrAdd<NetworkObject>(root);
        CopyProperties(donor.GetComponent<NetworkObject>(), networkObject,
            "Ownership", "AlwaysReplicateAsRoot", "SynchronizeTransform", "ActiveSceneSynchronization",
            "SceneMigrationSynchronization", "SpawnWithObservers", "DontDestroyWithOwner",
            "AutoObjectParentSync", "SyncOwnerTransformWhenParented", "AllowOwnerToParent");
        map[donor.GetComponent<NetworkObject>()] = networkObject;

        foreach (Component src in donor.GetComponents<Component>())
        {
            if (src is Transform or NetworkObject or TrainPath or TrainDoorManager) continue;

            // Not `??`: a missing component is a Unity fake null that `??` lets through.
            Component dst = root.GetComponent(src.GetType());
            if (dst == null) dst = root.AddComponent(src.GetType());
            EditorUtility.CopySerialized(src, dst);
            map[src] = dst;
        }

        // The donor's speed 0 was a debug leftover; 7 is the working value that sound and lever scale from.
        SetFields(root.GetComponent<TrainAuthority>(), ("_speed", 8.5f), ("_path", (Object)null));

        // Rigid body on two bogies following TrainPath (assigned in the scene).
        SetFields(GetOrAdd<TrainRigidCarFollower>(root),
            ("_frontBogie", Require(root, "Cowcatcher/BogieFront_Pivot")),
            ("_rearBogie", Require(root, "Cowcatcher/BogieRear_Pivot")),
            ("_extraBogies", new[] { Require(root, "Cowcatcher/BogieMid_Pivot") }));

        BuildRunningGear(root);
    }

    // Tread radii measured from wheelset mesh vertices (axle center to rail head, root y=0).
    // Crank and rod lengths come from the prefab pose at runtime.
    private const float FrontTreadRadius = 0.500f, DriverTreadRadius = 0.849f;
    private const float RightSideLead = 90f;    // right side leads left by a quarter turn
    private const float RearDriverPhase = 37f;  // rear driver bogie is out of phase with the middle one

    private static void BuildRunningGear(GameObject root)
    {
        var so = new SerializedObject(GetOrAdd<LocomotiveRunningGear>(root));
        SerializedProperty bogies = so.FindProperty("_bogies");
        bogies.arraySize = 3;

        FillBogie(root, bogies.GetArrayElementAtIndex(0), "BogieFront", FrontTreadRadius, 0f, null, null);
        FillBogie(root, bogies.GetArrayElementAtIndex(1), "BogieMid", DriverTreadRadius, 0f, "Exterior_PistonSkirt1", "Exterior_PistonSkirt1_CrossheadSocket");
        FillBogie(root, bogies.GetArrayElementAtIndex(2), "BogieRear", DriverTreadRadius, RearDriverPhase, "Exterior_PistonSkirt2", "Exterior_PistonSkirt2_CrossheadSocket");
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void FillBogie(GameObject root, SerializedProperty p, string bogie, float radius, float phase, string skirt, string socket)
    {
        const string C = "Cowcatcher/";
        string frame = bogie == "BogieFront" ? $"{C}{bogie}_Pivot/{bogie}_Chassis_Mount/{bogie}_Frame/" : $"{C}{bogie}_Pivot/{bogie}_Chassis_Mount/";
        p.FindPropertyRelative("Name").stringValue = bogie;
        p.FindPropertyRelative("Pivot").objectReferenceValue = Require(root, $"{C}{bogie}_Pivot");
        p.FindPropertyRelative("TreadRadius").floatValue = radius;
        p.FindPropertyRelative("PhaseOffsetDegrees").floatValue = phase;
        p.FindPropertyRelative("DriverIndex").intValue = 1;

        SerializedProperty wheels = p.FindPropertyRelative("Wheelsets");
        wheels.arraySize = 2;
        for (int i = 0; i < 2; i++)
            wheels.GetArrayElementAtIndex(i).objectReferenceValue = Require(root, $"{frame}{bogie}_Wheelset{i + 1}");

        SerializedProperty sides = p.FindPropertyRelative("Sides");
        sides.arraySize = skirt == null ? 0 : 2;
        if (skirt == null) return;

        string[] letters = { "L", "R" };
        for (int s = 0; s < 2; s++)
        {
            string l = letters[s];
            string mount = $"{C}{bogie}_Pivot/{bogie}_Chassis_Mount/{bogie}_Mechanism_Mount_{l}/";
            SerializedProperty side = sides.GetArrayElementAtIndex(s);
            side.FindPropertyRelative("PhaseLeadDegrees").floatValue = l == "R" ? RightSideLead : 0f;

            SerializedProperty pins = side.FindPropertyRelative("CrankPins");
            pins.arraySize = 2;
            for (int i = 0; i < 2; i++)
                pins.GetArrayElementAtIndex(i).objectReferenceValue = Require(root, $"{mount}{bogie}_CrankPin{i + 1}_{l}");

            side.FindPropertyRelative("CouplingRod").objectReferenceValue = Require(root, $"{mount}{bogie}_CouplingRod_{l}");
            side.FindPropertyRelative("MainRod").objectReferenceValue = Require(root, $"{mount}{bogie}_MainRod_{l}");
            Transform skirtT = Require(root, $"{C}Body_Pivot/Exterior_Group/{skirt}_{l}");
            side.FindPropertyRelative("Crosshead").objectReferenceValue = skirtT.Find($"{socket}_{l}");
            side.FindPropertyRelative("PistonSkirt").objectReferenceValue = skirtT.GetComponent<Renderer>();
        }
    }

    private static void BuildBoardingZone(Transform rig, GameObject donor)
    {
        Transform donorZone = donor.transform.Find("Locomotive/LocomotiveBoardColliders");

        GameObject zone = NewChild(rig, "BoardingZone").gameObject;
        TrainCarAnchor anchor = zone.AddComponent<TrainCarAnchor>();
        EditorUtility.CopySerialized(donorZone.GetComponent<TrainCarAnchor>(), anchor);
        zone.AddComponent<TrainBoardingZone>();
        Rigidbody body = zone.AddComponent<Rigidbody>();
        EditorUtility.CopySerialized(donorZone.GetComponent<Rigidbody>(), body);

        // Feet volumes fitted to the walkable surfaces (LocomotiveRigBuilder.BoardingZone.cs).
        ConformBoardingZone(rig);
    }

    private static void BuildSurfaceZones(Transform rig)
    {
        Transform wood = NewChild(rig, "Surface_Wood_Belly");
        SetFields(wood.gameObject.AddComponent<TrainSurfaceZone>(), ("_surface", (int)GroundSurface.Wood));

        // Ankle-high above the floor, so the roof above Belly stays metal.
        const float low = Floor - 0.2f, high = Floor + 0.8f;
        AddBox(wood, "BellyFloor", new Vector3(-InnerWall, low, RearWallInner), new Vector3(InnerWall, high, FurnaceFace), trigger: true);
        AddBox(wood, "PassageNook", new Vector3(PassageLeft, low, FurnaceFace), new Vector3(InnerWall, high, PassageStart), trigger: true);
        AddBox(wood, "Passage", new Vector3(PassageLeft, low, PassageStart), new Vector3(PassageRight, high, CabRearInner), trigger: true);
    }

    private static void BuildColliders(Transform parent)
    {
        // Lower hull: frame, wheel zone, pilot.
        AddBox(parent, "Chassis", new Vector3(-ShroudOuter, 1.50f, HullRear), new Vector3(ShroudOuter, Floor, 7.60f));
        AddBox(parent, "ChassisNose", new Vector3(-2.30f, 1.50f, 7.60f), new Vector3(2.30f, Floor, HullFront));
        AddBox(parent, "Undercarriage", new Vector3(-1.90f, 0.20f, -9.60f), new Vector3(1.90f, 1.50f, 6.90f));
        AddBox(parent, "Pilot", new Vector3(-2.40f, 0.10f, 6.90f), new Vector3(2.40f, 2.00f, 9.05f));

        // Side walls; the left one is split for the Belly side door.
        foreach (float side in new[] { 1f, -1f })
        {
            var spans = side > 0f
                ? new[] { (HullRear, HullFront) }
                : new[] { (HullRear, SideDoorRear), (SideDoorFront, HullFront) };
            string s = side > 0f ? "R" : "L";

            foreach ((float z0, float z1) in spans)
            {
                string tag = $"{s}_{z0:0.#}";
                AddBoxX(parent, $"Wall_{tag}", side, WallColliderFace, 2.30f, Floor, WallColliderTop, z0, Mathf.Min(z1, CabRearInner));
                if (z1 > CabRearInner)
                    AddBoxX(parent, $"Wall_{s}_Cab", side, CabWallColliderFace, 2.30f, Floor, WallColliderTop, CabRearInner, z1);
                AddBoxX(parent, $"Shroud_{tag}", side, 2.30f, ShroudOuter, Floor, ShroudTop, z0, Mathf.Min(z1, 7.60f));
                AddSlab(parent, $"ShoulderLow_{tag}", side, new Vector2(2.32f, 3.85f), new Vector2(2.47f, 3.06f), 0.2f, z0, z1);
            }

            // Roof slopes stay whole over the door; players walk under them.
            AddSlab(parent, $"ShoulderMid_{s}", side, new Vector2(2.00f, 4.99f), new Vector2(2.32f, 3.85f), 0.2f, HullRear, HullFront);
            AddSlab(parent, $"ShoulderHigh_{s}", side, new Vector2(1.50f, 5.66f), new Vector2(2.00f, 4.99f), 0.3f, HullRear, HullFront);
            AddSlab(parent, $"ShoulderTop_{s}", side, new Vector2(1.00f, RoofTop), new Vector2(1.50f, 5.66f), 0.3f, HullRear, HullFront);
        }
        AddBox(parent, "SideDoorHead_L", new Vector3(-2.30f, SideDoorTop, SideDoorRear), new Vector3(-WallColliderFace, 4.60f, SideDoorFront));
        AddBox(parent, "SideDoorStep_L", new Vector3(-3.25f, 0.80f, -7.25f), new Vector3(-2.55f, 0.92f, -5.15f));
        AddBox(parent, "SideDoorSill_L", new Vector3(-2.55f, Floor, SideDoorRear), new Vector3(-2.15f, 2.13f, SideDoorFront));

        AddBox(parent, "Roof", new Vector3(-1.00f, Ceiling, HullRear), new Vector3(1.00f, RoofTop, HullFront));
        AddBox(parent, "Chimney", new Vector3(-0.80f, 5.95f, 1.80f), new Vector3(0.80f, 6.47f, 3.45f));
        AddBox(parent, "RoofHatch", new Vector3(-0.33f, 5.97f, 4.63f), new Vector3(0.93f, 6.42f, 5.88f));

        // Belly rear wall with the porch door.
        AddBox(parent, "RearWall_L", new Vector3(-WallColliderFace, Floor, HullRear), new Vector3(-RearDoorHalfWidth, Ceiling, RearWallColliderFace));
        AddBox(parent, "RearWall_R", new Vector3(RearDoorHalfWidth, Floor, HullRear), new Vector3(WallColliderFace, Ceiling, RearWallColliderFace));
        AddBox(parent, "RearWall_Head", new Vector3(-RearDoorHalfWidth, RearDoorTop, HullRear), new Vector3(RearDoorHalfWidth, Ceiling, RearWallColliderFace));

        // Belly front wall = furnace. The maw grille gets no collider so throws don't bounce off it;
        // the maw floor catches whatever didn't burn.
        AddBox(parent, "Furnace_Left", new Vector3(-InnerWall, Floor, FurnaceFace), new Vector3(MawLeft, Ceiling, CabRearInner));
        AddBox(parent, "Furnace_Right", new Vector3(MawRight, Floor, FurnaceFace), new Vector3(PassageLeft, Ceiling, CabRearInner));
        AddBox(parent, "Furnace_LowerLip", new Vector3(MawLeft, Floor, FurnaceFace), new Vector3(MawRight, MawBottom, CabRearInner));
        AddBox(parent, "Furnace_UpperLip", new Vector3(MawLeft, MawTop, FurnaceFace), new Vector3(MawRight, Ceiling, CabRearInner));
        AddBox(parent, "Furnace_Back", new Vector3(MawLeft, MawBottom, MawBack), new Vector3(MawRight, MawTop, CabRearInner));

        // Belly -> cab passage.
        AddBox(parent, "Passage_RightWall", new Vector3(PassageRight, Floor, PassageStart), new Vector3(InnerWall, Ceiling, CabRearInner));
        AddBox(parent, "Passage_Lintel", new Vector3(PassageLeft, PassageTop, PassageStart), new Vector3(PassageRight, Ceiling, CabRearInner));

        // Cab.
        AddBox(parent, "Cab_FrontWall", new Vector3(-InnerWall, Floor, CabFrontColliderFace), new Vector3(InnerWall, Ceiling, HullFront));
        // The hull's front corners are chamfered; a square box corner left a pocket where the camera saw outside.
        foreach (float side in new[] { 1f, -1f })
        {
            string s = side > 0f ? "R" : "L";
            AddChamferY(parent, $"Cab_CornerA_{s}", side, new Vector2(2.00f, 7.00f), new Vector2(1.80f, 7.60f), 0.3f, Floor, Ceiling);
            AddChamferY(parent, $"Cab_CornerB_{s}", side, new Vector2(1.80f, 7.60f), new Vector2(1.44f, 7.90f), 0.3f, Floor, Ceiling);
            // Upper cab padding, CabUpperPad into the room on the hull's roof curve (two chords): standing on the
            // timer put the head into the curve and the camera saw outside. Blood there hovers that much; fine.
            AddSlab(parent, $"Cab_ShoulderPadLow_{s}", side, new Vector2(2.00f, 4.35f), new Vector2(1.78f, 4.80f), CabUpperPad, CabRearInner, CabFrontColliderFace);
            AddSlab(parent, $"Cab_ShoulderPadHigh_{s}", side, new Vector2(1.78f, 4.80f), new Vector2(1.30f, Ceiling), CabUpperPad, CabRearInner, CabFrontColliderFace);
        }
        AddBox(parent, "Cab_CeilingPad", new Vector3(-1.35f, Ceiling - CabUpperPad, CabRearInner), new Vector3(1.35f, Ceiling, CabFrontColliderFace));
        AddBox(parent, "Cab_Bench", new Vector3(-InnerWall, Floor, 4.45f), new Vector3(-0.95f, 2.78f, 6.55f));
        BuildFaxColliders(parent); // fitted to the tray: printed sheets must land on it
        AddBox(parent, "Cab_Timer", new Vector3(-1.90f, Floor, 6.65f), new Vector3(-0.77f, 3.55f, CabFrontInner));
        AddBox(parent, "Cab_Odometer", new Vector3(-1.01f, 3.90f, 6.66f), new Vector3(1.01f, Ceiling, CabFrontInner));
        AddBox(parent, "Cab_LeverHousing", new Vector3(1.17f, 2.98f, 7.22f), new Vector3(1.79f, 3.94f, 7.84f));
        AddBox(parent, "Cab_Speedometer", new Vector3(-0.60f, 2.11f, 7.78f), new Vector3(0.61f, 2.75f, CabFrontInner));

        // Rear porch: deck, wings, steps, rails, posts and the hood with the ladder hatch.
        AddBox(parent, "Porch_Floor", new Vector3(-2.20f, 1.78f, -10.02f), new Vector3(2.20f, Floor, HullRear));
        AddBox(parent, "Porch_Under", new Vector3(-2.00f, 1.32f, -9.75f), new Vector3(2.00f, 1.78f, HullRear));
        AddBox(parent, "Porch_RearRail", new Vector3(-2.15f, Floor, -9.88f), new Vector3(2.15f, 3.08f, -9.75f));
        AddBox(parent, "Porch_BufferBeam", new Vector3(-2.38f, 1.30f, -10.45f), new Vector3(2.38f, 1.88f, -10.02f));
        AddBox(parent, "Porch_Coupler", new Vector3(-0.43f, 1.57f, -11.00f), new Vector3(0.43f, 1.89f, -9.53f));
        // Hood values are the hand-tuned ones from before the first rebuild (frozen 2026-11-07): do not re-derive.
        AddBox(parent, "Porch_Hood", new Vector3(-1.660f, 5.600f, -10.025f), new Vector3(1.660f, 5.910f, -8.875f));
        AddBox(parent, "Porch_Hood_LeftOfHatch", new Vector3(-1.645f, 5.600f, -9.010f), new Vector3(0.465f, 5.910f, -7.650f));
        // Sloped hood sides, boxes rotated about Z.
        AddTiltedBox(parent, "Porch_Hood_RightSide", new Vector3(1.732f, 4.940f, -8.695f), 280.2f, new Vector3(1.150f, 0.200f, 2.730f));
        AddTiltedBox(parent, "Porch_Hood_LeftSide", new Vector3(-1.732f, 4.940f, -8.695f), 79.8f, new Vector3(1.150f, 0.200f, 2.730f));
        foreach (float side in new[] { 1f, -1f })
        {
            string s = side > 0f ? "R" : "L";
            AddBoxX(parent, $"Porch_Wing_{s}", side, 2.20f, 3.13f, 1.78f, Floor, -8.75f, -7.35f);
            AddBoxX(parent, $"Porch_Step_{s}", side, 2.20f, 2.85f, 0.85f, 1.00f, -9.95f, -8.70f);
            AddBoxX(parent, $"Porch_WingRail_{s}", side, 3.03f, 3.15f, Floor, 3.08f, -8.75f, -7.35f);
            AddBoxX(parent, $"Porch_WingBackRail_{s}", side, 2.20f, 3.15f, Floor, 3.08f, -8.78f, -8.65f);
            AddBoxX(parent, $"Porch_HoodPost_{s}", side, 1.65f, 1.95f, Floor, 5.60f, -9.98f, -9.72f);
        }
    }

    // The old ~48 m consist is mapped proportionally onto the ~20 m loco; point sources are placed by hand.
    private static readonly Dictionary<string, Vector3> AudioSpots = new()
    {
        ["EngineInside"] = new Vector3(0f, 3.0f, -1.0f),
        ["EngineOutside"] = new Vector3(0f, 1.2f, 0f),
        ["BoilerSFXForVoice"] = new Vector3(-0.75f, 3.6f, 2.0f),
        ["Furnace"] = new Vector3(-0.75f, 3.4f, 1.6f),
        ["LeverLeak"] = new Vector3(1.48f, 3.30f, 7.50f),
        ["LeverCreak"] = new Vector3(1.40f, 3.50f, 7.40f),
        ["LeverClick"] = new Vector3(1.45f, 3.40f, 7.45f),
        ["RailJointExt"] = new Vector3(0f, 0.1f, -9.5f),
        // Bogies, undercarriage and hull voices are placed by TidyAudio (LocomotiveRigBuilder.Audio.cs).
        ["ReliefValve"] = new Vector3(-0.4f, 5.6f, 1.8f),
        ["Whistle"] = new Vector3(1.2f, 6.6f, 5.6f),
        ["StarvedWhistle"] = new Vector3(1.0f, 6.4f, 6.0f),
        ["Fire"] = new Vector3(-0.75f, 3.5f, 1.4f),
        ["Trash"] = new Vector3(-0.75f, 3.5f, 1.4f),
    };

    private static void BuildAudio(Transform rig, GameObject donor, Dictionary<Object, Object> map)
    {
        Transform audio = NewChild(rig, "Audio");
        Transform donorRoot = donor.transform;

        // Clone everything; PruneUnusedAudio drops unreferenced sources after the remap.
        var sources = new List<(Transform clone, Transform original)>();
        foreach (string path in new[] { "Locomotive/Audio/2d", "Locomotive/Audio/3d", "Flatcar/3d_Sounds", "Cargo/3d_Sounds" })
        {
            Transform original = donorRoot.Find(path);
            Transform clone = CloneInto(original, audio, map);
            clone.name = path.Replace("/Audio", "").Replace("/", "_");
            sources.AddRange(clone.Cast<Transform>().Zip(original.Cast<Transform>(), (c, o) => (c, o)));
        }
        foreach (string path in new[] { "Locomotive/Furnace/Cube (1)/Fire", "Locomotive/Furnace/Cube (1)/Trash" })
        {
            Transform original = donorRoot.Find(path);
            sources.Add((CloneInto(original, audio.Find("Locomotive_3d"), map), original));
        }

        // Old consist bounds come from the sources themselves, independent of car order and spacing.
        Vector3[] oldLocals = sources.Select(s => donorRoot.InverseTransformPoint(s.original.position)).ToArray();
        var oldBounds = new Bounds(oldLocals[0], Vector3.zero);
        foreach (Vector3 p in oldLocals) oldBounds.Encapsulate(p);

        for (int i = 0; i < sources.Count; i++)
        {
            (Transform clone, Transform original) = sources[i];
            clone.localRotation = Quaternion.identity;
            if (original.parent.name == "2d") { clone.localPosition = new Vector3(0f, 3f, 0f); continue; }

            clone.position = AudioSpots.TryGetValue(original.name, out Vector3 spot)
                ? spot
                : MapOldTrainPoint(oldLocals[i], oldBounds);
        }
    }

    // Proportional mapping of the old consist onto the new loco for scattered sources.
    private static Vector3 MapOldTrainPoint(Vector3 oldLocal, Bounds oldTrain)
    {
        float x = Mathf.Clamp(oldLocal.x * 0.5f, -2.6f, 2.6f);
        float y = Mathf.InverseLerp(oldTrain.min.y, oldTrain.max.y, oldLocal.y) * 6.6f;
        float z = Mathf.Lerp(-10.5f, 9.0f, Mathf.InverseLerp(oldTrain.min.z, oldTrain.max.z, oldLocal.z));
        return new Vector3(x, y, z);
    }

    private static void BuildFurnace(GameObject root, Transform rig, GameObject donor, Dictionary<Object, Object> map)
    {
        Transform donorFurnace = donor.transform.Find("Locomotive/Furnace/Cube (1)");
        Transform mount = Require(root, MawGrilleMountPath);

        // Maw glow fades with pressure, on the glowing plane behind the grille.
        Transform glow = Require(root, MawGlowPath);
        EditorUtility.CopySerialized(donorFurnace.GetComponent<FurnaceGlowController>(),
            glow.gameObject.AddComponent<FurnaceGlowController>());

        // Thin interact trigger at the mouth (on the grille for outlining) plus a swallow trigger inside; neither is solid.
        AddBoxOnHost(mount.gameObject, new Vector3(MawLeft, MawBottom, FurnaceFace - 0.09f), new Vector3(MawRight, MawTop + 0.05f, 1.05f), trigger: true);
        GameObject swallow = NewChild(mount, GeneratedPrefix + "FurnaceSwallow").gameObject;
        BoxCollider swallowBox = AddBoxOnHost(swallow, new Vector3(MawLeft + 0.05f, MawBottom + 0.02f, 1.0f), new Vector3(MawRight - 0.05f, MawTop - 0.03f, MawBack - 0.02f), trigger: true);
        map[donorFurnace.Find("Collider").GetComponent<Collider>()] = swallowBox;

        FurnaceInteractable furnace = mount.gameObject.AddComponent<FurnaceInteractable>();
        EditorUtility.CopySerialized(donorFurnace.GetComponent<FurnaceInteractable>(), furnace);

        // Fire and smoke blow out of the maw into Belly (-Z), like the old furnace.
        Transform fx = NewChild(rig, "FurnaceFX");
        fx.SetPositionAndRotation(new Vector3(-0.75f, 3.7f, 0.9f), Quaternion.Euler(0f, 180f, 0f));
        foreach (string name in new[] { "FireParticles", "SmokeParticles" })
        {
            Transform clone = CloneInto(donor.transform.Find("Locomotive/" + name), fx, map);
            clone.localPosition = Vector3.zero;
            clone.localRotation = Quaternion.identity;
        }
    }

    [MenuItem("IRON MAW/Train/Rebuild Chimney Smoke")]
    public static void BuildChimneySmokeOnly()
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            Transform old = Require(root, ChimneyPath).Find(GeneratedPrefix + "ChimneySmoke");
            if (old != null) Object.DestroyImmediate(old.gameObject);

            BuildChimneySmoke(root);
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
        Debug.Log($"[LocomotiveRigBuilder] Rebuilt chimney smoke on {PrefabPath}");
    }

    private const string ChimneyPath = ModelRoot + "/Exterior_Group/Exterior_Chimney";
    private const string ChimneySmokeMaterialPath = "Assets/_AlexAvgurenok/Materials&Textures/_Particles/ParticlesSmoke/Mat_ChimneySmoke.mat";
    private const string SmokeMaterialDonorPath = "Assets/_AlexAvgurenok/Materials&Textures/_Particles/ParticlesSmoke/Mat_ParticlesSmoke.mat";
    private static readonly Vector3 ChimneyMouth = new(0f, 6.70f, 2.62f); // just inside the top of Exterior_Chimney, root space

    /// <summary>
    /// Smoke column out of the chimney. Lives inside the model so it sways with Body_Pivot; simulates in
    /// world space so the plume trails behind. ChimneySmoke scales it by throttle and pressure at runtime.
    /// </summary>
    private static void BuildChimneySmoke(GameObject root)
    {
        Transform chimney = Require(root, ChimneyPath);
        Transform emitter = NewChild(chimney, GeneratedPrefix + "ChimneySmoke");
        emitter.gameObject.layer = chimney.gameObject.layer;
        emitter.position = root.transform.TransformPoint(ChimneyMouth);
        emitter.rotation = root.transform.rotation * Quaternion.Euler(-90f, 0f, 0f); // +Z up

        ParticleSystem ps = emitter.gameObject.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        ParticleSystem.MainModule main = ps.main;
        main.duration = 5f;
        main.loop = true;
        main.prewarm = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(5f, 7.5f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(5f, 8f);
        main.startSize = new ParticleSystem.MinMaxCurve(1.4f, 2.3f);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.7f, 0.68f, 0.66f), new Color(0.85f, 0.84f, 0.82f));
        main.gravityModifier = -0.04f; // hot smoke keeps rising after the jet dies down
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;
        main.maxParticles = 900;
        main.playOnAwake = true;
        main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;

        ParticleSystem.EmissionModule emission = ps.emission;
        emission.rateOverTime = 60f; // ChimneySmoke owns the multiplier

        ParticleSystem.ShapeModule shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 18f;
        shape.radius = 0.3f;
        shape.radiusThickness = 1f;

        // The jet loses speed fast and the puff hangs and spreads.
        ParticleSystem.LimitVelocityOverLifetimeModule limit = ps.limitVelocityOverLifetime;
        limit.enabled = true;
        limit.limit = 1.2f;
        limit.dampen = 0.08f;

        ParticleSystem.NoiseModule noise = ps.noise;
        noise.enabled = true;
        noise.strength = new ParticleSystem.MinMaxCurve(1.1f, new AnimationCurve(new Keyframe(0f, 0.15f), new Keyframe(1f, 1f)));
        noise.frequency = 0.25f;
        noise.scrollSpeed = 0.15f;
        noise.damping = true;
        noise.quality = ParticleSystemNoiseQuality.Low;

        ParticleSystem.SizeOverLifetimeModule size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
            new Keyframe(0f, 0.8f), new Keyframe(0.2f, 1.5f), new Keyframe(1f, 3.8f)));

        ParticleSystem.RotationOverLifetimeModule rotation = ps.rotationOverLifetime;
        rotation.enabled = true;
        rotation.z = new ParticleSystem.MinMaxCurve(-0.5f, 0.5f);

        // Sooty at the mouth, ashen gray as it thins out.
        var fade = new Gradient();
        fade.SetKeys(
            new[] { new GradientColorKey(new Color(0.6f, 0.58f, 0.56f), 0f), new GradientColorKey(new Color(0.85f, 0.85f, 0.85f), 0.5f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.95f, 0.02f), new GradientAlphaKey(0.6f, 0.45f), new GradientAlphaKey(0f, 1f) });
        ParticleSystem.ColorOverLifetimeModule color = ps.colorOverLifetime;
        color.enabled = true;
        color.color = fade;

        ParticleSystemRenderer psr = emitter.GetComponent<ParticleSystemRenderer>();
        psr.renderMode = ParticleSystemRenderMode.Billboard;
        psr.sharedMaterial = ChimneySmokeMaterial();
        psr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        psr.receiveShadows = false;
        psr.sortMode = ParticleSystemSortMode.OldestInFront;
        psr.maxParticleSize = 4f; // a puff right in front of the camera may cover the screen

        SetFields(emitter.gameObject.AddComponent<ChimneySmoke>(),
            ("_pressure", root.GetComponent<TrainPressureSystem>()),
            ("_runningGear", root.GetComponent<LocomotiveRunningGear>()));
    }

    /// <summary>Own copy of the furnace smoke material: fades only right at the camera (roof hatch is 2 m away).</summary>
    private static Material ChimneySmokeMaterial()
    {
        var material = AssetDatabase.LoadAssetAtPath<Material>(ChimneySmokeMaterialPath);
        if (material == null)
        {
            material = new Material(AssetDatabase.LoadAssetAtPath<Material>(SmokeMaterialDonorPath));
            AssetDatabase.CreateAsset(material, ChimneySmokeMaterialPath);
        }

        // Short fade: only a puff right in the face goes clear, the column at the mouth stays visible.
        material.SetFloat("_CameraFadeNear", 0.5f);
        material.SetFloat("_CameraFadeFar", 2f);
        EditorUtility.SetDirty(material);
        return material;
    }

    private static void BuildLever(GameObject root, GameObject donor, Dictionary<Object, Object> map)
    {
        Transform donorPivot = donor.transform.Find("Locomotive/ThrottleLeverPivot");
        Transform handle = Require(root, LeverHandlePath);
        map[donorPivot] = handle;

        // Grab trigger is a child of the handle so it moves with it; sized from handle-local bounds.
        GameObject grab = NewChild(handle, GeneratedPrefix + "LeverGrab").gameObject;
        Bounds meshBounds = handle.GetComponent<MeshFilter>().sharedMesh.bounds;
        BoxCollider grabBox = grab.AddComponent<BoxCollider>();
        grabBox.isTrigger = true;
        grabBox.center = meshBounds.center;
        grabBox.size = meshBounds.size + Vector3.one * 0.002f; // +20 cm in model units (x100)

        ThrottleLever lever = handle.gameObject.AddComponent<ThrottleLever>();
        EditorUtility.CopySerialized(donorPivot.GetComponentInChildren<ThrottleLever>(), lever);

        // Handle pivots at its hinge; axis is horizontal across the handle. Up = MAX, middle = MEDIUM (rest), below it SLOW, down = STOP.
        Vector3 arm = handle.GetComponent<Renderer>().bounds.center - handle.position;
        arm.y = 0f;
        Vector3 liftAxisWorld = Vector3.Cross(arm.normalized, Vector3.up); // positive angle around it lifts the handle
        Vector3 pivotAxis = handle.InverseTransformDirection(-liftAxisWorld).normalized; // ThrottleLever rotates by -throttle

        SetFields(lever,
            ("_leverPivot", (Object)handle),
            ("_pivotAxis", pivotAxis),
            ("_outlineRenderers", (Object[])handle.GetComponents<MeshRenderer>()));
    }

    private static void BuildHorn(GameObject root, Transform rig, GameObject donor, Dictionary<Object, Object> map)
    {
        Transform donorHorn = donor.transform.Find("Locomotive/TrainWhistle");
        Transform cord = Require(root, HornCordPath);
        map[donorHorn.Find("Mesh")] = cord;

        GameObject pull = NewChild(rig, "HornPull").gameObject;
        AddBoxOnHost(pull, new Vector3(1.29f, 3.55f, 5.51f), new Vector3(1.79f, 4.95f, 5.91f), trigger: true);
        TrainHornInteractable horn = pull.AddComponent<TrainHornInteractable>();
        EditorUtility.CopySerialized(donorHorn.GetComponent<TrainHornInteractable>(), horn);
        SetFields(horn, ("_outlineRenderers", (Object[])cord.GetComponentsInChildren<MeshRenderer>()));
    }

    private static void BuildRoofLadder(GameObject root, Transform rig, GameObject donor)
    {
        // Ladder on the rear wall above the porch, through the hood hatch to the roof. Root at the player's feet, forward into the wall.
        Transform ladder = NewChild(rig, "RoofLadder");
        ladder.localPosition = new Vector3(1.05f, Floor, -8.10f);

        BoxCollider trigger = AddBoxOnHost(ladder.gameObject, new Vector3(0.70f, Floor + 0.05f, -8.05f), new Vector3(1.40f, 5.95f, -7.75f), trigger: true);

        LadderClimb climb = ladder.gameObject.AddComponent<LadderClimb>();
        EditorUtility.CopySerialized(donor.transform.Find("Locomotive/MicroLadder (1)/LadderClimb").GetComponent<LadderClimb>(), climb);
        SetFields(climb,
            ("_totalHeight", 3.85f),    // top rung at hood level (5.91)
            ("_rungCount", 8),
            ("_exitVerticalOffset", 0.08f),
            ("_exitHorizontalOffset", 0.70f), // step off onto the roof above Belly
            ("_interactTrigger", (Object)trigger),
            ("_outlineRenderers", (Object[])Require(root, RoofLadderMeshPath).GetComponentsInChildren<MeshRenderer>()));
    }

    private const string CrewCageName = "CrewCage";
    internal const float NoseZ = 9.05f;     // front edge of Pilot
    internal const float TailZ = -11.0f;    // rear edge of Porch_Coupler
    // Cage walls hug what a rider can stand on (snapshot of the prefab, root-local); every gap is < 0.6 m (CC diameter).
    private const float WallBottom = -2.0f;     // below the undercarriage: nothing slips under a wall
    private const float WallTop = 8.0f;         // roof 6.0 + jump 1.1 + margin; tunnel vestibule is 8.1
    private const float WallThickness = 0.2f;
    private const float HullWallInner = 2.70f;  // shroud is 2.58
    private const float PorchWallInner = 3.30f; // porch wing rails are 3.15
    private const float DoorWallInner = 3.37f;  // door step reaches 3.25 (z -7.25..-5.15)
    private const float RoofRailInner = 1.45f;  // roof ridge is x +-1.0, ladder exit lands at x 1.05
    private const float RoofRailBottom = 4.9f;  // sunk into the High shoulder, so the rail has no crack under it
    private const float RoofFrontZ = 8.6f;      // roof collider ends at 8.55
    private const float RearInnerZ = -10.6f;    // buffer beam ends at -10.45
    private const float CouplerInnerZ = -11.05f; // coupler tail is -11.0
    private const float FrontInnerZ = 9.6f;     // nose visual ends at 9.515

    [MenuItem("IRON MAW/Train/Rebuild Crew Cage & Stations")]
    public static void BuildCrewCageAndStationsOnly()
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            Transform rig = Require(root, RigName);
            Transform old = rig.Find(CrewCageName);
            if (old != null) Object.DestroyImmediate(old.gameObject);

            BuildCrewCageAndStations(root, rig);
            SetLayerRecursive(rig.Find(CrewCageName).gameObject, LayerMask.NameToLayer("Ignore Raycast"));
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
        AssetDatabase.SaveAssets();
        Debug.Log("[LocomotiveRigBuilder] Rebuilt crew cage & StationDirector.");
    }

    /// <summary>
    /// Crew cage for station dwell (TrainCrewCage) plus StationDirector on the root. The roof stays walkable. Walls hug
    /// the walkable edges: roof rails (the shoulders are steeper than the CC slope limit), the door-step pocket with end
    /// caps, porch side walls, rear and front plates, and a hull-hugging wall below the shoulders. Muster points are on
    /// the porch (one per player), Belly and cab. Also conforms the boarding zone volumes.
    /// </summary>
    private static void BuildCrewCageAndStations(GameObject root, Transform rig)
    {
        ConformBoardingZone(rig);

        Transform cage = NewChild(rig, CrewCageName);
        Transform walls = NewChild(cage, "Walls");
        var colliders = new List<Collider>();
        void Wall(string name, float x0, float x1, float z0, float z1, float y0 = WallBottom, float y1 = WallTop)
            => colliders.Add(AddBox(walls, name, new Vector3(Mathf.Min(x0, x1), y0, z0), new Vector3(Mathf.Max(x0, x1), y1, z1)));

        const float t = WallThickness;
        const float porchFrontZ = -7.3f;      // wing ends at -7.35
        const float rearZ = RearInnerZ - t;
        foreach ((string n, float s) in new[] { ("R", 1f), ("L", -1f) })
        {
            Wall($"Porch_{n}", s * PorchWallInner, s * (PorchWallInner + t), rearZ, porchFrontZ);
            Wall($"RoofRail_{n}", s * RoofRailInner, s * (RoofRailInner + t), HullRear, RoofFrontZ + t, RoofRailBottom);
            Wall($"RearCouplerSide_{n}", s * 0.5f, s * (0.5f + t), CouplerInnerZ - t, RearInnerZ);
            Wall($"RearBeam_{n}", s * 0.5f, s * (PorchWallInner + t), rearZ, RearInnerZ);
        }
        Wall("RearCoupler", -0.5f, 0.5f, CouplerInnerZ - t, CouplerInnerZ);
        Wall("RoofFront", -(RoofRailInner + t), RoofRailInner + t, RoofFrontZ, RoofFrontZ + t, RoofRailBottom);
        Wall("Front", -(PorchWallInner + t), PorchWallInner + t, FrontInnerZ, FrontInnerZ + t);

        // Right: the porch wall hands over to the hull wall through a cap across the wing end.
        Wall("Cap_R", HullWallInner, PorchWallInner + t, porchFrontZ, porchFrontZ + t);
        Wall("Hull_R", HullWallInner, HullWallInner + t, porchFrontZ + t, FrontInnerZ + t);

        // Left: the door step (z -7.25..-5.15) gets a pocket with two end caps, the hull wall resumes after it.
        const float doorZ0 = -7.45f, doorZ1 = -4.95f;
        Wall("DoorPocket_L", -DoorWallInner, -(DoorWallInner + t), doorZ0, doorZ1);
        Wall("DoorCapRear_L", -HullWallInner, -(DoorWallInner + t), doorZ0, doorZ0 + t);
        Wall("DoorCapFront_L", -HullWallInner, -(DoorWallInner + t), doorZ1 - t, doorZ1);
        Wall("Hull_L", -HullWallInner, -(HullWallInner + t), doorZ1, FrontInnerZ + t);

        // Feet on the floor (2.08): porch between rear rail (-9.75) and wall (-7.7), Belly, cab.
        var musterSpots = new (string Name, Vector3 Feet)[]
        {
            ("Porch_C", new Vector3(0f, Floor + 0.02f, -8.7f)),
            ("Porch_L", new Vector3(-1.3f, Floor + 0.02f, -8.7f)),
            ("Porch_R", new Vector3(1.3f, Floor + 0.02f, -8.7f)),
            ("Belly_Rear", new Vector3(0f, Floor + 0.02f, -5.5f)),
            ("Belly_L", new Vector3(-1.0f, Floor + 0.02f, -3.0f)),
            ("Belly_R", new Vector3(1.0f, Floor + 0.02f, -3.0f)),
            ("Belly_Front", new Vector3(0f, Floor + 0.02f, -1.0f)),
            ("Cab", new Vector3(0.9f, Floor + 0.02f, 5.2f)),
        };
        Transform musterRoot = NewChild(cage, "MusterPoints");
        var points = new List<Transform>();
        foreach (var spot in musterSpots)
        {
            Transform p = NewChild(musterRoot, spot.Name);
            p.localPosition = spot.Feet;
            points.Add(p);
        }

        TrainAuthority train = root.GetComponent<TrainAuthority>();
        TrainCrewCage crewCage = cage.gameObject.AddComponent<TrainCrewCage>();
        var cageMin = new Vector3(-(PorchWallInner + t), WallBottom, RearInnerZ - t);
        var cageMax = new Vector3(PorchWallInner + t, WallTop, FrontInnerZ + t);
        crewCage.EditorSetup(train, colliders.ToArray(), cageMin, cageMax, points.ToArray(), porchPoints: 3);

        ChunkScatterAnchor.Attach(root.gameObject, LocomotiveScatterAnchorRadius); // forest colliders for items dropped off the train
        // Stations, economy and monster directors live on RunSystems.prefab (IRON MAW/Run/Rebuild Run Systems).
    }

    // The hull's outer skin curves inward near the roof shoulder, so one box up to the ceiling would
    // poke outside; each room is a wide box up to LightSplit plus a narrow one above it.
    // Box margin 8 cm (AgentScripts/AuditLightBoxes.cs): the side walls bulge to x 2.07 / 1.87 at the roof shoulder,
    // so 5 cm left stuck sheets 1-2 cm outside the box (black). Faces sink <= 8 cm into the hull shell.
    private const float LightSplit = 4.70f;
    private const float LowHalfWidth = 2.00f;
    private const float HighHalfWidth = 1.81f;
    private const float LightBoxMargin = 0.08f;
    // Sun fades back in over this past the box; hull walls are >= 0.4 m, so the outer skin stays sunlit.
    private const float SunShelterFade = 0.15f;
    // The cab rear wall face is ~3.21, not CabRearInner: sheets and labels stuck to it fell 1 cm outside the box (black).
    private const float CabLightRear = CabRearInner - 0.15f;
    private const string InteriorRenderingLayer = "TrainInterior";

    // Small moving parts skip shadows: interior lamps don't draw them and they'd only add flashlight draw calls.
    private static readonly string[] NoShadowPaths =
    {
        OdometerMountPath + "/Interior_Odometer_Drum_x1",
        OdometerMountPath + "/Interior_Odometer_Drum_x10",
        OdometerMountPath + "/Interior_Odometer_Drum_x100",
        OdometerMountPath + "/Interior_Odometer_Drum_x1000",
        OdometerMountPath + "/Interior_Odometer_Drum_x10000",
        OdometerMountPath + "/Interior_Odometer_Drum_x100000",
        SpeedometerPath + "/Interior_Speedometer_Needle",
        ThermometerPath + "/Interior_Thermometer_Needle",
        HornCordPath,
    };

    /// <summary>Rebuilds only the interior lighting.</summary>
    [MenuItem("IRON MAW/Train/Rebuild Interior Lighting")]
    public static void BuildInteriorLightingOnly()
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            Transform rig = Require(root, RigName);
            Transform old = rig.Find("InteriorLighting");
            if (old != null) Object.DestroyImmediate(old.gameObject);

            BuildInteriorLighting(root, rig);
            SetLayerRecursive(rig.Find("InteriorLighting").gameObject, LayerMask.NameToLayer("Train"));
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
        Debug.Log($"[LocomotiveRigBuilder] Rebuilt interior lighting on {PrefabPath}");
    }

    /// <summary>
    /// Interior lamps are shadowless and confined to InteriorLightVolumes boxes. One lamp per room nearest
    /// its center keeps a shadow, cast only by objects with the TrainInterior bit (guests in the cabin).
    /// </summary>
    private static void BuildInteriorLighting(GameObject root, Transform rig)
    {
        Transform host = NewChild(rig, "InteriorLighting");
        var volumes = host.gameObject.AddComponent<InteriorLightVolumes>();

        // Belly = boxes 0, 1; passage = 2, 5; cab = 3, 4. Both rooms light the shared passage.
        (string name, Vector3 min, Vector3 max)[] boxes =
        {
            ("BellyLow", new Vector3(-LowHalfWidth, Floor, RearWallInner), new Vector3(LowHalfWidth, LightSplit, FurnaceFace)),
            ("BellyHigh", new Vector3(-HighHalfWidth, LightSplit, RearWallInner), new Vector3(HighHalfWidth, Ceiling, FurnaceFace)),
            ("Passage", new Vector3(PassageLeft, Floor, FurnaceFace), new Vector3(InnerWall, PassageTop, CabRearInner)),
            ("CabLow", new Vector3(-LowHalfWidth, Floor, CabLightRear), new Vector3(LowHalfWidth, LightSplit, CabFrontInner)),
            ("CabHigh", new Vector3(-HighHalfWidth, LightSplit, CabLightRear), new Vector3(HighHalfWidth, Ceiling, CabFrontInner)),
            // The nook before the passage is open up to the roof, above the passage lintel (PassageTop).
            ("PassageNookHigh", new Vector3(PassageLeft, PassageTop, FurnaceFace), new Vector3(HighHalfWidth, Ceiling, PassageStart)),
        };
        const int bellyMask = 0b100111, cabMask = 0b111100;
        const float bellyCenter = (RearWallInner + FurnaceFace) * 0.5f, cabCenter = (CabRearInner + CabFrontInner) * 0.5f;

        uint layer = RenderingLayerMask.GetMask(InteriorRenderingLayer);
        if (layer == 0)
            throw new System.InvalidOperationException($"[LocomotiveRigBuilder] Rendering Layer '{InteriorRenderingLayer}' is missing (Project Settings → Tags and Layers).");

        Light[] lamps = Require(root, InteriorPath).GetComponentsInChildren<Light>(true);
        Light ShadowLamp(bool belly, float center) => lamps
            .Where(l => root.transform.InverseTransformPoint(l.transform.position).z < FurnaceFace == belly)
            .OrderBy(l => Mathf.Abs(root.transform.InverseTransformPoint(l.transform.position).z - center))
            .FirstOrDefault();
        Light bellyShadow = ShadowLamp(true, bellyCenter), cabShadow = ShadowLamp(false, cabCenter);

        var so = new SerializedObject(volumes);
        SerializedProperty volumesProp = so.FindProperty("_volumes");
        volumesProp.arraySize = boxes.Length;
        for (int i = 0; i < boxes.Length; i++)
        {
            SerializedProperty v = volumesProp.GetArrayElementAtIndex(i);
            v.FindPropertyRelative("Name").stringValue = boxes[i].name;
            v.FindPropertyRelative("Center").vector3Value = (boxes[i].min + boxes[i].max) * 0.5f;
            v.FindPropertyRelative("Size").vector3Value = boxes[i].max - boxes[i].min;
        }

        SerializedProperty lightsProp = so.FindProperty("_lights");
        lightsProp.arraySize = lamps.Length;
        for (int i = 0; i < lamps.Length; i++)
        {
            Light lamp = lamps[i];
            bool inBelly = root.transform.InverseTransformPoint(lamp.transform.position).z < FurnaceFace;
            bool castsShadow = lamp == bellyShadow || lamp == cabShadow;

            SerializedProperty l = lightsProp.GetArrayElementAtIndex(i);
            l.FindPropertyRelative("Light").objectReferenceValue = lamp;
            l.FindPropertyRelative("VolumeMask").intValue = inBelly ? bellyMask : cabMask;

            lamp.shadows = castsShadow ? LightShadows.Hard : LightShadows.None;
            var data = GetOrAdd<UnityEngine.Rendering.Universal.UniversalAdditionalLightData>(lamp.gameObject);
            data.renderingLayers = layer;        // exterior URP shaders (Default bit) don't see the lamp
            data.shadowRenderingLayers = layer;  // only cabin guests cast its shadow
            data.customShadowLayers = castsShadow;
            EditorUtility.SetDirty(lamp);
            EditorUtility.SetDirty(data);

            var flicker = GetOrAdd<TrainInteriorLampPressureFlicker>(lamp.gameObject);
            var flickerSo = new SerializedObject(flicker);
            flickerSo.FindProperty("_pressure").objectReferenceValue = root.GetComponent<TrainPressureSystem>();
            flickerSo.ApplyModifiedPropertiesWithoutUndo();
        }

        so.FindProperty("_casterLayer").FindPropertyRelative("m_Bits").uintValue = layer;
        so.FindProperty("_margin").floatValue = LightBoxMargin;
        so.FindProperty("_ownRoot").objectReferenceValue = root.transform;
        so.ApplyModifiedPropertiesWithoutUndo();

        // Same rooms shelter everything inside from the shadowless sun/moon (see SunShelter).
        var shelter = host.gameObject.AddComponent<SunShelter>();
        var shelterSo = new SerializedObject(shelter);
        SerializedProperty boxesProp = shelterSo.FindProperty("_boxes");
        // Plus the furnace maw recess behind the Belly front wall: lamps stay out of it, the sun too.
        (string name, Vector3 min, Vector3 max)[] shelterBoxes = boxes
            .Append(("MawRecess", new Vector3(MawLeft, MawBottom, FurnaceFace), new Vector3(MawRight, MawTop, MawBack)))
            .ToArray();
        boxesProp.arraySize = shelterBoxes.Length;
        for (int i = 0; i < shelterBoxes.Length; i++)
        {
            SerializedProperty b = boxesProp.GetArrayElementAtIndex(i);
            b.FindPropertyRelative("Name").stringValue = shelterBoxes[i].name;
            b.FindPropertyRelative("Center").vector3Value = (shelterBoxes[i].min + shelterBoxes[i].max) * 0.5f;
            b.FindPropertyRelative("Size").vector3Value = shelterBoxes[i].max - shelterBoxes[i].min;
        }
        shelterSo.FindProperty("_margin").floatValue = LightBoxMargin;
        shelterSo.FindProperty("_fade").floatValue = SunShelterFade;
        shelterSo.ApplyModifiedPropertiesWithoutUndo();

        BuildHeadlampFogCabinCut(root, host);

        foreach (string path in NoShadowPaths)
            Require(root, path).GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        foreach (ParticleSystemRenderer particles in rig.GetComponentsInChildren<ParticleSystemRenderer>(true))
            particles.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    private const string HeadlampLightPath = ModelRoot + "/Exterior_Group/Exterior_Headlamp_Lens/Spot Light";
    // Belly part of the headlamp fog cut ends this far before the side door, so players at the exits see the beam.
    private const float HeadlampCutBellyRear = SideDoorFront + 0.8f;
    // One box over the whole interior up to the wall/ceiling colliders (the camera can't enter them, so no
    // flicker at walls, roof corners or the passage). Outside clearance: side walls' outer face is >= 2.30,
    // the lowest roof surface over |x| <= 1.95 is 5.06, so a camera standing on the roof sits above ~5.9.
    private const float HeadlampCutHalfWidth = 1.95f;          // < InnerWall
    private const float HeadlampCutTop = Ceiling + 0.3f;       // 5.48
    private const float HeadlampCutBottom = Floor - 0.3f;
    private const float HeadlampCutFront = CabFrontInner + 0.3f; // hull front 8.55

    /// <summary>
    /// The headlamp's fog glow is off while the camera is in the cabin (the haze blinds the cab windows).
    /// One box from the cab front wall back into Belly, cut short of the side and rear doors.
    /// </summary>
    private static void BuildHeadlampFogCabinCut(GameObject root, Transform host)
    {
        var headlamp = Require(root, HeadlampLightPath).GetComponent<FogLightResponse>();
        if (headlamp == null)
            throw new System.InvalidOperationException($"[LocomotiveRigBuilder] no FogLightResponse on {HeadlampLightPath}");

        var cut = host.gameObject.AddComponent<HeadlampFogCabinCut>();
        var so = new SerializedObject(cut);
        so.FindProperty("_headlamp").objectReferenceValue = headlamp;
        SerializedProperty boxesProp = so.FindProperty("_boxes");
        var min = new Vector3(-HeadlampCutHalfWidth, HeadlampCutBottom, HeadlampCutBellyRear);
        var max = new Vector3(HeadlampCutHalfWidth, HeadlampCutTop, HeadlampCutFront);
        boxesProp.arraySize = 1;
        SerializedProperty b = boxesProp.GetArrayElementAtIndex(0);
        b.FindPropertyRelative("Name").stringValue = "Interior";
        b.FindPropertyRelative("Center").vector3Value = (min + max) * 0.5f;
        b.FindPropertyRelative("Size").vector3Value = max - min;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    /// <summary>
    /// Rebuilds only the cab instruments (colliders, audio, etc. are untouched).
    /// </summary>
    [MenuItem("IRON MAW/Train/Rebuild Cab Instruments")]
    public static void BuildInstrumentsOnly()
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true).ToArray())
            {
                if (t == null) continue;
                if (t.name.StartsWith(GeneratedPrefix + "TimerDisplay")) { Object.DestroyImmediate(t.gameObject); continue; }
                StripInstruments(t);
            }

            BuildInstruments(root);
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
        Debug.Log($"[LocomotiveRigBuilder] Rebuilt cab instruments on {PrefabPath}");
    }

    private static void StripInstruments(Transform t)
    {
        DestroyAll<Tachometer>(t);
        DestroyAll<PressureGauge>(t);
        DestroyAll<Odometer>(t);
        DestroyAll<PersecutorRangeDisplay>(t);
        DestroyAll<StationDistancePanel>(t);
    }

    private static void BuildInstruments(GameObject root)
    {
        BuildNeedleGauge<Tachometer>(root, SpeedometerPath + "/Interior_Speedometer_Needle", SpeedometerPath + "/Interior_Speedometer_Housing");
        BuildNeedleGauge<PressureGauge>(root, ThermometerPath + "/Interior_Thermometer_Needle", ThermometerPath + "/Interior_Thermometer_Housing");
        BuildOdometer(root);
        BuildTimer(root);
        BuildDistancePanel(root);
    }

    /// <summary>
    /// The needle rotates around the dial normal (thinnest housing axis); the sign puts the scale start (LOW) on the viewer's left.
    /// </summary>
    private static void BuildNeedleGauge<T>(GameObject root, string needlePath, string housingPath) where T : Component
    {
        Transform needle = Require(root, needlePath);
        Transform housing = Require(root, housingPath);
        Bounds needleMesh = needle.GetComponent<MeshFilter>().sharedMesh.bounds;
        Bounds housingMesh = housing.GetComponent<MeshFilter>().sharedMesh.bounds;

        Vector3 thin = housingMesh.size.x <= housingMesh.size.y && housingMesh.size.x <= housingMesh.size.z ? Vector3.right
            : housingMesh.size.y <= housingMesh.size.z ? Vector3.up : Vector3.forward;
        Vector3 normal = housing.TransformDirection(thin).normalized;

        // Point the normal toward the needle, i.e. toward the viewer.
        Vector3 toNeedle = needle.TransformPoint(needleMesh.center) - housing.TransformPoint(housingMesh.center);
        if (Vector3.Dot(normal, toNeedle) < 0f) normal = -normal;

        Vector3 axisLocal = needle.InverseTransformDirection(normal).normalized;
        Vector3 tipLocal = needleMesh.center; // mesh extends from pivot to tip
        Vector3 viewerRight = Vector3.Cross(root.transform.up, -normal);
        Vector3 tipAfter = needle.TransformDirection(Quaternion.AngleAxis(10f, axisLocal) * tipLocal);
        Vector3 tipBefore = needle.TransformDirection(tipLocal);
        float sign = Vector3.Dot(tipAfter - tipBefore, viewerRight) > 0f ? 1f : -1f;

        SetFields(needle.gameObject.AddComponent<T>(),
            ("_needle._localAxis", axisLocal),
            ("_needle._minAngle", -sign * NeedleSweep),
            ("_needle._maxAngle", sign * NeedleSweep));
    }

    private static void BuildOdometer(GameObject root)
    {
        Transform mount = Require(root, OdometerMountPath);
        var drums = new Object[6];
        int place = 1;
        for (int i = 0; i < drums.Length; i++, place *= 10)
            drums[i] = Require(root, $"{OdometerMountPath}/Interior_Odometer_Drum_x{place}");

        // Decagonal drum, 36 deg per digit; model pose shows 0 and a positive angle around mesh X brings the next digit up (verified via UV).
        SetFields(mount.gameObject.AddComponent<Odometer>(),
            ("_drums", drums),
            ("_localAxis", Vector3.right),
            ("_degreesPerDigit", 36f),
            ("_zeroAngle", 0f));
    }

    /// <summary>
    /// Persecutor range finder: an altar-style CRT face (PersecutorRangeDisplay) over Interior_Timer, following the
    /// measured screen outline so it fills the recess without gaps. The leg clock (TrainArrivalTimer) is on RunSystems.
    /// </summary>
    private static void BuildTimer(GameObject root)
    {
        Transform mount = Require(root, TimerMountPath);

        Transform rootT = root.transform;
        (Vector3 normal, List<Vector3> facePoints) = MeasureFlatFace(rootT, Require(root, TimerMeshPath), TimerScreenMaterial);

        // Screen basis in root space, matching the canvas's LookRotation(-normal, up).
        Vector3 right = Vector3.Cross(Vector3.up, -normal).normalized;
        Vector3 up = Vector3.Cross(-normal, right);
        List<Vector2> flat = facePoints.Select(p => new Vector2(Vector3.Dot(p, right), Vector3.Dot(p, up))).ToList();
        Vector2 min = new(flat.Min(p => p.x), flat.Min(p => p.y));
        Vector2 max = new(flat.Max(p => p.x), flat.Max(p => p.y));
        Vector2 mid = (min + max) * 0.5f;
        float depth = Vector3.Dot(facePoints[0], normal);
        Vector3 center = right * mid.x + up * mid.y + normal * depth;

        float metersPerPixel = (max.x - min.x) / TimerCanvasPixelsWide;
        Vector2 canvasSize = (max - min) / metersPerPixel;
        Vector2[] outline = ExpandConvex(ConvexHull(flat), TimerOutlineBleed)
            .Select(p => (p - mid) / metersPerPixel)
            .ToArray();

        var displayGo = new GameObject(GeneratedPrefix + "TimerDisplay");
        displayGo.layer = mount.gameObject.layer;
        Transform displayT = displayGo.transform;
        displayT.SetParent(mount, false);
        displayT.SetPositionAndRotation(
            rootT.TransformPoint(center + normal * TimerCanvasLift),
            rootT.rotation * Quaternion.LookRotation(-normal, Vector3.up)); // face is viewed from -forward
        displayT.localScale = Vector3.one * (metersPerPixel * rootT.lossyScale.x / mount.lossyScale.x);

        PersecutorRangeDisplay display = displayGo.AddComponent<PersecutorRangeDisplay>();
        SetFields(display,
            ("_font", (Object)(AssetDatabase.LoadAssetAtPath<PaperFontSO>(TimerFontPath)
                ?? throw new System.InvalidOperationException($"[LocomotiveRigBuilder] No paper font at {TimerFontPath}."))),
            ("_material", (Object)(AssetDatabase.LoadAssetAtPath<Material>(TimerCrtMaterialPath)
                ?? throw new System.InvalidOperationException($"[LocomotiveRigBuilder] No CRT material at {TimerCrtMaterialPath}; run the economy setup first."))),
            ("_outline", outline));
    }

    /// <summary>
    /// Largest flat face of materialName on host's mesh, in root space, grouped by normal and plane depth.
    /// </summary>
    private static (Vector3 normal, List<Vector3> points) MeasureFlatFace(Transform root, Transform host, string materialName)
    {
        Mesh mesh = host.GetComponent<MeshFilter>().sharedMesh;
        Material[] materials = host.GetComponent<MeshRenderer>().sharedMaterials;
        Matrix4x4 toRoot = root.worldToLocalMatrix * host.localToWorldMatrix;
        Vector3[] vertices = mesh.vertices;

        var groups = new Dictionary<(Vector3Int, int), (float area, Vector3 normalSum, List<Vector3> points)>();
        for (int s = 0; s < mesh.subMeshCount && s < materials.Length; s++)
        {
            if (materials[s] == null || materials[s].name != materialName) continue;
            int[] tris = mesh.GetTriangles(s);
            for (int i = 0; i < tris.Length; i += 3)
            {
                Vector3 a = toRoot.MultiplyPoint(vertices[tris[i]]);
                Vector3 b = toRoot.MultiplyPoint(vertices[tris[i + 1]]);
                Vector3 c = toRoot.MultiplyPoint(vertices[tris[i + 2]]);
                Vector3 cross = Vector3.Cross(b - a, c - a);
                if (cross.sqrMagnitude < 1e-10f) continue;

                Vector3 n = cross.normalized;
                var key = (Vector3Int.RoundToInt(n * 50f), Mathf.RoundToInt(Vector3.Dot(a, n) * 200f));
                if (!groups.TryGetValue(key, out var g)) g = (0f, Vector3.zero, new List<Vector3>());
                g.points.Add(a); g.points.Add(b); g.points.Add(c);
                groups[key] = (g.area + cross.magnitude * 0.5f, g.normalSum + cross, g.points);
            }
        }

        if (groups.Count == 0)
            throw new System.InvalidOperationException($"[LocomotiveRigBuilder] '{host.name}' has no '{materialName}' faces — model changed?");

        var best = groups.Values.OrderByDescending(g => g.area).First();
        return (best.normalSum.normalized, best.points);
    }

    /// <summary>Convex hull (monotone chain), counter-clockwise.</summary>
    private static List<Vector2> ConvexHull(IEnumerable<Vector2> input)
    {
        List<Vector2> pts = input.OrderBy(p => p.x).ThenBy(p => p.y).ToList();
        static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);

        var hull = new List<Vector2>();
        for (int pass = 0; pass < 2; pass++)
        {
            int start = hull.Count;
            foreach (Vector2 p in pts)
            {
                while (hull.Count >= start + 2 && Cross(hull[^2], hull[^1], p) <= 1e-7f) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
            pts.Reverse();
        }
        return hull;
    }

    /// <summary>Offsets a convex CCW outline outward by distance (edges shift in parallel).</summary>
    private static List<Vector2> ExpandConvex(List<Vector2> hull, float distance)
    {
        var result = new List<Vector2>(hull.Count);
        for (int i = 0; i < hull.Count; i++)
        {
            Vector2 prev = hull[(i - 1 + hull.Count) % hull.Count], p = hull[i], next = hull[(i + 1) % hull.Count];
            Vector2 n1 = Outward(p - prev), n2 = Outward(next - p);
            result.Add(p + (n1 + n2) * (distance / (1f + Vector2.Dot(n1, n2))));
        }
        return result;

        static Vector2 Outward(Vector2 edge) => new Vector2(edge.y, -edge.x).normalized; // CCW: outward is to the right
    }

    /// <summary>
    /// CopySerialized keeps references to donor objects; remap them to our clones and clear (with a log) anything unmatched.
    /// </summary>
    private static void RemapDonorReferences(GameObject root, GameObject donor, Dictionary<Object, Object> map)
    {
        var donorScene = donor.scene;
        foreach (Component component in root.GetComponentsInChildren<Component>(true))
        {
            if (component == null) continue;
            var so = new SerializedObject(component);
            SerializedProperty it = so.GetIterator();
            bool changed = false;

            while (it.Next(true))
            {
                if (it.propertyType != SerializedPropertyType.ObjectReference) continue;
                Object target = it.objectReferenceValue;
                if (target == null) continue;

                bool fromDonor = target switch
                {
                    GameObject g => g.scene == donorScene,
                    Component c => c.gameObject.scene == donorScene,
                    _ => false,
                };
                if (!fromDonor) continue;

                if (map.TryGetValue(target, out Object replacement))
                {
                    it.objectReferenceValue = replacement;
                }
                else
                {
                    Debug.LogWarning($"[LocomotiveRigBuilder] {component.GetType().Name}.{it.propertyPath} on '{component.name}' " +
                                     $"pointed at donor '{target.name}' ({target.GetType().Name}) — no counterpart, cleared.");
                    it.objectReferenceValue = null;
                }
                changed = true;
            }

            if (changed) so.ApplyModifiedPropertiesWithoutUndo();
        }
    }

    /// <summary>Removes audio sources no component references, since they can never play.</summary>
    private static void PruneUnusedAudio(GameObject root, Transform audio)
    {
        var referenced = new HashSet<Object>();
        foreach (Component component in root.GetComponentsInChildren<Component>(true))
        {
            if (component == null || component is AudioSource || component is Transform) continue;
            SerializedProperty it = new SerializedObject(component).GetIterator();
            while (it.Next(true))
                if (it.propertyType == SerializedPropertyType.ObjectReference && it.objectReferenceValue != null)
                    referenced.Add(it.objectReferenceValue);
        }

        foreach (AudioSource source in audio.GetComponentsInChildren<AudioSource>(true))
        {
            if (referenced.Contains(source) || referenced.Contains(source.gameObject)) continue;
            Debug.Log($"[LocomotiveRigBuilder] Pruned unused audio source '{source.transform.parent.name}/{source.name}'.");
            Object.DestroyImmediate(source.gameObject);
        }

        foreach (Transform group in audio.Cast<Transform>().ToArray())
            if (group.childCount == 0) Object.DestroyImmediate(group.gameObject);
    }

    private static void RegisterNetworkPrefab()
    {
        var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(NetworkPrefabsPath);
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (list == null || prefab == null) return;
        if (list.PrefabList.Any(p => p.Prefab == prefab)) return;

        list.Add(new NetworkPrefab { Prefab = prefab });
        EditorUtility.SetDirty(list);
    }

    private static Transform NewChild(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        return go.transform;
    }

    private static Transform Require(GameObject root, string path)
    {
        Transform t = root.transform.Find(path);
        if (t == null) throw new System.InvalidOperationException($"[LocomotiveRigBuilder] '{path}' not found in {PrefabPath} — model hierarchy changed?");
        return t;
    }

    private static T GetOrAdd<T>(GameObject go) where T : Component
        => go.TryGetComponent(out T existing) ? existing : go.AddComponent<T>();

    /// <summary>Clones a donor subtree and maps every donor GameObject/component to its clone.</summary>
    private static Transform CloneInto(Transform original, Transform parent, Dictionary<Object, Object> map)
    {
        GameObject clone = Object.Instantiate(original.gameObject, parent);
        clone.name = original.name;

        Transform[] from = original.GetComponentsInChildren<Transform>(true);
        Transform[] to = clone.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < from.Length; i++)
        {
            map[from[i].gameObject] = to[i].gameObject;
            Component[] fromComponents = from[i].GetComponents<Component>();
            Component[] toComponents = to[i].GetComponents<Component>();
            for (int j = 0; j < fromComponents.Length; j++) map[fromComponents[j]] = toComponents[j];
        }
        return clone.transform;
    }

    private static void AddTiltedBox(Transform parent, string name, Vector3 position, float zDegrees, Vector3 size)
    {
        Transform t = NewChild(parent, name);
        t.localPosition = position;
        t.localRotation = Quaternion.Euler(0f, 0f, zDegrees);
        t.gameObject.AddComponent<BoxCollider>().size = size;
    }

    /// <summary>Root-space min/max box as a new unrotated child of parent.</summary>
    private static BoxCollider AddBox(Transform parent, string name, Vector3 min, Vector3 max, bool trigger = false)
        => AddBoxOnHost(NewChild(parent, name).gameObject, min, max, trigger);

    /// <summary>
    /// Root-space min/max box on any host, including inside the FBX (x100 scale, Blender axes).
    /// The host must be rotated by multiples of 90 deg relative to the root.
    /// </summary>
    private static BoxCollider AddBoxOnHost(GameObject host, Vector3 min, Vector3 max, bool trigger)
    {
        Transform root = host.transform.root;
        Vector3 worldCenter = root.TransformPoint((min + max) * 0.5f);
        Vector3 worldSize = root.TransformVector(max - min);

        BoxCollider box = host.AddComponent<BoxCollider>();
        box.isTrigger = trigger;
        box.center = host.transform.InverseTransformPoint(worldCenter);
        Vector3 local = host.transform.InverseTransformVector(worldSize);
        box.size = new Vector3(Mathf.Abs(local.x), Mathf.Abs(local.y), Mathf.Abs(local.z));
        return box;
    }

    /// <summary>Box mirrored by side (+1 right, -1 left); x0/x1 are absolute values.</summary>
    private static void AddBoxX(Transform parent, string name, float side, float x0, float x1, float y0, float y1, float z0, float z1)
    {
        float a = side * x0, b = side * x1;
        AddBox(parent, name, new Vector3(Mathf.Min(a, b), y0, z0), new Vector3(Mathf.Max(a, b), y1, z1));
    }

    /// <summary>
    /// Sloped roof/side slab: outer edge outerA->outerB in XY (right side; side = -1 mirrors),
    /// thickness goes inward, extruded along Z.
    /// </summary>
    private static void AddSlab(Transform parent, string name, float side, Vector2 outerA, Vector2 outerB, float thickness, float z0, float z1)
    {
        Vector2 a = new(outerA.x * side, outerA.y);
        Vector2 b = new(outerB.x * side, outerB.y);
        Vector2 along = (b - a).normalized;
        Vector2 inward = new(-side * Mathf.Abs(along.y), -Mathf.Abs(along.x)); // toward the car axis and down
        Vector2 center = (a + b) * 0.5f + inward * (thickness * 0.5f);

        Transform t = NewChild(parent, name);
        t.localPosition = new Vector3(center.x, center.y, (z0 + z1) * 0.5f);
        t.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(along.y, along.x) * Mathf.Rad2Deg);

        BoxCollider box = t.gameObject.AddComponent<BoxCollider>();
        box.size = new Vector3(Vector2.Distance(a, b) + 0.04f, thickness, z1 - z0);
    }

    /// <summary>
    /// Vertical wall at an angle: inner face on the XZ line innerA->innerB (x, z; right side, side = -1 mirrors),
    /// thickness goes outward (away from the car axis, forward). For chamfered hull corners.
    /// </summary>
    private static void AddChamferY(Transform parent, string name, float side, Vector2 innerA, Vector2 innerB,
                                    float thickness, float y0, float y1)
    {
        Vector2 a = new(innerA.x * side, innerA.y);
        Vector2 b = new(innerB.x * side, innerB.y);
        Vector2 along = (b - a).normalized;
        Vector2 outward = new(side * Mathf.Abs(along.y), Mathf.Abs(along.x));
        Vector2 center = (a + b) * 0.5f + outward * (thickness * 0.5f);

        Transform t = NewChild(parent, name);
        t.localPosition = new Vector3(center.x, (y0 + y1) * 0.5f, center.y);
        // Rotation about Y by -atan2 maps local X onto (along.x, 0, along.y).
        t.localRotation = Quaternion.Euler(0f, -Mathf.Atan2(along.y, along.x) * Mathf.Rad2Deg, 0f);

        BoxCollider box = t.gameObject.AddComponent<BoxCollider>();
        box.size = new Vector3(Vector2.Distance(a, b) + 0.04f, y1 - y0, thickness);
    }

    private static void SetLayerRecursive(GameObject go, int layer)
    {
        foreach (Transform t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
    }

    private static void CopyProperties(Object from, Object to, params string[] names)
    {
        var src = new SerializedObject(from);
        var dst = new SerializedObject(to);
        foreach (string n in names)
        {
            SerializedProperty p = src.FindProperty(n);
            if (p != null) dst.CopyFromSerializedProperty(p);
        }
        dst.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void SetFields(Object target, params (string name, object value)[] fields)
    {
        var so = new SerializedObject(target);
        foreach ((string name, object value) in fields)
        {
            SerializedProperty p = so.FindProperty(name)
                ?? throw new System.InvalidOperationException($"[LocomotiveRigBuilder] {target.GetType().Name} has no serialized '{name}'.");
            switch (value)
            {
                case null: p.objectReferenceValue = null; break;
                case Object o: p.objectReferenceValue = o; break;
                case Object[] arr:
                    p.arraySize = arr.Length;
                    for (int k = 0; k < arr.Length; k++) p.GetArrayElementAtIndex(k).objectReferenceValue = arr[k];
                    break;
                case float f: p.floatValue = f; break;
                case int i when p.propertyType == SerializedPropertyType.Enum: p.enumValueIndex = i; break;
                case int i: p.intValue = i; break;
                case bool b: p.boolValue = b; break;
                case Vector3 v: p.vector3Value = v; break;
                case Vector2[] points:
                    p.arraySize = points.Length;
                    for (int k = 0; k < points.Length; k++) p.GetArrayElementAtIndex(k).vector2Value = points[k];
                    break;
                default: throw new System.ArgumentException($"Unsupported value type {value.GetType()} for '{name}'.");
            }
        }
        so.ApplyModifiedPropertiesWithoutUndo();
    }
}
