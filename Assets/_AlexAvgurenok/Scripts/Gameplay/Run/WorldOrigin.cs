using System;
using System.Collections.Generic;
using Avgurenok.API;
using Unity.Netcode;
using Unity.Netcode.Components;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Floating origin. The route runs along +Z for tens of km; at z 22 km a float step is 2 mm and skinned bones
    /// visibly shake. While the train is Docked (entry gate sealed, crew inside the station, everything behind
    /// unloaded) the host shifts the whole world by <c>delta</c> (a multiple of <see cref="_snapMeters"/>) so the
    /// station sits near (0,0,0).
    ///
    /// Every machine applies the same delta in one step (<see cref="Apply"/>): every root object of every loaded
    /// scene and DontDestroyOnLoad moves, rigidbodies are teleported, owned NetworkTransforms teleport, then
    /// <see cref="Shifted"/> lets systems fix their cached world positions (<see cref="Subscribe"/>).
    /// <see cref="LocalOffset"/> = sum of all deltas: shifted world = unshifted world + LocalOffset, so seeded or
    /// hashed world positions use <c>pos - LocalOffset</c>.
    /// </summary>
    [RuntimeSingle]
    [DefaultExecutionOrder(-900)] // LateUpdate fixes remote NTs before anything reads their poses
    public sealed partial class WorldOrigin : NetworkBehaviour, IRuntimable
    {
        [Tooltip("Rebase at docking when the train is farther than this from (0,0,0) horizontally, meters.")]
        [SerializeField, Min(100f)] private float _rebaseThreshold = 2000f;
        [Tooltip("The shift is a multiple of this, meters (keeps 32 m scatter cells and world-space patterns aligned).")]
        [SerializeField, Min(32f)] private float _snapMeters = 1024f;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly NetworkVariable<Vector3> _offset = new(
            Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private struct RemoteGuard { public Vector3 Delta, Expected; public float Until; }

        /// <summary>How long a remote NT may wait for its owner's post-shift teleport, seconds (covers ~2 s RTT).</summary>
        private const float GuardSeconds = 3f;

        private readonly Dictionary<NetworkTransform, RemoteGuard> _guards = new();
        private readonly List<NetworkTransform> _guardKeys = new();
        private readonly List<GameObject> _roots = new();
        private readonly List<Rigidbody> _bodies = new();
        private readonly List<Rigidbody> _tmpBodies = new();
        private readonly List<ParticleSystem> _particles = new();
        private readonly List<ParticleSystem> _tmpParticles = new();
        private readonly List<TrailRenderer> _trails = new();
        private readonly List<TrailRenderer> _tmpTrails = new();
        private ParticleSystem.Particle[] _particleBuffer = Array.Empty<ParticleSystem.Particle>();
        private StationDirector _stations;
        private Scene _dontDestroyScene;

        /// <summary>Sum of all applied shifts on this machine: shifted world = unshifted world + Offset.</summary>
        public Vector3 LocalOffset { get; private set; }

        /// <summary>Count of shifts applied on this machine; RPCs carrying world positions can tag it.</summary>
        public int Epoch { get; private set; }

        [AutoStaticsCleanup] private static Vector3 _totalShift;

        /// <summary>
        /// Sum of every shift ever applied on this machine (despawn un-shifts, so it returns to its pre-run value).
        /// Exact catch-up for per-instance caches that must tell a rebase from a teleport: store it next to the
        /// cached position, then add <c>TotalShift - stored</c> before use (TrainPassenger, TrainRelativeSync).
        /// </summary>
        public static Vector3 TotalShift => _totalShift;

        /// <summary>
        /// World position -> shared (unshifted) frame for the network. Every world Vector3 in a NetworkVariable or
        /// RPC travels in the shared frame and is read back with <see cref="FromShared"/>: each machine converts
        /// with its own offset, so the order of the rebase RPC vs NetVar/RPC delivery never matters (no epochs).
        /// </summary>
        public static Vector3 ToShared(Vector3 world) => world - _totalShift;

        /// <summary>Shared (unshifted) network position -> this machine's world position. See <see cref="ToShared"/>.</summary>
        public static Vector3 FromShared(Vector3 shared) => shared + _totalShift;

        [AutoStaticsCleanup] private static float _lastShiftTime = float.NegativeInfinity;

        /// <summary>
        /// True for <see cref="SettleSeconds"/> after a rebase on this machine. Server checks that compare two live
        /// world positions (one may still be the peer's pre-shift pose) skip rejecting inside this window.
        /// </summary>
        public static bool RecentlyShifted => Time.unscaledTime - _lastShiftTime < SettleSeconds;

        public const float SettleSeconds = 1f;

        /// <summary>
        /// A per-frame world move this long is a rebase or a teleport, never motion (the train does under 1 m per
        /// frame). Velocity estimators that should ignore both reseed on it instead of subscribing to <see cref="Shifted"/>.
        /// Never use it where a teleport must still carry something (train riders: use <see cref="TotalShift"/>).
        /// </summary>
        public const float JumpMeters = 100f;

        public static bool IsJump(Vector3 frameDelta) => frameDelta.sqrMagnitude > JumpMeters * JumpMeters;

        /// <summary>After every object moved by delta (same frame, every machine): fix cached world positions.</summary>
        public event Action<Vector3> Shifted;

        /// <summary>
        /// Runs <paramref name="onShift"/>(delta) on every rebase while <paramref name="owner"/> lives
        /// (follows the current run's WorldOrigin). Null in edit mode (world previews never shift).
        /// </summary>
        public static IDisposable Subscribe(Component owner, Action<Vector3> onShift)
        {
            if (!Application.isPlaying) return null;
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry))
            {
                Debug.LogError($"[{nameof(WorldOrigin)}] {owner.GetType().Name} on {owner.name} subscribed before IRuntimeRegistry exists: it won't follow rebases.", owner);
                return null;
            }
            return registry.Slot<WorldOrigin>().Bind(origin =>
            {
                origin.Shifted += onShift;
                return () => origin.Shifted -= onShift;
            }).AddTo(owner);
        }

        private void Awake() => _stations = RunSystems.Find<StationDirector>(this);

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _registry.Value.Register(this);
            if (IsServer && _stations != null) _stations.OnPhaseChanged += HandlePhaseChanged;
            if (!IsServer && _offset.Value != Vector3.zero)
                Debug.LogError($"[{nameof(WorldOrigin)}] Joined after a rebase (offset {_offset.Value}): late join is not supported yet, the world is misplaced.", this);
        }

        public override void OnNetworkDespawn()
        {
            if (_stations != null) _stations.OnPhaseChanged -= HandlePhaseChanged;
            // Run end / in-place restart: scene objects outside the rebuilt world (Game.unity roots, DDOL) must be
            // back in the unshifted frame the next run generates in. Before Unregister, so subscribers still hear it.
            if (LocalOffset != Vector3.zero)
            {
                try { Apply(-LocalOffset); }
                catch (Exception e)
                {
                    Debug.LogError($"[{nameof(WorldOrigin)}] Un-shift by {-LocalOffset} at despawn failed: the next run may start misplaced.", this);
                    Debug.LogException(e, this);
                }
            }
            _registry.Value.Unregister(this);
            base.OnNetworkDespawn();
        }

        private void HandlePhaseChanged(StationPhase phase, int station)
        {
            if (phase != StationPhase.Docked) return;
            RunSystems run = RunSystems.Of(this);
            TrainAuthority train = run != null ? run.Train : null;
            if (train == null) return;

            Vector3 p = train.transform.position;
            if (new Vector2(p.x, p.z).magnitude < _rebaseThreshold) return;
            Server_Rebase(SnapDelta(p));
        }

        /// <summary>Shift that brings <paramref name="worldPosition"/> nearest to the origin in whole snap steps (XZ only).</summary>
        public Vector3 SnapDelta(Vector3 worldPosition) => new(
            -Mathf.Round(worldPosition.x / _snapMeters) * _snapMeters, 0f,
            -Mathf.Round(worldPosition.z / _snapMeters) * _snapMeters);

        /// <summary>Host: shift the world by <paramref name="delta"/> on every machine. Call only while Docked.</summary>
        public void Server_Rebase(Vector3 delta)
        {
            if (!IsServer)
            {
                Debug.LogError($"[{nameof(WorldOrigin)}] Server_Rebase called on a client.", this);
                return;
            }
            if (delta == Vector3.zero) return;
            _offset.Value += delta;
            RebaseRpc(delta);
        }

        // DeferLocal: the host applies it at the same point of its frame as clients do (message processing,
        // before FixedUpdate/Update), not in the middle of whatever Update called Server_Rebase.
        [Rpc(SendTo.ClientsAndHost, DeferLocal = true, InvokePermission = RpcInvokePermission.Server)]
        private void RebaseRpc(Vector3 delta) => Apply(delta);

        private void Apply(Vector3 delta)
        {
            float started = Time.realtimeSinceStartup;
            int roots = ShiftRoots(delta);
            int fxPoints = ShiftWorldSpaceFx(delta);

            // autoSyncTransforms is off: push the moved transforms into PhysX, then re-place bodies through
            // rb.position so interpolated ones don't render a frame lerped from the old pose and kinematic
            // MovePosition (train) doesn't sweep the whole distance.
            Physics.SyncTransforms();
            foreach (Rigidbody body in _bodies)
                if (body != null) body.position = body.transform.position;
            _bodies.Clear();

            int teleported = TeleportOwnedTransforms();
            int guarded = GuardRemoteTransforms(delta);

            LocalOffset += delta;
            _totalShift += delta;
            _lastShiftTime = Time.unscaledTime;
            Epoch++;
            if (Shifted != null)
            {
                foreach (Delegate handler in Shifted.GetInvocationList())
                {
                    try { ((Action<Vector3>)handler)(delta); }
                    catch (Exception e)
                    {
                        Debug.LogError($"[{nameof(WorldOrigin)}] Shift handler {handler.Method.DeclaringType?.Name}.{handler.Method.Name} failed.", this);
                        Debug.LogException(e, this);
                    }
                }
            }
            Physics.SyncTransforms();

            Debug.Log($"[{nameof(WorldOrigin)}] 🌐 Rebased by {delta} (epoch {Epoch}, offset {LocalOffset}): {roots} roots, {fxPoints} fx points, " +
                      $"{teleported} NT teleports, {guarded} remote NTs guarded, {(Time.realtimeSinceStartup - started) * 1000f:F1} ms.", this);
        }

        private int ShiftRoots(Vector3 delta)
        {
            int count = 0;
            for (int i = 0; i < SceneManager.sceneCount; i++)
                count += ShiftScene(SceneManager.GetSceneAt(i), delta);
            count += ShiftScene(DontDestroyScene(), delta);
            return count;
        }

        private int ShiftScene(Scene scene, Vector3 delta)
        {
            if (!scene.IsValid() || !scene.isLoaded) return 0;
            scene.GetRootGameObjects(_roots);
            int count = 0;
            foreach (GameObject root in _roots)
            {
                // Screen-space UI roots are laid out by their Canvas, not placed in the world.
                if (root.transform is RectTransform) continue;
                root.GetComponentsInChildren(true, _tmpBodies);
                _bodies.AddRange(_tmpBodies);
                root.GetComponentsInChildren(false, _tmpParticles);
                _particles.AddRange(_tmpParticles);
                root.GetComponentsInChildren(false, _tmpTrails);
                _trails.AddRange(_tmpTrails);
                root.transform.position += delta;
                count++;
            }
            _roots.Clear();
            _tmpBodies.Clear();
            _tmpParticles.Clear();
            _tmpTrails.Clear();
            return count;
        }

        /// <summary>
        /// World-simulated particles and trails keep world positions while their emitters moved with the roots:
        /// move the live ones too (smoke, blood splatter, sparks). Local/Custom space ones already follow.
        /// </summary>
        private int ShiftWorldSpaceFx(Vector3 delta)
        {
            int count = 0;
            foreach (ParticleSystem system in _particles)
            {
                if (system == null || system.main.simulationSpace != ParticleSystemSimulationSpace.World) continue;
                int alive = system.particleCount;
                if (alive == 0) continue;
                if (_particleBuffer.Length < alive) _particleBuffer = new ParticleSystem.Particle[Mathf.NextPowerOfTwo(alive)];
                alive = system.GetParticles(_particleBuffer, alive);
                for (int i = 0; i < alive; i++) _particleBuffer[i].position += delta;
                system.SetParticles(_particleBuffer, alive);
                count += alive;
            }
            _particles.Clear();

            foreach (TrailRenderer trail in _trails)
            {
                if (trail == null || trail.positionCount == 0) continue;
                // Exact-size array: SetPositions takes its length as the vertex count. Rebases are rare.
                var points = new Vector3[trail.positionCount];
                int n = trail.GetPositions(points);
                for (int i = 0; i < n; i++) points[i] += delta;
                trail.SetPositions(points);
                count += n;
            }
            _trails.Clear();
            return count;
        }

        // DontDestroyOnLoad has no public handle: read it off a probe object once.
        private Scene DontDestroyScene()
        {
            if (_dontDestroyScene.IsValid()) return _dontDestroyScene;
            var probe = new GameObject("[WorldOrigin DDOL probe]");
            DontDestroyOnLoad(probe);
            _dontDestroyScene = probe.scene;
            Destroy(probe);
            return _dontDestroyScene;
        }

        /// <summary>
        /// Authority side of every awake NetworkTransform: a teleport so observers snap instead of interpolating
        /// across the shift. Dormant ones are skipped (they teleport on wake).
        /// </summary>
        /// <summary>
        /// Non-authority side: a remote NT keeps interpolating pre-shift states until its owner's teleport arrives
        /// (~RTT; measured 30 frames of a 1024 m pop at 450 ms). NGO applies them in PreLateUpdate, before every
        /// LateUpdate; <see cref="LateUpdate"/> lifts such stale output by the pending delta until the NT turns out
        /// to be in the new frame (teleport received, or a system re-placed it), or <see cref="GuardSeconds"/> pass.
        /// </summary>
        private int GuardRemoteTransforms(Vector3 delta)
        {
            if (NetworkManager == null || NetworkManager.SpawnManager == null || NetworkManager.ShutdownInProgress) return 0;
            float until = Time.unscaledTime + GuardSeconds;
            foreach (NetworkObject netObject in NetworkManager.SpawnManager.SpawnedObjectsList)
            {
                if (netObject == null) continue;
                foreach (NetworkTransform nt in netObject.GetComponentsInChildren<NetworkTransform>())
                {
                    if (!nt.enabled || nt.CanCommitToTransform || !nt.IsSpawned) continue;
                    if (nt is DormantNetworkTransform dormant && dormant.IsDormant) continue;
                    Vector3 pending = _guards.TryGetValue(nt, out RemoteGuard old) ? old.Delta + delta : delta;
                    _guards[nt] = new RemoteGuard { Delta = pending, Expected = nt.transform.position, Until = until };
                }
            }
            return _guards.Count;
        }

        private void LateUpdate()
        {
            if (_guards.Count == 0) return;
            float now = Time.unscaledTime;
            _guardKeys.Clear();
            _guardKeys.AddRange(_guards.Keys);
            foreach (NetworkTransform nt in _guardKeys)
            {
                RemoteGuard g = _guards[nt];
                if (nt == null || !nt.IsSpawned || nt.CanCommitToTransform || now > g.Until) { _guards.Remove(nt); continue; }
                Vector3 p = nt.transform.position;
                // Stale output sits ~|delta| behind the expected pose; motion between frames is tiny next to it.
                if ((p + g.Delta - g.Expected).sqrMagnitude < (p - g.Expected).sqrMagnitude)
                {
                    p += g.Delta;
                    nt.transform.position = p;
                    g.Expected = p;
                    _guards[nt] = g;
                }
                else _guards.Remove(nt); // new-frame output: the owner's teleport landed
            }
        }

        private int TeleportOwnedTransforms()
        {
            if (NetworkManager == null || NetworkManager.SpawnManager == null || NetworkManager.ShutdownInProgress) return 0;
            int count = 0;
            foreach (NetworkObject netObject in NetworkManager.SpawnManager.SpawnedObjectsList)
            {
                if (netObject == null) continue;
                foreach (NetworkTransform nt in netObject.GetComponentsInChildren<NetworkTransform>())
                {
                    if (!nt.enabled || !nt.CanCommitToTransform || !nt.IsSpawned) continue;
                    if (nt is DormantNetworkTransform dormant && dormant.IsDormant) continue;
                    Transform t = nt.transform;
                    nt.Teleport(t.position, t.rotation, t.localScale);
                    count++;
                }
            }
            return count;
        }
    }
}
