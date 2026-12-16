using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The altar's payout coefficient for Remnants, in whole percent: +20 means a 10-money item pays 12.
    /// Server writes (Server_SetPercent), everyone reads; shown on the altar CRT (AltarRateScreen).
    /// What moves it (the deathless streak) is decided elsewhere; this class only holds and applies it.
    /// Lives on RunSystems/Economy next to MoneyWallet, so a new run starts at 0 %.
    /// </summary>
    [RequireComponent(typeof(MoneyWallet))]
    public class RemnantPayoutRate : NetworkBehaviour, IRuntimable
    {
        private readonly NetworkVariable<short> _percent = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private MoneyWallet _wallet;

        // The streak was broken by bodies not yet in a well (the screen blinks red at 0 %), not just a fresh run.
        private readonly NetworkVariable<bool> _streakLost = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public int Percent => _percent.Value;
        public bool StreakLost => _streakLost.Value;

        /// <summary>Every machine: (previous, current) percent; also raised with (current, current) when StreakLost flips.</summary>
        public event Action<int, int> PercentChanged;

        private void Awake() => _wallet = GetComponent<MoneyWallet>();

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _percent.OnValueChanged += HandleChanged;
            _streakLost.OnValueChanged += HandleLostChanged;
            _registry.Value.Register(this);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _percent.OnValueChanged -= HandleChanged;
            _streakLost.OnValueChanged -= HandleLostChanged;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
        }

        /// <summary>Server: sets the coefficient, clamped to the settings range.</summary>
        public void Server_SetPercent(int percent, string reason, bool streakLost = false)
        {
            if (!IsServer || !IsSpawned)
            {
                Debug.LogError($"[{nameof(RemnantPayoutRate)}] SetPercent({percent}, {reason}) outside the spawned server.", this);
                return;
            }

            EconomySettingsSO settings = _wallet.Settings;
            short clamped = (short)Mathf.Clamp(percent, settings.MinRatePercent, settings.MaxRatePercent);
            _streakLost.Value = streakLost;
            if (clamped == _percent.Value) return;
            _percent.Value = clamped;
            Debug.Log($"[{nameof(RemnantPayoutRate)}] Payout rate {Format(clamped)} ({reason}).", this);
        }

        /// <summary>Money for a base value at the current rate, rounded to the nearest whole money.</summary>
        public int Apply(int baseMoney) => Mathf.Max(0, Mathf.RoundToInt(baseMoney * (1f + _percent.Value / 100f)));

        /// <summary>Screen text, always 5 characters: "+020%", "-100%", "+000%".</summary>
        public static string Format(int percent) => $"{(percent < 0 ? '-' : '+')}{Mathf.Min(Mathf.Abs(percent), 999):000}%";

        private void HandleChanged(short previous, short current) => PercentChanged?.Invoke(previous, current);

        private void HandleLostChanged(bool previous, bool current) => PercentChanged?.Invoke(_percent.Value, _percent.Value);
    }
}
