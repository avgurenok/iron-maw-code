using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Tuning of how much sleep food buys from the Persecutor (on PersecutorFeeding).</summary>
    [Serializable]
    public class PersecutorAppetiteSettings
    {
        [Tooltip("Sleep bought by one loose meat piece, s.")]
        [SerializeField, Min(0f)] private float _secondsPerPiece = 5f;
        [Tooltip("Sleep bought per meat piece still in a whole body, s. A clean body (4 pieces) = 4 x this: clearly more than " +
                 "4 loose pieces, so butchering before feeding is a loss.")]
        [SerializeField, Min(0f)] private float _secondsPerBodyPiece = 7.5f;
        [Tooltip("Each meal already paid for on this leg multiplies the next one's worth by this (diminishing returns).")]
        [SerializeField, Range(0f, 1f)] private float _repeatFactor = 0.7f;
        [Tooltip("Most sleep food can buy on one leg, s. Anything eaten past it is eaten for nothing.")]
        [SerializeField, Min(0f)] private float _maxSecondsPerLeg = 60f;
        [Tooltip("A meal worth less than this buys nothing (no 0.3 s naps), s.")]
        [SerializeField, Min(0f)] private float _minMealSeconds = 1f;

        public float SecondsPerPiece => _secondsPerPiece;
        public float SecondsPerBodyPiece => _secondsPerBodyPiece;
        public float RepeatFactor => _repeatFactor;
        public float MaxSecondsPerLeg => _maxSecondsPerLeg;
        public float MinMealSeconds => _minMealSeconds;
    }

    /// <summary>
    /// The Persecutor's appetite for one leg (the monster lives one leg, so it starts fresh with it). Pure: decides how many
    /// seconds of sleep a meal buys. Anti-stall: every paid meal makes the next one worth less (x RepeatFactor), and the leg
    /// total is capped, so 40 pieces dropped along the track buy about as much as three, and the excess is eaten for nothing.
    /// </summary>
    public sealed class PersecutorAppetite
    {
        private readonly PersecutorAppetiteSettings _settings;

        public PersecutorAppetite(PersecutorAppetiteSettings settings) =>
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        /// <summary>Meals that bought sleep on this leg.</summary>
        public int PaidMeals { get; private set; }

        /// <summary>Meals eaten for nothing (cap reached, not hungry, too small).</summary>
        public int FreeMeals { get; private set; }

        /// <summary>Sleep bought on this leg so far, s.</summary>
        public float SecondsBought { get; private set; }

        public float SecondsLeft => Mathf.Max(0f, _settings.MaxSecondsPerLeg - SecondsBought);

        /// <summary>Full worth of a meal before diminishing returns and the cap, s.</summary>
        public float BaseWorth(int meatPieces, bool wholeBody) =>
            Mathf.Max(0, meatPieces) * (wholeBody ? _settings.SecondsPerBodyPiece : _settings.SecondsPerPiece);

        /// <summary>
        /// Eats a meal: returns the sleep it buys (0 = eaten for nothing) and books it. <paramref name="hungry"/> false
        /// (the monster can't be put to sleep right now) eats it for nothing and does not count it.
        /// </summary>
        public float Eat(int meatPieces, bool wholeBody, bool hungry)
        {
            float worth = BaseWorth(meatPieces, wholeBody) * Mathf.Pow(_settings.RepeatFactor, PaidMeals);
            worth = Mathf.Min(worth, SecondsLeft);
            if (!hungry || worth < _settings.MinMealSeconds || worth <= 0f)
            {
                FreeMeals++;
                return 0f;
            }

            PaidMeals++;
            SecondsBought += worth;
            return worth;
        }
    }
}
