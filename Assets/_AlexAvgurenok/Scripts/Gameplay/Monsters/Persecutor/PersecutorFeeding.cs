using System;
using System.Collections.Generic;
using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Feeding the Persecutor. Meat pieces and whole bodies (IPersecutorFood) that come within the Void's pull radius are
    /// taken over by the server (woken from dormancy, ownership, thawed, off the train), dragged toward the Void like a
    /// player (radius falloff, real acceleration), then lifted straight in and eaten at the event horizon. A meal buys the
    /// monster sleep (PersecutorAppetite: a whole body is worth clearly more than its pieces; diminishing returns and a
    /// per-leg cap stop stalling it with a trail of meat). Excess food is still eaten, visibly, for nothing.
    ///
    /// Same shelters as players: nothing is pulled out of a train car or a station, nothing while the monster is still
    /// climbing out of the old station or sulking at the new one, and food buys nothing at a station (safe zone).
    /// Held and pouched items are never pulled: a carried body goes in with its carrier, who drops it on death.
    ///
    /// Bodies swallowed whole are gone for good: no altar well return, so like the furnace they lose the "cycle of greed"
    /// streak restore (CrewLossLedger keeps the reference, which simply never comes back).
    ///
    /// FX: the server decides, every machine renders the blood burst and the far-carrying eating sound (FeastRpc), only when
    /// some player is near enough to witness it. A player eaten by the Void gets the same feast (Server_OnPlayerDevoured).
    /// </summary>
    [RequireComponent(typeof(PersecutorMonster), typeof(VoidHorizon))]
    public class PersecutorFeeding : NetworkBehaviour, IRuntimable
    {
        [Header("Pull (food)")]
        [Tooltip("Max pull acceleration on food at the Void's full-pull radius, m/s² (players: 14).")]
        [SerializeField, Min(0f)] private float _maxPullAccel = 14f;
        [Tooltip("Seconds of drag on the ground before the Void lifts the food straight in (players surrender after 4).")]
        [SerializeField, Min(0f)] private float _dragSecondsBeforeLift = 3f;
        [Tooltip("Flight speed into the Void once lifted, m/s.")]
        [SerializeField, Min(0.5f)] private float _liftSpeed = 14f;
        [Tooltip("Lift acceleration, m/s².")]
        [SerializeField, Min(0.1f)] private float _liftAccel = 10f;
        [Tooltip("Tumble while flying in, deg/s.")]
        [SerializeField, Min(0f)] private float _liftSpinDegrees = 240f;

        [Header("Appetite")]
        [SerializeField] private PersecutorAppetiteSettings _appetite = new();

        [Header("Feast FX (every machine)")]
        [Tooltip("Played only if some player is this close to the Void: someone must be there to see it, m.")]
        [SerializeField, Min(0f)] private float _witnessRange = 400f;
        [SerializeField] private FeastFx _bodyFeast = new() { SplatterAmount = 10f, SplatterSize = 9f, SplatterSpeed = 5f, SplatterLifetime = 4f, Pools = new Vector2Int(5, 8), PoolScale = 2.5f };
        [SerializeField] private FeastFx _pieceFeast = new() { SplatterAmount = 2f, SplatterSize = 5f, SplatterSpeed = 3f, SplatterLifetime = 3f, Pools = new Vector2Int(0, 1), PoolScale = 1.2f };

        /// <summary>One feast effect: blood out of the Void, pools on the ground below it, a 3D sound carrying far.</summary>
        [Serializable]
        private class FeastFx
        {
            [Tooltip("Droplet burst, multiplier of the BloodDecals droplet count.")]
            [Min(0f)] public float SplatterAmount = 10f;
            [Tooltip("Droplet size multiplier: big enough to read from tens of meters at 270p.")]
            [Min(0.1f)] public float SplatterSize = 9f;
            [Min(0.1f)] public float SplatterSpeed = 5f;
            [Min(0.1f)] public float SplatterLifetime = 4f;
            [Tooltip("Blood pools on the ground under the Void.")]
            public Vector2Int Pools = new(5, 8);
            public Vector2 PoolRadius = new(1f, 7f);
            [Min(0.1f)] public float PoolScale = 2.5f;
        }

        private enum FeastKind : byte { Piece, Body }

        private const float GroundProbeHeight = 60f;

        private sealed class PullTrack
        {
            public float DragTime;
            public bool Lifted;
            public float Speed;
            public Quaternion Spin;
        }

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private readonly Dictionary<HeldItemBase, PullTrack> _tracks = new();
        private readonly List<HeldItemBase> _dropTracks = new();
        private readonly List<IPersecutorFood> _scan = new();
        private RuntimeSet<IPersecutorFood> _food;
        private PersecutorMonster _monster;
        private VoidHorizon _horizon;
        private PersecutorAppetite _ledger;

        /// <summary>Server: this leg's appetite (bought sleep, paid and free meals). Null on clients.</summary>
        public PersecutorAppetite Server_Appetite => _ledger;

        /// <summary>Server: food currently in the Void's grip.</summary>
        public int Server_PulledCount => _tracks.Count;

        private void Awake()
        {
            _monster = GetComponent<PersecutorMonster>();
            _horizon = GetComponent<VoidHorizon>();
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _registry.Value.Register(this);
            if (!IsServer) return;
            _ledger = new PersecutorAppetite(_appetite);
            _food = _registry.Value.Set<IPersecutorFood>();
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (_registry.IsValueCreated) _registry.Value.Unregister(this);
            _food?.Dispose();
            _food = null;
            _tracks.Clear();
        }

        private void Update()
        {
            if (!IsServer || !IsSpawned || _food == null || !_horizon.HasBegunGameplay) return;
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            bool pulling = IsPulling();
            Vector3 center = _horizon.WorldPosition;

            // Snapshot: eating despawns the food, which removes it from the live set mid-loop.
            _scan.Clear();
            _scan.AddRange(_food.Items);
            foreach (IPersecutorFood food in _scan)
            {
                HeldItemBase item = food?.FoodItem;
                if (item == null) continue;
                try
                {
                    TickFood(food, item, center, pulling, dt);
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[{nameof(PersecutorFeeding)}] Pull of '{item.name}' failed: {ex}", item);
                    _tracks.Remove(item);
                }
            }

            // Forget food that left the world or the grip some other way (picked up mid-drag, despawned).
            _dropTracks.Clear();
            foreach (KeyValuePair<HeldItemBase, PullTrack> pair in _tracks)
                if (pair.Key == null || !pair.Key.IsSpawned) _dropTracks.Add(pair.Key);
            foreach (HeldItemBase gone in _dropTracks) _tracks.Remove(gone);
        }

        /// <summary>Pulls only while it hunts; not in the intro climb, nor when Frustrated (the Void is calm at a station).</summary>
        private bool IsPulling() =>
            _monster.State is PersecutorState.Pursue or PersecutorState.Ponder or PersecutorState.Surge or PersecutorState.Hug
                or PersecutorState.Winded or PersecutorState.Retreat or PersecutorState.Sleep or PersecutorState.Devour
                or PersecutorState.Devoured
            && _horizon.Calm < 1f;

        private void TickFood(IPersecutorFood food, HeldItemBase item, Vector3 center, bool pulling, float dt)
        {
            _tracks.TryGetValue(item, out PullTrack track);
            Vector3 position = item.transform.position;
            float distance = Vector3.Distance(position, center);

            // Lifted food is the Void's: it only lets go if someone snatched it (held) or the monster calmed down.
            bool free = item.Server_CanBeVoidPulled;
            if (!free || !pulling || (track is not { Lifted: true } && (distance > _horizon.PullStartRadius || IsSheltered(position))))
            {
                if (track != null) Release(item, track);
                return;
            }

            if (distance <= _horizon.EventHorizonRadius)
            {
                Eat(food, item);
                return;
            }

            if (track == null)
            {
                track = new PullTrack { Spin = UnityEngine.Random.rotationUniform };
                _tracks[item] = track;
                item.Server_TakeOverForVoid();
            }

            Vector3 direction = (center - position) / Mathf.Max(distance, 0.001f);
            if (!track.Lifted)
            {
                float t = InverseFalloff(distance, _horizon.PullStartRadius, _horizon.PullFullRadius) * (1f - _horizon.Calm);
                item.Server_TakeOverForVoid(); // re-wakes food that dozed off wedged against a rock
                item.Server_VoidDrag(direction * (t * _maxPullAccel));
                track.DragTime += dt;
                if (distance > _horizon.PullFullRadius && track.DragTime < _dragSecondsBeforeLift) return;

                track.Lifted = true;
                track.Speed = item.Server_BodySpeed;
            }

            track.Speed = Mathf.MoveTowards(track.Speed, _liftSpeed, _liftAccel * dt);
            float step = Mathf.Min(track.Speed * dt, distance);
            Quaternion spin = Quaternion.AngleAxis(_liftSpinDegrees * dt, track.Spin * Vector3.up);
            item.Server_VoidCarry(position + direction * step, spin * item.transform.rotation);
            if (distance - step <= _horizon.EventHorizonRadius) Eat(food, item);
        }

        /// <summary>The Void lost its grip: a lifted item falls as live physics from where it is.</summary>
        private void Release(HeldItemBase item, PullTrack track)
        {
            _tracks.Remove(item);
            if (track.Lifted && item.Server_CanBeVoidPulled) item.Server_VoidDrag(Vector3.zero);
        }

        /// <summary>Same shelters as players: a train car, a station.</summary>
        private bool IsSheltered(Vector3 position)
        {
            TrainAuthority train = _monster.Train;
            if (train != null && train.IsInsideAnyBoardingZone(position)) return true;
            return _registry.Value.TryGetFirst(out StationDirector stations) && stations.IsInsideStation(position);
        }

        private void Eat(IPersecutorFood food, HeldItemBase item)
        {
            _tracks.Remove(item);
            int pieces = food.MeatPieces;
            bool body = food.IsWholeBody;
            bool hungry = _monster.CanBeSated && !IsStationSafeZone();
            float seconds = _ledger.Eat(pieces, body, hungry);

            Debug.Log($"[{nameof(PersecutorFeeding)}] 🍖 Ate {(body ? "a body" : "a piece")} ({pieces} meat): " +
                      (seconds > 0f ? $"+{seconds:F1} s sleep" : "for nothing") +
                      $" (leg: {_ledger.SecondsBought:F1}/{_appetite.MaxSecondsPerLeg:F0} s, {_ledger.PaidMeals} paid, {_ledger.FreeMeals} free).", this);

            item.Server_MarkConsumed();
            Server_PlayFeast(body ? FeastKind.Body : FeastKind.Piece);
            item.Server_RemoveFromWorld();
            if (seconds > 0f) _monster.Server_Sate(seconds);
        }

        /// <summary>
        /// Server: a player went into the Void (sacrifice; the monster's sleep is PersecutorMonster's call). Same feast as a
        /// swallowed body; the corpse that death just left at the horizon is eaten with it, so nothing falls back out.
        /// </summary>
        public void Server_OnPlayerDevoured(PlayerCorpse corpse)
        {
            if (!IsServer || !IsSpawned) return;
            if (corpse != null && corpse.IsSpawned)
            {
                _tracks.Remove(corpse);
                corpse.Server_MarkConsumed();
                corpse.Server_RemoveFromWorld();
            }
            Server_PlayFeast(FeastKind.Body);
        }

        private bool IsStationSafeZone() => _registry.Value.TryGetFirst(out StationDirector stations) && stations.IsSafeZone;

        private void Server_PlayFeast(FeastKind kind)
        {
            Vector3 center = _horizon.WorldPosition;
            bool witnessed = AnyWitness(center);
            Debug.Log($"[{nameof(PersecutorFeeding)}] 🩸 Feast ({kind}) at {center}: {(witnessed ? "FX for everyone" : "nobody near, no FX")}.", this);
            if (witnessed) FeastRpc(center, kind);
        }

        private bool AnyWitness(Vector3 center)
        {
            float rangeSq = _witnessRange * _witnessRange;
            foreach (PlayerHealth health in _registry.Value.GetAll<PlayerHealth>())
            {
                if (health == null || !health.IsSpawned) continue;
                Transform root = PlayerComponentsContainer.Of(health).Root;
                if (root != null && (root.position - center).sqrMagnitude <= rangeSq) return true;
            }
            return false;
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void FeastRpc(Vector3 center, FeastKind kind)
        {
            FeastFx fx = kind == FeastKind.Body ? _bodyFeast : _pieceFeast;
            BloodDecals.TryEmitSplatter(center, fx.SplatterAmount, fx.SplatterSpeed, fx.SplatterLifetime, fx.SplatterSize);
            if (fx.Pools.y > 0 && Physics.Raycast(center, Vector3.down, out RaycastHit ground, GroundProbeHeight,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                BloodDecals.TrySpawnPoolsAround(ground.point + Vector3.up * 0.4f, fx.Pools, fx.PoolRadius, fx.PoolScale);
            SfxCue sound = kind == FeastKind.Body ? AudioTuningSO.Instance.Persecutor.feastBody : AudioTuningSO.Instance.Persecutor.feastPiece;
            if (sound.IsSet) _audio.Value.PlaySFX(sound.sfx, center, sound.tune.volume, sound.tune.Rolloff());
        }

        /// <summary>0 at outerEdge, 1 at innerEdge (as VoidExposureState).</summary>
        private static float InverseFalloff(float distance, float outerEdge, float innerEdge)
        {
            if (distance >= outerEdge) return 0f;
            if (distance <= innerEdge) return 1f;
            return 1f - (distance - innerEdge) / (outerEdge - innerEdge);
        }
    }
}
