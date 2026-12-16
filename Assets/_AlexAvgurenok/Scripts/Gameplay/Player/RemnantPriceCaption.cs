using Avgurenok.API;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Under-crosshair line with the money value of the Remnant the local player is aiming at. On the leg it is the
    /// base value the item's RemnantPriceTag prints ("$30"); docked at a station it is what the altar pays
    /// right now ("$30 → $48 (+60%)"). Any other aimed IAimCaption (shop goods) shows its own text on this line.
    /// Same look as ContributorNotice, its own line and short hold, so it never fights the machine notices.
    /// Built by PlayerInteractor for the local owner.
    /// </summary>
    public class RemnantPriceCaption : ContributorNotice
    {
        private IRuntimeRegistry _registry;
        private IInteractionPredictor _predictor;
        private RemnantPayoutRate _rate;
        private StationDirector _stations;

        private Remnant _shownRemnant;
        private int _shownPercent;
        private bool _shownDocked;
        private string _text;

        public static string Format(int money) => MoneyText.Format(money);

        /// <summary>"$30 → $48 (+60%)": base value, what the altar pays at the current rate, the rate. Plain Format(base) at 0 %.</summary>
        public static string Format(int baseMoney, int paid, int percent) => percent == 0
            ? Format(baseMoney)
            : Loc.F("${0} → ${1} ({2}%)", baseMoney, paid, (percent > 0 ? "+" : "") + percent);

        /// <summary>A cursed Remnant reads "NAME  $N" over one line about its curse; a plain one keeps the price only.</summary>
        private static string AnomalyCaption(Remnant remnant, string price)
        {
            AnomalousRemnant anomaly = remnant.AnomalyView;
            if (!remnant.IsAnomalous || anomaly == null || anomaly.Settings == null) return price;
            AnomalySettingsSO.TypeSettings look = anomaly.Settings.For(remnant.Anomaly);
            return $"{Loc.T(look.Name)}  {price}\n{Loc.T(look.Effect)}";
        }

        protected override void Update()
        {
            if (_registry == null) ServiceLocator.TryResolve(out _registry);
            if (_registry != null)
            {
                if (_predictor == null) _registry.TryGetFirst(out _predictor);
                if (_rate == null) _registry.TryGetFirst(out _rate);
                if (_stations == null) _registry.TryGetFirst(out _stations);
            }

            if (_predictor != null && _predictor.Current.Interactable is Remnant remnant)
            {
                bool docked = _stations != null && _stations.Phase == StationPhase.Docked && _rate != null;
                int percent = docked ? _rate.Percent : 0;
                if (!ReferenceEquals(remnant, _shownRemnant) || docked != _shownDocked || percent != _shownPercent)
                {
                    _shownRemnant = remnant;
                    _shownDocked = docked;
                    _shownPercent = percent;
                    _text = docked ? Format(remnant.Money, _rate.Apply(remnant.Money), percent) : Format(remnant.Money);
                    _text = AnomalyCaption(remnant, _text);
                }
                Show(_text);
            }
            else
            {
                _shownRemnant = null;
                if (_predictor != null && _predictor.Current.Interactable is IAimCaption described)
                {
                    string caption = described.AimCaption;
                    if (!string.IsNullOrEmpty(caption)) Show(caption);
                }
            }

            base.Update();
        }
    }
}
