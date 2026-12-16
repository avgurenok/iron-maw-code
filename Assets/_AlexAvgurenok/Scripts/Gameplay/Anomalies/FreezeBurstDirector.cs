using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One per scene. Plays the cosmetic freeze burst for any system that froze something
    /// (FrostAnomalyZone, TrailHunter).
    /// The burst used to be a per-anomaly component with its own 6-object pool of ParticleSystems and
    /// AudioSources; with 181 anomalies that was ~1300 idle sources and a top Audio.Thread cost.
    /// Now there is one pool per scene and sound goes through AudioManager's SourcePool.
    ///
    /// Particles FOLLOW the victim (it may be carried by the train or running), driven from
    /// LateUpdate in a single pass that exits early when nothing is playing.
    /// Sound deliberately does not follow: AudioManager has its own train-space binding, and
    /// per-frame moving sources are exactly the Audio.Thread cost we removed.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    [DisallowMultipleComponent]
    public class FreezeBurstDirector : NetworkBehaviour, IRuntimable
    {
        [Header("Prefab")]
        [Tooltip("ParticleSystem only. Any AudioSource on the prefab is ignored; sound goes through AudioManager.")]
        [SerializeField, RequiredValue] private GameObject _burstPrefab;

        [Header("Audio")]
        [Tooltip("Freeze clip, registered in AudioLibrarySO as a regular SFX. None = silent burst.")]
        [SerializeField] private SFXType _burstSfx = SFXType.FreezeBurst0;

        [SerializeField, Range(0f, 1f)] private float _burstVolume = 0.9f;

        [Tooltip("Full volume within this distance.")]
        [SerializeField, Min(0.01f)] private float _minDistance = 4f;

        [Tooltip("Silent beyond this distance. Linear rolloff.")]
        [SerializeField, Min(0.02f)] private float _maxDistance = 60f;

        [Header("Pool")]
        [Tooltip("One pool for the whole scene. 8 comfortably covers 4 players plus a few items at once.")]
        [SerializeField, Range(1, 32)] private int _poolSize = 8;

        [Tooltip("Distance (m) beyond which the burst is not played on THIS machine at all. Fog hides particles past ~60 m, so save the pool slot.")]
        [SerializeField, Min(1f)] private float _visualCullDistance = 70f;

        private ParticleSystem[] _pool;

        /// Target each pool slot follows. null = slot is free.
        private Transform[] _followTargets;

        /// Time.time when the slot's burst is done. A timer rather than IsAlive, which can return false
        /// on the Play() frame before particles simulate and would kill the slot immediately.
        private float[] _followUntil;

        /// Busy slot count, so LateUpdate can exit early on the vast majority of frames.
        private int _activeFollowers;

        /// Prefab duration + max startLifetime, computed once when the pool is built.
        private float _burstLifetime = 3f;

        private Transform _poolRoot;
        private int _cursor;

        private readonly System.Lazy<IAudioWriteService> _audio =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private readonly System.Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private void Awake()
        {
            InitPool();
            _runtimeRegistry.Value.Register(this);
        }

        public override void OnDestroy()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                registry.Unregister(this);

            if (_poolRoot != null) Destroy(_poolRoot.gameObject);
            base.OnDestroy();
        }

        private void InitPool()
        {
            if (_burstPrefab == null) return;

            // Pool lives at the scene root so the effect never depends on another object's lifetime.
            _poolRoot = new GameObject("FreezeBurstPool").transform;
            _pool = new ParticleSystem[_poolSize];
            _followTargets = new Transform[_poolSize];
            _followUntil = new float[_poolSize];

            for (int i = 0; i < _poolSize; i++)
            {
                GameObject root = Instantiate(_burstPrefab, _poolRoot);
                root.SetActive(false);

                var particles = root.GetComponent<ParticleSystem>();
                if (particles == null)
                    Debug.LogWarning($"[{nameof(FreezeBurstDirector)}] Prefab has no ParticleSystem!", root);

                // Mute any leftover AudioSource so it can't double the AudioManager sound.
                if (root.TryGetComponent(out AudioSource legacySource))
                {
                    legacySource.playOnAwake = false;
                    legacySource.enabled = false;
                }

                _pool[i] = particles;

                if (i == 0 && particles != null)
                {
                    ParticleSystem.MainModule main = particles.main;
                    _burstLifetime = Mathf.Max(0.5f, main.duration + main.startLifetime.constantMax);
                }
            }
        }

        /// <summary>
        /// Server-only entry point: the server decides freezes, so it announces them.
        /// </summary>
        public void Server_PlayBurst(ulong victimNetworkObjectId)
        {
            if (!IsSpawned || !IsServer) return;
            PlayFreezeBurstRpc(victimNetworkObjectId);
        }

        /// <summary>
        /// Resolves the director via IRuntimeRegistry so callers don't need to know how it is found.
        /// </summary>
        public static bool TryResolve(IRuntimeRegistry registry, out FreezeBurstDirector director)
            => registry.TryGetFirst(out director);

        /// <summary>
        /// Cosmetic only; freeze state replicates separately. InvokePermission = Server is explicit
        /// (NGO defaults to Everyone), otherwise any client could trigger bursts on arbitrary ids.
        /// </summary>
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void PlayFreezeBurstRpc(ulong victimNetworkObjectId)
        {
            Transform victim = ResolveVictimTransform(victimNetworkObjectId);
            if (victim == null) return;

            Vector3 position = victim.position;

            // Cull before taking a slot: a far burst must not evict a visible one from the shared pool.
            if (!IsWithinEarshot(position)) return;

            PlayParticles(victim);

            if (_burstSfx != SFXType.None)
            {
                // No following: SourcePool binds to train space only inside the train, which is what we want.
                var rolloff = new SFXRolloff(_minDistance, _maxDistance, AudioRolloffMode.Linear);
                _audio.Value.PlaySFX(_burstSfx, position, _burstVolume, rolloff);
            }
        }

        private void PlayParticles(Transform victim)
        {
            if (_pool == null || _pool.Length == 0) return;

            int slot = _cursor;
            _cursor = (_cursor + 1) % _pool.Length;

            ParticleSystem candidate = _pool[slot];
            if (candidate == null) return;

            GameObject root = candidate.gameObject;
            root.transform.position = victim.position;
            root.SetActive(true);

            candidate.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            candidate.Play();

            // ReferenceEquals: a destroyed Transform == null in Unity, which would desync the busy count.
            if (ReferenceEquals(_followTargets[slot], null)) _activeFollowers++;

            _followTargets[slot] = victim;
            _followUntil[slot] = Time.time + _burstLifetime;
        }

        /// <summary>
        /// Moves busy slots to their victims. LateUpdate so the train physics chain has already moved
        /// the player; otherwise the cloud lags one frame behind.
        /// ⚠️ The prefab simulates in Local space so emitted particles move too; in World space only the emitter would follow.
        /// </summary>
        private void LateUpdate()
        {
            if (_activeFollowers == 0) return;

            float now = Time.time;

            for (int i = 0; i < _followTargets.Length; i++)
            {
                Transform target = _followTargets[i];
                if (ReferenceEquals(target, null)) continue;

                ParticleSystem particles = _pool[i];
                bool expired = now >= _followUntil[i];

                // Victim gone: leave the cloud in place to finish and free the slot.
                if (expired || target == null || particles == null)
                {
                    _followTargets[i] = null;
                    _activeFollowers--;

                    if (expired && particles != null) particles.gameObject.SetActive(false);
                    continue;
                }

                particles.transform.position = target.position;
            }
        }

        /// <summary>
        /// Whether ANY locally known player is within cull distance, so a far-away freeze doesn't
        /// burn a pool slot on the host.
        /// </summary>
        private bool IsWithinEarshot(Vector3 position)
        {
            float sqrCull = _visualCullDistance * _visualCullDistance;
            bool anyPlayer = false;

            foreach (PlayerComponentsContainer player in _runtimeRegistry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (player == null) continue;
                anyPlayer = true;
                if ((player.transform.position - position).sqrMagnitude <= sqrCull) return true;
            }

            // No players registered yet (early scene start): don't cull.
            return !anyPlayer;
        }

        private static Transform ResolveVictimTransform(ulong networkObjectId)
        {
            if (NetworkManager.Singleton == null) return null;
            NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(networkObjectId, out NetworkObject netObj);
            return netObj != null ? netObj.transform : null;
        }
    }
}
