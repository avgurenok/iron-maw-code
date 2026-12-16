using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Audio;

namespace Avgurenok.Core
{
    /// <summary>
    /// Web mirror of the AudioMixer. On Web, Unity only applies group volumes, so snapshot lowpass/distortion/reverb,
    /// bus filters and per-source occlusion low-pass silently do nothing. This component rebuilds them with native
    /// Web Audio nodes (IronMawWebAudioFx.jslib) hooked into Unity's own graph.
    /// Snapshot values come from the baked WebAudioMixerProfileSO table (not readable at runtime via any API);
    /// gameplay-exposed parameters are read with GetFloat each frame; source bus/low-pass travel as a
    /// WebAudioSourceTag in spatialBlend. In the Editor and on desktop it only computes the blend.
    /// Photon voice on Web reads MasterLowpassHz from here.
    /// </summary>
    [DefaultExecutionOrder(-150)]
    public partial class WebAudioMixerMirror : MonoBehaviour
    {
        [SerializeField, RequiredValue] private WebAudioMixerProfileSO _profile;
        [SerializeField, RequiredValue] private AudioMixer _mixer;

        // CS0414: both fields are read only in the WebGL player branch below.
#pragma warning disable CS0414
        [Tooltip("How often to scan all scene AudioSources to tag new ones, in seconds.")]
        [SerializeField] private float _tagScanInterval = 0.5f;

        [Tooltip("Browser-side filter smoothing time constant, in seconds. Cutoff jumps click.")]
        [SerializeField] private float _filterTimeConstant = 0.05f;
#pragma warning restore CS0414

        [AutoStaticsCleanup]
        public static WebAudioMixerMirror Instance { get; private set; }

        /// <summary>Current snapshot Master lowpass, for voice chat which lives outside Unity on Web.</summary>
        public static float MasterLowpassHz => Instance != null ? Instance._current.MasterLowpassHz : 22000f;

        private WebAudioMixerProfileSO.SnapshotFx _from;
        private WebAudioMixerProfileSO.SnapshotFx _target;
        private WebAudioMixerProfileSO.SnapshotFx _current;
        private float _blendDuration;
        private float _blendElapsed;

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern int IronMawWebAudioFx_Init();
        [DllImport("__Internal")] private static extern void IronMawWebAudioFx_SetCompressor(double thresholdDb, double attackMs, double releaseMs, double makeupDb);
        [DllImport("__Internal")] private static extern void IronMawWebAudioFx_SetMaster(double lowpassHz, double distortion, double dryMb, double roomMb, double lateMb, double decaySeconds, double timeConstant);
        [DllImport("__Internal")] private static extern void IronMawWebAudioFx_SetBuses(double worldLp, double sfxLp, double trainHp, double trainLp, double voidLp, double uiLp, double timeConstant);
        [DllImport("__Internal")] private static extern void IronMawWebAudioFx_SetLofi(string config);

        private enum HookState { Pending, Active, Unsupported }
        private HookState _hook = HookState.Pending;
        private float _nextHookAttempt;
        private float _nextTagScan;
        private WebAudioMixerProfileSO.SnapshotFx _sent;
        private bool _sentAny;
#endif

        private void Awake()
        {
            Instance = this;
            WebAudioSourceTag.Configure(_profile);
#if UNITY_WEBGL && !UNITY_EDITOR
            // Decoded clips wait for this table (desktop import rates), so send it before anything else.
            if (_profile != null) IronMawWebAudioFx_SetLofi(_profile.LofiConfig());
#endif

            string start = _profile != null ? _profile.StartSnapshot : "Clean";
            if (_profile == null || !_profile.TryGetSnapshot(start, out _current))
                _current = Neutral();
            _from = _target = _current;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        /// <summary>
        /// Called by AudioManager, the single snapshot entry point. Mirrors AudioMixer.TransitionToSnapshots:
        /// target is the weighted average, transition is linear.
        /// </summary>
        public void NotifySnapshotTransition(AudioSnapshot[] snapshots, float[] weights, float timeToReach)
        {
            if (_profile == null || snapshots == null || weights == null || snapshots.Length != weights.Length) return;

            float total = 0f;
            var sum = new WebAudioMixerProfileSO.SnapshotFx();
            for (int i = 0; i < snapshots.Length; i++)
            {
                float w = Mathf.Max(0f, weights[i]);
                if (w <= 0f || !_profile.TryGetSnapshot(ToMixerName(snapshots[i]), out var fx)) continue;
                Accumulate(ref sum, fx, w);
                total += w;
            }
            if (total <= 0f) return;
            Scale(ref sum, 1f / total);

            _from = _current;
            _target = sum;
            _blendDuration = Mathf.Max(0f, timeToReach);
            _blendElapsed = 0f;
            if (_blendDuration <= 0f) _current = _target;
        }

        public void NotifySnapshotTransition(AudioSnapshot snapshot, float timeToReach) =>
            NotifySnapshotTransition(new[] { snapshot }, new[] { 1f }, timeToReach);

        private static string ToMixerName(AudioSnapshot snapshot) => snapshot switch
        {
            AudioSnapshot.Adrenalin => "Adrenaline",
            _ => snapshot.ToString(),
        };

        private void Update()
        {
            if (_blendElapsed < _blendDuration)
            {
                _blendElapsed += Time.unscaledDeltaTime;
                float t = Mathf.Clamp01(_blendElapsed / _blendDuration);
                _current = Lerp(_from, _target, t);
            }

            // Gameplay writes these via SetFloat on top of snapshots.
            if (_mixer != null)
            {
                if (_mixer.GetFloat(nameof(MixerParameter.WorldBusLowpass), out float worldLp)) _current.WorldBusLowpassHz = worldLp;
                if (_mixer.GetFloat(nameof(MixerParameter.TrainAmbientHighpass), out float trainHp)) _current.TrainAmbientHighpassHz = trainHp;
            }

#if UNITY_WEBGL && !UNITY_EDITOR
            TickWeb();
#endif
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private void TickWeb()
        {
            if (_hook == HookState.Unsupported) return;

            if (_hook == HookState.Pending)
            {
                if (Time.unscaledTime < _nextHookAttempt) return;
                _nextHookAttempt = Time.unscaledTime + 1f;

                // 1 = hooked; 0 = WEBAudio not up yet, retry; -1 = unrecognized Audio.js.
                int result = IronMawWebAudioFx_Init();
                if (result < 0)
                {
                    _hook = HookState.Unsupported;
                    Debug.LogWarning($"[{nameof(WebAudioMixerMirror)}] Unity Web audio backend layout not recognised — mixer effects stay off on Web (volumes still work).");
                    return;
                }
                if (result == 0) return;

                _hook = HookState.Active;
                IronMawWebAudioFx_SetCompressor(_profile.CompressorThresholdDb, _profile.CompressorAttackMs, _profile.CompressorReleaseMs, _profile.CompressorMakeupDb);
                Debug.Log($"[{nameof(WebAudioMixerMirror)}] Web mixer effects active (master chain + {_profile.Groups.Length} group mappings).");
            }

            PushIfChanged();

            if (Time.unscaledTime >= _nextTagScan)
            {
                _nextTagScan = Time.unscaledTime + _tagScanInterval;
                foreach (var source in FindObjectsByType<AudioSource>(FindObjectsInactive.Exclude))
                    WebAudioSourceTag.Apply(source);
            }
        }

        private void PushIfChanged()
        {
            var c = _current;
            var s = _sent;
            bool masterChanged = !_sentAny
                || Differs(c.MasterLowpassHz, s.MasterLowpassHz) || Differs(c.DistortionLevel, s.DistortionLevel, 0.002f)
                || Differs(c.ReverbDryMb, s.ReverbDryMb, 5f) || Differs(c.ReverbRoomMb, s.ReverbRoomMb, 5f)
                || Differs(c.ReverbLateMb, s.ReverbLateMb, 5f) || Differs(c.ReverbDecaySeconds, s.ReverbDecaySeconds, 0.02f);
            bool busesChanged = !_sentAny
                || Differs(c.WorldBusLowpassHz, s.WorldBusLowpassHz) || Differs(c.SfxLowpassHz, s.SfxLowpassHz)
                || Differs(c.TrainAmbientHighpassHz, s.TrainAmbientHighpassHz) || Differs(c.TrainAmbientLowpassHz, s.TrainAmbientLowpassHz)
                || Differs(c.VoidLowpassHz, s.VoidLowpassHz) || Differs(c.UiLowpassHz, s.UiLowpassHz);

            if (masterChanged)
                IronMawWebAudioFx_SetMaster(c.MasterLowpassHz, c.DistortionLevel, c.ReverbDryMb, c.ReverbRoomMb, c.ReverbLateMb, c.ReverbDecaySeconds, _filterTimeConstant);
            if (busesChanged)
                IronMawWebAudioFx_SetBuses(c.WorldBusLowpassHz, c.SfxLowpassHz, c.TrainAmbientHighpassHz, c.TrainAmbientLowpassHz, c.VoidLowpassHz, c.UiLowpassHz, _filterTimeConstant);

            if (masterChanged || busesChanged)
            {
                _sent = c;
                _sentAny = true;
            }
        }

        // Relative comparison: 1 Hz at 20 kHz is noise, at 30 Hz it's audible.
        private static bool Differs(float a, float b) => Mathf.Abs(a - b) > Mathf.Max(1f, 0.005f * Mathf.Abs(b));
        private static bool Differs(float a, float b, float eps) => Mathf.Abs(a - b) > eps;
#endif

        private static WebAudioMixerProfileSO.SnapshotFx Neutral() => new()
        {
            MasterLowpassHz = 22000f,
            ReverbDryMb = 0f,
            ReverbRoomMb = -10000f,
            ReverbLateMb = -10000f,
            ReverbDecaySeconds = 1f,
            WorldBusLowpassHz = 22000f,
            SfxLowpassHz = 22000f,
            TrainAmbientHighpassHz = 10f,
            TrainAmbientLowpassHz = 22000f,
            VoidLowpassHz = 22000f,
            UiLowpassHz = 22000f,
        };

        private static void Accumulate(ref WebAudioMixerProfileSO.SnapshotFx sum, in WebAudioMixerProfileSO.SnapshotFx fx, float w)
        {
            sum.MasterLowpassHz += fx.MasterLowpassHz * w;
            sum.DistortionLevel += fx.DistortionLevel * w;
            sum.ReverbDryMb += fx.ReverbDryMb * w;
            sum.ReverbRoomMb += fx.ReverbRoomMb * w;
            sum.ReverbLateMb += fx.ReverbLateMb * w;
            sum.ReverbDecaySeconds += fx.ReverbDecaySeconds * w;
            sum.WorldBusLowpassHz += fx.WorldBusLowpassHz * w;
            sum.SfxLowpassHz += fx.SfxLowpassHz * w;
            sum.TrainAmbientHighpassHz += fx.TrainAmbientHighpassHz * w;
            sum.TrainAmbientLowpassHz += fx.TrainAmbientLowpassHz * w;
            sum.VoidLowpassHz += fx.VoidLowpassHz * w;
            sum.UiLowpassHz += fx.UiLowpassHz * w;
        }

        private static void Scale(ref WebAudioMixerProfileSO.SnapshotFx v, float k)
        {
            var zero = new WebAudioMixerProfileSO.SnapshotFx();
            var result = zero;
            Accumulate(ref result, v, k);
            result.Snapshot = v.Snapshot;
            v = result;
        }

        private static WebAudioMixerProfileSO.SnapshotFx Lerp(in WebAudioMixerProfileSO.SnapshotFx a, in WebAudioMixerProfileSO.SnapshotFx b, float t)
        {
            var r = new WebAudioMixerProfileSO.SnapshotFx();
            Accumulate(ref r, a, 1f - t);
            Accumulate(ref r, b, t);
            return r;
        }
    }
}
