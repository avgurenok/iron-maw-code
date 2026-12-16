using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Avgurenok.Gameplay;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Avgurenok.Editor
{
    /// <summary>
    /// The fuel-math fields of Locomotive.prefab (boiler, motion, schedule, furnace look) and the leg schedule of
    /// Game.unity's RailroadGenerator, as SerializedObjects the Fuel Catalog edits in place (undoable).
    /// The legs are editable only while Game.unity is loaded; otherwise they are parsed read-only from the file.
    /// </summary>
    public sealed class FuelTrainSettings
    {
        public const string LocomotivePath = "Assets/_AlexAvgurenok/Prefabs/Locomotive.prefab";
        public const string GameScenePath = "Assets/_AlexAvgurenok/Scenes/Game.unity";

        public enum Target { Pressure, Motion, Station, Furnace }

        /// <summary>One editable field. Key = "Target.field", the name the agent API takes.</summary>
        public readonly struct Field
        {
            public readonly Target Target;
            public readonly string Path, Label, Help;

            public Field(Target target, string path, string label, string help)
            {
                Target = target;
                Path = path;
                Label = label;
                Help = help;
            }

            public string Key => $"{Target}.{Path}";
        }

        [NoAutoStaticsCleanup]
        public static readonly Field[] Fields =
        {
            new(Target.Pressure, "_maxPressure", "Max pressure (gauge scale)", "Full scale and overheat threshold. Rarely changes (furnace upgrades)."),
            new(Target.Pressure, "_overflowCapacity", "Overflow capacity", "Held above the scale, bled by the relief valve."),
            new(Target.Pressure, "_criticalThreshold", "Critical threshold", "Gauge in the red at or below this."),
            new(Target.Pressure, "_startingPressure", "Starting pressure", "Boiler at spawn: free fuel for leg 0."),
            new(Target.Pressure, "_baseDrainRate", "Passive drain /s", "Paid at MEDIUM and MAX just to hold the road."),
            new(Target.Pressure, "_throttleDrainMultiplier", "Throttle drain multiplier", "ADVANCE surcharge: t * m * (1 + t) per second."),
            new(Target.Pressure, "_idleDrainFraction", "Idle drain fraction", "Share of passive drain left at full RESTRAIN."),
            new(Target.Pressure, "_reliefValveDrainRate", "Relief valve drain /s", "Overflow bleed above the scale."),
            new(Target.Motion, "_speed", "Nominal speed, m/s", "MEDIUM at nominal pressure."),
            new(Target.Motion, "_nominalPressure", "Nominal pressure", "Pressure for full speed; below it speed falls linearly."),
            new(Target.Motion, "_boostSpeedMultiplier", "MAX speed multiplier", "Speed at full ADVANCE relative to nominal."),
            new(Target.Station, "_departSpeed", "Depart autopilot, m/s", "Station exit speed (boiler on hold)."),
            new(Target.Station, "_approachSpeed", "Approach autopilot, m/s", "Station entry speed (boiler on hold)."),
            new(Target.Furnace, "_sparksMinPressure", "Sparks from pressure", "Trash/Remnant feeding this much burns with coal sparks."),
        };

        public SerializedObject Pressure { get; private set; }
        public SerializedObject Motion { get; private set; }
        public SerializedObject Station { get; private set; }
        public SerializedObject Furnace { get; private set; }

        /// <summary>RailroadGenerator in a loaded scene, or null (then legs come from the Game.unity text).</summary>
        public SerializedObject Railroad { get; private set; }

        /// <summary>ThrottleLever notches bottom to top: STOP / SLOW / MEDIUM / MAX (index by ThrottleLever.*Notch).</summary>
        public float[] NotchThrottles { get; private set; } = { -1f, -0.7f, 0f, 1f };
        public string Error { get; private set; }

        public static FuelTrainSettings Load()
        {
            var s = new FuelTrainSettings();
            var loco = AssetDatabase.LoadAssetAtPath<GameObject>(LocomotivePath);
            if (loco == null)
            {
                s.Error = $"Locomotive prefab not found at {LocomotivePath}.";
                return s;
            }

            s.Pressure = Wrap(loco.GetComponentInChildren<TrainPressureSystem>(true));
            s.Motion = Wrap(loco.GetComponentInChildren<TrainAuthority>(true));
            s.Station = Wrap(RunSystemsBuilder.Find<StationDirector>());
            s.Furnace = Wrap(loco.GetComponentInChildren<FurnaceInteractable>(true));

            var lever = loco.GetComponentInChildren<ThrottleLever>(true);
            if (lever != null)
            {
                SerializedProperty notches = new SerializedObject(lever).FindProperty("_notchThrottles");
                if (notches != null && notches.arraySize == ThrottleLever.NotchCount)
                {
                    s.NotchThrottles = new float[notches.arraySize];
                    for (int n = 0; n < notches.arraySize; n++) s.NotchThrottles[n] = notches.GetArrayElementAtIndex(n).floatValue;
                }
                else
                {
                    Debug.LogError($"[FuelTrainSettings] ThrottleLever._notchThrottles has {notches?.arraySize ?? 0} entries, " +
                                   $"expected {ThrottleLever.NotchCount}; the estimate uses code defaults.");
                }
            }

            var railroad = Object.FindAnyObjectByType<RailroadGenerator>(FindObjectsInactive.Include);
            if (railroad != null) s.Railroad = new SerializedObject(railroad);

            if (s.Pressure == null || s.Motion == null || s.Station == null)
                s.Error = "Locomotive prefab lacks TrainPressureSystem/TrainAuthority, or RunSystems prefab lacks StationDirector.";
            return s;
        }

        private static SerializedObject Wrap(Object target) => target != null ? new SerializedObject(target) : null;

        public SerializedObject For(Target target) => target switch
        {
            Target.Pressure => Pressure,
            Target.Motion => Motion,
            Target.Station => Station,
            Target.Furnace => Furnace,
            _ => null,
        };

        public SerializedProperty Find(Field field) => For(field.Target)?.FindProperty(field.Path);

        public void Update()
        {
            Pressure?.Update();
            Motion?.Update();
            Station?.Update();
            Furnace?.Update();
            if (Railroad != null && Railroad.targetObject == null) Railroad = null;
            Railroad?.Update();
        }

        public FuelMathInputs Capture()
        {
            Update();
            float F(SerializedObject so, string path, float fallback)
            {
                SerializedProperty p = so?.FindProperty(path);
                return p != null ? p.floatValue : fallback;
            }

            var i = new FuelMathInputs
            {
                MaxPressure = F(Pressure, "_maxPressure", 100f),
                OverflowCapacity = F(Pressure, "_overflowCapacity", 100f),
                CriticalThreshold = F(Pressure, "_criticalThreshold", 30f),
                StartingPressure = F(Pressure, "_startingPressure", 40f),
                BaseDrain = F(Pressure, "_baseDrainRate", 1.2f),
                ThrottleDrainMultiplier = F(Pressure, "_throttleDrainMultiplier", 3f),
                IdleDrainFraction = F(Pressure, "_idleDrainFraction", 0.55f),
                NominalSpeed = F(Motion, "_speed", 10f),
                NominalPressure = F(Motion, "_nominalPressure", 60f),
                BoostMultiplier = F(Motion, "_boostSpeedMultiplier", 1.6f),
                DepartSpeed = F(Station, "_departSpeed", 5f),
                ApproachSpeed = F(Station, "_approachSpeed", 9f),
                MediumThrottle = NotchThrottles[ThrottleLever.MediumNotch],
                MaxThrottle = NotchThrottles[ThrottleLever.MaxNotch],
                Difficulty = AssetDatabase.LoadAssetAtPath<RouteDifficultySO>(RouteDifficultyPath),
            };

            if (Railroad != null)
            {
                i.Legs = ReadLegs(Railroad.FindProperty("_legs"));
                i.LegsSource = "loaded scene (editable)";
            }
            else if (ParsedLegs is { } parsed)
            {
                i.Legs = parsed;
                i.LegsSource = "Game.unity file (read-only: load the scene to edit)";
            }
            else
            {
                i.Legs = LegSchedule.Default;
                i.LegsSource = "code defaults (Game.unity not readable)";
            }
            return i;
        }

        private static LegSchedule ReadLegs(SerializedProperty legs) => new()
        {
            TutorialMeters = legs.FindPropertyRelative(nameof(LegSchedule.TutorialMeters)).floatValue,
            JitterMeters = legs.FindPropertyRelative(nameof(LegSchedule.JitterMeters)).floatValue,
            MinMeters = legs.FindPropertyRelative(nameof(LegSchedule.MinMeters)).floatValue,
            MaxMeters = legs.FindPropertyRelative(nameof(LegSchedule.MaxMeters)).floatValue,
        };

        // Parsed once per Load: Capture runs every repaint and Game.unity is megabytes.
        private bool _legsParsed;
        private LegSchedule? _parsedLegs;

        private LegSchedule? ParsedLegs
        {
            get
            {
                if (_legsParsed) return _parsedLegs;
                _legsParsed = true;
                _parsedLegs = TryParseLegs(out LegSchedule legs) ? legs : null;
                return _parsedLegs;
            }
        }

        public const string RouteDifficultyPath = "Assets/_AlexAvgurenok/Settings/Route/RouteDifficulty.asset";

        // Game.unity holds exactly one RailroadGenerator; its "_legs:" block is a few "Name: number" lines.
        private static bool TryParseLegs(out LegSchedule legs)
        {
            legs = LegSchedule.Default;
            if (!File.Exists(GameScenePath)) return false;

            string text = File.ReadAllText(GameScenePath);
            int at = text.IndexOf("\n  _legs:", StringComparison.Ordinal);
            if (at < 0) return false;

            string block = text.Substring(at, Mathf.Min(400, text.Length - at));
            var values = new Dictionary<string, float>();
            foreach (Match m in Regex.Matches(block, @"\n    (\w+): ([-\d.eE]+)"))
                values[m.Groups[1].Value] = float.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);

            float V(string name, float fallback) => values.TryGetValue(name, out float v) ? v : fallback;
            legs = new LegSchedule
            {
                TutorialMeters = V(nameof(LegSchedule.TutorialMeters), legs.TutorialMeters),
                JitterMeters = V(nameof(LegSchedule.JitterMeters), legs.JitterMeters),
                MinMeters = V(nameof(LegSchedule.MinMeters), legs.MinMeters),
                MaxMeters = V(nameof(LegSchedule.MaxMeters), legs.MaxMeters),
            };
            return values.Count > 0;
        }

        /// <summary>Agent/API: sets one field by key ("Pressure._baseDrainRate") on the prefab, undoable.</summary>
        public bool TrySet(string key, float value, out string error)
        {
            error = null;
            foreach (Field field in Fields)
            {
                if (!string.Equals(field.Key, key, StringComparison.OrdinalIgnoreCase)) continue;

                SerializedProperty p = Find(field);
                if (p == null)
                {
                    error = $"{key}: component or field missing on {LocomotivePath}.";
                    return false;
                }
                p.floatValue = value;
                p.serializedObject.ApplyModifiedProperties();
                AssetDatabase.SaveAssets();
                return true;
            }
            error = $"Unknown train field '{key}'. Known: {string.Join(", ", Array.ConvertAll(Fields, f => f.Key))}.";
            return false;
        }
    }
}
