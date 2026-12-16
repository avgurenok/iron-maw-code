using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Weather follows the Persecutor's gap to the TRAIN along the path, not any player's distance:
    /// the whole crew shares one storm, and it reads as "the thing is catching up with us". Writes
    /// PSXWeather.Storm, which drives tree wind and PSXSnowfall.
    /// Local and visual: every machine reads the replicated train and monster offsets and computes the same value.
    /// No monster (stations, before the first departure) = calm.
    /// </summary>
    [DefaultExecutionOrder(100)] // after the train and the monster have moved
    [RequireComponent(typeof(PSXWeather))]
    public partial class VoidWeatherDirector : MonoBehaviour
    {
        [Tooltip("Storm (0..1) by the monster's distance behind the train along the path, meters.")]
        [SerializeField] private AnimationCurve _stormByGap = new(
            new Keyframe(25f, 1f), new Keyframe(110f, 0.55f, -0.004f, -0.004f), new Keyframe(320f, 0f));

        [Tooltip("Seconds to cover ~63% of a rise toward a stronger storm.")]
        [SerializeField, Min(0.01f)] private float _riseSeconds = 3f;

        [Tooltip("Seconds to cover ~63% of a fall toward calm.")]
        [SerializeField, Min(0.01f)] private float _fallSeconds = 10f;

        [Tooltip("Max wind turn rate, degrees per second (smooths monster spawn/despawn flips).")]
        [SerializeField, Min(1f)] private float _windTurnDegPerSecond = 40f;

        private const float NoMonsterYaw = 180f; // toward world -Z

        /// <summary>Cheats (WeatherCheats): fixed storm value, NaN = follow the monster. Static, survives restarts.</summary>
        [AutoStaticsCleanup]
        public static float StormOverride { get; set; } = float.NaN;

        /// <summary>Last raw gap in meters (+inf with no monster), for cheat status.</summary>
        public float Gap { get; private set; } = float.PositiveInfinity;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private PSXWeather _weather;
        private TrainAuthority _train;
        private PersecutorMonster _monster;
        private VoidHorizon _horizon;
        private IDisposable _trainSubscription;
        private IDisposable _monsterSubscription;

        private void Awake() => _weather = GetComponent<PSXWeather>();

        private void Start()
        {
            _trainSubscription = _registry.Value.Slot<TrainAuthority>().Bind(t => { _train = t; return () => _train = null; });
            _monsterSubscription = _registry.Value.Slot<PersecutorMonster>().Bind(m =>
            {
                _monster = m;
                _horizon = m.GetComponent<VoidHorizon>();
                return () => { _monster = null; _horizon = null; };
            });
            _weather.Storm = 0f;
        }

        private void OnDestroy()
        {
            _trainSubscription?.Dispose();
            _monsterSubscription?.Dispose();
            if (_weather != null) _weather.Storm = 0f;
        }

        private void Update()
        {
            float target = TargetStorm();
            if (!float.IsNaN(StormOverride))
                target = Mathf.Clamp01(StormOverride);
            target = Mathf.Max(target, WeatherOverrides.StormFloor); // leg condition weather
            target *= 1f - Mathf.Clamp01(WeatherOverrides.StormCut);

            float current = _weather.Storm;
            float seconds = target > current ? _riseSeconds : _fallSeconds;
            _weather.Storm = Mathf.Lerp(current, target, 1f - Mathf.Exp(-Time.deltaTime / seconds));

            float yaw = Mathf.MoveTowardsAngle(_weather.WindYaw, TargetWindYaw(), _windTurnDegPerSecond * Time.deltaTime);
            _weather.WindYaw = yaw;
        }

        // Blows from the train toward the monster (against travel: it inhales the air); no monster = toward -Z.
        private float TargetWindYaw()
        {
            if (_train == null || _monster == null || !_monster.IsSpawned || _monster.Path == null) return NoMonsterYaw;
            Vector3 toMonster = _monster.Path.GetPosition(_monster.PathOffset) - _train.Path.GetPosition(_train.CurrentPathOffset);
            toMonster.y = 0f;
            if (toMonster.sqrMagnitude < 1f) return _weather.WindYaw;
            return Mathf.Atan2(toMonster.x, toMonster.z) * Mathf.Rad2Deg;
        }

        private float TargetStorm()
        {
            Gap = float.PositiveInfinity;
            if (_monster == null || !_monster.IsSpawned) return 0f;
            if (_monster.IsTrainDoomed) return 1f;
            if (_train == null) return 0f;

            // Gap stays the real value (cheat status shows the truth); only the storm reacts to the perceived one.
            Gap = Mathf.Max(0f, _train.CurrentPathOffset - _monster.PathOffset);
            float feltGap = _horizon != null ? _horizon.Perceive(Gap) : Gap;
            return Mathf.Clamp01(_stormByGap.Evaluate(feltGap));
        }
    }
}
