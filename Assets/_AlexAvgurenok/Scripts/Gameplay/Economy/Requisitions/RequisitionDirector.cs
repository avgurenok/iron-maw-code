using System;
using System.Collections.Generic;
using Avgurenok.API;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server: the Institute requisition of the current leg. The cab printer asks for one at station k after the
    /// conditions sheet (<see cref="Server_TryIssue"/>); it is filled only in the well of station k + 1, during that
    /// dwell (items dropped at k never count: the order is for what the leg yields). Leg loot (frost centers, trail
    /// notes) must come from leg k itself, so nothing hoarded on earlier legs counts. Each item counts once (the well
    /// consumes it). Filling pays bonus money and a permanent payout rate term that deaths never reset
    /// (RemnantRateDirector). Lives on RunSystems/Economy, recreated with the run.
    /// </summary>
    [RequireComponent(typeof(MoneyWallet), typeof(RemnantRateDirector))]
    public class RequisitionDirector : NetworkBehaviour, IRuntimable
    {
        /// <summary>First station that issues a requisition (leg 0 is the tutorial).</summary>
        public const int FirstStation = 1;

        [SerializeField, RequiredValue] private RequisitionSettingsSO _settings;
        // Completion sound: AudioTuning -> Station.requisitionComplete.

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private MoneyWallet _wallet;
        private RemnantRateDirector _rates;
        private sealed class Order
        {
            public Requisition Req;
            public int Progress;
            public bool Filled;
        }

        // The next leg's sheet is issued while still docked at the station where the last one is due:
        // keep both, or that station's order dies before the crew reaches the well.
        private Order _latest = new();
        private Order _prior = new();
        private RequisitionType _previous;
        private int _issuedAt = -1;
        private uint _warnedFavorHash;

        public RequisitionSettingsSO Settings => _settings;
        /// <summary>Server: the latest issued requisition (may be filled or expired).</summary>
        public Requisition Server_Active => _latest.Req;
        public int Server_Progress => _latest.Progress;
        public bool Server_Filled => _latest.Filled;

        private void Awake()
        {
            _wallet = GetComponent<MoneyWallet>();
            _rates = GetComponent<RemnantRateDirector>();
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _registry.Value.Register(this);
        }

        public override void OnNetworkDespawn()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            base.OnNetworkDespawn();
        }

        // ─── Issue ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Server: picks the requisition of the leg out of <paramref name="station"/> (once per station) and returns its sheet.
        /// False while the leg's landmarks or frost fields are still being built: call again later.
        /// </summary>
        public bool Server_TryIssue(int station, out PaperContent content, bool force = false)
        {
            content = default;
            if (!IsServer) return false;
            if (!force && (station == _issuedAt || station < FirstStation)) return false;
            if (!TryCountLeg(station, out int notes, out int frost)) return false;
            ulong seed = ServiceLocator.TryResolve(out IWorldSeedService seeds) && seeds.HasSeed ? seeds.Seed : 0UL;
            Requisition pick = RequisitionRules.Pick(_settings, seed, station, _previous, type => type switch
            {
                RequisitionType.TrailNotes => notes,
                RequisitionType.FrostCenter => frost,
                _ => int.MaxValue,
            });
            if (!pick.IsValid) return false;
            _issuedAt = station;
            Server_Activate(pick);
            Debug.Log($"[{nameof(RequisitionDirector)}] Issued at station {station}: {pick} (leg holds {notes} notes, {frost} frost items).", this);
            content = ToContent(pick);
            return true;
        }

        /// <summary>Server (issue, cheats, tests): makes this the live requisition with no progress.</summary>
        public void Server_Activate(Requisition requisition)
        {
            _prior = _latest;
            _latest = new Order { Req = requisition };
            _previous = requisition.Type;
        }

        /// <summary>
        /// Server (LandmarkLootSpawner): the Remnant prefab an identical-Remnants order wants from leg <paramref name="leg"/>,
        /// so the leg's waiting loot can lean toward it. False when that leg has no such order.
        /// </summary>
        public bool Server_TryGetFavored(int leg, out Remnant prefab)
        {
            prefab = null;
            Requisition req = _latest.Req.IsValid && _latest.Req.Leg == leg ? _latest.Req
                : _prior.Req.IsValid && _prior.Req.Leg == leg ? _prior.Req : default;
            if (req.Type != RequisitionType.Remnants || req.PrefabHash == 0) return false;
            foreach (RequisitionSettingsSO.RemnantEntry e in _settings.Remnants)
                if (e.Prefab != null && e.Prefab.TryGetComponent(out NetworkObject net) && net.PrefabIdHash == req.PrefabHash)
                {
                    prefab = e.Prefab;
                    return true;
                }
            if (_warnedFavorHash != req.PrefabHash)
            {
                _warnedFavorHash = req.PrefabHash; // the spawner asks every scan: log once
                Debug.LogError($"[{nameof(RequisitionDirector)}] Order {req} asks for prefab hash {req.PrefabHash}, absent from {_settings.name}: no loot favor.", this);
            }
            return false;
        }

        /// <summary>Server: the open order due at the station the train is at now, or null.</summary>
        private Order DueHere()
        {
            if (!_registry.Value.TryGetFirst(out StationDirector stations)) return null;
            int station = stations.StationIndex;
            if (_latest.Req.IsValid && _latest.Req.Station == station) return _latest.Filled ? null : _latest;
            if (_prior.Req.IsValid && _prior.Req.Station == station) return _prior.Filled ? null : _prior;
            return null;
        }

        public static PaperContent ToContent(in Requisition r) => new()
        {
            Kind = PaperKind.Requisition,
            Station = (short)r.Station,
            ReqType = r.Type,
            ReqCount = (byte)Mathf.Clamp(r.Count, 0, byte.MaxValue),
            ReqPreset = (byte)r.Preset,
            ReqItem = new FixedString32Bytes(r.Label ?? string.Empty),
            Money = r.Money,
            RateTotalPct = (short)r.RatePercent,
        };

        /// <summary>Trail notes and frost center items the leg out of <paramref name="leg"/> will spawn. False until built.</summary>
        public static bool TryCountLeg(int leg, out int notes, out int frost)
        {
            notes = 0;
            frost = 0;
            foreach (LegLandmarks landmarks in LegLandmarks.All)
            {
                if (landmarks == null || landmarks.Leg != leg) continue;
                if (!landmarks.IsReady) return false;
                foreach (LandmarkLootSpot spot in landmarks.Spots)
                    if (spot.Kind == LandmarkLootKind.Fixed && spot.Note != null && spot.Prefab is PaperSheet) notes++;
            }
            foreach (LegFieldLoot field in LegFieldLoot.All)
            {
                if (field == null || field.Leg != leg) continue;
                if (!field.IsReady) return false;
                foreach (LandmarkLootSpot spot in field.Items)
                    if (spot.Origin == ItemOrigin.FrostCenter) frost++;
            }
            return true;
        }

        // ─── Deposits ───────────────────────────────────────────────────────────

        /// <summary>Server: would the well count this item toward the live requisition right now?</summary>
        public bool Server_Wants(HeldItemBase item)
        {
            if (!IsServer || item == null || item.Server_IsConsumed) return false;
            if (item.Server_Origin == ItemOrigin.CrewBody || item is PlayerCorpse) return false; // Contributors' meat never counts
            Order due = DueHere();
            return due != null && Matches(due.Req, item);
        }

        private static bool Matches(in Requisition req, HeldItemBase item) => req.Type switch
        {
            RequisitionType.Remnants => item is Remnant && item.NetworkObject.PrefabIdHash == req.PrefabHash,
            RequisitionType.Meat => item is Meat || item is MeatCorpse,
            RequisitionType.FrostCenter => item.Server_Origin == ItemOrigin.FrostCenter && item.Server_OriginLeg == req.Leg,
            RequisitionType.TrailNotes => item.Server_Origin == ItemOrigin.TrailNote && item.Server_OriginLeg == req.Leg,
            _ => false,
        };

        private static int Units(HeldItemBase item) => item is MeatCorpse corpse ? Mathf.Max(1, corpse.MeatPieces) : 1;

        /// <summary>Server: true when a pouch holds at least one wanted item.</summary>
        public bool Server_WantsAnyIn(Pouch pouch)
        {
            var contents = new List<HeldItemBase>();
            pouch.GetContents(contents);
            foreach (HeldItemBase content in contents)
                if (Server_Wants(content)) return true;
            return false;
        }

        /// <summary>
        /// Server, AltarIntake: counts an item that just went down a well (call before it is marked consumed).
        /// Returns true when it counted.
        /// </summary>
        public bool Server_Offer(HeldItemBase item, Vector3 wellMouth)
        {
            if (!Server_Wants(item)) return false;
            Order due = DueHere();
            // A whole carcass counts every piece it still holds; the surplus over the order is lost.
            due.Progress = Mathf.Min(due.Req.Count, due.Progress + Units(item));
            if (due.Progress < due.Req.Count)
            {
                ProgressRpc(due.Progress, due.Req.Count);
                return true;
            }
            Fill(due, wellMouth, "requisition filled");
            return true;
        }

        /// <summary>Server (cheat): fills the requisition due here (else the latest) as if the last item went in.</summary>
        public bool Server_CheatFill(Vector3 at)
        {
            if (!IsServer) return false;
            Order order = DueHere() ?? _latest;
            if (order.Filled || !order.Req.IsValid) return false;
            Fill(order, at, "requisition filled (cheat)");
            return true;
        }

        private void Fill(Order order, Vector3 at, string reason)
        {
            order.Progress = order.Req.Count;
            order.Filled = true;
            _wallet.Server_Issue(order.Req.Money, $"{reason}: {order.Req}");
            _rates.Server_AddPermanentBonus(order.Req.RatePercent, $"{reason}: {order.Req}");
            Debug.Log($"[{nameof(RequisitionDirector)}] Filled: {order.Req}.", this);
            FilledRpc(at, order.Req.Money, order.Req.RatePercent);
        }

        [Rpc(SendTo.Everyone)]
        private void ProgressRpc(int progress, int count) =>
            ShowNotice(Loc.F("REQUISITION {0}/{1}", progress, count));

        [Rpc(SendTo.Everyone)]
        private void FilledRpc(Vector3 mouth, int money, int ratePercent)
        {
            ShowNotice(Loc.F("REQUISITION FILLED: {0}, +{1}%", MoneyText.Format(money), ratePercent));
            SfxCue cue = AudioTuningSO.Instance.Station.requisitionComplete;
            if (!cue.IsSet) return;
            _audio.Value.PlaySFX(cue.sfx, mouth, cue.tune.volume, cue.tune.Rolloff());
        }

        private void ShowNotice(string text)
        {
            if (_registry.Value.TryGetFirst(out ContributorNotice notice)) notice.Show(text);
            else Debug.LogWarning($"[{nameof(RequisitionDirector)}] No ContributorNotice for '{text}'.", this);
        }
    }
}
