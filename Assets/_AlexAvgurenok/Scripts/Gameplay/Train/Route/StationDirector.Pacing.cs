using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Leg pacing (LegPacing): the server ticks it from the exact leg progress and crew deaths and replicates the
    /// tension in 1 % steps. The phase is derived on every machine from the replicated leg progress.
    /// </summary>
    public partial class StationDirector
    {
        private const byte TensionSteps = 100;

        /// <summary>Leg tension in percent (0..100), published only when it changes.</summary>
        private readonly NetworkVariable<byte> _tension = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        [NonSerialized] private LegPacing _pacing;
        [NonSerialized] private LegPacingSettings _fallbackPacing;
        private CrewLossLedger _ledger;
        private float _serverLegProgress;
        private int _pacingDeaths;

        /// <summary>Every machine. Difficulty by leg number (null = per-system defaults).</summary>
        public RouteDifficultySO Difficulty => _legRules != null ? _legRules.Difficulty : null;

        /// <summary>Leg pacing tuning (shared by all legs).</summary>
        public LegPacingSettings PacingSettings => _legRules != null ? _legRules.Pacing : _fallbackPacing ??= new LegPacingSettings();

        /// <summary>Every machine. Leg tension 0..1 (0 outside a leg).</summary>
        public float Tension => _phase.Value == StationPhase.Cruising ? _tension.Value / (float)TensionSteps : 0f;

        /// <summary>Every machine. Dramatic phase of the current leg, from the replicated progress.</summary>
        public LegPacingPhase PacingPhase =>
            _phase.Value == StationPhase.Cruising && TryGetLegProgress(out float progress)
                ? PacingSettings.PhaseAt(progress)
                : LegPacingPhase.None;

        /// <summary>Server: exact tension 0..1 (0 outside a leg).</summary>
        public float Server_Tension => _phase.Value == StationPhase.Cruising && _pacing != null ? _pacing.Tension : 0f;

        /// <summary>Server: exact share of the leg covered, 0..1 (1 while arriving and docked).</summary>
        public float Server_LegProgress => _serverLegProgress;

        /// <summary>Server: the pacing phase from the exact progress (no 1 % lag).</summary>
        public LegPacingPhase Server_PacingPhase =>
            _phase.Value == StationPhase.Cruising ? PacingSettings.PhaseAt(_serverLegProgress) : LegPacingPhase.None;

        private void ServerBeginLegPacing()
        {
            _pacing ??= new LegPacing(PacingSettings);
            _ledger ??= RunSystems.Find<CrewLossLedger>(this);
            _pacing.BeginLeg();
            _pacingDeaths = _ledger != null ? _ledger.CurrentLegDeaths : 0;
            PublishTension(_pacing.Tension);
        }

        private void ServerTickPacing(float dt)
        {
            if (_phase.Value != StationPhase.Cruising || _pacing == null)
            {
                PublishTension(0f);
                return;
            }

            int deaths = _ledger != null ? _ledger.CurrentLegDeaths : 0;
            for (; _pacingDeaths < deaths; _pacingDeaths++) _pacing.OnCrewDeath();
            PublishTension(_pacing.Tick(_serverLegProgress, dt));
        }

        private void PublishTension(float tension)
        {
            var value = (byte)Mathf.RoundToInt(Mathf.Clamp01(tension) * TensionSteps);
            if (_tension.Value != value) _tension.Value = value;
        }
    }
}
