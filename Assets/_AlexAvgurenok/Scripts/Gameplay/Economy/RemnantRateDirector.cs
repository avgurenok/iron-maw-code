using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server: sets the Remnant payout rate of each station on arrival (CrewLossLedger.OnLegClosed) from the
    /// deathless-leg streak (RemnantRateRules): each deathless leg banks a gain for the run, a death only withholds the
    /// leg's gain and restarts the streak. "Cycle of greed": once every body of the leg is back in a well, the leg counts
    /// as deathless after all (gain banked, streak kept). Burning a teammate for fuel throws that chance away.
    /// The money fine (DeathDebtDirector) is never returned. Recreated with the run.
    /// </summary>
    [RequireComponent(typeof(RemnantPayoutRate))]
    public class RemnantRateDirector : NetworkBehaviour
    {
        private RemnantPayoutRate _rate;
        private CrewLossLedger _ledger;
        private EconomySettingsSO _settings;

        private int _streak;
        private int _streakIfAllReturned;
        // Banked streak percent: only ever grows during a run.
        private int _banked;
        // This station's gain: banked on arrival, or withheld until every body of the leg is returned.
        private int _gain;
        private bool _gainWithheld;
        private int _station = -1;
        private int _outstanding;
        // Requisition bonuses: permanent for the run, outside the streak.
        private int _permanent;

        /// <summary>Server: deathless legs in a row as currently counted.</summary>
        public int Streak => _streak;
        /// <summary>Server: banked streak percent (deaths never lower it).</summary>
        public int Server_Banked => _banked;
        /// <summary>Server: payout rate % earned by filled requisitions; deaths never reset it.</summary>
        public int Server_PermanentBonus => _permanent;

        /// <summary>Server: adds a permanent payout rate term and applies it at once.</summary>
        public void Server_AddPermanentBonus(int percent, string reason)
        {
            if (!IsServer) return;
            _permanent += percent;
            Apply($"{reason}: permanent +{_permanent}%, streak {_streak}");
        }

        /// <summary>Server: the rate terms the arrival now beginning will get, given the deaths of the leg (the fax prints them).</summary>
        public RateBreakdown Server_PreviewArrival(int legDeaths)
        {
            if (legDeaths != 0) return RemnantRateRules.Breakdown(_settings, 0, 0, _banked, _permanent);
            int gain = RemnantRateRules.LegGain(_settings, _streak + 1);
            return RemnantRateRules.Breakdown(_settings, _streak + 1, gain, _banked + gain, _permanent);
        }

        /// <summary>Server: what the next arrival pays if the leg stays deathless.</summary>
        public RateBreakdown Server_PreviewNextLeg()
        {
            int gain = RemnantRateRules.LegGain(_settings, _streak + 1);
            return RemnantRateRules.Breakdown(_settings, _streak + 1, gain, _banked + gain, _permanent);
        }

        private void Awake()
        {
            _rate = GetComponent<RemnantPayoutRate>();
            _ledger = RunSystems.Find<CrewLossLedger>(this);
            _settings = GetComponent<MoneyWallet>().Settings;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (!IsServer) return;
            _ledger.OnLegClosed += HandleLegClosed;
            _ledger.OnClosedCorpseReturned += HandleCorpseReturned;
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _ledger.OnLegClosed -= HandleLegClosed;
            _ledger.OnClosedCorpseReturned -= HandleCorpseReturned;
        }

        private void HandleLegClosed(int station, int deaths)
        {
            _station = station;
            int outstanding = _ledger.OutstandingClosedDeaths;
            _outstanding = outstanding;
            _streakIfAllReturned = _streak + 1;
            _gain = RemnantRateRules.LegGain(_settings, _streakIfAllReturned);
            _gainWithheld = outstanding != 0;
            if (_gainWithheld) _streak = 0;
            else
            {
                _streak = _streakIfAllReturned;
                _banked += _gain;
            }
            Apply($"arrival at station {station}: {deaths} death(s), {outstanding} outstanding, " +
                               $"streak {_streak}, gain {(_gainWithheld ? 0 : _gain)}%, banked {_banked}%");
        }

        private void HandleCorpseReturned(int outstanding)
        {
            _outstanding = outstanding;
            if (outstanding == 0 && _gainWithheld)
            {
                _gainWithheld = false;
                _streak = _streakIfAllReturned;
                _banked += _gain;
            }
            Apply($"corpse returned at station {_station}: {outstanding} outstanding, streak {_streak}, banked {_banked}%");
        }

        private void Apply(string reason) =>
            _rate.Server_SetPercent(RemnantRateRules.Percent(_settings, _banked, _permanent), reason, streakLost: _outstanding > 0);
    }
}
