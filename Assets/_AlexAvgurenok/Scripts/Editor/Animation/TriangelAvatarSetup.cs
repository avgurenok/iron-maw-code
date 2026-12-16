using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Sets up the Humanoid avatar of the 30 m Triangel boss on the selected FBX files, or on
/// <see cref="DefaultFbx"/> if nothing is selected. Idempotent.
/// Values were measured; see Models/Triangel/Triangel_RIG_README.md in E:\Programs\3d.
///   1. Rig = Humanoid, Create From This Model: the Unity automapper maps 20 Mixamo bones and fixes the T-pose.
///   2. Unmaps Eye/Jaw: the automapper takes the Void bone (pyramid holder, child of Head) as RightEye, which would
///      clamp the pyramid's rotation/levitation in clips to eye-muscle range (±20°).
///   3. Muscle limits for this body:
///      Arm Down-Up min -60 -> -80: Triangel's rest pose is -0.78 (human idle -0.59); -60 makes every clip A-pose.
///      Upper Leg In-Out ±60 -> ±25: on 13 m legs human adduction crosses the spikes.
///      Neck/Head Tilt ±40 -> ±4: neck+head tilt over 9° drives the pyramid corner into the upper cross.
///      Shoulder Down-Up max 30 -> 6: clavicle raise over 6° lifts the upper cross into the pyramid.
/// </summary>
public static class TriangelAvatarSetup
{
    private const string DefaultFbx = "Assets/_AlexAvgurenok/Models/BOSS_(Triangel)/Triangel.fbx";

    [MenuItem("IRON MAW/Animation/Setup Triangel Avatar")]
    private static void Menu()
    {
        var paths = new List<string>();
        foreach (var o in Selection.objects)
        {
            var p = AssetDatabase.GetAssetPath(o);
            if (p.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase)) paths.Add(p);
        }
        if (paths.Count == 0) paths.Add(DefaultFbx);
        foreach (var p in paths) Debug.Log(Apply(p));
    }

    public static string Apply(string path)
    {
        var mi = AssetImporter.GetAtPath(path) as ModelImporter;
        if (mi == null) return "Triangel avatar: no model at " + path;
        if (mi.animationType != ModelImporterAnimationType.Human || mi.humanDescription.human == null
            || mi.humanDescription.human.Length == 0)
        {
            mi.animationType = ModelImporterAnimationType.Human;
            mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            mi.importAnimation = false;
            mi.SaveAndReimport();                       // auto-mapping + T-pose fix happen here
        }
        // muscle name -> (min, max), degrees (a local, not a static field: no statics-cleanup warning)
        var limits = new Dictionary<string, Vector2>
        {
            { "Left Arm Down-Up", new Vector2(-80, 100) }, { "Right Arm Down-Up", new Vector2(-80, 100) },
            { "Left Upper Leg In-Out", new Vector2(-25, 25) }, { "Right Upper Leg In-Out", new Vector2(-25, 25) },
            { "Neck Tilt Left-Right", new Vector2(-4, 4) }, { "Head Tilt Left-Right", new Vector2(-4, 4) },
            { "Left Shoulder Down-Up", new Vector2(-15, 6) }, { "Right Shoulder Down-Up", new Vector2(-15, 6) },
        };
        var hd = mi.humanDescription;
        var kept = new List<HumanBone>();
        var log = new System.Text.StringBuilder();
        foreach (var hb0 in hd.human)
        {
            var hb = hb0;
            if (hb.humanName == "LeftEye" || hb.humanName == "RightEye" || hb.humanName == "Jaw")
            {
                log.Append("unmapped " + hb.humanName + " <- " + hb.boneName + "; ");
                continue;
            }
            int bone = (int)System.Enum.Parse(typeof(HumanBodyBones), hb.humanName);
            var mn = new Vector3();
            var mx = new Vector3();
            bool touched = false;
            for (int d = 0; d < 3; d++)
            {
                int m = HumanTrait.MuscleFromBone(bone, d);
                if (m < 0) continue;
                mn[d] = HumanTrait.GetMuscleDefaultMin(m);
                mx[d] = HumanTrait.GetMuscleDefaultMax(m);
                if (limits.TryGetValue(HumanTrait.MuscleName[m], out var v))
                {
                    mn[d] = v.x;
                    mx[d] = v.y;
                    touched = true;
                }
            }
            if (touched)
            {
                var lim = hb.limit;
                lim.useDefaultValues = false;
                lim.min = mn;
                lim.max = mx;
                hb.limit = lim;
            }
            kept.Add(hb);
        }
        hd.human = kept.ToArray();
        mi.humanDescription = hd;
        mi.SaveAndReimport();
        var av = AssetDatabase.LoadAssetAtPath<Avatar>(path);
        log.Append(kept.Count + " bones mapped, avatar valid=" + (av && av.isValid) + " human=" + (av && av.isHuman));
        return "Triangel avatar (" + path + "): " + log;
    }
}
