using Avgurenok.API;
using Sirenix.OdinInspector;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The horn lever in the locomotive: press E, the horn snaps down and springs back, and the blast follows.
    /// Plain MonoBehaviour: cooldown, pressure cost and broadcast live in TrainVoiceAudio, whose OnHornFired
    /// already reaches every peer. A hand-integrated spring (not a tween) lets the blow shake keep pushing the same state.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class TrainHornInteractable : MonoBehaviour, IInteractable, IInteractionPrompt, IWorldMarkable, IGhostInteractable
    {
        [Header("Refs")]
        [SerializeField, RequiredValue] private TrainVoiceAudio _voice;

        [Tooltip("Horn/lever mesh. The offset is computed in THIS object's axes and converted to the mesh " +
                 "parent's space, so the mesh can live anywhere (even inside an FBX), but not on this object, " +
                 "or the collider would move with it.")]
        [SerializeField, RequiredValue] private Transform _hornMesh;

        [Header("Press Impulse")]
        [Tooltip("Initial downward kick speed along local Y (m/s). Higher = sharper hit.")]
        [SerializeField, Range(0.05f, 4f)] private float _pressImpulse = 1.1f;

        [Tooltip("Sideways kick spread (m/s) on X/Z. Keep it subtle: mount play, not shaking.")]
        [SerializeField, Range(0f, 1f)] private float _lateralImpulse = 0.18f;

        [Header("Spring")]
        [Tooltip("Stiffness. Higher = faster return and higher oscillation frequency.")]
        [SerializeField, Range(20f, 600f)] private float _stiffness = 220f;

        [Tooltip("Damping. ~2*sqrt(stiffness) is critical (no bounce). " +
                 "Keep it BELOW that; the spring overshoot is the whole effect.")]
        [SerializeField, Range(1f, 60f)] private float _damping = 11f;

        [Tooltip("Max mesh offset from rest (m). Guards against the spring exploding on lag.")]
        [SerializeField, Range(0.01f, 0.5f)] private float _maxOffset = 0.12f;

        [Header("Blow Shake")]
        [Tooltip("Seconds the mesh shakes under the steam jet. Match the horn clip length.")]
        [SerializeField, Range(0f, 5f)] private float _shakeDuration = 1.4f;

        [Tooltip("Shake strength under steam (m/s^2). Scaled by pressure: a weak horn shakes less.")]
        [SerializeField, Range(0f, 20f)] private float _shakeAcceleration = 4.5f;

        [Header("Starved Notice")]
        [Tooltip("Bottom-line notice for the presser when the horn only hisses (boiler too cold).")]
        [SerializeField] private string _starvedNotice = "NO STEAM FOR THE HORN. BOILER TEMPERATURE TOO LOW.";
        [SerializeField] private Color _starvedNoticeInk = new(0.78f, 0.6f, 0.26f, 1f);
        [SerializeField, Min(1f)] private float _starvedNoticeSeconds = 4f;

        // Lowest possible: the horn fires only when nothing else is interactable in reach, so it never steals controls.
        public int Priority => int.MinValue;

        public bool CanInteract => _voice != null && _voice.IsHornReady;

        string IInteractionPrompt.InteractionPrompt => ControlHints.Horn;

        GhostAction IGhostInteractable.GhostAction => GhostAction.Horn;

        [Header("Outline")]
        [Tooltip("Meshes outlined up close under the crosshair and from afar (WorldMarkDirector). " +
                 "Filled in manually; there is no hierarchy auto-search.")]
        [SerializeField] private MeshRenderer[] _outlineRenderers = System.Array.Empty<MeshRenderer>();

        Renderer[] IHighlightable.GetOutlineRenderers() => _outlineRenderers;

        // Rides with the train, so it's a moving candidate; hidden while it can't be interacted with.

        Vector3 IWorldMarkable.MarkPosition => transform.position;
        bool IWorldMarkable.HasStaticPosition => false;
        Renderer[] IWorldMarkable.MarkRenderers => _outlineRenderers;
        bool IWorldMarkable.WantsMarking => CanInteract;

        public void Interact()
        {
            if (_voice == null || !_voice.IsHornReady) return;

            // Stamp BEFORE the request: on the host the RPC runs synchronously and HandleHornFired fires inside it.
            _selfKickedAt = Time.time;

            // Optimistic local kick to hide RTT; HandleHornFired swallows our own echo so it doesn't kick twice.
            Kick(1f);
            _voice.RequestHorn();
        }

        private const float SelfKickGuard = 0.6f;
        private const float RestEpsilon = 0.0001f;

        private Vector3 _restLocalPosition;
        private Vector3 _offset;
        private Vector3 _velocity;

        private float _shakeFrom;
        private float _shakeUntil;
        private float _shakeStrength = 1f;
        private float _selfKickedAt = -99f;

        private void Awake()
        {
            if (_hornMesh != null) _restLocalPosition = _hornMesh.localPosition;
        }

        private void OnEnable()
        {
            if (_voice != null) _voice.OnHornFired += HandleHornFired;
            WorldMarkDirector.Join(this);
        }

        private void OnDisable()
        {
            if (_voice != null) _voice.OnHornFired -= HandleHornFired;
            WorldMarkDirector.Leave(this);
        }

        private void HandleHornFired(float strength)
        {
            _shakeStrength = Mathf.Max(0.25f, strength);
            _cameraShakePending = strength > 0f;

            // Already kicked locally in Interact() — this is our own echo coming back.
            if (Time.time - _selfKickedAt < SelfKickGuard)
            {
                // strength 0 = starved blast (TrainVoiceAudio): tell the presser why it only hissed.
                if (strength <= 0f) ShowStarvedNotice();
                RearmShakeWindow();
                return;
            }

            Kick(1f);
        }

        private void ShowStarvedNotice()
        {
            if (ServiceLocator.Resolve<IRuntimeRegistry>().TryGetFirst(out ControlPromptCaption line))
                line.ShowNotice(Loc.T(_starvedNotice), _starvedNoticeInk, _starvedNoticeSeconds);
        }

        private void Kick(float strength)
        {
            _velocity.y -= _pressImpulse * strength;
            _velocity.x += Random.Range(-1f, 1f) * _lateralImpulse;
            _velocity.z += Random.Range(-1f, 1f) * _lateralImpulse;

            RearmShakeWindow();
        }

        // Shake starts when the STEAM starts, not when the lever drops — that's the valve delay
        // TrainVoiceAudio waits out before playing the clip.
        private void RearmShakeWindow()
        {
            float delay = _voice != null ? _voice.HornSoundDelay : 0f;
            _shakeFrom = Time.time + delay;
            _shakeUntil = _shakeFrom + _shakeDuration;
        }

        // LateUpdate: the mesh may be a child of an animated/synced rig, so we write the final
        // local position after everyone else had their say this frame.
        private void LateUpdate()
        {
            if (_hornMesh == null) return;

            // A stiff spring integrated with a 200 ms hitch frame explodes into orbit.
            float dt = Mathf.Min(Time.deltaTime, 0.02f);
            if (dt <= 0f) return;

            ApplyBlowShake(dt);
            IntegrateSpring(dt);
            TryFireCameraShake();

            _hornMesh.localPosition = _restLocalPosition + ToMeshParentSpace(_offset);
        }

        /// <summary>
        /// The spring lives in THIS object's meters and axes, but the mesh's localPosition is what moves.
        /// FBX parents often have x100 scale and Blender axes, so the offset must be converted.
        /// </summary>
        private Vector3 ToMeshParentSpace(Vector3 offset)
        {
            Vector3 world = transform.rotation * offset;
            Transform parent = _hornMesh.parent;
            return parent != null ? parent.InverseTransformVector(world) : world;
        }

        [Tooltip("Players within this radius feel the blast; OnHornFired already reaches every peer, so each shakes itself.")]
        [SerializeField, Min(0f)] private float _cameraShakeRadius = 30f;
        private bool _cameraShakePending;

        // Fires when the blast becomes audible (after the voice delay), not on the press.
        private void TryFireCameraShake()
        {
            if (!_cameraShakePending || Time.time < _shakeFrom) return;
            _cameraShakePending = false;
            CameraShake.LocalAt(transform.position, _cameraShakeRadius, CameraShake.Strength.Medium * _shakeStrength, _shakeDuration);
        }

        private void ApplyBlowShake(float dt)
        {
            if (Time.time < _shakeFrom || Time.time > _shakeUntil) return;
            _velocity += Random.insideUnitSphere * (_shakeAcceleration * _shakeStrength * dt);
        }

        private void IntegrateSpring(float dt)
        {
            Vector3 acceleration = -_stiffness * _offset - _damping * _velocity;
            _velocity += acceleration * dt;
            _offset = Vector3.ClampMagnitude(_offset + _velocity * dt, _maxOffset);

            if (_offset.sqrMagnitude >= RestEpsilon || _velocity.sqrMagnitude >= RestEpsilon) return;

            _offset = Vector3.zero;
            _velocity = Vector3.zero;
        }

#if UNITY_EDITOR

        [Button("📣 Kick lever (visual only)"), PropertyOrder(30)]
        private void EditorKick()
        {
            if (!Application.isPlaying) { Debug.LogWarning("[TrainHornInteractable] Play mode only."); return; }
            Kick(1f);
        }

#endif
    }
}