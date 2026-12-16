using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Avgurenok.Gameplay
{
    /// <summary>The sheet coming out of the printer right now. Content.JobId == 0 means idle.</summary>
    public struct PaperPrintJob : INetworkSerializable, IEquatable<PaperPrintJob>
    {
        public PaperContent Content;
        public double StartedAt;
        public float Duration;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            Content.NetworkSerialize(serializer);
            serializer.SerializeValue(ref StartedAt);
            serializer.SerializeValue(ref Duration);
        }

        public bool Equals(PaperPrintJob other) =>
            Content.Equals(other.Content) && StartedAt.Equals(other.StartedAt) && Duration.Equals(other.Duration);

        public override bool Equals(object obj) => obj is PaperPrintJob other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Content, StartedAt, Duration);
    }

    /// <summary>
    /// The locomotive fax. Prints one sheet at a time from a server queue, so arrival, dispatch and button
    /// presses can never overlap or tear a sheet in two:
    ///   - Arriving at station k (the crew is pulled aboard): a leg report, time and losses of the leg.
    ///   - Docked at k, a random _dispatchDelayRange later (at once if the crew leaves sooner; never at the first station,
    ///     which prints the contributor manual instead): the dispatch for the next leg (route, time, money, payout), then a random
    ///     _requisitionDelayRange after it comes out, the requisition. The leg's weather and condition hang on the
    ///     station's Route Advisory board (LegConditionDirector), not on the fax.
    ///   - E on an idle printer: a doodle, one big symbol, now and then a rude word.
    ///
    /// While a sheet feeds out it is not an item, only a stand-in quad on every machine: it slides out of the
    /// slot in stepper-motor steps, cropped at the slot, its print revealed line by line, all driven by one
    /// replicated job (start time + duration). Once its trailing edge clears the front face, the server spawns
    /// the real PaperSheet at that exact pose, attached to the car before its first physics step, and it drops
    /// the last few centimeters onto the bench. Each machine keeps its stand-in until the real sheet has spawned there, so there is
    /// no blink between the two.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class PaperPrinter : NetworkBehaviour, IInteractable, IBlockableInteractable, IInteractionPrompt, IRuntimable, IGhostInteractable
    {
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int BaseMapStId = Shader.PropertyToID("_BaseMap_ST");

        [Header("References")]
        [SerializeField, RequiredValue] private PaperSheet _sheetPrefab;
        [Tooltip("Frame inside the front output slot: +Z = feed direction, +Y = printed face up.")]
        [SerializeField, RequiredValue] private Transform _feedPath;
        [Tooltip("Stand-in sheet (PaperFeed mesh: leading edge at the pivot, unit width, 1 m back along -Z).")]
        [SerializeField, RequiredValue] private MeshRenderer _feedRenderer;
        [Tooltip("Looping print noise, played while a sheet moves. No clip yet.")]
        [SerializeField] private AudioSource _printLoop;
        [Tooltip("Yellow '!' above the fax while an arrival or dispatch sheet is fresh.")]
        [SerializeField, RequiredValue] private PaperAlertMarker _alert;

        [Header("Outline")]
        [SerializeField] private MeshRenderer[] _outlineRenderers = Array.Empty<MeshRenderer>();

        [Header("Feed")]
        [Tooltip("Distance along the feed path from where the sheet starts inside the slot to the front face (m).")]
        [SerializeField, Min(0f)] private float _mouthDepth = 0.06f;
        [Tooltip("How far the sheet's trailing edge clears the front face before it is let go (m), so the " +
                 "released sheet never starts inside the printer's collider.")]
        [SerializeField, Min(0f)] private float _clearance = 0.03f;
        [SerializeField, Min(0.01f)] private float _feedSpeed = 0.18f;
        [Tooltip("Stepper motor: the sheet moves in this many jumps per second.")]
        [SerializeField, Min(1)] private int _feedStepsPerSecond = 12;
        [Tooltip("Push along the feed when the sheet is let go (m/s).")]
        [SerializeField, Min(0f)] private float _releaseSpeed = 0.25f;
        [Tooltip("Height of the released sheet above the feed path (m).")]
        [SerializeField, Min(0f)] private float _releaseLift = 0.004f;
        [SerializeField, Min(0f)] private float _jobGapSeconds = 0.6f;
        [Tooltip("Longest a finished stand-in waits for the real sheet to spawn here (s).")]
        [SerializeField, Min(0f)] private float _standInHoldSeconds = 2f;

        [Header("Station sheets")]
        [Tooltip("Seconds after docking until the dispatch starts printing (random in min..max).")]
        [SerializeField] private Vector2 _dispatchDelayRange = new(6f, 13f);
        [Tooltip("Seconds after the dispatch comes out until the requisition starts printing (random in min..max).")]
        [SerializeField] private Vector2 _requisitionDelayRange = new(4f, 8f);
        [Tooltip("Seconds after the loading screen clears at the first station until the contributor manual starts printing " +
                 "(the assignment sheet is handed out on spawn instead).")]
        [SerializeField, Min(0f), UnityEngine.Serialization.FormerlySerializedAs("_briefingDelay")] private float _manualDelay = 15f;
        [Tooltip("The '!' stays this long (s).")]
        [SerializeField, Min(0.5f)] private float _alertSeconds = 12f;

        [Header("Doodles")]
        [SerializeField, Range(0f, 1f)] private float _wordChance = 0.12f;
        [Tooltip("Server check: the presser must stand this close (m).")]
        [SerializeField, Min(0.5f)] private float _doodleReach = 4f;
        [SerializeField, Min(0f)] private float _doodleCooldown = 1f;

        [Header("Litter")]
        [Tooltip("Past this many sheets the oldest loose one is recycled, so a bored crew can't bury the train.")]
        [SerializeField, Min(1)] private int _maxSheets = 24;

        private readonly NetworkVariable<PaperPrintJob> _job = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        // Server.
        private readonly Queue<PaperContent> _queue = new();
        private StationDirector _stations;
        private TrainArrivalTimer _timer;
        private CrewLossLedger _ledger;
        private RemnantRateDirector _rates;
        private RemnantPayoutRate _payout;
        private MoneyWallet _wallet;
        private DeathDebtDirector _fines;
        private RescueCoalDrop _rescue;
        private RequisitionDirector _requisitions;
        private IDisposable _stationsSubscription;
        private uint _lastJobId;
        private double _nextStartAt;
        private double _nextDoodleAt;
        private int _reportedArrival;
        private int _dispatchedStation = -1;
        private int _dockedStation = -1;
        private double _dispatchDueAt = -1;
        // Requisition: due _requisitionDelayRange after the dispatch comes out; issued (and drawn) only then.
        private bool _requisitionPending;
        private int _requisitionStation;
        private double _requisitionDueAt = -1;
        // Intro manual: pending only on a train spawned docked at station 0; the clock starts when the host's intro ends.
        private bool _manualPending;
        private double _manualDueAt = -1;

        // Every machine: the stand-in.
        private bool _hintShown;
        private uint _shownJobId;
        private float _standInHoldUntil;
        private Texture2D _standInPrint;
        private MaterialPropertyBlock _block;

        private float SheetLength => _sheetPrefab.SheetSize.y;
        private float EndTravel => _mouthDepth + SheetLength + _clearance;
        private double Now => GameClock.ServerNow(NetworkManager);

        /// <summary>Printing, queued (server) or still showing a finished sheet.</summary>
        public bool IsBusy => _job.Value.Content.JobId != 0 || _shownJobId != 0 || (IsServer && _queue.Count > 0);

        public int Server_QueueLength => _queue.Count;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _registry.Value.Register(this);
            _feedRenderer.enabled = false;

            if (!IsServer) return;
            // Route and economy live on RunSystems, which may spawn before or after the train.
            _stationsSubscription = _registry.Value.Slot<StationDirector>().Bind(stations =>
            {
                Server_BindRun(stations);
                return Server_UnbindRun;
            });
        }

        private void Server_UnbindRun()
        {
            _stations = null;
            _timer = null;
            _ledger = null;
            _rates = null;
            _payout = null;
            _wallet = null;
            _fines = null;
            _rescue = null;
            _requisitions = null;
        }

        private void Server_BindRun(StationDirector stations)
        {
            _stations = stations;
            _timer = RunSystems.Find<TrainArrivalTimer>(stations);
            _ledger = RunSystems.Find<CrewLossLedger>(stations);
            _rates = RunSystems.Find<RemnantRateDirector>(stations);
            _payout = RunSystems.Find<RemnantPayoutRate>(stations);
            _wallet = RunSystems.Find<MoneyWallet>(stations);
            _fines = RunSystems.Find<DeathDebtDirector>(stations);
            _rescue = RunSystems.Find<RescueCoalDrop>(stations);
            _requisitions = RunSystems.Find<RequisitionDirector>(stations);
            // A train spawned mid-route must not report legs it never drove.
            _reportedArrival = _stations.StationIndex;
            _manualPending = _stations.StationIndex == 0 && _stations.Phase == StationPhase.Docked;
        }

        public override void OnNetworkDespawn()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            _stationsSubscription?.Dispose();
            _stationsSubscription = null;
            EndStandIn();
            base.OnNetworkDespawn();
        }

        private void Update()
        {
            if (!IsSpawned) return;
            if (IsServer) ServerTick();
            TickStandIn();
        }

        // ─── Interaction ────────────────────────────────────────────────────────

        // The lowest possible: a fresh sheet lies right at the printer's mouth and is what the player is after.
        // InteractionPredictor still picks it when nothing else is under the crosshair (ties go by distance).
        public int Priority => int.MinValue;

        public bool CanInteract => IsSpawned;

        bool IBlockableInteractable.IsActionBlocked => IsBusy;

        string IInteractionPrompt.InteractionPrompt => IsBusy ? ControlHints.PrinterBusy : ControlHints.PrintDoodle;

        Renderer[] IHighlightable.GetOutlineRenderers() => _outlineRenderers;

        GhostAction IGhostInteractable.GhostAction => GhostAction.Printer;

        public void Interact()
        {
            if (!IsBusy) RequestDoodleRpc();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestDoodleRpc(RpcParams rpcParams = default)
        {
            double now = Now;
            if (IsBusy || now < _nextDoodleAt) return;
            ulong sender = rpcParams.Receive.SenderClientId;
            if (!IsWithinReach(sender)) return;
            if (!PlayerGhost.Server_TryConsume(NetworkManager, sender, GhostAction.Printer)) return;

            _nextDoodleAt = now + _doodleCooldown;
            _queue.Enqueue(Doodle());
        }

        /// <summary>Ghost owner: sends a handwritten note to be printed (queued behind other sheets). The server re-checks it.</summary>
        public void RequestGhostNote(string text)
        {
            string clean = PaperSheetArt.SanitizeNote(text);
            if (string.IsNullOrWhiteSpace(clean) || !IsSpawned) return;
            RequestNoteRpc(new FixedString512Bytes(clean));
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestNoteRpc(FixedString512Bytes text, RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            string clean = PaperSheetArt.SanitizeNote(text.ToString());
            if (string.IsNullOrWhiteSpace(clean))
            {
                Debug.LogWarning($"[{nameof(PaperPrinter)}] Empty note from client {sender} refused.", this);
                return;
            }
            if (!PlayerGhost.Server_TryConsume(NetworkManager, sender, GhostAction.Note)) return;

            _queue.Enqueue(new PaperContent { Kind = PaperKind.Note, NoteText = new FixedString512Bytes(clean) });
            Debug.Log($"[{nameof(PaperPrinter)}] Note from client {sender} queued ({clean.Length} chars).", this);
        }

        private bool IsWithinReach(ulong clientId)
        {
            if (!NetworkManager.ConnectedClients.TryGetValue(clientId, out NetworkClient client) || client.PlayerObject == null)
                return false;
            return (client.PlayerObject.transform.position - transform.position).sqrMagnitude <= _doodleReach * _doodleReach;
        }

        // ─── Server ─────────────────────────────────────────────────────────────

        /// <summary>Server (cheats): prints a sheet of this kind as if its trigger had fired now.</summary>
        public void Server_Print(PaperKind kind)
        {
            if (!IsServer) return;
            int station = _stations != null ? _stations.StationIndex : 0;
            switch (kind)
            {
                case PaperKind.LegReport: _queue.Enqueue(LegReport(Mathf.Max(1, station))); break;
                case PaperKind.Briefing: _queue.Enqueue(new PaperContent { Kind = PaperKind.Briefing, Station = 0 }); break;
                case PaperKind.Dispatch:
                    float meters = 0f, seconds = 0f;
                    _stations?.Server_TryGetLegPlan(station, out meters, out seconds);
                    QueueDispatch(station, meters, seconds);
                    break;
                case PaperKind.Requisition:
                    if (_requisitions != null && _requisitions.Server_TryIssue(station, out PaperContent requisition, force: true))
                        _queue.Enqueue(requisition);
                    else Debug.LogWarning($"[{nameof(PaperPrinter)}] No requisition for station {station} (leg not built or no director).", this);
                    break;
                default: _queue.Enqueue(Doodle()); break;
            }
        }

        private void ServerTick()
        {
            double now = Now;
            WatchStations(now);
            // The leg's landmarks may still be streaming in: retry each tick until the director can count them.
            PaperContent requisition = default;
            if (_requisitionPending && _requisitionDueAt >= 0 && now >= _requisitionDueAt
                && (_requisitions == null || _requisitions.Server_TryIssue(_requisitionStation, out requisition) || IssuedAlready()))
            {
                _requisitionPending = false;
                if (requisition.Kind == PaperKind.Requisition) _queue.Enqueue(requisition);
            }

            PaperPrintJob job = _job.Value;
            if (job.Content.JobId != 0)
            {
                if (now >= job.StartedAt + job.Duration) FinishJob(job, now);
                return;
            }

            if (_queue.Count > 0 && now >= _nextStartAt) StartJob(_queue.Dequeue(), now);
        }

        private void WatchStations(double now)
        {
            if (_stations == null) return;
            StationPhase phase = _stations.Phase;
            int station = _stations.StationIndex;
            WatchIntroManual(now, phase, station);

            // Arrival starts when the crew is pulled aboard, while the train is still rolling in.
            if (phase == StationPhase.Arriving && station > _reportedArrival)
            {
                _reportedArrival = station;
                _queue.Enqueue(LegReport(station));
            }

            if (phase == StationPhase.Docked && _dockedStation != station)
            {
                _dockedStation = station;
                _dispatchDueAt = -1;
            }
            if (_dockedStation != station || station == _dispatchedStation) return;
            // Station 0 prints only the manual (less text for a first shift; the assignment sheet is in hand).
            if (station == 0) return;

            // The clock starts on docking.
            if (_dispatchDueAt < 0)
                _dispatchDueAt = now + Random.Range(_dispatchDelayRange.x, _dispatchDelayRange.y);
            // Leaving before it was due (quick crews, dev paths): print at once.
            bool due = phase != StationPhase.Docked || (_dispatchDueAt >= 0 && now >= _dispatchDueAt);
            if (!due) return;
            // The next station is built over a few frames after the stop; wait for real numbers.
            if (!_stations.Server_TryGetLegPlan(station, out float meters, out float seconds)) return;

            _dispatchedStation = station;
            QueueDispatch(station, meters, seconds);
        }

        private void QueueDispatch(int station, float meters, float seconds)
        {
            _queue.Enqueue(Dispatch(station, meters, seconds));
            // No requisition for the tutorial leg 0: the first one is for leg 1 (station 1 -> 2).
            _requisitionPending = station >= RequisitionDirector.FirstStation;
            _requisitionStation = station;
            _requisitionDueAt = -1;
        }

        private bool IssuedAlready() => _requisitions != null && _requisitions.Server_Active.Station == _requisitionStation + 1;

        private void WatchIntroManual(double now, StationPhase phase, int station)
        {
            if (!_manualPending) return;
            // The crew left before it was due: the sheet would only describe the past.
            if (station != 0 || phase != StationPhase.Docked)
            {
                _manualPending = false;
                return;
            }
            if (_manualDueAt < 0)
            {
                if (!IntroFinishedHere()) return;
                _manualDueAt = now + _manualDelay;
            }
            if (now < _manualDueAt) return;
            _manualPending = false;
            _queue.Enqueue(new PaperContent { Kind = PaperKind.Manual, Seed = Random.Range(1, int.MaxValue) });
        }

        // No loading screen in this scene (dev paths): count from now.
        private bool IntroFinishedHere() =>
            !_registry.Value.TryGetFirst(out LoadingScreenController loading) || loading.IsSequenceCompleted;

        private PaperContent LegReport(int arrivalStation)
        {
            var content = new PaperContent { Kind = PaperKind.LegReport, Station = (short)arrivalStation };
            if (_timer != null && _timer.LastVerdict.IsValid)
                content.Seconds = Mathf.RoundToInt(_timer.LastVerdict.ActualSeconds);
            // The leg window closes on docking; on arrival it already holds every death of the leg.
            if (_ledger != null) content.Deaths = (short)_ledger.CurrentLegDeaths;
            if (_rates != null) FillRates(ref content, _rates.Server_PreviewArrival(content.Deaths), full: true);
            if (_fines != null) content.LegFines = _fines.Server_LegFines(arrivalStation - 1);
            if (_rescue != null) content.EmergencyFine = _rescue.Server_LegFine(arrivalStation - 1);
            return content;
        }

        private static void FillRates(ref PaperContent content, in RateBreakdown rates, bool full)
        {
            content.RateStreak = (short)Mathf.Min(rates.Streak, short.MaxValue);
            // The leg's own gain ("STREAK 3 ... +20%"); PAYOUT carries everything banked so far.
            content.RateStreakPct = (short)Mathf.Min(rates.Gain, short.MaxValue);
            if (!full) return;
            content.RateTotalPct = (short)Mathf.Clamp(rates.Total, short.MinValue, short.MaxValue);
        }

        private PaperContent Dispatch(int station, float meters, float seconds)
        {
            RouteDifficultySO difficulty = _stations != null ? _stations.Difficulty : null;
            var content = new PaperContent
            {
                Kind = PaperKind.Dispatch,
                Station = (short)station,
                Meters = Mathf.RoundToInt(meters),
                Seconds = Mathf.RoundToInt(seconds),
                Money = _wallet != null ? _wallet.IssuedTotal : 0,
                PayoutPct = (short)(_payout != null ? _payout.Percent : 0),
                PricePct = difficulty != null ? OverBase(difficulty.PriceInflation(station + 1)) : (short)0,
            };
            if (_rates != null)
            {
                RateBreakdown next = _rates.Server_PreviewNextLeg();
                FillRates(ref content, next, full: false);
                content.RateTotalPct = (short)Mathf.Clamp(next.Total, short.MinValue, short.MaxValue);
            }
            return content;
        }

        private static short OverBase(float multiplier) =>
            (short)Mathf.Clamp(Mathf.RoundToInt((multiplier - 1f) * 100f), short.MinValue, short.MaxValue);

        private PaperContent Doodle() => new()
        {
            Kind = PaperKind.Doodle,
            Doodle = Random.value < _wordChance
                ? (short)~Random.Range(0, PaperSheetArt.DoodleWordCount)
                : (short)Random.Range(0, PaperSheetArt.DoodleSymbolCount),
        };

        private void StartJob(PaperContent content, double now)
        {
            content.JobId = ++_lastJobId;
            content.Seed = Random.Range(int.MinValue, int.MaxValue);
            _job.Value = new PaperPrintJob { Content = content, StartedAt = now, Duration = EndTravel / _feedSpeed };
        }

        private void FinishJob(PaperPrintJob job, double now)
        {
            GetSheetPose(EndTravel, out Vector3 position, out Quaternion rotation);
            PaperSheet.Server_Spawn(_sheetPrefab.GetComponent<NetworkObject>(), position, rotation, job.Content,
                _feedPath.forward * _releaseSpeed);

            _job.Value = default;
            _nextStartAt = now + _jobGapSeconds;
            if (job.Content.Kind == PaperKind.Dispatch && _requisitionPending)
                _requisitionDueAt = now + Random.Range(_requisitionDelayRange.x, _requisitionDelayRange.y);
            PaperSheet.Server_TrimLitter(_maxSheets);
        }

        /// <summary>Center pose of a whole sheet whose leading edge has traveled <paramref name="travel"/> along the path.</summary>
        private void GetSheetPose(float travel, out Vector3 position, out Quaternion rotation)
        {
            position = _feedPath.TransformPoint(new Vector3(0f, _releaseLift, travel - SheetLength * 0.5f));
            rotation = _feedPath.rotation;
        }

        // ─── Stand-in ───────────────────────────────────────────────────────────

        private void TickStandIn()
        {
            PaperPrintJob job = _job.Value;
            if (job.Content.JobId != 0)
            {
                if (_shownJobId != job.Content.JobId) BeginStandIn(job.Content);

                float elapsed = Mathf.Max(0f, (float)(Now - job.StartedAt));
                float stepped = Mathf.Floor(elapsed * _feedStepsPerSecond) / _feedStepsPerSecond;
                float travel = Mathf.Min(stepped * _feedSpeed, EndTravel);
                ShowStandIn(travel);
                SetLoop(travel < EndTravel);
                _standInHoldUntil = Time.time + _standInHoldSeconds;
                return;
            }

            if (_shownJobId == 0) return;

            // Finished: hold the final pose until the real sheet is spawned on this machine.
            SetLoop(false);
            ShowStandIn(EndTravel);
            if (PaperSheet.IsJobSpawnedLocally(_shownJobId) || Time.time > _standInHoldUntil) EndStandIn();
        }

        private void BeginStandIn(in PaperContent content)
        {
            if (_standInPrint != null) Destroy(_standInPrint);
            _standInPrint = PaperSheetArt.Render(content, _sheetPrefab.Font);
            _shownJobId = content.JobId;

            if (content.Kind is PaperKind.LegReport or PaperKind.Dispatch or PaperKind.Briefing or PaperKind.Requisition or PaperKind.Manual)
            {
                _alert.Show(_alertSeconds);
                ShowFirstPrintHint();
            }

            _block ??= new MaterialPropertyBlock();
            _feedRenderer.GetPropertyBlock(_block);
            _block.SetTexture(BaseMapId, _standInPrint);
            _feedRenderer.SetPropertyBlock(_block);
        }

        /// <summary>The first arrival or dispatch sheet this machine sees come out: a top-of-screen nudge toward the cab printer.</summary>
        private void ShowFirstPrintHint()
        {
            if (_hintShown || !_registry.Value.TryGetFirst(out PrinterHintCaption hint)) return;
            _hintShown = true;
            hint.Show(Loc.T("CHECK THE PRINTER IN THE CAB."));
        }

        /// <summary>The part of the sheet already past the slot; the print is cropped the same way, top of the page first.</summary>
        private void ShowStandIn(float travel)
        {
            float visible = Mathf.Min(travel, SheetLength);
            if (visible <= 0.001f)
            {
                _feedRenderer.enabled = false;
                return;
            }

            Transform standIn = _feedRenderer.transform;
            standIn.localPosition = new Vector3(0f, 0f, travel);
            standIn.localScale = new Vector3(_sheetPrefab.SheetSize.x, 1f, visible);

            float fraction = visible / SheetLength;
            _block.SetVector(BaseMapStId, new Vector4(1f, fraction, 0f, 1f - fraction));
            _feedRenderer.SetPropertyBlock(_block);
            _feedRenderer.enabled = true;
        }

        private void EndStandIn()
        {
            _shownJobId = 0;
            if (_feedRenderer != null) _feedRenderer.enabled = false;
            SetLoop(false);
            if (_standInPrint != null) Destroy(_standInPrint);
            _standInPrint = null;
        }

        private void SetLoop(bool playing)
        {
            if (_printLoop == null || _printLoop.isPlaying == playing) return;
            if (playing) _printLoop.Play();
            else _printLoop.Stop();
        }

#if UNITY_EDITOR
        public void EditorSetup(PaperSheet sheetPrefab, Transform feedPath, MeshRenderer feedRenderer, AudioSource printLoop,
            MeshRenderer[] outline, float mouthDepth, PaperAlertMarker alert)
        {
            _alert = alert;
            _sheetPrefab = sheetPrefab;
            _feedPath = feedPath;
            _feedRenderer = feedRenderer;
            _printLoop = printLoop;
            _outlineRenderers = outline;
            _mouthDepth = mouthDepth;
        }
#endif
    }
}
