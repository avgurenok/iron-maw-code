using Avgurenok.API;
using System;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Rendering;
using UnityEngine.Serialization;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Cab range finder on Interior_Timer: meters along the track from the locomotive tail back to the Persecutor,
    /// drawn like the altar rate CRT (AltarRateScreen): "0420M" in the paper pixel font on a tiny point-sampled mask,
    /// showing the host's replicated reading (PersecutorRangeReadout: lagging jumps, rare strong false readings),
    /// rendered by the "IRON MAW/CRT Screen" shader on a flat face that follows the measured screen outline.
    /// Phosphor by danger zone: far green, tracking yellow, close red, closing-in red blinking, hugging red blinking
    /// faster as the devour timer runs. No monster on the leg (or the train docking): dim "-----".
    /// Zones only step back toward safety past a hysteresis margin, so the color never flickers on a border.
    /// Final chase (leg finale): always red and blinking, with a beep each time the digits light up.
    /// Same number on every machine; the mask is redrawn only when visible digits change.
    /// </summary>
    [DisallowMultipleComponent]
    public class PersecutorRangeDisplay : MonoBehaviour
    {
        private const int Chars = 5;
        private const int PadX = 3;
        private const int MaxShownMeters = 9999;

        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int PhosphorId = Shader.PropertyToID("_PhosphorColor");
        private static readonly int GlassId = Shader.PropertyToID("_GlassColor");

        [Header("References")]
        [SerializeField, RequiredValue] private PaperFontSO _font;
        [SerializeField, RequiredValue] private Material _material;
        [Tooltip("Convex screen outline in local units (XY plane, viewed from -Z), set by LocomotiveRigBuilder.")]
        [SerializeField] private Vector2[] _outline = Array.Empty<Vector2>();

        [Header("Zones, meters from the locomotive tail")]
        [Tooltip("Farther than this: green.")]
        [SerializeField, Min(0f)] private float _warnMeters = 400f;
        [Tooltip("Closer than this: red.")]
        [SerializeField, Min(0f)] private float _dangerMeters = 150f;
        [Tooltip("Closer than this: red and blinking (the monster's close-in sprint).")]
        [SerializeField, Min(0f)] private float _criticalMeters = 60f;
        [Tooltip("A zone steps back toward safety only this many meters past its border.")]
        [SerializeField, Min(0f)] private float _hysteresisMeters = 20f;
        [Tooltip("Readout rounding, m.")]
        [SerializeField, Min(1)] private int _stepMeters = 10;
        [Tooltip("A shown number holds at least this long before the next one replaces it (on top of the step), s. " +
                 "The first reading after dashes and the hug's 0 show at once.")]
        [SerializeField, Min(0f)] private float _minHoldSeconds = 6f;

        [Header("Colors (same space as the material inspector)")]
        [FormerlySerializedAs("_runningPhosphor")]
        [SerializeField, ColorUsage(false, true)] private Color _safePhosphor = new(0.4f, 1.9f, 0.55f, 1f);
        [FormerlySerializedAs("_runningGlass")]
        [SerializeField] private Color _safeGlass = new(0.015f, 0.06f, 0.03f, 1f);
        [FormerlySerializedAs("_pausedPhosphor")]
        [SerializeField, ColorUsage(false, true)] private Color _warnPhosphor = new(1.5f, 1.2f, 0.3f, 1f);
        [FormerlySerializedAs("_pausedGlass")]
        [SerializeField] private Color _warnGlass = new(0.05f, 0.042f, 0.015f, 1f);
        [FormerlySerializedAs("_overduePhosphor")]
        [SerializeField, ColorUsage(false, true)] private Color _dangerPhosphor = new(2.6f, 0.28f, 0.18f, 1f);
        [FormerlySerializedAs("_overdueGlass")]
        [SerializeField] private Color _dangerGlass = new(0.09f, 0.012f, 0.01f, 1f);
        [Tooltip("Idle: warn colors at this phosphor level.")]
        [SerializeField, Range(0f, 1f)] private float _idleLevel = 0.25f;

        [Header("Blink")]
        [Tooltip("Critical distance: one on + off cycle, s.")]
        [FormerlySerializedAs("_overdueBlinkPeriod")]
        [SerializeField, Min(0.05f)] private float _criticalBlinkPeriod = 0.8f;
        [Tooltip("Hug: blink period at the start and at the end of the devour timer, s.")]
        [SerializeField] private Vector2 _hugBlinkPeriod = new(0.5f, 0.12f);
        [Tooltip("Share of the cycle the text is lit.")]
        [SerializeField, Range(0.1f, 0.9f)] private float _blinkOnShare = 0.6f;
        [Tooltip("Final chase: one on + off cycle, s.")]
        [SerializeField, Min(0.05f)] private float _chaseBlinkPeriod = 0.7f;
        [Tooltip("Phosphor brightness while blinked off.")]
        [SerializeField, Range(0f, 1f)] private float _blinkOffLevel = 0.12f;

        [Header("Final chase beep (played when the digits light up)")]
        [SerializeField] private AudioClip _beepClip;
        [SerializeField] private AudioMixerGroup _beepMixerGroup;
        [SerializeField, Range(0f, 1f)] private float _beepVolume = 0.6f;
        [SerializeField, Min(0.1f)] private float _beepMaxDistance = 12f;

        private enum Zone { Idle, Safe, Warn, Danger, Critical, Hug }

        private readonly char[] _buffer = { '-', '-', '-', '-', '-' };
        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private IDisposable _monsterSubscription;
        private PersecutorMonster _monster;

        private Texture2D _texture;
        private Color32[] _pixels;
        private int _padY;
        private Mesh _mesh;
        private MeshRenderer _renderer;
        private MaterialPropertyBlock _props;

        private Zone _zone = Zone.Idle;
        private int _lastShownMeters = int.MinValue;
        private Zone _lastLook = (Zone)(-1);
        private float _lastLevel = -1f;
        private AudioSource _beepSource;
        private bool _chaseWasLit;
        private int _heldMeters = -1;    // stepped number on screen; -1: none yet (next reading shows at once)
        private float _heldSince;

        private void Awake()
        {
            BuildFace();
            _beepSource = gameObject.AddComponent<AudioSource>();
            _beepSource.playOnAwake = false;
            _beepSource.spatialBlend = 1f;
            _beepSource.rolloffMode = AudioRolloffMode.Linear;
            _beepSource.minDistance = 1f;
            _beepSource.maxDistance = _beepMaxDistance;
            _beepSource.outputAudioMixerGroup = _beepMixerGroup;
            Render(-1, Zone.Idle, 1f);
        }

        private void Start()
        {
            _monsterSubscription = _registry.Value.Slot<PersecutorMonster>().Bind(monster => { _monster = monster; return () => _monster = null; });
        }

        private void OnDestroy()
        {
            _monsterSubscription?.Dispose();
            if (_texture != null) Destroy(_texture);
            if (_mesh != null) Destroy(_mesh);
        }

        private void Update()
        {
            if (!TryGetRange(out float meters, out PersecutorState state))
            {
                _zone = Zone.Idle;
                _heldMeters = -1;
                Render(-1, Zone.Idle, 1f);
                return;
            }

            if (state is PersecutorState.Hug or PersecutorState.Devour)
            {
                _zone = Zone.Hug;
                _heldMeters = -1; // after a breakaway the first reading shows at once
                float period = Mathf.Lerp(_hugBlinkPeriod.x, _hugBlinkPeriod.y, _monster.GripProgress);
                bool lit = state == PersecutorState.Devour || Lit(period);
                Render(0, Zone.Hug, lit ? 1f : _blinkOffLevel);
                return;
            }

            if (_monster.IsFinalChase)
            {
                _zone = Zone.Critical;
                bool chaseLit = Lit(_chaseBlinkPeriod);
                if (chaseLit && !_chaseWasLit) Beep();
                _chaseWasLit = chaseLit;
                Render(HeldReading(meters), Zone.Critical, chaseLit ? 1f : _blinkOffLevel);
                return;
            }
            _chaseWasLit = false;

            // Digits and color both follow the held number, so the screen never contradicts itself.
            int shown = HeldReading(meters);
            _zone = NextZone(_zone, shown);
            float level = _zone == Zone.Critical && !Lit(_criticalBlinkPeriod) ? _blinkOffLevel : 1f;
            Render(shown, _zone, level);
        }

        /// <summary>Stepped reading that changes at most once per _minHoldSeconds.</summary>
        private int HeldReading(float meters)
        {
            int stepped = Mathf.RoundToInt(meters / _stepMeters) * _stepMeters;
            if (stepped != _heldMeters && (_heldMeters < 0 || Time.time - _heldSince >= _minHoldSeconds))
            {
                _heldMeters = stepped;
                _heldSince = Time.time;
            }
            return _heldMeters;
        }

        /// <summary>The host's reading (PersecutorMonster.RangeReadoutMeters), false when there is nothing to show.</summary>
        private bool TryGetRange(out float meters, out PersecutorState state)
        {
            meters = 0f;
            state = PersecutorState.Lurk;
            if (_monster == null || !_monster.IsSpawned || !_monster.HasPlan) return false;
            state = _monster.State;
            // Dashes until it has fully climbed onto the station roof.
            if (state is PersecutorState.Lurk or PersecutorState.Climb or PersecutorState.Mantle
                or PersecutorState.Frustrated or PersecutorState.Devoured) return false;

            meters = _monster.RangeReadoutMeters;
            return meters >= 0f;
        }

        private Zone NextZone(Zone current, float meters)
        {
            Zone raw = ZoneAt(meters);
            if (raw >= current || current is Zone.Idle or Zone.Hug) return raw;
            // Stepping back toward safety: the border must be cleared by the margin.
            Zone cleared = ZoneAt(meters - _hysteresisMeters);
            return cleared < current ? cleared : current;
        }

        private Zone ZoneAt(float meters) =>
            meters < _criticalMeters ? Zone.Critical
            : meters < _dangerMeters ? Zone.Danger
            : meters < _warnMeters ? Zone.Warn
            : Zone.Safe;

        /// <param name="meters">Below 0: dashes.</param>
        private void Render(int meters, Zone look, float level)
        {
            meters = Mathf.Min(meters, MaxShownMeters);
            if (meters != _lastShownMeters)
            {
                _lastShownMeters = meters;
                DrawText(meters);
            }
            if (look != _lastLook || !Mathf.Approximately(level, _lastLevel))
            {
                _lastLook = look;
                _lastLevel = level;
                ApplyColors(look, level);
            }
        }

        private void DrawText(int meters)
        {
            if (meters < 0)
            {
                for (int i = 0; i < Chars; i++) _buffer[i] = '-';
            }
            else
            {
                for (int i = 3; i >= 0; i--, meters /= 10) _buffer[i] = (char)('0' + meters % 10);
                _buffer[4] = 'M';
            }

            Array.Clear(_pixels, 0, _pixels.Length);
            int width = _texture.width, height = _texture.height;
            int cellW = _font.CellWidth, cellH = _font.CellHeight;
            for (int i = 0; i < Chars; i++)
                for (int y = 0; y < cellH; y++)
                    for (int x = 0; x < cellW; x++)
                        if (_font.Pixel(_buffer[i], x, y))
                            _pixels[(height - 1 - (_padY + y)) * width + PadX + i * cellW + x] = new Color32(255, 0, 0, 255);

            _texture.SetPixels32(_pixels);
            _texture.Apply(false, false);
        }

        private void ApplyColors(Zone look, float level)
        {
            (Color phosphor, Color glass) = look switch
            {
                Zone.Safe => (_safePhosphor, _safeGlass),
                Zone.Warn => (_warnPhosphor, _warnGlass),
                Zone.Danger or Zone.Critical or Zone.Hug => (_dangerPhosphor, _dangerGlass),
                _ => (_warnPhosphor * _idleLevel, _warnGlass),
            };
            _props.SetColor(PhosphorId, phosphor * level);
            _props.SetColor(GlassId, glass);
            _renderer.SetPropertyBlock(_props);
        }

        private void Beep()
        {
            if (_beepClip != null) _beepSource.PlayOneShot(_beepClip, _beepVolume);
        }

        private bool Lit(float period) => Mathf.Repeat(Time.time, period) < period * _blinkOnShare;

        /// <summary>Fan over the outline, UVs from its bounds; the mask's pixel aspect matches the face.</summary>
        private void BuildFace()
        {
            if (_outline.Length < 3)
            {
                Debug.LogError($"[{nameof(PersecutorRangeDisplay)}] {name}: screen outline has {_outline.Length} points; rebuild the locomotive rig.", this);
                _outline = new[] { new Vector2(-1, -1), new Vector2(-1, 1), new Vector2(1, 1), new Vector2(1, -1) };
            }

            Vector2 min = _outline[0], max = _outline[0], center = Vector2.zero;
            float area = 0f;
            for (int i = 0; i < _outline.Length; i++)
            {
                Vector2 p = _outline[i], q = _outline[(i + 1) % _outline.Length];
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
                center += p;
                area += p.x * q.y - q.x * p.y;
            }
            center /= _outline.Length;
            Vector2 size = max - min;

            // Square text pixels: width from the glyphs, height from the face aspect.
            int width = Chars * _font.CellWidth + PadX * 2;
            int height = Mathf.Max(_font.CellHeight + 2, Mathf.RoundToInt(width * size.y / size.x));
            _padY = (height - _font.CellHeight) / 2;
            _texture = new Texture2D(width, height, TextureFormat.R8, false)
            {
                name = "PersecutorRangeDisplay_Text",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            _pixels = new Color32[width * height];

            var vertices = new Vector3[_outline.Length + 1];
            var uvs = new Vector2[vertices.Length];
            vertices[0] = center;
            uvs[0] = (center - min) / size;
            for (int i = 0; i < _outline.Length; i++)
            {
                vertices[i + 1] = _outline[i];
                uvs[i + 1] = (_outline[i] - min) / size;
            }

            // Viewed from -Z, front faces wind clockwise in XY, i.e. negative signed area.
            bool ccw = area > 0f;
            var triangles = new int[_outline.Length * 3];
            for (int i = 0; i < _outline.Length; i++)
            {
                int a = 1 + i, b = 1 + (i + 1) % _outline.Length;
                triangles[i * 3] = 0;
                triangles[i * 3 + 1] = ccw ? b : a;
                triangles[i * 3 + 2] = ccw ? a : b;
            }

            _mesh = new Mesh { name = "PersecutorRangeDisplay_Face", vertices = vertices, uv = uvs, triangles = triangles };
            _mesh.RecalculateNormals();
            _mesh.RecalculateBounds();
            _mesh.UploadMeshData(true);

            var go = new GameObject("PersecutorRangeDisplay_Face") { layer = gameObject.layer };
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = go.AddComponent<MeshRenderer>();
            _renderer.sharedMaterial = _material;
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _props = new MaterialPropertyBlock();
            _props.SetTexture(MainTexId, _texture);
        }
    }
}
