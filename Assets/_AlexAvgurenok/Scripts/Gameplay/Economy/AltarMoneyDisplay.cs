using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Shows the crew's money on a station altar's drums. Binds to whichever MoneyWallet is registered (the
    /// train's; a restart swaps it): jumps to the balance on bind, rolls on every change.
    /// </summary>
    [RequireComponent(typeof(StationAltarCounter))]
    public class AltarMoneyDisplay : MonoBehaviour
    {
        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private StationAltarCounter _counter;
        private MoneyWallet _wallet;
        private IDisposable _subscription;

        private void Awake() => _counter = GetComponent<StationAltarCounter>();

        private void OnEnable() => _subscription = _registry.Value.Subscribe<MoneyWallet>(Bind, Unbind);

        private void OnDisable()
        {
            _subscription?.Dispose();
            _subscription = null;
            Unbind(_wallet);
        }

        private void Bind(MoneyWallet wallet)
        {
            Unbind(_wallet);
            _wallet = wallet;
            _wallet.BalanceChanged += HandleBalanceChanged;
            _counter.SetValue(_wallet.Balance, instant: true);
        }

        private void Unbind(MoneyWallet wallet)
        {
            if (wallet == null || wallet != _wallet) return;
            _wallet.BalanceChanged -= HandleBalanceChanged;
            _wallet = null;
        }

        private void HandleBalanceChanged(int previous, int current) => _counter.SetValue(current);
    }
}
