using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The dead-end crate (legs whose rules allow it, the tutorial leg). The server keeps asking whether the boiler plus
    /// every piece of real fuel the crew could still reach (held, aboard, lying near the track ahead) carries the train
    /// to the next station at MEDIUM. Once the answer has been "no" for a few seconds, a coal crate appears in a puff of
    /// smoke beside the track where the train will come to rest, with enough coal to reach the station plus a short
    /// STOP reserve. Every player sees a red notice and the next station pays a lower rate. Once per run.
    ///
    /// The crate is local scenery on every machine (kit Shop_CoalBox, from one replicated placement); the coal in it
    /// is real networked items dropped by the server. Recreated with the run, so a restart grants a new one.
    /// </summary>
    public class RescueCoalDrop : NetworkBehaviour
    {
        private struct Placement : INetworkSerializable, IEquatable<Placement>
        {
            public int Leg; // -1 = none issued yet
            public Vector3 Position;
            public float Yaw;

            public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
            {
                serializer.SerializeValue(ref Leg);
                serializer.SerializeValue(ref Position);
                serializer.SerializeValue(ref Yaw);
            }

            public bool Equals(Placement other) => Leg == other.Leg && Position == other.Position && Yaw.Equals(other.Yaw);
        }

        [Header("References")]
        [Tooltip("Kit crate (Procedural/Stations/Modules/Shop_CoalBox): its ShopCoalBox gives the drop grid.")]
        [SerializeField, RequiredValue] private ShopCoalBox _cratePrefab;
        [SerializeField, RequiredValue] private HeldItemBase _coalPrefab;
        [Tooltip("Smoke puff material (ParticlesSmoke).")]
        [SerializeField, RequiredValue] private Material _smokeMaterial;

        [Header("Dead-end check (server)")]
        [SerializeField, Min(0.2f)] private float _checkInterval = 1f;
        [Tooltip("The verdict must hold this long before the crate comes: a lump in flight to the furnace is no dead end.")]
        [SerializeField, Min(0f)] private float _confirmSeconds = 4f;
        [Tooltip("Loose fuel counts if it lies within this many meters of the track ...")]
        [SerializeField, Min(1f)] private float _fuelSideReach = 40f;
        [Tooltip("... and no farther behind the train than this (a walk back) ...")]
        [SerializeField, Min(0f)] private float _fuelBehindReach = 80f;
        [Tooltip("... nor farther ahead of the point the train will stop at than this.")]
        [SerializeField, Min(0f)] private float _fuelAheadOfStopReach = 60f;

        [Header("Crate")]
        [Tooltip("Meters sideways from the track center, - left (the land side, where loot lies).")]
        [SerializeField] private float _sideOffset = -12f;
        [Tooltip("Free-spot search: extra meters outward per try, tries per row, meters along the track per row.")]
        [SerializeField, Min(0.5f)] private float _sideStep = 3f;
        [SerializeField, Min(1)] private int _sideTries = 4;
        [SerializeField, Min(0.5f)] private float _alongStep = 5f;
        [Tooltip("Crate footprint half size (box local), m, checked this high above the ground so the ground itself does not count.")]
        [SerializeField] private Vector3 _footprintHalfExtents = new(1.8f, 0.7f, 1.2f);
        [SerializeField, Min(0f)] private float _footprintLift = 0.3f;
        [SerializeField, Range(0f, 1f)] private float _minGroundNormalY = 0.8f;

        [Header("Red smoke (every machine)")]
        [Tooltip("Under the crate floor center, m: the clouds come up through the crate.")]
        [SerializeField] private float _smokeDepth = 0.15f;
        [Tooltip("Unlit copy of the chimney smoke material: a lit red cloud goes black at night.")]
        [SerializeField, RequiredValue] private Material _redSmokeMaterial;
        [SerializeField] private Color _smokeColorA = new(1f, 0.1f, 0.06f, 1f);
        [SerializeField] private Color _smokeColorB = new(1f, 0.22f, 0.1f, 1f);
        [Tooltip("Size and start speed of a cloud relative to the chimney's.")]
        [SerializeField, Range(0.1f, 1f)] private float _smokeSizeScale = 0.7f;
        [SerializeField, Range(0.1f, 1f)] private float _smokeSpeedScale = 0.5f;
        [Tooltip("Seconds between clouds (random in range) and particles per cloud.")]
        [SerializeField] private Vector2 _puffInterval = new(0.43f, 0.67f);
        [SerializeField] private Vector2Int _puffParticles = new(3, 5);
        [Tooltip("Coal must cover the rest of the leg at MEDIUM plus this many seconds at STOP.")]
        [SerializeField, Min(0f)] private float _stopReserveSeconds = 20f;
        [Tooltip("Safety factor on the computed coal (speed ramps, smoothing).")]
        [SerializeField, Min(1f)] private float _coalMargin = 1.25f;
        [Tooltip("Lumps in the crate, inclusive bounds.")]
        [SerializeField] private Vector2Int _coalCountClamp = new(2, 12);
        [Tooltip("Seconds of smoke before the first lump drops, then between lumps.")]
        [SerializeField, Min(0f)] private float _firstDropDelay = 1.2f;
        [SerializeField, Min(0.05f)] private float _dropInterval = 0.3f;
        [SerializeField, Min(0f)] private float _settleSeconds = 2f;
        [SerializeField, Min(0.05f)] private float _settleSpeed = 0.4f;

        [Header("Notice")]
        [SerializeField] private Color _noticeInk = new(0.66f, 0.14f, 0.11f, 1f);
        [SerializeField, Min(1f)] private float _noticeSeconds = 9f;

        private readonly NetworkVariable<Placement> _placement = new(
            new Placement { Leg = -1 }, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private StationDirector _stations;
        private RunSystems _systems;
        private TrainAuthority Train => _systems != null ? _systems.Train : null; // Null until the train spawns here.
        private TrainPressureSystem Boiler => _systems != null ? _systems.Pressure : null;

        // Server.
        private float _nextCheckAt;
        private float _deadEndSince = -1f;
        private int _coalToDrop;
        private int _dropped;
        private float _nextDropAt;
        private DeterministicRNG _dropRng;

        // Every machine.
        private ShopCoalBox _crate;
        private ParticleSystem _smoke;
        private ParticleSystem _redSmoke;
        private float _nextPuffAt;

        // Server: money charged for crates, by the leg (StationIndex) they were issued on; the day report prints it.
        private readonly System.Collections.Generic.Dictionary<int, int> _finesByLeg = new();

        /// <summary>Server: money charged for the emergency fuel crate on <paramref name="leg"/>.</summary>
        public int Server_LegFine(int leg) => _finesByLeg.TryGetValue(leg, out int fine) ? fine : 0;

        /// <summary>Every machine: the crate was issued this run.</summary>
        public bool WasIssued => _placement.Value.Leg >= 0;

        private void Awake()
        {
            _systems = RunSystems.Of(this);
            _stations = RunSystems.Find<StationDirector>(this);
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _placement.OnValueChanged += HandlePlacementChanged;
            if (_placement.Value.Leg >= 0) ShowCrate(_placement.Value, puff: false);
        }

        public override void OnNetworkDespawn()
        {
            _placement.OnValueChanged -= HandlePlacementChanged;
            HideCrate();
            base.OnNetworkDespawn();
        }

        private void HandlePlacementChanged(Placement _, Placement current)
        {
            if (current.Leg >= 0) ShowCrate(current, puff: true);
        }

        private void Update()
        {
            if (!IsSpawned) return;

            // Behind the next station the crate is gone with the rest of that leg.
            if (_crate != null && _stations.StationIndex > _placement.Value.Leg) HideCrate();
            TickRedSmoke();
            if (!IsServer) return;

            Server_DropCoal();
            if (WasIssued || Time.time < _nextCheckAt) return;
            _nextCheckAt = Time.time + _checkInterval;
            Server_Check();
        }

        // ─── Server: the verdict ─────────────────────────────────────────────────

        private void Server_Check()
        {
            if (Train == null || Boiler == null || _stations.Phase != StationPhase.Cruising || !Train.HasBegunGameplay || !_stations.CurrentLegRules.RescueCrate
                || TrainPressureSystem.Server_CheatInfiniteFuel || !_stations.Server_TryGetMetersToArrival(out float remaining)
                // A blockage holds the train at STOP on purpose: judged again once it is cleared and the lever is free.
                || _stations.Server_IsHeldByBlockage)
            {
                _deadEndSince = -1f;
                return;
            }

            float drain = Boiler.Server_DrainAt(0f);
            float speed = Train.NominalSpeed;
            float nominal = Train.NominalPressure;
            float pressure = Mathf.Max(0f, Boiler.Server_TargetPressure);
            // Where the train stops at the lever as it is now (STOP: here; MAX: sooner, faster drain), not at MEDIUM.
            float lever = Boiler.NormalizedThrottle;
            float leverSpeed = TrainAuthority.BoilerSpeed(speed, nominal, Train.MaxSpeed / Mathf.Max(0.01f, speed), nominal, lever);
            float rollMeters = (leverSpeed <= 0f ? 0f : BoilerRange.Meters(pressure, Boiler.Server_DrainAt(lever), leverSpeed, nominal)) + CoastMeters();
            float stopOffset = Train.ServerPathOffset + Mathf.Min(rollMeters, remaining);

            float reach = BoilerRange.Meters(pressure + ReachableFuel(stopOffset), drain, speed, nominal) + CoastMeters();
            if (reach >= remaining)
            {
                _deadEndSince = -1f;
                return;
            }

            if (_deadEndSince < 0f) _deadEndSince = Time.time;
            if (Time.time - _deadEndSince < _confirmSeconds) return;

            Server_Issue(stopOffset, remaining - (stopOffset - Train.ServerPathOffset), drain, speed, nominal);
        }

        // SmoothDamp lets the train roll on a little after the gauge hits zero.
        private float CoastMeters() => Train.ServerSpeed * Train.SpeedSmoothSeconds * 0.5f;

        /// <summary>Real fuel the crew can still get to: carried, aboard, or loose near the track around the stop point.</summary>
        private float ReachableFuel(float stopOffset)
        {
            TrainPath path = Train.Path;
            float from = Train.ServerPathOffset - _fuelBehindReach;
            float to = stopOffset + _fuelAheadOfStopReach;
            float sum = 0f;

            foreach (HeldItemBase item in FindObjectsByType<HeldItemBase>(FindObjectsInactive.Exclude))
            {
                if (item == null || !item.IsSpawned || item.Server_IsConsumed || !item.FuelCategory.IsRealFuel()) continue;
                if (!FuelRules.TryGetFuel(item, out _, out float value) || value <= 0f) continue;

                bool counts = item.IsHeld.Value
                              || (item.TryGetComponent(out TrainRelativeSync sync) && sync.IsRelativeToTrain.Value);
                if (!counts && path != null)
                {
                    Vector3 at = item.transform.position;
                    float offset = path.GetOffsetAtPosition(at);
                    Vector3 axis = path.GetPosition(offset);
                    counts = offset >= from && offset <= to && Flat(at - axis).sqrMagnitude <= _fuelSideReach * _fuelSideReach;
                }
                if (counts) sum += value;
            }
            return sum;
        }

        private void Server_Issue(float stopOffset, float metersAfterStop, float drain, float speed, float nominal)
        {
            TrainPath path = Train.Path;
            if (path == null) return;

            // Coal for the rest of the leg from a dead fire, plus a STOP reserve, with margin.
            float need = BoilerRange.PressureFor(metersAfterStop, drain, speed, nominal) + Boiler.Server_DrainAt(-1f) * _stopReserveSeconds;
            float perLump = Mathf.Max(0.1f, FuelRules.PressureOf(_coalPrefab));
            int count = Mathf.Clamp(Mathf.CeilToInt(need * _coalMargin / perLump), _coalCountClamp.x, _coalCountClamp.y);

            Quaternion rotation = path.GetRotation(stopOffset);
            Vector3 at = FindFreeSpot(path, stopOffset, Quaternion.Euler(0f, rotation.eulerAngles.y, 0f));

            int leg = _stations.StationIndex;
            _coalToDrop = count;
            _dropped = 0;
            _nextDropAt = Time.time + _firstDropDelay;
            _dropRng = new DeterministicRNG((ulong)(leg + 1) * 0x9E3779B97F4A7C15UL);
            _placement.Value = new Placement { Leg = leg, Position = WorldOrigin.ToShared(at), Yaw = rotation.eulerAngles.y };

            LegRulesSO rules = _stations.LegRules;
            int fine = rules != null ? rules.RescueFineMoney : 0;
            MoneyWallet wallet = RunSystems.Find<MoneyWallet>(this);
            if (wallet != null && fine > 0)
            {
                int charged = wallet.Server_Charge(fine, $"emergency fuel crate on leg {leg}");
                _finesByLeg[leg] = Server_LegFine(leg) + charged;
            }
            else if (wallet == null) Debug.LogError($"[{nameof(RescueCoalDrop)}] No MoneyWallet on RunSystems: emergency fuel fine skipped.", this);
            IssuedRpc(rules != null ? rules.RescueNotice : string.Empty);

            Debug.Log($"[{nameof(RescueCoalDrop)}] Dead end on leg {leg}: crate with {count} coal at offset {stopOffset:F0} " +
                      $"({metersAfterStop:F0} m left after the stop, {need:F1} pressure needed).", this);
        }

        /// <summary>
        /// Ground point for the crate: tries side offsets outward from _sideOffset, then steps along the track, and takes
        /// the first flat spot whose crate footprint touches no collider (rocks, the tutorial's own crate, the barrel).
        /// </summary>
        private Vector3 FindFreeSpot(TrainPath path, float stopOffset, Quaternion yaw)
        {
            Vector3 fallback = Vector3.zero;
            bool hasFallback = false;
            for (int a = 0; a < AlongSteps.Length; a++)
            for (int s = 0; s < _sideTries; s++)
            {
                float along = stopOffset + AlongSteps[a] * _alongStep;
                Vector3 right = Flat(path.GetRotation(along) * Vector3.right).normalized;
                Vector3 at = path.GetPosition(along) + right * (_sideOffset - Mathf.Sign(_sideOffset) * s * _sideStep);
                if (!Physics.Raycast(at + Vector3.up * 30f, Vector3.down, out RaycastHit hit, 60f, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore)) continue;
                if (!hasFallback) { fallback = hit.point; hasFallback = true; }
                if (hit.normal.y < _minGroundNormalY) continue;
                Vector3 center = hit.point + Vector3.up * (_footprintLift + _footprintHalfExtents.y);
                if (Physics.CheckBox(center, _footprintHalfExtents, yaw, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    continue;
                return hit.point;
            }
            Debug.LogWarning($"[{nameof(RescueCoalDrop)}] No free spot for the crate near offset {stopOffset:F0}: placing it at the first ground hit.", this);
            return hasFallback ? fallback : path.GetPosition(stopOffset);
        }

        private static readonly int[] AlongSteps = { 0, 1, -1, 2, -2, 3, -3 };

        private void Server_DropCoal()
        {
            if (_dropped >= _coalToDrop || Time.time < _nextDropAt || _crate == null) return;
            _nextDropAt = Time.time + _dropInterval;
            Vector3 at = _crate.DropPoint(_dropped++, _dropRng);
            float heading = 90f * UnityEngine.Random.Range(0, 4) + UnityEngine.Random.Range(-4f, 4f);
            HeldItemBase coal = Instantiate(_coalPrefab, at, Quaternion.Euler(0f, _placement.Value.Yaw + heading, 0f));
            coal.NetworkObject.Spawn(destroyWithScene: true);
            coal.Server_ReleaseAsFreshSpawnSettled(_settleSeconds, _settleSpeed);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void IssuedRpc(string notice)
        {
            if (!string.IsNullOrEmpty(notice) && _registry.Value.TryGetFirst(out ContributorNotice line))
                line.ShowAlarm(Loc.T(notice), _noticeInk, _noticeSeconds);
            if (_registry.Value.TryGetFirst(out LegTelemetry telemetry)) telemetry.ReportRescueCrate();
        }

        // ─── Every machine: the crate ────────────────────────────────────────────

        private void ShowCrate(in Placement placement, bool puff)
        {
            HideCrate();
            if (_cratePrefab == null) return;
            Quaternion rotation = Quaternion.Euler(0f, placement.Yaw, 0f);
            Vector3 position = WorldOrigin.FromShared(placement.Position);
            _crate = Instantiate(_cratePrefab, position, rotation);
            _crate.name = "RescueCoalCrate";
            if (puff) _smoke = SmokeBurst.Play(position + Vector3.up * 0.6f, _smokeMaterial);
            _redSmoke = BuildRedSmoke(position + Vector3.down * _smokeDepth);
            _nextPuffAt = 0f;
        }

        /// <summary>A copy of the chimney plume, recolored and shrunk, emitting only the clouds TickRedSmoke asks for.</summary>
        private ParticleSystem BuildRedSmoke(Vector3 position)
        {
            ChimneySmoke chimney = Train != null ? Train.GetComponentInChildren<ChimneySmoke>(true) : null;
            if (chimney == null)
            {
                Debug.LogError($"[{nameof(RescueCoalDrop)}] No ChimneySmoke on the locomotive: the rescue crate has no red smoke.", this);
                return null;
            }
            GameObject go = Instantiate(chimney.gameObject, position, Quaternion.Euler(-90f, 0f, 0f)); // +Z up
            go.name = "RescueCrateSmoke";
            go.transform.localScale = Vector3.one;
            DestroyImmediate(go.GetComponent<ChimneySmoke>());

            ParticleSystem system = go.GetComponent<ParticleSystem>();
            system.Clear(true);
            if (_redSmokeMaterial != null) go.GetComponent<ParticleSystemRenderer>().sharedMaterial = _redSmokeMaterial;
            else Debug.LogError($"[{nameof(RescueCoalDrop)}] No red smoke material: the crate smoke is lit and goes black at night.", this);
            ParticleSystem.MainModule main = system.main;
            main.startColor = new ParticleSystem.MinMaxGradient(_smokeColorA, _smokeColorB);
            main.startSizeMultiplier *= _smokeSizeScale;
            main.startSpeedMultiplier *= _smokeSpeedScale;
            ParticleSystem.EmissionModule emission = system.emission;
            emission.rateOverTimeMultiplier = 0f;
            system.Play(true);
            return system;
        }

        private void TickRedSmoke()
        {
            if (_redSmoke == null || Time.time < _nextPuffAt) return;
            _nextPuffAt = Time.time + UnityEngine.Random.Range(_puffInterval.x, _puffInterval.y);
            _redSmoke.Emit(UnityEngine.Random.Range(_puffParticles.x, _puffParticles.y + 1));
        }

        private void HideCrate()
        {
            if (_redSmoke != null) Destroy(_redSmoke.gameObject);
            _redSmoke = null;
            if (_crate != null) Destroy(_crate.gameObject);
            _crate = null;
            if (_smoke != null) Destroy(_smoke.gameObject);
            _smoke = null;
        }

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v;
        }

#if UNITY_EDITOR
        public void EditorSetup(ShopCoalBox cratePrefab, HeldItemBase coalPrefab, Material smokeMaterial, Material redSmokeMaterial)
        {
            _redSmokeMaterial = redSmokeMaterial;
            _cratePrefab = cratePrefab;
            _coalPrefab = coalPrefab;
            _smokeMaterial = smokeMaterial;
        }
#endif
    }
}
