using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Top-right line with the crew's money (the same number as the altar drums), shown only while the train is
    /// docked at a station. Its own line, refreshed every frame from the replicated wallet.
    /// Built by PlayerInteractor for the local owner.
    /// </summary>
    public class MoneyBalanceCaption : ContributorNotice
    {
        private static readonly Vector2 CornerMargin = new(6f, 6f);

        private IRuntimeRegistry _registry;
        private MoneyWallet _wallet;
        private StationDirector _stations;
        private int _shownBalance = -1;
        private string _text;

        protected override Vector2 ScreenAnchor => new(1f, 1f);
        protected override Vector2 EdgeMargin => CornerMargin;

        protected override void Update()
        {
            if (_registry == null) ServiceLocator.TryResolve(out _registry);
            if (_registry != null)
            {
                if (_wallet == null) _registry.TryGetFirst(out _wallet);
                if (_stations == null) _registry.TryGetFirst(out _stations);
            }

            if (_wallet != null && _stations != null && _stations.Phase == StationPhase.Docked)
            {
                if (_wallet.Balance != _shownBalance)
                {
                    _shownBalance = _wallet.Balance;
                    _text = MoneyText.Format(_shownBalance);
                }
                Show(_text);
            }
            base.Update();
        }
    }
}
