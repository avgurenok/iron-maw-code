using System;
using Avgurenok.API;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>Tuning of the local health heart (canvas pixels on the 270p RetroGrid reference).</summary>
    [Serializable]
    public class HealthHudStyle
    {
        public Vector2 Anchor = new(0f, 0f);
        [Tooltip("Bottom-left corner of the heart sprite.")]
        public Vector2 Offset = new(40f, 5f);
        [Tooltip("Lost health: the bright red drains away top-down into this.")]
        public Color DrainedColor = new(0.33f, 0.03f, 0.06f, 1f);
        public Color NumberColor = new(0.92f, 0.87f, 0.7f, 1f); // tints the off-white digit inks to the HUD muted yellow (loadout slots, stamina ring)
        [Tooltip("Heartbeat at full health; rises linearly to BeatBpmEmpty as health drops.")]
        [Min(1f)] public float BeatBpmFull = 60f;
        [Min(1f)] public float BeatBpmEmpty = 130f;
        [Tooltip("Seconds of each beat (lub, dub): the heart grows 1 px, then 2 px on every side, then back down the same steps.")]
        public Vector2 BeatHoldSeconds = new(0.14f, 0.1f);
        [Tooltip("Dub starts this far into the cycle (0-1).")]
        [Range(0f, 1f)] public float DubPhase = 0.22f;
        [Min(0f)] public float ShakePixels = 3f;
        [Min(0.05f)] public float ShakeSeconds = 0.6f;
        [Min(1f)] public float ShakeHz = 30f;
        [Tooltip("The HP number drifts 0, +1, 0, -1 px; seconds per step.")]
        [Min(0.05f)] public float NumberBobStepSeconds = 0.75f;
        [Tooltip("Blood pixels per hit; scaled up for heavy hits.")]
        [Min(0)] public int ParticlesPerHit = 10;
        [Min(0.05f)] public float ParticleSeconds = 0.7f;
        [Tooltip("Initial speed range, canvas px/s.")]
        public Vector2 ParticleSpeed = new(40f, 110f);
        [Tooltip("Canvas px/s^2.")]
        public float ParticleGravity = 260f;
        [Tooltip("Seconds for the frost crust to cover the heart at zero warmth / to melt once warm again.")]
        [Min(0.05f)] public float FrostCoverSeconds = 1.2f;
        [Min(0.05f)] public float FrostThawSeconds = 2.5f;
        [Tooltip("Coverage steps: the crust grows pixel by pixel, not by alpha.")]
        [Min(2)] public int FrostSteps = 14;
    }

    /// <summary>
    /// Pixel heart with the HP number. Lost health drains the bright red away from the top, leaving dark blood.
    /// A hit shakes the heart (decaying) and spits blood pixels across the screen. At zero warmth a pale-blue frost crust
    /// grows over it from the outline inward (stays on a heart that froze to death, melts when warm, gone on revive).
    /// On the HUD canvas (1 unit = 1 px of the 270p frame),
    /// integer positions only, so it stays on the grid. Built by PlayerController for the local owner.
    /// </summary>
    public class HealthIndicator : MonoBehaviour
    {
        // Downsampled from the art director's 165x145 pixel map (tone = nearest mean, no baked dither: the screen dither pass textures the HUD; seams kept where
        // dark pixels reach 20%, vessel openings where the source rim color reaches 25%, tips hand-darkened):
        // k opening, # rim, x seam, d/m dark, r mid, R flesh, + glint. A dark O ring is added at runtime.
        private static readonly string[] HeartGlyph =
        {
            ".........kkk..................",
            "........kkkk..................",
            ".......kRrk...kkk.............",
            "...k##.kxxk...#kk#............",
            "...kkrkkxxk..kRRrdk...........",
            "...k#rxkddkkkRrmxdk...........",
            ".....kmddmxxrrrRxrk...........",
            ".....kdmmmmrrrrmmk............",
            "..kkkxdmmmxrrrRxk.............",
            ".krrrrdmmmxrrrrxxk............",
            "krdkkrxmmmxrrrRrdmkkkk........",
            "krkkkrxmmmxrrrRrmmmrRR##......",
            "krkkkrxxmmdxrrrRmmrRRrRR#.....",
            "k#mrrrmdmmmxxrrRRmrRRmRRRk....",
            "..kdmmmxxmmrrrmrRRRRRmRRR#....",
            "...kxrrxxmmmmrmrRRRRRrR++R#...",
            "....kmrrdmmmmmmRRRRRRmRR+Rrk..",
            ".....kmmrxmmmmmRRRRRRrRRRRR#..",
            ".....krrrrxmmmmRRRRRRRmRRRRRk.",
            ".....krrrrxxdmrRRRRRRRrrrRRRrk",
            ".....kRrrrxmmdrRRRRRRRRrrRRRRk",
            ".....krrrrmrrmrrRRRRRRRrRRRRRk",
            "......kRrmxrrrmmrrrrrRRRRRRRRk",
            "......kxmxxxmrrrRRrrrRRRRRRR#.",
            ".......k#xxxxmrrRrRrRRRRRRRrk.",
            ".........#xxxxmrrRrRRRRRRRr#..",
            ".........kkkxmdmrrrRRRRRR##...",
            "............kkmmrrrrRRrkk.....",
            "..............kkkkkkkkk.......",
        };

        // 3x5 digits, top row first.
        private static readonly string[] DigitGlyphs =
        {
            "####.##.##.####", ".#.##..#..#.###", "###..#####..###", "###..####..####", "#.##.####..#..#",
            "####..###..####", "####..####.####", "###..#..#..#..#", "####.#####.####", "####.####..####",
        };

        // Reference palette, brightened and contrast-stretched so the heart reads on the dark 270p frame.
        private static readonly Color32 VesselOpening = new(10, 1, 4, 255);
        private static readonly Color32 HeartRim = new(27, 4, 13, 255);
        private static readonly Color32 FleshSeam = new(48, 8, 12, 255);
        private static readonly Color32 FleshDeep = new(82, 14, 16, 255);
        private static readonly Color32 FleshDark = new(110, 22, 24, 255);
        private static readonly Color32 Vessel = new(152, 34, 37, 255);
        private static readonly Color32 Flesh = new(214, 52, 48, 255);
        private static readonly Color32 FleshGlint = new(214, 96, 84, 255);
        private static readonly Color32 DigitInk = new(214, 204, 186, 255);
        private static readonly Color32 DigitDim = new(180, 168, 150, 255);
        private static readonly Color32 DigitWorn = new(126, 112, 102, 255);
        private static readonly int[] NumberBob = { 0, 1, 0, -1 };
        private static readonly Color32 DigitShadow = new(30, 4, 8, 225); // ragged 1 px outline around the digits
        private static readonly Color32 DigitShadowThin = new(30, 4, 8, 130);
        private static readonly Color32 Outline = new(12, 2, 4, 255);
        private static readonly Color32 IceEdge = new(74, 122, 176, 255);
        private static readonly Color32 IceCrust = new(128, 168, 200, 255);
        private static readonly Color32 IceGlint = new(190, 208, 220, 255);
        private static readonly Vector2 NumberCenter = new(17.5f, 12f); // heart center, sprite pixels from bottom-left

        private static readonly Color FrozenNumberColor = new(0.1f, 0.17f, 0.34f, 1f); // dark ink reads on the pale crust

        private string[] _glyph; // runtime heart, top row first: HeartGlyph plus an O outer ring

        private PlayerHealth _health;
        private HealthHudStyle _style;
        private RectTransform _heartRoot;
        private Image _drained;
        private Image _healthy;
        private float _beatPhase;
        private int _beatGrow;
        private Image _number;
        private Vector2 _numberBase;
        private int _numberBob;
        private Texture2D _numberTexture;
        private int _shownHealth = -1;
        private int _interiorBottom;
        private int _interiorRows;
        private float _shakeLeft;
        private float _shakeStrength;
        private float _nextShakeStep;
        private Particle[] _particles;
        private Vector2 _heartCenter;
        private PlayerWarmth _warmth;
        private Image _frost;
        private Texture2D _frostTexture;
        private Color32[] _frostColors;
        private float[] _frostOrder;
        private Color32[] _frostPixels;
        private float _frostLevel;
        private int _frostShownStep = -1;

        private struct Particle
        {
            public Image Image;
            public Vector2 Position;
            public Vector2 Velocity;
            public float Life;
        }

        public static HealthIndicator Create(Camera camera, PlayerHealth health, HealthHudStyle style)
        {
            GameObject root = HudCanvas.CreateLayer(camera, nameof(HealthIndicator), HudOrder.Gauges).gameObject;
            var indicator = root.AddComponent<HealthIndicator>();
            indicator.Build(health, style);
            return indicator;
        }

        private void Build(PlayerHealth health, HealthHudStyle style)
        {
            _health = health;
            _style = style;

            _glyph = BuildGlyph();
            int w = _glyph[0].Length, h = _glyph.Length;
            var heartGo = new GameObject("Heart", typeof(RectTransform));
            heartGo.layer = gameObject.layer;
            heartGo.transform.SetParent(transform, false);
            _heartRoot = (RectTransform)heartGo.transform;
            _heartRoot.anchorMin = _heartRoot.anchorMax = style.Anchor;
            _heartRoot.pivot = Vector2.zero;
            _heartRoot.anchoredPosition = style.Offset;
            _heartRoot.sizeDelta = new Vector2(w, h);
            _heartCenter = style.Offset + NumberCenter;

            _drained = CreateImage(_heartRoot, "Drained", BuildHeartSprite(drained: true), Vector2.zero);
            _healthy = CreateImage(_heartRoot, "Healthy", BuildHeartSprite(drained: false), Vector2.zero);
            _healthy.type = Image.Type.Filled;
            _healthy.fillMethod = Image.FillMethod.Vertical;
            _healthy.fillOrigin = (int)Image.OriginVertical.Bottom;
            PlayerComponentsContainer player = PlayerComponentsContainer.Of(health);
            _warmth = player != null ? player.Warmth : null;
            BuildFrost();
            _health.OnRevived += HandleRevived;

            // Flesh rows, in sprite pixels from the bottom: the fill is quantized to them.
            int top = -1, bottom = h;
            for (int row = 0; row < h; row++)
                if (_glyph[row].Trim('.', '#', 'O', 'k').Length > 0) { top = Mathf.Max(top, h - 1 - row); bottom = Mathf.Min(bottom, h - 1 - row); }
            _interiorBottom = bottom;
            _interiorRows = top - bottom + 1;

            _numberTexture = NewTexture(1, 1);
            _number = CreateImage(_heartRoot, "Number", null, Vector2.zero);
            _number.color = style.NumberColor;

            _particles = new Particle[Mathf.Max(1, style.ParticlesPerHit * 2)];
            var pixel = Sprite.Create(NewTexture(1, 1, Color.white), new Rect(0, 0, 1, 1), Vector2.zero, 100f);
            for (int i = 0; i < _particles.Length; i++)
            {
                Image image = CreateImage((RectTransform)transform, "Blood", pixel, style.Anchor);
                image.enabled = false;
                _particles[i].Image = image;
            }
        }

        private void OnDestroy()
        {
            if (_numberTexture != null) Destroy(_numberTexture);
            if (_frostTexture != null) Destroy(_frostTexture);
            if (_health != null) _health.OnRevived -= HandleRevived;
        }

        private void HandleRevived(PlayerHealth _)
        {
            _frostLevel = 0f;
            ApplyFrost();
        }

        private void Update()
        {
            if (_health == null || !_health.IsSpawned) return;

            int max = Mathf.Max(1, _health.MaxHealth);
            int hp = Mathf.Clamp(_health.Health, 0, max);
            if (hp != _shownHealth)
            {
                if (_shownHealth >= 0 && hp < _shownHealth) OnHit((_shownHealth - hp) / (float)max);
                _shownHealth = hp;
                int rows = hp <= 0 ? 0 : _interiorBottom + Mathf.CeilToInt(hp / (float)max * _interiorRows);
                _healthy.fillAmount = rows / (float)_glyph.Length;
                RebuildNumber(hp);
            }

            UpdateFrost();
            UpdateBeat(hp / (float)max);
            UpdateNumberBob();
            UpdateShake();
            UpdateParticles();
        }

        /// <summary>
        /// Lub-dub: the heart sprites (not the number) grow 1 px, then 2 px on every side and back, so the beat
        /// stays on the pixel grid. Rate rises linearly as health drops; a dead heart stops.
        /// </summary>
        private void UpdateBeat(float health01)
        {
            int grow = 0;
            if (health01 > 0f)
            {
                float bpm = Mathf.Lerp(_style.BeatBpmEmpty, _style.BeatBpmFull, health01);
                bpm = Mathf.Lerp(bpm, Mathf.Max(bpm, _style.BeatBpmEmpty * 1.3f), ThreatHeartbeat.Intensity); // monster threat: racing heart
                float period = 60f / bpm;
                _beatPhase = Mathf.Repeat(_beatPhase + Time.unscaledDeltaTime / period, 1f);
                float t = _beatPhase * period;
                float dubStart = _style.DubPhase * period;
                grow = Mathf.Max(BeatStep(t / _style.BeatHoldSeconds.x), BeatStep((t - dubStart) / _style.BeatHoldSeconds.y));
            }
            if (grow == _beatGrow) return;
            _beatGrow = grow;
            var size = new Vector2(_glyph[0].Length + grow * 2, _glyph.Length + grow * 2);
            var offset = new Vector2(-grow, -grow);
            _drained.rectTransform.sizeDelta = _healthy.rectTransform.sizeDelta = _frost.rectTransform.sizeDelta = size;
            _drained.rectTransform.anchoredPosition = _healthy.rectTransform.anchoredPosition = _frost.rectTransform.anchoredPosition = offset;
        }

        /// <summary>Beat window 0-1 -> growth in px: 1, 2, 2, 1 by quarters (swell up and back down in whole pixels).</summary>
        private static int BeatStep(float t) => t < 0f || t >= 1f ? 0 : t < 0.25f || t >= 0.75f ? 1 : 2;

        /// <summary>Frozen while warmth is 0, and for good on a heart that froze to death; any other state thaws.</summary>
        private void UpdateFrost()
        {
            bool frozen = _health.IsDead
                ? _health.DeathCause == PlayerDeathCause.HeatLoss
                : _warmth != null && _warmth.IsSpawned && _warmth.IsFreezing;
            float target = frozen ? 1f : 0f;
            float seconds = frozen ? _style.FrostCoverSeconds : _style.FrostThawSeconds;
            _frostLevel = Mathf.MoveTowards(_frostLevel, target, Time.unscaledDeltaTime / seconds);
            ApplyFrost();
            _number.color = _frostLevel > 0.5f ? FrozenNumberColor : _style.NumberColor;
        }

        private void ApplyFrost()
        {
            int step = Mathf.CeilToInt(_frostLevel * _style.FrostSteps);
            if (step == _frostShownStep) return;
            _frostShownStep = step;
            float cutoff = step / (float)_style.FrostSteps;
            for (int i = 0; i < _frostPixels.Length; i++)
                _frostPixels[i] = _frostOrder[i] < cutoff ? _frostColors[i] : default;
            _frostTexture.SetPixels32(_frostPixels);
            _frostTexture.Apply(false);
            _frost.enabled = step > 0;
        }

        /// <summary>
        /// Per pixel: crust color and the coverage at which it appears. Outline first, then inward by distance with
        /// noise; a few flesh pixels never freeze so the red glints through the crust.
        /// </summary>
        private void BuildFrost()
        {
            int w = _glyph[0].Length, h = _glyph.Length;
            _frostColors = new Color32[w * h];
            _frostOrder = new float[w * h];
            _frostPixels = new Color32[w * h];

            // BFS distance from the outline into the flesh (texture rows are bottom-up, glyph rows top-down).
            var dist = new int[w * h];
            var queue = new System.Collections.Generic.Queue<int>();
            for (int i = 0; i < dist.Length; i++)
            {
                char c = _glyph[h - 1 - i / w][i % w];
                bool rim = c == '#' || c == 'O';
                dist[i] = rim ? 0 : -1;
                if (rim) queue.Enqueue(i);
            }
            int maxDist = 1;
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                int x = i % w, y = i / w;
                for (int k = 0; k < 4; k++)
                {
                    int nx = x + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = y + (k == 2 ? 1 : k == 3 ? -1 : 0);
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    int n = ny * w + nx;
                    if (dist[n] >= 0 || _glyph[h - 1 - ny][nx] == '.') continue;
                    dist[n] = dist[i] + 1;
                    maxDist = Mathf.Max(maxDist, dist[n]);
                    queue.Enqueue(n);
                }
            }

            var random = new System.Random(1931); // fixed seed: the crust pattern is part of the art
            for (int i = 0; i < dist.Length; i++)
            {
                float noise = (float)random.NextDouble();
                if (dist[i] < 0) { _frostOrder[i] = 2f; continue; }
                if (dist[i] == 0)
                {
                    _frostColors[i] = IceEdge;
                    _frostOrder[i] = noise * 0.3f;
                    continue;
                }
                _frostColors[i] = noise < 0.22f ? IceGlint : IceCrust;
                _frostOrder[i] = noise > 0.9f ? 2f : 0.15f + 0.6f * dist[i] / maxDist + 0.25f * noise;
            }

            _frostTexture = NewTexture(w, h);
            _frost = CreateImage(_heartRoot, "Frost", Sprite.Create(_frostTexture, new Rect(0, 0, w, h), Vector2.zero, 100f), Vector2.zero);
            _frost.enabled = false;
            ApplyFrost();
        }

        private void OnHit(float fraction)
        {
            float strength = Mathf.Clamp(0.5f + fraction * 4f, 0.5f, 1.5f);
            _shakeStrength = Mathf.Max(_shakeLeft > 0f ? _shakeStrength : 0f, strength);
            _shakeLeft = _style.ShakeSeconds;
            _nextShakeStep = 0f;
            SpawnBlood(Mathf.RoundToInt(_style.ParticlesPerHit * strength));
        }

        private void UpdateShake()
        {
            if (_shakeLeft <= 0f) return;
            _shakeLeft -= Time.unscaledDeltaTime;
            if (_shakeLeft <= 0f)
            {
                _heartRoot.anchoredPosition = _style.Offset;
                return;
            }

            // Stepped at ShakeHz with whole-pixel offsets: a jitter on the grid, not a smooth sub-pixel wobble.
            if (Time.unscaledTime < _nextShakeStep) return;
            _nextShakeStep = Time.unscaledTime + 1f / _style.ShakeHz;
            float decay = _shakeLeft / _style.ShakeSeconds;
            int amp = Mathf.RoundToInt(_style.ShakePixels * _shakeStrength * decay * decay);
            var jitter = new Vector2(UnityEngine.Random.Range(-amp, amp + 1), UnityEngine.Random.Range(-amp, amp + 1));
            _heartRoot.anchoredPosition = _style.Offset + jitter;
        }

        private void SpawnBlood(int count)
        {
            for (int i = 0, slot = 0; i < count && slot < _particles.Length; slot++)
            {
                ref Particle p = ref _particles[slot];
                if (p.Life > 0f) continue;
                // Mostly up and out of the heart, then gravity pulls them down across the screen corner.
                float angle = UnityEngine.Random.Range(-10f, 110f) * Mathf.Deg2Rad;
                float speed = UnityEngine.Random.Range(_style.ParticleSpeed.x, _style.ParticleSpeed.y);
                p.Position = _heartCenter + new Vector2(UnityEngine.Random.Range(-4f, 4f), UnityEngine.Random.Range(-3f, 5f));
                p.Velocity = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * speed;
                p.Life = _style.ParticleSeconds * UnityEngine.Random.Range(0.6f, 1f);
                bool ice = _frostLevel > 0.5f; // a frozen heart sheds ice chips, not blood
                p.Image.color = UnityEngine.Random.value < 0.65f ? (ice ? IceCrust : Flesh) : (ice ? IceGlint : Vessel);
                p.Image.rectTransform.sizeDelta = UnityEngine.Random.value < 0.5f ? new Vector2(2f, 2f) : Vector2.one;
                p.Image.enabled = true;
                i++;
            }
        }

        private void UpdateParticles()
        {
            float dt = Time.unscaledDeltaTime;
            for (int i = 0; i < _particles.Length; i++)
            {
                ref Particle p = ref _particles[i];
                if (p.Life <= 0f) continue;
                p.Life -= dt;
                if (p.Life <= 0f)
                {
                    p.Image.enabled = false;
                    continue;
                }
                p.Velocity.y -= _style.ParticleGravity * dt;
                p.Position += p.Velocity * dt;
                p.Image.rectTransform.anchoredPosition = new Vector2(Mathf.Round(p.Position.x), Mathf.Round(p.Position.y));
            }
        }

        /// <summary>
        /// Worn stamp: tinted ink with a checker of dimmer pixels, worn pixels (never missing ones: a gap turns 0 into 3), digits off by a pixel
        /// vertically, and a ragged 1 px dark outline (holes, thin spots) so the digits read on the red flesh and under the blood/dread
        /// overlays. Seeded by the value, so a number always looks the same.
        /// </summary>
        private static bool TouchesInk(Color32[] ink, int w, int h, int x, int y)
        {
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if (nx >= 0 && nx < w && ny >= 0 && ny < h && ink[ny * w + nx].a != 0) return true;
            }
            return false;
        }

        private void RebuildNumber(int value)
        {
            string text = value.ToString();
            int w = text.Length * 4 + 1, h = 5 + 3; // 1 px outline on every side, +1 row for the lift
            var pixels = new Color32[w * h];
            var random = new System.Random(value * 7919 + 17);
            for (int d = 0; d < text.Length; d++)
            {
                string glyph = DigitGlyphs[text[d] - '0'];
                int lift = random.Next(3) == 0 ? 1 : 0;
                for (int row = 0; row < 5; row++)
                for (int x = 0; x < 3; x++)
                {
                    int i = row * 3 + x;
                    if (glyph[i] != '#') continue;
                    int px = 1 + d * 4 + x, py = h - 3 - row + lift;
                    int roll = random.Next(100);
                    pixels[py * w + px] = roll < 12 ? DigitWorn : ((px + py) & 1) != 0 ? DigitDim : DigitInk;
                }
            }
            // Ragged outline: some pixels missing, some thinner, so the stamp looks inked, not lit like a sign.
            var ink = (Color32[])pixels.Clone();
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (ink[y * w + x].a != 0 || !TouchesInk(ink, w, h, x, y)) continue;
                int roll = random.Next(100);
                if (roll >= 18) pixels[y * w + x] = roll < 40 ? DigitShadowThin : DigitShadow;
            }

            _numberTexture.Reinitialize(w, h);
            _numberTexture.SetPixels32(pixels);
            _numberTexture.Apply(false);
            if (_number.sprite != null) Destroy(_number.sprite);
            _number.sprite = Sprite.Create(_numberTexture, new Rect(0, 0, w, h), Vector2.zero, 100f);
            var rect = _number.rectTransform;
            rect.sizeDelta = new Vector2(w, h);
            _numberBase = new Vector2(Mathf.Round(NumberCenter.x - w * 0.5f), Mathf.Round(NumberCenter.y - h * 0.5f));
            rect.anchoredPosition = _numberBase + new Vector2(0f, _numberBob);
        }

        /// <summary>Slow whole-pixel drift of the number: 0, +1, 0, -1 (3 px of travel).</summary>
        private void UpdateNumberBob()
        {
            int bob = NumberBob[(int)(Time.unscaledTime / _style.NumberBobStepSeconds) & 3];
            if (bob == _numberBob) return;
            _numberBob = bob;
            _number.rectTransform.anchoredPosition = _numberBase + new Vector2(0f, bob);
        }

        /// <summary>HeartGlyph padded by 1 px with an O ring wherever it touches the outside (2 px total outline).</summary>
        private static string[] BuildGlyph()
        {
            int sw = HeartGlyph[0].Length, sh = HeartGlyph.Length, w = sw + 2, h = sh + 2;
            bool Inside(int x, int y) => x >= 0 && y >= 0 && x < sw && y < sh && HeartGlyph[y][x] != '.';
            var rows = new string[h];
            var line = new char[w];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int gx = x - 1, gy = y - 1;
                    if (Inside(gx, gy)) line[x] = HeartGlyph[gy][gx];
                    else line[x] = Inside(gx - 1, gy) || Inside(gx + 1, gy) || Inside(gx, gy - 1) || Inside(gx, gy + 1) ? 'O' : '.';
                }
                rows[y] = new string(line);
            }
            return rows;
        }

        private Sprite BuildHeartSprite(bool drained)
        {
            int w = _glyph[0].Length, h = _glyph.Length;
            var pixels = new Color32[w * h];
            Color drainedBase = _style.DrainedColor;
            for (int row = 0; row < h; row++)
            for (int x = 0; x < w; x++)
            {
                char c = _glyph[row][x];
                Color32 color = c switch
                {
                    'O' => Outline,
                    'k' => VesselOpening,
                    '#' => drained ? HeartRim : default,
                    'x' => drained ? Scale(drainedBase, 0.2f) : FleshSeam,
                    'd' => drained ? Scale(drainedBase, 0.38f) : FleshDeep,
                    'm' => drained ? Scale(drainedBase, 0.58f) : FleshDark,
                    'r' => drained ? Scale(drainedBase, 0.85f) : Vessel,
                    'R' => drained ? Scale(drainedBase, 1.1f) : Flesh,
                    '+' => drained ? Scale(drainedBase, 1.5f) : FleshGlint,
                    _ => default,
                };
                pixels[(h - 1 - row) * w + x] = color;
            }
            Texture2D texture = NewTexture(w, h);
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return Sprite.Create(texture, new Rect(0, 0, w, h), Vector2.zero, 100f);
        }

        private static Color32 Scale(Color c, float k) => new Color(c.r * k, c.g * k, c.b * k, 1f);

        private static Image CreateImage(RectTransform parent, string name, Sprite sprite, Vector2 anchor)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = anchor;
            rect.pivot = Vector2.zero;
            rect.anchoredPosition = Vector2.zero;
            if (sprite != null) rect.sizeDelta = sprite.rect.size;

            var image = go.AddComponent<Image>();
            image.sprite = sprite;
            image.raycastTarget = false;
            return image;
        }

        private static Texture2D NewTexture(int w, int h, Color? fill = null)
        {
            var texture = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            if (fill.HasValue)
            {
                texture.SetPixel(0, 0, fill.Value);
                texture.Apply(false, true);
            }
            return texture;
        }
    }
}
