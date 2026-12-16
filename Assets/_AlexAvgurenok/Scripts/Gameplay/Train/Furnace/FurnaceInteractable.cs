using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Forwards OnTriggerEnter from the swallow collider's GameObject; Unity only calls it on
    /// components sharing the collider's GameObject.
    /// </summary>
    internal sealed class FurnaceSwallowTrigger : MonoBehaviour
    {
        public FurnaceInteractable Owner;
        private void OnTriggerEnter(Collider other) => Owner.OnSwallowTriggerEnter(other);
    }

    /// <summary>
    /// Locomotive firebox. Burns coal, branches, meat and nearly anything else a player carries,
    /// either via E with the item in hand or by throwing it into the swallow trigger.
    ///
    /// Fuel values are per item prefab (HeldItemBase category + pressure), read through FuelRules and balanced in
    /// IRON MAW -> Balance -> Fuel Catalog. Meat pays per piece; a pouch pays its own value plus every content
    /// and is refused if anything inside is NonCombustible.
    ///
    /// Look: coal sparks for Coal/Wood and for any junk feeding at least _sparksMinPressure, a greasy burst
    /// for Meat, the "wrong" trash puff for everything else.
    ///
    /// The [RequireComponent(Collider)] is the solid E-interact collider; _swallowCollider is a
    /// separate trigger for throw-ins.
    ///
    /// Authority split (intentional, do not move back to a server-side trigger check):
    /// items use owner-authoritative NetworkTransform with interpolation, so only the thrower
    /// simulates the real Rigidbody. The server sees a lagging ghost that can skip the trigger,
    /// which made items fly into the furnace on clients and fall out unburned. Therefore the item
    /// OWNER detects the touch and, in this order: classifies locally, plays FX/sound, vanishes the
    /// item locally, then sends the RPC. No feedback waits on the network.
    ///
    /// The server still owns: fuel classification (re-run on the real item, client sends only a
    /// reference), pressure, despawning, and the ownership check. Abuse can at most burn your own
    /// item without reaching the furnace, or trigger a cosmetic empty puff via PlayFuelFxRpc.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class FurnaceInteractable : NetworkBehaviour, IInteractable, IInteractionPrompt, IWorldMarkable
    {
        [Header("Throw-in swallow")]
        [Tooltip("Trigger collider that eats thrown items. Can live on this object or a child — a forwarder is auto-attached either way.")]
        [SerializeField, RequiredValue] private Collider _swallowCollider;

        [Header("VFX / Audio hooks — fuel")]
        [Tooltip("Particle system burst on a real fuel drop (coal / branch).")]
        [SerializeField] private ParticleSystem _coalDropFX;
        [Tooltip("AudioSource for coal-into-fire sound.")]
        [SerializeField] private AudioSource _coalSound;

        [Header("VFX / Audio hooks — trash")]
        [Tooltip("A deliberately \"wrong\" burst: black smoke, sparks, a spit. Falls back to the coal burst if empty.")]
        [SerializeField] private ParticleSystem _trashDropFX;
        [Tooltip("Wheeze/hiss of burning junk. Falls back to the coal sound if empty.")]
        [SerializeField] private AudioSource _trashSound;
        [Tooltip("Trash or Remnant feeding at least this much pressure burns with the coal sparks and sound, weaker " +
                 "junk with the trash puff. Small coal = 8.")]
        [SerializeField, Min(0.1f)] private float _sparksMinPressure = 10f;

        [Header("VFX / Audio hooks — meat")]
        [Tooltip("Meat burns differently: a greasy hissing burst, dark smoke. If empty, no burst — only blood (no coal sparks).")]
        [SerializeField] private ParticleSystem _meatDropFX;
        [Tooltip("Sizzle of meat in the fire. Falls back to the coal sound if empty.")]
        [SerializeField] private AudioSource _meatSound;
        [Tooltip("Volume of the random MeatFall sound played once when meat goes in.")]
        [SerializeField, Range(0f, 1f)] private float _meatFallVolume = 0.8f;
        [Tooltip("Chance that swallowed meat/a corpse triggers a random devouring voice (off cooldown).")]
        [SerializeField, Range(0f, 1f)] private float _devourVoiceChance = 0.5f;
        [Tooltip("Min/max seconds between the meat going in and the voice playing.")]
        [SerializeField] private Vector2 _devourVoiceDelay = new(1f, 3f);
        [Tooltip("Seconds before another devouring voice can be rolled.")]
        [SerializeField, Min(0f)] private float _devourVoiceCooldown = 20f;
        [SerializeField, Range(0f, 1f)] private float _devourVoiceVolume = 1f;
        [Tooltip("Where blood drops fly out of the furnace when burning meat/corpses. Empty = the coal burst point (furnace mouth).")]
        [SerializeField] private Transform _bloodSplatterPoint;
        [Tooltip("Blood drop multiplier (same drops as knife hits / dropped meat).")]
        [SerializeField, Min(0f)] private float _bloodSplatterAmount = 10f;
        [Tooltip("Blood drop launch speed multiplier.")]
        [SerializeField, Min(0f)] private float _bloodSplatterSpeed = 1.8f;
        [Tooltip("Blood drop lifetime multiplier: long enough to reach the floor (floor contact kills a drop anyway).")]
        [SerializeField, Min(0f)] private float _bloodSplatterLifetime = 5f;

        private readonly System.Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());

        private void OnEnable() => WorldMarkDirector.Join(this);

        private void OnDisable() => WorldMarkDirector.Leave(this);

        private void Awake()
        {
            _swallowCollider.isTrigger = true;

            // OnTriggerEnter only fires on components sharing the collider's GameObject.
            if (_swallowCollider.gameObject != gameObject)
            {
                if (!_swallowCollider.TryGetComponent(out FurnaceSwallowTrigger forwarder))
                {
                    forwarder = _swallowCollider.gameObject.AddComponent<FurnaceSwallowTrigger>();
                }
                forwarder.Owner = this;
            }
        }

        public int Priority => 3;

        /// <summary>
        /// Always available; FuelCategory.NonCombustible is handled with a refusal nudge inside Interact().
        /// </summary>
        public bool CanInteract => true;

        private HeldItemController _promptController;

        string IInteractionPrompt.InteractionPrompt
        {
            get
            {
                if (_promptController == null && ServiceLocator.TryResolve<IRuntimeRegistry>(out var registry))
                    registry.TryGetFirst(out _promptController);
                return _promptController != null && _promptController.HandItem != null ? ControlHints.Feed : ControlHints.FeedEmptyHand;
            }
        }

        [Header("Outline")]
        [Tooltip("Meshes outlined both up close under the crosshair and from afar (WorldMarkDirector). " +
                 "Filled manually — there is no hierarchy auto-search.")]
        [SerializeField] private MeshRenderer[] _outlineRenderers = System.Array.Empty<MeshRenderer>();

        Renderer[] IHighlightable.GetOutlineRenderers() => _outlineRenderers;

        // Rides with the train, so it is a moving candidate; fades while not interactable.
        Vector3 IWorldMarkable.MarkPosition => transform.position;
        bool IWorldMarkable.HasStaticPosition => false;
        Renderer[] IWorldMarkable.MarkRenderers => _outlineRenderers;
        bool IWorldMarkable.WantsMarking => CanInteract;

        public void Interact()
        {
            if (!ServiceLocator.TryResolve<IRuntimeRegistry>(out var registry)) return;
            if (!registry.TryGetFirst<HeldItemController>(out var controller)) return;

            HeldItemBase handItem = controller.HandItem;
            if (handItem == null) return;

            // Local classification only drives instant refusal and FX; the server re-classifies the real item.
            if (!FuelRules.TryGetFuel(handItem, out _, out _))
            {
                handItem.NudgeRefused();
                handItem.PlayRefusedSound();
                return;
            }

            // Feedback first, network second: waiting for the server reads as "didn't work".
            PlayFuelFxEverywhere(ResolveFx(handItem));
            EmitSwallowShake();

            // Order matters: RPCs share one reliable ordered channel, so the server sees the item
            // still alive. If it doesn't, TryGet fails and no pressure is granted (fails safe).
            NetworkObject itemObject = handItem.GetComponent<NetworkObject>();
            SendFuelToFurnaceServerRpc(itemObject);
            controller.ConsumeHandItem();
        }

        // What the fuel is worth lives in FuelRules (shared with the Fuel Catalog); this class only decides the look.

        // Burn look, sent over RPC as a number. Declaration order is the rank: a pouch shows its strongest content.
        private enum FuelFx { None, Trash, Coal, Meat }

        // Junk or loot that feeds like coal also sparks like coal: the crew sees it was worth burning.
        private FuelFx FxFor(HeldItemBase item)
        {
            if (!FuelRules.TryGetFuel(item, out FuelCategory category, out float pressure)) return FuelFx.None;
            return category switch
            {
                FuelCategory.Coal or FuelCategory.Wood => FuelFx.Coal,
                FuelCategory.Meat => FuelFx.Meat,
                _ => pressure >= _sparksMinPressure ? FuelFx.Coal : FuelFx.Trash,
            };
        }

        [NoAutoStaticsCleanup]
        private static readonly List<HeldItemBase> PouchContentsBuffer = new();

        private FuelFx ResolveFx(HeldItemBase item)
        {
            FuelFx best = FxFor(item);
            if (item is not Pouch pouch) return best;

            pouch.GetContents(PouchContentsBuffer);
            foreach (HeldItemBase content in PouchContentsBuffer)
            {
                if (content == null) continue;
                FuelFx fx = FxFor(content);
                if (fx > best) best = fx;
            }
            return best;
        }

        /// <summary>Server-only. Feeds everything inside a pouch and despawns it; the pouch itself is fed by the caller.</summary>
        private void Server_BurnPouchContents(HeldItemBase item)
        {
            if (!IsServer || item is not Pouch pouch) return;

            foreach (HeldItemBase content in pouch.Server_TakeAllContents())
            {
                if (content == null || !content.NetworkObject.IsSpawned) continue;
                Server_FeedFurnace(content);
                content.Server_RemoveFromWorld();
            }
        }

        private void OnTriggerEnter(Collider other) => OnSwallowTriggerEnter(other);

        /// <summary>
        /// The only throw-in entry point. Runs on the item's OWNER, the one peer simulating its Rigidbody.
        /// There must be no IsServer check here (see the authority split in the class summary).
        /// </summary>
        internal void OnSwallowTriggerEnter(Collider other)
        {
            // The hitting collider may sit on a child of the item's root.
            HeldItemBase item = other.GetComponentInParent<HeldItemBase>();
            if (item == null) return;

            if (!item.IsSpawned || item.IsHeld.Value) return;

            if (!item.IsOwner) return;

            // Several child colliders can fire in one physics step. The flag lives on the item, not
            // in a NetworkObjectId set here, because NGO reuses ids after despawn.
            if (item.IsSwallowedLocally) return;

            // Protected item bounces off and stays in the world.
            if (!FuelRules.TryGetFuel(item, out FuelCategory category, out float fuel)) return;

            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out LegTelemetry telemetry))
                telemetry.ReportLocalFuel(category, fuel);
            PlayFuelFxEverywhere(ResolveFx(item));
            EmitSwallowShake();
            item.Owner_Vanish();

            // Economy and lifetime are server-only. Send a reference, not numbers: the server classifies.
            if (IsServer) Server_SwallowItem(item);
            else SwallowThrownItemRpc(item.NetworkObject);
        }

        /// <summary>
        /// Client reports "this item touched the furnace". The server classifies the item itself;
        /// FX were already played by the thrower.
        /// </summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void SwallowThrownItemRpc(NetworkObjectReference itemRef, RpcParams rpcParams = default)
        {
            if (!itemRef.TryGet(out NetworkObject netObj) || !netObj.IsSpawned) return;

            // You can only burn what you own.
            if (netObj.OwnerClientId != rpcParams.Receive.SenderClientId) return;

            if (!netObj.TryGetComponent(out HeldItemBase item)) return;
            if (!FuelRules.TryGetFuel(item, out _, out _)) return;

            Server_SwallowItem(item);
        }

        private void Server_SwallowItem(HeldItemBase item)
        {
            if (!IsServer) return;

            // Spawn state is the only "already eaten" marker; checking it before feeding prevents double pressure.
            if (!item.NetworkObject.IsSpawned) return;

            Server_FeedFurnace(item);
            Server_BurnPouchContents(item);
            item.Server_RemoveFromWorld();
        }

        // The server classifies the real item itself: a client never names the value.
        private void Server_FeedFurnace(HeldItemBase item)
        {
            if (!IsServer) return;
            if (!FuelRules.TryGetFuel(item, out FuelCategory category, out float fuel)) return;
            if (!ServiceLocator.TryResolve<IRuntimeRegistry>(out var registry)) return;
            if (!registry.TryGetFirst<TrainPressureSystem>(out var pressure)) return;

            pressure.Server_AddFuel(fuel);
            if (category == FuelCategory.Meat) Server_RollDevourVoice();
        }

        [SerializeField, Min(0f)] private float _swallowShakeRadius = 7f;

        private float _nextDevourVoiceTime;

        // Server rolls once so every peer hears (or misses) the same voice; the cooldown starts on a hit only.
        private void Server_RollDevourVoice()
        {
            if (Time.time < _nextDevourVoiceTime) return;
            if (Random.value > _devourVoiceChance) return;

            _nextDevourVoiceTime = Time.time + _devourVoiceCooldown;
            float delay = Random.Range(_devourVoiceDelay.x, _devourVoiceDelay.y);
            int variant = Random.Range(0, 2);
            PlayDevourVoiceRpc(delay, variant);
        }

        [Rpc(SendTo.Everyone)]
        private void PlayDevourVoiceRpc(float delay, int variant) => StartCoroutine(DevourVoiceRoutine(delay, variant));

        private System.Collections.IEnumerator DevourVoiceRoutine(float delay, int variant)
        {
            yield return new WaitForSeconds(delay);

            Vector3 at = _bloodSplatterPoint != null ? _bloodSplatterPoint.position
                       : _swallowCollider.bounds.center;
            _audio.Value.PlaySFX(variant == 0 ? SFXType.DevouringEvent0 : SFXType.DevouringEvent1, at,
                _devourVoiceVolume, new SFXRolloff(1f, 30f, AudioRolloffMode.Linear));
        }

        /// <summary>
        /// Plays locally now and sends to everyone else. Call only from the point where the player
        /// physically acted, never from a server confirmation. NotMe RPCs don't echo to the sender,
        /// host included (same pattern as HeldItemBase.PlayAudioEverywhere).
        /// </summary>
        private void PlayFuelFxEverywhere(FuelFx kind)
        {
            PlayLocalFX(kind);
            PlayFuelFxRpc(kind);
        }

        // The feeder emits once; everyone near the firebox feels the gulp.
        private void EmitSwallowShake() =>
            CameraShake.Emit(transform.position, _swallowShakeRadius, CameraShake.Strength.Heavy * 1.4f, 0.7f);

        // Everyone, not Owner: the furnace is server-owned, so Owner would block clients. Cosmetic only.
        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Everyone)]
        private void PlayFuelFxRpc(FuelFx kind) => PlayLocalFX(kind);

        /// <summary>
        /// The client sends a reference to the item, never kind/size, so it cannot assign itself fuel value.
        /// </summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void SendFuelToFurnaceServerRpc(NetworkObjectReference itemRef, RpcParams rpcParams = default)
        {
            if (!itemRef.TryGet(out NetworkObject netObj) || !netObj.IsSpawned) return;

            // Ownership is set by the server on pickup, so it is more reliable than the owner-written IsHeld.
            if (netObj.OwnerClientId != rpcParams.Receive.SenderClientId) return;

            if (!netObj.TryGetComponent(out HeldItemBase item)) return;
            // A refused pouch must not leak its contents into the fire either.
            if (!FuelRules.TryGetFuel(item, out _, out _)) return;

            Server_FeedFurnace(item);
            Server_BurnPouchContents(item);
        }

        // Trash and meat get their own burst and sound. Trash falls back to coal while its assets are
        // missing; meat never borrows coal sparks, its look is the blood spray.
        private void PlayLocalFX(FuelFx kind)
        {
            if (kind == FuelFx.None) return;

            (ParticleSystem fx, AudioSource sfx) = kind switch
            {
                FuelFx.Trash => (_trashDropFX, _trashSound),
                FuelFx.Meat => (_meatDropFX, _meatSound),
                _ => (_coalDropFX, _coalSound),
            };
            if (fx == null && kind != FuelFx.Meat) fx = _coalDropFX;
            if (sfx == null) sfx = _coalSound;

            if (fx != null) fx.Play();
            if (sfx != null) sfx.Play();

            if (kind == FuelFx.Meat && _bloodSplatterAmount > 0f)
            {
                // The trigger center sits deep in the grate where drops are invisible; use the mouth.
                Vector3 at = _bloodSplatterPoint != null ? _bloodSplatterPoint.position
                           : _coalDropFX != null ? _coalDropFX.transform.position
                           : _swallowCollider.bounds.center;
                BloodDecals.TryEmitSplatter(at, _bloodSplatterAmount, _bloodSplatterSpeed, _bloodSplatterLifetime);
            }

            if (kind == FuelFx.Meat)
            {
                // Once, on top of the sizzle: the piece hitting the grate.
                Vector3 at = _bloodSplatterPoint != null ? _bloodSplatterPoint.position
                           : _swallowCollider.bounds.center;
                _audio.Value.PlaySFX(MeatFallSfx.Next(), at, _meatFallVolume,
                    new SFXRolloff(1f, 20f, AudioRolloffMode.Linear));
            }
        }
    }
}