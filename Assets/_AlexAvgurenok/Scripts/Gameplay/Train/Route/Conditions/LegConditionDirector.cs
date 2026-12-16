using System;
using System.Collections.Generic;
using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Replicated condition of the leg out of <see cref="Station"/>.</summary>
    public struct LegConditionState : INetworkSerializable, IEquatable<LegConditionState>
    {
        /// <summary>Station the leg departs from; -1 = nothing rolled yet.</summary>
        public short Station;
        /// <summary>LegConditionSettingsSO index.</summary>
        public byte Index;
        /// <summary>Rerolls paid at this station.</summary>
        public byte Rerolls;
        /// <summary>The train departed: the condition is in force and can't change.</summary>
        public bool Locked;
        /// <summary>
        /// Settings index + 1 of the leg just driven (0 = none): still in force while the train pulls in, since this
        /// station's sheet is rolled at the arrival trigger already. Cleared on docking.
        /// </summary>
        public byte Held;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Station);
            serializer.SerializeValue(ref Index);
            serializer.SerializeValue(ref Rerolls);
            serializer.SerializeValue(ref Locked);
            serializer.SerializeValue(ref Held);
        }

        public bool Equals(LegConditionState o) =>
            Station == o.Station && Index == o.Index && Rerolls == o.Rerolls && Locked == o.Locked && Held == o.Held;
        public override bool Equals(object obj) => obj is LegConditionState o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(Station, Index, Rerolls, Locked, Held);
    }

    /// <summary>
    /// Server-authoritative leg condition ("moon") of the next leg, shown on the station's Route Advisory board. Arriving
    /// at a new station rolls the first sheet (seeded, by weight; legs before FirstRolledLeg are Normal); a paid reroll
    /// draws from a no-repeat shuffle bag; departure locks it. Also replicates the board's static sheet (leg weather and
    /// surroundings, formerly the fax conditions sheet). Late joiners read both from the variables.
    /// Lives on RunSystems/Route, recreated with the run.
    /// </summary>
    [RuntimeSingle]
    public class LegConditionDirector : NetworkBehaviour, IRuntimable
    {
        private enum Denial : byte { Funds, Locked, NotRevisable }

        private const float RerollShakeSeconds = 2f;
        private const float RerollShakeRadius = 30f;

        private readonly NetworkVariable<LegConditionState> _state = new(
            new LegConditionState { Station = -1 }, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<PaperContent> _advisory = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private readonly List<int> _bag = new();
        private StationDirector _stations;
        private MoneyWallet _wallet;
        private DeterministicRNG _rerollRng;
        private bool _advisoryPending;

        /// <summary>Any machine: the condition or the static sheet changed.</summary>
        public event Action Changed;

        public LegConditionSettingsSO Settings => _stations != null && _stations.LegRules != null ? _stations.LegRules.Conditions : null;
        public LegConditionState State => _state.Value;
        public int Station => _state.Value.Station;
        public bool IsLocked => _state.Value.Locked;
        public int Rerolls => _state.Value.Rerolls;
        public PaperContent Advisory => _advisory.Value;
        public bool HasAdvisory => _advisory.Value.Kind == PaperKind.Advisory && _advisory.Value.Station == _state.Value.Station;

        /// <summary>The sheet on the board (Normal before the first roll or without settings).</summary>
        public LegConditionSO Current => Settings != null ? Settings.Get(_state.Value.Station >= 0 ? _state.Value.Index : 0) : null;

        /// <summary>
        /// What gameplay obeys now; null at a station before departure. The locked condition of the leg being driven,
        /// or, while the train still pulls in, the one of the leg just driven (the board already shows the next sheet).
        /// </summary>
        public LegConditionSO Driving
        {
            get
            {
                LegConditionState s = _state.Value;
                LegConditionSettingsSO settings = Settings;
                if (settings == null) return null;
                if (s.Locked) return Current;
                return s.Held > 0 ? settings.Get(s.Held - 1) : null;
            }
        }

        /// <summary>What gameplay obeys now, Normal at a station before departure.</summary>
        public LegConditionSO InForce
        {
            get
            {
                LegConditionSO driving = Driving;
                return driving != null ? driving : Settings != null ? Settings.Normal : null;
            }
        }

        /// <summary>Price of the next reroll here, with the station's shop inflation.</summary>
        public int RerollPrice
        {
            get
            {
                LegConditionSettingsSO settings = Settings;
                if (settings == null) return 0;
                RouteDifficultySO difficulty = _stations != null ? _stations.Difficulty : null;
                int station = Mathf.Max(0, _state.Value.Station);
                return settings.RerollPrice(_state.Value.Rerolls, difficulty != null ? difficulty.PriceInflation(station) : 1f);
            }
        }

        /// <summary>Rerolls are taken: docked at the station the sheet belongs to, not departing.</summary>
        public bool CanReroll => IsOpenAtStation && _state.Value.Station >= Settings.FirstRevisableLeg; // the tutorial leg is never revisable

        /// <summary>The tutorial leg's board: the revision hint is shown, but a revision is refused with a warning.</summary>
        public bool IsRevisionRefused => IsOpenAtStation && _state.Value.Station < Settings.FirstRevisableLeg;

        private bool IsOpenAtStation => !_state.Value.Locked && _stations != null && _stations.Phase == StationPhase.Docked
                                        && _stations.StationIndex == _state.Value.Station && Settings != null && Settings.Count > 1;

        private void Awake()
        {
            _stations = RunSystems.Find<StationDirector>(this);
            _wallet = RunSystems.Find<MoneyWallet>(this);
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _state.OnValueChanged += HandleStateChanged;
            _advisory.OnValueChanged += HandleAdvisoryChanged;
            _registry.Value.Register(this);
        }

        public override void OnNetworkDespawn()
        {
            _state.OnValueChanged -= HandleStateChanged;
            _advisory.OnValueChanged -= HandleAdvisoryChanged;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            base.OnNetworkDespawn();
        }

        private void HandleStateChanged(LegConditionState previous, LegConditionState current) => Changed?.Invoke();
        private void HandleAdvisoryChanged(PaperContent previous, PaperContent current) => Changed?.Invoke();

        /// <summary>
        /// Server: is the condition of <paramref name="leg"/> final? Legs ahead and the leg out of the station the crew
        /// stands at wait (a reroll may still change it); a driven leg returns its condition.
        /// </summary>
        public bool Server_TryGetResolved(int leg, out LegConditionSO condition)
        {
            condition = Settings != null ? Settings.Normal : null;
            LegConditionState s = _state.Value;
            if (Settings == null) return true;
            if (leg == s.Station - 1 && s.Held > 0)
            {
                condition = Settings.Get(s.Held - 1);
                return true;
            }
            if (leg < s.Station) return true;
            if (leg > s.Station || !s.Locked) return false;
            condition = Current;
            return true;
        }

        /// <summary>
        /// The condition the leg out of <paramref name="station"/> runs under as far as anyone knows now: the board's
        /// sheet for the current station (even before the lock), Normal otherwise.
        /// </summary>
        public LegConditionSO PlannedFor(int station) =>
            _state.Value.Station == station ? Current : Settings != null ? Settings.Normal : null;

        // ─── Server tick ─────────────────────────────────────────────────────────

        private void Update()
        {
            if (!IsServer || !IsSpawned || _stations == null || !_stations.IsSpawned || Settings == null) return;
            int k = _stations.StationIndex;
            LegConditionState s = _state.Value;
            // The arrival trigger rolls the sheet, so the board is filled before the crew steps off.
            if (_stations.IsStopping && s.Station != k) Server_BeginStation(k, s);
            else if (s.Station < 0) Server_BeginStation(k, s); // spawned mid-leg (restart edge): roll and lock below
            s = _state.Value;
            if (!_stations.IsStopping && s.Station == k && !s.Locked) Server_Lock();
            if (s.Held > 0 && _stations.Phase == StationPhase.Docked)
            {
                s.Held = 0; // docked: the leg behind is over
                _state.Value = s;
            }
            if (_advisoryPending) Server_TryPublishAdvisory();
        }

        private void Server_BeginStation(int k, LegConditionState previous)
        {
            // Pulling in: the leg just driven keeps its condition (fog, dogs) until the train docks.
            byte held = _stations.Phase == StationPhase.Arriving && previous.Locked && previous.Station == k - 1
                ? (byte)(previous.Index + 1) : (byte)0;
            ulong seed = ServiceLocator.TryResolve(out IWorldSeedService seeds) && seeds.HasSeed ? seeds.Seed : 0UL;
            int index = LegConditionRules.RollFirst(Settings, k, new DeterministicRNG(DeterministicRNG.Derive(seed, LegConditionRules.StreamPrefix + k)));
            _rerollRng = new DeterministicRNG(DeterministicRNG.Derive(seed, $"{LegConditionRules.StreamPrefix}Reroll.{k}"));
            LegConditionRules.Refill(_bag, Settings.Count, index);
            _state.Value = new LegConditionState { Station = (short)k, Index = (byte)index, Held = held };
            _advisoryPending = true;
            Debug.Log($"[{nameof(LegConditionDirector)}] Station {k}: {Settings.Get(index).Key}.", this);
        }

        private void Server_Lock()
        {
            LegConditionState s = _state.Value;
            s.Locked = true;
            _state.Value = s;
            Debug.Log($"[{nameof(LegConditionDirector)}] Leg {s.Station} departs under {Current.Key} ({s.Rerolls} rerolls).", this);
        }

        private void Server_TryPublishAdvisory()
        {
            int k = _state.Value.Station;
            if (k < 0 || !_stations.Server_TryGetLegPlan(k, out float meters, out float seconds)) return;
            _advisoryPending = false;
            _advisory.Value = LegAdvisorySheet.Build(_stations, Settings, k, meters, seconds);
        }

        // ─── Reroll ──────────────────────────────────────────────────────────────

        /// <summary>Local player finished the RMB hold on the condition sheet of <paramref name="board"/>.</summary>
        public void Owner_RequestReroll(RouteAdvisoryBoard board)
        {
            if (board == null || Settings == null) return;
            if (!CanReroll)
            {
                ShowNotice(IsRevisionRefused ? Settings.NotRevisableNotice : Settings.LockedNotice);
                return;
            }
            RerollRpc((short)board.StationIndex);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RerollRpc(short station, RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if (!CanReroll || station != _state.Value.Station)
            {
                DeniedRpc((byte)(IsRevisionRefused ? Denial.NotRevisable : Denial.Locked), RpcTarget.Single(sender, RpcTargetUse.Temp));
                return;
            }
            if (!Server_TryGetLivingPlayer(sender, out PlayerComponentsContainer player)) return;
            if (!Server_TryFindBoard(station, out RouteAdvisoryBoard board)) return;
            float reach = Settings.MaxReach;
            if ((player.Root.position - board.ConditionSheetPosition).sqrMagnitude > reach * reach)
            {
                Debug.LogWarning($"[{nameof(LegConditionDirector)}] Client {sender} rerolled from {Vector3.Distance(player.Root.position, board.ConditionSheetPosition):F1} m: refused.", this);
                return;
            }
            int price = RerollPrice;
            if (_wallet == null || !_wallet.Server_TrySpend(price, $"leg condition reroll at station {station}"))
            {
                DeniedRpc((byte)Denial.Funds, RpcTarget.Single(sender, RpcTargetUse.Temp));
                return;
            }
            Server_Reroll();
            RerolledRpc(board.ConditionSheetPosition);
        }

        /// <summary>Server: draws the next sheet from the bag (no payment, no checks). False when nothing else exists.</summary>
        public bool Server_Reroll()
        {
            if (!IsServer || Settings == null) return false;
            LegConditionState s = _state.Value;
            _rerollRng ??= new DeterministicRNG((ulong)UnityEngine.Random.Range(int.MinValue, int.MaxValue));
            int next = LegConditionRules.DrawFromBag(_bag, Settings.Count, s.Index, _rerollRng);
            if (next < 0) return false;
            s.Index = (byte)next;
            s.Rerolls = (byte)Mathf.Min(s.Rerolls + 1, byte.MaxValue);
            _state.Value = s;
            _advisoryPending = true; // the stop time may follow the condition
            Debug.Log($"[{nameof(LegConditionDirector)}] Reroll {s.Rerolls} at station {s.Station}: {Settings.Get(next).Key}.", this);
            return true;
        }

        /// <summary>Server (cheats, tests): puts condition <paramref name="index"/> on the board; works mid-leg too.</summary>
        public bool Server_Set(int index)
        {
            if (!IsServer || Settings == null || index < 0 || index >= Settings.Count) return false;
            LegConditionState s = _state.Value;
            if (s.Station < 0) s.Station = (short)(_stations != null ? _stations.StationIndex : 0);
            s.Index = (byte)index;
            _state.Value = s;
            LegConditionRules.Refill(_bag, Settings.Count, index);
            _advisoryPending = true;
            return true;
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void RerolledRpc(Vector3 at)
        {
            LegConditionSettingsSO settings = Settings;
            if (settings == null) return;
            // Decaying rumble on every peer near the board: moderate at the start, fading evenly to zero.
            CameraShake.LocalAt(at, RerollShakeRadius, CameraShake.Strength.Medium, RerollShakeSeconds, smooth: true);
            AudioTuningSO.LegConditionsSection tuning = AudioTuningSO.Instance.LegConditions;
            if (tuning.crumple.IsSet) _audio.Value.PlaySFX(tuning.crumple.sfx, at, tuning.crumple.tune.volume, tuning.crumple.tune.Rolloff());
            // 2D stereo on every peer wherever they stand: the reroll is a station-wide announcement.
            if (tuning.reroll.IsSet) _audio.Value.PlaySFX(tuning.reroll.sfx, at, tuning.reroll.tune.volume, SFXRolloff.TwoD);
        }

        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        private void DeniedRpc(byte denial, RpcParams rpcParams = default)
        {
            if (Settings == null) return;
            ShowNotice((Denial)denial switch
            {
                Denial.Funds => Settings.InsufficientNotice,
                Denial.NotRevisable => Settings.NotRevisableNotice,
                _ => Settings.LockedNotice,
            });
        }

        private void ShowNotice(string text)
        {
            if (_registry.Value.TryGetFirst(out ContributorNotice line)) line.Show(Loc.T(text));
        }

        private bool Server_TryFindBoard(int station, out RouteAdvisoryBoard board)
        {
            foreach (RouteAdvisoryBoard candidate in _registry.Value.GetAll<RouteAdvisoryBoard>())
            {
                if (candidate == null || candidate.StationIndex != station) continue;
                board = candidate;
                return true;
            }
            board = null;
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
