using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>What a stuck sheet follows. Sent as a byte: append only.</summary>
    public enum PaperStickMode : byte
    {
        None,
        /// <summary>Static world: the pose is a world pose.</summary>
        World,
        /// <summary>A train car (TrainCarAnchor id), the frame items ride in.</summary>
        TrainAnchor,
        /// <summary>Any spawned NetworkObject root: players, items.</summary>
        NetworkObject,
    }

    public struct PaperStick : INetworkSerializable, IEquatable<PaperStick>
    {
        public PaperStickMode Mode;
        public byte AnchorId;
        public ulong ObjectId;
        public Vector3 LocalPosition;
        public Quaternion LocalRotation;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Mode);
            serializer.SerializeValue(ref AnchorId);
            serializer.SerializeValue(ref ObjectId);
            serializer.SerializeValue(ref LocalPosition);
            serializer.SerializeValue(ref LocalRotation);
        }

        public bool Equals(PaperStick other) =>
            Mode == other.Mode && AnchorId == other.AnchorId && ObjectId == other.ObjectId
            && LocalPosition == other.LocalPosition && LocalRotation == other.LocalRotation;

        public override bool Equals(object obj) => obj is PaperStick other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Mode, AnchorId, ObjectId, LocalPosition);
    }

    /// <summary>
    /// A printed sheet: a Small item carrying an immutable print (<see cref="PaperContent"/>, drawn locally by
    /// <see cref="PaperSheetArt"/>). Printers spawn it with <see cref="Server_Spawn"/>; any other spawn is blank.
    ///
    /// LMB reads it: the sheet rises to fill the reader's view (the pose replicates like any hand pose, so others
    /// see someone holding a sheet to their face) and switches to an unlit material on the reader's machine only,
    /// so it can be read in the dark.
    ///
    /// RMB sticks it to whatever the crosshair hits: static world, a train car, a player or any spawned object.
    /// Sticking works like a hat: the sheet leaves the slots, one owner-written <see cref="PaperStick"/> describes
    /// the target and local pose, and every machine re-derives the pose from it each LateUpdate
    /// (<see cref="PaperStickDriver"/>) while TrainRelativeSync and NetworkTransform stand down. It is followed,
    /// not parented: a despawning player or item must not take the sheet down with it. Picking it up unsticks it.
    /// The owner drops it to physics when the target disappears.
    /// </summary>
    [RequireComponent(typeof(PaperStickDriver))]
    public class PaperSheet : HeldItemBase, IGhostUsableItem
    {
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly Quaternion ReadFacing = Quaternion.Euler(-90f, 0f, 0f);

        [Header("Paper")]
        [SerializeField, RequiredValue] private PaperFontSO _font;
        [SerializeField, RequiredValue] private MeshRenderer _sheetRenderer;
        [Tooltip("Width x length of the sheet (m). Must match the mesh and the collider.")]
        [SerializeField] private Vector2 _size = new(0.34f, 0.48f);

        [Header("Reading")]
        [Tooltip("Same look, unlit, no PSX warp. Swapped in on the reader's machine only.")]
        [SerializeField, RequiredValue] private Material _readingMaterial;
        [Tooltip("Share of the vertical field of view the sheet fills while read.")]
        [SerializeField, Range(0.5f, 1.2f)] private float _readScreenFill = 0.94f;
        [SerializeField, Min(0.01f)] private float _readRaiseTime = 0.15f;
        [Tooltip("The start-of-game manual ignores RMB, the wheel and G this long after it is raised (s); LMB still turns pages.")]
        [SerializeField, Min(0f)] private float _introInputLockSeconds = 3f;
        [Tooltip("Sway/bob left while reading: the sheet is held still before the eyes.")]
        [SerializeField, Range(0f, 1f)] private float _readSway = 0.2f;
        [Tooltip("Rotation of an unread sheet in the hand, CameraRoot space.")]
        [SerializeField] private Vector3 _holdEuler = new(-55f, -12f, 8f);

        [Header("Sticking")]
        [SerializeField, Min(0.5f)] private float _stickReach = 2.2f;
        [SerializeField] private LayerMask _stickMask = Physics.DefaultRaycastLayers;
        [Tooltip("Gap between the sheet and the surface (m), against z-fighting.")]
        [SerializeField, Min(0f)] private float _stickLift = 0.006f;
        [Tooltip("How far behind the collider hit a drawn surface (StickSurface) may still be taken instead (m).")]
        [SerializeField, Min(0f)] private float _surfaceSlack = 0.3f;
        [Tooltip("Lit look with a decal depth offset, so a stuck sheet never sinks into the PSX-snapped wall.")]
        [SerializeField, RequiredValue] private Material _stuckMaterial;
        [Tooltip("Shared with the harpoon launcher's placement preview (Mat_PlacementHologram).")]
        [SerializeField, RequiredValue] private Material _hologramMaterial;
        [SerializeField] private Color _hologramColor = new(0.35f, 1f, 0.45f, 0.4f);
        [SerializeField, Min(0f)] private float _hologramPulseHz = 0.8f;
        [Tooltip("Pulls the ghost toward the eye (m) so PSX vertex snapping of the wall can't bury it.")]
        [SerializeField, Min(0f)] private float _hologramDepthBias = 0.05f;
        [SerializeField] private SFXType _stickSfx = SFXType.None;
        [SerializeField, Range(0f, 1f)] private float _stickVolume = 0.7f;
        [SerializeField, Min(0.1f)] private float _stickSfxMinDistance = 1f;
        [SerializeField, Min(1f)] private float _stickSfxMaxDistance = 15f;

        private readonly NetworkVariable<PaperContent> _content = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<PaperStick> _stick = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        // Printer jobs whose sheet exists on this machine: the printer keeps its stand-in until the real one shows up.
        [NoAutoStaticsCleanup]
        private static readonly HashSet<uint> LocalJobs = new();
        // Server: spawn order, oldest first, for the litter cap.
        [NoAutoStaticsCleanup]
        private static readonly List<PaperSheet> ServerSheets = new();

        private readonly Lazy<IRuntimeRegistry> _services = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IAudioWriteService> _sfx = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private static readonly RaycastHit[] StickHits = new RaycastHit[16];

        // Written into the NetworkVariable in OnNetworkSpawn so it lands in the spawn payload.
        private PaperContent _pendingContent;

        private Texture2D _print;
        // Manual only: which page is up. Local, nobody else needs to see what page you are on.
        private int _page;
        private bool _lastPageSeen;
        // Start-of-game manual only: RMB/G hints stay off until it is read; the keys themselves still work.
        private bool _introHintsHidden;
        private MaterialPropertyBlock _block;
        private Material _litMaterial;
        private bool _reading;
        // Owner: end of the start-of-game input lock (Time.time); set once, by the issued manual only.
        private float _inputLockUntil = -1f;
        // The start lock already ran on this sheet (each game issues a fresh manual once).
        private bool _introLockUsed;
        private float _readBlend;
        private Camera _eye;
        private PlacementHologram _hologram;

        private PaperStickDriver _driver;
        private Rigidbody _body;
        private bool _stuck;
        private bool _stickTargetSeen;

        public PaperContent Content => _content.Value;
        public Vector2 SheetSize => _size;
        public PaperFontSO Font => _font;
        public bool IsStuck => _stuck;

        public static bool IsJobSpawnedLocally(uint jobId) => jobId != 0 && LocalJobs.Contains(jobId);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            LocalJobs.Clear();
            ServerSheets.Clear();
        }

        /// <summary>Server-only. Spawns a printed sheet already attached to the train if it lies inside a car.</summary>
        public static PaperSheet Server_Spawn(NetworkObject prefab, Vector3 position, Quaternion rotation,
            PaperContent content, Vector3 velocity)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (prefab == null || network == null || !network.IsServer) return null;

            NetworkObject instance = Instantiate(prefab, position, rotation);
            if (!instance.TryGetComponent(out PaperSheet sheet))
            {
                Debug.LogError($"[{nameof(PaperSheet)}] Prefab '{prefab.name}' has no PaperSheet component.", prefab);
                Destroy(instance.gameObject);
                return null;
            }

            sheet._pendingContent = content;
            instance.Spawn(destroyWithScene: true);
            // Attaches to the car before the first physics step, so the sheet never lags behind a moving train.
            sheet.Server_ReleaseAsFreshSpawn(velocity, Vector3.zero);
            return sheet;
        }

        /// <summary>Server-only, before <c>NetworkObject.Spawn</c>: the print this instance is born with (replicated in the spawn payload).</summary>
        public void Server_PresetContent(PaperContent content) => _pendingContent = content;

        /// <summary>
        /// Server-only. Spawns a sheet already stuck to the train at a world pose (the spare manual in the cab): it rides
        /// with the car like one a player stuck there, and anyone can peel it off with E.
        /// </summary>
        public static PaperSheet Server_SpawnStuckToTrain(NetworkObject prefab, PaperContent content, TrainCarAnchor anchor,
            Vector3 position, Quaternion rotation)
        {
            if (anchor == null)
            {
                Debug.LogError($"[{nameof(PaperSheet)}] No train anchor to stick a {content.Kind} sheet to.");
                return null;
            }

            PaperSheet sheet = Server_Spawn(prefab, position, rotation, content, Vector3.zero);
            if (sheet == null) return null;

            Transform frame = anchor.transform;
            sheet.transform.SetPositionAndRotation(position, rotation);
            if (!sheet.TrainSync.IsRelativeToTrain.Value) sheet.TrainSync.AttachToTrain(anchor);
            sheet._stick.Value = new PaperStick
            {
                Mode = PaperStickMode.TrainAnchor,
                AnchorId = anchor.AnchorId,
                LocalPosition = frame.InverseTransformPoint(position),
                LocalRotation = Quaternion.Inverse(frame.rotation) * rotation,
            };
            sheet.CurrentSlot.Value = HeldSlot.Dropped;
            sheet.IsHeld.Value = false;
            sheet.RefreshStick(silent: true);
            return sheet;
        }

        /// <summary>Server-only. Despawns the oldest loose sheets until at most <paramref name="max"/> remain.</summary>
        public static void Server_TrimLitter(int max)
        {
            ServerSheets.RemoveAll(sheet => sheet == null || !sheet.IsSpawned);
            int excess = ServerSheets.Count - max;
            if (excess <= 0) return;

            var victims = new List<PaperSheet>(excess);
            foreach (PaperSheet sheet in ServerSheets)
            {
                if (victims.Count == excess) break;
                if (!sheet.IsHeld.Value) victims.Add(sheet);
            }
            foreach (PaperSheet sheet in victims) sheet.NetworkObject.Despawn(true);
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            _driver = GetComponent<PaperStickDriver>();
            _driver.Tick = TickStick;
            _driver.enabled = false;
            _body = GetComponent<Rigidbody>();

            if (IsServer)
            {
                if (!_pendingContent.Equals(default)) _content.Value = _pendingContent;
                ServerSheets.Add(this);
            }

            _content.OnValueChanged += OnContentChanged;
            _stick.OnValueChanged += OnStickChanged;
            IsHeld.OnValueChanged += OnHeldChangedForStick;

            if (_content.Value.JobId != 0) LocalJobs.Add(_content.Value.JobId);
            Print();
            RefreshStick(silent: true);
        }

        public override void OnNetworkDespawn()
        {
            _content.OnValueChanged -= OnContentChanged;
            _stick.OnValueChanged -= OnStickChanged;
            IsHeld.OnValueChanged -= OnHeldChangedForStick;

            LocalJobs.Remove(_content.Value.JobId);
            ServerSheets.Remove(this);
            SetReading(false);
            DestroyHologram();
            // No LeaveStick: waking NetworkTransform on a despawning object would only send a dead teleport.
            _stuck = false;
            if (_driver != null) _driver.enabled = false;
            base.OnNetworkDespawn();
        }

        public override void OnDestroy()
        {
            if (_print != null) Destroy(_print);
            base.OnDestroy();
        }

        private void OnContentChanged(PaperContent previous, PaperContent current)
        {
            LocalJobs.Remove(previous.JobId);
            if (current.JobId != 0) LocalJobs.Add(current.JobId);
            Print();
        }

        private void Print()
        {
            if (_print != null) Destroy(_print);
            _print = PaperSheetArt.Render(_content.Value, _font, _page);

            _block ??= new MaterialPropertyBlock();
            _sheetRenderer.GetPropertyBlock(_block);
            _block.SetTexture(BaseMapId, _print);
            _sheetRenderer.SetPropertyBlock(_block);
        }

        // ─── Reading ────────────────────────────────────────────────────────────

        protected override string UseHint => "LMB  READ";

        protected override string AltUseHint => _introHintsHidden ? null : "RMB / Q  STICK ON";

        protected override string DropHint => _introHintsHidden ? null : base.DropHint;

        protected override void OnUseInternal()
        {
            if (!IsOwner) return;
            int pages = PaperSheetArt.PageCount(_content.Value.Kind);
            if (_reading && _page < pages - 1)
            {
                _page++;
                if (_page == pages - 1) _lastPageSeen = true;
                Print();
                return;
            }

            SetReading(!_reading);
            if (!_reading && _page != 0)
            {
                _page = 0;
                Print();
            }
        }

        /// <summary>Owner-only: raise the sheet before the eyes as if LMB was pressed (the start-of-game assignment or manual).</summary>
        public void Owner_OpenForReading()
        {
            if (!IsOwner || CurrentSlot.Value != HeldSlot.InHand) return;
            _introHintsHidden = _content.Value.Kind is PaperKind.Manual or PaperKind.Briefing;
            // Once per game: only the issued sheet gets here, and only once for the local player.
            if (_introHintsHidden && !_introLockUsed)
            {
                _introLockUsed = true;
                _inputLockUntil = Time.time + _introInputLockSeconds;
            }
            SetReading(true);
        }

        // Multi-page sheet read to its last page and then lowered, stuck or dropped: tell the owner about the wheel, once.
        private void ShowScrollHintIfFinished()
        {
            if (!_lastPageSeen || !IsSpawned || !IsOwner) return;
            _lastPageSeen = false;
            if (_services.Value.TryGetFirst(out ScrollHintCaption hint)) hint.ShowOnce();
        }

        protected override void OnUnequip()
        {
            _introHintsHidden = false;
            SetReading(false);
            _readBlend = 0f;
            DestroyHologram();
        }

        /// <summary>The issued start-of-game manual mutes RMB, the wheel and G for a moment, so it can't be thrown away unread.</summary>
        public override bool BlocksItemInput => Time.time < _inputLockUntil;

        private void Update()
        {

            if (_reading && (!IsSpawned || !IsOwner || CurrentSlot.Value != HeldSlot.InHand)) SetReading(false);
            _readBlend = Mathf.MoveTowards(_readBlend, _reading ? 1f : 0f, Time.deltaTime / _readRaiseTime);
            UpdateStickPreview();
        }

        /// <summary>Owner, sheet in hand: ghost of the exact pose RMB would stick it to (same query as <see cref="OnAltUse"/>).</summary>
        private void UpdateStickPreview()
        {
            HeldItemController controller = null;
            bool wanted = IsSpawned && IsOwner && !_stuck && !_reading && IsUsableNow && CurrentSlot.Value == HeldSlot.InHand
                && TryGetLocalController(out controller) && controller.CameraTransform != null;
            if (!wanted || !TryFindStickSpot(controller, out _, out Vector3 position, out Quaternion rotation))
            {
                if (_hologram != null) _hologram.Hide();
                return;
            }

            if (_hologram == null)
            {
                if (_hologramMaterial == null) return;
                _hologram = PlacementHologram.Create(transform, _hologramMaterial, _hologramColor, _hologramColor, _hologramPulseHz);
            }
            // The PSX wall snaps toward the eye by centimeters and the unlit ghost doesn't, so slide it along the view
            // ray (scaled to keep its apparent size) instead of out along the normal.
            Vector3 eyePosition = controller.CameraTransform.position;
            float distance = Vector3.Distance(eyePosition, position);
            float bias = Mathf.Min(_hologramDepthBias, distance * 0.5f);
            _hologram.Show(Vector3.MoveTowards(position, eyePosition, bias), rotation, true);
            _hologram.transform.localScale = Vector3.one * ((distance - bias) / Mathf.Max(distance, 0.001f));
        }

        private void DestroyHologram()
        {
            if (_hologram == null) return;
            Destroy(_hologram.gameObject);
            _hologram = null;
        }

        private void SetReading(bool reading)
        {
            if (_reading == reading) return;
            _reading = reading;
            if (!reading)
            {
                _introHintsHidden = false;
                ShowScrollHintIfFinished();
            }

            ApplyMaterial();
        }

        /// <summary>Reading (local) wins over stuck (everyone) over the plain lit sheet.</summary>
        private void ApplyMaterial()
        {
            if (_litMaterial == null) _litMaterial = _sheetRenderer.sharedMaterial;
            _sheetRenderer.sharedMaterial = _reading ? _readingMaterial : _stuck ? _stuckMaterial : _litMaterial;
        }

        protected override void ModifyHoldPose(ref Vector3 localPosition, ref Quaternion localRotation, ref float swayScale)
        {
            localRotation = Quaternion.Euler(_holdEuler);
            if (_readBlend <= 0f || !TryGetReadPose(out Vector3 readPosition, out Quaternion readRotation)) return;

            float t = Mathf.SmoothStep(0f, 1f, _readBlend);
            localPosition = Vector3.Lerp(localPosition, readPosition, t);
            localRotation = Quaternion.Slerp(localRotation, readRotation, t);
            swayScale = Mathf.Lerp(1f, _readSway, t);
        }

        /// <summary>Centered before the eye, far enough to fill <see cref="_readScreenFill"/> of the view, in CameraRoot space.</summary>
        private bool TryGetReadPose(out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.identity;

            Transform cameraRoot = transform.parent;
            Camera eye = ResolveEye();
            if (cameraRoot == null || eye == null) return false;

            float tanHalfFov = Mathf.Tan(eye.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float distance = Mathf.Max(eye.nearClipPlane * 1.5f, _size.y / (2f * tanHalfFov * _readScreenFill));

            Transform e = eye.transform;
            position = cameraRoot.InverseTransformPoint(e.position + e.forward * distance);
            rotation = Quaternion.Inverse(cameraRoot.rotation) * e.rotation * ReadFacing;
            return true;
        }

        private Camera ResolveEye()
        {
            if (_eye != null) return _eye;
            if (!TryGetLocalController(out HeldItemController controller) || controller.CameraTransform == null) return null;
            _eye = controller.CameraTransform.GetComponent<Camera>();
            return _eye;
        }

        private bool TryGetLocalController(out HeldItemController controller) =>
            _services.Value.TryGetFirst(out controller) && controller != null;

        // ─── Sticking ───────────────────────────────────────────────────────────

        public override void OnAltUse()
        {
            if (!IsSpawned || !IsOwner || !IsUsableNow) return;
            if (!TryGetLocalController(out HeldItemController controller) || controller.CameraTransform == null) return;

            if (!TryFindStickSpot(controller, out PaperStick stick, out Vector3 position, out Quaternion rotation))
            {
                NudgeRefused();
                PlayRefusedSound();
                return;
            }

            // The slot system lets go without a throw; from here on the stick state owns the pose (see Hat).
            if (!controller.ReleaseFromSlots(this)) return;
            SetReading(false);
            _readBlend = 0f;

            transform.SetParent(null, worldPositionStays: true);
            transform.SetPositionAndRotation(position, rotation);
            TrainCarAnchor anchor = stick.Mode == PaperStickMode.TrainAnchor ? ResolveAnchor(stick.AnchorId) : null;
            if (anchor != null) TrainSync.AttachToTrain(anchor);
            else if (TrainSync.IsRelativeToTrain.Value) TrainSync.DetachFromTrain(); // or station cleanup would skip it

            _stick.Value = stick;
            CurrentSlot.Value = HeldSlot.Dropped;
            IsHeld.Value = false;
            RefreshStick(silent: false);
        }

        private bool TryFindStickSpot(HeldItemController controller, out PaperStick stick, out Vector3 position, out Quaternion rotation)
        {
            stick = default;
            position = default;
            rotation = Quaternion.identity;

            Transform eye = controller.CameraTransform;
            Transform self = PlayerComponentsContainer.Of(controller)?.Root;
            var ray = new Ray(eye.position, eye.forward);
            int count = Physics.RaycastNonAlloc(ray, StickHits, _stickReach, _stickMask, QueryTriggerInteraction.Ignore);
            Array.Sort(StickHits, 0, count, HitDistanceComparer.Instance);

            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = StickHits[i];
                Transform hitTransform = hit.collider.transform;
                if (hitTransform.IsChildOf(transform) || (self != null && hitTransform.IsChildOf(self))) continue;

                Vector3 point = hit.point, normal = hit.normal;
                // Boxes only approximate a model (the belly walls are 1-12 cm off): stick to what is actually drawn.
                StickSurface surface = hit.collider.GetComponentInParent<StickSurface>();
                if (surface != null && surface.Raycast(ray, hit.distance + _surfaceSlack, out Vector3 drawnPoint, out Vector3 drawnNormal, out _))
                {
                    point = drawnPoint;
                    normal = drawnNormal;
                }

                // Page top up on walls; on floors and ceilings away from the one who stuck it, so it reads from there.
                Vector3 top = Vector3.ProjectOnPlane(Vector3.up, normal);
                if (top.sqrMagnitude < 0.04f) top = Vector3.ProjectOnPlane(eye.up, normal);
                position = point + normal * _stickLift;
                rotation = Quaternion.LookRotation(top.normalized, normal);

                stick = DescribeTarget(hit.collider, position, rotation);
                return true;
            }
            return false;
        }

        private static PaperStick DescribeTarget(Collider collider, Vector3 position, Quaternion rotation)
        {
            Transform frame = null;
            var stick = new PaperStick { Mode = PaperStickMode.World };

            TrainAuthority train = collider.GetComponentInParent<TrainAuthority>();
            NetworkObject networkObject = collider.GetComponentInParent<NetworkObject>();
            if (train != null)
            {
                // Outside the boarding zones (hull, roof) there is no best anchor; the car's own one still carries it.
                TrainCarAnchor anchor = train.ResolveBestAnchorAt(position);
                if (anchor == null) anchor = train.GetComponentInChildren<TrainCarAnchor>();
                if (anchor != null)
                {
                    stick.Mode = PaperStickMode.TrainAnchor;
                    stick.AnchorId = anchor.AnchorId;
                    frame = anchor.transform;
                }
            }
            else if (networkObject != null && networkObject.IsSpawned)
            {
                stick.Mode = PaperStickMode.NetworkObject;
                stick.ObjectId = networkObject.NetworkObjectId;
                frame = networkObject.transform;
            }

            stick.LocalPosition = frame != null ? frame.InverseTransformPoint(position) : position;
            stick.LocalRotation = frame != null ? Quaternion.Inverse(frame.rotation) * rotation : rotation;
            return stick;
        }

        private void OnStickChanged(PaperStick _, PaperStick __) => RefreshStick(silent: false);

        private void OnHeldChangedForStick(bool _, bool __) => RefreshStick(silent: false);

        /// <summary>
        /// Single decision point: stuck = a target is set AND nobody holds the sheet. NGO may apply _stick and IsHeld
        /// in either order, so both callbacks land here and the result never depends on which came first.
        /// </summary>
        private void RefreshStick(bool silent)
        {
            if (IsSpawned && _stick.Value.Mode != PaperStickMode.None && !IsHeld.Value) EnterStick(silent);
            else LeaveStick();
        }

        private void EnterStick(bool silent)
        {
            if (_stuck) return;
            _stuck = true;
            _stickTargetSeen = false;

            transform.SetParent(null, worldPositionStays: true);
            if (!_body.isKinematic)
            {
                _body.linearVelocity = Vector3.zero;
                _body.angularVelocity = Vector3.zero;
                _body.isKinematic = true;
            }
            _body.interpolation = RigidbodyInterpolation.None;

            TrainSync?.NotifyWorn(true);
            _driver.enabled = true;
            ApplyMaterial();
            TickStick();

            if (!silent && _stickSfx != SFXType.None)
                _sfx.Value.PlaySFX(_stickSfx, transform.position, _stickVolume,
                    new SFXRolloff(_stickSfxMinDistance, _stickSfxMaxDistance, AudioRolloffMode.Linear));
        }

        private void LeaveStick()
        {
            if (!_stuck) return;
            _stuck = false;
            if (_driver != null) _driver.enabled = false;
            ApplyMaterial();
            TrainSync?.NotifyWorn(false);
        }

        /// <summary>A pickup off a surface: the slot takes the pose over; the new owner clears the target for everyone.</summary>
        protected override void OnEquip()
        {
            if (!_stuck && _stick.Value.Mode == PaperStickMode.None) return;

            // NetworkTransform must stay off through the handover; the slot drives the pose from now on.
            TrainSync?.NotifyHeld();
            if (IsOwner && _stick.Value.Mode != PaperStickMode.None) _stick.Value = default;
            LeaveStick();
        }

        /// <summary>PaperStickDriver.LateUpdate, after anything a target could be moved by.</summary>
        private void TickStick()
        {
            if (!_stuck) return;
            PaperStick stick = _stick.Value;

            Transform target = ResolveStickTarget(stick, out bool lost);
            if (lost)
            {
                if (IsOwner) Owner_DropFromStick();
                return;
            }
            if (target == null && stick.Mode != PaperStickMode.World) return; // not spawned here yet (late join)

            Vector3 position = target != null ? target.TransformPoint(stick.LocalPosition) : stick.LocalPosition;
            Quaternion rotation = target != null ? target.rotation * stick.LocalRotation : stick.LocalRotation;
            transform.SetPositionAndRotation(position, rotation);

            // NetworkRigidbody may hand the new owner a dynamic body; a stuck sheet never falls.
            if (!_body.isKinematic) _body.isKinematic = true;
        }

        private Transform ResolveStickTarget(in PaperStick stick, out bool lost)
        {
            Transform target = null;
            switch (stick.Mode)
            {
                case PaperStickMode.TrainAnchor:
                    TrainCarAnchor anchor = ResolveAnchor(stick.AnchorId);
                    target = anchor != null ? anchor.transform : null;
                    break;
                case PaperStickMode.NetworkObject:
                    NetworkManager network = NetworkManager;
                    if (network != null && network.SpawnManager != null
                        && network.SpawnManager.SpawnedObjects.TryGetValue(stick.ObjectId, out NetworkObject networkObject)
                        && networkObject != null)
                        target = networkObject.transform;
                    break;
                default:
                    lost = false;
                    return null;
            }

            if (target != null) _stickTargetSeen = true;
            lost = target == null && _stickTargetSeen;
            return target;
        }

        private TrainCarAnchor ResolveAnchor(byte anchorId)
        {
            if (!_services.Value.TryGetFirst(out TrainAnchorRegistry registry) || registry == null) return null;
            Transform anchor = registry.Resolve(anchorId);
            return anchor != null ? anchor.GetComponent<TrainCarAnchor>() : null;
        }

        /// <summary>The player or item it was stuck to is gone: fall like a dropped sheet.</summary>
        private void Owner_DropFromStick()
        {
            _stick.Value = default;
            LeaveStick();

            TrainSync.NotifyReleased();
            _body.isKinematic = false;
            _body.collisionDetectionMode = AuthoredCollisionMode;

            TrainCarAnchor anchor = null;
            if (_services.Value.TryGetFirst(out TrainAnchorRegistry registry) && registry != null)
            {
                TrainAuthority train = registry.GetComponentInParent<TrainAuthority>();
                if (train != null) anchor = train.ResolveBestAnchorAt(transform.position);
            }
            if (anchor != null) TrainSync.AttachToTrain(anchor);
            else TrainSync.DetachFromTrain();
        }

        private sealed class HitDistanceComparer : IComparer<RaycastHit>
        {
            [NoAutoStaticsCleanup]
            public static readonly HitDistanceComparer Instance = new();
            public int Compare(RaycastHit a, RaycastHit b) => a.distance.CompareTo(b.distance);
        }
    }
}
