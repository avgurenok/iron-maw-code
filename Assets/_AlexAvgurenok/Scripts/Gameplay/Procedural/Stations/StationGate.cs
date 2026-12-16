using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Station gate (Gate_Vestibule): two sliding 4.7 m leaves plus an invisible seal across the vestibule.
    /// It decides nothing itself: StationDirector issues open/close/seal on every machine from replicated state,
    /// and the gate just moves at the same speed everywhere.
    /// The seal guarantees no way back: the opening is blocked even while the leaves are mid-travel.
    /// </summary>
    [DisallowMultipleComponent]
    public class StationGate : MonoBehaviour
    {
        private const string LeftPivotName = "Gate_DoorLeaf_L_Pivot";
        private const string RightPivotName = "Gate_DoorLeaf_R_Pivot";

        /// <summary>Full leaf travel time, s. StationDirector factors it into the approach distance.</summary>
        public const float DefaultTravelSeconds = 4f;

        [SerializeField] private StationGateSide _side;
        [SerializeField] private Transform _leftLeaf;
        [SerializeField] private Transform _rightLeaf;
        [SerializeField] private BoxCollider _seal;
        [Tooltip("Seconds for full leaf travel. Slow on purpose: it is a heavy steel slab.")]
        [SerializeField, Min(0.1f)] private float _travelSeconds = DefaultTravelSeconds;

        private Vector3 _leftClosed;
        private Vector3 _rightClosed;
        private float _openness;      // 0 = closed, 1 = open
        private float _target;
        private float _moveSeconds = DefaultTravelSeconds;
        private IAudioWriteService _audio;

        public StationGateSide Side => _side;
        public bool IsFullyOpen => _openness >= 1f;
        public bool IsFullyClosed => _openness <= 0f;
        /// <summary>0 = closed, 1 = open (the leaf position, not the target).</summary>
        public float Openness => _openness;
        public bool IsSealed => _seal != null && _seal.enabled;
        public float TravelSeconds => _travelSeconds;

        /// <summary>World point of the door plane on the track axis.</summary>
        public Vector3 DoorPlaneWorld => transform.TransformPoint(new Vector3(0f, 0f, StationLayout.DoorZInGate));

        /// <summary>Called by StationBuilder right after instantiating Gate_Vestibule.</summary>
        public void Setup(StationGateSide side, float travelSeconds)
        {
            _side = side;
            _travelSeconds = Mathf.Max(0.1f, travelSeconds);
            _leftLeaf = transform.Find(LeftPivotName);
            _rightLeaf = transform.Find(RightPivotName);
            if (_leftLeaf == null || _rightLeaf == null)
                Debug.LogError($"[{nameof(StationGate)}] '{name}': door leaf pivots not found — the Gate_Vestibule FBX changed?", this);

            var sealObject = new GameObject("Seal");
            sealObject.transform.SetParent(transform, false);
            _seal = sealObject.AddComponent<BoxCollider>();
            _seal.center = new Vector3(0f, StationLayout.VestibuleTop * 0.5f, StationLayout.DoorZInGate);
            _seal.size = new Vector3(StationLayout.TunnelHalfWidth * 2f + 0.4f, StationLayout.VestibuleTop + 0.4f, 0.6f);
            _seal.enabled = false;

            CacheClosedPose();
            _openness = _target = 0f;
            _moveSeconds = _travelSeconds;
            Apply();
        }

        private void Awake() => CacheClosedPose();

        private void CacheClosedPose()
        {
            if (_leftLeaf != null) _leftClosed = _leftLeaf.localPosition;
            if (_rightLeaf != null) _rightClosed = _rightLeaf.localPosition;
        }

        public void SetOpen(bool open) => SetOpen(open, _travelSeconds);

        /// <summary>
        /// Move toward the target with travelSeconds per full travel. Must be identical on all machines
        /// (it comes from the StationDirector prefab), otherwise the leaves desync.
        /// </summary>
        public void SetOpen(bool open, float travelSeconds)
        {
            float target = open ? 1f : 0f;
            if (!Mathf.Approximately(target, _target) && !Mathf.Approximately(_openness, target))
            {
                AudioTuningSO.StationSection st = AudioTuningSO.Instance.Station;
                PlayCue(open ? st.gateOpenStart : st.gateCloseStart);
            }
            _target = target;
            _moveSeconds = Mathf.Max(0.1f, travelSeconds);
        }

        // Sounds: AudioTuning -> Station.gate*.
        private void PlayCue(SfxCue cue)
        {
            if (!cue.IsSet) return;
            _audio ??= ServiceLocator.Resolve<IAudioWriteService>();
            _audio.PlaySFX(cue.sfx, DoorPlaneWorld, cue.tune.volume, cue.tune.Rolloff());
        }

        public void SetSealed(bool sealedShut)
        {
            if (_seal != null) _seal.enabled = sealedShut;
        }

        /// <summary>Snap the leaves instantly (late join, state restore).</summary>
        public void Snap(bool open)
        {
            _target = _openness = open ? 1f : 0f;
            Apply();
        }

        private void Update()
        {
            // Exact: an "approximately open" leaf (0.9999992) never reported IsFullyOpen and held a departing train forever.
            if (_openness == _target) return;
            _openness = Mathf.MoveTowards(_openness, _target, Time.deltaTime / _moveSeconds);
            Apply();
            if (_openness <= 0f) PlayCue(AudioTuningSO.Instance.Station.gateClosed);
        }

        private void Apply()
        {
            // Ease in and out so the heavy slab neither jerks nor slams.
            float slide = Mathf.SmoothStep(0f, 1f, _openness) * StationLayout.DoorOpenDistance;
            if (_leftLeaf != null) _leftLeaf.localPosition = _leftClosed + Vector3.left * slide;
            if (_rightLeaf != null) _rightLeaf.localPosition = _rightClosed + Vector3.right * slide;
        }
    }
}
