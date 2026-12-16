using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Knobs for the owner's first-person body clone (FirstPersonBody). Asset: Settings/Player/FirstPersonBodySettings
    /// (created by IRON MAW/Player/Build First Person Body Settings, also added to Preloaded Assets: the owner's body
    /// spawns from runtime code that needs it before any scene object exists).
    /// </summary>
    public class FirstPersonBodySettings : PreloadedSettings<FirstPersonBodySettings>
    {
        [Tooltip("Master switch: the owner sees its own torso and legs. Off = the owner has no clone at all (the old ShadowsOnly body only).")]
        [SerializeField] private bool _enabled = true;

        [Header("Clone source")]
        [Tooltip("The model instantiated for the clone (forgotten52_fp.fbx: no head, closed collar lid).")]
        [SerializeField] private GameObject _model;
        [Tooltip("Animator controller of the clone. Empty = the networked body's controller.")]
        [SerializeField] private RuntimeAnimatorController _controller;
        [Tooltip("Renderers (by name) the clone never shows (none needed with the FP model).")]
        [SerializeField] private string[] _hiddenRenderers = System.Array.Empty<string>();
        [Tooltip("Scale the head bone to ~0 after every update. For a model whose head geometry is part of another mesh (Torso).")]
        [SerializeField] private bool _collapseHeadBone;

        [Header("Placement (neck relative to the camera)")]
        [Tooltip("Neck bone sits this far behind the camera along the body's yaw (m).")]
        [SerializeField, Min(0f)] private float _neckBehindCamera = 0.05f;
        [Tooltip("Neck bone sits this far below the camera (m). 0.15 = the standing neck of the Forgotten (1.17 m) under the 1.32 m eye.")]
        [SerializeField] private float _neckBelowCamera = 0.15f;
        [Tooltip("How far the clone may move vertically from the feet (m): beyond it the neck no longer follows the camera, so the feet never sink or float visibly (crouching).")]
        [SerializeField, Min(0f)] private float _maxVerticalShift = 0.15f;

        [Tooltip("Same, while crouched (the crouch clip's neck is far above the low camera: more shift keeps the clone's collar out of the view; the feet sink into the floor).")]
        [SerializeField, Min(0f)] private float _crouchMaxVerticalShift = 0.3f;

        [Header("Look down (back shift)")]
        [Tooltip("Looking down moves the clone this far back from the camera (m) so the view reaches the chest front, belly and feet instead of the coat collar. 0 = off.")]
        [SerializeField, Min(0f)] private float _lookDownBackShift = 0.06f;
        [Tooltip("Look-down angle (deg) where the back shift starts.")]
        [SerializeField, Range(0f, 90f)] private float _lookDownStartDegrees = 30f;
        [Tooltip("Look-down angle (deg) where the back shift is complete.")]
        [SerializeField, Range(0f, 90f)] private float _lookDownEndDegrees = 75f;
        [Tooltip("Share of the gaze pitch the spine bends by at the full look-down (grows from the base 'Look Body Weight'): the chest and belly fold toward the view.")]
        [SerializeField, Range(0f, 1f)] private float _lookDownLean = 0.1f;
        [Tooltip("Collapse the neck bone (and the head under it) to ~0 while looking down, so the open collar's inside (a white cone) never shows.")]
        [SerializeField] private bool _collapseNeckLookingDown = false;

        [Header("Look down (lean back)")]
        [Tooltip("Looking down leans the clone back about its feet by this many degrees per degree of pitch beyond the start (the chest turns up toward the view, the legs come forward).")]
        [SerializeField, Min(0f)] private float _leanPerDegree = 0.45f;
        [Tooltip("Largest lean (deg).")]
        [SerializeField, Range(0f, 45f)] private float _leanMaxDegrees = 16f;
        [Tooltip("Look-down pitch (deg) where the lean starts.")]
        [SerializeField, Range(0f, 90f)] private float _leanStartDegrees = 30f;

        [Header("Feet (foot IK while the clone is lowered)")]
        [Tooltip("Pin the clone's feet on the floor (humanoid foot IK) while the clone is lowered to keep its neck under the eye (crouch).")]
        [SerializeField] private bool _footIk = true;
        [Tooltip("Knee hint distance in front of the animated knee (m): more = the knees bend forward more.")]
        [SerializeField, Min(0f)] private float _kneeForward = 0.35f;

        [Header("Look")]
        [Tooltip("Share of the gaze pitch the spine bends by (0 = upright torso, the legs and chest never fold into the view).")]
        [SerializeField, Range(0f, 1f)] private float _lookBodyWeight = 0.1f;

        [Header("Arms")]
        [Tooltip("Seconds the right hand (or both, carrying) takes to blend onto the item and back to the clip's hanging pose.")]
        [SerializeField, Min(0.01f)] private float _handBlendSeconds = 0.12f;

        [Header("Arm swing (free hands, owner view only)")]
        [Tooltip("Walk/run: each free upper arm's forward/back swing angle (side view, 0 = hanging) is scaled by this (1 = the clip as is). Twist, elbow and wrist stay the clip's. The networked body keeps the plain clip.")]
        [SerializeField, Min(1f)] private float _swingGain = 1.3f;
        [Tooltip("Running: upper arms lifted forward (deg). More pushes the forearm toward vertical (the run clip bends the elbow ~90 deg).")]
        [SerializeField, Range(0f, 90f)] private float _swingRunLiftDegrees = 15f;
        [Tooltip("Walking: upper arms lifted forward (deg).")]
        [SerializeField, Range(0f, 90f)] private float _swingWalkLiftDegrees = 15f;
        [Tooltip("0..1 while walking/running: the free hands and fingers keep their idle relation to the forearm (palm to the body, straight wrist) instead of the clips' wrist/finger flailing.")]
        [SerializeField, Range(0f, 1f)] private float _swingHandHold = 1f;

        [Header("Shadow of the old body (OwnerBodyShadow)")]
        [Tooltip("The old networked body's shadow-map depth is pushed this far away from the light (m) at the feet. Keep it ~0: the contact shadow at the feet.")]
        [SerializeField, Min(0f)] private float _shadowPushFeet;
        [Tooltip("Push (m) on the body above the ramp: must exceed the gap between the old body and the clone surface, but stay below the distance to the ground along the light ray.")]
        [SerializeField, Min(0f)] private float _shadowPushBody = 0.4f;
        [Tooltip("Height above the feet (m) where the push starts to grow from the feet value to the body value.")]
        [SerializeField, Min(0f)] private float _shadowRampStart = 0.15f;
        [Tooltip("Height above the feet (m) where the push is the full body value.")]
        [SerializeField, Min(0f)] private float _shadowRampEnd = 0.6f;

        public bool Enabled => _enabled;
        public float ShadowPushFeet => _shadowPushFeet;
        public float ShadowPushBody => _shadowPushBody;
        public float ShadowRampStart => _shadowRampStart;
        public float ShadowRampEnd => _shadowRampEnd;
        public GameObject Model => _model;
        public RuntimeAnimatorController Controller => _controller;
        public string[] HiddenRenderers => _hiddenRenderers;
        public bool CollapseHeadBone => _collapseHeadBone;
        public float NeckBehindCamera => _neckBehindCamera;
        public float NeckBelowCamera => _neckBelowCamera;
        public float MaxVerticalShift => _maxVerticalShift;
        public float CrouchMaxVerticalShift => _crouchMaxVerticalShift;
        public float LookDownBackShift => _lookDownBackShift;
        public float LookDownStartDegrees => _lookDownStartDegrees;
        public float LookDownEndDegrees => _lookDownEndDegrees;
        public float LookDownLean => _lookDownLean;
        public bool CollapseNeckLookingDown => _collapseNeckLookingDown;
        public float LeanPerDegree => _leanPerDegree;
        public float LeanMaxDegrees => _leanMaxDegrees;
        public float LeanStartDegrees => _leanStartDegrees;
        public bool FootIk => _footIk;
        public float KneeForward => _kneeForward;
        public float LookBodyWeight => _lookBodyWeight;
        public float HandBlendSeconds => _handBlendSeconds;
        public float SwingGain => _swingGain;
        public float SwingRunLiftDegrees => _swingRunLiftDegrees;
        public float SwingHandHold => _swingHandHold;
        public float SwingWalkLiftDegrees => _swingWalkLiftDegrees;
    }
}
