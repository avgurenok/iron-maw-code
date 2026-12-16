using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Root of the RunSystems network prefab: route (stations, schedule, leg loot), economy and monster directors
    /// for one run. Spawned next to the locomotive and despawned with it on restart, but a separate object, so
    /// the train prefab holds only the train. On clients the two spawn in any order: run systems get the train
    /// through <see cref="BindTrain"/> and must tolerate <see cref="Train"/> being null outside it.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    [DisallowMultipleComponent]
    public sealed class RunSystems : MonoBehaviour
    {
        private RuntimeSlot<TrainAuthority> _train;

        public TrainAuthority Train => _train != null ? _train.Value : null;
        public TrainPressureSystem Pressure { get; private set; }
        public TrainCrewCage CrewCage { get; private set; }
        public bool IsTrainBound => Train != null;

        private void Awake()
        {
            _train = ServiceLocator.Resolve<IRuntimeRegistry>().Slot<TrainAuthority>().AddTo(this);
            // First scope: the cached train parts are valid before any system's scope runs.
            _train.Bind(train =>
            {
                Pressure = train.GetComponent<TrainPressureSystem>();
                CrewCage = train.GetComponentInChildren<TrainCrewCage>(true);
                if (Pressure == null) Debug.LogError($"[{nameof(RunSystems)}] Train {train.name} has no TrainPressureSystem.", train);
                if (CrewCage == null) Debug.LogError($"[{nameof(RunSystems)}] Train {train.name} has no TrainCrewCage.", train);
                return () => { Pressure = null; CrewCage = null; };
            });
        }

        /// <summary>
        /// Runs <paramref name="onBound"/> for the train spawned on this machine (now, if it already is); the
        /// returned Action (may be null) runs when that train leaves or this run ends. Pressure/CrewCage are set inside.
        /// </summary>
        public void BindTrain(Func<TrainAuthority, Action> onBound) => _train.Bind(onBound);

        /// <summary>Another run system anywhere under this root; logs an error if the prefab lacks it.</summary>
        public T Require<T>(Component requester) where T : Component
        {
            T system = GetComponentInChildren<T>(true);
            if (system == null)
                Debug.LogError($"[{nameof(RunSystems)}] {requester.GetType().Name} needs {typeof(T).Name}, which is missing under {name}.", requester);
            return system;
        }

        /// <summary>The RunSystems root above <paramref name="system"/>; logs an error if it is not under one.</summary>
        public static RunSystems Of(Component system)
        {
            RunSystems run = system.GetComponentInParent<RunSystems>(true);
            if (run == null)
                Debug.LogError($"[{nameof(RunSystems)}] {system.GetType().Name} on {system.name} is not under a RunSystems root.", system);
            return run;
        }

        /// <summary>Shorthand for <c>Of(requester).Require&lt;T&gt;(requester)</c>; null (logged) when either is missing.</summary>
        public static T Find<T>(Component requester) where T : Component
        {
            RunSystems run = Of(requester);
            return run != null ? run.Require<T>(requester) : null;
        }
    }
}
