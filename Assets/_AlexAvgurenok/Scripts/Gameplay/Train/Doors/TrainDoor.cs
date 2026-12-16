using Avgurenok.API;
using System.Collections;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Sits on each door prefab. Knows its index in TrainDoorManager and plays
    /// the Legacy Animation clip when the manager tells it to update.
    ///
    /// ─── Separation of concerns ──────────────────────────────────────────────────
    /// TrainDoor        → visuals only (animation, local state).
    /// TrainDoorManager → network authority (NetworkVariable, RPCs, toggle logic).
    ///
    /// ─── IInteractable ───────────────────────────────────────────────────────────
    /// Priority 5 — beats item pickups (0), loses to ladders (10).
    /// Interact() forwards the request to TrainDoorManager, which owns network state.
    /// The manager calls back ApplyState() on all clients via ClientRpc.
    ///
    /// ─── Animation ───────────────────────────────────────────────────────────────
    /// Uses the Legacy Animation component (not Animator). Clip names must match
    /// the serialized string fields below. Both clips must be WrapMode.Once.
    /// </summary>
    [RequireComponent(typeof(Animation))]
    public class TrainDoor : MonoBehaviour, IInteractable, IInteractionPrompt, IWorldMarkable
    {
        [Header("Animation Clip Names")]
        [Tooltip("Exact name of the open clip in the Legacy Animation component.")]
        [SerializeField] private string _openClipName = "Open";

        [Tooltip("Exact name of the close clip in the Legacy Animation component.")]
        [SerializeField] private string _closeClipName = "Close";

        [Header("Audio")]
        [Tooltip("Played when the door opens. Optional — leave empty to skip.")]
        [SerializeField] private AudioSource _openAudio;

        [Tooltip("Played when the door closes. Optional — leave empty to skip.")]
        [SerializeField] private AudioSource _closeAudio;

        [Tooltip("Played when the player interacts with a door that is still locked. Optional — leave empty to skip.")]
        [SerializeField] private AudioSource _lockedRejectAudio;

        /// <summary>Beats item pickup (0), loses to ladders (10).</summary>
        public int Priority => 5;

        /// <summary>False while animation is playing — prevents double-trigger spam. Locked doors stay interactable so the player gets the reject cue instead of silently ignoring input.</summary>
        public bool CanInteract => !_isAnimating;

        string IInteractionPrompt.InteractionPrompt =>
            _isLocked ? ControlHints.DoorLocked : _isOpen ? ControlHints.DoorClose : ControlHints.DoorOpen;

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

        /// <summary>Called by PlayerInteractor when the player presses E on this door.</summary>
        public void Interact()
        {
            if (_manager == null)
            {
                Debug.LogWarning($"[TrainDoor] Interact called but Initialize() was never called.", this);
                return;
            }

            if (_isLocked)
            {
                PlayLockedRejectAudio();
                return;
            }

            _manager.RequestToggle(_doorIndex);
        }

        public bool IsOpen => _isOpen;
        public bool IsLocked => _isLocked;

        /// <summary>Index this door was registered under in TrainDoorManager's _doors list. -1 until Initialize() runs.</summary>
        public int DoorIndex => _doorIndex;

        /// <summary>NetworkObjectId of the owning TrainDoorManager — lets TrainKey resolve it server-side without a scene-wide search.</summary>
        public ulong OwningManagerNetworkObjectId => _manager != null ? _manager.NetworkObjectId : 0;

        private bool _isOpen;
        private bool _isLocked;
        private bool _isAnimating;
        private Coroutine _trackingCoroutine;

        private Animation _animation;
        private TrainDoorManager _manager;
        private int _doorIndex = -1;

        private void OnEnable() => WorldMarkDirector.Join(this);

        private void OnDisable() => WorldMarkDirector.Leave(this);

        private void Awake()
        {
            _animation = GetComponent<Animation>();
            EnsureClipsAreWrapModeOnce();
        }

        /// <summary>
        /// Called by TrainDoorManager once during Start so each door knows its index.
        /// </summary>
        public void Initialize(TrainDoorManager manager, int index)
        {
            _manager = manager;
            _doorIndex = index;
        }

        /// <summary>
        /// Apply the authoritative state from the server.
        /// Safe to call on all clients — only plays the animation if state actually changed.
        /// </summary>
        public void ApplyState(bool open)
        {
            if (_isOpen == open) return;

            _isOpen = open;
            PlayClip(open ? _openClipName : _closeClipName);
        }

        /// <summary>
        /// Apply the authoritative lock state from the server. Unlocking is permanent for the
        /// whole session — TrainDoorManager never re-locks a door once unlocked, so this only
        /// ever flips false→true→(never back).
        /// </summary>
        public void ApplyLockState(bool locked) => _isLocked = locked;

        private void EnsureClipsAreWrapModeOnce()
        {
            if (_animation == null) return;

            foreach (AnimationState state in _animation)
                state.wrapMode = WrapMode.Once;
        }

        private void PlayClip(string clipName)
        {
            if (_animation == null) return;

            if (_animation.GetClip(clipName) == null)
            {
                Debug.LogWarning($"[TrainDoor] Clip '{clipName}' not found on '{gameObject.name}'. " +
                                 $"Check the clip name in the Animation component.", this);
                return;
            }

            if (_trackingCoroutine != null)
                StopCoroutine(_trackingCoroutine);

            _animation.Play(clipName);
            PlayAudio(clipName == _openClipName);
            _trackingCoroutine = StartCoroutine(WaitForAnimationEnd(clipName));
        }

        /// <summary>Polls each frame until the clip finishes, then re-enables CanInteract.</summary>
        private IEnumerator WaitForAnimationEnd(string clipName)
        {
            _isAnimating = true;

            while (_animation.IsPlaying(clipName))
                yield return null;

            _isAnimating = false;
            _trackingCoroutine = null;
        }

        private void PlayAudio(bool opening)
        {
            AudioSource source = opening ? _openAudio : _closeAudio;
            if (source != null) source.Play();
        }

        private void PlayLockedRejectAudio()
        {
            if (_lockedRejectAudio != null) _lockedRejectAudio.Play();
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            Gizmos.color = _isLocked ? Color.magenta : (_isOpen ? Color.green : Color.red);
            Gizmos.DrawWireCube(transform.position + Vector3.up * 1f, new Vector3(0.1f, 2f, 1f));

            string state = _isLocked ? "LOCKED" : (_isOpen ? "OPEN" : "CLOSED");
            UnityEditor.Handles.Label(
                transform.position + Vector3.up * 2.5f,
                $"Door[{(_doorIndex >= 0 ? _doorIndex.ToString() : "?")}] {state}"
            );
        }
#endif
    }
}