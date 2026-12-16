using Avgurenok.API;
using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The CRT price sign of a shop pedestal or dispenser (kit Shop_PriceSign): up to 4 digits on the same phosphor screen
    /// as the altar rate (shader "IRON MAW/CRT Screen", text mask drawn on the CPU with the paper font). A flat face sits on
    /// the Glass socket, facing out. Green = the crew can pay, red = it can't, dim amber dashes = nothing left to sell.
    /// Redrawn only when the text or the mood changes; the owning ShopCounter decides both.
    /// </summary>
    [DisallowMultipleComponent]
    public class ShopPriceSign : MonoBehaviour
    {
        public enum Mood : byte { Affordable, Unaffordable, Empty }

        private const int Chars = 4;
        private const int PadX = 3;
        private const string EmptyText = "----";

        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int PhosphorId = Shader.PropertyToID("_PhosphorColor");
        private static readonly int GlassId = Shader.PropertyToID("_GlassColor");

        [SerializeField, RequiredValue] private Transform _glass;
        [SerializeField, RequiredValue] private PaperFontSO _font;
        [SerializeField, RequiredValue] private Material _material;
        [Tooltip("Visible half size of the face, m (kit SIGN_GLASS minus a hair, the bezel hides the edge).")]
        [SerializeField] private Vector2 _faceHalf = new(0.245f, 0.135f);

        [Header("Colors (same space as the material inspector)")]
        [SerializeField, ColorUsage(false, true)] private Color _affordablePhosphor = new(0.4f, 1.9f, 0.55f, 1f);
        [SerializeField] private Color _affordableGlass = new(0.015f, 0.06f, 0.03f, 1f);
        [SerializeField, ColorUsage(false, true)] private Color _unaffordablePhosphor = new(2.6f, 0.28f, 0.18f, 1f);
        [SerializeField] private Color _unaffordableGlass = new(0.09f, 0.012f, 0.01f, 1f);
        [SerializeField, ColorUsage(false, true)] private Color _emptyPhosphor = new(0.6f, 0.45f, 0.12f, 1f);
        [SerializeField] private Color _emptyGlass = new(0.03f, 0.025f, 0.01f, 1f);

        private Texture2D _texture;
        private Color32[] _pixels;
        private Mesh _mesh;
        private MeshRenderer _renderer;
        private MaterialPropertyBlock _props;
        private string _shownText;
        private Mood _shownMood;
        private bool _built;

        /// <summary>A price, coloured by whether the crew can pay it. Clamped to 4 digits.</summary>
        public void ShowPrice(int price, bool affordable) =>
            Apply(Mathf.Clamp(price, 0, StationShopSettingsSO.MaxPrice).ToString(), affordable ? Mood.Affordable : Mood.Unaffordable);

        /// <summary>Sold out, or nothing stocked here at this station.</summary>
        public void ShowEmpty() => Apply(EmptyText, Mood.Empty);

        private void Apply(string text, Mood mood)
        {
            if (!EnsureBuilt()) return;
            if (text == _shownText && mood == _shownMood) return;
            _shownText = text;
            _shownMood = mood;
            DrawText(text);
            ApplyColors(mood);
        }

        private bool EnsureBuilt()
        {
            if (_built) return true;
            if (_glass == null || _font == null || _material == null)
            {
                Debug.LogError($"[{nameof(ShopPriceSign)}] {name}: glass socket, font or material is missing — rerun IRON MAW/Stations/Rebuild Station Kit.", this);
                enabled = false;
                return false;
            }

            // Mask aspect follows the face so glyph pixels stay square on the glass.
            int width = Chars * _font.CellWidth + PadX * 2;
            int height = Mathf.Max(_font.CellHeight + 2, Mathf.RoundToInt(width * _faceHalf.y / _faceHalf.x));
            _texture = new Texture2D(width, height, TextureFormat.R8, false)
            {
                name = "ShopPriceSign_Text",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            _pixels = new Color32[width * height];

            _mesh = BuildFace(_faceHalf);
            var go = new GameObject("ShopPriceSign_Face");
            go.layer = gameObject.layer;
            go.transform.SetParent(_glass, false);
            go.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = go.AddComponent<MeshRenderer>();
            _renderer.sharedMaterial = _material;
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _props = new MaterialPropertyBlock();
            _props.SetTexture(MainTexId, _texture);
            _built = true;
            return true;
        }

        private void OnDestroy()
        {
            if (_texture != null) Destroy(_texture);
            if (_mesh != null) Destroy(_mesh);
        }

        private void DrawText(string text)
        {
            Array.Clear(_pixels, 0, _pixels.Length);
            int width = _texture.width, height = _texture.height;
            int cellW = _font.CellWidth, cellH = _font.CellHeight;
            int count = Mathf.Min(text.Length, Chars);
            int left = (width - count * cellW) / 2;
            int top = (height - cellH) / 2;
            for (int i = 0; i < count; i++)
                for (int y = 0; y < cellH; y++)
                    for (int x = 0; x < cellW; x++)
                        if (_font.Pixel(text[i], x, y))
                            _pixels[(height - 1 - (top + y)) * width + left + i * cellW + x] = new Color32(255, 0, 0, 255);
            _texture.SetPixels32(_pixels);
            _texture.Apply(false, false);
        }

        private void ApplyColors(Mood mood)
        {
            (Color phosphor, Color glass) = mood switch
            {
                Mood.Affordable => (_affordablePhosphor, _affordableGlass),
                Mood.Unaffordable => (_unaffordablePhosphor, _unaffordableGlass),
                _ => (_emptyPhosphor, _emptyGlass),
            };
            _props.SetColor(PhosphorId, phosphor);
            _props.SetColor(GlassId, glass);
            _renderer.SetPropertyBlock(_props);
        }

        /// <summary>One quad in Glass-socket space facing +Z (out of the screen); u runs to the viewer's right (-X).</summary>
        private static Mesh BuildFace(Vector2 half)
        {
            var mesh = new Mesh { name = "ShopPriceSign_Face" };
            mesh.vertices = new[]
            {
                new Vector3(-half.x, -half.y, 0f), new Vector3(half.x, -half.y, 0f),
                new Vector3(half.x, half.y, 0f), new Vector3(-half.x, half.y, 0f),
            };
            mesh.uv = new[] { new Vector2(1f, 0f), new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
