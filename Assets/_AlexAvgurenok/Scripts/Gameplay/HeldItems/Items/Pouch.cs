using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System.Collections.Generic;
using System.Threading;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Small bag for up to _capacity Small items. LMB scoops the aimed item off the ground,
    /// RMB spills everything in front of the player. Burns in the furnace together with its contents.
    ///
    /// Contents stay spawned with their full state (paper text, adrenalin doses, knife blood): the server
    /// takes them over and writes CurrentSlot = Pouched, which hides them on every machine (see
    /// HeldItemBase.Pouch.cs). The pouch keeps a server-written id list and drags the hidden items along
    /// on every machine, so interest management and the dump start point stay correct.
    ///
    /// The dump is server-driven: landing points are probed against walls from the eye, each item flies
    /// out kinematic and collider-less along a short arc, and only then is handed to physics.
    /// </summary>
    public class Pouch : HeldItemBase
    {
        // Outlined from afar: tools, hats, harpoon, adrenalin and coal only; Remnants must be searched for.
        protected override bool IsWorldMarkable => true;

        [Header("Pouch")]
        [SerializeField, Min(1)] private int _capacity = 5;
        [Tooltip("Max distance from the pouch to an item the server lets it scoop (m). Keep above InteractionPredictor._castDistance.")]
        [SerializeField, Min(0.5f)] private float _maxScoopDistance = 4f;

        [Header("Dump")]
        [Tooltip("Landing distance in front of the eye (m), random per item.")]
        [SerializeField] private Vector2 _dumpDistance = new(0.55f, 0.9f);
        [Tooltip("Random yaw spread around the look direction (degrees, each side).")]
        [SerializeField, Range(0f, 60f)] private float _dumpSpreadYaw = 22f;
        [Tooltip("Random pitch spread (degrees, each side).")]
        [SerializeField, Range(0f, 30f)] private float _dumpSpreadPitch = 8f;
        [Tooltip("Landing point sits this far below the look ray (m): items spill down, not straight ahead.")]
        [SerializeField, Min(0f)] private float _dumpDrop = 0.35f;
        [Tooltip("Minimum probe radius against walls (m); the item's own size is used when larger.")]
        [SerializeField, Min(0.01f)] private float _probeRadius = 0.08f;
        [Tooltip("Gap kept from a wall that blocks the landing point (m).")]
        [SerializeField, Min(0f)] private float _wallClearance = 0.12f;
        [Tooltip("Geometry that blocks the dump. Must exclude players and items.")]
        [SerializeField] private LayerMask _obstacleLayers = ~0;
        [Tooltip("If the reported eye is farther than this from the pouch (m), the server dumps from the pouch itself.")]
        [SerializeField, Min(0.5f)] private float _maxEyeOffset = 2.5f;

        [Header("Dump flight")]
        [Tooltip("Non-physical flight from the pouch to the landing point (s).")]
        [SerializeField, Min(0.05f)] private float _flightDuration = 0.28f;
        [Tooltip("Delay between consecutive items leaving the pouch (s).")]
        [SerializeField, Min(0f)] private float _flightStagger = 0.07f;
        [Tooltip("Arc height of the flight (m).")]
        [SerializeField, Min(0f)] private float _flightArc = 0.12f;
        [Tooltip("Speed handed to physics at the end of the flight (m/s), along the flight direction.")]
        [SerializeField, Min(0f)] private float _releaseSpeed = 0.8f;
        [Tooltip("Random spin at release (rad/s).")]
        [SerializeField, Min(0f)] private float _releaseSpin = 4f;
        [Tooltip("After release, items ignore the player and push apart gently for this long (s).")]
        [SerializeField, Min(0f)] private float _settleSeconds = 2f;
        [Tooltip("Depenetration speed cap during the settle (m/s): overlapping items ease apart instead of being shot away.")]
        [SerializeField, Min(0.1f)] private float _maxDepenetrationSpeed = 0.6f;

        [Header("Dump audio")]
        [SerializeField] private SFXType _dumpSfx = SFXType.PickingUpCloth0;
        // Volume/reach: AudioTuning -> HeldItems.pouchDump.

        private readonly NetworkList<ulong> _contents = new();
        private readonly System.Lazy<IAudioWriteService> _sfx = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private bool _serverDumping;

        public int Count => _contents.Count;
        public int Capacity => _capacity;
        public bool IsFull => _contents.Count >= _capacity;

        /// <summary>Contents spawned on this machine. Unresolved ids are skipped.</summary>
        public void GetContents(List<HeldItemBase> into)
        {
            into.Clear();
            for (int i = 0; i < _contents.Count; i++)
                if (TryResolve(_contents[i], out HeldItemBase item)) into.Add(item);
        }

        /// <summary>Server-only. Empties the id list and returns the items; the caller decides their fate (furnace).</summary>
        public List<HeldItemBase> Server_TakeAllContents()
        {
            var items = new List<HeldItemBase>();
            if (!IsServer) return items;

            GetContents(items);
            _contents.Clear();
            return items;
        }

        /// <summary>Whether this item may go into a pouch at all, regardless of room or reach.</summary>
        public static bool IsScoopable(HeldItemBase item) =>
            item != null
            && item.IsSpawned
            && item.Size == ItemSize.Small
            && item is not Pouch
            && !item.IsHeld.Value
            && !item.IsPouchedLocally
            && !item.IsSwallowedLocally
            && !(item is PaperSheet sheet && sheet.IsStuck);

        // ─── Follow ───────────────────────────────────────────────────────────

        // Every machine drags the hidden contents along, so a dump starts at the pouch and the server's
        // interest checks see the items where the pouch is.
        private void Update()
        {
            if (!IsSpawned || _contents.Count == 0) return;

            transform.GetPositionAndRotation(out Vector3 position, out Quaternion rotation);
            for (int i = 0; i < _contents.Count; i++)
            {
                if (TryResolve(_contents[i], out HeldItemBase item) && item.IsPouchedLocally)
                    item.transform.SetPositionAndRotation(position, rotation);
            }
        }

        // ─── Scoop (LMB) ──────────────────────────────────────────────────────

        protected override string UseHint => "LMB  SCOOP UP";

        protected override string AltUseHint => "RMB / Q  DUMP OUT";

        protected override void OnUseInternal()
        {
            if (!IsOwner || !IsUsableNow) return;

            HeldItemBase target = ResolveAimedItem();
            if (target == null)
            {
                SuppressUseSoundOnce();
                return;
            }

            if (IsFull || !IsScoopable(target))
            {
                SuppressUseSoundOnce();
                NudgeRefused();
                target.NudgeRefused();
                target.PlayRefusedSound();
                return;
            }

            RequestScoopRpc(target.NetworkObject);
            CameraShake.Local(CameraShake.Strength.Light, 0.3f);
        }

        // The outlined target first, so LMB takes what the player sees highlighted; otherwise the nearest item in the cast.
        private static HeldItemBase ResolveAimedItem()
        {
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return null;
            if (!registry.TryGetFirst(out IInteractionPredictor predictor) || predictor == null) return null;

            if (predictor.Current.Interactable is HeldItemBase aimed) return aimed;
            return predictor.FindNearest<HeldItemBase>();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void RequestScoopRpc(NetworkObjectReference itemRef, RpcParams rpcParams = default)
        {
            if (_serverDumping || IsFull) return;
            if (!itemRef.TryGet(out NetworkObject netObj) || !netObj.TryGetComponent(out HeldItemBase item)) return;
            if (!IsScoopable(item) || !item.Server_IsClaimableBy(rpcParams.Receive.SenderClientId)) return;
            if (Vector3.Distance(transform.position, item.transform.position) > _maxScoopDistance) return;

            item.Server_EnterPouch();
            _contents.Add(netObj.NetworkObjectId);
        }

        // ─── Dump (RMB) ───────────────────────────────────────────────────────

        public override void OnAltUse()
        {
            if (!IsOwner || !IsUsableNow) return;

            if (_contents.Count == 0)
            {
                NudgeRefused();
                return;
            }

            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)
                || !registry.TryGetFirst(out HeldItemController controller)
                || controller.CameraTransform == null) return;

            Transform eye = controller.CameraTransform;
            DumpRpc(WorldOrigin.ToShared(eye.position), eye.forward);
            CameraShake.Local(CameraShake.Strength.Medium, 0.4f);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void DumpRpc(Vector3 sharedEye, Vector3 forward)
        {
            if (_serverDumping || _contents.Count == 0) return;

            Vector3 eye = WorldOrigin.FromShared(sharedEye);
            if ((eye - transform.position).sqrMagnitude > _maxEyeOffset * _maxEyeOffset) eye = transform.position;
            forward = forward.sqrMagnitude > 0.0001f ? forward.normalized : transform.forward;

            PlayDumpSfxRpc();
            Server_DumpAsync(eye, forward, destroyCancellationToken).Forget();
        }

        private async UniTaskVoid Server_DumpAsync(Vector3 eye, Vector3 forward, CancellationToken token)
        {
            _serverDumping = true;
            try
            {
                var items = new List<HeldItemBase>(_contents.Count);
                GetContents(items);
                TrainCarAnchor anchor = ResolveTrainAnchorAt(eye);
                Transform space = anchor != null ? anchor.transform : null;
                Vector3 eyeLocal = space != null ? space.InverseTransformPoint(eye) : eye;
                Vector3 forwardLocal = space != null ? space.InverseTransformDirection(forward) : forward;
                var landed = new List<(Vector3 localPoint, float radius)>(items.Count);

                for (int i = 0; i < items.Count; i++)
                {
                    if (i > 0 && _flightStagger > 0f)
                    {
                        bool canceled = await UniTask.Delay(System.TimeSpan.FromSeconds(_flightStagger), cancellationToken: token)
                            .SuppressCancellationThrow();
                        if (canceled || !IsSpawned) return;
                    }

                    HeldItemBase item = items[i];
                    if (item == null || !item.IsSpawned) continue;

                    // The car keeps moving during the stagger; probe against where it is now.
                    if (space != null)
                    {
                        eye = space.TransformPoint(eyeLocal);
                        forward = space.TransformDirection(forwardLocal);
                    }

                    float radius = Mathf.Max(_probeRadius, item.ApproxRadius);
                    Vector3 start = ResolveFlightStart(eye, radius);
                    Vector3 end = ResolveSpacedLanding(eye, forward, radius, landed, space);
                    landed.Add((space != null ? space.InverseTransformPoint(end) : end, radius));

                    _contents.Remove(item.NetworkObjectId);
                    item.Server_BeginLeavePouch(start, transform.rotation, anchor);
                    Server_FlyOutAsync(item, start, end, space).Forget();
                }
            }
            finally
            {
                _serverDumping = false;
            }
        }

        // The pouch may poke through a wall the player faces; never start the flight beyond it.
        private Vector3 ResolveFlightStart(Vector3 eye, float radius)
        {
            Vector3 toPouch = transform.position - eye;
            float length = toPouch.magnitude;
            if (length < 0.001f) return eye;

            Vector3 direction = toPouch / length;
            return Physics.SphereCast(eye, radius, direction, out RaycastHit hit, length, _obstacleLayers, QueryTriggerInteraction.Ignore)
                ? eye + direction * Mathf.Max(0f, hit.distance - _wallClearance)
                : transform.position;
        }

        // A few random tries; the one farthest from earlier landings wins, so items don't spawn inside each other.
        private Vector3 ResolveSpacedLanding(Vector3 eye, Vector3 forward, float radius,
            List<(Vector3 localPoint, float radius)> landed, Transform space)
        {
            Vector3 best = eye;
            float bestGap = float.MinValue;
            for (int attempt = 0; attempt < LandingAttempts; attempt++)
            {
                Vector3 candidate = ResolveLanding(eye, forward, radius);
                float gap = float.MaxValue;
                foreach ((Vector3 localPoint, float otherRadius) in landed)
                {
                    Vector3 other = space != null ? space.TransformPoint(localPoint) : localPoint;
                    gap = Mathf.Min(gap, Vector3.Distance(candidate, other) - radius - otherRadius);
                }

                if (gap > bestGap)
                {
                    best = candidate;
                    bestGap = gap;
                }
                if (gap >= 0f) break;
            }
            return best;
        }

        private const int LandingAttempts = 6;

        private Vector3 ResolveLanding(Vector3 eye, Vector3 forward, float radius)
        {
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            if (right.sqrMagnitude < 0.0001f) right = transform.right;

            Vector3 direction = Quaternion.AngleAxis(Random.Range(-_dumpSpreadYaw, _dumpSpreadYaw), Vector3.up)
                              * Quaternion.AngleAxis(Random.Range(-_dumpSpreadPitch, _dumpSpreadPitch), right.normalized)
                              * forward;

            Vector3 desired = eye + direction * Random.Range(_dumpDistance.x, _dumpDistance.y) + Vector3.down * _dumpDrop;
            Vector3 toDesired = desired - eye;
            float length = toDesired.magnitude;
            if (length < 0.001f) return desired;

            Vector3 probe = toDesired / length;
            return Physics.SphereCast(eye, radius, probe, out RaycastHit hit, length, _obstacleLayers, QueryTriggerInteraction.Ignore)
                ? eye + probe * Mathf.Max(0f, hit.distance - _wallClearance)
                : desired;
        }

        /// <summary>
        /// Kinematic ease-out arc in car space (world space off the train), then physics. Runs before
        /// TrainRelativeSync.LateUpdate so the pose it broadcasts is this frame's.
        /// </summary>
        private async UniTaskVoid Server_FlyOutAsync(HeldItemBase item, Vector3 start, Vector3 end, Transform space)
        {
            CancellationToken token = item.destroyCancellationToken;

            Vector3 localStart = space != null ? space.InverseTransformPoint(start) : start;
            Vector3 localEnd = space != null ? space.InverseTransformPoint(end) : end;
            Quaternion fromRotation = item.transform.rotation;
            Quaternion toRotation = Random.rotationUniform;

            float elapsed = 0f;
            while (elapsed < _flightDuration)
            {
                bool canceled = await UniTask.Yield(PlayerLoopTiming.PreLateUpdate, token).SuppressCancellationThrow();
                if (canceled || item == null || !item.IsSpawned) return;

                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / _flightDuration);
                float eased = 1f - (1f - t) * (1f - t);

                Vector3 local = Vector3.LerpUnclamped(localStart, localEnd, eased) + Vector3.up * (_flightArc * 4f * t * (1f - t));
                Vector3 position = space != null ? space.TransformPoint(local) : local;
                item.transform.SetPositionAndRotation(position, Quaternion.Slerp(fromRotation, toRotation, eased));
            }

            Vector3 flight = end - start;
            flight.y = 0f;
            Vector3 velocity = flight.sqrMagnitude > 0.0001f ? flight.normalized * _releaseSpeed : Vector3.zero;
            item.Server_ReleaseFromPouch(velocity, Random.onUnitSphere * _releaseSpin, _settleSeconds, _maxDepenetrationSpeed);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void PlayDumpSfxRpc()
        {
            if (_dumpSfx == SFXType.None) return;
            SfxTune tune = Tune(AudioTuningSO.Instance.HeldItems.pouchDump);
            _sfx.Value.PlaySFX(_dumpSfx, transform.position, tune.volume, tune.Rolloff());
        }

        // ─── Lifetime ─────────────────────────────────────────────────────────

        /// <summary>Despawned with items still inside (not via the furnace): they fall out where the pouch was.</summary>
        public override void OnNetworkDespawn()
        {
            if (IsServer && _contents.Count > 0 && NetworkManager != null && !NetworkManager.ShutdownInProgress)
            {
                var items = Server_TakeAllContents();
                foreach (HeldItemBase item in items)
                {
                    if (item == null || !item.IsSpawned) continue;
                    item.Server_BeginLeavePouch(transform.position, transform.rotation, null);
                    item.Server_ReleaseFromPouch(Vector3.zero, Vector3.zero, _settleSeconds, _maxDepenetrationSpeed);
                }
            }

            base.OnNetworkDespawn();
        }

        private bool TryResolve(ulong networkObjectId, out HeldItemBase item)
        {
            item = null;
            NetworkManager manager = NetworkManager;
            if (manager == null || manager.SpawnManager == null) return false;
            if (!manager.SpawnManager.SpawnedObjects.TryGetValue(networkObjectId, out NetworkObject netObj)) return false;
            return netObj.TryGetComponent(out item);
        }

        private static TrainCarAnchor ResolveTrainAnchorAt(Vector3 position)
        {
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return null;
            if (!registry.TryGetFirst(out TrainAnchorRegistry anchorRegistry) || anchorRegistry == null) return null;

            TrainAuthority train = anchorRegistry.GetComponentInParent<TrainAuthority>();
            return train != null ? train.ResolveBestAnchorAt(position) : null;
        }
    }
}
