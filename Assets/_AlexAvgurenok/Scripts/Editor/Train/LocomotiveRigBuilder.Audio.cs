using System.Collections.Generic;
using System.Linq;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Folds the audio cloned from the old multi-car consist into one tidy single-car layout: two bogie loops,
/// two undercarriage loops, six hull voice emitters, sources grouped by role. Idempotent: run on a rebuilt
/// rig or on the live prefab (menu) with the same result.
/// </summary>
public static partial class LocomotiveRigBuilder
{
    private const string AudioGroupInterior = "Interior2D";
    private const string AudioGroupRunningGear = "RunningGear";
    private const string AudioGroupEngine = "Engine";
    private const string AudioGroupCab = "Cab";
    private const string AudioGroupVoices = "HullVoices";

    // Same-clip running-gear loops get a constant random detune so they drift instead of phase-locking.
    private const float RunningGearDetune = 0.015f;

    private readonly struct AudioSlot
    {
        public readonly string Name;
        public readonly string Group;
        public readonly string[] Aliases;
        public readonly Vector3? Spot;
        public readonly float Detune;

        public AudioSlot(string name, string group, Vector3? spot = null, float detune = 0f, params string[] aliases)
        {
            Name = name;
            Group = group;
            Spot = spot;
            Detune = detune;
            Aliases = aliases.Prepend(name).ToArray();
        }
    }

    // Order matters only within aliases: the first match claims the slot, later duplicates are dropped.
    private static readonly AudioSlot[] AudioLayout =
    {
        new("Boiler", AudioGroupInterior),
        new("RailJointsInterior", AudioGroupInterior),
        new("UndercarriageCold", AudioGroupInterior),

        new("BogieFront", AudioGroupRunningGear, new Vector3(0f, 0.5f, 4.6f), RunningGearDetune, "BogieFront1"),
        new("BogieRear", AudioGroupRunningGear, new Vector3(0f, 0.9f, -5.0f), RunningGearDetune, "BogieFront2"),
        new("UndercarriageFront", AudioGroupRunningGear, new Vector3(0f, 1.0f, 1.0f), RunningGearDetune, "UndercarriageHot_0"),
        new("UndercarriageRear", AudioGroupRunningGear, new Vector3(0f, 1.0f, -6.0f), RunningGearDetune, "UndercarriageHot_1"),
        new("RailJointExt", AudioGroupRunningGear),
        new("EngineOutside", AudioGroupRunningGear),

        new("EngineInside", AudioGroupEngine),
        new("Furnace", AudioGroupEngine),
        new("Fire", AudioGroupEngine),
        new("Trash", AudioGroupEngine),
        new("Meat", AudioGroupEngine),
        new("BoilerSFXForVoice", AudioGroupEngine),
        new("ReliefValve", AudioGroupEngine),

        new("LeverCreak", AudioGroupCab),
        new("LeverClick", AudioGroupCab),
        new("LeverLeak", AudioGroupCab),
        new("Whistle", AudioGroupCab),
        new("StarvedWhistle", AudioGroupCab),
    };

    // Hull groans, spread over the single car (cab at +z, rear porch at -z), alternating sides for stereo.
    private static readonly (string name, Vector3 spot)[] HullVoiceSpots =
    {
        ("Voice_CabFront", new Vector3(0.6f, 4.2f, 7.6f)),
        ("Voice_CabRoof", new Vector3(-0.8f, 5.6f, 4.6f)),
        ("Voice_Boiler", new Vector3(-1.0f, 3.2f, 1.8f)),
        ("Voice_Underframe", new Vector3(0f, 1.1f, -0.5f)),
        ("Voice_Belly", new Vector3(0.9f, 3.2f, -3.0f)),
        ("Voice_Rear", new Vector3(-0.8f, 3.6f, -7.0f)),
    };

    [MenuItem("IRON MAW/Train/Tidy Locomotive Audio")]
    private static void TidyAudioMenu()
    {
        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            if (TidyAudio(root, root.transform.Find($"{RigName}/Audio")))
                PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    /// <returns>False (nothing changed on disk is safe) when a source to drop is still used elsewhere.</returns>
    private static bool TidyAudio(GameObject root, Transform audio)
    {
        if (audio == null)
        {
            Debug.LogError($"[LocomotiveRigBuilder] TidyAudio: no {RigName}/Audio under '{root.name}'.");
            return false;
        }

        var ambient = root.GetComponentInChildren<TrainAmbientAudio>(true);
        var voice = root.GetComponentInChildren<TrainVoiceAudio>(true);
        if (ambient == null || voice == null)
        {
            Debug.LogError("[LocomotiveRigBuilder] TidyAudio: TrainAmbientAudio or TrainVoiceAudio missing.");
            return false;
        }

        AudioSource[] all = audio.GetComponentsInChildren<AudioSource>(true);
        var keep = new Dictionary<AudioSource, (string name, string group, Vector3? spot)>();
        var detunes = new Dictionary<AudioSource, float>();

        foreach (AudioSlot slot in AudioLayout)
        {
            AudioSource match = slot.Aliases
                .Select(alias => all.FirstOrDefault(s => s.name == alias && !keep.ContainsKey(s)))
                .FirstOrDefault(s => s != null);
            if (match == null)
            {
                Debug.LogError($"[LocomotiveRigBuilder] TidyAudio: no source for slot '{slot.Name}'.");
                return false;
            }
            keep[match] = (slot.Name, slot.Group, slot.Spot);
            if (slot.Detune > 0f) detunes[match] = slot.Detune;
        }

        var voiceSo = new SerializedObject(voice);
        SerializedProperty emitters = voiceSo.FindProperty("_emitters");
        var voices = new List<AudioSource>();
        for (int i = 0; i < emitters.arraySize && voices.Count < HullVoiceSpots.Length; i++)
            if (emitters.GetArrayElementAtIndex(i).objectReferenceValue is AudioSource s && !keep.ContainsKey(s) && !voices.Contains(s))
                voices.Add(s);
        if (voices.Count < HullVoiceSpots.Length)
        {
            Debug.LogError($"[LocomotiveRigBuilder] TidyAudio: only {voices.Count} hull voice emitters, need {HullVoiceSpots.Length}.");
            return false;
        }
        for (int i = 0; i < voices.Count; i++)
            keep[voices[i]] = (HullVoiceSpots[i].name, AudioGroupVoices, HullVoiceSpots[i].spot);

        var drop = new HashSet<AudioSource>(all.Where(s => !keep.ContainsKey(s)));

        emitters.arraySize = voices.Count;
        for (int i = 0; i < voices.Count; i++) emitters.GetArrayElementAtIndex(i).objectReferenceValue = voices[i];
        voiceSo.ApplyModifiedPropertiesWithoutUndo();

        var ambientSo = new SerializedObject(ambient);
        SerializedProperty layers = ambientSo.FindProperty("_layers");
        for (int i = layers.arraySize - 1; i >= 0; i--)
        {
            SerializedProperty layer = layers.GetArrayElementAtIndex(i);
            var source = layer.FindPropertyRelative("_source").objectReferenceValue as AudioSource;
            if (source == null || drop.Contains(source))
            {
                layers.DeleteArrayElementAtIndex(i);
                continue;
            }
            layer.FindPropertyRelative("_pitchDetune").floatValue = detunes.TryGetValue(source, out float d) ? d : 0f;
        }
        ambientSo.ApplyModifiedPropertiesWithoutUndo();

        // Anything else still pointing at a dropped source means the layout table is wrong: refuse to delete.
        foreach (Component component in root.GetComponentsInChildren<Component>(true))
        {
            if (component == null || component is AudioSource || component is Transform) continue;
            SerializedProperty it = new SerializedObject(component).GetIterator();
            while (it.Next(true))
            {
                if (it.propertyType != SerializedPropertyType.ObjectReference) continue;
                Object target = it.objectReferenceValue;
                if (target is AudioSource s && drop.Contains(s) || target is GameObject g && drop.Any(x => x.gameObject == g))
                {
                    Debug.LogError($"[LocomotiveRigBuilder] TidyAudio: '{component.GetType().Name}.{it.propertyPath}' on " +
                                   $"'{component.name}' still uses dropped source '{target.name}'. Prefab not saved.");
                    return false;
                }
            }
        }

        var groups = new Dictionary<string, Transform>();
        Transform Group(string name)
        {
            if (groups.TryGetValue(name, out Transform t)) return t;
            t = audio.Find(name);
            if (t == null)
            {
                t = new GameObject(name).transform;
                t.SetParent(audio, false);
            }
            return groups[name] = t;
        }

        foreach (string name in AudioLayout.Select(s => s.Group).Append(AudioGroupVoices).Distinct()) Group(name);

        foreach ((AudioSource source, (string name, string group, Vector3? spot)) in keep)
        {
            Transform t = source.transform;
            t.SetParent(Group(group), true);
            t.name = name;
            t.localRotation = Quaternion.identity;
            if (spot.HasValue) t.position = root.transform.TransformPoint(spot.Value);
        }

        foreach (AudioSource source in drop) Object.DestroyImmediate(source.gameObject);
        foreach (Transform child in audio.Cast<Transform>().ToArray())
            if (!groups.ContainsKey(child.name) && child.GetComponentInChildren<AudioSource>(true) == null)
                Object.DestroyImmediate(child.gameObject);

        // Stable order in the hierarchy: groups by role, sources in table order.
        int index = 0;
        foreach (Transform group in groups.Values) group.SetSiblingIndex(index++);
        foreach ((AudioSource source, _) in keep.OrderBy(k => System.Array.FindIndex(AudioLayout, s => s.Name == k.Value.name)))
            source.transform.SetAsLastSibling();

        Debug.Log($"[LocomotiveRigBuilder] TidyAudio: kept {keep.Count} sources, dropped {drop.Count}.");
        return true;
    }
}
