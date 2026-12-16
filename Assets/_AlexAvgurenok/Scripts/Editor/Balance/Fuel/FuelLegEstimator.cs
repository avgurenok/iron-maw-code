using System;
using System.Collections.Generic;
using Avgurenok.Gameplay;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>Snapshot of the boiler, motion and route numbers the leg estimate needs (Locomotive.prefab + legs).</summary>
    public struct FuelMathInputs
    {
        public float MaxPressure, OverflowCapacity, CriticalThreshold, StartingPressure;
        public float BaseDrain, ThrottleDrainMultiplier, IdleDrainFraction;
        public float NominalSpeed, NominalPressure, BoostMultiplier;
        public float MediumThrottle, MaxThrottle;
        public float DepartSpeed, ApproachSpeed;
        public LegSchedule Legs;
        /// <summary>Leg lengths from leg 1, schedules and the cold drain multiplier (Settings/Route/RouteDifficulty.asset).</summary>
        public RouteDifficultySO Difficulty;
        /// <summary>Where the leg schedule came from (loaded scene, parsed Game.unity, or code defaults).</summary>
        public string LegsSource;
    }

    /// <summary>Play-style assumptions of the estimate. Not game data: they live in the window and the report header.</summary>
    [Serializable]
    public struct FuelAssumptions
    {
        [Tooltip("Gauge value the crew keeps while cruising; 0 = the prefab's nominal pressure (lowest for full speed).")]
        public float CruisePressure;
        [Tooltip("Share of the cruise distance driven at MAX; the rest at MEDIUM.")]
        public float MaxShare;
        [Tooltip("Meters of each leg the station autopilot drives with the boiler on hold (departure + arrival).")]
        public float StationOverheadMeters;
        public int LegCount;

        public static FuelAssumptions Default => new()
        {
            CruisePressure = 0f,
            MaxShare = 0.25f,
            StationOverheadMeters = 240f,
            LegCount = 8,
        };

        public float EffectiveCruise(in FuelMathInputs i) =>
            CruisePressure > 0f ? Mathf.Min(CruisePressure, i.MaxPressure) : i.NominalPressure;
    }

    /// <summary>Steady cruise at one lever position.</summary>
    public readonly struct ThrottleProfile
    {
        public readonly float Throttle, Speed, Drain;

        public ThrottleProfile(float throttle, float speed, float drain)
        {
            Throttle = throttle;
            Speed = speed;
            Drain = drain;
        }

        /// <summary>Pressure per meter; infinite when the train can't move.</summary>
        public float FuelPerMeter => Speed > 0.001f ? Drain / Speed : float.PositiveInfinity;
    }

    public struct LegEstimate
    {
        public int Index;
        public float Meters, Jitter, CruiseMeters, ScheduleSeconds;
        public float MediumFuel, MaxFuel, MixFuel;
        public float MediumSeconds, MaxSeconds, MixSeconds;
        /// <summary>Pressure to feed on this leg at the mix: leg 0 also pays raising the boiler from the start to cruise.</summary>
        public float MixFeed;
        /// <summary>Schedule minus the mix's travel time (station overhead included). Negative = late.</summary>
        public float MixSlackSeconds;
    }

    /// <summary>
    /// Steady-state fuel estimate per leg from the same formulas the game runs (TrainPressureSystem.PassiveDrain /
    /// ThrottleDrain, TrainAuthority.BoilerSpeed). Ignores cold start, the horn, overfeeding and Persecutor stops:
    /// a balance compass, not a simulation.
    /// </summary>
    public static class FuelLegEstimator
    {
        public static ThrottleProfile Profile(in FuelMathInputs i, float throttle, float cruisePressure)
        {
            float speed = TrainAuthority.BoilerSpeed(i.NominalSpeed, i.NominalPressure, i.BoostMultiplier, cruisePressure, throttle);
            float drain = TrainPressureSystem.PassiveDrain(throttle, i.BaseDrain, i.IdleDrainFraction)
                          + TrainPressureSystem.ThrottleDrain(throttle, i.ThrottleDrainMultiplier);
            return new ThrottleProfile(throttle, speed, drain);
        }

        /// <summary>Stop-to-stop meters of a leg without the random jitter (RailroadGenerator.LegTargetMeters' nominal).</summary>
        public static float NominalMeters(in FuelMathInputs i, int index)
        {
            if (index <= 0 || i.Difficulty == null) return i.Legs.TutorialMeters;
            return Mathf.Clamp(i.Difficulty.LegMeters(index), i.Legs.MinMeters, Mathf.Max(i.Legs.MinMeters, i.Legs.MaxMeters));
        }

        public static List<LegEstimate> Estimate(in FuelMathInputs i, in FuelAssumptions a)
        {
            float cruisePressure = a.EffectiveCruise(i);
            ThrottleProfile medium = Profile(i, i.MediumThrottle, cruisePressure);
            ThrottleProfile max = Profile(i, i.MaxThrottle, cruisePressure);
            float share = Mathf.Clamp01(a.MaxShare);
            float autopilotSpeed = Mathf.Max(0.5f, (i.DepartSpeed + i.ApproachSpeed) * 0.5f);

            var result = new List<LegEstimate>(a.LegCount);
            for (int leg = 0; leg < Mathf.Max(1, a.LegCount); leg++)
            {
                float meters = NominalMeters(i, leg);
                // Route difficulty: later legs are colder, the boiler drains faster.
                float cold = i.Difficulty != null ? i.Difficulty.BoilerDrain(leg) : 1f;
                float cruise = Mathf.Max(0f, meters - a.StationOverheadMeters);
                float overheadSeconds = Mathf.Min(meters, a.StationOverheadMeters) / autopilotSpeed;

                var e = new LegEstimate
                {
                    Index = leg,
                    Meters = meters,
                    Jitter = leg >= 2 ? i.Legs.JitterMeters : 0f,
                    CruiseMeters = cruise,
                    // Same formula as StationDirector.ScheduleSecondsFor.
                    ScheduleSeconds = i.Difficulty != null ? i.Difficulty.ScheduleSeconds(leg, meters, i.NominalSpeed) : 0f,
                    MediumFuel = cruise * medium.FuelPerMeter * cold,
                    MaxFuel = cruise * max.FuelPerMeter * cold,
                    MediumSeconds = SecondsFor(cruise, medium),
                    MaxSeconds = SecondsFor(cruise, max),
                };
                e.MixFuel = cruise * ((1f - share) * medium.FuelPerMeter + share * max.FuelPerMeter) * cold;
                e.MixSeconds = (1f - share) * SecondsFor(cruise, medium) + share * SecondsFor(cruise, max);
                // The boiler holds at stations, so whatever is left carries over: only leg 0 pays the climb to cruise.
                e.MixFeed = e.MixFuel + (leg == 0 ? Mathf.Max(0f, cruisePressure - i.StartingPressure) : 0f);
                e.MixSlackSeconds = e.ScheduleSeconds - (e.MixSeconds + overheadSeconds);
                result.Add(e);
            }
            return result;
        }

        private static float SecondsFor(float meters, ThrottleProfile p) =>
            p.Speed > 0.001f ? meters / p.Speed : float.PositiveInfinity;
    }
}
