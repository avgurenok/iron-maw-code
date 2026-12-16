using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local look of one fall (StarfallDirector's replicated event), on the server clock so every machine sees the same:
    /// a comet that crosses the whole sky over the track (a bright tapered core and a wide violet halo that lingers as a
    /// fading ribbon after impact; projected past the far plane, drawn after the fog), a flash, a glowing violet crater
    /// that cools down, a smoke thread from it and a fading light column that marks it from far away for a while.
    /// Late joiners start in the right phase. Destroyed by the director when the leg's falls are cleared.
    /// </summary>
    public class StarfallFx : MonoBehaviour
    {
        [SerializeField] private LineRenderer _streak;
        [SerializeField] private LineRenderer _halo;
        [SerializeField] private LineRenderer _column;
        [SerializeField] private MeshFilter _crater;
        [SerializeField] private SmokePuffProfileSO _smokeProfile;

        [Header("Path")]
        [Tooltip("Upward bow of the path at its middle, as a fraction of its length (a slight ballistic arc).")]
        [SerializeField, Range(0f, 0.3f)] private float _arc = 0.07f;
        [SerializeField, Range(4, 48)] private int _points = 28;

        [Header("Core")]
        [Tooltip("Length of the bright core behind the head, as a fraction of the whole path.")]
        [SerializeField, Range(0.05f, 1f)] private float _coreSpan = 0.42f;
        [SerializeField] private Gradient _coreColor = DefaultCore();
        [Tooltip("Head width in 270p pixels at 250 m and farther; grows up to x2.5 when it passes closer.")]
        [SerializeField, Min(1f)] private float _corePixels = 9f;
        [SerializeField, Min(0.1f)] private float _coreFadeSeconds = 2.5f;

        [Header("Halo (lingers as a ribbon across the sky)")]
        [SerializeField, Range(0.05f, 1f)] private float _haloSpan = 1f;
        [SerializeField] private Gradient _haloColor = DefaultHalo();
        [SerializeField, Min(1f)] private float _haloWidthRatio = 2.8f;
        [SerializeField, Min(0.1f)] private float _haloLingerSeconds = 9f;

        [Header("Column (marks the landing from afar)")]
        [SerializeField, Min(1f)] private float _columnHeight = 110f;
        [SerializeField, Min(0.05f)] private float _columnWidth = 5f;
        [SerializeField] private Color _columnColor = new(0.75f, 0.45f, 1f, 1f);
        [SerializeField] private Color _flashColor = new(0.92f, 0.85f, 1f, 1f);
        [SerializeField, Min(1f)] private float _columnSeconds = 50f;
        [SerializeField, Min(0.1f)] private float _flashSeconds = 0.6f;
        [SerializeField, Min(1f)] private float _columnMinPixels = 8f;

        [Header("Screen flash (only under the open sky)")]
        [SerializeField] private Color _screenFlashColor = new(0.78f, 0.6f, 1f, 1f);
        [SerializeField, Range(0f, 1f)] private float _screenFlashPeak = 0.4f;
        [SerializeField, Min(0.05f)] private float _screenFlashSeconds = 0.9f;
        [Tooltip("Full strength nearer than x m, x0.35 at y m and beyond.")]
        [SerializeField] private Vector2 _screenFlashRange = new(150f, 600f);
        [Tooltip("A roof is looked for this far above the eye.")]
        [SerializeField, Min(1f)] private float _roofProbe = 25f;
        [Tooltip("Ring of extra roof rays this far around the eye: all must hit a flat underside.")]
        [SerializeField, Min(0.1f)] private float _roofRadius = 1.6f;
        [Tooltip("Max height spread of the roof hits, m (a ceiling, not a tangle of branches).")]
        [SerializeField, Min(0.05f)] private float _roofFlatness = 1.2f;
        [Tooltip("Indoors: the crater must be on screen and at least this close to the view center (dot).")]
        [SerializeField, Range(0f, 1f)] private float _indoorMinFacing = 0.6f;
        [Tooltip("Indoors: walls are looked for this far toward the crater (nearby walls only; far terrain never blocks).")]
        [SerializeField, Min(1f)] private float _wallProbe = 30f;
        [SerializeField, Range(0f, 1f)] private float _indoorStrength = 0.7f;

        [Header("Crater and smoke")]
        [SerializeField, Min(0.3f)] private float _craterRadius = 2.6f;
        [Tooltip("The fused center glows violet at impact and cools to a dark bruise over this long.")]
        [SerializeField, Min(0.1f)] private float _craterGlowSeconds = 45f;
        [SerializeField] private Color _craterHot = new(0.75f, 0.4f, 1f, 1f);
        [SerializeField] private Color _craterCold = new(0.09f, 0.04f, 0.16f, 1f);
        [SerializeField, Min(0f)] private float _smokeSeconds = 90f;
        [SerializeField, Min(0f)] private float _smokeRate = 14f;

        private const int CraterSegments = 18;

        private StarfallEvent _event;
        private bool _playing;
        private bool _flashed;
        private SmokePuffSystem _smoke;
        private float _smokeAccumulator;
        private Mesh _craterMesh;
        private Color[] _craterColors;
        private float _craterGlowShown = -1f;
        private Vector3[] _corePoints;
        private Vector3[] _haloPoints;
        private readonly Vector3[] _columnPoints = new Vector3[2];
        private Gradient _coreFaded, _haloFaded;
        private GradientColorKey[] _keyBuffer;

        // _event is the networked one (shared frame, matched by StarfallDirector); _world is this machine's frame.
        private StarfallEvent _world;

        public StarfallEvent Event => _event;

        private void Awake() => WorldOrigin.Subscribe(this, delta =>
        {
            _world.From += delta;
            _world.To += delta;
        });

        /// <param name="e">Event in the shared (unshifted) frame, as it travels in StarfallDirector's list.</param>
        public void Play(StarfallEvent e)
        {
            _event = e;
            _world = e;
            _world.From = WorldOrigin.FromShared(e.From);
            _world.To = WorldOrigin.FromShared(e.To);
            _playing = true;
            transform.position = _world.To;
            _corePoints = new Vector3[_points];
            _haloPoints = new Vector3[_points];
            _coreFaded = new Gradient();
            _haloFaded = new Gradient();
            BuildCrater();
            if (_crater != null) _crater.gameObject.SetActive(false);
            // Thin tail, fat head; the halo swells just behind the head and stays wide down the ribbon.
            InitLine(_streak, new AnimationCurve(new Keyframe(0f, 0.04f), new Keyframe(0.7f, 0.45f), new Keyframe(1f, 1f)));
            InitLine(_halo, new AnimationCurve(new Keyframe(0f, 0.35f), new Keyframe(0.85f, 1f), new Keyframe(1f, 0.7f)));
            if (_column != null)
            {
                _column.useWorldSpace = true;
                _column.positionCount = 2;
                _column.enabled = false;
            }
            Tick();
        }

        private void InitLine(LineRenderer line, AnimationCurve width)
        {
            if (line == null) return;
            line.useWorldSpace = true;
            line.positionCount = _points;
            line.numCornerVertices = 2; // the projected chords bend: without corners the joints leave dark seams
            line.widthCurve = width;
            line.enabled = false;
        }

        private void Update()
        {
            if (_playing) Tick();
        }

        private void OnDestroy()
        {
            _smoke?.Dispose();
            if (_craterMesh != null) Destroy(_craterMesh);
        }

        private void Tick()
        {
            NetworkManager network = NetworkManager.Singleton;
            double now = network != null && network.IsListening ? GameClock.ServerNow(network) : _event.Start;
            float t = (float)(now - _event.Start);
            float fall = Mathf.Max(0.05f, _event.Duration);
            float after = t - fall;

            UpdateComet(t, fall, after);
            UpdateColumn(after);

            bool landed = after >= 0f;
            if (landed && !_flashed)
            {
                _flashed = true;
                if (after < 0.5f) ScreenFlash(); // late joiners and long frames past the impact: no flash
            }
            if (_crater != null && _crater.gameObject.activeSelf != landed) _crater.gameObject.SetActive(landed);
            if (landed) UpdateCraterGlow(after);
            if (landed && after < _smokeSeconds) EmitSmoke(after);
        }

        /// <summary>Head position along the path, 0..1 in flight; keeps growing past 1 after impact (the tail drains).</summary>
        private static float HeadAt(float k) => k <= 1f ? k * (0.75f + 0.25f * k) : 1f + 1.25f * (k - 1f);

        private Vector3 PathPoint(float u)
        {
            Vector3 from = _world.From, to = _world.To;
            return Vector3.Lerp(from, to, u) + Vector3.up * (4f * u * (1f - u) * _arc * Vector3.Distance(from, to));
        }

        private void UpdateComet(float t, float fall, float after)
        {
            float head = HeadAt(t / fall);
            float headU = Mathf.Min(1f, head);
            Vector3 headWorld = PathPoint(headU);
            Camera cam = Camera.main;
            float distance = cam != null ? Vector3.Distance(cam.transform.position, headWorld) : 250f;
            float pixels = _corePixels * Mathf.Clamp(250f / Mathf.Max(1f, distance), 1f, 2.5f);

            // Core: a bright tapered streak behind the head; after impact it runs into the ground and fades.
            float coreFade = after > 0f ? Mathf.Clamp01(1f - after / _coreFadeSeconds) : 1f;
            bool coreOn = _streak != null && t >= 0f && coreFade > 0f && Mathf.Clamp01(head - _coreSpan) < 1f;
            if (_streak != null) _streak.enabled = coreOn;
            if (coreOn)
            {
                float mpp = FillLine(_streak, _corePoints, Mathf.Clamp01(head - _coreSpan), headU);
                _streak.widthMultiplier = pixels * Mathf.Max(0.3f, coreFade) * mpp;
                _streak.colorGradient = Faded(_coreColor, _coreFaded, coreFade);
            }

            // Halo: wide and dim, it stays where the comet went and dissolves slowly, swelling a little.
            float x = after > 0f ? Mathf.Clamp01(after / _haloLingerSeconds) : 0f;
            float haloFade = 1f - x * x; // holds most of its glow, then goes
            bool haloOn = _halo != null && t >= 0f && haloFade > 0.01f;
            if (_halo != null) _halo.enabled = haloOn;
            if (haloOn)
            {
                float tailU = Mathf.Clamp01(Mathf.Min(head, 1f) - _haloSpan);
                float mpp = FillLine(_halo, _haloPoints, tailU, headU);
                float swell = 1f + (after > 0f ? 0.6f * (1f - haloFade) : 0f);
                _halo.widthMultiplier = pixels * _haloWidthRatio * swell * mpp;
                _halo.colorGradient = Faded(_haloColor, _haloFaded, haloFade);
            }
        }

        /// <summary>Lays the line along the path from <paramref name="tailU"/> to <paramref name="headU"/>, projected
        /// onto the camera sphere; returns meters per 270p pixel at the projected head.</summary>
        private float FillLine(LineRenderer line, Vector3[] buffer, float tailU, float headU)
        {
            int n = buffer.Length;
            for (int i = 0; i < n; i++)
                buffer[i] = Project(PathPoint(Mathf.Lerp(tailU, headU, i / (float)(n - 1))), out _);
            line.positionCount = n;
            line.SetPositions(buffer);
            return MetersPerPixel(buffer[n - 1]);
        }

        private void UpdateColumn(float after)
        {
            if (_column == null) return;
            bool visible = after >= 0f && after < _columnSeconds;
            _column.enabled = visible;
            if (!visible) return;
            // A pale flash on impact, then the violet column dims out.
            float flash = 1f - Mathf.Clamp01(after / _flashSeconds);
            float life = 1f - Mathf.Clamp01(after / _columnSeconds);
            Color bottom = Color.Lerp(_columnColor * Mathf.Lerp(0.35f, 1f, life * life), _flashColor, flash);
            bottom.a = 1f;
            var top = new Color(0f, 0f, 0f, 1f); // additive: black = the column fades out upward
            _columnPoints[0] = Project(_world.To, out float scale);
            _columnPoints[1] = Project(_world.To + Vector3.up * _columnHeight * Mathf.Lerp(0.6f, 1f, life), out _);
            _column.SetPositions(_columnPoints);
            _column.startColor = bottom;
            _column.endColor = top;
            _column.widthMultiplier = Mathf.Max(_columnWidth * scale * (1f + 2.5f * flash), _columnMinPixels * MetersPerPixel(_columnPoints[0]));
        }

        /// <summary>
        /// A violet pulse of the local screen at impact, weaker far away and looking away. Under the open sky the whole
        /// sky lights up, so it always plays. Under a roof (the train's or a building's shelter boxes, or a big flat
        /// roof overhead) it plays only when the eye looks toward the crater through an opening (window, door).
        /// </summary>
        private void ScreenFlash()
        {
            Camera cam = Camera.main;
            if (cam == null) return;
            Vector3 eye = cam.transform.position;
            Vector3 toImpact = _world.To + Vector3.up * 3f - eye; // the fireball, a little above the snow
            float distance = toImpact.magnitude;
            Vector3 dir = toImpact / Mathf.Max(0.01f, distance);
            float facing = Vector3.Dot(cam.transform.forward, dir);
            float strength = Mathf.Lerp(1f, 0.35f, Mathf.InverseLerp(_screenFlashRange.x, _screenFlashRange.y, distance));

            if (SunShelter.Covers(eye) || UnderBigRoof(eye))
            {
                // Indoors: only a direct look through an opening; the rest of the room stays dark.
                Vector3 view = cam.WorldToViewportPoint(eye + dir);
                bool inView = view.z > 0f && view.x > -0.05f && view.x < 1.05f && view.y > -0.05f && view.y < 1.05f;
                if (!inView || facing < _indoorMinFacing || !SeesFlashFrom(eye)) return;
                strength *= _indoorStrength * Mathf.InverseLerp(_indoorMinFacing, 1f, facing);
            }
            else
            {
                strength *= Mathf.Lerp(0.6f, 1f, (facing + 1f) * 0.5f);
            }
            if (strength > 0.01f) ScreenDimPulse.Play(_screenFlashColor, _screenFlashPeak * strength, _screenFlashSeconds);
        }

        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
        private static readonly float[] FlashHeights = { 3f, 25f, 70f };

        /// <summary>A clear look (nearby walls only) at the fireball or the lit sky above it: a rock outside the door
        /// may hide the crater, not the flash over it.</summary>
        private bool SeesFlashFrom(Vector3 eye)
        {
            foreach (float h in FlashHeights)
            {
                Vector3 to = _world.To + Vector3.up * h - eye;
                float d = to.magnitude;
                if (!Physics.Raycast(eye, to / Mathf.Max(0.01f, d), Mathf.Min(d, _wallProbe), Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore))
                    return true;
            }
            return false;
        }

        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
        private static readonly Vector3[] RoofOffsets =
        {
            Vector3.zero,
            new(1f, 0f, 0f), new(-1f, 0f, 0f), new(0f, 0f, 1f), new(0f, 0f, -1f),
            new(0.7f, 0f, 0.7f), new(-0.7f, 0f, 0.7f), new(0.7f, 0f, -0.7f), new(-0.7f, 0f, -0.7f),
        };

        /// <summary>
        /// A real roof, not a tree: rays straight up from the eye and a ring around it all hit a near-horizontal
        /// underside at about the same height. Branches and trunks miss some rays or hit at random heights/angles.
        /// </summary>
        private bool UnderBigRoof(Vector3 eye)
        {
            float minY = float.MaxValue, maxY = float.MinValue;
            foreach (Vector3 offset in RoofOffsets)
            {
                if (!Physics.Raycast(eye + offset * _roofRadius, Vector3.up, out RaycastHit hit, _roofProbe,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    return false;
                if (hit.normal.y > -0.85f) return false; // not a flat underside
                minY = Mathf.Min(minY, hit.point.y);
                maxY = Mathf.Max(maxY, hit.point.y);
            }
            return maxY - minY <= _roofFlatness;
        }

        private void EmitSmoke(float after)
        {
            if (_smokeProfile == null) return;
            _smoke ??= new SmokePuffSystem(_smokeProfile, "Starfall crater");
            float rate = _smokeRate * (1f - after / Mathf.Max(1f, _smokeSeconds));
            _smokeAccumulator += rate * Time.deltaTime;
            while (_smokeAccumulator >= 1f)
            {
                _smokeAccumulator -= 1f;
                Vector2 r = Random.insideUnitCircle * _craterRadius * 0.4f;
                _smoke.Stream(_world.To + new Vector3(r.x, 0.2f, r.y));
            }
        }

        /// <summary>A flat disc: fused glowing center, a violet glassy ring, a pale lavender thrown-out rim fading into the
        /// snow (vertex colors; the center and ring are recolored as the crater cools).</summary>
        private void BuildCrater()
        {
            if (_crater == null || _craterMesh != null) return;
            const int segments = CraterSegments;
            var verts = new Vector3[1 + segments * 3];
            _craterColors = new Color[verts.Length];
            var rng = new System.Random((int)_event.Seed);
            verts[0] = new Vector3(0f, 0.03f, 0f);
            for (int i = 0; i < segments; i++)
            {
                float a = i * Mathf.PI * 2f / segments;
                var d = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                float jag = 0.85f + 0.3f * (float)rng.NextDouble();
                verts[1 + i] = d * _craterRadius * 0.55f * jag + Vector3.up * 0.03f;
                verts[1 + segments + i] = d * _craterRadius * 0.85f * jag + Vector3.up * 0.03f;
                _craterColors[1 + segments + i] = new Color(0.5f, 0.42f, 0.7f, 0.9f);
                verts[1 + 2 * segments + i] = d * _craterRadius * (1.25f + 0.25f * (float)rng.NextDouble()) + Vector3.up * 0.03f;
                _craterColors[1 + 2 * segments + i] = new Color(0.72f, 0.68f, 0.9f, 0f);
            }
            var tris = new System.Collections.Generic.List<int>();
            for (int i = 0; i < segments; i++)
            {
                int n = (i + 1) % segments;
                tris.AddRange(new[] { 0, 1 + n, 1 + i });
                for (int ring = 0; ring < 2; ring++)
                {
                    int a0 = 1 + ring * segments + i, a1 = 1 + ring * segments + n;
                    int b0 = a0 + segments, b1 = a1 + segments;
                    tris.AddRange(new[] { a0, a1, b1, a0, b1, b0 });
                }
            }
            _craterMesh = new Mesh { name = "StarfallCrater" };
            _craterMesh.SetVertices(verts);
            ApplyCraterGlow(1f);
            _craterMesh.SetTriangles(tris, 0);
            _craterMesh.RecalculateBounds();
            _crater.sharedMesh = _craterMesh;
            _crater.transform.SetPositionAndRotation(_world.To, Quaternion.identity);
        }

        private void UpdateCraterGlow(float after)
        {
            if (_craterMesh == null) return;
            float glow = 1f - Mathf.Clamp01(after / _craterGlowSeconds);
            glow *= glow;
            // Quantized: the vertex colors are re-uploaded only when the step changes (PSX bands anyway).
            float step = Mathf.Round(glow * 32f) / 32f;
            if (Mathf.Approximately(step, _craterGlowShown)) return;
            ApplyCraterGlow(step);
        }

        private void ApplyCraterGlow(float glow)
        {
            _craterGlowShown = glow;
            _craterColors[0] = Color.Lerp(_craterCold, Color.Lerp(_craterHot, Color.white, 0.35f), glow);
            Color ring = Color.Lerp(_craterCold * 1.6f, _craterHot, glow * 0.85f);
            ring.a = 1f;
            for (int i = 0; i < CraterSegments; i++) _craterColors[1 + i] = ring;
            _craterColors[0].a = 1f;
            _craterMesh.SetColors(_craterColors);
        }

        /// <summary>
        /// Pulls a point farther than <see cref="ProjectRadius"/> from the game camera onto that sphere (direction and
        /// angular size kept, <paramref name="scale"/> = how much nearer). The falls land beyond the far plane; a
        /// renderer with points out there would be culled before its shader ever ran.
        /// </summary>
        private static Vector3 Project(Vector3 point, out float scale)
        {
            scale = 1f;
            Camera cam = Camera.main;
            if (cam == null) return point;
            Vector3 v = point - cam.transform.position;
            float d = v.magnitude;
            if (d <= ProjectRadius) return point;
            scale = ProjectRadius / d;
            return cam.transform.position + v * scale;
        }

        private const float ProjectRadius = 100f;

        /// <summary>World size of one 270p pixel at <paramref name="point"/> for the game camera (0 without one).</summary>
        private static float MetersPerPixel(Vector3 point)
        {
            Camera cam = Camera.main;
            if (cam == null) return 0f;
            float d = Vector3.Distance(cam.transform.position, point);
            return 2f * d * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / RetroGrid.Height;
        }

        private Gradient Faded(Gradient source, Gradient target, float fade)
        {
            if (fade >= 1f) return source;
            GradientColorKey[] keys = source.colorKeys;
            for (int i = 0; i < keys.Length; i++) keys[i].color *= fade;
            target.SetKeys(keys, source.alphaKeys);
            return target;
        }

        private static Gradient DefaultCore()
        {
            var g = new Gradient();
            g.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(0.08f, 0.03f, 0.28f), 0f),
                    new GradientColorKey(new Color(0.38f, 0.12f, 0.9f), 0.4f),
                    new GradientColorKey(new Color(0.85f, 0.4f, 1f), 0.78f),
                    new GradientColorKey(new Color(0.9f, 0.85f, 1f), 0.94f),
                    new GradientColorKey(Color.white, 1f),
                },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            return g;
        }

        private static Gradient DefaultHalo()
        {
            var g = new Gradient();
            g.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(0.06f, 0.02f, 0.2f), 0f),
                    new GradientColorKey(new Color(0.22f, 0.08f, 0.5f), 0.45f),
                    new GradientColorKey(new Color(0.45f, 0.16f, 0.75f), 0.85f),
                    new GradientColorKey(new Color(0.6f, 0.35f, 0.9f), 1f),
                },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            return g;
        }

#if UNITY_EDITOR
        public void EditorSetup(LineRenderer streak, LineRenderer halo, LineRenderer column, MeshFilter crater, SmokePuffProfileSO smoke)
        {
            _streak = streak;
            _halo = halo;
            _column = column;
            _crater = crater;
            _smokeProfile = smoke;
        }
#endif
    }
}
