using System.Collections.Generic;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

/// <summary>
/// The cab fax as a PaperPrinter (fitted colliders, feed path, stand-in sheet, interactable) and the baked
/// visible surface the sheets stick to.
/// </summary>
public static partial class LocomotiveRigBuilder
{
    // The fax mesh is turned 15.5 deg inside Interior_Fax; its true axes are those of the mount.
    private const string FaxMountPath = InteriorPath + "/Interior_Fax_Mount";
    private const string FaxPath = FaxMountPath + "/Interior_Fax";
    private const string PrinterName = "Printer";
    private const string FeedPathName = GeneratedPrefix + "PaperFeedPath";
    private const string StickSurfacePath = "Assets/_AlexAvgurenok/Settings/Train/LocomotiveStickSurface.asset";

    // Mount space, measured by raycasts on the mesh (AgentScripts/FaxProfile3.cs). The output slot is a dark
    // recess along the bottom of the front face: x +-0.35, y 0.03..0.085, 6 cm deep; the face is at z -0.348.
    private static readonly Vector3 FaxSlot = new(0f, 0.058f, -0.29f);
    private const float FaxFrontZ = -0.348f;
    private const float FaxFeedPitch = 3f; // slightly down, so the long sheet droops toward the bench
    // Base top slopes up from the front edge to the tray hinge; the tray stands behind z 0.30.
    private static readonly Vector3 FaxTopFront = new(0f, 0.109f, FaxFrontZ);
    private static readonly Vector3 FaxTopBack = new(0f, 0.220f, 0.30f);
    private const float FaxWidth = 0.975f;
    private static readonly Vector3 AlertLocalPosition = new(0f, 0.95f, 0.05f);

    [MenuItem("IRON MAW/Train/Rebuild Printer")]
    public static void BuildPrinterOnly()
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            Transform rig = Require(root, RigName);
            Transform colliders = Require(rig.gameObject, "Colliders");
            foreach (string name in new[] { "Cab_Fax", "Cab_FaxBase", "Cab_FaxTop", "Cab_FaxTray" })
            {
                Transform old = colliders.Find(name);
                if (old != null) Object.DestroyImmediate(old.gameObject);
            }
            Transform oldPrinter = rig.Find(PrinterName);
            // The hand-set print loop (clip, distances, mixer group) survives the rebuild.
            GameObject loopSnapshot = null;
            if (oldPrinter != null && oldPrinter.TryGetComponent(out AudioSource oldLoop))
            {
                loopSnapshot = new GameObject("PrintLoopSnapshot");
                EditorUtility.CopySerialized(oldLoop, loopSnapshot.AddComponent<AudioSource>());
            }
            if (oldPrinter != null) Object.DestroyImmediate(oldPrinter.gameObject);
            foreach (string host in new[] { FaxMountPath, FaxPath })
            {
                Transform oldPath = Require(root, host).Find(FeedPathName);
                if (oldPath != null) Object.DestroyImmediate(oldPath.gameObject);
            }

            BuildFaxColliders(colliders);
            BuildPrinter(root, rig, loopSnapshot != null ? loopSnapshot.GetComponent<AudioSource>() : null);
            if (loopSnapshot != null) Object.DestroyImmediate(loopSnapshot);
            BuildStickSurface(root);
            int train = LayerMask.NameToLayer("Train");
            SetLayerRecursive(colliders.gameObject, train);
            SetLayerRecursive(rig.Find(PrinterName).gameObject, train);

            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
        AssetDatabase.SaveAssets();
        Debug.Log("[LocomotiveRigBuilder] Rebuilt the printer and the stick surface.");
    }

    /// <summary>Base block, sloped top and tray instead of one block over the whole fax.</summary>
    private static void BuildFaxColliders(Transform colliders)
    {
        Transform mount = Require(colliders.root.gameObject, FaxMountPath);
        float depth = FaxTopBack.z - FaxFrontZ;

        AddFaxBox(colliders, "Cab_FaxBase", mount, new Vector3(0f, 0.05f, FaxFrontZ + depth * 0.5f), Quaternion.identity,
            new Vector3(FaxWidth, 0.10f, depth));

        const float topThickness = 0.10f;
        Quaternion tilt = Quaternion.FromToRotation(Vector3.forward, (FaxTopBack - FaxTopFront).normalized);
        Vector3 topCenter = (FaxTopFront + FaxTopBack) * 0.5f - tilt * Vector3.up * (topThickness * 0.5f);
        AddFaxBox(colliders, "Cab_FaxTop", mount, topCenter, tilt,
            new Vector3(FaxWidth, topThickness, Vector3.Distance(FaxTopFront, FaxTopBack)));

        AddFaxBox(colliders, "Cab_FaxTray", mount, new Vector3(0f, 0.46f, 0.46f), Quaternion.identity,
            new Vector3(FaxWidth, 0.52f, 0.32f));
    }

    private static void AddFaxBox(Transform parent, string name, Transform frame, Vector3 center, Quaternion rotation, Vector3 size)
    {
        Transform host = NewChild(parent, name);
        host.SetPositionAndRotation(frame.TransformPoint(center), frame.rotation * rotation);
        host.gameObject.AddComponent<BoxCollider>().size = size;
    }

    private static void BuildPrinter(GameObject root, Transform rig, AudioSource previousLoop = null)
    {
        PaperSheet sheet = PaperAssetsBuilder.EnsureSheetPrefab();
        Transform mount = Require(root, FaxMountPath);
        var faxRenderer = Require(root, FaxPath).GetComponent<MeshRenderer>();

        // Inside the model, so the stand-in moves with the body like the fax it comes out of.
        Vector3 feed = Quaternion.Euler(-FaxFeedPitch, 0f, 0f) * Vector3.back; // +x pitch would tip -z upward
        Transform path = NewChild(mount, FeedPathName);
        path.localPosition = FaxSlot;
        path.localRotation = Quaternion.LookRotation(feed, Vector3.Cross(Vector3.right, feed));
        path.gameObject.layer = faxRenderer.gameObject.layer;

        Transform standIn = NewChild(path, "PaperStandIn");
        standIn.gameObject.layer = faxRenderer.gameObject.layer;
        standIn.gameObject.AddComponent<MeshFilter>().sharedMesh = PaperAssetsBuilder.FeedMesh;
        var standInRenderer = standIn.gameObject.AddComponent<MeshRenderer>();
        standInRenderer.sharedMaterial = PaperAssetsBuilder.SheetMaterial;
        standInRenderer.enabled = false;
        // Interior lamps light only the guest rendering layer, and the stand-in has no collider for the guest scan.
        standInRenderer.renderingLayerMask |= RenderingLayerMask.GetMask(InteriorRenderingLayer);

        Transform host = NewChild(rig, PrinterName);
        host.SetPositionAndRotation(mount.position, mount.rotation);
        var trigger = host.gameObject.AddComponent<BoxCollider>();
        trigger.isTrigger = true;
        trigger.center = new Vector3(0f, 0.37f, 0.12f);
        trigger.size = new Vector3(FaxWidth + 0.04f, 0.76f, 1.0f);

        var loop = host.gameObject.AddComponent<AudioSource>();
        loop.playOnAwake = false;
        loop.loop = true;
        loop.spatialBlend = 1f;
        loop.dopplerLevel = 0f;
        loop.rolloffMode = AudioRolloffMode.Linear;
        loop.minDistance = 0.8f;
        loop.maxDistance = 12f;
        loop.outputAudioMixerGroup = FurnaceSfxGroup(root);
        if (previousLoop != null) EditorUtility.CopySerialized(previousLoop, loop);

        // The '!' hangs above the fax tray, in the printer's (mount) frame so it rides with the train.
        Transform alert = NewChild(host, "PaperAlert");
        alert.localPosition = AlertLocalPosition;
        var alertRenderer = alert.gameObject.AddComponent<MeshRenderer>();
        alertRenderer.sharedMaterial = PaperAssetsBuilder.EnsureAlertMaterial();
        alertRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        alertRenderer.receiveShadows = false;
        var alertMarker = alert.gameObject.AddComponent<PaperAlertMarker>();

        var printer = host.gameObject.AddComponent<PaperPrinter>();
        printer.EditorSetup(sheet, path, standInRenderer, loop, new[] { faxRenderer }, Mathf.Abs(FaxFrontZ - FaxSlot.z), alertMarker);
        EditorUtility.SetDirty(printer);
    }

    /// <summary>The printer hums in the same mixer group as the firebox next door.</summary>
    private static UnityEngine.Audio.AudioMixerGroup FurnaceSfxGroup(GameObject root)
    {
        var furnace = root.GetComponentInChildren<FurnaceInteractable>(true);
        if (furnace == null) return null;
        var coal = new SerializedObject(furnace).FindProperty("_coalSound").objectReferenceValue as AudioSource;
        return coal != null ? coal.outputAudioMixerGroup : null;
    }

    /// <summary>
    /// Every visible body mesh as root-space triangles (decals, lamp glass and the stand-in left out), so sheets
    /// stick to the drawn hull, not to the box colliders around it.
    /// </summary>
    private static void BuildStickSurface(GameObject root)
    {
        var vertices = new List<Vector3>();
        var triangles = new List<int>();
        foreach (MeshRenderer renderer in Require(root, ModelRoot).GetComponentsInChildren<MeshRenderer>(true))
        {
            string n = renderer.name;
            if (n.EndsWith("_Decals") || n.StartsWith("Interior_Lamp") || n == "PaperStandIn") continue;
            var filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;

            Mesh mesh = filter.sharedMesh;
            int first = vertices.Count;
            foreach (Vector3 v in mesh.vertices)
                vertices.Add(root.transform.InverseTransformPoint(renderer.transform.TransformPoint(v)));

            Vector3 s = renderer.transform.lossyScale;
            bool mirrored = s.x * s.y * s.z < 0f; // mirrored parts flip the winding
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                int[] t = mesh.GetTriangles(sub);
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    triangles.Add(first + t[i]);
                    triangles.Add(first + (mirrored ? t[i + 2] : t[i + 1]));
                    triangles.Add(first + (mirrored ? t[i + 1] : t[i + 2]));
                }
            }
        }

        var surface = AssetDatabase.LoadAssetAtPath<StickSurfaceSO>(StickSurfacePath);
        if (surface == null)
        {
            surface = ScriptableObject.CreateInstance<StickSurfaceSO>();
            AssetDatabase.CreateAsset(surface, StickSurfacePath);
        }
        surface.EditorSetData(vertices.ToArray(), triangles.ToArray());
        EditorUtility.SetDirty(surface);

        GetOrAdd<StickSurface>(root).EditorSetup(surface);
        Debug.Log($"[LocomotiveRigBuilder] Stick surface: {triangles.Count / 3} triangles.");
    }
}
