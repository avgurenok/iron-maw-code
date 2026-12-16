using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Crew losses per leg and revival at stations. Lives on RunSystems next to StationDirector and is
    /// recreated with the run, so a game restart resets the tally without IGameSessionResettable.
    ///
    /// Leg window: from full arrival at station k-1 (its dwell INCLUDED) to full arrival at station k.
    /// The dwell is included on purpose: dying at a station for meat from your own corpse and standing up alive
    /// at the next one is exactly the abuse the reward penalty must catch. Every death counts separately.
    ///
    /// On full arrival (Arriving -> Docked): first the window closes (deaths go to history, <see cref="GetLegDeaths"/>,
    /// current count resets), then all dead players revive via PlayerHealth.Server_Revive at the crew cage
    /// gathering point; the corpse stays. Tally before revive so revival can't erase a death from the window.
    ///
    /// Server writes, everyone reads (station board, RemnantRateDirector).
    ///
    /// Bodies: every death keeps a server-only record of its corpse. Dropping that exact corpse into an altar well
    /// (AltarIntake -> Server_TryReturnCorpse) marks the death returned: a death returned before its window closes
    /// never counts as outstanding, one returned while docked at the closing station lifts its penalty there.
    /// A corpse burnt for fuel or butchered can never be returned.
    /// </summary>
    public class CrewLossLedger : NetworkBehaviour, IRuntimable
    {
        private readonly NetworkVariable<byte> _currentLegDeaths = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>[i] = deaths of the leg closed by arrival at station i+1.</summary>
        private readonly NetworkList<byte> _closedLegDeaths = new(
            null, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly List<PlayerHealth> _watched = new();
        private readonly List<DeathRecord> _openRecords = new();
        private readonly List<DeathRecord> _closedRecords = new();

        private sealed class DeathRecord
        {
            public int Id;
            public ulong ClientId;
            public PlayerCorpse Corpse;
            public bool Returned;
        }
        private StationDirector _stations;
        private IDisposable _healthSubscription;
        private int _nextRecordId;

        /// <summary>Server: (death id, player) right after a death is recorded. Ids are unique per run.</summary>
        public event Action<int, PlayerHealth> OnDeathRecorded;

        /// <summary>Server: death id whose corpse came back to a well (open or just closed window).</summary>
        public event Action<int> OnCorpseReturned;

        /// <summary>Deaths in the current, not yet closed window.</summary>
        public int CurrentLegDeaths => _currentLegDeaths.Value;

        /// <summary>How many legs have been closed by arrival.</summary>
        public int ClosedLegCount => _closedLegDeaths.Count;

        /// <summary>Deaths of the leg closed by arrival at <paramref name="arrivalStation"/> (>= 1); -1 if none yet.</summary>
        public int GetLegDeaths(int arrivalStation)
        {
            int index = arrivalStation - 1;
            return index >= 0 && index < _closedLegDeaths.Count ? _closedLegDeaths[index] : -1;
        }

        /// <summary>Server: (arrival station, leg deaths), raised when the window closes, before revival.</summary>
        public event Action<int, int> OnLegClosed;

        /// <summary>Server: deaths of the window closed by the latest arrival whose corpses are not back yet.</summary>
        public int OutstandingClosedDeaths
        {
            get
            {
                int count = 0;
                foreach (DeathRecord record in _closedRecords)
                    if (!record.Returned) count++;
                return count;
            }
        }

        /// <summary>Server: a corpse of the window closed by the latest arrival came back (arg: deaths still outstanding).</summary>
        public event Action<int> OnClosedCorpseReturned;

        private void Awake() => _stations = RunSystems.Find<StationDirector>(this);

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _registry.Value.Register(this);
            if (!IsServer) return;

            _stations.OnPhaseChanged += HandlePhaseChanged;
            _healthSubscription = _registry.Value.Subscribe<PlayerHealth>(
                onAdd: h => { h.OnDied += HandleDied; h.OnCorpseSpawned += HandleCorpseSpawned; _watched.Add(h); },
                onRemove: h => { h.OnDied -= HandleDied; h.OnCorpseSpawned -= HandleCorpseSpawned; _watched.Remove(h); });
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);

            if (_stations != null) _stations.OnPhaseChanged -= HandlePhaseChanged;
            _healthSubscription?.Dispose();
            _healthSubscription = null;
            foreach (PlayerHealth health in _watched)
            {
                if (health == null) continue;
                health.OnDied -= HandleDied;
                health.OnCorpseSpawned -= HandleCorpseSpawned;
            }
            _watched.Clear();
            _openRecords.Clear();
            _closedRecords.Clear();
        }

        private void HandleDied(PlayerHealth health)
        {
            if (!IsServer || !IsSpawned) return;
            if (_currentLegDeaths.Value < byte.MaxValue) _currentLegDeaths.Value++;
            var record = new DeathRecord { Id = ++_nextRecordId, ClientId = health.OwnerClientId };
            _openRecords.Add(record);
            Debug.Log($"[{nameof(CrewLossLedger)}] Player {health.OwnerClientId} died ({health.DeathCause}) — " +
                      $"{_currentLegDeaths.Value} this leg.", this);
            OnDeathRecorded?.Invoke(record.Id, health);
        }

        // PlayerHealth spawns the corpse right after OnDied: it belongs to that player's newest record.
        private void HandleCorpseSpawned(PlayerHealth health, PlayerCorpse corpse)
        {
            for (int i = _openRecords.Count - 1; i >= 0; i--)
            {
                if (_openRecords[i].ClientId != health.OwnerClientId || _openRecords[i].Corpse != null) continue;
                _openRecords[i].Corpse = corpse;
                return;
            }
        }

        /// <summary>
        /// Server: the corpse went into an altar well. True if it belongs to a death of the open window or of the
        /// window closed by the latest arrival and was not returned yet.
        /// </summary>
        public bool Server_TryReturnCorpse(PlayerCorpse corpse)
        {
            if (!IsServer || corpse == null) return false;
            if (TryMarkReturned(_openRecords, corpse, out int id))
            {
                Debug.Log($"[{nameof(CrewLossLedger)}] Corpse of player {corpse.DeadClientId} returned before its leg closed.", this);
                OnCorpseReturned?.Invoke(id);
                return true;
            }
            if (!TryMarkReturned(_closedRecords, corpse, out id)) return false;

            int outstanding = OutstandingClosedDeaths;
            Debug.Log($"[{nameof(CrewLossLedger)}] Corpse of player {corpse.DeadClientId} returned: {outstanding} death(s) still outstanding.", this);
            OnCorpseReturned?.Invoke(id);
            OnClosedCorpseReturned?.Invoke(outstanding);
            return true;
        }

        private static bool TryMarkReturned(List<DeathRecord> records, PlayerCorpse corpse, out int id)
        {
            foreach (DeathRecord record in records)
            {
                if (record.Returned || record.Corpse != corpse) continue;
                record.Returned = true;
                id = record.Id;
                return true;
            }
            id = 0;
            return false;
        }

        private void HandlePhaseChanged(StationPhase phase, int station)
        {
            // Docked only follows Arriving: the starting dwell is the initial value and raises no event.
            if (!IsServer || !IsSpawned || phase != StationPhase.Docked) return;

            int deaths = _currentLegDeaths.Value;
            _closedLegDeaths.Add((byte)deaths);
            _currentLegDeaths.Value = 0;
            _closedRecords.Clear();
            _closedRecords.AddRange(_openRecords);
            _openRecords.Clear();
            Debug.Log($"[{nameof(CrewLossLedger)}] Arrived at station {station}: {deaths} operator death(s) on the leg.", this);
            OnLegClosed?.Invoke(station, deaths);

            Server_ReviveTheDead();
        }

        private void Server_ReviveTheDead()
        {
            foreach (PlayerHealth health in _registry.Value.GetAll<PlayerHealth>())
            {
                if (health == null || !health.IsSpawned || !health.IsDead) continue;
                Debug.Log($"[{nameof(CrewLossLedger)}] Reviving player {health.OwnerClientId} at the station.", this);
                health.Server_Revive();
            }
        }
    }
}
