using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server side of the altar wells. Wells are local scenery (AltarWell), so their networked half lives on the
    /// RunSystems/Economy next to MoneyWallet and is recreated with the run.
    ///
    /// Flow: the item owner reports "my item sank into a well" (AltarWell._depositDepth). The server checks ownership
    /// and that its own copy of the item is inside a well's shaft, appraises it (Remnant = its money, anything else =
    /// nothing; a pouch pays for the remnants inside, never for itself), pays the crew wallet, plays the verdict at that
    /// well on every machine and marks the item consumed (no one can claim it again). The item keeps falling and is
    /// despawned once the server sees it at AltarWell.DespawnY near the floor (or after _despawnTimeout if it got stuck).
    /// The client sends only a reference: value and verdict are always the server's.
    /// </summary>
    [RequireComponent(typeof(MoneyWallet), typeof(RemnantPayoutRate))]
    public class AltarIntake : NetworkBehaviour, IRuntimable
    {
        // Verdict sounds (accept / reject / requisition-only): AudioTuning -> Station.altar*.

        [Header("Validation")]
        [Tooltip("Server: how far (m) outside a shaft its lagging copy of the reported item may still be.")]
        [SerializeField, Min(0f)] private float _shaftTolerance = 2.5f;
        [Tooltip("Server: a credited item that never reaches the despawn depth (stuck on the wall) is removed after this, s.")]
        [SerializeField, Min(1f)] private float _despawnTimeout = 20f;

        private readonly struct FallingItem
        {
            public readonly HeldItemBase Item;
            public readonly AltarWell Well;
            public readonly float Deadline;

            public FallingItem(HeldItemBase item, AltarWell well, float deadline)
            {
                Item = item;
                Well = well;
                Deadline = deadline;
            }
        }

        private readonly List<FallingItem> _falling = new();

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private MoneyWallet _wallet;
        private RemnantPayoutRate _rate;
        private CrewLossLedger _ledger;
        private RequisitionDirector _requisitions;

        [Tooltip("Players within this radius of the well mouth feel the altar's verdict.")]
        [SerializeField, Min(0f)] private float _shakeRadius = 25f;

        private void Awake()
        {
            _wallet = GetComponent<MoneyWallet>();
            _rate = GetComponent<RemnantPayoutRate>();
            _ledger = RunSystems.Find<CrewLossLedger>(this);
            _requisitions = GetComponent<RequisitionDirector>();
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _registry.Value.Register(this);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            _falling.Clear();
        }

        private void Update()
        {
            if (!IsServer || _falling.Count == 0) return;

            for (int i = _falling.Count - 1; i >= 0; i--)
            {
                FallingItem f = _falling[i];
                if (f.Item == null || !f.Item.IsSpawned)
                {
                    _falling.RemoveAt(i);
                    continue;
                }

                bool deep = f.Well != null && f.Item.transform.position.y <= f.Well.DespawnY;
                if (!deep && Time.time < f.Deadline) continue;

                if (!deep) Debug.LogWarning($"[{nameof(AltarIntake)}] {f.Item.name} never reached the well bottom; despawned at " +
                                            $"{f.Item.transform.position:F1} after {_despawnTimeout:F0} s.", this);
                _falling.RemoveAt(i);
                f.Item.Server_RemoveFromWorld();
            }
        }

        /// <summary>Owner of a free item that sank to the credit depth of a well.</summary>
        public void Owner_ReportDeposit(HeldItemBase item)
        {
            if (!IsSpawned) return;
            if (IsServer) Server_Deposit(item);
            else DepositRpc(item.NetworkObject);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void DepositRpc(NetworkObjectReference itemRef, RpcParams rpcParams = default)
        {
            if (!itemRef.TryGet(out NetworkObject netObj) || !netObj.IsSpawned) return;
            if (netObj.OwnerClientId != rpcParams.Receive.SenderClientId)
            {
                Debug.LogWarning($"[{nameof(AltarIntake)}] Client {rpcParams.Receive.SenderClientId} reported {netObj.name} it does not own.", this);
                return;
            }
            if (!netObj.TryGetComponent(out HeldItemBase item)) return;
            Server_Deposit(item);
        }

        private void Server_Deposit(HeldItemBase item)
        {
            if (item == null || !item.NetworkObject.IsSpawned || item.Server_IsConsumed || item.IsHeld.Value) return;

            AltarWell well = Server_FindWell(item.transform.position);
            if (well == null)
            {
                Debug.LogWarning($"[{nameof(AltarIntake)}] {item.name} reported in a well but the server sees it at " +
                                 $"{item.transform.position:F1}, in no shaft. Ignored.", this);
                return;
            }

            if (Server_TryReturnToStation(item, well)) return;

            int remnants = 0;
            int money = Appraise(item, ref remnants);
            int flat = FaceValue(item);
            // Requisition items are counted before anything is consumed (an item counts once: the well eats it).
            bool requested = _requisitions != null && _requisitions.Server_Offer(item, well.MouthPosition);
            if (item is Pouch pouch)
            {
                foreach (HeldItemBase content in pouch.Server_TakeAllContents())
                {
                    if (content == null || !content.NetworkObject.IsSpawned) continue;
                    money += Appraise(content, ref remnants);
                    flat += FaceValue(content);
                    if (_requisitions != null && _requisitions.Server_Offer(content, well.MouthPosition)) requested = true;
                    content.Server_RemoveFromWorld();
                }
            }

            // A dead crewmate's corpse pays nothing but lifts its death penalty (RemnantRateDirector).
            bool corpseReturned = item is PlayerCorpse corpse && _ledger != null && _ledger.Server_TryReturnCorpse(corpse);

            item.Server_MarkConsumed();
            _falling.Add(new FallingItem(item, well, Time.time + _despawnTimeout));

            // The coefficient applies to the whole deposit (a pouch rounds once, not per item).
            int baseMoney = money;
            // Banknotes pay their face value on top, outside the rate (money, not loot).
            money = _rate.Apply(baseMoney) + flat;
            if (money > 0) _wallet.Server_Issue(money, $"{item.name} deposited, base {baseMoney} at {RemnantPayoutRate.Format(_rate.Percent)} + {flat} in notes");
            else if (!corpseReturned) Debug.Log($"[{nameof(AltarIntake)}] {item.name} deposited: {(remnants > 0 ? "remnant of no value" : "not a remnant, nothing issued")}.", this);

            bool valuable = remnants > 0 || flat > 0;
            VerdictToAll(well.MouthPosition, valuable || corpseReturned || requested, requisitionOnly: requested && !valuable && !corpseReturned);
        }

        /// <summary>
        /// Anti-grief: the station is a safe lobby, so the well never eats useful items. Coal reappears in the free coal
        /// box, anything else under the ceiling beside it, both with zero speed. Remnants, corpses and pouches holding
        /// remnants are what the altar is for and go through the deposit.
        /// </summary>
        private bool Server_TryReturnToStation(HeldItemBase item, AltarWell well)
        {
            if (item is PlayerCorpse || IsSellable(item) || IsRequested(item)) return false;

            // Same verdict as any non-remnant deposit; this early return used to skip it.
            VerdictToAll(well.MouthPosition, false, false);

            ShopCoalBox box = null;
            float best = float.MaxValue;
            foreach (ShopCoalBox candidate in _registry.Value.GetAll<ShopCoalBox>())
            {
                if (candidate == null) continue;
                float d = (candidate.transform.position - well.MouthPosition).sqrMagnitude;
                if (d < best) (best, box) = (d, candidate);
            }
            if (box == null)
            {
                Debug.LogWarning($"[{nameof(AltarIntake)}] No coal box to return {item.name} to; it falls down the well.", this);
                return false;
            }

            bool coal = item is CoalSmall or CoalBig;
            Vector3 target = coal ? box.RefundPoint() : box.CeilingPoint();
            ulong owner = item.OwnerClientId;
            if (item.IsOwner) item.Owner_Teleport(target);
            else ReturnRpc(item.NetworkObject, WorldOrigin.ToShared(target), RpcTarget.Single(owner, RpcTargetUse.Temp));
            return true;
        }

        /// <summary>Items the live requisition asks for go down the well (meat, notes, frost coal) instead of back.</summary>
        private bool IsRequested(HeldItemBase item) =>
            _requisitions != null && (_requisitions.Server_Wants(item) || (item is Pouch pouch && _requisitions.Server_WantsAnyIn(pouch)));

        /// <summary>What the altar buys: a Remnant, or a pouch holding at least one.</summary>
        public static bool IsSellable(HeldItemBase item) => item is Remnant or Banknote || (item is Pouch pouch && PouchHoldsRemnant(pouch));

        private static bool PouchHoldsRemnant(Pouch pouch)
        {
            var contents = new List<HeldItemBase>();
            pouch.GetContents(contents);
            foreach (HeldItemBase content in contents)
                if (content is Remnant or Banknote) return true;
            return false;
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void ReturnRpc(NetworkObjectReference itemRef, Vector3 sharedPosition, RpcParams rpcParams)
        {
            if (!itemRef.TryGet(out NetworkObject netObj) || !netObj.IsSpawned || !netObj.IsOwner) return;
            if (netObj.TryGetComponent(out HeldItemBase item) && !item.IsHeld.Value) item.Owner_Teleport(WorldOrigin.FromShared(sharedPosition));
        }

        private AltarWell Server_FindWell(Vector3 itemPosition)
        {
            foreach (AltarWell well in _registry.Value.GetAll<AltarWell>())
                if (well != null && well.ContainsColumn(itemPosition, _shaftTolerance)) return well;
            return null;
        }

        private static int Appraise(HeldItemBase item, ref int remnants)
        {
            if (item is not Remnant remnant) return 0;
            remnants++;
            return remnant.Money;
        }

        private static int FaceValue(HeldItemBase item) => item is Banknote note ? note.FaceValue : 0;

        private void VerdictToAll(Vector3 mouth, bool accepted, bool requisitionOnly) =>
            VerdictRpc(WorldOrigin.ToShared(mouth), accepted, requisitionOnly);

        [Rpc(SendTo.Everyone)]
        private void VerdictRpc(Vector3 sharedMouth, bool accepted, bool requisitionOnly)
        {
            Vector3 mouth = WorldOrigin.FromShared(sharedMouth);
            // Every peer shakes itself by distance, evenly fading: a long rumble on a sale, a short weak one on a refusal.
            if (accepted) CameraShake.LocalAt(mouth, _shakeRadius, CameraShake.Strength.Medium, 3.5f, smooth: true);
            else CameraShake.LocalAt(mouth, _shakeRadius, CameraShake.Strength.Light, 1.2f, smooth: true);

            AudioTuningSO.StationSection st = AudioTuningSO.Instance.Station;
            SfxCue cue = !accepted ? st.altarReject : requisitionOnly && st.altarRequisition.IsSet ? st.altarRequisition : st.altarAccept;
            if (!cue.IsSet) return;
            _audio.Value.PlaySFX(cue.sfx, mouth, cue.tune.volume, cue.tune.Rolloff());
        }
    }
}
