using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The crew's shared money: one balance for the whole team, bound to the run. Only the server changes it
    /// (Server_Add / Server_TrySpend); NGO replicates the value to every machine, late joiners included.
    /// Lives on RunSystems/Economy and is recreated with the run, so a restart begins at the starting balance
    /// without IGameSessionResettable. Found through IRuntimeRegistry.
    /// </summary>
    [RuntimeSingle]
    public class MoneyWallet : NetworkBehaviour, IRuntimable
    {
        [SerializeField, RequiredValue] private EconomySettingsSO _settings;

        private readonly NetworkVariable<int> _balance = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        // Money the altar has issued to the crew this run (Remnant sales only; refunds and debts do not count).
        private readonly NetworkVariable<int> _issuedTotal = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Altar income this run that counts toward Sovereigns (Server_Issue at StationIndex >= FirstCountedStation).
        // Cumulative, never lowered: every machine credits its own account with the growth it sees from its own spawn
        // on, so a late joiner's baseline is the value it spawns with (same NetworkObject as the stats recorder).
        private readonly NetworkVariable<int> _sovereignDollars = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private StationDirector _stations;

        public int Balance => _balance.Value;
        /// <summary>Every machine: altar dollars this run that count toward Sovereigns (see SovereignRules).</summary>
        public int SovereignDollars => _sovereignDollars.Value;
        /// <summary>Every machine: (previous, current) of SovereignDollars.</summary>
        public event Action<int, int> SovereignDollarsChanged;

        /// <summary>Altar income at this station counts toward Sovereigns (stations 0 and 1 do not: anti-farm).</summary>
        public static bool CountsForSovereigns(int stationIndex) => stationIndex >= SovereignRules.FirstCountedStation;
        /// <summary>Every machine: money issued for Remnants since the run began. Feeds the statistics.</summary>
        public int IssuedTotal => _issuedTotal.Value;
        public EconomySettingsSO Settings => _settings;

        /// <summary>Every machine: (previous, current) after the replicated balance changes.</summary>
        public event Action<int, int> BalanceChanged;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (IsServer) _balance.Value = _settings.StartingBalance;
            _balance.OnValueChanged += HandleBalanceChanged;
            _sovereignDollars.OnValueChanged += HandleSovereignDollarsChanged;
            _registry.Value.Register(this);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _balance.OnValueChanged -= HandleBalanceChanged;
            _sovereignDollars.OnValueChanged -= HandleSovereignDollarsChanged;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
        }

        /// <summary>Server: pays money in, clamped at the cap. Returns what was actually added.</summary>
        public int Server_Add(int amount, string reason)
        {
            if (!IsServer || !IsSpawned)
            {
                Debug.LogError($"[{nameof(MoneyWallet)}] Add({amount}, {reason}) outside the spawned server.", this);
                return 0;
            }
            if (amount <= 0) return 0;

            int before = _balance.Value;
            _balance.Value = (int)Math.Min((long)before + amount, _settings.MaxBalance);
            int added = _balance.Value - before;
            Debug.Log($"[{nameof(MoneyWallet)}] +{_settings.FormatAmount(added)} ({reason}): balance {_balance.Value}.", this);
            return added;
        }

        /// <summary>
        /// Server: altar income (Remnant sale, requisition reward). Like Server_Add, and the amount also counts as issued;
        /// from station FirstCountedStation on it also counts toward every crew member's Sovereigns.
        /// </summary>
        public int Server_Issue(int amount, string reason)
        {
            int added = Server_Add(amount, reason);
            if (amount <= 0 || !IsServer || !IsSpawned) return added;
            _issuedTotal.Value = (int)Math.Min((long)_issuedTotal.Value + amount, int.MaxValue);

            _stations ??= RunSystems.Find<StationDirector>(this);
            int station = _stations != null ? _stations.StationIndex : -1;
            if (CountsForSovereigns(station))
                _sovereignDollars.Value = (int)Math.Min((long)_sovereignDollars.Value + amount, int.MaxValue);
            return added;
        }

        /// <summary>Server: takes money out only if the crew has enough.</summary>
        public bool Server_TrySpend(int amount, string reason)
        {
            if (!IsServer || !IsSpawned)
            {
                Debug.LogError($"[{nameof(MoneyWallet)}] Spend({amount}, {reason}) outside the spawned server.", this);
                return false;
            }
            if (amount < 0 || amount > _balance.Value) return false;

            _balance.Value -= amount;
            Debug.Log($"[{nameof(MoneyWallet)}] -{_settings.FormatAmount(amount)} ({reason}): balance {_balance.Value}.", this);
            return true;
        }

        /// <summary>
        /// Server: a debt the crew can't refuse (death debt). May take the balance below zero, down to the settings floor;
        /// purchases stay refused until deposits pay it off. Returns what was actually charged.
        /// </summary>
        public int Server_Charge(int amount, string reason)
        {
            if (!IsServer || !IsSpawned)
            {
                Debug.LogError($"[{nameof(MoneyWallet)}] Charge({amount}, {reason}) outside the spawned server.", this);
                return 0;
            }
            if (amount <= 0) return 0;

            int before = _balance.Value;
            _balance.Value = (int)Math.Max((long)before - amount, _settings.MinBalance);
            int charged = before - _balance.Value;
            Debug.Log($"[{nameof(MoneyWallet)}] -{_settings.FormatAmount(charged)} debt ({reason}): balance {_balance.Value}.", this);
            return charged;
        }

        private void HandleBalanceChanged(int previous, int current) => BalanceChanged?.Invoke(previous, current);
        private void HandleSovereignDollarsChanged(int previous, int current) => SovereignDollarsChanged?.Invoke(previous, current);
    }
}
