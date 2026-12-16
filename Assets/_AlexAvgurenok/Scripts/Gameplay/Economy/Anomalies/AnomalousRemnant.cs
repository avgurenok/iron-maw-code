using System;
using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The curse of an anomalous Remnant, added at runtime by <see cref="Remnant"/> on every peer once its anomaly
    /// replicates. Every peer: base tint, 3D loop, the floating outline (read by OutlineRendererFeature) and the
    /// local carrier's head sway / sticky hands. Server: decides when the curse is active and drives its effects
    /// (Lure: Hunter + Owl mark; Drain/Beacon: aboard with an off-train grace; Cold: read by PlayerWarmth).
    /// A lost item (ice, dead carrier) keeps its curse like any loot keeps its value; selling it ends it.
    /// </summary>
    [DisallowMultipleComponent]
    public class AnomalousRemnant : MonoBehaviour, IRuntimable
    {
        public const ulong NoMark = ulong.MaxValue;

        private const float ServerTickSeconds = 0.1f;
        private const float OwlRetrySeconds = 5f;
        private const float HunterRetryStep = 1f;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int GlowColorId = Shader.PropertyToID("_GlowColor");
        private static readonly int HaloColorId = Shader.PropertyToID("_Color");
        private static readonly int HaloIntensityId = Shader.PropertyToID("_Intensity");

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private Remnant _item;
        private AnomalySettingsSO _settings;
        private AnomalyType _lookType;
        private bool _registered;

        // Look
        private readonly List<Material> _tinted = new();
        private readonly List<Color> _tintBase = new();
        private Renderer[] _outlineRenderers = Array.Empty<Renderer>();
        private MeshRenderer _halo;
        private Material _haloMaterial;
        private bool _haloActiveShown;
        private AudioSource _loop;
        private SfxCue _loopCue;
        private bool _loopOnTrain;
        private float _nextTrainCheck;
        private PlayerStunFeedback _swayingFeedback;

        // Owner
        private float _stuckUntil;
        private bool _wasHeldByOwner;

        // Server
        private float _nextServerTick;
        private float _offTrainSince = -1f;
        private bool _aboardActive;
        private ulong _lastCarrierObjectId = NoMark;
        private int _hunterLeg = -1;
        private bool _hunterDone;
        private float _hunterAt, _hunterGiveUpAt;
        private ulong _markObjectId = NoMark;
        private float _markExpiresAt;
        private bool _markStruck;
        private float _nextOwlSpawnAt;

        public AnomalyType Type => _item != null ? _item.Anomaly : AnomalyType.None;
        public Remnant Item => _item;
        public bool IsCurseActive => _item != null && _item.IsCurseActive;

        /// <summary>Null until StationDirector (RunSystems) is reachable on this peer.</summary>
        public AnomalySettingsSO Settings => _settings;

        /// <summary>Owner: the sticky hands refuse a voluntary drop right now.</summary>
        public bool Owner_IsStuck => Type == AnomalyType.Sticky && Time.time < _stuckUntil && !IsLocalCarrierAboard();

        /// <summary>Server: NetworkObjectId of the player the Lure mark is on, NoMark if none.</summary>
        public ulong Server_MarkedPlayerId => _markObjectId;
        public bool Server_MarkStruck => _markStruck;
        public bool Server_HunterDone => _hunterDone;
        public bool Server_HunterPending => _hunterLeg >= 0 && !_hunterDone && _hunterAt > 0f;

        /// <summary>Server: carried right now by this client.</summary>
        public bool Server_IsCarriedBy(ulong clientId) =>
            _item != null && _item.IsSpawned && _item.IsHeld.Value && _item.OwnerClientId == clientId;

        public void Bind(Remnant item)
        {
            _item = item;
            if (!_registered)
            {
                _registry.Value.Register(this);
                _registered = true;
            }
            if (_settings != null && _lookType != item.Anomaly) ApplyLook();
        }

        private void OnDestroy()
        {
            if (_registered && ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            _registered = false;
            SetSway(null);
            foreach (Material m in _tinted) if (m != null) Destroy(m);
            _tinted.Clear();
            if (_haloMaterial != null) Destroy(_haloMaterial);
        }

        private void Update()
        {
            if (_item == null || !_item.IsSpawned || !_item.IsAnomalous) return;
            if (_settings == null && !TryResolveSettings()) return;

            TickOwner();
            TickHalo();
            TickLoopReach();
            if (_item.IsServer && Time.time >= _nextServerTick)
            {
                _nextServerTick = Time.time + ServerTickSeconds;
                Server_Tick();
            }
        }

        private bool TryResolveSettings()
        {
            if (!_registry.Value.TryGetFirst(out StationDirector stations) || stations.LegRules == null) return false;
            _settings = stations.LegRules.Anomalies;
            if (_settings == null) return false;
            ApplyLook();
            return true;
        }

        // ─── Look ─────────────────────────────────────────────────────────────

        /// <summary>Outline color of this item.</summary>
        public Color OutlineColor => _settings != null ? _settings.For(Type).Color : Color.white;

        /// <summary>Renderers for the outline mask: none while in the local player's own hand (the overlay draws it).</summary>
        public Renderer[] OutlineRenderers
        {
            get
            {
                if (_item == null || !_item.IsSpawned || _item.IsPouchedLocally || _item.IsSwallowedLocally) return Array.Empty<Renderer>();
                if (_item.IsHeld.Value && _item.IsOwner) return Array.Empty<Renderer>();
                return _outlineRenderers;
            }
        }

        /// <summary>Outline opacity seen from <paramref name="viewer"/>: distance fade times a slow breath (faster while active).</summary>
        public float OutlineAlpha(Vector3 viewer)
        {
            if (_settings == null || _item == null) return 0f;
            Vector2 fade = _settings.OutlineFade;
            float distance = Vector3.Distance(viewer, _item.transform.position);
            float alpha = Mathf.Clamp01(Mathf.InverseLerp(fade.y, fade.x, distance));
            if (alpha <= 0f) return 0f;
            float hz = _item.IsCurseActive ? _settings.OutlinePulseHz.y : _settings.OutlinePulseHz.x;
            float breath = 0.5f + 0.5f * Mathf.Sin(Time.time * hz * Mathf.PI * 2f + _item.NetworkObjectId);
            return alpha * Mathf.Lerp(_settings.OutlinePulseFloor, 1f, breath);
        }

        public int OutlineThickness => _settings != null ? _settings.OutlineThickness : 2;

        private void ApplyLook()
        {
            AnomalyType type = Type;
            _lookType = type;
            AnomalySettingsSO.TypeSettings look = _settings.For(type);
            ApplyTint(look.Color);
            ApplyHalo(look.Color);
            ApplyLoop(AudioTuningSO.Instance.Anomalies.LoopFor(type));
        }

        private void ApplyTint(Color color)
        {
            if (_tinted.Count == 0)
            {
                // The price tag keeps its paper look; everything else is the item body.
                var renderers = new List<Renderer>();
                foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
                {
                    if (r is not (MeshRenderer or SkinnedMeshRenderer) || r == _halo) continue;
                    if (r.GetComponentInParent<RemnantPriceTag>(true) != null) continue;
                    renderers.Add(r);
                    // Per-instance copies: never MPB for tints (breaks the SRP Batcher), and only 0-2 such items live.
                    foreach (Material m in r.materials)
                    {
                        if (m == null || !m.HasColor(BaseColorId)) continue;
                        _tinted.Add(m);
                        _tintBase.Add(m.GetColor(BaseColorId));
                    }
                }
                _outlineRenderers = renderers.ToArray();
            }
            for (int i = 0; i < _tinted.Count; i++)
            {
                Color base_ = _tintBase[i];
                Color tinted = Color.Lerp(base_, color * _settings.TintBrightness, _settings.Tint);
                tinted.a = base_.a;
                _tinted[i].SetColor(BaseColorId, tinted);
                // Flat glow (PSX Lit only; other shaders ignore the unknown property).
                if (_tinted[i].HasColor(GlowColorId)) _tinted[i].SetColor(GlowColorId, color * _settings.Glow);
            }
        }

        /// <summary>Camera-facing additive halo (child quad) sized to the item bounds, in the curse color.</summary>
        private void ApplyHalo(Color color)
        {
            if (_settings.HaloMaterial == null) return;
            if (_halo == null)
            {
                if (_outlineRenderers == null || _outlineRenderers.Length == 0) return;
                Bounds bounds = _outlineRenderers[0].bounds;
                for (int i = 1; i < _outlineRenderers.Length; i++) bounds.Encapsulate(_outlineRenderers[i].bounds);

                var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
                go.name = "AnomalyHalo";
                Destroy(go.GetComponent<Collider>());
                go.transform.SetParent(transform, false);
                go.transform.position = bounds.center;
                go.transform.rotation = Quaternion.identity;
                float scale = Mathf.Max(1e-3f, transform.lossyScale.x);
                go.transform.localScale = Vector3.one * (bounds.extents.magnitude * 2f * _settings.HaloScale / scale);
                _halo = go.GetComponent<MeshRenderer>();
                _halo.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _halo.receiveShadows = false;
                _halo.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                _halo.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                // The shader turns the quad toward the camera: cull with a box that holds any facing.
                _halo.localBounds = new Bounds(Vector3.zero, Vector3.one * 2f);
                _haloMaterial = new Material(_settings.HaloMaterial);
                _halo.sharedMaterial = _haloMaterial;
            }
            _haloMaterial.SetColor(HaloColorId, color);
            _haloActiveShown = !IsCurseActive;
        }

        /// <summary>Hidden where the outline is (own hand, pouch, swallowed); brighter while the curse is active.</summary>
        private void TickHalo()
        {
            if (_halo == null) return;
            bool visible = OutlineRenderers.Length > 0;
            if (_halo.enabled != visible) _halo.enabled = visible;
            bool active = IsCurseActive;
            if (active == _haloActiveShown) return;
            _haloActiveShown = active;
            _haloMaterial.SetFloat(HaloIntensityId, active ? _settings.HaloIntensity.y : _settings.HaloIntensity.x);
        }

        private void ApplyLoopReach(bool onTrain)
        {
            AudioTuningSO.AnomaliesSection tuning = AudioTuningSO.Instance.Anomalies;
            SFXRolloff reach = _loopCue.tune.Rolloff();
            float reachScale = onTrain ? tuning.trainReachScale : 1f;
            _loop.volume = _loopCue.tune.volume * (onTrain ? tuning.trainVolumeScale : 1f);
            _loop.minDistance = reach.MinDistance * reachScale;
            _loop.maxDistance = reach.MaxDistance * reachScale;
        }

        /// <summary>Quieter and shorter hum while the Remnant is on the train (polled, every client).</summary>
        private void TickLoopReach()
        {
            if (_loop == null || Time.time < _nextTrainCheck) return;
            _nextTrainCheck = Time.time + 0.25f;
            bool onTrain = _registry.Value.TryGetFirst(out TrainAuthority train) && train != null
                && train.IsInsideAnyBoardingZone(_item.transform.position);
            if (onTrain == _loopOnTrain) return;
            _loopOnTrain = onTrain;
            ApplyLoopReach(onTrain);
        }

        private void ApplyLoop(SfxCue cue)
        {
            SFXType sound = cue.sfx;
            _loopCue = cue;
            if (_loop == null)
            {
                _loop = gameObject.AddComponent<AudioSource>();
                _loop.playOnAwake = false;
                _loop.loop = true;
                _loop.spatialBlend = 1f;
                _loop.rolloffMode = AudioRolloffMode.Linear;
                _loop.dopplerLevel = 0f;
            }
            _loop.outputAudioMixerGroup = _settings.LoopGroup;
            ApplyLoopReach(_loopOnTrain);

            AudioClip clip = null;
            if (sound != SFXType.None)
            {
                clip = ServiceLocator.Resolve<IAudioReadService>().GetSFX(sound);
                if (clip == null) Debug.LogWarning($"[{nameof(AnomalousRemnant)}] No clip mapped for {sound}.", this);
            }
            if (_loop.clip == clip && (clip == null || _loop.isPlaying)) return;
            _loop.Stop();
            _loop.clip = clip;
            if (clip != null) _loop.Play();
        }

        // ─── Owner (local carrier) ────────────────────────────────────────────

        private void TickOwner()
        {
            bool heldByMe = _item.IsOwner && _item.IsHeld.Value && _item.CurrentSlot.Value == HeldSlot.InHand;
            if (heldByMe && !_wasHeldByOwner) _stuckUntil = Time.time + _item.StickySeconds;
            _wasHeldByOwner = heldByMe;
            SetSway(heldByMe ? LocalFeedback() : null);
        }

        private PlayerStunFeedback LocalFeedback()
        {
            if (!_registry.Value.TryGetFirst(out HeldItemController controller) || controller == null) return null;
            PlayerComponentsContainer player = PlayerComponentsContainer.Of(controller);
            return player != null ? player.StunFeedback : null;
        }

        private void SetSway(PlayerStunFeedback feedback)
        {
            if (_swayingFeedback == feedback) return;
            if (_swayingFeedback != null) _swayingFeedback.ClearAnomalySway(this);
            _swayingFeedback = feedback;
            if (feedback != null && _settings != null)
                feedback.SetAnomalySway(this, _settings.SwayAmplitude, _settings.SwayHz, _settings.SwayRoll);
        }

        private bool IsLocalCarrierAboard()
        {
            if (!_registry.Value.TryGetFirst(out TrainAuthority train) || train == null) return false;
            if (!_registry.Value.TryGetFirst(out HeldItemController controller) || controller == null) return false;
            PlayerComponentsContainer player = PlayerComponentsContainer.Of(controller);
            return player != null && train.IsInsideAnyBoardingZone(player.Root.position);
        }

        /// <summary>Owner: a refused drop says how long the hands stay stuck.</summary>
        public void Owner_ExplainStuck()
        {
            if (!_registry.Value.TryGetFirst(out ContributorNotice notice) || notice == null) return;
            int seconds = Mathf.Max(1, Mathf.CeilToInt(_stuckUntil - Time.time));
            notice.Show(Loc.F("THE REMNANT WILL NOT LET GO: {0} S", seconds));
        }

        // ─── Server ───────────────────────────────────────────────────────────

        private void Server_Tick()
        {
            IRuntimeRegistry registry = _registry.Value;
            registry.TryGetFirst(out StationDirector stations);
            registry.TryGetFirst(out TrainAuthority train);
            bool cruising = stations != null && stations.Phase == StationPhase.Cruising;

            PlayerComponentsContainer carrier = _item.IsHeld.Value ? PlayerOfClient(registry, _item.OwnerClientId) : null;
            if (carrier != null && (carrier.Health == null || carrier.Health.IsDead)) carrier = null;
            if (carrier != null) _lastCarrierObjectId = carrier.NetworkObjectId;

            Vector3 position = carrier != null ? carrier.Root.position : _item.transform.position;
            bool aboard = train != null && train.IsInsideAnyBoardingZone(position);

            bool active;
            switch (Type)
            {
                case AnomalyType.Drain:
                case AnomalyType.Beacon:
                    if (aboard)
                    {
                        _aboardActive = true;
                        _offTrainSince = -1f;
                    }
                    else if (_aboardActive)
                    {
                        if (_offTrainSince < 0f) _offTrainSince = Time.time;
                        if (Time.time - _offTrainSince >= _settings.OffTrainGraceSeconds) _aboardActive = false;
                    }
                    active = _aboardActive;
                    break;
                default:
                    active = carrier != null;
                    break;
            }
            _item.Server_SetCurseActive(active);

            if (Type == AnomalyType.Lure) Server_TickLure(registry, stations, carrier, cruising);
        }

        private void Server_TickLure(IRuntimeRegistry registry, StationDirector stations, PlayerComponentsContainer carrier, bool cruising)
        {
            if (!cruising)
            {
                _markObjectId = NoMark;
                return;
            }
            int leg = stations.StationIndex;
            float now = Time.time;

            // Hunter: once per item per leg, scheduled by the first pickup; re-picks neither repeat nor reset it.
            if (_hunterLeg != leg)
            {
                _hunterLeg = -1;
                _hunterDone = false;
                _hunterAt = 0f;
            }
            if (carrier != null && _hunterLeg < 0)
            {
                _hunterLeg = leg;
                _hunterAt = now + UnityEngine.Random.Range(_settings.HunterDelay.x, _settings.HunterDelay.y);
                _hunterGiveUpAt = _hunterAt + _settings.HunterRetrySeconds;
            }
            if (_hunterLeg == leg && !_hunterDone && _hunterAt > 0f && now >= _hunterAt)
            {
                if (Server_TryStartHunt(registry)) _hunterDone = true;
                else if (now >= _hunterGiveUpAt)
                {
                    _hunterDone = true;
                    Debug.Log($"[{nameof(AnomalousRemnant)}] {_item.name}: Lure hunt gave up (no huntable carrier).", this);
                }
                else _hunterAt = now + HunterRetryStep;
            }

            // Owl mark: on the carrier while carried and for a while after; never jumps to the next carrier while live.
            bool markLive = _markObjectId != NoMark && now < _markExpiresAt;
            if (!markLive && _markObjectId != NoMark) _markObjectId = NoMark;
            if (carrier != null)
            {
                if (_markObjectId == NoMark)
                {
                    _markObjectId = carrier.NetworkObjectId;
                    _markStruck = false;
                }
                if (_markObjectId == carrier.NetworkObjectId) _markExpiresAt = now + _settings.OwlMarkSeconds;
            }
            if (_markObjectId == NoMark) return;

            PlayerComponentsContainer marked = PlayerByObjectId(registry, _markObjectId);
            if (marked == null || marked.Health == null || marked.Health.IsDead)
            {
                _markObjectId = NoMark;
                return;
            }
            Server_EnsureOwl(registry, stations, marked);
        }

        private bool Server_TryStartHunt(IRuntimeRegistry registry)
        {
            if (!registry.TryGetFirst(out TrailHuntDirector hunters) || hunters == null) return false;
            PlayerComponentsContainer target = _item.IsHeld.Value ? PlayerOfClient(registry, _item.OwnerClientId) : null;
            if (target == null && _lastCarrierObjectId != NoMark) target = PlayerByObjectId(registry, _lastCarrierObjectId);
            if (target == null || !target.TryGetComponent(out PlayerTrailRecorder recorder)) return false;
            bool started = hunters.Server_ForceHunt(recorder);
            if (started) Debug.Log($"[{nameof(AnomalousRemnant)}] {_item.name}: Lure sent the Hunter after {target.name}.", this);
            return started;
        }

        /// <summary>The marked player must meet at least one owl strike before getting home: an owl visit is called if none flies.</summary>
        private void Server_EnsureOwl(IRuntimeRegistry registry, StationDirector stations, PlayerComponentsContainer marked)
        {
            if (!registry.TryGetFirst(out OwlDirector owls) || owls == null) return;
            OwlMonster owl = owls.Server_ActiveOwl;
            if (owl != null && owl.TargetId == marked.NetworkObjectId
                && owl.State is OwlState.Dive or OwlState.Skim or OwlState.Strike)
                _markStruck = true;
            if (_markStruck) return;

            Vector3 feet = marked.Root.position;
            bool sheltered = (registry.TryGetFirst(out TrainAuthority train) && train.IsInsideAnyBoardingZone(feet))
                             || stations.IsInsideStation(feet);
            if (sheltered) return;

            if (owl == null)
            {
                if (Time.time < _nextOwlSpawnAt) return;
                _nextOwlSpawnAt = Time.time + OwlRetrySeconds;
                OwlMonster spawned = owls.Server_SpawnVisit(-1, _settings.OwlGraceSeconds);
                if (spawned != null) Debug.Log($"[{nameof(AnomalousRemnant)}] {_item.name}: Lure called an owl for {marked.name}.", this);
                return;
            }
            if (owl.Server_GraceLeft > _settings.OwlGraceSeconds) owl.Server_SkipGrace();
        }

        private static PlayerComponentsContainer PlayerOfClient(IRuntimeRegistry registry, ulong clientId)
        {
            foreach (PlayerComponentsContainer p in registry.GetAll<PlayerComponentsContainer>())
                if (p != null && p.IsSpawned && p.OwnerClientId == clientId) return p;
            return null;
        }

        private static PlayerComponentsContainer PlayerByObjectId(IRuntimeRegistry registry, ulong objectId)
        {
            foreach (PlayerComponentsContainer p in registry.GetAll<PlayerComponentsContainer>())
                if (p != null && p.IsSpawned && p.NetworkObjectId == objectId) return p;
            return null;
        }

        /// <summary>One status line for cheats and tests.</summary>
        public string Describe() =>
            $"{_item.name} {Type} ${_item.Money} {_item.WeightKg:F0} kg active={IsCurseActive}" +
            (Type == AnomalyType.Lure ? $" mark={(_markObjectId == NoMark ? "-" : _markObjectId.ToString())} struck={_markStruck} hunter={(_hunterDone ? "done" : Server_HunterPending ? "pending" : "-")}" : string.Empty);
    }
}
