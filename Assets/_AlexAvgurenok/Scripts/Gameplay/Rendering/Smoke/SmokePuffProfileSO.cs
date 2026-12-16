using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One tunable look and physics of small-square smoke (blood-splatter style, unlit): cigarette smoke and frosty
    /// breath are two assets of this type driven by the same SmokePuffSystem. Physics, not scripted paths: buoyancy
    /// (negative gravity) lifts up to a rise-speed cap that also bleeds an exhale's impulse (or the legacy drag), curl
    /// noise grows with age, particles grow and fade.
    /// </summary>
    [CreateAssetMenu(fileName = "SmokePuff", menuName = "IRON MAW/Rendering/Smoke Puff Profile")]
    public class SmokePuffProfileSO : ScriptableObject
    {
        [SerializeField] private Material _material;

        [Header("Look")]
        [SerializeField] private Vector2 _size = new(0.0025f, 0.0045f);
        [Tooltip("Size multiplier at the end of a particle's life: smoke spreads.")]
        [SerializeField, Min(1f)] private float _grow = 9f;
        [Tooltip("On-screen size clamp in retro pixels (270 lines): fresh smoke is a pixel, old smoke a small blot.")]
        [SerializeField] private Vector2 _screenPixels = new(1f, 6f);
        [SerializeField, Min(1f)] private float _retroLines = 270f;
        [SerializeField] private Color _colorA = new(0.42f, 0.42f, 0.44f, 0.85f);
        [SerializeField] private Color _colorB = new(0.58f, 0.58f, 0.6f, 0.85f);
        [SerializeField, Min(16)] private int _maxParticles = 1500;

        [Header("Motion")]
        [Tooltip("Buoyancy as a gravity multiplier (negative = up). With the drag below it sets the rise speed.")]
        [SerializeField] private float _buoyancy = -0.035f;
        [Tooltip("Legacy motion (used only while Rise Speed is 0): Unity's LimitVelocity drag is a CONSTANT deceleration " +
                 "(m/s^2), so any drag above |buoyancy| x 9.81 freezes the smoke in place.")]
        [SerializeField, Min(0f)] private float _drag = 2.2f;
        [Tooltip("Speed cap (m/s) at birth (x) and at the end of life (y): buoyancy accelerates the smoke up to it, faster " +
                 "motion (an exhale, a swung hand) bleeds down to it. 0 = legacy drag model.")]
        [SerializeField] private Vector2 _riseSpeed = Vector2.zero;
        [Tooltip("With Rise Speed: share of the motion above the cap bled per 1/60 s (rescaled to the real frame time by " +
                 "SmokePuffSystem.Tick). 0.03: a 1.4 m/s exhale travels ~0.75 m.")]
        [SerializeField, Range(0f, 1f)] private float _dampen = 0.15f;
        [Tooltip("Share of the source's own motion (a walking smoker's hand) the smoke keeps at birth.")]
        [SerializeField, Range(0f, 1f)] private float _inheritVelocity;
        [Tooltip("Cap on the inherited speed (m/s): a whipped camera does not fling smoke across the room.")]
        [SerializeField, Min(0f)] private float _maxInheritSpeed = 2f;
        [SerializeField, Min(0f)] private float _curlStrength = 0.12f;
        [SerializeField, Min(0.01f)] private float _curlFrequency = 0.6f;

        [Header("Stream (a rising thread, e.g. the cigarette tip)")]
        [SerializeField] private Vector2 _streamLifetime = new(4f, 6.5f);
        [Tooltip("Upward kick at the source (m/s): the column climbs before it wanders.")]
        [SerializeField] private Vector2 _streamKick = new(0.12f, 0.3f);
        [Tooltip("Random sideways kick at the source (m/s): with the rise cap it never bleeds off, so it sets the column's width.")]
        [SerializeField, Min(0f)] private float _streamJitter = 0.03f;

        [Header("Exhale (a cone out of the mouth)")]
        [SerializeField, Min(0)] private int _exhaleCount = 140;
        [SerializeField] private Vector2 _exhaleSpeed = new(0.9f, 2.4f);
        [SerializeField, Range(0f, 80f)] private float _exhaleSpread = 26f;
        [SerializeField] private Vector2 _exhaleLifetime = new(3.5f, 6f);
        [Tooltip("Exhale particles start this many times bigger than the stream.")]
        [SerializeField, Min(0.1f)] private float _exhaleSizeScale = 2f;

        public Material Material => _material;
        public Vector2 Size => _size;
        public float Grow => _grow;
        public Vector2 ScreenPixels => _screenPixels;
        public float RetroLines => _retroLines;
        public Color ColorA => _colorA;
        public Color ColorB => _colorB;
        public int MaxParticles => _maxParticles;
        public float Buoyancy => _buoyancy;
        public float Drag => _drag;
        public Vector2 RiseSpeed => _riseSpeed;
        public float Dampen => _dampen;
        public float InheritVelocity => _inheritVelocity;
        public float MaxInheritSpeed => _maxInheritSpeed;
        public float CurlStrength => _curlStrength;
        public float CurlFrequency => _curlFrequency;
        public Vector2 StreamLifetime => _streamLifetime;
        public Vector2 StreamKick => _streamKick;
        public float StreamJitter => _streamJitter;
        public int ExhaleCount => _exhaleCount;
        public Vector2 ExhaleSpeed => _exhaleSpeed;
        public float ExhaleSpread => _exhaleSpread;
        public Vector2 ExhaleLifetime => _exhaleLifetime;
        public float ExhaleSizeScale => _exhaleSizeScale;

#if UNITY_EDITOR
        public void EditorSetup(Material material, Vector2 size, float grow, Color colorA, Color colorB, float buoyancy, float drag,
            int exhaleCount, Vector2 exhaleSpeed, float exhaleSpread, Vector2 exhaleLifetime, float exhaleSizeScale, int maxParticles)
        {
            _material = material;
            _size = size;
            _grow = grow;
            _colorA = colorA;
            _colorB = colorB;
            _buoyancy = buoyancy;
            _drag = drag;
            _exhaleCount = exhaleCount;
            _exhaleSpeed = exhaleSpeed;
            _exhaleSpread = exhaleSpread;
            _exhaleLifetime = exhaleLifetime;
            _exhaleSizeScale = exhaleSizeScale;
            _maxParticles = maxParticles;
        }
#endif
    }
}
