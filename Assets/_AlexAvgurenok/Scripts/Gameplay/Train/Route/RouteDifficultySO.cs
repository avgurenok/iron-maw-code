using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Value that grows (or shrinks) geometrically per leg from <see cref="FromLeg"/> and stops at a limit, unless it
    /// is <see cref="Unbounded"/> (the route's one endless lever).
    /// </summary>
    [Serializable]
    public struct GeometricLever
    {
        [Tooltip("Value on FromLeg and every leg before it.")]
        public float Start;
        [Tooltip("Multiplier per leg after FromLeg (>1 grows, <1 shrinks).")]
        public float PerLeg;
        [Tooltip("Never past this (a cap when growing, a floor when shrinking). Ignored when Unbounded.")]
        public float Limit;
        [Min(0)] public int FromLeg;
        [Tooltip("No limit: keeps growing forever, like LC's quota. Keep PerLeg small.")]
        public bool Unbounded;

        public GeometricLever(float start, float perLeg, float limit, int fromLeg = 1, bool unbounded = false)
        {
            Start = start; PerLeg = perLeg; Limit = limit; FromLeg = fromLeg; Unbounded = unbounded;
        }

        public float At(int leg)
        {
            float value = Start * Mathf.Pow(Mathf.Max(0.0001f, PerLeg), Mathf.Max(0, leg - FromLeg));
            if (Unbounded) return value;
            return PerLeg >= 1f ? Mathf.Min(value, Limit) : Mathf.Max(value, Limit);
        }
    }

    /// <summary>Value that changes linearly per leg from <see cref="FromLeg"/> and stops at a limit.</summary>
    [Serializable]
    public struct LinearLever
    {
        public float Start;
        [Tooltip("Added per leg after FromLeg (negative shrinks).")]
        public float PerLeg;
        [Tooltip("Never past this (a cap when growing, a floor when shrinking).")]
        public float Limit;
        [Min(0)] public int FromLeg;

        public LinearLever(float start, float perLeg, float limit, int fromLeg = 1)
        {
            Start = start; PerLeg = perLeg; Limit = limit; FromLeg = fromLeg;
        }

        public float At(int leg)
        {
            float value = Start + PerLeg * Mathf.Max(0, leg - FromLeg);
            return PerLeg >= 0f ? Mathf.Min(value, Limit) : Mathf.Max(value, Limit);
        }

        /// <summary>Whole steps only (counts), truncated toward zero: -0.33 is still 0, -1.0 is -1.</summary>
        public int Steps(int leg)
        {
            float value = At(leg);
            return (int)(value + (value >= 0f ? 0.0001f : -0.0001f));
        }
    }

    /// <summary>
    /// Difficulty of the route by leg NUMBER (LegPacing shapes the inside of a leg). Modelled on Lethal Company's quota
    /// curve, read as "one leg = one LC day": the leg time is capped (length plateau) and the pressure grows from demand
    /// (less standing time per leg, colder = more fuel and shorter sorties, dearer goods) while only the risky supply
    /// grows (deep forest, map edge, landmarks). Every lever starts on leg 1 (leg 0 = tutorial is never touched) and
    /// stops at a limit, so the route has a peak (~leg 8-18), except the boiler drain: the one endless lever, slow and
    /// uncapped, so a run of even the best crew ends some day (fuel demand outgrows what pouches and stops can bring).
    /// Read by RailroadGenerator, StationDirector, PersecutorMonster, TrainPressureSystem, PlayerWarmth, StationShop,
    /// FieldLootRoller, LandmarkPlanner, LandmarkLootSpawner, FrostFieldBuilder, OwlDirector, TrailHuntDirector and
    /// MeatDogDirector through LegRulesSO.Difficulty. Report: IRON MAW/Balance/Route Difficulty Report.
    /// </summary>
    [CreateAssetMenu(fileName = "RouteDifficulty", menuName = "IRON MAW/Route/Route Difficulty")]
    public class RouteDifficultySO : ScriptableObject
    {
        [Header("Leg time (length plateau)")]
        [Tooltip("Leg 1 length, m (stop to stop).")]
        [SerializeField, Min(400f)] private float _firstLegMeters = 2400f;
        [Tooltip("Lengths approach this, m: the leg time is capped like an LC day, the challenge grows from density.")]
        [SerializeField, Min(400f)] private float _plateauMeters = 6000f;
        [Tooltip("Share of the remaining gap to the plateau kept per leg (0.7: 2.4 -> 3.5 -> 4.2 -> 4.8 -> 5.1 km).")]
        [SerializeField, Range(0f, 1f)] private float _plateauApproach = 0.7f;

        [Header("Persecutor")]
        [Tooltip("Seconds a crew may stand still over the whole leg before the monster's schedule reaches the train " +
                 "(schedule slack + lag). The main difficulty lever: flat on legs 1-2, then x0.855, so the pressure per " +
                 "km tracks LC's per-day demand within ~10 % (see the report's LC column).")]
        [SerializeField] private GeometricLever _stopBudgetSeconds = new(510f, 0.855f, 45f, 2);
        [Tooltip("Share of the stop budget given as the head start (lag) behind the departure; the rest is schedule " +
                 "slack spread along the leg. The monster's pace follows: faster on later legs.")]
        [SerializeField, Range(0.05f, 0.9f)] private float _lagShare = 0.3f;
        [Tooltip("Final chase speed, m/s. Keep below the train's boost (13.6). Leg 1 below the cruise (8.5): a train " +
                 "that keeps driving reaches the station, a stalling one is caught.")]
        [SerializeField] private LinearLever _finalChaseSpeed = new(8f, 0.5f, 11.5f);
        [Tooltip("Persecutor mercy 0..1 (it gives in to newcomers): longer lag, longer hug before the devour, longer " +
                 "breakaway stagger. Each catch on the leg spends a share of it, so stalling crews lose it.")]
        [SerializeField] private LinearLever _persecutorMercy = new(1f, -1f / 3f, 0f);
        [Tooltip("Sacrifice strength (Persecutor sleep and back-off): stronger for newcomers, weaker for veterans, " +
                 "with a hard floor so deep runs stay winnable. Repeat sacrifices on a leg decay on top (monster).")]
        [SerializeField] private GeometricLever _sacrificePower = new(1.25f, 0.9f, 0.6f);

        [Header("Cold")]
        [Tooltip("Boiler drain multiplier (more fuel per km). Capped since 2026-11-27 (user: late legs drained the boiler " +
                 "too fast while stops shrink): x1.23 on leg 8, the x1.3 cap from leg 10. Longer legs still raise the total.")]
        [SerializeField] private GeometricLever _boilerDrain = new(1f, 1.03f, 1.3f);
        [Tooltip("Player heat loss multiplier outside (shorter sorties).")]
        [SerializeField] private GeometricLever _heatLoss = new(1f, 1.06f, 1.7f);

        [Header("Economy")]
        [Tooltip("Shop price multiplier by STATION index (pedestals and the adrenalin dispenser; coal is exempt: its " +
                 "demand already grows with the legs). 2026-11-27: x1.05 cap x2 (was x1.08 cap x3).")]
        [SerializeField] private GeometricLever _priceInflation = new(1f, 1.05f, 2f);
        [Tooltip("Risky supply: density of the deep / edge field loot bands and landmark loot counts.")]
        [SerializeField] private GeometricLever _riskyLoot = new(1f, 1.05f, 1.8f);

        [Header("Threats")]
        [Tooltip("Owl visit threshold multiplier (lower = sooner).")]
        [SerializeField] private GeometricLever _owlThreshold = new(1f, 0.96f, 0.7f);
        [Tooltip("Extra owl attacks per visit (whole steps).")]
        [SerializeField] private LinearLever _owlExtraAttacks = new(0f, 1f / 3f, 2f);
        [Tooltip("Hunter: lowest leg tension that allows a hunt.")]
        [SerializeField] private LinearLever _hunterMinTension = new(0.2f, -0.02f, 0.05f);
        [Tooltip("Hunter: speed added per long-hunt ramp step, m/s, its main difficulty switch (1 is already hard).")]
        [SerializeField] private LinearLever _hunterRampStepSpeed = new(0.5f, 0.06f, 1.1f);
        [Tooltip("MeatDog herd spacing multiplier (higher = rarer): dogs are harmless fuel, so the supply shrinks.")]
        [SerializeField] private GeometricLever _dogHerdSpacing = new(1f, 1.04f, 1.35f);
        [Tooltip("Dogs per herd added (negative = fewer, whole steps); a herd never drops below two.")]
        [SerializeField] private LinearLever _dogHerdSizeDelta = new(0f, -1f / 3f, -1f);
        [Tooltip("Extra frost fields per leg (whole steps): max gets all of it, min half.")]
        [SerializeField] private LinearLever _frostFieldBonus = new(0f, 0.34f, 2f);

        [Header("Landmarks")]
        [Tooltip("Extra meters between the track and a landmark edge (walk deeper into the forest).")]
        [SerializeField] private LinearLever _landmarkExtraDistance = new(0f, 10f, 80f);
        [Tooltip("Landmarks cut from the kit's per-leg maximum (whole steps). The minimum stays: at the peak the count " +
                 "is on average one lower and the top two lower.")]
        [SerializeField] private LinearLever _landmarkMaxCut = new(0f, 0.25f, 2f);

        public float LegMeters(int leg)
        {
            if (leg <= 1) return _firstLegMeters;
            return _plateauMeters - (_plateauMeters - _firstLegMeters) * Mathf.Pow(_plateauApproach, leg - 1);
        }

        public float StopBudgetSeconds(int leg) => _stopBudgetSeconds.At(leg);
        public float LagSeconds(int leg) => StopBudgetSeconds(leg) * _lagShare;
        /// <summary>Share of the stop budget given to the Persecutor as lag (the rest is in the schedule).</summary>
        public float LagShare => _lagShare;
        /// <summary>Schedule of a leg: the drive at nominal speed plus the budget not given as lag.</summary>
        public float ScheduleSeconds(int leg, float meters, float nominalSpeed) =>
            meters / Mathf.Max(0.5f, nominalSpeed) + StopBudgetSeconds(leg) * (1f - _lagShare);
        public float FinalChaseSpeed(int leg) => _finalChaseSpeed.At(leg);
        public float PersecutorMercy(int leg) => leg < 1 ? 0f : Mathf.Clamp01(_persecutorMercy.At(leg));
        public float SacrificePower(int leg) => leg < 1 ? 1f : _sacrificePower.At(leg);

        public float BoilerDrain(int leg) => _boilerDrain.At(leg);
        public float HeatLoss(int leg) => _heatLoss.At(leg);

        public float PriceInflation(int station) => _priceInflation.At(station);
        public int Inflate(int price, int station) => Mathf.Max(0, Mathf.RoundToInt(price * PriceInflation(station)));
        public float RiskyLoot(int leg) => _riskyLoot.At(leg);

        public float OwlThreshold(int leg) => _owlThreshold.At(leg);
        public int OwlExtraAttacks(int leg) => _owlExtraAttacks.Steps(leg);
        public float HunterMinTension(int leg) => _hunterMinTension.At(leg);
        public float DogHerdSpacing(int leg) => _dogHerdSpacing.At(leg);
        public int DogHerdSizeDelta(int leg) => _dogHerdSizeDelta.Steps(leg);
        public float HunterRampStepSpeed(int leg) => _hunterRampStepSpeed.At(leg);
        public int FrostFieldBonus(int leg) => _frostFieldBonus.Steps(leg);

        public float LandmarkExtraDistance(int leg) => _landmarkExtraDistance.At(leg);
        public int LandmarkMaxCut(int leg) => _landmarkMaxCut.Steps(leg);
    }
}
