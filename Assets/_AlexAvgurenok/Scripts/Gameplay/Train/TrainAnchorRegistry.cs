using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Resolves TrainCarAnchor.AnchorId ↔ Transform locally on each machine. NOT synced —
    /// every client independently collects the same TrainCarAnchor components from the
    /// same scene in the same deterministic child order (GetComponentsInChildren order is
    /// stable for an unchanged hierarchy), so the same physical anchor gets the same Id
    /// on host and every client without ever sending the mapping itself over the network.
    ///
    /// Only IDs (a single byte) travel over NetworkVariables — see TrainRelativeSync/
    /// TrainPassenger, which resolve the byte back to a Transform via this registry.
    /// One instance per TrainAuthority — built once in Awake, immutable afterward (anchors
    /// are static scene geometry, never spawned/destroyed at runtime).
    /// </summary>
    [DefaultExecutionOrder(-40)]
    public class TrainAnchorRegistry : MonoBehaviour, IRuntimable
    {
        [SerializeField, RequiredValue] private TrainAuthority _train;

        private TrainCarAnchor[] _anchorsById;

        /// <summary>Sentinel meaning "no anchor" — distinct from any valid array index.</summary>
        public const byte NoAnchor = byte.MaxValue;


        private Lazy<IRuntimeRegistry> _registry = new(() =>
        ServiceLocator.Resolve<IRuntimeRegistry>());


        private void Awake()
        {
            if (_train == null) _train = GetComponentInParent<TrainAuthority>();

            TrainCarAnchor[] found = GetComponentsInChildren<TrainCarAnchor>(includeInactive: false);
            if (found.Length >= NoAnchor)
                Debug.LogError(
                    $"[TrainAnchorRegistry] '{name}': {found.Length} anchors found, " +
                    $"max supported is {NoAnchor - 1} (byte Id, {NoAnchor} reserved as NoAnchor).", this);

            _anchorsById = found;
            for (int i = 0; i < _anchorsById.Length; i++)
                _anchorsById[i].AnchorId = (byte)i;

            _registry.Value.Register(this);
        }

        private void OnDestroy()
        {
            _registry.Value.Unregister(this);
        }

        /// <summary>Resolves an Id back to its Transform, or null if out of range / NoAnchor.</summary>
        public Transform Resolve(byte anchorId)
        {
            if (anchorId == NoAnchor || _anchorsById == null || anchorId >= _anchorsById.Length)
                return null;
            return _anchorsById[anchorId].transform;
        }

    }
}