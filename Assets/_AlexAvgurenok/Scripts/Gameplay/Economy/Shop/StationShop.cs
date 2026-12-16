using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Networked half of the station shops. Shop props are local scenery (ShopCounter, ShopCoalBox), so the state and the
    /// sale live here on RunSystems/Economy next to MoneyWallet and are recreated with the run.
    ///
    /// State is only the CURRENT station's: which pedestal spots are sold (bit mask) and how many items each dispenser has
    /// issued (its price rises with every issue and resets at the next station). What lies on the pedestals is rolled on
    /// every machine from the station's shop seed (ShopStock), so nothing about the stock is sent.
    ///
    /// Sale (server): docked at that station, buyer alive and within reach of the goods, goods still there, wallet pays.
    /// Then the item is spawned at the buyer's eye level and handed over like an E pickup; when nothing fits it falls.
    /// Free coal: once per station, when it is docked and fully built, the server fills its coal box.
    /// </summary>
    [RequireComponent(typeof(MoneyWallet))]
    public class StationShop : NetworkBehaviour, IRuntimable
    {
        private enum Denial : byte { Insufficient, Closed }

        [SerializeField, RequiredValue] private StationShopSettingsSO _settings;

        [Header("Hand-over")]
        [Tooltip("Spawn point of a bought item: this high above the buyer's feet ...")]
        [SerializeField, Min(0f)] private float _eyeHeight = 1.55f;
        [Tooltip("... and this far in front of them, m.")]
        [SerializeField, Min(0f)] private float _eyeForward = 0.6f;

        [Header("Free coal")]
        [Tooltip("Seconds between two coal pieces dropped into the box, so they settle instead of exploding apart.")]
        [SerializeField, Min(0f)] private float _coalDropInterval = 0.35f;
        [Tooltip("For this long after landing, lumps pushed apart move at most _coalSettleSpeed (they stay in the crate), s.")]
        [SerializeField, Min(0f)] private float _coalSettleSeconds = 2f;
        [SerializeField, Min(0.05f)] private float _coalSettleSpeed = 0.4f;

        private readonly NetworkVariable<int> _station = new(
            -1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<ulong> _sold = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<byte> _coalIssued = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<byte> _adrenalinIssued = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private readonly Dictionary<int, (ulong Seed, ShopStock Stock)> _stocks = new();
        private readonly Queue<(HeldItemBase Prefab, Vector3 Position)> _coalQueue = new();
        private MoneyWallet _wallet;
        private StationDirector _stations;
        private int _coalFilledFor = -1;
        private float _nextCoalAt;
        private float _coalBoxYaw;

        public StationShopSettingsSO Settings => _settings;
        public MoneyWallet Wallet => _wallet;

        /// <summary>Every machine: sold spots or dispenser counts changed (or the shop moved to another station).</summary>
        public event Action StateChanged;

        private void Awake() => _wallet = GetComponent<MoneyWallet>();

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _station.OnValueChanged += HandleIntChanged;
            _sold.OnValueChanged += HandleMaskChanged;
            _coalIssued.OnValueChanged += HandleByteChanged;
            _adrenalinIssued.OnValueChanged += HandleByteChanged;
            _registry.Value.Register(this);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _station.OnValueChanged -= HandleIntChanged;
            _sold.OnValueChanged -= HandleMaskChanged;
            _coalIssued.OnValueChanged -= HandleByteChanged;
            _adrenalinIssued.OnValueChanged -= HandleByteChanged;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            _coalQueue.Clear();
        }

        private void HandleIntChanged(int _, int __) => StateChanged?.Invoke();
        private void HandleMaskChanged(ulong _, ulong __) => StateChanged?.Invoke();
        private void HandleByteChanged(byte _, byte __) => StateChanged?.Invoke();

        // ─── Queries (every machine) ─────────────────────────────────────────────

        /// <summary>The stock of a built station, rolled locally from its plan's shop seed and cached.</summary>
        public ShopStock StockFor(StationSite site)
        {
            if (site == null || site.Plan == null) return null;
            ulong seed = site.Plan.ShopSeed;
            if (_stocks.TryGetValue(site.Index, out var cached) && cached.Seed == seed) return cached.Stock;
            ShopStock stock = ShopStock.Roll(_settings, seed);
            _stocks[site.Index] = (seed, stock);
            return stock;
        }

        public bool IsSold(int station, ShopCategory category, int spot) =>
            station == _station.Value && spot >= 0 && spot < ShopStock.MaxSpots
            && (_sold.Value & (1UL << ShopStock.SoldBit(category, spot))) != 0;

        public int IssuedAt(int station, ShopCategory category)
        {
            if (station != _station.Value) return 0;
            return category switch
            {
                ShopCategory.CoalDispenser => _coalIssued.Value,
                ShopCategory.AdrenalinDispenser => _adrenalinIssued.Value,
                _ => 0,
            };
        }

        /// <summary>Coal skips route inflation (2026-11-27): its demand already grows with the legs (drain, length).</summary>
        public int DispenserPrice(int station, ShopCategory category)
        {
            int price = StationShopSettingsSO.DispenserPrice(_settings.GetDispenser(category), IssuedAt(station, category));
            return category == ShopCategory.CoalDispenser ? price : Inflate(price, station);
        }

        /// <summary>Pedestal price at a station: the base price times the route's inflation (same on every machine).</summary>
        public int PedestalPrice(int station, ShopGoods goods) => goods == null ? StationShopSettingsSO.MaxPrice : Inflate(goods.Price, station);

        /// <summary>Route difficulty: goods get dearer station by station, Remnants do not.</summary>
        private int Inflate(int price, int station)
        {
            ResolveStations();
            RouteDifficultySO difficulty = _stations != null ? _stations.Difficulty : null;
            return difficulty != null && price < StationShopSettingsSO.MaxPrice
                ? Mathf.Min(StationShopSettingsSO.MaxPrice, difficulty.Inflate(price, station))
                : price;
        }

        /// <summary>The counter at this station takes orders: docked there, not departing.</summary>
        public bool IsOpenAt(int station)
        {
            ResolveStations();
            return _stations != null && _stations.Phase == StationPhase.Docked && _stations.StationIndex == station;
        }

        // ─── Purchase ────────────────────────────────────────────────────────────

        /// <summary>Local player's order; the server decides. The goods' counter already checked what it could.</summary>
        public void RequestBuy(int station, ShopCategory category, int spot) =>
            BuyRpc(station, (byte)category, (byte)Mathf.Clamp(spot, 0, byte.MaxValue));

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void BuyRpc(int station, byte categoryByte, byte spot, RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            var category = (ShopCategory)categoryByte;
            if (!Enum.IsDefined(typeof(ShopCategory), category)) return;

            if (!IsOpenAt(station) || station != _station.Value)
            {
                DenyTo(sender, Denial.Closed);
                return;
            }
            if (!Server_TryGetLivingPlayer(sender, out PlayerComponentsContainer buyer)) return;
            if (!Server_TryFindCounter(station, category, out IShopCounter counter))
            {
                Debug.LogWarning($"[{nameof(StationShop)}] Order for {category} at station {station}: the server has no such counter built.", this);
                return;
            }
            if (!counter.TryGetGoodsPosition(spot, out Vector3 goodsAt)) return;
            if ((buyer.Root.position - goodsAt).sqrMagnitude > _settings.MaxBuyDistance * _settings.MaxBuyDistance)
            {
                Debug.LogWarning($"[{nameof(StationShop)}] Client {sender} ordered {category} from {Vector3.Distance(buyer.Root.position, goodsAt):F1} m: refused.", this);
                return;
            }

            HeldItemBase prefab;
            int price;
            if (category.IsDispenser())
            {
                ShopDispenserGoods goods = _settings.GetDispenser(category);
                if (goods == null || goods.Prefab == null) return;
                prefab = goods.Prefab;
                price = DispenserPrice(station, category);
            }
            else
            {
                ShopStock stock = StockFor(counter.Site);
                ShopGoods goods = _settings.GetPedestal(category);
                if (stock == null || goods == null || !stock.TryGetPrefab(_settings, category, spot, out prefab)) return;
                if (spot >= counter.SpotCount || IsSold(station, category, spot)) return;
                price = PedestalPrice(station, goods);
            }

            if (!_wallet.Server_TrySpend(price, $"{prefab.name} at station {station}"))
            {
                DenyTo(sender, Denial.Insufficient);
                return;
            }

            if (category.IsDispenser()) Server_CountIssue(category);
            else _sold.Value |= 1UL << ShopStock.SoldBit(category, spot);

            Server_HandOver(prefab, buyer, category.IsDispenser() ? null : (counter.Site.Plan.ShopSeed, category, spot));
        }

        private void Server_CountIssue(ShopCategory category)
        {
            if (category == ShopCategory.CoalDispenser) _coalIssued.Value = (byte)Mathf.Min(_coalIssued.Value + 1, byte.MaxValue);
            else if (category == ShopCategory.AdrenalinDispenser) _adrenalinIssued.Value = (byte)Mathf.Min(_adrenalinIssued.Value + 1, byte.MaxValue);
        }

        /// <summary>Spawned at the buyer's eye level in front of them and given like an E pickup; it falls when nothing fits.</summary>
        private void Server_HandOver(HeldItemBase prefab, PlayerComponentsContainer buyer, (ulong ShopSeed, ShopCategory Category, int Spot)? pedestal)
        {
            Transform root = buyer.Root;
            Vector3 forward = Vector3.ProjectOnPlane(root.forward, Vector3.up).normalized;
            Vector3 at = root.position + Vector3.up * _eyeHeight + forward * _eyeForward;
            HeldItemBase item = Instantiate(prefab, at, Quaternion.LookRotation(forward, Vector3.up));
            // The variant the display showed (beacon color), derived from the same spot key.
            if (pedestal is { } p && item.TryGetComponent(out IShopVariant variant))
                variant.Server_SetShopVariant(p.ShopSeed, p.Category, p.Spot);
            item.NetworkObject.Spawn(destroyWithScene: true);
            // Item prefabs spawn without observers (WorldItemInterestService); a remote buyer must see it first.
            ulong buyerId = buyer.HeldItems.OwnerClientId;
            if (!item.NetworkObject.IsNetworkVisibleTo(buyerId)) item.NetworkObject.NetworkShow(buyerId);
            item.Server_ReleaseAsFreshSpawn(Vector3.zero, Vector3.zero);
            PurchasedRpc(at);
            Server_GiveNextFrame(item, buyer).Forget();
        }

        /// <summary>
        /// NetworkShow of an object spawned this frame is deferred to the end of the frame, while RPCs go out at once:
        /// the equip RPC would reach the client before the object does. Give it a frame later.
        /// </summary>
        private async UniTaskVoid Server_GiveNextFrame(HeldItemBase item, PlayerComponentsContainer buyer)
        {
            bool canceled = await UniTask.NextFrame(destroyCancellationToken).SuppressCancellationThrow();
            if (canceled || item == null || !item.IsSpawned || buyer == null) return;
            if (item is Hat hat && buyer.HatWearer != null) buyer.HatWearer.Server_GiveWorn(hat);
            else if (buyer.HeldItems != null) buyer.HeldItems.Server_GiveAsPickup(item);
        }

        private void DenyTo(ulong clientId, Denial denial) =>
            DeniedRpc((byte)denial, RpcTarget.Single(clientId, RpcTargetUse.Temp));

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void PurchasedRpc(Vector3 at) => PlayCue(AudioTuningSO.Instance.Station.shopPurchase, at);

        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        private void DeniedRpc(byte denial, RpcParams rpcParams = default) =>
            ShowRefusal((Denial)denial == Denial.Closed ? _settings.ClosedNotice : _settings.InsufficientNotice, null);

        /// <summary>Local refusal feedback: the machine's notice under the crosshair and the denied sound.</summary>
        public void ShowRefusal(string notice, Vector3? at)
        {
            if (_registry.Value.TryGetFirst(out ContributorNotice line)) line.Show(Loc.T(notice));
            if (at.HasValue) PlayCue(AudioTuningSO.Instance.Station.shopDenied, at.Value);
        }

        private void PlayCue(SfxCue cue, Vector3 at)
        {
            if (!cue.IsSet) return;
            _audio.Value.PlaySFX(cue.sfx, at, cue.tune.volume, cue.tune.Rolloff());
        }

        // ─── Server tick: station change, free coal ──────────────────────────────

        private void Update()
        {
            if (!IsServer || !IsSpawned) return;
            ResolveStations();
            if (_stations == null) return;

            int k = _stations.StationIndex;
            if (_stations.IsStopping && k != _station.Value)
            {
                _station.Value = k;
                _sold.Value = 0;
                _coalIssued.Value = 0;
                _adrenalinIssued.Value = 0;
            }

            if (_stations.IsStopping && _coalFilledFor != k) Server_TryFillCoalBox(k);
            Server_DropQueuedCoal();
        }

        private void Server_TryFillCoalBox(int station)
        {
            StationSite site = _stations.GetSite(station);
            if (site == null || !site.HasParts(StationParts.All)) return;
            _coalFilledFor = station;

            ShopCoalBox box = null;
            foreach (ShopCoalBox candidate in _registry.Value.GetAll<ShopCoalBox>())
                if (candidate != null && candidate.StationIndex == station) box = candidate;
            if (box == null)
            {
                Debug.LogWarning($"[{nameof(StationShop)}] Station {station} has no coal box: no free coal there.", this);
                return;
            }

            // Station 0: fixed and generous, it must stoke the boiler for the first departure. Later: a few pieces,
            // a little more down the route as the legs eat more fuel.
            var rng = new DeterministicRNG(DeterministicRNG.Derive(site.Plan.ShopSeed, "Coal"));
            int small = station == 0
                ? _settings.StartCoalSmall
                : rng.Range(_settings.StationCoalSmall.x, Mathf.Max(_settings.StationCoalSmall.x, _settings.StationCoalSmall.y) + 1)
                  + _settings.StationCoalBonus(station);
            int big = station == 0 ? _settings.StartCoalBig : 0;

            _coalBoxYaw = box.transform.eulerAngles.y;
            int n = 0;
            for (int i = 0; i < big; i++) _coalQueue.Enqueue((_settings.CoalBig, box.DropPoint(n++, rng)));
            for (int i = 0; i < small; i++) _coalQueue.Enqueue((_settings.CoalSmall, box.DropPoint(n++, rng)));

            // Rare bonus: a cigarette pack among the coal. Own RNG stream so the coal counts above never shift.
            bool pack = false;
            if (_settings.BonusPack != null && station >= _settings.BonusPackFromStation)
            {
                var packRng = new DeterministicRNG(DeterministicRNG.Derive(site.Plan.ShopSeed, "CoalBonusPack"));
                pack = packRng.NextFloat() < _settings.BonusPackChance;
                if (pack) _coalQueue.Enqueue((_settings.BonusPack, box.DropPoint(n++, packRng)));
            }
            Debug.Log($"[{nameof(StationShop)}] Station {station}: {small} small + {big} big coal{(pack ? " + cigarette pack" : string.Empty)} into the free box.", this);
        }

        private void Server_DropQueuedCoal()
        {
            if (_coalQueue.Count == 0 || Time.time < _nextCoalAt) return;
            _nextCoalAt = Time.time + _coalDropInterval;
            (HeldItemBase prefab, Vector3 at) = _coalQueue.Dequeue();
            if (prefab == null) return;
            // Upright and square to the crate (a turned big lump is 1.1 m across its diagonal and shoves its neighbours
            // over the wall); only a few degrees of play so the heap doesn't look stacked.
            float heading = 90f * UnityEngine.Random.Range(0, 4) + UnityEngine.Random.Range(-4f, 4f);
            HeldItemBase coal = Instantiate(prefab, at, Quaternion.Euler(0f, _coalBoxYaw + heading, 0f));
            coal.NetworkObject.Spawn(destroyWithScene: true);
            coal.Server_ReleaseAsFreshSpawnSettled(_coalSettleSeconds, _coalSettleSpeed);
        }

        /// <summary>Cheat: put everything back on this station's pedestals and reset the dispenser prices.</summary>
        public void Server_CheatRestock()
        {
            if (!IsServer) return;
            _sold.Value = 0;
            _coalIssued.Value = 0;
            _adrenalinIssued.Value = 0;
        }

        /// <summary>Cheat: fill the current station's coal box again.</summary>
        public void Server_CheatRefillCoal()
        {
            if (!IsServer) return;
            _coalFilledFor = -1;
        }

        // ─── Helpers ─────────────────────────────────────────────────────────────

        private void ResolveStations()
        {
            if (_stations == null) _registry.Value.TryGetFirst(out _stations);
        }

        private bool Server_TryFindCounter(int station, ShopCategory category, out IShopCounter counter)
        {
            foreach (IShopCounter candidate in _registry.Value.GetAll<IShopCounter>())
            {
                if (candidate == null || (candidate is UnityEngine.Object o && o == null) || candidate.StationIndex != station || candidate.Category != category) continue;
                counter = candidate;
                return true;
            }
            counter = null;
            return false;
        }

        private bool Server_TryGetLivingPlayer(ulong clientId, out PlayerComponentsContainer player)
        {
            player = null;
            if (!NetworkManager.ConnectedClients.TryGetValue(clientId, out NetworkClient client)) return false;
            NetworkObject playerObject = client.PlayerObject;
            if (playerObject == null || !playerObject.IsSpawned) return false;
            player = PlayerComponentsContainer.Of(playerObject);
            return player != null && player.Health != null && !player.Health.IsDead;
        }
    }
}
