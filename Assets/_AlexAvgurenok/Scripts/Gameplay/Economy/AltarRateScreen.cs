using Avgurenok.API;
using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The altar's CRT cabinet (Hall_PlatformAltar_Screen) showing the Remnant payout rate, "+020%".
    /// A curved grid follows the bulging glass (the kit's glass is x = -B * (1 - (1 - a^2)(1 - b^2)) in the screen
    /// pivot's space, a = z / half width, b = y / half height) and floats _offset in front of it, covering only the
    /// bezel opening. The text is drawn on the CPU into a tiny point-sampled mask with the paper pixel font; the
    /// "IRON MAW/CRT Screen" shader adds phosphor, scanlines and vignette. Redrawn only when the rate changes.
    /// The phosphor tells the state at a glance: green for a bonus, yellow at a plain 0 % (run start), bright red and
    /// blinking at 0 % when the streak was lost to bodies not returned to a well.
    /// </summary>
    [DisallowMultipleComponent]
    public class AltarRateScreen : MonoBehaviour
    {
        private const int Chars = 5;
        private const int PadX = 4;
        private const int PadY = 2;
        private const int GridX = 24;
        private const int GridY = 12;

        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int PhosphorId = Shader.PropertyToID("_PhosphorColor");
        private static readonly int GlassId = Shader.PropertyToID("_GlassColor");

        [SerializeField, RequiredValue] private Transform _screenPivot;
        [SerializeField, RequiredValue] private PaperFontSO _font;
        [SerializeField, RequiredValue] private Material _material;

        [Header("Glass (kit Hall_PlatformAltar DSP_*)")]
        [Tooltip("Glass half size (along the screen, up), m: DSP_SCR.")]
        [SerializeField] private Vector2 _glassHalf = new(1.62f, 0.72f);
        [Tooltip("How far the glass centre bulges out past its edge, m: DSP_BULGE.")]
        [SerializeField, Min(0f)] private float _bulge = 0.13f;
        [Tooltip("Visible half size, m: the glass minus the bezel inset (6 cm), plus a little run under the bezel.")]
        [SerializeField] private Vector2 _faceHalf = new(1.58f, 0.68f);
        [Tooltip("Gap in front of the glass, m. Generous on purpose: the PSX glass is vertex-snapped, this face is not.")]
        [SerializeField, Min(0.005f)] private float _offset = 0.03f;

        [Header("Rate colors (same space as the material inspector)")]
        [SerializeField, ColorUsage(false, true)] private Color _positivePhosphor = new(0.4f, 1.9f, 0.55f, 1f);
        [SerializeField] private Color _positiveGlass = new(0.015f, 0.06f, 0.03f, 1f);
        [SerializeField, ColorUsage(false, true)] private Color _zeroPhosphor = new(1.5f, 1.2f, 0.3f, 1f);
        [SerializeField] private Color _zeroGlass = new(0.05f, 0.042f, 0.015f, 1f);
        [SerializeField, ColorUsage(false, true)] private Color _negativePhosphor = new(2.6f, 0.28f, 0.18f, 1f);
        [SerializeField] private Color _negativeGlass = new(0.09f, 0.012f, 0.01f, 1f);
        [Tooltip("Lost streak: one on + off cycle, s.")]
        [SerializeField, Min(0.1f)] private float _blinkPeriod = 0.8f;
        [Tooltip("Lost streak: share of the cycle the text is lit.")]
        [SerializeField, Range(0.1f, 0.9f)] private float _blinkOnShare = 0.6f;
        [Tooltip("Lost streak: phosphor brightness while blinked off.")]
        [SerializeField, Range(0f, 1f)] private float _blinkOffLevel = 0.12f;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private IDisposable _subscription;
        private RemnantPayoutRate _rate;
        private Texture2D _texture;
        private Color32[] _pixels;
        private Mesh _mesh;
        private string _shown;
        private MeshRenderer _renderer;
        private MaterialPropertyBlock _props;
        private int _sign;
        private bool _alarm;
        private bool _blinkLit = true;

        private void Awake()
        {
            int width = Chars * _font.CellWidth + PadX * 2;
            int height = _font.CellHeight + PadY * 2;
            _texture = new Texture2D(width, height, TextureFormat.R8, false)
            {
                name = "AltarRateScreen_Text",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            _pixels = new Color32[width * height];

            _mesh = BuildFace();
            var go = new GameObject("AltarRateScreen_Face");
            go.transform.SetParent(_screenPivot, false);
            go.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _renderer = renderer;
            _props = new MaterialPropertyBlock();
            _props.SetTexture(MainTexId, _texture);
            _sign = int.MinValue;

            Show(0);
        }

        private void OnEnable() => _subscription = _registry.Value.Subscribe<RemnantPayoutRate>(Bind, Unbind);

        private void OnDisable()
        {
            _subscription?.Dispose();
            _subscription = null;
            Unbind(_rate);
        }

        private void Update()
        {
            if (!_alarm) return;
            bool lit = Mathf.Repeat(Time.time, _blinkPeriod) < _blinkPeriod * _blinkOnShare;
            if (lit != _blinkLit) ApplyColors(lit);
        }

        private void OnDestroy()
        {
            if (_texture != null) Destroy(_texture);
            if (_mesh != null) Destroy(_mesh);
        }

        private void Bind(RemnantPayoutRate rate)
        {
            Unbind(_rate);
            _rate = rate;
            _rate.PercentChanged += HandleChanged;
            Show(_rate.Percent, _rate.StreakLost);
        }

        private void Unbind(RemnantPayoutRate rate)
        {
            if (rate == null || rate != _rate) return;
            _rate.PercentChanged -= HandleChanged;
            _rate = null;
        }

        private void HandleChanged(int previous, int current) => Show(current, _rate != null && _rate.StreakLost);

        private void Show(int percent, bool streakLost = false)
        {
            string text = RemnantPayoutRate.Format(percent);
            bool alarm = percent < 0 || (percent == 0 && streakLost);
            if (text == _shown && alarm == _alarm) return;
            _sign = Math.Sign(percent);
            _alarm = alarm;
            ApplyColors(true);
            if (text == _shown) return;
            _shown = text;

            Array.Clear(_pixels, 0, _pixels.Length);
            int width = _texture.width, height = _texture.height;
            int cellW = _font.CellWidth, cellH = _font.CellHeight;
            for (int i = 0; i < text.Length && i < Chars; i++)
                for (int y = 0; y < cellH; y++)
                    for (int x = 0; x < cellW; x++)
                        if (_font.Pixel(text[i], x, y))
                            _pixels[(height - 1 - (PadY + y)) * width + PadX + i * cellW + x] = new Color32(255, 0, 0, 255);

            _texture.SetPixels32(_pixels);
            _texture.Apply(false, false);
        }

        private void ApplyColors(bool lit)
        {
            _blinkLit = lit;
            (Color phosphor, Color glass) = _alarm ? (_negativePhosphor, _negativeGlass)
                : _sign > 0 ? (_positivePhosphor, _positiveGlass)
                : (_zeroPhosphor, _zeroGlass);
            if (!lit) phosphor *= _blinkOffLevel;
            _props.SetColor(PhosphorId, phosphor);
            _props.SetColor(GlassId, glass);
            _renderer.SetPropertyBlock(_props);
        }

        /// <summary>Grid over the bezel opening in screen-pivot space, facing +X (out of the cabinet).</summary>
        private Mesh BuildFace()
        {
            var vertices = new Vector3[(GridX + 1) * (GridY + 1)];
            var uvs = new Vector2[vertices.Length];
            for (int j = 0; j <= GridY; j++)
                for (int i = 0; i <= GridX; i++)
                {
                    float u = i / (float)GridX, v = j / (float)GridY;
                    float z = Mathf.Lerp(-_faceHalf.x, _faceHalf.x, u);
                    float y = Mathf.Lerp(-_faceHalf.y, _faceHalf.y, v);
                    float a = z / _glassHalf.x, b = y / _glassHalf.y;
                    float x = -_bulge * (1f - (1f - a * a) * (1f - b * b)) + _offset;
                    int k = j * (GridX + 1) + i;
                    vertices[k] = new Vector3(x, y, z);
                    uvs[k] = new Vector2(u, v);
                }

            var triangles = new int[GridX * GridY * 6];
            for (int j = 0, t = 0; j < GridY; j++)
                for (int i = 0; i < GridX; i++, t += 6)
                {
                    int k = j * (GridX + 1) + i;
                    int up = k + GridX + 1;
                    triangles[t] = k;
                    triangles[t + 1] = up;
                    triangles[t + 2] = up + 1;
                    triangles[t + 3] = k;
                    triangles[t + 4] = up + 1;
                    triangles[t + 5] = k + 1;
                }

            var mesh = new Mesh { name = "AltarRateScreen_Face" };
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
