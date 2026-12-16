using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server: every crew death charges the wallet a death debt at once (EconomySettingsSO.DeathDebt of the current leg),
    /// whatever the cause: a body stripped of meat and left in the cold is still a lost Contributor. The balance may go
    /// negative and the debt follows the crew from station to station, so selling at a later altar dodges nothing.
    /// The fine is final: returning the corpse to a well only lifts RemnantRateDirector's rate penalty, never the fine.
    /// </summary>
    [RequireComponent(typeof(MoneyWallet))]
    public class DeathDebtDirector : NetworkBehaviour
    {
        // Money actually charged, by the leg (StationIndex) the death happened on.
        private readonly Dictionary<int, int> _finesByLeg = new();
        private MoneyWallet _wallet;
        private CrewLossLedger _ledger;
        private StationDirector _stations;

        /// <summary>Server: money fined for deaths on the leg that departed <paramref name="leg"/>.</summary>
        public int Server_LegFines(int leg) => _finesByLeg.TryGetValue(leg, out int fines) ? fines : 0;

        private void Awake()
        {
            _wallet = GetComponent<MoneyWallet>();
            _ledger = RunSystems.Find<CrewLossLedger>(this);
            _stations = RunSystems.Find<StationDirector>(this);
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (!IsServer) return;
            _ledger.OnDeathRecorded += HandleDeath;
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _ledger.OnDeathRecorded -= HandleDeath;
            _finesByLeg.Clear();
        }

        private void HandleDeath(int deathId, PlayerHealth health)
        {
            int leg = _stations.StationIndex;
            int debt = _wallet.Settings.DeathDebt(leg);
            int charged = _wallet.Server_Charge(debt, $"death of player {health.OwnerClientId} ({health.DeathCause}) on leg {leg}");
            if (charged <= 0) return;
            _finesByLeg[leg] = Server_LegFines(leg) + charged;
        }
    }
}
