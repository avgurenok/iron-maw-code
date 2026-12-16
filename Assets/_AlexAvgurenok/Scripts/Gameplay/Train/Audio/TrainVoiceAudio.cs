using Avgurenok.API;
using Cysharp.Threading.Tasks;
using Sirenix.OdinInspector;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Non-looping half of the train's voice: random hull one-shots, boiler state events, the
    /// cooling ticks that fill the silence after the fire goes out — and the horn. 🔊
    ///
    /// ─── Why NOT IAudioWriteService.PlaySFX ───────────────────────────────────────
    /// The SFX pool positions a shared source at a WORLD point and leaves it there. Its sources
    /// are parented to AudioManager in the persistent scene, so they cannot follow anything. On
    /// a train doing 10 m/s a 2-second groan ends up 20 m astern before it finishes — it slides
    /// out the back of the car while playing. Every one-shot bolted to the train therefore plays
    /// on a real AudioSource that is a CHILD of the train and moves with it. The clip is still
    /// resolved from SFXType through IAudioReadService, so no raw AudioClip is ever serialized
    /// into a gameplay class. 🚂
    ///
    /// Rolloff, spread, doppler and mixer group live on those emitter sources in the Inspector,
    /// not in code — same knobs as the ambient loops, tuned in the same place.
    ///
    /// ─── Why the server schedules this ────────────────────────────────────────────
    /// This is a co-op game where the crew talks about what they hear — if one operator hears the
    /// hull scream and another doesn't, the shared diegetic signal is broken. The server picks
    /// clip + emitter + pitch and broadcasts, so the whole crew flinches at the same thing.
    ///
    /// Boiler ZONE events need no RPC: PressureZone is derived from a replicated NetworkVariable,
    /// so OnZoneChanged already fires on every peer on its own.
    /// </summary>
    [DefaultExecutionOrder(-70)] // after TrainAmbientAudio (-80): reads its live signals
    public class TrainVoiceAudio : NetworkBehaviour, IRuntimable
    {
        [Header("Refs")]
        [SerializeField, RequiredValue] private TrainAmbientAudio _ambient;
        [SerializeField, RequiredValue] private TrainPressureSystem _pressure;

        [Tooltip("Hull emitters: boiler, running gear, coupling, roof, rear wall. " +
                 "MUST be children of the train or the sound stays on the rails behind. " +
                 "3D, Doppler 0, Spread 30-60, Volume 1 (volume is set from code).")]
        [SerializeField, RequiredValue] private AudioSource[] _emitters;

        [Tooltip("Separate emitter for boiler events. Larger Max Distance than the others: " +
                 "it's an announcement that those who already jumped off must hear too.")]
        [SerializeField, RequiredValue] private AudioSource _boilerEmitter;

        [Tooltip("Reach multiplier over the hull and boiler emitters' authored Min/Max Distance (NOT the horn). " +
                 "Checked on every play. 1 = as authored on the AudioSource, 0.5 = half as far, 2 = twice as far, 0 = silent.")]
        [SerializeField, Range(0f, 2f)] private float _rangeScale = 0.5f;

        [Header("Pools — Hull Voice")]
        [Tooltip("Healthy train: working metal. Spring creaks, rivet clicks, short steam puffs.")]
        [SerializeField] private SFXRangePicker _healthyGrumbles;

        [Tooltip("Starving train: same spots, but the sound is wrong now: strained, too long.")]
        [SerializeField] private SFXRangePicker _strainedGrumbles;

        [Tooltip("Dead boiler: lone ticks of cooling metal, dripping. THIS is the silence.")]
        [SerializeField] private SFXRangePicker _coolingTicks;

        [Header("Events")]
        [Tooltip("Once when pressure enters the critical zone. Must play BEFORE the train dies.")]
        [SerializeField] private SFXType _criticalOnsetSfx = SFXType.None;

        [Tooltip("Boiler death. One clip, no variations, to build a conditioned reflex.")]
        [SerializeField] private SFXType _boilerDeathSfx = SFXType.None;

        [Tooltip("Reignition after death. Must be clearer than the death: rescue should read " +
                 "less ambiguously than failure.")]
        [SerializeField] private SFXType _reigniteSfx = SFXType.None;

        [Tooltip("Mechanical failure; plays together with the loop dip (TrainAmbientAudio.TriggerStumble).")]
        [SerializeField] private SFXType _stumbleSfx = SFXType.None;

        [Header("Horn")]
        [Tooltip("SEPARATE horn emitter, a child of the train. Max Distance 1200-2000, " +
                 "Rolloff = Linear (Logarithmic fades out by 150 m at this range), " +
                 "Min Distance 25-40, Doppler 0.3-0.6, Spread 0. The only sound in the game " +
                 "that must reach the Critical zone.")]
        [SerializeField, RequiredValue] private AudioSource _hornEmitter;

        [Tooltip("Separate QUIET emitter for the empty-boiler wheeze, placed in the cab. " +
                 "Max Distance 12-18; this diagnostic must not be heard beyond the car.")]
        [SerializeField, RequiredValue] private AudioSource _hornStarvedEmitter;

        [Tooltip("Normal horn. One clip: it's a signal, not a texture, and variations blur it.")]
        [SerializeField] private SFXType _hornSfx = SFXType.None;

        [Tooltip("Horn on a dying boiler: wheeze, sputter, underblow. The button is NEVER dead; " +
                 "pressing it on an empty boiler honestly tells the crew there's no steam.")]
        [SerializeField] private SFXType _hornStarvedSfx = SFXType.None;

        [Tooltip("Delay from the lever pull to the sound. The valve needs time to open; " +
                 "without the pause the horn reads as a UI button rather than a mechanism.")]
        [SerializeField, Range(0f, 1f)] private float _hornSoundDelay = 0.3f;

        [Tooltip("Cooldown. While active, the lever's CanInteract is off.")]
        [SerializeField, Range(0.5f, 30f)] private float _hornCooldown = 5f;

        [Tooltip("Below this HealthT the horn breaks into a wheeze and does NOT spend pressure.")]
        [SerializeField, Range(0f, 1f)] private float _hornStarvedThreshold = 0.12f;

        [Tooltip("Horn pitch at an empty boiler. The tone drops with pressure, so " +
                 "the crew hears the train dying before they look at the gauge.")]
        [SerializeField, Range(0.4f, 1f)] private float _hornPitchAtDeath = 0.72f;

        [SerializeField, Range(0f, 1f)] private float _hornVolume = 1f;

        [SerializeField, Range(0f, 1f)] private float _hornStarvedVolume = 0.6f;

        [Header("Scheduling")]
        [Tooltip("Delay before the FIRST sound after spawn. Separate from the regular intervals, " +
                 "otherwise on a stopped train the first creak takes half a minute and a short " +
                 "test makes the system look broken.")]
        [SerializeField] private Vector2 _firstVoiceDelay = new(3f, 7f);

        [SerializeField] private Vector2 _intervalHealthy = new(9f, 20f);
        [SerializeField] private Vector2 _intervalStrained = new(3.5f, 8f);
        [Tooltip("Dead train. Rare and lonely; density kills the effect here.")]
        [SerializeField] private Vector2 _intervalDead = new(5f, 13f);

        [Tooltip("Interval multiplier on a stopped train. >1 = quieter when stopped.")]
        [SerializeField, Range(1f, 3f)] private float _stoppedIntervalMultiplier = 1.7f;

        [Header("Thresholds")]
        [SerializeField, Range(0f, 1f)] private float _strainedHealthThreshold = 0.42f;
        [SerializeField, Range(0f, 1f)] private float _deadHealthThreshold = 0.06f;

        [Tooltip("Chance a sick train stumbles instead of a regular sound. Keep it low: " +
                 "the stumble only works while it stays a break in habit.")]
        [SerializeField, Range(0f, 0.5f)] private float _stumbleChance = 0.12f;

        [Header("Mix")]
        [SerializeField, Range(0f, 1f)] private float _voiceVolume = 0.85f;
        [SerializeField, Range(0f, 1f)] private float _eventVolume = 1f;
        [SerializeField, Range(0f, 0.4f)] private float _pitchJitter = 0.08f;

        [Tooltip("Log every playback to the console. The only way to tell " +
                 "'scheduler didn't fire' from 'fired but inaudible'.")]
        [SerializeField] private bool _debugLogVoices;

        /// <summary>
        /// Fires on EVERY peer the instant the horn is committed — before the sound, at the moment
        /// the lever should visibly drop. Payload is steam strength 0..1 (0 = starved wheeze).
        /// Attach points: lever animation, steam VFX, and later "monsters heard that". 📣
        /// </summary>
        public event Action<float> OnHornFired;

        /// <summary>False while the horn is recharging — TrainHornInteractable gates CanInteract on it.</summary>
        public bool IsHornReady => !_hornOnCooldown.Value && Time.time >= _localHornLockUntil;

        /// <summary>Valve delay, so the lever's blow-shake can start exactly when the sound does.</summary>
        public float HornSoundDelay => _hornSoundDelay;

        private readonly NetworkVariable<bool> _hornOnCooldown = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IAudioReadService> _audio =
            new(() => ServiceLocator.Resolve<IAudioReadService>());

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        // ⏱️ Optimistic client-side lock: kills the button on the presser's machine immediately
        // instead of one RTT later, so a fast double-press can't queue a second request.
        private float _localHornLockUntil;

        private float _nextVoiceTime;
        private bool _subscribed;
        private PressureZone _lastZone;
        private bool _reignitedFromDead;

        // Authored reach per scaled emitter (hull + boiler; horn emitters stay out on purpose).
        private readonly Dictionary<AudioSource, AudioRangeScale> _ranges = new();

        private void Awake()
        {
            if (_emitters != null)
                foreach (var e in _emitters)
                    if (e != null && !_ranges.ContainsKey(e)) _ranges.Add(e, new AudioRangeScale(e));
            if (_boilerEmitter != null && !_ranges.ContainsKey(_boilerEmitter))
                _ranges.Add(_boilerEmitter, new AudioRangeScale(_boilerEmitter));
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            if (_pressure != null)
            {
                _lastZone = _pressure.CurrentZone;
                _pressure.OnZoneChanged += HandleZoneChanged;
                _subscribed = true;
            }

            _registry.Value.Register(this);

            if (!IsServer) return;

            ValidateSetup();
            _nextVoiceTime = Time.time + UnityEngine.Random.Range(_firstVoiceDelay.x, _firstVoiceDelay.y);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();

            if (_subscribed && _pressure != null) _pressure.OnZoneChanged -= HandleZoneChanged;
            _subscribed = false;

            if (_registry.IsValueCreated) _registry.Value.Unregister(this);
        }

        private void Update()
        {
            if (!IsServer || !IsSpawned) return;
            Server_TickScheduler();
        }

        /// <summary>
        /// Every failure mode here is SILENT by nature — an unassigned picker resolves to a
        /// one-element {None} range, which is not "empty" and raises nothing. Shout on spawn
        /// instead of letting the whole system look like it works. 🚨
        /// </summary>
        private void ValidateSetup()
        {
            if (_ambient == null) Debug.LogError("[TrainVoiceAudio] _ambient not assigned — scheduler is dead.", this);
            if (_emitters == null || _emitters.Length == 0)
                Debug.LogError("[TrainVoiceAudio] No emitters assigned — nothing can play.", this);

            WarnIfUnassigned(_healthyGrumbles.GetRandomClip(), nameof(_healthyGrumbles));
            WarnIfUnassigned(_strainedGrumbles.GetRandomClip(), nameof(_strainedGrumbles));
            WarnIfUnassigned(_coolingTicks.GetRandomClip(), nameof(_coolingTicks));
            ValidateHornSetup();
        }

        private void ValidateHornSetup()
        {
            if (_hornEmitter == null)
            {
                Debug.LogError("[TrainVoiceAudio] _hornEmitter not assigned — horn is silent.", this);
                return;
            }

            WarnIfUnassigned(_hornSfx, nameof(_hornSfx));

            // 📣 The whole point of the horn is reaching Critical zone (~170 m+). Default Unity
            // rolloff makes that inaudible and the bug reads as "clip is too quiet".
            if (_hornEmitter.maxDistance < 600f)
                Debug.LogWarning($"[TrainVoiceAudio] Horn maxDistance is {_hornEmitter.maxDistance:0} m — " +
                                 "too short to reach the far zones. Aim for 1200-2000 + Linear rolloff.", this);
        }

        private void WarnIfUnassigned(SFXType probe, string field)
        {
            if (probe == SFXType.None)
                Debug.LogError($"[TrainVoiceAudio] {field} resolves to None — set its range.", this);
        }

        /// <summary>
        /// Player-facing entry point — called by TrainHornInteractable on the pressing machine.
        /// Locks locally, then asks the server; the server owns cooldown and pressure truth.
        /// </summary>
        public void RequestHorn()
        {
            if (!IsSpawned || !IsHornReady) return;

            _localHornLockUntil = Time.time + _hornCooldown;
            RequestHornRpc();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestHornRpc(RpcParams rpcParams = default)
        {
            // A ghost's press spends its own long cooldown, but only when the horn would actually sound.
            if (_hornOnCooldown.Value) return;
            if (!PlayerGhost.Server_TryConsume(NetworkManager, rpcParams.Receive.SenderClientId, GhostAction.Horn)) return;
            Server_TriggerHorn();
        }

        /// <summary>
        /// Scripted/system horn — safe to call from anywhere on any machine, it hard-gates on
        /// IsServer and silently no-ops on clients. The horn is free: it never touches pressure,
        /// so spamming it can't starve the boiler below the departure threshold. 📣
        /// </summary>
        public void Server_TriggerHorn()
        {
            if (!IsServer || !IsSpawned) return;
            if (_hornOnCooldown.Value) return;

            float health = _ambient != null ? Mathf.Clamp01(_ambient.HealthT) : 1f;
            bool starved = health < _hornStarvedThreshold;

            _hornOnCooldown.Value = true;
            Everyone_PlayHornRpc(starved, health);
            Server_ReleaseHornCooldownAsync().Forget();
        }

        private async UniTaskVoid Server_ReleaseHornCooldownAsync()
        {
            bool canceled = await UniTask
                .Delay(TimeSpan.FromSeconds(_hornCooldown), cancellationToken: destroyCancellationToken)
                .SuppressCancellationThrow();

            if (canceled || !IsServer || !IsSpawned) return;
            _hornOnCooldown.Value = false;
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void Everyone_PlayHornRpc(bool starved, float health)
        {
            OnHornFired?.Invoke(starved ? 0f : health);
            PlayHornAsync(starved ? _hornStarvedSfx : _hornSfx, Mathf.Lerp(_hornPitchAtDeath, 1f, health), starved).Forget();
        }

        private async UniTaskVoid PlayHornAsync(SFXType type, float pitch, bool starved)
        {
            AudioSource emitter = starved ? _hornStarvedEmitter : _hornEmitter;
            if (emitter == null || type == SFXType.None) return;

            bool canceled = await UniTask
                .Delay(TimeSpan.FromSeconds(_hornSoundDelay), cancellationToken: destroyCancellationToken)
                .SuppressCancellationThrow();

            if (canceled || emitter == null) return;

            emitter.pitch = pitch;
            PlayOn(emitter, type, starved ? _hornStarvedVolume : _hornVolume, pitch);
        }

        private void Server_TickScheduler()
        {
            if (Time.time < _nextVoiceTime) return;
            ScheduleNextVoice();

            if (_ambient == null || _emitters == null || _emitters.Length == 0) return;

            float health = _ambient.HealthT;
            byte emitter = (byte)UnityEngine.Random.Range(0, _emitters.Length);
            float pitch = 1f + UnityEngine.Random.Range(-_pitchJitter, _pitchJitter);

            if (health < _deadHealthThreshold)
            {
                Broadcast(_coolingTicks.GetRandomClipNoRepeat(), emitter, pitch);
                return;
            }

            bool strained = health < _strainedHealthThreshold;

            if (strained && UnityEngine.Random.value < _stumbleChance)
            {
                Everyone_StumbleRpc(emitter, pitch);
                return;
            }

            // ⚠️ Called on the FIELD, never through a local — SFXRangePicker is a struct that
            // caches its resolved range and last-played clip inside itself. A copy would rebuild
            // the range by reflection on every call and lose no-repeat entirely.
            Broadcast(
                strained ? _strainedGrumbles.GetRandomClipNoRepeat() : _healthyGrumbles.GetRandomClipNoRepeat(),
                emitter, pitch);
        }

        private void Broadcast(SFXType type, byte emitter, float pitch)
        {
            if (type == SFXType.None) return;
            Everyone_PlayHullVoiceRpc(type, emitter, pitch);
        }

        /// <summary>
        /// Interval is driven by health first and speed second: a starving train talks MORE, a
        /// stopped one talks less. That ordering matters — the crew hears the boiler getting
        /// worse while the wheels are still turning normally. ⏱️
        /// </summary>
        private void ScheduleNextVoice()
        {
            float health = _ambient != null ? _ambient.HealthT : 1f;
            float speed = _ambient != null ? _ambient.SpeedRatio : 1f;

            Vector2 range;
            if (health < _deadHealthThreshold) range = _intervalDead;
            else if (health < _strainedHealthThreshold) range = _intervalStrained;
            else range = _intervalHealthy;

            float interval = UnityEngine.Random.Range(range.x, range.y);
            interval *= Mathf.Lerp(_stoppedIntervalMultiplier, 1f, Mathf.Clamp01(speed));

            _nextVoiceTime = Time.time + interval;
        }

        // NGO's default invoke permission is Everyone, so Server must be set explicitly on these broadcasts.
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void Everyone_PlayHullVoiceRpc(SFXType type, byte emitterIndex, float pitch)
        {
            PlayOn(ResolveEmitter(emitterIndex), type, _voiceVolume, pitch);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void Everyone_StumbleRpc(byte emitterIndex, float pitch)
        {
            _ambient?.TriggerStumble();
            PlayOn(ResolveEmitter(emitterIndex), _stumbleSfx, _eventVolume, pitch);
        }

        private void HandleZoneChanged(PressureZone zone)
        {
            PressureZone previous = _lastZone;
            _lastZone = zone;

            switch (zone)
            {
                // Rising out of Dead is ignition (e.g. leg 0 cold start), not a pressure warning. Any zone counts:
                // the zone is a replicated NetworkVariable, so a client can see Dead -> Normal when the climb
                // crosses Critical within one network tick.
                case not PressureZone.Dead when previous == PressureZone.Dead:
                    _reignitedFromDead = true;
                    PlayOn(_boilerEmitter, _reigniteSfx, _eventVolume, 1f);
                    break;
                // Critical onset only when falling into it from above.
                case PressureZone.Critical when previous is PressureZone.Normal or PressureZone.Overheat:
                    _reignitedFromDead = false;
                    PlayOn(_boilerEmitter, _criticalOnsetSfx, _eventVolume, 1f);
                    break;
                case PressureZone.Dead:
                    _reignitedFromDead = false;
                    PlayOn(_boilerEmitter, _boilerDeathSfx, _eventVolume, 1f);
                    break;
                // Recovering from Critical: skip if the ignition sound already played on this climb.
                case PressureZone.Normal when previous == PressureZone.Critical:
                    bool alreadyIgnited = _reignitedFromDead;
                    _reignitedFromDead = false;
                    if (!alreadyIgnited && _ambient != null && _ambient.HealthT < _strainedHealthThreshold)
                        PlayOn(_boilerEmitter, _reigniteSfx, _eventVolume, 1f);
                    break;
            }
        }

        private AudioSource ResolveEmitter(byte index) =>
            _emitters != null && _emitters.Length > 0
                ? _emitters[Mathf.Clamp(index, 0, _emitters.Length - 1)]
                : null;

        /// <summary>
        /// PlayOneShot, not Play: several groans can overlap on one emitter without cutting
        /// each other, and the source keeps whatever 3D setup it was given in the Inspector.
        /// ⚠️ Pitch is a property of the SOURCE, so a new one-shot re-pitches any still-ringing
        /// tail on that same emitter. Harmless at ±8%; keep _pitchJitter small.
        /// </summary>
        private void PlayOn(AudioSource emitter, SFXType type, float volume, float pitch)
        {
            if (emitter == null || type == SFXType.None) return;

            if (_ranges.TryGetValue(emitter, out AudioRangeScale range))
            {
                if (_rangeScale <= 0f) return;
                range.Apply(_rangeScale);
            }

            AudioClip clip = _audio.Value.GetSFX(type);
            if (clip == null)
            {
                Debug.LogWarning($"[TrainVoiceAudio] No clip mapped for {type}.", this);
                return;
            }

            // 🎛️ Pitch belongs to the SOURCE, not the one-shot: writing it while a previous
            // tail is still ringing snaps that tail's frequency mid-waveform — an audible click.
            // Overlaps are rare at our intervals, so skipping the jitter is the cheaper trade.
            if (!emitter.isPlaying) emitter.pitch = pitch;
            emitter.PlayOneShot(clip, volume);

            if (_debugLogVoices)
                Debug.Log($"[TrainVoiceAudio] {type} @ {emitter.name} · vol {volume:0.00} · pitch {pitch:0.00}", this);
        }

#if UNITY_EDITOR

        [Button("🔊 Test healthy"), PropertyOrder(30)]
        private void EditorTestHealthy() => EditorTest(_healthyGrumbles.GetRandomClipNoRepeat());

        [Button("🩸 Test strained"), PropertyOrder(31)]
        private void EditorTestStrained() => EditorTest(_strainedGrumbles.GetRandomClipNoRepeat());

        [Button("🧊 Test cooling"), PropertyOrder(32)]
        private void EditorTestCooling() => EditorTest(_coolingTicks.GetRandomClipNoRepeat());

        [Button("🫨 Test stumble"), PropertyOrder(33)]
        private void EditorTestStumble()
        {
            _ambient?.TriggerStumble();
            PlayOn(ResolveEmitter(0), _stumbleSfx, _eventVolume, 1f);
        }

        [Button("📣 Test horn (host only)"), PropertyOrder(34)]
        private void EditorTestHorn()
        {
            if (!Application.isPlaying) { Debug.LogWarning("[TrainVoiceAudio] Play mode only."); return; }
            Server_TriggerHorn();
        }

        // Plays locally only — no RPC. Lets a single-editor session verify clips, rolloff and
        // emitter placement without a host, which is where most of the setup time goes. 🎧
        private void EditorTest(SFXType type)
        {
            if (!Application.isPlaying) { Debug.LogWarning("[TrainVoiceAudio] Play mode only."); return; }
            byte emitter = (byte)UnityEngine.Random.Range(0, Mathf.Max(1, _emitters?.Length ?? 1));
            PlayOn(ResolveEmitter(emitter), type, _voiceVolume, 1f);
        }

#endif
    }
}