using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The locomotive in the Persecutor's grip. Decides nothing; it only presents what the server
    /// (PersecutorMonster) decided, identically on every machine.
    ///   Hug: the model (Body_Pivot) shakes harder as the devour timer nears; root and colliders
    ///   stay put so passengers don't jitter.
    ///   Devour: TrainRigidCarFollower is disabled and the root follows TryGetDevourPose(StateTime),
    ///   carrying everything attached. The server destroys the train at the end of the timeline.
    /// Order -450: after TrainRigidCarFollower (-500), before passengers (50).
    /// </summary>
    [DefaultExecutionOrder(-450)]
    [RequireComponent(typeof(TrainAuthority))]
    public class TrainDevourMotion : MonoBehaviour
    {
        [Tooltip("What to shake during the hug: the visual model, not the root.")]
        [SerializeField] private Transform _shakeTarget;
        [SerializeField, Min(0f)] private float _maxShakeOffset = 0.12f;
        [SerializeField, Min(0f)] private float _maxShakeAngle = 2.2f;
        [Tooltip("Shake position changes per second: jerky steps, not smooth vibration.")]
        [SerializeField, Min(1f)] private float _shakeSteps = 14f;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private IDisposable _subscription;
        private PersecutorMonster _monster;
        private TrainRigidCarFollower _follower;

        private Vector3 _shakeRestPosition;
        private Quaternion _shakeRestRotation;
        private bool _shaking;
        private bool _detached;

        private void Awake()
        {
            _follower = GetComponent<TrainRigidCarFollower>();
            if (_shakeTarget == null) _shakeTarget = transform.Find("Cowcatcher/Body_Pivot");
            if (_shakeTarget != null)
            {
                _shakeRestPosition = _shakeTarget.localPosition;
                _shakeRestRotation = _shakeTarget.localRotation;
            }
        }

        private void Start()
        {
            _subscription = _registry.Value.Slot<PersecutorMonster>().Bind(m => { _monster = m; return () => _monster = null; });
        }

        private void OnDestroy() => _subscription?.Dispose();

        private void Update()
        {
            PersecutorMonster monster = _monster;
            PersecutorState state = monster != null ? monster.State : PersecutorState.Lurk;

            if (monster != null && state == PersecutorState.Devour)
            {
                Detach();
                float t = monster.StateTime;
                monster.TryGetDevourPose(t, out Vector3 position, out Quaternion rotation, out float scale);
                transform.SetPositionAndRotation(position, rotation);
                transform.localScale = Vector3.one * scale;
                Shake(1f - Mathf.Clamp01(t / 3f), t);
                return;
            }

            if (_detached) return; // Devoured: the train is despawning, don't put it back on the rails

            if (monster != null && state == PersecutorState.Hug)
            {
                float grip = monster.GripProgress;
                Shake(0.15f + 0.85f * grip * grip, monster.StateTime);
            }
            else
            {
                StopShake();
            }
        }

        private void Detach()
        {
            if (_detached) return;
            _detached = true;
            if (_follower != null) _follower.enabled = false;
        }

        private void Shake(float intensity, float time)
        {
            if (_shakeTarget == null) return;
            _shaking = true;
            // Time-stepped hash noise instead of Random, so every machine shows the same shake.
            float step = Mathf.Floor(time * _shakeSteps);
            Vector3 offset = new Vector3(Noise(step, 1), Noise(step, 2) * 0.5f, Noise(step, 3)) * (_maxShakeOffset * intensity);
            Vector3 euler = new Vector3(Noise(step, 4), Noise(step, 5) * 0.4f, Noise(step, 6)) * (_maxShakeAngle * intensity);
            _shakeTarget.localPosition = _shakeRestPosition + offset;
            _shakeTarget.localRotation = _shakeRestRotation * Quaternion.Euler(euler);
        }

        private void StopShake()
        {
            if (!_shaking || _shakeTarget == null) return;
            _shaking = false;
            _shakeTarget.localPosition = _shakeRestPosition;
            _shakeTarget.localRotation = _shakeRestRotation;
        }

        private static float Noise(float step, int channel)
        {
            unchecked
            {
                uint x = (uint)(int)step * 747796405u + (uint)channel * 2891336453u;
                x ^= x >> 16;
                x *= 2246822519u;
                x ^= x >> 13;
                return (x & 0xFFFF) / 32767.5f - 1f;
            }
        }
    }
}
