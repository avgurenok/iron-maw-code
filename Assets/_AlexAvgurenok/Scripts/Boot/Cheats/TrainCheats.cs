using Avgurenok.API;
using Avgurenok.Gameplay;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// Locomotive: boiler, speed, leg timer. Host only. Flags are system statics, so they survive
    /// in-place restarts and locomotive recreation.
    /// </summary>
    public class TrainCheats : CheatModule
    {
        public override string Title => "Train";

        /// <summary>The boiler holds itself at 90% so no fuel is needed.</summary>
        public bool InfiniteFuel
        {
            get => TrainPressureSystem.Server_CheatInfiniteFuel;
            set
            {
                if (value == TrainPressureSystem.Server_CheatInfiniteFuel || !Gate(nameof(InfiniteFuel))) return;
                TrainPressureSystem.Server_CheatInfiniteFuel = value;
                Log($"Infinite fuel {(value ? "ON" : "OFF")}");
            }
        }

        /// <summary>Cruise speed multiplier on a leg (1 is normal). Station arrival stays on autopilot.</summary>
        public float SpeedMultiplier
        {
            get => TrainAuthority.Server_CheatSpeedMultiplier;
            set
            {
                value = Mathf.Clamp(value, 0f, 20f);
                if (Mathf.Approximately(value, TrainAuthority.Server_CheatSpeedMultiplier) || !Gate(nameof(SpeedMultiplier))) return;
                TrainAuthority.Server_CheatSpeedMultiplier = value;
                Log($"Speed ×{value:0.##}");
            }
        }

        /// <summary>Sets boiler pressure now (0..MaxPressure; above that overflows up to the valve).</summary>
        public void SetPressure(float pressure)
        {
            if (!Gate(nameof(SetPressure)) || !TryPressure(out TrainPressureSystem system)) return;
            system.Server_SetPressure(pressure);
        }

        /// <summary>Fills the boiler to 90%.</summary>
        public void FillBoiler()
        {
            if (TryPressureQuiet(out TrainPressureSystem system)) SetPressure(system.MaxPressure * 0.9f);
            else SetPressure(0f); // SetPressure logs the refusal itself
        }

        /// <summary>Throttle: -1 full stop, 0 neutral, 1 full ahead.</summary>
        public void SetThrottle(float throttle)
        {
            if (!Gate(nameof(SetThrottle)) || !TryPressure(out TrainPressureSystem system)) return;
            system.Server_SetThrottle(throttle);
        }

        /// <summary>Freezes or resumes the leg timer (no lateness accumulates while frozen).</summary>
        public void PauseTimer(bool pause)
        {
            if (!Gate(nameof(PauseTimer)) || !TryFind(nameof(PauseTimer), out TrainArrivalTimer timer)) return;
            if (pause) timer.Server_Pause();
            else timer.Server_Resume();
        }

        /// <summary>Leaves the current station (or starts the session at the first one) without the lever hold and dwell.</summary>
        public void Depart()
        {
            if (!Gate(nameof(Depart)) || !TryTrain(out TrainAuthority train)) return;
            if (TryStations(out StationDirector stations) && stations.Server_CheatDepart())
                Log("Departure queued: leaves once docked, the station is built and the train is stopped");
            else
                Refuse(nameof(Depart), "no station director on the server.");
        }

        /// <summary>Skips legs: the train jumps to just short of the next station's entry gate and arrives normally.</summary>
        public void SkipLegs(int legs)
        {
            if (!Gate(nameof(SkipLegs)) || !TryTrain(out TrainAuthority train)) return;
            string reason = null;
            if (TryStations(out StationDirector stations) && stations.Server_CheatSkipLegs(legs, out reason))
                Log($"Skipping {legs} leg(s)");
            else
                Refuse(nameof(SkipLegs), reason ?? "no station director.");
        }

        private bool _parking;

        /// <summary>
        /// Photo/playtest setup in one call: gets the train cruising (departs / docks first when needed), places it at a
        /// leg fraction, then freezes it hard (speed x0.0001, leg timer paused) so it neither coasts nor docks.
        /// Undo with train.normal + train.timer resume.
        /// </summary>
        public void Park(float legFraction, int skipLegs = 0)
        {
            if (!Gate(nameof(Park)) || !TryTrain(out TrainAuthority _)) return;
            if (_parking) { Refuse(nameof(Park), "already parking."); return; }
            ParkAsync(Mathf.Clamp01(legFraction), Mathf.Max(0, skipLegs)).Forget();
        }

        private async UniTaskVoid ParkAsync(float fraction, int skipLegs)
        {
            _parking = true;
            try
            {
                if (!TryStations(out StationDirector stations)) { Log("park: no station director."); return; }
                float deadline = Time.unscaledTime + 120f;
                InfiniteFuel = true;
                SpeedMultiplier = 4f;
                SetThrottle(1f);
                // State machine: Docked -> depart (retried: a depart right at docking can be dropped), Departing/Arriving ->
                // keep rushing, Cruising -> warp (refused while the phase is still settling, so retry until it takes).
                if (skipLegs > 0)
                {
                    // Reach station N first (skip jumps to its gate, the train docks by itself), THEN cruise the next leg.
                    SkipLegs(skipLegs);
                    while (!(stations.StationIndex >= skipLegs && stations.Phase == StationPhase.Docked))
                    {
                        if (Time.unscaledTime > deadline) { Debug.LogWarning($"[Cheats/Train] park: never docked at station {skipLegs} ({Status()})."); return; }
                        await UniTask.Delay(500, DelayType.UnscaledDeltaTime);
                    }
                }
                bool placed = false;
                while (!placed)
                {
                    if (Time.unscaledTime > deadline) { Debug.LogWarning($"[Cheats/Train] park: gave up after 120 s ({Status()})."); return; }
                    if (stations.Phase == StationPhase.Docked) Depart();
                    else if (stations.Phase == StationPhase.Cruising && stations.Server_CheatWarp(0f, fraction, out _)) placed = true;
                    if (!placed) await UniTask.Delay(1000, DelayType.UnscaledDeltaTime);
                }
                await UniTask.Delay(300, DelayType.UnscaledDeltaTime);
                PauseTimer(true);
                SetThrottle(0f);
                SpeedMultiplier = 0.0001f;
                Log($"PARKED at leg fraction {fraction:0.00}: {Status()}");
            }
            finally { _parking = false; }
        }

        /// <summary>Moves a cruising train along its path (negative = back) or to a leg fraction (0..1, when >= 0).</summary>
        public void Warp(float meters, float legFraction = -1f)
        {
            if (!Gate(nameof(Warp)) || !TryTrain(out TrainAuthority train)) return;
            string reason = null;
            if (TryStations(out StationDirector stations) && stations.Server_CheatWarp(meters, legFraction, out reason))
                Log($"Warped to offset {train.ServerPathOffset:F0}");
            else
                Refuse(nameof(Warp), reason ?? "no station director.");
        }

        public override string Status()
        {
            if (!TryTrain(out TrainAuthority train) || !ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return string.Empty;

            string text = $"speed={train.CurrentSpeed:F1} offset={train.CurrentPathOffset:F0}";
            if (TryStations(out StationDirector stations))
                text += $" phase={stations.Phase} station={stations.StationIndex}";
            if (train.TryGetComponent(out TrainPressureSystem pressure))
                text += $" pressure={pressure.CurrentPressure:F0}/{pressure.MaxPressure:F0} {pressure.CurrentZone} throttle={pressure.NormalizedThrottle:+0.00;-0.00}";
            if (registry.TryGetFirst(out TrainArrivalTimer timer))
                text += $" timer={timer.State} left={timer.RemainingSeconds:F0}s";
            return text + $" fuel∞={InfiniteFuel} ×{SpeedMultiplier:0.##}";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "fuel", "[on|off]", "infinite fuel (boiler holds 90%)", a => $"infinite fuel={InfiniteFuel = a.Bool(0, InfiniteFuel)}");
            Command(console, "speed", "<multiplier>", "cruise speed multiplier, 1 = normal", a => $"×{SpeedMultiplier = a.Float(0)}");
            Command(console, "pressure", "<value>", "set boiler pressure now", a => { SetPressure(a.Float(0)); return null; });
            Command(console, "fill", "boiler to 90%", FillBoiler);
            Command(console, "throttle", "<-1..1>", "set throttle lever", a => { SetThrottle(a.Float(0)); return null; });
            Command(console, "timer", "[pause|resume]", "freeze leg timer",
                a => { PauseTimer(a.String(0, "pause").ToLowerInvariant() != "resume"); return null; });
            // Race to the next station: fuel, full throttle, x4.
            Command(console, "rush", "infinite fuel + full throttle + speed ×4", () =>
            {
                InfiniteFuel = true;
                SpeedMultiplier = 4f;
                SetThrottle(1f);
            });
            Command(console, "depart", "leave the station now (also starts the session at the first one)", Depart);
            Command(console, "skip", "[legs=1]", "jump to the next station's gate (departs first if docked), arrives normally",
                a => { SkipLegs(Mathf.Max(1, (int)a.Float(0, 1f))); return null; });
            Command(console, "park", "[0..1] [skipLegs]", "ASYNC (~20-40 s): [skip N legs, dock], cruise the next leg to the fraction (default 0.5) and freeze the train there (speed x0.0001, timer paused); undo: train.normal; train.timer resume",
                a => { Park(a.Float(0, 0.5f), a.Int(1, 0)); return "parking started: wait until status shows phase=Cruising and speed~0"; });
            Command(console, "warp", "<meters>", "move along the leg, negative = back (cruising only)", a => { Warp(a.Float(0)); return null; });
            Command(console, "leg", "<0..1>", "place the train at a fraction of the leg (cruising only)", a => { Warp(0f, Mathf.Clamp01(a.Float(0))); return null; });
            Command(console, "normal", "fuel/speed cheats off", () =>
            {
                InfiniteFuel = false;
                SpeedMultiplier = 1f;
            });
        }

        private bool TryPressure(out TrainPressureSystem system)
        {
            if (TryPressureQuiet(out system)) return true;
            Refuse(nameof(TrainPressureSystem), "no spawned locomotive.");
            return false;
        }

        private static bool TryPressureQuiet(out TrainPressureSystem system)
        {
            system = null;
            return TryTrain(out TrainAuthority train) && train.TryGetComponent(out system);
        }

        internal static bool TryTrain(out TrainAuthority train)
        {
            train = null;
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return false;
            foreach (TrainAuthority candidate in registry.GetAll<TrainAuthority>())
                if (candidate != null && candidate.IsSpawned) { train = candidate; return true; }
            return false;
        }

        /// <summary>The run's StationDirector (on RunSystems, not on the train).</summary>
        internal static bool TryStations(out StationDirector stations)
        {
            stations = null;
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return false;
            foreach (StationDirector candidate in registry.GetAll<StationDirector>())
                if (candidate != null && candidate.IsSpawned) { stations = candidate; return true; }
            return false;
        }

        private bool TryFind<T>(string command, out T component) where T : class, IRuntimable
        {
            component = null;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out component)) return true;
            Refuse(command, $"{typeof(T).Name} is not in the scene.");
            return false;
        }
    }
}
