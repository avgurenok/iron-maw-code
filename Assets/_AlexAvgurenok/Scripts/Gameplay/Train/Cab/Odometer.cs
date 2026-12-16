using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Cab drum odometer showing TrainAuthority.TraveledDistance (a high-water mark, so reversing never turns the drums).
    /// Works like a mechanical counter: the lowest drum turns continuously, each higher one rolls one digit over the
    /// last unit before a carry, and the display wraps past 999 999 indefinitely.
    /// Drums are 10-sided (36 degrees per digit), the FBX pose shows "0", and _drums go from lowest to highest digit.
    /// </summary>
    public class Odometer : MonoBehaviour
    {
        [Header("References")]
        [Tooltip("Empty: found in parents or via the registry.")]
        [SerializeField] private TrainAuthority _trainAuthority;
        [Tooltip("Drums from the lowest digit to the highest.")]
        [SerializeField] private Transform[] _drums = Array.Empty<Transform>();

        [Header("Drum Geometry")]
        [Tooltip("Drum rotation axis in its LOCAL space.")]
        [SerializeField] private Vector3 _localAxis = Vector3.right;
        [Tooltip("Degrees per digit (10 faces = 36). The sign sets the roll direction.")]
        [SerializeField] private float _degreesPerDigit = 36f;
        [Tooltip("Extra rotation (degrees) from the model pose at which the window shows \"0\".")]
        [SerializeField] private float _zeroAngle;

        [Header("Counting")]
        [Tooltip("Meters per unit of the lowest drum. 1 counts meters, 1000 counts kilometers.")]
        [SerializeField, Min(0.001f)] private float _metersPerCount = 1f;
        [Tooltip("Catch-up rate of the reading (1/s). Network and fixed ticks arrive in steps; " +
                 "the drum smooths them but still never goes backward.")]
        [SerializeField, Range(1f, 60f)] private float _catchUpRate = 12f;

        private const int DigitsPerDrum = 10;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private IDisposable _authoritySubscription;

        private Quaternion[] _restRotations = Array.Empty<Quaternion>();
        private double _shownCount;
        private bool _snapped;

        /// <summary>Displayed value in count units (meters by default), not truncated to the drum count.</summary>
        public double ShownCount => _shownCount;

        private void Awake()
        {
            _restRotations = new Quaternion[_drums.Length];
            for (int i = 0; i < _drums.Length; i++)
                if (_drums[i] != null) _restRotations[i] = _drums[i].localRotation;

            ApplyDrums(0d);
        }

        private void Start()
        {
            if (_trainAuthority == null) _trainAuthority = GetComponentInParent<TrainAuthority>();
            if (_trainAuthority != null) return;

            _authoritySubscription = _registry.Value.Slot<TrainAuthority>().Bind(train =>
            {
                _trainAuthority = train;
                _snapped = false;
                return () => _trainAuthority = null;
            });
        }

        private void OnDestroy() => _authoritySubscription?.Dispose();

        private void Update()
        {
            if (_trainAuthority == null || !_trainAuthority.IsSpawned) return;

            double target = _trainAuthority.TraveledDistance / (double)_metersPerCount;

            // Late join / first frame: jump straight to the value instead of rolling up from zero.
            if (!_snapped)
            {
                _shownCount = target;
                _snapped = true;
            }
            else if (target > _shownCount)
            {
                _shownCount += (target - _shownCount) * TrainSpringMath.ExpSmoothFactor(_catchUpRate, Time.deltaTime);
            }

            ApplyDrums(_shownCount);
        }

        private void ApplyDrums(double count)
        {
            double place = 1d; // 10^i
            for (int i = 0; i < _drums.Length; i++, place *= DigitsPerDrum)
            {
                if (_drums[i] == null) continue;

                float digit = (float)DrumPosition(count, place);
                _drums[i].localRotation = _restRotations[i]
                    * Quaternion.AngleAxis(_zeroAngle + digit * _degreesPerDigit, _localAxis);
            }
        }

        /// <summary>
        /// Position of the drum for digit place (1, 10, 100...) in digits, 0..10 fractional.
        /// Higher drums show the whole digit plus a carry over the last unit of the lower digits. Shared with StationAltarCounter.
        /// </summary>
        internal static double DrumPosition(double count, double place)
        {
            if (place <= 1d) return Repeat(count);

            double whole = Math.Floor(count / place);
            double below = count - whole * place;           // what the lower drums show
            double carry = Math.Max(0d, below - (place - 1d)); // 0..1 over the last unit
            return Repeat(whole + carry);
        }

        private static double Repeat(double digits) =>
            digits - Math.Floor(digits / DigitsPerDrum) * DigitsPerDrum;
    }
}
